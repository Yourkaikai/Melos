using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace AFMediaBar.Classes.Services.Credits;

/// <summary>
/// 公开感谢名单的当前数据来源。
/// Origin of the public supporter roll currently being shown.
/// </summary>
public enum SupporterRollSource
{
    /// <summary>随软件版本内置的名单快照。 / Built-in snapshot bundled with this version.</summary>
    Embedded,

    /// <summary>本机已保存的上一次有效公开名单。 / Locally cached valid public roll from an earlier sync.</summary>
    LocalCache,

    /// <summary>本次会话刚刚从公开名单地址同步的最新内容。 / Freshly synced from the public roll endpoint in this session.</summary>
    Live,
}

/// <summary>
/// 公开感谢名单服务对外发布的不可变状态快照。
/// Immutable state snapshot published by <see cref="SupporterRollService"/>.
/// </summary>
/// <param name="Names">当前可展示的公开署名列表。 / Public supporter aliases ready to display.</param>
/// <param name="Source">当前名单的数据来源。 / Origin of the current list.</param>
/// <param name="IsRefreshing">是否正在后台拉取最新名单。 / Whether a background refresh is currently running.</param>
/// <param name="LastRefreshFailed">最近一次刷新是否因网络或内容校验失败而保留旧内容。 / Whether the most recent refresh failed and preserved the previous list.</param>
/// <param name="LastSyncedUtc">最近一次成功同步到最新名单的 UTC 时间；尚无时为 null。 / UTC timestamp of the latest successful sync, or null if not yet synced.</param>
public sealed record SupporterRollSnapshot(
    IReadOnlyList<string> Names,
    SupporterRollSource Source,
    bool IsRefreshing,
    bool LastRefreshFailed,
    DateTimeOffset? LastSyncedUtc);

/// <summary>
/// 公开感谢名单的离线优先同步与本机缓存服务。
/// Offline-first live fetch and local disk cache service for the public Melos supporter roll.
///
/// 隐私边界：只对公开只读名单地址发起普通 GET 请求，不带任何查询参数、账号信息、设备标识或支付记录；
/// 任何网络失败、超时、体积超限或格式异常都不会覆盖已有的有效名单，也不会向界面抛出异常。
/// Privacy boundary: performs read-only HTTP GET requests against the public supporter list endpoints only,
/// with zero query parameters, telemetry, user identifiers, or payment data. Any network error, timeout,
/// oversized response, or invalid payload preserves the previously valid cached or bundled roll silently.
/// </summary>
public sealed class SupporterRollService : IDisposable
{
    /// <summary>主公开名单地址（GitHub Pages）。 / Primary public roll endpoint (GitHub Pages).</summary>
    public const string PrimaryEndpoint = "https://yourkaikai.github.io/Melos/supporters.json";

    /// <summary>备用公开名单地址（GitHub Raw）。 / Fallback public roll endpoint (GitHub Raw).</summary>
    public const string FallbackEndpoint = "https://raw.githubusercontent.com/Yourkaikai/Melos/gh-pages/supporters.json";

    /// <summary>默认的公开名单读取顺序。 / Default ordered endpoints for fetching the public roll.</summary>
    public static IReadOnlyList<string> DefaultEndpoints { get; } = [PrimaryEndpoint, FallbackEndpoint];

    /// <summary>单次响应硬性体积上限（256 KiB）。 / Hard byte ceiling for a single response (256 KiB).</summary>
    public const int MaxResponseBytes = 256 * 1024;

    /// <summary>公开名单最大条目上限。 / Maximum number of supporter aliases accepted from a payload.</summary>
    public const int MaxEntries = SupporterRoll.MaxEntries;

    /// <summary>单次网络请求超时时间。 / Per-request timeout.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(6);

    /// <summary>自动刷新冷却间隔，避免频繁切换页面重复请求。 / Cooldown for automatic refreshes when revisiting the page.</summary>
    public static readonly TimeSpan AutoRefreshCooldown = TimeSpan.FromSeconds(60);

    /// <summary>手动刷新防抖间隔，防止连续误点。 / Short debounce for manual refresh clicks.</summary>
    public static readonly TimeSpan ManualRefreshDebounce = TimeSpan.FromSeconds(3);

    private const int CacheSchemaVersion = 1;
    private const string CacheFileName = "supporters.json";

