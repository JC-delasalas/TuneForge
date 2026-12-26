using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace TuneForge.Core.Hardware
{
    /// <summary>
    /// Windows performance counters by their English names, so they work on a Windows in any language.
    /// The same source Task Manager reads. One object holds the counters of one live view.
    /// </summary>
    public sealed class Pdh : IDisposable
    {
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhOpenQueryW(string source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")]
        static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")]
        static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);
        [DllImport("pdh.dll")]
        static extern uint PdhCloseQuery(IntPtr query);

        [StructLayout(LayoutKind.Sequential)]
        struct Item { public IntPtr Name; public uint Status; public double Value; }

        const uint MoreData = 0x800007D2, FormatDouble = 0x200, NoCap100 = 0x8000, InvalidData = 0xC0000BBA, NegativeValue = 0x800007D8;

        readonly object _gate = new object();
        readonly Dictionary<string, IntPtr> _counters = new Dictionary<string, IntPtr>();
        IntPtr _query;

        public Pdh()
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) _query = IntPtr.Zero;
        }

        /// <summary>Adds a counter; false when this PC does not have it.</summary>
        public bool Add(string key, string path)
        {
            lock (_gate)
            {
                IntPtr c;
                if (_query == IntPtr.Zero || PdhAddEnglishCounterW(_query, path, IntPtr.Zero, out c) != 0) return false;
                _counters[key] = c;
                return true;
            }
        }

        public bool Collect() { lock (_gate) return _query != IntPtr.Zero && PdhCollectQueryData(_query) == 0; }

        /// <summary>The value of every instance of a counter. Empty until two samples were taken for rate counters.</summary>
        /// <param name="idleIsZero">
        /// For load counters: a completely idle thread can come out slightly below zero, which Windows marks as
        /// invalid. True reports it as 0 instead of leaving it out.
        /// </param>
        public Dictionary<string, double> Read(string key, bool idleIsZero = false)
        {
            Dictionary<string, double> d = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            lock (_gate)
            {
                IntPtr c;
                if (_query == IntPtr.Zero || !_counters.TryGetValue(key, out c)) return d;
                uint size = 0, count;
                if (PdhGetFormattedCounterArrayW(c, FormatDouble | NoCap100, ref size, out count, IntPtr.Zero) != MoreData || size == 0) return d;
                IntPtr buf = Marshal.AllocHGlobal((int)size);
                try
                {
                    if (PdhGetFormattedCounterArrayW(c, FormatDouble | NoCap100, ref size, out count, buf) != 0) return d;
                    int step = Marshal.SizeOf(typeof(Item));
                    for (int i = 0; i < count; i++)
                    {
                        Item it = (Item)Marshal.PtrToStructure(new IntPtr(buf.ToInt64() + i * step), typeof(Item));
                        if (idleIsZero && (it.Status == InvalidData || it.Status == NegativeValue)) { it.Status = 0; it.Value = 0; }
                        if (it.Status > 1) continue;                // 0 and 1 are valid and new data
                        string name = Marshal.PtrToStringUni(it.Name) ?? "";
                        double old;
                        d[name] = d.TryGetValue(name, out old) ? old + it.Value : it.Value;
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            return d;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_query != IntPtr.Zero) PdhCloseQuery(_query);
                _query = IntPtr.Zero;
                _counters.Clear();
            }
        }
    }
}
