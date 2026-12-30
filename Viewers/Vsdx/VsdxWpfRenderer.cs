using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using EddxViewer.Rendering;
using EddxViewer.Shared;

namespace EddxViewer.Viewers.Vsdx
{
    public static class VsdxWpfRenderer
    {
        internal const double DipPerInch = 96.0;
        private const int MaxShapeDepth = 64;

        internal static readonly ScaleTransform DipScaleTransform = CreateFrozenScale(DipPerInch, DipPerInch);
        internal static readonly ScaleTransform InvDipScaleTransform = CreateFrozenScale(1.0 / DipPerInch, 1.0 / DipPerInch);

        private static readonly List<VsdxGeometrySection> EmptyGeometries = new List<VsdxGeometrySection>(0);
        private static readonly VsdxShape EmptyShapeInstance = new VsdxShape();

        private static readonly Comparison<(VsdxShape Shape, int Level, int Order)> PageShapeDisplayOrderComparison =
            ComparePageShapeDisplayOrder;

        private static readonly Comparison<(VsdxShape Shape, bool IsFromMaster, int Level, int Order)> ChildShapeDisplayOrderComparison =
            CompareChildShapeDisplayOrder;

        private static ScaleTransform CreateFrozenScale(double sx, double sy)
        {
            var st = new ScaleTransform(sx, sy);
            st.Freeze();
            return st;
        }

        private static int ComparePageShapeDisplayOrder(
            (VsdxShape Shape, int Level, int Order) a,
            (VsdxShape Shape, int Level, int Order) b)
        {
            int cmp = a.Level.CompareTo(b.Level);
            return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
        }

        private static int CompareChildShapeDisplayOrder(
            (VsdxShape Shape, bool IsFromMaster, int Level, int Order) a,
            (VsdxShape Shape, bool IsFromMaster, int Level, int Order) b)
        {
            int cmp = a.Level.CompareTo(b.Level);
            return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
        }

        public static DrawingGroup RenderPage(VsdxDocument doc, VsdxPage page, double pixelsPerDip = 1.0)
        {
            var root = new DrawingGroup();
            if (doc == null || page == null)
            {
                root.Freeze();
                return root;
            }

            double safeDpi = (!VsdxGeometryBuilder.IsFinite(pixelsPerDip) || pixelsPerDip <= 0.1)
                ? 1.0
                : pixelsPerDip;

            using (var dc = root.Open())
            {
                double safeW = (!VsdxGeometryBuilder.IsSafeCoord(page.WidthInches) || page.WidthInches <= 0) ? 11.0 : page.WidthInches;
                double safeH = (!VsdxGeometryBuilder.IsSafeCoord(page.HeightInches) || page.HeightInches <= 0) ? 8.5 : page.HeightInches;
                double wDip = safeW * DipPerInch;
                double hDip = safeH * DipPerInch;

                // White paper sheet
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, wDip, hDip));

                // Render Visio Background Page chain (deepest background first, with cycle guard)
                var backChain = new List<VsdxPage>();
                var visitedBack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (!string.IsNullOrEmpty(page.Id))
                    visitedBack.Add(page.Id);

                string curBackId = page.BackPageId;
                while (!string.IsNullOrEmpty(curBackId) &&
                       visitedBack.Add(curBackId) &&
                       doc.PagesById.TryGetValue(curBackId, out var bp))
                {
                    backChain.Add(bp);
                    curBackId = bp.BackPageId;
                }

                for (int bi = backChain.Count - 1; bi >= 0; bi--)
                {
                    RenderPageLayer(dc, doc, backChain[bi], safeH, safeDpi);
                }

                // Render foreground page shapes
                RenderPageLayer(dc, doc, page, safeH, safeDpi);
            }

