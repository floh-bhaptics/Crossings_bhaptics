using MelonLoader;
using MyBhapticsTactsuit;
using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

using Il2Cpp;                   // StatusEffect, Projectile
using Il2CppCrossingsSim;       // Thing, GenerationalIndex, PlayerFlags, OneShotEffect, ...

namespace Crossings_bhaptics
{
    // Compares the local player's Things (see GameState.cs) with the frame before, and plays the effects
    internal static unsafe class PlayerHaptics
    {
        // Index 0 = left hand, 1 = right hand
        private static readonly string[] suffix = { "_L", "_R" };

        private static readonly HashSet<string> reportedErrors = new HashSet<string>();
        private static readonly Dictionary<string, float> cooldowns = new Dictionary<string, float>();

        private static TactsuitVR Suit => Crossings_bhaptics.tactsuitVr;
        private static float Now => Game.Now;

        public static void Update()
        {
            if (!Guard("FindLocalPlayer", FindLocalPlayer) || !hasPlayer) return;
            Guard("DetectLoadedGame", DetectLoadedGame);
            // these two first, to find out where damage came from
            Guard("UpdateNewThings", UpdateNewThings);
            Guard("UpdateStatusEffects", UpdateStatusEffects);
            Guard("UpdateHealth", UpdateHealth);
            Guard("UpdateMovement", UpdateMovement);
            Guard("UpdateUpgrades", UpdateUpgrades);
            Guard("UpdateInventory", UpdateInventory);
            Guard("UpdateHand left", () => UpdateHand(0));
            Guard("UpdateHand right", () => UpdateHand(1));
            Guard("UpdateMagic", UpdateMagic);
            firstFrame = false;
        }

        #region Helpers

        // Log what triggered something, only when logging is enabled
        private static void Log(string msg)
        {
            if (TactsuitVR.LogEvents) MelonLogger.Msg("[game] " + msg);
        }

        // One failing part must not stop the others, and must not flood the log every frame
        private static bool Guard(string name, Action action)
        {
            try { action(); return true; }
            catch (Exception e)
            {
                if (reportedErrors.Add(name + e.Message)) MelonLogger.Warning($"{name} failed: {e}");
                return false;
            }
        }

        private static bool Cooldown(string key, float seconds)
        {
            if (cooldowns.TryGetValue(key, out float last) && Now - last < seconds) return false;
            cooldowns[key] = Now;
            return true;
        }

        // For effects that last as long as a state does: re-trigger shortly before the pattern ends, so there is no gap
        private static void KeepPlaying(string key, float intensity = 1f)
        {
            if (Suit.IsPlayingTimed(key, 30)) return;
            Suit.PlaybackHaptics(key, intensity, 1f, false);
        }

        private static string HandName(int hand) => hand == 1 ? "right" : "left";

        private static Vector3 V(float3 v) => new Vector3(v.x, v.y, v.z);

        private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

        // Angle for PlayBackHit: 0 = front, increasing = turning to the left (90 = left, 270 = right)
        private static float AngleOf(Vector3 direction)
        {
            if (!Game.TryGetCameraForward(out Vector3 forward)) return 0f;
            forward = Flat(forward);
            direction = Flat(direction);
            if (forward.sqrMagnitude < 0.0001f || direction.sqrMagnitude < 0.0001f) return 0f;
            float signed = Vector3.SignedAngle(forward, direction, Vector3.up); // positive = to the right
            return (360f - signed) % 360f;
        }

        #endregion

        #region Local player

        private static bool hasPlayer = false;
        private static bool firstFrame = true;      // only take over the current state, don't play anything
        private static GenerationalIndex playerGI;
        private static float playerSince = 0f;
        private static float nextSearch = 0f;
        private static float searchingSince = -1f;
        private static float nextReport = 20f;      // seconds without a player until that is written to the log
        private static float nextPartsSearch = 0f;
        private static string source = "";

        // Position in the array, -1 = not found
        private static readonly int[] grabber = { -1, -1 };
        private static readonly List<int> slots = new List<int>();

        private static ref PlayerThing Me => ref Things.Get(playerGI)->player;

        private static void FindLocalPlayer()
        {
            if (!hasPlayer && Now < nextSearch) return;
            if (searchingSince < 0f) searchingSince = Now;

            if (!Game.Refresh(out GenerationalIndex gi))
            {
                if (hasPlayer)
                {
                    Log("Local player is gone");
                    LosePlayer();
                }
                nextSearch = Now + 0.5f;
                if (Now - searchingSince > nextReport)
                {
                    nextReport *= 3f;
                    MelonLogger.Warning("No local player found yet: " + Game.Describe());
                }
                return;
            }

            // The player gets a new index when changing the session (co-op) or restarting
            if (!hasPlayer || !Things.Same(gi, playerGI))
            {
                LosePlayer();
                hasPlayer = true;
                firstFrame = true;
                playerGI = gi;
                playerSince = Now;
                nextPartsSearch = 0f;
                Log("Found the local player: " + Game.Describe());
            }
            if (Game.Source != source && Cooldown("source", 5f))
            {
                source = Game.Source;
                Log("Reading the world from: " + Game.Describe());
            }
            FindParts();
        }

