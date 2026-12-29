using MelonLoader;
using HarmonyLib;
using MyBhapticsTactsuit;
using Il2CppCrossingsSim;
using Il2Cpp;
using UnityEngine;

[assembly: MelonInfo(typeof(Crossings_bhaptics.Crossings_bhaptics), "Crossings_bhaptics", "0.0.1", "Florian Fahrenberger")]
[assembly: MelonGame("Neat Corporation", "Crossings")]

namespace Crossings_bhaptics
{
    public class Crossings_bhaptics: MelonMod
    {
        public static TactsuitVR tactsuitVr = null!;
        public static bool isRightHanded = true;

        public override void OnInitializeMelon()
        {
            tactsuitVr = new TactsuitVR();
            tactsuitVr.PlaybackHaptics("HeartBeat");
        }

        [HarmonyPatch(typeof(Player), "ChangeHealth")]
        public class bhaptics_ChangeHealth
        {
            [HarmonyPrefix]
            public static bool Prefix(float change)
            {
                change = 0f;
                return true;
            }
        }



        /*
        [HarmonyPatch(typeof(PlayerView), "SetPlayerDeathVisuals", new Type[] { typeof(bool), typeof(bool) })]
        public class bhaptics_PlayerDeath
        {
            [HarmonyPostfix]
            public static void Postfix(PlayerView __instance, bool isDead)
            {
                if (isDead) tactsuitVr.PlaybackHaptics("player_death");
            }
        }

        [HarmonyPatch(typeof(PlayerView), "ManagedUpdate", new Type[] {  })]
        public class bhaptics_PlayerUpdate
        {
            [HarmonyPostfix]
            public static void Postfix(PlayerView __instance)
            {
                if (__instance.prevHP < 0.3f * __instance.initialHP) tactsuitVr.StartHeartBeat();
                else tactsuitVr.StopHeartBeat();
            }
        }

        
        [HarmonyPatch(typeof(MeleeWeaponView), "StartGrabLocalPlayer", new Type[] { typeof(bool), typeof(Transform) })]
        public class bhaptics_MeleeGrab
        {
            [HarmonyPostfix]
            public static void Postfix(MeleeWeaponView __instance, bool isRightHand)
            {
                if (isRightHand) isRightHanded = true;
                else isRightHanded = false;
            }
        }
        


        [HarmonyPatch(typeof(MeleeWeaponView), "OnCollisionEnter", new Type[] { typeof(Collision) })]
        public class bhaptics_MeleeCollision
        {
            [HarmonyPostfix]
            public static void Postfix(MeleeWeaponView __instance, Collision collision)
            {
                if (collision.impactForceSum.magnitude < 0.1f) return;
                if (isRightHanded) tactsuitVr.PlaybackHaptics("melee_r");
                else tactsuitVr.PlaybackHaptics("melee_l");
            }
        }

        [HarmonyPatch(typeof(Clearing), "OnUpgradeAcquired")]
        public class bhaptics_ClearingUpgrade
        {
            [HarmonyPostfix]
            public static void Postfix()
            {
                tactsuitVr.PlaybackHaptics("upgrade_l");
                tactsuitVr.PlaybackHaptics("upgrade_r");
            }
        }

        [HarmonyPatch(typeof(UpgradeAltar), "OnUpgradeAcquired")]
        public class bhaptics_AltarUpgrade
        {
            [HarmonyPostfix]
            public static void Postfix()
            {
                tactsuitVr.PlaybackHaptics("upgrade_l");
                tactsuitVr.PlaybackHaptics("upgrade_r");
            }
        }

        [HarmonyPatch(typeof(Bow), "TryShoot")]
        public class bhaptics_ShootBow
        {
            [HarmonyPostfix]
            public static void Postfix()
            {
                tactsuitVr.PlaybackHaptics("shoot_bow_l");
            }
        }


        [HarmonyPatch(typeof(Player), "OnHit", new Type[] { typeof(int), typeof(float), typeof(StatusEffect.Type), typeof(StatusEffect.Type), typeof(GenerationalIndex), typeof(bool) })]
        public class bhaptics_PlayerHit
        {
            [HarmonyPostfix]
            public static void Postfix(int playerIndex, float hpDiff, StatusEffect.Type damageType, StatusEffect.Type statusEffect, GenerationalIndex hitterGI)
            {
                tactsuitVr.LOG("PlayerIndex: " + playerIndex.ToString());
                tactsuitVr.LOG("DamageType: " + damageType.ToString());
                tactsuitVr.PlaybackHaptics("impact");
            }
        }


        /*
        [HarmonyPatch(typeof(PlayerMagic), "TryInitiateMagic")]
        public class bhaptics_CastMagic
        {
            [HarmonyPostfix]
            public static void Postfix()
            {
                //tactsuitVr.PlaybackHaptics("cast_spell");
            }
        }
        */
    }
}
