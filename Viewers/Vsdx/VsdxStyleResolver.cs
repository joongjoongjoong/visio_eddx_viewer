using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using EddxViewer.Shared;

namespace EddxViewer.Viewers.Vsdx
{
    internal enum QuickStyleSlotKind
    {
        Fill,
        Line,
        Font
    }

    internal static class VsdxStyleResolver
    {
        private enum CellSectionKind
        {
            DirectCell,
            CharacterRow,
            ParagraphRow
        }

        private static readonly Regex RgbRegex = new Regex(
            @"RGB\s*\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*\)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex HslRegex = new Regex(
            @"HSL\s*\(\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)\s*\)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal static bool IsVisibleInLayers(VsdxPage page, string layerMember)
        {
            if (page == null || string.IsNullOrWhiteSpace(layerMember) || page.LayerVisibility.Count == 0)
                return true;

            bool anyKnownSpecified = false;
            int start = 0;
            while (start <= layerMember.Length)
            {
                int semi = layerMember.IndexOf(';');
                if (start > 0)
                {
                    semi = -1;
                    for (int k = start; k < layerMember.Length; k++)
                    {
                        if (layerMember[k] == ';')
                        {
                            semi = k;
                            break;
                        }
                    }
                }

                int end = semi < 0 ? layerMember.Length : semi;
                int len = end - start;
                if (len > 0)
                {
                    string token = layerMember.Substring(start, len).Trim();
                    if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ix) &&
                        page.LayerVisibility.TryGetValue(ix, out bool vis))
                    {
                        anyKnownSpecified = true;
                        if (vis)
                            return true;
                    }
                }

                if (semi < 0)
                    break;
                start = semi + 1;
            }

            return !anyKnownSpecified;
        }

