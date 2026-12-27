using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using TuneForge.Core;
using TuneForge.Core.Hardware;

namespace TuneForge.Cli
{
    /// <summary>
    /// Self-tests of the hardware reader: the decoders against hand-made firmware data, the advice and the
    /// change tracking against made-up PCs, and this PC's own readings against independent Windows sources.
    /// </summary>
    static class HardwareTests
    {
        // ------------------------------------------------------------------ helpers that build raw data
        static byte[] Table(params byte[][] records)
        {
            List<byte> b = new List<byte>(new byte[] { 0, 3, 5, 0, 0, 0, 0, 0 });
            foreach (byte[] r in records) b.AddRange(r);
            byte[] all = b.ToArray();
            BitConverter.GetBytes(all.Length - 8).CopyTo(all, 4);
            return all;
        }

        static byte[] Record(int type, int length, Action<byte[]> fill, params string[] strings)
        {
            byte[] fixedPart = new byte[length];
            fixedPart[0] = (byte)type; fixedPart[1] = (byte)length;
            if (fill != null) fill(fixedPart);
            List<byte> b = new List<byte>(fixedPart);
            foreach (string s in strings) { b.AddRange(Encoding.ASCII.GetBytes(s)); b.Add(0); }
            if (strings.Length == 0) b.Add(0);
            b.Add(0);
            return b.ToArray();
        }

        static void Put16(byte[] b, int at, int v) { b[at] = (byte)v; b[at + 1] = (byte)(v >> 8); }

        static byte[] Dimm(int sizeWord, long extendedMb, int type, int rated, int running, params string[] strings)
        {
            return Record(17, 0x5C, delegate(byte[] d)
            {
                Put16(d, 0x08, 72); Put16(d, 0x0A, 64); Put16(d, 0x0C, sizeWord); d[0x0E] = 9; d[0x10] = 1; d[0x11] = 2; d[0x12] = (byte)type;
                Put16(d, 0x15, rated); d[0x17] = 3; d[0x18] = 4; d[0x1A] = 5; d[0x1B] = 2; BitConverter.GetBytes((uint)extendedMb).CopyTo(d, 0x1C);
                Put16(d, 0x20, running); Put16(d, 0x26, 1100);
            }, strings);
        }

        static void Relation(List<byte> b, int relation, byte[] body)
        {
            b.AddRange(BitConverter.GetBytes(relation)); b.AddRange(BitConverter.GetBytes(body.Length + 8)); b.AddRange(body);
        }

        static byte[] CoreBody(int efficiency, ulong mask)
        {
            byte[] d = new byte[40]; d[1] = (byte)efficiency; d[22] = 1; BitConverter.GetBytes(mask).CopyTo(d, 24); return d;
        }

        static byte[] CacheBody(int level, int kind, int kb, ulong mask)
        {
            byte[] d = new byte[48]; d[0] = (byte)level; d[1] = 8; d[2] = 64; BitConverter.GetBytes(kb * 1024).CopyTo(d, 4); BitConverter.GetBytes(kind).CopyTo(d, 8); d[30] = 1; BitConverter.GetBytes(mask).CopyTo(d, 32); return d;
        }

