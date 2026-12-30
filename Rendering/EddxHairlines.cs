using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace EddxViewer.Rendering
{
    /// <summary>
    /// One-device-pixel EDDX pens. The page cache is frozen and may be used by
    /// other threads. Keep a separate set of live pens per display or export.
    /// </summary>
    internal sealed class EddxHairlines
    {
        private static readonly DependencyProperty HairlineProperty =
            DependencyProperty.RegisterAttached("Hairline", typeof(bool), typeof(EddxHairlines),
                new PropertyMetadata(false));

        // Never tag a pen in the global pen cache. A normal 1-unit stroke can
        // otherwise become cosmetic on unrelated shapes and even Visio pages.
        private static readonly ConditionalWeakTable<Pen, Pen> Templates = new ConditionalWeakTable<Pen, Pen>();
        private readonly Dictionary<Pen, Pen> _pens = new Dictionary<Pen, Pen>();
        private double _scale;

        internal static Pen Mark(Pen source) => Templates.GetValue(source, static original =>
        {
            var pen = CopyPen(original);
            pen.SetValue(HairlineProperty, true);
            pen.Freeze();
            return pen;
        });

        private static Pen CopyPen(Pen source) => new Pen(source.Brush, source.Thickness)
        {
            StartLineCap = source.StartLineCap,
            EndLineCap = source.EndLineCap,
            DashCap = source.DashCap,
            DashStyle = source.DashStyle,
            LineJoin = source.LineJoin,
            MiterLimit = source.MiterLimit
        };

        private static bool IsHairline(Pen pen) =>
            pen != null && (bool)pen.GetValue(HairlineProperty);

        // Do this during page preparation so normal pages need no UI traversal.
        internal static void MarkPage(DrawingGroup page)
        {
            if (ContainsHairline(page))
                page.SetValue(HairlineProperty, true);
        }

        private static bool ContainsHairline(DrawingGroup group)
        {
            foreach (Drawing child in group.Children)
            {
                if (child is GeometryDrawing geometry && IsHairline(geometry.Pen))
                    return true;
                if (child is DrawingGroup nested && ContainsHairline(nested))
                    return true;
            }
            return false;
        }

        internal static DrawingGroup Prepare(DrawingGroup source, double scale, out EddxHairlines strokes)
        {
            strokes = null;
            if (source == null || !(bool)source.GetValue(HairlineProperty))
                return source;

            strokes = new EddxHairlines();
            DrawingGroup result = strokes.CopyBranches(source);
            strokes.SetScale(scale);
            return result;
        }

        // Only rebuild ancestors of changed geometry. Share frozen paths, text,
        // brushes and images. Keep the original stacking order and clip regions.
        private DrawingGroup CopyBranches(DrawingGroup source)
        {
            DrawingGroup result = null;
            var children = source.Children;
            for (int i = 0; i < children.Count; i++)
            {
                var child = children[i];
                Drawing replacement = child;
                if (child is DrawingGroup group)
                    replacement = CopyBranches(group);
                else if (child is GeometryDrawing geometry && IsHairline(geometry.Pen))
                {
                    if (!_pens.TryGetValue(geometry.Pen, out Pen pen))
                    {
                        pen = CopyPen(geometry.Pen);
                        _pens.Add(geometry.Pen, pen);
                    }
                    replacement = new GeometryDrawing(geometry.Brush, pen, geometry.Geometry);
                }

                if (result == null && !ReferenceEquals(replacement, child))
                {
                    result = new DrawingGroup
                    {
                        Transform = source.Transform,
                        ClipGeometry = source.ClipGeometry,
                        Opacity = source.Opacity,
                        OpacityMask = source.OpacityMask,
                        GuidelineSet = source.GuidelineSet
                    };
                    for (int j = 0; j < i; j++)
                        result.Children.Add(children[j]);
                }
                result?.Children.Add(replacement);
            }
            return result ?? source;
        }

        internal void SetScale(double pixelsPerUnit)
        {
            if (!GeometryHelper.IsFinite(pixelsPerUnit) || pixelsPerUnit <= 0)
                pixelsPerUnit = 1;
            if (_scale == pixelsPerUnit)
                return;

            _scale = pixelsPerUnit;
            double width = 1.0 / pixelsPerUnit;
            foreach (Pen pen in _pens.Values)
                pen.Thickness = width;
        }
    }
}
