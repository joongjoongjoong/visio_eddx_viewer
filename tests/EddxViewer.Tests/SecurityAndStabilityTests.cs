using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Windows.Media;
using System.Xml;
using EddxViewer.Models;
using EddxViewer.Parsing;
using EddxViewer.Rendering;
using EddxViewer.Shared;
using EddxViewer.Viewers;
using EddxViewer.Viewers.Vsdx;

namespace EddxViewer.Tests
{
    internal static class SecurityAndStabilityTests
    {
        public static void VerifyPackageXmlHelperBlocksDtdXxeAndOversizedXml()
        {
            const string xxeXml =
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<!DOCTYPE foo [<!ENTITY xxe SYSTEM \"file:///c:/windows/win.ini\">]>" +
                "<root>&xxe;</root>";

            using (MemoryStream ms = new MemoryStream(Encoding.UTF8.GetBytes(xxeXml)))
            {
                TestAssert.Throws<XmlException>(
                    () => PackageXmlHelper.LoadXmlSafe(ms),
                    "LoadXmlSafe must reject external entity DTD (XXE) with XmlException.");
            }

            const string billionLaughsXml =
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<!DOCTYPE lolz [<!ENTITY lol \"lol\"><!ENTITY lol2 \"&lol;&lol;\">]>" +
                "<root>&lol2;</root>";

            using (MemoryStream ms = new MemoryStream(Encoding.UTF8.GetBytes(billionLaughsXml)))
            {
                TestAssert.Throws<XmlException>(
                    () => PackageXmlHelper.LoadXmlSafe(ms),
                    "LoadXmlSafe must prohibit internal DTD entity expansion with XmlException.");
            }

            using (MemoryStream ms = new MemoryStream(Encoding.UTF8.GetBytes(xxeXml)))
            using (XmlReader reader = PackageXmlHelper.CreateSafeXmlReader(ms))
            {
                TestAssert.Throws<XmlException>(
                    () =>
                    {
                        while (reader.Read())
                        {
                        }
                    },
                    "CreateSafeXmlReader must reject DTD payloads with XmlException.");
            }

            string oversizedXml = "<root>" + new string('X', 4096) + "</root>";
            using (MemoryStream ms = new MemoryStream(Encoding.UTF8.GetBytes(oversizedXml)))
            {
                TestAssert.Throws<XmlException>(
                    () => PackageXmlHelper.LoadXmlSafe(ms, preserveWhitespace: false, maxChars: 512),
                    "LoadXmlSafe must enforce maxChars limit.");
            }

            // Verify XXE inside an SVG payload cannot resolve external entities or crash media decoding
            byte[] xxeSvgBytes = Encoding.UTF8.GetBytes(
                "<?xml version=\"1.0\"?>" +
                "<!DOCTYPE svg [<!ENTITY xxe SYSTEM \"file:///c:/windows/win.ini\">]>" +
                "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"><text>&xxe;</text></svg>");

            EddxPage svgPage = new EddxPage { Width = 100, Height = 100 };
            svgPage.MediaByRelId["rSvgXxe"] = xxeSvgBytes;
            svgPage.RelIdToMediaKey["rSvgXxe"] = "media/evil.svg";
            svgPage.Shapes.Add(new EddxShape
            {
                Id = "1",
                Type = "Image",
                ImageResId = "rSvgXxe",
                Transform = new EddxTransform { Width = 50, Height = 50, GPinX = 50, GPinY = 50, LocPinX = 25, LocPinY = 25 }
            });

            DrawingGroup rendered = WpfDiagramRenderer.RenderPage(svgPage, 1.0);
            TestAssert.NotNull(rendered, "Rendering page with malicious XXE SVG must safely degrade without crashing.");
        }

        public static void VerifyZipAndGZipBombBoundedReaders()
        {
            byte[] rawPayload = new byte[64 * 1024];
            for (int i = 0; i < rawPayload.Length; i++)
            {
                rawPayload[i] = (byte)(i & 0x7F);
            }

            using (MemoryStream zipBuffer = new MemoryStream())
            {
                using (ZipArchive createZip = new ZipArchive(zipBuffer, ZipArchiveMode.Create, leaveOpen: true))
                {
                    ZipArchiveEntry entry = createZip.CreateEntry("bomb.bin", CompressionLevel.Fastest);
                    using (Stream s = entry.Open())
                    {
                        s.Write(rawPayload, 0, rawPayload.Length);
                    }
                }

                zipBuffer.Position = 0;
                using (ZipArchive readZip = new ZipArchive(zipBuffer, ZipArchiveMode.Read, leaveOpen: false))
                {
                    ZipArchiveEntry bombEntry = readZip.GetEntry("bomb.bin");
                    TestAssert.NotNull(bombEntry);

                    TestAssert.Throws<InvalidDataException>(
                        () => PackageXmlHelper.ReadBytesBounded(bombEntry, maxBytes: 8 * 1024),
                        "ReadBytesBounded must throw InvalidDataException when entry exceeds maxBytes.");

                    byte[] validRead = PackageXmlHelper.ReadBytesBounded(bombEntry, maxBytes: 128 * 1024);
                    TestAssert.Equal(rawPayload.Length, validRead.Length, "ReadBytesBounded valid read length mismatch.");
                    TestAssert.Equal(rawPayload[12345], validRead[12345]);
                }
            }

            byte[] compressedGZip;
            using (MemoryStream gzMs = new MemoryStream())
            {
                using (GZipStream gz = new GZipStream(gzMs, CompressionMode.Compress, leaveOpen: true))
                {
                    gz.Write(rawPayload, 0, rawPayload.Length);
                }

                compressedGZip = gzMs.ToArray();
            }

            TestAssert.Throws<InvalidDataException>(
                () => PackageXmlHelper.DecompressGZipBounded(compressedGZip, maxBytes: 8 * 1024),
                "DecompressGZipBounded must throw InvalidDataException when decompressed stream exceeds maxBytes.");

            byte[] decompressed = PackageXmlHelper.DecompressGZipBounded(compressedGZip, maxBytes: 128 * 1024);
            TestAssert.Equal(rawPayload.Length, decompressed.Length);
            TestAssert.Equal(rawPayload[54321], decompressed[54321]);
        }

        public static void VerifyDibWrapperBlocks32BitClrUsedIntegerOverflow()
        {
            // Craft malicious 40-byte BITMAPINFOHEADER where clrUsed = 0x3FFFFFFF and 0x40000000 (0x40000000 * 4 wraps 32-bit int to 0!)
            uint[] maliciousClrUsedValues = { 0x3FFFFFFFu, 0x40000000u, 0x7FFFFFFFu, 0xFFFFFFFFu };
            foreach (uint clrUsed in maliciousClrUsedValues)
            {
                byte[] craftedDib = new byte[64];
                WriteUInt32LE(craftedDib, 0, 40u);        // biSize = 40 (BITMAPINFOHEADER)
                WriteInt32LE(craftedDib, 4, 1);           // biWidth = 1
                WriteInt32LE(craftedDib, 8, 1);           // biHeight = 1
                WriteUInt16LE(craftedDib, 12, 1);         // biPlanes = 1
                WriteUInt16LE(craftedDib, 14, 8);         // biBitCount = 8
                WriteUInt32LE(craftedDib, 16, 0u);        // biCompression = BI_RGB
                WriteUInt32LE(craftedDib, 32, clrUsed);   // biClrUsed = overflow trigger

                bool wrapped = MediaDecoder.TryWrapRawDibAsBmp(craftedDib, out byte[] bmpBytes);
                TestAssert.False(wrapped, $"TryWrapRawDibAsBmp must reject malicious clrUsed=0x{clrUsed:X8}.");
                TestAssert.Null(bmpBytes);
            }

            // Valid minimal 1x1 24-bit DIB (40-byte header + 4-byte padded BGR row = 44 bytes)
            byte[] validDib = new byte[44];
            WriteUInt32LE(validDib, 0, 40u);
            WriteInt32LE(validDib, 4, 1);
            WriteInt32LE(validDib, 8, 1);
            WriteUInt16LE(validDib, 12, 1);
            WriteUInt16LE(validDib, 14, 24);
            WriteUInt32LE(validDib, 16, 0u);
            validDib[40] = 0xFF;
            validDib[41] = 0x80;
            validDib[42] = 0x40;

            bool validOk = MediaDecoder.TryWrapRawDibAsBmp(validDib, out byte[] validBmp);
            TestAssert.True(validOk, "Valid 24-bit raw DIB should wrap cleanly as BMP.");
            TestAssert.NotNull(validBmp);
            TestAssert.Equal(58, validBmp.Length, "14-byte BITMAPFILEHEADER + 44-byte DIB must equal 58 bytes.");
            TestAssert.Equal((byte)'B', validBmp[0]);
            TestAssert.Equal((byte)'M', validBmp[1]);
        }

        public static void VerifyZipAndDiskPathTraversalDefenses()
        {
            string unescapedVsdx = PackageXmlHelper.NormalizeZipPath("visio/pages/page1.xml", "../media/my%20image%201.png");
            TestAssert.Equal("visio/media/my image 1.png", unescapedVsdx);

            string resolvedFromDir = PackageXmlHelper.NormalizeZipPath("pages", "../media/img1.png");
            TestAssert.Equal("media/img1.png", resolvedFromDir);

            string normalizedRel = PackageXmlHelper.NormalizeZipRelativePath("/visio\\media/./icon%202.png");
            TestAssert.Equal("visio/media/icon 2.png", normalizedRel);

            AssertZipEscapeRejected(() => PackageXmlHelper.NormalizeZipPath("visio/pages/page1.xml", "../../../../Windows/win.ini"));
            AssertZipEscapeRejected(() => PackageXmlHelper.NormalizeZipPath("pages", "../../secret.xml"));
            AssertZipEscapeRejected(() => PackageXmlHelper.NormalizeZipRelativePath("../../../../Windows/win.ini"));

            using (TempTestDirectory tempDir = new TempTestDirectory("DiskPathGuard"))
            {
                string safeSubDir = Path.Combine(tempDir.RootPath, "assets");
                Directory.CreateDirectory(safeSubDir);

                bool okSafe = PackageXmlHelper.TryResolveSafeDiskPath(safeSubDir, @"icons\check.png", out string resolvedSafe);
                TestAssert.True(okSafe, "Valid child path inside baseDirectory must resolve.");
                TestAssert.Equal(Path.Combine(safeSubDir, "icons", "check.png"), resolvedSafe);

                bool okEscape = PackageXmlHelper.TryResolveSafeDiskPath(safeSubDir, @"..\..\Windows\win.ini", out _);
                TestAssert.False(okEscape, "Parent traversal escaping baseDirectory must be blocked.");

                // Sibling-directory prefix attack: e.g. base = "...\assets", target = "..\assets_evil\pwn.png"
                bool okSiblingPrefix = PackageXmlHelper.TryResolveSafeDiskPath(safeSubDir, @"..\assets_evil\pwn.png", out _);
                TestAssert.False(okSiblingPrefix, "Sibling prefix bypass (assets vs assets_evil) must be blocked.");
            }
        }

        public static void VerifyNativeVisioRegistryResolverUsesHklmOnly()
        {
            string repoRoot = RepoLocator.FindRepoRoot();
            string resolverPath = Path.Combine(repoRoot, "Viewers", "Vsdx", "NativeVisioRegistryResolver.cs");
            TestAssert.True(File.Exists(resolverPath), $"Expected {resolverPath}");

            string source = File.ReadAllText(resolverPath);
            TestAssert.Contains("RegistryHive.LocalMachine", source, StringComparison.Ordinal, "NativeVisioRegistryResolver must query RegistryHive.LocalMachine (HKLM).");
            TestAssert.DoesNotContain("ClassesRoot", source, StringComparison.Ordinal, "NativeVisioRegistryResolver must NOT query HKCR / ClassesRoot (STAB-03 COM hijacking defense).");
            TestAssert.Contains("HasUserClsidOverride", source, StringComparison.Ordinal, "NativeVisioRegistryResolver must check HKCU for per-user CLSID hijack overrides.");
            TestAssert.Contains("RegistryHive.CurrentUser", source, StringComparison.Ordinal, "NativeVisioRegistryResolver must inspect RegistryHive.CurrentUser to detect HKCU COM hijacks.");
            TestAssert.Contains("RegistryView.Registry64", source, StringComparison.Ordinal, "NativeVisioRegistryResolver must inspect 64-bit HKCU view.");
            TestAssert.Contains("RegistryView.Registry32", source, StringComparison.Ordinal, "NativeVisioRegistryResolver must inspect 32-bit HKCU view.");

            // Direct unit checks on HKCU hijack helper: invalid CLSID fails closed (true), non-existent random CLSID returns false
            TestAssert.True(NativeVisioRegistryResolver.HasUserClsidOverride("not-a-guid"), "Invalid CLSID must fail closed as override.");
            TestAssert.False(NativeVisioRegistryResolver.HasUserClsidOverride(Guid.NewGuid().ToString("B")), "Random unregistered CLSID must not report an HKCU override.");

            Assembly viewerAsm = typeof(EddxDiagramViewer).Assembly;
            Type resolverType = viewerAsm.GetType("EddxViewer.Viewers.Vsdx.NativeVisioRegistryResolver", throwOnError: false);
            TestAssert.NotNull(resolverType, "Type EddxViewer.Viewers.Vsdx.NativeVisioRegistryResolver must exist.");

            MethodInfo resolveMethod = resolverType.GetMethod("Resolve64Bit", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (resolveMethod != null && resolveMethod.GetParameters().Length == 0)
            {
                object resolution = resolveMethod.Invoke(null, null);
                TestAssert.NotNull(resolution, "NativeVisioRegistryResolver.Resolve64Bit() must return a valid value.");
            }
            else
            {
                MethodInfo tryResolve = resolverType.GetMethod("TryResolveRegisteredClsid", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                TestAssert.NotNull(tryResolve, "NativeVisioRegistryResolver must expose Resolve64Bit or TryResolveRegisteredClsid.");
                object[] args = { null };
                object result = tryResolve.Invoke(null, args);
                TestAssert.NotNull(result);
            }
        }

        public static void VerifyLargePageNumberDeepRecursionNaNGuardsAndLayerVisibility()
        {
            using (TempTestDirectory tempDir = new TempTestDirectory("Stab08"))
            {
                // 1. Page number exceeding Int32.MaxValue (page999999999999.xml)
                string largePageEddx = tempDir.GetFilePath("large_page_num.eddx");
                SyntheticPackageBuilder.WriteZipPackage(
                    largePageEddx,
                    new Dictionary<string, string>
                    {
                        ["document.xml"] = "<Document Version=\"12.0\"><ActivePageIndex V=\"0\"/></Document>",
                        ["pages/page999999999999.xml"] = "<Page ID=\"99\" Name=\"HugePage\"><PageProps><Width V=\"600\"/><Height V=\"400\"/></PageProps></Page>",
                        ["pages/page2.xml"] = "<Page ID=\"2\" Name=\"SecondPage\"><PageProps><Width V=\"600\"/><Height V=\"400\"/></PageProps></Page>"
                    });

                EddxDocument largeNumDoc = EddxParser.Load(largePageEddx);
                TestAssert.Equal(2, largeNumDoc.Pages.Count, "Both page2.xml and page999999999999.xml must load without int.Parse OverflowException.");
                TestAssert.Equal("SecondPage", largeNumDoc.Pages[0].Name);
                TestAssert.Equal("HugePage", largeNumDoc.Pages[1].Name);

                // 2. Deeply nested <Shape> (>70 levels) in EDDX
                string deepEddx = tempDir.GetFilePath("deep_80.eddx");
                SyntheticPackageBuilder.WriteZipPackage(
                    deepEddx,
                    new Dictionary<string, string>
                    {
                        ["document.xml"] = "<Document Version=\"12.0\"/>",
                        ["pages/page1.xml"] = SyntheticPackageBuilder.BuildDeepNestedEddxPageXml(depth: 80)
                    });

                EddxDocument parsedDeepEddx = EddxParser.Load(deepEddx);
                TestAssert.Equal(1, parsedDeepEddx.Pages.Count);
                DrawingGroup deepEddxDrawing = WpfDiagramRenderer.RenderPage(parsedDeepEddx.Pages[0], 1.0);
                TestAssert.NotNull(deepEddxDrawing);

                // 3. Deeply nested <Shapes><Shape> (>70 levels) in VSDX
                string deepVsdx = tempDir.GetFilePath("deep_80.vsdx");
                SyntheticPackageBuilder.WriteDeepNestedVsdxPackage(deepVsdx, depth: 80);

                VsdxDocument parsedDeepVsdx = VsdxParser.Load(deepVsdx);
                TestAssert.Equal(1, parsedDeepVsdx.Pages.Count);
                DrawingGroup deepVsdxDrawing = VsdxWpfRenderer.RenderPage(parsedDeepVsdx, parsedDeepVsdx.Pages[0], 1.0);
                TestAssert.NotNull(deepVsdxDrawing);
                TestAssert.True(deepVsdxDrawing.IsFrozen, "VsdxWpfRenderer.RenderPage output must be Frozen.");
            }

            // 4. NaN / Infinity / non-positive font sizes & geometry points in EDDX & VSDX renderers
            EddxPage nanEddxPage = new EddxPage { Width = 500, Height = 400 };
            EddxShape nanShape = new EddxShape
            {
                Id = "1",
                Type = "Shape",
                Transform = new EddxTransform { Width = 120, Height = 60, GPinX = 100, GPinY = 100, LocPinX = 60, LocPinY = 30 },
                Fill = new EddxFill { Type = "Solid", Color = "#FF336699" },
                Line = new EddxLine { Weight = 1.5, Fill = new EddxFill { Type = "Solid", Color = "#FF000000" } }
            };
            EddxGeometry nanGeom = new EddxGeometry { Closed = true };
            nanGeom.Commands.Add(new EddxPathCommand { Kind = PathCommandKind.MoveTo, X = 0, Y = 0 });
            nanGeom.Commands.Add(new EddxPathCommand { Kind = PathCommandKind.LineTo, X = double.NaN, Y = 50 });
            nanGeom.Commands.Add(new EddxPathCommand { Kind = PathCommandKind.LineTo, X = 100, Y = double.PositiveInfinity });
            nanGeom.Commands.Add(new EddxPathCommand { Kind = PathCommandKind.LineTo, X = 100, Y = 50 });
            nanShape.Geometries.Add(nanGeom);

            EddxText nanText = new EddxText
            {
                Transform = new EddxTransform { Width = 120, Height = 60, GPinX = 60, GPinY = 30, LocPinX = 60, LocPinY = 30 }
            };
            nanText.CharStyles[0] = new EddxCharStyle { Index = 0, Family = "Arial", Size = double.NaN, Color = "#FF000000" };
            nanText.CharStyles[1] = new EddxCharStyle { Index = 1, Family = "Arial", Size = double.PositiveInfinity, Color = "#FF000000" };
            nanText.CharStyles[2] = new EddxCharStyle { Index = 2, Family = "Arial", Size = -12.0, Color = "#FF000000" };
            nanText.ParaStyles[0] = new EddxParaStyle { Index = 0 };
            EddxTextParagraph nanPara = new EddxTextParagraph { ParaStyleIndex = 0, DefaultCharStyleIndex = 0 };
            nanPara.Runs.Add(new EddxTextRun { CharStyleIndex = 0, Text = "NaNSize " });
            nanPara.Runs.Add(new EddxTextRun { CharStyleIndex = 1, Text = "InfSize " });
            nanPara.Runs.Add(new EddxTextRun { CharStyleIndex = 2, Text = "NegSize" });
            nanText.Paragraphs.Add(nanPara);
            nanShape.Texts.Add(nanText);
            nanEddxPage.Shapes.Add(nanShape);

            DrawingGroup nanEddxRendered = WpfDiagramRenderer.RenderPage(nanEddxPage, 1.0);
            TestAssert.NotNull(nanEddxRendered);

            VsdxDocument nanVsdxDoc = new VsdxDocument();
            VsdxPage nanVsdxPage = new VsdxPage { Id = "1", Name = "NaNVsdx", WidthInches = 8.0, HeightInches = 6.0 };
            VsdxShape nanVsdxShape = new VsdxShape { Id = "1", Type = "Shape", HasTextElement = true };
            nanVsdxShape.Cells["PinX"] = new VsdxCell { Name = "PinX", Value = "2.0" };
            nanVsdxShape.Cells["PinY"] = new VsdxCell { Name = "PinY", Value = "2.0" };
            nanVsdxShape.Cells["Width"] = new VsdxCell { Name = "Width", Value = "2.0" };
            nanVsdxShape.Cells["Height"] = new VsdxCell { Name = "Height", Value = "1.0" };
            nanVsdxShape.CharRows[0] = new Dictionary<string, VsdxCell>(StringComparer.OrdinalIgnoreCase)
            {
                ["Size"] = new VsdxCell { Name = "Size", Value = "NaN" }
            };
            nanVsdxShape.TextPieces.Add(new VsdxTextPiece { CharIndex = 0, ParaIndex = 0, Text = "Safe VSDX Text" });

            VsdxGeometrySection vsdxSec = new VsdxGeometrySection { Index = 0, NoFill = false, NoLine = false };
            VsdxGeometryRow row1 = new VsdxGeometryRow { Index = 1, Type = "MoveTo" };
            row1.Cells["X"] = new VsdxCell { Name = "X", Value = "0" };
            row1.Cells["Y"] = new VsdxCell { Name = "Y", Value = "0" };
            VsdxGeometryRow row2 = new VsdxGeometryRow { Index = 2, Type = "LineTo" };
            row2.Cells["X"] = new VsdxCell { Name = "X", Value = "NaN" };
            row2.Cells["Y"] = new VsdxCell { Name = "Y", Value = "Infinity" };
            vsdxSec.Rows[1] = row1;
            vsdxSec.Rows[2] = row2;
            nanVsdxShape.Geometries[0] = vsdxSec;
            nanVsdxPage.Shapes.Add(nanVsdxShape);
            nanVsdxDoc.Pages.Add(nanVsdxPage);

            DrawingGroup nanVsdxRendered = VsdxWpfRenderer.RenderPage(nanVsdxDoc, nanVsdxPage, 1.0);
            TestAssert.NotNull(nanVsdxRendered);

            // 5. IsShapeVisibleInLayers: shape assigned to hidden known layer + unknown layer ID must stay hidden
            EddxPage hiddenLayerPage = BuildLayerVisibilityTestPage(layerInvisible: true);
            EddxPage visibleLayerPage = BuildLayerVisibilityTestPage(layerInvisible: false);

            DrawingGroup hiddenDg = WpfDiagramRenderer.RenderPage(hiddenLayerPage, 1.0);
            DrawingGroup visibleDg = WpfDiagramRenderer.RenderPage(visibleLayerPage, 1.0);
            int hiddenDrawCount = CountGeometryDrawingsRecursive(hiddenDg);
            int visibleDrawCount = CountGeometryDrawingsRecursive(visibleDg);
            TestAssert.True(
                visibleDrawCount > hiddenDrawCount,
                $"Shape on hidden layer + unknown layer ID must not render (hiddenCount={hiddenDrawCount}, visibleCount={visibleDrawCount}).");

            // 6. AppLogger smoke check (STAB-07)
            TestAssert.False(string.IsNullOrWhiteSpace(AppLogger.CurrentLogFilePath), "AppLogger.CurrentLogFilePath must be non-empty.");
            AppLogger.LogInfo("EddxViewer.Tests", "Smoke test log entry.");
            AppLogger.LogWarning("EddxViewer.Tests", "Smoke test warning entry.");
        }

        private static EddxPage BuildLayerVisibilityTestPage(bool layerInvisible)
        {
            EddxPage page = new EddxPage { Width = 300, Height = 300 };
            page.Layers[1] = new EddxLayer { Id = 1, Name = "Layer1", Invisible = layerInvisible };

            EddxShape shape = new EddxShape
            {
                Id = "10",
                Type = "Shape",
                LayerId = 1,
                Transform = new EddxTransform { Width = 80, Height = 80, GPinX = 150, GPinY = 150, LocPinX = 40, LocPinY = 40 },
                Fill = new EddxFill { Type = "Solid", Color = "#FFCC0000" },
                Line = new EddxLine { Weight = 2.0, Fill = new EddxFill { Type = "Solid", Color = "#FF000000" } }
            };
            shape.LayerIds.Add(1);
            shape.LayerIds.Add(999); // Unknown layer ID not present in page.Layers

            EddxGeometry rect = new EddxGeometry { Closed = true };
            rect.Commands.Add(new EddxPathCommand { Kind = PathCommandKind.MoveTo, X = 0, Y = 0 });
            rect.Commands.Add(new EddxPathCommand { Kind = PathCommandKind.LineTo, X = 80, Y = 0 });
            rect.Commands.Add(new EddxPathCommand { Kind = PathCommandKind.LineTo, X = 80, Y = 80 });
            rect.Commands.Add(new EddxPathCommand { Kind = PathCommandKind.LineTo, X = 0, Y = 80 });
            shape.Geometries.Add(rect);
            page.Shapes.Add(shape);
            return page;
        }

        private static int CountGeometryDrawingsRecursive(Drawing drawing)
        {
            if (drawing == null)
            {
                return 0;
            }

            if (drawing is DrawingGroup group)
            {
                int sum = 0;
                foreach (Drawing child in group.Children)
                {
                    sum += CountGeometryDrawingsRecursive(child);
                }

                return sum;
            }

            return drawing is GeometryDrawing ? 1 : 0;
        }

        private static void AssertZipEscapeRejected(Func<string> action)
        {
            try
            {
                string result = action();
                TestAssert.True(
                    string.IsNullOrEmpty(result),
                    $"Expected traversal path to be rejected (null/empty or InvalidDataException), but got <{result}>.");
            }
            catch (InvalidDataException)
            {
                // Throwing InvalidDataException is also an explicitly valid rejection per contract
            }
        }

        private static void WriteUInt16LE(byte[] buffer, int offset, ushort value)
        {
            buffer[offset] = (byte)(value & 0xFF);
            buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
        }

        private static void WriteUInt32LE(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value & 0xFF);
            buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
            buffer[offset + 2] = (byte)((value >> 16) & 0xFF);
            buffer[offset + 3] = (byte)((value >> 24) & 0xFF);
        }

        private static void WriteInt32LE(byte[] buffer, int offset, int value)
        {
            WriteUInt32LE(buffer, offset, unchecked((uint)value));
        }
    }
}
