using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using EddxViewer.Shared;

namespace EddxViewer.Viewers.Vsdx
{
    public static class VsdxParser
    {
        internal const int MaxShapeNestingDepth = 64;
        internal const double MaxPageSizeInches = 1e4;

        // Standard Visio 24-color default palette
        private static readonly string[] DefaultVisioColors =
        {
            "#000000", "#FFFFFF", "#FF0000", "#00FF00", "#0000FF", "#FFFF00", "#FF00FF", "#00FFFF",
            "#800000", "#008000", "#000080", "#808000", "#800080", "#008080", "#C0C0C0", "#808080",
            "#9999FF", "#993366", "#FFFFCC", "#CCFFFF", "#660066", "#FF8080", "#0066CC", "#CCCCFF"
        };

        internal sealed class LazyPageEntry
        {
            public VsdxPage Metadata { get; set; }
            public string PageFilePath { get; set; }
        }

        internal sealed class MasterIndexEntry
        {
            public string Id { get; set; }
            public string Name { get; set; }
            public string MasterFilePath { get; set; }
        }

        internal sealed class VsdxLazyDocument
        {
            public VsdxDocument Metadata { get; set; }
            public string ActivePageId { get; set; }
            public List<LazyPageEntry> AllPages { get; } = new List<LazyPageEntry>();
            public Dictionary<string, LazyPageEntry> PagesById { get; } = new Dictionary<string, LazyPageEntry>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, MasterIndexEntry> MastersById { get; } = new Dictionary<string, MasterIndexEntry>(StringComparer.OrdinalIgnoreCase);
        }

        public static VsdxDocument Load(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                throw new FileNotFoundException("VSDX 파일을 찾을 수 없습니다.", filePath);

            var doc = CreateDocumentWithDefaultColors(filePath);

            PackageLoadBudget existingBudget = PackageLoadBudget.Current;
            PackageLoadBudget budget = existingBudget ?? new PackageLoadBudget();
            using (existingBudget == null ? PackageLoadBudget.BeginScope(budget) : null)
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                var entries = BuildZipEntryMap(zip, budget);
                LoadDocumentMetadataAndThemes(entries, doc, out string docPath, out var docRels);

                var sharedMediaCache = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

                // Parse Pages first so we know which Masters are actually referenced
                var pageEntries = ParsePageMetadataEntries(entries, docPath, docRels);
                int failedPages = 0;
                Exception lastPageError = null;
                foreach (var pageEntry in pageEntries)
                {
                    var page = ClonePageMetadata(pageEntry.Metadata);
                    try
                    {
                        LoadSinglePageContent(entries, pageEntry.PageFilePath, page, sharedMediaCache);
                        doc.Pages.Add(page);
                        if (!string.IsNullOrEmpty(page.Id))
                            doc.PagesById[page.Id] = page;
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
                            "VsdxParser.ParsePages",
                            "Skipping malformed VSDX page '" + page.Name + "' (ID=" + page.Id + "): " + ex.Message);
                    }
                }

                if (pageEntries.Count > 0 && doc.Pages.Count == 0 && failedPages > 0)
                {
                    throw new InvalidDataException(
                        "VSDX 문서의 모든 페이지를 읽지 못했습니다. 파일이 손상되었거나 지원되지 않는 형식입니다.",
                        lastPageError);
                }

                SelectDefaultThemeFromPages(doc, doc.Pages);

                // Parse only referenced Masters (with transitive closure) to avoid decoding unused stencil XML/media
                var referencedMasterIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var page in doc.Pages)
                    CollectReferencedMasterIds(page.Shapes, referencedMasterIds);

