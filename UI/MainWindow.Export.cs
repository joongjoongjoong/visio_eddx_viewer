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
        private enum DiagramExportMode
        {
            CurrentPagePdf,
            AllPagesPdf,
            CurrentPagePng,
            AllPagesPng
        }

        private void ExportPopup_Opened(object sender, EventArgs e)
        {
            if (ExportMenuButton != null)
            {
                ExportMenuButton.IsChecked = true;
            }
        }

        private void ExportPopup_Closed(object sender, EventArgs e)
        {
            if (ExportMenuButton != null)
            {
                ExportMenuButton.IsChecked = false;
            }
        }

        private void ExportCurrentPdfButton_Click(object sender, RoutedEventArgs e)
        {
            CloseExportMenu();
            _ = ExecuteExportAsync(DiagramExportMode.CurrentPagePdf);
        }

        private void ExportAllPdfButton_Click(object sender, RoutedEventArgs e)
        {
            CloseExportMenu();
            _ = ExecuteExportAsync(DiagramExportMode.AllPagesPdf);
        }

        private void ExportCurrentPngButton_Click(object sender, RoutedEventArgs e)
        {
            CloseExportMenu();
            _ = ExecuteExportAsync(DiagramExportMode.CurrentPagePng);
        }

        private void ExportAllPngButton_Click(object sender, RoutedEventArgs e)
        {
            CloseExportMenu();
            _ = ExecuteExportAsync(DiagramExportMode.AllPagesPng);
        }

        private async Task ExecuteExportAsync(DiagramExportMode mode)
        {
            if (_disposed || _isExporting || _isLoadingDocument || _pendingPageSwitchIndex.HasValue)
                return;

            IDiagramSession session = _activeSession;
            if (session == null || !session.IsActive || session.PageCount <= 0)
                return;

            var nativeVersion = (session as NativeVisioSession)?.SourceVersion;
            string sourceFilePath = session.FilePath;
            int pageCount = session.PageCount;
            int pageIndex = Math.Max(0, Math.Min(pageCount - 1, session.ActivePageIndex));
            IReadOnlyList<string> pageNames = session.GetPageNames();
            string activePageName = pageIndex < pageNames.Count ? pageNames[pageIndex] : null;

            string sourceDir = null;
            try
            {
                sourceDir = !string.IsNullOrWhiteSpace(sourceFilePath) ? Path.GetDirectoryName(sourceFilePath) : null;
                if (!string.IsNullOrEmpty(sourceDir) && !Directory.Exists(sourceDir))
                {
                    sourceDir = null;
                }
            }
            catch
            {
                sourceDir = null;
            }

            bool splitLarge = SplitLargePdf.IsChecked == true;
            List<string> plannedPaths = null;
            string targetPath = null;
            string targetFolder = null;

            switch (mode)
            {
                case DiagramExportMode.CurrentPagePdf:
                {
                    var dlg = new SaveFileDialog
                    {
                        Title = "현재 페이지 PDF로 내보내기",
                        Filter = "PDF 문서 (*.pdf)|*.pdf",
                        DefaultExt = ".pdf",
                        AddExtension = true,
                        OverwritePrompt = true,
                        FileName = DiagramExporter.BuildDefaultSingleFileName(sourceFilePath, activePageName, pageCount, ".pdf")
                    };
                    if (!string.IsNullOrEmpty(sourceDir))
                        dlg.InitialDirectory = sourceDir;
                    if (dlg.ShowDialog(this) != true)
                        return;
                    targetPath = dlg.FileName;
                    break;
                }

                case DiagramExportMode.AllPagesPdf:
                {
                    var dlg = new SaveFileDialog
                    {
                        Title = "전체 페이지 PDF로 내보내기",
                        Filter = "PDF 문서 (*.pdf)|*.pdf",
                        DefaultExt = ".pdf",
                        AddExtension = true,
                        OverwritePrompt = true,
                        FileName = DiagramExporter.BuildDefaultSingleFileName(sourceFilePath, null, 1, ".pdf")
                    };
                    if (!string.IsNullOrEmpty(sourceDir))
                        dlg.InitialDirectory = sourceDir;
                    if (dlg.ShowDialog(this) != true)
                        return;
                    targetPath = dlg.FileName;
                    break;
                }

                case DiagramExportMode.CurrentPagePng:
                {
                    var dlg = new SaveFileDialog
                    {
                        Title = "현재 페이지 PNG로 내보내기",
                        Filter = "PNG 이미지 (*.png)|*.png",
                        DefaultExt = ".png",
                        AddExtension = true,
                        OverwritePrompt = true,
                        FileName = DiagramExporter.BuildDefaultSingleFileName(sourceFilePath, activePageName, pageCount, ".png")
                    };
                    if (!string.IsNullOrEmpty(sourceDir))
                        dlg.InitialDirectory = sourceDir;
                    if (dlg.ShowDialog(this) != true)
                        return;
                    targetPath = dlg.FileName;
                    break;
                }

                case DiagramExportMode.AllPagesPng:
                {
                    string picked = ModernFolderPicker.PickFolder(this, "각 페이지 PNG를 저장할 폴더 선택", sourceDir);
                    if (string.IsNullOrWhiteSpace(picked))
                        return;

                    IReadOnlyList<string> expectedNames = pageNames.Count > 0 ? pageNames : BuildFallbackPageNames(pageCount);
                    plannedPaths = DiagramExporter.BuildPagePngFilePaths(picked, sourceFilePath, expectedNames);
                    bool anyExists = false;
                    for (int i = 0; i < plannedPaths.Count; i++)
                    {
                        if (File.Exists(plannedPaths[i]))
                        {
                            anyExists = true;
                            break;
                        }
                    }

                    if (anyExists)
                    {
                        MessageBoxResult overwrite = MessageBox.Show(
                            this,
                            "선택한 폴더에 같은 이름의 PNG 파일이 이미 있습니다.\n덮어쓰시겠습니까?",
                            DefaultWindowTitle,
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Question);
                        if (overwrite != MessageBoxResult.Yes)
                            return;
                    }

                    targetFolder = picked;
                    break;
                }
            }

            if (_disposed || !ReferenceEquals(_activeSession, session) || !session.IsActive ||
                _pendingPageSwitchIndex.HasValue || session.ActivePageIndex != pageIndex)
                return;

            CancelPendingExport();
            var cts = new CancellationTokenSource();
            _exportCts = cts;
            CancellationToken ct = cts.Token;

            double pixelsPerDip = WindowChromeDpiHelper.GetPixelsPerDip(this);
            var wpfSession = session as WpfDiagramSession;

            int filesWritten = 0;
            string splashSubtitle = mode switch
            {
                DiagramExportMode.CurrentPagePdf => "현재 페이지를 PDF로 내보내는 중...",
                DiagramExportMode.AllPagesPdf => "전체 페이지를 PDF로 내보내는 중...",
                DiagramExportMode.CurrentPagePng => "현재 페이지를 PNG로 내보내는 중...",
                DiagramExportMode.AllPagesPng => "각 페이지를 PNG로 내보내는 중...",
                _ => "내보내는 중..."
            };

            _isExporting = true;
            Cursor = Cursors.Wait;
            UpdateExportButtonState();
            StatusText.Text = "내보내는 중...";

            LoadingSplash splash = null;
            try
            {
                splash = LoadingSplash.Show(this, title: "내보내는 중", subtitle: splashSubtitle, initialDelayMs: 80);

                var sessionPages = wpfSession?.GetAllPages();
                var result = await _loadCoordinator.RunOnRenderWorkerAsync(() =>
                {
                    nativeVersion?.Validate();
                    using var nativeDoc = sessionPages == null
                        ? VsdxDiagramViewer.LoadForTabs(sourceFilePath, pixelsPerDip, ct, pageNames)
                        : null;
                    nativeVersion?.Validate();
                    var all = sessionPages ?? nativeDoc.Pages;
                    if (pageIndex < 0 || pageIndex >= all.Count || all.Count != pageNames.Count)
                        throw new InvalidOperationException("페이지 구성이 변경되었습니다. 파일을 다시 열어 주세요.");
                    bool single = mode == DiagramExportMode.CurrentPagePdf || mode == DiagramExportMode.CurrentPagePng;
                    IReadOnlyList<DiagramViewPage> selected = single ? new[] { all[pageIndex] } : all;
                    if (mode == DiagramExportMode.AllPagesPng)
                    {
                        for (int i = 0; i < selected.Count; i++)
                        {
                            DiagramExporter.ExportSinglePagePng(selected[i], plannedPaths[i], ct);
                            Interlocked.Increment(ref filesWritten);
                        }
                    }
                    else if (mode == DiagramExportMode.CurrentPagePng)
                        DiagramExporter.ExportSinglePagePng(selected[0], targetPath, ct);
                    else
                        DiagramExporter.ExportPagesToPdf(selected, targetPath, ct, splitLarge: splitLarge);
                    int warnings = 0;
                    foreach (var page in selected)
                        if (!string.IsNullOrEmpty(page.RenderWarning)) warnings++;
                    return (Count: selected.Count, Warnings: warnings);
                }, ct);
                string firstCreatedFile = targetPath ?? plannedPaths[0];
                int exportedCount = result.Count;

                splash?.Dispose();
                splash = null;

                if (_disposed)
                    return;

                string summaryPath = mode == DiagramExportMode.AllPagesPng
                    ? $"{targetFolder} ({exportedCount.ToString(CultureInfo.InvariantCulture)}개 파일)"
                    : targetPath;

                if (result.Warnings > 0)
                    summaryPath += $"\n일부 요소가 대체되거나 생략된 페이지가 {result.Warnings}개 있습니다. 결과를 확인하세요.";
                MessageBoxResult openFolder = MessageBox.Show(
                    this,
                    $"내보내기가 완료되었습니다.\n\n{summaryPath}\n\n저장 폴더를 여시겠습니까?",
                    DefaultWindowTitle,
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);

                if (openFolder == MessageBoxResult.Yes)
                {
                    OpenExplorerLocation(firstCreatedFile, targetFolder);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                splash?.Dispose();
                splash = null;

                AppLogger.LogError("MainWindow.ExecuteExportAsync", ex, $"Export failed (mode={mode}) for '{sourceFilePath}'.");
                if (!_disposed)
                {
                    MessageBox.Show(
                        this,
                        $"내보내기에 실패했습니다.\n\n{ex.Message}",
                        DefaultWindowTitle,
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
            }
            finally
            {
                splash?.Dispose();
                if (ReferenceEquals(_exportCts, cts))
                {
                    _exportCts = null;
                }
                cts.Dispose();

                int completed = Volatile.Read(ref filesWritten);
                if (!_disposed && completed > 0 && plannedPaths != null && completed < plannedPaths.Count)
                {
                    string last = Path.GetFileName(plannedPaths[completed - 1]);
                    MessageBox.Show(this, $"PNG {plannedPaths.Count}개 중 {completed}개를 저장했습니다.\n마지막 파일 — {last}\n{targetFolder}",
                        DefaultWindowTitle, MessageBoxButton.OK, MessageBoxImage.Information);
                }
                _isExporting = false;
                if (!_disposed)
                {
                    Cursor = Cursors.Arrow;
                    UpdateExportButtonState();
                    UpdateStatusText();
                }
            }
        }

        private static string[] BuildFallbackPageNames(int pageCount)
        {
            var names = new string[pageCount];
            for (int i = 0; i < pageCount; i++)
            {
                names[i] = "Page-" + (i + 1).ToString(CultureInfo.InvariantCulture);
            }
            return names;
        }
    }
}
