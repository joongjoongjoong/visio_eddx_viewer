using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EddxViewer.Models;
using EddxViewer.Shared;

namespace EddxViewer.Rendering
{
    internal static class WpfBrushPenFactory
    {
        internal const double CosmeticHairlineWeight = 0.5;

        private static readonly double[] LargeBlurSpreadFactors = { 1.2, 0.85, 0.52, 0.24, 0.0 };
        private static readonly double[] SmallBlurSpreadFactors = { 0.95, 0.45, 0.0 };
        private static readonly double[] LargeBlurWeights = { 0.09, 0.14, 0.20, 0.26, 0.31 };
        private static readonly double[] SmallBlurWeights = { 0.20, 0.34, 0.46 };

        private const long AdjustedImageCacheMaxBytes = 64L * 1024L * 1024L;

        private static readonly LruCache<AdjustedImageKey, BitmapSource> AdjustedImageCache =
            new LruCache<AdjustedImageKey, BitmapSource>(32, AdjustedImageCacheMaxBytes, RenderResourceCache.EstimateImageSourceBytes);

        internal static long AdjustedImageCacheMaxBytesLimit => AdjustedImageCache.MaxTotalWeight;

        private static readonly LruCache<GradientBrushKey, Brush> GradientBrushCache =
            new LruCache<GradientBrushKey, Brush>(512);

        private static readonly LruCache<HatchBrushKey, DrawingBrush> HatchBrushCache =
            new LruCache<HatchBrushKey, DrawingBrush>(256);

        internal static void ClearDocumentCaches()
        {
            AdjustedImageCache.Clear();
        }

        internal static RectangleGeometry CreateFrozenRectGeometry(Rect rect, double radiusX = 0.0, double radiusY = 0.0)
        {
            double safeRx = GeometryHelper.IsFinite(radiusX) && radiusX > 0.0 ? radiusX : 0.0;
            double safeRy = GeometryHelper.IsFinite(radiusY) && radiusY > 0.0 ? radiusY : 0.0;
            var rg = new RectangleGeometry(rect, safeRx, safeRy);
            rg.Freeze();
            return rg;
        }

        internal static MatrixTransform CreateFrozenMatrixTransform(Matrix matrix)
        {
            var mt = new MatrixTransform(matrix);
            mt.Freeze();
            return mt;
        }

        internal static RotateTransform CreateFrozenRotateTransform(double angle, double centerX, double centerY)
        {
            var rt = new RotateTransform(
                TextLayoutHelper.SafeNum(angle),
                TextLayoutHelper.SafeNum(centerX),
                TextLayoutHelper.SafeNum(centerY));
            rt.Freeze();
            return rt;
        }

        internal static ScaleTransform CreateFrozenScaleTransform(double scaleX, double scaleY, double centerX, double centerY)
        {
            var st = new ScaleTransform(
                TextLayoutHelper.SafeNum(scaleX, 1.0),
                TextLayoutHelper.SafeNum(scaleY, 1.0),
                TextLayoutHelper.SafeNum(centerX),
                TextLayoutHelper.SafeNum(centerY));
            st.Freeze();
            return st;
        }

        internal static TranslateTransform CreateFrozenTranslateTransform(double offsetX, double offsetY)
        {
            var tt = new TranslateTransform(TextLayoutHelper.SafeNum(offsetX), TextLayoutHelper.SafeNum(offsetY));
            tt.Freeze();
            return tt;
        }

        internal static Color ApplyTransparency(Color color, double transparency)
        {
            if (double.IsNaN(transparency) || double.IsInfinity(transparency) || transparency <= 0.01)
                return color;
            double factor = TextLayoutHelper.Clamp(1.0 - transparency / 100.0, 0.0, 1.0);
            byte a = (byte)Math.Round(color.A * factor);
            return Color.FromArgb(a, color.R, color.G, color.B);
        }

        internal static Color DarkenColor(Color c, double factor)
        {
            return Color.FromArgb(
                c.A,
                (byte)TextLayoutHelper.Clamp(Math.Round(c.R * factor), 0, 255),
                (byte)TextLayoutHelper.Clamp(Math.Round(c.G * factor), 0, 255),
                (byte)TextLayoutHelper.Clamp(Math.Round(c.B * factor), 0, 255));
        }

        internal static Pen CreateSolidPen(
            Color color,
            double thickness,
            PenLineCap cap = PenLineCap.Flat,
            PenLineJoin join = PenLineJoin.Round)
        {
            double safeThickness = (double.IsNaN(thickness) || double.IsInfinity(thickness) || thickness <= 0.0)
                ? CosmeticHairlineWeight
                : thickness;
            return RenderResourceCache.GetFrozenSolidPen(color, safeThickness, cap, join);
        }

        internal static Color GetLineColor(EddxLine line)
        {
            if (line?.Fill == null)
                return Colors.Black;
            if (!string.IsNullOrEmpty(line.Fill.Color))
                return ApplyTransparency(ColorParser.ParseColor(line.Fill.Color, Colors.Black), line.Fill.Transparency);
            if (line.Fill.Stops.Count > 0)
                return ApplyTransparency(ColorParser.ParseColor(line.Fill.Stops[0].Color, Colors.Black), line.Fill.Transparency);
            return Colors.Black;
        }

