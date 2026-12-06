using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TuneForge.Core;

namespace TuneForge.App.Pages
{
    public class BoostAppRow : Observable
    {
        public RunningApp App { get; private set; }
        bool _selected;

        public BoostAppRow(RunningApp app, bool selected) { App = app; _selected = selected; }

        public bool IsSelected { get { return _selected; } set { Set(ref _selected, value); } }
        public string Name { get { return App.Name; } }
        public string SubLine { get { return App.Note ?? App.Path; } }
        public Brush SubBrush { get { return Ui.Res(App.Note != null ? "Warn" : "TextFaint"); } }
        public string Tip { get { return App.Path; } }
        public Visibility WindowVisibility { get { return App.HasWindow ? Visibility.Visible : Visibility.Collapsed; } }
        public string CpuText { get { return App.CpuPercent >= 0.05 ? App.CpuPercent.ToString("0.0") + "% CPU" : "idle"; } }
        public string MemoryText { get { return Fmt.Bytes(App.MemoryBytes); } }
        public string ProcessesText { get { return Fmt.Count(App.Processes, "process", "processes"); } }
    }

    public class BoostServiceRow : Observable
    {
        public BoostService Service { get; private set; }
        bool _selected;

        public BoostServiceRow(BoostService s, bool selected) { Service = s; _selected = selected && s.Exists; }

        public bool IsSelected { get { return _selected; } set { Set(ref _selected, value); } }
        public bool CanSelect { get { return Service.Exists; } }
        public string Title { get { return Service.Title; } }
        public string Description { get { return Service.Description; } }
        public string StateText { get { return !Service.Exists ? "Not on this PC" : (Service.Running ? "Running" : "Not running now"); } }
    }

    public class GameSettingRow
    {
        bool _on;
        /// <summary>Called when the switch is flipped, by mouse, keyboard or a screen reader alike.</summary>
        public Action<GameSettingRow, bool> Changed;

        public GameSettingRow(bool on) { _on = on; }

        public string Key { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public bool On
        {
            get { return _on; }
            set { if (value != _on && Changed != null) Changed(this, value); }
        }
        /// <summary>The setting that suits games, or null when it is purely a matter of taste.</summary>
        public bool? Recommended { get; set; }

        public string Hint { get { return Recommended == null ? "" : (On == Recommended.Value ? "Good for games" : "Better " + (Recommended.Value ? "on" : "off")); } }
        public Brush HintBrush { get { return Ui.Res(Recommended != null && On == Recommended.Value ? "Ok" : "Warn"); } }
        public Visibility HintVisibility { get { return Recommended == null ? Visibility.Collapsed : Visibility.Visible; } }
    }

    public class GpuRow
    {
        public GpuPreference Pref { get; set; }
        public string Name { get { return Pref.Name; } }
        public string Target { get { return Pref.Target; } }
        public bool IsSaving { get { return Pref.Preference == 1; } }
        public bool IsHigh { get { return Pref.Preference == 2; } }
    }

    public partial class BoostPage : UserControl, IPage
    {
        readonly HashSet<string> _picked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<string> _serviceNames;
        List<BoostAppRow> _apps;
        List<BoostServiceRow> _services;
        BoostState _state;
        bool _loaded, _busy, _reportShown, _ready;

        public BoostPage()
        {
            InitializeComponent();
            PowerSwitch.IsChecked = Settings.BoostPower;
            ReopenSwitch.IsChecked = Settings.BoostReopen;
            foreach (string p in Settings.BoostApps) _picked.Add(p);
            _serviceNames = Settings.BoostServices ?? new List<string>();
            ServicesSwitch.IsChecked = _serviceNames.Count > 0;
            _ready = true; // from here on, a change to a switch is the user's doing
        }

        public void OnShown()
        {
            RefreshStatus();
            RefreshGameSettings();
            if (_loaded) return;
            _loaded = true;
            LoadApps();
            LoadServices();
            LoadGpuIntro();
        }

        // ---------------- Status ----------------

