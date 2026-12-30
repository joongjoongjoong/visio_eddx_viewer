using System;
using System.IO;
using System.Reflection;
using EddxViewer.Viewers;
using EddxViewer.Viewers.Vsdx;

namespace EddxViewer.Tests
{
    internal static class UserRulesAndHygieneTests
    {
        private const long ExpectedVisioViewerExeBytes = 44685824L;

        private static readonly string[] SupportedPaths =
        {
            "diagram.eddx",
            "DIAGRAM.EDDX",
            @"C:\temp\Sub Folder\Sample.Eddx",
            "diagram.vsdx",
            "DIAGRAM.VSDX",
            @"C:\temp\Sub Folder\Sample.Vsdx"
        };

        private static readonly string[] RejectedExtensions =
        {
            ".vsd",
            ".VSD",
            ".vsdm",
            ".vdx",
            ".vssx",
            ".vstx",
            ".vss",
            ".vst",
            ".png",
            ".xml",
            ".svg",
            ".exe"
        };

        public static void VerifyStrictEddxAndVsdxExtensionPolicy()
        {
            TestAssert.Equal(".eddx, .vsdx", DiagramViewerDispatcher.SupportedExtensionsDisplay, "SupportedExtensionsDisplay must list only .eddx and .vsdx.");

            string filter = DiagramViewerDispatcher.OpenFileDialogFilter;
            TestAssert.Contains("*.eddx", filter, StringComparison.OrdinalIgnoreCase);
            TestAssert.Contains("*.vsdx", filter, StringComparison.OrdinalIgnoreCase);
            TestAssert.DoesNotContain("*.vsd;", filter, StringComparison.OrdinalIgnoreCase, "Legacy .vsd must not appear in OpenFileDialogFilter.");
            TestAssert.DoesNotContain("*.vsdm", filter, StringComparison.OrdinalIgnoreCase, ".vsdm must not appear in OpenFileDialogFilter.");
            TestAssert.DoesNotContain("*.vdx", filter, StringComparison.OrdinalIgnoreCase, ".vdx must not appear in OpenFileDialogFilter.");
            TestAssert.DoesNotContain("*.vssx", filter, StringComparison.OrdinalIgnoreCase, ".vssx must not appear in OpenFileDialogFilter.");
            TestAssert.DoesNotContain("*.vstx", filter, StringComparison.OrdinalIgnoreCase, ".vstx must not appear in OpenFileDialogFilter.");
            TestAssert.DoesNotContain("*.*", filter, StringComparison.OrdinalIgnoreCase, "Wildcard *.* filter must not appear in OpenFileDialogFilter.");

            foreach (string path in SupportedPaths)
            {
                TestAssert.True(DiagramViewerDispatcher.IsSupportedFile(path), $"Expected IsSupportedFile=true for {path}");
            }

            TestAssert.False(DiagramViewerDispatcher.IsSupportedFile(null), "Null path must not be supported.");
            TestAssert.False(DiagramViewerDispatcher.IsSupportedFile(string.Empty), "Empty path must not be supported.");
            TestAssert.False(DiagramViewerDispatcher.IsSupportedFile("   "), "Whitespace path must not be supported.");
            TestAssert.False(DiagramViewerDispatcher.IsSupportedFile("README"), "Extensionless file must not be supported.");

            TestAssert.True(DiagramViewerDispatcher.IsVisioFile("sample.vsdx"));
            TestAssert.True(DiagramViewerDispatcher.IsVisioFile("SAMPLE.VSDX"));
            TestAssert.False(DiagramViewerDispatcher.IsVisioFile("sample.eddx"));
            TestAssert.True(DiagramViewerDispatcher.CanFallbackToManagedVsdx("sample.vsdx"));
            TestAssert.False(DiagramViewerDispatcher.CanFallbackToManagedVsdx("sample.eddx"));

            EddxDiagramViewer eddxViewer = new EddxDiagramViewer();
            VsdxDiagramViewer vsdxViewer = new VsdxDiagramViewer();
            TestAssert.True(eddxViewer.CanOpen(".eddx"));
            TestAssert.True(eddxViewer.CanOpen(".EDDX"));
            TestAssert.False(eddxViewer.CanOpen(".vsdx"));
            TestAssert.True(vsdxViewer.CanOpen(".vsdx"));
            TestAssert.True(vsdxViewer.CanOpen(".VSDX"));
            TestAssert.False(vsdxViewer.CanOpen(".eddx"));

            using (TempTestDirectory tempDir = new TempTestDirectory("UserRule1"))
            {
                foreach (string ext in RejectedExtensions)
                {
                    string dummyFile = tempDir.GetFilePath("unsupported_test" + ext);
                    File.WriteAllText(dummyFile, "dummy");

                    TestAssert.False(DiagramViewerDispatcher.IsSupportedFile(dummyFile), $"IsSupportedFile must reject {ext}");
                    TestAssert.False(DiagramViewerDispatcher.IsVisioFile(dummyFile), $"IsVisioFile must reject {ext}");
                    TestAssert.False(DiagramViewerDispatcher.CanFallbackToManagedVsdx(dummyFile), $"CanFallbackToManagedVsdx must reject {ext}");
                    TestAssert.False(eddxViewer.CanOpen(ext), $"EddxDiagramViewer.CanOpen must reject {ext}");
                    TestAssert.False(vsdxViewer.CanOpen(ext), $"VsdxDiagramViewer.CanOpen must reject {ext}");

                    TestAssert.Throws<NotSupportedException>(
                        () => DiagramViewerDispatcher.Load(dummyFile),
                        $"DiagramViewerDispatcher.Load must throw NotSupportedException for {ext}");
                }
            }
        }

