using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Microsoft.Win32;
using TuneForge.Core;

namespace TuneForge.Cli
{
    /// <summary>
    /// Engine self-tests. Everything destructive runs inside a throw-away sandbox folder and a
    /// throw-away registry key created by the test itself.
    /// </summary>
    static class SelfTest
    {
        static int _pass, _fail;

        static void Check(bool ok, string what)
        {
            if (ok) { _pass++; Console.WriteLine("  ok    " + what); }
            else { _fail++; Console.WriteLine("  FAIL  " + what); }
        }

        public static int Run(bool withRecycle)
        {
            _pass = 0; _fail = 0;
            string sandbox = Path.Combine(SafePath.UserTemp, "tf-selftest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(sandbox);
            AppPaths.HistoryFileOverride = Path.Combine(sandbox, "history.log");
            Settings.FileOverride = Path.Combine(sandbox, "settings.json");
            Boost.StateFileOverride = Path.Combine(sandbox, "boost.json");
            try
            {
                Section("Safety guard", SafetyGuard, sandbox);
                Section("Cleaner engine (sandbox)", CleanerSandbox, sandbox);
                Section("Command parsing", CommandParsing, sandbox);
                Section("winget table parser", WingetParser, sandbox);
                Section("Leftover scanner (sandbox app)", delegate(string s) { LeftoverSandbox(s, withRecycle); }, sandbox);
                Section("Settings and exclusions", SettingsAndExclusions, sandbox);
                Section("Large-file finder", delegate(string s) { LargeFilesTest(s, withRecycle); }, sandbox);
                Section("File tools (throw-away folder in your profile)", delegate(string s) { FileToolsTest(s, withRecycle); }, sandbox);
                Section("Startup toggle (throw-away entry)", StartupToggle, sandbox);
                Section("History log", HistoryLog, sandbox);
                Section("Starting our own program again", SelfLaunch, sandbox);
                Section("Updates of TuneForge itself (throw-away key)", delegate(string s) { UpdateTests.Run(s, Check); }, sandbox);
                Section("Boost (stand-in app, no real settings changed)", BoostTest, sandbox);
                Section("Hardware decoders (hand-made data)", delegate { HardwareTests.Decoders(Check); HardwareTests.GraphicsSheet(Check); }, sandbox);
                Section("Hardware advice and change tracking (made-up PC)", delegate(string s) { HardwareTests.AdviceAndHistory(s, Check); HardwareTests.Timings(s, Check); HardwareTests.Speed(Check); }, sandbox);
                Section("Hardware of this PC against Windows", delegate { HardwareTests.Live(Check); }, sandbox);
                Section("Live read-only probes", LiveProbes, sandbox);
            }
            finally
            {
                try { Directory.Delete(sandbox, true); } catch { }
            }
            Console.WriteLine();
            Console.WriteLine(_fail == 0 ? "ALL " + _pass + " CHECKS PASSED" : _fail + " FAILED, " + _pass + " passed");
            return _fail == 0 ? 0 : 1;
        }

        static void Section(string name, Action<string> body, string sandbox)
        {
            Console.WriteLine();
            Console.WriteLine(name);
            try { body(sandbox); }
            catch (Exception ex) { Check(false, "unexpected exception: " + ex.Message); }
        }

        static void Touch(string path, int ageHours)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, new string('x', 1000));
            DateTime t = DateTime.UtcNow.AddHours(-ageHours);
            File.SetCreationTimeUtc(path, t);
            File.SetLastWriteTimeUtc(path, t);
        }

        // ------------------------------------------------------------------
        static void SafetyGuard(string sandbox)
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

            Check(!SafePath.IsValidCleanRoot(@"C:\"), "drive root is not a valid cleaning root");
            Check(!SafePath.IsValidCleanRoot(win), "Windows folder is not a valid cleaning root");
            Check(!SafePath.IsValidCleanRoot(Path.Combine(win, "WinSxS", "Temp")), "nothing under WinSxS can be a cleaning root");
            Check(!SafePath.IsValidCleanRoot(Path.Combine(win, "Installer")), "Windows\\Installer is refused");
            Check(!SafePath.IsValidCleanRoot(Path.Combine(win, "System32", "config")), "System32 is refused");
            Check(!SafePath.IsValidCleanRoot(Path.Combine(docs, "Projects")), "Documents is refused");
            Check(!SafePath.IsValidCleanRoot(@"\\server\share\temp"), "network paths are refused");
            Check(!SafePath.IsValidCleanRoot(@"relative\temp"), "relative paths are refused");
            Check(!SafePath.IsValidCleanRoot(@"C:temp\cache"), "drive-relative paths are refused");
            Check(!SafePath.IsValidCleanRoot(@"\temp\cache"), "root-relative paths are refused");
            Check(!SafePath.IsValidCleanRoot(profile), "the user profile is not a valid cleaning root (what TEMP falls back to when unset)");
            Check(!SafePath.IsValidCleanRoot(Path.Combine(win, "INF")), "an arbitrary Windows folder is refused");
            Check(!SafePath.IsValidCleanRoot(Path.Combine(win, "Help", "en-US")), "only listed Windows cache folders are allowed");
            Check(!SafePath.IsValidCleanRoot(Path.Combine(pf, "Microsoft Office", "root")), "nothing under Program Files is a cleaning root");
            Check(!SafePath.IsValidCleanRoot(@"D:\Work\project\temp"), "folders outside the profile and the listed system caches are refused");
            Check(!SafePath.IsValidCleanRoot(Path.Combine(profile, "AppData")), "AppData itself is refused");
            Check(!SafePath.IsValidCleanRoot(docs + "::$INDEX_ALLOCATION"), "alternate-data-stream spellings are refused");
            Check(SafePath.IsValidCleanRoot(SafePath.UserTemp) && SafePath.UserTemp.EndsWith(@"AppData\Local\Temp", StringComparison.OrdinalIgnoreCase), "the user temp folder comes from the profile, not from the TEMP variable");
            Check(SafePath.IsValidCleanRoot(Path.Combine(win, "Temp")), "Windows\\Temp is a valid cleaning root");
            Check(SafePath.IsValidCleanRoot(sandbox), "sandbox is a valid cleaning root");

            Check(!SafePath.CanDeleteFile(Path.Combine(profile, "file.txt"), sandbox), "file outside its root is refused");
            Check(!SafePath.CanDeleteFile(Path.Combine(sandbox, "..", "escape.txt"), sandbox), "path traversal out of the root is refused");
            Check(!SafePath.CanDeleteFile(sandbox, sandbox), "the root itself is never a deletable file");
            Check(SafePath.CanDeleteFile(Path.Combine(sandbox, "a", "b.tmp"), sandbox), "file inside the root is allowed");

            Check(!SafePath.CanRemoveLeftover(pf), "Program Files itself is never a leftover");
            Check(!SafePath.CanRemoveLeftover(profile), "the user profile is never a leftover");
            Check(!SafePath.CanRemoveLeftover(Path.GetDirectoryName(profile)), "C:\\Users is never a leftover");
            Check(!SafePath.CanRemoveLeftover(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)), "AppData\\Local is never a leftover");
            Check(!SafePath.CanRemoveLeftover(Path.Combine(docs, "SomeApp")), "folders inside Documents are never leftovers");
            Check(!SafePath.CanRemoveLeftover(@"C:\SomeTopLevelFolder"), "top-level folders are never leftovers");
            Check(!SafePath.CanRemoveLeftover(Path.Combine(win, "System32", "drivers")), "System32 content is never a leftover");
            Check(SafePath.CanRemoveLeftover(Path.Combine(pf, "Some Vendor", "Some App")), "an app folder under Program Files can be a leftover");
            Check(!SafePath.CanRemoveLeftover(Path.Combine(Path.GetDirectoryName(profile), "Public", "SomeApp")), "C:\\Users\\Public is not a leftover location");
            Check(!SafePath.CanRemoveLeftover(Path.Combine(profile, "source", "SomeApp")), "the user's own folders outside AppData are not leftover locations");
            Check(!SafePath.CanRemoveLeftover(@"D:\Work\SomeApp"), "other drives are not leftover locations for name matches");
            Check(SafePath.CanRemoveInstallFolder(@"D:\Games\SomeApp"), "a recorded install folder on another drive can be offered");
            Check(!SafePath.CanRemoveInstallFolder(Path.Combine(profile, "source", "SomeApp")), "a recorded install folder among the user's own folders is refused");
            Check(!SafePath.CanRemoveInstallFolder(Path.Combine(Path.GetDirectoryName(profile), "Public", "SomeApp")), "a recorded install folder under C:\\Users\\Public is refused");
            Check(!SafePath.CanRemoveInstallFolder(Path.Combine(win, "SomeApp")), "a recorded install folder inside Windows is refused");
        }

