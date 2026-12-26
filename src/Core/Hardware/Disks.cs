using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TuneForge.Core.Hardware
{
    public class VolumeInfo { public string Letter, Label, FileSystem; public long Total, Free; }

    public class DiskInfo
    {
        public int Number;
        public string Model = "", Firmware = "", Serial = "", Bus = "", Media = "", Protocol = "";
        public long Bytes;
        public bool Removable, External;
        public PcieLink Link;
        public List<VolumeInfo> Volumes = new List<VolumeInfo>();

        // Health. -1 (or NaN) = the drive does not say, or only says so to an administrator.
        public int Temperature = -1, UsedPercent = -1, SparePercent = -1, SpareThreshold = -1, CriticalWarning = -1;
        public double BytesWritten = double.NaN, BytesRead = double.NaN;
        public long PowerOnHours = -1, PowerCycles = -1, UnsafeShutdowns = -1, MediaErrors = -1;
        public int WindowsHealth = -1;                       // 0 healthy, 1 warning, 2 unhealthy

        public bool HasHealth { get { return UsedPercent >= 0 || PowerOnHours >= 0; } }
        /// <summary>What is left of the write endurance the maker rated, 0 to 100, or -1.</summary>
        public int LifeLeft { get { return UsedPercent < 0 ? -1 : Math.Max(0, 100 - UsedPercent); } }
    }

    /// <summary>
    /// Drives, their connection and, for NVMe drives, the health log they keep. The drive is opened
    /// without read or write access: enough to ask what it is, not enough to touch data.
    /// </summary>
    public static class DiskReader
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] input, int inLen, byte[] output, int outLen, out int returned, IntPtr overlapped);

        const uint QueryProperty = 0x2D1400, VolumeExtents = 0x560000;

        static SafeFileHandle Open(string path) { return CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); }

        public static List<DiskInfo> Read()
        {
            List<DiskInfo> list = new List<DiskInfo>();
            const string storage = @"root\Microsoft\Windows\Storage";
            List<Dictionary<string, object>> physical = Wmi.TryQuery(storage, "SELECT DeviceId, MediaType, BusType, HealthStatus, SpindleSpeed, Size FROM MSFT_PhysicalDisk");
            foreach (Dictionary<string, object> r in Wmi.TryQuery(@"root\cimv2", "SELECT Index, Model, Size, FirmwareRevision, SerialNumber, PNPDeviceID, InterfaceType, MediaType FROM Win32_DiskDrive"))
            {
                DiskInfo d = new DiskInfo();
                d.Number = (int)Wmi.Long(r, "Index");
                d.Model = Tidy(Wmi.Str(r, "Model"));
                d.Bytes = Wmi.Long(r, "Size");
                d.Firmware = Wmi.Str(r, "FirmwareRevision");
                d.Serial = Smbios.Clean(Wmi.Str(r, "SerialNumber"));
                Dictionary<string, object> ph = physical.Find(delegate(Dictionary<string, object> x) { return Wmi.Str(x, "DeviceId") == d.Number.ToString(); });
                int bus = ph != null ? (int)Wmi.Long(ph, "BusType") : 0;
                d.Bus = BusName(bus);
                d.Removable = Wmi.Str(r, "MediaType").IndexOf("Removable", StringComparison.OrdinalIgnoreCase) >= 0;
                d.External = bus == 7 || bus == 12 || bus == 13 || bus == 4 || Wmi.Str(r, "InterfaceType") == "USB";
                if (ph != null)
                {
                    long media = Wmi.Long(ph, "MediaType"), rpm = Wmi.Long(ph, "SpindleSpeed");
                    d.Media = bus == 17 || media == 4 ? "SSD" : media == 3 ? "Hard disk" + (rpm > 0 && rpm < 100000 ? ", " + rpm.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " rpm" : "") : "";
                    d.WindowsHealth = (int)Wmi.Long(ph, "HealthStatus");
                }
                try { ReadDescriptor(d); } catch { }
                if (bus == 17) { try { ReadNvme(d); } catch { } }
                if (!d.External && (bus == 17 || bus == 8)) d.Link = DevNode.Link(Wmi.Str(r, "PNPDeviceID"));
                if (!d.HasHealth && Elevation.IsElevated) ReadCounters(d, storage);
                list.Add(d);
            }
            try { ReadVolumes(list); } catch { }
            // Internal drives first, in the order Windows numbers them.
            list.Sort(delegate(DiskInfo a, DiskInfo b)
            {
                if (a.External != b.External) return a.External ? 1 : -1;
                return a.Number.CompareTo(b.Number);
            });
            return list;
        }

        /// <summary>
        /// The name and firmware the drive itself reports now. Windows' device list keeps the name of the drive
        /// first seen on a connector, so after a drive is swapped it can still show the old one.
        /// </summary>
        static void ReadDescriptor(DiskInfo d)
        {
            using (SafeFileHandle h = Open(@"\\.\PhysicalDrive" + d.Number))
            {
                if (h.IsInvalid) return;
                byte[] b = new byte[1024];
                int got;
                if (DeviceIoControl(h, QueryProperty, new byte[12], 12, b, b.Length, out got, IntPtr.Zero) && got >= 36) DecodeDescriptor(b, got, d);
            }
        }

        /// <summary>STORAGE_DEVICE_DESCRIPTOR: offsets of the vendor, product, revision and serial texts at 12, 16, 20 and 24.</summary>
        public static void DecodeDescriptor(byte[] b, int length, DiskInfo d)
        {
            string vendor = AsciiAt(b, 12, length), product = AsciiAt(b, 16, length), revision = AsciiAt(b, 20, length);
            if (product.Length > 0) d.Model = Tidy(vendor.Length > 0 && vendor != "ATA" && vendor != "NVMe" && !product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) ? vendor + " " + product : product);
            if (revision.Length > 0) d.Firmware = revision;
        }

        static string AsciiAt(byte[] b, int field, int length)
        {
            int at = BitConverter.ToInt32(b, field), end = at;
            if (at < 28 || at >= length) return "";
            while (end < length && b[end] != 0) end++;
            return Encoding.ASCII.GetString(b, at, end - at).Trim();
        }

        static string Tidy(string model)
        {
            string m = (model ?? "").Trim();
            foreach (string tail in new string[] { " USB Device", " SCSI Disk Device", " ATA Device" })
                if (m.EndsWith(tail, StringComparison.OrdinalIgnoreCase)) m = m.Substring(0, m.Length - tail.Length).Trim();
            return m;
        }

        static string BusName(int bus)
        {
            switch (bus)
            {
                case 1: return "SCSI"; case 3: return "ATA"; case 4: return "FireWire"; case 7: return "USB"; case 8: return "RAID"; case 9: return "iSCSI";
                case 10: return "SAS"; case 11: return "SATA"; case 12: return "SD card"; case 13: return "MMC"; case 14: case 15: return "Virtual"; case 16: return "Storage Spaces"; case 17: return "NVMe"; case 19: return "UFS";
            }
            return "";
        }

        /// <summary>Asks an NVMe drive for one of its own pages, through Windows' storage query.</summary>
        static byte[] NvmeQuery(SafeFileHandle h, int dataType, int request, int subValue, int length)
        {
            const int head = 8 + 40;
            byte[] b = new byte[head + length];
            BitConverter.GetBytes(49).CopyTo(b, 0);               // StorageAdapterProtocolSpecificProperty
            BitConverter.GetBytes(3).CopyTo(b, 8);                // ProtocolTypeNvme
            BitConverter.GetBytes(dataType).CopyTo(b, 12);
            BitConverter.GetBytes(request).CopyTo(b, 16);
            BitConverter.GetBytes(subValue).CopyTo(b, 20);
            BitConverter.GetBytes(40).CopyTo(b, 24);
            BitConverter.GetBytes(length).CopyTo(b, 28);
            int got;
            if (!DeviceIoControl(h, QueryProperty, b, b.Length, b, b.Length, out got, IntPtr.Zero) || got < head + length) return null;
            byte[] page = new byte[length];
            Array.Copy(b, head, page, 0, length);
            return page;
        }

        static void ReadNvme(DiskInfo d)
        {
            using (SafeFileHandle h = Open(@"\\.\PhysicalDrive" + d.Number))
            {
                if (h.IsInvalid) return;
                byte[] id = NvmeQuery(h, 1, 1, 0, 4096);          // Identify Controller
                if (id != null)
                {
                    string serial = Encoding.ASCII.GetString(id, 4, 20).Trim(' ', '\0');
                    if (serial.Length > 0) d.Serial = serial;
                    uint ver = BitConverter.ToUInt32(id, 80);
                    if (ver > 0) d.Protocol = "NVMe " + (ver >> 16) + "." + ((ver >> 8) & 0xFF);
                }
                byte[] log = NvmeQuery(h, 2, 2, 0, 512);          // SMART / Health information
                if (log != null) DecodeNvmeHealth(log, d);
            }
        }

        /// <summary>The NVMe health page: layout fixed by the NVMe specification.</summary>
        public static void DecodeNvmeHealth(byte[] log, DiskInfo d)
        {
            d.CriticalWarning = log[0];
            int kelvin = log[1] | (log[2] << 8);
            if (kelvin > 200 && kelvin < 450) d.Temperature = kelvin - 273;
            d.SparePercent = log[3]; d.SpareThreshold = log[4]; d.UsedPercent = log[5];
            d.BytesRead = BitConverter.ToUInt64(log, 32) * 512000.0;       // counted in thousands of 512-byte units
            d.BytesWritten = BitConverter.ToUInt64(log, 48) * 512000.0;
            d.PowerCycles = (long)BitConverter.ToUInt64(log, 112);
            d.PowerOnHours = (long)BitConverter.ToUInt64(log, 128);
            d.UnsafeShutdowns = (long)BitConverter.ToUInt64(log, 144);
            d.MediaErrors = (long)BitConverter.ToUInt64(log, 160);
        }

        /// <summary>SATA drives: Windows' own reading of their counters, which it gives to administrators only.</summary>
        static void ReadCounters(DiskInfo d, string scope)
        {
            foreach (Dictionary<string, object> c in Wmi.TryQuery(scope, "SELECT * FROM MSFT_StorageReliabilityCounter"))
            {
                if (Wmi.Str(c, "DeviceId") != d.Number.ToString()) continue;
                int t = (int)Wmi.Long(c, "Temperature");
                if (t > 0) d.Temperature = t;
                if (d.Media == "SSD") d.UsedPercent = (int)Wmi.Long(c, "Wear");
                long hours = Wmi.Long(c, "PowerOnHours");
                if (hours > 0) d.PowerOnHours = hours;
            }
        }

        static void ReadVolumes(List<DiskInfo> disks)
        {
            foreach (DriveInfo v in DriveInfo.GetDrives())
            {
                try
                {
                    if (v.DriveType != DriveType.Fixed && v.DriveType != DriveType.Removable || !v.IsReady) continue;
                    using (SafeFileHandle h = Open(@"\\.\" + v.Name.TrimEnd('\\')))
                    {
                        if (h.IsInvalid) continue;
                        byte[] o = new byte[8 + 24 * 32];
                        int got;
                        if (!DeviceIoControl(h, VolumeExtents, null, 0, o, o.Length, out got, IntPtr.Zero)) continue;
                        VolumeInfo i = new VolumeInfo();
                        i.Letter = v.Name.TrimEnd('\\'); i.Label = v.VolumeLabel; i.FileSystem = v.DriveFormat; i.Total = v.TotalSize; i.Free = v.TotalFreeSpace;
                        int n = BitConverter.ToInt32(o, 0);
                        for (int k = 0; k < n && 8 + k * 24 + 24 <= got; k++)
                        {
                            int disk = BitConverter.ToInt32(o, 8 + k * 24);
                            DiskInfo d = disks.Find(delegate(DiskInfo x) { return x.Number == disk; });
                            if (d != null && !d.Volumes.Contains(i)) d.Volumes.Add(i);
                        }
                    }
                }
                catch { }
            }
        }
    }
}
