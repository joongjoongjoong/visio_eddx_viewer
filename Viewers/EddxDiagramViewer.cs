using System;
using System.Threading;
using EddxViewer.Parsing;

namespace EddxViewer.Viewers
{
    public sealed class EddxDiagramViewer : IDiagramViewer
    {
        public string FormatName => "EDDX";

        public bool CanOpen(string extension)
        {
            return string.Equals(extension, ".eddx", StringComparison.OrdinalIgnoreCase);
        }

        public DiagramViewDocument Load(string filePath, double pixelsPerDip = 1.0)
        {
            return Load(filePath, pixelsPerDip, CancellationToken.None);
        }

        public DiagramViewDocument Load(string filePath, double pixelsPerDip, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var version = new EddxViewer.Shared.DocumentVersion(filePath);

            EddxParser.EddxLazyDocument lazyDoc = EddxParser.LoadLazy(filePath);
            cancellationToken.ThrowIfCancellationRequested();

            version.Validate();
            var viewDoc = new DiagramViewDocument
            {
                FilePath = lazyDoc.FilePath,
                FormatName = FormatName,
                ActivePageIndex = lazyDoc.Metadata.ActivePageIndex
            };

            double safeDpi = (double.IsNaN(pixelsPerDip) || double.IsInfinity(pixelsPerDip) || pixelsPerDip <= 0.1)
                ? 1.0
                : pixelsPerDip;

            try
            {
                for (int i = 0; i < lazyDoc.Pages.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    EddxParser.LazyPageEntry pageEntry = lazyDoc.Pages[i];
                    viewDoc.Pages.Add(new DiagramViewPage
                    {
                        Index = pageEntry.Index,
                        Name = pageEntry.Name,
                        Width = pageEntry.Width,
                        Height = pageEntry.Height,
                        SourceVersion = version,
                        RetainRenderDelegate = true,
                        Render = () => EddxParser.RenderLazyPage(lazyDoc, pageEntry, safeDpi)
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
