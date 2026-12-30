using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using EddxViewer.Rendering;
using EddxViewer.Shared;

namespace EddxViewer.Viewers.Vsdx
{
    internal readonly struct BuiltVisioGeometry
    {
        public BuiltVisioGeometry(
            StreamGeometry geometry,
            StreamGeometry dashedStrokeGeometry,
            bool isClosed,
            bool hasEndpoints,
            Point startPoint,
            Vector startTangent,
            Point endPoint,
            Vector endTangent)
        {
            Geometry = geometry;
            DashedStrokeGeometry = dashedStrokeGeometry;
            IsClosed = isClosed;
            HasEndpoints = hasEndpoints;
            StartPoint = startPoint;
            StartTangent = startTangent;
            EndPoint = endPoint;
            EndTangent = endTangent;
        }

        public StreamGeometry Geometry { get; }
        public StreamGeometry DashedStrokeGeometry { get; }
        public bool IsClosed { get; }
        public bool HasEndpoints { get; }
        public Point StartPoint { get; }
        public Vector StartTangent { get; }
        public Point EndPoint { get; }
        public Vector EndTangent { get; }
    }

    internal static class VsdxGeometryBuilder
    {
        private const double MaxSafeCoordinate = 1e6;
        private const int MasterGeometryCacheCapacity = 2048;

        private static readonly Regex FuncArgsRegex = new Regex(
            @"^\s*[A-Za-z]+\s*\((.*)\)\s*$",
            RegexOptions.Singleline | RegexOptions.Compiled);

        private static readonly LruCache<MasterGeometryCacheKey, BuiltVisioGeometry> MasterGeometryCache =
            new LruCache<MasterGeometryCacheKey, BuiltVisioGeometry>(MasterGeometryCacheCapacity);

        [ThreadStatic]
        private static List<VsdxGeometryRow> t_rowBuffer;

        private readonly struct MasterGeometryCacheKey : IEquatable<MasterGeometryCacheKey>
        {
            private readonly VsdxShape _masterShape;
            private readonly int _sectionIndex;
            private readonly double _width;
            private readonly double _height;
            private readonly double _scaleX;
            private readonly double _scaleY;
            private readonly double _rounding;
            private readonly double _beginTrim;
            private readonly double _endTrim;
            private readonly byte _flags;

            public MasterGeometryCacheKey(
                VsdxShape masterShape,
                int sectionIndex,
                double width,
                double height,
                double scaleX,
                double scaleY,
                bool isFilled,
                double rounding,
                bool needsDashedStroke,
                double beginTrim,
                double endTrim)
            {
                _masterShape = masterShape;
                _sectionIndex = sectionIndex;
                _width = Math.Round(width, 5);
                _height = Math.Round(height, 5);
                _scaleX = Math.Round(scaleX, 5);
                _scaleY = Math.Round(scaleY, 5);
                _rounding = Math.Round(rounding, 5);
                _beginTrim = Math.Round(beginTrim, 5);
                _endTrim = Math.Round(endTrim, 5);
                _flags = (byte)((isFilled ? 1 : 0) | (needsDashedStroke ? 2 : 0));
            }

            public bool Equals(MasterGeometryCacheKey other)
            {
                return ReferenceEquals(_masterShape, other._masterShape) &&
                       _sectionIndex == other._sectionIndex &&
                       _flags == other._flags &&
                       _scaleX.Equals(other._scaleX) &&
                       _scaleY.Equals(other._scaleY) &&
                       _width.Equals(other._width) &&
                       _height.Equals(other._height) &&
                       _rounding.Equals(other._rounding) &&
                       _beginTrim.Equals(other._beginTrim) &&
                       _endTrim.Equals(other._endTrim);
            }

            public override bool Equals(object obj)
            {
                return obj is MasterGeometryCacheKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = RuntimeHelpers.GetHashCode(_masterShape);
                    hash = (hash * 397) ^ _sectionIndex;
                    hash = (hash * 397) ^ _scaleX.GetHashCode();
                    hash = (hash * 397) ^ _scaleY.GetHashCode();
                    hash = (hash * 397) ^ _width.GetHashCode();
                    hash = (hash * 397) ^ _height.GetHashCode();
                    hash = (hash * 397) ^ _rounding.GetHashCode();
                    hash = (hash * 397) ^ _beginTrim.GetHashCode();
                    hash = (hash * 397) ^ _endTrim.GetHashCode();
                    hash = (hash * 397) ^ _flags;
                    return hash;
                }
            }
        }

        private struct PathEndpointTracker
        {
            public Point Current;
            public Point FigureStart;
            public bool FigureOpen;
            public bool IsClosed;
            public bool HasFirstSegment;
            public Point FirstStart;
            public Vector FirstTangent;
            public Point LastEnd;
            public Vector LastTangent;
        }

        internal static void ClearCache()
        {
            MasterGeometryCache.Clear();
        }

        internal static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

        internal static bool IsSafeCoord(double v) => !double.IsNaN(v) && !double.IsInfinity(v) && Math.Abs(v) <= MaxSafeCoordinate;

        internal static bool IsFinitePoint(Point p) => IsSafeCoord(p.X) && IsSafeCoord(p.Y);

        internal static bool IsFiniteSize(Size s)
        {
            return IsSafeCoord(s.Width) && IsSafeCoord(s.Height) && s.Width > 1e-8 && s.Height > 1e-8;
        }

        internal static bool IsFiniteMatrix(Matrix m)
        {
            return IsSafeCoord(m.M11) && IsSafeCoord(m.M12) &&
                   IsSafeCoord(m.M21) && IsSafeCoord(m.M22) &&
                   IsSafeCoord(m.OffsetX) && IsSafeCoord(m.OffsetY);
        }

        internal static double SanitizeDimension(double v, double fallback = 0.0)
        {
            return IsSafeCoord(v) ? v : fallback;
        }

        internal static double SanitizeScale(double v)
        {
            return IsSafeCoord(v) && Math.Abs(v) > 1e-9 ? v : 1.0;
        }

        internal static BuiltVisioGeometry GetOrBuildMasterGeometry(
            VsdxShape masterShape,
            VsdxGeometrySection masterSection,
            double w,
            double h,
            double sx,
            double sy,
            bool isFilled,
            double rounding,
            bool needsDashedStroke,
            double beginTrimInches = 0.0,
            double endTrimInches = 0.0)
        {
            if (masterShape == null || masterSection == null || masterSection.Rows.Count == 0)
                return default;

            double safeW = SanitizeDimension(w);
            double safeH = SanitizeDimension(h);
            double safeSx = SanitizeScale(sx);
            double safeSy = SanitizeScale(sy);
            double safeRounding = IsSafeCoord(rounding) && rounding > 0 ? rounding : 0.0;
            double safeBeginTrim = IsSafeCoord(beginTrimInches) && beginTrimInches > 0 ? beginTrimInches : 0.0;
            double safeEndTrim = IsSafeCoord(endTrimInches) && endTrimInches > 0 ? endTrimInches : 0.0;

            var key = new MasterGeometryCacheKey(
                masterShape,
                masterSection.Index,
                safeW,
                safeH,
                safeSx,
                safeSy,
                isFilled,
                safeRounding,
                needsDashedStroke,
                safeBeginTrim,
                safeEndTrim);

            if (MasterGeometryCache.TryGetValue(key, out var cached))
                return cached;

            var built = BuildGeometryCore(
                masterSection,
                safeW,
                safeH,
                safeSx,
                safeSy,
                isFilled,
                safeRounding,
                needsDashedStroke,
                allInherited: true,
                beginTrimInches: safeBeginTrim,
                endTrimInches: safeEndTrim);

            MasterGeometryCache.Set(key, built);
            return built;
        }

