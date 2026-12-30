using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EddxViewer.Shared;
using Microsoft.Win32;

namespace EddxViewer.Tests
{
    internal static class AppUpdaterTests
    {
        private sealed class FakeUpdateClient : IUpdateClient
        {
            public int GetLatestCalls { get; private set; }
            public int DownloadTextCalls { get; private set; }
            public int DownloadFileCalls { get; private set; }

            public Func<string, string, CancellationToken, Task<GitHubReleaseInfo>> OnGetLatestRelease { get; set; }
            public Func<Uri, string, long, CancellationToken, Task<string>> OnDownloadText { get; set; }
            public Func<Uri, string, string, long, CancellationToken, Task<long>> OnDownloadFile { get; set; }

            public Task<GitHubReleaseInfo> GetLatestReleaseAsync(string repository, string userAgent, CancellationToken cancellationToken)
            {
                GetLatestCalls++;
                if (OnGetLatestRelease != null)
                {
                    return OnGetLatestRelease(repository, userAgent, cancellationToken);
                }

                return Task.FromResult<GitHubReleaseInfo>(null);
            }

            public Task<string> DownloadTextAsync(Uri url, string userAgent, long maxBytes, CancellationToken cancellationToken)
            {
                DownloadTextCalls++;
                if (OnDownloadText != null)
                {
                    return OnDownloadText(url, userAgent, maxBytes, cancellationToken);
                }

                return Task.FromResult<string>(null);
            }

            public Task<long> DownloadFileAsync(Uri url, string userAgent, string destinationPath, long maxBytes, CancellationToken cancellationToken)
            {
                DownloadFileCalls++;
                if (OnDownloadFile != null)
                {
                    return OnDownloadFile(url, userAgent, destinationPath, maxBytes, cancellationToken);
                }

                throw new InvalidOperationException("Unexpected DownloadFileAsync call.");
            }

            public void Dispose()
            {
            }
        }

        private static byte[] CreateFakePeBytes(string marker)
        {
            byte[] suffix = Encoding.UTF8.GetBytes(marker);
            byte[] buffer = new byte[2 + suffix.Length];
            buffer[0] = 0x4D; // 'M'
            buffer[1] = 0x5A; // 'Z'
            Buffer.BlockCopy(suffix, 0, buffer, 2, suffix.Length);
            return buffer;
        }

