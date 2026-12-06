using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using Microsoft.Win32;

namespace TuneForge.Core
{
    public enum HealthStatus { Ok, Info, Warning, Critical, Unknown }

    public class HealthResult
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public HealthStatus Status { get; set; }
        public string Summary { get; set; }
        public string Detail { get; set; }
        /// <summary>Optional shell target (settings URI or program) that helps the user fix the finding.</summary>
        public string FixTarget { get; set; }
        public string FixLabel { get; set; }
        /// <summary>Points deducted from the health score.</summary>
        public int Penalty { get; set; }
    }

    public class SystemSummary
    {
        public string OsName { get; set; }
        public string OsBuild { get; set; }
        public string Machine { get; set; }
        public string Cpu { get; set; }
        public int Cores { get; set; }
        public int Threads { get; set; }
        public string Gpu { get; set; }
        public long RamBytes { get; set; }
        public DateTime? BootTime { get; set; }
        public DateTime? InstallDate { get; set; }
        public string Bios { get; set; }
        public string Manufacturer { get; set; }
        public string Model { get; set; }
    }

    public class DriveUsage
    {
        public string Name { get; set; }
        public string Label { get; set; }
        public long Total { get; set; }
        public long Free { get; set; }
        public double UsedPercent { get { return Total > 0 ? 100.0 * (Total - Free) / Total : 0; } }
    }

    public static class SystemInfo
    {
        public static SystemSummary Get()
        {
            SystemSummary s = new SystemSummary();
            foreach (Dictionary<string, object> r in Wmi.TryQuery(@"root\cimv2", "SELECT Caption, Version, BuildNumber, LastBootUpTime, InstallDate FROM Win32_OperatingSystem"))
            {
                s.OsName = Wmi.Str(r, "Caption").Replace("Microsoft ", "");
                s.OsBuild = Wmi.Str(r, "Version");
                s.BootTime = Wmi.Date(r, "LastBootUpTime");
                s.InstallDate = Wmi.Date(r, "InstallDate");
            }
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (k != null)
                    {
                        string display = Convert.ToString(k.GetValue("DisplayVersion", ""));
                        object ubr = k.GetValue("UBR");
                        if (display.Length > 0) s.OsBuild = display + " (build " + Convert.ToString(k.GetValue("CurrentBuildNumber", "")) + (ubr != null ? "." + ubr : "") + ")";
                    }
                }
            }
            catch { }
            foreach (Dictionary<string, object> r in Wmi.TryQuery(@"root\cimv2", "SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor"))
            {
                s.Cpu = Wmi.Str(r, "Name");
                s.Cores += (int)Wmi.Long(r, "NumberOfCores");
                s.Threads += (int)Wmi.Long(r, "NumberOfLogicalProcessors");
            }
            List<string> gpus = new List<string>();
            foreach (Dictionary<string, object> r in Wmi.TryQuery(@"root\cimv2", "SELECT Name FROM Win32_VideoController"))
            {
                string n = Wmi.Str(r, "Name");
                if (n.Length > 0 && !gpus.Contains(n)) gpus.Add(n);
            }
            s.Gpu = string.Join(" + ", gpus.ToArray());
            foreach (Dictionary<string, object> r in Wmi.TryQuery(@"root\cimv2", "SELECT Manufacturer, Model FROM Win32_ComputerSystem"))
            {
                s.Manufacturer = Wmi.Str(r, "Manufacturer");
                s.Model = Wmi.Str(r, "Model");
                s.Machine = (s.Manufacturer + " " + s.Model).Trim();
            }
            foreach (Dictionary<string, object> r in Wmi.TryQuery(@"root\cimv2", "SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS"))
            {
                DateTime? d = Wmi.Date(r, "ReleaseDate");
                s.Bios = Wmi.Str(r, "SMBIOSBIOSVersion") + (d != null ? " (" + d.Value.ToString("yyyy-MM-dd") + ")" : "");
            }
            long total, avail;
            Native.GetMemory(out total, out avail);
            s.RamBytes = total;
            return s;
        }

        public static List<DriveUsage> Drives()
        {
            List<DriveUsage> list = new List<DriveUsage>();
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    DriveUsage u = new DriveUsage();
                    u.Name = d.Name.TrimEnd('\\');
                    u.Label = d.VolumeLabel;
                    u.Total = d.TotalSize;
                    u.Free = d.TotalFreeSpace;
                    list.Add(u);
                }
                catch { }
            }
            return list;
        }
    }

    public static class HealthChecks
    {
        delegate HealthResult Check();

        static HealthResult R(string id, string title, HealthStatus st, string summary, string detail, int penalty)
        {
            HealthResult r = new HealthResult();
            r.Id = id; r.Title = title; r.Status = st; r.Summary = summary; r.Detail = detail; r.Penalty = penalty;
            return r;
        }

        static HealthResult Fix(HealthResult r, string label, string target)
        {
            r.FixLabel = label; r.FixTarget = target;
            return r;
        }

        /// <summary>Runs every check. Each check is isolated: a failure in one reports "Unknown" and never stops the rest.</summary>
        public static List<HealthResult> RunAll(Action<HealthResult> onResult)
        {
            List<HealthResult> results = new List<HealthResult>();
            Check[] checks = { DiskSpace, DiskHealth, Memory, Uptime, PendingReboot, WindowsUpdate, Antivirus, Firewall,
                               Battery, ProblemDevices, CrashHistory, SystemRestore, ComponentStore };
            foreach (Check check in checks)
            {
                HealthResult r;
                try { r = check(); }
                catch (Exception ex)
                {
                    r = R(check.Method.Name, check.Method.Name, HealthStatus.Unknown, "Could not be checked", ex.Message, 0);
                }
                if (r == null) continue;
                results.Add(r);
                if (onResult != null) onResult(r);
            }
            return results;
        }

        public static int Score(IEnumerable<HealthResult> results)
        {
            int score = 100;
            foreach (HealthResult r in results) score -= r.Penalty;
            return Math.Max(0, Math.Min(100, score));
        }

        static HealthResult DiskSpace()
        {
            List<DriveUsage> drives = SystemInfo.Drives();
            HealthStatus st = HealthStatus.Ok;
            int penalty = 0;
            List<string> parts = new List<string>();
            string worst = "";
            foreach (DriveUsage d in drives)
            {
                double freePct = d.Total > 0 ? 100.0 * d.Free / d.Total : 100;
                parts.Add(d.Name + " " + Fmt.Bytes(d.Free) + " free of " + Fmt.Bytes(d.Total) + " (" + freePct.ToString("0") + "% free)");
                if (freePct < 5 || d.Free < 5L * 1024 * 1024 * 1024) { st = HealthStatus.Critical; penalty = Math.Max(penalty, 20); worst = d.Name; }
                else if (freePct < 12 && st != HealthStatus.Critical) { st = HealthStatus.Warning; penalty = Math.Max(penalty, 8); worst = d.Name; }
            }
            string summary = st == HealthStatus.Ok ? "Enough free space on all drives" : "Drive " + worst + " is running low on space";
            HealthResult r = R("disk-space", "Disk space", st, summary, string.Join("\n", parts.ToArray()), penalty);
            if (st != HealthStatus.Ok) Fix(r, "Open Storage settings", "ms-settings:storagesense");
            return r;
        }

        static HealthResult DiskHealth()
        {
            List<Dictionary<string, object>> disks = Wmi.Query(@"root\Microsoft\Windows\Storage",
                "SELECT ObjectId, DeviceId, FriendlyName, MediaType, BusType, HealthStatus, Size FROM MSFT_PhysicalDisk");
            // Reliability counters (temperature, wear) are only readable when elevated. They are not listed on
            // their own: Windows hands them out per disk, through the disk's association (as Get-StorageReliabilityCounter does).
            int relFound = 0;
            HealthStatus st = HealthStatus.Ok;
            int penalty = 0;
            List<string> parts = new List<string>();
            foreach (Dictionary<string, object> d in disks)
            {
                long hs = Wmi.Long(d, "HealthStatus");
                long media = Wmi.Long(d, "MediaType");
                long bus = Wmi.Long(d, "BusType");
                string kind = bus == 17 ? "NVMe SSD" : (media == 4 ? "SSD" : (media == 3 ? "HDD" : "Disk"));
                string health = hs == 0 ? "Healthy" : (hs == 1 ? "Warning" : "Unhealthy");
                string line = Wmi.Str(d, "FriendlyName") + " (" + kind + ", " + Fmt.Bytes(Wmi.Long(d, "Size")) + "): " + health;
                foreach (Dictionary<string, object> c in ReliabilityCounters(d))
                {
                    relFound++;
                    long t = Wmi.Long(c, "Temperature"), wear = Wmi.Long(c, "Wear"), hours = Wmi.Long(c, "PowerOnHours");
                    if (t > 0) line += ", " + t + " °C";
                    if (media == 4 || bus == 17) line += ", " + wear + "% wear";
                    if (hours > 0) line += ", " + hours + " power-on hours";
                    if (wear >= 90 && st == HealthStatus.Ok) { st = HealthStatus.Warning; penalty = Math.Max(penalty, 10); }
                }
                parts.Add(line);
                if (hs == 1 && st != HealthStatus.Critical) { st = HealthStatus.Warning; penalty = Math.Max(penalty, 15); }
                if (hs >= 2) { st = HealthStatus.Critical; penalty = 35; }
            }
            if (disks.Count == 0) return R("disk-health", "Drive health", HealthStatus.Unknown, "No drives reported", "", 0);
            if (relFound == 0 && !Elevation.IsElevated) parts.Add("Temperature and wear details are available when running as administrator.");
            string summary = st == HealthStatus.Ok ? "All drives report healthy" :
                (st == HealthStatus.Critical ? "A drive reports it is failing. Back up your data now." : "A drive reports a warning");
            return R("disk-health", "Drive health (SMART)", st, summary, string.Join("\n", parts.ToArray()), penalty);
        }

        const string StorageScope = @"root\Microsoft\Windows\Storage";

        /// <summary>Temperature, wear and power-on hours for one physical disk. Empty unless elevated.</summary>
        static List<Dictionary<string, object>> ReliabilityCounters(Dictionary<string, object> disk)
        {
            List<Dictionary<string, object>> none = new List<Dictionary<string, object>>();
            if (!Elevation.IsElevated) return none;
            // 1. Through the disk's association, the way Get-StorageReliabilityCounter does it.
            string oid = Wmi.Str(disk, "ObjectId");
            if (oid.Length > 0)
            {
                List<Dictionary<string, object>> r = Wmi.TryQuery(StorageScope, AssociatorsQuery(oid));
                if (r.Count > 0) return r;
            }
            // 2. Fallback: every counter on the machine, matched by device number.
            foreach (Dictionary<string, object> c in Wmi.TryQuery(StorageScope, "SELECT * FROM MSFT_StorageReliabilityCounter"))
                if (Wmi.Str(c, "DeviceId") == Wmi.Str(disk, "DeviceId")) none.Add(c);
            return none;
        }

        static string AssociatorsQuery(string objectId)
        {
            string escaped = objectId.Replace("\\", "\\\\").Replace("\"", "\\\"");
            return "ASSOCIATORS OF {MSFT_PhysicalDisk.ObjectId=\"" + escaped + "\"} WHERE ResultClass = MSFT_StorageReliabilityCounter";
        }

        /// <summary>Explains, step by step, what each way of reading the drive counters returned. For the admin walkthrough.</summary>
        public static List<string> DiskCounterDiagnostics()
        {
            List<string> log = new List<string>();
            try
            {
                foreach (Dictionary<string, object> d in Wmi.Query(StorageScope, "SELECT ObjectId, DeviceId, FriendlyName FROM MSFT_PhysicalDisk"))
                {
                    string name = Wmi.Str(d, "FriendlyName");
                    try
                    {
                        List<Dictionary<string, object>> r = Wmi.Query(StorageScope, AssociatorsQuery(Wmi.Str(d, "ObjectId")));
                        log.Add(name + ": association query returned " + r.Count + " rows" + (r.Count > 0 ? ", temperature " + Wmi.Long(r[0], "Temperature") + ", wear " + Wmi.Long(r[0], "Wear") + ", hours " + Wmi.Long(r[0], "PowerOnHours") : ""));
                    }
                    catch (Exception ex) { log.Add(name + ": association query failed: " + ex.Message); }
                }
                try
                {
                    List<Dictionary<string, object>> all = Wmi.Query(StorageScope, "SELECT * FROM MSFT_StorageReliabilityCounter");
                    log.Add("direct query returned " + all.Count + " rows");
                    foreach (Dictionary<string, object> c in all) log.Add("  DeviceId '" + Wmi.Str(c, "DeviceId") + "', temperature " + Wmi.Long(c, "Temperature") + ", wear " + Wmi.Long(c, "Wear") + ", hours " + Wmi.Long(c, "PowerOnHours"));
                }
                catch (Exception ex) { log.Add("direct query failed: " + ex.Message); }
            }
            catch (Exception ex) { log.Add("disk list failed: " + ex.Message); }
            return log;
        }

        /// <summary>
        /// Asks DISM whether Windows has flagged damage in its own component store. Quick (a couple of
        /// seconds) but needs administrator rights, so it only appears when elevated.
        /// </summary>
        static HealthResult ComponentStore()
        {
            if (!Elevation.IsElevated) return null;
            List<string> lines = new List<string>();
            ProcessResult r = Maintenance.DismCheckHealth(delegate(string l) { if (!string.IsNullOrWhiteSpace(l)) lines.Add(l.Trim()); }, System.Threading.CancellationToken.None);
            if (!r.Started || r.TimedOut) return R("component-store", "Windows system files", HealthStatus.Unknown, "DISM could not be run", r.Output ?? "", 0);
            string all = string.Join(" ", lines.ToArray()).ToLowerInvariant();
            string last = lines.Count > 1 ? lines[lines.Count - 2] : (lines.Count == 1 ? lines[0] : "");
            if (all.Contains("no component store corruption detected"))
                return R("component-store", "Windows system files", HealthStatus.Ok, "No damage flagged in the Windows component store", "Checked with DISM /CheckHealth.", 0);
            if (all.Contains("not repairable") || all.Contains("non-repairable") || all.Contains("cannot be repaired"))
                return R("component-store", "Windows system files", HealthStatus.Critical, "Windows reports damage in its own files that it cannot repair",
                    "DISM said: " + last + "\nA repair install of Windows (keeping your files) is the usual fix.", 20);
            if (all.Contains("repairable"))
                return R("component-store", "Windows system files", HealthStatus.Warning, "Windows has flagged damage in its own files that it can repair",
                    "DISM said: " + last + "\nUse \"Repair Windows files\" below. It runs DISM /RestoreHealth and then SFC /scannow, and can take 30 minutes or more.", 8);
            return R("component-store", "Windows system files", HealthStatus.Info, last.Length > 0 ? last : "DISM finished with exit code " + r.ExitCode, "Checked with DISM /CheckHealth.", 0);
        }

        static HealthResult Memory()
        {
            long total, avail;
            Native.GetMemory(out total, out avail);
            if (total == 0) return R("memory", "Memory", HealthStatus.Unknown, "Could not read memory status", "", 0);
            double used = 100.0 * (total - avail) / total;
            HealthStatus st = used >= 92 ? HealthStatus.Warning : HealthStatus.Ok;
            string summary = Fmt.Bytes(total - avail) + " of " + Fmt.Bytes(total) + " in use (" + used.ToString("0") + "%)";
            string detail = st == HealthStatus.Ok
                ? "Windows manages memory on its own. Unused RAM is wasted RAM, so this app does not offer a \"RAM booster\"."
                : "Memory is nearly full right now. Close apps you are not using, or review startup apps.";
            return R("memory", "Memory", st, summary, detail, st == HealthStatus.Warning ? 4 : 0);
        }

        static HealthResult Uptime()
        {
            TimeSpan up = TimeSpan.FromMilliseconds(GetTickCount64());
            HealthStatus st = up.TotalDays >= 14 ? HealthStatus.Warning : (up.TotalDays >= 7 ? HealthStatus.Info : HealthStatus.Ok);
            string detail = "Shut down with Fast Startup does not fully restart Windows. Use Restart to clear long-running state and finish updates.";
            return R("uptime", "Time since last restart", st, Fmt.Span(up) + " since Windows last restarted", detail, st == HealthStatus.Warning ? 4 : 0);
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern ulong GetTickCount64();

        static HealthResult PendingReboot()
        {
            List<string> reasons = new List<string>();
            if (KeyExists(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending")) reasons.Add("Windows servicing");
            if (KeyExists(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired")) reasons.Add("Windows Update");
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager"))
                {
                    if (k != null)
                    {
                        string[] v = k.GetValue("PendingFileRenameOperations") as string[];
                        if (v != null && v.Length > 0) reasons.Add("pending file operations");
                    }
                }
            }
            catch { }
            bool strong = reasons.Contains("Windows servicing") || reasons.Contains("Windows Update");
            if (reasons.Count == 0) return R("reboot", "Pending restart", HealthStatus.Ok, "No restart is waiting", "", 0);
            return R("reboot", "Pending restart", strong ? HealthStatus.Warning : HealthStatus.Info,
                "A restart is waiting to finish changes", "Requested by: " + string.Join(", ", reasons.ToArray()), strong ? 6 : 0);
        }

        static bool KeyExists(RegistryKey hive, string path)
        {
            try { using (RegistryKey k = hive.OpenSubKey(path)) return k != null; }
            catch { return false; }
        }

        static HealthResult WindowsUpdate()
        {
            Type t = Type.GetTypeFromProgID("Microsoft.Update.AutoUpdate");
            if (t == null) return R("wu", "Windows Update", HealthStatus.Unknown, "Windows Update status is not available", "", 0);
            dynamic au = Activator.CreateInstance(t);
            DateTime? lastInstall = null, lastSearch = null;
            try { object o = au.Results.LastInstallationSuccessDate; if (o is DateTime) lastInstall = ((DateTime)o).ToLocalTime(); } catch { }
            try { object o = au.Results.LastSearchSuccessDate; if (o is DateTime) lastSearch = ((DateTime)o).ToLocalTime(); } catch { }
            if (lastInstall != null && lastInstall.Value.Year < 2000) lastInstall = null;
            if (lastSearch != null && lastSearch.Value.Year < 2000) lastSearch = null;
            string detail = "Last successful check: " + (lastSearch != null ? lastSearch.Value.ToString("yyyy-MM-dd HH:mm") : "unknown") +
                            "\nLast successful install: " + (lastInstall != null ? lastInstall.Value.ToString("yyyy-MM-dd HH:mm") : "unknown");
            HealthStatus st = HealthStatus.Ok;
            string summary = "Updates are being installed regularly";
            int penalty = 0;
            if (lastInstall == null) { st = HealthStatus.Info; summary = "No update install date is recorded"; }
            else
            {
                double days = (DateTime.Now - lastInstall.Value).TotalDays;
                summary = "Last update installed " + Fmt.Ago(lastInstall.Value);
                if (days > 60) { st = HealthStatus.Critical; penalty = 15; summary = "No updates installed for " + (int)days + " days"; }
                else if (days > 35) { st = HealthStatus.Warning; penalty = 8; summary = "No updates installed for " + (int)days + " days"; }
            }
            HealthResult r = R("wu", "Windows Update", st, summary, detail, penalty);
            return Fix(r, "Open Windows Update", "ms-settings:windowsupdate");
        }

        static HealthResult Antivirus()
        {
            // Preferred: Microsoft Defender's own status.
            List<Dictionary<string, object>> mp = Wmi.TryQuery(@"root\Microsoft\Windows\Defender",
                "SELECT AntivirusEnabled, RealTimeProtectionEnabled, AntivirusSignatureAge, QuickScanAge, AMRunningMode FROM MSFT_MpComputerStatus");
            // Third-party products register with Security Center.
            List<string> others = new List<string>();
            foreach (Dictionary<string, object> r in Wmi.TryQuery(@"root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct"))
            {
                string name = Wmi.Str(r, "displayName");
                long state = Wmi.Long(r, "productState");
                bool on = ((state >> 12) & 0xF) == 1;
                if (name.IndexOf("Defender", StringComparison.OrdinalIgnoreCase) < 0 && on) others.Add(name);
            }
            if (mp.Count > 0)
            {
                Dictionary<string, object> d = mp[0];
                bool av = Wmi.Bool(d, "AntivirusEnabled"), rt = Wmi.Bool(d, "RealTimeProtectionEnabled");
                long sigAge = Wmi.Long(d, "AntivirusSignatureAge"), scanAge = Wmi.Long(d, "QuickScanAge");
                string detail = "Microsoft Defender antivirus: " + (av ? "on" : "off") + "\nReal-time protection: " + (rt ? "on" : "off") +
                                "\nDefinitions: " + (sigAge == 0 ? "updated today" : Fmt.Count((int)sigAge, "day") + " old") +
                                (scanAge >= 0 && scanAge < 100000 ? "\nLast quick scan: " + (scanAge == 0 ? "today" : Fmt.Count((int)scanAge, "day") + " ago") : "\nLast quick scan: never recorded");
                if (others.Count > 0) detail += "\nAlso active: " + string.Join(", ", others.ToArray());
                HealthResult res;
                if (av && rt)
                {
                    if (sigAge > 7) res = R("av", "Antivirus", HealthStatus.Warning, "Virus definitions are " + sigAge + " days old", detail, 8);
                    else res = R("av", "Antivirus", HealthStatus.Ok, "Microsoft Defender is on and up to date", detail, 0);
                }
                else if (others.Count > 0)
                    res = R("av", "Antivirus", HealthStatus.Ok, others[0] + " is protecting this PC", detail, 0);
                else
                    res = R("av", "Antivirus", HealthStatus.Critical, "Real-time protection is off", detail, 25);
                return Fix(res, "Open Windows Security", "windowsdefender:");
            }
            if (others.Count > 0)
                return Fix(R("av", "Antivirus", HealthStatus.Ok, others[0] + " is protecting this PC", string.Join(", ", others.ToArray()), 0), "Open Windows Security", "windowsdefender:");
            return Fix(R("av", "Antivirus", HealthStatus.Unknown, "Antivirus status could not be read", "", 0), "Open Windows Security", "windowsdefender:");
        }

        static HealthResult Firewall()
        {
            Type t = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (t == null) return R("fw", "Firewall", HealthStatus.Unknown, "Firewall status is not available", "", 0);
            dynamic fw = Activator.CreateInstance(t);
            int current = fw.CurrentProfileTypes; // bitmask: 1 domain, 2 private, 4 public
            string[] names = { "Domain", "Private", "Public" };
            int[] bits = { 1, 2, 4 };
            List<string> parts = new List<string>();
            bool activeOff = false;
            for (int i = 0; i < 3; i++)
            {
                bool on = fw.FirewallEnabled[bits[i]];
                bool active = (current & bits[i]) != 0;
                parts.Add(names[i] + " network: " + (on ? "on" : "off") + (active ? " (in use)" : ""));
                if (active && !on) activeOff = true;
            }
            HealthResult r = activeOff
                ? R("fw", "Firewall", HealthStatus.Critical, "The firewall is off for the network you are on", string.Join("\n", parts.ToArray()), 15)
                : R("fw", "Firewall", HealthStatus.Ok, "Windows Firewall is on", string.Join("\n", parts.ToArray()), 0);
            return Fix(r, "Open firewall settings", "windowsdefender://network");
        }

        static HealthResult Battery()
        {
            List<Dictionary<string, object>> bat = Wmi.TryQuery(@"root\cimv2", "SELECT EstimatedChargeRemaining, BatteryStatus FROM Win32_Battery");
            if (bat.Count == 0) return null; // desktop PC: no battery, nothing to report
            long design = 0, full = 0, cycles = 0;
            foreach (Dictionary<string, object> r in Wmi.TryQuery(@"root\WMI", "SELECT DesignedCapacity FROM BatteryStaticData")) design += Wmi.Long(r, "DesignedCapacity");
            foreach (Dictionary<string, object> r in Wmi.TryQuery(@"root\WMI", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity")) full += Wmi.Long(r, "FullChargedCapacity");
            foreach (Dictionary<string, object> r in Wmi.TryQuery(@"root\WMI", "SELECT CycleCount FROM BatteryCycleCount")) cycles += Wmi.Long(r, "CycleCount");
            long charge = Wmi.Long(bat[0], "EstimatedChargeRemaining");
            if (design <= 0 || full <= 0)
                return R("battery", "Battery", HealthStatus.Info, "Charge " + charge + "%", "Capacity details are not reported by this battery" + (Elevation.IsElevated ? "." : " without administrator rights."), 0);
            double health = Math.Min(100.0, 100.0 * full / design);
            string detail = "Full charge capacity: " + full + " mWh of " + design + " mWh designed" + (cycles > 0 ? "\nCharge cycles: " + cycles : "") + "\nCurrent charge: " + charge + "%";
            HealthStatus st = health < 50 ? HealthStatus.Warning : (health < 70 ? HealthStatus.Info : HealthStatus.Ok);
            return R("battery", "Battery", st, "Battery holds " + health.ToString("0") + "% of its original capacity", detail, st == HealthStatus.Warning ? 5 : 0);
        }

        static HealthResult ProblemDevices()
        {
            List<ProblemDevice> list = DriverInventory.ProblemDevices();
            if (list.Count == 0) return R("devices", "Devices", HealthStatus.Ok, "All devices are working", "", 0);
            List<string> parts = new List<string>();
            foreach (ProblemDevice d in list) parts.Add(d.Name + ": " + d.ErrorText);
            HealthResult r = R("devices", "Devices", HealthStatus.Warning, Fmt.Count(list.Count, "device") + (list.Count == 1 ? " reports a problem" : " report a problem"), string.Join("\n", parts.ToArray()), Math.Min(12, 4 * list.Count));
            return Fix(r, "Open Device Manager", "devmgmt.msc");
        }

        static HealthResult CrashHistory()
        {
            int bugchecks = 0, powerLoss = 0, dirty = 0;
            DateTime? lastCrash = null;
            string q = "*[System[(EventID=41 or EventID=1001 or EventID=6008) and TimeCreated[timediff(@SystemTime) <= 2592000000]]]";
            EventLogQuery query = new EventLogQuery("System", PathType.LogName, q);
            query.ReverseDirection = true;
            using (EventLogReader reader = new EventLogReader(query))
            {
                EventRecord rec;
                int guard = 0;
                while ((rec = reader.ReadEvent()) != null && guard++ < 500)
                {
                    using (rec)
                    {
                        string provider = rec.ProviderName ?? "";
                        if (rec.Id == 1001 && provider.IndexOf("WER-SystemErrorReporting", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            bugchecks++;
                            if (lastCrash == null) lastCrash = rec.TimeCreated;
                        }
                        else if (rec.Id == 41 && provider.IndexOf("Kernel-Power", StringComparison.OrdinalIgnoreCase) >= 0) powerLoss++;
                        else if (rec.Id == 6008) dirty++;
                    }
                }
            }
            string detail = "Last 30 days:\nBlue-screen crashes: " + bugchecks + "\nUnexpected power loss or hard resets: " + powerLoss + "\nUnclean shutdowns logged: " + dirty;
            HealthResult r;
            if (bugchecks >= 3) r = R("crashes", "Stability", HealthStatus.Critical, bugchecks + " blue-screen crashes in the last 30 days", detail, 15);
            else if (bugchecks > 0) r = R("crashes", "Stability", HealthStatus.Warning, bugchecks + " blue-screen crash(es) in the last 30 days", detail, 6);
            else if (powerLoss >= 3) r = R("crashes", "Stability", HealthStatus.Info, powerLoss + " hard resets or power losses in the last 30 days", detail, 0);
            else r = R("crashes", "Stability", HealthStatus.Ok, "No blue-screen crashes in the last 30 days", detail, 0);
            return Fix(r, "Open Reliability Monitor", "perfmon.exe|/rel");
        }

        static HealthResult SystemRestore()
        {
            bool enabled = false;
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore"))
                {
                    if (k != null) enabled = Convert.ToInt32(k.GetValue("RPSessionInterval", 0)) == 1;
                }
            }
            catch { }
            HealthResult r = enabled
                ? R("restore", "System Restore", HealthStatus.Ok, "System protection is on", "Restore points can be created before driver and system changes.", 0)
                : R("restore", "System Restore", HealthStatus.Info, "System protection appears to be off",
                    "With System Restore off, there is no quick way to undo a bad driver or update. Turn it on for drive C: to let this app create restore points.", 3);
            return Fix(r, "Open System Protection", "SystemPropertiesProtection.exe");
        }
    }
}
