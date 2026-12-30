using System;
using System.Windows;
using System.Windows.Media;
using EddxViewer.Shared;

namespace EddxViewer.Rendering
{
    internal static class ArrowRenderer
    {
        private enum ArrowFamily : byte
        {
            FilledTriangle = 0,
            OpenV = 1,
            DoubleOpenV = 2,
            Circle = 3,
            Square = 4,
            HollowTriangle = 5,
            HalfArrow = 6,
            Diamond = 7,
            ErComposite = 8
        }

        private enum CrowsFootStyle : byte
        {
            None = 0,
            Forward = 1,
            ReverseNoCenter = 2,
            TipToBaseWithBar = 3
        }

        private readonly struct ArrowDescriptor
        {
            public ArrowDescriptor(
                ArrowFamily family,
                double widthScale = 1.0,
                double radiusOrNotch = 0.0,
                bool hollow = false,
                bool hasBaseBar = false,
                CrowsFootStyle crowsFoot = CrowsFootStyle.None,
                double bar1Offset = -1.0,
                double bar2Offset = -1.0,
                double circleOffset = -1.0,
                double erBarScale = 1.05,
                double erCircleScale = 0.26)
            {
                Family = family;
                WidthScale = widthScale;
                RadiusOrNotch = radiusOrNotch;
                Hollow = hollow;
                HasBaseBar = hasBaseBar;
                CrowsFoot = crowsFoot;
                Bar1Offset = bar1Offset;
                Bar2Offset = bar2Offset;
                CircleOffset = circleOffset;
                ErBarScale = erBarScale;
                ErCircleScale = erCircleScale;
            }

            public ArrowFamily Family { get; }
            public double WidthScale { get; }
            public double RadiusOrNotch { get; }
            public bool Hollow { get; }
            public bool HasBaseBar { get; }
            public CrowsFootStyle CrowsFoot { get; }
            public double Bar1Offset { get; }
            public double Bar2Offset { get; }
            public double CircleOffset { get; }
            public double ErBarScale { get; }
            public double ErCircleScale { get; }
        }

        private static readonly ArrowDescriptor DefaultArrowDescriptor =
            new ArrowDescriptor(ArrowFamily.FilledTriangle, widthScale: 1.0);

