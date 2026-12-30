using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows.Media;
using System.Xml;
using System.Xml.Linq;
using EddxViewer.Models;
using EddxViewer.Shared;

namespace EddxViewer.Parsing
{
    internal static class ThemeParser
    {
        internal static void ParseThemes(
            ZipArchiveEntry themeEntry,
            EddxDocument document,
            Dictionary<string, EddxTheme> themesByName,
            HashSet<string> mediaPaths = null)
        {
            if (themeEntry == null || document == null || themeEntry.Length == 0)
                return;

            try
            {
                var xdoc = EddxParser.LoadEntryXmlSafe(themeEntry);
                var root = xdoc.Root;
                if (root == null)
                    return;

                var themeElements = root.Name.LocalName == "Theme"
                    ? new List<XElement>(1) { root }
                    : root.Elements("Theme").ToList();

                EddxTheme defaultTheme = null;
                int fallbackIdx = 0;
                for (int i = 0; i < themeElements.Count; i++)
                {
                    var themeEl = themeElements[i];
                    var theme = ParseSingleTheme(themeEl, fallbackIdx++, mediaPaths);
                    if (theme == null)
                        continue;

                    if (!string.IsNullOrWhiteSpace(theme.Id))
                        document.ThemesById[theme.Id] = theme;

                    string name = EddxParser.Attr(themeEl, "Name");
                    if (themesByName != null && !string.IsNullOrWhiteSpace(name))
                    {
                        themesByName[name] = theme;
                        if (!document.ThemesById.ContainsKey(name))
                            document.ThemesById[name] = theme;
                    }

                    if (document.Theme == null)
                        document.Theme = theme;

                    if (defaultTheme == null && EddxParser.ParseBool(EddxParser.Attr(themeEl, "Default"), false))
                        defaultTheme = theme;
                }

                if (defaultTheme != null)
                    document.Theme = defaultTheme;
            }
            catch (Exception ex) when (
                !PackageLoadBudget.IsBudgetExceededException(ex) &&
                (ex is XmlException || ex is InvalidDataException || ex is IOException || ex is FormatException))
            {
                AppLogger.LogWarning("ThemeParser.ParseThemes", "Ignoring malformed theme XML: " + ex.Message);
            }
        }

        internal static EddxTheme ParseSingleTheme(
            XElement themeEl,
            int fallbackIndex,
            HashSet<string> mediaPaths = null)
        {
            if (themeEl == null)
                return null;

            string id = EddxParser.Attr(themeEl, "ID") ?? EddxParser.Attr(themeEl, "Id");
            string name = EddxParser.Attr(themeEl, "Name");
            var theme = new EddxTheme
            {
                Id = !string.IsNullOrWhiteSpace(id)
                    ? id
                    : (!string.IsNullOrWhiteSpace(name) ? name : fallbackIndex.ToString(CultureInfo.InvariantCulture))
            };

            // Seed standard theme slots: 1 = White, 2 = Black
            theme.ColorScheme[1] = "#ffffffff";
            theme.ColorScheme[2] = "#ff000000";

            ParseThemeColors(themeEl.Element("ThemeColor"), theme);
            ApplyDirectThemeBackground(themeEl, theme);
            ParseThemeEffects(themeEl.Element("ThemeEffect"), theme, mediaPaths);
            ParseThemeConnector(themeEl.Element("ThemeConnector"), theme, mediaPaths);
            ParseThemeTextDefaults(themeEl.Element("ThemeText"), theme);

            return theme;
        }