        // ------------------------------------------------------------------
        static void CleanerSandbox(string sandbox)
        {
            string root = Path.Combine(sandbox, "cleanroot");
            string precious = Path.Combine(sandbox, "precious");
            Touch(Path.Combine(root, "old1.tmp"), 72);
            Touch(Path.Combine(root, "sub", "old2.tmp"), 72);
            Touch(Path.Combine(root, "sub", "deep", "old3.tmp"), 72);
            Touch(Path.Combine(root, "fresh.tmp"), 0);
            Touch(Path.Combine(root, "keepdir", "fresh2.tmp"), 1);
            Touch(Path.Combine(root, "readonly.tmp"), 72);
            File.SetAttributes(Path.Combine(root, "readonly.tmp"), FileAttributes.ReadOnly);
            Touch(Path.Combine(root, "locked.tmp"), 72);
            Touch(Path.Combine(precious, "important.txt"), 72);

            // A junction inside the cleaning root that points at data outside it.
            string junction = Path.Combine(root, "link-to-precious");
            ProcessResult mk = ProcessRunner.Run(ProcessRunner.System32("cmd.exe"), "/d /c mklink /J \"" + junction + "\" \"" + precious + "\"", 10000);
            bool junctionMade = Directory.Exists(junction);
            Check(junctionMade, "test junction created");

            CleanCategory cat = new CleanCategory();
            cat.Id = "test"; cat.Name = "Self-test"; cat.Group = "Test";
            cat.Locations.Add(new CleanLocation(root, "*", true, 24));

            using (FileStream lockHandle = new FileStream(Path.Combine(root, "locked.tmp"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                CategoryScan scan = CleanerEngine.Scan(cat, CancellationToken.None);
                Check(scan.Files == 5, "scan finds exactly the 5 old files (found " + scan.Files + ")");
                Check(scan.Bytes == 5000, "scan reports the right size (" + scan.Bytes + " bytes)");
                bool sawPrecious = false;
                foreach (ScanFile f in scan.Items) if (f.Path.IndexOf("important.txt", StringComparison.OrdinalIgnoreCase) >= 0) sawPrecious = true;
                Check(!sawPrecious, "scan does not follow the junction");
                Check(File.Exists(Path.Combine(root, "old1.tmp")), "scanning deletes nothing");

                CleanOutcome outcome = CleanerEngine.Clean(scan, CancellationToken.None, null);
                Check(outcome.Deleted == 4, "clean deletes the 4 unlocked old files (deleted " + outcome.Deleted + ")");
                Check(outcome.Skipped == 1, "the file in use is skipped, not forced (skipped " + outcome.Skipped + ")");
                Check(outcome.BytesFreed == 4000, "bytes freed is accurate (" + outcome.BytesFreed + ")");
            }

            Check(!File.Exists(Path.Combine(root, "old1.tmp")), "old file removed");
            Check(!File.Exists(Path.Combine(root, "readonly.tmp")), "read-only old file removed");
            Check(File.Exists(Path.Combine(root, "fresh.tmp")), "file newer than 24h is kept");
            Check(File.Exists(Path.Combine(root, "keepdir", "fresh2.tmp")), "fresh file in sub-folder is kept");
            Check(File.Exists(Path.Combine(root, "locked.tmp")), "locked file is still there");
            Check(!Directory.Exists(Path.Combine(root, "sub")), "emptied sub-folders are removed");
            Check(Directory.Exists(root), "the cleaning root itself is kept");
            Check(File.Exists(Path.Combine(precious, "important.txt")), "data behind the junction is untouched");
            Check(!junctionMade || Directory.Exists(junction), "the junction itself is left alone");

            // A scan result that was tampered with must not escape its root.
            CategoryScan forged = new CategoryScan();
            forged.Category = cat;
            ScanFile evil = new ScanFile();
            evil.Path = Path.Combine(precious, "important.txt"); evil.Size = 1000; evil.Root = root;
            forged.Items.Add(evil);
            forged.Files = 1;
            CleanOutcome forgedOutcome = CleanerEngine.Clean(forged, CancellationToken.None, null);
            Check(forgedOutcome.Deleted == 0 && File.Exists(evil.Path), "a file outside the declared root is refused at delete time");

            // Attack: a folder inside the root is swapped for a junction after the scan. The path still
            // "looks" inside the root, but the file really lives outside it.
            if (junctionMade)
            {
                CategoryScan swapped = new CategoryScan();
                swapped.Category = cat;
                ScanFile viaLink = new ScanFile();
                viaLink.Path = Path.Combine(junction, "important.txt"); viaLink.Size = 1000; viaLink.Root = root;
                swapped.Items.Add(viaLink);
                swapped.Files = 1;
                CleanOutcome so = CleanerEngine.Clean(swapped, CancellationToken.None, null);
                Check(so.Deleted == 0 && File.Exists(Path.Combine(precious, "important.txt")), "a file reached through a swapped-in junction is refused (real location checked)");

                // Attack: the cleaning root itself is a junction to somewhere else.
                string linkRoot = Path.Combine(sandbox, "linkroot");
                ProcessRunner.Run(ProcessRunner.System32("cmd.exe"), "/d /c mklink /J \"" + linkRoot + "\" \"" + precious + "\"", 10000);
                CleanCategory linked = new CleanCategory();
                linked.Id = "t2"; linked.Name = "Linked root"; linked.Group = "Test";
                linked.Locations.Add(new CleanLocation(Path.Combine(linkRoot, "sub"), "*", true, 0));
                Touch(Path.Combine(precious, "sub", "data.bin"), 72);
                CategoryScan ls = CleanerEngine.Scan(linked, CancellationToken.None);
                Check(ls.Files == 0, "a root that sits behind a junction is ignored by the scan");
                ScanFile behind = new ScanFile();
                behind.Path = Path.Combine(linkRoot, "sub", "data.bin"); behind.Size = 1000; behind.Root = Path.Combine(linkRoot, "sub");
                ls.Items.Add(behind); ls.Files = 1;
                CleanOutcome lo = CleanerEngine.Clean(ls, CancellationToken.None, null);
                Check(lo.Deleted == 0 && File.Exists(Path.Combine(precious, "sub", "data.bin")), "and refused again at clean time");
                try { Directory.Delete(linkRoot, false); } catch { }
            }

            // A stale scan: the file was recreated since, so it is fresh now and must be kept.
            Touch(Path.Combine(root, "recreated.tmp"), 0);
            CategoryScan stale = new CategoryScan();
            stale.Category = cat;
            ScanFile fresh = new ScanFile();
            fresh.Path = Path.Combine(root, "recreated.tmp"); fresh.Size = 1000; fresh.Root = root; fresh.MinAgeHours = 24;
            stale.Items.Add(fresh); stale.Files = 1;
            Check(CleanerEngine.Clean(stale, CancellationToken.None, null).Deleted == 0 && File.Exists(fresh.Path), "the 24-hour rule is re-checked when deleting, not only when scanning");

            // Only folders emptied by this run are removed.
            string preEmpty = Path.Combine(root, "already-empty");
            Directory.CreateDirectory(preEmpty);
            Touch(Path.Combine(root, "gone", "old.tmp"), 72);
            CleanOutcome eo = CleanerEngine.Clean(CleanerEngine.Scan(cat, CancellationToken.None), CancellationToken.None, null);
            Check(eo.Deleted == 2 && !Directory.Exists(Path.Combine(root, "gone")), "a folder emptied by the clean is removed (deleted " + eo.Deleted + ")");
            Check(Directory.Exists(preEmpty), "a folder that was already empty (maybe just created by an installer) is left alone");

            if (junctionMade) { try { Directory.Delete(junction, false); } catch { } }

            // Catalog sanity on the real machine: every location must pass the guard.
            List<CleanCategory> catalog = CleanerEngine.BuildCatalog();
            bool allSafe = true; int locations = 0;
            foreach (CleanCategory c in catalog)
                foreach (CleanLocation l in c.Locations) { locations++; if (!SafePath.IsValidCleanRoot(l.Root)) allSafe = false; }
            Check(catalog.Count >= 8, "catalog builds (" + catalog.Count + " categories, " + locations + " locations)");
            Check(allSafe, "every catalog location passes the safety guard");
        }

        // ------------------------------------------------------------------
        static void CommandParsing(string sandbox)
        {
            string exe, args;
            Uninstaller.SplitCommand("\"C:\\Program Files\\App One\\unins000.exe\" /SILENT", out exe, out args);
            Check(exe == "C:\\Program Files\\App One\\unins000.exe" && args == "/SILENT", "quoted uninstall command");
            Uninstaller.SplitCommand("C:\\Program Files\\App One\\uninstall.exe /S _?=C:\\Program Files\\App One", out exe, out args);
            Check(exe == "C:\\Program Files\\App One\\uninstall.exe" && args.StartsWith("/S"), "unquoted path with spaces");
            Uninstaller.SplitCommand("MsiExec.exe /X{11111111-2222-3333-4444-555555555555}", out exe, out args);
            Check(exe == "MsiExec.exe" && args.StartsWith("/X{"), "msiexec command");
            Uninstaller.SplitCommand("rundll32.exe C:\\x\\y.dll,Uninstall", out exe, out args);
            Check(exe == "rundll32.exe", "rundll32 command");
            Check(StartupManager.ExtractExecutable("\"C:\\A B\\app.exe\" --minimized") == "C:\\A B\\app.exe", "startup command, quoted");
            Check(StartupManager.ExtractExecutable("C:\\A B\\app.exe -autostart") == "C:\\A B\\app.exe", "startup command, unquoted with spaces");

            Check(LeftoverScanner.Normalize("Acme Rocket 2.4.1 (x64)") == "acme rocket", "name normalisation strips version and architecture");
            Check(LeftoverScanner.Normalize("7-Zip 24.08 (x64 edition)") == "7 zip", "name normalisation handles punctuation");
            Check(LeftoverScanner.NormalizePublisher("Acme Software, Inc.") == "acme", "publisher normalisation strips company suffixes");
            Check(InstalledApps.PrettyPackageName("Microsoft.WindowsCalculator") == "Microsoft Windows Calculator", "Store package name prettified");
        }

        // ------------------------------------------------------------------
        static void WingetParser(string sandbox)
        {
            string sample =
                "   - \r   \\ \rName                              Id                         Version       Available     Source\r\n" +
                "--------------------------------------------------------------------------------------------------\r\n" +
                "Git                               Git.Git                    2.44.0        2.47.1        winget\r\n" +
                "Microsoft Visual Studio Code      Microsoft.VisualStudioCode 1.89.0        1.95.3        winget\r\n" +
                "Some Very Long Application Name…  Vendor.LongApp             < 3.0         3.1.0         winget\r\n" +
                "3 upgrades available.\r\n" +
                "\r\n" +
                "The following packages have an upgrade available, but require explicit targeting for upgrade:\r\n" +
                "Name    Id              Version Available Source\r\n" +
                "------------------------------------------------\r\n" +
                "Discord Discord.Discord 1.0.9   1.0.10    winget\r\n";
            List<SoftwareUpdate> list = Winget.ParseTable(sample);
            Check(list.Count == 3, "parses 3 rows and stops at the summary line (got " + list.Count + ")");
            if (list.Count == 3)
            {
                Check(list[0].Name == "Git" && list[0].Id == "Git.Git" && list[0].Current == "2.44.0" && list[0].Available == "2.47.1", "simple row");
                Check(list[1].Name == "Microsoft Visual Studio Code" && list[1].Id == "Microsoft.VisualStudioCode", "name containing spaces");
                Check(list[2].Id == "Vendor.LongApp" && list[2].Current == "< 3.0" && list[2].Available == "3.1.0", "truncated name and '< version'");
            }
            Check(Winget.ParseTable("No installed package found matching input criteria.").Count == 0, "no-updates output gives an empty list");
            Check(Winget.ParseTable("").Count == 0, "empty output gives an empty list");
        }

        // ------------------------------------------------------------------
        static void LeftoverSandbox(string sandbox, bool withRecycle)
        {
            string tag = Guid.NewGuid().ToString("N").Substring(0, 6);
            string pub = "TfTestVendor" + tag, appName = "TfTestApp" + tag;
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string pubDir = Path.Combine(local, pub);
            string appDir = Path.Combine(pubDir, appName);
            string regPub = @"SOFTWARE\" + pub;
            try
            {
                Directory.CreateDirectory(appDir);
                File.WriteAllText(Path.Combine(appDir, "settings.json"), "{}");
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(regPub + "\\" + appName)) k.SetValue("Installed", 1);

                InstalledApp fake = new InstalledApp();
                fake.Name = appName + " 1.2.3 (x64)"; fake.Publisher = pub + " Inc."; fake.InstallLocation = Path.Combine(sandbox, "gone");
                fake.UninstallString = "\"" + Path.Combine(sandbox, "gone", "uninstall.exe") + "\"";

                // Some app sandboxes (packaged apps such as the one hosting a terminal) silently redirect new
                // AppData folders elsewhere. The scanner must refuse a redirected folder, so the test adapts.
                bool redirected = !SafePath.ResolvesToItself(appDir);
                List<Leftover> found = LeftoverScanner.Scan(fake, InstalledApps.ListDesktop());
                Leftover folder = null, key = null;
                foreach (Leftover l in found)
                {
                    if (l.Kind == LeftoverKind.Folder && string.Equals(l.Path, appDir, StringComparison.OrdinalIgnoreCase)) folder = l;
                    if (l.Kind == LeftoverKind.RegistryKey && l.Path.EndsWith(appName, StringComparison.OrdinalIgnoreCase)) key = l;
                }
                if (redirected) Check(folder == null, "this process has AppData redirected by an app sandbox: the redirected folder is correctly refused");
                else Check(folder != null, "finds the app's data folder under the publisher folder");
                Check(key != null, "finds the app's registry key under the publisher key");
                if (!redirected) Check(folder != null && folder.Confidence == LeftoverConfidence.VeryGood, "publisher + name match is rated very good");
                bool proposedPublisherRoot = false;
                foreach (Leftover l in found) if (string.Equals(l.Path, pubDir, StringComparison.OrdinalIgnoreCase)) proposedPublisherRoot = true;
                Check(!proposedPublisherRoot, "the shared publisher folder itself is never proposed");
                Check(found.Count == (redirected ? 1 : 2), "nothing unrelated is proposed (" + found.Count + " candidates)");

                // Registry removal with backup.
                if (key != null)
                {
                    LeftoverRemoval rr = LeftoverScanner.Remove(new Leftover[] { key }, appName);
                    bool gone;
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(regPub + "\\" + appName)) gone = k == null;
                    Check(rr.Removed == 1 && gone, "registry leftover removed");
                    Check(rr.BackupFile != null && File.Exists(rr.BackupFile) && new FileInfo(rr.BackupFile).Length > 50, "a .reg backup was written first");
                    if (rr.BackupFile != null) { try { File.Delete(rr.BackupFile); } catch { } }
                }

                if (withRecycle && folder != null)
                {
                    LeftoverRemoval fr = LeftoverScanner.Remove(new Leftover[] { folder }, appName);
                    Check(fr.Removed == 1 && !Directory.Exists(appDir), "folder leftover moved to the Recycle Bin");
                }
                else Console.WriteLine("  skip  Recycle Bin move (run with --with-recycle to include it)");
            }
            finally
            {
                try { if (Directory.Exists(pubDir)) Directory.Delete(pubDir, true); } catch { }
                try { Registry.CurrentUser.DeleteSubKeyTree(regPub, false); } catch { }
            }
        }

