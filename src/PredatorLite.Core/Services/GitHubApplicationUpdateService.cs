using System.Buffers;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using PredatorLite.Core.Abstractions;
using PredatorLite.Core.Models;

namespace PredatorLite.Core.Services;

public sealed class GitHubApplicationUpdateService : IApplicationUpdateService
{
    private const int MaxMetadataBytes = 1024 * 1024;
    private const int MaxChecksumBytes = 1024;
    private const long MaxInstallerBytes = 256L * 1024 * 1024;
    private const string GitHubApiVersion = "2026-03-10";
    private const string AtomNamespace = "http://www.w3.org/2005/Atom";
    private static readonly TimeSpan DefaultRateLimitBackoff = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MaxRateLimitBackoff = TimeSpan.FromHours(2);

    private readonly HttpClient _httpClient;
    private readonly Uri _latestReleaseUri;
    private readonly Uri _releasesListUri;
    private readonly Uri _webLatestReleaseUri;
    private readonly Uri _webReleasesAtomUri;
    private readonly string _repositoryOwner;
    private readonly string _repositoryName;
    private readonly string _repositoryDownloadPrefix;
    private readonly string _repositoryReleasePrefix;
    private readonly string _downloadDirectory;
    private readonly string _userAgent;
    private long _apiRateLimitResetUtcTicks;
    private bool _disposed;

    public GitHubApplicationUpdateService(
        Uri latestReleaseUri,
        string repositoryOwner,
        string repositoryName,
        string downloadDirectory,
        string userAgentVersion)
        : this(
            new HttpClientHandler(),
            latestReleaseUri,
            repositoryOwner,
            repositoryName,
            downloadDirectory,
            userAgentVersion)
    {
    }

    public GitHubApplicationUpdateService(
        HttpMessageHandler httpMessageHandler,
        Uri latestReleaseUri,
        string repositoryOwner,
        string repositoryName,
        string downloadDirectory,
        string userAgentVersion)
    {
        ArgumentNullException.ThrowIfNull(httpMessageHandler);
        ArgumentNullException.ThrowIfNull(latestReleaseUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryOwner);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryName);
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(userAgentVersion);

        _repositoryOwner = repositoryOwner;
        _repositoryName = repositoryName;
        _repositoryDownloadPrefix = $"/{repositoryOwner}/{repositoryName}/releases/download/";
        _repositoryReleasePrefix = $"/{repositoryOwner}/{repositoryName}/releases/tag/";
        _latestReleaseUri = latestReleaseUri;
        ValidateLatestReleaseUri(_latestReleaseUri);
        _releasesListUri = new Uri(
            $"https://api.github.com/repos/{repositoryOwner}/{repositoryName}/releases?per_page=20",
            UriKind.Absolute);
        _webLatestReleaseUri = new Uri(
            $"https://github.com/{repositoryOwner}/{repositoryName}/releases/latest",
            UriKind.Absolute);
        _webReleasesAtomUri = new Uri(
            $"https://github.com/{repositoryOwner}/{repositoryName}/releases.atom",
            UriKind.Absolute);
        _downloadDirectory = Path.GetFullPath(downloadDirectory);
        _userAgent = $"PredatorLite/{userAgentVersion}";
        _httpClient = new HttpClient(httpMessageHandler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
    }

    public Task<ApplicationUpdateCheckResult> CheckAsync(
        Version currentVersion,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(currentVersion);
        return CheckAsync(
            ApplicationReleaseVersion.FromVersion(currentVersion),
            UpdateChannel.Stable,
            cancellationToken);
    }

    public Task<ApplicationUpdateCheckResult> CheckAsync(
        ApplicationReleaseVersion currentVersion,
        UpdateChannel channel,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return channel switch
        {
            UpdateChannel.Stable => CheckStableAsync(currentVersion, cancellationToken),
            UpdateChannel.Rc => CheckRcAsync(currentVersion, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(channel), channel, "Unsupported update channel.")
        };
    }

