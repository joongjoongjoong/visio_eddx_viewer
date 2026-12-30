using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using EddxViewer.Export;
using EddxViewer.Models;
using EddxViewer.Parsing;
using EddxViewer.Rendering;
using EddxViewer.Shared;
using EddxViewer.UI;
using EddxViewer.Viewers;
using EddxViewer.Viewers.Vsdx;

namespace EddxViewer.Tests
{
    internal static class ArchitectureAndSharedTests
    {
        private static readonly double[] TestDashPattern = { 4.0, 2.0 };

        public static void VerifyDiagramViewPageFreezesAndUnpinsClosureMemory()
        {
            DiagramViewPage page = new DiagramViewPage
            {
                Index = 0,
                Name = "MemoryTestPage",
                Width = 800,
                Height = 600
            };

            WeakReference closurePayloadWeakRef = RenderPageAndVerifyClosureCleared(page);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            TestAssert.False(closurePayloadWeakRef.IsAlive, "Heavy object captured by DiagramViewPage.Render closure should be GC-collected after render.");

            TestAssert.True(
                typeof(IDisposable).IsAssignableFrom(typeof(DiagramViewDocument)),
                "ARCH-06: DiagramViewDocument must implement IDisposable.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference RenderPageAndVerifyClosureCleared(DiagramViewPage page)
        {
            WeakReference closurePayloadWeakRef = AttachHeavyRenderClosure(page);
            TestAssert.False(page.IsCached, "Page must not be cached prior to GetOrRenderDrawing().");
            TestAssert.NotNull(page.Render, "Page.Render delegate must be non-null prior to first render.");

            DrawingGroup first = page.GetOrRenderDrawing();
            TestAssert.NotNull(first, "GetOrRenderDrawing() returned null.");
            TestAssert.True(first.IsFrozen, "GetOrRenderDrawing() must freeze the DrawingGroup.");
            TestAssert.True(page.IsCached, "IsCached must be true after GetOrRenderDrawing().");
            TestAssert.Null(page.Render, "ARCH-06: DiagramViewPage.GetOrRenderDrawing() must clear page.Render = null to unpin model closures.");

            DrawingGroup second = page.GetOrRenderDrawing();
            TestAssert.Same(first, second, "Subsequent GetOrRenderDrawing() calls must return the cached DrawingGroup instance.");

            return closurePayloadWeakRef;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference AttachHeavyRenderClosure(DiagramViewPage page)
        {
            byte[] simulatedHeavyMediaBuffer = new byte[256 * 1024];
            simulatedHeavyMediaBuffer[0] = 42;

            page.Render = () =>
            {
                DrawingGroup dg = new DrawingGroup();
                using (DrawingContext dc = dg.Open())
                {
                    double size = simulatedHeavyMediaBuffer[0];
                    dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, size, size));
                }

                return dg;
            };

            return new WeakReference(simulatedHeavyMediaBuffer);
        }

        public static void VerifyThemeStyleDeepCloneAndSiblingIsolation()
        {
            // 1. Direct deep Clone() verification on EddxFill, EddxLine, EddxShadow
            EddxFill originalFill = new EddxFill
            {
                Type = "Gradient",
                Color = "#FF112233",
                GradientType = "Radial",
                Direction = 45,
                Transparency = 15
            };
            originalFill.Stops.Add(new EddxGradientStop { Offset = 0.0, Color = "#FF000000" });
            originalFill.Stops.Add(new EddxGradientStop { Offset = 1.0, Color = "#FFFFFFFF" });

            EddxFill clonedFill = originalFill.Clone();
            TestAssert.NotSame(originalFill, clonedFill);
            TestAssert.Equal(2, clonedFill.Stops.Count);
            TestAssert.NotSame(originalFill.Stops[0], clonedFill.Stops[0]);

            clonedFill.Color = "#FFFF0000";
            clonedFill.Stops[0].Color = "#FF00FF00";
            TestAssert.Equal("#FF112233", originalFill.Color, "Mutating cloned EddxFill must not mutate original.");
            TestAssert.Equal("#FF000000", originalFill.Stops[0].Color, "Mutating cloned EddxGradientStop must not mutate original.");

            EddxLine originalLine = new EddxLine
            {
                Weight = 2.5,
                LineCap = "Round",
                PatternId = 2,
                Fill = new EddxFill { Type = "Solid", Color = "#FF224466" }
            };
            EddxLine clonedLine = originalLine.Clone();
            TestAssert.NotSame(originalLine, clonedLine);
            TestAssert.NotSame(originalLine.Fill, clonedLine.Fill);
            clonedLine.Weight = 10.0;
            clonedLine.Fill.Color = "#FF999999";
            TestAssert.EqualApprox(2.5, originalLine.Weight);
            TestAssert.Equal("#FF224466", originalLine.Fill.Color, "Mutating cloned EddxLine.Fill must not mutate original.");

            EddxShadow originalShadow = new EddxShadow { Mode = 1, OffsetX = 3, OffsetY = 4, Blur = 5, Color = "#40000000" };
            EddxShadow clonedShadow = originalShadow.Clone();
            TestAssert.NotSame(originalShadow, clonedShadow);
            clonedShadow.Color = "#80FF0000";
            TestAssert.Equal("#40000000", originalShadow.Color);

            // 2. End-to-end EddxParser theme inheritance isolation verification
            using (TempTestDirectory tempDir = new TempTestDirectory("Arch05Clone"))
            {
                string eddxPath = tempDir.GetFilePath("theme_isolation.eddx");
                const string themeXml =
                    "<Themes><Theme ID=\"1\" Name=\"CorpTheme\" Default=\"1\">" +
                    "<ThemeColor White=\"#ffffffff\" Black=\"#ff000000\" Background=\"#fff8fafc\"/>" +
                    "<ThemeEffect><ShapeFormat>" +
                    "<FillFormat Type=\"Gradient\" GradientType=\"Linear\" Direction=\"90\">" +
                    "<Color V=\"#ff2563eb\"/><Stop Offset=\"0\" Color=\"#ff2563eb\"/><Stop Offset=\"1\" Color=\"#ff1d4ed8\"/>" +
                    "</FillFormat>" +
                    "<LineFormat><LineWeight V=\"2.0\"/><LineCap V=\"Round\"/><LineFill Type=\"Solid\"><Color V=\"#ff1e3a8a\"/></LineFill></LineFormat>" +
                    "<EffectFormat><Shadow Mode=\"1\" OffsetX=\"2\" OffsetY=\"2\" Blur=\"4\" Color=\"#40000000\"/></EffectFormat>" +
                    "</ShapeFormat></ThemeEffect>" +
                    "<ThemeConnector><LineFormat><LineWeight V=\"1.5\"/><LineFill Type=\"Solid\"><Color V=\"#ff475569\"/></LineFill></LineFormat></ThemeConnector>" +
                    "</Theme></Themes>";

                const string pageXml =
                    "<Page ID=\"1\" Name=\"Page-1\"><PageProps><Width V=\"800\"/><Height V=\"600\"/></PageProps>" +
                    "<Shape ID=\"1\" Type=\"Shape\"><ShapeStyle V=\"1\"/><Transform><Width V=\"100\"/><Height V=\"60\"/><GPinX V=\"100\"/><GPinY V=\"100\"/></Transform></Shape>" +
                    "<Shape ID=\"2\" Type=\"Shape\"><ShapeStyle V=\"1\"/><Transform><Width V=\"100\"/><Height V=\"60\"/><GPinX V=\"300\"/><GPinY V=\"100\"/></Transform></Shape>" +
                    "<Shape ID=\"3\" Type=\"ConnectLine\"><ConPoints><BeginX V=\"150\"/><BeginY V=\"100\"/><EndX V=\"250\"/><EndY V=\"100\"/></ConPoints></Shape>" +
                    "<Shape ID=\"4\" Type=\"ConnectLine\"><ConPoints><BeginX V=\"150\"/><BeginY V=\"200\"/><EndX V=\"250\"/><EndY V=\"200\"/></ConPoints></Shape>" +
                    "</Page>";

                SyntheticPackageBuilder.WriteZipPackage(
                    eddxPath,
                    new Dictionary<string, string>
                    {
                        ["theme.xml"] = themeXml,
                        ["document.xml"] = "<Document Version=\"12.0\"/>",
                        ["pages/page1.xml"] = pageXml
                    });

                EddxDocument doc = EddxParser.Load(eddxPath);
                EddxPage page = doc.Pages[0];
                TestAssert.Equal(4, page.Shapes.Count);

                EddxShape s1 = page.Shapes[0];
                EddxShape s2 = page.Shapes[1];
                EddxShape c1 = page.Shapes[2];
                EddxShape c2 = page.Shapes[3];

                TestAssert.NotNull(s1.Fill);
                TestAssert.NotNull(s2.Fill);
                TestAssert.NotSame(s1.Fill, s2.Fill, "ARCH-05: Sibling shapes inheriting theme Fill must receive distinct cloned instances.");
                TestAssert.NotSame(s1.Line, s2.Line, "ARCH-05: Sibling shapes inheriting theme Line must receive distinct cloned instances.");
                TestAssert.NotSame(s1.Shadow, s2.Shadow, "ARCH-05: Sibling shapes inheriting theme Shadow must receive distinct cloned instances.");
                TestAssert.NotSame(c1.Line, c2.Line, "ARCH-05: Sibling connectors inheriting theme ConnectorLine must receive distinct cloned instances.");

                s1.Fill.Color = "#FFFF00FF";
                s1.Fill.Stops[0].Color = "#FF00FFFF";
                s1.Line.Weight = 99.0;
                c1.Line.Weight = 77.0;

                TestAssert.Equal("#ff2563eb", s2.Fill.Color, "Mutating shape 1 Fill must not affect shape 2 Fill.");
                TestAssert.Equal("#ff2563eb", s2.Fill.Stops[0].Color, "Mutating shape 1 GradientStop must not affect shape 2.");
                TestAssert.EqualApprox(2.0, s2.Line.Weight, 1e-4, "Mutating shape 1 Line must not affect shape 2 Line.");
                TestAssert.EqualApprox(1.5, c2.Line.Weight, 1e-4, "Mutating connector 1 Line must not affect connector 2 Line.");
            }
        }

        public static void VerifyEddxEnumsSynchronization()
        {
            EddxFill fill = new EddxFill { Type = "Gradient", GradientType = "Radial" };
            TestAssert.Equal(FillKind.Gradient, fill.Kind);
            TestAssert.Equal(GradientKind.Radial, fill.GradKind);
            fill.Kind = FillKind.Hatch;
            TestAssert.Equal("Hatch", fill.Type);

            EddxLine line = new EddxLine { LineCap = "Round", CompoundType = 1 };
            TestAssert.Equal(LineCapKind.Round, line.CapKind);
            TestAssert.Equal(LineCompoundKind.Double, line.CompoundKind);
            line.CapKind = LineCapKind.Square;
            TestAssert.Equal("Square", line.LineCap);

            EddxWatermark wm = new EddxWatermark { Type = "Text" };
            TestAssert.Equal(WatermarkKind.Text, wm.Kind);
            wm.Kind = WatermarkKind.Picture;
            TestAssert.Equal("Picture", wm.Type);

            EddxShape tableShape = new EddxShape { ObjectType = 70 };
            TestAssert.Equal(ShapeObjectKind.Table, tableShape.ObjectKind);

            EddxCharStyle cs = new EddxCharStyle { Style = 3, Pos = 1 };
            TestAssert.Equal(CharStyleFlags.Bold | CharStyleFlags.Italic, cs.StyleFlags);
            TestAssert.Equal(CharPosKind.Superscript, cs.PosKind);

            EddxParaStyle ps = new EddxParaStyle { Align = 8 };
            TestAssert.Equal(ParaAlignKind.Justify, ps.AlignKind);
            TestAssert.Equal(ParaAlignKind.Center, new EddxParaStyle { Align = 4 }.AlignKind);
            TestAssert.Equal(ParaAlignKind.Right, new EddxParaStyle { Align = 2 }.AlignKind);

            EddxTableCell cell = new EddxTableCell { Borders = 15 };
            TestAssert.Equal(TableBorderFlags.All, cell.BorderFlags);

            EddxText txt = new EddxText { VAlign = "Bottom", ExtendMode = 1024 | 2 };
            TestAssert.Equal(TextVAlignKind.Bottom, txt.VAlignKind);
            TestAssert.True((txt.ExtendFlags & TextExtendModeFlags.Vertical) == TextExtendModeFlags.Vertical);

            EddxChartData chart = new EddxChartData { MainType = "pie" };
            TestAssert.Equal(ChartMainKind.Pie, chart.MainKind);

            EddxGanttLink link = new EddxGanttLink { Type = 1 };
            TestAssert.Equal(GanttLinkKind.StartToStart, link.LinkKind);

            EddxListStyle list = new EddxListStyle { Bullet = 4 };
            TestAssert.Equal(ListBulletKind.Number, list.BulletKind);
        }

        public static void VerifyConsistentUnicodeLineSeparatorNormalization()
        {
            using (TempTestDirectory tempDir = new TempTestDirectory("Maint03Text"))
            {
                string eddxPath = tempDir.GetFilePath("line_separators.eddx");

                // Test all 4 text ingestion paths:
                // 1) Modern <TextBlock><Text><pp><tp> with U+2028 and U+2029
                // 2) Legacy RTF with \u8232? (U+2028) and \u8233? (U+2029)
                // 3) Legacy non-RTF plain string in Rtf attribute with U+2028 and U+2029
                // 4) Legacy <TxtField> with U+2028 and U+2029
                const string pageXml =
                    "<Page ID=\"1\" Name=\"NormPage\"><PageProps><Width V=\"600\"/><Height V=\"400\"/></PageProps>" +
                    "<Shape ID=\"1\" Type=\"Shape\"><Texts><Text><TextBlock><Text><pp><tp>Alpha&#x2028;Beta&#x2029;Gamma</tp></pp></Text></TextBlock></Text></Texts></Shape>" +
                    "<Shape ID=\"2\" Type=\"Shape\"><Texts><Text Rtf=\"{\\rtf1\\ansi\\uc1 Alpha\\u8232?Beta\\u8233?Gamma}\"/></Texts></Shape>" +
                    "<Shape ID=\"3\" Type=\"Shape\"><Texts><Text Rtf=\"PlainAlpha&#x2028;PlainBeta&#x2029;PlainGamma\"/></Texts></Shape>" +
                    "<Shape ID=\"4\" Type=\"Shape\"><Texts><Text><TxtField V=\"FieldAlpha&#x2028;FieldBeta&#x2029;FieldGamma\"/></Text></Texts></Shape>" +
                    "</Page>";

                SyntheticPackageBuilder.WriteZipPackage(
                    eddxPath,
                    new Dictionary<string, string>
                    {
                        ["document.xml"] = "<Document Version=\"12.0\"/>",
                        ["pages/page1.xml"] = pageXml
                    });

                EddxDocument doc = EddxParser.Load(eddxPath);
                EddxPage page = doc.Pages[0];
                TestAssert.Equal(4, page.Shapes.Count);

                foreach (EddxShape shape in page.Shapes)
                {
                    TestAssert.True(shape.Texts.Count > 0, $"Shape {shape.Id} must contain parsed text.");
                    int nonEmptyRuns = 0;
                    foreach (EddxTextParagraph para in shape.Texts[0].Paragraphs)
                    {
                        foreach (EddxTextRun run in para.Runs)
                        {
                            if (!string.IsNullOrEmpty(run.Text))
                            {
                                nonEmptyRuns++;
                                TestAssert.True(
                                    run.Text.IndexOf('\u2028') < 0,
                                    $"MAINT-03: Shape {shape.Id} run still contains raw U+2028: <{run.Text}>.");
                                TestAssert.True(
                                    run.Text.IndexOf('\u2029') < 0,
                                    $"MAINT-03: Shape {shape.Id} run still contains raw U+2029: <{run.Text}>.");
                                TestAssert.True(
                                    run.Text.IndexOf('\r') < 0,
                                    $"MAINT-03: Shape {shape.Id} run still contains raw CR: <{run.Text}>.");
                            }
                        }
                    }

                    TestAssert.True(nonEmptyRuns > 0, $"Shape {shape.Id} produced zero non-empty text runs.");
                }
            }
        }

        public static void VerifyColorParserLruCacheAndRenderResourceCache()
        {
            // 1. ColorParser (#RGB, #ARGB, #RRGGBB, #AARRGGBB, without #, IsNearWhite)
            TestAssert.True(ColorParser.TryParseHexArgb("#F0A", out Color cRgb));
            TestAssert.Equal(Color.FromArgb(0xFF, 0xFF, 0x00, 0xAA), cRgb);

            TestAssert.True(ColorParser.TryParseHexArgb("#8F0A", out Color cArgb4));
            TestAssert.Equal(Color.FromArgb(0x88, 0xFF, 0x00, 0xAA), cArgb4);

            TestAssert.True(ColorParser.TryParseHexArgb("#123456", out Color cRgb6));
            TestAssert.Equal(Color.FromArgb(0xFF, 0x12, 0x34, 0x56), cRgb6);

            TestAssert.True(ColorParser.TryParseHexArgb("#80123456", out Color cArgb8));
            TestAssert.Equal(Color.FromArgb(0x80, 0x12, 0x34, 0x56), cArgb8);

            TestAssert.True(ColorParser.TryParseHexArgb("2563EB", out Color cNoHash));
            TestAssert.Equal(Color.FromArgb(0xFF, 0x25, 0x63, 0xEB), cNoHash);

            TestAssert.False(ColorParser.TryParseHexArgb(null, out _));
            TestAssert.False(ColorParser.TryParseHexArgb(string.Empty, out _));
            TestAssert.False(ColorParser.TryParseHexArgb("#GGGGGG", out _));
            TestAssert.Equal(Colors.Magenta, ColorParser.ParseColor("not-a-color", Colors.Magenta));

            TestAssert.True(ColorParser.IsNearWhite("#FEFEFE"));
            TestAssert.True(ColorParser.IsNearWhite("#FFFFFFFF"));
            TestAssert.False(ColorParser.IsNearWhite("#1E293B"));

            // 2. LruCache bounded capacity, recency promotion, exception non-caching, thread safety
            LruCache<string, int> lru = new LruCache<string, int>(3, StringComparer.Ordinal);
            lru.Set("a", 1);
            lru.Set("b", 2);
            lru.Set("c", 3);
            TestAssert.Equal(3, lru.Count);

            // Access "a" so "b" becomes least-recently-used
            TestAssert.True(lru.TryGetValue("a", out int valA) && valA == 1);
            lru.Set("d", 4);
            TestAssert.Equal(3, lru.Count);
            TestAssert.False(lru.TryGetValue("b", out _), "Least-recently-used key 'b' must be evicted.");
            TestAssert.True(lru.TryGetValue("a", out _));
            TestAssert.True(lru.TryGetValue("c", out _));
            TestAssert.True(lru.TryGetValue("d", out _));

            TestAssert.Throws<InvalidOperationException>(
                () => lru.GetOrAdd("throwing", _ => throw new InvalidOperationException("factory error")));
            TestAssert.False(lru.TryGetValue("throwing", out _), "LruCache must not cache failed factory calls.");

            LruCache<int, int> concurrentCache = new LruCache<int, int>(32);
            Parallel.For(0, 8, worker =>
            {
                for (int i = 0; i < 400; i++)
                {
                    int key = (worker * 37 + i) % 96;
                    int val = concurrentCache.GetOrAdd(key, k => k * 10);
                    TestAssert.Equal(key * 10, val);
                }
            });
            TestAssert.True(concurrentCache.Count <= 32, $"LruCache exceeded capacity 32 (actual: {concurrentCache.Count}).");

            // 3. RenderResourceCache frozen instances & full-byte SHA-256 collision immunity
            SolidColorBrush b1 = RenderResourceCache.GetFrozenBrush(Colors.CornflowerBlue);
            SolidColorBrush b2 = RenderResourceCache.GetFrozenBrush(Colors.CornflowerBlue);
            TestAssert.True(b1.IsFrozen);
            TestAssert.Same(b1, b2);

            Pen p1 = RenderResourceCache.GetFrozenSolidPen(Colors.Black, 1.5);
            Pen p2 = RenderResourceCache.GetFrozenSolidPen(Colors.Black, 1.5);
            TestAssert.True(p1.IsFrozen);
            TestAssert.Same(p1, p2);

            DashStyle ds = RenderResourceCache.GetFrozenDashStyle(TestDashPattern);
            TestAssert.True(ds.IsFrozen);

            FontFamily yahei = RenderResourceCache.GetFontFamily("微软雅黑");
            TestAssert.NotNull(yahei);

            byte[] bufA = new byte[65536];
            byte[] bufB = new byte[65536];
            bufA[32768] = 0x01;
            bufB[32768] = 0x02;
            string hashA = RenderResourceCache.ComputeSha256Hex(bufA);
            string hashB = RenderResourceCache.ComputeSha256Hex(bufB);
            TestAssert.False(string.Equals(hashA, hashB, StringComparison.Ordinal), "PERF-04: Mid-buffer byte difference must produce distinct SHA-256 hashes.");

            RenderResourceCache.ClearDocumentCaches();
        }

        public static void VerifyLineJumpSpatialIndexCrossingAccuracyAndPerformance()
        {
            // 1. Direct crossing accuracy: horizontal wire crossing over vertical wire must emit a jump arc (Bounds.Height > 0)
            EddxShape verticalUnder = BuildConnectorShape("v1", 50, 0, 50, 100);
            EddxShape horizontalOver = BuildConnectorShape("h1", 0, 50, 100, 50);

            List<PageWireSegment> segments = new List<PageWireSegment>();
            GeometryHelper.CollectWireSegments(verticalUnder, 0, Matrix.Identity, segments);
            GeometryHelper.CollectWireSegments(horizontalOver, 1, Matrix.Identity, segments);
            TestAssert.Equal(2, segments.Count);

            GeometryHelper.PathBuildResult jumpedResult = GeometryHelper.BuildWpfGeometryWithJumps(
                horizontalOver.Geometries[0],
                shapeOrder: 1,
                shapeToPage: Matrix.Identity,
                allSegments: segments,
                jumpMode: 1,
                jumpStyle: 0,
                jumpSize: 8.0,
                rounding: 0);

            TestAssert.NotNull(jumpedResult.Geometry);
            TestAssert.True(jumpedResult.Geometry.IsFrozen);
            TestAssert.True(
                jumpedResult.Geometry.Bounds.Height > 2.0,
                $"Jumping horizontal connector must deflect vertically across intersection (actual Bounds.Height={jumpedResult.Geometry.Bounds.Height}).");

            GeometryHelper.PathBuildResult nonJumpedResult = GeometryHelper.BuildWpfGeometryWithJumps(
                verticalUnder.Geometries[0],
                shapeOrder: 0,
                shapeToPage: Matrix.Identity,
                allSegments: segments,
                jumpMode: 1,
                jumpStyle: 0,
                jumpSize: 8.0,
                rounding: 0);

            TestAssert.True(
                nonJumpedResult.Geometry.Bounds.Width < 0.01,
                "Underlying vertical connector (order 0) must remain straight without horizontal jump deflection.");

            // 2. End-to-end O(S log S) PageWireIndex stress render with 600 orthogonal wires (300 V + 300 H)
            EddxPage gridPage = new EddxPage
            {
                Width = 2000,
                Height = 2000,
                JumpMode = 1,
                JumpStyle = 0,
                JumpSize = 6.0
            };

            int idCounter = 1;
            for (int v = 0; v < 300; v++)
            {
                double x = 20.0 + v * 6.0;
                gridPage.Shapes.Add(BuildConnectorShape("V" + idCounter++, x, 10, x, 1900));
            }

            for (int h = 0; h < 300; h++)
            {
                double y = 20.0 + h * 6.0;
                // Short horizontal segments each crossing ~5 vertical wires -> O(log S + k) query speed check
                double xStart = 20.0 + (h % 50) * 30.0;
                gridPage.Shapes.Add(BuildConnectorShape("H" + idCounter++, xStart, y, xStart + 35.0, y));
            }

            Stopwatch sw = Stopwatch.StartNew();
            DrawingGroup renderedGrid = WpfDiagramRenderer.RenderPage(gridPage, 1.0);
            sw.Stop();

            TestAssert.NotNull(renderedGrid);
            TestAssert.True(sw.ElapsedMilliseconds < 5000, $"600-wire line-jump page render took unexpectedly long: {sw.ElapsedMilliseconds} ms.");
        }

        public static void VerifyDimensionLineTextVisibilityAndAutoItemSizeFiltering()
        {
            using (TempTestDirectory tempDir = new TempTestDirectory("DimLineText"))
            {
                string eddxPath = tempDir.GetFilePath("dimension_lines.eddx");
                const string pageXml =
                    "<Page ID=\"1\" Name=\"DimPage\"><PageProps><Width V=\"600\"/><Height V=\"400\"/></PageProps>" +
                    "<Shape ID=\"1\" Type=\"Shape\"><Misc><ObjectType V=\"38\"/></Misc><ShowItemSize V=\"FALSE\"/>" +
                    "<Transform><Width V=\"100\"/><Height V=\"-28\"/><GPinX V=\"50\"/><GPinY V=\"100\"/><LocPinX V=\"0\"/><LocPinY V=\"0\"/></Transform>" +
                    "<Texts><Text ID=\"1\" ExtendMode=\"2\"><Transform><Width V=\"60\"/><Height V=\"20\"/><GPinX V=\"50\"/><GPinY V=\"-35\"/><LocPinX V=\"30\"/><LocPinY V=\"10\"/></Transform>" +
                    "<TextBlock><Text><pp><tp>600mm</tp></pp></Text></TextBlock></Text></Texts></Shape>" +
                    "<Shape ID=\"2\" Type=\"Shape\"><Misc><ObjectType V=\"38\"/></Misc><ShowItemSize V=\"FALSE\"/>" +
                    "<Texts><Text ID=\"1\" ExtendMode=\"66\"><TextBlock><Text><pp><tp>900mm</tp></pp></Text></TextBlock></Text></Texts></Shape>" +
                    "<Shape ID=\"3\" Type=\"Shape\"><ShowItemSize V=\"FALSE\"/>" +
                    "<Texts><Text ID=\"1\" ExtendMode=\"2\"><TextBlock><Text><pp><tp>600mm</tp></pp></Text></TextBlock></Text></Texts></Shape>" +
                    "<Shape ID=\"4\" Type=\"FloorPlanWall\"><Misc><ObjectType V=\"35\"/></Misc><ShowItemSize V=\"FALSE\"/>" +
                    "<Texts><Text ID=\"1\" ExtendMode=\"66\"><TextBlock><Text><pp><tp>2900 mm</tp></pp></Text></TextBlock></Text></Texts></Shape>" +
                    "<Shape ID=\"5\" Type=\"Shape\"><Misc><ObjectType V=\"73\"/></Misc><ShowItemSize V=\"FALSE\"/>" +
                    "<Texts><Text ID=\"1\" ExtendMode=\"66\"><TextBlock><Text><pp><tp>3210.1 mm</tp></pp></Text></TextBlock></Text>" +
                    "<Text ID=\"2\" ExtendMode=\"130\"><TextBlock><Text><pp><tp>3016.3 mm</tp></pp></Text></TextBlock></Text></Texts></Shape>" +
                    "<Shape ID=\"6\" Type=\"Shape\"><ShowItemSize V=\"FALSE\"/>" +
                    "<Texts><Text ID=\"1\" ExtendMode=\"2\"><TextBlock><Text><pp><tp>973.2 mm x 491.6 mm</tp></pp></Text></TextBlock></Text></Texts></Shape>" +
                    "</Page>";

                SyntheticPackageBuilder.WriteZipPackage(
                    eddxPath,
                    new Dictionary<string, string>
                    {
                        ["document.xml"] = "<Document Version=\"12.0\"/>",
                        ["pages/page1.xml"] = pageXml
                    });

                EddxDocument doc = EddxParser.Load(eddxPath);
                EddxPage page = doc.Pages[0];
                TestAssert.Equal(6, page.Shapes.Count);

                // Explicit dimension lines (ObjectType=38) and plain AutoHeight shapes must stay visible
                TestAssert.False(page.Shapes[0].Texts[0].IsAutoItemSizeText, "ObjectType=38 ExtendMode=2 600mm must remain visible.");
                TestAssert.False(page.Shapes[1].Texts[0].IsAutoItemSizeText, "ObjectType=38 ExtendMode=66 900mm must remain visible.");
                TestAssert.False(page.Shapes[2].Texts[0].IsAutoItemSizeText, "Plain shape ExtendMode=2 600mm must remain visible.");

                // Auto item-size labels must remain hidden when ShowItemSize=FALSE
                TestAssert.True(page.Shapes[3].Texts[0].IsAutoItemSizeText, "FloorPlanWall 1D dimension must stay auto-size.");
                TestAssert.True(page.Shapes[4].Texts[0].IsAutoItemSizeText, "Space ExtendMode=66 1D dimension must stay auto-size.");
                TestAssert.True(page.Shapes[4].Texts[1].IsAutoItemSizeText, "Space ExtendMode=130 1D dimension must stay auto-size.");
                TestAssert.True(page.Shapes[5].Texts[0].IsAutoItemSizeText, "2D size caption must stay auto-size.");

                // Verify WPF renderer actually emits glyph drawing for dimension line shape 1
                var singleDimPage = new EddxPage { Width = 600, Height = 400 };
                singleDimPage.Shapes.Add(page.Shapes[0]);
                DrawingGroup dg = WpfDiagramRenderer.RenderPage(singleDimPage, 1.0);
                TestAssert.True(ContainsGlyphRunDrawing(dg), "Rendered dimension line page must contain glyph run for '600mm'.");
            }
        }

        private static bool ContainsGlyphRunDrawing(Drawing drawing)
        {
            if (drawing is GlyphRunDrawing)
                return true;
            if (drawing is DrawingGroup dg)
            {
                foreach (Drawing child in dg.Children)
                {
                    if (ContainsGlyphRunDrawing(child))
                        return true;
                }
            }
            return false;
        }

        public static void VerifyEdrawMaxTextBlockWrapRule()
        {
            double[] widths = { 20.0, 22.0, 24.378, 26.0, 28.0, 30.0, 32.0 };
            int[] expectedLineCounts = { 3, 2, 2, 2, 2, 2, 1 };
            string[] expectedFirstLines = { "S", "SM", "SM", "SMP", "SMP", "SMP", "SMPS" };
            (double ML, double MR)[] marginCases = { (0, 0), (5, 5), (6, 6), (10, 0), (0, 10) };

            foreach (double dpi in new[] { 1.0, 1.5, 2.0 })
            {
                foreach (var mc in marginCases)
                {
                    for (int i = 0; i < widths.Length; i++)
                    {
                        var page = new EddxPage { Width = 200, Height = 200 };
                        var txt = new EddxText
                        {
                            ExtendMode = 512,
                            WordWrap = true,
                            MarginLeft = mc.ML,
                            MarginRight = mc.MR,
                            MarginTop = 5,
                            MarginBottom = 5,
                            VAlign = "Center",
                            Transform = new EddxTransform
                            {
                                Width = widths[i],
                                Height = 52.4909,
                                GPinX = widths[i] * 0.5,
                                GPinY = 26.24545,
                                LocPinX = widths[i] * 0.5,
                                LocPinY = 26.24545
                            }
                        };
                        txt.CharStyles[0] = new EddxCharStyle { Index = 0, Family = "Malgun Gothic", Size = 6.0, Style = (int)CharStyleFlags.Bold, Color = "#ff000000" };
                        txt.ParaStyles[0] = new EddxParaStyle { Index = 0, Align = 4, SpLine = 100.0 };
                        var para = new EddxTextParagraph { ParaStyleIndex = 0, DefaultCharStyleIndex = 0 };
                        para.Runs.Add(EddxTextRun.Create(0, "SMPS"));
                        txt.Paragraphs.Add(para);

                        var shape = new EddxShape
                        {
                            Id = "1",
                            Type = "Shape",
                            WordWrap = true,
                            Transform = new EddxTransform
                            {
                                Width = widths[i],
                                Height = 52.4909,
                                GPinX = widths[i] * 0.5,
                                GPinY = 26.24545,
                                LocPinX = widths[i] * 0.5,
                                LocPinY = 26.24545
                            }
                        };
                        shape.Texts.Add(txt);
                        page.Shapes.Add(shape);

                        DrawingGroup dg = WpfDiagramRenderer.RenderPage(page, dpi);
                        var lines = new List<string>();
                        CollectGlyphRunLines(dg, lines);

                        TestAssert.Equal(
                            expectedLineCounts[i],
                            lines.Count,
                            $"EdrawMax wrap line count mismatch at W={widths[i]}, M=({mc.ML},{mc.MR}), dpi={dpi}: got [{string.Join(" / ", lines)}]");
                        TestAssert.Equal(
                            expectedFirstLines[i],
                            lines[0],
                            $"EdrawMax wrap first line mismatch at W={widths[i]}, M=({mc.ML},{mc.MR}), dpi={dpi}: got '{lines[0]}'");
                    }
                }
            }
        }

        private static void CollectGlyphRunLines(Drawing drawing, List<string> lines)
        {
            if (drawing is GlyphRunDrawing grd && grd.GlyphRun != null && grd.GlyphRun.Characters != null)
            {
                var chars = new char[grd.GlyphRun.Characters.Count];
                grd.GlyphRun.Characters.CopyTo(chars, 0);
                lines.Add(new string(chars));
            }
            else if (drawing is DrawingGroup dg)
            {
                foreach (Drawing child in dg.Children)
                    CollectGlyphRunLines(child, lines);
            }
        }

        public static void VerifySheetTabScrollHelperAndTrapezoidTabChrome()
        {
            // 1. SheetTabScrollHelper.ComputeStepOffset
            var tabs = new List<SheetTabScrollHelper.TabSpan>
            {
                new SheetTabScrollHelper.TabSpan(0.0, 100.0),
                new SheetTabScrollHelper.TabSpan(95.0, 210.0),
                new SheetTabScrollHelper.TabSpan(205.0, 320.0),
                new SheetTabScrollHelper.TabSpan(315.0, 440.0)
            };

            // No overflow -> always 0
            TestAssert.EqualApprox(
                0.0,
                SheetTabScrollHelper.ComputeStepOffset(tabs, 0.0, 500.0, 0.0, 1),
                1e-6,
                "Zero scrollable width must return 0.");

            // Step right from 0 with viewport 200, scrollable 240 -> tab[1] ends at 210, so right-align => 10 (small <16) => advances to tab[2] (320-200=120)
            double stepRight = SheetTabScrollHelper.ComputeStepOffset(tabs, 0.0, 200.0, 240.0, 1);
            TestAssert.EqualApprox(120.0, stepRight, 1e-6, "Stepping right past nearly-visible tab should advance to the next tab.");

            // Step right near end clamps to scrollableWidth
            double stepRightClamp = SheetTabScrollHelper.ComputeStepOffset(tabs, 150.0, 200.0, 240.0, 1);
            TestAssert.EqualApprox(240.0, stepRightClamp, 1e-6, "Stepping right must clamp to scrollableWidth.");

            // Step left from 240 -> tab[2] starts at 205 (delta 35 >= 16)
            double stepLeft = SheetTabScrollHelper.ComputeStepOffset(tabs, 240.0, 200.0, 240.0, -1);
            TestAssert.EqualApprox(205.0, stepLeft, 1e-6, "Stepping left should align to the rightmost tab starting left of viewport.");

            // Step left from 10 clamps to 0
            double stepLeftClamp = SheetTabScrollHelper.ComputeStepOffset(tabs, 10.0, 200.0, 240.0, -1);
            TestAssert.EqualApprox(0.0, stepLeftClamp, 1e-6, "Stepping left near start must clamp to 0.");

            // Single oversized tab wider than viewport steps by fallback (max(80, viewport * 0.5))
            var oversizedTabs = new List<SheetTabScrollHelper.TabSpan>
            {
                new SheetTabScrollHelper.TabSpan(0.0, 500.0)
            };
            double bigStepRight = SheetTabScrollHelper.ComputeStepOffset(oversizedTabs, 0.0, 200.0, 300.0, 1);
            TestAssert.EqualApprox(100.0, bigStepRight, 1e-6, "Oversized tab step right should use half-viewport step.");
            double bigStepLeft = SheetTabScrollHelper.ComputeStepOffset(oversizedTabs, 200.0, 200.0, 300.0, -1);
            TestAssert.EqualApprox(100.0, bigStepLeft, 1e-6, "Oversized tab step left should use half-viewport step.");

            // 2. SheetTabScrollHelper.ComputeEnsureVisibleOffset
            TestAssert.EqualApprox(
                91.0,
                SheetTabScrollHelper.ComputeEnsureVisibleOffset(95.0, 210.0, 150.0, 200.0, 240.0),
                1e-6,
                "Off-screen-left tab should scroll left with padding.");
            TestAssert.EqualApprox(
                124.0,
                SheetTabScrollHelper.ComputeEnsureVisibleOffset(205.0, 320.0, 0.0, 200.0, 240.0),
                1e-6,
                "Off-screen-right tab should scroll right with padding.");
            TestAssert.EqualApprox(
                50.0,
                SheetTabScrollHelper.ComputeEnsureVisibleOffset(95.0, 210.0, 50.0, 200.0, 240.0),
                1e-6,
                "Already-visible tab must keep current offset.");
            TestAssert.EqualApprox(
                0.0,
                SheetTabScrollHelper.ComputeEnsureVisibleOffset(0.0, 400.0, 100.0, 200.0, 300.0),
                1e-6,
                "Oversized tab wider than viewport should align its left edge.");

            // 3. TrapezoidTabChrome measure / arrange / render on STA thread
            var chrome = new TrapezoidTabChrome
            {
                Background = Brushes.White,
                BorderBrush = Brushes.Gray,
                SlantWidth = 7.0,
                Padding = new Thickness(13, 0, 13, 1),
                Child = new TextBlock { Text = "Page-1" }
            };
            chrome.Measure(new Size(double.PositiveInfinity, 22.0));
            chrome.Arrange(new Rect(0, 0, chrome.DesiredSize.Width, 22.0));
            chrome.UpdateLayout();

            foreach (bool selected in new[] { false, true })
            {
                TrapezoidTabChrome.SetIsSelected(chrome, selected);
                TestAssert.Equal(selected, TrapezoidTabChrome.GetIsSelected(chrome), "TrapezoidTabChrome.IsSelected round-trip mismatch.");
                var dv = new DrawingVisual();
                using (DrawingContext dc = dv.RenderOpen())
                {
                    chrome.Arrange(new Rect(0, 0, chrome.DesiredSize.Width, 22.0));
                    dc.DrawRectangle(new VisualBrush(chrome), null, new Rect(0, 0, chrome.DesiredSize.Width, 22.0));
                }
            }

            // Zero-size boundary must not throw
            var emptyChrome = new TrapezoidTabChrome();
            emptyChrome.Measure(new Size(0, 0));
            emptyChrome.Arrange(new Rect(0, 0, 0, 0));
            var emptyDv = new DrawingVisual();
            using (DrawingContext dc = emptyDv.RenderOpen())
            {
                dc.DrawRectangle(new VisualBrush(emptyChrome), null, new Rect(0, 0, 1, 1));
            }

            // 4. Themes/ClassicStyles.xaml resource dictionary integrity
            var dict = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/visio_eddx_viewer;component/Themes/ClassicStyles.xaml", UriKind.Absolute)
            };
            TestAssert.NotNull(dict["TabNavButtonStyle"], "ClassicStyles.xaml must define TabNavButtonStyle.");
            TestAssert.NotNull(dict["SheetTabButtonStyle"], "ClassicStyles.xaml must define SheetTabButtonStyle.");
            TestAssert.NotNull(dict["TabStripSplitterStyle"], "ClassicStyles.xaml must define TabStripSplitterStyle.");
            TestAssert.NotNull(dict["SheetTabScrollBarStyle"], "ClassicStyles.xaml must define SheetTabScrollBarStyle.");
            TestAssert.NotNull(dict["CanvasVerticalScrollBarStyle"], "ClassicStyles.xaml must define CanvasVerticalScrollBarStyle.");

            // 5. DiagramViewportController.ComputeScrollAxis verification
            ViewportScrollAxis fitAxis = DiagramViewportController.ComputeScrollAxis(800.0, 600.0, 100.0);
            TestAssert.False(fitAxis.CanScroll, "Page fitting cleanly inside viewport must disable scrollbar.");

            ViewportScrollAxis zoomedAxis = DiagramViewportController.ComputeScrollAxis(500.0, 1000.0, -100.0);
            TestAssert.True(zoomedAxis.CanScroll, "Zoomed-in page larger than viewport must enable scrollbar.");
            TestAssert.EqualApprox(-36.0, zoomedAxis.Minimum, 1e-6, "Zoomed axis Minimum should include default margin.");
            TestAssert.EqualApprox(536.0, zoomedAxis.Maximum, 1e-6, "Zoomed axis Maximum should equal content+margin-viewport.");
            TestAssert.EqualApprox(100.0, zoomedAxis.Value, 1e-6, "Zoomed axis Value should equal -translateOffset.");
            TestAssert.EqualApprox(500.0, zoomedAxis.ViewportSize, 1e-6, "Zoomed axis ViewportSize should equal viewportLength.");

            ViewportScrollAxis pannedLeftAxis = DiagramViewportController.ComputeScrollAxis(500.0, 1000.0, 200.0);
            TestAssert.True(pannedLeftAxis.CanScroll, "Panned page must remain scrollable.");
            TestAssert.EqualApprox(-200.0, pannedLeftAxis.Minimum, 1e-6, "Domain minimum must expand to cover mouse-panned offset.");
            TestAssert.EqualApprox(-200.0, pannedLeftAxis.Value, 1e-6, "Panned Value should match viewStart.");

            ViewportScrollAxis pannedRightAxis = DiagramViewportController.ComputeScrollAxis(500.0, 1000.0, -800.0);
            TestAssert.True(pannedRightAxis.CanScroll, "Panned page beyond right edge must remain scrollable.");
            TestAssert.EqualApprox(800.0, pannedRightAxis.Maximum, 1e-6, "Domain maximum must expand to cover mouse-panned end.");
            TestAssert.EqualApprox(800.0, pannedRightAxis.Value, 1e-6, "Panned Value should match viewStart.");

            ViewportScrollAxis invalidAxis = DiagramViewportController.ComputeScrollAxis(0.0, 100.0, double.NaN);
            TestAssert.False(invalidAxis.CanScroll, "Zero/NaN viewport inputs must return disabled scroll axis.");
        }

