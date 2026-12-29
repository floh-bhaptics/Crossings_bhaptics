using System;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

using Il2Cpp;                   // CrossingsController, CrossingsPresentation, the views
using Il2CppCrossingsSim;       // Sim, Thing, GenerationalIndex, Player, Magic

namespace Crossings_bhaptics
{
    // The whole game world is one big array of "Things": plain structs without any classes or game objects.
    // A player, his two hands (grabbers), a sword, a troll, an explosion: each is one entry of that array.
    // Things point to each other with a GenerationalIndex: the position in the array, plus a generation that
    // goes up when the entry is reused for something else.
    internal static unsafe class Things
    {
        private static byte* first = null;
        private static int stride = 0;

        public static int Count { get; private set; }

        public static void Set(IntPtr firstElement, int elementSize, int count)
        {
            first = (byte*)firstElement;
            stride = elementSize;
            Count = first == null || elementSize <= 0 ? 0 : count;
        }

        public static Thing* At(int index) => (Thing*)(first + (long)index * stride);

        public static Thing* Get(GenerationalIndex gi) => At(gi.index);

        public static bool Exists(GenerationalIndex gi)
        {
            if (gi.index == 0 && gi.generation == 0) return false; // "nothing"
            if (gi.index >= Count) return false;
            Thing* thing = At(gi.index);
            return thing->generation == gi.generation && thing->type != ThingType.None;
        }

        public static bool Is(GenerationalIndex gi, ThingType type) => Exists(gi) && Get(gi)->type == type;

        public static GenerationalIndex IndexOf(int index)
        {
            GenerationalIndex gi = default;
            gi.index = (ushort)index;
            gi.generation = At(index)->generation;
            return gi;
        }

        // Not using the == of GenerationalIndex, that one is a call into the game
        public static uint Key(GenerationalIndex gi) => gi.index | ((uint)gi.generation << 16);

        public static bool Same(GenerationalIndex a, GenerationalIndex b) => a.index == b.index && a.generation == b.generation;
    }

    // Everything that needs a call into the game
    internal static class Game
    {
        public static string Source { get; private set; } = "none";
        public static float Now => Time.realtimeSinceStartup;

        private static int elementSize = 0;

        // Size of one array element in the game's memory
        private static int ElementSize
        {
            get
            {
                if (elementSize > 0) return elementSize;
                uint align = 0;
                elementSize = IL2CPP.il2cpp_class_value_size(Il2CppClassPointerStore<Thing>.NativeClassPtr, ref align);
                return elementSize;
            }
        }

        // Finds the array the game currently displays, and the local player in it. The displayed one is the right one in
        // every situation: as the guest in co-op, the world isn't simulated on this machine at all.
        public static bool Refresh(out GenerationalIndex player)
        {
            player = default;
            var controller = CrossingsController.instance;
            if (!IsAlive(controller)) { Source = "none (no CrossingsController)"; return false; }
            player = CrossingsController.GetPlayerGI();

            if (Use(CrossingsPresentation.deserializedThings, CrossingsPresentation.deserializedThingCount, player))
            {
                Source = "presentation";
                return true;
            }
            if (Use(Sim.things, Sim.thingCount, player))
            {
                Source = "simulation";
                return true;
            }
            Source = "none (player not in the world)";
            return false;
        }

        private static bool Use(Il2CppStructArray<Thing> array, int count, GenerationalIndex player)
        {
            if (array == null) return false;
            int length = array.Length;
            if (count <= 0 || count > length) count = length;
            Things.Set(IntPtr.Add(array.Pointer, 4 * IntPtr.Size), ElementSize, count);
            return Things.Is(player, ThingType.Player);
        }

