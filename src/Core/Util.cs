using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Reflection;
using System.Security.Principal;
using System.Text;

namespace TuneForge.Core
{
    public static class AppInfo
    {
        public const string Name = "TuneForge";
        public const string Version = "1.0.0";
        public const string Publisher = "TuneForge (personal build)";
    }

    public static class Fmt
    {
        public static string Bytes(long bytes)
        {
            if (bytes < 0) return "-";
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double v = bytes;
            int u = 0;
            while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
            if (u == 0) return bytes + " B";
            return v.ToString(v >= 100 ? "0" : (v >= 10 ? "0.0" : "0.00")) + " " + units[u];
        }

        public static string Span(TimeSpan t)
        {
            if (t.TotalDays >= 1) return (int)t.TotalDays + "d " + t.Hours + "h";
            if (t.TotalHours >= 1) return (int)t.TotalHours + "h " + t.Minutes + "m";
            return (int)t.TotalMinutes + "m";
        }

        public static string Ago(DateTime when)
        {
            TimeSpan t = DateTime.Now - when;
            if (t.TotalDays >= 365) return ((int)(t.TotalDays / 365.25)) + " yr ago";
            if (t.TotalDays >= 60) return ((int)(t.TotalDays / 30.4)) + " mo ago";
            if (t.TotalDays >= 1) return ((int)t.TotalDays) + " d ago";
            if (t.TotalHours >= 1) return ((int)t.TotalHours) + " h ago";
            return "just now";
        }
    }

    public static class Elevation
    {
        static bool? _elevated;

        public static bool IsElevated
        {
            get
            {
                if (_elevated == null)
                {
                    try
                    {
                        using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                            _elevated = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                    }
                    catch { _elevated = false; }
                }
                return _elevated.Value;
            }
        }

        /// <summary>Starts a new elevated copy of the given executable. Returns false if the user declined UAC.</summary>
        public static bool RelaunchElevated(string exePath, string arguments)
        {
            ProcessStartInfo psi = new ProcessStartInfo(exePath, arguments ?? "");
            psi.UseShellExecute = true;
            psi.Verb = "runas";
            try { Process.Start(psi); return true; }
            catch (Win32Exception) { return false; }
        }
    }

    public static class AppPaths
    {
        public static string DataDir
        {
            get
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppInfo.Name);
                Directory.CreateDirectory(d);
                return d;
            }
        }

        public static string BackupDir
        {
            get
            {
                string d = Path.Combine(DataDir, "Backups");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        /// <summary>Set by the self-tests so they never write into the real history.</summary>
        public static string HistoryFileOverride;
        public static string HistoryFile { get { return HistoryFileOverride ?? Path.Combine(DataDir, "history.log"); } }

        public static string ExeDir
        {
            get { return Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location); }
        }
    }

    public class HistoryEntry
    {
        public DateTime When { get; set; }
        public string Module { get; set; }
        public string Text { get; set; }
        public string WhenText { get { return When.ToString("yyyy-MM-dd HH:mm"); } }
    }

    /// <summary>Append-only local record of every change the app makes.</summary>
    public static class History
    {
        static readonly object Gate = new object();

        public static void Add(string module, string text)
        {
            try
            {
                string line = DateTime.Now.ToString("o") + "\t" + module + "\t" + text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
                lock (Gate) File.AppendAllText(AppPaths.HistoryFile, line + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        public static List<HistoryEntry> Recent(int max)
        {
            List<HistoryEntry> list = new List<HistoryEntry>();
            try
            {
                if (!File.Exists(AppPaths.HistoryFile)) return list;
                string[] lines;
                lock (Gate) lines = File.ReadAllLines(AppPaths.HistoryFile, Encoding.UTF8);
                for (int i = lines.Length - 1; i >= 0 && list.Count < max; i--)
                {
                    string[] p = lines[i].Split('\t');
                    if (p.Length < 3) continue;
                    DateTime dt;
                    if (!DateTime.TryParse(p[0], null, System.Globalization.DateTimeStyles.RoundtripKind, out dt)) continue;
                    HistoryEntry e = new HistoryEntry();
                    e.When = dt; e.Module = p[1]; e.Text = p[2];
                    list.Add(e);
                }
            }
            catch { }
            return list;
        }
    }

    public static class Wmi
    {
        /// <summary>Runs a WQL query and returns each row as a name/value dictionary. Throws on failure.</summary>
        public static List<Dictionary<string, object>> Query(string scopePath, string wql)
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            ManagementScope scope = new ManagementScope(scopePath);
            scope.Options.Timeout = TimeSpan.FromSeconds(20);
            scope.Connect();
            EnumerationOptions opt = new EnumerationOptions();
            opt.Timeout = TimeSpan.FromSeconds(30);
            opt.ReturnImmediately = true;
            using (ManagementObjectSearcher s = new ManagementObjectSearcher(scope, new ObjectQuery(wql), opt))
            using (ManagementObjectCollection col = s.Get())
            {
                foreach (ManagementBaseObject o in col)
                {
                    Dictionary<string, object> row = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                    foreach (PropertyData p in o.Properties) row[p.Name] = p.Value;
                    rows.Add(row);
                    o.Dispose();
                }
            }
            return rows;
        }

        /// <summary>Same as Query but returns an empty list instead of throwing.</summary>
        public static List<Dictionary<string, object>> TryQuery(string scopePath, string wql)
        {
            try { return Query(scopePath, wql); }
            catch { return new List<Dictionary<string, object>>(); }
        }

        public static string Str(Dictionary<string, object> row, string key)
        {
            object v;
            if (row.TryGetValue(key, out v) && v != null) return Convert.ToString(v).Trim();
            return "";
        }

        public static long Long(Dictionary<string, object> row, string key)
        {
            object v;
            if (row.TryGetValue(key, out v) && v != null)
            {
                try { return Convert.ToInt64(v); } catch { }
            }
            return 0;
        }

        public static bool Bool(Dictionary<string, object> row, string key)
        {
            object v;
            if (row.TryGetValue(key, out v) && v != null)
            {
                try { return Convert.ToBoolean(v); } catch { }
            }
            return false;
        }

        public static DateTime? Date(Dictionary<string, object> row, string key)
        {
            string s = Str(row, key);
            if (s.Length == 0) return null;
            try { return ManagementDateTimeConverter.ToDateTime(s); }
            catch { return null; }
        }
    }
}