        // ------------------------------------------------------------------ decoders
        public static void Decoders(Action<bool, string> check)
        {
            Smbios s = Smbios.Parse(Table(
                Record(16, 0x17, delegate(byte[] d) { d[5] = 3; BitConverter.GetBytes(0x80000000u).CopyTo(d, 7); Put16(d, 0x0D, 2); BitConverter.GetBytes(256L << 30).CopyTo(d, 0x0F); }),
                Dimm(0x7FFF, 48 * 1024, 0x22, 5600, 4800, "DIMM_A2", "BANK 1", "Unknown", "ABC123", "CMK96GX5"),
                Dimm(0, 0, 2, 0, 0, "DIMM_B2", "BANK 3", "NO DIMM", "NO DIMM", "NO DIMM"),
                Record(127, 4, null)));
            int slots;
            long max = s.MaxMemory(out slots);
            List<MemoryModule> m = s.MemoryModules();
            check(max == 256L << 30 && slots == 2, "firmware table: board maximum above 2 TB-field range is read from the long field (" + (max >> 30) + " GB, " + slots + " slots)");
            check(m.Count == 2 && m[0].Bytes == 48L << 30 && m[0].Type == "DDR5" && m[0].Ecc, "firmware table: a 48 GB DDR5 ECC module (size in the extended field)");
            check(m[0].RatedSpeed == 5600 && m[0].RunningSpeed == 4800 && m[0].PartNumber == "CMK96GX5" && m[0].Manufacturer.Length == 0, "firmware table: speeds, part number, and \"Unknown\" shown as nothing");
            check(m[1].Empty && m[1].PartNumber.Length == 0, "firmware table: an empty slot is an empty slot");
            byte[] cut = Table(Record(1, 0x1B, delegate(byte[] d) { d[4] = 1; }, "Maker"), Dimm(0x4000, 0, 0x1A, 3200, 3200, "A", "B", "C", "D", "E"));
            Array.Resize(ref cut, 40);
            check(Smbios.Parse(cut).Records.Count <= 2 && Smbios.Parse(new byte[3]).Records.Count == 0 && Smbios.Parse(null).Records.Count == 0, "firmware table: damaged or missing data does not crash");
            Random rnd = new Random(7);
            for (int i = 0; i < 400; i++)
            {
                byte[] junk = new byte[rnd.Next(0, 300)]; rnd.NextBytes(junk);
                Smbios.Parse(junk).MemoryModules(); CpuTopology.Parse(junk, junk.Length); DisplayReader.DecodeEdid(junk, new DisplayInfo());
                if (junk.Length >= 36) DiskReader.DecodeDescriptor(junk, junk.Length, new DiskInfo());
            }
            check(true, "random bytes in every decoder: no crash in 400 rounds");
            check(Smbios.Clean("To Be Filled By O.E.M.") == "" && Smbios.Clean("00000000") == "" && Smbios.Clean(" MS-16R8 ") == "MS-16R8", "firmware placeholders are dropped, real names kept");

            int f, model, step;
            CpuId.DecodeSignature(0x906A3, out f, out model, out step);
            check(f == 6 && model == 0x9A && step == 3 && CpuTable.Find("GenuineIntel", f, model, step).CodeName.StartsWith("Alder Lake"), "processor signature 906A3 is Alder Lake");
            CpuId.DecodeSignature(0xA60F12, out f, out model, out step);
            check(f == 25 && model == 0x61 && step == 2 && CpuTable.Find("AuthenticAMD", f, model, step).Architecture.Contains("Zen 4"), "processor signature A60F12 is Zen 4");
            check(CpuTable.Find("GenuineIntel", 6, 0xFE, 0) == null && CpuTable.Find("Other", 6, 0x9A, 0) == null, "an unknown processor gets no code name instead of a guess");
            check(HardwareInfo.ShortCpuName("12th Gen Intel(R) Core(TM) i5-12450H") == "Intel Core i5-12450H" && HardwareInfo.ShortCpuName("AMD Ryzen 9 7950X 16-Core Processor") == "AMD Ryzen 9 7950X" && HardwareInfo.ShortCpuName("Intel(R) Core(TM) i7-8700K CPU @ 3.70GHz") == "Intel Core i7-8700K" && HardwareInfo.ShortCpuName("AMD Ryzen 7 5800H with Radeon Graphics") == "AMD Ryzen 7 5800H", "processor names lose their trademark noise");
            check(HardwareInfo.NarrowCodeName("Alder Lake-H/P/U", "Intel Core i5-12450H") == "Alder Lake-H" && HardwareInfo.NarrowCodeName("Alder Lake-S/HX", "Intel Core i5-12600K") == "Alder Lake-S" && HardwareInfo.NarrowCodeName("Alder Lake-S/HX", "Intel Core i7-12800HX") == "Alder Lake-HX" && HardwareInfo.NarrowCodeName("Coffee Lake", "x") == "Coffee Lake", "the variant comes from the letters in the name");

            List<byte> t = new List<byte>();
            Relation(t, 0, CoreBody(0, 0x10)); Relation(t, 0, CoreBody(0, 0x20)); Relation(t, 0, CoreBody(1, 0x3)); Relation(t, 0, CoreBody(1, 0xC));
            Relation(t, 2, CacheBody(3, 0, 12288, 0x3F)); Relation(t, 2, CacheBody(2, 0, 1280, 0x3)); Relation(t, 2, CacheBody(2, 0, 1280, 0xC)); Relation(t, 2, CacheBody(2, 0, 2048, 0x30));
            CpuTopology top = CpuTopology.Parse(t.ToArray(), t.Count);
            check(top.PerformanceCores == 2 && top.EfficiencyCores == 2 && top.ThreadCount == 6 && top.Cores[0].Performance, "core layout: 2 fast cores with 2 threads each, 2 efficient ones, fast first");
            check(top.CacheText(2, null).StartsWith("2 × 1.25 MB") && top.CacheTotal(3) == 12L << 20, "core layout: caches grouped by size (" + top.CacheText(2, null) + ")");

            byte[] log = new byte[512];
            Put16(log, 1, 314); log[3] = 100; log[4] = 10; log[5] = 105; BitConverter.GetBytes(2000000L).CopyTo(log, 48); BitConverter.GetBytes(8400L).CopyTo(log, 128); BitConverter.GetBytes(3L).CopyTo(log, 160);
            DiskInfo disk = new DiskInfo();
            DiskReader.DecodeNvmeHealth(log, disk);
            check(disk.Temperature == 41 && disk.LifeLeft == 0 && disk.PowerOnHours == 8400 && disk.MediaErrors == 3 && Math.Abs(disk.BytesWritten - 1.024e12) < 1, "NVMe health page: 41 °C, worn past its rating is 0% and not negative, 1.02 TB written");
            byte[] desc = new byte[120];
            BitConverter.GetBytes(40).CopyTo(desc, 16); Encoding.ASCII.GetBytes("TEAM T2532TB  ").CopyTo(desc, 40); BitConverter.GetBytes(70).CopyTo(desc, 20); Encoding.ASCII.GetBytes("SN14546").CopyTo(desc, 70);
            disk.Model = "ST1000LM049-2GH172"; disk.Firmware = "old";
            DiskReader.DecodeDescriptor(desc, desc.Length, disk);
            check(disk.Model == "TEAM T2532TB" && disk.Firmware == "SN14546", "after a drive swap, the drive's own name replaces the one Windows remembers");

            byte[] e = new byte[128];
            e[1] = e[2] = e[3] = e[4] = e[5] = e[6] = 0xFF; e[8] = 0x10; e[9] = 0xAC; e[16] = 8; e[17] = 30; e[20] = 0xA5;
            Put16(e, 54, 14850); e[56] = 0x80; e[57] = 0x18; e[58] = 0x71; e[59] = 0x38; e[60] = 0x2D; e[61] = 0x40; e[66] = 0x58; e[67] = 0x57; e[68] = 0x21;
            DisplayInfo screen = new DisplayInfo();
            check(DisplayReader.DecodeEdid(e, screen) && screen.NativeWidth == 1920 && screen.NativeHeight == 1080 && screen.MaxRefresh == 60 && screen.ModelCode.StartsWith("DEL") && screen.WidthMm == 600 && screen.HeightMm == 343 && screen.Made.EndsWith("2020"), "screen data block: 1920 × 1080 at 60 Hz, 600 × 343 mm, made in 2020");

            check(HardwareInfo.IntelChipset(@"PCI\VEN_8086&DEV_7A84&SUBSYS_1") == "Intel 600 series chipset (controller 7A84)" && HardwareInfo.IntelChipset(@"PCI\VEN_1022&DEV_790E") == null, "chipset family from the controller number, nothing when unknown");
            check(HardwareInfo.DriveSize(2048408248320) == "2 TB" && HardwareInfo.DriveSize(1024209543168) == "1 TB" && HardwareInfo.DriveSize(512110190592) == "512 GB" && HardwareInfo.DriveSize(8001563222016) == "8 TB", "drive sizes as printed on the box");

            Dictionary<string, double> engines = new Dictionary<string, double>();
            engines["pid_1_luid_0x00000000_0x0000abcd_phys_0_eng_0_engtype_3D"] = 20; engines["pid_2_luid_0x00000000_0x0000abcd_phys_0_eng_0_engtype_3D"] = 25;
            engines["pid_1_luid_0x00000000_0x0000abcd_phys_0_eng_5_engtype_Copy"] = 30; engines["pid_1_luid_0x00000000_0x00001111_phys_0_eng_0_engtype_3D"] = 99;
            check(HardwareSensors.BusiestEngine(engines, "luid_0x00000000_0x0000abcd") == 45, "graphics load is the busiest engine of that card, all programs added up");
        }

