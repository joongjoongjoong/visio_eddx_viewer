using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace EddxViewer.Shared
{
    internal sealed class UpdateStartupFlags
    {
        public bool UpdateApplied { get; }
        public string UpdatedFromVersion { get; }

        public UpdateStartupFlags(bool updateApplied, string updatedFromVersion)
        {
            UpdateApplied = updateApplied;
            UpdatedFromVersion = updatedFromVersion;
        }
    }

    internal enum UpdateCheckStatus
    {
        NotConfigured,
        UpToDate,
        UpdateAvailable,
        NetworkError,
        ApiError
    }

    internal sealed class AvailableUpdate
    {
        public Version TargetVersion { get; }
        public GitHubReleaseAssetInfo ExeAsset { get; }
        public Uri ExeUri { get; }
        public GitHubReleaseAssetInfo ChecksumAsset { get; }
        public Uri ChecksumUri { get; }
        public string HtmlUrl { get; }

        public AvailableUpdate(
            Version targetVersion,
            GitHubReleaseAssetInfo exeAsset,
            Uri exeUri,
            GitHubReleaseAssetInfo checksumAsset,
            Uri checksumUri,
            string htmlUrl)
        {
            TargetVersion = targetVersion;
            ExeAsset = exeAsset;
            ExeUri = exeUri;
            ChecksumAsset = checksumAsset;
            ChecksumUri = checksumUri;
            HtmlUrl = htmlUrl;
        }
    }

    internal sealed class UpdateCheckResult
    {
        public UpdateCheckStatus Status { get; }
        public Version CurrentVersion { get; }
        public AvailableUpdate AvailableUpdate { get; }
        public string ErrorMessage { get; }

        public UpdateCheckResult(
            UpdateCheckStatus status,
            Version currentVersion,
            AvailableUpdate availableUpdate = null,
            string errorMessage = null)
        {
            Status = status;
            CurrentVersion = currentVersion;
            AvailableUpdate = availableUpdate;
            ErrorMessage = errorMessage;
        }
    }

    internal sealed class UpdateDownloadResult
    {
        public bool Succeeded { get; }
        public DownloadedUpdate Update { get; }
        public string ErrorMessage { get; }

        public UpdateDownloadResult(bool succeeded, DownloadedUpdate update = null, string errorMessage = null)
        {
            Succeeded = succeeded;
            Update = update;
            ErrorMessage = errorMessage;
        }
    }

    internal sealed class DownloadedUpdate
    {
        public Version TargetVersion { get; }
        public string TempFilePath { get; }
        public string Sha256Hex { get; }

        public DownloadedUpdate(Version targetVersion, string tempFilePath, string sha256Hex)
        {
            TargetVersion = targetVersion;
            TempFilePath = tempFilePath;
            Sha256Hex = sha256Hex;
        }
    }

    public static class AppUpdater
    {
        /// <summary>
        /// GitHub repository in "owner/repo" format used for auto-update checks.
        /// </summary>
        public const string GitHubRepository = "joongjoongjoong/visio_eddx_viewer";

        public const string ExpectedAssetFileName = "visio_eddx_viewer.exe";
        public const string ExpectedChecksumAssetFileName = "visio_eddx_viewer.exe.sha256";

        internal const string UpdateAppliedFlag = "--update-applied";
        internal const string UpdatedFromFlagPrefix = "--updated-from=";

        internal const long MaxManifestBytes = 1L * 1024 * 1024;
        internal const long MaxChecksumBytes = 4L * 1024;
        internal const long MaxExecutableBytes = 50L * 1024 * 1024;

        private const string PlaceholderRepo = "YOUR_OWNER/YOUR_REPO";
        private const string GenericPlaceholderRepo = "OWNER/REPO";
        private const string GitHubUserContentSuffix = ".githubusercontent.com";

        public static bool IsRepositoryConfigured(string repository)
        {
            if (string.IsNullOrWhiteSpace(repository))
                return false;

            string trimmed = repository.Trim();
            if (string.Equals(trimmed, PlaceholderRepo, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, GenericPlaceholderRepo, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string[] parts = trimmed.Split('/');
            if (parts.Length != 2)
                return false;

            return IsValidGitHubIdentifier(parts[0]) && IsValidGitHubIdentifier(parts[1]);
        }

        private static bool IsValidGitHubIdentifier(string segment)
        {
            if (string.IsNullOrEmpty(segment) || segment == "." || segment == "..")
                return false;

            for (int i = 0; i < segment.Length; i++)
            {
                char ch = segment[i];
                bool isValid =
                    (ch >= 'a' && ch <= 'z') ||
                    (ch >= 'A' && ch <= 'Z') ||
                    (ch >= '0' && ch <= '9') ||
                    ch == '.' ||
                    ch == '_' ||
                    ch == '-';
                if (!isValid)
                    return false;
            }

            return true;
        }

        public static Version GetCurrentVersion()
        {
            Version version = Assembly.GetExecutingAssembly().GetName().Version;
            return version != null ? NormalizeVersion(version) : new Version(1, 0, 0, 0);
        }

        public static Version NormalizeVersion(Version version)
        {
            if (version == null)
                return null;

            return new Version(
                Math.Max(0, version.Major),
                Math.Max(0, version.Minor),
                Math.Max(0, version.Build),
                Math.Max(0, version.Revision));
        }

        public static string FormatVersion(Version version)
        {
            Version normalized = NormalizeVersion(version);
            if (normalized == null)
                return "0.0.0";

            return normalized.Revision == 0
                ? string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}.{1}.{2}",
                    normalized.Major,
                    normalized.Minor,
                    normalized.Build)
                : string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}.{1}.{2}.{3}",
                    normalized.Major,
                    normalized.Minor,
                    normalized.Build,
                    normalized.Revision);
        }

        public static bool TryParseReleaseTagVersion(string tagName, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(tagName))
                return false;

            string candidate = tagName.Trim();
            if (candidate.Length > 1 && (candidate[0] == 'v' || candidate[0] == 'V'))
            {
                candidate = candidate.Substring(1);
            }

            if (candidate.Length == 0 ||
                candidate.IndexOf('-') >= 0 ||
                candidate.IndexOf('+') >= 0)
            {
                return false;
            }

            if (!Version.TryParse(candidate, out Version parsed))
                return false;

            version = NormalizeVersion(parsed);
            return true;
        }

        public static bool IsNewerVersion(Version candidate, Version current)
        {
            Version normalizedCandidate = NormalizeVersion(candidate);
            Version normalizedCurrent = NormalizeVersion(current);
            return normalizedCandidate != null &&
                   normalizedCurrent != null &&
                   normalizedCandidate > normalizedCurrent;
        }

        public static bool IsAllowedGitHubUrl(Uri uri)
        {
            if (uri == null || !uri.IsAbsoluteUri)
                return false;

            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!string.IsNullOrEmpty(uri.UserInfo))
                return false;

            if (uri.HostNameType != UriHostNameType.Dns)
                return false;

            string host = uri.Host;
            if (string.Equals(host, "api.github.com", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return host.Length > GitHubUserContentSuffix.Length &&
                   host.EndsWith(GitHubUserContentSuffix, StringComparison.OrdinalIgnoreCase);
        }

        public static bool TryParseSha256Text(string text, out string normalizedHex)
        {
            normalizedHex = null;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            string cleaned = text.TrimStart('\uFEFF');
            string[] lines = cleaned.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            string firstLine = null;
            for (int i = 0; i < lines.Length; i++)
            {
                string trimmedLine = lines[i].Trim();
                if (trimmedLine.Length > 0)
                {
                    firstLine = trimmedLine;
                    break;
                }
            }

            if (string.IsNullOrEmpty(firstLine))
                return false;

            if (firstLine.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            {
                firstLine = firstLine.Substring("sha256:".Length).TrimStart();
            }

            int separatorIndex = -1;
            for (int i = 0; i < firstLine.Length; i++)
            {
                if (char.IsWhiteSpace(firstLine[i]))
                {
                    separatorIndex = i;
                    break;
                }
            }

            string token = separatorIndex >= 0 ? firstLine.Substring(0, separatorIndex) : firstLine;
            if (token.Length != 64)
                return false;

            for (int i = 0; i < token.Length; i++)
            {
                char ch = token[i];
                bool isHex =
                    (ch >= '0' && ch <= '9') ||
                    (ch >= 'a' && ch <= 'f') ||
                    (ch >= 'A' && ch <= 'F');
                if (!isHex)
                    return false;
            }

            normalizedHex = token.ToLowerInvariant();
            return true;
        }

        public static string ComputeFileSha256Hex(string filePath)
        {
            using (SHA256 sha256 = SHA256.Create())
            using (FileStream stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                byte[] hash = sha256.ComputeHash(stream);
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                }

                return sb.ToString();
            }
        }

        public static bool HasPeHeader(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return false;

            using (FileStream stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length < 2)
                    return false;

                int first = stream.ReadByte();
                int second = stream.ReadByte();
                return first == 0x4D && second == 0x5A;
            }
        }

        internal static UpdateStartupFlags ParseStartupFlags(string[] args)
        {
            bool updateApplied = false;
            string updatedFromVersion = null;

            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string arg = args[i];
                    if (string.IsNullOrWhiteSpace(arg))
                        continue;

                    string trimmed = arg.Trim();
                    if (string.Equals(trimmed, UpdateAppliedFlag, StringComparison.OrdinalIgnoreCase))
                    {
                        updateApplied = true;
                    }
                    else if (trimmed.StartsWith(UpdatedFromFlagPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        string ver = trimmed.Substring(UpdatedFromFlagPrefix.Length).Trim();
                        if (!string.IsNullOrEmpty(ver))
                        {
                            updatedFromVersion = ver;
                        }
                    }
                }
            }

            return new UpdateStartupFlags(updateApplied, updatedFromVersion);
        }

        internal static string BuildRestartArguments(string openFilePath, Version previousVersion)
        {
            var sb = new StringBuilder();
            sb.Append(UpdateAppliedFlag);
            sb.Append(' ');
            sb.Append(UpdatedFromFlagPrefix);
            sb.Append(FormatVersion(previousVersion));

            if (!string.IsNullOrWhiteSpace(openFilePath))
            {
                sb.Append(' ');
                sb.Append(QuoteCommandLineArgument(openFilePath));
            }

            return sb.ToString();
        }

        internal static string QuoteCommandLineArgument(string argument)
        {
            if (argument == null)
                return "\"\"";

            var sb = new StringBuilder(argument.Length + 4);
            sb.Append('"');

            int pendingBackslashes = 0;
            for (int i = 0; i < argument.Length; i++)
            {
                char ch = argument[i];
                if (ch == '\\')
                {
                    pendingBackslashes++;
                }
                else if (ch == '"')
                {
                    sb.Append('\\', (pendingBackslashes * 2) + 1);
                    sb.Append('"');
                    pendingBackslashes = 0;
                }
                else
                {
                    if (pendingBackslashes > 0)
                    {
                        sb.Append('\\', pendingBackslashes);
                        pendingBackslashes = 0;
                    }
                    sb.Append(ch);
                }
            }

            if (pendingBackslashes > 0)
            {
                sb.Append('\\', pendingBackslashes * 2);
            }

            sb.Append('"');
            return sb.ToString();
        }

        public static string GetCurrentExecutablePath()
        {
            string candidate = null;
#pragma warning disable CA1031 // Fallback to assembly location if MainModule inspection is denied
            try
            {
                using (Process current = Process.GetCurrentProcess())
                {
                    candidate = current.MainModule?.FileName;
                }
            }
            catch
            {
                candidate = null;
            }
#pragma warning restore CA1031

            if (string.IsNullOrWhiteSpace(candidate))
            {
                candidate = Assembly.GetEntryAssembly()?.Location;
            }

            if (string.IsNullOrWhiteSpace(candidate))
            {
                candidate = Assembly.GetExecutingAssembly().Location;
            }

            return string.IsNullOrWhiteSpace(candidate) ? null : Path.GetFullPath(candidate);
        }

        public static bool CanWriteToDirectory(string directoryPath)
        {
            if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
                return false;

            string probePath = Path.Combine(
                directoryPath,
                ExpectedAssetFileName + "." + GetCurrentProcessId() + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".writeprobe.tmp");

            try
            {
                using (new FileStream(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
                {
                }
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
            catch (IOException)
            {
                return false;
            }
        }

        internal const string BackupFlag = "--update-backup=";

        // No directory sweeps: only the exact random backup handed over by this restart.
        public static void CleanupResidualFiles(string currentExePath, string[] startupArgs = null)
        {
            if (string.IsNullOrWhiteSpace(currentExePath) || startupArgs == null ||
                Array.IndexOf(startupArgs, UpdateAppliedFlag) < 0)
                return;
            foreach (string arg in startupArgs)
            {
                if (arg != null && arg.StartsWith(BackupFlag, StringComparison.Ordinal) &&
                    Guid.TryParseExact(arg.Substring(BackupFlag.Length), "N", out Guid id))
                {
                    TryDeleteFile(currentExePath + "." + id.ToString("N") + ".bak");
                    return;
                }
            }
        }

        internal static Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken cancellationToken)
        {
            return CheckForUpdateWithDefaultClientAsync(cancellationToken);
        }

        private static async Task<UpdateCheckResult> CheckForUpdateWithDefaultClientAsync(CancellationToken cancellationToken)
        {
            Version currentVersion = GetCurrentVersion();
            if (!IsRepositoryConfigured(GitHubRepository))
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.NotConfigured,
                    currentVersion,
                    errorMessage: "업데이트 저장소가 설정되지 않았습니다.");
            }

            using (var client = new GitHubUpdateClient())
            {
                return await CheckForUpdateAsync(
                    client,
                    GitHubRepository,
                    currentVersion,
                    cancellationToken,
                    IsNetworkInterfaceAvailable).ConfigureAwait(false);
            }
        }

        private static bool IsNetworkInterfaceAvailable()
        {
#pragma warning disable CA1031 // Treat network interface query failures as unknown/online so HTTP attempt can decide
            try
            {
                return NetworkInterface.GetIsNetworkAvailable();
            }
            catch
            {
                return true;
            }
#pragma warning restore CA1031
        }

        internal static async Task<UpdateCheckResult> CheckForUpdateAsync(
            IUpdateClient client,
            string repository,
            Version currentVersion,
            CancellationToken cancellationToken,
            Func<bool> isNetworkAvailable = null)
        {
            Version normalizedCurrent = NormalizeVersion(currentVersion) ?? new Version(1, 0, 0, 0);

            if (client == null || !IsRepositoryConfigured(repository))
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.NotConfigured,
                    normalizedCurrent,
                    errorMessage: "업데이트 저장소가 설정되지 않았습니다.");
            }

            if (isNetworkAvailable != null && !isNetworkAvailable())
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.NetworkError,
                    normalizedCurrent,
                    errorMessage: "인터넷에 연결되어 있지 않습니다.\n네트워크 연결을 확인한 뒤 다시 시도해 주세요.");
            }

            string userAgent = "visio_eddx_viewer/" + FormatVersion(normalizedCurrent);
            GitHubReleaseInfo release;

            try
            {
                release = await client.GetLatestReleaseAsync(repository, userAgent, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.NetworkError,
                    normalizedCurrent,
                    errorMessage: "인터넷에 연결되어 있지 않거나 GitHub 서버 응답 시간이 초과되었습니다.\n네트워크 연결을 확인한 뒤 다시 시도해 주세요.");
            }
            catch (HttpRequestException ex)
            {
                AppLogger.LogWarning("AppUpdater", $"Update check network error: {ex.Message}");
                return new UpdateCheckResult(
                    UpdateCheckStatus.NetworkError,
                    normalizedCurrent,
                    errorMessage: "인터넷에 연결되어 있지 않거나 GitHub 서버에 접속할 수 없습니다.\n네트워크 연결을 확인한 뒤 다시 시도해 주세요.");
            }
            catch (UpdateClientException ex)
            {
                if (ex.Kind == UpdateClientErrorKind.NetworkError)
                {
                    return new UpdateCheckResult(
                        UpdateCheckStatus.NetworkError,
                        normalizedCurrent,
                        errorMessage: "인터넷에 연결되어 있지 않거나 GitHub 서버에 접속할 수 없습니다.\n네트워크 연결을 확인한 뒤 다시 시도해 주세요.");
                }

                if (ex.Kind == UpdateClientErrorKind.RateLimited)
                {
                    return new UpdateCheckResult(
                        UpdateCheckStatus.ApiError,
                        normalizedCurrent,
                        errorMessage: "GitHub 요청 제한(Rate Limit)에 도달했습니다.\n잠시 후 다시 시도해 주세요.");
                }

                return new UpdateCheckResult(
                    UpdateCheckStatus.ApiError,
                    normalizedCurrent,
                    errorMessage: "최신 버전 정보를 확인하는 중 오류가 발생했습니다.\n잠시 후 다시 시도해 주세요.");
            }

            if (release == null || release.Draft || release.Prerelease)
            {
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate, normalizedCurrent);
            }

            if (!TryParseReleaseTagVersion(release.TagName, out Version targetVersion) ||
                !IsNewerVersion(targetVersion, normalizedCurrent))
            {
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate, normalizedCurrent);
            }

            GitHubReleaseAssetInfo exeAsset = FindAssetByName(release, ExpectedAssetFileName);
            if (exeAsset == null ||
                string.IsNullOrWhiteSpace(exeAsset.DownloadUrl) ||
                !Uri.TryCreate(exeAsset.DownloadUrl, UriKind.Absolute, out Uri exeUri) ||
                !IsAllowedGitHubUrl(exeUri))
            {
                AppLogger.LogWarning("AppUpdater", $"Release v{FormatVersion(targetVersion)} is missing a valid '{ExpectedAssetFileName}' asset.");
                return new UpdateCheckResult(
                    UpdateCheckStatus.ApiError,
                    normalizedCurrent,
                    errorMessage: "최신 릴리스에서 유효한 업데이트 파일을 찾을 수 없습니다.");
            }

            if (exeAsset.Size < 0 || exeAsset.Size > MaxExecutableBytes)
            {
                AppLogger.LogWarning("AppUpdater", $"Release asset '{ExpectedAssetFileName}' size ({exeAsset.Size}) exceeds allowed limit.");
                return new UpdateCheckResult(
                    UpdateCheckStatus.ApiError,
                    normalizedCurrent,
                    errorMessage: "최신 릴리스에서 유효한 업데이트 파일을 찾을 수 없습니다.");
            }

            GitHubReleaseAssetInfo checksumAsset = FindAssetByName(release, ExpectedChecksumAssetFileName);
            Uri checksumUri = null;
            if (checksumAsset != null &&
                !string.IsNullOrWhiteSpace(checksumAsset.DownloadUrl) &&
                Uri.TryCreate(checksumAsset.DownloadUrl, UriKind.Absolute, out Uri parsedChecksumUri) &&
                IsAllowedGitHubUrl(parsedChecksumUri))
            {
                checksumUri = parsedChecksumUri;
            }
            else
            {
                checksumAsset = null;
            }

            var available = new AvailableUpdate(targetVersion, exeAsset, exeUri, checksumAsset, checksumUri, release.HtmlUrl);
            return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, normalizedCurrent, available);
        }

        internal static Task<UpdateDownloadResult> DownloadVerifiedUpdateAsync(
            AvailableUpdate available,
            CancellationToken cancellationToken)
        {
            return DownloadVerifiedUpdateWithDefaultClientAsync(available, cancellationToken);
        }

        private static async Task<UpdateDownloadResult> DownloadVerifiedUpdateWithDefaultClientAsync(
            AvailableUpdate available,
            CancellationToken cancellationToken)
        {
            using (var client = new GitHubUpdateClient())
            {
                return await DownloadVerifiedUpdateAsync(
                    client,
                    available,
                    GetCurrentVersion(),
                    GetCurrentExecutablePath(),
                    cancellationToken,
                    requirePeHeader: true).ConfigureAwait(false);
            }
        }

        internal static async Task<UpdateDownloadResult> DownloadVerifiedUpdateAsync(
            IUpdateClient client,
            AvailableUpdate available,
            Version currentVersion,
            string currentExePath,
            CancellationToken cancellationToken,
            bool requirePeHeader = true)
        {
            if (client == null ||
                available == null ||
                available.ExeAsset == null ||
                available.ExeUri == null ||
                currentVersion == null ||
                string.IsNullOrWhiteSpace(currentExePath) ||
                !File.Exists(currentExePath))
            {
                return new UpdateDownloadResult(
                    succeeded: false,
                    errorMessage: "업데이트를 다운로드할 수 없습니다.");
            }

            if (!IsAllowedGitHubUrl(available.ExeUri))
            {
                return new UpdateDownloadResult(
                    succeeded: false,
                    errorMessage: "허용되지 않은 다운로드 주소입니다.");
            }

            if (available.ExeAsset.Size < 0 || available.ExeAsset.Size > MaxExecutableBytes)
            {
                return new UpdateDownloadResult(
                    succeeded: false,
                    errorMessage: "업데이트 파일 크기가 허용 범위를 초과했습니다.");
            }

            string userAgent = "visio_eddx_viewer/" + FormatVersion(currentVersion);
            string expectedSha256;
            if (!TryParseSha256Text(available.ExeAsset.Digest, out expectedSha256))
            {
                if (available.ChecksumUri != null && IsAllowedGitHubUrl(available.ChecksumUri))
                {
                    try
                    {
                        string checksumText = await client.DownloadTextAsync(
                            available.ChecksumUri,
                            userAgent,
                            MaxChecksumBytes,
                            cancellationToken).ConfigureAwait(false);
                        TryParseSha256Text(checksumText, out expectedSha256);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        AppLogger.LogWarning("AppUpdater", $"Failed to download checksum asset: {ex.Message}");
                        return new UpdateDownloadResult(
                            succeeded: false,
                            errorMessage: "인터넷에 연결되어 있지 않거나 체크섬 파일을 받지 못했습니다.\n잠시 후 다시 시도해 주세요.");
                    }
                }
            }

            if (string.IsNullOrEmpty(expectedSha256))
            {
                AppLogger.LogWarning("AppUpdater", $"Release v{FormatVersion(available.TargetVersion)} has no valid SHA-256 digest or checksum asset; skipping update.");
                return new UpdateDownloadResult(
                    succeeded: false,
                    errorMessage: "업데이트 파일의 무결성 검증 정보(SHA-256)를 확인할 수 없어 중단했습니다.");
            }

            string exeDir = Path.GetDirectoryName(Path.GetFullPath(currentExePath));
            if (!CanWriteToDirectory(exeDir))
            {
                AppLogger.LogWarning("AppUpdater", $"Application directory is not writable; skipping auto-update: '{exeDir}'.");
                return new UpdateDownloadResult(
                    succeeded: false,
                    errorMessage: "프로그램 폴더에 쓰기 권한이 없어 업데이트할 수 없습니다.");
            }

            string exeFileName = Path.GetFileName(currentExePath);
            string tempPath = Path.Combine(
                exeDir,
                exeFileName + "." + GetCurrentProcessId() + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".update.tmp");

            long maxDownloadBytes = available.ExeAsset.Size > 0
                ? Math.Min(available.ExeAsset.Size, MaxExecutableBytes)
                : MaxExecutableBytes;

#pragma warning disable CA1031 // Network/IO failures during update download must return a clean error result
            try
            {
                long downloadedBytes = await client.DownloadFileAsync(
                    available.ExeUri,
                    userAgent,
                    tempPath,
                    maxDownloadBytes,
                    cancellationToken).ConfigureAwait(false);

                if (available.ExeAsset.Size > 0 && downloadedBytes != available.ExeAsset.Size)
                {
                    AppLogger.LogWarning(
                        "AppUpdater",
                        $"Downloaded size mismatch (expected {available.ExeAsset.Size}, actual {downloadedBytes}); discarding update.");
                    TryDeleteFile(tempPath);
                    return new UpdateDownloadResult(
                        succeeded: false,
                        errorMessage: "다운로드된 파일 크기가 일치하지 않아 업데이트를 중단했습니다.");
                }

                if (requirePeHeader && !HasPeHeader(tempPath))
                {
                    AppLogger.LogWarning("AppUpdater", "Downloaded update file does not have a valid PE header; discarding update.");
                    TryDeleteFile(tempPath);
                    return new UpdateDownloadResult(
                        succeeded: false,
                        errorMessage: "다운로드된 파일이 올바른 실행 파일 형식이 아닙니다.");
                }

                string actualSha256 = ComputeFileSha256Hex(tempPath);
                if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    AppLogger.LogError(
                        "AppUpdater",
                        null,
                        $"SHA-256 mismatch for v{FormatVersion(available.TargetVersion)} (expected {expectedSha256}, actual {actualSha256}); discarding update.");
                    TryDeleteFile(tempPath);
                    return new UpdateDownloadResult(
                        succeeded: false,
                        errorMessage: "업데이트 파일 무결성 검증(SHA-256)에 실패했습니다.");
                }

                if (requirePeHeader && !UpdatePublisher.IsCompatible(currentExePath, tempPath))
                {
                    TryDeleteFile(tempPath);
                    return new UpdateDownloadResult(
                        succeeded: false,
                        errorMessage: "업데이트의 Windows 서명 또는 게시자 인증서를 확인할 수 없습니다.");
                }
                return new UpdateDownloadResult(
                    succeeded: true,
                    update: new DownloadedUpdate(available.TargetVersion, tempPath, expectedSha256));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                TryDeleteFile(tempPath);
                throw;
            }
            catch (Exception ex)
            {
                TryDeleteFile(tempPath);
                AppLogger.LogWarning("AppUpdater", $"Failed to download or verify update v{FormatVersion(available.TargetVersion)}: {ex.Message}");
                return new UpdateDownloadResult(
                    succeeded: false,
                    errorMessage: "업데이트 파일을 다운로드하는 중 오류가 발생했습니다.\n네트워크 연결을 확인한 뒤 다시 시도해 주세요.");
            }
