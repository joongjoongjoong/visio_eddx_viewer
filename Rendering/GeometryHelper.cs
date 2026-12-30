using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using EddxViewer.Models;
using EddxViewer.Shared;

namespace EddxViewer.Rendering
{
    public struct PageWireSegment : IEquatable<PageWireSegment>
    {
        public int ShapeOrder { get; set; }
        public Point A { get; set; }
        public Point B { get; set; }
        public bool IsHorizontal { get; set; }
        public bool IsVertical { get; set; }

        public bool Equals(PageWireSegment other)
        {
            return ShapeOrder == other.ShapeOrder &&
                   A == other.A &&
                   B == other.B &&
                   IsHorizontal == other.IsHorizontal &&
                   IsVertical == other.IsVertical;
        }

        public override bool Equals(object obj)
        {
            return obj is PageWireSegment other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = ShapeOrder;
                hash = (hash * 397) ^ A.GetHashCode();
                hash = (hash * 397) ^ B.GetHashCode();
                hash = (hash * 397) ^ (IsHorizontal ? 1 : 0);
                hash = (hash * 397) ^ (IsVertical ? 1 : 0);
                return hash;
            }
        }

        public static bool operator ==(PageWireSegment left, PageWireSegment right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(PageWireSegment left, PageWireSegment right)
        {
            return !left.Equals(right);
        }
    }

    public sealed class PageWireIndex
    {
        internal readonly struct IndexedWire
        {
            public IndexedWire(double coord, double spanMin, double spanMax, int shapeOrder)
            {
                Coord = coord;
                SpanMin = spanMin;
                SpanMax = spanMax;
                ShapeOrder = shapeOrder;
            }

            public double Coord { get; }
            public double SpanMin { get; }
            public double SpanMax { get; }
            public int ShapeOrder { get; }
        }

        private static readonly Comparer<IndexedWire> CoordComparer =
            Comparer<IndexedWire>.Create((x, y) => x.Coord.CompareTo(y.Coord));

        private readonly IndexedWire[] _horizontals;
        private readonly IndexedWire[] _verticals;

        private PageWireIndex(IndexedWire[] horizontals, IndexedWire[] verticals)
        {
            _horizontals = horizontals;
            _verticals = verticals;
        }

        public int Count => _horizontals.Length + _verticals.Length;

        public static PageWireIndex Build(IReadOnlyList<PageWireSegment> segments)
        {
            if (segments == null || segments.Count == 0)
                return new PageWireIndex(Array.Empty<IndexedWire>(), Array.Empty<IndexedWire>());

            int hCount = 0;
            int vCount = 0;
            for (int i = 0; i < segments.Count; i++)
            {
                var seg = segments[i];
                if (seg.IsHorizontal) hCount++;
                if (seg.IsVertical) vCount++;
            }

            var horizontals = hCount > 0 ? new IndexedWire[hCount] : Array.Empty<IndexedWire>();
            var verticals = vCount > 0 ? new IndexedWire[vCount] : Array.Empty<IndexedWire>();
            int hi = 0;
            int vi = 0;

            for (int i = 0; i < segments.Count; i++)
            {
                var seg = segments[i];
                if (seg.IsHorizontal)
                {
                    double qy = (seg.A.Y + seg.B.Y) * 0.5;
                    double minQx = Math.Min(seg.A.X, seg.B.X);
                    double maxQx = Math.Max(seg.A.X, seg.B.X);
                    horizontals[hi++] = new IndexedWire(qy, minQx, maxQx, seg.ShapeOrder);
                }
                if (seg.IsVertical)
                {
                    double qx = (seg.A.X + seg.B.X) * 0.5;
                    double minQy = Math.Min(seg.A.Y, seg.B.Y);
                    double maxQy = Math.Max(seg.A.Y, seg.B.Y);
                    verticals[vi++] = new IndexedWire(qx, minQy, maxQy, seg.ShapeOrder);
                }
            }

            if (horizontals.Length > 1)
                Array.Sort(horizontals, CoordComparer);
            if (verticals.Length > 1)
                Array.Sort(verticals, CoordComparer);

            return new PageWireIndex(horizontals, verticals);
        }

        internal void QueryVerticalCrossingsForHorizontal(
            Point pageA,
            Point pageB,
            int shapeOrder,
            int jumpMode,
            double r,
            List<double> hitDistances)
        {
            if (_verticals.Length == 0)
                return;

            double minPx = Math.Min(pageA.X, pageB.X);
            double maxPx = Math.Max(pageA.X, pageB.X);
            double low = minPx + r + 1.2;
            double high = maxPx - r - 1.2;
            if (low >= high)
                return;

            double py = (pageA.Y + pageB.Y) * 0.5;
            int idx = UpperBound(_verticals, low);
            for (int k = idx; k < _verticals.Length; k++)
            {
                var other = _verticals[k];
                if (other.Coord >= high)
                    break;
                if (other.ShapeOrder == shapeOrder)
                    continue;
                if (jumpMode >= 3 && other.ShapeOrder > shapeOrder)
                    continue;
                if (py > other.SpanMin + 1.5 && py < other.SpanMax - 1.5)
                {
                    hitDistances.Add(Math.Abs(other.Coord - pageA.X));
                }
            }
        }

        internal void QueryHorizontalCrossingsForVertical(
            Point pageA,
            Point pageB,
            int shapeOrder,
            int jumpMode,
            double r,
            List<double> hitDistances)
        {
            if (_horizontals.Length == 0)
                return;

            double minPy = Math.Min(pageA.Y, pageB.Y);
            double maxPy = Math.Max(pageA.Y, pageB.Y);
            double low = minPy + r + 1.2;
            double high = maxPy - r - 1.2;
            if (low >= high)
                return;

            double px = (pageA.X + pageB.X) * 0.5;
            int idx = UpperBound(_horizontals, low);
            for (int k = idx; k < _horizontals.Length; k++)
            {
                var other = _horizontals[k];
                if (other.Coord >= high)
                    break;
                if (other.ShapeOrder == shapeOrder)
                    continue;
                if (jumpMode >= 3 && other.ShapeOrder > shapeOrder)
                    continue;
                if (px > other.SpanMin + 1.5 && px < other.SpanMax - 1.5)
                {
                    hitDistances.Add(Math.Abs(other.Coord - pageA.Y));
                }
            }
        }

        private static int UpperBound(IndexedWire[] sorted, double threshold)
        {
            int lo = 0;
            int hi = sorted.Length;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (sorted[mid].Coord <= threshold)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            return lo;
        }
    }

    public static class GeometryHelper
    {
        public struct PathBuildResult : IEquatable<PathBuildResult>
        {
            public StreamGeometry Geometry { get; set; }
            public bool HasEndpoints { get; set; }
            public Point StartPoint { get; set; }
            public Vector StartTangent { get; set; }
            public Point EndPoint { get; set; }
            public Vector EndTangent { get; set; }

            public bool Equals(PathBuildResult other)
            {
                return ReferenceEquals(Geometry, other.Geometry) &&
                       HasEndpoints == other.HasEndpoints &&
                       StartPoint == other.StartPoint &&
                       StartTangent == other.StartTangent &&
                       EndPoint == other.EndPoint &&
                       EndTangent == other.EndTangent;
            }

