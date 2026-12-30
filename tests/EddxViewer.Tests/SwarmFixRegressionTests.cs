using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms.Integration;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using EddxViewer.Models;
using EddxViewer.Parsing;
using EddxViewer.Rendering;
using EddxViewer.Shared;
using EddxViewer.UI;
using EddxViewer.Viewers;
using EddxViewer.Viewers.Vsdx;

namespace EddxViewer.Tests
{
    internal static class SwarmFixRegressionTests
    {
        public static void VerifyPackageLoadBudgetOversizedRasterPageBoundsIsolationAndNumbers()
        {
            // 1. NumberParser: reject thousands separators ("1,5" != 15), round-before-range in ParseInt
            TestAssert.EqualApprox(-1.0, NumberParser.ParseDouble("1,5", -1.0), 1e-9, "\"1,5\" must NOT be parsed as 15.");
            TestAssert.EqualApprox(-1.0, NumberParser.ParseDouble("10,20", -1.0), 1e-9, "\"10,20\" must NOT be parsed as 1020.");
            TestAssert.EqualApprox(1.5, NumberParser.ParseDouble("1.5", -1.0), 1e-9, "\"1.5\" must parse as 1.5.");
            TestAssert.EqualApprox(-1.0, EddxParser.ParseDouble("1,5", -1.0), 1e-9, "EddxParser.ParseDouble must delegate to NumberParser without AllowThousands.");
            TestAssert.Equal(-1, NumberParser.ParseInt("2147483647.6", -1), "ParseInt must reject values rounding above int.MaxValue.");
            TestAssert.Equal(-1, NumberParser.ParseInt("-2147483648.6", -1), "ParseInt must reject values rounding below int.MinValue.");
            TestAssert.Equal(42, NumberParser.ParseInt("42.4", -1), "ParseInt must round valid finite doubles.");

            // 2. Oversized PNG header (> 64 megapixels) rejected before full decode; valid 1x1 PNG still works
            byte[] oversizedPng = BuildMinimalPngBytes(width: 10000, height: 10000);
            ImageSource rejected = MediaDecoder.DecodeImageCached(oversizedPng);
            TestAssert.Null(rejected, "Oversized 10000x10000 (100MP) PNG header must be rejected by MediaDecoder.");

            byte[] valid1x1Png = BuildValid1x1PngBytes();
            ImageSource decodedValid = MediaDecoder.DecodeImageCached(valid1x1Png);
            TestAssert.NotNull(decodedValid, "Valid 1x1 PNG must still decode cleanly.");
            TestAssert.True(decodedValid.IsFrozen, "Decoded valid PNG must be frozen.");

            using (TempTestDirectory tempDir = new TempTestDirectory("PkgFixes"))
            {
                // 3. Per-document ZIP budget: entry count cap and total byte budget across many entries
                string manyEntriesEddx = tempDir.GetFilePath("many_entries.eddx");
                var manyEntries = new Dictionary<string, string>
                {
                    ["document.xml"] = "<Document Version=\"12.0\"/>",
                    ["pages/page1.xml"] = "<Page ID=\"1\" Name=\"P1\"><PageProps><Width V=\"400\"/><Height V=\"300\"/></PageProps></Page>"
                };
                for (int i = 0; i < 40; i++)
                {
                    manyEntries["extra/f" + i + ".txt"] = new string('A', 256);
                }
                SyntheticPackageBuilder.WriteZipPackage(manyEntriesEddx, manyEntries);

                using (PackageLoadBudget.BeginScope(new PackageLoadBudget(maxTotalBytes: 1024 * 1024, maxEntryCount: 10)))
                {
                    InvalidDataException countEx = TestAssert.Throws<InvalidDataException>(
                        () => EddxParser.Load(manyEntriesEddx),
                        "EddxParser.Load must throw InvalidDataException when archive exceeds PackageLoadBudget.MaxEntryCount.");
                    TestAssert.True(
                        PackageLoadBudget.IsBudgetExceededException(countEx),
                        "Entry count overflow exception must be tagged as budget exceeded.");
                }

                string multiPayloadEddx = tempDir.GetFilePath("budget_bytes.eddx");
                string filler = new string('X', 2000);
                SyntheticPackageBuilder.WriteZipPackage(
                    multiPayloadEddx,
                    new Dictionary<string, string>
                    {
                        ["document.xml"] = "<Document Version=\"12.0\"/>",
                        ["pages/page1.xml"] = "<Page ID=\"1\" Name=\"P1\"><PageProps><Width V=\"400\"/><Height V=\"300\"/></PageProps><!-- " + filler + " --></Page>",
                        ["pages/page2.xml"] = "<Page ID=\"2\" Name=\"P2\"><PageProps><Width V=\"400\"/><Height V=\"300\"/></PageProps><!-- " + filler + " --></Page>",
                        ["pages/page3.xml"] = "<Page ID=\"3\" Name=\"P3\"><PageProps><Width V=\"400\"/><Height V=\"300\"/></PageProps><!-- " + filler + " --></Page>"
                    });

                using (PackageLoadBudget.BeginScope(new PackageLoadBudget(maxTotalBytes: 3000, maxEntryCount: 100)))
                {
                    InvalidDataException byteEx = TestAssert.Throws<InvalidDataException>(
                        () => EddxParser.Load(multiPayloadEddx),
                        "EddxParser.Load must throw InvalidDataException when cumulative XML bytes exceed PackageLoadBudget.");
                    TestAssert.True(
                        PackageLoadBudget.IsBudgetExceededException(byteEx),
                        "Total byte budget overflow must propagate and not be swallowed by per-page isolation.");
                }

                // 4. VSDX PageWidth=1e307 clamped + EDDX PageWidth=1e8 clamped
                string hugeVsdx = tempDir.GetFilePath("huge_page.vsdx");
                SyntheticPackageBuilder.WriteZipPackage(
                    hugeVsdx,
                    new Dictionary<string, string>
                    {
                        ["_rels/.rels"] =
                            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                            "<Relationship Id=\"rId1\" Type=\"http://schemas.microsoft.com/visio/2010/relationships/document\" Target=\"visio/document.xml\"/>" +
                            "</Relationships>",
                        ["visio/document.xml"] = "<VisioDocument xmlns=\"http://schemas.microsoft.com/office/visio/2012/main\"/>",
                        ["visio/_rels/document.xml.rels"] =
                            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                            "<Relationship Id=\"rId1\" Type=\"http://schemas.microsoft.com/visio/2010/relationships/pages\" Target=\"pages/pages.xml\"/>" +
                            "</Relationships>",
                        ["visio/pages/pages.xml"] =
                            "<Pages xmlns=\"http://schemas.microsoft.com/office/visio/2012/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
                            "<Page ID=\"0\" NameU=\"HugePage\" Name=\"HugePage\">" +
                            "<PageSheet><Cell N=\"PageWidth\" V=\"1e307\"/><Cell N=\"PageHeight\" V=\"1e307\"/></PageSheet>" +
                            "<Rel r:id=\"rId1\"/>" +
                            "</Page></Pages>",
                        ["visio/pages/_rels/pages.xml.rels"] =
                            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                            "<Relationship Id=\"rId1\" Type=\"http://schemas.microsoft.com/visio/2010/relationships/page\" Target=\"page1.xml\"/>" +
                            "</Relationships>",
                        ["visio/pages/page1.xml"] = "<PageContents xmlns=\"http://schemas.microsoft.com/office/visio/2012/main\"><Shapes/></PageContents>"
                    });

                VsdxDocument vsdxDoc = VsdxParser.Load(hugeVsdx);
                TestAssert.Equal(1, vsdxDoc.Pages.Count);
                TestAssert.EqualApprox(11.0, vsdxDoc.Pages[0].WidthInches, 1e-6, "VSDX PageWidth=1e307 must fall back to default 11.0 in.");
                TestAssert.EqualApprox(8.5, vsdxDoc.Pages[0].HeightInches, 1e-6, "VSDX PageHeight=1e307 must fall back to default 8.5 in.");

                string hugeEddx = tempDir.GetFilePath("huge_page.eddx");
                SyntheticPackageBuilder.WriteZipPackage(
                    hugeEddx,
                    new Dictionary<string, string>
                    {
                        ["document.xml"] = "<Document Version=\"12.0\"/>",
                        ["pages/page1.xml"] = "<Page ID=\"1\" Name=\"HugeEddx\"><PageProps><Width V=\"1e8\"/><Height V=\"1e8\"/></PageProps></Page>"
                    });

                EddxDocument eddxDoc = EddxParser.Load(hugeEddx);
                TestAssert.Equal(1, eddxDoc.Pages.Count);
                TestAssert.EqualApprox(793.701, eddxDoc.Pages[0].Width, 1e-3, "EDDX Width=1e8 must fall back to default 793.701 DIP.");
                TestAssert.EqualApprox(1122.52, eddxDoc.Pages[0].Height, 1e-2, "EDDX Height=1e8 must fall back to default 1122.52 DIP.");

                // 5. Per-page error isolation: one bad page skipped; all bad pages throws InvalidDataException
                string partialBadEddx = tempDir.GetFilePath("partial_bad.eddx");
                SyntheticPackageBuilder.WriteZipPackage(
                    partialBadEddx,
                    new Dictionary<string, string>
                    {
                        ["document.xml"] = "<Document Version=\"12.0\"/>",
                        ["pages/page1.xml"] = "<Page><UNCLOSED",
                        ["pages/page2.xml"] = "<Page ID=\"2\" Name=\"GoodPage\"><PageProps><Width V=\"600\"/><Height V=\"400\"/></PageProps></Page>"
                    });

                EddxDocument partialDoc = EddxParser.Load(partialBadEddx);
                TestAssert.Equal(1, partialDoc.Pages.Count, "Corrupt page1.xml must be skipped while valid page2.xml loads.");
                TestAssert.Equal("GoodPage", partialDoc.Pages[0].Name);

                string allBadEddx = tempDir.GetFilePath("all_bad.eddx");
                SyntheticPackageBuilder.WriteZipPackage(
                    allBadEddx,
                    new Dictionary<string, string>
                    {
                        ["document.xml"] = "<Document Version=\"12.0\"/>",
                        ["pages/page1.xml"] = "<Page><BROKEN"
                    });

                TestAssert.Throws<InvalidDataException>(
                    () => EddxParser.Load(allBadEddx),
                    "EDDX document where all candidate pages fail must throw InvalidDataException.");
            }
        }