        void RefreshStatus()
        {
            BoostState s = null;
            try { s = Boost.Current(); } catch { }
            _state = s;

            Guid mode;
            bool hasMode = PowerMode.TryGet(out mode);
            string source = PowerMode.OnBattery ? "on battery" : "plugged in";
            // What Windows is really running in, which another program on the PC may be holding in place.
            Guid effective = mode;
            bool held = false;
            if (hasMode)
            {
                Guid running;
                if (PowerMode.TryGetEffective(out running) && running != mode) { held = true; effective = running; }
            }
            const string who = "Something else on this PC decides it, usually the manufacturer's own performance app (MSI Center, Armoury Crate, Lenovo Vantage and the like). Choose the performance profile there.";

            if (s != null)
            {
                HeroTitle.Text = "Boost is on";
                HeroTile.Background = Ui.Res("AccentGradient");
                HeroGlyph.Foreground = Brushes.White;
                BoostButton.Content = "End boost";
                DateTime local = s.StartedUtc.ToLocalTime();
                List<string> parts = new List<string>();
                parts.Add("Since " + (local.Date == DateTime.Today ? local.ToString("HH:mm") : local.ToString("d MMM HH:mm")));
                if (s.PowerChanged) parts.Add(held ? "power mode setting changed, without effect" : "power mode Best performance");
                if (s.ClosedApps.Count > 0) parts.Add(Fmt.Count(s.ClosedApps.Count, "app") + " closed");
                if (s.ServicesStopped.Count > 0) parts.Add(Fmt.Count(s.ServicesStopped.Count, "service") + " paused");
                HeroText.Text = string.Join("  ·  ", parts.ToArray()) + (s.StartedElevated && !Elevation.IsElevated ? "  ·  started as administrator" : "");
                if (!_reportShown)
                {
                    // Opened while a boost from an earlier run is still on: say what it changed.
                    List<string> lines = new List<string>();
                    if (s.ClosedApps.Count > 0)
                    {
                        List<string> names = new List<string>();
                        foreach (ClosedApp a in s.ClosedApps) names.Add(a.Name);
                        lines.Add("Closed: " + Shorten(names, 8) + ".");
                    }
                    if (s.ServicesStopped.Count > 0) lines.Add("Paused services: " + string.Join(", ", s.ServicesStopped.ToArray()) + ".");
                    HeroLines.ItemsSource = lines;
                }
            }
            else
            {
                HeroTitle.Text = "Boost is off";
                HeroTile.Background = Ui.Res("Raised");
                HeroGlyph.Foreground = Ui.Res("TextDim");
                BoostButton.Content = "Start boost";
                HeroText.Text = !hasMode ? "" : held
                    ? "Windows is running in " + PowerMode.Name(effective) + " mode while " + source + ", whatever its power mode setting says."
                    : "Windows power mode is " + PowerMode.Name(mode) + " while " + source + ".";
                if (!_reportShown) HeroLines.ItemsSource = null;
            }

            PowerSwitch.IsEnabled = hasMode;
            if (!hasMode) PowerText.Text = "This version of Windows does not have the power mode setting.";
            else if (s != null && s.PowerChanged && held) PowerText.Text = "The setting was switched to Best performance for this boost, but Windows is still running in " + PowerMode.Name(effective) + " mode, so it has no effect. " + who + " Ending the boost puts the setting back.";
            else if (s != null && s.PowerChanged) PowerText.Text = "Switched from " + PowerMode.Name(s.PreviousPowerMode) + " to Best performance for this boost. Ending the boost switches it back.";
            else if (held) PowerText.Text = "The setting is " + PowerMode.Name(mode) + ", but Windows is running in " + PowerMode.Name(effective) + " mode while " + source + ". " + who;
            else if (Settings.BoostPowerOverridden && mode != PowerMode.BestPerformance) PowerText.Text = "Windows is set to " + PowerMode.Name(mode) + " while " + source + ". The last boost switched this setting and Windows did not follow it. " + who + " A boost still tries, and tells you whether it worked.";
            else if (mode == PowerMode.BestPerformance) PowerText.Text = "Windows is already set to Best performance while " + source + ", so a boost leaves it alone.";
            else PowerText.Text = "Windows is set to " + PowerMode.Name(mode) + " while " + source + ". A boost switches it to Best performance and back again when it ends. Expect more fan noise and, on battery, a shorter charge.";
        }

        static string Shorten(List<string> names, int max)
        {
            if (names.Count <= max) return string.Join(", ", names.ToArray());
            return string.Join(", ", names.GetRange(0, max).ToArray()) + " and " + (names.Count - max) + " more";
        }

        void Progress(string text)
        {
            Dispatcher.BeginInvoke(new Action(delegate { HeroText.Text = text; }));
        }

        // ---------------- Options ----------------

        void OnOptionChanged(object sender, RoutedEventArgs e)
        {
            if (!_ready) return;
            Settings.BoostPower = PowerSwitch.IsChecked == true;
            Settings.BoostReopen = ReopenSwitch.IsChecked == true;
        }

