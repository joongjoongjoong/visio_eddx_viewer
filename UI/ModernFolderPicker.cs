using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using EddxViewer.Shared;
using WinForms = System.Windows.Forms;

namespace EddxViewer.UI
{
    /// <summary>
    /// Presents a modern Windows Explorer-style directory selection dialog via IFileDialog (FOS_PICKFOLDERS),
    /// falling back to FolderBrowserDialog if COM initialization fails.
    /// </summary>
    internal static class ModernFolderPicker
    {
        private const int ErrorCancelled = unchecked((int)0x800704C7);
        private const uint FosNoChangeDir = 0x00000008;
        private const uint FosPickFolders = 0x00000020;
        private const uint FosForceFileSystem = 0x00000040;
        private const uint FosPathMustExist = 0x00000800;
        private const uint SigdnFileSysPath = 0x80058000;

        public static string PickFolder(Window owner, string title, string initialDirectory = null)
        {
            string normalizedInitial = !string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory)
                ? initialDirectory
                : null;

            try
            {
                return ShowNativeDialog(owner, title, normalizedInitial);
            }
            catch (Exception ex)
            {
                AppLogger.LogWarning("ModernFolderPicker.PickFolder", $"Falling back to FolderBrowserDialog: {ex.Message}");
                return ShowLegacyFallback(owner, title, normalizedInitial);
            }
        }

        private static string ShowNativeDialog(Window owner, string title, string initialDirectory)
        {
            Type dialogType = Type.GetTypeFromCLSID(new Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7"), throwOnError: true);
            object rawDialog = Activator.CreateInstance(dialogType);
            IFileDialog dialog = (IFileDialog)rawDialog;
            IShellItem startItem = null;
            IShellItem pickedItem = null;

            try
            {
                dialog.GetOptions(out uint currentOpts);
                dialog.SetOptions(currentOpts | FosPickFolders | FosForceFileSystem | FosPathMustExist | FosNoChangeDir);

                if (!string.IsNullOrWhiteSpace(title))
                {
                    dialog.SetTitle(title);
                }

                if (!string.IsNullOrEmpty(initialDirectory))
                {
                    Guid shellItemIid = typeof(IShellItem).GUID;
                    int hrInit = SHCreateItemFromParsingName(initialDirectory, IntPtr.Zero, ref shellItemIid, out startItem);
                    if (hrInit == 0 && startItem != null)
                    {
                        dialog.SetFolder(startItem);
                    }
                }

                IntPtr hwndOwner = owner != null ? new WindowInteropHelper(owner).Handle : IntPtr.Zero;
                int hrShow = dialog.Show(hwndOwner);
                if (hrShow == ErrorCancelled)
                {
                    return null;
                }

                if (hrShow != 0)
                {
                    Marshal.ThrowExceptionForHR(hrShow);
                }

                dialog.GetResult(out pickedItem);
                if (pickedItem == null)
                {
                    return null;
                }

                pickedItem.GetDisplayName(SigdnFileSysPath, out string selectedPath);
                return string.IsNullOrWhiteSpace(selectedPath) ? null : selectedPath;
            }
            finally
            {
                if (pickedItem != null)
                {
                    Marshal.ReleaseComObject(pickedItem);
                }

                if (startItem != null)
                {
                    Marshal.ReleaseComObject(startItem);
                }

                Marshal.ReleaseComObject(dialog);
            }
        }

        private static string ShowLegacyFallback(Window owner, string title, string initialDirectory)
        {
            using (var dlg = new WinForms.FolderBrowserDialog())
            {
                dlg.Description = title ?? string.Empty;
                dlg.ShowNewFolderButton = true;
                if (!string.IsNullOrEmpty(initialDirectory))
                {
                    dlg.SelectedPath = initialDirectory;
                }

                IntPtr hwnd = owner != null ? new WindowInteropHelper(owner).Handle : IntPtr.Zero;
                WinForms.DialogResult result = hwnd != IntPtr.Zero
                    ? dlg.ShowDialog(new Win32OwnerWindow(hwnd))
                    : dlg.ShowDialog();

                return result == WinForms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath)
                    ? dlg.SelectedPath
                    : null;
            }
        }

        private sealed class Win32OwnerWindow : WinForms.IWin32Window
        {
            public IntPtr Handle { get; }

            public Win32OwnerWindow(IntPtr handle)
            {
                Handle = handle;
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string parsingName,
            IntPtr bindContext,
            ref Guid interfaceId,
            [MarshalAs(UnmanagedType.Interface)] out IShellItem shellItem);

        [ComImport]
        [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string name);
            void GetAttributes(uint sfgaoMask, out uint attributes);
            void Compare(IShellItem other, uint hint, out int order);
        }

        [ComImport]
        [Guid("42F85136-DB7E-439C-85F1-E4075D135FC8")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileDialog
        {
            [PreserveSig]
            int Show(IntPtr parentWindow);
            void SetFileTypes(uint specCount, IntPtr filterSpecs);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem folder);
            void SetFolder(IShellItem folder);
            void GetFolder(out IShellItem folder);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem item);
            void AddPlace(IShellItem item, int alignment);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string defaultExtension);
            void Close(int hr);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr filter);
        }
    }
}