        internal static Pen CreatePen(EddxLine line, EddxPage page = null)
        {
            if (line == null || !GeometryHelper.IsFinite(line.Weight) || line.Weight < 0)
                return null;

            // In EDDX, NoLine and the line fill control visibility. Pattern 0
            // draws a solid outline like pattern 1, including on connectors.
            var brush = CreateFillBrush(line.Fill, page);
            if (brush == null)
                return null;

            double width = EddxStrokeStyle.EffectiveWidth(line.Weight, line.PatternId);
            if (width > 0)
                return CreatePenWithThickness(line, brush, width);

            // A cosmetic dash has flat ends even for Square line caps.
            return EddxHairlines.Mark(CreatePenWithThickness(line, brush, 1.0, cosmetic: true));
        }

        internal static Pen CreatePenWithThickness(EddxLine line, Brush brush, double thickness,
            bool forceSolidDash = false, bool cosmetic = false)
        {
            double width = GeometryHelper.IsFinite(thickness) && thickness > 0.0
                ? thickness : CosmeticHairlineWeight;
            PenLineCap cap = line?.CapKind == LineCapKind.Round ? PenLineCap.Round
                : line?.CapKind == LineCapKind.Square ? PenLineCap.Square : PenLineCap.Flat;
            PenLineCap dashCap = cosmetic ? PenLineCap.Flat : cap;
            double[] dashes = !forceSolidDash && line != null
                ? EddxStrokeStyle.Pattern(line.PatternId, cosmetic) : null;

            if (brush is SolidColorBrush solid)
            {
                return dashes == null
                    ? RenderResourceCache.GetFrozenSolidPen(solid.Color, width, cap, PenLineJoin.Round)
                    : RenderResourceCache.GetFrozenDashedPen(solid.Color, width, dashes, 0.0, cap, dashCap, PenLineJoin.Round);
            }

            var pen = new Pen(brush, width)
            {
                LineJoin = PenLineJoin.Round,
                StartLineCap = cap,
                EndLineCap = cap,
                DashCap = dashCap
            };
            if (dashes != null)
                pen.DashStyle = RenderResourceCache.GetFrozenDashStyle(dashes, 0.0);
            pen.Freeze();
            return pen;
        }

        internal static Brush CreateFillBrush(EddxFill fill, EddxPage page = null)
        {
            if (fill == null || fill.Kind == FillKind.None)
                return null;

            double transp = TextLayoutHelper.SafeNum(fill.Transparency, 0.0);

            switch (fill.Kind)
            {
                case FillKind.Solid:
                {
                    var c = ApplyTransparency(ColorParser.ParseColor(fill.Color, Colors.Transparent), transp);
                    return c.A == 0 ? null : RenderResourceCache.GetFrozenBrush(c);
                }

                case FillKind.Gradient:
                    return CreateGradientBrush(fill, transp);

                case FillKind.Hatch:
                    return CreateHatchBrush(fill, transp);

                case FillKind.Texture:
                case FillKind.Picture:
                    return CreateTextureOrPictureBrush(fill, page, transp);

                default:
                    return null;
            }
        }

        private static Brush CreateGradientBrush(EddxFill fill, double transp)
        {
            GradientStopKey[] stopKeys;
            if (fill.Stops.Count > 0)
            {
                double maxOffset = 0.0;
                bool anyPositiveSubUnit = false;
                for (int i = 0; i < fill.Stops.Count; i++)
                {
                    double off = TextLayoutHelper.SafeNum(fill.Stops[i].Offset);
                    if (off > maxOffset)
                        maxOffset = off;
                    if (off > 0.0 && off <= 1.001)
                        anyPositiveSubUnit = true;
                }

                bool isNormalizedUnit = maxOffset <= 1.001 && anyPositiveSubUnit;
                stopKeys = new GradientStopKey[fill.Stops.Count];
                for (int i = 0; i < fill.Stops.Count; i++)
                {
                    var st = fill.Stops[i];
                    var c = ApplyTransparency(ColorParser.ParseColor(st.Color, Colors.White), transp);
                    double rawOff = isNormalizedUnit ? st.Offset : (st.Offset / 100.0);
                    stopKeys[i] = new GradientStopKey(c, Quantize5(TextLayoutHelper.Clamp(rawOff, 0.0, 1.0)));
                }
            }
            else
            {
                var c0 = ApplyTransparency(ColorParser.ParseColor(fill.Color ?? fill.ForeColor, Colors.Transparent), transp);
                var c1 = ApplyTransparency(ColorParser.ParseColor(fill.BackColor ?? fill.ForeColor ?? fill.Color, Colors.White), transp);
                if (c0.A == 0 && string.IsNullOrEmpty(fill.BackColor))
                    return null;
                if (c0.A == 0)
                    c0 = ApplyTransparency(Colors.White, transp);
                stopKeys = new[]
                {
                    new GradientStopKey(c0, 0.0),
                    new GradientStopKey(c1, 1.0)
                };
            }

            GradientKind normalizedKind;
            double param1;
            double param2;
            switch (fill.GradKind)
            {
                case GradientKind.Rectangular:
                case GradientKind.Path:
                case GradientKind.Radial:
                    normalizedKind = fill.GradKind;
                    param1 = Quantize5(TextLayoutHelper.Clamp(fill.FocusX, 0.0, 1.0));
                    param2 = Quantize5(TextLayoutHelper.Clamp(fill.FocusY, 0.0, 1.0));
                    break;
                default:
                    normalizedKind = GradientKind.Linear;
                    param1 = Quantize4(TextLayoutHelper.SafeNum(fill.Direction));
                    param2 = 0.0;
                    break;
            }

            var key = new GradientBrushKey(normalizedKind, param1, param2, stopKeys);
            GradientBrushCache.TryGetOrAdd(
                key,
                static k => BuildGradientBrushCore(k),
                static b => b != null && b.IsFrozen,
                out Brush cachedBrush);
            return cachedBrush;
        }