        public static void VerifyUnifiedViewportPolicyAndVisioCanvasHitTesting()
        {
            // 1. Shared zoom bounds and step factor match between policy and WPF DiagramViewportController
            TestAssert.EqualApprox(0.08, DiagramViewportPolicy.MinZoom, 1e-9);
            TestAssert.EqualApprox(12.0, DiagramViewportPolicy.MaxZoom, 1e-9);
            TestAssert.EqualApprox(1.15, DiagramViewportPolicy.ZoomStepFactor, 1e-9);
            TestAssert.EqualApprox(DiagramViewportPolicy.MinZoom, DiagramViewportController.MinZoom, 1e-9);
            TestAssert.EqualApprox(DiagramViewportPolicy.MaxZoom, DiagramViewportController.MaxZoom, 1e-9);
            TestAssert.EqualApprox(DiagramViewportPolicy.ZoomStepFactor, DiagramViewportController.ZoomStepFactor, 1e-9);

            // 2. ClampZoom and wheel factor
            TestAssert.EqualApprox(0.08, DiagramViewportPolicy.ClampZoom(0.01), 1e-9);
            TestAssert.EqualApprox(12.0, DiagramViewportPolicy.ClampZoom(50.0), 1e-9);
            TestAssert.EqualApprox(1.0, DiagramViewportPolicy.ClampZoom(double.NaN), 1e-9);
            TestAssert.EqualApprox(1.0, DiagramViewportPolicy.ClampZoom(double.PositiveInfinity), 1e-9);
            TestAssert.EqualApprox(1.0, DiagramViewportPolicy.ClampZoom(-2.0), 1e-9);

            TestAssert.EqualApprox(1.15, DiagramViewportPolicy.ComputeWheelFactor(120), 1e-9);
            TestAssert.EqualApprox(1.0 / 1.15, DiagramViewportPolicy.ComputeWheelFactor(-120), 1e-9);
            TestAssert.EqualApprox(1.0, DiagramViewportPolicy.ComputeWheelFactor(0), 1e-9);

            // 3. Relative clamped zoom factor stops cleanly at MinZoom / MaxZoom boundaries
            TestAssert.EqualApprox(1.15, DiagramViewportPolicy.ComputeClampedRelativeFactor(1.0, 1.15), 1e-9);
            TestAssert.EqualApprox(1.0, DiagramViewportPolicy.ComputeClampedRelativeFactor(12.0, 1.15), 1e-9, "At MaxZoom, zooming in must return 1.0.");
            TestAssert.EqualApprox(1.0, DiagramViewportPolicy.ComputeClampedRelativeFactor(0.08, 1.0 / 1.15), 1e-9, "At MinZoom, zooming out must return 1.0.");
            TestAssert.EqualApprox(1.2, DiagramViewportPolicy.ComputeClampedRelativeFactor(10.0, 1.5), 1e-9, "Zooming past MaxZoom must clamp to MaxZoom/currentZoom.");
            TestAssert.EqualApprox(0.8, DiagramViewportPolicy.ComputeClampedRelativeFactor(0.10, 0.5), 1e-9, "Zooming below MinZoom must clamp to MinZoom/currentZoom.");
            TestAssert.EqualApprox(1.0, DiagramViewportPolicy.ComputeClampedRelativeFactor(double.NaN, 1.15), 1e-9);
            TestAssert.EqualApprox(1.0, DiagramViewportPolicy.ComputeClampedRelativeFactor(1.0, -1.0), 1e-9);

            // 4. Signed 16-bit Win32 coordinate/delta unpacking (negative multi-monitor coordinates & wheel deltas)
            IntPtr packedNegCoords = new IntPtr(unchecked((int)(((ushort)(short)-120 << 16) | (ushort)(short)-450)));
            TestAssert.Equal(-450, DiagramViewportPolicy.UnpackSignedLowWord(packedNegCoords), "Negative X coordinate must preserve sign.");
            TestAssert.Equal(-120, DiagramViewportPolicy.UnpackSignedHighWord(packedNegCoords), "Negative Y/wheel-delta must preserve sign.");

            IntPtr packedPosCoords = new IntPtr((320 << 16) | 640);
            TestAssert.Equal(640, DiagramViewportPolicy.UnpackSignedLowWord(packedPosCoords));
            TestAssert.Equal(320, DiagramViewportPolicy.UnpackSignedHighWord(packedPosCoords));

            // 5. VisioAxControl canvas hit-testing excludes visible scrollbars and page tab strip
            var childRects = new List<VisioAxControl.IntRect>
            {
                new VisioAxControl.IntRect(967, 0, 984, 644),   // Vertical scrollbar
                new VisioAxControl.IntRect(322, 644, 967, 661), // Horizontal scrollbar
                new VisioAxControl.IntRect(0, 644, 322, 661)    // Bottom page tab strip
            };

            TestAssert.True(VisioAxControl.IsPointInsideCanvas(400, 300, 984, 661, childRects), "Center canvas point must be accepted.");
            TestAssert.False(VisioAxControl.IsPointInsideCanvas(975, 200, 984, 661, childRects), "Point over vertical scrollbar must be excluded.");
            TestAssert.False(VisioAxControl.IsPointInsideCanvas(500, 650, 984, 661, childRects), "Point over horizontal scrollbar must be excluded.");
            TestAssert.False(VisioAxControl.IsPointInsideCanvas(100, 650, 984, 661, childRects), "Point over page tab strip must be excluded.");
            TestAssert.False(VisioAxControl.IsPointInsideCanvas(-1, 100, 984, 661, childRects), "Out-of-bounds negative point must be excluded.");
            TestAssert.False(VisioAxControl.IsPointInsideCanvas(984, 100, 984, 661, childRects), "Point on right exclusive edge must be excluded.");
        }

