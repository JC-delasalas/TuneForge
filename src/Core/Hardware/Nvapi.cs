using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace TuneForge.Core.Hardware
{
    /// <summary>
    /// The second library NVIDIA's driver puts in System32. It knows what the management library (Nvml) does
    /// not tell: the base and boost clocks the card is sold with, its memory type and its ROP count.
    /// Only questions are asked; nothing is set.
    /// </summary>
    static class Nvapi
    {
        [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern IntPtr Query(uint id);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Start();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int List([Out] IntPtr[] cards, out int count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Number(IntPtr card, out uint value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Block(IntPtr card, byte[] data);

        const int ClockBytes = 8 + 32 * 8;     // version, kind, then 32 pairs of (present, kHz)

        static T Get<T>(uint id) where T : class
        {
            IntPtr p = Query(id);
            return p == IntPtr.Zero ? null : (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
        }

        public static void Fill(List<GpuInfo> list)
        {
            if (!list.Exists(delegate(GpuInfo g) { return g.VendorId == 0x10DE; })) return;
            Start start = Get<Start>(0x0150E828);
            List all = Get<List>(0xE5AC921F);
            Number bus = Get<Number>(0x1BE0B8E5), ram = Get<Number>(0x57F7CAAC), rops = Get<Number>(0xFDC129FA);
            Block clocks = Get<Block>(0xDCB616C3);
            IntPtr[] cards = new IntPtr[64];
            int n; uint v;
            if (start == null || all == null || bus == null || start() != 0 || all(cards, out n) != 0) return;
            for (int i = 0; i < n && i < cards.Length; i++)
            {
                if (bus(cards[i], out v) != 0) continue;
                uint at = v;
                GpuInfo g = list.Find(delegate(GpuInfo x) { return x.VendorId == 0x10DE && x.Bus == at; });
                if (g == null) continue;
                if (clocks != null) { g.BaseMhz = CoreClock(clocks, cards[i], 1); g.BoostMhz = CoreClock(clocks, cards[i], 2); }
                if (ram != null && ram(cards[i], out v) == 0) g.MemoryType = RamName(v);
                if (rops != null && rops(cards[i], out v) == 0 && v < 1024) g.Rops = (int)v;
            }
        }

        static int CoreClock(Block ask, IntPtr card, int kind)
        {
            byte[] b = new byte[ClockBytes];
            BitConverter.GetBytes(ClockBytes | 3 << 16).CopyTo(b, 0);
            BitConverter.GetBytes(kind).CopyTo(b, 4);
            return ask(card, b) == 0 ? ReadCore(b) : 0;
        }

        /// <summary>The graphics core is the first pair of the block. 0 when it is not present or makes no sense.</summary>
        internal static int ReadCore(byte[] b)
        {
            if (b.Length < 16 || (b[8] & 1) == 0) return 0;
            uint khz = BitConverter.ToUInt32(b, 12);
            return khz < 50000 || khz > 10000000 ? 0 : (int)Math.Round(khz / 1000.0);
        }

        /// <summary>Only the kinds found on cards still in use; any other number stays unnamed rather than guessed.</summary>
        internal static string RamName(uint kind)
        {
            return kind == 8 ? "GDDR5" : kind == 10 ? "GDDR5X" : kind == 14 ? "GDDR6" : kind == 15 ? "GDDR6X" : "";
        }
    }
}
