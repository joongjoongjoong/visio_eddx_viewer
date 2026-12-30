using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EddxViewer.Shared
{
    public static class MediaDecoder
    {
        public const long MaxRasterPixels = 64_000_000L;
        public static bool LooksLikeMetafile(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 18)
            {
                return false;
            }

            // EMF: EMR_HEADER RecordType == 1 (0x00000001) and Signature at offset 40 == " EMF" (0x464D4520)
            if (bytes.Length >= 44 &&
                bytes[0] == 0x01 && bytes[1] == 0x00 && bytes[2] == 0x00 && bytes[3] == 0x00 &&
                bytes[40] == 0x20 && bytes[41] == 0x45 && bytes[42] == 0x4D && bytes[43] == 0x46)
            {
                return true;
            }

            // Aldus Placeable WMF: magic 0x9AC6CDD7 (little-endian: D7 CD C6 9A)
            if (bytes.Length >= 22 &&
                bytes[0] == 0xD7 && bytes[1] == 0xCD && bytes[2] == 0xC6 && bytes[3] == 0x9A)
            {
                return true;
            }

            // Standard WMF header: (Type == 1 || Type == 2) && HeaderSize == 9 (16-bit words)
            if ((bytes[0] == 0x01 || bytes[0] == 0x02) &&
                bytes[1] == 0x00 &&
                bytes[2] == 0x09 &&
                bytes[3] == 0x00)
            {
                return true;
            }

            return false;
        }

        public static bool TryWrapRawDibAsBmp(byte[] rawBytes, out byte[] bmpBytes)
        {
            bmpBytes = null;
            if (rawBytes == null || rawBytes.Length < 40)
            {
                return false;
            }

            // Already a full BMP file with BITMAPFILEHEADER ('B', 'M')
            if (rawBytes[0] == (byte)'B' && rawBytes[1] == (byte)'M')
            {
                return false;
            }

            uint headerSizeU = BitConverter.ToUInt32(rawBytes, 0);
            if (!IsValidDibInfoHeaderSize(headerSizeU) || headerSizeU > (uint)rawBytes.Length)
            {
                return false;
            }

            int width = BitConverter.ToInt32(rawBytes, 4);
            int height = BitConverter.ToInt32(rawBytes, 8);
            ushort planes = BitConverter.ToUInt16(rawBytes, 12);
            ushort bpp = BitConverter.ToUInt16(rawBytes, 14);
            uint compression = BitConverter.ToUInt32(rawBytes, 16);
            uint clrUsedU = BitConverter.ToUInt32(rawBytes, 32);

            if (width <= 0 || height == 0 || height == int.MinValue || planes == 0)
            {
                return false;
            }

            if (bpp != 1 && bpp != 2 && bpp != 4 && bpp != 8 && bpp != 16 && bpp != 24 && bpp != 32)
            {
                return false;
            }

            try
            {
                long headerSize = headerSizeU;
                long clrUsed = clrUsedU;
                long paletteEntries = clrUsed;

                if (paletteEntries == 0L && bpp <= 8)
                {
                    paletteEntries = 1L << bpp;
                }

                long maskBytes = 0L;
                if (headerSize == 40L && (bpp == 16 || bpp == 32))
                {
                    if (compression == 3U) // BI_BITFIELDS
                    {
                        maskBytes = 12L;
                    }
                    else if (compression == 6U) // BI_ALPHABITFIELDS
                    {
                        maskBytes = 16L;
                    }
                }

                long extraBytes = checked(paletteEntries * 4L + maskBytes);
                long dibDataOffset = checked(headerSize + extraBytes);

                // Strictly validate that header + palette + color masks fit inside rawBytes with pixel data remaining
                if (dibDataOffset < headerSize || dibDataOffset >= rawBytes.Length)
                {
                    return false;
                }

                long pixelOffset = checked(14L + dibDataOffset);
                long totalFileSize = checked(14L + rawBytes.Length);

                if (pixelOffset <= 14L ||
                    pixelOffset > totalFileSize ||
                    totalFileSize > int.MaxValue ||
                    totalFileSize > PackageXmlHelper.DefaultMaxEntryBytes + 14L)
                {
                    return false;
                }

                byte[] bmp = new byte[(int)totalFileSize];
                bmp[0] = (byte)'B';
                bmp[1] = (byte)'M';
                WriteUInt32LittleEndian(bmp, 2, (uint)totalFileSize);
                WriteUInt32LittleEndian(bmp, 10, (uint)pixelOffset);
                Buffer.BlockCopy(rawBytes, 0, bmp, 14, rawBytes.Length);

                bmpBytes = bmp;
                return true;
            }
            catch (OverflowException)
            {
                bmpBytes = null;
                return false;
            }
        }

        public static BitmapSource TryDecodeMetafile(byte[] rawBytes, int maxPixelDimension = 2048)
        {
            if (rawBytes == null || rawBytes.Length < 18)
            {
                return null;
            }

            int cap = maxPixelDimension > 16 ? Math.Min(maxPixelDimension, 8192) : 2048;

            try
            {
                using (var ms = new MemoryStream(rawBytes, writable: false))
                using (var img = System.Drawing.Image.FromStream(ms, useEmbeddedColorManagement: false, validateImageData: false))
                {
                    if (!(img is System.Drawing.Imaging.Metafile meta))
                    {
                        return null;
                    }

                    int srcW = Math.Max(1, meta.Width);
                    int srcH = Math.Max(1, meta.Height);
                    int maxSrc = Math.Max(srcW, srcH);

                    double scale = 1.0;
                    if (maxSrc < 512)
                    {
                        scale = Math.Min(2.0, Math.Min(1024.0, cap) / maxSrc);
                    }
                    else if (maxSrc > cap)
                    {
                        scale = (double)cap / maxSrc;
                    }

                    int dstW = Math.Max(1, Math.Min(cap, (int)Math.Round(srcW * scale)));
                    int dstH = Math.Max(1, Math.Min(cap, (int)Math.Round(srcH * scale)));

                    using (var bmp = new System.Drawing.Bitmap(dstW, dstH, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                    {
                        using (var g = System.Drawing.Graphics.FromImage(bmp))
                        {
                            g.Clear(System.Drawing.Color.Transparent);
                            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                            g.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighQuality;
                            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                            g.DrawImage(meta, new System.Drawing.Rectangle(0, 0, dstW, dstH));
                        }

                        var rect = new System.Drawing.Rectangle(0, 0, dstW, dstH);
                        System.Drawing.Imaging.BitmapData bd = bmp.LockBits(
                            rect,
                            System.Drawing.Imaging.ImageLockMode.ReadOnly,
                            System.Drawing.Imaging.PixelFormat.Format32bppPArgb);

                        try
                        {
                            if (bd.Stride > 0)
                            {
                                var directSource = BitmapSource.Create(
                                    dstW,
                                    dstH,
                                    96.0,
                                    96.0,
                                    PixelFormats.Pbgra32,
                                    null,
                                    bd.Scan0,
                                    checked(bd.Stride * dstH),
                                    bd.Stride);
                                directSource.Freeze();
                                return directSource;
                            }

                            int absStride = Math.Abs(bd.Stride);
                            byte[] pixelBuf = new byte[checked(absStride * dstH)];
                            for (int y = 0; y < dstH; y++)
                            {
                                IntPtr rowPtr = IntPtr.Add(bd.Scan0, y * bd.Stride);
                                Marshal.Copy(rowPtr, pixelBuf, y * absStride, absStride);
                            }

                            var fallbackSource = BitmapSource.Create(
                                dstW,
                                dstH,
                                96.0,
                                96.0,
                                PixelFormats.Pbgra32,
                                null,
                                pixelBuf,
                                absStride);
                            fallbackSource.Freeze();
                            return fallbackSource;
                        }
                        finally
                        {
                            bmp.UnlockBits(bd);
                        }
                    }
                }
            }
            catch (Exception ex) when (
                ex is ArgumentException ||
                ex is ExternalException ||
                ex is InvalidOperationException ||
                ex is IOException ||
                ex is OverflowException ||
                ex is NotSupportedException)
            {
                AppLogger.LogWarning("MediaDecoder.TryDecodeMetafile", "Metafile decode failed: " + ex.Message);
                return null;
            }
        }

        public static ImageSource DecodeImageCached(byte[] rawBytes, Func<byte[], ImageSource> svgDecoder = null)
        {
            if (rawBytes == null || rawBytes.Length == 0)
            {
                return null;
            }

            return RenderResourceCache.GetOrAddImage(rawBytes, bytes => DecodeImageUncached(bytes, svgDecoder));
        }

        private static ImageSource DecodeImageUncached(byte[] bytes, Func<byte[], ImageSource> svgDecoder)
        {
            if (LooksLikeSvg(bytes))
            {
                if (svgDecoder == null)
                {
                    return null;
                }

                try
                {
                    ImageSource svg = svgDecoder(bytes);
                    if (svg != null)
                    {
                        if (!svg.IsFrozen && svg.CanFreeze)
                        {
                            svg.Freeze();
                        }

                        return svg;
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.LogWarning("MediaDecoder.DecodeImageCached", "SVG decode failed: " + ex.Message);
                }
            }

            if (LooksLikeMetafile(bytes))
            {
                BitmapSource meta = TryDecodeMetafile(bytes);
                if (meta != null)
                {
                    return meta;
                }
            }

            bool preWrappedDib = false;
            if (LooksLikeHeaderlessDib(bytes) && TryWrapRawDibAsBmp(bytes, out byte[] dibBmp))
            {
                preWrappedDib = true;
                BitmapImage decodedDib = TryDecodeBitmapImage(dibBmp, out bool dibOversized);
                if (decodedDib != null)
                {
                    return decodedDib;
                }

                if (dibOversized)
                {
                    return null;
                }
            }

            BitmapImage raster = TryDecodeBitmapImage(bytes, out bool rasterOversized);
            if (raster != null)
            {
                return raster;
            }

            if (rasterOversized)
            {
                return null;
            }

            if (!preWrappedDib && TryWrapRawDibAsBmp(bytes, out byte[] fallbackBmp))
            {
                BitmapImage fallbackDib = TryDecodeBitmapImage(fallbackBmp, out bool fallbackOversized);
                if (fallbackDib != null)
                {
                    return fallbackDib;
                }

                if (fallbackOversized)
                {
                    return null;
                }
            }

            return TryDecodeMetafile(bytes);
        }

        private static BitmapImage TryDecodeBitmapImage(byte[] bytes, out bool rejectedOversized)
        {
            rejectedOversized = false;
            if (bytes == null || bytes.Length == 0)
            {
                return null;
            }

            try
            {
                using (var probeStream = new MemoryStream(bytes, writable: false))
                {
                    BitmapDecoder decoder = BitmapDecoder.Create(
                        probeStream,
                        BitmapCreateOptions.DelayCreation,
                        BitmapCacheOption.None);

                    if (decoder.Frames == null || decoder.Frames.Count == 0)
                    {
                        return null;
                    }

                    BitmapFrame firstFrame = decoder.Frames[0];
                    int pixelWidth = firstFrame.PixelWidth;
                    int pixelHeight = firstFrame.PixelHeight;
                    if (pixelWidth <= 0 || pixelHeight <= 0)
                    {
                        return null;
                    }

                    long totalPixels = (long)pixelWidth * (long)pixelHeight;
                    if (totalPixels > MaxRasterPixels)
                    {
                        rejectedOversized = true;
                        AppLogger.LogWarning(
                            "MediaDecoder.TryDecodeBitmapImage",
                            string.Format(
                                CultureInfo.InvariantCulture,
                                "Rejected oversized raster image ({0}x{1} = {2} pixels, limit {3}).",
                                pixelWidth,
                                pixelHeight,
                                totalPixels,
                                MaxRasterPixels));
                        return null;
                    }
                }

                var bi = new BitmapImage();
                using (var decodeStream = new MemoryStream(bytes, writable: false))
                {
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = decodeStream;
                    bi.EndInit();
                }

                bi.Freeze();
                return bi;
            }
            catch (Exception ex) when (
                ex is NotSupportedException ||
                ex is FileFormatException ||
                ex is IOException ||
                ex is InvalidOperationException ||
                ex is ArgumentException ||
                ex is OverflowException ||
                ex is ExternalException)
            {
                AppLogger.LogWarning("MediaDecoder.TryDecodeBitmapImage", "Raster image decode failed: " + ex.Message);
                return null;
            }
        }

        private static bool LooksLikeSvg(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 10)
            {
                return false;
            }

            int checkLen = Math.Min(bytes.Length, 512);
            string head = Encoding.UTF8.GetString(bytes, 0, checkLen)
                .TrimStart('\uFEFF', ' ', '\t', '\r', '\n');

            if (head.StartsWith("<svg", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return head.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) &&
                   head.IndexOf("<svg", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool LooksLikeHeaderlessDib(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 40)
            {
                return false;
            }

            if (bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
            {
                return false;
            }

            uint headerSize = BitConverter.ToUInt32(bytes, 0);
            return IsValidDibInfoHeaderSize(headerSize);
        }

        private static bool IsValidDibInfoHeaderSize(uint headerSize)
        {
            return headerSize == 40U ||
                   headerSize == 52U ||
                   headerSize == 56U ||
                   headerSize == 108U ||
                   headerSize == 124U;
        }

        private static void WriteUInt32LittleEndian(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value & 0xFFU);
            buffer[offset + 1] = (byte)((value >> 8) & 0xFFU);
            buffer[offset + 2] = (byte)((value >> 16) & 0xFFU);
            buffer[offset + 3] = (byte)((value >> 24) & 0xFFU);
        }
    }
}