        // ------------------------------------------------------------------ advice, texts and change tracking
        static bool Has(List<HwAdvice> l, string words) { return l.Exists(delegate(HwAdvice a) { return a.Title.IndexOf(words, StringComparison.OrdinalIgnoreCase) >= 0; }); }

        public static void AdviceAndHistory(string sandbox, Action<bool, string> check)
        {
            HardwareInfo h = HardwareInfo.Sample();
            List<HwAdvice> a = h.Advice();
            check(h.Memory.Channels == 1 && Has(a, "single channel") && Has(a, "below its rated speed"), "one module in four slots: single channel and slow memory are pointed out");
            check(Has(a, "fewer lanes") && Has(a, "could run faster") && Has(a, "native resolution") && Has(a, "near its rated write life") && Has(a, "almost full") && Has(a, "Virtualization is off") && Has(a, "Secure Boot is off"), "narrow graphics slot, 60 Hz on a 144 Hz screen, worn and full drives, virtualization, Secure Boot");
            check(a[0].Level != HealthStatus.Info, "what holds the PC back comes before what is merely nice to know");
            string text = h.Summary() + h.FullText(false);
            check(text.IndexOf("SAMPLE0", StringComparison.Ordinal) < 0 && text.IndexOf("SAMPLE-SERIAL", StringComparison.Ordinal) < 0 && h.FullText(true).Contains("SAMPLE-SERIAL"), "summary and report leave serial numbers out unless asked");

            HardwareHistory.FileOverride = Path.Combine(sandbox, "hardware.json");
            try
            {
                check(HardwareHistory.Update(h).Changes.Count == 0, "the first look records the parts and reports no change");
                check(HardwareHistory.Update(HardwareInfo.Sample()).Changes.Count == 0, "the same PC again: still no change");

                HardwareInfo up = HardwareInfo.Sample();
                MemoryModule second = up.Memory.Modules[3], first = up.Memory.Modules[1];
                second.Bytes = first.Bytes; second.PartNumber = first.PartNumber; second.Manufacturer = first.Manufacturer; second.Serial = "SAMPLE02"; second.RunningSpeed = second.RatedSpeed = 6000;
                up.Memory.Channels = HardwareInfo.CountChannels(up.Memory.Modules); up.Memory.Installed *= 2;
                up.Disks[0].Model = "Samsung SSD 9100 PRO 4TB"; up.Disks[0].Bytes = 4000787030016;
                up.Board.BiosVersion = "3205";
                HardwareHistory after = HardwareHistory.Update(up);
                check(after.Changes.Count == 3 && after.Changes.Exists(delegate(HwChange c) { return c.Title == "Memory added" && c.Before.Length == 0 && c.After.StartsWith("32 GB DDR5 Kingston"); }), "after an upgrade: the added memory module is listed");
                check(after.Changes.Exists(delegate(HwChange c) { return c.Title == "Drive replaced" && c.Before.Contains("990 PRO") && c.After.Contains("9100 PRO"); }) && after.Changes.Exists(delegate(HwChange c) { return c.Kind == "BIOS"; }), "after an upgrade: the replaced drive and the new BIOS are listed");
                check(up.Memory.Channels == 2 && !Has(up.Advice(), "single channel"), "after an upgrade: the single-channel advice is gone");

                HardwareInfo blind = HardwareInfo.Sample();
                blind.Disks.Clear(); blind.Gpus.Clear();
                int before = after.Changes.Count;
                HardwareHistory b = HardwareHistory.Update(blind);
                check(!b.Changes.Exists(delegate(HwChange c) { return c.Kind == "Graphics" || c.Kind == "Drive" && c.After.Length == 0; }) && b.Parts.Exists(delegate(HwPart p) { return p.Kind == "Drive"; }), "parts that could not be read are not reported as removed");
                string saved = File.ReadAllText(HardwareHistory.FileOverride);
                check(!saved.Contains("SAMPLE01") && !saved.Contains("SAMPLE02"), "serial numbers are not stored in the record");
                DateTime when = b.Changes[0].When;
                check(Math.Abs((HardwareHistory.Load().Changes[0].When - when).TotalSeconds) < 1, "dates survive saving and loading in local time");
                File.WriteAllText(HardwareHistory.FileOverride, "{ not json");
                check(HardwareHistory.Update(h).Changes.Count == 0 && HardwareHistory.Load().Parts.Count > 0, "a damaged record is replaced by a new one");
            }
            finally { HardwareHistory.FileOverride = null; }
        }

