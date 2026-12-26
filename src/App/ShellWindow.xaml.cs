using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TuneForge.Core;

namespace TuneForge.App
{
    public class NavEntry
    {
        public string Key { get; set; }
        public string Label { get; set; }
        public string Glyph { get; set; }
    }

    public partial class ShellWindow : Window
    {
        readonly Dictionary<string, UserControl> _pages = new Dictionary<string, UserControl>();
        readonly List<NavEntry> _nav = new List<NavEntry>();
        readonly string _shotPath;
        readonly int _shotDelay = 7;
        TaskCompletionSource<bool> _dialog;
        DispatcherTimer _toastTimer;

        /// <summary>
        /// A folder given on the command line ("--folder C:\some\place"): the Duplicates and Empty folders
        /// tools start with it chosen as the place to look. Null when none was given.
        /// </summary>
        public string StartFolder { get; private set; }

        /// <summary>True when started for an automated screenshot: pages run their main scan on their own.</summary>
        public bool AutoRun { get; private set; }

        /// <summary>Shows a made-up desktop on the Hardware page, to check its layout. Works only for an automated screenshot.</summary>
        public bool HardwareSample { get; private set; }

        public ShellWindow(string[] args, string startPage, string shotPath)
        {
            InitializeComponent();
            _shotPath = shotPath;
            AutoRun = shotPath != null;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--hardware-sample" || args[i + 1] == "--hardware-sample") HardwareSample = true;
                if (args[i] == "--width" && AutoRun) { double w; if (double.TryParse(args[i + 1], out w)) Width = w; }
                if (args[i] == "--delay") int.TryParse(args[i + 1], out _shotDelay);
                if (args[i] == "--folder" && System.IO.Directory.Exists(args[i + 1])) StartFolder = System.IO.Path.GetFullPath(args[i + 1]);
            }

            VersionText.Text = "VERSION " + AppInfo.Version;
            Add("dashboard", "Dashboard", "");
            Add("boost", "Boost", "");
            Add("hardware", "Hardware", "\uE977");
            Add("cleaner", "Cleaner", "");
            Add("large", "File tools","");
            Add("health", "Health check", "");
            Add("startup", "Startup apps", "");
            Add("apps", "Uninstaller", "");
            Add("drivers", "Drivers", "");
            Add("updates", "Software updates", "");
            Add("tools", "Tools", "");
            Add("settings", "Settings", "");
            Nav.ItemsSource = _nav;

            if (Elevation.IsElevated)
            {
                AdminTitle.Text = "Administrator";
                AdminGlyph.Foreground = Ui.Res("Ok");
                AdminText.Text = "All features are available, including system cleanup, repairs and driver installs.";
                AdminButton.Visibility = Visibility.Collapsed;
            }

            SourceInitialized += delegate { ApplyDarkTitleBar(); };
            Loaded += delegate
            {
                Navigate(string.IsNullOrEmpty(startPage) ? "dashboard" : startPage);
                try { if (CurrentPage != "boost" && Boost.Current() != null) ShowToast("A boost is still on. End it on the Boost page when you are done."); } catch { }
                AppUpdates.Changed += ShowUpdate;
                AppUpdates.Start();
                if (_shotPath != null) ScheduleScreenshot();
            };
        }

        void Add(string key, string label, string glyph)
        {
            NavEntry n = new NavEntry();
            n.Key = key; n.Label = label; n.Glyph = glyph;
            _nav.Add(n);
        }

        // ---------------- Navigation ----------------
        public string CurrentPage { get; private set; }

        string _pendingTab;

        public void Navigate(string key)
        {
            // "duplicates", "shredder" and so on are tabs of the File tools page.
            if (Pages.FilesPage.IsTab(key)) { _pendingTab = key; key = "large"; }
            else if (Pages.HardwarePage.IsTab(key)) { _pendingTab = key; key = "hardware"; }
            NavEntry entry = _nav.Find(delegate(NavEntry n) { return n.Key == key; });
            if (entry == null) entry = _nav[0];
            if (!ReferenceEquals(Nav.SelectedItem, entry)) { Nav.SelectedItem = entry; return; } // SelectionChanged re-enters
            UserControl page;
            if (!_pages.TryGetValue(entry.Key, out page))
            {
                page = CreatePage(entry.Key);
                _pages[entry.Key] = page;
            }
            CurrentPage = entry.Key;
            PageHost.Content = page;
            page.Opacity = 0;
            page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
            Pages.FilesPage files = page as Pages.FilesPage;
            string tab = _pendingTab;
            _pendingTab = null;
            if (files != null && tab != null) { files.Show(tab); return; } // Show also tells the tool it is on screen
            Pages.HardwarePage hardware = page as Pages.HardwarePage;
            if (hardware != null && tab != null) hardware.Show(tab);
            IPage ip = page as IPage;
            if (ip != null) ip.OnShown();
        }

        static UserControl CreatePage(string key)
        {
            switch (key)
            {
                case "boost": return new Pages.BoostPage();
                case "cleaner": return new Pages.CleanerPage();
                case "hardware": return new Pages.HardwarePage();
                case "health": return new Pages.HealthPage();
                case "startup": return new Pages.StartupPage();
                case "apps": return new Pages.UninstallerPage();
                case "drivers": return new Pages.DriversPage();
                case "updates": return new Pages.UpdatesPage();
                case "tools": return new Pages.ToolsPage();
                case "large": return new Pages.FilesPage();
                case "settings": return new Pages.SettingsPage();
            }
            return new Pages.DashboardPage();
        }

        void OnNavChanged(object sender, SelectionChangedEventArgs e)
        {
            NavEntry entry = Nav.SelectedItem as NavEntry;
            if (entry != null) Navigate(entry.Key);
        }

