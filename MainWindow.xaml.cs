using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using EddxViewer.Export;
using EddxViewer.Shared;
using EddxViewer.UI;
using EddxViewer.Viewers;
using EddxViewer.Viewers.Vsdx;
using Microsoft.Win32;

namespace EddxViewer
{
    public sealed partial class MainWindow : Window, IDisposable
    {
        private const string DefaultWindowTitle = "Visio & EDDX Viewer";
        private const int MaxRecentFiles = RecentFilesStore.DefaultMaxCount;

        private readonly DiagramViewportController _viewport;
        private readonly DiagramLoadCoordinator _loadCoordinator;
        private readonly RecentFilesStore _recentFilesStore;
        private readonly AppSettingsStore _appSettingsStore;
        private readonly bool _skipAutoUpdate;
        private readonly string _updatedFromVersion;

        private IDiagramSession _activeSession;
        private CancellationTokenSource _loadCts;
        private CancellationTokenSource _pageSwitchCts;
        private CancellationTokenSource _exportCts;
        private CancellationTokenSource _updateCts;
        private CancellationTokenSource _manualUpdateCts;
        private DispatcherTimer _updateBannerTimer;
        private string _transientUpdateNotice;
        private string _loadingFilePath;
        private bool _isCheckingUpdate;
        private bool _isManualUpdateRunning;
        private bool _effectiveIsDarkMode;
        private bool _systemPreferenceHooked;
        private int _loadVersion;
        private int _pageSwitchVersion;
        private int? _pendingPageSwitchIndex;
        private bool _isSyncingViewportScroll;
        private bool _isLoadingDocument;
        private bool _isExporting;
        private bool _trimmedWhileMinimized;
        private bool _disposed;

        public MainWindow(string initialFilePath = null, bool skipAutoUpdate = false, string updatedFromVersion = null)
        {
            InitializeComponent();

            _skipAutoUpdate = skipAutoUpdate;
            _updatedFromVersion = updatedFromVersion;

            _recentFilesStore = new RecentFilesStore(MaxRecentFiles, DiagramViewerDispatcher.IsSupportedFile);
            _appSettingsStore = new AppSettingsStore();
            ApplySavedTheme();

            SourceInitialized += (_, _) => WindowChromeDpiHelper.ApplyTitleBarDarkMode(this, _effectiveIsDarkMode);
            SystemEvents.UserPreferenceChanged += OnSystemUserPreferenceChanged;
            _systemPreferenceHooked = true;

            _viewport = new DiagramViewportController(ViewportGrid, PageSurface, CanvasScale, CanvasTranslate);
            _viewport.ViewportChanged += OnViewportChanged;
            ApplyDisplaySettings();

            _loadCoordinator = new DiagramLoadCoordinator(
                NativeVisioHost,
                DiagramHost,
                PageSurface,
                _viewport,
                Dispatcher);
            _loadCoordinator.ShortcutCommandRequested += cmd => _ = ExecuteShortcutCommand(cmd);
            _loadCoordinator.FileDropped += HandleDroppedFile;

            Loaded += (_, _) =>
            {
                RefreshRecentFilesUi();
                RefreshSettingsMenuUi();
                SyncSessionWindowActivity();
                if (!string.IsNullOrEmpty(initialFilePath))
                {
                    _ = LoadDocumentAsync(initialFilePath);
                }

                if (!string.IsNullOrWhiteSpace(_updatedFromVersion))
                {
                    ShowUpdatedNoticeBanner();
                }

                if (!_skipAutoUpdate &&
                    _appSettingsStore.GetAutoUpdateEnabled() &&
                    AppUpdater.IsRepositoryConfigured(AppUpdater.GitHubRepository))
                {
                    _ = RunAutoUpdateAsync();
                }
            };
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (e.Cancel)
                return;

            // Tear down native ActiveX and active sessions while Window/WindowsFormsHost HWNDs still exist.
            Dispose();
        }

        protected override void OnClosed(EventArgs e)
        {
            Dispose();
            base.OnClosed(e);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                GC.SuppressFinalize(this);
                return;
            }

            _disposed = true;
            CloseFind();

            if (_systemPreferenceHooked)
            {
                _systemPreferenceHooked = false;
                SystemEvents.UserPreferenceChanged -= OnSystemUserPreferenceChanged;
            }

            StopUpdateBannerTimer();
            CloseExportMenu();
            CloseRecentFilesMenu();
            CloseSettingsMenu();
            CancelPendingExport();
            CancelPendingUpdate();
            CancelPendingManualUpdate();

            _viewport.ViewportChanged -= OnViewportChanged;

            if (_pageSwitchCts != null)
            {
                try
                {
                    _pageSwitchCts.Cancel();
                }
                catch
                {
                }
                _pageSwitchCts.Dispose();
                _pageSwitchCts = null;
            }

            if (_loadCts != null)
            {
                try
                {
                    _loadCts.Cancel();
                }
                catch
                {
                }
                _loadCts.Dispose();
                _loadCts = null;
            }

            if (_activeSession != null)
            {
                IDiagramSession sessionToRelease = _activeSession;
                _activeSession = null;
                sessionToRelease.StateChanged -= OnActiveSessionStateChanged;
                _loadCoordinator.ReleaseSession(sessionToRelease);
            }

            _loadCoordinator.Dispose();
            RenderResourceCache.ClearDocumentCaches();
            GC.SuppressFinalize(this);
        }

        private void CancelPendingPageSwitch()
        {
            _pendingPageSwitchIndex = null;
            CancellationTokenSource previous = _pageSwitchCts;
            _pageSwitchCts = null;
            if (previous != null)
            {
                try
                {
                    previous.Cancel();
                }
                catch
                {
                }
                previous.Dispose();
            }
        }

        private void CancelPendingLoad()
        {
            CancellationTokenSource previous = _loadCts;
            _loadCts = null;
            if (previous != null)
            {
                try
                {
                    previous.Cancel();
                }
                catch
                {
                }
                previous.Dispose();
            }
        }

        private void CancelPendingExport()
        {
            CancellationTokenSource previous = _exportCts;
            _exportCts = null;
            if (previous != null)
            {
                try
                {
                    previous.Cancel();
                }
                catch
                {
                }
                previous.Dispose();
            }
        }

