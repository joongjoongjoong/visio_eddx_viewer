using System;

namespace EddxViewer.UI
{
    /// <summary>
    /// Shared zoom bounds, wheel step factor, and Win32 coordinate unpacking helpers
    /// keeping managed WPF (EDDX / VSDX fallback) and Native MS Visio ActiveX interactions identical.
    /// </summary>
    public static class DiagramViewportPolicy
    {
        public const double MinZoom = 0.08;
        public const double MaxZoom = 12.0;
        public const double ZoomStepFactor = 1.15;

        public static double ClampZoom(double zoom)
        {
            if (double.IsNaN(zoom) || double.IsInfinity(zoom) || zoom <= 0.0)
                return 1.0;

            return Math.Max(MinZoom, Math.Min(MaxZoom, zoom));
        }

        public static double ComputeWheelFactor(int wheelDelta)
        {
            if (wheelDelta == 0)
                return 1.0;

            return wheelDelta > 0 ? ZoomStepFactor : (1.0 / ZoomStepFactor);
        }

        /// <summary>
        /// Computes an effective relative zoom multiplier clamped to [MinZoom, MaxZoom].
        /// Returns 1.0 when already at the bound so callers avoid redundant viewport updates.
        /// </summary>
        public static double ComputeClampedRelativeFactor(double currentZoom, double requestedFactor)
        {
            if (double.IsNaN(currentZoom) || double.IsInfinity(currentZoom) || currentZoom <= 0.0 ||
                double.IsNaN(requestedFactor) || double.IsInfinity(requestedFactor) || requestedFactor <= 0.0)
            {
                return 1.0;
            }

            double target = ClampZoom(currentZoom * requestedFactor);
            double effective = target / currentZoom;
            return Math.Abs(effective - 1.0) < 1e-4 ? 1.0 : effective;
        }

        /// <summary>
        /// Extracts a signed 16-bit low word (e.g. Win32 X coordinate from lParam),
        /// preserving negative coordinates on multi-monitor setups or during mouse capture.
        /// </summary>
        public static int UnpackSignedLowWord(IntPtr value)
        {
            long raw = value.ToInt64();
            return unchecked((short)(raw & 0xFFFF));
        }

        /// <summary>
        /// Extracts a signed 16-bit high word (e.g. Win32 Y coordinate from lParam or wheel delta from wParam).
        /// </summary>
        public static int UnpackSignedHighWord(IntPtr value)
        {
            long raw = value.ToInt64();
            return unchecked((short)((raw >> 16) & 0xFFFF));
        }
    }
}
