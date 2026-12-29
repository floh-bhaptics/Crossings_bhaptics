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

        #region Health and damage

        private static int health = 0;
        private static int maxHealth = 0;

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
                    Suit.PlaybackHaptics("Revived");
                }
                else if (now < before && now > 0) Damaged(before, now);
                else if (now > before)
                {
                    Log($"Healed: health {before} -> {now} of {maxHealth}");
                    if (Cooldown("heal", 1f)) Suit.PlaybackHaptics("Heal");
                }
            }

            if (health > 0 && health < 0.3f * maxHealth) Suit.StartHeartBeat();
            else Suit.StopHeartBeat();
        }

        private static void Damaged(int before, int now)
        {
            bool found = FindAttacker(out Vector3 direction, out string source, out bool certain);
            bool fire = (statusMask & Bit(StatusEffect.Type.Fire)) != 0;
            bool poison = (statusMask & Bit(StatusEffect.Type.Poison)) != 0;
            string info = $"Damage: health {before} -> {now} of {maxHealth}, status effects {StatusNames(statusMask)}, ";

            // Fire and poison take health bit by bit. An enemy standing nearby has nothing to do with that.
            if ((fire || poison) && !certain)
            {
                Log(info + $"from {(fire ? "fire" : "poison")}" + (found ? $" (not from {source})" : ""));
                Suit.PlaybackHaptics(fire ? "Burning" : "Poisoned");
                return;
            }
            // Always only one of the two events
            if (found)
            {
                float angle = AngleOf(direction);
                Log(info + $"angle {angle:0}, from {source}");
                Suit.PlayBackHit("Impact", angle, 0f);
            }
            else
            {
                Log(info + "no attacker found");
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

        // The state only tells that health was lost, not why. So look for what is most likely hitting the player right now:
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

        private static int dashState = 0;
        private static bool grounded = true;
        private static float airborneSince = 0f;
        private static float fallSpeed = 0f;
        private static Vector3 position = Vector3.zero;

        private static void UpdateMovement()
        {
            ref PlayerThing me = ref Me;

            int dash = Game.DashState();
            if (dash != dashState && !firstFrame)
            {
                Log($"Dash state {dashState} -> {dash} (speed {Flat(V(me.velocity)).magnitude:0.0} m/s)");
                if (dash != 0 && dashState == 0) Dash();
            }
            dashState = dash;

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

        private static void Dash()
        {
            if (Cooldown("dash", 0.3f)) Suit.PlaybackHaptics("Dash");
        }

        #endregion

        #region Upgrades

        private static int level = 0;
        private static int spellUpgrades = 0;
        private static bool sequenceParried = false;

        private static void UpdateUpgrades()
        {
            ref PlayerThing me = ref Me;
            int upgrades = (int)me.pushUpgradeType | ((int)me.liftUpgradeType << 8) | ((int)me.squishUpgradeType << 16);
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
        private static GenerationalIndex takenFromSlot;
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
                if (!added) { takenFromSlot = before; takenTime = Now; }
                string location = SlotLocation(ref slot);
                Log($"{(added ? Things.Get(content)->type + " into" : "Item taken from")} slot {slot.inventorySlotType} ({location})");
                // Not for the equipment that is put into the slots on start
                if (Now - playerSince > 2f && Me.hp > 0 && Cooldown("holster" + location, 0.2f)) Suit.PlaybackHaptics("Holster" + location);
            }
        }

        // Where the slot is, seen from the head
        private static string SlotLocation(ref InventorySlotThing slot)
        {
            Vector3 offset = V(slot.rt.pos) - V(Me.headTransform.pos);
            if (!Game.TryGetCameraForward(out Vector3 forward)) forward = Vector3.forward;
            forward = Flat(forward).normalized;
            float side = Vector3.Dot(offset, new Vector3(forward.z, 0f, -forward.x)); // positive = right
            Log($"Slot {slot.inventorySlotType}: {side:0.00} m to the right of the head, height {offset.y:0.00} m, local position {slot.localPos.x:0.00} / {slot.localPos.y:0.00} / {slot.localPos.z:0.00}");
            return (offset.y > -0.45f ? "_Shoulder" : "_Hip") + suffix[side > 0f ? 1 : 0];
        }

        #endregion

        #region Hands: grabbing, throwing, melee, bow, drinking

        private class HandState
        {
            public GenerationalIndex item;
            public bool holding;
            public bool newWeapon;      // take over the timestamps of the weapon first
            public float hitTime, parryTime, blockTime, shotTime;
            public bool touching;
            public int drawSteps;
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
                if (state.holding) Released(hand, state.item);
                state.item = item;
                state.holding = holding;
                state.newWeapon = true;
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
            Log($"{HandName(hand)} hand grabbed {Things.Get(item)->type}");
            // Taking something out of the inventory has its own effect
            if (Things.Same(item, takenFromSlot) && Now - takenTime < 0.3f) return;
            foreach (GenerationalIndex content in slotContent.Values) if (Things.Same(item, content)) return;
            if (Now - playerSince > 1f) Suit.PlaybackHaptics("Grab" + suffix[hand]);
        }

        private static void Released(int hand, GenerationalIndex item)
        {
            if (!Things.Exists(item) || !IsGrabbable(Things.Get(item)->type)) return;
            HandState other = hands[1 - hand];
            if (other.holding && Things.Same(other.item, item)) return; // still in the other hand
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
            if (state.newWeapon) return;

            string key = parried ? "Parry" : blocked ? "Blocked" : hit ? "Melee" : null;
            if (key != null)
            {
                Log($"{HandName(hand)} weapon: hit {hit}, parried {parried}, blocked {blocked}, combo {weapon.damageComboCount}");
                if (Cooldown("weapon" + key + hand, 0.08f)) Suit.PlaybackHaptics(key + suffix[hand]);
                cooldowns["touch" + hand] = Now;
            }
            else if (newTouch)
            {
                // Walls, trees, ... : the same effect as a hit, but softer
                float speed = V(weapon.grabbableComponent.velocity).magnitude;
                Log($"{HandName(hand)} weapon touches something at {speed:0.0} m/s");
                if (speed > 0.5f && Cooldown("touch" + hand, 0.25f)) Suit.PlaybackHaptics("Melee" + suffix[hand], Mathf.Clamp(speed / 10f, 0.2f, 0.6f));
            }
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
                return;
            }

            // Increasing tension in the pulling arm
            float progress = Game.BowDrawProgress(state.item);
            int steps = (int)(Mathf.Clamp(progress, 0f, 1f) * 5.01f);
            if (steps > state.drawSteps && Cooldown("draw", 0.05f)) Suit.PlaybackHaptics("Draw_Bow" + suffix[hand], 0.2f + 0.16f * steps, 1f, steps == 5);
            state.drawSteps = steps;
        }

        private static void UpdateDrinking(HandState state)
        {
            var flags = Things.Get(state.item)->consumable.state;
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
            string gesture = Game.SpellGesture(magic.id);
            Log($"Cast a spell: {gesture} (id {magic.id}, mana {Me.mana:0.0})");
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

                case OneShotEffect.EffectType.JerkDodge:
                    if (distance > 2.5f) return;
                    Log($"Dodge at {distance:0.0} m");
                    Dash();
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
