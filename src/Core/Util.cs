using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace TuneForge.Core
{
    public static class AppInfo
    {
        public const string Name = "TuneForge";
        public const string Version = Release.Number;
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

        /// <summary>"1 file", "3 files": a count with the right singular or plural word.</summary>
        public static string Count(int n, string singular, string plural = null)
        {
            return n.ToString("N0") + " " + (n == 1 ? singular : (plural ?? singular + "s"));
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

        /// <summary>Windows error code of the last failed launch (1223 means the permission prompt was declined).</summary>
        public static int LastError;

        /// <summary>Starts a new elevated copy of the given executable. Returns false if the user declined UAC.</summary>
        public static bool RelaunchElevated(string exePath, string arguments)
        {
            return ShellStart("runas", exePath, arguments, true);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHELLEXECUTEINFO
        {
            public int cbSize;
            public uint fMask;
            public IntPtr hwnd;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpVerb;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpFile;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpParameters;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpDirectory;
            public int nShow;
            public IntPtr hInstApp;
            public IntPtr lpIDList;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpClass;
            public IntPtr hkeyClass;
            public uint dwHotKey;
            public IntPtr hIcon;
            public IntPtr hProcess;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool ShellExecuteExW(ref SHELLEXECUTEINFO info);

        const uint SEE_MASK_NOASYNC = 0x00000100;      // finish the launch before returning; needed because the caller exits right after
        const uint SEE_MASK_NOZONECHECKS = 0x00800000; // skip the "file from another zone" check

        /// <summary>True when the path is the executable of the program that is running right now.</summary>
        public static bool IsOwnProgram(string exePath)
        {
            try
            {
                string own;
                using (Process p = Process.GetCurrentProcess()) own = p.MainModule.FileName;
                return string.Equals(Path.GetFullPath(exePath), Path.GetFullPath(own), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>
        /// Asks the Windows shell to start a program with the given verb ("runas" asks for administrator rights).
        ///
        /// Process.Start cannot be used for this. Before it starts anything the shell runs its zone check
        /// on the target, and on this PC that check refuses a program without a publisher signature when
        /// the request comes from another such program: silently with error 0xFFFFFFFE, or with a
        /// "Windows Security: these files can't be opened" box, and the permission prompt never appears.
        /// The check exists for files that arrived from somewhere else. It is skipped here only when the
        /// target is this very program, which is already running, so nothing new gets trusted. Windows'
        /// own administrator prompt is not affected and still decides whether the elevated copy starts.
        /// </summary>
        public static bool ShellStart(string verb, string exePath, string arguments, bool showWindow)
        {
            SHELLEXECUTEINFO i = new SHELLEXECUTEINFO();
            i.cbSize = Marshal.SizeOf(typeof(SHELLEXECUTEINFO));
            i.fMask = SEE_MASK_NOASYNC;
            if (IsOwnProgram(exePath)) i.fMask |= SEE_MASK_NOZONECHECKS;
            i.lpVerb = verb;
            i.lpFile = exePath;
            i.lpParameters = arguments ?? "";
            i.lpDirectory = Path.GetDirectoryName(exePath);
            i.nShow = showWindow ? 1 : 0;
            if (ShellExecuteExW(ref i)) { LastError = 0; return true; }
            LastError = Marshal.GetLastWin32Error();
            return false;
        }
    }

    /// <summary>
    /// Where the app keeps its own files.
    ///
    /// Standard mode: %LocalAppData%\TuneForge (settings, history, registry backups).
    /// Elevated: an administrator-only folder under ProgramData. An elevated process must not
    /// write into a folder that a standard-user program can re-point with a link, so it never
    /// writes to the per-user folder; it only reads the settings from there.
    /// </summary>
    public static class AppPaths
    {
        static string _elevatedDir;
        static bool _elevatedTried;

        /// <summary>The per-user folder. Created only in standard mode.</summary>
        public static string UserDataDir
        {
            get
            {
                string d = Path.Combine(SafePath.LocalAppData, AppInfo.Name);
                if (!Elevation.IsElevated) { try { Directory.CreateDirectory(d); } catch { } }
                return d;
            }
        }

        /// <summary>The administrator-only folder, or null if it cannot be made trustworthy.</summary>
        public static string ElevatedDataDir
        {
            get
            {
                if (!_elevatedTried)
                {
                    _elevatedTried = true;
                    try { _elevatedDir = MakeElevatedDir(); } catch { _elevatedDir = null; }
                }
                return _elevatedDir;
            }
        }

        static string MakeElevatedDir()
        {
            if (!Elevation.IsElevated) return null;
            string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), AppInfo.Name);
            SecurityIdentifier admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            SecurityIdentifier system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            SecurityIdentifier users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            DirectorySecurity sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false); // no inherited entries: ProgramData lets any user create things
            sec.SetOwner(admins);
            InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            sec.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));

            if (!Directory.Exists(p)) Directory.CreateDirectory(p, sec);
            DirectoryInfo di = new DirectoryInfo(p);
            if (!di.Exists || SafePath.IsReparsePoint(di) || !SafePath.ResolvesToItself(p)) return null;
            // Anyone can create a folder in ProgramData. Only trust one that an administrator owns.
            SecurityIdentifier owner = di.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if (owner == null || !(owner.Equals(admins) || owner.Equals(system))) return null;
            di.SetAccessControl(sec);
            return p;
        }

        /// <summary>The folder this process may write to, or null when elevated and no safe folder exists.</summary>
        public static string DataDir
        {
            get { return Elevation.IsElevated ? ElevatedDataDir : UserDataDir; }
        }

        public static string BackupDir
        {
            get
            {
                string root = DataDir;
                if (root == null) throw new InvalidOperationException("No safe folder is available for backups.");
                string d = Path.Combine(root, "Backups");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        /// <summary>Set by the self-tests so they never write into the real history.</summary>
        public static string HistoryFileOverride;

        /// <summary>The history file this process appends to, or null if it has nowhere safe to write.</summary>
        public static string HistoryFile
        {
            get
            {
                if (HistoryFileOverride != null) return HistoryFileOverride;
                string root = DataDir;
                return root == null ? null : Path.Combine(root, "history.log");
            }
        }

        /// <summary>Every history file worth showing: the user's own and the administrator one.</summary>
        public static List<string> HistoryFilesToRead
        {
            get
            {
                List<string> files = new List<string>();
                if (HistoryFileOverride != null) { files.Add(HistoryFileOverride); return files; }
                files.Add(Path.Combine(UserDataDir, "history.log"));
                files.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), AppInfo.Name, "history.log"));
                return files;
            }
        }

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
                string file = AppPaths.HistoryFile;
                if (file == null) return;
                string line = DateTime.Now.ToString("o") + "\t" + module + "\t" + (text ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
                lock (Gate) File.AppendAllText(file, line + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        public static List<HistoryEntry> Recent(int max)
        {
            List<HistoryEntry> list = new List<HistoryEntry>();
            foreach (string file in AppPaths.HistoryFilesToRead)
            {
                try
                {
                    if (!File.Exists(file)) continue;
                    string[] lines;
                    lock (Gate) lines = File.ReadAllLines(file, Encoding.UTF8);
                    int taken = 0;
                    for (int i = lines.Length - 1; i >= 0 && taken < max; i--)
                    {
                        string[] p = lines[i].Split('\t');
                        if (p.Length < 3) continue;
                        DateTime dt;
                        if (!DateTime.TryParse(p[0], null, System.Globalization.DateTimeStyles.RoundtripKind, out dt)) continue;
                        HistoryEntry e = new HistoryEntry();
                        e.When = dt; e.Module = p[1]; e.Text = p[2];
                        list.Add(e);
                        taken++;
                    }
                }
                catch { }
            }
            list.Sort(delegate(HistoryEntry a, HistoryEntry b) { return b.When.CompareTo(a.When); });
            if (list.Count > max) list.RemoveRange(max, list.Count - max);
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
