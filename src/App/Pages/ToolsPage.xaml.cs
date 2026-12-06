using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using TuneForge.Core;

namespace TuneForge.App.Pages
{
    public class ToolAction
    {
        public string Key { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public string Runs { get; set; }
        public string Button { get; set; }
        public bool Admin { get; set; }
        public Thickness Margin { get; set; }
        public Visibility AdminVisibility { get { return Admin ? Visibility.Visible : Visibility.Collapsed; } }
    }

    public partial class ToolsPage : UserControl, IPage
    {
        bool _busy;
        ConsoleSink _console;

        public ToolsPage()
        {
            InitializeComponent();
            _console = new ConsoleSink(Output);

            List<ToolAction> actions = new List<ToolAction>();
            actions.Add(Make(0, "restore", "Create a restore point", "A snapshot of system settings and drivers you can roll back to from Windows recovery.", "SystemRestore.CreateRestorePoint (MODIFY_SETTINGS)", "Create", true));
            actions.Add(Make(1, "components", "Clean up Windows components", "Removes superseded versions of Windows components after updates. Often frees 1 to 4 GB. Never uses /ResetBase.", "Dism /Online /Cleanup-Image /StartComponentCleanup", "Clean up", true));
            actions.Add(Make(2, "optimize", "Optimize drive C:", "Runs Windows' own optimizer: TRIM for SSDs, defragment for hard disks. Windows already does this weekly.", "defrag C: /O", "Optimize", true));
            actions.Add(Make(3, "dns", "Flush the DNS cache", "Clears cached website addresses. Helps when a site moved and will not load.", "ipconfig /flushdns", "Flush", true));
            Actions.ItemsSource = actions;

            List<KeyValue> shortcuts = new List<KeyValue>();
            AddShortcut(shortcuts, "Storage settings", "ms-settings:storagesense");
            AddShortcut(shortcuts, "Windows Update", "ms-settings:windowsupdate");
            AddShortcut(shortcuts, "Windows Security", "windowsdefender:");
            AddShortcut(shortcuts, "Installed apps", "ms-settings:appsfeatures");
            AddShortcut(shortcuts, "Task Manager", "taskmgr.exe");
            AddShortcut(shortcuts, "Device Manager", "devmgmt.msc");
            AddShortcut(shortcuts, "Disk Cleanup", "cleanmgr.exe");
            AddShortcut(shortcuts, "Reliability Monitor", "perfmon.exe|/rel");
            AddShortcut(shortcuts, "System Restore", "rstrui.exe");
            AddShortcut(shortcuts, "Resource Monitor", "resmon.exe");
            Shortcuts.ItemsSource = shortcuts;
        }

        static ToolAction Make(int index, string key, string title, string desc, string runs, string button, bool admin)
        {
            ToolAction a = new ToolAction();
            a.Key = key; a.Title = title; a.Description = desc; a.Runs = runs; a.Button = button; a.Admin = admin;
            a.Margin = new Thickness(index % 2 == 0 ? 0 : 6, 6, index % 2 == 0 ? 6 : 0, 6);
            return a;
        }

        static void AddShortcut(List<KeyValue> list, string label, string target)
        {
            KeyValue k = new KeyValue();
            k.Key = label; k.Value = target;
            list.Add(k);
        }

        public void OnShown() { Refresh(); }

        async void Refresh()
        {
            List<HistoryEntry> history = History.Recent(40);
            HistoryList.ItemsSource = history;
            HistoryEmpty.Visibility = history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            try
            {
                Plans.ItemsSource = await Ui.Bg<List<PowerPlan>>(Maintenance.PowerPlans);
                WeeklySwitch.IsChecked = await Ui.Bg<bool>(Maintenance.IsWeeklyCleanupScheduled);
            }
            catch { }
        }

        void OnShortcutClick(object sender, RoutedEventArgs e) { Ui.OpenTarget(((Button)sender).Tag as string); }
        void OnOpenBackupsClick(object sender, RoutedEventArgs e)
        {
            try { ProcessRunner.ShellOpen(AppPaths.BackupDir, null); }
            catch (Exception ex) { Ui.Shell.ShowToast(ex.Message); }
        }

        async void OnPlanClick(object sender, RoutedEventArgs e)
        {
            PowerPlan plan = ((FrameworkElement)sender).DataContext as PowerPlan;
            if (plan == null || plan.Active) return;
            bool ok = await Ui.Bg<bool>(delegate { return Maintenance.SetPowerPlan(plan); });
            Ui.Shell.ShowToast(ok ? "Power plan set to " + plan.Name + "." : "Windows did not accept that power plan.");
            Refresh();
        }

        async void OnWeeklyClick(object sender, RoutedEventArgs e)
        {
            bool want = WeeklySwitch.IsChecked == true;
            string exe = Assembly.GetEntryAssembly().Location;
            string message = null;
            bool ok = await Ui.Bg<bool>(delegate { string m; bool r = Maintenance.SetWeeklyCleanup(want, exe, out m); message = m; return r; });
            if (!ok) { WeeklySwitch.IsChecked = !want; Ui.Shell.ShowToast("Could not change the schedule: " + message); }
            else Ui.Shell.ShowToast(want ? "Weekly cleanup scheduled for Sundays at 12:00." : "Weekly cleanup turned off.");
            Refresh();
        }

        async void OnActionClick(object sender, RoutedEventArgs e)
        {
            string key = (string)((Button)sender).Tag;
            if (_busy) { Ui.Shell.ShowToast("Another tool is still running."); return; }
            bool needsAdmin = true; // every action here changes system-wide state, including the DNS flush
            if (needsAdmin && !await Ui.Shell.EnsureAdmin("This tool")) return;
            if (key == "components" && !await Ui.Shell.Confirm("Clean up Windows components?",
                "DISM removes old component versions that newer updates replaced. It can take 5 to 20 minutes. Already-installed updates stay removable.", "Clean up", false)) return;

            _busy = true;
            Busy.Visibility = Visibility.Visible;
            string toast = null;
            try
            {
                if (key == "restore")
                {
                    string msg = null;
                    await Ui.Bg<bool>(delegate { string m; bool r = Maintenance.CreateRestorePoint("TuneForge manual restore point", out m); msg = m; return r; });
                    toast = msg;
                }
                else if (key == "dns")
                {
                    ProcessResult r = await Ui.Bg<ProcessResult>(Maintenance.FlushDns);
                    toast = r.Success ? "DNS cache flushed." : "Could not flush DNS: " + (r.Output ?? "").Trim();
                }
                else
                {
                    _console.Clear();
                    Action<string> sink = _console.Line;
                    ProcessResult r = await Ui.Bg<ProcessResult>(delegate
                    {
                        return key == "components" ? Maintenance.ComponentCleanup(sink, CancellationToken.None) : Maintenance.OptimizeDrive("C:", sink, CancellationToken.None);
                    });
                    toast = r.Success ? "Finished." : "Finished with exit code " + r.ExitCode + ". See the output.";
                }
            }
            catch (Exception ex) { toast = "Failed: " + ex.Message; }
            _busy = false;
            Busy.Visibility = Visibility.Hidden;
            if (toast != null) Ui.Shell.ShowToast(toast);
            Refresh();
        }
    }
}