    public async Task<string> DownloadInstallerAsync(
        ApplicationUpdate update,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(update);
        ValidateUpdate(update);

        byte[] expectedHash = await DownloadExpectedHashAsync(update, cancellationToken)
            .ConfigureAwait(false);
        if (update.InstallerDigest is not null)
        {
            byte[] apiHash = Convert.FromHexString(update.InstallerDigest);
            if (!CryptographicOperations.FixedTimeEquals(expectedHash, apiHash))
            {
                throw new InvalidDataException("The installer checksum does not match GitHub's asset digest.");
            }
        }

        Directory.CreateDirectory(_downloadDirectory);
        string installerPath = Path.Combine(_downloadDirectory, update.InstallerFileName);
        string partialPath = $"{installerPath}.{Guid.NewGuid():N}.download";
        progress?.Report(0);
        try
        {
            using HttpRequestMessage request = CreateRequest(update.InstallerDownloadUri, "application/octet-stream");
            using HttpResponseMessage response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            ValidateAssetResponseUri(response.RequestMessage?.RequestUri ?? update.InstallerDownloadUri);
            if (response.Content.Headers.ContentLength is long contentLength &&
                contentLength != update.InstallerSize)
            {
                throw new InvalidDataException("The installer content length does not match release metadata.");
            }

            await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);
            await using FileStream destination = new(
                partialPath,
                new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    Options = FileOptions.Asynchronous | FileOptions.SequentialScan
                });
            using IncrementalHash hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(81920);
            long totalBytes = 0;
            try
            {
                while (true)
                {
                    int bytesRead = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (bytesRead == 0)
                    {
                        break;
                    }

                    totalBytes += bytesRead;
                    if (totalBytes > update.InstallerSize || totalBytes > MaxInstallerBytes)
                    {
                        throw new InvalidDataException("The installer download exceeded the declared size.");
                    }

                    await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken)
                        .ConfigureAwait(false);
                    hasher.AppendData(buffer, 0, bytesRead);
                    progress?.Report((int)Math.Min(99, totalBytes * 100 / update.InstallerSize));
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            if (totalBytes != update.InstallerSize)
            {
                throw new InvalidDataException("The installer download was incomplete.");
            }

            byte[] actualHash = hasher.GetHashAndReset();
            if (!CryptographicOperations.FixedTimeEquals(expectedHash, actualHash))
            {
                throw new InvalidDataException("The downloaded installer failed SHA-256 verification.");
            }

            await destination.DisposeAsync().ConfigureAwait(false);
            File.Move(partialPath, installerPath, overwrite: true);
            progress?.Report(100);
            return installerPath;
        }
        catch
        {
            TryDelete(partialPath);
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _httpClient.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task<ApplicationUpdateCheckResult> CheckStableAsync(
        ApplicationReleaseVersion currentVersion,
        CancellationToken cancellationToken)
    {
        if (IsInRateLimitBackoff())
        {
            return await CheckStableViaWebRedirectAsync(currentVersion, cancellationToken).ConfigureAwait(false);
        }

        using HttpRequestMessage request = CreateRequest(_latestReleaseUri, "application/vnd.github+json");
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", GitHubApiVersion);
        using HttpResponseMessage response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        if (IsRateLimitedResponse(response))
        {
            RecordRateLimitBackoff(response);
            return await CheckStableViaWebRedirectAsync(currentVersion, cancellationToken).ConfigureAwait(false);
        }

        response.EnsureSuccessStatusCode();
        ValidateLatestReleaseUri(response.RequestMessage?.RequestUri ?? _latestReleaseUri);

        byte[] payload = await ReadLimitedContentAsync(
            response.Content,
            MaxMetadataBytes,
            cancellationToken).ConfigureAwait(false);
        GitHubReleaseResponse release = JsonSerializer.Deserialize(
                payload,
                PredatorLiteJsonContext.Default.GitHubReleaseResponse) ??
            throw new InvalidDataException("GitHub returned an empty release response.");
        if (release.Draft || release.Prerelease)
        {
            throw new InvalidDataException("The latest-release endpoint returned a non-stable release.");
        }

        ApplicationReleaseVersion latestVersion = ParseStableReleaseVersion(release.TagName);
        return BuildApiCheckResult(release, latestVersion, currentVersion);
    }

    private async Task<ApplicationUpdateCheckResult> CheckRcAsync(
        ApplicationReleaseVersion currentVersion,
        CancellationToken cancellationToken)
    {
        if (IsInRateLimitBackoff())
        {
            return await CheckRcViaWebAtomAsync(currentVersion, cancellationToken).ConfigureAwait(false);
        }

        using HttpRequestMessage request = CreateRequest(_releasesListUri, "application/vnd.github+json");
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", GitHubApiVersion);
        using HttpResponseMessage response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        if (IsRateLimitedResponse(response))
        {
            RecordRateLimitBackoff(response);
            return await CheckRcViaWebAtomAsync(currentVersion, cancellationToken).ConfigureAwait(false);
        }

        response.EnsureSuccessStatusCode();
        ValidateReleasesListUri(response.RequestMessage?.RequestUri ?? _releasesListUri);

        byte[] payload = await ReadLimitedContentAsync(
            response.Content,
            MaxMetadataBytes,
            cancellationToken).ConfigureAwait(false);
        GitHubReleaseResponse[] releases = JsonSerializer.Deserialize(
                payload,
                PredatorLiteJsonContext.Default.GitHubReleaseResponseArray) ??
            throw new InvalidDataException("GitHub returned an empty releases list.");

        GitHubReleaseResponse? bestRelease = null;
        ApplicationReleaseVersion bestVersion = default;
        foreach (GitHubReleaseResponse candidate in releases)
        {
            if (candidate.Draft ||
                !TryParsePublicReleaseTag(candidate.TagName, out ApplicationReleaseVersion candidateVersion) ||
                candidate.Prerelease != candidateVersion.IsPrerelease)
            {
                continue;
            }

            if (bestRelease is null || candidateVersion > bestVersion)
            {
                bestRelease = candidate;
                bestVersion = candidateVersion;
            }
        }

        if (bestRelease is null)
        {
            throw new InvalidDataException("GitHub did not return any eligible stable or RC releases.");
        }

        return BuildApiCheckResult(bestRelease, bestVersion, currentVersion);
    }

    private ApplicationUpdateCheckResult BuildApiCheckResult(
        GitHubReleaseResponse release,
        ApplicationReleaseVersion latestVersion,
        ApplicationReleaseVersion currentVersion)
    {
        if (latestVersion <= currentVersion)
        {
            return new ApplicationUpdateCheckResult(latestVersion.BaseVersion, null, latestVersion);
        }

        Uri releasePageUri = ParseReleasePageUri(release.HtmlUrl, latestVersion);
        string installerFileName = $"PredatorLite-Setup-{latestVersion.DisplayVersion}-win-x64.exe";
        string checksumFileName = $"{installerFileName}.sha256";
        GitHubReleaseAssetResponse installerAsset = GetSingleAsset(release.Assets, installerFileName);
        GitHubReleaseAssetResponse checksumAsset = GetSingleAsset(release.Assets, checksumFileName);
        if (!string.Equals(installerAsset.State, "uploaded", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(checksumAsset.State, "uploaded", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The release assets are not fully uploaded.");
        }

        if (installerAsset.Size <= 0 || installerAsset.Size > MaxInstallerBytes)
        {
            throw new InvalidDataException("The installer size is outside the accepted range.");
        }

        Uri installerUri = ParseAssetUri(installerAsset.BrowserDownloadUrl, installerFileName);
        Uri checksumUri = ParseAssetUri(checksumAsset.BrowserDownloadUrl, checksumFileName);
        string? installerDigest = ParseOptionalDigest(installerAsset.Digest);
        return new ApplicationUpdateCheckResult(
            latestVersion.BaseVersion,
            new ApplicationUpdate(
                latestVersion.BaseVersion,
                releasePageUri,
                installerFileName,
                installerUri,
                checksumUri,
                installerAsset.Size,
                installerDigest,
                latestVersion),
            latestVersion);
    }

    private async Task<ApplicationUpdateCheckResult> CheckStableViaWebRedirectAsync(
        ApplicationReleaseVersion currentVersion,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage latestRequest = CreateRequest(
            _webLatestReleaseUri,
            accept: string.Empty,
            method: HttpMethod.Head);
        using HttpResponseMessage latestResponse = await _httpClient.SendAsync(
            latestRequest,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);

        Uri releasePageUri = ResolveWebReleasePageUri(latestResponse);
        if (!TryExtractReleaseTag(releasePageUri, out string tagName))
        {
            throw new InvalidDataException(
                "The release page URL is outside the configured GitHub repository.");
        }

        ApplicationReleaseVersion latestVersion = ParseStableReleaseVersion(tagName);
        ValidateReleasePageUri(releasePageUri, latestVersion);
        return await BuildWebProbedCheckResultAsync(
            latestVersion,
            releasePageUri,
            currentVersion,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<ApplicationUpdateCheckResult> CheckRcViaWebAtomAsync(
        ApplicationReleaseVersion currentVersion,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage feedRequest = CreateRequest(
            _webReleasesAtomUri,
            "application/atom+xml, application/xml;q=0.9");
        using HttpResponseMessage feedResponse = await _httpClient.SendAsync(
            feedRequest,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        feedResponse.EnsureSuccessStatusCode();
        ValidateWebReleasesAtomUri(feedResponse.RequestMessage?.RequestUri ?? _webReleasesAtomUri);

        byte[] payload = await ReadLimitedContentAsync(
            feedResponse.Content,
            MaxMetadataBytes,
            cancellationToken).ConfigureAwait(false);
        (ApplicationReleaseVersion latestVersion, Uri releasePageUri) = ParseHighestPublicReleaseFromAtom(payload);
        ValidateReleasePageUri(releasePageUri, latestVersion);
        return await BuildWebProbedCheckResultAsync(
            latestVersion,
            releasePageUri,
            currentVersion,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<ApplicationUpdateCheckResult> BuildWebProbedCheckResultAsync(
        ApplicationReleaseVersion latestVersion,
        Uri releasePageUri,
        ApplicationReleaseVersion currentVersion,
        CancellationToken cancellationToken)
    {
        if (latestVersion <= currentVersion)
        {
            return new ApplicationUpdateCheckResult(latestVersion.BaseVersion, null, latestVersion);
        }

        string tagName = latestVersion.TagName;
        string installerFileName = $"PredatorLite-Setup-{latestVersion.DisplayVersion}-win-x64.exe";
        string checksumFileName = $"{installerFileName}.sha256";
        Uri installerUri = ParseAssetUri(
            $"https://github.com/{_repositoryOwner}/{_repositoryName}/releases/download/{tagName}/{installerFileName}",
            installerFileName);
        Uri checksumUri = ParseAssetUri(
            $"https://github.com/{_repositoryOwner}/{_repositoryName}/releases/download/{tagName}/{checksumFileName}",
            checksumFileName);

        Task<long?> installerLengthTask = ProbeAssetLengthAsync(installerUri, cancellationToken);
        Task<long?> checksumLengthTask = ProbeAssetLengthAsync(checksumUri, cancellationToken);
        await Task.WhenAll(installerLengthTask, checksumLengthTask).ConfigureAwait(false);

        long? installerSize = await installerLengthTask.ConfigureAwait(false);
        long? checksumSize = await checksumLengthTask.ConfigureAwait(false);
        if (installerSize is not > 0 || installerSize.Value > MaxInstallerBytes)
        {
            throw new InvalidDataException("The installer size is outside the accepted range.");
        }

        if (checksumSize is <= 0 or > MaxChecksumBytes)
        {
            throw new InvalidDataException("The installer checksum sidecar size is outside the accepted range.");
        }

        return new ApplicationUpdateCheckResult(
            latestVersion.BaseVersion,
            new ApplicationUpdate(
                latestVersion.BaseVersion,
                releasePageUri,
                installerFileName,
                installerUri,
                checksumUri,
                installerSize.Value,
                InstallerDigest: null,
                ReleaseVersion: latestVersion),
            latestVersion);
    }

    private (ApplicationReleaseVersion Version, Uri ReleasePageUri) ParseHighestPublicReleaseFromAtom(byte[] payload)
    {
        XmlReaderSettings settings = new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersFromEntities = 0,
            MaxCharactersInDocument = MaxMetadataBytes
        };

        ApplicationReleaseVersion bestVersion = default;
        Uri? bestPageUri = null;
        try
        {
            using MemoryStream stream = new(payload, writable: false);
            using XmlReader reader = XmlReader.Create(stream, settings);
            bool inEntry = false;
            int entryDepth = -1;
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element &&
                    reader.LocalName == "entry" &&
                    reader.NamespaceURI == AtomNamespace)
                {
                    if (!reader.IsEmptyElement)
                    {
                        inEntry = true;
                        entryDepth = reader.Depth;
                    }

                    continue;
                }

                if (reader.NodeType == XmlNodeType.EndElement &&
                    inEntry &&
                    reader.Depth == entryDepth &&
                    reader.LocalName == "entry" &&
                    reader.NamespaceURI == AtomNamespace)
                {
                    inEntry = false;
                    entryDepth = -1;
                    continue;
                }

                if (!inEntry ||
                    reader.NodeType != XmlNodeType.Element ||
                    reader.LocalName != "link" ||
                    reader.NamespaceURI != AtomNamespace)
                {
                    continue;
                }

                string? rel = reader.GetAttribute("rel");
                if (!string.IsNullOrEmpty(rel) && !string.Equals(rel, "alternate", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string? href = reader.GetAttribute("href");
                if (string.IsNullOrWhiteSpace(href) ||
                    !Uri.TryCreate(href, UriKind.RelativeOrAbsolute, out Uri? candidateUri))
                {
                    continue;
                }

                Uri absoluteUri = candidateUri.IsAbsoluteUri
                    ? candidateUri
                    : new Uri(_webReleasesAtomUri, candidateUri);
                if (!TryExtractReleaseTag(absoluteUri, out string tagName) ||
                    !TryParsePublicReleaseTag(tagName, out ApplicationReleaseVersion candidateVersion))
                {
                    continue;
                }

                if (bestPageUri is null || candidateVersion > bestVersion)
                {
                    bestVersion = candidateVersion;
                    bestPageUri = absoluteUri;
                }
            }
        }
        catch (XmlException exception)
        {
            throw new InvalidDataException("GitHub releases feed is malformed.", exception);
        }

        return bestPageUri is not null
            ? (bestVersion, bestPageUri)
            : throw new InvalidDataException("GitHub releases feed did not contain any eligible stable or RC releases.");
    }

    private bool IsInRateLimitBackoff() =>
        DateTimeOffset.UtcNow.UtcTicks < Volatile.Read(ref _apiRateLimitResetUtcTicks);

    private HttpRequestMessage CreateRequest(Uri uri, string accept, HttpMethod? method = null)
    {
        HttpRequestMessage request = new(method ?? HttpMethod.Get, uri);
        if (!string.IsNullOrEmpty(accept))
        {
            request.Headers.Accept.ParseAdd(accept);
        }

        request.Headers.UserAgent.ParseAdd(_userAgent);
        return request;
    }

    private static bool IsRateLimitedResponse(HttpResponseMessage response) =>
        response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests;

    private void RecordRateLimitBackoff(HttpResponseMessage response)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset resetAt = now.Add(DefaultRateLimitBackoff);

        if (response.Headers.RetryAfter is { } retryAfter)
        {
            if (retryAfter.Delta is TimeSpan delta && delta > TimeSpan.Zero)
            {
                resetAt = now.Add(delta);
            }
            else if (retryAfter.Date is DateTimeOffset date && date > now)
            {
                resetAt = date;
            }
        }
        else if (response.Headers.TryGetValues("X-RateLimit-Reset", out IEnumerable<string>? values))
        {
            string? raw = values.FirstOrDefault();
            if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long unixSeconds) &&
                unixSeconds > 0)
            {
                try
                {
                    DateTimeOffset parsed = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
                    if (parsed > now)
                    {
                        resetAt = parsed;
                    }
                }
                catch (ArgumentOutOfRangeException)
                {
                }
            }
        }

        DateTimeOffset maxReset = now.Add(MaxRateLimitBackoff);
        if (resetAt > maxReset)
        {
            resetAt = maxReset;
        }

        Volatile.Write(ref _apiRateLimitResetUtcTicks, resetAt.UtcTicks);
    }

    private Uri ResolveWebReleasePageUri(HttpResponseMessage response)
    {
        if (IsRedirectStatusCode(response.StatusCode) && response.Headers.Location is Uri location)
        {
            return location.IsAbsoluteUri
                ? location
                : new Uri(_webLatestReleaseUri, location);
        }

        response.EnsureSuccessStatusCode();
        return response.RequestMessage?.RequestUri ??
            throw new InvalidDataException("GitHub did not resolve the latest stable release page.");
    }

    private static bool IsRedirectStatusCode(HttpStatusCode statusCode) => statusCode is
        HttpStatusCode.MovedPermanently or
        HttpStatusCode.Found or
        HttpStatusCode.SeeOther or
        HttpStatusCode.TemporaryRedirect or
        HttpStatusCode.PermanentRedirect;

    private async Task<long?> ProbeAssetLengthAsync(Uri assetUri, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = CreateRequest(
            assetUri,
            "application/octet-stream",
            HttpMethod.Head);
        using HttpResponseMessage response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        ValidateAssetResponseUri(response.RequestMessage?.RequestUri ?? assetUri);
        return response.Content.Headers.ContentLength;
    }

    private bool TryExtractReleaseTag(Uri uri, out string tagName)
    {
        tagName = string.Empty;
        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
            !uri.AbsolutePath.StartsWith(_repositoryReleasePrefix, StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        string candidate = Uri.UnescapeDataString(uri.AbsolutePath[_repositoryReleasePrefix.Length..]);
        if (string.IsNullOrWhiteSpace(candidate) || candidate.Contains('/'))
        {
            return false;
        }

        tagName = candidate;
        return true;
    }

    private async Task<byte[]> DownloadExpectedHashAsync(
        ApplicationUpdate update,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = CreateRequest(update.ChecksumDownloadUri, "application/octet-stream");
        using HttpResponseMessage response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        ValidateAssetResponseUri(response.RequestMessage?.RequestUri ?? update.ChecksumDownloadUri);
        byte[] payload = await ReadLimitedContentAsync(
            response.Content,
            MaxChecksumBytes,
            cancellationToken).ConfigureAwait(false);
        string checksumLine = Encoding.ASCII.GetString(payload).Trim();
        if (checksumLine.Length <= 66 ||
            checksumLine[64] != ' ' ||
            checksumLine[65] != ' ' ||
            !IsSha256Hex(checksumLine.AsSpan(0, 64)) ||
            !string.Equals(checksumLine[66..], update.InstallerFileName, StringComparison.Ordinal))
        {
            throw new InvalidDataException("The installer checksum sidecar is malformed.");
        }

        return Convert.FromHexString(checksumLine.AsSpan(0, 64));
    }

    private void ValidateUpdate(ApplicationUpdate update)
    {
        ApplicationReleaseVersion releaseVersion = update.EffectiveReleaseVersion;
        if (releaseVersion.Kind == ApplicationReleaseKind.Beta)
        {
            throw new InvalidDataException("Beta releases are not eligible for installation.");
        }

        string expectedInstallerName = $"PredatorLite-Setup-{releaseVersion.DisplayVersion}-win-x64.exe";
        if (!string.Equals(update.InstallerFileName, expectedInstallerName, StringComparison.Ordinal))
        {
            throw new InvalidDataException("The update installer name does not match its version.");
        }

        if (update.InstallerSize <= 0 || update.InstallerSize > MaxInstallerBytes)
        {
            throw new InvalidDataException("The update installer size is outside the accepted range.");
        }

        ValidateReleasePageUri(update.ReleasePageUri, releaseVersion);
        ValidateAssetUri(update.InstallerDownloadUri, update.InstallerFileName);
        ValidateAssetUri(update.ChecksumDownloadUri, $"{update.InstallerFileName}.sha256");
        if (update.InstallerDigest is not null && !IsSha256Hex(update.InstallerDigest))
        {
            throw new InvalidDataException("The update installer digest is malformed.");
        }
    }

    private static GitHubReleaseAssetResponse GetSingleAsset(
        IReadOnlyList<GitHubReleaseAssetResponse>? assets,
        string expectedName)
    {
        GitHubReleaseAssetResponse[] matches = assets?
            .Where(asset => string.Equals(asset.Name, expectedName, StringComparison.Ordinal))
            .ToArray() ?? [];
        return matches.Length == 1
            ? matches[0]
            : throw new InvalidDataException($"The release must contain exactly one {expectedName} asset.");
    }

    private Uri ParseAssetUri(string? value, string expectedName)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri))
        {
            throw new InvalidDataException($"The {expectedName} download URL is invalid.");
        }

        ValidateAssetUri(uri, expectedName);
        return uri;
    }

    private Uri ParseReleasePageUri(string? value, ApplicationReleaseVersion expectedVersion)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri))
        {
            throw new InvalidDataException("The release page URL is invalid.");
        }