    private readonly IReadOnlyList<string> _endpoints;
    private readonly HttpClient _httpClient;
    private readonly string _cacheFilePath;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly TimeSpan _autoRefreshCooldown;
    private readonly TimeSpan _manualRefreshDebounce;
    private readonly TimeSpan _requestTimeout;
    private readonly int _maxResponseBytes;
    private readonly AppLogService? _log;
    private readonly SemaphoreSlim _fetchGate = new(1, 1);
    private readonly object _stateLock = new();
    private readonly CancellationTokenSource _disposeCts = new();

    private SupporterRollSnapshot _current;
    private DateTimeOffset? _lastAutoCheckedUtc;
    private DateTimeOffset? _lastManualCheckedUtc;
    private volatile bool _disposed;

    /// <summary>当前最新的名单快照；构造后即刻可用，无需等待网络。 / Latest roll snapshot, available immediately on construction without blocking on network I/O.</summary>
    public SupporterRollSnapshot Current
    {
        get
        {
            lock (_stateLock)
                return _current;
        }
    }

    /// <summary>本机缓存文件路径（用于诊断与测试）。 / Local disk cache file path (for diagnostics and tests).</summary>
    internal string CacheFilePath => _cacheFilePath;

    /// <summary>快照变化时触发（可能在后台线程上）。 / Raised whenever the snapshot changes (may fire on a background thread).</summary>
    public event Action<SupporterRollSnapshot>? SnapshotChanged;

    /// <summary>
    /// 创建公开感谢名单服务（供 DI 容器注册为单例）。
    /// Creates the supporter roll service for singleton DI registration.
    /// </summary>
    /// <param name="log">可选的程序日志服务。 / Optional application log service.</param>
    public SupporterRollService(AppLogService? log = null)
        : this(
            endpoints: null,
            httpHandler: null,
            cacheFilePath: null,
            embeddedFallback: null,
            utcNow: null,
            autoRefreshCooldown: null,
            manualRefreshDebounce: null,
            requestTimeout: null,
            maxResponseBytes: MaxResponseBytes,
            log: log)
    {
    }

    internal SupporterRollService(
        IReadOnlyList<string>? endpoints,
        HttpMessageHandler? httpHandler,
        string? cacheFilePath,
        IReadOnlyList<string>? embeddedFallback = null,
        Func<DateTimeOffset>? utcNow = null,
        TimeSpan? autoRefreshCooldown = null,
        TimeSpan? manualRefreshDebounce = null,
        TimeSpan? requestTimeout = null,
        int maxResponseBytes = MaxResponseBytes,
        AppLogService? log = null)
    {
        _endpoints = endpoints is { Count: > 0 } ? endpoints.ToArray() : DefaultEndpoints;
        _requestTimeout = requestTimeout ?? RequestTimeout;
        _httpClient = httpHandler is not null
            ? new HttpClient(httpHandler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan }
            : new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                { Timeout = Timeout.InfiniteTimeSpan };
        _cacheFilePath = string.IsNullOrWhiteSpace(cacheFilePath)
            ? Path.Combine(SettingsPersistenceService.ResolveDefaultDataDirectory(), "cache", CacheFileName)
            : cacheFilePath;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _autoRefreshCooldown = autoRefreshCooldown ?? AutoRefreshCooldown;
        _manualRefreshDebounce = manualRefreshDebounce ?? ManualRefreshDebounce;
        _maxResponseBytes = Math.Max(2, maxResponseBytes);
        _log = log;

        if (TryReadCache(_cacheFilePath, out var cachedNames, out var syncedUtc))
        {
            _current = new SupporterRollSnapshot(
                cachedNames,
                SupporterRollSource.LocalCache,
                IsRefreshing: false,
                LastRefreshFailed: false,
                LastSyncedUtc: syncedUtc);
        }
        else
        {
            var initial = NormalizeEmbedded(embeddedFallback ?? SupporterRoll.Names);
            _current = new SupporterRollSnapshot(
                initial,
                SupporterRollSource.Embedded,
                IsRefreshing: false,
                LastRefreshFailed: false,
                LastSyncedUtc: null);
        }
    }

