using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace TuneForge.Core.Hardware
{
    /// <summary>One record of the firmware's hardware table.</summary>
    public class SmbiosRecord
    {
        public int Type;
        public byte[] Data;                 // the formatted part, header included
        public List<string> Strings = new List<string>();

        public int Byte(int offset) { return offset < Data.Length ? Data[offset] : -1; }
        public int Word(int offset) { return offset + 1 < Data.Length ? Data[offset] | (Data[offset + 1] << 8) : -1; }
        public long DWord(int offset) { return offset + 3 < Data.Length ? (long)BitConverter.ToUInt32(Data, offset) : -1; }
        public ulong QWord(int offset) { return offset + 7 < Data.Length ? BitConverter.ToUInt64(Data, offset) : 0; }

        /// <summary>The text whose number is stored at the offset, or "" when there is none or it is a placeholder.</summary>
        public string Str(int offset)
        {
            int n = Byte(offset);
            if (n < 1 || n > Strings.Count) return "";
            return Smbios.Clean(Strings[n - 1]);
        }
    }

    public class MemoryModule
    {
        public string Slot, Bank, Manufacturer, PartNumber, Serial, Type, FormFactor;
        public long Bytes;                  // 0 = empty slot
        public int RatedSpeed, RunningSpeed, Ranks, DataWidth, TotalWidth, Millivolts;
        public bool Empty { get { return Bytes <= 0; } }
        public bool Ecc { get { return TotalWidth > 0 && DataWidth > 0 && TotalWidth > DataWidth; } }
        public bool Soldered { get { return FormFactor == "Soldered" || (Type ?? "").StartsWith("LPDDR", StringComparison.Ordinal) && FormFactor != "CAMM"; } }
    }

    public class ExpansionSlot
    {
        public string Name, Kind, Width;
        public bool? InUse;
    }

    /// <summary>
    /// Reads and decodes SMBIOS, the table in which the PC maker's firmware describes the board, the
    /// memory slots and the processor socket. Windows hands a copy to any program: no administrator
    /// rights, no driver. What it says is only as good as what the maker filled in, so placeholders
    /// such as "To be filled by O.E.M." are treated as missing.
    /// </summary>
    public class Smbios
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern uint GetSystemFirmwareTable(uint provider, uint id, byte[] buffer, uint size);

        public string Version = "";
        public List<SmbiosRecord> Records = new List<SmbiosRecord>();

        public static Smbios Read()
        {
            const uint RSMB = 0x52534D42;
            uint n = GetSystemFirmwareTable(RSMB, 0, null, 0);
            if (n < 8 || n > 16 * 1024 * 1024) return new Smbios();
            byte[] b = new byte[n];
            if (GetSystemFirmwareTable(RSMB, 0, b, n) != n) return new Smbios();
            return Parse(b);
        }

        /// <summary>Decodes a raw table: an 8-byte header, then records of a fixed part followed by its strings.</summary>
        public static Smbios Parse(byte[] raw)
        {
            Smbios s = new Smbios();
            if (raw == null || raw.Length < 8) return s;
            s.Version = raw[1] + "." + raw[2];
            long declared = 8 + (long)BitConverter.ToUInt32(raw, 4);
            int end = (int)Math.Min(raw.Length, declared);
            int p = 8;
            while (p + 4 <= end)
            {
                int len = raw[p + 1];
                if (len < 4 || p + len > end) break;            // damaged table: keep what was read so far
                SmbiosRecord r = new SmbiosRecord();
                r.Type = raw[p];
                r.Data = new byte[len];
                Array.Copy(raw, p, r.Data, 0, len);
                int q = p + len;
                StringBuilder sb = new StringBuilder();
                while (q < end && raw[q] != 0)
                {
                    sb.Length = 0;
                    while (q < end && raw[q] != 0) { sb.Append((char)raw[q]); q++; }
                    r.Strings.Add(sb.ToString());
                    q++;
                }
                s.Records.Add(r);
                // A record without strings still ends with two zero bytes.
                p = r.Strings.Count == 0 ? q + 2 : q + 1;
                if (r.Type == 127) break;
            }
            return s;
        }

        public List<SmbiosRecord> All(int type)
        {
            return Records.FindAll(delegate(SmbiosRecord r) { return r.Type == type; });
        }

        public SmbiosRecord First(int type)
        {
            return Records.Find(delegate(SmbiosRecord r) { return r.Type == type; });
        }

        static readonly string[] Placeholders =
        {
            "to be filled by o.e.m.", "to be filled by oem", "default string", "system product name", "system manufacturer",
            "system version", "system serial number", "not specified", "not available", "not applicable", "none", "n/a", "unknown",
            "o.e.m.", "oem", "undefined", "no dimm", "empty", "sku", "chassis serial number", "base board serial number", "0123456789", "123456789"
        };

        /// <summary>Trims a firmware string and turns the usual placeholders into "".</summary>
        public static string Clean(string text)
        {
            string t = (text ?? "").Trim(' ', '\0', '\t', '\r', '\n');
            if (t.Length == 0) return "";
            string low = t.ToLowerInvariant();
            foreach (string p in Placeholders) if (low == p) return "";
            string solid = low.Replace(" ", "");
            bool same = solid.Length > 2;
            for (int i = 1; i < solid.Length && same; i++) same = solid[i] == solid[0];
            if (same && (solid[0] == '0' || solid[0] == 'f' || solid[0] == 'x' || solid[0] == '.' || solid[0] == '-')) return "";
            return t;
        }

        // ------------------------------------------------------------------ memory
        public List<MemoryModule> MemoryModules()
        {
            List<MemoryModule> list = new List<MemoryModule>();
            foreach (SmbiosRecord r in All(17))
            {
                MemoryModule m = new MemoryModule();
                m.Slot = r.Str(0x10); m.Bank = r.Str(0x11);
                int size = r.Word(0x0C);
                if (size == 0x7FFF) m.Bytes = (r.DWord(0x1C) & 0x7FFFFFFF) * 1024L * 1024L;
                else if (size > 0 && size != 0xFFFF) m.Bytes = (size & 0x8000) != 0 ? (size & 0x7FFF) * 1024L : size * 1024L * 1024L;
                m.FormFactor = MemoryFormFactor(r.Byte(0x0E));
                m.Type = MemoryType(r.Byte(0x12));
                if (m.Type == "Flash" ) continue;                // the BIOS chip on some boards
                int total = r.Word(0x08), data = r.Word(0x0A);
                m.TotalWidth = total > 0 && total != 0xFFFF ? total : 0;
                m.DataWidth = data > 0 && data != 0xFFFF ? data : 0;
                m.RatedSpeed = Speed(r.Word(0x15), r.DWord(0x54));
                m.RunningSpeed = Speed(r.Word(0x20), r.DWord(0x58));
                m.Manufacturer = ModuleMaker(r.Str(0x17), r.Word(0x2C));
                m.Serial = r.Str(0x18);
                m.PartNumber = r.Str(0x1A);
                int rank = r.Byte(0x1B);
                m.Ranks = rank > 0 ? rank & 0x0F : 0;
                int mv = r.Word(0x26);
                m.Millivolts = mv > 0 && mv != 0xFFFF ? mv : 0;
                list.Add(m);
            }
            return list;
        }

        static int Speed(int word, long extended)
        {
            if (word == 0xFFFF) return extended > 0 ? (int)(extended & 0x7FFFFFFF) : 0;
            return word > 0 ? word : 0;
        }

        /// <summary>The most memory the board supports, in bytes, and how many slots it has. 0 when not stated.</summary>
        public long MaxMemory(out int slots)
        {
            slots = 0;
            long max = 0;
            foreach (SmbiosRecord r in All(16))
            {
                if (r.Byte(0x05) != 3) continue;                // 3 = system memory (others are video, flash…)
                slots += Math.Max(0, r.Word(0x0D));
                long kb = r.DWord(0x07);
                if (kb == 0x80000000L) max += (long)r.QWord(0x0F);
                else if (kb > 0) max += kb * 1024L;
            }
            return max;
        }

        public static string MemoryType(int code)
        {
            switch (code)
            {
                case 0x07: return "RAM";
                case 0x09: return "Flash";
                case 0x0F: return "SDRAM";
                case 0x12: return "DDR"; case 0x13: return "DDR2"; case 0x14: return "DDR2 FB-DIMM"; case 0x18: return "DDR3";
                case 0x1A: return "DDR4"; case 0x1B: return "LPDDR"; case 0x1C: return "LPDDR2"; case 0x1D: return "LPDDR3"; case 0x1E: return "LPDDR4";
                case 0x20: return "HBM"; case 0x21: return "HBM2"; case 0x22: return "DDR5"; case 0x23: return "LPDDR5"; case 0x24: return "HBM3";
            }
            return "";
        }

        public static string MemoryFormFactor(int code)
        {
            switch (code)
            {
                case 0x03: return "SIMM"; case 0x08: return "Proprietary card"; case 0x09: return "DIMM"; case 0x0B: return "Soldered";
                case 0x0C: return "RIMM"; case 0x0D: return "SO-DIMM"; case 0x0F: return "FB-DIMM"; case 0x10: return "On-die"; case 0x11: return "CAMM";
            }
            return "";
        }

        /// <summary>
        /// The maker's name. Some boards store it as text, others only as the JEDEC number (two bytes: how
        /// many continuation codes, then the code; the top bit of each is a parity bit).
        /// </summary>
        public static string ModuleMaker(string text, int id)
        {
            string byId = null;
            if (id > 0 && id != 0xFFFF) byId = JedecMaker(id & 0x7F, (id >> 8) & 0x7F);
            string t = text ?? "";
            bool hex = t.Length >= 4 && t.Length % 2 == 0;
            for (int i = 0; i < t.Length && hex; i++) hex = Uri.IsHexDigit(t[i]);
            if (hex)
            {
                int b0 = Convert.ToInt32(t.Substring(0, 2), 16) & 0x7F, b1 = Convert.ToInt32(t.Substring(2, 2), 16) & 0x7F;
                return byId ?? JedecMaker(b0, b1) ?? t;
            }
            if (t.Length > 0) return t;
            return byId ?? "";
        }

        static string JedecMaker(int bank, int code)
        {
            switch ((bank << 8) | code)
            {
                case 0x004E: return "Samsung"; case 0x002D: return "SK hynix"; case 0x002C: return "Micron";
                case 0x0118: return "Kingston"; case 0x014F: return "Transcend"; case 0x017A: return "Apacer";
                case 0x021E: return "Corsair"; case 0x030B: return "Nanya"; case 0x044B: return "ADATA";
                case 0x044D: return "G.Skill"; case 0x046F: return "Team Group"; case 0x0502: return "Patriot";
                case 0x051B: return "Crucial"; case 0x0A11: return "CXMT";
            }
            return null;
        }

        // ------------------------------------------------------------------ board, case, slots
        public static string ProcessorSocket(int code)
        {
            string[] from24 =
            {
                "BGA1155", "LGA1356", "LGA2011", "FS1", "FS2", "FM1", "FM2", "LGA2011-3", "LGA1356-3", "LGA1150", "BGA1168", "BGA1234", "BGA1364",
                "AM4", "LGA1151", "BGA1356", "BGA1440", "BGA1515", "LGA3647-1", "SP3", "SP3r2", "LGA2066", "BGA1392", "BGA1510", "BGA1528", "LGA4189",
                "LGA1200", "LGA4677", "LGA1700", "BGA1744", "BGA1781", "BGA1211", "BGA2422", "LGA1211", "LGA2422", "LGA5773", "BGA5773", "AM5", "SP5",
                "SP6", "BGA883", "BGA1190", "BGA4129", "LGA4710", "LGA7529"
            };
            if (code >= 0x24 && code < 0x24 + from24.Length) return from24[code - 0x24];
            switch (code)
            {
                case 0x15: return "LGA775"; case 0x17: return "AM2"; case 0x19: return "LGA1366"; case 0x1B: return "AM3"; case 0x1D: return "LGA1156";
            }
            return "";
        }

        /// <summary>What kind of case the maker says this is, and whether it is something you carry around.</summary>
        public static string Chassis(int code, out bool portable)
        {
            code &= 0x7F;
            portable = code == 8 || code == 9 || code == 10 || code == 11 || code == 14 || code == 30 || code == 31 || code == 32;
            switch (code)
            {
                case 3: return "Desktop"; case 4: return "Low-profile desktop"; case 5: return "Pizza-box desktop"; case 6: return "Mini tower"; case 7: return "Tower";
                case 8: return "Portable"; case 9: return "Laptop"; case 10: return "Laptop"; case 11: return "Handheld"; case 13: return "All-in-one"; case 14: return "Small laptop";
                case 15: return "Small desktop"; case 17: return "Server"; case 23: return "Rack server"; case 24: return "Sealed-case PC"; case 30: return "Tablet";
                case 31: return "2-in-1 convertible"; case 32: return "2-in-1 detachable"; case 34: return "Embedded PC"; case 35: return "Mini PC"; case 36: return "Stick PC";
            }
            return "";
        }

        public List<ExpansionSlot> Slots()
        {
            List<ExpansionSlot> list = new List<ExpansionSlot>();
            foreach (SmbiosRecord r in All(9))
            {
                ExpansionSlot e = new ExpansionSlot();
                e.Name = r.Str(0x04);
                e.Kind = SlotKind(r.Byte(0x05));
                int w = r.Byte(0x06);
                e.Width = w == 8 ? "x1" : w == 9 ? "x2" : w == 10 ? "x4" : w == 11 ? "x8" : w == 13 ? "x16" : "";
                int u = r.Byte(0x07);
                e.InUse = u == 4 ? true : u == 3 ? (bool?)false : null;
                if (e.Kind.Length > 0) list.Add(e);
            }
            return list;
        }

        /// <summary>The broad kind only. The exact PCI Express generation in this field is often wrong, so it is not shown.</summary>
        static string SlotKind(int code)
        {
            if (code == 0x06) return "PCI";
            if (code >= 0x14 && code <= 0x17) return "M.2";
            if (code >= 0xA5) return "PCI Express";
            return "";
        }
    }
}
