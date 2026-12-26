using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using TuneForge.Core;
using TuneForge.Core.Hardware;

namespace TuneForge.App.Pages
{
    /// <summary>
    /// What is in this PC: a block diagram of its real parts and links, a sheet per part with live values,
    /// what changed since the last look, and a speed test to compare before and after an upgrade.
    /// </summary>
    public partial class HardwarePage : UserControl, IPage
    {
        HardwareInfo _info;
        HardwareHistory _history = new HardwareHistory();
        HardwareSensors _sensors;
        readonly DispatcherTimer _timer = new DispatcherTimer();
        string _tab = "hardware";
        readonly List<Action> _sheets = new List<Action>();   // redraws the open sheets when a switch changes
        Action<SensorSample> _live;             // updates the values on the open tab
        bool _reading, _sampling, _building, _testing;
        CancellationTokenSource _test, _burn;   // speed test, stability test
        StabilityResult _stability;

        public HardwarePage()
        {
            InitializeComponent();
            _timer.Interval = TimeSpan.FromSeconds(1);
            _timer.Tick += delegate { Sample(); };
            IsVisibleChanged += delegate { if (!IsVisible) StopBurn(); Watch(); };
            Select("hardware");
            Host.Content = Waiting();
        }

        /// <summary>True when the name is one of this page's tabs (used for "--page processor" and the like).</summary>
        public static bool IsTab(string key)
        {
            return key == "overview" || key == "processor" || key == "memory" || key == "graphics" || key == "board" || key == "storage" || key == "display" || key == "battery" || key == "speed";
        }

        public async void OnShown()
        {
            Watch();
            if (_info == null || DateTime.Now - _info.ReadAt > TimeSpan.FromMinutes(5)) await Read();
        }

        public void Show(string key)
        {
            if (key == "overview") key = "hardware";
            Select(key);
            if (Search.Text.Length > 0) Search.Text = "";
            else Build();
        }

        void Select(string key)
        {
            _tab = key;
            _building = true;
            foreach (object o in Tabs.Children) { RadioButton r = o as RadioButton; if (r != null) r.IsChecked = (string)r.Tag == key; }
            _building = false;
        }

        void OnTabChecked(object sender, RoutedEventArgs e)
        {
            if (_building || !IsInitialized) return;
            Show((string)((RadioButton)sender).Tag);
        }

        static FrameworkElement Waiting()
        {
            ProgressBar b = new ProgressBar();
            b.IsIndeterminate = true; b.Width = 220; b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0, 8, 0, 0);
            return b;
        }

        async Task Read()
        {
            if (_reading) return;
            _reading = true;
            RefreshButton.IsEnabled = false;
            try
            {
                bool sample = Ui.Shell.AutoRun && Ui.Shell.HardwareSample;
                HardwareInfo info = await Ui.Bg<HardwareInfo>(delegate { return sample ? HardwareInfo.Sample() : HardwareInfo.Read(); });
                HardwareHistory history = sample ? new HardwareHistory() : await Ui.Bg<HardwareHistory>(delegate { return HardwareHistory.Update(info); });
                _info = info; _history = history;
                DropSensors();                                   // the list of graphics cards may have changed
                string title = info.Machine.Title;
                Machine.Text = title.Length > 0 ? title : "This PC";
                string line = (info.Machine.Chassis.Length > 0 ? info.Machine.Chassis + " with " : "") + info.Machine.Windows;
                if (info.Failed.Count > 0) line += ". Could not be read: " + string.Join(", ", info.Failed.ToArray()).ToLowerInvariant();
                MachineLine.Text = line;
                BatteryTab.Visibility = info.Batteries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                Actions.IsEnabled = true;
                Build();
            }
            catch (Exception ex)
            {
                MachineLine.Text = "The hardware could not be read. " + ex.Message;
                Host.Content = null;
                Actions.IsEnabled = true;
            }
            finally { _reading = false; RefreshButton.IsEnabled = true; }
        }

        // ------------------------------------------------------------------ live values
        /// <summary>Values are read only while this page is on screen.</summary>
        void Watch()
        {
            if (IsVisible && !_testing) _timer.Start();
            else { _timer.Stop(); if (!_sampling) DropSensors(); }
        }

        void DropSensors()
        {
            HardwareSensors s = _sensors;
            _sensors = null;
            if (s != null) Task.Run(delegate { lock (s) s.Dispose(); });
        }

        async void Sample()
        {
            if (_sampling || _info == null || _live == null) return;
            Window w = Window.GetWindow(this);
            if (w != null && w.WindowState == WindowState.Minimized) return;
            _sampling = true;
            try
            {
                HardwareInfo info = _info;
                bool gpus = _tab == "graphics";
                Action<SensorSample> live = _live;
                HardwareSensors s = _sensors;
                if (s == null) s = _sensors = await Ui.Bg<HardwareSensors>(delegate { return new HardwareSensors(info); });
                SensorSample x = await Ui.Bg<SensorSample>(delegate { lock (s) return s.Read(gpus); });
                if (live == _live && _live != null) _live(x);
            }
            catch { }                                            // a reading missed is simply not drawn
            finally { _sampling = false; if (!IsVisible) DropSensors(); }
        }

        // ------------------------------------------------------------------ building the open tab
        string _shown;                                           // the tab or search on screen

        void Build()
        {
            StopBurn();                                          // the stability test runs only while its tab is open
            _live = null;
            _sheets.Clear();
            if (_info == null) return;
            string find = Search.Text.Trim();
            FrameworkElement content;
            bool sheet = true;
            if (find.Length > 0) content = Found(find);
            else switch (_tab)
            {
                case "processor": content = Processor(); break;
                case "memory": content = MemoryTab(); break;
                case "graphics": content = Graphics(); break;
                case "board": content = Sheet(_info.BoardSections()); break;
                case "storage": content = Storage(); break;
                case "display": content = Display(); break;
                case "battery": content = Battery(); break;
                case "speed": content = Speed(); sheet = false; break;
                default: content = Overview(); sheet = false; break;
            }
            Host.Content = content;
            string shown = _tab + "/" + find;
            if (shown != _shown) Scroller.ScrollToTop();         // a new tab starts at its top; reading again keeps the place
            _shown = shown;
            Options.Visibility = sheet ? Visibility.Visible : Visibility.Collapsed;
            if (_live != null) Sample();
        }

        FrameworkElement Sheet(List<HwSection> sections) { return Hw.Card(Rows(sections)); }

