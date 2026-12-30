using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using EddxViewer.Export;
using EddxViewer.Models;
using EddxViewer.Parsing;
using EddxViewer.Rendering;
using EddxViewer.Viewers;

namespace EddxViewer.Tests
{
    internal static class EddxStrokeTests
    {
        private const string Fill = "<LineFill Type='Solid'><Color V='#ff000000'/></LineFill>";

        private static EddxLine Parse(string elements) =>
            ShapeXmlParser.ParseLine(XElement.Parse("<LineFormat>" + elements + Fill + "</LineFormat>"));

        private static Pen PenFor(string elements) => WpfBrushPenFactory.CreatePen(Parse(elements));

        public static void Formats()
        {
            foreach (string syntax in new[] { "ID='9'/>", "V='9'/>", "Value='9'/>", "ID='' V='9'/>",
                ">9</LinePattern>", "><ID V='9'/></LinePattern>" })
            {
                var line = Parse("<LineWeight>0</LineWeight><LineCap>2</LineCap><LinePattern " + syntax);
                TestAssert.Equal(9, line.PatternId);
                TestAssert.Equal(0.0, line.Weight);
                TestAssert.Equal(LineCapKind.Square, line.CapKind);
            }
            TestAssert.Equal(1.0, Parse("").Weight);
            TestAssert.Equal(1.0, Parse("<LineWeight V='NaN'/>").Weight);
            TestAssert.Equal(1, Parse("<LinePattern ID='bad'/>").PatternId);
            TestAssert.Equal(0.32, Parse("<LineWeight Value='0.32'/>").Weight);
        }

        public static void MeasuredPatterns()
        {
            double[] periods = { 16, 7, 23.5, 31, 39.5, 41, 52, 10, 5, 13.5, 18.5, 22,
                22, 29, 31, 12.5, 43.5, 56, 74.5, 82, 102, 5 };
            for (int i = 0; i < periods.Length; ++i)
            {
                Pen p = PenFor($"<LineWeight V='2'/><LinePattern ID='{i+2}'/>");
                TestAssert.True(p.IsFrozen);
                TestAssert.Equal(2d, p.Thickness);
                TestAssert.EqualApprox(periods[i], p.DashStyle.Dashes.Sum(), 1e-6, $"Pattern {i+2}");
            }
            Pen ordinary = PenFor("<LineCap V='Square'/><LinePattern ID='9'/>");
            TestAssert.Equal(PenLineCap.Square, ordinary.DashCap);
            TestAssert.True(ordinary.DashStyle.Dashes.SequenceEqual(new[] { 6d, 4d }));
            TestAssert.True(PenFor("<LinePattern ID='13'/>").DashStyle.Dashes
                .SequenceEqual(new[] { 6d, 2.5, 6d, 2.5, 2.5, 2.5 }));
            TestAssert.True(PenFor("<LinePattern ID='23'/>").DashStyle.Dashes.SequenceEqual(new[] { 3.8, 1.2 }));
            TestAssert.True(GeometryHelper.GetDashPattern(9).SequenceEqual(new[] { 4d, 2.5 }),
                "Visio must continue using its original pattern table.");
            TestAssert.Equal(1.6667, PenFor("<LineWeight V='1.66667'/>").Thickness);
            TestAssert.Equal(0.25, PenFor("<LineWeight V='0.25'/>").Thickness);
            var gradient = new LinearGradientBrush(Colors.Red, Colors.Blue, 30);
            gradient.Freeze();
            var round = WpfBrushPenFactory.CreatePenWithThickness(
                Parse("<LineCap V='Round'/><LinePattern ID='9'/>"), gradient, 2.0);
            TestAssert.Equal(PenLineCap.Round, round.DashCap);
            TestAssert.True(round.DashStyle.Dashes.SequenceEqual(ordinary.DashStyle.Dashes));
        }

