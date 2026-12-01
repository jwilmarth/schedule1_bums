using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using MelonLoader.Utils;

namespace Bums
{
    /// <summary>Tunables, from UserData\Bums.json (created with defaults on first run).</summary>
    public class Settings
    {
        public float HireCost { get; set; } = 100f;
        /// <summary>Player's share of recycling revenue (0..1). The bum keeps the rest.</summary>
        public float PlayerShare { get; set; } = 0.5f;
        /// <summary>Multiplies each trash item's recycling value.</summary>
        public float RevenueMultiplier { get; set; } = 1f;
        public int MaxHired { get; set; } = 10;
        /// <summary>How often the mod considers spawning a wandering (unhired) bum near you.</summary>
        public float SpawnCheckMinutes { get; set; } = 4f;
        public float SpawnChance { get; set; } = 0.4f;
        /// <summary>Unhired bums wander off after this long.</summary>
        public float WanderMinutes { get; set; } = 12f;
        /// <summary>Off-screen: each hired bum collects some trash this often.</summary>
        public float SimIntervalSeconds { get; set; } = 60f;
        public int SimMaxItemsPerInterval { get; set; } = 3;
        /// <summary>Your share is paid to your bank this often (if anything was earned).</summary>
        public float PayoutMinutes { get; set; } = 3f;
        /// <summary>Hired bums appear (and work on screen) within this distance of you.</summary>
        public float ShowDistance { get; set; } = 70f;
        /// <summary>Walking pace (metres per second) of bums you haven't hired (real townspeople walk at about 1.47).</summary>
        public float WanderSpeed { get; set; } = 1.5f;
        /// <summary>Walking pace once hired: brisker, they've got work to do.</summary>
        public float WorkSpeed { get; set; } = 1.85f;
        public float NoticeDistance { get; set; } = 15f;       // bums sharing a patch fight when this close (near you)
        public float OffscreenFightChance { get; set; } = 0.02f; // per minute, per pair sharing a patch, away from you

        public static readonly JsonSerializerOptions Json = new()
        {
            WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
            PropertyNameCaseInsensitive = true,
        };

        public static Settings Load()
        {
            var path = Path.Combine(MelonEnvironment.UserDataDirectory, "Bums.json");
            try
            {
                if (!File.Exists(path)) File.WriteAllText(path, JsonSerializer.Serialize(new Settings(), Json));
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Json) ?? new Settings();
            }
            catch (Exception e)
            {
                Mod.Log.Error($"Could not read {path}: {e.Message}; using defaults.");
                return new Settings();
            }
        }
    }

    /// <summary>One hired bum, as saved.</summary>
    public class HiredBum
    {
        public string Name { get; set; }
        public int Seed { get; set; }               // decides their look
        public string SourceNpc { get; set; }       // whose avatar their body is based on
        public string Region { get; set; }          // part of town they work in (EMapRegion name)
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }
        public int ItemsCollected { get; set; }
        public float Revenue { get; set; }          // total recycling value collected
        public float PlayerEarned { get; set; }     // total paid (or owed) to the player
        public float Pending { get; set; }          // player's share not yet paid out
        public string HiredOn { get; set; }
        public long OutColdUntil { get; set; }      // knocked out until this game minute (GameClock.Now); 0 = awake

        // (a huge value is a leftover real-time stamp from an earlier build: treat as awake)
        public bool IsOutCold() { if (OutColdUntil <= 0 || OutColdUntil > 1_000_000_000L) return false; long now = GameClock.Now(); return now < 0 || now < OutColdUntil; }
    }

    public class SaveData
    {
        public List<HiredBum> Hired { get; set; } = new();
    }

    /// <summary>Per-save storage in UserData\Bums\Saves\&lt;save&gt;.json, following the save the game has loaded.</summary>
    public static class Store
    {
        public static SaveData Data;
        public static string SaveFolder;
        static string _file;
        static bool _dirty;
        static bool _wasSaving;
        static float _lastSinceSave = float.MaxValue;

        static string Dir => Path.Combine(MelonEnvironment.UserDataDirectory, "Bums", "Saves");

        static string KeyFor(string folder)
        {
            var full = Path.GetFullPath(folder).TrimEnd('\\', '/');
            var key = Path.GetFileName(Path.GetDirectoryName(full) ?? "") + "_" + Path.GetFileName(full);
            foreach (var c in Path.GetInvalidFileNameChars()) key = key.Replace(c, '_');
            return key;
        }

        /// <returns>true if the loaded save changed.</returns>
        public static bool Track(string folder)
        {
            if (string.IsNullOrEmpty(folder)) folder = null;
            if (string.Equals(folder, SaveFolder, StringComparison.OrdinalIgnoreCase)) return false;
            // Leaving or reloading a save: unsaved bum changes are dropped, just like the world's.
            _dirty = false;
            SaveFolder = folder;
            Data = null; _file = null;
            if (folder == null) return true;
            _file = Path.Combine(Dir, KeyFor(folder) + ".json");
            try
            {
                Data = File.Exists(_file) ? JsonSerializer.Deserialize<SaveData>(File.ReadAllText(_file), Settings.Json) : new SaveData();
            }
            catch (Exception e)
            {
                Mod.Log.Error($"Could not read {_file}: {e.Message}. Not saving bums for this save (file left untouched).");
                Data = new SaveData(); _file = null;
            }
            Data ??= new SaveData();
            Data.Hired ??= new List<HiredBum>();
            Mod.Log.Msg($"Save loaded: {Data.Hired.Count} hired bum(s)");
            return true;
        }

        public static void MarkDirty() => _dirty = true;

        /// <summary>
        /// Bum state is written only when the game saves (sleeping, manual save), so it always matches the world:
        /// reloading without saving puts both back together (hire money, collected trash, bank payouts).
        /// </summary>
        public static void Tick()
        {
            try
            {
                var sm = Il2CppScheduleOne.DevUtilities.PersistentSingleton<Il2CppScheduleOne.Persistence.SaveManager>.Instance;
                if (sm == null) return;
                bool saving = sm.IsSaving;
                float since = sm.SecondsSinceLastSave;
                bool justSaved = (saving && !_wasSaving) || since < _lastSinceSave - 1f;
                _wasSaving = saving;
                _lastSinceSave = since;
                if (justSaved && _dirty) { Mod.Trace("game saved; writing bums"); FlushNow(); }
            }
            catch { }
        }

        public static void FlushNow()
        {
            if (!_dirty) return;
            _dirty = false;
            if (Data == null || _file == null) return;
            try
            {
                Directory.CreateDirectory(Dir);
                var tmp = _file + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Data, Settings.Json));
                File.Move(tmp, _file, true);
            }
            catch (Exception e) { Mod.Log.Error($"Could not write {_file}: {e.Message}"); }
        }
    }
}