        public static void Speed(Action<bool, string> check)
        {
            List<SpeedResult> l = new List<SpeedResult>();
            foreach (bool battery in new bool[] { true, false, true }) { SpeedResult r = new SpeedResult(); r.OnBattery = battery; r.Single = 1 + l.Count; l.Add(r); }
            check(SpeedTest.Comparable(l) == l[2], "a speed test on battery is compared with the last one on battery");
            l.RemoveAt(2);
            check(SpeedTest.Comparable(l) == null, "nothing is compared when the power source differs");

            double scale; int low, top;
            CoreClock.Work(2591, 3466, 2000, 220, out scale, out low, out top);
            check(scale == 0.75 && low == 1500 && top == 3300, "E-core clocks: Windows' figure is corrected, base 1.5 and top 3.3 GHz");
            CoreClock.Work(2700, 3466, 2000, 220, out scale, out low, out top);
            check(scale == 0 && top == 0, "E-core clocks: a disturbed measurement is refused");
            CoreClock.Work(2591, 3466, 0, 0, out scale, out low, out top);
            check(scale > 0.74 && scale < 0.76 && low == 0 && top == 0, "E-core clocks: without Windows' record only the correction is used");
            CoreClock.Work(3300, 3310, 1500, 220, out scale, out low, out top);
            check(scale == 1 && low == 1500 && top == 3300, "E-core clocks: a Windows that gets it right is left alone");

            check(!CoreClock.Agreed(new List<double> { 0.8 }) && !CoreClock.Agreed(new List<double> { 0.8, 0.75 }) && !CoreClock.Agreed(new List<double> { 0.8, 0.75, 0.75 }) && CoreClock.Agreed(new List<double> { 0.8, 0.75, 0.75, 0.75 }) && CoreClock.Agreed(new List<double> { 0.75, 0.75 }), "E-core clocks: one odd measurement is outvoted");

            CpuInfo cpu = new CpuInfo(); cpu.BaseMhz = 2000; cpu.MaxMhz = 4400;
            SpeedResult now = new SpeedResult(), old = new SpeedResult(); now.Share = 0.97; now.HeldMhz = 3270; now.SingleMhz = 4300; old.HeldMhz = 3270;
            check(SpeedTest.Explain(now, old, cpu) == null, "a clean speed test gets no excuse");
            now.SingleMhz = 2300; check(SpeedTest.Explain(now, old, cpu).Title.StartsWith("One core did not"), "one core far below its top clock is pointed out");
            now.HeldMhz = 2500; check(SpeedTest.Explain(now, old, cpu).Title.StartsWith("The cores ran slower"), "slower clocks than last time are pointed out");
            now.HeldMhz = 1500; check(SpeedTest.Explain(now, old, cpu).Title.StartsWith("The processor was held back"), "clocks below the base clock are pointed out");
            now.Share = 0.7; check(SpeedTest.Explain(now, old, cpu).Text.Contains("30%"), "busy programs are named before clocks, with their share");
            now.OnBattery = true; check(SpeedTest.Explain(now, old, cpu).Title.Contains("battery"), "running on battery comes first");

            StabilityResult good = StabilityTest.Run(4, null, CancellationToken.None), bad = StabilityTest.Run(2, null, CancellationToken.None, true);
            check(good.Errors == 0 && good.Checks > 50 && !good.Stopped && good.LateMhz > 200, "stability test: " + good.Checks + " calculations on every core, none wrong");
            check(bad.Checks > 0 && bad.Errors == bad.Checks && StabilityTest.Explain(bad, cpu).Level == HealthStatus.Critical, "stability test: a wrong answer is always noticed (" + bad.Errors + " of " + bad.Checks + ")");
            CancellationTokenSource cut = new CancellationTokenSource(1200);
            StabilityResult ended = StabilityTest.Run(60, null, cut.Token);
            check(ended.Stopped && ended.Seconds < 6 && StabilityTest.Explain(ended, cpu).Title.StartsWith("Stopped after"), "stability test: stops when asked");
            StabilityResult hot = new StabilityResult(); hot.Seconds = 60; hot.EarlyMhz = 4000; hot.LateMhz = 3000;
            check(StabilityTest.Explain(hot, cpu).Title.Contains("slowed down"), "stability test: slowing down with heat is reported");
            hot.LateMhz = 1500; check(StabilityTest.Explain(hot, cpu).Level == HealthStatus.Warning, "stability test: falling below the base clock is a warning");

            CpuTopology mixed = new CpuTopology();
            for (int i = 0; i < 3; i++) { CpuCore c = new CpuCore(); c.Performance = i < 2; c.Threads.Add(i); mixed.Cores.Add(c); }
            check(SpeedTest.FastCores(mixed) == 3 && SpeedTest.FastCores(HardwareInfo.Sample().Cpu.Topology) == 0, "the one-core test stays on the fast cores, and is left alone when all are alike");
        }

