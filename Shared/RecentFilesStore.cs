using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security;
using System.Threading;
using Microsoft.Win32;
using System.IO;

namespace EddxViewer.Shared
{
    internal interface IRecentFilesBackend
    {
        IReadOnlyList<string> ReadAll();
        void WriteAll(IReadOnlyList<string> entries);
        void Clear();
        IReadOnlyList<string> Update(Func<IReadOnlyList<string>, IReadOnlyList<string>> mutator);
    }

    internal sealed class RegistryRecentFilesBackend : IRecentFilesBackend
    {
        private const int MutexWaitTimeoutMs = 300;
        private static readonly char[] InvalidMutexNameChars = { '\\', '/', ':', '*', '?', '"', '<', '>', '|', ' ' };

        private readonly string _subKeyPath;
        private readonly int _maxCount;
        private readonly string _mutexName;

        public RegistryRecentFilesBackend(string subKeyPath, int maxCount)
        {
            if (string.IsNullOrWhiteSpace(subKeyPath))
                throw new ArgumentException("Registry subkey path must not be empty.", nameof(subKeyPath));

            if (maxCount <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxCount));

            _subKeyPath = subKeyPath.Trim();
            _maxCount = maxCount;
            _mutexName = BuildMutexName(_subKeyPath);
        }

