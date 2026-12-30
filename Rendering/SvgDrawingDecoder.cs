using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using EddxViewer.Shared;

namespace EddxViewer.Rendering
{
    internal static class SvgDrawingDecoder
    {
        private const int MaxSvgDepth = 32;
        private const int MaxSvgElements = 50000;

        private static readonly Regex SvgTransformRegex = new Regex(@"([a-zA-Z]+)\s*\(([^)]*)\)", RegexOptions.Compiled);
        private static readonly Regex SvgNumberRegex = new Regex(@"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?", RegexOptions.Compiled);
        private static readonly string[] SvgPresentationAttributes =
        {
            "fill",
            "stroke",
            "stroke-width",
            "opacity",
            "fill-opacity",
            "stroke-opacity",
            "display",
            "visibility"
        };

        private struct SvgPaintState
        {
            public string Fill { get; set; }
            public string Stroke { get; set; }
            public double StrokeWidth { get; set; }
            public double Opacity { get; set; }
            public double FillOpacity { get; set; }
            public double StrokeOpacity { get; set; }
        }

        internal static bool LooksLikeSvg(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 10)
                return false;
            int checkLen = Math.Min(bytes.Length, 256);
            string head = Encoding.UTF8.GetString(bytes, 0, checkLen).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            return head.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) ||
                   (head.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) &&
                    head.IndexOf("<svg", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        internal static DrawingImage TryDecodeSvgToDrawingImage(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
                return null;

            try
            {
                XDocument doc;
                using (var ms = new MemoryStream(bytes, writable: false))
                {
                    doc = PackageXmlHelper.LoadXmlSafe(ms, preserveWhitespace: false);
                }

                var root = doc?.Root;
                if (root == null || !string.Equals(root.Name.LocalName, "svg", StringComparison.OrdinalIgnoreCase))
                    return null;

                Rect viewBox = ParseSvgViewBox(root);
                var dg = new DrawingGroup();
                using (var dc = dg.Open())
                {
                    bool hasViewBoxClip = !viewBox.IsEmpty && viewBox.Width > 0 && viewBox.Height > 0;
                    if (hasViewBoxClip)
                    {
                        dc.DrawRectangle(Brushes.Transparent, null, viewBox);
                        dc.PushClip(WpfBrushPenFactory.CreateFrozenRectGeometry(viewBox));
                    }

                    try
                    {
                        var initialStyle = new SvgPaintState
                        {
                            Fill = "#000000",
                            Stroke = "none",
                            StrokeWidth = 1.0,
                            Opacity = 1.0,
                            FillOpacity = 1.0,
                            StrokeOpacity = 1.0
                        };

                        var defsById = new Dictionary<string, XElement>(StringComparer.Ordinal);
                        foreach (var el in root.Descendants())
                        {
                            string id = (string)el.Attribute("id");
                            if (!string.IsNullOrEmpty(id))
                                defsById[id] = el;
                        }

                        var activeUseIds = new HashSet<string>(StringComparer.Ordinal);
                        int remainingElements = MaxSvgElements;
                        RenderSvgElement(dc, root, initialStyle, defsById, activeUseIds, ref remainingElements, 0);
                        if (remainingElements <= 0)
                        {
                            AppLogger.LogWarning(
                                "SvgDrawingDecoder.TryDecodeSvgToDrawingImage",
                                "SVG element render budget exceeded; output truncated.");
                        }
                    }
                    finally
                    {
                        if (hasViewBoxClip)
                            dc.Pop();
                    }
                }

                dg.Freeze();
                var di = new DrawingImage(dg);
                di.Freeze();
                return di;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException || ex is StackOverflowException || ex is AccessViolationException))
            {
                AppLogger.LogWarning("SvgDrawingDecoder.TryDecodeSvgToDrawingImage", ex.Message);
                return null;
            }
        }