        private static void ParseThemeColors(XElement themeColorEl, EddxTheme theme)
        {
            if (themeColorEl == null)
                return;

            // Legacy v7/v8 attributes on <ThemeColor>:
            // 1=White, 2=Black, 3=Background, 4=Fill, 5=Line, 6..13=Accent1..Accent8
            SetSchemeAttr(theme.ColorScheme, 1, EddxParser.Attr(themeColorEl, "White"));
            SetSchemeAttr(theme.ColorScheme, 2, EddxParser.Attr(themeColorEl, "Black"));

            string bgAttr = EddxParser.Attr(themeColorEl, "Background") ?? EddxParser.Attr(themeColorEl, "BackgndColor");
            SetSchemeAttr(theme.ColorScheme, 3, bgAttr);
            if (!string.IsNullOrWhiteSpace(bgAttr) && !IsTransparentColor(bgAttr))
                theme.BackgroundColor = bgAttr;

            SetSchemeAttr(theme.ColorScheme, 4, EddxParser.Attr(themeColorEl, "Fill"));
            SetSchemeAttr(theme.ColorScheme, 5, EddxParser.Attr(themeColorEl, "Line"));

            var colorSchemes = themeColorEl.Elements("ColorScheme").ToList();
            if (colorSchemes.Count > 0)
            {
                // Modern v9~v15 <ColorScheme Accent1..Accent12>:
                // ThemeColor index mapping: 1=White, 2=Black, 3=Accent1, 4=Accent2, ...
                var primaryScheme = colorSchemes[0];
                for (int a = 1; a <= 12; a++)
                {
                    string acc = EddxParser.Attr(primaryScheme, "Accent" + a.ToString(CultureInfo.InvariantCulture));
                    if (!string.IsNullOrWhiteSpace(acc))
                        theme.ColorScheme[a + 2] = acc;
                }

                string csBg = EddxParser.Attr(primaryScheme, "Background") ?? EddxParser.Attr(primaryScheme, "BackgndColor");
                if (!string.IsNullOrWhiteSpace(csBg) && !IsTransparentColor(csBg))
                    theme.BackgroundColor = csBg;
            }
            else
            {
                for (int a = 1; a <= 8; a++)
                {
                    string acc = EddxParser.Attr(themeColorEl, "Accent" + a.ToString(CultureInfo.InvariantCulture));
                    if (!string.IsNullOrWhiteSpace(acc))
                        theme.ColorScheme[a + 5] = acc;
                }
            }

            string legacyTextColor = EddxParser.Attr(themeColorEl, "Text");
            if (!string.IsNullOrWhiteSpace(legacyTextColor))
                theme.DefaultTextColor = legacyTextColor;

            var tcBgEl = themeColorEl.Element("BackgndColor") ?? themeColorEl.Element("Background");
            string tcBgColor = ReadColor(tcBgEl, theme);
            if (!string.IsNullOrWhiteSpace(tcBgColor) && !IsTransparentColor(tcBgColor))
                theme.BackgroundColor = tcBgColor;
        }

        private static void ApplyDirectThemeBackground(XElement themeEl, EddxTheme theme)
        {
            var directBgEl = themeEl.Element("BackgndColor") ?? themeEl.Element("Background");
            if (directBgEl != null)
            {
                string bg = ReadColor(directBgEl, theme);
                if (!string.IsNullOrWhiteSpace(bg) && !IsTransparentColor(bg))
                    theme.BackgroundColor = bg;
            }
            else
            {
                string directBgAttr = EddxParser.Attr(themeEl, "BackgndColor") ?? EddxParser.Attr(themeEl, "BackgroundColor");
                if (!string.IsNullOrWhiteSpace(directBgAttr) && !IsTransparentColor(directBgAttr))
                    theme.BackgroundColor = directBgAttr;
            }
        }

        private static void ParseThemeEffects(XElement effEl, EddxTheme theme, HashSet<string> mediaPaths)
        {
            if (effEl == null)
                return;

            foreach (var sfEl in effEl.Elements("ShapeFormat"))
            {
                theme.ShapeFormats.Add(new EddxShapeFormat
                {
                    Fill = ShapeXmlParser.ParseFill(sfEl.Element("FillFormat"), theme, mediaPaths),
                    Line = ShapeXmlParser.ParseLine(sfEl.Element("LineFormat"), theme, mediaPaths),
                    Shadow = ShapeXmlParser.ParseShadow(sfEl.Element("EffectFormat")?.Element("Shadow"), theme)
                });
            }
        }

        private static void ParseThemeConnector(XElement connContainer, EddxTheme theme, HashSet<string> mediaPaths)
        {
            if (connContainer == null)
                return;

            var connLineEl = connContainer.Element("ConnectorScheme")?.Element("LineFormat")
                             ?? connContainer.Element("LineFormat");
            if (connLineEl != null)
                theme.ConnectorLine = ShapeXmlParser.ParseLine(connLineEl, theme, mediaPaths);
        }