        /// <summary>The rows without a card around them, for parts that put a picture or live values above their specs.</summary>
        FrameworkElement Rows(List<HwSection> sections)
        {
            ContentControl c = new ContentControl(); c.Focusable = false;
            Action draw = delegate { c.Content = SpecSheet.Build(sections, ExplainSwitch.IsChecked == true, PrivateSwitch.IsChecked == true); };
            draw();
            _sheets.Add(draw);
            return c;
        }

        /// <summary>One card for one device: what it is, a picture or live values, then its specs.</summary>
        FrameworkElement Device(FrameworkElement top, List<HwSection> sections)
        {
            Border line = new Border(); line.Height = 1; line.Background = Ui.Res("Stroke"); line.Margin = new Thickness(0, 20, 0, 18);
            return Hw.Card(Hw.Stack(top, line, Rows(sections)));
        }

        void OnOption(object sender, RoutedEventArgs e) { foreach (Action a in _sheets) a(); }

        void OnSearch(object sender, TextChangedEventArgs e)
        {
            if (!IsInitialized) return;
            Build();
        }

        /// <summary>The advice that belongs to one tab, shown above its sheet.</summary>
        FrameworkElement AdviceFor(string area)
        {
            StackPanel p = new StackPanel();
            foreach (HwAdvice a in _info.Advice()) if (a.Area == area) p.Children.Add(Hw.Gap(AdviceRow(a), 0, 0, 0, 12));
            return p.Children.Count > 0 ? p : null;
        }

        static FrameworkElement AdviceRow(HwAdvice a)
        {
            Grid g = Hw.Columns(Hw.Px(28), Hw.Star);
            TextBlock icon = Hw.Text(Ui.StatusGlyph(a.Level), "Icon", 15);
            icon.Foreground = Ui.StatusBrush(a.Level); icon.VerticalAlignment = VerticalAlignment.Top; icon.Margin = new Thickness(0, 2, 0, 0);
            Hw.At(g, icon, 0);
            TextBlock t = Hw.Text(a.Title, "Body", 13.5); t.FontWeight = FontWeights.SemiBold;
            TextBlock d = Hw.Text(a.Text, "Dim", 12.5); d.MaxWidth = 640; d.HorizontalAlignment = HorizontalAlignment.Left;
            Hw.At(g, Hw.Stack(t, Hw.Gap(d, 0, 1)), 1);
            return g;
        }

        // ================================================================== overview
        FrameworkElement Overview()
        {
            HardwareInfo h = _info;
            StackPanel page = new StackPanel();
            page.Children.Add(Diagram(h));

            // The parts that are not on the diagram, in one strip.
            Grid facts = Hw.Columns(Hw.Star, Hw.Star, Hw.Star);
            int n = 0;
            Fact(facts, n++, "Motherboard", h.BoardTitle, h.BoardLine, "board");
            if (h.Displays.Count > 0) Fact(facts, n++, h.Displays.Count == 1 ? "Screen" : h.Displays.Count + " screens", HardwareInfo.DisplayTitle(h.Displays[0]), HardwareInfo.DisplayLine(h.Displays[0]), "display");
            if (h.Batteries.Count > 0)
            {
                BatteryInfo b = h.Batteries[0];
                Fact(facts, n++, "Battery", b.HealthPercent > 0 ? "Keeps " + b.HealthPercent.ToString("0") + "% of its capacity" : b.Name, b.ChargePercent > 0 ? "Charged to " + b.ChargePercent.ToString("0") + "%" + (b.OnMains ? ", plugged in" : "") : "", "battery");
            }
            else Fact(facts, n++, "Security", h.Board.Tpm.Length > 0 ? "TPM " + h.Board.Tpm.ToLowerInvariant() : "", h.Board.SecureBoot.Length > 0 ? "Secure Boot is " + h.Board.SecureBoot.ToLowerInvariant() : "", "board");
            page.Children.Add(Hw.Gap(facts, -8, 14, -8));

            Grid two = Hw.Columns(Hw.Star, Hw.Px(14), Hw.Star);
            StackPanel know = Hw.Stack(Hw.Gap(Hw.Text("Worth knowing", "H2"), 0, 0, 0, 12));
            List<HwAdvice> advice = h.Advice();
            foreach (HwAdvice a in advice) know.Children.Add(Hw.Gap(AdviceRow(a), 0, 0, 0, 12));
            if (advice.Count == 0) know.Children.Add(Hw.Text("Nothing is holding your hardware back.", "Dim"));
            Hw.At(two, Hw.Card(know), 0);
            Hw.At(two, Hw.Card(Changes()), 2);
            page.Children.Add(Hw.Gap(two, 0, 14));
            return page;
        }

        void Fact(Grid g, int column, string label, string value, string more, string tab)
        {
            Button b = new Button();
            b.Style = (Style)FindResource("SpecRow"); b.Margin = new Thickness(0); b.VerticalAlignment = VerticalAlignment.Top;
            TextBlock v = Hw.Text(value, "Body", 13.5); v.FontWeight = FontWeights.SemiBold; v.TextWrapping = TextWrapping.NoWrap; v.TextTrimming = TextTrimming.CharacterEllipsis;
            b.Content = Hw.Stack(Hw.Text(label, "Dim", 12), v, Hw.Text(more, "Dim", 12));
            b.ToolTip = "Open the details";
            AutomationProperties.SetName(b, label + ": " + value + ". " + more);
            b.Click += delegate { Show(tab); };
            Hw.At(g, b, column);
        }

        StackPanel Changes()
        {
            StackPanel p = Hw.Stack(Hw.Gap(Hw.Text("What changed", "H2"), 0, 0, 0, 12));
            int shown = 0;
            foreach (HwChange c in _history.Changes)
            {
                if (shown++ == 6) break;
                TextBlock t = Hw.Text(c.Title, "Body", 13.5); t.FontWeight = FontWeights.SemiBold;
                StackPanel one = Hw.Stack(t, Hw.Text(c.When.ToString("d MMMM yyyy", CultureInfo.InvariantCulture), "Dim", 12));
                if (c.Before.Length > 0) one.Children.Add(Hw.Gap(Hw.Text("Was: " + c.Before, "Dim", 12.5), 0, 3));
                if (c.After.Length > 0) one.Children.Add(Hw.Gap(Hw.Text("Now: " + c.After, "Body", 12.5), 0, 1));
                p.Children.Add(Hw.Gap(one, 0, 0, 0, 14));
            }
            if (shown == 0)
            {
                string since = _history.First > DateTime.MinValue ? " since " + _history.First.ToString("d MMMM yyyy", CultureInfo.InvariantCulture) : "";
                p.Children.Add(Hw.Text("No parts have changed" + since + ". TuneForge compares them each time you open this page, so new memory, a new drive or a BIOS update will be listed here.", "Dim"));
            }
            return p;
        }

