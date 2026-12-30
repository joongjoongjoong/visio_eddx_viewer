using System;
using System.Collections.Generic;
using System.Threading;

namespace EddxViewer.Viewers.Vsdx
{
    public sealed class VsdxDiagramViewer : IDiagramViewer
    {
        private const double DipPerInch = 96.0;

        public string FormatName => "VSDX";

        public bool CanOpen(string extension)
        {
            return string.Equals(extension, ".vsdx", StringComparison.OrdinalIgnoreCase);
        }

        public DiagramViewDocument Load(string filePath, double pixelsPerDip = 1.0)
        {
            return Load(filePath, pixelsPerDip, CancellationToken.None);
        }

        public DiagramViewDocument Load(string filePath, double pixelsPerDip, CancellationToken cancellationToken)
        {
            return LoadForTabs(filePath, pixelsPerDip, cancellationToken, null);
        }

        internal static DiagramViewDocument LoadForTabs(string filePath, double pixelsPerDip,
            CancellationToken cancellationToken, IReadOnlyList<string> nativeTabs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var version = new EddxViewer.Shared.DocumentVersion(filePath);

            VsdxParser.VsdxLazyDocument lazyDoc = VsdxParser.LoadLazy(filePath);
            cancellationToken.ThrowIfCancellationRequested();

            version.Validate();
            var viewDoc = new DiagramViewDocument
            {
                FilePath = lazyDoc.Metadata.FilePath,
                FormatName = "VSDX",
                ActivePageIndex = 0
            };

            double safeDpi = (double.IsNaN(pixelsPerDip) || double.IsInfinity(pixelsPerDip) || pixelsPerDip <= 0.1)
                ? 1.0
                : pixelsPerDip;

            var displayPages = new List<VsdxParser.LazyPageEntry>(lazyDoc.AllPages.Count);
            for (int i = 0; i < lazyDoc.AllPages.Count; i++)
            {
                if (!lazyDoc.AllPages[i].Metadata.IsBackground)
                {
                    displayPages.Add(lazyDoc.AllPages[i]);
                }
            }

            if (nativeTabs != null)
            {
                // ActiveX also exposes background sheets, usually after the foreground tabs.
                // Match by unique display name, never by ZIP order or a clamped index.
                var lookup = new Dictionary<string, VsdxParser.LazyPageEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in lazyDoc.AllPages)
                {
                    string name = entry.Metadata.Name;
                    if (string.IsNullOrEmpty(name) || lookup.ContainsKey(name))
                        throw new InvalidOperationException("페이지 이름이 없거나 중복되어 Native 탭을 식별할 수 없습니다.");
                    lookup.Add(name, entry);
                }
                displayPages.Clear();
                foreach (string tab in nativeTabs)
                {
                    if (string.IsNullOrEmpty(tab) || !lookup.TryGetValue(tab, out var entry))
                        throw new InvalidOperationException("Native 페이지를 원본과 연결할 수 없습니다. 파일을 다시 열어 주세요.");
                    lookup.Remove(tab);
                    displayPages.Add(entry);
                }
                if (displayPages.Count == 0)
                    throw new InvalidOperationException("Native 페이지 목록이 비어 있습니다.");
            }
            if (displayPages.Count == 0)
            {
                displayPages.AddRange(lazyDoc.AllPages);
            }

            try
            {
                for (int i = 0; i < displayPages.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    VsdxParser.LazyPageEntry pageEntry = displayPages[i];
                    VsdxPage pageMeta = pageEntry.Metadata;
                    if (!string.IsNullOrEmpty(lazyDoc.ActivePageId) && lazyDoc.ActivePageId == pageMeta.Id)
                        viewDoc.ActivePageIndex = i;
                    viewDoc.Pages.Add(new DiagramViewPage
                    {
                        Index = i,
                        SourcePageId = pageMeta.Id,
                        Name = pageMeta.Name,
                        Width = pageMeta.WidthInches * DipPerInch,
                        Height = pageMeta.HeightInches * DipPerInch,
                        SourceVersion = version,
                        RetainRenderDelegate = true,
                        Render = () => VsdxParser.RenderLazyPage(lazyDoc, pageEntry, safeDpi)
                    });
                }

                return viewDoc;
            }
            catch
            {
                viewDoc.Dispose();
                throw;
            }
        }
    }
}