        // ---------------- Update of TuneForge itself ----------------
        void ShowUpdate()
        {
            bool waiting = AppUpdates.Phase == UpdatePhase.Available || AppUpdates.Phase == UpdatePhase.Ready;
            if (waiting) UpdateButton.Content = "Update to " + AppUpdates.Info.Version;
            UpdateButton.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
            VersionText.Visibility = waiting ? Visibility.Collapsed : Visibility.Visible;
        }

        void OnUpdateClick(object sender, RoutedEventArgs e)
        {
            Navigate("settings");
            ((Pages.SettingsPage)_pages["settings"]).ShowTop();
        }

        // ---------------- Elevation ----------------
        async void OnElevateClick(object sender, RoutedEventArgs e)
        {
            await EnsureAdmin(null);
        }

        /// <summary>
        /// Returns true when already elevated. Otherwise offers to restart the app as administrator
        /// (Windows shows its own UAC prompt) and returns false.
        /// </summary>
        public async Task<bool> EnsureAdmin(string what)
        {
            if (Elevation.IsElevated) return true;
            string msg = (string.IsNullOrEmpty(what) ? "" : what + " needs administrator rights.\n\n") +
                         "TuneForge will close and reopen as administrator. Windows will ask you to confirm.";
            if (!await Confirm("Restart as administrator?", msg, "Restart", false, true)) return false; // Windows asks again before anything happens
            string exe = Assembly.GetEntryAssembly().Location;
            if (Elevation.RelaunchElevated(exe, "--page " + (CurrentPage ?? "dashboard"))) Application.Current.Shutdown();
            else ShowToast("Administrator access was not granted.");
            return false;
        }

        // ---------------- Dialog ----------------
        /// <param name="enterConfirms">
        /// False (the default) makes Cancel the button Enter presses, so a stray key press can never delete,
        /// uninstall or update anything. True only for harmless prompts.
        /// </param>
        public Task<bool> Confirm(string title, string message, string okText, bool danger, bool enterConfirms = false)
        {
            if (_dialog != null) _dialog.TrySetResult(false);
            _dialog = new TaskCompletionSource<bool>();
            DialogTitle.Text = title;
            DialogMessage.Text = message;
            DialogOk.Content = okText ?? "OK";
            DialogOk.Style = (Style)FindResource(danger ? "BtnDanger" : "BtnPrimary");
            DialogCancel.Visibility = Visibility.Visible;
            DialogLayer.Visibility = Visibility.Visible;
            DialogLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
            DialogOk.IsDefault = enterConfirms;
            DialogCancel.IsDefault = !enterConfirms;
            if (enterConfirms) DialogOk.Focus(); else DialogCancel.Focus();
            return _dialog.Task;
        }

        /// <summary>Information-only dialog with a single button.</summary>
        public Task Inform(string title, string message)
        {
            Task<bool> t = Confirm(title, message, "OK", false, true);
            DialogCancel.Visibility = Visibility.Collapsed;
            return t;
        }

        void CloseDialog(bool result)
        {
            DialogLayer.Visibility = Visibility.Collapsed;
            TaskCompletionSource<bool> d = _dialog;
            _dialog = null;
            if (d != null) d.TrySetResult(result);
        }

        void OnDialogOk(object sender, RoutedEventArgs e) { CloseDialog(true); }
        void OnDialogCancel(object sender, RoutedEventArgs e) { CloseDialog(false); }

        // ---------------- Toast ----------------
        public void ShowToast(string text)
        {
            ToastText.Text = text;
            Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(150)));
            if (_toastTimer == null)
            {
                _toastTimer = new DispatcherTimer();
                _toastTimer.Tick += delegate
                {
                    _toastTimer.Stop();
                    Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(350)));
                };
            }
            _toastTimer.Stop();
            _toastTimer.Interval = TimeSpan.FromSeconds(Math.Max(3.5, Math.Min(9, text.Length / 14.0)));
            _toastTimer.Start();
        }

        // ---------------- Native title bar colour ----------------
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        void ApplyDarkTitleBar()
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                int on = 1;
                DwmSetWindowAttribute(hwnd, 20, ref on, 4);              // DWMWA_USE_IMMERSIVE_DARK_MODE
                int caption = 0x1F140F;                                  // COLORREF 0x00BBGGRR for #0F141F
                DwmSetWindowAttribute(hwnd, 35, ref caption, 4);         // DWMWA_CAPTION_COLOR (Windows 11)
                int border = 0x402D23;                                   // #232D40
                DwmSetWindowAttribute(hwnd, 34, ref border, 4);          // DWMWA_BORDER_COLOR
            }
            catch { }
        }

        // ---------------- Automated screenshot (used to verify the UI during development) ----------------
        void ScheduleScreenshot()
        {
            DispatcherTimer t = new DispatcherTimer();
            t.Interval = TimeSpan.FromSeconds(_shotDelay);
            t.Tick += delegate
            {
                t.Stop();
                try
                {
                    FrameworkElement root = (FrameworkElement)Content;
                    RenderTargetBitmap rtb = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    DrawingVisual dv = new DrawingVisual();
                    using (DrawingContext dc = dv.RenderOpen())
                        dc.DrawRectangle(Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                    rtb.Render(dv);     // window background first
                    rtb.Render(root);   // then the content at its true layout size
                    PngBitmapEncoder enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(rtb));
                    using (FileStream fs = File.Create(_shotPath)) enc.Save(fs);
                }
                catch (Exception ex)
                {
                    try { File.WriteAllText(_shotPath + ".error.txt", ex.ToString()); } catch { }
                }
                Close();
            };
            t.Start();
        }
    }
}
