using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using EddxViewer.Shared;
using EddxViewer.Viewers;
using EddxViewer.Viewers.Vsdx;

namespace EddxViewer.Tests
{
    internal static class VsdxRenderingRegressionTests
    {
        public static void VerifyParserDrawingScaleRawVarColorsAndConnectorStyles()
        {
            string repoRoot = RepoLocator.FindRepoRoot();
            string samplesDir = Path.Combine(repoRoot, "reference", "vsdx_samples");

            string networkPath = Path.Combine(samplesDir, "28_network_aspose_network_diagram.vsdx");
            VsdxDocument networkDoc = VsdxParser.Load(networkPath);
            TestAssert.True(networkDoc.Pages.Count >= 1, "Expected pages in 28_network_aspose_network_diagram.vsdx");
            TestAssert.EqualApprox(12.0, networkDoc.Pages[0].DrawingScaleFactor, 1e-4, "Expected DrawingScaleFactor == 12.0 on 28_network_aspose_network_diagram.vsdx");

            string groupdocsPath = Path.Combine(samplesDir, "45_flowchart_groupdocs_flowchart.vsdx");
            VsdxDocument groupdocsDoc = VsdxParser.Load(groupdocsPath);
            TestAssert.True(groupdocsDoc.Themes.Count >= 1, "Expected theme in 45_flowchart_groupdocs_flowchart.vsdx");
            TestAssert.True(groupdocsDoc.Themes[0].VariationColorSchemes.Count >= 1, "Expected variation color schemes in 45_flowchart_groupdocs_flowchart.vsdx");
            var varScheme0 = groupdocsDoc.Themes[0].VariationColorSchemes[0];
            TestAssert.Equal("#0078B9", varScheme0[202], "Raw varColor3 (202) must not be collapsed by monotone=1");
            TestAssert.Equal("#37BAE8", varScheme0[203], "Raw varColor4 (203) must not be collapsed by monotone=1");
            TestAssert.Equal("#00BC74", varScheme0[204], "Raw varColor5 (204) must be preserved");
            TestAssert.Equal("#F37B49", varScheme0[205], "Raw varColor6 (205) must be preserved");
            TestAssert.Equal("#EF5443", varScheme0[206], "Raw varColor7 (206) must be preserved");

            string serviceBusPath = Path.Combine(samplesDir, "19_arch_ms_iot_worker_service_bus.vsdx");
            VsdxDocument sbDoc = VsdxParser.Load(serviceBusPath);
            TestAssert.True(sbDoc.Themes.Count >= 1, "Expected theme in 19_arch_ms_iot_worker_service_bus.vsdx");
            TestAssert.True(sbDoc.Themes[0].ConnectorLineStyles.Count >= 1, "Expected ConnectorLineStyles parsed from fmtConnectorScheme");
            TestAssert.True(sbDoc.Themes[0].ConnectorFontStyles.Count >= 1, "Expected ConnectorFontStyles parsed from connectorFontStyles");
        }

