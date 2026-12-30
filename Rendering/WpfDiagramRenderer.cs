using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using EddxViewer.Models;
using EddxViewer.Shared;

namespace EddxViewer.Rendering
{
    public static class WpfDiagramRenderer
    {
        private const int MaxShapeDepth = 64;
        private const int MaxWatermarkTiles = 2000;
        private const double DefaultPageWidth = 793.701;
        private const double DefaultPageHeight = 1122.52;

        private static bool IsFatalException(Exception ex)
        {
            return ex is OperationCanceledException || ex is OutOfMemoryException ||
                   ex is StackOverflowException ||
                   ex is AccessViolationException;
        }

        private static void LogShapeRenderWarning(string context, EddxShape shape, Exception ex)
        {
            string id = shape?.Id ?? "<null>";
            string type = shape?.Type ?? "<none>";
            AppLogger.LogWarning(
                context,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "Skipped shape Id={0} Type={1}: {2}: {3}",
                    id,
                    type,
                    ex.GetType().Name,
                    ex.Message));
        }

        public static DrawingGroup RenderPage(EddxPage page, double pixelsPerDip = 1.0)
        {
            var root = new DrawingGroup();
            if (page == null)
            {
                root.Freeze();
                return root;
            }

            double safeDpi = TextLayoutHelper.SafePixelsPerDip(pixelsPerDip);

            using (var dc = root.Open())
            {
                double safeW = (GeometryHelper.IsFinite(page.Width) && page.Width > 0) ? page.Width : DefaultPageWidth;
                double safeH = (GeometryHelper.IsFinite(page.Height) && page.Height > 0) ? page.Height : DefaultPageHeight;

                var pageRect = new Rect(0, 0, safeW, safeH);
                var bgBrush = WpfBrushPenFactory.CreateFillBrush(page.BackgroundFill, page) ?? Brushes.White;
                dc.DrawRectangle(bgBrush, null, pageRect);

                var pageClip = WpfBrushPenFactory.CreateFrozenRectGeometry(pageRect);
                dc.PushClip(pageClip);
                try
                {
                    if (page.Watermark != null && page.Watermark.Kind != WatermarkKind.None)
                    {
                        try
                        {
                            RenderWatermark(dc, page, page.Watermark, pageRect, pageClip, safeDpi);
                        }
                        catch (Exception ex) when (!IsFatalException(ex))
                        {
                            AppLogger.LogWarning("WpfDiagramRenderer.RenderWatermark", ex.GetType().Name + ": " + ex.Message);
                        }
                    }

                    var orderedTopShapes = GetTopLevelShapesInDrawOrder(page);

                    PageWireIndex wireIndex = null;
                    Dictionary<EddxShape, int> shapeOrders = null;
                    if (page.JumpMode > 0 && orderedTopShapes != null && orderedTopShapes.Count > 0)
                    {
                        var wireSegments = new List<PageWireSegment>(256);
                        shapeOrders = new Dictionary<EddxShape, int>(256);
                        int orderCounter = 0;
                        CollectWireSegmentsRecursive(page, orderedTopShapes, Matrix.Identity, wireSegments, shapeOrders, ref orderCounter, depth: 0);
                        if (wireSegments.Count > 1)
                            wireIndex = PageWireIndex.Build(wireSegments);
                    }

                    if (orderedTopShapes != null)
                    {
                        for (int i = 0; i < orderedTopShapes.Count; i++)
                        {
                            var topShape = orderedTopShapes[i];
                            try
                            {
                                RenderShape(
                                    dc,
                                    page,
                                    topShape,
                                    wireIndex,
                                    shapeOrders,
                                    Matrix.Identity,
                                    safeDpi,
                                    parentFlipX: false,
                                    parentFlipY: false,
                                    depth: 0);
                            }
                            catch (Exception ex) when (!IsFatalException(ex))
                            {
                                LogShapeRenderWarning("WpfDiagramRenderer.RenderShape", topShape, ex);
                            }
                        }
                    }
                }
                finally
                {
                    dc.Pop();
                }
            }

            EddxHairlines.MarkPage(root);
            root.Freeze();
            return root;
        }

        private static void CollectWireSegmentsRecursive(
            EddxPage page,
            List<EddxShape> shapes,
            Matrix parentToPage,
            List<PageWireSegment> wireSegments,
            Dictionary<EddxShape, int> shapeOrders,
            ref int orderCounter,
            int depth)
        {
            if (shapes == null || depth > MaxShapeDepth)
                return;

            for (int i = 0; i < shapes.Count; i++)
            {
                var sh = shapes[i];
                if (sh == null || sh.Hidden || !IsShapeVisibleInLayers(page, sh))
                    continue;
                if (string.Equals(sh.Type, "GuideLine", StringComparison.OrdinalIgnoreCase))
                    continue;

                var localMat = GeometryHelper.BuildShapeTransformMatrix(sh, isChildShape: depth > 0);
                var toPage = Matrix.Multiply(localMat, parentToPage);
                int order = orderCounter++;
                shapeOrders[sh] = order;

                if (string.Equals(sh.Type, "ConnectLine", StringComparison.OrdinalIgnoreCase))
                {
                    GeometryHelper.CollectWireSegments(sh, order, toPage, wireSegments);
                }

                if (sh.Children.Count > 0)
                {
                    CollectWireSegmentsRecursive(page, sh.Children, toPage, wireSegments, shapeOrders, ref orderCounter, depth + 1);
                }
            }
        }

