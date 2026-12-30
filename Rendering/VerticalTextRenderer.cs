using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Xml;
using EddxViewer.Models;
using EddxViewer.Shared;

namespace EddxViewer.Rendering
{
    // Only read text nodes. No HTML engine, external resources or executable SVG.
    internal static class VerticalTextRenderer
    {
        private static double Number(string value, double fallback)
        {
            if (value == null) return fallback;
            if (value.EndsWith("px", StringComparison.OrdinalIgnoreCase))
                value = value.Substring(0, value.Length - 2);
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
                && Math.Abs(v) <= 100000 ? v : fallback;
        }

        private static FormattedText Format(string value, string family, double size, Brush brush,
            bool bold, bool italic, double dpi)
        {
            if (string.IsNullOrWhiteSpace(family) || family == "微软雅黑" || family.Length > 100 ||
                family.IndexOfAny(new[] { '/', '\\', ':', '#' }) >= 0)
                family = "Microsoft YaHei";
            var face = RenderResourceCache.GetTypeface(family,
                italic ? FontStyles.Italic : FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal);
            return new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                face, Math.Max(1, Math.Min(512, size)), brush, dpi);
        }

        internal static void Draw(DrawingContext dc, EddxShape shape, double dpi)
        {
            foreach (var encoded in new[] { shape.VerticalSvg, shape.VerticalHtml })
            {
                if (string.IsNullOrWhiteSpace(encoded) || encoded.Length > 1048576) continue;
                try
                {
                    var bytes = Convert.FromBase64String(encoded);
                    using var stream = new MemoryStream(bytes, false);
                    var xml = PackageXmlHelper.LoadXmlSafe(stream, true, 1048576);
                    if (xml.Root == null) continue;
                    if (xml.Root.Name.LocalName != "svg")
                    {
                        var text = xml.Root.Value.Trim();
                        if (text.Length == 0 || text.Length > 4096) continue;
                        var ft = Format(text, null, 16, Brushes.Black, false, false, dpi);
                        dc.PushTransform(new RotateTransform(90));
                        try { dc.DrawText(ft, new Point(0, -shape.Transform.Width)); }
                        finally { dc.Pop(); }
                        return;
                    }

                    int count = 0;
                    foreach (var el in xml.Descendants())
                    {
                        if (el.Name.LocalName != "text" || el.Value.Length == 0) continue;
                        if (++count > 4096) break;
                        string Attr(string name) => (string)el.Attribute(name);
                        var color = ColorParser.ParseColor(Attr("fill") ?? "#000000", Colors.Black);
                        var ft = Format(el.Value, Attr("font-family"), Number(Attr("font-size"), 16),
                            RenderResourceCache.GetFrozenBrush(color), Attr("font-weight") == "bold",
                            Attr("font-style") == "italic", dpi);
                        string transform = Attr("transform")?.Trim();
                        bool rotated = transform != null && transform.StartsWith("rotate(", StringComparison.Ordinal)
                            && transform.EndsWith(")", StringComparison.Ordinal);
                        if (rotated)
                        {
                            string[] args = transform.Substring(7, transform.Length - 8)
                                .Split(new[] { ' ', ',', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                            dc.PushTransform(new RotateTransform(args.Length > 0 ? Number(args[0], 0) : 0,
                                args.Length > 2 ? Number(args[1], 0) : 0, args.Length > 2 ? Number(args[2], 0) : 0));
                        }
                        try { dc.DrawText(ft, new Point(Number(Attr("x"), 0), Number(Attr("y"), 0) - ft.Baseline)); }
                        finally { if (rotated) dc.Pop(); }
                    }
                    if (count > 0) return;
                }
                catch (Exception ex) when (!PackageLoadBudget.IsBudgetExceededException(ex) &&
                    (ex is XmlException || ex is FormatException || ex is ArgumentException || ex is InvalidDataException))
                {
                    AppLogger.LogWarning("VerticalText", ex.Message);
                }
            }
            AppLogger.LogWarning("VerticalText", "Unreadable label " + shape.Id);
        }
    }
}