        public static void VerifyRenderSafetyGanttEdChartWatermarkAndSvgGuards()
        {
            // 1. Gantt narrow column (cw between padL+2 and padL+4) + extreme DateStart/DateEnd near DateTime.MaxValue
            EddxPage ganttPage = new EddxPage { Width = 600, Height = 400 };
            EddxGanttData gantt = new EddxGanttData
            {
                DateStart = 2958464.0, // 9999-12-30 (1 day before DateTime.MaxValue)
                DateEnd = 2958999.0,   // Beyond DateTime.MaxValue
                HeaderHeight = 40.0,
                RowHeight = 24.0
            };
            gantt.Columns.Add(new EddxGanttColumn { Name = "Name", Title = "Task", Width = 5.0, Visible = true });
            gantt.Columns.Add(new EddxGanttColumn { Name = "Start", Title = "S", Width = 3.0, Visible = true });
            gantt.Tasks.Add(new EddxGanttTask
            {
                Id = 1,
                Name = "NarrowColTask",
                Level = 2,
                Start = 2958464.0,
                Finish = 2958465.0
            });

            ganttPage.Shapes.Add(new EddxShape
            {
                Id = "g1",
                Type = "Gantt",
                Gantt = gantt,
                Transform = new EddxTransform { Width = 500, Height = 300, GPinX = 250, GPinY = 150, LocPinX = 250, LocPinY = 150 }
            });

            DrawingGroup ganttDg = WpfDiagramRenderer.RenderPage(ganttPage, 1.0);
            TestAssert.NotNull(ganttDg, "Gantt with narrow column and MaxValue-adjacent dates must render without throwing.");

            // 2. EdChartRenderer with NaN/Infinity bounds and values
            EddxPage chartPage = new EddxPage { Width = 400, Height = 300 };
            EddxChartData chart = new EddxChartData
            {
                MainType = "column",
                HasYMin = true,
                YMin = double.NaN,
                HasYMax = true,
                YMax = double.PositiveInfinity,
                YInterval = double.NaN
            };
            chart.Categories.Add("A");
            chart.Categories.Add("B");
            EddxChartSeries series = new EddxChartSeries { Name = "S1" };
            series.Values.Add(double.NaN);
            series.Values.Add(double.PositiveInfinity);
            chart.Series.Add(series);

            chartPage.Shapes.Add(new EddxShape
            {
                Id = "c1",
                Type = "Chart",
                Chart = chart,
                Transform = new EddxTransform { Width = 320, Height = 220, GPinX = 200, GPinY = 150, LocPinX = 160, LocPinY = 110 }
            });

            DrawingGroup chartDg = WpfDiagramRenderer.RenderPage(chartPage, 1.0);
            TestAssert.NotNull(chartDg, "EdChart with NaN/Infinity values must render safely.");

            // 3. Watermark tile DoS cap on huge page
            EddxPage wmPage = new EddxPage
            {
                Width = 100000,
                Height = 100000,
                Watermark = new EddxWatermark
                {
                    Type = "Text",
                    Text = "CONFIDENTIAL",
                    Tile = true,
                    FontSize = 18.0,
                    Transparency = 75.0
                }
            };

            Stopwatch wmSw = Stopwatch.StartNew();
            DrawingGroup wmDg = WpfDiagramRenderer.RenderPage(wmPage, 1.0);
            wmSw.Stop();
            TestAssert.NotNull(wmDg);
            TestAssert.True(wmSw.ElapsedMilliseconds < 5000, $"Huge tiled watermark took too long: {wmSw.ElapsedMilliseconds} ms.");
            int wmGlyphs = CountDrawingsRecursive(wmDg, d => d is GlyphRunDrawing);
            TestAssert.True(wmGlyphs > 0 && wmGlyphs <= 2000, $"Watermark tile count must be bounded (1..2000), actual={wmGlyphs}.");

            // 4. SVG <use> billion-laughs fan-out and cycle guards
            string billionLaughsSvg =
                "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"100\" height=\"100\">" +
                "<defs>" +
                "<rect id=\"l0\" x=\"0\" y=\"0\" width=\"5\" height=\"5\" fill=\"#ff0000\"/>" +
                "<g id=\"l1\"><use href=\"#l0\"/><use href=\"#l0\"/><use href=\"#l0\"/><use href=\"#l0\"/></g>" +
                "<g id=\"l2\"><use href=\"#l1\"/><use href=\"#l1\"/><use href=\"#l1\"/><use href=\"#l1\"/></g>" +
                "<g id=\"l3\"><use href=\"#l2\"/><use href=\"#l2\"/><use href=\"#l2\"/><use href=\"#l2\"/></g>" +
                "<g id=\"l4\"><use href=\"#l3\"/><use href=\"#l3\"/><use href=\"#l3\"/><use href=\"#l3\"/></g>" +
                "<g id=\"l5\"><use href=\"#l4\"/><use href=\"#l4\"/><use href=\"#l4\"/><use href=\"#l4\"/></g>" +
                "<g id=\"l6\"><use href=\"#l5\"/><use href=\"#l5\"/><use href=\"#l5\"/><use href=\"#l5\"/></g>" +
                "<g id=\"l7\"><use href=\"#l6\"/><use href=\"#l6\"/><use href=\"#l6\"/><use href=\"#l6\"/></g>" +
                "<g id=\"l8\"><use href=\"#l7\"/><use href=\"#l7\"/><use href=\"#l7\"/><use href=\"#l7\"/></g>" +
                "<g id=\"l9\"><use href=\"#l8\"/><use href=\"#l8\"/><use href=\"#l8\"/><use href=\"#l8\"/></g>" +
                "</defs>" +
                "<use href=\"#l9\"/>" +
                "</svg>";

            Stopwatch svgSw = Stopwatch.StartNew();
            DrawingImage fanOutImg = SvgDrawingDecoder.TryDecodeSvgToDrawingImage(Encoding.UTF8.GetBytes(billionLaughsSvg));
            svgSw.Stop();
            TestAssert.NotNull(fanOutImg, "Bounded SVG <use> fan-out should degrade cleanly to a frozen DrawingImage.");
            TestAssert.True(fanOutImg.IsFrozen, "Decoded SVG DrawingImage must be frozen.");
            TestAssert.True(svgSw.ElapsedMilliseconds < 5000, $"SVG <use> fan-out decode exceeded 5s ({svgSw.ElapsedMilliseconds} ms).");

            string cyclicSvg =
                "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"100\" height=\"100\">" +
                "<defs>" +
                "<g id=\"a\"><rect x=\"0\" y=\"0\" width=\"10\" height=\"10\" fill=\"#00ff00\"/><use href=\"#b\"/></g>" +
                "<g id=\"b\"><use href=\"#a\"/></g>" +
                "</defs>" +
                "<use href=\"#a\"/>" +
                "</svg>";

            DrawingImage cyclicImg = SvgDrawingDecoder.TryDecodeSvgToDrawingImage(Encoding.UTF8.GetBytes(cyclicSvg));
            TestAssert.NotNull(cyclicImg, "Cyclic SVG <use> must terminate cleanly without hanging.");
            TestAssert.True(cyclicImg.IsFrozen);
        }