        internal static BuiltVisioGeometry BuildGeometry(
            VsdxGeometrySection geom,
            double w,
            double h,
            double sx,
            double sy,
            bool isFilled,
            double rounding,
            bool needsDashedStroke,
            double beginTrimInches = 0.0,
            double endTrimInches = 0.0)
        {
            if (geom == null || geom.Rows.Count == 0)
                return default;

            return BuildGeometryCore(
                geom,
                SanitizeDimension(w),
                SanitizeDimension(h),
                SanitizeScale(sx),
                SanitizeScale(sy),
                isFilled,
                IsSafeCoord(rounding) && rounding > 0 ? rounding : 0.0,
                needsDashedStroke,
                allInherited: false,
                beginTrimInches: IsSafeCoord(beginTrimInches) && beginTrimInches > 0 ? beginTrimInches : 0.0,
                endTrimInches: IsSafeCoord(endTrimInches) && endTrimInches > 0 ? endTrimInches : 0.0);
        }

        internal static bool TryCollectConnectorWireSegments(
            VsdxGeometrySection geom,
            int shapeOrder,
            double w,
            double h,
            double sx,
            double sy,
            bool allInherited,
            Matrix shapeToPageDip,
            List<PageWireSegment> target)
        {
            if (geom == null || geom.Rows.Count < 2 || target == null)
                return false;

            var rows = AcquireRowBuffer(geom.Rows);
            try
            {
                if (rows.Count < 2 || !AreAllStraightPolylineRows(rows))
                    return false;

                bool addedAny = false;
                Point cur = default;
                bool hasCur = false;
                for (int i = 0; i < rows.Count; i++)
                {
                    var r = rows[i];
                    bool rel = r.Type.StartsWith("Rel", StringComparison.Ordinal);
                    Point localIn = rel
                        ? new Point(RowDouble(r, "X", 0) * w, RowDouble(r, "Y", 0) * h)
                        : new Point(RowCoord(r, "X", 0, sx, allInherited), RowCoord(r, "Y", 0, sy, allInherited));
                    if (!IsFinitePoint(localIn))
                    {
                        hasCur = false;
                        continue;
                    }

                    Point pageDip = shapeToPageDip.Transform(localIn);
                    if (!IsFinitePoint(pageDip))
                    {
                        hasCur = false;
                        continue;
                    }

                    if (r.Type == "MoveTo" || r.Type == "RelMoveTo" || !hasCur)
                    {
                        cur = pageDip;
                        hasCur = true;
                        continue;
                    }

                    double dx = Math.Abs(pageDip.X - cur.X);
                    double dy = Math.Abs(pageDip.Y - cur.Y);
                    if (dx > 1.0 || dy > 1.0)
                    {
                        target.Add(new PageWireSegment
                        {
                            ShapeOrder = shapeOrder,
                            A = cur,
                            B = pageDip,
                            IsHorizontal = dy <= 0.6 && dx > 2.0,
                            IsVertical = dx <= 0.6 && dy > 2.0
                        });
                        addedAny = true;
                    }
                    cur = pageDip;
                }

                return addedAny;
            }
            finally
            {
                ReleaseRowBuffer(rows);
            }
        }

        internal static BuiltVisioGeometry BuildConnectorGeometryWithJumps(
            VsdxGeometrySection geom,
            double w,
            double h,
            double sx,
            double sy,
            bool isFilled,
            double rounding,
            bool needsDashedStroke,
            bool allInherited,
            double beginTrimInches,
            double endTrimInches,
            PageWireIndex wireIndex,
            int shapeOrder,
            Matrix shapeToPageDip,
            int jumpMode,
            int jumpStyle,
            double jumpRadiusDip)
        {
            if (geom == null || geom.Rows.Count < 2 || wireIndex == null || wireIndex.Count == 0 || jumpMode <= 0 || !shapeToPageDip.HasInverse)
            {
                return BuildGeometryCore(
                    geom,
                    SanitizeDimension(w),
                    SanitizeDimension(h),
                    SanitizeScale(sx),
                    SanitizeScale(sy),
                    isFilled,
                    IsSafeCoord(rounding) && rounding > 0 ? rounding : 0.0,
                    needsDashedStroke,
                    allInherited,
                    beginTrimInches: IsSafeCoord(beginTrimInches) && beginTrimInches > 0 ? beginTrimInches : 0.0,
                    endTrimInches: IsSafeCoord(endTrimInches) && endTrimInches > 0 ? endTrimInches : 0.0);
            }

            var rows = AcquireRowBuffer(geom.Rows);
            try
            {
                if (rows.Count < 2 || !AreAllStraightPolylineRows(rows))
                {
                    return BuildGeometryCore(
                        geom, w, h, sx, sy, isFilled, rounding, needsDashedStroke, allInherited, beginTrimInches, endTrimInches);
                }

                var subpaths = ExtractStraightSubpaths(rows, w, h, sx, sy, allInherited);
                if (subpaths.Count == 0)
                    return default;

                // Record original untrimmed endpoints before trimming for arrowheads
                var state = new PathEndpointTracker
                {
                    FirstTangent = new Vector(1, 0),
                    LastTangent = new Vector(1, 0)
                };
                bool anyClosed = false;
                bool anyOpen = false;
                for (int s = 0; s < subpaths.Count; s++)
                {
                    var pts = subpaths[s];
                    if (pts.Count < 2) continue;
                    bool closed = pts.Count >= 3 && (pts[0] - pts[pts.Count - 1]).LengthSquared < 1e-4;
                    if (closed)
                    {
                        anyClosed = true;
                    }
                    else
                    {
                        anyOpen = true;
                        RecordSegment(pts[0], pts[pts.Count - 1], pts[1] - pts[0], pts[pts.Count - 1] - pts[pts.Count - 2], ref state);
                    }
                }

                if (!anyClosed && (beginTrimInches > 1e-5 || endTrimInches > 1e-5))
                {
                    TrimOpenSubpathEndpoints(subpaths, beginTrimInches, endTrimInches);
                }

                var eddxGeom = new EddxViewer.Models.EddxGeometry
                {
                    NoFill = !isFilled,
                    NoLine = false,
                    Closed = anyClosed && !anyOpen
                };

                for (int s = 0; s < subpaths.Count; s++)
                {
                    var pts = subpaths[s];
                    if (pts.Count < 2) continue;
                    eddxGeom.Commands.Add(new EddxViewer.Models.EddxPathCommand
                    {
                        Kind = EddxViewer.Models.PathCommandKind.MoveTo,
                        X = pts[0].X,
                        Y = pts[0].Y
                    });
                    for (int i = 1; i < pts.Count; i++)
                    {
                        eddxGeom.Commands.Add(new EddxViewer.Models.EddxPathCommand
                        {
                            Kind = EddxViewer.Models.PathCommandKind.LineTo,
                            X = pts[i].X,
                            Y = pts[i].Y
                        });
                    }
                }

                double jumpSizeParam = Math.Max(4.0, Math.Min(22.0, jumpRadiusDip / 0.55));
                var jumped = GeometryHelper.BuildWpfGeometryWithJumps(
                    eddxGeom,
                    shapeOrder,
                    shapeToPageDip,
                    wireIndex,
                    jumpMode,
                    jumpStyle,
                    jumpSizeParam,
                    Math.Max(0.0, rounding));

                if (jumped.Geometry == null)
                {
                    return BuildGeometryCore(
                        geom, w, h, sx, sy, isFilled, rounding, needsDashedStroke, allInherited, beginTrimInches, endTrimInches);
                }

                // Clone into a DIP-scaled frozen geometry (GeometryHelper returns non-transformed local inches)
                var sg = jumped.Geometry.Clone();
                sg.Transform = VsdxWpfRenderer.DipScaleTransform;
                sg.Freeze();

                return new BuiltVisioGeometry(
                    sg,
                    null,
                    anyClosed && !anyOpen,
                    state.HasFirstSegment,
                    state.FirstStart,
                    state.FirstTangent,
                    state.LastEnd,
                    state.LastTangent);
            }
            finally
            {
                ReleaseRowBuffer(rows);
            }
        }

