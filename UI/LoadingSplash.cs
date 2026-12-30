using System;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace EddxViewer.UI
{
    /// <summary>
    /// Dedicated background-STA animated Korean loading splash popup.
    /// Keeps animating smoothly even while synchronous STA COM ActiveX (VVIEWER.DLL) blocks the main WPF UI thread,
    /// using a Win32 owned non-topmost popup relationship so it never blocks other applications or modal dialogs.
    /// </summary>
    public sealed class LoadingSplash : IDisposable
    {
        public const string DefaultTitle = "잠시만 기다려 주세요";
        public const string DefaultSubtitle = "문서를 불러오는 중...";

        private const int WM_USER_CLOSE = 0x0400 + 0x41;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(
            IntPtr hWnd,
            IntPtr hWndInsertAfter,
            int x,
            int y,
            int cx,
            int cy,
            uint uFlags);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private static readonly uint CurrentProcessId = (uint)Process.GetCurrentProcess().Id;
        private static readonly object ActiveInstanceLock = new object();
        private static LoadingSplash _activeInstance;

        private readonly object _sync = new object();
        private readonly ManualResetEventSlim _firstPaintReady;
        private readonly ManualResetEventSlim _cancelDelayEvent;
        private readonly IntPtr _ownerHwnd;
        private readonly int _initialCenterX;
        private readonly int _initialCenterY;
        private readonly float _dpiScale;
        private readonly string _title;
        private readonly string _subtitle;
        private readonly int _initialDelayMs;

        // Shared lifecycle reference count for _firstPaintReady and _cancelDelayEvent:
        // 1 ref owned by Dispose() (caller), 1 ref owned by RunSplashThread().
        private int _eventRefCount;

        private WaitSplashForm _form;
        private IntPtr _formHwnd;
        private volatile bool _disposed;

        private LoadingSplash()
        {
            _disposed = true;
        }

        private LoadingSplash(
            IntPtr ownerHwnd,
            int centerX,
            int centerY,
            float dpiScale,
            string title,
            string subtitle,
            int initialDelayMs)
        {
            _ownerHwnd = ownerHwnd;
            _initialCenterX = centerX;
            _initialCenterY = centerY;
            _dpiScale = dpiScale;
            _title = string.IsNullOrWhiteSpace(title) ? DefaultTitle : title;
            _subtitle = string.IsNullOrWhiteSpace(subtitle) ? DefaultSubtitle : subtitle;
            _initialDelayMs = Math.Max(0, initialDelayMs);
            _firstPaintReady = new ManualResetEventSlim(false);
            _cancelDelayEvent = new ManualResetEventSlim(false);
            _eventRefCount = 2;

            try
            {
                var thread = new Thread(RunSplashThread)
                {
                    Name = "DiagramLoadingSplashThread",
                    IsBackground = true
                };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
            }
            catch
            {
                _disposed = true;
                _eventRefCount = 0;
                _firstPaintReady.Dispose();
                _cancelDelayEvent.Dispose();
                return;
            }

            if (_initialDelayMs == 0)
            {
                // Ensure Frame 0 is painted on screen before caller blocks main UI thread.
                _ = _firstPaintReady.Wait(250);
            }
        }

        public static LoadingSplash Show(
            Window owner,
            string title = DefaultTitle,
            string subtitle = DefaultSubtitle,
            int initialDelayMs = 0)
        {
            IntPtr ownerHwnd = IntPtr.Zero;
            float dpiScale = 1.0f;
            int centerX;
            int centerY;

            try
            {
                if (owner != null)
                {
                    ownerHwnd = new WindowInteropHelper(owner).Handle;
                    try
                    {
                        double scale = VisualTreeHelper.GetDpi(owner).DpiScaleX;
                        if (scale > 0.25 && scale < 8.0)
                            dpiScale = (float)scale;
                    }
                    catch
                    {
                        dpiScale = 1.0f;
                    }
                }

                if (ownerHwnd != IntPtr.Zero && GetWindowRect(ownerHwnd, out RECT r) && r.Right > r.Left)
                {
                    centerX = (r.Left + r.Right) / 2;
                    centerY = (r.Top + r.Bottom) / 2;
                }
                else
                {
                    WinForms.Screen primary = WinForms.Screen.PrimaryScreen;
                    if (primary != null)
                    {
                        Drawing.Rectangle wa = primary.WorkingArea;
                        centerX = wa.Left + wa.Width / 2;
                        centerY = wa.Top + wa.Height / 2;
                    }
                    else
                    {
                        Rect workArea = SystemParameters.WorkArea;
                        centerX = (int)Math.Round((workArea.Left + workArea.Width * 0.5) * dpiScale);
                        centerY = (int)Math.Round((workArea.Top + workArea.Height * 0.5) * dpiScale);
                    }
                }
            }
            catch
            {
                return new LoadingSplash();
            }

            LoadingSplash previous;
            LoadingSplash next;
            lock (ActiveInstanceLock)
            {
                previous = _activeInstance;
                _activeInstance = null;
            }

            previous?.Dispose();

            next = new LoadingSplash(ownerHwnd, centerX, centerY, dpiScale, title, subtitle, initialDelayMs);
            lock (ActiveInstanceLock)
            {
                if (!next._disposed)
                {
                    _activeInstance = next;
                }
            }

            return next;
        }

        private static void SetWindowOwner(IntPtr hWnd, IntPtr ownerHwnd)
        {
            const int GWLP_HWNDPARENT = -8;
            if (hWnd == IntPtr.Zero)
                return;

            if (IntPtr.Size == 8)
            {
                _ = SetWindowLongPtr64(hWnd, GWLP_HWNDPARENT, ownerHwnd);
            }
            else
            {
                _ = SetWindowLong32(hWnd, GWLP_HWNDPARENT, ownerHwnd.ToInt32());
            }
        }

        private void ReleaseEventRef()
        {
            if (_firstPaintReady == null || _cancelDelayEvent == null)
                return;

            if (Interlocked.Decrement(ref _eventRefCount) == 0)
            {
                _firstPaintReady.Dispose();
                _cancelDelayEvent.Dispose();
            }
        }

        private void RunSplashThread()
        {
            WaitSplashForm localForm = null;
            try
            {
                if (_initialDelayMs > 0 && _cancelDelayEvent.Wait(_initialDelayMs))
                {
                    return;
                }

                lock (_sync)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    localForm = new WaitSplashForm(
                        _ownerHwnd,
                        _initialCenterX,
                        _initialCenterY,
                        _dpiScale,
                        _title,
                        _subtitle);
                    IntPtr hwnd = localForm.EnsureHandleCreated();
                    _form = localForm;
                    _formHwnd = hwnd;
                }

                using (var context = new SplashApplicationContext(localForm))
                {
                    localForm.InitializeVisibilityAndTimer();
                    _firstPaintReady.Set();

                    if (_disposed || localForm.IsCloseRequested || localForm.IsDisposed)
                    {
                        localForm.ForceCloseNow();
                        return;
                    }

                    if (!localForm.IsCurrentlyShown)
                    {
                        // Do not spin a hidden background timer when the app is minimized or unfocused.
                        localForm.ForceCloseNow();
                        return;
                    }

                    WinForms.Application.Run(context);
                }
            }
            catch
            {
                // Ensure background splash failures never crash the application.
            }
            finally
            {
                if (localForm != null)
                {
                    try
                    {
                        localForm.ForceCloseNow();
                    }
                    catch
                    {
                    }
                }

                lock (_sync)
                {
                    _form = null;
                    _formHwnd = IntPtr.Zero;
                }

                try
                {
                    _firstPaintReady?.Set();
                }
                catch
                {
                }

                ReleaseEventRef();
            }
        }

        public void Dispose()
        {
            WaitSplashForm formToClose;
            IntPtr hwndToClose;

            lock (_sync)
            {
                if (_disposed)
                {
                    GC.SuppressFinalize(this);
                    return;
                }

                _disposed = true;
                _cancelDelayEvent?.Set();
                formToClose = _form;
                hwndToClose = _formHwnd;
                _form = null;
                _formHwnd = IntPtr.Zero;
            }

            lock (ActiveInstanceLock)
            {
                if (ReferenceEquals(_activeInstance, this))
                {
                    _activeInstance = null;
                }
            }

            try
            {
                formToClose?.MarkCloseRequested();
                if (hwndToClose != IntPtr.Zero)
                {
                    _ = PostMessage(hwndToClose, WM_USER_CLOSE, IntPtr.Zero, IntPtr.Zero);
                }
            }
            catch
            {
            }
            finally
            {
                ReleaseEventRef();
            }

            GC.SuppressFinalize(this);
        }

        private sealed class SplashApplicationContext : WinForms.ApplicationContext
        {
            private readonly WaitSplashForm _splashForm;

            public SplashApplicationContext(WaitSplashForm form)
                : base(form)
            {
                _splashForm = form;
                _splashForm.Disposed += OnSplashDisposed;
            }

            private void OnSplashDisposed(object sender, EventArgs e)
            {
                ExitThread();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && _splashForm != null)
                {
                    _splashForm.Disposed -= OnSplashDisposed;
                }
                base.Dispose(disposing);
            }
        }

        private sealed class WaitSplashForm : WinForms.Form
        {
            private const uint SWP_NOSIZE = 0x0001;
            private const uint SWP_NOMOVE = 0x0002;
            private const uint SWP_NOACTIVATE = 0x0010;
            private const uint SWP_SHOWWINDOW = 0x0040;
            private const uint SWP_HIDEWINDOW = 0x0080;
            private const uint SWP_NOOWNERZORDER = 0x0200;
            private const int WM_MOUSEACTIVATE = 0x0021;
            private const int MA_NOACTIVATE = 3;

            private static readonly float[] DotAlphas =
            {
                1.00f, 0.85f, 0.71f, 0.58f, 0.46f, 0.35f,
                0.26f, 0.19f, 0.13f, 0.08f, 0.05f, 0.025f
            };

            private readonly IntPtr _ownerHwnd;
            private readonly float _scale;
            private readonly string _title;
            private readonly string _subtitle;
            private readonly WinForms.Timer _timer;
            private readonly Drawing.Pen _borderPen;
            private readonly Drawing.Font _titleFont;
            private readonly Drawing.Font _subFont;
            private readonly Drawing.SolidBrush _titleBrush;
            private readonly Drawing.SolidBrush _subBrush;
            private readonly Drawing.SolidBrush[] _dotBrushes;

            private int _step = 6;
            private bool _currentlyShown;
            private bool _ownerAttached;
            private int _lastLeft;
            private int _lastTop;
            private volatile bool _closeRequested;

            public bool IsCloseRequested => _closeRequested;

            public bool IsCurrentlyShown => _currentlyShown;

            public WaitSplashForm(
                IntPtr ownerHwnd,
                int centerX,
                int centerY,
                float dpiScale,
                string title,
                string subtitle)
            {
                _ownerHwnd = ownerHwnd;
                _scale = Math.Max(1.0f, dpiScale);
                _title = title;
                _subtitle = subtitle;

                AutoScaleMode = WinForms.AutoScaleMode.None;
                FormBorderStyle = WinForms.FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = WinForms.FormStartPosition.Manual;
                BackColor = Drawing.Color.White;
                Cursor = WinForms.Cursors.WaitCursor;

                SetStyle(
                    WinForms.ControlStyles.AllPaintingInWmPaint |
                    WinForms.ControlStyles.UserPaint |
                    WinForms.ControlStyles.OptimizedDoubleBuffer,
                    true);

                int w = (int)Math.Round(296.0f * _scale);
                int h = (int)Math.Round(72.0f * _scale);
                Size = new Drawing.Size(w, h);
                _lastLeft = centerX - w / 2;
                _lastTop = centerY - h / 2;
                Location = new Drawing.Point(_lastLeft, _lastTop);

                _borderPen = new Drawing.Pen(Drawing.Color.FromArgb(156, 156, 156), 1.0f);
                _titleFont = new Drawing.Font("Malgun Gothic", 15.0f * _scale, Drawing.FontStyle.Regular, Drawing.GraphicsUnit.Pixel);
                _subFont = new Drawing.Font("Malgun Gothic", 12.0f * _scale, Drawing.FontStyle.Regular, Drawing.GraphicsUnit.Pixel);
                _titleBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(42, 42, 42));
                _subBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(88, 88, 88));

                _dotBrushes = new Drawing.SolidBrush[12];
                const int baseR = 72, baseG = 101, baseB = 142;
                for (int i = 0; i < 12; i++)
                {
                    float a = DotAlphas[i];
                    int r = (int)Math.Round(255.0f - a * (255.0f - baseR));
                    int g = (int)Math.Round(255.0f - a * (255.0f - baseG));
                    int b = (int)Math.Round(255.0f - a * (255.0f - baseB));
                    _dotBrushes[i] = new Drawing.SolidBrush(Drawing.Color.FromArgb(r, g, b));
                }

                _timer = new WinForms.Timer { Interval = 55 };
                _timer.Tick += Timer_Tick;
            }

            protected override bool ShowWithoutActivation => true;

            protected override WinForms.CreateParams CreateParams
            {
                get
                {
                    const int WS_EX_TOOLWINDOW = 0x00000080;
                    const int WS_EX_NOACTIVATE = 0x08000000;
                    const int CS_DROPSHADOW = 0x00020000;

                    WinForms.CreateParams cp = base.CreateParams;
                    cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                    cp.ClassStyle |= CS_DROPSHADOW;
                    return cp;
                }
            }

            public IntPtr EnsureHandleCreated()
            {
                IntPtr hwnd = Handle;
                if (hwnd != IntPtr.Zero && _ownerHwnd != IntPtr.Zero && IsWindow(_ownerHwnd))
                {
                    SetWindowOwner(hwnd, _ownerHwnd);
                    _ownerAttached = true;
                }
                return hwnd;
            }

            public void MarkCloseRequested()
            {
                _closeRequested = true;
            }

            public void InitializeVisibilityAndTimer()
            {
                if (_closeRequested || IsDisposed)
                    return;

                if (ShouldBeVisible())
                {
                    ComputeTargetPosition(out int nx, out int ny);
                    _lastLeft = nx;
                    _lastTop = ny;
                    _currentlyShown = true;
                    _ = SetWindowPos(
                        Handle,
                        IntPtr.Zero,
                        nx,
                        ny,
                        Width,
                        Height,
                        SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);
                    Invalidate();
                    Update();

                    if (!_closeRequested && !IsDisposed)
                    {
                        _timer.Start();
                    }
                }
                else
                {
                    _currentlyShown = false;
                    _timer.Stop();
                }
            }

            public void ForceCloseNow()
            {
                _closeRequested = true;
                _timer.Stop();

                if (!IsDisposed)
                {
                    if (IsHandleCreated)
                    {
                        if (_currentlyShown)
                        {
                            _currentlyShown = false;
                            try
                            {
                                _ = SetWindowPos(
                                    Handle,
                                    IntPtr.Zero,
                                    0,
                                    0,
                                    0,
                                    0,
                                    SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_NOMOVE | SWP_NOSIZE | SWP_HIDEWINDOW);
                            }
                            catch
                            {
                            }
                        }

                        if (_ownerAttached)
                        {
                            _ownerAttached = false;
                            try
                            {
                                SetWindowOwner(Handle, IntPtr.Zero);
                            }
                            catch
                            {
                            }
                        }
                    }

                    Dispose();
                }
            }

            protected override void WndProc(ref WinForms.Message m)
            {
                if (m.Msg == WM_USER_CLOSE)
                {
                    ForceCloseNow();
                    return;
                }

                if (m.Msg == WM_MOUSEACTIVATE)
                {
                    m.Result = new IntPtr(MA_NOACTIVATE);
                    return;
                }

                base.WndProc(ref m);
            }

            private void Timer_Tick(object sender, EventArgs e)
            {
                if (_closeRequested)
                {
                    ForceCloseNow();
                    return;
                }

                UpdatePositionAndVisibility();
                if (_currentlyShown)
                {
                    _step = (_step + 1) % 12;
                    Invalidate();
                }
            }

            private bool ShouldBeVisible()
            {
                if (_closeRequested || IsDisposed)
                    return false;

                if (_ownerHwnd != IntPtr.Zero && (!IsWindow(_ownerHwnd) || IsIconic(_ownerHwnd)))
                    return false;

                IntPtr fg = GetForegroundWindow();
                if (fg == IntPtr.Zero)
                    return false;

                if (fg == _ownerHwnd || (IsHandleCreated && fg == Handle))
                    return true;

                _ = GetWindowThreadProcessId(fg, out uint fgPid);
                return fgPid == CurrentProcessId;
            }

            private void ComputeTargetPosition(out int nx, out int ny)
            {
                if (_ownerHwnd != IntPtr.Zero && GetWindowRect(_ownerHwnd, out RECT r) && r.Right > r.Left)
                {
                    int cx = (r.Left + r.Right) / 2;
                    int cy = (r.Top + r.Bottom) / 2;
                    nx = cx - Width / 2;
                    ny = cy - Height / 2;
                }
                else
                {
                    nx = _lastLeft;
                    ny = _lastTop;
                }
            }

            private void UpdatePositionAndVisibility()
            {
                if (_ownerHwnd != IntPtr.Zero && !IsWindow(_ownerHwnd))
                {
                    ForceCloseNow();
                    return;
                }

                if (!ShouldBeVisible())
                {
                    // Stop the 55ms timer immediately once hidden so no CPU ticks are wasted in background.
                    _timer.Stop();
                    if (_currentlyShown)
                    {
                        _currentlyShown = false;
                        _ = SetWindowPos(
                            Handle,
                            IntPtr.Zero,
                            0,
                            0,
                            0,
                            0,
                            SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_NOMOVE | SWP_NOSIZE | SWP_HIDEWINDOW);
                    }
                    ForceCloseNow();
                    return;
                }

                ComputeTargetPosition(out int nx, out int ny);
                if (nx != _lastLeft || ny != _lastTop || !_currentlyShown)
                {
                    _lastLeft = nx;
                    _lastTop = ny;
                    _currentlyShown = true;
                    _ = SetWindowPos(
                        Handle,
                        IntPtr.Zero,
                        nx,
                        ny,
                        0,
                        0,
                        SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_NOSIZE | SWP_SHOWWINDOW);
                }
            }

            protected override void OnPaint(WinForms.PaintEventArgs e)
            {
                Drawing.Graphics g = e.Graphics;
                g.Clear(Drawing.Color.White);

                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                float cx = 39.0f * _scale;
                float cy = Height * 0.5f;
                float ringR = 14.5f * _scale;
                float dotD = 4.6f * _scale;
                float dotR = dotD * 0.5f;

                for (int i = 0; i < 12; i++)
                {
                    double angle = (i * 30.0 - 90.0) * Math.PI / 180.0;
                    float dx = cx + (float)(Math.Cos(angle) * ringR) - dotR;
                    float dy = cy + (float)(Math.Sin(angle) * ringR) - dotR;
                    int age = (_step - i + 12) % 12;
                    g.FillEllipse(_dotBrushes[age], dx, dy, dotD, dotD);
                }

                float textX = 72.0f * _scale;
                Drawing.SizeF titleSize = g.MeasureString(_title, _titleFont);
                Drawing.SizeF subSize = g.MeasureString(_subtitle, _subFont);
                float gap = 2.0f * _scale;
                float totalTextH = titleSize.Height + gap + subSize.Height;
                float startY = (Height - totalTextH) * 0.5f;

                g.DrawString(_title, _titleFont, _titleBrush, textX, startY);
                g.DrawString(_subtitle, _subFont, _subBrush, textX + (0.5f * _scale), startY + titleSize.Height + gap);

                g.SmoothingMode = SmoothingMode.None;
                g.PixelOffsetMode = PixelOffsetMode.Default;
                g.DrawRectangle(_borderPen, 0, 0, Width - 1, Height - 1);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _timer.Stop();
                    _timer.Tick -= Timer_Tick;
                    _timer.Dispose();
                    _borderPen.Dispose();
                    _titleFont.Dispose();
                    _subFont.Dispose();
                    _titleBrush.Dispose();
                    _subBrush.Dispose();
                    for (int i = 0; i < _dotBrushes.Length; i++)
                    {
                        _dotBrushes[i]?.Dispose();
                    }
                }
                base.Dispose(disposing);
            }
        }
    }
}