        public static void VerifyRenderPerfCachesByteBudgetAndNegativeCaching()
        {
            // 1. Byte-weighted LruCache eviction & oversized item rejection
            var weighted = new LruCache<string, byte[]>(capacity: 100, maxTotalWeight: 1000, weightSelector: b => b.Length);
            weighted.Set("a", new byte[400]);
            weighted.Set("b", new byte[400]);
            TestAssert.Equal(800L, weighted.TotalWeight);
            weighted.Set("c", new byte[400]); // Must evict "a"
            TestAssert.Equal(800L, weighted.TotalWeight);
            TestAssert.False(weighted.TryGetValue("a", out _), "Byte-weighted LRU must evict oldest entry when maxTotalWeight exceeded.");
            TestAssert.True(weighted.TryGetValue("b", out _));
            TestAssert.True(weighted.TryGetValue("c", out _));

            weighted.Set("tooBig", new byte[2000]);
            TestAssert.False(weighted.TryGetValue("tooBig", out _), "Item exceeding maxTotalWeight must not be cached.");
            TestAssert.Equal(800L, weighted.TotalWeight);

            // 2. RenderResourceCache negative decode caching + byte accounting + ClearDocumentCaches
            RenderResourceCache.ClearDocumentCaches();
            byte[] badPayload = Encoding.ASCII.GetBytes("not-a-valid-image-payload-12345");
            int badDecodeCalls = 0;
            ImageSource r1 = RenderResourceCache.GetOrAddImage(badPayload, _ => { badDecodeCalls++; return null; });
            ImageSource r2 = RenderResourceCache.GetOrAddImage(badPayload, _ => { badDecodeCalls++; return null; });
            TestAssert.Null(r1);
            TestAssert.Null(r2);
            TestAssert.Equal(1, badDecodeCalls, "RenderResourceCache.GetOrAddImage must cache negative decode results.");

            // Identity-cached SHA-256 returns same hash string without recomputing
            string h1 = RenderResourceCache.GetCachedSha256Hex(badPayload);
            string h2 = RenderResourceCache.GetCachedSha256Hex(badPayload);
            TestAssert.Same(h1, h2, "GetCachedSha256Hex must return cached string instance for identical byte[] reference.");

            // Frozen brush/pen caches
            Pen dp1 = RenderResourceCache.GetFrozenDashedPen(Colors.Navy, 2.0, new[] { 4.0, 2.0 });
            Pen dp2 = RenderResourceCache.GetFrozenDashedPen(Colors.Navy, 2.0, new[] { 4.0, 2.0 });
            TestAssert.True(dp1.IsFrozen);
            TestAssert.Same(dp1, dp2, "GetFrozenDashedPen must reuse frozen instance for identical parameters.");

            EddxFill gradFill = new EddxFill { Type = "Gradient", GradientType = "Linear", Direction = 45, Color = "#FF112233", BackColor = "#FF445566" };
            Brush gb1 = WpfBrushPenFactory.CreateFillBrush(gradFill);
            Brush gb2 = WpfBrushPenFactory.CreateFillBrush(gradFill);
            TestAssert.NotNull(gb1);
            TestAssert.True(gb1.IsFrozen);
            TestAssert.Same(gb1, gb2, "WpfBrushPenFactory gradient cache must return same frozen brush.");

            EddxFill hatchFill = new EddxFill { Type = "Hatch", HatchStyle = 13, ForeColor = "#FF222222", BackColor = "#FFFFFFFF" };
            Brush hb1 = WpfBrushPenFactory.CreateFillBrush(hatchFill);
            Brush hb2 = WpfBrushPenFactory.CreateFillBrush(hatchFill);
            TestAssert.NotNull(hb1);
            TestAssert.True(hb1.IsFrozen);
            TestAssert.Same(hb1, hb2, "WpfBrushPenFactory hatch cache must return same frozen brush.");

            DrawingBrush vh1 = VsdxBrushFactory.CreateVisioHatchBrush(4, Colors.DarkBlue, Colors.White);
            DrawingBrush vh2 = VsdxBrushFactory.CreateVisioHatchBrush(4, Colors.DarkBlue, Colors.White);
            TestAssert.NotNull(vh1);
            TestAssert.True(vh1.IsFrozen);
            TestAssert.Same(vh1, vh2, "VsdxBrushFactory hatch cache must return same frozen brush.");

            RenderResourceCache.ClearDocumentCaches();
            TestAssert.Equal(0, RenderResourceCache.ImageCacheCount, "ClearDocumentCaches must empty ImageCache.");
            TestAssert.Equal(0L, RenderResourceCache.ImageCacheTotalBytes, "ClearDocumentCaches must reset ImageCacheTotalBytes.");
            TestAssert.Equal(128L * 1024L * 1024L, RenderResourceCache.ImageCacheMaxBytesLimit, "ImageCacheMaxBytesLimit must be 128 MB.");
            TestAssert.Equal(64L * 1024L * 1024L, WpfBrushPenFactory.AdjustedImageCacheMaxBytesLimit, "AdjustedImageCacheMaxBytesLimit must be 64 MB.");

            // TrimMemoryForBackground clears caches cleanly
            byte[] trimPayload = Encoding.ASCII.GetBytes("trim-background-cache-payload");
            _ = RenderResourceCache.GetOrAddImage(trimPayload, _ => null);
            TestAssert.Equal(1, RenderResourceCache.ImageCacheCount, "Expected entry in ImageCache prior to TrimMemoryForBackground.");
            RenderResourceCache.TrimMemoryForBackground();
            TestAssert.Equal(0, RenderResourceCache.ImageCacheCount, "TrimMemoryForBackground must empty ImageCache.");
            TestAssert.Equal(0L, RenderResourceCache.ImageCacheTotalBytes, "TrimMemoryForBackground must reset ImageCacheTotalBytes.");
        }

