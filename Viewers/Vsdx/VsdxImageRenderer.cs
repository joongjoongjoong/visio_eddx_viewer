using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using EddxViewer.Shared;

namespace EddxViewer.Viewers.Vsdx
{
    internal static class VsdxImageRenderer
    {
        internal static void RenderForeignImage(
            DrawingContext dc,
            VsdxDocument doc,
            VsdxPage page,
            VsdxMaster master,
            VsdxShape shape,
            VsdxShape masterShape,
            VsdxForeignData fd,
            bool foreignFromMaster,
            double width,
            double height,
            double geomScaleX,
            double geomScaleY)
        {
            if (dc == null || fd == null)
                return;

            if (!VsdxGeometryBuilder.IsFinite(width) || !VsdxGeometryBuilder.IsFinite(height))
                return;

            double absW = Math.Abs(width);
            double absH = Math.Abs(height);
            if (absW <= 1e-6 || absH <= 1e-6)
                return;

            byte[] bytes = ResolveForeignBytes(page, master, fd, foreignFromMaster);
            if (bytes == null || bytes.Length == 0)
                return;

            ImageSource image = DecodeForeignImageCached(fd, bytes);
            if (image == null)
                return;

            double imgOffX = VsdxStyleResolver.GetScaledTextCellDouble(doc, shape, masterShape, "ImgOffsetX", geomScaleX, 0);
            double imgOffY = VsdxStyleResolver.GetScaledTextCellDouble(doc, shape, masterShape, "ImgOffsetY", geomScaleY, 0);
            double imgW = VsdxStyleResolver.GetScaledTextCellDouble(doc, shape, masterShape, "ImgWidth", geomScaleX, absW);
            double imgH = VsdxStyleResolver.GetScaledTextCellDouble(doc, shape, masterShape, "ImgHeight", geomScaleY, absH);

            if (!VsdxGeometryBuilder.IsFinite(imgOffX)) imgOffX = 0;
            if (!VsdxGeometryBuilder.IsFinite(imgOffY)) imgOffY = 0;
            if (!VsdxGeometryBuilder.IsFinite(imgW) || Math.Abs(imgW) <= 1e-6) imgW = absW;
            if (!VsdxGeometryBuilder.IsFinite(imgH) || Math.Abs(imgH) <= 1e-6) imgH = absH;

            double drawW = Math.Abs(imgW);
            double drawH = Math.Abs(imgH);
            double clipX = Math.Min(0, width);
            double clipY = Math.Min(0, height);

            var flipM = new Matrix(
                width < 0 ? -1 : 1,
                0,
                0,
                height < 0 ? 1 : -1,
                width < 0 ? -imgOffX : imgOffX,
                height < 0 ? imgOffY : imgOffY + drawH);

            if (!VsdxGeometryBuilder.IsFiniteMatrix(flipM))
                return;

            var clipGeometry = new RectangleGeometry(new Rect(clipX, clipY, absW, absH));
            clipGeometry.Freeze();

            var flipTransform = new MatrixTransform(flipM);
            flipTransform.Freeze();

            dc.PushClip(clipGeometry);
            dc.PushTransform(flipTransform);
            try
            {
                dc.DrawImage(image, new Rect(0, 0, drawW, drawH));
            }
            finally
            {
                dc.Pop();
                dc.Pop();
            }
        }

        private static byte[] ResolveForeignBytes(
            VsdxPage page,
            VsdxMaster master,
            VsdxForeignData fd,
            bool foreignFromMaster)
        {
            if (fd.InlineBytes != null && fd.InlineBytes.Length > 0)
                return fd.InlineBytes;

            if (string.IsNullOrEmpty(fd.RelId))
                return null;

            if (foreignFromMaster)
            {
                if (master != null && master.MediaByRelId.TryGetValue(fd.RelId, out var masterBytes))
                    return masterBytes;
                return null;
            }

            if (page != null && page.MediaByRelId.TryGetValue(fd.RelId, out var pageBytes))
                return pageBytes;

            if (master != null && master.MediaByRelId.TryGetValue(fd.RelId, out var fallbackMasterBytes))
                return fallbackMasterBytes;

            return null;
        }

