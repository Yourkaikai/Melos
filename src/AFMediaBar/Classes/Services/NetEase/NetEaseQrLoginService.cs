using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.QQMusic;

namespace AFMediaBar.Classes.Services.NetEaseMusic;

/// <summary>
/// 网易云音乐扫码会话，持有二维码图像字节、unikey 与独立 HTTP 会话。
/// Active NetEase QR login session holding rendered QR BMP bytes, unikey, and HTTP client/cookies.
/// </summary>
public sealed class NetEaseQrSession : IDisposable
{
    public byte[] QrBytes { get; }
    public string Unikey { get; }
    public string QrUrl { get; }
    public HttpClient Client { get; }
    public HttpClientHandler Handler { get; }

    public NetEaseQrSession(
        byte[] qrBytes,
        string unikey,
        string qrUrl,
        HttpClient client,
        HttpClientHandler handler)
    {
        QrBytes = qrBytes;
        Unikey = unikey;
        QrUrl = qrUrl;
        Client = client;
        Handler = handler;
    }

    public void Dispose()
    {
        Client.Dispose();
        Handler.Dispose();
    }
}

/// <summary>
/// 网易云音乐官方二维码扫码登录服务（兼容网易云 App 内的手机号 / 微信 / QQ / 微博 / Apple ID 等全部登录方式）。
/// 通过 EAPI 获取 unikey，本地离线生成标准二维码，轮询 client/login 并在扫码确认后查询账户 UID 与「我喜欢的音乐」歌单 ID。
/// Official NetEase Cloud Music QR-code sign-in service (works for every account type signed into the NetEase mobile app:
/// phone, WeChat, QQ, Weibo, or Apple ID). Fetches a unikey via EAPI, renders the QR code offline, polls client/login,
/// and resolves the user's UID, nickname, and favorite playlist ID on confirmation.
/// </summary>
public sealed class NetEaseQrLoginService
{
    internal const string UnikeyUrl = "https://interface.music.163.com/eapi/login/qrcode/unikey";
    internal const string UnikeyApiPath = "/api/login/qrcode/unikey";
    internal const string PollUrl = "https://interface.music.163.com/api/login/qrcode/client/login";
    internal const string AccountUrl = "https://interface.music.163.com/eapi/nuser/account/get";
    internal const string AccountApiPath = "/api/nuser/account/get";
    internal const string UserPlaylistUrl = "https://interface.music.163.com/eapi/user/playlist";
    internal const string UserPlaylistApiPath = "/api/user/playlist";

    /// <summary>构造手机网易云 App 可直接识别的登录二维码内容链接。/ Builds the login URL encoded in the NetEase QR code.</summary>
    public static string BuildQrUrl(string unikey) =>
        $"https://music.163.com/login?codekey={Uri.EscapeDataString(unikey)}";

