using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using EddxViewer.Rendering;
using EddxViewer.Shared;

namespace EddxViewer.Viewers.Vsdx
{
    internal static class VsdxBrushFactory
    {
        private static readonly LruCache<VisioHatchKey, DrawingBrush> VisioHatchCache =
            new LruCache<VisioHatchKey, DrawingBrush>(256);

        private static readonly LruCache<VisioGradientKey, GradientBrush> VisioGradientCache =
            new LruCache<VisioGradientKey, GradientBrush>(512);

        internal static Brush CreateFillBrush(
            VsdxDocument doc,
            VsdxPage page,
            VsdxShape shape,
            VsdxShape masterShape,
            double shapeW,
            double shapeH)
        {
            int pattern = VsdxStyleResolver.GetCellInt(doc, shape, masterShape, "FillPattern", 1);
            if (pattern == 0)
                return null;

            var activeColorTheme = VsdxStyleResolver.ResolveColorThemeForPage(doc, page);

            // 1. Modern Visio 2013+ <Section N="FillGradient"> when FillGradientEnabled = 1
            bool gradEnabled = VsdxStyleResolver.GetCellBool(doc, shape, masterShape, "FillGradientEnabled", false);
            if (gradEnabled)
            {
                var gradBrush = TryCreateModernGradientBrush(doc, activeColorTheme, shape, masterShape, shapeW, shapeH);
                if (gradBrush != null)
                    return gradBrush;
            }

            double foreTrans = VsdxStyleResolver.GetNormalizedTransparency(doc, shape, masterShape, "FillForegndTrans");
            if (pattern == 1)
            {
                bool hasConcreteFill = VsdxStyleResolver.LookupCell(doc, shape, masterShape, "FillForegnd", stopOnThemed: true) != null;
                if (!hasConcreteFill)
                {
                    var gradEnabledCell = VsdxStyleResolver.LookupCell(doc, shape, masterShape, "FillGradientEnabled", stopOnThemed: true);
                    bool gradExplicitlyDisabled = gradEnabledCell != null &&
                        (gradEnabledCell.Value == "0" || string.Equals(gradEnabledCell.Value, "FALSE", StringComparison.OrdinalIgnoreCase));
                    if (!gradExplicitlyDisabled &&
                        VsdxStyleResolver.TryResolveQuickStyleFillSpec(
                            doc, page, shape, masterShape,
                            out VsdxThemeColorSpec themeFillSpec, out bool hasBase, out Color baseCol, out VsdxTheme colorTheme) &&
                        themeFillSpec != null &&
                        themeFillSpec.GradientStops.Count >= 2)
                    {
                        var themeGrad = TryCreateThemeGradientBrush(themeFillSpec, hasBase, baseCol, colorTheme, foreTrans);
                        if (themeGrad != null)
                            return themeGrad;
                    }
                }

                var foreSolid = VsdxStyleResolver.ApplyOpacity(
                    VsdxStyleResolver.ResolveColor(doc, page, shape, masterShape, "FillForegnd", Colors.White),
                    1.0 - foreTrans);
                if (foreSolid.A == 0)
                    return null;
                return RenderResourceCache.GetFrozenBrush(foreSolid);
            }

            var fore = VsdxStyleResolver.ApplyOpacity(
                VsdxStyleResolver.ResolveColor(doc, page, shape, masterShape, "FillForegnd", Colors.White),
                1.0 - foreTrans);

            double backTrans = VsdxStyleResolver.GetNormalizedTransparency(doc, shape, masterShape, "FillBkgndTrans");
            var back = VsdxStyleResolver.ApplyOpacity(
                VsdxStyleResolver.ResolveColor(doc, page, shape, masterShape, "FillBkgnd", Colors.White),
                1.0 - backTrans);

            // Visio Gradient FillPatterns (25..40)
            if (pattern >= 25 && pattern <= 40)
            {
                return CreateLegacyPatternGradientBrush(pattern, fore, back, shapeW, shapeH);
            }

            return CreateVisioHatchBrush(pattern, fore, back);
        }