        private static Brush BuildGradientBrushCore(GradientBrushKey key)
        {
            var stops = new GradientStopCollection(key.Stops.Length);
            for (int i = 0; i < key.Stops.Length; i++)
            {
                stops.Add(new GradientStop(key.Stops[i].Color, key.Stops[i].Offset));
            }
            stops.Freeze();

            switch (key.Kind)
            {
                case GradientKind.Rectangular:
                    return CreateRectangularGradientBrush(stops, key.Param1, key.Param2);

                case GradientKind.Path:
                {
                    double fx = key.Param1;
                    double fy = key.Param2;
                    var center = new Point(fx, fy);
                    double rx = Math.Max(0.25, Math.Max(fx, 1.0 - fx));
                    double ry = Math.Max(0.25, Math.Max(fy, 1.0 - fy));
                    var rb = new RadialGradientBrush(stops)
                    {
                        Center = center,
                        GradientOrigin = center,
                        RadiusX = rx,
                        RadiusY = ry
                    };
                    rb.Freeze();
                    return rb;
                }

                case GradientKind.Radial:
                {
                    double fx = key.Param1;
                    double fy = key.Param2;
                    var center = new Point(fx, fy);
                    double dxMax = Math.Max(fx, 1.0 - fx);
                    double dyMax = Math.Max(fy, 1.0 - fy);
                    double r = Math.Max(0.5, Math.Min(1.25, Math.Sqrt(dxMax * dxMax + dyMax * dyMax) * 0.92));
                    var rb = new RadialGradientBrush(stops)
                    {
                        Center = center,
                        GradientOrigin = center,
                        RadiusX = r,
                        RadiusY = r
                    };
                    rb.Freeze();
                    return rb;
                }

                default:
                {
                    double rad = key.Param1 * Math.PI / 180.0;
                    double dx = Math.Cos(rad) * 0.5;
                    double dy = Math.Sin(rad) * 0.5;
                    var lb = new LinearGradientBrush(stops, new Point(0.5 - dx, 0.5 - dy), new Point(0.5 + dx, 0.5 + dy));
                    lb.Freeze();
                    return lb;
                }
            }
        }

        private static DrawingBrush CreateRectangularGradientBrush(GradientStopCollection stops, double fx, double fy)
        {
            var dg = new DrawingGroup();
            var focus = new Point(fx, fy);
            using (var dc = dg.Open())
            {
                if (fy > 0.002)
                    DrawGradientWedge(dc, stops, new Point(0, 0), new Point(1, 0), focus, new Point(fx, 0));
                if (fy < 0.998)
                    DrawGradientWedge(dc, stops, new Point(0, 1), new Point(1, 1), focus, new Point(fx, 1));
                if (fx > 0.002)
                    DrawGradientWedge(dc, stops, new Point(0, 0), new Point(0, 1), focus, new Point(0, fy));
                if (fx < 0.998)
                    DrawGradientWedge(dc, stops, new Point(1, 0), new Point(1, 1), focus, new Point(1, fy));
            }
            dg.Freeze();

            var db = new DrawingBrush(dg)
            {
                Viewbox = new Rect(0, 0, 1, 1),
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, 1, 1),
                ViewportUnits = BrushMappingMode.RelativeToBoundingBox,
                Stretch = Stretch.Fill
            };
            db.Freeze();
            return db;
        }