        // ------------------------------------------------------------------ the block diagram
        /// <summary>A link between two parts: more lanes or channels are drawn wider, as they carry more.</summary>
        class LinkLine : FrameworkElement
        {
            public int Lines = 1;
            public double Thickness = 3;
            public string Above = "", Below = "";

            protected override void OnRender(DrawingContext dc)
            {
                double y = ActualHeight / 2, gap = Thickness + 5, top = y - (Lines - 1) * gap / 2;
                for (int i = 0; i < Lines; i++) dc.DrawRectangle(Ui.Res("StrokeStrong"), null, new Rect(0, top + i * gap - Thickness / 2, ActualWidth, Thickness));
                double edge = (Lines - 1) * gap / 2 + Thickness / 2 + 4;
                Words(dc, Above, y - edge, true, "Text");
                Words(dc, Below, y + edge, false, "TextDim");
            }

            void Words(DrawingContext dc, string text, double y, bool above, string brush)
            {
                if (text.Length == 0) return;
                Typeface f = new Typeface((FontFamily)Application.Current.FindResource("UiFont"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
#pragma warning disable 618
                FormattedText t = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, f, 11.5, Ui.Res(brush));
#pragma warning restore 618
                dc.DrawText(t, new Point((ActualWidth - t.Width) / 2, above ? y - t.Height : y));
            }
        }

        static double LaneWidth(int lanes) { return lanes >= 16 ? 11 : lanes >= 8 ? 8 : lanes >= 4 ? 5 : lanes >= 2 ? 3.5 : 2; }

        Button Part(string title, string line, string tab, UIElement more, bool center = true)
        {
            Button b = new Button();
            b.Style = (Style)FindResource("PartBlock");
            TextBlock t = Hw.Text(title, "Body", 13.5); t.FontWeight = FontWeights.SemiBold;
            StackPanel p = Hw.Stack(t, Hw.Text(line, "Dim", 12));
            if (more != null) p.Children.Add(more);
            b.Content = p;
            if (!center) b.VerticalContentAlignment = VerticalAlignment.Top;
            AutomationProperties.SetName(b, title + ". " + line);
            b.ToolTip = "Open the details";
            b.Click += delegate { Show(tab); };
            return b;
        }