        private static void LosePlayer()
        {
            hasPlayer = false;
            searchingSince = Now;
            grabber[0] = grabber[1] = -1;
            slots.Clear();
            slotContent.Clear();
            for (int hand = 0; hand < 2; hand++) ResetHand(hand);
            known.Clear();
            nextKnown.Clear();
            Suit.StopThreads();
        }

        private static bool IsMyGrabber(int index)
        {
            return index >= 0 && index < Things.Count && Things.At(index)->type == ThingType.Grabber
                && Things.Same(Things.At(index)->grabber.playerGI, playerGI);
        }

        // The hands and the inventory slots know which player they belong to
        private static void FindParts()
        {
            if (Now < nextPartsSearch) return;
            bool complete = IsMyGrabber(grabber[0]) && IsMyGrabber(grabber[1]) && slots.Count > 0;
            nextPartsSearch = Now + (complete ? 5f : 0.5f);

            int left = -1, right = -1, slotCount = slots.Count;
            slots.Clear();
            for (int i = 0; i < Things.Count; i++)
            {
                Thing* thing = Things.At(i);
                if (thing->type == ThingType.Grabber && IsMyGrabber(i))
                {
                    if (thing->grabber.right != 0) right = i;
                    else left = i;
                }
                else if (thing->type == ThingType.InventorySlot && Things.Same(thing->inventorySlot.playerGI, playerGI)) slots.Add(i);
            }
            if (left != grabber[0] || right != grabber[1] || slots.Count != slotCount)
                Log($"Hands: left {left}, right {right}, inventory slots: {slots.Count}");
            if (left != grabber[0]) ResetHand(0);
            if (right != grabber[1]) ResetHand(1);
            grabber[0] = left;
            grabber[1] = right;
        }

        #endregion

        // Continuing a run: the game first creates a fresh player, and a moment later moves him into the saved level
        // and restores health, upgrades and equipment. Take that over silently, like a new player.
        private static void DetectLoadedGame()
        {
            if (firstFrame || health <= 0 || Me.hp <= 0) return; // respawning has its own effect
            float distance = (V(Me.position) - position).magnitude;
            if (distance < 5f) return;
            if (Now - playerSince > 10f && Me.level == level && SpellUpgrades() == spellUpgrades) return; // just a teleport
            Log($"Loaded a saved game: moved {distance:0} m, level {level} -> {Me.level}, health {health} -> {Me.hp}, mana {mana:0.0} -> {Me.mana:0.0}");
            slotContent.Clear();
            firstFrame = true;
        }

        #region Health and damage

        private static int health = 0;
        private static int maxHealth = 0;
        private const int OneHeart = 10;
        private static float revivedTime = -10f;

        private static void UpdateHealth()
        {
            int now = Me.hp;
            if (firstFrame)
            {
                health = now;
                maxHealth = Math.Max(1, Game.MaxHealth(playerGI));
                Log($"Health {health} of {maxHealth}");
            }
            else if (now != health)
            {
                int before = health;
                health = now;
                maxHealth = Math.Max(1, Game.MaxHealth(playerGI));
                if (now <= 0 && before > 0)
                {
                    Log($"Died (health {before} -> {now})");
                    Suit.PlaybackHaptics("Player_Death");
                }
                else if (now > 0 && before <= 0)
                {
                    Log($"Alive again (health {before} -> {now})");
                    revivedTime = Now;
                    Suit.PlaybackHaptics("Revived");
                }
                else if (now < before && now > 0) Damaged(before, now);
                else if (now > before)
                {
                    Log($"Healed: health {before} -> {now} of {maxHealth}");
                    if (Cooldown("heal", 1f)) Suit.PlaybackHaptics("Heal");
                }
            }

            // Also with few hearts in total, the last one is always low
            bool low = health < 0.3f * maxHealth || (health <= OneHeart && health < maxHealth);
            if (health > 0 && low) Suit.StartHeartBeat();
            else Suit.StopHeartBeat();
        }

        // The last time the game took health from the player, see bhaptics_ChangeHealth. That only runs on the
        // machine that simulates the world, so not for the guest in co-op.
        private static float hitTime = -10f;
        private static StatusEffect.Type hitType;
        private static bool hitWhileAffected = false;   // had that status effect already before
        private static bool hitHasAttacker = false;
        private static bool hitHasDirection = false;
        private static Vector3 hitDirection = Vector3.zero;
        private static string hitSource = "";

