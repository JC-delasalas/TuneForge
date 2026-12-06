using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TuneForge.Core;

namespace TuneForge.App.Pages
{
    public partial class SettingsPage : UserControl, IPage
    {
        bool _loaded;

        public SettingsPage()
        {
            InitializeComponent();
            int age = Settings.TempMinAgeHours;
            if (age >= 720) Age720.IsChecked = true; else if (age >= 168) Age168.IsChecked = true; else if (age >= 72) Age72.IsChecked = true; else Age24.IsChecked = true;
            AboutText.Text = AppInfo.Name + " " + AppInfo.Version + "\n" +
                             "Built only on components that ship with Windows. No telemetry, no account, no background service.\n" +
                             "Settings, history and registry backups are stored in " + AppPaths.UserDataDir +
                             (Elevation.IsElevated ? "\nWhile running as administrator, history and backups go to an administrator-only folder in ProgramData\\TuneForge." : "");
            _loaded = true;
        }

        public void OnShown() { RefreshList(); UpdateNotice(); }

        void UpdateNotice()
        {
            if (Settings.LoadFailed)
            {
                NoticeText.Text = "The settings file is damaged and could not be read. Until you reset it, TuneForge will not clean anything, because it cannot tell which locations you excluded. A copy of the damaged file is kept.";
                ResetButton.Visibility = Settings.CanChange ? Visibility.Visible : Visibility.Collapsed;
                Notice.Visibility = Visibility.Visible;
            }
            else if (!Settings.CanChange)
            {
                NoticeText.Text = Settings.ReadOnlyMessage + " Your existing settings still apply.";
                ResetButton.Visibility = Visibility.Collapsed;
                Notice.Visibility = Visibility.Visible;
            }
            else Notice.Visibility = Visibility.Collapsed;
        }

        async void OnResetClick(object sender, RoutedEventArgs e)
        {
            if (!await Ui.Shell.Confirm("Reset settings?", "Your never-clean list and temp-file age go back to the defaults. Add your exclusions again afterwards.", "Reset", true)) return;
            Settings.ResetToDefaults();
            RefreshList();
            UpdateNotice();
        }

        void RefreshList()
        {
            List<string> list = Settings.ExcludedPaths;
            ExclusionList.ItemsSource = list;
            EmptyText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void OnPathKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) Add(); }
        void OnAddClick(object sender, RoutedEventArgs e) { Add(); }

        void Add()
        {
            string error;
            if (Settings.AddExclusion(PathBox.Text, out error))
            {
                PathBox.Clear();
                RefreshList();
                Ui.Shell.ShowToast("Added. The Cleaner will skip that location from now on.");
            }
            else Ui.Shell.ShowToast(error);
        }

        void OnBrowseClick(object sender, RoutedEventArgs e)
        {
            // Windows' own folder picker (the classic one is the only folder dialog available to .NET Framework).
            using (System.Windows.Forms.FolderBrowserDialog dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = "Choose a folder TuneForge must never clean";
                dlg.ShowNewFolderButton = false;
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK) PathBox.Text = dlg.SelectedPath;
            }
        }

        void OnRemoveClick(object sender, RoutedEventArgs e)
        {
            string path = ((Button)sender).Tag as string;
            if (path == null) return;
            if (!Settings.CanChange) { Ui.Shell.ShowToast(Settings.ReadOnlyMessage); return; }
            Settings.RemoveExclusion(path);
            RefreshList();
        }

        void OnAgeChanged(object sender, RoutedEventArgs e)
        {
            if (!_loaded) return;
            int hours;
            if (!Settings.CanChange || Settings.LoadFailed) { Ui.Shell.ShowToast(Settings.LoadFailed ? "Reset the settings first." : Settings.ReadOnlyMessage); return; }
            if (int.TryParse(Convert.ToString(((RadioButton)sender).Tag), out hours))
            {
                Settings.TempMinAgeHours = hours;
                Ui.Shell.ShowToast("Saved. Choose Scan again in the Cleaner to apply it.");
            }
        }

        void OnOpenDataClick(object sender, RoutedEventArgs e) { ProcessRunner.ShellOpen(AppPaths.UserDataDir, null); }
        void OnOpenBackupsClick(object sender, RoutedEventArgs e)
        {
            try { ProcessRunner.ShellOpen(AppPaths.BackupDir, null); }
            catch (Exception ex) { Ui.Shell.ShowToast(ex.Message); }
        }
    }
}
