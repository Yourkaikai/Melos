using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.IO;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>
/// 歌词子系统共享的受管 <see cref="HttpClient"/> 池，统一收敛连接复用、DNS 轮换、超时与安全策略。
/// Managed shared <see cref="HttpClient"/> instances for the lyrics subsystem, centralizing connection pooling,
/// DNS rotation, timeouts, and security boundaries.
/// </summary>
internal static class LyricsHttpClients
{
    private static readonly TimeSpan PooledConnectionLifetime = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(10);

    private const string CatalogUserAgent = "AFMediaBar/1.0";
    private const string SharePageUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36";

    /// <summary>
    /// 用于官方目录接口（如 QQ 音乐桌面目录检索）的共享客户端：禁 Cookie、禁自动重定向、受控连接池。
    /// Shared client for catalog API lookups (such as QQ Music desktop catalog): cookies disabled, auto-redirect disabled, pooled connections bounded.
    /// </summary>
    internal static HttpClient Catalog { get; } = CreateClient(CatalogUserAgent);

    /// <summary>
    /// 用于用户显式粘贴的分享页/短链解析（汽水、酷我、酷狗）的共享客户端：强禁自动重定向与 Cookie，由调用方按白名单逐跳校验。
    /// Shared client for explicit user-supplied share links (Soda, Kuwo, Kugou): auto-redirect and cookies strictly disabled so callers validate every redirect hop against host allowlists.
    /// </summary>
    internal static HttpClient SharePage { get; } = CreateClient(SharePageUserAgent);

    // A transient share-page failure must reach the retry action, not the empty-match result.
    internal static bool IsSuccessfulShareResponse(HttpResponseMessage response)
    {
        if (response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests ||
            (int)response.StatusCode >= 500)
            response.EnsureSuccessStatusCode();
        return response.IsSuccessStatusCode;
    }

    // Race address families for the handler's selected endpoint (including a system proxy).
    // HTTP, TLS, proxy authentication and certificate validation remain owned by the handler.
    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var endpoint = context.DnsEndPoint;
        var addresses = await Dns.GetHostAddressesAsync(endpoint.Host, token).ConfigureAwait(false);
        var families = addresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork ||
            a.AddressFamily == AddressFamily.InterNetworkV6 && Socket.OSSupportsIPv6)
            .GroupBy(a => a.AddressFamily).Select(g => g.ToArray()).ToArray();
        if (families.Length == 0) throw new SocketException((int)SocketError.HostNotFound);

        using var pending = CancellationTokenSource.CreateLinkedTokenSource(token);
        var first = OpenAsync(families[0]);
        if (families.Length == 1) return await first.ConfigureAwait(false);
        var delay = Task.Delay(250, pending.Token);
        if (await Task.WhenAny(first, delay).ConfigureAwait(false) == first && first.IsCompletedSuccessfully)
        {
            pending.Cancel();
            return await first.ConfigureAwait(false);
        }

        var second = OpenAsync(families[1]);
        var completed = await Task.WhenAny(first, second).ConfigureAwait(false);
        var other = completed == first ? second : first;
        if (!completed.IsCompletedSuccessfully)
        {
            _ = completed.Exception;
            return await other.ConfigureAwait(false);
        }
        pending.Cancel();
        _ = other.ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully) t.Result.Dispose();
            else _ = t.Exception;
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return await completed.ConfigureAwait(false);

        async Task<Stream> OpenAsync(IPAddress[] ips)
        {
            var socket = new Socket(ips[0].AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(ips, endpoint.Port, pending.Token).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        }
    }

    private static HttpClient CreateClient(string userAgent)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = PooledConnectionLifetime,
            PooledConnectionIdleTimeout = PooledConnectionIdleTimeout,
            MaxConnectionsPerServer = 8,
            ConnectTimeout = ConnectTimeout,
            ConnectCallback = ConnectAsync
        };

        var client = new HttpClient(handler, disposeHandler: true)
        {
            MaxResponseContentBufferSize = 4 * 1024 * 1024,
            Timeout = DefaultRequestTimeout
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        return client;
    }
}
