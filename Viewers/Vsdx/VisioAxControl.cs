using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using EddxViewer.UI;
using ComTypes = System.Runtime.InteropServices.ComTypes;
using WinForms = System.Windows.Forms;

namespace EddxViewer.Viewers.Vsdx
{
    /// <summary>
    /// Late-bound AxHost wrapper for 64-bit Microsoft Visio Viewer ActiveX (VVIEWER.DLL).
    /// Caches COM IDispatch DISPIDs to avoid per-tick reflection overhead and pauses sync polling
    /// whenever inactive, hidden, or minimized (PERF-06).
    /// </summary>
    public sealed class VisioAxControl : WinForms.AxHost
    {
        private const int WM_SETREDRAW = 0x000B;
        private const int WM_CANCELMODE = 0x001F;
        private const int WM_SETCURSOR = 0x0020;
        private const int WM_NCDESTROY = 0x0082;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_LBUTTONDBLCLK = 0x0203;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_MBUTTONUP = 0x0208;
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int WM_PARENTNOTIFY = 0x0210;
        private const int WM_CAPTURECHANGED = 0x0215;
        private const int WM_CREATE = 0x0001;
        private const int WM_DROPFILES = 0x0233;

        private const int MK_LBUTTON = 0x0001;
        private const int MK_MBUTTON = 0x0010;
        private const int VK_SHIFT = 0x10;
        private const int VK_CONTROL = 0x11;
        private const int VK_MENU = 0x12;
        private const int IDC_HAND = 32649;
        private const int IDC_ARROW = 32512;

        private const ushort DISPATCH_PROPERTYGET = 0x0002;
        private const int DISPID_UNKNOWN = -1;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        internal readonly struct IntRect
        {
            public int Left { get; }
            public int Top { get; }
            public int Right { get; }
            public int Bottom { get; }

            public IntRect(int left, int top, int right, int bottom)
            {
                Left = left;
                Top = top;
                Right = right;
                Bottom = bottom;
            }

            public bool Contains(int x, int y)
            {
                return x >= Left && x < Right && y >= Top && y < Bottom;
            }
        }

