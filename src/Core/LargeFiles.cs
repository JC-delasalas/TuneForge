using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace TuneForge.Core
{
    public class LargeFile
    {
        public string Path { get; set; }
        public long Size { get; set; }
        public DateTime Modified { get; set; }
        public string Name { get { return System.IO.Path.GetFileName(Path); } }
        public string Folder { get { return System.IO.Path.GetDirectoryName(Path); } }
    }

    public class RecycleResult
    {
        public int Moved { get; set; }
        public long Bytes { get; set; }
        public List<string> Refused { get; private set; }
        public RecycleResult() { Refused = new List<string>(); }
    }

    /// <summary>
    /// Finds the biggest personal files on a drive or in the user's profile. It only ever lists
    /// files; removing one is a separate, explicit action that sends it to the Recycle Bin.
    /// </summary>
    public static class LargeFileFinder
    {
        /// <summary>Folders that hold Windows, programs or app data rather than personal files.</summary>
        static bool SkipDirectory(DirectoryInfo d, List<string> skipRoots)
        {
            string name = d.Name;
            if (SafePath.IsHiddenSystemFolder(d)) return true;                 // $Recycle.Bin, Recovery, Windows.old and similar
            if (SafePath.IsOtherUsersProfile(d.FullName)) return true;        // only this user's files are "personal files"
            foreach (string s in skipRoots) if (SafePath.IsSameOrUnder(d.FullName, s)) return true;
            return Settings.IsExcluded(d.FullName);
        }

        /// <summary>The user's own profile, the usual place personal files pile up.</summary>
        public static string ProfileRoot { get { return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } }

        /// <param name="root">A folder or drive root to search.</param>
        /// <param name="minBytes">Smallest file to report.</param>
        /// <param name="max">How many of the largest files to return.</param>
        /// <param name="progress">Called now and then with the number of files looked at.</param>
        public static List<LargeFile> Scan(string root, long minBytes, int max, CancellationToken ct, Action<int> progress)
        {
            List<LargeFile> found = new List<LargeFile>();
            List<string> skip = new List<string>();
            skip.Add(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            skip.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            skip.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            skip.Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
            skip.Add(System.IO.Path.Combine(ProfileRoot, "AppData"));

            DirectoryInfo start;
            try { start = new DirectoryInfo(root); } catch { return found; }
            if (!start.Exists || SafePath.IsReparsePoint(start)) return found;

            Stack<DirectoryInfo> stack = new Stack<DirectoryInfo>();
            stack.Push(start);
            int seen = 0;
            while (stack.Count > 0)
            {
                if (ct.IsCancellationRequested) break;
                DirectoryInfo dir = stack.Pop();
                FileSystemInfo[] entries;
                try { entries = dir.GetFileSystemInfos(); }
                catch { continue; }
                foreach (FileSystemInfo e in entries)
                {
                    if (SafePath.IsReparsePoint(e)) continue; // never follow links, and cloud placeholders are not local data
                    DirectoryInfo sub = e as DirectoryInfo;
                    if (sub != null)
                    {
                        if (!SkipDirectory(sub, skip)) stack.Push(sub);
                        continue;
                    }
                    FileInfo f = (FileInfo)e;
                    seen++;
                    if (progress != null && seen % 5000 == 0) progress(seen);
                    try
                    {
                        if (f.Length < minBytes) continue;
                        if ((f.Attributes & FileAttributes.System) != 0) continue; // pagefile.sys, hiberfil.sys, swapfile.sys
                        LargeFile lf = new LargeFile();
                        lf.Path = f.FullName; lf.Size = f.Length; lf.Modified = f.LastWriteTime;
                        found.Add(lf);
                    }
                    catch { }
                }
            }
            found.Sort(delegate(LargeFile a, LargeFile b) { return b.Size.CompareTo(a.Size); });
            if (max > 0 && found.Count > max) found.RemoveRange(max, found.Count - max);
            return found;
        }

        /// <summary>Sends the chosen files to the Recycle Bin. Anything the safety guard rejects is left alone and reported.</summary>
        public static RecycleResult Recycle(IEnumerable<LargeFile> files)
        {
            RecycleResult r = new RecycleResult();
            // The Recycle Bin works by path. These are user-owned folders, so this is done in standard mode only.
            if (Elevation.IsElevated) { foreach (LargeFile f0 in files) r.Refused.Add(f0.Path); return r; }
            foreach (LargeFile f in files)
            {
                try
                {
                    if (!SafePath.CanRecycleUserFile(f.Path)) { r.Refused.Add(f.Path); continue; }
                    long size = new FileInfo(f.Path).Length;
                    if (Native.SendToRecycleBin(f.Path))
                    {
                        r.Moved++; r.Bytes += size;
                        History.Add("Large files", "Moved to Recycle Bin: " + f.Path + " (" + Fmt.Bytes(size) + ")");
                    }
                    else r.Refused.Add(f.Path);
                }
                catch { r.Refused.Add(f.Path); }
            }
            return r;
        }
    }
}