        // Declarative descriptor table for EdrawMax / Visio arrow IDs 1..36
        private static readonly ArrowDescriptor[] ArrowTable =
        {
            DefaultArrowDescriptor,                                                                                          // 0 (unused)
            new ArrowDescriptor(ArrowFamily.OpenV, widthScale: 1.0),                                                         // 1: Open V
            new ArrowDescriptor(ArrowFamily.OpenV, widthScale: 1.15),                                                        // 2: Wide open V
            new ArrowDescriptor(ArrowFamily.FilledTriangle, widthScale: 1.08),                                               // 3: Wide filled triangle
            new ArrowDescriptor(ArrowFamily.FilledTriangle, widthScale: 1.0),                                                // 4: Standard filled triangle
            new ArrowDescriptor(ArrowFamily.FilledTriangle, widthScale: 1.0, radiusOrNotch: 0.72),                           // 5: Stealth notched pointer
            new ArrowDescriptor(ArrowFamily.DoubleOpenV),                                                                    // 6: Double barbed open V
            new ArrowDescriptor(ArrowFamily.OpenV, widthScale: 0.72),                                                        // 7: Acute open V
            new ArrowDescriptor(ArrowFamily.Circle, radiusOrNotch: 0.34, hollow: false),                                     // 8: Filled circle
            new ArrowDescriptor(ArrowFamily.Circle, radiusOrNotch: 0.26, hollow: false),                                     // 9: Small dot
            new ArrowDescriptor(ArrowFamily.Circle, radiusOrNotch: 0.34, hollow: true),                                      // 10: Hollow circle
            new ArrowDescriptor(ArrowFamily.Square, radiusOrNotch: 0.32, hollow: false),                                     // 11: Filled square
            new ArrowDescriptor(ArrowFamily.Square, radiusOrNotch: 0.32, hollow: true),                                      // 12: Hollow square
            new ArrowDescriptor(ArrowFamily.OpenV, widthScale: 1.0, hasBaseBar: true),                                       // 13: Open V + crossbar
            new ArrowDescriptor(ArrowFamily.HollowTriangle, widthScale: 1.0),                                                // 14: Hollow UML triangle
            new ArrowDescriptor(ArrowFamily.HollowTriangle, widthScale: 1.2),                                                // 15: Wide hollow UML triangle
            new ArrowDescriptor(ArrowFamily.FilledTriangle, widthScale: 0.32 / 0.42),                                        // 16: Acute filled pointer
            new ArrowDescriptor(ArrowFamily.HollowTriangle, widthScale: 1.0, radiusOrNotch: 0.74),                           // 17: Hollow stealth arrow
            new ArrowDescriptor(ArrowFamily.HalfArrow),                                                                      // 18: Single-wing half arrow
            new ArrowDescriptor(ArrowFamily.Diamond, hollow: false),                                                         // 19: Filled diamond
            new ArrowDescriptor(ArrowFamily.Diamond, hollow: true),                                                          // 20: Hollow diamond
            new ArrowDescriptor(ArrowFamily.ErComposite, bar1Offset: 0.35, erBarScale: 1.1, erCircleScale: 0.28),            // 21: Single bar inset
            new ArrowDescriptor(ArrowFamily.ErComposite, bar1Offset: 0.25, bar2Offset: 0.58, erBarScale: 1.1),               // 22: Double bar
            new ArrowDescriptor(ArrowFamily.ErComposite, bar1Offset: 0.0, erBarScale: 1.1),                                  // 23: Tee at tip
            new ArrowDescriptor(ArrowFamily.ErComposite, bar1Offset: 0.25, circleOffset: 0.78, erBarScale: 1.1, erCircleScale: 0.28), // 24: Bar + hollow circle
            new ArrowDescriptor(ArrowFamily.ErComposite, bar1Offset: 0.85, circleOffset: 0.32, erBarScale: 1.1, erCircleScale: 0.28), // 25: Hollow circle + bar
            new ArrowDescriptor(ArrowFamily.ErComposite, crowsFoot: CrowsFootStyle.Forward),                                 // 26: Many (crow's foot)
            new ArrowDescriptor(ArrowFamily.ErComposite, crowsFoot: CrowsFootStyle.Forward, bar1Offset: 0.85),               // 27: One or many (|>)
            new ArrowDescriptor(ArrowFamily.ErComposite, crowsFoot: CrowsFootStyle.Forward, circleOffset: 0.85 + 0.26 * 1.15), // 28: Zero or many (O>)
            new ArrowDescriptor(ArrowFamily.ErComposite, bar1Offset: 0.35, circleOffset: 0.82),                              // 29: Zero or one (O|)
            new ArrowDescriptor(ArrowFamily.ErComposite, bar1Offset: 0.30, bar2Offset: 0.65),                                // 30: One and only one (||)
            new ArrowDescriptor(ArrowFamily.ErComposite, bar1Offset: 0.45),                                                  // 31: One (|)
            new ArrowDescriptor(ArrowFamily.ErComposite, crowsFoot: CrowsFootStyle.ReverseNoCenter),                         // 32: Reverse crow's foot
            new ArrowDescriptor(ArrowFamily.ErComposite, bar1Offset: 0.25, bar2Offset: 0.52, circleOffset: 0.95),            // 33: Zero or only one (O||)
            new ArrowDescriptor(ArrowFamily.ErComposite, crowsFoot: CrowsFootStyle.Forward, bar1Offset: 0.85, bar2Offset: 0.85 + 0.28), // 34: Double bar + crow's foot
            new ArrowDescriptor(ArrowFamily.ErComposite, crowsFoot: CrowsFootStyle.TipToBaseWithBar),                        // 35: Perpendicular tick + V
            new ArrowDescriptor(ArrowFamily.ErComposite, crowsFoot: CrowsFootStyle.Forward, bar1Offset: 0.85, circleOffset: 0.85 + 0.26 * 1.45) // 36: Zero, one or many (O|>)
        };