        public static void VerifyVsdxFidelityFixes()
        {
            // 1. Non-rotated orthogonal dynamic connector (no Angle cell, BeginX != EndX, BeginY != EndY)
            {
                var doc = new VsdxDocument();
                var page = new VsdxPage { Id = "0", Name = "P1", WidthInches = 10, HeightInches = 8 };
                var conn = new VsdxShape { Id = "1", Type = "Shape" };
                conn.Cells["PinX"] = new VsdxCell { Name = "PinX", Value = "3" };
                conn.Cells["PinY"] = new VsdxCell { Name = "PinY", Value = "3" };
                conn.Cells["Width"] = new VsdxCell { Name = "Width", Value = "2" };
                conn.Cells["Height"] = new VsdxCell { Name = "Height", Value = "2" };
                conn.Cells["LocPinX"] = new VsdxCell { Name = "LocPinX", Value = "1" };
                conn.Cells["LocPinY"] = new VsdxCell { Name = "LocPinY", Value = "1" };
                conn.Cells["BeginX"] = new VsdxCell { Name = "BeginX", Value = "2" };
                conn.Cells["BeginY"] = new VsdxCell { Name = "BeginY", Value = "2" };
                conn.Cells["EndX"] = new VsdxCell { Name = "EndX", Value = "4" };
                conn.Cells["EndY"] = new VsdxCell { Name = "EndY", Value = "4" };
                var g = new VsdxGeometrySection { Index = 0, NoFill = true, NoLine = false };
                var r1 = new VsdxGeometryRow { Index = 1, Type = "MoveTo" };
                r1.Cells["X"] = new VsdxCell { Name = "X", Value = "0" };
                r1.Cells["Y"] = new VsdxCell { Name = "Y", Value = "0" };
                var r2 = new VsdxGeometryRow { Index = 2, Type = "LineTo" };
                r2.Cells["X"] = new VsdxCell { Name = "X", Value = "2" };
                r2.Cells["Y"] = new VsdxCell { Name = "Y", Value = "0" };
                var r3 = new VsdxGeometryRow { Index = 3, Type = "LineTo" };
                r3.Cells["X"] = new VsdxCell { Name = "X", Value = "2" };
                r3.Cells["Y"] = new VsdxCell { Name = "Y", Value = "2" };
                g.Rows[1] = r1;
                g.Rows[2] = r2;
                g.Rows[3] = r3;
                conn.Geometries[0] = g;
                page.Shapes.Add(conn);
                doc.Pages.Add(page);

                DrawingGroup dg = VsdxWpfRenderer.RenderPage(doc, page, 1.0);
                // The connector bounds should stay axis-aligned inside [2..4, 4..6] in DIP*96 (not rotated 45 deg outside)
                Rect expectedShape = new Rect(2 * 96, (8 - 4) * 96, 2 * 96, 2 * 96);
                GeometryDrawing gd = FindFirstGeometryDrawing(dg);
                TestAssert.NotNull(gd, "Expected rendered GeometryDrawing for orthogonal connector");
                TestAssert.True(dg.Bounds.Width <= 10 * 96 + 1, "Orthogonal connector rendered cleanly");
                // Confirm no rotation matrix is applied on the connector's DrawingGroup
                bool hasRotation = HasNonZeroRotation(dg);
                TestAssert.False(hasRotation, $"Dynamic connector without Angle cell must not be auto-rotated (expected bounds around {expectedShape}).");
            }

            // 2. Convex ArcTo corner (positive Visio bow in Y-up bulges outward, not inward)
            {
                var g = new VsdxGeometrySection { Index = 0, NoFill = false, NoLine = false };
                var m = new VsdxGeometryRow { Index = 1, Type = "MoveTo" };
                m.Cells["X"] = new VsdxCell { Name = "X", Value = "1" };
                m.Cells["Y"] = new VsdxCell { Name = "Y", Value = "0" };
                var a = new VsdxGeometryRow { Index = 2, Type = "ArcTo" };
                a.Cells["X"] = new VsdxCell { Name = "X", Value = "0" };
                a.Cells["Y"] = new VsdxCell { Name = "Y", Value = "1" };
                a.Cells["A"] = new VsdxCell { Name = "A", Value = "0.2929" };
                g.Rows[1] = m;
                g.Rows[2] = a;

                BuiltVisioGeometry built = VsdxGeometryBuilder.BuildGeometry(g, 1, 1, 1, 1, isFilled: false, rounding: 0, needsDashedStroke: false);
                TestAssert.NotNull(built.Geometry, "Expected built ArcTo geometry");
                // For chord (1,0)->(0,1) with positive bow 0.2929, convex arc passes near (0.2929, 0.2929) in inches => (28.1, 28.1) in DIP
                // Concave arc would pass near (0.7071, 0.7071) => (67.9, 67.9)
                var probePen = new Pen(Brushes.Black, 12.0);
                probePen.Freeze();
                // Chord (1,0)->(0,1) going CCW around the origin puts (0.7071, 0.7071) on the outward (convex) corner side
                // and (0.2929, 0.2929) on the inward (concave) side toward (0,0).
                TestAssert.True(
                    built.Geometry.StrokeContains(probePen, new Point(96.0 * 0.7071, 96.0 * 0.7071)),
                    "Positive Visio ArcTo bow must pass through convex outward midpoint ~(67.9, 67.9).");
                TestAssert.False(
                    built.Geometry.StrokeContains(probePen, new Point(96.0 * 0.2929, 96.0 * 0.2929)),
                    "Positive Visio ArcTo bow must NOT bulge concavely inward through ~(28.1, 28.1).");
            }

            // 3. QuickStyleFillColor = 202..206 resolves to non-white variation colors
            {
                var doc = new VsdxDocument();
                var theme = new VsdxTheme();
                theme.Colors["dk1"] = "#000000";
                theme.Colors["lt1"] = "#FFFFFF";
                var scheme = new Dictionary<int, string>
                {
                    [100] = "#008CD8",
                    [101] = "#008CD8",
                    [102] = "#008CD8",
                    [103] = "#008CD8",
                    [200] = "#008CD8",
                    [202] = "#0078B9",
                    [203] = "#37BAE8"
                };
                theme.VariationColorSchemes.Add(scheme);
                theme.FillStyles.Add(new VsdxThemeColorSpec { SchemeColor = "phClr" });
                doc.Themes.Add(theme);
                doc.DefaultTheme = theme;

                var page = new VsdxPage { Id = "0", Name = "P1", WidthInches = 10, HeightInches = 8 };
                var sh = new VsdxShape { Id = "1" };
                sh.Cells["FillForegnd"] = new VsdxCell { Name = "FillForegnd", Value = "Themed" };
                sh.Cells["QuickStyleFillColor"] = new VsdxCell { Name = "QuickStyleFillColor", Value = "202" };
                sh.Cells["QuickStyleFillMatrix"] = new VsdxCell { Name = "QuickStyleFillMatrix", Value = "1" };
                Color resolved = VsdxStyleResolver.ResolveColor(doc, page, sh, null, "FillForegnd", Colors.White);
                TestAssert.Equal(Color.FromRgb(0x00, 0x78, 0xB9), resolved, "QuickStyleFillColor=202 must resolve to raw varColor3 (#0078B9)");
            }

            // 4. QuickStyleVariation = 3 unfilled shape resolves Font color to non-white
            {
                var doc = new VsdxDocument();
                var theme = new VsdxTheme();
                theme.Colors["dk1"] = "#000000";
                theme.Colors["lt1"] = "#FFFFFF";
                theme.Colors["accent1"] = "#5B9BD5";
                theme.VariationColorSchemes.Add(new Dictionary<int, string> { [100] = "#5B9BD5" });
                theme.FontStyles.Add(new VsdxThemeColorSpec { SchemeColor = "phClr" });
                theme.FontStyles.Add(new VsdxThemeColorSpec { SchemeColor = "lt1" });
                theme.VariationStyles.Add(new List<VsdxVariationStyle> { new VsdxVariationStyle { FillIdx = 1, LineIdx = 1, FontIdx = 2 } });
                doc.Themes.Add(theme);
                doc.DefaultTheme = theme;

                var page = new VsdxPage { Id = "0", Name = "P1", WidthInches = 10, HeightInches = 8 };
                var sh = new VsdxShape { Id = "1" };
                sh.Cells["FillPattern"] = new VsdxCell { Name = "FillPattern", Value = "0" };
                sh.Cells["QuickStyleVariation"] = new VsdxCell { Name = "QuickStyleVariation", Value = "3" };
                sh.Cells["QuickStyleFontColor"] = new VsdxCell { Name = "QuickStyleFontColor", Value = "100" };
                sh.Cells["QuickStyleFontMatrix"] = new VsdxCell { Name = "QuickStyleFontMatrix", Value = "100" };
                Color fc = VsdxStyleResolver.GetCharColor(doc, page, sh, null, 0);
                TestAssert.Equal(Color.FromRgb(0x5B, 0x9B, 0xD5), fc, "Unfilled QuickStyleVariation=3 shape must not render invisible white text");
            }

            // 5. DrawingScaleFactor = 12 scales line weight and font size by 12x
            {
                var doc = new VsdxDocument();
                var page = new VsdxPage { Id = "0", Name = "P1", WidthInches = 132, HeightInches = 102, DrawingScaleFactor = 12.0 };
                var sh = new VsdxShape { Id = "1", HasTextElement = true };
                sh.Cells["PinX"] = new VsdxCell { Name = "PinX", Value = "20" };
                sh.Cells["PinY"] = new VsdxCell { Name = "PinY", Value = "20" };
                sh.Cells["Width"] = new VsdxCell { Name = "Width", Value = "20" };
                sh.Cells["Height"] = new VsdxCell { Name = "Height", Value = "10" };
                sh.Cells["LineWeight"] = new VsdxCell { Name = "LineWeight", Value = "0.01" };
                sh.CharRows[0] = new Dictionary<string, VsdxCell>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Size"] = new VsdxCell { Name = "Size", Value = "0.1" }
                };
                sh.TextPieces.Add(new VsdxTextPiece { CharIndex = 0, ParaIndex = 0, Text = "Scaled" });
                Pen scaledPen = VsdxBrushFactory.CreateLinePen(doc, page, sh, null, out _, out double weightIn);
                TestAssert.NotNull(scaledPen, "Expected scaled line pen");
                TestAssert.EqualApprox(0.12, weightIn, 1e-5, "LineWeight must be multiplied by DrawingScaleFactor");
                TestAssert.EqualApprox(0.12 * 96.0, scaledPen.Thickness, 1e-3, "Pen thickness must be scaled by DrawingScaleFactor");

                var layout = VsdxTextRenderer.PrepareTextLayout(doc, page, sh, null, sh.TextPieces, 20, 10, 1, 1, false, false, 1.0, false);
                TestAssert.NotNull(layout, "Expected prepared scaled text layout");
                TestAssert.True(layout.Built[0].Ft.Height > 100.0, $"Expected scaled font height > 100 DIP, got {layout.Built[0].Ft.Height:F2}");
            }

