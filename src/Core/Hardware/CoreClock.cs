using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace TuneForge.Core.Hardware
{
    /// <summary>
    /// Corrects the clock Windows reports for efficiency cores. Windows works a core's clock out from the base
    /// clock of the fast cores, so on a processor whose efficiency cores have a lower base (1.5 against 2.0 GHz,
    /// say) it shows them a third too fast. The true clock is measured once by timing a chain of additions that
    /// each need the one before: a core does exactly one per clock. No driver and no administrator rights.
    /// </summary>
    public static class CoreClock
    {
        const int Chain = 200, Loops = 5000;         // a million clocks, about a third of a millisecond

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int ChainFn(int loops, int add);

        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll")] static extern UIntPtr SetThreadAffinityMask(IntPtr thread, UIntPtr mask);

        static readonly ChainFn Fn = Create();
        static readonly object Gate = new object();
        static bool _done;
        static HashSet<int> _slow = new HashSet<int>();
        static double _scale = 1;                    // true clock / clock Windows reports, for the efficiency cores; 0 = unknown
        static int _base, _max;

        static ChainFn Create()
        {
            List<byte> c = new List<byte>(new byte[] { 0x31, 0xC0 });                                // xor eax, eax
            for (int i = 0; i < Chain; i++) { c.Add(0x01); c.Add(0xD0); }                            // add eax, edx
            c.AddRange(new byte[] { 0xFF, 0xC9, 0x0F, 0x85 });                                       // dec ecx, jnz back to the first add
            c.AddRange(BitConverter.GetBytes(-(Chain * 2 + 8)));
            c.Add(0xC3);                                                                             // ret
            IntPtr p = CpuId.LoadCode(c.ToArray());
            return p == IntPtr.Zero ? null : (ChainFn)Marshal.GetDelegateForFunctionPointer(p, typeof(ChainFn));
        }

        /// <summary>What to multiply Windows' clock for this thread by; 0 when it is known to be unreliable and could not be measured.</summary>
        public static double Scale(int thread) { lock (Gate) return _slow.Contains(thread) ? _scale : 1; }

        /// <summary>Measures the efficiency cores, once per run of the program. Does nothing on a processor whose cores are all alike.</summary>
        public static void Calibrate(CpuInfo cpu)
        {
            lock (Gate)
            {
                if (!_done)
                {
                    _done = true;
                    CpuCore core = Fn == null || !cpu.Topology.Hybrid ? null : cpu.Topology.Cores.Find(delegate(CpuCore c) { return !c.Performance && c.Threads.Count > 0 && c.Threads[0] < 64; });
                    if (core != null)
                    {
                        foreach (CpuCore c in cpu.Topology.Cores) if (!c.Performance) foreach (int t in c.Threads) _slow.Add(t);
                        int nominal, percent;
                        ReadLimits(core.Threads[0], out nominal, out percent);
                        _scale = 0;
                        List<double> answers = new List<double>();
                        for (int i = 0; i < 8 && _scale == 0; i++)
                        {
                            double windows, scale, real = Measure(core.Threads[0], out windows);
                            int b, m;
                            Work(real, windows, nominal, percent, out scale, out b, out m);
                            if (scale <= 0) continue;
                            answers.Add(scale);
                            if (Agreed(answers)) { _scale = scale; _base = b; _max = m; }
                        }
                        _done = _scale > 0;          // too busy a moment: try again at the next reading
                    }
                }
                cpu.EfficiencyBaseMhz = _base;
                cpu.EfficiencyMaxMhz = cpu.MaxMhz > 0 && _max > cpu.MaxMhz ? 0 : _max;               // slow cores never outrun the fast ones
            }
        }

        /// <summary>One measurement can be off on a busy PC, so the newest answer counts once it leads all different ones by two.</summary>
        public static bool Agreed(List<double> answers)
        {
            int lead = 0;
            foreach (double a in answers) lead += Math.Abs(a - answers[answers.Count - 1]) < 0.02 ? 1 : -1;
            return lead >= 2;
        }

        /// <summary>
        /// Base clocks are whole hundreds of MHz, so a sound measurement lands close to one; anything else is
        /// refused and measured again. Without Windows' start-up record only the correction is known.
        /// </summary>
        public static void Work(double real, double windows, int nominal, int percent, out double scale, out int baseMhz, out int maxMhz)
        {
            scale = 0; baseMhz = 0; maxMhz = 0;
            if (!(real > 200) || !(windows > 200)) return;
            double ratio = real / windows;
            if (ratio < 0.4 || ratio > 1.1) return;
            if (nominal <= 0) { scale = Math.Abs(ratio - 1) < 0.02 ? 1 : ratio; return; }
            int near = (int)Math.Round(ratio * nominal / 100) * 100;
            if (near <= 0 || Math.Abs(ratio * nominal - near) > 35) return;
            scale = near / (double)nominal; baseMhz = near;
            if (percent >= 100 && percent <= 600) maxMhz = (int)Math.Round(near * percent / 10000.0) * 100;
        }

        /// <summary>The true clock of one thread's core in MHz while it is kept busy for a third of a second, and what Windows says it was.</summary>
        public static double Measure(int thread, out double windows)
        {
            windows = 0;
            if (Fn == null || thread < 0 || thread > 63) return 0;
            List<double> seen = new List<double>();
            bool run = true, count = false;
            Thread t = new Thread(delegate()
            {
                Thread.BeginThreadAffinity();
                try
                {
                    if (SetThreadAffinityMask(GetCurrentThread(), new UIntPtr(1UL << thread)) == UIntPtr.Zero) return;      // the thread ends here, so nothing to undo
                    Fn(Loops, 3);
                    while (Volatile.Read(ref run))
                    {
                        long a = Stopwatch.GetTimestamp();
                        Fn(Loops, 3);
                        double mhz = (double)Chain * Loops * Stopwatch.Frequency / (Stopwatch.GetTimestamp() - a) / 1e6;
                        if (Volatile.Read(ref count)) seen.Add(mhz);
                    }
                }
                finally { Thread.EndThreadAffinity(); }
            });
            t.IsBackground = true; t.Priority = ThreadPriority.Highest;
            using (Pdh pdh = new Pdh())
            {
                string name = "0," + thread.ToString(CultureInfo.InvariantCulture);
                bool actual = pdh.Add("mhz", @"\Processor Information(*)\Actual Frequency");
                if (!actual) { pdh.Add("base", @"\Processor Information(*)\Processor Frequency"); pdh.Add("perf", @"\Processor Information(*)\% Processor Performance"); }
                t.Start();
                Thread.Sleep(80);                    // time to speed up
                pdh.Collect();
                Volatile.Write(ref count, true);     // the same stretch of time Windows averages over
                Thread.Sleep(250);
                Volatile.Write(ref count, false);
                pdh.Collect();
                Volatile.Write(ref run, false);
                t.Join();
                double v, p;
                if (actual) { if (pdh.Read("mhz").TryGetValue(name, out v)) windows = v; }
                else if (pdh.Read("base").TryGetValue(name, out v) && pdh.Read("perf").TryGetValue(name, out p)) windows = v * p / 100;
            }
            if (seen.Count < 20) return 0;
            seen.Sort();
            double floor = seen[seen.Count * 3 / 4] * 0.9, sum = 0;
            int n = 0;
            foreach (double v in seen) if (v >= floor) { sum += v; n++; }        // an interrupted run looks slower than the core was
            if (n * (double)Chain * Loops / (sum / n * 1e6) < 0.15) return 0;    // other programs had the core for much of the quarter second
            return sum / n;
        }

        static int Field(string xml, string name)
        {
            Match m = Regex.Match(xml, "Name=['\"]" + name + "['\"]>(\\d{1,6})<");
            return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        }

        /// <summary>The limits Windows wrote down for this thread when it started: the base clock it assumes and the top speed as a percentage of the core's own base.</summary>
        static void ReadLimits(int thread, out int nominal, out int percent)
        {
            nominal = 0; percent = 0;
            try
            {
                string find = "*[System[Provider[@Name='Microsoft-Windows-Kernel-Processor-Power'] and EventID=55] and EventData[Data[@Name='Group']='0'] and EventData[Data[@Name='Number']='" + thread.ToString(CultureInfo.InvariantCulture) + "']]";
                EventLogQuery q = new EventLogQuery("System", PathType.LogName, find);
                q.ReverseDirection = true;
                using (EventLogReader r = new EventLogReader(q))
                using (EventRecord e = r.ReadEvent())
                {
                    if (e == null) return;
                    string xml = e.ToXml();
                    nominal = Field(xml, "NominalFrequency"); percent = Field(xml, "MaximumPerformancePercent");
                }
            }
            catch (Exception) { nominal = 0; percent = 0; }      // cleared or closed log: the correction still works, only the two facts are missing
        }
    }
}
