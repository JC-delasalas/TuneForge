using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using TuneForge.Core;

namespace TuneForge.App.Pages
{
    public class DriverRow
    {
        public DriverInfo Info { get; private set; }
        public DriverRow(DriverInfo d) { Info = d; }
        public string DeviceName { get { return Info.DeviceName; } }
        public string Version { get { return Info.Version; } }
        public string DateText { get { return Info.DateText; } }
        public string SubLine { get { return Info.DeviceClass + "  ·  " + Info.Provider + (Info.Signed ? "" : "  ·  not signed"); } }
    }

    public class DriverUpdateRow : Observable
    {
        bool _selected = true;
        public WuUpdate Update { get; private set; }
        public DriverUpdateRow(WuUpdate u) { Update = u; }
        public bool Selected { get { return _selected; } set { Set(ref _selected, value); } }
        public string Title { get { return Update.Title; } }
        public string SizeText { get { return Update.SizeBytes > 0 ? Fmt.Bytes(Update.SizeBytes) : ""; } }
        public string SubLine
        {
            get
            {
                List<string> p = new List<string>();
                if (!string.IsNullOrEmpty(Update.Provider)) p.Add(Update.Provider);
                if (!string.IsNullOrEmpty(Update.DriverClass)) p.Add(Update.DriverClass);
                if (Update.DriverDate != null) p.Add("driver dated " + Update.DriverDateText);
                if (Update.RebootRequired) p.Add("may need a restart");
                return string.Join("  ·  ", p.ToArray());
            }
        }
    }

    public partial class DriversPage : UserControl, IPage
    {
        List<DriverInfo> _drivers = new List<DriverInfo>();
        List<DriverUpdateRow> _updates = new List<DriverUpdateRow>();
        bool _loaded, _busy;

        public DriversPage() { InitializeComponent(); }

        public void OnShown()
        {
            if (_loaded) return;
            _loaded = true;
            Load();
            if (Ui.Shell.AutoRun) OnCheckClick(null, null);
        }

        async void Load()
        {
            Busy.Visibility = Visibility.Visible;
            try
            {
                SystemSummary sys = await Ui.Bg<SystemSummary>(SystemInfo.Get);
                Tools.ItemsSource = DriverInventory.RecommendedTools(sys);

                List<ProblemDevice> problems = await Ui.Bg<List<ProblemDevice>>(DriverInventory.ProblemDevices);
                if (problems.Count == 0)
                {
                    DeviceGlyph.Text = ""; DeviceGlyph.Foreground = Ui.Res("Ok");
                    DeviceText.Text = "All devices are working";
                    DeviceDetail.Text = "No device reports a driver problem.";
                }
                else
                {
                    DeviceGlyph.Text = ""; DeviceGlyph.Foreground = Ui.Res("Warn");
                    DeviceText.Text = problems.Count + " device(s) report a problem";
                    List<string> lines = new List<string>();
                    foreach (ProblemDevice p in problems) lines.Add(p.Name + ": " + p.ErrorText);
                    DeviceDetail.Text = string.Join("\n", lines.ToArray());
                }

                _drivers = await Ui.Bg<List<DriverInfo>>(DriverInventory.List);
                int vendor = 0; DriverInfo oldest = null;
                foreach (DriverInfo d in _drivers)
                {
                    if (d.IsMicrosoft) continue;
                    vendor++;
                    if (d.Date != null && d.Date.Value.Year >= 2006 && (oldest == null || d.Date < oldest.Date)) oldest = d;
                }
                InventoryText.Text = _drivers.Count + " drivers installed, " + vendor + " from hardware vendors." +
                                     (oldest != null ? " Oldest vendor driver: " + oldest.DeviceName + " (" + oldest.DateText + "). An old date alone is not a problem." : "");
                ApplyFilter();
            }
            catch (Exception ex) { Ui.Shell.ShowToast("Could not read drivers: " + ex.Message); }
            finally { Busy.Visibility = Visibility.Hidden; }
        }

        void OnFilterChanged(object sender, RoutedEventArgs e) { if (_loaded) ApplyFilter(); }
        void OnSearchChanged(object sender, TextChangedEventArgs e) { if (_loaded) ApplyFilter(); }
        void OnToolClick(object sender, RoutedEventArgs e) { Ui.OpenTarget(((Button)sender).Tag as string); }