            // 6. Modern 90-degree linear gradient uses top-to-bottom (StartPoint.Y > EndPoint.Y in Y-up)
            {
                var doc = new VsdxDocument();
                var page = new VsdxPage { Id = "0", Name = "P1", WidthInches = 10, HeightInches = 8 };
                var sh = new VsdxShape { Id = "1" };
                sh.Cells["FillPattern"] = new VsdxCell { Name = "FillPattern", Value = "1" };
                sh.Cells["FillGradientEnabled"] = new VsdxCell { Name = "FillGradientEnabled", Value = "1" };
                sh.Cells["FillGradientDir"] = new VsdxCell { Name = "FillGradientDir", Value = "0" };
                sh.Cells["FillGradientAngle"] = new VsdxCell { Name = "FillGradientAngle", Value = (Math.PI * 0.5).ToString(System.Globalization.CultureInfo.InvariantCulture) };
                sh.FillGradientStops[0] = new VsdxGradientStop
                {
                    Index = 0,
                    Color = new VsdxCell { Name = "GradientStopColor", Value = "#FF0000" },
                    Position = new VsdxCell { Name = "GradientStopPosition", Value = "0" }
                };
                sh.FillGradientStops[1] = new VsdxGradientStop
                {
                    Index = 1,
                    Color = new VsdxCell { Name = "GradientStopColor", Value = "#0000FF" },
                    Position = new VsdxCell { Name = "GradientStopPosition", Value = "1" }
                };
                var brush = VsdxBrushFactory.CreateFillBrush(doc, page, sh, null, 2.0, 1.5) as LinearGradientBrush;
                TestAssert.NotNull(brush, "Expected LinearGradientBrush for modern FillGradient");
                TestAssert.True(brush.StartPoint.Y > brush.EndPoint.Y, $"Expected 90deg VSDX gradient StartPoint.Y > EndPoint.Y in Y-up space (got {brush.StartPoint} -> {brush.EndPoint})");
            }

            // 7. Trailing \r\r\n text produces 1 paragraph without a stray trailing empty paragraph
            {
                var doc = new VsdxDocument();
                var page = new VsdxPage { Id = "0", Name = "P1", WidthInches = 10, HeightInches = 8 };
                var sh = new VsdxShape { Id = "1", HasTextElement = true };
                sh.Cells["TextBkgnd"] = new VsdxCell { Name = "TextBkgnd", Value = "#9DBB61" };
                sh.TextPieces.Add(new VsdxTextPiece
                {
                    CharIndex = 0,
                    ParaIndex = 0,
                    Text = VsdxParser.NormalizeLineSeparators("Hello\r\r\n")
                });
                var layout = VsdxTextRenderer.PrepareTextLayout(doc, page, sh, null, sh.TextPieces, 4, 1, 1, 1, false, false, 1.0, includeBackground: true);
                TestAssert.NotNull(layout, "Expected layout for text with trailing \\r\\r\\n");
                TestAssert.Equal(1, layout.Built.Count, "Trailing \\r\\r\\n must not produce empty trailing paragraphs");
            }

