using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace EddxViewer.UI
{
    /// <summary>
    /// Scrollbar metrics for a single canvas axis computed from viewport size, scaled page size, and translation.
    /// </summary>
    public readonly struct ViewportScrollAxis
    {
        public bool CanScroll { get; }
        public double Minimum { get; }
        public double Maximum { get; }
        public double ViewportSize { get; }
        public double Value { get; }

        public ViewportScrollAxis(bool canScroll, double minimum, double maximum, double viewportSize, double value)
        {
            CanScroll = canScroll;
            Minimum = minimum;
            Maximum = maximum;
            ViewportSize = viewportSize;
            Value = value;
        }
    }

    /// <summary>
    /// Encapsulates zoom, fit-to-window, and mouse-capture panning state machine for the WPF diagram canvas.
    /// </summary>
    public sealed class DiagramViewportController
    {
        public const double MinZoom = DiagramViewportPolicy.MinZoom;
        public const double MaxZoom = DiagramViewportPolicy.MaxZoom;
        public const double ZoomStepFactor = DiagramViewportPolicy.ZoomStepFactor;

        private const double MaxFitZoom = 2.0;
        private const double FitPadding = 36.0;

        private readonly FrameworkElement _viewportElement;
        private readonly FrameworkElement _pageSurface;
        private readonly ScaleTransform _scaleTransform;
        private readonly TranslateTransform _translateTransform;

        private bool _isPanning;
        private Point _panStartMouse;
        private Point _panStartOffset;

        public event Action ViewportChanged;

        public int ZoomPercent => (int)Math.Round(_scaleTransform.ScaleX * 100.0);

        public bool IsPanning => _isPanning;

        public DiagramViewportController(
            FrameworkElement viewportElement,
            FrameworkElement pageSurface,
            ScaleTransform scaleTransform,
            TranslateTransform translateTransform)
        {
            _viewportElement = viewportElement ?? throw new ArgumentNullException(nameof(viewportElement));
            _pageSurface = pageSurface ?? throw new ArgumentNullException(nameof(pageSurface));
            _scaleTransform = scaleTransform ?? throw new ArgumentNullException(nameof(scaleTransform));
            _translateTransform = translateTransform ?? throw new ArgumentNullException(nameof(translateTransform));
        }

        public void FitToWindow()
        {
            if (_pageSurface.Visibility != Visibility.Visible)
                return;

            double vw = _viewportElement.ActualWidth;
            double vh = _viewportElement.ActualHeight;
            double pw = _pageSurface.Width;
            double ph = _pageSurface.Height;
            if (vw <= 10.0 || vh <= 10.0 || pw <= 0.0 || ph <= 0.0 || double.IsNaN(pw) || double.IsNaN(ph))
                return;

            double scale = Math.Min((vw - FitPadding * 2.0) / pw, (vh - FitPadding * 2.0) / ph);
            scale = Math.Max(MinZoom, Math.Min(MaxFitZoom, scale));

            _scaleTransform.ScaleX = scale;
            _scaleTransform.ScaleY = scale;
            _translateTransform.X = (vw - pw * scale) * 0.5;
            _translateTransform.Y = (vh - ph * scale) * 0.5;
            ViewportChanged?.Invoke();
        }

        internal void Reveal(Rect bounds)
        {
            double width = _viewportElement.ActualWidth, height = _viewportElement.ActualHeight;
            if (bounds.IsEmpty || width <= 0 || height <= 0) return;
            double scale = DiagramViewportPolicy.ClampZoom(Math.Min(
                Math.Max(_scaleTransform.ScaleX, 26 / Math.Max(1, bounds.Height)),
                Math.Min(width * .8 / bounds.Width, height * .7 / bounds.Height)));
            _scaleTransform.ScaleX = _scaleTransform.ScaleY = scale;
            _translateTransform.X = width / 2 - (bounds.X + bounds.Width / 2) * scale;
            _translateTransform.Y = height / 2 - (bounds.Y + bounds.Height / 2) * scale;
            ViewportChanged?.Invoke();
        }

        public void SetZoomAt(double newScale, Point viewportAnchor)
        {
            if (_pageSurface.Visibility != Visibility.Visible)
                return;

            newScale = DiagramViewportPolicy.ClampZoom(newScale);
            double oldScale = _scaleTransform.ScaleX;
            if (oldScale <= 0.0 || Math.Abs(newScale - oldScale) < 1e-6)
                return;

            double worldX = (viewportAnchor.X - _translateTransform.X) / oldScale;
            double worldY = (viewportAnchor.Y - _translateTransform.Y) / oldScale;

            _scaleTransform.ScaleX = newScale;
            _scaleTransform.ScaleY = newScale;
            _translateTransform.X = viewportAnchor.X - worldX * newScale;
            _translateTransform.Y = viewportAnchor.Y - worldY * newScale;
            ViewportChanged?.Invoke();
        }

        public void ZoomBy(double factor)
        {
            if (_pageSurface.Visibility != Visibility.Visible || factor <= 0.0)
                return;

            var center = new Point(_viewportElement.ActualWidth * 0.5, _viewportElement.ActualHeight * 0.5);
            SetZoomAt(_scaleTransform.ScaleX * factor, center);
        }

        public void Reset()
        {
            EndPan();
            _scaleTransform.ScaleX = 1.0;
            _scaleTransform.ScaleY = 1.0;
            _translateTransform.X = 0.0;
            _translateTransform.Y = 0.0;
            ViewportChanged?.Invoke();
        }

        public static ViewportScrollAxis ComputeScrollAxis(
            double viewportLength,
            double scaledContentLength,
            double translateOffset,
            double margin = FitPadding)
        {
            if (viewportLength <= 0.0 ||
                scaledContentLength <= 0.0 ||
                double.IsNaN(viewportLength) ||
                double.IsNaN(scaledContentLength) ||
                double.IsNaN(translateOffset) ||
                double.IsInfinity(viewportLength) ||
                double.IsInfinity(scaledContentLength) ||
                double.IsInfinity(translateOffset))
            {
                return new ViewportScrollAxis(false, 0.0, 0.0, 1.0, 0.0);
            }

            bool fitsAndInside =
                (scaledContentLength + margin * 2.0 <= viewportLength) &&
                (translateOffset >= 0.0) &&
                (translateOffset + scaledContentLength <= viewportLength);
            if (fitsAndInside)
            {
                return new ViewportScrollAxis(false, 0.0, 0.0, viewportLength, 0.0);
            }

            double viewStart = -translateOffset;
            double viewEnd = viewStart + viewportLength;
            double domainMin = Math.Min(-margin, viewStart);
            double domainMax = Math.Max(scaledContentLength + margin, viewEnd);
            double maxScroll = Math.Max(domainMin, domainMax - viewportLength);
            double value = Math.Max(domainMin, Math.Min(maxScroll, viewStart));
            bool canScroll = (maxScroll - domainMin) > 0.5;
            return new ViewportScrollAxis(canScroll, domainMin, maxScroll, viewportLength, value);
        }

        public ViewportScrollAxis GetHorizontalScrollAxis()
        {
            if (_pageSurface.Visibility != Visibility.Visible)
                return new ViewportScrollAxis(false, 0.0, 0.0, 1.0, 0.0);

            return ComputeScrollAxis(
                _viewportElement.ActualWidth,
                _pageSurface.Width * _scaleTransform.ScaleX,
                _translateTransform.X);
        }

        public ViewportScrollAxis GetVerticalScrollAxis()
        {
            if (_pageSurface.Visibility != Visibility.Visible)
                return new ViewportScrollAxis(false, 0.0, 0.0, 1.0, 0.0);

            return ComputeScrollAxis(
                _viewportElement.ActualHeight,
                _pageSurface.Height * _scaleTransform.ScaleY,
                _translateTransform.Y);
        }

        public void SetHorizontalScrollOffset(double scrollValue)
        {
            if (_pageSurface.Visibility != Visibility.Visible || double.IsNaN(scrollValue) || double.IsInfinity(scrollValue))
                return;

            double nextX = -scrollValue;
            if (Math.Abs(_translateTransform.X - nextX) > 1e-4)
            {
                _translateTransform.X = nextX;
                ViewportChanged?.Invoke();
            }
        }

        public void SetVerticalScrollOffset(double scrollValue)
        {
            if (_pageSurface.Visibility != Visibility.Visible || double.IsNaN(scrollValue) || double.IsInfinity(scrollValue))
                return;

            double nextY = -scrollValue;
            if (Math.Abs(_translateTransform.Y - nextY) > 1e-4)
            {
                _translateTransform.Y = nextY;
                ViewportChanged?.Invoke();
            }
        }

        public void HandleMouseWheel(MouseWheelEventArgs e)
        {
            if (e == null || _pageSurface.Visibility != Visibility.Visible)
                return;

            double factor = DiagramViewportPolicy.ComputeWheelFactor(e.Delta);
            if (Math.Abs(factor - 1.0) < 1e-6)
                return;

            Point mousePos = e.GetPosition(_viewportElement);
            SetZoomAt(_scaleTransform.ScaleX * factor, mousePos);
            e.Handled = true;
        }

        public void HandleMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (e == null || _pageSurface.Visibility != Visibility.Visible)
                return;

            if (e.ClickCount == 2)
            {
                EndPan();
                FitToWindow();
                return;
            }

            StartPan(e.GetPosition(_viewportElement));
        }

        public void HandleMouseDown(MouseButtonEventArgs e)
        {
            if (e == null || _pageSurface.Visibility != Visibility.Visible)
                return;

            if (e.ChangedButton == MouseButton.Middle)
            {
                StartPan(e.GetPosition(_viewportElement));
            }
        }

        public void HandleMouseMove(MouseEventArgs e)
        {
            if (!_isPanning || e == null)
                return;

            if (e.LeftButton != MouseButtonState.Pressed && e.MiddleButton != MouseButtonState.Pressed)
            {
                EndPan();
                return;
            }

            Point cur = e.GetPosition(_viewportElement);
            _translateTransform.X = _panStartOffset.X + (cur.X - _panStartMouse.X);
            _translateTransform.Y = _panStartOffset.Y + (cur.Y - _panStartMouse.Y);
            ViewportChanged?.Invoke();
        }

        public void HandleMouseLeftButtonUp()
        {
            EndPan();
        }

        public void HandleMouseUp(MouseButtonEventArgs e)
        {
            if (e != null && e.ChangedButton == MouseButton.Middle)
            {
                EndPan();
            }
        }

        public void HandleLostMouseCapture()
        {
            if (!_isPanning)
                return;

            _isPanning = false;
            _viewportElement.Cursor = Cursors.Arrow;
        }

        private void StartPan(Point pos)
        {
            _isPanning = true;
            _panStartMouse = pos;
            _panStartOffset = new Point(_translateTransform.X, _translateTransform.Y);
            _ = _viewportElement.CaptureMouse();
            _viewportElement.Cursor = Cursors.Hand;
        }

        private void EndPan()
        {
            if (!_isPanning)
                return;

            _isPanning = false;
            if (_viewportElement.IsMouseCaptured)
            {
                _viewportElement.ReleaseMouseCapture();
            }
            _viewportElement.Cursor = Cursors.Arrow;
        }
    }
}
