using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using TuneForge.Core;

namespace TuneForge.App.Pages
{
    public class StartupRow : Observable
    {
        public StartupItem Item { get; private set; }
        public StartupRow(StartupItem i) { Item = i; }
        public string Name { get { return Item.Name; } }
        public string Publisher { get { return Item.Publisher; } }
        public string Command { get { return Item.Command; } }
        public string Location { get { return Item.Location; } }
        public bool Enabled { get { return Item.Enabled; } }
        public string ToggleTip { get { return Item.RequiresAdmin && !Elevation.IsElevated ? "Changing this entry needs administrator rights" : (Item.Enabled ? "Starts with Windows" : "Does not start with Windows"); } }
        public void Refresh() { Raise("Enabled"); Raise("ToggleTip"); }
    }

    public partial class StartupPage : UserControl, IPage
    {
        List<StartupRow> _all = new List<StartupRow>();
        bool _loaded;

        public StartupPage() { InitializeComponent(); }

        public void OnShown()
        {
            if (_loaded) return;
            _loaded = true;
            Load();
        }

        async void Load()
        {
            Busy.Visibility = Visibility.Visible;
            try
            {
                List<StartupItem> items = await Ui.Bg<List<StartupItem>>(delegate { return StartupManager.List(true); });
                _all = new List<StartupRow>();
                foreach (StartupItem i in items) _all.Add(new StartupRow(i));
                ApplyFilter();
            }
            catch (Exception ex) { Ui.Shell.ShowToast("Could not read startup items: " + ex.Message); }
            finally { Busy.Visibility = Visibility.Hidden; }
        }

        // These fire while the XAML is still loading, before the other controls exist.
        void OnFilterChanged(object sender, RoutedEventArgs e) { if (_loaded) ApplyFilter(); }
        void OnSearchChanged(object sender, TextChangedEventArgs e) { if (_loaded) ApplyFilter(); }

        void ApplyFilter()
        {
            string q = SearchBox.Text.Trim();
            List<StartupRow> shown = new List<StartupRow>();
            int on = 0;
            foreach (StartupRow r in _all)
            {
                if (r.Enabled) on++;
                if (FilterOn.IsChecked == true && !r.Enabled) continue;
                if (FilterOff.IsChecked == true && r.Enabled) continue;
                if (FilterTasks.IsChecked == true && r.Item.Kind != StartupKind.ScheduledTask) continue;
                if (q.Length > 0 && (r.Name + " " + r.Publisher + " " + r.Command).IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                shown.Add(r);
            }
            ItemsList.ItemsSource = shown;
            Summary.Text = on + " of " + _all.Count + " entries start with Windows. Turning one off does not uninstall it and can be undone here or in Task Manager.";
        }

        async void OnToggleClick(object sender, RoutedEventArgs e)
        {
            CheckBox box = (CheckBox)sender;
            StartupRow row = box.DataContext as StartupRow;
            if (row == null) return;
            bool want = !row.Enabled;
            bool denied = false;
            try
            {
                StartupManager.SetEnabled(row.Item, want);
                Ui.Shell.ShowToast(row.Name + (want ? " will start with Windows." : " will no longer start with Windows."));
            }
            catch (Exception ex)
            {
                denied = ex is UnauthorizedAccessException || ex is System.Security.SecurityException ||
                         (ex is System.Runtime.InteropServices.COMException && (uint)((System.Runtime.InteropServices.COMException)ex).ErrorCode == 0x80070005);
                if (!denied) Ui.Shell.ShowToast("Could not change " + row.Name + ": " + ex.Message);
            }
            row.Refresh();
            box.IsChecked = row.Enabled;
            if (denied) await Ui.Shell.EnsureAdmin("Changing \"" + row.Name + "\"");
            box.IsChecked = row.Enabled;
            ApplyFilterKeepScroll();
        }

        void ApplyFilterKeepScroll()
        {
            // Only the counter changes; avoid rebuilding the list so the scroll position is kept.
            int on = 0;
            foreach (StartupRow r in _all) if (r.Enabled) on++;
            Summary.Text = on + " of " + _all.Count + " entries start with Windows. Turning one off does not uninstall it and can be undone here or in Task Manager.";
        }
    }
}
