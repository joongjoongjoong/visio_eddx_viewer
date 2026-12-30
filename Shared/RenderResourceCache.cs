using System;
using System.Globalization;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EddxViewer.Shared
{
    public static class RenderResourceCache
    {
        private const string FallbackFontSpec = "Segoe UI, Malgun Gothic, Arial";
        private const int ImageCacheMaxEntries = 1024;
        private const long ImageCacheMaxBytes = 128L * 1024L * 1024L; // 128 MB budget
        private const long NonBitmapImageEstimatedBytes = 64L * 1024L; // 64 KB estimate for DrawingImage / vector ImageSource
        private const long NegativeImageEstimatedBytes = 256L; // Small constant for negative decode entries
        private static readonly char[] HexDigits = "0123456789abcdef".ToCharArray();

        private static readonly FontFamily FallbackFontFamily = new FontFamily(FallbackFontSpec);
        private static readonly LruCache<Color, SolidColorBrush> BrushCache = new LruCache<Color, SolidColorBrush>(1024);
        private static readonly LruCache<string, FontFamily> FontCache = new LruCache<string, FontFamily>(512, StringComparer.OrdinalIgnoreCase);
        private static readonly LruCache<TypefaceKey, Typeface> TypefaceCache = new LruCache<TypefaceKey, Typeface>(512);
        private static readonly LruCache<string, DashStyle> DashStyleCache = new LruCache<string, DashStyle>(256, StringComparer.Ordinal);
        private static readonly LruCache<SolidPenKey, Pen> SolidPenCache = new LruCache<SolidPenKey, Pen>(512);
        private static readonly LruCache<DashedPenKey, Pen> DashedPenCache = new LruCache<DashedPenKey, Pen>(512);
        private static readonly LruCache<SpaceWidthKey, double> SpaceWidthCache = new LruCache<SpaceWidthKey, double>(512);
        private static readonly ConditionalWeakTable<byte[], string> ByteArraySha256Cache = new ConditionalWeakTable<byte[], string>();
        private static readonly LruCache<ImageCacheKey, ImageCacheEntry> ImageCache =
            new LruCache<ImageCacheKey, ImageCacheEntry>(ImageCacheMaxEntries, ImageCacheMaxBytes, EstimateImageCacheEntryBytes);

        internal static long ImageCacheTotalBytes => ImageCache.TotalWeight;

        internal static long ImageCacheMaxBytesLimit => ImageCache.MaxTotalWeight;

        internal static int ImageCacheCount => ImageCache.Count;

        public static SolidColorBrush GetFrozenBrush(Color color)
        {
            return BrushCache.GetOrAdd(color, static c =>
            {
                var brush = new SolidColorBrush(c);
                brush.Freeze();
                return brush;
            });
        }

        public static FontFamily GetFontFamily(string familyName)
        {
            string key = string.IsNullOrWhiteSpace(familyName) ? string.Empty : familyName.Trim();
            return FontCache.GetOrAdd(key, CreateFontFamilyCore);
        }

        public static Typeface GetTypeface(string familyName, FontStyle style, FontWeight weight)
        {
            string normalizedFamily = string.IsNullOrWhiteSpace(familyName) ? string.Empty : familyName.Trim();
            var key = new TypefaceKey(normalizedFamily, style, weight);
            return TypefaceCache.GetOrAdd(key, static k =>
                new Typeface(GetFontFamily(k.Family), k.Style, k.Weight, FontStretches.Normal));
        }

        public static DashStyle GetFrozenDashStyle(double[] dashes, double offset = 0.0)
        {
            if (dashes == null || dashes.Length == 0)
            {
                return DashStyles.Solid;
            }

            string cacheKey = BuildDashStyleKey(dashes, offset, out double[] sanitizedDashes, out double qOffset);
            return DashStyleCache.GetOrAdd(cacheKey, _ =>
            {
                var ds = new DashStyle(sanitizedDashes, qOffset);
                ds.Freeze();
                return ds;
            });
        }

        public static Pen GetFrozenSolidPen(
            Color color,
            double thickness,
            PenLineCap cap = PenLineCap.Flat,
            PenLineJoin join = PenLineJoin.Miter)
        {
            double qThickness = (double.IsNaN(thickness) || double.IsInfinity(thickness) || thickness < 0.0)
                ? 0.0
                : NormalizeZero(Math.Round(thickness, 4));

            var key = new SolidPenKey(color, qThickness, cap, join);
            return SolidPenCache.GetOrAdd(key, static k =>
            {
                SolidColorBrush brush = GetFrozenBrush(k.Color);
                var pen = new Pen(brush, k.Thickness)
                {
                    StartLineCap = k.Cap,
                    EndLineCap = k.Cap,
                    DashCap = k.Cap,
                    LineJoin = k.Join
                };
                pen.Freeze();
                return pen;
            });
        }

        public static Pen GetFrozenDashedPen(
            Color color,
            double thickness,
            double[] dashes,
            double dashOffset = 0.0,
            PenLineCap cap = PenLineCap.Flat,
            PenLineCap dashCap = PenLineCap.Flat,
            PenLineJoin join = PenLineJoin.Round)
        {
            if (dashes == null || dashes.Length == 0)
            {
                return GetFrozenSolidPen(color, thickness, cap, join);
            }

            double qThickness = (double.IsNaN(thickness) || double.IsInfinity(thickness) || thickness < 0.0)
                ? 0.0
                : NormalizeZero(Math.Round(thickness, 4));

            string dashKey = BuildDashStyleKey(dashes, dashOffset, out double[] sanitizedDashes, out double qOffset);
            var key = new DashedPenKey(color, qThickness, cap, dashCap, join, dashKey);
            return DashedPenCache.GetOrAdd(key, _ =>
            {
                DashStyle ds = DashStyleCache.GetOrAdd(dashKey, __ =>
                {
                    var created = new DashStyle(sanitizedDashes, qOffset);
                    created.Freeze();
                    return created;
                });

                SolidColorBrush brush = GetFrozenBrush(color);
                var pen = new Pen(brush, qThickness)
                {
                    StartLineCap = cap,
                    EndLineCap = cap,
                    DashCap = dashCap,
                    LineJoin = join,
                    DashStyle = ds
                };
                pen.Freeze();
                return pen;
            });
        }

        public static double GetSpaceWidth(
            string familyName,
            double fontSize,
            bool bold,
            bool italic,
            double pixelsPerDip)
        {
            string normFamily = string.IsNullOrWhiteSpace(familyName) ? string.Empty : familyName.Trim();
            double safeSize = (double.IsNaN(fontSize) || double.IsInfinity(fontSize) || fontSize <= 0.0)
                ? 10.0
                : Math.Min(1000.0, Math.Round(fontSize, 2));
            double safeDpi = (double.IsNaN(pixelsPerDip) || double.IsInfinity(pixelsPerDip) || pixelsPerDip <= 0.0)
                ? 1.0
                : Math.Min(16.0, Math.Round(pixelsPerDip, 2));

            var key = new SpaceWidthKey(normFamily, safeSize, bold, italic, safeDpi);
            return SpaceWidthCache.GetOrAdd(key, static k =>
            {
                FontStyle style = k.Italic ? FontStyles.Italic : FontStyles.Normal;
                FontWeight weight = k.Bold ? FontWeights.Bold : FontWeights.Normal;
                Typeface tf = GetTypeface(k.Family, style, weight);

                var ft = new FormattedText(
                    "\u00A0",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    tf,
                    k.FontSize,
                    Brushes.Black,
                    k.PixelsPerDip);

                return Math.Max(2.0, ft.WidthIncludingTrailingWhitespace);
            });
        }

        public static string ComputeSha256Hex(byte[] data)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            byte[] hash;
            using (var sha = SHA256.Create())
            {
                hash = sha.ComputeHash(data);
            }

            char[] chars = new char[hash.Length * 2];
            for (int i = 0; i < hash.Length; i++)
            {
                byte b = hash[i];
                chars[i * 2] = HexDigits[b >> 4];
                chars[i * 2 + 1] = HexDigits[b & 0x0F];
            }

            return new string(chars);
        }

        internal static string GetCachedSha256Hex(byte[] data)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            if (ByteArraySha256Cache.TryGetValue(data, out string cachedHash))
            {
                return cachedHash;
            }

            string computed = ComputeSha256Hex(data);
            return ByteArraySha256Cache.GetValue(data, _ => computed);
        }

        public static ImageSource GetOrAddImage(byte[] rawBytes, Func<byte[], ImageSource> decoder)
        {
            if (rawBytes == null || rawBytes.Length == 0 || decoder == null)
            {
                return null;
            }

            var key = new ImageCacheKey(rawBytes.Length, GetCachedSha256Hex(rawBytes));
            ImageCacheEntry entry = ImageCache.GetOrAdd(key, _ => DecodeAndFreezeImage(rawBytes, decoder));
            return entry.Image;
        }

        public static void ClearDocumentCaches()
        {
            ImageCache.Clear();
            SpaceWidthCache.Clear();
            EddxViewer.Viewers.Vsdx.VsdxGeometryBuilder.ClearCache();
            EddxViewer.Rendering.WpfBrushPenFactory.ClearDocumentCaches();
            EddxViewer.Rendering.RichTextRenderer.ClearCaches();
        }

        public static void TrimMemoryForBackground()
        {
            ClearDocumentCaches();
            ExternalAssetProvider.ClearCaches();
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: true);
        }

        private static ImageCacheEntry DecodeAndFreezeImage(byte[] rawBytes, Func<byte[], ImageSource> decoder)
        {
            ImageSource decoded = decoder(rawBytes);
            if (decoded == null)
            {
                return new ImageCacheEntry(null);
            }

            if (!decoded.IsFrozen)
            {
                if (decoded.CanFreeze)
                {
                    try
                    {
                        decoded.Freeze();
                    }
                    catch (InvalidOperationException ex)
                    {
                        AppLogger.LogWarning(
                            "RenderResourceCache.GetOrAddImage",
                            "Decoded ImageSource failed to freeze and was rejected: " + ex.Message);
                        return new ImageCacheEntry(null);
                    }
                }
                else
                {
                    AppLogger.LogWarning(
                        "RenderResourceCache.GetOrAddImage",
                        "Decoded ImageSource cannot be frozen and was rejected.");
                    return new ImageCacheEntry(null);
                }
            }

            if (!decoded.IsFrozen)
            {
                return new ImageCacheEntry(null);
            }

            return new ImageCacheEntry(decoded);
        }

        internal static long EstimateImageSourceBytes(ImageSource image)
        {
            if (image == null)
            {
                return NegativeImageEstimatedBytes;
            }

            if (image is BitmapSource bmp)
            {
                long w = bmp.PixelWidth;
                long h = bmp.PixelHeight;
                if (w > 0L && h > 0L)
                {
                    if (w > long.MaxValue / 4L / h)
                    {
                        return ImageCacheMaxBytes + 1L;
                    }

                    long pixelBytes = w * h * 4L;
                    return pixelBytes > 64L ? pixelBytes : 64L;
                }
            }

            return NonBitmapImageEstimatedBytes;
        }

        private static long EstimateImageCacheEntryBytes(ImageCacheEntry entry)
        {
            return EstimateImageSourceBytes(entry.Image);
        }

        private static string BuildDashStyleKey(
            double[] dashes,
            double offset,
            out double[] sanitizedDashes,
            out double qOffset)
        {
            qOffset = NormalizeZero(SanitizeFinite(offset, 0.0, 4));
            var sb = new StringBuilder(dashes.Length * 8 + 12);
            sb.Append(qOffset.ToString("G", CultureInfo.InvariantCulture));

            sanitizedDashes = new double[dashes.Length];
            for (int i = 0; i < dashes.Length; i++)
            {
                double q = SanitizeFinite(dashes[i], 1.0, 4);
                if (q <= 0.0)
                {
                    q = 0.0;
                }

                sanitizedDashes[i] = q;
                sb.Append('|');
                sb.Append(q.ToString("G", CultureInfo.InvariantCulture));
            }

            return sb.ToString();
        }

        private static double NormalizeZero(double value)
        {
            return value == 0.0 ? 0.0 : value;
        }

        private static FontFamily CreateFontFamilyCore(string key)
        {
            string spec = BuildFontFamilySpec(key);
            try
            {
                return new FontFamily(spec);
            }
            catch (Exception ex)
            {
                AppLogger.LogWarning(
                    "RenderResourceCache.GetFontFamily",
                    "Falling back to default FontFamily for '" + key + "': " + ex.Message);
                return FallbackFontFamily;
            }
        }

        private static string BuildFontFamilySpec(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return FallbackFontSpec;
            }

            string mapped = key;
            if (mapped.IndexOf("微软雅黑", StringComparison.Ordinal) >= 0 ||
                mapped.IndexOf("Microsoft YaHei UI", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                mapped = mapped
                    .Replace("微软雅黑", "Microsoft YaHei")
                    .Replace("Microsoft YaHei UI", "Microsoft YaHei")
                    .Replace("microsoft yahei ui", "Microsoft YaHei");
            }

            if (mapped.IndexOf("宋体", StringComparison.Ordinal) >= 0)
            {
                mapped = mapped.Replace("宋体", "SimSun, Batang");
            }

            if (mapped.IndexOf("Malgun Gothic", StringComparison.OrdinalIgnoreCase) >= 0 &&
                mapped.IndexOf("Arial", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return mapped;
            }

            return mapped + ", Malgun Gothic, Segoe UI, Arial";
        }

        private static double SanitizeFinite(double value, double fallback, int digits)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                return fallback;
            }

            return Math.Round(value, digits);
        }

        private readonly struct TypefaceKey : IEquatable<TypefaceKey>
        {
            public TypefaceKey(string family, FontStyle style, FontWeight weight)
            {
                Family = family ?? string.Empty;
                Style = style;
                Weight = weight;
            }

            public string Family { get; }

            public FontStyle Style { get; }

            public FontWeight Weight { get; }

            public bool Equals(TypefaceKey other)
            {
                return string.Equals(Family, other.Family, StringComparison.OrdinalIgnoreCase) &&
                       Style.Equals(other.Style) &&
                       Weight.Equals(other.Weight);
            }

            public override bool Equals(object obj)
            {
                return obj is TypefaceKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = StringComparer.OrdinalIgnoreCase.GetHashCode(Family);
                    h = (h * 397) ^ Style.GetHashCode();
                    h = (h * 397) ^ Weight.GetHashCode();
                    return h;
                }
            }
        }

        private readonly struct SolidPenKey : IEquatable<SolidPenKey>
        {
            public SolidPenKey(Color color, double thickness, PenLineCap cap, PenLineJoin join)
            {
                Color = color;
                Thickness = thickness;
                Cap = cap;
                Join = join;
            }

            public Color Color { get; }

            public double Thickness { get; }

            public PenLineCap Cap { get; }

            public PenLineJoin Join { get; }

            public bool Equals(SolidPenKey other)
            {
                return Color.Equals(other.Color) &&
                       Thickness.Equals(other.Thickness) &&
                       Cap == other.Cap &&
                       Join == other.Join;
            }

            public override bool Equals(object obj)
            {
                return obj is SolidPenKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = Color.GetHashCode();
                    h = (h * 397) ^ Thickness.GetHashCode();
                    h = (h * 397) ^ (int)Cap;
                    h = (h * 397) ^ (int)Join;
                    return h;
                }
            }
        }

        private readonly struct SpaceWidthKey : IEquatable<SpaceWidthKey>
        {
            public SpaceWidthKey(string family, double fontSize, bool bold, bool italic, double pixelsPerDip)
            {
                Family = family ?? string.Empty;
                FontSize = fontSize;
                Bold = bold;
                Italic = italic;
                PixelsPerDip = pixelsPerDip;
            }

            public string Family { get; }

            public double FontSize { get; }

            public bool Bold { get; }

            public bool Italic { get; }

            public double PixelsPerDip { get; }

            public bool Equals(SpaceWidthKey other)
            {
                return string.Equals(Family, other.Family, StringComparison.OrdinalIgnoreCase) &&
                       FontSize.Equals(other.FontSize) &&
                       Bold == other.Bold &&
                       Italic == other.Italic &&
                       PixelsPerDip.Equals(other.PixelsPerDip);
            }

            public override bool Equals(object obj)
            {
                return obj is SpaceWidthKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = StringComparer.OrdinalIgnoreCase.GetHashCode(Family);
                    h = (h * 397) ^ FontSize.GetHashCode();
                    h = (h * 397) ^ (Bold ? 1 : 0);
                    h = (h * 397) ^ (Italic ? 2 : 0);
                    h = (h * 397) ^ PixelsPerDip.GetHashCode();
                    return h;
                }
            }
        }

        private readonly struct DashedPenKey : IEquatable<DashedPenKey>
        {
            public DashedPenKey(
                Color color,
                double thickness,
                PenLineCap cap,
                PenLineCap dashCap,
                PenLineJoin join,
                string dashKey)
            {
                Color = color;
                Thickness = thickness;
                Cap = cap;
                DashCap = dashCap;
                Join = join;
                DashKey = dashKey ?? string.Empty;
            }

            public Color Color { get; }

            public double Thickness { get; }

            public PenLineCap Cap { get; }

            public PenLineCap DashCap { get; }

            public PenLineJoin Join { get; }

            public string DashKey { get; }

            public bool Equals(DashedPenKey other)
            {
                return Color.Equals(other.Color) &&
                       Thickness.Equals(other.Thickness) &&
                       Cap == other.Cap &&
                       DashCap == other.DashCap &&
                       Join == other.Join &&
                       string.Equals(DashKey, other.DashKey, StringComparison.Ordinal);
            }

            public override bool Equals(object obj)
            {
                return obj is DashedPenKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = Color.GetHashCode();
                    h = (h * 397) ^ Thickness.GetHashCode();
                    h = (h * 397) ^ (int)Cap;
                    h = (h * 397) ^ (int)DashCap;
                    h = (h * 397) ^ (int)Join;
                    h = (h * 397) ^ StringComparer.Ordinal.GetHashCode(DashKey);
                    return h;
                }
            }
        }

        private readonly struct ImageCacheEntry
        {
            public ImageCacheEntry(ImageSource image)
            {
                Image = image;
            }

            public ImageSource Image { get; }
        }

        private readonly struct ImageCacheKey : IEquatable<ImageCacheKey>
        {
            public ImageCacheKey(int length, string sha256Hex)
            {
                Length = length;
                Sha256Hex = sha256Hex ?? string.Empty;
            }

            public int Length { get; }

            public string Sha256Hex { get; }

            public bool Equals(ImageCacheKey other)
            {
                return Length == other.Length &&
                       string.Equals(Sha256Hex, other.Sha256Hex, StringComparison.Ordinal);
            }

            public override bool Equals(object obj)
            {
                return obj is ImageCacheKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    return (Length * 397) ^ StringComparer.Ordinal.GetHashCode(Sha256Hex);
                }
            }
        }
    }
}