        private static void RenderWatermark(
            DrawingContext dc,
            EddxPage page,
            EddxWatermark wm,
            Rect pageRect,
            RectangleGeometry pageClip,
            double pixelsPerDip)
        {
            if (wm == null ||
                !(pageRect.Width > 1.0) ||
                !(pageRect.Height > 1.0) ||
                !GeometryHelper.IsFinite(pageRect.Width) ||
                !GeometryHelper.IsFinite(pageRect.Height))
            {
                return;
            }

            dc.PushClip(pageClip);
            try
            {
                double angle = TextLayoutHelper.SafeNum(wm.Angle, -45.0);
                double opacity = TextLayoutHelper.Clamp(1.0 - TextLayoutHelper.SafeNum(wm.Transparency, 50.0) / 100.0, 0.05, 1.0);

                if (!string.IsNullOrEmpty(wm.ImageResId) &&
                    (wm.Kind == WatermarkKind.Picture || string.IsNullOrEmpty(wm.Text)))
                {
                    RenderPictureWatermark(dc, page, wm, pageRect, angle, opacity);
                    return;
                }

                if (string.IsNullOrWhiteSpace(wm.Text))
                    return;

                RenderTextWatermark(dc, wm, pageRect, angle, opacity, pixelsPerDip);
            }
            finally
            {
                dc.Pop();
            }
        }

        private static void AdjustWatermarkTileStep(double spanX, double spanY, ref double stepX, ref double stepY)
        {
            if (!GeometryHelper.IsFinite(stepX) || stepX <= 0.0)
                stepX = 180.0;
            if (!GeometryHelper.IsFinite(stepY) || stepY <= 0.0)
                stepY = 130.0;

            if (!GeometryHelper.IsFinite(spanX) || !GeometryHelper.IsFinite(spanY) || spanX <= 0.0 || spanY <= 0.0)
                return;

            double estCols = Math.Ceiling(spanX / stepX) + 1.0;
            double estRows = Math.Ceiling(spanY / stepY) + 1.0;
            double estTotal = estCols * estRows;
            if (GeometryHelper.IsFinite(estTotal) && estTotal <= MaxWatermarkTiles)
                return;

            double factor = GeometryHelper.IsFinite(estTotal)
                ? Math.Sqrt(estTotal / MaxWatermarkTiles)
                : Math.Max(spanX / stepX, spanY / stepY);
            if (GeometryHelper.IsFinite(factor) && factor > 1.0)
            {
                stepX *= factor;
                stepY *= factor;
            }

            double minStepX = spanX / MaxWatermarkTiles;
            double minStepY = spanY / MaxWatermarkTiles;
            if (GeometryHelper.IsFinite(minStepX) && stepX < minStepX)
                stepX = minStepX;
            if (GeometryHelper.IsFinite(minStepY) && stepY < minStepY)
                stepY = minStepY;
        }

        private static void RenderPictureWatermark(
            DrawingContext dc,
            EddxPage page,
            EddxWatermark wm,
            Rect pageRect,
            double angle,
            double opacity)
        {
            var img = WpfBrushPenFactory.GetImageSource(page, wm.ImageResId);
            if (img == null ||
                !GeometryHelper.IsFinite(img.Width) ||
                !GeometryHelper.IsFinite(img.Height) ||
                img.Width <= 0.5 ||
                img.Height <= 0.5)
            {
                return;
            }

            dc.PushOpacity(opacity);
            try
            {
                if (wm.Tile)
                {
                    double tileW = Math.Min(pageRect.Width * 0.45, Math.Max(48.0, img.Width));
                    double scale = tileW / img.Width;
                    double tileH = Math.Max(24.0, img.Height * scale);
                    double stepX = Math.Max(1.0, tileW * 1.45);
                    double stepY = Math.Max(1.0, tileH * 1.55);
                    AdjustWatermarkTileStep(
                        pageRect.Width + tileW * 2.0,
                        pageRect.Height + tileH * 2.0,
                        ref stepX,
                        ref stepY);

                    int renderedTiles = 0;
                    int rows = 0;
                    for (double y = -tileH; y < pageRect.Height + tileH && renderedTiles < MaxWatermarkTiles && rows < MaxWatermarkTiles; y += stepY, rows++)
                    {
                        for (double x = -tileW; x < pageRect.Width + tileW && renderedTiles < MaxWatermarkTiles; x += stepX)
                        {
                            double cx = x + tileW * 0.5;
                            double cy = y + tileH * 0.5;
                            dc.PushTransform(WpfBrushPenFactory.CreateFrozenRotateTransform(angle, cx, cy));
                            try
                            {
                                dc.DrawImage(img, new Rect(x, y, tileW, tileH));
                            }
                            finally
                            {
                                dc.Pop();
                            }
                            renderedTiles++;
                        }
                    }
                }
                else
                {
                    double scale = Math.Min((pageRect.Width * 0.6) / img.Width, (pageRect.Height * 0.6) / img.Height);
                    scale = Math.Min(1.5, Math.Max(0.1, scale));
                    double dw = img.Width * scale;
                    double dh = img.Height * scale;
                    double cx = pageRect.Width * 0.5;
                    double cy = pageRect.Height * 0.5;
                    dc.PushTransform(WpfBrushPenFactory.CreateFrozenRotateTransform(angle, cx, cy));
                    try
                    {
                        dc.DrawImage(img, new Rect(cx - dw * 0.5, cy - dh * 0.5, dw, dh));
                    }
                    finally
                    {
                        dc.Pop();
                    }
                }
            }
            finally
            {
                dc.Pop();
            }
        }

