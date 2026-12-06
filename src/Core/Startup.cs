using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace TuneForge.Core
{
    public enum StartupKind { RegistryRun, StartupFolder, StoreApp, ScheduledTask }

    public class StartupItem
    {
        public string Name { get; set; }
        public string Command { get; set; }
        public string FilePath { get; set; }
        public string Publisher { get; set; }
        public string Location { get; set; }
        public StartupKind Kind { get; set; }
        public bool Enabled { get; set; }
        public bool RequiresAdmin { get; set; }

        // How to toggle it.
        internal bool MachineWide;
        internal string ApprovedSubKey;   // Run, Run32 or StartupFolder
        internal string ValueName;
        internal string StoreKeyPath;     // for Store apps
        internal string TaskPath;         // for scheduled tasks
    }

    /// <summary>
    /// Lists and toggles programs that start with Windows. Items are disabled the same way
    /// Task Manager does it (the StartupApproved registry state), never deleted, so every
    /// change can be undone from here or from Task Manager.
    /// </summary>
    public static class StartupManager
    {
        const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ApprovedBase = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";
        const string StoreBase = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

        public static List<StartupItem> List(bool includeTasks)
        {
            List<StartupItem> items = new List<StartupItem>();
            try { ReadRun(items, RegistryHive.CurrentUser, RegistryView.Default, "Run", "Registry (current user)"); } catch { }
            try { ReadRun(items, RegistryHive.LocalMachine, RegistryView.Registry64, "Run", "Registry (all users)"); } catch { }
            try { ReadRun(items, RegistryHive.LocalMachine, RegistryView.Registry32, "Run32", "Registry (all users, 32-bit)"); } catch { }
            try { ReadFolder(items, Environment.GetFolderPath(Environment.SpecialFolder.Startup), false); } catch { }
            try { ReadFolder(items, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), true); } catch { }
            try { ReadStoreApps(items); } catch { }
            if (includeTasks)
            {
                try { ReadTasks(items); } catch { }
            }
            items.Sort(delegate(StartupItem a, StartupItem b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
            return items;
        }

        static void ReadRun(List<StartupItem> items, RegistryHive hive, RegistryView view, string approvedSubKey, string location)
        {
            using (RegistryKey root = RegistryKey.OpenBaseKey(hive, view))
            using (RegistryKey run = root.OpenSubKey(RunPath))
            {
                if (run == null) return;
                foreach (string name in run.GetValueNames())
                {
                    if (string.IsNullOrEmpty(name)) continue;
                    string cmd = Convert.ToString(run.GetValue(name, "", RegistryValueOptions.DoNotExpandEnvironmentNames));
                    if (cmd.Length == 0) continue;
                    StartupItem it = new StartupItem();
                    it.Name = name; it.Command = cmd; it.Location = location; it.Kind = StartupKind.RegistryRun;
                    it.MachineWide = hive == RegistryHive.LocalMachine;
                    it.RequiresAdmin = it.MachineWide;
                    it.ApprovedSubKey = approvedSubKey; it.ValueName = name;
                    it.Enabled = ReadApproved(it.MachineWide, approvedSubKey, name);
                    FillFileInfo(it, ExtractExecutable(cmd));
                    items.Add(it);
                }
            }
        }

        static void ReadFolder(List<StartupItem> items, string folder, bool common)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
            foreach (string file in Directory.GetFiles(folder))
            {
                string fn = Path.GetFileName(file);
                if (string.Equals(fn, "desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                StartupItem it = new StartupItem();
                it.Name = Path.GetFileNameWithoutExtension(file);
                it.Command = file;
                it.Location = common ? "Startup folder (all users)" : "Startup folder";
                it.Kind = StartupKind.StartupFolder;
                it.MachineWide = common; it.RequiresAdmin = common;
                it.ApprovedSubKey = "StartupFolder"; it.ValueName = fn;
                it.Enabled = ReadApproved(common, "StartupFolder", fn);
                string target = file;
                if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    string resolved = ResolveShortcut(file);
                    if (!string.IsNullOrEmpty(resolved)) { target = resolved; it.Command = resolved; }
                }
                FillFileInfo(it, target);
                items.Add(it);
            }
        }

        static string ResolveShortcut(string lnk)
        {
            try
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                if (t == null) return null;
                dynamic shell = Activator.CreateInstance(t);
                dynamic sc = shell.CreateShortcut(lnk);
                string target = sc.TargetPath;
                return target;
            }
            catch { return null; }
        }

        static void ReadStoreApps(List<StartupItem> items)
        {
            using (RegistryKey root = Registry.CurrentUser.OpenSubKey(StoreBase))
            {
                if (root == null) return;
                foreach (string pkg in root.GetSubKeyNames())
                {
                    using (RegistryKey pk = root.OpenSubKey(pkg))
                    {
                        if (pk == null) continue;
                        foreach (string task in pk.GetSubKeyNames())
                        {
                            using (RegistryKey tk = pk.OpenSubKey(task))
                            {
                                if (tk == null) continue;
                                object state = tk.GetValue("State");
                                if (!(state is int)) continue;
                                StartupItem it = new StartupItem();
                                string pretty = pkg;
                                int us = pretty.IndexOf('_');
                                if (us > 0) pretty = pretty.Substring(0, us);
                                int dot = pretty.LastIndexOf('.');
                                string shortName = dot >= 0 && dot < pretty.Length - 1 ? pretty.Substring(dot + 1) : pretty;
                                // Prefer the real display name; ids such as "6365217CE6EB4" mean nothing to a person.
                                string friendly = StoreNames.FromFamilyName(pkg);
                                bool idLike = System.Text.RegularExpressions.Regex.IsMatch(shortName, @"^[0-9A-Fa-f]{8,}$");
                                it.Name = friendly ?? (idLike ? task : InstalledApps.PrettyPackageName(shortName));
                                string vendor = dot > 0 ? pretty.Substring(0, dot) : "";
                                it.Publisher = System.Text.RegularExpressions.Regex.IsMatch(vendor, @"^[0-9A-Fa-f]{6,}") ? "" : vendor;
                                it.Command = pkg + " (" + task + ")";
                                it.Location = "Store app";
                                it.Kind = StartupKind.StoreApp;
                                it.StoreKeyPath = StoreBase + "\\" + pkg + "\\" + task;
                                int s = (int)state;
                                it.Enabled = s == 2 || s == 4 || s == 5;
                                items.Add(it);
                            }
                        }
                    }
                }
            }
        }

        static void ReadTasks(List<StartupItem> items)
        {
            Type t = Type.GetTypeFromProgID("Schedule.Service");
            if (t == null) return;
            dynamic svc = Activator.CreateInstance(t);
            svc.Connect();
            Stack<dynamic> folders = new Stack<dynamic>();
            folders.Push(svc.GetFolder("\\"));
            while (folders.Count > 0)
            {
                dynamic folder = folders.Pop();
                string folderPath = folder.Path;
                // Windows' own maintenance tasks are not startup apps.
                if (folderPath.StartsWith("\\Microsoft", StringComparison.OrdinalIgnoreCase)) continue;
                try { foreach (dynamic sub in folder.GetFolders(0)) folders.Push(sub); } catch { }
                dynamic tasks;
                try { tasks = folder.GetTasks(1); } catch { continue; }
                foreach (dynamic task in tasks)
                {
                    try
                    {
                        dynamic def = task.Definition;
                        bool atStart = false;
                        foreach (dynamic trig in def.Triggers)
                        {
                            int type = trig.Type;
                            if (type == 8 || type == 9) { atStart = true; break; } // boot or logon
                        }
                        if (!atStart) continue;
                        string exe = "", args = "";
                        foreach (dynamic act in def.Actions)
                        {
                            int atype = act.Type;
                            if (atype == 0) { exe = act.Path; try { args = act.Arguments; } catch { } break; }
                        }
                        StartupItem it = new StartupItem();
                        it.Name = task.Name;
                        it.Command = (exe + " " + args).Trim();
                        it.Location = "Scheduled task";
                        it.Kind = StartupKind.ScheduledTask;
                        it.TaskPath = task.Path;
                        it.Enabled = task.Enabled;
                        it.RequiresAdmin = true;
                        FillFileInfo(it, Environment.ExpandEnvironmentVariables((exe ?? "").Trim('"')));
                        items.Add(it);
                    }
                    catch { }
                }
            }
        }

        static bool ReadApproved(bool machine, string sub, string valueName)
        {
            try
            {
                using (RegistryKey root = RegistryKey.OpenBaseKey(machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64))
                using (RegistryKey k = root.OpenSubKey(ApprovedBase + "\\" + sub))
                {
                    if (k == null) return true;
                    byte[] data = k.GetValue(valueName) as byte[];
                    if (data == null || data.Length == 0) return true;
                    return (data[0] & 1) == 0; // 02/06 enabled, 03/07 disabled
                }
            }
            catch { return true; }
        }

        /// <summary>Enables or disables a startup item. Throws UnauthorizedAccessException when admin rights are needed.</summary>
        public static void SetEnabled(StartupItem item, bool enabled)
        {
            switch (item.Kind)
            {
                case StartupKind.RegistryRun:
                case StartupKind.StartupFolder:
                    using (RegistryKey root = RegistryKey.OpenBaseKey(item.MachineWide ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64))
                    using (RegistryKey k = root.CreateSubKey(ApprovedBase + "\\" + item.ApprovedSubKey))
                    {
                        byte[] data = new byte[12];
                        if (enabled) data[0] = 2;
                        else
                        {
                            data[0] = 3;
                            byte[] ft = BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc());
                            Array.Copy(ft, 0, data, 4, 8);
                        }
                        k.SetValue(item.ValueName, data, RegistryValueKind.Binary);
                    }
                    break;
                case StartupKind.StoreApp:
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(item.StoreKeyPath, true))
                    {
                        if (k == null) throw new InvalidOperationException("The startup entry no longer exists.");
                        k.SetValue("State", enabled ? 2 : 1, RegistryValueKind.DWord);
                    }
                    break;
                case StartupKind.ScheduledTask:
                    Type t = Type.GetTypeFromProgID("Schedule.Service");
                    dynamic svc = Activator.CreateInstance(t);
                    svc.Connect();
                    string path = item.TaskPath;
                    int idx = path.LastIndexOf('\\');
                    dynamic folder = svc.GetFolder(idx <= 0 ? "\\" : path.Substring(0, idx));
                    dynamic task = folder.GetTask(path.Substring(idx + 1));
                    task.Enabled = enabled;
                    break;
            }
            item.Enabled = enabled;
            History.Add("Startup", (enabled ? "Enabled " : "Disabled ") + item.Name + " [" + item.Location + "]");
        }

        /// <summary>Pulls the executable path out of a command line such as "C:\a b\x.exe" /min or C:\x.exe -s.</summary>
        public static string ExtractExecutable(string command)
        {
            if (string.IsNullOrEmpty(command)) return "";
            string c = Environment.ExpandEnvironmentVariables(command.Trim());
            if (c.StartsWith("\""))
            {
                int end = c.IndexOf('"', 1);
                return end > 1 ? c.Substring(1, end - 1) : c.Trim('"');
            }
            // Unquoted: the path may contain spaces, so look for the first known executable extension.
            string[] exts = { ".exe", ".bat", ".cmd", ".com", ".vbs", ".ps1", ".msc", ".dll" };
            int best = -1;
            foreach (string ext in exts)
            {
                int i = c.IndexOf(ext, StringComparison.OrdinalIgnoreCase);
                while (i >= 0)
                {
                    int after = i + ext.Length;
                    if (after == c.Length || c[after] == ' ' || c[after] == ',' || c[after] == '"')
                    {
                        if (best < 0 || after < best) best = after;
                        break;
                    }
                    i = c.IndexOf(ext, after, StringComparison.OrdinalIgnoreCase);
                }
            }
            if (best > 0) return c.Substring(0, best);
            int sp = c.IndexOf(' ');
            return sp > 0 ? c.Substring(0, sp) : c;
        }

        static void FillFileInfo(StartupItem it, string exe)
        {
            it.FilePath = exe;
            try
            {
                if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                {
                    FileVersionInfo v = FileVersionInfo.GetVersionInfo(exe);
                    if (!string.IsNullOrEmpty(v.CompanyName)) it.Publisher = v.CompanyName.Trim();
                    if (it.Kind == StartupKind.RegistryRun && !string.IsNullOrEmpty(v.FileDescription) && v.FileDescription.Trim().Length > 2)
                        it.Name = v.FileDescription.Trim();
                }
            }
            catch { }
            if (it.Publisher == null) it.Publisher = "";
        }
    }
}
