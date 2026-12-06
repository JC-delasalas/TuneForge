using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace TuneForge.Core
{
    public class ProcessResult
    {
        public int ExitCode { get; set; }
        public string Output { get; set; }
        public bool TimedOut { get; set; }
        public bool Started { get; set; }
        public bool Success { get { return Started && !TimedOut && ExitCode == 0; } }
    }

    public static class ProcessRunner
    {
        public static string System32(string exe)
        {
            return Path.Combine(Environment.SystemDirectory, exe);
        }

        /// <summary>
        /// Runs a console program hidden, capturing stdout and stderr. The executable is started
        /// directly (no shell), so arguments are never interpreted by cmd.exe.
        /// </summary>
        public static ProcessResult Run(string exe, string args, int timeoutMs, Encoding encoding, Action<string> onLine, CancellationToken ct)
        {
            ProcessResult result = new ProcessResult();
            StringBuilder sb = new StringBuilder();
            ProcessStartInfo psi = new ProcessStartInfo(exe, args ?? "");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.RedirectStandardInput = true;
            if (encoding != null) { psi.StandardOutputEncoding = encoding; psi.StandardErrorEncoding = encoding; }

            using (Process p = new Process())
            {
                p.StartInfo = psi;
                DataReceivedEventHandler handler = delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    string line = e.Data.Replace("\0", "");
                    lock (sb) sb.AppendLine(line);
                    if (onLine != null)
                    {
                        try { onLine(line); } catch { }
                    }
                };
                p.OutputDataReceived += handler;
                p.ErrorDataReceived += handler;
                try { p.Start(); }
                catch (Exception ex)
                {
                    result.Started = false;
                    result.ExitCode = -1;
                    result.Output = ex.Message;
                    return result;
                }
                result.Started = true;
                try { p.StandardInput.Close(); } catch { }
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();

                int waited = 0;
                while (!p.WaitForExit(200))
                {
                    waited += 200;
                    if (ct.IsCancellationRequested || (timeoutMs > 0 && waited >= timeoutMs))
                    {
                        result.TimedOut = true;
                        try { p.Kill(); } catch { }
                        break;
                    }
                }
                if (!result.TimedOut)
                {
                    p.WaitForExit(); // flush async readers
                    result.ExitCode = p.ExitCode;
                }
                else result.ExitCode = -1;
            }
            lock (sb) result.Output = sb.ToString();
            return result;
        }

        public static ProcessResult Run(string exe, string args, int timeoutMs)
        {
            return Run(exe, args, timeoutMs, null, null, CancellationToken.None);
        }

        public static bool IsProcessRunning(params string[] processNames)
        {
            if (processNames == null) return false;
            foreach (string n in processNames)
            {
                try
                {
                    Process[] ps = Process.GetProcessesByName(n);
                    bool any = ps.Length > 0;
                    foreach (Process p in ps) p.Dispose();
                    if (any) return true;
                }
                catch { }
            }
            return false;
        }

        /// <summary>Opens a document, URL or settings URI with the shell.</summary>
        public static bool ShellOpen(string target, string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(target, args ?? "");
                psi.UseShellExecute = true;
                Process.Start(psi);
                return true;
            }
            catch { return false; }
        }
    }
}
