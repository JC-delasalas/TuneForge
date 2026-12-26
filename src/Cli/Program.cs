using System;
using System.Collections.Generic;
using System.Threading;
using TuneForge.Core;
using TuneForge.Core.Hardware;

namespace TuneForge.Cli
{
    /// <summary>
    /// Headless companion to the app: read-only diagnostics plus the engine self-tests.
    /// Nothing here deletes real data except "selftest", which only touches its own sandbox.
    /// </summary>
    static class Program
    {
        static int Main(string[] args)
        {
            string cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "help";
            try
            {
                switch (cmd)
                {
                    case "selftest": return SelfTest.Run(Array.IndexOf(args, "--with-recycle") >= 0);
                    case "sysinfo": SysInfo(); return 0;
                    case "scan": Scan(); return 0;
                    case "health": Health(); return 0;
                    case "startup": Startup(); return 0;
                    case "apps": Apps(Array.IndexOf(args, "--store") >= 0); return 0;
                    case "leftovers": Leftovers(args.Length > 1 ? args[1] : ""); return 0;
                    case "drivers": Drivers(); return 0;
                    case "driver-updates": DriverUpdates(); return 0;
                    case "winget": WingetList(); return 0;
                    case "admintest": return AdminTest.Run(args.Length > 1 ? args[1] : null, args.Length > 2 ? args[2] : null, args.Length > 3 ? args[3] : null);
                    case "realpath": Console.WriteLine(Native.ResolveFinalPath(args[1])); return 0;
                    case "large": foreach (LargeFile f in LargeFileFinder.Scan(args.Length > 1 ? args[1] : LargeFileFinder.ProfileRoot, 200L * 1024 * 1024, 25, CancellationToken.None, null)) Console.WriteLine(Fmt.Bytes(f.Size) + "  |  " + f.Modified.ToString("yyyy-MM-dd") + "  |  " + f.Path); return 0;
                    case "repair": return Repair.Run(args.Length > 1 ? args[1] : null);
                    case "makeicon": IconGen.Write(args[1]); Console.WriteLine("icon written: " + args[1]); return 0;
                    case "boost": BoostInfo(); return 0;
                    case "hardware": Hardware(args); return 0;
                    case "speedtest": Speed(); return 0;
                    case "stability": return Stability(args.Length > 1 ? int.Parse(args[1]) : 60);
                    case "duplicates":
                        foreach (DuplicateGroup g in DuplicateFinder.Scan(args.Length > 1 ? args[1] : LargeFileFinder.ProfileRoot, 1024 * 1024, CancellationToken.None, null))
                        {
                            Console.WriteLine(g.Files.Count + " copies, " + Fmt.Bytes(g.Size) + " each (" + Fmt.Bytes(g.Wasted) + " extra)");
                            foreach (DuplicateFile f in g.Files) Console.WriteLine("    " + f.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd") + "  " + f.Path);
                        }
                        return 0;
                    case "emptyfolders": foreach (string d in EmptyFolderFinder.Scan(args.Length > 1 ? args[1] : LargeFileFinder.ProfileRoot, CancellationToken.None, null)) Console.WriteLine(d); return 0;
                    case "shortcuts": foreach (BrokenShortcut b in ShortcutFinder.Scan(CancellationToken.None)) Console.WriteLine(b.Location + "  |  " + b.Name + "  ->  " + b.Target); return 0;
                    case "report": Console.WriteLine(SystemReport.Build(null)); return 0;
                    case "update-check":
                        if (!Updater.Configured) { Console.WriteLine("Updates are not set up in this build (tools\\set-up-updates.ps1)."); return 1; }
                        UpdateInfo u = Updater.Check();
                        Console.WriteLine("Installed " + AppInfo.Version + ", published " + u.Version + (u.IsNewer ? ": an update is available" : ": nothing newer"));
                        return 0;
                    case "verify-release": return VerifyRelease(args[1]);
                    case "wait": Thread.Sleep(1000 * (args.Length > 1 ? int.Parse(args[1]) : 30)); return 0; // a harmless stand-in process for the self-tests
                    case "power": foreach (PowerPlan p in Maintenance.PowerPlans()) Console.WriteLine((p.Active ? "* " : "  ") + p.Name + "  " + p.Guid); return 0;
                    default:
                        Console.WriteLine("tfcli " + AppInfo.Version + " - TuneForge diagnostics");
                        Console.WriteLine("  selftest [--with-recycle]   run engine self-tests in a sandbox");
                        Console.WriteLine("  sysinfo | scan | health | startup | apps [--store] | leftovers <name>");
                        Console.WriteLine("  drivers | driver-updates | winget | power | boost");
                        Console.WriteLine("  hardware [--live] [--private] | speedtest | stability [seconds]");
                        Console.WriteLine("  duplicates [folder] | emptyfolders [folder] | shortcuts | report");
                        Console.WriteLine("  update-check | verify-release <folder>");
                        Console.WriteLine("All commands except selftest are read-only.");
                        return 0;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("ERROR: " + ex);
                return 1;
            }
        }

        /// <summary>The last step of tools\release.ps1: reads the finished release the way an installed copy will.</summary>
        static int VerifyRelease(string folder)
        {
            folder = System.IO.Path.GetFullPath(folder);
            UpdateInfo u = Updater.Check(folder, UpdateSource.PublicKey, CancellationToken.None);
            string setup = System.IO.Path.Combine(folder, u.File);
            Updater.VerifyPackage(System.IO.File.ReadAllBytes(setup), u);
            string inside = System.Diagnostics.FileVersionInfo.GetVersionInfo(setup).FileVersion;
            if (inside != u.Version + ".0") { Console.WriteLine("The installer is version " + inside + ", but the release says " + u.Version + "."); return 1; }
            Console.WriteLine("Release " + u.Version + " is signed and complete: " + u.File + ", " + Fmt.Bytes(u.Size));
            return 0;
        }

        static void BoostInfo()
        {
            BoostState on = Boost.Current();
            Console.WriteLine("Boost      : " + (on == null ? "off" : "ON since " + on.StartedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + (on.StartedElevated ? " (started as administrator)" : "")));
            Guid mode;
            Guid effective;
            Console.WriteLine("Power mode : " + (PowerMode.TryGet(out mode) ? PowerMode.Name(mode) : "not available") + (PowerMode.OnBattery ? " (on battery)" : " (plugged in)") +
                              (PowerMode.TryGetEffective(out effective) ? "; Windows reports it is running in " + PowerMode.Name(effective) : ""));
            Console.WriteLine("Game Mode  : " + (GameSettings.GameMode ? "on" : "off") + "   background recording: " + (GameSettings.BackgroundRecording ? "on" : "off") +
                              "   Game Bar capture: " + (GameSettings.GameCapture ? "on" : "off") + "   GPU scheduling: " + GameSettings.GpuScheduling);
            foreach (GpuPreference g in GameSettings.GpuPreferences()) Console.WriteLine("  graphics card for " + g.Name + ": " + GameSettings.PreferenceName(g.Preference));
            Console.WriteLine("Services a boost can pause:");
            foreach (BoostService s in BoostServices.List()) Console.WriteLine("  " + (s.Exists ? (s.Running ? "running" : "stopped") : "missing") + "  " + s.Name + "  (" + s.Title + ")");
            List<RunningApp> apps = BoostApps.List();
            long total = 0;
            foreach (RunningApp a in apps) total += a.MemoryBytes;
            Console.WriteLine("Apps that can be closed: " + apps.Count + ", using " + Fmt.Bytes(total));
            foreach (RunningApp a in apps)
                Console.WriteLine("  " + Fmt.Bytes(a.MemoryBytes).PadLeft(9) + "  " + a.CpuPercent.ToString("0.0").PadLeft(5) + "%  " + (a.HasWindow ? "window" : "      ") + "  x" + a.Processes.ToString().PadRight(3) + " " + a.Name + "  [" + a.ProcessName + "]" + (a.Note == null ? "" : "  ! " + a.Note.Split('.')[0]));
        }

        static void Hardware(string[] args)
        {
            System.Diagnostics.Stopwatch w = System.Diagnostics.Stopwatch.StartNew();
            HardwareInfo h = HardwareInfo.Read();
            Console.WriteLine(h.Summary());
            Console.WriteLine(h.FullText(Array.IndexOf(args, "--private") >= 0));
            Console.WriteLine("WORTH KNOWING");
            foreach (HwAdvice a in h.Advice()) Console.WriteLine("  [" + a.Level + "] " + a.Title + ". " + a.Text);
            Console.WriteLine();
            Console.WriteLine("Read in " + w.ElapsedMilliseconds + " ms" + (h.Failed.Count > 0 ? "; could not read: " + string.Join(", ", h.Failed.ToArray()) : ""));
            if (Array.IndexOf(args, "--live") < 0) return;
            using (HardwareSensors s = new HardwareSensors(h))
                for (int i = 0; i < 4; i++)
                {
                    Thread.Sleep(1000);
                    SensorSample x = s.Read(true);
                    Console.WriteLine("CPU " + x.CpuLoad.ToString("0") + "%  fastest core " + x.CpuMhz.ToString("0") + " MHz  " + x.CpuWatts.ToString("0.0") + " W  board " + x.BoardTemperature.ToString("0") + " C");
                    foreach (CpuCore c in h.Cpu.Topology.Cores) Console.Write((c.Performance ? "P" : "E") + c.Index + " " + x.CoreMhz(c).ToString("0") + "/" + x.CoreLoad(c).ToString("0") + "%  ");
                    Console.WriteLine();
                    for (int g = 0; g < x.Gpus.Count; g++) Console.WriteLine("  " + h.Gpus[g].Name + ": load " + x.Gpus[g].Load.ToString("0") + "%  core " + x.Gpus[g].CoreMhz.ToString("0") + "  mem " + x.Gpus[g].MemoryMhz.ToString("0") + " MHz  " + x.Gpus[g].Temperature.ToString("0") + " C  " + x.Gpus[g].Watts.ToString("0.0") + " W  " + x.Gpus[g].Volts.ToString("0.000") + " V  fan " + x.Gpus[g].FanRpm + "  used " + Fmt.Bytes(x.Gpus[g].UsedBytes));
                }
        }

        static int Stability(int seconds)
        {
            StabilityResult r = StabilityTest.Run(seconds, delegate(StabilityStatus s) { Console.WriteLine(s.Seconds.ToString("0").PadLeft(5) + " s  " + s.Mhz.ToString("0") + " MHz  " + s.Watts.ToString("0.0") + " W  board " + s.Temperature.ToString("0") + " C  " + s.Checks + " checks, " + s.Errors + " wrong"); }, CancellationToken.None);
            HwAdvice a = StabilityTest.Explain(r, HardwareInfo.Read().Cpu);
            Console.WriteLine(a.Title + ". " + a.Text);
            return r.Errors > 0 ? 1 : 0;
        }

        static void Speed()
        {
            SpeedResult r = SpeedTest.Run(HardwareInfo.Read(), delegate(string step, double done) { Console.WriteLine((done * 100).ToString("0").PadLeft(4) + "%  " + step); }, CancellationToken.None);
            Console.WriteLine("one core " + r.Single.ToString("0") + "   all cores " + r.Multi.ToString("0") + "   ratio " + r.Scaling.ToString("0.0") + "   memory copy " + r.MemoryGBs.ToString("0.0") + " GB/s   latency " + r.LatencyNs.ToString("0.0") + " ns" + "   cores held " + r.HeldMhz.ToString("0") + " MHz, one core reached " + r.SingleMhz.ToString("0") + " MHz, got " + (r.Share * 100).ToString("0") + "% of the processor time" + (r.OnBattery ? "   (on battery)" : ""));
        }

        static void SysInfo()
        {
            SystemSummary s = SystemInfo.Get();
            Console.WriteLine("Machine : " + s.Machine);
            Console.WriteLine("OS      : " + s.OsName + " " + s.OsBuild);
            Console.WriteLine("CPU     : " + s.Cpu + " (" + s.Cores + " cores / " + s.Threads + " threads)");
            Console.WriteLine("GPU     : " + s.Gpu);
            Console.WriteLine("RAM     : " + Fmt.Bytes(s.RamBytes));
            Console.WriteLine("BIOS    : " + s.Bios);
            Console.WriteLine("Boot    : " + s.BootTime);
            Console.WriteLine("Elevated: " + Elevation.IsElevated);
            foreach (DriveUsage d in SystemInfo.Drives())
                Console.WriteLine("Drive " + d.Name + " " + Fmt.Bytes(d.Free) + " free of " + Fmt.Bytes(d.Total) + " (" + d.UsedPercent.ToString("0") + "% used)");
        }

        static void Scan()
        {
            long total = 0;
            foreach (CleanCategory c in CleanerEngine.BuildCatalog())
            {
                System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                CategoryScan s = CleanerEngine.Scan(c, CancellationToken.None);
                total += s.Bytes;
                Console.WriteLine(string.Format("{0,-10} {1,-34} {2,10} {3,8} files  {4}{5}", c.Group, c.Name, Fmt.Bytes(s.Bytes), s.Files, s.Availability, c.DefaultOn ? "" : "  (off by default)") + "  " + sw.ElapsedMilliseconds + " ms");
            }
            Console.WriteLine("TOTAL found: " + Fmt.Bytes(total) + "  (scan only, nothing was deleted)");
        }

        static void Health()
        {
            List<HealthResult> results = HealthChecks.RunAll(null);
            foreach (HealthResult r in results)
            {
                Console.WriteLine("[" + r.Status.ToString().ToUpperInvariant() + "] " + r.Title + ": " + r.Summary);
                if (!string.IsNullOrEmpty(r.Detail)) foreach (string line in r.Detail.Split('\n')) Console.WriteLine("        " + line);
            }
            Console.WriteLine("Health score: " + HealthChecks.Score(results) + "/100");
        }

        static void Startup()
        {
            foreach (StartupItem i in StartupManager.List(true))
                Console.WriteLine((i.Enabled ? "[on ] " : "[off] ") + i.Name + "  |  " + i.Publisher + "  |  " + i.Location + "  |  " + i.Command);
        }

        static void Apps(bool store)
        {
            List<InstalledApp> apps = store ? InstalledApps.ListStore() : InstalledApps.ListDesktop();
            foreach (InstalledApp a in apps)
                Console.WriteLine(a.Name + "  |  " + a.Publisher + "  |  " + a.Version + "  |  " + (a.SizeBytes > 0 ? Fmt.Bytes(a.SizeBytes) : "-") + "  |  " + a.Scope + (a.IsMsi ? "  |  MSI" : ""));
            Console.WriteLine(apps.Count + " apps");
        }

        static void Leftovers(string nameFragment)
        {
            List<InstalledApp> apps = InstalledApps.ListDesktop();
            InstalledApp target = null;
            foreach (InstalledApp a in apps)
                if (nameFragment.Length > 0 && a.Name.IndexOf(nameFragment, StringComparison.OrdinalIgnoreCase) >= 0) { target = a; break; }
            if (target == null) { Console.WriteLine("No installed app matches '" + nameFragment + "'."); return; }
            Console.WriteLine("Dry run for: " + target.Name + " (still installed, so expect its real folders with low scores)");
            foreach (Leftover l in LeftoverScanner.Scan(target, apps))
                Console.WriteLine("  " + l.Confidence + " (" + l.Score + ")  " + l.Kind + "  " + l.Path + "  " + Fmt.Bytes(l.Size) + "  - " + l.Reason);
        }

        static void Drivers()
        {
            List<DriverInfo> list = DriverInventory.List();
            int third = 0;
            foreach (DriverInfo d in list)
            {
                if (d.IsMicrosoft) continue;
                third++;
                Console.WriteLine(d.DeviceClass + "  |  " + d.DeviceName + "  |  " + d.Provider + "  |  " + d.Version + "  |  " + d.DateText + (d.Signed ? "" : "  |  UNSIGNED"));
            }
            Console.WriteLine(list.Count + " drivers, " + third + " from hardware vendors");
            foreach (ProblemDevice p in DriverInventory.ProblemDevices()) Console.WriteLine("PROBLEM: " + p.Name + " - " + p.ErrorText);
            foreach (VendorTool t in DriverInventory.RecommendedTools(SystemInfo.Get())) Console.WriteLine("TOOL: " + t.Name + " - " + t.Url);
        }

        static void DriverUpdates()
        {
            Console.WriteLine("Searching Windows Update for driver updates (online, can take a minute)...");
            List<WuUpdate> ups = WindowsUpdateClient.Search(true);
            foreach (WuUpdate u in ups)
                Console.WriteLine(u.Title + "  |  " + u.Provider + "  |  " + u.DriverClass + "  |  " + u.DriverDateText + "  |  " + Fmt.Bytes(u.SizeBytes));
            Console.WriteLine(ups.Count + " driver update(s) offered by Windows Update");
        }

        static void WingetList()
        {
            string err;
            List<SoftwareUpdate> ups = Winget.ListUpgrades(CancellationToken.None, out err);
            if (err != null) Console.WriteLine("winget: " + err);
            foreach (SoftwareUpdate u in ups) Console.WriteLine(u.Name + "  |  " + u.Id + "  |  " + u.Current + " -> " + u.Available + "  |  " + u.Source);
            Console.WriteLine(ups.Count + " software update(s) available");
        }
    }
}
