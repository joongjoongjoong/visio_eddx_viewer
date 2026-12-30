using System;
using System.IO;
using EddxViewer.Shared;
using Microsoft.Win32;

namespace EddxViewer.Viewers.Vsdx
{
    public enum NativeVisioResolveKind
    {
        Unavailable = 0,
        UnavailableOnly32BitInstalled = 1,
        InProcess = 2
    }

    public readonly struct NativeVisioResolution : IEquatable<NativeVisioResolution>
    {
        public NativeVisioResolveKind Kind { get; }
        public string Clsid { get; }

        public NativeVisioResolution(NativeVisioResolveKind kind, string clsid = null)
        {
            Kind = kind;
            Clsid = clsid;
        }

        public bool Equals(NativeVisioResolution other)
        {
            return Kind == other.Kind && string.Equals(Clsid, other.Clsid, StringComparison.OrdinalIgnoreCase);
        }

        public override bool Equals(object obj)
        {
            return obj is NativeVisioResolution other && Equals(other);
        }

        public override int GetHashCode()
        {
            int hash = (int)Kind;
            if (!string.IsNullOrEmpty(Clsid))
            {
                hash = (hash * 397) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(Clsid);
            }
            return hash;
        }

        public static bool operator ==(NativeVisioResolution left, NativeVisioResolution right) => left.Equals(right);

        public static bool operator !=(NativeVisioResolution left, NativeVisioResolution right) => !left.Equals(right);
    }

    /// <summary>
    /// Resolves machine-installed 64-bit Microsoft Visio Viewer ActiveX CLSIDs from
    /// HKLM\SOFTWARE\Classes and verifies no per-user HKCU\Software\Classes\CLSID\{clsid}
    /// override exists (in either 64-bit or 32-bit registry views), because COM CoCreateInstance
    /// merges per-user registrations over machine registrations (STAB-03).
    /// </summary>
    public static class NativeVisioRegistryResolver
    {
        private const string MachineClassesSubKey = @"SOFTWARE\Classes";

        private static readonly string[] KnownProgIds =
        {
            "VisioViewer.Viewer",
            "VisioViewer.Viewer.1"
        };

        private static readonly string[] KnownClsids =
        {
            "{F8CF7A98-2C45-4C8D-9151-2D716989DDAB}", // Office 2016 / 2019 / 2021 / Microsoft 365 (64-bit)
            "{279D6C9A-652E-4833-BEFC-312CA8887857}"  // Standalone Microsoft Visio Viewer 2013 / 2016 (64-bit)
        };

        private static readonly char[] InvalidPathChars = Path.GetInvalidPathChars();

        public static bool TryResolveRegisteredClsid(out string clsid)
        {
            clsid = null;
            if (!Environment.Is64BitOperatingSystem || !Environment.Is64BitProcess)
                return false;

            if (!TryResolveRegisteredClsidForView(RegistryView.Registry64, out string candidate))
                return false;

            if (HasUserClsidOverride(candidate))
            {
                AppLogger.LogWarning(
                    "NativeVisioRegistryResolver",
                    $"Detected per-user HKCU CLSID override for {candidate}; rejecting native Visio ActiveX activation.");
                return false;
            }

            clsid = candidate;
            return true;
        }

        public static bool TryResolveRegisteredClsidForView(RegistryView view, out string clsid)
        {
            clsid = null;
            if (!Environment.Is64BitOperatingSystem && view == RegistryView.Registry64)
                return false;

            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (RegistryKey machineClasses = hklm.OpenSubKey(MachineClassesSubKey, writable: false))
                {
                    if (machineClasses == null)
                        return false;

                    for (int i = 0; i < KnownProgIds.Length; i++)
                    {
                        using (RegistryKey clsidKey = machineClasses.OpenSubKey(KnownProgIds[i] + @"\CLSID", writable: false))
                        {
                            string candidate = clsidKey?.GetValue(null)?.ToString();
                            if (TryNormalizeClsid(candidate, out string normalized) &&
                                IsClsidInprocAvailable(machineClasses, normalized, view))
                            {
                                clsid = normalized;
                                return true;
                            }
                        }
                    }

                    for (int i = 0; i < KnownClsids.Length; i++)
                    {
                        string known = KnownClsids[i];
                        if (IsClsidInprocAvailable(machineClasses, known, view))
                        {
                            clsid = known;
                            return true;
                        }
                    }
                }
            }
            catch
            {
                // Ignore restricted registry reads and fall back safely to managed VSDX engine.
            }

            return false;
        }

        public static NativeVisioResolution Resolve64Bit()
        {
            if (Environment.Is64BitOperatingSystem &&
                Environment.Is64BitProcess &&
                TryResolveRegisteredClsidForView(RegistryView.Registry64, out string inProcClsid))
            {
                if (HasUserClsidOverride(inProcClsid))
                {
                    AppLogger.LogWarning(
                        "NativeVisioRegistryResolver",
                        $"Detected per-user HKCU CLSID override for {inProcClsid}; disabling native Visio ActiveX and using managed VSDX fallback.");
                    return new NativeVisioResolution(NativeVisioResolveKind.Unavailable);
                }

                return new NativeVisioResolution(NativeVisioResolveKind.InProcess, inProcClsid);
            }

            if (TryResolveRegisteredClsidForView(RegistryView.Registry32, out _))
                return new NativeVisioResolution(NativeVisioResolveKind.UnavailableOnly32BitInstalled);

            return new NativeVisioResolution(NativeVisioResolveKind.Unavailable);
        }