            public override bool Equals(object obj)
            {
                return obj is PathBuildResult other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = Geometry != null ? Geometry.GetHashCode() : 0;
                    hash = (hash * 397) ^ (HasEndpoints ? 1 : 0);
                    hash = (hash * 397) ^ StartPoint.GetHashCode();
                    hash = (hash * 397) ^ StartTangent.GetHashCode();
                    hash = (hash * 397) ^ EndPoint.GetHashCode();
                    hash = (hash * 397) ^ EndTangent.GetHashCode();
                    return hash;
                }
            }

            public static bool operator ==(PathBuildResult left, PathBuildResult right)
            {
                return left.Equals(right);
            }

            public static bool operator !=(PathBuildResult left, PathBuildResult right)
            {
                return !left.Equals(right);
            }
        }

        private struct PathBuildState
        {
            public Point Cur;
            public bool FigureOpen;
            public bool HasFirstSegment;
            public Point FirstStart;
            public Vector FirstDir;
            public Point LastEnd;
            public Vector LastDir;
        }

        private readonly struct RoundedSubpathSegment
        {
            public RoundedSubpathSegment(
                Point rawStart,
                Point rawEnd,
                Point trimmedStart,
                Point trimmedEnd,
                bool hasEndCorner,
                Point endCornerVertex,
                Point endCornerOut)
            {
                RawStart = rawStart;
                RawEnd = rawEnd;
                TrimmedStart = trimmedStart;
                TrimmedEnd = trimmedEnd;
                HasEndCorner = hasEndCorner;
                EndCornerVertex = endCornerVertex;
                EndCornerOut = endCornerOut;
            }

            public Point RawStart { get; }
            public Point RawEnd { get; }
            public Point TrimmedStart { get; }
            public Point TrimmedEnd { get; }
            public bool HasEndCorner { get; }
            public Point EndCornerVertex { get; }
            public Point EndCornerOut { get; }
        }

        private readonly struct PreparedRoundedSubpath
        {
            public PreparedRoundedSubpath(Point figureStart, bool isClosed, List<RoundedSubpathSegment> segments)
            {
                FigureStart = figureStart;
                IsClosed = isClosed;
                Segments = segments;
            }

            public Point FigureStart { get; }
            public bool IsClosed { get; }
            public List<RoundedSubpathSegment> Segments { get; }
        }

        [ThreadStatic]
        private static List<double> t_hitDistances;

        private static readonly double[] DefaultDashPattern = { 5.0, 3.0 };

        private static readonly double[][] DashPatterns =
        {
            null,                                                   // 0: None
            null,                                                   // 1: Solid
            new[] { 6.0, 3.0 },                                     // 2: Dash
            new[] { 1.5, 2.5 },                                     // 3: Dot
            new[] { 6.0, 2.5, 1.5, 2.5 },                           // 4: Dash-dot
            new[] { 6.0, 2.5, 1.5, 2.5, 1.5, 2.5 },                 // 5: Dash-dot-dot
            new[] { 6.0, 2.5, 1.5, 2.5, 1.5, 2.5, 1.5, 2.5 },       // 6: Dash-dot-dot-dot
            new[] { 10.0, 3.0, 3.0, 3.0 },                          // 7: Long dash-short dash
            new[] { 10.0, 3.0, 3.0, 3.0, 3.0, 3.0 },                // 8: Long dash-short dash-short dash
            new[] { 4.0, 2.5 },                                     // 9: Medium/short dash
            new[] { 2.0, 2.0 },                                     // 10: Dense dot
            new[] { 4.0, 2.0, 1.5, 2.0 },                           // 11: Short dash-dot
            new[] { 4.0, 2.0, 1.5, 2.0, 1.5, 2.0 },                 // 12: Short dash-dot-dot
            new[] { 4.0, 2.0, 1.5, 2.0, 1.5, 2.0, 1.5, 2.0 },       // 13: Short dash-dot-dot-dot
            new[] { 8.0, 2.5, 3.0, 2.5 },                           // 14: Dash-short dash
            new[] { 8.0, 2.5, 3.0, 2.5, 3.0, 2.5 },                 // 15: Dash-short dash-short dash
            new[] { 12.0, 4.0 },                                    // 16: Extra long dash
            new[] { 12.0, 3.0, 1.5, 3.0 },                          // 17: Long dash-dot
            new[] { 12.0, 3.0, 1.5, 3.0, 1.5, 3.0 },                // 18: Long dash-dot-dot
            new[] { 12.0, 3.0, 4.0, 3.0 },                          // 19: Long dash-medium dash
            new[] { 12.0, 3.0, 4.0, 3.0, 4.0, 3.0 },                // 20: Long dash-medium dash-medium dash
            new[] { 3.0, 1.5 },                                     // 21: Tight short dash
            new[] { 1.0, 1.5 },                                     // 22: Fine dense dot
            new[] { 8.0, 3.0 },                                     // 23: Long dash (Visio/Edraw)
            new[] { 8.0, 3.0, 1.5, 2.0, 1.5, 2.0 }                  // 24: Long dash-double dot
        };

        internal static bool IsFinite(double v)
        {
            return !double.IsNaN(v) && !double.IsInfinity(v);
        }

        internal static bool IsFinitePoint(Point p)
        {
            return IsFinite(p.X) && IsFinite(p.Y);
        }

        internal static bool IsFiniteVector(Vector v)
        {
            return IsFinite(v.X) && IsFinite(v.Y);
        }

        internal static double FiniteOrDefault(double v, double fallback = 0.0)
        {
            return IsFinite(v) ? v : fallback;
        }

        public static Color ParseColor(string hex, Color fallback)
        {
            return ColorParser.ParseColor(hex, fallback);
        }

        public static double[] GetDashPattern(int patternId)
        {
            if (patternId >= 0 && patternId < DashPatterns.Length)
                return DashPatterns[patternId];
            return patternId > 1 ? DefaultDashPattern : null;
        }

        public static string PreserveHangulWords(string text, ref char prevChar)
        {
            return TextLayoutHelper.PreserveHangulWords(text, ref prevChar);
        }

        public static string PreserveHangulWords(string text, ref char prevChar, int maxJoinedRunLength)
        {
            return TextLayoutHelper.PreserveHangulWords(text, ref prevChar, maxJoinedRunLength);
        }

        public static bool IsConnectorAnchoredAtBegin(EddxShape shape)
        {
            if (shape == null || !shape.HasConPoints)
                return false;
            return string.Equals(shape.Type, "ConnectLine", StringComparison.OrdinalIgnoreCase);
        }

        public static Matrix BuildShapeTransformMatrix(EddxShape shape, bool isChildShape = false)
        {
            if (shape == null)
                return Matrix.Identity;

            if (IsConnectorAnchoredAtBegin(shape))
            {
                var m = Matrix.Identity;
                var t = shape.Transform;
                double beginX = FiniteOrDefault(shape.BeginX);
                double beginY = FiniteOrDefault(shape.BeginY);
                double endX = FiniteOrDefault(shape.EndX);
                double endY = FiniteOrDefault(shape.EndY);

                if (t != null)
                {
                    double angle = FiniteOrDefault(t.Angle);
                    if (t.FlipX || t.FlipY || Math.Abs(angle) > 1e-6)
                    {
                        double cx = (endX - beginX) * 0.5;
                        double cy = (endY - beginY) * 0.5;
                        m.Translate(-cx, -cy);
                        if (t.FlipX || t.FlipY)
                            m.Scale(t.FlipX ? -1.0 : 1.0, t.FlipY ? -1.0 : 1.0);
                        if (Math.Abs(angle) > 1e-6)
                            m.Rotate(angle);
                        m.Translate(cx, cy);
                    }
                }
                m.Translate(beginX, beginY);
                return m;
            }

            return BuildTransformMatrix(shape.Transform, isChildShape);
        }

