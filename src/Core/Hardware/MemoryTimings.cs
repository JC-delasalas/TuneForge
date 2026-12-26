using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace TuneForge.Core.Hardware
{
    /// <summary>One speed a module offers. Kind is JEDEC (the standard), XMP or EXPO (the maker's faster settings).</summary>
    public class MemoryProfile
    {
        public string Kind = "", Timings = "";
        public int ClockMhz;
        public double Volts;
        public bool Faster { get { return Kind != "JEDEC"; } }
        public int Speed { get { return ClockMhz * 2; } }
    }

    public class ModuleDetail
    {
        public string PartNumber = "", ChipMaker = "", Made = "";
        public long Bytes;
        public List<MemoryProfile> Profiles = new List<MemoryProfile>();
    }

    /// <summary>
    /// Memory timings and XMP profiles. Reading them takes a kernel driver, which TuneForge does not install,
    /// so they come from a text report the user saved with CPU-Z. The report is treated as untrusted text:
    /// only the lines below are looked at, every value is limited, and serial numbers are not kept.
    /// </summary>
    public class MemoryTimings
    {
        public DateTime When;                       // when the report was saved
        public string For = "";                     // the memory it belongs to, see FingerOf
        public double ClockMhz, Cl;
        public int Trcd, Trp, Tras, Trc, Trfc;
        public string CommandRate = "";
        public List<ModuleDetail> Modules = new List<ModuleDetail>();

        const int MaxBytes = 4 * 1024 * 1024, MaxModules = 32, MaxProfiles = 32;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>The first word arrives after this many nanoseconds. It makes kits of different speeds comparable.</summary>
        public double DelayNs { get { return Cl > 0 && ClockMhz > 0 ? Cl * 1000 / ClockMhz : 0; } }

        /// <summary>The fastest XMP or EXPO profile that every module with details has, or null.</summary>
        public MemoryProfile FastestExtra
        {
            get
            {
                MemoryProfile best = null;
                foreach (ModuleDetail m in Modules)
                {
                    MemoryProfile mine = null;
                    foreach (MemoryProfile p in m.Profiles) if (p.Faster && (mine == null || p.ClockMhz > mine.ClockMhz)) mine = p;
                    if (mine == null) return null;
                    if (best == null || mine.ClockMhz < best.ClockMhz) best = mine;
                }
                return best;
            }
        }

        /// <summary>Changes when a module, the running speed or the BIOS changes: each can change the timings.</summary>
        public static string FingerOf(HardwareInfo h)
        {
            StringBuilder sb = new StringBuilder();
            foreach (HwPart p in HardwareHistory.PartsOf(h)) if (p.Kind == "Memory" || p.Kind == "BIOS") sb.Append(p.Id).Append(' ');
            return sb.Append(h.Memory.Speed).ToString();
        }

        // ------------------------------------------------------------------ reading a report
        /// <summary>Reads a report and checks that it is about this PC. Throws InvalidDataException with a message for the user.</summary>
        public static MemoryTimings FromReport(string path, HardwareInfo pc)
        {
            byte[] b;
            using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (f.Length > MaxBytes) throw new InvalidDataException("This file is too large to be a report from CPU-Z.");
                b = new byte[(int)f.Length];
                int got = 0, n;
                while (got < b.Length && (n = f.Read(b, got, b.Length - got)) > 0) got += n;
            }
            MemoryTimings t = Parse(Encoding.Default.GetString(b), pc);
            t.When = File.GetLastWriteTime(path);
            return t;
        }

        public static MemoryTimings Parse(string text, HardwareInfo pc)
        {
            text = (text ?? "").Replace("\r", "");
            if (!text.TrimStart('\uFEFF', ' ', '\n').StartsWith("CPU-Z TXT Report", StringComparison.Ordinal))
                throw new InvalidDataException("This is not a text report from CPU-Z. In CPU-Z, open Tools and choose Save Report (.TXT).");

            string cpu = Find(text, @"^\tSpecification\t+(.+)$");
            if (cpu.Length > 0 && pc.Cpu.Specification.Length > 0 && Plain(cpu) != Plain(pc.Cpu.Specification))
                throw new InvalidDataException("This report is about another processor (" + Clean(cpu) + "). Save a new one on this PC.");

            MemoryTimings t = new MemoryTimings();
            t.ClockMhz = Limit(Find(text, @"^Memory Frequency\t+([\d.]+) MHz"), 10000);
            t.Cl = Limit(Running(text, "CL"), 200);
            t.Trcd = (int)Limit(Running(text, "tRCD(?:RD)?"), 500);
            t.Trp = (int)Limit(Running(text, "tRP"), 500);
            t.Tras = (int)Limit(Running(text, "tRAS"), 1000);
            t.Trc = (int)Limit(Running(text, "tRC"), 1000);
            t.Trfc = (int)Limit(Running(text, @"tRFC\d?"), 5000);
            t.CommandRate = Find(text, @"^[^\t\n]*\(CR\)\t+(\dT)");

            string spd = Section(text, "Memory SPD");
            foreach (string block in Regex.Split(spd, @"^DIMM #\t+\d+\s*$", RegexOptions.Multiline))
            {
                double size = Limit(Find(block, @"^\tSize\t+(\d+) MBytes"), 4194304);
                if (size <= 0 || t.Modules.Count >= MaxModules) continue;
                ModuleDetail m = new ModuleDetail();
                m.Bytes = (long)size * 1048576;
                m.PartNumber = Clean(Find(block, @"^\tPart number\t+(.+)$"));
                m.ChipMaker = Clean(Find(block, @"^\tSDRAM Manufacturer[^\t\n]*\t+([^\t\n(]+)"));
                Match made = Regex.Match(block, @"^\tManufacturing date\t+Week (\d{1,2})/Year (\d{2})\s*$", RegexOptions.Multiline);
                if (made.Success) m.Made = "Week " + int.Parse(made.Groups[1].Value, Inv) + " of 20" + made.Groups[2].Value;
                foreach (Match p in Regex.Matches(block, @"^\t(JEDEC|XMP|EXPO|AMP) #\d+\t+([\d.]+(?:-(?:[\d.]+T?|n\.?a\.?))+) @ (\d+) MHz(?: \(([\d.]+) V)?", RegexOptions.Multiline))
                {
                    if (m.Profiles.Count >= MaxProfiles) break;
                    MemoryProfile x = new MemoryProfile();
                    x.Kind = p.Groups[1].Value;
                    x.Timings = Tidy(p.Groups[2].Value);
                    x.ClockMhz = (int)Limit(p.Groups[3].Value, 10000);
                    x.Volts = Limit(p.Groups[4].Value, 5);
                    if (x.ClockMhz > 0 && x.Timings.Length > 0) m.Profiles.Add(x);
                }
                t.Modules.Add(m);
            }
            if (t.Cl <= 0 && !t.Modules.Exists(delegate(ModuleDetail m) { return m.Profiles.Count > 0; }))
                throw new InvalidDataException("This report has no memory timings. Start CPU-Z as administrator and save the report again.");
            CheckSame(t, text, pc);
            t.For = FingerOf(pc);
            return t;
        }

        /// <summary>Every module in the report must be one of this PC's. CPU-Z may miss a module, so fewer is fine.</summary>
        static void CheckSame(MemoryTimings t, string text, HardwareInfo pc)
        {
            List<MemoryModule> left = pc.Memory.Modules.FindAll(delegate(MemoryModule m) { return !m.Empty; });
            const string Other = " Save a new report on this PC, with the memory it has now.";
            foreach (ModuleDetail d in t.Modules)
            {
                MemoryModule hit = left.Find(delegate(MemoryModule m) { return Fits(d, m); });
                if (hit == null) throw new InvalidDataException("This report lists memory this PC does not have (" + (HardwareInfo.MemorySize(d.Bytes) + " " + d.PartNumber).Trim() + ")." + Other);
                left.Remove(hit);
            }
            double gb = Limit(Find(text, @"^Memory Size\t+(\d+) GBytes"), 1048576);
            if (gb > 0 && pc.Memory.Installed > 0 && Math.Abs(gb - pc.Memory.Installed / 1073741824.0) >= 1)
                throw new InvalidDataException("This report is about " + gb.ToString("0", Inv) + " GB of memory and this PC has " + HardwareInfo.MemorySize(pc.Memory.Installed) + "." + Other);
        }

        internal static bool Fits(ModuleDetail d, MemoryModule m)
        {
            if (m.Empty || d.Bytes != m.Bytes) return false;
            string a = Plain(d.PartNumber), b = Plain(m.PartNumber);
            return a.Length == 0 || b.Length == 0 || a.Contains(b) || b.Contains(a);
        }

        // ------------------------------------------------------------------ small helpers
        static string Find(string text, string pattern)
        {
            Match m = Regex.Match(text, pattern, RegexOptions.Multiline);
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }

        /// <summary>The value the memory runs with now, found by the short name CPU-Z puts in brackets.</summary>
        static string Running(string text, string name) { return Find(text, @"^[^\t\n]*\(" + name + @"\)\t+([\d.]+)"); }

        static double Limit(string s, double most)
        {
            double v;
            return double.TryParse(s, NumberStyles.AllowDecimalPoint, Inv, out v) && v > 0 && v <= most ? v : 0;
        }

        static string Plain(string s) { return Regex.Replace(s ?? "", @"[^A-Za-z0-9]", "").ToUpperInvariant(); }

        static string Clean(string s)
        {
            s = Regex.Replace(s ?? "", @"[^\x20-\x7E]", "").Trim();
            return s.Length > 48 ? s.Substring(0, 48).Trim() : s;
        }

        /// <summary>"16.0-18-18-38-56-n.a" becomes "16-18-18-38-56".</summary>
        static string Tidy(string s)
        {
            List<string> l = new List<string>();
            foreach (string part in s.Split('-'))
            {
                if (part.StartsWith("n", StringComparison.Ordinal) || part.Length > 6 || l.Count == 6) break;
                l.Add(part.EndsWith(".0", StringComparison.Ordinal) ? part.Substring(0, part.Length - 2) : part);
            }
            return l.Count < 3 ? "" : string.Join("-", l.ToArray());
        }

        /// <summary>The text between a heading and the next one. A heading is a line with a ruler of dashes below it.</summary>
        static string Section(string text, string title)
        {
            int a = text.IndexOf("\n" + title + "\n---", StringComparison.Ordinal);
            if (a < 0) return "";
            a = text.IndexOf('\n', a + title.Length + 2);
            Match next = Regex.Match(text.Substring(a + 1), @"^[A-Z][^\t\n]*\n-{20,}$", RegexOptions.Multiline);
            return next.Success ? text.Substring(a + 1, next.Index) : text.Substring(a + 1);
        }

        /// <summary>False when a stored copy is damaged. Missing texts and lists are filled in.</summary>
        internal bool Repair()
        {
            if (string.IsNullOrEmpty(For) || Modules == null) return false;
            CommandRate = CommandRate ?? "";
            Modules.RemoveAll(delegate(ModuleDetail m) { return m == null || m.Profiles == null; });
            foreach (ModuleDetail m in Modules)
            {
                m.PartNumber = m.PartNumber ?? ""; m.ChipMaker = m.ChipMaker ?? ""; m.Made = m.Made ?? "";
                m.Profiles.RemoveAll(delegate(MemoryProfile p) { return p == null || p.Kind == null || p.Timings == null; });
            }
            When = When.ToLocalTime();
            return true;
        }
    }
}
