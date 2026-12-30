using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Media;
using EddxViewer.Export;
using EddxViewer.Parsing;
using EddxViewer.Viewers;
using EddxViewer.Viewers.Vsdx;

namespace EddxViewer.Tests
{
    internal static class Release104Tests
    {
        private static string Find(string pattern) =>
            Directory.GetFiles(Path.Combine(RepoLocator.FindRepoRoot(), "reference"), pattern,
                SearchOption.AllDirectories).Single();

        public static void HeaderAndVersion()
        {
            using var tmp = new TempTestDirectory();
            string file = tmp.GetFilePath("ordered.eddx");
            SyntheticPackageBuilder.WriteZipPackage(file, new Dictionary<string,string>
            {
                ["document.xml"] = "<Document/>",
                ["pages/page1.xml"] = "<Page><Layout/><PageProps><Width V='1234'/><Height V='555'/></PageProps></Page>"
            });
            using var doc = DiagramViewerDispatcher.Load(file);
            var page = doc.Pages[0];
            TestAssert.Equal(1234d, page.Width);
            TestAssert.Equal(555d, page.Height);
            page.GetOrRenderDrawing();
            File.Copy(Find("sample_01.eddx"), file, true);
            TestAssert.Throws<IOException>(() => DiagramExporter.RenderPageToBitmap(page));
            page.ClearCachedDrawing();
            TestAssert.Throws<IOException>(() => page.GetOrRenderDrawing());
        }

        public static void ConnectorStyles()
        {
            var doc = VsdxParser.Load(Find("44_network*.vsdx"));
            var shape = doc.Pages[0].Shapes.First(x => x.Id == "1").Children.First(x => x.Id == "2");
            var master = doc.Masters["2"].ShapesById["6"];
            VsdxBrushFactory.CreateLinePen(doc, doc.Pages[0], shape, master, out var color, out _);
            TestAssert.Equal(Color.FromRgb(0x73,0xae,0x42), color);
            shape.Cells["LineColor"] = new VsdxCell { Value = "#ffffff" };
            VsdxBrushFactory.CreateLinePen(doc, doc.Pages[0], shape, master, out color, out _);
            TestAssert.Equal(Colors.White, color);
            doc = VsdxParser.Load(Find("34_geometry*.vsdx"));
            master = doc.Masters["5"].TopShapes[0];
            var connectors = doc.Pages[0].Shapes.Where(x => x.MasterId == "5").ToArray();
            TestAssert.Equal(2, connectors.Length);
            foreach (var connector in connectors)
            {
                TestAssert.Equal(4, VsdxStyleResolver.GetLineProperty(doc,doc.Pages[0],connector,master,"EndArrow",0));
                connector.Cells["EndArrow"] = new VsdxCell { Value = "0" };
                TestAssert.Equal(0, VsdxStyleResolver.GetLineProperty(doc,doc.Pages[0],connector,master,"EndArrow",0));
            }
        }

        private static IEnumerable<GlyphRun> Glyphs(Drawing drawing)
        {
            if (drawing is GlyphRunDrawing item) yield return item.GlyphRun;
            if (drawing is DrawingGroup group)
                foreach (Drawing child in group.Children)
                    foreach (var run in Glyphs(child)) yield return run;
        }

        public static void VerticalLabels()
        {
            string file = Find("VT_HTML_SVG*.eddx");
            var page = EddxParser.Load(file).Pages[0];
            var labels = page.Shapes.Where(s => s.Type == "VerticalText").ToList();
            TestAssert.Equal(33, labels.Count);
            page.Shapes.Clear();
            page.Shapes.AddRange(labels);
            var drawing = Rendering.WpfDiagramRenderer.RenderPage(page);
            var text = new string(Glyphs(drawing).SelectMany(g => g.Characters).ToArray());
            foreach (int n in Enumerable.Range(201,32))
                TestAssert.Contains(n.ToString(), text);
            TestAssert.Contains("补建", text);
        }

        public static void TabMapping()
        {
            foreach (var sample in new[] { ("vsdx_visio_connectors",2), ("21_arch",1), ("31_shapes",2), ("40_poi",3) })
            {
                using var doc = DiagramViewerDispatcher.Load(Find(sample.Item1+"*.vsdx"));
                TestAssert.Equal(sample.Item2,doc.ActivePageIndex);
            }
            foreach (var prefix in new[] { "25_arch", "28_network", "35_multipage", "45_flowchart" })
            {
                string file = Find(prefix+"*.vsdx");
                var raw = VsdxParser.Load(file);
                var names = raw.Pages.OrderBy(p => p.IsBackground).Select(p => p.Name).ToArray();
                using var doc = VsdxDiagramViewer.LoadForTabs(file,1.25,CancellationToken.None,names);
                var background = doc.Pages.Last();
                TestAssert.Equal(raw.Pages.Single(p => p.IsBackground).Id, background.SourcePageId);
                TestAssert.NotNull(DiagramExporter.RenderPageToBitmap(background,0.25));
                TestAssert.Throws<InvalidOperationException>(() =>
                    VsdxDiagramViewer.LoadForTabs(file,1.25,CancellationToken.None,new[] { "missing" }));
                if (prefix != "35_multipage") continue;
                var balloons = raw.Pages.Single(p => p.Name == "Flow 2").Shapes
                    .Where(s => s.MasterId == "14").ToArray();
                TestAssert.Equal(3, balloons.Length);
                foreach (var balloon in balloons)
                {
                    var master = raw.Masters["14"].TopShapes[0];
                    double w = VsdxStyleResolver.GetCellDouble(raw, balloon, master, "Width", 0);
                    double h = VsdxStyleResolver.GetCellDouble(raw, balloon, master, "Height", 0);
                    var layout = VsdxTextRenderer.PrepareTextLayout(raw,raw.Pages.Single(p => p.Name == "Flow 2"),
                        balloon,master,balloon.TextPieces,w,h,w/0.644492409939236,h,false,false,1.25,true);
                    TestAssert.False(layout.Is1D);
                    TestAssert.True(layout.Built.All(b => b.Ft.MaxTextWidth > 0 && b.Ft.MaxTextWidth <= h*96 + 0.1));
                }
            }
        }

        public static void Publisher()
        {
            using var temp = new TempTestDirectory();
            string current = typeof(DiagramExporter).Assembly.Location;
            string update = temp.GetFilePath("viewer.update.tmp");
            File.Copy(current, update);
            TestAssert.True(Shared.UpdatePublisher.IsCompatible(current, update));
            TestAssert.False(Shared.UpdatePublisher.IsCompatible(current, temp.GetFilePath("missing.exe")));
        }

        public static void PdfTiling()
        {
            using var temp = new TempTestDirectory();
            string file = temp.GetFilePath("split.pdf");
            var page = new DiagramViewPage { Width=3000, Height=100, Render=() => new DrawingGroup() };
            DiagramExporter.ExportPagesToPdf(new[] {page},file,CancellationToken.None,splitLarge:true);
            TestAssert.Contains("/Count 2", Encoding.ASCII.GetString(File.ReadAllBytes(file)));
        }
    }
}
