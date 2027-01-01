using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace CollaViewer
{
    // The standard Explorer dialog in folder mode. .NET Framework only wraps the old tree.
    static class FolderPicker
    {
        public static string Show(Window owner, string title, string start)
        {
            var dialog = (IFileDialog)new FileOpenDialog();
            try
            {
                uint options;
                dialog.GetOptions(out options);
                dialog.SetOptions(options | 0x20 | 0x40); // FOS_PICKFOLDERS, FOS_FORCEFILESYSTEM
                dialog.SetTitle(title);
                IShellItem folder;
                var id = typeof(IShellItem).GUID;
                if (start != null && SHCreateItemFromParsingName(start, IntPtr.Zero, ref id, out folder) == 0) dialog.SetFolder(folder);
                if (dialog.Show(new WindowInteropHelper(owner).Handle) != 0) return null;
                dialog.GetResult(out folder);
                string path;
                folder.GetDisplayName(0x80058000, out path); // SIGDN_FILESYSPATH
                return path;
            }
            finally { Marshal.FinalReleaseComObject(dialog); }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid id, out IShellItem item);

        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        class FileOpenDialog { }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void SkipBindToHandler();
            void SkipGetParent();
            void GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        }

        // Methods must stay in COM order. The Skip entries are unused slots.
        [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SkipSetFileTypes();
            void SkipSetFileTypeIndex();
            void SkipGetFileTypeIndex();
            void SkipAdvise();
            void SkipUnadvise();
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SkipSetDefaultFolder();
            void SetFolder(IShellItem folder);
            void SkipGetFolder();
            void SkipGetCurrentSelection();
            void SkipSetFileName();
            void SkipGetFileName();
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SkipSetOkButtonLabel();
            void SkipSetFileNameLabel();
            void GetResult(out IShellItem item);
        }
    }
}
