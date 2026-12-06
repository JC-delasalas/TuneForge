using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using TuneForge.Core;

namespace TuneForge.App.Pages
{
    public class ScopeChoice : Observable
    {
        bool _selected;
        public string Label { get; set; }
        public string Root { get; set; }
        public bool Selected { get { return _selected; } set { Set(ref _selected, value); } }
    }

    public class LargeFileRow : Observable
    {
        bool _selected;
        public LargeFile File { get; private set; }
        public Action Changed;
        public LargeFileRow(LargeFile f) { File = f; }
        public string Name { get { return File.Name; } }
        public string Path { get { return File.Path; } }
        public string Folder { get { return File.Folder; } }
        public string SizeText { get { return Fmt.Bytes(File.Size); } }
        public string DateText { get { return File.Modified.ToString("yyyy-MM-dd"); } }
        public bool Selected { get { return _selected; } set { if (Set(ref _selected, value) && Changed != null) Changed(); } }
    }

    public partial class LargeFilesPage : UserControl, IPage
    {
        readonly List<ScopeChoice> _scopes = new List<ScopeChoice>();
        List<LargeFileRow> _rows = new List<LargeFileRow>();
        CancellationTokenSource _cts;
        bool _loaded;
        int _minMb = 500;

        public LargeFilesPage()
        {
            InitializeComponent();
            ScopeChoice mine = new ScopeChoice();
            mine.Label = "My files"; mine.Root = LargeFileFinder.ProfileRoot; mine.Selected = true;
            _scopes.Add(mine);
            foreach (DriveUsage d in SystemInfo.Drives())
            {
                ScopeChoice s = new ScopeChoice();
                s.Label = "Drive " + d.Name; s.Root = d.Name + "\\";
                _scopes.Add(s);
            }
            Scopes.ItemsSource = _scopes;

            _minMb = Settings.LargeFileMinMb;
            if (_minMb <= 100) Size100.IsChecked = true; else if (_minMb >= 1000) Size1000.IsChecked = true; else Size500.IsChecked = true;
            _loaded = true;
        }

        public void OnShown()
        {
            if (Ui.Shell.AutoRun && _rows.Count == 0 && _cts == null) Scan();
        }

        void OnSizeChanged(object sender, RoutedEventArgs e)
        {
            int mb;
            if (!int.TryParse(Convert.ToString(((RadioButton)sender).Tag), out mb)) return;
            _minMb = mb;
            if (_loaded) Settings.LargeFileMinMb = mb; // remembered for next time
        }

        void OnScanClick(object sender, RoutedEventArgs e)
        {
            if (_cts != null) { _cts.Cancel(); return; }
            Scan();
        }

        async void Scan()
        {
            ScopeChoice scope = _scopes.Find(delegate(ScopeChoice s) { return s.Selected; }) ?? _scopes[0];
            _cts = new CancellationTokenSource();
            CancellationToken ct = _cts.Token;
            ScanButton.Content = "Stop";
            Busy.Visibility = Visibility.Visible;
            RecycleButton.IsEnabled = false;
            Summary.Text = "Looking through " + scope.Label + "…";
            SelectedLine.Text = "Read-only. Nothing is changed.";
            long min = (long)_minMb * 1024 * 1024;
            string root = scope.Root;
            List<LargeFile> found = new List<LargeFile>();
            try
            {
                found = await Ui.Bg<List<LargeFile>>(delegate
                {
                    return LargeFileFinder.Scan(root, min, 200, ct, delegate(int seen)
                    {
                        Dispatcher.BeginInvoke(new Action(delegate { if (_cts != null) Summary.Text = "Looking through " + scope.Label + "… " + seen.ToString("N0") + " files checked"; }));
                    });
                });
            }
            catch (Exception ex) { Ui.Shell.ShowToast("The scan stopped: " + ex.Message); }
            bool stopped = ct.IsCancellationRequested;
            _cts.Dispose(); _cts = null;
            ScanButton.Content = "Scan";
            Busy.Visibility = Visibility.Hidden;

            _rows = new List<LargeFileRow>();
            long total = 0;
            foreach (LargeFile f in found)
            {
                LargeFileRow r = new LargeFileRow(f);
                r.Changed = UpdateSelection;
                _rows.Add(r);
                total += f.Size;
            }
            FileList.ItemsSource = _rows;
            Summary.Text = _rows.Count == 0
                ? (stopped ? "Stopped before any large file was found." : "No personal files of " + SizeLabel() + " or more in " + scope.Label + ".")
                : _rows.Count + (_rows.Count == 200 ? " largest" : "") + " files of " + SizeLabel() + " or more in " + scope.Label + ", " + Fmt.Bytes(total) + " in total" + (stopped ? " (scan stopped early)" : "") + ".";
            UpdateSelection();
        }

