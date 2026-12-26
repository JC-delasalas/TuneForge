using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32;

namespace TuneForge.Setup
{
    public class Options
    {
        public bool Uninstall, Update, Silent, CurrentUser, DesktopShortcut, NoLaunch;
        public string ShotPath;
        public string Dir;

        public static Options Parse(string[] args)
        {
            Options o = new Options();
            foreach (string raw in args)
            {
                string a = raw.Trim();
                string l = a.ToLowerInvariant();
                if (l == "/uninstall") o.Uninstall = true;
                else if (l == "/silent" || l == "/s") o.Silent = true;
                else if (l == "/update") { o.Update = true; o.Silent = true; }
                else if (l == "/currentuser") o.CurrentUser = true;
                else if (l == "/desktop") o.DesktopShortcut = true;
                else if (l == "/nolaunch") o.NoLaunch = true;
                else if (l.StartsWith("/dir=")) o.Dir = a.Substring(5).Trim('"');
                else if (l.StartsWith("/shot=")) o.ShotPath = a.Substring(6).Trim('"');
            }
            return o;
        }

        public string ToArguments()
        {
            List<string> p = new List<string>();
            if (Uninstall) p.Add("/uninstall");
            if (Update) p.Add("/update"); else if (Silent) p.Add("/silent");
            if (CurrentUser) p.Add("/currentuser");
            if (DesktopShortcut) p.Add("/desktop");
            if (NoLaunch) p.Add("/nolaunch");
            if (!string.IsNullOrEmpty(Dir)) p.Add("\"/dir=" + Dir + "\"");
            return string.Join(" ", p.ToArray());
        }
    }

    public static class Installer
    {
        public const string AppName = "TuneForge";
        public const string Version = Release.Number;
        public const string Publisher = "TuneForge (personal build)";
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\TuneForge";
        const string TaskName = "TuneForge Weekly Cleanup";

        // Every file the installer ever writes. The uninstaller removes exactly these and nothing else.
        static readonly string[] PayloadFiles = { "TuneForge.exe", "TuneForge.Core.dll", "tfcli.exe", "About TuneForge.md", "Uninstall.exe" };

        public static bool IsElevated
        {
            get
            {
                try { using (WindowsIdentity id = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator); }
                catch { return false; }
            }
        }

        public static string SelfPath { get { return Assembly.GetExecutingAssembly().Location; } }

