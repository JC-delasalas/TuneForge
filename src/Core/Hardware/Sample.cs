using System;

namespace TuneForge.Core.Hardware
{
    public partial class HardwareInfo
    {
        /// <summary>
        /// A made-up desktop unlike the PC TuneForge was written on: two chiplets, free memory slots, memory below
        /// its rated speed, a graphics card in a narrow slot, a worn drive and two screens. For the self-tests and
        /// for checking the page's layout ("--hardware-sample"); never shown as this PC's own data.
        /// </summary>
        public static HardwareInfo Sample()
        {
            const long GB = 1L << 30;
            HardwareInfo h = new HardwareInfo();
            h.ReadAt = DateTime.Now;
            h.Machine.Maker = "Sample"; h.Machine.Model = "Sample desktop"; h.Machine.Chassis = "Desktop"; h.Machine.Windows = "Windows 11 Pro 25H2"; h.Machine.Serial = "SAMPLE-SERIAL";

            CpuInfo c = h.Cpu;
            c.Name = "AMD Ryzen 9 7950X"; c.Specification = "AMD Ryzen 9 7950X 16-Core Processor"; c.Vendor = "AuthenticAMD"; c.Socket = "AM5";
            c.Family = 25; c.Model = 0x61; c.Stepping = 2; c.BaseMhz = 4500; c.MaxMhz = 5700; c.BusMhz = 100; c.Virtualization = false;
            c.Generation = CpuTable.Find(c.Vendor, c.Family, c.Model, c.Stepping);
            c.Topology = new CpuTopology(); c.Topology.Packages = 1;
            for (int d = 0; d < 2; d++) { CpuCache l3 = Cache(3, "unified", 32768, 16); for (int t = 0; t < 16; t++) l3.Threads.Add(d * 16 + t); c.Topology.Caches.Add(l3); }
            for (int i = 0; i < 16; i++)
            {
                CpuCore k = new CpuCore(); k.Index = i; k.Performance = true; k.Threads.Add(i * 2); k.Threads.Add(i * 2 + 1);
                c.Topology.Cores.Add(k);
                CpuCache l1 = Cache(1, "data", 32, 8), li = Cache(1, "instruction", 32, 8), l2 = Cache(2, "unified", 1024, 8);
                l1.Threads.AddRange(k.Threads); li.Threads.AddRange(k.Threads); l2.Threads.AddRange(k.Threads);
                c.Topology.Caches.Add(l1); c.Topology.Caches.Add(li); c.Topology.Caches.Add(l2);
            }

            MemoryInfo m = h.Memory;
            m.Slots = 4; m.Installed = 32 * GB; m.Usable = 31 * GB; m.BoardMaximum = 192 * GB; m.Type = "DDR5";
            for (int i = 0; i < 4; i++)
            {
                MemoryModule x = new MemoryModule();
                x.Slot = "DIMM " + i % 2; x.Bank = "P0 CHANNEL " + (i < 2 ? "A" : "B"); x.Type = "DDR5"; x.FormFactor = "DIMM";
                if (i == 1) { x.Bytes = 32 * GB; x.Manufacturer = "Kingston"; x.PartNumber = "KF560C36-32"; x.Serial = "SAMPLE01"; x.RatedSpeed = 6000; x.RunningSpeed = 4800; x.Ranks = 2; x.DataWidth = 64; x.TotalWidth = 64; x.Millivolts = 1100; }
                m.Modules.Add(x);
            }
            m.Channels = CountChannels(m.Modules);

            GpuInfo g = new GpuInfo();
            g.Name = "AMD Radeon RX 7900 XTX"; g.Vendor = "AMD"; g.VendorId = 0x1002; g.DeviceId = 0x744C; g.DedicatedBytes = 24 * GB; g.SharedBytes = 16 * GB; g.DirectX = "12 Ultimate (feature level 12_2)"; g.DriverVersion = "32.0.21000.1";
            g.Link = Lanes(4, 4, 4, 16);
            GpuTable.Fill(g);
            h.Gpus.Add(g);

            h.Board.Maker = "ASUSTeK COMPUTER INC."; h.Board.Model = "ROG STRIX X670E-E GAMING WIFI"; h.Board.Chipset = "X670E"; h.Board.BiosVersion = "1905"; h.Board.BiosDate = "2024-01-05"; h.Board.FirmwareMode = "UEFI"; h.Board.SecureBoot = "Off"; h.Board.Tpm = "Version 2.0";
            ExpansionSlot s = new ExpansionSlot(); s.Name = "PCIEX16_1"; s.Kind = "PCI Express"; s.Width = "x16"; s.InUse = true; h.Board.Slots.Add(s);

            Drive(h, 0, "Samsung SSD 990 PRO 2TB", 2000398934016, "NVMe", "SSD", 8, "C:", "Windows", 0.95, Lanes(4, 4, 4, 4));
            Drive(h, 1, "WDC WD80EFZX-68UW8N0", 8001563222016, "SATA", "Hard disk, 5,400 rpm", -1, "D:", "Archive", 0.41, null);
            Drive(h, 2, "CT1000MX500SSD1", 1000204886016, "SATA", "SSD", 97, "E:", "Games", 0.6, null);
            for (int i = 3; i < 7; i++) Drive(h, i, "ST16000NM001G-2KK103", 16000900661248, "SATA", "Hard disk, 7,200 rpm", -1, ((char)('F' + i - 3)) + ":", "Pool " + (i - 2), 0.2 * (i - 2), null);

            Screen(h, "LG ULTRAGEAR", 3840, 2160, 60, 144, 600, 340);
            Screen(h, "DELL U2720Q", 1920, 1080, 60, 60, 597, 336);
            return h;
        }

        static CpuCache Cache(int level, string kind, int kb, int ways) { CpuCache c = new CpuCache(); c.Level = level; c.Kind = kind; c.Bytes = kb * 1024L; c.Ways = ways; c.LineSize = 64; return c; }
        static PcieLink Lanes(int gen, int width, int maxGen, int maxWidth) { PcieLink l = new PcieLink(); l.Gen = gen; l.Width = width; l.MaxGen = maxGen; l.MaxWidth = maxWidth; return l; }

        static void Drive(HardwareInfo h, int number, string model, long bytes, string bus, string media, int used, string letter, string label, double full, PcieLink link)
        {
            DiskInfo d = new DiskInfo();
            d.Number = number; d.Model = model; d.Bytes = bytes; d.Bus = bus; d.Media = media; d.UsedPercent = used; d.WindowsHealth = 0; d.Link = link; d.Serial = "SAMPLE" + number;
            VolumeInfo v = new VolumeInfo(); v.Letter = letter; v.Label = label; v.FileSystem = "NTFS"; v.Total = bytes; v.Free = (long)(bytes * (1 - full));
            d.Volumes.Add(v);
            h.Disks.Add(d);
        }

        static void Screen(HardwareInfo h, string name, int width, int height, double hz, int max, int mmWide, int mmHigh)
        {
            DisplayInfo d = new DisplayInfo();
            d.Name = name; d.Width = width; d.Height = height; d.NativeWidth = 3840; d.NativeHeight = 2160; d.RefreshHz = hz; d.MaxRefresh = max; d.WidthMm = mmWide; d.HeightMm = mmHigh; d.Connection = "DisplayPort"; d.BitsPerColor = 10;
            h.Displays.Add(d);
        }
    }
}