        async void LoadServices()
        {
            try
            {
                List<BoostService> list = await Ui.Bg<List<BoostService>>(BoostServices.List);
                _services = new List<BoostServiceRow>();
                foreach (BoostService s in list)
                {
                    BoostServiceRow row = new BoostServiceRow(s, Has(_serviceNames, s.Name));
                    row.PropertyChanged += OnServiceRowChanged;
                    _services.Add(row);
                }
                ServiceList.ItemsSource = _services;
                ServiceList.Visibility = ServicesSwitch.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            }
            catch { }
        }

        static bool Has(List<string> list, string name)
        {
            foreach (string s in list) if (string.Equals(s, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        void OnServicesSwitchChanged(object sender, RoutedEventArgs e)
        {
            if (!_ready) return;
            bool on = ServicesSwitch.IsChecked == true;
            if (_services != null)
            {
                bool any = false;
                foreach (BoostServiceRow r in _services) if (r.IsSelected) any = true;
                // Turned on with nothing ticked yet: start from the suggested set.
                if (on && !any) foreach (BoostServiceRow r in _services) r.IsSelected = r.Service.DefaultOn && r.Service.Exists;
            }
            ServiceList.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            SaveServices();
        }

        void OnServiceRowChanged(object sender, PropertyChangedEventArgs e) { if (e.PropertyName == "IsSelected") SaveServices(); }

        void SaveServices()
        {
            List<string> names = new List<string>();
            if (ServicesSwitch.IsChecked == true && _services != null)
                foreach (BoostServiceRow r in _services) if (r.IsSelected) names.Add(r.Service.Name);
            _serviceNames = names;
            Settings.BoostServices = names;
        }

        // ---------------- Background apps ----------------

        async void LoadApps()
        {
            AppsBusy.Visibility = Visibility.Visible;
            try
            {
                List<RunningApp> apps = await Ui.Bg<List<RunningApp>>(BoostApps.List);
                List<BoostAppRow> rows = new List<BoostAppRow>();
                foreach (RunningApp a in apps)
                {
                    BoostAppRow row = new BoostAppRow(a, _picked.Contains(a.Path));
                    row.PropertyChanged += OnAppRowChanged;
                    rows.Add(row);
                }
                _apps = rows;
                AppList.ItemsSource = rows;
                UpdateAppsSummary();
            }
            catch (Exception ex) { AppsSummary.Text = "Could not read the running apps: " + ex.Message; }
            AppsBusy.Visibility = Visibility.Hidden;
        }

        void OnAppRowChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != "IsSelected") return;
            BoostAppRow row = (BoostAppRow)sender;
            if (row.IsSelected) _picked.Add(row.App.Path); else _picked.Remove(row.App.Path);
            Settings.BoostApps = new List<string>(_picked);
            UpdateAppsSummary();
        }

        void UpdateAppsSummary()
        {
            if (_apps == null) return;
            long total = 0, chosen = 0;
            int n = 0;
            foreach (BoostAppRow r in _apps)
            {
                total += r.App.MemoryBytes;
                if (r.IsSelected) { n++; chosen += r.App.MemoryBytes; }
            }
            ClearButton.Visibility = n > 0 ? Visibility.Visible : Visibility.Hidden;
            if (_apps.Count == 0) AppsSummary.Text = "Nothing that can be closed is running.";
            else if (n == 0) AppsSummary.Text = Fmt.Count(_apps.Count, "app") + " running, using " + Fmt.Bytes(total) + " of memory. Tick the ones you do not need while you play. Nothing is ticked for you.";
            else AppsSummary.Text = n + " of " + _apps.Count + " ticked, using " + Fmt.Bytes(chosen) + " of memory. Your ticks are remembered for next time.";
        }

        void OnClearClick(object sender, RoutedEventArgs e)
        {
            if (_apps != null) foreach (BoostAppRow r in _apps) r.IsSelected = false;
            _picked.Clear();
            Settings.BoostApps = new List<string>();
            UpdateAppsSummary();
        }

        void OnRefreshClick(object sender, RoutedEventArgs e) { LoadApps(); }

        // ---------------- Start and end ----------------

        async void OnBoostClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (_state != null) { await EndBoost(); return; }

            BoostOptions o = new BoostOptions();
            o.SetPowerMode = PowerSwitch.IsChecked == true && PowerSwitch.IsEnabled;
            List<string> names = new List<string>();
            if (_apps != null)
                foreach (BoostAppRow r in _apps)
                    if (r.IsSelected) { o.CloseApps.Add(r.App.Path); names.Add(r.Name); }
            if (ServicesSwitch.IsChecked == true && _services != null)
                foreach (BoostServiceRow r in _services)
                    if (r.IsSelected && r.Service.Exists && r.Service.Running) o.PauseServices.Add(r.Service.Name);

            Guid mode;
            bool powerWillChange = o.SetPowerMode && PowerMode.TryGet(out mode) && mode != PowerMode.BestPerformance;
            if (!powerWillChange && o.CloseApps.Count == 0 && o.PauseServices.Count == 0)
            {
                Ui.Shell.ShowToast("Nothing to do yet. Turn on the power mode option or tick apps to close.");
                return;
            }
            if (o.PauseServices.Count > 0 && !Elevation.IsElevated)
            {
                if (!await Ui.Shell.EnsureAdmin("Pausing background services"))
                    Ui.Shell.ShowToast("To boost without administrator rights, turn off Pause background services.");
                return;
            }
            if (o.CloseApps.Count > 0 && !await Ui.Shell.Confirm("Close " + Fmt.Count(o.CloseApps.Count, "app") + " and start the boost?",
                Shorten(names, 8) + ".\n\nEach one is asked to close the way its X button does. An app that asks about unsaved work is left open for you to answer. Apps without a window are ended.",
                "Start boost", false)) return;

            SetBusy(true);
            BoostReport report = null;
            string failure = null;
            try { report = await Ui.Bg<BoostReport>(delegate { return Boost.Start(o, Progress); }); }
            catch (Exception ex) { failure = ex.Message; }
            SetBusy(false);

            if (report != null) { HeroLines.ItemsSource = report.Lines; _reportShown = true; }
            if (report != null && report.PowerChecked) Settings.BoostPowerOverridden = report.PowerOverridden;
            RefreshStatus();
            if (failure != null) Ui.Shell.ShowToast("The boost could not start: " + failure);
            else Ui.Shell.ShowToast(report.Ok ? "Boost is on. End it here when you are done." : report.Error);
            LoadApps();
            LoadServices();
        }