                if (referencedMasterIds.Count > 0)
                {
                    var masterIndex = ParseMasterIndex(entries, docPath, docRels);
                    ParseReferencedMasters(entries, masterIndex, doc, referencedMasterIds, sharedMediaCache);
                }
            }

            return doc;
        }

        internal static VsdxLazyDocument LoadLazy(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                throw new FileNotFoundException("VSDX 파일을 찾을 수 없습니다.", filePath);

            var lazyDoc = new VsdxLazyDocument
            {
                Metadata = CreateDocumentWithDefaultColors(filePath)
            };

            PackageLoadBudget existingBudget = PackageLoadBudget.Current;
            PackageLoadBudget budget = existingBudget ?? new PackageLoadBudget();
            using (existingBudget == null ? PackageLoadBudget.BeginScope(budget) : null)
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                var entries = BuildZipEntryMap(zip, budget);
                LoadDocumentMetadataAndThemes(entries, lazyDoc.Metadata, out string docPath, out var docRels);

                var pageEntries = ParsePageMetadataEntries(entries, docPath, docRels);
                var metadataPages = new List<VsdxPage>(pageEntries.Count);
                foreach (var entry in pageEntries)
                {
                    lazyDoc.AllPages.Add(entry);
                    metadataPages.Add(entry.Metadata);
                    if (!string.IsNullOrEmpty(entry.Metadata.Id))
                        lazyDoc.PagesById[entry.Metadata.Id] = entry;
                }

                SelectDefaultThemeFromPages(lazyDoc.Metadata, metadataPages);
                string windows = ResolveRelTarget(docPath, FindTargetByType(docRels, "/windows")) ?? "visio/windows.xml";
                if (entries.TryGetValue(windows, out var windowEntry))
                {
                    try
                    {
                        var drawing = LoadXml(windowEntry, preserveWhitespace: false).Descendants()
                            .FirstOrDefault(x => x.Name.LocalName == "Window" && Attr(x, "WindowType") == "Drawing");
                        if (drawing != null)
                            lazyDoc.ActivePageId = Attr(drawing, "Page");
                    }
                    catch (XmlException ex)
                    {
                        AppLogger.LogWarning("VsdxParser.Windows", ex.Message);
                    }
                }

                var masterIndex = ParseMasterIndex(entries, docPath, docRels);
                foreach (var kv in masterIndex)
                    lazyDoc.MastersById[kv.Key] = kv.Value;
            }

            return lazyDoc;
        }

        internal static System.Windows.Media.DrawingGroup RenderLazyPage(
            VsdxLazyDocument lazyDoc,
            LazyPageEntry targetEntry,
            double pixelsPerDip = 1.0)
        {
            if (lazyDoc == null || targetEntry == null)
            {
                var empty = new System.Windows.Media.DrawingGroup();
                empty.Freeze();
                return empty;
            }

            string filePath = lazyDoc.Metadata.FilePath;
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                throw new FileNotFoundException("VSDX 파일을 찾을 수 없습니다.", filePath);

            var renderDoc = new VsdxDocument(lazyDoc.Metadata);
            VsdxPage targetPage = null;

            PackageLoadBudget existingBudget = PackageLoadBudget.Current;
            PackageLoadBudget budget = existingBudget ?? new PackageLoadBudget();
            using (existingBudget == null ? PackageLoadBudget.BeginScope(budget) : null)
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                var entries = BuildZipEntryMap(zip, budget);
                var sharedMediaCache = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

                // Collect target page + its BackPage chain only (with cycle guard)
                var pageChainEntries = new List<LazyPageEntry>();
                var visitedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                LazyPageEntry current = targetEntry;
                while (current != null)
                {
                    if (!string.IsNullOrEmpty(current.Metadata.Id) && !visitedIds.Add(current.Metadata.Id))
                        break;

                    pageChainEntries.Add(current);
                    string backId = current.Metadata.BackPageId;
                    if (string.IsNullOrEmpty(backId) || !lazyDoc.PagesById.TryGetValue(backId, out var backEntry))
                        break;

                    current = backEntry;
                }

                for (int i = 0; i < pageChainEntries.Count; i++)
                {
                    LazyPageEntry entry = pageChainEntries[i];
                    VsdxPage page = ClonePageMetadata(entry.Metadata);
                    bool isTarget = i == 0;
                    try
                    {
                        LoadSinglePageContent(entries, entry.PageFilePath, page, sharedMediaCache);
                        renderDoc.Pages.Add(page);
                        if (!string.IsNullOrEmpty(page.Id))
                            renderDoc.PagesById[page.Id] = page;
                        if (isTarget)
                            targetPage = page;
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
                        if (isTarget)
                        {
                            throw new InvalidDataException(
                                "VSDX 페이지를 읽지 못했습니다: '" + page.Name + "'",
                                ex);
                        }

                        AppLogger.LogWarning(
                            "VsdxParser.RenderLazyPage",
                            "Skipping malformed background VSDX page '" + page.Name + "' (ID=" + page.Id + "): " + ex.Message);
                    }
                }

                if (targetPage != null)
                {
                    var referencedMasterIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var p in renderDoc.Pages)
                        CollectReferencedMasterIds(p.Shapes, referencedMasterIds);

                    if (referencedMasterIds.Count > 0 && lazyDoc.MastersById.Count > 0)
                    {
                        ParseReferencedMasters(entries, lazyDoc.MastersById, renderDoc, referencedMasterIds, sharedMediaCache);
                    }
                }
            }

            try
            {
                return VsdxWpfRenderer.RenderPage(renderDoc, targetPage, pixelsPerDip);
            }
            finally
            {
                // Ensure static master geometry cache does not pin temporary VsdxShape instances after page render.
                VsdxGeometryBuilder.ClearCache();
            }
        }

        private static VsdxDocument CreateDocumentWithDefaultColors(string filePath)
        {
            var doc = new VsdxDocument { FilePath = filePath };
            for (int i = 0; i < DefaultVisioColors.Length; i++)
                doc.ColorTable[i] = DefaultVisioColors[i];
            return doc;
        }

        private static Dictionary<string, ZipArchiveEntry> BuildZipEntryMap(ZipArchive zip, PackageLoadBudget budget)
        {
            budget.ValidateArchiveEntryCount(zip.Entries.Count);
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in zip.Entries)
            {
                if (!string.IsNullOrEmpty(entry.Name))
                {
                    string norm = PackageXmlHelper.NormalizeZipRelativePath(entry.FullName);
                    if (!string.IsNullOrEmpty(norm))
                        entries[norm] = entry;
                }
            }
            return entries;
        }

        private static void LoadDocumentMetadataAndThemes(
            Dictionary<string, ZipArchiveEntry> entries,
            VsdxDocument doc,
            out string docPath,
            out Dictionary<string, RelInfo> docRels)
        {
            // 1. Root rels -> locate document.xml
            var rootRels = ParseRels(entries, "_rels/.rels");
            string docRel = FindTargetByType(rootRels, "/document");
            docPath = (!string.IsNullOrWhiteSpace(docRel)
                ? PackageXmlHelper.NormalizeZipPath(string.Empty, docRel)
                : null) ?? "visio/document.xml";

            // 2. Parse visio/document.xml (Colors, FaceNames, StyleSheets)
            docRels = ParseRels(entries, GetRelsPath(docPath));
            if (entries.TryGetValue(docPath, out var docEntry))
            {
                ParseDocumentXml(LoadXml(docEntry, preserveWhitespace: false).Root, doc);
            }

            // 3. Parse ALL Themes present (e.g. theme1.xml, theme2.xml) so each page matches its ThemeIndex/EffectSchemeIndex
            var themePaths = new List<string>();
            var seenThemePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rel in docRels.Values)
            {
                if (rel.Type.EndsWith("/theme", StringComparison.OrdinalIgnoreCase))
                {
                    string tp = ResolveRelTarget(docPath, rel.Target);
                    if (!string.IsNullOrEmpty(tp) && entries.ContainsKey(tp) && seenThemePaths.Add(tp))
                        themePaths.Add(tp);
                }
            }
            if (themePaths.Count == 0)
            {
                foreach (var k in entries.Keys)
                {
                    if (k.StartsWith("visio/theme/theme", StringComparison.OrdinalIgnoreCase) &&
                        k.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) &&
                        seenThemePaths.Add(k))
                    {
                        themePaths.Add(k);
                    }
                }
            }
            foreach (var tp in themePaths)
            {
                if (entries.TryGetValue(tp, out var themeEntry))
                {
                    try
                    {
                        var theme = ParseThemeXml(LoadXml(themeEntry, preserveWhitespace: false).Root, doc);
                        if (theme != null)
                            doc.Themes.Add(theme);
                    }
                    catch (Exception ex) when (
                        !PackageLoadBudget.IsBudgetExceededException(ex) &&
                        (ex is XmlException || ex is InvalidDataException || ex is IOException || ex is FormatException))
                    {
                        AppLogger.LogWarning("VsdxParser.Load", "Ignoring malformed VSDX theme '" + tp + "': " + ex.Message);
                    }
                }
            }
        }

        private static void SelectDefaultThemeFromPages(VsdxDocument doc, List<VsdxPage> pages)
        {
            if (doc.Themes.Count == 0)
                return;

            VsdxPage firstPage = null;
            for (int i = 0; i < pages.Count; i++)
            {
                if (!pages[i].IsBackground)
                {
                    firstPage = pages[i];
                    break;
                }
            }
            if (firstPage == null && pages.Count > 0)
                firstPage = pages[0];

            doc.DefaultTheme = VsdxStyleResolver.SelectBestThemeForPage(doc.Themes, firstPage) ?? doc.Themes[0];
        }

        private static VsdxPage ClonePageMetadata(VsdxPage src)
        {
            var copy = new VsdxPage
            {
                Id = src.Id,
                Name = src.Name,
                IsBackground = src.IsBackground,
                BackPageId = src.BackPageId,
                WidthInches = src.WidthInches,
                HeightInches = src.HeightInches,
                DrawingScaleFactor = src.DrawingScaleFactor,
                ThemeIndex = src.ThemeIndex,
                ColorSchemeIndex = src.ColorSchemeIndex,
                EffectSchemeIndex = src.EffectSchemeIndex,
                VariationColorIndex = src.VariationColorIndex,
                VariationStyleIndex = src.VariationStyleIndex
            };

            foreach (var kv in src.LayerVisibility)
                copy.LayerVisibility[kv.Key] = kv.Value;

            return copy;
        }

        internal static string NormalizeLineSeparators(string text)
        {
            if (string.IsNullOrEmpty(text))
                return text;

            bool needsNormalize = false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '\r' || ch == '\u2028' || ch == '\u2029')
                {
                    needsNormalize = true;
                    break;
                }
            }

            if (!needsNormalize)
                return text;

            return text
                .Replace("\r\n", "\n")
                .Replace('\r', '\n')
                .Replace('\u2028', '\n')
                .Replace('\u2029', '\n');
        }

        private static void ParseDocumentXml(XElement root, VsdxDocument doc)
        {
            if (root == null) return;

            var colorsEl = ElementLocal(root, "Colors");
            if (colorsEl != null)
            {
                foreach (var cEl in ElementsLocal(colorsEl, "ColorEntry"))
                {
                    int ix = ParseInt(Attr(cEl, "IX"), -1);
                    string rgb = Attr(cEl, "RGB");
                    if (ix >= 0 && !string.IsNullOrWhiteSpace(rgb))
                        doc.ColorTable[ix] = rgb.Trim();
                }
            }

            var facesEl = ElementLocal(root, "FaceNames");
            if (facesEl != null)
            {
                foreach (var fEl in ElementsLocal(facesEl, "FaceName"))
                {
                    int id = ParseInt(Attr(fEl, "ID"), -1);
                    string nameU = Attr(fEl, "NameU");
                    string name = Attr(fEl, "Name");
                    string effective = !string.IsNullOrWhiteSpace(nameU) ? nameU : name;
                    if (!string.IsNullOrWhiteSpace(nameU))
                        doc.DocumentFaceNames.Add(nameU.Trim());
                    if (!string.IsNullOrWhiteSpace(name))
                        doc.DocumentFaceNames.Add(name.Trim());
                    if (id >= 0 && !string.IsNullOrWhiteSpace(effective))
                        doc.FaceNames[id] = effective;
                }
            }

            var stylesEl = ElementLocal(root, "StyleSheets");
            if (stylesEl != null)
            {
                foreach (var sEl in ElementsLocal(stylesEl, "StyleSheet"))
                {
                    var ss = new VsdxStyleSheet
                    {
                        Id = Attr(sEl, "ID") ?? string.Empty,
                        Name = Attr(sEl, "Name") ?? Attr(sEl, "NameU") ?? string.Empty,
                        LineStyle = Attr(sEl, "LineStyle"),
                        FillStyle = Attr(sEl, "FillStyle"),
                        TextStyle = Attr(sEl, "TextStyle")
                    };

                    ParseCellsAndTextSections(sEl, ss.Cells, ss.CharRows, ss.ParaRows, fillGradientStops: ss.FillGradientStops);
                    if (!string.IsNullOrEmpty(ss.Id))
                        doc.StyleSheets[ss.Id] = ss;
                }
            }
        }

        private static VsdxTheme ParseThemeXml(XElement root, VsdxDocument doc)
        {
            if (root == null) return null;
            var theme = new VsdxTheme();

            var themeSchemeEl = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "themeScheme");
            if (themeSchemeEl != null)
            {
                var sid = themeSchemeEl.Descendants().FirstOrDefault(e => e.Name.LocalName == "schemeID");
                int ev = ParseInt(Attr(sid, "schemeEnum"), -1);
                if (ev >= 0) theme.ThemeSchemeEnum = ev;
            }

            var fmtSchemeExEl = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "fmtSchemeEx");
            if (fmtSchemeExEl != null)
            {
                var sid = fmtSchemeExEl.Descendants().FirstOrDefault(e => e.Name.LocalName == "schemeID");
                int ev = ParseInt(Attr(sid, "schemeEnum"), -1);
                if (ev >= 0) theme.EffectSchemeEnum = ev;
            }

            var clrScheme = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "clrScheme");
            if (clrScheme != null)
            {
                var clrSid = clrScheme.Descendants().FirstOrDefault(e => e.Name.LocalName == "schemeID");
                int cev = ParseInt(Attr(clrSid, "schemeEnum"), -1);
                if (cev >= 0) theme.ColorSchemeEnum = cev;

                foreach (var child in clrScheme.Elements())
                {
                    string key = child.Name.LocalName;
                    var srgb = ElementLocal(child, "srgbClr");
                    var sys = ElementLocal(child, "sysClr");
                    string val = srgb != null ? Attr(srgb, "val") : (sys != null ? Attr(sys, "lastClr") : null);
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        theme.Colors[key] = "#" + val.TrimStart('#');
                    }
                }
            }

            // Parse all Visio Theme Variation Color Schemes (varColor1..varColor7 -> QuickStyle index 100..106)
            foreach (var varScheme in root.Descendants().Where(e => e.Name.LocalName == "variationClrScheme"))
            {
                var schemeMap = new Dictionary<int, string>();
                bool isMonotone = ParseBool(Attr(varScheme, "monotone"), false);
                for (int vi = 1; vi <= 7; vi++)
                {
                    string n1 = "varColor" + vi.ToString(CultureInfo.InvariantCulture);
                    string n2 = "varClr" + vi.ToString(CultureInfo.InvariantCulture);
                    var vcEl = varScheme.Elements().FirstOrDefault(e =>
                        e.Name.LocalName == n1 || e.Name.LocalName == n2);
                    if (vcEl == null) continue;
                    var srgb = ElementLocal(vcEl, "srgbClr");
                    var sys = ElementLocal(vcEl, "sysClr");
                    var schemeClr = ElementLocal(vcEl, "schemeClr");
                    string val = srgb != null ? Attr(srgb, "val")
                        : (sys != null ? Attr(sys, "lastClr") : null);
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        string hex = "#" + val.TrimStart('#');
                        schemeMap[99 + vi] = hex;
                        schemeMap[199 + vi] = hex;
                    }
                    else if (schemeClr != null)
                    {
                        string scVal = Attr(schemeClr, "val");
                        if (!string.IsNullOrWhiteSpace(scVal) && theme.Colors.TryGetValue(scVal, out var mappedHex))
                        {
                            schemeMap[99 + vi] = mappedHex;
                            schemeMap[199 + vi] = mappedHex;
                        }
                    }
                }
                if (isMonotone && schemeMap.TryGetValue(100, out var monoHex))
                {
                    schemeMap[101] = monoHex;
                    schemeMap[102] = monoHex;
                    schemeMap[103] = monoHex;
                }
                theme.VariationColorSchemes.Add(schemeMap);
            }
            if (theme.VariationColorSchemes.Count > 0)
            {
                foreach (var kv in theme.VariationColorSchemes[0])
                    theme.VariationColors[kv.Key] = kv.Value;
            }

            // Parse main fmtScheme fillStyleLst / lnStyleLst (shape style matrix 1..6)
            var themeElements = ElementLocal(root, "themeElements") ?? root;
            var fmtScheme = ElementLocal(themeElements, "fmtScheme");
            string fmtSchemeName = fmtScheme != null ? Attr(fmtScheme, "name") : null;
            theme.IsNoneEffectScheme = theme.EffectSchemeEnum == 0 ||
                string.Equals(fmtSchemeName, "None", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fmtSchemeName, "없음", StringComparison.OrdinalIgnoreCase);
            if (fmtScheme != null)
            {
                var fillStyleLst = ElementLocal(fmtScheme, "fillStyleLst");
                if (fillStyleLst != null)
                {
                    foreach (var fillEl in fillStyleLst.Elements())
                    {
                        theme.FillStyles.Add(ParseThemeColorSpec(fillEl));
                    }
                }

                var lnStyleLst = ElementLocal(fmtScheme, "lnStyleLst");
                if (lnStyleLst != null)
                {
                    foreach (var lnEl in lnStyleLst.Elements())
                    {
                        theme.LineStyles.Add(ParseThemeColorSpec(lnEl));
                    }
                }

                var effectStyleLst = ElementLocal(fmtScheme, "effectStyleLst");
                if (effectStyleLst != null)
                {
                    foreach (var esEl in ElementsLocal(effectStyleLst, "effectStyle"))
                    {
                        theme.EffectShadows.Add(ParseThemeOuterShadowSpec(esEl));
                    }
                }
            }

            var connectorExtensions = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "fmtConnectorSchemeLineStyles");
            if (connectorExtensions != null)
            {
                foreach (var line in ElementsLocal(connectorExtensions, "lineStyle"))
                {
                    var ext = ElementLocal(line, "lineEx");
                    var properties = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    if (ext != null)
                    {
                        foreach (var item in new[] { ("BeginArrow", "start"), ("EndArrow", "end"),
                            ("BeginArrowSize", "startSize"), ("EndArrowSize", "endSize"), ("LinePattern", "pattern") })
                        {
                            int value = ParseInt(Attr(ext, item.Item2), -1);
                            if (value >= 0 && value <= 255)
                                properties[item.Item1] = value;
                        }
                    }
                    theme.ConnectorExtensions.Add(properties);
                }
            }

            // Parse Visio connector scheme line styles (<vt:fmtConnectorScheme><a:lnStyleLst>)
            var fmtConnScheme = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "fmtConnectorScheme");
            if (fmtConnScheme != null)
            {
                var connLnStyleLst = ElementLocal(fmtConnScheme, "lnStyleLst");
                if (connLnStyleLst != null)
                {
                    foreach (var lnEl in connLnStyleLst.Elements())
                    {
                        theme.ConnectorLineStyles.Add(ParseThemeColorSpec(lnEl));
                    }
                }
            }

            // Parse Visio fontStylesGroup/fontStyles (font style matrix 1..6) and connectorFontStyles
            var fontStylesEl = root.Descendants().FirstOrDefault(e =>
                e.Name.LocalName == "fontStyles" && e.Parent?.Name.LocalName == "fontStylesGroup");
            if (fontStylesEl != null)
            {
                foreach (var fpEl in ElementsLocal(fontStylesEl, "fontProps"))
                {
                    var spec = ParseThemeColorSpec(fpEl);
                    if (spec != null && int.TryParse(Attr(fpEl, "style"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int fStyle))
                        spec.FontStyleFlags = fStyle;
                    theme.FontStyles.Add(spec);
                }
            }

            var connFontStylesEl = root.Descendants().FirstOrDefault(e =>
                e.Name.LocalName == "connectorFontStyles" && e.Parent?.Name.LocalName == "fontStylesGroup");
            if (connFontStylesEl != null)
            {
                foreach (var fpEl in ElementsLocal(connFontStylesEl, "fontProps"))
                {
                    var spec = ParseThemeColorSpec(fpEl);
                    if (spec != null && int.TryParse(Attr(fpEl, "style"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int fStyle))
                        spec.FontStyleFlags = fStyle;
                    theme.ConnectorFontStyles.Add(spec);
                }
            }

            // Parse Visio variationStyleSchemeLst (maps QuickStyle*Matrix 100..103 -> 1-based style indices)
            var varStyleLst = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "variationStyleSchemeLst");
            if (varStyleLst != null)
            {
                foreach (var schemeEl in ElementsLocal(varStyleLst, "variationStyleScheme"))
                {
                    var list = new List<VsdxVariationStyle>();
                    foreach (var vsEl in ElementsLocal(schemeEl, "varStyle"))
                    {
                        list.Add(new VsdxVariationStyle
                        {
                            FillIdx = ParseInt(Attr(vsEl, "fillIdx"), 1),
                            LineIdx = ParseInt(Attr(vsEl, "lineIdx"), 1),
                            FontIdx = ParseInt(Attr(vsEl, "fontIdx"), 1),
                            EffectIdx = ParseInt(Attr(vsEl, "effectIdx"), 1)
                        });
                    }
                    theme.VariationStyles.Add(list);
                }
            }

            ParseThemeFonts(root, doc, theme);
            return theme;
        }

        private static void ParseThemeFonts(XElement root, VsdxDocument doc, VsdxTheme theme)
        {
            var fontScheme = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "fontScheme");
            if (fontScheme == null) return;

            var minor = ElementLocal(fontScheme, "minorFont") ?? ElementLocal(fontScheme, "majorFont");
            if (minor == null) return;

            var latin = ElementLocal(minor, "latin");
            string latinFace = latin != null ? Attr(latin, "typeface") : null;
            if (!string.IsNullOrWhiteSpace(latinFace))
                theme.LatinFont = latinFace;

            var ea = ElementLocal(minor, "ea");
            string eaFace = ea != null ? Attr(ea, "typeface") : null;
            var hang = ElementsLocal(minor, "font").FirstOrDefault(f =>
                string.Equals(Attr(f, "script"), "HANG", StringComparison.OrdinalIgnoreCase));
            string hangFace = !string.IsNullOrWhiteSpace(eaFace)
                ? eaFace
                : (hang != null ? Attr(hang, "typeface") : null);

            if (!string.IsNullOrWhiteSpace(hangFace) &&
                (string.Equals(hangFace, "Gulim", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(hangFace, "굴림", StringComparison.OrdinalIgnoreCase)))
            {
                bool docHasMalgun = doc.DocumentFaceNames.Contains("Malgun Gothic") ||
                                    doc.DocumentFaceNames.Contains("맑은 고딕");
                bool docHasGulim = doc.DocumentFaceNames.Contains("Gulim") ||
                                   doc.DocumentFaceNames.Contains("굴림");
                if (docHasMalgun || !docHasGulim)
                    hangFace = "Malgun Gothic";
            }

            if (!string.IsNullOrWhiteSpace(hangFace))
                theme.HangulFont = hangFace;
        }

        private static VsdxThemeColorSpec ParseThemeColorSpec(XElement container)
        {
            if (container == null) return null;

            var gradFillEl = container.Name.LocalName == "gradFill"
                ? container
                : null;
            var gsLst = gradFillEl != null
                ? ElementLocal(gradFillEl, "gsLst")
                : ElementLocal(container, "gsLst");
            if (gsLst != null)
            {
                var gradSpec = new VsdxThemeColorSpec();
                foreach (var gsEl in ElementsLocal(gsLst, "gs"))
                {
                    double rawPos = ParseDouble(Attr(gsEl, "pos"), 0.0);
                    double pos = double.IsNaN(rawPos) || double.IsInfinity(rawPos)
                        ? 0.0
                        : Math.Max(0.0, Math.Min(1.0, rawPos / 100000.0));
                    var stopColor = ParseSingleThemeColorSpec(gsEl);
                    if (stopColor != null)
                    {
                        gradSpec.GradientStops.Add(new VsdxThemeGradientStop
                        {
                            Position = pos,
                            Color = stopColor
                        });
                    }
                }

                var linEl = gradFillEl != null
                    ? ElementLocal(gradFillEl, "lin")
                    : ElementLocal(container, "lin");
                if (linEl != null)
                {
                    double rawAng = ParseDouble(Attr(linEl, "ang"), double.NaN);
                    gradSpec.GradientAngleDeg = !double.IsNaN(rawAng) && !double.IsInfinity(rawAng)
                        ? rawAng / 60000.0
                        : 90.0;
                }
                else
                {
                    gradSpec.GradientAngleDeg = 90.0;
                }

                if (gradSpec.GradientStops.Count > 0)
                {
                    var first = gradSpec.GradientStops[0].Color;
                    gradSpec.SchemeColor = first.SchemeColor;
                    gradSpec.FixedHex = first.FixedHex;
                    gradSpec.Tint = first.Tint;
                    gradSpec.Shade = first.Shade;
                    gradSpec.LumMod = first.LumMod;
                    gradSpec.LumOff = first.LumOff;
                    gradSpec.SatMod = first.SatMod;
                    return gradSpec;
                }
            }

            return ParseSingleThemeColorSpec(container);
        }

        private static VsdxThemeColorSpec ParseSingleThemeColorSpec(XElement container)
        {
            if (container == null) return null;
            var colorNode = container.Descendants().FirstOrDefault(e =>
                e.Name.LocalName == "schemeClr" || e.Name.LocalName == "srgbClr" || e.Name.LocalName == "sysClr");
            if (colorNode == null) return null;

            var spec = new VsdxThemeColorSpec();
            if (colorNode.Name.LocalName == "schemeClr")
            {
                spec.SchemeColor = Attr(colorNode, "val");
            }
            else if (colorNode.Name.LocalName == "srgbClr")
            {
                string val = Attr(colorNode, "val");
                if (!string.IsNullOrWhiteSpace(val))
                    spec.FixedHex = "#" + val.TrimStart('#');
            }
            else if (colorNode.Name.LocalName == "sysClr")
            {
                string val = Attr(colorNode, "lastClr");
                if (!string.IsNullOrWhiteSpace(val))
                    spec.FixedHex = "#" + val.TrimStart('#');
            }

            foreach (var mod in colorNode.Elements())
            {
                double raw = ParseDouble(Attr(mod, "val"), double.NaN);
                if (double.IsNaN(raw)) continue;
                double frac = raw / 100000.0;
                switch (mod.Name.LocalName)
                {
                    case "tint": spec.Tint = frac; break;
                    case "shade": spec.Shade = frac; break;
                    case "lumMod": spec.LumMod = frac; break;
                    case "lumOff": spec.LumOff = frac; break;
                    case "satMod": spec.SatMod = frac; break;
                }
            }

            return spec;
        }

        private static VsdxThemeShadowSpec ParseThemeOuterShadowSpec(XElement effectStyleEl)
        {
            var effectLst = ElementLocal(effectStyleEl, "effectLst");
            var outerShdw = effectLst != null ? ElementLocal(effectLst, "outerShdw") : null;
            if (outerShdw == null)
                return null;

            double distEmu = ParseDouble(Attr(outerShdw, "dist"), 0.0);
            double dirRaw = ParseDouble(Attr(outerShdw, "dir"), 2700000.0);
            double blurRadEmu = ParseDouble(Attr(outerShdw, "blurRad"), 0.0);

            if (double.IsNaN(distEmu) || double.IsInfinity(distEmu) || distEmu < 0.0)
                distEmu = 0.0;
            if (double.IsNaN(dirRaw) || double.IsInfinity(dirRaw))
                dirRaw = 2700000.0;
            if (double.IsNaN(blurRadEmu) || double.IsInfinity(blurRadEmu) || blurRadEmu < 0.0)
                blurRadEmu = 0.0;

            double alpha = 0.35;
            var colorSpec = ParseSingleThemeColorSpec(outerShdw);
            var colorNode = outerShdw.Descendants().FirstOrDefault(e =>
                e.Name.LocalName == "schemeClr" || e.Name.LocalName == "srgbClr" || e.Name.LocalName == "sysClr");
            if (colorNode != null)
            {
                var alphaEl = ElementLocal(colorNode, "alpha");
                if (alphaEl != null)
                {
                    double rawAlpha = ParseDouble(Attr(alphaEl, "val"), double.NaN);
                    if (!double.IsNaN(rawAlpha) && !double.IsInfinity(rawAlpha))
                        alpha = Math.Max(0.0, Math.Min(1.0, rawAlpha / 100000.0));
                }
            }

            return new VsdxThemeShadowSpec
            {
                DistanceInches = distEmu / 914400.0,
                DirectionDeg = dirRaw / 60000.0,
                BlurRadiusDip = (blurRadEmu / 914400.0) * 96.0,
                Alpha = alpha,
                ColorSpec = colorSpec
            };
        }

        private static void CollectReferencedMasterIds(
            List<VsdxShape> shapes,
            HashSet<string> target,
            Queue<string> enqueueTo = null,
            int depth = 0)
        {
            if (shapes == null || depth > MaxShapeNestingDepth)
                return;

            foreach (var sh in shapes)
            {
                if (sh == null) continue;
                if (!string.IsNullOrEmpty(sh.MasterId) && target.Add(sh.MasterId) && enqueueTo != null)
                    enqueueTo.Enqueue(sh.MasterId);
                if (sh.Children.Count > 0)
                    CollectReferencedMasterIds(sh.Children, target, enqueueTo, depth + 1);
            }
        }

        private static Dictionary<string, MasterIndexEntry> ParseMasterIndex(
            Dictionary<string, ZipArchiveEntry> entries,
            string docPath,
            Dictionary<string, RelInfo> docRels)
        {
            var result = new Dictionary<string, MasterIndexEntry>(StringComparer.OrdinalIgnoreCase);
            string mastersRel = FindTargetByType(docRels, "/masters");
            string mastersPath = ResolveRelTarget(docPath, mastersRel) ?? "visio/masters/masters.xml";
            if (!entries.TryGetValue(mastersPath, out var mastersEntry))
                return result;

            var root = LoadXml(mastersEntry, preserveWhitespace: false).Root;
            if (root == null)
                return result;

            var mastersRels = ParseRels(entries, GetRelsPath(mastersPath));
            foreach (var mEl in ElementsLocal(root, "Master"))
            {
                string id = Attr(mEl, "ID");
                if (string.IsNullOrEmpty(id))
                    continue;

                string masterFile = null;
                var relEl = ElementLocal(mEl, "Rel");
                string rId = relEl != null ? AttrLocal(relEl, "id") : null;
                if (!string.IsNullOrEmpty(rId) && mastersRels.TryGetValue(rId, out var relInfo))
                {
                    masterFile = ResolveRelTarget(mastersPath, relInfo.Target);
                }

                result[id] = new MasterIndexEntry
                {
                    Id = id,
                    Name = Attr(mEl, "Name") ?? Attr(mEl, "NameU") ?? string.Empty,
                    MasterFilePath = masterFile
                };
            }

            return result;
        }

        private static void ParseReferencedMasters(
            Dictionary<string, ZipArchiveEntry> entries,
            Dictionary<string, MasterIndexEntry> masterIndex,
            VsdxDocument doc,
            HashSet<string> referencedMasterIds,
            Dictionary<string, byte[]> sharedMediaCache)
        {
            if (masterIndex == null || masterIndex.Count == 0)
                return;

            var queue = new Queue<string>(referencedMasterIds);
            while (queue.Count > 0)
            {
                string masterId = queue.Dequeue();
                if (doc.Masters.ContainsKey(masterId) || !masterIndex.TryGetValue(masterId, out var mEntryInfo))
                    continue;

                var master = new VsdxMaster
                {
                    Id = masterId,
                    Name = mEntryInfo.Name
                };

                string masterFile = mEntryInfo.MasterFilePath;
                if (!string.IsNullOrEmpty(masterFile) && entries.TryGetValue(masterFile, out var mEntry))
                {
                    try
                    {
                        var mRels = ParseRels(entries, GetRelsPath(masterFile));
                        LoadMediaForRels(entries, masterFile, mRels, master.MediaByRelId, sharedMediaCache);

                        var mRoot = LoadXml(mEntry, preserveWhitespace: true).Root;
                        var shapesEl = ElementLocal(mRoot, "Shapes");
                        if (shapesEl != null)
                        {
                            foreach (var shEl in ElementsLocal(shapesEl, "Shape"))
                            {
                                var sh = ParseShape(shEl, depth: 0);
                                if (sh != null)
                                {
                                    master.TopShapes.Add(sh);
                                    IndexMasterShape(sh, master.ShapesById, depth: 0);
                                }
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
                            "VsdxParser.ParseReferencedMasters",
                            "Skipping malformed VSDX master '" + masterFile + "' (ID=" + masterId + "): " + ex.Message);
                    }
                }

                doc.Masters[master.Id] = master;
                CollectReferencedMasterIds(master.TopShapes, referencedMasterIds, queue);
            }
        }

        private static void IndexMasterShape(VsdxShape sh, Dictionary<string, VsdxShape> map, int depth)
        {
            if (sh == null || depth > MaxShapeNestingDepth)
                return;

            if (!string.IsNullOrEmpty(sh.Id))
                map[sh.Id] = sh;
            foreach (var child in sh.Children)
                IndexMasterShape(child, map, depth + 1);
        }

        private static List<LazyPageEntry> ParsePageMetadataEntries(
            Dictionary<string, ZipArchiveEntry> entries,
            string docPath,
            Dictionary<string, RelInfo> docRels)
        {
            var result = new List<LazyPageEntry>();
            string pagesRel = FindTargetByType(docRels, "/pages");
            string pagesPath = ResolveRelTarget(docPath, pagesRel) ?? "visio/pages/pages.xml";
            if (!entries.TryGetValue(pagesPath, out var pagesEntry))
                return result;

            var root = LoadXml(pagesEntry, preserveWhitespace: false).Root;
            if (root == null)
                return result;

            var pagesRels = ParseRels(entries, GetRelsPath(pagesPath));
            foreach (var pEl in ElementsLocal(root, "Page"))
            {
                string pageId = Attr(pEl, "ID") ?? string.Empty;
                string pageName = Attr(pEl, "Name") ?? Attr(pEl, "NameU") ?? $"Page-{result.Count + 1}";
                var page = new VsdxPage
                {
                    Id = pageId,
                    Name = pageName,
                    IsBackground = ParseBool(Attr(pEl, "Background"), false),
                    BackPageId = Attr(pEl, "BackPage")
                };

                var pageSheet = ElementLocal(pEl, "PageSheet");
                if (pageSheet != null)
                {
                    ParsePageSheet(pageSheet, page);
                }

                string pageFile = null;
                var relEl = ElementLocal(pEl, "Rel");
                string rId = relEl != null ? AttrLocal(relEl, "id") : null;
                if (!string.IsNullOrEmpty(rId) && pagesRels.TryGetValue(rId, out var relInfo))
                {
                    pageFile = ResolveRelTarget(pagesPath, relInfo.Target);
                }

                result.Add(new LazyPageEntry
                {
                    Metadata = page,
                    PageFilePath = pageFile
                });
            }

            return result;
        }

        private static void LoadSinglePageContent(
            Dictionary<string, ZipArchiveEntry> entries,
            string pageFile,
            VsdxPage page,
            Dictionary<string, byte[]> sharedMediaCache)
        {
            if (string.IsNullOrEmpty(pageFile) || !entries.TryGetValue(pageFile, out var pEntry))
                return;

            var pRels = ParseRels(entries, GetRelsPath(pageFile));
            LoadMediaForRels(entries, pageFile, pRels, page.MediaByRelId, sharedMediaCache);

            var pRoot = LoadXml(pEntry, preserveWhitespace: true).Root;
            var shapesEl = ElementLocal(pRoot, "Shapes");
            if (shapesEl != null)
            {
                foreach (var shEl in ElementsLocal(shapesEl, "Shape"))
                {
                    var sh = ParseShape(shEl, depth: 0);
                    if (sh != null)
                        page.Shapes.Add(sh);
                }
            }
        }

        private static void ParsePageSheet(XElement pageSheet, VsdxPage page)
        {
            double pageScale = 1.0;
            double drawingScale = 1.0;
            foreach (var cEl in ElementsLocal(pageSheet, "Cell"))
            {
                string n = Attr(cEl, "N");
                if (string.Equals(n, "PageWidth", StringComparison.OrdinalIgnoreCase))
                    page.WidthInches = ParseDouble(Attr(cEl, "V"), page.WidthInches);
                else if (string.Equals(n, "PageHeight", StringComparison.OrdinalIgnoreCase))
                    page.HeightInches = ParseDouble(Attr(cEl, "V"), page.HeightInches);
                else if (string.Equals(n, "PageScale", StringComparison.OrdinalIgnoreCase))
                    pageScale = ParseDouble(Attr(cEl, "V"), pageScale);
                else if (string.Equals(n, "DrawingScale", StringComparison.OrdinalIgnoreCase))
                    drawingScale = ParseDouble(Attr(cEl, "V"), drawingScale);
                else if (string.Equals(n, "LineJumpCode", StringComparison.OrdinalIgnoreCase))
                    page.PageLineJumpCode = ParseInt(Attr(cEl, "V"), page.PageLineJumpCode);
                else if (string.Equals(n, "LineJumpStyle", StringComparison.OrdinalIgnoreCase))
                    page.PageLineJumpStyle = ParseInt(Attr(cEl, "V"), page.PageLineJumpStyle);
                else if (string.Equals(n, "LineJumpFactorX", StringComparison.OrdinalIgnoreCase))
                {
                    double fx = ParseDouble(Attr(cEl, "V"), page.LineJumpFactorX);
                    if (!double.IsNaN(fx) && !double.IsInfinity(fx) && fx > 0.05 && fx <= 5.0)
                        page.LineJumpFactorX = fx;
                }
                else if (string.Equals(n, "LineJumpFactorY", StringComparison.OrdinalIgnoreCase))
                {
                    double fy = ParseDouble(Attr(cEl, "V"), page.LineJumpFactorY);
                    if (!double.IsNaN(fy) && !double.IsInfinity(fy) && fy > 0.05 && fy <= 5.0)
                        page.LineJumpFactorY = fy;
                }
                else if (string.Equals(n, "ThemeIndex", StringComparison.OrdinalIgnoreCase))
                {
                    int ti = ParseInt(Attr(cEl, "V"), -1);
                    if (ti >= 0 && ti < 65534) page.ThemeIndex = ti;
                }
                else if (string.Equals(n, "ColorSchemeIndex", StringComparison.OrdinalIgnoreCase))
                {
                    int csi = ParseInt(Attr(cEl, "V"), -1);
                    if (csi >= 0 && csi < 65534) page.ColorSchemeIndex = csi;
                }
                else if (string.Equals(n, "EffectSchemeIndex", StringComparison.OrdinalIgnoreCase))
                {
                    int esi = ParseInt(Attr(cEl, "V"), -1);
                    if (esi >= 0 && esi < 65534) page.EffectSchemeIndex = esi;
                }
                else if (string.Equals(n, "VariationColorIndex", StringComparison.OrdinalIgnoreCase))
                {
                    int vci = ParseInt(Attr(cEl, "V"), 0);
                    if (vci >= 0 && vci < 65534) page.VariationColorIndex = vci;
                }
                else if (string.Equals(n, "VariationStyleIndex", StringComparison.OrdinalIgnoreCase))
                {
                    int vsi = ParseInt(Attr(cEl, "V"), 0);
                    if (vsi >= 0 && vsi < 65534) page.VariationStyleIndex = vsi;
                }
            }

            if (!double.IsNaN(pageScale) && !double.IsInfinity(pageScale) && pageScale > 1e-6 &&
                !double.IsNaN(drawingScale) && !double.IsInfinity(drawingScale) && drawingScale > 1e-6)
            {
                double ratio = drawingScale / pageScale;
                page.DrawingScaleFactor = (!double.IsNaN(ratio) && !double.IsInfinity(ratio) && ratio >= 1e-4 && ratio <= 1e4)
                    ? ratio
                    : 1.0;
            }

            if (double.IsNaN(page.WidthInches) || double.IsInfinity(page.WidthInches) ||
                page.WidthInches <= 0 || page.WidthInches > MaxPageSizeInches)
            {
                if (page.WidthInches > MaxPageSizeInches)
                {
                    AppLogger.LogWarning("VsdxParser.ParsePageSheet", "VSDX PageWidth exceeded maximum inch bound; falling back to default.");
                }
                page.WidthInches = 11.0;
            }
            if (double.IsNaN(page.HeightInches) || double.IsInfinity(page.HeightInches) ||
                page.HeightInches <= 0 || page.HeightInches > MaxPageSizeInches)
            {
                if (page.HeightInches > MaxPageSizeInches)
                {
                    AppLogger.LogWarning("VsdxParser.ParsePageSheet", "VSDX PageHeight exceeded maximum inch bound; falling back to default.");
                }
                page.HeightInches = 8.5;
            }

            foreach (var sec in ElementsLocal(pageSheet, "Section"))
            {
                if (!string.Equals(Attr(sec, "N"), "Layer", StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach (var row in ElementsLocal(sec, "Row"))
                {
                    int ix = ParseInt(Attr(row, "IX"), -1);
                    if (ix < 0) continue;
                    bool visible = true;
                    foreach (var cEl in ElementsLocal(row, "Cell"))
                    {
                        if (string.Equals(Attr(cEl, "N"), "Visible", StringComparison.OrdinalIgnoreCase))
                        {
                            visible = ParseBool(Attr(cEl, "V"), true);
                            break;
                        }
                    }
                    page.LayerVisibility[ix] = visible;
                }
            }
        }

        private static VsdxShape ParseShape(XElement el, int depth = 0)
        {
            RenderJob.Check();
            if (el == null || depth > MaxShapeNestingDepth)
                return null;

            var shape = new VsdxShape
            {
                Id = Attr(el, "ID") ?? string.Empty,
                Name = Attr(el, "Name") ?? Attr(el, "NameU") ?? string.Empty,
                Type = Attr(el, "Type"),
                Deleted = ParseBool(Attr(el, "Del"), false),
                MasterId = Attr(el, "Master"),
                MasterShapeId = Attr(el, "MasterShape"),
                LineStyle = Attr(el, "LineStyle"),
                FillStyle = Attr(el, "FillStyle"),
                TextStyle = Attr(el, "TextStyle")
            };

            ParseCellsAndTextSections(el, shape.Cells, shape.CharRows, shape.ParaRows, shape.FieldValues, shape.FillGradientStops);
            ParseShapeGeometries(el, shape);
            ParseShapeText(el, shape);
            ParseShapeForeignData(el, shape);

            var shapesEl = ElementLocal(el, "Shapes");
            if (shapesEl != null)
            {
                if (depth >= MaxShapeNestingDepth)
                {
                    AppLogger.LogWarning("VsdxParser", $"Truncated nested child shapes exceeding depth {MaxShapeNestingDepth} in shape '{shape.Id}'.");
                }
                else
                {
                    foreach (var childEl in ElementsLocal(shapesEl, "Shape"))
                    {
                        var child = ParseShape(childEl, depth + 1);
                        if (child != null)
                            shape.Children.Add(child);
                    }
                }
            }

            return shape;
        }

        private static void ParseShapeGeometries(XElement el, VsdxShape shape)
        {
            int autoGeomIdx = 0;
            foreach (var sec in ElementsLocal(el, "Section"))
            {
                if (!string.Equals(Attr(sec, "N"), "Geometry", StringComparison.OrdinalIgnoreCase))
                    continue;

                int ix = ParseInt(Attr(sec, "IX"), autoGeomIdx);
                autoGeomIdx = Math.Max(autoGeomIdx, ix) + 1;

                var g = new VsdxGeometrySection { Index = ix };
                foreach (var cEl in ElementsLocal(sec, "Cell"))
                {
                    string cn = Attr(cEl, "N");
                    string cv = Attr(cEl, "V");
                    string cf = Attr(cEl, "F");
                    if (string.IsNullOrWhiteSpace(cv) || string.Equals(cf, "Inh", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (string.Equals(cn, "NoFill", StringComparison.OrdinalIgnoreCase)) g.NoFill = ParseBool(cv, false);
                    else if (string.Equals(cn, "NoLine", StringComparison.OrdinalIgnoreCase)) g.NoLine = ParseBool(cv, false);
                    else if (string.Equals(cn, "NoShow", StringComparison.OrdinalIgnoreCase)) g.NoShow = ParseBool(cv, false);
                }

                int autoRowIdx = 1;
                foreach (var rowEl in ElementsLocal(sec, "Row"))
                {
                    int rix = ParseInt(Attr(rowEl, "IX"), autoRowIdx);
                    autoRowIdx = Math.Max(autoRowIdx, rix) + 1;

                    var r = new VsdxGeometryRow
                    {
                        Index = rix,
                        Type = Attr(rowEl, "T") ?? string.Empty,
                        Deleted = ParseBool(Attr(rowEl, "Del"), false)
                    };
                    foreach (var cEl in ElementsLocal(rowEl, "Cell"))
                    {
                        var cell = ParseCell(cEl);
                        if (cell != null)
                            r.Cells[cell.Name] = cell;
                    }
                    g.Rows[rix] = r;
                }

                shape.Geometries[ix] = g;
            }
        }

        private static void ParseShapeText(XElement el, VsdxShape shape)
        {
            var textEl = ElementLocal(el, "Text");
            if (textEl == null) return;

            shape.HasTextElement = true;
            int curCp = 0;
            int curPp = 0;
            foreach (var node in textEl.Nodes())
            {
                if (node is XText xt)
                {
                    string t = xt.Value;
                    if (!string.IsNullOrEmpty(t))
                    {
                        shape.TextPieces.Add(new VsdxTextPiece
                        {
                            CharIndex = curCp,
                            ParaIndex = curPp,
                            Text = NormalizeLineSeparators(t)
                        });
                    }
                }
                else if (node is XElement xe)
                {
                    string ln = xe.Name.LocalName;
                    if (ln == "cp")
                    {
                        curCp = ParseInt(Attr(xe, "IX"), 0);
                    }
                    else if (ln == "pp")
                    {
                        curPp = ParseInt(Attr(xe, "IX"), 0);
                    }
                    else if (ln == "fld")
                    {
                        int fldIx = ParseInt(Attr(xe, "IX"), -1);
                        string fallbackText = !string.IsNullOrEmpty(xe.Value)
                            ? NormalizeLineSeparators(xe.Value)
                            : string.Empty;
                        if (fldIx >= 0 || !string.IsNullOrEmpty(fallbackText))
                        {
                            shape.TextPieces.Add(new VsdxTextPiece
                            {
                                CharIndex = curCp,
                                ParaIndex = curPp,
                                FieldIndex = fldIx,
                                Text = fallbackText
                            });
                        }
                    }
                }
            }
        }

        private static void ParseShapeForeignData(XElement el, VsdxShape shape)
        {
            var fdEl = ElementLocal(el, "ForeignData");
            if (fdEl == null) return;

            var fd = new VsdxForeignData
            {
                ForeignType = Attr(fdEl, "ForeignType"),
                CompressionType = Attr(fdEl, "CompressionType")
            };
            var relEl = ElementLocal(fdEl, "Rel");
            if (relEl != null)
            {
                fd.RelId = AttrLocal(relEl, "id");
            }
            else
            {
                string b64 = (fdEl.Value ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(b64))
                {
                    try
                    {
                        fd.InlineBytes = Convert.FromBase64String(b64);
                    }
                    catch (FormatException ex)
                    {
                        AppLogger.LogWarning("VsdxParser", $"Invalid inline ForeignData base64 in shape '{shape.Id}': {ex.Message}");
                    }
                }
            }
            shape.ForeignData = fd;
        }

        private static void ParseCellsAndTextSections(
            XElement el,
            Dictionary<string, VsdxCell> cells,
            Dictionary<int, Dictionary<string, VsdxCell>> charRows,
            Dictionary<int, Dictionary<string, VsdxCell>> paraRows,
            Dictionary<int, string> fieldValues = null,
            SortedDictionary<int, VsdxGradientStop> fillGradientStops = null)
        {
            foreach (var cEl in ElementsLocal(el, "Cell"))
            {
                var cell = ParseCell(cEl);
                if (cell != null)
                    cells[cell.Name] = cell;
            }

            foreach (var sec in ElementsLocal(el, "Section"))
            {
                string sn = Attr(sec, "N");
                if (string.Equals(sn, "Character", StringComparison.OrdinalIgnoreCase))
                {
                    ParseIndexedSection(sec, charRows);
                }
                else if (string.Equals(sn, "Paragraph", StringComparison.OrdinalIgnoreCase))
                {
                    ParseIndexedSection(sec, paraRows);
                }
                else if (fillGradientStops != null && string.Equals(sn, "FillGradient", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var rowEl in ElementsLocal(sec, "Row"))
                    {
                        int ix = ParseInt(Attr(rowEl, "IX"), -1);
                        if (ix < 0) continue;
                        var stop = new VsdxGradientStop
                        {
                            Index = ix,
                            Deleted = ParseBool(Attr(rowEl, "Del"), false)
                        };
                        foreach (var cEl in ElementsLocal(rowEl, "Cell"))
                        {
                            var cell = ParseCell(cEl);
                            if (cell == null) continue;
                            if (string.Equals(cell.Name, "GradientStopColor", StringComparison.OrdinalIgnoreCase))
                                stop.Color = cell;
                            else if (string.Equals(cell.Name, "GradientStopColorTrans", StringComparison.OrdinalIgnoreCase))
                                stop.Transparency = cell;
                            else if (string.Equals(cell.Name, "GradientStopPosition", StringComparison.OrdinalIgnoreCase))
                                stop.Position = cell;
                        }
                        fillGradientStops[ix] = stop;
                    }
                }
                else if (fieldValues != null && string.Equals(sn, "Field", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var rowEl in ElementsLocal(sec, "Row"))
                    {
                        int ix = ParseInt(Attr(rowEl, "IX"), -1);
                        if (ix < 0) continue;
                        foreach (var cEl in ElementsLocal(rowEl, "Cell"))
                        {
                            if (string.Equals(Attr(cEl, "N"), "Value", StringComparison.OrdinalIgnoreCase))
                            {
                                string v = Attr(cEl, "V");
                                if (v != null)
                                    fieldValues[ix] = v;
                                break;
                            }
                        }
                    }
                }
            }
        }

        private static void ParseIndexedSection(XElement sec, Dictionary<int, Dictionary<string, VsdxCell>> target)
        {
            foreach (var rowEl in ElementsLocal(sec, "Row"))
            {
                int ix = ParseInt(Attr(rowEl, "IX"), 0);
                if (!target.TryGetValue(ix, out var dict))
                {
                    dict = new Dictionary<string, VsdxCell>(StringComparer.OrdinalIgnoreCase);
                    target[ix] = dict;
                }
                foreach (var cEl in ElementsLocal(rowEl, "Cell"))
                {
                    var cell = ParseCell(cEl);
                    if (cell != null)
                        dict[cell.Name] = cell;
                }
            }
        }

        private static VsdxCell ParseCell(XElement cEl)
        {
            string n = Attr(cEl, "N");
            if (string.IsNullOrEmpty(n)) return null;
            return new VsdxCell
            {
                Name = n,
                Value = Attr(cEl, "V"),
                Formula = Attr(cEl, "F"),
                Unit = Attr(cEl, "U")
            };
        }

        private sealed class RelInfo
        {
            public string Id { get; set; }
            public string Type { get; set; }
            public string Target { get; set; }
        }

        private static Dictionary<string, RelInfo> ParseRels(Dictionary<string, ZipArchiveEntry> entries, string relsPath)
        {
            var map = new Dictionary<string, RelInfo>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(relsPath) || !entries.TryGetValue(relsPath, out var entry))
                return map;

            try
            {
                var root = LoadXml(entry, preserveWhitespace: false).Root;
                if (root == null) return map;

                foreach (var rel in ElementsLocal(root, "Relationship"))
                {
                    string id = Attr(rel, "Id");
                    string target = Attr(rel, "Target");
                    string type = Attr(rel, "Type") ?? string.Empty;
                    if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(target))
                    {
                        map[id] = new RelInfo { Id = id, Type = type, Target = target };
                    }
                }
            }
            catch (Exception ex) when (
                !PackageLoadBudget.IsBudgetExceededException(ex) &&
                (ex is XmlException || ex is InvalidDataException || ex is IOException || ex is FormatException))
            {
                AppLogger.LogWarning("VsdxParser.ParseRels", "Ignoring malformed relationships part '" + relsPath + "': " + ex.Message);
            }
            return map;
        }

        private static void LoadMediaForRels(
            Dictionary<string, ZipArchiveEntry> entries,
            string ownerPath,
            Dictionary<string, RelInfo> rels,
            Dictionary<string, byte[]> targetMap,
            Dictionary<string, byte[]> sharedMediaCache)
        {
            foreach (var kv in rels)
            {
                string resolved = ResolveRelTarget(ownerPath, kv.Value.Target);
                if (string.IsNullOrEmpty(resolved)) continue;

                bool isImageRel =
                    resolved.IndexOf("/media/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    resolved.StartsWith("media/", StringComparison.OrdinalIgnoreCase) ||
                    kv.Value.Type.EndsWith("/image", StringComparison.OrdinalIgnoreCase);

                string mediaPath = isImageRel ? resolved : null;

                if (!isImageRel &&
                    (kv.Value.Type.EndsWith("/oleObject", StringComparison.OrdinalIgnoreCase) ||
                     resolved.IndexOf("/embeddings/", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    var embRels = ParseRels(entries, GetRelsPath(resolved));
                    foreach (var embRel in embRels.Values)
                    {
                        string embTarget = ResolveRelTarget(resolved, embRel.Target);
                        if (string.IsNullOrEmpty(embTarget))
                            continue;
                        if (embRel.Type.EndsWith("/image", StringComparison.OrdinalIgnoreCase) ||
                            embTarget.IndexOf("/media/", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            mediaPath = embTarget;
                            break;
                        }
                    }
                }

                if (string.IsNullOrEmpty(mediaPath))
                    continue;

                if (!sharedMediaCache.TryGetValue(mediaPath, out var bytes))
                {
                    if (!entries.TryGetValue(mediaPath, out var mEntry))
                        continue;
                    try
                    {
                        RenderJob.Check();
                        bytes = PackageXmlHelper.ReadBytesBounded(mEntry);
                    }
                    catch (Exception ex) when (
                        !PackageLoadBudget.IsBudgetExceededException(ex) &&
                        (ex is InvalidDataException || ex is IOException))
                    {
                        AppLogger.LogWarning(
                            "VsdxParser.LoadMediaForRels",
                            "Skipping unreadable media entry '" + mediaPath + "' for '" + ownerPath + "': " + ex.Message);
                        sharedMediaCache[mediaPath] = null;
                        continue;
                    }
                    sharedMediaCache[mediaPath] = bytes;
                }
                if (bytes != null)
                    targetMap[kv.Key] = bytes;
            }
        }

        private static string FindTargetByType(Dictionary<string, RelInfo> rels, string typeSuffix)
        {
            foreach (var r in rels.Values)
            {
                if (r.Type.EndsWith(typeSuffix, StringComparison.OrdinalIgnoreCase))
                    return r.Target;
            }
            return null;
        }

        private static string GetRelsPath(string partPath)
        {
            string norm = PackageXmlHelper.NormalizeZipRelativePath(partPath);
            if (string.IsNullOrEmpty(norm)) return null;
            int slash = norm.LastIndexOf('/');
            if (slash < 0) return "_rels/" + norm + ".rels";
            return norm.Substring(0, slash + 1) + "_rels/" + norm.Substring(slash + 1) + ".rels";
        }

        private static string ResolveRelTarget(string ownerPartPath, string target)
        {
            if (string.IsNullOrWhiteSpace(target))
                return null;
            return PackageXmlHelper.NormalizeZipPath(ownerPartPath, target);
        }

        private static XDocument LoadXml(ZipArchiveEntry entry, bool preserveWhitespace)
        {
            return PackageXmlHelper.LoadEntryXmlSafe(entry, preserveWhitespace);
        }

        private static XElement ElementLocal(XElement parent, string localName)
        {
            return parent?.Elements().FirstOrDefault(e => e.Name.LocalName == localName);
        }

        private static IEnumerable<XElement> ElementsLocal(XElement parent, string localName)
        {
            return parent == null
                ? Enumerable.Empty<XElement>()
                : parent.Elements().Where(e => e.Name.LocalName == localName);
        }

        private static string Attr(XElement el, string name)
        {
            return el?.Attribute(name)?.Value;
        }

        private static string AttrLocal(XElement el, string localName)
        {
            return el?.Attributes().FirstOrDefault(a => a.Name.LocalName == localName)?.Value;
        }

        private static int ParseInt(string s, int fallback)
        {
            return NumberParser.ParseInt(s, fallback);
        }

        private static double ParseDouble(string s, double fallback)
        {
            return NumberParser.ParseDouble(s, fallback);
        }

        private static bool ParseBool(string s, bool fallback)
        {
            if (string.IsNullOrWhiteSpace(s)) return fallback;
            if (s == "1" || s.Equals("TRUE", StringComparison.OrdinalIgnoreCase)) return true;
            if (s == "0" || s.Equals("FALSE", StringComparison.OrdinalIgnoreCase)) return false;
            return fallback;
        }
    }
}
