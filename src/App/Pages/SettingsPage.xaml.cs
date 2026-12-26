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
                             "Built only on components that ship with Windows. No telemetry, no account, no background service. Checking for updates sends nothing about you or this PC.\n" +
                             "Settings, history and registry backups are stored in " + AppPaths.UserDataDir +
                             (Elevation.IsElevated ? "\nWhile running as administrator, history and backups go to an administrator-only folder in ProgramData\\TuneForge." : "");
            AutoSwitch.IsChecked = Settings.AutoUpdate;
            AutoSwitch.IsEnabled = Updater.Configured && Settings.CanChange;
            AppUpdates.Changed += ShowUpdate;
            ShowUpdate();
            _loaded = true;
        }

        public void OnShown() { RefreshList(); UpdateNotice(); ShowUpdate(); }
        public void ShowTop() { Scroller.ScrollToTop(); }

        // ---------------- Updates of TuneForge itself ----------------
        void ShowUpdate()
        {
            UpdateInfo u = AppUpdates.Info;
            bool primary = false, enabled = true, notes = false;
            string title = "TuneForge " + AppInfo.Version, text, button = "Check for updates";
            switch (AppUpdates.Phase)
            {
                case UpdatePhase.Checking: text = "Looking for a new version…"; enabled = false; break;
                case UpdatePhase.UpToDate: text = "This is the newest version."; break;
                case UpdatePhase.Available:
                    title = "TuneForge " + u.Version + " is available"; primary = notes = true; button = "Download";
                    text = "Released " + When(u) + ", " + Fmt.Bytes(u.Size) + ". You have version " + AppInfo.Version + ".";
                    break;
                case UpdatePhase.Downloading:
                    title = "TuneForge " + u.Version + " is available"; notes = true; enabled = false; button = "Downloading…";
                    text = "Downloaded " + (int)(AppUpdates.Progress * 100) + "% of " + Fmt.Bytes(u.Size) + ".";
                    break;
                case UpdatePhase.Ready:
                    title = "TuneForge " + u.Version + " is ready to install"; primary = notes = true; button = "Install and reopen";
                    text = "Released " + When(u) + ". TuneForge closes, installs it and opens again. Your settings stay.";
                    break;
                case UpdatePhase.Failed: text = AppUpdates.Error; button = "Check again"; break;
                default:
                    text = Settings.LastUpdateCheck > DateTime.MinValue ? "Last checked " + Settings.LastUpdateCheck.ToLocalTime().ToString("d MMMM yyyy, HH:mm") + "." : "Not checked for updates yet.";
                    break;
            }
            if (!Updater.Configured) { text = "This copy has no update address yet, so it cannot look for new versions."; enabled = false; }
            UpdateTitle.Text = title;
            UpdateText.Text = text;
            UpdateButton.Content = button;
            UpdateButton.Style = (Style)FindResource(primary ? "BtnPrimary" : "Btn");
            UpdateButton.IsEnabled = enabled;
            UpdateProgress.Visibility = AppUpdates.Phase == UpdatePhase.Downloading ? Visibility.Visible : Visibility.Collapsed;
            UpdateProgress.Value = AppUpdates.Progress;
            NotesPanel.Visibility = notes && u.Notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            NotesList.ItemsSource = notes ? u.Notes : null;
        }

        static string When(UpdateInfo u)
        {
            DateTime d;
            return DateTime.TryParse(u.Released, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out d) ? d.ToString("d MMMM yyyy") : u.Released;
        }

        async void OnUpdateClick(object sender, RoutedEventArgs e)
        {
            if (AppUpdates.Phase == UpdatePhase.Available) await AppUpdates.Download(false);
            else if (AppUpdates.Phase == UpdatePhase.Ready) await AppUpdates.Install();
            else await AppUpdates.Check(false);
        }

        void OnAutoChanged(object sender, RoutedEventArgs e)
        {
            if (!_loaded) return;
            Settings.AutoUpdate = AutoSwitch.IsChecked == true;
            if (Settings.AutoUpdate) AppUpdates.CheckIfDue();
        }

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
            string chosen = FolderPicker.Pick(Ui.Shell, "Choose a folder TuneForge must never clean");
            if (chosen != null) PathBox.Text = chosen;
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
