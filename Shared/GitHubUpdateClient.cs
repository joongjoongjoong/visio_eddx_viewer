using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace EddxViewer.Shared
{
    internal enum UpdateClientErrorKind
    {
        NetworkError,
        RateLimited,
        HttpError,
        InvalidResponse
    }

    internal sealed class UpdateClientException : Exception
    {
        public UpdateClientErrorKind Kind { get; }

        public UpdateClientException()
            : this(UpdateClientErrorKind.HttpError, "Update client error.")
        {
        }

        public UpdateClientException(string message)
            : this(UpdateClientErrorKind.HttpError, message)
        {
        }

        public UpdateClientException(string message, Exception innerException)
            : this(UpdateClientErrorKind.HttpError, message, innerException)
        {
        }

        public UpdateClientException(UpdateClientErrorKind kind, string message)
            : base(message)
        {
            Kind = kind;
        }

        public UpdateClientException(UpdateClientErrorKind kind, string message, Exception innerException)
            : base(message, innerException)
        {
            Kind = kind;
        }
    }

    internal sealed class GitHubReleaseAssetInfo
    {
        public string Name { get; }
        public string DownloadUrl { get; }
        public long Size { get; }
        public string Digest { get; }

        public GitHubReleaseAssetInfo(string name, string downloadUrl, long size, string digest)
        {
            Name = name;
            DownloadUrl = downloadUrl;
            Size = size;
            Digest = digest;
        }
    }

    internal sealed class GitHubReleaseInfo
    {
        public string TagName { get; }
        public string HtmlUrl { get; }
        public bool Draft { get; }
        public bool Prerelease { get; }
        public IReadOnlyList<GitHubReleaseAssetInfo> Assets { get; }

        public GitHubReleaseInfo(
            string tagName,
            string htmlUrl,
            bool draft,
            bool prerelease,
            IReadOnlyList<GitHubReleaseAssetInfo> assets)
        {
            TagName = tagName;
            HtmlUrl = htmlUrl;
            Draft = draft;
            Prerelease = prerelease;
            Assets = assets ?? Array.Empty<GitHubReleaseAssetInfo>();
        }
    }

    internal interface IUpdateClient : IDisposable
    {
        Task<GitHubReleaseInfo> GetLatestReleaseAsync(string repository, string userAgent, CancellationToken cancellationToken);
        Task<string> DownloadTextAsync(Uri url, string userAgent, long maxBytes, CancellationToken cancellationToken);
        Task<long> DownloadFileAsync(Uri url, string userAgent, string destinationPath, long maxBytes, CancellationToken cancellationToken);
    }

    [DataContract]
    internal sealed class GitHubReleaseDto
    {
        [DataMember(Name = "tag_name")]
        public string TagName { get; set; }

        [DataMember(Name = "html_url")]
        public string HtmlUrl { get; set; }

        [DataMember(Name = "draft")]
        public bool Draft { get; set; }

        [DataMember(Name = "prerelease")]
        public bool Prerelease { get; set; }

        [DataMember(Name = "assets")]
        public List<GitHubReleaseAssetDto> Assets { get; set; }
    }

    [DataContract]
    internal sealed class GitHubReleaseAssetDto
    {
        [DataMember(Name = "name")]
        public string Name { get; set; }

        [DataMember(Name = "browser_download_url")]
        public string BrowserDownloadUrl { get; set; }

        [DataMember(Name = "size")]
        public long Size { get; set; }

        [DataMember(Name = "digest")]
        public string Digest { get; set; }
    }

    internal sealed class GitHubUpdateClient : IUpdateClient
    {
        private const int MaxRedirects = 5;
        private const int DownloadBufferSize = 81920;
        private static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(8);
        private static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(60);

        private readonly HttpClient _httpClient;
        private bool _disposed;

        public GitHubUpdateClient()
        {
            EnsureTls12();
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                UseDefaultCredentials = false
            };

            _httpClient = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
        }

        private static void EnsureTls12()
        {
#pragma warning disable CA1031 // SecurityProtocol assignment may be restricted on hardened hosts
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch (Exception ex)
            {
                AppLogger.LogWarning("AppUpdater.EnsureTls12", $"Failed to enable TLS 1.2: {ex.Message}");
            }
#pragma warning restore CA1031
        }

        public async Task<GitHubReleaseInfo> GetLatestReleaseAsync(
            string repository,
            string userAgent,
            CancellationToken cancellationToken)
        {
            if (!AppUpdater.IsRepositoryConfigured(repository))
                return null;

            Uri url = new Uri($"https://api.github.com/repos/{repository.Trim()}/releases/latest", UriKind.Absolute);
            using (CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeoutCts.CancelAfter(MetadataTimeout);
                try
                {
                    using (HttpResponseMessage response = await SendWithSafeRedirectsAsync(
                        url,
                        userAgent,
                        "application/vnd.github+json",
                        HttpCompletionOption.ResponseContentRead,
                        timeoutCts.Token).ConfigureAwait(false))
                    {
                        if (response == null)
                        {
                            throw new UpdateClientException(UpdateClientErrorKind.HttpError, "Disallowed update response or redirect.");
                        }

                        if (response.StatusCode == HttpStatusCode.Forbidden || (int)response.StatusCode == 429)
                        {
                            string message = $"GitHub API rate limit or forbidden response (HTTP {(int)response.StatusCode}).";
                            AppLogger.LogWarning("AppUpdater", message);
                            throw new UpdateClientException(UpdateClientErrorKind.RateLimited, message);
                        }

                        if (response.StatusCode == HttpStatusCode.NotFound)
                        {
                            AppLogger.LogInfo("AppUpdater", "No published GitHub release found (HTTP 404).");
                            return null;
                        }

                        if (!response.IsSuccessStatusCode)
                        {
                            string message = $"GitHub API returned HTTP {(int)response.StatusCode}.";
                            AppLogger.LogWarning("AppUpdater", message);
                            throw new UpdateClientException(UpdateClientErrorKind.HttpError, message);
                        }

                        byte[] payload = await ReadBoundedBytesAsync(response.Content, AppUpdater.MaxManifestBytes, timeoutCts.Token)
                            .ConfigureAwait(false);
                        if (payload == null)
                        {
                            AppLogger.LogWarning("AppUpdater", "GitHub release metadata exceeded maximum allowed size.");
                            throw new UpdateClientException(UpdateClientErrorKind.InvalidResponse, "GitHub release metadata exceeded maximum allowed size.");
                        }

                        string json = Encoding.UTF8.GetString(payload);
                        GitHubReleaseInfo parsed = ParseReleaseJson(json);
                        if (parsed == null)
                        {
                            throw new UpdateClientException(UpdateClientErrorKind.InvalidResponse, "Failed to parse GitHub release metadata.");
                        }

                        return parsed;
                    }
                }
                catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
                {
                    AppLogger.LogWarning("AppUpdater", "GitHub API request timed out.");
                    throw new UpdateClientException(UpdateClientErrorKind.NetworkError, "요청 시간이 초과되었습니다.", ex);
                }
                catch (HttpRequestException ex)
                {
                    AppLogger.LogWarning("AppUpdater", $"GitHub API network error: {ex.Message}");
                    throw new UpdateClientException(UpdateClientErrorKind.NetworkError, "네트워크 연결 오류", ex);
                }
                catch (WebException ex)
                {
                    AppLogger.LogWarning("AppUpdater", $"GitHub API web error: {ex.Message}");
                    throw new UpdateClientException(UpdateClientErrorKind.NetworkError, "네트워크 연결 오류", ex);
                }
            }
        }

        public async Task<string> DownloadTextAsync(
            Uri url,
            string userAgent,
            long maxBytes,
            CancellationToken cancellationToken)
        {
            if (url == null || maxBytes <= 0 || !AppUpdater.IsAllowedGitHubUrl(url))
                return null;

            using (CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeoutCts.CancelAfter(MetadataTimeout);
                using (HttpResponseMessage response = await SendWithSafeRedirectsAsync(
                    url,
                    userAgent,
                    "text/plain",
                    HttpCompletionOption.ResponseHeadersRead,
                    timeoutCts.Token).ConfigureAwait(false))
                {
                    if (response == null || !response.IsSuccessStatusCode)
                    {
                        if (response != null)
                        {
                            AppLogger.LogWarning("AppUpdater", $"Checksum download returned HTTP {(int)response.StatusCode}.");
                        }
                        return null;
                    }

                    byte[] payload = await ReadBoundedBytesAsync(response.Content, maxBytes, timeoutCts.Token)
                        .ConfigureAwait(false);
                    if (payload == null)
                    {
                        AppLogger.LogWarning("AppUpdater", "Checksum download exceeded maximum allowed size.");
                        return null;
                    }

                    return Encoding.UTF8.GetString(payload);
                }
            }
        }

        public async Task<long> DownloadFileAsync(
            Uri url,
            string userAgent,
            string destinationPath,
            long maxBytes,
            CancellationToken cancellationToken)
        {
            if (url == null)
                throw new ArgumentNullException(nameof(url));
            if (string.IsNullOrWhiteSpace(destinationPath))
                throw new ArgumentException("Destination path must not be empty.", nameof(destinationPath));
            if (maxBytes <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxBytes));
            if (!AppUpdater.IsAllowedGitHubUrl(url))
                throw new InvalidOperationException("Download URL host is not allowed.");

            bool createdFile = false;
            try
            {
                using (CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    timeoutCts.CancelAfter(DownloadTimeout);
                    using (HttpResponseMessage response = await SendWithSafeRedirectsAsync(
                        url,
                        userAgent,
                        "application/octet-stream",
                        HttpCompletionOption.ResponseHeadersRead,
                        timeoutCts.Token).ConfigureAwait(false))
                    {
                        if (response == null || !response.IsSuccessStatusCode)
                        {
                            int status = response != null ? (int)response.StatusCode : 0;
                            throw new InvalidOperationException($"Update download failed (HTTP {status}).");
                        }

                        long? contentLength = response.Content.Headers.ContentLength;
                        if (contentLength.HasValue && contentLength.Value > maxBytes)
                        {
                            throw new InvalidOperationException("Update file Content-Length exceeds maximum allowed size.");
                        }

                        long totalRead = 0;
                        byte[] buffer = new byte[DownloadBufferSize];

                        using (Stream source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (FileStream dest = new FileStream(
                            destinationPath,
                            FileMode.CreateNew,
                            FileAccess.Write,
                            FileShare.None,
                            DownloadBufferSize,
                            useAsync: true))
                        {
                            createdFile = true;
                            while (true)
                            {
                                int read = await source.ReadAsync(buffer, 0, buffer.Length, timeoutCts.Token)
                                    .ConfigureAwait(false);
                                if (read <= 0)
                                    break;

                                totalRead += read;
                                if (totalRead > maxBytes)
                                {
                                    throw new InvalidOperationException("Update file download exceeded maximum allowed size.");
                                }

                                await dest.WriteAsync(buffer, 0, read, timeoutCts.Token).ConfigureAwait(false);
                            }

                            await dest.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
                        }

                        return totalRead;
                    }
                }
            }
            catch
            {
                if (createdFile)
                {
                    AppUpdater.TryDeleteFile(destinationPath);
                }
                throw;
            }
        }

        internal static GitHubReleaseInfo ParseReleaseJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;

#pragma warning disable CA1031 // Malformed external JSON must safely return null
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(json);
                using (var stream = new MemoryStream(bytes))
                {
                    var serializer = new DataContractJsonSerializer(typeof(GitHubReleaseDto));
                    if (serializer.ReadObject(stream) is not GitHubReleaseDto dto)
                        return null;

                    var assets = new List<GitHubReleaseAssetInfo>();
                    if (dto.Assets != null)
                    {
                        for (int i = 0; i < dto.Assets.Count; i++)
                        {
                            GitHubReleaseAssetDto asset = dto.Assets[i];
                            if (asset == null)
                                continue;

                            assets.Add(new GitHubReleaseAssetInfo(
                                asset.Name,
                                asset.BrowserDownloadUrl,
                                asset.Size,
                                asset.Digest));
                        }
                    }

                    return new GitHubReleaseInfo(
                        dto.TagName,
                        dto.HtmlUrl,
                        dto.Draft,
                        dto.Prerelease,
                        assets);
                }
            }
            catch (Exception ex)
            {
                AppLogger.LogWarning("AppUpdater.ParseReleaseJson", $"Failed to parse GitHub release JSON: {ex.Message}");
                return null;
            }
