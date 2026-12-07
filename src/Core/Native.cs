using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace TuneForge.Core
{
    public static class Native
    {
        // ---------------- Recycle Bin ----------------
        // Default (8-byte) packing is correct for 64-bit processes; this app is built x64 only.
        [StructLayout(LayoutKind.Sequential)]
        struct SHQUERYRBINFO
        {
            public uint cbSize;
            public long i64Size;
            public long i64NumItems;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHQueryRecycleBin(string pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHEmptyRecycleBin(IntPtr hwnd, string pszRootPath, uint dwFlags);

        public static bool QueryRecycleBin(out long bytes, out long items)
        {
            bytes = 0; items = 0;
            try
            {
                SHQUERYRBINFO info = new SHQUERYRBINFO();
                info.cbSize = (uint)Marshal.SizeOf(typeof(SHQUERYRBINFO));
                int hr = SHQueryRecycleBin(null, ref info);
                if (hr != 0) return false;
                bytes = info.i64Size; items = info.i64NumItems;
                return true;
            }
            catch { return false; }
        }

        public static bool EmptyRecycleBin()
        {
            const uint SHERB_NOCONFIRMATION = 1, SHERB_NOPROGRESSUI = 2, SHERB_NOSOUND = 4;
            try
            {
                int hr = SHEmptyRecycleBin(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
                return hr == 0 || hr == unchecked((int)0x8000FFFF); // E_UNEXPECTED is returned when already empty
            }
            catch { return false; }
        }

        // ---------------- Send to Recycle Bin ----------------
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)] public string pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

        /// <summary>
        /// Moves a file or folder to the Recycle Bin. The path must be fully qualified:
        /// SHFileOperation deletes permanently when given a relative path.
        /// </summary>
        public static bool SendToRecycleBin(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath) || !Path.IsPathRooted(fullPath)) return false;
            fullPath = Path.GetFullPath(fullPath);
            if (!File.Exists(fullPath) && !Directory.Exists(fullPath)) return false;
            const uint FO_DELETE = 3;
            const ushort FOF_SILENT = 0x0004, FOF_NOCONFIRMATION = 0x0010, FOF_ALLOWUNDO = 0x0040, FOF_NOERRORUI = 0x0400, FOF_WANTNUKEWARNING = 0x4000;
            SHFILEOPSTRUCT op = new SHFILEOPSTRUCT();
            op.wFunc = FO_DELETE;
            op.pFrom = fullPath + "\0\0";
            // FOF_WANTNUKEWARNING: if an item is too big for the Recycle Bin (or the drive has none), Windows
            // asks instead of silently deleting it for good. "Goes to the Recycle Bin" must stay true.
            op.fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING);
            try
            {
                int rc = SHFileOperation(ref op);
                return rc == 0 && !op.fAnyOperationsAborted;
            }
            catch { return false; }
        }

        // ---------------- Race-free deletion ----------------
        // Deleting by path is unsafe when elevated: between "check the path" and "delete the path" a
        // standard user can swap a parent folder for a junction that points into a system folder.
        // These helpers open a handle first, ask Windows where that handle REALLY points, check
        // that location, and then delete through the same handle. The object checked is the object
        // deleted, whatever happens to the path in the meantime.

        const uint DELETE = 0x00010000, FILE_READ_ATTRIBUTES = 0x80, FILE_WRITE_ATTRIBUTES = 0x100;
        const uint SHARE_ALL = 7, OPEN_EXISTING = 3;
        const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000, FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
        const uint ATTR_READONLY = 0x1, ATTR_DIRECTORY = 0x10, ATTR_NORMAL = 0x80, ATTR_REPARSE = 0x400;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFinalPathNameByHandleW(Microsoft.Win32.SafeHandles.SafeFileHandle handle, StringBuilder path, uint cch, uint flags);

        [StructLayout(LayoutKind.Sequential, Pack = 4)] // the native struct is all DWORDs: 52 bytes, no padding
        struct BY_HANDLE_FILE_INFORMATION
        {
            public uint dwFileAttributes;
            public long ftCreationTime;      // FILETIME fields are two DWORDs each; with 4-byte packing they read as longs
            public long ftLastAccessTime;
            public long ftLastWriteTime;
            public uint dwVolumeSerialNumber, nFileSizeHigh, nFileSizeLow, nNumberOfLinks, nFileIndexHigh, nFileIndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle, out BY_HANDLE_FILE_INFORMATION info);

        [StructLayout(LayoutKind.Sequential)]
        struct FILE_BASIC_INFO
        {
            public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime;
            public uint FileAttributes;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle, int infoClass, ref FILE_BASIC_INFO info, uint size);

        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetFileInformationByHandle")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool SetFileDisposition(Microsoft.Win32.SafeHandles.SafeFileHandle handle, int infoClass, ref byte deleteFlag, uint size);

        static string FinalPath(Microsoft.Win32.SafeHandles.SafeFileHandle h)
        {
            StringBuilder sb = new StringBuilder(1024);
            uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
            if (n == 0) return null;
            if (n >= sb.Capacity) { sb = new StringBuilder((int)n + 2); n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0); if (n == 0) return null; }
            string s = sb.ToString();
            if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return null; // network location
            if (s.StartsWith(@"\\?\")) s = s.Substring(4);
            return s;
        }

        /// <summary>
        /// What a file physically is, as "volume:index", plus how many names (hard links) it has. Two
        /// paths with the same identity are one file, not two copies. Null when it cannot be opened.
        /// </summary>
        public static string FileIdentity(string path, out int links)
        {
            links = 0;
            try
            {
                using (Microsoft.Win32.SafeHandles.SafeFileHandle h = CreateFileW(path, FILE_READ_ATTRIBUTES, SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
                {
                    if (h.IsInvalid) return null;
                    BY_HANDLE_FILE_INFORMATION info;
                    if (!GetFileInformationByHandle(h, out info)) return null;
                    links = (int)info.nNumberOfLinks;
                    return info.dwVolumeSerialNumber + ":" + info.nFileIndexHigh + ":" + info.nFileIndexLow;
                }
            }
            catch { return null; }
        }

        const uint GENERIC_WRITE = 0x40000000, FILE_FLAG_WRITE_THROUGH = 0x80000000;
        const uint ATTR_SPARSE = 0x200, ATTR_COMPRESSED = 0x800, ATTR_OFFLINE = 0x1000, ATTR_ENCRYPTED = 0x4000, ATTR_RECALL_OPEN = 0x40000, ATTR_RECALL_DATA = 0x400000;

        /// <summary>
        /// Opens one file for overwriting its contents in place, with nobody else allowed to have it
        /// open. Refuses anything where overwriting would not reach the stored data, or would reach
        /// something else: a link, a file with a second name, and compressed, sparse, encrypted or
        /// cloud-only files (Windows writes those somewhere new instead of over the old data).
        /// The caller owns the returned handle. Null with a reason when refused.
        /// </summary>
        public static Microsoft.Win32.SafeHandles.SafeFileHandle OpenForOverwrite(string path, Func<string, bool> finalPathAllowed, out long size, out string refusal)
        {
            size = 0; refusal = null;
            Microsoft.Win32.SafeHandles.SafeFileHandle h = CreateFileW(path, GENERIC_WRITE | DELETE | FILE_READ_ATTRIBUTES, 0, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_WRITE_THROUGH, IntPtr.Zero);
            if (h.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                h.Dispose();
                refusal = err == 32 ? "it is open in another program" : (err == 5 ? "access was denied" : "it could not be opened (error " + err + ")");
                return null;
            }
            BY_HANDLE_FILE_INFORMATION info;
            string final = null;
            if (!GetFileInformationByHandle(h, out info)) refusal = "its details could not be read";
            else if ((info.dwFileAttributes & (ATTR_REPARSE | ATTR_DIRECTORY)) != 0) refusal = "it is a link or a folder";
            else if (info.nNumberOfLinks > 1) refusal = "the same file also exists under another name (a hard link)";
            else if ((info.dwFileAttributes & (ATTR_OFFLINE | ATTR_RECALL_OPEN | ATTR_RECALL_DATA)) != 0) refusal = "it is stored in the cloud, not on this PC";
            else if ((info.dwFileAttributes & (ATTR_COMPRESSED | ATTR_SPARSE | ATTR_ENCRYPTED)) != 0) refusal = "it is compressed, sparse or encrypted by Windows, so overwriting would not reach the stored data";
            else if ((final = FinalPath(h)) == null || finalPathAllowed == null || !finalPathAllowed(final)) refusal = "its real location is not one TuneForge may change";
            if (refusal != null) { h.Dispose(); return null; }
            size = ((long)info.nFileSizeHigh << 32) | info.nFileSizeLow;
            return h;
        }

        /// <summary>
        /// The real location of a path after Windows resolves every junction and symbolic link in it,
        /// or null if it cannot be opened.
        /// </summary>
        public static string ResolveFinalPath(string path)
        {
            try
            {
                using (Microsoft.Win32.SafeHandles.SafeFileHandle h = CreateFileW(path, 0, SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
                {
                    if (h.IsInvalid) return null;
                    return FinalPath(h);
                }
            }
            catch { return null; }
        }

        /// <summary>
        /// True when this process is allowed to delete the file or folder (it can open it with delete
        /// access). Nothing is changed. Used to tell "needs administrator" from "you can remove this".
        /// </summary>
        public static bool HasDeleteAccess(string path)
        {
            try
            {
                using (Microsoft.Win32.SafeHandles.SafeFileHandle h = OpenForDelete(path, false))
                    return !h.IsInvalid;
            }
            catch { return false; }
        }

        static Microsoft.Win32.SafeHandles.SafeFileHandle OpenForDelete(string path, bool wantWriteAttributes)
        {
            uint access = DELETE | FILE_READ_ATTRIBUTES | (wantWriteAttributes ? FILE_WRITE_ATTRIBUTES : 0);
            return CreateFileW(path, access, SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
        }

        /// <summary>
        /// Deletes one file through a handle. The file is left alone when it is in use, is a link,
        /// was modified after <paramref name="mustBeOlderThanUtc"/>, or when its real location is
        /// rejected by <paramref name="finalPathAllowed"/>.
        /// </summary>
        public static bool DeleteFileByHandle(string path, Func<string, bool> finalPathAllowed, DateTime? mustBeOlderThanUtc, out long size)
        {
            size = 0;
            try
            {
                Microsoft.Win32.SafeHandles.SafeFileHandle h = OpenForDelete(path, true);
                if (h.IsInvalid && Marshal.GetLastWin32Error() == 5) { h.Dispose(); h = OpenForDelete(path, false); }
                using (h)
                {
                    if (h.IsInvalid) return false; // missing, access denied, or open elsewhere without delete sharing
                    BY_HANDLE_FILE_INFORMATION info;
                    if (!GetFileInformationByHandle(h, out info)) return false;
                    if ((info.dwFileAttributes & (ATTR_REPARSE | ATTR_DIRECTORY)) != 0) return false;
                    if (mustBeOlderThanUtc != null)
                    {
                        DateTime cutoff = mustBeOlderThanUtc.Value;
                        if (DateTime.FromFileTimeUtc(info.ftLastWriteTime) > cutoff || DateTime.FromFileTimeUtc(info.ftCreationTime) > cutoff) return false;
                    }
                    string final = FinalPath(h);
                    if (final == null || finalPathAllowed == null || !finalPathAllowed(final)) return false;

                    bool readOnly = (info.dwFileAttributes & ATTR_READONLY) != 0;
                    // A read-only file with other hard links: clearing the attribute would change it for those other names too. Leave it.
                    if (readOnly && info.nNumberOfLinks > 1) return false;
                    if (readOnly)
                    {
                        FILE_BASIC_INFO basic = new FILE_BASIC_INFO();
                        basic.FileAttributes = ATTR_NORMAL; // zero times mean "leave unchanged"
                        if (!SetFileInformationByHandle(h, 0, ref basic, (uint)Marshal.SizeOf(typeof(FILE_BASIC_INFO)))) return false;
                    }
                    byte del = 1;
                    bool ok = SetFileDisposition(h, 4, ref del, 1);
                    if (!ok && readOnly)
                    {
                        FILE_BASIC_INFO restore = new FILE_BASIC_INFO();
                        restore.FileAttributes = info.dwFileAttributes; // put the attributes back exactly as they were
                        SetFileInformationByHandle(h, 0, ref restore, (uint)Marshal.SizeOf(typeof(FILE_BASIC_INFO)));
                    }
                    if (ok) size = ((long)info.nFileSizeHigh << 32) | info.nFileSizeLow;
                    return ok;
                }
            }
            catch { return false; }
        }

        /// <summary>Removes a directory through a handle, only if it is empty, is not a link and its real location is allowed.</summary>
        public static bool DeleteEmptyDirectoryByHandle(string path, Func<string, bool> finalPathAllowed)
        {
            try
            {
                using (Microsoft.Win32.SafeHandles.SafeFileHandle h = OpenForDelete(path, false))
                {
                    if (h.IsInvalid) return false;
                    BY_HANDLE_FILE_INFORMATION info;
                    if (!GetFileInformationByHandle(h, out info)) return false;
                    if ((info.dwFileAttributes & ATTR_REPARSE) != 0 || (info.dwFileAttributes & ATTR_DIRECTORY) == 0) return false;
                    string final = FinalPath(h);
                    if (final == null || finalPathAllowed == null || !finalPathAllowed(final)) return false;
                    byte del = 1;
                    return SetFileDisposition(h, 4, ref del, 1); // Windows refuses this for a non-empty directory
                }
            }
            catch { return false; }
        }

        // ---------------- Memory / CPU ----------------
        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        public static void GetMemory(out long totalBytes, out long availableBytes)
        {
            MEMORYSTATUSEX m = new MEMORYSTATUSEX();
            m.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            if (GlobalMemoryStatusEx(ref m)) { totalBytes = (long)m.ullTotalPhys; availableBytes = (long)m.ullAvailPhys; }
            else { totalBytes = 0; availableBytes = 0; }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        /// <summary>Samples total CPU usage. Call repeatedly; each call reports usage since the previous one.</summary>
        public class CpuSampler
        {
            long _idle, _kernel, _user;
            bool _primed;

            public double Sample()
            {
                long idle, kernel, user;
                if (!GetSystemTimes(out idle, out kernel, out user)) return 0;
                double result = 0;
                if (_primed)
                {
                    long dIdle = idle - _idle, dTotal = (kernel - _kernel) + (user - _user);
                    if (dTotal > 0) result = Math.Max(0, Math.Min(100, 100.0 * (dTotal - dIdle) / dTotal));
                }
                _idle = idle; _kernel = kernel; _user = user; _primed = true;
                return result;
            }
        }
    }
}