        async Task EndBoost()
        {
            BoostState before = _state;
            SetBusy(true);
            BoostReport report = null;
            string failure = null;
            try { report = await Ui.Bg<BoostReport>(delegate { return Boost.End(Progress); }); }
            catch (Exception ex) { failure = ex.Message; }
            SetBusy(false);

            if (failure != null) { RefreshStatus(); Ui.Shell.ShowToast("The boost could not be ended: " + failure); return; }
            if (report.NeedsAdmin) { RefreshStatus(); await Ui.Shell.EnsureAdmin("Ending this boost (it was started as administrator)"); return; }

            List<string> lines = new List<string>(report.Lines);
            if (report.Ok && ReopenSwitch.IsChecked == true && before != null)
            {
                int windowed = 0;
                foreach (ClosedApp a in before.ClosedApps) if (a.HadWindow) windowed++;
                int reopened = Boost.Reopen(before);
                if (reopened > 0) lines.Add("Reopened " + Fmt.Count(reopened, "app") + ".");
                else if (windowed > 0) lines.Add(Elevation.IsElevated && !before.StartedElevated
                    ? "Closed apps are not reopened from administrator mode. Open them yourself."
                    : "The closed apps could not be reopened. Open them yourself.");
            }
            HeroLines.ItemsSource = lines;
            _reportShown = true;
            RefreshStatus();
            Ui.Shell.ShowToast(report.Ok ? "Boost ended." : report.Error);
            LoadApps();
            LoadServices();
        }

        void SetBusy(bool busy)
        {
            _busy = busy;
            Busy.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
            BoostButton.IsEnabled = !busy;
        }

        // ---------------- Windows gaming settings ----------------

        static GameSettingRow Row(string key, string title, string description, bool on, bool? recommended)
        {
            GameSettingRow r = new GameSettingRow(on);
            r.Key = key; r.Title = title; r.Description = description; r.Recommended = recommended;
            return r;
        }