        public static void VerifyShellLockFreePageReleaseCancellationAndBatFilter()
        {
            // 1. DiagramViewPage.ReleaseResources must NOT block while GetOrRenderDrawing is mid-render, and late result must be dropped
            using (ManualResetEventSlim renderStarted = new ManualResetEventSlim(false))
            using (ManualResetEventSlim allowRenderFinish = new ManualResetEventSlim(false))
            {
                DiagramViewPage page = new DiagramViewPage
                {
                    Index = 0,
                    Name = "LockFreeTest",
                    Width = 100,
                    Height = 100,
                    Render = () =>
                    {
                        renderStarted.Set();
                        allowRenderFinish.Wait(TimeSpan.FromSeconds(5));
                        var dg = new DrawingGroup();
                        using (var dc = dg.Open())
                        {
                            dc.DrawRectangle(Brushes.Red, null, new Rect(0, 0, 10, 10));
                        }
                        return dg;
                    }
                };

                Task<DrawingGroup> renderTask = Task.Run(() => page.GetOrRenderDrawing());
                TestAssert.True(renderStarted.Wait(TimeSpan.FromSeconds(5)), "Worker render did not start in time.");

                // ReleaseResources must complete immediately without deadlocking/blocking on _renderLock
                Stopwatch releaseSw = Stopwatch.StartNew();
                page.ReleaseResources();
                releaseSw.Stop();
                TestAssert.True(releaseSw.ElapsedMilliseconds < 500, $"ReleaseResources blocked during active render ({releaseSw.ElapsedMilliseconds} ms).");

                allowRenderFinish.Set();
                DrawingGroup lateResult = renderTask.GetAwaiter().GetResult();
                TestAssert.Null(lateResult, "GetOrRenderDrawing must drop its result when released mid-render.");
                TestAssert.False(page.IsCached, "Released page must not report IsCached=true after late render finishes.");
            }

            // 2. StaRenderWorker.RunAsync cancellation disposes late IDisposable result
            using (StaRenderWorker worker = new StaRenderWorker())
            using (ManualResetEventSlim workStarted = new ManualResetEventSlim(false))
            using (ManualResetEventSlim allowWorkFinish = new ManualResetEventSlim(false))
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                TrackingDisposable lateDisposable = new TrackingDisposable();
                Task<TrackingDisposable> task = worker.RunAsync(() =>
                {
                    workStarted.Set();
                    allowWorkFinish.Wait(TimeSpan.FromSeconds(5));
                    return lateDisposable;
                }, cts.Token);

                TestAssert.True(workStarted.Wait(TimeSpan.FromSeconds(5)), "STA worker item did not start in time.");
                cts.Cancel();
                allowWorkFinish.Set();

                bool canceled = false;
                try
                {
                    _ = task.GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    canceled = true;
                }

                TestAssert.True(canceled, "Cancelled StaRenderWorker.RunAsync task must end in canceled state.");
                TestAssert.True(
                    lateDisposable.WaitDisposed(TimeSpan.FromSeconds(5)),
                    "Late IDisposable produced after cancellation must be disposed by StaRenderWorker.");
            }

