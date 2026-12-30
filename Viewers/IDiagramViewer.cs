using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Media;

namespace EddxViewer.Viewers
{
    public sealed class DiagramViewDocument : IDisposable
    {
        private int _disposed;

        public string FilePath { get; set; }
        public string FormatName { get; set; }
        public int ActivePageIndex { get; set; }
        public List<DiagramViewPage> Pages { get; } = new List<DiagramViewPage>();

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                GC.SuppressFinalize(this);
                return;
            }

            for (int i = 0; i < Pages.Count; i++)
            {
                Pages[i]?.ReleaseResources();
            }
            Pages.Clear();
            GC.SuppressFinalize(this);
        }
    }

    public sealed class DiagramViewPage
    {
        private readonly object _renderLock = new object();
        private volatile DrawingGroup _cachedDrawing;
        private volatile Func<DrawingGroup> _render;
        private volatile bool _released;

        internal EddxViewer.Shared.DocumentVersion SourceVersion { get; set; }
        public string RenderWarning { get; private set; }
        public string SourcePageId { get; set; }
        public int Index { get; set; }
        public string Name { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }

        public Func<DrawingGroup> Render
        {
            get => _render;
            set => _render = value;
        }

        public bool RetainRenderDelegate { get; set; }

        public bool IsCached => !_released && _cachedDrawing != null;

        public DrawingGroup GetOrRenderDrawing()
        {
            return GetOrRenderDrawing(cacheResult: true);
        }

        internal DrawingGroup GetOrRenderDrawing(bool cacheResult)
        {
            if (_released)
                return null;

            DrawingGroup cached = _cachedDrawing;
            if (cached != null)
                return cached;

            lock (_renderLock)
            {
                if (_released)
                    return null;

                cached = _cachedDrawing;
                if (cached != null)
                    return cached;

                Func<DrawingGroup> renderDelegate = _render;
                if (renderDelegate != null)
                {
                    SourceVersion?.Validate();
                    DrawingGroup rendered;
                    var prior = Shared.RenderJob.Report;
                    RenderWarning = null;
                    Shared.RenderJob.Report = message => RenderWarning ??= message;
                    try { rendered = renderDelegate() ?? new DrawingGroup(); }
                    finally { Shared.RenderJob.Report = prior; }
                    SourceVersion?.Validate();
                    // Immediately release closure capturing parsed page/document models and raw media buffers (ARCH-06)
                    // unless the page is configured for repeatable lazy rendering.
                    if (cacheResult && !RetainRenderDelegate)
                    {
                        _render = null;
                    }

                    if (_released)
                    {
                        _cachedDrawing = null;
                        return null;
                    }

                    if (!rendered.IsFrozen && rendered.CanFreeze)
                    {
                        rendered.Freeze();
                    }

                    if (cacheResult)
                    {
                        _cachedDrawing = rendered;
                        Thread.MemoryBarrier();
                        if (_released)
                        {
                            _cachedDrawing = null;
                            return null;
                        }
                    }

                    return rendered;
                }

                return null;
            }
        }

        internal void SetCachedDrawing(DrawingGroup drawing)
        {
            if (_released || drawing == null)
                return;

            if (!drawing.IsFrozen && drawing.CanFreeze)
            {
                drawing.Freeze();
            }

            _cachedDrawing = drawing;
            Thread.MemoryBarrier();
            if (_released)
            {
                _cachedDrawing = null;
            }
        }

        internal void ClearCachedDrawing()
        {
            if (RetainRenderDelegate || _render != null)
            {
                _cachedDrawing = null;
            }
        }

        internal void ReleaseResources()
        {
            _released = true;
            _render = null;
            Thread.MemoryBarrier();
            _cachedDrawing = null;
        }
    }

    public interface IDiagramViewer
    {
        string FormatName { get; }
        bool CanOpen(string extension);
        DiagramViewDocument Load(string filePath, double pixelsPerDip = 1.0);
        DiagramViewDocument Load(string filePath, double pixelsPerDip, CancellationToken cancellationToken);
    }

    public static class DiagramViewerDispatcher
    {
        public const string SupportedExtensionsDisplay = ".eddx, .vsdx";

        public const string OpenFileDialogFilter =
            "다이어그램 파일 (*.eddx;*.vsdx)|*.eddx;*.vsdx|" +
            "EdrawMax 파일 (*.eddx)|*.eddx|" +
            "Visio 파일 (*.vsdx)|*.vsdx";

        private static readonly IDiagramViewer[] Viewers =
        {
            new EddxDiagramViewer(),
            new Vsdx.VsdxDiagramViewer()
        };

        public static bool IsVisioFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return false;

            return string.Equals(Path.GetExtension(filePath), ".vsdx", StringComparison.OrdinalIgnoreCase);
        }

        public static bool CanFallbackToManagedVsdx(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return false;

            return string.Equals(Path.GetExtension(filePath), ".vsdx", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsSupportedFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return false;

            string ext = Path.GetExtension(filePath);
            for (int i = 0; i < Viewers.Length; i++)
            {
                if (Viewers[i].CanOpen(ext))
                    return true;
            }

            return false;
        }

        public static DiagramViewDocument Load(string filePath, double pixelsPerDip = 1.0)
        {
            return Load(filePath, pixelsPerDip, CancellationToken.None);
        }

        public static DiagramViewDocument Load(string filePath, double pixelsPerDip, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(filePath))
                throw new FileNotFoundException("파일을 찾을 수 없습니다.", filePath);

            string ext = Path.GetExtension(filePath);
            IDiagramViewer matchedViewer = null;
            for (int i = 0; i < Viewers.Length; i++)
            {
                if (Viewers[i].CanOpen(ext))
                {
                    matchedViewer = Viewers[i];
                    break;
                }
            }

            if (matchedViewer == null)
            {
                throw new NotSupportedException(
                    $"지원하지 않는 파일 형식입니다: {ext}\n지원 형식: {SupportedExtensionsDisplay}");
            }

            if (!File.Exists(filePath))
                throw new FileNotFoundException("파일을 찾을 수 없습니다.", filePath);

            cancellationToken.ThrowIfCancellationRequested();
            return matchedViewer.Load(filePath, pixelsPerDip, cancellationToken);
        }
    }
}
