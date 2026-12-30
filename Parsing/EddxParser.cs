using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using EddxViewer.Models;
using EddxViewer.Shared;

namespace EddxViewer.Parsing
{
    public static class EddxParser
    {
        private static readonly Regex PageEntryRegex = new Regex(
            @"^pages/page(\d+)\.xml$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal sealed class LazyPageEntry
        {
            public int Index { get; set; }
            public string Name { get; set; }
            public double Width { get; set; }
            public double Height { get; set; }
            public string PageFilePath { get; set; }
            public string PageNumberToken { get; set; }
        }

        internal sealed class EddxLazyDocument
        {
            public string FilePath { get; set; }
            public EddxDocument Metadata { get; set; }
            public Dictionary<string, EddxTheme> ThemesByName { get; } = new Dictionary<string, EddxTheme>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, string> DocRelsMap { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> ThemeMediaPaths { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public List<LazyPageEntry> Pages { get; } = new List<LazyPageEntry>();
        }

        internal static EddxLazyDocument LoadLazy(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                throw new FileNotFoundException("EDDX 파일을 찾을 수 없습니다.", filePath);

            var lazyDoc = new EddxLazyDocument
            {
                FilePath = filePath,
                Metadata = new EddxDocument { FilePath = filePath }
            };

            PackageLoadBudget existingBudget = PackageLoadBudget.Current;
            PackageLoadBudget budget = existingBudget ?? new PackageLoadBudget();
            using (existingBudget == null ? PackageLoadBudget.BeginScope(budget) : null)
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                budget.ValidateArchiveEntryCount(zip.Entries.Count);
                var entries = BuildNormalizedEntryMap(zip);

                if (entries.TryGetValue("theme.xml", out var themeEntry) ||
                    entries.TryGetValue("themes/theme1.xml", out themeEntry))
                {
                    ThemeParser.ParseThemes(themeEntry, lazyDoc.Metadata, lazyDoc.ThemesByName, lazyDoc.ThemeMediaPaths);
                }

                var docRels = ParseRels(entries, "rels/_rels.xml");
                if (docRels.Count == 0)
                    docRels = ParseRels(entries, "_rels/.rels");

                foreach (var kv in docRels)
                    lazyDoc.DocRelsMap[kv.Key] = kv.Value;

                var orderedPageTargets = ParseDocumentMetadata(entries, lazyDoc.Metadata);
                var sortedPages = FindAndSortPageEntries(entries, orderedPageTargets);
                for (int i = 0; i < sortedPages.Count; i++)
                {
                    RenderJob.Check();
                    var pe = sortedPages[i];
                    ReadLazyPageHeader(pe.Entry, i, budget, out string pageName, out double width, out double height);
                    lazyDoc.Pages.Add(new LazyPageEntry
                    {
                        Index = i,
                        Name = pageName,
                        Width = width,
                        Height = height,
                        PageFilePath = pe.Path,
                        PageNumberToken = pe.PageNumberToken
                    });
                }
            }

            if (lazyDoc.Metadata.ActivePageIndex < 0 || lazyDoc.Metadata.ActivePageIndex >= lazyDoc.Pages.Count)
                lazyDoc.Metadata.ActivePageIndex = 0;

            return lazyDoc;
        }

        private static void ReadLazyPageHeader(
            ZipArchiveEntry entry,
            int index,
            PackageLoadBudget budget,
            out string name,
            out double width,
            out double height)
        {
            const double defaultWidth = 793.701;
            const double defaultHeight = 1122.52;

            name = "Page-" + (index + 1).ToString(CultureInfo.InvariantCulture);
            width = defaultWidth;
            height = defaultHeight;

            if (entry == null)
                return;

            try
            {
                budget?.RecordEntryOpened(entry.FullName);

                using (Stream stream = entry.Open())
                using (XmlReader reader = PackageXmlHelper.CreateSafeXmlReader(stream, ignoreWhitespace: true))
                {
                    if (reader.MoveToContent() != XmlNodeType.Element)
                        return;

                    string attrName = reader.GetAttribute("Name") ?? reader.GetAttribute("NameU");
                    if (attrName != null)
                        name = attrName;

                    if (reader.IsEmptyElement)
                        return;

                    reader.Read();
                    while (!reader.EOF)
                    {
                        if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == 0)
                            break;

                        if (reader.NodeType == XmlNodeType.Element && reader.Depth == 1)
                        {
                            if (string.Equals(reader.LocalName, "PageProps", StringComparison.Ordinal))
                            {
                                var props = XNode.ReadFrom(reader) as XElement;
                                if (props != null)
                                {
                                    double w = ParseDouble(ElemV(props, "Width"), defaultWidth);
                                    double h = ParseDouble(ElemV(props, "Height"), defaultHeight);
                                    if (double.IsNaN(w) || double.IsInfinity(w) || w <= 0 || w > ShapeXmlParser.MaxPageSizeDip)
                                    {
                                        if (w > ShapeXmlParser.MaxPageSizeDip)
                                        {
                                            AppLogger.LogWarning("EddxParser.ReadLazyPageHeader", "Page width exceeded maximum DIP bound; falling back to default.");
                                        }
                                        w = defaultWidth;
                                    }
                                    if (double.IsNaN(h) || double.IsInfinity(h) || h <= 0 || h > ShapeXmlParser.MaxPageSizeDip)
                                    {
                                        if (h > ShapeXmlParser.MaxPageSizeDip)
                                        {
                                            AppLogger.LogWarning("EddxParser.ReadLazyPageHeader", "Page height exceeded maximum DIP bound; falling back to default.");
                                        }
                                        h = defaultHeight;
                                    }

                                    width = w;
                                    height = h;
                                }
                                break;
                            }

                            reader.Skip(); // Already positioned on the next sibling.
                            continue;
                        }
                        reader.Read();
                    }
                }
            }
            catch (Exception ex) when (
                !PackageLoadBudget.IsBudgetExceededException(ex) &&
                (ex is XmlException ||
                 ex is InvalidDataException ||
                 ex is IOException ||
                 ex is FormatException ||
                 ex is ArgumentException ||
                 ex is InvalidOperationException))
            {
                AppLogger.LogWarning(
                    "EddxParser.ReadLazyPageHeader",
                    "Failed reading lazy EDDX page header '" + entry.FullName + "': " + ex.Message);
            }
        }

        internal static System.Windows.Media.DrawingGroup RenderLazyPage(
            EddxLazyDocument lazyDoc,
            LazyPageEntry targetEntry,
            double pixelsPerDip = 1.0)
        {
            if (lazyDoc == null || targetEntry == null)
            {
                var empty = new System.Windows.Media.DrawingGroup();
                empty.Freeze();
                return empty;
            }

            string filePath = lazyDoc.FilePath;
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                throw new FileNotFoundException("EDDX 파일을 찾을 수 없습니다.", filePath);

            var renderDoc = new EddxDocument
            {
                FilePath = filePath,
                Version = lazyDoc.Metadata.Version,
                ActivePageIndex = lazyDoc.Metadata.ActivePageIndex,
                Watermark = lazyDoc.Metadata.Watermark,
                Theme = lazyDoc.Metadata.Theme
            };
            foreach (var kv in lazyDoc.Metadata.ThemesById)
                renderDoc.ThemesById[kv.Key] = kv.Value;

            EddxPage page;
            PackageLoadBudget existingBudget = PackageLoadBudget.Current;
            PackageLoadBudget budget = existingBudget ?? new PackageLoadBudget();
            using (existingBudget == null ? PackageLoadBudget.BeginScope(budget) : null)
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                budget.ValidateArchiveEntryCount(zip.Entries.Count);
                var entries = BuildNormalizedEntryMap(zip);

                if (!entries.TryGetValue(targetEntry.PageFilePath, out var pageZipEntry))
                    throw new InvalidDataException("EDDX 페이지 항목을 찾을 수 없습니다: '" + targetEntry.PageFilePath + "'");

                try
                {
                    var relsMap = ParseRels(entries, "rels/page" + targetEntry.PageNumberToken + "_rels.xml");
                    var xpage = LoadEntryXmlSafe(pageZipEntry, preserveWhitespace: true);
                    var referencedMediaPaths = new HashSet<string>(lazyDoc.ThemeMediaPaths, StringComparer.OrdinalIgnoreCase);

                    page = ShapeXmlParser.ParsePage(xpage.Root, targetEntry.Index, renderDoc, lazyDoc.ThemesByName, referencedMediaPaths);
                    if (page == null)
                        throw new InvalidDataException("EDDX 페이지를 읽지 못했습니다: '" + targetEntry.Name + "'");

                    foreach (var kv in lazyDoc.DocRelsMap)
                        EnsureMediaLoaded(kv.Value, entries, renderDoc.DocumentMediaByPath);

                    BindPageRelationships(page, relsMap, lazyDoc.DocRelsMap, entries, renderDoc.DocumentMediaByPath);

                    foreach (string mediaPath in referencedMediaPaths)
                        EnsureMediaLoaded(mediaPath, entries, renderDoc.DocumentMediaByPath);
                }
                catch (Exception ex) when (
                    !PackageLoadBudget.IsBudgetExceededException(ex) &&
                    (ex is XmlException ||
                     ex is InvalidDataException ||
                     ex is IOException ||
                     ex is FormatException ||
                     ex is ArgumentException ||
                     ex is InvalidOperationException))
                {
                    throw new InvalidDataException(
                        "EDDX 페이지를 읽지 못했습니다: '" + targetEntry.Name + "'",
                        ex);
                }
            }

            return EddxViewer.Rendering.WpfDiagramRenderer.RenderPage(page, pixelsPerDip);
        }

