using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace TuneForge.Core.Hardware
{
    public class SpeedResult
    {
        public DateTime When;
        public string Cpu = "", Memory = "";
        public double Single, Multi;                 // points
        public double MemoryGBs, LatencyNs;
        public int Threads;
        public bool OnBattery;
        public double HeldMhz;                       // average clock of all cores while all were working; 0 = not measured
        public bool TrueClocks;                      // false in results saved before 1.1.1, whose clocks were too high on processors with E-cores
        public double Share;                         // part of the processor time the all-cores test got, 0..1; the rest went to other programs. 0 = not measured
        public double SingleMhz;                     // fastest core during the one-core test; 0 = not measured
        public double Scaling { get { return Single > 0 ? Multi / Single : 0; } }
    }

    /// <summary>
    /// A ten-second test for comparing this PC with itself: before and after an upgrade, plugged in and on
    /// battery. Points are only comparable with other TuneForge results, not with CPU-Z or Cinebench.
    /// </summary>
    public static class SpeedTest
    {
        /// <summary>Rounds per second that count as one point; set so that one performance core of an Intel Core i5-12450H scores about 1,000.</summary>
        public const double RoundsPerPoint = 34.0;
        const int Block = 4096;

        /// <summary>One round of mixed work: integer hashing, floating point, unpredictable branches and table lookups.</summary>
        internal static double Round(uint[] table, ref ulong seed)
        {
            ulong x = seed;
            double a = 1.0, b = 0.5, sum = 0;
            int mask = table.Length - 1;
            for (int i = 0; i < Block; i++)
            {
                x ^= x << 13; x ^= x >> 7; x ^= x << 17;
                uint t = table[(int)(x & (uint)mask)];
                table[(int)((x >> 20) & (uint)mask)] = t * 2654435761u + (uint)i;
                a = a * 1.0000001 + b; b = b * 0.9999999 + 1e-9 * t;
                if ((t & 7) < 3) sum += Math.Sqrt(a + (t & 1023)); else sum -= a * 1e-7;
                if (a > 1e6) a = 1.0;
            }
            seed = x;
            return sum;
        }

        static double _sink;                         // keeps the compiler from dropping the work

        static double RunFor(int milliseconds, int threadSeed, CancellationToken ct, out double share)
        {
            uint[] table = new uint[8192];           // 32 KB: fits the first cache level
            for (int i = 0; i < table.Length; i++) table[i] = (uint)(i * 2654435761u);
            ulong seed = 88172645463325252UL + (ulong)threadSeed * 7919;
            double sink = 0; long rounds = 0;
            for (int i = 0; i < 200; i++) sink += Round(table, ref seed);
            double cpu = ThreadSeconds();
            Stopwatch w = Stopwatch.StartNew();
            while (w.ElapsedMilliseconds < milliseconds)
            {
                for (int i = 0; i < 16; i++) sink += Round(table, ref seed);
                rounds += 16;
                if (ct.IsCancellationRequested) break;
            }
            double seconds = w.Elapsed.TotalSeconds;
            share = Math.Min(1, (ThreadSeconds() - cpu) / seconds);
            Interlocked.Exchange(ref _sink, sink);
            return rounds / seconds;
        }

        /// <summary>The latest earlier test under the same power source; plugged in and on battery are different PCs, in effect.</summary>
        public static SpeedResult Comparable(List<SpeedResult> newestFirst)
        {
            for (int i = 1; i < newestFirst.Count; i++) if (newestFirst[i].OnBattery == newestFirst[0].OnBattery) return newestFirst[i];
            return null;
        }

        internal static string Clock(double mhz) { return HardwareInfo.Ghz(Math.Round(mhz / 100) * 100); }

        /// <summary>What was measured to hold this result back, most important first; null when nothing was. Names a cause only when the test saw it.</summary>
        public static HwAdvice Explain(SpeedResult now, SpeedResult before, CpuInfo cpu)
        {
            HwAdvice a = new HwAdvice();
            a.Level = HealthStatus.Info;
            if (now.OnBattery)
            {
                a.Title = "This test ran on battery";
                a.Text = "Laptops slow down on battery to last longer. Plug in and run it again to see the full speed. Tests on battery are compared only with each other.";
            }
            else if (now.Share > 0 && now.Share < 0.85)
            {
                a.Title = "Other programs were busy during this test";
                a.Text = "They took " + ((1 - now.Share) * 100).ToString("0") + "% of the processor time, so the points are too low. Close what you do not need and run it again.";
            }
            else if (now.HeldMhz > 0 && cpu.BaseMhz > 0 && now.HeldMhz < cpu.BaseMhz * 0.9)
            {
                a.Title = "The processor was held back";
                a.Text = "With all cores busy it ran at " + Clock(now.HeldMhz) + ", below its base clock of " + HardwareInfo.Ghz(cpu.BaseMhz) + ". The usual reasons are heat, a power-saving mode or a weak charger.";
            }
            else if (before != null && before.HeldMhz > 0 && now.HeldMhz > 0 && now.HeldMhz < before.HeldMhz * 0.85)
            {
                a.Title = "The cores ran slower than last time";
                a.Text = "With all cores busy they held " + Clock(now.HeldMhz) + " instead of " + Clock(before.HeldMhz) + ". Heat, the power mode or the charger can do that. Let the PC cool and run it again before blaming a part.";
            }
            else if (now.SingleMhz > 0 && cpu.MaxMhz > 0 && now.SingleMhz < cpu.MaxMhz * 0.75)
            {
                a.Title = "One core did not reach its top speed";
                a.Text = "It got to " + Clock(now.SingleMhz) + " of " + HardwareInfo.Ghz(cpu.MaxMhz) + ". Power saving, by Windows or the PC maker's own software, is the usual reason. A performance mode there may raise the one-core score.";
            }
            else return null;
            return a;
        }

        /// <param name="progress">Called with a step name and how far along the whole test is (0 to 1).</param>
        public static SpeedResult Run(HardwareInfo info, Action<string, double> progress, CancellationToken ct)
        {
            FullSpeed(true);
            try { return Measure(info, progress, ct); }
            finally { FullSpeed(false); GC.Collect(); }                    // give the test blocks (over 500 MB) back at once
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PowerThrottling { public uint Version, ControlMask, StateMask; }
        [DllImport("kernel32.dll")] static extern bool SetProcessInformation(IntPtr process, int kind, ref PowerThrottling info, int size);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll")] static extern bool GetThreadTimes(IntPtr thread, out long created, out long ended, out long kernel, out long user);
        [DllImport("kernel32.dll")] static extern UIntPtr SetThreadAffinityMask(IntPtr thread, UIntPtr mask);

        /// <summary>Processor time this thread has used so far.</summary>
        static double ThreadSeconds()
        {
            long a, b, kernel, user;
            return GetThreadTimes(GetCurrentThread(), out a, out b, out kernel, out user) ? (kernel + user) / 1e7 : 0;
        }

        /// <summary>Windows may slow a program whose window is covered or minimised; the test asks it not to while it runs. Older Windows ignores this.</summary>
        internal static void FullSpeed(bool on)
        {
            try
            {
                PowerThrottling p = new PowerThrottling();
                p.Version = 1; p.ControlMask = on ? 1u : 0u;         // 1 = execution speed; state 0 = never slowed; mask 0 = Windows decides again
                SetProcessInformation(GetCurrentProcess(), 4, ref p, Marshal.SizeOf(typeof(PowerThrottling)));
            }
            catch (EntryPointNotFoundException) { }
        }

        /// <summary>The threads of the fastest kind of core as a mask; 0 when all cores are alike or there are more than 64 threads.</summary>
        public static ulong FastCores(CpuTopology t)
        {
            if (t == null || t.EfficiencyCores == 0 || t.ThreadCount > 64) return 0;
            ulong mask = 0;
            foreach (CpuCore c in t.Cores) if (c.Performance) foreach (int n in c.Threads) { if (n > 63) return 0; mask |= 1UL << n; }
            return mask;
        }

        static SpeedResult Measure(HardwareInfo info, Action<string, double> progress, CancellationToken ct)
        {
            SpeedResult r = new SpeedResult();
            r.When = DateTime.Now; r.TrueClocks = true; r.Threads = Environment.ProcessorCount; r.OnBattery = PowerMode.OnBattery;
            if (info != null) { r.Cpu = info.Cpu.Name; r.Memory = info.MemoryTitle; }

            Say(progress, "One core", 0.02);
            double best = 0;
            ulong fast = info == null ? 0 : FastCores(info.Cpu.Topology);
            HardwareSensors clock = new HardwareSensors(null, true);
            for (int i = 0; i < 3 && !ct.IsCancellationRequested; i++)
            {
                double got = 0, unused;
                Thread t = new Thread(delegate() 
                {
                    Thread.BeginThreadAffinity();
                    if (fast != 0) SetThreadAffinityMask(GetCurrentThread(), new UIntPtr(fast));      // the thread ends here, so nothing to undo
                    try { got = RunFor(900, i, ct, out unused); } finally { Thread.EndThreadAffinity(); }
                });
                t.Priority = ThreadPriority.AboveNormal; t.IsBackground = true;
                t.Start(); t.Join();
                best = Math.Max(best, got);
                Say(progress, "One core", 0.02 + 0.28 * (i + 1) / 3);
            }
            double fastest = clock.Read(false).CpuMhz;
            clock.Dispose();
            if (fastest > 0) r.SingleMhz = Math.Round(fastest);
            r.Single = best / RoundsPerPoint;

            Say(progress, "All cores", 0.32);
            double[] each = new double[r.Threads], shares = new double[r.Threads];
            Thread[] all = new Thread[r.Threads];
            for (int i = 0; i < all.Length; i++)
            {
                int n = i;
                all[i] = new Thread(delegate() { each[n] = RunFor(3000, n, ct, out shares[n]); });
                all[i].IsBackground = true;
            }
            using (HardwareSensors s = new HardwareSensors(null, true))
            {
                Stopwatch w = Stopwatch.StartNew();
                foreach (Thread t in all) t.Start();
                Thread.Sleep(400);
                s.Read(false);                                       // the counters report the time between two readings
                Thread.Sleep((int)Math.Max(300, 2100 - w.ElapsedMilliseconds));       // a busy PC answers late; stay inside the 3 seconds of work
                double sum = 0; int n = 0;
                SensorSample held = s.Read(false);
                foreach (double mhz in held.ThreadMhz.Values) { sum += mhz; n++; }
                if (n > 0 && w.ElapsedMilliseconds < 3000) r.HeldMhz = Math.Round(sum / n);
            }
            foreach (Thread t in all) t.Join();
            foreach (double v in each) r.Multi += v / RoundsPerPoint;
            foreach (double v in shares) r.Share += v / shares.Length;
            if (ct.IsCancellationRequested) return null;

            Say(progress, "Memory speed", 0.65);
            r.MemoryGBs = CopySpeed(1200, ct);
            Say(progress, "Memory response time", 0.82);
            r.LatencyNs = Latency(1200, ct);
            if (ct.IsCancellationRequested) return null;
            r.OnBattery = r.OnBattery || PowerMode.OnBattery;        // unplugged halfway counts as on battery
            Say(progress, "Done", 1);
            return r;
        }

        /// <summary>Gigabytes per second read plus written while copying blocks far larger than the caches, on up to four threads.</summary>
        static double CopySpeed(int milliseconds, CancellationToken ct)
        {
            int n = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2));
            const int size = 48 * 1024 * 1024;
            double[] speed = new double[n];
            Thread[] all = new Thread[n];
            using (Barrier start = new Barrier(n))
            {
                for (int i = 0; i < n; i++)
                {
                    int k = i;
                    all[i] = new Thread(delegate()
                    {
                        byte[] a = new byte[size], b = new byte[size];
                        for (int p = 0; p < size; p += 4096) { a[p] = 1; b[p] = 1; }
                        start.SignalAndWait();
                        long bytes = 0;
                        Stopwatch w = Stopwatch.StartNew();
                        while (w.ElapsedMilliseconds < milliseconds && !ct.IsCancellationRequested) { Buffer.BlockCopy(a, 0, b, 0, size); bytes += 2L * size; }
                        speed[k] = bytes / w.Elapsed.TotalSeconds / 1e9;
                    });
                    all[i].IsBackground = true;
                    all[i].Start();
                }
                foreach (Thread t in all) t.Join();
            }
            double sum = 0;
            foreach (double v in speed) sum += v;
            return sum;
        }

        /// <summary>Nanoseconds for one jump to an unpredictable place in 128 MB: what a program waits for when the caches miss.</summary>
        static double Latency(int milliseconds, CancellationToken ct)
        {
            const int step = 16;                                     // one jump per 64-byte cache line
            int slots = 128 * 1024 * 1024 / 64;
            int[] next = new int[slots * step];
            int[] order = new int[slots];
            for (int i = 0; i < slots; i++) order[i] = i;
            Random rnd = new Random(12345);
            for (int i = slots - 1; i > 0; i--) { int j = rnd.Next(i); int t = order[i]; order[i] = order[j]; order[j] = t; }   // Sattolo: a single cycle
            for (int i = 0; i < slots; i++) next[order[i] * step] = order[(i + 1) % slots] * step;
            order = null;
            int at = 0; long jumps = 0;
            Stopwatch w = Stopwatch.StartNew();
            while (w.ElapsedMilliseconds < milliseconds && !ct.IsCancellationRequested)
            {
                for (int i = 0; i < 100000; i++) at = next[at];
                jumps += 100000;
            }
            double ns = w.Elapsed.TotalMilliseconds * 1e6 / jumps;
            Interlocked.Exchange(ref _sink, at);
            return ns;
        }

        static void Say(Action<string, double> p, string text, double done)
        {
            if (p == null) return;
            try { p(text, done); } catch { }
        }
    }
}
