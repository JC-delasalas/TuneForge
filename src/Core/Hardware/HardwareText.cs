using System;
using System.Collections.Generic;
using System.Text;

namespace TuneForge.Core.Hardware
{
    // The specification sheets, the advice and the plain-text forms. The page, the command line and the
    // report all show these same lines.
    public partial class HardwareInfo
    {
        static string Join(string separator, params string[] parts)
        {
            List<string> l = new List<string>();
            foreach (string p in parts) if (!string.IsNullOrEmpty(p)) l.Add(p);
            return string.Join(separator, l.ToArray());
        }

        // ================================================================== one-line summaries
        public string CpuLine { get { return Join(", ", CoreText, Fmt.Count(Cpu.Topology.ThreadCount, "thread"), Cpu.MaxMhz > 0 ? "up to " + Ghz(Cpu.MaxMhz) : ""); } }

        public string MemoryTitle { get { return Join(" ", MemorySize(Memory.Installed), Memory.Type); } }

        public string MemoryLine
        {
            get
            {
                string slots = Memory.Soldered || Memory.Slots == 0 ? "" : Memory.Used + " of " + Memory.Slots + " slots used";
                return Join(", ", Memory.Speed > 0 ? Memory.Speed.ToString("N0", Inv) + " MT/s" : "", ChannelText(Memory.Channels).ToLowerInvariant(), slots, Memory.Soldered ? "soldered to the board" : "");
            }
        }

        public static string ChannelText(int n)
        {
            return n <= 0 ? "" : n == 1 ? "Single channel" : n == 2 ? "Dual channel" : n == 4 ? "Quad channel" : n + " channels";
        }