        public static EddxDocument Load(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                throw new FileNotFoundException("EDDX 파일을 찾을 수 없습니다.", filePath);

            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                return Load(fs, filePath);
            }
        }

        internal static EddxDocument Load(Stream stream, string filePath = null)
        {
            if (stream == null)
                throw new ArgumentNullException(nameof(stream));

            var document = new EddxDocument { FilePath = filePath };

            PackageLoadBudget existingBudget = PackageLoadBudget.Current;
            PackageLoadBudget budget = existingBudget ?? new PackageLoadBudget();
            using (existingBudget == null ? PackageLoadBudget.BeginScope(budget) : null)
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
            {
                budget.ValidateArchiveEntryCount(zip.Entries.Count);
                var entries = BuildNormalizedEntryMap(zip);
                var referencedMediaPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // 1. Parse theme.xml (modern & legacy)
                var themesByName = new Dictionary<string, EddxTheme>(StringComparer.OrdinalIgnoreCase);
                if (entries.TryGetValue("theme.xml", out var themeEntry) ||
                    entries.TryGetValue("themes/theme1.xml", out themeEntry))
                {
                    ThemeParser.ParseThemes(themeEntry, document, themesByName, referencedMediaPaths);
                }

                // 2. Parse document-level relationships (rels/_rels.xml or _rels/.rels)
                var docRelsMap = ParseRels(entries, "rels/_rels.xml");
                if (docRelsMap.Count == 0)
                    docRelsMap = ParseRels(entries, "_rels/.rels");

                foreach (var kv in docRelsMap)
                {
                    EnsureMediaLoaded(kv.Value, entries, document.DocumentMediaByPath);
                }

                // 3. Parse document.xml (Version, ActivePageIndex, WaterMark, explicit PageList ordering)
                var orderedPageTargets = ParseDocumentMetadata(entries, document);

                // 4. Find, safely sort (64-bit / overflow-proof), and parse page XML entries
                var sortedPages = FindAndSortPageEntries(entries, orderedPageTargets);
                int pageIdx = 0;
                int failedPages = 0;
                Exception lastPageError = null;
                for (int i = 0; i < sortedPages.Count; i++)
                {
                    var pe = sortedPages[i];
                    try
                    {
                        var relsMap = ParseRels(entries, "rels/page" + pe.PageNumberToken + "_rels.xml");
                        var xpage = LoadEntryXmlSafe(pe.Entry, preserveWhitespace: true);
                        var page = ShapeXmlParser.ParsePage(xpage.Root, pageIdx, document, themesByName, referencedMediaPaths);
                        if (page == null)
                            continue;

                        BindPageRelationships(page, relsMap, docRelsMap, entries, document.DocumentMediaByPath);
                        document.Pages.Add(page);
                        pageIdx++;
                    }
                    catch (Exception ex) when (
                        !PackageLoadBudget.IsBudgetExceededException(ex) &&
                        (ex is XmlException ||
                         ex is InvalidDataException ||
                         ex is IOException ||
                         ex is FormatException ||
                         ex is ArgumentException ||
                         ex is InvalidOperationException))
                    {
                        failedPages++;
                        lastPageError = ex;
                        AppLogger.LogWarning(
                            "EddxParser.Load",
                            "Skipping malformed EDDX page '" + pe.Path + "': " + ex.Message);
                    }
                }

                if (sortedPages.Count > 0 && document.Pages.Count == 0 && failedPages > 0)
                {
                    throw new InvalidDataException(
                        "EDDX 문서의 모든 페이지를 읽지 못했습니다. 파일이 손상되었거나 지원되지 않는 형식입니다.",
                        lastPageError);
                }

                // 5. Deduplicated extraction for any package media referenced via FillFormat/@Path (PERF-05)
                foreach (string mediaPath in referencedMediaPaths)
                {
                    EnsureMediaLoaded(mediaPath, entries, document.DocumentMediaByPath);
                }
            }

            if (document.ActivePageIndex < 0 || document.ActivePageIndex >= document.Pages.Count)
                document.ActivePageIndex = 0;

            return document;
        }