        public static Matrix BuildTransformMatrix(EddxTransform t, bool preferLocalPin = false)
        {
            var m = Matrix.Identity;
            if (t == null)
                return m;

            double px = FiniteOrDefault((preferLocalPin && t.HasLocalPin) ? t.PinX : t.GPinX);
            double py = FiniteOrDefault((preferLocalPin && t.HasLocalPin) ? t.PinY : t.GPinY);
            double locX = FiniteOrDefault(t.LocPinX);
            double locY = FiniteOrDefault(t.LocPinY);
            double angle = FiniteOrDefault(t.Angle);

            m.Translate(-locX, -locY);
            if (t.FlipX || t.FlipY)
                m.Scale(t.FlipX ? -1.0 : 1.0, t.FlipY ? -1.0 : 1.0);
            if (Math.Abs(angle) > 1e-6)
                m.Rotate(angle);
            m.Translate(px, py);
            return m;
        }

        public static void CollectWireSegments(EddxShape shape, int shapeOrder, Matrix toPage, List<PageWireSegment> target)
        {
            if (shape == null || target == null || shape.Geometries.Count == 0)
                return;

            foreach (var geom in shape.Geometries)
            {
                if (geom == null || geom.NoShow || geom.NoLine || geom.Commands.Count < 2)
                    continue;
                if (!AllStraightCommands(geom.Commands))
                    continue;

                Point cur = new Point(0, 0);
                bool hasCur = false;
                foreach (var cmd in geom.Commands)
                {
                    if (cmd == null || !IsFinite(cmd.X) || !IsFinite(cmd.Y))
                        continue;

                    Point pPage = toPage.Transform(new Point(cmd.X, cmd.Y));
                    if (!IsFinitePoint(pPage))
                        continue;

                    if (cmd.Kind == PathCommandKind.MoveTo || !hasCur)
                    {
                        cur = pPage;
                        hasCur = true;
                    }
                    else if (cmd.Kind == PathCommandKind.LineTo)
                    {
                        double dx = Math.Abs(pPage.X - cur.X);
                        double dy = Math.Abs(pPage.Y - cur.Y);
                        if (dx > 1.0 || dy > 1.0)
                        {
                            target.Add(new PageWireSegment
                            {
                                ShapeOrder = shapeOrder,
                                A = cur,
                                B = pPage,
                                IsHorizontal = dy <= 0.6 && dx > 2.0,
                                IsVertical = dx <= 0.6 && dy > 2.0
                            });
                        }
                        cur = pPage;
                    }
                }
            }
        }

        public static PathBuildResult BuildWpfGeometryWithJumps(
            EddxGeometry geom,
            int shapeOrder,
            Matrix shapeToPage,
            List<PageWireSegment> allSegments,
            int jumpMode,
            int jumpStyle,
            double jumpSize,
            double rounding = 0)
        {
            PageWireIndex wireIndex = (allSegments != null && allSegments.Count > 0 && jumpMode > 0)
                ? PageWireIndex.Build(allSegments)
                : null;
            return BuildWpfGeometryWithJumps(geom, shapeOrder, shapeToPage, wireIndex, jumpMode, jumpStyle, jumpSize, rounding);
        }

        public static PathBuildResult BuildWpfGeometryWithJumps(
            EddxGeometry geom,
            int shapeOrder,
            Matrix shapeToPage,
            PageWireIndex wireIndex,
            int jumpMode,
            int jumpStyle,
            double jumpSize,
            double rounding = 0)
        {
            double safeRounding = (IsFinite(rounding) && rounding > 0.0) ? rounding : 0.0;
            if (geom == null || geom.Commands.Count < 2 || !AllStraightCommands(geom.Commands) ||
                wireIndex == null || wireIndex.Count == 0 || jumpMode <= 0 || !shapeToPage.HasInverse)
            {
                return BuildWpfGeometry(geom, forceFilled: false, rounding: safeRounding);
            }

            Matrix pageToShape = shapeToPage;
            pageToShape.Invert();
            double det = shapeToPage.M11 * shapeToPage.M22 - shapeToPage.M12 * shapeToPage.M21;
            bool isReflected = det < 0.0;
            double safeJumpSize = IsFinite(jumpSize) ? jumpSize : 6.0;
            double r = Math.Max(2.5, Math.Min(12.0, safeJumpSize * 0.55));
            bool isFilled = !geom.NoFill;

            var subpaths = ExtractStraightSubpaths(geom.Commands);
            var sg = new StreamGeometry
            {
                FillRule = (isFilled && subpaths.Count > 1) ? FillRule.EvenOdd : FillRule.Nonzero
            };

            bool hasFirst = false;
            Point firstStart = new Point(0, 0);
            Vector firstDir = new Vector(1, 0);
            Point lastEnd = new Point(0, 0);
            Vector lastDir = new Vector(1, 0);

            using (var ctx = sg.Open())
            {
                for (int s = 0; s < subpaths.Count; s++)
                {
                    if (!TryPrepareRoundedSubpath(subpaths[s], geom.Closed, safeRounding, out var prepared))
                        continue;

                    ctx.BeginFigure(prepared.FigureStart, isFilled, prepared.IsClosed);
                    for (int i = 0; i < prepared.Segments.Count; i++)
                    {
                        var seg = prepared.Segments[i];
                        Point pageA = shapeToPage.Transform(seg.TrimmedStart);
                        Point pageB = shapeToPage.Transform(seg.TrimmedEnd);

                        if (IsFinitePoint(pageA) && IsFinitePoint(pageB))
                        {
                            EmitSegmentWithJumps(
                                ctx,
                                pageA,
                                pageB,
                                pageToShape,
                                isReflected,
                                shapeOrder,
                                wireIndex,
                                jumpMode,
                                jumpStyle,
                                r);
                        }
                        else if (IsFinitePoint(seg.TrimmedEnd))
                        {
                            ctx.LineTo(seg.TrimmedEnd, true, true);
                        }

                        if (seg.HasEndCorner && IsFinitePoint(seg.EndCornerVertex) && IsFinitePoint(seg.EndCornerOut))
                        {
                            ctx.QuadraticBezierTo(seg.EndCornerVertex, seg.EndCornerOut, true, true);
                        }

                        if (!prepared.IsClosed)
                        {
                            Vector rawVec = seg.RawEnd - seg.RawStart;
                            RecordSegment(
                                seg.RawStart,
                                seg.RawEnd,
                                rawVec,
                                rawVec,
                                ref hasFirst,
                                ref firstStart,
                                ref firstDir,
                                ref lastEnd,
                                ref lastDir);
                        }
                    }
                }
            }

            sg.Freeze();
            return new PathBuildResult
            {
                Geometry = sg,
                HasEndpoints = hasFirst,
                StartPoint = firstStart,
                StartTangent = firstDir,
                EndPoint = lastEnd,
                EndTangent = lastDir
            };
        }

