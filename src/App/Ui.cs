using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using TuneForge.Core;

namespace TuneForge.App
{
    public class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void Raise([CallerMemberName] string name = null)
        {
            PropertyChangedEventHandler h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(name));
        }

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }
    }

    /// <summary>Implemented by pages so they can load lazily the first time they are shown.</summary>
    public interface IPage
    {
        void OnShown();
    }

    public static class Ui
    {
        public static Brush Res(string key)
        {
            return (Brush)Application.Current.FindResource(key);
        }

        public static Brush StatusBrush(HealthStatus s)
        {
            switch (s)
            {
                case HealthStatus.Ok: return Res("Ok");
                case HealthStatus.Warning: return Res("Warn");
                case HealthStatus.Critical: return Res("Crit");
                case HealthStatus.Info: return Res("Info");
            }
            return Res("TextFaint");
        }

        public static string StatusGlyph(HealthStatus s)
        {
            switch (s)
            {
                case HealthStatus.Ok: return "";
                case HealthStatus.Warning: return "";
                case HealthStatus.Critical: return "";
                case HealthStatus.Info: return "";
            }
            return "";
        }

        public static ShellWindow Shell
        {
            get { return (ShellWindow)Application.Current.MainWindow; }
        }

        /// <summary>Runs blocking engine work off the UI thread.</summary>
        public static Task<T> Bg<T>(Func<T> work)
        {
            return Task.Run(work);
        }

        public static Task Bg(Action work)
        {
            return Task.Run(work);
        }

        /// <summary>Opens a "target|args" fix link produced by the health checks.</summary>
        public static void OpenTarget(string target)
        {
            if (string.IsNullOrEmpty(target)) return;
            string[] p = target.Split('|');
            bool ok;
            if (Elevation.IsElevated && p[0].StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                // Hand web links to Explorer so the browser opens as the normal user, never elevated.
                ok = ProcessRunner.ShellOpen(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + p[0] + "\"");
            }
            else ok = ProcessRunner.ShellOpen(p[0], p.Length > 1 ? p[1] : "");
            if (!ok) Shell.ShowToast("Could not open " + p[0]);
        }
    }

    /// <summary>A circular progress ring drawn directly, used for the health score and gauges.</summary>
    public class RingProgress : FrameworkElement
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register("Value", typeof(double), typeof(RingProgress),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register("Stroke", typeof(Brush), typeof(RingProgress),
            new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty TrackProperty = DependencyProperty.Register("Track", typeof(Brush), typeof(RingProgress),
            new FrameworkPropertyMetadata(Brushes.DimGray, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register("Thickness", typeof(double), typeof(RingProgress),
            new FrameworkPropertyMetadata(8.0, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>0 to 100.</summary>
        public double Value { get { return (double)GetValue(ValueProperty); } set { SetValue(ValueProperty, value); } }
        public Brush Stroke { get { return (Brush)GetValue(StrokeProperty); } set { SetValue(StrokeProperty, value); } }
        public Brush Track { get { return (Brush)GetValue(TrackProperty); } set { SetValue(TrackProperty, value); } }
        public double Thickness { get { return (double)GetValue(ThicknessProperty); } set { SetValue(ThicknessProperty, value); } }

        protected override void OnRender(DrawingContext dc)
        {
            double size = Math.Min(ActualWidth, ActualHeight);
            if (size <= 0) return;
            double r = (size - Thickness) / 2;
            Point c = new Point(ActualWidth / 2, ActualHeight / 2);
            dc.DrawEllipse(null, new Pen(Track, Thickness), c, r, r);

            double v = Math.Max(0, Math.Min(100, Value));
            if (v <= 0) return;
            Pen pen = new Pen(Stroke, Thickness);
            pen.StartLineCap = PenLineCap.Round; pen.EndLineCap = PenLineCap.Round;
            if (v >= 99.999) { dc.DrawEllipse(null, pen, c, r, r); return; }

            double angle = v / 100 * 2 * Math.PI;
            Point start = new Point(c.X, c.Y - r);
            Point end = new Point(c.X + r * Math.Sin(angle), c.Y - r * Math.Cos(angle));
            StreamGeometry g = new StreamGeometry();
            using (StreamGeometryContext ctx = g.Open())
            {
                ctx.BeginFigure(start, false, false);
                ctx.ArcTo(end, new Size(r, r), 0, angle > Math.PI, SweepDirection.Clockwise, true, false);
            }
            g.Freeze();
            dc.DrawGeometry(null, pen, g);
        }
    }
}
