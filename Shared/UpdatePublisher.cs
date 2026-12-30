using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace EddxViewer.Shared
{
    internal static class UpdatePublisher
    {
        private const int NoSignature = unchecked((int)0x800B0100);

        // Keep the unsigned distribution channel usable. Once signed, never silently
        // downgrade to unsigned or switch certificates on an automatic update.
        internal static bool IsCompatible(string current, string candidate)
        {
            if (!System.IO.File.Exists(current) || !System.IO.File.Exists(candidate))
                return false;
            int installed = Verify(current);
            int incoming = Verify(candidate);
            if (installed == NoSignature)
                return incoming == NoSignature || incoming == 0;
            if (installed != 0 || incoming != 0)
                return false;

            using (var first = X509Certificate.CreateFromSignedFile(current))
            using (var second = X509Certificate.CreateFromSignedFile(candidate))
                return string.Equals(first.GetRawCertDataString(), second.GetRawCertDataString(),
                    StringComparison.Ordinal);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileInfo
        {
            internal uint Size;
            internal IntPtr Path, Handle, Subject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TrustData
        {
            internal uint Size;
            internal IntPtr Policy, Client;
            internal uint Ui, Revocation, Choice;
            internal IntPtr File;
            internal uint StateAction;
            internal IntPtr State, Url;
            internal uint Flags, Context;
            internal IntPtr SignatureSettings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);

        private static int Verify(string path)
        {
            var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
            var file = new FileInfo { Size = (uint)Marshal.SizeOf(typeof(FileInfo)) };
            var data = new TrustData
            {
                Size = (uint)Marshal.SizeOf(typeof(TrustData)),
                Ui = 2, // WTD_UI_NONE
                Choice = 1, // WTD_CHOICE_FILE
                Flags = 0x1000 // WTD_CACHE_ONLY_URL_RETRIEVAL
            };
            try
            {
                file.Path = Marshal.StringToCoTaskMemUni(path);
                data.File = Marshal.AllocCoTaskMem((int)file.Size);
                Marshal.StructureToPtr(file, data.File, false);
                return WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            }
            finally
            {
                Marshal.FreeCoTaskMem(data.File);
                Marshal.FreeCoTaskMem(file.Path);
            }
        }
    }
}