#pragma warning restore CA1031
        }

        private async Task<HttpResponseMessage> SendWithSafeRedirectsAsync(
            Uri initialUrl,
            string userAgent,
            string acceptMediaType,
            HttpCompletionOption completionOption,
            CancellationToken cancellationToken)
        {
            Uri currentUrl = initialUrl;

            for (int redirectCount = 0; redirectCount <= MaxRedirects; redirectCount++)
            {
                if (!AppUpdater.IsAllowedGitHubUrl(currentUrl))
                {
                    AppLogger.LogWarning("AppUpdater", $"Blocked disallowed update host: '{currentUrl}'.");
                    return null;
                }

                HttpResponseMessage response;
                using (var request = new HttpRequestMessage(HttpMethod.Get, currentUrl))
                {
                    request.Headers.UserAgent.Clear();
                    if (!string.IsNullOrWhiteSpace(userAgent))
                    {
                        request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
                    }
                    else
                    {
                        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("visio_eddx_viewer", "1.0"));
                    }

                    if (!string.IsNullOrWhiteSpace(acceptMediaType))
                    {
                        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(acceptMediaType));
                    }

                    response = await _httpClient.SendAsync(request, completionOption, cancellationToken)
                        .ConfigureAwait(false);
                }

                if (!IsRedirectStatusCode(response.StatusCode))
                {
                    return response;
                }

                Uri location = response.Headers.Location;
                response.Dispose();

                if (location == null)
                {
                    AppLogger.LogWarning("AppUpdater", "Redirect response missing Location header.");
                    return null;
                }

                if (!location.IsAbsoluteUri)
                {
                    if (!Uri.TryCreate(currentUrl, location, out location))
                    {
                        AppLogger.LogWarning("AppUpdater", "Failed to resolve relative redirect Location.");
                        return null;
                    }
                }

                if (!AppUpdater.IsAllowedGitHubUrl(location))
                {
                    AppLogger.LogWarning("AppUpdater", $"Blocked redirect to disallowed host: '{location}'.");
                    return null;
                }

                currentUrl = location;
            }

            AppLogger.LogWarning("AppUpdater", string.Format(CultureInfo.InvariantCulture, "Exceeded maximum redirect limit ({0}).", MaxRedirects));
            return null;
        }

        private static bool IsRedirectStatusCode(HttpStatusCode statusCode)
        {
            int code = (int)statusCode;
            return code == 301 || code == 302 || code == 303 || code == 307 || code == 308;
        }

        private static async Task<byte[]> ReadBoundedBytesAsync(
            HttpContent content,
            long maxBytes,
            CancellationToken cancellationToken)
        {
            if (content == null)
                return Array.Empty<byte>();

            long? contentLength = content.Headers.ContentLength;
            if (contentLength.HasValue && contentLength.Value > maxBytes)
                return null;

            using (Stream stream = await content.ReadAsStreamAsync().ConfigureAwait(false))
            using (var memory = new MemoryStream())
            {
                byte[] buffer = new byte[8192];
                long total = 0;

                while (true)
                {
                    int read = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
                    if (read <= 0)
                        break;

                    total += read;
                    if (total > maxBytes)
                        return null;

                    memory.Write(buffer, 0, read);
                }

                return memory.ToArray();
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            _httpClient.Dispose();
        }
    }
}
