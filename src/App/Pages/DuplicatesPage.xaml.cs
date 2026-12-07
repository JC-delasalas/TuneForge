using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using TuneForge.Core;

namespace TuneForge.App.Pages
{
    /// <summary>The heading shown above one group of identical files.</summary>
    public class DuplicateGroupView
    {
        public DuplicateGroup Group { get; private set; }
        public List<DuplicateRow> Rows { get; private set; }
        public DuplicateGroupView(DuplicateGroup g) { Group = g; Rows = new List<DuplicateRow>(); }
        public string Title
        {
            get { return (Rows.Count + " COPIES  ·  " + Fmt.Bytes(Group.Size) + " EACH  ·  " + Fmt.Bytes(Group.Size * Math.Max(0, Rows.Count - 1)) + " EXTRA").ToUpperInvariant(); }
        }
    }

    public class DuplicateRow : Observable
    {
        bool _selected;
        public DuplicateFile File { get; private set; }
        public DuplicateGroupView Group { get; private set; }
        public bool IsOldest { get; private set; }
        /// <summary>Called after the tick changed.</summary>
        public Action<DuplicateRow> Changed;

        public DuplicateRow(DuplicateFile f, DuplicateGroupView g, bool oldest) { File = f; Group = g; IsOldest = oldest; }

