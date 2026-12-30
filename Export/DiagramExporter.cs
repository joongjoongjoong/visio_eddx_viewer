using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EddxViewer.Viewers;
using EddxViewer.Rendering;

namespace EddxViewer.Export
{
    /// <summary>
    /// Exports rendered diagram pages to high-DPI PNG images or multi-page PDF 1.4 documents.
    /// Rendering helpers must be invoked on an STA thread.
    /// </summary>
    internal static class DiagramExporter
    {
        public const double DefaultRenderScale = 2.0;
        public const int MaxPixelEdge = 4096;
        public const long MaxTotalPixels = 16_777_216L;

        private const double FallbackPageWidth = 800.0;
        private const double FallbackPageHeight = 600.0;
        private const double DipToPdfPoint = 72.0 / 96.0;

        private static readonly HashSet<string> ReservedWindowsNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        internal static (int PixelWidth, int PixelHeight) ComputeExportPixelSize(
            double pageWidth,
            double pageHeight,
            double targetScale = DefaultRenderScale,
            int maxEdge = MaxPixelEdge,
            long maxPixels = MaxTotalPixels)
        {
            double w = NormalizeDimension(pageWidth, FallbackPageWidth);
            double h = NormalizeDimension(pageHeight, FallbackPageHeight);
            double scale = targetScale > 0.0 && !double.IsNaN(targetScale) && !double.IsInfinity(targetScale)
                ? targetScale
                : DefaultRenderScale;

            int safeMaxEdge = Math.Max(1, maxEdge);
            long safeMaxPixels = Math.Max(1L, maxPixels);

            double longest = Math.Max(w, h);
            double edgeCapScale = safeMaxEdge / longest;
            double areaCapScale = Math.Sqrt(safeMaxPixels / (w * h));
            double clampedScale = Math.Min(scale, Math.Min(edgeCapScale, areaCapScale));

            int pxW = Math.Max(1, Math.Min(safeMaxEdge, (int)Math.Round(w * clampedScale)));
            int pxH = Math.Max(1, Math.Min(safeMaxEdge, (int)Math.Round(h * clampedScale)));
            return (pxW, pxH);
        }

        internal static string SanitizeFileNameSegment(string raw, string fallback, int maxLength = 80)
        {
            string safeFallback = string.IsNullOrWhiteSpace(fallback) ? "diagram" : fallback;
            if (string.IsNullOrWhiteSpace(raw))
                return safeFallback;

            char[] invalid = Path.GetInvalidFileNameChars();
            var invalidSet = new HashSet<char>(invalid);
            var sb = new StringBuilder(raw.Length);
            bool lastWasSpace = false;

            for (int i = 0; i < raw.Length; i++)
            {
                char ch = raw[i];
                if (ch < 32 || invalidSet.Contains(ch))
                {
                    sb.Append('_');
                    lastWasSpace = false;
                }
                else if (char.IsWhiteSpace(ch))
                {
                    if (!lastWasSpace)
                    {
                        sb.Append(' ');
                        lastWasSpace = true;
                    }
                }
                else
                {
                    sb.Append(ch);
                    lastWasSpace = false;
                }
            }

            string cleaned = sb.ToString().Trim().TrimEnd('.', ' ');
            if (cleaned.Length == 0)
                return safeFallback;

            if (maxLength > 0 && cleaned.Length > maxLength)
            {
                cleaned = cleaned.Substring(0, maxLength).TrimEnd('.', ' ');
                if (cleaned.Length == 0)
                    return safeFallback;
            }

            string stemCheck = cleaned;
            int dotIdx = cleaned.IndexOf('.');
            if (dotIdx > 0)
            {
                stemCheck = cleaned.Substring(0, dotIdx);
            }

            if (ReservedWindowsNames.Contains(stemCheck))
            {
                cleaned = "_" + cleaned;
            }

            return cleaned;
        }

        internal static string BuildDefaultSingleFileName(string sourceFilePath, string pageName, int pageCount, string extension)
        {
            string ext = string.IsNullOrWhiteSpace(extension)
                ? ".png"
                : (extension.StartsWith(".", StringComparison.Ordinal) ? extension : "." + extension);
            string baseName = SanitizeFileNameSegment(Path.GetFileNameWithoutExtension(sourceFilePath), "diagram");

            if (pageCount <= 1 || string.IsNullOrWhiteSpace(pageName))
            {
                return baseName + ext;
            }

            string safePage = SanitizeFileNameSegment(pageName, "Page");
            return $"{baseName}_{safePage}{ext}";
        }