            // 8. Master <fld IX="0">Abc</fld> overridden by instance FieldValues[0] = "10.0.1.5"
            {
                var doc = new VsdxDocument();
                var page = new VsdxPage { Id = "0", Name = "P1", WidthInches = 10, HeightInches = 8 };
                var masterSh = new VsdxShape { Id = "6", HasTextElement = true };
                masterSh.TextPieces.Add(new VsdxTextPiece { CharIndex = 0, ParaIndex = 0, FieldIndex = 0, Text = "Abc" });
                var instanceSh = new VsdxShape { Id = "304" };
                instanceSh.FieldValues[0] = "10.0.1.5";
                var layout = VsdxTextRenderer.PrepareTextLayout(doc, page, instanceSh, masterSh, masterSh.TextPieces, 4, 1, 1, 1, false, false, 1.0, includeBackground: false);
                TestAssert.NotNull(layout, "Expected layout for overridden field text");
                TestAssert.Equal("10.0.1.5", layout.Built[0].Ft.Text, "Instance FieldValues[0] must override master <fld> placeholder text");
            }
        }

        public static void VerifyAll50VsdxSamplesParseAndRender()
        {
            string repoRoot = RepoLocator.FindRepoRoot();
            string samplesDir = Path.Combine(repoRoot, "reference", "vsdx_samples");
            TestAssert.True(Directory.Exists(samplesDir), $"Missing vsdx_samples directory: {samplesDir}");

            string[] files = Directory.GetFiles(samplesDir, "*.vsdx", SearchOption.TopDirectoryOnly)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            TestAssert.Equal(50, files.Length, "Expected 50 .vsdx sample files in reference\\vsdx_samples.");

            int pagesRendered = 0;
            foreach (string file in files)
            {
                using (DiagramViewDocument doc = DiagramViewerDispatcher.Load(file, pixelsPerDip: 1.0))
                {
                    TestAssert.NotNull(doc, $"Null document for {file}");
                    TestAssert.True(doc.Pages.Count >= 1, $"Expected >= 1 page in {file}");
                    DrawingGroup dg = doc.Pages[0].GetOrRenderDrawing();
                    TestAssert.NotNull(dg, $"Null DrawingGroup for {file}");
                    TestAssert.True(dg.IsFrozen, $"DrawingGroup must be frozen for {file}");
                    pagesRendered++;
                }
            }

            RenderResourceCache.ClearDocumentCaches();
            Console.WriteLine($"      [Corpus] VSDX Samples: {files.Length} files, {pagesRendered} first pages rendered cleanly.");
        }