            // 3. DiagramViewerDispatcher.Load honors pre-cancelled CancellationToken
            using (CancellationTokenSource preCanceled = new CancellationTokenSource())
            {
                preCanceled.Cancel();
                TestAssert.Throws<OperationCanceledException>(
                    () => DiagramViewerDispatcher.Load("dummy.eddx", 1.0, preCanceled.Token),
                    "DiagramViewerDispatcher.Load must throw OperationCanceledException when token is already canceled.");
            }

            // 4. Tools\sanitize_eddx.bat filters --no-pause instead of forwarding %* verbatim
            string repoRoot = RepoLocator.FindRepoRoot();
            string batPath = Path.Combine(repoRoot, "Tools", "sanitize_eddx.bat");
            string batText = File.ReadAllText(batPath);
            TestAssert.DoesNotContain("sanitize_eddx.ps1\" %*", batText, StringComparison.OrdinalIgnoreCase, "sanitize_eddx.bat must not forward raw %* (which passes --no-pause to ps1).");
            TestAssert.Contains("PS_ARGS", batText, StringComparison.Ordinal, "sanitize_eddx.bat must build filtered PS_ARGS excluding --no-pause.");
        }

        public static void VerifyVsdxDefaultManagedAndNativeTogglePolicy()
        {
            // 1. VsdxDiagramViewer.FormatName is now "VSDX" (default managed viewer, not fallback)
            var vsdxViewer = new VsdxDiagramViewer();
            TestAssert.Equal("VSDX", vsdxViewer.FormatName, "VsdxDiagramViewer.FormatName must be 'VSDX'.");

            // 2. ClassicStyles.xaml defines ToolbarToggleButtonStyle
            var dict = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/visio_eddx_viewer;component/Themes/ClassicStyles.xaml", UriKind.Absolute)
            };
            TestAssert.NotNull(dict["ToolbarToggleButtonStyle"], "ClassicStyles.xaml must define ToolbarToggleButtonStyle.");

