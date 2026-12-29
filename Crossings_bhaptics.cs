using HarmonyLib;
using MelonLoader;
using MelonLoader.Utils;
using MyBhapticsTactsuit;
using System;
using System.IO;
using System.Reflection;
using UnityEngine;

using Il2Cpp;                   // MeleeWeaponView, StatusEffect
using Il2CppCrossingsSim;       // Player, GenerationalIndex

[assembly: MelonInfo(typeof(Crossings_bhaptics.Crossings_bhaptics), "Crossings_bhaptics", Crossings_bhaptics.Crossings_bhaptics.ModVersion, "Florian Fahrenberger")]
[assembly: AssemblyVersion(Crossings_bhaptics.Crossings_bhaptics.ModVersion)]
[assembly: AssemblyFileVersion(Crossings_bhaptics.Crossings_bhaptics.ModVersion)]
[assembly: MelonGame("Neat Corporation", "Crossings")]

// This mod has only two Harmony patches on purpose. The game logic is not in the usual MonoBehaviours, but in static methods
// working on an array of structs (see GameState.cs). Most of the interesting ones are inlined by the compiler (a patch is
// never called), and the others run for all players, and only on the machine that hosts the session.
// So PlayerHaptics looks at the local player in that array once per frame, and compares it with the frame before.
// The exceptions:
// - Hitting walls and stones is real Unity physics, and Unity calls OnCollisionEnter itself.
// - ChangeHealth knows the attacker. As the guest in co-op it is not called, then the mod has to guess.

namespace Crossings_bhaptics
{
    public class Crossings_bhaptics : MelonMod
    {
        public const string ModVersion = "1.0.0";

        public static TactsuitVR tactsuitVr;

        private static MelonPreferences_Entry<bool> logEvents;

        public override void OnInitializeMelon()
        {
            // Own file instead of MelonPreferences.cfg, so it is easy to find
            var settings = MelonPreferences.CreateCategory("Crossings_bhaptics");
            settings.SetFilePath(Path.Combine(MelonEnvironment.UserDataDirectory, "Crossings_bhaptics.ini"), true, false);
            logEvents = settings.CreateEntry("LogHapticEvents", false, "Log haptic events", "Log every played bHaptics event and what triggered it (for debugging)");
            settings.SaveToFile(false);
            TactsuitVR.LogEvents = logEvents.Value;

            // the startup heartbeat is played by TactsuitVR as soon as the bHaptics Player is connected
            tactsuitVr = new TactsuitVR();
        }

        public override void OnUpdate()
        {
            if (tactsuitVr != null) PlayerHaptics.Update();
        }

        public override void OnApplicationQuit()
        {
            tactsuitVr?.StopThreads();
        }

        [HarmonyPatch(typeof(MeleeWeaponView), "OnCollisionEnter")]
        public class bhaptics_WeaponCollision
        {
            private static bool reported = false;

            [HarmonyPostfix]
            public static void Postfix(MeleeWeaponView __instance, Collision collision)
            {
                if (tactsuitVr == null) return;
                try
                {
                    var other = collision.gameObject;
                    PlayerHaptics.WeaponCollision(__instance.gi, collision.relativeVelocity.magnitude, other != null ? other.name : "?");
                }
                catch (Exception e)
                {
                    if (!reported) MelonLogger.Warning($"WeaponCollision failed: {e}");
                    reported = true;
                }
            }
        }

        [HarmonyPatch(typeof(Player), "ChangeHealth")]
        public class bhaptics_ChangeHealth
        {
            private static bool reported = false;

            [HarmonyPrefix]
            public static void Prefix(GenerationalIndex playerGI, float change, GenerationalIndex hitterGI, StatusEffect.Type damageSourceType)
            {
                if (tactsuitVr == null || change >= 0f) return;
                try { PlayerHaptics.HealthTaken(playerGI, hitterGI, damageSourceType); }
                catch (Exception e)
                {
                    if (!reported) MelonLogger.Warning($"ChangeHealth failed: {e}");
                    reported = true;
                }
            }
        }
    }
}