        private static GradientBrush TryCreateThemeGradientBrush(
            VsdxThemeColorSpec spec,
            bool hasBaseColor,
            Color baseColor,
            VsdxTheme colorTheme,
            double foreTrans)
        {
            var themeColors = colorTheme?.Colors;
            var stopList = new List<VisioGradientStopKey>(spec.GradientStops.Count);
            for (int i = 0; i < spec.GradientStops.Count; i++)
            {
                var st = spec.GradientStops[i];
                if (VsdxStyleResolver.TryResolveThemeColorSpec(st.Color, hasBaseColor, baseColor, themeColors, out Color sc))
                {
                    sc = VsdxStyleResolver.ApplyOpacity(sc, 1.0 - foreTrans);
                    stopList.Add(new VisioGradientStopKey(sc, Quantize5(st.Position)));
                }
            }

            if (stopList.Count < 2)
                return null;

            double angleDeg = spec.GradientAngleDeg ?? 90.0;
            if (!VsdxGeometryBuilder.IsFinite(angleDeg))
                angleDeg = 90.0;
            double angleRad = angleDeg * Math.PI / 180.0;
            double dx = Math.Cos(angleRad) * 0.5;
            double dy = Math.Sin(angleRad) * 0.5;
            return GetOrCreateLinearGradientBrush(
                stopList.ToArray(),
                new Point(0.5 - dx, 0.5 + dy),
                new Point(0.5 + dx, 0.5 - dy));
        }

        private static GradientBrush CreateLegacyPatternGradientBrush(
            int pattern,
            Color fore,
            Color back,
            double shapeW,
            double shapeH)
        {
            if (pattern == 35 || pattern >= 36)
            {
                Point focal = new Point(0.5, 0.5);
                if (pattern == 36) focal = new Point(0, 1);
                else if (pattern == 37) focal = new Point(1, 1);
                else if (pattern == 38) focal = new Point(0, 0);
                else if (pattern == 39) focal = new Point(1, 0);

                var stopKeys = new[]
                {
                    new VisioGradientStopKey(fore, 0.0),
                    new VisioGradientStopKey(back, 1.0)
                };
                return GetOrCreateCornerAwareRadialBrush(stopKeys, focal, pattern == 35 || pattern == 40, shapeW, shapeH);
            }

            Point pStart = new Point(0, 0);
            Point pEnd = new Point(0, 1);
            bool centerOut = false;

            if (pattern == 25) { pStart = new Point(0, 0.5); pEnd = new Point(1, 0.5); }
            else if (pattern == 26) { pStart = new Point(0, 0.5); pEnd = new Point(1, 0.5); centerOut = true; }
            else if (pattern == 27) { pStart = new Point(1, 0.5); pEnd = new Point(0, 0.5); }
            else if (pattern == 28) { pStart = new Point(0.5, 1); pEnd = new Point(0.5, 0); }
            else if (pattern == 29) { pStart = new Point(0.5, 1); pEnd = new Point(0.5, 0); centerOut = true; }
            else if (pattern == 30) { pStart = new Point(0.5, 0); pEnd = new Point(0.5, 1); }
            else if (pattern == 31 || pattern == 32) { pStart = new Point(0, 1); pEnd = new Point(1, 0); centerOut = pattern == 32; }
            else { pStart = new Point(0, 0); pEnd = new Point(1, 1); centerOut = pattern == 34; }

            VisioGradientStopKey[] linStops = centerOut
                ? new[]
                {
                    new VisioGradientStopKey(back, 0.0),
                    new VisioGradientStopKey(fore, 0.5),
                    new VisioGradientStopKey(back, 1.0)
                }
                : new[]
                {
                    new VisioGradientStopKey(fore, 0.0),
                    new VisioGradientStopKey(back, 1.0)
                };

            return GetOrCreateLinearGradientBrush(linStops, pStart, pEnd);
        }

        internal static DrawingBrush CreateVisioHatchBrush(int pattern, Color fore, Color back)
        {
            int clamped = Math.Max(2, Math.Min(24, pattern));
            var key = new VisioHatchKey(
                clamped,
                fore.A > 0 ? fore : Colors.Gray,
                back.A > 0 ? back : Colors.Transparent);

            VisioHatchCache.TryGetOrAdd(
                key,
                static k => BuildVisioHatchBrushCore(k),
                static b => b != null && b.IsFrozen,
                out DrawingBrush brush);
            return brush;
        }