        // ------------------------------------------------------------------ memory timings from a CPU-Z report
        const string Ruler = "\n-------------------------------------------------------------------------\n\n";

        /// <summary>A report in CPU-Z's layout for the made-up PC: one module with an XMP and an EXPO profile.</summary>
        static string CpuzReport(HardwareInfo pc, string part, string xmp)
        {
            MemoryModule m = pc.Memory.Modules.Find(delegate(MemoryModule x) { return !x.Empty; });
            long mb = m.Bytes / 1048576;
            return "CPU-Z TXT Report" + Ruler + "Processors Information" + Ruler + "\tSpecification\t\t" + pc.Cpu.Specification + "\n\n"
                + "Chipset" + Ruler + "Memory Type\t\t\tDDR5\nMemory Size\t\t\t" + mb / 1024 + " GBytes\nMemory Frequency\t\t2400.0 MHz (1:24)\nCAS# latency (CL)\t\t40.0\nRAS# to CAS# delay (tRCD)\t39\nRAS# Precharge (tRP)\t\t39\nCycle Time (tRAS)\t\t77\nBank Cycle Time (tRC)\t\t116\nRow Refresh Cycle Time (tRFC)\t708\nCommand Rate (CR)\t\t2T\n\n"
                + "Memory SPD" + Ruler + "DIMM #\t\t\t\t1\n\tMemory type\t\tDDR5\n\tSDRAM Manufacturer (ID)\tSK Hynix (AD00)\n\tSize\t\t\t" + mb + " MBytes\n\tPart number\t\t" + part + "  \n\tSerial number\t\tSAMPLE-SERIAL\n\tManufacturing date\tWeek 07/Year 24\n"
                + "JEDEC timings table\t\tCL-tRCD-tRP-tRAS-tRC @ frequency\n\tJEDEC #1\t\t22.0-22-22-45-67 @ 1375 MHz\n\tJEDEC #2\t\t40.0-39-39-77-116 @ 2400 MHz\n" + xmp + "\nDIMM #\t\t\t\t1\nSPD registers\t\n\t00\t23 11 0C 03\n\nMonitoring" + Ruler + "\tJEDEC #9\t\t1.0-1-1-1-1 @ 9999 MHz\n";
        }