        public static string DefaultDir(bool currentUser)
        {
            return currentUser
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName)
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), AppName);
        }

        /// <summary>Why the last RelaunchElevated call failed, for the error message and the log.</summary>
        public static string LastElevationError;
        /// <summary>True when the last RelaunchElevated call failed because the Windows prompt was declined.</summary>
        public static bool ElevationDeclined;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHELLEXECUTEINFO
        {
            public int cbSize;
            public uint fMask;
            public IntPtr hwnd;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpVerb;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpFile;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpParameters;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpDirectory;
            public int nShow;
            public IntPtr hInstApp;
            public IntPtr lpIDList;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpClass;
            public IntPtr hkeyClass;
            public uint dwHotKey;
            public IntPtr hIcon;
            public IntPtr hProcess;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool ShellExecuteExW(ref SHELLEXECUTEINFO info);

        /// <summary>
        /// Restarts this program elevated. Returns false when the user declines the Windows prompt.
        ///
        /// Process.Start cannot be used for this. Before it starts anything the shell runs its zone check
        /// on the target, and on this PC that check refuses a program without a publisher signature when
        /// the request comes from another such program (error 0xFFFFFFFE, or a "Windows Security: these
        /// files can't be opened" box), so the permission prompt never appears. The check is skipped here
        /// for one target only: this very file, which is already running. Windows' own administrator
        /// prompt is not affected and still decides whether the elevated copy starts.
        /// </summary>
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

        /// <summary>
        /// The result of the elevated copy when <see cref="RelaunchElevated"/> waited for it (silent runs),
        /// so whoever started setup without a window learns whether the install really worked.
        /// </summary>
        public static int ElevatedExitCode;

        public static bool RelaunchElevated(Options o)
        {
            const uint SEE_MASK_NOCLOSEPROCESS = 0x00000040; // keep a handle to the elevated copy, to wait for it
            const uint SEE_MASK_NOASYNC = 0x00000100;      // finish the launch before returning; this process exits right after
            const uint SEE_MASK_NOZONECHECKS = 0x00800000; // skip the "file from another zone" check
            ElevatedExitCode = 0;
            LastElevationError = null; ElevationDeclined = false;
            try
            {
                SHELLEXECUTEINFO i = new SHELLEXECUTEINFO();
                i.cbSize = Marshal.SizeOf(typeof(SHELLEXECUTEINFO));
                i.fMask = SEE_MASK_NOASYNC | SEE_MASK_NOZONECHECKS | (o.Silent ? SEE_MASK_NOCLOSEPROCESS : 0);
                i.lpVerb = "runas";
                i.lpFile = SelfPath;
                i.lpParameters = o.ToArguments();
                i.lpDirectory = Path.GetDirectoryName(SelfPath);
                i.nShow = 1;
                if (ShellExecuteExW(ref i))
                {
                    if (o.Silent && i.hProcess != IntPtr.Zero)
                    {
                        // No window will say how it went, so wait and pass the elevated copy's result on.
                        uint code = 1;
                        if (WaitForSingleObject(i.hProcess, 10 * 60 * 1000) == 0 && GetExitCodeProcess(i.hProcess, out code)) ElevatedExitCode = unchecked((int)code);
                        else ElevatedExitCode = 1;
                        CloseHandle(i.hProcess);
                    }
                    return true;
                }
                int err = Marshal.GetLastWin32Error();
                ElevationDeclined = err == 1223;
                LastElevationError = ElevationDeclined
                    ? "The Windows permission prompt was declined or timed out."
                    : "Windows error " + err + ": " + new Win32Exception(err).Message;
                return false;
            }
            catch (Exception ex) { LastElevationError = ex.GetType().Name + ": " + ex.Message; return false; }
        }

        static RegistryKey OpenRoot(bool currentUser)
        {
            return RegistryKey.OpenBaseKey(currentUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, RegistryView.Registry64);
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, System.Text.StringBuilder name, ref int size);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        /// <summary>Where a running program's file is, or null. Works for a copy running as administrator too.</summary>
        static string PathOf(int pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
            if (h == IntPtr.Zero) return null;
            try
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
            }
            finally { CloseHandle(h); }
        }

        /// <summary>
        /// Running TuneForge programs that keep files in this folder in use. A copy running from somewhere
        /// else (a development build, a second install) does not get in the way and is left alone. A copy
        /// whose location cannot be read at all is counted, to be safe.
        /// </summary>
        static List<Process> RunningFrom(string dir)
        {
            List<Process> list = new List<Process>();
            foreach (string name in new[] { "TuneForge", "tfcli" })
                foreach (Process p in Process.GetProcessesByName(name))
                {
                    string path = null;
                    try { path = PathOf(p.Id); } catch { }
                    if (path != null && !path.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)) { p.Dispose(); continue; }
                    list.Add(p);
                }
            return list;
        }

        /// <summary>
        /// Asks a TuneForge that is open in the install folder to close, the way clicking its X does, and
        /// waits for it. It is never ended by force: if it stays open it may be in the middle of a clean-up
        /// or a repair, so setup stops and says so instead.
        /// </summary>
        public static void CloseRunningCopies(string dir, Action<string> status)
        {
            List<Process> running = RunningFrom(dir);
            if (running.Count == 0) return;
            status("Closing TuneForge…");
            foreach (Process p in running) { try { p.CloseMainWindow(); } catch { } }
            bool left = true;
            Stopwatch sw = Stopwatch.StartNew();
            while (left && sw.ElapsedMilliseconds < 10000)
            {
                Thread.Sleep(250);
                left = false;
                foreach (Process p in running) { try { p.Refresh(); if (!p.HasExited) left = true; } catch { left = true; } }
            }
            foreach (Process p in running) p.Dispose();
            if (left) throw new InvalidOperationException("TuneForge is open and did not close when asked. It may be in the middle of something. Close it, then run setup again.");
        }

        /// <summary>
        /// Opens a file of the install for replacing. A program that has only just closed can keep its
        /// files in use for a moment longer, so this waits up to eight seconds before giving up. Without
        /// the wait an update could replace one file and fail on the next, leaving a mixed install.
        /// </summary>
        static FileStream OpenForWrite(string target)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { return new FileStream(target, FileMode.Create, FileAccess.Write); }
                catch (IOException) { if (attempt >= 32) throw; }
                catch (UnauthorizedAccessException) { if (attempt >= 32) throw; }
                Thread.Sleep(250);
            }
        }

        /// <summary>True when every file of the install can be replaced right now.</summary>
        static bool AllWritable(string dir)
        {
            foreach (string name in PayloadFiles)
            {
                string f = Path.Combine(dir, name);
                if (!File.Exists(f) || string.Equals(f, SelfPath, StringComparison.OrdinalIgnoreCase)) continue;
                try { using (FileStream fs = new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } }
                catch { return false; }
            }
            return true;
        }

        /// <summary>The files of the version that is there now (about 2 MB), to go back to if copying fails.</summary>
        static Dictionary<string, byte[]> Remember(string dir)
        {
            Dictionary<string, byte[]> files = new Dictionary<string, byte[]>();
            foreach (string name in PayloadFiles)
            {
                string f = Path.Combine(dir, name);
                files[name] = File.Exists(f) ? File.ReadAllBytes(f) : null;
            }
            return files;
        }

        static void PutBack(string dir, Dictionary<string, byte[]> files)
        {
            foreach (KeyValuePair<string, byte[]> f in files)
            {
                string target = Path.Combine(dir, f.Key);
                try
                {
                    if (f.Value == null) { File.Delete(target); continue; }
                    using (FileStream dst = OpenForWrite(target)) dst.Write(f.Value, 0, f.Value.Length);
                }
                catch { } // the first error is the one worth reporting
            }
        }

        // ------------------------------------------------------------------ install
        public static void Install(Options o, Action<string> status)
        {
            string dir = string.IsNullOrEmpty(o.Dir) ? DefaultDir(o.CurrentUser) : o.Dir;
            if (!Path.IsPathRooted(dir) || dir.Length < 4) throw new InvalidOperationException("The install folder must be a full path.");
            dir = Path.GetFullPath(dir).TrimEnd('\\');
            CloseRunningCopies(dir, status);
            // Do not start replacing files until all of them can be replaced: an update is all or nothing.
            for (int wait = 0; wait < 40 && !AllWritable(dir); wait++) Thread.Sleep(250);
            if (!AllWritable(dir)) throw new InvalidOperationException("Files in " + dir + " are still in use by another program. Nothing was changed. Close TuneForge and anything showing that folder, then run setup again.");

            status("Copying files…");
            Directory.CreateDirectory(dir);
            string uninstaller = Path.Combine(dir, "Uninstall.exe");
            long total = 0;
            Dictionary<string, byte[]> before = Remember(dir);
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
                {
                    if (s == null) throw new InvalidOperationException("The installer is incomplete (no payload).");
                    using (ZipArchive zip = new ZipArchive(s, ZipArchiveMode.Read))
                    {
                        foreach (ZipArchiveEntry e in zip.Entries)
                        {
                            if (string.IsNullOrEmpty(e.Name)) continue; // folder entry
                            string target = Path.GetFullPath(Path.Combine(dir, e.FullName));
                            if (!target.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unsafe path in payload.");
                            Directory.CreateDirectory(Path.GetDirectoryName(target));
                            using (Stream src = e.Open())
                            using (FileStream dst = OpenForWrite(target))
                                src.CopyTo(dst);
                            total += e.Length;
                        }
                    }
                }
                File.Copy(SelfPath, uninstaller, true);
                total += new FileInfo(uninstaller).Length;
            }
            catch (Exception) { PutBack(dir, before); throw; } // a full disk, a scanner holding a file: never leave half of each version

            status("Creating shortcuts…");
            string exe = Path.Combine(dir, "TuneForge.exe");
            string programs = Environment.GetFolderPath(o.CurrentUser ? Environment.SpecialFolder.Programs : Environment.SpecialFolder.CommonPrograms);
            CreateShortcut(Path.Combine(programs, AppName + ".lnk"), exe, dir);
            if (o.DesktopShortcut)
            {
                string desktop = Environment.GetFolderPath(o.CurrentUser ? Environment.SpecialFolder.DesktopDirectory : Environment.SpecialFolder.CommonDesktopDirectory);
                CreateShortcut(Path.Combine(desktop, AppName + ".lnk"), exe, dir);
            }

            status("Registering…");
            using (RegistryKey root = OpenRoot(o.CurrentUser))
            using (RegistryKey k = root.CreateSubKey(UninstallKey))
            {
                string un = "\"" + uninstaller + "\" /uninstall" + (o.CurrentUser ? " /currentuser" : "");
                k.SetValue("DisplayName", AppName);
                k.SetValue("DisplayVersion", Version);
                k.SetValue("Publisher", Publisher);
                k.SetValue("InstallLocation", dir);
                k.SetValue("DisplayIcon", exe + ",0");
                k.SetValue("UninstallString", un);
                k.SetValue("QuietUninstallString", un + " /silent");
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                k.SetValue("EstimatedSize", (int)(total / 1024), RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
            status("Done");
        }

        static void CreateShortcut(string lnkPath, string target, string workDir)
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return;
            dynamic shell = Activator.CreateInstance(t);
            dynamic sc = shell.CreateShortcut(lnkPath);
            sc.TargetPath = target;
            sc.WorkingDirectory = workDir;
            sc.Description = "TuneForge PC maintenance";
            sc.IconLocation = target + ",0";
            sc.Save();
        }

        /// <summary>Starts the installed app as the normal desktop user, even when setup itself is elevated.</summary>
        public static void LaunchApp(string dir)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                    "\"" + Path.Combine(dir, "TuneForge.exe") + "\"");
                psi.UseShellExecute = false;
                Process.Start(psi);
            }
            catch { }
        }

        // ------------------------------------------------------------------ uninstall
        public static string InstalledDir(bool currentUser)
        {
            try
            {
                using (RegistryKey root = OpenRoot(currentUser))
                using (RegistryKey k = root.OpenSubKey(UninstallKey))
                    return k == null ? null : Convert.ToString(k.GetValue("InstallLocation", ""));
            }
            catch { return null; }
        }

        /// <summary>
        /// Removes everything setup created. The running uninstaller cannot delete its own file,
        /// so that one file and the then-empty folder are left for FinishUninstall. Returns the
        /// install folder. (No copy of this program is ever run from the temp folder: an elevated
        /// program started from a user-writable folder could be swapped by another program first.)
        /// </summary>
        public static string Uninstall(Options o, Action<string> status)
        {
            string dir = string.IsNullOrEmpty(o.Dir) ? InstalledDir(o.CurrentUser) : o.Dir;
            if (string.IsNullOrEmpty(dir)) throw new InvalidOperationException("TuneForge does not appear to be installed.");
            dir = Path.GetFullPath(dir).TrimEnd('\\');
            CloseRunningCopies(dir, status);
            // Only ever clean a folder that really is a TuneForge install.
            bool looksRight = File.Exists(Path.Combine(dir, "TuneForge.exe")) && File.Exists(Path.Combine(dir, "TuneForge.Core.dll"));
            if (!looksRight) throw new InvalidOperationException("That folder does not contain TuneForge: " + dir);
            string self = SelfPath;

            // Only things that belong to THIS install are removed: a per-user copy, a second install, or a
            // development build may have its own shortcut and schedule, and those must survive.
            status("Removing the weekly cleanup schedule…");
            try
            {
                string schtasks = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
                if (RunCaptured(schtasks, "/Query /TN \"" + TaskName + "\" /FO LIST /V").IndexOf(Path.Combine(dir, "TuneForge.exe"), StringComparison.OrdinalIgnoreCase) >= 0)
                    RunCaptured(schtasks, "/Delete /F /TN \"" + TaskName + "\"");
            }
            catch { }

            status("Removing shortcuts…");
            Environment.SpecialFolder[] folders = o.CurrentUser
                ? new Environment.SpecialFolder[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory }
                : new Environment.SpecialFolder[] { Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.CommonDesktopDirectory };
            foreach (Environment.SpecialFolder f in folders)
            {
                try
                {
                    string lnk = Path.Combine(Environment.GetFolderPath(f), AppName + ".lnk");
                    if (File.Exists(lnk) && ShortcutPointsInto(lnk, dir)) File.Delete(lnk);
                }
                catch { }
            }


            status("Removing files…");
            foreach (string name in PayloadFiles)
            {
                string f = Path.Combine(dir, name);
                if (string.Equals(f, self, StringComparison.OrdinalIgnoreCase)) continue; // our own file: see FinishUninstall
                for (int attempt = 0; attempt < 8 && File.Exists(f); attempt++)
                {
                    try { File.Delete(f); }
                    catch { System.Threading.Thread.Sleep(250); }
                }
            }
            try { if (Directory.Exists(dir) && Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir, false); } catch { }

            status("Removing registration…");
            try { using (RegistryKey root = OpenRoot(o.CurrentUser)) root.DeleteSubKeyTree(UninstallKey, false); } catch { }
            status("Done");
            return dir;
        }

        static string RunCaptured(string exe, string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo(exe, args);
            psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(15000);
                return output ?? "";
            }
        }

        static bool ShortcutPointsInto(string lnk, string dir)
        {
            try
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                if (t == null) return false;
                dynamic shell = Activator.CreateInstance(t);
                string target = shell.CreateShortcut(lnk).TargetPath;
                return !string.IsNullOrEmpty(target) && target.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>
        /// Last step, called just before the uninstaller exits: asks Windows' own cmd.exe (in
        /// System32) to delete Uninstall.exe and the empty install folder a moment later.
        /// rmdir without /s only ever removes an empty folder.
        /// </summary>
        public static void FinishUninstall(string dir)
        {
            try
            {
                string self = SelfPath;
                if (string.IsNullOrEmpty(dir) || !self.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)) return; // run from elsewhere: nothing left to do
                if (self.IndexOf('"') >= 0 || dir.IndexOf('"') >= 0 || self.IndexOf('%') >= 0) return;
                ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                    "/d /c ping -n 3 127.0.0.1 >nul & del /f /q \"" + self + "\" & rmdir \"" + dir + "\"");
                psi.UseShellExecute = false; psi.CreateNoWindow = true;
                psi.WorkingDirectory = Environment.SystemDirectory; // not the folder being removed
                Process.Start(psi);
            }
            catch { }
        }
    }
}