        internal static bool IsConcreteCellValue(VsdxCell cell)
        {
            return cell != null &&
                   !string.IsNullOrWhiteSpace(cell.Value) &&
                   !string.Equals(cell.Value, "Themed", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsArrowCellName(string cellName)
        {
            return !string.IsNullOrEmpty(cellName) &&
                   (cellName.EndsWith("Arrow", StringComparison.OrdinalIgnoreCase) ||
                    cellName.EndsWith("ArrowSize", StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsLineStyleCell(string cellName)
        {
            return !string.IsNullOrEmpty(cellName) &&
                   (cellName.StartsWith("Line", StringComparison.OrdinalIgnoreCase) ||
                    cellName.StartsWith("QuickStyleLine", StringComparison.OrdinalIgnoreCase) ||
                    IsArrowCellName(cellName) ||
                    cellName.Equals("Rounding", StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsFillStyleCell(string cellName)
        {
            return !string.IsNullOrEmpty(cellName) &&
                   (cellName.StartsWith("Fill", StringComparison.OrdinalIgnoreCase) ||
                    cellName.StartsWith("QuickStyleFill", StringComparison.OrdinalIgnoreCase) ||
                    cellName.StartsWith("QuickStyleShadow", StringComparison.OrdinalIgnoreCase) ||
                    cellName.StartsWith("Shdw", StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsTextStyleCell(string cellName)
        {
            return !string.IsNullOrEmpty(cellName) &&
                   (cellName.StartsWith("Txt", StringComparison.OrdinalIgnoreCase) ||
                    cellName.StartsWith("Text", StringComparison.OrdinalIgnoreCase) ||
                    cellName.StartsWith("QuickStyleFont", StringComparison.OrdinalIgnoreCase) ||
                    cellName.EndsWith("Margin", StringComparison.OrdinalIgnoreCase) ||
                    cellName.Equals("VerticalAlign", StringComparison.OrdinalIgnoreCase));
        }

        internal static string ChooseStyleId(VsdxShape shape, VsdxShape masterShape, string cellName)
        {
            if (IsLineStyleCell(cellName))
                return shape?.LineStyle ?? masterShape?.LineStyle;
            if (IsFillStyleCell(cellName))
                return shape?.FillStyle ?? masterShape?.FillStyle;
            if (IsTextStyleCell(cellName))
                return shape?.TextStyle ?? masterShape?.TextStyle;
            return shape?.FillStyle ?? shape?.LineStyle ?? masterShape?.FillStyle ?? masterShape?.LineStyle;
        }

        internal static string ChooseStyleSheetParent(VsdxStyleSheet ss, string cellName)
        {
            if (ss == null) return null;
            if (IsLineStyleCell(cellName))
                return ss.LineStyle;
            if (IsFillStyleCell(cellName))
                return ss.FillStyle;
            return ss.TextStyle ?? ss.FillStyle ?? ss.LineStyle;
        }

        internal static VsdxCell LookupCell(
            VsdxDocument doc,
            VsdxShape shape,
            VsdxShape masterShape,
            string cellName,
            bool stopOnThemed = false)
        {
            return LookupCellCore(doc, shape, masterShape, CellSectionKind.DirectCell, 0, cellName, stopOnThemed, out _);
        }

        internal static VsdxCell LookupIndexedRowCell(
            VsdxDocument doc,
            VsdxShape shape,
            VsdxShape masterShape,
            bool isChar,
            int rowIndex,
            string cellName,
            bool stopOnThemed = false)
        {
            var section = isChar ? CellSectionKind.CharacterRow : CellSectionKind.ParagraphRow;

            // Pass 1: exact rowIndex across Shape -> Master -> StyleSheet chain
            var exact = LookupCellCore(doc, shape, masterShape, section, rowIndex, cellName, stopOnThemed, out bool hitThemed);
            if (exact != null) return exact;
            if (stopOnThemed && hitThemed) return null;

            // Pass 2: fallback to Row 0 across Shape -> Master -> StyleSheet chain
            if (rowIndex != 0)
                return LookupCellCore(doc, shape, masterShape, section, 0, cellName, stopOnThemed, out _);

            return null;
        }

        private static VsdxCell LookupCellCore(
            VsdxDocument doc,
            VsdxShape shape,
            VsdxShape masterShape,
            CellSectionKind section,
            int rowIndex,
            string cellName,
            bool stopOnThemed,
            out bool hitThemed)
        {
            hitThemed = false;
            bool skipMaster = false;

            if (shape != null)
            {
                if (TryGetCellFromSource(shape.Cells, shape.CharRows, shape.ParaRows, section, rowIndex, cellName, out var c, out bool shapeThemed))
                    return c;
                if (shapeThemed)
                {
                    // If shape explicitly sets V="Themed", skip master fallback and inspect StyleSheet/Theme chain
                    hitThemed = true;
                    skipMaster = true;
                }
            }

            if (!skipMaster && masterShape != null)
            {
                if (TryGetCellFromSource(masterShape.Cells, masterShape.CharRows, masterShape.ParaRows, section, rowIndex, cellName, out var mc, out bool masterThemed))
                    return mc;
                if (masterThemed)
                    hitThemed = true;
            }

            if (doc == null || doc.StyleSheets.Count == 0)
                return null;

            string styleId = section == CellSectionKind.DirectCell
                ? ChooseStyleId(shape, masterShape, cellName)
                : (shape?.TextStyle ?? masterShape?.TextStyle);

            if (string.IsNullOrEmpty(styleId))
                return null;

            // Traverse StyleSheet chain with zero-allocation 0-2 hop cycle guard
            string prev1 = null;
            string prev2 = null;
            HashSet<string> visited = null;
            int hops = 0;

            while (!string.IsNullOrEmpty(styleId) && doc.StyleSheets.TryGetValue(styleId, out var ss))
            {
                if (hops == 0)
                {
                    prev1 = styleId;
                }
                else if (hops == 1)
                {
                    if (string.Equals(styleId, prev1, StringComparison.OrdinalIgnoreCase))
                        break;
                    prev2 = styleId;
                }
                else
                {
                    if (visited == null)
                        visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { prev1, prev2 };
                    if (!visited.Add(styleId))
                        break;
                }
                hops++;

                if (TryGetCellFromSource(ss.Cells, ss.CharRows, ss.ParaRows, section, rowIndex, cellName, out var sc, out bool ssThemed))
                    return sc;

                if (stopOnThemed && ssThemed)
                {
                    hitThemed = true;
                    return null;
                }

                styleId = section == CellSectionKind.DirectCell
                    ? ChooseStyleSheetParent(ss, cellName)
                    : ss.TextStyle;
            }

            return null;
        }

        private static bool TryGetCellFromSource(
            Dictionary<string, VsdxCell> directCells,
            Dictionary<int, Dictionary<string, VsdxCell>> charRows,
            Dictionary<int, Dictionary<string, VsdxCell>> paraRows,
            CellSectionKind section,
            int rowIndex,
            string cellName,
            out VsdxCell cell,
            out bool explicitThemed)
        {
            cell = null;
            explicitThemed = false;

            VsdxCell candidate = null;
            if (section == CellSectionKind.DirectCell)
            {
                directCells.TryGetValue(cellName, out candidate);
            }
            else
            {
                var map = section == CellSectionKind.CharacterRow ? charRows : paraRows;
                if (map.TryGetValue(rowIndex, out var row))
                    row.TryGetValue(cellName, out candidate);
            }

            if (candidate == null)
                return false;

            if (IsConcreteCellValue(candidate))
            {
                cell = candidate;
                return true;
            }

            if (string.Equals(candidate.Value, "Themed", StringComparison.OrdinalIgnoreCase))
                explicitThemed = true;

            return false;
        }

        internal static bool HasLocalCellValue(VsdxShape shape, string cellName)
        {
            return shape != null &&
                   shape.Cells.TryGetValue(cellName, out var c) &&
                   !string.IsNullOrWhiteSpace(c.Value);
        }

        internal static double GetOwnCellDouble(VsdxShape shape, string cellName, double fallback)
        {
            if (shape != null &&
                shape.Cells.TryGetValue(cellName, out var c) &&
                !string.IsNullOrWhiteSpace(c.Value) &&
                double.TryParse(c.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) &&
                !double.IsNaN(v) && !double.IsInfinity(v))
            {
                return v;
            }
            return fallback;
        }

        internal static string GetCellString(VsdxDocument doc, VsdxShape shape, VsdxShape masterShape, string name, string fallback)
        {
            var c = LookupCell(doc, shape, masterShape, name);
            return c != null && !string.IsNullOrEmpty(c.Value) ? c.Value : fallback;
        }

        internal static double GetCellDouble(VsdxDocument doc, VsdxShape shape, VsdxShape masterShape, string name, double fallback)
        {
            var c = LookupCell(doc, shape, masterShape, name);
            if (c == null || string.IsNullOrWhiteSpace(c.Value)) return fallback;
            return double.TryParse(c.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) &&
                   !double.IsNaN(v) && !double.IsInfinity(v)
                ? v
                : fallback;
        }

        internal static int GetLineProperty(VsdxDocument doc, VsdxPage page, VsdxShape shape,
            VsdxShape masterShape, string name, int fallback)
        {
            int ordinary = GetCellInt(doc, shape, masterShape, name, fallback);
            if (!IsConnectorShape(doc, shape, masterShape))
                return ordinary;
            var cell = LookupCellCore(doc, shape, masterShape, CellSectionKind.DirectCell, 0, name, true, out bool themed);
            if (cell != null || !themed)
                return ordinary;
            ResolvePageThemes(doc, page, out _, out var effect);
            int index = GetCellInt(doc, shape, masterShape, "QuickStyleLineMatrix", 0);
            if (effect == null || index <= 0 || index >= effect.ConnectorExtensions.Count)
                return ordinary;
            return effect.ConnectorExtensions[index].TryGetValue(name, out int value) ? value : ordinary;
        }

        internal static int GetCellInt(VsdxDocument doc, VsdxShape shape, VsdxShape masterShape, string name, int fallback)
        {
            var c = LookupCell(doc, shape, masterShape, name);
            if (c == null || string.IsNullOrWhiteSpace(c.Value)) return fallback;
            if (int.TryParse(c.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)) return v;
            if (double.TryParse(c.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) &&
                !double.IsNaN(d) && !double.IsInfinity(d) &&
                d >= int.MinValue && d <= int.MaxValue)
            {
                return (int)Math.Round(d);
            }
            return fallback;
        }

        internal static bool GetCellBool(VsdxDocument doc, VsdxShape shape, VsdxShape masterShape, string name, bool fallback)
        {
            var c = LookupCell(doc, shape, masterShape, name);
            if (c == null || string.IsNullOrWhiteSpace(c.Value)) return fallback;
            if (c.Value == "1" || c.Value.Equals("TRUE", StringComparison.OrdinalIgnoreCase)) return true;
            if (c.Value == "0" || c.Value.Equals("FALSE", StringComparison.OrdinalIgnoreCase)) return false;
            return fallback;
        }

        internal static double GetScaledTextCellDouble(
            VsdxDocument doc,
            VsdxShape shape,
            VsdxShape masterShape,
            string cellName,
            double scale,
            double fallback)
        {
            if (HasLocalCellValue(shape, cellName))
                return GetOwnCellDouble(shape, cellName, fallback);

            if (masterShape != null && HasLocalCellValue(masterShape, cellName))
                return GetOwnCellDouble(masterShape, cellName, fallback) * scale;

            return GetCellDouble(doc, shape, masterShape, cellName, fallback);
        }

        internal static bool IsBoldStyle(int style) => (style & 1) != 0 || (style & 16) != 0;

        internal static bool IsItalicStyle(int style) => (style & 2) != 0 || (style & 32) != 0;

        internal static string GetCharFontFamilySpec(
            VsdxDocument doc,
            VsdxPage page,
            VsdxShape shape,
            VsdxShape masterShape,
            int charIdx)
        {
            var activeTheme = ResolveColorThemeForPage(doc, page);
            var defaultTheme = doc?.DefaultTheme;

            string themeLatin = !string.IsNullOrWhiteSpace(activeTheme?.LatinFont)
                ? activeTheme.LatinFont
                : defaultTheme?.LatinFont;
            string themeHangul = !string.IsNullOrWhiteSpace(activeTheme?.HangulFont)
                ? activeTheme.HangulFont
                : defaultTheme?.HangulFont;

            string latinName = NormalizeFontAlias(
                ResolveFontName(doc, shape, masterShape, charIdx, "Font")
                ?? (!string.IsNullOrWhiteSpace(themeLatin) ? themeLatin : "Calibri"));

            string asianName = NormalizeFontAlias(
                ResolveFontName(doc, shape, masterShape, charIdx, "AsianFont")
                ?? (!string.IsNullOrWhiteSpace(themeHangul) ? themeHangul : "Malgun Gothic"));

            return string.Equals(latinName, asianName, StringComparison.OrdinalIgnoreCase)
                ? $"{latinName}, Malgun Gothic, Calibri, Segoe UI, Arial"
                : $"{latinName}, {asianName}, Malgun Gothic, Calibri, Segoe UI, Arial";
        }

        private static string NormalizeFontAlias(string fontName)
        {
            if (string.IsNullOrWhiteSpace(fontName))
                return "Malgun Gothic";

            string trimmed = fontName.Trim();
            if (string.Equals(trimmed, "微软雅黑", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Microsoft YaHei UI", StringComparison.OrdinalIgnoreCase))
            {
                return "Microsoft YaHei";
            }
            if (string.Equals(trimmed, "宋体", StringComparison.OrdinalIgnoreCase))
            {
                return "SimSun";
            }
            return trimmed;
        }

        private static string ResolveFontName(
            VsdxDocument doc,
            VsdxShape shape,
            VsdxShape masterShape,
            int charIdx,
            string cellName)
        {
            var c = LookupIndexedRowCell(doc, shape, masterShape, true, charIdx, cellName, stopOnThemed: true);
            if (c == null || !IsConcreteCellValue(c))
                return null;

            string val = c.Value.Trim();
            if (val == "0")
                return null;

            if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int fontId))
            {
                return doc != null && doc.FaceNames.TryGetValue(fontId, out var mapped) && !string.IsNullOrWhiteSpace(mapped)
                    ? mapped
                    : null;
            }

            return val;
        }

        internal static double GetCharDouble(VsdxDocument doc, VsdxShape shape, VsdxShape masterShape, int charIdx, string name, double fallback)
        {
            var c = LookupIndexedRowCell(doc, shape, masterShape, true, charIdx, name);
            if (c == null || string.IsNullOrWhiteSpace(c.Value)) return fallback;
            return double.TryParse(c.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) &&
                   !double.IsNaN(v) && !double.IsInfinity(v)
                ? v
                : fallback;
        }

        internal static int GetCharInt(VsdxDocument doc, VsdxShape shape, VsdxShape masterShape, int charIdx, string name, int fallback)
        {
            var c = LookupIndexedRowCell(doc, shape, masterShape, true, charIdx, name);
            if (c == null || string.IsNullOrWhiteSpace(c.Value)) return fallback;
            if (int.TryParse(c.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)) return v;
            return fallback;
        }

        internal static string GetParaString(VsdxDocument doc, VsdxShape shape, VsdxShape masterShape, int paraIdx, string name, string fallback)
        {
            var c = LookupIndexedRowCell(doc, shape, masterShape, false, paraIdx, name);
            return c != null && !string.IsNullOrEmpty(c.Value) ? c.Value : fallback;
        }

        internal static int GetParaInt(VsdxDocument doc, VsdxShape shape, VsdxShape masterShape, int paraIdx, string name, int fallback)
        {
            var c = LookupIndexedRowCell(doc, shape, masterShape, false, paraIdx, name);
            if (c == null || string.IsNullOrWhiteSpace(c.Value)) return fallback;
            if (int.TryParse(c.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)) return v;
            return fallback;
        }

        internal static double GetParaDouble(VsdxDocument doc, VsdxShape shape, VsdxShape masterShape, int paraIdx, string name, double fallback)
        {
            var c = LookupIndexedRowCell(doc, shape, masterShape, false, paraIdx, name);
            if (c == null || string.IsNullOrWhiteSpace(c.Value)) return fallback;
            return double.TryParse(c.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) &&
                   !double.IsNaN(v) && !double.IsInfinity(v)
                ? v
                : fallback;
        }

        internal static VsdxTheme SelectBestThemeForPage(List<VsdxTheme> themes, VsdxPage page)
        {
            if (themes == null || themes.Count == 0) return null;
            if (page == null || themes.Count == 1) return themes[0];

            VsdxTheme best = themes[0];
            int bestScore = -1;
            foreach (var t in themes)
            {
                int score = 0;
                if (page.EffectSchemeIndex.HasValue && t.EffectSchemeEnum == page.EffectSchemeIndex.Value) score += 4;
                if (page.ColorSchemeIndex.HasValue && t.ColorSchemeEnum == page.ColorSchemeIndex.Value) score += 2;
                if (page.ThemeIndex.HasValue && t.ThemeSchemeEnum == page.ThemeIndex.Value) score += 1;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = t;
                }
            }
            return best;
        }

        internal static void ResolvePageThemes(
            VsdxDocument doc,
            VsdxPage page,
            out VsdxTheme colorTheme,
            out VsdxTheme effectTheme)
        {
            colorTheme = null;
            effectTheme = null;
            if (doc == null)
                return;

            if (doc.Themes.Count == 0)
            {
                colorTheme = doc.DefaultTheme;
                effectTheme = doc.DefaultTheme;
                return;
            }

            if (doc.Themes.Count == 1 || page == null)
            {
                colorTheme = doc.Themes[0];
                effectTheme = doc.Themes[0];
                return;
            }

            int? targetColor = page.ColorSchemeIndex ?? page.ThemeIndex;
            int? targetEffect = page.EffectSchemeIndex ?? page.ThemeIndex;

            int bestColorScore = -1;
            int bestEffectScore = -1;
            foreach (var t in doc.Themes)
            {
                int cScore = 0;
                if (targetColor.HasValue && t.ColorSchemeEnum == targetColor.Value) cScore += 4;
                if (targetEffect.HasValue && t.EffectSchemeEnum == targetEffect.Value) cScore += 2;
                if (page.ThemeIndex.HasValue && t.ThemeSchemeEnum == page.ThemeIndex.Value) cScore += 1;
                if (cScore > bestColorScore)
                {
                    bestColorScore = cScore;
                    colorTheme = t;
                }

                int eScore = 0;
                if (targetEffect.HasValue && t.EffectSchemeEnum == targetEffect.Value) eScore += 4;
                if (targetColor.HasValue && t.ColorSchemeEnum == targetColor.Value) eScore += 2;
                if (page.ThemeIndex.HasValue && t.ThemeSchemeEnum == page.ThemeIndex.Value) eScore += 1;
                if (eScore > bestEffectScore)
                {
                    bestEffectScore = eScore;
                    effectTheme = t;
                }
            }

            if (colorTheme == null) colorTheme = doc.DefaultTheme;
            if (effectTheme == null) effectTheme = doc.DefaultTheme;
        }

        internal static VsdxTheme ResolveColorThemeForPage(VsdxDocument doc, VsdxPage page)
        {
            ResolvePageThemes(doc, page, out var colorTheme, out _);
            return colorTheme ?? doc?.DefaultTheme;
        }

        internal static double NormalizeTransparency(double raw)
        {
            if (double.IsNaN(raw) || double.IsInfinity(raw) || raw <= 0.0)
                return 0.0;
            if (raw > 1.0 && raw <= 100.0)
                raw /= 100.0;
            return Math.Max(0.0, Math.Min(1.0, raw));
        }

        internal static double GetNormalizedTransparency(
            VsdxDocument doc,
            VsdxShape shape,
            VsdxShape masterShape,
            string cellName)
        {
            return NormalizeTransparency(GetCellDouble(doc, shape, masterShape, cellName, 0.0));
        }

        internal static bool IsConnectorShape(VsdxDocument doc, VsdxShape shape, VsdxShape masterShape)
        {
            if ((shape != null && shape.Cells.ContainsKey("BeginX")) ||
                (masterShape != null && masterShape.Cells.ContainsKey("BeginX")))
            {
                return true;
            }
            return GetCellInt(doc, shape, masterShape, "ObjType", 0) == 2;
        }

        internal static int GetCharStyleFlags(
            VsdxDocument doc,
            VsdxPage page,
            VsdxShape shape,
            VsdxShape masterShape,
            int charIdx)
        {
            var c = LookupIndexedRowCell(doc, shape, masterShape, true, charIdx, "Style", stopOnThemed: true);
            if (c != null && !string.IsNullOrWhiteSpace(c.Value) &&
                int.TryParse(c.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int explicitStyle))
            {
                return explicitStyle;
            }

            if (TryResolveQuickStyleCore(doc, page, shape, masterShape, QuickStyleSlotKind.Font, out var spec, out _, out _, out _) &&
                spec != null &&
                spec.FontStyleFlags.HasValue)
            {
                return spec.FontStyleFlags.Value;
            }

            return GetCharInt(doc, shape, masterShape, charIdx, "Style", 0);
        }

        internal static bool TryResolveThemeShadow(
            VsdxDocument doc,
            VsdxPage page,
            VsdxShape shape,
            VsdxShape masterShape,
            out double offXInches,
            out double offYInches,
            out Color shadowColor)
        {
            offXInches = 0.0;
            offYInches = 0.0;
            shadowColor = Colors.Transparent;
            if (doc == null)
                return false;

            int show = GetCellInt(doc, shape, masterShape, "ShapeShdwShow", 0);
            if (show == 1) // 1 = explicit Never show shadow
                return false;

            ResolvePageThemes(doc, page, out var colorTheme, out var effectTheme);
            var activeColorTheme = colorTheme ?? doc.DefaultTheme;
            var activeEffectTheme = effectTheme ?? doc.DefaultTheme;
            if (activeEffectTheme == null || activeEffectTheme.EffectShadows.Count == 0)
                return false;

            if (IsNoThemeEffects(page, shape, masterShape, activeEffectTheme))
                return false;

            int varStyleIdx = page != null ? page.VariationStyleIndex : 0;
            int shapeVarStyle = GetCellInt(doc, shape, masterShape, "VariationStyleIndex", 65534);
            if (shapeVarStyle >= 0 && shapeVarStyle < 65534)
                varStyleIdx = shapeVarStyle;

            int varColorIdx = page != null ? page.VariationColorIndex : 0;
            int shapeVarColor = GetCellInt(doc, shape, masterShape, "VariationColorIndex", 65534);
            if (shapeVarColor >= 0 && shapeVarColor < 65534)
                varColorIdx = shapeVarColor;

            int matrixVal = GetCellInt(doc, shape, masterShape, "QuickStyleEffectsMatrix", 100);
            int effectIdx1Based = matrixVal;
            if (matrixVal >= 100 && activeEffectTheme.VariationStyles.Count > 0)
            {
                int schemeIdx = Math.Max(0, Math.Min(activeEffectTheme.VariationStyles.Count - 1, varStyleIdx));
                var scheme = activeEffectTheme.VariationStyles[schemeIdx];
                if (scheme.Count > 0)
                {
                    int slotIdx = Math.Max(0, Math.Min(scheme.Count - 1, matrixVal - 100));
                    effectIdx1Based = scheme[slotIdx].EffectIdx;
                }
            }

            if (effectIdx1Based < 1 || effectIdx1Based > activeEffectTheme.EffectShadows.Count)
                return false;

            VsdxThemeShadowSpec shadow = activeEffectTheme.EffectShadows[effectIdx1Based - 1];
            if (shadow == null || shadow.Alpha <= 1e-4)
                return false;

            bool hasBase = TryResolveQuickStyleBaseColor(doc, activeColorTheme, shape, masterShape, "QuickStyleShadowColor", varColorIdx, out Color baseCol);
            Color resolvedRgb = Colors.Black;
            if (shadow.ColorSpec != null &&
                TryResolveThemeColorSpec(shadow.ColorSpec, hasBase, hasBase ? baseCol : Colors.Black, activeColorTheme.Colors, out Color specCol))
            {
                resolvedRgb = specCol;
            }
            else if (hasBase)
            {
                resolvedRgb = baseCol;
            }

            byte alpha = (byte)Math.Max(0, Math.Min(255, Math.Round(shadow.Alpha * 255.0)));
            if (alpha == 0)
                return false;

            shadowColor = Color.FromArgb(alpha, resolvedRgb.R, resolvedRgb.G, resolvedRgb.B);

            double pageScale = page != null ? page.DrawingScaleFactor : 1.0;
            double dist = Math.Max(0.0, shadow.DistanceInches) * pageScale;
            if (dist <= 1e-5)
            {
                dist = 0.03 * pageScale;
            }
            double dirRad = shadow.DirectionDeg * Math.PI / 180.0;
            offXInches = dist * Math.Cos(dirRad);
            offYInches = -dist * Math.Sin(dirRad);
            return true;
        }

        internal static Color GetCharColor(
            VsdxDocument doc,
            VsdxPage page,
            VsdxShape shape,
            VsdxShape masterShape,
            int charIdx)
        {
            var activeTheme = ResolveColorThemeForPage(doc, page);
            Color col;
            var c = LookupIndexedRowCell(doc, shape, masterShape, true, charIdx, "Color", stopOnThemed: true);
            if (c != null && !string.IsNullOrWhiteSpace(c.Value))
            {
                col = ParseVisioColorString(doc, activeTheme, c.Value, Colors.Black);
            }
            else if (!TryResolveQuickStyleColor(doc, page, shape, masterShape, QuickStyleSlotKind.Font, out col))
            {
                col = Colors.Black;
            }

            double colorTrans = NormalizeTransparency(GetCharDouble(doc, shape, masterShape, charIdx, "ColorTrans", 0));
            if (colorTrans > 1e-4)
                col = ApplyOpacity(col, 1.0 - colorTrans);
            return col;
        }

        internal static Color ResolveColor(
            VsdxDocument doc,
            VsdxPage page,
            VsdxShape shape,
            VsdxShape masterShape,
            string cellName,
            Color fallback)
        {
            var activeTheme = ResolveColorThemeForPage(doc, page);
            var c = LookupCell(doc, shape, masterShape, cellName, stopOnThemed: true);
            if (c != null && !string.IsNullOrWhiteSpace(c.Value))
                return ParseVisioColorString(doc, activeTheme, c.Value, fallback);

            QuickStyleSlotKind? kind = null;
            if (cellName.Equals("FillForegnd", StringComparison.OrdinalIgnoreCase))
                kind = QuickStyleSlotKind.Fill;
            else if (cellName.Equals("LineColor", StringComparison.OrdinalIgnoreCase))
                kind = QuickStyleSlotKind.Line;

            if (kind.HasValue && TryResolveQuickStyleColor(doc, page, shape, masterShape, kind.Value, out var themedColor))
                return themedColor;

            // When theme is disabled/None, fall back to un-themed base StyleSheet (e.g. StyleSheet 0)
            var unthemed = LookupCell(doc, shape, masterShape, cellName, stopOnThemed: false);
            if (unthemed != null && !string.IsNullOrWhiteSpace(unthemed.Value))
                return ParseVisioColorString(doc, activeTheme, unthemed.Value, fallback);

            return fallback;
        }

        private static int? GetShapeOrMasterSchemeIndex(VsdxShape shape, VsdxShape masterShape, string cellName)
        {
            if (shape != null &&
                shape.Cells.TryGetValue(cellName, out var sc) &&
                !string.IsNullOrWhiteSpace(sc.Value) &&
                int.TryParse(sc.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int sv) &&
                sv >= 0 && sv < 65534)
            {
                return sv;
            }

            if (masterShape != null &&
                masterShape.Cells.TryGetValue(cellName, out var mc) &&
                !string.IsNullOrWhiteSpace(mc.Value) &&
                int.TryParse(mc.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int mv) &&
                mv >= 0 && mv < 65534)
            {
                return mv;
            }

            return null;
        }

        private static bool IsNoThemeEffects(
            VsdxPage page,
            VsdxShape shape,
            VsdxShape masterShape,
            VsdxTheme effectTheme)
        {
            int? shapeTheme = GetShapeOrMasterSchemeIndex(shape, masterShape, "ThemeIndex");
            int? shapeColor = GetShapeOrMasterSchemeIndex(shape, masterShape, "ColorSchemeIndex");
            int? shapeEffect = GetShapeOrMasterSchemeIndex(shape, masterShape, "EffectSchemeIndex");

            int? effTheme = shapeTheme ?? page?.ThemeIndex;
            int? effColor = shapeColor ?? page?.ColorSchemeIndex;
            int? effEffect = shapeEffect ?? page?.EffectSchemeIndex;

            if (effTheme == 0 || effColor == 0 || effEffect == 0)
                return true;

            if (effectTheme != null && effectTheme.IsNoneEffectScheme)
                return true;

            return false;
        }

        internal static bool TryResolveQuickStyleFillSpec(
            VsdxDocument doc,
            VsdxPage page,
            VsdxShape shape,
            VsdxShape masterShape,
            out VsdxThemeColorSpec styleSpec,
            out bool hasBaseColor,
            out Color baseColor,
            out VsdxTheme activeColorTheme)
        {
            return TryResolveQuickStyleCore(
                doc, page, shape, masterShape, QuickStyleSlotKind.Fill,
                out styleSpec, out hasBaseColor, out baseColor, out activeColorTheme);
        }

        private static bool TryResolveQuickStyleColor(
            VsdxDocument doc,
            VsdxPage page,
            VsdxShape shape,
            VsdxShape masterShape,
            QuickStyleSlotKind kind,
            out Color color)
        {
            color = Colors.Black;
            if (!TryResolveQuickStyleCore(
                doc, page, shape, masterShape, kind,
                out VsdxThemeColorSpec styleSpec, out bool hasBaseColor, out Color baseColor, out VsdxTheme activeColorTheme))
            {
                return false;
            }

            var themeColors = activeColorTheme.Colors;
            if (styleSpec != null)
            {
                if (!TryResolveThemeColorSpec(styleSpec, hasBaseColor, baseColor, themeColors, out color))
                    return false;

                // QuickStyleVariation bit 4 requests contrast on exposed lines.
                // Never override explicitly supplied colors or a contrasting background.
                if (kind == QuickStyleSlotKind.Line && hasBaseColor &&
                    color.R == 255 && color.G == 255 && color.B == 255 &&
                    (GetCellInt(doc, shape, masterShape, "QuickStyleVariation", 0) & 4) != 0 &&
                    string.IsNullOrEmpty(page?.BackPageId))
                    color = baseColor;
                return true;
            }

            if (hasBaseColor)
            {
                color = baseColor;
                return true;
            }
            return false;
        }

        internal static bool TryResolveThemeColorSpec(
            VsdxThemeColorSpec styleSpec,
            bool hasBaseColor,
            Color baseColor,
            Dictionary<string, string> themeColors,
            out Color color)
        {
            color = Colors.Black;
            if (styleSpec == null)
                return false;

            Color resolved;
            if (!string.IsNullOrEmpty(styleSpec.FixedHex))
            {
                resolved = ColorParser.ParseColor(styleSpec.FixedHex, hasBaseColor ? baseColor : Colors.Black);
            }
            else if (string.Equals(styleSpec.SchemeColor, "phClr", StringComparison.OrdinalIgnoreCase))
            {
                if (!hasBaseColor) return false;
                resolved = baseColor;
            }
            else if (!string.IsNullOrEmpty(styleSpec.SchemeColor) &&
                     themeColors != null &&
                     themeColors.TryGetValue(styleSpec.SchemeColor, out var fixedSlotHex))
            {
                resolved = ColorParser.ParseColor(fixedSlotHex, Colors.White);
            }
            else if (hasBaseColor)
            {
                resolved = baseColor;
            }
            else
            {
                return false;
            }

            color = ApplyThemeColorModifiers(resolved, styleSpec);
            return true;
        }

        private static bool TryResolveQuickStyleCore(
            VsdxDocument doc,
            VsdxPage page,
            VsdxShape shape,
            VsdxShape masterShape,
            QuickStyleSlotKind kind,
            out VsdxThemeColorSpec styleSpec,
            out bool hasBaseColor,
            out Color baseColor,
            out VsdxTheme activeColorTheme)
        {
            styleSpec = null;
            hasBaseColor = false;
            baseColor = Colors.Black;
            activeColorTheme = null;
            if (doc == null)
                return false;

            string qsColorCell = kind == QuickStyleSlotKind.Fill ? "QuickStyleFillColor"
                : (kind == QuickStyleSlotKind.Line ? "QuickStyleLineColor" : "QuickStyleFontColor");
            string qsMatrixCell = kind == QuickStyleSlotKind.Fill ? "QuickStyleFillMatrix"
                : (kind == QuickStyleSlotKind.Line ? "QuickStyleLineMatrix" : "QuickStyleFontMatrix");

            int varColorIdx = page != null ? page.VariationColorIndex : 0;
            int shapeVarColor = GetCellInt(doc, shape, masterShape, "VariationColorIndex", 65534);
            if (shapeVarColor >= 0 && shapeVarColor < 65534)
                varColorIdx = shapeVarColor;

            int varStyleIdx = page != null ? page.VariationStyleIndex : 0;
            int shapeVarStyle = GetCellInt(doc, shape, masterShape, "VariationStyleIndex", 65534);
            if (shapeVarStyle >= 0 && shapeVarStyle < 65534)
                varStyleIdx = shapeVarStyle;

            ResolvePageThemes(doc, page, out var colorTheme, out var effectTheme);
            activeColorTheme = colorTheme ?? doc.DefaultTheme;
            var activeEffectTheme = effectTheme ?? doc.DefaultTheme;

            if (IsNoThemeEffects(page, shape, masterShape, activeEffectTheme))
            {
                if (kind == QuickStyleSlotKind.Fill)
                {
                    int matrixVal = GetCellInt(doc, shape, masterShape, qsMatrixCell, 100);
                    int qsColorVal = GetCellInt(doc, shape, masterShape, qsColorCell, 100);
                    if (matrixVal >= 100 || matrixVal <= 3 || qsColorVal == 100 || qsColorVal == 0 || qsColorVal == 1)
                        return false;
                }
                else
                {
                    return false;
                }
            }

            hasBaseColor = TryResolveQuickStyleBaseColor(doc, activeColorTheme, shape, masterShape, qsColorCell, varColorIdx, out baseColor);
            styleSpec = LookupThemeStyleSpec(doc, activeEffectTheme, shape, masterShape, kind, qsMatrixCell, varStyleIdx);
            return styleSpec != null || hasBaseColor;
        }

        private static bool TryResolveQuickStyleBaseColor(
            VsdxDocument doc,
            VsdxTheme colorTheme,
            VsdxShape shape,
            VsdxShape masterShape,
            string qsCellName,
            int varColorIdx,
            out Color color)
        {
            color = Colors.Black;
            var qsCell = LookupCell(doc, shape, masterShape, qsCellName);
            if (qsCell == null || string.IsNullOrWhiteSpace(qsCell.Value))
                return false;

            if (!int.TryParse(qsCell.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int qsIdx))
                return false;

            var activeTheme = colorTheme ?? doc.DefaultTheme;
            var varSchemes = activeTheme.VariationColorSchemes;
            var varColors = activeTheme.VariationColors;
            var themeColors = activeTheme.Colors;

            if (qsIdx >= 100)
            {
                Dictionary<int, string> scheme;
                if (varSchemes.Count > 0)
                {
                    int idx = Math.Max(0, Math.Min(varSchemes.Count - 1, varColorIdx));
                    scheme = varSchemes[idx];
                }
                else
                {
                    scheme = varColors;
                }

                if (scheme != null && (scheme.TryGetValue(qsIdx, out var varHex) ||
                    (qsIdx >= 200 && qsIdx <= 206 && scheme.TryGetValue(qsIdx - 100, out varHex))))
                {
                    color = ColorParser.ParseColor(varHex, color);
                    return true;
                }
                return false;
            }

            string themeSlot = null;
            switch (qsIdx)
            {
                case 0: themeSlot = "dk1"; break;
                case 1: themeSlot = "lt1"; break;
                case 2: themeSlot = "accent1"; break;
                case 3: themeSlot = "accent2"; break;
                case 4: themeSlot = "accent3"; break;
                case 5: themeSlot = "accent4"; break;
                case 6: themeSlot = "accent5"; break;
                case 7: themeSlot = "accent6"; break;
                case 8: themeSlot = "lt2"; break;
                case 9: themeSlot = "dk2"; break;
                case 10: themeSlot = "hlink"; break;
                case 11: themeSlot = "folHlink"; break;
            }

            if (themeSlot != null && themeColors.TryGetValue(themeSlot, out var themeHex))
            {
                color = ColorParser.ParseColor(themeHex, color);
                return true;
            }
            return false;
        }

        private static VsdxThemeColorSpec LookupThemeStyleSpec(
            VsdxDocument doc,
            VsdxTheme effectTheme,
            VsdxShape shape,
            VsdxShape masterShape,
            QuickStyleSlotKind kind,
            string qsMatrixCell,
            int varStyleIdx)
        {
            var activeTheme = effectTheme ?? doc.DefaultTheme;
            bool isConnector = IsConnectorShape(doc, shape, masterShape);

            List<VsdxThemeColorSpec> list;
            bool usingConnectorList = false;
            if (kind == QuickStyleSlotKind.Fill)
            {
                list = activeTheme.FillStyles;
            }
            else if (kind == QuickStyleSlotKind.Line)
            {
                if (isConnector && activeTheme.ConnectorLineStyles.Count > 0)
                {
                    list = activeTheme.ConnectorLineStyles;
                    usingConnectorList = true;
                }
                else
                {
                    list = activeTheme.LineStyles;
                }
            }
            else
            {
                if (isConnector && activeTheme.ConnectorFontStyles.Count > 0)
                {
                    list = activeTheme.ConnectorFontStyles;
                    usingConnectorList = true;
                }
                else
                {
                    list = activeTheme.FontStyles;
                }
            }

            if (list.Count == 0) return null;

            var varStyles = activeTheme.VariationStyles;
            int matrixVal = GetCellInt(doc, shape, masterShape, qsMatrixCell, 100);
            int styleIndex1Based = matrixVal;
            if (matrixVal >= 100 && varStyles.Count > 0)
            {
                int schemeIdx = Math.Max(0, Math.Min(varStyles.Count - 1, varStyleIdx));
                var scheme = varStyles[schemeIdx];
                if (scheme.Count > 0)
                {
                    int slotIdx = Math.Max(0, Math.Min(scheme.Count - 1, matrixVal - 100));
                    var vs = scheme[slotIdx];
                    styleIndex1Based = kind == QuickStyleSlotKind.Fill ? vs.FillIdx
                        : (kind == QuickStyleSlotKind.Line ? vs.LineIdx : vs.FontIdx);
                }
            }

            if (usingConnectorList && styleIndex1Based >= 1 && styleIndex1Based > list.Count)
                styleIndex1Based = list.Count;

            if (styleIndex1Based < 1 || styleIndex1Based > list.Count)
                return null;

            var spec = list[styleIndex1Based - 1];

            // Avoid invisible white (lt1) text on unfilled or QuickStyleVariation=2/3 shapes
            if (kind == QuickStyleSlotKind.Font &&
                !isConnector &&
                matrixVal >= 100 &&
                spec != null &&
                string.Equals(spec.SchemeColor, "lt1", StringComparison.OrdinalIgnoreCase))
            {
                int qsVar = GetCellInt(doc, shape, masterShape, "QuickStyleVariation", 0);
                int fillPat = GetCellInt(doc, shape, masterShape, "FillPattern", 1);
                if (qsVar == 2 || qsVar == 3 || fillPat == 0)
                    spec = list[0];
            }

            return spec;
        }

        internal static Color ParseVisioColorString(
            VsdxDocument doc,
            VsdxTheme activeTheme,
            string raw,
            Color fallback)
        {
            if (string.IsNullOrWhiteSpace(raw)) return fallback;
            string s = raw.Trim();

            if (s.StartsWith("#", StringComparison.Ordinal))
                return ColorParser.ParseColor(s, fallback);

            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx))
            {
                if (doc != null && doc.ColorTable.TryGetValue(idx, out var hex))
                    return ColorParser.ParseColor(hex, fallback);
                return fallback;
            }

            var rgbMatch = RgbRegex.Match(s);
            if (rgbMatch.Success &&
                int.TryParse(rgbMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rVal) &&
                int.TryParse(rgbMatch.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int gVal) &&
                int.TryParse(rgbMatch.Groups[3].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int bVal))
            {
                byte r = (byte)Math.Max(0, Math.Min(255, rVal));
                byte g = (byte)Math.Max(0, Math.Min(255, gVal));
                byte b = (byte)Math.Max(0, Math.Min(255, bVal));
                return Color.FromRgb(r, g, b);
            }

            var hslMatch = HslRegex.Match(s);
            if (hslMatch.Success &&
                double.TryParse(hslMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double hRaw) &&
                double.TryParse(hslMatch.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double sRaw) &&
                double.TryParse(hslMatch.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double lRaw) &&
                !double.IsNaN(hRaw) && !double.IsInfinity(hRaw) &&
                !double.IsNaN(sRaw) && !double.IsInfinity(sRaw) &&
                !double.IsNaN(lRaw) && !double.IsInfinity(lRaw))
            {
                double h = Math.Max(0.0, Math.Min(1.0, (hRaw % 240.0 + 240.0) % 240.0 / 240.0));
                double sat = Math.Max(0.0, Math.Min(1.0, sRaw / 240.0));
                double l = Math.Max(0.0, Math.Min(1.0, lRaw / 240.0));
                return HslToColor(h, sat, l);
            }

            var theme = activeTheme ?? doc?.DefaultTheme;
            if (theme != null && theme.Colors.TryGetValue(s, out var themeHex))
                return ColorParser.ParseColor(themeHex, fallback);

            if (doc?.DefaultTheme != null && !ReferenceEquals(theme, doc.DefaultTheme) &&
                doc.DefaultTheme.Colors.TryGetValue(s, out var fallbackThemeHex))
            {
                return ColorParser.ParseColor(fallbackThemeHex, fallback);
            }

            return fallback;
        }

        internal static Color ApplyOpacity(Color c, double opacity)
        {
            if (double.IsNaN(opacity) || double.IsInfinity(opacity))
                return c;
            byte a = (byte)Math.Max(0, Math.Min(255, Math.Round(c.A * opacity)));
            return Color.FromArgb(a, c.R, c.G, c.B);
        }

        private static Color ApplyThemeColorModifiers(Color c, VsdxThemeColorSpec spec)
        {
            if (spec == null) return c;
            double r = c.R / 255.0;
            double g = c.G / 255.0;
            double b = c.B / 255.0;

            if (spec.Tint.HasValue || spec.Shade.HasValue)
            {
                double lr = SrgbToLinear(r);
                double lg = SrgbToLinear(g);
                double lb = SrgbToLinear(b);

                if (spec.Tint.HasValue)
                {
                    double t = Math.Max(0.0, Math.Min(1.0, spec.Tint.Value));
                    lr = lr * t + (1.0 - t);
                    lg = lg * t + (1.0 - t);
                    lb = lb * t + (1.0 - t);
                }
                if (spec.Shade.HasValue)
                {
                    double s = Math.Max(0.0, Math.Min(1.0, spec.Shade.Value));
                    lr *= s;
                    lg *= s;
                    lb *= s;
                }

                r = LinearToSrgb(lr);
                g = LinearToSrgb(lg);
                b = LinearToSrgb(lb);
            }

            if (spec.SatMod.HasValue || spec.LumMod.HasValue || spec.LumOff.HasValue)
            {
                RgbToHsl(r, g, b, out double h, out double sat, out double lum);
                if (spec.SatMod.HasValue) sat = Math.Max(0.0, Math.Min(1.0, sat * spec.SatMod.Value));
                if (spec.LumMod.HasValue) lum = Math.Max(0.0, Math.Min(1.0, lum * spec.LumMod.Value));
                if (spec.LumOff.HasValue) lum = Math.Max(0.0, Math.Min(1.0, lum + spec.LumOff.Value));
                var modCol = HslToColor(h, sat, lum);
                return Color.FromArgb(c.A, modCol.R, modCol.G, modCol.B);
            }

            return Color.FromArgb(
                c.A,
                (byte)Math.Max(0, Math.Min(255, Math.Round(r * 255.0))),
                (byte)Math.Max(0, Math.Min(255, Math.Round(g * 255.0))),
                (byte)Math.Max(0, Math.Min(255, Math.Round(b * 255.0))));
        }

        private static double SrgbToLinear(double srgb)
        {
            double v = Math.Max(0.0, Math.Min(1.0, srgb));
            return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        private static double LinearToSrgb(double linear)
        {
            double v = Math.Max(0.0, Math.Min(1.0, linear));
            return v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1.0 / 2.4) - 0.055;
        }

        private static void RgbToHsl(double r, double g, double b, out double h, out double s, out double l)
        {
            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            l = (max + min) * 0.5;
            if (Math.Abs(max - min) < 1e-6)
            {
                h = 0;
                s = 0;
                return;
            }
            double d = max - min;
            s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
            if (max == r) h = ((g - b) / d + (g < b ? 6.0 : 0.0)) / 6.0;
            else if (max == g) h = ((b - r) / d + 2.0) / 6.0;
            else h = ((r - g) / d + 4.0) / 6.0;
        }

        private static Color HslToColor(double h, double s, double l)
        {
            double r, g, b;
            if (s < 1e-6)
            {
                r = g = b = l;
            }
            else
            {
                double q = l < 0.5 ? l * (1 + s) : l + s - l * s;
                double p = 2 * l - q;
                r = HueToRgb(p, q, h + 1.0 / 3.0);
                g = HueToRgb(p, q, h);
                b = HueToRgb(p, q, h - 1.0 / 3.0);
            }
            return Color.FromRgb((byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));
        }

        private static double HueToRgb(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6.0) return p + (q - p) * 6 * t;
            if (t < 1.0 / 2.0) return q;
            if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6;
            return p;
        }
    }
}