    /// <summary>创建网易云扫码会话并离线渲染二维码图像。/ Creates a new NetEase QR session and renders the QR image offline.</summary>
    public async Task<NetEaseQrSession> CreateSessionAsync(CancellationToken cancellationToken = default)
    {
        var handler = new HttpClientHandler
        {
            UseCookies = true,
            AllowAutoRedirect = false
        };
        var client = new HttpClient(handler)
        {
            MaxResponseContentBufferSize = 2 * 1024 * 1024,
            Timeout = TimeSpan.FromSeconds(12)
        };

        try
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd(NetEaseEapiCrypto.BrowserUserAgent);
            var payload = JsonSerializer.Serialize(new
            {
                type = 1,
                header = NetEaseEapiCrypto.BuildHeaderJson()
            });
            var encrypted = NetEaseEapiCrypto.EncryptParams(UnikeyApiPath, payload);

            using var req = new HttpRequestMessage(HttpMethod.Post, UnikeyUrl);
            req.Headers.Referrer = new Uri("https://music.163.com/");
            req.Headers.TryAddWithoutValidation("Cookie", NetEaseEapiCrypto.BuildPcCookieHeader(null));
            req.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["params"] = encrypted });

            using var resp = await client.SendAsync(req, cancellationToken).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var unikey = ParseUnikey(body);
            if (string.IsNullOrEmpty(unikey))
            {
                throw new InvalidOperationException("NetEase QR unikey response was empty or unsuccessful.");
            }

            var qrUrl = BuildQrUrl(unikey);
            var qrBytes = CompactQrCodeEncoder.EncodeBmp(qrUrl, pixelsPerModule: 6, quietZoneModules: 4);
            AppLogService.Current?.Info("NetEaseQr", $"已获取网易云登录二维码: bytes={qrBytes.Length}");
            return new NetEaseQrSession(qrBytes, unikey, qrUrl, client, handler);
        }
        catch
        {
            client.Dispose();
            handler.Dispose();
            throw;
        }
    }

    /// <summary>轮询网易云二维码扫码状态。/ Polls the current NetEase QR scan status.</summary>
    public async Task<QQMusicQrPollResult> PollStatusAsync(NetEaseQrSession session, CancellationToken cancellationToken = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, PollUrl);
        req.Headers.Referrer = new Uri("https://music.163.com/");
        req.Headers.TryAddWithoutValidation("Cookie", NetEaseEapiCrypto.BuildPcCookieHeader(null));
        req.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["key"] = session.Unikey,
            ["type"] = "1"
        });

        using var resp = await session.Client.SendAsync(req, cancellationToken).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return await ParsePollResponseAsync(body, resp, session, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<QQMusicQrPollResult> ParsePollResponseAsync(
        string body,
        HttpResponseMessage? response,
        NetEaseQrSession session,
        CancellationToken cancellationToken)
    {
        var parsed = ParsePollJson(body);
        if (parsed is null)
        {
            return new QQMusicQrPollResult(QQMusicQrPhase.Error, "未能识别网易云登录应答");
        }

        switch (parsed.Value.Code)
        {
            case 801:
                return new QQMusicQrPollResult(QQMusicQrPhase.WaitingForScan, parsed.Value.Message);
            case 802:
                return new QQMusicQrPollResult(QQMusicQrPhase.Scanned, parsed.Value.Message, NickName: parsed.Value.NickName);
            case 800:
                return new QQMusicQrPollResult(QQMusicQrPhase.Expired, parsed.Value.Message);
            case 803:
                var (musicU, csrf) = ExtractSessionTokens(session.Handler.CookieContainer, response);
                if (string.IsNullOrEmpty(musicU))
                {
                    AppLogService.Current?.Info("NetEaseQr", "扫码成功但未收到 MUSIC_U 票据");
                    return new QQMusicQrPollResult(QQMusicQrPhase.Error, "未能取得网易云登录票据，请刷新二维码重试");
                }

                var (uid, nickName) = await TryFetchAccountProfileAsync(session.Client, musicU, csrf, cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(nickName))
                {
                    nickName = parsed.Value.NickName;
                }

                var starPid = !string.IsNullOrEmpty(uid)
                    ? await TryFetchStarPlaylistIdAsync(session.Client, musicU, csrf, uid, cancellationToken).ConfigureAwait(false)
                    : string.Empty;

                var cookieString = NetEaseCookiePolicy.BuildCookieString(musicU, csrf, uid, nickName, starPid);
                AppLogService.Current?.Info("NetEaseQr", $"网易云扫码登录成功: hasStarPid={!string.IsNullOrEmpty(starPid)}");
                return new QQMusicQrPollResult(QQMusicQrPhase.Success, parsed.Value.Message, cookieString, uid, nickName);
            default:
                return new QQMusicQrPollResult(QQMusicQrPhase.Error, string.IsNullOrWhiteSpace(parsed.Value.Message)
                    ? $"网易云登录状态异常 ({parsed.Value.Code})"
                    : parsed.Value.Message);
        }
    }

    internal static string ParseUnikey(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return string.Empty;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (MusicJsonNumber.ReadInt(root, "code") != 200)
            {
                return string.Empty;
            }
            return root.TryGetProperty("unikey", out var keyEl) && keyEl.ValueKind == JsonValueKind.String
                ? keyEl.GetString() ?? string.Empty
                : string.Empty;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return string.Empty;
        }
    }

    internal static (int Code, string Message, string NickName)? ParsePollJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (MusicJsonNumber.ReadInt(root, "code") is not int code)
            {
                return null;
            }
            var message = root.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.String
                ? msgEl.GetString() ?? string.Empty
                : string.Empty;
            var nick = root.TryGetProperty("nickname", out var nickEl) && nickEl.ValueKind == JsonValueKind.String
                ? nickEl.GetString() ?? string.Empty
                : string.Empty;
            return (code, message, nick);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static (string MusicU, string Csrf) ExtractSessionTokens(CookieContainer container, HttpResponseMessage? response)
    {
        var musicU = string.Empty;
        var csrf = string.Empty;

        foreach (var uri in new[] { new Uri("https://interface.music.163.com"), new Uri("https://music.163.com") })
        {
            var cookies = container.GetCookies(uri);
            if (string.IsNullOrEmpty(musicU)) musicU = cookies["MUSIC_U"]?.Value ?? string.Empty;
            if (string.IsNullOrEmpty(csrf)) csrf = cookies["__csrf"]?.Value ?? string.Empty;
        }

        if (response is not null && response.Headers.TryGetValues("Set-Cookie", out var setCookies))
        {
            foreach (var raw in setCookies)
            {
                var firstPair = raw.Split(';', 2)[0];
                var eq = firstPair.IndexOf('=');
                if (eq <= 0) continue;
                var key = firstPair[..eq].Trim();
                var val = firstPair[(eq + 1)..].Trim();
                if (string.IsNullOrEmpty(val)) continue;
                if (string.IsNullOrEmpty(musicU) && key.Equals("MUSIC_U", StringComparison.OrdinalIgnoreCase))
                {
                    musicU = val;
                }
                else if (string.IsNullOrEmpty(csrf) && key.Equals("__csrf", StringComparison.OrdinalIgnoreCase))
                {
                    csrf = val;
                }
            }
        }

        return (musicU, csrf);
    }

    internal static (string Uid, string NickName) ParseAccountProfile(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return (string.Empty, string.Empty);
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (MusicJsonNumber.ReadInt(root, "code") != 200)
            {
                return (string.Empty, string.Empty);
            }

            var uid = string.Empty;
            var nick = string.Empty;
            if (root.TryGetProperty("account", out var account) && account.ValueKind == JsonValueKind.Object &&
                MusicJsonNumber.ReadLong(account, "id") is > 0 and var idVal)
            {
                uid = idVal.ToString(CultureInfo.InvariantCulture);
            }
            if (root.TryGetProperty("profile", out var profile) && profile.ValueKind == JsonValueKind.Object)
            {
                if (string.IsNullOrEmpty(uid) && MusicJsonNumber.ReadLong(profile, "userId") is > 0 and var pUid)
                {
                    uid = pUid.ToString(CultureInfo.InvariantCulture);
                }
                if (profile.TryGetProperty("nickname", out var nickEl) && nickEl.ValueKind == JsonValueKind.String)
                {
                    nick = nickEl.GetString() ?? string.Empty;
                }
            }

            return (uid, nick);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return (string.Empty, string.Empty);
        }
    }

    internal static string ParseStarPlaylistId(string? json, string expectedUid)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return string.Empty;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                (root.TryGetProperty("code", out _) && MusicJsonNumber.ReadInt(root, "code") != 200) ||
                !root.TryGetProperty("playlist", out var playlists) || playlists.ValueKind != JsonValueKind.Array)
            {
                return string.Empty;
            }

            foreach (var item in playlists.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                if (MusicJsonNumber.ReadInt(item, "specialType") != 5) continue;
                if (!string.IsNullOrEmpty(expectedUid) &&
                    MusicJsonNumber.ReadLong(item, "userId")?.ToString(CultureInfo.InvariantCulture) != expectedUid)
                    continue;
                if (MusicJsonNumber.ReadLong(item, "id") is > 0 and var pid)
                {
                    return pid.ToString(CultureInfo.InvariantCulture);
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
        }

        return string.Empty;
    }

    private static async Task<(string Uid, string NickName)> TryFetchAccountProfileAsync(
        HttpClient client,
        string musicU,
        string csrf,
        CancellationToken cancellationToken)
    {
        try
        {
            var payload = JsonSerializer.Serialize(new { header = NetEaseEapiCrypto.BuildHeaderJson() });
            var encrypted = NetEaseEapiCrypto.EncryptParams(AccountApiPath, payload);
            using var req = new HttpRequestMessage(HttpMethod.Post, AccountUrl);
            req.Headers.Referrer = new Uri("https://music.163.com/");
            req.Headers.TryAddWithoutValidation("Cookie", NetEaseEapiCrypto.BuildPcCookieHeader(musicU, csrf));
            req.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["params"] = encrypted });
            using var resp = await client.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return (string.Empty, string.Empty);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ParseAccountProfile(body);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return (string.Empty, string.Empty);
        }
    }

    internal static async Task<string> TryFetchStarPlaylistIdAsync(
        HttpClient client,
        string musicU,
        string csrf,
        string uid,
        CancellationToken cancellationToken)
    {
        try
        {
            var payload = JsonSerializer.Serialize(new
            {
                uid,
                limit = 5,
                offset = 0,
                includeVideo = false,
                header = NetEaseEapiCrypto.BuildHeaderJson()
            });
            var encrypted = NetEaseEapiCrypto.EncryptParams(UserPlaylistApiPath, payload);
            using var req = new HttpRequestMessage(HttpMethod.Post, UserPlaylistUrl);
            req.Headers.Referrer = new Uri("https://music.163.com/");
            req.Headers.TryAddWithoutValidation("Cookie", NetEaseEapiCrypto.BuildPcCookieHeader(musicU, csrf));
            req.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["params"] = encrypted });
            using var resp = await client.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return string.Empty;
            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ParseStarPlaylistId(body, uid);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return string.Empty;
        }
    }
}