        FrameworkElement Diagram(HardwareInfo h)
        {
            Grid g = Hw.Columns(new GridLength(0.92, GridUnitType.Star), Hw.Px(86), new GridLength(1.5, GridUnitType.Star), Hw.Px(86), new GridLength(1.16, GridUnitType.Star));
            List<Button> right = new List<Button>();
            List<LinkLine> links = new List<LinkLine>();
            foreach (GpuInfo x in h.Gpus)
            {
                if (x.Integrated) continue;
                LinkLine l = new LinkLine();
                if (x.Link != null && x.Link.MaxGen > 0) { l.Above = "PCIe " + x.Link.MaxGen + ".0"; l.Below = Lanes(x.Link.Width); l.Thickness = LaneWidth(x.Link.Width); }
                links.Add(l);
                right.Add(Part(Regex.Replace(HardwareInfo.GpuName(x), @"^(NVIDIA|AMD|Intel)\s+(?=GeForce|Radeon|Arc)|\s+GPU$", ""), HardwareInfo.MemorySize(x.DedicatedBytes) + (x.Architecture.Length > 0 ? ", " + x.Architecture : ""), "graphics", null));
            }
            int hidden = 0;
            foreach (DiskInfo d in h.Disks)
            {
                if (d.External) continue;
                if (right.Count >= 5) { hidden++; continue; }
                LinkLine l = new LinkLine();
                if (d.Link != null && d.Link.Gen > 0) { l.Above = "PCIe " + d.Link.Gen + ".0"; l.Below = Lanes(d.Link.Width); l.Thickness = LaneWidth(d.Link.Width); }
                else { l.Above = d.Bus; l.Thickness = 2; }
                links.Add(l);
                long total = 0, free = 0;
                foreach (VolumeInfo v in d.Volumes) { total += v.Total; free += v.Free; }
                FrameworkElement level = null;
                if (total > 0)
                {
                    level = Hw.Gap(Hw.Level(1 - free / (double)total, Ui.Res(free < total * 0.1 ? "Warn" : "Accent"), 5), 0, 8);
                    level.ToolTip = Fmt.Bytes(free) + " free of " + Fmt.Bytes(total);
                }
                string extra = (d.LifeLeft >= 0 ? ", " + d.LifeLeft + "% life left" : "");
                right.Add(Part(d.Model, HardwareInfo.DriveSize(d.Bytes) + " " + (d.Media.StartsWith("Hard", StringComparison.Ordinal) ? "hard disk" : d.Media) + extra, "storage", level));
            }
            int rows = Math.Max(1, right.Count);
            for (int i = 0; i < rows; i++) g.RowDefinitions.Add(new RowDefinition());
            for (int i = 0; i < right.Count; i++)
            {
                right[i].Margin = new Thickness(0, i == 0 ? 0 : 6, 0, i == right.Count - 1 ? 0 : 6);
                Hw.At(g, links[i], 3, i);
                Hw.At(g, right[i], 4, i);
            }

            // Memory, with how much of it is in use.
            TextBlock used = Hw.Text(" ", "Dim", 12);
            ContentControl usedLevel = new ContentControl(); usedLevel.Focusable = false; usedLevel.Height = 5; usedLevel.Content = Hw.Level(0, Ui.Res("Accent"), 5);
            StackPanel sticks = Hw.Stack(Hw.Gap(MemorySticks.Build(h, true), 0, 12), Hw.Gap(usedLevel, 0, 12), Hw.Gap(used, 0, 5));
            Button memory = Part(h.MemoryTitle, h.Memory.Speed > 0 ? h.Memory.Speed.ToString("N0", CultureInfo.InvariantCulture) + " MT/s" : "", "memory", sticks);
            Grid.SetRowSpan(memory, rows); Hw.At(g, memory, 0);
            LinkLine ml = new LinkLine();
            ml.Lines = Math.Max(1, Math.Min(4, h.Memory.Channels)); ml.Thickness = 5;
            foreach (HwSection s in h.MemorySections()) foreach (HwField f in s.Fields) if (f.Label == "Peak bandwidth") ml.Above = f.Value;
            ml.Below = h.Memory.Channels > 0 ? Fmt.Count(h.Memory.Channels, "channel") : "";
            Grid.SetRowSpan(ml, rows); Hw.At(g, ml, 1);

            // The processor, drawn from its real cores, with built-in graphics where they sit: inside it.
            CoreMap cores = new CoreMap(h.Cpu.Topology, true);
            TextBlock now = Hw.Number(" ", 12.5, "TextDim"); now.FontWeight = FontWeights.Normal;
            StackPanel inside = Hw.Stack(Hw.Gap(cores, 0, 12));
            foreach (GpuInfo x in h.Gpus)
            {
                if (!x.Integrated) continue;
                Border b = new Border(); b.Background = Ui.Res("Raised"); b.CornerRadius = new CornerRadius(4); b.Height = 20; b.Margin = new Thickness(0, 4, 0, 0);
                TextBlock t = Hw.Text(HardwareInfo.GpuName(x), "Dim", 10.5); t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; t.TextWrapping = TextWrapping.NoWrap;
                b.Child = t;
                inside.Children.Add(b);
            }
            inside.Children.Add(Hw.Gap(now, 0, 10));
            CpuTopology top = h.Cpu.Topology;
            string line = Fmt.Count(top.Cores.Count, "core") + ", " + Fmt.Count(top.ThreadCount, "thread") + (h.Cpu.Generation != null ? ", " + h.Cpu.Generation.CodeName : "");
            Button cpu = Part(h.Cpu.Name, line, "processor", inside);
            cpu.BorderBrush = Ui.Res("Accent");
            Grid.SetRowSpan(cpu, rows); Hw.At(g, cpu, 2);

            _live = delegate(SensorSample s)
            {
                cores.Update(s);
                now.Text = Hw.Show(s.CpuLoad, "0", "% busy") + (double.IsNaN(s.CpuMhz) ? "" : ", " + (s.CpuMhz / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " GHz") + (double.IsNaN(s.CpuWatts) ? "" : ", " + s.CpuWatts.ToString("0", CultureInfo.InvariantCulture) + " W");
                if (s.MemoryTotal > 0)
                {
                    double share = 1 - s.MemoryAvailable / (double)s.MemoryTotal;
                    usedLevel.Content = Hw.Level(share, Ui.Res(share > 0.9 ? "Warn" : "Accent"), 5);
                    used.Text = Fmt.Bytes(s.MemoryTotal - s.MemoryAvailable) + " in use";
                }
            };
            if (hidden == 0) return g;
            return Hw.Stack(g, Hw.Gap(Hw.Text(Fmt.Count(hidden, "more drive is", "more drives are") + " on the Storage tab.", "Dim"), 0, 8));
        }

        static string Lanes(int width) { return width <= 0 ? "" : width == 1 ? "1 lane" : width + " lanes"; }

        // ================================================================== processor
        static FrameworkElement Values(params LiveValue[] v)
        {
            Grid g = new Grid();
            for (int i = 0; i < v.Length; i++) { g.ColumnDefinitions.Add(new ColumnDefinition()); v[i].Margin = new Thickness(i == 0 ? 0 : 12, 0, i == v.Length - 1 ? 0 : 12, 0); Hw.At(g, v[i], i); }
            return g;
        }

        FrameworkElement Processor()
        {
            HardwareInfo h = _info;
            CoreMap cores = new CoreMap(h.Cpu.Topology, false);
            LiveValue load = new LiveValue("Load", "0", "%", 100, Ui.Res("Accent")), clock = new LiveValue("Fastest core now", "0.00", " GHz", h.Cpu.MaxMhz / 1000.0, Ui.Res("Teal"));
            LiveValue watts = new LiveValue("Processor power", "0.0", " W", 0, Ui.Res("Accent")), temp = new LiveValue("Board temperature", "0", " °C", 100, Ui.Res("Teal"));
            LiveValue times = new LiveValue("Multiplier now", "0.0", "", h.Cpu.BusMhz > 0 ? h.Cpu.MaxMhz / h.Cpu.BusMhz : 0, Ui.Res("Accent"));
            times.ToolTip = "The core clock is the bus clock (" + h.Cpu.BusMhz.ToString("0") + " MHz) times this number.";
            temp.ToolTip = "From the board's own sensor near the processor. The sensor inside the processor can only be read with a driver.";
            StackPanel page = Hw.Stack(Hw.Card(Hw.Stack(
                Hw.Text(h.Cpu.Name, "H2", 18),
                Hw.Gap(Hw.Text("Each tile is a core. It fills as the core gets busier.", "Dim"), 0, 2, 0, 14),
                cores,
                Hw.Gap(Values(load, clock, times, watts, temp), 0, 20))));
            Add(page, AdviceFor("processor"));
            Add(page, Sheet(h.ProcessorSections()));
            if (h.Cpu.Instructions.Count > 0)
                Add(page, Hw.Card(Hw.Stack(Hw.Text("Instructions", "H2"), Hw.Gap(Hw.Text("Extra commands this processor understands. Some programs and games require one, usually AVX2.", "Dim"), 0, 3, 0, 8), Hw.Text(string.Join(", ", h.Cpu.Instructions.ToArray()), "Body", 13))));
            Add(page, Hw.Text("Core voltage and the sensor inside the processor need a kernel driver, as CPU-Z installs. TuneForge does not install one, because such drivers are a known way in for malware.", "Dim", 12));
            _live = delegate(SensorSample s) { cores.Update(s); load.Set(s.CpuLoad); clock.Set(s.CpuMhz / 1000); times.Set(h.Cpu.BusMhz > 0 ? s.CpuMhz / h.Cpu.BusMhz : double.NaN); watts.Set(s.CpuWatts); temp.Set(s.BoardTemperature); };
            return page;
        }

        static void Add(StackPanel page, FrameworkElement e) { if (e != null) page.Children.Add(Hw.Gap(e, 0, page.Children.Count == 0 ? 0 : 14)); }

        // ================================================================== memory
        FrameworkElement MemoryTab()
        {
            HardwareInfo h = _info;
            LiveValue used = new LiveValue("In use", "0.0", " GB", h.Memory.Usable / 1073741824.0, Ui.Res("Accent")), free = new LiveValue("Available", "0.0", " GB", h.Memory.Usable / 1073741824.0, Ui.Res("Teal"));
            Grid g = Hw.Columns(new GridLength(1.7, GridUnitType.Star), Hw.Px(32), Hw.Star);
            Hw.At(g, MemorySticks.Build(h, false), 0);
            StackPanel live = Hw.Stack(used, Hw.Gap(free, 0, 14)); live.VerticalAlignment = VerticalAlignment.Center;
            Hw.At(g, live, 2);
            StackPanel page = Hw.Stack(Hw.Card(Hw.Stack(Hw.Text(h.MemoryTitle, "H2", 18), Hw.Gap(Hw.Text(h.MemoryLine, "Dim"), 0, 2, 0, 14), g)));
            Add(page, AdviceFor("memory"));
            if (h.Memory.TimingsOutdated) Add(page, TimingsCard());      // needs attention, so it comes before the specs
            Add(page, Sheet(h.MemorySections()));
            if (!h.Memory.TimingsOutdated) Add(page, TimingsCard());
            _live = delegate(SensorSample s) { used.Set((s.MemoryTotal - s.MemoryAvailable) / 1073741824.0); free.Set(s.MemoryAvailable / 1073741824.0); };
            return page;
        }

        /// <summary>Where the timings come from, and the way to bring them in. The values themselves stand in the sheet above.</summary>
        FrameworkElement TimingsCard()
        {
            MemoryInfo m = _info.Memory;
            bool have = m.Timings != null;
            string title = have ? "Timings come from CPU-Z" : m.TimingsOutdated ? "The imported timings no longer fit" : "Add timings and XMP profiles";
            string text = have
                ? "From the report saved on " + m.Timings.When.ToString("d MMMM yyyy", CultureInfo.InvariantCulture) + ". They stay until the memory, its speed or the BIOS changes. After changing timings by hand in the BIOS, import a new report."
                : (m.TimingsOutdated ? "The memory, its speed or the BIOS changed after the import, so the old values are hidden. " : "They can only be read with a kernel driver, which TuneForge does not install. The free program CPU-Z reads them. ")
                    + "In CPU-Z, open Tools and choose Save Report (.TXT), then import that file here.";
            StackPanel words = Hw.Stack(Hw.Text(title, "H2"), Hw.Gap(Hw.Text(text.Replace("CPU-Z", "CPU\u2011Z"), "Dim"), 0, 3));      // a hyphen that does not break the line
            words.VerticalAlignment = VerticalAlignment.Center;
            StackPanel buttons = new StackPanel(); buttons.Orientation = Orientation.Horizontal; buttons.VerticalAlignment = VerticalAlignment.Center;
            if (have || m.TimingsOutdated)
            {
                Button remove = new Button(); remove.Style = (Style)FindResource("BtnGhost"); remove.Content = "Remove"; remove.Margin = new Thickness(0, 0, 8, 0);
                AutomationProperties.SetName(remove, "Remove the imported timings");
                remove.Click += delegate { KeepTimings(null, "Imported timings removed."); };
                buttons.Children.Add(remove);
            }
            Button import = new Button(); import.Style = (Style)FindResource("Btn"); import.Content = "Import CPU-Z report";
            import.Click += delegate { ImportTimings(); };
            buttons.Children.Add(import);
            Grid g = Hw.Columns(Hw.Star, Hw.Px(24), GridLength.Auto);
            Hw.At(g, words, 0); Hw.At(g, buttons, 2);
            return Hw.Card(g);
        }

        async void ImportTimings()
        {
            Microsoft.Win32.OpenFileDialog dlg = new Microsoft.Win32.OpenFileDialog();
            dlg.Title = "Choose the report CPU-Z saved";
            dlg.Filter = "Text reports (*.txt)|*.txt";
            dlg.CheckFileExists = true;
            if (dlg.ShowDialog(Ui.Shell) != true) return;
            string file = dlg.FileName;
            HardwareInfo pc = _info;
            try
            {
                MemoryTimings t = await Ui.Bg<MemoryTimings>(delegate { return MemoryTimings.FromReport(file, pc); });
                if (pc == _info) KeepTimings(t, "Memory timings imported.");
            }
            catch (System.IO.InvalidDataException ex) { Ui.Shell.ShowToast(ex.Message); }
            catch (Exception ex) { Ui.Shell.ShowToast("The report could not be read. " + ex.Message); }
        }

        void KeepTimings(MemoryTimings t, string done)
        {
            _history = HardwareHistory.SetTimings(t);
            _info.UseTimings(t);
            Build();
            Ui.Shell.ShowToast(done);
        }

        // ================================================================== graphics
        FrameworkElement Graphics()
        {
            HardwareInfo h = _info;
            StackPanel page = new StackPanel();
            if (h.Gpus.Count == 0) page.Children.Add(Hw.Text("No graphics card was found. Check the display driver on the Drivers page.", "Dim"));
            List<LiveValue[]> rows = new List<LiveValue[]>();
            foreach (GpuInfo x in h.Gpus)
            {
                LiveValue load = new LiveValue("Load", "0", "%", 100, Ui.Res("Accent"));
                LiveValue mem = new LiveValue(x.Integrated ? "Shared memory used" : "Memory used", "0.0", " GB", (x.Integrated ? x.SharedBytes : x.DedicatedBytes) / 1073741824.0, Ui.Res("Teal"));
                LiveValue clock = null, temp = null, watts = null;
                List<LiveValue> shown = new List<LiveValue>(new LiveValue[] { load, mem });
                if (!x.Integrated)
                {
                    clock = new LiveValue("Clock", "#,0", " MHz", x.MaxCoreMhz, Ui.Res("Accent")); shown.Add(clock);
                    temp = new LiveValue("Temperature", "0", " °C", 100, Ui.Res("Teal")); shown.Add(temp);
                    watts = new LiveValue("Power", "0.0", " W", x.PowerLimitWatts, Ui.Res("Accent")); shown.Add(watts);
                }
                rows.Add(new LiveValue[] { load, mem, clock, temp, watts });
                Add(page, Device(Hw.Stack(Hw.Text(HardwareInfo.GpuName(x), "H2", 18), Hw.Gap(Hw.Text(HardwareInfo.GpuLine(x), "Dim"), 0, 2, 0, 14), Values(shown.ToArray())), h.GraphicsSections(x)));
            }
            FrameworkElement advice = AdviceFor("graphics");
            if (advice != null) page.Children.Insert(0, Hw.Gap(advice, 0, 0, 0, 14));
            _live = delegate(SensorSample s)
            {
                for (int i = 0; i < rows.Count && i < s.Gpus.Count; i++)
                {
                    GpuSample v = s.Gpus[i];
                    rows[i][0].Set(v.Load); rows[i][1].Set(v.UsedBytes < 0 ? double.NaN : v.UsedBytes / 1073741824.0);
                    if (rows[i][2] != null) { rows[i][2].Set(v.CoreMhz); rows[i][3].Set(v.Temperature); rows[i][4].Set(v.Watts); }
                }
            };
            return page;
        }

        // ================================================================== storage
        FrameworkElement Storage()
        {
            StackPanel page = new StackPanel();
            Add(page, AdviceFor("storage"));
            foreach (DiskInfo d in _info.Disks)
            {
                StackPanel card = Hw.Stack(Hw.Text(d.Model, "H2", 18), Hw.Gap(Hw.Text(HardwareInfo.DriveSize(d.Bytes) + " " + HardwareInfo.DiskLine(d) + (d.Temperature > 0 ? ", " + d.Temperature + " °C" : "") + (d.External ? ", external" : ""), "Dim"), 0, 2));
                foreach (VolumeInfo v in d.Volumes)
                {
                    Grid g = Hw.Columns(Hw.Star, GridLength.Auto);
                    Hw.At(g, Hw.Text(v.Letter + (v.Label.Length > 0 ? "  " + v.Label : "") + "  " + v.FileSystem, "Body", 13), 0);
                    Hw.At(g, Hw.Text(Fmt.Bytes(v.Free) + " free of " + Fmt.Bytes(v.Total), "Dim"), 1);
                    card.Children.Add(Hw.Gap(g, 0, 14, 0, 6));
                    card.Children.Add(Hw.Level(v.Total > 0 ? 1 - v.Free / (double)v.Total : 0, Ui.Res(v.Free < v.Total * 0.1 ? "Warn" : "Accent"), 8));
                }
                Add(page, Device(card, _info.StorageSections(d)));
            }
            if (_info.Disks.Count == 0) page.Children.Add(Hw.Text("No drives could be read.", "Dim"));
            return page;
        }

        // ================================================================== display
        FrameworkElement Display()
        {
            StackPanel page = new StackPanel();
            Add(page, AdviceFor("display"));
            foreach (DisplayInfo d in _info.Displays)
            {
                Grid g = Hw.Columns(GridLength.Auto, Hw.Px(24), Hw.Star);
                // The screen in its own proportions.
                double ratio = d.Width > 0 && d.Height > 0 ? d.Width / (double)d.Height : 16 / 9.0;
                Border screen = new Border();
                screen.Height = 92; screen.Width = Math.Min(260, 92 * ratio); screen.BorderBrush = Ui.Res("StrokeStrong"); screen.BorderThickness = new Thickness(3); screen.CornerRadius = new CornerRadius(5); screen.Background = Ui.Res("Bg0");
                TextBlock inside = Hw.Number(d.Width + " × " + d.Height, 14); inside.HorizontalAlignment = HorizontalAlignment.Center; inside.VerticalAlignment = VerticalAlignment.Center;
                screen.Child = inside;
                Hw.At(g, screen, 0);
                StackPanel words = Hw.Stack(Hw.Text(Capital(HardwareInfo.DisplayTitle(d)), "H2", 18), Hw.Gap(Hw.Text(HardwareInfo.Hz(d.RefreshHz) + (d.Connection.Length > 0 ? ", " + d.Connection.ToLowerInvariant().Replace("displayport", "DisplayPort").Replace("hdmi", "HDMI").Replace("vga", "VGA").Replace("dvi", "DVI").Replace("usb", "USB") : ""), "Dim"), 0, 2));
                words.VerticalAlignment = VerticalAlignment.Center;
                Hw.At(g, words, 2);
                Add(page, Device(g, _info.DisplaySections(d)));
            }
            if (_info.Displays.Count == 0) page.Children.Add(Hw.Text("No screen is connected.", "Dim"));
            return page;
        }

        static string Capital(string s) { return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1); }