        public static void VerifyLazyPerPageLoadingSkipsUnvisitedPagesAndMasters()
        {
            using (var tempDir = new TempTestDirectory())
            {
                string lazyVsdx = tempDir.GetFilePath("lazy_pages.vsdx");
                SyntheticPackageBuilder.WriteZipPackage(
                    lazyVsdx,
                    new Dictionary<string, string>
                    {
                        ["[Content_Types].xml"] =
                            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>",
                        ["_rels/.rels"] =
                            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                            "<Relationship Id=\"rId1\" Type=\"http://schemas.microsoft.com/visio/2010/relationships/document\" Target=\"visio/document.xml\"/>" +
                            "</Relationships>",
                        ["visio/document.xml"] =
                            "<VisioDocument xmlns=\"http://schemas.microsoft.com/office/visio/2012/main\"/>",
                        ["visio/_rels/document.xml.rels"] =
                            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                            "<Relationship Id=\"rId1\" Type=\"http://schemas.microsoft.com/visio/2010/relationships/pages\" Target=\"pages/pages.xml\"/>" +
                            "<Relationship Id=\"rId2\" Type=\"http://schemas.microsoft.com/visio/2010/relationships/masters\" Target=\"masters/masters.xml\"/>" +
                            "</Relationships>",
                        ["visio/pages/pages.xml"] =
                            "<Pages xmlns=\"http://schemas.microsoft.com/office/visio/2012/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
                            "<Page ID=\"0\" Name=\"GoodPage\" BackPage=\"2\">" +
                            "<PageSheet><Cell N=\"PageWidth\" V=\"10\"/><Cell N=\"PageHeight\" V=\"8\"/></PageSheet>" +
                            "<Rel r:id=\"rId1\"/></Page>" +
                            "<Page ID=\"1\" Name=\"CorruptUnvisitedPage\">" +
                            "<PageSheet><Cell N=\"PageWidth\" V=\"10\"/><Cell N=\"PageHeight\" V=\"8\"/></PageSheet>" +
                            "<Rel r:id=\"rId2\"/></Page>" +
                            "<Page ID=\"2\" Name=\"BgPage\" Background=\"1\">" +
                            "<PageSheet><Cell N=\"PageWidth\" V=\"10\"/><Cell N=\"PageHeight\" V=\"8\"/></PageSheet>" +
                            "<Rel r:id=\"rId3\"/></Page>" +
                            "</Pages>",
                        ["visio/pages/_rels/pages.xml.rels"] =
                            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                            "<Relationship Id=\"rId1\" Type=\"http://schemas.microsoft.com/visio/2010/relationships/page\" Target=\"page1.xml\"/>" +
                            "<Relationship Id=\"rId2\" Type=\"http://schemas.microsoft.com/visio/2010/relationships/page\" Target=\"page2.xml\"/>" +
                            "<Relationship Id=\"rId3\" Type=\"http://schemas.microsoft.com/visio/2010/relationships/page\" Target=\"page3.xml\"/>" +
                            "</Relationships>",
                        ["visio/pages/page1.xml"] =
                            "<PageContents xmlns=\"http://schemas.microsoft.com/office/visio/2012/main\"><Shapes>" +
                            "<Shape ID=\"1\" Type=\"Shape\" Master=\"10\">" +
                            "<Cell N=\"PinX\" V=\"5\"/><Cell N=\"PinY\" V=\"4\"/><Cell N=\"Width\" V=\"2\"/><Cell N=\"Height\" V=\"1\"/>" +
                            "</Shape></Shapes></PageContents>",
                        // Unvisited tab 2 is intentionally malformed XML to prove it is never parsed while viewing tab 1
                        ["visio/pages/page2.xml"] = "<PageContents><BROKEN_XML",
                        // Background page linked by tab 1
                        ["visio/pages/page3.xml"] =
                            "<PageContents xmlns=\"http://schemas.microsoft.com/office/visio/2012/main\"><Shapes>" +
                            "<Shape ID=\"3\" Type=\"Shape\">" +
                            "<Cell N=\"PinX\" V=\"5\"/><Cell N=\"PinY\" V=\"4\"/><Cell N=\"Width\" V=\"10\"/><Cell N=\"Height\" V=\"8\"/>" +
                            "<Cell N=\"FillForegnd\" V=\"#E0F0FF\"/>" +
                            "<Section N=\"Geometry\" IX=\"0\"><Row T=\"MoveTo\" IX=\"1\"><Cell N=\"X\" V=\"0\"/><Cell N=\"Y\" V=\"0\"/></Row>" +
                            "<Row T=\"LineTo\" IX=\"2\"><Cell N=\"X\" V=\"10\"/><Cell N=\"Y\" V=\"0\"/></Row>" +
                            "<Row T=\"LineTo\" IX=\"3\"><Cell N=\"X\" V=\"10\"/><Cell N=\"Y\" V=\"8\"/></Row>" +
                            "<Row T=\"LineTo\" IX=\"4\"><Cell N=\"X\" V=\"0\"/><Cell N=\"Y\" V=\"8\"/></Row>" +
                            "<Row T=\"LineTo\" IX=\"5\"><Cell N=\"X\" V=\"0\"/><Cell N=\"Y\" V=\"0\"/></Row></Section>" +
                            "</Shape></Shapes></PageContents>",
                        ["visio/masters/masters.xml"] =
                            "<Masters xmlns=\"http://schemas.microsoft.com/office/visio/2012/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
                            "<Master ID=\"10\" Name=\"RectMaster\"><Rel r:id=\"rId1\"/></Master>" +
                            "<Master ID=\"20\" Name=\"CorruptUnusedMaster\"><Rel r:id=\"rId2\"/></Master>" +
                            "</Masters>",
                        ["visio/masters/_rels/masters.xml.rels"] =
                            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                            "<Relationship Id=\"rId1\" Type=\"http://schemas.microsoft.com/visio/2010/relationships/master\" Target=\"master1.xml\"/>" +
                            "<Relationship Id=\"rId2\" Type=\"http://schemas.microsoft.com/visio/2010/relationships/master\" Target=\"master2.xml\"/>" +
                            "</Relationships>",
                        ["visio/masters/master1.xml"] =
                            "<MasterContents xmlns=\"http://schemas.microsoft.com/office/visio/2012/main\"><Shapes>" +
                            "<Shape ID=\"1\" Type=\"Shape\">" +
                            "<Cell N=\"Width\" V=\"2\"/><Cell N=\"Height\" V=\"1\"/>" +
                            "<Cell N=\"FillForegnd\" V=\"#336699\"/>" +
                            "<Section N=\"Geometry\" IX=\"0\"><Row T=\"MoveTo\" IX=\"1\"><Cell N=\"X\" V=\"0\"/><Cell N=\"Y\" V=\"0\"/></Row>" +
                            "<Row T=\"LineTo\" IX=\"2\"><Cell N=\"X\" V=\"2\"/><Cell N=\"Y\" V=\"0\"/></Row>" +
                            "<Row T=\"LineTo\" IX=\"3\"><Cell N=\"X\" V=\"2\"/><Cell N=\"Y\" V=\"1\"/></Row>" +
                            "<Row T=\"LineTo\" IX=\"4\"><Cell N=\"X\" V=\"0\"/><Cell N=\"Y\" V=\"1\"/></Row>" +
                            "<Row T=\"LineTo\" IX=\"5\"><Cell N=\"X\" V=\"0\"/><Cell N=\"Y\" V=\"0\"/></Row></Section>" +
                            "</Shape></Shapes></MasterContents>",
                        ["visio/masters/master2.xml"] = "<MasterContents><UNCLOSED"
                    });

                using (DiagramViewDocument doc = DiagramViewerDispatcher.Load(lazyVsdx, pixelsPerDip: 1.0))
                {
                    TestAssert.Equal(2, doc.Pages.Count, "Expected 2 foreground display pages (background page excluded).");
                    TestAssert.False(doc.Pages[0].IsCached, "Page 0 must not be rendered on Load.");
                    TestAssert.False(doc.Pages[1].IsCached, "Page 1 must not be rendered on Load.");

                    DrawingGroup page0 = doc.Pages[0].GetOrRenderDrawing();
                    TestAssert.NotNull(page0, "Page 0 must render cleanly even when unvisited page 1 and master 20 are corrupt.");
                    TestAssert.True(page0.IsFrozen, "Rendered page 0 DrawingGroup must be frozen.");
                    TestAssert.NotNull(FindFirstGeometryDrawing(page0), "Page 0 must include rendered master/background geometry.");
                    TestAssert.True(doc.Pages[0].IsCached, "Page 0 must be cached after rendering.");
                    TestAssert.True(doc.Pages[0].RetainRenderDelegate, "Lazy VSDX page must set RetainRenderDelegate=true.");
                    TestAssert.NotNull(doc.Pages[0].Render, "Lazy VSDX page must retain Render delegate after rendering.");
                    TestAssert.False(doc.Pages[1].IsCached, "Page 1 must remain unparsed/uncached after rendering page 0.");

                    doc.Pages[0].ClearCachedDrawing();
                    TestAssert.False(doc.Pages[0].IsCached, "ClearCachedDrawing must evict cached DrawingGroup on page 0.");
                    DrawingGroup page0Rerendered = doc.Pages[0].GetOrRenderDrawing();
                    TestAssert.NotNull(page0Rerendered, "Evicted lazy VSDX page 0 must re-render cleanly.");
                    TestAssert.True(page0Rerendered.IsFrozen, "Re-rendered page 0 DrawingGroup must be frozen.");
                    TestAssert.True(doc.Pages[0].IsCached, "Re-rendered page 0 must be cached again.");

                    bool threwOnCorruptPage = false;
                    try
                    {
                        _ = doc.Pages[1].GetOrRenderDrawing();
                    }
                    catch (InvalidDataException)
                    {
                        threwOnCorruptPage = true;
                    }
                    TestAssert.True(threwOnCorruptPage, "Opening corrupt page 1 on demand must parse it and throw InvalidDataException.");
                }
            }
        }