        internal static ImageSource DecodeForeignImageCached(VsdxForeignData fd, byte[] rawBytes)
        {
            if (rawBytes == null || rawBytes.Length == 0)
                return null;

            string foreignType = fd?.ForeignType;
            string compressionType = fd?.CompressionType;
            bool isGZip = HasGZipMagic(rawBytes) ||
                          string.Equals(compressionType, "GZip", StringComparison.OrdinalIgnoreCase);
            bool isExplicitMetafile = IsMetafileForeignType(foreignType) && !IsExplicitRasterCompression(compressionType);
            bool isOleObject = string.Equals(foreignType, "Object", StringComparison.OrdinalIgnoreCase);

            // Fast path: standard uncompressed raster bytes cached directly via MediaDecoder
            if (!isGZip && !isExplicitMetafile && !isOleObject && !LooksLikeRawDib(rawBytes) && !MediaDecoder.LooksLikeMetafile(rawBytes))
            {
                return MediaDecoder.DecodeImageCached(rawBytes);
            }

            return RenderResourceCache.GetOrAddImage(
                rawBytes,
                payload => DecodeForeignPayload(payload, foreignType, compressionType));
        }

        private static ImageSource DecodeForeignPayload(byte[] rawBytes, string foreignType, string compressionType)
        {
            byte[] bytes = rawBytes;

            if (HasGZipMagic(bytes) || string.Equals(compressionType, "GZip", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    bytes = PackageXmlHelper.DecompressGZipBounded(bytes);
                }
                catch (InvalidDataException ex)
                {
                    AppLogger.LogWarning("VsdxImageRenderer", $"Rejected oversized or invalid GZip ForeignData stream: {ex.Message}");
                    return null;
                }
                catch (IOException ex)
                {
                    AppLogger.LogWarning("VsdxImageRenderer", $"Failed to decompress GZip ForeignData stream: {ex.Message}");
                    return null;
                }

                if (bytes == null || bytes.Length == 0)
                    return null;
            }

            // Honor explicit ForeignType="Metafile" / "EnhMetafile" without forcing a WIC exception first
            if ((IsMetafileForeignType(foreignType) && !IsExplicitRasterCompression(compressionType)) ||
                MediaDecoder.LooksLikeMetafile(bytes))
            {
                var meta = MediaDecoder.TryDecodeMetafile(bytes);
                if (meta != null)
                    return meta;
            }

            // Honor raw headerless Windows DIB (BITMAPINFOHEADER biSize==40) via overflow-safe MediaDecoder helper
            if (LooksLikeRawDib(bytes) && MediaDecoder.TryWrapRawDibAsBmp(bytes, out var wrappedBmp) && wrappedBmp != null)
            {
                return MediaDecoder.DecodeImageCached(wrappedBmp);
            }

            return MediaDecoder.DecodeImageCached(bytes);
        }

        private static bool HasGZipMagic(byte[] bytes)
        {
            return bytes != null && bytes.Length >= 2 && bytes[0] == 0x1F && bytes[1] == 0x8B;
        }

        private static bool LooksLikeRawDib(byte[] bytes)
        {
            return bytes != null &&
                   bytes.Length >= 40 &&
                   bytes[0] == 40 &&
                   bytes[1] == 0 &&
                   bytes[2] == 0 &&
                   bytes[3] == 0;
        }

        private static bool IsMetafileForeignType(string foreignType)
        {
            return string.Equals(foreignType, "Metafile", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(foreignType, "EnhMetafile", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(foreignType, "Object", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsExplicitRasterCompression(string compressionType)
        {
            return string.Equals(compressionType, "PNG", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(compressionType, "JPEG", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(compressionType, "GIF", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(compressionType, "TIFF", StringComparison.OrdinalIgnoreCase);
        }
    }
}
