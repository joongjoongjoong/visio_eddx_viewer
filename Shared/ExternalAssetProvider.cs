using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace EddxViewer.Shared
{
    public static class ExternalAssetProvider
    {
        private const string EdrawRootEnvVar = "EDDX_EDRAW_ROOT";
        private const int MaxMissingKeyEntries = 2048;

        private static readonly string[] DefaultInstallRoots =
        {
            @"C:\Program Files\Edrawsoft\EdrawMax",
            @"C:\Program Files (x86)\Edrawsoft\EdrawMax"
        };

        private static readonly string[] TextureExtensions =
        {
            ".jpg",
            ".png",
            ".bmp",
            ".jpeg"
        };

        private static readonly object StateLock = new object();
        private static readonly LruCache<string, BitmapSource> MarkCache =
            new LruCache<string, BitmapSource>(256, StringComparer.OrdinalIgnoreCase);
        private static readonly LruCache<string, BitmapSource> TextureCache =
            new LruCache<string, BitmapSource>(128, StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> MissingMarkKeys =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> MissingTextureKeys =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static Dictionary<string, string> _markSheetIndex;
        private static string _indexedEnvRoot;

        internal static void ClearCaches()
        {
            MarkCache.Clear();
            TextureCache.Clear();
        }

        public static BitmapSource TryGetEdrawMarkBitmap(string markGroupName, string markName)
        {
            if (string.IsNullOrWhiteSpace(markName))
            {
                return null;
            }

            SyncEnvironmentOverrideIfNeeded();

            string group = (markGroupName ?? string.Empty).Trim();
            string name = markName.Trim();
            string cacheKey = group + "|" + name;

            if (MarkCache.TryGetValue(cacheKey, out BitmapSource cached))
            {
                return cached;
            }

            lock (StateLock)
            {
                if (MissingMarkKeys.Contains(cacheKey))
                {
                    return null;
                }
            }

            string resolvedPath = ResolveMarkFilePath(group, name, out bool indexIoError);
            if (string.IsNullOrEmpty(resolvedPath) || !File.Exists(resolvedPath))
            {
                if (!indexIoError)
                {
                    RecordConfirmedMissing(MissingMarkKeys, cacheKey);
                }

                return null;
            }

            BitmapSource loaded = TryLoadBitmapFromDisk(resolvedPath, "TryGetEdrawMarkBitmap");
            if (loaded != null)
            {
                MarkCache.Set(cacheKey, loaded);
            }

            return loaded;
        }

        public static BitmapSource TryGetEdrawTextureBitmap(string texturePath, int textureId)
        {
            if (string.IsNullOrWhiteSpace(texturePath) && textureId <= 0)
            {
                return null;
            }

            SyncEnvironmentOverrideIfNeeded();

            string trimmedPath = (texturePath ?? string.Empty).Trim();
            string cacheKey = textureId.ToString(CultureInfo.InvariantCulture) + "|" + trimmedPath;

            if (TextureCache.TryGetValue(cacheKey, out BitmapSource cached))
            {
                return cached;
            }

            lock (StateLock)
            {
                if (MissingTextureKeys.Contains(cacheKey))
                {
                    return null;
                }
            }

            string foundPath = ResolveTextureFilePath(trimmedPath, textureId);
            if (string.IsNullOrEmpty(foundPath))
            {
                RecordConfirmedMissing(MissingTextureKeys, cacheKey);
                return null;
            }

            BitmapSource loaded = TryLoadBitmapFromDisk(foundPath, "TryGetEdrawTextureBitmap");
            if (loaded != null)
            {
                TextureCache.Set(cacheKey, loaded);
            }

            return loaded;
        }

        private static string ResolveMarkFilePath(string groupName, string markName, out bool ioError)
        {
            ioError = false;

            Dictionary<string, string> index = GetOrBuildMarkSheetIndex(out bool indexFailedWithIo);
            if (indexFailedWithIo)
            {
                ioError = true;
            }

            if (index != null)
            {
                if (!string.IsNullOrEmpty(groupName) &&
                    index.TryGetValue(groupName + "|" + markName, out string exactPath))
                {
                    return exactPath;
                }

                if (index.TryGetValue("|" + markName, out string nameOnlyPath))
                {
                    return nameOnlyPath;
                }
            }

            string safeGroup = SanitizeSingleSegment(groupName);
            string safeName = SanitizeSingleSegment(markName);
            if (string.IsNullOrEmpty(safeName))
            {
                return null;
            }

            string[] roots = GetCandidateRoots();
            for (int i = 0; i < roots.Length; i++)
            {
                string root = roots[i];
                if (!PackageXmlHelper.TryResolveSafeDiskPath(root, "marks", out string marksDir) ||
                    !Directory.Exists(marksDir))
                {
                    continue;
                }

                string relPath = !string.IsNullOrEmpty(safeGroup)
                    ? Path.Combine(safeGroup, safeName + ".png")
                    : safeName + ".png";

                if (PackageXmlHelper.TryResolveSafeDiskPath(marksDir, relPath, out string candidate) &&
                    File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        private static string ResolveTextureFilePath(string texturePath, int textureId)
        {
            string normalizedRel = NormalizeTextureRelativeCandidate(texturePath);
            string[] roots = GetCandidateRoots();

            for (int i = 0; i < roots.Length; i++)
            {
                string root = roots[i];
                if (!PackageXmlHelper.TryResolveSafeDiskPath(root, "texture", out string texDir) ||
                    !Directory.Exists(texDir))
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(normalizedRel) &&
                    PackageXmlHelper.TryResolveSafeDiskPath(texDir, normalizedRel, out string pathCandidate) &&
                    File.Exists(pathCandidate))
                {
                    return pathCandidate;
                }

                if (textureId > 0)
                {
                    string idStr = textureId.ToString(CultureInfo.InvariantCulture);
                    for (int e = 0; e < TextureExtensions.Length; e++)
                    {
                        if (PackageXmlHelper.TryResolveSafeDiskPath(texDir, idStr + TextureExtensions[e], out string idCandidate) &&
                            File.Exists(idCandidate))
                        {
                            return idCandidate;
                        }
                    }
                }
            }

            return null;
        }

        private static string NormalizeTextureRelativeCandidate(string texturePath)
        {
            if (string.IsNullOrWhiteSpace(texturePath))
            {
                return null;
            }

            string trimmed = texturePath.Trim().TrimStart('/', '\\');
            if (trimmed.Length == 0)
            {
                return null;
            }

            // Strip optional leading "texture/" prefix while preserving any traversal tokens so TryResolveSafeDiskPath rejects escapes
            if (trimmed.StartsWith("texture/", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("texture\\", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed.Substring("texture/".Length).TrimStart('/', '\\');
            }

            return trimmed.Length > 0 ? trimmed : null;
        }

        private static Dictionary<string, string> GetOrBuildMarkSheetIndex(out bool ioError)
        {
            ioError = false;

            lock (StateLock)
            {
                if (_markSheetIndex != null)
                {
                    return _markSheetIndex;
                }
            }

            var built = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bool transientIoFailure = false;
            string[] roots = GetCandidateRoots();

            for (int i = 0; i < roots.Length; i++)
            {
                string root = roots[i];
                if (!PackageXmlHelper.TryResolveSafeDiskPath(root, @"marks\marksheet\marksheet_en.xml", out string sheetPath) ||
                    !File.Exists(sheetPath))
                {
                    continue;
                }

                try
                {
                    XDocument doc;
                    using (var fs = new FileStream(sheetPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        doc = PackageXmlHelper.LoadXmlSafe(fs);
                    }

                    PopulateMarkSheetEntries(doc, root, built);
                    transientIoFailure = false;
                    break;
                }
                catch (IOException ex)
                {
                    transientIoFailure = true;
                    AppLogger.LogWarning("ExternalAssetProvider", "Transient I/O error reading marksheet_en.xml: " + ex.Message);
                }
                catch (UnauthorizedAccessException ex)
                {
                    transientIoFailure = true;
                    AppLogger.LogWarning("ExternalAssetProvider", "Access error reading marksheet_en.xml: " + ex.Message);
                }
                catch (Exception ex)
                {
                    AppLogger.LogWarning("ExternalAssetProvider", "Failed to parse marksheet_en.xml: " + ex.Message);
                }
            }

            if (transientIoFailure && built.Count == 0)
            {
                ioError = true;
                return built;
            }

            lock (StateLock)
            {
                if (_markSheetIndex == null)
                {
                    _markSheetIndex = built;
                }

                return _markSheetIndex;
            }
        }

        private static void PopulateMarkSheetEntries(XDocument doc, string root, Dictionary<string, string> target)
        {
            if (doc?.Root == null)
            {
                return;
            }

            foreach (XElement grp in doc.Descendants())
            {
                if (!string.Equals(grp.Name.LocalName, "MarkGroup", StringComparison.Ordinal))
                {
                    continue;
                }

                string groupName = ((string)grp.Attribute("Name") ?? string.Empty).Trim();

                foreach (XElement mk in grp.Elements())
                {
                    if (!string.Equals(mk.Name.LocalName, "Mark", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    string markName = ((string)mk.Attribute("Name") ?? string.Empty).Trim();
                    string rawPath = ((string)mk.Attribute("Path") ?? string.Empty).Trim();
                    if (markName.Length == 0 || rawPath.Length == 0)
                    {
                        continue;
                    }

                    string relPath = rawPath.TrimStart('/', '\\');
                    if (!PackageXmlHelper.TryResolveSafeDiskPath(root, relPath, out string fullPath) ||
                        !File.Exists(fullPath))
                    {
                        continue;
                    }

                    target[groupName + "|" + markName] = fullPath;
                    string fallbackKey = "|" + markName;
                    if (!target.ContainsKey(fallbackKey))
                    {
                        target[fallbackKey] = fullPath;
                    }
                }
            }
        }

        private static BitmapImage TryLoadBitmapFromDisk(string filePath, string callerContext)
        {
            try
            {
                var bi = new BitmapImage();
                using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = fs;
                    bi.EndInit();
                }

                bi.Freeze();
                return bi;
            }
            catch (Exception ex)
            {
                // Do NOT cache null or mark as missing on I/O or decode failure so transient locks can recover.
                AppLogger.LogWarning(
                    "ExternalAssetProvider." + callerContext,
                    "Failed to load external asset '" + filePath + "': " + ex.Message);
                return null;
            }
        }

        private static void RecordConfirmedMissing(HashSet<string> missingSet, string key)
        {
            lock (StateLock)
            {
                if (missingSet.Count >= MaxMissingKeyEntries)
                {
                    missingSet.Clear();
                }

                missingSet.Add(key);
            }
        }

        private static void SyncEnvironmentOverrideIfNeeded()
        {
            string currentEnv = ReadEnvRootNormalized();
            lock (StateLock)
            {
                if (string.Equals(_indexedEnvRoot, currentEnv, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                _indexedEnvRoot = currentEnv;
                _markSheetIndex = null;
                MissingMarkKeys.Clear();
                MissingTextureKeys.Clear();
            }

            MarkCache.Clear();
            TextureCache.Clear();
        }

        private static string[] GetCandidateRoots()
        {
            string envRoot = ReadEnvRootNormalized();
            if (string.IsNullOrEmpty(envRoot))
            {
                return DefaultInstallRoots;
            }

            var list = new List<string>(DefaultInstallRoots.Length + 1) { envRoot };
            for (int i = 0; i < DefaultInstallRoots.Length; i++)
            {
                if (!string.Equals(DefaultInstallRoots[i], envRoot, StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(DefaultInstallRoots[i]);
                }
            }

            return list.ToArray();
        }

        private static string ReadEnvRootNormalized()
        {
            try
            {
                string raw = Environment.GetEnvironmentVariable(EdrawRootEnvVar);
                return string.IsNullOrWhiteSpace(raw) ? string.Empty : raw.Trim();
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string SanitizeSingleSegment(string token)
        {
            if (string.IsNullOrWhiteSpace(token))
            {
                return string.Empty;
            }

            string trimmed = token.Trim();
            if (trimmed.IndexOf("..", StringComparison.Ordinal) >= 0)
            {
                return string.Empty;
            }

            var sb = new StringBuilder(trimmed.Length);
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (c == '/' || c == '\\' || c == ':' || c == '*' || c == '?' ||
                    c == '"' || c == '<' || c == '>' || c == '|' || c == '\0')
                {
                    return string.Empty;
                }

                sb.Append(c);
            }

            return sb.ToString();
        }
    }
}