        public static void HealthTaken(GenerationalIndex player, GenerationalIndex attacker, StatusEffect.Type type)
        {
            if (!hasPlayer || !Things.Same(player, playerGI)) return;
            hitTime = Now;
            hitType = type;
            hitWhileAffected = (statusMask & Bit(type)) != 0;
            hitHasAttacker = Things.Exists(attacker);
            hitHasDirection = hitHasAttacker && IsNpc(Things.Get(attacker)->type);
            hitSource = hitHasAttacker ? Things.Get(attacker)->type.ToString() : "nobody";
            // All of these start with an NpcComponent, see IsNpc()
            if (hitHasDirection) hitDirection = V(Things.Get(attacker)->tallDwarf.npcComponent.position) - V(Me.headTransform.pos);
        }

        private static void Damaged(int before, int now)
        {
            bool found, fire, poison;
            Vector3 direction;
            string source;
            if (Now - hitTime < 0.5f)
            {
                // The game told us who it was. Fire and poison take health bit by bit, that has no direction.
                bool overTime = !hitHasAttacker || hitWhileAffected;
                fire = hitType == StatusEffect.Type.Fire && overTime;
                poison = hitType == StatusEffect.Type.Poison && overTime;
                found = hitHasDirection;
                direction = hitDirection;
                source = hitSource;
                // Something else than an enemy, like a trap
                if (!found && hitHasAttacker && !fire && !poison && FindAttacker(out direction, out string guess, out _))
                {
                    found = true;
                    source += ", probably " + guess;
                }
                hitTime = -10f;
            }
            else
            {
                found = FindAttacker(out direction, out source, out bool certain);
                // An enemy standing nearby has nothing to do with fire and poison
                fire = (statusMask & Bit(StatusEffect.Type.Fire)) != 0 && !certain;
                poison = (statusMask & Bit(StatusEffect.Type.Poison)) != 0 && !certain;
                source = "probably " + source;
            }

            string info = $"Damage: health {before} -> {now} of {maxHealth}, status effects {StatusNames(statusMask)}, ";
            if (fire || poison)
            {
                Log(info + $"from {(fire ? "fire" : "poison")}");
                Suit.PlaybackHaptics(fire ? "Burning" : "Poisoned");
            }
            // Always only one of the two events
            else if (found)
            {
                float angle = AngleOf(direction);
                Log(info + $"angle {angle:0}, from {source}");
                Suit.PlayBackHit("Impact", angle, 0f);
            }
            else
            {
                Log(info + $"no direction, from {source}");
                Suit.PlaybackHaptics("Damage");
            }
        }

        private static bool IsNpc(ThingType type)
        {
            switch (type)
            {
                // All of them start with an NpcComponent. The big Norn doesn't have one.
                case ThingType.SpearTroll: case ThingType.SpearTrollIceMage:
                case ThingType.AxeTroll: case ThingType.AxeTrollWeak: case ThingType.AxeTrollElite:
                case ThingType.AxeTrollLunatic: case ThingType.AxeTrollBig:
                case ThingType.TrainingDummy:
                case ThingType.TallDwarf: case ThingType.TallDwarfElite:
                case ThingType.Spellcaster: case ThingType.Shaman: case ThingType.ShamanElite:
                case ThingType.Draugr: case ThingType.DraugrWeak: case ThingType.DraugrElite: case ThingType.DraugrKing:
                case ThingType.Assassin: case ThingType.HumanCultist: case ThingType.Knytt: case ThingType.Ghost:
                case ThingType.TrollMatriarch: case ThingType.TrollMatriarchElite:
                case ThingType.Mimic: case ThingType.MimicSuper: case ThingType.SpinningTop:
                case ThingType.SmallNorn: case ThingType.SmallNornElite: case ThingType.SmallNornKing:
                    return true;
                default:
                    return false;
            }
        }

        // The player as a vertical line below the head
        private static float DistanceToBody(Vector3 point)
        {
            Vector3 head = V(Me.headTransform.pos);
            float y = Mathf.Clamp(point.y, head.y - 1.6f, head.y);
            return (point - new Vector3(head.x, y, head.z)).magnitude;
        }