        void RefreshGameSettings()
        {
            List<GameSettingRow> rows = new List<GameSettingRow>();
            rows.Add(Row("gamemode", "Game Mode", "Windows gives the game priority and holds back update installs and restart prompts while you play.", GameSettings.GameMode, true));
            rows.Add(Row("recording", "Background recording", "Windows keeps recording the last moments of every game so a clip can be saved afterwards. It costs performance the whole time a game runs.", GameSettings.BackgroundRecording, false));
            rows.Add(Row("capture", "Game Bar capture", "Recording and screenshots with Win+Alt+R. Only worth turning off if you never use them.", GameSettings.GameCapture, null));
            foreach (GameSettingRow r in rows) r.Changed = OnGameSettingChanged;
            GameRows.ItemsSource = rows;
            GpuSchedulingText.Text = "Hardware-accelerated GPU scheduling: " + GameSettings.GpuScheduling;
            RefreshGpuList();
        }

        void OnGameSettingChanged(GameSettingRow row, bool want)
        {
            bool ok = row.Key == "gamemode" ? GameSettings.SetGameMode(want)
                    : row.Key == "recording" ? GameSettings.SetBackgroundRecording(want)
                    : GameSettings.SetGameCapture(want);
            Ui.Shell.ShowToast(ok ? row.Title + " turned " + (want ? "on" : "off") + ". It applies to games started from now on." : "Windows did not accept that change.");
            // Rebuild the rows from what Windows now reports, once the switch has finished updating.
            Dispatcher.BeginInvoke(new Action(RefreshGameSettings));
        }

        void OnGraphicsSettingsClick(object sender, RoutedEventArgs e) { Ui.OpenTarget("ms-settings:display-advancedgraphics"); }

        // ---------------- Graphics card per game ----------------

        async void LoadGpuIntro()
        {
            List<string> cards = new List<string>();
            try
            {
                List<Dictionary<string, object>> rows = await Ui.Bg<List<Dictionary<string, object>>>(delegate { return Wmi.TryQuery(@"\\.\root\cimv2", "SELECT Name FROM Win32_VideoController"); });
                foreach (Dictionary<string, object> r in rows)
                {
                    string name = Wmi.Str(r, "Name");
                    if (name.Length > 0 && !cards.Contains(name)) cards.Add(name);
                }
            }
            catch { }
            if (cards.Count >= 2) GpuIntro.Text = "This PC has " + cards.Count + " graphics cards (" + string.Join(" and ", cards.ToArray()) + "). Windows usually sends games to the powerful one by itself. If a game runs slower than it should, add it here and choose High performance.";
            else if (cards.Count == 1) GpuIntro.Text = "This PC has one graphics card (" + cards[0] + "), so every program already uses it and this choice makes no difference.";
            else GpuIntro.Text = "On a PC with two graphics cards, this makes a game use the powerful one.";
        }

        void RefreshGpuList()
        {
            List<GpuRow> rows = new List<GpuRow>();
            foreach (GpuPreference p in GameSettings.GpuPreferences())
            {
                if (p.Preference == 0) continue; // an entry that only holds other display settings: nothing chosen here
                GpuRow r = new GpuRow();
                r.Pref = p;
                rows.Add(r);
            }
            GpuList.ItemsSource = rows;
            GpuEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void OnAddGameClick(object sender, RoutedEventArgs e)
        {
            Microsoft.Win32.OpenFileDialog dlg = new Microsoft.Win32.OpenFileDialog();
            dlg.Title = "Choose the game's program file";
            dlg.Filter = "Programs (*.exe)|*.exe";
            dlg.CheckFileExists = true;
            if (dlg.ShowDialog(Ui.Shell) != true) return;
            string error;
            if (GameSettings.SetGpuPreference(dlg.FileName, 2, out error))
                Ui.Shell.ShowToast(System.IO.Path.GetFileName(dlg.FileName) + " will use the high-performance graphics card the next time it starts.");
            else Ui.Shell.ShowToast(error);
            RefreshGpuList();
        }

        void OnGpuChoiceChanged(object sender, RoutedEventArgs e)
        {
            FrameworkElement el = (FrameworkElement)sender;
            GpuRow row = el.DataContext as GpuRow;
            int choice;
            if (row == null || !int.TryParse(Convert.ToString(el.Tag), out choice)) return;
            if (choice != 0 && choice == row.Pref.Preference) return; // the list being filled in, not a new choice
            string error;
            if (GameSettings.SetGpuPreference(row.Target, choice, out error))
                Ui.Shell.ShowToast(choice == 0 ? "Removed. Windows decides for " + row.Name + " again." : row.Name + ": " + GameSettings.PreferenceName(choice) + ", from its next start.");
            else Ui.Shell.ShowToast(error);
            Dispatcher.BeginInvoke(new Action(RefreshGpuList));
        }
    }
}
