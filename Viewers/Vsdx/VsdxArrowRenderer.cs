using System;
using System.Windows;
using System.Windows.Media;
using EddxViewer.Shared;

namespace EddxViewer.Viewers.Vsdx
{
    internal static class VsdxArrowRenderer
    {
        private static readonly double[] SizeFactors = { 0.55, 0.75, 1.0, 1.3, 1.65, 2.05, 2.55 };

        private static double ComputeArrowLengthDip(int sizeCode, double lineWeightInches, double pageScaleFactor, out double lineWeightDip, out double safePageScale)
        {
            safePageScale = (VsdxGeometryBuilder.IsFinite(pageScaleFactor) && pageScaleFactor > 1e-4)
                ? pageScaleFactor
                : 1.0;
            double safeWeightInches = VsdxGeometryBuilder.IsFinite(lineWeightInches) && lineWeightInches > 0
                ? lineWeightInches
                : 0.0020833 * safePageScale;
            lineWeightDip = Math.Max(0.2 * safePageScale, safeWeightInches * VsdxWpfRenderer.DipPerInch);

            int clampedSize = Math.Max(0, Math.Min(SizeFactors.Length - 1, sizeCode));
            double sizeFactor = SizeFactors[clampedSize];
            return Math.Max(
                0.095 * safePageScale * VsdxWpfRenderer.DipPerInch,
                lineWeightDip * 5.2 + 0.055 * safePageScale * VsdxWpfRenderer.DipPerInch) * sizeFactor;
        }

        internal static double GetStrokeTrimDistanceInches(
            int arrowId,
            int sizeCode,
            double lineWeightInches,
            double pageScaleFactor = 1.0)
        {
            if (arrowId <= 0)
                return 0.0;

            double lenDip = ComputeArrowLengthDip(sizeCode, lineWeightInches, pageScaleFactor, out _, out _);
            double lenInches = lenDip / VsdxWpfRenderer.DipPerInch;
            switch (arrowId)
            {
                case 3:
                case 4:
                case 5:
                case 6:
                case 11:
                case 13:
                case 14:
                case 15:
                case 17:
                case 22:
                    return lenInches * 0.55;
                case 10:
                case 20:
                case 39:
                case 40:
                case 41:
                case 42:
                    return lenInches * 0.34;
                case 1:
                case 2:
                case 8:
                case 9:
                case 12:
                case 16:
                case 24:
                case 25:
                case 26:
                case 27:
                case 28:
                case 29:
                    return 0.0;
                default:
                    return lenInches * 0.55;
            }
        }