            // 3. ShouldShowNativeVisioButton returns true only for active .vsdx sessions
            TestAssert.False(DiagramLoadCoordinator.ShouldShowNativeVisioButton(null), "Null session must hide Native button.");

            // 4. Unavailable alert messages mention VVIEWER.DLL
            string unavailableMsg = DiagramLoadCoordinator.GetNativeVisioUnavailableMessage(NativeVisioResolveKind.Unavailable);
            string only32Msg = DiagramLoadCoordinator.GetNativeVisioUnavailableMessage(NativeVisioResolveKind.UnavailableOnly32BitInstalled);
            TestAssert.Contains("VVIEWER.DLL", unavailableMsg, StringComparison.OrdinalIgnoreCase, "Unavailable message must mention VVIEWER.DLL.");
            TestAssert.Contains("VVIEWER.DLL", only32Msg, StringComparison.OrdinalIgnoreCase, "32-bit-only message must mention VVIEWER.DLL.");

            // 5. DiagramLoadCoordinator.LoadAsync defaults to managed WPF rendering for .vsdx, and handles .eddx vs .vsdx button visibility
            using (var tempDir = new TempTestDirectory("VsdxDefaultManaged"))
            {
                string vsdxPath = tempDir.GetFilePath("sample.vsdx");
                SyntheticPackageBuilder.WriteDeepNestedVsdxPackage(vsdxPath, depth: 1);

                string eddxPath = tempDir.GetFilePath("sample.eddx");
                SyntheticPackageBuilder.WriteZipPackage(
                    eddxPath,
                    new Dictionary<string, string>
                    {
                        ["document.xml"] = "<Document Version=\"12.0\"/>",
                        ["pages/page1.xml"] = "<Page ID=\"1\" Name=\"P1\"><PageProps><Width V=\"400\"/><Height V=\"300\"/></PageProps></Page>"
                    });

                var nativeHost = new WindowsFormsHost();
                var vectorHost = new VectorDiagramHost();
                var viewportGrid = new Grid();
                var pageSurface = new Grid();
                var scale = new ScaleTransform(1.0, 1.0);
                var translate = new TranslateTransform(0.0, 0.0);
                var viewport = new DiagramViewportController(viewportGrid, pageSurface, scale, translate);
                Dispatcher dispatcher = Dispatcher.CurrentDispatcher;

                using (var coordinator = new DiagramLoadCoordinator(nativeHost, vectorHost, pageSurface, viewport, dispatcher))
                {
                    // Load VSDX -> must use WpfDiagramSession by default
                    DiagramLoadResult vsdxResult = RunWithDispatcherPump(
                        coordinator.LoadAsync(
                            vsdxPath,
                            currentSession: null,
                            splashOwner: null,
                            pixelsPerDip: 1.0,
                            isCurrentRequest: () => true,
                            cancellationToken: CancellationToken.None));

                    TestAssert.True(vsdxResult.Succeeded, "LoadAsync must succeed for synthetic .vsdx.");
                    TestAssert.True(vsdxResult.ActiveSession is WpfDiagramSession, "Default .vsdx load must produce WpfDiagramSession (managed renderer).");
                    TestAssert.True(vsdxResult.ActiveSession.UsesWpfViewport, "Managed .vsdx session must use WPF viewport.");
                    TestAssert.True(DiagramLoadCoordinator.ShouldShowNativeVisioButton(vsdxResult.ActiveSession), "Active .vsdx session must show Native button.");

                    // LoadNativeVisioAsync with non-existent .vsdx must fail cleanly and preserve currentSession
                    string missingVsdx = tempDir.GetFilePath("missing.vsdx");
                    DiagramLoadResult missingResult = RunWithDispatcherPump(
                        coordinator.LoadNativeVisioAsync(
                            missingVsdx,
                            preferredPageIndex: 0,
                            currentSession: vsdxResult.ActiveSession,
                            splashOwner: null,
                            isCurrentRequest: () => true,
                            cancellationToken: CancellationToken.None));

                    TestAssert.False(missingResult.Succeeded, "LoadNativeVisioAsync must fail for missing .vsdx.");
                    TestAssert.NotNull(missingResult.LoadException, "Failed LoadNativeVisioAsync must provide LoadException.");
                    TestAssert.Same(vsdxResult.ActiveSession, missingResult.ActiveSession, "Failed LoadNativeVisioAsync must preserve currentSession.");
                    TestAssert.True(vsdxResult.ActiveSession.IsActive, "Preserved .vsdx session must remain active.");

                    // Load EDDX -> must NOT show Native button
                    DiagramLoadResult eddxResult = RunWithDispatcherPump(
                        coordinator.LoadAsync(
                            eddxPath,
                            currentSession: vsdxResult.ActiveSession,
                            splashOwner: null,
                            pixelsPerDip: 1.0,
                            isCurrentRequest: () => true,
                            cancellationToken: CancellationToken.None));

                    TestAssert.True(eddxResult.Succeeded, "LoadAsync must succeed for synthetic .eddx.");
                    TestAssert.True(eddxResult.ActiveSession is WpfDiagramSession, "EDDX load must produce WpfDiagramSession.");
                    TestAssert.False(DiagramLoadCoordinator.ShouldShowNativeVisioButton(eddxResult.ActiveSession), "Active .eddx session must hide Native button.");

                    coordinator.ReleaseSession(eddxResult.ActiveSession);
                }
            }

