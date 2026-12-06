using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace TuneForge.Core
{
    public class DriverInfo
    {
        public string DeviceName { get; set; }
        public string Provider { get; set; }
        public string Version { get; set; }
        public DateTime? Date { get; set; }
        public string DeviceClass { get; set; }
        public string InfName { get; set; }
        public bool Signed { get; set; }
        public string Signer { get; set; }
        public bool IsMicrosoft { get; set; }
        public string DateText { get { return Date != null ? Date.Value.ToString("yyyy-MM-dd") : ""; } }
        public double AgeYears { get { return Date != null ? (DateTime.Now - Date.Value).TotalDays / 365.25 : 0; } }
    }

    public class ProblemDevice
    {
        public string Name { get; set; }
        public string DeviceId { get; set; }
        public int ErrorCode { get; set; }
        public string ErrorText { get; set; }
    }

    public class VendorTool
    {
        public string Name { get; set; }
        public string Why { get; set; }
        public string Url { get; set; }
    }

    public static class DriverInventory
    {
        public static List<DriverInfo> List()
        {
            List<DriverInfo> list = new List<DriverInfo>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Dictionary<string, object> r in Wmi.Query(@"root\cimv2",
                "SELECT DeviceName, DriverProviderName, DriverVersion, DriverDate, DeviceClass, InfName, IsSigned, Signer FROM Win32_PnPSignedDriver"))
            {
                string name = Wmi.Str(r, "DeviceName");
                string version = Wmi.Str(r, "DriverVersion");
                if (name.Length == 0 || version.Length == 0) continue;
                if (!seen.Add(name + "|" + version)) continue;
                DriverInfo d = new DriverInfo();
                d.DeviceName = name;
                d.Provider = Wmi.Str(r, "DriverProviderName");
                d.Version = version;
                d.Date = Wmi.Date(r, "DriverDate");
                d.DeviceClass = Prettify(Wmi.Str(r, "DeviceClass"));
                d.InfName = Wmi.Str(r, "InfName");
                d.Signed = Wmi.Bool(r, "IsSigned");
                d.Signer = Wmi.Str(r, "Signer");
                d.IsMicrosoft = d.Provider.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                !d.InfName.StartsWith("oem", StringComparison.OrdinalIgnoreCase);
                list.Add(d);
            }
            list.Sort(delegate(DriverInfo a, DriverInfo b)
            {
                int c = string.Compare(a.DeviceClass, b.DeviceClass, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : string.Compare(a.DeviceName, b.DeviceName, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        static string Prettify(string cls)
        {
            if (cls.Length == 0) return "Other";
            switch (cls.ToUpperInvariant())
            {
                case "DISPLAY": return "Display";
                case "NET": return "Network";
                case "MEDIA": return "Audio";
                case "AUDIOENDPOINT": return "Audio";
                case "BLUETOOTH": return "Bluetooth";
                case "USB": return "USB";
                case "HIDCLASS": return "Input";
                case "KEYBOARD": return "Input";
                case "MOUSE": return "Input";
                case "SYSTEM": return "System";
                case "SCSIADAPTER": return "Storage";
                case "HDC": return "Storage";
                case "DISKDRIVE": return "Storage";
                case "CAMERA": return "Camera";
                case "IMAGE": return "Camera";
                case "MONITOR": return "Monitor";
                case "PRINTER": return "Printer";
                case "PRINTQUEUE": return "Printer";
                case "BATTERY": return "Battery";
                case "FIRMWARE": return "Firmware";
                case "SOFTWARECOMPONENT": return "Software component";
                case "EXTENSION": return "Extension";
                case "PROCESSOR": return "Processor";
                case "SECURITYDEVICES": return "Security";
                case "BIOMETRIC": return "Biometric";
            }
            return cls.Substring(0, 1).ToUpperInvariant() + cls.Substring(1).ToLowerInvariant();
        }

        public static List<ProblemDevice> ProblemDevices()
        {
            List<ProblemDevice> list = new List<ProblemDevice>();
            foreach (Dictionary<string, object> r in Wmi.TryQuery(@"root\cimv2",
                "SELECT Name, DeviceID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0"))
            {
                int code = (int)Wmi.Long(r, "ConfigManagerErrorCode");
                if (code == 22 || code == 45) continue; // disabled by the user, or simply not connected
                ProblemDevice d = new ProblemDevice();
                d.Name = Wmi.Str(r, "Name");
                if (d.Name.Length == 0) d.Name = "Unknown device";
                d.DeviceId = Wmi.Str(r, "DeviceID");
                d.ErrorCode = code;
                d.ErrorText = ErrorText(code);
                list.Add(d);
            }
            return list;
        }

        static string ErrorText(int code)
        {
            switch (code)
            {
                case 1: return "Not configured correctly (code 1)";
                case 3: return "Driver may be corrupted (code 3)";
                case 10: return "Device cannot start (code 10)";
                case 12: return "Not enough free resources (code 12)";
                case 14: return "Needs a restart (code 14)";
                case 18: return "Drivers need to be reinstalled (code 18)";
                case 19: return "Registry configuration is damaged (code 19)";
                case 21: return "Windows is removing this device (code 21)";
                case 24: return "Device is not present or not working (code 24)";
                case 28: return "No driver installed (code 28)";
                case 31: return "Windows cannot load the driver (code 31)";
                case 32: return "Driver service is disabled (code 32)";
                case 37: return "Driver failed to initialise (code 37)";
                case 39: return "Driver is missing or corrupted (code 39)";
                case 40: return "Driver service entry is damaged (code 40)";
                case 41: return "Driver loaded but hardware not found (code 41)";
                case 43: return "Device reported a problem and was stopped (code 43)";
                case 48: return "Driver blocked for known problems (code 48)";
                case 52: return "Driver signature cannot be verified (code 52)";
            }
            return "Problem code " + code;
        }

        /// <summary>
        /// Official update tools for this exact machine. These are the only sources besides
        /// Windows Update that the app ever points to; it never downloads drivers itself.
        /// </summary>
        public static List<VendorTool> RecommendedTools(SystemSummary sys)
        {
            List<VendorTool> tools = new List<VendorTool>();
            string maker = (sys.Manufacturer ?? "").ToLowerInvariant();
            string gpu = (sys.Gpu ?? "").ToLowerInvariant();
            string cpu = (sys.Cpu ?? "").ToLowerInvariant();

            if (maker.Contains("micro-star") || maker.Contains("msi")) Add(tools, "MSI Center (Live Update)", "BIOS, firmware and model-specific drivers for your " + sys.Model, "https://www.msi.com/Landing/MSI-Center");
            else if (maker.Contains("dell") || maker.Contains("alienware")) Add(tools, "Dell SupportAssist / Command Update", "BIOS, firmware and model-specific drivers", "https://www.dell.com/support/home");
            else if (maker.Contains("lenovo")) Add(tools, "Lenovo Vantage", "BIOS, firmware and model-specific drivers", "https://support.lenovo.com");
            else if (maker.Contains("hp") || maker.Contains("hewlett")) Add(tools, "HP Support Assistant", "BIOS, firmware and model-specific drivers", "https://support.hp.com/drivers");
            else if (maker.Contains("asus")) Add(tools, "MyASUS", "BIOS, firmware and model-specific drivers", "https://www.asus.com/support/download-center/");
            else if (maker.Contains("acer")) Add(tools, "Acer support", "BIOS, firmware and model-specific drivers", "https://www.acer.com/support");
            else if (maker.Contains("samsung")) Add(tools, "Samsung Update", "BIOS, firmware and model-specific drivers", "https://www.samsung.com/support/");
            else if (maker.Contains("microsoft")) Add(tools, "Surface updates", "Surface firmware arrives through Windows Update", "https://support.microsoft.com/surface");

            if (gpu.Contains("nvidia")) Add(tools, "NVIDIA app", "Game-ready and studio graphics drivers, newer than Windows Update carries", "https://www.nvidia.com/en-us/software/nvidia-app/");
            if (gpu.Contains("radeon") || gpu.Contains("amd")) Add(tools, "AMD Software: Adrenalin", "Radeon graphics and chipset drivers", "https://www.amd.com/en/support/download/drivers.html");
            if (gpu.Contains("intel") || cpu.Contains("intel")) Add(tools, "Intel Driver & Support Assistant", "Intel graphics, Wi-Fi and Bluetooth drivers", "https://www.intel.com/content/www/us/en/support/detect.html");
            return tools;
        }

        static void Add(List<VendorTool> tools, string name, string why, string url)
        {
            VendorTool t = new VendorTool();
            t.Name = name; t.Why = why; t.Url = url;
            tools.Add(t);
        }

        /// <summary>Exports every third-party driver package with pnputil so drivers can be restored later. Needs admin.</summary>
        public static ProcessResult BackupDrivers(string targetDir, Action<string> onLine, CancellationToken ct, string infName = "*")
        {
            Directory.CreateDirectory(targetDir);
            ProcessResult r = ProcessRunner.Run(ProcessRunner.System32("pnputil.exe"), "/export-driver " + (System.Text.RegularExpressions.Regex.IsMatch(infName ?? "", @"^oem\d+\.inf$", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? infName : "*") + " \"" + targetDir + "\"", 20 * 60 * 1000, null, onLine, ct);
            History.Add("Drivers", (r.Success ? "Backed up drivers to " : "Driver backup failed for ") + targetDir);
            return r;
        }
    }
}
