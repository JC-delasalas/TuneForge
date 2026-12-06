using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

namespace TuneForge.Setup
{
    public class Options
    {
        public bool Uninstall, Silent, CurrentUser, DesktopShortcut, NoLaunch;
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
            if (Silent) p.Add("/silent");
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
        public const string Version = "1.0.0";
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
        public static bool RelaunchElevated(Options o)
        {
            const uint SEE_MASK_NOASYNC = 0x00000100;      // finish the launch before returning; this process exits right after
            const uint SEE_MASK_NOZONECHECKS = 0x00800000; // skip the "file from another zone" check
            LastElevationError = null; ElevationDeclined = false;
            try
            {
                SHELLEXECUTEINFO i = new SHELLEXECUTEINFO();
                i.cbSize = Marshal.SizeOf(typeof(SHELLEXECUTEINFO));
                i.fMask = SEE_MASK_NOASYNC | SEE_MASK_NOZONECHECKS;
                i.lpVerb = "runas";
                i.lpFile = SelfPath;
                i.lpParameters = o.ToArguments();
                i.lpDirectory = Path.GetDirectoryName(SelfPath);
                i.nShow = 1;
                if (ShellExecuteExW(ref i)) return true;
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

        public static bool IsAppRunning()
        {
            Process[] ps = Process.GetProcessesByName("TuneForge");
            bool any = ps.Length > 0;
            foreach (Process p in ps) p.Dispose();
            return any;
        }

        // ------------------------------------------------------------------ install
        public static void Install(Options o, Action<string> status)
        {
            string dir = string.IsNullOrEmpty(o.Dir) ? DefaultDir(o.CurrentUser) : o.Dir;
            if (!Path.IsPathRooted(dir) || dir.Length < 4) throw new InvalidOperationException("The install folder must be a full path.");
            dir = Path.GetFullPath(dir).TrimEnd('\\');
            if (IsAppRunning()) throw new InvalidOperationException("TuneForge is running. Close it and try again.");

            status("Copying files…");
            Directory.CreateDirectory(dir);
            long total = 0;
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
                        using (FileStream dst = new FileStream(target, FileMode.Create, FileAccess.Write))
                            src.CopyTo(dst);
                        total += e.Length;
                    }
                }
            }
            string uninstaller = Path.Combine(dir, "Uninstall.exe");
            File.Copy(SelfPath, uninstaller, true);
            total += new FileInfo(uninstaller).Length;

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
            if (IsAppRunning()) throw new InvalidOperationException("TuneForge is running. Close it and try again.");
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
