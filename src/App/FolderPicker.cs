using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace TuneForge.App
{
    /// <summary>
    /// Windows' modern "Select folder" dialog (the same one File Explorer uses), reached through its
    /// COM interface because .NET Framework only wraps the old tree-style picker. Falls back to that
    /// old picker if the modern one is unavailable.
    /// </summary>
    public static class FolderPicker
    {
        const uint FOS_PICKFOLDERS = 0x20, FOS_FORCEFILESYSTEM = 0x40, FOS_PATHMUSTEXIST = 0x800;
        const uint SIGDN_FILESYSPATH = 0x80058000;

        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        class FileOpenDialogCom { }

        // Only the methods used here are given real signatures; the rest hold their place in the interface.
        [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint count, IntPtr specs);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem item);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out IntPtr result);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint form, out IntPtr name);
        }

        /// <summary>Returns the chosen folder, or null if the user cancelled.</summary>
        public static string Pick(Window owner, string title)
        {
            try
            {
                IFileDialog dialog = (IFileDialog)new FileOpenDialogCom();
                try
                {
                    uint options;
                    dialog.GetOptions(out options);
                    dialog.SetOptions(options | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST);
                    dialog.SetTitle(title);
                    IntPtr hwnd = owner == null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle;
                    if (dialog.Show(hwnd) != 0) return null; // cancelled
                    IShellItem item;
                    dialog.GetResult(out item);
                    IntPtr namePtr;
                    item.GetDisplayName(SIGDN_FILESYSPATH, out namePtr);
                    try { return Marshal.PtrToStringUni(namePtr); }
                    finally { Marshal.FreeCoTaskMem(namePtr); Marshal.ReleaseComObject(item); }
                }
                finally { Marshal.ReleaseComObject(dialog); }
            }
            catch
            {
                // The modern dialog could not be created: use the classic one.
                using (System.Windows.Forms.FolderBrowserDialog dlg = new System.Windows.Forms.FolderBrowserDialog())
                {
                    dlg.Description = title;
                    dlg.ShowNewFolderButton = false;
                    return dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dlg.SelectedPath : null;
                }
            }
        }
    }
}
