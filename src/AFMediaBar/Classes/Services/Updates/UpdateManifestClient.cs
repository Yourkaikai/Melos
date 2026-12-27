using System.IO;
using System.Net.Http;
using AFMediaBar.Classes.Models.Updates;

namespace AFMediaBar.Classes.Services.Updates;

/// <summary>
/// 一次清单读取的结果。
/// Result of one manifest fetch.
/// </summary>
/// <param name="Manifest">成功时的清单。/ Parsed manifest on success.</param>
/// <param name="FailureReason">失败原因；可直接展示。/ Failure reason, ready to display.</param>
/// <param name="Endpoint">实际使用的端点地址。/ Endpoint that was actually used.</param>
public sealed record UpdateManifestFetchResult(UpdateManifest? Manifest, string? FailureReason, string? Endpoint)
{
    /// <summary>是否读取成功。/ Whether the fetch succeeded.</summary>
    public bool Succeeded => Manifest is not null;

    internal UpdateFailure? FailureDetail { get; init; }

    internal static UpdateManifestFetchResult Failed(UpdateFailure? reason) =>
        new(null, reason?.Text, null) { FailureDetail = reason };
}

/// <summary>
/// 版本清单的读取器。
///
/// 只在<a href="UpdateSourcePlanPolicy">非代理端点</a>之间回退：安装包有清单里的 SHA-256 兜底，清单没有，
/// 所以清单一旦经第三方代理获取，"哈希保护"就会退化成"信任代理"。所有失败都被转换成一句可直接展示的原因，
/// 更新链路永远不会因为网络问题向调用方抛异常。
/// Reader for the version manifest.
///
/// It only falls back between <a href="UpdateSourcePlanPolicy">non-proxy endpoints</a>: an installer is backstopped
/// by the SHA-256 in the manifest while the manifest is not, so fetching the manifest through a third-party proxy
/// would degrade hash protection into trusting that proxy. Every failure is turned into a reason that can be shown
/// as-is, and the update path never throws at its caller because of a network problem.
/// </summary>
public sealed class UpdateManifestClient
{
    internal const string ProductId = "melos";

    /// <summary>Legacy key for compatibility. The updater no longer reads this environment variable.</summary>
    public const string ManifestUrlOverrideVariable = "AFMEDIABAR_UPDATE_MANIFEST_URL";