        private void CloseExportMenu()
        {
            if (ExportPopup != null && ExportPopup.IsOpen)
            {
                ExportPopup.IsOpen = false;
            }
            if (ExportMenuButton != null)
            {
                ExportMenuButton.IsChecked = false;
            }
        }

        private void CloseRecentFilesMenu()
        {
            if (RecentFilesPopup != null && RecentFilesPopup.IsOpen)
            {
                RecentFilesPopup.IsOpen = false;
            }
            if (RecentFilesMenuButton != null)
            {
                RecentFilesMenuButton.IsChecked = false;
            }
        }

        private void CloseSettingsMenu()
        {
            if (SettingsPopup != null && SettingsPopup.IsOpen)
            {
                SettingsPopup.IsOpen = false;
            }
            if (SettingsMenuButton != null)
            {
                SettingsMenuButton.IsChecked = false;
            }
        }

        private void ApplySavedTheme()
        {
            if (_disposed)
                return;

            AppThemeMode mode = _appSettingsStore.GetThemeMode();
            _effectiveIsDarkMode = AppThemeManager.ApplyTheme(mode, this);
        }

        private void OnSystemUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (_disposed || e == null || e.Category != UserPreferenceCategory.General)
                return;

            if (_appSettingsStore.GetThemeMode() != AppThemeMode.System)
                return;