        public static void VerifyDiagramExportPdfAndPng()
        {
            // 1. Export pixel sizing & oversized clamping
            (int normW, int normH) = DiagramExporter.ComputeExportPixelSize(800, 600, 2.0);
            TestAssert.Equal(1600, normW, "Normal 2x width mismatch.");
            TestAssert.Equal(1200, normH, "Normal 2x height mismatch.");

            (int clampedW, int clampedH) = DiagramExporter.ComputeExportPixelSize(12000, 8000, 2.0);
            TestAssert.True(clampedW <= DiagramExporter.MaxPixelEdge, $"Clamped width exceeded max edge: {clampedW}");
            TestAssert.True(clampedH <= DiagramExporter.MaxPixelEdge, $"Clamped height exceeded max edge: {clampedH}");
            TestAssert.True((long)clampedW * clampedH <= DiagramExporter.MaxTotalPixels, "Clamped area exceeded max pixel budget.");
            TestAssert.Equal(4096, clampedW, "Expected longest edge to clamp to MaxPixelEdge.");

            // 2. Sanitization & reserved device names & deduplication
            TestAssert.Equal("A_B_C", DiagramExporter.SanitizeFileNameSegment("A:B/C", "fallback"));
            TestAssert.Equal("_CON", DiagramExporter.SanitizeFileNameSegment("CON", "fallback"));
            TestAssert.Equal("_NUL.png", DiagramExporter.SanitizeFileNameSegment("NUL.png", "fallback"));
            TestAssert.Equal("fallback", DiagramExporter.SanitizeFileNameSegment("   ...  ", "fallback"));

            using (TempTestDirectory tempDir = new TempTestDirectory("ExportPdfPng"))
            {
                List<string> paths = DiagramExporter.BuildPagePngFilePaths(
                    tempDir.RootPath,
                    @"C:\docs\arch.vsdx",
                    new[] { "Intro", "Intro", "A/B" });
                TestAssert.Equal(3, paths.Count);
                TestAssert.Equal("arch_01_Intro.png", Path.GetFileName(paths[0]));
                TestAssert.Equal("arch_02_Intro.png", Path.GetFileName(paths[1]));
                TestAssert.Equal("arch_03_A_B.png", Path.GetFileName(paths[2]));

                List<string> dupPaths = DiagramExporter.BuildPagePngFilePaths(
                    tempDir.RootPath,
                    @"C:\docs\arch.vsdx",
                    new[] { "Same", "Same" });
                TestAssert.False(string.Equals(dupPaths[0], dupPaths[1], StringComparison.OrdinalIgnoreCase), "Duplicate page names must not collide.");

                // 3. Zlib RFC 1950 header, Deflate round-trip, and Adler-32 trailer
                byte[] sampleRaw = Encoding.ASCII.GetBytes("EddxViewer-PDF-Zlib-RoundTrip-0123456789ABCDEF");
                byte[] zlib = DiagramPdfWriter.CompressZlib(sampleRaw);
                TestAssert.True(zlib.Length >= 8, "Zlib output too short.");
                TestAssert.Equal((byte)0x78, zlib[0], "Invalid zlib CMF byte.");
                TestAssert.Equal((byte)0x9C, zlib[1], "Invalid zlib FLG byte.");

                using (var rawStream = new MemoryStream(zlib, 2, zlib.Length - 6))
                using (var inflate = new DeflateStream(rawStream, CompressionMode.Decompress))
                using (var restored = new MemoryStream())
                {
                    inflate.CopyTo(restored);
                    byte[] restoredBytes = restored.ToArray();
                    TestAssert.Equal(sampleRaw.Length, restoredBytes.Length, "Zlib round-trip length mismatch.");
                    for (int i = 0; i < sampleRaw.Length; i++)
                    {
                        TestAssert.Equal(sampleRaw[i], restoredBytes[i], $"Zlib round-trip mismatch at byte {i}.");
                    }
                }

                // Verify Adler-32 trailer matches restored bytes
                uint s1 = 1;
                uint s2 = 0;
                for (int i = 0; i < sampleRaw.Length; i++)
                {
                    s1 = (s1 + sampleRaw[i]) % 65521u;
                    s2 = (s2 + s1) % 65521u;
                }
                uint expectedAdler = (s2 << 16) | s1;
                uint actualAdler =
                    ((uint)zlib[zlib.Length - 4] << 24) |
                    ((uint)zlib[zlib.Length - 3] << 16) |
                    ((uint)zlib[zlib.Length - 2] << 8) |
                    zlib[zlib.Length - 1];
                TestAssert.Equal(expectedAdler, actualAdler, "Zlib Adler-32 checksum mismatch.");

                // 4. Synthetic 2-page DiagramViewPage PNG & PDF exports
                var page1 = BuildSyntheticExportPage(0, "Flow", 120, 80, Color.FromRgb(0x25, 0x63, 0xEB));
                var page2 = BuildSyntheticExportPage(1, "Summary", 160, 100, Color.FromRgb(0x0D, 0x94, 0x88));

                string singlePng = tempDir.GetFilePath("single.png");
                DiagramExporter.ExportSinglePagePng(page1, singlePng, CancellationToken.None);
                VerifyValidNonWhitePng(singlePng);

                string batchDir = tempDir.GetFilePath("batch_png");
                List<string> writtenPngs = DiagramExporter.ExportAllPagesPng(
                    new[] { page1, page2 },
                    batchDir,
                    @"C:\docs\sample.eddx",
                    CancellationToken.None);
                TestAssert.Equal(2, writtenPngs.Count);
                VerifyValidNonWhitePng(writtenPngs[0]);
                VerifyValidNonWhitePng(writtenPngs[1]);

                string singlePdf = tempDir.GetFilePath("single.pdf");
                DiagramExporter.ExportPagesToPdf(new[] { page1 }, singlePdf, CancellationToken.None);
                VerifyValidPdf(singlePdf, expectedPageCount: 1);

                string multiPdf = tempDir.GetFilePath("multi.pdf");
                DiagramExporter.ExportPagesToPdf(new[] { page1, page2 }, multiPdf, CancellationToken.None);
                VerifyValidPdf(multiPdf, expectedPageCount: 2);
            }

            // 5. ClassicStyles.xaml exposes ToolbarDropdownItemStyle
            if (!UriParser.IsKnownScheme("pack"))
            {
                _ = System.Windows.Application.Current;
            }
            var dict = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/visio_eddx_viewer;component/Themes/ClassicStyles.xaml", UriKind.Absolute)
            };
            TestAssert.NotNull(dict["ToolbarDropdownItemStyle"], "ClassicStyles.xaml must define ToolbarDropdownItemStyle.");
        }