        private static void EmitSegmentWithJumps(
            StreamGeometryContext ctx,
            Point pageA,
            Point pageB,
            Matrix pageToShape,
            bool isReflected,
            int shapeOrder,
            PageWireIndex wireIndex,
            int jumpMode,
            int jumpStyle,
            double r)
        {
            Point localEnd = pageToShape.Transform(pageB);
            Vector segVec = pageB - pageA;
            double segLen = segVec.Length;
            if (!IsFinite(segLen) || segLen <= 1e-6)
            {
                if (IsFinitePoint(localEnd))
                    ctx.LineTo(localEnd, true, true);
                return;
            }

            bool isHoriz = Math.Abs(segVec.Y) <= 0.6 && Math.Abs(segVec.X) > 2.0 * r + 2.0;
            bool isVert = Math.Abs(segVec.X) <= 0.6 && Math.Abs(segVec.Y) > 2.0 * r + 2.0;

            bool thisSegmentCanJump =
                (jumpMode == 1 && isHoriz) ||
                (jumpMode == 2 && isVert) ||
                (jumpMode >= 3 && (isHoriz || isVert));

            if (!thisSegmentCanJump || segLen <= 2.2 * r + 2.0)
            {
                if (IsFinitePoint(localEnd))
                    ctx.LineTo(localEnd, true, true);
                return;
            }

            var hitDistances = t_hitDistances;
            if (hitDistances == null)
            {
                hitDistances = new List<double>(16);
                t_hitDistances = hitDistances;
            }
            else
            {
                hitDistances.Clear();
            }

            if (isHoriz)
            {
                wireIndex.QueryVerticalCrossingsForHorizontal(pageA, pageB, shapeOrder, jumpMode, r, hitDistances);
            }
            else if (isVert)
            {
                wireIndex.QueryHorizontalCrossingsForVertical(pageA, pageB, shapeOrder, jumpMode, r, hitDistances);
            }

            if (hitDistances.Count == 0)
            {
                if (IsFinitePoint(localEnd))
                    ctx.LineTo(localEnd, true, true);
                return;
            }

            hitDistances.Sort();
            Vector dir = segVec / segLen;
            double cursorAlongSeg = 0.0;
            double lastAccepted = -999.0;

            for (int h = 0; h < hitDistances.Count; h++)
            {
                double d = hitDistances[h];
                if (d - lastAccepted < 2.15 * r)
                    continue;

                // Ensure jump arc [d - r, d + r] fits strictly inside the remaining straight segment before any end corner fillet
                double jumpStart = d - r;
                double jumpEnd = d + r;
                if (jumpStart < cursorAlongSeg + 0.25 || jumpEnd > segLen - 0.5)
                    continue;

                lastAccepted = d;
                cursorAlongSeg = jumpEnd;

                Point center = pageA + dir * d;
                Point before = pageToShape.Transform(center - dir * r);
                Point after = pageToShape.Transform(center + dir * r);
                if (!IsFinitePoint(before) || !IsFinitePoint(after))
                    continue;

                ctx.LineTo(before, true, true);

                if (jumpStyle == 1)
                {
                    ctx.BeginFigure(after, false, false);
                }
                else if (jumpStyle >= 2)
                {
                    Vector bulgePage = isHoriz ? new Vector(0, -r) : new Vector(-r, 0);
                    Point b1 = pageToShape.Transform(center - dir * r + bulgePage);
                    Point b2 = pageToShape.Transform(center + dir * r + bulgePage);
                    if (IsFinitePoint(b1) && IsFinitePoint(b2))
                    {
                        ctx.LineTo(b1, true, true);
                        ctx.LineTo(b2, true, true);
                    }
                    ctx.LineTo(after, true, true);
                }
                else
                {
                    SweepDirection sweep = isHoriz
                        ? (dir.X >= 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise)
                        : (dir.Y >= 0 ? SweepDirection.Counterclockwise : SweepDirection.Clockwise);
                    if (isReflected)
                    {
                        sweep = sweep == SweepDirection.Clockwise
                            ? SweepDirection.Counterclockwise
                            : SweepDirection.Clockwise;
                    }

                    Vector localDir = pageToShape.Transform(dir);
                    Vector localPerp = pageToShape.Transform(new Vector(-dir.Y, dir.X));
                    double rx = Math.Max(0.5, r * localDir.Length);
                    double ry = Math.Max(0.5, r * localPerp.Length);
                    double arcRotDeg = localDir.LengthSquared > 1e-8
                        ? Math.Atan2(localDir.Y, localDir.X) * 180.0 / Math.PI
                        : 0.0;
                    if (IsFinite(rx) && IsFinite(ry) && IsFinite(arcRotDeg))
                    {
                        ctx.ArcTo(after, new Size(rx, ry), arcRotDeg, false, sweep, true, false);
                    }
                    else
                    {
                        ctx.LineTo(after, true, true);
                    }
                }
            }

            if (segLen - cursorAlongSeg > 1e-5 && IsFinitePoint(localEnd))
            {
                ctx.LineTo(localEnd, true, true);
            }
        }

        public static PathBuildResult BuildWpfGeometry(EddxGeometry geom, bool forceFilled = false, double rounding = 0)
        {
            var result = new PathBuildResult();
            if (geom == null || geom.Commands.Count == 0)
                return result;

            bool isFilled = forceFilled || !geom.NoFill;
            double safeRounding = (IsFinite(rounding) && rounding > 0.0) ? rounding : 0.0;

            if (safeRounding > 1e-4 && AllStraightCommands(geom.Commands))
            {
                return BuildRoundedEddxPolyline(geom, isFilled, safeRounding);
            }

            var sg = new StreamGeometry
            {
                FillRule = ShouldUseEvenOddFill(geom, isFilled) ? FillRule.EvenOdd : FillRule.Nonzero
            };

            var state = new PathBuildState
            {
                Cur = new Point(0, 0),
                FirstStart = new Point(0, 0),
                FirstDir = new Vector(1, 0),
                LastEnd = new Point(0, 0),
                LastDir = new Vector(1, 0)
            };

            using (var ctx = sg.Open())
            {
                for (int i = 0; i < geom.Commands.Count; i++)
                {
                    var cmd = geom.Commands[i];
                    if (cmd == null)
                        continue;

                    switch (cmd.Kind)
                    {
                        case PathCommandKind.MoveTo:
                            EmitMoveToCommand(ctx, geom, i, cmd, isFilled, ref state);
                            break;
                        case PathCommandKind.LineTo:
                            EmitLineToCommand(ctx, geom, cmd, isFilled, ref state);
                            break;
                        case PathCommandKind.CurveTo:
                            EmitCurveToCommand(ctx, geom, cmd, isFilled, ref state);
                            break;
                        case PathCommandKind.EllipseArcTo2:
                            EmitEllipseArcTo2Command(ctx, geom, cmd, isFilled, ref state);
                            break;
                        case PathCommandKind.Ellipse:
                            EmitEllipseCommand(ctx, cmd, isFilled, ref state);
                            break;
                        case PathCommandKind.EllipseArcTo:
                            EmitEllipseArcToCommand(ctx, geom, cmd, isFilled, ref state);
                            break;
                        case PathCommandKind.ArcTo:
                            EmitBowArcToCommand(ctx, geom, cmd, isFilled, ref state);
                            break;
                        case PathCommandKind.InfiniteLine:
                            EmitInfiniteLineCommand(ctx, cmd, ref state);
                            break;
                    }
                }
            }

            sg.Freeze();
            result.Geometry = sg;
            result.HasEndpoints = state.HasFirstSegment;
            result.StartPoint = state.FirstStart;
            result.StartTangent = state.FirstDir;
            result.EndPoint = state.LastEnd;
            result.EndTangent = state.LastDir;
            return result;
        }

