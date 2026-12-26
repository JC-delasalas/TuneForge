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
        // Boost preferences. Harmless if tampered with: the app list only pre-ticks boxes the user still sees and
        // confirms, protected programs are refused at close time, and service names outside the fixed list are ignored.
        static List<string> _boostApps = new List<string>();
        static List<string> _boostServices;   // null: never chosen, so the defaults apply
        static bool _boostPower = true, _boostReopen, _boostPowerOverridden;
        // Updates of TuneForge itself. Harmless if tampered with: an update is only ever installed when its signature is right.
        static bool _autoUpdate;
        static DateTime _lastUpdateCheck;
        static string _pendingUpdate = "";
        static bool _loaded;

        /// <summary>Set by the self-tests so they never touch the real settings file.</summary>
        public static string FileOverride;

        static string FilePath { get { return FileOverride ?? Path.Combine(AppPaths.UserDataDir, "settings.json"); } }

        /// <summary>
        /// Settings are read-only while the app runs as administrator: an elevated process never writes
        /// into the per-user folder. Change them in standard mode.
        /// </summary>
        public static bool CanChange { get { return FileOverride != null || !Elevation.IsElevated; } }

        public const string ReadOnlyMessage = "Settings can be changed in standard mode only. Close TuneForge and start it normally (not as administrator).";

        /// <summary>
        /// True when a settings file exists but could not be read. The exclusion list is then unknown, so
        /// the cleaner refuses to delete anything until the user resets the settings.
        /// </summary>
        public static bool LoadFailed { get { Load(); return _loadFailed; } }
        static bool _loadFailed;

        static void Load()
        {
            if (_loaded) return;
            lock (Gate)
            {
                if (_loaded) return;
                _excluded = new List<string>();
                _boostApps = new List<string>(); _boostServices = null; _boostPower = true; _boostReopen = false; _boostPowerOverridden = false;
                _autoUpdate = false; _lastUpdateCheck = DateTime.MinValue; _pendingUpdate = "";
                _loadFailed = false;
                try
                {
                    if (File.Exists(FilePath) && Elevation.IsElevated && FileOverride == null && !SafePath.ResolvesToItself(FilePath)) _loadFailed = true; // elevated and reached through a link: do not trust it
                    else if (File.Exists(FilePath))
                    {
                        JavaScriptSerializer js = new JavaScriptSerializer();
                        Dictionary<string, object> d = js.DeserializeObject(File.ReadAllText(FilePath, Encoding.UTF8)) as Dictionary<string, object>;
                        if (d == null) _loadFailed = true;
                        else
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
                            if (d.TryGetValue("boostApps", out v) && v is IEnumerable && !(v is string))
                                foreach (object o in (IEnumerable)v)
                                {
                                    string p = Convert.ToString(o);
                                    if (p.Length > 3 && p.Length < 400 && _boostApps.Count < 200 && !Contains(_boostApps, p)) _boostApps.Add(p);
                                }
                            if (d.TryGetValue("boostServices", out v) && v is IEnumerable && !(v is string))
                            {
                                _boostServices = new List<string>();
                                foreach (object o in (IEnumerable)v)
                                {
                                    string n = Convert.ToString(o);
                                    if (n.Length > 0 && n.Length < 64 && _boostServices.Count < 32 && !Contains(_boostServices, n)) _boostServices.Add(n);
                                }
                            }
                            if (d.TryGetValue("boostPower", out v) && v is bool) _boostPower = (bool)v;
                            if (d.TryGetValue("boostReopen", out v) && v is bool) _boostReopen = (bool)v;
                            if (d.TryGetValue("boostPowerOverridden", out v) && v is bool) _boostPowerOverridden = (bool)v;
                            if (d.TryGetValue("autoUpdate", out v) && v is bool) _autoUpdate = (bool)v;
                            DateTime t;
                            if (d.TryGetValue("lastUpdateCheck", out v) && DateTime.TryParse(Convert.ToString(v), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out t)) _lastUpdateCheck = t;
                            if (d.TryGetValue("pendingUpdate", out v)) _pendingUpdate = Convert.ToString(v);
                        }
                    }
                }
                catch { _loadFailed = true; } // unreadable: the exclusion list is unknown, so cleaning is blocked until reset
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
                d["boostApps"] = _boostApps.ToArray();
                if (_boostServices != null) d["boostServices"] = _boostServices.ToArray();
                d["boostPower"] = _boostPower;
                d["boostReopen"] = _boostReopen;
                d["boostPowerOverridden"] = _boostPowerOverridden;
                d["autoUpdate"] = _autoUpdate;
                if (_lastUpdateCheck > DateTime.MinValue) d["lastUpdateCheck"] = _lastUpdateCheck.ToString("o");
                if (_pendingUpdate.Length > 0) d["pendingUpdate"] = _pendingUpdate;
                if (!CanChange) return;
                // Write to a temporary file first so a crash can never leave a half-written settings file.
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(d), Encoding.UTF8);
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);
                _loadFailed = false;
            }
            catch { }
        }

        /// <summary>Forgets cached values so the next read loads the file again (used by tests).</summary>
        public static void Reload() { lock (Gate) { _loaded = false; _tempAge = MinTempAgeHours; _largeFileMinMb = 500; } }

        /// <summary>Discards an unreadable settings file and starts again from the defaults.</summary>
        public static bool ResetToDefaults()
        {
            if (!CanChange) return false;
            Load();
            lock (Gate)
            {
                try { if (File.Exists(FilePath)) File.Copy(FilePath, FilePath + ".unreadable", true); } catch { }
                _excluded = new List<string>(); _tempAge = MinTempAgeHours; _largeFileMinMb = 500;
                _boostApps = new List<string>(); _boostServices = null; _boostPower = true; _boostReopen = false;
                _autoUpdate = false; _lastUpdateCheck = DateTime.MinValue; _pendingUpdate = "";
                try { if (File.Exists(FilePath)) File.Delete(FilePath); } catch { }
                _loadFailed = false;
                Save();
            }
            History.Add("Settings", "Settings were reset to defaults");
            return true;
        }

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
            if (!CanChange) { error = ReadOnlyMessage; return false; }
            if (_loadFailed) { error = "The settings file could not be read. Reset the settings first."; return false; }
            string p = SafePath.Normalize((path ?? "").Trim().Trim('"'));
            if (p.Length == 0) { error = "Enter a full path such as C:\\Users\\you\\AppData\\Local\\SomeApp\\Cache."; return false; }
            if (!Directory.Exists(p) && !File.Exists(p)) { error = "That folder or file does not exist."; return false; }
            // Store the real location, so an exclusion typed through a junction or substituted drive still matches.
            string real = SafePath.Normalize(Native.ResolveFinalPath(p) ?? "");
            if (real.Length > 0) p = real;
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
            if (!CanChange || _loadFailed) return;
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
            set { Load(); if (!CanChange || _loadFailed) return; lock (Gate) { _tempAge = Clamp(value, MinTempAgeHours, MaxTempAgeHours); Save(); } }
        }

        public static int LargeFileMinMb
        {
            get { Load(); return _largeFileMinMb; }
            set { Load(); if (!CanChange || _loadFailed) return; lock (Gate) { _largeFileMinMb = Clamp(value, 50, 100000); Save(); } }
        }

        // ---------------- Updates of TuneForge itself ----------------

        /// <summary>Look for a new version once a day and get it ready. Off until the user turns it on.</summary>
        public static bool AutoUpdate
        {
            get { Load(); return _autoUpdate; }
            set { Load(); if (!CanChange || _loadFailed) return; lock (Gate) { _autoUpdate = value; Save(); } }
        }

        /// <summary>When the last successful check for a new version was, in UTC. MinValue: never.</summary>
        public static DateTime LastUpdateCheck
        {
            get { Load(); return _lastUpdateCheck; }
            set { Load(); if (!CanChange || _loadFailed) return; lock (Gate) { _lastUpdateCheck = value; Save(); } }
        }

        /// <summary>The version whose installer was started, until the next start shows whether it worked. Empty: none.</summary>
        public static string PendingUpdate
        {
            get { Load(); return _pendingUpdate; }
            set { Load(); if (!CanChange || _loadFailed) return; lock (Gate) { _pendingUpdate = value ?? ""; Save(); } }
        }

        // ---------------- Boost preferences ----------------

        /// <summary>Program paths the user ticked for closing last time, so the same boxes are ticked next time.</summary>
        public static List<string> BoostApps
        {
            get { Load(); lock (Gate) return new List<string>(_boostApps); }
            set { Load(); if (!CanChange || _loadFailed) return; lock (Gate) { _boostApps = new List<string>(value ?? new List<string>()); Save(); } }
        }

        /// <summary>Service names the user chose to pause, or null when they never chose (the defaults then apply).</summary>
        public static List<string> BoostServices
        {
            get { Load(); lock (Gate) return _boostServices == null ? null : new List<string>(_boostServices); }
            set { Load(); if (!CanChange || _loadFailed) return; lock (Gate) { _boostServices = value == null ? null : new List<string>(value); Save(); } }
        }

        public static bool BoostPower
        {
            get { Load(); return _boostPower; }
            set { Load(); if (!CanChange || _loadFailed) return; lock (Gate) { _boostPower = value; Save(); } }
        }

        public static bool BoostReopen
        {
            get { Load(); return _boostReopen; }
            set { Load(); if (!CanChange || _loadFailed) return; lock (Gate) { _boostReopen = value; Save(); } }
        }

        /// <summary>
        /// What the last boost found: true when changing the power mode setting had no effect because
        /// something else on the PC decides the mode. Only used to word the page honestly.
        /// </summary>
        public static bool BoostPowerOverridden
        {
            get { Load(); return _boostPowerOverridden; }
            set { Load(); if (!CanChange || _loadFailed) return; lock (Gate) { _boostPowerOverridden = value; Save(); } }
        }
    }
}
