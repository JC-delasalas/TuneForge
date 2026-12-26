using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TuneForge.Core;

namespace TuneForge.App.Pages
{
    public class Tile : Observable
    {
        string _value = "–", _caption = "";
        public string Title { get; set; }
        public string Glyph { get; set; }
        public string Page { get; set; }
        public string ActionLabel { get; set; }
        public Thickness Margin { get; set; }
        public string Value { get { return _value; } set { Set(ref _value, value); } }
        public string Caption { get { return _caption; } set { Set(ref _caption, value); } }
    }

    public class KeyValue
    {
        public string Key { get; set; }
        public string Value { get; set; }
    }

    public class Finding
    {
        public string Glyph { get; set; }
        public Brush Brush { get; set; }
        public string Text { get; set; }
    }

    public class DriveBar
    {
        public string Title { get; set; }
        public string Caption { get; set; }
        public double Percent { get; set; }
        public Brush Brush { get; set; }
    }

    public partial class DashboardPage : UserControl, IPage
    {
        readonly Tile _junk, _startup, _updates, _devices;
        readonly Native.CpuSampler _cpu = new Native.CpuSampler();
        readonly DispatcherTimer _timer = new DispatcherTimer();
        bool _loaded, _scanning;

        public DashboardPage()
        {
            InitializeComponent();
            _junk = MakeTile("RECLAIMABLE SPACE", "", "cleaner", "Review and clean", 0);
            _startup = MakeTile("STARTUP APPS", "", "startup", "Manage startup", 1);
            _updates = MakeTile("SOFTWARE UPDATES", "", "updates", "See updates", 2);
            _devices = MakeTile("DEVICES AND DRIVERS", "", "drivers", "Open drivers", 3);
            Tiles.ItemsSource = new Tile[] { _junk, _startup, _updates, _devices };

            _timer.Interval = TimeSpan.FromSeconds(1.5);
            _timer.Tick += delegate { UpdateLive(); };
            _cpu.Sample();
            Loaded += delegate { _timer.Start(); UpdateLive(); };
            Unloaded += delegate { _timer.Stop(); };
        }

        static Tile MakeTile(string title, string glyph, string page, string action, int index)
        {
            Tile t = new Tile();
            t.Title = title; t.Glyph = glyph; t.Page = page; t.ActionLabel = action + "  ›";
            t.Margin = new Thickness(index == 0 ? 0 : 7, 0, index == 3 ? 0 : 7, 0);
            return t;
        }

        public void OnShown()
        {
            if (_loaded) return;
            _loaded = true;
            RunScan();
        }

        void OnScanClick(object sender, RoutedEventArgs e) { RunScan(); }

        void OnTileClick(object sender, RoutedEventArgs e)
        {
            Ui.Shell.Navigate((string)((Button)sender).Tag);
        }

        void UpdateLive()
        {
            double cpu = _cpu.Sample();
            CpuRing.Value = cpu; CpuText.Text = cpu.ToString("0") + "%";
            long total, avail;
            Native.GetMemory(out total, out avail);
            if (total > 0)
            {
                double used = 100.0 * (total - avail) / total;
                RamRing.Value = used; RamText.Text = used.ToString("0") + "%";
                RamLabel.Text = "MEMORY  " + Fmt.Bytes(total - avail) + " / " + Fmt.Bytes(total);
            }
        }

        async void RunScan()
        {
            if (_scanning) return;
            _scanning = true;
            ScanButton.IsEnabled = false;
            Busy.Visibility = Visibility.Visible;
            Headline.Text = "Checking your PC…";
            _junk.Value = "…"; _startup.Value = "…"; _updates.Value = "…"; _devices.Value = "…";
            _junk.Caption = "Measuring"; _startup.Caption = "Counting"; _updates.Caption = "Asking winget"; _devices.Caption = "Checking";

            try
            {
                // System facts.
                Task<SystemSummary> sysTask = Ui.Bg<SystemSummary>(SystemInfo.Get);
                Task<List<DriveUsage>> driveTask = Ui.Bg<List<DriveUsage>>(SystemInfo.Drives);

                // Each tile fills in as soon as its own work finishes.
                Task junkTask = FillJunk();
                Task startupTask = FillStartup();
                Task updatesTask = FillUpdates();
                Task<List<HealthResult>> healthTask = Ui.Bg<List<HealthResult>>(delegate { return HealthChecks.RunAll(null); });

                SystemSummary sys = await sysTask;
                ShowSpecs(sys);
                ShowDrives(await driveTask);

                List<HealthResult> health = await healthTask;
                ShowHealth(health);
                await Task.WhenAll(junkTask, startupTask, updatesTask);
            }
            catch (Exception ex)
            {
                Headline.Text = "The scan could not finish";
                SubHeadline.Text = ex.Message;
            }
            finally
            {
                _scanning = false;
                ScanButton.IsEnabled = true;
                Busy.Visibility = Visibility.Hidden;
            }
        }

        async Task FillJunk()
        {
            try
            {
                List<CleanCategory> catalog = await Ui.Bg<List<CleanCategory>>(CleanerEngine.BuildCatalog);
                // Pass 1: the default categories are small and give the headline number quickly.
                long safe = await Ui.Bg<long>(delegate { return Measure(catalog, true); });
                _junk.Value = Fmt.Bytes(safe);
                _junk.Caption = "in temp files and browser caches. Measuring optional items…";
                // Pass 2: optional categories (developer and app caches) can hold many thousands of files.
                long optional = await Ui.Bg<long>(delegate { return Measure(catalog, false); });
                _junk.Caption = "in temp files and browser caches. " + Fmt.Bytes(optional) + " more in optional items.";
            }
            catch { _junk.Value = "?"; _junk.Caption = "Could not measure"; }
        }

