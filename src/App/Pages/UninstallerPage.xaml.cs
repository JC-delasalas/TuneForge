using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TuneForge.Core;

namespace TuneForge.App.Pages
{
    public class AppRow
    {
        public InstalledApp App { get; private set; }
        public AppRow(InstalledApp a) { App = a; }
        public string Name { get { return App.Name; } }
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
        public Leftover Item { get; private set; }
        public LeftoverRow(Leftover l)
        {
            Item = l;
            _selected = l.Confidence == LeftoverConfidence.VeryGood && CanSelect;
        }
        public bool Selected { get { return _selected; } set { Set(ref _selected, value); } }
        public bool CanSelect { get { return !Item.RequiresAdmin || Elevation.IsElevated; } }
        public string Path { get { return Item.Path; } }
        public string Reason { get { return Item.Reason + (CanSelect ? "" : ". Needs administrator rights to remove."); } }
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
        bool _loaded, _working;
        CancellationTokenSource _waitCts;
        List<LeftoverRow> _leftovers;
        string _leftoverApp;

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

        async void LoadStore()
        {
            Busy.Visibility = Visibility.Visible;
            try { _store = await Ui.Bg<List<InstalledApp>>(InstalledApps.ListStore); }
            catch (Exception ex) { _store = new List<InstalledApp>(); Ui.Shell.ShowToast("Could not list Store apps: " + ex.Message); }
            finally { Busy.Visibility = Visibility.Hidden; }
            ApplyFilter();
        }

        void OnTabChanged(object sender, RoutedEventArgs e)
        {
            if (!_loaded) return;
            if (TabStore.IsChecked == true && _store == null) { AppList.ItemsSource = null; LoadStore(); }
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

            List<AppRow> rows = new List<AppRow>();
            foreach (InstalledApp a in shown) rows.Add(new AppRow(a));
            AppList.ItemsSource = rows;
            Summary.Text = source.Count + (store ? " Store apps" : " desktop apps") + (total > 0 ? ", about " + Fmt.Bytes(total) + " reported" : "") +
                           ". Each app's own uninstaller runs first; you review leftovers before anything is removed.";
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

            _working = true;
            WaitTitle.Text = "Uninstalling " + app.Name + "…";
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
            WaitBar.Visibility = Visibility.Collapsed;
            _waitCts.Dispose(); _waitCts = null;

            if (!started)
            {
                _working = false;
                Ui.Shell.ShowToast("Uninstall did not start: " + (error ?? "unknown error"));
                return;
            }

            if (app.IsStoreApp)
            {
                _working = false;
                Ui.Shell.ShowToast(app.Name + " was removed.");
                _store = null;
                LoadStore();
                return;
            }

            // Leftover scan against the fresh list of what is still installed.
            Busy.Visibility = Visibility.Visible;
            List<Leftover> found = new List<Leftover>();
            bool stillThere = false;
            try
            {
                List<InstalledApp> fresh = await Ui.Bg<List<InstalledApp>>(InstalledApps.ListDesktop);
                stillThere = await Ui.Bg<bool>(delegate { return Uninstaller.IsStillInstalled(app); });
                found = await Ui.Bg<List<Leftover>>(delegate { return LeftoverScanner.Scan(app, fresh); });
                _desktop = fresh;
            }
            catch (Exception ex) { Ui.Shell.ShowToast("Leftover scan failed: " + ex.Message); }
            Busy.Visibility = Visibility.Hidden;
            _working = false;
            ApplyFilter();

            if (found.Count == 0)
            {
                Ui.Shell.ShowToast(stillThere ? app.Name + " still appears to be installed. No leftovers were touched." : app.Name + " was uninstalled cleanly. No leftovers found.");
                return;
            }
            ShowLeftovers(app, found, stillThere);
        }

        void OnSkipWaitClick(object sender, RoutedEventArgs e)
        {
            if (_waitCts != null) _waitCts.Cancel();
        }

        void ShowLeftovers(InstalledApp app, List<Leftover> found, bool stillInstalled)
        {
            _leftoverApp = app.Name;
            _leftovers = new List<LeftoverRow>();
            foreach (Leftover l in found)
            {
                LeftoverRow r = new LeftoverRow(l);
                if (stillInstalled) r.Selected = false; // never pre-select when the app may still be installed
                _leftovers.Add(r);
            }
            LeftoverTitle.Text = "Leftovers from " + app.Name;
            LeftoverIntro.Text = stillInstalled
                ? "This app still appears to be installed, so nothing is pre-selected. Only remove items if you are sure the uninstall finished."
                : found.Count + " item(s) were left behind. Only the very likely ones are pre-selected. Untick anything you want to keep.";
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
            if (!await Ui.Shell.Confirm("Remove " + chosen.Count + " leftover item(s)?",
                "Files and folders go to the Recycle Bin. Registry keys are backed up to a .reg file in TuneForge's Backups folder before removal.", "Remove", true)) return;

            RemoveLeftoversButton.IsEnabled = false;
            LeftoverRemoval result = null;
            string name = _leftoverApp;
            try { result = await Ui.Bg<LeftoverRemoval>(delegate { return LeftoverScanner.Remove(chosen, name); }); }
            catch (Exception ex) { Ui.Shell.ShowToast("Removal failed: " + ex.Message); }
            RemoveLeftoversButton.IsEnabled = true;
            if (result == null) return;

            OnLeftoverCloseClick(null, null);
            string text = "Removed " + result.Removed + " item(s).";
            if (result.Failed > 0) text += " " + result.Failed + " could not be removed" + (result.Errors.Count > 0 ? ": " + result.Errors[0] : ".");
            if (result.BackupFile != null) text += " Registry backup saved in " + AppPaths.BackupDir + ".";
            Ui.Shell.ShowToast(text);
        }
    }
}