        private static BuiltVisioGeometry BuildGeometryCore(
            VsdxGeometrySection geom,
            double w,
            double h,
            double sx,
            double sy,
            bool isFilled,
            double rounding,
            bool needsDashedStroke,
            bool allInherited,
            double beginTrimInches = 0.0,
            double endTrimInches = 0.0)
        {
            var rows = AcquireRowBuffer(geom.Rows);
            try
            {
                if (rows.Count == 0)
                    return default;

                bool hasTrim = beginTrimInches > 1e-5 || endTrimInches > 1e-5;
                if ((rounding > 1e-4 || hasTrim) && AreAllStraightPolylineRows(rows))
                {
                    return BuildRoundedPolylineGeometry(rows, w, h, sx, sy, isFilled, rounding, needsDashedStroke, allInherited, beginTrimInches, endTrimInches);
                }

                var sg = new StreamGeometry { FillRule = FillRule.Nonzero };
                var state = new PathEndpointTracker
                {
                    FirstTangent = new Vector(1, 0),
                    LastTangent = new Vector(1, 0)
                };

                using (var ctx = sg.Open())
                {
                    for (int i = 0; i < rows.Count; i++)
                    {
                        EmitGeometryRow(ctx, rows, ref i, w, h, sx, sy, isFilled, allInherited, ref state);
                    }
                }

                if (state.FigureOpen &&
                    state.HasFirstSegment &&
                    (state.Current - state.FigureStart).LengthSquared < 1e-4)
                {
                    state.IsClosed = true;
                }

                sg.Transform = VsdxWpfRenderer.DipScaleTransform;
                sg.Freeze();

                StreamGeometry dashedStroke = needsDashedStroke
                    ? TryBuildCanonicalPolylineStroke(rows, w, h, sx, sy, allInherited)
                    : null;

                return new BuiltVisioGeometry(
                    sg,
                    dashedStroke,
                    state.IsClosed,
                    state.HasFirstSegment,
                    state.FirstStart,
                    state.FirstTangent,
                    state.LastEnd,
                    state.LastTangent);
            }
            finally
            {
                ReleaseRowBuffer(rows);
            }
        }

        private static List<VsdxGeometryRow> AcquireRowBuffer(SortedDictionary<int, VsdxGeometryRow> sourceRows)
        {
            var list = t_rowBuffer;
            if (list != null)
            {
                t_rowBuffer = null;
                list.Clear();
            }
            else
            {
                list = new List<VsdxGeometryRow>(sourceRows.Count);
            }

            foreach (var kv in sourceRows)
            {
                if (kv.Value != null && !kv.Value.Deleted)
                    list.Add(kv.Value);
            }

            return list;
        }

        private static void ReleaseRowBuffer(List<VsdxGeometryRow> list)
        {
            if (list == null || list.Capacity > 4096)
                return;

            list.Clear();
            t_rowBuffer = list;
        }