        private static string ComputeBytesSha256Hex(byte[] data)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(data);
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
                }
                return sb.ToString();
            }
        }

        public static void VerifyRepositoryConfigTagVersionAndUrlValidation()
        {
            // Configured GitHub repository constant and placeholder rejection.
            TestAssert.Equal("joongjoongjoong/visio_eddx_viewer", AppUpdater.GitHubRepository, "Expected configured GitHubRepository constant.");
            TestAssert.True(AppUpdater.IsRepositoryConfigured(AppUpdater.GitHubRepository), "Configured repository must be recognized as valid.");
            TestAssert.False(AppUpdater.IsRepositoryConfigured("YOUR_OWNER/YOUR_REPO"), "Placeholder must not be treated as configured.");
            TestAssert.False(AppUpdater.IsRepositoryConfigured(null));
            TestAssert.False(AppUpdater.IsRepositoryConfigured(string.Empty));
            TestAssert.False(AppUpdater.IsRepositoryConfigured("   "));
            TestAssert.False(AppUpdater.IsRepositoryConfigured("OWNER/REPO"));
            TestAssert.False(AppUpdater.IsRepositoryConfigured("bad"));
            TestAssert.False(AppUpdater.IsRepositoryConfigured("a/b/c"));
            TestAssert.False(AppUpdater.IsRepositoryConfigured("../evil"));
            TestAssert.False(AppUpdater.IsRepositoryConfigured("owner/.."));
            TestAssert.False(AppUpdater.IsRepositoryConfigured("owner/repo?x=1"));
            TestAssert.False(AppUpdater.IsRepositoryConfigured("owner/repo space"));
            TestAssert.True(AppUpdater.IsRepositoryConfigured("octocat/eddx-viewer"));
            TestAssert.True(AppUpdater.IsRepositoryConfigured("my_org.1/Visio-Viewer_2"));

            // Tag parsing.
            TestAssert.True(AppUpdater.TryParseReleaseTagVersion("v1.2.0", out Version v120));
            TestAssert.Equal(new Version(1, 2, 0, 0), v120);
            TestAssert.True(AppUpdater.TryParseReleaseTagVersion("V1.2.0", out Version vUpper));
            TestAssert.Equal(new Version(1, 2, 0, 0), vUpper);
            TestAssert.True(AppUpdater.TryParseReleaseTagVersion("1.2.0", out Version vBare));
            TestAssert.Equal(new Version(1, 2, 0, 0), vBare);
            TestAssert.True(AppUpdater.TryParseReleaseTagVersion("v1.2.0.3", out Version vFour));
            TestAssert.Equal(new Version(1, 2, 0, 3), vFour);

            TestAssert.False(AppUpdater.TryParseReleaseTagVersion("v1.2.0-beta.1", out _), "Prerelease tags must be rejected.");
            TestAssert.False(AppUpdater.TryParseReleaseTagVersion("v1.2.0+meta", out _), "Build metadata tags must be rejected.");
            TestAssert.False(AppUpdater.TryParseReleaseTagVersion("release-1", out _));
            TestAssert.False(AppUpdater.TryParseReleaseTagVersion("", out _));

            // Normalization regression check: 1.2.0 (Revision=-1) vs 1.2.0.0 (Revision=0).
            TestAssert.False(AppUpdater.IsNewerVersion(new Version(1, 2, 0), new Version(1, 2, 0, 0)), "1.2.0 must not be considered newer than 1.2.0.0.");
            TestAssert.False(AppUpdater.IsNewerVersion(new Version(1, 2, 0, 0), new Version(1, 2, 0)), "1.2.0.0 must not be considered newer than 1.2.0.");
            TestAssert.True(AppUpdater.IsNewerVersion(new Version(1, 2, 0), new Version(1, 1, 0, 0)));
            TestAssert.True(AppUpdater.IsNewerVersion(new Version(1, 1, 0, 1), new Version(1, 1, 0)));
            TestAssert.False(AppUpdater.IsNewerVersion(new Version(1, 0, 9), new Version(1, 1, 0)));
            TestAssert.Equal("1.1.0", AppUpdater.FormatVersion(new Version(1, 1, 0, 0)));
            TestAssert.Equal("1.1.0.2", AppUpdater.FormatVersion(new Version(1, 1, 0, 2)));

            // Allowed GitHub URLs.
            TestAssert.True(AppUpdater.IsAllowedGitHubUrl(new Uri("https://api.github.com/repos/a/b/releases/latest")));
            TestAssert.True(AppUpdater.IsAllowedGitHubUrl(new Uri("https://github.com/a/b/releases/download/v1.2.0/visio_eddx_viewer.exe")));
            TestAssert.True(AppUpdater.IsAllowedGitHubUrl(new Uri("https://objects.githubusercontent.com/github-production-release-asset/123")));
            TestAssert.True(AppUpdater.IsAllowedGitHubUrl(new Uri("https://release-assets.githubusercontent.com/foo/bar")));

            TestAssert.False(AppUpdater.IsAllowedGitHubUrl(new Uri("http://github.com/a/b/releases/download/v1.2.0/visio_eddx_viewer.exe")));
            TestAssert.False(AppUpdater.IsAllowedGitHubUrl(new Uri("https://evil.com/visio_eddx_viewer.exe")));
            TestAssert.False(AppUpdater.IsAllowedGitHubUrl(new Uri("https://notgithub.com/a/b")));
            TestAssert.False(AppUpdater.IsAllowedGitHubUrl(new Uri("https://github.com.evil.com/a/b")));
            TestAssert.False(AppUpdater.IsAllowedGitHubUrl(new Uri("https://githubusercontent.com/a/b")), "Bare domain without subdomain must be rejected.");
            TestAssert.False(AppUpdater.IsAllowedGitHubUrl(new Uri("https://user:pass@github.com/a/b")));
            TestAssert.False(AppUpdater.IsAllowedGitHubUrl(new Uri("file:///C:/temp/test.exe")));

            // DataContractJsonSerializer parsing with and without digest + corrupted JSON.
            string jsonWithDigest = @"{
                ""tag_name"": ""v1.2.0"",
                ""html_url"": ""https://github.com/octocat/eddx-viewer/releases/tag/v1.2.0"",
                ""draft"": false,
                ""prerelease"": false,
                ""assets"": [
                    {
                        ""name"": ""visio_eddx_viewer.exe"",
                        ""browser_download_url"": ""https://github.com/octocat/eddx-viewer/releases/download/v1.2.0/visio_eddx_viewer.exe"",
                        ""size"": 780000,
                        ""digest"": ""sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef""
                    }
                ]
            }";
            GitHubReleaseInfo parsedWithDigest = GitHubUpdateClient.ParseReleaseJson(jsonWithDigest);
            TestAssert.NotNull(parsedWithDigest);
            TestAssert.Equal("v1.2.0", parsedWithDigest.TagName);
            TestAssert.False(parsedWithDigest.Draft);
            TestAssert.False(parsedWithDigest.Prerelease);
            TestAssert.Equal(1, parsedWithDigest.Assets.Count);
            TestAssert.Equal("visio_eddx_viewer.exe", parsedWithDigest.Assets[0].Name);
            TestAssert.Equal(780000L, parsedWithDigest.Assets[0].Size);
            TestAssert.Contains("sha256:", parsedWithDigest.Assets[0].Digest);

            string jsonWithoutDigest = @"{
                ""tag_name"": ""v1.2.1"",
                ""html_url"": ""https://github.com/octocat/eddx-viewer/releases/tag/v1.2.1"",
                ""draft"": false,
                ""prerelease"": false,
                ""assets"": [
                    {
                        ""name"": ""visio_eddx_viewer.exe"",
                        ""browser_download_url"": ""https://github.com/octocat/eddx-viewer/releases/download/v1.2.1/visio_eddx_viewer.exe"",
                        ""size"": 781000
                    }
                ]
            }";
            GitHubReleaseInfo parsedWithoutDigest = GitHubUpdateClient.ParseReleaseJson(jsonWithoutDigest);
            TestAssert.NotNull(parsedWithoutDigest);
            TestAssert.Equal("v1.2.1", parsedWithoutDigest.TagName);
            TestAssert.Null(parsedWithoutDigest.Assets[0].Digest);

            TestAssert.Null(GitHubUpdateClient.ParseReleaseJson("{not valid json"));
            TestAssert.Null(GitHubUpdateClient.ParseReleaseJson(string.Empty));
        }

        public static void VerifySha256ParsingVerificationAndTamperRejection()
        {
            const string sampleUpper = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
            const string sampleLower = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

            TestAssert.True(AppUpdater.TryParseSha256Text(sampleUpper, out string hex1));
            TestAssert.Equal(sampleLower, hex1);
            TestAssert.True(AppUpdater.TryParseSha256Text("sha256:" + sampleUpper, out string hex2));
            TestAssert.Equal(sampleLower, hex2);
            TestAssert.True(AppUpdater.TryParseSha256Text(sampleUpper + "  visio_eddx_viewer.exe\r\n", out string hex3));
            TestAssert.Equal(sampleLower, hex3);
            TestAssert.True(AppUpdater.TryParseSha256Text("\uFEFF" + sampleLower + " *visio_eddx_viewer.exe\n", out string hex4));
            TestAssert.Equal(sampleLower, hex4);

            TestAssert.False(AppUpdater.TryParseSha256Text("012345", out _));
            TestAssert.False(AppUpdater.TryParseSha256Text(new string('g', 64), out _));
            TestAssert.False(AppUpdater.TryParseSha256Text(string.Empty, out _));

            using (TempTestDirectory tempDir = new TempTestDirectory("AutoUpdateVerify"))
            {
                string currentExe = tempDir.GetFilePath("visio_eddx_viewer.exe");
                // WinVerifyTrust needs complete PE files even for unsigned builds.
                File.Copy(typeof(AppUpdaterTests).Assembly.Location, currentExe);
                byte[] validPayload = File.ReadAllBytes(typeof(AppUpdater).Assembly.Location);
                string validHash = ComputeBytesSha256Hex(validPayload);
                Version currentVersion = new Version(1, 1, 0, 0);

                // 1. Placeholder repo makes zero HTTP calls.
                using (var client = new FakeUpdateClient())
                {
                    DownloadedUpdate res = AppUpdater.CheckAndDownloadUpdateAsync(
                        client,
                        "YOUR_OWNER/YOUR_REPO",
                        currentVersion,
                        currentExe,
                        CancellationToken.None).GetAwaiter().GetResult();
                    TestAssert.Null(res);
                    TestAssert.Equal(0, client.GetLatestCalls, "Placeholder repository must not invoke client.");
                }

                // 2. Valid PE payload + matching digest succeeds.
                using (var client = new FakeUpdateClient
                {
                    OnGetLatestRelease = (_, _, _) => Task.FromResult(new GitHubReleaseInfo(
                        "v1.2.0",
                        "https://github.com/octocat/eddx-viewer/releases/tag/v1.2.0",
                        draft: false,
                        prerelease: false,
                        new[]
                        {
                            new GitHubReleaseAssetInfo(
                                "visio_eddx_viewer.exe",
                                "https://github.com/octocat/eddx-viewer/releases/download/v1.2.0/visio_eddx_viewer.exe",
                                validPayload.Length,
                                "sha256:" + validHash)
                        })),
                    OnDownloadFile = (_, _, dest, _, _) =>
                    {
                        File.WriteAllBytes(dest, validPayload);
                        return Task.FromResult((long)validPayload.Length);
                    }
                })
                {
                    DownloadedUpdate res = AppUpdater.CheckAndDownloadUpdateAsync(
                        client,
                        "octocat/eddx-viewer",
                        currentVersion,
                        currentExe,
                        CancellationToken.None).GetAwaiter().GetResult();
                    TestAssert.NotNull(res, "Expected verified update to succeed.");
                    TestAssert.Equal(new Version(1, 2, 0, 0), res.TargetVersion);
                    TestAssert.Equal(validHash, res.Sha256Hex);
                    TestAssert.True(File.Exists(res.TempFilePath));
                    TestAssert.Equal(0, client.DownloadTextCalls, "Digest should take precedence over .sha256 download.");
                    AppUpdater.TryDeleteFile(res.TempFilePath);
                }

                // 3. Missing digest falls back to .sha256 asset.
                using (var client = new FakeUpdateClient
                {
                    OnGetLatestRelease = (_, _, _) => Task.FromResult(new GitHubReleaseInfo(
                        "v1.2.0",
                        "https://github.com/octocat/eddx-viewer/releases/tag/v1.2.0",
                        draft: false,
                        prerelease: false,
                        new[]
                        {
                            new GitHubReleaseAssetInfo(
                                "visio_eddx_viewer.exe",
                                "https://github.com/octocat/eddx-viewer/releases/download/v1.2.0/visio_eddx_viewer.exe",
                                validPayload.Length,
                                null),
                            new GitHubReleaseAssetInfo(
                                "visio_eddx_viewer.exe.sha256",
                                "https://github.com/octocat/eddx-viewer/releases/download/v1.2.0/visio_eddx_viewer.exe.sha256",
                                90,
                                null)
                        })),
                    OnDownloadText = (_, _, _, _) => Task.FromResult(validHash + "  visio_eddx_viewer.exe\n"),
                    OnDownloadFile = (_, _, dest, _, _) =>
                    {
                        File.WriteAllBytes(dest, validPayload);
                        return Task.FromResult((long)validPayload.Length);
                    }
                })
                {
                    DownloadedUpdate res = AppUpdater.CheckAndDownloadUpdateAsync(
                        client,
                        "octocat/eddx-viewer",
                        currentVersion,
                        currentExe,
                        CancellationToken.None).GetAwaiter().GetResult();
                    TestAssert.NotNull(res, "Expected .sha256 asset fallback to succeed.");
                    TestAssert.Equal(1, client.DownloadTextCalls);
                    AppUpdater.TryDeleteFile(res.TempFilePath);
                }

                // 4. Missing both digest and .sha256 refuses update.
                using (var client = new FakeUpdateClient
                {
                    OnGetLatestRelease = (_, _, _) => Task.FromResult(new GitHubReleaseInfo(
                        "v1.2.0",
                        "https://github.com/octocat/eddx-viewer/releases/tag/v1.2.0",
                        draft: false,
                        prerelease: false,
                        new[]
                        {
                            new GitHubReleaseAssetInfo(
                                "visio_eddx_viewer.exe",
                                "https://github.com/octocat/eddx-viewer/releases/download/v1.2.0/visio_eddx_viewer.exe",
                                validPayload.Length,
                                null)
                        }))
                })
                {
                    DownloadedUpdate res = AppUpdater.CheckAndDownloadUpdateAsync(
                        client,
                        "octocat/eddx-viewer",
                        currentVersion,
                        currentExe,
                        CancellationToken.None).GetAwaiter().GetResult();
                    TestAssert.Null(res, "Unverified release without hash must be refused.");
                    TestAssert.Equal(0, client.DownloadFileCalls);
                }

                // 5. 1-byte tampered payload fails hash verification and deletes temp file.
                byte[] tamperedPayload = (byte[])validPayload.Clone();
                tamperedPayload[tamperedPayload.Length - 1] ^= 0x01;
                string capturedTempPath = null;
                using (var client = new FakeUpdateClient
                {
                    OnGetLatestRelease = (_, _, _) => Task.FromResult(new GitHubReleaseInfo(
                        "v1.2.0",
                        "https://github.com/octocat/eddx-viewer/releases/tag/v1.2.0",
                        draft: false,
                        prerelease: false,
                        new[]
                        {
                            new GitHubReleaseAssetInfo(
                                "visio_eddx_viewer.exe",
                                "https://github.com/octocat/eddx-viewer/releases/download/v1.2.0/visio_eddx_viewer.exe",
                                tamperedPayload.Length,
                                "sha256:" + validHash)
                        })),
                    OnDownloadFile = (_, _, dest, _, _) =>
                    {
                        capturedTempPath = dest;
                        File.WriteAllBytes(dest, tamperedPayload);
                        return Task.FromResult((long)tamperedPayload.Length);
                    }
                })
                {
                    DownloadedUpdate res = AppUpdater.CheckAndDownloadUpdateAsync(
                        client,
                        "octocat/eddx-viewer",
                        currentVersion,
                        currentExe,
                        CancellationToken.None).GetAwaiter().GetResult();
                    TestAssert.Null(res, "Tampered payload must be rejected.");
                    TestAssert.NotNull(capturedTempPath);
                    TestAssert.False(File.Exists(capturedTempPath), "Tampered temp file must be deleted.");
                }

                // 6. Oversized asset rejected before download.
                using (var client = new FakeUpdateClient
                {
                    OnGetLatestRelease = (_, _, _) => Task.FromResult(new GitHubReleaseInfo(
                        "v1.2.0",
                        "https://github.com/octocat/eddx-viewer/releases/tag/v1.2.0",
                        draft: false,
                        prerelease: false,
                        new[]
                        {
                            new GitHubReleaseAssetInfo(
                                "visio_eddx_viewer.exe",
                                "https://github.com/octocat/eddx-viewer/releases/download/v1.2.0/visio_eddx_viewer.exe",
                                AppUpdater.MaxExecutableBytes + 1,
                                "sha256:" + validHash)
                        }))
                })
                {
                    DownloadedUpdate res = AppUpdater.CheckAndDownloadUpdateAsync(
                        client,
                        "octocat/eddx-viewer",
                        currentVersion,
                        currentExe,
                        CancellationToken.None).GetAwaiter().GetResult();
                    TestAssert.Null(res);
                    TestAssert.Equal(0, client.DownloadFileCalls);
                }

                // 7. Non-PE payload rejected and temp file deleted.
                byte[] nonPeBytes = Encoding.UTF8.GetBytes("NOT_A_PE_BINARY");
                string nonPeHash = ComputeBytesSha256Hex(nonPeBytes);
                string nonPeTempPath = null;
                using (var client = new FakeUpdateClient
                {
                    OnGetLatestRelease = (_, _, _) => Task.FromResult(new GitHubReleaseInfo(
                        "v1.2.0",
                        "https://github.com/octocat/eddx-viewer/releases/tag/v1.2.0",
                        draft: false,
                        prerelease: false,
                        new[]
                        {
                            new GitHubReleaseAssetInfo(
                                "visio_eddx_viewer.exe",
                                "https://github.com/octocat/eddx-viewer/releases/download/v1.2.0/visio_eddx_viewer.exe",
                                nonPeBytes.Length,
                                "sha256:" + nonPeHash)
                        })),
                    OnDownloadFile = (_, _, dest, _, _) =>
                    {
                        nonPeTempPath = dest;
                        File.WriteAllBytes(dest, nonPeBytes);
                        return Task.FromResult((long)nonPeBytes.Length);
                    }
                })
                {
                    DownloadedUpdate res = AppUpdater.CheckAndDownloadUpdateAsync(
                        client,
                        "octocat/eddx-viewer",
                        currentVersion,
                        currentExe,
                        CancellationToken.None,
                        requirePeHeader: true).GetAwaiter().GetResult();
                    TestAssert.Null(res, "Non-PE payload must be rejected when requirePeHeader is true.");
                    TestAssert.NotNull(nonPeTempPath);
                    TestAssert.False(File.Exists(nonPeTempPath), "Non-PE temp file must be deleted.");
                }

                // 8. Draft and prerelease releases ignored.
                foreach (bool isDraft in new[] { true, false })
                {
                    using (var client = new FakeUpdateClient
                    {
                        OnGetLatestRelease = (_, _, _) => Task.FromResult(new GitHubReleaseInfo(
                            "v1.2.0",
                            "https://github.com/octocat/eddx-viewer/releases/tag/v1.2.0",
                            draft: isDraft,
                            prerelease: !isDraft,
                            new[]
                            {
                                new GitHubReleaseAssetInfo(
                                    "visio_eddx_viewer.exe",
                                    "https://github.com/octocat/eddx-viewer/releases/download/v1.2.0/visio_eddx_viewer.exe",
                                    validPayload.Length,
                                    "sha256:" + validHash)
                            }))
                    })
                    {
                        DownloadedUpdate res = AppUpdater.CheckAndDownloadUpdateAsync(
                            client,
                            "octocat/eddx-viewer",
                            currentVersion,
                            currentExe,
                            CancellationToken.None).GetAwaiter().GetResult();
                        TestAssert.Null(res, "Draft/prerelease must be ignored.");
                        TestAssert.Equal(0, client.DownloadFileCalls);
                    }
                }

                // 9. Null release (403/404) and cancellation exit cleanly.
                using (var client = new FakeUpdateClient())
                {
                    DownloadedUpdate res = AppUpdater.CheckAndDownloadUpdateAsync(
                        client,
                        "octocat/eddx-viewer",
                        currentVersion,
                        currentExe,
                        CancellationToken.None).GetAwaiter().GetResult();
                    TestAssert.Null(res);
                }

                using (var cts = new CancellationTokenSource())
                using (var client = new FakeUpdateClient
                {
                    OnGetLatestRelease = (_, _, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        return Task.FromResult<GitHubReleaseInfo>(null);
                    }
                })
                {
                    cts.Cancel();
                    TestAssert.Throws<OperationCanceledException>(() =>
                        AppUpdater.CheckAndDownloadUpdateAsync(
                            client,
                            "octocat/eddx-viewer",
                            currentVersion,
                            currentExe,
                            cts.Token).GetAwaiter().GetResult());
                }
            }
        }

        public static void VerifyAtomicSwapRollbackRestartArgsAndCleanup()
        {
            using (TempTestDirectory tempDir = new TempTestDirectory("AutoUpdateSwap"))
            {
                string exePath = tempDir.GetFilePath("visio_eddx_viewer.exe");
                string tempUpdatePath = tempDir.GetFilePath("visio_eddx_viewer.exe.123.abcd1234.update.tmp");
                string openDocPath = tempDir.GetFilePath("diagram with spaces.vsdx");
                byte[] oldBytes = CreateFakePeBytes("OLD_BINARY_1.1.0");
                byte[] newBytes = CreateFakePeBytes("NEW_BINARY_1.2.0");

                File.WriteAllBytes(exePath, oldBytes);
                File.WriteAllBytes(tempUpdatePath, newBytes);
                File.WriteAllText(openDocPath, "dummy");

                ProcessStartInfo capturedStartInfo = null;
                bool applied = AppUpdater.TryApplyAndRestart(
                    exePath,
                    tempUpdatePath,
                    new Version(1, 1, 0, 0),
                    new Version(1, 2, 0, 0),
                    openDocPath,
                    psi =>
                    {
                        capturedStartInfo = psi;
                        return true;
                    });

                TestAssert.True(applied, "Expected atomic swap and restart to succeed.");
                TestAssert.False(File.Exists(tempUpdatePath), "Downloaded temp file should have been moved.");
                TestAssert.Equal(
                    Encoding.UTF8.GetString(newBytes),
                    Encoding.UTF8.GetString(File.ReadAllBytes(exePath)),
                    "Current executable should contain new binary bytes.");

                string[] restart = capturedStartInfo.Arguments.Split(' ');
                string flag = Array.Find(restart, arg => arg.StartsWith(AppUpdater.BackupFlag, StringComparison.Ordinal));
                TestAssert.NotNull(flag);
                string backupPath = exePath + "." + flag.Substring(AppUpdater.BackupFlag.Length) + ".bak";
                TestAssert.True(File.Exists(backupPath), "Backup .bak file must exist.");
                TestAssert.Equal(
                    Encoding.UTF8.GetString(oldBytes),
                    Encoding.UTF8.GetString(File.ReadAllBytes(backupPath)),
                    "Backup .bak file must preserve old binary bytes.");

                TestAssert.NotNull(capturedStartInfo);
                TestAssert.Equal(exePath, capturedStartInfo.FileName);
                TestAssert.False(capturedStartInfo.UseShellExecute);
                TestAssert.Contains("--update-applied", capturedStartInfo.Arguments);
                TestAssert.Contains("--updated-from=1.1.0", capturedStartInfo.Arguments);
                TestAssert.Contains("\"" + openDocPath + "\"", capturedStartInfo.Arguments);

                // Round-trip restart args through ParseStartupFlags & App.ExtractFirstFileArgument.
                string[] roundTripArgs =
                {
                    AppUpdater.UpdateAppliedFlag,
                    AppUpdater.UpdatedFromFlagPrefix + "1.1.0",
                    openDocPath
                };
                UpdateStartupFlags flags = AppUpdater.ParseStartupFlags(roundTripArgs);
                TestAssert.True(flags.UpdateApplied);
                TestAssert.Equal("1.1.0", flags.UpdatedFromVersion);
                TestAssert.Equal(openDocPath, App.ExtractFirstFileArgument(roundTripArgs));

                // Rollback when processStarter returns false.
                string failedTemp1 = tempDir.GetFilePath("visio_eddx_viewer.exe.fail1.update.tmp");
                File.WriteAllBytes(failedTemp1, CreateFakePeBytes("BAD_1.3.0"));
                bool rollbackFalse = AppUpdater.TryApplyAndRestart(
                    exePath,
                    failedTemp1,
                    new Version(1, 2, 0, 0),
                    new Version(1, 3, 0, 0),
                    null,
                    _ => false);
                TestAssert.False(rollbackFalse);
                TestAssert.Equal(
                    Encoding.UTF8.GetString(newBytes),
                    Encoding.UTF8.GetString(File.ReadAllBytes(exePath)),
                    "Rollback on false starter must restore previous executable.");

                // Rollback when processStarter throws.
                string failedTemp2 = tempDir.GetFilePath("visio_eddx_viewer.exe.fail2.update.tmp");
                File.WriteAllBytes(failedTemp2, CreateFakePeBytes("BAD_1.4.0"));
                bool rollbackThrow = AppUpdater.TryApplyAndRestart(
                    exePath,
                    failedTemp2,
                    new Version(1, 2, 0, 0),
                    new Version(1, 4, 0, 0),
                    null,
                    _ => throw new InvalidOperationException("Simulated launch failure"));
                TestAssert.False(rollbackThrow);
                TestAssert.Equal(
                    Encoding.UTF8.GetString(newBytes),
                    Encoding.UTF8.GetString(File.ReadAllBytes(exePath)),
                    "Rollback on throwing starter must restore previous executable.");

                // Another instance, a previous version or a user may own every other artifact.
                string personal = tempDir.GetFilePath("visio_eddx_viewer.personal.bak");
                File.WriteAllText(personal, "personal");
                string unlockedBak = tempDir.GetFilePath("visio_eddx_viewer.exe.1.0.0.bak");
                string unlockedBaseBak = tempDir.GetFilePath("visio_eddx_viewer.99999.bak");
                string unlockedTmp = tempDir.GetFilePath("visio_eddx_viewer.exe.555.deadbeef.update.tmp");
                string lockedBak = tempDir.GetFilePath("visio_eddx_viewer.exe.0.9.0.bak");
                File.WriteAllText(unlockedBak, "old");
                File.WriteAllText(unlockedBaseBak, "old");
                File.WriteAllText(unlockedTmp, "tmp");
                File.WriteAllText(lockedBak, "locked");

                using (new FileStream(lockedBak, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    AppUpdater.CleanupResidualFiles(exePath);
                    TestAssert.True(File.Exists(backupPath));
                    AppUpdater.CleanupResidualFiles(exePath, restart);
                    TestAssert.False(File.Exists(backupPath));
                    TestAssert.True(File.Exists(personal));
                }

                TestAssert.True(File.Exists(exePath), "Current executable must not be deleted by cleanup.");
                TestAssert.True(File.Exists(unlockedBak));
                TestAssert.True(File.Exists(unlockedBaseBak));
                TestAssert.True(File.Exists(unlockedTmp));
                TestAssert.True(File.Exists(lockedBak), "Locked backup should remain untouched without throwing.");
            }
        }

        private sealed class InMemoryAppSettingsBackend : IAppSettingsBackend
        {
            private readonly Dictionary<string, bool> _boolValues = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, string> _stringValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public bool? ReadBool(string valueName)
            {
                return _boolValues.TryGetValue(valueName, out bool value) ? value : (bool?)null;
            }

            public void WriteBool(string valueName, bool value)
            {
                _boolValues[valueName] = value;
            }

            public string ReadString(string valueName)
            {
                return _stringValues.TryGetValue(valueName, out string value) ? value : null;
            }

            public void WriteString(string valueName, string value)
            {
                _stringValues[valueName] = value;
            }
        }

        public static void VerifySettingsStorePersistenceAndDefaultOn()
        {
            TestAssert.Equal(@"Software\EddxViewer\Settings", AppSettingsStore.DefaultRegistrySubKeyPath);
            TestAssert.True(AppSettingsStore.DefaultAutoUpdateEnabled);
            TestAssert.False(AppSettingsStore.DefaultUseNativeVisioDefault, "Default Visio viewer must be managed (자체 뷰어).");

            var memoryBackend = new InMemoryAppSettingsBackend();
            var memoryStore = new AppSettingsStore(memoryBackend);
            TestAssert.True(memoryStore.GetAutoUpdateEnabled(), "Default auto-update setting must be ON.");
            TestAssert.False(memoryStore.SetAutoUpdateEnabled(false));
            TestAssert.False(memoryStore.GetAutoUpdateEnabled());
            TestAssert.True(memoryStore.ToggleAutoUpdateEnabled());
            TestAssert.True(memoryStore.GetAutoUpdateEnabled());
            TestAssert.False(memoryStore.ToggleAutoUpdateEnabled());
            TestAssert.False(memoryStore.GetAutoUpdateEnabled());

            TestAssert.False(memoryStore.GetUseNativeVisioDefault(), "Default Visio viewer setting must be managed (false).");
            TestAssert.True(memoryStore.SetUseNativeVisioDefault(true));
            TestAssert.True(memoryStore.GetUseNativeVisioDefault());
            TestAssert.False(memoryStore.ToggleUseNativeVisioDefault());
            TestAssert.False(memoryStore.GetUseNativeVisioDefault());
            TestAssert.True(memoryStore.ToggleUseNativeVisioDefault());
            TestAssert.True(memoryStore.GetUseNativeVisioDefault());

            const string testParentKey = @"Software\EddxViewer\Tests";
            string testSubKey = testParentKey + @"\Settings_" + Guid.NewGuid().ToString("N");
            try
            {
                var store = new AppSettingsStore(new RegistryAppSettingsBackend(testSubKey));
                TestAssert.Equal("", store.GetDiagramBackground());
                store.SetDiagramBackground("#d8ecff");
                TestAssert.True(store.GetAutoUpdateEnabled(), "Missing registry key must default to ON.");
                TestAssert.False(store.GetUseNativeVisioDefault(), "Missing registry key must default to managed Visio viewer.");

                store.SetAutoUpdateEnabled(false);
                store.SetUseNativeVisioDefault(true);
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(testSubKey, writable: false))
                {
                    TestAssert.NotNull(key, "Settings registry key should be created on write.");
                    TestAssert.Equal(RegistryValueKind.DWord, key.GetValueKind(AppSettingsStore.AutoUpdateEnabledValueName));
                    TestAssert.Equal(0, key.GetValue(AppSettingsStore.AutoUpdateEnabledValueName));
                    TestAssert.Equal(RegistryValueKind.DWord, key.GetValueKind(AppSettingsStore.UseNativeVisioDefaultValueName));
                    TestAssert.Equal(1, key.GetValue(AppSettingsStore.UseNativeVisioDefaultValueName));
                }

                var reloadedOff = new AppSettingsStore(new RegistryAppSettingsBackend(testSubKey));
                TestAssert.Equal("#D8ECFF", reloadedOff.GetDiagramBackground());
                reloadedOff.SetDiagramBackground("");
                TestAssert.False(reloadedOff.GetAutoUpdateEnabled(), "Persisted OFF value must reload as false.");
                TestAssert.True(reloadedOff.GetUseNativeVisioDefault(), "Persisted Native Visio default must reload as true.");

                reloadedOff.SetAutoUpdateEnabled(true);
                reloadedOff.SetUseNativeVisioDefault(false);
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(testSubKey, writable: false))
                {
                    TestAssert.NotNull(key);
                    TestAssert.Equal(RegistryValueKind.DWord, key.GetValueKind(AppSettingsStore.AutoUpdateEnabledValueName));
                    TestAssert.Equal(1, key.GetValue(AppSettingsStore.AutoUpdateEnabledValueName));
                    TestAssert.Equal(RegistryValueKind.DWord, key.GetValueKind(AppSettingsStore.UseNativeVisioDefaultValueName));
                    TestAssert.Equal(0, key.GetValue(AppSettingsStore.UseNativeVisioDefaultValueName));
                }

                var reloadedOn = new AppSettingsStore(new RegistryAppSettingsBackend(testSubKey));
                TestAssert.Equal("", reloadedOn.GetDiagramBackground());
                TestAssert.True(reloadedOn.GetAutoUpdateEnabled(), "Persisted ON value must reload as true.");
                TestAssert.False(reloadedOn.GetUseNativeVisioDefault(), "Persisted managed Visio default must reload as false.");

                // Unexpected registry value type falls back safely to defaults.
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(testSubKey, writable: true))
                {
                    TestAssert.NotNull(key);
                    key.SetValue(AppSettingsStore.AutoUpdateEnabledValueName, "invalid_bool", RegistryValueKind.String);
                    key.SetValue(AppSettingsStore.UseNativeVisioDefaultValueName, "invalid_bool", RegistryValueKind.String);
                }

                var reloadedInvalid = new AppSettingsStore(new RegistryAppSettingsBackend(testSubKey));
                TestAssert.True(reloadedInvalid.GetAutoUpdateEnabled(), "Invalid registry value must fall back to default ON.");
                TestAssert.False(reloadedInvalid.GetUseNativeVisioDefault(), "Invalid registry value must fall back to default managed Visio viewer.");
            }
            finally
            {
#pragma warning disable CA1031 // Best-effort test registry cleanup
                try
                {
                    Registry.CurrentUser.DeleteSubKeyTree(testSubKey, throwOnMissingSubKey: false);
                    using (RegistryKey parent = Registry.CurrentUser.OpenSubKey(testParentKey, writable: false))
                    {
                        if (parent != null && parent.SubKeyCount == 0 && parent.ValueCount == 0)
                        {
                            Registry.CurrentUser.DeleteSubKey(testParentKey, throwOnMissingSubKey: false);
                        }
                    }
                }
                catch
                {
                }
#pragma warning restore CA1031
            }
        }

        public static void VerifyManualUpdateCheckAndDownloadFlow()
        {
            using (TempTestDirectory tempDir = new TempTestDirectory("AutoUpdateManual"))
            {
                string currentExe = tempDir.GetFilePath("visio_eddx_viewer.exe");
                // WinVerifyTrust needs complete PE files even for unsigned builds.
                File.Copy(typeof(AppUpdaterTests).Assembly.Location, currentExe);
                byte[] validPayload = File.ReadAllBytes(typeof(AppUpdater).Assembly.Location);
                string validHash = ComputeBytesSha256Hex(validPayload);
                Version currentVersion = new Version(1, 1, 0, 0);

                // 1. Offline fast-fail returns NetworkError with 0 client calls.
                using (var client = new FakeUpdateClient())
                {
                    UpdateCheckResult res = AppUpdater.CheckForUpdateAsync(
                        client,
                        "octocat/eddx-viewer",
                        currentVersion,
                        CancellationToken.None,
                        isNetworkAvailable: () => false).GetAwaiter().GetResult();
                    TestAssert.Equal(UpdateCheckStatus.NetworkError, res.Status);
                    TestAssert.False(string.IsNullOrWhiteSpace(res.ErrorMessage));
                    TestAssert.Equal(0, client.GetLatestCalls, "Offline check must not call client.");
                }

                // 2. Network exception from client returns NetworkError.
                using (var client = new FakeUpdateClient
                {
                    OnGetLatestRelease = (_, _, _) =>
                        throw new UpdateClientException(UpdateClientErrorKind.NetworkError, "offline")
                })
                {
                    UpdateCheckResult res = AppUpdater.CheckForUpdateAsync(
                        client,
                        "octocat/eddx-viewer",
                        currentVersion,
                        CancellationToken.None,
                        isNetworkAvailable: () => true).GetAwaiter().GetResult();
                    TestAssert.Equal(UpdateCheckStatus.NetworkError, res.Status);
                    TestAssert.False(string.IsNullOrWhiteSpace(res.ErrorMessage));
                }

                // 3. Non-cancelled TaskCanceledException (timeout) returns NetworkError.
                using (var client = new FakeUpdateClient
                {
                    OnGetLatestRelease = (_, _, _) => throw new TaskCanceledException("timeout")
                })
                {
                    UpdateCheckResult res = AppUpdater.CheckForUpdateAsync(
                        client,
                        "octocat/eddx-viewer",
                        currentVersion,
                        CancellationToken.None,
                        isNetworkAvailable: () => true).GetAwaiter().GetResult();
                    TestAssert.Equal(UpdateCheckStatus.NetworkError, res.Status);
                    TestAssert.False(string.IsNullOrWhiteSpace(res.ErrorMessage));
                }

                // 4. Rate-limited response returns ApiError mentioning Rate Limit.
                using (var client = new FakeUpdateClient
                {
                    OnGetLatestRelease = (_, _, _) =>
                        throw new UpdateClientException(UpdateClientErrorKind.RateLimited, "403")
                })
                {
                    UpdateCheckResult res = AppUpdater.CheckForUpdateAsync(
                        client,
                        "octocat/eddx-viewer",
                        currentVersion,
                        CancellationToken.None,
                        isNetworkAvailable: () => true).GetAwaiter().GetResult();
                    TestAssert.Equal(UpdateCheckStatus.ApiError, res.Status);
                    TestAssert.Contains("Rate Limit", res.ErrorMessage);
                }

                // 5. Same version (v1.1.0 vs 1.1.0.0) and null (404) return UpToDate.
                using (var client = new FakeUpdateClient
                {
                    OnGetLatestRelease = (_, _, _) => Task.FromResult(new GitHubReleaseInfo(
                        "v1.1.0",
                        "https://github.com/octocat/eddx-viewer/releases/tag/v1.1.0",
                        draft: false,
                        prerelease: false,
                        Array.Empty<GitHubReleaseAssetInfo>()))
                })
                {
                    UpdateCheckResult res = AppUpdater.CheckForUpdateAsync(
                        client,
                        "octocat/eddx-viewer",
                        currentVersion,
                        CancellationToken.None,
                        isNetworkAvailable: () => true).GetAwaiter().GetResult();
                    TestAssert.Equal(UpdateCheckStatus.UpToDate, res.Status);
                    TestAssert.Equal(currentVersion, res.CurrentVersion);
                }

                using (var client = new FakeUpdateClient())
                {
                    UpdateCheckResult res = AppUpdater.CheckForUpdateAsync(
                        client,
                        "octocat/eddx-viewer",
                        currentVersion,
                        CancellationToken.None,
                        isNetworkAvailable: () => true).GetAwaiter().GetResult();
                    TestAssert.Equal(UpdateCheckStatus.UpToDate, res.Status);
                }

                // 6. Newer version returns UpdateAvailable, then DownloadVerifiedUpdateAsync succeeds and rejects tamper.
                UpdateCheckResult availableResult;
                using (var client = new FakeUpdateClient
                {
                    OnGetLatestRelease = (_, _, _) => Task.FromResult(new GitHubReleaseInfo(
                        "v1.2.0",
                        "https://github.com/octocat/eddx-viewer/releases/tag/v1.2.0",
                        draft: false,
                        prerelease: false,
                        new[]
                        {
                            new GitHubReleaseAssetInfo(
                                "visio_eddx_viewer.exe",
                                "https://github.com/octocat/eddx-viewer/releases/download/v1.2.0/visio_eddx_viewer.exe",
                                validPayload.Length,
                                "sha256:" + validHash)
                        }))
                })
                {
                    availableResult = AppUpdater.CheckForUpdateAsync(
                        client,
                        "octocat/eddx-viewer",
                        currentVersion,
                        CancellationToken.None,
                        isNetworkAvailable: () => true).GetAwaiter().GetResult();
                }

                TestAssert.Equal(UpdateCheckStatus.UpdateAvailable, availableResult.Status);
                TestAssert.Equal(currentVersion, availableResult.CurrentVersion);
                TestAssert.NotNull(availableResult.AvailableUpdate);
                TestAssert.Equal(new Version(1, 2, 0, 0), availableResult.AvailableUpdate.TargetVersion);

                using (var client = new FakeUpdateClient
                {
                    OnDownloadFile = (_, _, dest, _, _) =>
                    {
                        File.WriteAllBytes(dest, validPayload);
                        return Task.FromResult((long)validPayload.Length);
                    }
                })
                {
                    UpdateDownloadResult dlOk = AppUpdater.DownloadVerifiedUpdateAsync(
                        client,
                        availableResult.AvailableUpdate,
                        currentVersion,
                        currentExe,
                        CancellationToken.None).GetAwaiter().GetResult();
                    TestAssert.True(dlOk.Succeeded, "Expected verified manual download to succeed.");
                    TestAssert.NotNull(dlOk.Update);
                    TestAssert.True(File.Exists(dlOk.Update.TempFilePath));
                    AppUpdater.TryDeleteFile(dlOk.Update.TempFilePath);
                }

                byte[] tamperedPayload = (byte[])validPayload.Clone();
                tamperedPayload[tamperedPayload.Length - 1] ^= 0xFF;
                string tamperedTemp = null;
                using (var client = new FakeUpdateClient
                {
                    OnDownloadFile = (_, _, dest, _, _) =>
                    {
                        tamperedTemp = dest;
                        File.WriteAllBytes(dest, tamperedPayload);
                        return Task.FromResult((long)tamperedPayload.Length);
                    }
                })
                {
                    UpdateDownloadResult dlFail = AppUpdater.DownloadVerifiedUpdateAsync(
                        client,
                        availableResult.AvailableUpdate,
                        currentVersion,
                        currentExe,
                        CancellationToken.None).GetAwaiter().GetResult();
                    TestAssert.False(dlFail.Succeeded, "Tampered manual download must fail.");
                    TestAssert.False(string.IsNullOrWhiteSpace(dlFail.ErrorMessage));
                    TestAssert.NotNull(tamperedTemp);
                    TestAssert.False(File.Exists(tamperedTemp), "Tampered manual download temp file must be deleted.");
                }
            }
        }

        public static void VerifyThemeSettingsPersistenceAndSystemResolution()
        {
            TestAssert.Equal(AppThemeMode.System, AppSettingsStore.DefaultThemeMode);
            TestAssert.Equal("ThemeMode", AppSettingsStore.ThemeModeValueName);

            var memoryStore = new AppSettingsStore(new InMemoryAppSettingsBackend());
            TestAssert.Equal(AppThemeMode.System, memoryStore.GetThemeMode(), "Default theme mode must be System.");
            TestAssert.Equal(AppThemeMode.Dark, memoryStore.SetThemeMode(AppThemeMode.Dark));
            TestAssert.Equal(AppThemeMode.Dark, memoryStore.GetThemeMode());
            TestAssert.Equal(AppThemeMode.Light, memoryStore.SetThemeMode(AppThemeMode.Light));
            TestAssert.Equal(AppThemeMode.Light, memoryStore.GetThemeMode());
            TestAssert.Equal(AppThemeMode.System, memoryStore.SetThemeMode(AppThemeMode.System));
            TestAssert.Equal(AppThemeMode.System, memoryStore.GetThemeMode());

            TestAssert.False(AppThemeManager.ResolveEffectiveIsDark(AppThemeMode.Light, () => true));
            TestAssert.True(AppThemeManager.ResolveEffectiveIsDark(AppThemeMode.Dark, () => false));
            TestAssert.True(AppThemeManager.ResolveEffectiveIsDark(AppThemeMode.System, () => true));
            TestAssert.False(AppThemeManager.ResolveEffectiveIsDark(AppThemeMode.System, () => false));

            TestAssert.Equal("라이트", AppThemeManager.FormatThemeModeDescription(AppThemeMode.Light, false));
            TestAssert.Equal("다크", AppThemeManager.FormatThemeModeDescription(AppThemeMode.Dark, true));
            TestAssert.Equal("시스템 설정 (다크)", AppThemeManager.FormatThemeModeDescription(AppThemeMode.System, true));
            TestAssert.Equal("시스템 설정 (라이트)", AppThemeManager.FormatThemeModeDescription(AppThemeMode.System, false));

            // Verify Light and Dark palettes define the exact same brush keys and freeze all brushes.
            System.Windows.ResourceDictionary lightDict = AppThemeManager.BuildThemeDictionary(isDark: false);
            System.Windows.ResourceDictionary darkDict = AppThemeManager.BuildThemeDictionary(isDark: true);
            TestAssert.Equal(lightDict.Count, darkDict.Count, "Light and Dark theme palettes must expose identical key counts.");
            foreach (object key in lightDict.Keys)
            {
                TestAssert.True(darkDict.Contains(key), $"Dark palette is missing key '{key}'.");
                if (lightDict[key] is System.Windows.Media.SolidColorBrush lb)
                {
                    TestAssert.True(lb.IsFrozen, $"Light brush '{key}' must be frozen.");
                }
                if (darkDict[key] is System.Windows.Media.SolidColorBrush db)
                {
                    TestAssert.True(db.IsFrozen, $"Dark brush '{key}' must be frozen.");
                }
            }

            // Isolated HKCU registry round-trip (independent of executable directory).
            const string testParentKey = @"Software\EddxViewer\Tests";
            string testSubKey = testParentKey + @"\Theme_" + Guid.NewGuid().ToString("N");
            try
            {
                var store1 = new AppSettingsStore(new RegistryAppSettingsBackend(testSubKey));
                TestAssert.Equal(AppThemeMode.System, store1.GetThemeMode());

                store1.SetThemeMode(AppThemeMode.Dark);
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(testSubKey, writable: false))
                {
                    TestAssert.NotNull(key);
                    TestAssert.Equal(RegistryValueKind.String, key.GetValueKind(AppSettingsStore.ThemeModeValueName));
                    TestAssert.Equal("Dark", key.GetValue(AppSettingsStore.ThemeModeValueName) as string);
                }

                // Separate instance simulates another exe path on the same machine.
                var store2 = new AppSettingsStore(new RegistryAppSettingsBackend(testSubKey));
                TestAssert.Equal(AppThemeMode.Dark, store2.GetThemeMode());

                store2.SetThemeMode(AppThemeMode.Light);
                var store3 = new AppSettingsStore(new RegistryAppSettingsBackend(testSubKey));
                TestAssert.Equal(AppThemeMode.Light, store3.GetThemeMode());

                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(testSubKey, writable: true))
                {
                    TestAssert.NotNull(key);
                    key.SetValue(AppSettingsStore.ThemeModeValueName, "UnknownTheme", RegistryValueKind.String);
                }

                var storeInvalid = new AppSettingsStore(new RegistryAppSettingsBackend(testSubKey));
                TestAssert.Equal(AppThemeMode.System, storeInvalid.GetThemeMode(), "Invalid ThemeMode must fall back to System.");
            }
            finally
            {
#pragma warning disable CA1031 // Best-effort test registry cleanup
                try
                {
                    Registry.CurrentUser.DeleteSubKeyTree(testSubKey, throwOnMissingSubKey: false);
                    using (RegistryKey parent = Registry.CurrentUser.OpenSubKey(testParentKey, writable: false))
                    {
                        if (parent != null && parent.SubKeyCount == 0 && parent.ValueCount == 0)
                        {
                            Registry.CurrentUser.DeleteSubKey(testParentKey, throwOnMissingSubKey: false);
                        }
                    }
                }
                catch
                {
                }
#pragma warning restore CA1031
            }
        }

        public static void VerifyPowerShellMakeSha256ScriptContract()
        {
            string repoRoot = RepoLocator.FindRepoRoot();
            string scriptPath = Path.Combine(repoRoot, "Tools", "make_sha256.ps1");
            TestAssert.True(File.Exists(scriptPath), $"Missing {scriptPath}");

            string scriptText = File.ReadAllText(scriptPath);
            TestAssert.Contains("param(", scriptText, StringComparison.OrdinalIgnoreCase);
            TestAssert.Contains("ExePath", scriptText, StringComparison.OrdinalIgnoreCase);
            TestAssert.Contains("ProjectPath", scriptText, StringComparison.OrdinalIgnoreCase);
            TestAssert.Contains("ManifestPath", scriptText, StringComparison.OrdinalIgnoreCase);

            Type parserType = Type.GetType(
                "System.Management.Automation.Language.Parser, System.Management.Automation, Version=3.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35",
                throwOnError: false);
            TestAssert.NotNull(parserType, "Windows PowerShell Parser must be available on net48.");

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
                TestAssert.Equal(0, parseErrors.Length, $"PowerShell syntax error in make_sha256.ps1: {firstErr}");
            }
        }
    }
}