        internal static void DrawArrow(
            DrawingContext dc,
            Point tip,
            Vector dir,
            int arrowId,
            int sizeCode,
            double lineWeight,
            Color color)
        {
            if (dc == null || arrowId <= 0 || !GeometryHelper.IsFinitePoint(tip) || !GeometryHelper.IsFiniteVector(dir) || dir.LengthSquared < 1e-8)
                return;

            dir.Normalize();
            Vector perp = new Vector(-dir.Y, dir.X);

            double safeWeight = Math.Max(0.0, TextLayoutHelper.SafeNum(lineWeight, 1.0));
            double scale = Math.Max(0.7, (sizeCode <= 0 ? 3 : sizeCode) * 0.25 + 0.35);
            double len = Math.Max(7.0, safeWeight * 3.5 + 4.5) * scale;
            double halfW = len * 0.42;

            var brush = RenderResourceCache.GetFrozenBrush(color);
            var pen = RenderResourceCache.GetFrozenSolidPen(color, Math.Max(1.0, safeWeight), PenLineCap.Round, PenLineJoin.Miter);
            Point baseCenter = tip - dir * len;

            ArrowDescriptor desc = arrowId < ArrowTable.Length ? ArrowTable[arrowId] : DefaultArrowDescriptor;
            switch (desc.Family)
            {
                case ArrowFamily.OpenV:
                    DrawOpenV(dc, tip, baseCenter, perp, halfW, pen, desc);
                    break;
                case ArrowFamily.DoubleOpenV:
                    DrawDoubleOpenV(dc, tip, baseCenter, dir, perp, len, halfW, pen);
                    break;
                case ArrowFamily.Circle:
                    DrawCircle(dc, tip, dir, len * desc.RadiusOrNotch, desc.Hollow ? Brushes.White : brush, pen);
                    break;
                case ArrowFamily.Square:
                    DrawSquare(dc, tip, dir, perp, len * desc.RadiusOrNotch, desc.Hollow ? Brushes.White : brush, pen);
                    break;
                case ArrowFamily.HollowTriangle:
                    DrawHollowTriangle(dc, tip, baseCenter, dir, perp, len, halfW, pen, desc);
                    break;
                case ArrowFamily.HalfArrow:
                    DrawHalfArrow(dc, tip, baseCenter, perp, halfW, brush);
                    break;
                case ArrowFamily.Diamond:
                    DrawDiamond(dc, tip, dir, perp, len, halfW, desc.Hollow ? Brushes.White : brush, pen);
                    break;
                case ArrowFamily.ErComposite:
                    DrawErComposite(dc, tip, baseCenter, dir, perp, len, halfW, pen, desc);
                    break;
                default:
                    DrawFilledTriangle(dc, tip, baseCenter, dir, perp, len, halfW, safeWeight, brush, desc);
                    break;
            }
        }

        private static void DrawOpenV(
            DrawingContext dc,
            Point tip,
            Point baseCenter,
            Vector perp,
            double halfW,
            Pen pen,
            ArrowDescriptor desc)
        {
            double vHalfW = halfW * desc.WidthScale;
            var sg = new StreamGeometry();
            using (var ctx = sg.Open())
            {
                ctx.BeginFigure(baseCenter + perp * vHalfW, false, false);
                ctx.LineTo(tip, true, true);
                ctx.LineTo(baseCenter - perp * vHalfW, true, true);
            }
            sg.Freeze();
            dc.DrawGeometry(null, pen, sg);

            if (desc.HasBaseBar)
                dc.DrawLine(pen, baseCenter + perp * (halfW * 1.05), baseCenter - perp * (halfW * 1.05));
        }

        private static void DrawDoubleOpenV(
            DrawingContext dc,
            Point tip,
            Point baseCenter,
            Vector dir,
            Vector perp,
            double len,
            double halfW,
            Pen pen)
        {
            Point tip2 = tip - dir * (len * 0.46);
            Point base2 = tip2 - dir * (len * 0.85);
            var sg = new StreamGeometry();
            using (var ctx = sg.Open())
            {
                ctx.BeginFigure(baseCenter + perp * halfW, false, false);
                ctx.LineTo(tip, true, true);
                ctx.LineTo(baseCenter - perp * halfW, true, true);
                ctx.BeginFigure(base2 + perp * halfW, false, false);
                ctx.LineTo(tip2, true, true);
                ctx.LineTo(base2 - perp * halfW, true, true);
            }
            sg.Freeze();
            dc.DrawGeometry(null, pen, sg);
        }

        private static void DrawCircle(DrawingContext dc, Point tip, Vector dir, double r, Brush fill, Pen pen)
        {
            dc.DrawEllipse(fill, pen, tip - dir * r, r, r);
        }

        private static void DrawSquare(DrawingContext dc, Point tip, Vector dir, Vector perp, double r, Brush fill, Pen pen)
        {
            Point c = tip - dir * r;
            var sq = new StreamGeometry();
            using (var ctx = sq.Open())
            {
                ctx.BeginFigure(c + dir * r + perp * r, true, true);
                ctx.LineTo(c - dir * r + perp * r, true, true);
                ctx.LineTo(c - dir * r - perp * r, true, true);
                ctx.LineTo(c + dir * r - perp * r, true, true);
            }
            sq.Freeze();
            dc.DrawGeometry(fill, pen, sq);
        }

