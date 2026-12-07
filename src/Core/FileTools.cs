using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace TuneForge.Core
{
    // =====================================================================================
    // Shared: walking the user's personal files
    // =====================================================================================

    /// <summary>
    /// Walks personal files only, the same way the large-file finder does: Windows, installed
    /// programs, app data, other accounts, hidden system folders and anything on the never-clean
    /// list are not entered, and links are never followed.
    /// </summary>
    public static class PersonalTree
    {
        public static List<string> SkipRoots()
        {
            List<string> skip = new List<string>();
            skip.Add(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            skip.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            skip.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            skip.Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
            skip.Add(Path.Combine(LargeFileFinder.ProfileRoot, "AppData"));
            return skip;
        }

        public static bool Skip(DirectoryInfo d, List<string> skipRoots)
        {
            if (SafePath.IsHiddenSystemFolder(d)) return true;
            if (SafePath.IsOtherUsersProfile(d.FullName)) return true;
            foreach (string s in skipRoots) if (SafePath.IsSameOrUnder(d.FullName, s)) return true;
            return Settings.IsExcluded(d.FullName);
        }

        /// <summary>True for a file whose contents are only in the cloud. Reading one would download it.</summary>
        public static bool IsCloudOnly(FileSystemInfo f)
        {
            const int Offline = 0x1000, RecallOnOpen = 0x40000, RecallOnDataAccess = 0x400000;
            try { return ((int)f.Attributes & (Offline | RecallOnOpen | RecallOnDataAccess)) != 0; }
            catch { return true; }
        }

        public static void Walk(string root, CancellationToken ct, Action<FileInfo> onFile)
        {
            List<string> skip = SkipRoots();
            DirectoryInfo start;
            try { start = new DirectoryInfo(root); } catch { return; }
            if (!start.Exists || SafePath.IsReparsePoint(start)) return;
            Stack<DirectoryInfo> stack = new Stack<DirectoryInfo>();
            stack.Push(start);
            while (stack.Count > 0)
            {
                if (ct.IsCancellationRequested) return;
                DirectoryInfo dir = stack.Pop();
                FileSystemInfo[] entries;
                try { entries = dir.GetFileSystemInfos(); }
                catch { continue; }
                foreach (FileSystemInfo e in entries)
                {
                    if (SafePath.IsReparsePoint(e)) continue;
                    DirectoryInfo sub = e as DirectoryInfo;
                    if (sub != null) { if (!Skip(sub, skip)) stack.Push(sub); continue; }
                    onFile((FileInfo)e);
                }
            }
        }
    }

    // =====================================================================================
    // Duplicate files
    // =====================================================================================

    public class DuplicateFile
    {
        public string Path { get; set; }
        public long Size { get; set; }
        public DateTime ModifiedUtc { get; set; }
        public string Name { get { return System.IO.Path.GetFileName(Path); } }
        public string Folder { get { return System.IO.Path.GetDirectoryName(Path); } }
    }

    /// <summary>Files with exactly the same contents. Oldest first.</summary>
    public class DuplicateGroup
    {
        public long Size { get; set; }
        public List<DuplicateFile> Files { get; private set; }
        /// <summary>The space the extra copies take.</summary>
        public long Wasted { get { return Size * (Files.Count - 1); } }
        public DuplicateGroup() { Files = new List<DuplicateFile>(); }
    }

    /// <summary>
    /// Finds personal files that are byte-for-byte identical. Files are matched by size first, then
    /// by a fingerprint of their start and end, and finally by a SHA-256 of the whole contents, so
    /// two files are only ever called duplicates when every byte was read and compared.
    /// Files that live only in the cloud are skipped (comparing them would download them), and
    /// two names for one physical file (hard links) are not counted as copies.
    /// </summary>
    public static class DuplicateFinder
    {
        const int Edge = 64 * 1024;

        static string Hex(byte[] bytes) { return BitConverter.ToString(bytes).Replace("-", ""); }

        static FileStream OpenRead(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
        }

        /// <summary>A fingerprint of the first and last 64 KB. Cheap, and enough to rule most files out.</summary>
        static string EdgeHash(string path, long size)
        {
            using (FileStream fs = OpenRead(path))
            using (SHA256 sha = new SHA256CryptoServiceProvider())
            {
                byte[] buffer = new byte[Edge];
                int n = ReadFully(fs, buffer);
                sha.TransformBlock(buffer, 0, n, null, 0);
                if (size > 2L * Edge)
                {
                    fs.Seek(-Edge, SeekOrigin.End);
                    n = ReadFully(fs, buffer);
                    sha.TransformBlock(buffer, 0, n, null, 0);
                }
                else if (size > Edge)
                {
                    n = ReadFully(fs, buffer);
                    sha.TransformBlock(buffer, 0, n, null, 0);
                }
                sha.TransformFinalBlock(buffer, 0, 0);
                return Hex(sha.Hash);
            }
        }

        static int ReadFully(Stream s, byte[] buffer)
        {
            int total = 0;
            while (total < buffer.Length)
            {
                int n = s.Read(buffer, total, buffer.Length - total);
                if (n <= 0) break;
                total += n;
            }
            return total;
        }

        static string FullHash(string path, CancellationToken ct, Action<long> onBytes)
        {
            using (FileStream fs = OpenRead(path))
            using (SHA256 sha = new SHA256CryptoServiceProvider())
            {
                byte[] buffer = new byte[1 << 20];
                int n;
                while ((n = fs.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (ct.IsCancellationRequested) return null;
                    sha.TransformBlock(buffer, 0, n, null, 0);
                    if (onBytes != null) onBytes(n);
                }
                sha.TransformFinalBlock(buffer, 0, 0);
                return Hex(sha.Hash);
            }
        }

        /// <param name="minBytes">Smallest file worth comparing.</param>
        /// <param name="progress">Called with a short description of what is being done.</param>
        public static List<DuplicateGroup> Scan(string root, long minBytes, CancellationToken ct, Action<string> progress)
        {
            List<DuplicateGroup> result = new List<DuplicateGroup>();
            if (minBytes < 1) minBytes = 1;

            // 1. Every personal file, by size.
            Dictionary<long, List<DuplicateFile>> bySize = new Dictionary<long, List<DuplicateFile>>();
            int seen = 0;
            PersonalTree.Walk(root, ct, delegate(FileInfo f)
            {
                seen++;
                if (progress != null && seen % 4000 == 0) progress("Listing files… " + seen.ToString("N0"));
                try
                {
                    long size = f.Length;
                    if (size < minBytes) return;
                    if ((f.Attributes & FileAttributes.System) != 0 || PersonalTree.IsCloudOnly(f)) return;
                    DuplicateFile d = new DuplicateFile();
                    d.Path = f.FullName; d.Size = size; d.ModifiedUtc = f.LastWriteTimeUtc;
                    List<DuplicateFile> list;
                    if (!bySize.TryGetValue(size, out list)) { list = new List<DuplicateFile>(); bySize[size] = list; }
                    list.Add(d);
                }
                catch { }
            });
            if (ct.IsCancellationRequested) return result;

            // 2. Same size: compare a fingerprint of both ends.
            List<List<DuplicateFile>> candidates = new List<List<DuplicateFile>>();
            int toCheck = 0, done = 0;
            foreach (List<DuplicateFile> same in bySize.Values) if (same.Count > 1) toCheck += same.Count;
            foreach (List<DuplicateFile> same in bySize.Values)
            {
                if (same.Count < 2) continue;
                Dictionary<string, List<DuplicateFile>> byEdge = new Dictionary<string, List<DuplicateFile>>();
                foreach (DuplicateFile d in same)
                {
                    if (ct.IsCancellationRequested) return result;
                    done++;
                    if (progress != null && done % 200 == 0) progress("Comparing files of the same size… " + done.ToString("N0") + " of " + toCheck.ToString("N0"));
                    string h;
                    try { h = EdgeHash(d.Path, d.Size); } catch { continue; } // unreadable or in use: leave it out
                    List<DuplicateFile> list;
                    if (!byEdge.TryGetValue(h, out list)) { list = new List<DuplicateFile>(); byEdge[h] = list; }
                    list.Add(d);
                }
                foreach (List<DuplicateFile> g in byEdge.Values) if (g.Count > 1) candidates.Add(g);
            }

            // 3. Still equal: read every byte.
            long totalBytes = 0, readBytes = 0;
            foreach (List<DuplicateFile> g in candidates) if (g[0].Size > 2L * Edge) totalBytes += g[0].Size * g.Count;
            long lastReport = 0;
            foreach (List<DuplicateFile> g in candidates)
            {
                Dictionary<string, List<DuplicateFile>> byHash = new Dictionary<string, List<DuplicateFile>>();
                if (g[0].Size <= 2L * Edge) byHash["whole"] = g; // the fingerprint already covered the whole file
                else
                {
                    foreach (DuplicateFile d in g)
                    {
                        if (ct.IsCancellationRequested) return result;
                        string h;
                        try
                        {
                            h = FullHash(d.Path, ct, delegate(long n)
                            {
                                readBytes += n;
                                if (progress != null && readBytes - lastReport > (64L << 20)) { lastReport = readBytes; progress("Reading possible duplicates… " + Fmt.Bytes(readBytes) + " of " + Fmt.Bytes(totalBytes)); }
                            });
                        }
                        catch { continue; }
                        if (h == null) return result;
                        List<DuplicateFile> list;
                        if (!byHash.TryGetValue(h, out list)) { list = new List<DuplicateFile>(); byHash[h] = list; }
                        list.Add(d);
                    }
                }
                foreach (List<DuplicateFile> same in byHash.Values)
                {
                    if (same.Count < 2) continue;
                    // Two names for the same physical file are one file, not two copies.
                    DuplicateGroup group = new DuplicateGroup();
                    group.Size = same[0].Size;
                    HashSet<string> identities = new HashSet<string>();
                    foreach (DuplicateFile d in same)
                    {
                        int links;
                        string id = Native.FileIdentity(d.Path, out links);
                        if (id == null || !identities.Add(id)) continue;
                        group.Files.Add(d);
                    }
                    if (group.Files.Count < 2) continue;
                    group.Files.Sort(delegate(DuplicateFile a, DuplicateFile b) { int c = a.ModifiedUtc.CompareTo(b.ModifiedUtc); return c != 0 ? c : string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase); });
                    result.Add(group);
                }
            }
            result.Sort(delegate(DuplicateGroup a, DuplicateGroup b) { return b.Wasted.CompareTo(a.Wasted); });
            return result;
        }

        static bool Unchanged(DuplicateFile f)
        {
            try
            {
                FileInfo fi = new FileInfo(f.Path);
                return fi.Exists && fi.Length == f.Size && fi.LastWriteTimeUtc == f.ModifiedUtc;
            }
            catch { return false; }
        }

        /// <summary>
        /// Sends the chosen copies to the Recycle Bin. A group is left completely alone when every one
        /// of its files was chosen, or when no copy that stays behind is still there unchanged: at
        /// least one copy of the contents always survives.
        /// </summary>
        public static RecycleResult Recycle(IEnumerable<DuplicateGroup> groups, ICollection<string> chosenPaths)
        {
            RecycleResult r = new RecycleResult();
            HashSet<string> chosen = new HashSet<string>(chosenPaths, StringComparer.OrdinalIgnoreCase);
            foreach (DuplicateGroup g in groups)
            {
                List<DuplicateFile> remove = new List<DuplicateFile>();
                bool keeper = false;
                foreach (DuplicateFile f in g.Files)
                {
                    if (chosen.Contains(f.Path)) remove.Add(f);
                    else if (!keeper && Unchanged(f)) keeper = true;
                }
                if (remove.Count == 0) continue;
                // The Recycle Bin works by path. These are user-owned folders, so this is done in standard mode only.
                if (!keeper || Elevation.IsElevated) { foreach (DuplicateFile f in remove) r.Refused.Add(f.Path); continue; }
                foreach (DuplicateFile f in remove)
                {
                    try
                    {
                        if (!Unchanged(f) || !SafePath.CanRecycleUserFile(f.Path) || !Native.SendToRecycleBin(f.Path)) { r.Refused.Add(f.Path); continue; }
                        r.Moved++; r.Bytes += f.Size;
                        History.Add("File tools", "Moved a duplicate to the Recycle Bin: " + f.Path + " (" + Fmt.Bytes(f.Size) + ")");
                    }
                    catch { r.Refused.Add(f.Path); }
                }
            }
            return r;
        }
    }

    // =====================================================================================
    // Empty folders
    // =====================================================================================

    /// <summary>
    /// Finds folders among the user's personal files that hold no file at all, however deep. Only
    /// the top-most empty folder of a chain is listed. Dot-named folders (.git, .vs) and everything
    /// inside them are treated as in use and never listed, as are hidden and system folders.
    /// </summary>
    public static class EmptyFolderFinder
    {
        const int MaxDepth = 60;

        /// <summary>A folder that is needed by name even when it has nothing in it.</summary>
        static bool MustStay(DirectoryInfo d)
        {
            try
            {
                if (d.Name.StartsWith(".") || d.Name.StartsWith("$")) return true;
                if ((d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) return true;
            }
            catch { return true; }
            return SafePath.IsExactProtected(d.FullName) || !SafePath.CanRecycleUserFolder(d.FullName);
        }

        /// <summary>True when the folder holds no file anywhere inside. Its top-most empty sub-folders are returned.</summary>
        static bool Examine(DirectoryInfo dir, int depth, List<string> skip, CancellationToken ct, ref int seen, Action<int> progress, out List<string> emptyChildren)
        {
            emptyChildren = new List<string>();
            if (ct.IsCancellationRequested) return false;
            FileSystemInfo[] entries;
            try { entries = dir.GetFileSystemInfos(); }
            catch { return false; } // cannot look inside: assume it is in use
            bool empty = true;
            foreach (FileSystemInfo e in entries)
            {
                DirectoryInfo sub = e as DirectoryInfo;
                if (sub == null || SafePath.IsReparsePoint(e)) { empty = false; continue; } // a file, or a link (which counts as content)
                seen++;
                if (progress != null && seen % 2000 == 0) progress(seen);
                if (depth >= MaxDepth || PersonalTree.Skip(sub, skip) || sub.Name.StartsWith(".")) { empty = false; continue; }
                List<string> below;
                bool subEmpty = Examine(sub, depth + 1, skip, ct, ref seen, progress, out below);
                if (subEmpty && !MustStay(sub)) emptyChildren.Add(sub.FullName);
                else
                {
                    empty = false;
                    emptyChildren.AddRange(below); // the folder stays, so its own empty sub-folders are the ones to offer
                }
            }
            return empty;
        }

        public static List<string> Scan(string root, CancellationToken ct, Action<int> progress)
        {
            List<string> found = new List<string>();
            DirectoryInfo start;
            try { start = new DirectoryInfo(root); } catch { return found; }
            if (!start.Exists || SafePath.IsReparsePoint(start)) return found;
            int seen = 0;
            Examine(start, 0, PersonalTree.SkipRoots(), ct, ref seen, progress, out found); // the starting folder itself is never offered
            found.Sort(StringComparer.OrdinalIgnoreCase);
            return found;
        }

        /// <summary>True when nothing but (empty) folders is inside, checked again at the moment of removal.</summary>
        public static bool IsStillEmpty(string path, int depth)
        {
            try
            {
                if (depth > MaxDepth) return false;
                foreach (FileSystemInfo e in new DirectoryInfo(path).GetFileSystemInfos())
                {
                    if (!(e is DirectoryInfo) || SafePath.IsReparsePoint(e)) return false;
                    if (!IsStillEmpty(e.FullName, depth + 1)) return false;
                }
                return true;
            }
            catch { return false; }
        }

        public static RecycleResult Recycle(IEnumerable<string> folders)
        {
            RecycleResult r = new RecycleResult();
            foreach (string path in folders)
            {
                try
                {
                    // The Recycle Bin works by path. These are user-owned folders, so this is done in standard mode only.
                    if (Elevation.IsElevated || !SafePath.CanRecycleUserFolder(path) || !IsStillEmpty(path, 0) || !Native.SendToRecycleBin(path)) { r.Refused.Add(path); continue; }
                    r.Moved++;
                    History.Add("File tools", "Moved an empty folder to the Recycle Bin: " + path);
                }
                catch { r.Refused.Add(path); }
            }
            return r;
        }
    }

    // =====================================================================================
    // Broken shortcuts
    // =====================================================================================

    public class BrokenShortcut
    {
        public string Path { get; set; }
        public string Target { get; set; }
        /// <summary>"Desktop", "Start menu", or the same "(all users)".</summary>
        public string Location { get; set; }
        /// <summary>True for a shortcut every account sees; removing it needs administrator rights.</summary>
        public bool AllUsers { get; set; }
        public string Name { get { return System.IO.Path.GetFileNameWithoutExtension(Path); } }
    }

    public class ShortcutRemoveResult
    {
        public int Removed { get; set; }
        public int NeedAdmin { get; set; }
        public int NeedStandard { get; set; }
        public List<string> Refused { get; private set; }
        public ShortcutRemoveResult() { Refused = new List<string>(); }
    }

    /// <summary>
    /// Finds shortcuts on the Desktop and in the Start menu whose target file or folder no longer
    /// exists. A shortcut is only called broken when its target is a plain path on a fixed drive that
    /// is connected right now: shortcuts to network places, removable drives, Store apps and
    /// Windows' own special targets are never reported.
    /// </summary>
    public static class ShortcutFinder
    {
        class Root { public string Dir; public string Label; public bool AllUsers; public bool Deep; }

        static List<Root> Roots()
        {
            List<Root> roots = new List<Root>();
            Add(roots, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Desktop", false, false);
            Add(roots, System.IO.Path.Combine(SafePath.RoamingAppData, "Microsoft", "Windows", "Start Menu", "Programs"), "Start menu", false, true);
            Add(roots, Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "Desktop (all users)", true, false);
            Add(roots, Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Start menu (all users)", true, true);
            return roots;
        }

        static void Add(List<Root> roots, string dir, string label, bool allUsers, bool deep)
        {
            dir = SafePath.Normalize(dir);
            if (dir.Length == 0) return;
            Root r = new Root();
            r.Dir = dir; r.Label = label; r.AllUsers = allUsers; r.Deep = deep;
            roots.Add(r);
        }

        static dynamic _shell;

        /// <summary>Where a shortcut points, or null when it cannot be read.</summary>
        public static string TargetOf(string lnk)
        {
            try
            {
                if (_shell == null)
                {
                    Type t = Type.GetTypeFromProgID("WScript.Shell");
                    if (t == null) return null;
                    _shell = Activator.CreateInstance(t);
                }
                string target = _shell.CreateShortcut(lnk).TargetPath;
                return target;
            }
            catch { return null; }
        }

        /// <summary>True only when the target is a plain path on a connected fixed drive and nothing is there.</summary>
        public static bool IsMissing(string target)
        {
            string p = SafePath.Normalize(target);
            if (p.Length < 4) return false;                                             // empty, special, network or a bare drive
            if (p.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) >= 0) return false; // Store apps: not readable from here
            try
            {
                DriveInfo drive = new DriveInfo(p.Substring(0, 3));
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) return false;
                return !File.Exists(p) && !Directory.Exists(p);
            }
            catch { return false; }
        }

        public static List<BrokenShortcut> Scan(CancellationToken ct)
        {
            List<BrokenShortcut> found = new List<BrokenShortcut>();
            foreach (Root root in Roots())
            {
                if (!Directory.Exists(root.Dir)) continue;
                foreach (FileInfo f in SafePath.EnumerateFiles(root.Dir, "*.lnk", root.Deep))
                {
                    if (ct.IsCancellationRequested) return found;
                    string target = TargetOf(f.FullName);
                    if (!IsMissing(target)) continue;
                    BrokenShortcut b = new BrokenShortcut();
                    b.Path = f.FullName; b.Target = target; b.Location = root.Label; b.AllUsers = root.AllUsers;
                    found.Add(b);
                }
            }
            return found;
        }

        static Root RootOf(string path)
        {
            foreach (Root r in Roots()) if (SafePath.IsSameOrUnder(path, r.Dir) && !string.Equals(SafePath.Normalize(path), r.Dir, StringComparison.OrdinalIgnoreCase)) return r;
            return null;
        }

        /// <summary>
        /// Removes shortcuts that are still broken. The user's own go to the Recycle Bin (standard mode
        /// only). All-users shortcuts need administrator rights and are deleted through a handle,
        /// after checking that the file really is a shortcut inside one of the all-users folders.
        /// </summary>
        public static ShortcutRemoveResult Remove(IEnumerable<string> paths)
        {
            ShortcutRemoveResult r = new ShortcutRemoveResult();
            foreach (string raw in paths)
            {
                string path = SafePath.Normalize(raw);
                try
                {
                    Root root = path.Length == 0 ? null : RootOf(path);
                    if (root == null || !path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || !File.Exists(path) || !IsMissing(TargetOf(path))) { r.Refused.Add(raw); continue; }
                    if (root.AllUsers)
                    {
                        if (!Elevation.IsElevated) { r.NeedAdmin++; continue; }
                        long size;
                        string dir = root.Dir;
                        bool ok = Native.DeleteFileByHandle(path, delegate(string final) { return final.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && SafePath.IsSameOrUnder(final, dir); }, null, out size);
                        if (!ok) { r.Refused.Add(raw); continue; }
                    }
                    else
                    {
                        if (Elevation.IsElevated) { r.NeedStandard++; continue; }
                        if (!SafePath.ResolvesToItself(path) || !Native.SendToRecycleBin(path)) { r.Refused.Add(raw); continue; }
                    }
                    r.Removed++;
                    History.Add("File tools", "Removed a broken shortcut: " + path);
                }
                catch { r.Refused.Add(raw); }
            }
            return r;
        }
    }

    // =====================================================================================
    // File shredder
    // =====================================================================================

    public class ShredResult
    {
        public int Shredded { get; set; }
        public long Bytes { get; set; }
        /// <summary>"file name: reason" for each file that was left alone.</summary>
        public List<string> Refused { get; private set; }
        public ShredResult() { Refused = new List<string>(); }
    }

    /// <summary>
    /// Deletes a personal file so that ordinary recovery tools cannot bring it back: its contents are
    /// overwritten once with random data, written through to the drive, and only then is the file
    /// renamed and deleted. There is no undo and no Recycle Bin.
    ///
    /// What this does not promise: on an SSD the drive itself may keep older copies of the data in
    /// cells it has not reused yet, which software cannot reach. Copies elsewhere (cloud history,
    /// backups, File History, restore points) are not touched. The page says both.
    ///
    /// Only the user's own personal files are accepted, by the same rule as for the Recycle Bin, and
    /// only in standard mode.
    /// </summary>
    public static class Shredder
    {
        /// <summary>Why this file cannot be shredded, or null when it can.</summary>
        public static string WhyNot(string path)
        {
            if (Elevation.IsElevated) return "shredding works in standard mode only (not as administrator)";
            string p = SafePath.Normalize(path);
            if (p.Length == 0) return "it is not a file on this PC";
            if (Directory.Exists(p)) return "it is a folder; choose the files inside it";
            if (!File.Exists(p)) return "it no longer exists";
            if (!SafePath.CanRecycleUserFile(p)) return "it is not one of your personal files (it belongs to Windows, a program or app data, or is reached through a link)";
            try { if (PersonalTree.IsCloudOnly(new FileInfo(p))) return "it is stored in the cloud, not on this PC"; } catch { return "it could not be read"; }
            return null;
        }

        public static bool Shred(string path, out long size, out string refusal)
        {
            size = 0;
            refusal = WhyNot(path);
            if (refusal != null) return false;
            string p = SafePath.Normalize(path);
            try
            {
                FileInfo fi = new FileInfo(p);
                if (fi.IsReadOnly) fi.IsReadOnly = false;
                Microsoft.Win32.SafeHandles.SafeFileHandle handle = null;
                for (int attempt = 0; attempt < 4 && handle == null; attempt++)
                {
                    // An antivirus or the search indexer can hold a file for a moment; a program that keeps it open will still be refused.
                    if (attempt > 0) Thread.Sleep(200);
                    handle = Native.OpenForOverwrite(p, delegate(string final) { return string.Equals(SafePath.Normalize(final), p, StringComparison.OrdinalIgnoreCase); }, out size, out refusal);
                    if (handle == null && refusal != "it is open in another program") break;
                }
                if (handle == null) return false;
                using (FileStream fs = new FileStream(handle, FileAccess.Write, 1 << 16))
                {
                    byte[] noise = new byte[1 << 20];
                    using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(noise);
                    long left = size;
                    fs.Position = 0;
                    while (left > 0)
                    {
                        int n = (int)Math.Min(left, noise.Length);
                        fs.Write(noise, 0, n);
                        left -= n;
                    }
                    fs.Flush(true);   // through to the drive before anything else happens
                    fs.SetLength(0);
                    fs.Flush(true);
                }
                // Rename so the old name does not linger in the folder's records, then delete.
                string gone = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(p), Guid.NewGuid().ToString("N") + ".tmp");
                try { File.Move(p, gone); } catch { gone = p; }
                File.Delete(gone);
                return true;
            }
            catch (Exception ex) { refusal = ex.Message; return false; }
        }

        public static ShredResult ShredAll(IEnumerable<string> paths, Action<string> progress)
        {
            ShredResult r = new ShredResult();
            foreach (string path in paths)
            {
                if (progress != null) { try { progress(System.IO.Path.GetFileName(path)); } catch { } }
                long size;
                string refusal;
                if (Shred(path, out size, out refusal)) { r.Shredded++; r.Bytes += size; }
                else r.Refused.Add(System.IO.Path.GetFileName(path) + ": " + refusal);
            }
            // File names are deliberately not written to the history: the point was to leave no trace of them.
            if (r.Shredded > 0) History.Add("File tools", "Shredded " + Fmt.Count(r.Shredded, "file") + ", " + Fmt.Bytes(r.Bytes));
            return r;
        }
    }
}
