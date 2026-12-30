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
        private void CancelPendingUpdate()
        {
            CancellationTokenSource previous = _updateCts;
            _updateCts = null;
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

        private void CancelPendingManualUpdate()
        {
            CancellationTokenSource previous = _manualUpdateCts;
            _manualUpdateCts = null;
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

        private void StopUpdateBannerTimer()
        {
            DispatcherTimer timer = _updateBannerTimer;
            _updateBannerTimer = null;
            if (timer != null)
            {
                timer.Stop();
                timer.Tick -= UpdateBannerTimer_Tick;
            }
        }

        private void ShowUpdatedNoticeBanner()
        {
            if (_disposed)
                return;

            StopUpdateBannerTimer();
            _transientUpdateNotice = $"v{AppUpdater.FormatVersion(AppUpdater.GetCurrentVersion())}으로 업데이트되었습니다.";
            UpdateStatusText();

            _updateBannerTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
            {
                Interval = TimeSpan.FromSeconds(5)
            };
            _updateBannerTimer.Tick += UpdateBannerTimer_Tick;
            _updateBannerTimer.Start();
        }

        private void UpdateBannerTimer_Tick(object sender, EventArgs e)
        {
            StopUpdateBannerTimer();
            _transientUpdateNotice = null;
            if (!_disposed)
            {
                UpdateStatusText();
            }
        }

        private async Task RunAutoUpdateAsync()
        {
            if (_disposed || _isCheckingUpdate || _isManualUpdateRunning)
                return;

            CancelPendingUpdate();
            var cts = new CancellationTokenSource();
            _updateCts = cts;
            CancellationToken token = cts.Token;
            _isCheckingUpdate = true;
            DownloadedUpdate downloaded = null;

#pragma warning disable CA1031 // Background auto-update must never crash or surface unhandled exceptions
            try
            {
                downloaded = await AppUpdater.CheckAndDownloadUpdateAsync(token);
                if (downloaded == null)
                    return;

                if (_disposed || token.IsCancellationRequested || _isManualUpdateRunning || !_appSettingsStore.GetAutoUpdateEnabled())
                {
                    AppUpdater.TryDeleteFile(downloaded.TempFilePath);
                    return;
                }

                while ((_isExporting || _isLoadingDocument || _pendingPageSwitchIndex.HasValue) && !_disposed && !token.IsCancellationRequested && !_isManualUpdateRunning)
                {
                    await Task.Delay(250, token);
                }

                if (_disposed || token.IsCancellationRequested || _isManualUpdateRunning || !_appSettingsStore.GetAutoUpdateEnabled())
                {
                    AppUpdater.TryDeleteFile(downloaded.TempFilePath);
                    return;
                }

                if (MessageBox.Show(this,
                    $"v{AppUpdater.FormatVersion(downloaded.TargetVersion)} 업데이트를 받았습니다. 지금 다시 시작해 적용할까요?",
                    DefaultWindowTitle, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes ||
                    _disposed || token.IsCancellationRequested || _isExporting || _isLoadingDocument)
                    return;

                string fileToReopen =
                    (_activeSession != null && _activeSession.IsActive && !string.IsNullOrWhiteSpace(_activeSession.FilePath))
                        ? _activeSession.FilePath
                        : _loadingFilePath;

                if (string.IsNullOrWhiteSpace(fileToReopen) || !File.Exists(fileToReopen))
                {
                    fileToReopen = null;
                }

                bool applied = AppUpdater.TryApplyAndRestart(
                    AppUpdater.GetCurrentExecutablePath(),
                    downloaded.TempFilePath,
                    AppUpdater.GetCurrentVersion(),
                    downloaded.TargetVersion,
                    fileToReopen, expectedDigest: downloaded.Sha256Hex);

                if (applied)
                {
                    Application.Current?.Shutdown(0);
                }
            }
            catch (OperationCanceledException)
            {
                // Expected when window closes while update check/download is in flight.
            }
            catch (Exception ex)
            {
                AppLogger.LogWarning("MainWindow.AutoUpdate", $"Auto-update failed: {ex.Message}");
            }
            finally
            {
                if (downloaded != null) AppUpdater.TryDeleteFile(downloaded.TempFilePath);
                _isCheckingUpdate = false;
            }
#pragma warning restore CA1031
        }

        private void AutoUpdateToggleButton_Click(object sender, RoutedEventArgs e)
        {
            if (_disposed)
                return;

            bool nextEnabled = _appSettingsStore.ToggleAutoUpdateEnabled();
            NotifySettingFailure();
            RefreshSettingsMenuUi();

            if (!nextEnabled)
            {
                CancelPendingUpdate();
            }
            else if (!_skipAutoUpdate &&
                     !_isCheckingUpdate &&
                     !_isManualUpdateRunning &&
                     AppUpdater.IsRepositoryConfigured(AppUpdater.GitHubRepository))
            {
                _ = RunAutoUpdateAsync();
            }
        }

        private void ManualUpdateMenuItemButton_Click(object sender, RoutedEventArgs e)
        {
            _ = RunManualUpdateAsync();
        }

        private async Task RunManualUpdateAsync()
        {
            CloseSettingsMenu();
            if (_disposed || _isManualUpdateRunning)
                return;

            string dialogTitle = $"{DefaultWindowTitle} 업데이트";
            if (_isExporting)
            {
                MessageBox.Show(
                    this,
                    "내보내기가 진행 중입니다.\n완료된 후 다시 시도해 주세요.",
                    dialogTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            CancelPendingUpdate();
            CancelPendingManualUpdate();
            var cts = new CancellationTokenSource();
            _manualUpdateCts = cts;
            CancellationToken token = cts.Token;

            _isManualUpdateRunning = true;
            RefreshSettingsMenuUi();

#pragma warning disable CA1031 // Manual update flow reports unexpected failures cleanly via MessageBox
            try
            {
                UpdateCheckResult checkResult;
                LoadingSplash checkSplash = null;
                try
                {
                    checkSplash = LoadingSplash.Show(
                        this,
                        title: "업데이트 확인 중",
                        subtitle: "최신 버전을 확인하고 있습니다...",
                        initialDelayMs: 120);
                    checkResult = await AppUpdater.CheckForUpdateAsync(token);
                }
                finally
                {
                    checkSplash?.Dispose();
                }

                if (_disposed || token.IsCancellationRequested)
                    return;

                if (checkResult.Status == UpdateCheckStatus.NetworkError ||
                    checkResult.Status == UpdateCheckStatus.ApiError ||
                    checkResult.Status == UpdateCheckStatus.NotConfigured)
                {
                    MessageBox.Show(
                        this,
                        string.IsNullOrWhiteSpace(checkResult.ErrorMessage)
                            ? "업데이트를 확인하는 중 오류가 발생했습니다."
                            : checkResult.ErrorMessage,
                        dialogTitle,
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    return;
                }

                if (checkResult.Status == UpdateCheckStatus.UpToDate || checkResult.AvailableUpdate == null)
                {
                    MessageBox.Show(
                        this,
                        $"현재 최신 버전(v{AppUpdater.FormatVersion(checkResult.CurrentVersion)})을 사용 중입니다.",
                        dialogTitle,
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                string currentVer = AppUpdater.FormatVersion(checkResult.CurrentVersion);
                string latestVer = AppUpdater.FormatVersion(checkResult.AvailableUpdate.TargetVersion);
                MessageBoxResult answer = MessageBox.Show(
                    this,
                    $"새로운 버전이 있습니다. 업데이트하시겠습니까?\n\n현재 버전: v{currentVer}\n최신 버전: v{latestVer}\n\n업데이트를 진행하면 프로그램이 자동으로 재시작됩니다.",
                    dialogTitle,
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question,
                    MessageBoxResult.Yes);

                if (answer != MessageBoxResult.Yes || _disposed || token.IsCancellationRequested)
                    return;

                if (_isExporting)
                {
                    MessageBox.Show(
                        this,
                        "내보내기가 진행 중입니다.\n완료된 후 다시 시도해 주세요.",
                        dialogTitle,
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                UpdateDownloadResult downloadResult;
                LoadingSplash downloadSplash = null;
                try
                {
                    downloadSplash = LoadingSplash.Show(
                        this,
                        title: "업데이트 다운로드 중",
                        subtitle: $"v{latestVer} 버전을 내려받고 있습니다...",
                        initialDelayMs: 80);
                    downloadResult = await AppUpdater.DownloadVerifiedUpdateAsync(checkResult.AvailableUpdate, token);
                }
                finally
                {
                    downloadSplash?.Dispose();
                }

                if (_disposed || token.IsCancellationRequested)
                {
                    if (downloadResult?.Update != null)
                    {
                        AppUpdater.TryDeleteFile(downloadResult.Update.TempFilePath);
                    }
                    return;
                }

                if (!downloadResult.Succeeded || downloadResult.Update == null)
                {
                    MessageBox.Show(
                        this,
                        string.IsNullOrWhiteSpace(downloadResult.ErrorMessage)
                            ? "업데이트 파일을 다운로드하는 중 오류가 발생했습니다."
                            : downloadResult.ErrorMessage,
                        dialogTitle,
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    return;
                }

                string fileToReopen =
                    (_activeSession != null && _activeSession.IsActive && !string.IsNullOrWhiteSpace(_activeSession.FilePath))
                        ? _activeSession.FilePath
                        : _loadingFilePath;

                if (string.IsNullOrWhiteSpace(fileToReopen) || !File.Exists(fileToReopen))
                {
                    fileToReopen = null;
                }

                bool applied = AppUpdater.TryApplyAndRestart(
                    AppUpdater.GetCurrentExecutablePath(),
                    downloadResult.Update.TempFilePath,
                    AppUpdater.GetCurrentVersion(),
                    downloadResult.Update.TargetVersion,
                    fileToReopen, expectedDigest: downloadResult.Update.Sha256Hex);

                if (applied)
                {
                    Application.Current?.Shutdown(0);
                    return;
                }

                MessageBox.Show(
                    this,
                    "업데이트를 적용하는 중 오류가 발생했습니다.\n기존 버전으로 복구되었습니다.",
                    dialogTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch (OperationCanceledException)
            {
                // Expected when window closes while manual update is running.
            }
            catch (Exception ex)
            {
                AppLogger.LogError("MainWindow.ManualUpdate", ex, "Unexpected failure during manual update.");
                if (!_disposed)
                {
                    MessageBox.Show(
                        this,
                        $"업데이트 중 예기치 않은 오류가 발생했습니다.\n\n{ex.Message}",
                        dialogTitle,
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
            }
            finally
            {
                _isManualUpdateRunning = false;
                if (ReferenceEquals(_manualUpdateCts, cts))
                {
                    _manualUpdateCts = null;
                }
                cts.Dispose();
                RefreshSettingsMenuUi();
            }
#pragma warning restore CA1031
        }
    }
}
