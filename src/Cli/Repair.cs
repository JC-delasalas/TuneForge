using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using TuneForge.Core;

namespace TuneForge.Cli
{
    /// <summary>
    /// "tfcli repair [log]": the same Windows file repair the app offers under Health check, run
    /// headless with a log. DISM /RestoreHealth repairs the component store (downloading clean
    /// files from Windows Update if needed), then SFC /scannow replaces damaged system files from it.
    /// Both are Microsoft's own tools; this only starts them and records what they say.
    /// </summary>
    static class Repair
    {
        static StreamWriter _log;

        static void Line(string s)
        {
            Console.WriteLine(s);
            if (_log != null) { try { _log.WriteLine(s); } catch { } }
        }

        public static int Run(string logPath)
        {
            if (!string.IsNullOrEmpty(logPath))
            {
                try
                {
                    FileStream fs = new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.Read);
                    _log = new StreamWriter(fs, Encoding.UTF8);
                    _log.AutoFlush = true; // so progress can be read while it runs
                }
                catch (Exception ex) { Console.WriteLine("Could not open the log: " + ex.Message); }
            }
            try
            {
                Line("TuneForge Windows file repair  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                if (!Elevation.IsElevated) { Line("RESULT: not started. This must run as administrator."); return 2; }

                Line("");
                Line("== Step 1 of 3: DISM /Online /Cleanup-Image /RestoreHealth");
                DateTime t0 = DateTime.Now;
                ProcessResult dism = Maintenance.DismRestoreHealth(Sink, CancellationToken.None);
                Line("   DISM exit code " + dism.ExitCode + " after " + Fmt.Span(DateTime.Now - t0));

                Line("");
                Line("== Step 2 of 3: SFC /scannow");
                t0 = DateTime.Now;
                ProcessResult sfc = Maintenance.Sfc(true, Sink, CancellationToken.None);
                Line("   SFC exit code " + sfc.ExitCode + " after " + Fmt.Span(DateTime.Now - t0));

                Line("");
                Line("== Step 3 of 3: DISM /CheckHealth (state after the repair)");
                List<string> after = new List<string>();
                ProcessResult check = Maintenance.DismCheckHealth(delegate(string l) { if (!string.IsNullOrWhiteSpace(l)) { after.Add(l.Trim()); Sink(l); } }, CancellationToken.None);
                string all = string.Join(" ", after.ToArray()).ToLowerInvariant();
                bool clean = all.Contains("no component store corruption detected");

                Line("");
                Line("RESULT: DISM repair " + (dism.Success ? "succeeded" : "did not succeed (exit code " + dism.ExitCode + ")") +
                     "; SFC exit code " + sfc.ExitCode +
                     "; component store now " + (clean ? "clean" : "still flagged, see the lines above"));
                return dism.Success && clean ? 0 : 1;
            }
            catch (Exception ex)
            {
                Line("RESULT: stopped by an error: " + ex.Message);
                return 1;
            }
            finally
            {
                if (_log != null) { try { _log.Dispose(); } catch { } }
            }
        }

        /// <summary>Keeps real messages; drops the endless progress-bar redraws.</summary>
        static void Sink(string line)
        {
            string t = (line ?? "").Trim();
            if (t.Length == 0) return;
            if (t.StartsWith("[") && t.Contains("%") && !t.Contains("100.0%")) return;   // DISM progress bar frames
            if (t.StartsWith("Verification") && t.Contains("% complete") && !t.Contains("100%")) return; // SFC progress
            Line("   " + t);
        }
    }
}