        // Without HealthTaken(), the state only tells that health was lost, not why. So look for what is most likely hitting the player right now:
        // the enemy whose weapon is closest to the body, or a projectile.
        private static bool FindAttacker(out Vector3 direction, out string source, out bool certain)
        {
            direction = Vector3.zero;
            source = "nothing";
            certain = false;
            float best = float.MaxValue;
            Vector3 body = V(Me.headTransform.pos);

            for (int i = 0; i < Things.Count; i++)
            {
                Thing* thing = Things.At(i);
                if (IsNpc(thing->type))
                {
                    // same position in memory for all of these types
                    NpcComponent* npc = &thing->tallDwarf.npcComponent;
                    if (npc->state == Npc.NpcState.Dead) continue;
                    Vector3 position = V(npc->position);
                    if (Flat(position - body).magnitude > 8f) continue;

                    Vector3 start = V(npc->curWeaponPos.start), end = V(npc->curWeaponPos.end);
                    float distance = Flat(position - body).magnitude; // attacks without a weapon
                    // (0, 0, 0) or somewhere else in the world if there is no weapon at the moment
                    if ((start - position).magnitude < 5f && (end - position).magnitude < 5f)
                        for (int step = 0; step <= 4; step++) distance = Mathf.Min(distance, DistanceToBody(Vector3.Lerp(start, end, step / 4f)));

                    bool swingHit = (npc->npcFlags & NpcFlags.SwingHit) != 0;
                    bool fightsMe = Things.Same(npc->fightTargetGI, playerGI);
                    if (distance > (swingHit ? 3f : 1.5f)) continue;
                    float score = distance - (swingHit ? 1f : 0f) - (fightsMe ? 0.5f : 0f);
                    if (score >= best) continue;
                    best = score;
                    direction = position - body;
                    certain = swingHit && fightsMe;
                    source = $"{thing->type} ({npc->state}, weapon distance {distance:0.0} m, swing hit {swingHit}, fights me {fightsMe})";
                }
                else if (thing->type == ThingType.Projectile)
                {
                    ref ProjectileThing projectile = ref thing->projectile;
                    if (Things.Same(projectile.ownerGI, playerGI)) continue;
                    float distance = DistanceToBody(V(projectile.rt.pos));
                    if (distance > 1.2f || distance - 0.5f >= best) continue;
                    best = distance - 0.5f;
                    // Against the direction of flight. A projectile that is stuck already doesn't move anymore.
                    Vector3 velocity = V(projectile.velocity);
                    direction = velocity.magnitude > 1f ? -velocity : V(projectile.rt.pos) - body;
                    certain = true;
                    source = $"projectile {projectile.projectileType} ({distance:0.0} m)";
                }
                else if (thing->type == ThingType.WaveAttack)
                {
                    Vector3 toCenter = Flat(V(thing->waveAttack.position) - body);
                    float distance = Mathf.Abs(toCenter.magnitude - thing->waveAttack.radius);
                    if (distance > 1.5f || distance >= best) continue;
                    best = distance;
                    direction = toCenter;
                    certain = false;
                    source = $"wave attack {thing->waveAttack.type}";
                }
            }

            // An explosion at the same moment
            if (best > 0f && Now - explosionTime < 0.3f)
            {
                best = 0f;
                direction = explosionDirection;
                certain = true;
                source = "explosion";
            }
            return best < float.MaxValue;
        }

        #endregion

        #region Status effects

        private static int statusMask = 0;

        private static int Bit(StatusEffect.Type type) => 1 << (int)type;

        private static string StatusNames(int mask)
        {
            if (mask == 0) return "none";
            var names = new List<string>();
            for (int i = 0; i < 32; i++) if ((mask & (1 << i)) != 0) names.Add(((StatusEffect.Type)i).ToString());
            return string.Join("+", names);
        }

        // A linked list: Chain -> next Chain, every link with a StatusEffect as target
        private static int ReadStatusEffects()
        {
            int mask = 0;
            GenerationalIndex link = Me.statusEffectChainGI;
            for (int i = 0; i < 20 && Things.Is(link, ThingType.Chain); i++)
            {
                ChainThing chain = Things.Get(link)->chain;
                if (Things.Is(chain.target, ThingType.StatusEffect)) mask |= Bit(Things.Get(chain.target)->statusEffect.type);
                link = chain.next;
            }
            return mask;
        }

        private static void UpdateStatusEffects()
        {
            int mask = ReadStatusEffects();
            int added = mask & ~statusMask;
            if (mask != statusMask && !firstFrame) Log($"Status effects {StatusNames(statusMask)} -> {StatusNames(mask)}");
            statusMask = mask;
            if (firstFrame || Me.hp <= 0) return;

            if ((added & Bit(StatusEffect.Type.Cold)) != 0 && Cooldown("cold", 1f)) Suit.PlaybackHaptics("Freeze");
            if ((added & (Bit(StatusEffect.Type.Electrified) | Bit(StatusEffect.Type.Stun))) != 0 && Cooldown("shock", 1f)) Suit.PlaybackHaptics("Shock");
        }

        #endregion

        #region Movement

        private static bool grounded = true;
        private static float airborneSince = 0f;
        private static float fallSpeed = 0f;
        private static Vector3 position = Vector3.zero;