    /// <summary>
    /// 异步拉取最新公开感谢名单；遵守自动刷新冷却与手动刷新防抖，且所有网络/格式异常均静默回退到已有有效名单。
    /// Refreshes the public supporter roll asynchronously, respecting automatic cooldown and manual debounce while silently preserving the previous valid roll on any failure.
    /// </summary>
    /// <param name="force">为 true 时表示用户手动刷新（跳过自动冷却，保留短防抖）。 / True for a manual user refresh (bypasses auto cooldown while honoring short debounce).</param>
    /// <param name="cancellationToken">取消令牌，通常与页面生命周期绑定。 / Cancellation token, typically tied to page lifetime.</param>
    /// <returns>刷新完成或被冷却跳过后的最新快照。 / The latest snapshot after refreshing or skipping due to cooldown.</returns>
    public async Task<SupporterRollSnapshot> RefreshAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        if (_disposed)
            return Current;

        using var linked = CreateLinkedCancellation(cancellationToken);
        if (linked is null)
            return Current;

        bool entered = false;
        try
        {
            await _fetchGate.WaitAsync(linked.Token).ConfigureAwait(false);
            entered = true;

            if (_disposed)
                return Current;

            var now = _utcNow();
            if (ShouldSkipForThrottle(force, now))
                return Current;

            Publish(Current with { IsRefreshing = true });

            IReadOnlyList<string>? fetchedNames = null;
            foreach (var endpoint in _endpoints)
            {
                linked.Token.ThrowIfCancellationRequested();
                fetchedNames = await TryFetchEndpointAsync(endpoint, linked.Token).ConfigureAwait(false);
                if (fetchedNames is not null)
                    break;
            }

            var completedAt = _utcNow();
            if (fetchedNames is not null)
            {
                TryWriteCache(_cacheFilePath, fetchedNames, completedAt);
                RecordThrottle(force, completedAt);
                return Publish(new SupporterRollSnapshot(
                    fetchedNames,
                    SupporterRollSource.Live,
                    IsRefreshing: false,
                    LastRefreshFailed: false,
                    LastSyncedUtc: completedAt));
            }

            RecordThrottle(force, completedAt);
            return Publish(Current with { IsRefreshing = false, LastRefreshFailed = true });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && !_disposed)
        {
            if (entered)
                Publish(Current with { IsRefreshing = false });
            throw;
        }
        catch (OperationCanceledException)
        {
            if (entered && !_disposed)
                Publish(Current with { IsRefreshing = false });
            return Current;
        }
        catch (ObjectDisposedException)
        {
            return Current;
        }
        finally
        {
            if (entered)
            {
                try
                {
                    if (!_disposed && Current.IsRefreshing)
                        Publish(Current with { IsRefreshing = false, LastRefreshFailed = true });
                }
                finally
                {
                    try { _fetchGate.Release(); }
                    catch (ObjectDisposedException) { }
                }
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        try { _disposeCts.Cancel(); }
        catch (ObjectDisposedException) { }

        _httpClient.Dispose();
        _disposeCts.Dispose();
        _fetchGate.Dispose();
    }

    private CancellationTokenSource? CreateLinkedCancellation(CancellationToken callerToken)
    {
        try
        {
            return CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token, callerToken);
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    private bool ShouldSkipForThrottle(bool force, DateTimeOffset now)
    {
        lock (_stateLock)
        {
            if (force)
            {
                if (_lastManualCheckedUtc is { } lastManual)
                {
                    var elapsed = now - lastManual;
                    if (elapsed >= TimeSpan.Zero && elapsed < _manualRefreshDebounce)
                        return true;
                }
                return false;
            }

            if (_lastAutoCheckedUtc is { } lastAuto)
            {
                var elapsed = now - lastAuto;
                if (elapsed >= TimeSpan.Zero && elapsed < _autoRefreshCooldown)
                    return true;
            }

            return false;
        }
    }

    private void RecordThrottle(bool force, DateTimeOffset timestamp)
    {
        lock (_stateLock)
        {
            _lastAutoCheckedUtc = timestamp;
            if (force)
                _lastManualCheckedUtc = timestamp;
        }
    }

    private async Task<IReadOnlyList<string>?> TryFetchEndpointAsync(string endpoint, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
            !string.IsNullOrEmpty(uri.Query))
        {
            return null;
        }

        using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestCts.CancelAfter(_requestTimeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("Melos-Supporters");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };

            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestCts.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                Debug.WriteLine($"[Supporters] Endpoint {endpoint} returned {(int)response.StatusCode}");
                return null;
            }

            if (response.Content.Headers.ContentLength is { } declaredLength && declaredLength > _maxResponseBytes)
            {
                Debug.WriteLine($"[Supporters] Endpoint {endpoint} rejected: content length {declaredLength} exceeds cap {_maxResponseBytes}");
                return null;
            }

            var json = await ReadBoundedUtf8Async(response.Content, _maxResponseBytes, requestCts.Token).ConfigureAwait(false);
            if (json is null)
            {
                Debug.WriteLine($"[Supporters] Endpoint {endpoint} rejected: response body exceeded {_maxResponseBytes} bytes");
                return null;
            }

            if (!SupporterRoll.TryParseRemote(json, out var names, MaxEntries))
            {
                Debug.WriteLine($"[Supporters] Endpoint {endpoint} returned invalid supporter roll JSON");
                return null;
            }

            return names;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or OperationCanceledException or IOException)
        {
            Debug.WriteLine($"[Supporters] Endpoint {endpoint} failed: {exception.Message}");
            _log?.Warn("Supporters", $"公开感谢名单拉取失败 / supporter roll fetch failed ({endpoint}): {exception.Message}");
            return null;
        }
    }

    private static async Task<string?> ReadBoundedUtf8Async(
        HttpContent content,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var bufferStream = new MemoryStream();
        var chunk = new byte[Math.Min(8192, maxBytes)];
        int totalRead = 0;

        while (true)
        {
            int read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;

            totalRead += read;
            if (totalRead > maxBytes)
                return null;

            bufferStream.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(bufferStream.GetBuffer(), 0, (int)bufferStream.Length).TrimStart('\uFEFF');
    }

    private static bool TryReadCache(string filePath, out IReadOnlyList<string> names, out DateTimeOffset? syncedUtc)
    {
        names = [];
        syncedUtc = null;
        try
        {
            if (!File.Exists(filePath))
                return false;

            var info = new FileInfo(filePath);
            if (info.Length <= 0 || info.Length > MaxResponseBytes * 2L)
                return false;

            var json = File.ReadAllText(filePath, Encoding.UTF8);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("schemaVersion", out var versionProp) ||
                versionProp.ValueKind != JsonValueKind.Number ||
                !versionProp.TryGetInt32(out var version) ||
                version != CacheSchemaVersion ||
                !root.TryGetProperty("names", out var namesProp) ||
                namesProp.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            if (root.TryGetProperty("syncedUtc", out var syncedProp) &&
                syncedProp.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(syncedProp.GetString(), out var parsedTime))
            {
                syncedUtc = parsedTime;
            }

            if (!SupporterRoll.TryParseRemote(namesProp.GetRawText(), out names, MaxEntries))
                return false;

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            Debug.WriteLine($"[Supporters] Cache unreadable: {exception.Message}");
            return false;
        }
    }

    private static void TryWriteCache(string filePath, IReadOnlyList<string> names, DateTimeOffset syncedUtc)
    {
        string? tempPath = null;
        try
        {
            var directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            var payload = new
            {
                schemaVersion = CacheSchemaVersion,
                syncedUtc = syncedUtc.ToString("O"),
                names,
            };

            tempPath = $"{filePath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(payload), Encoding.UTF8);
            File.Move(tempPath, filePath, overwrite: true);
            tempPath = null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"[Supporters] Cache write failed: {exception.Message}");
        }
        finally
        {
            if (tempPath is not null)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); }
                catch { }
            }
        }
    }

    private static IReadOnlyList<string> NormalizeEmbedded(IReadOnlyList<string> source)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>(source.Count);
        foreach (var raw in source)
        {
            if (list.Count >= MaxEntries)
                break;

            var normalized = SupporterRoll.Normalize(raw);
            if (normalized is not null && seen.Add(normalized))
                list.Add(normalized);
        }

        list.Sort(StringComparer.Ordinal);
        return list.ToArray();
    }

    private SupporterRollSnapshot Publish(SupporterRollSnapshot snapshot)
    {
        lock (_stateLock)
            _current = snapshot;

        SnapshotChanged?.Invoke(snapshot);
        return snapshot;
    }
}