        [ComImport]
        [Guid("00020400-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDispatch
        {
            [PreserveSig]
            int GetTypeInfoCount(out int pctinfo);

            [PreserveSig]
            int GetTypeInfo(int iTInfo, int lcid, out IntPtr ppTInfo);

            [PreserveSig]
            int GetIDsOfNames(
                [In] ref Guid riid,
                [In, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] rgszNames,
                int cNames,
                int lcid,
                [Out, MarshalAs(UnmanagedType.LPArray)] int[] rgDispId);

            [PreserveSig]
            int Invoke(
                int dispIdMember,
                [In] ref Guid riid,
                int lcid,
                ushort wFlags,
                [In, Out] ref ComTypes.DISPPARAMS pDispParams,
                [Out, MarshalAs(UnmanagedType.Struct)] out object pVarResult,
                IntPtr pExcepInfo,
                IntPtr puArgErr);
        }

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumChildWindows(IntPtr hwndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr SetCapture(IntPtr hWnd);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr GetCapture();

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr SetFocus(IntPtr hWnd);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr LoadCursor(IntPtr hInstance, IntPtr lpCursorName);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr SetCursor(IntPtr hCursor);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern short GetKeyState(int nVirtKey);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern void DragAcceptFiles(IntPtr hWnd, [MarshalAs(UnmanagedType.Bool)] bool fAccept);

        [DllImport("shell32.dll", EntryPoint = "DragQueryFileW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint DragQueryFileW(IntPtr hDrop, uint iFile, [Out] char[] lpszFile, uint cch);

        [DllImport("shell32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern void DragFinish(IntPtr hDrop);

        [DllImport("ole32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int RevokeDragDrop(IntPtr hwnd);

        private readonly WinForms.Timer _syncTimer;
        private readonly Dictionary<IntPtr, ChildDropWindow> _childDropWindows = new Dictionary<IntPtr, ChildDropWindow>();
        private readonly Dictionary<string, int> _dispIdCache = new Dictionary<string, int>(StringComparer.Ordinal);

        private object _cachedOcxRef;
        private bool _isDocumentLoaded;
        private bool _isSyncActive = true;
        private bool _oleDropTargetRebound;
        private int _lastSyncedPage = 1;
        private int _lastSyncedZoomPct;
        private bool _isPanning;
        private int _panButtonMask;
        private int _lastPanClientX;
        private int _lastPanClientY;
        private IntPtr _handCursor;
        private IntPtr _arrowCursor;

        public string LoadedFilePath { get; private set; }
        public bool IsDocumentLoaded => _isDocumentLoaded && !IsDisposed;

        public event Action PageOrViewChanged;
        public event Action<DiagramShortcutCommand> ShortcutCommandRequested;
        public event Action<string> FileDropped;

        public VisioAxControl(string clsid)
            : base(NormalizeClsid(clsid))
        {
            Dock = WinForms.DockStyle.Fill;
            AllowDrop = true;
            _syncTimer = new WinForms.Timer { Interval = 250 };
            _syncTimer.Tick += SyncTimer_Tick;
        }

        private static string NormalizeClsid(string clsid)
        {
            if (Guid.TryParse(clsid, out Guid g))
                return g.ToString("D");

            return "f8cf7a98-2c45-4c8d-9151-2d716989ddab";
        }

        public void SetSyncActive(bool active)
        {
            if (_isSyncActive == active)
                return;

            _isSyncActive = active;
            UpdateSyncTimerState();
            if (active && _isDocumentLoaded && IsHandleCreated && Visible && !IsDisposed)
            {
                PollViewChangesOnce();
            }
        }

        private void UpdateSyncTimerState()
        {
            if (_syncTimer == null || IsDisposed)
                return;

            bool shouldRun = _isDocumentLoaded && _isSyncActive && IsHandleCreated && Visible;
            if (shouldRun)
            {
                if (!_syncTimer.Enabled)
                    _syncTimer.Start();
            }
            else
            {
                if (_syncTimer.Enabled)
                    _syncTimer.Stop();
            }
        }

        private void SyncTimer_Tick(object sender, EventArgs e)
        {
            if (!_isDocumentLoaded || !_isSyncActive || !IsHandleCreated || !Visible || IsDisposed)
            {
                UpdateSyncTimerState();
                return;
            }

            PollViewChangesOnce();
        }

        private void PollViewChangesOnce()
        {
            int curPage = CurrentPageIndex;
            int curZoom = GetZoomPercent();
            if (curPage != _lastSyncedPage || curZoom != _lastSyncedZoomPct)
            {
                _lastSyncedPage = curPage;
                _lastSyncedZoomPct = curZoom;
                PageOrViewChanged?.Invoke();
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            UpdateSyncTimerState();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            EnsureDropTargetsAttached(rebindRootOle: true);
            UpdateSyncTimerState();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            EndPan(releaseCapture: false);
            _syncTimer?.Stop();
            DetachAllChildDropTargets();
            _oleDropTargetRebound = false;
            _cachedOcxRef = null;
            _dispIdCache.Clear();
            base.OnHandleDestroyed(e);
        }

        protected override void OnDragEnter(WinForms.DragEventArgs drgevent)
        {
            base.OnDragEnter(drgevent);
            UpdateDragEffect(drgevent);
        }

        protected override void OnDragOver(WinForms.DragEventArgs drgevent)
        {
            base.OnDragOver(drgevent);
            UpdateDragEffect(drgevent);
        }

        protected override void OnDragDrop(WinForms.DragEventArgs drgevent)
        {
            base.OnDragDrop(drgevent);
            string file = ExtractBestDropFile(drgevent?.Data);
            if (!string.IsNullOrEmpty(file))
            {
                FileDropped?.Invoke(file);
            }
        }

        protected override void WndProc(ref WinForms.Message m)
        {
            if (m.Msg == WM_DROPFILES)
            {
                HandleWmDropFiles(m.WParam);
                return;
            }

            if (m.Msg == WM_PARENTNOTIFY && (int)(m.WParam.ToInt64() & 0xFFFF) == WM_CREATE)
            {
                base.WndProc(ref m);
                EnsureChildDropTargets();
                return;
            }

            if (_isDocumentLoaded && IsHandleCreated && !IsDisposed)
            {
                switch (m.Msg)
                {
                    case WM_MOUSEWHEEL:
                        {
                            int wheelDelta = DiagramViewportPolicy.UnpackSignedHighWord(m.WParam);
                            int screenX = DiagramViewportPolicy.UnpackSignedLowWord(m.LParam);
                            int screenY = DiagramViewportPolicy.UnpackSignedHighWord(m.LParam);
                            if (TryHandleCanvasWheelAtScreenPoint(screenX, screenY, wheelDelta))
                            {
                                m.Result = IntPtr.Zero;
                                return;
                            }
                            break;
                        }

                    case WM_LBUTTONDOWN:
                    case WM_MBUTTONDOWN:
                        {
                            int clientX = DiagramViewportPolicy.UnpackSignedLowWord(m.LParam);
                            int clientY = DiagramViewportPolicy.UnpackSignedHighWord(m.LParam);
                            if (IsCanvasClientPoint(clientX, clientY))
                            {
                                _ = SetFocus(Handle);
                                StartPan(clientX, clientY, m.Msg == WM_LBUTTONDOWN ? MK_LBUTTON : MK_MBUTTON);
                                m.Result = IntPtr.Zero;
                                return;
                            }
                            break;
                        }

                    case WM_LBUTTONDBLCLK:
                        {
                            int clientX = DiagramViewportPolicy.UnpackSignedLowWord(m.LParam);
                            int clientY = DiagramViewportPolicy.UnpackSignedHighWord(m.LParam);
                            if (IsCanvasClientPoint(clientX, clientY))
                            {
                                EndPan(releaseCapture: true);
                                FitToWindow();
                                m.Result = IntPtr.Zero;
                                return;
                            }
                            break;
                        }

                    case WM_MOUSEMOVE:
                        if (_isPanning)
                        {
                            long keyFlags = m.WParam.ToInt64();
                            if ((keyFlags & (MK_LBUTTON | MK_MBUTTON)) == 0)
                            {
                                EndPan(releaseCapture: true);
                            }
                            else
                            {
                                int curX = DiagramViewportPolicy.UnpackSignedLowWord(m.LParam);
                                int curY = DiagramViewportPolicy.UnpackSignedHighWord(m.LParam);
                                int dx = curX - _lastPanClientX;
                                int dy = curY - _lastPanClientY;
                                if (dx != 0 || dy != 0)
                                {
                                    _lastPanClientX = curX;
                                    _lastPanClientY = curY;
                                    TryPanPixels(dx, dy);
                                }
                                ApplyHandCursor();
                            }
                            m.Result = IntPtr.Zero;
                            return;
                        }
                        break;

                    case WM_LBUTTONUP:
                        if (_isPanning && _panButtonMask == MK_LBUTTON)
                        {
                            EndPan(releaseCapture: true);
                            m.Result = IntPtr.Zero;
                            return;
                        }
                        break;

                    case WM_MBUTTONUP:
                        if (_isPanning && _panButtonMask == MK_MBUTTON)
                        {
                            EndPan(releaseCapture: true);
                            m.Result = IntPtr.Zero;
                            return;
                        }
                        break;

                    case WM_CAPTURECHANGED:
                    case WM_CANCELMODE:
                        if (_isPanning)
                        {
                            EndPan(releaseCapture: false);
                        }
                        break;

                    case WM_SETCURSOR:
                        if (_isPanning)
                        {
                            ApplyHandCursor();
                            m.Result = new IntPtr(1);
                            return;
                        }
                        break;
                }
            }
            else if (_isPanning && (m.Msg == WM_LBUTTONUP || m.Msg == WM_MBUTTONUP || m.Msg == WM_CAPTURECHANGED || m.Msg == WM_CANCELMODE))
            {
                EndPan(releaseCapture: m.Msg == WM_LBUTTONUP || m.Msg == WM_MBUTTONUP);
            }

            base.WndProc(ref m);
        }

        public bool HandleExternalMouseWheel(int screenX, int screenY, int wheelDelta)
        {
            if (!_isDocumentLoaded || !IsHandleCreated || IsDisposed || !Visible)
                return false;

            return TryHandleCanvasWheelAtScreenPoint(screenX, screenY, wheelDelta);
        }

        private bool TryHandleCanvasWheelAtScreenPoint(int screenX, int screenY, int wheelDelta)
        {
            if (wheelDelta == 0 || !IsHandleCreated || IsDisposed)
                return false;

            var pt = new POINT { X = screenX, Y = screenY };
            if (!ScreenToClient(Handle, ref pt))
                return false;

            if (!IsCanvasClientPoint(pt.X, pt.Y))
                return false;

            double factor = DiagramViewportPolicy.ComputeWheelFactor(wheelDelta);
            ZoomAtClientPoint(pt.X, pt.Y, factor);
            return true;
        }

        private void StartPan(int clientX, int clientY, int buttonMask)
        {
            _isPanning = true;
            _panButtonMask = buttonMask;
            _lastPanClientX = clientX;
            _lastPanClientY = clientY;
            _ = SetCapture(Handle);
            ApplyHandCursor();
        }

        private void EndPan(bool releaseCapture)
        {
            if (!_isPanning)
                return;

            _isPanning = false;
            _panButtonMask = 0;

            if (releaseCapture && IsHandleCreated && GetCapture() == Handle)
            {
                _ = ReleaseCapture();
            }

            ApplyArrowCursor();
        }

        private void ApplyHandCursor()
        {
            if (_handCursor == IntPtr.Zero)
            {
                _handCursor = LoadCursor(IntPtr.Zero, new IntPtr(IDC_HAND));
            }
            if (_handCursor != IntPtr.Zero)
            {
                _ = SetCursor(_handCursor);
            }
        }

        private void ApplyArrowCursor()
        {
            if (_arrowCursor == IntPtr.Zero)
            {
                _arrowCursor = LoadCursor(IntPtr.Zero, new IntPtr(IDC_ARROW));
            }
            if (_arrowCursor != IntPtr.Zero)
            {
                _ = SetCursor(_arrowCursor);
            }
        }

        private bool IsCanvasClientPoint(int clientX, int clientY)
        {
            if (!IsHandleCreated || IsDisposed)
                return false;

            IntPtr rootHwnd = Handle;
            if (rootHwnd == IntPtr.Zero || !GetClientRect(rootHwnd, out RECT clientRect))
                return false;

            int width = clientRect.Right - clientRect.Left;
            int height = clientRect.Bottom - clientRect.Top;
            if (clientX < 0 || clientY < 0 || clientX >= width || clientY >= height)
                return false;

            var screenPt = new POINT { X = clientX, Y = clientY };
            if (!ClientToScreen(rootHwnd, ref screenPt))
                return false;

            var excludedRects = new List<IntRect>();
            EnumWindowsProc callback = (childHwnd, _) =>
            {
                if (childHwnd != IntPtr.Zero && IsWindowVisible(childHwnd) && GetWindowRect(childHwnd, out RECT childRect))
                {
                    var topLeft = new POINT { X = childRect.Left, Y = childRect.Top };
                    var bottomRight = new POINT { X = childRect.Right, Y = childRect.Bottom };
                    if (ScreenToClient(rootHwnd, ref topLeft) && ScreenToClient(rootHwnd, ref bottomRight))
                    {
                        excludedRects.Add(new IntRect(topLeft.X, topLeft.Y, bottomRight.X, bottomRight.Y));
                    }
                }
                return true;
            };

            try
            {
                _ = EnumChildWindows(rootHwnd, callback, IntPtr.Zero);
            }
            catch
            {
            }

            return IsPointInsideCanvas(clientX, clientY, width, height, excludedRects);
        }

        internal static bool IsPointInsideCanvas(
            int clientX,
            int clientY,
            int clientWidth,
            int clientHeight,
            IReadOnlyList<IntRect> visibleChildRects)
        {
            if (clientWidth <= 0 || clientHeight <= 0)
                return false;

            if (clientX < 0 || clientY < 0 || clientX >= clientWidth || clientY >= clientHeight)
                return false;

            if (visibleChildRects != null)
            {
                for (int i = 0; i < visibleChildRects.Count; i++)
                {
                    if (visibleChildRects[i].Contains(clientX, clientY))
                        return false;
                }
            }

            return true;
        }

        private bool TryGetCanvasCenter(out int centerX, out int centerY)
        {
            centerX = 0;
            centerY = 0;
            if (!IsHandleCreated || IsDisposed)
                return false;

            IntPtr rootHwnd = Handle;
            if (rootHwnd == IntPtr.Zero || !GetClientRect(rootHwnd, out RECT clientRect))
                return false;

            int width = clientRect.Right - clientRect.Left;
            int height = clientRect.Bottom - clientRect.Top;
            if (width <= 0 || height <= 0)
                return false;

            int canvasRight = width;
            int canvasBottom = height;

            EnumWindowsProc callback = (childHwnd, _) =>
            {
                if (childHwnd != IntPtr.Zero && IsWindowVisible(childHwnd) && GetWindowRect(childHwnd, out RECT childRect))
                {
                    var topLeft = new POINT { X = childRect.Left, Y = childRect.Top };
                    var bottomRight = new POINT { X = childRect.Right, Y = childRect.Bottom };
                    if (ScreenToClient(rootHwnd, ref topLeft) && ScreenToClient(rootHwnd, ref bottomRight))
                    {
                        int cw = bottomRight.X - topLeft.X;
                        int ch = bottomRight.Y - topLeft.Y;
                        // Vertical scrollbar docked on the right edge
                        if (cw > 0 && cw <= 48 && topLeft.X > width / 2 && ch > height / 2)
                        {
                            canvasRight = Math.Min(canvasRight, topLeft.X);
                        }
                        // Horizontal scrollbar or page tab strip docked along the bottom edge
                        if (ch > 0 && ch <= 48 && topLeft.Y > height / 2)
                        {
                            canvasBottom = Math.Min(canvasBottom, topLeft.Y);
                        }
                    }
                }
                return true;
            };

            try
            {
                _ = EnumChildWindows(rootHwnd, callback, IntPtr.Zero);
            }
            catch
            {
            }

            centerX = Math.Max(0, canvasRight / 2);
            centerY = Math.Max(0, canvasBottom / 2);
            return canvasRight > 0 && canvasBottom > 0;
        }

        private bool TryHandleChildKeyDown(IntPtr wParam)
        {
            WinForms.Keys keyCode = (WinForms.Keys)(wParam.ToInt64() & 0xFFFF);
            WinForms.Keys modifiers = WinForms.Keys.None;
            if ((GetKeyState(VK_CONTROL) & 0x8000) != 0)
                modifiers |= WinForms.Keys.Control;
            if ((GetKeyState(VK_SHIFT) & 0x8000) != 0)
                modifiers |= WinForms.Keys.Shift;
            if ((GetKeyState(VK_MENU) & 0x8000) != 0)
                modifiers |= WinForms.Keys.Alt;

            DiagramShortcutCommand command = DiagramShortcutRouter.ResolveWinFormsKey(keyCode | modifiers);
            if (command != DiagramShortcutCommand.None)
            {
                ShortcutCommandRequested?.Invoke(command);
                return true;
            }

            return false;
        }

        protected override bool ProcessCmdKey(ref WinForms.Message msg, WinForms.Keys keyData)
        {
            DiagramShortcutCommand command = DiagramShortcutRouter.ResolveWinFormsKey(keyData);
            if (command != DiagramShortcutCommand.None)
            {
                ShortcutCommandRequested?.Invoke(command);
                return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void EnsureDropTargetsAttached(bool rebindRootOle)
        {
            if (!IsHandleCreated || IsDisposed)
                return;

            IntPtr rootHwnd = Handle;
            if (rootHwnd == IntPtr.Zero)
                return;

            if (rebindRootOle || !_oleDropTargetRebound)
            {
                _oleDropTargetRebound = true;
                try
                {
                    AllowDrop = false;
                    _ = RevokeDragDrop(rootHwnd);
                    AllowDrop = true;
                }
                catch
                {
                    // Best-effort OLE drop target rebind; WM_DROPFILES fallback remains active.
                }
            }

            try
            {
                DragAcceptFiles(rootHwnd, true);
            }
            catch
            {
            }

            EnsureChildDropTargets();
        }

        private void EnsureChildDropTargets()
        {
            if (!IsHandleCreated || IsDisposed)
                return;

            IntPtr rootHwnd = Handle;
            if (rootHwnd == IntPtr.Zero)
                return;

            EnumWindowsProc callback = (childHwnd, lParam) =>
            {
                if (childHwnd != IntPtr.Zero && !_childDropWindows.ContainsKey(childHwnd))
                {
                    try
                    {
                        _ = RevokeDragDrop(childHwnd);
                    }
                    catch
                    {
                    }

                    try
                    {
                        DragAcceptFiles(childHwnd, true);
                    }
                    catch
                    {
                    }

                    try
                    {
                        var subclass = new ChildDropWindow(this);
                        subclass.AssignHandle(childHwnd);
                        _childDropWindows[childHwnd] = subclass;
                    }
                    catch
                    {
                    }
                }
                return true;
            };

            try
            {
                _ = EnumChildWindows(rootHwnd, callback, IntPtr.Zero);
            }
            catch
            {
            }
        }

        private void DetachAllChildDropTargets()
        {
            if (_childDropWindows.Count == 0)
                return;

            var snapshot = new List<ChildDropWindow>(_childDropWindows.Values);
            _childDropWindows.Clear();

            for (int i = 0; i < snapshot.Count; i++)
            {
                try
                {
                    IntPtr h = snapshot[i].Handle;
                    snapshot[i].ReleaseHandle();
                    if (h != IntPtr.Zero)
                        DragAcceptFiles(h, false);
                }
                catch
                {
                }
            }
        }

        private void OnChildWindowDestroyed(IntPtr childHwnd)
        {
            if (childHwnd != IntPtr.Zero)
                _childDropWindows.Remove(childHwnd);
        }

        private static string ExtractFirstSupportedFile(WinForms.IDataObject data)
        {
            if (data == null || !data.GetDataPresent(WinForms.DataFormats.FileDrop))
                return null;

            if (data.GetData(WinForms.DataFormats.FileDrop) is not string[] files || files.Length == 0)
                return null;

            for (int i = 0; i < files.Length; i++)
            {
                if (DiagramViewerDispatcher.IsSupportedFile(files[i]))
                    return files[i];
            }

            return null;
        }

        private static string ExtractBestDropFile(WinForms.IDataObject data)
        {
            if (data == null || !data.GetDataPresent(WinForms.DataFormats.FileDrop))
                return null;

            if (data.GetData(WinForms.DataFormats.FileDrop) is not string[] files || files.Length == 0)
                return null;

            for (int i = 0; i < files.Length; i++)
            {
                if (DiagramViewerDispatcher.IsSupportedFile(files[i]))
                    return files[i];
            }

            return files[0];
        }

        private static void UpdateDragEffect(WinForms.DragEventArgs drgevent)
        {
            if (drgevent == null)
                return;

            drgevent.Effect = !string.IsNullOrEmpty(ExtractFirstSupportedFile(drgevent.Data))
                ? WinForms.DragDropEffects.Copy
                : WinForms.DragDropEffects.None;
        }

        private void HandleWmDropFiles(IntPtr hDrop)
        {
            if (hDrop == IntPtr.Zero)
                return;

            string supportedFile = null;
            string firstFile = null;
            try
            {
                uint count = DragQueryFileW(hDrop, 0xFFFFFFFF, null, 0);
                for (uint i = 0; i < count; i++)
                {
                    uint len = DragQueryFileW(hDrop, i, null, 0);
                    if (len == 0)
                        continue;

                    var buffer = new char[len + 1];
                    uint copied = DragQueryFileW(hDrop, i, buffer, (uint)buffer.Length);
                    if (copied > 0)
                    {
                        string candidate = new string(buffer, 0, (int)copied);
                        if (firstFile == null)
                            firstFile = candidate;

                        if (DiagramViewerDispatcher.IsSupportedFile(candidate))
                        {
                            supportedFile = candidate;
                            break;
                        }
                    }
                }
            }
            catch
            {
            }
            finally
            {
                try
                {
                    DragFinish(hDrop);
                }
                catch
                {
                }
            }

            string fileToReport = !string.IsNullOrEmpty(supportedFile) ? supportedFile : firstFile;
            if (!string.IsNullOrEmpty(fileToReport))
            {
                FileDropped?.Invoke(fileToReport);
            }
        }

        public bool LoadDocument(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath) || !DiagramViewerDispatcher.IsVisioFile(filePath))
                return false;

            if (!Visible)
                Visible = true;

            if (!IsHandleCreated)
            {
                CreateControl();
                if (!IsHandleCreated)
                {
                    _ = Handle;
                }
            }

            object ocx = TryGetOcxSafe();
            if (ocx == null)
                return false;

            _syncTimer.Stop();
            _isDocumentLoaded = false;

            UnloadDocument();

            _ = TrySetProp(ocx, "AlertsEnabled", false);
            _ = TrySetProp(ocx, "ToolbarVisible", false);
            _ = TrySetProp(ocx, "PageTabsVisible", true);
            _ = TrySetProp(ocx, "HighQualityRender", true);
            _ = TrySetProp(ocx, "ContextMenuEnabled", true);
            _ = TrySetProp(ocx, "PropertyDialogEnabled", false);
            _ = TrySetProp(ocx, "ScrollbarsVisible", true);
            _ = TrySetProp(ocx, "SizeGripVisible", false);
            _ = TrySetProp(ocx, "GridVisible", false);
            _ = TrySetProp(ocx, "BackColor", (uint)0x00D6D6D6);

            bool loaded = false;
            IntPtr hwnd = IsHandleCreated ? Handle : IntPtr.Zero;
            if (hwnd != IntPtr.Zero)
                _ = SendMessage(hwnd, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);

            try
            {
                try
                {
                    object res = ocx.GetType().InvokeMember(
                        "Load",
                        BindingFlags.InvokeMethod,
                        null,
                        ocx,
                        new object[] { filePath },
                        CultureInfo.InvariantCulture);

                    loaded = (res is bool b && b) || TryGetPropCached(ocx, "DocumentLoaded", false) || PageCount > 0;
                }
                catch
                {
                    // Fallback to SRC property assignment only if Load() failed.
                }

                if (!loaded)
                {
                    _ = TrySetProp(ocx, "SRC", filePath);
                    loaded = TryGetPropCached(ocx, "DocumentLoaded", false) || PageCount > 0;
                }

                if (loaded)
                {
                    FitToWindowCore(notify: false);
                }
            }
            finally
            {
                if (hwnd != IntPtr.Zero)
                    _ = SendMessage(hwnd, WM_SETREDRAW, new IntPtr(1), IntPtr.Zero);
            }

            // Re-attach drop targets once after Load() in case VVIEWER.DLL created child HWNDs.
            EnsureDropTargetsAttached(rebindRootOle: true);

            if (loaded)
            {
                LoadedFilePath = filePath;
                _isDocumentLoaded = true;
                _lastSyncedPage = CurrentPageIndex;
                _lastSyncedZoomPct = GetZoomPercent();
                UpdateSyncTimerState();
                Invalidate(true);
                PageOrViewChanged?.Invoke();
            }

            return loaded;
        }

        public void UnloadDocument()
        {
            EndPan(releaseCapture: true);
            _isDocumentLoaded = false;
            LoadedFilePath = null;
            _syncTimer?.Stop();

            try
            {
                if (!IsHandleCreated)
                    return;

                object ocx = TryGetOcxSafe();
                if (ocx != null && TryGetPropCached(ocx, "DocumentLoaded", false))
                {
                    _ = ocx.GetType().InvokeMember(
                        "Unload",
                        BindingFlags.InvokeMethod,
                        null,
                        ocx,
                        null,
                        CultureInfo.InvariantCulture);
                }
            }
            catch
            {
                // Ignore unload errors during disposal/switching.
            }
        }

        public int PageCount
        {
            get
            {
                if (!IsHandleCreated)
                    return 0;

                object ocx = TryGetOcxSafe();
                if (ocx == null)
                    return 0;

                return Math.Max(0, TryGetPropCached(ocx, "PageCount", 0));
            }
        }

        /// <summary>
        /// 1-based active page index in Microsoft Visio Viewer.
        /// </summary>
        public int CurrentPageIndex
        {
            get
            {
                if (!IsHandleCreated)
                    return 1;

                object ocx = TryGetOcxSafe();
                if (ocx == null)
                    return 1;

                return Math.Max(1, TryGetPropCached(ocx, "CurrentPageIndex", 1));
            }
            set => _ = TrySetCurrentPageIndex(value);
        }

        public bool TrySetCurrentPageIndex(int oneBasedPageIndex)
        {
            EndPan(releaseCapture: true);

            if (!IsHandleCreated || IsDisposed)
                return false;

            object ocx = TryGetOcxSafe();
            if (ocx == null)
                return false;

            int target = Math.Max(1, oneBasedPageIndex);
            IntPtr hwnd = Handle;
            if (hwnd != IntPtr.Zero)
                _ = SendMessage(hwnd, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);

            bool succeeded = false;
            try
            {
                if (TrySetProp(ocx, "CurrentPageIndex", target))
                {
                    int actual = CurrentPageIndex;
                    succeeded = actual == target;
                    if (succeeded)
                    {
                        FitToWindowCore(notify: false);
                        _lastSyncedPage = actual;
                        _lastSyncedZoomPct = GetZoomPercent();
                    }
                }
            }
            finally
            {
                if (hwnd != IntPtr.Zero)
                    _ = SendMessage(hwnd, WM_SETREDRAW, new IntPtr(1), IntPtr.Zero);
            }

            if (succeeded)
            {
                Invalidate(true);
                PageOrViewChanged?.Invoke();
            }

            return succeeded;
        }

        public string GetPageName(int oneBasedPageIndex)
        {
            if (IsHandleCreated)
            {
                object ocx = TryGetOcxSafe();
                if (ocx != null)
                {
                    try
                    {
                        object val = ocx.GetType().InvokeMember(
                            "PageName",
                            BindingFlags.GetProperty | BindingFlags.InvokeMethod,
                            null,
                            ocx,
                            new object[] { oneBasedPageIndex },
                            CultureInfo.InvariantCulture);
                        if (val is string name && !string.IsNullOrWhiteSpace(name))
                            return name;
                    }
                    catch
                    {
                        // Fallback below.
                    }
                }
            }

            return "Page-" + oneBasedPageIndex.ToString(CultureInfo.InvariantCulture);
        }

        public void FitToWindow()
        {
            FitToWindowCore(notify: true);
        }

        private void FitToWindowCore(bool notify)
        {
            if (!IsHandleCreated)
                return;

            object ocx = TryGetOcxSafe();
            if (ocx == null)
                return;

            _ = TrySetProp(ocx, "Zoom", -1.0);
            _lastSyncedZoomPct = GetZoomPercent();
            if (notify)
            {
                PageOrViewChanged?.Invoke();
            }
        }

        public void ZoomBy(double factor)
        {
            if (!IsHandleCreated || factor <= 0.0)
                return;

            if (TryGetCanvasCenter(out int centerX, out int centerY))
            {
                ZoomAtClientPoint(centerX, centerY, factor);
                return;
            }

            object ocx = TryGetOcxSafe();
            if (ocx == null)
                return;

            double currentZoom = GetEffectiveZoom(ocx);
            double effectiveFactor = DiagramViewportPolicy.ComputeClampedRelativeFactor(currentZoom, factor);
            if (Math.Abs(effectiveFactor - 1.0) < 1e-6)
                return;

            double nextZoom = DiagramViewportPolicy.ClampZoom(currentZoom * effectiveFactor);
            if (TrySetProp(ocx, "Zoom", nextZoom))
            {
                _lastSyncedZoomPct = GetZoomPercent();
                PageOrViewChanged?.Invoke();
            }
        }

        public void ZoomAtClientPoint(int clientX, int clientY, double factor)
        {
            if (!IsHandleCreated || IsDisposed || factor <= 0.0)
                return;

            object ocx = TryGetOcxSafe();
            if (ocx == null)
                return;

            double currentZoom = GetEffectiveZoom(ocx);
            double effectiveFactor = DiagramViewportPolicy.ComputeClampedRelativeFactor(currentZoom, factor);
            if (Math.Abs(effectiveFactor - 1.0) < 1e-6)
                return;

            try
            {
                _ = ocx.GetType().InvokeMember(
                    "ZoomToPoint",
                    BindingFlags.InvokeMethod,
                    null,
                    ocx,
                    new object[] { clientX, clientY, effectiveFactor },
                    CultureInfo.InvariantCulture);

                _lastSyncedZoomPct = GetZoomPercent();
                PageOrViewChanged?.Invoke();
            }
            catch
            {
                double nextZoom = DiagramViewportPolicy.ClampZoom(currentZoom * effectiveFactor);
                if (TrySetProp(ocx, "Zoom", nextZoom))
                {
                    _lastSyncedZoomPct = GetZoomPercent();
                    PageOrViewChanged?.Invoke();
                }
            }
        }

        private void TryPanPixels(int deltaX, int deltaY)
        {
            if (!IsHandleCreated || IsDisposed || (deltaX == 0 && deltaY == 0))
                return;

            object ocx = TryGetOcxSafe();
            if (ocx == null)
                return;

            try
            {
                _ = ocx.GetType().InvokeMember(
                    "Pan",
                    BindingFlags.InvokeMethod,
                    null,
                    ocx,
                    new object[] { deltaX, deltaY },
                    CultureInfo.InvariantCulture);
            }
            catch
            {
                // Ignore transient COM pan errors during teardown or resize.
            }
        }

        private static bool TryGetPageView(object ocx, out double pageX, out double pageY, out double viewZoom)
        {
            pageX = 0.0;
            pageY = 0.0;
            viewZoom = 0.0;
            if (ocx == null)
                return false;

            try
            {
                object[] args = { 0.0, 0.0, 0.0 };
                var modifiers = new ParameterModifier[] { new ParameterModifier(3) };
                modifiers[0][0] = true;
                modifiers[0][1] = true;
                modifiers[0][2] = true;

                _ = ocx.GetType().InvokeMember(
                    "GetPageView",
                    BindingFlags.InvokeMethod,
                    null,
                    ocx,
                    args,
                    modifiers,
                    CultureInfo.InvariantCulture,
                    null);

                double x = Convert.ToDouble(args[0], CultureInfo.InvariantCulture);
                double y = Convert.ToDouble(args[1], CultureInfo.InvariantCulture);
                double z = Convert.ToDouble(args[2], CultureInfo.InvariantCulture);
                if (!double.IsNaN(z) && !double.IsInfinity(z) && z > 0.001)
                {
                    pageX = x;
                    pageY = y;
                    viewZoom = z;
                    return true;
                }
            }
            catch
            {
                // Fallback to Zoom property below.
            }

            return false;
        }

        private double GetEffectiveZoom(object ocx)
        {
            if (TryGetPageView(ocx, out _, out _, out double viewZoom))
                return viewZoom;

            double propZoom = TryGetPropCached(ocx, "Zoom", -1.0);
            return (!double.IsNaN(propZoom) && !double.IsInfinity(propZoom) && propZoom > 0.001)
                ? propZoom
                : 1.0;
        }

        public int GetZoomPercent()
        {
            if (!IsHandleCreated)
                return 0;

            object ocx = TryGetOcxSafe();
            if (ocx == null)
                return 0;

            if (TryGetPageView(ocx, out _, out _, out double viewZoom))
                return (int)Math.Round(viewZoom * 100.0);

            double z = TryGetPropCached(ocx, "Zoom", -1.0);
            return z > 0.001 ? (int)Math.Round(z * 100.0) : 0;
        }

        protected override void Dispose(bool disposing)
        {
            object comOcx = null;

            if (disposing)
            {
                EndPan(releaseCapture: true);
                _isDocumentLoaded = false;
                LoadedFilePath = null;

                PageOrViewChanged = null;
                ShortcutCommandRequested = null;
                FileDropped = null;

                if (_syncTimer != null)
                {
                    _syncTimer.Stop();
                    _syncTimer.Tick -= SyncTimer_Tick;
                    _syncTimer.Dispose();
                }

                DetachAllChildDropTargets();

                if (IsHandleCreated)
                {
                    try
                    {
                        DragAcceptFiles(Handle, false);
                    }
                    catch
                    {
                    }

                    comOcx = TryGetOcxSafe();
                    UnloadDocument();
                }

                _cachedOcxRef = null;
                _dispIdCache.Clear();
            }

            try
            {
                base.Dispose(disposing);
            }
            finally
            {
                if (comOcx != null && Marshal.IsComObject(comOcx))
                {
                    try
                    {
                        _ = Marshal.FinalReleaseComObject(comOcx);
                    }
                    catch
                    {
                        // Ignore if AxHost already released the RCW completely.
                    }
                }
            }
        }

        private object TryGetOcxSafe()
        {
            if (!IsHandleCreated || IsDisposed)
                return null;

            try
            {
                object ocx = GetOcx();
                if (!ReferenceEquals(ocx, _cachedOcxRef))
                {
                    _cachedOcxRef = ocx;
                    _dispIdCache.Clear();
                }
                return ocx;
            }
            catch
            {
                return null;
            }
        }

        private T TryGetPropCached<T>(object ocx, string propName, T fallback)
        {
            if (ocx == null)
                return fallback;

            if (ocx is IDispatch dispatch)
            {
                int dispId = GetOrResolveDispId(dispatch, propName);
                if (dispId != DISPID_UNKNOWN)
                {
                    Guid iidNull = Guid.Empty;
                    ComTypes.DISPPARAMS emptyParams = default;
                    int hr = dispatch.Invoke(
                        dispId,
                        ref iidNull,
                        0,
                        DISPATCH_PROPERTYGET,
                        ref emptyParams,
                        out object rawResult,
                        IntPtr.Zero,
                        IntPtr.Zero);

                    if (hr >= 0)
                    {
                        if (rawResult is T directTyped)
                            return directTyped;

                        if (rawResult != null)
                        {
                            try
                            {
                                return (T)Convert.ChangeType(rawResult, typeof(T), CultureInfo.InvariantCulture);
                            }
                            catch
                            {
                                return fallback;
                            }
                        }

                        return fallback;
                    }
                }
            }

            return TryGetPropReflection(ocx, propName, fallback);
        }

        private int GetOrResolveDispId(IDispatch dispatch, string propName)
        {
            if (_dispIdCache.TryGetValue(propName, out int cachedId))
                return cachedId;

            Guid iidNull = Guid.Empty;
            string[] names = { propName };
            int[] ids = { DISPID_UNKNOWN };
            int hr = dispatch.GetIDsOfNames(ref iidNull, names, 1, 0, ids);
            int resolved = (hr >= 0 && ids[0] != DISPID_UNKNOWN) ? ids[0] : DISPID_UNKNOWN;
            _dispIdCache[propName] = resolved;
            return resolved;
        }

        private static T TryGetPropReflection<T>(object ocx, string propName, T fallback)
        {
            try
            {
                object val = ocx.GetType().InvokeMember(
                    propName,
                    BindingFlags.GetProperty,
                    null,
                    ocx,
                    null,
                    CultureInfo.InvariantCulture);
                if (val is T typed)
                    return typed;
                if (val != null)
                    return (T)Convert.ChangeType(val, typeof(T), CultureInfo.InvariantCulture);
            }
            catch
            {
                // Ignore unsupported property.
            }

            return fallback;
        }

        private static bool TrySetProp(object ocx, string propName, object value)
        {
            if (ocx == null)
                return false;

            try
            {
                _ = ocx.GetType().InvokeMember(
                    propName,
                    BindingFlags.SetProperty,
                    null,
                    ocx,
                    new[] { value },
                    CultureInfo.InvariantCulture);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private sealed class ChildDropWindow : WinForms.NativeWindow
        {
            private readonly VisioAxControl _owner;

            public ChildDropWindow(VisioAxControl owner)
            {
                _owner = owner;
            }

            protected override void WndProc(ref WinForms.Message m)
            {
                if (m.Msg == WM_DROPFILES)
                {
                    _owner.HandleWmDropFiles(m.WParam);
                    return;
                }

                if (m.Msg == WM_KEYDOWN || m.Msg == WM_SYSKEYDOWN)
                {
                    if (_owner.TryHandleChildKeyDown(m.WParam))
                    {
                        m.Result = IntPtr.Zero;
                        return;
                    }
                }

                if (m.Msg == WM_PARENTNOTIFY && (int)(m.WParam.ToInt64() & 0xFFFF) == WM_CREATE)
                {
                    base.WndProc(ref m);
                    _owner.EnsureChildDropTargets();
                    return;
                }

                if (m.Msg == WM_NCDESTROY)
                {
                    IntPtr destroyedHwnd = Handle;
                    base.WndProc(ref m);
                    ReleaseHandle();
                    _owner.OnChildWindowDestroyed(destroyedHwnd);
                    return;
                }

                base.WndProc(ref m);
            }
        }
    }
}