        private static void UpdateMovement()
        {
            ref PlayerThing me = ref Me;

            // Teleports and level changes are not a fall
            Vector3 newPosition = V(me.position);
            bool teleported = (newPosition - position).magnitude > 5f;
            if (teleported && !firstFrame) Log($"Teleported {(newPosition - position).magnitude:0} m");
            position = newPosition;

            bool onGround = me.isGrounded != 0;
            if (firstFrame || teleported)
            {
                airborneSince = Now;
                fallSpeed = 0f;
            }
            else if (!onGround)
            {
                if (grounded) { airborneSince = Now; fallSpeed = 0f; }
                fallSpeed = Mathf.Max(fallSpeed, -me.velocity.y);
            }
            else if (!grounded && Now - airborneSince > 0.3f && fallSpeed > 3f)
            {
                Log($"Landed after {Now - airborneSince:0.0} s with {fallSpeed:0.0} m/s");
                if (me.hp > 0) Suit.PlaybackHaptics("Landing", Mathf.Clamp(fallSpeed / 10f, 0.4f, 1f));
            }
            grounded = onGround;
        }

        #endregion

        #region Upgrades

        private static int level = 0;
        private static int spellUpgrades = 0;
        private static bool sequenceParried = false;

        private static int SpellUpgrades() => (int)Me.pushUpgradeType | ((int)Me.liftUpgradeType << 8) | ((int)Me.squishUpgradeType << 16);

        private static void UpdateUpgrades()
        {
            ref PlayerThing me = ref Me;
            int upgrades = SpellUpgrades();
            if (upgrades != spellUpgrades && !firstFrame)
            {
                Log($"Spells: {me.pushUpgradeType}, {me.liftUpgradeType}, {me.squishUpgradeType}");
                // back to 0 = lost at the end of a run
                if (upgrades != 0 && Cooldown("upgrade", 1f)) Suit.PlaybackHaptics("Upgrade");
            }
            spellUpgrades = upgrades;

            if (me.level != level && !firstFrame)
            {
                Log($"Level {level} -> {me.level}");
                if (me.level > level && Cooldown("levelup", 1f)) Suit.PlaybackHaptics("LevelUp");
            }
            level = me.level;

            // All attacks of an enemy's sequence parried
            bool complete = (me.playerFlags & PlayerFlags.JustParriedCompleteSequence) != 0;
            if (complete && !sequenceParried && !firstFrame)
            {
                Log("Parried a complete sequence");
                Suit.PlaybackHaptics("Parry_Complete");
            }
            sequenceParried = complete;
        }

        #endregion

        #region Inventory

        private static readonly Dictionary<int, GenerationalIndex> slotContent = new Dictionary<int, GenerationalIndex>();
        private static InventorySlot.InventorySlotType takenType;
        private static float takenTime = -10f;

        private static void UpdateInventory()
        {
            foreach (int index in slots)
            {
                if (Things.At(index)->type != ThingType.InventorySlot) continue;
                ref InventorySlotThing slot = ref Things.At(index)->inventorySlot;
                GenerationalIndex content = slot.containedItemGI;
                bool known = slotContent.TryGetValue(index, out GenerationalIndex before);
                slotContent[index] = content;
                if (!known || Things.Same(before, content)) continue;

                bool added = Things.Exists(content);
                if (!added && !Things.Exists(before)) continue;
                if (!added) { takenType = slot.inventorySlotType; takenTime = Now; }
                Log($"{(added ? Things.Get(content)->type + " into" : "Item taken from")} slot {slot.inventorySlotType}");

                // The weapon slot is not a place on the body: weapons appear in the hand, see Grabbed().
                // The game also fills and empties the slots itself (start, death), so only with a hand involved.
                if (slot.inventorySlotType == InventorySlot.InventorySlotType.Lantern && HandHasOrHad(ThingType.Lantern))
                    Holster(LanternKey(ref slot));
                else if (slot.inventorySlotType == InventorySlot.InventorySlotType.Consumable && HandHasOrHad(ThingType.Consumable))
                    Holster("Holster_Hip" + suffix[slot.localPos.x > 0f ? 1 : 0]);
            }
        }

        // The game has a setting for the shoulder of the bow. Normally it is the left one, with the lantern on the right.
        private static string BowKey()
        {
            bool left = Game.IsBowOnLeftShoulder();
            Log($"Bow is on the {(left ? "left" : "right")} shoulder");
            return left ? "Holster_Bow" : "Holster_Bow_R";
        }

        private static string LanternKey(ref InventorySlotThing slot)
        {
            // Where the slot really is, seen from the head. If it is not moved along at the moment: the fixed position.
            float side = slot.localPos.x;
            Vector3 offset = V(slot.rt.pos) - V(Me.headTransform.pos);
            if (offset.magnitude < 1f && Game.TryGetCameraForward(out Vector3 forward))
            {
                forward = Flat(forward).normalized;
                side = Vector3.Dot(offset, new Vector3(forward.z, 0f, -forward.x));
            }
            Log($"Lantern slot is {side:0.00} m to the right (fixed position {slot.localPos.x:0.00})");
            return side >= 0f ? "Holster_Lantern" : "Holster_Lantern_L";
        }

