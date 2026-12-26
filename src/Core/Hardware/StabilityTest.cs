using System;
using System.Diagnostics;
using System.Threading;

namespace TuneForge.Core.Hardware
{
    public class StabilityStatus
    {
        public double Seconds, Mhz = double.NaN, Watts = double.NaN, Temperature = double.NaN;
        public long Checks, Errors;
    }

    public class StabilityResult
    {
        public double Seconds;
        public long Checks, Errors;
        public double EarlyMhz, LateMhz;             // average of all cores near the start and near the end; 0 = not measured
        public double TopTemperature = double.NaN;   // the board's sensor
        public bool Stopped;                         // ended by the user before the time was up
    }

    /// <summary>
    /// Keeps every core busy with calculations whose answer is known. A healthy processor never gives a wrong
    /// one, so a single difference means an unstable overclock or undervolt, overheating or a faulty part.
    /// Useful after fitting a processor, cooler or memory. The work runs below normal priority, so the PC stays usable.
    /// </summary>
    public static class StabilityTest
    {
        const int Rounds = 400;

        /// <summary>One piece of work from a fixed start; the same number comes out every time on a healthy core.</summary>
        static ulong Work(uint[] table)
        {
            for (int i = 0; i < table.Length; i++) table[i] = (uint)(i * 2654435761u);
            ulong seed = 88172645463325252UL;
            double sum = 0;
            for (int i = 0; i < Rounds; i++) sum += SpeedTest.Round(table, ref seed);
            ulong hash = seed ^ (ulong)BitConverter.DoubleToInt64Bits(sum);
            for (int i = 0; i < table.Length; i++) hash = hash * 1099511628211UL ^ table[i];
            return hash;
        }

        /// <param name="spoil">For the self-tests: breaks the known answer, so that every check must be noticed as wrong.</param>
        public static StabilityResult Run(int seconds, Action<StabilityStatus> progress, CancellationToken ct, bool spoil = false)
        {
            StabilityResult r = new StabilityResult();
            ulong right = Work(new uint[8192]);
            if (Work(new uint[8192]) != right) r.Errors++;
            if (spoil) right ^= 1;
            long checks = 0, errors = 0;
            bool stop = false;
            Thread[] all = new Thread[Environment.ProcessorCount];
            for (int i = 0; i < all.Length; i++)
            {
                all[i] = new Thread(delegate()
                {
                    uint[] table = new uint[8192];
                    while (!Volatile.Read(ref stop))
                    {
                        if (Work(table) != right) Interlocked.Increment(ref errors);
                        Interlocked.Increment(ref checks);
                    }
                });
                all[i].IsBackground = true; all[i].Priority = ThreadPriority.BelowNormal;
            }
            SpeedTest.FullSpeed(true);
            try
            {
                using (HardwareSensors s = new HardwareSensors(null, true))
                {
                    Stopwatch w = Stopwatch.StartNew();
                    foreach (Thread t in all) t.Start();
                    double early = 0, late = 0; int nEarly = 0, nLate = 0;
                    while (w.Elapsed.TotalSeconds < seconds && !ct.WaitHandle.WaitOne(1000))
                    {
                        SensorSample x = s.Read(false);
                        StabilityStatus now = new StabilityStatus();
                        double sum = 0;
                        foreach (double mhz in x.ThreadMhz.Values) sum += mhz;
                        if (x.ThreadMhz.Count > 0) now.Mhz = sum / x.ThreadMhz.Count;
                        now.Seconds = w.Elapsed.TotalSeconds; now.Watts = x.CpuWatts; now.Temperature = x.BoardTemperature;
                        now.Checks = Interlocked.Read(ref checks); now.Errors = Interlocked.Read(ref errors);
                        if (now.Mhz > 0)
                        {
                            // Early: from the 3rd second, for a quarter of the time (10 s at most). Late: the last quarter, likewise.
                            double part = Math.Min(10, seconds / 4.0);
                            if (now.Seconds >= 2 && now.Seconds < 2 + part) { early += now.Mhz; nEarly++; }
                            if (now.Seconds > seconds - part) { late += now.Mhz; nLate++; }
                        }
                        if (!(now.Temperature <= r.TopTemperature) && !double.IsNaN(now.Temperature)) r.TopTemperature = now.Temperature;
                        if (progress != null) try { progress(now); } catch { }
                    }
                    r.Seconds = Math.Min(seconds, w.Elapsed.TotalSeconds);
                    r.Stopped = w.Elapsed.TotalSeconds < seconds;
                    if (nEarly > 0) r.EarlyMhz = early / nEarly;
                    if (nLate > 0) r.LateMhz = late / nLate;
                }
            }
            finally
            {
                Volatile.Write(ref stop, true);
                foreach (Thread t in all) if (t.ThreadState != System.Threading.ThreadState.Unstarted && (t.ThreadState & System.Threading.ThreadState.Unstarted) == 0) t.Join();
                SpeedTest.FullSpeed(false);
            }
            r.Checks = checks; r.Errors += errors;
            return r;
        }

        static string Time(double seconds) { return seconds < 90 ? seconds.ToString("0") + " seconds" : Math.Round(seconds / 60).ToString("0") + " minutes"; }

        /// <summary>What the result means, in words.</summary>
        public static HwAdvice Explain(StabilityResult r, CpuInfo cpu)
        {
            HwAdvice a = new HwAdvice();
            string hot = double.IsNaN(r.TopTemperature) ? "" : " The board's sensor peaked at " + r.TopTemperature.ToString("0") + " °C.";
            if (r.Errors > 0)
            {
                a.Level = HealthStatus.Critical;
                a.Title = "The processor gave wrong results";
                a.Text = r.Errors.ToString("#,0") + " of " + r.Checks.ToString("#,0") + " calculations were wrong. A healthy processor makes none. Undo any overclock or undervolt, check the cooler, and test again." + hot;
            }
            else if (r.Stopped)
            {
                a.Level = HealthStatus.Info;
                a.Title = "Stopped after " + Time(r.Seconds);
                a.Text = "No wrong results up to then. Run the full time to judge cooling as well." + hot;
            }
            else if (r.LateMhz > 0 && cpu.BaseMhz > 0 && r.LateMhz < cpu.BaseMhz * 0.9)
            {
                a.Level = HealthStatus.Warning;
                a.Title = "No wrong results, but the cores fell below their base clock";
                a.Text = "They ended at " + SpeedTest.Clock(r.LateMhz) + ", and " + HardwareInfo.Ghz(cpu.BaseMhz) + " is what the maker promises. Check for dust, a loose cooler, a power-saving mode or a weak charger." + hot;
            }
            else if (r.EarlyMhz > 0 && r.LateMhz > 0 && r.LateMhz < r.EarlyMhz * 0.85)
            {
                a.Level = HealthStatus.Info;
                a.Title = "No wrong results. The cores slowed down as they warmed up";
                a.Text = "From " + SpeedTest.Clock(r.EarlyMhz) + " to " + SpeedTest.Clock(r.LateMhz) + ". That is normal in thin laptops. In a desktop, look at the cooler." + hot;
            }
            else
            {
                a.Level = HealthStatus.Ok;
                a.Title = "Stable for " + Time(r.Seconds);
                a.Text = r.Checks.ToString("#,0") + " calculations, none wrong." + (r.LateMhz > 0 ? " The cores held " + SpeedTest.Clock(r.LateMhz) + " to the end." : "") + hot;
            }
            return a;
        }
    }
}
