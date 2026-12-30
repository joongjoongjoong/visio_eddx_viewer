using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EddxViewer.Shared;

namespace EddxViewer.UI
{
    /// <summary>
    /// Decorator rendering a constant-angle inverted trapezoid sheet tab matching classic Visio Viewer styling.
    /// </summary>
    public sealed class TrapezoidTabChrome : Decorator
    {
        public static readonly DependencyProperty IsSelectedProperty =
            DependencyProperty.RegisterAttached(
                "IsSelected",
                typeof(bool),
                typeof(TrapezoidTabChrome),
                new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty BackgroundProperty =
            DependencyProperty.Register(
                nameof(Background),
                typeof(Brush),
                typeof(TrapezoidTabChrome),
                new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty BorderBrushProperty =
            DependencyProperty.Register(
                nameof(BorderBrush),
                typeof(Brush),
                typeof(TrapezoidTabChrome),
                new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty SlantWidthProperty =
            DependencyProperty.Register(
                nameof(SlantWidth),
                typeof(double),
                typeof(TrapezoidTabChrome),
                new FrameworkPropertyMetadata(7.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty PaddingProperty =
            DependencyProperty.Register(
                nameof(Padding),
                typeof(Thickness),
                typeof(TrapezoidTabChrome),
                new FrameworkPropertyMetadata(default(Thickness), FrameworkPropertyMetadataOptions.AffectsMeasure));

        public static bool GetIsSelected(DependencyObject element)
        {
            if (element == null)
                throw new ArgumentNullException(nameof(element));

            return (bool)element.GetValue(IsSelectedProperty);
        }

        public static void SetIsSelected(DependencyObject element, bool value)
        {
            if (element == null)
                throw new ArgumentNullException(nameof(element));

            element.SetValue(IsSelectedProperty, value);
        }

        public Brush Background
        {
            get => (Brush)GetValue(BackgroundProperty);
            set => SetValue(BackgroundProperty, value);
        }

        public Brush BorderBrush
        {
            get => (Brush)GetValue(BorderBrushProperty);
            set => SetValue(BorderBrushProperty, value);
        }

        public double SlantWidth
        {
            get => (double)GetValue(SlantWidthProperty);
            set => SetValue(SlantWidthProperty, value);
        }

        public Thickness Padding
        {
            get => (Thickness)GetValue(PaddingProperty);
            set => SetValue(PaddingProperty, value);
        }

        protected override Size MeasureOverride(Size constraint)
        {
            Thickness pad = Padding;
            double padW = Math.Max(0.0, pad.Left + pad.Right);
            double padH = Math.Max(0.0, pad.Top + pad.Bottom);

            UIElement child = Child;
            if (child == null)
            {
                return new Size(padW, padH);
            }

            var innerConstraint = new Size(
                double.IsInfinity(constraint.Width) ? double.PositiveInfinity : Math.Max(0.0, constraint.Width - padW),
                double.IsInfinity(constraint.Height) ? double.PositiveInfinity : Math.Max(0.0, constraint.Height - padH));

            child.Measure(innerConstraint);
            Size desired = child.DesiredSize;
            return new Size(desired.Width + padW, desired.Height + padH);
        }

        protected override Size ArrangeOverride(Size arrangeSize)
        {
            UIElement child = Child;
            if (child != null)
            {
                Thickness pad = Padding;
                double w = Math.Max(0.0, arrangeSize.Width - pad.Left - pad.Right);
                double h = Math.Max(0.0, arrangeSize.Height - pad.Top - pad.Bottom);
                child.Arrange(new Rect(pad.Left, pad.Top, w, h));
            }

            return arrangeSize;
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (dc == null)
                return;

            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 2.0 || h <= 2.0)
                return;

            bool isSelected = GetIsSelected(this);
            double s = Math.Min(Math.Max(0.0, SlantWidth), w * 0.25);
            double topY = isSelected ? 0.0 : 1.0;
            double bottomY = Math.Max(topY, h - 0.5);

            Brush bg = Background;
            if (bg != null)
            {
                var fillGeom = new StreamGeometry();
                using (StreamGeometryContext ctx = fillGeom.Open())
                {
                    ctx.BeginFigure(new Point(0.0, topY), isFilled: true, isClosed: true);
                    ctx.LineTo(new Point(s, bottomY), isStroked: false, isSmoothJoin: false);
                    ctx.LineTo(new Point(w - s, bottomY), isStroked: false, isSmoothJoin: false);
                    ctx.LineTo(new Point(w, topY), isStroked: false, isSmoothJoin: false);
                }
                fillGeom.Freeze();
                dc.DrawGeometry(bg, null, fillGeom);
            }

            Brush borderBrush = BorderBrush;
            if (borderBrush != null)
            {
                Pen pen;
                if (borderBrush is SolidColorBrush scb)
                {
                    pen = RenderResourceCache.GetFrozenSolidPen(scb.Color, 1.0);
                }
                else
                {
                    pen = new Pen(borderBrush, 1.0);
                    pen.Freeze();
                }

                var strokeGeom = new StreamGeometry();
                using (StreamGeometryContext ctx = strokeGeom.Open())
                {
                    ctx.BeginFigure(new Point(0.5, topY), isFilled: false, isClosed: false);
                    ctx.LineTo(new Point(s, bottomY), isStroked: true, isSmoothJoin: false);
                    ctx.LineTo(new Point(w - s, bottomY), isStroked: true, isSmoothJoin: false);
                    ctx.LineTo(new Point(w - 0.5, topY), isStroked: true, isSmoothJoin: false);
                }
                strokeGeom.Freeze();
                dc.DrawGeometry(null, pen, strokeGeom);
            }
        }
    }
}