        private static EddxPage Page(string weight, int pattern = 9, bool noLine = false)
        {
            var xml = XElement.Parse($@"<Page><PageProps><Width V='128'/><Height V='16'/></PageProps>
                <Shape Type='Shape' ID='1'><Transform><Width V='100'/><Height V='0'/>
                <GPinX V='58'/><GPinY V='8'/><LocPinX V='50'/><LocPinY V='0'/></Transform>
                <ShapeFormat><LineFormat><LineWeight V='{weight}'/><LineCap V='Square'/>
                <LinePattern ID='{pattern}'/>{Fill}</LineFormat></ShapeFormat>
                <Geometries><Geometry><NoFill V='1'/><NoLine V='{(noLine ? 1 : 0)}'/>
                <MoveTo><X V='0'/><Y V='0'/></MoveTo><LineTo><X V='100'/><Y V='0'/></LineTo>
                </Geometry></Geometries></Shape></Page>");
            return ShapeXmlParser.ParsePage(xml, 0, null, null);
        }

        private static IEnumerable<GeometryDrawing> Paths(DrawingGroup group)
        {
            foreach (var item in group.Children)
            {
                if (item is GeometryDrawing shape && shape.Pen != null)
                    yield return shape;
                if (item is DrawingGroup nested)
                    foreach (var path in Paths(nested))
                        yield return path;
            }
        }

        public static void Visibility()
        {
            var visible = WpfDiagramRenderer.RenderPage(Page("1", 0));
            var solid = Paths(visible).Single().Pen;
            TestAssert.True(solid.DashStyle == null || solid.DashStyle.Dashes.Count == 0);
            TestAssert.False(Paths(WpfDiagramRenderer.RenderPage(Page("1", 0, true))).Any());
            TestAssert.Null(WpfBrushPenFactory.CreatePen(new EddxLine { Fill = new EddxFill { Type = "None" } }));
            var invalid = Parse("");
            invalid.Weight = -2;
            TestAssert.Null(WpfBrushPenFactory.CreatePen(invalid));
            TestAssert.Same(visible, EddxHairlines.Prepare(visible, 8, out var normal));
            TestAssert.Null(normal);
        }

        public static void ScaleIsolation()
        {
            var source = WpfDiagramRenderer.RenderPage(Page("0"));
            var original = Paths(source).Single();
            TestAssert.True(source.IsFrozen && original.Pen.IsFrozen);
            TestAssert.Equal(PenLineCap.Flat, original.Pen.DashCap);

            var ui = EddxHairlines.Prepare(source, 2, out var live);
            var bitmap = EddxHairlines.Prepare(source, 6.25, out _);
            var stroke = Paths(ui).Single();
            TestAssert.Same(original.Geometry, stroke.Geometry);
            TestAssert.EqualApprox(0.5, stroke.Pen.Thickness);
            live.SetScale(9.07 * 1.25);
            TestAssert.EqualApprox(1.0, stroke.Pen.Thickness * 9.07 * 1.25);
            TestAssert.EqualApprox(0.16, Paths(bitmap).Single().Pen.Thickness);
            TestAssert.Equal(1.0, original.Pen.Thickness);

            // A same-colour normal pen may already have existed in the cache.
            foreach (string weight in new[] { "0", "0.25", "0.5", "0.75", "0.90", "0.94", "1", "1.66667", "2" })
            {
                var doc = Page(weight);
                var frozen = WpfDiagramRenderer.RenderPage(doc);
                var scaled = EddxHairlines.Prepare(frozen, 8, out _);
                double w = doc.Shapes[0].Line.Weight;
                TestAssert.EqualApprox(w < 0.94 ? 0.125 : Math.Floor(w + 0.06), Paths(scaled).Single().Pen.Thickness);
            }

            var thin = WpfDiagramRenderer.RenderPage(Page("0", 1));
            var regular = WpfDiagramRenderer.RenderPage(Page("1", 1));
            TestAssert.NotSame(thin, EddxHairlines.Prepare(thin, 2, out _));
            TestAssert.Same(regular, EddxHairlines.Prepare(regular, 2, out _));
        }

        public static void ZoomAndPageSwitch()
        {
            var host = new UI.VectorDiagramHost();
            var hair = WpfDiagramRenderer.RenderPage(Page("0"));
            var normal = WpfDiagramRenderer.RenderPage(Page("1"));
            var display = (DrawingVisual)VisualTreeHelper.GetChild(host, 0);
            double dpi = VisualTreeHelper.GetDpi(host).DpiScaleX;

            host.SetZoom(2.0);
            host.SetDrawing(hair, 128, 16);
            foreach (double zoom in new[] { 2.0, 9.07, 0.5, 1.0 })
            {
                host.SetZoom(zoom);
                var pen = Paths(display.Drawing).Single().Pen;
                TestAssert.EqualApprox(1.0, pen.Thickness * zoom * dpi);
                TestAssert.EqualApprox(10.0, pen.DashStyle.Dashes.Sum() * pen.Thickness * zoom * dpi);
            }

            host.SetDrawing(normal, 128, 16);
            host.SetZoom(4.0);
            TestAssert.Equal(1d, Paths(display.Drawing).Single().Pen.Thickness);
            host.SetDrawing(null, 0, 0);
            host.SetZoom(3.0);
            host.SetDrawing(hair, 128, 16);
            TestAssert.EqualApprox(1.0, Paths(display.Drawing).Single().Pen.Thickness * 3.0 * dpi);
            TestAssert.True(hair.IsFrozen);
        }

        public static void CapAndPitch()
        {
            var hair = PenFor("<LineWeight V='0'/><LinePattern ID='23'/>");
            TestAssert.EqualApprox(319.0 / 64, hair.DashStyle.Dashes.Sum(), 0.0001);
            var regular = PenFor("<LineWeight V='1'/><LinePattern ID='23'/>");
            TestAssert.EqualApprox(5.0, regular.DashStyle.Dashes.Sum());

            // 100 units end exactly at the start of dash 11. No dot after
            // dash 10, and no trimming when a real 11th dash is present.
            foreach (LineCapKind cap in new[] { LineCapKind.Round, LineCapKind.Square })
            {
                var model = Page("1");
                var shape = model.Shapes.Single();
                shape.Line.CapKind = cap;
                foreach (int length in new[] { 100, 103 })
                {
                    shape.Geometries[0].Commands[1].X = length;
                    var drawing = WpfDiagramRenderer.RenderPage(model);
                    var page = new DiagramViewPage { Width = 128, Height = 16, Render = () => drawing };
                    var raster = DiagramExporter.RenderPageToBitmap(page, 4);
                    var rgb = DiagramExporter.ExtractRgb24FromPbgra32(raster);
                    byte pixel = rgb[3 * (32 * raster.PixelWidth + 432)];
                    TestAssert.True(length == 100 ? pixel > 245 : pixel < 10, $"Unexpected terminal cap at length {length}");
                    TestAssert.Equal((double)length, shape.Geometries[0].Commands[1].X);
                }
            }
        }

        public static void SharedEdges()
        {
            // Adjacent white rectangles, one with a fractional gap and one
            // overlapping the next. Keep both paths and their winding order.
            const string rectangle = @"<Shape Type='Shape' ID='{0}'>
              <Transform><Width V='48.7559'/><Height V='8.69291'/>
              <GPinX V='8'/><GPinY V='{1}'/><LocPinX V='0'/><LocPinY V='0'/></Transform>
              <ShapeFormat><FillFormat Type='Solid'><Color V='#ffffffff'/></FillFormat>
              <LineFormat><LineWeight V='0'/><LineCap V='Square'/><LinePattern ID='9'/>"
              + Fill + @"</LineFormat></ShapeFormat>
              <Geometries><Geometry><Closed V='1'/>
              <MoveTo><X V='0'/><Y V='8.69291'/></MoveTo>
              <LineTo><X V='48.7559'/><Y V='8.69291'/></LineTo>
              <LineTo><X V='48.7559'/><Y V='0'/></LineTo>
              <LineTo><X V='0'/><Y V='0'/></LineTo>
              <LineTo><X V='0'/><Y V='8.69291'/></LineTo>
              </Geometry></Geometries></Shape>";
            var xml = new XElement("Page");
            string[] offsets = { "28.672", "20.469", "11.776", "3" };
            foreach (string offset in offsets)
                xml.Add(XElement.Parse(string.Format(rectangle, xml.Elements().Count() + 1, offset)));
            var page = ShapeXmlParser.ParsePage(xml, 0, null, null);
            var frozen = WpfDiagramRenderer.RenderPage(page);
            var adapted = EddxHairlines.Prepare(frozen, 9.07, out _);
            var original = Paths(frozen).ToArray();
            var resized = Paths(adapted).ToArray();
            TestAssert.Equal(4, resized.Length);
            for (int i = 0; i < resized.Length; ++i)
            {
                TestAssert.Same(original[i].Geometry, resized[i].Geometry);
                TestAssert.Same(original[i].Brush, resized[i].Brush);
                TestAssert.EqualApprox(1.0, resized[i].Pen.Thickness * 9.07);
                TestAssert.EqualApprox(48.7559, resized[i].Geometry.Bounds.Width, 0.0001);
            }
            TestAssert.EqualApprox(8.776,
                page.Shapes[2].Transform.GPinY - page.Shapes[3].Transform.GPinY);
        }

        public static void RasterSpacing()
        {
            var page = new DiagramViewPage { Width = 128, Height = 16, Render = () => WpfDiagramRenderer.RenderPage(Page("0")) };
            var original = page.GetOrRenderDrawing();
            foreach (int scale in new[] { 1, 2, 4, 8, 64 })
            {
                var bitmap = DiagramExporter.RenderPageToBitmap(page, scale);
                int width = bitmap.PixelWidth;
                int effectiveScale = width / 128;
                var rgb = DiagramExporter.ExtractRgb24FromPbgra32(bitmap);
                int y = bitmap.PixelHeight / 2;
                int runs = 0, ink = 0;
                bool wasInk = false;
                for (int x = 8 * effectiveScale; x < 108 * effectiveScale; ++x)
                {
                    int coverage = 0;
                    for (int j = y - 2; j <= y + 2; ++j)
                        coverage += 255 - rgb[3 * (j * width + x)];
                    bool black = coverage > 100;
                    if (black && !wasInk) ++runs;
                    if (black) ++ink;
                    wasInk = black;
                }
                TestAssert.Equal(10 * effectiveScale, runs, $"Dash count at {scale}x");
                TestAssert.True(Math.Abs(60 * effectiveScale - ink) <= 2, $"6 on, 4 off at {scale}x");
                TestAssert.Same(original, page.GetOrRenderDrawing());
            }
        }
    }
}