        public static void VerifyLazyEddxAndSinglePageEvictionPolicy()
        {
            using (var temp = new TempTestDirectory())
            {
                // 1. Corrupt unvisited page 2 must NOT fail LoadLazy, must fail on demand, and valid page 1 must re-render after eviction.
                string lazyEddx = temp.GetFilePath("lazy_test.eddx");
                SyntheticPackageBuilder.WriteZipPackage(
                    lazyEddx,
                    new Dictionary<string, string>
                    {
                        ["document.xml"] = "<Document Version=\"9.0\"><ActivePageIndex V=\"0\"/></Document>",
                        ["pages/page1.xml"] =
                            "<Page ID=\"1\" Name=\"ValidPage\">" +
                            "<PageProps><Width V=\"400\"/><Height V=\"300\"/></PageProps>" +
                            "<Shape ID=\"1\" Type=\"Rectangle\">" +
                            "<XForm><PinX V=\"100\"/><PinY V=\"100\"/><Width V=\"120\"/><Height V=\"80\"/></XForm>" +
                            "<FillFormat><FillType V=\"Solid\"/><Color V=\"#FF2563EB\"/></FillFormat>" +
                            "<Geom><MoveTo X=\"0\" Y=\"0\"/><LineTo X=\"120\" Y=\"0\"/><LineTo X=\"120\" Y=\"80\"/><LineTo X=\"0\" Y=\"80\"/><LineTo X=\"0\" Y=\"0\"/></Geom>" +
                            "</Shape></Page>",
                        ["pages/page2.xml"] = "<Page ID=\"2\" Name=\"CorruptPage\"><UNCLOSED"
                    });

                using (DiagramViewDocument doc = DiagramViewerDispatcher.Load(lazyEddx, pixelsPerDip: 1.0))
                {
                    TestAssert.Equal(2, doc.Pages.Count, "Expected 2 pages from lazy EDDX load.");
                    TestAssert.Equal("ValidPage", doc.Pages[0].Name);
                    TestAssert.Equal(400.0, doc.Pages[0].Width);
                    TestAssert.Equal(300.0, doc.Pages[0].Height);
                    TestAssert.Equal("CorruptPage", doc.Pages[1].Name);
                    TestAssert.False(doc.Pages[0].IsCached, "Page 0 must not be cached on lazy load.");
                    TestAssert.False(doc.Pages[1].IsCached, "Page 1 must not be cached on lazy load.");
                    TestAssert.True(doc.Pages[0].RetainRenderDelegate, "Lazy EDDX page must set RetainRenderDelegate=true.");
                    TestAssert.True(doc.Pages[1].RetainRenderDelegate, "Lazy EDDX page must set RetainRenderDelegate=true.");

                    DrawingGroup firstRender = doc.Pages[0].GetOrRenderDrawing();
                    TestAssert.NotNull(firstRender);
                    TestAssert.True(firstRender.IsFrozen);
                    TestAssert.True(doc.Pages[0].IsCached);
                    TestAssert.NotNull(doc.Pages[0].Render, "Lazy EDDX page must retain Render delegate after rendering.");

                    doc.Pages[0].ClearCachedDrawing();
                    TestAssert.False(doc.Pages[0].IsCached, "ClearCachedDrawing must evict cached DrawingGroup.");

                    DrawingGroup secondRender = doc.Pages[0].GetOrRenderDrawing();
                    TestAssert.NotNull(secondRender);
                    TestAssert.True(secondRender.IsFrozen);
                    TestAssert.True(doc.Pages[0].IsCached);

                    bool threwOnCorruptPage = false;
                    try
                    {
                        _ = doc.Pages[1].GetOrRenderDrawing();
                    }
                    catch (InvalidDataException)
                    {
                        threwOnCorruptPage = true;
                    }
                    TestAssert.True(threwOnCorruptPage, "Opening corrupt EDDX page 2 on demand must throw InvalidDataException.");
                }

                // 2. WpfDiagramSession must keep only the active page cached, evict others immediately on switch,
                //    and DiagramExporter.RenderPageToBitmap must not cache inactive pages.
                string validEddx = temp.GetFilePath("eviction_test.eddx");
                SyntheticPackageBuilder.WriteZipPackage(
                    validEddx,
                    new Dictionary<string, string>
                    {
                        ["document.xml"] = "<Document Version=\"9.0\"><ActivePageIndex V=\"0\"/></Document>",
                        ["pages/page1.xml"] =
                            "<Page ID=\"1\" Name=\"First\">" +
                            "<PageProps><Width V=\"300\"/><Height V=\"200\"/></PageProps>" +
                            "<Shape ID=\"1\" Type=\"Rectangle\">" +
                            "<XForm><PinX V=\"100\"/><PinY V=\"80\"/><Width V=\"100\"/><Height V=\"60\"/></XForm>" +
                            "<FillFormat><FillType V=\"Solid\"/><Color V=\"#FF10B981\"/></FillFormat>" +
                            "<Geom><MoveTo X=\"0\" Y=\"0\"/><LineTo X=\"100\" Y=\"0\"/><LineTo X=\"100\" Y=\"60\"/><LineTo X=\"0\" Y=\"60\"/><LineTo X=\"0\" Y=\"0\"/></Geom>" +
                            "</Shape></Page>",
                        ["pages/page2.xml"] =
                            "<Page ID=\"2\" Name=\"Second\">" +
                            "<PageProps><Width V=\"320\"/><Height V=\"220\"/></PageProps>" +
                            "<Shape ID=\"2\" Type=\"Rectangle\">" +
                            "<XForm><PinX V=\"110\"/><PinY V=\"90\"/><Width V=\"120\"/><Height V=\"70\"/></XForm>" +
                            "<FillFormat><FillType V=\"Solid\"/><Color V=\"#FFF59E0B\"/></FillFormat>" +
                            "<Geom><MoveTo X=\"0\" Y=\"0\"/><LineTo X=\"120\" Y=\"0\"/><LineTo X=\"120\" Y=\"70\"/><LineTo X=\"0\" Y=\"70\"/><LineTo X=\"0\" Y=\"0\"/></Geom>" +
                            "</Shape></Page>"
                    });

                using (DiagramViewDocument doc = DiagramViewerDispatcher.Load(validEddx, pixelsPerDip: 1.0))
                using (var worker = new StaRenderWorker())
                {
                    var host = new VectorDiagramHost();
                    var pageSurface = new Border();
                    var viewport = new DiagramViewportController(new Grid(), pageSurface, new ScaleTransform(), new TranslateTransform());
                    using (var session = new WpfDiagramSession(doc, host, pageSurface, viewport, worker))
                    {
                        session.ActivateHost();

                        object prepared0 = RunWithDispatcherPump(session.PreparePageAsync(0, CancellationToken.None));
                        TestAssert.False(doc.Pages[0].IsCached, "PreparePageAsync must not cache before ApplyPage.");
                        TestAssert.True(session.ApplyPage(0, prepared0));
                        TestAssert.True(doc.Pages[0].IsCached, "Active page 0 must be cached after ApplyPage.");
                        TestAssert.False(doc.Pages[1].IsCached, "Inactive page 1 must remain uncached.");

                        object prepared1 = RunWithDispatcherPump(session.PreparePageAsync(1, CancellationToken.None));
                        TestAssert.False(doc.Pages[1].IsCached, "PreparePageAsync must not cache page 1 before ApplyPage.");
                        TestAssert.True(session.ApplyPage(1, prepared1));
                        TestAssert.False(doc.Pages[0].IsCached, "Previous page 0 must be immediately evicted when switching to page 1.");
                        TestAssert.True(doc.Pages[1].IsCached, "Active page 1 must be cached after ApplyPage.");

                        prepared0 = RunWithDispatcherPump(session.PreparePageAsync(0, CancellationToken.None));
                        TestAssert.True(session.ApplyPage(0, prepared0));
                        TestAssert.True(doc.Pages[0].IsCached, "Page 0 must re-render and be cached on revisit.");
                        TestAssert.False(doc.Pages[1].IsCached, "Previous page 1 must be immediately evicted when switching back to page 0.");

                        RenderTargetBitmap exportedInactive = DiagramExporter.RenderPageToBitmap(doc.Pages[1], targetScale: 1.0);
                        TestAssert.NotNull(exportedInactive);
                        TestAssert.True(exportedInactive.PixelWidth > 0 && exportedInactive.PixelHeight > 0);
                        TestAssert.False(doc.Pages[1].IsCached, "Exporting inactive page 1 must not leave it cached.");
                        TestAssert.True(doc.Pages[0].IsCached, "Exporting inactive page 1 must keep active page 0 cached.");
                    }
                }
            }
        }