        const string Xmp = "XMP timings table\t\tCL-tRCD-tRP-tRAS-tRC-CR @ frequency (voltage)\n\tXMP #1\t\t\t30.0-38-38-96-134-n.a @ 3000 MHz (1.350 Volts)\n\tEXPO #1\t\t\t36.0-38-38-96-134 @ 2800 MHz (1.250 Volts)\n";

        static string Refusal(string report, HardwareInfo pc)
        {
            try { MemoryTimings.Parse(report, pc); return ""; }
            catch (InvalidDataException ex) { return ex.Message; }
        }

        public static void Timings(string sandbox, Action<bool, string> check)
        {
            HardwareInfo pc = HardwareInfo.Sample();
            MemoryModule only = pc.Memory.Modules.Find(delegate(MemoryModule x) { return !x.Empty; });
            string good = CpuzReport(pc, only.PartNumber, Xmp);
            MemoryTimings t = MemoryTimings.Parse(good.Replace("\n", "\r\n"), pc);
            check(t.Cl == 40 && t.Trcd == 39 && t.Trp == 39 && t.Tras == 77 && t.Trc == 116 && t.Trfc == 708 && t.CommandRate == "2T" && Math.Abs(t.DelayNs - 16.67) < 0.01, "CPU-Z report: the timings in use are read");
            check(t.Modules.Count == 1 && t.Modules[0].Profiles.Count == 4 && t.Modules[0].ChipMaker == "SK Hynix" && t.Modules[0].Made == "Week 7 of 2024", "CPU-Z report: module details, and nothing from outside its memory section");
            MemoryProfile x1 = t.FastestExtra;
            check(x1 != null && x1.Kind == "XMP" && x1.Speed == 6000 && x1.Timings == "30-38-38-96-134" && x1.Volts == 1.35, "CPU-Z report: XMP and EXPO profiles with their voltage");

            pc.UseTimings(t);
            string sheet = pc.FullText(true);
            check(sheet.Contains("CAS latency (CL)") && sheet.Contains("30-38-38-96-134 at 1.35 V") && !pc.FullText(false).Contains("SAMPLE-SERIAL"), "imported timings appear in the sheet and the report");
            check(Has(pc.Advice(), "faster memory profile is not in use") == (pc.Memory.Speed < 5800) && !(Has(pc.Advice(), "faster memory profile") && Has(pc.Advice(), "below its rated speed")), "an unused XMP profile is pointed out, once");

            check(Refusal("<html><title>CPU-Z report</title>", pc).Contains("not a text report") && Refusal("", pc).Length > 0 && Refusal(null, pc).Length > 0, "a file that is not a CPU-Z report is refused");
            check(Refusal(CpuzReport(pc, "OTHER-KIT-9999", Xmp), pc).Contains("does not have"), "a report about other memory is refused");
            check(Refusal(good.Replace(pc.Cpu.Specification, "Some Other CPU 9000"), pc).Contains("another processor"), "a report from another PC is refused");
            check(Refusal("CPU-Z TXT Report\n\nMemory SPD" + Ruler, pc).Contains("no memory timings"), "a report without timings says how to get them");

            HardwareHistory.FileOverride = Path.Combine(sandbox, "timings.json");
            try
            {
                HardwareHistory.Update(pc);
                HardwareHistory.SetTimings(t);
                string saved = File.ReadAllText(HardwareHistory.FileOverride);
                HardwareHistory.Update(HardwareInfo.Sample());
                HardwareInfo again = HardwareInfo.Sample(); again.UseTimings(HardwareHistory.Load().Timings);
                check(again.Memory.Timings != null && again.Memory.Timings.Cl == 40 && !saved.Contains("SAMPLE-SERIAL"), "imported timings are remembered, without the serial number");
                HardwareInfo up = HardwareInfo.Sample();
                up.Memory.Modules.Find(delegate(MemoryModule x) { return !x.Empty; }).Serial = "NEW-MODULE";
                up.UseTimings(HardwareHistory.Load().Timings);
                check(up.Memory.Timings == null && up.Memory.TimingsOutdated && !up.FullText(true).Contains("CAS latency"), "after a memory swap the old timings are hidden, not shown for the new module");
                HardwareInfo bios = HardwareInfo.Sample(); bios.Board.BiosVersion = "9999"; bios.UseTimings(t);
                check(bios.Memory.TimingsOutdated, "a BIOS update hides them too");
                check(HardwareHistory.SetTimings(null).Timings == null && HardwareHistory.Load().Timings == null && HardwareHistory.Load().Parts.Count > 0, "removing them leaves the rest of the record alone");
                HardwareHistory bad = HardwareHistory.FromJson("{\"Parts\":[],\"Changes\":[],\"Timings\":{\"For\":\"x\",\"Modules\":[null,{\"Profiles\":[null]}]}}");
                check(bad != null && bad.Timings != null && bad.Timings.Modules.Count == 1 && bad.Timings.Modules[0].Profiles.Count == 0, "a damaged copy is repaired or dropped");
            }
            finally { HardwareHistory.FileOverride = null; }

            Random r = new Random(7); int odd = 0;
            for (int i = 0; i < 400; i++)
            {
                StringBuilder sb = new StringBuilder(good);
                for (int k = 0; k < 40; k++) { int at = 20 + r.Next(sb.Length - 20); if (r.Next(2) == 0) sb[at] = (char)r.Next(1, 256); else sb.Remove(at, Math.Min(r.Next(1, 30), sb.Length - at)); }
                try { pc.UseTimings(MemoryTimings.Parse(sb.ToString(), pc)); pc.FullText(false); pc.Advice(); }
                catch (InvalidDataException) { }
                catch { odd++; }
            }
            check(odd == 0, "400 damaged reports: each is read or refused, none crashes");
        }

