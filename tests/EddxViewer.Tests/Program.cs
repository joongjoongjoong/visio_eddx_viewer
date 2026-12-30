using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;

namespace EddxViewer.Tests
{
    internal sealed class TestCaseEntry
    {
        public string Name { get; }
        public Action Body { get; }

        public TestCaseEntry(string name, Action body)
        {
            Name = name;
            Body = body;
        }
    }

    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;

            string filter = null;
            if (args != null)
            {
                foreach (string arg in args)
                {
                    if (arg != null && arg.StartsWith("--filter=", StringComparison.OrdinalIgnoreCase))
                    {
                        filter = arg.Substring("--filter=".Length).Trim();
                    }
                }
            }

            int exitCode = 1;
            Exception staThreadCrash = null;

            // Always execute on an explicit STA thread with ample stack to guarantee deterministic WPF Freezable/FormattedText behavior
            Thread staRunner = new Thread(() =>
            {
#pragma warning disable CA1031 // Top-level STA thread runner captures any fatal runner exception
                try
                {
                    exitCode = ExecuteAllTests(filter);
                }
                catch (Exception ex)
                {
                    staThreadCrash = ex;
                    exitCode = 1;
                }
#pragma warning restore CA1031
            });
            staRunner.SetApartmentState(ApartmentState.STA);
            staRunner.IsBackground = false;
            staRunner.Start();
            staRunner.Join();

            if (staThreadCrash != null)
            {
                Console.Error.WriteLine("[FATAL] Unhandled test runner exception: " + staThreadCrash);
                return 1;
            }