        private static T RunWithDispatcherPump<T>(Task<T> task)
        {
            if (task.IsCompleted)
                return task.GetAwaiter().GetResult();

            var frame = new DispatcherFrame();
            _ = task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            return task.GetAwaiter().GetResult();
        }

        private static DiagramViewPage BuildSyntheticExportPage(int index, string name, double width, double height, Color fillColor)
        {
            return new DiagramViewPage
            {
                Index = index,
                Name = name,
                Width = width,
                Height = height,
                Render = () =>
                {
                    var dg = new DrawingGroup();
                    using (DrawingContext dc = dg.Open())
                    {
                        var brush = new SolidColorBrush(fillColor);
                        brush.Freeze();
                        dc.DrawRectangle(brush, null, new Rect(10, 10, width - 20, height - 20));
                    }
                    return dg;
                }
            };
        }

        private static void VerifyValidNonWhitePng(string pngPath)
        {
            TestAssert.True(File.Exists(pngPath), $"Expected PNG file at {pngPath}");
            byte[] bytes = File.ReadAllBytes(pngPath);
            TestAssert.True(bytes.Length > 32, $"PNG file too small: {pngPath}");
            byte[] sig = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            for (int i = 0; i < sig.Length; i++)
            {
                TestAssert.Equal(sig[i], bytes[i], $"Invalid PNG signature byte {i} in {pngPath}");
            }

            using (var ms = new MemoryStream(bytes))
            {
                var decoder = new PngBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                TestAssert.Equal(1, decoder.Frames.Count);
                BitmapSource frame = decoder.Frames[0];
                var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
                int stride = converted.PixelWidth * 4;
                byte[] pixels = new byte[stride * converted.PixelHeight];
                converted.CopyPixels(pixels, stride, 0);

                bool hasNonWhite = false;
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    if (pixels[i] < 250 || pixels[i + 1] < 250 || pixels[i + 2] < 250)
                    {
                        hasNonWhite = true;
                        break;
                    }
                }
                TestAssert.True(hasNonWhite, $"Exported PNG appears completely white: {pngPath}");
            }
        }

        private static void VerifyValidPdf(string pdfPath, int expectedPageCount)
        {
            TestAssert.True(File.Exists(pdfPath), $"Expected PDF file at {pdfPath}");
            byte[] bytes = File.ReadAllBytes(pdfPath);
            string text = Encoding.GetEncoding(28591).GetString(bytes);
            TestAssert.True(text.StartsWith("%PDF-1.4\n", StringComparison.Ordinal), "PDF must begin with %PDF-1.4 header.");
            TestAssert.Contains($"/Count {expectedPageCount}", text, StringComparison.Ordinal, "PDF /Count mismatch.");
            TestAssert.Contains("/MediaBox", text, StringComparison.Ordinal, "PDF must contain /MediaBox.");
            TestAssert.Contains("\nxref\n", text, StringComparison.Ordinal, "PDF must contain xref table.");
            TestAssert.True(text.EndsWith("%%EOF\n", StringComparison.Ordinal), "PDF must end with %%EOF.");
        }

        private static EddxShape BuildConnectorShape(string id, double x1, double y1, double x2, double y2)
        {
            EddxShape shape = new EddxShape
            {
                Id = id,
                Type = "ConnectLine",
                HasConPoints = false,
                Transform = new EddxTransform { Width = Math.Abs(x2 - x1), Height = Math.Abs(y2 - y1) },
                Line = new EddxLine
                {
                    Weight = 1.2,
                    Fill = new EddxFill { Type = "Solid", Color = "#FF1E293B" }
                }
            };

            EddxGeometry geom = new EddxGeometry { NoFill = true, NoLine = false, Closed = false };
            geom.Commands.Add(new EddxPathCommand { Kind = PathCommandKind.MoveTo, X = x1, Y = y1 });
            geom.Commands.Add(new EddxPathCommand { Kind = PathCommandKind.LineTo, X = x2, Y = y2 });
            shape.Geometries.Add(geom);
            return shape;
        }
    }
}
