using System;
using System.Collections.Generic;

namespace TuneForge.Core
{
    public class WuUpdate
    {
        public string Title { get; set; }
        public string Description { get; set; }
        public bool IsDriver { get; set; }
        public string Provider { get; set; }
        public string Model { get; set; }
        public string DriverClass { get; set; }
        public DateTime? DriverDate { get; set; }
        public long SizeBytes { get; set; }
        public bool RebootRequired { get; set; }
        public string DriverDateText { get { return DriverDate != null ? DriverDate.Value.ToString("yyyy-MM-dd") : ""; } }
        internal object Com;
    }

    public class WuInstallResult
    {
        public int Succeeded { get; set; }
        public int Failed { get; set; }
        public bool RebootRequired { get; set; }
        public List<string> Messages { get; private set; }
        public WuInstallResult() { Messages = new List<string>(); }
    }

    /// <summary>
    /// Talks to Windows Update through the documented Windows Update Agent API. This is the only
    /// place drivers come from: everything offered here is signed and published by Microsoft's
    /// update service for this exact hardware.
    /// </summary>
    public static class WindowsUpdateClient
    {
        static dynamic _session;

        static dynamic Session()
        {
            if (_session == null)
            {
                Type t = Type.GetTypeFromProgID("Microsoft.Update.Session");
                if (t == null) throw new InvalidOperationException("The Windows Update service is not available on this PC.");
                _session = Activator.CreateInstance(t);
                try { _session.ClientApplicationID = AppInfo.Name; } catch { }
            }
            return _session;
        }

        /// <summary>Searches Windows Update online. Works without admin rights; can take a minute.</summary>
        public static List<WuUpdate> Search(bool driversOnly)
        {
            dynamic searcher = Session().CreateUpdateSearcher();
            try { searcher.Online = true; } catch { }
            string criteria = driversOnly ? "IsInstalled=0 and Type='Driver' and IsHidden=0" : "IsInstalled=0 and IsHidden=0";
            dynamic result;
            try
            {
                searcher.ServerSelection = 2; // ssWindowsUpdate: ask Microsoft directly
                result = searcher.Search(criteria);
            }
            catch
            {
                searcher = Session().CreateUpdateSearcher(); // fall back to the machine's default update source
                result = searcher.Search(criteria);
            }

            List<WuUpdate> list = new List<WuUpdate>();
            dynamic updates = result.Updates;
            int count = updates.Count;
            for (int i = 0; i < count; i++)
            {
                dynamic u = updates.Item(i);
                WuUpdate w = new WuUpdate();
                w.Com = u;
                w.Title = u.Title;
                try { w.Description = u.Description; } catch { }
                try { w.SizeBytes = Convert.ToInt64(u.MaxDownloadSize); } catch { }
                try { int type = u.Type; w.IsDriver = type == 2; } catch { }
                if (w.IsDriver)
                {
                    try { w.Provider = u.DriverProvider; } catch { }
                    try { w.Model = u.DriverModel; } catch { }
                    try { w.DriverClass = u.DriverClass; } catch { }
                    try { object d = u.DriverVerDate; if (d is DateTime) w.DriverDate = (DateTime)d; } catch { }
                }
                try { int rb = u.InstallationBehavior.RebootBehavior; w.RebootRequired = rb != 0; } catch { }
                list.Add(w);
            }
            return list;
        }

        /// <summary>Downloads and installs the given updates. Requires admin rights.</summary>
        public static WuInstallResult Install(List<WuUpdate> updates, Action<string> status)
        {
            WuInstallResult res = new WuInstallResult();
            if (updates == null || updates.Count == 0) return res;
            if (!Elevation.IsElevated) throw new UnauthorizedAccessException("Installing updates needs administrator rights.");

            Type collType = Type.GetTypeFromProgID("Microsoft.Update.UpdateColl");
            dynamic coll = Activator.CreateInstance(collType);
            foreach (WuUpdate w in updates)
            {
                dynamic u = w.Com;
                try { if (!u.EulaAccepted) u.AcceptEula(); } catch { }
                coll.Add(u);
            }

            if (status != null) status("Downloading " + Fmt.Count(updates.Count, "update") + " from Windows Update...");
            dynamic downloader = Session().CreateUpdateDownloader();
            downloader.Updates = coll;
            downloader.Download();

            if (status != null) status("Installing...");
            dynamic installer = Session().CreateUpdateInstaller();
            installer.Updates = coll;
            dynamic ir = installer.Install();
            try { res.RebootRequired = ir.RebootRequired; } catch { }
            for (int i = 0; i < updates.Count; i++)
            {
                int code = 4;
                try { code = ir.GetUpdateResult(i).ResultCode; } catch { }
                bool ok = code == 2 || code == 3; // succeeded, or succeeded with errors
                if (ok) res.Succeeded++; else res.Failed++;
                res.Messages.Add((ok ? "Installed: " : "Failed: ") + updates[i].Title);
                History.Add("Drivers", (ok ? "Installed from Windows Update: " : "Install failed: ") + updates[i].Title);
            }
            return res;
        }
    }
}