        public static void VerifyVisioViewerBinaryPreservedInReferenceAndBloatRemoved()
        {
            string repoRoot = RepoLocator.FindRepoRoot();

            string preservedExe = Path.Combine(repoRoot, "reference", "VisioViewer_20260210.exe");
            TestAssert.True(File.Exists(preservedExe), $"Expected preserved binary at {preservedExe}");
            FileInfo info = new FileInfo(preservedExe);
            TestAssert.Equal(ExpectedVisioViewerExeBytes, info.Length, "Preserved VisioViewer_20260210.exe byte size mismatch.");

            string rootExe = Path.Combine(repoRoot, "VisioViewer_20260210.exe");
            TestAssert.False(File.Exists(rootExe), "Root VisioViewer_20260210.exe must be moved out of root into reference\\.");

            string deflateAsset = Path.Combine(repoRoot, "NativeAssets", "visioviewer_setup.exe.deflate");
            TestAssert.False(File.Exists(deflateAsset), "Obsolete NativeAssets\\visioviewer_setup.exe.deflate must be removed.");

            string prepareCs = Path.Combine(repoRoot, "Tools", "PrepareAndPatch.cs");
            string prepareExe = Path.Combine(repoRoot, "Tools", "PrepareAndPatch.exe");
            TestAssert.False(File.Exists(prepareCs), "Obsolete Tools\\PrepareAndPatch.cs must be removed.");
            TestAssert.False(File.Exists(prepareExe), "Obsolete Tools\\PrepareAndPatch.exe must be removed.");

            string oldHost = Path.Combine(repoRoot, "Viewers", "Vsdx", "NativeVisioViewerHost.cs");
            string axControl = Path.Combine(repoRoot, "Viewers", "Vsdx", "VisioAxControl.cs");
            string registryResolver = Path.Combine(repoRoot, "Viewers", "Vsdx", "NativeVisioRegistryResolver.cs");
            TestAssert.False(File.Exists(oldHost), "Monolithic NativeVisioViewerHost.cs must be deleted after split.");
            TestAssert.True(File.Exists(axControl), "VisioAxControl.cs must exist.");
            TestAssert.True(File.Exists(registryResolver), "NativeVisioRegistryResolver.cs must exist.");

            string manifestPath = Path.Combine(repoRoot, "app.manifest");
            TestAssert.True(File.Exists(manifestPath), "app.manifest must exist.");
            string manifestXml = File.ReadAllText(manifestPath);
            TestAssert.Contains("longPathAware", manifestXml, StringComparison.Ordinal, "app.manifest must declare longPathAware (STAB-09).");

            VerifyBatchFileUsesStrictCrLf(Path.Combine(repoRoot, "apply_and_build.bat"));
            VerifyBatchFileUsesStrictCrLf(Path.Combine(repoRoot, "Tools", "sanitize_eddx.bat"));
        }

        private static void VerifyBatchFileUsesStrictCrLf(string batPath)
        {
            TestAssert.True(File.Exists(batPath), $"Expected batch file at {batPath}");
            byte[] bytes = File.ReadAllBytes(batPath);
            int lfCount = 0;
            for (int i = 0; i < bytes.Length; i++)
            {
                if (bytes[i] == (byte)'\n')
                {
                    lfCount++;
                    TestAssert.True(
                        i > 0 && bytes[i - 1] == (byte)'\r',
                        $"Windows cmd.exe batch file {Path.GetFileName(batPath)} contains bare LF at byte {i}; strict CRLF is required.");
                }
            }

            TestAssert.True(lfCount > 0, $"Batch file {Path.GetFileName(batPath)} must not be empty.");
        }

        public static void VerifySanitizeEddxPowerShellScriptSyntaxAndContract()
        {
            string repoRoot = RepoLocator.FindRepoRoot();
            string scriptPath = Path.Combine(repoRoot, "Tools", "sanitize_eddx.ps1");
            TestAssert.True(File.Exists(scriptPath), $"Missing {scriptPath}");

            string scriptText = File.ReadAllText(scriptPath);
            TestAssert.Contains("param(", scriptText, StringComparison.OrdinalIgnoreCase, "sanitize_eddx.ps1 must expose param(...) block.");
            TestAssert.Contains("InputPath", scriptText, StringComparison.OrdinalIgnoreCase, "sanitize_eddx.ps1 must declare $InputPath parameter.");
            TestAssert.Contains("OutputDir", scriptText, StringComparison.OrdinalIgnoreCase, "sanitize_eddx.ps1 must declare $OutputDir parameter.");
            TestAssert.Contains("LocalName", scriptText, StringComparison.Ordinal, "sanitize_eddx.ps1 must match XML elements via LocalName.");

            Type parserType = Type.GetType(
                "System.Management.Automation.Language.Parser, System.Management.Automation, Version=3.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35",
                throwOnError: false);
            TestAssert.NotNull(parserType, "Windows PowerShell System.Management.Automation.Language.Parser must be available on net48.");

            MethodInfo parseFileMethod = parserType.GetMethod("ParseFile", BindingFlags.Public | BindingFlags.Static);
            TestAssert.NotNull(parseFileMethod, "Parser.ParseFile method not found.");

            object[] args = { scriptPath, null, null };
            object ast = parseFileMethod.Invoke(null, args);
            TestAssert.NotNull(ast, "Parser.ParseFile returned null AST.");

            Array parseErrors = args[2] as Array;
            TestAssert.NotNull(parseErrors, "Parser.ParseFile did not populate errors out-array.");
            if (parseErrors.Length > 0)
            {
                object firstErr = parseErrors.GetValue(0);
                TestAssert.Equal(0, parseErrors.Length, $"PowerShell syntax error in sanitize_eddx.ps1: {firstErr}");
            }
        }
    }
}
