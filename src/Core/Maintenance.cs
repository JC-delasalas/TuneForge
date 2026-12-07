using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace TuneForge.Core
{
    public class PowerPlan
    {
        public string Guid { get; set; }
        public string Name { get; set; }
        public bool Active { get; set; }
    }

    /// <summary>Thin, auditable wrappers around maintenance tools that ship with Windows.</summary>
    public static class Maintenance
    {
        static Encoding Oem
        {
            get
            {
                try { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
                catch { return Encoding.Default; }
            }
        }

        // ---------------- Restore point ----------------
        /// <summary>
        /// Creates a System Restore point. Needs admin rights and System Protection turned on.
        /// Windows silently skips creation if another point was made in the last 24 hours.
        /// </summary>
        public static bool CreateRestorePoint(string description, out string message)
        {
            if (!Elevation.IsElevated) { message = "Creating a restore point needs administrator rights."; return false; }
            try
            {
                ManagementScope scope = new ManagementScope(@"\\.\root\default");
                scope.Connect();
                using (ManagementClass mc = new ManagementClass(scope, new ManagementPath("SystemRestore"), null))
                {
                    ManagementBaseObject p = mc.GetMethodParameters("CreateRestorePoint");
                    p["Description"] = description;
                    p["RestorePointType"] = 12;  // MODIFY_SETTINGS
                    p["EventType"] = 100;        // BEGIN_SYSTEM_CHANGE
                    ManagementBaseObject o = mc.InvokeMethod("CreateRestorePoint", p, null);
                    uint rc = Convert.ToUInt32(o["ReturnValue"]);
                    if (rc == 0)
                    {
                        message = "Restore point requested. If one was already created in the last 24 hours, Windows reuses it.";
                        History.Add("Tools", "Created restore point: " + description);
                        return true;
                    }
                    message = rc == 1058 ? "System Protection is turned off. Turn it on for drive C: first." : "Windows refused to create a restore point (code " + rc + ").";
                    return false;
                }
            }
            catch (Exception ex) { message = "Could not create a restore point: " + ex.Message; return false; }
        }

        // ---------------- Power plans ----------------
        public static List<PowerPlan> PowerPlans()
        {
            List<PowerPlan> list = new List<PowerPlan>();
            ProcessResult r = ProcessRunner.Run(ProcessRunner.System32("powercfg.exe"), "/list", 15000, Oem, null, CancellationToken.None);
            if (!r.Started) return list;
            foreach (Match m in Regex.Matches(r.Output, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s+\((.+?)\)\s*(\*)?"))
            {
                PowerPlan p = new PowerPlan();
                p.Guid = m.Groups[1].Value; p.Name = m.Groups[2].Value.Trim(); p.Active = m.Groups[3].Success;
                list.Add(p);
            }
            return list;
        }

        public static bool SetPowerPlan(PowerPlan plan)
        {
            if (plan == null || !Regex.IsMatch(plan.Guid ?? "", @"^[0-9a-fA-F\-]{36}$")) return false;
            ProcessResult r = ProcessRunner.Run(ProcessRunner.System32("powercfg.exe"), "/setactive " + plan.Guid, 15000);
            if (r.Success) History.Add("Tools", "Power plan set to " + plan.Name);
            return r.Success;
        }

        // ---------------- One-shot tools ----------------
        public static ProcessResult FlushDns()
        {
            ProcessResult r = ProcessRunner.Run(ProcessRunner.System32("ipconfig.exe"), "/flushdns", 15000, Oem, null, CancellationToken.None);
            if (r.Success) History.Add("Tools", "Flushed the DNS cache");
            return r;
        }

        /// <summary>Runs Windows' own drive optimizer (TRIM on SSDs, defragment on hard disks). Needs admin.</summary>
        public static ProcessResult OptimizeDrive(string driveLetter, Action<string> onLine, CancellationToken ct)
        {
            if (!Regex.IsMatch(driveLetter ?? "", @"^[A-Za-z]:$")) { ProcessResult bad = new ProcessResult(); bad.ExitCode = -1; bad.Output = "Invalid drive."; return bad; }
            ProcessResult r = ProcessRunner.Run(ProcessRunner.System32("defrag.exe"), driveLetter + " /O", 2 * 60 * 60 * 1000, Oem, onLine, ct);
            History.Add("Tools", "Optimized drive " + driveLetter + (r.Success ? "" : " (failed)"));
            return r;
        }

        /// <summary>
        /// Checks a drive's file system for errors while Windows keeps running (chkdsk /scan). Read-only
        /// as far as files are concerned: it reports, and queues anything that needs an offline repair
        /// for the next restart instead of locking the drive now. Needs admin.
        /// </summary>
        public static ProcessResult CheckDrive(string driveLetter, Action<string> onLine, CancellationToken ct)
        {
            if (!Regex.IsMatch(driveLetter ?? "", @"^[A-Za-z]:$")) { ProcessResult bad = new ProcessResult(); bad.ExitCode = -1; bad.Output = "Invalid drive."; return bad; }
            ProcessResult r = ProcessRunner.Run(ProcessRunner.System32("chkdsk.exe"), driveLetter + " /scan", 2 * 60 * 60 * 1000, Oem, onLine, ct);
            History.Add("Tools", "Checked drive " + driveLetter + " for errors (chkdsk /scan, exit code " + r.ExitCode + ")");
            return r;
        }

        // ---------------- Shutdown timer ----------------
        /// <summary>
        /// Asks Windows to shut the PC down after a delay. Windows shows its own notice and, when the
        /// time comes, closes every app without asking, so unsaved work is lost: callers must say so.
        /// </summary>
        public static bool ScheduleShutdown(int minutes, out string message)
        {
            if (minutes < 1 || minutes > 24 * 60) { message = "Choose between 1 minute and 24 hours."; return false; }
            ProcessResult r = ProcessRunner.Run(ProcessRunner.System32("shutdown.exe"), "/s /t " + (minutes * 60) + " /c \"TuneForge shutdown timer\"", 15000, Oem, null, CancellationToken.None);
            message = (r.Output ?? "").Trim();
            if (r.Success) History.Add("Tools", "Shutdown timer set for " + DateTime.Now.AddMinutes(minutes).ToString("HH:mm"));
            else if (r.ExitCode == 1190) message = "A shutdown is already scheduled. Cancel it first.";
            return r.Success;
        }

        /// <summary>Cancels a pending shutdown. False when none was pending.</summary>
        public static bool CancelShutdown()
        {
            ProcessResult r = ProcessRunner.Run(ProcessRunner.System32("shutdown.exe"), "/a", 15000);
            if (r.Success) History.Add("Tools", "Shutdown timer cancelled");
            return r.Success;
        }

        /// <summary>Removes superseded Windows component versions with DISM. Needs admin. Never uses /ResetBase.</summary>
        public static ProcessResult ComponentCleanup(Action<string> onLine, CancellationToken ct)
        {
            ProcessResult r = ProcessRunner.Run(ProcessRunner.System32("Dism.exe"), "/Online /Cleanup-Image /StartComponentCleanup", 2 * 60 * 60 * 1000, Oem, onLine, ct);
            History.Add("Tools", "Windows component cleanup" + (r.Success ? " completed" : " failed"));
            return r;
        }

        /// <summary>Quick check of the Windows component store flag. Needs admin.</summary>
        public static ProcessResult DismCheckHealth(Action<string> onLine, CancellationToken ct)
        {
            return ProcessRunner.Run(ProcessRunner.System32("Dism.exe"), "/Online /Cleanup-Image /CheckHealth", 10 * 60 * 1000, Oem, onLine, ct);
        }

        /// <summary>Full scan of the component store for corruption. Needs admin; takes several minutes.</summary>
        public static ProcessResult DismScanHealth(Action<string> onLine, CancellationToken ct)
        {
            return ProcessRunner.Run(ProcessRunner.System32("Dism.exe"), "/Online /Cleanup-Image /ScanHealth", 2 * 60 * 60 * 1000, Oem, onLine, ct);
        }

        /// <summary>Repairs the component store from Windows Update. Needs admin.</summary>
        public static ProcessResult DismRestoreHealth(Action<string> onLine, CancellationToken ct)
        {
            ProcessResult r = ProcessRunner.Run(ProcessRunner.System32("Dism.exe"), "/Online /Cleanup-Image /RestoreHealth", 3 * 60 * 60 * 1000, Oem, onLine, ct);
            History.Add("Health", "DISM RestoreHealth" + (r.Success ? " completed" : " failed"));
            return r;
        }

        /// <summary>Verifies (or with repair=true, repairs) protected system files with SFC. Needs admin.</summary>
        public static ProcessResult Sfc(bool repair, Action<string> onLine, CancellationToken ct)
        {
            ProcessResult r = ProcessRunner.Run(ProcessRunner.System32("sfc.exe"), repair ? "/scannow" : "/verifyonly", 3 * 60 * 60 * 1000, Encoding.Unicode, onLine, ct);
            if (repair) History.Add("Health", "SFC /scannow finished with exit code " + r.ExitCode);
            return r;
        }

        // ---------------- Weekly cleanup schedule ----------------
        const string TaskName = "TuneForge Weekly Cleanup";

        public static bool IsWeeklyCleanupScheduled()
        {
            ProcessResult r = ProcessRunner.Run(ProcessRunner.System32("schtasks.exe"), "/Query /TN \"" + TaskName + "\"", 15000);
            return r.Success;
        }

        /// <summary>
        /// Schedules a weekly run that cleans the default "System" categories only. Browser caches
        /// are never cleaned on a schedule.
        /// </summary>
        public static bool SetWeeklyCleanup(bool enabled, string appExePath, out string message)
        {
            ProcessResult r;
            if (enabled)
            {
                if (!File.Exists(appExePath)) { message = "Application file not found."; return false; }
                r = ProcessRunner.Run(ProcessRunner.System32("schtasks.exe"),
                    "/Create /F /SC WEEKLY /D SUN /ST 12:00 /TN \"" + TaskName + "\" /TR \"\\\"" + appExePath + "\\\" --auto-clean\"", 20000);
            }
            else
            {
                r = ProcessRunner.Run(ProcessRunner.System32("schtasks.exe"), "/Delete /F /TN \"" + TaskName + "\"", 20000);
            }
            message = r.Output == null ? "" : r.Output.Trim();
            if (r.Success) History.Add("Tools", enabled ? "Scheduled weekly cleanup (Sundays 12:00)" : "Removed weekly cleanup schedule");
            return r.Success;
        }

        /// <summary>The unattended cleanup used by the weekly schedule. Returns bytes freed.</summary>
        public static long RunAutoClean()
        {
            long freed = 0;
            foreach (CleanCategory c in CleanerEngine.BuildCatalog())
            {
                if (!c.DefaultOn || c.Group != "System" || c.IsRecycleBin) continue;
                if (CleanerEngine.GetAvailability(c) != CleanAvailability.Ready) continue;
                CategoryScan scan = CleanerEngine.Scan(c, CancellationToken.None);
                if (scan.Files == 0) continue;
                freed += CleanerEngine.Clean(scan, CancellationToken.None, null).BytesFreed;
            }
            History.Add("Cleaner", "Weekly automatic cleanup freed " + Fmt.Bytes(freed));
            return freed;
        }
    }
}