        private static Dictionary<string, ZipArchiveEntry> BuildNormalizedEntryMap(ZipArchive zip)
        {
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in zip.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                    continue;

                string norm = TryNormalizeZipTarget(null, entry.FullName);
                if (!string.IsNullOrEmpty(norm))
                    entries[norm] = entry;
            }
            return entries;
        }

        private static List<string> ParseDocumentMetadata(
            Dictionary<string, ZipArchiveEntry> entries,
            EddxDocument document)
        {
            var orderedPageTargets = new List<string>();
            if (!entries.TryGetValue("document.xml", out var docEntry))
                return orderedPageTargets;

            var xdoc = LoadEntryXmlSafe(docEntry);
            var root = xdoc.Root;
            if (root == null)
                return orderedPageTargets;

            document.Version = Attr(root, "Version");
            document.ActivePageIndex = ParseInt(ElemV(root, "ActivePageIndex"), 0);

            var wmEl = root.Element("WaterMark");
            if (wmEl != null)
            {
                document.Watermark = ShapeXmlParser.ParseWatermark(wmEl, document.Theme);
            }

            // Only treat <PageList> or <Pages> with child <Page> elements as explicit order;
            // <Pages V="N"/> or <Pages>N</Pages> is merely a page count.
            var pageListEl = root.Element("PageList");
            var pagesEl = root.Element("Pages");
            XElement orderContainer = null;
            if (pageListEl != null && pageListEl.Elements("Page").Any())
                orderContainer = pageListEl;
            else if (pagesEl != null && pagesEl.Elements("Page").Any())
                orderContainer = pagesEl;

            if (orderContainer != null)
            {
                foreach (var pRef in orderContainer.Elements("Page"))
                {
                    string target = Attr(pRef, "File") ?? Attr(pRef, "Target") ?? Attr(pRef, "Path");
                    string norm = NormalizeOrderedPageTarget(target);
                    if (!string.IsNullOrEmpty(norm))
                        orderedPageTargets.Add(norm);
                }
            }

            return orderedPageTargets;
        }

        private static string NormalizeOrderedPageTarget(string target)
        {
            if (string.IsNullOrWhiteSpace(target))
                return null;

            string rootRel = TryNormalizeZipTarget(null, target);
            if (string.IsNullOrEmpty(rootRel))
                return null;

            if (rootRel.StartsWith("pages/", StringComparison.OrdinalIgnoreCase))
                return rootRel;

            return TryNormalizeZipTarget("pages", rootRel);
        }

        private readonly struct PageEntryCandidate
        {
            public readonly string Path;
            public readonly ZipArchiveEntry Entry;
            public readonly string PageNumberToken;
            public readonly long PageNumber;

            public PageEntryCandidate(string path, ZipArchiveEntry entry, string pageNumberToken, long pageNumber)
            {
                Path = path;
                Entry = entry;
                PageNumberToken = pageNumberToken;
                PageNumber = pageNumber;
            }
        }

        private static List<PageEntryCandidate> FindAndSortPageEntries(
            Dictionary<string, ZipArchiveEntry> entries,
            List<string> orderedPageTargets)
        {
            var candidates = new List<PageEntryCandidate>();
            foreach (var kv in entries)
            {
                var match = PageEntryRegex.Match(kv.Key);
                if (!match.Success)
                    continue;

                string numToken = match.Groups[1].Value;
                long pageNum = long.TryParse(numToken, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed)
                    ? parsed
                    : long.MaxValue;

                candidates.Add(new PageEntryCandidate(kv.Key, kv.Value, numToken, pageNum));
            }

            if (orderedPageTargets.Count == 0)
            {
                return candidates
                    .OrderBy(x => x.PageNumber)
                    .ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int r = 0; r < orderedPageTargets.Count; r++)
            {
                if (!rank.ContainsKey(orderedPageTargets[r]))
                    rank[orderedPageTargets[r]] = r;
            }

            return candidates
                .OrderBy(x => rank.ContainsKey(x.Path) ? 0 : 1)
                .ThenBy(x => rank.TryGetValue(x.Path, out int ord) ? ord : 0)
                .ThenBy(x => x.PageNumber)
                .ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static Dictionary<string, string> ParseRels(
            Dictionary<string, ZipArchiveEntry> entries,
            string relsPath)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!entries.TryGetValue(relsPath, out var relsEntry) || relsEntry.Length == 0)
                return map;

            try
            {
                var xdoc = LoadEntryXmlSafe(relsEntry);
                if (xdoc.Root == null)
                    return map;

                foreach (var rel in xdoc.Root.Elements())
                {
                    if (rel.Name.LocalName != "Relationship")
                        continue;

                    string id = Attr(rel, "Id");
                    string target = Attr(rel, "Target");
                    if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(target))
                        continue;

                    string normalized = TryNormalizeZipTarget(relsPath, target);
                    if (!string.IsNullOrEmpty(normalized) &&
                        !entries.ContainsKey(normalized) &&
                        !target.StartsWith(".", StringComparison.Ordinal))
                    {
                        string rootRelative = TryNormalizeZipTarget(null, target);
                        if (!string.IsNullOrEmpty(rootRelative) && entries.ContainsKey(rootRelative))
                            normalized = rootRelative;
                    }

                    if (!string.IsNullOrEmpty(normalized))
                        map[id] = normalized;
                }
            }
            catch (Exception ex) when (
                !PackageLoadBudget.IsBudgetExceededException(ex) &&
                (ex is XmlException || ex is InvalidDataException || ex is IOException || ex is FormatException))
            {
                AppLogger.LogWarning("EddxParser.ParseRels", "Ignoring malformed relationships part '" + relsPath + "': " + ex.Message);
            }

            return map;
        }

        private static void BindPageRelationships(
            EddxPage page,
            Dictionary<string, string> relsMap,
            Dictionary<string, string> docRelsMap,
            Dictionary<string, ZipArchiveEntry> entries,
            Dictionary<string, byte[]> documentMediaByPath)
        {
            foreach (var kv in relsMap)
            {
                if (TryGetOrLoadMediaBytes(kv.Value, entries, documentMediaByPath, out byte[] bytes))
                {
                    page.MediaByRelId[kv.Key] = bytes;
                    page.RelIdToMediaKey[kv.Key] = kv.Value;
                }
            }

            foreach (var kv in docRelsMap)
            {
                if (page.MediaByRelId.ContainsKey(kv.Key))
                    continue;
                if (documentMediaByPath.TryGetValue(kv.Value, out byte[] bytes))
                {
                    page.MediaByRelId[kv.Key] = bytes;
                    page.RelIdToMediaKey[kv.Key] = kv.Value;
                }
            }
        }

        private static void EnsureMediaLoaded(
            string normalizedPath,
            Dictionary<string, ZipArchiveEntry> entries,
            Dictionary<string, byte[]> documentMediaByPath)
        {
            TryGetOrLoadMediaBytes(normalizedPath, entries, documentMediaByPath, out _);
        }

        private static bool TryGetOrLoadMediaBytes(
            string normalizedPath,
            Dictionary<string, ZipArchiveEntry> entries,
            Dictionary<string, byte[]> documentMediaByPath,
            out byte[] bytes)
        {
            bytes = null;
            if (string.IsNullOrEmpty(normalizedPath) || documentMediaByPath == null)
                return false;

            if (documentMediaByPath.TryGetValue(normalizedPath, out bytes))
                return bytes != null;

            if (entries == null || !entries.TryGetValue(normalizedPath, out var mediaEntry))
                return false;

            try
            {
                RenderJob.Check();
                bytes = PackageXmlHelper.ReadBytesBounded(mediaEntry);
                documentMediaByPath[normalizedPath] = bytes;
                return true;
            }
            catch (Exception ex) when (
                !PackageLoadBudget.IsBudgetExceededException(ex) &&
                (ex is InvalidDataException || ex is IOException))
            {
                AppLogger.LogWarning(
                    "EddxParser.TryGetOrLoadMediaBytes",
                    "Skipping unreadable media entry '" + normalizedPath + "': " + ex.Message);
                documentMediaByPath[normalizedPath] = null;
                bytes = null;
                return false;
            }
        }

        internal static XDocument LoadEntryXmlSafe(ZipArchiveEntry entry, bool preserveWhitespace = false)
        {
            return PackageXmlHelper.LoadEntryXmlSafe(entry, preserveWhitespace);
        }

        internal static string TryNormalizeZipTarget(string basePartOrDir, string target)
        {
            if (string.IsNullOrWhiteSpace(target))
                return null;

            try
            {
                return string.IsNullOrEmpty(basePartOrDir)
                    ? PackageXmlHelper.NormalizeZipRelativePath(target)
                    : PackageXmlHelper.NormalizeZipPath(basePartOrDir, target);
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException || ex is UriFormatException)
            {
                AppLogger.LogWarning("EddxParser.TryNormalizeZipTarget", "Rejected invalid package path '" + target + "': " + ex.Message);
                return null;
            }
        }

        internal static string NormalizeTexturePackagePath(string rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                return null;

            string trimmed = rawPath.Trim();
            if (trimmed.StartsWith("../", StringComparison.Ordinal) ||
                trimmed.StartsWith("..\\", StringComparison.Ordinal) ||
                trimmed.StartsWith("./", StringComparison.Ordinal) ||
                trimmed.StartsWith(".\\", StringComparison.Ordinal))
            {
                return TryNormalizeZipTarget("pages", trimmed);
            }

            return TryNormalizeZipTarget(null, trimmed);
        }

        internal static string Attr(XElement el, string name) => el?.Attribute(name)?.Value;

        internal static string ElemV(XElement parent, string childName)
        {
            var child = parent?.Element(childName);
            if (child == null)
                return null;

            string v = child.Attribute("V")?.Value;
            if (!string.IsNullOrWhiteSpace(v))
                return v;

            string val = child.Attribute("Value")?.Value;
            if (!string.IsNullOrWhiteSpace(val))
                return val;

            if (!child.HasElements)
            {
                string txt = child.Value?.Trim();
                if (!string.IsNullOrEmpty(txt))
                    return txt;
            }

            return null;
        }

        internal static double SanitizeDouble(double value, double fallback = 0.0)
        {
            return NumberParser.SanitizeDouble(value, fallback);
        }

        internal static double ParseDouble(string text, double fallback)
        {
            double safeFallback = NumberParser.SanitizeDouble(fallback, 0.0);
            return NumberParser.ParseDouble(text, safeFallback);
        }

        internal static int ParseInt(string text, int fallback)
        {
            return NumberParser.ParseInt(text, fallback);
        }

        internal static bool ParseBool(string text, bool fallback)
        {
            if (string.IsNullOrWhiteSpace(text))
                return fallback;
            if (string.Equals(text, "1", StringComparison.Ordinal) || text.Equals("TRUE", StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(text, "0", StringComparison.Ordinal) || text.Equals("FALSE", StringComparison.OrdinalIgnoreCase))
                return false;
            return fallback;
        }
    }
}