            return exitCode;
        }

        private static int ExecuteAllTests(string filter)
        {
            List<TestCaseEntry> tests = BuildTestRegistry();
            int passed = 0;
            int failed = 0;
            int skipped = 0;
            List<string> failureSummaries = new List<string>();

            Console.WriteLine("========================================================================");
            Console.WriteLine(" EddxViewer Automated Verification & Regression Suite (net48 / STA)");
            Console.WriteLine("========================================================================");

            Stopwatch suiteWatch = Stopwatch.StartNew();

            foreach (TestCaseEntry test in tests)
            {
                if (!string.IsNullOrEmpty(filter) &&
                    test.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    skipped++;
                    continue;
                }

                Stopwatch caseWatch = Stopwatch.StartNew();
#pragma warning disable CA1031 // Test harness intentionally catches all test exceptions to report FAIL
                try
                {
                    test.Body();
                    caseWatch.Stop();
                    passed++;
                    Console.WriteLine(
                        string.Format(
                            CultureInfo.InvariantCulture,
                            "  [PASS] {0} ({1} ms)",
                            test.Name,
                            caseWatch.ElapsedMilliseconds));
                }
                catch (Exception ex)
                {
                    caseWatch.Stop();
                    failed++;
                    Exception root = ex is System.Reflection.TargetInvocationException tie && tie.InnerException != null
                        ? tie.InnerException
                        : ex;
                    string summary = $"{test.Name}: {root.GetType().Name} - {root.Message}";
                    failureSummaries.Add(summary);
                    Console.WriteLine(
                        string.Format(
                            CultureInfo.InvariantCulture,
                            "  [FAIL] {0} ({1} ms)\n         {2}\n         {3}",
                            test.Name,
                            caseWatch.ElapsedMilliseconds,
                            summary,
                            root.StackTrace));
                }
#pragma warning restore CA1031
            }

            suiteWatch.Stop();
            Console.WriteLine("========================================================================");
            Console.WriteLine(
                string.Format(
                    CultureInfo.InvariantCulture,
                    " Summary: {0} PASSED, {1} FAILED, {2} SKIPPED (Total: {3:N2} s)",
                    passed,
                    failed,
                    skipped,
                    suiteWatch.Elapsed.TotalSeconds));
            Console.WriteLine("========================================================================");

            if (failed > 0)
            {
                Console.WriteLine(" Failures:");
                foreach (string failure in failureSummaries)
                {
                    Console.WriteLine("  - " + failure);
                }

                return 1;
            }

            return passed > 0 ? 0 : 1;
        }

        private static List<TestCaseEntry> BuildTestRegistry()
        {
            return new List<TestCaseEntry>
            {
                new TestCaseEntry("Display.HelpShortcut", DisplayTests.HelpShortcut),
                new TestCaseEntry("Display.FindAndPaper", DisplayTests.FindAndPaper),
                new TestCaseEntry("Display.SearchExamples", DisplayTests.SearchExamples),
                new TestCaseEntry(
                    "UserRule1.StrictEddxAndVsdxExtensionPolicy",
                    UserRulesAndHygieneTests.VerifyStrictEddxAndVsdxExtensionPolicy),
                new TestCaseEntry(
                    "UserRule2.VisioViewerPreservedInReferenceAndBloatRemoved",
                    UserRulesAndHygieneTests.VerifyVisioViewerBinaryPreservedInReferenceAndBloatRemoved),
                new TestCaseEntry(
                    "Maint03.SanitizeEddxPowerShellSyntaxAndContract",
                    UserRulesAndHygieneTests.VerifySanitizeEddxPowerShellScriptSyntaxAndContract),
                new TestCaseEntry(
                    "Stab01.PackageXmlHelperBlocksDtdXxeAndOversizedXml",
                    SecurityAndStabilityTests.VerifyPackageXmlHelperBlocksDtdXxeAndOversizedXml),
                new TestCaseEntry(
                    "Stab01.ZipAndGZipBombBoundedReaders",
                    SecurityAndStabilityTests.VerifyZipAndGZipBombBoundedReaders),
                new TestCaseEntry(
                    "Stab01.DibWrapperBlocks32BitClrUsedIntegerOverflow",
                    SecurityAndStabilityTests.VerifyDibWrapperBlocks32BitClrUsedIntegerOverflow),
                new TestCaseEntry(
                    "Stab02.ZipAndDiskPathTraversalDefenses",
                    SecurityAndStabilityTests.VerifyZipAndDiskPathTraversalDefenses),
                new TestCaseEntry(
                    "Stab03.NativeVisioRegistryResolverUsesHklmOnly",
                    SecurityAndStabilityTests.VerifyNativeVisioRegistryResolverUsesHklmOnly),
                new TestCaseEntry(
                    "Stab08.LargePageNumberDeepRecursionNaNGuardsAndLayerVisibility",
                    SecurityAndStabilityTests.VerifyLargePageNumberDeepRecursionNaNGuardsAndLayerVisibility),
                new TestCaseEntry(
                    "Arch06.DiagramViewPageFreezesAndUnpinsClosureMemory",
                    ArchitectureAndSharedTests.VerifyDiagramViewPageFreezesAndUnpinsClosureMemory),
                new TestCaseEntry(
                    "Arch05.ThemeStyleDeepCloneAndSiblingIsolation",
                    ArchitectureAndSharedTests.VerifyThemeStyleDeepCloneAndSiblingIsolation),
                new TestCaseEntry(
                    "Mod03.EddxEnumsSynchronization",
                    ArchitectureAndSharedTests.VerifyEddxEnumsSynchronization),
                new TestCaseEntry(
                    "Maint03.ConsistentUnicodeLineSeparatorNormalization",
                    ArchitectureAndSharedTests.VerifyConsistentUnicodeLineSeparatorNormalization),
                new TestCaseEntry(
                    "Mod01_Perf04.ColorParserLruCacheAndRenderResourceCache",
                    ArchitectureAndSharedTests.VerifyColorParserLruCacheAndRenderResourceCache),
                new TestCaseEntry(
                    "Perf03.LineJumpSpatialIndexCrossingAccuracyAndPerformance",
                    ArchitectureAndSharedTests.VerifyLineJumpSpatialIndexCrossingAccuracyAndPerformance),
                new TestCaseEntry(
                    "DimText.DimensionLineTextVisibilityAndAutoItemSizeFiltering",
                    ArchitectureAndSharedTests.VerifyDimensionLineTextVisibilityAndAutoItemSizeFiltering),
                new TestCaseEntry(
                    "TextWrap.EdrawMaxTextBlockWrapRule",
                    ArchitectureAndSharedTests.VerifyEdrawMaxTextBlockWrapRule),
                new TestCaseEntry(
                    "Mod05.AllReferenceVsdxCorpusParseAndRender",
                    CorpusRegressionTests.VerifyAllReferenceVsdxFilesParseAndRender),
                new TestCaseEntry(
                    "Mod05.StratifiedEddxCorpusFullRenderAndFull563Parse",
                    CorpusRegressionTests.VerifyStratifiedEddxCorpusFullRenderAndFullCorpusParse),
                new TestCaseEntry(
                    "SwarmPkg.BudgetMediaBoundsPageIsolationAndNumbers",
                    SwarmFixRegressionTests.VerifyPackageLoadBudgetOversizedRasterPageBoundsIsolationAndNumbers),
                new TestCaseEntry(
                    "SwarmRSafety.GanttEdChartWatermarkAndSvgGuards",
                    SwarmFixRegressionTests.VerifyRenderSafetyGanttEdChartWatermarkAndSvgGuards),
                new TestCaseEntry(
                    "SwarmRPerf.ByteWeightedNegativeAndFrozenCaches",
                    SwarmFixRegressionTests.VerifyRenderPerfCachesByteBudgetAndNegativeCaching),
                new TestCaseEntry(
                    "SwarmShell.LockFreePageReleaseCancellationAndBatFilter",
                    SwarmFixRegressionTests.VerifyShellLockFreePageReleaseCancellationAndBatFilter),
                new TestCaseEntry(
                    "TabBar.SheetTabScrollHelperAndTrapezoidTabChrome",
                    ArchitectureAndSharedTests.VerifySheetTabScrollHelperAndTrapezoidTabChrome),
                new TestCaseEntry(
                    "Controls.UnifiedViewportPolicyAndVisioCanvasHitTesting",
                    ArchitectureAndSharedTests.VerifyUnifiedViewportPolicyAndVisioCanvasHitTesting),
                new TestCaseEntry(
                    "Vsdx.ParserDrawingScaleRawVarColorsAndConnectorStyles",
                    VsdxRenderingRegressionTests.VerifyParserDrawingScaleRawVarColorsAndConnectorStyles),
                new TestCaseEntry(
                    "Vsdx.RenderingFidelityFixes",
                    VsdxRenderingRegressionTests.VerifyVsdxFidelityFixes),
                new TestCaseEntry(
                    "Vsdx.VViewerParityImprovements",
                    VsdxRenderingRegressionTests.VerifyVsdxVViewerParityImprovements),
                new TestCaseEntry(
                    "Vsdx.All50SamplesParseAndRender",
                    VsdxRenderingRegressionTests.VerifyAll50VsdxSamplesParseAndRender),
                new TestCaseEntry(
                    "Vsdx.DefaultManagedAndNativeTogglePolicy",
                    SwarmFixRegressionTests.VerifyVsdxDefaultManagedAndNativeTogglePolicy),
                new TestCaseEntry(
                    "Vsdx.LazyPerPageLoadingSkipsUnvisitedPagesAndMasters",
                    VsdxRenderingRegressionTests.VerifyLazyPerPageLoadingSkipsUnvisitedPagesAndMasters),
                new TestCaseEntry(
                    "Eddx.LazyPerPageLoadingAndSinglePageEvictionPolicy",
                    ArchitectureAndSharedTests.VerifyLazyEddxAndSinglePageEvictionPolicy),
                new TestCaseEntry(
                    "Export.DiagramExportPdfAndPng",
                    ArchitectureAndSharedTests.VerifyDiagramExportPdfAndPng),
                new TestCaseEntry(
                    "RecentFiles.MruDeduplicationFilteringAndEviction",
                    RecentFilesTests.VerifyRecentFilesMruDeduplicationFilteringAndEviction),
                new TestCaseEntry(
                    "RecentFiles.RegistryBackendPersistenceAndHygiene",
                    RecentFilesTests.VerifyRegistryRecentFilesBackendPersistenceAndHygiene),
                new TestCaseEntry(
                    "AutoUpdate.RepositoryConfigTagVersionAndUrlValidation",
                    AppUpdaterTests.VerifyRepositoryConfigTagVersionAndUrlValidation),
                new TestCaseEntry(
                    "AutoUpdate.Sha256ParsingVerificationAndTamperRejection",
                    AppUpdaterTests.VerifySha256ParsingVerificationAndTamperRejection),
                new TestCaseEntry(
                    "AutoUpdate.AtomicSwapRollbackRestartArgsAndCleanup",
                    AppUpdaterTests.VerifyAtomicSwapRollbackRestartArgsAndCleanup),
                new TestCaseEntry(
                    "AutoUpdate.PowerShellMakeSha256ScriptContract",
                    AppUpdaterTests.VerifyPowerShellMakeSha256ScriptContract),
                new TestCaseEntry(
                    "AutoUpdate.SettingsStorePersistenceAndDefaultOn",
                    AppUpdaterTests.VerifySettingsStorePersistenceAndDefaultOn),
                new TestCaseEntry(
                    "AutoUpdate.ManualCheckOfflineApiErrorUpToDateAndUpdateFlow",
                    AppUpdaterTests.VerifyManualUpdateCheckAndDownloadFlow),
                new TestCaseEntry("EddxStroke.Formats", EddxStrokeTests.Formats),
                new TestCaseEntry("EddxStroke.MeasuredPatterns", EddxStrokeTests.MeasuredPatterns),
                new TestCaseEntry("EddxStroke.Visibility", EddxStrokeTests.Visibility),
                new TestCaseEntry("EddxStroke.ScaleIsolation", EddxStrokeTests.ScaleIsolation),
                new TestCaseEntry("EddxStroke.ZoomAndPageSwitch", EddxStrokeTests.ZoomAndPageSwitch),
                new TestCaseEntry("EddxStroke.CapAndPitch", EddxStrokeTests.CapAndPitch),
                new TestCaseEntry("EddxStroke.SharedEdges", EddxStrokeTests.SharedEdges),
                new TestCaseEntry("EddxStroke.RasterSpacing", EddxStrokeTests.RasterSpacing),
                new TestCaseEntry("Release104.HeaderAndVersion", Release104Tests.HeaderAndVersion),
                new TestCaseEntry("Release104.ConnectorStyles", Release104Tests.ConnectorStyles),
                new TestCaseEntry("Release104.VerticalLabels", Release104Tests.VerticalLabels),
                new TestCaseEntry("Release104.TabMapping", Release104Tests.TabMapping),
                new TestCaseEntry("Release104.Publisher", Release104Tests.Publisher),
                new TestCaseEntry("Release104.PdfTiling", Release104Tests.PdfTiling),
                new TestCaseEntry(
                    "AutoUpdate.ThemeSettingsPersistenceAndSystemResolution",
                    AppUpdaterTests.VerifyThemeSettingsPersistenceAndSystemResolution)
            };
        }
    }
}
