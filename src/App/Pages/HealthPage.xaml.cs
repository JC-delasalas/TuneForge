using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TuneForge.Core;

namespace TuneForge.App.Pages
{
    public class HealthRow
    {
        readonly HealthResult _r;
        public HealthRow(HealthResult r) { _r = r; }
        public string Title { get { return _r.Title; } }
        public string Summary { get { return _r.Summary; } }
        public string Detail { get { return _r.Detail; } }
        public string Glyph { get { return Ui.StatusGlyph(_r.Status); } }
        public Brush Brush { get { return Ui.StatusBrush(_r.Status); } }
        public Brush SummaryBrush { get { return _r.Status == HealthStatus.Ok ? Ui.Res("TextDim") : Ui.StatusBrush(_r.Status); } }
        public Visibility DetailVisibility { get { return string.IsNullOrEmpty(_r.Detail) ? Visibility.Collapsed : Visibility.Visible; } }
        public string FixLabel { get { return _r.FixLabel; } }
        public string FixTarget { get { return _r.FixTarget; } }
        public Visibility FixVisibility { get { return string.IsNullOrEmpty(_r.FixTarget) ? Visibility.Collapsed : Visibility.Visible; } }
    }

    /// <summary>Shared helper: a console box that streams lines from a long-running tool.</summary>
    public class ConsoleSink
    {
        readonly TextBox _box;
        public ConsoleSink(TextBox box) { _box = box; }

        public void Clear() { _box.Clear(); _box.Visibility = Visibility.Visible; }

        public void Line(string line)
        {
            if (line == null) return;
            string t = line.TrimEnd();
            if (t.Length == 0) return;
            _box.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (_box.Text.Length > 60000) _box.Text = _box.Text.Substring(30000);
                _box.AppendText(t + Environment.NewLine);
                _box.ScrollToEnd();
            }));
        }
    }

    public partial class HealthPage : UserControl, IPage
    {
        readonly ObservableCollection<HealthRow> _rows = new ObservableCollection<HealthRow>();
        bool _loaded, _busy;
        CancellationTokenSource _cts;
        ConsoleSink _console;

        public HealthPage()
        {
            InitializeComponent();
            Results.ItemsSource = _rows;
            _console = new ConsoleSink(Output);
        }

        public void OnShown()
        {
            if (_loaded) return;
            _loaded = true;
            Run();
        }

        void OnRunClick(object sender, RoutedEventArgs e) { Run(); }
        void OnFixClick(object sender, RoutedEventArgs e) { Ui.OpenTarget(((Button)sender).Tag as string); }
        void OnCancelClick(object sender, RoutedEventArgs e) { if (_cts != null) _cts.Cancel(); }

        async void Run()
        {
            if (_busy) return;
            _busy = true;
            RunButton.IsEnabled = false;
            Busy.Visibility = Visibility.Visible;
            _rows.Clear();
            try
            {
                List<HealthResult> results = await Ui.Bg<List<HealthResult>>(delegate
                {
                    return HealthChecks.RunAll(delegate(HealthResult r)
                    {
                        Dispatcher.BeginInvoke(new Action(delegate { _rows.Add(new HealthRow(r)); }));
                    });
                });
                int attention = 0;
                foreach (HealthResult r in results) if (r.Status == HealthStatus.Warning || r.Status == HealthStatus.Critical) attention++;
                Summary.Text = "Score " + HealthChecks.Score(results) + " of 100. " +
                               (attention == 0 ? "All " + results.Count + " checks passed." : attention + " of " + results.Count + " checks need attention.") +
                               " Last run " + DateTime.Now.ToString("HH:mm") + ".";
            }
            catch (Exception ex) { Summary.Text = "The checks could not finish: " + ex.Message; }
            finally
            {
                _busy = false;
                RunButton.IsEnabled = true;
                Busy.Visibility = Visibility.Hidden;
            }
        }

        async void OnIntegrityClick(object sender, RoutedEventArgs e)
        {
            string mode = (string)((Button)sender).Tag;
            if (_cts != null) { Ui.Shell.ShowToast("A system file task is already running."); return; }
            if (!await Ui.Shell.EnsureAdmin("Checking Windows system files")) return;
            if (mode == "repair" && !await Ui.Shell.Confirm("Repair Windows files?",
                "This runs DISM /RestoreHealth (downloads clean files from Windows Update if needed) and then SFC /scannow. It is safe, but can take 30 minutes or more. Keep the PC plugged in.", "Start repair", false)) return;

            _cts = new CancellationTokenSource();
            CancellationToken ct = _cts.Token;
            CancelButton.Visibility = Visibility.Visible;
            _console.Clear();
            Busy.Visibility = Visibility.Visible;
            try
            {
                ProcessResult r = await Ui.Bg<ProcessResult>(delegate
                {
                    Action<string> sink = _console.Line;
                    switch (mode)
                    {
                        case "check": return Maintenance.DismCheckHealth(sink, ct);
                        case "scan": return Maintenance.DismScanHealth(sink, ct);
                        case "sfc": return Maintenance.Sfc(false, sink, ct);
                        default:
                            ProcessResult d = Maintenance.DismRestoreHealth(sink, ct);
                            if (ct.IsCancellationRequested) return d;
                            sink("");
                            sink("---- System File Checker ----");
                            return Maintenance.Sfc(true, sink, ct);
                    }
                });
                if (r.TimedOut) Ui.Shell.ShowToast("Stopped.");
                else if (!r.Started) Ui.Shell.ShowToast("Could not start the tool: " + r.Output);
                else Ui.Shell.ShowToast(r.ExitCode == 0 ? "Finished. See the output for the result." : "Finished with exit code " + r.ExitCode + ". See the output.");
            }
            finally
            {
                _cts.Dispose(); _cts = null;
                CancelButton.Visibility = Visibility.Collapsed;
                Busy.Visibility = _busy ? Visibility.Visible : Visibility.Hidden;
            }
        }
    }
}
