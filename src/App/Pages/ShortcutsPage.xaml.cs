using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using TuneForge.Core;

namespace TuneForge.App.Pages
{
    public class ShortcutRow : Observable
    {
        bool _selected;
        public BrokenShortcut Shortcut { get; private set; }
        public Action Changed;
        public ShortcutRow(BrokenShortcut s) { Shortcut = s; }
        public string Name { get { return Shortcut.Name; } }
        public string Path { get { return Shortcut.Path; } }
        public string Location { get { return Shortcut.Location; } }
        public string Target { get { return Shortcut.Target; } }
        public string TargetText { get { return "Missing: " + Shortcut.Target; } }
        public Visibility AdminVisibility { get { return Shortcut.AllUsers ? Visibility.Visible : Visibility.Collapsed; } }
        public bool Selected { get { return _selected; } set { if (Set(ref _selected, value) && Changed != null) Changed(); } }
        public void SetQuietly(bool value) { if (_selected != value) { _selected = value; Raise("Selected"); } }
    }

    public partial class ShortcutsPage : UserControl, IPage
    {
        List<ShortcutRow> _rows = new List<ShortcutRow>();
        bool _scanned, _busy;

        public ShortcutsPage() { InitializeComponent(); }

        public void OnShown()
        {
            // The scan takes a couple of seconds and changes nothing, so it runs by itself the first time.
            if (!_scanned && !_busy) Scan();
        }

        void OnScanClick(object sender, RoutedEventArgs e) { if (!_busy) Scan(); }

        async void Scan()
        {
            _busy = true; _scanned = true;
            ScanButton.IsEnabled = false;
            Busy.Visibility = Visibility.Visible;
            Summary.Text = "Looking at the Desktop and the Start menu…";
            SelectedLine.Text = "Read-only. Nothing is changed.";
            List<BrokenShortcut> found = new List<BrokenShortcut>();
            try { found = await Ui.Bg<List<BrokenShortcut>>(delegate { return ShortcutFinder.Scan(CancellationToken.None); }); }
            catch (Exception ex) { Ui.Shell.ShowToast("The scan stopped: " + ex.Message); }
            _busy = false;
            ScanButton.IsEnabled = true;
            Busy.Visibility = Visibility.Hidden;

            _rows = new List<ShortcutRow>();
            foreach (BrokenShortcut b in found)
            {
                ShortcutRow r = new ShortcutRow(b);
                r.Changed = UpdateSelection;
                _rows.Add(r);
            }
            ShortcutList.ItemsSource = _rows;
            Summary.Text = _rows.Count == 0 ? "No broken shortcuts on the Desktop or in the Start menu." : Fmt.Count(_rows.Count, "broken shortcut") + " found.";
            UpdateSelection();
        }

        void UpdateSelection()
        {
            int n = 0, admin = 0;
            foreach (ShortcutRow r in _rows) if (r.Selected) { n++; if (r.Shortcut.AllUsers) admin++; }
            AllButton.IsEnabled = !_busy && _rows.Count > 0;
            RemoveButton.IsEnabled = !_busy && n > 0;
            if (_rows.Count == 0) { SelectedLine.Text = "Read-only. Nothing is changed."; return; }
            SelectedLine.Text = n == 0 ? "Nothing ticked. Your own shortcuts go to the Recycle Bin; ones every account sees need administrator rights and are deleted."
                : Fmt.Count(n, "shortcut") + " ticked" + (admin > 0 ? ", " + admin + " of them for all users" : "") + ".";
        }

        void OnAllClick(object sender, RoutedEventArgs e)
        {
            bool any = false;
            foreach (ShortcutRow r in _rows) if (!r.Selected) any = true;
            foreach (ShortcutRow r in _rows) r.SetQuietly(any); // a second press unticks everything again
            UpdateSelection();
        }

        void OnShowClick(object sender, RoutedEventArgs e)
        {
            ShortcutRow row = ((FrameworkElement)sender).DataContext as ShortcutRow;
            if (row == null) return;
            if (!File.Exists(row.Path)) { Ui.Shell.ShowToast("That shortcut is no longer there."); return; }
            ProcessRunner.ShellOpen(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "/select,\"" + row.Path + "\"");
        }

        async void OnRemoveClick(object sender, RoutedEventArgs e)
        {
            List<string> chosen = new List<string>();
            foreach (ShortcutRow r in _rows) if (r.Selected) chosen.Add(r.Path);
            if (chosen.Count == 0) return;
            string names = "";
            for (int i = 0; i < chosen.Count && i < 6; i++) names += "\n• " + System.IO.Path.GetFileNameWithoutExtension(chosen[i]);
            if (chosen.Count > 6) names += "\n• and " + (chosen.Count - 6) + " more";
            if (!await Ui.Shell.Confirm("Remove " + Fmt.Count(chosen.Count, "broken shortcut") + "?",
                "Only the shortcuts are removed; they point at things that are no longer there. Each one is checked again first." + names, "Remove", true)) return;

            _busy = true;
            RemoveButton.IsEnabled = false;
            Busy.Visibility = Visibility.Visible;
            ShortcutRemoveResult result = null;
            try { result = await Ui.Bg<ShortcutRemoveResult>(delegate { return ShortcutFinder.Remove(chosen); }); }
            catch (Exception ex) { Ui.Shell.ShowToast("Could not remove the shortcuts: " + ex.Message); }
            _busy = false;
            Busy.Visibility = Visibility.Hidden;
            if (result != null)
            {
                _rows.RemoveAll(delegate(ShortcutRow r) { return !File.Exists(r.Path); });
                ShortcutList.ItemsSource = null; ShortcutList.ItemsSource = _rows;
                string text = "Removed " + Fmt.Count(result.Removed, "shortcut") + ".";
                if (result.NeedStandard > 0) text += " " + result.NeedStandard + " of your own are removed in standard mode (not as administrator).";
                if (result.Refused.Count > 0) text += " " + result.Refused.Count + " were left in place.";
                Summary.Text = _rows.Count == 0 ? "No broken shortcuts left." : Fmt.Count(_rows.Count, "broken shortcut") + " left.";
                UpdateSelection();
                if (result.NeedAdmin > 0)
                {
                    Ui.Shell.ShowToast(text);
                    await Ui.Shell.EnsureAdmin("Removing " + Fmt.Count(result.NeedAdmin, "shortcut") + " that every account sees");
                    return;
                }
                Ui.Shell.ShowToast(text);
            }
            UpdateSelection();
        }
    }
}
