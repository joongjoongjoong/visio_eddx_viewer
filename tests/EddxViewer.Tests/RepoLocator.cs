using System;
using System.IO;

namespace EddxViewer.Tests
{
    internal sealed class TempTestDirectory : IDisposable
    {
        public string RootPath { get; }

        public TempTestDirectory(string prefix = "EddxViewerTests")
        {
            RootPath = Path.Combine(
                Path.GetTempPath(),
                prefix + "_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(RootPath);
        }

        public string GetFilePath(string fileName)
        {
            return Path.Combine(RootPath, fileName);
        }

        public void Dispose()
        {
#pragma warning disable CA1031 // Best-effort cleanup of temp test directory
            try
            {
                if (Directory.Exists(RootPath))
                {
                    Directory.Delete(RootPath, recursive: true);
                }
            }
            catch
            {
                // Ignore transient file locks on temp cleanup
            }
#pragma warning restore CA1031
        }
    }

    internal static class RepoLocator
    {
        private static string _cachedRoot;

        public static string FindRepoRoot()
        {
            if (!string.IsNullOrEmpty(_cachedRoot))
            {
                return _cachedRoot;
            }

            string[] startCandidates =
            {
                AppDomain.CurrentDomain.BaseDirectory,
                Directory.GetCurrentDirectory()
            };

            foreach (string candidate in startCandidates)
            {
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    continue;
                }

                DirectoryInfo dir = new DirectoryInfo(candidate);
                while (dir != null)
                {
                    string csproj = Path.Combine(dir.FullName, "EddxViewer.csproj");
                    if (File.Exists(csproj))
                    {
                        _cachedRoot = dir.FullName;
                        return _cachedRoot;
                    }

                    dir = dir.Parent;
                }
            }

            throw new InvalidOperationException("Could not locate repository root containing EddxViewer.csproj.");
        }
    }
}