        internal static List<string> BuildPagePngFilePaths(
            string outputDirectory,
            string sourceFilePath,
            IReadOnlyList<string> pageNames)
        {
            if (string.IsNullOrWhiteSpace(outputDirectory))
                throw new ArgumentException("Output directory is required.", nameof(outputDirectory));

            int count = pageNames != null ? pageNames.Count : 0;
            var results = new List<string>(count);
            if (count == 0)
                return results;

            string baseName = SanitizeFileNameSegment(Path.GetFileNameWithoutExtension(sourceFilePath), "diagram");
            string numFormat = count >= 100 ? "D3" : "D2";
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < count; i++)
            {
                string numberText = (i + 1).ToString(numFormat, CultureInfo.InvariantCulture);
                string fallbackPage = "Page-" + (i + 1).ToString(CultureInfo.InvariantCulture);
                string safePage = SanitizeFileNameSegment(pageNames[i], fallbackPage);
                string stem = $"{baseName}_{numberText}_{safePage}";
                string candidate = stem + ".png";

                int suffix = 2;
                while (!used.Add(candidate))
                {
                    candidate = $"{stem}_{suffix.ToString(CultureInfo.InvariantCulture)}.png";
                    suffix++;
                }

                results.Add(Path.Combine(outputDirectory, candidate));
            }

            return results;
        }

