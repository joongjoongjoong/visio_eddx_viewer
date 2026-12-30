using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using EddxViewer.Models;
using EddxViewer.Shared;

namespace EddxViewer.Rendering
{
    internal static class MarkIconRenderer
    {
        private static readonly Color[] PriorityColors =
        {
            Color.FromRgb(229, 57, 53),   // 1 Red
            Color.FromRgb(251, 140, 0),   // 2 Orange
            Color.FromRgb(245, 180, 0),   // 3 Amber
            Color.FromRgb(67, 160, 71),   // 4 Green
            Color.FromRgb(30, 136, 229),  // 5 Blue
            Color.FromRgb(142, 36, 170),  // 6 Purple
            Color.FromRgb(0, 172, 193),   // 7 Cyan
            Color.FromRgb(109, 76, 65),   // 8 Brown
            Color.FromRgb(84, 110, 122),  // 9 Slate
            Color.FromRgb(117, 117, 117)  // 10 Gray
        };

        private static readonly Color[] FlagColors =
        {
            Color.FromRgb(229, 57, 53),
            Color.FromRgb(251, 140, 0),
            Color.FromRgb(245, 195, 0),
            Color.FromRgb(67, 160, 71),
            Color.FromRgb(30, 136, 229),
            Color.FromRgb(142, 36, 170),
            Color.FromRgb(96, 125, 139)
        };

        private static readonly Color[] StarColors =
        {
            Color.FromRgb(246, 191, 38),
            Color.FromRgb(229, 57, 53),
            Color.FromRgb(251, 140, 0),
            Color.FromRgb(67, 160, 71),
            Color.FromRgb(30, 136, 229),
            Color.FromRgb(142, 36, 170),
            Color.FromRgb(120, 130, 140)
        };

        internal static void Render(DrawingContext dc, EddxShape shape, double pixelsPerDip)
        {
            if (dc == null || shape == null)
                return;

            double w = Math.Abs(TextLayoutHelper.SafeNum(shape.Transform?.Width ?? 18.0, 18.0));
            double h = Math.Abs(TextLayoutHelper.SafeNum(shape.Transform?.Height ?? 18.0, 18.0));
            if (w < 2.0) w = 18.0;
            if (h < 2.0) h = 18.0;
            var rect = new Rect(0, 0, w, h);

            string group = shape.MarkGroupName ?? string.Empty;
            string name = shape.MarkName ?? string.Empty;

            var bmp = ExternalAssetProvider.TryGetEdrawMarkBitmap(group, name);
            if (bmp != null)
            {
                dc.DrawImage(bmp, rect);
                return;
            }

            RenderJob.Warn("대체 기호 — " + name);
            RenderVectorMarkFallback(dc, rect, group, name, TextLayoutHelper.SafePixelsPerDip(pixelsPerDip));
        }

        private static void RenderVectorMarkFallback(DrawingContext dc, Rect rect, string group, string name, double pixelsPerDip)
        {
            string g = (group ?? string.Empty).Trim();
            string n = (name ?? string.Empty).Trim();
            double s = Math.Min(rect.Width, rect.Height);
            double cx = rect.X + rect.Width * 0.5;
            double cy = rect.Y + rect.Height * 0.5;
            double r = s * 0.44;

            if (TryDrawPriorityBadge(dc, g, n, cx, cy, r, s, pixelsPerDip))
                return;
            if (TryDrawProgressBadge(dc, g, n, cx, cy, r, s))
                return;
            if (TryDrawFlagMark(dc, g, n, cx, cy, r, s))
                return;
            if (TryDrawStarMark(dc, g, n, cx, cy, r))
                return;
            if (TryDrawArrowMark(dc, g, n, cx, cy, r))
                return;
            if (TryDrawFaceMark(dc, g, n, cx, cy, r, s))
                return;
            if (TryDrawSymbolMark(dc, n, cx, cy, r, s, pixelsPerDip))
                return;

            DrawGenericLetterBadge(dc, name, cx, cy, r, s, pixelsPerDip);
        }

