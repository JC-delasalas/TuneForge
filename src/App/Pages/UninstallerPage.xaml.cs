using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TuneForge.Core;

namespace TuneForge.App.Pages
{
    public class AppRow : Observable
    {
        bool _selected;
        public InstalledApp App { get; private set; }
        public Action Changed;
        public AppRow(InstalledApp a) { App = a; }
        public string Name { get { return App.Name; } }
        public bool Selected { get { return _selected; } set { if (Set(ref _selected, value) && Changed != null) Changed(); } }
        public string SubLine
        {
            get
            {
                List<string> parts = new List<string>();
                if (!string.IsNullOrEmpty(App.Publisher)) parts.Add(App.Publisher);
                if (!string.IsNullOrEmpty(App.Version)) parts.Add(App.Version);
                parts.Add(App.Scope);
                return string.Join("  ·  ", parts.ToArray());
            }
        }
        public string SizeText { get { return App.SizeBytes > 0 ? Fmt.Bytes(App.SizeBytes) : ""; } }
        public string DateText { get { return App.InstallDate != null ? App.InstallDate.Value.ToString("yyyy-MM-dd") : ""; } }
    }

    public class LeftoverRow : Observable
    {
        bool _selected;
        readonly string _owner;
        public Leftover Item { get; private set; }

        /// <param name="owner">App name shown in front of the reason when several apps were uninstalled together.</param>
        /// <param name="allowPreselect">False when the app may still be installed: nothing is ticked for the user.</param>
        public LeftoverRow(Leftover l, string owner, bool allowPreselect)
        {
            Item = l; _owner = owner;
            _selected = allowPreselect && l.Confidence == LeftoverConfidence.VeryGood && CanSelect;
        }
        public bool Selected { get { return _selected; } set { Set(ref _selected, value); } }
        /// <summary>As administrator, folders and files are only removable where a standard-user program cannot swap them.</summary>
        bool BlockedWhileElevated { get { return Elevation.IsElevated && Item.Kind != LeftoverKind.RegistryKey && !LeftoverScanner.CanRemoveWhileElevated(Item.Path); } }
        public bool CanSelect { get { return (!Item.RequiresAdmin || Elevation.IsElevated) && !BlockedWhileElevated; } }
        public string Path { get { return Item.Path; } }
        public string Reason { get { return (_owner == null ? "" : _owner + ": ") + Item.Reason + (CanSelect ? "" : (BlockedWhileElevated ? ". Remove this one in standard mode (not as administrator)." : ". Needs administrator rights to remove.")); } }
        public string SizeText { get { return Item.Kind == LeftoverKind.RegistryKey ? "Registry" : Fmt.Bytes(Item.Size); } }
        public string ConfidenceText
        {
            get { return Item.Confidence == LeftoverConfidence.VeryGood ? "Very likely" : (Item.Confidence == LeftoverConfidence.Good ? "Likely" : "Unsure"); }
        }
        public Brush ConfidenceBrush
        {
            get { return Item.Confidence == LeftoverConfidence.VeryGood ? Ui.Res("Ok") : (Item.Confidence == LeftoverConfidence.Good ? Ui.Res("Info") : Ui.Res("Warn")); }
        }
    }

    public partial class UninstallerPage : UserControl, IPage
    {
        List<InstalledApp> _desktop = new List<InstalledApp>();
        List<InstalledApp> _store;
        List<AppRow> _rows = new List<AppRow>();
        readonly HashSet<InstalledApp> _ticked = new HashSet<InstalledApp>();
        bool _loaded, _working;
        CancellationTokenSource _waitCts;
        List<LeftoverRow> _leftovers;
        string _leftoverName;

        public UninstallerPage() { InitializeComponent(); }

        public void OnShown()
        {
            if (_loaded) return;
            _loaded = true;
            LoadDesktop();
        }

        async void LoadDesktop()
        {
            Busy.Visibility = Visibility.Visible;
            try { _desktop = await Ui.Bg<List<InstalledApp>>(InstalledApps.ListDesktop); }
            catch (Exception ex) { Ui.Shell.ShowToast("Could not list apps: " + ex.Message); }
            finally { Busy.Visibility = Visibility.Hidden; }
            ApplyFilter();
        }

        async Task LoadStoreAsync()
        {
            Busy.Visibility = Visibility.Visible;
            if (Elevation.IsElevated) Ui.Shell.ShowToast(InstalledApps.StoreElevatedMessage);
            try { _store = await Ui.Bg<List<InstalledApp>>(InstalledApps.ListStore); }
            catch (Exception ex) { _store = new List<InstalledApp>(); Ui.Shell.ShowToast("Could not list Store apps: " + ex.Message); }
            finally { Busy.Visibility = Visibility.Hidden; }
            ApplyFilter();
        }

        async void OnTabChanged(object sender, RoutedEventArgs e)
        {
            if (!_loaded) return;
            _ticked.Clear();
            if (TabStore.IsChecked == true && _store == null) { AppList.ItemsSource = null; await LoadStoreAsync(); }
            else ApplyFilter();
        }