        private static void DrawHollowTriangle(
            DrawingContext dc,
            Point tip,
            Point baseCenter,
            Vector dir,
            Vector perp,
            double len,
            double halfW,
            Pen pen,
            ArrowDescriptor desc)
        {
            double hHalfW = halfW * desc.WidthScale;
            var hTri = new StreamGeometry();
            using (var ctx = hTri.Open())
            {
                ctx.BeginFigure(tip, true, true);
                ctx.LineTo(baseCenter + perp * hHalfW, true, true);
                if (desc.RadiusOrNotch > 0.01)
                    ctx.LineTo(tip - dir * (len * desc.RadiusOrNotch), true, true);
                ctx.LineTo(baseCenter - perp * hHalfW, true, true);
            }
            hTri.Freeze();
            dc.DrawGeometry(Brushes.White, pen, hTri);
        }

        private static void DrawHalfArrow(DrawingContext dc, Point tip, Point baseCenter, Vector perp, double halfW, Brush brush)
        {
            var half = new StreamGeometry();
            using (var ctx = half.Open())
            {
                ctx.BeginFigure(tip, true, true);
                ctx.LineTo(baseCenter + perp * (halfW * 1.25), true, true);
                ctx.LineTo(baseCenter, true, true);
            }
            half.Freeze();
            dc.DrawGeometry(brush, null, half);
        }

        private static void DrawDiamond(
            DrawingContext dc,
            Point tip,
            Vector dir,
            Vector perp,
            double len,
            double halfW,
            Brush fill,
            Pen pen)
        {
            Point back = tip - dir * (len * 1.15);
            Point mid = tip - dir * (len * 0.575);
            var sg = new StreamGeometry();
            using (var ctx = sg.Open())
            {
                ctx.BeginFigure(tip, true, true);
                ctx.LineTo(mid + perp * halfW, true, true);
                ctx.LineTo(back, true, true);
                ctx.LineTo(mid - perp * halfW, true, true);
            }
            sg.Freeze();
            dc.DrawGeometry(fill, pen, sg);
        }

        private static void DrawErComposite(
            DrawingContext dc,
            Point tip,
            Point baseCenter,
            Vector dir,
            Vector perp,
            double len,
            double halfW,
            Pen pen,
            ArrowDescriptor desc)
        {
            double crowLen = len * 0.85;
            double crowHalfW = halfW * 1.05;
            Point crowBack = tip - dir * crowLen;
            double barH = halfW * desc.ErBarScale;
            double circR = len * desc.ErCircleScale;

            switch (desc.CrowsFoot)
            {
                case CrowsFootStyle.Forward:
                    dc.DrawLine(pen, crowBack, tip + perp * crowHalfW);
                    dc.DrawLine(pen, crowBack, tip);
                    dc.DrawLine(pen, crowBack, tip - perp * crowHalfW);
                    break;

                case CrowsFootStyle.ReverseNoCenter:
                    dc.DrawLine(pen, tip, crowBack + perp * crowHalfW);
                    dc.DrawLine(pen, tip, crowBack - perp * crowHalfW);
                    break;

                case CrowsFootStyle.TipToBaseWithBar:
                    dc.DrawLine(pen, baseCenter + perp * halfW, baseCenter - perp * halfW);
                    dc.DrawLine(pen, tip, baseCenter + perp * halfW);
                    dc.DrawLine(pen, tip, baseCenter - perp * halfW);
                    break;
            }

            if (desc.Bar1Offset >= 0.0)
            {
                Point p1 = tip - dir * (len * desc.Bar1Offset);
                dc.DrawLine(pen, p1 + perp * barH, p1 - perp * barH);
            }

            if (desc.Bar2Offset >= 0.0)
            {
                Point p2 = tip - dir * (len * desc.Bar2Offset);
                dc.DrawLine(pen, p2 + perp * barH, p2 - perp * barH);
            }

            if (desc.CircleOffset >= 0.0)
            {
                dc.DrawEllipse(Brushes.White, pen, tip - dir * (len * desc.CircleOffset), circR, circR);
            }
        }

        private static void DrawFilledTriangle(
            DrawingContext dc,
            Point tip,
            Point baseCenter,
            Vector dir,
            Vector perp,
            double len,
            double halfW,
            double lineWeight,
            Brush brush,
            ArrowDescriptor desc)
        {
            double triHalfW = halfW * desc.WidthScale;
            Point sharpTip = tip + dir * (lineWeight * 0.35);

            var tri = new StreamGeometry();
            using (var ctx = tri.Open())
            {
                ctx.BeginFigure(sharpTip, true, true);
                ctx.LineTo(baseCenter + perp * triHalfW, true, true);
                if (desc.RadiusOrNotch > 0.01)
                    ctx.LineTo(tip - dir * (len * desc.RadiusOrNotch), true, true);
                ctx.LineTo(baseCenter - perp * triHalfW, true, true);
            }
            tri.Freeze();
            dc.DrawGeometry(brush, null, tri);
        }
    }
}
