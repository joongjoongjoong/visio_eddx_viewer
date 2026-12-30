using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using EddxViewer.Models;
using EddxViewer.Shared;

namespace EddxViewer.Parsing
{
    internal static class ShapeXmlParser
    {
        internal const int MaxShapeNestingDepth = 64;
        internal const double MaxPageSizeDip = 1e5;

        private static readonly Regex Dim2DRegex = new Regex(
            @"^\s*\d+(?:\.\d+)?\s*(?:mm|cm|m|in|ft|px)?\s*[x×\*]\s*\d+(?:\.\d+)?\s*(?:mm|cm|m|in|ft|px)?\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex Dim1DRegex = new Regex(
            @"^\s*\d+(?:\.\d+)?\s*(?:mm|cm|m|in|ft|px)\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal static EddxPage ParsePage(
            XElement root,
            int index,
            EddxDocument document,
            Dictionary<string, EddxTheme> themesByName,
            HashSet<string> mediaPaths = null)
        {
            if (root == null)
                return null;

            EddxTheme resolvedTheme = ResolvePageTheme(root, index, document, themesByName, mediaPaths, out string pageThemeId);

            var page = new EddxPage
            {
                Index = index,
                Id = EddxParser.Attr(root, "ID"),
                Name = EddxParser.Attr(root, "Name") ?? EddxParser.Attr(root, "NameU") ?? ("Page-" + (index + 1).ToString(CultureInfo.InvariantCulture)),
                PageThemeId = pageThemeId,
                Theme = resolvedTheme,
                DocumentMediaByPath = document?.DocumentMediaByPath
            };

            var pageWmEl = root.Element("WaterMark");
            page.Watermark = pageWmEl != null
                ? ParseWatermark(pageWmEl, resolvedTheme)
                : document?.Watermark;

            ApplyPagePropertiesAndLayout(root, page);
            ApplyPageBackground(root, page, resolvedTheme, mediaPaths);

            // Modern <Layers><Layer .../></Layers>
            var layersEl = root.Element("Layers");
            if (layersEl != null)
            {
                foreach (var le in layersEl.Elements("Layer"))
                    RegisterLayer(page, le);
            }

            // Legacy v7.x~v8.x direct <Layer> children under <Page> with nested <Shape> elements
            foreach (var le in root.Elements("Layer"))
            {
                ParseLegacyLayer(le, page, resolvedTheme, mediaPaths, depth: 0);
            }

            // Modern direct <Shape> children under <Page>
            foreach (var shEl in root.Elements("Shape"))
            {
                EddxViewer.Shared.RenderJob.Check();
                var sh = ParseShape(shEl, resolvedTheme, null, mediaPaths, page.GlobalScale, depth: 0);
                if (sh != null)
                    page.Shapes.Add(sh);
            }

            return page;
        }

        private static EddxTheme ResolvePageTheme(
            XElement root,
            int index,
            EddxDocument document,
            Dictionary<string, EddxTheme> themesByName,
            HashSet<string> mediaPaths,
            out string pageThemeId)
        {
            var pageThemeEl = root.Element("Theme");
            pageThemeId = EddxParser.Attr(pageThemeEl, "ID") ?? EddxParser.Attr(pageThemeEl, "Id");
            string pageThemeName = EddxParser.Attr(pageThemeEl, "Name");
            EddxTheme resolvedTheme = null;

            if (!string.IsNullOrWhiteSpace(pageThemeId) &&
                document != null &&
                document.ThemesById.TryGetValue(pageThemeId, out var byId))
            {
                resolvedTheme = byId;
            }
            else if (!string.IsNullOrWhiteSpace(pageThemeName) &&
                     themesByName != null &&
                     themesByName.TryGetValue(pageThemeName, out var byName))
            {
                resolvedTheme = byName;
            }
            else if (pageThemeEl != null &&
                     (pageThemeEl.Element("ThemeEffect") != null || pageThemeEl.Element("ThemeColor") != null))
            {
                resolvedTheme = ThemeParser.ParseSingleTheme(pageThemeEl, index, mediaPaths);
            }

            return resolvedTheme ?? document?.Theme;
        }

        private static void ApplyPagePropertiesAndLayout(XElement root, EddxPage page)
        {
            var props = root.Element("PageProps");
            if (props != null)
            {
                page.Width = EddxParser.ParseDouble(EddxParser.ElemV(props, "Width"), 793.701);
                page.Height = EddxParser.ParseDouble(EddxParser.ElemV(props, "Height"), 1122.52);
                if (double.IsNaN(page.Width) || double.IsInfinity(page.Width) || page.Width <= 0 || page.Width > MaxPageSizeDip)
                {
                    if (page.Width > MaxPageSizeDip)
                    {
                        AppLogger.LogWarning("ShapeXmlParser.ApplyPagePropertiesAndLayout", "Page width exceeded maximum DIP bound; falling back to default.");
                    }
                    page.Width = 793.701;
                }
                if (double.IsNaN(page.Height) || double.IsInfinity(page.Height) || page.Height <= 0 || page.Height > MaxPageSizeDip)
                {
                    if (page.Height > MaxPageSizeDip)
                    {
                        AppLogger.LogWarning("ShapeXmlParser.ApplyPagePropertiesAndLayout", "Page height exceeded maximum DIP bound; falling back to default.");
                    }
                    page.Height = 1122.52;
                }

                double pageGs = EddxParser.ParseDouble(EddxParser.ElemV(props, "GlobalScale"), 1.0);
                if (pageGs <= 1e-6)
                    pageGs = 1.0;
                page.GlobalScale = pageGs;
            }

            var layoutEl = root.Element("Layout");
            if (layoutEl != null)
            {
                page.HpDispMode = EddxParser.ParseInt(EddxParser.ElemV(layoutEl, "HpDispMode"), 1);
                page.JumpMode = EddxParser.ParseInt(EddxParser.ElemV(layoutEl, "JumpMode"), 0);
                page.JumpStyle = EddxParser.ParseInt(EddxParser.ElemV(layoutEl, "JumpStyle"), 0);
                page.JumpSize = Math.Max(2.0, EddxParser.ParseDouble(EddxParser.ElemV(layoutEl, "JumpSize"), 6.0));
            }
        }