        void OnSortChanged(object sender, RoutedEventArgs e) { if (_loaded) ApplyFilter(); }
        void OnSearchChanged(object sender, TextChangedEventArgs e) { if (_loaded) ApplyFilter(); }

        void ApplyFilter()
        {
            bool store = TabStore.IsChecked == true;
            List<InstalledApp> source = store ? (_store ?? new List<InstalledApp>()) : _desktop;
            string q = SearchBox.Text.Trim();
            List<InstalledApp> shown = new List<InstalledApp>();
            long total = 0;
            foreach (InstalledApp a in source)
            {
                total += a.SizeBytes;
                if (q.Length > 0 && (a.Name + " " + a.Publisher).IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                shown.Add(a);
            }
            if (SortSize.IsChecked == true) shown.Sort(delegate(InstalledApp a, InstalledApp b) { return b.SizeBytes.CompareTo(a.SizeBytes); });
            else if (SortDate.IsChecked == true) shown.Sort(delegate(InstalledApp a, InstalledApp b) { return (b.InstallDate ?? DateTime.MinValue).CompareTo(a.InstallDate ?? DateTime.MinValue); });
            else shown.Sort(delegate(InstalledApp a, InstalledApp b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });

            // Ticks survive searching and sorting, but only for apps that still exist.
            _ticked.RemoveWhere(delegate(InstalledApp a) { return !source.Contains(a); });
            _rows = new List<AppRow>();
            foreach (InstalledApp a in shown)
            {
                AppRow row = new AppRow(a);
                if (_ticked.Contains(a)) row.Selected = true;
                InstalledApp captured = a;
                AppRow capturedRow = row;
                row.Changed = delegate { if (capturedRow.Selected) _ticked.Add(captured); else _ticked.Remove(captured); UpdateBatchButton(); };
                _rows.Add(row);
            }
            AppList.ItemsSource = _rows;
            Summary.Text = source.Count + (store ? " Store apps" : " desktop apps") + (total > 0 ? ", about " + Fmt.Bytes(total) + " reported" : "") +
                           (store ? ". Removing one takes it off your account; you can reinstall it from the Microsoft Store." : ". Each app's own uninstaller runs first; you review leftovers before anything is removed.");
            UpdateBatchButton();
        }

        void UpdateBatchButton()
        {
            int n = _ticked.Count;
            BatchButton.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
            BatchButton.Content = "Uninstall " + n + " selected";
            BatchButton.IsEnabled = !_working;
        }

        async void OnUninstallClick(object sender, RoutedEventArgs e)
        {
            AppRow row = ((FrameworkElement)sender).DataContext as AppRow;
            if (row == null) return;
            if (_working) { Ui.Shell.ShowToast("Finish the current uninstall first."); return; }
            InstalledApp app = row.App;
            string msg = app.IsStoreApp
                ? "This removes the Store app for your account. You can reinstall it from the Microsoft Store."
                : "The app's own uninstaller will open. When it finishes, TuneForge looks for leftover files and registry keys and shows them to you first.";
            if (!await Ui.Shell.Confirm("Uninstall " + app.Name + "?", msg, "Uninstall", true)) return;
            List<InstalledApp> one = new List<InstalledApp>();
            one.Add(app);
            await UninstallMany(one);
        }

        async void OnBatchClick(object sender, RoutedEventArgs e)
        {
            if (_working) { Ui.Shell.ShowToast("Finish the current uninstall first."); return; }
            List<InstalledApp> apps = new List<InstalledApp>(_ticked);
            if (apps.Count == 0) return;
            apps.Sort(delegate(InstalledApp a, InstalledApp b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
            string names = "";
            for (int i = 0; i < apps.Count && i < 8; i++) names += "\n• " + apps[i].Name;
            if (apps.Count > 8) names += "\n• and " + (apps.Count - 8) + " more";
            if (!await Ui.Shell.Confirm("Uninstall " + apps.Count + " apps?",
                "Each app's own uninstaller runs, one after another. Answer each one as it appears. Leftovers from all of them are shown together at the end for you to review." + names,
                "Uninstall " + apps.Count, true)) return;
            await UninstallMany(apps);
        }

        /// <summary>Runs the uninstallers one at a time, then offers every leftover in a single review.</summary>
        async Task UninstallMany(List<InstalledApp> apps)
        {
            _working = true;
            UpdateBatchButton();
            List<LeftoverRow> allLeftovers = new List<LeftoverRow>();
            List<string> problems = new List<string>();
            int removed = 0;
            bool storeTouched = false;
            bool many = apps.Count > 1;

            for (int i = 0; i < apps.Count; i++)
            {
                InstalledApp app = apps[i];
                WaitTitle.Text = "Uninstalling " + app.Name + (many ? "  (" + (i + 1) + " of " + apps.Count + ")" : "") + "…";
                WaitBar.Visibility = Visibility.Visible;
                _waitCts = new CancellationTokenSource();
                CancellationToken ct = _waitCts.Token;
                string error = null;
                bool started = false;
                try
                {
                    started = await Ui.Bg<bool>(delegate
                    {
                        string err;
                        bool ok = Uninstaller.Start(app, false, ct, out err);
                        error = err;
                        if (ok && !app.IsStoreApp) Uninstaller.WaitUntilRemoved(app, 600, ct); // many uninstallers hand over to a helper process
                        return ok;
                    });
                }
                catch (Exception ex) { error = ex.Message; }
                _waitCts.Dispose(); _waitCts = null;

                if (!started) { problems.Add(app.Name + ": " + (error ?? "the uninstaller did not start")); continue; }
                if (app.IsStoreApp) { removed++; storeTouched = true; continue; }

                // Leftover scan against a fresh list of what is still installed.
                WaitTitle.Text = "Looking for leftovers from " + app.Name + "…";
                try
                {
                    List<InstalledApp> fresh = await Ui.Bg<List<InstalledApp>>(InstalledApps.ListDesktop);
                    bool stillThere = await Ui.Bg<bool>(delegate { return Uninstaller.IsStillInstalled(app); });
                    List<Leftover> found = await Ui.Bg<List<Leftover>>(delegate { return LeftoverScanner.Scan(app, fresh); });
                    _desktop = fresh;
                    if (stillThere) problems.Add(app.Name + " still appears to be installed");
                    else removed++;
                    foreach (Leftover l in found) allLeftovers.Add(new LeftoverRow(l, many ? app.Name : null, !stillThere));
                }
                catch (Exception ex) { problems.Add(app.Name + ": leftover scan failed (" + ex.Message + ")"); }
            }

            WaitBar.Visibility = Visibility.Collapsed;
            _working = false;
            _ticked.Clear();
            if (storeTouched) { _store = null; if (TabStore.IsChecked == true) await LoadStoreAsync(); }
            ApplyFilter();

            string summary = removed + (removed == 1 ? " app" : " apps") + " uninstalled.";
            if (problems.Count > 0) summary += " " + problems[0] + (problems.Count > 1 ? " (and " + (problems.Count - 1) + " more)" : "") + ".";
            if (allLeftovers.Count == 0)
            {
                Ui.Shell.ShowToast(summary + (removed > 0 ? " No leftovers found." : ""));
                return;
            }
            if (problems.Count > 0) Ui.Shell.ShowToast(summary);
            ShowLeftovers(many ? apps.Count + " apps" : apps[0].Name, allLeftovers);
        }

        void OnSkipWaitClick(object sender, RoutedEventArgs e)
        {
            if (_waitCts != null) _waitCts.Cancel();
        }

        void ShowLeftovers(string name, List<LeftoverRow> rows)
        {
            _leftoverName = name;
            _leftovers = rows;
            int preselected = 0;
            foreach (LeftoverRow r in rows) if (r.Selected) preselected++;
            LeftoverTitle.Text = "Leftovers from " + name;
            LeftoverIntro.Text = Fmt.Count(rows.Count, "item") + (rows.Count == 1 ? " was" : " were") + " left behind, " + preselected + " ticked for you. Only very likely leftovers are ticked, and nothing is ticked for an app that may still be installed. Untick anything you want to keep.";
            LeftoverList.ItemsSource = _leftovers;
            AppsView.Visibility = Visibility.Collapsed;
            LeftoverView.Visibility = Visibility.Visible;
        }

        void OnLeftoverCloseClick(object sender, RoutedEventArgs e)
        {
            LeftoverView.Visibility = Visibility.Collapsed;
            AppsView.Visibility = Visibility.Visible;
        }

        async void OnRemoveLeftoversClick(object sender, RoutedEventArgs e)
        {
            List<Leftover> chosen = new List<Leftover>();
            foreach (LeftoverRow r in _leftovers) if (r.Selected && r.CanSelect) chosen.Add(r.Item);
            if (chosen.Count == 0) { Ui.Shell.ShowToast("Nothing is selected."); return; }
            if (!await Ui.Shell.Confirm("Remove " + Fmt.Count(chosen.Count, "leftover item") + "?",
                "Files and folders go to the Recycle Bin. Registry keys are backed up to a .reg file in TuneForge's Backups folder before removal.", "Remove", true)) return;

            RemoveLeftoversButton.IsEnabled = false;
            LeftoverRemoval result = null;
            string name = _leftoverName;
            try { result = await Ui.Bg<LeftoverRemoval>(delegate { return LeftoverScanner.Remove(chosen, name); }); }
            catch (Exception ex) { Ui.Shell.ShowToast("Removal failed: " + ex.Message); }
            RemoveLeftoversButton.IsEnabled = true;
            if (result == null) return;

            OnLeftoverCloseClick(null, null);
            string text = "Removed " + Fmt.Count(result.Removed, "item") + ".";
            if (result.Failed > 0) text += " " + result.Failed + " could not be removed" + (result.Errors.Count > 0 ? ": " + result.Errors[0] : ".");
            if (result.BackupFile != null) text += " Registry backup saved in " + AppPaths.BackupDir + ".";
            Ui.Shell.ShowToast(text);
        }
    }
}