        private static void RenderTextWatermark(
            DrawingContext dc,
            EddxWatermark wm,
            Rect pageRect,
            double angle,
            double opacity,
            double pixelsPerDip)
        {
            var rawColor = ColorParser.ParseColor(wm.Color, Color.FromArgb(64, 128, 128, 128));
            byte effectiveA = rawColor.A < 200
                ? rawColor.A
                : (byte)Math.Round(rawColor.A * opacity);
            if (effectiveA < 8)
                effectiveA = 24;
            var wmBrush = RenderResourceCache.GetFrozenBrush(Color.FromArgb(effectiveA, rawColor.R, rawColor.G, rawColor.B));

            double rawPt = TextLayoutHelper.SafeNum(wm.FontSize, 36.0);
            double fontSize = TextLayoutHelper.SafePositiveFontSize(
                Math.Max(8.0, (rawPt > 1.0 ? rawPt : 36.0) * TextLayoutHelper.PointsToDipFactor),
                48.0);
            var tf = RenderResourceCache.GetTypeface(wm.FontFamily, FontStyles.Normal, FontWeights.SemiBold);
            var ft = new FormattedText(
                wm.Text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                tf,
                fontSize,
                wmBrush,
                pixelsPerDip);

            double tw = Math.Max(1.0, ft.Width);
            double th = Math.Max(1.0, ft.Height);

            if (wm.Tile)
            {
                double stepX = Math.Max(tw * 1.45, 180.0);
                double stepY = Math.Max(th * 2.4, 130.0);
                AdjustWatermarkTileStep(
                    pageRect.Width + stepX * 1.5,
                    pageRect.Height + stepY * 1.5,
                    ref stepX,
                    ref stepY);

                int renderedTiles = 0;
                int rows = 0;
                for (double y = -stepY * 0.5; y < pageRect.Height + stepY && renderedTiles < MaxWatermarkTiles && rows < MaxWatermarkTiles; y += stepY, rows++)
                {
                    for (double x = -stepX * 0.5; x < pageRect.Width + stepX && renderedTiles < MaxWatermarkTiles; x += stepX)
                    {
                        dc.PushTransform(WpfBrushPenFactory.CreateFrozenRotateTransform(angle, x, y));
                        try
                        {
                            dc.DrawText(ft, new Point(x - tw * 0.5, y - th * 0.5));
                        }
                        finally
                        {
                            dc.Pop();
                        }
                        renderedTiles++;
                    }
                }
            }
            else
            {
                double cx = pageRect.Width * 0.5;
                double cy = pageRect.Height * 0.5;
                dc.PushTransform(WpfBrushPenFactory.CreateFrozenRotateTransform(angle, cx, cy));
                try
                {
                    dc.DrawText(ft, new Point(cx - tw * 0.5, cy - th * 0.5));
                }
                finally
                {
                    dc.Pop();
                }
            }
        }

        private static List<EddxShape> GetTopLevelShapesInDrawOrder(EddxPage page)
        {
            if (page == null || page.Shapes.Count <= 1 || page.Layers.Count == 0)
                return page?.Shapes;

            bool hasBackgroundLayer = false;
            foreach (var kv in page.Layers)
            {
                if (kv.Value != null && kv.Value.IsBackground)
                {
                    hasBackgroundLayer = true;
                    break;
                }
            }
            if (!hasBackgroundLayer)
                return page.Shapes;

            var ordered = new List<EddxShape>(page.Shapes.Count);
            for (int i = 0; i < page.Shapes.Count; i++)
            {
                var sh = page.Shapes[i];
                if (sh != null && IsShapeOnBackgroundLayer(page, sh))
                    ordered.Add(sh);
            }
            if (ordered.Count == 0 || ordered.Count == page.Shapes.Count)
                return page.Shapes;

            for (int i = 0; i < page.Shapes.Count; i++)
            {
                var sh = page.Shapes[i];
                if (sh != null && !IsShapeOnBackgroundLayer(page, sh))
                    ordered.Add(sh);
            }
            return ordered;
        }

        private static bool IsShapeOnBackgroundLayer(EddxPage page, EddxShape shape)
        {
            if (page == null || shape == null || page.Layers.Count == 0)
                return false;

            if (shape.LayerIds.Count > 0)
            {
                bool hasAnyVisibleKnown = false;
                for (int i = 0; i < shape.LayerIds.Count; i++)
                {
                    if (!page.Layers.TryGetValue(shape.LayerIds[i], out var layer) || layer == null)
                        continue;
                    if (layer.Invisible)
                        continue;
                    hasAnyVisibleKnown = true;
                    if (!layer.IsBackground)
                        return false;
                }
                return hasAnyVisibleKnown;
            }

            return page.Layers.TryGetValue(shape.LayerId, out var singleLayer) &&
                   singleLayer != null &&
                   singleLayer.IsBackground;
        }

