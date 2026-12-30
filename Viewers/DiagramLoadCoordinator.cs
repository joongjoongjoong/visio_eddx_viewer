using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms.Integration;
using System.Windows.Threading;
using EddxViewer.Shared;
using EddxViewer.UI;
using EddxViewer.Viewers.Vsdx;

namespace EddxViewer.Viewers
{
    /// <summary>
    /// Reusable dedicated background STA worker running a WPF Dispatcher loop so repeated document
    /// and page renders incur zero per-call Thread/Dispatcher creation overhead and drain WPF freezable
    /// cleanup items cleanly between renders (PERF-07).
    /// </summary>
    public sealed class StaRenderWorker : IDisposable
    {
        private readonly ManualResetEventSlim _readyEvent = new ManualResetEventSlim(false);
        private Dispatcher _workerDispatcher;
        private Exception _startupError;
        private volatile bool _disposed;

        public StaRenderWorker()
        {
            var thread = new Thread(WorkerThreadMain)
            {
                Name = "DiagramStaRenderWorker",
                IsBackground = true
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            _readyEvent.Wait();

            if (_startupError != null)
            {
                throw new InvalidOperationException("Failed to initialize background STA render worker.", _startupError);
            }
        }

        private void WorkerThreadMain()
        {
            try
            {
                _workerDispatcher = Dispatcher.CurrentDispatcher;
                _readyEvent.Set();
                Dispatcher.Run();
            }
            catch (Exception ex)
            {
                _startupError = ex;
                _readyEvent.Set();
            }
        }

        public Task<T> RunAsync<T>(Func<T> work, CancellationToken cancellationToken = default)
        {
            if (work == null)
                throw new ArgumentNullException(nameof(work));

            if (_disposed)
                throw new ObjectDisposedException(nameof(StaRenderWorker));

            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled<T>(cancellationToken);

            Dispatcher dispatcher = _workerDispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                throw new ObjectDisposedException(nameof(StaRenderWorker));

            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationTokenRegistration registration = default;

            if (cancellationToken.CanBeCanceled)
            {
                registration = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            }

            try
            {
                _ = dispatcher.BeginInvoke(
                    DispatcherPriority.Normal,
                    new Action(() =>
                    {
                        using (registration)
                        {
                            if (_disposed)
                            {
                                tcs.TrySetCanceled();
                                return;
                            }

                            if (cancellationToken.IsCancellationRequested)
                            {
                                tcs.TrySetCanceled(cancellationToken);
                                return;
                            }

                            try
                            {
                                T result = RenderJob.Run(work, cancellationToken);
                                if (_disposed || cancellationToken.IsCancellationRequested)
                                {
                                    if (cancellationToken.IsCancellationRequested)
                                        tcs.TrySetCanceled(cancellationToken);
                                    else
                                        tcs.TrySetCanceled();

                                    DisposeIfNeeded(result);
                                    return;
                                }

                                if (!tcs.TrySetResult(result))
                                {
                                    DisposeIfNeeded(result);
                                }
                            }
                            catch (OperationCanceledException oce)
                            {
                                if (oce.CancellationToken.IsCancellationRequested)
                                    tcs.TrySetCanceled(oce.CancellationToken);
                                else if (cancellationToken.IsCancellationRequested)
                                    tcs.TrySetCanceled(cancellationToken);
                                else
                                    tcs.TrySetCanceled();
                            }
                            catch (Exception ex)
                            {
                                tcs.TrySetException(ex);
                            }
                        }
                    }));
            }
            catch
            {
                registration.Dispose();
                throw;
            }

            return tcs.Task;
        }

        private static void DisposeIfNeeded<T>(T value)
        {
            if (value is IDisposable disposable)
            {
                try
                {
                    disposable.Dispose();
                }
                catch
                {
                }
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                GC.SuppressFinalize(this);
                return;
            }

            _disposed = true;
            Dispatcher dispatcher = _workerDispatcher;
            _workerDispatcher = null;

            if (dispatcher != null && !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
            {
                try
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
                }
                catch
                {
                }
            }

            _readyEvent.Dispose();
            GC.SuppressFinalize(this);
        }
    }

