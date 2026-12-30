using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace EddxViewer.Shared
{
    public static class PackageXmlHelper
    {
        public const int DefaultMaxEntryBytes = 64 * 1024 * 1024;
        public const long DefaultMaxXmlChars = 64L * 1024 * 1024;
        public const int MaxInitialStreamCapacityBytes = 4 * 1024 * 1024;

        private const int ReadChunkBytes = 81920;
        private static readonly char[] SlashSeparators = { '/' };
        private static readonly char[] InvalidPathChars = Path.GetInvalidPathChars();

        public static XDocument LoadXmlSafe(
            Stream stream,
            bool preserveWhitespace = false,
            long maxChars = DefaultMaxXmlChars)
        {
            return LoadXmlSafe(stream, preserveWhitespace, maxChars, PackageLoadBudget.Current);
        }

        public static XDocument LoadXmlSafe(
            Stream stream,
            bool preserveWhitespace,
            long maxChars,
            PackageLoadBudget budget)
        {
            return LoadXmlSafeInternal(stream, preserveWhitespace, maxChars, budget ?? PackageLoadBudget.Current, null);
        }

        public static XDocument LoadEntryXmlSafe(
            ZipArchiveEntry entry,
            bool preserveWhitespace = false,
            long maxChars = DefaultMaxXmlChars,
            PackageLoadBudget budget = null)
        {
            if (entry == null)
            {
                throw new ArgumentNullException(nameof(entry));
            }

            PackageLoadBudget effectiveBudget = budget ?? PackageLoadBudget.Current;
            effectiveBudget?.RecordEntryOpened(entry.FullName);

            long declaredLength = TryGetDeclaredEntryLength(entry);
            if (effectiveBudget != null && declaredLength > 0)
            {
                effectiveBudget.ValidateDeclaredBytes(declaredLength, entry.FullName);
            }

            using (Stream stream = entry.Open())
            {
                return LoadXmlSafeInternal(stream, preserveWhitespace, maxChars, effectiveBudget, entry.FullName);
            }
        }

        public static XmlReader CreateSafeXmlReader(
            Stream stream,
            bool ignoreWhitespace = true,
            long maxChars = DefaultMaxXmlChars)
        {
            return CreateSafeXmlReaderInternal(stream, ignoreWhitespace, maxChars, PackageLoadBudget.Current, null);
        }

        public static byte[] ReadBytesBounded(ZipArchiveEntry entry, int maxBytes = DefaultMaxEntryBytes)
        {
            return ReadBytesBounded(entry, maxBytes, PackageLoadBudget.Current);
        }

        public static byte[] ReadBytesBounded(ZipArchiveEntry entry, int maxBytes, PackageLoadBudget budget)
        {
            if (entry == null)
            {
                throw new ArgumentNullException(nameof(entry));
            }

            if (maxBytes <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxBytes), "Maximum byte limit must be positive.");
            }

            PackageLoadBudget effectiveBudget = budget ?? PackageLoadBudget.Current;
            effectiveBudget?.RecordEntryOpened(entry.FullName);

            long declaredLength = TryGetDeclaredEntryLength(entry);
            if (declaredLength > maxBytes)
            {
                throw new InvalidDataException(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "ZIP entry '{0}' declared size ({1} bytes) exceeds maximum allowed ({2} bytes).",
                        entry.FullName,
                        declaredLength,
                        maxBytes));
            }

            if (effectiveBudget != null && declaredLength > 0)
            {
                effectiveBudget.ValidateDeclaredBytes(declaredLength, entry.FullName);
            }

            int capacityCap = Math.Min(maxBytes, MaxInitialStreamCapacityBytes);
            int initialCapacity = declaredLength > 0
                ? (int)Math.Min(declaredLength, (long)capacityCap)
                : 0;

            using (Stream stream = entry.Open())
            using (var ms = initialCapacity > 0 ? new MemoryStream(initialCapacity) : new MemoryStream())
            {
                CopyBounded(stream, ms, maxBytes, entry.FullName, effectiveBudget);
                return ms.ToArray();
            }
        }

        public static byte[] DecompressGZipBounded(byte[] compressed, int maxBytes = DefaultMaxEntryBytes)
        {
            if (compressed == null)
            {
                throw new ArgumentNullException(nameof(compressed));
            }

            if (maxBytes <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxBytes), "Maximum byte limit must be positive.");
            }

            if (compressed.Length == 0)
            {
                return Array.Empty<byte>();
            }

            int capacityCap = Math.Min(maxBytes, MaxInitialStreamCapacityBytes);
            int initialCapacity = (int)Math.Min((long)capacityCap, Math.Max(256L, (long)compressed.Length * 2L));

            using (var src = new MemoryStream(compressed, writable: false))
            using (var gz = new GZipStream(src, CompressionMode.Decompress))
            using (var dst = new MemoryStream(initialCapacity))
            {
                CopyBounded(gz, dst, maxBytes, "GZip stream", PackageLoadBudget.Current);
                return dst.ToArray();
            }
        }

        public static string NormalizeZipRelativePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            string unescaped = UnescapePercentEncodingSafe(path.Trim());
            if (string.IsNullOrWhiteSpace(unescaped) || unescaped.IndexOf('\0') >= 0)
            {
                return null;
            }

            // Reject external URIs or Windows drive letters (e.g. "http://...", "file://...", "C:\...")
            if (unescaped.IndexOf(':') >= 0)
            {
                return null;
            }

            string slashNormalized = unescaped.Replace('\\', '/').TrimStart('/');
            if (slashNormalized.Length == 0)
            {
                return null;
            }

            string[] rawSegments = slashNormalized.Split(SlashSeparators, StringSplitOptions.RemoveEmptyEntries);
            var stack = new List<string>(rawSegments.Length);

            for (int i = 0; i < rawSegments.Length; i++)
            {
                string seg = rawSegments[i];
                if (seg.Length == 0 || string.Equals(seg, ".", StringComparison.Ordinal))
                {
                    continue;
                }

                if (string.Equals(seg, "..", StringComparison.Ordinal))
                {
                    if (stack.Count == 0)
                    {
                        // Attempted traversal above package root
                        return null;
                    }

                    stack.RemoveAt(stack.Count - 1);
                }
                else
                {
                    stack.Add(seg);
                }
            }

            return stack.Count == 0 ? null : string.Join("/", stack);
        }

        public static string NormalizeZipPath(string basePartOrDir, string relativeTarget)
        {
            if (string.IsNullOrWhiteSpace(relativeTarget))
            {
                return null;
            }

            string trimmedTarget = relativeTarget.Trim();
            string unescapedTarget = UnescapePercentEncodingSafe(trimmedTarget);
            if (string.IsNullOrWhiteSpace(unescapedTarget) || unescapedTarget.IndexOf('\0') >= 0)
            {
                return null;
            }

            if (unescapedTarget.IndexOf(':') >= 0)
            {
                return null;
            }

            string targetSlashes = unescapedTarget.Replace('\\', '/');

            // Leading '/' indicates an OPC package-root-relative path
            if (targetSlashes.StartsWith("/", StringComparison.Ordinal))
            {
                return NormalizeZipRelativePath(targetSlashes);
            }

            string baseDir = ExtractBaseDirectory(basePartOrDir);
            string combined = string.IsNullOrEmpty(baseDir)
                ? targetSlashes
                : baseDir + "/" + targetSlashes;

            return NormalizeZipRelativePath(combined);
        }

        public static bool TryResolveSafeDiskPath(string baseDirectory, string relativePath, out string fullPath)
        {
            fullPath = null;

            if (string.IsNullOrWhiteSpace(baseDirectory) || string.IsNullOrWhiteSpace(relativePath))
            {
                return false;
            }

            if (baseDirectory.IndexOf('\0') >= 0 || relativePath.IndexOf('\0') >= 0)
            {
                return false;
            }

            if (baseDirectory.IndexOfAny(InvalidPathChars) >= 0 || relativePath.IndexOfAny(InvalidPathChars) >= 0)
            {
                return false;
            }

            string trimmedRel = relativePath.Trim();
            if (trimmedRel.Length == 0 || trimmedRel.IndexOf(':') >= 0)
            {
                return false;
            }

            // Reject UNC or rooted paths in relativePath
            if (trimmedRel.StartsWith("\\", StringComparison.Ordinal) ||
                trimmedRel.StartsWith("/", StringComparison.Ordinal) ||
                Path.IsPathRooted(trimmedRel))
            {
                return false;
            }

            try
            {
                string normalizedBase = Path.GetFullPath(baseDirectory)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                if (normalizedBase.Length == 0)
                {
                    return false;
                }

                string requiredPrefix = normalizedBase + Path.DirectorySeparatorChar;
                string normalizedRel = trimmedRel.Replace('/', Path.DirectorySeparatorChar)
                    .Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);

                string candidate = Path.GetFullPath(Path.Combine(normalizedBase, normalizedRel));
                if (!candidate.StartsWith(requiredPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                fullPath = candidate;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string ExtractBaseDirectory(string basePartOrDir)
        {
            if (string.IsNullOrWhiteSpace(basePartOrDir))
            {
                return string.Empty;
            }

            string raw = UnescapePercentEncodingSafe(basePartOrDir.Trim());
            if (string.IsNullOrWhiteSpace(raw) || raw.IndexOf('\0') >= 0 || raw.IndexOf(':') >= 0)
            {
                return string.Empty;
            }

            string slashPath = raw.Replace('\\', '/').TrimStart('/');
            if (slashPath.Length == 0)
            {
                return string.Empty;
            }

            bool explicitDir = slashPath.EndsWith("/", StringComparison.Ordinal);
            string normalized = NormalizeZipRelativePath(slashPath);
            if (string.IsNullOrEmpty(normalized))
            {
                return string.Empty;
            }

            if (explicitDir)
            {
                return normalized;
            }

            int lastSlash = normalized.LastIndexOf('/');
            string lastSegment = lastSlash >= 0 ? normalized.Substring(lastSlash + 1) : normalized;

            // OPC .rels part inside an "_rels" folder resolves relative to the owning part's directory
            if (lastSegment.EndsWith(".rels", StringComparison.OrdinalIgnoreCase))
            {
                string relsDir = lastSlash >= 0 ? normalized.Substring(0, lastSlash) : string.Empty;
                if (string.Equals(relsDir, "_rels", StringComparison.OrdinalIgnoreCase))
                {
                    return string.Empty;
                }

                if (relsDir.EndsWith("/_rels", StringComparison.OrdinalIgnoreCase))
                {
                    return relsDir.Substring(0, relsDir.Length - "/_rels".Length);
                }

                return relsDir;
            }

            // If last segment has a file extension (e.g. "visio/pages/page1.xml" or "rels/page1_rels.xml"), use its parent directory
            int dotIndex = lastSegment.LastIndexOf('.');
            if (dotIndex > 0 && dotIndex < lastSegment.Length - 1)
            {
                return lastSlash >= 0 ? normalized.Substring(0, lastSlash) : string.Empty;
            }

            // Otherwise basePartOrDir is already a directory path (e.g. "pages" or "visio/pages")
            return normalized;
        }

        private static string UnescapePercentEncodingSafe(string value)
        {
            if (string.IsNullOrEmpty(value) || value.IndexOf('%') < 0)
            {
                return value;
            }

            try
            {
                return Uri.UnescapeDataString(value);
            }
            catch (UriFormatException)
            {
                return UnescapePercentBytesManual(value);
            }
        }

        private static string UnescapePercentBytesManual(string value)
        {
            var bytes = new List<byte>(value.Length);
            var sb = new StringBuilder(value.Length);

            int i = 0;
            while (i < value.Length)
            {
                if (value[i] == '%' &&
                    i + 2 < value.Length &&
                    TryHexVal(value[i + 1], out int hi) &&
                    TryHexVal(value[i + 2], out int lo))
                {
                    bytes.Add((byte)((hi << 4) | lo));
                    i += 3;
                    continue;
                }

                if (bytes.Count > 0)
                {
                    sb.Append(Encoding.UTF8.GetString(bytes.ToArray()));
                    bytes.Clear();
                }

                sb.Append(value[i]);
                i++;
            }

            if (bytes.Count > 0)
            {
                sb.Append(Encoding.UTF8.GetString(bytes.ToArray()));
            }

            return sb.ToString();
        }

        private static bool TryHexVal(char c, out int val)
        {
            if (c >= '0' && c <= '9')
            {
                val = c - '0';
                return true;
            }

            if (c >= 'A' && c <= 'F')
            {
                val = c - 'A' + 10;
                return true;
            }

            if (c >= 'a' && c <= 'f')
            {
                val = c - 'a' + 10;
                return true;
            }

            val = 0;
            return false;
        }

        private static XDocument LoadXmlSafeInternal(
            Stream stream,
            bool preserveWhitespace,
            long maxChars,
            PackageLoadBudget budget,
            string sourceName)
        {
            if (stream == null)
            {
                throw new ArgumentNullException(nameof(stream));
            }

            using (XmlReader reader = CreateSafeXmlReaderInternal(
                stream,
                ignoreWhitespace: !preserveWhitespace,
                maxChars: maxChars,
                budget: budget,
                sourceName: sourceName))
            {
                LoadOptions options = preserveWhitespace ? LoadOptions.PreserveWhitespace : LoadOptions.None;
                return XDocument.Load(reader, options);
            }
        }

        private static XmlReader CreateSafeXmlReaderInternal(
            Stream stream,
            bool ignoreWhitespace,
            long maxChars,
            PackageLoadBudget budget,
            string sourceName)
        {
            if (stream == null)
            {
                throw new ArgumentNullException(nameof(stream));
            }

            if (maxChars <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxChars), "Maximum character limit must be positive.");
            }

            Stream inputStream = WrapWithBudgetIfNeeded(stream, budget, sourceName);

            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = maxChars,
                MaxCharactersFromEntities = 1024,
                IgnoreWhitespace = ignoreWhitespace,
                CloseInput = false
            };

            return XmlReader.Create(inputStream, settings);
        }

        private static Stream WrapWithBudgetIfNeeded(Stream stream, PackageLoadBudget budget, string sourceName)
        {
            if (budget == null)
            {
                return stream;
            }

            if (stream is BudgetedReadStream existing && ReferenceEquals(existing.Budget, budget))
            {
                return stream;
            }

            return new BudgetedReadStream(stream, budget, sourceName);
        }

        private static long TryGetDeclaredEntryLength(ZipArchiveEntry entry)
        {
            try
            {
                return entry.Length;
            }
            catch (InvalidOperationException)
            {
                // Length may be unavailable on non-seekable archive modes; streaming counter enforces bounds.
                return -1;
            }
        }

        private static void CopyBounded(
            Stream source,
            MemoryStream destination,
            int maxBytes,
            string sourceName,
            PackageLoadBudget budget)
        {
            byte[] buffer = new byte[Math.Min(ReadChunkBytes, Math.Max(4096, maxBytes))];
            long totalRead = 0;
            int read;

            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                budget?.ConsumeBytes(read, sourceName);
                totalRead += read;
                if (totalRead > maxBytes)
                {
                    throw new InvalidDataException(
                        string.Format(
                            CultureInfo.InvariantCulture,
                            "'{0}' decompressed payload exceeded maximum allowed size of {1} bytes.",
                            sourceName,
                            maxBytes));
                }

                destination.Write(buffer, 0, read);
            }
        }

        private sealed class BudgetedReadStream : Stream
        {
            private readonly Stream _inner;
            private readonly string _sourceName;

            public BudgetedReadStream(Stream inner, PackageLoadBudget budget, string sourceName)
            {
                _inner = inner;
                Budget = budget;
                _sourceName = sourceName;
            }

            public PackageLoadBudget Budget { get; }

            public override bool CanRead => _inner.CanRead;
            public override bool CanSeek => _inner.CanSeek;
            public override bool CanWrite => false;
            public override long Length => _inner.Length;

            public override long Position
            {
                get => _inner.Position;
                set => _inner.Position = value;
            }

            public override void Flush() => _inner.Flush();

            public override int Read(byte[] buffer, int offset, int count)
            {
                int read = _inner.Read(buffer, offset, count);
                if (read > 0)
                {
                    Budget.ConsumeBytes(read, _sourceName);
                }

                return read;
            }

            public override int ReadByte()
            {
                int value = _inner.ReadByte();
                if (value >= 0)
                {
                    Budget.ConsumeBytes(1, _sourceName);
                }

                return value;
            }

            public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
