using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using TuneForge.Core;

namespace TuneForge.Cli
{
    /// <summary>
    /// The administrator walkthrough: exercises every feature that needs elevation, once, and
    /// writes a report. Run it from an elevated prompt (tools\admin-walkthrough.ps1 does this).
    ///
    /// What it changes on the PC: it asks Windows for one restore point. Everything else is
    /// read-only, or happens to throw-away files, folders and registry values that this test
    /// creates and removes itself. It does not clean real data and does not install drivers.
    /// </summary>
    static class AdminTest
    {
        static StringBuilder _report = new StringBuilder();
        static int _pass, _fail;

        static void Line(string s) { Console.WriteLine(s); _report.AppendLine(s); }
        static void Pass(string what, string detail) { _pass++; Line("PASS  " + what + (string.IsNullOrEmpty(detail) ? "" : "  -  " + detail)); }
        static void Fail(string what, string detail) { _fail++; Line("FAIL  " + what + (string.IsNullOrEmpty(detail) ? "" : "  -  " + detail)); }
        static void Info(string what) { Line("INFO  " + what); }
        static void Check(bool ok, string what, string detail) { if (ok) Pass(what, detail); else Fail(what, detail); }

        static string _only;

        /// <param name="only">When given, only steps whose name contains this text are run (for a quick re-check).</param>
        public static int Run(string reportPath, string setupExe, string only = null)
        {
            _only = string.IsNullOrEmpty(only) ? null : only;
            Line("TuneForge administrator walkthrough  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + (_only != null ? "  (only: " + _only + ")" : ""));
            Line("Elevated: " + Elevation.IsElevated + "   User: " + Environment.UserName + "   Version: " + AppInfo.Version);
            Line("");
            if (!Elevation.IsElevated)
            {
                Fail("Running as administrator", "this walkthrough must be started elevated");
                Save(reportPath);
                return 2;
            }
            // Keep the test's own actions out of the real history and settings.
            string scratch = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp", "tf-admintest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(scratch);
            AppPaths.HistoryFileOverride = Path.Combine(scratch, "history.log");
            Settings.FileOverride = Path.Combine(scratch, "settings.json");
            try
            {
                Step("Drive health details (SMART counters)", DriveCounters);
                Step("System-wide cleaning categories (scan only)", ScanSystemCategories);
                Step("Elevated delete engine on a system folder (throw-away files)", delegate { ElevatedCleanSandbox(scratch); });
                Step("All-users startup toggle (throw-away entry)", MachineStartupToggle);
                Step("Refusals while elevated", ElevatedRefusals);
                Step("Restore point", RestorePoint);
                Step("DISM component store check", DismCheck);
                Step("Component store health check (as shown in the app)", ComponentStoreCheck);
                Step("Boost as administrator: power mode and one paused service, started and ended", delegate { BoostElevated(scratch); });
                Step("File tools as administrator (throw-away shortcut and files)", delegate { FileToolsElevated(scratch); });
                Step("Drive check (chkdsk C: /scan, read-only)", DriveCheck);
                Step("Driver export (one driver, to a throw-away folder)", delegate { DriverExport(scratch); });
                Step("Windows Update driver search", DriverSearch);
                Step("All-users install and uninstall (test folder)", delegate { InstallRoundTrip(setupExe); });
            }
            finally
            {
                try { Directory.Delete(scratch, true); } catch { }
            }
            Line("");
            Line("Not exercised here, on purpose: cleaning real system files, installing drivers, a full driver backup, SFC, DISM repair.");
            Line(_fail == 0 ? "RESULT: all " + _pass + " checks passed" : "RESULT: " + _fail + " failed, " + _pass + " passed");
            Save(reportPath);
            return _fail == 0 ? 0 : 1;
        }

        static void Save(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try { File.WriteAllText(path, _report.ToString(), Encoding.UTF8); } catch (Exception ex) { Console.WriteLine("Could not write report: " + ex.Message); }
        }

        static void Step(string name, Action body)
        {
            if (_only != null)
            {
                bool wanted = false;
                foreach (string part in _only.Split(',')) if (part.Trim().Length > 0 && name.IndexOf(part.Trim(), StringComparison.OrdinalIgnoreCase) >= 0) wanted = true;
                if (!wanted) return;
            }
            Line("");
            Line("== " + name);
            Stopwatch sw = Stopwatch.StartNew();
            try { body(); }
            catch (Exception ex) { Fail(name, ex.GetType().Name + ": " + ex.Message); }
            Line("   (" + sw.ElapsedMilliseconds + " ms)");
        }

        /// <summary>
        /// What the file tools do differently as administrator: a broken shortcut that every account
        /// sees can be removed (a throw-away one made here), and everything that works on the user's
        /// own files by path is refused.
        /// </summary>
        static void FileToolsElevated(string scratch)
        {
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
            string lnk = Path.Combine(programs, "TuneForge walkthrough " + Guid.NewGuid().ToString("N").Substring(0, 6) + ".lnk");
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                dynamic sc = shell.CreateShortcut(lnk);
                sc.TargetPath = Path.Combine(scratch, "program-that-is-gone.exe");
                sc.Save();
                List<BrokenShortcut> found = ShortcutFinder.Scan(CancellationToken.None);
                BrokenShortcut mine = found.Find(delegate(BrokenShortcut b) { return string.Equals(b.Path, lnk, StringComparison.OrdinalIgnoreCase); });
                Check(mine != null && mine.AllUsers, "A broken all-users Start menu shortcut is found", found.Count + " broken shortcuts in total");
                List<string> pick = new List<string>();
                pick.Add(lnk);
                pick.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
                ShortcutRemoveResult r = ShortcutFinder.Remove(pick);
                Check(r.Removed == 1 && !File.Exists(lnk) && r.Refused.Count == 1, "It is removed, and a file that is not a shortcut in those folders is refused", "");
            }
            finally { try { if (File.Exists(lnk)) File.Delete(lnk); } catch { } }

            // The user's own files are handled in standard mode only.
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string home = Path.Combine(profile, "tuneforge-walkthrough-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            try
            {
                Directory.CreateDirectory(Path.Combine(home, "empty"));
                File.WriteAllText(Path.Combine(home, "a.txt"), new string('x', 5000));
                File.WriteAllText(Path.Combine(home, "b.txt"), new string('x', 5000));
                List<DuplicateGroup> groups = DuplicateFinder.Scan(home, 1000, CancellationToken.None, null);
                List<string> one = new List<string>();
                one.Add(Path.Combine(home, "b.txt"));
                Check(groups.Count == 1 && DuplicateFinder.Recycle(groups, one).Moved == 0 && File.Exists(one[0]), "A duplicate in the user's folder is not removed while elevated", "");
                List<string> folder = new List<string>();
                folder.Add(Path.Combine(home, "empty"));
                Check(EmptyFolderFinder.Recycle(folder).Moved == 0 && Directory.Exists(folder[0]), "An empty folder in the user's folder is not removed while elevated", "");
                long size; string why;
                Check(!Shredder.Shred(Path.Combine(home, "a.txt"), out size, out why) && File.Exists(Path.Combine(home, "a.txt")), "The shredder refuses while elevated", why);
            }
            finally { try { Directory.Delete(home, true); } catch { } }
        }

        static void DriveCheck()
        {
            int lines = 0;
            string last = "";
            ProcessResult r = Maintenance.CheckDrive("C:", delegate(string line) { if (!string.IsNullOrWhiteSpace(line)) { lines++; last = line.Trim(); } }, CancellationToken.None);
            Check(r.Started && !r.TimedOut && lines > 3, "chkdsk /scan runs and reports", "exit code " + r.ExitCode + ", " + lines + " lines; last: " + last);
            Check(r.ExitCode == 0 || r.ExitCode == 1 || r.ExitCode == 2 || r.ExitCode == 3, "It ends with one of chkdsk's documented results", r.ExitCode == 0 ? "no errors found" : "code " + r.ExitCode + ": read the output in the app's Tools page");
        }

        static bool ServiceRunning(string name)
        {
            foreach (BoostService s in BoostServices.List()) if (s.Name == name) return s.Running;
            return false;
        }

        /// <summary>
        /// A real boost, kept short: the power mode is switched and one Windows service from the fixed
        /// list is paused, then the boost is ended and both are checked to be back as they were.
        /// </summary>
        static void BoostElevated(string scratch)
        {
            Boost.StateFileOverride = Path.Combine(scratch, "boost.json");
            string service = null;
            Guid before;
            bool hasMode = PowerMode.TryGet(out before);
            try
            {
                foreach (BoostService s in BoostServices.List())
                    if (s.Exists && s.Running && (s.Name == "SysMain" || s.Name == "WSearch")) { service = s.Name; break; }
                if (service == null) Info("Neither SysMain nor Windows Search is running, so no service is paused in this run.");

                string error;
                Check(!BoostServices.Stop("WinDefend", out error), "A service outside the fixed list is refused even as administrator", error);

                BoostOptions o = new BoostOptions();
                if (service != null) o.PauseServices.Add(service);
                BoostReport start = Boost.Start(o, null);
                Check(start.Ok, "Boost starts", string.Join(" ", start.Lines.ToArray()) + (start.Error == null ? "" : " " + start.Error));
                Guid during;
                PowerMode.TryGet(out during);
                if (hasMode) Check(during == PowerMode.BestPerformance, "Power mode setting is Best performance during the boost", "was " + PowerMode.Name(before));
                Guid effective;
                if (hasMode && PowerMode.TryGetEffective(out effective))
                    Info(effective == PowerMode.BestPerformance ? "Windows reports Best performance is in effect." : "Windows reports it is still running in " + PowerMode.Name(effective) + " mode: something else on this PC decides the real mode.");
                if (service != null) Check(!ServiceRunning(service), "Service " + service + " is paused during the boost", "");
                BoostState state = Boost.Current();
                Check(state != null && state.StartedElevated && (service == null || state.ServicesStopped.Contains(service)), "The boost is recorded with what it changed", "");

                BoostReport end = Boost.End(null);
                Check(end.Ok && Boost.Current() == null, "Boost ends and the record is cleared", string.Join(" ", end.Lines.ToArray()));
                Guid after;
                PowerMode.TryGet(out after);
                if (hasMode) Check(after == before, "Power mode is back to what it was", PowerMode.Name(after));
                if (service != null) Check(ServiceRunning(service), "Service " + service + " is running again", "");
            }
            finally
            {
                // Whatever happened above, leave the PC as it was found.
                Boost.StateFileOverride = null;
                string ignore;
                if (service != null && !ServiceRunning(service)) BoostServices.Start(service, out ignore);
                Guid now;
                if (hasMode && PowerMode.TryGet(out now) && now != before) PowerMode.Set(before);
            }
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
        static void DriveCounters()
        {
            HealthResult disk = HealthChecks.RunAll(null).Find(delegate(HealthResult h) { return h.Id == "disk-health"; });
            if (disk == null) { Fail("Drive health check ran", "no result"); return; }
            foreach (string l in (disk.Detail ?? "").Split('\n')) Info(l);
            Check(disk.Detail != null && (disk.Detail.Contains("°C") || disk.Detail.Contains("wear") || disk.Detail.Contains("power-on")),
                "Temperature, wear or power-on hours are readable when elevated", disk.Summary);
        }

        static void ScanSystemCategories()
        {
            string[] ids = { "win-temp", "wu-cache", "do-cache", "old-logs" };
            foreach (CleanCategory c in CleanerEngine.BuildCatalog())
            {
                if (Array.IndexOf(ids, c.Id) < 0) continue;
                CategoryScan s = CleanerEngine.Scan(c, CancellationToken.None);
                Check(s.Availability != CleanAvailability.NeedsAdmin, c.Name + " is available", Fmt.Bytes(s.Bytes) + " in " + s.Files + " files, state " + s.Availability + ", " + c.Locations.Count + " location(s)");
            }
        }

        static void ElevatedCleanSandbox(string scratch)
        {
            string root = Path.Combine(scratch, "cleanroot");
            string precious = Path.Combine(scratch, "precious");
            Touch(Path.Combine(root, "old1.tmp"), 72);
            Touch(Path.Combine(root, "sub", "old2.tmp"), 72);
            Touch(Path.Combine(root, "fresh.tmp"), 0);
            Touch(Path.Combine(root, "readonly.tmp"), 72);
            File.SetAttributes(Path.Combine(root, "readonly.tmp"), FileAttributes.ReadOnly);
            Touch(Path.Combine(precious, "important.txt"), 72);
            string junction = Path.Combine(root, "link");
            ProcessRunner.Run(ProcessRunner.System32("cmd.exe"), "/d /c mklink /J \"" + junction + "\" \"" + precious + "\"", 10000);

            Check(SafePath.IsValidCleanRoot(root), "A folder under Windows\\Temp is an allowed cleaning root", root);
            CleanCategory cat = new CleanCategory();
            cat.Id = "admintest"; cat.Name = "Admin walkthrough sandbox"; cat.Group = "Test";
            cat.Locations.Add(new CleanLocation(root, "*", true, 24));
            CategoryScan scan = CleanerEngine.Scan(cat, CancellationToken.None);
            Check(scan.Files == 3, "Scan finds the 3 old files and ignores the junction", "found " + scan.Files);
            CleanOutcome o = CleanerEngine.Clean(scan, CancellationToken.None, null);
            Check(o.Deleted == 3 && o.BytesFreed == 3000, "Handle-based delete works elevated (including a read-only file)", "deleted " + o.Deleted + ", skipped " + o.Skipped);
            Check(File.Exists(Path.Combine(root, "fresh.tmp")), "A file newer than 24 hours is kept", "");
            Check(!Directory.Exists(Path.Combine(root, "sub")), "The emptied sub-folder is removed", "");
            Check(File.Exists(Path.Combine(precious, "important.txt")), "Data behind the junction is untouched", "");

            // The elevated attack: a path that looks inside the root but really points elsewhere.
            CategoryScan forged = new CategoryScan();
            forged.Category = cat;
            ScanFile via = new ScanFile();
            via.Path = Path.Combine(junction, "important.txt"); via.Size = 1000; via.Root = root;
            forged.Items.Add(via); forged.Files = 1;
            CleanOutcome fo = CleanerEngine.Clean(forged, CancellationToken.None, null);
            Check(fo.Deleted == 0 && File.Exists(Path.Combine(precious, "important.txt")), "A delete redirected through a junction is refused while elevated", "");

            // A system folder must be refused even for an administrator.
            CleanCategory bad = new CleanCategory();
            bad.Id = "bad"; bad.Name = "Forbidden root"; bad.Group = "Test";
            string inf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF");
            bad.Locations.Add(new CleanLocation(inf, "*.pnf", false, 0));
            Check(CleanerEngine.Scan(bad, CancellationToken.None).Files == 0, "Windows\\INF is refused as a cleaning root even when elevated", "");
            try { Directory.Delete(junction, false); } catch { }
        }

        static void MachineStartupToggle()
        {
            const string run = @"Software\Microsoft\Windows\CurrentVersion\Run";
            const string approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
            string name = "TuneForgeAdminTest-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            {
                try
                {
                    using (RegistryKey k = hklm.CreateSubKey(run)) k.SetValue(name, "\"C:\\tf-admintest-nothing.exe\" --never");
                    Predicate<StartupItem> mine = delegate(StartupItem i) { return i.Command.IndexOf("tf-admintest-nothing.exe", StringComparison.OrdinalIgnoreCase) >= 0; };
                    StartupItem item = StartupManager.List(false).Find(mine);
                    Check(item != null && item.Enabled && item.RequiresAdmin, "An all-users Run entry is listed", item == null ? "not found" : item.Location);
                    if (item == null) return;
                    StartupManager.SetEnabled(item, false);
                    StartupItem again = StartupManager.List(false).Find(mine);
                    Check(again != null && !again.Enabled, "It can be disabled", "");
                    StartupManager.SetEnabled(item, true);
                    again = StartupManager.List(false).Find(mine);
                    Check(again != null && again.Enabled, "And enabled again", "");
                }
                finally
                {
                    try { using (RegistryKey k = hklm.OpenSubKey(run, true)) if (k != null) k.DeleteValue(name, false); } catch { }
                    try { using (RegistryKey k = hklm.OpenSubKey(approved, true)) if (k != null) k.DeleteValue(name, false); } catch { }
                }
            }
            int tasks = 0;
            foreach (StartupItem i in StartupManager.List(true)) if (i.Kind == StartupKind.ScheduledTask) tasks++;
            Info(tasks + " logon scheduled tasks are visible when elevated");
        }

        static void ElevatedRefusals()
        {
            InstalledApp perUser = new InstalledApp();
            perUser.Name = "Per-user test app"; perUser.MachineWide = false; perUser.UninstallString = "\"C:\\tf-admintest-nothing.exe\" /uninstall";
            string err;
            bool started = Uninstaller.Start(perUser, false, CancellationToken.None, out err);
            Check(!started && err != null && err.Contains("administrator"), "A per-user uninstaller is not launched with administrator rights", err);
            string werr;
            List<SoftwareUpdate> ups = Winget.ListUpgrades(CancellationToken.None, out werr);
            Check(ups.Count == 0 && werr == Winget.ElevatedMessage, "winget is not run with administrator rights", "");
        }

        static void RestorePoint()
        {
            string msg;
            bool ok = Maintenance.CreateRestorePoint("TuneForge administrator walkthrough", out msg);
            Check(ok, "Windows accepted the restore point request", msg);
        }

        static void DismCheck()
        {
            List<string> lines = new List<string>();
            ProcessResult r = Maintenance.DismCheckHealth(delegate(string l) { if (!string.IsNullOrWhiteSpace(l)) lines.Add(l.Trim()); }, CancellationToken.None);
            for (int i = Math.Max(0, lines.Count - 3); i < lines.Count; i++) Info(lines[i]);
            Check(r.Started && !r.TimedOut && r.ExitCode == 0, "DISM /CheckHealth ran", "exit code " + r.ExitCode);
        }

        static void ComponentStoreCheck()
        {
            HealthResult cs = HealthChecks.RunAll(null).Find(delegate(HealthResult h) { return h.Id == "component-store"; });
            Check(cs != null && cs.Status != HealthStatus.Unknown, "The app reports the component store state when elevated", cs == null ? "no result" : cs.Status + ": " + cs.Summary);
        }

        static void DriverExport(string scratch)
        {
            DriverInfo pick = DriverInventory.List().Find(delegate(DriverInfo d) { return d.InfName.StartsWith("oem", StringComparison.OrdinalIgnoreCase); });
            if (pick == null) { Info("No vendor driver found to export"); return; }
            string dir = Path.Combine(scratch, "driver-export");
            ProcessResult r = DriverInventory.BackupDrivers(dir, null, CancellationToken.None, pick.InfName);
            int files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length : 0;
            Check(r.Success && files > 0, "pnputil exported " + pick.InfName + " (" + pick.DeviceName + ")", files + " files, exit code " + r.ExitCode);
        }

        static void DriverSearch()
        {
            List<WuUpdate> ups = WindowsUpdateClient.Search(true);
            Pass("Windows Update answered the driver search", ups.Count + " driver update(s) offered");
            foreach (WuUpdate u in ups) Info(u.Title);
        }

        static void InstallRoundTrip(string setupExe)
        {
            if (string.IsNullOrEmpty(setupExe) || !File.Exists(setupExe)) { Info("Setup program not supplied; skipped"); return; }
            const string key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\TuneForge";
            using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            {
                using (RegistryKey existing = hklm.OpenSubKey(key))
                    if (existing != null) { Info("TuneForge is already installed for all users; skipped so the real install is not disturbed"); return; }

                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TuneForge-WalkthroughTest");
                string lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "TuneForge.lnk");
                // The test install would overwrite an all-users shortcut that is already there: leave a real one alone.
                if (File.Exists(lnk)) { Info("An all-users TuneForge shortcut already exists; skipped so it is not disturbed"); return; }
                if (Directory.Exists(dir)) { Info("The test folder already exists (" + dir + "); skipped"); return; }
                ProcessResult ins = ProcessRunner.Run(setupExe, "/silent /nolaunch \"/dir=" + dir + "\"", 120000);
                bool registered;
                using (RegistryKey k = hklm.OpenSubKey(key)) registered = k != null && string.Equals(Convert.ToString(k.GetValue("InstallLocation")), dir, StringComparison.OrdinalIgnoreCase);
                Check(ins.ExitCode == 0 && File.Exists(Path.Combine(dir, "TuneForge.exe")) && File.Exists(Path.Combine(dir, "Uninstall.exe")), "Installed into Program Files", dir);
                Check(registered, "Registered in Add/Remove Programs for all users", "");
                Check(File.Exists(lnk), "Start Menu shortcut created for all users", "");

                ProcessResult un = ProcessRunner.Run(Path.Combine(dir, "Uninstall.exe"), "/uninstall /silent", 120000);
                for (int i = 0; i < 20 && Directory.Exists(dir); i++) Thread.Sleep(500); // the last file is removed just after the uninstaller exits
                bool gone;
                using (RegistryKey k = hklm.OpenSubKey(key)) gone = k == null;
                Check(un.ExitCode == 0 && !Directory.Exists(dir) && gone && !File.Exists(lnk), "Uninstall removed the folder, the registration and the shortcut", "exit code " + un.ExitCode + ", folder left: " + Directory.Exists(dir));
            }
        }
    }
}
