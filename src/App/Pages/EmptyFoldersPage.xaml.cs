using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using TuneForge.Core;

namespace TuneForge.App.Pages
{
    public class EmptyFolderRow : Observable
    {
        bool _selected;
        public string Path { get; private set; }
        public Action Changed;
        public EmptyFolderRow(string path) { Path = path; }
        public string Name { get { return System.IO.Path.GetFileName(Path); } }
        public string Parent { get { return System.IO.Path.GetDirectoryName(Path); } }
        public bool Selected { get { return _selected; } set { if (Set(ref _selected, value) && Changed != null) Changed(); } }
        public void SetQuietly(bool value) { if (_selected != value) { _selected = value; Raise("Selected"); } }
    }

    public partial class EmptyFoldersPage : UserControl, IPage
    {
        readonly List<ScopeChoice> _scopes = new List<ScopeChoice>();
        List<EmptyFolderRow> _rows = new List<EmptyFolderRow>();
        CancellationTokenSource _cts;

        public EmptyFoldersPage()
        {
            InitializeComponent();
            AddScope("All my files", LargeFileFinder.ProfileRoot, true);
            AddScope("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), false);
            AddScope("Downloads", System.IO.Path.Combine(LargeFileFinder.ProfileRoot, "Downloads"), false);
            string start = Ui.Shell.StartFolder;
            if (start != null)
            {
                foreach (ScopeChoice s in _scopes) s.Selected = false;
                AddScope(System.IO.Path.GetFileName(start.TrimEnd('\\')), start, true);
            }
            Scopes.ItemsSource = _scopes;
        }

        void AddScope(string label, string root, bool selected)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;
            ScopeChoice s = new ScopeChoice();
            s.Label = label; s.Root = root; s.Selected = selected;
            _scopes.Add(s);
        }

        public void OnShown()
        {
            if (Ui.Shell.AutoRun && _rows.Count == 0 && _cts == null) Scan();
        }

        void OnChooseFolderClick(object sender, RoutedEventArgs e)
        {
            string chosen = FolderPicker.Pick(Ui.Shell, "Choose a folder to look for empty folders in");
            if (chosen == null) return;
            foreach (ScopeChoice s in _scopes) s.Selected = false;
            ScopeChoice mine = new ScopeChoice();
            mine.Label = System.IO.Path.GetFileName(chosen.TrimEnd('\\')); mine.Root = chosen; mine.Selected = true;
            if (mine.Label.Length == 0) mine.Label = chosen;
            _scopes.Add(mine);
            Scopes.ItemsSource = null; Scopes.ItemsSource = _scopes;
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
            _rows = new List<EmptyFolderRow>();
            FolderList.ItemsSource = _rows;
            UpdateSelection();
            Summary.Text = "Looking through " + scope.Label + "…";
            SelectedLine.Text = "Read-only. Nothing is changed.";
            string root = scope.Root;
            List<string> found = new List<string>();
            try
            {
                found = await Ui.Bg<List<string>>(delegate
                {
                    return EmptyFolderFinder.Scan(root, ct, delegate(int seen)
                    {
                        Dispatcher.BeginInvoke(new Action(delegate { if (_cts != null) Summary.Text = "Looking through " + scope.Label + "… " + seen.ToString("N0") + " folders checked"; }));
                    });
                });
            }
            catch (Exception ex) { Ui.Shell.ShowToast("The scan stopped: " + ex.Message); }
            bool stopped = ct.IsCancellationRequested;
            _cts.Dispose(); _cts = null;
            ScanButton.Content = "Scan";
            Busy.Visibility = Visibility.Hidden;

            if (stopped) found = new List<string>(); // a folder is only known to be empty once everything under it was looked at
            foreach (string path in found)
            {
                EmptyFolderRow r = new EmptyFolderRow(path);
                r.Changed = UpdateSelection;
                _rows.Add(r);
            }
            FolderList.ItemsSource = null; FolderList.ItemsSource = _rows;
            Summary.Text = stopped ? "Stopped. Nothing is listed, because a half-finished search cannot tell which folders are empty."
                : (_rows.Count == 0 ? "No empty folders in " + scope.Label + "." : Fmt.Count(_rows.Count, "empty folder") + " in " + scope.Label + ".");
            UpdateSelection();
        }

        void UpdateSelection()
        {
            int n = 0;
            foreach (EmptyFolderRow r in _rows) if (r.Selected) n++;
            bool idle = _cts == null;
            AllButton.IsEnabled = idle && _rows.Count > 0;
            ClearButton.IsEnabled = idle && n > 0;
            RecycleButton.IsEnabled = idle && n > 0 && !Elevation.IsElevated;
            if (_rows.Count == 0) return;
            SelectedLine.Text = Elevation.IsElevated ? "Moving folders to the Recycle Bin works in standard mode only (not as administrator)."
                : (n == 0 ? "Nothing ticked. A program may expect one of these to exist, so look before you tick." : Fmt.Count(n, "folder") + " ticked.");
        }

        void OnAllClick(object sender, RoutedEventArgs e) { foreach (EmptyFolderRow r in _rows) r.SetQuietly(true); UpdateSelection(); }
        void OnClearClick(object sender, RoutedEventArgs e) { foreach (EmptyFolderRow r in _rows) r.SetQuietly(false); UpdateSelection(); }

        void OnShowClick(object sender, RoutedEventArgs e)
        {
            EmptyFolderRow row = ((FrameworkElement)sender).DataContext as EmptyFolderRow;
            if (row == null) return;
            if (!Directory.Exists(row.Path)) { Ui.Shell.ShowToast("That folder is no longer there."); return; }
            ProcessRunner.ShellOpen(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "/select,\"" + row.Path + "\"");
        }

        async void OnRecycleClick(object sender, RoutedEventArgs e)
        {
            List<string> chosen = new List<string>();
            foreach (EmptyFolderRow r in _rows) if (r.Selected) chosen.Add(r.Path);
            if (chosen.Count == 0) return;
            string names = "";
            for (int i = 0; i < chosen.Count && i < 6; i++) names += "\n• " + chosen[i];
            if (chosen.Count > 6) names += "\n• and " + (chosen.Count - 6) + " more";
            if (!await Ui.Shell.Confirm("Move " + Fmt.Count(chosen.Count, "empty folder") + " to the Recycle Bin?",
                "Each one is checked again first and left alone if anything has been put in it since the scan. They can be restored from the Recycle Bin." + names,
                "Move to Recycle Bin", true)) return;

            RecycleButton.IsEnabled = false;
            Busy.Visibility = Visibility.Visible;
            RecycleResult result = null;
            try { result = await Ui.Bg<RecycleResult>(delegate { return EmptyFolderFinder.Recycle(chosen); }); }
            catch (Exception ex) { Ui.Shell.ShowToast("Could not move the folders: " + ex.Message); }
            Busy.Visibility = Visibility.Hidden;
            if (result != null)
            {
                _rows.RemoveAll(delegate(EmptyFolderRow r) { return !Directory.Exists(r.Path); });
                FolderList.ItemsSource = null; FolderList.ItemsSource = _rows;
                Ui.Shell.ShowToast("Moved " + Fmt.Count(result.Moved, "empty folder") + " to the Recycle Bin." +
                                   (result.Refused.Count > 0 ? " " + result.Refused.Count + " were left in place (no longer empty, or not yours to remove)." : ""));
                Summary.Text = _rows.Count == 0 ? "No empty folders left in this list." : Fmt.Count(_rows.Count, "empty folder") + " left in this list.";
            }
            UpdateSelection();
        }
    }
}