    private const string RepositoryApi = "https://api.github.com/repos/Yourkaikai/Melos/contents/docs/latest.json?ref=main";
    private const string DomesticManifest = "https://cnb.cool/Yourkaikai/Melos/-/git/raw/melos-updates/latest.json";
    // This small JSON document supplies the trusted digest. A redirect is a failed endpoint,
    // not permission to accept an unrelated site's manifest. Installer downloads use a separate client.
    private const int MaxManifestBytes = 256 * 1024;
    private static readonly HttpClient SharedClient = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    })
    {
        Timeout = TimeSpan.FromSeconds(6),
        MaxResponseContentBufferSize = MaxManifestBytes
    };
    private readonly HttpClient _http;
    private readonly Func<string>? _testEndpoint;

    public UpdateManifestClient() : this(SharedClient) { }

    internal UpdateManifestClient(HttpClient http) => _http = http;

    // Only the test assembly injects endpoints. An inherited environment or a
    // temporary data directory must never change the production trust anchor.
    internal UpdateManifestClient(Func<string> endpoint, HttpClient? http = null) : this(http ?? SharedClient) =>
        _testEndpoint = endpoint;

    /// <summary>Prefer the repository's current manifest. If the API is unavailable or rate-limited,
    /// read both public copies and use the newer valid release while their caches converge.</summary>
    public async Task<UpdateManifestFetchResult> FetchAsync(string userAgent, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> endpoints = _testEndpoint is null ? ResolveEndpoints() : [_testEndpoint().Trim()];
        var primary = await FetchEndpointAsync(endpoints[0], userAgent, cancellationToken).ConfigureAwait(false);
        if (primary.Succeeded || endpoints.Count == 1)
        {
            return primary;
        }

        var alternatives = await Task.WhenAll(endpoints.Skip(1).Where(endpoint => endpoint != DomesticManifest)
            .Select(endpoint => FetchEndpointAsync(endpoint, userAgent, cancellationToken))).ConfigureAwait(false);
        var best = primary;
        foreach (var candidate in alternatives)
        {
            if (candidate.Manifest is { } manifest &&
                (best.Manifest is null || UpdateVersionPolicy.IsUpdateAvailable(best.Manifest.Version, manifest.Version)))
            {
                best = candidate;
            }
        }

        // Keep checks on GitHub whenever a valid first-party copy is available.
        if (best.Succeeded) return best;
        return await FetchEndpointAsync(DomesticManifest, userAgent, cancellationToken).ConfigureAwait(false);
    }

    private static bool IsDomesticRelease(UpdateManifest manifest)
    {
        // A mirror may only advertise a normal, matched pair of Melos installers.
        // Never accept extra destinations, proxy templates or forced updates here.
        if (!Version.TryParse(manifest.Version, out var version) || version.ToString() != manifest.Version ||
            manifest.Mandatory || manifest.MinimumSupportedVersion is not null ||
            manifest.Accelerators is not null || manifest.PortableDownloadUrl is not null ||
            manifest.ReleaseNotesUrl is not null || manifest.Packages is not [var domestic, var original]) return false;
        var tag = UpdateVersionPolicy.FormatDisplay(manifest.Version);
        if (manifest.ReleasePageUrl == "https://github.com/Yourkaikai/Melos/releases/tag/V" + version)
            tag = "V" + version;
        var path = $"/download/{tag}/Melos-Setup-{tag}.exe";
        const string github = "https://github.com/Yourkaikai/Melos/releases";
        return manifest.ReleasePageUrl == $"{github}/tag/{tag}" &&
            domestic.Url == "https://cnb.cool/Yourkaikai/Melos/-/releases" + path && original.Url == github + path &&
            domestic.Size is > 0 && domestic.Size == original.Size && domestic.Sha256 == original.Sha256;
    }

    private async Task<UpdateManifestFetchResult> FetchEndpointAsync(
        string endpoint, string userAgent, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var (content, failure) = await ReadEndpointAsync(endpoint, userAgent, cancellationToken).ConfigureAwait(false);
            if (content is null)
            {
                return UpdateManifestFetchResult.Failed(failure);
            }

            var parsed = UpdateManifestParser.Parse(content, ProductId);
            if (endpoint == DomesticManifest && parsed.Manifest is { } manifest && !IsDomesticRelease(manifest))
                return UpdateManifestFetchResult.Failed(new UpdateFailure("Update.Reason.ManifestInvalidJson"));
            return new(parsed.Manifest, parsed.FailureReason, parsed.Manifest is null ? null : endpoint)
                { FailureDetail = parsed.FailureDetail };
        }
        catch (InvalidOperationException)
        {
            // HTTP 200 can still carry an unknown charset or incomplete Unicode escapes.
            // Both fail while reading strings. One bad copy must not abort the other endpoints.
            return UpdateManifestFetchResult.Failed(new UpdateFailure("Update.Reason.ManifestInvalidJson"));
        }
    }

    /// <summary>Only project-owned repositories may supply the expected installer digest.</summary>
    public static IReadOnlyList<string> ResolveEndpoints()
    {
        return
        [
            RepositoryApi,
            "https://yourkaikai.github.io/Melos/latest.json",
            "https://raw.githubusercontent.com/Yourkaikai/Melos/main/docs/latest.json",
            DomesticManifest
        ];
    }

    private async Task<(string? Content, UpdateFailure? FailureReason)> ReadEndpointAsync(
        string endpoint,
        string userAgent,
        CancellationToken cancellationToken)
    {
        try
        {
            // Classify before any filesystem access. UNC and device paths never
            // enter File.Exists or a URI-to-file conversion, even in tests.
            if (_testEndpoint is not null && endpoint.Length >= 3 && char.IsAsciiLetter(endpoint[0]) &&
                endpoint[1] == ':' && endpoint[2] is '\\' or '/' && Path.IsPathFullyQualified(endpoint))
            {
                if (new DriveInfo(endpoint[..3]).DriveType != DriveType.Fixed)
                    return (null, new UpdateFailure("Update.Reason.ManifestEndpointInvalid"));
                await using var file = new FileStream(endpoint, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
                if (file.Length > MaxManifestBytes)
                    return (null, new UpdateFailure("Update.Reason.ManifestInvalidJson"));
                using var reader = new StreamReader(file);
                return (await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false), null);
            }

            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
            {
                return (null, new UpdateFailure("Update.Reason.ManifestEndpointInvalid"));
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd(userAgent);
            request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
            if (endpoint == RepositoryApi)
            {
                request.Headers.Accept.ParseAdd("application/vnd.github.raw+json");
            }

            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                ServiceFailureLog.Report(nameof(UpdateManifestClient), status: (int)response.StatusCode);
                return (null, new UpdateFailure("Update.Reason.ManifestHttp", (int)response.StatusCode));
            }

            return (await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false), null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            ServiceFailureLog.Report("UpdateManifestClient", exception);
            return (null, new UpdateFailure("Update.Reason.ManifestNetwork"));
        }
    }
}