        void ApplyFilter()
        {
            string q = SearchBox.Text.Trim();
            bool vendorOnly = FilterVendor.IsChecked == true;
            List<DriverRow> rows = new List<DriverRow>();
            foreach (DriverInfo d in _drivers)
            {
                if (vendorOnly && d.IsMicrosoft) continue;
                if (q.Length > 0 && (d.DeviceName + " " + d.Provider + " " + d.DeviceClass).IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                rows.Add(new DriverRow(d));
            }
            DriverList.ItemsSource = rows;
        }

        async void OnCheckClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            _busy = true;
            CheckButton.IsEnabled = false;
            UpdatesCard.Visibility = Visibility.Visible;
            UpdateBusy.Visibility = Visibility.Visible;
            InstallButton.Visibility = Visibility.Collapsed;
            UpdateList.ItemsSource = null;
            UpdatesTitle.Text = "Asking Windows Update…";
            UpdatesNote.Text = "This contacts Microsoft's update service and can take a minute.";
            try
            {
                List<WuUpdate> found = await Ui.Bg<List<WuUpdate>>(delegate { return WindowsUpdateClient.Search(true); });
                _updates = new List<DriverUpdateRow>();
                foreach (WuUpdate u in found) _updates.Add(new DriverUpdateRow(u));
                UpdateList.ItemsSource = _updates;
                if (found.Count == 0)
                {
                    UpdatesTitle.Text = "Your drivers are up to date";
                    UpdatesNote.Text = "Windows Update has no newer drivers for this hardware. Checked " + DateTime.Now.ToString("HH:mm") + ".";
                }
                else
                {
                    UpdatesTitle.Text = found.Count + " driver update(s) available from Windows Update";
                    UpdatesNote.Text = "A restore point is created before installing, so a bad driver can be rolled back.";
                    InstallButton.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex)
            {
                UpdatesTitle.Text = "Windows Update could not be reached";
                UpdatesNote.Text = ex.Message;
            }
            finally
            {
                _busy = false;
                CheckButton.IsEnabled = true;
                UpdateBusy.Visibility = Visibility.Collapsed;
            }
        }

        async void OnInstallClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            List<WuUpdate> chosen = new List<WuUpdate>();
            foreach (DriverUpdateRow r in _updates) if (r.Selected) chosen.Add(r.Update);
            if (chosen.Count == 0) { Ui.Shell.ShowToast("Select at least one update."); return; }
            if (!await Ui.Shell.EnsureAdmin("Installing drivers")) return;
            if (!await Ui.Shell.Confirm("Install " + chosen.Count + " driver update(s)?",
                "TuneForge first asks Windows for a restore point, then downloads and installs the selected drivers from Windows Update. " +
                "Your screen may flicker or the network may drop briefly. Save your work first.", "Install", false)) return;

            _busy = true;
            InstallButton.IsEnabled = false; CheckButton.IsEnabled = false;
            UpdateBusy.Visibility = Visibility.Visible;
            WuInstallResult result = null;
            string failure = null;
            try
            {
                UpdatesNote.Text = "Creating a restore point…";
                string rpMessage = null;
                bool rp = await Ui.Bg<bool>(delegate { string m; bool ok = Maintenance.CreateRestorePoint("TuneForge: before driver updates", out m); rpMessage = m; return ok; });
                if (!rp)
                {
                    UpdateBusy.Visibility = Visibility.Collapsed;
                    bool go = await Ui.Shell.Confirm("Continue without a restore point?", rpMessage + "\n\nWithout a restore point, undoing a bad driver means rolling it back by hand in Device Manager.", "Continue anyway", true);
                    if (!go) return;
                    UpdateBusy.Visibility = Visibility.Visible;
                }
                result = await Ui.Bg<WuInstallResult>(delegate
                {
                    return WindowsUpdateClient.Install(chosen, delegate(string s) { Dispatcher.BeginInvoke(new Action(delegate { UpdatesNote.Text = s; })); });
                });
            }
            catch (Exception ex) { failure = ex.Message; }
            finally
            {
                _busy = false;
                InstallButton.IsEnabled = true; CheckButton.IsEnabled = true;
                UpdateBusy.Visibility = Visibility.Collapsed;
            }

            if (failure != null) { UpdatesNote.Text = "Install failed: " + failure; return; }
            if (result == null) return;
            await Ui.Shell.Inform("Driver install finished",
                result.Succeeded + " installed, " + result.Failed + " failed." + (result.RebootRequired ? "\n\nRestart Windows to finish." : "") +
                "\n\n" + string.Join("\n", result.Messages.ToArray()));
            OnCheckClick(null, null);
        }

        async void OnBackupClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (!await Ui.Shell.EnsureAdmin("Backing up drivers")) return;
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "TuneForge Driver Backups", DateTime.Now.ToString("yyyy-MM-dd HHmm"));
            if (!await Ui.Shell.Confirm("Back up all vendor drivers?",
                "Windows' pnputil exports every third-party driver package to:\n" + dir + "\n\nThis can take a few minutes and use 1 to 3 GB. " +
                "To restore one later, right-click its .inf file and choose Install.", "Back up", false)) return;
            _busy = true;
            BackupButton.IsEnabled = false;
            Busy.Visibility = Visibility.Visible;
            ProcessResult r = null;
            try { r = await Ui.Bg<ProcessResult>(delegate { return DriverInventory.BackupDrivers(dir, null, CancellationToken.None); }); }
            catch (Exception ex) { Ui.Shell.ShowToast("Backup failed: " + ex.Message); }
            _busy = false;
            BackupButton.IsEnabled = true;
            Busy.Visibility = Visibility.Hidden;
            if (r == null) return;
            if (r.Success) { Ui.Shell.ShowToast("Drivers backed up to " + dir); ProcessRunner.ShellOpen(dir, null); }
            else Ui.Shell.ShowToast("Driver backup did not complete (exit code " + r.ExitCode + ").");
        }
    }
}