        static long Measure(List<CleanCategory> catalog, bool defaults)
        {
            long total = 0;
            foreach (CleanCategory c in catalog)
            {
                if (c.DefaultOn != defaults) continue;
                total += CleanerEngine.Scan(c, CancellationToken.None).Bytes;
            }
            return total;
        }

        async Task FillStartup()
        {
            try
            {
                List<StartupItem> items = await Ui.Bg<List<StartupItem>>(delegate { return StartupManager.List(true); });
                int on = 0;
                foreach (StartupItem i in items) if (i.Enabled) on++;
                _startup.Value = on.ToString();
                _startup.Caption = "start with Windows, out of " + items.Count + " registered.";
            }
            catch { _startup.Value = "?"; _startup.Caption = "Could not read startup items"; }
        }

        async Task FillUpdates()
        {
            try
            {
                if (!Winget.IsAvailable) { _updates.Value = "n/a"; _updates.Caption = "winget is not installed on this PC."; return; }
                if (Elevation.IsElevated) { _updates.Value = "n/a"; _updates.Caption = "Checked in standard mode only (not as administrator)."; return; }
                string error = null;
                List<SoftwareUpdate> ups = await Ui.Bg<List<SoftwareUpdate>>(delegate { string err; List<SoftwareUpdate> l = Winget.ListUpgrades(CancellationToken.None, out err); error = err; return l; });
                if (error != null) { _updates.Value = "?"; _updates.Caption = error; return; }
                _updates.Value = ups.Count.ToString();
                _updates.Caption = ups.Count == 0 ? "Your apps are up to date." : (ups.Count == 1 ? "app update" : "app updates") + " available through winget.";
            }
            catch { _updates.Value = "?"; _updates.Caption = "Could not check"; }
        }

        void OnAllSpecs(object sender, RoutedEventArgs e) { Ui.Shell.Navigate("overview"); }

        void ShowSpecs(SystemSummary s)
        {
            List<KeyValue> kv = new List<KeyValue>();
            kv.Add(Kv("Device", s.Machine));
            kv.Add(Kv("Windows", s.OsName + " " + s.OsBuild));
            kv.Add(Kv("Processor", s.Cpu + "  (" + s.Cores + " cores, " + s.Threads + " threads)"));
            kv.Add(Kv("Graphics", s.Gpu));
            kv.Add(Kv("Memory", Fmt.Bytes(s.RamBytes)));
            kv.Add(Kv("BIOS", s.Bios));
            if (s.BootTime != null) kv.Add(Kv("Running for", Fmt.Span(DateTime.Now - s.BootTime.Value)));
            Specs.ItemsSource = kv;
            SubHeadline.Text = s.Machine + "  ·  " + s.OsName;
        }

        static KeyValue Kv(string k, string v)
        {
            KeyValue x = new KeyValue();
            x.Key = k; x.Value = v;
            return x;
        }

        void ShowDrives(List<DriveUsage> drives)
        {
            List<DriveBar> bars = new List<DriveBar>();
            foreach (DriveUsage d in drives)
            {
                DriveBar b = new DriveBar();
                b.Title = d.Name + (string.IsNullOrEmpty(d.Label) ? "" : "  " + d.Label);
                b.Caption = Fmt.Bytes(d.Free) + " free of " + Fmt.Bytes(d.Total);
                b.Percent = d.UsedPercent;
                b.Brush = d.UsedPercent >= 92 ? Ui.Res("Crit") : (d.UsedPercent >= 85 ? Ui.Res("Warn") : Ui.Res("AccentGradient"));
                bars.Add(b);
            }
            DriveBars.ItemsSource = bars;
        }

        void ShowHealth(List<HealthResult> health)
        {
            int score = HealthChecks.Score(health);
            ScoreText.Text = score.ToString();
            ScoreRing.Value = score;
            ScoreRing.Stroke = score >= 85 ? Ui.Res("AccentGradient") : (score >= 65 ? Ui.Res("Warn") : Ui.Res("Crit"));

            List<Finding> findings = new List<Finding>();
            int issues = 0;
            foreach (HealthResult r in health)
            {
                if (r.Status != HealthStatus.Warning && r.Status != HealthStatus.Critical) continue;
                issues++;
                Finding f = new Finding();
                f.Glyph = Ui.StatusGlyph(r.Status); f.Brush = Ui.StatusBrush(r.Status); f.Text = r.Title + ": " + r.Summary;
                findings.Add(f);
            }
            if (issues == 0)
            {
                Finding f = new Finding();
                f.Glyph = Ui.StatusGlyph(HealthStatus.Ok); f.Brush = Ui.Res("Ok");
                f.Text = health.Count + " checks passed: drives, security, updates, stability and devices.";
                findings.Add(f);
            }
            Findings.ItemsSource = findings;
            Headline.Text = issues == 0 ? "Your PC is in good shape" : (issues == 1 ? "1 thing needs your attention" : issues + " things need your attention");

            HealthResult dev = health.Find(delegate(HealthResult h) { return h.Id == "devices"; });
            if (dev != null)
            {
                _devices.Value = dev.Status == HealthStatus.Ok ? "OK" : "!";
                _devices.Caption = dev.Summary + ". Driver updates come from Windows Update only.";
            }
        }
    }
}