        internal static bool HasUserClsidOverride(string clsid)
        {
            if (!TryNormalizeClsid(clsid, out string normalized))
                return true;

            string subKeyPath = @"Software\Classes\CLSID\" + normalized;
            RegistryView[] views = Environment.Is64BitOperatingSystem
                ? new[] { RegistryView.Registry64, RegistryView.Registry32 }
                : new[] { RegistryView.Registry32 };

            for (int i = 0; i < views.Length; i++)
            {
                try
                {
                    using (RegistryKey hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, views[i]))
                    using (RegistryKey clsidKey = hkcu.OpenSubKey(subKeyPath, writable: false))
                    {
                        if (clsidKey != null)
                            return true;
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.LogWarning(
                        "NativeVisioRegistryResolver",
                        $"Failed inspecting HKCU\\{subKeyPath} ({views[i]}): {ex.Message}; refusing native ActiveX activation.");
                    return true;
                }
            }

            return false;
        }

        public static bool TryResolveInprocServerPath(string rawInprocValue, out string resolvedPath)
        {
            return TryResolveInprocServerPath(rawInprocValue, RegistryView.Registry64, out resolvedPath);
        }

        public static bool TryResolveInprocServerPath(string rawInprocValue, RegistryView view, out string resolvedPath)
        {
            resolvedPath = null;
            if (string.IsNullOrWhiteSpace(rawInprocValue))
                return false;

            string expanded = Environment.ExpandEnvironmentVariables(rawInprocValue.Trim());
            if (string.IsNullOrWhiteSpace(expanded))
                return false;

            string candidate;
            if (expanded[0] == '"')
            {
                int closingQuote = expanded.IndexOf('"', 1);
                candidate = closingQuote > 1
                    ? expanded.Substring(1, closingQuote - 1).Trim()
                    : expanded.Trim('"').Trim();
            }
            else
            {
                candidate = StripTrailingUnquotedArguments(expanded);
            }

            if (string.IsNullOrWhiteSpace(candidate) || candidate.IndexOfAny(InvalidPathChars) >= 0)
                return false;

            try
            {
                if (!Path.IsPathRooted(candidate))
                {
                    string sysDir = GetSystemDirectoryForView(view);
                    if (string.IsNullOrWhiteSpace(sysDir))
                        return false;

                    candidate = Path.Combine(sysDir, candidate);
                }

                resolvedPath = Path.GetFullPath(candidate);
                return true;
            }
            catch
            {
                resolvedPath = null;
                return false;
            }
        }

        private static bool TryNormalizeClsid(string rawClsid, out string normalized)
        {
            normalized = null;
            if (string.IsNullOrWhiteSpace(rawClsid))
                return false;

            if (!Guid.TryParse(rawClsid.Trim(), out Guid parsed))
                return false;

            normalized = parsed.ToString("B").ToUpperInvariant();
            return true;
        }

        private static bool IsClsidInprocAvailable(RegistryKey machineClasses, string normalizedClsid, RegistryView view)
        {
            using (RegistryKey inproc = machineClasses.OpenSubKey(@"CLSID\" + normalizedClsid + @"\InprocServer32", writable: false))
            {
                string rawPath = inproc?.GetValue(null)?.ToString();
                return TryResolveInprocServerPath(rawPath, view, out string dllPath) && File.Exists(dllPath);
            }
        }

        private static string StripTrailingUnquotedArguments(string text)
        {
            int dllEnd = FindModuleExtensionEnd(text, ".dll");
            if (dllEnd < 0)
                dllEnd = FindModuleExtensionEnd(text, ".ocx");

            if (dllEnd > 0)
                return text.Substring(0, dllEnd).Trim();

            bool hasSeparator = text.IndexOf('\\') >= 0 || text.IndexOf('/') >= 0;
            if (!hasSeparator)
            {
                int spaceIdx = text.IndexOf(' ');
                if (spaceIdx > 0)
                    return text.Substring(0, spaceIdx).Trim();
            }

            return text.Trim();
        }

        private static int FindModuleExtensionEnd(string text, string ext)
        {
            int searchFrom = 0;
            while (searchFrom < text.Length)
            {
                int idx = text.IndexOf(ext, searchFrom, StringComparison.OrdinalIgnoreCase);
                if (idx < 0)
                    return -1;

                int end = idx + ext.Length;
                if (end == text.Length || char.IsWhiteSpace(text[end]))
                    return end;

                searchFrom = end;
            }

            return -1;
        }

        private static string GetSystemDirectoryForView(RegistryView view)
        {
            if (view == RegistryView.Registry32 && Environment.Is64BitOperatingSystem)
            {
                string sysWow64 = Environment.GetFolderPath(Environment.SpecialFolder.SystemX86);
                if (!string.IsNullOrWhiteSpace(sysWow64))
                    return sysWow64;
            }

            return Environment.SystemDirectory;
        }
    }
}