        // ------------------------------------------------------------------ graphics card sheet
        public static void GraphicsSheet(Action<bool, string> check)
        {
            GpuInfo g = new GpuInfo();
            g.Name = "Test card"; g.VendorId = 0x10DE; g.BaseMhz = 1140; g.BoostMhz = 1605; g.MaxCoreMhz = 3105; g.MemoryType = "GDDR6"; g.PowerLimitWatts = 45; g.DefaultPowerWatts = 35;
            Dictionary<string, string> f = Lines(g);
            check(f["Base clock"] == "1,140 MHz" && f["Boost clock"] == "1,605 MHz" && f["Highest clock"] == "3,105 MHz", "a card's base, boost and highest clocks are told apart");
            check(f["Power limit"] == "45 W now, 35 W by default" && f["Memory type"] == "GDDR6", "a raised power limit shows the default next to it");
            g.DefaultPowerWatts = 45; g.BaseMhz = 0; g.MemoryType = "";
            f = Lines(g);
            check(f["Power limit"] == "45 W" && !f.ContainsKey("Base clock") && !f.ContainsKey("Memory type"), "values a card does not report are left out, not shown as zero");
        }

        static Dictionary<string, string> Lines(GpuInfo g)
        {
            Dictionary<string, string> d = new Dictionary<string, string>();
            foreach (HwSection s in new HardwareInfo().GraphicsSections(g)) foreach (HwField x in s.Fields) d[x.Label] = x.Value;
            return d;
        }