        public static void VerifyVsdxVViewerParityImprovements()
        {
            string repoRoot = RepoLocator.FindRepoRoot();
            string samplesDir = Path.Combine(repoRoot, "reference", "vsdx_samples");

            // 1. NURBSTo single-span & multi-span cubic curve evaluation (no straight-line collapse)
            {
                var g = new VsdxGeometrySection { Index = 0, NoFill = true, NoLine = false };
                var m = new VsdxGeometryRow { Index = 1, Type = "MoveTo" };
                m.Cells["X"] = new VsdxCell { Name = "X", Value = "0" };
                m.Cells["Y"] = new VsdxCell { Name = "Y", Value = "0" };
                var n = new VsdxGeometryRow { Index = 2, Type = "NURBSTo" };
                n.Cells["X"] = new VsdxCell { Name = "X", Value = "1" };
                n.Cells["Y"] = new VsdxCell { Name = "Y", Value = "0" };
                n.Cells["A"] = new VsdxCell { Name = "A", Value = "0" };
                n.Cells["B"] = new VsdxCell { Name = "B", Value = "1" };
                n.Cells["C"] = new VsdxCell { Name = "C", Value = "0" };
                n.Cells["D"] = new VsdxCell { Name = "D", Value = "1" };
                n.Cells["E"] = new VsdxCell { Name = "E", Value = "NURBS(1, 3, 0, 0, 0.25,1,0,1, 0.75,1,0,1)" };
                g.Rows[1] = m;
                g.Rows[2] = n;

                BuiltVisioGeometry built = VsdxGeometryBuilder.BuildGeometry(g, 1, 1, 1, 1, isFilled: false, rounding: 0, needsDashedStroke: false);
                TestAssert.NotNull(built.Geometry, "Expected built NURBSTo geometry");
                var probe = new Pen(Brushes.Black, 10.0);
                probe.Freeze();
                TestAssert.True(
                    built.Geometry.StrokeContains(probe, new Point(48.0, 72.0)),
                    "Single-span cubic NURBSTo must curve near midpoint (0.5, 0.75) in inches instead of collapsing to a straight line.");
                TestAssert.False(
                    built.Geometry.StrokeContains(probe, new Point(48.0, 0.0)),
                    "Single-span cubic NURBSTo must NOT collapse onto the chord y=0.");
            }

            // 2. DisplayLevel = -32768 normalized to 0 renders ABOVE -25000 containers (24_arch Azure box)
            {
                string bookingPath = Path.Combine(samplesDir, "24_arch_ms_d365_booking_integration.vsdx");
                VsdxDocument doc = VsdxParser.Load(bookingPath);
                var page = doc.Pages[0];
                DrawingGroup dg = VsdxWpfRenderer.RenderPage(doc, page, 1.0);
                // Sample center of Azure box (ID=43: PinX=5.98, PinY=7.22, W=2.48, H=1.03) => yDown = H - 7.22
                var azure = page.Shapes.FirstOrDefault(s => s.Id == "43");
                TestAssert.NotNull(azure, "Expected shape ID 43 (Azure) in 24_arch.");
                double wDip = page.WidthInches * 96.0;
                double hDip = page.HeightInches * 96.0;
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                    dc.DrawDrawing(dg);
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    Math.Max(1, (int)Math.Ceiling(wDip)),
                    Math.Max(1, (int)Math.Ceiling(hDip)),
                    96, 96, PixelFormats.Pbgra32);
                rtb.Render(visual);
                int sx = (int)Math.Round(5.98 * 96.0);
                int sy = (int)Math.Round((page.HeightInches - 7.45) * 96.0);
                byte[] px = new byte[4];
                rtb.CopyPixels(new Int32Rect(sx, sy, 1, 1), px, 4, 0);
                // Azure green fill is #E2EFD9 (G=239 > R=226 and G > B=217)
                TestAssert.True(px[1] > px[2] && px[1] > px[0], $"Expected greenish Azure box pixel visible above white container, got RGB({px[2]},{px[1]},{px[0]}).");
            }

            // 3. Linear scRGB tint/shade, theme FontStyleFlags bold, and effectStyleLst shadows
            {
                string flowPath = Path.Combine(samplesDir, "45_flowchart_groupdocs_flowchart.vsdx");
                VsdxDocument doc = VsdxParser.Load(flowPath);
                var theme = doc.Themes[0];
                TestAssert.True(theme.EffectShadows.Count >= 4, "Expected effectStyleLst shadows parsed in 45_flowchart.");
                TestAssert.NotNull(theme.EffectShadows[3], "Expected outerShdw in effectStyle[4].");
                TestAssert.True(theme.FontStyles.Any(fs => fs?.FontStyleFlags == 17), "Expected fontProps style=17 parsed.");

                var sh = new VsdxShape { Id = "1" };
                sh.Cells["QuickStyleFontMatrix"] = new VsdxCell { Name = "QuickStyleFontMatrix", Value = "4" };
                int styleFlags = VsdxStyleResolver.GetCharStyleFlags(doc, doc.Pages[0], sh, null, 0);
                TestAssert.True(VsdxStyleResolver.IsBoldStyle(styleFlags), "Theme fontProps style=17 must resolve as bold.");

                var fillSpec = new VsdxThemeColorSpec { SchemeColor = "phClr", Tint = 0.30 };
                TestAssert.True(
                    VsdxStyleResolver.TryResolveThemeColorSpec(fillSpec, true, Color.FromRgb(0x37, 0xBA, 0xE8), theme.Colors, out Color tinted),
                    "Expected tinted color resolution.");
                // Linear scRGB tint(0.3) of #37BAE8 should be brighter than sRGB naive interpolation
                TestAssert.True(tinted.R > 195 && tinted.G > 230, $"Expected bright scRGB tinted color, got {tinted}.");
            }