        /// <summary>
        /// Draws a Visio arrowhead inside the active <see cref="VsdxWpfRenderer.InvDipScaleTransform"/>
        /// DIP coordinate space so thin (&lt; 0.72pt) strokes never inflate to 0.01-inch minimum pens.
        /// </summary>
        internal static void DrawVisioArrow(
            DrawingContext dc,
            Point tipInches,
            Vector dir,
            int arrowId,
            int sizeCode,
            double lineWeightInches,
            Color color,
            double pageScaleFactor = 1.0)
        {
            if (dc == null || arrowId <= 0)
                return;

            if (!VsdxGeometryBuilder.IsFinitePoint(tipInches) ||
                !VsdxGeometryBuilder.IsFinite(dir.X) ||
                !VsdxGeometryBuilder.IsFinite(dir.Y))
            {
                return;
            }

            if (dir.LengthSquared < 1e-10)
                return;

            dir.Normalize();
            if (!VsdxGeometryBuilder.IsFinite(dir.X) || !VsdxGeometryBuilder.IsFinite(dir.Y))
                return;

            Vector perp = new Vector(-dir.Y, dir.X);

            double len = ComputeArrowLengthDip(sizeCode, lineWeightInches, pageScaleFactor, out double lineWeightDip, out _);
            double widthScale = arrowId == 1 || arrowId == 3 ? 0.30 : (arrowId == 16 || arrowId == 7 || arrowId == 18 ? 0.56 : 0.42);
            double halfW = len * widthScale;

            Point tip = new Point(
                tipInches.X * VsdxWpfRenderer.DipPerInch,
                tipInches.Y * VsdxWpfRenderer.DipPerInch);
            if (!VsdxGeometryBuilder.IsFinitePoint(tip))
                return;

            var brush = RenderResourceCache.GetFrozenBrush(color);
            var pen = RenderResourceCache.GetFrozenSolidPen(color, lineWeightDip, PenLineCap.Round, PenLineJoin.Round);

            Point baseCenter = tip - dir * len;
            Point left = baseCenter + perp * halfW;
            Point right = baseCenter - perp * halfW;

            if (!VsdxGeometryBuilder.IsFinitePoint(left) || !VsdxGeometryBuilder.IsFinitePoint(right))
                return;

            // Open chevron (1 narrow, 2 standard, 16 wide)
            if (arrowId == 1 || arrowId == 2 || arrowId == 16)
            {
                DrawOpenChevron(dc, pen, tip, left, right);
                return;
            }

            // Double open chevron
            if (arrowId == 12)
            {
                DrawOpenChevron(dc, pen, tip, left, right);
                double shift = len * 0.65;
                DrawOpenChevron(dc, pen, tip - dir * shift, left - dir * shift, right - dir * shift);
                return;
            }

            // Slash (8) / perpendicular T-bar (9)
            if (arrowId == 8 || arrowId == 9)
            {
                Point barCenter = tip - dir * (arrowId == 8 ? len * 0.38 : Math.Max(lineWeightDip * 0.5, len * 0.08));
                Vector barDir = arrowId == 8 ? (perp * 0.9 - dir * 0.55) : perp;
                Point b1 = barCenter + barDir * (len * 0.45);
                Point b2 = barCenter - barDir * (len * 0.45);
                if (VsdxGeometryBuilder.IsFinitePoint(b1) && VsdxGeometryBuilder.IsFinitePoint(b2))
                    dc.DrawLine(pen, b1, b2);
                return;
            }

            // Filled circle (10) / hollow circle (20)
            if (arrowId == 10 || arrowId == 20)
            {
                double r = len * 0.34;
                Point center = tip - dir * r;
                if (VsdxGeometryBuilder.IsFinitePoint(center) && VsdxGeometryBuilder.IsFinite(r) && r > 0)
                {
                    dc.DrawEllipse(arrowId == 10 ? brush : Brushes.White, pen, center, r, r);
                }
                return;
            }

            // Filled diamond (11) / hollow diamond (22)
            if (arrowId == 11 || arrowId == 22)
            {
                Point back = tip - dir * (len * 1.15);
                Point mid = tip - dir * (len * 0.575);
                Point midLeft = mid + perp * halfW;
                Point midRight = mid - perp * halfW;
                if (!VsdxGeometryBuilder.IsFinitePoint(back) ||
                    !VsdxGeometryBuilder.IsFinitePoint(midLeft) ||
                    !VsdxGeometryBuilder.IsFinitePoint(midRight))
                {
                    return;
                }

                var sg = new StreamGeometry();
                using (var ctx = sg.Open())
                {
                    ctx.BeginFigure(tip, true, true);
                    ctx.LineTo(midLeft, true, true);
                    ctx.LineTo(back, true, true);
                    ctx.LineTo(midRight, true, true);
                }
                sg.Freeze();
                dc.DrawGeometry(arrowId == 11 ? brush : Brushes.White, pen, sg);
                return;
            }

            // Squares: filled (39, 41) / hollow (40, 42)
            if (arrowId == 39 || arrowId == 40 || arrowId == 41 || arrowId == 42)
            {
                double hs = len * 0.34;
                Point c = tip - dir * hs;
                Point p0 = c + dir * hs + perp * hs;
                Point p1 = c + dir * hs - perp * hs;
                Point p2 = c - dir * hs - perp * hs;
                Point p3 = c - dir * hs + perp * hs;
                var sg = new StreamGeometry();
                using (var ctx = sg.Open())
                {
                    ctx.BeginFigure(p0, true, true);
                    ctx.LineTo(p1, true, true);
                    ctx.LineTo(p2, true, true);
                    ctx.LineTo(p3, true, true);
                }
                sg.Freeze();
                bool filled = arrowId == 39 || arrowId == 41;
                dc.DrawGeometry(filled ? brush : Brushes.White, filled ? null : pen, sg);
                return;
            }

            // ERD crow's feet (24..29)
            if (arrowId >= 24 && arrowId <= 29)
            {
                DrawCrowsFootArrow(dc, pen, tip, dir, perp, len, arrowId);
                return;
            }

            // Double filled triangle (14, 15)
            if (arrowId == 14 || arrowId == 15)
            {
                double triLen = len * 0.72;
                double triHalfW = triLen * 0.44;
                DrawFilledTriangle(dc, brush, tip, dir, perp, triLen, triHalfW, notched: false);
                DrawFilledTriangle(dc, brush, tip - dir * (triLen * 0.85), dir, perp, triLen, triHalfW, notched: false);
                return;
            }

            // Hollow triangle (6, 17 - UML generalization)
            if (arrowId == 6 || arrowId == 17)
            {
                var tri = new StreamGeometry();
                using (var ctx = tri.Open())
                {
                    ctx.BeginFigure(tip, true, true);
                    ctx.LineTo(left, true, true);
                    ctx.LineTo(right, true, true);
                }
                tri.Freeze();
                dc.DrawGeometry(Brushes.White, pen, tri);
                return;
            }

            // Default / filled triangles (3, 4, 5, 7, 13, 18, and fallback)
            DrawFilledTriangle(dc, brush, tip, dir, perp, len, halfW, notched: arrowId == 5 || arrowId == 13);
        }

