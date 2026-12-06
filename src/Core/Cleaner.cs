using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Threading;

namespace TuneForge.Core
{
    public class CleanLocation
    {
        public string Root { get; set; }
        public string Pattern { get; set; }
        public bool Recursive { get; set; }
        public int MinAgeHours { get; set; }

        public CleanLocation(string root) { Root = root; Pattern = "*"; Recursive = true; }
        public CleanLocation(string root, string pattern, bool recursive, int minAgeHours)
        {
            Root = root; Pattern = pattern; Recursive = recursive; MinAgeHours = minAgeHours;
        }
    }

    public enum CleanAvailability { Ready, NeedsAdmin, AppRunning, NothingFound }

    public class CleanCategory
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string Group { get; set; }
        public bool RequiresAdmin { get; set; }
        public bool DefaultOn { get; set; }
        /// <summary>Process names (without .exe) that must not be running while this category is cleaned.</summary>
        public string[] BlockingProcesses { get; set; }
        public string BlockingAppName { get; set; }
        /// <summary>Windows service stopped for the duration of the clean and restarted afterwards.</summary>
        public string ServiceToPause { get; set; }
        public bool IsRecycleBin { get; set; }
        public List<CleanLocation> Locations { get; private set; }

        public CleanCategory() { Locations = new List<CleanLocation>(); }
    }

    public class ScanFile
    {
        public string Path;
        public long Size;
        public string Root;
        /// <summary>Minimum age the file must still have when it is deleted (0 = no age rule).</summary>
        public int MinAgeHours;
    }

    public class CategoryScan
    {
        public CleanCategory Category { get; set; }
        public long Bytes { get; set; }
        public int Files { get; set; }
        public List<ScanFile> Items { get; private set; }
        public CleanAvailability Availability { get; set; }
        public CategoryScan() { Items = new List<ScanFile>(); }
    }

    public class CleanOutcome
    {
        public long BytesFreed { get; set; }
        public int Deleted { get; set; }
        public int Skipped { get; set; }
    }

    public static class CleanerEngine
    {
        static string Local { get { return SafePath.LocalAppData; } }   // derived from the profile, not from redirectable registry values
        static string Roaming { get { return SafePath.RoamingAppData; } }
        static string Win { get { return Environment.GetFolderPath(Environment.SpecialFolder.Windows); } }
        static string ProgramData { get { return Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData); } }

        static CleanCategory Cat(string id, string group, string name, string desc, bool admin, bool defaultOn)
        {
            CleanCategory c = new CleanCategory();
            c.Id = id; c.Group = group; c.Name = name; c.Description = desc; c.RequiresAdmin = admin; c.DefaultOn = defaultOn;
            return c;
        }

        static string AgeText(int hours) { return hours % 24 == 0 && hours >= 48 ? (hours / 24) + " days" : hours + " hours"; }

        static void AddDir(CleanCategory c, params string[] parts)
        {
            string p = Path.Combine(parts);
            if (Directory.Exists(p)) c.Locations.Add(new CleanLocation(p));
        }

        static void AddChromium(List<CleanCategory> list, string id, string name, string userData, string process)
        {
            if (!Directory.Exists(userData)) return;
            CleanCategory c = Cat(id, "Browsers", name + " cache",
                "Cached web files only. Cookies, history, passwords and sessions are not touched.", false, true);
            c.BlockingProcesses = new string[] { process };
            c.BlockingAppName = name;
            // "Service Worker\CacheStorage" is deliberately absent: it is site data (offline web apps), not HTTP cache.
            string[] cacheDirs = { "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache" };
            List<string> profiles = new List<string>();
            try
            {
                foreach (string d in Directory.GetDirectories(userData))
                {
                    string n = Path.GetFileName(d);
                    if (n == "Default" || n.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase) || n == "Guest Profile") profiles.Add(d);
                }
            }
            catch { }
            foreach (string profile in profiles)
                foreach (string cd in cacheDirs) AddDir(c, profile, cd);
            AddDir(c, userData, "ShaderCache");
            AddDir(c, userData, "GrShaderCache");
            AddDir(c, userData, "GraphiteDawnCache");
            if (c.Locations.Count > 0) list.Add(c);
        }

        static void AddElectronApp(CleanCategory c, string appDir)
        {
            if (!Directory.Exists(appDir)) return;
            string[] cacheDirs = { "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "CachedData", "CachedExtensionVSIXs" };
            foreach (string cd in cacheDirs) AddDir(c, appDir, cd);
        }

        /// <summary>Builds the list of things that can be cleaned on this machine right now.</summary>
        public static List<CleanCategory> BuildCatalog()
        {
            List<CleanCategory> list = new List<CleanCategory>();
            CleanCategory c;

            // ---------------- System ----------------
            c = Cat("user-temp", "System", "Temporary files",
                "Your Temp folder. Only files untouched for more than " + AgeText(Settings.TempMinAgeHours) + ", so running installers are safe.", false, true);
            string temp = SafePath.UserTemp; // from the profile location, never from the TEMP/TMP variables
            if (Directory.Exists(temp)) c.Locations.Add(new CleanLocation(temp, "*", true, Settings.TempMinAgeHours));
            list.Add(c);

            c = Cat("win-temp", "System", "Windows temporary files",
                "The system-wide Temp folder, files older than " + AgeText(Settings.TempMinAgeHours) + ".", true, true);
            string wtemp = Path.Combine(Win, "Temp");
            if (Directory.Exists(wtemp)) c.Locations.Add(new CleanLocation(wtemp, "*", true, Settings.TempMinAgeHours));
            list.Add(c);

            c = Cat("wu-cache", "System", "Windows Update download cache",
                "Installers for updates that are already applied. Windows re-downloads anything it still needs.", true, true);
            c.ServiceToPause = "wuauserv";
            AddDir(c, Win, "SoftwareDistribution", "Download");
            list.Add(c);

            c = Cat("do-cache", "System", "Delivery Optimization cache",
                "Update pieces kept for sharing with other PCs.", true, true);
            AddDir(c, Win, "ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache");
            list.Add(c);

            c = Cat("wer", "System", "Windows error reports",
                "Queued and archived crash reports.", false, true);
            AddDir(c, Local, "Microsoft", "Windows", "WER", "ReportArchive");
            AddDir(c, Local, "Microsoft", "Windows", "WER", "ReportQueue");
            AddDir(c, ProgramData, "Microsoft", "Windows", "WER", "ReportArchive");
            AddDir(c, ProgramData, "Microsoft", "Windows", "WER", "ReportQueue");
            AddDir(c, ProgramData, "Microsoft", "Windows", "WER", "Temp");
            list.Add(c);

            c = Cat("dumps", "System", "Crash dumps",
                "Memory dumps written when apps or Windows crashed. Only useful if you are debugging a crash.", false, true);
            AddDir(c, Local, "CrashDumps");
            AddDir(c, Win, "Minidump");
            AddDir(c, Win, "LiveKernelReports");
            list.Add(c);

            c = Cat("inet-cache", "System", "Windows web cache",
                "Temporary internet files used by Windows components and older apps.", false, true);
            AddDir(c, Local, "Microsoft", "Windows", "INetCache", "IE");
            AddDir(c, Local, "Microsoft", "Windows", "INetCache", "Low");
            list.Add(c);

            c = Cat("old-logs", "System", "Old Windows log files",
                "Servicing and setup logs older than 30 days.", true, false);
            string cbs = Path.Combine(Win, "Logs", "CBS");
            if (Directory.Exists(cbs)) c.Locations.Add(new CleanLocation(cbs, "*", true, 24 * 30));
            string dismLogs = Path.Combine(Win, "Logs", "DISM");
            if (Directory.Exists(dismLogs)) c.Locations.Add(new CleanLocation(dismLogs, "*", true, 24 * 30));
            list.Add(c);

            c = Cat("thumbs", "System", "Thumbnail cache",
                "Explorer rebuilds thumbnails as you browse folders. Files in use are skipped.", false, false);
            string explorer = Path.Combine(Local, "Microsoft", "Windows", "Explorer");
            if (Directory.Exists(explorer))
            {
                c.Locations.Add(new CleanLocation(explorer, "thumbcache_*.db", false, 0));
                c.Locations.Add(new CleanLocation(explorer, "iconcache_*.db", false, 0));
            }
            list.Add(c);

            c = Cat("shader", "System", "Graphics shader cache",
                "DirectX, NVIDIA, AMD and Intel shader caches. Games rebuild them, with brief stutter on first launch.", false, false);
            AddDir(c, Local, "D3DSCache");
            AddDir(c, Local, "NVIDIA", "DXCache");
            AddDir(c, Local, "NVIDIA", "GLCache");
            AddDir(c, Local, "AMD", "DxCache");
            AddDir(c, Local, "AMD", "DxcCache");
            AddDir(c, Local, "AMD", "GLCache");
            AddDir(c, Local, "Intel", "ShaderCache");
            list.Add(c);

            c = Cat("recycle", "System", "Recycle Bin",
                "Permanently removes everything in the Recycle Bin. Off by default.", false, false);
            c.IsRecycleBin = true;
            list.Add(c);

            // ---------------- Browsers ----------------
            AddChromium(list, "chrome", "Google Chrome", Path.Combine(Local, "Google", "Chrome", "User Data"), "chrome");
            AddChromium(list, "edge", "Microsoft Edge", Path.Combine(Local, "Microsoft", "Edge", "User Data"), "msedge");
            AddChromium(list, "brave", "Brave", Path.Combine(Local, "BraveSoftware", "Brave-Browser", "User Data"), "brave");
            AddChromium(list, "vivaldi", "Vivaldi", Path.Combine(Local, "Vivaldi", "User Data"), "vivaldi");

            string operaCache = Path.Combine(Local, "Opera Software", "Opera Stable");
            if (Directory.Exists(operaCache))
            {
                c = Cat("opera", "Browsers", "Opera cache", "Cached web files only. Cookies, history and passwords are not touched.", false, true);
                c.BlockingProcesses = new string[] { "opera" }; c.BlockingAppName = "Opera";
                AddElectronApp(c, operaCache);
                AddElectronApp(c, Path.Combine(operaCache, "Default"));
                if (c.Locations.Count > 0) list.Add(c);
            }

            string ffProfiles = Path.Combine(Local, "Mozilla", "Firefox", "Profiles");
            if (Directory.Exists(ffProfiles))
            {
                c = Cat("firefox", "Browsers", "Mozilla Firefox cache", "Cached web files only. Cookies, history and passwords are not touched.", false, true);
                c.BlockingProcesses = new string[] { "firefox" }; c.BlockingAppName = "Firefox";
                try
                {
                    foreach (string p in Directory.GetDirectories(ffProfiles))
                    {
                        AddDir(c, p, "cache2");
                        AddDir(c, p, "startupCache");
                        AddDir(c, p, "jumpListCache");
                    }
                }
                catch { }
                if (c.Locations.Count > 0) list.Add(c);
            }

            // ---------------- Apps ----------------
            AddApp(list, "discord", "Discord", new string[] { "Discord" }, Path.Combine(Roaming, "discord"));
            AddApp(list, "slack", "Slack", new string[] { "slack" }, Path.Combine(Roaming, "Slack"));
            AddApp(list, "teams", "Microsoft Teams (classic)", new string[] { "Teams" }, Path.Combine(Roaming, "Microsoft", "Teams"));
            AddApp(list, "vscode", "Visual Studio Code", new string[] { "Code" }, Path.Combine(Roaming, "Code"));
            AddApp(list, "cursor", "Cursor", new string[] { "Cursor" }, Path.Combine(Roaming, "Cursor"));
            AddApp(list, "notion", "Notion", new string[] { "Notion" }, Path.Combine(Roaming, "Notion"));
            AddApp(list, "figma", "Figma", new string[] { "Figma" }, Path.Combine(Roaming, "Figma", "DesktopProfile"));
            AddApp(list, "postman", "Postman", new string[] { "Postman" }, Path.Combine(Roaming, "Postman"));

            string spotify = Path.Combine(Local, "Spotify");
            if (Directory.Exists(spotify))
            {
                c = Cat("spotify", "Apps", "Spotify cache", "Streamed audio cache. Downloaded songs are kept.", false, false);
                c.BlockingProcesses = new string[] { "Spotify" }; c.BlockingAppName = "Spotify";
                AddDir(c, spotify, "Data");
                AddDir(c, spotify, "Browser", "Cache");
                if (c.Locations.Count > 0) list.Add(c);
            }

            // ---------------- Developer ----------------
            c = Cat("npm", "Developer", "npm cache", "Downloaded package tarballs. npm re-downloads on the next install.", false, false);
            AddDir(c, Local, "npm-cache", "_cacache");
            AddDir(c, Local, "npm-cache", "_logs");
            if (c.Locations.Count > 0) list.Add(c);

            c = Cat("yarn-pnpm", "Developer", "Yarn and pnpm caches", "Downloaded packages. Re-downloaded on the next install.", false, false);
            AddDir(c, Local, "Yarn", "Cache");
            AddDir(c, Local, "pnpm-cache");
            if (c.Locations.Count > 0) list.Add(c);

            c = Cat("pip", "Developer", "pip cache", "Downloaded Python packages and built wheels.", false, false);
            AddDir(c, Local, "pip", "cache");
            if (c.Locations.Count > 0) list.Add(c);

            c = Cat("nuget", "Developer", "NuGet HTTP cache", "Cached NuGet feed responses. Installed packages are kept.", false, false);
            AddDir(c, Local, "NuGet", "v3-cache");
            AddDir(c, Local, "NuGet", "plugins-cache");
            if (c.Locations.Count > 0) list.Add(c);

            // Final gate: drop any location that fails the safety guard.
            foreach (CleanCategory cat in list)
                cat.Locations.RemoveAll(delegate(CleanLocation l) { return !SafePath.IsValidCleanRoot(l.Root); });
            return list;
        }

        static void AddApp(List<CleanCategory> list, string id, string name, string[] processes, string appDir)
        {
            if (!Directory.Exists(appDir)) return;
            CleanCategory c = Cat(id, "Apps", name + " cache", "Cached files only. Settings and sign-in are kept.", false, false);
            c.BlockingProcesses = processes; c.BlockingAppName = name;
            AddElectronApp(c, appDir);
            if (c.Locations.Count > 0) list.Add(c);
        }

        public static CleanAvailability GetAvailability(CleanCategory c)
        {
            if (c.RequiresAdmin && !Elevation.IsElevated) return CleanAvailability.NeedsAdmin;
            if (c.BlockingProcesses != null && ProcessRunner.IsProcessRunning(c.BlockingProcesses)) return CleanAvailability.AppRunning;
            return CleanAvailability.Ready;
        }

        /// <summary>Measures a category. Never modifies anything.</summary>
        public static CategoryScan Scan(CleanCategory c, CancellationToken ct)
        {
            CategoryScan scan = new CategoryScan();
            scan.Category = c;
            scan.Availability = GetAvailability(c);

            if (c.IsRecycleBin)
            {
                long bytes, items;
                if (Native.QueryRecycleBin(out bytes, out items)) { scan.Bytes = bytes; scan.Files = (int)Math.Min(int.MaxValue, items); }
                if (scan.Files == 0 && scan.Availability == CleanAvailability.Ready) scan.Availability = CleanAvailability.NothingFound;
                return scan;
            }

            DateTime now = DateTime.UtcNow;
            foreach (CleanLocation loc in c.Locations)
            {
                if (!SafePath.IsValidCleanRoot(loc.Root)) continue;
                // A root that is (or sits behind) a junction or symlink is ignored completely.
                if (!SafePath.ResolvesToItself(loc.Root)) continue;
                DateTime cutoff = now.AddHours(-loc.MinAgeHours);
                foreach (FileInfo f in SafePath.EnumerateFiles(loc.Root, loc.Pattern, loc.Recursive))
                {
                    if (ct.IsCancellationRequested) return scan;
                    try
                    {
                        if (loc.MinAgeHours > 0 && (f.LastWriteTimeUtc > cutoff || f.CreationTimeUtc > cutoff)) continue;
                        if (Settings.IsExcluded(f.FullName)) continue; // the user's own "never clean this" list
                        ScanFile sf = new ScanFile();
                        sf.Path = f.FullName; sf.Size = f.Length; sf.Root = loc.Root; sf.MinAgeHours = loc.MinAgeHours;
                        scan.Items.Add(sf);
                        scan.Bytes += sf.Size;
                    }
                    catch { }
                }
            }
            scan.Files = scan.Items.Count;
            if (scan.Files == 0 && scan.Availability == CleanAvailability.Ready) scan.Availability = CleanAvailability.NothingFound;
            return scan;
        }

        /// <summary>Deletes the files found by a scan. Files that are in use or fail the safety guard are skipped.</summary>
        public static CleanOutcome Clean(CategoryScan scan, CancellationToken ct, Action<int, int> progress)
        {
            CleanOutcome outcome = new CleanOutcome();
            CleanCategory c = scan.Category;
            if (GetAvailability(c) != CleanAvailability.Ready) { outcome.Skipped = scan.Files; return outcome; }
            // If the settings file exists but cannot be read, the never-clean list is unknown: delete nothing.
            if (Settings.LoadFailed) { outcome.Skipped = scan.Files; return outcome; }

            if (c.IsRecycleBin)
            {
                if (Native.EmptyRecycleBin()) { outcome.BytesFreed = scan.Bytes; outcome.Deleted = scan.Files; }
                else outcome.Skipped = scan.Files;
                History.Add("Cleaner", "Emptied Recycle Bin (" + Fmt.Bytes(outcome.BytesFreed) + ")");
                return outcome;
            }

            bool restartService = false;
            if (!string.IsNullOrEmpty(c.ServiceToPause)) restartService = StopService(c.ServiceToPause);
            try
            {
                int i = 0, total = scan.Items.Count;
                DateTime now = DateTime.UtcNow;
                Dictionary<string, bool> rootOk = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                // Folders this run removed files from; only these may be removed afterwards if they end up empty.
                HashSet<string> touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, string> dirRoot = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                foreach (ScanFile sf in scan.Items)
                {
                    if (ct.IsCancellationRequested) break;
                    i++;
                    if (progress != null && (i % 200 == 0 || i == total)) progress(i, total);
                    try
                    {
                        string root = sf.Root;
                        bool ok;
                        if (!rootOk.TryGetValue(root, out ok))
                        {
                            // Re-verified at clean time: the scan may be old, and the folder may have been swapped for a link since.
                            ok = SafePath.IsValidCleanRoot(root) && SafePath.ResolvesToItself(root);
                            rootOk[root] = ok;
                        }
                        if (!ok || !SafePath.CanDeleteFile(sf.Path, root) || Settings.IsExcluded(sf.Path)) { outcome.Skipped++; continue; }
                        if (!File.Exists(sf.Path)) continue; // already gone

                        // Delete through a handle: Windows reports where the handle really points, that location
                        // is checked against the root, and the same handle is deleted. Age is re-checked too.
                        DateTime? cutoff = sf.MinAgeHours > 0 ? (DateTime?)now.AddHours(-sf.MinAgeHours) : null;
                        long size;
                        bool deleted = Native.DeleteFileByHandle(sf.Path, delegate(string final) { return SafePath.CanDeleteFile(final, root); }, cutoff, out size);
                        if (!deleted) { outcome.Skipped++; continue; }
                        outcome.Deleted++;
                        outcome.BytesFreed += size;
                        string parent = Path.GetDirectoryName(sf.Path);
                        if (parent != null && SafePath.IsUnder(parent, root) && touched.Add(parent)) dirRoot[parent] = root;
                    }
                    catch { outcome.Skipped++; }
                }

                // Remove folders that this run emptied (deepest first), then their parents if those became empty too.
                Queue<string> work = new Queue<string>(touched.OrderByDescending(delegate(string d) { return d.Length; }));
                while (work.Count > 0)
                {
                    string dir = work.Dequeue();
                    string root = dirRoot[dir];
                    if (!Native.DeleteEmptyDirectoryByHandle(dir, delegate(string final) { return SafePath.CanDeleteFile(final, root); })) continue;
                    string parent = Path.GetDirectoryName(dir);
                    if (parent != null && SafePath.IsUnder(parent, root)) { dirRoot[parent] = root; work.Enqueue(parent); } // each step needs a successful removal, so this ends
                }
            }
            finally
            {
                if (restartService) StartService(c.ServiceToPause);
            }
            History.Add("Cleaner", c.Name + ": removed " + outcome.Deleted + " files (" + Fmt.Bytes(outcome.BytesFreed) + "), skipped " + outcome.Skipped);
            return outcome;
        }

        /// <summary>Stops a service if it is running. Returns true when it was running and has been stopped.</summary>
        static bool StopService(string name)
        {
            try
            {
                using (ServiceController sc = new ServiceController(name))
                {
                    if (sc.Status != ServiceControllerStatus.Running) return false;
                    sc.Stop();
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(25));
                    return true;
                }
            }
            catch { return false; }
        }

        static void StartService(string name)
        {
            try
            {
                using (ServiceController sc = new ServiceController(name))
                {
                    if (sc.Status == ServiceControllerStatus.Stopped) sc.Start();
                }
            }
            catch { }
        }
    }
}
