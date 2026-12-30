using System;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace EddxViewer.Shared
{
    public enum AppThemeMode
    {
        System = 0,
        Light = 1,
        Dark = 2
    }

    internal interface IAppSettingsBackend
    {
        bool? ReadBool(string valueName);
        void WriteBool(string valueName, bool value);
        string ReadString(string valueName);
        void WriteString(string valueName, string value);
    }

    internal sealed class RegistryAppSettingsBackend : IAppSettingsBackend
    {
        private readonly string _subKeyPath;

        public RegistryAppSettingsBackend(string subKeyPath)
        {
            if (string.IsNullOrWhiteSpace(subKeyPath))
                throw new ArgumentException("Registry subkey path must not be empty.", nameof(subKeyPath));

            _subKeyPath = subKeyPath.Trim();
        }

        public bool? ReadBool(string valueName)
        {
            if (string.IsNullOrWhiteSpace(valueName))
                return null;

            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(_subKeyPath, writable: false))
                {
                    if (key == null)
                        return null;

                    object rawValue = key.GetValue(valueName);
                    if (rawValue == null)
                        return null;

                    if (rawValue is int intVal)
                        return intVal != 0;

                    if (rawValue is long longVal)
                        return longVal != 0;

                    if (rawValue is string textVal)
                    {
                        string trimmed = textVal.Trim();
                        if (string.Equals(trimmed, "1", StringComparison.Ordinal) ||
                            string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }

                        if (string.Equals(trimmed, "0", StringComparison.Ordinal) ||
                            string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase))
                        {
                            return false;
                        }
                    }

                    return null;
                }
            }
            catch (Exception ex) when (IsRecoverableRegistryException(ex))
            {
                AppLogger.LogWarning("AppSettingsStore.ReadBool", $"Failed to read registry '{_subKeyPath}\\{valueName}': {ex.Message}");
                return null;
            }
        }

        public void WriteBool(string valueName, bool value)
        {
            if (string.IsNullOrWhiteSpace(valueName))
                return;

            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(_subKeyPath, writable: true))
                {
                    key?.SetValue(valueName, value ? 1 : 0, RegistryValueKind.DWord);
                }
            }
            catch (Exception ex) when (IsRecoverableRegistryException(ex))
            {
                AppLogger.LogWarning("AppSettingsStore.WriteBool", $"Failed to write registry '{_subKeyPath}\\{valueName}': {ex.Message}");
            }
        }

        public string ReadString(string valueName)
        {
            if (string.IsNullOrWhiteSpace(valueName))
                return null;

            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(_subKeyPath, writable: false))
                {
                    if (key == null)
                        return null;

                    return key.GetValue(valueName) as string;
                }
            }
            catch (Exception ex) when (IsRecoverableRegistryException(ex))
            {
                AppLogger.LogWarning("AppSettingsStore.ReadString", $"Failed to read registry '{_subKeyPath}\\{valueName}': {ex.Message}");
                return null;
            }
        }

        public void WriteString(string valueName, string value)
        {
            if (string.IsNullOrWhiteSpace(valueName))
                return;

            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(_subKeyPath, writable: true))
                {
                    key?.SetValue(valueName, value ?? string.Empty, RegistryValueKind.String);
                }
            }
            catch (Exception ex) when (IsRecoverableRegistryException(ex))
            {
                AppLogger.LogWarning("AppSettingsStore.WriteString", $"Failed to write registry '{_subKeyPath}\\{valueName}': {ex.Message}");
            }
        }

        private static bool IsRecoverableRegistryException(Exception ex)
        {
            return ex is UnauthorizedAccessException ||
                   ex is SecurityException ||
                   ex is IOException ||
                   ex is ObjectDisposedException;
        }
    }

    public sealed class AppSettingsStore
    {
        public const string DefaultRegistrySubKeyPath = @"Software\EddxViewer\Settings";
        public const string AutoUpdateEnabledValueName = "AutoUpdateEnabled";
        public const bool DefaultAutoUpdateEnabled = true;
        public const string UseNativeVisioDefaultValueName = "UseNativeVisioDefault";
        public const bool DefaultUseNativeVisioDefault = false;
        public const string ThemeModeValueName = "ThemeMode";
        public const AppThemeMode DefaultThemeMode = AppThemeMode.System;

        private readonly object _sync = new object();
        private readonly IAppSettingsBackend _backend;
        private bool? _sessionAuto, _sessionNative;
        private string _sessionPaper;
        private const string PaperKey = "DiagramBackground";
        private AppThemeMode? _sessionTheme;
        public bool LastWriteFailed { get; private set; }

        public AppSettingsStore()
            : this(new RegistryAppSettingsBackend(DefaultRegistrySubKeyPath))
        {
        }

        internal AppSettingsStore(IAppSettingsBackend backend)
        {
            _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        }

        // An empty value restores the document's own paper brush.
        private static string NormalizePaper(string value)
        {
            if (value == null || value.Length != 7 || value[0] != '#') return "";
            for (int i = 1; i < value.Length; i++)
                if (!Uri.IsHexDigit(value[i])) return "";
            return value.ToUpperInvariant();
        }

        public string GetDiagramBackground()
        {
            lock (_sync)
                return _sessionPaper ?? NormalizePaper(_backend.ReadString(PaperKey));
        }

        public void SetDiagramBackground(string color)
        {
            lock (_sync)
            {
                string value = NormalizePaper(color);
                _backend.WriteString(PaperKey, value);
                LastWriteFailed = _backend.ReadString(PaperKey) != value;
                _sessionPaper = LastWriteFailed ? value : null;
            }
        }

        public bool GetAutoUpdateEnabled()
        {
            lock (_sync)
            {
                return _sessionAuto ?? _backend.ReadBool(AutoUpdateEnabledValueName) ?? DefaultAutoUpdateEnabled;
            }
        }

        public bool SetAutoUpdateEnabled(bool enabled)
        {
            lock (_sync)
            {
                _backend.WriteBool(AutoUpdateEnabledValueName, enabled);
                LastWriteFailed = _backend.ReadBool(AutoUpdateEnabledValueName) != enabled;
                _sessionAuto = LastWriteFailed ? enabled : (bool?)null;
                return enabled;
            }
        }

        public bool ToggleAutoUpdateEnabled()
        {
            lock (_sync)
            {
                return SetAutoUpdateEnabled(!GetAutoUpdateEnabled());
            }
        }

        public bool GetUseNativeVisioDefault()
        {
            lock (_sync)
            {
                return _sessionNative ?? _backend.ReadBool(UseNativeVisioDefaultValueName) ?? DefaultUseNativeVisioDefault;
            }
        }

        public bool SetUseNativeVisioDefault(bool useNative)
        {
            lock (_sync)
            {
                _backend.WriteBool(UseNativeVisioDefaultValueName, useNative);
                LastWriteFailed = _backend.ReadBool(UseNativeVisioDefaultValueName) != useNative;
                _sessionNative = LastWriteFailed ? useNative : (bool?)null;
                return useNative;
            }
        }

        public bool ToggleUseNativeVisioDefault()
        {
            lock (_sync)
            {
                return SetUseNativeVisioDefault(!GetUseNativeVisioDefault());
            }
        }

        public AppThemeMode GetThemeMode()
        {
            lock (_sync)
            {
                if (_sessionTheme.HasValue) return _sessionTheme.Value;
                string raw = _backend.ReadString(ThemeModeValueName);
                return TryParseThemeMode(raw, out AppThemeMode parsed) ? parsed : DefaultThemeMode;
            }
        }

        public AppThemeMode SetThemeMode(AppThemeMode mode)
        {
            AppThemeMode normalized = Enum.IsDefined(typeof(AppThemeMode), mode) ? mode : DefaultThemeMode;
            lock (_sync)
            {
                _backend.WriteString(ThemeModeValueName, normalized.ToString());
                LastWriteFailed = _backend.ReadString(ThemeModeValueName) != normalized.ToString();
                _sessionTheme = LastWriteFailed ? normalized : (AppThemeMode?)null;
                return normalized;
            }
        }

        public static bool TryParseThemeMode(string value, out AppThemeMode mode)
        {
            mode = DefaultThemeMode;
            if (string.IsNullOrWhiteSpace(value))
                return false;

            string trimmed = value.Trim();
            if (string.Equals(trimmed, nameof(AppThemeMode.System), StringComparison.OrdinalIgnoreCase))
            {
                mode = AppThemeMode.System;
                return true;
            }

            if (string.Equals(trimmed, nameof(AppThemeMode.Light), StringComparison.OrdinalIgnoreCase))
            {
                mode = AppThemeMode.Light;
                return true;
            }

            if (string.Equals(trimmed, nameof(AppThemeMode.Dark), StringComparison.OrdinalIgnoreCase))
            {
                mode = AppThemeMode.Dark;
                return true;
            }

            return false;
        }
    }
}
