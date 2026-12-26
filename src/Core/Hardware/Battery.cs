using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TuneForge.Core.Hardware
{
    public class BatteryInfo
    {
        public string Name = "", Maker = "", Chemistry = "";
        public long DesignMwh, FullMwh, RemainingMwh;
        public int Cycles;
        public double RateWatts, Volts;                          // positive = charging
        public bool OnMains;
        /// <summary>How much of the capacity it had when new it can still hold, or 0 when not reported.</summary>
        public double HealthPercent { get { return DesignMwh > 0 && FullMwh > 0 ? Math.Min(100, 100.0 * FullMwh / DesignMwh) : 0; } }
        public double ChargePercent { get { return FullMwh > 0 ? Math.Min(100, 100.0 * RemainingMwh / FullMwh) : 0; } }
    }

    /// <summary>Laptop batteries, asked through Windows' battery driver. Uninterruptible power supplies are skipped.</summary>
    public static class BatteryReader
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] input, int inLen, byte[] output, int outLen, out int returned, IntPtr overlapped);

        const uint QueryTag = 0x294040, QueryInfo = 0x294044, QueryStatus = 0x29404C;

        public static List<BatteryInfo> Read()
        {
            List<BatteryInfo> list = new List<BatteryInfo>();
            foreach (string path in DevNode.Interfaces(new Guid("72631e54-78a4-11d0-bcf7-00aa00b7b32a")))
            {
                try
                {
                    using (SafeFileHandle h = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                    {
                        BatteryInfo b = h.IsInvalid ? null : One(h);
                        if (b != null) list.Add(b);
                    }
                }
                catch { }
            }
            return list;
        }

        static BatteryInfo One(SafeFileHandle h)
        {
            int got;
            byte[] tag = new byte[4];
            if (!DeviceIoControl(h, QueryTag, new byte[4], 4, tag, 4, out got, IntPtr.Zero) || BitConverter.ToUInt32(tag, 0) == 0) return null;
            byte[] info = new byte[36];
            if (!DeviceIoControl(h, QueryInfo, Question(tag, 0), 12, info, info.Length, out got, IntPtr.Zero)) return null;
            uint caps = BitConverter.ToUInt32(info, 0);
            if ((caps & 0x80000000) == 0 || (caps & 0x20000000) != 0) return null;       // not a system battery, or a UPS
            BatteryInfo b = new BatteryInfo();
            bool relative = (caps & 0x40000000) != 0;                                     // capacities in unknown units
            b.Chemistry = Chemistry(Encoding.ASCII.GetString(info, 8, 4).Trim('\0', ' '));
            if (!relative) { b.DesignMwh = BitConverter.ToUInt32(info, 12); b.FullMwh = BitConverter.ToUInt32(info, 16); }
            b.Cycles = BitConverter.ToInt32(info, 32);
            b.Name = Text(h, tag, 4); b.Maker = Text(h, tag, 6);
            byte[] ask = new byte[20]; tag.CopyTo(ask, 0);
            byte[] st = new byte[16];
            if (DeviceIoControl(h, QueryStatus, ask, ask.Length, st, st.Length, out got, IntPtr.Zero))
            {
                b.OnMains = (BitConverter.ToUInt32(st, 0) & 1) != 0;
                uint cap = BitConverter.ToUInt32(st, 4), mv = BitConverter.ToUInt32(st, 8);
                int rate = BitConverter.ToInt32(st, 12);
                if (cap != 0xFFFFFFFF && !relative) b.RemainingMwh = cap;
                if (mv != 0xFFFFFFFF) b.Volts = mv / 1000.0;
                if (rate != int.MinValue && !relative) b.RateWatts = rate / 1000.0;
            }
            return b;
        }

        static byte[] Question(byte[] tag, int level)
        {
            byte[] q = new byte[12];
            tag.CopyTo(q, 0);
            BitConverter.GetBytes(level).CopyTo(q, 4);
            return q;
        }

        static string Text(SafeFileHandle h, byte[] tag, int level)
        {
            byte[] o = new byte[256];
            int got;
            if (!DeviceIoControl(h, QueryInfo, Question(tag, level), 12, o, o.Length, out got, IntPtr.Zero)) return "";
            return Smbios.Clean(Encoding.Unicode.GetString(o, 0, got));
        }

        static string Chemistry(string code)
        {
            switch (code.ToUpperInvariant())
            {
                case "LION": case "LI-I": case "LI-ION": return "Lithium-ion"; case "LIP": case "LIPO": case "LI-P": return "Lithium polymer";
                case "NIMH": return "Nickel-metal hydride"; case "NICD": return "Nickel-cadmium"; case "PBAC": return "Lead-acid";
            }
            return code;
        }
    }
}