        private static bool TryDrawPriorityBadge(
            DrawingContext dc,
            string g,
            string n,
            double cx,
            double cy,
            double r,
            double s,
            double pixelsPerDip)
        {
            if (!string.Equals(g, "priority", StringComparison.OrdinalIgnoreCase) &&
                !n.StartsWith("priority", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            int num = ExtractTrailingNumber(n, 1);
            var fillC = PriorityColors[Math.Max(0, Math.Min(PriorityColors.Length - 1, num - 1))];
            dc.DrawEllipse(
                RenderResourceCache.GetFrozenBrush(fillC),
                WpfBrushPenFactory.CreateSolidPen(WpfBrushPenFactory.DarkenColor(fillC, 0.72), Math.Max(0.8, s * 0.05)),
                new Point(cx, cy),
                r,
                r);
            DrawCenteredBadgeGlyph(dc, num.ToString(CultureInfo.InvariantCulture), cx, cy, s * 0.52, Colors.White, pixelsPerDip);
            return true;
        }

        private static bool TryDrawProgressBadge(DrawingContext dc, string g, string n, double cx, double cy, double r, double s)
        {
            bool isProgress =
                string.Equals(g, "progress", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(n, "nostart", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(n, "notstart", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(n, "finished", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(n, "125", StringComparison.Ordinal) ||
                string.Equals(n, "250", StringComparison.Ordinal) ||
                string.Equals(n, "375", StringComparison.Ordinal) ||
                string.Equals(n, "500", StringComparison.Ordinal) ||
                string.Equals(n, "625", StringComparison.Ordinal) ||
                string.Equals(n, "750", StringComparison.Ordinal) ||
                string.Equals(n, "875", StringComparison.Ordinal);

            if (!isProgress)
                return false;

            var ringColor = Color.FromRgb(56, 161, 105);
            if (string.Equals(n, "finished", StringComparison.OrdinalIgnoreCase))
            {
                dc.DrawEllipse(RenderResourceCache.GetFrozenBrush(ringColor), null, new Point(cx, cy), r, r);
                DrawCheckmarkGlyph(dc, cx, cy, r * 0.62, Colors.White, Math.Max(1.3, s * 0.1));
                return true;
            }

            var ringPen = WpfBrushPenFactory.CreateSolidPen(ringColor, Math.Max(1.2, s * 0.09));
            dc.DrawEllipse(Brushes.White, ringPen, new Point(cx, cy), r, r);

            double frac = 0.0;
            if (int.TryParse(n, NumberStyles.Integer, CultureInfo.InvariantCulture, out int perThousand) && perThousand > 0)
                frac = TextLayoutHelper.Clamp(perThousand / 1000.0, 0.0, 1.0);

            if (frac > 0.01)
            {
                double sweepRad = frac * 2.0 * Math.PI;
                double startRad = -Math.PI * 0.5;
                double endRad = startRad + sweepRad;
                double pr = r * 0.88;
                var pie = new StreamGeometry();
                using (var ctx = pie.Open())
                {
                    ctx.BeginFigure(new Point(cx, cy), true, true);
                    ctx.LineTo(new Point(cx + pr * Math.Cos(startRad), cy + pr * Math.Sin(startRad)), true, true);
                    ctx.ArcTo(
                        new Point(cx + pr * Math.Cos(endRad), cy + pr * Math.Sin(endRad)),
                        new Size(pr, pr),
                        0,
                        sweepRad > Math.PI,
                        SweepDirection.Clockwise,
                        true,
                        true);
                }
                pie.Freeze();
                dc.DrawGeometry(RenderResourceCache.GetFrozenBrush(ringColor), null, pie);
            }
            return true;
        }

        private static bool TryDrawFlagMark(DrawingContext dc, string g, string n, double cx, double cy, double r, double s)
        {
            if (!string.Equals(g, "flag", StringComparison.OrdinalIgnoreCase) &&
                !n.StartsWith("flag", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            int idx = ExtractTrailingNumber(n, 1);
            var fc = FlagColors[(Math.Max(1, idx) - 1) % FlagColors.Length];
            double px = cx - r * 0.55;
            dc.DrawLine(
                WpfBrushPenFactory.CreateSolidPen(Color.FromRgb(70, 76, 84), Math.Max(1.2, s * 0.09)),
                new Point(px, cy - r * 0.85),
                new Point(px, cy + r * 0.9));

            var pennant = new StreamGeometry();
            using (var ctx = pennant.Open())
            {
                ctx.BeginFigure(new Point(px, cy - r * 0.82), true, true);
                ctx.LineTo(new Point(cx + r * 0.85, cy - r * 0.42), true, true);
                ctx.LineTo(new Point(px, cy + r * 0.05), true, true);
            }
            pennant.Freeze();
            dc.DrawGeometry(
                RenderResourceCache.GetFrozenBrush(fc),
                WpfBrushPenFactory.CreateSolidPen(WpfBrushPenFactory.DarkenColor(fc, 0.72), 0.7),
                pennant);
            return true;
        }

        private static bool TryDrawStarMark(DrawingContext dc, string g, string n, double cx, double cy, double r)
        {
            if (!string.Equals(g, "star", StringComparison.OrdinalIgnoreCase) &&
                !n.StartsWith("star", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            int idx = ExtractTrailingNumber(n, 1);
            var sc = StarColors[(Math.Max(1, idx) - 1) % StarColors.Length];
            var star = BuildStarGeometry(cx, cy, r, r * 0.44, 5);
            dc.DrawGeometry(
                RenderResourceCache.GetFrozenBrush(sc),
                WpfBrushPenFactory.CreateSolidPen(WpfBrushPenFactory.DarkenColor(sc, 0.72), 0.8),
                star);
            return true;
        }

        private static bool TryDrawArrowMark(DrawingContext dc, string g, string n, double cx, double cy, double r)
        {
            if (!string.Equals(g, "arrow", StringComparison.OrdinalIgnoreCase) &&
                !n.StartsWith("arrow", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            int idx = ExtractTrailingNumber(n, 4);
            double deg;
            switch (idx)
            {
                case 1: deg = -90.0; break;
                case 2: deg = 90.0; break;
                case 3: deg = 180.0; break;
                case 5: deg = -135.0; break;
                case 6: deg = -45.0; break;
                case 7: deg = 45.0; break;
                case 8: deg = 135.0; break;
                default: deg = 0.0; break;
            }

            var ac = Color.FromRgb(30, 136, 229);
            dc.DrawEllipse(RenderResourceCache.GetFrozenBrush(ac), null, new Point(cx, cy), r, r);
            dc.PushTransform(WpfBrushPenFactory.CreateFrozenRotateTransform(deg, cx, cy));
            try
            {
                var ag = new StreamGeometry();
                using (var ctx = ag.Open())
                {
                    double a = r * 0.56;
                    ctx.BeginFigure(new Point(cx - a, cy - a * 0.34), true, true);
                    ctx.LineTo(new Point(cx + a * 0.05, cy - a * 0.34), true, true);
                    ctx.LineTo(new Point(cx + a * 0.05, cy - a * 0.8), true, true);
                    ctx.LineTo(new Point(cx + a, cy), true, true);
                    ctx.LineTo(new Point(cx + a * 0.05, cy + a * 0.8), true, true);
                    ctx.LineTo(new Point(cx + a * 0.05, cy + a * 0.34), true, true);
                    ctx.LineTo(new Point(cx - a, cy + a * 0.34), true, true);
                }
                ag.Freeze();
                dc.DrawGeometry(Brushes.White, null, ag);
            }
            finally
            {
                dc.Pop();
            }
            return true;
        }

        private static bool TryDrawFaceMark(DrawingContext dc, string g, string n, double cx, double cy, double r, double s)
        {
            bool isFace =
                string.Equals(g, "face", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(g, "face2", StringComparison.OrdinalIgnoreCase) ||
                n.StartsWith("face", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(n, "smile", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(n, "happy", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(n, "sad", StringComparison.OrdinalIgnoreCase);

            if (!isFace)
                return false;

            var fc = Color.FromRgb(255, 213, 79);
            var outlinePen = WpfBrushPenFactory.CreateSolidPen(Color.FromRgb(121, 85, 72), Math.Max(0.9, s * 0.06));
            dc.DrawEllipse(RenderResourceCache.GetFrozenBrush(fc), outlinePen, new Point(cx, cy), r, r);

            var eyeBrush = RenderResourceCache.GetFrozenBrush(Color.FromRgb(93, 64, 55));
            dc.DrawEllipse(eyeBrush, null, new Point(cx - r * 0.32, cy - r * 0.2), r * 0.11, r * 0.11);
            dc.DrawEllipse(eyeBrush, null, new Point(cx + r * 0.32, cy - r * 0.2), r * 0.11, r * 0.11);

            var mouth = new StreamGeometry();
            using (var ctx = mouth.Open())
            {
                if (string.Equals(n, "sad", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(n, "fury", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(n, "tears", StringComparison.OrdinalIgnoreCase))
                {
                    ctx.BeginFigure(new Point(cx - r * 0.38, cy + r * 0.42), false, false);
                    ctx.QuadraticBezierTo(new Point(cx, cy + r * 0.12), new Point(cx + r * 0.38, cy + r * 0.42), true, true);
                }
                else if (string.Equals(n, "nofeel", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(n, "hush", StringComparison.OrdinalIgnoreCase))
                {
                    ctx.BeginFigure(new Point(cx - r * 0.35, cy + r * 0.3), false, false);
                    ctx.LineTo(new Point(cx + r * 0.35, cy + r * 0.3), true, true);
                }
                else
                {
                    ctx.BeginFigure(new Point(cx - r * 0.38, cy + r * 0.2), false, false);
                    ctx.QuadraticBezierTo(new Point(cx, cy + r * 0.58), new Point(cx + r * 0.38, cy + r * 0.2), true, true);
                }
            }
            mouth.Freeze();
            dc.DrawGeometry(null, outlinePen, mouth);
            return true;
        }

        private static bool TryDrawSymbolMark(
            DrawingContext dc,
            string n,
            double cx,
            double cy,
            double r,
            double s,
            double pixelsPerDip)
        {
            if (ContainsOrdinalIgnoreCase(n, "correct") ||
                ContainsOrdinalIgnoreCase(n, "approve") ||
                ContainsOrdinalIgnoreCase(n, "check"))
            {
                dc.DrawEllipse(RenderResourceCache.GetFrozenBrush(Color.FromRgb(67, 160, 71)), null, new Point(cx, cy), r, r);
                DrawCheckmarkGlyph(dc, cx, cy, r * 0.62, Colors.White, Math.Max(1.3, s * 0.1));
                return true;
            }

            if (ContainsOrdinalIgnoreCase(n, "error") ||
                ContainsOrdinalIgnoreCase(n, "disapprove") ||
                ContainsOrdinalIgnoreCase(n, "cross") ||
                ContainsOrdinalIgnoreCase(n, "stop"))
            {
                dc.DrawEllipse(RenderResourceCache.GetFrozenBrush(Color.FromRgb(229, 57, 53)), null, new Point(cx, cy), r, r);
                var xp = WpfBrushPenFactory.CreateSolidPen(Colors.White, Math.Max(1.3, s * 0.1));
                double d = r * 0.44;
                dc.DrawLine(xp, new Point(cx - d, cy - d), new Point(cx + d, cy + d));
                dc.DrawLine(xp, new Point(cx + d, cy - d), new Point(cx - d, cy + d));
                return true;
            }

            if (ContainsOrdinalIgnoreCase(n, "attention") ||
                ContainsOrdinalIgnoreCase(n, "alarm") ||
                ContainsOrdinalIgnoreCase(n, "warn"))
            {
                var tri = new StreamGeometry();
                using (var ctx = tri.Open())
                {
                    ctx.BeginFigure(new Point(cx, cy - r * 0.95), true, true);
                    ctx.LineTo(new Point(cx + r * 0.95, cy + r * 0.8), true, true);
                    ctx.LineTo(new Point(cx - r * 0.95, cy + r * 0.8), true, true);
                }
                tri.Freeze();
                dc.DrawGeometry(
                    RenderResourceCache.GetFrozenBrush(Color.FromRgb(251, 188, 5)),
                    WpfBrushPenFactory.CreateSolidPen(Color.FromRgb(180, 120, 0), 0.9),
                    tri);
                DrawCenteredBadgeGlyph(dc, "!", cx, cy + r * 0.14, s * 0.5, Color.FromRgb(50, 35, 0), pixelsPerDip);
                return true;
            }

            if (ContainsOrdinalIgnoreCase(n, "question") || ContainsOrdinalIgnoreCase(n, "query"))
            {
                dc.DrawEllipse(RenderResourceCache.GetFrozenBrush(Color.FromRgb(30, 136, 229)), null, new Point(cx, cy), r, r);
                DrawCenteredBadgeGlyph(dc, "?", cx, cy, s * 0.54, Colors.White, pixelsPerDip);
                return true;
            }

            if (string.Equals(n, "plus", StringComparison.OrdinalIgnoreCase))
            {
                dc.DrawEllipse(RenderResourceCache.GetFrozenBrush(Color.FromRgb(67, 160, 71)), null, new Point(cx, cy), r, r);
                var pp = WpfBrushPenFactory.CreateSolidPen(Colors.White, Math.Max(1.4, s * 0.11));
                dc.DrawLine(pp, new Point(cx - r * 0.5, cy), new Point(cx + r * 0.5, cy));
                dc.DrawLine(pp, new Point(cx, cy - r * 0.5), new Point(cx, cy + r * 0.5));
                return true;
            }

            if (string.Equals(n, "minus", StringComparison.OrdinalIgnoreCase))
            {
                dc.DrawEllipse(RenderResourceCache.GetFrozenBrush(Color.FromRgb(229, 57, 53)), null, new Point(cx, cy), r, r);
                var mp = WpfBrushPenFactory.CreateSolidPen(Colors.White, Math.Max(1.4, s * 0.11));
                dc.DrawLine(mp, new Point(cx - r * 0.5, cy), new Point(cx + r * 0.5, cy));
                return true;
            }

            if (ContainsOrdinalIgnoreCase(n, "dollar") ||
                ContainsOrdinalIgnoreCase(n, "euro") ||
                ContainsOrdinalIgnoreCase(n, "rmb"))
            {
                dc.DrawEllipse(
                    RenderResourceCache.GetFrozenBrush(Color.FromRgb(245, 166, 35)),
                    WpfBrushPenFactory.CreateSolidPen(Color.FromRgb(185, 118, 10), 0.9),
                    new Point(cx, cy),
                    r,
                    r);
                string sym = ContainsOrdinalIgnoreCase(n, "euro") ? "€" : (ContainsOrdinalIgnoreCase(n, "rmb") ? "¥" : "$");
                DrawCenteredBadgeGlyph(dc, sym, cx, cy, s * 0.54, Colors.White, pixelsPerDip);
                return true;
            }

            if (ContainsOrdinalIgnoreCase(n, "home") || ContainsOrdinalIgnoreCase(n, "house"))
            {
                var hg = new StreamGeometry();
                using (var ctx = hg.Open())
                {
                    ctx.BeginFigure(new Point(cx, cy - r * 0.85), true, true);
                    ctx.LineTo(new Point(cx + r * 0.88, cy - r * 0.05), true, true);
                    ctx.LineTo(new Point(cx + r * 0.62, cy - r * 0.05), true, true);
                    ctx.LineTo(new Point(cx + r * 0.62, cy + r * 0.82), true, true);
                    ctx.LineTo(new Point(cx - r * 0.62, cy + r * 0.82), true, true);
                    ctx.LineTo(new Point(cx - r * 0.62, cy - r * 0.05), true, true);
                    ctx.LineTo(new Point(cx - r * 0.88, cy - r * 0.05), true, true);
                }
                hg.Freeze();
                dc.DrawGeometry(
                    RenderResourceCache.GetFrozenBrush(Color.FromRgb(63, 130, 210)),
                    WpfBrushPenFactory.CreateSolidPen(Color.FromRgb(38, 86, 148), 0.8),
                    hg);
                return true;
            }

            if (ContainsOrdinalIgnoreCase(n, "love") || ContainsOrdinalIgnoreCase(n, "heart"))
            {
                var hrt = new StreamGeometry();
                using (var ctx = hrt.Open())
                {
                    ctx.BeginFigure(new Point(cx, cy + r * 0.82), true, true);
                    ctx.BezierTo(
                        new Point(cx - r * 1.15, cy + r * 0.1),
                        new Point(cx - r * 0.9, cy - r * 0.95),
                        new Point(cx, cy - r * 0.32),
                        true,
                        true);
                    ctx.BezierTo(
                        new Point(cx + r * 0.9, cy - r * 0.95),
                        new Point(cx + r * 1.15, cy + r * 0.1),
                        new Point(cx, cy + r * 0.82),
                        true,
                        true);
                }
                hrt.Freeze();
                dc.DrawGeometry(RenderResourceCache.GetFrozenBrush(Color.FromRgb(229, 57, 53)), null, hrt);
                return true;
            }

            return false;
        }

        private static void DrawGenericLetterBadge(
            DrawingContext dc,
            string name,
            double cx,
            double cy,
            double r,
            double s,
            double pixelsPerDip)
        {
            var badgeBg = Color.FromRgb(66, 133, 244);
            dc.DrawRoundedRectangle(
                RenderResourceCache.GetFrozenBrush(badgeBg),
                WpfBrushPenFactory.CreateSolidPen(WpfBrushPenFactory.DarkenColor(badgeBg, 0.72), 0.8),
                new Rect(cx - r, cy - r, r * 2, r * 2),
                r * 0.4,
                r * 0.4);
            string glyph = string.IsNullOrWhiteSpace(name) ? "★" : name.Trim().Substring(0, 1).ToUpperInvariant();
            DrawCenteredBadgeGlyph(dc, glyph, cx, cy, s * 0.48, Colors.White, pixelsPerDip);
        }

        private static bool ContainsOrdinalIgnoreCase(string source, string token)
        {
            return !string.IsNullOrEmpty(source) &&
                   source.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static int ExtractTrailingNumber(string s, int fallback)
        {
            if (string.IsNullOrEmpty(s))
                return fallback;
            int end = s.Length - 1;
            while (end >= 0 && !char.IsDigit(s[end]))
                end--;
            if (end < 0)
                return fallback;
            int start = end;
            while (start > 0 && char.IsDigit(s[start - 1]))
                start--;
            return int.TryParse(s.Substring(start, end - start + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int val)
                ? val
                : fallback;
        }

        private static StreamGeometry BuildStarGeometry(double cx, double cy, double outerR, double innerR, int points)
        {
            var sg = new StreamGeometry();
            using (var ctx = sg.Open())
            {
                for (int i = 0; i < points * 2; i++)
                {
                    double rad = (-90.0 + i * 180.0 / points) * Math.PI / 180.0;
                    double radLen = (i % 2 == 0) ? outerR : innerR;
                    var pt = new Point(cx + radLen * Math.Cos(rad), cy + radLen * Math.Sin(rad));
                    if (i == 0)
                        ctx.BeginFigure(pt, true, true);
                    else
                        ctx.LineTo(pt, true, true);
                }
            }
            sg.Freeze();
            return sg;
        }

        private static void DrawCheckmarkGlyph(DrawingContext dc, double cx, double cy, double rad, Color color, double thickness)
        {
            var p = WpfBrushPenFactory.CreateSolidPen(color, thickness, PenLineCap.Round, PenLineJoin.Round);
            var sg = new StreamGeometry();
            using (var ctx = sg.Open())
            {
                ctx.BeginFigure(new Point(cx - rad * 0.65, cy + rad * 0.05), false, false);
                ctx.LineTo(new Point(cx - rad * 0.15, cy + rad * 0.55), true, true);
                ctx.LineTo(new Point(cx + rad * 0.72, cy - rad * 0.52), true, true);
            }
            sg.Freeze();
            dc.DrawGeometry(null, p, sg);
        }

        private static void DrawCenteredBadgeGlyph(
            DrawingContext dc,
            string text,
            double cx,
            double cy,
            double fontSize,
            Color color,
            double pixelsPerDip)
        {
            double safeFontSize = Math.Max(6.0, TextLayoutHelper.SafePositiveFontSize(fontSize, 8.0));
            var tf = RenderResourceCache.GetTypeface("Segoe UI", FontStyles.Normal, FontWeights.Bold);
            var ft = new FormattedText(
                text ?? string.Empty,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                tf,
                safeFontSize,
                RenderResourceCache.GetFrozenBrush(color),
                pixelsPerDip);
            dc.DrawText(ft, new Point(cx - ft.Width * 0.5, cy - ft.Height * 0.5));
        }
    }
}
