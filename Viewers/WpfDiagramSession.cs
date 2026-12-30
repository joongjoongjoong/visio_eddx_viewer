using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using EddxViewer.UI;

namespace EddxViewer.Viewers
{
    /// <summary>
    /// Managed WPF vector diagram session backing EDDX documents and managed VSDX fallback rendering.
    /// </summary>
    public sealed class WpfDiagramSession : IDiagramSession
    {
        private readonly DiagramViewDocument _document;
        private readonly VectorDiagramHost _diagramHost;
        private readonly FrameworkElement _pageSurface;
        private readonly DiagramViewportController _viewport;
        private readonly StaRenderWorker _renderWorker;
        private readonly Shared.LruCache<int, DiagramTextIndex> _textPages =
            new Shared.LruCache<int, DiagramTextIndex>(512, 24 * 1024 * 1024, index => index.Weight);

        internal Task<List<Rect>> FindAsync(int index, string query, int limit, CancellationToken token)
        {
            var page = GetPage(index);
            return _renderWorker.RunAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                if (!_textPages.TryGetValue(index, out var text))
                {
                    text = new DiagramTextIndex(page.GetOrRenderDrawing(cacheResult: false), token);
                    _textPages.Set(index, text);
                }
                var results = new List<Rect>();
                var paper = new Rect(0, 0, page.Width, page.Height);
                foreach (var rect in text.Find(query))
                {
                    token.ThrowIfCancellationRequested();
                    if (!paper.IntersectsWith(rect)) continue;
                    results.Add(rect);
                    if (results.Count >= limit) break;
                }
                return results;
            }, token);
        }

        private DiagramViewPage _currentPage;
        private bool _isActive;
        private bool _disposed;

        public bool IsActive => !_disposed && _isActive;

        public bool UsesWpfViewport => !_disposed && _isActive && _document.Pages.Count > 0;

        public string FilePath => _document.FilePath;

        public int PageCount => _document.Pages.Count;

        public int ActivePageIndex => _currentPage != null ? _currentPage.Index : _document.ActivePageIndex;

        internal DiagramViewPage GetPage(int index)
        {
            if (_disposed || index < 0 || index >= _document.Pages.Count)
                return null;

            return _document.Pages[index];
        }

        internal IReadOnlyList<DiagramViewPage> GetAllPages()
        {
            if (_disposed || _document.Pages.Count == 0)
                return Array.Empty<DiagramViewPage>();

            return _document.Pages.ToArray();
        }

        public event Action<bool> StateChanged;

        public WpfDiagramSession(
            DiagramViewDocument document,
            VectorDiagramHost diagramHost,
            FrameworkElement pageSurface,
            DiagramViewportController viewport,
            StaRenderWorker renderWorker)
        {
            _document = document ?? throw new ArgumentNullException(nameof(document));
            _diagramHost = diagramHost ?? throw new ArgumentNullException(nameof(diagramHost));
            _pageSurface = pageSurface ?? throw new ArgumentNullException(nameof(pageSurface));
            _viewport = viewport ?? throw new ArgumentNullException(nameof(viewport));
            _renderWorker = renderWorker ?? throw new ArgumentNullException(nameof(renderWorker));
        }

        public IReadOnlyList<string> GetPageNames()
        {
            if (_disposed || _document.Pages.Count == 0)
                return Array.Empty<string>();

            var names = new string[_document.Pages.Count];
            for (int i = 0; i < _document.Pages.Count; i++)
            {
                string name = _document.Pages[i].Name;
                names[i] = string.IsNullOrWhiteSpace(name)
                    ? "Page-" + (i + 1).ToString(CultureInfo.InvariantCulture)
                    : name;
            }

            return names;
        }

        public int GetRecommendedSplashDelayMs(int pageIndex)
        {
            if (_disposed || pageIndex < 0 || pageIndex >= _document.Pages.Count)
                return -1;

            return _document.Pages[pageIndex].IsCached ? -1 : 100;
        }

        public async Task<object> PreparePageAsync(int pageIndex, CancellationToken cancellationToken)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(WpfDiagramSession));

            if (pageIndex < 0 || pageIndex >= _document.Pages.Count)
                return null;

            DiagramViewPage targetPage = _document.Pages[pageIndex];
            if (targetPage.IsCached)
            {
                return targetPage.GetOrRenderDrawing();
            }

            DrawingGroup drawing = await _renderWorker.RunAsync(
                () => targetPage.GetOrRenderDrawing(cacheResult: false),
                cancellationToken);
            return drawing;
        }

        public bool ApplyPage(int pageIndex, object preparedState)
        {
            if (_disposed || !_isActive || pageIndex < 0 || pageIndex >= _document.Pages.Count)
                return false;

            DiagramViewPage targetPage = _document.Pages[pageIndex];
            DrawingGroup drawing = (preparedState as DrawingGroup) ?? targetPage.GetOrRenderDrawing();
            if (drawing != null)
            {
                targetPage.SetCachedDrawing(drawing);
            }

            _currentPage = targetPage;
            _document.ActivePageIndex = pageIndex;
            _diagramHost.SetDrawing(drawing, targetPage.Width, targetPage.Height);
            _pageSurface.Width = targetPage.Width;
            _pageSurface.Height = targetPage.Height;
            _pageSurface.Visibility = Visibility.Visible;
            EvictOtherPages(pageIndex);
            StateChanged?.Invoke(false);
            return true;
        }

        private void EvictOtherPages(int activePageIndex)
        {
            for (int i = 0; i < _document.Pages.Count; i++)
            {
                if (i != activePageIndex)
                {
                    _document.Pages[i]?.ClearCachedDrawing();
                }
            }
        }

        public void ActivateHost()
        {
            if (_disposed)
                return;

            _isActive = true;
            if (_document.Pages.Count > 0)
            {
                _pageSurface.Visibility = Visibility.Visible;
                if (_currentPage != null)
                {
                    _diagramHost.SetDrawing(_currentPage.GetOrRenderDrawing(), _currentPage.Width, _currentPage.Height);
                    _pageSurface.Width = _currentPage.Width;
                    _pageSurface.Height = _currentPage.Height;
                }
            }
            else
            {
                _pageSurface.Visibility = Visibility.Collapsed;
                _diagramHost.SetDrawing(null, 0.0, 0.0);
            }
        }

        public void DeactivateHost()
        {
            _isActive = false;
            _viewport.Reset();
            _pageSurface.Visibility = Visibility.Collapsed;
            _diagramHost.SetDrawing(null, 0.0, 0.0);
        }

        public void OnWindowActivityChanged(bool isWindowActiveAndVisible)
        {
            // Managed WPF vector surface is event-driven and runs no background polling timers.
        }

        public void FitToWindow()
        {
            if (UsesWpfViewport)
            {
                _viewport.FitToWindow();
            }
        }

        public void ZoomBy(double factor)
        {
            if (UsesWpfViewport)
            {
                _viewport.ZoomBy(factor);
            }
        }

        public string FormatWindowTitle(string defaultTitle)
        {
            if (string.IsNullOrEmpty(_document.FilePath))
                return defaultTitle;

            return $"{Path.GetFileName(_document.FilePath)} - {defaultTitle}";
        }

        public string FormatStatusText()
        {
            if (!IsActive || _currentPage == null)
                return string.Empty;

            return string.Format(
                CultureInfo.InvariantCulture,
                "{0} × {1} px  |  {2}%",
                Math.Round(_currentPage.Width),
                Math.Round(_currentPage.Height),
                _viewport.ZoomPercent) + (string.IsNullOrEmpty(_currentPage.RenderWarning) ? "" : "  |  일부 요소 대체·생략");
        }

        public void Dispose()
        {
            if (_disposed)
            {
                GC.SuppressFinalize(this);
                return;
            }

            _disposed = true;
            _isActive = false;
            _currentPage = null;
            StateChanged = null;
            _document.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