        public string Name { get { return File.Name; } }
        public string Path { get { return File.Path; } }
        public string Folder { get { return File.Folder; } }
        public string DateText { get { return File.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd"); } }
        public Visibility OldestVisibility { get { return IsOldest ? Visibility.Visible : Visibility.Collapsed; } }
        public bool Selected { get { return _selected; } set { if (Set(ref _selected, value) && Changed != null) Changed(this); } }
        /// <summary>Changes the tick without telling the page (used when the page itself ticks many rows).</summary>
        public void SetQuietly(bool value) { if (_selected != value) { _selected = value; Raise("Selected"); } }
    }

    public partial class DuplicatesPage : UserControl, IPage
    {
        const int MaxGroupsShown = 150;

        readonly List<ScopeChoice> _scopes = new List<ScopeChoice>();
        List<DuplicateGroupView> _groups = new List<DuplicateGroupView>();
        CancellationTokenSource _cts;
        int _hiddenGroups;
        long _hiddenWasted;

        public ObservableCollection<DuplicateRow> Rows { get; private set; }

        public DuplicatesPage()
        {
            Rows = new ObservableCollection<DuplicateRow>();
            DataContext = this;
            InitializeComponent();
            AddScope("Downloads", System.IO.Path.Combine(LargeFileFinder.ProfileRoot, "Downloads"), true);
            AddScope("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), false);
            AddScope("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), false);
            AddScope("All my files", LargeFileFinder.ProfileRoot, false);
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
            if (Ui.Shell.AutoRun && _groups.Count == 0 && _cts == null) Scan();
        }

        void OnChooseFolderClick(object sender, RoutedEventArgs e)
        {
            string chosen = FolderPicker.Pick(Ui.Shell, "Choose a folder to look for duplicates in");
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
            long min = (Size100.IsChecked == true ? 100L : (Size10.IsChecked == true ? 10L : 1L)) * 1024 * 1024;
            _cts = new CancellationTokenSource();
            CancellationToken ct = _cts.Token;
            ScanButton.Content = "Stop";
            Busy.Visibility = Visibility.Visible;
            Rows.Clear(); _groups = new List<DuplicateGroupView>();
            UpdateSelection();
            Summary.Text = "Looking through " + scope.Label + "…";
            SelectedLine.Text = "Comparing reads the files but changes nothing.";
            string root = scope.Root;
            List<DuplicateGroup> found = new List<DuplicateGroup>();
            try
            {
                found = await Ui.Bg<List<DuplicateGroup>>(delegate
                {
                    return DuplicateFinder.Scan(root, min, ct, delegate(string what)
                    {
                        Dispatcher.BeginInvoke(new Action(delegate { if (_cts != null) Summary.Text = what; }));
                    });
                });
            }
            catch (Exception ex) { Ui.Shell.ShowToast("The scan stopped: " + ex.Message); }
            bool stopped = ct.IsCancellationRequested;
            _cts.Dispose(); _cts = null;
            ScanButton.Content = "Scan";
            Busy.Visibility = Visibility.Hidden;

            long wasted = 0;
            _hiddenGroups = 0; _hiddenWasted = 0;
            foreach (DuplicateGroup g in found)
            {
                wasted += g.Wasted;
                if (_groups.Count >= MaxGroupsShown) { _hiddenGroups++; _hiddenWasted += g.Wasted; continue; } // largest first, so the rest matter least
                DuplicateGroupView view = new DuplicateGroupView(g);
                for (int i = 0; i < g.Files.Count; i++)
                {
                    DuplicateRow row = new DuplicateRow(g.Files[i], view, i == 0);
                    row.Changed = OnRowChanged;
                    view.Rows.Add(row);
                    Rows.Add(row);
                }
                _groups.Add(view);
            }
            if (stopped) Summary.Text = "Stopped. Nothing is listed, because a half-finished comparison cannot be trusted.";
            else if (found.Count == 0) Summary.Text = "No duplicate files of " + SizeLabel() + " or more in " + scope.Label + ".";
            else Summary.Text = Fmt.Count(found.Count, "group") + " of identical files in " + scope.Label + ". The extra copies take " + Fmt.Bytes(wasted) + "." +
                                (_hiddenGroups > 0 ? " Showing the " + MaxGroupsShown + " groups that take most space; scan again afterwards for the other " + _hiddenGroups + " (" + Fmt.Bytes(_hiddenWasted) + ")." : "");
            UpdateSelection();
        }

        string SizeLabel() { return Size100.IsChecked == true ? "100 MB" : (Size10.IsChecked == true ? "10 MB" : "1 MB"); }

        void OnRowChanged(DuplicateRow row)
        {
            if (row.Selected)
            {
                // Never every copy: if this tick completed the group, take it back.
                bool all = true;
                foreach (DuplicateRow r in row.Group.Rows) if (!r.Selected) all = false;
                if (all)
                {
                    Dispatcher.BeginInvoke(new Action(delegate { row.SetQuietly(false); UpdateSelection(); }));
                    Ui.Shell.ShowToast("One copy has to stay. Untick another copy first if this is the one you want to remove.");
                    return;
                }
            }
            UpdateSelection();
        }

        void UpdateSelection()
        {
            long bytes = 0; int n = 0;
            foreach (DuplicateRow r in Rows) if (r.Selected) { n++; bytes += r.File.Size; }
            bool idle = _cts == null;
            PickButton.IsEnabled = idle && Rows.Count > 0;
            ClearButton.IsEnabled = idle && n > 0;
            RecycleButton.IsEnabled = idle && n > 0 && !Elevation.IsElevated;
            if (Rows.Count == 0) return;
            SelectedLine.Text = Elevation.IsElevated ? "Moving files to the Recycle Bin works in standard mode only (not as administrator)."
                : (n == 0 ? "Nothing ticked. Tick the copies you do not need; nothing is ticked for you." : Fmt.Count(n, "copy", "copies") + " ticked, " + Fmt.Bytes(bytes) + ".");
        }

        void OnPickClick(object sender, RoutedEventArgs e)
        {
            foreach (DuplicateGroupView g in _groups)
                for (int i = 0; i < g.Rows.Count; i++) g.Rows[i].SetQuietly(i > 0); // keep the oldest, which is first
            UpdateSelection();
        }

        void OnClearClick(object sender, RoutedEventArgs e)
        {
            foreach (DuplicateRow r in Rows) r.SetQuietly(false);
            UpdateSelection();
        }

        void OnShowClick(object sender, RoutedEventArgs e)
        {
            DuplicateRow row = ((FrameworkElement)sender).DataContext as DuplicateRow;
            if (row == null) return;
            if (!File.Exists(row.Path)) { Ui.Shell.ShowToast("That file is no longer there."); return; }
            ProcessRunner.ShellOpen(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "/select,\"" + row.Path + "\"");
        }

        async void OnRecycleClick(object sender, RoutedEventArgs e)
        {
            List<string> chosen = new List<string>();
            long bytes = 0;
            foreach (DuplicateRow r in Rows) if (r.Selected) { chosen.Add(r.Path); bytes += r.File.Size; }
            if (chosen.Count == 0) return;
            string names = "";
            for (int i = 0; i < chosen.Count && i < 6; i++) names += "\n• " + System.IO.Path.GetFileName(chosen[i]);
            if (chosen.Count > 6) names += "\n• and " + (chosen.Count - 6) + " more";
            if (!await Ui.Shell.Confirm("Move " + Fmt.Count(chosen.Count, "copy", "copies") + " to the Recycle Bin?",
                Fmt.Bytes(bytes) + " in total. At least one identical copy of each file stays where it is, and the ticked ones can be restored from the Recycle Bin until you empty it." + names,
                "Move to Recycle Bin", true)) return;

            List<DuplicateGroup> groups = new List<DuplicateGroup>();
            foreach (DuplicateGroupView g in _groups) groups.Add(g.Group);
            RecycleButton.IsEnabled = false;
            Busy.Visibility = Visibility.Visible;
            RecycleResult result = null;
            try { result = await Ui.Bg<RecycleResult>(delegate { return DuplicateFinder.Recycle(groups, chosen); }); }
            catch (Exception ex) { Ui.Shell.ShowToast("Could not move the files: " + ex.Message); }
            Busy.Visibility = Visibility.Hidden;
            if (result != null)
            {
                // Drop what is gone, and any group that no longer has two copies to show.
                foreach (DuplicateGroupView g in new List<DuplicateGroupView>(_groups))
                {
                    g.Rows.RemoveAll(delegate(DuplicateRow r) { if (File.Exists(r.Path)) return false; Rows.Remove(r); return true; });
                    if (g.Rows.Count < 2)
                    {
                        foreach (DuplicateRow r in g.Rows) Rows.Remove(r);
                        _groups.Remove(g);
                    }
                }
                Ui.Shell.ShowToast("Moved " + Fmt.Count(result.Moved, "copy", "copies") + ", " + Fmt.Bytes(result.Bytes) + ", to the Recycle Bin." +
                                   (result.Refused.Count > 0 ? " " + result.Refused.Count + " could not be moved and were left in place." : ""));
                Summary.Text = _groups.Count == 0 ? "No duplicates left in this list." : Fmt.Count(_groups.Count, "group") + " of identical files left in this list.";
                System.Windows.Data.CollectionViewSource view = (System.Windows.Data.CollectionViewSource)Resources["Grouped"];
                if (view.View != null) view.View.Refresh(); // so the headings count the copies that are left
            }
            UpdateSelection();
        }
    }
}