            // 4. FillPattern 2..24 distinct hatch brushes & ScRgb gradient interpolation
            {
                var b2 = VsdxBrushFactory.CreateVisioHatchBrush(2, Colors.Black, Colors.White);
                var b3 = VsdxBrushFactory.CreateVisioHatchBrush(3, Colors.Black, Colors.White);
                var b8 = VsdxBrushFactory.CreateVisioHatchBrush(8, Colors.Black, Colors.White);
                TestAssert.True(!ReferenceEquals(b2, b3) && !ReferenceEquals(b2, b8), "FillPattern 2, 3, and 8 must produce distinct cached hatch brushes.");

                var doc = new VsdxDocument();
                var page = new VsdxPage { Id = "0", WidthInches = 4, HeightInches = 2 };
                var sh = new VsdxShape { Id = "1" };
                sh.Cells["FillPattern"] = new VsdxCell { Name = "FillPattern", Value = "1" };
                sh.Cells["FillGradientEnabled"] = new VsdxCell { Name = "FillGradientEnabled", Value = "1" };
                sh.FillGradientStops[0] = new VsdxGradientStop
                {
                    Index = 0,
                    Color = new VsdxCell { Value = "#FF0000" },
                    Position = new VsdxCell { Value = "0" }
                };
                sh.FillGradientStops[1] = new VsdxGradientStop
                {
                    Index = 1,
                    Color = new VsdxCell { Value = "#0000FF" },
                    Position = new VsdxCell { Value = "1" }
                };
                var brush = VsdxBrushFactory.CreateFillBrush(doc, page, sh, null, 2, 1) as GradientBrush;
                TestAssert.NotNull(brush, "Expected GradientBrush.");
                TestAssert.Equal(ColorInterpolationMode.ScRgbLinearInterpolation, brush.ColorInterpolationMode, "VSDX gradients must use ScRgbLinearInterpolation.");
            }

            // 5. VSDX dash scaling & arrowhead stroke trimming
            {
                double[] baseDash = { 6.0, 3.0 };
                double[] thinDash = VsdxBrushFactory.ScaleDashesForVisioStroke(baseDash, 0.5, 1.0);
                double[] thickDash = VsdxBrushFactory.ScaleDashesForVisioStroke(baseDash, 96.0, 1.0);
                TestAssert.True(thinDash[0] > baseDash[0], "Thin VSDX strokes must lengthen dash segments.");
                TestAssert.EqualApprox(baseDash[0], thickDash[0], 1e-6, "Thick VSDX strokes must not shrink dashes into chunked slabs.");
                TestAssert.True(VsdxArrowRenderer.GetStrokeTrimDistanceInches(4, 2, 0.02, 1.0) > 0.03, "Filled triangle arrowhead must trim stroke end.");
                TestAssert.EqualApprox(0.0, VsdxArrowRenderer.GetStrokeTrimDistanceInches(2, 2, 0.02, 1.0), 1e-6, "Open chevron arrowhead must not trim stroke end.");

                // 5b. Data Lake cylinder (25_arch Shape 30 -> child 33 overriding master 109 shape 8 with F="Inh" NURBSTo)
                //     must keep smooth NURBS curves instead of collapsing to a diamond/hexagon when Formula == "Inh"
                string exportsPath = Path.Combine(samplesDir, "25_arch_ms_d365_scheduled_data_exports.vsdx");
                VsdxDocument exportsDoc = VsdxParser.Load(exportsPath);
                var dataLake = exportsDoc.Pages.First(p => !p.IsBackground).Shapes.First(s => s.Id == "30");
                var dlChild = dataLake.Children.First(c => c.Id == "33");
                var dlMaster = exportsDoc.Masters["109"].ShapesById["8"];
                var geom1 = dlChild.Geometries[1];
                BuiltVisioGeometry builtDl = VsdxGeometryBuilder.BuildGeometry(geom1, 0.466, 0.602, 1.75, 1.75, isFilled: true, rounding: 0, needsDashedStroke: false);
                var pgDl = PathGeometry.CreateFromGeometry(builtDl.Geometry);
                TestAssert.True(pgDl.ToString().Length > 500, $"Expected smooth multi-sample NURBS path for Data Lake top oval (F='Inh'), got len={pgDl.ToString().Length}.");
                TestAssert.NotNull(dlMaster, "Expected master shape 8 for Data Lake.");
            }

            // 6. Bullet hanging indent (27_process)
            {
                string procPath = Path.Combine(samplesDir, "27_process_ms_d365_order_to_cash_flow.vsdx");
                VsdxDocument procDoc = VsdxParser.Load(procPath);
                var bulletShape = procDoc.Pages[0].Shapes.FirstOrDefault(s =>
                    s.HasTextElement && s.ParaRows.Values.Any(pr => pr.TryGetValue("Bullet", out var bc) && bc.Value == "1"));
                TestAssert.NotNull(bulletShape, "Expected bulleted shape in 27_process.");
                var layout = VsdxTextRenderer.PrepareTextLayout(
                    procDoc, procDoc.Pages[0], bulletShape, null, bulletShape.TextPieces,
                    2.0, 2.0, 1.0, 1.0, false, false, 1.0, includeBackground: false);
                TestAssert.NotNull(layout, "Expected bulleted text layout.");
                var bulletItem = layout.Built.FirstOrDefault(b => b.BulletFt != null);
                TestAssert.True(bulletItem.BulletFt != null, "Bulleted paragraph must emit separate BulletFt for hanging indent.");
                TestAssert.True(bulletItem.IndLeft > bulletItem.BulletX, "Wrapped bullet body IndLeft must sit to the right of BulletX.");
            }

