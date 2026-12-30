using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace EddxViewer.UI
{
    /// <summary>
    /// Per-Monitor DPI and Win32 WindowChrome maximize border helper.
    /// Prevents maximized custom-chrome windows from bleeding off-screen onto adjacent monitors.
    /// </summary>
    public static class WindowChromeDpiHelper
    {
        private const int SM_CXSIZEFRAME = 32;
        private const int SM_CYSIZEFRAME = 33;
        private const int SM_CXPADDEDBORDER = 92;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

        [DllImport("dwmapi.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int DwmSetWindowAttribute(
            IntPtr hwnd,
            int dwAttribute,
            ref int pvAttribute,
            int cbAttribute);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        private static volatile bool _supportsMetricsForDpi = true;
        private static volatile bool _supportsGetDpiForWindow = true;

        public static void ApplyTitleBarDarkMode(Window window, bool isDark)
        {
            if (window == null)
                return;

            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero)
                    return;

                int useDark = isDark ? 1 : 0;
                int hr = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
                if (hr != 0)
                {
                    _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref useDark, sizeof(int));
                }
            }
            catch (DllNotFoundException)
            {
            }
            catch (EntryPointNotFoundException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        public static double GetPixelsPerDip(Visual visual)
        {
            if (visual == null)
                return 1.0;

            try
            {
                double ppd = VisualTreeHelper.GetDpi(visual).PixelsPerDip;
                return ppd > 0.1 && !double.IsNaN(ppd) && !double.IsInfinity(ppd) ? ppd : 1.0;
            }
            catch
            {
                return 1.0;
            }
        }

        public static void ApplyWindowStateChrome(
            Window window,
            FrameworkElement rootContainer,
            WindowChrome windowChrome,
            double titleBarHeight)
        {
            if (window == null || rootContainer == null || windowChrome == null)
                return;

            bool isMaximized = window.WindowState == WindowState.Maximized;
            if (isMaximized)
            {
                DpiScale dpi = VisualTreeHelper.GetDpi(window);
                uint windowDpi = GetWindowDpiSafe(window, dpi);
                double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : (windowDpi / 96.0);
                double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : (windowDpi / 96.0);

                int pad = GetSystemMetricForDpiSafe(SM_CXPADDEDBORDER, windowDpi);
                int frameX = GetSystemMetricForDpiSafe(SM_CXSIZEFRAME, windowDpi);
                int frameY = GetSystemMetricForDpiSafe(SM_CYSIZEFRAME, windowDpi);

                double insetX = (frameX + pad) / scaleX;
                double insetY = (frameY + pad) / scaleY;
                rootContainer.Margin = new Thickness(insetX, insetY, insetX, insetY);
                windowChrome.CaptionHeight = Math.Max(0.0, titleBarHeight + insetY - windowChrome.ResizeBorderThickness.Top);
            }
            else
            {
                rootContainer.Margin = new Thickness(0.0);
                windowChrome.CaptionHeight = Math.Max(0.0, titleBarHeight - windowChrome.ResizeBorderThickness.Top);
            }
        }

        private static int GetSystemMetricForDpiSafe(int nIndex, uint dpi)
        {
            if (_supportsMetricsForDpi && dpi > 0)
            {
                try
                {
                    return GetSystemMetricsForDpi(nIndex, dpi);
                }
                catch (EntryPointNotFoundException)
                {
                    _supportsMetricsForDpi = false;
                }
            }

            return GetSystemMetrics(nIndex);
        }

        private static uint GetWindowDpiSafe(Window window, DpiScale wpfDpi)
        {
            if (_supportsGetDpiForWindow)
            {
                try
                {
                    IntPtr hwnd = new WindowInteropHelper(window).Handle;
                    if (hwnd != IntPtr.Zero)
                    {
                        uint dpi = GetDpiForWindow(hwnd);
                        if (dpi > 0)
                            return dpi;
                    }
                }
                catch (EntryPointNotFoundException)
                {
                    _supportsGetDpiForWindow = false;
                }
            }

            return (uint)Math.Max(96.0, Math.Round(wpfDpi.PixelsPerInchX));
        }
    }
}