        private static void ApplyPageBackground(
            XElement root,
            EddxPage page,
            EddxTheme resolvedTheme,
            HashSet<string> mediaPaths)
        {
            page.BgFromTheme = EddxParser.ParseBool(EddxParser.ElemV(root, "BGFromTheme"), false);

            var fillEl = root.Element("FillFormat");
            var props = root.Element("PageProps");
            if (fillEl != null)
            {
                page.BackgroundFill = ParseFill(fillEl, resolvedTheme, mediaPaths);
            }
            else if (props != null)
            {
                // Legacy v7/v8 <PageProps><BackColor>#FFFFFFFF</BackColor></PageProps>
                string legacyBack = ThemeParser.ReadColor(props.Element("BackColor"), resolvedTheme);
                if (!string.IsNullOrWhiteSpace(legacyBack) && !ThemeParser.IsTransparentColor(legacyBack))
                {
                    page.BackgroundFill = new EddxFill
                    {
                        Kind = FillKind.Solid,
                        Color = legacyBack
                    };
                }
            }

            if (page.BgFromTheme &&
                (page.BackgroundFill == null || page.BackgroundFill.Kind == FillKind.None) &&
                resolvedTheme != null &&
                !string.IsNullOrWhiteSpace(resolvedTheme.BackgroundColor) &&
                !ThemeParser.IsTransparentColor(resolvedTheme.BackgroundColor))
            {
                page.BackgroundFill = new EddxFill
                {
                    Kind = FillKind.Solid,
                    Color = resolvedTheme.BackgroundColor
                };
            }
        }

        internal static EddxWatermark ParseWatermark(XElement wmEl, EddxTheme theme)
        {
            if (wmEl == null)
                return null;

            string rawType = EddxParser.Attr(wmEl, "Type") ?? EddxParser.ElemV(wmEl, "Type") ?? "None";
            WatermarkKind kind = EddxWatermark.ParseWatermarkKind(rawType);
            string normalizedType = kind != WatermarkKind.None ||
                                    string.Equals(rawType, "0", StringComparison.Ordinal) ||
                                    string.Equals(rawType, "None", StringComparison.OrdinalIgnoreCase)
                ? EddxWatermark.FormatWatermarkKind(kind)
                : rawType;

            double fontSize = EddxParser.ParseDouble(
                EddxParser.Attr(wmEl, "FontSize") ?? EddxParser.Attr(wmEl, "Size") ??
                EddxParser.ElemV(wmEl, "FontSize") ?? EddxParser.ElemV(wmEl, "Size"),
                36.0);
            if (fontSize <= 0)
                fontSize = 36.0;

            return new EddxWatermark
            {
                Type = normalizedType,
                Text = EddxParser.Attr(wmEl, "Text") ?? EddxParser.ElemV(wmEl, "Text") ?? EddxParser.ElemV(wmEl, "Content"),
                FontFamily = EddxParser.Attr(wmEl, "FontFamily") ?? EddxParser.Attr(wmEl, "Font") ??
                             EddxParser.ElemV(wmEl, "FontFamily") ?? EddxParser.ElemV(wmEl, "Font") ?? "Arial",
                FontSize = fontSize,
                Color = ThemeParser.ReadColor(wmEl.Element("Color"), theme) ?? EddxParser.Attr(wmEl, "Color") ?? "#26000000",
                Angle = EddxParser.ParseDouble(
                    EddxParser.Attr(wmEl, "Angle") ?? EddxParser.Attr(wmEl, "Rotation") ?? EddxParser.ElemV(wmEl, "Angle"),
                    -45.0),
                Transparency = EddxParser.ParseDouble(
                    EddxParser.Attr(wmEl, "Transparency") ?? EddxParser.ElemV(wmEl, "Transparency"),
                    50.0),
                Tile = EddxParser.ParseBool(
                    EddxParser.Attr(wmEl, "Tile") ?? EddxParser.Attr(wmEl, "Tiled") ??
                    EddxParser.Attr(wmEl, "IsTile") ?? EddxParser.ElemV(wmEl, "Tile"),
                    false),
                ImageResId = EddxParser.Attr(wmEl, "Res") ?? EddxParser.Attr(wmEl, "ImageResId") ??
                             EddxParser.Attr(wmEl, "Image") ?? EddxParser.Attr(wmEl.Element("Data"), "Res") ??
                             EddxParser.ElemV(wmEl, "Res")
            };
        }

        private static EddxLayer RegisterLayer(EddxPage page, XElement layerEl)
        {
            var layer = new EddxLayer
            {
                Id = EddxParser.ParseInt(EddxParser.Attr(layerEl, "ID"), 0),
                Name = EddxParser.Attr(layerEl, "Name") ?? EddxParser.Attr(layerEl, "NameU") ?? string.Empty,
                Invisible = EddxParser.ParseBool(EddxParser.Attr(layerEl, "Invisible"), false),
                IsBackground = EddxParser.ParseBool(EddxParser.Attr(layerEl, "Background"), false)
            };
            page.Layers[layer.Id] = layer;
            return layer;
        }

        private static void ParseLegacyLayer(
            XElement layerEl,
            EddxPage page,
            EddxTheme theme,
            HashSet<string> mediaPaths,
            int depth)
        {
            if (depth > MaxShapeNestingDepth)
            {
                AppLogger.LogWarning("ShapeXmlParser.ParseLegacyLayer", "Legacy layer nesting exceeded MaxShapeNestingDepth.");
                return;
            }

            var layer = RegisterLayer(page, layerEl);

            foreach (var child in layerEl.Elements())
            {
                if (child.Name.LocalName == "Shape")
                {
                    var sh = ParseShape(child, theme, layer.Id, mediaPaths, page.GlobalScale, depth: 0);
                    if (sh != null)
                        page.Shapes.Add(sh);
                }
                else if (child.Name.LocalName == "Layer")
                {
                    ParseLegacyLayer(child, page, theme, mediaPaths, depth + 1);
                }
            }
        }