        private static Rect ParseSvgViewBox(XElement svg)
        {
            string vb = (string)svg.Attribute("viewBox");
            if (!string.IsNullOrWhiteSpace(vb))
            {
                var nums = ParseSvgNumbers(vb);
                if (nums.Count >= 4 && nums[2] > 0 && nums[3] > 0)
                    return new Rect(nums[0], nums[1], nums[2], nums[3]);
            }

            double w = ParseSvgLength((string)svg.Attribute("width"), 0.0);
            double h = ParseSvgLength((string)svg.Attribute("height"), 0.0);
            return (w > 0 && h > 0) ? new Rect(0, 0, w, h) : Rect.Empty;
        }

        private static bool IsNonRenderedContainerTag(string tag)
        {
            return string.Equals(tag, "defs", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(tag, "style", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(tag, "title", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(tag, "desc", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(tag, "metadata", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(tag, "clipPath", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(tag, "mask", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(tag, "linearGradient", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(tag, "radialGradient", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsGroupTag(string tag)
        {
            return string.Equals(tag, "svg", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(tag, "g", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(tag, "a", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(tag, "symbol", StringComparison.OrdinalIgnoreCase);
        }

        private static void RenderSvgElement(
            DrawingContext dc,
            XElement el,
            SvgPaintState parentState,
            Dictionary<string, XElement> defsById,
            HashSet<string> activeUseIds,
            ref int remainingElements,
            int depth)
        {
            if (el == null || depth > MaxSvgDepth || remainingElements <= 0)
                return;

            remainingElements--;

            string tag = el.Name.LocalName;
            if (IsNonRenderedContainerTag(tag))
                return;

            var state = InheritSvgStyle(el, parentState);
            if (state.Opacity <= 0.001)
                return;

            string ownId = (string)el.Attribute("id");
            bool addedOwnId = !string.IsNullOrEmpty(ownId) && activeUseIds.Add(ownId);

            bool hasTransform = false;
            bool hasOpacity = false;
            try
            {
                string tfAttr = (string)el.Attribute("transform");
                if (!string.IsNullOrWhiteSpace(tfAttr))
                {
                    var m = ParseSvgTransform(tfAttr);
                    if (!m.IsIdentity)
                    {
                        dc.PushTransform(WpfBrushPenFactory.CreateFrozenMatrixTransform(m));
                        hasTransform = true;
                    }
                }

                if (state.Opacity < 0.999)
                {
                    dc.PushOpacity(state.Opacity);
                    hasOpacity = true;
                }

                if (IsGroupTag(tag))
                {
                    var childState = state;
                    childState.Opacity = 1.0;
                    foreach (var child in el.Elements())
                    {
                        if (remainingElements <= 0)
                            break;
                        RenderSvgElement(dc, child, childState, defsById, activeUseIds, ref remainingElements, depth + 1);
                    }
                    return;
                }

                if (string.Equals(tag, "use", StringComparison.OrdinalIgnoreCase))
                {
                    string href = (string)el.Attribute("href") ??
                                  (string)el.Attribute(XName.Get("href", "http://www.w3.org/1999/xlink"));
                    if (!string.IsNullOrEmpty(href) && href.StartsWith("#", StringComparison.Ordinal))
                    {
                        string targetId = href.Substring(1);
                        if (!string.IsNullOrEmpty(targetId) &&
                            !activeUseIds.Contains(targetId) &&
                            defsById.TryGetValue(targetId, out var target))
                        {
                            double ux = ParseSvgLength((string)el.Attribute("x"), 0.0);
                            double uy = ParseSvgLength((string)el.Attribute("y"), 0.0);
                            bool moved = Math.Abs(ux) > 1e-4 || Math.Abs(uy) > 1e-4;
                            bool pushedMove = false;
                            bool addedTargetId = activeUseIds.Add(targetId);
                            try
                            {
                                if (moved)
                                {
                                    dc.PushTransform(WpfBrushPenFactory.CreateFrozenTranslateTransform(ux, uy));
                                    pushedMove = true;
                                }

                                var childState = state;
                                childState.Opacity = 1.0;
                                RenderSvgElement(dc, target, childState, defsById, activeUseIds, ref remainingElements, depth + 1);
                            }
                            finally
                            {
                                if (pushedMove)
                                    dc.Pop();
                                if (addedTargetId)
                                    activeUseIds.Remove(targetId);
                            }
                        }
                    }
                    return;
                }

                Geometry geom = BuildSvgPrimitiveGeometry(el, tag);
                if (geom != null)
                {
                    SolidColorBrush fill = ParseSvgPaintBrush(state.Fill, state.FillOpacity);
                    Pen strokePen = null;
                    if (!string.IsNullOrEmpty(state.Stroke) &&
                        !string.Equals(state.Stroke, "none", StringComparison.OrdinalIgnoreCase) &&
                        state.StrokeWidth > 0.001)
                    {
                        var sb = ParseSvgPaintBrush(state.Stroke, state.StrokeOpacity);
                        if (sb != null)
                        {
                            strokePen = RenderResourceCache.GetFrozenSolidPen(
                                sb.Color,
                                state.StrokeWidth,
                                PenLineCap.Flat,
                                PenLineJoin.Round);
                        }
                    }

                    if (fill != null || strokePen != null)
                        dc.DrawGeometry(fill, strokePen, geom);
                }
            }
            finally
            {
                if (hasOpacity)
                    dc.Pop();
                if (hasTransform)
                    dc.Pop();
                if (addedOwnId)
                    activeUseIds.Remove(ownId);
            }
        }

        private static Geometry BuildSvgPrimitiveGeometry(XElement el, string tag)
        {
            if (string.Equals(tag, "path", StringComparison.OrdinalIgnoreCase))
            {
                string d = (string)el.Attribute("d");
                if (string.IsNullOrWhiteSpace(d))
                    return null;
                try
                {
                    var g = Geometry.Parse(d);
                    if (!g.IsFrozen && g.CanFreeze)
                        g.Freeze();
                    return g;
                }
                catch (Exception ex)
                {
                    AppLogger.LogWarning("SvgDrawingDecoder.PathParse", ex.Message);
                    return null;
                }
            }

            if (string.Equals(tag, "rect", StringComparison.OrdinalIgnoreCase))
            {
                double x = ParseSvgLength((string)el.Attribute("x"), 0.0);
                double y = ParseSvgLength((string)el.Attribute("y"), 0.0);
                double w = ParseSvgLength((string)el.Attribute("width"), 0.0);
                double h = ParseSvgLength((string)el.Attribute("height"), 0.0);
                if (w <= 0 || h <= 0)
                    return null;
                double rx = Math.Max(0.0, ParseSvgLength((string)el.Attribute("rx"), 0.0));
                double ry = Math.Max(0.0, ParseSvgLength((string)el.Attribute("ry"), rx));
                if (rx <= 0 && ry > 0)
                    rx = ry;
                return WpfBrushPenFactory.CreateFrozenRectGeometry(new Rect(x, y, w, h), rx, ry);
            }

            if (string.Equals(tag, "circle", StringComparison.OrdinalIgnoreCase))
            {
                double cx = ParseSvgLength((string)el.Attribute("cx"), 0.0);
                double cy = ParseSvgLength((string)el.Attribute("cy"), 0.0);
                double r = ParseSvgLength((string)el.Attribute("r"), 0.0);
                if (r <= 0)
                    return null;
                var eg = new EllipseGeometry(new Point(cx, cy), r, r);
                eg.Freeze();
                return eg;
            }

            if (string.Equals(tag, "ellipse", StringComparison.OrdinalIgnoreCase))
            {
                double cx = ParseSvgLength((string)el.Attribute("cx"), 0.0);
                double cy = ParseSvgLength((string)el.Attribute("cy"), 0.0);
                double rx = ParseSvgLength((string)el.Attribute("rx"), 0.0);
                double ry = ParseSvgLength((string)el.Attribute("ry"), 0.0);
                if (rx <= 0 || ry <= 0)
                    return null;
                var eg = new EllipseGeometry(new Point(cx, cy), rx, ry);
                eg.Freeze();
                return eg;
            }

            if (string.Equals(tag, "line", StringComparison.OrdinalIgnoreCase))
            {
                double x1 = ParseSvgLength((string)el.Attribute("x1"), 0.0);
                double y1 = ParseSvgLength((string)el.Attribute("y1"), 0.0);
                double x2 = ParseSvgLength((string)el.Attribute("x2"), 0.0);
                double y2 = ParseSvgLength((string)el.Attribute("y2"), 0.0);
                var lg = new LineGeometry(new Point(x1, y1), new Point(x2, y2));
                lg.Freeze();
                return lg;
            }

            if (string.Equals(tag, "polygon", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(tag, "polyline", StringComparison.OrdinalIgnoreCase))
            {
                var nums = ParseSvgNumbers((string)el.Attribute("points"));
                if (nums.Count < 4)
                    return null;
                bool closed = string.Equals(tag, "polygon", StringComparison.OrdinalIgnoreCase);
                var sg = new StreamGeometry();
                using (var ctx = sg.Open())
                {
                    ctx.BeginFigure(new Point(nums[0], nums[1]), closed, closed);
                    for (int i = 2; i + 1 < nums.Count; i += 2)
                        ctx.LineTo(new Point(nums[i], nums[i + 1]), true, true);
                }
                sg.Freeze();
                return sg;
            }

            return null;
        }

        private static SvgPaintState InheritSvgStyle(XElement el, SvgPaintState s)
        {
            void ApplyProp(string k, string v)
            {
                if (string.IsNullOrWhiteSpace(k) || string.IsNullOrWhiteSpace(v))
                    return;

                string key = k.Trim();
                string val = v.Trim();
                if (string.Equals(key, "fill", StringComparison.OrdinalIgnoreCase))
                    s.Fill = val;
                else if (string.Equals(key, "stroke", StringComparison.OrdinalIgnoreCase))
                    s.Stroke = val;
                else if (string.Equals(key, "stroke-width", StringComparison.OrdinalIgnoreCase))
                    s.StrokeWidth = Math.Max(0.0, ParseSvgLength(val, s.StrokeWidth));
                else if (string.Equals(key, "opacity", StringComparison.OrdinalIgnoreCase))
                    s.Opacity = TextLayoutHelper.Clamp(ParseSvgLength(val, 1.0), 0.0, 1.0);
                else if (string.Equals(key, "fill-opacity", StringComparison.OrdinalIgnoreCase))
                    s.FillOpacity = TextLayoutHelper.Clamp(ParseSvgLength(val, 1.0), 0.0, 1.0);
                else if (string.Equals(key, "stroke-opacity", StringComparison.OrdinalIgnoreCase))
                    s.StrokeOpacity = TextLayoutHelper.Clamp(ParseSvgLength(val, 1.0), 0.0, 1.0);
                else if (string.Equals(key, "display", StringComparison.OrdinalIgnoreCase) &&
                         string.Equals(val, "none", StringComparison.OrdinalIgnoreCase))
                    s.Opacity = 0.0;
                else if (string.Equals(key, "visibility", StringComparison.OrdinalIgnoreCase) &&
                         string.Equals(val, "hidden", StringComparison.OrdinalIgnoreCase))
                    s.Opacity = 0.0;
            }

            for (int i = 0; i < SvgPresentationAttributes.Length; i++)
            {
                string attrName = SvgPresentationAttributes[i];
                var a = el.Attribute(attrName);
                if (a != null)
                    ApplyProp(attrName, a.Value);
            }

            string styleAttr = (string)el.Attribute("style");
            if (!string.IsNullOrWhiteSpace(styleAttr))
            {
                foreach (var pair in styleAttr.Split(';'))
                {
                    int colon = pair.IndexOf(':');
                    if (colon > 0)
                        ApplyProp(pair.Substring(0, colon), pair.Substring(colon + 1));
                }
            }

            return s;
        }

        private static SolidColorBrush ParseSvgPaintBrush(string paint, double opacity)
        {
            if (string.IsNullOrWhiteSpace(paint))
                return null;
            string p = paint.Trim();
            if (string.Equals(p, "none", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p, "transparent", StringComparison.OrdinalIgnoreCase) ||
                p.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            Color c;
            if (p.StartsWith("#", StringComparison.Ordinal))
            {
                c = ColorParser.ParseColor(p, Colors.Transparent);
            }
            else if (p.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase) ||
                     p.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase))
            {
                var nums = ParseSvgNumbers(p);
                if (nums.Count < 3)
                    return null;
                byte r = (byte)TextLayoutHelper.Clamp(Math.Round(nums[0]), 0, 255);
                byte g = (byte)TextLayoutHelper.Clamp(Math.Round(nums[1]), 0, 255);
                byte b = (byte)TextLayoutHelper.Clamp(Math.Round(nums[2]), 0, 255);
                byte a = nums.Count >= 4
                    ? (byte)TextLayoutHelper.Clamp(Math.Round(nums[3] <= 1.0 ? nums[3] * 255.0 : nums[3]), 0, 255)
                    : (byte)255;
                c = Color.FromArgb(a, r, g, b);
            }
            else
            {
                try
                {
                    var converted = ColorConverter.ConvertFromString(p);
                    if (converted is Color col)
                        c = col;
                    else
                        return null;
                }
                catch
                {
                    return null;
                }
            }

            if (opacity < 0.999)
                c = Color.FromArgb((byte)Math.Round(c.A * TextLayoutHelper.Clamp(opacity, 0.0, 1.0)), c.R, c.G, c.B);
            if (c.A == 0)
                return null;
            return RenderResourceCache.GetFrozenBrush(c);
        }

        private static Matrix ParseSvgTransform(string transform)
        {
            var result = Matrix.Identity;
            foreach (Match m in SvgTransformRegex.Matches(transform))
            {
                string op = m.Groups[1].Value;
                var nums = ParseSvgNumbers(m.Groups[2].Value);
                var step = Matrix.Identity;
                if (string.Equals(op, "translate", StringComparison.OrdinalIgnoreCase))
                {
                    if (nums.Count >= 1)
                        step.Translate(nums[0], nums.Count >= 2 ? nums[1] : 0.0);
                }
                else if (string.Equals(op, "scale", StringComparison.OrdinalIgnoreCase))
                {
                    if (nums.Count >= 1)
                        step.Scale(nums[0], nums.Count >= 2 ? nums[1] : nums[0]);
                }
                else if (string.Equals(op, "rotate", StringComparison.OrdinalIgnoreCase))
                {
                    if (nums.Count >= 3)
                        step.RotateAt(nums[0], nums[1], nums[2]);
                    else if (nums.Count >= 1)
                        step.Rotate(nums[0]);
                }
                else if (string.Equals(op, "matrix", StringComparison.OrdinalIgnoreCase))
                {
                    if (nums.Count >= 6)
                        step = new Matrix(nums[0], nums[1], nums[2], nums[3], nums[4], nums[5]);
                }

                result = Matrix.Multiply(step, result);
            }
            return result;
        }

        private static List<double> ParseSvgNumbers(string s)
        {
            var list = new List<double>();
            if (string.IsNullOrWhiteSpace(s))
                return list;
            foreach (Match m in SvgNumberRegex.Matches(s))
            {
                if (double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) &&
                    GeometryHelper.IsFinite(v))
                {
                    list.Add(v);
                }
            }
            return list;
        }

        private static double ParseSvgLength(string s, double fallback)
        {
            if (string.IsNullOrWhiteSpace(s))
                return fallback;
            var m = SvgNumberRegex.Match(s);
            if (m.Success &&
                double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) &&
                GeometryHelper.IsFinite(v))
            {
                return v;
            }
            return fallback;
        }
    }
}