        // ------------------------------------------------------------------ this PC
        public static void Live(Action<bool, string> check)
        {
            HardwareInfo h = HardwareInfo.Read();
            check(h.Failed.Count == 0, "every part of this PC's hardware reads" + (h.Failed.Count > 0 ? " (not: " + string.Join(", ", h.Failed.ToArray()) + ")" : ""));
            int cores = 0, threads = 0;
            foreach (Dictionary<string, object> r in Wmi.TryQuery(@"root\cimv2", "SELECT NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor")) { cores += (int)Wmi.Long(r, "NumberOfCores"); threads += (int)Wmi.Long(r, "NumberOfLogicalProcessors"); }
            check(cores == h.Cpu.Topology.Cores.Count && threads == h.Cpu.Topology.ThreadCount, "core layout agrees with Windows' own count (" + cores + " cores, " + threads + " threads)");
            long wmi = 0;
            foreach (Dictionary<string, object> r in Wmi.TryQuery(@"root\cimv2", "SELECT Capacity FROM Win32_PhysicalMemory")) wmi += Wmi.Long(r, "Capacity");
            check(wmi == 0 || wmi == h.Memory.Installed, "installed memory agrees with Windows (" + HardwareInfo.MemorySize(h.Memory.Installed) + ")");
            check(h.Memory.Usable <= h.Memory.Installed && h.Memory.Usable > h.Memory.Installed * 0.7, "usable memory is a little less than installed");
            bool realCard = Wmi.TryQuery(@"root\cimv2", "SELECT PNPDeviceID FROM Win32_VideoController").Exists(delegate(Dictionary<string, object> r) { return Wmi.Str(r, "PNPDeviceID").StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase); });
            check(h.Disks.Count > 0 && (h.Gpus.Count > 0 || !realCard), Fmt.Count(h.Disks.Count, "drive") + " and " + Fmt.Count(h.Gpus.Count, "graphics card") + " found");
            foreach (Dictionary<string, object> r in Wmi.TryQuery(@"root\Microsoft\Windows\Storage", "SELECT DeviceId, FriendlyName FROM MSFT_PhysicalDisk"))
            {
                DiskInfo d = h.Disks.Find(delegate(DiskInfo x) { return x.Number.ToString() == Wmi.Str(r, "DeviceId"); });
                if (d != null) check(string.Equals(d.Model.Replace(" ", ""), Wmi.Str(r, "FriendlyName").Replace(" ", ""), StringComparison.OrdinalIgnoreCase), "drive " + d.Number + " has the name its current firmware reports (" + d.Model + ")");
            }
            using (HardwareSensors s = new HardwareSensors(h))
            {
                Thread.Sleep(700);
                SensorSample x = s.Read(false);
                check(x.ThreadLoad.Count == threads && x.CpuLoad >= 0 && x.CpuLoad <= 100, "live load for all " + threads + " threads");
                check(x.CpuMhz > 200 && x.CpuMhz < 8000, "live clock is plausible (" + x.CpuMhz.ToString("0") + " MHz)");
                foreach (bool fast in new bool[] { true, false })
                {
                    CpuCore core = h.Cpu.Topology.Cores.Find(delegate(CpuCore c) { return c.Performance == fast && c.Threads[0] < 64; });
                    if (core == null || !CpuId.Available) continue;
                    double windows = 0, real = 0, off = 1;
                    for (int i = 0; i < 4 && off > 0.03; i++) { real = CoreClock.Measure(core.Threads[0], out windows); if (real > 0) off = Math.Abs(windows * CoreClock.Scale(core.Threads[0]) / real - 1); }
                    check(off <= 0.03, "the shown clock of " + (fast ? "a P" : "an E") + "-core matches its counted clock (" + real.ToString("0") + " MHz, Windows says " + windows.ToString("0") + ")");
                }
            }
        }
    }
}