        internal static EddxShape ParseShape(
            XElement el,
            EddxTheme theme,
            int? inheritedLayerId = null,
            HashSet<string> mediaPaths = null,
            double pageGlobalScale = 1.0,
            int depth = 0)
        {
            if (el == null)
                return null;

            if (depth > MaxShapeNestingDepth)
            {
                AppLogger.LogWarning(
                    "ShapeXmlParser.ParseShape",
                    "Shape recursion exceeded MaxShapeNestingDepth (" + MaxShapeNestingDepth.ToString(CultureInfo.InvariantCulture) + "); truncating deep subtree.");
                return null;
            }

            var shape = CreateBaseShapeAndLayers(el, inheritedLayerId);
            ApplyShapeMetadata(el, shape);
            ApplyShapeFormatting(el, shape, theme, mediaPaths);
            ApplyShapeContent(el, shape, theme, mediaPaths);
            ApplyShapeGlobalScaleAndChildren(el, shape, theme, inheritedLayerId, mediaPaths, pageGlobalScale, depth);

            return shape;
        }

        private static EddxShape CreateBaseShapeAndLayers(XElement el, int? inheritedLayerId)
        {
            string layerAttr = EddxParser.Attr(el, "Layer");
            bool wordWrap = EddxParser.ParseBool(EddxParser.ElemV(el, "WordWrap"), true);
            string isWrapRaw = EddxParser.ElemV(el, "isWrapText");
            if (!string.IsNullOrWhiteSpace(isWrapRaw) && !EddxParser.ParseBool(isWrapRaw, true))
                wordWrap = false;

            var shape = new EddxShape
            {
                Id = EddxParser.Attr(el, "ID"),
                Type = EddxParser.Attr(el, "Type") ?? "Shape",
                Name = EddxParser.Attr(el, "Name") ?? EddxParser.Attr(el, "NameU") ?? string.Empty,
                LayerId = !string.IsNullOrWhiteSpace(layerAttr)
                    ? EddxParser.ParseInt(layerAttr, inheritedLayerId ?? 0)
                    : (inheritedLayerId ?? 0),
                ShapeStyleId = EddxParser.ParseInt(EddxParser.ElemV(el, "ShapeStyle"), 0),
                WordWrap = wordWrap,
                TextAdjustSize = EddxParser.ParseBool(EddxParser.ElemV(el, "TextAdjustSize"), false),
                WrapWidth = EddxParser.ParseDouble(EddxParser.ElemV(el, "WrapWidth"), 0)
            };

            if (!string.IsNullOrWhiteSpace(layerAttr))
            {
                foreach (string part in layerAttr.Split(';'))
                {
                    if (int.TryParse(part.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int lid))
                        shape.LayerIds.Add(lid);
                }
                if (shape.LayerIds.Count > 0)
                    shape.LayerId = shape.LayerIds[0];
            }
            else if (inheritedLayerId.HasValue)
            {
                shape.LayerIds.Add(inheritedLayerId.Value);
            }

            return shape;
        }

        private static void ApplyShapeMetadata(XElement el, EddxShape shape)
        {
            var connLayout = el.Element("ConnectorLayout");
            if (connLayout != null)
            {
                shape.IgnoreJump = EddxParser.ParseBool(
                    EddxParser.Attr(connLayout, "IgnoreJump") ?? EddxParser.ElemV(connLayout, "IgnoreJump"),
                    false);
            }

            var misc = el.Element("Misc");
            if (misc != null)
            {
                shape.Hidden = EddxParser.ParseBool(EddxParser.ElemV(misc, "HideShape"), false);
                shape.HideText = EddxParser.ParseBool(EddxParser.ElemV(misc, "HideText"), false);
                shape.ObjectType = EddxParser.ParseInt(EddxParser.ElemV(misc, "ObjectType"), (int)ShapeObjectKind.Default);
            }

            var showItemSizeEl = el.Element("ShowItemSize");
            if (showItemSizeEl != null)
            {
                string sisRaw = EddxParser.Attr(showItemSizeEl, "V") ?? EddxParser.Attr(showItemSizeEl, "Value") ?? showItemSizeEl.Value;
                if (!string.IsNullOrWhiteSpace(sisRaw))
                    shape.ShowItemSize = EddxParser.ParseBool(sisRaw, false);
            }

            var groupPropsEl = el.Element("GroupProps");
            if (groupPropsEl != null)
            {
                shape.GroupSelectMode = EddxParser.ParseInt(
                    EddxParser.ElemV(groupPropsEl, "SelectMode"),
                    (int)GroupSelectModeKind.Normal);
            }

            shape.Transform = ParseTransform(el.Element("Transform"));

            var conPts = el.Element("ConPoints");
            if (conPts != null)
            {
                shape.HasConPoints = true;
                shape.BeginX = EddxParser.ParseDouble(EddxParser.ElemV(conPts, "BeginX"), 0);
                shape.BeginY = EddxParser.ParseDouble(EddxParser.ElemV(conPts, "BeginY"), 0);
                shape.EndX = EddxParser.ParseDouble(EddxParser.ElemV(conPts, "EndX"), 0);
                shape.EndY = EddxParser.ParseDouble(EddxParser.ElemV(conPts, "EndY"), 0);
            }
        }

