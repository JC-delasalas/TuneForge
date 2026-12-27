using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace TuneForge.Core.Hardware
{
    /// <summary>One part as remembered: Id tells two parts apart, Text is what a person reads.</summary>
    public class HwPart { public string Kind = "", Id = "", Text = ""; }

    public class HwChange
    {
        public DateTime When;
        public string Kind = "", Title = "", Before = "", After = "";
    }

    /// <summary>
    /// Remembers the hardware from one look to the next, so an upgrade shows up as "what changed" and a part
    /// that vanished is noticed. Parts are told apart by a fingerprint; serial numbers are not stored.
    /// </summary>
    public class HardwareHistory
    {
        public DateTime First, Last;
        public List<HwPart> Parts = new List<HwPart>();
        public List<HwChange> Changes = new List<HwChange>();
        public List<SpeedResult> Speeds = new List<SpeedResult>();
        public MemoryTimings Timings;

        /// <summary>Set by the self-tests.</summary>
        public static string FileOverride;
        const string FileName = "hardware.json";
        const int MaxChanges = 60, MaxSpeeds = 20;
        static readonly object Gate = new object();

        static string Finger(params string[] parts)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes("TuneForge|" + string.Join("|", parts)));
                return BitConverter.ToString(h, 0, 8).Replace("-", "");
            }
        }

        static void Add(List<HwPart> l, string kind, string id, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            HwPart p = new HwPart(); p.Kind = kind; p.Id = id; p.Text = text;
            l.Add(p);
        }

        /// <summary>The parts worth remembering. External drives and monitors come and go, so they are left out.</summary>
        public static List<HwPart> PartsOf(HardwareInfo h)
        {
            List<HwPart> l = new List<HwPart>();
            Add(l, "Processor", Finger(h.Cpu.Specification), h.Cpu.Name);
            Add(l, "Motherboard", Finger(h.Board.Maker, h.Board.Model, h.Board.Serial), h.BoardTitle);
            Add(l, "BIOS", Finger(h.Board.BiosVersion, h.Board.BiosDate), h.BoardLine);
            for (int i = 0; i < h.Memory.Modules.Count; i++)
            {
                MemoryModule m = h.Memory.Modules[i];
                if (!m.Empty) Add(l, "Memory", Finger(m.Slot, m.PartNumber, m.Serial, m.Bytes.ToString()), (HardwareInfo.MemorySize(m.Bytes) + " " + m.Type + " " + m.Manufacturer + " " + m.PartNumber).Trim() + " in " + h.SlotTitle(i).ToLowerInvariant());
            }
            foreach (GpuInfo g in h.Gpus) Add(l, "Graphics", Finger(g.VendorId.ToString(), g.DeviceId.ToString(), g.SubSystemId.ToString(), g.Bus.ToString()), HardwareInfo.GpuName(g));
            foreach (DiskInfo d in h.Disks) if (!d.External && !d.Removable) Add(l, "Drive", Finger(d.Model, d.Serial, d.Bytes.ToString()), d.Model + ", " + HardwareInfo.DriveSize(d.Bytes));
            return l;
        }

        /// <summary>
        /// Differences between two looks, per kind of part. A kind that is missing completely from the new
        /// look counts as "could not be read", not as removed.
        /// </summary>
        public static List<HwChange> Compare(List<HwPart> before, List<HwPart> after, DateTime when)
        {
            List<HwChange> l = new List<HwChange>();
            foreach (string kind in new string[] { "Processor", "Motherboard", "BIOS", "Memory", "Graphics", "Drive" })
            {
                List<HwPart> old = before.FindAll(delegate(HwPart p) { return p.Kind == kind; }), now = after.FindAll(delegate(HwPart p) { return p.Kind == kind; });
                if (old.Count == 0 || now.Count == 0) continue;
                List<HwPart> gone = Without(old, now), added = Without(now, old);
                if (gone.Count == 0 && added.Count == 0) continue;
                HwChange c = new HwChange();
                c.When = when; c.Kind = kind;
                c.Before = Text(gone); c.After = Text(added);
                string name = kind == "BIOS" ? "BIOS" : kind;
                c.Title = kind == "BIOS" ? "BIOS updated or changed" : gone.Count > 0 && added.Count > 0 ? name + " replaced" : added.Count > 0 ? name + " added" : name + " no longer found";
                l.Add(c);
            }
            return l;
        }

        /// <summary>The parts of a that are not in b, counting duplicates.</summary>
        static List<HwPart> Without(List<HwPart> a, List<HwPart> b)
        {
            List<string> ids = new List<string>();
            foreach (HwPart p in b) ids.Add(p.Id);
            List<HwPart> l = new List<HwPart>();
            foreach (HwPart p in a) if (!ids.Remove(p.Id)) l.Add(p);
            return l;
        }

        static string Text(List<HwPart> l)
        {
            List<string> s = new List<string>();
            foreach (HwPart p in l) s.Add(p.Text);
            return string.Join("; ", s.ToArray());
        }

        /// <summary>Compares this look with the last one, remembers it, and returns the history including anything new.</summary>
        public static HardwareHistory Update(HardwareInfo info)
        {
            lock (Gate)
            {
                HardwareHistory h = Load();
                List<HwPart> now = PartsOf(info);
                if (now.Count == 0) return h;
                List<HwChange> found = h.Parts.Count == 0 ? new List<HwChange>() : Compare(h.Parts, now, info.ReadAt);
                if (h.First == DateTime.MinValue) h.First = info.ReadAt;
                h.Last = info.ReadAt;
                h.Changes.InsertRange(0, found);
                if (h.Changes.Count > MaxChanges) h.Changes.RemoveRange(MaxChanges, h.Changes.Count - MaxChanges);
                // Keep what is known about a kind that could not be read this time.
                foreach (HwPart p in h.Parts) if (!now.Exists(delegate(HwPart n) { return n.Kind == p.Kind; })) now.Add(p);
                h.Parts = now;
                foreach (HwChange c in found) History.Add("Hardware", c.Title + ": " + (c.Before.Length > 0 ? c.Before : "nothing") + " -> " + (c.After.Length > 0 ? c.After : "nothing"));
                h.Save();
                return h;
            }
        }

        public static HardwareHistory AddSpeed(SpeedResult r)
        {
            lock (Gate)
            {
                HardwareHistory h = Load();
                h.Speeds.Insert(0, r);
                if (h.Speeds.Count > MaxSpeeds) h.Speeds.RemoveRange(MaxSpeeds, h.Speeds.Count - MaxSpeeds);
                h.Save();
                return h;
            }
        }

        /// <summary>Remembers imported memory timings; null forgets them.</summary>
        public static HardwareHistory SetTimings(MemoryTimings t)
        {
            lock (Gate)
            {
                HardwareHistory h = Load();
                h.Timings = t;
                h.Save();
                return h;
            }
        }

        // ------------------------------------------------------------------ file
        /// <summary>
        /// Reads the record of this mode. Running as administrator for the first time starts from the
        /// normal user's record; it is only read and shown, never written, from there.
        /// </summary>
        public static HardwareHistory Load()
        {
            string dir = FileOverride == null ? AppPaths.DataDir : null;
            HardwareHistory h = FileOverride != null ? ReadFile(FileOverride) : dir != null ? ReadFile(Path.Combine(dir, FileName)) : null;
            if (h == null && FileOverride == null && Elevation.IsElevated) h = ReadFile(Path.Combine(AppPaths.UserDataDir, FileName));
            return h ?? new HardwareHistory();
        }

        static HardwareHistory ReadFile(string path)
        {
            try
            {
                FileInfo f = new FileInfo(path);
                if (!f.Exists || f.Length > 1024 * 1024) return null;
                return FromJson(File.ReadAllText(path, Encoding.UTF8));
            }
            catch { return null; }
        }

        /// <summary>Null when the text is not a usable record; the next look then starts a new one.</summary>
        public static HardwareHistory FromJson(string json)
        {
            try
            {
                HardwareHistory h = new JavaScriptSerializer().Deserialize<HardwareHistory>(json);
                if (h == null || h.Parts == null || h.Changes == null) return null;
                if (h.Speeds == null) h.Speeds = new List<SpeedResult>();
                h.Parts.RemoveAll(delegate(HwPart p) { return p == null || p.Kind == null || p.Id == null || p.Text == null; });
                h.Changes.RemoveAll(delegate(HwChange c) { return c == null || c.Title == null; });
                h.Speeds.RemoveAll(delegate(SpeedResult s) { return s == null || !(s.Single > 0); });
                foreach (HwChange c in h.Changes) { c.When = c.When.ToLocalTime(); c.Before = c.Before ?? ""; c.After = c.After ?? ""; c.Kind = c.Kind ?? ""; }
                foreach (SpeedResult s in h.Speeds) { s.When = s.When.ToLocalTime(); if (!s.TrueClocks) s.HeldMhz = 0; }
                if (h.Timings != null && !h.Timings.Repair()) h.Timings = null;
                if (h.First != DateTime.MinValue) h.First = h.First.ToLocalTime();
                h.Last = h.Last.ToLocalTime();
                return h;
            }
            catch { return null; }
        }

        public string ToJson() { return new JavaScriptSerializer().Serialize(this); }

        void Save()
        {
            try
            {
                string dir = FileOverride == null ? AppPaths.DataDir : null;
                if (FileOverride == null && dir == null) return;
                string path = FileOverride ?? Path.Combine(dir, FileName), tmp = path + ".tmp";
                File.WriteAllText(tmp, ToJson(), Encoding.UTF8);
                if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
            }
            catch { }
        }
    }
}
