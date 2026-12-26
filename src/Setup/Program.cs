using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TuneForge.Setup
{
    /// <summary>
    /// TuneForgeSetup.exe: installs or removes TuneForge.
    ///   (no arguments)        install for all users into Program Files (asks for administrator rights)
    ///   /currentuser          install for this user only, no administrator rights needed
    ///   /dir=PATH             install folder
    ///   /desktop              also create a desktop shortcut
    ///   /silent               no window
    ///   /update               no window, then opens TuneForge again (used by TuneForge to update itself)
    ///   /uninstall            remove TuneForge
    /// </summary>
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Options o = Options.Parse(args);
            try
            {
                // Machine-wide install or uninstall needs elevation; ask Windows for it once, up front.
                if (!o.CurrentUser && !Installer.IsElevated)
                {
                    if (Installer.RelaunchElevated(o)) return Installer.ElevatedExitCode; // 0 unless a silent run waited and the elevated copy failed
                    try { System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "TuneForgeSetup-error.txt"), "Could not get administrator permission. " + Installer.LastElevationError); } catch { }
                    if (!o.Silent) MessageBox.Show("Setup needs administrator permission to " + (o.Uninstall ? "remove TuneForge" : "install for all users") + ", and did not get it.\n\n" +
                        Installer.LastElevationError + (o.Uninstall ? "" : "\n\nTo install for your account only, run setup with /currentuser."),
                        "TuneForge Setup", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return Installer.ElevationDeclined ? 1223 : 1;
                }

                if (o.Uninstall)
                {
                    if (!o.Silent && MessageBox.Show("Remove TuneForge from this PC?\n\nYour history and registry backups in %LocalAppData%\\TuneForge are kept.",
                        "Uninstall TuneForge", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return 1;
                    string dir = Installer.Uninstall(o, delegate(string s) { });
                    if (!o.Silent) MessageBox.Show("TuneForge was removed.", "Uninstall TuneForge", MessageBoxButton.OK, MessageBoxImage.Information);
                    Installer.FinishUninstall(dir); // removes this program's own file and the empty folder after it exits
                    return 0;
                }

                if (o.Silent)
                {
                    Installer.Install(o, delegate(string s) { });
                    if (o.Update) Installer.LaunchApp(string.IsNullOrEmpty(o.Dir) ? Installer.DefaultDir(o.CurrentUser) : o.Dir);
                    return 0;
                }

                Application app = new Application();
                app.Run(new SetupWindow(o));
                return 0;
            }
            catch (Exception ex)
            {
                if (o.Update)
                {
                    MessageBox.Show("The update could not be installed. Your current version was kept.\n\n" + ex.Message, "TuneForge update", MessageBoxButton.OK, MessageBoxImage.Warning);
                    Installer.LaunchApp(string.IsNullOrEmpty(o.Dir) ? Installer.DefaultDir(o.CurrentUser) : o.Dir);
                }
                else if (!o.Silent) MessageBox.Show(ex.Message, "TuneForge Setup", MessageBoxButton.OK, MessageBoxImage.Error);
                else if (!Installer.IsElevated) { try { System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "TuneForgeSetup-error.txt"), ex.ToString()); } catch { } }
                return 1;
            }
        }
    }

    /// <summary>The installer window, built in code so the setup program stays a single small file.</summary>
    class SetupWindow : Window
    {
        readonly Options _o;
        readonly TextBlock _status;
        readonly Button _install, _close;
        readonly CheckBox _desktop, _launch;
        readonly string _dir;
        bool _done;

        static Brush B(string hex) { return (Brush)new BrushConverter().ConvertFromString(hex); }

        public SetupWindow(Options o)
        {
            _o = o;
            _dir = string.IsNullOrEmpty(o.Dir) ? Installer.DefaultDir(o.CurrentUser) : o.Dir;
            Title = "TuneForge Setup";
            Width = 520; Height = 400;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = B("#0F141F");
            Foreground = B("#E8ECF4");
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            FontSize = 13.5;
            UseLayoutRounding = true;

            StackPanel root = new StackPanel();
            root.Margin = new Thickness(34, 30, 34, 26);

            // Logo
            StackPanel head = new StackPanel();
            head.Orientation = Orientation.Horizontal;
            Grid logo = new Grid();
            logo.Width = 46; logo.Height = 46;
            Border tile = new Border();
            tile.CornerRadius = new CornerRadius(12);
            tile.Background = new LinearGradientBrush((Color)ColorConverter.ConvertFromString("#3B82F6"), (Color)ColorConverter.ConvertFromString("#22C1DC"), 45);
            Path bolt = new Path();
            bolt.Fill = Brushes.White;
            bolt.Data = Geometry.Parse("M26.2,7 L12.4,25.8 L21.6,25.8 L19.3,39.6 L34,19.8 L24.4,19.8 Z");
            logo.Children.Add(tile); logo.Children.Add(bolt);
            head.Children.Add(logo);
            StackPanel titles = new StackPanel();
            titles.Margin = new Thickness(16, 0, 0, 0);
            titles.VerticalAlignment = VerticalAlignment.Center;
            titles.Children.Add(Text("Install TuneForge", 22, FontWeights.SemiBold, "#E8ECF4"));
            titles.Children.Add(Text("Version " + Installer.Version + "  ·  PC cleanup, health checks, uninstaller and drivers", 12, FontWeights.Normal, "#9AA7BD"));
            head.Children.Add(titles);
            root.Children.Add(head);

            TextBlock where = Text("Install location", 11, FontWeights.SemiBold, "#66748C");
            where.Margin = new Thickness(0, 26, 0, 4);
            root.Children.Add(where);
            Border box = new Border();
            box.Background = B("#0B0F17"); box.BorderBrush = B("#232D40"); box.BorderThickness = new Thickness(1);
            box.CornerRadius = new CornerRadius(8); box.Padding = new Thickness(12, 9, 12, 9);
            TextBlock dirText = Text(_dir, 13, FontWeights.Normal, "#E8ECF4");
            dirText.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            dirText.TextTrimming = TextTrimming.CharacterEllipsis;
            box.Child = dirText;
            root.Children.Add(box);
            root.Children.Add(Text(o.CurrentUser ? "Installing for your account only." : "Installing for all users. The app itself starts without administrator rights.", 12, FontWeights.Normal, "#9AA7BD", 6));

            _desktop = Check("Create a desktop shortcut", o.DesktopShortcut);
            _desktop.Margin = new Thickness(0, 18, 0, 0);
            _launch = Check("Open TuneForge when setup finishes", !o.NoLaunch);
            _launch.Margin = new Thickness(0, 8, 0, 0);
            root.Children.Add(_desktop);
            root.Children.Add(_launch);

            _status = Text("Nothing is downloaded: the app is inside this installer. No account, no telemetry.", 12, FontWeights.Normal, "#9AA7BD", 20);
            _status.TextWrapping = TextWrapping.Wrap;
            _status.MinHeight = 34;
            root.Children.Add(_status);

            StackPanel buttons = new StackPanel();
            buttons.Orientation = Orientation.Horizontal;
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            buttons.Margin = new Thickness(0, 14, 0, 0);
            _close = MakeButton("Cancel", false);
            _close.Click += delegate { Close(); };
            _install = MakeButton("Install", true);
            _install.Margin = new Thickness(10, 0, 0, 0);
            _install.Click += OnInstall;
            buttons.Children.Add(_close);
            buttons.Children.Add(_install);
            root.Children.Add(buttons);
            Content = root;

            if (!string.IsNullOrEmpty(o.ShotPath)) Loaded += delegate { Dispatcher.BeginInvoke(new Action(SaveShot), System.Windows.Threading.DispatcherPriority.ApplicationIdle); };
        }

        /// <summary>Development aid: saves a picture of the window and closes it.</summary>
        void SaveShot()
        {
            try
            {
                FrameworkElement fe = (FrameworkElement)Content;
                int w = (int)(fe.ActualWidth + fe.Margin.Left + fe.Margin.Right), h = (int)(fe.ActualHeight + fe.Margin.Top + fe.Margin.Bottom);
                System.Windows.Media.Imaging.RenderTargetBitmap rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                DrawingVisual dv = new DrawingVisual();
                using (DrawingContext dc = dv.RenderOpen()) dc.DrawRectangle(Background, null, new Rect(0, 0, w, h));
                rtb.Render(dv);
                rtb.Render(fe);
                System.Windows.Media.Imaging.PngBitmapEncoder enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                using (System.IO.FileStream fs = System.IO.File.Create(_o.ShotPath)) enc.Save(fs);
            }
            catch { }
            Close();
        }

        static TextBlock Text(string text, double size, FontWeight weight, string color, double top = 0)
        {
            TextBlock t = new TextBlock();
            t.Text = text; t.FontSize = size; t.FontWeight = weight; t.Foreground = B(color);
            t.Margin = new Thickness(0, top, 0, 0);
            return t;
        }

        static CheckBox Check(string text, bool on)
        {
            CheckBox c = new CheckBox();
            c.Content = text; c.IsChecked = on; c.Foreground = B("#E8ECF4"); c.VerticalContentAlignment = VerticalAlignment.Center;
            return c;
        }

        static Button MakeButton(string text, bool primary)
        {
            Button b = new Button();
            b.Content = text;
            b.MinWidth = 104; b.Height = 34;
            b.FontWeight = FontWeights.SemiBold;
            b.Foreground = Brushes.White;
            b.Cursor = System.Windows.Input.Cursors.Hand;
            // A minimal template: rounded, flat, no system chrome.
            ControlTemplate t = new ControlTemplate(typeof(Button));
            FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            border.SetValue(Border.BackgroundProperty, primary ? B("#3B82F6") : B("#212B3F"));
            border.SetValue(Border.BorderBrushProperty, primary ? B("#3B82F6") : B("#334158"));
            border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            FrameworkElementFactory content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(content);
            t.VisualTree = border;
            Trigger disabled = new Trigger();
            disabled.Property = IsEnabledProperty; disabled.Value = false;
            disabled.Setters.Add(new Setter(OpacityProperty, 0.45));
            t.Triggers.Add(disabled);
            b.Template = t;
            return b;
        }

        async void OnInstall(object sender, RoutedEventArgs e)
        {
            if (_done)
            {
                if (_launch.IsChecked == true) Installer.LaunchApp(_dir);
                Close();
                return;
            }
            _install.IsEnabled = false; _close.IsEnabled = false; _desktop.IsEnabled = false;
            _o.DesktopShortcut = _desktop.IsChecked == true;
            _o.Dir = _dir;
            string error = null;
            try
            {
                await Task.Run(delegate
                {
                    Installer.Install(_o, delegate(string s) { Dispatcher.BeginInvoke(new Action(delegate { _status.Text = s; })); });
                });
            }
            catch (Exception ex) { error = ex.Message; }

            if (error != null)
            {
                _status.Text = "Setup could not finish: " + error;
                _status.Foreground = B("#F87171");
                _install.IsEnabled = true; _close.IsEnabled = true; _desktop.IsEnabled = true;
                return;
            }
            _done = true;
            _status.Text = "TuneForge is installed. You can find it in the Start menu, and remove it any time from Settings › Apps › Installed apps.";
            _status.Foreground = B("#34D399");
            _install.Content = "Finish";
            _install.IsEnabled = true;
            _close.Visibility = Visibility.Collapsed;
        }
    }
}