        private static void EnsureFigureOpen(StreamGeometryContext ctx, bool isFilled, bool isClosed, ref PathBuildState state)
        {
            if (!state.FigureOpen)
            {
                ctx.BeginFigure(state.Cur, isFilled, isClosed);
                state.FigureOpen = true;
                if (!state.HasFirstSegment)
                    state.FirstStart = state.Cur;
            }
        }

        private static void EmitMoveToCommand(
            StreamGeometryContext ctx,
            EddxGeometry geom,
            int index,
            EddxPathCommand cmd,
            bool isFilled,
            ref PathBuildState state)
        {
            if (!IsFinite(cmd.X) || !IsFinite(cmd.Y))
            {
                state.FigureOpen = false;
                return;
            }

            state.Cur = new Point(cmd.X, cmd.Y);
            // Avoid opening a phantom empty figure immediately before Ellipse, MoveTo, InfiniteLine, or end of commands
            if (index + 1 < geom.Commands.Count &&
                geom.Commands[index + 1] != null &&
                geom.Commands[index + 1].Kind != PathCommandKind.Ellipse &&
                geom.Commands[index + 1].Kind != PathCommandKind.MoveTo &&
                geom.Commands[index + 1].Kind != PathCommandKind.InfiniteLine)
            {
                ctx.BeginFigure(state.Cur, isFilled, geom.Closed);
                state.FigureOpen = true;
                if (!state.HasFirstSegment)
                    state.FirstStart = state.Cur;
            }
            else
            {
                state.FigureOpen = false;
            }
        }

        private static void EmitLineToCommand(
            StreamGeometryContext ctx,
            EddxGeometry geom,
            EddxPathCommand cmd,
            bool isFilled,
            ref PathBuildState state)
        {
            if (!IsFinite(cmd.X) || !IsFinite(cmd.Y))
                return;

            EnsureFigureOpen(ctx, isFilled, geom.Closed, ref state);
            var p = new Point(cmd.X, cmd.Y);
            ctx.LineTo(p, true, true);
            Vector delta = p - state.Cur;
            RecordSegment(
                state.Cur,
                p,
                delta,
                delta,
                ref state.HasFirstSegment,
                ref state.FirstStart,
                ref state.FirstDir,
                ref state.LastEnd,
                ref state.LastDir);
            state.Cur = p;
        }

        private static void EmitCurveToCommand(
            StreamGeometryContext ctx,
            EddxGeometry geom,
            EddxPathCommand cmd,
            bool isFilled,
            ref PathBuildState state)
        {
            if (!IsFinite(cmd.A) || !IsFinite(cmd.B) ||
                !IsFinite(cmd.C) || !IsFinite(cmd.D) ||
                !IsFinite(cmd.X) || !IsFinite(cmd.Y))
            {
                return;
            }

            EnsureFigureOpen(ctx, isFilled, geom.Closed, ref state);
            var c1 = new Point(cmd.A, cmd.B);
            var c2 = new Point(cmd.C, cmd.D);
            var p = new Point(cmd.X, cmd.Y);
            ctx.BezierTo(c1, c2, p, true, true);

            Vector sDir = (c1 - state.Cur).LengthSquared > 1e-6
                ? (c1 - state.Cur)
                : ((c2 - state.Cur).LengthSquared > 1e-6 ? (c2 - state.Cur) : (p - state.Cur));
            Vector eDir = (p - c2).LengthSquared > 1e-6
                ? (p - c2)
                : ((p - c1).LengthSquared > 1e-6 ? (p - c1) : (p - state.Cur));

            RecordSegment(
                state.Cur,
                p,
                sDir,
                eDir,
                ref state.HasFirstSegment,
                ref state.FirstStart,
                ref state.FirstDir,
                ref state.LastEnd,
                ref state.LastDir);
            state.Cur = p;
        }

        private static void EmitEllipseArcTo2Command(
            StreamGeometryContext ctx,
            EddxGeometry geom,
            EddxPathCommand cmd,
            bool isFilled,
            ref PathBuildState state)
        {
            if (!IsFinite(cmd.X) || !IsFinite(cmd.Y) ||
                !IsFinite(cmd.A) || !IsFinite(cmd.B) ||
                !IsFinite(cmd.C) || !IsFinite(cmd.D))
            {
                return;
            }

            double cx = cmd.X;
            double cy = cmd.Y;
            double rx = Math.Abs(cmd.A);
            double ry = Math.Abs(cmd.B);
            double startDeg = cmd.C;
            double sweepDeg = cmd.D;

            if (rx < 1e-6 || ry < 1e-6 || Math.Abs(sweepDeg) < 1e-6)
                return;

            double startRad = startDeg * Math.PI / 180.0;
            if (!state.FigureOpen)
            {
                state.Cur = new Point(cx + rx * Math.Cos(startRad), cy + ry * Math.Sin(startRad));
                if (!IsFinitePoint(state.Cur))
                    return;
                ctx.BeginFigure(state.Cur, isFilled, geom.Closed);
                state.FigureOpen = true;
                if (!state.HasFirstSegment)
                    state.FirstStart = state.Cur;
            }

            var sweepDir = sweepDeg >= 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise;
            double sign = sweepDeg >= 0 ? 1.0 : -1.0;
            double endRad = (startDeg + sweepDeg) * Math.PI / 180.0;
            var endPt = new Point(cx + rx * Math.Cos(endRad), cy + ry * Math.Sin(endRad));
            if (!IsFinitePoint(endPt))
                return;

            if (Math.Abs(sweepDeg) >= 359.99)
            {
                double halfRad = (startDeg + sign * 180.0) * Math.PI / 180.0;
                var midPt = new Point(cx + rx * Math.Cos(halfRad), cy + ry * Math.Sin(halfRad));
                if (!IsFinitePoint(midPt))
                    return;
                ctx.ArcTo(midPt, new Size(rx, ry), 0, false, sweepDir, true, true);
                ctx.ArcTo(endPt, new Size(rx, ry), 0, false, sweepDir, true, true);
            }
            else
            {
                bool isLarge = Math.Abs(sweepDeg) > 180.0;
                ctx.ArcTo(endPt, new Size(rx, ry), 0, isLarge, sweepDir, true, true);
            }

            var sDir = new Vector(-rx * Math.Sin(startRad) * sign, ry * Math.Cos(startRad) * sign);
            var eDir = new Vector(-rx * Math.Sin(endRad) * sign, ry * Math.Cos(endRad) * sign);
            RecordSegment(
                state.Cur,
                endPt,
                sDir,
                eDir,
                ref state.HasFirstSegment,
                ref state.FirstStart,
                ref state.FirstDir,
                ref state.LastEnd,
                ref state.LastDir);
            state.Cur = endPt;
        }