        private static void Holster(string key)
        {
            if (Me.hp > 0 && Now - playerSince > 1f && Cooldown(key, 0.2f)) Suit.PlaybackHaptics(key);
        }

        // Now, or in the frame before
        private static bool HandHasOrHad(ThingType type)
        {
            for (int hand = 0; hand < 2; hand++)
            {
                if (hands[hand].holding && hands[hand].type == type) return true;
                if (IsMyGrabber(grabber[hand]) && Things.Is(Things.At(grabber[hand])->grabber.heldGrabbableGI, type)) return true;
            }
            return false;
        }

        #endregion

        #region Hands: grabbing, throwing, melee, bow, drinking

        private class HandState
        {
            public GenerationalIndex item;
            public ThingType type;
            public bool holding;
            public bool newWeapon;      // take over the timestamps of the weapon first
            public float hitTime, parryTime, blockTime, shotTime;
            public bool touching;
            public float topSpeed, topSpeedTime;
            public int drawSteps;
            public ConsumableThing.StateFlags consumableState;
        }

        private static readonly HandState[] hands = { new HandState(), new HandState() };
        private const float ThrowSpeed = 3f; // m/s

        private static void ResetHand(int hand) => hands[hand] = new HandState();

        private static bool IsGrabbable(ThingType type)
        {
            switch (type)
            {
                case ThingType.MeleeWeapon: case ThingType.Bow: case ThingType.Consumable: case ThingType.Sidearm:
                case ThingType.Lantern: case ThingType.Pickable: case ThingType.Trinket:
                    return true;
                default:
                    return false;
            }
        }

        private static void UpdateHand(int hand)
        {
            if (!IsMyGrabber(grabber[hand])) return;
            HandState state = hands[hand];
            GenerationalIndex item = Things.At(grabber[hand])->grabber.heldGrabbableGI;
            bool holding = Things.Exists(item);

            if (holding != state.holding || (holding && !Things.Same(item, state.item)))
            {
                if (state.holding) Released(hand, state);
                state.item = item;
                state.holding = holding;
                state.type = holding ? Things.Get(item)->type : ThingType.None;
                state.newWeapon = true;
                state.topSpeed = 0f;
                state.consumableState = 0;
                state.touching = false;
                state.drawSteps = 0;
                if (holding) Grabbed(hand, item);
            }
            if (!holding) return;

            switch (Things.Get(item)->type)
            {
                case ThingType.MeleeWeapon: UpdateWeapon(hand, state); break;
                case ThingType.Bow: UpdateBow(hand, state); break;
                case ThingType.Consumable: UpdateDrinking(state); break;
            }
            state.newWeapon = false;
        }

        private static void Grabbed(int hand, GenerationalIndex item)
        {
            ThingType type = Things.Get(item)->type;
            Log($"{HandName(hand)} hand grabbed {type}");
            if (Now - playerSince < 1f) return;

            HandState other = hands[1 - hand];
            bool inOtherHand = other.holding && Things.Same(other.item, item);
            bool fromSlot = Now - takenTime < 0.3f;
            if (!inOtherHand)
            {
                // The bow has no inventory slot. It only exists while it is held, and is created when reaching over the shoulder.
                if (type == ThingType.Bow) { Holster(BowKey()); return; }
                if (type == ThingType.MeleeWeapon && fromSlot && takenType == InventorySlot.InventorySlotType.Weapon)
                {
                    Suit.PlaybackHaptics("Summon_Melee" + suffix[hand]);
                    return;
                }
                // These have their effect already, see UpdateInventory()
                if (type == ThingType.Lantern && fromSlot && takenType == InventorySlot.InventorySlotType.Lantern) return;
                if (type == ThingType.Consumable && fromSlot && takenType == InventorySlot.InventorySlotType.Consumable) return;
            }
            Suit.PlaybackHaptics("Grab" + suffix[hand]);
        }

        private static void Released(int hand, HandState state)
        {
            GenerationalIndex item = state.item;
            HandState other = hands[1 - hand];
            if (other.holding && Things.Same(other.item, item)) return; // still in the other hand
            if (state.type == ThingType.Bow) Holster(BowKey());
            if (!Things.Exists(item) || !IsGrabbable(Things.Get(item)->type))
            {
                Log($"{HandName(hand)} hand released {state.type}, it is gone now"); // the bow, or something collected
                return;
            }
            GrabbableComponent* grabbable = &Things.Get(item)->lantern.grabbableComponent; // same position in memory for all grabbable types
            bool inSlot = Things.Exists(grabbable->inventorySlotGI);
            float speed = V(grabbable->velocity).magnitude;
            bool thrown = !inSlot && speed > ThrowSpeed;
            Log($"{HandName(hand)} hand released {Things.Get(item)->type} at {speed:0.0} m/s" + (inSlot ? " into a slot" : thrown ? " -> throw" : ""));
            if (thrown) Suit.PlaybackHaptics("Throw" + suffix[hand], Mathf.Clamp(speed / 8f, 0.5f, 1f));
        }

