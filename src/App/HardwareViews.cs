using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using TuneForge.Core;
using TuneForge.Core.Hardware;

namespace TuneForge.App
{
    /// <summary>Small builders shared by the views of the Hardware page, all on the app's own text styles and colours.</summary>
    static class Hw
    {
        public static TextBlock Text(string text, string style, double size = 0, string brush = null)
        {
            TextBlock t = new TextBlock();
            t.Style = (Style)Application.Current.FindResource(style);
            t.Text = text ?? "";
            if (size > 0) t.FontSize = size;
            if (brush != null) t.Foreground = Ui.Res(brush);
            return t;
        }

        /// <summary>A number that changes while you watch: fixed-width digits, so the line does not jitter.</summary>
        public static TextBlock Number(string text, double size, string brush = "Text")
        {
            TextBlock t = Text(text, "Body", size, brush);
            t.FontFamily = (FontFamily)Application.Current.FindResource("DisplayFont");
            t.FontWeight = FontWeights.SemiBold;
            t.TextWrapping = TextWrapping.NoWrap;
            Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
            return t;
        }

        public static Border Card(UIElement child)
        {
            Border b = new Border();
            b.Style = (Style)Application.Current.FindResource("CardBox");
            b.Child = child;
            return b;
        }

        public static StackPanel Stack(params UIElement[] children)
        {
            StackPanel p = new StackPanel();
            foreach (UIElement c in children) if (c != null) p.Children.Add(c);
            return p;
        }

        public static T Gap<T>(T e, double left, double top, double right = 0, double bottom = 0) where T : FrameworkElement
        {
            e.Margin = new Thickness(left, top, right, bottom);
            return e;
        }

        public static Grid Columns(params GridLength[] widths)
        {
            Grid g = new Grid();
            foreach (GridLength w in widths) { ColumnDefinition c = new ColumnDefinition(); c.Width = w; g.ColumnDefinitions.Add(c); }
            return g;
        }

        public static readonly GridLength Star = new GridLength(1, GridUnitType.Star);
        public static GridLength Px(double v) { return new GridLength(v); }

        public static T At<T>(Grid g, T e, int column, int row = 0) where T : UIElement
        {
            Grid.SetColumn(e, column); Grid.SetRow(e, row);
            g.Children.Add(e);
            return e;
        }

        /// <summary>A horizontal level: how much of something is used. Drawn with rounded ends on a dark track.</summary>
        public static FrameworkElement Level(double share, Brush fill, double height = 6)
        {
            share = Math.Max(0, Math.Min(1, double.IsNaN(share) ? 0 : share));
            Grid g = Columns(new GridLength(share, GridUnitType.Star), new GridLength(1 - share, GridUnitType.Star));
            Border track = new Border(); track.Background = Ui.Res("Raised"); track.CornerRadius = new CornerRadius(height / 2); track.Height = height;
            Grid.SetColumnSpan(track, 2); g.Children.Add(track);
            if (share > 0) { Border f = new Border(); f.Background = fill; f.CornerRadius = new CornerRadius(height / 2); f.Height = height; f.MinWidth = height; At(g, f, 0); }
            return g;
        }

        public static string Show(double v, string format, string unit) { return double.IsNaN(v) ? "–" : v.ToString(format, CultureInfo.InvariantCulture) + unit; }
    }

    /// <summary>The last minute of a value as a line with a soft fill.</summary>
    public class Spark : FrameworkElement
    {
        const int Points = 60;
        readonly List<double> _values = new List<double>();
        /// <summary>The value at the top edge. 0 = the highest value seen.</summary>
        public double Maximum;
        public Brush Line = Brushes.DodgerBlue;

