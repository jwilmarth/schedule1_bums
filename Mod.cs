using System;
using System.Collections.Generic;
using System.IO;
using MelonLoader;

[assembly: MelonInfo(typeof(Bums.Mod), "Bums", "0.1.0", "jay")]
[assembly: MelonGame("TVGS", "Schedule I")]

namespace Bums
{
    /// <summary>
    /// Bums: down-on-their-luck townspeople you can hire. Give one $100 and a trash grabber and they'll pick up litter
    /// around Hyland Point, splitting the recycling money with you.
    ///
    /// Uses no Harmony hooks on game code (hooks on functions that can error internally make the game abort).
    /// </summary>
    public class Mod : MelonMod
    {
        public static MelonLogger.Instance Log;
        public static Settings Settings;

        public override void OnInitializeMelon()
        {
            Log = LoggerInstance;
            Log.Msg($"Build from {File.GetLastWriteTime(typeof(Mod).Assembly.Location):yyyy-MM-dd HH:mm}");
            Settings = Settings.Load();
        }

        public override void OnUpdate()
        {
            Step("Save tracking", () =>
            {
                string folder = null;
                try
                {
                    var lm = Il2CppScheduleOne.DevUtilities.PersistentSingleton<Il2CppScheduleOne.Persistence.LoadManager>.Instance;
                    if (lm != null && lm.IsGameLoaded) folder = lm.LoadedGameFolderPath;
                }
                catch { }
                if (Store.Track(folder)) { Trace(folder == null ? "left save" : "save loaded"); BumManager.OnSaveChanged(); }
            });
            Step("Bums", BumManager.Update);
            Step("Bum talk", BumUI.Update);
            Step("Bum Tracker", TrackerApp.Update);
            Step("Bum save", Store.Tick);
        }

        public override void OnGUI() { Step("Bum UI", BumUI.OnGUI); Step("Bum Tracker UI", TrackerApp.OnGUI); }

        // No write on quit: bum state is only written when the game saves, so it never gets ahead of the world.

        // ---- breadcrumbs for crash diagnosis (collapses repeats)
        static string _lastTrace; static float _lastTraceAt;
        public static void Trace(string what)
        {
            try
            {
                float now = UnityEngine.Time.unscaledTime;
                if (what == _lastTrace && now - _lastTraceAt < 2f) return;
                _lastTrace = what; _lastTraceAt = now;
                Log.Msg("[trace] " + what);
            }
            catch { }
        }

        // ---- each per-frame step guarded separately; errors reported at most every 10 s per step
        static readonly Dictionary<string, float> _stepErrorAt = new();
        static void Step(string name, Action action)
        {
            try { action(); }
            catch (Exception e)
            {
                float now = UnityEngine.Time.unscaledTime;
                if (!_stepErrorAt.TryGetValue(name, out var t) || now - t > 10f)
                {
                    _stepErrorAt[name] = now;
                    Log.Error($"{name} failed: {e}");
                }
            }
        }
    }
}
