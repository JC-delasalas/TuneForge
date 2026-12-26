using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace TuneForge.Core.Hardware
{
    /// <summary>One physical core and the logical processors (threads) that run on it.</summary>
    public class CpuCore
    {
        public int Index;
        public int Package;
        public int Efficiency;                          // higher = faster kind of core
        public bool Performance;                        // the fastest kind on this processor
        public List<int> Threads = new List<int>();     // group * 64 + number
    }

    /// <summary>One cache and the threads that share it.</summary>
    public class CpuCache
    {
        public int Level;
        public string Kind;                             // "data", "instruction", "unified"
        public long Bytes;
        public int Ways, LineSize;
        public List<int> Threads = new List<int>();
    }

    /// <summary>How the processor is laid out: cores by kind, and which cores share which cache. From Windows itself.</summary>
    public class CpuTopology
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetLogicalProcessorInformationEx(int relation, byte[] buffer, ref uint length);

        public List<CpuCore> Cores = new List<CpuCore>();
        public List<CpuCache> Caches = new List<CpuCache>();
        public int Packages;

        public int ThreadCount { get { int n = 0; foreach (CpuCore c in Cores) n += c.Threads.Count; return n; } }
        public int PerformanceCores { get { return Cores.FindAll(delegate(CpuCore c) { return c.Performance; }).Count; } }
        public int EfficiencyCores { get { return Cores.Count - PerformanceCores; } }
        public bool Hybrid { get { return EfficiencyCores > 0; } }

        public static CpuTopology Read()
        {
            const int All = 0xFFFF;
            uint len = 0;
            GetLogicalProcessorInformationEx(All, null, ref len);
            if (len == 0 || len > 16 * 1024 * 1024) return new CpuTopology();
            byte[] b = new byte[len];
            if (!GetLogicalProcessorInformationEx(All, b, ref len)) return new CpuTopology();
            return Parse(b, (int)len);
        }

        public static CpuTopology Parse(byte[] b, int len)
        {
            CpuTopology t = new CpuTopology();
            List<List<int>> packages = new List<List<int>>();
            int p = 0;
            while (p + 8 <= len)
            {
                int relation = BitConverter.ToInt32(b, p), size = BitConverter.ToInt32(b, p + 4);
                if (size < 8 || p + size > len) break;
                int d = p + 8;
                if (relation == 0 || relation == 3)                                // core or package
                {
                    int groups = BitConverter.ToUInt16(b, d + 22);
                    List<int> threads = new List<int>();
                    for (int g = 0; g < groups && d + 24 + g * 16 + 16 <= p + size; g++) AddMask(threads, b, d + 24 + g * 16);
                    if (relation == 3) packages.Add(threads);
                    else
                    {
                        CpuCore c = new CpuCore();
                        c.Efficiency = b[d + 1];
                        c.Threads = threads;
                        t.Cores.Add(c);
                    }
                }
                else if (relation == 2)                                            // cache
                {
                    CpuCache c = new CpuCache();
                    c.Level = b[d]; c.Ways = b[d + 1] == 0xFF ? 0 : b[d + 1];
                    c.LineSize = BitConverter.ToUInt16(b, d + 2);
                    c.Bytes = BitConverter.ToUInt32(b, d + 4);
                    int kind = BitConverter.ToInt32(b, d + 8);
                    c.Kind = kind == 1 ? "instruction" : kind == 2 ? "data" : "unified";
                    int groups = Math.Max(1, (int)BitConverter.ToUInt16(b, d + 30));  // 0 on Windows versions with a single mask
                    for (int g = 0; g < groups && d + 32 + g * 16 + 16 <= p + size; g++) AddMask(c.Threads, b, d + 32 + g * 16);
                    t.Caches.Add(c);
                }
                p += size;
            }
            t.Packages = Math.Max(1, packages.Count);
            int best = 0;
            foreach (CpuCore c in t.Cores) best = Math.Max(best, c.Efficiency);
            // Fast cores first, then by position, so the core map always reads the same way.
            t.Cores.Sort(delegate(CpuCore x, CpuCore y)
            {
                if (x.Efficiency != y.Efficiency) return y.Efficiency.CompareTo(x.Efficiency);
                return First(x.Threads).CompareTo(First(y.Threads));
            });
            for (int i = 0; i < t.Cores.Count; i++)
            {
                CpuCore c = t.Cores[i];
                c.Index = i; c.Performance = c.Efficiency == best;
                for (int k = 0; k < packages.Count; k++) if (packages[k].Contains(First(c.Threads))) c.Package = k;
            }
            t.Caches.Sort(delegate(CpuCache x, CpuCache y)
            {
                if (x.Level != y.Level) return x.Level.CompareTo(y.Level);
                if (x.Kind != y.Kind) return string.CompareOrdinal(x.Kind, y.Kind);
                return First(x.Threads).CompareTo(First(y.Threads));
            });
            return t;
        }

        static int First(List<int> l) { return l.Count > 0 ? l[0] : int.MaxValue; }

        static void AddMask(List<int> into, byte[] b, int offset)
        {
            ulong mask = BitConverter.ToUInt64(b, offset);
            int group = BitConverter.ToUInt16(b, offset + 8);
            for (int i = 0; i < 64; i++) if (((mask >> i) & 1) != 0) into.Add(group * 64 + i);
        }

        /// <summary>The caches of a level grouped by size, as a data sheet writes them: "4 × 48 KB + 4 × 32 KB, 12-way".</summary>
        public string CacheText(int level, string kind)
        {
            List<CpuCache> found = Caches.FindAll(delegate(CpuCache c) { return c.Level == level && (kind == null || c.Kind == kind); });
            if (found.Count == 0) return "";
            List<string> parts = new List<string>();
            List<long> seen = new List<long>();
            foreach (CpuCache c in found)
            {
                long key = c.Bytes * 256 + c.Ways;
                if (seen.Contains(key)) continue;
                seen.Add(key);
                int n = found.FindAll(delegate(CpuCache o) { return o.Bytes * 256 + o.Ways == key; }).Count;
                parts.Add((n > 1 ? n + " × " : "") + Size(c.Bytes) + (c.Ways > 0 ? " (" + c.Ways + "-way)" : ""));
            }
            return string.Join(" + ", parts.ToArray());
        }

        public long CacheTotal(int level)
        {
            long n = 0;
            foreach (CpuCache c in Caches) if (c.Level == level) n += c.Bytes;
            return n;
        }

        /// <summary>Cache sizes use whole KB and MB (1.25 MB, 12 MB), never "1280 KB" or a rounded value.</summary>
        public static string Size(long bytes)
        {
            if (bytes >= 1048576) return (bytes / 1048576.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " MB";
            return (bytes / 1024.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " KB";
        }
    }
}
