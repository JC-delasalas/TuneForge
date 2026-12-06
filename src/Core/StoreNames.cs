using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace TuneForge.Core
{
    /// <summary>
    /// Resolves the friendly name of a Microsoft Store package ("Microsoft.6365217CE6EB4" is
    /// Microsoft Defender) from the package repository in the registry.
    /// </summary>
    public static class StoreNames
    {
        const string Repo = @"Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository";

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int SHLoadIndirectString(string pszSource, StringBuilder pszOutBuf, int cchOutBuf, IntPtr ppvReserved);

        /// <summary>Friendly name for a package full name, or null when it cannot be resolved.</summary>
        public static string FromFullName(string packageFullName)
        {
            if (string.IsNullOrEmpty(packageFullName)) return null;
            try
            {
                using (RegistryKey k = Registry.ClassesRoot.OpenSubKey(Repo + @"\Packages\" + packageFullName))
                {
                    if (k == null) return null;
                    string raw = Convert.ToString(k.GetValue("DisplayName", ""));
                    if (raw.Length == 0) return null;
                    // Most Store apps store a resource reference ("ms-resource:AppName"), not the name itself.
                    // Windows resolves it when the reference is wrapped as @{PackageFullName?ms-resource://Name/Resources/Key}.
                    if (raw.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                    {
                        string key = raw.Substring("ms-resource:".Length);
                        int us = packageFullName.IndexOf('_');
                        string name = us > 0 ? packageFullName.Substring(0, us) : packageFullName;
                        List<string> tries = new List<string>();
                        if (key.StartsWith("//")) tries.Add("@{" + packageFullName + "?ms-resource:" + key + "}");
                        else
                        {
                            string resKey = key.TrimStart('/');
                            if (resKey.StartsWith("Resources/", StringComparison.OrdinalIgnoreCase)) tries.Add("@{" + packageFullName + "?ms-resource://" + name + "/" + resKey + "}");
                            else
                            {
                                tries.Add("@{" + packageFullName + "?ms-resource://" + name + "/Resources/" + resKey + "}");
                                tries.Add("@{" + packageFullName + "?ms-resource://" + name + "/" + resKey + "}");
                            }
                        }
                        foreach (string t in tries)
                        {
                            StringBuilder rb = new StringBuilder(512);
                            if (SHLoadIndirectString(t, rb, rb.Capacity, IntPtr.Zero) == 0)
                            {
                                string resolved = Clean(rb.ToString());
                                if (resolved != null) return resolved;
                            }
                        }
                        return null;
                    }
                    if (!raw.StartsWith("@")) return Clean(raw);
                    StringBuilder sb = new StringBuilder(512);
                    if (SHLoadIndirectString(raw, sb, sb.Capacity, IntPtr.Zero) == 0) return Clean(sb.ToString());
                }
            }
            catch { }
            return null;
        }

        /// <summary>Friendly name for a package family name (Name_publisherId).</summary>
        public static string FromFamilyName(string familyName)
        {
            if (string.IsNullOrEmpty(familyName)) return null;
            int us = familyName.LastIndexOf('_');
            if (us <= 0) return null;
            // Family "Name_publisherId" corresponds to full names "Name_version_arch_resource_publisherId".
            string prefix = familyName.Substring(0, us) + "_", suffix = "_" + familyName.Substring(us + 1);
            try
            {
                if (_packages == null)
                {
                    using (RegistryKey k = Registry.ClassesRoot.OpenSubKey(Repo + @"\Packages"))
                        _packages = k == null ? new string[0] : k.GetSubKeyNames();
                }
                foreach (string full in _packages)
                {
                    if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !full.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                    string n = FromFullName(full);
                    if (n != null) return n;
                }
            }
            catch { }
            return null;
        }

        static string[] _packages;

        static string Clean(string s)
        {
            s = (s ?? "").Trim();
            // Unresolved resource references and bare ids are not names.
            if (s.Length < 2 || s.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) || s.StartsWith("@")) return null;
            if (Regex.IsMatch(s, @"^[0-9A-Fa-f]{8,}$")) return null;
            return s;
        }
    }
}