        // ------------------------------------------------------------------
        static void SettingsAndExclusions(string sandbox)
        {
            string root = Path.Combine(sandbox, "exroot");
            Touch(Path.Combine(root, "a.tmp"), 72);
            Touch(Path.Combine(root, "keep", "b.tmp"), 72);
            Touch(Path.Combine(root, "keep", "deep", "c.tmp"), 72);
            CleanCategory cat = new CleanCategory();
            cat.Id = "ex"; cat.Name = "Exclusion test"; cat.Group = "Test";
            cat.Locations.Add(new CleanLocation(root, "*", true, 0));

            Check(CleanerEngine.Scan(cat, CancellationToken.None).Files == 3, "without exclusions all 3 files are found");
            string err;
            Check(Settings.AddExclusion(Path.Combine(root, "keep"), out err), "a folder can be excluded");
            Check(!Settings.AddExclusion("relative\\path", out err) && err != null, "a relative path is rejected as an exclusion");
            CategoryScan scan = CleanerEngine.Scan(cat, CancellationToken.None);
            Check(scan.Files == 1, "files inside an excluded folder are not offered (found " + scan.Files + ")");

            // Exclusion added after the scan: the clean must still honour it.
            Settings.RemoveExclusion(Path.Combine(root, "keep"));
            CategoryScan before = CleanerEngine.Scan(cat, CancellationToken.None);
            Settings.AddExclusion(Path.Combine(root, "keep"), out err);
            CleanOutcome o = CleanerEngine.Clean(before, CancellationToken.None, null);
            Check(o.Deleted == 1 && File.Exists(Path.Combine(root, "keep", "b.tmp")) && File.Exists(Path.Combine(root, "keep", "deep", "c.tmp")),
                "an exclusion added after scanning is still honoured when cleaning");

            // Settings survive a reload and cannot be tampered into something dangerous.
            Settings.Reload();
            Check(Settings.ExcludedPaths.Count == 1, "exclusions are saved and loaded again");
            Settings.TempMinAgeHours = 1;
            Check(Settings.TempMinAgeHours == 24, "the temp-file age cannot be set below 24 hours");
            Settings.TempMinAgeHours = 72;
            Settings.Reload();
            Check(Settings.TempMinAgeHours == 72, "a longer temp-file age is saved");
            File.WriteAllText(Settings.FileOverride, "{\"tempMinAgeHours\":0,\"excludedPaths\":[\"..\\\\..\\\\x\",\"\\\\\\\\server\\\\share\"]}");
            Settings.Reload();
            Check(Settings.TempMinAgeHours == 24 && Settings.ExcludedPaths.Count == 0, "a tampered settings file falls back to safe values");
            // A settings file that exists but cannot be read: the never-clean list is unknown, so nothing may be deleted.
            File.WriteAllText(Settings.FileOverride, "{\"excludedPaths\":[\"C:\\\\Users\\\\x\\\\keep\"");   // cut off mid-write
            Settings.Reload();
            Check(Settings.LoadFailed && Settings.TempMinAgeHours == 24, "an unreadable settings file is detected and safe defaults apply");
            Touch(Path.Combine(root, "d.tmp"), 72);
            CategoryScan blocked = CleanerEngine.Scan(cat, CancellationToken.None);
            CleanOutcome bo = CleanerEngine.Clean(blocked, CancellationToken.None, null);
            Check(blocked.Files > 0 && bo.Deleted == 0 && File.Exists(Path.Combine(root, "d.tmp")), "while settings are unreadable the cleaner deletes nothing");
            Check(!Settings.AddExclusion(root, out err), "and settings cannot be silently overwritten");
            Check(Settings.ResetToDefaults() && !Settings.LoadFailed, "resetting the settings clears the block");
            Check(File.Exists(Settings.FileOverride + ".unreadable"), "the unreadable file is kept as a copy");
            Check(CleanerEngine.Clean(CleanerEngine.Scan(cat, CancellationToken.None), CancellationToken.None, null).Deleted > 0, "after the reset cleaning works again");
            File.Delete(Settings.FileOverride);
            Settings.Reload();

            // A read-only file that has a second hard link is left alone (clearing the attribute would affect the other name).
            string hlRoot = Path.Combine(sandbox, "hardlinks");
            Touch(Path.Combine(hlRoot, "original.tmp"), 72);
            ProcessRunner.Run(ProcessRunner.System32("cmd.exe"), "/d /c mklink /H \"" + Path.Combine(hlRoot, "second-name.tmp") + "\" \"" + Path.Combine(hlRoot, "original.tmp") + "\"", 10000);
            if (File.Exists(Path.Combine(hlRoot, "second-name.tmp")))
            {
                File.SetAttributes(Path.Combine(hlRoot, "original.tmp"), FileAttributes.ReadOnly);
                CleanCategory hl = new CleanCategory();
                hl.Id = "hl"; hl.Name = "Hard link test"; hl.Group = "Test";
                hl.Locations.Add(new CleanLocation(hlRoot, "*", true, 0));
                CleanOutcome ho = CleanerEngine.Clean(CleanerEngine.Scan(hl, CancellationToken.None), CancellationToken.None, null);
                bool stillReadOnly = (File.GetAttributes(Path.Combine(hlRoot, "original.tmp")) & FileAttributes.ReadOnly) != 0;
                Check(ho.Deleted == 0 && stillReadOnly, "a read-only file with a second hard link keeps its attributes and is skipped");
                File.SetAttributes(Path.Combine(hlRoot, "original.tmp"), FileAttributes.Normal);
            }

            string local = SafePath.LocalAppData, profileDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Check(local.EndsWith(@"\AppData\Local", StringComparison.OrdinalIgnoreCase) && SafePath.IsUnderProfile(local), "AppData is derived from the profile folder, not from redirectable registry values");
            Check(SafePath.IsOtherUsersProfile(Path.Combine(Path.GetDirectoryName(profileDir), "Public", "Videos")) && !SafePath.IsOtherUsersProfile(Path.Combine(profileDir, "Videos")), "other accounts' folders are recognised as not yours");
            string pfDir = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            Check(LeftoverScanner.CanRemoveWhileElevated(Path.Combine(pfDir, "Vendor", "App")) && !LeftoverScanner.CanRemoveWhileElevated(Path.Combine(local, "Vendor", "App")),
                "as administrator, leftovers are only removable where a standard program cannot swap folders");
            Check(SafePath.IsAdminOnlyArea(Path.Combine(pfDir, "X", "unins.exe")) && !SafePath.IsAdminOnlyArea(@"D:\Games\X\unins.exe") && !SafePath.IsAdminOnlyArea(Path.Combine(local, "X", "unins.exe")),
                "only Windows and Program Files count as administrator-only locations");
        }