        private static void DrawOpenChevron(DrawingContext dc, Pen pen, Point tip, Point left, Point right)
        {
            var sg = new StreamGeometry();
            using (var ctx = sg.Open())
            {
                ctx.BeginFigure(left, false, false);
                ctx.LineTo(tip, true, true);
                ctx.LineTo(right, true, true);
            }
            sg.Freeze();
            dc.DrawGeometry(null, pen, sg);
        }

        private static void DrawFilledTriangle(
            DrawingContext dc,
            Brush brush,
            Point tip,
            Vector dir,
            Vector perp,
            double len,
            double halfW,
            bool notched)
        {
            Point baseCenter = tip - dir * len;
            Point left = baseCenter + perp * halfW;
            Point right = baseCenter - perp * halfW;
            if (!VsdxGeometryBuilder.IsFinitePoint(left) || !VsdxGeometryBuilder.IsFinitePoint(right))
                return;

            var tri = new StreamGeometry();
            using (var ctx = tri.Open())
            {
                ctx.BeginFigure(tip, true, true);
                ctx.LineTo(left, true, true);
                if (notched)
                {
                    Point notch = tip - dir * (len * 0.72);
                    if (VsdxGeometryBuilder.IsFinitePoint(notch))
                        ctx.LineTo(notch, true, true);
                }
                ctx.LineTo(right, true, true);
            }
            tri.Freeze();
            dc.DrawGeometry(brush, null, tri);
        }

        private static void DrawCrowsFootArrow(
            DrawingContext dc,
            Pen pen,
            Point tip,
            Vector dir,
            Vector perp,
            double len,
            int arrowId)
        {
            double barHalf = len * 0.44;
            Point crowRoot = tip - dir * (len * 0.65);

            // 24: double bar (||), 25: circle + bar (o|), 26: bar (|),
            // 27: bar + crow (|<), 28: circle + crow (o<), 29: crow (<)
            if (arrowId == 24)
            {
                Point b1 = tip - dir * (len * 0.30);
                Point b2 = tip - dir * (len * 0.62);
                dc.DrawLine(pen, b1 + perp * barHalf, b1 - perp * barHalf);
                dc.DrawLine(pen, b2 + perp * barHalf, b2 - perp * barHalf);
            }
            else if (arrowId == 26)
            {
                Point b1 = tip - dir * (len * 0.42);
                dc.DrawLine(pen, b1 + perp * barHalf, b1 - perp * barHalf);
            }
            else if (arrowId == 25)
            {
                Point b1 = tip - dir * (len * 0.28);
                dc.DrawLine(pen, b1 + perp * barHalf, b1 - perp * barHalf);
                double r = len * 0.24;
                dc.DrawEllipse(Brushes.White, pen, tip - dir * (len * 0.72), r, r);
            }
            else
            {
                // Crow foot prongs touching tip
                Point pL = tip + perp * barHalf;
                Point pR = tip - perp * barHalf;
                var sg = new StreamGeometry();
                using (var ctx = sg.Open())
                {
                    ctx.BeginFigure(pL, false, false);
                    ctx.LineTo(crowRoot, true, true);
                    ctx.LineTo(pR, true, true);
                }
                sg.Freeze();
                dc.DrawGeometry(null, pen, sg);

                if (arrowId == 27)
                {
                    dc.DrawLine(pen, crowRoot + perp * barHalf, crowRoot - perp * barHalf);
                }
                else if (arrowId == 28)
                {
                    double r = len * 0.24;
                    dc.DrawEllipse(Brushes.White, pen, crowRoot - dir * r, r, r);
                }
            }
        }
    }
}