        // ================================================================== battery
        FrameworkElement Battery()
        {
            StackPanel page = new StackPanel();
            Add(page, AdviceFor("battery"));
            foreach (BatteryInfo b in _info.Batteries)
            {
                StackPanel card = Hw.Stack(Hw.Text(b.HealthPercent > 0 ? "Keeps " + b.HealthPercent.ToString("0") + "% of its original capacity" : "Battery", "H2", 18));
                if (b.DesignMwh > 0 && b.FullMwh > 0)
                {
                    card.Children.Add(Hw.Gap(Hw.Text((b.FullMwh / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " of " + (b.DesignMwh / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " Wh", "Dim"), 0, 2, 0, 12));
                    card.Children.Add(Hw.Level(b.FullMwh / (double)b.DesignMwh, Ui.Res(b.HealthPercent < 60 ? "Warn" : "Ok"), 10));
                }
                if (b.ChargePercent > 0) card.Children.Add(Hw.Gap(Hw.Text("Charged to " + b.ChargePercent.ToString("0") + "% now" + (b.OnMains ? ", plugged in" : ""), "Dim"), 0, 10));
                Add(page, Device(card, _info.BatterySections(b)));
            }
            return page;
        }

        // ================================================================== speed test
        FrameworkElement Speed()
        {
            StackPanel page = new StackPanel();
            SpeedResult now = _history.Speeds.Count > 0 ? _history.Speeds[0] : null, before = SpeedTest.Comparable(_history.Speeds);
            Button run = new Button();
            run.Style = (Style)FindResource("BtnPrimary"); run.Content = now == null ? "Run the test" : "Run again"; run.VerticalAlignment = VerticalAlignment.Top;
            ProgressBar bar = new ProgressBar(); bar.Maximum = 1; bar.Margin = new Thickness(0, 14, 0, 0); bar.Visibility = Visibility.Collapsed;
            TextBlock step = Hw.Text(now == null ? "Takes about ten seconds. Close games and heavy programs first, and plug in a laptop." : When(now), "Dim");
            Grid head = Hw.Columns(Hw.Star, GridLength.Auto);
            Hw.At(head, Hw.Stack(Hw.Text("How fast is this PC?", "H2", 18), Hw.Gap(step, 0, 2)), 0);
            Hw.At(head, run, 1);
            StackPanel card = Hw.Stack(head, bar);
            if (now != null)
            {
                card.Children.Add(Hw.Gap(Score("One core", now.SingleMhz > 0 ? "Reached " + HardwareInfo.Ghz(Math.Round(now.SingleMhz / 100) * 100) : "Everyday use and most games", now.Single, before == null ? 0 : before.Single, Best(delegate(SpeedResult r) { return r.Single; }), "#,0", " points", false), 0, 22));
                card.Children.Add(Hw.Gap(Score("All cores", now.HeldMhz > 0 ? "All cores held " + HardwareInfo.Ghz(Math.Round(now.HeldMhz / 100) * 100) : "Video, compiling, heavy work", now.Multi, before == null ? 0 : before.Multi, Best(delegate(SpeedResult r) { return r.Multi; }), "#,0", " points", false), 0, 16));
                card.Children.Add(Hw.Gap(Score("Memory speed", "Copying large blocks", now.MemoryGBs, before == null ? 0 : before.MemoryGBs, Best(delegate(SpeedResult r) { return r.MemoryGBs; }), "0.0", " GB/s", false), 0, 16));
                card.Children.Add(Hw.Gap(Score("Memory response", "Shorter is better", now.LatencyNs, before == null ? 0 : before.LatencyNs, Best(delegate(SpeedResult r) { return r.LatencyNs; }), "0", " ns", true), 0, 16));
            }
            page.Children.Add(Hw.Card(card));
            if (now != null)
            {
                HwAdvice note = SpeedTest.Explain(now, before, _info.Cpu);
                if (note != null) Add(page, AdviceRow(note));
            }
            Add(page, Hw.Text("Compare this PC with itself: before and after an upgrade, or plugged in and on battery. The points mean nothing next to other programs' scores. One performance core of an Intel Core i5-12450H gets about 1,000 at full speed. Other programs, heat and the power mode all move the result, so close programs and run it twice.", "Dim", 12.5));
            Add(page, Stability());
            if (_history.Speeds.Count > 1) Add(page, Earlier());

            run.Click += async delegate
            {
                if (_testing || _burn != null) return;
                _testing = true;
                Watch();                                          // reading sensors would disturb the test
                run.IsEnabled = false; bar.Visibility = Visibility.Visible;
                _test = new CancellationTokenSource();
                try
                {
                    HardwareInfo info = _info;
                    SpeedResult r = await Ui.Bg<SpeedResult>(delegate
                    {
                        return SpeedTest.Run(info, delegate(string what, double done) { if (what != "Done") Dispatcher.BeginInvoke(new Action(delegate { step.Text = "Testing: " + what.ToLowerInvariant(); bar.Value = done; })); }, _test.Token);
                    });
                    if (r != null) _history = await Ui.Bg<HardwareHistory>(delegate { return HardwareHistory.AddSpeed(r); });
                }
                catch (Exception ex) { Ui.Shell.ShowToast("The speed test could not finish. " + ex.Message); }
                _testing = false;
                Watch();
                if (_tab == "speed" && Search.Text.Length == 0) Build();
            };
            return page;
        }

        void StopBurn() { if (_burn != null) _burn.Cancel(); }

        /// <summary>Every core at full load with answers checked: for a new processor, cooler, or overclock.</summary>
        FrameworkElement Stability()
        {
            Button go = new Button();
            go.Style = (Style)FindResource("Btn"); go.Content = "Start"; go.VerticalAlignment = VerticalAlignment.Top; go.MinWidth = 84;
            AutomationProperties.SetName(go, "Start the stability test");
            WrapPanel lengths = new WrapPanel(); lengths.Margin = new Thickness(0, 0, 12, 0);
            int minutes = 1;
            foreach (int m in new int[] { 1, 10, 30 })
            {
                int mine = m;
                RadioButton r = new RadioButton();
                r.Style = (Style)FindResource("Chip"); r.GroupName = "BurnLength"; r.Content = m == 1 ? "1 minute" : m + " minutes"; r.IsChecked = m == 1;
                r.Checked += delegate { minutes = mine; };
                lengths.Children.Add(r);
            }
            Grid head = Hw.Columns(Hw.Star, GridLength.Auto, GridLength.Auto);
            TextBlock line = Hw.Text("Runs every core flat out and checks each answer. Use it after fitting a processor or cooler, or after overclocking. The PC gets warm and the fans get loud.", "Dim");
            line.MaxWidth = 460; line.HorizontalAlignment = HorizontalAlignment.Left;
            Hw.At(head, Hw.Stack(Hw.Text("Does it stay stable?", "H2"), Hw.Gap(line, 0, 3)), 0);
            Hw.At(head, lengths, 1); Hw.At(head, go, 2);
            StackPanel body = new StackPanel(), card = Hw.Stack(head, body);
            if (_stability != null) body.Children.Add(Hw.Gap(AdviceRow(StabilityTest.Explain(_stability, _info.Cpu)), 0, 16));

            go.Click += async delegate
            {
                if (_burn != null) { StopBurn(); return; }
                if (_testing) return;
                CancellationTokenSource mine = _burn = new CancellationTokenSource();
                go.Content = "Stop"; AutomationProperties.SetName(go, "Stop the stability test"); lengths.IsEnabled = false;
                int seconds = minutes * 60;
                ProgressBar bar = new ProgressBar(); bar.Maximum = seconds;
                TextBlock left = Hw.Text("Starting", "Dim");
                LiveValue clock = new LiveValue("All cores", "0.00", " GHz", _info.Cpu.MaxMhz / 1000.0, Ui.Res("Teal")), watts = new LiveValue("Processor power", "0.0", " W", 0, Ui.Res("Accent")), temp = new LiveValue("Board temperature", "0", " °C", 100, Ui.Res("Teal"));
                body.Children.Clear();
                body.Children.Add(Hw.Gap(bar, 0, 16, 0, 6)); body.Children.Add(left); body.Children.Add(Hw.Gap(Values(clock, watts, temp), 0, 14));
                try
                {
                    _stability = await Ui.Bg<StabilityResult>(delegate
                    {
                        return StabilityTest.Run(seconds, delegate(StabilityStatus s)
                        {
                            Dispatcher.BeginInvoke(new Action(delegate
                            {
                                bar.Value = s.Seconds;
                                TimeSpan rest = TimeSpan.FromSeconds(Math.Max(0, seconds - s.Seconds));
                                left.Text = (int)rest.TotalMinutes + ":" + rest.Seconds.ToString("00") + " left, " + s.Checks.ToString("#,0") + " calculations, " + (s.Errors == 0 ? "none wrong" : s.Errors.ToString("#,0") + " wrong");
                                clock.Set(s.Mhz / 1000); watts.Set(s.Watts); temp.Set(s.Temperature);
                            }));
                        }, mine.Token);
                    });
                }
                catch (Exception ex) { Ui.Shell.ShowToast("The stability test could not finish. " + ex.Message); }
                _burn = null;
                if (_tab == "speed" && Search.Text.Length == 0) Build();
            };
            return Hw.Card(card);
        }

        static string When(SpeedResult r) { return "Tested " + r.When.ToString("d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture) + (r.OnBattery ? ", on battery" : ""); }

        double Best(Func<SpeedResult, double> pick)
        {
            double best = 0;
            foreach (SpeedResult r in _history.Speeds) best = Math.Max(best, pick(r));
            return best;
        }

        static FrameworkElement Score(string name, string what, double value, double before, double scale, string format, string unit, bool lowerIsBetter)
        {
            Grid g = Hw.Columns(Hw.Px(210), Hw.Star, Hw.Px(130), Hw.Px(130));
            TextBlock n = Hw.Text(name, "Body", 13.5); n.FontWeight = FontWeights.SemiBold;
            Hw.At(g, Hw.Stack(n, Hw.Text(what, "Dim", 12)), 0);
            FrameworkElement level = Hw.Level(scale > 0 ? value / scale : 0, Ui.Res(lowerIsBetter ? "Teal" : "Accent"), 10); level.VerticalAlignment = VerticalAlignment.Center;
            Hw.At(g, level, 1);
            TextBlock v = Hw.Number(Hw.Show(value, format, unit), 17); v.HorizontalAlignment = HorizontalAlignment.Right; v.VerticalAlignment = VerticalAlignment.Center;
            Hw.At(g, v, 2);
            if (before > 0)
            {
                double change = (value / before - 1) * 100;
                bool better = lowerIsBetter ? change < 0 : change > 0;
                // Runs differ by a few percent on their own; that is not a change.
                bool same = Math.Abs(change) < 5;
                TextBlock c = Hw.Text(same ? "Same as before" : Math.Abs(change).ToString("0") + "% " + (better ? "better" : "worse"), "Dim", 12.5, same ? "TextDim" : better ? "Ok" : "Warn");
                c.HorizontalAlignment = HorizontalAlignment.Right; c.VerticalAlignment = VerticalAlignment.Center;
                Hw.At(g, c, 3);
            }
            return g;
        }

        FrameworkElement Earlier()
        {
            StackPanel p = Hw.Stack(Hw.Gap(Hw.Text("Earlier tests", "H2"), 0, 0, 0, 8));
            p.Children.Add(TestRow("When", "Processor and memory", "One core", "All cores", "Memory", true));
            for (int i = 0; i < _history.Speeds.Count && i < 10; i++)
            {
                SpeedResult r = _history.Speeds[i];
                p.Children.Add(TestRow(r.When.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture), r.Cpu + ", " + r.Memory + (r.OnBattery ? ", on battery" : ""), r.Single.ToString("#,0"), r.Multi.ToString("#,0"), r.MemoryGBs.ToString("0.0", CultureInfo.InvariantCulture) + " GB/s", false));
            }
            return Hw.Card(p);
        }

        static FrameworkElement TestRow(string a, string b, string c, string d, string e, bool head)
        {
            Grid g = Hw.Columns(Hw.Px(150), Hw.Star, Hw.Px(90), Hw.Px(90), Hw.Px(100));
            string[] all = { a, b, c, d, e };
            for (int i = 0; i < all.Length; i++)
            {
                TextBlock t = Hw.Text(all[i], head ? "Dim" : "Body", head ? 12 : 13);
                System.Windows.Documents.Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
                if (i > 1) t.HorizontalAlignment = HorizontalAlignment.Right;
                Hw.At(g, t, i);
            }
            return Hw.Gap(g, 0, 5, 0, 0);
        }

        // ================================================================== search
        FrameworkElement Found(string find)
        {
            HardwareInfo h = _info;
            List<HwSection> hits = new List<HwSection>();
            Collect(hits, "Processor", h.ProcessorSections(), find);
            if (h.Cpu.Instructions.Count > 0) { HwSection i = new HwSection("x"); i.Add("Instructions", string.Join(", ", h.Cpu.Instructions.ToArray())); Collect(hits, "Processor", new List<HwSection>(new HwSection[] { i }), find); }
            Collect(hits, "Memory", h.MemorySections(), find);
            foreach (GpuInfo g in h.Gpus) Collect(hits, HardwareInfo.GpuName(g), h.GraphicsSections(g), find);
            Collect(hits, "PC and motherboard", h.BoardSections(), find);
            foreach (DiskInfo d in h.Disks) Collect(hits, d.Model, h.StorageSections(d), find);
            foreach (DisplayInfo d in h.Displays) Collect(hits, Capital(HardwareInfo.DisplayTitle(d)), h.DisplaySections(d), find);
            foreach (BatteryInfo b in h.Batteries) Collect(hits, "Battery", h.BatterySections(b), find);
            if (hits.Count == 0) return Hw.Text("No spec matches \"" + find + "\". Try a word such as cache, slot, BIOS or refresh.", "Dim", 13.5);
            return Sheet(hits);
        }

        static void Collect(List<HwSection> hits, string title, List<HwSection> sections, string find)
        {
            HwSection to = hits.Find(delegate(HwSection s) { return s.Title == title; });
            foreach (HwSection s in sections)
                foreach (HwField f in s.Fields)
                {
                    bool named = f.Label.IndexOf(find, StringComparison.CurrentCultureIgnoreCase) >= 0 || s.Title.IndexOf(find, StringComparison.CurrentCultureIgnoreCase) >= 0 || title.IndexOf(find, StringComparison.CurrentCultureIgnoreCase) >= 0;
                    // A hidden value must not give itself away by turning up in a search.
                    if (!named && (f.Private || f.Value.IndexOf(find, StringComparison.CurrentCultureIgnoreCase) < 0)) continue;
                    if (to == null) { to = new HwSection(title); hits.Add(to); }
                    to.Fields.Add(f);
                }
        }

        // ================================================================== actions
        async void OnRefresh(object sender, RoutedEventArgs e)
        {
            await Read();
            Ui.Shell.ShowToast("Hardware read again.");
        }

        void OnCopy(object sender, RoutedEventArgs e)
        {
            if (_info != null && SpecSheet.Clip(_info.Summary())) Ui.Shell.ShowToast("Summary copied. It contains no serial numbers.");
        }

        async void OnSave(object sender, RoutedEventArgs e)
        {
            if (_info == null) return;
            bool serials = PrivateSwitch.IsChecked == true;
            HardwareInfo info = _info;
            try
            {
                string file = await Ui.Bg<string>(delegate
                {
                    return SystemReport.Save("Hardware report by TuneForge " + AppInfo.Version + ", " + info.ReadAt.ToString("yyyy-MM-dd HH:mm") + "\r\n" +
                        (serials ? "Contains serial numbers: read it before sending it to anyone.\r\n" : "Contains no serial numbers.\r\n") + "\r\n" + info.Summary() + "\r\n" + info.FullText(serials), "Hardware report");
                });
                Ui.OpenTarget(file);
                Ui.Shell.ShowToast("Saved: " + file);
            }
            catch (Exception ex) { Ui.Shell.ShowToast("The report could not be saved. " + ex.Message); }
        }
    }
}
