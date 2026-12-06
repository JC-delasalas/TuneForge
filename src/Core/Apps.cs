using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace TuneForge.Core
{
    public class InstalledApp
    {
        public string Name { get; set; }
        public string Publisher { get; set; }
        public string Version { get; set; }
        public DateTime? InstallDate { get; set; }
        public long SizeBytes { get; set; }
        public string InstallLocation { get; set; }
        public string UninstallString { get; set; }
        public string QuietUninstallString { get; set; }
        public bool IsMsi { get; set; }
        public string MsiProductCode { get; set; }
        public bool IsStoreApp { get; set; }
        public string PackageFullName { get; set; }
        public bool MachineWide { get; set; }
        public string Scope { get { return IsStoreApp ? "Store app" : (MachineWide ? "All users" : "This user"); } }
        public bool CanQuiet { get { return IsStoreApp || IsMsi || !string.IsNullOrEmpty(QuietUninstallString); } }

        internal RegistryHive Hive;
        internal RegistryView View;
        internal string KeyName;

        public string RegistryPath
        {
            get
            {
                if (IsStoreApp || KeyName == null) return "";
                return (Hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU") + (View == RegistryView.Registry32 && Hive == RegistryHive.LocalMachine ? @"\SOFTWARE\WOW6432Node" : @"\SOFTWARE") +
                       @"\Microsoft\Windows\CurrentVersion\Uninstall\" + KeyName;
            }
        }
    }

    public static class InstalledApps
    {
        const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

        public static List<InstalledApp> ListDesktop()
        {
            List<InstalledApp> apps = new List<InstalledApp>();
            Read(apps, RegistryHive.LocalMachine, RegistryView.Registry64);
            Read(apps, RegistryHive.LocalMachine, RegistryView.Registry32);
            Read(apps, RegistryHive.CurrentUser, RegistryView.Default);
            apps.Sort(delegate(InstalledApp a, InstalledApp b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
            return apps;
        }

        static void Read(List<InstalledApp> apps, RegistryHive hive, RegistryView view)
        {
            try
            {
                using (RegistryKey root = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey un = root.OpenSubKey(UninstallPath))
                {
                    if (un == null) return;
                    foreach (string keyName in un.GetSubKeyNames())
                    {
                        try
                        {
                            using (RegistryKey k = un.OpenSubKey(keyName))
                            {
                                if (k == null) continue;
                                string name = S(k, "DisplayName");
                                if (name.Length == 0) continue;
                                if (I(k, "SystemComponent") == 1) continue;
                                if (S(k, "ParentKeyName").Length > 0) continue;          // patches and updates
                                if (S(k, "ReleaseType").IndexOf("Update", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                                string uninstall = S(k, "UninstallString");
                                bool msi = I(k, "WindowsInstaller") == 1 || uninstall.StartsWith("MsiExec", StringComparison.OrdinalIgnoreCase);
                                if (uninstall.Length == 0 && !msi) continue;

                                InstalledApp a = new InstalledApp();
                                a.Name = name;
                                a.Publisher = S(k, "Publisher");
                                a.Version = S(k, "DisplayVersion");
                                a.InstallLocation = S(k, "InstallLocation").Trim('"').TrimEnd('\\');
                                a.UninstallString = uninstall;
                                a.QuietUninstallString = S(k, "QuietUninstallString");
                                a.IsMsi = msi;
                                if (msi && Regex.IsMatch(keyName, @"^\{[0-9A-Fa-f\-]{36}\}$")) a.MsiProductCode = keyName;
                                a.SizeBytes = (long)I(k, "EstimatedSize") * 1024L;
                                a.InstallDate = ParseDate(S(k, "InstallDate"));
                                a.MachineWide = hive == RegistryHive.LocalMachine;
                                a.Hive = hive; a.View = view; a.KeyName = keyName;
                                apps.Add(a);
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        static string S(RegistryKey k, string name) { return Convert.ToString(k.GetValue(name, "")).Trim(); }

        static int I(RegistryKey k, string name)
        {
            object v = k.GetValue(name);
            if (v is int) return (int)v;
            int parsed;
            if (v != null && int.TryParse(Convert.ToString(v), out parsed)) return parsed;
            return 0;
        }

        static DateTime? ParseDate(string s)
        {
            DateTime d;
            if (s.Length == 8 && DateTime.TryParseExact(s, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return d;
            return null;
        }

        /// <summary>Lists removable Microsoft Store apps for the current user (frameworks and system apps excluded).</summary>
        public const string StoreElevatedMessage = "Store apps are managed in standard mode. Close TuneForge and start it normally (not as administrator).";

        public static List<InstalledApp> ListStore()
        {
            List<InstalledApp> apps = new List<InstalledApp>();
            // PowerShell loads modules from the user's Documents folder first, so it is never run elevated.
            if (Elevation.IsElevated) return apps;
            string script = "Get-AppxPackage | Where-Object { -not $_.IsFramework -and -not $_.NonRemovable -and $_.SignatureKind -ne 'System' -and -not $_.IsResourcePackage } | " +
                            "Select-Object Name, PackageFullName, Publisher, @{n='Version';e={$_.Version.ToString()}}, InstallLocation | ConvertTo-Json -Compress";
            ProcessResult r = ProcessRunner.Run(ProcessRunner.System32(@"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoProfile -NonInteractive -Command \"" + script.Replace("\"", "\\\"") + "\"", 60000, Encoding.UTF8, null, CancellationToken.None);
            if (!r.Started || string.IsNullOrWhiteSpace(r.Output)) return apps;
            try
            {
                JavaScriptSerializer js = new JavaScriptSerializer();
                js.MaxJsonLength = int.MaxValue;
                object parsed = js.DeserializeObject(r.Output.Trim());
                IEnumerable rows = parsed is object[] ? (IEnumerable)parsed : new object[] { parsed };
                foreach (object o in rows)
                {
                    Dictionary<string, object> d = o as Dictionary<string, object>;
                    if (d == null) continue;
                    InstalledApp a = new InstalledApp();
                    a.IsStoreApp = true;
                    a.PackageFullName = Str(d, "PackageFullName");
                    string raw = Str(d, "Name");
                    a.Name = StoreNames.FromFullName(a.PackageFullName) ?? PrettyPackageName(raw);
                    a.Publisher = PublisherCN(Str(d, "Publisher"));
                    a.Version = Str(d, "Version");
                    a.InstallLocation = Str(d, "InstallLocation");
                    if (a.PackageFullName.Length > 0) apps.Add(a);
                }
            }
            catch { }
            apps.Sort(delegate(InstalledApp a, InstalledApp b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
            return apps;
        }

        static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v != null ? Convert.ToString(v) : "";
        }

        static string PublisherCN(string dn)
        {
            Match m = Regex.Match(dn, @"(?:^|,\s*)O=(""[^""]+""|[^,]+)");
            if (!m.Success) m = Regex.Match(dn, @"CN=(""[^""]+""|[^,]+)");
            string v = m.Success ? m.Groups[1].Value.Trim('"') : dn;
            return Regex.IsMatch(v, @"^[0-9A-Fa-f\-]{30,}$") ? "" : v;
        }

        public static string PrettyPackageName(string raw)
        {
            string n = raw;
            // Drop a leading publisher id such as "Microsoft." or "5319275A." but keep the product words.
            string[] parts = n.Split('.');
            if (parts.Length > 1)
            {
                int start = Regex.IsMatch(parts[0], @"^[0-9A-F]{6,}$") ? 1 : 0;
                n = string.Join(" ", parts, start, parts.Length - start);
            }
            n = Regex.Replace(n, @"(?<=[a-z])(?=[A-Z])", " ");
            return n.Trim();
        }
    }

    public static class Uninstaller
    {
        /// <summary>Splits a registry uninstall command into executable and arguments.</summary>
        public static void SplitCommand(string command, out string exe, out string args)
        {
            command = (command ?? "").Trim();
            exe = StartupManager.ExtractExecutable(command);
            string expanded = Environment.ExpandEnvironmentVariables(command);
            string rest = "";
            if (expanded.StartsWith("\""))
            {
                int end = expanded.IndexOf('"', 1);
                if (end > 0 && end + 1 < expanded.Length) rest = expanded.Substring(end + 1);
            }
            else if (exe.Length > 0 && expanded.Length > exe.Length && expanded.StartsWith(exe, StringComparison.OrdinalIgnoreCase))
                rest = expanded.Substring(exe.Length);
            args = rest.Trim();
        }

        /// <summary>
        /// Starts the app's own uninstaller and waits for that process to exit.
        /// Returns false if it could not be started. Many uninstallers hand over to a second
        /// process, so use WaitUntilRemoved to know when the app is really gone.
        /// </summary>
        public static bool Start(InstalledApp app, bool quiet, CancellationToken ct, out string error)
        {
            error = null;
            try
            {
                if (app.IsStoreApp && Elevation.IsElevated) { error = InstalledApps.StoreElevatedMessage; return false; }
                if (app.IsStoreApp)
                {
                    if (!Regex.IsMatch(app.PackageFullName ?? "", @"^[A-Za-z0-9._\-~]+$")) { error = "Unexpected package name."; return false; }
                    ProcessResult r = ProcessRunner.Run(ProcessRunner.System32(@"WindowsPowerShell\v1.0\powershell.exe"),
                        "-NoProfile -NonInteractive -Command \"Remove-AppxPackage -Package '" + app.PackageFullName + "'\"", 180000, null, null, ct);
                    if (!r.Success) { error = r.Output; return false; }
                    History.Add("Uninstaller", "Removed Store app " + app.Name);
                    return true;
                }

                // A per-user app's uninstall command and uninstaller file can be changed by any program
                // running as the user. Started from an elevated TuneForge it would inherit administrator
                // rights with no prompt, so it is refused here. Machine-wide entries live in HKLM and
                // Program Files, which only administrators can change.
                if (Elevation.IsElevated && !app.MachineWide)
                {
                    error = "This app is installed for your account only. For safety it cannot be uninstalled while TuneForge runs as administrator. Close TuneForge, start it normally, and uninstall it from there.";
                    return false;
                }

                string exe, args;
                if (app.IsMsi && !string.IsNullOrEmpty(app.MsiProductCode))
                {
                    exe = ProcessRunner.System32("msiexec.exe");
                    args = "/x " + app.MsiProductCode + (quiet ? " /qb /norestart" : "");
                }
                else if (quiet && !string.IsNullOrEmpty(app.QuietUninstallString)) SplitCommand(app.QuietUninstallString, out exe, out args);
                else SplitCommand(app.UninstallString, out exe, out args);

                // "MsiExec.exe /X{...}" written without a path: always use the real one in System32, never a search.
                if (string.Equals(exe, "msiexec.exe", StringComparison.OrdinalIgnoreCase) || string.Equals(exe, "msiexec", StringComparison.OrdinalIgnoreCase))
                    exe = ProcessRunner.System32("msiexec.exe");

                // Elevated: only start an uninstaller that sits where administrators alone can write (Windows or
                // Program Files). One on a user-writable path (D:Games...) could have been replaced, and would
                // run as administrator with no prompt. In standard mode Windows asks for permission instead.
                if (Elevation.IsElevated && !(Path.IsPathRooted(exe) && SafePath.IsAdminOnlyArea(exe) && SafePath.ResolvesToItself(exe)))
                {
                    error = "This app's uninstaller is not in a protected folder, so for safety it is not started with administrator rights. Close TuneForge, start it normally, and uninstall it from there.";
                    return false;
                }

                if (string.IsNullOrEmpty(exe)) { error = "This app has no uninstall command."; return false; }
                if (exe.IndexOf('\\') >= 0 && !File.Exists(exe)) { error = "The uninstaller is missing: " + exe; return false; }

                ProcessStartInfo psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = true; // lets the uninstaller request elevation itself
                History.Add("Uninstaller", "Started uninstall of " + app.Name + (quiet ? " (quiet)" : ""));
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return true;
                    while (!p.WaitForExit(300))
                    {
                        if (ct.IsCancellationRequested) return true; // leave the uninstaller running; the user is driving it
                    }
                }
                return true;
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                error = ex.NativeErrorCode == 1223 ? "The uninstall was cancelled." : ex.Message;
                return false;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        public static bool IsStillInstalled(InstalledApp app)
        {
            if (app.IsStoreApp || string.IsNullOrEmpty(app.KeyName)) return false;
            try
            {
                using (RegistryKey root = RegistryKey.OpenBaseKey(app.Hive, app.View))
                using (RegistryKey k = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + app.KeyName))
                    return k != null;
            }
            catch { return false; }
        }

        /// <summary>Polls until the app's uninstall entry disappears, the timeout passes or the token is cancelled.</summary>
        public static bool WaitUntilRemoved(InstalledApp app, int timeoutSeconds, CancellationToken ct)
        {
            DateTime end = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (DateTime.UtcNow < end && !ct.IsCancellationRequested)
            {
                if (!IsStillInstalled(app)) return true;
                Thread.Sleep(700);
            }
            return !IsStillInstalled(app);
        }
    }
}