            Dispatcher dispatcher = Dispatcher;
            if (dispatcher != null && !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
            {
                _ = dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_disposed || _appSettingsStore.GetThemeMode() != AppThemeMode.System)
                        return;

                    ApplySavedTheme();
                    RefreshSettingsMenuUi();
                }));
            }
        }

        private void RefreshSettingsMenuUi()
        {
            if (_disposed || SettingsVersionText == null || AutoUpdateStateText == null || AutoUpdateSwitchTrack == null || AutoUpdateSwitchThumb == null)
                return;

            SettingsVersionText.Text = "v" + AppUpdater.FormatVersion(AppUpdater.GetCurrentVersion());

            AppThemeMode themeMode = _appSettingsStore.GetThemeMode();
            if (ThemeLightButton != null && ThemeDarkButton != null && ThemeSystemButton != null)
            {
                ThemeLightButton.IsChecked = themeMode == AppThemeMode.Light;
                ThemeDarkButton.IsChecked = themeMode == AppThemeMode.Dark;
                ThemeSystemButton.IsChecked = themeMode == AppThemeMode.System;
            }
            if (ThemeModeStatusText != null)
            {
                ThemeModeStatusText.Text = AppThemeManager.FormatThemeModeDescription(themeMode, _effectiveIsDarkMode);
            }

            bool useNativeVisioDefault = _appSettingsStore.GetUseNativeVisioDefault();
            if (VisioDefaultModeText != null && VisioDefaultSwitchTrack != null && VisioDefaultSwitchThumb != null)
            {
                VisioDefaultModeText.Text = useNativeVisioDefault ? "Native" : "자체";
                VisioDefaultModeText.SetResourceReference(
                    TextBlock.ForegroundProperty,
                    useNativeVisioDefault ? "ThemeAccentTextBrush" : "ThemeMutedTextBrush");
                VisioDefaultSwitchTrack.SetResourceReference(
                    Border.BackgroundProperty,
                    useNativeVisioDefault ? "ThemeAccentBackgroundBrush" : "ThemeSwitchOffTrackBrush");
                VisioDefaultSwitchThumb.HorizontalAlignment = useNativeVisioDefault
                    ? HorizontalAlignment.Right
                    : HorizontalAlignment.Left;
            }

            bool enabled = _appSettingsStore.GetAutoUpdateEnabled();
            AutoUpdateStateText.Text = enabled ? "ON" : "OFF";
            AutoUpdateStateText.SetResourceReference(
                TextBlock.ForegroundProperty,
                enabled ? "ThemeAccentTextBrush" : "ThemeMutedTextBrush");
            AutoUpdateSwitchTrack.SetResourceReference(
                Border.BackgroundProperty,
                enabled ? "ThemeAccentBackgroundBrush" : "ThemeSwitchOffTrackBrush");
            AutoUpdateSwitchThumb.HorizontalAlignment = enabled
                ? HorizontalAlignment.Right
                : HorizontalAlignment.Left;

            if (ManualUpdateMenuItemButton != null)
            {
                ManualUpdateMenuItemButton.IsEnabled = !_isManualUpdateRunning;
            }
        }

        private void UpdateExportButtonState()
        {
            if (ExportMenuButton == null)
                return;

            bool canExport =
                !_disposed &&
                !_isExporting &&
                !_pendingPageSwitchIndex.HasValue &&
                !_isLoadingDocument &&
                _activeSession != null &&
                _activeSession.IsActive &&
                _activeSession.PageCount > 0;

            ExportMenuButton.IsEnabled = canExport;
            if (!canExport)
            {
                CloseExportMenu();
            }
        }

        private void AttachActiveSession(IDiagramSession nextSession)
        {
            if (_activeSession != null)
            {
                _activeSession.StateChanged -= OnActiveSessionStateChanged;
            }

            if (_activeSession != nextSession)
            {
                CloseFind();
                FindQuery.Clear();
            }
            _activeSession = nextSession;
            FindButton.Visibility = nextSession?.PageCount > 0 ? Visibility.Visible : Visibility.Collapsed;

            if (_activeSession != null)
            {
                _activeSession.StateChanged += OnActiveSessionStateChanged;
            }
        }

        private void OnActiveSessionStateChanged(bool pageCountChanged)
        {
            if (_disposed || _activeSession == null || !_activeSession.IsActive)
                return;

            if (_activeSession.UsesWpfViewport)
            {
                if (pageCountChanged)
                {
                    BuildSheetTabs(_activeSession.GetPageNames());
                }

                StyleSheetTabs(_activeSession.ActivePageIndex);
                FindMarker.Visibility = Visibility.Collapsed;
                SyncViewportScrollBars();
            }

            UpdateExportButtonState();
            UpdateStatusText();
        }

        private void OnViewportChanged()
        {
            if (_disposed)
                return;

            DiagramHost.SetZoom(CanvasScale.ScaleX);
            if (FindMarker.Visibility == Visibility.Visible)
                FindMarker.StrokeThickness = 2 / CanvasScale.ScaleX;
            SyncViewportScrollBars();
            UpdateStatusText();
        }

        private void ApplySessionUi(IDiagramSession session)
        {
            if (session == null || !session.IsActive)
            {
                ResetToEmptyState();
                return;
            }

            EmptyStatePanel.Visibility = Visibility.Collapsed;
            Title = session.FormatWindowTitle(DefaultWindowTitle);
            session.OnWindowActivityChanged(IsWindowActiveAndVisible());

            if (session.UsesWpfViewport)
            {
                BottomBarBorder.Visibility = Visibility.Visible;
                ViewportVScrollBar.Visibility = Visibility.Visible;
                BuildSheetTabs(session.GetPageNames());
                StyleSheetTabs(session.ActivePageIndex);
                SyncViewportScrollBars();
            }
            else
            {
                PageTabsPanel.Children.Clear();
                BottomBarBorder.Visibility = Visibility.Collapsed;
                ViewportVScrollBar.Visibility = Visibility.Collapsed;
            }

            FitWindowButton.Visibility = session.PageCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateNativeVisioButton(session);
            UpdateViewActionsSeparatorVisibility();
            UpdateExportButtonState();
            UpdateStatusText();
        }

        private void UpdateNativeVisioButton(IDiagramSession session)
        {
            if (DiagramLoadCoordinator.ShouldShowNativeVisioButton(session))
            {
                bool isNative = session is NativeVisioSession;
                NativeVisioButton.Visibility = Visibility.Visible;
                NativeVisioButton.IsChecked = isNative;
                NativeVisioButton.ToolTip = isNative
                    ? "기본 자체 파서 뷰어로 전환"
                    : "MS Visio Native 뷰어(VVIEWER.DLL)로 전환";
            }
            else
            {
                NativeVisioButton.Visibility = Visibility.Collapsed;
                NativeVisioButton.IsChecked = false;
            }

            UpdateViewActionsSeparatorVisibility();
        }

        private void UpdateViewActionsSeparatorVisibility()
        {
            if (ViewActionsSeparator == null)
                return;

            bool show = FitWindowButton.Visibility == Visibility.Visible ||
                        NativeVisioButton.Visibility == Visibility.Visible;
            ViewActionsSeparator.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ResetToEmptyState()
        {
            AttachActiveSession(null);
            _viewport.Reset();
            DiagramHost.SetDrawing(null, 0.0, 0.0);
            PageTabsPanel.Children.Clear();
            PageTabsScrollViewer.ScrollToHorizontalOffset(0.0);
            BottomBarBorder.Visibility = Visibility.Collapsed;
            ViewportVScrollBar.Visibility = Visibility.Collapsed;
            UpdateTabNavButtonsState();
            SyncViewportScrollBars();
            NativeVisioHost.Visibility = Visibility.Collapsed;
            PageSurface.Visibility = Visibility.Collapsed;
            FitWindowButton.Visibility = Visibility.Collapsed;
            UpdateNativeVisioButton(null);
            UpdateViewActionsSeparatorVisibility();
            UpdateExportButtonState();
            EmptyStatePanel.Visibility = Visibility.Visible;
            Title = DefaultWindowTitle;
            UpdateStatusText();
            RenderResourceCache.ClearDocumentCaches();
        }

        private async Task LoadDocumentAsync(string filePath, int? preferredPageIndex = null, bool forceManagedViewer = false)
        {
            if (_disposed)
                return;

            int loadVersion = ++_loadVersion;
            _pageSwitchVersion++;
            CloseFind();
            CloseExportMenu();
            CloseRecentFilesMenu();
            CloseSettingsMenu();
            CancelPendingExport();
            CancelPendingPageSwitch();
            CancelPendingLoad();

            var cts = new CancellationTokenSource();
            _loadCts = cts;

            _isLoadingDocument = true;
            _loadingFilePath = filePath;
            Cursor = Cursors.Wait;
            NativeVisioButton.IsEnabled = false;
            UpdateExportButtonState();
            StatusText.Text = "파일 불러오는 중...";

            try
            {
                double pixelsPerDip = WindowChromeDpiHelper.GetPixelsPerDip(this);
                DiagramLoadResult result = null;
                bool preferNativeVisio =
                    !forceManagedViewer &&
                    !string.IsNullOrWhiteSpace(filePath) &&
                    File.Exists(filePath) &&
                    DiagramViewerDispatcher.IsVisioFile(filePath) &&
                    _appSettingsStore.GetUseNativeVisioDefault();

                if (preferNativeVisio)
                {
                    DiagramLoadResult nativeResult = await _loadCoordinator.LoadNativeVisioAsync(
                        filePath,
                        preferredPageIndex,
                        _activeSession,
                        this,
                        () => !_disposed && loadVersion == _loadVersion,
                        cts.Token);

                    if (_disposed || loadVersion != _loadVersion)
                        return;

                    if (nativeResult.Succeeded || nativeResult.IsCanceled)
                    {
                        result = nativeResult;
                    }
                    else
                    {
                        AppLogger.LogWarning(
                            "MainWindow.LoadDocumentAsync",
                            $"Default Native Visio viewer unavailable or failed for '{filePath}'; falling back to managed VSDX viewer: {nativeResult.LoadException?.Message}");
                    }
                }

                if (result == null)
                {
                    result = await _loadCoordinator.LoadAsync(
                        filePath,
                        _activeSession,
                        this,
                        pixelsPerDip,
                        () => !_disposed && loadVersion == _loadVersion,
                        cts.Token,
                        preferredPageIndex);
                }

                if (_disposed || loadVersion != _loadVersion)
                    return;

                AttachActiveSession(result.ActiveSession);

                if (result.IsCanceled)
                {
                    ApplySessionUi(_activeSession);
                    return;
                }

                if (!result.Succeeded)
                {
                    ApplySessionUi(_activeSession);
                    string detail = string.IsNullOrWhiteSpace(result.LoadException?.Message)
                        ? "알 수 없는 오류가 발생했습니다."
                        : result.LoadException.Message;
                    MessageBox.Show(
                        this,
                        $"파일을 열 수 없습니다.\n\n{detail}",
                        DefaultWindowTitle,
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    return;
                }

                _recentFilesStore.Record(filePath);
                RefreshRecentFilesUi();
                ApplySessionUi(_activeSession);

                if (!result.InitialPageAlreadyApplied && _activeSession != null && _activeSession.PageCount > 0)
                {
                    await SelectPageAsync(_activeSession.ActivePageIndex, showDelayedSplash: false, forceApply: true);
                }
            }
            catch (Exception ex)
            {
                AppLogger.LogError("MainWindow.LoadDocumentAsync", ex, $"Unexpected failure loading '{filePath}'.");
                if (!_disposed && loadVersion == _loadVersion)
                {
                    ApplySessionUi(_activeSession);
                    MessageBox.Show(
                        this,
                        $"파일을 열 수 없습니다.\n\n{ex.Message}",
                        DefaultWindowTitle,
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
            }
            finally
            {
                if (!_disposed && loadVersion == _loadVersion)
                {
                    _isLoadingDocument = false;
                    _loadingFilePath = null;
                    Cursor = Cursors.Arrow;
                    NativeVisioButton.IsEnabled = true;
                    UpdateExportButtonState();
                }
            }
        }

        private async Task SwitchToNativeVisioAsync()
        {
            if (_disposed || !DiagramLoadCoordinator.ShouldShowNativeVisioButton(_activeSession))
                return;

            string filePath = _activeSession.FilePath;
            int currentPageIndex = GetEffectiveActivePageIndex(_activeSession);

            int loadVersion = ++_loadVersion;
            _pageSwitchVersion++;
            CloseFind();
            CloseExportMenu();
            CloseRecentFilesMenu();
            CloseSettingsMenu();
            CancelPendingExport();
            CancelPendingPageSwitch();
            CancelPendingLoad();

            var cts = new CancellationTokenSource();
            _loadCts = cts;

            _isLoadingDocument = true;
            Cursor = Cursors.Wait;
            NativeVisioButton.IsEnabled = false;
            UpdateExportButtonState();
            StatusText.Text = "MS Visio Native 뷰어 전환 중...";

            try
            {
                DiagramLoadResult result = await _loadCoordinator.LoadNativeVisioAsync(
                    filePath,
                    currentPageIndex,
                    _activeSession,
                    this,
                    () => !_disposed && loadVersion == _loadVersion,
                    cts.Token);

                if (_disposed || loadVersion != _loadVersion)
                    return;

                AttachActiveSession(result.ActiveSession);
                ApplySessionUi(_activeSession);

                if (!result.IsCanceled && !result.Succeeded)
                {
                    string detail = string.IsNullOrWhiteSpace(result.LoadException?.Message)
                        ? "알 수 없는 오류가 발생했습니다."
                        : result.LoadException.Message;
                    MessageBox.Show(
                        this,
                        $"MS Visio Native 뷰어(VVIEWER.DLL)를 실행할 수 없습니다.\n\n{detail}",
                        DefaultWindowTitle,
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                AppLogger.LogError("MainWindow.SwitchToNativeVisioAsync", ex, $"Unexpected failure switching to Native Visio for '{filePath}'.");
                if (!_disposed && loadVersion == _loadVersion)
                {
                    ApplySessionUi(_activeSession);
                    MessageBox.Show(
                        this,
                        $"MS Visio Native 뷰어(VVIEWER.DLL)를 실행할 수 없습니다.\n\n{ex.Message}",
                        DefaultWindowTitle,
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
            finally
            {
                if (!_disposed && loadVersion == _loadVersion)
                {
                    _isLoadingDocument = false;
                    _loadingFilePath = null;
                    Cursor = Cursors.Arrow;
                    NativeVisioButton.IsEnabled = true;
                    UpdateExportButtonState();
                }
            }
        }

        private async Task SelectPageAsync(int index, bool showDelayedSplash = true, bool forceApply = false)
        {
            // Increment switchVersion BEFORE any early return so clicking the already-active tab
            // immediately invalidates any in-flight uncached page render (STAB-04).
            int switchVersion = ++_pageSwitchVersion;
            CancelPendingPageSwitch();

            if (_disposed)
                return;

            IDiagramSession expectedSession = _activeSession;
            if (expectedSession == null || !expectedSession.IsActive)
                return;

            if (index < 0 || index >= expectedSession.PageCount)
                return;

            UpdateExportButtonState();
            if (!forceApply && index == expectedSession.ActivePageIndex)
            {
                if (expectedSession.UsesWpfViewport)
                {
                    StyleSheetTabs(expectedSession.ActivePageIndex);
                }
                UpdateStatusText();
                return;
            }

            int expectedLoadVersion = _loadVersion;
            var cts = new CancellationTokenSource();
            _pageSwitchCts = cts;
            _pendingPageSwitchIndex = index;
            UpdateExportButtonState();

            if (expectedSession.UsesWpfViewport)
            {
                StyleSheetTabs(index);
            }

            try
            {
                int delayMs = expectedSession.GetRecommendedSplashDelayMs(index);
                using ((showDelayedSplash && delayMs >= 0)
                    ? LoadingSplash.Show(this, initialDelayMs: delayMs)
                    : null)
                {
                    object prepared = await expectedSession.PreparePageAsync(index, cts.Token);

                    if (_disposed ||
                        _loadVersion != expectedLoadVersion ||
                        !ReferenceEquals(_activeSession, expectedSession) ||
                        _pageSwitchVersion != switchVersion)
                    {
                        return;
                    }

                    if (!expectedSession.ApplyPage(index, prepared))
                    {
                        if (expectedSession.UsesWpfViewport)
                        {
                            StyleSheetTabs(expectedSession.ActivePageIndex);
                        }
                        UpdateStatusText();
                        return;
                    }
                }

                if (expectedSession.UsesWpfViewport)
                {
                    StyleSheetTabs(expectedSession.ActivePageIndex);
                }
                UpdateStatusText();

                if (expectedSession.UsesWpfViewport)
                {
                    _ = Dispatcher.BeginInvoke(
                        new Action(() =>
                        {
                            if (!_disposed &&
                                _loadVersion == expectedLoadVersion &&
                                ReferenceEquals(_activeSession, expectedSession) &&
                                _pageSwitchVersion == switchVersion)
                            {
                                expectedSession.FitToWindow();
                                SyncViewportScrollBars();
                                UpdateStatusText();
                            }
                        }),
                        DispatcherPriority.Loaded);
                }
            }
            catch (OperationCanceledException)
            {
                if (!_disposed && _loadVersion == expectedLoadVersion && ReferenceEquals(_activeSession, expectedSession))
                {
                    if (expectedSession.UsesWpfViewport)
                    {
                        StyleSheetTabs(expectedSession.ActivePageIndex);
                    }
                    UpdateStatusText();
                }
            }
            catch (Exception ex)
            {
                string idxText = index.ToString(CultureInfo.InvariantCulture);
                AppLogger.LogError("MainWindow.SelectPageAsync", ex, $"Failed rendering or applying page index {idxText}.");
                if (!_disposed && _loadVersion == expectedLoadVersion && ReferenceEquals(_activeSession, expectedSession))
                {
                    if (expectedSession.UsesWpfViewport)
                    {
                        StyleSheetTabs(expectedSession.ActivePageIndex);
                    }
                    UpdateStatusText();
                    MessageBox.Show(
                        this,
                        $"페이지를 표시하는 중 오류가 발생했습니다.\n\n{ex.Message}",
                        DefaultWindowTitle,
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
            }
            finally
            {
                if (_pageSwitchVersion == switchVersion)
                {
                    _pendingPageSwitchIndex = null;
                    UpdateExportButtonState();
                }
            }
        }

        private void BuildSheetTabs(IReadOnlyList<string> pageNames)
        {
            PageTabsPanel.Children.Clear();
            if (pageNames != null && pageNames.Count > 0)
            {
                var tabStyle = TryFindResource("SheetTabButtonStyle") as Style;
                for (int i = 0; i < pageNames.Count; i++)
                {
                    int pageIndex = i;
                    var btn = new Button
                    {
                        Content = pageNames[i],
                        ToolTip = pageNames[i],
                        Tag = pageIndex,
                        Style = tabStyle
                    };
                    btn.Click += (_, _) => _ = SelectPageAsync(pageIndex, showDelayedSplash: true);
                    PageTabsPanel.Children.Add(btn);
                }
            }

            PageTabsScrollViewer.ScrollToHorizontalOffset(0.0);
            _ = Dispatcher.BeginInvoke(new Action(UpdateTabNavButtonsState), DispatcherPriority.Loaded);
        }

        private void StyleSheetTabs(int activeIndex)
        {
            Button activeBtn = null;
            for (int i = 0; i < PageTabsPanel.Children.Count; i++)
            {
                if (PageTabsPanel.Children[i] is Button btn)
                {
                    bool active = i == activeIndex;
                    TrapezoidTabChrome.SetIsSelected(btn, active);
                    Panel.SetZIndex(btn, active ? 10 : 1);
                    if (active)
                    {
                        activeBtn = btn;
                    }
                }
            }

            if (activeBtn != null)
            {
                EnsureActiveTabVisible(activeBtn);
            }
        }

        private void EnsureActiveTabVisible(Button activeBtn)
        {
            if (_disposed || activeBtn == null || !ReferenceEquals(activeBtn.Parent, PageTabsPanel))
                return;

            if (activeBtn.ActualWidth <= 0.0 || PageTabsScrollViewer.ViewportWidth <= 0.0)
            {
                _ = Dispatcher.BeginInvoke(
                    new Action(() =>
                    {
                        if (!_disposed && ReferenceEquals(activeBtn.Parent, PageTabsPanel))
                        {
                            ScrollTabIntoView(activeBtn);
                        }
                    }),
                    DispatcherPriority.Loaded);
                return;
            }

            ScrollTabIntoView(activeBtn);
        }

        private void ScrollTabIntoView(Button tab)
        {
            if (tab == null || tab.ActualWidth <= 0.0 || PageTabsScrollViewer.ViewportWidth <= 0.0)
                return;

            double scrollable = PageTabsScrollViewer.ScrollableWidth;
            if (scrollable <= 0.5)
                return;

            double left = tab.TransformToAncestor(PageTabsPanel).Transform(new Point(0.0, 0.0)).X;
            double right = left + tab.ActualWidth;
            double target = SheetTabScrollHelper.ComputeEnsureVisibleOffset(
                left,
                right,
                PageTabsScrollViewer.HorizontalOffset,
                PageTabsScrollViewer.ViewportWidth,
                scrollable);

            if (Math.Abs(target - PageTabsScrollViewer.HorizontalOffset) > 0.5)
            {
                PageTabsScrollViewer.ScrollToHorizontalOffset(target);
            }
        }

        private void UpdateTabNavButtonsState()
        {
            if (_disposed || PageTabsScrollViewer == null || TabFirstButton == null)
                return;

            double scrollable = Math.Max(0.0, PageTabsScrollViewer.ScrollableWidth);
            double offset = Math.Max(0.0, Math.Min(scrollable, PageTabsScrollViewer.HorizontalOffset));
            bool hasOverflow = scrollable > 0.5;
            bool canScrollLeft = hasOverflow && offset > 0.5;
            bool canScrollRight = hasOverflow && offset < scrollable - 0.5;

            TabFirstButton.IsEnabled = canScrollLeft;
            TabPrevButton.IsEnabled = canScrollLeft;
            TabNextButton.IsEnabled = canScrollRight;
            TabLastButton.IsEnabled = canScrollRight;
        }

        private void SyncViewportScrollBars()
        {
            if (_disposed || _isSyncingViewportScroll || ViewportHScrollBar == null || ViewportVScrollBar == null)
                return;

            _isSyncingViewportScroll = true;
            try
            {
                ApplyScrollAxis(ViewportHScrollBar, _viewport.GetHorizontalScrollAxis());
                ApplyScrollAxis(ViewportVScrollBar, _viewport.GetVerticalScrollAxis());
            }
            finally
            {
                _isSyncingViewportScroll = false;
            }
        }

        private static void ApplyScrollAxis(ScrollBar bar, ViewportScrollAxis axis)
        {
            bar.Minimum = axis.Minimum;
            bar.Maximum = axis.Maximum;
            bar.ViewportSize = axis.ViewportSize;
            bar.SmallChange = 48.0;
            bar.LargeChange = Math.Max(48.0, axis.ViewportSize * 0.85);
            bar.Value = axis.Value;
            bar.IsEnabled = axis.CanScroll;
        }

        private void ScrollTabsByStep(int direction)
        {
            double scrollable = PageTabsScrollViewer.ScrollableWidth;
            if (scrollable <= 0.5)
                return;

            var spans = new List<SheetTabScrollHelper.TabSpan>(PageTabsPanel.Children.Count);
            for (int i = 0; i < PageTabsPanel.Children.Count; i++)
            {
                if (PageTabsPanel.Children[i] is Button btn && btn.ActualWidth > 0.0)
                {
                    double left = btn.TransformToAncestor(PageTabsPanel).Transform(new Point(0.0, 0.0)).X;
                    spans.Add(new SheetTabScrollHelper.TabSpan(left, left + btn.ActualWidth));
                }
            }

            double target = SheetTabScrollHelper.ComputeStepOffset(
                spans,
                PageTabsScrollViewer.HorizontalOffset,
                PageTabsScrollViewer.ViewportWidth,
                scrollable,
                direction);
            PageTabsScrollViewer.ScrollToHorizontalOffset(target);
        }

        private int GetEffectiveActivePageIndex(IDiagramSession session)
        {
            if (session == null || !session.IsActive || session.PageCount <= 0)
                return 0;

            int rawIndex = _pendingPageSwitchIndex ?? session.ActivePageIndex;
            return Math.Max(0, Math.Min(session.PageCount - 1, rawIndex));
        }

        private void NavigatePageDelta(int delta)
        {
            if (delta == 0 || _activeSession == null || !_activeSession.IsActive || _activeSession.PageCount <= 1)
                return;

            int target = GetEffectiveActivePageIndex(_activeSession) + delta;
            if (target >= 0 && target < _activeSession.PageCount)
            {
                _ = SelectPageAsync(target, showDelayedSplash: true);
            }
        }

        private bool ExecuteShortcutCommand(DiagramShortcutCommand command)
        {
            switch (command)
            {
                case DiagramShortcutCommand.Help:
                    ShowViewerHelp();
                    return true;

                case DiagramShortcutCommand.Find:
                    OpenFind();
                    return true;

                case DiagramShortcutCommand.OpenFile:
                    PromptOpenFile();
                    return true;

                case DiagramShortcutCommand.ZoomIn:
                    if (_activeSession != null && _activeSession.IsActive)
                    {
                        _activeSession.ZoomBy(DiagramViewportController.ZoomStepFactor);
                        UpdateStatusText();
                    }
                    return true;

                case DiagramShortcutCommand.ZoomOut:
                    if (_activeSession != null && _activeSession.IsActive)
                    {
                        _activeSession.ZoomBy(1.0 / DiagramViewportController.ZoomStepFactor);
                        UpdateStatusText();
                    }
                    return true;

                case DiagramShortcutCommand.PreviousPage:
                    NavigatePageDelta(-1);
                    return true;

                case DiagramShortcutCommand.NextPage:
                    NavigatePageDelta(1);
                    return true;

                default:
                    return false;
            }
        }

        private void UpdateStatusText()
        {
            string docStatus = (_activeSession != null && _activeSession.IsActive)
                ? _activeSession.FormatStatusText()
                : string.Empty;

            if (!string.IsNullOrEmpty(_transientUpdateNotice))
            {
                StatusText.Text = string.IsNullOrEmpty(docStatus)
                    ? _transientUpdateNotice
                    : $"{docStatus}   |   {_transientUpdateNotice}";
            }
            else
            {
                StatusText.Text = docStatus;
            }
        }

        private bool IsWindowActiveAndVisible()
        {
            return IsActive && WindowState != WindowState.Minimized;
        }

        private void SyncSessionWindowActivity()
        {
            _activeSession?.OnWindowActivityChanged(IsWindowActiveAndVisible());
        }

        private void PromptOpenFile()
        {
            var dlg = new OpenFileDialog
            {
                Title = "다이어그램 파일 열기",
                Filter = DiagramViewerDispatcher.OpenFileDialogFilter
            };
            if (dlg.ShowDialog(this) == true)
            {
                _ = LoadDocumentAsync(dlg.FileName);
            }
        }

        private void HandleDroppedFile(string filePath)
        {
            if (_disposed || string.IsNullOrWhiteSpace(filePath))
                return;

            if (!File.Exists(filePath))
            {
                AppLogger.LogWarning("MainWindow.Drop", $"Dropped file does not exist: '{filePath}'");
                MessageBox.Show(
                    this,
                    $"지정한 파일을 찾을 수 없습니다.\n\n{filePath}",
                    DefaultWindowTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            if (!DiagramViewerDispatcher.IsSupportedFile(filePath))
            {
                AppLogger.LogWarning("MainWindow.Drop", $"Rejected dropped file with unsupported extension: '{filePath}'");
                MessageBox.Show(
                    this,
                    $"지원하지 않는 파일 형식입니다.\n지원 형식: {DiagramViewerDispatcher.SupportedExtensionsDisplay}\n\n{Path.GetFileName(filePath)}",
                    DefaultWindowTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            _ = LoadDocumentAsync(filePath);
        }

        private static bool TryGetDroppedFiles(IDataObject data, out string[] files)
        {
            files = null;
            if (data == null || !data.GetDataPresent(DataFormats.FileDrop))
                return false;

            files = data.GetData(DataFormats.FileDrop) as string[];
            return files != null && files.Length > 0;
        }

        private static bool TryGetFirstSupportedDropFile(IDataObject data, out string filePath)
        {
            filePath = null;
            if (!TryGetDroppedFiles(data, out string[] files))
                return false;

            for (int i = 0; i < files.Length; i++)
            {
                if (DiagramViewerDispatcher.IsSupportedFile(files[i]))
                {
                    filePath = files[i];
                    return true;
                }
            }

            return false;
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            CloseExportMenu();
            CloseRecentFilesMenu();
            CloseSettingsMenu();
            SyncSessionWindowActivity();

            if (WindowState == WindowState.Minimized)
            {
                if (!_trimmedWhileMinimized && !_disposed && !_isLoadingDocument && !_isExporting)
                {
                    _trimmedWhileMinimized = true;
                    RenderResourceCache.TrimMemoryForBackground();
                }
            }
            else
            {
                _trimmedWhileMinimized = false;
            }
        }

        private void Window_LocationChanged(object sender, EventArgs e)
        {
            CloseExportMenu();
            CloseRecentFilesMenu();
            CloseSettingsMenu();
        }

        private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (StatusText != null && NativeLabel != null)
            {
                bool compact = e.NewSize.Width < 770;
                RecentLabel.Visibility = ExportLabel.Visibility = FitLabel.Visibility =
                    SettingsLabel.Visibility = NativeLabel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                StatusText.MaxWidth = Math.Max(0, Math.Min(360, e.NewSize.Width - (compact ? 510 : 760)));
                StatusText.ToolTip = StatusText.Text;
            }
            CloseExportMenu();
            CloseRecentFilesMenu();
            CloseSettingsMenu();
        }

        private void Window_ActivityChanged(object sender, EventArgs e)
        {
            if (!IsActive)
            {
                CloseExportMenu();
                CloseRecentFilesMenu();
                CloseSettingsMenu();
            }
            SyncSessionWindowActivity();
        }

        private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            DependencyObject source = e.OriginalSource as DependencyObject;
            if (ExportPopup != null && ExportPopup.IsOpen)
            {
                if (!IsDescendantOf(source, ExportMenuButton) && !IsDescendantOf(source, ExportPopupContent))
                {
                    CloseExportMenu();
                }
            }

            if (RecentFilesPopup != null && RecentFilesPopup.IsOpen)
            {
                if (!IsDescendantOf(source, RecentFilesMenuButton) && !IsDescendantOf(source, RecentFilesPopupContent))
                {
                    CloseRecentFilesMenu();
                }
            }

            if (SettingsPopup != null && SettingsPopup.IsOpen)
            {
                if (!IsDescendantOf(source, SettingsMenuButton) && !IsDescendantOf(source, SettingsPopupContent))
                {
                    CloseSettingsMenu();
                }
            }
        }

        private static bool IsDescendantOf(DependencyObject node, DependencyObject ancestor)
        {
            if (node == null || ancestor == null)
                return false;

            DependencyObject current = node;
            while (current != null)
            {
                if (ReferenceEquals(current, ancestor))
                    return true;

                current = (current is Visual || current is System.Windows.Media.Media3D.Visual3D)
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }

            return false;
        }

        private void ExportMenuButton_Click(object sender, RoutedEventArgs e)
        {
            if (_disposed || ExportMenuButton == null || !ExportMenuButton.IsEnabled)
                return;

            bool nextOpen = !ExportPopup.IsOpen;
            if (nextOpen)
            {
                CloseRecentFilesMenu();
                CloseSettingsMenu();
            }
            if (nextOpen)
            {
                var current = (_activeSession as WpfDiagramSession)?.GetPage(_activeSession.ActivePageIndex);
                var info = "자체 렌더러 · 이미지 기반 PDF / PNG · 최대 4096px";
                if (current != null)
                {
                    var size = DiagramExporter.ComputeExportPixelSize(current.Width, current.Height);
                    info += $"\n현재 페이지 {size.PixelWidth} × {size.PixelHeight}px";
                    if (!string.IsNullOrEmpty(current.RenderWarning))
                        info += "\n일부 요소 대체·생략 — 출력 결과를 확인하세요.";
                }
                else info += "\nNative 화면과 저장 결과가 다를 수 있습니다.";
                ExportInfo.Text = info;
            }
            ExportPopup.IsOpen = nextOpen;
            ExportMenuButton.IsChecked = nextOpen;
        }

        private void RecentFilesMenuButton_Click(object sender, RoutedEventArgs e)
        {
            if (_disposed || RecentFilesMenuButton == null)
                return;

            bool nextOpen = !RecentFilesPopup.IsOpen;
            if (nextOpen)
            {
                CloseExportMenu();
                CloseSettingsMenu();
                RefreshRecentFilesUi();
            }

            RecentFilesPopup.IsOpen = nextOpen;
            RecentFilesMenuButton.IsChecked = nextOpen;
        }

        private void SettingsMenuButton_Click(object sender, RoutedEventArgs e)
        {
            if (_disposed || SettingsMenuButton == null)
                return;

            bool nextOpen = !SettingsPopup.IsOpen;
            if (nextOpen)
            {
                CloseExportMenu();
                CloseRecentFilesMenu();
                RefreshSettingsMenuUi();
            }
            SettingsPopup.IsOpen = nextOpen;
            SettingsMenuButton.IsChecked = nextOpen;
        }

        private void SettingsPopup_Opened(object sender, EventArgs e)
        {
            if (SettingsMenuButton != null)
            {
                SettingsMenuButton.IsChecked = true;
            }
        }

        private void SettingsPopup_Closed(object sender, EventArgs e)
        {
            if (SettingsMenuButton != null)
            {
                SettingsMenuButton.IsChecked = false;
            }
        }

        private void HelpButton_Click(object sender, RoutedEventArgs e) => ShowViewerHelp();

        private void ShowViewerHelp()
        {
            if (_disposed) return;
            CloseSettingsMenu();
            CloseExportMenu();
            CloseRecentFilesMenu();
            new HelpWindow { Owner = this }.ShowDialog();
        }

        private void ThemeLightButton_Click(object sender, RoutedEventArgs e)
        {
            SelectThemeMode(AppThemeMode.Light);
        }

        private void ThemeDarkButton_Click(object sender, RoutedEventArgs e)
        {
            SelectThemeMode(AppThemeMode.Dark);
        }

        private void ThemeSystemButton_Click(object sender, RoutedEventArgs e)
        {
            SelectThemeMode(AppThemeMode.System);
        }

        private void NotifySettingFailure()
        {
            if (_appSettingsStore.LastWriteFailed)
                MessageBox.Show(this, "설정을 저장할 수 없어 이번 실행에만 적용합니다.",
                    DefaultWindowTitle, MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void SelectThemeMode(AppThemeMode mode)
        {
            if (_disposed)
                return;

            _appSettingsStore.SetThemeMode(mode);
            NotifySettingFailure();
            ApplySavedTheme();
            RefreshSettingsMenuUi();
        }

        private void VisioDefaultToggleButton_Click(object sender, RoutedEventArgs e)
        {
            if (_disposed)
                return;

            _appSettingsStore.ToggleUseNativeVisioDefault();
            NotifySettingFailure();
            RefreshSettingsMenuUi();
        }

        private static void OpenExplorerLocation(string filePath, string fallbackFolder)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
                {
                    Process.Start("explorer.exe", $"/select,\"{filePath}\"");
                }
                else if (!string.IsNullOrWhiteSpace(fallbackFolder) && Directory.Exists(fallbackFolder))
                {
                    Process.Start("explorer.exe", $"\"{fallbackFolder}\"");
                }
            }
            catch (Exception ex)
            {
                AppLogger.LogWarning("MainWindow.OpenExplorerLocation", $"Failed to open Explorer: {ex.Message}");
            }
        }

        private void OpenButton_Click(object sender, RoutedEventArgs e) => PromptOpenFile();

        private void TabFirstButton_Click(object sender, RoutedEventArgs e)
        {
            PageTabsScrollViewer.ScrollToHorizontalOffset(0.0);
        }

        private void TabPrevButton_Click(object sender, RoutedEventArgs e)
        {
            ScrollTabsByStep(-1);
        }

        private void TabNextButton_Click(object sender, RoutedEventArgs e)
        {
            ScrollTabsByStep(1);
        }

        private void TabLastButton_Click(object sender, RoutedEventArgs e)
        {
            PageTabsScrollViewer.ScrollToHorizontalOffset(PageTabsScrollViewer.ScrollableWidth);
        }

        private void PageTabsScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            UpdateTabNavButtonsState();
        }

        private void PageTabsArea_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            double scrollable = PageTabsScrollViewer.ScrollableWidth;
            if (scrollable <= 0.5)
                return;

            double next = PageTabsScrollViewer.HorizontalOffset - e.Delta * 0.6;
            next = Math.Max(0.0, Math.Min(scrollable, next));
            PageTabsScrollViewer.ScrollToHorizontalOffset(next);
            e.Handled = true;
        }

        private void ViewportGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_activeSession != null && _activeSession.UsesWpfViewport)
            {
                SyncViewportScrollBars();
            }
        }

        private void ViewportHScrollBar_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isSyncingViewportScroll || _viewport == null)
                return;

            _viewport.SetHorizontalScrollOffset(e.NewValue);
        }

        private void ViewportVScrollBar_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isSyncingViewportScroll || _viewport == null)
                return;

            _viewport.SetVerticalScrollOffset(e.NewValue);
        }

        private void FitButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeSession != null && _activeSession.IsActive)
            {
                _activeSession.FitToWindow();
                UpdateStatusText();
            }
        }

        private void NativeVisioButton_Click(object sender, RoutedEventArgs e)
        {
            if (_disposed || !DiagramLoadCoordinator.ShouldShowNativeVisioButton(_activeSession))
            {
                UpdateNativeVisioButton(_activeSession);
                return;
            }

            if (_activeSession is NativeVisioSession)
            {
                _ = LoadDocumentAsync(_activeSession.FilePath, _activeSession.ActivePageIndex, forceManagedViewer: true);
            }
            else
            {
                _ = SwitchToNativeVisioAsync();
            }
        }

        private void Viewport_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_activeSession != null && _activeSession.UsesWpfViewport)
            {
                _viewport.HandleMouseWheel(e);
            }
        }

        private void Viewport_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_activeSession != null && _activeSession.UsesWpfViewport)
            {
                _viewport.HandleMouseLeftButtonDown(e);
            }
        }

        private void Viewport_AnyMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_activeSession != null && _activeSession.UsesWpfViewport)
            {
                _viewport.HandleMouseDown(e);
            }
        }

        private void Viewport_MouseMove(object sender, MouseEventArgs e)
        {
            if (_activeSession != null && _activeSession.UsesWpfViewport)
            {
                _viewport.HandleMouseMove(e);
            }
        }

        private void Viewport_MouseUp(object sender, MouseButtonEventArgs e)
        {
            _viewport.HandleMouseLeftButtonUp();
        }

        private void Viewport_AnyMouseUp(object sender, MouseButtonEventArgs e)
        {
            _viewport.HandleMouseUp(e);
        }

        private void Viewport_LostMouseCapture(object sender, MouseEventArgs e)
        {
            _viewport.HandleLostMouseCapture();
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = TryGetFirstSupportedDropFile(e.Data, out _)
                ? DragDropEffects.Copy
                : DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (TryGetFirstSupportedDropFile(e.Data, out string supportedPath))
            {
                HandleDroppedFile(supportedPath);
                e.Handled = true;
            }
            else if (TryGetDroppedFiles(e.Data, out string[] allFiles))
            {
                HandleDroppedFile(allFiles[0]);
                e.Handled = true;
            }
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            Key actualKey = e.Key == Key.System ? e.SystemKey : e.Key;
            if (actualKey == Key.Escape)
            {
                bool closedPopup = false;
                if (ExportPopup != null && ExportPopup.IsOpen)
                {
                    CloseExportMenu();
                    closedPopup = true;
                }
                if (RecentFilesPopup != null && RecentFilesPopup.IsOpen)
                {
                    CloseRecentFilesMenu();
                    closedPopup = true;
                }
                if (SettingsPopup != null && SettingsPopup.IsOpen)
                {
                    CloseSettingsMenu();
                    closedPopup = true;
                }
                if (!closedPopup && FindBar.Visibility == Visibility.Visible)
                {
                    CloseFind();
                    closedPopup = true;
                }
                if (closedPopup)
                {
                    e.Handled = true;
                    return;
                }
            }

            if (FindBar.Visibility == Visibility.Visible &&
                (actualKey == Key.F3 || (actualKey == Key.Enter && FindQuery.IsKeyboardFocused)))
            {
                e.Handled = true;
                if (!e.IsRepeat) MoveFind((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
                return;
            }
            DiagramShortcutCommand command = DiagramShortcutRouter.ResolveWpfKey(actualKey, Keyboard.Modifiers);
            if (ExecuteShortcutCommand(command))
            {
                e.Handled = true;
            }
        }

        private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_disposed || e == null)
                return;

            if (_activeSession is EddxViewer.Viewers.Vsdx.NativeVisioSession nativeSession && nativeSession.IsActive)
            {
                Point screenPt = PointToScreen(e.GetPosition(this));
                if (nativeSession.HandleExternalMouseWheel(
                    (int)Math.Round(screenPt.X),
                    (int)Math.Round(screenPt.Y),
                    e.Delta))
                {
                    e.Handled = true;
                }
            }
        }
    }
}
