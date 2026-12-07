using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TuneForge.Core
{
    /// <summary>
    /// The single place that decides what this app is allowed to delete.
    ///
    /// The app can run as administrator, so nothing here trusts state a standard-user program
    /// could change: environment variables are not used, cleaning roots come from a fixed
    /// allow-list, and callers verify the real (link-resolved) location before deleting.
    /// </summary>
    public static class SafePath
    {
        static List<string> _exact;        // system and profile folders that may never be removed themselves
        static List<string> _subtrees;     // nothing inside may ever be touched
        static List<string> _systemRoots;  // the only places under C:\Windows that may be cleaned
        static List<string> _leftoverRoots;// where uninstall leftovers may be proposed
        static string _win, _pf, _pf86, _programData, _profile, _users, _userTemp, _winTemp, _local, _roaming;

        /// <summary>
        /// Canonical form of a path, or "" when it is not a plain, fully-qualified local path.
        /// Relative ("temp\x"), drive-relative ("C:temp"), root-relative ("\temp"), network and
        /// device ("\\?\") paths are rejected, as are alternate-data-stream spellings ("x::$DATA").
        /// </summary>
        static string Norm(string p)
        {
            if (string.IsNullOrEmpty(p)) return "";
            p = p.Trim().Replace('/', '\\');
            if (p.Length < 3 || !char.IsLetter(p[0]) || p[1] != ':' || p[2] != '\\') return "";
            if (p.IndexOf(':', 2) >= 0) return "";           // only the drive colon is allowed
            try { p = Path.GetFullPath(p); } catch { return ""; }
            if (p.Length < 3 || p[1] != ':' || p[2] != '\\' || p.IndexOf(':', 2) >= 0) return "";
            return p.Length > 3 ? p.TrimEnd('\\') : p;       // keep "C:\" as is; idempotent for every other path
        }

        static void Add(List<string> list, string p)
        {
            p = Norm(p);
            if (p.Length > 0 && !list.Contains(p, StringComparer.OrdinalIgnoreCase)) list.Add(p);
        }

        static string Folder(Environment.SpecialFolder f) { return Norm(Environment.GetFolderPath(f)); }

        static void Init()
        {
            if (_exact != null) return;
            List<string> exact = new List<string>(), sub = new List<string>(), sys = new List<string>(), left = new List<string>();
            _win = Folder(Environment.SpecialFolder.Windows);
            _pf = Folder(Environment.SpecialFolder.ProgramFiles);
            _pf86 = Folder(Environment.SpecialFolder.ProgramFilesX86);
            _programData = Folder(Environment.SpecialFolder.CommonApplicationData);
            _profile = Folder(Environment.SpecialFolder.UserProfile);
            _users = Norm(Path.GetDirectoryName(_profile));
            // AppData is derived from the profile folder itself. Environment.GetFolderPath would read the per-user
            // "User Shell Folders" registry values, which any program running as the user can redirect.
            string local = Norm(Path.Combine(_profile, "AppData", "Local"));
            string roaming = Norm(Path.Combine(_profile, "AppData", "Roaming"));
            string programs = Norm(Path.Combine(roaming, "Microsoft", "Windows", "Start Menu", "Programs"));
            _local = local; _roaming = roaming;
            string localLow = Norm(Path.Combine(_profile, "AppData", "LocalLow"));
            // Deliberately NOT Path.GetTempPath(): that reads the TEMP/TMP variables, which any
            // program running as the user can point somewhere else.
            _userTemp = Norm(Path.Combine(local, "Temp"));
            _winTemp = Norm(Path.Combine(_win, "Temp"));

            Add(exact, _win); Add(exact, _winTemp);
            Add(exact, Path.Combine(_win, "Logs"));
            Add(exact, Path.Combine(_win, "SoftwareDistribution"));
            Add(exact, _pf); Add(exact, _pf86);
            Add(exact, Folder(Environment.SpecialFolder.CommonProgramFiles));
            Add(exact, Folder(Environment.SpecialFolder.CommonProgramFilesX86));
            Add(exact, _programData);
            Add(exact, _users); Add(exact, _profile);
            Add(exact, Path.Combine(_profile, "AppData"));
            Add(exact, roaming); Add(exact, local); Add(exact, localLow); Add(exact, _userTemp); Add(exact, programs);
            Add(exact, Folder(Environment.SpecialFolder.LocalApplicationData)); // also protect wherever these point, if redirected
            Add(exact, Folder(Environment.SpecialFolder.ApplicationData));
            Add(exact, Folder(Environment.SpecialFolder.StartMenu));
            Add(exact, Folder(Environment.SpecialFolder.Programs));
            Add(exact, Folder(Environment.SpecialFolder.CommonStartMenu));
            Add(exact, Folder(Environment.SpecialFolder.CommonPrograms));
            Add(exact, Folder(Environment.SpecialFolder.Startup));
            Add(exact, Folder(Environment.SpecialFolder.CommonStartup));

            // System areas that must never be modified by hand.
            foreach (string s in new string[] { "WinSxS", "Installer", "System32", "SysWOW64", "servicing", "Boot", "Fonts", "assembly", "Microsoft.NET", "SystemApps", "INF" })
                Add(sub, Path.Combine(_win, s));
            Add(sub, Path.Combine(_pf, "WindowsApps"));
            Add(sub, Path.Combine(_pf, "Windows Defender"));
            // The user's own files.
            Add(sub, Folder(Environment.SpecialFolder.MyDocuments));
            Add(sub, Folder(Environment.SpecialFolder.DesktopDirectory));
            Add(sub, Folder(Environment.SpecialFolder.MyPictures));
            Add(sub, Folder(Environment.SpecialFolder.MyMusic));
            Add(sub, Folder(Environment.SpecialFolder.MyVideos));
            foreach (string own in new string[] { "Documents", "Desktop", "Pictures", "Music", "Videos", "Downloads" }) Add(sub, Path.Combine(_profile, own));
            Add(sub, Path.Combine(_profile, "OneDrive"));
            Add(sub, Path.Combine(_profile, ".ssh"));

            // The complete list of places under C:\Windows that a cleaning category may use.
            Add(sys, _winTemp);
            Add(sys, Path.Combine(_win, "SoftwareDistribution", "Download"));
            Add(sys, Path.Combine(_win, "Logs", "CBS"));
            Add(sys, Path.Combine(_win, "Logs", "DISM"));
            Add(sys, Path.Combine(_win, "Minidump"));
            Add(sys, Path.Combine(_win, "LiveKernelReports"));
            Add(sys, Path.Combine(_win, "ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache"));

            // Where an app normally keeps its own folders.
            Add(left, _pf); Add(left, _pf86); Add(left, _programData);
            Add(left, roaming); Add(left, local); Add(left, localLow);
            Add(left, programs);
            Add(left, Folder(Environment.SpecialFolder.CommonPrograms));

            _subtrees = sub; _systemRoots = sys; _leftoverRoots = left;
            _exact = exact;
        }

        /// <summary>The user's temp folder, derived from the profile location (never from TEMP/TMP).</summary>
        public static string UserTemp { get { Init(); return _userTemp; } }

        /// <summary>AppData\Local and AppData\Roaming of this user, derived from the profile folder (not from redirectable registry values).</summary>
        public static string LocalAppData { get { Init(); return _local; } }
        public static string RoamingAppData { get { Init(); return _roaming; } }

        public static bool IsUnderProfile(string path) { Init(); return SameOrUnder(path, _profile); }

        /// <summary>
        /// True for locations only administrators can change: Windows and the Program Files folders.
        /// An elevated process may act on paths here without a standard-user program being able to
        /// swap them underneath it.
        /// </summary>
        public static bool IsAdminOnlyArea(string path)
        {
            Init();
            string p = Norm(path);
            return p.Length > 0 && (IsUnder(p, _win) || IsUnder(p, _pf) || IsUnder(p, _pf86));
        }

        public static bool IsUnder(string path, string root)
        {
            path = Norm(path); root = Norm(root);
            if (path.Length == 0 || root.Length == 0) return false;
            if (path.Length <= root.Length) return false;
            string prefix = root.EndsWith("\\") ? root : root + "\\";
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        static bool Same(string a, string b) { return string.Equals(Norm(a), Norm(b), StringComparison.OrdinalIgnoreCase); }
        static bool SameOrUnder(string path, string root) { return Same(path, root) || IsUnder(path, root); }

        static int Depth(string path)
        {
            path = Norm(path);
            if (path.Length == 0) return -1;
            // Folders below the drive root: "C:\" -> 0, "C:\a" -> 1, "C:\a\b" -> 2
            return path.Split(new char[] { '\\' }, StringSplitOptions.RemoveEmptyEntries).Length - 1;
        }

        /// <summary>True when the path is in an area this app must never modify.</summary>
        public static bool IsProtected(string path)
        {
            Init();
            string p = Norm(path);
            if (p.Length == 0) return true;      // not a plain fully-qualified local path
            if (Depth(p) < 1) return true;       // drive root
            foreach (string s in _subtrees) if (SameOrUnder(p, s)) return true;
            return false;
        }

        /// <summary>True when the directory itself is a system or profile folder that may not be removed.</summary>
        public static bool IsExactProtected(string path)
        {
            Init();
            foreach (string s in _exact) if (Same(path, s)) return true;
            return false;
        }

        /// <summary>True when the folder contains (is a parent of) any protected location.</summary>
        static bool ContainsProtected(string p)
        {
            foreach (string s in _exact) if (IsUnder(s, p)) return true;
            foreach (string s in _subtrees) if (SameOrUnder(s, p)) return true;
            return false;
        }

        /// <summary>
        /// A cleaning root must be one of: a listed system cache folder, Windows' error-report
        /// store, or a folder inside the user's own profile. It may never be, or contain, a
        /// protected folder. The two temp folders are the only "special" folders allowed.
        /// </summary>
        public static bool IsValidCleanRoot(string root)
        {
            Init();
            string p = Norm(root);
            if (p.Length == 0 || IsProtected(p) || Depth(p) < 2) return false;
            if (Same(p, _userTemp) || Same(p, _winTemp)) return true;
            if (IsExactProtected(p) || ContainsProtected(p)) return false;
            if (SameOrUnder(p, _win))
            {
                foreach (string s in _systemRoots) if (SameOrUnder(p, s)) return true;
                return false;
            }
            if (SameOrUnder(p, _pf) || SameOrUnder(p, _pf86)) return false;
            if (SameOrUnder(p, _programData)) return SameOrUnder(p, Path.Combine(_programData, "Microsoft", "Windows", "WER"));
            return IsUnder(p, _profile);
        }

        /// <summary>Checks one file (by its real, link-resolved path) right before it is deleted by the cleaner.</summary>
        public static bool CanDeleteFile(string file, string root)
        {
            if (!IsValidCleanRoot(root)) return false;
            if (!IsUnder(file, root)) return false;
            if (IsProtected(file)) return false;
            return true;
        }

        /// <summary>
        /// A folder or file may be proposed as an uninstall leftover only inside the places apps
        /// keep their own data: Program Files, ProgramData, AppData and the Start Menu.
        /// </summary>
        public static bool CanRemoveLeftover(string path)
        {
            Init();
            string p = Norm(path);
            if (p.Length == 0 || IsProtected(p) || IsExactProtected(p) || Depth(p) < 2 || ContainsProtected(p)) return false;
            if (SameOrUnder(p, _win)) return false;
            foreach (string r in _leftoverRoots) if (IsUnder(p, r)) return true;
            return false;
        }

        /// <summary>
        /// The install folder an uninstaller recorded may live elsewhere (D:\Games\App). It is still
        /// refused inside Windows, in any user's profile outside this user's AppData, and when it
        /// is or contains a protected folder. Such folders are never pre-selected.
        /// </summary>
        public static bool CanRemoveInstallFolder(string path)
        {
            Init();
            if (CanRemoveLeftover(path)) return true;
            string p = Norm(path);
            if (p.Length == 0 || IsProtected(p) || IsExactProtected(p) || Depth(p) < 2 || ContainsProtected(p)) return false;
            if (SameOrUnder(p, _win) || SameOrUnder(p, _users) || SameOrUnder(p, _pf) || SameOrUnder(p, _pf86) || SameOrUnder(p, _programData)) return false;
            return true;
        }

        /// <summary>Folders Windows keeps for itself outside C:\Windows: hidden system folders, "$..." folders, Windows.old.</summary>
        public static bool IsHiddenSystemFolder(DirectoryInfo d)
        {
            try
            {
                string n = d.Name;
                if (n.StartsWith("$") || n.Equals("Windows.old", StringComparison.OrdinalIgnoreCase) || n.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)) return true;
                FileAttributes a = d.Attributes;
                return (a & FileAttributes.Hidden) != 0 && (a & FileAttributes.System) != 0;
            }
            catch { return true; }
        }

        /// <summary>True for another account's profile folder (C:\Users\someone-else, Public, Default).</summary>
        public static bool IsOtherUsersProfile(string path)
        {
            Init();
            return IsUnder(path, _users) && !SameOrUnder(path, _profile);
        }

        /// <summary>Canonical form of a fully-qualified local path, or "" if it is anything else.</summary>
        public static string Normalize(string path) { return Norm(path); }

        public static bool IsSameOrUnder(string path, string root) { return SameOrUnder(path, root); }

        /// <summary>
        /// The large-file finder lets the user send one of their OWN files to the Recycle Bin. That is
        /// allowed only for a plain file that is not part of Windows, an installed program, any
        /// app's data, or another user's profile, and that no link redirects.
        /// </summary>
        public static bool CanRecycleUserFile(string path)
        {
            Init();
            string p = Norm(path);
            if (p.Length == 0 || Depth(p) < 1) return false;
            if (SameOrUnder(p, _win) || SameOrUnder(p, _pf) || SameOrUnder(p, _pf86) || SameOrUnder(p, _programData)) return false;
            if (SameOrUnder(p, _users) && !IsUnder(p, _profile)) return false;                 // other users, Public, Default
            if (SameOrUnder(p, Path.Combine(_profile, "AppData"))) return false;                // app data is not a personal file
            foreach (string part in p.Split('\\'))
                if (part.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) || part.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)) return false;
            try
            {
                FileInfo fi = new FileInfo(p);
                if (!fi.Exists || IsReparsePoint(fi)) return false;
                if ((fi.Attributes & FileAttributes.System) != 0) return false;                  // pagefile, hiberfil and similar
                // Nothing inside a hidden system folder (C:\Recovery, $WinREAgent, ...) or an old Windows copy.
                for (DirectoryInfo d = fi.Directory; d != null && d.Parent != null; d = d.Parent)
                {
                    if (IsHiddenSystemFolder(d)) return false;
                }
            }
            catch { return false; }
            return ResolvesToItself(p);
        }

        /// <summary>
        /// The empty-folder finder lets the user send one of their OWN folders to the Recycle Bin. Same
        /// rule as for a personal file, plus: never a folder Windows or an app relies on by name (the
        /// profile, Documents, Desktop, AppData, a Start Menu), never one that holds such a folder,
        /// never a hidden, system or dot-named folder (.git, .ssh), and never one reached through a link.
        /// Whether it is really empty is the caller's check.
        /// </summary>
        public static bool CanRecycleUserFolder(string path)
        {
            Init();
            string p = Norm(path);
            if (p.Length == 0 || Depth(p) < 1) return false;
            if (IsExactProtected(p) || ContainsProtected(p)) return false;
            if (SameOrUnder(p, _win) || SameOrUnder(p, _pf) || SameOrUnder(p, _pf86) || SameOrUnder(p, _programData)) return false;
            if (SameOrUnder(p, _users) && !IsUnder(p, _profile)) return false;                 // other users, Public, Default, the profile itself
            if (SameOrUnder(p, Path.Combine(_profile, "AppData"))) return false;
            string[] parts = p.Split('\\');
            for (int i = 1; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part.StartsWith(".") || part.StartsWith("$") || part.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)) return false;
            }
            try
            {
                DirectoryInfo di = new DirectoryInfo(p);
                if (!di.Exists || IsReparsePoint(di)) return false;
                if ((di.Attributes & (FileAttributes.System | FileAttributes.Hidden)) != 0) return false;
                for (DirectoryInfo d = di.Parent; d != null && d.Parent != null; d = d.Parent)
                {
                    if (IsHiddenSystemFolder(d)) return false;
                }
            }
            catch { return false; }
            return ResolvesToItself(p);
        }

        /// <summary>
        /// True when no junction or symbolic link is involved anywhere in the path: Windows resolves
        /// it to exactly the same location. Used to refuse redirected folders outright.
        /// </summary>
        public static bool ResolvesToItself(string path)
        {
            string p = Norm(path);
            if (p.Length == 0) return false;
            string final = Native.ResolveFinalPath(p);
            return final != null && Same(final, p);
        }

        public static bool IsReparsePoint(FileSystemInfo info)
        {
            try { return (info.Attributes & FileAttributes.ReparsePoint) != 0; }
            catch { return true; } // unreadable: treat as unsafe
        }

        /// <summary>
        /// Walks a directory tree without ever entering junctions or symbolic links, and
        /// silently skips anything it is not allowed to read.
        /// </summary>
        public static IEnumerable<FileInfo> EnumerateFiles(string root, string pattern, bool recursive)
        {
            Stack<DirectoryInfo> stack = new Stack<DirectoryInfo>();
            DirectoryInfo start = new DirectoryInfo(root);
            if (!start.Exists || IsReparsePoint(start)) yield break;
            stack.Push(start);
            while (stack.Count > 0)
            {
                DirectoryInfo dir = stack.Pop();
                bool all = string.IsNullOrEmpty(pattern) || pattern == "*";
                if (all)
                {
                    // One directory listing gives both files and sub-folders (attributes and sizes come with it).
                    FileSystemInfo[] entries = null;
                    try { entries = dir.GetFileSystemInfos(); }
                    catch { }
                    if (entries == null) continue;
                    foreach (FileSystemInfo e in entries)
                    {
                        if (IsReparsePoint(e)) continue;
                        FileInfo f = e as FileInfo;
                        if (f != null) yield return f;
                        else if (recursive && e is DirectoryInfo) stack.Push((DirectoryInfo)e);
                    }
                    continue;
                }

                FileInfo[] files = null;
                try { files = dir.GetFiles(pattern); }
                catch { }
                if (files != null)
                {
                    foreach (FileInfo f in files)
                    {
                        if (IsReparsePoint(f)) continue;
                        yield return f;
                    }
                }
                if (!recursive) continue;
                DirectoryInfo[] subs = null;
                try { subs = dir.GetDirectories(); }
                catch { }
                if (subs == null) continue;
                foreach (DirectoryInfo d in subs)
                {
                    if (IsReparsePoint(d)) continue;
                    stack.Push(d);
                }
            }
        }

        public static long DirectorySize(string dir, int maxFiles)
        {
            long total = 0;
            int n = 0;
            foreach (FileInfo f in EnumerateFiles(dir, "*", true))
            {
                try { total += f.Length; } catch { }
                if (maxFiles > 0 && ++n >= maxFiles) break;
            }
            return total;
        }
    }
}
