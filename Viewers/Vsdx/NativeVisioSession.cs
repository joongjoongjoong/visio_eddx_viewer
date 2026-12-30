using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms.Integration;
using System.Windows.Threading;
using EddxViewer.Shared;

namespace EddxViewer.Viewers.Vsdx
{
    /// <summary>
    /// Immutable snapshot of an active Native Visio session used to restore the previous document
    /// cleanly when loading a new file fails.
    /// </summary>
    public readonly struct NativeVisioSnapshot : IEquatable<NativeVisioSnapshot>
    {
        public bool IsActive { get; }
        public string FilePath { get; }
        public string Clsid { get; }
        public int ActivePageZeroBased { get; }

        public NativeVisioSnapshot(bool isActive, string filePath, string clsid, int activePageZeroBased)
        {
            IsActive = isActive;
            FilePath = filePath;
            Clsid = clsid;
            ActivePageZeroBased = activePageZeroBased;
        }

        public bool Equals(NativeVisioSnapshot other)
        {
            return IsActive == other.IsActive &&
                   ActivePageZeroBased == other.ActivePageZeroBased &&
                   string.Equals(FilePath, other.FilePath, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(Clsid, other.Clsid, StringComparison.OrdinalIgnoreCase);
        }

        public override bool Equals(object obj)
        {
            return obj is NativeVisioSnapshot other && Equals(other);
        }

        public override int GetHashCode()
        {
            int hash = IsActive ? 1 : 0;
            hash = (hash * 397) ^ ActivePageZeroBased;
            if (!string.IsNullOrEmpty(FilePath))
                hash = (hash * 397) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(FilePath);
            if (!string.IsNullOrEmpty(Clsid))
                hash = (hash * 397) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(Clsid);
            return hash;
        }

        public static bool operator ==(NativeVisioSnapshot left, NativeVisioSnapshot right) => left.Equals(right);

        public static bool operator !=(NativeVisioSnapshot left, NativeVisioSnapshot right) => !left.Equals(right);
    }

    /// <summary>
    /// Unified IDiagramSession implementation hosting the 64-bit MS Visio Viewer ActiveX control
    /// inside a XAML-owned WindowsFormsHost (ARCH-01, STAB-05).
    /// </summary>
    public sealed class NativeVisioSession : IDiagramSession
    {
        private readonly WindowsFormsHost _host;
        private readonly Dispatcher _dispatcher;

        private VisioAxControl _control;
        private string _clsid;
        private bool _isWindowActive = true;
        private bool _disposed;

        public bool IsActive { get; private set; }

        public bool UsesWpfViewport => false;

        internal DocumentVersion SourceVersion { get; private set; }
        public string CurrentFilePath { get; private set; }

        public string FilePath => CurrentFilePath;

        public string LastErrorMessage { get; private set; }

        public int PageCount { get; private set; }

        public int ActivePageZeroBased { get; private set; }

        public int ActivePageIndex
        {
            get
            {
                SyncLivePageStateFromControl();
                return ActivePageZeroBased;
            }
        }

        public event Action<bool> StateChanged;
        public event Action<DiagramShortcutCommand> ShortcutCommandRequested;
        public event Action<string> FileDropped;

        public NativeVisioSession(WindowsFormsHost host, Dispatcher dispatcher)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        }

        public NativeVisioSnapshot CaptureSnapshot()
        {
            if (!IsActive || string.IsNullOrEmpty(CurrentFilePath) || string.IsNullOrEmpty(_clsid))
                return default;

            SyncLivePageStateFromControl();
            return new NativeVisioSnapshot(true, CurrentFilePath, _clsid, ActivePageZeroBased);
        }

        public bool TryLoad(string filePath, string clsid)
        {
            LastErrorMessage = null;

            if (_disposed ||
                string.IsNullOrEmpty(clsid) ||
                string.IsNullOrWhiteSpace(filePath) ||
                !File.Exists(filePath) ||
                !DiagramViewerDispatcher.IsVisioFile(filePath))
            {
                return false;
            }

            bool wasActive = IsActive;
            bool wasHostVisible = _host.Visibility == Visibility.Visible;

            try
            {
                var version = new DocumentVersion(filePath);
                EnsureControl(clsid);

                _host.Visibility = Visibility.Visible;
                _host.UpdateLayout();

                if (!_control.LoadDocument(filePath))
                {
                    LastErrorMessage = "VVIEWER.DLL ActiveX 컨트롤에서 문서를 열지 못했습니다.";

                    if (!_control.IsDocumentLoaded)
                    {
                        IsActive = false;
                        CurrentFilePath = null;
                        PageCount = 0;
                        ActivePageZeroBased = 0;
                    }
                    else
                    {
                        IsActive = wasActive;
                    }

                    if (!IsActive)
                    {
                        _host.Visibility = Visibility.Collapsed;
                        _control.SetSyncActive(false);
                    }
                    else
                    {
                        _host.Visibility = wasHostVisible ? Visibility.Visible : Visibility.Collapsed;
                        _control.SetSyncActive(_isWindowActive);
                    }

                    return false;
                }

                version.Validate();
                SourceVersion = version;
                IsActive = true;
                CurrentFilePath = filePath;
                PageCount = Math.Max(1, _control.PageCount);
                int curOneBased = Math.Max(1, Math.Min(PageCount, _control.CurrentPageIndex));
                ActivePageZeroBased = curOneBased - 1;
                _control.SetSyncActive(_isWindowActive);
                return true;
            }
            catch (Exception ex)
            {
                LastErrorMessage = ex.Message;
                AppLogger.LogWarning("NativeVisioSession.TryLoad", $"ActiveX load failed for '{filePath}': {ex.Message}");
                IsActive = false;
                CurrentFilePath = null;
                PageCount = 0;
                ActivePageZeroBased = 0;
                _host.Visibility = Visibility.Collapsed;
                _control?.SetSyncActive(false);
                return false;
            }
        }

        public bool TryRestore(NativeVisioSnapshot snapshot)
        {
            if (_disposed || !snapshot.IsActive || string.IsNullOrEmpty(snapshot.FilePath) || !File.Exists(snapshot.FilePath))
                return false;

            if (!TryLoad(snapshot.FilePath, snapshot.Clsid))
                return false;

            if (snapshot.ActivePageZeroBased >= 0 &&
                snapshot.ActivePageZeroBased < PageCount &&
                ActivePageZeroBased != snapshot.ActivePageZeroBased)
            {
                _ = SelectPage(snapshot.ActivePageZeroBased);
            }

            return true;
        }

        public void ActivateHost()
        {
            if (!_disposed && IsActive)
            {
                _host.Visibility = Visibility.Visible;
                _control?.SetSyncActive(_isWindowActive);
            }
        }

        public void DeactivateHost()
        {
            Deactivate();
        }

        public void Deactivate()
        {
            if (IsActive)
            {
                IsActive = false;
                CurrentFilePath = null;
                PageCount = 0;
                ActivePageZeroBased = 0;
                _control?.UnloadDocument();
            }

            _control?.SetSyncActive(false);

            if (!_disposed)
            {
                _host.Visibility = Visibility.Collapsed;
            }
        }

        public void OnWindowActivityChanged(bool isWindowActiveAndVisible)
        {
            _isWindowActive = isWindowActiveAndVisible;
            _control?.SetSyncActive(isWindowActiveAndVisible && IsActive);
        }

        public IReadOnlyList<string> GetPageNames()
        {
            if (!IsActive || _control == null || PageCount <= 0)
                return Array.Empty<string>();

            var names = new string[PageCount];
            for (int i = 0; i < PageCount; i++)
            {
                string pageName = _control.GetPageName(i + 1);
                names[i] = string.IsNullOrWhiteSpace(pageName)
                    ? "Page-" + (i + 1).ToString(CultureInfo.InvariantCulture)
                    : pageName;
            }
            return names;
        }

        public int GetRecommendedSplashDelayMs(int pageIndex)
        {
            if (!IsActive || pageIndex < 0 || pageIndex >= PageCount || pageIndex == ActivePageZeroBased)
                return -1;

            return 120;
        }

        public Task<object> PreparePageAsync(int pageIndex, CancellationToken cancellationToken)
        {
            return Task.FromResult<object>(null);
        }

        public bool ApplyPage(int pageIndex, object preparedState)
        {
            return SelectPage(pageIndex);
        }

        public bool SelectPage(int zeroBasedIndex)
        {
            if (!IsActive || _control == null)
                return false;

            SyncLivePageStateFromControl();

            if (zeroBasedIndex < 0 || zeroBasedIndex >= PageCount)
                return false;

            if (ActivePageZeroBased == zeroBasedIndex)
                return true;

            if (!_control.TrySetCurrentPageIndex(zeroBasedIndex + 1))
                return false;

            ActivePageZeroBased = zeroBasedIndex;
            return true;
        }

        private void SyncLivePageStateFromControl()
        {
            if (_disposed ||
                !IsActive ||
                _control == null ||
                !_control.IsDocumentLoaded ||
                !_control.IsHandleCreated ||
                !_dispatcher.CheckAccess())
            {
                return;
            }

            int liveCount = _control.PageCount;
            if (liveCount <= 0)
                return;

            PageCount = liveCount;
            int liveOneBased = Math.Max(1, Math.Min(liveCount, _control.CurrentPageIndex));
            ActivePageZeroBased = liveOneBased - 1;
        }

        public void FitToWindow()
        {
            if (IsActive && _control != null)
            {
                _control.FitToWindow();
            }
        }

        public void ZoomBy(double factor)
        {
            if (IsActive && _control != null)
            {
                _control.ZoomBy(factor);
            }
        }

        public bool HandleExternalMouseWheel(int screenX, int screenY, int wheelDelta)
        {
            return IsActive && _control != null && _control.HandleExternalMouseWheel(screenX, screenY, wheelDelta);
        }

        public string FormatWindowTitle(string defaultTitle)
        {
            if (!IsActive || string.IsNullOrEmpty(CurrentFilePath))
                return defaultTitle;

            return $"{Path.GetFileName(CurrentFilePath)} [VISIO Native] - {defaultTitle}";
        }

        public string FormatStatusText()
        {
            if (!IsActive || _control == null)
                return string.Empty;

            int zoomPct = _control.GetZoomPercent();
            string zoomLabel = zoomPct > 0
                ? zoomPct.ToString(CultureInfo.InvariantCulture) + "%"
                : "화면 맞춤";
            return string.Format(
                CultureInfo.InvariantCulture,
                "VISIO (MS Native)  |  페이지 {0} / {1}  |  {2}",
                ActivePageZeroBased + 1,
                PageCount,
                zoomLabel);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                GC.SuppressFinalize(this);
                return;
            }

            _disposed = true;
            IsActive = false;
            CurrentFilePath = null;
            PageCount = 0;
            ActivePageZeroBased = 0;

            StateChanged = null;
            ShortcutCommandRequested = null;
            FileDropped = null;

            // Only detach _host.Child and dispose _control; NEVER call _host.Dispose() on XAML-owned WindowsFormsHost (STAB-05).
            DisposeControlOnly();
            GC.SuppressFinalize(this);
        }