        private static void EmitEllipseCommand(
            StreamGeometryContext ctx,
            EddxPathCommand cmd,
            bool isFilled,
            ref PathBuildState state)
        {
            if (!IsFinite(cmd.X) || !IsFinite(cmd.Y) ||
                !IsFinite(cmd.A) || !IsFinite(cmd.B) ||
                !IsFinite(cmd.C) || !IsFinite(cmd.D))
            {
                return;
            }

            double cx = cmd.X;
            double cy = cmd.Y;
            double ux = cmd.A - cx;
            double uy = cmd.B - cy;
            double vx = cmd.C - cx;
            double vy = cmd.D - cy;
            double r1 = Math.Sqrt(ux * ux + uy * uy);
            double r2 = Math.Sqrt(vx * vx + vy * vy);
            double cross = Math.Abs(ux * vy - uy * vx);

            double rx;
            double ry;
            double rotRad;
            if (IsFinite(r1) && IsFinite(r2) && r1 > 1e-5 && r2 > 1e-5 && cross > 1e-3 * r1 * r2)
            {
                double m11 = ux * ux + vx * vx;
                double m22 = uy * uy + vy * vy;
                double m12 = ux * uy + vx * vy;
                double tr = m11 + m22;
                double diff = m11 - m22;
                double disc = Math.Sqrt(diff * diff + 4.0 * m12 * m12);
                double lam1 = Math.Max(0.0, 0.5 * (tr + disc));
                double lam2 = Math.Max(0.0, 0.5 * (tr - disc));
                rx = Math.Sqrt(lam1);
                ry = Math.Sqrt(lam2);
                rotRad = (disc > 1e-9) ? 0.5 * Math.Atan2(2.0 * m12, diff) : 0.0;
            }
            else
            {
                rx = Math.Abs(ux);
                ry = Math.Abs(uy);
                if (rx < 1e-5) rx = Math.Abs(vx);
                if (ry < 1e-5) ry = Math.Abs(vy);
                rotRad = 0.0;
            }

            if (IsFinite(rx) && IsFinite(ry) && IsFinite(rotRad) && rx > 1e-6 && ry > 1e-6)
            {
                double rotDeg = rotRad * 180.0 / Math.PI;
                var p1 = new Point(cx + rx * Math.Cos(rotRad), cy + rx * Math.Sin(rotRad));
                var p2 = new Point(cx - rx * Math.Cos(rotRad), cy - rx * Math.Sin(rotRad));
                if (!IsFinitePoint(p1) || !IsFinitePoint(p2))
                    return;

                ctx.BeginFigure(p1, isFilled, true);
                ctx.ArcTo(p2, new Size(rx, ry), rotDeg, false, SweepDirection.Clockwise, true, true);
                ctx.ArcTo(p1, new Size(rx, ry), rotDeg, false, SweepDirection.Clockwise, true, true);
                state.Cur = p1;
                state.FigureOpen = false;
            }
        }

        private static void EmitEllipseArcToCommand(
            StreamGeometryContext ctx,
            EddxGeometry geom,
            EddxPathCommand cmd,
            bool isFilled,
            ref PathBuildState state)
        {
            if (!IsFinite(cmd.X) || !IsFinite(cmd.Y))
                return;

            EnsureFigureOpen(ctx, isFilled, geom.Closed, ref state);
            var endPt = new Point(cmd.X, cmd.Y);
            if (IsFinite(cmd.A) && IsFinite(cmd.B) &&
                TryComputeEllipticalArc(
                    state.Cur,
                    new Point(cmd.A, cmd.B),
                    endPt,
                    cmd.C,
                    cmd.D,
                    angleInDegrees: true,
                    out double rx,
                    out double ry,
                    out double rotDeg,
                    out bool isLarge,
                    out SweepDirection sweepDir,
                    out Vector sTan,
                    out Vector eTan))
            {
                ctx.ArcTo(endPt, new Size(rx, ry), rotDeg, isLarge, sweepDir, true, true);
                RecordSegment(
                    state.Cur,
                    endPt,
                    sTan,
                    eTan,
                    ref state.HasFirstSegment,
                    ref state.FirstStart,
                    ref state.FirstDir,
                    ref state.LastEnd,
                    ref state.LastDir);
            }
            else
            {
                ctx.LineTo(endPt, true, true);
                Vector delta = endPt - state.Cur;
                RecordSegment(
                    state.Cur,
                    endPt,
                    delta,
                    delta,
                    ref state.HasFirstSegment,
                    ref state.FirstStart,
                    ref state.FirstDir,
                    ref state.LastEnd,
                    ref state.LastDir);
            }
            state.Cur = endPt;
        }

        private static void EmitBowArcToCommand(
            StreamGeometryContext ctx,
            EddxGeometry geom,
            EddxPathCommand cmd,
            bool isFilled,
            ref PathBuildState state)
        {
            if (!IsFinite(cmd.X) || !IsFinite(cmd.Y))
                return;

            EnsureFigureOpen(ctx, isFilled, geom.Closed, ref state);
            var endPt = new Point(cmd.X, cmd.Y);
            if (TryComputeBowArc(
                    state.Cur,
                    endPt,
                    cmd.A,
                    out double r,
                    out bool isLarge,
                    out SweepDirection sweepDir,
                    out Vector sTan,
                    out Vector eTan))
            {
                ctx.ArcTo(endPt, new Size(r, r), 0, isLarge, sweepDir, true, true);
                RecordSegment(
                    state.Cur,
                    endPt,
                    sTan,
                    eTan,
                    ref state.HasFirstSegment,
                    ref state.FirstStart,
                    ref state.FirstDir,
                    ref state.LastEnd,
                    ref state.LastDir);
            }
            else
            {
                ctx.LineTo(endPt, true, true);
                Vector delta = endPt - state.Cur;
                RecordSegment(
                    state.Cur,
                    endPt,
                    delta,
                    delta,
                    ref state.HasFirstSegment,
                    ref state.FirstStart,
                    ref state.FirstDir,
                    ref state.LastEnd,
                    ref state.LastDir);
            }
            state.Cur = endPt;
        }

        private static void EmitInfiniteLineCommand(
            StreamGeometryContext ctx,
            EddxPathCommand cmd,
            ref PathBuildState state)
        {
            if (!IsFinite(cmd.X) || !IsFinite(cmd.Y) || !IsFinite(cmd.A) || !IsFinite(cmd.B))
                return;

            var p1 = new Point(cmd.X, cmd.Y);
            var p2 = new Point(cmd.A, cmd.B);
            Vector dir = p2 - p1;
            double dist = dir.Length;
            if (dist > 1e-5 && IsFinite(dist))
            {
                dir /= dist;
                const double minExtent = 1000.0;
                Point startPt = p1;
                Point endPt = p2;
                if (dist < minExtent)
                {
                    double extra = (minExtent - dist) * 0.5;
                    startPt = p1 - dir * extra;
                    endPt = p2 + dir * extra;
                }
                if (!IsFinitePoint(startPt) || !IsFinitePoint(endPt))
                    return;

                ctx.BeginFigure(startPt, false, false);
                ctx.LineTo(endPt, true, true);
                RecordSegment(
                    startPt,
                    endPt,
                    dir,
                    dir,
                    ref state.HasFirstSegment,
                    ref state.FirstStart,
                    ref state.FirstDir,
                    ref state.LastEnd,
                    ref state.LastDir);
                state.Cur = endPt;
                state.FigureOpen = false;
            }
        }