        internal static bool IsShapeVisibleInLayers(EddxPage page, EddxShape shape)
        {
            if (page == null || shape == null || page.Layers == null || page.Layers.Count == 0)
                return true;

            if (shape.LayerIds != null && shape.LayerIds.Count > 0)
            {
                bool hasAnyKnownLayer = false;
                for (int i = 0; i < shape.LayerIds.Count; i++)
                {
                    if (page.Layers.TryGetValue(shape.LayerIds[i], out var layer) && layer != null)
                    {
                        hasAnyKnownLayer = true;
                        if (!layer.Invisible)
                            return true;
                    }
                }
                return !hasAnyKnownLayer;
            }

            if (page.Layers.TryGetValue(shape.LayerId, out var singleLayer) &&
                singleLayer != null &&
                singleLayer.Invisible)
            {
                return false;
            }

            return true;
        }

        private static void RenderShape(
            DrawingContext dc,
            EddxPage page,
            EddxShape shape,
            PageWireIndex wireIndex,
            Dictionary<EddxShape, int> shapeOrders,
            Matrix parentToPage,
            double pixelsPerDip,
            bool parentFlipX = false,
            bool parentFlipY = false,
            int depth = 0,
            bool skipOwnTexts = false)
        {
            RenderJob.Check();
            if (shape == null || shape.Hidden || depth > MaxShapeDepth)
                return;

            if (string.Equals(shape.Type, "GuideLine", StringComparison.OrdinalIgnoreCase))
                return;

            if (!IsShapeVisibleInLayers(page, shape))
                return;

            bool totalFlipX = parentFlipX ^ (shape.Transform != null && shape.Transform.FlipX);
            bool totalFlipY = parentFlipY ^ (shape.Transform != null && shape.Transform.FlipY);

            var matrix = GeometryHelper.BuildShapeTransformMatrix(shape, isChildShape: depth > 0);
            var shapeToPage = Matrix.Multiply(matrix, parentToPage);
            bool pushedTransform = false;
            try
            {
                if (!matrix.IsIdentity)
                {
                    dc.PushTransform(WpfBrushPenFactory.CreateFrozenMatrixTransform(matrix));
                    pushedTransform = true;
                }

                if (shape.Gantt != null || string.Equals(shape.Type, "Gantt", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        GanttChartRenderer.Render(dc, page, shape, pixelsPerDip);
                    }
                    catch (Exception ex) when (!IsFatalException(ex))
                    {
                        LogShapeRenderWarning("WpfDiagramRenderer.GanttChartRenderer", shape, ex);
                    }
                }
                else if (shape.Chart != null || string.Equals(shape.Type, "EDChart", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        EdChartRenderer.Render(dc, shape, pixelsPerDip);
                    }
                    catch (Exception ex) when (!IsFatalException(ex))
                    {
                        LogShapeRenderWarning("WpfDiagramRenderer.EdChartRenderer", shape, ex);
                    }
                }
                else if (!string.IsNullOrEmpty(shape.MarkName) || string.Equals(shape.Type, "Mark", StringComparison.OrdinalIgnoreCase))
                {
                    MarkIconRenderer.Render(dc, shape, pixelsPerDip);
                }
                else if (!string.IsNullOrEmpty(shape.ImageResId))
                {
                    RenderImageShape(dc, page, shape);
                }
                else
                {
                    int shapeOrder = -1;
                    bool hasOrder = shapeOrders != null && shapeOrders.TryGetValue(shape, out shapeOrder);
                    bool applyJumps = hasOrder &&
                                      page.JumpMode > 0 &&
                                      !shape.IgnoreJump &&
                                      wireIndex != null &&
                                      wireIndex.Count > 1 &&
                                      string.Equals(shape.Type, "ConnectLine", StringComparison.OrdinalIgnoreCase);
                    RenderGeometries(dc, page, shape, applyJumps ? wireIndex : null, shapeOrder, shapeToPage);
                }

                if (!shape.HideText && shape.Texts.Count == 0 &&
                    (shape.VerticalSvg != null || shape.VerticalHtml != null))
                    VerticalTextRenderer.Draw(dc, shape, pixelsPerDip);

                if (shape.TableCells.Count > 0)
                {
                    RenderTableCells(dc, page, shape, pixelsPerDip, totalFlipX, totalFlipY);
                }

                if (ShouldDeferCompositeGroupChildTexts(shape))
                {
                    for (int i = 0; i < shape.Children.Count; i++)
                    {
                        var child = shape.Children[i];
                        try
                        {
                            RenderShape(
                                dc,
                                page,
                                child,
                                wireIndex,
                                shapeOrders,
                                shapeToPage,
                                pixelsPerDip,
                                totalFlipX,
                                totalFlipY,
                                depth + 1,
                                skipOwnTexts: true);
                        }
                        catch (Exception ex) when (!IsFatalException(ex))
                        {
                            LogShapeRenderWarning("WpfDiagramRenderer.RenderChildShape", child, ex);
                        }
                    }
                    for (int i = 0; i < shape.Children.Count; i++)
                    {
                        var child = shape.Children[i];
                        try
                        {
                            RenderShapeTextsOnly(dc, page, child, pixelsPerDip, totalFlipX, totalFlipY, depth + 1);
                        }
                        catch (Exception ex) when (!IsFatalException(ex))
                        {
                            LogShapeRenderWarning("WpfDiagramRenderer.RenderChildShapeText", child, ex);
                        }
                    }
                }
                else
                {
                    for (int i = 0; i < shape.Children.Count; i++)
                    {
                        var child = shape.Children[i];
                        try
                        {
                            RenderShape(
                                dc,
                                page,
                                child,
                                wireIndex,
                                shapeOrders,
                                shapeToPage,
                                pixelsPerDip,
                                totalFlipX,
                                totalFlipY,
                                depth + 1);
                        }
                        catch (Exception ex) when (!IsFatalException(ex))
                        {
                            LogShapeRenderWarning("WpfDiagramRenderer.RenderChildShape", child, ex);
                        }
                    }
                }

                if (!skipOwnTexts)
                {
                    RenderOwnShapeTexts(dc, page, shape, pixelsPerDip, totalFlipX, totalFlipY);
                }
            }
            finally
            {
                if (pushedTransform)
                    dc.Pop();
            }
        }