        ValidateReleasePageUri(uri, expectedVersion);
        return uri;
    }

    private void ValidateLatestReleaseUri(Uri uri)
    {
        string expectedPath = $"/repos/{_repositoryOwner}/{_repositoryName}/releases/latest";
        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase) ||
            !uri.AbsolutePath.Equals(expectedPath, StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new InvalidDataException("The latest-release URL is outside the configured GitHub repository.");
        }
    }

    private void ValidateReleasesListUri(Uri uri)
    {
        string expectedPath = $"/repos/{_repositoryOwner}/{_repositoryName}/releases";
        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase) ||
            !uri.AbsolutePath.Equals(expectedPath, StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrEmpty(uri.Query) &&
                !uri.Query.Equals(_releasesListUri.Query, StringComparison.OrdinalIgnoreCase)) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new InvalidDataException("The releases list URL is outside the configured GitHub repository.");
        }
    }

    private void ValidateWebReleasesAtomUri(Uri uri)
    {
        string expectedPath = $"/{_repositoryOwner}/{_repositoryName}/releases.atom";
        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
            !uri.AbsolutePath.Equals(expectedPath, StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new InvalidDataException("The releases feed URL is outside the configured GitHub repository.");
        }
    }

    private void ValidateAssetUri(Uri uri, string expectedName)
    {
        string fileName = Uri.UnescapeDataString(uri.Segments[^1]);
        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
            !uri.AbsolutePath.StartsWith(_repositoryDownloadPrefix, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(fileName, expectedName, StringComparison.Ordinal) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new InvalidDataException($"The {expectedName} asset URL is outside the configured GitHub repository.");
        }
    }

    private void ValidateReleasePageUri(Uri uri, ApplicationReleaseVersion expectedVersion)
    {
        if (!TryExtractReleaseTag(uri, out string tagName) ||
            !TryParsePublicReleaseTag(tagName, out ApplicationReleaseVersion actualVersion) ||
            actualVersion != expectedVersion)
        {
            throw new InvalidDataException(
                "The release page URL is outside the configured GitHub repository.");
        }
    }

    private static void ValidateAssetResponseUri(Uri uri)
    {
        bool trustedHost = uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) || !trustedHost)
        {
            throw new InvalidDataException("GitHub redirected an update asset to an untrusted location.");
        }
    }

    private static ApplicationReleaseVersion ParseStableReleaseVersion(string? tagName)
    {
        if (!ApplicationReleaseVersion.TryParse(
                tagName,
                out ApplicationReleaseVersion parsed,
                allowLeadingV: true,
                allowBuildMetadata: false) ||
            !parsed.IsStable)
        {
            throw new InvalidDataException("The stable release tag is not a three-component version.");
        }

        return parsed;
    }

    private static bool TryParsePublicReleaseTag(string? tagName, out ApplicationReleaseVersion parsed)
    {
        if (!ApplicationReleaseVersion.TryParse(
                tagName,
                out parsed,
                allowLeadingV: true,
                allowBuildMetadata: false) ||
            parsed.Kind == ApplicationReleaseKind.Beta)
        {
            parsed = default;
            return false;
        }

        return true;
    }

    private static string? ParseOptionalDigest(string? digest)
    {
        if (string.IsNullOrWhiteSpace(digest))
        {
            return null;
        }

        if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The installer asset digest does not use SHA-256.");
        }

        string hash = digest[7..];
        return IsSha256Hex(hash)
            ? hash
            : throw new InvalidDataException("The installer asset digest is malformed.");
    }

    private static bool IsSha256Hex(string value) => IsSha256Hex(value.AsSpan());

    private static bool IsSha256Hex(ReadOnlySpan<char> value)
    {
        if (value.Length != 64)
        {
            return false;
        }

        foreach (char character in value)
        {
            if (!((character >= '0' && character <= '9') ||
                (character >= 'a' && character <= 'f') ||
                (character >= 'A' && character <= 'F')))
            {
                return false;
            }
        }

        return true;
    }

    private static async Task<byte[]> ReadLimitedContentAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is long contentLength && contentLength > maxBytes)
        {
            throw new InvalidDataException("The update response exceeded the accepted size.");
        }

        await using Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using MemoryStream buffer = new();
        byte[] chunk = ArrayPool<byte>.Shared.Rent(8192);
        try
        {
            while (true)
            {
                int bytesRead = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
                if (bytesRead == 0)
                {
                    return buffer.ToArray();
                }

                if (buffer.Length + bytesRead > maxBytes)
                {
                    throw new InvalidDataException("The update response exceeded the accepted size.");
                }

                buffer.Write(chunk, 0, bytesRead);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
        }
    }
}

internal sealed class GitHubReleaseResponse
{
    [JsonPropertyName("tag_name")]
    public string? TagName { get; init; }

    [JsonPropertyName("html_url")]
    public string? HtmlUrl { get; init; }

    [JsonPropertyName("draft")]
    public bool Draft { get; init; }

    [JsonPropertyName("prerelease")]
    public bool Prerelease { get; init; }

    [JsonPropertyName("assets")]
    public IReadOnlyList<GitHubReleaseAssetResponse>? Assets { get; init; }
}

internal sealed class GitHubReleaseAssetResponse
{
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("state")]
    public string? State { get; init; }

    [JsonPropertyName("size")]
    public long Size { get; init; }

    [JsonPropertyName("digest")]
    public string? Digest { get; init; }

    [JsonPropertyName("browser_download_url")]
    public string? BrowserDownloadUrl { get; init; }
}
