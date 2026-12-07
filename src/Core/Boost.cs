using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace TuneForge.Core
{
    // =====================================================================================
    // Power mode
    // =====================================================================================

    /// <summary>
    /// The Windows 11 "Power mode" setting (Settings > System > Power). Modern laptops only have the
    /// Balanced plan; this setting is what actually moves the CPU between saving power and full speed.
    /// Windows keeps one value for "plugged in" and one for "on battery"; the calls below read and
    /// change the one for the power source in use right now.
    /// </summary>
    public static class PowerMode
    {
        public static readonly Guid BestEfficiency = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a");
        public static readonly Guid Balanced = Guid.Empty;
        public static readonly Guid BestPerformance = new Guid("ded574b5-45a0-4f42-8737-46345c09c238");

        [DllImport("powrprof.dll")]
        static extern uint PowerGetActualOverlayScheme(out Guid mode);

        [DllImport("powrprof.dll")]
        static extern uint PowerSetActiveOverlayScheme(Guid mode);

        [DllImport("powrprof.dll")]
        static extern uint PowerGetEffectiveOverlayScheme(out Guid mode);

        [StructLayout(LayoutKind.Sequential)]
        struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
            public int BatteryLifeTime, BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll")]
        static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

        public static bool IsKnown(Guid mode)
        {
            return mode == BestEfficiency || mode == Balanced || mode == BestPerformance;
        }

        public static string Name(Guid mode)
        {
            if (mode == BestPerformance) return "Best performance";
            if (mode == BestEfficiency) return "Best power efficiency";
            if (mode == Balanced) return "Balanced";
            return "Custom";
        }

        /// <summary>Reads the power mode. False on Windows versions that do not have the setting.</summary>
        public static bool TryGet(out Guid mode)
        {
            mode = Guid.Empty;
            try { return PowerGetActualOverlayScheme(out mode) == 0; }
            catch { return false; }
        }

        /// <summary>Sets the power mode. Only the three modes Windows itself offers are accepted.</summary>
        public static bool Set(Guid mode)
        {
            if (!IsKnown(mode)) return false;
            try { return PowerSetActiveOverlayScheme(mode) == 0; }
            catch { return false; }
        }

        /// <summary>
        /// The mode Windows is really running in. It can differ from the setting: energy saver forces
        /// its own, and on some laptops the manufacturer's performance software (through Intel Dynamic
        /// Tuning, for example) keeps the PC in one mode whatever the setting says.
        /// </summary>
        public static bool TryGetEffective(out Guid mode)
        {
            mode = Guid.Empty;
            try { return PowerGetEffectiveOverlayScheme(out mode) == 0; }
            catch { return false; }
        }

        /// <summary>
        /// Waits a moment for Windows to report the given mode as the one in effect. True when it is,
        /// or when this Windows cannot tell; false when Windows keeps running in another mode.
        /// </summary>
        public static bool WaitUntilInEffect(Guid wanted, int waitMs, out Guid effective)
        {
            effective = wanted;
            Stopwatch sw = Stopwatch.StartNew();
            while (true)
            {
                if (!TryGetEffective(out effective)) { effective = wanted; return true; }
                if (effective == wanted) return true;
                if (sw.ElapsedMilliseconds >= waitMs) return false;
                Thread.Sleep(200);
            }
        }

        public static bool OnBattery
        {
            get
            {
                try { SYSTEM_POWER_STATUS s; return GetSystemPowerStatus(out s) && s.ACLineStatus == 0; }
                catch { return false; }
            }
        }
    }

    // =====================================================================================
    // Background apps
    // =====================================================================================

    /// <summary>One running program (every process started from the same file counts as one app).</summary>
    public class RunningApp
    {
        public string Path { get; set; }
        public string Name { get; set; }
        public string ProcessName { get; set; }
        public int Processes { get; set; }
        public long MemoryBytes { get; set; }
        public double CpuPercent { get; set; }
        public bool HasWindow { get; set; }
        /// <summary>A caution to show next to the app, or null.</summary>
        public string Note { get; set; }
    }

    public enum CloseOutcome { Closed, StillOpen, NotRunning, Failed }

    public class CloseResult
    {
        public CloseOutcome Outcome { get; set; }
        public string Path { get; set; }
        public bool HadWindow { get; set; }
        public long FreedBytes { get; set; }
    }

    /// <summary>
    /// Lists and closes the user's own background apps.
    ///
    /// What can never be closed from here: anything in the Windows folder, Windows' own session
    /// processes, security software, TuneForge itself and whatever started it. Everything else is the
    /// user's choice; nothing is ever ticked for them.
    ///
    /// Closing is polite first. An app with a window is asked to close the way clicking its X does, so
    /// it can save or ask about unsaved work; if it still shows a window after a few seconds (usually
    /// that question), it is left alone. Only what has no window left is ended.
    /// </summary>
    public static class BoostApps
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref int size);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        static readonly HashSet<string> NeverClose = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // TuneForge
            "TuneForge", "tfcli", "TuneForgeSetup", "Uninstall",
            // Windows session and shell
            "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "svchost", "fontdrvhost",
            "dwm", "explorer", "sihost", "taskhostw", "ctfmon", "conhost", "OpenConsole", "audiodg", "RuntimeBroker", "dllhost",
            "SearchHost", "StartMenuExperienceHost", "ShellExperienceHost", "TextInputHost", "ApplicationFrameHost",
            "SystemSettings", "LockApp", "Taskmgr", "WUDFHost", "consent",
            // Microsoft Defender and Windows Security
            "MsMpEng", "NisSrv", "MpDefenderCoreService", "SecurityHealthService", "SecurityHealthSystray", "smartscreen"
        };

        /// <summary>The full path of a running process, or null when it cannot be read (another user's or a protected process).</summary>
        public static string PathOf(int pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
            if (h == IntPtr.Zero) return null;
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
            }
            finally { CloseHandle(h); }
        }

        /// <summary>Why a program must not be closed from here, or null when the user may choose to close it.</summary>
        public static string WhyProtected(string path, string processName)
        {
            if (string.IsNullOrEmpty(path) || !System.IO.Path.IsPathRooted(path)) return "its program file cannot be read";
            if (SafePath.IsSameOrUnder(path, Environment.GetFolderPath(Environment.SpecialFolder.Windows))) return "it is part of Windows";
            string name = string.IsNullOrEmpty(processName) ? System.IO.Path.GetFileNameWithoutExtension(path) : processName;
            if (NeverClose.Contains(name) || NeverClose.Contains(System.IO.Path.GetFileNameWithoutExtension(path))) return "Windows, security software or TuneForge needs it";
            return null;
        }

        /// <summary>A caution for apps people often regret closing, or null.</summary>
        public static string Hint(string path)
        {
            string p = (path ?? "").ToLowerInvariant();
            string file = System.IO.Path.GetFileNameWithoutExtension(p);
            string[] launchers = { "steam", "steamwebhelper", "steamservice", "epicgameslauncher", "battle.net", "riotclientservices", "riotclientux",
                                   "galaxyclient", "eadesktop", "origin", "upc", "ubisoftconnect", "launcher", "xboxpcapp", "gamingservices" };
            foreach (string l in launchers) if (file == l) return "Game launcher. Keep it open if your game starts from it.";
            string[] hardware = { "\\nvidia corporation\\", "\\asus\\", "\\armoury", "\\rog ", "\\msi\\", "nahimic", "\\realtek\\", "\\a-volute\\", "\\intel\\", "\\amd\\", "\\logi", "\\razer", "\\corsair", "\\steelseries" };
            foreach (string h in hardware) if (p.Contains(h)) return "Hardware utility. Closing it can switch off fan, lighting, sound or overlay features until it starts again.";
            return null;
        }

        /// <summary>This process and every process above it, so the app never offers to close what started it.</summary>
        static HashSet<int> SelfAndAncestors()
        {
            HashSet<int> set = new HashSet<int>();
            int id;
            using (Process me = Process.GetCurrentProcess()) id = me.Id;
            set.Add(id);
            Dictionary<int, int> parent = new Dictionary<int, int>();
            foreach (Dictionary<string, object> row in Wmi.TryQuery(@"\\.\root\cimv2", "SELECT ProcessId, ParentProcessId FROM Win32_Process"))
                parent[(int)Wmi.Long(row, "ProcessId")] = (int)Wmi.Long(row, "ParentProcessId");
            for (int depth = 0; depth < 32; depth++)
            {
                int p;
                if (!parent.TryGetValue(id, out p) || p <= 4 || !set.Add(p)) break;
                id = p;
            }
            return set;
        }

        /// <summary>The program files of those processes: an app that started TuneForge is protected as a whole, not just the one process.</summary>
        static HashSet<string> PathsOf(HashSet<int> ids)
        {
            HashSet<string> paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (int id in ids)
            {
                string p = PathOf(id);
                if (p != null) paths.Add(p);
            }
            return paths;
        }

        static int CurrentSession()
        {
            using (Process me = Process.GetCurrentProcess()) return me.SessionId;
        }

        static string FriendlyName(string path)
        {
            try
            {
                FileVersionInfo v = FileVersionInfo.GetVersionInfo(path);
                string d = (v.FileDescription ?? "").Trim();
                if (d.Length == 0) d = (v.ProductName ?? "").Trim();
                if (d.Length > 0 && d.Length <= 80) return d;
            }
            catch { }
            return System.IO.Path.GetFileNameWithoutExtension(path);
        }

        class Sample
        {
            public Process P;
            public string Path;
            public long Memory;
            public bool Window;
            public TimeSpan Cpu, At;
            public bool CpuOk;
        }

        /// <summary>Apps of the signed-in user that may be closed, largest memory use first. Takes about a second (it measures CPU use).</summary>
        public static List<RunningApp> List()
        {
            int session = CurrentSession();
            HashSet<int> mine = SelfAndAncestors();
            HashSet<string> minePaths = PathsOf(mine);
            List<Sample> samples = new List<Sample>();
            Stopwatch clock = Stopwatch.StartNew();
            foreach (Process p in Process.GetProcesses())
            {
                bool keep = false;
                try
                {
                    if (p.SessionId == session && !mine.Contains(p.Id))
                    {
                        string path = PathOf(p.Id);
                        if (WhyProtected(path, p.ProcessName) == null && !minePaths.Contains(path))
                        {
                            Sample s = new Sample();
                            s.P = p; s.Path = path; s.Memory = p.PrivateMemorySize64; s.Window = p.MainWindowHandle != IntPtr.Zero;
                            try { s.Cpu = p.TotalProcessorTime; s.At = clock.Elapsed; s.CpuOk = true; } catch { }
                            samples.Add(s);
                            keep = true;
                        }
                    }
                }
                catch { }
                if (!keep) p.Dispose();
            }

            Thread.Sleep(600);
            Dictionary<string, RunningApp> groups = new Dictionary<string, RunningApp>(StringComparer.OrdinalIgnoreCase);
            foreach (Sample s in samples)
            {
                double cpu = 0;
                try
                {
                    if (s.CpuOk)
                    {
                        s.P.Refresh();
                        double used = (s.P.TotalProcessorTime - s.Cpu).TotalMilliseconds, wall = (clock.Elapsed - s.At).TotalMilliseconds;
                        if (wall > 50) cpu = Math.Max(0, 100.0 * used / wall / Environment.ProcessorCount);
                    }
                }
                catch { }
                RunningApp a;
                if (!groups.TryGetValue(s.Path, out a))
                {
                    a = new RunningApp();
                    a.Path = s.Path; a.ProcessName = System.IO.Path.GetFileNameWithoutExtension(s.Path); a.Name = FriendlyName(s.Path); a.Note = Hint(s.Path);
                    groups[s.Path] = a;
                }
                a.Processes++; a.MemoryBytes += s.Memory; a.CpuPercent += cpu;
                if (s.Window) a.HasWindow = true;
                s.P.Dispose();
            }
            List<RunningApp> list = new List<RunningApp>(groups.Values);
            list.Sort(delegate(RunningApp x, RunningApp y) { return y.MemoryBytes.CompareTo(x.MemoryBytes); });
            return list;
        }

        /// <summary>The processes running from this exact file that may be closed. Checked again at the moment of use, never from an older list.</summary>
        static List<Process> Matching(string exePath, int session, HashSet<int> mine)
        {
            List<Process> list = new List<Process>();
            foreach (Process p in Process.GetProcessesByName(System.IO.Path.GetFileNameWithoutExtension(exePath)))
            {
                bool keep = false;
                try
                {
                    if (p.SessionId == session && !mine.Contains(p.Id))
                    {
                        string path = PathOf(p.Id);
                        if (path != null && string.Equals(path, exePath, StringComparison.OrdinalIgnoreCase) && WhyProtected(path, p.ProcessName) == null)
                        {
                            list.Add(p);
                            keep = true;
                        }
                    }
                }
                catch { }
                if (!keep) p.Dispose();
            }
            return list;
        }

        static void DisposeAll(List<Process> list) { foreach (Process p in list) { try { p.Dispose(); } catch { } } }

        /// <summary>Closes one app. See the class comment for what "close" means here.</summary>
        public static CloseResult Close(string exePath, int waitMs)
        {
            CloseResult r = new CloseResult();
            r.Path = exePath;
            r.Outcome = CloseOutcome.Failed;
            if (WhyProtected(exePath, null) != null) return r;

            int session = CurrentSession();
            HashSet<int> mine = SelfAndAncestors();
            if (PathsOf(mine).Contains(exePath)) return r; // the app that started TuneForge
            List<Process> procs = Matching(exePath, session, mine);
            if (procs.Count == 0) { r.Outcome = CloseOutcome.NotRunning; return r; }

            // Ask every window to close, the same as clicking its X.
            Dictionary<int, IntPtr> asked = new Dictionary<int, IntPtr>();
            foreach (Process p in procs)
            {
                try
                {
                    r.FreedBytes += p.PrivateMemorySize64;
                    IntPtr w = p.MainWindowHandle;
                    if (w != IntPtr.Zero) { r.HadWindow = true; asked[p.Id] = w; p.CloseMainWindow(); }
                }
                catch { }
            }

            if (r.HadWindow)
            {
                bool windowLeft = true;
                Stopwatch sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < waitMs)
                {
                    Thread.Sleep(200);
                    windowLeft = false;
                    bool alive = false;
                    foreach (Process p in procs)
                    {
                        try
                        {
                            p.Refresh();
                            if (p.HasExited) continue;
                            alive = true;
                            IntPtr w = p.MainWindowHandle;
                            if (w == IntPtr.Zero) continue;
                            windowLeft = true;
                            // A different window than the one already asked (the app had several): ask that one too.
                            IntPtr before;
                            if (!asked.TryGetValue(p.Id, out before) || before != w) { asked[p.Id] = w; p.CloseMainWindow(); }
                        }
                        catch { }
                    }
                    if (!alive || !windowLeft) break;
                }
                if (windowLeft)
                {
                    // Still showing a window: most likely asking about unsaved work. Leave it to the user.
                    DisposeAll(procs);
                    r.Outcome = CloseOutcome.StillOpen;
                    r.FreedBytes = 0;
                    return r;
                }
                // Windows are gone; give the app a moment to finish shutting down by itself.
                Stopwatch grace = Stopwatch.StartNew();
                while (grace.ElapsedMilliseconds < 1500)
                {
                    bool alive = false;
                    foreach (Process p in procs) { try { p.Refresh(); if (!p.HasExited) alive = true; } catch { } }
                    if (!alive) break;
                    Thread.Sleep(150);
                }
            }
            DisposeAll(procs);

            // Whatever is left has no window (helpers, tray icons, background copies): end it.
            int failed = 0;
            List<Process> rest = Matching(exePath, session, mine);
            foreach (Process p in rest)
            {
                try { p.Kill(); p.WaitForExit(3000); }
                catch { try { if (!p.HasExited) failed++; } catch { failed++; } }
            }
            DisposeAll(rest);
            r.Outcome = failed == 0 ? CloseOutcome.Closed : CloseOutcome.Failed;
            if (failed > 0) r.FreedBytes = 0;
            return r;
        }
    }

    // =====================================================================================
    // Background services
    // =====================================================================================

    public class BoostService
    {
        public string Name { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public bool DefaultOn { get; set; }
        public bool Exists { get; set; }
        public bool Running { get; set; }
    }

    /// <summary>
    /// The short, fixed list of Windows services a boost may pause. A service is only ever stopped and
    /// later started again; its start type is never changed, so a restart of the PC also brings it back.
    /// </summary>
    public static class BoostServices
    {
        static readonly string[][] Catalog =
        {
            new[] { "WSearch", "Windows Search indexing", "Stops indexing files in the background. Search keeps working; new files show up in results after the boost.", "1" },
            new[] { "SysMain", "SysMain (app preloading)", "Stops Windows loading apps into memory ahead of time. Small effect on an SSD.", "1" },
            new[] { "DoSvc", "Delivery Optimization", "Stops Windows and Store updates downloading and uploading while you play online.", "1" },
            new[] { "BITS", "Background transfers", "Pauses background downloads such as Windows Update. They continue afterwards.", "1" },
            new[] { "DiagTrack", "Diagnostics and telemetry", "Stops the background diagnostics service.", "1" },
            new[] { "Spooler", "Print Spooler", "Only pause this if you will not print during the boost.", "0" }
        };

        public static bool IsAllowed(string name)
        {
            foreach (string[] c in Catalog) if (string.Equals(c[0], name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static List<BoostService> List()
        {
            List<BoostService> list = new List<BoostService>();
            foreach (string[] c in Catalog)
            {
                BoostService s = new BoostService();
                s.Name = c[0]; s.Title = c[1]; s.Description = c[2]; s.DefaultOn = c[3] == "1";
                try
                {
                    using (ServiceController sc = new ServiceController(c[0]))
                    {
                        s.Running = sc.Status == ServiceControllerStatus.Running;
                        s.Exists = true;
                    }
                }
                catch { s.Exists = false; }
                list.Add(s);
            }
            return list;
        }

        /// <summary>Stops a running service from the list. Refuses when another running service depends on it.</summary>
        public static bool Stop(string name, out string error)
        {
            error = null;
            if (!IsAllowed(name)) { error = "Not a service TuneForge pauses."; return false; }
            if (!Elevation.IsElevated) { error = "Pausing services needs administrator rights."; return false; }
            try
            {
                using (ServiceController sc = new ServiceController(name))
                {
                    if (sc.Status != ServiceControllerStatus.Running) { error = "It is not running."; return false; }
                    // The dependents must stay usable until Stop() has run: Stop() walks this same
                    // cached list again, and a disposed entry makes it throw. Found by the
                    // administrator test on 2026-12-08.
                    ServiceController[] dependents = sc.DependentServices;
                    try
                    {
                        foreach (ServiceController dep in dependents)
                        {
                            if (dep.Status != ServiceControllerStatus.Stopped)
                            {
                                error = "The service " + dep.ServiceName + " depends on it and is running.";
                                return false;
                            }
                        }
                        sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
                        return true;
                    }
                    finally
                    {
                        foreach (ServiceController dep in dependents) dep.Dispose();
                    }
                }
            }
            catch (Exception ex) { error = ex.InnerException != null ? ex.InnerException.Message : ex.Message; return false; }
        }

        public static bool Start(string name, out string error)
        {
            error = null;
            if (!IsAllowed(name)) { error = "Not a service TuneForge pauses."; return false; }
            if (!Elevation.IsElevated) { error = "Starting services needs administrator rights."; return false; }
            try
            {
                using (ServiceController sc = new ServiceController(name))
                {
                    if (sc.Status == ServiceControllerStatus.Running || sc.Status == ServiceControllerStatus.StartPending) return true;
                    sc.Start();
                    sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20));
                    return true;
                }
            }
            catch (Exception ex) { error = ex.InnerException != null ? ex.InnerException.Message : ex.Message; return false; }
        }
    }

    // =====================================================================================
    // Windows gaming settings
    // =====================================================================================

    public class GpuPreference
    {
        /// <summary>The registry value name: a program's full path (or a Store app's identifier).</summary>
        public string Target { get; set; }
        public string Name { get; set; }
        /// <summary>0 = let Windows decide, 1 = power saving, 2 = high performance.</summary>
        public int Preference { get; set; }
        public bool IsFile { get; set; }
    }

    /// <summary>
    /// The gaming switches Windows itself has in Settings > Gaming and Settings > Display > Graphics.
    /// Each one writes exactly the value the Settings app writes, in the signed-in user's own registry.
    /// </summary>
    public static class GameSettings
    {
        const string GameBarKey = @"Software\Microsoft\GameBar";
        const string DvrKey = @"Software\Microsoft\Windows\CurrentVersion\GameDVR";
        const string ConfigStoreKey = @"System\GameConfigStore";
        const string DefaultGpuKey = @"Software\Microsoft\DirectX\UserGpuPreferences";

        /// <summary>Set by the self-tests so they use a throw-away key.</summary>
        public static string GpuKeyOverride;
        static string GpuKey { get { return GpuKeyOverride ?? DefaultGpuKey; } }

        static int ReadDword(string key, string name, int fallback)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key))
                {
                    if (k == null) return fallback;
                    object v = k.GetValue(name);
                    return v is int ? (int)v : fallback;
                }
            }
            catch { return fallback; }
        }

        static bool WriteDword(string key, string name, int value)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(key))
                {
                    k.SetValue(name, value, RegistryValueKind.DWord);
                    return true;
                }
            }
            catch { return false; }
        }

        /// <summary>Windows Game Mode: gives the game priority and holds back updates and notifications while it runs. On unless turned off.</summary>
        public static bool GameMode { get { return ReadDword(GameBarKey, "AutoGameModeEnabled", 1) != 0; } }

        public static bool SetGameMode(bool on)
        {
            bool ok = WriteDword(GameBarKey, "AutoGameModeEnabled", on ? 1 : 0);
            if (ok) History.Add("Boost", "Windows Game Mode turned " + (on ? "on" : "off"));
            return ok;
        }

        /// <summary>"Record what happened": Windows keeps recording the last seconds of every game in the background. Off unless turned on.</summary>
        public static bool BackgroundRecording { get { return ReadDword(DvrKey, "HistoricalCaptureEnabled", 0) != 0; } }

        public static bool SetBackgroundRecording(bool on)
        {
            bool ok = WriteDword(DvrKey, "HistoricalCaptureEnabled", on ? 1 : 0);
            if (ok) History.Add("Boost", "Background game recording turned " + (on ? "on" : "off"));
            return ok;
        }

        /// <summary>Game capture through the Xbox Game Bar (Win+Alt+R and screenshots).</summary>
        public static bool GameCapture
        {
            get { return ReadDword(DvrKey, "AppCaptureEnabled", 1) != 0 && ReadDword(ConfigStoreKey, "GameDVR_Enabled", 1) != 0; }
        }

        public static bool SetGameCapture(bool on)
        {
            bool ok = WriteDword(DvrKey, "AppCaptureEnabled", on ? 1 : 0) & WriteDword(ConfigStoreKey, "GameDVR_Enabled", on ? 1 : 0);
            if (ok) History.Add("Boost", "Game Bar capture turned " + (on ? "on" : "off"));
            return ok;
        }

        /// <summary>Hardware-accelerated GPU scheduling. Read only: changing it needs a restart and is done in Windows Settings.</summary>
        public static string GpuScheduling
        {
            get
            {
                try
                {
                    using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers"))
                    {
                        object v = k == null ? null : k.GetValue("HwSchMode");
                        if (v is int) return (int)v == 2 ? "On" : "Off";
                    }
                }
                catch { }
                return "Not set (the graphics driver decides)";
            }
        }

        // ---------------- Graphics card per program ----------------

        /// <summary>Reads the "GpuPreference=N" part of a stored value. 0 when it has none.</summary>
        public static int ParseGpuValue(string value)
        {
            foreach (string part in (value ?? "").Split(';'))
            {
                string t = part.Trim();
                if (!t.StartsWith("GpuPreference=", StringComparison.OrdinalIgnoreCase)) continue;
                int n;
                if (int.TryParse(t.Substring(14), out n) && n >= 0 && n <= 2) return n;
            }
            return 0;
        }

        /// <summary>
        /// Returns the stored value with its graphics-card choice replaced and every other setting in it
        /// kept. Null when nothing would be left to store.
        /// </summary>
        public static string ComposeGpuValue(string existing, int preference)
        {
            List<string> parts = new List<string>();
            foreach (string part in (existing ?? "").Split(';'))
            {
                string t = part.Trim();
                if (t.Length == 0 || t.StartsWith("GpuPreference=", StringComparison.OrdinalIgnoreCase)) continue;
                parts.Add(t);
            }
            if (preference == 1 || preference == 2) parts.Insert(0, "GpuPreference=" + preference);
            return parts.Count == 0 ? null : string.Join(";", parts.ToArray()) + ";";
        }

        public static string PreferenceName(int preference)
        {
            return preference == 2 ? "High performance" : (preference == 1 ? "Power saving" : "Let Windows decide");
        }

        public static List<GpuPreference> GpuPreferences()
        {
            List<GpuPreference> list = new List<GpuPreference>();
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(GpuKey))
                {
                    if (k == null) return list;
                    foreach (string name in k.GetValueNames())
                    {
                        if (string.IsNullOrEmpty(name) || string.Equals(name, "DirectXUserGlobalSettings", StringComparison.OrdinalIgnoreCase)) continue;
                        GpuPreference g = new GpuPreference();
                        g.Target = name;
                        g.IsFile = name.Length > 3 && name[1] == ':' && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
                        g.Name = g.IsFile ? Path.GetFileName(name) : name;
                        g.Preference = ParseGpuValue(Convert.ToString(k.GetValue(name)));
                        list.Add(g);
                    }
                }
            }
            catch { }
            list.Sort(delegate(GpuPreference a, GpuPreference b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
            return list;
        }

        /// <summary>Chooses the graphics card for one program. Preference 0 removes the choice again.</summary>
        public static bool SetGpuPreference(string target, int preference, out string error)
        {
            error = null;
            target = (target ?? "").Trim().Trim('"');
            if (preference < 0 || preference > 2) { error = "Unknown choice."; return false; }
            if (target.Length == 0 || string.Equals(target, "DirectXUserGlobalSettings", StringComparison.OrdinalIgnoreCase)) { error = "Choose a program first."; return false; }
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(GpuKey))
                {
                    bool exists = k.GetValue(target) != null;
                    if (!exists)
                    {
                        // A new entry must be a real program file. Existing entries (including Store apps) can be changed as they are.
                        if (!(Path.IsPathRooted(target) && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))) { error = "Choose a program file (.exe)."; return false; }
                        if (!File.Exists(target)) { error = "That program file does not exist."; return false; }
                    }
                    string value = ComposeGpuValue(exists ? Convert.ToString(k.GetValue(target)) : null, preference);
                    if (value == null) k.DeleteValue(target, false); else k.SetValue(target, value, RegistryValueKind.String);
                }
                History.Add("Boost", "Graphics card for " + Path.GetFileName(target) + ": " + PreferenceName(preference));
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }
    }

    // =====================================================================================
    // The boost itself
    // =====================================================================================

    public class ClosedApp
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public bool HadWindow { get; set; }
    }

    /// <summary>What a running boost changed, written to disk so it can be undone after a crash or a restart.</summary>
    public class BoostState
    {
        public DateTime StartedUtc { get; set; }
        /// <summary>True when the boost was started by the app running as administrator.</summary>
        public bool StartedElevated { get; set; }
        public bool PowerChanged { get; set; }
        public Guid PreviousPowerMode { get; set; }
        public bool StartedOnBattery { get; set; }
        public List<string> ServicesStopped { get; set; }
        public List<ClosedApp> ClosedApps { get; set; }
        public long FreedBytes { get; set; }
        /// <summary>The file this was read from.</summary>
        public string File { get; set; }

        public BoostState()
        {
            ServicesStopped = new List<string>();
            ClosedApps = new List<ClosedApp>();
        }
    }

    public class BoostOptions
    {
        public bool SetPowerMode = true;
        /// <summary>Full paths of the apps to close.</summary>
        public List<string> CloseApps = new List<string>();
        /// <summary>Service names to pause. Needs administrator rights.</summary>
        public List<string> PauseServices = new List<string>();
    }

    public class BoostReport
    {
        public bool Ok { get; set; }
        public bool NeedsAdmin { get; set; }
        public string Error { get; set; }
        /// <summary>One line per thing done or skipped, for showing to the user.</summary>
        public List<string> Lines { get; set; }
        public BoostState State { get; set; }
        /// <summary>True when the boost changed the power mode setting and then checked whether Windows followed it.</summary>
        public bool PowerChecked { get; set; }
        /// <summary>True when the setting was changed but Windows kept running in another mode, so the change does nothing on this PC.</summary>
        public bool PowerOverridden { get; set; }
        public BoostReport() { Lines = new List<string>(); }
    }

    /// <summary>
    /// Start and end a boost. Starting records everything it changes before moving on to the next
    /// step, so ending (now, after a crash or after a restart) puts back exactly that and nothing else.
    ///
    /// Where the record lives follows the app's rule for administrator mode: a boost started as
    /// administrator is recorded in the administrator-only folder and can only be ended as
    /// administrator. A boost started in standard mode is recorded in the user's folder; if it is
    /// ended while the app runs as administrator, the app does not delete that file (it never writes
    /// in the user's folder while elevated) but notes the end in its own folder instead, and the
    /// record is cleared the next time the app runs in standard mode.
    /// </summary>
    public static class Boost
    {
        /// <summary>Set by the self-tests so they never touch a real boost record.</summary>
        public static string StateFileOverride;

        const string FileName = "boost.json";

        static string AdminDir
        {
            get { return Elevation.IsElevated ? AppPaths.ElevatedDataDir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), AppInfo.Name); }
        }

        static string OwnFile
        {
            get
            {
                if (StateFileOverride != null) return StateFileOverride;
                string dir = AppPaths.DataDir;
                return dir == null ? null : Path.Combine(dir, FileName);
            }
        }

        // ---------------- reading and writing the record ----------------

        static void Save(BoostState s, string file)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["startedUtc"] = s.StartedUtc.Ticks.ToString();
            d["powerChanged"] = s.PowerChanged;
            d["previousPowerMode"] = s.PreviousPowerMode.ToString();
            d["startedOnBattery"] = s.StartedOnBattery;
            d["servicesStopped"] = s.ServicesStopped.ToArray();
            d["freedBytes"] = s.FreedBytes.ToString();
            List<object> apps = new List<object>();
            foreach (ClosedApp a in s.ClosedApps)
            {
                Dictionary<string, object> o = new Dictionary<string, object>();
                o["name"] = a.Name; o["path"] = a.Path; o["hadWindow"] = a.HadWindow;
                apps.Add(o);
            }
            d["closedApps"] = apps.ToArray();
            string tmp = file + ".tmp";
            System.IO.File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(d), Encoding.UTF8);
            if (System.IO.File.Exists(file)) System.IO.File.Replace(tmp, file, null); else System.IO.File.Move(tmp, file);
        }

        /// <summary>
        /// Reads a record, keeping only values that are safe to act on: a power mode Windows itself
        /// offers, and services from the fixed list (and those only from the administrator's record,
        /// because a standard-mode boost cannot have stopped any).
        /// </summary>
        static BoostState Read(string file, bool startedElevated)
        {
            try
            {
                if (file == null || !System.IO.File.Exists(file)) return null;
                Dictionary<string, object> d = new JavaScriptSerializer().DeserializeObject(System.IO.File.ReadAllText(file, Encoding.UTF8)) as Dictionary<string, object>;
                if (d == null) return null;
                BoostState s = new BoostState();
                s.File = file;
                s.StartedElevated = startedElevated;
                object v;
                long ticks;
                if (!d.TryGetValue("startedUtc", out v) || !long.TryParse(Convert.ToString(v), out ticks) || ticks <= 0 || ticks > DateTime.MaxValue.Ticks) return null;
                s.StartedUtc = new DateTime(ticks, DateTimeKind.Utc);
                Guid mode;
                if (d.TryGetValue("previousPowerMode", out v) && Guid.TryParse(Convert.ToString(v), out mode) && PowerMode.IsKnown(mode))
                {
                    s.PreviousPowerMode = mode;
                    s.PowerChanged = d.TryGetValue("powerChanged", out v) && v is bool && (bool)v;
                }
                s.StartedOnBattery = d.TryGetValue("startedOnBattery", out v) && v is bool && (bool)v;
                long freed;
                if (d.TryGetValue("freedBytes", out v) && long.TryParse(Convert.ToString(v), out freed) && freed > 0) s.FreedBytes = freed;
                if (startedElevated && d.TryGetValue("servicesStopped", out v) && v is IEnumerable && !(v is string))
                    foreach (object o in (IEnumerable)v)
                    {
                        string name = Convert.ToString(o);
                        if (BoostServices.IsAllowed(name) && !s.ServicesStopped.Contains(name)) s.ServicesStopped.Add(name);
                    }
                if (d.TryGetValue("closedApps", out v) && v is IEnumerable && !(v is string))
                    foreach (object o in (IEnumerable)v)
                    {
                        Dictionary<string, object> a = o as Dictionary<string, object>;
                        if (a == null || s.ClosedApps.Count >= 200) continue;
                        object p, n, w;
                        string path = a.TryGetValue("path", out p) ? Convert.ToString(p) : "";
                        if (!(path.Length > 3 && path.Length < 400 && Path.IsPathRooted(path) && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))) continue;
                        ClosedApp c = new ClosedApp();
                        c.Path = path;
                        c.Name = a.TryGetValue("name", out n) ? Convert.ToString(n) : Path.GetFileNameWithoutExtension(path);
                        c.HadWindow = a.TryGetValue("hadWindow", out w) && w is bool && (bool)w;
                        s.ClosedApps.Add(c);
                    }
                return s;
            }
            catch { return null; }
        }

        static bool EndedByAdministrator(BoostState s, string adminDir)
        {
            try
            {
                if (adminDir == null) return false;
                string marker = Path.Combine(adminDir, "boost-ended.txt");
                if (!System.IO.File.Exists(marker)) return false;
                string wanted = s.StartedUtc.Ticks.ToString();
                foreach (string line in System.IO.File.ReadAllLines(marker)) if (line.Trim() == wanted) return true;
            }
            catch { }
            return false;
        }

        /// <summary>The boost that is on right now, or null.</summary>
        public static BoostState Current()
        {
            if (StateFileOverride != null) return Read(StateFileOverride, Elevation.IsElevated);

            string adminDir = AdminDir;
            if (adminDir != null)
            {
                BoostState a = Read(Path.Combine(adminDir, FileName), true);
                if (a != null) return a;
            }

            string userFile = Path.Combine(AppPaths.UserDataDir, FileName);
            // Elevated and reached through a link: not the user's real file, so ignore it.
            if (Elevation.IsElevated && System.IO.File.Exists(userFile) && !SafePath.ResolvesToItself(userFile)) return null;
            BoostState u = Read(userFile, false);
            if (u == null) return null;
            if (EndedByAdministrator(u, adminDir))
            {
                if (!Elevation.IsElevated) { try { System.IO.File.Delete(userFile); } catch { } }
                return null;
            }
            return u;
        }

        // ---------------- start ----------------

        public static BoostReport Start(BoostOptions options, Action<string> progress)
        {
            BoostReport report = new BoostReport();
            if (options == null) options = new BoostOptions();
            if (Current() != null) { report.Error = "A boost is already on. End it first."; return report; }
            string file = OwnFile;
            if (file == null) { report.Error = "No safe folder is available to record the boost, so it was not started."; return report; }

            List<string> services = new List<string>();
            foreach (string name in options.PauseServices) if (BoostServices.IsAllowed(name) && !services.Contains(name)) services.Add(name);
            if (services.Count > 0 && !Elevation.IsElevated) { report.NeedsAdmin = true; report.Error = "Pausing services needs administrator rights."; return report; }

            BoostState s = new BoostState();
            s.StartedUtc = DateTime.UtcNow;
            s.StartedElevated = Elevation.IsElevated;
            s.StartedOnBattery = PowerMode.OnBattery;
            s.File = file;
            bool changed = false;

            // 1. Power mode
            if (options.SetPowerMode)
            {
                Guid now;
                if (!PowerMode.TryGet(out now)) report.Lines.Add("Power mode: this version of Windows does not have the setting.");
                else if (now == PowerMode.BestPerformance) report.Lines.Add("Power mode: already Best performance.");
                else
                {
                    Say(progress, "Switching the power mode…");
                    if (PowerMode.Set(PowerMode.BestPerformance))
                    {
                        s.PowerChanged = true; s.PreviousPowerMode = now; changed = true;
                        Save(s, file);
                        Guid effective;
                        report.PowerChecked = true;
                        if (PowerMode.WaitUntilInEffect(PowerMode.BestPerformance, 2500, out effective))
                            report.Lines.Add("Power mode: " + PowerMode.Name(now) + " → Best performance.");
                        else
                        {
                            report.PowerOverridden = true;
                            report.Lines.Add("Power mode: the setting was changed to Best performance, but Windows is still running in " + PowerMode.Name(effective) +
                                             " mode. Something else on this PC decides it (usually the manufacturer's own performance app), so this step has no effect here.");
                        }
                    }
                    else report.Lines.Add("Power mode: Windows did not accept the change.");
                }
            }

            // 2. Background apps
            int closed = 0;
            foreach (string path in options.CloseApps)
            {
                if (string.IsNullOrEmpty(path)) continue;
                string label = Path.GetFileNameWithoutExtension(path);
                Say(progress, "Closing " + label + "…");
                CloseResult r = BoostApps.Close(path, 5000);
                if (r.Outcome == CloseOutcome.Closed)
                {
                    ClosedApp c = new ClosedApp();
                    c.Path = path; c.Name = label; c.HadWindow = r.HadWindow;
                    s.ClosedApps.Add(c);
                    s.FreedBytes += r.FreedBytes;
                    closed++; changed = true;
                    Save(s, file);
                }
                else if (r.Outcome == CloseOutcome.StillOpen) report.Lines.Add(label + " is still open. It may be asking about unsaved work.");
                else if (r.Outcome == CloseOutcome.Failed) report.Lines.Add(label + " could not be closed.");
            }
            if (closed > 0) report.Lines.Add("Closed " + Fmt.Count(closed, "app") + ", about " + Fmt.Bytes(s.FreedBytes) + " of memory.");

            // 3. Services
            foreach (string name in services)
            {
                Say(progress, "Pausing " + name + "…");
                string error;
                if (BoostServices.Stop(name, out error))
                {
                    s.ServicesStopped.Add(name); changed = true;
                    Save(s, file);
                }
                else if (error != "It is not running.") report.Lines.Add("Service " + name + " was not paused: " + error);
            }
            if (s.ServicesStopped.Count > 0) report.Lines.Add("Paused " + Fmt.Count(s.ServicesStopped.Count, "service") + ": " + string.Join(", ", s.ServicesStopped.ToArray()) + ".");

            if (!changed)
            {
                try { if (System.IO.File.Exists(file)) System.IO.File.Delete(file); } catch { }
                if (report.Lines.Count == 0) report.Lines.Add("Nothing needed changing.");
                report.Error = "Nothing was changed, so no boost is on.";
                return report;
            }
            report.Ok = true;
            report.State = s;
            History.Add("Boost", "Boost started. " + string.Join(" ", report.Lines.ToArray()));
            return report;
        }

        static void Say(Action<string> progress, string text)
        {
            if (progress == null) return;
            try { progress(text); } catch { }
        }

        // ---------------- end ----------------

        public static BoostReport End(Action<string> progress)
        {
            BoostReport report = new BoostReport();
            BoostState s = Current();
            if (s == null) { report.Error = "No boost is on."; return report; }
            report.State = s;
            if (StateFileOverride == null && s.StartedElevated && !Elevation.IsElevated)
            {
                report.NeedsAdmin = true;
                report.Error = "This boost was started as administrator, so ending it needs administrator rights too.";
                return report;
            }

            // Services first, so background work resumes before anything else.
            int started = 0;
            foreach (string name in s.ServicesStopped)
            {
                Say(progress, "Starting " + name + "…");
                string error;
                if (BoostServices.Start(name, out error)) started++;
                else report.Lines.Add("Service " + name + " could not be started: " + error + " It starts again when the PC restarts.");
            }
            if (started > 0) report.Lines.Add("Started " + Fmt.Count(started, "service") + " again.");

            if (s.PowerChanged)
            {
                Guid now;
                if (!PowerMode.TryGet(out now)) report.Lines.Add("Power mode: could not be read.");
                else if (now != PowerMode.BestPerformance) report.Lines.Add("Power mode: you changed it during the boost, so it was left as " + PowerMode.Name(now) + ".");
                else if (PowerMode.OnBattery != s.StartedOnBattery)
                    report.Lines.Add("Power mode: the boost started " + (s.StartedOnBattery ? "on battery" : "plugged in") + " and the PC is now " + (PowerMode.OnBattery ? "on battery" : "plugged in") +
                                     ". Windows keeps a separate mode for each, so the " + (s.StartedOnBattery ? "on-battery" : "plugged-in") + " mode is still Best performance. Change it in Settings > System > Power.");
                else if (PowerMode.Set(s.PreviousPowerMode)) report.Lines.Add("Power mode: back to " + PowerMode.Name(s.PreviousPowerMode) + ".");
                else report.Lines.Add("Power mode: Windows did not accept the change back to " + PowerMode.Name(s.PreviousPowerMode) + ".");
            }

            // Clear the record.
            try
            {
                if (StateFileOverride != null || s.StartedElevated == Elevation.IsElevated) System.IO.File.Delete(s.File);
                else
                {
                    // Elevated, ending a standard-mode boost: note it in the administrator folder instead of touching the user's file.
                    string dir = AppPaths.ElevatedDataDir;
                    if (dir != null) System.IO.File.AppendAllText(Path.Combine(dir, "boost-ended.txt"), s.StartedUtc.Ticks.ToString() + Environment.NewLine);
                }
            }
            catch (Exception ex) { report.Lines.Add("The boost record could not be cleared: " + ex.Message); }

            if (report.Lines.Count == 0) report.Lines.Add("Boost ended.");
            report.Ok = true;
            History.Add("Boost", "Boost ended. " + string.Join(" ", report.Lines.ToArray()));
            return report;
        }

        /// <summary>
        /// Starts the windowed apps a boost closed again, through Explorer so they run as the normal
        /// user. Not done from administrator mode for a record the user's own programs could have edited.
        /// </summary>
        public static int Reopen(BoostState s)
        {
            if (s == null) return 0;
            if (Elevation.IsElevated && !s.StartedElevated) return 0;
            int n = 0;
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            foreach (ClosedApp a in s.ClosedApps)
            {
                if (!a.HadWindow || !System.IO.File.Exists(a.Path)) continue;
                if (a.Path.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) >= 0) continue; // Store apps cannot be started by file path
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo(explorer, "\"" + a.Path + "\"");
                    psi.UseShellExecute = false;
                    using (Process p = Process.Start(psi)) { }
                    n++;
                }
                catch { }
            }
            if (n > 0) History.Add("Boost", "Reopened " + Fmt.Count(n, "app") + " closed by the boost");
            return n;
        }
    }
}