            // 6. Native Visio ON with preferredPageIndex == 0 must NOT jump to VSDX saved active page (e.g. Page-3)
            //    and NativeVisioSession.ActivePageIndex must reflect live ActiveX page changes immediately (no 250ms lag).
            NativeVisioResolution nativeRes = NativeVisioRegistryResolver.Resolve64Bit();
            string multiPageSavedOnPage3 = Path.Combine(RepoLocator.FindRepoRoot(), "reference", "vsdx", "vsdx_visio_connectors.vsdx");
            if (nativeRes.Kind == NativeVisioResolveKind.InProcess && File.Exists(multiPageSavedOnPage3))
            {
                var hostWindow = new Window
                {
                    Width = 640,
                    Height = 480,
                    ShowInTaskbar = false,
                    WindowStyle = WindowStyle.None,
                    AllowsTransparency = false,
                    Left = -32000,
                    Top = -32000
                };
                var nativeHost = new WindowsFormsHost();
                var vectorHost = new VectorDiagramHost();
                var viewportGrid = new Grid();
                var pageSurface = new Grid();
                var rootGrid = new Grid();
                rootGrid.Children.Add(viewportGrid);
                rootGrid.Children.Add(nativeHost);
                hostWindow.Content = rootGrid;
                var scale = new ScaleTransform(1.0, 1.0);
                var translate = new TranslateTransform(0.0, 0.0);
                var viewport = new DiagramViewportController(viewportGrid, pageSurface, scale, translate);
                Dispatcher dispatcher = Dispatcher.CurrentDispatcher;

                try
                {
                    hostWindow.Show();
                    using (var coordinator = new DiagramLoadCoordinator(nativeHost, vectorHost, pageSurface, viewport, dispatcher))
                    {
                        DiagramLoadResult nativePage0 = RunWithDispatcherPump(
                            coordinator.LoadNativeVisioAsync(
                                multiPageSavedOnPage3,
                                preferredPageIndex: 0,
                                currentSession: null,
                                splashOwner: null,
                                isCurrentRequest: () => true,
                                cancellationToken: CancellationToken.None));

                        TestAssert.True(nativePage0.Succeeded, "LoadNativeVisioAsync must succeed for vsdx_visio_connectors.vsdx.");
                        var nativeSession = nativePage0.ActiveSession as NativeVisioSession;
                        TestAssert.NotNull(nativeSession, "ActiveSession must be NativeVisioSession.");
                        TestAssert.Equal(0, nativeSession.ActivePageIndex, "Switching to Native Visio from Page 1 (index 0) must stay on index 0, not jump to saved Page-3.");

                        // Simulate user clicking a page tab directly in ActiveX (bypassing NativeVisioSession.SelectPage & 250ms poll timer)
                        var axControl = nativeHost.Child as VisioAxControl;
                        TestAssert.NotNull(axControl, "WindowsFormsHost.Child must be VisioAxControl.");
                        axControl.CurrentPageIndex = 2; // 1-based Page 2 => 0-based index 1
                        TestAssert.Equal(1, nativeSession.ActivePageIndex, "ActivePageIndex must immediately reflect live ActiveX CurrentPageIndex without waiting for 250ms poll.");
                        TestAssert.Equal(1, nativeSession.CaptureSnapshot().ActivePageZeroBased, "CaptureSnapshot must capture live ActiveX page index.");

                        // Switch back OFF to managed WPF with preserved index 1
                        DiagramLoadResult wpfBack = RunWithDispatcherPump(
                            coordinator.LoadAsync(
                                multiPageSavedOnPage3,
                                currentSession: nativeSession,
                                splashOwner: null,
                                pixelsPerDip: 1.0,
                                isCurrentRequest: () => true,
                                cancellationToken: CancellationToken.None,
                                preferredPageIndex: nativeSession.ActivePageIndex));

                        TestAssert.True(wpfBack.Succeeded, "Switching back from Native Visio to WPF must succeed.");
                        TestAssert.Equal(1, wpfBack.ActiveSession.ActivePageIndex, "Switching Native Visio OFF must preserve live page index 1.");
                        coordinator.ReleaseSession(wpfBack.ActiveSession);
                    }
                }
                finally
                {
                    hostWindow.Close();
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

        private sealed class TrackingDisposable : IDisposable
        {
            private readonly ManualResetEventSlim _disposedEvent = new ManualResetEventSlim(false);
            private int _disposedCount;

            public void Dispose()
            {
                Interlocked.Increment(ref _disposedCount);
                _disposedEvent.Set();
            }

            public bool WaitDisposed(TimeSpan timeout)
            {
                return _disposedEvent.Wait(timeout) && Volatile.Read(ref _disposedCount) > 0;
            }
        }

        private static int CountDrawingsRecursive(Drawing drawing, Func<Drawing, bool> predicate)
        {
            if (drawing == null)
                return 0;

            int count = predicate(drawing) ? 1 : 0;
            if (drawing is DrawingGroup dg)
            {
                for (int i = 0; i < dg.Children.Count; i++)
                {
                    count += CountDrawingsRecursive(dg.Children[i], predicate);
                }
            }
            return count;
        }

        private static byte[] BuildValid1x1PngBytes()
        {
            byte[] pixels = { 0xFF, 0x00, 0x00, 0xFF };
            BitmapSource bmp = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, pixels, 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using (var ms = new MemoryStream())
            {
                encoder.Save(ms);
                return ms.ToArray();
            }
        }

        private static byte[] BuildMinimalPngBytes(int width, int height)
        {
            using (var ms = new MemoryStream())
            {
                // PNG signature
                ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, 0, 8);

                // IHDR chunk (13 bytes)
                byte[] ihdrData = new byte[13];
                WriteUInt32BE(ihdrData, 0, (uint)width);
                WriteUInt32BE(ihdrData, 4, (uint)height);
                ihdrData[8] = 8;  // bit depth
                ihdrData[9] = 6;  // color type RGBA
                ihdrData[10] = 0; // compression
                ihdrData[11] = 0; // filter
                ihdrData[12] = 0; // interlace
                WritePngChunk(ms, "IHDR", ihdrData);

                // Empty IDAT + IEND (WIC DelayCreation reads IHDR before decoding pixels)
                WritePngChunk(ms, "IDAT", new byte[] { 0x78, 0x9C, 0x03, 0x00, 0x00, 0x00, 0x00, 0x01 });
                WritePngChunk(ms, "IEND", Array.Empty<byte>());
                return ms.ToArray();
            }
        }

        private static void WritePngChunk(Stream stream, string type, byte[] data)
        {
            byte[] lenBytes = new byte[4];
            WriteUInt32BE(lenBytes, 0, (uint)data.Length);
            stream.Write(lenBytes, 0, 4);

            byte[] typeBytes = Encoding.ASCII.GetBytes(type);
            stream.Write(typeBytes, 0, 4);
            if (data.Length > 0)
            {
                stream.Write(data, 0, data.Length);
            }

            uint crc = ComputeCrc32(typeBytes, data);
            byte[] crcBytes = new byte[4];
            WriteUInt32BE(crcBytes, 0, crc);
            stream.Write(crcBytes, 0, 4);
        }

        private static void WriteUInt32BE(byte[] buf, int offset, uint value)
        {
            buf[offset] = (byte)((value >> 24) & 0xFF);
            buf[offset + 1] = (byte)((value >> 16) & 0xFF);
            buf[offset + 2] = (byte)((value >> 8) & 0xFF);
            buf[offset + 3] = (byte)(value & 0xFF);
        }

        private static uint ComputeCrc32(byte[] typeBytes, byte[] data)
        {
            uint crc = 0xFFFFFFFFu;
            crc = UpdateCrc32(crc, typeBytes);
            crc = UpdateCrc32(crc, data);
            return crc ^ 0xFFFFFFFFu;
        }

        private static uint UpdateCrc32(uint crc, byte[] bytes)
        {
            for (int i = 0; i < bytes.Length; i++)
            {
                crc ^= bytes[i];
                for (int bit = 0; bit < 8; bit++)
                {
                    crc = (crc & 1u) != 0 ? (crc >> 1) ^ 0xEDB88320u : (crc >> 1);
                }
            }
            return crc;
        }
    }
}
