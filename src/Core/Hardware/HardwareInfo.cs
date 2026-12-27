using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace TuneForge.Core.Hardware
{
    /// <summary>One line of a specification: a label and its value.</summary>
    public class HwField
    {
        public string Label, Value;
        public string Help;                     // what the term means, for people who do not live in data sheets
        public bool Private;                    // serial numbers: hidden on screen until asked for, never in a copied summary
    }

    public class HwSection
    {
        public string Title;
        public List<HwField> Fields = new List<HwField>();
        public HwSection(string title) { Title = title; }

        /// <summary>Adds a line unless the value is unknown. Nothing is ever shown as a guess or an empty row.</summary>
        public HwSection Add(string label, string value, string help = null, bool isPrivate = false)
        {
            if (string.IsNullOrWhiteSpace(value)) return this;
            HwField f = new HwField();
            f.Label = label; f.Value = value.Trim(); f.Help = help; f.Private = isPrivate;
            Fields.Add(f);
            return this;
        }
    }

    /// <summary>Something about the hardware worth acting on, or worth knowing before buying an upgrade.</summary>
    public class HwAdvice
    {
        public string Area;                     // the tab it belongs to
        public HealthStatus Level;              // Ok = good as it is, Info = nice to know, Warning = something is held back
        public string Title, Text;
    }

    public class CpuInfo
    {
        public string Name = "", Specification = "", Vendor = "", Socket = "", Microcode = "", BasePower = "";
        public int Family, Model, Stepping, BaseMhz, MaxMhz, BusMhz;
        public int EfficiencyBaseMhz, EfficiencyMaxMhz;     // 0 = all cores alike, or not known
        public uint Signature;
        public CpuGeneration Generation;
        public CpuTopology Topology = new CpuTopology();
        public List<string> Instructions = new List<string>();
        public bool? Virtualization;
        public bool HypervisorRunning;
    }

    public class BoardInfo
    {
        public string Maker = "", Model = "", Revision = "", Serial = "", Chipset = "", HostBridge = "", BiosMaker = "", BiosVersion = "", BiosDate = "", BiosRelease = "", EcVersion = "", SmbiosVersion = "", FirmwareMode = "", SecureBoot = "", Tpm = "";
        public List<ExpansionSlot> Slots = new List<ExpansionSlot>();
    }

    public class MachineInfo
    {
        public string Maker = "", Model = "", Family = "", Sku = "", Serial = "", Chassis = "", Windows = "", ComputerName = "";
        public bool Portable;
        public string Title
        {
            get
            {
                string m = HardwareInfo.ShortMaker(Maker);
                if (Model.Length == 0) return m;
                return Model.StartsWith(m, StringComparison.OrdinalIgnoreCase) ? Model : (m + " " + Model).Trim();
            }
        }
    }

    public class MemoryInfo
    {
        public List<MemoryModule> Modules = new List<MemoryModule>();
        public long Installed, Usable, BoardMaximum;
        public int Slots, Channels;
        public string Type = "";
        public MemoryTimings Timings;       // from a CPU-Z report the user imported; null when there is none for this memory
        public bool TimingsOutdated;        // there is one, but the memory or BIOS changed after it
        public int Speed { get { int s = 0; foreach (MemoryModule m in Modules) if (!m.Empty && m.RunningSpeed > 0) s = s == 0 ? m.RunningSpeed : Math.Min(s, m.RunningSpeed); return s; } }
        public int Used { get { return Modules.FindAll(delegate(MemoryModule m) { return !m.Empty; }).Count; } }
        public bool Soldered { get { return Used > 0 && Modules.TrueForAll(delegate(MemoryModule m) { return m.Empty || m.Soldered; }); } }
    }

    public class DeviceName { public string Kind, Name, Detail; }

    /// <summary>Everything TuneForge knows about this PC's hardware, read in one go. Read-only; no driver, no administrator rights.</summary>
    public partial class HardwareInfo
    {
        public MachineInfo Machine = new MachineInfo();
        public CpuInfo Cpu = new CpuInfo();
        public BoardInfo Board = new BoardInfo();
        public MemoryInfo Memory = new MemoryInfo();
        public List<GpuInfo> Gpus = new List<GpuInfo>();
        public List<DiskInfo> Disks = new List<DiskInfo>();
        public List<DisplayInfo> Displays = new List<DisplayInfo>();
        public List<BatteryInfo> Batteries = new List<BatteryInfo>();
        public List<DeviceName> Devices = new List<DeviceName>();
        public DateTime ReadAt;
        /// <summary>Parts that could not be read, by name. Empty when all went well.</summary>
        public List<string> Failed = new List<string>();

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static HardwareInfo Read()
        {
            HardwareInfo h = new HardwareInfo();
            h.ReadAt = DateTime.Now;
            Smbios sm;
            try { sm = Smbios.Read(); } catch { sm = new Smbios(); }
            // Independent parts are read side by side; one that fails leaves only its own section empty.
            Task.WaitAll(new Task[]
            {
                h.Part("Processor", delegate { h.Cpu = ReadCpu(sm); }),
                h.Part("Machine", delegate { h.Machine = ReadMachine(sm); }),
                h.Part("Memory", delegate { h.Memory = ReadMemory(sm); }),
                h.Part("Graphics", delegate { h.Gpus = GpuReader.Read(); }),
                h.Part("Storage", delegate { h.Disks = DiskReader.Read(); }),
                h.Part("Displays", delegate { h.Displays = DisplayReader.Read(); }),
                h.Part("Battery", delegate { h.Batteries = BatteryReader.Read(); }),
                h.Part("Motherboard", delegate { h.ReadBoardAndDevices(sm); })
            });
            h.UseTimings(HardwareHistory.Load().Timings);
            return h;
        }

        /// <summary>Shows imported timings only while the memory they were read from is still there, set up the same way.</summary>
        public void UseTimings(MemoryTimings t)
        {
            bool fits = t != null && t.For == MemoryTimings.FingerOf(this);
            Memory.Timings = fits ? t : null;
            Memory.TimingsOutdated = t != null && !fits;
        }

        Task Part(string name, Action work)
        {
            return Task.Run(delegate
            {
                try { work(); }
                catch { lock (Failed) Failed.Add(name); }
            });
        }

        // ------------------------------------------------------------------ machine
        public static string ShortMaker(string maker)
        {
            string m = (maker ?? "").Trim();
            if (m.StartsWith("Micro-Star", StringComparison.OrdinalIgnoreCase)) return "MSI";
            if (m.StartsWith("ASUSTeK", StringComparison.OrdinalIgnoreCase)) return "ASUS";
            if (m.StartsWith("Hewlett", StringComparison.OrdinalIgnoreCase)) return "HP";
            if (m.StartsWith("Gigabyte", StringComparison.OrdinalIgnoreCase)) return "Gigabyte";
            return Regex.Replace(m, @"[,\s]+(Inc\.?|Corp\.?|Corporation|Ltd\.?|Co\.?|LLC\.?|International|GmbH|Computer|Technology)(?=[,\s.]|$)", "", RegexOptions.IgnoreCase).Trim(' ', ',', '.');
        }

        static MachineInfo ReadMachine(Smbios sm)
        {
            MachineInfo m = new MachineInfo();
            SmbiosRecord sys = sm.First(1), box = sm.First(3);
            if (sys != null) { m.Maker = sys.Str(4); m.Model = sys.Str(5); m.Serial = sys.Str(7); m.Sku = sys.Str(0x19); m.Family = sys.Str(0x1A); }
            if (box != null) m.Chassis = Smbios.Chassis(box.Byte(5), out m.Portable);
            if (m.Model.Length == 0)
            {
                // Self-built desktops: the board is the best name there is.
                SmbiosRecord board = sm.First(2);
                if (board != null) { m.Maker = board.Str(4); m.Model = board.Str(5); }
            }
            SystemSummary s = SystemInfo.Get();
            if (m.Model.Length == 0) { m.Maker = s.Manufacturer; m.Model = s.Model; }
            m.Windows = (s.OsName + " " + s.OsBuild).Trim();
            m.ComputerName = Environment.MachineName;
            return m;
        }

        // ------------------------------------------------------------------ processor
        [DllImport("kernel32.dll")]
        static extern bool IsProcessorFeaturePresent(uint feature);

        /// <summary>"12th Gen Intel(R) Core(TM) i5-12450H" becomes "Intel Core i5-12450H".</summary>
        public static string ShortCpuName(string raw)
        {
            string n = Regex.Replace(raw ?? "", @"\((R|TM|C)\)", "", RegexOptions.IgnoreCase);
            n = Regex.Replace(n, @"^\d+(st|nd|rd|th) Gen\s+", "", RegexOptions.IgnoreCase);
            n = Regex.Replace(n, @"\s*(CPU\s*)?@.*$|\s+CPU$|\s+Processor$|\s+with Radeon.*$|\s+w/ Radeon.*$|\s+\d+-Core$", "", RegexOptions.IgnoreCase);
            n = Regex.Replace(n, @"\s+\d+-Core\s+Processor$", "", RegexOptions.IgnoreCase);
            n = Regex.Replace(n, @"\s+\d+-Core$", "", RegexOptions.IgnoreCase);
            return Regex.Replace(n, @"\s+", " ").Trim();
        }

        /// <summary>
        /// The maker's base power for processor families where the last letters settle it (12th to 14th
        /// generation Intel Core). For anything else nothing is shown: the chip does not say it itself.
        /// </summary>
        public static string BasePowerOf(string name)
        {
            Match m = Regex.Match(name ?? "", @"\bi[3579]-(12|13|14)\d{3}(HX|H|P|KF|KS|K|T)\b");
            if (!m.Success) return "";
            switch (m.Groups[2].Value)
            {
                case "HX": return "55 W"; case "H": return "45 W"; case "P": return "28 W"; case "K": case "KF": return "125 W"; case "KS": return "150 W"; case "T": return "35 W";
            }
            return "";
        }

        /// <summary>One signature can cover several variants ("Alder Lake-H/P/U"); the letters in the name say which one this is.</summary>
        public static string NarrowCodeName(string code, string name)
        {
            Match c = Regex.Match(code ?? "", @"^(.*)-([A-Z]+(?:/[A-Z]+)+)$"), n = Regex.Match(name ?? "", @"\d{3,}(HX|HK|HS|H|P|U|KS|KF|K|F|T|S)?\b");
            if (!c.Success || !n.Success) return code;
            List<string> variants = new List<string>(c.Groups[2].Value.Split('/'));
            string v = n.Groups[1].Value;
            if (v == "HK") v = "H";
            if (!variants.Contains(v) && variants.Contains("S") && v != "H" && v != "P" && v != "U") v = "S";      // desktop chips: K, KF, F, T or no letter
            return variants.Contains(v) ? c.Groups[1].Value + "-" + v : code;
        }

        static CpuInfo ReadCpu(Smbios sm)
        {
            CpuInfo c = new CpuInfo();
            c.Topology = CpuTopology.Read();
            string id = "";
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
            {
                if (k != null)
                {
                    c.Specification = Convert.ToString(k.GetValue("ProcessorNameString", "")).Trim();
                    c.Vendor = Convert.ToString(k.GetValue("VendorIdentifier", "")).Trim();
                    id = Convert.ToString(k.GetValue("Identifier", ""));
                    byte[] rev = k.GetValue("Update Revision") as byte[];
                    // Newer Windows stores the revision in the first four bytes, older in the last four.
                    if (rev != null && rev.Length >= 4)
                    {
                        uint v = BitConverter.ToUInt32(rev, 0);
                        if (v == 0 && rev.Length >= 8) v = BitConverter.ToUInt32(rev, 4);
                        if (v != 0) c.Microcode = "0x" + v.ToString("X");
                    }
                }
            }
            if (CpuId.Available)
            {
                string brand = CpuId.Brand();
                if (brand.Length > 0) c.Specification = brand;
                c.Vendor = CpuId.Vendor();
                c.Signature = CpuId.Query(1).Eax;
                CpuId.DecodeSignature(c.Signature, out c.Family, out c.Model, out c.Stepping);
                c.Instructions = CpuId.Instructions();
                if (CpuId.Query(0).Eax >= 0x16)
                {
                    CpuidRegs f = CpuId.Query(0x16);
                    c.BaseMhz = (int)(f.Eax & 0xFFFF); c.MaxMhz = (int)(f.Ebx & 0xFFFF); c.BusMhz = (int)(f.Ecx & 0xFFFF);
                }
            }
            else
            {
                Match m = Regex.Match(id, @"Family (\d+) Model (\d+) Stepping (\d+)");
                if (m.Success) { c.Family = int.Parse(m.Groups[1].Value); c.Model = int.Parse(m.Groups[2].Value); c.Stepping = int.Parse(m.Groups[3].Value); }
            }
            c.Name = ShortCpuName(c.Specification);
            c.BasePower = BasePowerOf(c.Name);
            c.Generation = CpuTable.Find(c.Vendor, c.Family, c.Model, c.Stepping);
            if (c.Generation != null) c.Generation.CodeName = NarrowCodeName(c.Generation.CodeName, c.Name);
            SmbiosRecord p = sm.First(4);
            if (p != null)
            {
                c.Socket = Smbios.ProcessorSocket(p.Byte(0x19));
                if (c.MaxMhz == 0) c.MaxMhz = Math.Max(0, p.Word(0x14));
                if (c.BusMhz == 0 && p.Word(0x12) > 0 && p.Word(0x12) < 1000) c.BusMhz = p.Word(0x12);
            }
            foreach (Dictionary<string, object> r in Wmi.TryQuery(@"root\cimv2", "SELECT HypervisorPresent FROM Win32_ComputerSystem"))
                c.HypervisorRunning = Wmi.Str(r, "HypervisorPresent") == "True";
            // While Windows' own hypervisor runs it reports the feature as taken, so that case counts as on.
            c.Virtualization = c.HypervisorRunning || IsProcessorFeaturePresent(21);
            if (c.BaseMhz == 0)
                foreach (Dictionary<string, object> r in Wmi.TryQuery(@"root\cimv2", "SELECT MaxClockSpeed FROM Win32_Processor")) c.BaseMhz = (int)Wmi.Long(r, "MaxClockSpeed");
            CoreClock.Calibrate(c);
            return c;
        }

        // ------------------------------------------------------------------ memory
        [DllImport("kernel32.dll")]
        static extern bool GetPhysicallyInstalledSystemMemory(out long kilobytes);

        static MemoryInfo ReadMemory(Smbios sm)
        {
            MemoryInfo m = new MemoryInfo();
            m.Modules = sm.MemoryModules();
            m.BoardMaximum = sm.MaxMemory(out m.Slots);
            m.Slots = Math.Max(m.Slots, m.Modules.Count);
            long avail, kb;
            Native.GetMemory(out m.Usable, out avail);
            foreach (MemoryModule x in m.Modules)
            {
                m.Installed += Math.Max(0, x.Bytes);
                if (m.Type.Length == 0 && !x.Empty) m.Type = x.Type;
            }
            if (m.Installed == 0) m.Installed = GetPhysicallyInstalledSystemMemory(out kb) ? kb * 1024 : m.Usable;
            if (m.BoardMaximum < m.Installed) m.BoardMaximum = 0;                  // the firmware contradicts itself: do not show it
            m.Channels = CountChannels(m.Modules);
            return m;
        }

        /// <summary>
        /// How many memory channels have a module in them, from the slot names ("Controller0-ChannelA-DIMM0",
        /// "DIMM_B2", "P0 CHANNEL A"). 0 when the names do not say.
        /// </summary>
        public static int CountChannels(List<MemoryModule> modules)
        {
            List<string> seen = new List<string>();
            foreach (MemoryModule m in modules)
            {
                if (m.Empty) continue;
                string c = ChannelOf(m);
                if (c == null) return 0;
                if (!seen.Contains(c)) seen.Add(c);
            }
            return seen.Count;
        }

        public static string ChannelOf(MemoryModule m)
        {
            foreach (string text in new string[] { m.Slot ?? "", m.Bank ?? "" })
            {
                Match c = Regex.Match(text, @"(?:Controller\s*(\d+).*)?Channel\s*[-_ ]?([A-H0-7])", RegexOptions.IgnoreCase);
                if (c.Success) return (c.Groups[1].Value + "/" + c.Groups[2].Value).ToUpperInvariant();
                c = Regex.Match(text, @"DIMM[\s_-]*([A-H])\s*\d", RegexOptions.IgnoreCase);
                if (c.Success) return "/" + c.Groups[1].Value.ToUpperInvariant();
            }
            return null;
        }

        /// <summary>A slot name people can match to the board: "Slot 1", with the firmware's own name as detail.</summary>
        public string SlotTitle(int index) { return Memory.Soldered ? "Chip group " + (index + 1) : "Slot " + (index + 1); }

        // ------------------------------------------------------------------ board, firmware, other devices
        [DllImport("kernel32.dll")]
        static extern bool GetFirmwareType(out int type);

        [StructLayout(LayoutKind.Sequential)]
        struct TpmInfo { public uint StructVersion, TpmVersion, Interface, Revision; }
        [DllImport("tbs.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint Tbsi_GetDeviceInfo(uint size, out TpmInfo info);

        void ReadBoardAndDevices(Smbios sm)
        {
            BoardInfo b = Board;
            b.SmbiosVersion = sm.Version;
            SmbiosRecord board = sm.First(2), bios = sm.First(0);
            if (board != null) { b.Maker = board.Str(4); b.Model = board.Str(5); b.Revision = Regex.Replace(board.Str(6), @"^REV[:.\s]*", "", RegexOptions.IgnoreCase); b.Serial = board.Str(7); }
            if (bios != null)
            {
                b.BiosMaker = bios.Str(4); b.BiosVersion = bios.Str(5);
                DateTime d;
                b.BiosDate = DateTime.TryParseExact(bios.Str(8), new string[] { "MM/dd/yyyy", "MM/dd/yy" }, Inv, DateTimeStyles.None, out d) ? d.ToString("yyyy-MM-dd") : bios.Str(8);
                if (bios.Byte(0x14) >= 0 && bios.Byte(0x14) != 0xFF) b.BiosRelease = bios.Byte(0x14) + "." + bios.Byte(0x15);
                if (bios.Byte(0x16) >= 0 && bios.Byte(0x16) != 0xFF) b.EcVersion = bios.Byte(0x16) + "." + bios.Byte(0x17).ToString("00");
            }
            b.Slots = sm.Slots();
            int type;
            try { if (GetFirmwareType(out type)) b.FirmwareMode = type == 2 ? "UEFI" : type == 1 ? "Legacy BIOS" : ""; } catch { }
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State"))
                {
                    object v = k == null ? null : k.GetValue("UEFISecureBootEnabled");
                    if (v != null) b.SecureBoot = Convert.ToInt32(v) == 1 ? "On" : "Off";
                }
            }
            catch { }
            try
            {
                TpmInfo t;
                uint e = Tbsi_GetDeviceInfo(16, out t);
                b.Tpm = e == 0 ? (t.TpmVersion == 2 ? "Version 2.0" : t.TpmVersion == 1 ? "Version 1.2" : "Present") : "Not found or turned off";
            }
            catch { }

            foreach (Dictionary<string, object> r in Wmi.TryQuery(@"root\cimv2", "SELECT Name, DeviceID, PNPClass, CompatibleID FROM Win32_PnPEntity"))
            {
                string name = Wmi.Str(r, "Name"), id = Wmi.Str(r, "DeviceID"), cls = Wmi.Str(r, "PNPClass");
                if (name.Length == 0) continue;
                if (id.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase))
                {
                    object ids; r.TryGetValue("CompatibleID", out ids);
                    string all = ids is string[] ? string.Join(" ", (string[])ids) : "";
                    if (all.Contains("CC_0600") && b.HostBridge.Length == 0) b.HostBridge = Plain(name);
                    if (all.Contains("CC_0601") && b.Chipset.Length == 0) b.Chipset = IntelChipset(id) ?? Plain(name);
                    if (cls == "Net") AddDevice(all.Contains("CC_0280") ? "Wi-Fi" : "Network", name);
                }
                else if (cls == "Net" && id.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase)) AddDevice("Network (USB)", name);
                if (cls == "Camera" || cls == "Image") AddDevice("Camera", name);
                if (cls == "Biometric") AddDevice("Fingerprint or face sign-in", name);
                if (cls == "Bluetooth" && (id.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase) || id.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase))) AddDevice("Bluetooth", name);
                if (cls == "MEDIA" && name.IndexOf("Smart Sound Technology for", StringComparison.OrdinalIgnoreCase) < 0 && (id.StartsWith("HDAUDIO\\", StringComparison.OrdinalIgnoreCase) || id.StartsWith("INTELAUDIO\\", StringComparison.OrdinalIgnoreCase) || id.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase))) AddDevice("Sound", name);
            }
            // The model name of a desktop board carries its chipset (B650, Z790…), which beats a device name.
            Match m = Regex.Match(b.Model, @"\b(X870E?|B850|B840|X670E?|B650E?|A620|X570S?|B550|A520|X470|B450|A320|X370|B350|TRX\d\d|Z890|B860|H810|Z790|H770|B760|Z690|H670|B660|H610|W\d{3}|Z590|H570|B560|H510|Z490|H470|B460|H410|Z390|Z370|H370|B365|B360|H310|Z270|B250|Z170|B150|H110)", RegexOptions.IgnoreCase);
            if (m.Success) b.Chipset = m.Groups[1].Value.ToUpperInvariant() + (b.Chipset.Length > 0 ? "" : " (from the board's name)");
            Devices.Sort(delegate(DeviceName x, DeviceName y) { return string.CompareOrdinal(x.Kind + x.Name, y.Kind + y.Name); });
        }

        /// <summary>A device name without trademark signs and Windows' "#2" for a second copy.</summary>
        static string Plain(string name) { return Regex.Replace(Regex.Replace(name, @"\s+#\d+$", ""), @"\((R|TM)\)|[®™]", "", RegexOptions.IgnoreCase).Trim(); }

        /// <summary>The Intel chipset family behind a bus controller's device number; null when it is not in the list.</summary>
        public static string IntelChipset(string pnpId)
        {
            Match m = Regex.Match(pnpId ?? "", @"VEN_8086&DEV_([0-9A-F]{4})", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            int id = Convert.ToInt32(m.Groups[1].Value, 16);
            string family = null;
            switch (id & 0xFFE0)
            {
                case 0x5180: family = "Alder Lake-P chipset"; break;
                case 0x7A80: family = "600 series chipset"; break;
                case 0x7A00: family = "700 series chipset"; break;
                case 0xA080: family = "Tiger Lake-LP chipset"; break;
                case 0x4380: family = "500 series chipset"; break;
                case 0x0680: family = "400 series chipset"; break;
                case 0x0280: family = "Comet Lake-LP chipset"; break;
                case 0xA300: family = "300 series chipset"; break;
                case 0xA2C0: family = "200 series chipset"; break;
                case 0xA140: family = "100 series chipset"; break;
            }
            return family == null ? null : "Intel " + family + " (controller " + m.Groups[1].Value.ToUpperInvariant() + ")";
        }

        void AddDevice(string kind, string name)
        {
            name = Plain(name);
            if (Devices.Exists(delegate(DeviceName d) { return d.Kind == kind && d.Name == name; })) return;
            DeviceName n = new DeviceName(); n.Kind = kind; n.Name = name;
            Devices.Add(n);
        }

        // ------------------------------------------------------------------ wording helpers
        public static string Ghz(double mhz) { return mhz <= 0 ? "" : (mhz / 1000).ToString("0.0#", Inv) + " GHz"; }

        /// <summary>Memory sizes are whole powers of two: "16 GB", not "16.0 GB".</summary>
        public static string MemorySize(long bytes)
        {
            double gb = bytes / 1073741824.0;
            return gb >= 1 ? gb.ToString("0.#", Inv) + " GB" : (bytes / 1048576.0).ToString("0", Inv) + " MB";
        }

        /// <summary>Drive sizes the way they are sold (1 TB = 1,000,000,000,000 bytes).</summary>
        public static string DriveSize(long bytes)
        {
            double gb = bytes / 1e9;
            if (gb >= 950) return (gb / 1000).ToString(gb / 1000 >= 10 ? "0" : "0.#", Inv) + " TB";
            return gb.ToString("0", Inv) + " GB";
        }

        public string CoreText
        {
            get
            {
                CpuTopology t = Cpu.Topology;
                string cores = Fmt.Count(t.Cores.Count, "core");
                if (t.Hybrid) cores += " (" + t.PerformanceCores + " performance + " + t.EfficiencyCores + " efficient)";
                return cores;
            }
        }
    }
}