        private static bool AreAllStraightPolylineRows(List<VsdxGeometryRow> rows)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                string t = rows[i].Type;
                if (t != "MoveTo" && t != "LineTo" && t != "RelMoveTo" && t != "RelLineTo")
                    return false;
            }
            return true;
        }

        private static void EmitGeometryRow(
            StreamGeometryContext ctx,
            List<VsdxGeometryRow> rows,
            ref int index,
            double w,
            double h,
            double sx,
            double sy,
            bool isFilled,
            bool allInherited,
            ref PathEndpointTracker state)
        {
            var row = rows[index];
            switch (row.Type)
            {
                case "MoveTo":
                case "RelMoveTo":
                {
                    bool rel = row.Type == "RelMoveTo";
                    Point pt = rel
                        ? new Point(RowDouble(row, "X", 0) * w, RowDouble(row, "Y", 0) * h)
                        : new Point(RowCoord(row, "X", 0, sx, allInherited), RowCoord(row, "Y", 0, sy, allInherited));
                    if (!IsFinitePoint(pt))
                    {
                        state.FigureOpen = false;
                        break;
                    }

                    state.Current = pt;
                    state.FigureStart = pt;
                    bool closeFig = IsSubpathClosed(rows, index, pt, w, h, sx, sy, allInherited);
                    ctx.BeginFigure(pt, isFilled, closeFig);
                    state.FigureOpen = true;
                    break;
                }

                case "LineTo":
                case "RelLineTo":
                {
                    bool rel = row.Type == "RelLineTo";
                    Point pt = rel
                        ? new Point(RowDouble(row, "X", 0) * w, RowDouble(row, "Y", 0) * h)
                        : new Point(RowCoord(row, "X", 0, sx, allInherited), RowCoord(row, "Y", 0, sy, allInherited));
                    EmitSafeLineSegment(ctx, pt, isFilled, ref state);
                    break;
                }

                case "RelCubBezTo":
                {
                    Point c1 = new Point(RowDouble(row, "A", 0) * w, RowDouble(row, "B", 0) * h);
                    Point c2 = new Point(RowDouble(row, "C", 0) * w, RowDouble(row, "D", 0) * h);
                    Point pt = new Point(RowDouble(row, "X", 0) * w, RowDouble(row, "Y", 0) * h);
                    if (!IsFinitePoint(c1) || !IsFinitePoint(c2) || !IsFinitePoint(pt))
                        break;

                    if (!EnsureOpen(ctx, isFilled, ref state))
                        break;

                    ctx.BezierTo(c1, c2, pt, true, true);
                    Vector sDir = (c1 - state.Current).LengthSquared > 1e-8 ? (c1 - state.Current) : (pt - state.Current);
                    Vector eDir = (pt - c2).LengthSquared > 1e-8 ? (pt - c2) : (pt - state.Current);
                    RecordSegment(state.Current, pt, sDir, eDir, ref state);
                    state.Current = pt;
                    break;
                }

                case "RelQuadBezTo":
                {
                    Point ctrl = new Point(RowDouble(row, "A", 0) * w, RowDouble(row, "B", 0) * h);
                    Point pt = new Point(RowDouble(row, "X", 0) * w, RowDouble(row, "Y", 0) * h);
                    if (!IsFinitePoint(ctrl) || !IsFinitePoint(pt))
                        break;

                    if (!EnsureOpen(ctx, isFilled, ref state))
                        break;

                    ctx.QuadraticBezierTo(ctrl, pt, true, true);
                    RecordSegment(state.Current, pt, ctrl - state.Current, pt - ctrl, ref state);
                    state.Current = pt;
                    break;
                }

                case "ArcTo":
                    EmitArcToRow(ctx, row, sx, sy, isFilled, allInherited, ref state);
                    break;

                case "EllipticalArcTo":
                case "RelEllipticalArcTo":
                    EmitEllipticalArcRow(ctx, row, w, h, sx, sy, isFilled, allInherited, ref state);
                    break;

                case "Ellipse":
                    EmitEllipseRow(ctx, row, w, h, sx, sy, isFilled, allInherited, ref state);
                    break;

                case "PolyLineTo":
                    EmitPolyLineRow(ctx, row, w, h, sx, sy, isFilled, allInherited, ref state);
                    break;

                case "NURBSTo":
                    EmitNurbsRow(ctx, row, w, h, sx, sy, isFilled, allInherited, ref state);
                    break;

                case "SplineStart":
                    EmitSplineRows(ctx, rows, ref index, sx, sy, isFilled, allInherited, ref state);
                    break;
            }
        }

        private static void EmitSafeLineSegment(
            StreamGeometryContext ctx,
            Point pt,
            bool isFilled,
            ref PathEndpointTracker state)
        {
            if (!IsFinitePoint(pt) || !EnsureOpen(ctx, isFilled, ref state))
                return;

            ctx.LineTo(pt, true, true);
            Vector delta = pt - state.Current;
            RecordSegment(state.Current, pt, delta, delta, ref state);
            state.Current = pt;
        }

        private static void EmitArcToRow(
            StreamGeometryContext ctx,
            VsdxGeometryRow row,
            double sx,
            double sy,
            bool isFilled,
            bool allInherited,
            ref PathEndpointTracker state)
        {
            Point pt = new Point(RowCoord(row, "X", 0, sx, allInherited), RowCoord(row, "Y", 0, sy, allInherited));
            if (!IsFinitePoint(pt) || !EnsureOpen(ctx, isFilled, ref state))
                return;

            double bowScale = Math.Sqrt(Math.Abs(sx * sy));
            double bow = RowCoord(row, "A", 0, bowScale, allInherited);
            if (IsSafeCoord(bow) &&
                GeometryHelper.TryComputeBowArc(
                    state.Current,
                    pt,
                    -bow,
                    out double r,
                    out bool isLarge,
                    out SweepDirection sweepDir,
                    out Vector sTan,
                    out Vector eTan) &&
                IsSafeCoord(r) &&
                r > 1e-8)
            {
                ctx.ArcTo(pt, new Size(r, r), 0, isLarge, sweepDir, true, true);
                RecordSegment(state.Current, pt, sTan, eTan, ref state);
            }
            else
            {
                ctx.LineTo(pt, true, true);
                Vector delta = pt - state.Current;
                RecordSegment(state.Current, pt, delta, delta, ref state);
            }

            state.Current = pt;
        }

        private static void EmitEllipticalArcRow(
            StreamGeometryContext ctx,
            VsdxGeometryRow row,
            double w,
            double h,
            double sx,
            double sy,
            bool isFilled,
            bool allInherited,
            ref PathEndpointTracker state)
        {
            bool rel = row.Type == "RelEllipticalArcTo";
            Point pt = rel
                ? new Point(RowDouble(row, "X", 0) * w, RowDouble(row, "Y", 0) * h)
                : new Point(RowCoord(row, "X", 0, sx, allInherited), RowCoord(row, "Y", 0, sy, allInherited));
            Point pm = rel
                ? new Point(RowDouble(row, "A", 0) * w, RowDouble(row, "B", 0) * h)
                : new Point(RowCoord(row, "A", 0, sx, allInherited), RowCoord(row, "B", 0, sy, allInherited));

            if (!IsFinitePoint(pt) || !EnsureOpen(ctx, isFilled, ref state))
                return;

            double c = RowDouble(row, "C", 0);
            double d = RowDouble(row, "D", 1.0);
            if (IsFinitePoint(pm) &&
                GeometryHelper.TryComputeEllipticalArc(
                    state.Current,
                    pm,
                    pt,
                    c,
                    d,
                    angleInDegrees: false,
                    out double rx,
                    out double ry,
                    out double rotDeg,
                    out bool isLarge,
                    out SweepDirection sweepDir,
                    out Vector sTan,
                    out Vector eTan) &&
                IsFiniteSize(new Size(rx, ry)) &&
                IsFinite(rotDeg))
            {
                ctx.ArcTo(pt, new Size(rx, ry), rotDeg, isLarge, sweepDir, true, true);
                RecordSegment(state.Current, pt, sTan, eTan, ref state);
            }
            else
            {
                ctx.LineTo(pt, true, true);
                Vector delta = pt - state.Current;
                RecordSegment(state.Current, pt, delta, delta, ref state);
            }

            state.Current = pt;
        }

        private static void EmitEllipseRow(
            StreamGeometryContext ctx,
            VsdxGeometryRow row,
            double w,
            double h,
            double sx,
            double sy,
            bool isFilled,
            bool allInherited,
            ref PathEndpointTracker state)
        {
            double cx = RowCoord(row, "X", w * 0.5, sx, allInherited);
            double cy = RowCoord(row, "Y", h * 0.5, sy, allInherited);
            double ax = RowCoord(row, "A", w, sx, allInherited);
            double ay = RowCoord(row, "B", h * 0.5, sy, allInherited);
            double bx = RowCoord(row, "C", w * 0.5, sx, allInherited);
            double by = RowCoord(row, "D", h, sy, allInherited);

            if (!IsSafeCoord(cx) || !IsSafeCoord(cy) ||
                !IsSafeCoord(ax) || !IsSafeCoord(ay) ||
                !IsSafeCoord(bx) || !IsSafeCoord(by))
            {
                return;
            }

            double rx = Math.Sqrt((ax - cx) * (ax - cx) + (ay - cy) * (ay - cy));
            double ry = Math.Sqrt((bx - cx) * (bx - cx) + (by - cy) * (by - cy));
            var radii = new Size(rx, ry);
            if (!IsFiniteSize(radii) || rx <= 1e-6 || ry <= 1e-6)
                return;

            double rotRad = Math.Atan2(ay - cy, ax - cx);
            double rotDeg = rotRad * 180.0 / Math.PI;
            Point p1 = new Point(cx + rx * Math.Cos(rotRad), cy + rx * Math.Sin(rotRad));
            Point p2 = new Point(cx - rx * Math.Cos(rotRad), cy - rx * Math.Sin(rotRad));
            if (!IsFinitePoint(p1) || !IsFinitePoint(p2) || !IsFinite(rotDeg))
                return;

            ctx.BeginFigure(p1, isFilled, true);
            ctx.ArcTo(p2, radii, rotDeg, false, SweepDirection.Clockwise, true, true);
            ctx.ArcTo(p1, radii, rotDeg, false, SweepDirection.Clockwise, true, true);
            state.FigureOpen = true;
            state.FigureStart = p1;
            state.Current = p1;
            state.IsClosed = true;
        }

        private static void EmitPolyLineRow(
            StreamGeometryContext ctx,
            VsdxGeometryRow row,
            double w,
            double h,
            double sx,
            double sy,
            bool isFilled,
            bool allInherited,
            ref PathEndpointTracker state)
        {
            if (!EnsureOpen(ctx, isFilled, ref state))
                return;

            var pts = ParsePolyLinePoints(row, w, h, sx, sy, allInherited);
            for (int i = 0; i < pts.Count; i++)
            {
                EmitSafeLineSegment(ctx, pts[i], isFilled, ref state);
            }

            Point endPt = new Point(
                RowCoord(row, "X", state.Current.X, sx, allInherited),
                RowCoord(row, "Y", state.Current.Y, sy, allInherited));
            if (IsFinitePoint(endPt) && (endPt - state.Current).LengthSquared > 1e-8)
            {
                EmitSafeLineSegment(ctx, endPt, isFilled, ref state);
            }
        }

        private static void EmitNurbsRow(
            StreamGeometryContext ctx,
            VsdxGeometryRow row,
            double w,
            double h,
            double sx,
            double sy,
            bool isFilled,
            bool allInherited,
            ref PathEndpointTracker state)
        {
            Point endPt = new Point(
                RowCoord(row, "X", state.Current.X, sx, allInherited),
                RowCoord(row, "Y", state.Current.Y, sy, allInherited));
            if (!IsFinitePoint(endPt) || !EnsureOpen(ctx, isFilled, ref state))
                return;

            var samples = EvaluateNurbs(state.Current, endPt, row, w, h, sx, sy, allInherited);
            for (int i = 0; i < samples.Count; i++)
            {
                EmitSafeLineSegment(ctx, samples[i], isFilled, ref state);
            }
        }

        private static void EmitSplineRows(
            StreamGeometryContext ctx,
            List<VsdxGeometryRow> rows,
            ref int index,
            double sx,
            double sy,
            bool isFilled,
            bool allInherited,
            ref PathEndpointTracker state)
        {
            var row = rows[index];
            Point secondPt = new Point(
                RowCoord(row, "X", state.Current.X, sx, allInherited),
                RowCoord(row, "Y", state.Current.Y, sy, allInherited));
            if (!IsFinitePoint(secondPt) || !EnsureOpen(ctx, isFilled, ref state))
                return;

            var ctrlPts = new List<Point> { state.Current, secondPt };
            double knot2 = RowDouble(row, "A", 0);
            double knot1 = RowDouble(row, "B", 0);
            double knotLast = RowDouble(row, "C", 1);
            int degree = Math.Max(1, Math.Min(5, (int)Math.Round(RowDouble(row, "D", 3))));

            var rawKnots = new List<double> { knot1, knot2 };
            while (index + 1 < rows.Count && rows[index + 1].Type == "SplineKnot")
            {
                index++;
                var sk = rows[index];
                Point knotPt = new Point(
                    RowCoord(sk, "X", state.Current.X, sx, allInherited),
                    RowCoord(sk, "Y", state.Current.Y, sy, allInherited));
                if (IsFinitePoint(knotPt))
                {
                    ctrlPts.Add(knotPt);
                    rawKnots.Add(RowDouble(sk, "A", knotLast));
                }
            }
            rawKnots.Add(knotLast);

            var splinePts = EvaluateVisioBSpline(ctrlPts, rawKnots, degree);
            for (int i = 0; i < splinePts.Count; i++)
            {
                EmitSafeLineSegment(ctx, splinePts[i], isFilled, ref state);
            }
        }

        private static bool IsSubpathClosed(
            List<VsdxGeometryRow> rows,
            int moveIdx,
            Point startPt,
            double w,
            double h,
            double sx,
            double sy,
            bool allInherited)
        {
            Point lastPt = startPt;
            bool hasSeg = false;
            for (int j = moveIdx + 1; j < rows.Count; j++)
            {
                var r = rows[j];
                if (r.Type == "MoveTo" || r.Type == "RelMoveTo" || r.Type == "Ellipse")
                    break;

                if (r.Type == "RelLineTo" || r.Type == "RelCubBezTo" || r.Type == "RelQuadBezTo" || r.Type == "RelEllipticalArcTo")
                {
                    Point candidate = new Point(RowDouble(r, "X", 0) * w, RowDouble(r, "Y", 0) * h);
                    if (IsFinitePoint(candidate))
                    {
                        lastPt = candidate;
                        hasSeg = true;
                    }
                }
                else if (r.Type == "LineTo" || r.Type == "ArcTo" || r.Type == "EllipticalArcTo" ||
                         r.Type == "PolyLineTo" || r.Type == "NURBSTo" || r.Type == "SplineStart" || r.Type == "SplineKnot")
                {
                    Point candidate = new Point(
                        RowCoord(r, "X", lastPt.X, sx, allInherited),
                        RowCoord(r, "Y", lastPt.Y, sy, allInherited));
                    if (IsFinitePoint(candidate))
                    {
                        lastPt = candidate;
                        hasSeg = true;
                    }
                }
            }

            return hasSeg && (lastPt - startPt).LengthSquared < 1e-4;
        }

        private static BuiltVisioGeometry BuildRoundedPolylineGeometry(
            List<VsdxGeometryRow> rows,
            double w,
            double h,
            double sx,
            double sy,
            bool isFilled,
            double rounding,
            bool needsDashedStroke,
            bool allInherited,
            double beginTrimInches = 0.0,
            double endTrimInches = 0.0)
        {
            var subpaths = ExtractStraightSubpaths(rows, w, h, sx, sy, allInherited);
            if (subpaths.Count == 0)
                return default;

            var sg = new StreamGeometry { FillRule = FillRule.Nonzero };
            var state = new PathEndpointTracker
            {
                FirstTangent = new Vector(1, 0),
                LastTangent = new Vector(1, 0)
            };
            bool anyClosed = false;
            bool anyOpen = false;

            List<(Point A, Point B)> canonicalLines = needsDashedStroke ? new List<(Point, Point)>() : null;
            List<(Point Start, Point Ctrl, Point End)> canonicalCorners = needsDashedStroke ? new List<(Point, Point, Point)>() : null;

            using (var ctx = sg.Open())
            {
                for (int s = 0; s < subpaths.Count; s++)
                {
                    var pts = subpaths[s];
                    if (pts.Count < 2)
                        continue;

                    bool closed = pts.Count >= 3 && (pts[0] - pts[pts.Count - 1]).LengthSquared < 1e-4;
                    if (closed)
                        pts.RemoveAt(pts.Count - 1);

                    if (closed && pts.Count >= 3)
                    {
                        EmitClosedRoundedSubpath(ctx, pts, isFilled, rounding, canonicalLines, canonicalCorners);
                        anyClosed = true;
                    }
                    else
                    {
                        Point origStart = pts[0];
                        Point origEnd = pts[pts.Count - 1];
                        Vector origStartDir = pts[1] - pts[0];
                        Vector origEndDir = origEnd - pts[pts.Count - 2];

                        if (!closed && (beginTrimInches > 1e-5 || endTrimInches > 1e-5))
                        {
                            if (s == 0 && beginTrimInches > 1e-5)
                            {
                                Vector seg0 = pts[1] - pts[0];
                                double len0 = seg0.Length;
                                if (len0 > 1e-6)
                                {
                                    double trim0 = Math.Min(beginTrimInches, len0 * 0.45);
                                    pts[0] = pts[0] + (seg0 / len0) * trim0;
                                }
                            }
                            if (s == subpaths.Count - 1 && endTrimInches > 1e-5)
                            {
                                int lastIdx = pts.Count - 1;
                                Vector segL = pts[lastIdx] - pts[lastIdx - 1];
                                double lenL = segL.Length;
                                if (lenL > 1e-6)
                                {
                                    double trimL = Math.Min(endTrimInches, lenL * 0.45);
                                    pts[lastIdx] = pts[lastIdx] - (segL / lenL) * trimL;
                                }
                            }
                        }

                        EmitOpenRoundedSubpath(ctx, pts, isFilled, closed, rounding, canonicalLines, canonicalCorners, ref anyClosed, ref anyOpen, ref state);
                        if (!closed)
                        {
                            state.HasFirstSegment = false;
                            RecordSegment(origStart, origEnd, origStartDir, origEndDir, ref state);
                        }
                    }
                }
            }

            sg.Transform = VsdxWpfRenderer.DipScaleTransform;
            sg.Freeze();

            StreamGeometry dashedStroke = needsDashedStroke
                ? BuildCanonicalRoundedDashGeometry(canonicalLines, canonicalCorners)
                : null;

            return new BuiltVisioGeometry(
                sg,
                dashedStroke,
                anyClosed && !anyOpen,
                state.HasFirstSegment,
                state.FirstStart,
                state.FirstTangent,
                state.LastEnd,
                state.LastTangent);
        }

        private static void TrimOpenSubpathEndpoints(List<List<Point>> subpaths, double beginTrimInches, double endTrimInches)
        {
            if (subpaths == null || subpaths.Count == 0)
                return;

            if (beginTrimInches > 1e-5)
            {
                var first = subpaths[0];
                if (first.Count >= 2)
                {
                    Vector seg0 = first[1] - first[0];
                    double len0 = seg0.Length;
                    if (len0 > 1e-6)
                    {
                        double trim0 = Math.Min(beginTrimInches, len0 * 0.45);
                        first[0] = first[0] + (seg0 / len0) * trim0;
                    }
                }
            }

            if (endTrimInches > 1e-5)
            {
                var last = subpaths[subpaths.Count - 1];
                if (last.Count >= 2)
                {
                    int lastIdx = last.Count - 1;
                    Vector segL = last[lastIdx] - last[lastIdx - 1];
                    double lenL = segL.Length;
                    if (lenL > 1e-6)
                    {
                        double trimL = Math.Min(endTrimInches, lenL * 0.45);
                        last[lastIdx] = last[lastIdx] - (segL / lenL) * trimL;
                    }
                }
            }
        }

        private static List<List<Point>> ExtractStraightSubpaths(
            List<VsdxGeometryRow> rows,
            double w,
            double h,
            double sx,
            double sy,
            bool allInherited)
        {
            var subpaths = new List<List<Point>>();
            List<Point> current = null;

            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                bool rel = r.Type.StartsWith("Rel", StringComparison.Ordinal);
                Point pt = rel
                    ? new Point(RowDouble(r, "X", 0) * w, RowDouble(r, "Y", 0) * h)
                    : new Point(RowCoord(r, "X", 0, sx, allInherited), RowCoord(r, "Y", 0, sy, allInherited));

                if (!IsFinitePoint(pt))
                    continue;

                if (r.Type == "MoveTo" || r.Type == "RelMoveTo" || current == null)
                {
                    current = new List<Point> { pt };
                    subpaths.Add(current);
                }
                else
                {
                    current.Add(pt);
                }
            }

            return subpaths;
        }

        private static void EmitClosedRoundedSubpath(
            StreamGeometryContext ctx,
            List<Point> pts,
            bool isFilled,
            double rounding,
            List<(Point A, Point B)> canonicalLines,
            List<(Point Start, Point Ctrl, Point End)> canonicalCorners)
        {
            int n = pts.Count;
            Point[] pIn = new Point[n];
            Point[] pOut = new Point[n];
            double[] radii = new double[n];

            for (int i = 0; i < n; i++)
            {
                Point prev = pts[(i - 1 + n) % n];
                Point curr = pts[i];
                Point next = pts[(i + 1) % n];
                Vector v1 = prev - curr;
                Vector v2 = next - curr;
                double d1 = v1.Length;
                double d2 = v2.Length;
                double r = Math.Min(rounding, Math.Min(d1, d2) * 0.45);
                if (d1 > 1e-6) v1 /= d1;
                if (d2 > 1e-6) v2 /= d2;
                pIn[i] = curr + v1 * r;
                pOut[i] = curr + v2 * r;
                radii[i] = r;
            }

            ctx.BeginFigure(pOut[0], isFilled, true);
            for (int i = 1; i <= n; i++)
            {
                int prevIdx = (i - 1) % n;
                int idx = i % n;
                ctx.LineTo(pIn[idx], true, true);
                ctx.QuadraticBezierTo(pts[idx], pOut[idx], true, true);

                if (canonicalLines != null && (pIn[idx] - pOut[prevIdx]).LengthSquared > 1e-10)
                    canonicalLines.Add((pOut[prevIdx], pIn[idx]));
                if (canonicalCorners != null && radii[idx] > 1e-5 && (pOut[idx] - pIn[idx]).LengthSquared > 1e-10)
                    canonicalCorners.Add((pIn[idx], pts[idx], pOut[idx]));
            }
        }

        private static void EmitOpenRoundedSubpath(
            StreamGeometryContext ctx,
            List<Point> pts,
            bool isFilled,
            bool closed,
            double rounding,
            List<(Point A, Point B)> canonicalLines,
            List<(Point Start, Point Ctrl, Point End)> canonicalCorners,
            ref bool anyClosed,
            ref bool anyOpen,
            ref PathEndpointTracker state)
        {
            ctx.BeginFigure(pts[0], isFilled, closed);
            Point lastSegStart = pts[0];

            for (int i = 1; i < pts.Count - 1; i++)
            {
                Point prev = pts[i - 1];
                Point curr = pts[i];
                Point next = pts[i + 1];
                Vector v1 = prev - curr;
                Vector v2 = next - curr;
                double d1 = v1.Length;
                double d2 = v2.Length;
                double r = Math.Min(rounding, Math.Min(d1, d2) * 0.45);
                if (r > 1e-5 && d1 > 1e-6 && d2 > 1e-6)
                {
                    v1 /= d1;
                    v2 /= d2;
                    Point cornerIn = curr + v1 * r;
                    Point cornerOut = curr + v2 * r;
                    ctx.LineTo(cornerIn, true, true);
                    ctx.QuadraticBezierTo(curr, cornerOut, true, true);

                    if (canonicalLines != null && (cornerIn - lastSegStart).LengthSquared > 1e-10)
                        canonicalLines.Add((lastSegStart, cornerIn));
                    if (canonicalCorners != null && (cornerOut - cornerIn).LengthSquared > 1e-10)
                        canonicalCorners.Add((cornerIn, curr, cornerOut));
                    lastSegStart = cornerOut;
                }
                else
                {
                    ctx.LineTo(curr, true, true);
                    if (canonicalLines != null && (curr - lastSegStart).LengthSquared > 1e-10)
                        canonicalLines.Add((lastSegStart, curr));
                    lastSegStart = curr;
                }
            }

            Point endPt = pts[pts.Count - 1];
            ctx.LineTo(endPt, true, true);
            if (canonicalLines != null && (endPt - lastSegStart).LengthSquared > 1e-10)
                canonicalLines.Add((lastSegStart, endPt));

            if (closed)
            {
                anyClosed = true;
            }
            else
            {
                anyOpen = true;
                RecordSegment(pts[0], endPt, pts[1] - pts[0], endPt - pts[pts.Count - 2], ref state);
            }
        }

        private static StreamGeometry BuildCanonicalRoundedDashGeometry(
            List<(Point A, Point B)> lines,
            List<(Point Start, Point Ctrl, Point End)> corners)
        {
            bool hasLines = lines != null && lines.Count > 0;
            bool hasCorners = corners != null && corners.Count > 0;
            if (!hasLines && !hasCorners)
                return null;

            var sg = new StreamGeometry();
            bool anyEmitted = false;

            using (var ctx = sg.Open())
            {
                if (hasLines)
                {
                    for (int i = 0; i < lines.Count; i++)
                    {
                        CanonicalizePair(lines[i].A, lines[i].B, out Point a, out Point b);
                        ctx.BeginFigure(a, false, false);
                        ctx.LineTo(b, true, false);
                        anyEmitted = true;
                    }
                }

                if (hasCorners)
                {
                    for (int i = 0; i < corners.Count; i++)
                    {
                        var c = corners[i];
                        CanonicalizePair(c.Start, c.End, out Point a, out Point b);
                        ctx.BeginFigure(a, false, false);
                        ctx.QuadraticBezierTo(c.Ctrl, b, true, false);
                        anyEmitted = true;
                    }
                }
            }

            if (!anyEmitted)
                return null;

            sg.Transform = VsdxWpfRenderer.DipScaleTransform;
            sg.Freeze();
            return sg;
        }

        private static StreamGeometry TryBuildCanonicalPolylineStroke(
            List<VsdxGeometryRow> rows,
            double w,
            double h,
            double sx,
            double sy,
            bool allInherited)
        {
            if (rows.Count < 2 || !AreAllStraightPolylineRows(rows))
                return null;

            var sg = new StreamGeometry();
            Point cur = new Point(0, 0);
            bool hasCur = false;
            bool anySeg = false;

            using (var ctx = sg.Open())
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    var r = rows[i];
                    bool rel = r.Type.StartsWith("Rel", StringComparison.Ordinal);
                    Point pt = rel
                        ? new Point(RowDouble(r, "X", 0) * w, RowDouble(r, "Y", 0) * h)
                        : new Point(RowCoord(r, "X", 0, sx, allInherited), RowCoord(r, "Y", 0, sy, allInherited));

                    if (!IsFinitePoint(pt))
                    {
                        hasCur = false;
                        continue;
                    }

                    if (r.Type == "MoveTo" || r.Type == "RelMoveTo" || !hasCur)
                    {
                        cur = pt;
                        hasCur = true;
                        continue;
                    }

                    if ((pt - cur).LengthSquared > 1e-10)
                    {
                        CanonicalizePair(cur, pt, out Point a, out Point b);
                        ctx.BeginFigure(a, false, false);
                        ctx.LineTo(b, true, false);
                        anySeg = true;
                    }
                    cur = pt;
                }
            }

            if (!anySeg)
                return null;

            sg.Transform = VsdxWpfRenderer.DipScaleTransform;
            sg.Freeze();
            return sg;
        }

        private static void CanonicalizePair(Point p1, Point p2, out Point a, out Point b)
        {
            bool swap = (p1.X > p2.X + 1e-6) || (Math.Abs(p1.X - p2.X) <= 1e-6 && p1.Y > p2.Y + 1e-6);
            if (swap)
            {
                a = p2;
                b = p1;
            }
            else
            {
                a = p1;
                b = p2;
            }
        }

        private static List<Point> ParsePolyLinePoints(
            VsdxGeometryRow row,
            double w,
            double h,
            double sx,
            double sy,
            bool allInherited)
        {
            var result = new List<Point>();
            if (!row.Cells.TryGetValue("A", out var aCell))
                return result;

            bool inherited = allInherited || row.InheritedCells.Contains("A");
            string expr = GetGeometryFormulaExpr(aCell);
            var args = ParseNumericArgs(expr);
            if (args.Count < 4)
                return result;

            bool xRel = Math.Abs(args[0]) < 0.01;
            bool yRel = Math.Abs(args[1]) < 0.01;
            double xMul = xRel ? w : (inherited ? sx : 1.0);
            double yMul = yRel ? h : (inherited ? sy : 1.0);

            for (int i = 2; i + 1 < args.Count; i += 2)
            {
                Point pt = new Point(args[i] * xMul, args[i + 1] * yMul);
                if (IsFinitePoint(pt))
                    result.Add(pt);
            }
            return result;
        }

        private static List<Point> EvaluateNurbs(
            Point startPt,
            Point endPt,
            VsdxGeometryRow row,
            double w,
            double h,
            double sx,
            double sy,
            bool allInherited)
        {
            var fallback = new List<Point> { endPt };
            if (!row.Cells.TryGetValue("E", out var eCell))
                return fallback;

            bool inherited = allInherited || row.InheritedCells.Contains("E");
            string expr = GetGeometryFormulaExpr(eCell);
            var args = ParseNumericArgs(expr);
            if (args.Count < 8)
                return fallback;

            double knotLast = args[0];
            int degree = Math.Max(1, Math.Min(5, (int)Math.Round(args[1])));
            bool xRel = Math.Abs(args[2]) < 0.01;
            bool yRel = Math.Abs(args[3]) < 0.01;
            double xMul = xRel ? w : (inherited ? sx : 1.0);
            double yMul = yRel ? h : (inherited ? sy : 1.0);

            double knotSecondLast = RowDouble(row, "A", knotLast);
            double weightLast = RowDouble(row, "B", 1);
            double knotPrev = RowDouble(row, "C", 0);
            double weightPrev = RowDouble(row, "D", 1);

            var ctrlPts = new List<Point> { startPt };
            var weights = new List<double> { weightPrev > 0 ? weightPrev : 1.0 };
            // Visio NURBSTo knot sequence (length = n + degree + 1):
            //   [C (knotPrev), interior knots (args[i+2]...), A (knotSecondLast), knotLast repeated (degree + 1) times]
            var knots = new List<double> { knotPrev };

            for (int i = 4; i + 3 < args.Count; i += 4)
            {
                Point pt = new Point(args[i] * xMul, args[i + 1] * yMul);
                if (!IsFinitePoint(pt))
                    return fallback;
                ctrlPts.Add(pt);
                knots.Add(args[i + 2]);
                weights.Add(args[i + 3] > 0 ? args[i + 3] : 1.0);
            }

            ctrlPts.Add(endPt);
            weights.Add(weightLast > 0 ? weightLast : 1.0);
            knots.Add(knotSecondLast);

            int n = ctrlPts.Count;
            if (n < 2)
                return fallback;
            degree = Math.Min(degree, n - 1);

            while (knots.Count < n + degree + 1) knots.Add(knotLast);
            while (knots.Count > n + degree + 1) knots.RemoveAt(knots.Count - 1);

            bool valid = knots[n] - knots[degree] > 1e-8;
            for (int k = 1; valid && k < knots.Count; k++)
            {
                if (knots[k] + 1e-9 < knots[k - 1])
                    valid = false;
            }
            if (!valid)
            {
                knots.Clear();
                for (int k = 0; k <= degree; k++) knots.Add(0.0);
                int interior = n - degree - 1;
                for (int k = 1; k <= interior; k++) knots.Add((double)k / (interior + 1));
                for (int k = 0; k <= degree; k++) knots.Add(1.0);
            }

            return SampleRationalBSpline(ctrlPts, weights, knots, degree, endPt);
        }

        private static List<Point> EvaluateVisioBSpline(List<Point> ctrlPts, List<double> rawKnots, int degree)
        {
            int n = ctrlPts.Count;
            if (n < 2) return new List<Point>();
            Point endPt = ctrlPts[n - 1];
            if (n == 2 || rawKnots.Count < 3)
                return new List<Point> { endPt };

            degree = Math.Max(1, Math.Min(degree, n - 1));
            double firstKnot = rawKnots[0];
            double lastKnot = rawKnots[rawKnots.Count - 1];

            var knots = new List<double>(n + degree + 1) { firstKnot };
            knots.AddRange(rawKnots);
            for (int k = 1; k < degree; k++) knots.Add(lastKnot);

            while (knots.Count < n + degree + 1) knots.Add(lastKnot);
            while (knots.Count > n + degree + 1) knots.RemoveAt(knots.Count - 1);

            bool valid = knots[n] - knots[degree] > 1e-8;
            for (int k = 1; valid && k < knots.Count; k++)
            {
                if (knots[k] + 1e-9 < knots[k - 1])
                    valid = false;
            }
            if (!valid)
            {
                knots.Clear();
                for (int k = 0; k <= degree; k++) knots.Add(0.0);
                int interior = n - degree - 1;
                for (int k = 1; k <= interior; k++) knots.Add((double)k / (interior + 1));
                for (int k = 0; k <= degree; k++) knots.Add(1.0);
            }

            return SampleRationalBSpline(ctrlPts, weights: null, knots, degree, endPt);
        }

        private static List<Point> SampleRationalBSpline(
            List<Point> ctrlPts,
            List<double> weights,
            List<double> knots,
            int degree,
            Point endPt)
        {
            int n = ctrlPts.Count;
            for (int k = 1; k < knots.Count; k++)
            {
                if (knots[k] < knots[k - 1])
                    knots[k] = knots[k - 1];
            }

            double tMin = knots[degree];
            double tMax = knots[n];
            if (!IsFinite(tMin) || !IsFinite(tMax) || tMax - tMin < 1e-8)
                return new List<Point> { endPt };

            int steps = Math.Max(16, Math.Min(64, n * 8));
            var samples = new List<Point>(steps);
            double[] basis = new double[degree + 1];
            double[] left = new double[degree + 1];
            double[] right = new double[degree + 1];

            for (int s = 1; s <= steps; s++)
            {
                if (s == steps)
                {
                    samples.Add(endPt);
                    break;
                }

                double t = tMin + (tMax - tMin) * s / steps;
                int span = FindKnotSpan(n, degree, t, knots);
                ComputeBSplineBasis(span, t, degree, knots, basis, left, right);

                double sumX = 0, sumY = 0, sumW = 0;
                int firstCtrl = span - degree;
                for (int r = 0; r <= degree; r++)
                {
                    double b = basis[r];
                    if (b <= 0) continue;
                    int idx = firstCtrl + r;
                    double bw = weights != null ? b * weights[idx] : b;
                    sumX += bw * ctrlPts[idx].X;
                    sumY += bw * ctrlPts[idx].Y;
                    sumW += bw;
                }
                if (sumW > 1e-8)
                {
                    Point pt = new Point(sumX / sumW, sumY / sumW);
                    if (IsFinitePoint(pt))
                        samples.Add(pt);
                }
            }

            return samples.Count > 0 ? samples : new List<Point> { endPt };
        }

        private static int FindKnotSpan(int n, int p, double t, List<double> knots)
        {
            if (t >= knots[n])
            {
                int idx = n - 1;
                while (idx > p && knots[idx] >= knots[n]) idx--;
                return idx;
            }
            if (t <= knots[p])
            {
                int idx = p;
                while (idx < n - 1 && knots[idx + 1] <= knots[p]) idx++;
                return idx;
            }

            int low = p;
            int high = n;
            int mid = (low + high) >> 1;
            while (t < knots[mid] || t >= knots[mid + 1])
            {
                if (t < knots[mid])
                    high = mid;
                else
                    low = mid;
                mid = (low + high) >> 1;
            }
            return mid;
        }

        private static void ComputeBSplineBasis(
            int span,
            double t,
            int p,
            List<double> knots,
            double[] basis,
            double[] left,
            double[] right)
        {
            basis[0] = 1.0;
            for (int j = 1; j <= p; j++)
            {
                left[j] = t - knots[span + 1 - j];
                right[j] = knots[span + j] - t;
                double saved = 0.0;
                for (int r = 0; r < j; r++)
                {
                    double denom = right[r + 1] + left[j - r];
                    double temp = Math.Abs(denom) > 1e-10 ? basis[r] / denom : 0.0;
                    basis[r] = saved + right[r + 1] * temp;
                    saved = left[j - r] * temp;
                }
                basis[j] = saved;
            }
        }

        private static string GetGeometryFormulaExpr(VsdxCell cell)
        {
            if (cell == null)
                return null;

            string f = cell.Formula;
            string v = cell.Value;
            if (!string.IsNullOrWhiteSpace(f) &&
                !string.Equals(f.Trim(), "Inh", StringComparison.OrdinalIgnoreCase) &&
                f.IndexOf('(') >= 0)
            {
                return f;
            }
            if (!string.IsNullOrWhiteSpace(v))
                return v;
            return f;
        }

        private static List<double> ParseNumericArgs(string expr)
        {
            var list = new List<double>();
            if (string.IsNullOrWhiteSpace(expr))
                return list;

            var m = FuncArgsRegex.Match(expr);
            string inner = m.Success ? m.Groups[1].Value : expr;

            int depth = 0;
            int start = 0;
            for (int i = 0; i <= inner.Length; i++)
            {
                char ch = i < inner.Length ? inner[i] : ',';
                if (ch == '(')
                {
                    depth++;
                }
                else if (ch == ')' && depth > 0)
                {
                    depth--;
                }
                else if (ch == ',' && depth == 0)
                {
                    string trimmed = inner.Substring(start, i - start).Trim();
                    start = i + 1;
                    int end = trimmed.Length;
                    while (end > 0 && (char.IsLetter(trimmed[end - 1]) || trimmed[end - 1] == '.'))
                    {
                        if (trimmed[end - 1] == '.' && end - 1 > 0 && char.IsDigit(trimmed[end - 2])) break;
                        if (char.IsLetter(trimmed[end - 1])) end--;
                        else break;
                    }
                    string numStr = trimmed.Substring(0, end).Trim();
                    string unitStr = trimmed.Substring(end).Trim();
                    if (double.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) &&
                        IsFinite(v))
                    {
                        if (string.Equals(unitStr, "mm", StringComparison.OrdinalIgnoreCase)) v /= 25.4;
                        else if (string.Equals(unitStr, "cm", StringComparison.OrdinalIgnoreCase)) v /= 2.54;
                        else if (string.Equals(unitStr, "pt", StringComparison.OrdinalIgnoreCase)) v /= 72.0;
                        else if (string.Equals(unitStr, "p", StringComparison.OrdinalIgnoreCase)) v /= 6.0;
                        else if (string.Equals(unitStr, "ft", StringComparison.OrdinalIgnoreCase)) v *= 12.0;
                        else if (string.Equals(unitStr, "deg", StringComparison.OrdinalIgnoreCase)) v *= Math.PI / 180.0;

                        if (IsSafeCoord(v))
                            list.Add(v);
                    }
                }
            }
            return list;
        }

        private static bool EnsureOpen(
            StreamGeometryContext ctx,
            bool isFilled,
            ref PathEndpointTracker state)
        {
            if (!state.FigureOpen)
            {
                if (!IsFinitePoint(state.Current))
                    return false;
                state.FigureStart = state.Current;
                ctx.BeginFigure(state.Current, isFilled, false);
                state.FigureOpen = true;
            }
            return true;
        }

        private static void RecordSegment(
            Point s,
            Point e,
            Vector sDir,
            Vector eDir,
            ref PathEndpointTracker state)
        {
            if (IsFinite(sDir.X) && IsFinite(sDir.Y) && sDir.LengthSquared > 1e-10 && !state.HasFirstSegment)
            {
                state.HasFirstSegment = true;
                state.FirstStart = s;
                state.FirstTangent = sDir;
                state.FirstTangent.Normalize();
            }
            if (IsFinite(eDir.X) && IsFinite(eDir.Y) && eDir.LengthSquared > 1e-10)
            {
                state.LastEnd = e;
                state.LastTangent = eDir;
                state.LastTangent.Normalize();
            }
        }

        private static double RowCoord(
            VsdxGeometryRow row,
            string cellName,
            double fallback,
            double inheritedScale,
            bool allInherited)
        {
            if (TryGetRowDouble(row, cellName, out double v))
            {
                bool isInherited = allInherited || row.InheritedCells.Contains(cellName);
                double scaled = isInherited ? v * inheritedScale : v;
                return IsSafeCoord(scaled) ? scaled : fallback;
            }
            return fallback;
        }

        private static double RowDouble(VsdxGeometryRow row, string cellName, double fallback)
        {
            return TryGetRowDouble(row, cellName, out double v) ? v : fallback;
        }

        private static bool TryGetRowDouble(VsdxGeometryRow row, string cellName, out double value)
        {
            if (row != null &&
                row.Cells.TryGetValue(cellName, out var c) &&
                !string.IsNullOrWhiteSpace(c.Value) &&
                double.TryParse(c.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) &&
                IsSafeCoord(v))
            {
                value = v;
                return true;
            }

            value = 0;
            return false;
        }
    }
}
