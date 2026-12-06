using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace TuneForge.Core
{
    public class SoftwareUpdate
    {
        public string Name { get; set; }
        public string Id { get; set; }
        public string Current { get; set; }
        public string Available { get; set; }
        public string Source { get; set; }
    }

    /// <summary>Software updates through winget, Microsoft's package manager (installer hashes are verified by winget).</summary>
    public static class Winget
    {
        public static string FindExe()
        {
            string alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
            return File.Exists(alias) ? alias : null;
        }

        public static bool IsAvailable { get { return FindExe() != null; } }

        /// <summary>
        /// winget's launcher lives in a folder the user account can write to, so it is never run
        /// from an elevated TuneForge. winget asks for permission itself when an app needs it.
        /// </summary>
        public const string ElevatedMessage = "Software updates work in standard mode. Close TuneForge and start it normally (not as administrator); winget asks for permission itself when an app needs it.";

        public static List<SoftwareUpdate> ListUpgrades(CancellationToken ct, out string error)
        {
            error = null;
            if (Elevation.IsElevated) { error = ElevatedMessage; return new List<SoftwareUpdate>(); }
            string exe = FindExe();
            if (exe == null) { error = "winget is not installed. It comes with App Installer from the Microsoft Store."; return new List<SoftwareUpdate>(); }
            ProcessResult r = ProcessRunner.Run(exe, "upgrade --include-unknown --accept-source-agreements --disable-interactivity", 180000, Encoding.UTF8, null, ct);
            if (!r.Started) { error = r.Output; return new List<SoftwareUpdate>(); }
            return ParseTable(r.Output);
        }

        /// <summary>
        /// Parses winget's fixed-width table. Column positions come from the header row, so
        /// names containing spaces are handled correctly.
        /// </summary>
        public static List<SoftwareUpdate> ParseTable(string output)
        {
            List<SoftwareUpdate> list = new List<SoftwareUpdate>();
            if (string.IsNullOrEmpty(output)) return list;
            string[] lines = output.Replace("\r", "\n").Split(new char[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);

            int dash = -1;
            for (int i = 1; i < lines.Length; i++)
            {
                string t = lines[i].Trim();
                if (t.Length >= 10 && Regex.IsMatch(t, @"^-+$")) { dash = i; break; }
            }
            if (dash < 1) return list;

            // The header may be preceded by progress-spinner characters on the same line.
            string header = lines[dash - 1];
            int nameIdx = header.LastIndexOf("Name", StringComparison.Ordinal);
            if (nameIdx > 0) header = header.Substring(nameIdx);
            List<int> starts = new List<int>();
            foreach (Match m in Regex.Matches(header, @"\S+")) starts.Add(m.Index);
            if (starts.Count < 4) return list;

            for (int i = dash + 1; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Trim().Length == 0) continue;
                if (Regex.IsMatch(line.Trim(), @"^-+$")) break;          // a second table (pinned / unknown versions) follows
                if (line.Length < starts[starts.Count - 1]) break;        // summary line such as "12 upgrades available."
                string[] cols = new string[starts.Count];
                for (int c = 0; c < starts.Count; c++)
                {
                    int from = starts[c];
                    int to = c + 1 < starts.Count ? starts[c + 1] : line.Length;
                    if (from >= line.Length) { cols[c] = ""; continue; }
                    cols[c] = line.Substring(from, Math.Min(to, line.Length) - from).Trim();
                }
                if (cols[1].Length == 0 || cols[1].IndexOf(' ') >= 0) continue; // an Id never contains spaces
                SoftwareUpdate u = new SoftwareUpdate();
                u.Name = cols[0].TrimEnd('…', ' ');
                u.Id = cols[1];
                u.Current = cols[2];
                u.Available = cols[3];
                u.Source = cols.Length > 4 ? cols[4] : "";
                if (u.Id.EndsWith("…")) continue;                          // truncated id cannot be used safely
                list.Add(u);
            }
            return list;
        }

        public static ProcessResult Upgrade(SoftwareUpdate u, Action<string> onLine, CancellationToken ct)
        {
            string exe = FindExe();
            ProcessResult fail = new ProcessResult();
            if (Elevation.IsElevated) { fail.Output = ElevatedMessage; fail.ExitCode = -1; return fail; }
            if (exe == null || !Regex.IsMatch(u.Id ?? "", @"^[A-Za-z0-9._\-+]+$")) { fail.Output = "Cannot update this package."; fail.ExitCode = -1; return fail; }
            ProcessResult r = ProcessRunner.Run(exe,
                "upgrade --id " + u.Id + " --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity",
                30 * 60 * 1000, Encoding.UTF8, onLine, ct);
            History.Add("Updates", (r.Success ? "Updated " : "Update failed for ") + u.Name + " (" + u.Current + " -> " + u.Available + ")");
            return r;
        }
    }
}