        private static void DrawGradientWedge(
            DrawingContext dc,
            GradientStopCollection stops,
            Point cornerA,
            Point cornerB,
            Point focus,
            Point endPoint)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(cornerA, true, true);
                ctx.LineTo(cornerB, false, false);
                ctx.LineTo(focus, false, false);
            }
            g.Freeze();

            var b = new LinearGradientBrush(stops, focus, endPoint) { MappingMode = BrushMappingMode.Absolute };
            b.Freeze();
            var seamPen = new Pen(b, 0.008);
            seamPen.Freeze();
            dc.DrawGeometry(b, seamPen, g);
        }

        private static DrawingBrush CreateHatchBrush(EddxFill fill, double transp)
        {
            var rawFore = ColorParser.ParseColor(fill.ForeColor, Colors.Gray);
            var rawBack = ColorParser.ParseColor(fill.BackColor, Colors.Transparent);
            var fore = ApplyTransparency(rawFore, transp);
            var back = ApplyTransparency(rawBack, transp);
            bool hasDistinctBack = back.A > 0 && rawBack != rawFore;

            var key = new HatchBrushKey(
                fill.HatchStyle,
                fore,
                hasDistinctBack ? back : Colors.Transparent,
                hasDistinctBack);

            HatchBrushCache.TryGetOrAdd(
                key,
                static k => BuildHatchBrushCore(k),
                static b => b != null && b.IsFrozen,
                out DrawingBrush cachedHatch);
            return cachedHatch;
        }

        private static DrawingBrush BuildHatchBrushCore(HatchBrushKey key)
        {
            const double tile = 8.0;
            var dg = new DrawingGroup();
            using (var hdc = dg.Open())
            {
                if (key.HasDistinctBack)
                    hdc.DrawRectangle(RenderResourceCache.GetFrozenBrush(key.Back), null, new Rect(0, 0, tile, tile));

                var fgBrush = RenderResourceCache.GetFrozenBrush(key.Fore);
                var hpen = RenderResourceCache.GetFrozenSolidPen(key.Fore, 1.0, PenLineCap.Flat, PenLineJoin.Miter);
                DrawHatchPattern(
                    hdc,
                    key.HatchStyle,
                    tile,
                    fgBrush,
                    hpen,
                    key.HasDistinctBack ? RenderResourceCache.GetFrozenBrush(key.Back) : null);
            }
            dg.Freeze();

            var db = new DrawingBrush(dg)
            {
                TileMode = TileMode.Tile,
                Viewbox = new Rect(0, 0, tile, tile),
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, tile, tile),
                ViewportUnits = BrushMappingMode.Absolute
            };
            db.Freeze();
            return db;
        }

        private static void DrawHatchPattern(
            DrawingContext hdc,
            int hatchStyle,
            double tile,
            SolidColorBrush fgBrush,
            Pen hpen,
            SolidColorBrush cutoutBrush)
        {
            switch (hatchStyle)
            {
                case 0:
                case 9:
                    hdc.DrawLine(hpen, new Point(0, 4), new Point(tile, 4));
                    break;

                case 1:
                case 10:
                    hdc.DrawLine(hpen, new Point(4, 0), new Point(4, tile));
                    break;

                case 2:
                    hdc.DrawRectangle(fgBrush, null, new Rect(0, 0, tile, tile));
                    if (cutoutBrush != null)
                    {
                        hdc.DrawRectangle(cutoutBrush, null, new Rect(1, 1, 1.5, 1.5));
                        hdc.DrawRectangle(cutoutBrush, null, new Rect(5, 5, 1.5, 1.5));
                    }
                    break;

                case 3:
                    for (int y = 0; y < 8; y += 2)
                    {
                        for (int x = 0; x < 8; x += 2)
                        {
                            if (((x + y) & 3) != 0)
                                hdc.DrawRectangle(fgBrush, null, new Rect(x, y, 1.6, 1.6));
                        }
                    }
                    break;

                case 4:
                    for (int y = 0; y < 8; y += 2)
                    {
                        for (int x = 0; x < 8; x += 2)
                        {
                            if ((x % 4 == 0 && y % 4 == 0) || ((x + y) % 4 == 2))
                                hdc.DrawRectangle(fgBrush, null, new Rect(x, y, 1.4, 1.4));
                        }
                    }
                    break;

                case 5:
                    for (int y = 0; y < 8; y += 2)
                    {
                        for (int x = 0; x < 8; x += 2)
                        {
                            if (((x + y) / 2) % 2 == 0)
                                hdc.DrawRectangle(fgBrush, null, new Rect(x, y, 2.0, 2.0));
                        }
                    }
                    break;

                case 6:
                    for (int y = 0; y < 8; y += 4)
                    {
                        hdc.DrawRectangle(fgBrush, null, new Rect(0, y, 1.6, 1.6));
                        hdc.DrawRectangle(fgBrush, null, new Rect(4, y, 1.6, 1.6));
                        hdc.DrawRectangle(fgBrush, null, new Rect(2, y + 2, 1.6, 1.6));
                        hdc.DrawRectangle(fgBrush, null, new Rect(6, y + 2, 1.6, 1.6));
                    }
                    break;

                case 7:
                    hdc.DrawRectangle(fgBrush, null, new Rect(1, 1, 1.5, 1.5));
                    hdc.DrawRectangle(fgBrush, null, new Rect(5, 1, 1.5, 1.5));
                    hdc.DrawRectangle(fgBrush, null, new Rect(1, 5, 1.5, 1.5));
                    hdc.DrawRectangle(fgBrush, null, new Rect(5, 5, 1.5, 1.5));
                    break;

                case 8:
                    hdc.DrawRectangle(fgBrush, null, new Rect(1.5, 1.5, 1.4, 1.4));
                    hdc.DrawRectangle(fgBrush, null, new Rect(5.5, 5.5, 1.4, 1.4));
                    break;

                case 11:
                    hdc.DrawLine(hpen, new Point(0, 4), new Point(tile, 4));
                    hdc.DrawLine(hpen, new Point(4, 0), new Point(4, tile));
                    break;

                case 13:
                    DrawForwardDiagonalHatch(hdc, hpen);
                    break;

                case 14:
                    DrawForwardDiagonalHatch(hdc, hpen);
                    DrawBackwardDiagonalHatch(hdc, hpen);
                    break;

                default:
                    DrawBackwardDiagonalHatch(hdc, hpen);
                    break;
            }
        }

        private static void DrawBackwardDiagonalHatch(DrawingContext hdc, Pen hpen)
        {
            hdc.DrawLine(hpen, new Point(-2, 10), new Point(10, -2));
            hdc.DrawLine(hpen, new Point(-2, 2), new Point(2, -2));
            hdc.DrawLine(hpen, new Point(6, 10), new Point(10, 6));
        }

        private static void DrawForwardDiagonalHatch(DrawingContext hdc, Pen hpen)
        {
            hdc.DrawLine(hpen, new Point(-2, -2), new Point(10, 10));
            hdc.DrawLine(hpen, new Point(-2, 6), new Point(2, 10));
            hdc.DrawLine(hpen, new Point(6, -2), new Point(10, 2));
        }

        private static Brush CreateTextureOrPictureBrush(EddxFill fill, EddxPage page, double transp)
        {
            ImageSource src = null;

            if (page != null && !string.IsNullOrEmpty(fill.TextureResId))
            {
                src = GetImageSource(page, fill.TextureResId);
            }

            if (src == null && page?.DocumentMediaByPath != null && !string.IsNullOrEmpty(fill.TexturePath))
            {
                string normPath = PackageXmlHelper.NormalizeZipRelativePath(fill.TexturePath) ??
                                  fill.TexturePath.Trim().Replace('\\', '/').TrimStart('/');
                if (!string.IsNullOrEmpty(normPath) &&
                    page.DocumentMediaByPath.TryGetValue(normPath, out var docBytes) &&
                    docBytes != null &&
                    docBytes.Length > 0)
                {
                    src = MediaDecoder.DecodeImageCached(docBytes, SvgDrawingDecoder.TryDecodeSvgToDrawingImage);
                }
            }

            if (src == null)
            {
                src = ExternalAssetProvider.TryGetEdrawTextureBitmap(fill.TexturePath, fill.TextureId);
            }

            if (src != null)
            {
                bool isTile = fill.Kind == FillKind.Texture;
                var ib = new ImageBrush(src)
                {
                    Opacity = TextLayoutHelper.Clamp(1.0 - transp / 100.0, 0.0, 1.0)
                };
                if (isTile && src.Width > 1.0 && src.Height > 1.0)
                {
                    ib.TileMode = TileMode.Tile;
                    ib.ViewportUnits = BrushMappingMode.Absolute;
                    ib.Viewport = new Rect(0, 0, src.Width, src.Height);
                    ib.Stretch = Stretch.Fill;
                }
                else
                {
                    ib.TileMode = TileMode.None;
                    ib.Stretch = Stretch.Fill;
                }
                ib.Freeze();
                return ib;
            }

            string fallbackHex = fill.Color ?? fill.BackColor ?? fill.ForeColor;
            if (!string.IsNullOrEmpty(fallbackHex))
            {
                var c = ApplyTransparency(ColorParser.ParseColor(fallbackHex, Colors.Transparent), transp);
                if (c.A > 0)
                    return RenderResourceCache.GetFrozenBrush(c);
            }
            return null;
        }

        internal static ImageSource GetImageSource(
            EddxPage page,
            string relId,
            double brightness = 0.0,
            double contrast = 0.0)
        {
            if (page == null || string.IsNullOrEmpty(relId))
                return null;

            byte[] bytes = null;
            string canonicalMediaKey = null;

            if (page.RelIdToMediaKey != null &&
                page.RelIdToMediaKey.TryGetValue(relId, out var mk) &&
                !string.IsNullOrEmpty(mk))
            {
                canonicalMediaKey = mk;
            }

            if (page.MediaByRelId != null &&
                page.MediaByRelId.TryGetValue(relId, out var relBytes) &&
                relBytes != null &&
                relBytes.Length > 0)
            {
                bytes = relBytes;
            }
            else if (page.DocumentMediaByPath != null)
            {
                if (!string.IsNullOrEmpty(canonicalMediaKey) &&
                    page.DocumentMediaByPath.TryGetValue(canonicalMediaKey, out var docB1))
                {
                    bytes = docB1;
                }
                else if (page.DocumentMediaByPath.TryGetValue(relId, out var docB2))
                {
                    bytes = docB2;
                }
            }

            if (bytes == null || bytes.Length == 0)
                return null;

            ImageSource decoded = MediaDecoder.DecodeImageCached(bytes, SvgDrawingDecoder.TryDecodeSvgToDrawingImage);
            double bNorm = Math.Round(TextLayoutHelper.SafeNum(brightness) * 2.0) * 0.5;
            double cNorm = Math.Round(TextLayoutHelper.SafeNum(contrast) * 2.0) * 0.5;
            if (decoded is BitmapSource bmp && (Math.Abs(bNorm) > 0.5 || Math.Abs(cNorm) > 0.5))
            {
                var key = new AdjustedImageKey(
                    RenderResourceCache.GetCachedSha256Hex(bytes),
                    bNorm,
                    cNorm);
                if (AdjustedImageCache.TryGetValue(key, out var cachedAdj) && cachedAdj != null)
                    return cachedAdj;

                var adjusted = ApplyBrightnessContrast(bmp, bNorm, cNorm);
                if (adjusted != null)
                {
                    if (!adjusted.IsFrozen && adjusted.CanFreeze)
                        adjusted.Freeze();
                    if (adjusted.IsFrozen)
                        AdjustedImageCache.Set(key, adjusted);
                    return adjusted;
                }
            }

            return decoded;
        }

        private static BitmapSource ApplyBrightnessContrast(BitmapSource source, double brightness, double contrast)
        {
            try
            {
                BitmapSource bgra = source.Format == PixelFormats.Bgra32
                    ? source
                    : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0.0);

                int width = bgra.PixelWidth;
                int height = bgra.PixelHeight;
                if (width <= 0 || height <= 0)
                    return source;

                int stride = width * 4;
                byte[] pixels = new byte[stride * height];
                bgra.CopyPixels(pixels, stride, 0);

                double bShift = TextLayoutHelper.Clamp(brightness, -100.0, 100.0) * 2.55;
                double c255 = TextLayoutHelper.Clamp(contrast, -100.0, 100.0) * 2.55;
                double cFactor = (259.0 * (c255 + 255.0)) / (255.0 * Math.Max(1.0, 259.0 - c255));

                byte[] lut = new byte[256];
                for (int i = 0; i < 256; i++)
                {
                    double v = (i - 128.0) * cFactor + 128.0 + bShift;
                    lut[i] = (byte)TextLayoutHelper.Clamp(Math.Round(v), 0.0, 255.0);
                }

                for (int i = 0; i < pixels.Length; i += 4)
                {
                    pixels[i] = lut[pixels[i]];
                    pixels[i + 1] = lut[pixels[i + 1]];
                    pixels[i + 2] = lut[pixels[i + 2]];
                }

                var result = BitmapSource.Create(width, height, bgra.DpiX, bgra.DpiY, PixelFormats.Bgra32, null, pixels, stride);
                result.Freeze();
                return result;
            }
            catch (Exception ex)
            {
                AppLogger.LogWarning("WpfBrushPenFactory.ApplyBrightnessContrast", ex.Message);
                return source;
            }
        }

        internal static void DrawCompoundStroke(
            DrawingContext dc,
            EddxLine line,
            Geometry geometry,
            EddxPage page)
        {
            if (line == null || geometry == null)
                return;

            var lineBrush = CreateFillBrush(line.Fill, page);
            if (lineBrush == null)
                return;

            try
            {
                var ck = line.CompoundKind;
                double safeWeight = TextLayoutHelper.SafeNum(line.Weight, 1.0);
                if (ck == LineCompoundKind.ThickThin || ck == LineCompoundKind.ThinThick)
                {
                    double totalW = Math.Max(3.2, safeWeight * 2.6);
                    double thickW = totalW * 0.46;
                    double thinW = totalW * 0.24;
                    double dThick = (totalW - thickW) * 0.5;
                    double dThin = (totalW - thinW) * 0.5;
                    double sign = (ck == LineCompoundKind.ThickThin) ? -1.0 : 1.0;

                    var thickGeom = BuildOffsetGeometry(geometry, sign * dThick);
                    var thinGeom = BuildOffsetGeometry(geometry, -sign * dThin);
                    if (thickGeom != null && thinGeom != null)
                    {
                        dc.DrawGeometry(null, CreatePenWithThickness(line, lineBrush, thickW), thickGeom);
                        dc.DrawGeometry(null, CreatePenWithThickness(line, lineBrush, thinW), thinGeom);
                        return;
                    }
                }

                if (ck == LineCompoundKind.Triple)
                {
                    double totalW = Math.Max(4.2, safeWeight * 3.2);
                    double outerGapW = totalW * 0.68;
                    double centerW = totalW * 0.34;

                    var outerExpanded = geometry.GetWidenedPathGeometry(CreatePenWithThickness(line, Brushes.Black, totalW));
                    var gapExpanded = geometry.GetWidenedPathGeometry(CreatePenWithThickness(line, Brushes.Black, outerGapW, forceSolidDash: true));
                    var outerRails = Geometry.Combine(outerExpanded, gapExpanded, GeometryCombineMode.Exclude, null);
                    var centerRail = geometry.GetWidenedPathGeometry(CreatePenWithThickness(line, Brushes.Black, centerW));
                    var combined = Geometry.Combine(outerRails, centerRail, GeometryCombineMode.Union, null);
                    combined.Freeze();
                    dc.DrawGeometry(lineBrush, null, combined);
                    return;
                }

                {
                    double totalW = Math.Max(2.8, safeWeight * 2.5);
                    double gapW = Math.Max(0.9, totalW * 0.36);

                    var outerExpanded = geometry.GetWidenedPathGeometry(CreatePenWithThickness(line, Brushes.Black, totalW));
                    var gapExpanded = geometry.GetWidenedPathGeometry(CreatePenWithThickness(line, Brushes.Black, gapW, forceSolidDash: true));
                    var combined = Geometry.Combine(outerExpanded, gapExpanded, GeometryCombineMode.Exclude, null);
                    combined.Freeze();
                    dc.DrawGeometry(lineBrush, null, combined);
                }
            }
            catch (Exception ex)
            {
                AppLogger.LogWarning("WpfBrushPenFactory.DrawCompoundStroke", ex.Message);
                var fallbackPen = CreatePenWithThickness(line, lineBrush, Math.Max(1.0, TextLayoutHelper.SafeNum(line.Weight, 1.0)));
                dc.DrawGeometry(null, fallbackPen, geometry);
            }
        }

        private static StreamGeometry BuildOffsetGeometry(Geometry source, double offset)
        {
            var flat = source.GetFlattenedPathGeometry(0.35, ToleranceType.Absolute);
            if (flat == null || flat.Figures.Count == 0)
                return null;

            var sg = new StreamGeometry();
            bool hasAny = false;
            using (var ctx = sg.Open())
            {
                foreach (var fig in flat.Figures)
                {
                    var pts = new List<Point> { fig.StartPoint };
                    foreach (var seg in fig.Segments)
                    {
                        if (seg is LineSegment ls)
                        {
                            if ((ls.Point - pts[pts.Count - 1]).LengthSquared > 1e-6)
                                pts.Add(ls.Point);
                        }
                        else if (seg is PolyLineSegment pls)
                        {
                            foreach (var p in pls.Points)
                            {
                                if ((p - pts[pts.Count - 1]).LengthSquared > 1e-6)
                                    pts.Add(p);
                            }
                        }
                    }

                    bool closed = fig.IsClosed;
                    if (closed && pts.Count > 2 && (pts[0] - pts[pts.Count - 1]).LengthSquared < 1e-4)
                        pts.RemoveAt(pts.Count - 1);

                    int n = pts.Count;
                    if (n < 2)
                        continue;

                    var outPts = new Point[n];
                    for (int i = 0; i < n; i++)
                    {
                        Vector n1 = default;
                        Vector n2 = default;
                        bool hasPrev = closed || i > 0;
                        bool hasNext = closed || i < n - 1;

                        if (hasPrev)
                        {
                            Vector v = pts[i] - pts[(i - 1 + n) % n];
                            if (v.LengthSquared > 1e-8)
                            {
                                v.Normalize();
                                n1 = new Vector(-v.Y, v.X);
                            }
                        }
                        if (hasNext)
                        {
                            Vector v = pts[(i + 1) % n] - pts[i];
                            if (v.LengthSquared > 1e-8)
                            {
                                v.Normalize();
                                n2 = new Vector(-v.Y, v.X);
                            }
                        }

                        Vector shift;
                        if (hasPrev && hasNext && n1.LengthSquared > 0.5 && n2.LengthSquared > 0.5)
                        {
                            Vector bis = n1 + n2;
                            if (bis.LengthSquared > 1e-6)
                            {
                                bis.Normalize();
                                double denom = Math.Max(0.4, Vector.Multiply(bis, n1));
                                double miterLen = Math.Min(2.4, 1.0 / denom);
                                shift = bis * (offset * miterLen);
                            }
                            else
                            {
                                shift = n1 * offset;
                            }
                        }
                        else if (hasNext && n2.LengthSquared > 0.5)
                        {
                            shift = n2 * offset;
                        }
                        else
                        {
                            shift = n1 * offset;
                        }

                        outPts[i] = pts[i] + shift;
                    }

                    ctx.BeginFigure(outPts[0], false, closed);
                    for (int i = 1; i < n; i++)
                        ctx.LineTo(outPts[i], true, true);
                    hasAny = true;
                }
            }

            if (!hasAny)
                return null;
            sg.Freeze();
            return sg;
        }

        internal static void DrawShadowItems(
            DrawingContext dc,
            EddxShape shape,
            List<(Geometry Geom, bool Filled, bool Stroked)> shadowItems,
            double centerX,
            double centerY)
        {
            var shadow = shape?.Shadow;
            if (shadow == null || shadow.Mode == 0 || shadowItems == null || shadowItems.Count == 0)
                return;

            var shadowColor = ColorParser.ParseColor(shadow.Color, Color.FromArgb(64, 0, 0, 0));
            if (shadowColor.A == 0)
                return;

            double scale = (GeometryHelper.IsFinite(shadow.Scale) && shadow.Scale > 1.0)
                ? TextLayoutHelper.Clamp(shadow.Scale / 100.0, 0.2, 3.0)
                : 1.0;
            double angle = TextLayoutHelper.SafeNum(shadow.Angle, 0.0);
            double offX = TextLayoutHelper.SafeNum(shadow.OffsetX, 0.0);
            double offY = TextLayoutHelper.SafeNum(shadow.OffsetY, 0.0);
            double blur = TextLayoutHelper.Clamp(TextLayoutHelper.SafeNum(shadow.Blur, 0.0), 0.0, 24.0);
            double cx = TextLayoutHelper.SafeNum(centerX, 0.0);
            double cy = TextLayoutHelper.SafeNum(centerY, 0.0);
            double baseLineW = shape.Line != null
                ? (shape.Line.Weight > 0 ? TextLayoutHelper.SafeNum(shape.Line.Weight, 1.0) : CosmeticHairlineWeight)
                : 1.0;

            var sm = Matrix.Identity;
            if (Math.Abs(scale - 1.0) > 1e-3 || Math.Abs(angle) > 1e-3)
            {
                sm.Translate(-cx, -cy);
                if (Math.Abs(scale - 1.0) > 1e-3)
                    sm.Scale(scale, scale);
                if (Math.Abs(angle) > 1e-3)
                    sm.Rotate(angle);
                sm.Translate(cx, cy);
            }
            sm.Translate(offX, offY);

            double targetAlpha = Math.Min(140, (int)shadowColor.A) / 255.0;

            dc.PushTransform(CreateFrozenMatrixTransform(sm));
            try
            {
                if (blur <= 0.4)
                {
                    byte a = (byte)Math.Round(targetAlpha * 255.0);
                    var layerColor = Color.FromArgb(a, shadowColor.R, shadowColor.G, shadowColor.B);
                    var sb = RenderResourceCache.GetFrozenBrush(layerColor);
                    Pen sp = null;
                    for (int i = 0; i < shadowItems.Count; i++)
                    {
                        var item = shadowItems[i];
                        if (item.Filled)
                        {
                            dc.DrawGeometry(sb, null, item.Geom);
                        }
                        else if (item.Stroked)
                        {
                            if (sp == null)
                                sp = RenderResourceCache.GetFrozenSolidPen(layerColor, baseLineW, PenLineCap.Round, PenLineJoin.Round);
                            dc.DrawGeometry(null, sp, item.Geom);
                        }
                    }
                    return;
                }

                double[] spreadFactors = blur > 5.0 ? LargeBlurSpreadFactors : SmallBlurSpreadFactors;
                double[] weights = blur > 5.0 ? LargeBlurWeights : SmallBlurWeights;

                for (int li = 0; li < spreadFactors.Length; li++)
                {
                    double layerAlpha = 1.0 - Math.Pow(1.0 - targetAlpha, weights[li]);
                    byte a = (byte)Math.Max(1, Math.Min(255, (int)Math.Round(layerAlpha * 255.0)));
                    var layerColor = Color.FromArgb(a, shadowColor.R, shadowColor.G, shadowColor.B);
                    var layerBrush = RenderResourceCache.GetFrozenBrush(layerColor);
                    double spread = blur * spreadFactors[li];

                    Pen fillExpandPen = spread > 0.25
                        ? RenderResourceCache.GetFrozenSolidPen(layerColor, spread, PenLineCap.Round, PenLineJoin.Round)
                        : null;
                    Pen strokePen = null;

                    for (int i = 0; i < shadowItems.Count; i++)
                    {
                        var item = shadowItems[i];
                        if (item.Filled)
                        {
                            dc.DrawGeometry(layerBrush, fillExpandPen, item.Geom);
                        }
                        else if (item.Stroked)
                        {
                            if (strokePen == null)
                                strokePen = RenderResourceCache.GetFrozenSolidPen(layerColor, baseLineW + spread, PenLineCap.Round, PenLineJoin.Round);
                            dc.DrawGeometry(null, strokePen, item.Geom);
                        }
                    }
                }
            }
            finally
            {
                dc.Pop();
            }
        }

        private static double Quantize4(double v)
        {
            double r = Math.Round(v, 4);
            return r == 0.0 ? 0.0 : r;
        }

        private static double Quantize5(double v)
        {
            double r = Math.Round(v, 5);
            return r == 0.0 ? 0.0 : r;
        }

        private readonly struct AdjustedImageKey : IEquatable<AdjustedImageKey>
        {
            public AdjustedImageKey(string sha256Hex, double brightness, double contrast)
            {
                Sha256Hex = sha256Hex ?? string.Empty;
                Brightness = brightness == 0.0 ? 0.0 : brightness;
                Contrast = contrast == 0.0 ? 0.0 : contrast;
            }

            public string Sha256Hex { get; }
            public double Brightness { get; }
            public double Contrast { get; }

            public bool Equals(AdjustedImageKey other)
            {
                return string.Equals(Sha256Hex, other.Sha256Hex, StringComparison.Ordinal) &&
                       Brightness.Equals(other.Brightness) &&
                       Contrast.Equals(other.Contrast);
            }

            public override bool Equals(object obj) => obj is AdjustedImageKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = StringComparer.Ordinal.GetHashCode(Sha256Hex);
                    h = (h * 397) ^ Brightness.GetHashCode();
                    h = (h * 397) ^ Contrast.GetHashCode();
                    return h;
                }
            }
        }

        private readonly struct GradientStopKey : IEquatable<GradientStopKey>
        {
            public GradientStopKey(Color color, double offset)
            {
                Color = color;
                Offset = offset == 0.0 ? 0.0 : offset;
            }

            public Color Color { get; }
            public double Offset { get; }

            public bool Equals(GradientStopKey other) =>
                Color.Equals(other.Color) && Offset.Equals(other.Offset);

            public override bool Equals(object obj) => obj is GradientStopKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    return (Color.GetHashCode() * 397) ^ Offset.GetHashCode();
                }
            }
        }

        private readonly struct GradientBrushKey : IEquatable<GradientBrushKey>
        {
            private readonly int _hashCode;

            public GradientBrushKey(GradientKind kind, double param1, double param2, GradientStopKey[] stops)
            {
                Kind = kind;
                Param1 = param1 == 0.0 ? 0.0 : param1;
                Param2 = param2 == 0.0 ? 0.0 : param2;
                Stops = stops;

                unchecked
                {
                    int h = (int)kind;
                    h = (h * 397) ^ Param1.GetHashCode();
                    h = (h * 397) ^ Param2.GetHashCode();
                    h = (h * 397) ^ stops.Length;
                    for (int i = 0; i < stops.Length; i++)
                    {
                        h = (h * 397) ^ stops[i].GetHashCode();
                    }
                    _hashCode = h;
                }
            }

            public GradientKind Kind { get; }
            public double Param1 { get; }
            public double Param2 { get; }
            public GradientStopKey[] Stops { get; }

            public bool Equals(GradientBrushKey other)
            {
                if (_hashCode != other._hashCode ||
                    Kind != other.Kind ||
                    !Param1.Equals(other.Param1) ||
                    !Param2.Equals(other.Param2) ||
                    Stops.Length != other.Stops.Length)
                {
                    return false;
                }

                for (int i = 0; i < Stops.Length; i++)
                {
                    if (!Stops[i].Equals(other.Stops[i]))
                        return false;
                }

                return true;
            }

            public override bool Equals(object obj) => obj is GradientBrushKey other && Equals(other);

            public override int GetHashCode() => _hashCode;
        }

        private readonly struct HatchBrushKey : IEquatable<HatchBrushKey>
        {
            public HatchBrushKey(int hatchStyle, Color fore, Color back, bool hasDistinctBack)
            {
                HatchStyle = hatchStyle;
                Fore = fore;
                Back = back;
                HasDistinctBack = hasDistinctBack;
            }

            public int HatchStyle { get; }
            public Color Fore { get; }
            public Color Back { get; }
            public bool HasDistinctBack { get; }

            public bool Equals(HatchBrushKey other)
            {
                return HatchStyle == other.HatchStyle &&
                       HasDistinctBack == other.HasDistinctBack &&
                       Fore.Equals(other.Fore) &&
                       Back.Equals(other.Back);
            }

            public override bool Equals(object obj) => obj is HatchBrushKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = HatchStyle;
                    h = (h * 397) ^ (HasDistinctBack ? 1 : 0);
                    h = (h * 397) ^ Fore.GetHashCode();
                    h = (h * 397) ^ Back.GetHashCode();
                    return h;
                }
            }
        }
    }
}