        public IReadOnlyList<string> ReadAll()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(_subKeyPath, writable: false))
                {
                    if (key == null)
                        return Array.Empty<string>();

                    return ReadValuesFromKey(key, _maxCount);
                }
            }
            catch (Exception ex) when (IsRecoverableRegistryException(ex))
            {
                AppLogger.LogWarning("RecentFilesStore.ReadAll", $"Failed to read registry '{_subKeyPath}': {ex.Message}");
                return Array.Empty<string>();
            }
        }

        public void WriteAll(IReadOnlyList<string> entries)
        {
            RunWithCrossProcessMutex(() =>
            {
                WriteValuesCore(entries);
                return null;
            }, allowUnsynchronizedFallback: false);
        }

        public void Clear()
        {
            RunWithCrossProcessMutex(() =>
            {
                ClearValuesCore();
                return null;
            }, allowUnsynchronizedFallback: false);
        }

        public IReadOnlyList<string> Update(Func<IReadOnlyList<string>, IReadOnlyList<string>> mutator)
        {
            if (mutator == null)
                throw new ArgumentNullException(nameof(mutator));

            IReadOnlyList<string> updated = RunWithCrossProcessMutex(() =>
            {
                IReadOnlyList<string> current = ReadAll();
                IReadOnlyList<string> next = mutator(current) ?? Array.Empty<string>();
                WriteValuesCore(next);
                return next;
            }, allowUnsynchronizedFallback: false);

            return updated ?? ReadAll();
        }

        private void WriteValuesCore(IReadOnlyList<string> entries)
        {
            try
            {
                int count = entries?.Count ?? 0;
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(_subKeyPath, writable: true))
                {
                    if (key == null)
                        return;

                    for (int i = 0; i < count; i++)
                    {
                        string valueName = BuildValueName(i + 1);
                        key.SetValue(valueName, entries[i] ?? string.Empty, RegistryValueKind.String);
                    }

                    DeleteStaleFileValues(key, keepCount: count);
                }
            }
            catch (Exception ex) when (IsRecoverableRegistryException(ex))
            {
                AppLogger.LogWarning("RecentFilesStore.WriteAll", $"Failed to write registry '{_subKeyPath}': {ex.Message}");
            }
        }

        private void ClearValuesCore()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(_subKeyPath, writable: true))
                {
                    if (key == null)
                        return;

                    DeleteStaleFileValues(key, keepCount: 0);
                }
            }
            catch (Exception ex) when (IsRecoverableRegistryException(ex))
            {
                AppLogger.LogWarning("RecentFilesStore.Clear", $"Failed to clear registry '{_subKeyPath}': {ex.Message}");
            }
        }

        private static IReadOnlyList<string> ReadValuesFromKey(RegistryKey key, int maxCount)
        {
            var results = new List<string>(maxCount);
            for (int i = 1; i <= maxCount; i++)
            {
                string valueName = BuildValueName(i);
                object rawValue = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (rawValue is string str && !string.IsNullOrWhiteSpace(str))
                {
                    results.Add(str);
                }
            }

            return results;
        }

        private void DeleteStaleFileValues(RegistryKey key, int keepCount)
        {
            for (int i = keepCount + 1; i <= _maxCount; i++)
            {
                key.DeleteValue(BuildValueName(i), throwOnMissingValue: false);
            }

            string[] names = key.GetValueNames();
            for (int i = 0; i < names.Length; i++)
            {
                if (TryParseSlotIndex(names[i], out int slotIndex) && slotIndex > keepCount)
                {
                    key.DeleteValue(names[i], throwOnMissingValue: false);
                }
            }
        }

        private IReadOnlyList<string> RunWithCrossProcessMutex(
            Func<IReadOnlyList<string>> action,
            bool allowUnsynchronizedFallback)
        {
            Mutex mutex = null;
            bool acquired = false;
            try
            {
                mutex = new Mutex(initiallyOwned: false, name: _mutexName);
                try
                {
                    acquired = mutex.WaitOne(MutexWaitTimeoutMs);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }

                if (!acquired)
                {
                    AppLogger.LogWarning(
                        "RecentFilesStore.Mutex",
                        $"Timed out waiting for mutex '{_mutexName}' while updating '{_subKeyPath}'.");
                    return allowUnsynchronizedFallback ? action() : null;
                }

                return action();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is WaitHandleCannotBeOpenedException || ex is IOException)
            {
                AppLogger.LogWarning("RecentFilesStore.Mutex", $"Mutex unavailable for '{_subKeyPath}': {ex.Message}");
                return allowUnsynchronizedFallback ? action() : null;
            }
            finally
            {
                if (mutex != null)
                {
                    if (acquired)
                    {
                        try
                        {
                            mutex.ReleaseMutex();
                        }
                        catch (ApplicationException)
                        {
                        }
                    }

                    mutex.Dispose();
                }
            }
        }

        private static bool IsRecoverableRegistryException(Exception ex)
        {
            return ex is SecurityException ||
                   ex is UnauthorizedAccessException ||
                   ex is IOException ||
                   ex is ObjectDisposedException ||
                   ex is ArgumentException;
        }

        private static string BuildValueName(int oneBasedIndex)
        {
            return RecentFilesStore.ValueNamePrefix + oneBasedIndex.ToString(CultureInfo.InvariantCulture);
        }

        private static bool TryParseSlotIndex(string valueName, out int slotIndex)
        {
            slotIndex = 0;
            if (string.IsNullOrEmpty(valueName) ||
                !valueName.StartsWith(RecentFilesStore.ValueNamePrefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string suffix = valueName.Substring(RecentFilesStore.ValueNamePrefix.Length);
            return int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out slotIndex) &&
                   slotIndex >= 1;
        }

        private static string BuildMutexName(string subKeyPath)
        {
            string normalized = subKeyPath.ToLowerInvariant();
            char[] chars = normalized.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (Array.IndexOf(InvalidMutexNameChars, chars[i]) >= 0)
                {
                    chars[i] = '_';
                }
            }

            return @"Local\EddxViewer.RecentFiles." + new string(chars);
        }
    }

    public sealed class RecentFilesStore
    {
        public const int DefaultMaxCount = 5;
        public const string DefaultRegistrySubKeyPath = @"Software\EddxViewer\RecentFiles";
        public const string ValueNamePrefix = "File";

        private readonly object _sync = new object();
        private readonly IRecentFilesBackend _backend;
        private readonly int _maxCount;
        private readonly Func<string, bool> _isSupportedFile;

        public RecentFilesStore(int maxCount = DefaultMaxCount, Func<string, bool> isSupportedFile = null)
            : this(new RegistryRecentFilesBackend(DefaultRegistrySubKeyPath, maxCount), maxCount, isSupportedFile)
        {
        }

        internal RecentFilesStore(
            IRecentFilesBackend backend,
            int maxCount = DefaultMaxCount,
            Func<string, bool> isSupportedFile = null)
        {
            if (maxCount <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxCount));

            _backend = backend ?? throw new ArgumentNullException(nameof(backend));
            _maxCount = maxCount;
            _isSupportedFile = isSupportedFile;
        }

        public int MaxCount => _maxCount;

        public IReadOnlyList<string> Load()
        {
            lock (_sync)
            {
                return SanitizeEntries(_backend.ReadAll());
            }
        }

        public IReadOnlyList<string> Record(string path)
        {
            string normalized = NormalizeAndValidate(path);
            if (normalized == null)
                return Load();

            lock (_sync)
            {
                return _backend.Update(existing =>
                {
                    var next = new List<string>(_maxCount) { normalized };
                    IReadOnlyList<string> sanitized = SanitizeEntries(existing);
                    for (int i = 0; i < sanitized.Count && next.Count < _maxCount; i++)
                    {
                        if (!string.Equals(sanitized[i], normalized, StringComparison.OrdinalIgnoreCase))
                        {
                            next.Add(sanitized[i]);
                        }
                    }

                    return next;
                });
            }
        }

        public IReadOnlyList<string> Remove(string path)
        {
            string normalized = NormalizePath(path);
            if (normalized == null)
                return Load();

            lock (_sync)
            {
                return _backend.Update(existing =>
                {
                    IReadOnlyList<string> sanitized = SanitizeEntries(existing);
                    var next = new List<string>(sanitized.Count);
                    for (int i = 0; i < sanitized.Count; i++)
                    {
                        if (!string.Equals(sanitized[i], normalized, StringComparison.OrdinalIgnoreCase))
                        {
                            next.Add(sanitized[i]);
                        }
                    }

                    return next;
                });
            }
        }

        public void Clear()
        {
            lock (_sync)
            {
                _backend.Clear();
            }
        }

        private string NormalizeAndValidate(string path)
        {
            string normalized = NormalizePath(path);
            if (normalized == null)
                return null;

            if (_isSupportedFile != null && !_isSupportedFile(normalized))
                return null;

            return normalized;
        }

        private IReadOnlyList<string> SanitizeEntries(IReadOnlyList<string> rawEntries)
        {
            if (rawEntries == null || rawEntries.Count == 0)
                return Array.Empty<string>();

            var results = new List<string>(Math.Min(rawEntries.Count, _maxCount));
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < rawEntries.Count && results.Count < _maxCount; i++)
            {
                string normalized = NormalizeAndValidate(rawEntries[i]);
                if (normalized != null && seen.Add(normalized))
                {
                    results.Add(normalized);
                }
            }

            return results;
        }

        internal static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            string trimmed = path.Trim();
            if (trimmed.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                return null;

            try
            {
                return Path.GetFullPath(trimmed);
            }
            catch
            {
                return null;
            }
        }
    }
}