        public static string GpuName(GpuInfo g)
        {
            return System.Text.RegularExpressions.Regex.Replace(g.Name, @"\((R|TM)\)", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Replace("  ", " ").Trim();
        }

        public static string GpuLine(GpuInfo g)
        {
            return Join(", ", g.Integrated ? "Built into the processor" : MemorySize(g.DedicatedBytes) + " of its own memory", g.Architecture, g.DirectX.Length > 0 ? "DirectX " + g.DirectX.Split('(')[0].Trim() : "");
        }

        public string BoardTitle { get { return (ShortMaker(Board.Maker) + " " + Board.Model).Trim(); } }
        public string BoardLine { get { return Join(", ", Board.BiosVersion.Length > 0 ? "BIOS " + Board.BiosVersion : "", Board.BiosDate.Length > 0 ? "from " + Board.BiosDate : ""); } }

        public static string DiskLine(DiskInfo d)
        {
            string link = d.Link != null ? d.Link.Now : "";
            return Join(", ", (d.Bus + " " + (d.Media.StartsWith("Hard", StringComparison.Ordinal) ? d.Media.ToLowerInvariant() : d.Media)).Trim(), link, d.LifeLeft >= 0 ? d.LifeLeft + "% life left" : "");
        }

        public static string DisplayTitle(DisplayInfo d)
        {
            return Join(" ", d.DiagonalInches > 0 ? d.DiagonalInches.ToString("0.0", Inv) + "-inch" : "", d.Internal && d.Name == "Built-in screen" ? "built-in screen" : d.Name);
        }

        public static string DisplayLine(DisplayInfo d)
        {
            return Join(", ", d.Width > 0 ? d.Width + " × " + d.Height : "", d.RefreshHz > 0 ? Hz(d.RefreshHz) : "", d.HdrOn ? "HDR on" : "");
        }

        public static string Hz(double v) { return Math.Abs(v - Math.Round(v)) < 0.06 ? Math.Round(v).ToString("0", Inv) + " Hz" : v.ToString("0.00", Inv) + " Hz"; }

        // ================================================================== specification sheets
        public List<HwSection> ProcessorSections()
        {
            CpuInfo c = Cpu; CpuTopology t = c.Topology;
            List<HwSection> l = new List<HwSection>();
            HwSection id = new HwSection("Identity");
            id.Add("Name", c.Name);
            id.Add("Specification", c.Specification != c.Name ? c.Specification : null, "The exact text stored in the chip.");
            id.Add("Code name", c.Generation != null ? c.Generation.CodeName : null, "The maker's internal name for this design. It tells you which generation it really is.");
            id.Add("Architecture", c.Generation != null ? c.Generation.Architecture : null, "The core designs inside.");
            id.Add("Process", c.Generation != null ? c.Generation.Process : null, "How it is manufactured. Intel 7 is Intel's own name for its improved 10 nm process.");
            id.Add("Package", c.Socket, c.Socket.StartsWith("BGA", StringComparison.Ordinal) ? "BGA means soldered to the board: this processor cannot be swapped." : "The socket. A replacement processor must fit it, and the BIOS must support it.");
            id.Add("Base power", c.BasePower, "The maker's rating at base clock. Short bursts go higher.");
            id.Add("Family, model, stepping", c.Family > 0 ? c.Family.ToString("X") + ", " + c.Model.ToString("X") + ", " + c.Stepping.ToString("X") : null, "The signature in hexadecimal. The code name is looked up from it.");
            id.Add("Signature", c.Signature != 0 ? "0x" + c.Signature.ToString("X") : null);
            id.Add("Microcode", c.Microcode, "The processor's own firmware, updated by the BIOS or by Windows.");
            l.Add(id);

            HwSection k = new HwSection("Cores and clocks");
            k.Add("Cores", CoreText);
            k.Add("Threads", t.ThreadCount > 0 ? t.ThreadCount.ToString() : null);
            k.Add("Processors", t.Packages > 1 ? t.Packages.ToString() : null);
            k.Add("Base clock", Ghz(c.BaseMhz));
            k.Add("Highest clock", Ghz(c.MaxMhz), "What one core may reach for a short time.");
            k.Add("E-core base clock", c.EfficiencyBaseMhz > 0 ? Ghz(c.EfficiencyBaseMhz) : null, "Measured. Windows itself assumes the P-cores' base clock here and shows E-cores too fast.");
            k.Add("E-core highest clock", c.EfficiencyMaxMhz > 0 ? Ghz(c.EfficiencyMaxMhz) : null, "From the limit Windows recorded at start-up and the measured base clock.");
            k.Add("Bus clock", c.BusMhz > 0 ? c.BusMhz + " MHz" : null, "Core clock = bus clock × multiplier.");
            k.Add("Highest multiplier", c.BusMhz > 0 && c.MaxMhz > 0 ? "× " + (c.MaxMhz / (double)c.BusMhz).ToString("0.#", Inv) : null);
            k.Add("Virtualization", c.Virtualization == true ? (c.HypervisorRunning ? "On, in use by Windows" : "On") : "Off or not supported", "Needed by WSL, Docker, Android emulators and Windows' Memory integrity. Turned on in the BIOS.");
            l.Add(k);

            HwSection x = new HwSection("Caches");
            x.Add("L1 data", t.CacheText(1, "data"), "The smallest and fastest memory, one per core.");
            x.Add("L1 instruction", t.CacheText(1, "instruction"));
            x.Add("L2", t.CacheText(2, null));
            x.Add("L3", t.CacheText(3, null), "Shared by the cores. More of it helps most in games.");
            CpuCache any = t.Caches.Count > 0 ? t.Caches[0] : null;
            x.Add("Line size", any != null && any.LineSize > 0 ? any.LineSize + " bytes" : null);
            l.Add(x);
            return l;
        }

        public List<HwSection> MemorySections()
        {
            MemoryInfo m = Memory;
            ModuleDetail[] details = DetailsBySlot();
            List<HwSection> l = new List<HwSection>();
            HwSection g = new HwSection("Memory overall");
            g.Add("Installed", MemorySize(m.Installed));
            g.Add("Usable by Windows", m.Usable > 0 ? (m.Usable / 1073741824.0).ToString("0.0", Inv) + " GB" : null, "The rest is reserved for the hardware, mostly built-in graphics.");
            g.Add("Type", m.Type);
            g.Add("Running at", m.Speed > 0 ? m.Speed.ToString("N0", Inv) + " MT/s (" + (m.Speed / 2.0).ToString("#,0.#", Inv) + " MHz clock)" : null, "Memory moves data twice per clock, so 3,200 MT/s is a 1,600 MHz clock. CPU-Z shows the clock.");
            int channels = Math.Max(m.Channels, 0);
            g.Add("Channels", ChannelText(channels), "Two channels move twice as much data at once. Built-in graphics gain the most.");
            g.Add("Peak bandwidth", channels > 0 && m.Speed > 0 ? (channels * ChannelBytes(m) * m.Speed / 1000.0).ToString("0.#", Inv) + " GB/s" : null, "Channels × width × speed: the ceiling on paper.");
            g.Add("Slots", m.Slots > 0 && !m.Soldered ? m.Used + " of " + m.Slots + " used" : null);
            g.Add("Board supports up to", m.BoardMaximum > 0 ? MemorySize(m.BoardMaximum) : null, "As stated by the firmware. The maker's web page has the final word.");
            l.Add(g);
            AddTimings(l);
            for (int i = 0; i < m.Modules.Count; i++)
            {
                MemoryModule x = m.Modules[i];
                HwSection s = new HwSection(SlotTitle(i));
                if (x.Empty) { s.Add("Module", "Empty"); s.Add("Firmware name", x.Slot); l.Add(s); continue; }
                s.Add("Size", MemorySize(x.Bytes));
                s.Add("Maker", x.Manufacturer);
                s.Add("Part number", x.PartNumber, "Search for this to buy a matching module.");
                s.Add("Type", Join(" ", x.Type, x.FormFactor));
                s.Add("Rated speed", x.RatedSpeed > 0 ? x.RatedSpeed.ToString("N0", Inv) + " MT/s" : null);
                s.Add("Running speed", x.RunningSpeed > 0 ? x.RunningSpeed.ToString("N0", Inv) + " MT/s" : null);
                s.Add("Voltage", x.Millivolts > 0 ? (x.Millivolts / 1000.0).ToString("0.0##", Inv) + " V" : null);
                s.Add("Ranks", x.Ranks > 0 ? x.Ranks.ToString() : null, "How many sets of chips the module presents.");
                s.Add("Error correction", x.TotalWidth > 0 ? (x.Ecc ? "ECC" : "None") : null);
                ModuleDetail more = details[i];
                if (more != null)
                {
                    s.Add("Memory chips", more.ChipMaker, "Who made the chips on the module. It is often another company than the module's maker.");
                    s.Add("Made", more.Made);
                }
                s.Add("Firmware name", x.Slot);
                s.Add("Serial number", x.Serial, null, true);
                l.Add(s);
            }
            return l;
        }

        /// <summary>The imported details for each slot, null where there are none. Alike modules are taken in order.</summary>
        ModuleDetail[] DetailsBySlot()
        {
            ModuleDetail[] by = new ModuleDetail[Memory.Modules.Count];
            if (Memory.Timings == null) return by;
            List<ModuleDetail> left = new List<ModuleDetail>(Memory.Timings.Modules);
            for (int i = 0; i < by.Length; i++)
            {
                by[i] = left.Find(delegate(ModuleDetail d) { return MemoryTimings.Fits(d, Memory.Modules[i]); });
                if (by[i] != null) left.Remove(by[i]);
            }
            return by;
        }

        /// <summary>The timings in use, then the speeds the modules offer. Modules with the same speeds share one list.</summary>
        void AddTimings(List<HwSection> l)
        {
            MemoryTimings t = Memory.Timings;
            if (t == null) return;
            HwSection s = new HwSection("Timings in use");
            s.Add("CAS latency (CL)", t.Cl > 0 ? t.Cl.ToString("0.#", Inv) : null, "Clock cycles from asking for data to getting it. Lower is quicker at the same speed.");
            s.Add("tRCD", t.Trcd > 0 ? t.Trcd.ToString() : null, "Cycles to open a row before reading from it.");
            s.Add("tRP", t.Trp > 0 ? t.Trp.ToString() : null, "Cycles to close a row before opening another.");
            s.Add("tRAS", t.Tras > 0 ? t.Tras.ToString() : null, "Cycles a row stays open at least.");
            s.Add("tRC", t.Trc > 0 ? t.Trc.ToString() : null, "Cycles between opening two rows of the same bank.");
            s.Add("tRFC", t.Trfc > 0 ? t.Trfc.ToString() : null, "Cycles one refresh takes.");
            s.Add("Command rate", t.CommandRate.Length > 0 ? t.CommandRate : null, "1T sends commands every cycle, 2T every second one.");
            s.Add("Real delay", t.DelayNs > 0 ? t.DelayNs.ToString("0.0", Inv) + " ns" : null, "CL divided by the clock. Use this to compare kits of different speeds: lower is better.");
            s.Add("Source", "CPU-Z report, " + t.When.ToString("d MMMM yyyy", Inv));
            l.Add(s);

            List<string> seen = new List<string>();
            foreach (ModuleDetail d in t.Modules)
            {
                HwSection p = new HwSection("Speeds the modules offer");
                List<MemoryProfile> order = d.Profiles.FindAll(delegate(MemoryProfile x) { return x.Faster; }), plain = d.Profiles.FindAll(delegate(MemoryProfile x) { return !x.Faster; });
                if (d.Profiles.Count > 0 && order.Count == 0) p.Add("XMP or EXPO", "None", "Faster settings the maker tested. They are turned on in the BIOS.");
                plain.Sort(delegate(MemoryProfile a, MemoryProfile b) { return b.ClockMhz.CompareTo(a.ClockMhz); });
                order.AddRange(plain.GetRange(0, Math.Min(4, plain.Count)));      // the slower standard speeds are of no use to anyone
                foreach (MemoryProfile x in order)
                    p.Add(x.Kind + " " + x.Speed.ToString("N0", Inv) + " MT/s", x.Timings + (x.Volts > 0 ? " at " + x.Volts.ToString("0.0##", Inv) + " V" : ""), "In order: CL, tRCD, tRP, tRAS, tRC.");
                StringBuilder key = new StringBuilder();
                foreach (HwField f in p.Fields) key.Append(f.Label).Append(f.Value).Append(';');
                if (p.Fields.Count == 0 || seen.Contains(key.ToString())) continue;
                seen.Add(key.ToString());
                if (seen.Count > 1) p.Title = "Speeds of " + (d.PartNumber.Length > 0 ? d.PartNumber : "another module");
                l.Add(p);
            }
        }

        /// <summary>Bytes one channel moves per transfer: 8, or 4 for the 32-bit channels of DDR5 and LPDDR when listed that way.</summary>
        static int ChannelBytes(MemoryInfo m)
        {
            foreach (MemoryModule x in m.Modules) if (!x.Empty && x.DataWidth >= 16 && x.DataWidth <= 64) return x.DataWidth / 8;
            return 8;
        }

        public List<HwSection> GraphicsSections(GpuInfo g)
        {
            List<HwSection> l = new List<HwSection>();
            HwSection id = new HwSection("Chip");
            id.Add("Kind", g.Kind);
            id.Add("Chip", g.ChipName, "The maker's name for the chip itself. Cards with the same chip are close relatives.");
            id.Add("Architecture", g.Architecture);
            id.Add("Process", g.Process);
            id.Add(g.VendorId == 0x10DE ? "CUDA cores" : "Cores", g.Cores > 0 ? g.Cores.ToString("N0", Inv) : null);
            id.Add("ROPs", g.Rops > 0 ? g.Rops.ToString() : null, "The units that write finished pixels. More of them helps at high resolutions.");
            id.Add("Base clock", g.BaseMhz > 0 ? g.BaseMhz.ToString("N0", Inv) + " MHz" : null, "The speed it is rated to keep under full load.");
            id.Add("Boost clock", g.BoostMhz > 0 ? g.BoostMhz.ToString("N0", Inv) + " MHz" : null, "The speed it is sold with. It often runs above this while cool.");
            id.Add("Highest clock", g.MaxCoreMhz > 0 ? g.MaxCoreMhz.ToString("N0", Inv) + " MHz" : null, "The top of the card's own clock table. Power and heat keep it below this in practice.");
            id.Add("Card or laptop maker", g.BoardMaker);
            id.Add("Device number", g.VendorId > 0 ? g.VendorId.ToString("X4") + "-" + g.DeviceId.ToString("X4") + ", revision " + g.Revision.ToString("X2") : null);
            l.Add(id);
            HwSection m = new HwSection("Memory and connection");
            m.Add("Own memory", g.DedicatedBytes > 0 ? MemorySize(g.DedicatedBytes) : null, g.Integrated ? "Built-in graphics borrow from the PC's memory; this part is set aside for them." : "Memory on the card. Games run out of this first.");
            m.Add("Shared memory", g.SharedBytes > 0 ? "up to " + MemorySize(g.SharedBytes) : null, "Taken from the PC's memory when needed. Much slower than the card's own.");
            m.Add("Memory type", g.MemoryType.Length > 0 ? g.MemoryType : null);
            m.Add("Memory bus", g.BusWidth > 0 ? g.BusWidth + "-bit" : null);
            m.Add("Highest memory clock", g.MaxMemoryMhz > 0 ? g.MaxMemoryMhz.ToString("N0", Inv) + " MHz" : null);
            if (g.Link != null)
            {
                m.Add("Connection now", g.Link.Now, "The card slows its link when idle, so a low number here is normal until something uses it.");
                m.Add("Connection at best", g.Link.Best);
            }
            m.Add("Power limit", g.PowerLimitWatts > 0 ? g.PowerLimitWatts.ToString("0", Inv) + " W" + (g.DefaultPowerWatts > 0 && Math.Abs(g.DefaultPowerWatts - g.PowerLimitWatts) >= 1 ? " now, " + g.DefaultPowerWatts.ToString("0", Inv) + " W by default" : "") : null, "What the driver allows right now. Laptops change it on battery.");
            m.Add("Slows down at", g.SlowdownCelsius > 0 ? g.SlowdownCelsius + " °C" : null, "At this temperature the card lowers its own speed to protect itself.");
            l.Add(m);
            HwSection d = new HwSection("Driver");
            d.Add("Driver", g.DriverVersion);
            d.Add("Driver date", g.DriverDate);
            d.Add("DirectX", g.DirectX);
            d.Add("Driver model", g.DriverModel);
            d.Add("Graphics BIOS", System.Text.RegularExpressions.Regex.IsMatch(g.Bios, @"\d") ? g.Bios : null);
            l.Add(d);
            return l;
        }

        public List<HwSection> BoardSections()
        {
            BoardInfo b = Board; MachineInfo m = Machine;
            List<HwSection> l = new List<HwSection>();
            HwSection pc = new HwSection("This PC");
            pc.Add("Maker", m.Maker); pc.Add("Model", m.Model); pc.Add("Family", m.Family != m.Model ? m.Family : null); pc.Add("Kind", m.Chassis);
            pc.Add("Product number", m.Sku); pc.Add("Windows", m.Windows); pc.Add("Computer name", m.ComputerName, null, true); pc.Add("Serial number", m.Serial, "Needed for warranty and support. Hidden until you ask for it.", true);
            l.Add(pc);
            HwSection s = new HwSection("Motherboard");
            s.Add("Maker", b.Maker); s.Add("Model", b.Model); s.Add("Revision", b.Revision); s.Add("Chipset", b.Chipset, "The chip that connects drives, USB and slots to the processor."); s.Add("Host bridge", b.HostBridge); s.Add("Serial number", b.Serial, null, true);
            l.Add(s);
            HwSection f = new HwSection("BIOS and firmware");
            f.Add("BIOS maker", b.BiosMaker); f.Add("BIOS version", b.BiosVersion, "Compare this with the maker's support page to see whether an update exists."); f.Add("BIOS date", b.BiosDate);
            f.Add("Embedded controller", b.EcVersion, "The chip that runs the keyboard, fans and charging."); f.Add("SMBIOS", b.SmbiosVersion);
            f.Add("Start-up mode", b.FirmwareMode); f.Add("Secure Boot", b.SecureBoot); f.Add("Security chip (TPM)", b.Tpm, "Windows 11 requires version 2.0.");
            l.Add(f);
            // Laptop firmware lists internal connectors as "slots" from a template; that would only mislead.
            if (!m.Portable && b.Slots.Count > 0)
            {
                HwSection e = new HwSection("Expansion slots");
                foreach (ExpansionSlot x in b.Slots) e.Add(x.Name.Length > 0 ? x.Name : "Slot", Join(", ", (x.Kind + " " + x.Width).Trim(), x.InUse == true ? "in use" : x.InUse == false ? "free" : ""));
                l.Add(e);
            }
            HwSection o = new HwSection("Other devices");
            foreach (DeviceName d in Devices) o.Add(d.Kind, d.Name);
            if (o.Fields.Count > 0) l.Add(o);
            return l;
        }

        public List<HwSection> StorageSections(DiskInfo d)
        {
            List<HwSection> l = new List<HwSection>();
            HwSection s = new HwSection("Drive");
            s.Add("Kind", Join(" ", d.Bus, d.Media.StartsWith("Hard", StringComparison.Ordinal) ? d.Media.ToLowerInvariant() : d.Media) + (d.External ? ", external" : ""));
            s.Add("Size", d.Bytes > 0 ? DriveSize(d.Bytes) + " (" + (d.Bytes / 1073741824.0).ToString("#,0", Inv) + " GB as Windows counts)" : null, "Makers count 1 GB as 1,000,000,000 bytes, Windows as 1,073,741,824.");
            if (d.Link != null) { s.Add("Connection now", d.Link.Now); s.Add("Connection at best", d.Link.Best); }
            s.Add("Standard", d.Protocol); s.Add("Firmware", d.Firmware); s.Add("Serial number", d.Serial, null, true);
            l.Add(s);
            HwSection h = new HwSection("Health");
            h.Add("Windows' verdict", d.WindowsHealth == 0 ? "Healthy" : d.WindowsHealth == 1 ? "Warning" : d.WindowsHealth > 1 ? "Failing" : null);
            h.Add("Life left", d.LifeLeft >= 0 ? d.LifeLeft + "%" : null, "Share of the write endurance the maker rated that is still unused. Drives often outlive it.");
            h.Add("Spare blocks", d.SparePercent >= 0 ? d.SparePercent + "% (replace the drive below " + d.SpareThreshold + "%)" : null);
            h.Add("Written in its life", Tera(d.BytesWritten)); h.Add("Read in its life", Tera(d.BytesRead));
            h.Add("Powered on", d.PowerOnHours >= 0 ? d.PowerOnHours.ToString("N0", Inv) + " hours" + (d.PowerCycles >= 0 ? ", " + d.PowerCycles.ToString("N0", Inv) + " starts" : "") : null);
            h.Add("Sudden power losses", d.UnsafeShutdowns >= 0 ? d.UnsafeShutdowns.ToString("N0", Inv) : null, "Times it lost power without a proper shutdown. Sleep and forced restarts count too.");
            h.Add("Data errors", d.MediaErrors >= 0 ? d.MediaErrors.ToString("N0", Inv) : null, "Data the drive could not read back correctly. Anything above 0 deserves a backup.");
            if (!d.HasHealth) h.Add("Details", d.External ? "Not available for external drives" : Elevation.IsElevated ? "This drive does not report wear or hours" : "Shown when TuneForge runs as administrator");
            l.Add(h);
            return l;
        }

        static string Tera(double bytes)
        {
            if (double.IsNaN(bytes)) return null;
            return bytes >= 1e12 ? (bytes / 1e12).ToString("#,0.0", Inv) + " TB" : (bytes / 1e9).ToString("0", Inv) + " GB";
        }

        public List<HwSection> DisplaySections(DisplayInfo d)
        {
            List<HwSection> l = new List<HwSection>();
            HwSection n = new HwSection("Picture");
            n.Add("Resolution now", d.Width > 0 ? d.Width + " × " + d.Height : null);
            n.Add("Native resolution", d.NativeWidth > 0 ? d.NativeWidth + " × " + d.NativeHeight : null, "The real number of dots in the panel. Anything else is blurred to fit.");
            n.Add("Refresh rate now", d.RefreshHz > 0 ? Hz(d.RefreshHz) : null);
            n.Add("Fastest at this resolution", d.MaxRefresh > 0 ? d.MaxRefresh + " Hz" : null);
            n.Add("Colour depth", d.BitsPerColor > 0 ? d.BitsPerColor + " bits per colour" : null);
            n.Add("HDR", d.HdrSupported ? (d.HdrOn ? "On" : "Supported, off") : "Not supported");
            l.Add(n);
            HwSection p = new HwSection("Panel");
            p.Add("Size", d.DiagonalInches > 0 ? d.DiagonalInches.ToString("0.0", Inv) + " inches (" + (d.WidthMm / 10.0).ToString("0.#", Inv) + " × " + (d.HeightMm / 10.0).ToString("0.#", Inv) + " cm)" : null);
            p.Add("Sharpness", d.PixelsPerInch > 0 ? d.PixelsPerInch.ToString("0", Inv) + " pixels per inch" : null);
            p.Add("Connection", d.Connection); p.Add("Driven by", System.Text.RegularExpressions.Regex.Replace(d.Adapter, @"\((R|TM)\)", "")); p.Add("Panel maker", d.Maker); p.Add("Panel model", d.ModelCode, "What a repair shop needs to find a replacement."); p.Add("Made", d.Made);
            l.Add(p);
            return l;
        }

        public List<HwSection> BatterySections(BatteryInfo b)
        {
            List<HwSection> l = new List<HwSection>();
            HwSection s = new HwSection("Capacity"), k = new HwSection("Battery");
            s.Add("Holds when full", b.FullMwh > 0 ? Wh(b.FullMwh) : null);
            s.Add("Held when new", b.DesignMwh > 0 ? Wh(b.DesignMwh) : null);
            s.Add("Capacity kept", b.HealthPercent > 0 ? b.HealthPercent.ToString("0", Inv) + "%" : null, "What it can hold now compared with new. Laptop batteries are usually replaced below 60 to 70%.");
            s.Add("Charge cycles", b.Cycles > 0 ? b.Cycles.ToString("N0", Inv) : null, "Full charges used so far, added up from partial ones.");
            k.Add("Chemistry", b.Chemistry); k.Add("Maker", b.Maker); k.Add("Model", b.Name); k.Add("Voltage now", b.Volts > 0 ? b.Volts.ToString("0.0", Inv) + " V" : null);
            k.Add("Power now", Math.Abs(b.RateWatts) > 0.05 ? Math.Abs(b.RateWatts).ToString("0.0", Inv) + (b.RateWatts > 0 ? " W, charging" : " W, discharging") : b.OnMains ? "Plugged in, not charging" : null);
            l.Add(s); l.Add(k);
            return l;
        }

        static string Wh(long mwh) { return (mwh / 1000.0).ToString("0.0", Inv) + " Wh"; }

        // ================================================================== advice
        static HwAdvice A(string area, HealthStatus level, string title, string text)
        {
            HwAdvice a = new HwAdvice();
            a.Area = area; a.Level = level; a.Title = title; a.Text = text;
            return a;
        }

        /// <summary>What the numbers mean for this PC: things held back, and what to know before buying an upgrade.</summary>
        public List<HwAdvice> Advice()
        {
            List<HwAdvice> l = new List<HwAdvice>();
            MemoryInfo m = Memory;
            int free = m.Slots - m.Used;
            if (m.Used > 0 && !m.Soldered)
            {
                MemoryModule first = m.Modules.Find(delegate(MemoryModule x) { return !x.Empty; });
                string kind = Join(" ", first.Type, first.FormFactor);
                string max = m.BoardMaximum > m.Installed ? " The board takes up to " + MemorySize(m.BoardMaximum) + "." : m.BoardMaximum > 0 ? " The board is at its maximum." : "";
                if (m.Channels == 1 && free > 0) l.Add(A("memory", HealthStatus.Warning, "Memory runs in single channel", "A second, matching module (" + kind + ") would double the memory bandwidth. " + Fmt.Count(free, "slot is", "slots are") + " free." + max));
                else if (free > 0) l.Add(A("memory", HealthStatus.Info, Fmt.Count(free, "memory slot") + " free", "You can add a " + kind + " module without removing anything." + max));
                else if (m.BoardMaximum > m.Installed) l.Add(A("memory", HealthStatus.Info, "All memory slots are in use", "For more memory you replace modules rather than add them. Look for " + kind + " modules." + max));
                MemoryProfile extra = m.Timings != null ? m.Timings.FastestExtra : null;
                bool unused = extra != null && m.Speed > 0 && extra.Speed > m.Speed * 1.03;
                if (unused) l.Add(A("memory", HealthStatus.Warning, "A faster memory profile is not in use", "The modules offer " + extra.Kind + " at " + extra.Speed.ToString("N0", Inv) + " MT/s and run at " + m.Speed.ToString("N0", Inv) + ". Turn on " + extra.Kind + " in the BIOS, then run the stability test. Not every processor and board manages it, and many laptops do not offer the setting."));
                foreach (MemoryModule x in m.Modules)
                    if (!unused && !x.Empty && x.RatedSpeed > 0 && x.RunningSpeed > 0 && x.RunningSpeed < x.RatedSpeed * 0.97)
                    {
                        l.Add(A("memory", HealthStatus.Warning, "Memory runs below its rated speed", "It runs at " + x.RunningSpeed.ToString("N0", Inv) + " MT/s and is rated for " + x.RatedSpeed.ToString("N0", Inv) + ". The processor or board may set the limit. On a desktop, look for XMP or EXPO in the BIOS."));
                        break;
                    }
                bool mixed = m.Modules.Exists(delegate(MemoryModule x) { return !x.Empty && (x.Bytes != first.Bytes || x.PartNumber != first.PartNumber); });
                if (mixed) l.Add(A("memory", HealthStatus.Info, "The memory modules differ", "Mixed modules work, but all run at the pace of the slowest, and unequal sizes run only partly in dual channel."));
            }
            else if (m.Soldered) l.Add(A("memory", HealthStatus.Info, "Memory is soldered to the board", "It cannot be expanded."));

            if (Cpu.Virtualization == false) l.Add(A("processor", HealthStatus.Info, "Virtualization is off", "WSL, Docker and Android emulators need it. If the processor supports it, it is turned on in the BIOS."));

            foreach (DiskInfo d in Disks)
            {
                if (d.WindowsHealth >= 2 || d.CriticalWarning > 0) l.Add(A("storage", HealthStatus.Critical, d.Model + " reports a serious problem", "Back up what is on it now, then plan a replacement."));
                else if (d.MediaErrors > 0) l.Add(A("storage", HealthStatus.Warning, d.Model + " has had data errors", Fmt.Count((int)Math.Min(int.MaxValue, d.MediaErrors), "piece", "pieces") + " of data could not be read back correctly. Keep a current backup."));
                else if (d.LifeLeft >= 0 && d.LifeLeft <= 10) l.Add(A("storage", HealthStatus.Warning, d.Model + " is near its rated write life", d.LifeLeft + "% is left. It may run much longer, but plan a replacement and keep a backup."));
                if (d.Temperature >= 70) l.Add(A("storage", HealthStatus.Warning, d.Model + " is hot", d.Temperature + " °C. Drives slow themselves down when hot; check that air can reach it."));
                if (d.Link != null && d.Bus == "NVMe" && d.Link.Narrow) l.Add(A("storage", HealthStatus.Info, d.Model + " has a narrower connection than it can use", "It runs at " + d.Link.Now + " and could use " + d.Link.Best + ". This slot, or a card sharing its lanes, sets the limit."));
                foreach (VolumeInfo v in d.Volumes)
                    if (v.Total > 20L << 30 && v.Free < v.Total * 0.1) l.Add(A("storage", HealthStatus.Warning, v.Letter + " is almost full", Fmt.Bytes(v.Free) + " of " + Fmt.Bytes(v.Total) + " is free. The Cleaner and File tools can help."));
            }
            foreach (GpuInfo g in Gpus)
                if (g.Link != null && g.Link.Narrow) l.Add(A("graphics", HealthStatus.Info, GpuName(g) + " uses fewer lanes than it can", "It runs at x" + g.Link.Width + " of x" + g.Link.MaxWidth + ". On a desktop, check that it sits in the top slot and is fully inserted. Many laptops are wired this way."));
            foreach (DisplayInfo d in Displays)
            {
                if (d.MaxRefresh > 0 && d.RefreshHz > 0 && d.RefreshHz < d.MaxRefresh * 0.9) l.Add(A("display", HealthStatus.Warning, "The screen could run faster", DisplayTitle(d) + " runs at " + Hz(d.RefreshHz) + " and can do " + d.MaxRefresh + " Hz. Change it in Windows' advanced display settings."));
                if (d.BelowNative) l.Add(A("display", HealthStatus.Info, "The screen is not at its native resolution", "It shows " + d.Width + " × " + d.Height + " on a " + d.NativeWidth + " × " + d.NativeHeight + " panel, so text looks softer than it could."));
            }
            foreach (BatteryInfo b in Batteries)
            {
                double p = b.HealthPercent;
                if (p > 0 && p < 60) l.Add(A("battery", HealthStatus.Warning, "The battery is worn", "It holds " + p.ToString("0", Inv) + "% of what it did when new. A replacement would bring back the running time."));
                else if (p > 0 && p < 80) l.Add(A("battery", HealthStatus.Info, "The battery holds " + p.ToString("0", Inv) + "% of its original capacity", "Normal for its age. Consider a replacement below 60%."));
            }
            if (Board.Tpm.StartsWith("Not", StringComparison.Ordinal)) l.Add(A("board", HealthStatus.Info, "No security chip found", "Windows 11 needs TPM 2.0. Most processors have one built in that can be turned on in the BIOS."));
            if (Board.SecureBoot == "Off") l.Add(A("board", HealthStatus.Info, "Secure Boot is off", "It stops unsigned software from starting before Windows. Some games' anti-cheat requires it."));
            l.Sort(delegate(HwAdvice a, HwAdvice b) { return Rank(b.Level).CompareTo(Rank(a.Level)); });
            return l;
        }

        static int Rank(HealthStatus s) { return s == HealthStatus.Critical ? 3 : s == HealthStatus.Warning ? 2 : 1; }

        // ================================================================== plain text
        /// <summary>The short list people paste into a forum post or a shop chat. No serial numbers, no computer name.</summary>
        public string Summary()
        {
            StringBuilder sb = new StringBuilder();
            Line(sb, "PC", Join(", ", Machine.Title, Machine.Chassis.ToLowerInvariant()));
            Line(sb, "Processor", Cpu.Name + " (" + CpuLine + ")");
            Line(sb, "Memory", MemoryTitle + " (" + MemoryLine + ")");
            foreach (GpuInfo g in Gpus) Line(sb, "Graphics", GpuName(g) + (g.Integrated ? " (built-in)" : " (" + MemorySize(g.DedicatedBytes) + ")"));
            Line(sb, "Motherboard", BoardTitle + " (" + BoardLine + ")");
            foreach (DiskInfo d in Disks) if (!d.External) Line(sb, "Drive", d.Model + " (" + Join(", ", DriveSize(d.Bytes), (d.Bus + " " + d.Media).Trim()) + ")");
            foreach (DisplayInfo d in Displays) Line(sb, "Screen", DisplayTitle(d) + " (" + DisplayLine(d) + ")");
            Line(sb, "Windows", Machine.Windows);
            return sb.ToString().TrimEnd();
        }

        static void Line(StringBuilder sb, string label, string value) { sb.AppendLine((label + ":").PadRight(13) + value); }

        /// <summary>Every sheet as text. Serial numbers and the computer name only when asked for.</summary>
        public string FullText(bool withPrivate)
        {
            StringBuilder sb = new StringBuilder();
            Write(sb, "PROCESSOR", ProcessorSections(), withPrivate);
            if (Cpu.Instructions.Count > 0) sb.AppendLine("  Instructions: " + string.Join(", ", Cpu.Instructions.ToArray()));
            Write(sb, "MEMORY", MemorySections(), withPrivate);
            foreach (GpuInfo g in Gpus) Write(sb, "GRAPHICS: " + GpuName(g), GraphicsSections(g), withPrivate);
            Write(sb, "PC AND MOTHERBOARD", BoardSections(), withPrivate);
            foreach (DiskInfo d in Disks) Write(sb, "DRIVE: " + d.Model, StorageSections(d), withPrivate);
            foreach (DisplayInfo d in Displays) Write(sb, "SCREEN: " + DisplayTitle(d), DisplaySections(d), withPrivate);
            foreach (BatteryInfo b in Batteries) Write(sb, "BATTERY", BatterySections(b), withPrivate);
            return sb.ToString();
        }

        static void Write(StringBuilder sb, string title, List<HwSection> sections, bool withPrivate)
        {
            sb.AppendLine(); sb.AppendLine(title);
            foreach (HwSection s in sections)
            {
                sb.AppendLine("  " + s.Title);
                foreach (HwField f in s.Fields) if (withPrivate || !f.Private) sb.AppendLine("    " + (f.Label + ":").PadRight(27) + f.Value);
            }
        }
    }
}