#pragma warning restore CA1031
        }

        internal static Task<DownloadedUpdate> CheckAndDownloadUpdateAsync(CancellationToken cancellationToken)
        {
            return CheckAndDownloadUpdateWithDefaultClientAsync(cancellationToken);
        }

        private static async Task<DownloadedUpdate> CheckAndDownloadUpdateWithDefaultClientAsync(CancellationToken cancellationToken)
        {
            if (!IsRepositoryConfigured(GitHubRepository))
                return null;

            using (var client = new GitHubUpdateClient())
            {
                return await CheckAndDownloadUpdateAsync(
                    client,
                    GitHubRepository,
                    GetCurrentVersion(),
                    GetCurrentExecutablePath(),
                    cancellationToken,
                    requirePeHeader: true).ConfigureAwait(false);
            }
        }

        internal static async Task<DownloadedUpdate> CheckAndDownloadUpdateAsync(
            IUpdateClient client,
            string repository,
            Version currentVersion,
            string currentExePath,
            CancellationToken cancellationToken,
            bool requirePeHeader = true)
        {
            if (client == null ||
                !IsRepositoryConfigured(repository) ||
                currentVersion == null ||
                string.IsNullOrWhiteSpace(currentExePath) ||
                !File.Exists(currentExePath))
            {
                return null;
            }

            UpdateCheckResult checkResult = await CheckForUpdateAsync(
                client,
                repository,
                currentVersion,
                cancellationToken,
                isNetworkAvailable: null).ConfigureAwait(false);

            if (checkResult.Status != UpdateCheckStatus.UpdateAvailable || checkResult.AvailableUpdate == null)
                return null;

            UpdateDownloadResult downloadResult = await DownloadVerifiedUpdateAsync(
                client,
                checkResult.AvailableUpdate,
                currentVersion,
                currentExePath,
                cancellationToken,
                requirePeHeader).ConfigureAwait(false);

            return downloadResult.Succeeded ? downloadResult.Update : null;
        }

        internal static bool TryApplyAndRestart(
            string currentExePath,
            string downloadedTempPath,
            Version currentVersion,
            Version targetVersion,
            string openFilePath,
            Func<ProcessStartInfo, bool> processStarter = null,
            string expectedDigest = null)
        {
            if (string.IsNullOrWhiteSpace(currentExePath) ||
                string.IsNullOrWhiteSpace(downloadedTempPath) ||
                !IsNewerVersion(targetVersion, currentVersion) ||
                !File.Exists(currentExePath) ||
                !File.Exists(downloadedTempPath))
            {
                return false;
            }

            string fullExePath = Path.GetFullPath(currentExePath);
            string fullTempPath = Path.GetFullPath(downloadedTempPath);
            string formattedCurrent = FormatVersion(currentVersion);
            string formattedTarget = FormatVersion(targetVersion);
            string backupId = Guid.NewGuid().ToString("N");
            string backupPath = fullExePath + "." + backupId + ".bak";

            bool movedCurrentToBackup = false;
            bool movedTempToCurrent = false;

#pragma warning disable CA1031 // Atomic self-replace requires catching any failure to execute rollback
            try
            {
                if (!string.IsNullOrEmpty(expectedDigest) &&
                    !string.Equals(ComputeFileSha256Hex(fullTempPath), expectedDigest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("업데이트 파일의 내용이 변경되었습니다.");
                File.Move(fullExePath, backupPath);
                movedCurrentToBackup = true;

                File.Move(fullTempPath, fullExePath);
                movedTempToCurrent = true;

                string validOpenFile = !string.IsNullOrWhiteSpace(openFilePath) && File.Exists(openFilePath)
                    ? openFilePath
                    : null;

                var startInfo = new ProcessStartInfo
                {
                    FileName = fullExePath,
                    Arguments = BuildRestartArguments(validOpenFile, currentVersion) + " " + BackupFlag + backupId,
                    UseShellExecute = false,
                    WorkingDirectory = Environment.CurrentDirectory
                };

                Func<ProcessStartInfo, bool> starter = processStarter ?? StartProcessDefault;
                bool started = starter(startInfo);
                if (!started)
                {
                    AppLogger.LogError("AppUpdater", null, $"Failed to start updated executable v{formattedTarget}; rolling back.");
                    RollbackReplacement(fullExePath, backupPath, fullTempPath, movedCurrentToBackup, movedTempToCurrent);
                    return false;
                }

                AppLogger.LogInfo("AppUpdater", $"Updated from v{formattedCurrent} to v{formattedTarget}; restarting.");
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.LogError("AppUpdater", ex, $"Failed to apply update v{formattedTarget}; rolling back.");
                RollbackReplacement(fullExePath, backupPath, fullTempPath, movedCurrentToBackup, movedTempToCurrent);
                return false;
            }
#pragma warning restore CA1031
        }

        private static bool StartProcessDefault(ProcessStartInfo startInfo)
        {
            using (Process started = Process.Start(startInfo))
            {
                return started != null;
            }
        }

        private static void RollbackReplacement(
            string fullExePath,
            string backupPath,
            string fullTempPath,
            bool movedCurrentToBackup,
            bool movedTempToCurrent)
        {
#pragma warning disable CA1031 // Rollback must be best-effort and never mask original failure
            try
            {
                if (movedTempToCurrent && File.Exists(fullExePath))
                {
                    string failedPath = fullExePath + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".failed.tmp";
                    File.Move(fullExePath, failedPath);
                    TryDeleteFile(failedPath);
                }

                if (movedCurrentToBackup && File.Exists(backupPath) && !File.Exists(fullExePath))
                {
                    File.Move(backupPath, fullExePath);
                }

                TryDeleteFile(fullTempPath);
            }
            catch (Exception rollbackEx)
            {
                AppLogger.LogError("AppUpdater.Rollback", rollbackEx, "Rollback encountered an error.");
            }
#pragma warning restore CA1031
        }

        private static GitHubReleaseAssetInfo FindAssetByName(GitHubReleaseInfo release, string assetName)
        {
            if (release?.Assets == null || string.IsNullOrEmpty(assetName))
                return null;

            for (int i = 0; i < release.Assets.Count; i++)
            {
                GitHubReleaseAssetInfo asset = release.Assets[i];
                if (asset != null && string.Equals(asset.Name, assetName, StringComparison.OrdinalIgnoreCase))
                    return asset;
            }

            return null;
        }

        internal static void TryDeleteFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;

            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private static int GetCurrentProcessId()
        {
            using (Process current = Process.GetCurrentProcess())
            {
                return current.Id;
            }
        }
    }
}