        private void EnsureControl(string clsid)
        {
            if (_control != null &&
                !_control.IsDisposed &&
                ReferenceEquals(_host.Child, _control) &&
                string.Equals(_clsid, clsid, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            DisposeControlOnly();

            VisioAxControl ctrl = null;
            try
            {
                ctrl = new VisioAxControl(clsid);
                ctrl.PageOrViewChanged += OnControlPageOrViewChanged;
                ctrl.ShortcutCommandRequested += OnControlShortcutCommandRequested;
                ctrl.FileDropped += OnControlFileDropped;
                _host.Child = ctrl;

                _control = ctrl;
                _clsid = clsid;
            }
            catch
            {
                try
                {
                    if (ReferenceEquals(_host.Child, ctrl))
                    {
                        _host.Child = null;
                    }
                }
                catch
                {
                }

                if (ctrl != null)
                {
                    ctrl.PageOrViewChanged -= OnControlPageOrViewChanged;
                    ctrl.ShortcutCommandRequested -= OnControlShortcutCommandRequested;
                    ctrl.FileDropped -= OnControlFileDropped;
                    try
                    {
                        ctrl.Dispose();
                    }
                    catch
                    {
                    }
                }

                _control = null;
                _clsid = null;
                throw;
            }
        }

        private void DisposeControlOnly()
        {
            VisioAxControl ctrl = _control;
            _control = null;
            _clsid = null;

            try
            {
                if (ctrl != null)
                {
                    ctrl.PageOrViewChanged -= OnControlPageOrViewChanged;
                    ctrl.ShortcutCommandRequested -= OnControlShortcutCommandRequested;
                    ctrl.FileDropped -= OnControlFileDropped;
                    ctrl.UnloadDocument();

                    if (ReferenceEquals(_host.Child, ctrl))
                    {
                        _host.Child = null;
                    }

                    ctrl.Dispose();
                }
                else if (_host.Child != null)
                {
                    _host.Child = null;
                }
            }
            catch (Exception ex)
            {
                AppLogger.LogWarning("NativeVisioSession.DisposeControlOnly", $"Cleanup warning: {ex.Message}");
            }
        }

        private void OnControlPageOrViewChanged()
        {
            if (_disposed)
                return;

            if (!_dispatcher.CheckAccess())
            {
                _ = _dispatcher.BeginInvoke(new Action(OnControlPageOrViewChanged));
                return;
            }

            if (_disposed || !IsActive || _control == null)
                return;

            bool pageCountChanged = false;
            int newCount = Math.Max(1, _control.PageCount);
            if (newCount != PageCount)
            {
                PageCount = newCount;
                pageCountChanged = true;
            }

            ActivePageZeroBased = Math.Max(0, Math.Min(PageCount - 1, _control.CurrentPageIndex - 1));
            StateChanged?.Invoke(pageCountChanged);
        }

        private void OnControlShortcutCommandRequested(DiagramShortcutCommand command)
        {
            if (_disposed || command == DiagramShortcutCommand.None)
                return;

            _ = _dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_disposed)
                {
                    ShortcutCommandRequested?.Invoke(command);
                }
            }));
        }

        private void OnControlFileDropped(string filePath)
        {
            if (_disposed || string.IsNullOrWhiteSpace(filePath))
                return;

            _ = _dispatcher.BeginInvoke(
                new Action(() =>
                {
                    if (!_disposed)
                    {
                        FileDropped?.Invoke(filePath);
                    }
                }),
                DispatcherPriority.Background);
        }
    }
}
