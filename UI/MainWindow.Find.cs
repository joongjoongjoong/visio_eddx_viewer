using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using EddxViewer.Shared;
using EddxViewer.Viewers;
using EddxViewer.Viewers.Vsdx;

namespace EddxViewer
{
    public sealed partial class MainWindow
    {
        private const int MaxFindHits = 10000;
        private readonly List<(int Page, Rect Bounds)> _hits = new List<(int, Rect)>();
        private CancellationTokenSource _findCts;
        private int _hitIndex = -1;
        private int _findVersion;
        private int? _findPageVersion;
        private int _skippedPages;

        private void FindButton_Click(object sender, RoutedEventArgs e) => OpenFind();

        private async void OpenFind()
        {
            if (_disposed || _isLoadingDocument || _isExporting) return;
            if (_activeSession is NativeVisioSession native)
            {
                if (MessageBox.Show(this, "전체 페이지를 검색하려면 자체 뷰어로 전환해야 합니다. 전환할까요?",
                    DefaultWindowTitle, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                await LoadDocumentAsync(native.FilePath, native.ActivePageIndex, forceManagedViewer: true);
            }
            if (_disposed || _activeSession?.UsesWpfViewport != true) return;
            FindBar.Visibility = Visibility.Visible;
            FindQuery.Focus();
            FindQuery.SelectAll();
        }

        private void ClearFind()
        {
            _findVersion++;
            if (_findPageVersion == _pageSwitchVersion && _pendingPageSwitchIndex.HasValue)
            {
                _pageSwitchVersion++;
                CancelPendingPageSwitch();
                if (!_disposed && _activeSession?.UsesWpfViewport == true)
                {
                    StyleSheetTabs(_activeSession.ActivePageIndex);
                    UpdateExportButtonState();
                }
            }
            _findPageVersion = null;
            _findCts?.Cancel();
            _findCts = null;
            _hits.Clear();
            _hitIndex = -1;
            _skippedPages = 0;
            FindMarker.Visibility = Visibility.Collapsed;
            FindStatus.Text = "전체 페이지 · Enter";
        }

        private void CloseFind()
        {
            ClearFind();
            FindBar.Visibility = Visibility.Collapsed;
        }

        private void CloseFind_Click(object sender, RoutedEventArgs e) => CloseFind();
        private void FindQuery_Changed(object sender, TextChangedEventArgs e) => ClearFind();
        private void NextFind_Click(object sender, RoutedEventArgs e) => MoveFind(1);
        private void PreviousFind_Click(object sender, RoutedEventArgs e) => MoveFind(-1);

        private async void MoveFind(int direction)
        {
            if (_disposed || _isLoadingDocument || _isExporting || !(_activeSession is WpfDiagramSession session)) return;
            string query = FindQuery.Text.Trim();
            if (query.Length == 0) { FindQuery.Focus(); return; }
            if (_hits.Count > 0)
            {
                if (direction > 0 && _hitIndex == _hits.Count - 1)
                {
                    // More pages may still contribute results.
                    if (_findCts != null) return;
                    int version = _findVersion;
                    MessageBox.Show(this, "마지막 검색 결과입니다.\n확인을 누르면 첫 번째 결과로 이동합니다.",
                        "텍스트 검색", MessageBoxButton.OK, MessageBoxImage.Information);
                    if (_disposed || version != _findVersion) return;
                }
                await RevealHitAsync((_hitIndex + direction + _hits.Count) % _hits.Count);
                return;
            }
            if (_findCts != null) return;
            ClearFind();
            using (var cts = new CancellationTokenSource())
            {
                _findCts = cts;
                int firstPage = session.ActivePageIndex;
                try
                {
                    for (int i = 0; i < session.PageCount && _hits.Count < MaxFindHits; i++)
                    {
                        int page = (firstPage + i) % session.PageCount;
                        FindStatus.Text = $"검색 중 {i + 1}/{session.PageCount} · {_hits.Count}건";
                        List<Rect> matches;
                        try
                        {
                            matches = await session.FindAsync(page, query, MaxFindHits - _hits.Count, cts.Token);
                        }
                        catch (Exception ex) when (!(ex is OperationCanceledException) && !(ex is OutOfMemoryException))
                        {
                            cts.Token.ThrowIfCancellationRequested();
                            AppLogger.LogError("MainWindow.Find", ex, $"Page {page + 1}");
                            _skippedPages++;
                            continue;
                        }
                        cts.Token.ThrowIfCancellationRequested();
                        foreach (Rect match in matches) _hits.Add((page, match));
                        if (_hitIndex < 0 && _hits.Count > 0 && direction > 0)
                            await RevealHitAsync(0);
                        cts.Token.ThrowIfCancellationRequested();
                    }
                    if (direction < 0 && _hits.Count > 0) await RevealHitAsync(_hits.Count - 1);
                }
                catch (OperationCanceledException) { }
                finally
                {
                    if (_findCts == cts)
                    {
                        _findCts = null;
                        ShowFindCount();
                    }
                }
            }
        }

        private void ShowFindCount()
        {
            string count = _hits.Count == 0 ? "결과 없음" : $"{_hitIndex + 1} / {_hits.Count}";
            if (_hits.Count == MaxFindHits) count += "+";
            if (_skippedPages > 0) count += $" · {_skippedPages}쪽 제외";
            FindStatus.Text = count;
        }

        private async Task RevealHitAsync(int index)
        {
            int version = ++_findVersion;
            _hitIndex = index;
            var hit = _hits[index];
            ShowFindCount();
            int pageVersion = _pageSwitchVersion;
            if (_activeSession.ActivePageIndex != hit.Page || _pendingPageSwitchIndex.HasValue)
            {
                Task change = SelectPageAsync(hit.Page, showDelayedSplash: false);
                pageVersion = _pageSwitchVersion;
                _findPageVersion = pageVersion;
                await change;
                if (_findPageVersion == pageVersion) _findPageVersion = null;
            }
            if (_disposed || version != _findVersion) return;
            // Let the pending page layout and FitToWindow complete first.
            await Dispatcher.InvokeAsync(() =>
            {
                if (_disposed || version != _findVersion || pageVersion != _pageSwitchVersion ||
                    _activeSession?.ActivePageIndex != hit.Page) return;
                Rect bounds = hit.Bounds;
                _viewport.Reveal(bounds);
                double padding = 3 / CanvasScale.ScaleX;
                bounds.Inflate(padding, padding);
                Canvas.SetLeft(FindMarker, bounds.Left);
                Canvas.SetTop(FindMarker, bounds.Top);
                FindMarker.Width = bounds.Width;
                FindMarker.Height = bounds.Height;
                FindMarker.StrokeThickness = 2 / CanvasScale.ScaleX;
                FindMarker.Visibility = Visibility.Visible;
            }, DispatcherPriority.Background);
        }
    }
}
