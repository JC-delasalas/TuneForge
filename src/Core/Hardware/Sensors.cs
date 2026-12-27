using System;
using System.Collections.Generic;

namespace TuneForge.Core.Hardware
{
    /// <summary>One reading of the live values. NaN = this PC does not report it without a kernel driver.</summary>
    public class SensorSample
    {
        public Dictionary<int, double> ThreadLoad = new Dictionary<int, double>();      // thread -> 0..100
        public Dictionary<int, double> ThreadMhz = new Dictionary<int, double>();
        public double CpuLoad = double.NaN, CpuMhz = double.NaN, CpuWatts = double.NaN, BoardTemperature = double.NaN;
        public List<GpuSample> Gpus = new List<GpuSample>();
        public long MemoryTotal, MemoryAvailable;

        public double CoreLoad(CpuCore c) { return Average(c, ThreadLoad); }
        public double CoreMhz(CpuCore c) { double best = double.NaN; foreach (int t in c.Threads) { double v; if (ThreadMhz.TryGetValue(t, out v) && !(v <= best)) best = v; } return best; }

        static double Average(CpuCore c, Dictionary<int, double> from)
        {
            double sum = 0; int n = 0;
            foreach (int t in c.Threads) { double v; if (from.TryGetValue(t, out v)) { sum += v; n++; } }
            return n == 0 ? double.NaN : sum / n;
        }
    }

    /// <summary>
    /// Live clocks, load, power and temperature from Windows' performance counters and the graphics driver.
    /// Create one while a live view is open and dispose it afterwards: asking a laptop's graphics card for
    /// its values keeps the card awake, so nothing is read in the background.
    /// </summary>
    public sealed class HardwareSensors : IDisposable
    {
        readonly Pdh _pdh = new Pdh();
        readonly List<GpuInfo> _gpus;
        readonly bool _actual;

        /// <param name="processorOnly">Leaves the graphics counters out: quick to read even while every core is busy.</param>
        public HardwareSensors(HardwareInfo info, bool processorOnly = false)
        {
            _gpus = info != null ? info.Gpus : new List<GpuInfo>();
            _pdh.Add("load", @"\Processor Information(*)\% Processor Time");
            _actual = _pdh.Add("mhz", @"\Processor Information(*)\Actual Frequency");
            if (!_actual)
            {
                _pdh.Add("base", @"\Processor Information(*)\Processor Frequency");
                _pdh.Add("perf", @"\Processor Information(*)\% Processor Performance");
            }
            _pdh.Add("power", @"\Energy Meter(*)\Power");
            _pdh.Add("zone", @"\Thermal Zone Information(*)\Temperature");
            if (processorOnly) { _pdh.Collect(); return; }           // the graphics counters are the slow ones
            _pdh.Add("engine", @"\GPU Engine(*)\Utilization Percentage");
            _pdh.Add("vram", @"\GPU Adapter Memory(*)\Dedicated Usage");
            _pdh.Add("shared", @"\GPU Adapter Memory(*)\Shared Usage");
            _pdh.Collect();
        }

