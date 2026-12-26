using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using TuneForge.Core;

namespace TuneForge.App
{
    public enum UpdatePhase { Idle, Checking, UpToDate, Available, Downloading, Ready, Failed }

    /// <summary>
    /// Updates of TuneForge itself, as the interface sees them. One state for the whole app, so the
    /// Settings page and the sidebar always say the same. Every member is used on the UI thread only.
    /// </summary>
    public static class AppUpdates
    {
        public static UpdatePhase Phase { get; private set; }
        public static UpdateInfo Info { get; private set; }
        /// <summary>Download progress, 0 to 1.</summary>
        public static double Progress { get; private set; }
        /// <summary>What went wrong, when the phase is Failed.</summary>
        public static string Error { get; private set; }
        public static event Action Changed;

        static readonly TimeSpan Every = TimeSpan.FromHours(24);
        static DispatcherTimer _timer;

        static string InstallDir { get { return Path.GetDirectoryName(Assembly.GetEntryAssembly().Location); } }
        static bool Busy { get { return Phase == UpdatePhase.Checking || Phase == UpdatePhase.Downloading; } }

        static void Set(UpdatePhase phase)
        {
            Phase = phase;
            Action c = Changed;
            if (c != null) c();
        }

        /// <summary>Called once when the window opens: reports how the last update went and starts the daily check.</summary>
        public static async void Start()
        {
            ReportLast();
            if (!Updater.Configured) return;
            UpdateInfo waiting = await Ui.Bg(delegate { return Updater.Waiting(Updater.DownloadDir, UpdateSource.PublicKey); });
            if (waiting != null && Phase == UpdatePhase.Idle) { Info = waiting; Set(UpdatePhase.Ready); }
            _timer = new DispatcherTimer();
            _timer.Interval = TimeSpan.FromMinutes(30);
            _timer.Tick += delegate { CheckIfDue(); };
            _timer.Start();
            CheckIfDue();
        }

        static void ReportLast()
        {
            string pending = Settings.PendingUpdate;
            if (pending.Length == 0 || !Settings.CanChange) return;
            Settings.PendingUpdate = "";
            Version v;
            if (!Version.TryParse(pending, out v)) return;
            if (v <= Updater.Current)
            {
                Updater.Discard(Updater.DownloadDir);
                Ui.Shell.ShowToast("TuneForge was updated to version " + AppInfo.Version + ".");
            }
            else Ui.Shell.ShowToast("The update to version " + v + " was not installed. You still have version " + AppInfo.Version + ".");
        }

        public static async void CheckIfDue()
        {
            if (!Settings.AutoUpdate || Busy || Elevation.IsElevated) return;
            TimeSpan since = DateTime.UtcNow - Settings.LastUpdateCheck;
            if (since < Every && since > TimeSpan.Zero) return; // a clock set back must not stop the checks
            await Check(true);
            if (Phase == UpdatePhase.Available) await Download(true);
        }

        /// <param name="quiet">True for the automatic check: a failure (no internet, for example) is not shown.</param>
        public static async Task Check(bool quiet)
        {
            if (Busy) return;
            UpdatePhase before = Phase;
            Set(UpdatePhase.Checking);
            UpdateInfo found = null;
            string error = null;
            try { found = await Ui.Bg(delegate { return Updater.Check(); }); }
            catch (Exception ex) { error = Words(ex); }
            if (error != null)
            {
                if (quiet) { Set(before == UpdatePhase.Failed ? UpdatePhase.Idle : before); return; }
                Error = error;
                Set(UpdatePhase.Failed);
                return;
            }
            Settings.LastUpdateCheck = DateTime.UtcNow;
            if (!found.IsNewer) { Info = null; Set(UpdatePhase.UpToDate); return; }
            Info = found;
            UpdateInfo waiting = await Ui.Bg(delegate { return Updater.Waiting(Updater.DownloadDir, UpdateSource.PublicKey); });
            Set(waiting != null && waiting.Version == found.Version ? UpdatePhase.Ready : UpdatePhase.Available);
        }

        public static async Task Download(bool quiet)
        {
            if (Busy || Info == null) return;
            if (Elevation.IsElevated) { Fail("Close TuneForge and start it normally (not as administrator) to download the update."); return; }
            Progress = 0;
            Set(UpdatePhase.Downloading);
            UpdateInfo u = Info;
            Dispatcher ui = Application.Current.Dispatcher;
            string error = null;
            try
            {
                await Ui.Bg(delegate
                {
                    int shown = -1;
                    Updater.Download(u, UpdateSource.Address, Updater.DownloadDir, delegate(double p)
                    {
                        int percent = (int)(p * 100);
                        if (percent == shown) return;
                        shown = percent;
                        ui.BeginInvoke(new Action(delegate { if (Phase == UpdatePhase.Downloading) { Progress = p; Set(UpdatePhase.Downloading); } }));
                    }, CancellationToken.None);
                });
            }
            catch (Exception ex) { error = Words(ex); }
            if (error == null) Set(UpdatePhase.Ready);
            else if (quiet) Set(UpdatePhase.Available);
            else Fail(error);
        }

        /// <summary>Starts the installer. For an all-users install Windows asks for permission first. TuneForge then closes and opens again.</summary>
        public static async Task Install()
        {
            if (Phase != UpdatePhase.Ready || Info == null) return;
            string dir = InstallDir;
            InstallKind kind = Updater.KindOf(dir);
            if (kind == InstallKind.NotInstalled) { Fail("This copy of TuneForge was not installed by its setup program, so it cannot update itself."); return; }
            Settings.PendingUpdate = Info.Version.ToString();
            string error = null;
            if (kind == InstallKind.AllUsers && !Elevation.IsElevated)
            {
                // The installed copy, which only an administrator can change, asks for permission and does the rest.
                if (!Elevation.RelaunchElevated(Assembly.GetEntryAssembly().Location, "--apply-update \"" + Updater.DownloadDir + "\""))
                {
                    Settings.PendingUpdate = "";
                    Ui.Shell.ShowToast("The update was not installed, because permission was not given.");
                    return;
                }
            }
            else
            {
                try { await Ui.Bg(delegate { Updater.Apply(Updater.DownloadDir, dir, UpdateSource.PublicKey); }); }
                catch (Exception ex) { error = Words(ex); }
            }
            if (error != null) { Settings.PendingUpdate = ""; Fail(error); return; }
            Application.Current.Shutdown();
        }

        /// <summary>The elevated helper: no main window, checks the update and starts its installer.</summary>
        public static void ApplyFrom(string downloadFolder)
        {
            try { Updater.Apply(downloadFolder, InstallDir, UpdateSource.PublicKey); }
            catch (Exception ex) { MessageBox.Show(Words(ex), "TuneForge update", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }

        static void Fail(string error) { Error = error; Set(UpdatePhase.Failed); }
        static string Words(Exception ex) { return ex is UpdateException ? ex.Message : "The update could not be prepared: " + ex.Message; }
    }
}