        public void Push(double v)
        {
            _values.Add(v);
            if (_values.Count > Points) _values.RemoveAt(0);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 2) return;
            Pen floor = new Pen(Ui.Res("Stroke"), 1);
            dc.DrawLine(floor, new Point(0, h - 0.5), new Point(w, h - 0.5));
            double max = Maximum;
            if (max <= 0) foreach (double v in _values) if (v > max) max = v * 1.15;
            if (max <= 0 || _values.Count < 2) return;
            StreamGeometry line = new StreamGeometry(), area = new StreamGeometry();
            using (StreamGeometryContext l = line.Open()) using (StreamGeometryContext a = area.Open())
            {
                bool open = false; double lastX = 0;
                for (int i = 0; i < _values.Count; i++)
                {
                    if (double.IsNaN(_values[i])) continue;
                    double x = w - (_values.Count - 1 - i) * w / (Points - 1);
                    Point p = new Point(x, h - 1.5 - Math.Min(1, _values[i] / max) * (h - 4));
                    if (!open) { l.BeginFigure(p, false, false); a.BeginFigure(new Point(x, h), true, true); a.LineTo(p, false, false); open = true; }
                    else { l.LineTo(p, true, true); a.LineTo(p, false, true); }
                    lastX = x;
                }
                if (open) a.LineTo(new Point(lastX, h), false, false);
            }
            Brush soft = Line.Clone(); soft.Opacity = 0.13;
            dc.DrawGeometry(soft, null, area);
            Pen pen = new Pen(Line, 1.6); pen.LineJoin = PenLineJoin.Round;
            dc.DrawGeometry(null, pen, line);
        }
    }

    /// <summary>One live value with its last minute underneath.</summary>
    public class LiveValue : StackPanel
    {
        readonly TextBlock _value;
        readonly Spark _spark = new Spark();
        readonly string _format, _unit, _label;

        public LiveValue(string label, string format, string unit, double maximum, Brush line)
        {
            _label = label; _format = format; _unit = unit;
            Children.Add(Hw.Text(label, "Dim", 12));
            _value = Hw.Number("–", 21);
            Children.Add(_value);
            _spark.Height = 26; _spark.Margin = new Thickness(0, 6, 0, 0); _spark.Maximum = maximum; _spark.Line = line;
            Children.Add(_spark);
        }

        public void Set(double v)
        {
            _value.Text = Hw.Show(v, _format, _unit);
            AutomationProperties.SetName(_value, _label + ": " + _value.Text);
            _spark.Push(v);
        }
    }

    // ==================================================================== the processor, drawn as it is built
    /// <summary>
    /// The processor's real layout: every core as a tile that fills with its load, grouped by the caches the
    /// cores share. Fast and efficient cores differ in size and colour, as they do on the chip.
    /// </summary>
    public class CoreMap : StackPanel
    {
        class Tile { public CpuCore Core; public Border Fill; public TextBlock Clock; public double Height; }
        readonly List<Tile> _tiles = new List<Tile>();
        readonly bool _compact;

        public static string CoreName(CpuTopology t, CpuCore c)
        {
            int n = 0;
            foreach (CpuCore x in t.Cores) { if (x.Performance == c.Performance || !t.Hybrid) n++; if (x == c) break; }
            return t.Hybrid ? (c.Performance ? "P" : "E") + n : n.ToString();
        }

        public CoreMap(CpuTopology t, bool compact)
        {
            _compact = compact;
            // Outer groups: cores sharing a last-level cache (a chiplet on many AMD chips). Inner: cores sharing an L2.
            List<CpuCache> l3 = t.Caches.FindAll(delegate(CpuCache c) { return c.Level == 3; });
            List<CpuCore> left = new List<CpuCore>(t.Cores);
            if (l3.Count == 0) l3.Add(null);
            foreach (CpuCache outer in l3)
            {
                List<CpuCore> mine = outer == null ? left : left.FindAll(delegate(CpuCore c) { return outer.Threads.Contains(c.Threads[0]); });
                if (mine.Count == 0) continue;
                if (outer != null) left = left.FindAll(delegate(CpuCore c) { return !mine.Contains(c); });
                Children.Add(Die(t, mine, outer, l3.Count > 1));
            }
            // Cores outside every shared cache (some low-power cores have none).
            if (l3[0] != null && left.Count > 0) Children.Add(Die(t, left, null, true));
        }

        UIElement Die(CpuTopology t, List<CpuCore> cores, CpuCache l3, bool several)
        {
            Grid row = new Grid();
            List<UIElement> blocks = new List<UIElement>();
            List<double> weights = new List<double>();
            List<CpuCore> left = new List<CpuCore>(cores);
            while (left.Count > 0)
            {
                CpuCore first = left[0];
                CpuCache l2 = t.Caches.Find(delegate(CpuCache c) { return c.Level == 2 && c.Threads.Contains(first.Threads[0]); });
                List<CpuCore> together = l2 == null ? new List<CpuCore>(new CpuCore[] { first }) : left.FindAll(delegate(CpuCore c) { return l2.Threads.Contains(c.Threads[0]); });
                left.RemoveAll(delegate(CpuCore c) { return together.Contains(c); });
                blocks.Add(Cluster(t, together, l2));
                weights.Add(together.Count == 1 ? 1 : Math.Ceiling(together.Count / 2.0) * 0.72);
            }
            double gap = _compact ? 4 : 8;
            int perRow = Math.Min(blocks.Count, _compact ? 8 : 8);
            int rows = (blocks.Count + perRow - 1) / perRow;
            StackPanel all = new StackPanel();
            for (int r = 0; r < rows; r++)
            {
                Grid g = new Grid();
                for (int i = 0; i < perRow; i++)
                {
                    int n = r * perRow + i;
                    ColumnDefinition c = new ColumnDefinition();
                    c.Width = new GridLength(n < blocks.Count ? weights[n] : 1, GridUnitType.Star);
                    g.ColumnDefinitions.Add(c);
                    if (n >= blocks.Count) continue;
                    FrameworkElement b = (FrameworkElement)blocks[n];
                    b.Margin = new Thickness(i == 0 ? 0 : gap / 2, r == 0 ? 0 : gap, i == perRow - 1 ? 0 : gap / 2, 0);
                    Hw.At(g, b, i);
                }
                all.Children.Add(g);
            }
            if (l3 != null)
            {
                string who = several ? "shared by these " + cores.Count + " cores" : "shared by all cores";
                Border strip = Strip("L3 cache  " + CpuTopology.Size(l3.Bytes) + (_compact ? "" : ", " + who));
                strip.Margin = new Thickness(0, gap, 0, 0);
                all.Children.Add(strip);
            }
            all.Margin = new Thickness(0, Children.Count == 0 ? 0 : gap * 2, 0, 0);
            return all;
        }

        Border Strip(string text)
        {
            Border b = new Border();
            b.Background = Ui.Res("Raised"); b.CornerRadius = new CornerRadius(_compact ? 4 : 6); b.Height = _compact ? 20 : 28;
            TextBlock t = Hw.Text(text, "Dim", _compact ? 10.5 : 12);
            t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; t.TextWrapping = TextWrapping.NoWrap;
            b.Child = t;
            return b;
        }

        FrameworkElement Cluster(CpuTopology t, List<CpuCore> cores, CpuCache l2)
        {
            Grid g = new Grid();
            double gap = _compact ? 3 : 6, whole = _compact ? 50 : 116;
            int rows = cores.Count == 1 ? 1 : 2, cols = (cores.Count + rows - 1) / rows;
            for (int i = 0; i < cols; i++) g.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < rows; i++) g.RowDefinitions.Add(new RowDefinition());
            double height = rows == 1 ? whole : (whole - gap) / 2;
            for (int i = 0; i < cores.Count; i++)
            {
                int c = i % cols, r = i / cols;
                FrameworkElement e = CoreTile(t, cores[i], height);
                e.Margin = new Thickness(c == 0 ? 0 : gap / 2, r == 0 ? 0 : gap, c == cols - 1 ? 0 : gap / 2, 0);
                Hw.At(g, e, c, r);
            }
            StackPanel p = new StackPanel();
            p.Children.Add(g);
            if (l2 != null && !_compact)
            {
                Border s = Strip("L2  " + CpuTopology.Size(l2.Bytes));
                s.Margin = new Thickness(0, 6, 0, 0); s.Height = 24;
                p.Children.Add(s);
            }
            return p;
        }

        FrameworkElement CoreTile(CpuTopology t, CpuCore core, double height)
        {
            Tile x = new Tile();
            x.Core = core; x.Height = height - 2;
            string name = CoreName(t, core);
            Border frame = new Border();
            frame.Height = height; frame.CornerRadius = new CornerRadius(_compact ? 4 : 7); frame.BorderThickness = new Thickness(1);
            frame.BorderBrush = Ui.Res("StrokeStrong"); frame.Background = Ui.Res("Bg0"); frame.ClipToBounds = true;
            Grid g = new Grid();
            x.Fill = new Border();
            x.Fill.VerticalAlignment = VerticalAlignment.Bottom; x.Fill.Height = 0; x.Fill.CornerRadius = _compact ? new CornerRadius(0, 0, 3, 3) : new CornerRadius(0, 0, 6, 6);
            x.Fill.Background = Ui.Res(core.Performance ? "Accent" : "Teal"); x.Fill.Opacity = 0.5;
            g.Children.Add(x.Fill);
            if (_compact)
            {
                TextBlock n = Hw.Text(name, "Dim", 10, "TextDim");
                n.HorizontalAlignment = HorizontalAlignment.Center; n.VerticalAlignment = VerticalAlignment.Center;
                g.Children.Add(n);
            }
            else
            {
                bool tall = height > 80;
                TextBlock n = Hw.Text(name, "Body", 12);
                n.Margin = new Thickness(9, tall ? 7 : 4, 0, 0); n.HorizontalAlignment = HorizontalAlignment.Left; n.VerticalAlignment = VerticalAlignment.Top;
                g.Children.Add(n);
                x.Clock = Hw.Number("", tall ? 16 : 12.5);
                x.Clock.HorizontalAlignment = tall ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                x.Clock.VerticalAlignment = VerticalAlignment.Bottom;
                x.Clock.Margin = tall ? new Thickness(9, 0, 0, 7) : new Thickness(0, 0, 8, 5);
                g.Children.Add(x.Clock);
            }
            frame.Child = g;
            frame.ToolTip = (t.Hybrid ? (core.Performance ? "Performance core " : "Efficient core ") : "Core ") + name.TrimStart('P', 'E') + ", " + Fmt.Count(core.Threads.Count, "thread");
            AutomationProperties.SetName(frame, (string)frame.ToolTip);
            _tiles.Add(x);
            return frame;
        }

        public void Update(SensorSample s)
        {
            foreach (Tile x in _tiles)
            {
                double load = s.CoreLoad(x.Core), mhz = s.CoreMhz(x.Core);
                double to = double.IsNaN(load) ? 0 : x.Height * load / 100;
                DoubleAnimation a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 450 : 0));
                a.EasingFunction = new QuadraticEase();
                x.Fill.BeginAnimation(HeightProperty, a);
                if (x.Clock != null) x.Clock.Text = double.IsNaN(mhz) ? "" : (mhz / 1000).ToString("0.00", CultureInfo.InvariantCulture) + " GHz";
            }
        }
    }

    // ==================================================================== memory sticks
    /// <summary>The memory slots as they sit in the PC: a stick with its chips for each module, a dashed outline for each free slot.</summary>
    static class MemorySticks
    {
        public static FrameworkElement Build(HardwareInfo h, bool compact)
        {
            StackPanel p = new StackPanel();
            int n = Math.Max(h.Memory.Slots, h.Memory.Modules.Count);
            for (int i = 0; i < n && i < 16; i++)
            {
                MemoryModule m = i < h.Memory.Modules.Count ? h.Memory.Modules[i] : null;
                bool small = compact || n > 4;                      // many slots: smaller sticks, so they still fit
                FrameworkElement s = m == null || m.Empty ? Free(h.SlotTitle(i), small) : Stick(h, m, i, small);
                s.Margin = new Thickness(0, i == 0 ? 0 : compact ? 7 : 12, 0, 0);
                p.Children.Add(s);
            }
            return p;
        }

        static FrameworkElement Free(string slot, bool compact)
        {
            Grid g = new Grid(); g.Height = compact ? 44 : 74;
            Rectangle r = new Rectangle();
            r.RadiusX = r.RadiusY = 5; r.Stroke = Ui.Res("StrokeStrong"); r.StrokeDashArray = new DoubleCollection(new double[] { 4, 3 });
            g.Children.Add(r);
            TextBlock t = Hw.Text(slot + " is free", "Dim", compact ? 11.5 : 13);
            t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(t);
            return g;
        }

        static FrameworkElement Stick(HardwareInfo h, MemoryModule m, int index, bool compact)
        {
            // The board of the module: text, a row of chips, and the contact edge with its notch.
            double height = compact ? 44 : 74;
            StackPanel all = new StackPanel();
            Border board = new Border();
            board.Height = height - 6; board.CornerRadius = new CornerRadius(5, 5, 0, 0); board.Background = Ui.Res("AccentSoft");
            Grid g = compact ? Hw.Columns(GridLength.Auto, Hw.Star) : Hw.Columns(Hw.Star, GridLength.Auto);
            StackPanel words = new StackPanel(); words.VerticalAlignment = VerticalAlignment.Center; words.Margin = new Thickness(compact ? 10 : 16, 0, 8, 0);
            words.Children.Add(Hw.Number(HardwareInfo.MemorySize(m.Bytes), compact ? 13.5 : 18));
            if (!compact) { TextBlock d = Hw.Text((m.Manufacturer + "  " + m.PartNumber).Trim(), "Dim", 12); d.TextWrapping = TextWrapping.NoWrap; d.TextTrimming = TextTrimming.CharacterEllipsis; words.Children.Add(d); }
            Hw.At(g, words, 0);
            // In the small version the chips give way when the window is narrow, never the size.
            System.Windows.Controls.Primitives.UniformGrid chips = new System.Windows.Controls.Primitives.UniformGrid(); chips.Rows = 1;
            chips.MaxWidth = compact ? 64 : 8 * 33; chips.HorizontalAlignment = HorizontalAlignment.Right; chips.VerticalAlignment = VerticalAlignment.Center; chips.Margin = new Thickness(0, 0, compact ? 8 : 16, 0);
            for (int i = 0; i < (compact ? 4 : 8); i++)
            {
                Border c = new Border(); c.Background = Ui.Res("Bg0"); c.CornerRadius = new CornerRadius(2); c.Height = compact ? 20 : 34; if (!compact) c.Width = 26;
                else { Border wide = new Border(); wide.Width = 12; c.Child = wide; }      // asks for 12, takes less when there is less
                c.Margin = new Thickness(compact ? 2 : 3.5, 0, compact ? 2 : 3.5, 0);
                chips.Children.Add(c);
            }
            Hw.At(g, chips, 1);
            board.Child = g;
            all.Children.Add(board);
            Grid edge = Hw.Columns(new GridLength(0.42, GridUnitType.Star), Hw.Px(compact ? 6 : 10), new GridLength(0.58, GridUnitType.Star));
            foreach (int c in new int[] { 0, 2 }) { Rectangle r = new Rectangle(); r.Height = 5; r.Fill = Ui.Res("Contacts"); Hw.At(edge, r, c); }
            edge.Margin = new Thickness(compact ? 5 : 8, 0, compact ? 5 : 8, 0);
            all.Children.Add(edge);
            all.ToolTip = h.SlotTitle(index) + ": " + HardwareInfo.MemorySize(m.Bytes) + " " + m.Type + ", " + (m.Manufacturer + " " + m.PartNumber).Trim();
            AutomationProperties.SetName(all, (string)all.ToolTip);
            return all;
        }
    }

    // ==================================================================== specification sheet
    /// <summary>Label and value rows in two columns. A click copies the value; "Explain terms" adds a line under each term.</summary>
    static class SpecSheet
    {
        public static FrameworkElement Build(List<HwSection> sections, bool explain, bool showPrivate)
        {
            Grid g = Hw.Columns(Hw.Star, Hw.Px(40), Hw.Star);
            // One Tab stop for the whole sheet; the arrow keys move between its rows.
            KeyboardNavigation.SetTabNavigation(g, KeyboardNavigationMode.Once);
            KeyboardNavigation.SetDirectionalNavigation(g, KeyboardNavigationMode.Contained);
            StackPanel left = new StackPanel(), right = new StackPanel();
            Hw.At(g, left, 0); Hw.At(g, right, 2);
            double total = 0, used = 0;
            foreach (HwSection s in sections) total += Size(s, explain);
            foreach (HwSection s in sections)
            {
                if (s.Fields.Count == 0) continue;
                // Fill the left column to about half, then the right: reading order stays top to bottom.
                bool toLeft = left.Children.Count == 0 || used + Size(s, explain) / 2 <= total / 2;
                StackPanel to = toLeft && right.Children.Count == 0 ? left : right;
                FrameworkElement e = Section(s, explain, showPrivate);
                if (to.Children.Count > 0) e.Margin = new Thickness(0, 24, 0, 0);
                to.Children.Add(e);
                used += Size(s, explain);
            }
            return g;
        }

        static double Size(HwSection s, bool explain)
        {
            double n = 2;
            foreach (HwField f in s.Fields) n += 1 + (explain && f.Help != null ? 1.4 : 0) + (f.Value.Length > 38 ? 0.6 : 0);
            return n;
        }

        public static FrameworkElement Section(HwSection s, bool explain, bool showPrivate)
        {
            StackPanel p = new StackPanel();
            p.Children.Add(Hw.Gap(Hw.Text(s.Title, "H2"), 0, 0, 0, 6));
            foreach (HwField f in s.Fields) p.Children.Add(Row(f, explain, showPrivate));
            return p;
        }

        public static FrameworkElement Row(HwField f, bool explain, bool showPrivate)
        {
            bool hidden = f.Private && !showPrivate;
            Button b = new Button();
            b.Style = (Style)Application.Current.FindResource("SpecRow");
            Grid g = Hw.Columns(new GridLength(0.42, GridUnitType.Star), new GridLength(0.58, GridUnitType.Star));
            TextBlock label = Hw.Text(f.Label, "Dim", 13);
            label.Margin = new Thickness(0, 0, 10, 0);
            Hw.At(g, label, 0);
            TextBlock value = Hw.Text(hidden ? "Hidden" : f.Value, "Body", 13, hidden ? "TextFaint" : "Text");
            Hw.At(g, value, 1);
            StackPanel all = Hw.Stack(g);
            if (explain && f.Help != null) all.Children.Add(Hw.Gap(Hw.Text(f.Help, "Dim", 12), 0, 2, 0, 3));
            b.Content = all;
            b.ToolTip = (!explain && f.Help != null ? f.Help + "\n" : "") + (hidden ? "Click to show it" : "Click to copy");
            AutomationProperties.SetName(b, f.Label + ": " + (hidden ? "hidden" : f.Value));
            b.Click += delegate
            {
                if (hidden)
                {
                    hidden = false;
                    value.Text = f.Value; value.Foreground = Ui.Res("Text");
                    b.ToolTip = "Click to copy";
                    AutomationProperties.SetName(b, f.Label + ": " + f.Value);
                    return;
                }
                if (Clip(f.Value)) Ui.Shell.ShowToast("Copied: " + f.Value);
            };
            return b;
        }

        public static bool Clip(string text)
        {
            // Another program can hold the clipboard for a moment.
            try { Clipboard.SetDataObject(text, true); return true; }
            catch { Ui.Shell.ShowToast("The clipboard is in use by another program. Try again."); return false; }
        }
    }
}
