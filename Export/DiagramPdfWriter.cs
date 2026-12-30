using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;

namespace EddxViewer.Export
{
    internal readonly struct PdfRasterPage
    {
        public double WidthPoints { get; }
        public double HeightPoints { get; }
        public int PixelWidth { get; }
        public int PixelHeight { get; }
        public byte[] Rgb24Pixels { get; }

        public PdfRasterPage(double widthPoints, double heightPoints, int pixelWidth, int pixelHeight, byte[] rgb24Pixels)
        {
            if (pixelWidth <= 0)
                throw new ArgumentOutOfRangeException(nameof(pixelWidth));
            if (pixelHeight <= 0)
                throw new ArgumentOutOfRangeException(nameof(pixelHeight));
            if (rgb24Pixels == null)
                throw new ArgumentNullException(nameof(rgb24Pixels));

            int expectedLength = checked(pixelWidth * pixelHeight * 3);
            if (rgb24Pixels.Length != expectedLength)
                throw new ArgumentException($"Expected {expectedLength} RGB bytes, got {rgb24Pixels.Length}.", nameof(rgb24Pixels));

            WidthPoints = widthPoints > 1.0 && !double.IsNaN(widthPoints) && !double.IsInfinity(widthPoints) ? widthPoints : 1.0;
            HeightPoints = heightPoints > 1.0 && !double.IsNaN(heightPoints) && !double.IsInfinity(heightPoints) ? heightPoints : 1.0;
            PixelWidth = pixelWidth;
            PixelHeight = pixelHeight;
            Rgb24Pixels = rgb24Pixels;
        }
    }

    /// <summary>
    /// Minimal streaming PDF 1.4 writer embedding FlateDecode RGB raster images with zero external dependencies.
    /// </summary>
    internal static class DiagramPdfWriter
    {
        private const uint AdlerMod = 65521;
        private const int AdlerChunkMax = 5552;

        public static void WritePdf(
            string outputPath,
            int pageCount,
            Func<int, PdfRasterPage> pageProvider,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(outputPath))
                throw new ArgumentException("Output path is required.", nameof(outputPath));
            if (pageCount <= 0)
                throw new ArgumentOutOfRangeException(nameof(pageCount));
            if (pageProvider == null)
                throw new ArgumentNullException(nameof(pageProvider));

            string parentDir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            string tempPath = outputPath + ".tmp." + Guid.NewGuid().ToString("N");
            bool committed = false;
            try
            {
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    WriteDocument(fs, pageCount, pageProvider, cancellationToken);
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

        private static void WriteDocument(
            Stream output,
            int pageCount,
            Func<int, PdfRasterPage> pageProvider,
            CancellationToken cancellationToken)
        {
            int totalObjects = 2 + pageCount * 3;
            var offsets = new long[totalObjects + 1];

            WriteAscii(output, "%PDF-1.4\n");
            output.Write(new byte[] { (byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n' }, 0, 6);

            offsets[1] = output.Position;
            WriteAscii(output, "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

            var kidsBuilder = new StringBuilder();
            for (int i = 0; i < pageCount; i++)
            {
                if (i > 0)
                    kidsBuilder.Append(' ');
                kidsBuilder.Append((3 + i * 3).ToString(CultureInfo.InvariantCulture));
                kidsBuilder.Append(" 0 R");
            }

            offsets[2] = output.Position;
            WriteAscii(
                output,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "2 0 obj\n<< /Type /Pages /Kids [{0}] /Count {1} >>\nendobj\n",
                    kidsBuilder,
                    pageCount));

            for (int i = 0; i < pageCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PdfRasterPage page = pageProvider(i);
                cancellationToken.ThrowIfCancellationRequested();

                int pageObj = 3 + i * 3;
                int contentObj = pageObj + 1;
                int imageObj = pageObj + 2;

                string widthText = page.WidthPoints.ToString("0.###", CultureInfo.InvariantCulture);
                string heightText = page.HeightPoints.ToString("0.###", CultureInfo.InvariantCulture);

                offsets[pageObj] = output.Position;
                WriteAscii(
                    output,
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "{0} 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {1} {2}] /Resources << /XObject << /Im0 {3} 0 R >> >> /Contents {4} 0 R >>\nendobj\n",
                        pageObj,
                        widthText,
                        heightText,
                        imageObj,
                        contentObj));

                string contentStream = string.Format(
                    CultureInfo.InvariantCulture,
                    "q {0} 0 0 {1} 0 0 cm /Im0 Do Q\n",
                    widthText,
                    heightText);
                byte[] contentBytes = Encoding.ASCII.GetBytes(contentStream);

                offsets[contentObj] = output.Position;
                WriteAscii(
                    output,
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "{0} 0 obj\n<< /Length {1} >>\nstream\n",
                        contentObj,
                        contentBytes.Length));
                output.Write(contentBytes, 0, contentBytes.Length);
                WriteAscii(output, "endstream\nendobj\n");

                byte[] compressed = CompressZlib(page.Rgb24Pixels);
                offsets[imageObj] = output.Position;
                WriteAscii(
                    output,
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "{0} 0 obj\n<< /Type /XObject /Subtype /Image /Width {1} /Height {2} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {3} >>\nstream\n",
                        imageObj,
                        page.PixelWidth,
                        page.PixelHeight,
                        compressed.Length));
                output.Write(compressed, 0, compressed.Length);
                WriteAscii(output, "\nendstream\nendobj\n");
            }

            long xrefOffset = output.Position;
            WriteAscii(output, string.Format(CultureInfo.InvariantCulture, "xref\n0 {0}\n", totalObjects + 1));
            WriteAscii(output, "0000000000 65535 f \n");
            for (int objId = 1; objId <= totalObjects; objId++)
            {
                WriteAscii(output, offsets[objId].ToString("D10", CultureInfo.InvariantCulture));
                WriteAscii(output, " 00000 n \n");
            }

            WriteAscii(
                output,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "trailer\n<< /Size {0} /Root 1 0 R >>\nstartxref\n{1}\n%%EOF\n",
                    totalObjects + 1,
                    xrefOffset));
        }

        internal static byte[] CompressZlib(byte[] rawBytes)
        {
            if (rawBytes == null)
                throw new ArgumentNullException(nameof(rawBytes));

            using (var ms = new MemoryStream())
            {
                ms.WriteByte(0x78);
                ms.WriteByte(0x9C);

                using (var deflate = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                {
                    if (rawBytes.Length > 0)
                    {
                        deflate.Write(rawBytes, 0, rawBytes.Length);
                    }
                }

                uint adler = ComputeAdler32(rawBytes);
                ms.WriteByte((byte)((adler >> 24) & 0xFF));
                ms.WriteByte((byte)((adler >> 16) & 0xFF));
                ms.WriteByte((byte)((adler >> 8) & 0xFF));
                ms.WriteByte((byte)(adler & 0xFF));
                return ms.ToArray();
            }
        }

        private static uint ComputeAdler32(byte[] data)
        {
            uint s1 = 1;
            uint s2 = 0;
            int offset = 0;
            int remaining = data.Length;

            while (remaining > 0)
            {
                int chunk = remaining < AdlerChunkMax ? remaining : AdlerChunkMax;
                int end = offset + chunk;
                for (int i = offset; i < end; i++)
                {
                    s1 += data[i];
                    s2 += s1;
                }

                s1 %= AdlerMod;
                s2 %= AdlerMod;
                offset = end;
                remaining -= chunk;
            }

            return (s2 << 16) | s1;
        }

        private static void WriteAscii(Stream stream, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            stream.Write(bytes, 0, bytes.Length);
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