        /// <param name="gpus">False leaves the graphics cards alone, so an idle one can stay asleep.</param>
        public SensorSample Read(bool gpus)
        {
            SensorSample s = new SensorSample();
            _pdh.Collect();
            foreach (KeyValuePair<string, double> v in _pdh.Read("load", true))
            {
                int t = Thread(v.Key);
                if (t >= 0) s.ThreadLoad[t] = Math.Max(0, Math.Min(100, v.Value));
            }
            // Windows' own total goes wrong whenever one thread comes out below zero, so it is averaged here.
            double load = 0;
            foreach (double v in s.ThreadLoad.Values) load += v;
            if (s.ThreadLoad.Count > 0) s.CpuLoad = load / s.ThreadLoad.Count;
            if (_actual) foreach (KeyValuePair<string, double> v in _pdh.Read("mhz")) { int t = Thread(v.Key); if (t >= 0 && v.Value > 0) s.ThreadMhz[t] = v.Value * CoreClock.Scale(t); }
            else
            {
                Dictionary<string, double> perf = _pdh.Read("perf");
                foreach (KeyValuePair<string, double> v in _pdh.Read("base"))
                {
                    double p; int t = Thread(v.Key);
                    if (t >= 0 && perf.TryGetValue(v.Key, out p) && p > 0) s.ThreadMhz[t] = v.Value * p / 100 * CoreClock.Scale(t);
                }
            }
            foreach (int t in new List<int>(s.ThreadMhz.Keys)) if (!(s.ThreadMhz[t] > 0)) s.ThreadMhz.Remove(t);      // rather no clock than a wrong one
            foreach (double v in s.ThreadMhz.Values) if (!(v <= s.CpuMhz)) s.CpuMhz = v;       // the fastest core right now
            double watts = 0;
            foreach (KeyValuePair<string, double> v in _pdh.Read("power")) if (v.Key.EndsWith("_PKG", StringComparison.OrdinalIgnoreCase)) watts += v.Value / 1000;
            if (watts > 0.1 && watts < 1000) s.CpuWatts = watts;
            foreach (double kelvin in _pdh.Read("zone").Values)
            {
                double c = kelvin - 273.15;
                // Boards without a real sensor report a fixed value near 27.8 °C (3010 tenths of a kelvin).
                if (c > 10 && c < 125 && Math.Abs(kelvin - 301) > 0.01 && !(c <= s.BoardTemperature)) s.BoardTemperature = c;
            }
            Native.GetMemory(out s.MemoryTotal, out s.MemoryAvailable);
            if (gpus)
            {
                Dictionary<string, double> engine = _pdh.Read("engine"), vram = _pdh.Read("vram"), shared = _pdh.Read("shared");
                foreach (GpuInfo g in _gpus)
                {
                    GpuSample x = GpuReader.Sample(g);
                    if (double.IsNaN(x.Load)) x.Load = BusiestEngine(engine, g.CounterTag);
                    if (x.UsedBytes < 0) x.UsedBytes = Sum(g.Integrated ? shared : vram, g.CounterTag);
                    s.Gpus.Add(x);
                }
            }
            return s;
        }

        /// <summary>"0,5" (group, number) as one index; -1 for totals.</summary>
        static int Thread(string instance)
        {
            int comma = instance.IndexOf(','), g, n;
            if (comma < 0 || !int.TryParse(instance.Substring(0, comma), out g) || !int.TryParse(instance.Substring(comma + 1), out n)) return -1;
            return g * 64 + n;
        }

        static long Sum(Dictionary<string, double> d, string tag)
        {
            double n = -1;
            foreach (KeyValuePair<string, double> v in d) if (v.Key.StartsWith(tag, StringComparison.OrdinalIgnoreCase)) n = Math.Max(0, n) + v.Value;
            return (long)n;
        }

        /// <summary>
        /// Task Manager's figure: add up every program's share of each engine, then take the busiest engine.
        /// Instances look like "pid_1234_luid_0x…_0x…_phys_0_eng_0_engtype_3D".
        /// </summary>
        public static double BusiestEngine(Dictionary<string, double> engines, string tag)
        {
            Dictionary<string, double> sum = new Dictionary<string, double>();
            foreach (KeyValuePair<string, double> v in engines)
            {
                int at = v.Key.IndexOf(tag, StringComparison.OrdinalIgnoreCase);
                if (at < 0) continue;
                string engine = v.Key.Substring(at);
                double old;
                sum[engine] = (sum.TryGetValue(engine, out old) ? old : 0) + v.Value;
            }
            if (sum.Count == 0) return double.NaN;
            double best = 0;
            foreach (double v in sum.Values) best = Math.Max(best, v);
            return Math.Min(100, best);
        }

        public void Dispose() { _pdh.Dispose(); }
    }
}
