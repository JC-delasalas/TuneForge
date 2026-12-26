using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace TuneForge.Core.Hardware
{
    public class DisplayInfo
    {
        public string Name = "", Maker = "", ModelCode = "", Connection = "", Adapter = "", Made = "";
        public int Width, Height, NativeWidth, NativeHeight, BitsPerColor, WidthMm, HeightMm, MaxRefresh;
        public double RefreshHz;
        public bool Internal, HdrSupported, HdrOn;

        public double DiagonalInches { get { return WidthMm > 0 && HeightMm > 0 ? Math.Sqrt((double)WidthMm * WidthMm + (double)HeightMm * HeightMm) / 25.4 : 0; } }
        public double PixelsPerInch { get { return DiagonalInches > 0 && NativeWidth > 0 ? Math.Sqrt((double)NativeWidth * NativeWidth + (double)NativeHeight * NativeHeight) / DiagonalInches : 0; } }
        public bool BelowNative { get { return NativeWidth > 0 && Width > 0 && (long)Width * Height < (long)NativeWidth * NativeHeight; } }
    }

    /// <summary>Connected displays: the mode Windows drives them in, and what the panel says about itself (EDID).</summary>
    public static class DisplayReader
    {
        [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
        [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, byte[] path, ref uint modes, byte[] mode, IntPtr topology);
        [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(byte[] packet);

        const int PathSize = 72, ModeSize = 64;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string device, int mode, byte[] devmode);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevicesW(string device, uint index, byte[] info, uint flags);

        /// <summary>The fastest refresh rate offered at the current resolution, and the name of the graphics card behind it.</summary>
        static void ReadModes(DisplayInfo d, string gdiName)
        {
            // DEVMODEW is 220 bytes: dmSize at 68, width at 172, height at 176, frequency at 184.
            for (int i = 0; i < 4000; i++)
            {
                byte[] m = new byte[220];
                BitConverter.GetBytes((short)220).CopyTo(m, 68);
                if (!EnumDisplaySettingsW(gdiName, i, m)) break;
                if (BitConverter.ToInt32(m, 172) == d.Width && BitConverter.ToInt32(m, 176) == d.Height) d.MaxRefresh = Math.Max(d.MaxRefresh, BitConverter.ToInt32(m, 184));
            }
            // DISPLAY_DEVICEW is 840 bytes: name at 4 (32 characters), description at 68 (128 characters).
            for (uint i = 0; i < 64; i++)
            {
                byte[] a = new byte[840];
                BitConverter.GetBytes(840).CopyTo(a, 0);
                if (!EnumDisplayDevicesW(null, i, a, 0)) break;
                if (Wide(a, 4, 32) == gdiName) { d.Adapter = Wide(a, 68, 128); break; }
            }
        }

        public static List<DisplayInfo> Read()
        {
            List<DisplayInfo> list = new List<DisplayInfo>();
            uint np, nm;
            if (GetDisplayConfigBufferSizes(2, out np, out nm) != 0 || np == 0) return list;         // only active paths
            byte[] paths = new byte[np * PathSize], modes = new byte[nm * ModeSize];
            if (QueryDisplayConfig(2, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return list;
            for (int i = 0; i < np; i++)
            {
                int p = i * PathSize;
                // DISPLAYCONFIG_PATH_INFO: source {luid 8, id 4, modeIdx 4, status 4} then target {luid 8, id 4, modeIdx 4, technology 4, …, refresh num 4, den 4}
                DisplayInfo d = new DisplayInfo();
                int sourceMode = BitConverter.ToInt32(paths, p + 12);
                int t = p + 20;
                int tech = BitConverter.ToInt32(paths, t + 16);
                uint num = BitConverter.ToUInt32(paths, t + 28), den = BitConverter.ToUInt32(paths, t + 32);
                if (den > 0) d.RefreshHz = (double)num / den;
                d.Connection = Connector(tech);
                d.Internal = tech == unchecked((int)0x80000000) || tech == 11 || tech == 6 || tech == 13;
                if (sourceMode >= 0 && sourceMode < nm)
                {
                    int m = sourceMode * ModeSize;
                    if (BitConverter.ToInt32(modes, m) == 1) { d.Width = BitConverter.ToInt32(modes, m + 16); d.Height = BitConverter.ToInt32(modes, m + 20); }
                }
                // Friendly name and the path that leads to the EDID.
                byte[] name = Packet(2, 420, paths, t);
                if (DisplayConfigGetDeviceInfo(name) == 0)
                {
                    d.Name = Wide(name, 36, 64);
                    ReadEdid(d, Wide(name, 164, 128));
                }
                // Windows 11 24H2 and later tell HDR apart from plain colour management; the older question answers "yes" to both.
                byte[] hdr = Packet(15, 36, paths, t);
                if (DisplayConfigGetDeviceInfo(hdr) == 0)
                {
                    d.HdrSupported = (BitConverter.ToUInt32(hdr, 20) & 16) != 0; d.HdrOn = BitConverter.ToInt32(hdr, 32) == 2;
                    int bpc = BitConverter.ToInt32(hdr, 28);
                    if (bpc >= 6 && bpc <= 16) d.BitsPerColor = bpc;
                }
                else if (DisplayConfigGetDeviceInfo(hdr = Packet(9, 32, paths, t)) == 0)
                {
                    uint v = BitConverter.ToUInt32(hdr, 20);
                    d.HdrSupported = (v & 1) != 0; d.HdrOn = (v & 2) != 0;
                    int bpc = BitConverter.ToInt32(hdr, 28);
                    if (bpc >= 6 && bpc <= 16) d.BitsPerColor = bpc;
                }
                byte[] src = new byte[84];
                BitConverter.GetBytes(1).CopyTo(src, 0); BitConverter.GetBytes(84).CopyTo(src, 4); Array.Copy(paths, p, src, 8, 12);
                if (DisplayConfigGetDeviceInfo(src) == 0) ReadModes(d, Wide(src, 20, 32));
                if (d.Name.Length == 0) d.Name = d.Internal ? "Built-in screen" : (d.Maker + " " + d.ModelCode).Trim();
                if (d.Name.Length == 0) d.Name = "Display " + (i + 1);
                list.Add(d);
            }
            return list;
        }

        static byte[] Packet(int type, int size, byte[] path, int target)
        {
            byte[] b = new byte[size];
            BitConverter.GetBytes(type).CopyTo(b, 0);
            BitConverter.GetBytes(size).CopyTo(b, 4);
            Array.Copy(path, target, b, 8, 12);                    // adapter LUID and target id
            return b;
        }

        static string Wide(byte[] b, int offset, int chars)
        {
            string s = Encoding.Unicode.GetString(b, offset, chars * 2);
            int z = s.IndexOf('\0');
            return (z >= 0 ? s.Substring(0, z) : s).Trim();
        }

        static string Connector(int tech)
        {
            switch (tech)
            {
                case 0: return "VGA"; case 4: return "DVI"; case 5: return "HDMI"; case 6: case 11: case 13: return "Built-in panel"; case 10: return "DisplayPort";
                case 15: return "Miracast (wireless)"; case 16: return "Indirect (USB or dock)"; case 17: return "Virtual"; case 18: return "DisplayPort over USB-C";
            }
            return tech == unchecked((int)0x80000000) ? "Built-in panel" : "";
        }

        /// <param name="devicePath">\\?\DISPLAY#MAKER123#instance#{guid}</param>
        static void ReadEdid(DisplayInfo d, string devicePath)
        {
            string[] p = (devicePath ?? "").Split('#');
            if (p.Length < 3) return;
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\DISPLAY\" + p[1] + "\\" + p[2] + @"\Device Parameters"))
                {
                    byte[] e = k == null ? null : k.GetValue("EDID") as byte[];
                    if (e != null) DecodeEdid(e, d);
                }
            }
            catch { }
        }

        /// <summary>The 128-byte block every panel carries. Layout fixed by the VESA EDID standard.</summary>
        public static bool DecodeEdid(byte[] e, DisplayInfo d)
        {
            if (e == null || e.Length < 128 || e[0] != 0 || e[1] != 0xFF || e[6] != 0xFF || e[7] != 0) return false;
            int id = (e[8] << 8) | e[9];
            string code = "" + (char)('A' + ((id >> 10) & 31) - 1) + (char)('A' + ((id >> 5) & 31) - 1) + (char)('A' + (id & 31) - 1);
            d.Maker = Maker(code);
            d.ModelCode = code + (e[10] | (e[11] << 8)).ToString("X4");
            int year = 1990 + e[17];
            if (e[17] > 0 && year < 2100) d.Made = (e[16] >= 1 && e[16] <= 53 ? "Week " + e[16] + " of " : "") + year;
            if ((e[20] & 0x80) != 0 && d.BitsPerColor == 0)
            {
                int depth = (e[20] >> 4) & 7;
                if (depth >= 1 && depth <= 6) d.BitsPerColor = 4 + depth * 2;
            }
            // Four 18-byte descriptors: detailed timings (the first is the native mode) or text.
            for (int o = 54; o + 18 <= 126; o += 18)
            {
                int clock = e[o] | (e[o + 1] << 8);
                if (clock > 0)
                {
                    int w = e[o + 2] | ((e[o + 4] & 0xF0) << 4), h = e[o + 5] | ((e[o + 7] & 0xF0) << 4);
                    int wBlank = e[o + 3] | ((e[o + 4] & 0x0F) << 8), hBlank = e[o + 6] | ((e[o + 7] & 0x0F) << 8);
                    if (d.NativeWidth == 0)
                    {
                        d.NativeWidth = w; d.NativeHeight = h;
                        d.WidthMm = e[o + 12] | ((e[o + 14] & 0xF0) << 4); d.HeightMm = e[o + 13] | ((e[o + 14] & 0x0F) << 8);
                    }
                    long total = (long)(w + wBlank) * (h + hBlank);
                    if (w == d.NativeWidth && total > 0) d.MaxRefresh = Math.Max(d.MaxRefresh, (int)Math.Round(clock * 10000.0 / total));
                }
                else if (e[o + 3] == 0xFC && d.Name.Length == 0) d.Name = Encoding.ASCII.GetString(e, o + 5, 13).Split('\n')[0].Trim();
            }
            if (d.WidthMm < 50 || d.HeightMm < 50) { d.WidthMm = e[21] * 10; d.HeightMm = e[22] * 10; }
            return true;
        }

        static string Maker(string code)
        {
            switch (code)
            {
                case "AUO": return "AU Optronics"; case "BOE": return "BOE"; case "CMN": return "Innolux (Chi Mei)"; case "LGD": return "LG Display"; case "SDC": return "Samsung Display"; case "SHP": return "Sharp"; case "IVO": return "InfoVision"; case "CSO": return "CSOT";
                case "SAM": return "Samsung"; case "GSM": return "LG"; case "DEL": return "Dell"; case "ACR": return "Acer"; case "AUS": return "ASUS"; case "BNQ": return "BenQ"; case "MSI": return "MSI"; case "AOC": return "AOC"; case "HWP": case "HPN": return "HP";
                case "LEN": return "Lenovo"; case "PHL": return "Philips"; case "VSC": return "ViewSonic"; case "GBT": return "Gigabyte"; case "SNY": return "Sony"; case "APP": return "Apple"; case "XMI": return "Xiaomi"; case "HKC": return "HKC"; case "EIZ": case "ENC": return "EIZO"; case "IVM": return "iiyama";
            }
            return code;
        }
    }
}