        internal static RenderTargetBitmap RenderPageToBitmap(DiagramViewPage page, double targetScale = DefaultRenderScale,
            Rect? region = null, DrawingGroup prepared = null)
        {
            if (page == null)
                throw new ArgumentNullException(nameof(page));

            page.SourceVersion?.Validate();
            double safeW = NormalizeDimension(page.Width, FallbackPageWidth);
            double safeH = NormalizeDimension(page.Height, FallbackPageHeight);
            Rect area = region ?? new Rect(0, 0, safeW, safeH);
            (int pxW, int pxH) = ComputeExportPixelSize(area.Width, area.Height, targetScale);

            DrawingGroup drawing = prepared ?? page.GetOrRenderDrawing(cacheResult: false);
            if (drawing == null) throw new InvalidOperationException("페이지가 닫혀 내보낼 수 없습니다.");
            // Use the actual bitmap scale after clipping and pixel limits.
            drawing = EddxHairlines.Prepare(drawing, pxW / area.Width, out _);
            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            TextOptions.SetTextRenderingMode(visual, TextRenderingMode.Auto);
            TextOptions.SetTextFormattingMode(visual, TextFormattingMode.Ideal);

            using (DrawingContext dc = visual.RenderOpen())
            {
                if (region.HasValue) dc.PushTransform(new TranslateTransform(-area.X, -area.Y));
                var bounds = area;
                dc.PushClip(new RectangleGeometry(bounds));
                dc.DrawRectangle(Brushes.White, null, bounds);
                if (drawing != null)
                {
                    dc.DrawDrawing(drawing);
                }

                dc.Pop();
                if (region.HasValue) dc.Pop();
            }

            double dpiX = 96.0 * pxW / area.Width;
            double dpiY = 96.0 * pxH / area.Height;
            var bitmap = new RenderTargetBitmap(pxW, pxH, dpiX, dpiY, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            page.SourceVersion?.Validate();
            bitmap.Freeze();
            return bitmap;
        }

        internal static byte[] ExtractRgb24FromPbgra32(RenderTargetBitmap bitmap)
        {
            if (bitmap == null)
                throw new ArgumentNullException(nameof(bitmap));

            int width = bitmap.PixelWidth;
            int height = bitmap.PixelHeight;
            int bgraStride = checked(width * 4);
            byte[] bgra = new byte[checked(bgraStride * height)];
            bitmap.CopyPixels(bgra, bgraStride, 0);

            byte[] rgb = new byte[checked(width * height * 3)];
            int dst = 0;
            for (int src = 0; src < bgra.Length; src += 4)
            {
                rgb[dst++] = bgra[src + 2];
                rgb[dst++] = bgra[src + 1];
                rgb[dst++] = bgra[src];
            }

            return rgb;
        }

        public static void ExportSinglePagePng(
            DiagramViewPage page,
            string outputPath,
            CancellationToken cancellationToken,
            double targetScale = DefaultRenderScale)
        {
            if (page == null)
                throw new ArgumentNullException(nameof(page));
            if (string.IsNullOrWhiteSpace(outputPath))
                throw new ArgumentException("Output path is required.", nameof(outputPath));

            cancellationToken.ThrowIfCancellationRequested();

            string parentDir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            RenderTargetBitmap bitmap = RenderPageToBitmap(page, targetScale);
            cancellationToken.ThrowIfCancellationRequested();

            string tempPath = outputPath + ".tmp." + Guid.NewGuid().ToString("N");
            bool committed = false;
            try
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    encoder.Save(fs);
                    fs.Flush();
                }

                cancellationToken.ThrowIfCancellationRequested();
                ReplaceFile(tempPath, outputPath);
                committed = true;
            }
            finally
            {
                if (!committed)
                {
                    TryDeleteFile(tempPath);
                }
            }
        }

        public static List<string> ExportAllPagesPng(
            IReadOnlyList<DiagramViewPage> pages,
            string outputDirectory,
            string sourceFilePath,
            CancellationToken cancellationToken,
            double targetScale = DefaultRenderScale)
        {
            if (pages == null || pages.Count == 0)
                throw new InvalidOperationException("내보낼 페이지가 없습니다.");
            if (string.IsNullOrWhiteSpace(outputDirectory))
                throw new ArgumentException("Output directory is required.", nameof(outputDirectory));

            Directory.CreateDirectory(outputDirectory);

            var pageNames = new string[pages.Count];
            for (int i = 0; i < pages.Count; i++)
            {
                pageNames[i] = pages[i]?.Name;
            }

            List<string> paths = BuildPagePngFilePaths(outputDirectory, sourceFilePath, pageNames);
            var written = new List<string>(pages.Count);

            for (int i = 0; i < pages.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ExportSinglePagePng(pages[i], paths[i], cancellationToken, targetScale);
                written.Add(paths[i]);
            }

            return written;
        }

        public static void ExportPagesToPdf(
            IReadOnlyList<DiagramViewPage> pages, string outputPath,
            CancellationToken cancellationToken, double targetScale = DefaultRenderScale, bool splitLarge = false)
        {
            if (pages == null || pages.Count == 0)
                throw new InvalidOperationException("내보낼 페이지가 없습니다.");

            var tiles = new List<(DiagramViewPage Page, Rect Region)>();
            foreach (var page in pages)
            {
                double width = NormalizeDimension(page.Width, FallbackPageWidth);
                double height = NormalizeDimension(page.Height, FallbackPageHeight);
                int cols = splitLarge ? Math.Max(1, (int)Math.Ceiling(width * targetScale / MaxPixelEdge)) : 1;
                int rows = splitLarge ? Math.Max(1, (int)Math.Ceiling(height * targetScale / MaxPixelEdge)) : 1;
                if (splitLarge && ((long)cols * rows > 256 || (long)cols * rows + tiles.Count > 4096))
                    throw new InvalidOperationException("분할 페이지 수가 너무 많습니다. 큰 도면 분할을 끄고 다시 시도하세요.");
                double w = width / cols, h = height / rows;
                for (int y = 0; y < rows; y++)
                    for (int x = 0; x < cols; x++)
                        tiles.Add((page, new Rect(x * w, y * h, w, h)));
            }

            DiagramViewPage previous = null;
            DrawingGroup drawing = null;
            DiagramPdfWriter.WritePdf(outputPath, tiles.Count, index =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (page, region) = tiles[index];
                if (page != previous)
                {
                    page.SourceVersion?.Validate();
                    drawing = page.GetOrRenderDrawing(cacheResult: false);
                    previous = page;
                }
                var bitmap = RenderPageToBitmap(page, targetScale, splitLarge ? region : (Rect?)null, drawing);
                return new PdfRasterPage(region.Width * DipToPdfPoint, region.Height * DipToPdfPoint,
                    bitmap.PixelWidth, bitmap.PixelHeight, ExtractRgb24FromPbgra32(bitmap));
            }, cancellationToken);
        }

        private static double NormalizeDimension(double value, double fallback)
        {
            return value > 0.0 && !double.IsNaN(value) && !double.IsInfinity(value) ? value : fallback;
        }

        private static void ReplaceFile(string tempPath, string destinationPath)
        {
            if (File.Exists(destinationPath))
            {
                try
                {
                    File.Replace(tempPath, destinationPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                    return;
                }
                catch
                {
                    File.Delete(destinationPath);
                }
            }

            File.Move(tempPath, destinationPath);
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
            }
        }
    }
}