            // 7. OLE embedded object preview extraction (38_media_aspose_ole_objects.vsdx)
            {
                string olePath = Path.Combine(samplesDir, "38_media_aspose_ole_objects.vsdx");
                VsdxDocument oleDoc = VsdxParser.Load(olePath);
                TestAssert.True(oleDoc.Pages[0].MediaByRelId.Count >= 1, "Expected OLE preview image extracted into page.MediaByRelId.");
                DrawingGroup dg = VsdxWpfRenderer.RenderPage(oleDoc, oleDoc.Pages[0], 1.0);
                TestAssert.True(HasAnyImageDrawing(dg), "Expected ImageDrawing rendered for OLE object preview in 38_media.");
            }

            // 8. Connector line jumps for crossing orthogonal connectors
            {
                var doc = new VsdxDocument();
                var page = new VsdxPage { Id = "0", WidthInches = 10, HeightInches = 8, PageLineJumpCode = 1, PageLineJumpStyle = 0 };
                var hConn = MakeStraightConnector("1", 1, 4, 7, 4);
                var vConn = MakeStraightConnector("2", 4, 1, 4, 7);
                page.Shapes.Add(hConn);
                page.Shapes.Add(vConn);
                doc.Pages.Add(page);

                DrawingGroup dg = VsdxWpfRenderer.RenderPage(doc, page, 1.0);
                bool hasArc = HasArcSegment(dg);
                TestAssert.True(hasArc, "Crossing orthogonal VSDX connectors must emit a line jump arc segment.");
            }
        }

        private static VsdxShape MakeStraightConnector(string id, double x1, double y1, double x2, double y2)
        {
            double w = x2 - x1;
            double h = y2 - y1;
            var s = new VsdxShape { Id = id, Type = "Shape" };
            s.Cells["PinX"] = new VsdxCell { Name = "PinX", Value = ((x1 + x2) * 0.5).ToString(System.Globalization.CultureInfo.InvariantCulture) };
            s.Cells["PinY"] = new VsdxCell { Name = "PinY", Value = ((y1 + y2) * 0.5).ToString(System.Globalization.CultureInfo.InvariantCulture) };
            s.Cells["Width"] = new VsdxCell { Name = "Width", Value = w.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            s.Cells["Height"] = new VsdxCell { Name = "Height", Value = h.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            s.Cells["LocPinX"] = new VsdxCell { Name = "LocPinX", Value = (w * 0.5).ToString(System.Globalization.CultureInfo.InvariantCulture) };
            s.Cells["LocPinY"] = new VsdxCell { Name = "LocPinY", Value = (h * 0.5).ToString(System.Globalization.CultureInfo.InvariantCulture) };
            s.Cells["BeginX"] = new VsdxCell { Name = "BeginX", Value = x1.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            s.Cells["BeginY"] = new VsdxCell { Name = "BeginY", Value = y1.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            s.Cells["EndX"] = new VsdxCell { Name = "EndX", Value = x2.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            s.Cells["EndY"] = new VsdxCell { Name = "EndY", Value = y2.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            var g = new VsdxGeometrySection { Index = 0, NoFill = true, NoLine = false };
            var r1 = new VsdxGeometryRow { Index = 1, Type = "MoveTo" };
            r1.Cells["X"] = new VsdxCell { Name = "X", Value = "0" };
            r1.Cells["Y"] = new VsdxCell { Name = "Y", Value = "0" };
            var r2 = new VsdxGeometryRow { Index = 2, Type = "LineTo" };
            r2.Cells["X"] = new VsdxCell { Name = "X", Value = w.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            r2.Cells["Y"] = new VsdxCell { Name = "Y", Value = h.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            g.Rows[1] = r1;
            g.Rows[2] = r2;
            s.Geometries[0] = g;
            return s;
        }

        private static bool HasAnyImageDrawing(Drawing d)
        {
            if (d is ImageDrawing) return true;
            if (d is DrawingGroup dg)
            {
                foreach (var child in dg.Children)
                {
                    if (HasAnyImageDrawing(child)) return true;
                }
            }
            return false;
        }

        private static bool HasArcSegment(Drawing d)
        {
            if (d is GeometryDrawing gd && gd.Geometry != null)
            {
                var path = gd.Geometry.GetOutlinedPathGeometry();
                foreach (var fig in path.Figures)
                {
                    foreach (var seg in fig.Segments)
                    {
                        if (seg is ArcSegment) return true;
                    }
                }
                var rawPath = PathGeometry.CreateFromGeometry(gd.Geometry);
                foreach (var fig in rawPath.Figures)
                {
                    foreach (var seg in fig.Segments)
                    {
                        if (seg is ArcSegment || seg is PolyBezierSegment || seg is BezierSegment)
                            return true;
                    }
                }
            }
            if (d is DrawingGroup dg)
            {
                foreach (var child in dg.Children)
                {
                    if (HasArcSegment(child)) return true;
                }
            }
            return false;
        }

        private static GeometryDrawing FindFirstGeometryDrawing(Drawing d)
        {
            if (d is GeometryDrawing gd) return gd;
            if (d is DrawingGroup dg)
            {
                foreach (var child in dg.Children)
                {
                    var found = FindFirstGeometryDrawing(child);
                    if (found != null) return found;
                }
            }
            return null;
        }

        private static bool HasNonZeroRotation(Drawing d)
        {
            if (d is DrawingGroup dg)
            {
                if (dg.Transform is MatrixTransform mt)
                {
                    var m = mt.Matrix;
                    if (Math.Abs(m.M12) > 1e-4 || Math.Abs(m.M21) > 1e-4)
                        return true;
                }
                foreach (var child in dg.Children)
                {
                    if (HasNonZeroRotation(child))
                        return true;
                }
            }
            return false;
        }
    }
}
