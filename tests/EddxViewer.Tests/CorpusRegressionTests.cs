using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media;
using EddxViewer.Models;
using EddxViewer.Parsing;
using EddxViewer.Shared;
using EddxViewer.Viewers;

namespace EddxViewer.Tests
{
    internal static class CorpusRegressionTests
    {
        private static readonly string[] PriorityCategoryKeywords =
        {
            "gantt",
            "graph-chart",
            "chart",
            "matrix",
            "table",
            "floor-plan",
            "network",
            "architecture",
            "uml",
            "er-diagram",
            "chen-erd",
            "bpmn",
            "mind",
            "org-chart",
            "timeline",
            "infographic",
            "circuit",
            "pid",
            "electrical",
            "swot",
            "presentation",
            "flowchart"
        };

        public static void VerifyAllReferenceVsdxFilesParseAndRender()
        {
            string repoRoot = RepoLocator.FindRepoRoot();
            string vsdxDir = Path.Combine(repoRoot, "reference", "vsdx");
            TestAssert.True(Directory.Exists(vsdxDir), $"Missing VSDX reference directory: {vsdxDir}");

            string[] vsdxFiles = Directory.GetFiles(vsdxDir, "*.vsdx", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            TestAssert.Equal(10, vsdxFiles.Length, "Expected all 10 reference .vsdx files in reference\\vsdx.");

            int totalPagesRendered = 0;
            foreach (string file in vsdxFiles)
            {
                using (DiagramViewDocument doc = DiagramViewerDispatcher.Load(file, pixelsPerDip: 1.25))
                {
                    TestAssert.NotNull(doc, $"Dispatcher returned null document for {file}");
                    TestAssert.True(doc.Pages.Count >= 1, $"Expected >= 1 page in {file}");

                    foreach (DiagramViewPage page in doc.Pages)
                    {
                        TestAssert.True(page.Width > 0 && !double.IsNaN(page.Width) && !double.IsInfinity(page.Width), $"Invalid page Width in {file}");
                        TestAssert.True(page.Height > 0 && !double.IsNaN(page.Height) && !double.IsInfinity(page.Height), $"Invalid page Height in {file}");

                        DrawingGroup dg = page.GetOrRenderDrawing();
                        TestAssert.NotNull(dg, $"Rendered DrawingGroup was null for {file} page {page.Name}");
                        TestAssert.True(dg.IsFrozen, $"Rendered DrawingGroup must be Frozen for {file} page {page.Name}");
                        TestAssert.True(page.RetainRenderDelegate, $"Lazy VSDX page must retain render delegate for {file} page {page.Name}");
                        TestAssert.NotNull(page.Render, $"DiagramViewPage.Render delegate must be retained after rendering {file} page {page.Name}");
                        page.ClearCachedDrawing();
                        TestAssert.False(page.IsCached, $"ClearCachedDrawing must evict cached DrawingGroup for {file} page {page.Name}");
                        TestAssert.True(dg.Bounds.Width > 0 && dg.Bounds.Height > 0, $"Empty DrawingGroup bounds for {file} page {page.Name}");
                        totalPagesRendered++;
                    }
                }
            }

            RenderResourceCache.ClearDocumentCaches();
            Console.WriteLine($"      [Corpus] VSDX: {vsdxFiles.Length} files, {totalPagesRendered} pages rendered cleanly.");
        }

        public static void VerifyStratifiedEddxCorpusFullRenderAndFullCorpusParse()
        {
            string repoRoot = RepoLocator.FindRepoRoot();
            string refDir = Path.Combine(repoRoot, "reference");
            TestAssert.True(Directory.Exists(refDir), $"Missing reference directory: {refDir}");

            string[] allEddxFiles = Directory.GetFiles(refDir, "*.eddx", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            TestAssert.True(allEddxFiles.Length >= 500, $"Expected >= 500 .eddx corpus files, found {allEddxFiles.Length}.");

            // 1. Build deterministic stratified sample (>= 75 files) covering:
            //    - All 8 top-level reference\eddx\eddx_*.eddx canonical test files
            //    - Files from every priority feature category (Gantt, EDChart, Matrix/Table, FloorPlan, UML, ERD, Network, MindMap, OrgChart, Circuit, etc.)
            //    - At least 1 representative from distinct template folders up to ~80 files
            List<string> renderSample = SelectStratifiedEddxSample(repoRoot, allEddxFiles, targetMinimumCount: 75);
            TestAssert.True(renderSample.Count >= 60, $"Stratified EDDX render sample too small: {renderSample.Count}");

            int renderedPages = 0;
            foreach (string file in renderSample)
            {
                using (DiagramViewDocument doc = DiagramViewerDispatcher.Load(file, pixelsPerDip: 1.25))
                {
                    TestAssert.NotNull(doc, $"Null DiagramViewDocument for {file}");
                    TestAssert.True(doc.Pages.Count >= 1, $"Zero pages in {file}");

                    foreach (DiagramViewPage page in doc.Pages)
                    {
                        TestAssert.True(page.Width > 0 && !double.IsNaN(page.Width) && !double.IsInfinity(page.Width), $"Invalid Width in {file}");
                        TestAssert.True(page.Height > 0 && !double.IsNaN(page.Height) && !double.IsInfinity(page.Height), $"Invalid Height in {file}");

                        DrawingGroup dg = page.GetOrRenderDrawing();
                        TestAssert.NotNull(dg, $"Null DrawingGroup for {file} page {page.Name}");
                        TestAssert.True(dg.IsFrozen, $"DrawingGroup must be Frozen for {file} page {page.Name}");
                        TestAssert.True(page.RetainRenderDelegate, $"Lazy EDDX page must retain render delegate for {file}");
                        TestAssert.NotNull(page.Render, $"Page.Render delegate must be retained after rendering {file}");
                        page.ClearCachedDrawing();
                        TestAssert.False(page.IsCached, $"ClearCachedDrawing must evict cached DrawingGroup for {file}");
                        TestAssert.True(dg.Bounds.Width > 0 && dg.Bounds.Height > 0, $"Non-positive DrawingGroup bounds for {file}");
                        renderedPages++;
                    }
                }
            }

            RenderResourceCache.ClearDocumentCaches();

            // 2. Fast full-corpus parse scan across ALL 563 .eddx files to guarantee 0 parser regressions anywhere in reference\
            int totalParsedPages = 0;
            int ganttShapesFound = 0;
            int chartShapesFound = 0;
            int tableShapesFound = 0;

            foreach (string file in allEddxFiles)
            {
                EddxDocument parsed = EddxParser.Load(file);
                TestAssert.NotNull(parsed, $"EddxParser.Load returned null for {file}");
                TestAssert.True(parsed.Pages.Count >= 1, $"EddxParser.Load produced 0 pages for {file}");
                totalParsedPages += parsed.Pages.Count;

                foreach (EddxPage p in parsed.Pages)
                {
                    CountSpecializedShapesRecursive(p.Shapes, ref ganttShapesFound, ref chartShapesFound, ref tableShapesFound);
                }
            }

            TestAssert.True(ganttShapesFound > 0, "Corpus scan expected at least one parsed Gantt shape.");
            TestAssert.True(chartShapesFound > 0, "Corpus scan expected at least one parsed EDChart shape.");
            TestAssert.True(tableShapesFound > 0, "Corpus scan expected at least one parsed Table shape.");

            Console.WriteLine(
                $"      [Corpus] EDDX Render Sample: {renderSample.Count} files ({renderedPages} pages rendered); " +
                $"Full Parse Scan: {allEddxFiles.Length} files ({totalParsedPages} pages; Gantt={ganttShapesFound}, Chart={chartShapesFound}, Table={tableShapesFound}).");
        }

        private static List<string> SelectStratifiedEddxSample(string repoRoot, string[] allEddxFiles, int targetMinimumCount)
        {
            List<string> selected = new List<string>(targetMinimumCount + 20);
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Always include all 8 canonical reference\eddx\eddx_*.eddx files
            string canonicalDir = Path.Combine(repoRoot, "reference", "eddx");
            foreach (string file in allEddxFiles)
            {
                if (string.Equals(Path.GetDirectoryName(file), canonicalDir, StringComparison.OrdinalIgnoreCase) && seen.Add(file))
                {
                    selected.Add(file);
                }
            }

            // Include up to 3 files matching each priority feature keyword
            foreach (string keyword in PriorityCategoryKeywords)
            {
                int addedForKeyword = 0;
                foreach (string file in allEddxFiles)
                {
                    if (file.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0 && seen.Add(file))
                    {
                        selected.Add(file);
                        addedForKeyword++;
                        if (addedForKeyword >= 3)
                        {
                            break;
                        }
                    }
                }
            }

            // Fill across distinct parent folders so every category directory gets representation
            HashSet<string> coveredDirs = new HashSet<string>(
                selected.Select(f => Path.GetDirectoryName(f) ?? string.Empty),
                StringComparer.OrdinalIgnoreCase);

            foreach (string file in allEddxFiles)
            {
                if (selected.Count >= targetMinimumCount)
                {
                    break;
                }

                string dir = Path.GetDirectoryName(file) ?? string.Empty;
                if (coveredDirs.Add(dir) && seen.Add(file))
                {
                    selected.Add(file);
                }
            }

            // Top up deterministically if still below targetMinimumCount
            foreach (string file in allEddxFiles)
            {
                if (selected.Count >= targetMinimumCount)
                {
                    break;
                }

                if (seen.Add(file))
                {
                    selected.Add(file);
                }
            }

            return selected;
        }

        private static void CountSpecializedShapesRecursive(
            List<EddxShape> shapes,
            ref int ganttCount,
            ref int chartCount,
            ref int tableCount)
        {
            if (shapes == null)
            {
                return;
            }

            foreach (EddxShape shape in shapes)
            {
                if (shape == null)
                {
                    continue;
                }

                if (shape.Gantt != null)
                {
                    ganttCount++;
                }

                if (shape.Chart != null)
                {
                    chartCount++;
                }

                if (shape.TableCells != null && shape.TableCells.Count > 0)
                {
                    tableCount++;
                }

                if (shape.Children != null && shape.Children.Count > 0)
                {
                    CountSpecializedShapesRecursive(shape.Children, ref ganttCount, ref chartCount, ref tableCount);
                }
            }
        }
    }
}
