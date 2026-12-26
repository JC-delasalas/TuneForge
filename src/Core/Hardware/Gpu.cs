using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace TuneForge.Core.Hardware
{
    public class GpuInfo
    {
        public string Name = "", Vendor = "", BoardMaker = "", ChipName, Architecture, Process, DriverVersion = "", DriverDate = "", DriverModel = "", Bios = "", DirectX = "", PnpId = "", MemoryType = "";
        public int VendorId, DeviceId, SubVendorId, SubSystemId, Revision, Bus = -1, Device, Function;
        public long DedicatedBytes, SharedBytes;
        public bool Integrated, Software;
        public int Cores, BusWidth, MaxCoreMhz, MaxMemoryMhz, BaseMhz, BoostMhz, Rops, SlowdownCelsius;
        public double PowerLimitWatts, DefaultPowerWatts;
        public PcieLink Link;
        public uint LuidLow; public int LuidHigh;

        /// <summary>The way Windows' performance counters name this adapter.</summary>
        public string CounterTag { get { return "luid_0x" + LuidHigh.ToString("x8") + "_0x" + LuidLow.ToString("x8"); } }
        public string Kind { get { return Integrated ? "Built into the processor" : "Dedicated graphics card"; } }
    }

    /// <summary>Live values of one graphics card. NaN = this card or its driver does not report it.</summary>
    public class GpuSample
    {
        public double Load = double.NaN, CoreMhz = double.NaN, MemoryMhz = double.NaN, Temperature = double.NaN, Watts = double.NaN, FanRpm = double.NaN, FanPercent = double.NaN, Volts = double.NaN;
        public long UsedBytes = -1;
    }

    /// <summary>
    /// Graphics cards of any maker, from the interfaces Task Manager uses (Windows' graphics kernel) plus
    /// NVIDIA's own library when its driver has installed it. No administrator rights, nothing bundled.
    /// </summary>
    public static class GpuReader
    {
        const DllImportSearchPath Sys = DllImportSearchPath.System32;

        // -------------------------------------------------------------- Windows graphics kernel
        [StructLayout(LayoutKind.Sequential)]
        struct EnumAdapters2 { public uint Count; public IntPtr Adapters; }
        [StructLayout(LayoutKind.Sequential)]
        struct AdapterInfo { public uint Handle; public uint LuidLow; public int LuidHigh; public uint Sources; public int Precise; }
        [StructLayout(LayoutKind.Sequential)]
        struct QueryInfo { public uint Handle; public int Type; public IntPtr Data; public uint Size; }
        [StructLayout(LayoutKind.Sequential)]
        struct OpenLuid { public uint LuidLow; public int LuidHigh; public uint Handle; }

        [DllImport("gdi32.dll"), DefaultDllImportSearchPaths(Sys)]
        static extern int D3DKMTEnumAdapters2(ref EnumAdapters2 a);
        [DllImport("gdi32.dll"), DefaultDllImportSearchPaths(Sys)]
        static extern int D3DKMTQueryAdapterInfo(ref QueryInfo q);
        [DllImport("gdi32.dll"), DefaultDllImportSearchPaths(Sys)]
        static extern int D3DKMTOpenAdapterFromLuid(ref OpenLuid o);
        [DllImport("gdi32.dll"), DefaultDllImportSearchPaths(Sys)]
        static extern int D3DKMTCloseAdapter(ref uint handle);

        static byte[] Ask(uint adapter, int type, byte[] data)
        {
            GCHandle pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                QueryInfo q = new QueryInfo();
                q.Handle = adapter; q.Type = type; q.Data = pin.AddrOfPinnedObject(); q.Size = (uint)data.Length;
                return D3DKMTQueryAdapterInfo(ref q) == 0 ? data : null;
            }
            finally { pin.Free(); }
        }

        static string WideText(byte[] b, int offset, int chars)
        {
            string s = Encoding.Unicode.GetString(b, offset, chars * 2);
            int z = s.IndexOf('\0');
            return (z >= 0 ? s.Substring(0, z) : s).Trim();
        }

        public static List<GpuInfo> Read()
        {
            List<GpuInfo> list = new List<GpuInfo>();
            try { ReadKernel(list); } catch { }
            list.RemoveAll(delegate(GpuInfo g) { return g.Software; });
            try { ReadDriver(list); } catch { }
            try { Nvml.Fill(list); } catch { }
            try { Nvapi.Fill(list); } catch { }
            try { Direct3D.Fill(list); } catch { }
            foreach (GpuInfo g in list)
            {
                g.Vendor = PciVendor(g.VendorId);
                if (g.SubVendorId != 0 && !g.Integrated) g.BoardMaker = PciVendor(g.SubVendorId);
                GpuTable.Fill(g);
                if (g.Link == null && !g.Integrated) g.Link = DevNode.Link(g.PnpId);
            }
            // The most capable card first.
            list.Sort(delegate(GpuInfo a, GpuInfo b)
            {
                if (a.Integrated != b.Integrated) return a.Integrated ? 1 : -1;
                return b.DedicatedBytes.CompareTo(a.DedicatedBytes);
            });
            return list;
        }

        static void ReadKernel(List<GpuInfo> list)
        {
            EnumAdapters2 e = new EnumAdapters2();
            if (D3DKMTEnumAdapters2(ref e) != 0 || e.Count == 0) return;
            int step = Marshal.SizeOf(typeof(AdapterInfo));
            e.Count = Math.Max(e.Count, 32);
            IntPtr mem = Marshal.AllocHGlobal((int)e.Count * step);
            try
            {
                e.Adapters = mem;
                if (D3DKMTEnumAdapters2(ref e) != 0) return;
                for (int i = 0; i < e.Count; i++)
                {
                    AdapterInfo a = (AdapterInfo)Marshal.PtrToStructure(new IntPtr(mem.ToInt64() + i * step), typeof(AdapterInfo));
                    try
                    {
                        GpuInfo g = Describe(a);
                        if (g != null) list.Add(g);
                    }
                    finally { uint h = a.Handle; D3DKMTCloseAdapter(ref h); }
                }
            }
            finally { Marshal.FreeHGlobal(mem); }
        }

        static GpuInfo Describe(AdapterInfo a)
        {
            GpuInfo g = new GpuInfo();
            g.LuidLow = a.LuidLow; g.LuidHigh = a.LuidHigh;
            byte[] type = Ask(a.Handle, 15, new byte[4]);
            int flags = type != null ? BitConverter.ToInt32(type, 0) : 0;
            if ((flags & 1) == 0) return null;                       // cannot render: a virtual display or a compute-only device
            g.Software = (flags & 4) != 0;
            byte[] reg = Ask(a.Handle, 8, new byte[4 * 260 * 2]);
            if (reg != null) { g.Name = WideText(reg, 0, 260); g.Bios = WideText(reg, 520, 260); }
            byte[] seg = Ask(a.Handle, 3, new byte[24]);
            if (seg != null) { g.DedicatedBytes = BitConverter.ToInt64(seg, 0); g.SharedBytes = BitConverter.ToInt64(seg, 16); }
            byte[] at = Ask(a.Handle, 6, new byte[12]);
            if (at != null) { g.Bus = BitConverter.ToInt32(at, 0); g.Device = BitConverter.ToInt32(at, 4); g.Function = BitConverter.ToInt32(at, 8); }
            byte[] ids = Ask(a.Handle, 31, new byte[28]);
            if (ids != null)
            {
                g.VendorId = BitConverter.ToInt32(ids, 4); g.DeviceId = BitConverter.ToInt32(ids, 8);
                g.SubVendorId = BitConverter.ToInt32(ids, 12); g.SubSystemId = BitConverter.ToInt32(ids, 16); g.Revision = BitConverter.ToInt32(ids, 20);
            }
            byte[] ver = Ask(a.Handle, 13, new byte[4]);
            if (ver != null)
            {
                int v = BitConverter.ToInt32(ver, 0);
                if (v >= 1000) g.DriverModel = "WDDM " + (v / 1000) + "." + (v % 1000 / 100);
            }
            if (g.VendorId == 0x1414) g.Software = true;             // Microsoft Basic Render Driver
            // Integrated graphics sit on the processor's own bus 0 and have little or no memory of their own.
            g.Integrated = (flags & 0x20) != 0 || g.Bus == 0 && g.VendorId == 0x8086 || g.VendorId == 0x1002 && (flags & 0x10) == 0 && g.DedicatedBytes < 1073741824L;
            return g;
        }

        static void ReadDriver(List<GpuInfo> list)
        {
            List<GpuInfo> open = new List<GpuInfo>(list);
            foreach (Dictionary<string, object> r in Wmi.TryQuery(@"root\cimv2", "SELECT Name, DriverVersion, DriverDate, PNPDeviceID FROM Win32_VideoController"))
            {
                string pnp = Wmi.Str(r, "PNPDeviceID").ToUpperInvariant();
                GpuInfo g = open.Find(delegate(GpuInfo x)
                {
                    return x.VendorId != 0 && pnp.Contains("VEN_" + x.VendorId.ToString("X4")) && pnp.Contains("DEV_" + x.DeviceId.ToString("X4"));
                });
                if (g == null) continue;
                open.Remove(g);
                g.PnpId = Wmi.Str(r, "PNPDeviceID");
                g.DriverVersion = Wmi.Str(r, "DriverVersion");
                DateTime? d = Wmi.Date(r, "DriverDate");
                if (d != null) g.DriverDate = d.Value.ToString("yyyy-MM-dd");
                if (g.Name.Length == 0) g.Name = Wmi.Str(r, "Name");
            }
        }

        /// <summary>Clock, temperature and fan as the graphics kernel reports them, for any maker's card.</summary>
        public static GpuSample Sample(GpuInfo g)
        {
            GpuSample s = new GpuSample();
            try
            {
                OpenLuid o = new OpenLuid();
                o.LuidLow = g.LuidLow; o.LuidHigh = g.LuidHigh;
                if (D3DKMTOpenAdapterFromLuid(ref o) == 0)
                {
                    try
                    {
                        byte[] p = Ask(o.Handle, 62, new byte[64]);
                        if (p != null)
                        {
                            double mem = BitConverter.ToUInt64(p, 8) / 1e6;
                            uint fan = BitConverter.ToUInt32(p, 48), temp = BitConverter.ToUInt32(p, 56);
                            if (mem > 0) s.MemoryMhz = mem;
                            if (fan > 0) s.FanRpm = fan;
                            if (temp > 0 && temp < 1500) s.Temperature = temp / 10.0;
                        }
                        // Engine 0 is the 3D engine on every maker's driver.
                        byte[] n = Ask(o.Handle, 61, new byte[56]);
                        if (n != null)
                        {
                            double mhz = BitConverter.ToUInt64(n, 8) / 1e6, max = BitConverter.ToUInt64(n, 16) / 1e6;
                            if (mhz > 0 && mhz < 10000) s.CoreMhz = mhz;
                            if (max > 0 && max < 10000 && g.MaxCoreMhz == 0) g.MaxCoreMhz = (int)Math.Round(max);
                            uint mv = BitConverter.ToUInt32(n, 32);
                            if (mv > 200 && mv < 2000) s.Volts = mv / 1000.0;
                        }
                    }
                    finally { D3DKMTCloseAdapter(ref o.Handle); }
                }
            }
            catch { }
            if (g.VendorId == 0x10DE) try { Nvml.Sample(g, s); } catch { }
            return s;
        }

        public static string PciVendor(int id)
        {
            switch (id)
            {
                case 0x10DE: return "NVIDIA"; case 0x1002: case 0x1022: return "AMD"; case 0x8086: return "Intel"; case 0x5143: return "Qualcomm";
                case 0x1462: return "MSI"; case 0x1043: return "ASUS"; case 0x1458: return "Gigabyte"; case 0x3842: return "EVGA"; case 0x19DA: return "ZOTAC";
                case 0x1569: return "Palit"; case 0x10B0: return "Gainward"; case 0x196E: return "PNY"; case 0x1DA2: case 0x174B: return "Sapphire";
                case 0x1682: case 0x1EAE: return "XFX"; case 0x148C: return "PowerColor"; case 0x1849: return "ASRock"; case 0x7377: return "Colorful"; case 0x1B4C: return "KFA2 / GALAX";
                case 0x1028: return "Dell"; case 0x103C: return "HP"; case 0x17AA: return "Lenovo"; case 0x1025: return "Acer"; case 0x1A58: return "Razer";
                case 0x144D: return "Samsung"; case 0x1414: return "Microsoft"; case 0x106B: return "Apple"; case 0x1558: return "Clevo"; case 0x1D05: return "Tongfang";
            }
            return "";
        }
    }

    /// <summary>Which chip a device number stands for. NVIDIA and AMD hand these numbers out in blocks per chip.</summary>
    static class GpuTable
    {
        class Row { public int Vendor, From, To; public string Chip, Arch, Process; }
        static readonly List<Row> Rows = new List<Row>();

        static void Add(int vendor, int from, int to, string chip, string arch, string process)
        {
            Row r = new Row();
            r.Vendor = vendor; r.From = from; r.To = to; r.Chip = chip; r.Arch = arch; r.Process = process;
            Rows.Add(r);
        }

        static GpuTable()
        {
            const int N = 0x10DE, A = 0x1002, I = 0x8086;
            Add(I, 0x3E90, 0x3EAF, "", "Gen 9.5", "14 nm"); Add(I, 0x9BA0, 0x9BFF, "", "Gen 9.5", "14 nm"); Add(I, 0x9A40, 0x9AFF, "", "Xe-LP", "10 nm");
            Add(I, 0x4600, 0x46FF, "", "Xe-LP", "Intel 7"); Add(I, 0xA700, 0xA7BF, "", "Xe-LP", "Intel 7"); Add(I, 0x7D40, 0x7DDF, "", "Xe-LPG", "");
            Add(I, 0x5690, 0x56CF, "", "Xe-HPG (Alchemist)", "6 nm"); Add(I, 0xE200, 0xE22F, "", "Xe2-HPG (Battlemage)", "5 nm");
            Add(N, 0x1B00, 0x1B7F, "GP102", "Pascal", "16 nm"); Add(N, 0x1B80, 0x1BFF, "GP104", "Pascal", "16 nm"); Add(N, 0x1C00, 0x1C7F, "GP106", "Pascal", "16 nm");
            Add(N, 0x1C80, 0x1CFF, "GP107", "Pascal", "14 nm"); Add(N, 0x1D00, 0x1D7F, "GP108", "Pascal", "14 nm");
            Add(N, 0x1E00, 0x1E7F, "TU102", "Turing", "12 nm"); Add(N, 0x1E80, 0x1EFF, "TU104", "Turing", "12 nm"); Add(N, 0x1F00, 0x1F7F, "TU106", "Turing", "12 nm");
            Add(N, 0x1F80, 0x1FFF, "TU117", "Turing", "12 nm"); Add(N, 0x2180, 0x21FF, "TU116", "Turing", "12 nm");
            Add(N, 0x2200, 0x227F, "GA102", "Ampere", "8 nm"); Add(N, 0x2400, 0x247F, "GA103", "Ampere", "8 nm"); Add(N, 0x2480, 0x24FF, "GA104", "Ampere", "8 nm");
            Add(N, 0x2500, 0x257F, "GA106", "Ampere", "8 nm"); Add(N, 0x2580, 0x25FF, "GA107", "Ampere", "8 nm");
            Add(N, 0x2680, 0x26FF, "AD102", "Ada Lovelace", "5 nm (4N)"); Add(N, 0x2700, 0x277F, "AD103", "Ada Lovelace", "5 nm (4N)"); Add(N, 0x2780, 0x27FF, "AD104", "Ada Lovelace", "5 nm (4N)");
            Add(N, 0x2800, 0x287F, "AD106", "Ada Lovelace", "5 nm (4N)"); Add(N, 0x2880, 0x28FF, "AD107", "Ada Lovelace", "5 nm (4N)");
            Add(N, 0x2B80, 0x2BFF, "GB202", "Blackwell", "5 nm (4N)"); Add(N, 0x2C00, 0x2C7F, "GB203", "Blackwell", "5 nm (4N)"); Add(N, 0x2F00, 0x2F7F, "GB205", "Blackwell", "5 nm (4N)");
            Add(N, 0x2D00, 0x2D7F, "GB206", "Blackwell", "5 nm (4N)"); Add(N, 0x2D80, 0x2DFF, "GB207", "Blackwell", "5 nm (4N)");
            Add(A, 0x67C0, 0x67DF, "Polaris 10/20", "GCN 4", "14 nm"); Add(A, 0x67E0, 0x67FF, "Polaris 11/21", "GCN 4", "14 nm"); Add(A, 0x6860, 0x687F, "Vega 10", "GCN 5", "14 nm");
            Add(A, 0x66A0, 0x66AF, "Vega 20", "GCN 5", "7 nm"); Add(A, 0x7310, 0x731F, "Navi 10", "RDNA", "7 nm"); Add(A, 0x7340, 0x734F, "Navi 14", "RDNA", "7 nm");
            Add(A, 0x73A0, 0x73BF, "Navi 21", "RDNA 2", "7 nm"); Add(A, 0x73C0, 0x73DF, "Navi 22", "RDNA 2", "7 nm"); Add(A, 0x73E0, 0x73FF, "Navi 23", "RDNA 2", "7 nm");
            Add(A, 0x7420, 0x743F, "Navi 24", "RDNA 2", "6 nm"); Add(A, 0x7440, 0x745F, "Navi 31", "RDNA 3", "5 nm + 6 nm"); Add(A, 0x7470, 0x747F, "Navi 32", "RDNA 3", "5 nm + 6 nm");
            Add(A, 0x7480, 0x749F, "Navi 33", "RDNA 3", "6 nm"); Add(A, 0x7550, 0x755F, "Navi 48", "RDNA 4", "4 nm"); Add(A, 0x7590, 0x759F, "Navi 44", "RDNA 4", "4 nm");
        }

        public static void Fill(GpuInfo g)
        {
            foreach (Row r in Rows)
            {
                if (r.Vendor != g.VendorId || g.DeviceId < r.From || g.DeviceId > r.To) continue;
                g.ChipName = r.Chip; g.Architecture = r.Arch; g.Process = r.Process;
                return;
            }
        }
    }

    /// <summary>NVIDIA's management library. Its driver installs it in System32; it is loaded from there and nowhere else.</summary>
    static class Nvml
    {
        const string Dll = "nvml.dll";
        const DllImportSearchPath Sys = DllImportSearchPath.System32;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        struct PciInfo
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 16)] public string BusIdLegacy;
            public uint Domain, Bus, Device, PciDeviceId, PciSubSystemId;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string BusId;
        }
        [StructLayout(LayoutKind.Sequential)] struct Mem { public ulong Total, Free, Used; }
        [StructLayout(LayoutKind.Sequential)] struct Util { public uint Gpu, Memory; }

        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlInit_v2();
        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlDeviceGetCount_v2(out uint n);
        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlDeviceGetHandleByIndex_v2(uint i, out IntPtr dev);
        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlDeviceGetPciInfo_v3(IntPtr dev, out PciInfo info);
        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlDeviceGetVbiosVersion(IntPtr dev, byte[] text, uint len);
        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlSystemGetDriverVersion(byte[] text, uint len);
        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlDeviceGetNumGpuCores(IntPtr dev, out uint n);
        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlDeviceGetMemoryBusWidth(IntPtr dev, out uint n);
        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlDeviceGetMaxClockInfo(IntPtr dev, int type, out uint mhz);
        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlDeviceGetClockInfo(IntPtr dev, int type, out uint mhz);
        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlDeviceGetTemperature(IntPtr dev, int sensor, out uint c);
        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlDeviceGetPowerUsage(IntPtr dev, out uint mw);
        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr dev, out uint mw);
        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlDeviceGetPowerManagementDefaultLimit(IntPtr dev, out uint mw);
        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlDeviceGetTemperatureThreshold(IntPtr dev, int kind, out uint c);
        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlDeviceGetFanSpeed(IntPtr dev, out uint percent);
        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlDeviceGetMemoryInfo(IntPtr dev, out Mem m);
        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlDeviceGetUtilizationRates(IntPtr dev, out Util u);
        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlDeviceGetCurrPcieLinkGeneration(IntPtr dev, out uint n);
        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlDeviceGetCurrPcieLinkWidth(IntPtr dev, out uint n);
        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlDeviceGetMaxPcieLinkGeneration(IntPtr dev, out uint n);
        [DllImport(Dll), DefaultDllImportSearchPaths(Sys)] static extern int nvmlDeviceGetMaxPcieLinkWidth(IntPtr dev, out uint n);

        static readonly object Gate = new object();
        static bool _tried, _ready;

        static bool Ready()
        {
            lock (Gate)
            {
                if (_tried) return _ready;
                _tried = true;
                try { _ready = nvmlInit_v2() == 0; } catch { _ready = false; }
                return _ready;
            }
        }

        static IntPtr Find(GpuInfo g)
        {
            uint n;
            if (!Ready() || nvmlDeviceGetCount_v2(out n) != 0) return IntPtr.Zero;
            for (uint i = 0; i < n; i++)
            {
                IntPtr dev; PciInfo p;
                if (nvmlDeviceGetHandleByIndex_v2(i, out dev) != 0 || nvmlDeviceGetPciInfo_v3(dev, out p) != 0) continue;
                if (p.Bus == g.Bus && p.Device == g.Device) return dev;
            }
            return IntPtr.Zero;
        }

        static string Text(byte[] b)
        {
            int z = Array.IndexOf(b, (byte)0);
            return Encoding.ASCII.GetString(b, 0, z < 0 ? b.Length : z).Trim();
        }

        public static void Fill(List<GpuInfo> list)
        {
            foreach (GpuInfo g in list)
            {
                if (g.VendorId != 0x10DE) continue;
                IntPtr dev = Find(g);
                if (dev == IntPtr.Zero) continue;
                uint v;
                byte[] b = new byte[96];
                if (nvmlDeviceGetVbiosVersion(dev, b, 96) == 0) g.Bios = Text(b);
                b = new byte[96];
                if (nvmlSystemGetDriverVersion(b, 96) == 0) g.DriverVersion = Text(b) + (g.DriverVersion.Length > 0 ? " (" + g.DriverVersion + ")" : "");
                if (nvmlDeviceGetNumGpuCores(dev, out v) == 0) g.Cores = (int)v;
                if (nvmlDeviceGetMemoryBusWidth(dev, out v) == 0) g.BusWidth = (int)v;
                if (nvmlDeviceGetMaxClockInfo(dev, 0, out v) == 0) g.MaxCoreMhz = (int)v;
                if (nvmlDeviceGetMaxClockInfo(dev, 2, out v) == 0) g.MaxMemoryMhz = (int)v;
                if (nvmlDeviceGetEnforcedPowerLimit(dev, out v) == 0) g.PowerLimitWatts = v / 1000.0;
                if (nvmlDeviceGetPowerManagementDefaultLimit(dev, out v) == 0) g.DefaultPowerWatts = v / 1000.0;
                if (nvmlDeviceGetTemperatureThreshold(dev, 1, out v) == 0 && v > 40 && v < 130) g.SlowdownCelsius = (int)v;
                Mem m;
                if (nvmlDeviceGetMemoryInfo(dev, out m) == 0 && m.Total > 0) g.DedicatedBytes = Math.Max(g.DedicatedBytes, (long)m.Total);
                PcieLink l = new PcieLink();
                if (nvmlDeviceGetCurrPcieLinkGeneration(dev, out v) == 0) l.Gen = (int)v;
                if (nvmlDeviceGetCurrPcieLinkWidth(dev, out v) == 0) l.Width = (int)v;
                if (nvmlDeviceGetMaxPcieLinkGeneration(dev, out v) == 0) l.MaxGen = (int)v;
                if (nvmlDeviceGetMaxPcieLinkWidth(dev, out v) == 0) l.MaxWidth = (int)v;
                if (l.MaxWidth > 0) g.Link = l;
            }
        }

        public static void Sample(GpuInfo g, GpuSample s)
        {
            IntPtr dev = Find(g);
            if (dev == IntPtr.Zero) return;
            uint v; Util u; Mem m;
            if (nvmlDeviceGetTemperature(dev, 0, out v) == 0 && v > 0) s.Temperature = v;
            if (nvmlDeviceGetPowerUsage(dev, out v) == 0) s.Watts = v / 1000.0;
            if (nvmlDeviceGetClockInfo(dev, 0, out v) == 0) s.CoreMhz = v;
            if (nvmlDeviceGetClockInfo(dev, 2, out v) == 0) s.MemoryMhz = v;
            if (nvmlDeviceGetFanSpeed(dev, out v) == 0) s.FanPercent = v;
            if (nvmlDeviceGetUtilizationRates(dev, out u) == 0) s.Load = u.Gpu;
            if (nvmlDeviceGetMemoryInfo(dev, out m) == 0) s.UsedBytes = (long)m.Used;
        }
    }

    /// <summary>The DirectX level each card supports, asked of Direct3D 12 itself without creating a device.</summary>
    static class Direct3D
    {
        [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDXGIFactory1
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            void EnumAdapters(); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain(); void CreateSoftwareAdapter();
            [PreserveSig] int EnumAdapters1(uint index, out IntPtr adapter);
        }
        [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDXGIAdapter1
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            void EnumOutputs(); void GetDesc(); void CheckInterfaceSupport();
            [PreserveSig] int GetDesc1(out Desc1 d);
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Desc1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public uint VendorId, DeviceId, SubSysId, Revision;
            public UIntPtr DedicatedVideo, DedicatedSystem, Shared;
            public uint LuidLow; public int LuidHigh; public uint Flags;
        }

        [DllImport("dxgi.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int CreateDXGIFactory1(ref Guid iid, out IDXGIFactory1 factory);
        [DllImport("d3d12.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int D3D12CreateDevice(IntPtr adapter, uint level, ref Guid iid, IntPtr device);

        public static void Fill(List<GpuInfo> list)
        {
            Guid iid = typeof(IDXGIFactory1).GUID, dev = new Guid("189819f1-1db6-4b57-be54-1821339b85f7");
            IDXGIFactory1 f;
            if (CreateDXGIFactory1(ref iid, out f) != 0) return;
            try
            {
                IntPtr p;
                for (uint i = 0; i < 16 && f.EnumAdapters1(i, out p) == 0; i++)
                {
                    IDXGIAdapter1 a = null;
                    try
                    {
                        a = (IDXGIAdapter1)Marshal.GetObjectForIUnknown(p);
                        Desc1 d;
                        if (a.GetDesc1(out d) != 0) continue;
                        GpuInfo g = list.Find(delegate(GpuInfo x) { return x.LuidLow == d.LuidLow && x.LuidHigh == d.LuidHigh; });
                        if (g == null) continue;
                        uint[] levels = { 0xC200, 0xC100, 0xC000, 0xB100, 0xB000 };
                        string[] names = { "12 Ultimate (feature level 12_2)", "12 (feature level 12_1)", "12 (feature level 12_0)", "12 (feature level 11_1)", "12 (feature level 11_0)" };
                        for (int k = 0; k < levels.Length; k++)
                            if (D3D12CreateDevice(p, levels[k], ref dev, IntPtr.Zero) >= 0) { g.DirectX = names[k]; break; }
                    }
                    finally
                    {
                        if (a != null) Marshal.ReleaseComObject(a);
                        Marshal.Release(p);
                    }
                }
            }
            finally { Marshal.ReleaseComObject(f); }
        }
    }
}