        private static DrawingBrush BuildVisioHatchBrushCore(VisioHatchKey key)
        {
            int pat = key.PatternBucket;
            double tileSize = (pat >= 11 && pat <= 18) || pat == 19 || pat == 21 ? 12.0 : 8.0;
            double stroke = (pat == 22 || pat == 23) ? 1.5 : 0.9;

            var dg = new DrawingGroup();
            using (var hdc = dg.Open())
            {
                if (key.Back.A > 0)
                    hdc.DrawRectangle(RenderResourceCache.GetFrozenBrush(key.Back), null, new Rect(0, 0, tileSize, tileSize));

                var hpen = RenderResourceCache.GetFrozenSolidPen(key.Fore, stroke);
                var fbrush = RenderResourceCache.GetFrozenBrush(key.Fore);

                // Note: VSDX shapes render inside a Y-up transform (0,0 bottom-left -> tileSize,tileSize top-right)
                switch (pat)
                {
                    case 2: // Upward diagonal (/)
                        hdc.DrawLine(hpen, new Point(0, 0), new Point(tileSize, tileSize));
                        break;
                    case 3: // Horizontal
                        hdc.DrawLine(hpen, new Point(0, 4), new Point(tileSize, 4));
                        break;
                    case 4: // Downward diagonal (\)
                        hdc.DrawLine(hpen, new Point(0, tileSize), new Point(tileSize, 0));
                        break;
                    case 5: // Vertical
                        hdc.DrawLine(hpen, new Point(4, 0), new Point(4, tileSize));
                        break;
                    case 6: // Orthogonal crosshatch (+)
                        hdc.DrawLine(hpen, new Point(0, 4), new Point(tileSize, 4));
                        hdc.DrawLine(hpen, new Point(4, 0), new Point(4, tileSize));
                        break;
                    case 7: // Diagonal crosshatch (X)
                        hdc.DrawLine(hpen, new Point(0, 0), new Point(tileSize, tileSize));
                        hdc.DrawLine(hpen, new Point(0, tileSize), new Point(tileSize, 0));
                        break;
                    case 8: // Dense stipple dots (~50%)
                        hdc.DrawRectangle(fbrush, null, new Rect(0, 0, 2, 2));
                        hdc.DrawRectangle(fbrush, null, new Rect(4, 0, 2, 2));
                        hdc.DrawRectangle(fbrush, null, new Rect(2, 2, 2, 2));
                        hdc.DrawRectangle(fbrush, null, new Rect(6, 2, 2, 2));
                        hdc.DrawRectangle(fbrush, null, new Rect(0, 4, 2, 2));
                        hdc.DrawRectangle(fbrush, null, new Rect(4, 4, 2, 2));
                        hdc.DrawRectangle(fbrush, null, new Rect(2, 6, 2, 2));
                        hdc.DrawRectangle(fbrush, null, new Rect(6, 6, 2, 2));
                        break;
                    case 9: // Medium stipple dots (~25%)
                        hdc.DrawRectangle(fbrush, null, new Rect(1, 1, 1.5, 1.5));
                        hdc.DrawRectangle(fbrush, null, new Rect(5, 1, 1.5, 1.5));
                        hdc.DrawRectangle(fbrush, null, new Rect(3, 5, 1.5, 1.5));
                        hdc.DrawRectangle(fbrush, null, new Rect(7, 5, 1.5, 1.5));
                        break;
                    case 10: // Light stipple dots (~12%)
                        hdc.DrawRectangle(fbrush, null, new Rect(1, 1, 1.2, 1.2));
                        hdc.DrawRectangle(fbrush, null, new Rect(5, 5, 1.2, 1.2));
                        break;
                    case 11: // Wide upward diagonal
                        hdc.DrawLine(hpen, new Point(0, 0), new Point(tileSize, tileSize));
                        break;
                    case 12: // Wide downward diagonal
                        hdc.DrawLine(hpen, new Point(0, tileSize), new Point(tileSize, 0));
                        break;
                    case 13: // Wide horizontal
                        hdc.DrawLine(hpen, new Point(0, 6), new Point(tileSize, 6));
                        break;
                    case 14: // Wide vertical
                        hdc.DrawLine(hpen, new Point(6, 0), new Point(6, tileSize));
                        break;
                    case 15: // Wide crosshatch
                        hdc.DrawLine(hpen, new Point(0, 6), new Point(tileSize, 6));
                        hdc.DrawLine(hpen, new Point(6, 0), new Point(6, tileSize));
                        break;
                    case 16: // Wide diagonal crosshatch
                        hdc.DrawLine(hpen, new Point(0, 0), new Point(tileSize, tileSize));
                        hdc.DrawLine(hpen, new Point(0, tileSize), new Point(tileSize, 0));
                        break;
                    case 17: // Horizontal bricks
                        hdc.DrawLine(hpen, new Point(0, 6), new Point(tileSize, 6));
                        hdc.DrawLine(hpen, new Point(0, 12), new Point(tileSize, 12));
                        hdc.DrawLine(hpen, new Point(3, 0), new Point(3, 6));
                        hdc.DrawLine(hpen, new Point(9, 6), new Point(9, 12));
                        break;
                    case 18: // Diagonal bricks
                        hdc.DrawLine(hpen, new Point(0, 0), new Point(tileSize, tileSize));
                        hdc.DrawLine(hpen, new Point(0, 6), new Point(6, 0));
                        hdc.DrawLine(hpen, new Point(6, 12), new Point(12, 6));
                        break;
                    case 19: // Weave / plaid
                        hdc.DrawLine(hpen, new Point(0, 3), new Point(6, 3));
                        hdc.DrawLine(hpen, new Point(6, 9), new Point(12, 9));
                        hdc.DrawLine(hpen, new Point(3, 6), new Point(3, 12));
                        hdc.DrawLine(hpen, new Point(9, 0), new Point(9, 6));
                        break;
                    case 20: // Dashed horizontal
                        hdc.DrawLine(hpen, new Point(0, 2), new Point(4, 2));
                        hdc.DrawLine(hpen, new Point(4, 6), new Point(8, 6));
                        break;
                    case 21: // Shingles / scales
                        hdc.DrawLine(hpen, new Point(0, 6), new Point(6, 0));
                        hdc.DrawLine(hpen, new Point(6, 0), new Point(12, 6));
                        hdc.DrawLine(hpen, new Point(0, 12), new Point(6, 6));
                        hdc.DrawLine(hpen, new Point(6, 6), new Point(12, 12));
                        break;
                    case 22: // Tight vertical stripes
                        hdc.DrawLine(hpen, new Point(2, 0), new Point(2, tileSize));
                        hdc.DrawLine(hpen, new Point(6, 0), new Point(6, tileSize));
                        break;
                    case 23: // Tight horizontal stripes
                        hdc.DrawLine(hpen, new Point(0, 2), new Point(tileSize, 2));
                        hdc.DrawLine(hpen, new Point(0, 6), new Point(tileSize, 6));
                        break;
                    default: // 24: Fine grid
                        hdc.DrawLine(hpen, new Point(0, 2), new Point(tileSize, 2));
                        hdc.DrawLine(hpen, new Point(0, 6), new Point(tileSize, 6));
                        hdc.DrawLine(hpen, new Point(2, 0), new Point(2, tileSize));
                        hdc.DrawLine(hpen, new Point(6, 0), new Point(6, tileSize));
                        break;
                }
            }
            dg.Freeze();

            var db = new DrawingBrush(dg)
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, tileSize, tileSize),
                ViewportUnits = BrushMappingMode.Absolute
            };
            db.Freeze();
            return db;
        }

        private static GradientBrush TryCreateModernGradientBrush(
            VsdxDocument doc,
            VsdxTheme activeTheme,
            VsdxShape shape,
            VsdxShape masterShape,
            double shapeW,
            double shapeH)
        {
            var merged = new SortedDictionary<int, (VsdxCell Color, VsdxCell Trans, VsdxCell Pos)>();

            if (doc != null && doc.StyleSheets.Count > 0)
            {
                var ssChain = new List<VsdxStyleSheet>();
                string styleId = shape?.FillStyle ?? masterShape?.FillStyle;
                var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                while (!string.IsNullOrEmpty(styleId) && visited.Add(styleId) && doc.StyleSheets.TryGetValue(styleId, out var ss))
                {
                    ssChain.Add(ss);
                    styleId = ss.FillStyle;
                }
                for (int i = ssChain.Count - 1; i >= 0; i--)
                    ApplyGradientStops(merged, ssChain[i].FillGradientStops);
            }

            if (masterShape != null)
                ApplyGradientStops(merged, masterShape.FillGradientStops);
            if (shape != null)
                ApplyGradientStops(merged, shape.FillGradientStops);

            if (merged.Count < 2)
                return null;

            var stopList = new List<VisioGradientStopKey>(merged.Count);
            foreach (var kv in merged)
            {
                var entry = kv.Value;
                if (entry.Color == null || !VsdxStyleResolver.IsConcreteCellValue(entry.Color))
                    continue;

                var c = VsdxStyleResolver.ParseVisioColorString(doc, activeTheme, entry.Color.Value, Colors.White);
                double trans = 0.0;
                if (entry.Trans != null &&
                    VsdxStyleResolver.IsConcreteCellValue(entry.Trans) &&
                    double.TryParse(entry.Trans.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double tv) &&
                    VsdxGeometryBuilder.IsFinite(tv))
                {
                    trans = VsdxStyleResolver.NormalizeTransparency(tv);
                }

                double pos = 0.0;
                if (entry.Pos != null &&
                    VsdxStyleResolver.IsConcreteCellValue(entry.Pos) &&
                    double.TryParse(entry.Pos.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double pv) &&
                    VsdxGeometryBuilder.IsFinite(pv))
                {
                    pos = Math.Max(0.0, Math.Min(1.0, pv));
                }

                stopList.Add(new VisioGradientStopKey(
                    VsdxStyleResolver.ApplyOpacity(c, 1.0 - trans),
                    Quantize5(pos)));
            }

            if (stopList.Count < 2)
                return null;

            VisioGradientStopKey[] stopKeys = stopList.ToArray();

            int dir = VsdxStyleResolver.GetCellInt(doc, shape, masterShape, "FillGradientDir", 0);
            if (dir == 0)
            {
                double angleRad = VsdxStyleResolver.GetCellDouble(doc, shape, masterShape, "FillGradientAngle", Math.PI * 0.5);
                if (!VsdxGeometryBuilder.IsFinite(angleRad))
                    angleRad = Math.PI * 0.5;
                double dx = Math.Cos(angleRad) * 0.5;
                double dy = Math.Sin(angleRad) * 0.5;
                return GetOrCreateLinearGradientBrush(
                    stopKeys,
                    new Point(0.5 - dx, 0.5 + dy),
                    new Point(0.5 + dx, 0.5 - dy));
            }

            Point focal;
            bool centered = false;
            switch (dir)
            {
                case 1:
                case 8:
                    focal = new Point(1, 0);
                    break;
                case 2:
                case 9:
                    focal = new Point(0, 0);
                    break;
                case 3:
                case 10:
                    focal = new Point(0.5, 0.5);
                    centered = true;
                    break;
                case 4:
                    focal = new Point(0.5, 0);
                    break;
                case 5:
                    focal = new Point(0.5, 1);
                    break;
                case 6:
                case 11:
                    focal = new Point(1, 1);
                    break;
                default:
                    focal = new Point(0, 1);
                    break;
            }

            return GetOrCreateCornerAwareRadialBrush(stopKeys, focal, centered, shapeW, shapeH);
        }

        private static void ApplyGradientStops(
            SortedDictionary<int, (VsdxCell Color, VsdxCell Trans, VsdxCell Pos)> target,
            SortedDictionary<int, VsdxGradientStop> src)
        {
            if (src == null || src.Count == 0)
                return;

            foreach (var kv in src)
            {
                var st = kv.Value;
                if (st.Deleted)
                {
                    target.Remove(kv.Key);
                    continue;
                }
                target.TryGetValue(kv.Key, out var cur);
                var col = (st.Color != null && VsdxStyleResolver.IsConcreteCellValue(st.Color)) ? st.Color : cur.Color;
                var tr = (st.Transparency != null && VsdxStyleResolver.IsConcreteCellValue(st.Transparency)) ? st.Transparency : cur.Trans;
                var pos = (st.Position != null && VsdxStyleResolver.IsConcreteCellValue(st.Position)) ? st.Position : cur.Pos;
                target[kv.Key] = (col, tr, pos);
            }
        }

        private static GradientBrush GetOrCreateLinearGradientBrush(
            VisioGradientStopKey[] stops,
            Point start,
            Point end)
        {
            var key = new VisioGradientKey(
                isRadial: false,
                Quantize5(start.X),
                Quantize5(start.Y),
                Quantize5(end.X),
                Quantize5(end.Y),
                stops);

            VisioGradientCache.TryGetOrAdd(
                key,
                static k => BuildVisioGradientBrushCore(k),
                static b => b != null && b.IsFrozen,
                out GradientBrush brush);
            return brush;
        }

        private static GradientBrush GetOrCreateCornerAwareRadialBrush(
            VisioGradientStopKey[] stops,
            Point focal,
            bool centered,
            double shapeW,
            double shapeH)
        {
            double rx = centered ? 0.7071 : 1.0;
            double ry = centered ? 0.7071 : 1.0;

            var key = new VisioGradientKey(
                isRadial: true,
                Quantize5(focal.X),
                Quantize5(focal.Y),
                Quantize4(rx),
                Quantize4(ry),
                stops);

            VisioGradientCache.TryGetOrAdd(
                key,
                static k => BuildVisioGradientBrushCore(k),
                static b => b != null && b.IsFrozen,
                out GradientBrush brush);
            return brush;
        }

        private static GradientBrush BuildVisioGradientBrushCore(VisioGradientKey key)
        {
            var stops = new GradientStopCollection(key.Stops.Length);
            for (int i = 0; i < key.Stops.Length; i++)
            {
                stops.Add(new GradientStop(key.Stops[i].Color, key.Stops[i].Offset));
            }
            stops.Freeze();

            if (key.IsRadial)
            {
                var focal = new Point(key.X1, key.Y1);
                var rb = new RadialGradientBrush(stops)
                {
                    Center = focal,
                    GradientOrigin = focal,
                    RadiusX = key.X2,
                    RadiusY = key.Y2,
                    ColorInterpolationMode = ColorInterpolationMode.ScRgbLinearInterpolation
                };
                rb.Freeze();
                return rb;
            }

            var lb = new LinearGradientBrush(stops, new Point(key.X1, key.Y1), new Point(key.X2, key.Y2))
            {
                ColorInterpolationMode = ColorInterpolationMode.ScRgbLinearInterpolation
            };
            lb.Freeze();
            return lb;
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

        internal static Pen CreateLinePen(
            VsdxDocument doc,
            VsdxPage page,
            VsdxShape shape,
            VsdxShape masterShape,
            out Color lineColor,
            out double weightInches)
        {
            lineColor = Colors.Black;
            weightInches = 0;

            int pattern = VsdxStyleResolver.GetLineProperty(doc, page, shape, masterShape, "LinePattern", 1);
            if (pattern == 0)
                return null;

            double pageScale = page != null ? page.DrawingScaleFactor : 1.0;
            weightInches = VsdxStyleResolver.GetCellDouble(doc, shape, masterShape, "LineWeight", 0.0104167);
            if (!VsdxGeometryBuilder.IsFinite(weightInches) || weightInches <= 0)
                weightInches = 0.0020833;
            else if (weightInches > 100.0)
                weightInches = 100.0;
            weightInches *= pageScale;

            double trans = VsdxStyleResolver.GetNormalizedTransparency(doc, shape, masterShape, "LineColorTrans");
            lineColor = VsdxStyleResolver.ApplyOpacity(
                VsdxStyleResolver.ResolveColor(doc, page, shape, masterShape, "LineColor", Colors.Black),
                1.0 - trans);
            if (lineColor.A == 0)
                return null;

            int lineCap = VsdxStyleResolver.GetCellInt(doc, shape, masterShape, "LineCap", 0);
            PenLineCap cap = lineCap == 0
                ? PenLineCap.Round
                : (lineCap == 1 ? PenLineCap.Square : PenLineCap.Flat);

            double minThicknessDip = 0.75 * pageScale;
            double thicknessDip = Math.Max(minThicknessDip, weightInches * VsdxWpfRenderer.DipPerInch);
            var dashes = GeometryHelper.GetDashPattern(pattern);
            if (dashes == null)
            {
                return RenderResourceCache.GetFrozenSolidPen(lineColor, thicknessDip, cap, PenLineJoin.Round);
            }

            double[] scaledDashes = ScaleDashesForVisioStroke(dashes, thicknessDip, pageScale);
            return RenderResourceCache.GetFrozenDashedPen(
                lineColor,
                thicknessDip,
                scaledDashes,
                0.0,
                cap,
                PenLineCap.Flat,
                PenLineJoin.Round);
        }

        internal static double[] ScaleDashesForVisioStroke(double[] baseDashes, double thicknessDip, double pageScale)
        {
            if (baseDashes == null || baseDashes.Length == 0)
                return baseDashes;

            double safePageScale = (VsdxGeometryBuilder.IsFinite(pageScale) && pageScale > 1e-4) ? pageScale : 1.0;
            double rawThickness = thicknessDip / safePageScale;
            double factor = 1.0;
            if (rawThickness < 2.2)
            {
                factor = Math.Min(2.8, 2.2 / Math.Max(0.2, rawThickness));
            }

            if (Math.Abs(factor - 1.0) < 0.05)
                return baseDashes;

            var result = new double[baseDashes.Length];
            for (int i = 0; i < baseDashes.Length; i++)
            {
                result[i] = Math.Max(0.45, baseDashes[i] * factor);
            }
            return result;
        }

        private readonly struct VisioHatchKey : IEquatable<VisioHatchKey>
        {
            public VisioHatchKey(int patternBucket, Color fore, Color back)
            {
                PatternBucket = patternBucket;
                Fore = fore;
                Back = back;
            }

            public int PatternBucket { get; }
            public Color Fore { get; }
            public Color Back { get; }

            public bool Equals(VisioHatchKey other)
            {
                return PatternBucket == other.PatternBucket &&
                       Fore.Equals(other.Fore) &&
                       Back.Equals(other.Back);
            }

            public override bool Equals(object obj) => obj is VisioHatchKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = PatternBucket;
                    h = (h * 397) ^ Fore.GetHashCode();
                    h = (h * 397) ^ Back.GetHashCode();
                    return h;
                }
            }
        }

        private readonly struct VisioGradientStopKey : IEquatable<VisioGradientStopKey>
        {
            public VisioGradientStopKey(Color color, double offset)
            {
                Color = color;
                Offset = offset == 0.0 ? 0.0 : offset;
            }

            public Color Color { get; }
            public double Offset { get; }

            public bool Equals(VisioGradientStopKey other) =>
                Color.Equals(other.Color) && Offset.Equals(other.Offset);

            public override bool Equals(object obj) => obj is VisioGradientStopKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    return (Color.GetHashCode() * 397) ^ Offset.GetHashCode();
                }
            }
        }

        private readonly struct VisioGradientKey : IEquatable<VisioGradientKey>
        {
            private readonly int _hashCode;

            public VisioGradientKey(
                bool isRadial,
                double x1,
                double y1,
                double x2,
                double y2,
                VisioGradientStopKey[] stops)
            {
                IsRadial = isRadial;
                X1 = x1;
                Y1 = y1;
                X2 = x2;
                Y2 = y2;
                Stops = stops;

                unchecked
                {
                    int h = isRadial ? 1 : 0;
                    h = (h * 397) ^ x1.GetHashCode();
                    h = (h * 397) ^ y1.GetHashCode();
                    h = (h * 397) ^ x2.GetHashCode();
                    h = (h * 397) ^ y2.GetHashCode();
                    h = (h * 397) ^ stops.Length;
                    for (int i = 0; i < stops.Length; i++)
                    {
                        h = (h * 397) ^ stops[i].GetHashCode();
                    }
                    _hashCode = h;
                }
            }

            public bool IsRadial { get; }
            public double X1 { get; }
            public double Y1 { get; }
            public double X2 { get; }
            public double Y2 { get; }
            public VisioGradientStopKey[] Stops { get; }

            public bool Equals(VisioGradientKey other)
            {
                if (_hashCode != other._hashCode ||
                    IsRadial != other.IsRadial ||
                    !X1.Equals(other.X1) ||
                    !Y1.Equals(other.Y1) ||
                    !X2.Equals(other.X2) ||
                    !Y2.Equals(other.Y2) ||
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

            public override bool Equals(object obj) => obj is VisioGradientKey other && Equals(other);

            public override int GetHashCode() => _hashCode;
        }
    }
}