        private static bool HasVisibleGeometry(EddxShape shape)
        {
            if (shape == null || shape.Geometries.Count == 0)
                return false;
            for (int i = 0; i < shape.Geometries.Count; i++)
            {
                var g = shape.Geometries[i];
                if (g != null && !g.NoShow && g.Commands.Count > 0)
                    return true;
            }
            return false;
        }

        private static bool ShapeHasNonEmptyText(EddxShape shape)
        {
            if (shape == null || shape.HideText || shape.Texts.Count == 0)
                return false;
            for (int ti = 0; ti < shape.Texts.Count; ti++)
            {
                var t = shape.Texts[ti];
                if (t == null)
                    continue;
                for (int pi = 0; pi < t.Paragraphs.Count; pi++)
                {
                    var p = t.Paragraphs[pi];
                    if (p == null)
                        continue;
                    for (int ri = 0; ri < p.Runs.Count; ri++)
                    {
                        if (!string.IsNullOrWhiteSpace(p.Runs[ri]?.Text))
                            return true;
                    }
                }
            }
            return false;
        }

        private static bool ShouldDeferCompositeGroupChildTexts(EddxShape shape)
        {
            if (shape == null ||
                shape.SelectModeKind != GroupSelectModeKind.GroupFirst ||
                shape.Children.Count < 2)
            {
                return false;
            }

            bool earlierHasText = false;
            bool laterFilledWithoutText = false;
            for (int i = 0; i < shape.Children.Count; i++)
            {
                var c = shape.Children[i];
                if (c == null || c.Children.Count > 0 || c.Gantt != null || c.Chart != null || c.TableCells.Count > 0 || !string.IsNullOrEmpty(c.ImageResId))
                    return false;
                if (ShapeHasNonEmptyText(c))
                {
                    earlierHasText = true;
                }
                else if (earlierHasText && HasVisibleGeometry(c) && c.Fill != null && c.Fill.Kind != FillKind.None)
                {
                    laterFilledWithoutText = true;
                }
            }
            return earlierHasText && laterFilledWithoutText;
        }

        private static void RenderShapeTextsOnly(
            DrawingContext dc,
            EddxPage page,
            EddxShape shape,
            double pixelsPerDip,
            bool parentFlipX,
            bool parentFlipY,
            int depth)
        {
            if (shape == null || shape.Hidden || depth > MaxShapeDepth || !IsShapeVisibleInLayers(page, shape))
                return;
            if (shape.Texts.Count == 0)
                return;

            bool totalFlipX = parentFlipX ^ (shape.Transform != null && shape.Transform.FlipX);
            bool totalFlipY = parentFlipY ^ (shape.Transform != null && shape.Transform.FlipY);
            var matrix = GeometryHelper.BuildShapeTransformMatrix(shape, isChildShape: depth > 0);
            bool pushed = false;
            try
            {
                if (!matrix.IsIdentity)
                {
                    dc.PushTransform(WpfBrushPenFactory.CreateFrozenMatrixTransform(matrix));
                    pushed = true;
                }
                RenderOwnShapeTexts(dc, page, shape, pixelsPerDip, totalFlipX, totalFlipY);
            }
            finally
            {
                if (pushed)
                    dc.Pop();
            }
        }

