using System;
using System.Collections.Generic;
using System.Text;

namespace TuneForge.Core
{
    /// <summary>
    /// A plain-text description of this PC: hardware, Windows, drives, the health checks, startup
    /// programs, devices with problems and installed programs. Read-only; nothing leaves the PC
    /// unless the user sends the file somewhere themselves.
    /// </summary>
    public static class SystemReport
    {
        static void Head(StringBuilder sb, string title)
        {
            sb.AppendLine();
            sb.AppendLine(title);
            sb.AppendLine(new string('-', title.Length));
        }

        static void Row(StringBuilder sb, string label, string value)
        {
            sb.AppendLine((label + ":").PadRight(22) + (string.IsNullOrEmpty(value) ? "-" : value));
        }

        /// <param name="progress">Called with the name of the part being collected.</param>
        /// <param name="health">Health results already at hand, or null to run the checks now (about 20 seconds).</param>
        public static string Build(Action<string> progress, List<HealthResult> health = null)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("TuneForge system report");
            sb.AppendLine("Created " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + " by TuneForge " + AppInfo.Version);
            sb.AppendLine("This file stays on your PC. It lists your hardware and installed programs; read it before sending it to anyone.");

            Say(progress, "Reading the system…");
            SystemSummary s = SystemInfo.Get();
            Head(sb, "This PC");
            Row(sb, "Computer", (s.Manufacturer + " " + s.Model).Trim());
            Row(sb, "Windows", s.OsName + " " + s.OsBuild);
            Row(sb, "Processor", s.Cpu + " (" + s.Cores + " cores, " + s.Threads + " threads)");
            Row(sb, "Memory", Fmt.Bytes(s.RamBytes));
            Row(sb, "Graphics", s.Gpu);
            Row(sb, "BIOS", s.Bios);
            if (s.BootTime != null) Row(sb, "Running since", s.BootTime.Value.ToString("yyyy-MM-dd HH:mm") + " (" + Fmt.Span(DateTime.Now - s.BootTime.Value) + ")");
            if (s.InstallDate != null) Row(sb, "Windows installed", s.InstallDate.Value.ToString("yyyy-MM-dd"));
            Guid mode, effective;
            if (PowerMode.TryGet(out mode))
                Row(sb, "Power mode", PowerMode.Name(mode) + (PowerMode.OnBattery ? " (on battery)" : " (plugged in)") +
                    (PowerMode.TryGetEffective(out effective) && effective != mode ? "; Windows is running in " + PowerMode.Name(effective) : ""));

            Head(sb, "Drives");
            foreach (DriveUsage d in SystemInfo.Drives())
                sb.AppendLine(d.Name.PadRight(4) + (string.IsNullOrEmpty(d.Label) ? "" : d.Label + "  ") + Fmt.Bytes(d.Free) + " free of " + Fmt.Bytes(d.Total) + " (" + d.UsedPercent.ToString("0") + "% used)");

            Say(progress, "Reading the hardware…");
            Hardware.HardwareInfo hw = Hardware.HardwareInfo.Read();
            Head(sb, "Hardware (without serial numbers)");
            sb.AppendLine(hw.Summary());
            sb.AppendLine(hw.FullText(false));

            if (health == null)
            {
                Say(progress, "Running the health checks…");
                health = HealthChecks.RunAll(null);
            }
            Head(sb, "Health checks (score " + HealthChecks.Score(health) + " of 100)");
            foreach (HealthResult h in health)
            {
                sb.AppendLine(("[" + h.Status + "]").PadRight(11) + h.Title + ": " + h.Summary);
                if (!string.IsNullOrEmpty(h.Detail) && h.Status != HealthStatus.Ok)
                    foreach (string line in h.Detail.Split('\n')) if (line.Trim().Length > 0) sb.AppendLine("           " + line.Trim());
            }

            Say(progress, "Listing devices…");
            List<ProblemDevice> problems = DriverInventory.ProblemDevices();
            Head(sb, "Devices with a problem (" + problems.Count + ")");
            if (problems.Count == 0) sb.AppendLine("None.");
            foreach (ProblemDevice p in problems) sb.AppendLine(p.Name + ": " + p.ErrorText + " (code " + p.ErrorCode + ")");

            Say(progress, "Listing startup programs…");
            List<StartupItem> startup = StartupManager.List(false);
            int on = 0;
            foreach (StartupItem i in startup) if (i.Enabled) on++;
            Head(sb, "Programs that start with Windows (" + on + " on, " + (startup.Count - on) + " off)");
            foreach (StartupItem i in startup) sb.AppendLine((i.Enabled ? "on   " : "off  ") + i.Name + "  [" + i.Location + "]");

            Say(progress, "Listing installed programs…");
            List<InstalledApp> apps = InstalledApps.ListDesktop();
            apps.Sort(delegate(InstalledApp a, InstalledApp b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
            Head(sb, "Installed programs (" + apps.Count + ")");
            foreach (InstalledApp a in apps)
                sb.AppendLine(a.Name + (string.IsNullOrEmpty(a.Version) ? "" : "  " + a.Version) + (string.IsNullOrEmpty(a.Publisher) ? "" : "  (" + a.Publisher + ")"));

            return sb.ToString();
        }

        /// <summary>
        /// Writes the report to a file and returns its path: "TuneForge reports" in the user's Documents,
        /// or the administrator-only data folder when the app runs as administrator (it never writes
        /// into the user's folders while elevated).
        /// </summary>
        /// <param name="kind">First words of the file name.</param>
        public static string Save(string text, string kind = "TuneForge report")
        {
            string dir;
            if (Elevation.IsElevated)
            {
                string root = AppPaths.ElevatedDataDir;
                if (root == null) throw new InvalidOperationException("No safe folder is available to save the report.");
                dir = System.IO.Path.Combine(root, "Reports");
            }
            else dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "TuneForge reports");
            System.IO.Directory.CreateDirectory(dir);
            string file = System.IO.Path.Combine(dir, kind + " " + DateTime.Now.ToString("yyyy-MM-dd HHmm") + ".txt");
            System.IO.File.WriteAllText(file, text, Encoding.UTF8);
            History.Add("Tools", "Saved a report: " + file);
            return file;
        }

        static void Say(Action<string> progress, string text)
        {
            if (progress == null) return;
            try { progress(text); } catch { }
        }
    }
}