        private static bool TryComputeCornerFillet(
            Point prev,
            Point curr,
            Point next,
            double rounding,
            out Point trimIn,
            out Point trimOut)
        {
            trimIn = curr;
            trimOut = curr;
            if (rounding <= 1e-4)
                return false;

            Vector vIn = prev - curr;
            Vector vOut = next - curr;
            double dIn = vIn.Length;
            double dOut = vOut.Length;
            if (!IsFinite(dIn) || !IsFinite(dOut) || dIn <= 1e-6 || dOut <= 1e-6)
                return false;

            double rc = Math.Min(rounding, Math.Min(dIn, dOut) * 0.45);
            if (rc <= 1e-5)
                return false;

            trimIn = curr + (vIn / dIn) * rc;
            trimOut = curr + (vOut / dOut) * rc;
            return IsFinitePoint(trimIn) && IsFinitePoint(trimOut);
        }

        private static bool TryPrepareRoundedSubpath(
            List<Point> rawPts,
            bool geomClosed,
            double rounding,
            out PreparedRoundedSubpath prepared)
        {
            prepared = default;
            if (rawPts == null || rawPts.Count < 2)
                return false;

            // Deduplicate consecutive near-identical vertices so coincident orthogonal waypoints round cleanly
            var pts = new List<Point>(rawPts.Count) { rawPts[0] };
            for (int i = 1; i < rawPts.Count; i++)
            {
                if ((rawPts[i] - pts[pts.Count - 1]).LengthSquared > 1e-8)
                    pts.Add(rawPts[i]);
            }

            if (pts.Count < 2)
            {
                // Preserve degenerate 2-point zero-length figure if input had two identical finite points
                pts.Add(rawPts[rawPts.Count - 1]);
            }

            bool dupClose = pts.Count >= 3 && (pts[0] - pts[pts.Count - 1]).LengthSquared < 1e-4;
            bool closed = geomClosed || dupClose;
            if (dupClose)
                pts.RemoveAt(pts.Count - 1);

            int n = pts.Count;
            if (n < 2)
                return false;

            if (closed && n >= 3)
            {
                var hasFillet = new bool[n];
                var trimIn = new Point[n];
                var trimOut = new Point[n];
                for (int i = 0; i < n; i++)
                {
                    Point prev = pts[(i - 1 + n) % n];
                    Point curr = pts[i];
                    Point next = pts[(i + 1) % n];
                    hasFillet[i] = TryComputeCornerFillet(prev, curr, next, rounding, out trimIn[i], out trimOut[i]);
                }

                var segments = new List<RoundedSubpathSegment>(n);
                for (int i = 0; i < n; i++)
                {
                    int nextIdx = (i + 1) % n;
                    segments.Add(new RoundedSubpathSegment(
                        rawStart: pts[i],
                        rawEnd: pts[nextIdx],
                        trimmedStart: trimOut[i],
                        trimmedEnd: trimIn[nextIdx],
                        hasEndCorner: hasFillet[nextIdx],
                        endCornerVertex: pts[nextIdx],
                        endCornerOut: trimOut[nextIdx]));
                }

                prepared = new PreparedRoundedSubpath(trimOut[0], isClosed: true, segments);
                return true;
            }
            else
            {
                var hasFillet = new bool[n];
                var trimIn = new Point[n];
                var trimOut = new Point[n];
                trimIn[0] = pts[0];
                trimOut[0] = pts[0];
                trimIn[n - 1] = pts[n - 1];
                trimOut[n - 1] = pts[n - 1];

                for (int i = 1; i < n - 1; i++)
                {
                    hasFillet[i] = TryComputeCornerFillet(pts[i - 1], pts[i], pts[i + 1], rounding, out trimIn[i], out trimOut[i]);
                }

                var segments = new List<RoundedSubpathSegment>(n - 1);
                for (int i = 0; i < n - 1; i++)
                {
                    int nextIdx = i + 1;
                    segments.Add(new RoundedSubpathSegment(
                        rawStart: pts[i],
                        rawEnd: pts[nextIdx],
                        trimmedStart: trimOut[i],
                        trimmedEnd: trimIn[nextIdx],
                        hasEndCorner: hasFillet[nextIdx],
                        endCornerVertex: pts[nextIdx],
                        endCornerOut: trimOut[nextIdx]));
                }

                prepared = new PreparedRoundedSubpath(pts[0], isClosed: closed, segments);
                return true;
            }
        }

        private static PathBuildResult BuildRoundedEddxPolyline(EddxGeometry geom, bool isFilled, double rounding)
        {
            var result = new PathBuildResult();
            var subpaths = ExtractStraightSubpaths(geom.Commands);

            var sg = new StreamGeometry
            {
                FillRule = (isFilled && subpaths.Count > 1) ? FillRule.EvenOdd : FillRule.Nonzero
            };

            bool hasFirst = false;
            Point firstStart = new Point(0, 0);
            Vector firstDir = new Vector(1, 0);
            Point lastEnd = new Point(0, 0);
            Vector lastDir = new Vector(1, 0);

            using (var ctx = sg.Open())
            {
                for (int s = 0; s < subpaths.Count; s++)
                {
                    if (!TryPrepareRoundedSubpath(subpaths[s], geom.Closed, rounding, out var prepared))
                        continue;

                    ctx.BeginFigure(prepared.FigureStart, isFilled, prepared.IsClosed);
                    for (int i = 0; i < prepared.Segments.Count; i++)
                    {
                        var seg = prepared.Segments[i];
                        ctx.LineTo(seg.TrimmedEnd, true, true);
                        if (seg.HasEndCorner)
                        {
                            ctx.QuadraticBezierTo(seg.EndCornerVertex, seg.EndCornerOut, true, true);
                        }
                    }

                    if (!prepared.IsClosed && prepared.Segments.Count > 0)
                    {
                        var firstSeg = prepared.Segments[0];
                        var lastSeg = prepared.Segments[prepared.Segments.Count - 1];
                        RecordSegment(
                            firstSeg.RawStart,
                            lastSeg.RawEnd,
                            firstSeg.RawEnd - firstSeg.RawStart,
                            lastSeg.RawEnd - lastSeg.RawStart,
                            ref hasFirst,
                            ref firstStart,
                            ref firstDir,
                            ref lastEnd,
                            ref lastDir);
                    }
                }
            }

            sg.Freeze();
            result.Geometry = sg;
            result.HasEndpoints = hasFirst;
            result.StartPoint = firstStart;
            result.StartTangent = firstDir;
            result.EndPoint = lastEnd;
            result.EndTangent = lastDir;
            return result;
        }