    public sealed class DiagramLoadResult
    {
        public bool Succeeded { get; }
        public bool IsCanceled { get; }
        public IDiagramSession ActiveSession { get; }
        public bool InitialPageAlreadyApplied { get; }
        public Exception LoadException { get; }

        private DiagramLoadResult(
            bool succeeded,
            bool isCanceled,
            IDiagramSession activeSession,
            bool initialPageAlreadyApplied,
            Exception loadException)
        {
            Succeeded = succeeded;
            IsCanceled = isCanceled;
            ActiveSession = activeSession;
            InitialPageAlreadyApplied = initialPageAlreadyApplied;
            LoadException = loadException;
        }

        public static DiagramLoadResult Success(IDiagramSession session, bool initialPageAlreadyApplied)
        {
            return new DiagramLoadResult(true, false, session, initialPageAlreadyApplied, null);
        }

        public static DiagramLoadResult Canceled(IDiagramSession retainedSession)
        {
            return new DiagramLoadResult(false, true, retainedSession, true, null);
        }

        public static DiagramLoadResult Failure(Exception loadException, IDiagramSession restoredSession)
        {
            return new DiagramLoadResult(false, false, restoredSession, true, loadException);
        }
    }

    /// <summary>
    /// Coordinates loading .eddx and .vsdx via the managed WPF vector renderer by default,
    /// switching to 64-bit Native Visio ActiveX (VVIEWER.DLL) on demand for .vsdx files,
    /// with atomic session transitions and snapshot/restore on failure (ARCH-01).
    /// </summary>
    public sealed class DiagramLoadCoordinator : IDisposable
    {
        private readonly NativeVisioSession _nativeSession;
        private readonly VectorDiagramHost _vectorHost;
        private readonly FrameworkElement _pageSurface;
        private readonly DiagramViewportController _viewport;
        private readonly Dispatcher _uiDispatcher;
        private readonly StaRenderWorker _renderWorker;

        private WpfDiagramSession _ownedWpfSession;
        private bool _disposed;

        internal static bool ShouldShowNativeVisioButton(IDiagramSession session)
        {
            return session != null &&
                   session.IsActive &&
                   DiagramViewerDispatcher.IsVisioFile(session.FilePath);
        }

        internal static string GetNativeVisioUnavailableMessage(NativeVisioResolveKind kind)
        {
            switch (kind)
            {
                case NativeVisioResolveKind.UnavailableOnly32BitInstalled:
                    return "32비트 Microsoft Visio Viewer만 설치되어 있습니다. 64비트 Microsoft Visio Viewer(VVIEWER.DLL)가 필요합니다.";
                default:
                    return "64비트 Microsoft Visio Viewer(VVIEWER.DLL)가 설치되어 있지 않거나 사용할 수 없는 상태입니다.";
            }
        }

        public event Action<DiagramShortcutCommand> ShortcutCommandRequested
        {
            add => _nativeSession.ShortcutCommandRequested += value;
            remove => _nativeSession.ShortcutCommandRequested -= value;
        }

        public event Action<string> FileDropped
        {
            add => _nativeSession.FileDropped += value;
            remove => _nativeSession.FileDropped -= value;
        }

        public DiagramLoadCoordinator(
            WindowsFormsHost nativeVisioHost,
            VectorDiagramHost vectorHost,
            FrameworkElement pageSurface,
            DiagramViewportController viewport,
            Dispatcher uiDispatcher)
        {
            _vectorHost = vectorHost ?? throw new ArgumentNullException(nameof(vectorHost));
            _pageSurface = pageSurface ?? throw new ArgumentNullException(nameof(pageSurface));
            _viewport = viewport ?? throw new ArgumentNullException(nameof(viewport));
            _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
            _nativeSession = new NativeVisioSession(nativeVisioHost, uiDispatcher);
            _renderWorker = new StaRenderWorker();
        }

        internal Task<T> RunOnRenderWorkerAsync<T>(Func<T> work, CancellationToken cancellationToken)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(DiagramLoadCoordinator));