            root.Freeze();
            return root;
        }

        private static void RenderPageLayer(
            DrawingContext dc,
            VsdxDocument doc,
            VsdxPage page,
            double canvasHeightInches,
            double pixelsPerDip)
        {
            if (page.Shapes.Count == 0)
                return;

            var pageMatrix = new Matrix(DipPerInch, 0, 0, -DipPerInch, 0, canvasHeightInches * DipPerInch);
            if (!VsdxGeometryBuilder.IsFiniteMatrix(pageMatrix))
                return;

            var pageTransform = new MatrixTransform(pageMatrix);
            pageTransform.Freeze();

            dc.PushTransform(pageTransform);
            try
            {
                int count = page.Shapes.Count;
                (VsdxShape Shape, int Level, int Order)[] sorted = null;

                if (count > 1)
                {
                    for (int i = 0; i < count; i++)
                    {
                        var sh = page.Shapes[i];
                        int dl = ResolveShapeDisplayLevel(doc, sh, activeMaster: null);
                        if (sorted == null && dl != 0)
                        {
                            sorted = new (VsdxShape, int, int)[count];
                            for (int k = 0; k < i; k++)
                                sorted[k] = (page.Shapes[k], 0, k);
                        }
                        if (sorted != null)
                        {
                            sorted[i] = (sh, dl, i);
                        }
                    }
                }

                if (sorted != null)
                {
                    Array.Sort(sorted, PageShapeDisplayOrderComparison);
                    PageWireIndex wireIndex = BuildPageConnectorWireIndex(doc, page, sorted, pageMatrix);
                    for (int i = 0; i < sorted.Length; i++)
                    {
                        RenderShape(dc, doc, page, sorted[i].Shape, activeMaster: null, parentScaleX: 1.0, parentScaleY: 1.0, pixelsPerDip: pixelsPerDip,
                            wireIndex: wireIndex, shapeOrder: i, pageMatrix: pageMatrix, isTopLevel: true);
                    }
                }
                else
                {
                    PageWireIndex wireIndex = BuildPageConnectorWireIndex(doc, page, page.Shapes, pageMatrix);
                    for (int i = 0; i < count; i++)
                    {
                        RenderShape(dc, doc, page, page.Shapes[i], activeMaster: null, parentScaleX: 1.0, parentScaleY: 1.0, pixelsPerDip: pixelsPerDip,
                            wireIndex: wireIndex, shapeOrder: i, pageMatrix: pageMatrix, isTopLevel: true);
                    }
                }
            }
            finally
            {
                dc.Pop();
            }
        }

        private static PageWireIndex BuildPageConnectorWireIndex(
            VsdxDocument doc,
            VsdxPage page,
            (VsdxShape Shape, int Level, int Order)[] orderedShapes,
            Matrix pageMatrix)
        {
            if (orderedShapes == null || orderedShapes.Length < 2)
                return null;

            var segments = new List<PageWireSegment>();
            int connectorCount = 0;
            for (int i = 0; i < orderedShapes.Length; i++)
            {
                if (CollectTopLevelConnectorWires(doc, page, orderedShapes[i].Shape, i, pageMatrix, segments))
                    connectorCount++;
            }

            return connectorCount >= 2 && segments.Count > 0 ? PageWireIndex.Build(segments) : null;
        }

        private static PageWireIndex BuildPageConnectorWireIndex(
            VsdxDocument doc,
            VsdxPage page,
            List<VsdxShape> orderedShapes,
            Matrix pageMatrix)
        {
            if (orderedShapes == null || orderedShapes.Count < 2)
                return null;

            var segments = new List<PageWireSegment>();
            int connectorCount = 0;
            for (int i = 0; i < orderedShapes.Count; i++)
            {
                if (CollectTopLevelConnectorWires(doc, page, orderedShapes[i], i, pageMatrix, segments))
                    connectorCount++;
            }

            return connectorCount >= 2 && segments.Count > 0 ? PageWireIndex.Build(segments) : null;
        }

        private static bool CollectTopLevelConnectorWires(
            VsdxDocument doc,
            VsdxPage page,
            VsdxShape shape,
            int shapeOrder,
            Matrix pageMatrix,
            List<PageWireSegment> target)
        {
            if (shape == null || shape.Deleted)
                return false;

            ResolveMasterContext(doc, shape, activeMaster: null, out _, out VsdxShape masterShape);
            if (!VsdxStyleResolver.IsConnectorShape(doc, shape, masterShape))
                return false;

            string layerMem = VsdxStyleResolver.GetCellString(doc, shape, masterShape, "LayerMember", null);
            if (!VsdxStyleResolver.IsVisibleInLayers(page, layerMem))
                return false;

            if (VsdxStyleResolver.GetLineProperty(doc, page, shape, masterShape, "LinePattern", 1) == 0)
                return false;

            if (!TryBuildShapeTransform(
                doc, shape, masterShape,
                parentScaleX: 1.0, parentScaleY: 1.0,
                parentFlipX: false, parentFlipY: false,
                isPureMasterChild: false,
                out Matrix shapeMatrix, out double width, out double height,
                out double geomScaleX, out double geomScaleY, out _, out _))
            {
                return false;
            }

            Matrix shapeToPageDip = Matrix.Multiply(shapeMatrix, pageMatrix);
            if (!VsdxGeometryBuilder.IsFiniteMatrix(shapeToPageDip))
                return false;

            bool hasShapeGeoms = shape.Geometries.Count > 0;
            bool hasMasterGeoms = masterShape != null && masterShape.Geometries.Count > 0;
            bool addedAny = false;

            if (!hasShapeGeoms && hasMasterGeoms)
            {
                foreach (var sec in masterShape.Geometries.Values)
                {
                    if (sec.NoShow == true || sec.NoLine == true) continue;
                    if (VsdxGeometryBuilder.TryCollectConnectorWireSegments(sec, shapeOrder, width, height, geomScaleX, geomScaleY, allInherited: true, shapeToPageDip, target))
                        addedAny = true;
                }
            }
            else if (hasShapeGeoms)
            {
                var merged = MergeGeometries(shape, masterShape);
                for (int i = 0; i < merged.Count; i++)
                {
                    var sec = merged[i];
                    if (sec.NoShow == true || sec.NoLine == true) continue;
                    if (VsdxGeometryBuilder.TryCollectConnectorWireSegments(sec, shapeOrder, width, height, geomScaleX, geomScaleY, allInherited: false, shapeToPageDip, target))
                        addedAny = true;
                }
            }

            return addedAny;
        }

        private static int ResolveShapeDisplayLevel(
            VsdxDocument doc,
            VsdxShape shape,
            VsdxMaster activeMaster,
            VsdxShape forcedMasterShape = null)
        {
            if (shape == null)
                return 0;

            VsdxShape ms = forcedMasterShape;
            if (ms == null)
            {
                ResolveMasterContext(doc, shape, activeMaster, out _, out ms);
            }

            int dl = VsdxStyleResolver.GetCellInt(doc, shape, ms, "DisplayLevel", 0);
            // Visio uses -32768 (short.MinValue, e.g. F="-32768+DEPENDSON(0)") for unassigned display level;
            // normalize it to 0 so such shapes are not pushed behind explicit containers like -25000.
            return dl <= -32768 ? 0 : dl;
        }

        private static void ResolveMasterContext(
            VsdxDocument doc,
            VsdxShape shape,
            VsdxMaster activeMaster,
            out VsdxMaster resolvedMaster,
            out VsdxShape resolvedMasterShape)
        {
            resolvedMaster = activeMaster;
            resolvedMasterShape = null;

            if (doc != null && !string.IsNullOrEmpty(shape.MasterId) && doc.Masters.TryGetValue(shape.MasterId, out var foundMaster))
            {
                resolvedMaster = foundMaster;
                if (!string.IsNullOrEmpty(shape.MasterShapeId) &&
                    foundMaster.ShapesById.TryGetValue(shape.MasterShapeId, out var specificMs))
                {
                    resolvedMasterShape = specificMs;
                }
                else if (foundMaster.TopShapes.Count > 0)
                {
                    resolvedMasterShape = foundMaster.TopShapes[0];
                }
            }
            else if (resolvedMaster != null &&
                     !string.IsNullOrEmpty(shape.MasterShapeId) &&
                     resolvedMaster.ShapesById.TryGetValue(shape.MasterShapeId, out var subMasterShape))
            {
                resolvedMasterShape = subMasterShape;
            }
        }

        private static void RenderShape(
            DrawingContext dc,
            VsdxDocument doc,
            VsdxPage page,
            VsdxShape shape,
            VsdxMaster activeMaster,
            double parentScaleX,
            double parentScaleY,
            double pixelsPerDip = 1.0,
            VsdxShape forcedMasterShape = null,
            HashSet<string> deletedMasterShapes = null,
            bool parentFlipX = false,
            bool parentFlipY = false,
            int depth = 0,
            PageWireIndex wireIndex = null,
            int shapeOrder = 0,
            Matrix pageMatrix = default,
            bool isTopLevel = false)
        {
            if (shape == null || shape.Deleted || depth > MaxShapeDepth)
                return;

            EddxViewer.Shared.RenderJob.Check();
            if (forcedMasterShape != null &&
                deletedMasterShapes != null &&
                !string.IsNullOrEmpty(forcedMasterShape.Id) &&
                deletedMasterShapes.Contains(forcedMasterShape.Id))
            {
                return;
            }

            HashSet<string> nextDeleted = CollectDeletedMasterShapeIds(shape, deletedMasterShapes);

            VsdxMaster master = activeMaster;
            VsdxShape masterShape = forcedMasterShape;
            if (masterShape == null)
            {
                ResolveMasterContext(doc, shape, activeMaster, out master, out masterShape);
            }

            string effectiveType = !string.IsNullOrEmpty(shape.Type) ? shape.Type : (masterShape?.Type ?? "Shape");
            if (string.Equals(effectiveType, "Guide", StringComparison.OrdinalIgnoreCase))
                return;

            string layerMem = VsdxStyleResolver.GetCellString(doc, shape, masterShape, "LayerMember", null);
            if (!VsdxStyleResolver.IsVisibleInLayers(page, layerMem))
                return;

            bool isPureMasterChild = ReferenceEquals(shape, EmptyShapeInstance);
            if (!TryBuildShapeTransform(
                doc,
                shape,
                masterShape,
                parentScaleX,
                parentScaleY,
                parentFlipX,
                parentFlipY,
                isPureMasterChild,
                out Matrix shapeMatrix,
                out double width,
                out double height,
                out double geomScaleX,
                out double geomScaleY,
                out bool totalFlipX,
                out bool totalFlipY))
            {
                return;
            }

            var shapeTransform = new MatrixTransform(shapeMatrix);
            shapeTransform.Freeze();

            dc.PushTransform(shapeTransform);
            try
            {
                var foreign = shape.ForeignData ?? masterShape?.ForeignData;
                bool isForeign = foreign != null || string.Equals(effectiveType, "Foreign", StringComparison.OrdinalIgnoreCase);

                bool hasShapeGeoms = shape.Geometries.Count > 0;
                bool hasMasterGeoms = masterShape != null && masterShape.Geometries.Count > 0;
                bool useMasterGeomsDirectly = !hasShapeGeoms && hasMasterGeoms;
                List<VsdxGeometrySection> mergedGeoms = hasShapeGeoms
                    ? MergeGeometries(shape, masterShape)
                    : EmptyGeometries;
                bool hasAnyGeoms = useMasterGeomsDirectly || mergedGeoms.Count > 0;

                // 1. Geometries (for Foreign image shapes, skip opaque fill so we do not cover the image)
                if (!isForeign && hasAnyGeoms)
                {
                    RenderGeometries(dc, doc, page, shape, masterShape, mergedGeoms, useMasterGeomsDirectly, width, height, geomScaleX, geomScaleY, strokeOnly: false,
                        wireIndex: isTopLevel ? wireIndex : null, shapeOrder: shapeOrder, shapeMatrix: shapeMatrix, pageMatrix: pageMatrix);
                }

                // 2. Embedded bitmap/metafile image (ForeignData)
                if (foreign != null)
                {
                    bool foreignFromMaster = shape.ForeignData == null && masterShape?.ForeignData != null;
                    VsdxImageRenderer.RenderForeignImage(dc, doc, page, master, shape, masterShape, foreign, foreignFromMaster, width, height, geomScaleX, geomScaleY);
                    if (hasAnyGeoms)
                    {
                        RenderGeometries(dc, doc, page, shape, masterShape, mergedGeoms, useMasterGeomsDirectly, width, height, geomScaleX, geomScaleY, strokeOnly: true);
                    }
                }

                // 3. Nested child shapes (single-pass DisplayLevel ordering)
                var effectiveChildren = MergeChildShapes(shape, masterShape, nextDeleted);
                bool hideText = VsdxStyleResolver.GetCellBool(doc, shape, masterShape, "HideText", false);
                var textPieces = !hideText ? (shape.HasTextElement ? shape.TextPieces : masterShape?.TextPieces) : null;
                bool hasVisibleText = textPieces != null && textPieces.Count > 0;
                bool isGroupWithChildren = effectiveChildren.Count > 0;

                PreparedTextLayout preparedGroupText = null;
                if (hasVisibleText && isGroupWithChildren && ShouldDrawGroupBackgroundBehind(doc, shape, masterShape, width, height, geomScaleX, geomScaleY))
                {
                    preparedGroupText = VsdxTextRenderer.PrepareTextLayout(
                        doc, page, shape, masterShape, textPieces, width, height, geomScaleX, geomScaleY,
                        totalFlipX, totalFlipY, pixelsPerDip, includeBackground: true, isGroupWithChildren: true);
                    if (preparedGroupText != null)
                        VsdxTextRenderer.DrawPreparedText(dc, preparedGroupText, drawBackground: true, drawForeground: false);
                }

                RenderOrderedChildren(dc, doc, page, master, effectiveChildren, geomScaleX, geomScaleY, pixelsPerDip, nextDeleted, totalFlipX, totalFlipY, depth + 1);

                // 4. Text
                if (hasVisibleText)
                {
                    bool drawBgNow = !isGroupWithChildren;
                    var textLayout = preparedGroupText ?? VsdxTextRenderer.PrepareTextLayout(
                        doc, page, shape, masterShape, textPieces, width, height, geomScaleX, geomScaleY,
                        totalFlipX, totalFlipY, pixelsPerDip, includeBackground: drawBgNow, isGroupWithChildren: isGroupWithChildren);
                    if (textLayout != null)
                        VsdxTextRenderer.DrawPreparedText(dc, textLayout, drawBackground: drawBgNow, drawForeground: true);
                }
            }
            finally
            {
                dc.Pop();
            }
        }

        private static HashSet<string> CollectDeletedMasterShapeIds(VsdxShape shape, HashSet<string> inheritedDeleted)
        {
            HashSet<string> nextDeleted = inheritedDeleted;
            if (shape.Children.Count > 0)
            {
                for (int i = 0; i < shape.Children.Count; i++)
                {
                    var ch = shape.Children[i];
                    if (ch.Deleted && !string.IsNullOrEmpty(ch.MasterShapeId))
                    {
                        if (nextDeleted == null)
                            nextDeleted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        else if (ReferenceEquals(nextDeleted, inheritedDeleted))
                            nextDeleted = new HashSet<string>(inheritedDeleted, StringComparer.OrdinalIgnoreCase);
                        nextDeleted.Add(ch.MasterShapeId);
                    }
                }
            }
            return nextDeleted;
        }

        private static bool TryBuildShapeTransform(
            VsdxDocument doc,
            VsdxShape shape,
            VsdxShape masterShape,
            double parentScaleX,
            double parentScaleY,
            bool parentFlipX,
            bool parentFlipY,
            bool isPureMasterChild,
            out Matrix transform,
            out double width,
            out double height,
            out double geomScaleX,
            out double geomScaleY,
            out bool totalFlipX,
            out bool totalFlipY)
        {
            double effParentSx = isPureMasterChild ? parentScaleX : 1.0;
            double effParentSy = isPureMasterChild ? parentScaleY : 1.0;

            double masterW = masterShape != null ? VsdxStyleResolver.GetOwnCellDouble(masterShape, "Width", 0) : 0;
            double masterH = masterShape != null ? VsdxStyleResolver.GetOwnCellDouble(masterShape, "Height", 0) : 0;

            bool hasLocalW = VsdxStyleResolver.HasLocalCellValue(shape, "Width");
            bool hasLocalH = VsdxStyleResolver.HasLocalCellValue(shape, "Height");
            width = hasLocalW
                ? VsdxStyleResolver.GetOwnCellDouble(shape, "Width", 0)
                : (masterW > 0 ? masterW * effParentSx : VsdxStyleResolver.GetCellDouble(doc, shape, masterShape, "Width", 0));
            height = hasLocalH
                ? VsdxStyleResolver.GetOwnCellDouble(shape, "Height", 0)
                : (masterH > 0 ? masterH * effParentSy : VsdxStyleResolver.GetCellDouble(doc, shape, masterShape, "Height", 0));

            width = VsdxGeometryBuilder.SanitizeDimension(width);
            height = VsdxGeometryBuilder.SanitizeDimension(height);

            geomScaleX = (masterShape != null && Math.Abs(masterW) > 1e-6 && Math.Abs(width) > 1e-6)
                ? VsdxGeometryBuilder.SanitizeScale(Math.Abs(width / masterW))
                : 1.0;
            geomScaleY = (masterShape != null && Math.Abs(masterH) > 1e-6 && Math.Abs(height) > 1e-6)
                ? VsdxGeometryBuilder.SanitizeScale(Math.Abs(height / masterH))
                : 1.0;

            double pinX = VsdxStyleResolver.HasLocalCellValue(shape, "PinX")
                ? VsdxStyleResolver.GetOwnCellDouble(shape, "PinX", 0)
                : VsdxStyleResolver.GetCellDouble(doc, shape, masterShape, "PinX", 0) * effParentSx;
            double pinY = VsdxStyleResolver.HasLocalCellValue(shape, "PinY")
                ? VsdxStyleResolver.GetOwnCellDouble(shape, "PinY", 0)
                : VsdxStyleResolver.GetCellDouble(doc, shape, masterShape, "PinY", 0) * effParentSy;
            double locPinX = VsdxStyleResolver.HasLocalCellValue(shape, "LocPinX")
                ? VsdxStyleResolver.GetOwnCellDouble(shape, "LocPinX", width * 0.5)
                : (masterShape != null && VsdxStyleResolver.HasLocalCellValue(masterShape, "LocPinX")
                    ? VsdxStyleResolver.GetOwnCellDouble(masterShape, "LocPinX", masterW * 0.5) * geomScaleX
                    : width * 0.5);
            double locPinY = VsdxStyleResolver.HasLocalCellValue(shape, "LocPinY")
                ? VsdxStyleResolver.GetOwnCellDouble(shape, "LocPinY", height * 0.5)
                : (masterShape != null && VsdxStyleResolver.HasLocalCellValue(masterShape, "LocPinY")
                    ? VsdxStyleResolver.GetOwnCellDouble(masterShape, "LocPinY", masterH * 0.5) * geomScaleY
                    : height * 0.5);

            double angleRad = VsdxStyleResolver.GetCellDouble(doc, shape, masterShape, "Angle", 0);

            pinX = VsdxGeometryBuilder.SanitizeDimension(pinX);
            pinY = VsdxGeometryBuilder.SanitizeDimension(pinY);
            locPinX = VsdxGeometryBuilder.SanitizeDimension(locPinX, width * 0.5);
            locPinY = VsdxGeometryBuilder.SanitizeDimension(locPinY, height * 0.5);
            angleRad = VsdxGeometryBuilder.SanitizeDimension(angleRad);

            bool flipX = VsdxStyleResolver.GetCellBool(doc, shape, masterShape, "FlipX", false);
            bool flipY = VsdxStyleResolver.GetCellBool(doc, shape, masterShape, "FlipY", false);
            totalFlipX = parentFlipX ^ flipX;
            totalFlipY = parentFlipY ^ flipY;

            transform = Matrix.Identity;
            transform.Translate(-locPinX, -locPinY);
            if (flipX || flipY)
                transform.Scale(flipX ? -1.0 : 1.0, flipY ? -1.0 : 1.0);
            if (Math.Abs(angleRad) > 1e-6)
                transform.Rotate(angleRad * 180.0 / Math.PI);
            transform.Translate(pinX, pinY);

            return VsdxGeometryBuilder.IsFiniteMatrix(transform);
        }

        private static bool ShouldDrawGroupBackgroundBehind(
            VsdxDocument doc,
            VsdxShape shape,
            VsdxShape masterShape,
            double width,
            double height,
            double geomScaleX,
            double geomScaleY)
        {
            if (shape.Cells.ContainsKey("TextBkgnd"))
                return true;

            double tpX = VsdxStyleResolver.GetScaledTextCellDouble(doc, shape, masterShape, "TxtPinX", geomScaleX, width * 0.5);
            double tpY = VsdxStyleResolver.GetScaledTextCellDouble(doc, shape, masterShape, "TxtPinY", geomScaleY, height * 0.5);
            double minX = Math.Min(0, width), maxX = Math.Max(0, width);
            double minY = Math.Min(0, height), maxY = Math.Max(0, height);
            bool txtInsideGroup = tpX >= minX && tpX <= maxX && tpY >= minY && tpY <= maxY;
            return !txtInsideGroup;
        }

        private static void RenderOrderedChildren(
            DrawingContext dc,
            VsdxDocument doc,
            VsdxPage page,
            VsdxMaster master,
            List<(VsdxShape Shape, bool IsFromMaster)> effectiveChildren,
            double geomScaleX,
            double geomScaleY,
            double pixelsPerDip,
            HashSet<string> nextDeleted,
            bool totalFlipX,
            bool totalFlipY,
            int nextDepth)
        {
            int count = effectiveChildren.Count;
            if (count == 0)
                return;

            (VsdxShape Shape, bool IsFromMaster, int Level, int Order)[] sorted = null;
            if (count > 1)
            {
                for (int i = 0; i < count; i++)
                {
                    var entry = effectiveChildren[i];
                    int dl = entry.IsFromMaster
                        ? ResolveShapeDisplayLevel(doc, EmptyShapeInstance, master, forcedMasterShape: entry.Shape)
                        : ResolveShapeDisplayLevel(doc, entry.Shape, master);

                    if (sorted == null && dl != 0)
                    {
                        sorted = new (VsdxShape, bool, int, int)[count];
                        for (int k = 0; k < i; k++)
                        {
                            var prev = effectiveChildren[k];
                            sorted[k] = (prev.Shape, prev.IsFromMaster, 0, k);
                        }
                    }

                    if (sorted != null)
                    {
                        sorted[i] = (entry.Shape, entry.IsFromMaster, dl, i);
                    }
                }
            }

            if (sorted != null)
            {
                Array.Sort(sorted, ChildShapeDisplayOrderComparison);
                for (int i = 0; i < sorted.Length; i++)
                {
                    var entry = sorted[i];
                    if (entry.IsFromMaster)
                    {
                        RenderShape(dc, doc, page, EmptyShapeInstance, master, geomScaleX, geomScaleY, pixelsPerDip,
                            forcedMasterShape: entry.Shape, deletedMasterShapes: nextDeleted,
                            parentFlipX: totalFlipX, parentFlipY: totalFlipY, depth: nextDepth);
                    }
                    else
                    {
                        RenderShape(dc, doc, page, entry.Shape, master, geomScaleX, geomScaleY, pixelsPerDip,
                            deletedMasterShapes: nextDeleted,
                            parentFlipX: totalFlipX, parentFlipY: totalFlipY, depth: nextDepth);
                    }
                }
            }
            else
            {
                for (int i = 0; i < count; i++)
                {
                    var entry = effectiveChildren[i];
                    if (entry.IsFromMaster)
                    {
                        RenderShape(dc, doc, page, EmptyShapeInstance, master, geomScaleX, geomScaleY, pixelsPerDip,
                            forcedMasterShape: entry.Shape, deletedMasterShapes: nextDeleted,
                            parentFlipX: totalFlipX, parentFlipY: totalFlipY, depth: nextDepth);
                    }
                    else
                    {
                        RenderShape(dc, doc, page, entry.Shape, master, geomScaleX, geomScaleY, pixelsPerDip,
                            deletedMasterShapes: nextDeleted,
                            parentFlipX: totalFlipX, parentFlipY: totalFlipY, depth: nextDepth);
                    }
                }
            }
        }

        private static List<(VsdxShape Shape, bool IsFromMaster)> MergeChildShapes(
            VsdxShape shape,
            VsdxShape masterShape,
            HashSet<string> deletedMasterShapes)
        {
            var result = new List<(VsdxShape, bool)>();
            if (shape.Children.Count > 0)
            {
                if (masterShape != null && masterShape.Children.Count > 0)
                {
                    var masterIndexById = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    for (int mi = 0; mi < masterShape.Children.Count; mi++)
                    {
                        var mc = masterShape.Children[mi];
                        if (!string.IsNullOrEmpty(mc.Id) && !masterIndexById.ContainsKey(mc.Id))
                            masterIndexById[mc.Id] = mi;
                    }

                    var overriddenMasterIndices = new HashSet<int>();
                    int lastOverrideIdx = -1;
                    for (int si = 0; si < shape.Children.Count; si++)
                    {
                        var sc = shape.Children[si];
                        if (!string.IsNullOrEmpty(sc.MasterShapeId) &&
                            masterIndexById.TryGetValue(sc.MasterShapeId, out int mIdx) &&
                            overriddenMasterIndices.Add(mIdx))
                        {
                            lastOverrideIdx = si;
                        }
                    }

                    if (lastOverrideIdx < 0)
                    {
                        for (int mi = 0; mi < masterShape.Children.Count; mi++)
                        {
                            var mc = masterShape.Children[mi];
                            if (mc.Deleted) continue;
                            if (deletedMasterShapes != null && deletedMasterShapes.Contains(mc.Id)) continue;
                            result.Add((mc, true));
                        }
                        for (int si = 0; si < shape.Children.Count; si++)
                        {
                            var sc = shape.Children[si];
                            if (!sc.Deleted)
                                result.Add((sc, false));
                        }
                        return result;
                    }

                    var emittedMaster = new HashSet<int>();
                    int nextMasterPos = 0;
                    for (int si = 0; si < shape.Children.Count; si++)
                    {
                        var sc = shape.Children[si];
                        int mIdx = -1;
                        bool isOverride = !string.IsNullOrEmpty(sc.MasterShapeId) &&
                                          masterIndexById.TryGetValue(sc.MasterShapeId, out mIdx) &&
                                          emittedMaster.Add(mIdx);

                        if (isOverride)
                        {
                            while (nextMasterPos < mIdx)
                            {
                                if (!overriddenMasterIndices.Contains(nextMasterPos) && emittedMaster.Add(nextMasterPos))
                                {
                                    var mc = masterShape.Children[nextMasterPos];
                                    if (!mc.Deleted && (deletedMasterShapes == null || !deletedMasterShapes.Contains(mc.Id)))
                                        result.Add((mc, true));
                                }
                                nextMasterPos++;
                            }

                            if (!sc.Deleted)
                                result.Add((sc, false));

                            if (nextMasterPos == mIdx)
                                nextMasterPos++;

                            if (si == lastOverrideIdx)
                            {
                                while (nextMasterPos < masterShape.Children.Count)
                                {
                                    if (!overriddenMasterIndices.Contains(nextMasterPos) && emittedMaster.Add(nextMasterPos))
                                    {
                                        var mc = masterShape.Children[nextMasterPos];
                                        if (!mc.Deleted && (deletedMasterShapes == null || !deletedMasterShapes.Contains(mc.Id)))
                                            result.Add((mc, true));
                                    }
                                    nextMasterPos++;
                                }
                            }
                        }
                        else if (!sc.Deleted)
                        {
                            result.Add((sc, false));
                        }
                    }

                    return result;
                }

                for (int si = 0; si < shape.Children.Count; si++)
                {
                    var sc = shape.Children[si];
                    if (!sc.Deleted)
                        result.Add((sc, false));
                }
                return result;
            }

            if (masterShape != null && masterShape.Children.Count > 0)
            {
                for (int mi = 0; mi < masterShape.Children.Count; mi++)
                {
                    var mc = masterShape.Children[mi];
                    if (mc.Deleted) continue;
                    if (deletedMasterShapes != null && deletedMasterShapes.Contains(mc.Id)) continue;
                    result.Add((mc, true));
                }
            }

            return result;
        }

        private static List<VsdxGeometrySection> MergeGeometries(VsdxShape shape, VsdxShape masterShape)
        {
            bool hasShapeGeoms = shape.Geometries.Count > 0;
            bool hasMasterGeoms = masterShape != null && masterShape.Geometries.Count > 0;
            if (!hasShapeGeoms && !hasMasterGeoms)
                return EmptyGeometries;

            // Fast path: shape-only geometries (AcquireRowBuffer filters Deleted rows directly without dictionary cloning)
            if (!hasMasterGeoms)
            {
                var direct = new List<VsdxGeometrySection>(shape.Geometries.Count);
                foreach (var sg in shape.Geometries.Values)
                {
                    if (sg.NoShow == true || sg.Rows.Count == 0)
                        continue;

                    bool hasAnyActiveRow = false;
                    foreach (var row in sg.Rows.Values)
                    {
                        if (!row.Deleted)
                        {
                            hasAnyActiveRow = true;
                            break;
                        }
                    }
                    if (hasAnyActiveRow)
                        direct.Add(sg);
                }
                return direct.Count > 0 ? direct : EmptyGeometries;
            }

            // Merged path: shape has local geometry overrides on top of master geometries
            var indices = new SortedSet<int>();
            foreach (int k in masterShape.Geometries.Keys) indices.Add(k);
            foreach (int k in shape.Geometries.Keys) indices.Add(k);

            var result = new List<VsdxGeometrySection>(indices.Count);
            foreach (int ix in indices)
            {
                masterShape.Geometries.TryGetValue(ix, out var mg);
                shape.Geometries.TryGetValue(ix, out var sg);

                bool noShow = sg?.NoShow ?? mg?.NoShow ?? false;
                if (noShow)
                    continue;

                var merged = new VsdxGeometrySection
                {
                    Index = ix,
                    NoFill = sg?.NoFill ?? mg?.NoFill ?? false,
                    NoLine = sg?.NoLine ?? mg?.NoLine ?? false,
                    NoShow = false
                };

                bool scaleMasterCoords = sg == null;
                if (mg != null)
                {
                    foreach (var kv in mg.Rows)
                    {
                        if (kv.Value.Deleted) continue;
                        merged.Rows[kv.Key] = CloneRow(kv.Value, fromMaster: scaleMasterCoords);
                    }
                }
                if (sg != null)
                {
                    foreach (var kv in sg.Rows)
                    {
                        if (kv.Value.Deleted)
                        {
                            merged.Rows.Remove(kv.Key);
                            continue;
                        }
                        if (merged.Rows.TryGetValue(kv.Key, out var existing))
                        {
                            if (!string.IsNullOrEmpty(kv.Value.Type))
                                existing.Type = kv.Value.Type;
                            foreach (var ck in kv.Value.Cells)
                            {
                                existing.Cells[ck.Key] = ck.Value;
                                existing.InheritedCells.Remove(ck.Key);
                            }
                        }
                        else
                        {
                            merged.Rows[kv.Key] = CloneRow(kv.Value, fromMaster: false);
                        }
                    }
                }

                if (merged.Rows.Count > 0)
                    result.Add(merged);
            }

            return result.Count > 0 ? result : EmptyGeometries;
        }

        private static VsdxGeometryRow CloneRow(VsdxGeometryRow src, bool fromMaster)
        {
            var r = new VsdxGeometryRow { Index = src.Index, Type = src.Type, Deleted = src.Deleted };
            foreach (var kv in src.Cells)
            {
                r.Cells[kv.Key] = kv.Value;
                if (fromMaster)
                    r.InheritedCells.Add(kv.Key);
            }
            return r;
        }

        private static void RenderGeometries(
            DrawingContext dc,
            VsdxDocument doc,
            VsdxPage page,
            VsdxShape shape,
            VsdxShape masterShape,
            List<VsdxGeometrySection> geoms,
            bool useMasterGeomsDirectly,
            double shapeW,
            double shapeH,
            double geomScaleX,
            double geomScaleY,
            bool strokeOnly,
            PageWireIndex wireIndex = null,
            int shapeOrder = 0,
            Matrix shapeMatrix = default,
            Matrix pageMatrix = default)
        {
            var fillBrush = strokeOnly ? null : VsdxBrushFactory.CreateFillBrush(doc, page, shape, masterShape, shapeW, shapeH);
            var pen = VsdxBrushFactory.CreateLinePen(doc, page, shape, masterShape, out Color lineColor, out double lineWeightInches);
            if (fillBrush == null && pen == null)
                return;

            double rounding = Math.Max(0, VsdxGeometryBuilder.SanitizeDimension(VsdxStyleResolver.GetCellDouble(doc, shape, masterShape, "Rounding", 0)));

            int beginArrow = pen != null ? VsdxStyleResolver.GetLineProperty(doc, page, shape, masterShape, "BeginArrow", 0) : 0;
            int endArrow = pen != null ? VsdxStyleResolver.GetLineProperty(doc, page, shape, masterShape, "EndArrow", 0) : 0;
            int beginArrowSize = beginArrow > 0 ? VsdxStyleResolver.GetLineProperty(doc, page, shape, masterShape, "BeginArrowSize", 2) : 2;
            int endArrowSize = endArrow > 0 ? VsdxStyleResolver.GetLineProperty(doc, page, shape, masterShape, "EndArrowSize", 2) : 2;

            double pageScale = page != null ? page.DrawingScaleFactor : 1.0;
            double beginTrimInches = beginArrow > 0 ? VsdxArrowRenderer.GetStrokeTrimDistanceInches(beginArrow, beginArrowSize, lineWeightInches, pageScale) : 0.0;
            double endTrimInches = endArrow > 0 ? VsdxArrowRenderer.GetStrokeTrimDistanceInches(endArrow, endArrowSize, lineWeightInches, pageScale) : 0.0;

            // Resolve effective connector line jumps
            int effJumpMode = 0;
            int effJumpStyle = 0;
            double jumpRadiusDip = 4.0;
            Matrix shapeToPageDip = Matrix.Identity;
            if (wireIndex != null && pen != null && VsdxStyleResolver.IsConnectorShape(doc, shape, masterShape))
            {
                int conJumpCode = VsdxStyleResolver.GetCellInt(doc, shape, masterShape, "ConLineJumpCode", 0);
                int pageJumpCode = page != null ? page.PageLineJumpCode : 1;
                if (conJumpCode == 0)
                {
                    effJumpMode = pageJumpCode;
                }
                else if (conJumpCode == 1)
                {
                    effJumpMode = 0;
                }
                else
                {
                    effJumpMode = conJumpCode - 1;
                }

                if (effJumpMode > 0)
                {
                    int conJumpStyle = VsdxStyleResolver.GetCellInt(doc, shape, masterShape, "ConLineJumpStyle", 0);
                    effJumpStyle = conJumpStyle > 0 ? conJumpStyle - 1 : (page != null ? page.PageLineJumpStyle : 0);
                    double jFactor = page != null ? Math.Max(0.25, Math.Min(3.0, (page.LineJumpFactorX + page.LineJumpFactorY) * 0.5)) : 0.667;
                    jumpRadiusDip = Math.Max(3.0, Math.Min(10.0, 6.0 * jFactor * pageScale));
                    shapeToPageDip = Matrix.Multiply(shapeMatrix, pageMatrix);
                }
            }

            int shdwPat = (!strokeOnly && fillBrush != null) ? VsdxStyleResolver.GetCellInt(doc, shape, masterShape, "ShdwPattern", 0) : 0;
            SolidColorBrush shBrush = null;
            TranslateTransform shTransform = null;
            if (shdwPat != 0)
            {
                double shdwOffX = VsdxGeometryBuilder.SanitizeDimension(VsdxStyleResolver.GetCellDouble(doc, shape, masterShape, "ShdwOffsetX", 0.04), 0.04) * pageScale;
                double shdwOffY = VsdxGeometryBuilder.SanitizeDimension(VsdxStyleResolver.GetCellDouble(doc, shape, masterShape, "ShdwOffsetY", -0.04), -0.04) * pageScale;
                var shColor = VsdxStyleResolver.ResolveColor(doc, page, shape, masterShape, "ShdwForegnd", Color.FromRgb(160, 160, 160));
                shBrush = RenderResourceCache.GetFrozenBrush(Color.FromArgb(64, shColor.R, shColor.G, shColor.B));
                shTransform = new TranslateTransform(shdwOffX, shdwOffY);
                shTransform.Freeze();
            }
            else if (!strokeOnly && fillBrush != null &&
                     VsdxStyleResolver.TryResolveThemeShadow(doc, page, shape, masterShape, out double tShdwOffX, out double tShdwOffY, out Color tShdwColor) &&
                     tShdwColor.A > 0)
            {
                shBrush = RenderResourceCache.GetFrozenBrush(tShdwColor);
                shTransform = new TranslateTransform(tShdwOffX, tShdwOffY);
                shTransform.Freeze();
            }

            bool penIsDashed = pen != null && pen.DashStyle != null && pen.DashStyle != DashStyles.Solid;
            var builtSections = new List<(BuiltVisioGeometry Built, bool AllowFill, bool AllowLine, bool NeedsDashedStroke)>();
            int filledCount = 0;

            if (useMasterGeomsDirectly)
            {
                foreach (var masterSection in masterShape.Geometries.Values)
                {
                    if (masterSection.NoShow == true || masterSection.Rows.Count == 0)
                        continue;

                    bool allowFill = !strokeOnly && masterSection.NoFill != true && fillBrush != null;
                    bool allowLine = masterSection.NoLine != true && pen != null;
                    if (!allowFill && !allowLine)
                        continue;

                    bool needsDashedStroke = allowLine && penIsDashed;
                    BuiltVisioGeometry built = (allowLine && effJumpMode > 0)
                        ? VsdxGeometryBuilder.BuildConnectorGeometryWithJumps(
                            masterSection, shapeW, shapeH, geomScaleX, geomScaleY, allowFill, rounding, needsDashedStroke,
                            allInherited: true, beginTrimInches, endTrimInches, wireIndex, shapeOrder, shapeToPageDip, effJumpMode, effJumpStyle, jumpRadiusDip)
                        : VsdxGeometryBuilder.GetOrBuildMasterGeometry(
                            masterShape, masterSection, shapeW, shapeH, geomScaleX, geomScaleY, allowFill, rounding, needsDashedStroke,
                            beginTrimInches, endTrimInches);
                    if (built.Geometry != null)
                    {
                        builtSections.Add((built, allowFill, allowLine, needsDashedStroke));
                        if (allowFill) filledCount++;
                    }
                }
            }
            else
            {
                for (int i = 0; i < geoms.Count; i++)
                {
                    var geom = geoms[i];
                    bool allowFill = !strokeOnly && geom.NoFill != true && fillBrush != null;
                    bool allowLine = geom.NoLine != true && pen != null;
                    if (!allowFill && !allowLine)
                        continue;

                    bool needsDashedStroke = allowLine && penIsDashed;
                    BuiltVisioGeometry built = (allowLine && effJumpMode > 0)
                        ? VsdxGeometryBuilder.BuildConnectorGeometryWithJumps(
                            geom, shapeW, shapeH, geomScaleX, geomScaleY, allowFill, rounding, needsDashedStroke,
                            allInherited: false, beginTrimInches, endTrimInches, wireIndex, shapeOrder, shapeToPageDip, effJumpMode, effJumpStyle, jumpRadiusDip)
                        : VsdxGeometryBuilder.BuildGeometry(
                            geom, shapeW, shapeH, geomScaleX, geomScaleY, allowFill, rounding, needsDashedStroke,
                            beginTrimInches, endTrimInches);
                    if (built.Geometry != null)
                    {
                        builtSections.Add((built, allowFill, allowLine, needsDashedStroke));
                        if (allowFill) filledCount++;
                    }
                }
            }

            if (builtSections.Count == 0)
                return;

            if (filledCount >= 2)
            {
                var group = new GeometryGroup { FillRule = FillRule.Nonzero };
                for (int i = 0; i < builtSections.Count; i++)
                {
                    if (builtSections[i].AllowFill)
                        group.Children.Add(builtSections[i].Built.Geometry);
                }
                group.Freeze();

                if (shBrush != null && shTransform != null)
                {
                    dc.PushTransform(shTransform);
                    dc.PushTransform(InvDipScaleTransform);
                    dc.DrawGeometry(shBrush, null, group);
                    dc.Pop();
                    dc.Pop();
                }

                dc.PushTransform(InvDipScaleTransform);
                try
                {
                    dc.DrawGeometry(fillBrush, null, group);
                }
                finally
                {
                    dc.Pop();
                }

                for (int i = 0; i < builtSections.Count; i++)
                {
                    var entry = builtSections[i];
                    if (entry.AllowLine)
                    {
                        DrawBuiltGeometrySection(
                            dc, entry.Built, allowFill: false, entry.AllowLine, entry.NeedsDashedStroke,
                            fillBrush, pen, shBrush: null, shTransform: null,
                            beginArrow, beginArrowSize, endArrow, endArrowSize, lineWeightInches, lineColor, pageScale);
                    }
                }
            }
            else
            {
                for (int i = 0; i < builtSections.Count; i++)
                {
                    var entry = builtSections[i];
                    DrawBuiltGeometrySection(
                        dc, entry.Built, entry.AllowFill, entry.AllowLine, entry.NeedsDashedStroke,
                        fillBrush, pen, shBrush, shTransform,
                        beginArrow, beginArrowSize, endArrow, endArrowSize, lineWeightInches, lineColor, pageScale);
                }
            }
        }

        private static void DrawBuiltGeometrySection(
            DrawingContext dc,
            BuiltVisioGeometry built,
            bool allowFill,
            bool allowLine,
            bool needsDashedStroke,
            Brush fillBrush,
            Pen pen,
            SolidColorBrush shBrush,
            TranslateTransform shTransform,
            int beginArrow,
            int beginArrowSize,
            int endArrow,
            int endArrowSize,
            double lineWeightInches,
            Color lineColor,
            double pageScale)
        {
            if (built.Geometry == null)
                return;

            if (shBrush != null && shTransform != null && allowFill)
            {
                dc.PushTransform(shTransform);
                dc.PushTransform(InvDipScaleTransform);
                dc.DrawGeometry(shBrush, null, built.Geometry);
                dc.Pop();
                dc.Pop();
            }

            // Draw both geometry and arrowheads inside the same InvDipScaleTransform DIP coordinate space
            dc.PushTransform(InvDipScaleTransform);
            try
            {
                bool useCanonicalDashStroke = needsDashedStroke && built.DashedStrokeGeometry != null && lineWeightInches <= 0.1 * pageScale;
                if (useCanonicalDashStroke)
                {
                    if (allowFill)
                        dc.DrawGeometry(fillBrush, null, built.Geometry);
                    dc.DrawGeometry(null, pen, built.DashedStrokeGeometry);
                }
                else
                {
                    dc.DrawGeometry(allowFill ? fillBrush : null, allowLine ? pen : null, built.Geometry);
                }

                if (allowLine && !built.IsClosed && built.HasEndpoints)
                {
                    if (beginArrow > 0)
                        VsdxArrowRenderer.DrawVisioArrow(dc, built.StartPoint, -built.StartTangent, beginArrow, beginArrowSize, lineWeightInches, lineColor, pageScale);
                    if (endArrow > 0)
                        VsdxArrowRenderer.DrawVisioArrow(dc, built.EndPoint, built.EndTangent, endArrow, endArrowSize, lineWeightInches, lineColor, pageScale);
                }
            }
            finally
            {
                dc.Pop();
            }
        }
    }
}