        private static void ApplyShapeFormatting(
            XElement el,
            EddxShape shape,
            EddxTheme theme,
            HashSet<string> mediaPaths)
        {
            var fmt = el.Element("ShapeFormat");
            if (fmt != null)
            {
                var fillEl = fmt.Element("FillFormat");
                if (fillEl != null)
                    shape.Fill = ParseFill(fillEl, theme, mediaPaths);

                var lineEl = fmt.Element("LineFormat");
                if (lineEl != null)
                    shape.Line = ParseLine(lineEl, theme, mediaPaths);

                var shadowEl = fmt.Element("EffectFormat")?.Element("Shadow");
                if (shadowEl != null)
                    shape.Shadow = ParseShadow(shadowEl, theme);
            }

            // Inherit deep-cloned theme styles when explicit FillFormat/LineFormat is omitted (ARCH-05)
            if (theme == null)
                return;

            bool isConn = string.Equals(shape.Type, "ConnectLine", StringComparison.OrdinalIgnoreCase);
            bool isUnstyledImage = string.Equals(shape.Type, "Image", StringComparison.OrdinalIgnoreCase) && shape.ShapeStyleId <= 0;
            bool isSpecial = string.Equals(shape.Type, "Mark", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(shape.Type, "Gantt", StringComparison.OrdinalIgnoreCase);

            if (isConn && shape.Line == null && theme.ConnectorLine != null)
            {
                shape.Line = theme.ConnectorLine.Clone();
            }
            else if (!isConn && !isUnstyledImage && !isSpecial && theme.ShapeFormats.Count > 0 && (shape.Fill == null || shape.Line == null))
            {
                int idx = shape.ShapeStyleId > 0
                    ? Math.Min(theme.ShapeFormats.Count - 1, shape.ShapeStyleId - 1)
                    : 0;
                var tf = theme.ShapeFormats[idx];
                if (shape.Fill == null && tf.Fill != null)
                    shape.Fill = tf.Fill.Clone();
                if (shape.Line == null && tf.Line != null)
                    shape.Line = tf.Line.Clone();
                if (shape.Shadow == null && tf.Shadow != null)
                    shape.Shadow = tf.Shadow.Clone();
            }
        }

        private static void ApplyShapeContent(
            XElement el,
            EddxShape shape,
            EddxTheme theme,
            HashSet<string> mediaPaths)
        {
            var geomsEl = el.Element("Geometries");
            if (geomsEl != null)
            {
                foreach (var gEl in geomsEl.Elements("Geometry"))
                {
                    var geom = ParseGeometry(gEl);
                    if (geom != null)
                        shape.Geometries.Add(geom);
                }
            }

            if (string.Equals(shape.Type, "VerticalText", StringComparison.OrdinalIgnoreCase))
            {
                shape.VerticalSvg = el.Element("SVGText")?.Value;
                shape.VerticalHtml = el.Element("HtmlText")?.Value;
            }

            var textsEl = el.Element("Texts");
            if (textsEl != null)
            {
                foreach (var tEl in textsEl.Elements("Text"))
                {
                    var txt = ParseText(tEl, shape, theme);
                    if (txt != null)
                        shape.Texts.Add(txt);
                }
            }

            var dataEl = el.Element("Data");
            if (dataEl != null)
                shape.ImageResId = EddxParser.Attr(dataEl, "Res");

            var imgFmtEl = el.Element("ImageFormat");
            if (imgFmtEl != null)
            {
                shape.ImageTransparency = EddxParser.ParseDouble(
                    EddxParser.Attr(imgFmtEl, "Transparency") ?? EddxParser.ElemV(imgFmtEl, "Transparency"), 0);
                shape.ImageBrightness = EddxParser.ParseDouble(
                    EddxParser.Attr(imgFmtEl, "Brightness") ?? EddxParser.ElemV(imgFmtEl, "Brightness"), 0);
                shape.ImageContrast = EddxParser.ParseDouble(
                    EddxParser.Attr(imgFmtEl, "Contrast") ?? EddxParser.ElemV(imgFmtEl, "Contrast"), 0);
            }

            var markEl = el.Element("MarkData");
            if (markEl != null)
            {
                shape.MarkName = EddxParser.Attr(markEl, "Name") ?? EddxParser.ElemV(markEl, "Name");
                shape.MarkGroupName = EddxParser.Attr(markEl, "GroupName") ?? EddxParser.ElemV(markEl, "GroupName");
            }

            if (string.Equals(shape.Type, "Gantt", StringComparison.OrdinalIgnoreCase) ||
                el.Element("GanttTasks") != null ||
                el.Element("GanttColumns") != null)
            {
                shape.Gantt = GanttParser.ParseGantt(el, shape, theme);
            }

            if (string.Equals(shape.Type, "EDChart", StringComparison.OrdinalIgnoreCase) ||
                el.Element("ChartDataSheet") != null ||
                el.Element("ChartOption") != null)
            {
                shape.Chart = EdChartParser.ParseEDChart(el);
            }

            var tableCellsEl = el.Element("TableCells");
            if (tableCellsEl != null)
            {
                foreach (var tcEl in tableCellsEl.Elements("TableCell"))
                {
                    var cell = TableCellParser.ParseTableCell(tcEl, theme, mediaPaths);
                    if (cell != null)
                        shape.TableCells.Add(cell);
                }
            }
        }

        private static void ApplyShapeGlobalScaleAndChildren(
            XElement el,
            EddxShape shape,
            EddxTheme theme,
            int? inheritedLayerId,
            HashSet<string> mediaPaths,
            double pageGlobalScale,
            int depth)
        {
            double shapeGs = EddxParser.ParseDouble(EddxParser.ElemV(el, "GlobalScale"), pageGlobalScale);
            if (shapeGs <= 1e-6)
                shapeGs = pageGlobalScale;
            if (pageGlobalScale > 1e-6 && Math.Abs(shapeGs - pageGlobalScale) > 1e-6)
            {
                ApplyGlobalScaleToShapeOwnCoords(shape, shapeGs / pageGlobalScale);
            }

            var shapesContainer = el.Element("Shapes");
            var childElements = shapesContainer != null ? shapesContainer.Elements("Shape") : el.Elements("Shape");
            if (!childElements.Any())
                return;

            if (depth >= MaxShapeNestingDepth)
            {
                AppLogger.LogWarning(
                    "ShapeXmlParser.ParseShape",
                    "Maximum shape nesting depth (" + MaxShapeNestingDepth.ToString(CultureInfo.InvariantCulture) + ") reached; skipping nested children.");
                return;
            }

            int? childDefaultLayer = shape.LayerIds.Count > 0 ? shape.LayerIds[0] : inheritedLayerId;
            foreach (var childEl in childElements)
            {
                var child = ParseShape(childEl, theme, childDefaultLayer, mediaPaths, pageGlobalScale, depth + 1);
                if (child != null)
                    shape.Children.Add(child);
            }
        }

        private static void ApplyGlobalScaleToShapeOwnCoords(EddxShape shape, double scale)
        {
            if (shape == null || double.IsNaN(scale) || double.IsInfinity(scale) || scale <= 1e-9 || Math.Abs(scale - 1.0) <= 1e-9)
                return;

            ScaleTransformCoords(shape.Transform, scale);

            if (shape.HasConPoints)
            {
                shape.BeginX *= scale;
                shape.BeginY *= scale;
                shape.EndX *= scale;
                shape.EndY *= scale;
            }

            for (int gi = 0; gi < shape.Geometries.Count; gi++)
            {
                var geom = shape.Geometries[gi];
                if (geom == null)
                    continue;

                for (int ci = 0; ci < geom.Commands.Count; ci++)
                {
                    var cmd = geom.Commands[ci];
                    switch (cmd.Kind)
                    {
                        case PathCommandKind.MoveTo:
                        case PathCommandKind.LineTo:
                        case PathCommandKind.CurveTo:
                        case PathCommandKind.Ellipse:
                        case PathCommandKind.InfiniteLine:
                            cmd.X *= scale;
                            cmd.Y *= scale;
                            cmd.A *= scale;
                            cmd.B *= scale;
                            cmd.C *= scale;
                            cmd.D *= scale;
                            break;
                        case PathCommandKind.EllipseArcTo2:
                            cmd.X *= scale;
                            cmd.Y *= scale;
                            cmd.A *= scale;
                            cmd.B *= scale;
                            break;
                        case PathCommandKind.EllipseArcTo:
                            cmd.X *= scale;
                            cmd.Y *= scale;
                            cmd.A *= scale;
                            cmd.B *= scale;
                            cmd.E *= scale;
                            cmd.F *= scale;
                            break;
                        case PathCommandKind.ArcTo:
                            cmd.X *= scale;
                            cmd.Y *= scale;
                            cmd.A *= scale;
                            break;
                    }
                }
            }

            for (int ti = 0; ti < shape.Texts.Count; ti++)
            {
                if (shape.Texts[ti] != null)
                    ScaleTransformCoords(shape.Texts[ti].Transform, scale);
            }

            for (int ci = 0; ci < shape.TableCells.Count; ci++)
            {
                var cell = shape.TableCells[ci];
                if (cell == null)
                    continue;
                cell.X *= scale;
                cell.Y *= scale;
                cell.Width *= scale;
                cell.Height *= scale;
                if (cell.Text != null)
                    ScaleTransformCoords(cell.Text.Transform, scale);
            }
        }

        private static void ScaleTransformCoords(EddxTransform transform, double scale)
        {
            if (transform == null)
                return;

            transform.Width *= scale;
            transform.Height *= scale;
            transform.GPinX *= scale;
            transform.GPinY *= scale;
            transform.PinX *= scale;
            transform.PinY *= scale;
            transform.LocPinX *= scale;
            transform.LocPinY *= scale;
        }

        internal static EddxTransform ParseTransform(XElement tr)
        {
            var t = new EddxTransform();
            if (tr == null)
                return t;

            t.Width = EddxParser.ParseDouble(EddxParser.ElemV(tr, "Width"), 0);
            t.Height = EddxParser.ParseDouble(EddxParser.ElemV(tr, "Height"), 0);
            t.Angle = EddxParser.ParseDouble(EddxParser.ElemV(tr, "Angle"), 0);
            t.GPinX = EddxParser.ParseDouble(EddxParser.ElemV(tr, "GPinX"), 0);
            t.GPinY = EddxParser.ParseDouble(EddxParser.ElemV(tr, "GPinY"), 0);

            string pinXRaw = EddxParser.ElemV(tr, "PinX");
            string pinYRaw = EddxParser.ElemV(tr, "PinY");
            if (!string.IsNullOrWhiteSpace(pinXRaw) || !string.IsNullOrWhiteSpace(pinYRaw))
            {
                t.HasLocalPin = true;
                t.PinX = EddxParser.ParseDouble(pinXRaw, t.GPinX);
                t.PinY = EddxParser.ParseDouble(pinYRaw, t.GPinY);
            }

            t.LocPinX = EddxParser.ParseDouble(EddxParser.ElemV(tr, "LocPinX"), 0);
            t.LocPinY = EddxParser.ParseDouble(EddxParser.ElemV(tr, "LocPinY"), 0);
            t.FlipX = EddxParser.ParseBool(EddxParser.ElemV(tr, "FlipX"), false);
            t.FlipY = EddxParser.ParseBool(EddxParser.ElemV(tr, "FlipY"), false);
            return t;
        }

        internal static EddxFill ParseFill(
            XElement el,
            EddxTheme theme = null,
            HashSet<string> mediaPaths = null)
        {
            if (el == null)
                return null;

            double rawFocusX = EddxParser.ParseDouble(EddxParser.Attr(el, "FocusX"), 50.0);
            double rawFocusY = EddxParser.ParseDouble(EddxParser.Attr(el, "FocusY"), 50.0);
            double fx = rawFocusX > 1.001 ? rawFocusX / 100.0 : rawFocusX;
            double fy = rawFocusY > 1.001 ? rawFocusY / 100.0 : rawFocusY;

            string textureResId = EddxParser.Attr(el, "Res") ?? EddxParser.Attr(el, "TextureResId") ??
                                  EddxParser.Attr(el.Element("Data"), "Res") ?? EddxParser.Attr(el.Element("Image"), "Res");
            string rawTexturePath = EddxParser.Attr(el, "Path") ?? EddxParser.Attr(el, "Image") ?? EddxParser.Attr(el, "File") ??
                                    EddxParser.ElemV(el, "Path") ?? EddxParser.ElemV(el, "Image");
            int textureId = EddxParser.ParseInt(
                EddxParser.Attr(el, "ID") ?? EddxParser.Attr(el, "TextureID") ?? EddxParser.ElemV(el, "ID"),
                0);

            string normalizedTexturePath = null;
            if (!string.IsNullOrWhiteSpace(rawTexturePath))
            {
                normalizedTexturePath = EddxParser.NormalizeTexturePackagePath(rawTexturePath);
                if (!string.IsNullOrEmpty(normalizedTexturePath) && mediaPaths != null)
                {
                    mediaPaths.Add(normalizedTexturePath);
                }
            }

            var fill = new EddxFill
            {
                Type = EddxParser.Attr(el, "Type") ?? "None",
                GradientType = EddxParser.Attr(el, "GradientType") ?? "Linear",
                Direction = EddxParser.ParseDouble(EddxParser.Attr(el, "Direction"), 0),
                FocusX = Math.Max(0.0, Math.Min(1.0, fx)),
                FocusY = Math.Max(0.0, Math.Min(1.0, fy)),
                HatchStyle = EddxParser.ParseInt(EddxParser.Attr(el, "Style"), 0),
                TextureResId = textureResId,
                TexturePath = normalizedTexturePath ?? rawTexturePath,
                TextureId = textureId,
                Transparency = EddxParser.ParseDouble(
                    EddxParser.Attr(el, "Transparency") ?? EddxParser.ElemV(el, "Transparency"),
                    0)
            };

            var colorEl = el.Element("Color");
            if (colorEl != null)
                fill.Color = ThemeParser.ReadColor(colorEl, theme);

            var foreEl = el.Element("ForeColor");
            if (foreEl != null)
                fill.ForeColor = ThemeParser.ReadColor(foreEl, theme);

            var backEl = el.Element("BackColor");
            if (backEl != null)
                fill.BackColor = ThemeParser.ReadColor(backEl, theme);

            foreach (var stopEl in el.Elements("Stop"))
            {
                var stopColorEl = stopEl.Element("Color");
                string offsetRaw = EddxParser.Attr(stopEl, "Offset") ?? EddxParser.ElemV(stopEl, "Offset");
                fill.Stops.Add(new EddxGradientStop
                {
                    Offset = EddxParser.ParseDouble(offsetRaw, 0),
                    Color = stopColorEl != null ? ThemeParser.ReadColor(stopColorEl, theme) : EddxParser.Attr(stopEl, "Color")
                });
            }

            return fill;
        }

        internal static string ExtractPrimaryFillColor(EddxFill fill)
        {
            if (fill == null || fill.Kind == FillKind.None)
                return null;
            if (!string.IsNullOrWhiteSpace(fill.Color))
                return fill.Color;
            if (fill.Stops.Count > 0)
            {
                var mid = fill.Stops[fill.Stops.Count / 2];
                if (!string.IsNullOrWhiteSpace(mid.Color))
                    return mid.Color;
                if (!string.IsNullOrWhiteSpace(fill.Stops[0].Color))
                    return fill.Stops[0].Color;
            }
            return fill.ForeColor;
        }

        internal static EddxLine ParseLine(
            XElement el,
            EddxTheme theme = null,
            HashSet<string> mediaPaths = null)
        {
            if (el == null)
                return null;

            string rawLineCap = EddxParser.ElemV(el, "LineCap");
            LineCapKind capKind = EddxLine.ParseLineCapKind(rawLineCap);

            double weight = EddxParser.ParseDouble(EddxParser.ElemV(el, "LineWeight"), 1.0);
            if (weight < 0)
                weight = 0;

            var line = new EddxLine
            {
                Weight = weight,
                CapKind = capKind,
                Rounding = Math.Max(0.0, EddxParser.ParseDouble(EddxParser.ElemV(el, "Rounding"), 0.0)),
                CompoundType = EddxParser.ParseInt(EddxParser.ElemV(el, "CompoundType"), (int)LineCompoundKind.Single)
            };

            if (!string.IsNullOrWhiteSpace(rawLineCap) &&
                !string.Equals(rawLineCap, "0", StringComparison.Ordinal) &&
                !string.Equals(rawLineCap, "1", StringComparison.Ordinal) &&
                !string.Equals(rawLineCap, "2", StringComparison.Ordinal) &&
                capKind == LineCapKind.Flat &&
                !string.Equals(rawLineCap, "Flat", StringComparison.OrdinalIgnoreCase))
            {
                line.LineCap = rawLineCap;
            }

            var patEl = el.Element("LinePattern");
            if (patEl != null)
            {
                string patRaw = EddxParser.Attr(patEl, "ID");
                if (string.IsNullOrWhiteSpace(patRaw))
                    patRaw = EddxParser.ElemV(el, "LinePattern") ?? EddxParser.ElemV(patEl, "ID");
                line.PatternId = EddxParser.ParseInt(patRaw, 1);
            }

            var beginArrow = el.Element("BeginArrow");
            if (beginArrow != null)
            {
                line.BeginArrowId = EddxParser.ParseInt(EddxParser.Attr(beginArrow, "ID") ?? EddxParser.ElemV(beginArrow, "ID"), 0);
                line.BeginArrowSize = EddxParser.ParseInt(EddxParser.Attr(beginArrow, "Size") ?? EddxParser.ElemV(beginArrow, "Size"), 4);
            }
            else
            {
                line.BeginArrowId = EddxParser.ParseInt(EddxParser.ElemV(el, "BeginArrowID"), 0);
                line.BeginArrowSize = EddxParser.ParseInt(EddxParser.ElemV(el, "BeginArrowSize"), 4);
            }

            var endArrow = el.Element("EndArrow");
            if (endArrow != null)
            {
                line.EndArrowId = EddxParser.ParseInt(EddxParser.Attr(endArrow, "ID") ?? EddxParser.ElemV(endArrow, "ID"), 0);
                line.EndArrowSize = EddxParser.ParseInt(EddxParser.Attr(endArrow, "Size") ?? EddxParser.ElemV(endArrow, "Size"), 4);
            }
            else
            {
                line.EndArrowId = EddxParser.ParseInt(EddxParser.ElemV(el, "EndArrowID"), 0);
                line.EndArrowSize = EddxParser.ParseInt(EddxParser.ElemV(el, "EndArrowSize"), 4);
            }

            var lineFill = el.Element("LineFill");
            if (lineFill != null)
                line.Fill = ParseFill(lineFill, theme, mediaPaths);

            return line;
        }

        internal static EddxShadow ParseShadow(XElement el, EddxTheme theme = null)
        {
            if (el == null)
                return null;

            int mode = EddxParser.ParseInt(EddxParser.Attr(el, "Mode") ?? EddxParser.ElemV(el, "Mode"), 0);
            if (mode == 0)
                return null;

            double rawScale = EddxParser.ParseDouble(EddxParser.Attr(el, "Scale") ?? EddxParser.ElemV(el, "Scale"), 100.0);
            double scale = (rawScale > 0 && rawScale <= 2.0)
                ? rawScale * 100.0
                : (rawScale > 0 ? rawScale : 100.0);

            return new EddxShadow
            {
                Mode = mode,
                OffsetX = EddxParser.ParseDouble(EddxParser.Attr(el, "OffsetX") ?? EddxParser.ElemV(el, "OffsetX"), 2),
                OffsetY = EddxParser.ParseDouble(EddxParser.Attr(el, "OffsetY") ?? EddxParser.ElemV(el, "OffsetY"), 2),
                Blur = Math.Max(0.0, EddxParser.ParseDouble(EddxParser.Attr(el, "Blur") ?? EddxParser.ElemV(el, "Blur"), 3)),
                Scale = scale,
                Angle = EddxParser.ParseDouble(EddxParser.Attr(el, "Angle") ?? EddxParser.ElemV(el, "Angle"), 0),
                Color = ThemeParser.ReadColor(el.Element("Color"), theme) ?? EddxParser.Attr(el, "Color") ?? "#40000000"
            };
        }

        internal static EddxGeometry ParseGeometry(XElement gEl)
        {
            if (gEl == null)
                return null;

            var geom = new EddxGeometry
            {
                NoFill = EddxParser.ParseBool(EddxParser.ElemV(gEl, "NoFill"), false),
                NoLine = EddxParser.ParseBool(EddxParser.ElemV(gEl, "NoLine"), false),
                Closed = EddxParser.ParseBool(EddxParser.ElemV(gEl, "Closed"), false),
                NoShow = EddxParser.ParseBool(EddxParser.ElemV(gEl, "NoShow"), false)
            };

            foreach (var child in gEl.Elements())
            {
                PathCommandKind kind;
                switch (child.Name.LocalName)
                {
                    case "MoveTo": kind = PathCommandKind.MoveTo; break;
                    case "LineTo": kind = PathCommandKind.LineTo; break;
                    case "CurveTo": kind = PathCommandKind.CurveTo; break;
                    case "EllipseArcTo2": kind = PathCommandKind.EllipseArcTo2; break;
                    case "EllipseArcTo": kind = PathCommandKind.EllipseArcTo; break;
                    case "Ellipse": kind = PathCommandKind.Ellipse; break;
                    case "ArcTo": kind = PathCommandKind.ArcTo; break;
                    case "InfiniteLine": kind = PathCommandKind.InfiniteLine; break;
                    default: continue;
                }

                geom.Commands.Add(new EddxPathCommand
                {
                    Kind = kind,
                    X = EddxParser.ParseDouble(EddxParser.ElemV(child, "X"), 0),
                    Y = EddxParser.ParseDouble(EddxParser.ElemV(child, "Y"), 0),
                    A = EddxParser.ParseDouble(EddxParser.ElemV(child, "A"), 0),
                    B = EddxParser.ParseDouble(EddxParser.ElemV(child, "B"), 0),
                    C = EddxParser.ParseDouble(EddxParser.ElemV(child, "C"), 0),
                    D = EddxParser.ParseDouble(EddxParser.ElemV(child, "D"), 0),
                    E = EddxParser.ParseDouble(EddxParser.ElemV(child, "E"), 0),
                    F = EddxParser.ParseDouble(EddxParser.ElemV(child, "F"), 0)
                });
            }

            return geom;
        }

        internal static EddxText ParseText(XElement tEl, EddxShape shape, EddxTheme theme)
        {
            if (tEl == null)
                return null;

            var tb = tEl.Element("TextBlock");
            EddxText text = tb != null
                ? ParseTextBlock(tb, theme)
                : RtfTextParser.ParseLegacyRtfText(tEl, theme);

            if (text == null)
                return null;

            text.ExtendMode = EddxParser.ParseInt(EddxParser.Attr(tEl, "ExtendMode"), (int)TextExtendModeFlags.None);
            text.WordWrap = shape == null || shape.WordWrap;
            text.TextAdjustSize = EddxParser.ParseBool(
                EddxParser.Attr(tEl, "TextAdjustSize") ?? EddxParser.Attr(tb, "TextAdjustSize"),
                shape != null && shape.TextAdjustSize);
            text.WrapWidth = EddxParser.ParseDouble(
                EddxParser.Attr(tEl, "WrapWidth") ?? EddxParser.Attr(tb, "WrapWidth"),
                shape != null ? shape.WrapWidth : 0);

            var trEl = tEl.Element("Transform");
            if (trEl != null)
            {
                text.Transform = ParseTransform(trEl);
                var gpinYEl = trEl.Element("GPinY");
                string gpinYFormula = gpinYEl != null ? EddxParser.Attr(gpinYEl, "F") : null;
                if (!string.IsNullOrEmpty(gpinYFormula) &&
                    gpinYFormula.IndexOf("Height+TEXTHEIGHT(", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    text.IsAutoItemSizeText = true;
                }
            }
            else
            {
                double w = EddxParser.ParseDouble(EddxParser.Attr(tEl, "Width"), 0);
                double h = EddxParser.ParseDouble(EddxParser.Attr(tEl, "Height"), 0);
                double x = EddxParser.ParseDouble(EddxParser.Attr(tEl, "X"), 0);
                double y = EddxParser.ParseDouble(EddxParser.Attr(tEl, "Y"), 0);
                text.Transform = new EddxTransform
                {
                    Width = w,
                    Height = h,
                    GPinX = x + w * 0.5,
                    GPinY = y + h * 0.5,
                    LocPinX = w * 0.5,
                    LocPinY = h * 0.5
                };
            }

            if (!text.IsAutoItemSizeText &&
                shape != null &&
                shape.ShowItemSize == false &&
                shape.ObjectKind != ShapeObjectKind.Dimension)
            {
                string plain = GetEddxTextPlainString(text);
                if (!string.IsNullOrEmpty(plain))
                {
                    if (Dim2DRegex.IsMatch(plain))
                    {
                        text.IsAutoItemSizeText = true;
                    }
                    else if (Dim1DRegex.IsMatch(plain) &&
                             ((text.ExtendFlags & (TextExtendModeFlags.AutoDimHorizontal | TextExtendModeFlags.AutoDimVertical)) != 0 ||
                              string.Equals(shape.Type, "FloorPlanWall", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(shape.Type, "FloorPlanDoor", StringComparison.OrdinalIgnoreCase)))
                    {
                        text.IsAutoItemSizeText = true;
                    }
                }
            }

            return text;
        }

        private static string GetEddxTextPlainString(EddxText text)
        {
            if (text == null || text.Paragraphs.Count == 0)
                return string.Empty;

            var sb = new StringBuilder();
            for (int pi = 0; pi < text.Paragraphs.Count; pi++)
            {
                if (pi > 0)
                    sb.Append(' ');
                var para = text.Paragraphs[pi];
                for (int ri = 0; ri < para.Runs.Count; ri++)
                {
                    if (!string.IsNullOrEmpty(para.Runs[ri].Text))
                        sb.Append(para.Runs[ri].Text);
                }
            }
            return sb.ToString().Trim();
        }

        internal static EddxText ParseTextBlock(XElement tb, EddxTheme theme)
        {
            if (tb == null)
                return null;

            string fallbackColor = theme?.DefaultTextColor ?? "#ff000000";
            string fallbackFamily = theme?.DefaultFontFamily ?? "Arial";
            double fallbackSize = (theme != null && theme.DefaultFontSize > 0) ? theme.DefaultFontSize : 10.0;

            double tabStop = EddxParser.ParseDouble(EddxParser.Attr(tb, "TabStop"), 35.0);
            if (tabStop <= 0)
                tabStop = 35.0;

            var text = new EddxText
            {
                VAlign = EddxParser.Attr(tb, "VAlign") ?? "Center",
                DefaultColor = ThemeParser.ReadColor(tb.Element("Color"), theme) ?? fallbackColor,
                TabStop = tabStop
            };

            var margins = tb.Element("Margins");
            if (margins != null)
            {
                text.MarginLeft = EddxParser.ParseDouble(EddxParser.Attr(margins, "Left"), 2);
                text.MarginRight = EddxParser.ParseDouble(EddxParser.Attr(margins, "Right"), 2);
                text.MarginTop = EddxParser.ParseDouble(EddxParser.Attr(margins, "Top"), 2);
                text.MarginBottom = EddxParser.ParseDouble(EddxParser.Attr(margins, "Bottom"), 2);
            }

            foreach (var chEl in tb.Elements("Character"))
            {
                double size = EddxParser.ParseDouble(EddxParser.Attr(chEl, "Size"), fallbackSize);
                if (size <= 0)
                    size = fallbackSize;

                var cs = new EddxCharStyle
                {
                    Index = EddxParser.ParseInt(EddxParser.Attr(chEl, "IX"), 0),
                    Family = EddxParser.Attr(chEl, "Family") ?? fallbackFamily,
                    Size = size,
                    Color = EddxParser.Attr(chEl, "Color") ?? text.DefaultColor,
                    Style = EddxParser.ParseInt(EddxParser.Attr(chEl, "Style"), (int)CharStyleFlags.None),
                    Pos = EddxParser.ParseInt(EddxParser.Attr(chEl, "Pos"), (int)CharPosKind.Normal),
                    BkColor = EddxParser.Attr(chEl, "BkColor")
                };
                text.CharStyles[cs.Index] = cs;
            }

            foreach (var pEl in tb.Elements("Paragraph"))
            {
                var ps = new EddxParaStyle
                {
                    Index = EddxParser.ParseInt(EddxParser.Attr(pEl, "IX"), 0),
                    Align = EddxParser.ParseInt(EddxParser.Attr(pEl, "Align"), 4),
                    SpLine = EddxParser.ParseDouble(EddxParser.Attr(pEl, "SpLine"), 100),
                    IndLeft = EddxParser.ParseDouble(EddxParser.Attr(pEl, "IndLeft"), 0),
                    IndRight = EddxParser.ParseDouble(EddxParser.Attr(pEl, "IndRight"), 0),
                    IndFirst = EddxParser.ParseDouble(EddxParser.Attr(pEl, "IndFirst"), 0),
                    SpaceBefore = EddxParser.ParseDouble(EddxParser.Attr(pEl, "SpaceBefore"), 0),
                    SpaceAfter = EddxParser.ParseDouble(EddxParser.Attr(pEl, "SpaceAfter"), 0)
                };
                text.ParaStyles[ps.Index] = ps;
            }

            foreach (var lEl in tb.Elements("List"))
            {
                var ls = new EddxListStyle
                {
                    Index = EddxParser.ParseInt(EddxParser.Attr(lEl, "IX"), 0),
                    Bullet = EddxParser.ParseInt(EddxParser.Attr(lEl, "Bullet"), (int)ListBulletKind.Disc),
                    Indent = EddxParser.ParseInt(EddxParser.Attr(lEl, "Indent"), 1)
                };
                text.ListStyles[ls.Index] = ls;
            }

            var textEl = tb.Element("Text");
            if (textEl != null)
            {
                foreach (var ppEl in textEl.Elements("pp"))
                {
                    string lxAttr = EddxParser.Attr(ppEl, "LX");
                    var para = new EddxTextParagraph
                    {
                        ParaStyleIndex = EddxParser.ParseInt(EddxParser.Attr(ppEl, "PX"), 0),
                        DefaultCharStyleIndex = EddxParser.ParseInt(EddxParser.Attr(ppEl, "CX"), 0),
                        ListStyleIndex = !string.IsNullOrWhiteSpace(lxAttr) ? EddxParser.ParseInt(lxAttr, -1) : -1
                    };

                    EnumerateTextBlockParagraphRuns(
                        ppEl,
                        para.DefaultCharStyleIndex,
                        (cx, runText) => para.Runs.Add(EddxTextRun.Create(cx, runText)));

                    text.Paragraphs.Add(para);
                }
            }

            return text;
        }

        internal static string ExtractTextBlockPlainText(XElement tb)
        {
            var textEl = tb?.Element("Text");
            if (textEl == null)
                return string.Empty;

            var sb = new StringBuilder();
            bool firstPara = true;
            foreach (var ppEl in textEl.Elements("pp"))
            {
                if (!firstPara)
                    sb.Append('\n');
                firstPara = false;

                EnumerateTextBlockParagraphRuns(
                    ppEl,
                    defaultCharStyleIndex: 0,
                    (_, runText) => sb.Append(runText));
            }

            return sb.ToString();
        }

        private static void EnumerateTextBlockParagraphRuns(
            XElement ppEl,
            int defaultCharStyleIndex,
            Action<int, string> onRun)
        {
            if (ppEl == null || onRun == null)
                return;

            bool hasTpSiblings = ppEl.Elements("tp").Any();
            bool anyChildNode = false;

            foreach (var node in ppEl.Nodes())
            {
                if (node is XElement childEl && childEl.Name.LocalName == "tp")
                {
                    anyChildNode = true;
                    int cx = EddxParser.ParseInt(EddxParser.Attr(childEl, "CX"), defaultCharStyleIndex);
                    onRun(cx, EddxTextRun.NormalizeText(childEl.Value));
                }
                else if (node is XText xt && !string.IsNullOrEmpty(xt.Value))
                {
                    if (!hasTpSiblings || xt.Value.IndexOf('\n') < 0)
                    {
                        anyChildNode = true;
                        onRun(defaultCharStyleIndex, EddxTextRun.NormalizeText(xt.Value));
                    }
                }
            }

            if (!anyChildNode && !string.IsNullOrEmpty(ppEl.Value))
            {
                onRun(defaultCharStyleIndex, EddxTextRun.NormalizeText(ppEl.Value));
            }
        }
    }
}