            return _renderWorker.RunAsync(work, cancellationToken);
        }

        public async Task<DiagramLoadResult> LoadAsync(
            string filePath,
            IDiagramSession currentSession,
            Window splashOwner,
            double pixelsPerDip,
            Func<bool> isCurrentRequest,
            CancellationToken cancellationToken,
            int? preferredPageIndex = null)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(DiagramLoadCoordinator));

            Func<bool> checkCurrent = isCurrentRequest ?? (() => true);
            NativeVisioSnapshot previousVisioSnapshot = _nativeSession.CaptureSnapshot();
            var previousWpfSession = currentSession as WpfDiagramSession;
            LoadingSplash splash = null;

            try
            {
                if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                    throw new FileNotFoundException("파일을 찾을 수 없습니다.", filePath);

                if (!DiagramViewerDispatcher.IsSupportedFile(filePath))
                {
                    string ext = Path.GetExtension(filePath);
                    throw new NotSupportedException(
                        $"지원하지 않는 파일 형식입니다: {ext}\n지원 형식: {DiagramViewerDispatcher.SupportedExtensionsDisplay}");
                }

                // Flush pending WPF render (e.g. closed OpenFileDialog region) before loading starts.
                await _uiDispatcher.InvokeAsync(() => { }, DispatcherPriority.Render, cancellationToken);
                if (!checkCurrent() || cancellationToken.IsCancellationRequested)
                {
                    return DiagramLoadResult.Canceled(currentSession);
                }

                splash = splashOwner != null ? LoadingSplash.Show(splashOwner, initialDelayMs: 80) : null;

                var native = currentSession as NativeVisioSession;
                var tabs = preferredPageIndex.HasValue && native != null &&
                    string.Equals(native.FilePath, filePath, StringComparison.OrdinalIgnoreCase)
                    ? native.GetPageNames() : null;
                var nativeVersion = native?.SourceVersion;
                DiagramViewDocument doc = await _renderWorker.RunAsync(() =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    RenderResourceCache.ClearDocumentCaches();
                    if (tabs != null) nativeVersion?.Validate();
                    DiagramViewDocument loadedDoc = tabs == null
                        ? DiagramViewerDispatcher.Load(filePath, pixelsPerDip, cancellationToken)
                        : VsdxDiagramViewer.LoadForTabs(filePath, pixelsPerDip, cancellationToken, tabs);
                    try
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (loadedDoc.Pages.Count > 0)
                        {
                            int targetIdx = preferredPageIndex ?? loadedDoc.ActivePageIndex;
                            int activeIdx = Math.Max(0, Math.Min(loadedDoc.Pages.Count - 1, targetIdx));
                            loadedDoc.ActivePageIndex = activeIdx;
                            cancellationToken.ThrowIfCancellationRequested();
                            _ = loadedDoc.Pages[activeIdx].GetOrRenderDrawing();
                        }
                        cancellationToken.ThrowIfCancellationRequested();
                        return loadedDoc;
                    }
                    catch
                    {
                        loadedDoc.Dispose();
                        throw;
                    }
                }, cancellationToken);

                if (!checkCurrent() || cancellationToken.IsCancellationRequested)
                {
                    doc.Dispose();
                    IDiagramSession restored = checkCurrent()
                        ? RestorePreviousSession(previousVisioSnapshot, previousWpfSession)
                        : currentSession;
                    return DiagramLoadResult.Canceled(restored);
                }

                _nativeSession.DeactivateHost();

                if (previousWpfSession != null)
                {
                    if (ReferenceEquals(_ownedWpfSession, previousWpfSession))
                    {
                        _ownedWpfSession = null;
                    }
                    previousWpfSession.DeactivateHost();
                    previousWpfSession.Dispose();
                }

                var wpfSession = new WpfDiagramSession(doc, _vectorHost, _pageSurface, _viewport, _renderWorker);
                _ownedWpfSession = wpfSession;
                wpfSession.ActivateHost();
                AppLogger.LogInfo("DiagramLoadCoordinator", $"Loaded diagram via managed {doc.FormatName} viewer: '{filePath}'");
                return DiagramLoadResult.Success(wpfSession, initialPageAlreadyApplied: false);
            }
            catch (OperationCanceledException)
            {
                IDiagramSession restored = checkCurrent()
                    ? RestorePreviousSession(previousVisioSnapshot, previousWpfSession)
                    : currentSession;
                return DiagramLoadResult.Canceled(restored);
            }
            catch (Exception ex)
            {
                AppLogger.LogError("DiagramLoadCoordinator.LoadAsync", ex, $"Failed loading '{filePath}'.");
                IDiagramSession restored = checkCurrent()
                    ? RestorePreviousSession(previousVisioSnapshot, previousWpfSession)
                    : currentSession;
                return DiagramLoadResult.Failure(ex, restored);
            }
            finally
            {
                splash?.Dispose();
            }
        }

        public async Task<DiagramLoadResult> LoadNativeVisioAsync(
            string filePath,
            int? preferredPageIndex,
            IDiagramSession currentSession,
            Window splashOwner,
            Func<bool> isCurrentRequest,
            CancellationToken cancellationToken)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(DiagramLoadCoordinator));

            Func<bool> checkCurrent = isCurrentRequest ?? (() => true);
            NativeVisioSnapshot previousVisioSnapshot = _nativeSession.CaptureSnapshot();
            var previousWpfSession = currentSession as WpfDiagramSession;

            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return DiagramLoadResult.Failure(
                    new FileNotFoundException("원본 파일을 찾을 수 없습니다.", filePath),
                    currentSession);
            }

            if (!DiagramViewerDispatcher.IsVisioFile(filePath))
            {
                return DiagramLoadResult.Failure(
                    new NotSupportedException("VSDX 파일만 Native 뷰어로 열 수 있습니다."),
                    currentSession);
            }

            NativeVisioResolution resolved = NativeVisioRegistryResolver.Resolve64Bit();
            if (resolved.Kind != NativeVisioResolveKind.InProcess || string.IsNullOrEmpty(resolved.Clsid))
            {
                string unavailableMsg = GetNativeVisioUnavailableMessage(resolved.Kind);
                AppLogger.LogWarning("DiagramLoadCoordinator.LoadNativeVisioAsync", unavailableMsg);
                return DiagramLoadResult.Failure(new InvalidOperationException(unavailableMsg), currentSession);
            }

            LoadingSplash splash = null;
            try
            {
                await _uiDispatcher.InvokeAsync(() => { }, DispatcherPriority.Render, cancellationToken);
                if (!checkCurrent() || cancellationToken.IsCancellationRequested)
                {
                    return DiagramLoadResult.Canceled(currentSession);
                }

                splash = splashOwner != null ? LoadingSplash.Show(splashOwner, initialDelayMs: 0) : null;

                if (!_nativeSession.TryLoad(filePath, resolved.Clsid))
                {
                    string detail = !string.IsNullOrWhiteSpace(_nativeSession.LastErrorMessage)
                        ? _nativeSession.LastErrorMessage
                        : "VVIEWER.DLL ActiveX 컨트롤에서 문서를 열지 못했습니다.";
                    AppLogger.LogWarning(
                        "DiagramLoadCoordinator.LoadNativeVisioAsync",
                        $"Native Visio ActiveX load returned false for '{filePath}': {detail}");

                    _nativeSession.DeactivateHost();
                    if (previousWpfSession != null && previousWpfSession.IsActive)
                    {
                        previousWpfSession.ActivateHost();
                    }

                    return DiagramLoadResult.Failure(new InvalidOperationException(detail), currentSession);
                }

                if (!checkCurrent() || cancellationToken.IsCancellationRequested)
                {
                    _nativeSession.DeactivateHost();
                    IDiagramSession restored = checkCurrent()
                        ? RestorePreviousSession(previousVisioSnapshot, previousWpfSession)
                        : currentSession;
                    return DiagramLoadResult.Canceled(restored);
                }

                if (preferredPageIndex.HasValue && _nativeSession.PageCount > 0)
                {
                    int targetPageIndex = preferredPageIndex.Value;
                    if (previousWpfSession != null && string.Equals(previousWpfSession.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
                    {
                        var source = previousWpfSession.GetPage(targetPageIndex);
                        source?.SourceVersion?.Validate();
                        var names = _nativeSession.GetPageNames();
                        targetPageIndex = -1;
                        for (int i = 0; i < names.Count; i++)
                        {
                            if (!string.Equals(names[i], source?.Name, StringComparison.OrdinalIgnoreCase)) continue;
                            if (targetPageIndex >= 0)
                                throw new InvalidOperationException("동일한 이름의 Native 탭이 여러 개 있습니다.");
                            targetPageIndex = i;
                        }
                    }
                    if (targetPageIndex < 0 || targetPageIndex >= _nativeSession.PageCount ||
                        (_nativeSession.ActivePageIndex != targetPageIndex && !_nativeSession.SelectPage(targetPageIndex)))
                        throw new InvalidOperationException("Native에서 같은 페이지를 찾지 못했습니다.");
                }

                if (previousWpfSession != null)
                {
                    if (ReferenceEquals(_ownedWpfSession, previousWpfSession))
                    {
                        _ownedWpfSession = null;
                    }
                    previousWpfSession.DeactivateHost();
                    previousWpfSession.Dispose();
                }
                else
                {
                    _pageSurface.Visibility = Visibility.Collapsed;
                }

                RenderResourceCache.ClearDocumentCaches();
                _nativeSession.ActivateHost();
                AppLogger.LogInfo("DiagramLoadCoordinator", $"Loaded VSDX via Native Visio ActiveX: '{filePath}'");
                return DiagramLoadResult.Success(_nativeSession, initialPageAlreadyApplied: true);
            }
            catch (OperationCanceledException)
            {
                return DiagramLoadResult.Canceled(currentSession);
            }
            catch (Exception ex)
            {
                AppLogger.LogError("DiagramLoadCoordinator.LoadNativeVisioAsync", ex, $"Failed switching to Native Visio for '{filePath}'.");
                _nativeSession.DeactivateHost();
                if (previousWpfSession != null && previousWpfSession.IsActive)
                {
                    previousWpfSession.ActivateHost();
                }
                return DiagramLoadResult.Failure(ex, currentSession);
            }
            finally
            {
                splash?.Dispose();
            }
        }

        private IDiagramSession RestorePreviousSession(
            NativeVisioSnapshot previousVisioSnapshot,
            WpfDiagramSession previousWpfSession)
        {
            if (_nativeSession.IsActive)
            {
                _nativeSession.ActivateHost();
                return _nativeSession;
            }

            if (previousVisioSnapshot.IsActive && _nativeSession.TryRestore(previousVisioSnapshot))
            {
                _nativeSession.ActivateHost();
                return _nativeSession;
            }

            if (previousWpfSession != null && previousWpfSession.IsActive)
            {
                _nativeSession.DeactivateHost();
                previousWpfSession.ActivateHost();
                return previousWpfSession;
            }

            _nativeSession.DeactivateHost();
            return null;
        }

        /// <summary>
        /// Releases a session previously returned by this coordinator without disposing the
        /// coordinator-owned NativeVisioSession singleton.
        /// </summary>
        public void ReleaseSession(IDiagramSession session)
        {
            if (session == null || ReferenceEquals(session, _nativeSession))
                return;

            if (ReferenceEquals(_ownedWpfSession, session))
            {
                _ownedWpfSession = null;
            }

            try
            {
                session.DeactivateHost();
            }
            catch
            {
            }

            session.Dispose();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                GC.SuppressFinalize(this);
                return;
            }

            _disposed = true;

            WpfDiagramSession wpfSession = _ownedWpfSession;
            _ownedWpfSession = null;
            if (wpfSession != null)
            {
                try
                {
                    wpfSession.DeactivateHost();
                }
                catch
                {
                }
                wpfSession.Dispose();
            }

            _nativeSession.Dispose();
            _renderWorker.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