        // The game writes down when a weapon last hit, parried or got blocked. A two-handed weapon is held by
        // both hands, so this runs for both of them.
        private static void UpdateWeapon(int hand, HandState state)
        {
            ref MeleeWeaponThing weapon = ref Things.Get(state.item)->meleeWeapon;
            bool hit = weapon.hitSomethingTimestamp > state.hitTime;
            bool parried = weapon.latestParryTimetamp > state.parryTime;
            bool blocked = weapon.blockedTimestamp > state.blockTime;
            state.hitTime = weapon.hitSomethingTimestamp;
            state.parryTime = weapon.latestParryTimetamp;
            state.blockTime = weapon.blockedTimestamp;
            bool touching = Game.IsWeaponTouching(hand, state.item);
            bool newTouch = touching && !state.touching;
            state.touching = touching;

            // The collision itself slows the weapon down, so remember the speed right before it
            float speed = V(weapon.grabbableComponent.velocity).magnitude;
            if (speed >= state.topSpeed || Now - state.topSpeedTime > 0.2f)
            {
                state.topSpeed = speed;
                state.topSpeedTime = Now;
            }
            if (state.newWeapon) return;

            string key = parried ? "Parry" : blocked ? "Blocked" : hit ? "Melee" : null;
            if (key != null)
            {
                Log($"{HandName(hand)} weapon: hit {hit}, parried {parried}, blocked {blocked}, combo {weapon.damageComboCount}");
                if (Cooldown("weapon" + key + hand, 0.08f)) Suit.PlaybackHaptics(key + suffix[hand]);
                cooldowns["touch" + hand] = Now;
            }
            else if (newTouch) Touch(hand, state, 0f, "is touching something");
        }

        // From the collision hook in Crossings_bhaptics.cs: walls, stones, trees, ... (enemies are not hit by physics)
        public static void WeaponCollision(GenerationalIndex weapon, float speed, string with)
        {
            if (!hasPlayer) return;
            for (int hand = 0; hand < 2; hand++)
            {
                HandState state = hands[hand];
                if (state.holding && !state.newWeapon && Things.Same(state.item, weapon)) Touch(hand, state, speed, "collided with " + with);
            }
        }

        // The same effect as for hitting an enemy, but softer. Called for the hook and for the state of the weapon,
        // the cooldown makes sure that one contact is only played once.
        private static void Touch(int hand, HandState state, float collisionSpeed, string what)
        {
            float speed = Mathf.Max(collisionSpeed, state.topSpeed);
            bool play = speed > 0.8f && Cooldown("touch" + hand, 0.2f);
            if (!play) return;
            Log($"{HandName(hand)} weapon {what}: collision {collisionSpeed:0.0} m/s, weapon {state.topSpeed:0.0} m/s");
            Suit.PlaybackHaptics("Melee" + suffix[hand], Mathf.Clamp(0.3f + speed / 8f, 0.4f, 0.9f));
        }

        private static void UpdateBow(int hand, HandState state)
        {
            ref BowThing bow = ref Things.Get(state.item)->bow;
            bool shot = bow.lastShotTime > state.shotTime;
            state.shotTime = bow.lastShotTime;
            // First the hand that holds the bow, the second one pulls the string
            GenerationalIndex holder = bow.grabbableComponent.primaryHeldByGrabberGI;
            bool holdsBow = holder.index == grabber[hand] || !Things.Is(holder, ThingType.Grabber);

            if (holdsBow)
            {
                if (shot && !state.newWeapon)
                {
                    Log($"Bow shot, bow in the {HandName(hand)} hand");
                    Suit.PlaybackHaptics("Shoot_Bow" + suffix[hand]);
                }
            }
            else return;

            // Increasing tension in the pulling arm. The game doesn't count that hand as holding anything.
            float progress = Game.BowDrawProgress(state.item);
            int steps = (int)(Mathf.Clamp(progress, 0f, 1f) * 5.01f);
            if (steps > state.drawSteps && Cooldown("draw", 0.05f)) Suit.PlaybackHaptics("Draw_Bow" + suffix[1 - hand], 0.2f + 0.16f * steps, 1f, steps == 5);
            if (steps != state.drawSteps && (steps == 0 || state.drawSteps == 0)) Log($"Bow {(steps == 0 ? "string released" : "is being drawn")}");
            state.drawSteps = steps;
        }