        // ------------------------------------------------------------------
        static void LargeFilesTest(string sandbox, bool withRecycle)
        {
            string root = Path.Combine(sandbox, "bigroot");
            Directory.CreateDirectory(root);
            File.WriteAllBytes(Path.Combine(root, "big.bin"), new byte[3 * 1024 * 1024]);
            File.WriteAllBytes(Path.Combine(root, "bigger.bin"), new byte[5 * 1024 * 1024]);
            File.WriteAllBytes(Path.Combine(root, "small.bin"), new byte[1000]);
            List<LargeFile> found = LargeFileFinder.Scan(root, 1024 * 1024, 10, CancellationToken.None, null);
            Check(found.Count == 2 && found[0].Name == "bigger.bin", "finds files over the size limit, largest first (" + found.Count + ")");
            Check(LargeFileFinder.Scan(root, 1024 * 1024, 1, CancellationToken.None, null).Count == 1, "the result count is capped");

            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Check(!SafePath.CanRecycleUserFile(Path.Combine(win, "explorer.exe")), "a Windows file can never be recycled from the large-file list");
            Check(!SafePath.CanRecycleUserFile(Path.Combine(root, "big.bin")), "a file under AppData can never be recycled from the large-file list");
            Check(!SafePath.CanRecycleUserFile(profile), "a folder is never accepted, only single files");
            Check(!SafePath.CanRecycleUserFile(Path.Combine(Path.GetDirectoryName(profile), "Public", "x.bin")), "another profile's files are refused");
            RecycleResult refused = LargeFileFinder.Recycle(found);
            Check(refused.Moved == 0 && refused.Refused.Count == 2 && File.Exists(Path.Combine(root, "big.bin")), "refused files are left in place and reported");

            if (withRecycle)
            {
                string mine = Path.Combine(profile, "tuneforge-selftest-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".bin");
                try
                {
                    File.WriteAllBytes(mine, new byte[2048]);
                    LargeFile lf = new LargeFile();
                    lf.Path = mine; lf.Size = 2048;
                    Check(SafePath.CanRecycleUserFile(mine), "a personal file in the profile is accepted");
                    RecycleResult r = LargeFileFinder.Recycle(new LargeFile[] { lf });
                    Check(r.Moved == 1 && !File.Exists(mine), "and is moved to the Recycle Bin");
                }
                finally { try { if (File.Exists(mine)) File.Delete(mine); } catch { } }
            }
            else Console.WriteLine("  skip  Recycle Bin move of a personal file (run with --with-recycle to include it)");
        }

        // ------------------------------------------------------------------
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        static extern bool CreateHardLinkW(string newName, string existingName, IntPtr security);

        static void WriteFile(string path, int size, int seed, int changeAt)
        {
            byte[] data = new byte[size];
            new Random(seed).NextBytes(data);
            if (changeAt >= 0) data[changeAt] ^= 0xFF;
            File.WriteAllBytes(path, data);
        }

        // The file tools only accept personal files, and the usual test sandbox is under AppData (which they
        // refuse, as checked below). So these tests use a throw-away folder directly in the user's profile,
        // created here and deleted again at the end. Nothing else in the profile is read or changed.
        static void FileToolsTest(string sandbox, bool withRecycle)
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string home = Path.Combine(profile, "tuneforge-selftest-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Directory.CreateDirectory(home);
            try
            {
                // ---- duplicates ----
                string dups = Path.Combine(home, "dups");
                Directory.CreateDirectory(Path.Combine(dups, "copy"));
                WriteFile(Path.Combine(dups, "a.bin"), 300000, 1, -1);
                WriteFile(Path.Combine(dups, "copy", "b.bin"), 300000, 1, -1);            // identical to a.bin
                WriteFile(Path.Combine(dups, "middle.bin"), 300000, 1, 150000);           // same size, same start and end, one byte differs in the middle
                WriteFile(Path.Combine(dups, "other.bin"), 300001, 1, -1);                // different size
                WriteFile(Path.Combine(dups, "tiny1.bin"), 500, 2, -1);
                WriteFile(Path.Combine(dups, "tiny2.bin"), 500, 2, -1);                   // identical but below the size limit
                WriteFile(Path.Combine(dups, "s1.bin"), 90000, 3, -1);
                WriteFile(Path.Combine(dups, "s2.bin"), 90000, 3, -1);                    // identical, smaller than the two fingerprinted ends together
                WriteFile(Path.Combine(dups, "s3.bin"), 90000, 3, 70000);                 // differs only in the second 64 KB
                bool linked = CreateHardLinkW(Path.Combine(dups, "a-second-name.bin"), Path.Combine(dups, "a.bin"), IntPtr.Zero);
                Directory.CreateDirectory(Path.Combine(dups, ".hidden-tool"));
                WriteFile(Path.Combine(dups, ".hidden-tool", "a-copy.bin"), 300000, 1, -1); // a copy inside a dot-folder is still a copy of a personal file
                File.SetLastWriteTimeUtc(Path.Combine(dups, "a.bin"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));

                List<DuplicateGroup> groups = DuplicateFinder.Scan(dups, 1000, CancellationToken.None, null);
                DuplicateGroup big = groups.Find(delegate(DuplicateGroup g) { return g.Size == 300000; });
                DuplicateGroup small = groups.Find(delegate(DuplicateGroup g) { return g.Size == 90000; });
                Check(groups.Count == 2 && big != null && small != null, "duplicates are found in groups (" + groups.Count + " groups)");
                Check(big != null && big.Files.Count == 3 && small != null && small.Files.Count == 2, "a file that differs by one byte in the middle is not called a duplicate");
                Check(!linked || (big != null && big.Files.FindAll(delegate(DuplicateFile f) { return f.Name.StartsWith("a"); }).Count == 2), "a second name for the same file (hard link) is not counted as a copy");
                Check(big != null && big.Wasted == 600000 && groups[0] == big, "the group that wastes most space comes first");
                Check(DuplicateFinder.Scan(dups, 1000000, CancellationToken.None, null).Count == 0, "files under the size limit are not compared");
                CancellationTokenSource stopped = new CancellationTokenSource();
                stopped.Cancel();
                Check(DuplicateFinder.Scan(dups, 1000, stopped.Token, null).Count == 0, "a cancelled scan returns nothing rather than half-checked groups");

                if (big != null)
                {
                    List<string> all = new List<string>();
                    foreach (DuplicateFile f in big.Files) all.Add(f.Path);
                    RecycleResult none = DuplicateFinder.Recycle(groups, all);
                    Check(none.Moved == 0 && none.Refused.Count == 3 && File.Exists(all[0]) && File.Exists(all[1]) && File.Exists(all[2]), "choosing every copy of a file removes none of them");

                    // The copy that would stay behind changes after the scan: nothing may be removed on its account.
                    DuplicateFile stays = big.Files[0];
                    List<string> others = new List<string>();
                    for (int i = 1; i < big.Files.Count; i++) others.Add(big.Files[i].Path);
                    byte[] original = File.ReadAllBytes(stays.Path);
                    File.WriteAllText(stays.Path, "changed since the scan");
                    RecycleResult stale = DuplicateFinder.Recycle(groups, others);
                    Check(stale.Moved == 0 && File.Exists(others[0]), "if the copy that stays was changed after the scan, the other copies are kept");
                    File.WriteAllBytes(stays.Path, original);
                    File.SetLastWriteTimeUtc(stays.Path, stays.ModifiedUtc);

                    if (withRecycle)
                    {
                        List<string> one = new List<string>();
                        one.Add(Path.Combine(dups, "copy", "b.bin"));
                        RecycleResult moved = DuplicateFinder.Recycle(groups, one);
                        Check(moved.Moved == 1 && !File.Exists(one[0]) && File.Exists(stays.Path), "one chosen copy goes to the Recycle Bin and the others stay");
                    }
                    else Console.WriteLine("  skip  Recycle Bin move of a duplicate (run with --with-recycle to include it)");
                }
                string inAppData = Path.Combine(sandbox, "dups-appdata");
                Directory.CreateDirectory(inAppData);
                WriteFile(Path.Combine(inAppData, "x1.bin"), 5000, 4, -1);
                WriteFile(Path.Combine(inAppData, "x2.bin"), 5000, 4, -1);
                List<DuplicateGroup> appGroups = DuplicateFinder.Scan(inAppData, 1000, CancellationToken.None, null);
                List<string> x1 = new List<string>();
                x1.Add(Path.Combine(inAppData, "x1.bin"));
                Check(appGroups.Count == 1 && DuplicateFinder.Recycle(appGroups, x1).Moved == 0 && File.Exists(x1[0]), "a duplicate under AppData is never removed");

                // ---- empty folders ----
                string tree = Path.Combine(home, "tree");
                Directory.CreateDirectory(Path.Combine(tree, "empty-chain", "deeper", "deepest"));
                Directory.CreateDirectory(Path.Combine(tree, "has-file", "empty-inside"));
                File.WriteAllText(Path.Combine(tree, "has-file", "note.txt"), "x");
                Directory.CreateDirectory(Path.Combine(tree, "project", ".git", "refs", "tags"));
                Directory.CreateDirectory(Path.Combine(tree, "project", "src"));
                File.WriteAllText(Path.Combine(tree, "project", "readme.md"), "x");
                Directory.CreateDirectory(Path.Combine(tree, "only-a-dot-folder", ".cache"));
                DirectoryInfo hidden = Directory.CreateDirectory(Path.Combine(tree, "hidden-empty"));
                hidden.Attributes |= FileAttributes.Hidden;
                List<string> empty = EmptyFolderFinder.Scan(tree, CancellationToken.None, null);
                Predicate<string> has = delegate(string name) { return empty.Exists(delegate(string p) { return p.EndsWith("\\" + name, StringComparison.OrdinalIgnoreCase); }); };
                Check(has("empty-chain") && !has("deeper") && !has("deepest"), "a chain of empty folders is listed once, at its top");
                Check(has("empty-inside") && !has("has-file"), "an empty folder inside a used folder is listed, the used folder is not");
                Check(has("src") && !empty.Exists(delegate(string p) { return p.IndexOf("\\.git", StringComparison.OrdinalIgnoreCase) >= 0; }), "nothing inside .git is ever listed");
                Check(!has("only-a-dot-folder") && !has(".cache") && !has("hidden-empty"), "dot-named and hidden folders count as in use");
                Check(empty.Count == 3, "nothing else is listed (" + empty.Count + " folders)");
                Check(!SafePath.CanRecycleUserFolder(profile) && !SafePath.CanRecycleUserFolder(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)) &&
                      !SafePath.CanRecycleUserFolder(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)), "the profile, Documents and Desktop can never be removed as empty folders");
                Check(!SafePath.CanRecycleUserFolder(Path.Combine(win, "Temp")) && !SafePath.CanRecycleUserFolder(sandbox) && !SafePath.CanRecycleUserFolder(Path.Combine(tree, "project", ".git")) && !SafePath.CanRecycleUserFolder(@"C:\"), "nor a Windows folder, an AppData folder, a dot-folder or a drive");
                Check(SafePath.CanRecycleUserFolder(Path.Combine(tree, "empty-chain")), "an ordinary empty folder of yours is accepted");
                List<string> notEmpty = new List<string>();
                notEmpty.Add(Path.Combine(tree, "has-file"));
                notEmpty.Add(Path.Combine(win, "Temp"));
                RecycleResult kept = EmptyFolderFinder.Recycle(notEmpty);
                Check(kept.Moved == 0 && kept.Refused.Count == 2 && File.Exists(Path.Combine(tree, "has-file", "note.txt")), "a folder that is not empty (any more) is never removed");
                if (withRecycle)
                {
                    List<string> chain = new List<string>();
                    chain.Add(Path.Combine(tree, "empty-chain"));
                    Check(EmptyFolderFinder.Recycle(chain).Moved == 1 && !Directory.Exists(chain[0]), "an empty folder goes to the Recycle Bin");
                }
                else Console.WriteLine("  skip  Recycle Bin move of an empty folder (run with --with-recycle to include it)");

                // ---- broken shortcuts ----
                Check(ShortcutFinder.IsMissing(Path.Combine(home, "gone.exe")) && !ShortcutFinder.IsMissing(Path.Combine(win, "explorer.exe")) && !ShortcutFinder.IsMissing(home), "a shortcut is broken only when its target is not there");
                Check(!ShortcutFinder.IsMissing("") && !ShortcutFinder.IsMissing(null) && !ShortcutFinder.IsMissing(@"\\server\share\app.exe") && !ShortcutFinder.IsMissing(@"C:\Program Files\WindowsApps\Some.App\app.exe"), "empty, network and Store-app targets are never called broken");
                string noDrive = null;
                foreach (char c in "ZYXWVUTSRQ") if (!Directory.Exists(c + ":\\")) { noDrive = c + ":\\app.exe"; break; }
                if (noDrive != null) Check(!ShortcutFinder.IsMissing(noDrive), "a target on a drive that is not connected is not called broken");
                string lnk = Path.Combine(home, "broken.lnk");
                try
                {
                    dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                    dynamic sc = shell.CreateShortcut(lnk);
                    sc.TargetPath = Path.Combine(home, "gone.exe");
                    sc.Save();
                }
                catch { }
                Check(File.Exists(lnk) && string.Equals(ShortcutFinder.TargetOf(lnk), Path.Combine(home, "gone.exe"), StringComparison.OrdinalIgnoreCase), "a shortcut's target can be read");
                List<string> elsewhere = new List<string>();
                elsewhere.Add(lnk);
                elsewhere.Add(Path.Combine(win, "explorer.exe"));
                ShortcutRemoveResult sr = ShortcutFinder.Remove(elsewhere);
                Check(sr.Removed == 0 && sr.Refused.Count == 2 && File.Exists(lnk), "only shortcuts on the Desktop or in the Start menu can be removed");
                Check(ShortcutFinder.Scan(CancellationToken.None) != null, "the Desktop and Start menu scan runs");
                if (withRecycle && !Elevation.IsElevated)
                {
                    string startMenu = Path.Combine(SafePath.RoamingAppData, "Microsoft", "Windows", "Start Menu", "Programs");
                    string mine = Path.Combine(startMenu, "TuneForge selftest " + Guid.NewGuid().ToString("N").Substring(0, 6) + ".lnk");
                    try
                    {
                        File.Copy(lnk, mine);
                        List<BrokenShortcut> found = ShortcutFinder.Scan(CancellationToken.None);
                        Check(found.Exists(delegate(BrokenShortcut b) { return string.Equals(b.Path, mine, StringComparison.OrdinalIgnoreCase) && !b.AllUsers; }), "a broken shortcut in the Start menu is found");
                        List<string> pick = new List<string>();
                        pick.Add(mine);
                        Check(ShortcutFinder.Remove(pick).Removed == 1 && !File.Exists(mine), "and goes to the Recycle Bin when removed");
                    }
                    finally { try { if (File.Exists(mine)) File.Delete(mine); } catch { } }
                }
                else Console.WriteLine("  skip  removing a broken Start menu shortcut (run with --with-recycle to include it)");

                // ---- shredder ----
                string secret = Path.Combine(home, "secret.txt");
                File.WriteAllText(secret, new string('S', 200000));
                long size; string why;
                Check(Shredder.WhyNot(Path.Combine(win, "explorer.exe")) != null && Shredder.WhyNot(Path.Combine(sandbox, "history.log")) != null && Shredder.WhyNot(home) != null && Shredder.WhyNot(Path.Combine(home, "missing.txt")) != null,
                      "a Windows file, an AppData file, a folder and a missing file cannot be shredded");
                long explorerSize = new FileInfo(Path.Combine(win, "explorer.exe")).Length;
                Check(!Shredder.Shred(Path.Combine(win, "explorer.exe"), out size, out why) && new FileInfo(Path.Combine(win, "explorer.exe")).Length == explorerSize, "asking to shred a Windows file changes nothing");
                string twoNames = Path.Combine(home, "two-names.txt");
                File.WriteAllText(twoNames, "linked");
                if (CreateHardLinkW(Path.Combine(home, "two-names-b.txt"), twoNames, IntPtr.Zero))
                    Check(!Shredder.Shred(twoNames, out size, out why) && File.ReadAllText(twoNames) == "linked", "a file that has a second name is refused, untouched (" + why + ")");
                using (FileStream open = new FileStream(secret, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Check(!Shredder.Shred(secret, out size, out why) && open.Length == 200000, "a file that is open in another program is refused, untouched");
                File.SetAttributes(secret, FileAttributes.ReadOnly);
                bool shredded = Shredder.Shred(secret, out size, out why);
                if (Elevation.IsElevated) Check(!shredded && File.Exists(secret) && new FileInfo(secret).Length == 200000, "as administrator, shredding is refused and the file is untouched");
                else Check(shredded && size == 200000 && !File.Exists(secret), "a personal file is overwritten and deleted, read-only or not" + (shredded ? "" : " (" + why + ")"));
                Check(Directory.GetFiles(home, "*.tmp").Length == 0, "no renamed remains are left behind");
                List<string> batch = new List<string>();
                string s1 = Path.Combine(home, "batch1.txt"), s2 = Path.Combine(home, "batch2.txt");
                File.WriteAllText(s1, "one"); File.WriteAllText(s2, "");
                batch.Add(s1); batch.Add(s2); batch.Add(Path.Combine(win, "explorer.exe"));
                ShredResult res = Shredder.ShredAll(batch, null);
                if (Elevation.IsElevated) Check(res.Shredded == 0 && res.Refused.Count == 3 && File.Exists(s1) && File.Exists(s2), "as administrator, shredding several files refuses each one");
                else Check(res.Shredded == 2 && res.Refused.Count == 1 && !File.Exists(s1) && !File.Exists(s2), "several files are shredded together and a refused one is reported");
                bool named = false;
                foreach (HistoryEntry e in History.Recent(10)) if (e.Text.IndexOf("batch1", StringComparison.OrdinalIgnoreCase) >= 0 || e.Text.IndexOf("secret", StringComparison.OrdinalIgnoreCase) >= 0) named = true;
                Check(!named, "the history records that files were shredded, not their names");

                // ---- tools ----
                string msg;
                Check(!Maintenance.ScheduleShutdown(0, out msg) && !Maintenance.ScheduleShutdown(100000, out msg), "a shutdown timer outside 1 minute to 24 hours is refused");
                Check(!Maintenance.CheckDrive("C:\\Windows", null, CancellationToken.None).Started && !Maintenance.CheckDrive("", null, CancellationToken.None).Started, "the drive check only accepts a drive letter");
            }
            finally
            {
                try
                {
                    foreach (string f in Directory.GetFiles(home, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                    Directory.Delete(home, true);
                }
                catch { }
            }
        }

        // ------------------------------------------------------------------
        static void StartupToggle(string sandbox)
        {
            const string run = @"Software\Microsoft\Windows\CurrentVersion\Run";
            const string approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
            string name = "TuneForgeSelfTest-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            try
            {
                // A throw-away entry that points at a file which does not exist, so it can never actually start anything.
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(run)) k.SetValue(name, "\"" + Path.Combine(sandbox, "nothing.exe") + "\" --never");
                StartupItem item = StartupManager.List(false).Find(delegate(StartupItem i) { return i.Command.IndexOf("nothing.exe", StringComparison.OrdinalIgnoreCase) >= 0; });
                Check(item != null && item.Enabled, "a new Run entry is listed as enabled");
                if (item == null) return;

                StartupManager.SetEnabled(item, false);
                byte[] data;
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(approved)) data = k == null ? null : k.GetValue(name) as byte[];
                Check(data != null && data.Length == 12 && data[0] == 3, "disabling writes the same 12-byte 'disabled' marker Task Manager uses");
                bool stillThere;
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(run)) stillThere = k != null && k.GetValue(name) != null;
                Check(stillThere, "the entry itself is kept, not deleted");
                StartupItem again = StartupManager.List(false).Find(delegate(StartupItem i) { return i.Command.IndexOf("nothing.exe", StringComparison.OrdinalIgnoreCase) >= 0; });
                Check(again != null && !again.Enabled, "it is then listed as disabled");

                StartupManager.SetEnabled(item, true);
                again = StartupManager.List(false).Find(delegate(StartupItem i) { return i.Command.IndexOf("nothing.exe", StringComparison.OrdinalIgnoreCase) >= 0; });
                Check(again != null && again.Enabled, "and can be enabled again");
            }
            finally
            {
                try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(run, true)) if (k != null) k.DeleteValue(name, false); } catch { }
                try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(approved, true)) if (k != null) k.DeleteValue(name, false); } catch { }
            }
        }

        // ------------------------------------------------------------------
        static void HistoryLog(string sandbox)
        {
            string marker = "selftest-" + Guid.NewGuid().ToString("N");
            History.Add("SelfTest", marker);
            bool found = false;
            foreach (HistoryEntry e in History.Recent(5)) if (e.Text == marker) found = true;
            Check(found, "an action written to history can be read back");
        }

        // ------------------------------------------------------------------
        // "Restart as administrator" goes through Elevation.ShellStart. The administrator prompt itself cannot be
        // answered by a test, but the step that used to fail comes before it: Windows refusing to start this
        // program at all. The plain "open" verb goes through the same check without raising a prompt.
        static void SelfLaunch(string sandbox)
        {
            string self = System.Reflection.Assembly.GetExecutingAssembly().Location;
            Check(Elevation.IsOwnProgram(self), "the running program is recognised as our own");
            Check(!Elevation.IsOwnProgram(Path.Combine(Environment.SystemDirectory, "cmd.exe")), "another program is not treated as our own");
            Check(!Elevation.IsOwnProgram(Path.Combine(Path.GetDirectoryName(self), "TuneForge.exe")), "nor is a different program in the same folder");
            bool started = Elevation.ShellStart("open", self, "realpath C:\\", false);
            Check(started, "Windows starts a second copy of this program when asked through the shell" + (started ? "" : " (error " + Elevation.LastError + ")"));
        }

        // ------------------------------------------------------------------
        // The boost is tested on a stand-in: a copy of this program under another name, started by the test.
        // The real power mode, real services and real apps are only read, never changed.
        static void BoostTest(string sandbox)
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            Check(BoostApps.WhyProtected(Path.Combine(win, "explorer.exe"), "explorer") != null, "Explorer can never be closed");
            Check(BoostApps.WhyProtected(Path.Combine(win, "System32", "notepad.exe"), "notepad") != null, "nothing in the Windows folder can be closed");
            Check(BoostApps.WhyProtected(@"C:\Program Files\TuneForge\TuneForge.exe", "TuneForge") != null, "TuneForge never closes itself");
            Check(BoostApps.WhyProtected(@"C:\ProgramData\Microsoft\Windows Defender\Platform\1.0\MsMpEng.exe", "MsMpEng") != null, "security software can never be closed");
            Check(BoostApps.WhyProtected("", "ghost") != null && BoostApps.WhyProtected(null, null) != null, "a process whose file cannot be read is never offered");
            Check(BoostApps.WhyProtected(@"C:\Program Files\Some Vendor\chat.exe", "chat") == null, "an ordinary app may be chosen");
            Check(BoostApps.Close(Path.Combine(win, "explorer.exe"), 0).Outcome == CloseOutcome.Failed, "asking to close a protected program is refused");

            Check(BoostServices.IsAllowed("WSearch") && !BoostServices.IsAllowed("wuauserv") && !BoostServices.IsAllowed("WinDefend") && !BoostServices.IsAllowed(""), "only the fixed list of services can be paused");
            string err;
            Check(!BoostServices.Stop("WinDefend", out err) && !BoostServices.Start("TermService", out err), "a service outside the list is refused");
            Check(BoostServices.List().Count >= 5, "the service list reads");

            Check(PowerMode.IsKnown(PowerMode.BestPerformance) && PowerMode.IsKnown(Guid.Empty) && !PowerMode.IsKnown(new Guid("11111111-2222-3333-4444-555555555555")), "only the three Windows power modes are accepted");
            Check(!PowerMode.Set(new Guid("11111111-2222-3333-4444-555555555555")), "an unknown power mode is refused");
            Guid mode;
            bool hasMode = PowerMode.TryGet(out mode);
            Check(true, "power mode reads (" + (hasMode ? PowerMode.Name(mode) : "not available on this Windows") + ")");
            Guid effective;
            if (hasMode) Check(PowerMode.TryGetEffective(out effective) && PowerMode.WaitUntilInEffect(effective, 0, out effective), "the mode Windows is really running in reads (" + PowerMode.Name(effective) + ")");
            if (hasMode && PowerMode.TryGetEffective(out effective) && effective != PowerMode.BestPerformance)
            {
                Guid seen;
                Check(!PowerMode.WaitUntilInEffect(PowerMode.BestPerformance, 300, out seen) && seen == effective, "a mode that is not in effect is reported as not in effect");
            }

            // Graphics-card choice: pure parsing, then a round trip in a throw-away registry key.
            Check(GameSettings.ParseGpuValue("GpuPreference=2;") == 2 && GameSettings.ParseGpuValue("VRROptimizeEnable=0;GpuPreference=1;") == 1 && GameSettings.ParseGpuValue("") == 0 && GameSettings.ParseGpuValue("GpuPreference=9;") == 0, "graphics-card choice is read from a stored value");
            Check(GameSettings.ComposeGpuValue("GpuPreference=1;VRROptimizeEnable=0;", 2) == "GpuPreference=2;VRROptimizeEnable=0;", "changing the choice keeps the other settings in the value");
            Check(GameSettings.ComposeGpuValue("GpuPreference=2;", 0) == null && GameSettings.ComposeGpuValue("GpuPreference=2;SwapEffectUpgradeEnable=1;", 0) == "SwapEffectUpgradeEnable=1;", "removing the choice removes only the choice");
            string testKey = @"Software\TuneForge-SelfTest-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            GameSettings.GpuKeyOverride = testKey;
            try
            {
                string exe = Path.Combine(sandbox, "game.exe");
                File.WriteAllText(exe, "x");
                Check(!GameSettings.SetGpuPreference(Path.Combine(sandbox, "missing.exe"), 2, out err), "a program file that does not exist is refused");
                Check(!GameSettings.SetGpuPreference(Path.Combine(sandbox, "history.log"), 2, out err), "a file that is not a program is refused");
                Check(GameSettings.SetGpuPreference(exe, 2, out err), "a game can be set to the high-performance graphics card");
                List<GpuPreference> prefs = GameSettings.GpuPreferences();
                Check(prefs.Count == 1 && prefs[0].Preference == 2 && prefs[0].IsFile, "and the choice reads back");
                Check(GameSettings.SetGpuPreference(exe, 0, out err) && GameSettings.GpuPreferences().Count == 0, "and can be removed again");
            }
            finally
            {
                GameSettings.GpuKeyOverride = null;
                try { Registry.CurrentUser.DeleteSubKeyTree(testKey, false); } catch { }
            }

            // A stand-in app: this program copied under another name and left waiting.
            string self = System.Reflection.Assembly.GetExecutingAssembly().Location;
            string dir = Path.Combine(sandbox, "standin");
            Directory.CreateDirectory(dir);
            string standIn = Path.Combine(dir, "tf-standin-app.exe");
            File.Copy(self, standIn);
            File.Copy(Path.Combine(Path.GetDirectoryName(self), "TuneForge.Core.dll"), Path.Combine(dir, "TuneForge.Core.dll"));
            ProcessStartInfo psi = new ProcessStartInfo(standIn, "wait 120");
            psi.UseShellExecute = false; psi.CreateNoWindow = true;
            Process child = Process.Start(psi);
            try
            {
                Thread.Sleep(700);
                // Windows may report the path with different casing or through the real temp location; use what it reports.
                string seen = BoostApps.PathOf(child.Id) ?? standIn;
                int ownId; using (Process me = Process.GetCurrentProcess()) ownId = me.Id;
                List<RunningApp> apps = BoostApps.List();
                bool listed = false, protectedListed = false;
                foreach (RunningApp a in apps)
                {
                    if (string.Equals(a.Path, seen, StringComparison.OrdinalIgnoreCase)) listed = true;
                    if (BoostApps.WhyProtected(a.Path, a.ProcessName) != null || string.Equals(a.Path, BoostApps.PathOf(ownId), StringComparison.OrdinalIgnoreCase)) protectedListed = true;
                }
                Check(listed, "a running app shows up in the list of apps that can be closed");
                Check(!protectedListed, "the list never contains Windows, security software or this program (" + apps.Count + " apps listed)");

                Check(Boost.Current() == null, "no boost is on to begin with");
                BoostOptions o = new BoostOptions();
                o.SetPowerMode = false;                       // the real power mode is not touched by the tests
                o.CloseApps.Add(seen);
                o.CloseApps.Add(Path.Combine(win, "explorer.exe")); // must be refused, not closed
                BoostReport started = Boost.Start(o, null);
                Check(started.Ok && started.State.ClosedApps.Count == 1, "a boost starts and closes the chosen app");
                Check(child.WaitForExit(4000), "the chosen app really stopped");
                Check(ProcessRunner.IsProcessRunning("explorer"), "the protected program in the same request was left running");
                BoostState now = Boost.Current();
                Check(now != null && now.ClosedApps.Count == 1 && !now.PowerChanged && now.ServicesStopped.Count == 0, "the boost is recorded on disk with exactly what it changed");
                Check(!Boost.Start(o, null).Ok, "a second boost cannot be started while one is on");
                BoostReport ended = Boost.End(null);
                Check(ended.Ok && Boost.Current() == null, "ending the boost clears the record");
                Check(!Boost.End(null).Ok, "ending when no boost is on does nothing");

                o = new BoostOptions();
                o.SetPowerMode = false;
                Check(!Boost.Start(o, null).Ok && Boost.Current() == null, "a boost with nothing to change is not left switched on");
                o.PauseServices.Add("WSearch");
                if (!Elevation.IsElevated) Check(Boost.Start(o, null).NeedsAdmin && Boost.Current() == null, "pausing services without administrator rights is refused, with nothing changed");

                // A record edited by another program must not be able to make the app do anything else.
                File.WriteAllText(Boost.StateFileOverride, "{\"startedUtc\":\"" + DateTime.UtcNow.Ticks + "\",\"powerChanged\":true,\"previousPowerMode\":\"11111111-2222-3333-4444-555555555555\",\"servicesStopped\":[\"WinDefend\",\"wuauserv\"],\"closedApps\":[{\"path\":\"relative.exe\"},{\"path\":\"C:\\\\x\\\\script.cmd\"}]}");
                BoostState tampered = Boost.Current();
                Check(tampered != null && !tampered.PowerChanged && tampered.ServicesStopped.Count == 0 && tampered.ClosedApps.Count == 0, "an edited record cannot name another power mode, another service or a non-program file");
                Check(Boost.End(null).Ok && Boost.Current() == null, "and it can still be ended");
                File.WriteAllText(Boost.StateFileOverride, "not json");
                Check(Boost.Current() == null, "an unreadable record counts as no boost");
                File.Delete(Boost.StateFileOverride);
            }
            finally
            {
                try { if (!child.HasExited) child.Kill(); } catch { }
                child.Dispose();
            }

            // Preferences survive a reload and cannot smuggle in odd values.
            List<string> picks = new List<string>();
            picks.Add(@"C:\Program Files\Some Vendor\chat.exe");
            Settings.BoostApps = picks;
            Settings.BoostPower = false;
            Settings.Reload();
            Check(Settings.BoostApps.Count == 1 && !Settings.BoostPower && Settings.BoostServices == null && !Settings.BoostReopen, "boost choices are remembered");
            Settings.BoostApps = new List<string>();
            Settings.BoostPower = true;
        }

        // ------------------------------------------------------------------
        static void LiveProbes(string sandbox)
        {
            Stopwatch sw = Stopwatch.StartNew();
            SystemSummary s = SystemInfo.Get();
            Check(!string.IsNullOrEmpty(s.OsName) && s.RamBytes > 0, "system summary reads (" + s.OsName + ", " + Fmt.Bytes(s.RamBytes) + " RAM)");
            Check(SystemInfo.Drives().Count > 0, "fixed drives enumerate");
            long rb, ri;
            Check(Native.QueryRecycleBin(out rb, out ri), "Recycle Bin size query works (" + Fmt.Bytes(rb) + ", " + ri + " items)");
            List<HealthResult> health = HealthChecks.RunAll(null);
            int unknown = 0;
            foreach (HealthResult h in health) if (h.Status == HealthStatus.Unknown) { unknown++; Console.WriteLine("        unknown: " + h.Title + " - " + h.Detail); }
            Check(health.Count >= 10, "health checks run (" + health.Count + " results, " + unknown + " unknown)");
            Check(StartupManager.List(false).Count > 0, "startup items enumerate");
            Check(InstalledApps.ListDesktop().Count > 5, "installed desktop apps enumerate");
            Check(DriverInventory.List().Count > 20, "driver inventory enumerates");
            Check(Maintenance.PowerPlans().Count > 0, "power plans enumerate");
            Console.WriteLine("        live probes took " + sw.ElapsedMilliseconds + " ms");
        }
    }
}