        string SizeLabel() { return _minMb >= 1000 ? "1 GB" : _minMb + " MB"; }

        void UpdateSelection()
        {
            long bytes = 0; int n = 0;
            foreach (LargeFileRow r in _rows) if (r.Selected) { n++; bytes += r.File.Size; }
            SelectedLine.Text = n == 0 ? "Nothing selected. Tick the files you no longer need." : n + " selected, " + Fmt.Bytes(bytes);
            RecycleButton.IsEnabled = n > 0 && _cts == null && !Elevation.IsElevated;
            if (Elevation.IsElevated) SelectedLine.Text = "Moving files to the Recycle Bin works in standard mode only (not as administrator).";
        }

        void OnShowClick(object sender, RoutedEventArgs e)
        {
            LargeFileRow row = ((FrameworkElement)sender).DataContext as LargeFileRow;
            if (row == null) return;
            if (!File.Exists(row.Path)) { Ui.Shell.ShowToast("That file is no longer there."); return; }
            ProcessRunner.ShellOpen(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "/select,\"" + row.Path + "\"");
        }

        async void OnRecycleClick(object sender, RoutedEventArgs e)
        {
            List<LargeFile> chosen = new List<LargeFile>();
            long bytes = 0;
            foreach (LargeFileRow r in _rows) if (r.Selected) { chosen.Add(r.File); bytes += r.File.Size; }
            if (chosen.Count == 0) return;
            string names = "";
            for (int i = 0; i < chosen.Count && i < 6; i++) names += "\n• " + chosen[i].Name;
            if (chosen.Count > 6) names += "\n• and " + (chosen.Count - 6) + " more";
            if (!await Ui.Shell.Confirm("Move " + Fmt.Count(chosen.Count, "file") + " to the Recycle Bin?",
                "These are your own files, " + Fmt.Bytes(bytes) + " in total. They stay in the Recycle Bin until you empty it, so you can restore them. " +
                "If a file is too big for the Recycle Bin, Windows will ask you before deleting it." + names, "Move to Recycle Bin", true)) return;

            RecycleButton.IsEnabled = false;
            Busy.Visibility = Visibility.Visible;
            RecycleResult result = null;
            try { result = await Ui.Bg<RecycleResult>(delegate { return LargeFileFinder.Recycle(chosen); }); }
            catch (Exception ex) { Ui.Shell.ShowToast("Could not move the files: " + ex.Message); }
            Busy.Visibility = Visibility.Hidden;
            if (result != null)
            {
                _rows.RemoveAll(delegate(LargeFileRow r) { return !File.Exists(r.Path); });
                FileList.ItemsSource = null; FileList.ItemsSource = _rows;
                Ui.Shell.ShowToast("Moved " + Fmt.Count(result.Moved, "file") + ", " + Fmt.Bytes(result.Bytes) + ", to the Recycle Bin." +
                                   (result.Refused.Count > 0 ? " " + result.Refused.Count + " could not be moved and were left in place." : ""));
            }
            UpdateSelection();
        }
    }
}
