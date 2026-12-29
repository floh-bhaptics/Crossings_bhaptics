using MelonLoader;
using MelonLoader.Utils;
using MyBhapticsTactsuit;
using System;
using System.IO;
using System.Reflection;

[assembly: MelonInfo(typeof(Crossings_bhaptics.Crossings_bhaptics), "Crossings_bhaptics", Crossings_bhaptics.Crossings_bhaptics.ModVersion, "Florian Fahrenberger")]
[assembly: AssemblyVersion(Crossings_bhaptics.Crossings_bhaptics.ModVersion)]
[assembly: AssemblyFileVersion(Crossings_bhaptics.Crossings_bhaptics.ModVersion)]
[assembly: MelonGame("Neat Corporation", "Crossings")]

// This mod has no Harmony patches on purpose. The game logic is not in the usual MonoBehaviours, but in static methods
// working on an array of structs (see GameState.cs). Most of the interesting ones are inlined by the compiler (a patch is
// never called), and the others run for all players, and only on the machine that hosts the session.
// So PlayerHaptics looks at the local player in that array once per frame, and compares it with the frame before.

namespace Crossings_bhaptics
{
    public class Crossings_bhaptics : MelonMod
    {
        public const string ModVersion = "0.9.0";

        public static TactsuitVR tactsuitVr;

        private static MelonPreferences_Entry<bool> logEvents;

        public override void OnInitializeMelon()
        {
            // Own file instead of MelonPreferences.cfg, so it is easy to find
            var settings = MelonPreferences.CreateCategory("Crossings_bhaptics");
            settings.SetFilePath(Path.Combine(MelonEnvironment.UserDataDirectory, "Crossings_bhaptics.ini"), true, false);
            logEvents = settings.CreateEntry("LogHapticEvents", true, "Log haptic events", "Log every played bHaptics event and what triggered it (for debugging)");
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
    }
}
