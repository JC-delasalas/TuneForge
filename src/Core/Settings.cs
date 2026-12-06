using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace TuneForge.Core
{
    /// <summary>
    /// User preferences, stored as JSON in the app's data folder.
    ///
    /// The file is writable by any program running as the user, and the app may read it while
    /// elevated. So every setting is designed to be harmless if tampered with: exclusions can only
    /// make the cleaner delete LESS, and the temp-file age can only be raised above the 24-hour
    /// floor, never lowered below it. Nothing here can add a location to clean.
    /// </summary>
    public static class Settings
    {
        public const int MinTempAgeHours = 24, MaxTempAgeHours = 24 * 30;

        static readonly object Gate = new object();
        static List<string> _excluded;
        static int _tempAge = MinTempAgeHours;
        static int _largeFileMinMb = 500;
        static bool _loaded;

        /// <summary>Set by the self-tests so they never touch the real settings file.</summary>
        public static string FileOverride;

        static string FilePath { get { return FileOverride ?? Path.Combine(AppPaths.DataDir, "settings.json"); } }

        static void Load()
        {
            if (_loaded) return;
            lock (Gate)
            {
                if (_loaded) return;
                _excluded = new List<string>();
                try
                {
                    if (File.Exists(FilePath))
                    {
                        JavaScriptSerializer js = new JavaScriptSerializer();
                        Dictionary<string, object> d = js.DeserializeObject(File.ReadAllText(FilePath, Encoding.UTF8)) as Dictionary<string, object>;
                        if (d != null)
                        {
                            object v;
                            if (d.TryGetValue("excludedPaths", out v) && v is IEnumerable && !(v is string))
                                foreach (object o in (IEnumerable)v)
                                {
                                    string p = SafePath.Normalize(Convert.ToString(o));
                                    if (p.Length > 0 && !Contains(_excluded, p)) _excluded.Add(p);
                                }
                            if (d.TryGetValue("tempMinAgeHours", out v)) _tempAge = Clamp(ToInt(v, MinTempAgeHours), MinTempAgeHours, MaxTempAgeHours);
                            if (d.TryGetValue("largeFileMinMb", out v)) _largeFileMinMb = Clamp(ToInt(v, 500), 50, 100000);
                        }
                    }
                }
                catch { } // an unreadable settings file means defaults, which are the safe values
                _loaded = true;
            }
        }

        static int ToInt(object v, int fallback) { try { return Convert.ToInt32(v); } catch { return fallback; } }
        static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }

        static bool Contains(List<string> list, string p)
        {
            foreach (string s in list) if (string.Equals(s, p, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static void Save()
        {
            try
            {
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["excludedPaths"] = _excluded.ToArray();
                d["tempMinAgeHours"] = _tempAge;
                d["largeFileMinMb"] = _largeFileMinMb;
                File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(d), Encoding.UTF8);
            }
            catch { }
        }

        /// <summary>Forgets cached values so the next read loads the file again (used by tests).</summary>
        public static void Reload() { lock (Gate) { _loaded = false; _tempAge = MinTempAgeHours; _largeFileMinMb = 500; } }

        /// <summary>Folders and files the cleaner must never delete from, on top of the built-in rules.</summary>
        public static List<string> ExcludedPaths
        {
            get { Load(); lock (Gate) return new List<string>(_excluded); }
        }

        /// <summary>True when the path is an excluded folder or file, or lies inside an excluded folder.</summary>
        public static bool IsExcluded(string path)
        {
            Load();
            if (_excluded.Count == 0) return false;
            lock (Gate)
            {
                foreach (string ex in _excluded) if (SafePath.IsSameOrUnder(path, ex)) return true;
            }
            return false;
        }

        public static bool AddExclusion(string path, out string error)
        {
            Load();
            error = null;
            string p = SafePath.Normalize((path ?? "").Trim().Trim('"'));
            if (p.Length == 0) { error = "Enter a full path such as C:\\Users\\you\\AppData\\Local\\SomeApp\\Cache."; return false; }
            if (!Directory.Exists(p) && !File.Exists(p)) { error = "That folder or file does not exist."; return false; }
            lock (Gate)
            {
                if (Contains(_excluded, p)) { error = "That location is already excluded."; return false; }
                _excluded.Add(p);
                _excluded.Sort(StringComparer.OrdinalIgnoreCase);
                Save();
            }
            History.Add("Settings", "Excluded from cleaning: " + p);
            return true;
        }

        public static void RemoveExclusion(string path)
        {
            Load();
            lock (Gate)
            {
                _excluded.RemoveAll(delegate(string s) { return string.Equals(s, path, StringComparison.OrdinalIgnoreCase); });
                Save();
            }
            History.Add("Settings", "No longer excluded: " + path);
        }

        /// <summary>How long a temp file must be untouched before it may be cleaned. Never below 24 hours.</summary>
        public static int TempMinAgeHours
        {
            get { Load(); return _tempAge; }
            set { Load(); lock (Gate) { _tempAge = Clamp(value, MinTempAgeHours, MaxTempAgeHours); Save(); } }
        }

        public static int LargeFileMinMb
        {
            get { Load(); return _largeFileMinMb; }
            set { Load(); lock (Gate) { _largeFileMinMb = Clamp(value, 50, 100000); Save(); } }
        }
    }
}
