using System;
using System.Windows;
using System.Windows.Media;
using EddxViewer.Models;

namespace EddxViewer.Rendering
{
    // Stroke and gap lengths are multiples of the effective pen width. Measured
    // using flat-ended lines at widths 1 and 2, independently of Visio styles.
    internal static class EddxStrokeStyle
    {
        private static readonly double[][] Patterns =
        {
            null, null,                                       // 0, 1: solid
            new[] { 11d, 5 },                                 // 2
            new[] { 2d, 5 },                                  // 3
            new[] { 11d, 5, 2.5, 5 },                         // 4
            new[] { 11d, 5, 2.5, 5, 2.5, 5 },                 // 5
            new[] { 11d, 5, 11, 5, 2.5, 5 },                  // 6
            new[] { 25d, 5, 6, 5 },                           // 7
            new[] { 25d, 5, 6, 5, 6, 5 },                     // 8
            new[] { 6d, 4 },                                  // 9
            new[] { 2.5, 2.5 },                               // 10
            new[] { 6d, 2.5, 2.5, 2.5 },                      // 11
            new[] { 6d, 2.5, 2.5, 2.5, 2.5, 2.5 },            // 12
            new[] { 6d, 2.5, 6, 2.5, 2.5, 2.5 },              // 13
            new[] { 12d, 3, 4, 3 },                           // 14
            new[] { 12d, 3, 4, 3, 4, 3 },                     // 15
            new[] { 21d, 10 },                                // 16
            new[] { 2.5, 10 },                                // 17
            new[] { 21d, 10, 2.5, 10 },                       // 18
            new[] { 21d, 10, 2.5, 10, 2.5, 10 },              // 19
            new[] { 21d, 10, 21, 10, 2.5, 10 },               // 20
            new[] { 52d, 10, 10, 10 },                        // 21
            new[] { 52d, 10, 10, 10, 10, 10 },                // 22
            new[] { 3.8, 1.2 }                                // 23
        };

        // Only pattern 23 uses fractions not exactly representable at the
        // observed 1/64-pixel precision of the cosmetic stroker. Its measured
        // pitch is 4.9844 px, not the 5.0 widths used by a geometric pen.
        private static readonly double[] FineHairline = { 243.0 / 64, 76.0 / 64 };

        internal static double[] Pattern(int id, bool cosmetic = false) =>
            cosmetic && id == 23 ? FineHairline : (uint)id < Patterns.Length ? Patterns[id] : null;

        // When a segment ends exactly as a new dash would begin, WPF
        // paints a zero-length cap. Stop inside the final empty gap, leaving
        // all painted dashes, model coordinates and arrow endpoints intact.
        internal static Geometry StrokeGeometry(EddxGeometry path, GeometryHelper.PathBuildResult built, Pen pen)
        {
            if (pen == null || pen.DashCap == PenLineCap.Flat || !(pen.Brush is SolidColorBrush) ||
                pen.DashStyle == null || pen.DashStyle.Dashes.Count == 0 ||
                path.Closed || !built.HasEndpoints || path.Commands.Count != 2 ||
                path.Commands[0].Kind != PathCommandKind.MoveTo || path.Commands[1].Kind != PathCommandKind.LineTo)
                return built.Geometry;

            Vector segment = built.EndPoint - built.StartPoint;
            double length = segment.Length / pen.Thickness;
            if (!GeometryHelper.IsFinite(length) || length <= 1.0)
                return built.Geometry;

            var dashes = pen.DashStyle.Dashes;
            double period = 0;
            foreach (double d in dashes)
                period += d;

            double phase = length % period;
            for (int i = 0; i < dashes.Count; i += 2)
            {
                phase -= dashes[i] + dashes[i + 1];
                if (Math.Abs(phase) < 1e-6 || Math.Abs(phase + period) < 1e-6)
                {
                    var line = new LineGeometry(built.StartPoint, built.EndPoint - segment * (0.25 / length));
                    line.Freeze();
                    return line;
                }
            }

            return built.Geometry;
        }

        // Keep explicit positive solid widths. Rounding them to the pen widths
        // used by the print driver also thins ordinary on-screen vector paths.
        // Patterned pens select whole-width presets. In the calibration chart
        // 0.90 is still cosmetic, 0.94 and 1.66667 use 1, 1.999 and 2.8 use 2.
        internal static double EffectiveWidth(double weight, int patternId)
        {
            if (Pattern(patternId) == null)
                return weight;

            const double firstMeasuredStep = 0.94;
            double whole = Math.Floor(weight);
            return weight >= whole + firstMeasuredStep ? whole + 1.0 : whole;
        }
    }
}
