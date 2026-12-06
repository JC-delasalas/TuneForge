using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace TuneForge.Core
{
    public enum LeftoverKind { Folder, File, RegistryKey }
    public enum LeftoverConfidence { Questionable, Good, VeryGood }

    public class Leftover
    {
        public LeftoverKind Kind { get; set; }
        public string Path { get; set; }
        public long Size { get; set; }
        public int Score { get; set; }
        public string Reason { get; set; }
        public bool RequiresAdmin { get; set; }
        /// <summary>True for the install folder the uninstaller recorded (may live outside the usual app folders).</summary>
        public bool IsInstallFolder { get; set; }

        public LeftoverConfidence Confidence
        {
            get { return Score >= 7 ? LeftoverConfidence.VeryGood : (Score >= 4 ? LeftoverConfidence.Good : LeftoverConfidence.Questionable); }
        }

        internal RegistryHive Hive;
        internal RegistryView View;
        internal string SubKey;
    }

    public class LeftoverRemoval
    {
        public int Removed { get; set; }
        public int Failed { get; set; }
        public string BackupFile { get; set; }
        public List<string> Errors { get; private set; }
        public LeftoverRemoval() { Errors = new List<string>(); }
    }

    /// <summary>
    /// Finds what an uninstaller left behind. Each candidate gets an additive confidence score
    /// (an approach modelled on Bulk Crap Uninstaller); only the top tier is pre-selected, and
    /// nothing is removed without the user seeing the list first.
    /// </summary>
    public static class LeftoverScanner
    {
        static readonly string[] Generic = {
            "microsoft", "windows", "common files", "commonfiles", "intel", "nvidia", "amd", "google", "adobe", "temp", "system",
            "program", "programs", "data", "packages", "users", "update", "updates", "drivers", "driver", "classes", "policies",
            "wow6432node", "clients", "registeredapplications", "apple", "mozilla", "oracle", "java", "python", "node", "git",
            "local", "roaming", "cache", "logs", "config", "settings", "default", "common", "shared", "tools", "games", "setup", "install" };

        static readonly string[] CompanySuffixes = {
            "inc", "llc", "ltd", "limited", "corporation", "corp", "co", "company", "gmbh", "ag", "sa", "srl", "bv", "pty", "plc",
            "software", "technologies", "technology", "systems", "labs", "team", "the", "developers", "foundation", "project" };

        public static string Normalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.ToLowerInvariant();
            s = Regex.Replace(s, @"\([^)]*\)", " ");                       // (x64), (64-bit), (remove only)
            s = Regex.Replace(s, @"\b(x64|x86|64-bit|32-bit|64bit|32bit|amd64|arm64)\b", " ");
            s = Regex.Replace(s, @"\bv?\d+(\.\d+)+\b", " ");               // 1.2.3
            s = Regex.Replace(s, @"\bversion\b", " ");
            s = Regex.Replace(s, @"[^a-z0-9]+", " ");
            s = Regex.Replace(s, @"\s+\d+$", "");                          // trailing major version: "app 7"
            return Regex.Replace(s, @"\s+", " ").Trim();
        }

        public static string NormalizePublisher(string s)
        {
            string n = Normalize(s);
            List<string> keep = new List<string>();
            foreach (string w in n.Split(' '))
            {
                if (w.Length == 0 || Array.IndexOf(CompanySuffixes, w) >= 0) continue;
                keep.Add(w);
            }
            return string.Join(" ", keep.ToArray());
        }

        static bool IsGeneric(string normalized)
        {
            return normalized.Length < 4 || Array.IndexOf(Generic, normalized) >= 0;
        }

        /// <param name="app">The app that was just uninstalled.</param>
        /// <param name="otherApps">Everything still installed, used to avoid touching shared folders.</param>
        public static List<Leftover> Scan(InstalledApp app, List<InstalledApp> otherApps)
        {
            List<Leftover> found = new List<Leftover>();
            if (app == null || app.IsStoreApp) return found;

            string name = Normalize(app.Name);
            string pub = NormalizePublisher(app.Publisher);
            // "Acme Rocket" published by "Acme Inc." is usually stored as Acme\Rocket.
            string shortName = name;
            if (pub.Length > 0 && name.StartsWith(pub + " ")) shortName = name.Substring(pub.Length + 1).Trim();
            bool nameOk = !IsGeneric(name);
            bool shortOk = shortName != name && !IsGeneric(shortName);
            bool pubOk = pub.Length >= 3 && Array.IndexOf(Generic, pub) < 0;

            List<InstalledApp> others = new List<InstalledApp>();
            if (otherApps != null)
                foreach (InstalledApp o in otherApps)
                    if (!ReferenceEquals(o, app) && !(o.KeyName == app.KeyName && o.Hive == app.Hive && o.View == app.View)) others.Add(o);

            // 1. The install folder recorded by the uninstaller.
            if (!string.IsNullOrEmpty(app.InstallLocation) && Directory.Exists(app.InstallLocation) && SafePath.CanRemoveInstallFolder(app.InstallLocation))
            {
                // Only pre-selectable when it sits where apps normally install. A folder elsewhere (D:ToolsApp) may
                // hold the user's own files next to the program, so it is listed but never ticked by default.
                bool usual = SafePath.CanRemoveLeftover(app.InstallLocation);
                AddFolder(found, app.InstallLocation, usual ? 7 : 4, usual ? "Install folder recorded for this app" : "Install folder recorded for this app, outside the usual app folders. Check it holds nothing of yours", others, name, true);
            }

            // 2. Folders named after the app in the usual places.
            if (nameOk || shortOk)
            {
                string[] roots = {
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    SafePath.RoamingAppData,
                    SafePath.LocalAppData,
                    System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow"),
                    System.IO.Path.Combine(SafePath.RoamingAppData, "Microsoft", "Windows", "Start Menu", "Programs"),
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms) };
                foreach (string root in roots)
                {
                    if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                    string[] dirs;
                    try { dirs = Directory.GetDirectories(root); } catch { continue; }
                    foreach (string d in dirs)
                    {
                        string nd = Normalize(System.IO.Path.GetFileName(d));
                        if (nd.Length == 0) continue;
                        if ((nameOk && nd == name) || (shortOk && nd == shortName && pubOk == false))
                            AddFolder(found, d, 4, "Folder named after the app", others, name);
                        else if (pubOk && nd == pub && !SafePath.IsReparsePoint(new DirectoryInfo(d)))
                        {
                            string[] subs;
                            try { subs = Directory.GetDirectories(d); } catch { continue; }
                            foreach (string sd in subs)
                            {
                                string nsd = Normalize(System.IO.Path.GetFileName(sd));
                                if ((nameOk && nsd == name) || (shortOk && nsd == shortName))
                                    AddFolder(found, sd, 8, "Folder under the publisher's name, named after the app", others, name);
                            }
                        }
                    }
                    // Start Menu shortcuts named after the app.
                    if (root.IndexOf("Start Menu", StringComparison.OrdinalIgnoreCase) >= 0 && nameOk)
                    {
                        try
                        {
                            foreach (string f in Directory.GetFiles(root, "*.lnk"))
                            {
                                if (Normalize(System.IO.Path.GetFileNameWithoutExtension(f)) != name) continue;
                                if (!SafePath.CanRemoveLeftover(f)) continue;
                                Leftover l = new Leftover();
                                l.Kind = LeftoverKind.File; l.Path = f; l.Score = 7; l.Reason = "Start Menu shortcut named after the app";
                                l.RequiresAdmin = !SafePath.IsUnder(f, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
                                try { l.Size = new FileInfo(f).Length; } catch { }
                                AddUnique(found, l);
                            }
                        }
                        catch { }
                    }
                }
            }

            // 3. Registry keys.
            if (nameOk || shortOk)
            {
                ScanRegistry(found, RegistryHive.CurrentUser, RegistryView.Default, name, shortName, pub, nameOk, shortOk, pubOk, others);
                ScanRegistry(found, RegistryHive.LocalMachine, RegistryView.Registry64, name, shortName, pub, nameOk, shortOk, pubOk, others);
                ScanRegistry(found, RegistryHive.LocalMachine, RegistryView.Registry32, name, shortName, pub, nameOk, shortOk, pubOk, others);
            }

            // 4. A dangling uninstall entry: only when the program files are really gone.
            if (Uninstaller.IsStillInstalled(app))
            {
                bool filesGone = string.IsNullOrEmpty(app.InstallLocation) || !Directory.Exists(app.InstallLocation);
                string exe, args;
                Uninstaller.SplitCommand(app.UninstallString, out exe, out args);
                bool uninstallerGone = !app.IsMsi && exe.IndexOf('\\') >= 0 && !File.Exists(exe);
                if (filesGone && uninstallerGone)
                {
                    Leftover l = new Leftover();
                    l.Kind = LeftoverKind.RegistryKey; l.Path = app.RegistryPath; l.Score = 20;
                    l.Reason = "Uninstall entry whose program and uninstaller no longer exist";
                    l.Hive = app.Hive; l.View = app.View; l.SubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + app.KeyName;
                    l.RequiresAdmin = app.Hive == RegistryHive.LocalMachine;
                    AddUnique(found, l);
                }
            }

            found.RemoveAll(delegate(Leftover l) { return l.Score <= 0; });
            found.Sort(delegate(Leftover a, Leftover b) { return b.Score.CompareTo(a.Score); });
            return found;
        }

        static void AddUnique(List<Leftover> found, Leftover l)
        {
            foreach (Leftover e in found)
            {
                if (e.Kind == l.Kind && string.Equals(e.Path, l.Path, StringComparison.OrdinalIgnoreCase))
                {
                    if (l.Score > e.Score) { e.Score = l.Score; e.Reason = l.Reason; }
                    return;
                }
            }
            found.Add(l);
        }

        static void AddFolder(List<Leftover> found, string dir, int baseScore, string reason, List<InstalledApp> others, string normalizedName, bool installFolder = false)
        {
            if (!(installFolder ? SafePath.CanRemoveInstallFolder(dir) : SafePath.CanRemoveLeftover(dir))) return;
            if (!SafePath.ResolvesToItself(dir)) return; // reached through a junction or symlink: leave it alone
            DirectoryInfo di = new DirectoryInfo(dir);
            if (!di.Exists || SafePath.IsReparsePoint(di)) return;
            int score = baseScore;
            List<string> notes = new List<string>();

            foreach (InstalledApp o in others)
            {
                bool sameName = LeftoverScanner.Normalize(o.Name) == normalizedName;
                bool inside = !string.IsNullOrEmpty(o.InstallLocation) &&
                              (string.Equals(o.InstallLocation.TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || SafePath.IsUnder(o.InstallLocation, dir) || SafePath.IsUnder(dir, o.InstallLocation));
                if (sameName || inside) { score -= 10; notes.Add("still used by " + o.Name); break; }
            }

            bool empty = false, hasExe = false;
            try
            {
                empty = di.GetFileSystemInfos().Length == 0;
                if (!empty)
                {
                    int seen = 0;
                    foreach (FileInfo f in SafePath.EnumerateFiles(dir, "*.exe", true)) { hasExe = true; if (++seen > 0) break; }
                }
            }
            catch { }
            if (empty) { score += 2; notes.Add("empty"); }
            if (hasExe) { score -= 3; notes.Add("still contains programs"); }

            Leftover l = new Leftover();
            l.Kind = LeftoverKind.Folder; l.Path = dir; l.Score = score; l.IsInstallFolder = installFolder;
            l.Reason = reason + (notes.Count > 0 ? " (" + string.Join(", ", notes.ToArray()) + ")" : "");
            l.Size = SafePath.DirectorySize(dir, 20000);
            l.RequiresAdmin = !SafePath.IsUnder(dir, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            AddUnique(found, l);
        }

        static void ScanRegistry(List<Leftover> found, RegistryHive hive, RegistryView view, string name, string shortName, string pub,
                                 bool nameOk, bool shortOk, bool pubOk, List<InstalledApp> others)
        {
            try
            {
                using (RegistryKey root = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey sw = root.OpenSubKey("SOFTWARE"))
                {
                    if (sw == null) return;
                    foreach (string sub in sw.GetSubKeyNames())
                    {
                        string ns = Normalize(sub);
                        if (ns.Length == 0) continue;
                        if (nameOk && ns == name) AddKey(found, hive, view, "SOFTWARE\\" + sub, 4, "Registry key named after the app", name, others);
                        else if (pubOk && ns == pub)
                        {
                            using (RegistryKey pk = sw.OpenSubKey(sub))
                            {
                                if (pk == null) continue;
                                foreach (string sub2 in pk.GetSubKeyNames())
                                {
                                    string ns2 = Normalize(sub2);
                                    if ((nameOk && ns2 == name) || (shortOk && ns2 == shortName))
                                        AddKey(found, hive, view, "SOFTWARE\\" + sub + "\\" + sub2, 8, "Registry key under the publisher's name, named after the app", name, others);
                                }
                            }
                        }
                    }
                }
            }
            catch { }
        }

        static void AddKey(List<Leftover> found, RegistryHive hive, RegistryView view, string subKey, int score, string reason, string normalizedName, List<InstalledApp> others)
        {
            foreach (InstalledApp o in others)
                if (Normalize(o.Name) == normalizedName) { score -= 10; reason += " (still used by " + o.Name + ")"; break; }
            Leftover l = new Leftover();
            l.Kind = LeftoverKind.RegistryKey;
            l.Hive = hive; l.View = view; l.SubKey = subKey;
            l.Path = (hive == RegistryHive.LocalMachine ? "HKLM\\" : "HKCU\\") +
                     (view == RegistryView.Registry32 && hive == RegistryHive.LocalMachine ? subKey.Replace("SOFTWARE\\", "SOFTWARE\\WOW6432Node\\") : subKey);
            l.Score = score; l.Reason = reason;
            l.RequiresAdmin = hive == RegistryHive.LocalMachine;
            AddUnique(found, l);
        }

        /// <summary>
        /// Removes the chosen leftovers. Files and folders go to the Recycle Bin; registry keys are
        /// exported to a .reg backup file first.
        /// </summary>
        public static LeftoverRemoval Remove(IEnumerable<Leftover> items, string appName)
        {
            LeftoverRemoval result = new LeftoverRemoval();
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string safeName = Regex.Replace(appName ?? "app", @"[^A-Za-z0-9]+", "_").Trim('_');
            if (safeName.Length > 40) safeName = safeName.Substring(0, 40);
            int regIndex = 0;

            foreach (Leftover l in items)
            {
                try
                {
                    if (l.Kind == LeftoverKind.RegistryKey)
                    {
                        if (!IsRemovableKey(l.SubKey)) { result.Failed++; result.Errors.Add("Refused: " + l.Path); continue; }
                        string backup = System.IO.Path.Combine(AppPaths.BackupDir, safeName + "-" + stamp + "-" + (++regIndex) + ".reg");
                        ProcessResult exp = ProcessRunner.Run(ProcessRunner.System32("reg.exe"),
                            "export \"" + l.Path + "\" \"" + backup + "\" /y /reg:64", 30000); // l.Path already names WOW6432Node for 32-bit keys
                        if (!exp.Success || !File.Exists(backup)) { result.Failed++; result.Errors.Add("Backup failed, key kept: " + l.Path); continue; }
                        result.BackupFile = backup;
                        using (RegistryKey root = RegistryKey.OpenBaseKey(l.Hive, l.View))
                            root.DeleteSubKeyTree(l.SubKey, false);
                        result.Removed++;
                        History.Add("Uninstaller", "Removed registry key " + l.Path + " (backup: " + backup + ")");
                    }
                    else
                    {
                        // Re-checked at removal time, including that no link redirects the path somewhere else.
                        // Re-checked at removal time, including that no link redirects the path somewhere else.
                        bool allowed = (l.IsInstallFolder ? SafePath.CanRemoveInstallFolder(l.Path) : SafePath.CanRemoveLeftover(l.Path)) && SafePath.ResolvesToItself(l.Path);
                        // The Recycle Bin works by path, not by handle. Elevated, that is only safe where a
                        // standard-user program cannot swap a parent folder: Program Files and the all-users Start Menu.
                        if (allowed && Elevation.IsElevated && !CanRemoveWhileElevated(l.Path)) { result.Failed++; result.Errors.Add("Remove this one in standard mode (not as administrator): " + l.Path); continue; }
                        if (!allowed) { result.Failed++; result.Errors.Add("Refused: " + l.Path); continue; }
                        if (Native.SendToRecycleBin(l.Path))
                        {
                            result.Removed++;
                            History.Add("Uninstaller", "Moved to Recycle Bin: " + l.Path);
                        }
                        else { result.Failed++; result.Errors.Add("Could not move to Recycle Bin: " + l.Path); }
                    }
                }
                catch (Exception ex)
                {
                    result.Failed++;
                    result.Errors.Add(l.Path + ": " + ex.Message);
                }
            }
            return result;
        }

        /// <summary>
        /// Only an app or vendor key directly under SOFTWARE (never Windows' own branches), a key below
        /// such a vendor, or an Uninstall entry may be deleted.
        /// </summary>
        /// <summary>Folders and files an elevated process may recycle by path: nothing a standard-user program could re-point.</summary>
        public static bool CanRemoveWhileElevated(string path)
        {
            return SafePath.IsAdminOnlyArea(path) || SafePath.IsSameOrUnder(path, Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms));
        }

        static bool IsRemovableKey(string subKey)
        {
            if (string.IsNullOrEmpty(subKey)) return false;
            string[] parts = subKey.Split(new char[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !string.Equals(parts[0], "SOFTWARE", StringComparison.OrdinalIgnoreCase)) return false;
            string second = parts[1].ToLowerInvariant();
            if (second == "microsoft")
                return parts.Length == 6 && subKey.StartsWith(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\", StringComparison.OrdinalIgnoreCase);
            if (Array.IndexOf(new string[] { "classes", "policies", "wow6432node", "clients", "registeredapplications", "windows", "odbc", "khronos", "intel", "nvidia corporation", "amd", "google", "mozilla", "dotnet", "openssh", "partner", "defaultuserenvironment", "oem" }, second) >= 0 && parts.Length < 3) return false;
            if (second == "classes" || second == "policies" || second == "wow6432node" || second == "clients" || second == "registeredapplications") return false;
            return true;
        }
    }
}