        private static void RenderOwnShapeTexts(
            DrawingContext dc,
            EddxPage page,
            EddxShape shape,
            double pixelsPerDip,
            bool totalFlipX,
            bool totalFlipY)
        {
            if (shape == null || shape.HideText || shape.Texts.Count == 0)
                return;

            bool skipFloorPlanDim = page.HpDispMode == 0 &&
                (string.Equals(shape.Type, "FloorPlanWall", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(shape.Type, "FloorPlanDoor", StringComparison.OrdinalIgnoreCase));
            if (skipFloorPlanDim)
                return;

            bool hasVisGeom = HasVisibleGeometry(shape);
            for (int i = 0; i < shape.Texts.Count; i++)
            {
                var txt = shape.Texts[i];
                if (txt == null)
                    continue;

                // Artistic / glyph-outlined text (ShapeObjectKind.Table [70] or TextExtendModeFlags.Vertical [1024]):
                // vector outlines are already rendered from <Geometries>; skip duplicate text overlay.
                if (hasVisGeom &&
                    (shape.ObjectKind == ShapeObjectKind.Table ||
                     (txt.ExtendFlags & TextExtendModeFlags.Vertical) != 0))
                {
                    continue;
                }

                if (txt.IsAutoItemSizeText && shape.ShowItemSize != true)
                    continue;

                RichTextRenderer.Render(
                    dc,
                    txt,
                    pixelsPerDip,
                    totalFlipX,
                    totalFlipY,
                    shape.WrapWidth,
                    shape.TextAdjustSize,
                    useFixedHorizontalMargin: true);
            }
        }

        private static void RenderImageShape(DrawingContext dc, EddxPage page, EddxShape shape)
        {
            var img = WpfBrushPenFactory.GetImageSource(page, shape.ImageResId, shape.ImageBrightness, shape.ImageContrast);
            double w = Math.Abs(TextLayoutHelper.SafeNum(shape.Transform?.Width ?? 0.0));
            double h = Math.Abs(TextLayoutHelper.SafeNum(shape.Transform?.Height ?? 0.0));
            var rect = new Rect(0, 0, w, h);

            double rounding = shape.Line != null ? Math.Max(0, TextLayoutHelper.SafeNum(shape.Line.Rounding)) : 0;
            var fillBrush = WpfBrushPenFactory.CreateFillBrush(shape.Fill, page);
            var pen = WpfBrushPenFactory.CreatePen(shape.Line, page);

            var builtGeoms = new List<(EddxGeometry Geom, Geometry WpfGeom)>(shape.Geometries.Count);
            Geometry clipGeom = null;
            for (int i = 0; i < shape.Geometries.Count; i++)
            {
                var g = shape.Geometries[i];
                if (g == null || g.NoShow || g.Commands.Count == 0)
                    continue;
                bool needFilledGeom = clipGeom == null ||
                                      (!g.NoFill && fillBrush != null) ||
                                      (shape.Shadow != null && shape.Shadow.Mode != 0);
                var wpfG = GeometryHelper.BuildWpfGeometry(g, forceFilled: needFilledGeom, rounding: rounding).Geometry;
                if (wpfG != null)
                {
                    if (clipGeom == null)
                        clipGeom = wpfG;
                    builtGeoms.Add((g, wpfG));
                }
            }

            if (shape.Shadow != null && shape.Shadow.Mode != 0 &&
                (fillBrush != null || img != null || pen != null) &&
                rect.Width > 0 && rect.Height > 0)
            {
                var shadowItems = new List<(Geometry Geom, bool Filled, bool Stroked)>();
                if (builtGeoms.Count > 0)
                {
                    for (int i = 0; i < builtGeoms.Count; i++)
                    {
                        var item = builtGeoms[i];
                        bool filled = !item.Geom.NoFill || fillBrush == null;
                        bool stroked = !filled && !item.Geom.NoLine && pen != null;
                        if (filled || stroked)
                            shadowItems.Add((item.WpfGeom, filled, stroked));
                    }
                }
                else
                {
                    shadowItems.Add((WpfBrushPenFactory.CreateFrozenRectGeometry(rect, rounding, rounding), true, false));
                }

                WpfBrushPenFactory.DrawShadowItems(dc, shape, shadowItems, rect.Width * 0.5, rect.Height * 0.5);
            }

            if (fillBrush != null && rect.Width > 0 && rect.Height > 0)
            {
                if (builtGeoms.Count > 0)
                {
                    for (int i = 0; i < builtGeoms.Count; i++)
                    {
                        if (!builtGeoms[i].Geom.NoFill)
                            dc.DrawGeometry(fillBrush, null, builtGeoms[i].WpfGeom);
                    }
                }
                else
                {
                    dc.DrawRoundedRectangle(fillBrush, null, rect, rounding, rounding);
                }
            }

            if (img != null && rect.Width > 0 && rect.Height > 0)
            {
                double imgTransp = TextLayoutHelper.SafeNum(shape.ImageTransparency);
                bool hasOpacity = imgTransp > 0.01;
                if (hasOpacity)
                    dc.PushOpacity(TextLayoutHelper.Clamp(1.0 - imgTransp / 100.0, 0.0, 1.0));

                try
                {
                    if (clipGeom != null)
                    {
                        var imgBrush = new ImageBrush(img)
                        {
                            Viewport = rect,
                            ViewportUnits = BrushMappingMode.Absolute,
                            Stretch = Stretch.Fill,
                            TileMode = TileMode.None
                        };
                        imgBrush.Freeze();
                        dc.DrawGeometry(imgBrush, null, clipGeom);
                    }
                    else
                    {
                        dc.DrawImage(img, rect);
                    }
                }
                finally
                {
                    if (hasOpacity)
                        dc.Pop();
                }
            }

            if (pen != null)
            {
                bool isCompound = shape.Line != null && shape.Line.CompoundKind != LineCompoundKind.Single;
                if (builtGeoms.Count > 0)
                {
                    for (int i = 0; i < builtGeoms.Count; i++)
                    {
                        if (!builtGeoms[i].Geom.NoLine)
                        {
                            if (isCompound)
                                WpfBrushPenFactory.DrawCompoundStroke(dc, shape.Line, builtGeoms[i].WpfGeom, page);
                            else
                                dc.DrawGeometry(null, pen, builtGeoms[i].WpfGeom);
                        }
                    }
                }
                else if (rect.Width > 0 && rect.Height > 0)
                {
                    if (isCompound)
                    {
                        var rg = WpfBrushPenFactory.CreateFrozenRectGeometry(rect, rounding, rounding);
                        WpfBrushPenFactory.DrawCompoundStroke(dc, shape.Line, rg, page);
                    }
                    else
                    {
                        dc.DrawRoundedRectangle(null, pen, rect, rounding, rounding);
                    }
                }
            }
        }

        private static void RenderGeometries(
            DrawingContext dc,
            EddxPage page,
            EddxShape shape,
            PageWireIndex wireIndex,
            int shapeOrder,
            Matrix shapeToPage)
        {
            if (shape.Geometries.Count == 0)
                return;

            var fillBrush = WpfBrushPenFactory.CreateFillBrush(shape.Fill, page);
            var pen = WpfBrushPenFactory.CreatePen(shape.Line, page);
            double rounding = shape.Line != null ? Math.Max(0, TextLayoutHelper.SafeNum(shape.Line.Rounding)) : 0;
            bool hasShadow = shape.Shadow != null && shape.Shadow.Mode != 0 && (fillBrush != null || pen != null);

            GeometryHelper.PathBuildResult BuildOne(EddxGeometry g)
            {
                if (wireIndex != null && !g.Closed && g.NoFill)
                {
                    return GeometryHelper.BuildWpfGeometryWithJumps(
                        g,
                        shapeOrder,
                        shapeToPage,
                        wireIndex,
                        page.JumpMode,
                        page.JumpStyle,
                        page.JumpSize,
                        rounding);
                }
                return GeometryHelper.BuildWpfGeometry(g, rounding: rounding);
            }

            if (shape.ObjectKind == ShapeObjectKind.Table && shape.Geometries.Count > 1)
            {
                RenderCombinedGlyphOutlineGeometries(dc, shape, fillBrush, pen, hasShadow, BuildOne);
                return;
            }

            if (hasShadow)
            {
                RenderGeometriesWithShadow(dc, page, shape, fillBrush, pen, BuildOne);
                return;
            }

            for (int i = 0; i < shape.Geometries.Count; i++)
            {
                var g = shape.Geometries[i];
                if (g == null || g.NoShow || g.Commands.Count == 0)
                    continue;

                var built = BuildOne(g);
                if (built.Geometry != null)
                    DrawBuiltGeometry(dc, page, shape, g, built, fillBrush, pen);
            }
        }

        private static void RenderCombinedGlyphOutlineGeometries(
            DrawingContext dc,
            EddxShape shape,
            Brush fillBrush,
            Pen pen,
            bool hasShadow,
            Func<EddxGeometry, GeometryHelper.PathBuildResult> buildOne)
        {
            var combined = new GeometryGroup { FillRule = FillRule.EvenOdd };
            bool anyFill = false;
            bool anyLine = false;
            for (int i = 0; i < shape.Geometries.Count; i++)
            {
                var g = shape.Geometries[i];
                if (g == null || g.NoShow || g.Commands.Count == 0)
                    continue;
                var built = buildOne(g);
                if (built.Geometry == null)
                    continue;
                combined.Children.Add(built.Geometry);
                if (!g.NoFill) anyFill = true;
                if (!g.NoLine) anyLine = true;
            }
            if (combined.Children.Count == 0)
                return;
            combined.Freeze();

            var useFill = anyFill ? fillBrush : null;
            var usePen = anyLine ? pen : null;
            if (hasShadow && (useFill != null || usePen != null))
            {
                var b = combined.Bounds;
                double cx = !b.IsEmpty ? (b.X + b.Width * 0.5) : (Math.Abs(TextLayoutHelper.SafeNum(shape.Transform?.Width ?? 0.0)) * 0.5);
                double cy = !b.IsEmpty ? (b.Y + b.Height * 0.5) : (Math.Abs(TextLayoutHelper.SafeNum(shape.Transform?.Height ?? 0.0)) * 0.5);
                WpfBrushPenFactory.DrawShadowItems(
                    dc,
                    shape,
                    new List<(Geometry, bool, bool)> { (combined, useFill != null, useFill == null && usePen != null) },
                    cx,
                    cy);
            }
            if (useFill != null || usePen != null)
                dc.DrawGeometry(useFill, usePen, combined);
        }

        private static void RenderGeometriesWithShadow(
            DrawingContext dc,
            EddxPage page,
            EddxShape shape,
            Brush fillBrush,
            Pen pen,
            Func<EddxGeometry, GeometryHelper.PathBuildResult> buildOne)
        {
            var builtItems = new List<(EddxGeometry Geom, GeometryHelper.PathBuildResult Built)>(shape.Geometries.Count);
            var shadowItems = new List<(Geometry Geom, bool Filled, bool Stroked)>(shape.Geometries.Count);
            Rect unionBounds = Rect.Empty;

            for (int i = 0; i < shape.Geometries.Count; i++)
            {
                var g = shape.Geometries[i];
                if (g == null || g.NoShow || g.Commands.Count == 0)
                    continue;
                var built = buildOne(g);
                if (built.Geometry == null)
                    continue;

                builtItems.Add((g, built));
                bool isFilled = !g.NoFill && fillBrush != null;
                bool isStroked = !isFilled && !g.NoLine && pen != null;
                if (isFilled || isStroked)
                {
                    shadowItems.Add((built.Geometry, isFilled, isStroked));
                    var b = built.Geometry.Bounds;
                    if (!b.IsEmpty)
                        unionBounds.Union(b);
                }
            }

            if (builtItems.Count == 0)
                return;

            if (shadowItems.Count > 0)
            {
                double cx = !unionBounds.IsEmpty ? (unionBounds.X + unionBounds.Width * 0.5) : (Math.Abs(TextLayoutHelper.SafeNum(shape.Transform?.Width ?? 0.0)) * 0.5);
                double cy = !unionBounds.IsEmpty ? (unionBounds.Y + unionBounds.Height * 0.5) : (Math.Abs(TextLayoutHelper.SafeNum(shape.Transform?.Height ?? 0.0)) * 0.5);
                WpfBrushPenFactory.DrawShadowItems(dc, shape, shadowItems, cx, cy);
            }

            for (int i = 0; i < builtItems.Count; i++)
            {
                DrawBuiltGeometry(dc, page, shape, builtItems[i].Geom, builtItems[i].Built, fillBrush, pen);
            }
        }

        private static void DrawBuiltGeometry(
            DrawingContext dc,
            EddxPage page,
            EddxShape shape,
            EddxGeometry g,
            GeometryHelper.PathBuildResult built,
            Brush fillBrush,
            Pen pen)
        {
            var useFill = !g.NoFill ? fillBrush : null;
            var usePen = !g.NoLine ? pen : null;
            bool isCompound = shape.Line != null && shape.Line.CompoundKind != LineCompoundKind.Single;

            if (useFill != null && usePen != null && isCompound)
            {
                dc.DrawGeometry(useFill, null, built.Geometry);
                WpfBrushPenFactory.DrawCompoundStroke(dc, shape.Line, built.Geometry, page);
            }
            else if (usePen != null && isCompound)
            {
                WpfBrushPenFactory.DrawCompoundStroke(dc, shape.Line, built.Geometry, page);
            }
            else if (useFill != null || usePen != null)
            {
                var geometry = useFill == null && page.JumpMode <= 0
                    ? EddxStrokeStyle.StrokeGeometry(g, built, usePen) : built.Geometry;
                dc.DrawGeometry(useFill, usePen, geometry);
            }

            if (!g.NoLine && !g.Closed && usePen != null && built.HasEndpoints && shape.Line != null)
            {
                var arrowColor = WpfBrushPenFactory.GetLineColor(shape.Line);
                if (shape.Line.BeginArrowId > 0)
                {
                    ArrowRenderer.DrawArrow(
                        dc,
                        built.StartPoint,
                        -built.StartTangent,
                        shape.Line.BeginArrowId,
                        shape.Line.BeginArrowSize,
                        shape.Line.Weight,
                        arrowColor);
                }
                if (shape.Line.EndArrowId > 0)
                {
                    ArrowRenderer.DrawArrow(
                        dc,
                        built.EndPoint,
                        built.EndTangent,
                        shape.Line.EndArrowId,
                        shape.Line.EndArrowSize,
                        shape.Line.Weight,
                        arrowColor);
                }
            }
        }

        private static void RenderTableCells(
            DrawingContext dc,
            EddxPage page,
            EddxShape shape,
            double pixelsPerDip,
            bool parentFlipX = false,
            bool parentFlipY = false)
        {
            var defaultPen = WpfBrushPenFactory.CreatePen(shape.Line, page) ??
                             WpfBrushPenFactory.CreateSolidPen(Color.FromRgb(180, 180, 180), 1.0);
            var shapeFill = WpfBrushPenFactory.CreateFillBrush(shape.Fill, page);

            for (int i = 0; i < shape.TableCells.Count; i++)
            {
                var cell = shape.TableCells[i];
                if (cell == null)
                    continue;

                var rect = new Rect(
                    TextLayoutHelper.SafeNum(cell.X),
                    TextLayoutHelper.SafeNum(cell.Y),
                    Math.Max(0, TextLayoutHelper.SafeNum(cell.Width)),
                    Math.Max(0, TextLayoutHelper.SafeNum(cell.Height)));

                var fill = WpfBrushPenFactory.CreateFillBrush(cell.Fill, page) ?? shapeFill;
                if (fill != null && rect.Width > 0 && rect.Height > 0)
                    dc.DrawRectangle(fill, null, rect);

                var basePen = WpfBrushPenFactory.CreatePen(cell.Line, page) ?? defaultPen;
                var borderFlags = cell.BorderFlags;

                var leftPen = cell.LeftLine != null
                    ? WpfBrushPenFactory.CreatePen(cell.LeftLine, page)
                    : ((borderFlags & TableBorderFlags.Left) != 0 ? basePen : null);
                var topPen = cell.TopLine != null
                    ? WpfBrushPenFactory.CreatePen(cell.TopLine, page)
                    : ((borderFlags & TableBorderFlags.Top) != 0 ? basePen : null);
                var rightPen = cell.RightLine != null
                    ? WpfBrushPenFactory.CreatePen(cell.RightLine, page)
                    : ((borderFlags & TableBorderFlags.Right) != 0 ? basePen : null);
                var bottomPen = cell.BottomLine != null
                    ? WpfBrushPenFactory.CreatePen(cell.BottomLine, page)
                    : ((borderFlags & TableBorderFlags.Bottom) != 0 ? basePen : null);

                if (leftPen != null) dc.DrawLine(leftPen, rect.TopLeft, rect.BottomLeft);
                if (topPen != null) dc.DrawLine(topPen, rect.TopLeft, rect.TopRight);
                if (rightPen != null) dc.DrawLine(rightPen, rect.TopRight, rect.BottomRight);
                if (bottomPen != null) dc.DrawLine(bottomPen, rect.BottomLeft, rect.BottomRight);

                if (cell.Text != null)
                {
                    RichTextRenderer.Render(dc, cell.Text, pixelsPerDip, parentFlipX, parentFlipY, shape.WrapWidth, shape.TextAdjustSize);
                }
            }
        }
    }
}
