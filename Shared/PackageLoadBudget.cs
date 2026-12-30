using System;
using System.Globalization;
using System.IO;
using System.Threading;

namespace EddxViewer.Shared
{
    public sealed class PackageLoadBudget
    {
        public const long DefaultMaxTotalBytes = 512L * 1024L * 1024L;
        public const int DefaultMaxEntryCount = 20000;

        private const string BudgetExceededDataKey = "EddxViewer.PackageBudgetExceeded";

        [ThreadStatic]
        private static PackageLoadBudget _current;

        private long _totalBytesRead;
        private int _entriesProcessed;

        public PackageLoadBudget(
            long maxTotalBytes = DefaultMaxTotalBytes,
            int maxEntryCount = DefaultMaxEntryCount)
        {
            if (maxTotalBytes <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxTotalBytes), "Maximum total byte budget must be positive.");
            }

            if (maxEntryCount <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxEntryCount), "Maximum entry count budget must be positive.");
            }

            MaxTotalBytes = maxTotalBytes;
            MaxEntryCount = maxEntryCount;
        }

        public static PackageLoadBudget Current => _current;

        public long MaxTotalBytes { get; }

        public int MaxEntryCount { get; }

        public long TotalBytesRead => Interlocked.Read(ref _totalBytesRead);

        public int EntriesProcessed => Volatile.Read(ref _entriesProcessed);

        public long RemainingBytes
        {
            get
            {
                long used = TotalBytesRead;
                return used >= MaxTotalBytes ? 0L : (MaxTotalBytes - used);
            }
        }

        public static bool IsBudgetExceededException(Exception ex)
        {
            return ex is InvalidDataException &&
                   ex.Data != null &&
                   ex.Data.Contains(BudgetExceededDataKey);
        }

        public static IDisposable BeginScope(PackageLoadBudget budget)
        {
            if (budget == null)
            {
                throw new ArgumentNullException(nameof(budget));
            }

            PackageLoadBudget previous = _current;
            _current = budget;
            return new Scope(previous);
        }

        public void ValidateArchiveEntryCount(int entryCount)
        {
            if (entryCount > MaxEntryCount)
            {
                throw CreateBudgetExceededException(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "ZIP archive contains {0} entries, exceeding maximum allowed entry count ({1}).",
                        entryCount,
                        MaxEntryCount));
            }
        }

        public void RecordEntryOpened(string entryName = null)
        {
            int count = Interlocked.Increment(ref _entriesProcessed);
            if (count > MaxEntryCount)
            {
                throw CreateBudgetExceededException(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "Package load exceeded maximum allowed entry count ({0}) while opening '{1}'.",
                        MaxEntryCount,
                        string.IsNullOrEmpty(entryName) ? "(unknown)" : entryName));
            }
        }

        public void ValidateDeclaredBytes(long declaredBytes, string sourceName = null)
        {
            if (declaredBytes <= 0)
            {
                return;
            }

            long current = Interlocked.Read(ref _totalBytesRead);
            if (declaredBytes > MaxTotalBytes - current)
            {
                throw CreateBudgetExceededException(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "Package entry '{0}' declared size ({1} bytes) exceeds remaining document budget ({2} of {3} bytes).",
                        string.IsNullOrEmpty(sourceName) ? "(unknown)" : sourceName,
                        declaredBytes,
                        Math.Max(0L, MaxTotalBytes - current),
                        MaxTotalBytes));
            }
        }

        public void ConsumeBytes(long byteCount, string sourceName = null)
        {
            if (byteCount <= 0)
            {
                return;
            }

            long current = Interlocked.Read(ref _totalBytesRead);
            if (byteCount > MaxTotalBytes || current > MaxTotalBytes - byteCount)
            {
                throw CreateBudgetExceededException(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "Package load exceeded maximum total uncompressed size ({0} bytes) while reading '{1}'.",
                        MaxTotalBytes,
                        string.IsNullOrEmpty(sourceName) ? "(unknown)" : sourceName));
            }

            long updated = Interlocked.Add(ref _totalBytesRead, byteCount);
            if (updated > MaxTotalBytes)
            {
                throw CreateBudgetExceededException(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "Package load exceeded maximum total uncompressed size ({0} bytes) while reading '{1}'.",
                        MaxTotalBytes,
                        string.IsNullOrEmpty(sourceName) ? "(unknown)" : sourceName));
            }
        }

        private static InvalidDataException CreateBudgetExceededException(string message)
        {
            var ex = new InvalidDataException(message);
            ex.Data[BudgetExceededDataKey] = true;
            return ex;
        }

        private sealed class Scope : IDisposable
        {
            private readonly PackageLoadBudget _previous;
            private bool _disposed;

            public Scope(PackageLoadBudget previous)
            {
                _previous = previous;
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _current = _previous;
            }
        }
    }
}