        private static void ParseThemeTextDefaults(XElement txtEl, EddxTheme theme)
        {
            if (txtEl == null)
                return;

            string col = ReadColor(txtEl.Element("Color"), theme);
            if (!string.IsNullOrWhiteSpace(col))
                theme.DefaultTextColor = col;

            var chEl = txtEl.Element("Character");
            if (chEl != null)
            {
                string family = EddxParser.Attr(chEl, "Family");
                if (!string.IsNullOrWhiteSpace(family))
                    theme.DefaultFontFamily = family;

                double parsedSize = EddxParser.ParseDouble(EddxParser.Attr(chEl, "Size"), theme.DefaultFontSize);
                if (parsedSize > 0)
                    theme.DefaultFontSize = parsedSize;
            }

            // Legacy v7/v8 <TextFormat> inside <ThemeText>
            var legacyTf = txtEl.Element("TextFormat");
            if (legacyTf != null)
            {
                string ff = EddxParser.ElemV(legacyTf, "FontFamily");
                if (!string.IsNullOrWhiteSpace(ff))
                    theme.DefaultFontFamily = ff;

                double fh = EddxParser.ParseDouble(EddxParser.ElemV(legacyTf, "FontHeight"), -1);
                if (fh > 0)
                    theme.DefaultFontSize = fh;

                string tfCol = ReadColor(legacyTf.Element("Color"), theme);
                if (!string.IsNullOrWhiteSpace(tfCol))
                    theme.DefaultTextColor = tfCol;
            }
        }

        internal static string ReadColor(XElement colorEl, EddxTheme theme)
        {
            if (colorEl == null)
                return null;

            string raw = EddxParser.Attr(colorEl, "V");
            if (string.IsNullOrWhiteSpace(raw))
                raw = EddxParser.Attr(colorEl, "Value");
            if (string.IsNullOrWhiteSpace(raw) && !colorEl.HasElements)
                raw = colorEl.Value?.Trim();

            if (!string.IsNullOrWhiteSpace(raw))
                return raw;

            // Resolve from ThemeColor + Tint/Shade when explicit V/Value is missing
            int themeColorIdx = EddxParser.ParseInt(EddxParser.Attr(colorEl, "ThemeColor"), -1);
            string baseColor = null;
            if (themeColorIdx >= 0 && theme != null && theme.ColorScheme.TryGetValue(themeColorIdx, out var schemeCol))
            {
                baseColor = schemeCol;
            }
            else if (!string.IsNullOrWhiteSpace(EddxParser.Attr(colorEl, "Ref")))
            {
                baseColor = EddxParser.Attr(colorEl, "Ref");
            }
            else if (themeColorIdx == 1)
            {
                baseColor = "#ffffffff";
            }
            else if (themeColorIdx == 2)
            {
                baseColor = "#ff000000";
            }

            if (string.IsNullOrWhiteSpace(baseColor))
                return null;

            double tint = EddxParser.ParseDouble(EddxParser.Attr(colorEl, "Tint"), 0);
            double shade = EddxParser.ParseDouble(EddxParser.Attr(colorEl, "Shade"), 0);
            if (Math.Abs(tint) > 0.001 || Math.Abs(shade) > 0.001)
                return ApplyTintShade(baseColor, tint, shade);

            return baseColor;
        }

        internal static string ApplyTintShade(string hexColor, double tint, double shade)
        {
            if (!ColorParser.TryParseHexArgb(hexColor, out Color parsed))
                return hexColor;

            double dr = parsed.R;
            double dg = parsed.G;
            double db = parsed.B;

            if (tint > 0)
            {
                double t = Math.Max(0.0, Math.Min(1.0, tint > 1.0 ? tint / 100.0 : tint));
                dr += (255.0 - dr) * t;
                dg += (255.0 - dg) * t;
                db += (255.0 - db) * t;
            }

            if (shade > 0)
            {
                double s = Math.Max(0.0, Math.Min(1.0, shade > 1.0 ? shade / 100.0 : shade));
                dr *= (1.0 - s);
                dg *= (1.0 - s);
                db *= (1.0 - s);
            }

            byte nr = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(dr)));
            byte ng = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(dg)));
            byte nb = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(db)));
            return string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}{3:X2}", parsed.A, nr, ng, nb);
        }

        internal static bool IsTransparentColor(string hex)
        {
            return ColorParser.TryParseHexArgb(hex, out Color color) && color.A == 0;
        }

        private static void SetSchemeAttr(Dictionary<int, string> scheme, int index, string value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                scheme[index] = value;
        }
    }
}