        // For the log, to find out what is wrong if the mod doesn't find the player
        public static unsafe string Describe()
        {
            string Array(string name, Il2CppStructArray<Thing> array, int count)
                => array == null ? $"{name}: null" : $"{name}: {count} of {array.Length}";

            var gi = CrossingsController.GetPlayerGI();
            string type = gi.index < Things.Count ? $"{Things.Get(gi)->type}, generation {Things.Get(gi)->generation}" : "outside of the array";
            return $"source {Source}, player {gi.index} (generation {gi.generation}) is {type}, "
                + Array("presentation", CrossingsPresentation.deserializedThings, CrossingsPresentation.deserializedThingCount) + ", "
                + Array("simulation", Sim.things, Sim.thingCount)
                + $", element size {ElementSize} (expected {sizeof(Thing)})";
        }

        public static int MaxHealth(GenerationalIndex player) => Player.GetMaxHP(player, Source == "presentation");

        public static bool TryGetCameraForward(out Vector3 forward)
        {
            forward = Vector3.forward;
            var controller = CrossingsController.instance;
            var camera = IsAlive(controller) ? controller.m_headCamera : null;
            if (!IsAlive(camera)) camera = Camera.main;
            if (!IsAlive(camera)) return false;
            forward = camera.transform.forward;
            return true;
        }

        public static bool IsBowOnLeftShoulder()
        {
            var controller = CrossingsController.instance;
            return !IsAlive(controller) || controller.IsBowOnLeftShoulder();
        }

        // ----- Views: the game objects showing a Thing. They are taken from a pool, so check if it is still the right one. -----

        private static bool TryGetView(GenerationalIndex gi, out ThingView view)
        {
            view = null;
            var presentation = CrossingsPresentation.instance;
            return IsAlive(presentation) && presentation.TryGetView(gi, out view) && IsAlive(view);
        }

        private static readonly MeleeWeaponView[] weaponView = new MeleeWeaponView[2];
        private static readonly float[] nextWeaponSearch = new float[2];
        private static BowView bowView = null;
        private static float nextBowSearch = 0f;

        // The weapon touches the environment (walls, trees, ...)
        public static bool IsWeaponTouching(int hand, GenerationalIndex weapon)
        {
            var view = weaponView[hand];
            if (!IsAlive(view) || !Things.Same(view.gi, weapon))
            {
                weaponView[hand] = view = null;
                if (Now < nextWeaponSearch[hand]) return false;
                nextWeaponSearch[hand] = Now + 0.5f;
                if (TryGetView(weapon, out var found)) weaponView[hand] = view = found.TryCast<MeleeWeaponView>();
                if (view == null) return false;
            }
            return view.m_isColliding;
        }

        // How far the bow is drawn, 0 to 1
        public static float BowDrawProgress(GenerationalIndex bow)
        {
            if (!IsAlive(bowView) || !Things.Same(bowView.gi, bow))
            {
                bowView = null;
                if (Now < nextBowSearch) return 0f;
                nextBowSearch = Now + 0.5f;
                if (TryGetView(bow, out var found)) bowView = found.TryCast<BowView>();
                if (bowView == null) return 0f;
            }
            return bowView.drawProgress;
        }

        // ----- Spells: which of the three gestures a spell belongs to -----

        public static string SpellGesture(int magicId, out bool found)
        {
            found = true;
            if (Contains(Magic.liftUpgradeToThingTypeId, magicId)) return "Lift";
            if (Contains(Magic.squishUpgradeToThingTypeId, magicId)) return "Squish";
            found = Contains(Magic.pushUpgradeToThingTypeId, magicId);
            return "Push";
        }

        private static bool Contains(Il2CppStructArray<ThingTypeId> types, int magicId)
        {
            if (types == null) return false;
            for (int i = 0; i < types.Length; i++)
            {
                var typeId = types[i];
                if (typeId.type == ThingType.Magic && typeId.id == magicId) return true;
            }
            return false;
        }

        private static bool IsAlive(UnityEngine.Object obj)
        {
            try { return obj != null && obj; }
            catch { return false; }
        }
    }
}