        private static void UpdateDrinking(HandState state)
        {
            var flags = Things.Get(state.item)->consumable.state;
            if (flags != state.consumableState) Log($"Consumable {Things.Get(state.item)->consumable.type}: {state.consumableState} -> {flags}");
            state.consumableState = flags;
            bool drinking = (flags & ConsumableThing.StateFlags.InDrinkingDistance) != 0
                && (flags & (ConsumableThing.StateFlags.Empty | ConsumableThing.StateFlags.Broken)) == 0;
            if (drinking) KeepPlaying("Drinking");
        }

        #endregion

        #region Magic

        private static bool aiming = false;
        private static float mana = 0f;

        // Beams are active as long as the hands are kept in position
        private static void UpdateMagic()
        {
            bool now = Things.Is(Me.aimingMagicGI, ThingType.Magic);
            if (now != aiming) Log(now ? $"Aiming a spell (mana {Me.mana:0.0})" : $"Stopped aiming (mana {Me.mana:0.0})");
            aiming = now;
            if (aiming) KeepPlaying("Magic_Beam");
            if (Me.mana < mana - 0.5f && !firstFrame) Log($"Mana {mana:0.0} -> {Me.mana:0.0}");
            if (!firstFrame && Me.mana > mana)
            {
                // Potions and pickups, but not a slow regeneration
                bool play = Me.mana > mana + 0.5f && Me.hp > 0 && Now - revivedTime > 1f && Cooldown("mana", 1f);
                if (play || (int)Me.mana > (int)mana) Log($"Mana {mana:0.00} -> {Me.mana:0.00}" + (play ? "" : " (not played)"));
                if (play) Suit.PlaybackHaptics("Mana");
            }
            mana = Me.mana;
        }

        #endregion

        #region New things: spells, explosions

        // Spells and effects in the world at the last frame
        private static HashSet<uint> known = new HashSet<uint>();
        private static HashSet<uint> nextKnown = new HashSet<uint>();
        private static float explosionTime = -10f;
        private static Vector3 explosionDirection = Vector3.zero;

        private static void UpdateNewThings()
        {
            nextKnown.Clear();
            for (int i = 0; i < Things.Count; i++)
            {
                Thing* thing = Things.At(i);
                if (thing->type != ThingType.Magic && thing->type != ThingType.OneShotEffect) continue;
                uint key = Things.Key(Things.IndexOf(i));
                nextKnown.Add(key);
                if (firstFrame || known.Contains(key)) continue;
                if (thing->type == ThingType.Magic) NewSpell(ref thing->magic);
                else NewEffect(ref thing->oneShotEffect);
            }
            (known, nextKnown) = (nextKnown, known);
        }

        private static void NewSpell(ref MagicThing magic)
        {
            if (!Things.Same(magic.playerGI, playerGI)) return; // the other player in co-op
            string gesture = Game.SpellGesture(magic.id, out bool found);
            Log($"Cast a spell: {gesture}{(found ? "" : " (not found in the lists of the game)")} (id {magic.id}, mana {Me.mana:0.0})");
            if (Cooldown("cast", 0.2f)) Suit.PlaybackHaptics("Cast_" + gesture);
        }

        private static void NewEffect(ref OneShotEffectThing effect)
        {
            Vector3 toEffect = V(effect.rt.pos) - V(Me.position);
            float distance = toEffect.magnitude;
            switch (effect.effectType)
            {
                case OneShotEffect.EffectType.Explode:
                case OneShotEffect.EffectType.ElectricExplode:
                case OneShotEffect.EffectType.FireExplode:
                case OneShotEffect.EffectType.IceExplode:
                case OneShotEffect.EffectType.PoisonExplode:
                case OneShotEffect.EffectType.FireExplodeSmall:
                case OneShotEffect.EffectType.ElectricExplodeSmall:
                case OneShotEffect.EffectType.LightningStrike:
                case OneShotEffect.EffectType.MatriarchJumpLand:
                case OneShotEffect.EffectType.NornHandSlam:
                    if (distance > 12f) return;
                    Log($"{effect.effectType} at {distance:0.0} m");
                    explosionTime = distance < 5f ? Now : explosionTime;
                    explosionDirection = toEffect;
                    if (Cooldown("explosion", 0.15f)) Suit.PlayBackHit("Explosion", AngleOf(toEffect), 0f, Mathf.Clamp(1.1f - distance / 12f, 0.1f, 1f));
                    break;

                case OneShotEffect.EffectType.ManaDepleted:
                    if (!Things.Same(effect.targetGI1, playerGI) && !Things.Same(effect.targetGI2, playerGI)) return;
                    Log($"Not enough mana ({Me.mana:0.0})");
                    if (Cooldown("nomana", 0.5f)) Suit.PlaybackHaptics("No_Mana");
                    break;
            }
        }

        #endregion
    }
}