        private static List<List<Point>> ExtractStraightSubpaths(List<EddxPathCommand> commands)
        {
            var subpaths = new List<List<Point>>();
            List<Point> current = null;
            for (int i = 0; i < commands.Count; i++)
            {
                var cmd = commands[i];
                if (cmd == null || !IsFinite(cmd.X) || !IsFinite(cmd.Y))
                    continue;

                var pt = new Point(cmd.X, cmd.Y);
                if (cmd.Kind == PathCommandKind.MoveTo || current == null)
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

        private static bool AllStraightCommands(List<EddxPathCommand> commands)
        {
            for (int i = 0; i < commands.Count; i++)
            {
                var cmd = commands[i];
                if (cmd == null)
                    continue;
                var k = cmd.Kind;
                if (k != PathCommandKind.MoveTo && k != PathCommandKind.LineTo)
                    return false;
            }
            return true;
        }

        private static bool ShouldUseEvenOddFill(EddxGeometry geom, bool isFilled)
        {
            if (!isFilled || geom == null || geom.Commands.Count == 0)
                return false;

            int figureCount = 0;
            bool hasOpenPathFigure = false;
            for (int i = 0; i < geom.Commands.Count; i++)
            {
                var cmd = geom.Commands[i];
                if (cmd == null)
                    continue;

                var k = cmd.Kind;
                if (k == PathCommandKind.Ellipse)
                {
                    figureCount++;
                    hasOpenPathFigure = false;
                    if (figureCount > 1)
                        return true;
                }
                else if (k == PathCommandKind.MoveTo || k == PathCommandKind.InfiniteLine)
                {
                    hasOpenPathFigure = false;
                }
                else if (!hasOpenPathFigure)
                {
                    hasOpenPathFigure = true;
                    figureCount++;
                    if (figureCount > 1)
                        return true;
                }
            }
            return false;
        }

        private static void RecordSegment(
            Point segStart,
            Point segEnd,
            Vector sDir,
            Vector eDir,
            ref bool hasFirst,
            ref Point firstStart,
            ref Vector firstDir,
            ref Point lastEnd,
            ref Vector lastDir)
        {
            if (IsFiniteVector(sDir) && sDir.LengthSquared > 1e-8 && !hasFirst && IsFinitePoint(segStart))
            {
                hasFirst = true;
                firstStart = segStart;
                firstDir = sDir;
                firstDir.Normalize();
            }
            if (IsFiniteVector(eDir) && eDir.LengthSquared > 1e-8 && IsFinitePoint(segEnd))
            {
                lastEnd = segEnd;
                lastDir = eDir;
                lastDir.Normalize();
            }
        }

        public static bool TryComputeBowArc(
            Point p0,
            Point p1,
            double bow,
            out double radius,
            out bool isLargeArc,
            out SweepDirection sweepDir,
            out Vector startTangent,
            out Vector endTangent)
        {
            radius = 0;
            isLargeArc = false;
            sweepDir = SweepDirection.Clockwise;
            startTangent = new Vector(1, 0);
            endTangent = new Vector(1, 0);

            if (!IsFinitePoint(p0) || !IsFinitePoint(p1) || !IsFinite(bow))
                return false;

            startTangent = p1 - p0;
            endTangent = p1 - p0;

            double dx = p1.X - p0.X;
            double dy = p1.Y - p0.Y;
            double chord = Math.Sqrt(dx * dx + dy * dy);
            double h = Math.Abs(bow);

            if (chord < 1e-5 || h < 1e-5 || !IsFinite(chord) || !IsFinite(h))
                return false;

            radius = (chord * chord / 4.0 + h * h) / (2.0 * h);
            if (!IsFinite(radius) || radius < 1e-5)
                return false;

            isLargeArc = h > radius;
            sweepDir = bow < 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise;

            double sign = bow >= 0 ? 1.0 : -1.0;
            Vector u = new Vector(dx / chord, dy / chord);
            Vector n = new Vector(-u.Y, u.X);
            Point mid = new Point((p0.X + p1.X) * 0.5, (p0.Y + p1.Y) * 0.5);
            Point center = mid + n * (bow - sign * radius);
            Vector v0 = p0 - center;
            Vector v1 = p1 - center;
            startTangent = new Vector(sign * v0.Y, -sign * v0.X);
            endTangent = new Vector(sign * v1.Y, -sign * v1.X);
            return IsFiniteVector(startTangent) && IsFiniteVector(endTangent);
        }

        public static bool TryComputeEllipticalArc(
            Point p0,
            Point pm,
            Point p1,
            double angleC,
            double ratioD,
            bool angleInDegrees,
            out double rx,
            out double ry,
            out double rotDeg,
            out bool isLargeArc,
            out SweepDirection sweepDir,
            out Vector startTangent,
            out Vector endTangent)
        {
            rx = 0;
            ry = 0;
            rotDeg = 0;
            isLargeArc = false;
            sweepDir = SweepDirection.Clockwise;
            startTangent = new Vector(1, 0);
            endTangent = new Vector(1, 0);

            if (!IsFinitePoint(p0) || !IsFinitePoint(pm) || !IsFinitePoint(p1))
                return false;

            startTangent = p1 - p0;
            endTangent = p1 - p0;

            if ((p1 - p0).LengthSquared < 1e-8)
                return false;

            double d = (IsFinite(ratioD) && Math.Abs(ratioD) > 1e-5) ? Math.Abs(ratioD) : 1.0;
            double safeAngle = IsFinite(angleC) ? angleC : 0.0;
            double angleRad = angleInDegrees ? safeAngle * Math.PI / 180.0 : safeAngle;
            rotDeg = angleRad * 180.0 / Math.PI;

            double cos = Math.Cos(-angleRad);
            double sin = Math.Sin(-angleRad);

            Point ToCircle(Point p) => new Point(p.X * cos - p.Y * sin, (p.X * sin + p.Y * cos) * d);

            var a = ToCircle(p0);
            var b = ToCircle(pm);
            var c = ToCircle(p1);

            double det = 2.0 * (a.X * (b.Y - c.Y) + b.X * (c.Y - a.Y) + c.X * (a.Y - b.Y));
            if (!IsFinite(det) || Math.Abs(det) < 1e-6)
                return false;

            double a2 = a.X * a.X + a.Y * a.Y;
            double b2 = b.X * b.X + b.Y * b.Y;
            double c2 = c.X * c.X + c.Y * c.Y;

            double ox = (a2 * (b.Y - c.Y) + b2 * (c.Y - a.Y) + c2 * (a.Y - b.Y)) / det;
            double oy = (a2 * (c.X - b.X) + b2 * (a.X - c.X) + c2 * (b.X - a.X)) / det;

            double r = Math.Sqrt((a.X - ox) * (a.X - ox) + (a.Y - oy) * (a.Y - oy));
            if (!IsFinite(r) || r < 1e-5)
                return false;

            rx = r;
            ry = r / d;
            if (!IsFinite(ry) || ry < 1e-5)
                return false;

            double ang0 = Math.Atan2(a.Y - oy, a.X - ox);
            double angM = Math.Atan2(b.Y - oy, b.X - ox);
            double ang1 = Math.Atan2(c.Y - oy, c.X - ox);

            double ccwToM = NormalizePositiveAngle(angM - ang0);
            double ccwTo1 = NormalizePositiveAngle(ang1 - ang0);

            double dirSign;
            if (ccwToM < ccwTo1)
            {
                sweepDir = SweepDirection.Clockwise;
                isLargeArc = ccwTo1 > Math.PI;
                dirSign = 1.0;
            }
            else
            {
                sweepDir = SweepDirection.Counterclockwise;
                double otherSweep = 2.0 * Math.PI - ccwTo1;
                isLargeArc = otherSweep > Math.PI;
                dirSign = -1.0;
            }

            Vector FromCircleTangent(double ang)
            {
                double ux = -Math.Sin(ang) * dirSign;
                double uy = (Math.Cos(ang) * dirSign) / d;
                return new Vector(ux * cos + uy * sin, -ux * sin + uy * cos);
            }

            startTangent = FromCircleTangent(ang0);
            endTangent = FromCircleTangent(ang1);
            return IsFiniteVector(startTangent) && IsFiniteVector(endTangent);
        }

        private static double NormalizePositiveAngle(double rad)
        {
            double twoPi = 2.0 * Math.PI;
            rad %= twoPi;
            if (rad < 0)
                rad += twoPi;
            return rad;
        }
    }
}
