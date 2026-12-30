using System;
using System.Windows;
using System.Windows.Media;
using EddxViewer.Rendering;

namespace EddxViewer.UI
{
    /// <summary>
    /// Ultra-lightweight hardware-accelerated vector DrawingVisual host.
    /// </summary>
    public sealed class VectorDiagramHost : FrameworkElement
    {
        private readonly DrawingVisual _visual = new DrawingVisual();

        private EddxHairlines _hairlines;
        private double _zoom = 1.0;
        private DrawingGroup _original;
        private Brush _paper;

        internal void SetPaper(Brush paper)
        {
            _paper = paper;
            if (_original != null) SetDrawing(_original, Width, Height);
        }

        internal static DrawingGroup WithPaper(DrawingGroup source, Brush paper)
        {
            // Both managed renderers paint the paper first. Share all other
            // children and leave the frozen drawing used by export untouched.
            if (paper == null || source == null || source.Children.Count == 0 ||
                !(source.Children[0] is GeometryDrawing sheet) ||
                !(sheet.Geometry is RectangleGeometry)) return source;

            var display = new DrawingGroup();
            display.Children.Add(new GeometryDrawing(paper, sheet.Pen, sheet.Geometry));
            for (int i = 1; i < source.Children.Count; i++)
                display.Children.Add(source.Children[i]);
            return display;
        }

        internal void SetZoom(double zoom)
        {
            if (_zoom == zoom)
                return;
            _zoom = zoom;
            _hairlines?.SetScale(zoom * VisualTreeHelper.GetDpi(this).DpiScaleX);
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            _hairlines?.SetScale(_zoom * newDpi.DpiScaleX);
        }

        public VectorDiagramHost()
        {
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.Auto);
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            AddVisualChild(_visual);
        }

        public void SetDrawing(DrawingGroup drawing, double width, double height)
        {
            Width = width > 0 && !double.IsNaN(width) && !double.IsInfinity(width) ? width : 0.0;
            Height = height > 0 && !double.IsNaN(height) && !double.IsInfinity(height) ? height : 0.0;

            _original = drawing;
            drawing = EddxHairlines.Prepare(drawing, _zoom * VisualTreeHelper.GetDpi(this).DpiScaleX, out _hairlines);
            using (DrawingContext dc = _visual.RenderOpen())
            {
                if (drawing != null)
                {
                    dc.DrawDrawing(WithPaper(drawing, _paper));
                }
            }

            InvalidateMeasure();
            InvalidateVisual();
        }

        protected override int VisualChildrenCount => 1;

        protected override Visual GetVisualChild(int index)
        {
            if (index != 0)
                throw new ArgumentOutOfRangeException(nameof(index));

            return _visual;
        }
    }
}
