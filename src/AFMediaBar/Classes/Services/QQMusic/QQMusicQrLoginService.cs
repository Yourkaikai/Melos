using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Classes.Services.QQMusic;

/// <summary>
/// QQ 音乐二维码登录方式：支持手机 QQ 扫码与微信扫码。
/// QR-code login method for QQ Music: supports mobile QQ scan and WeChat scan.
/// </summary>
public enum QQMusicQrLoginMethod
{
    QQ = 0,
    WeChat = 1
}

/// <summary>
/// QQ 音乐二维码登录状态。
/// QR-code login phase for QQ Music.
/// </summary>
public enum QQMusicQrPhase
{
    Loading = 0,
    WaitingForScan = 1,
    Scanned = 2,
    Expired = 3,
    Success = 4,
    Error = 5
}

/// <summary>
/// 轮询状态结果。
/// Result of one QQ Music QR-code login poll.
/// </summary>
public sealed record QQMusicQrPollResult(
    QQMusicQrPhase Phase,
    string Message,
    string RawCookie = "",
    string Uin = "",
    string NickName = "");

/// <summary>
/// 二维码会话，持有用于本次轮询的 HTTP 客户端与 Cookie 容器。
/// Active QR login session holding the HTTP client, cookie container, and handshake tokens.
/// </summary>
public sealed class QQMusicQrSession : IDisposable
{
    public QQMusicQrLoginMethod Method { get; }
    public byte[] QrBytes { get; }
    public string QrSig { get; }
    public int PtqrToken { get; }
    public string LoginSig { get; }
    public string WeChatUuid { get; }
    internal string WeChatLastCode { get; set; } = string.Empty;
    public HttpClient Client { get; }
    public HttpClientHandler Handler { get; }

    public QQMusicQrSession(
        byte[] qrBytes,
        string qrSig,
        int ptqrToken,
        HttpClient client,
        HttpClientHandler handler,
        string loginSig = "",
        QQMusicQrLoginMethod method = QQMusicQrLoginMethod.QQ,
        string weChatUuid = "")
    {
        Method = method;
        QrBytes = qrBytes;
        QrSig = qrSig;
        PtqrToken = ptqrToken;
        LoginSig = loginSig ?? string.Empty;
        WeChatUuid = weChatUuid ?? string.Empty;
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
/// QQ 音乐快捷扫码登录协调服务。
/// 通过 QQ 互联官方登录链路（xlogin → ptqrshow → ptqrlogin → check_sig → graph.qq.com/oauth2.0/authorize →
/// u.y.qq.com QQConnectLogin.LoginServer/QQLogin）完成扫码授权并换取 QQ 音乐登录凭据。
/// Coordinates QQ Music QR-code sign-in through the official QQ Connect flow (xlogin → ptqrshow → ptqrlogin →
/// check_sig → graph.qq.com/oauth2.0/authorize → u.y.qq.com QQConnectLogin.LoginServer/QQLogin) to obtain
/// QQ Music session credentials.
/// </summary>
public sealed class QQMusicQrLoginService
{
    private const string BrowserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36";

    /// <summary>QQ 音乐网页版（y.qq.com）现行官方 QQ 互联应用 ID（pt_3rd_aid / client_id）。</summary>
    internal const string QQMusicAppId = "100497308";
    internal const string PtloginAppId = "716027609";
    internal const string PtloginDaid = "383";
    internal const string PtloginJsVer = "26111016";
    internal const string LoginJumpUrl = "https://graph.qq.com/oauth2.0/login_jump";
    internal const string OAuthRedirectUri = "https://y.qq.com/portal/wx_redirect.html?login_type=1&surl=https%3A%2F%2Fy.qq.com%2F";
    internal const string OAuthScope = "get_user_info,get_app_friends";
    internal const string OAuthOpenApi = "1010_1030";
    internal const string OAuthAuthorizeUrl = "https://graph.qq.com/oauth2.0/authorize";
    internal const string QQMusicLoginUrl = "https://u.y.qq.com/cgi-bin/musicu.fcg";
    internal const string QQMusicLoginFallbackUrl = "https://szu.y.qq.com/cgi-bin/musicu.fcg";

    /// <summary>QQ 音乐网页版（y.qq.com）现行官方微信开放平台应用 ID。</summary>
    internal const string WeChatAppId = "wx48db31d50e334801";
    internal const string WeChatRedirectUri = "https://y.qq.com/portal/wx_redirect.html?login_type=2&surl=https%3A%2F%2Fy.qq.com%2F";
    internal const string WeChatPopupCssUrl = "https://y.qq.com/mediastyle/music_v17/src/css/popup_wechat.css";

    internal static readonly string XloginUrl =
        $"https://xui.ptlogin2.qq.com/cgi-bin/xlogin?appid={PtloginAppId}&daid={PtloginDaid}&style=33&login_text=%E7%99%BB%E5%BD%95&hide_title_bar=1&hide_border=1&target=self&s_url={Uri.EscapeDataString(LoginJumpUrl)}&pt_3rd_aid={QQMusicAppId}";

    private static readonly Regex RedirectCodeFallbackRegex = new(
        @"(?:^|[""'\s])(?<callback>https://y\.qq\.com/portal/wx_redirect\.html\?[^""'\s<>\\]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex WeChatUuidRegex = new(
        @"/connect/qrcode/([A-Za-z0-9_-]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex WeChatErrCodeRegex = new(
        @"wx_errcode\s*=\s*(\d+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex WeChatCodeRegex = new(
        @"wx_code\s*=\s*['""]([^'""]*)['""]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>构造微信开放平台扫码页面地址。/ Builds the WeChat Open Platform QR connect URL.</summary>
    internal static string BuildWeChatQrConnectUrl() =>
        $"https://open.weixin.qq.com/connect/qrconnect?appid={WeChatAppId}&redirect_uri={Uri.EscapeDataString(WeChatRedirectUri)}&response_type=code&scope=snsapi_login&state=STATE&href={Uri.EscapeDataString(WeChatPopupCssUrl)}#wechat_redirect";

    /// <summary>构造微信二维码图片地址。/ Builds the WeChat QR-code image URL.</summary>
    internal static string BuildWeChatQrImageUrl(string uuid) =>
        $"https://open.weixin.qq.com/connect/qrcode/{Uri.EscapeDataString(uuid)}";

    /// <summary>构造微信扫码长轮询地址。/ Builds the WeChat QR long-poll status URL.</summary>
    internal static string BuildWeChatPollUrl(string uuid, long timestampMs, string? lastCode = null) =>
        string.IsNullOrEmpty(lastCode)
            ? $"https://lp.open.weixin.qq.com/connect/l/qrconnect?uuid={Uri.EscapeDataString(uuid)}&_={timestampMs.ToString(CultureInfo.InvariantCulture)}"
            : $"https://lp.open.weixin.qq.com/connect/l/qrconnect?uuid={Uri.EscapeDataString(uuid)}&last={Uri.EscapeDataString(lastCode)}&_={timestampMs.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>从微信扫码页 HTML 提取二维码 UUID。/ Extracts the QR UUID from the WeChat qrconnect HTML page.</summary>
    internal static string ExtractWeChatUuid(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return string.Empty;
        }

        var match = WeChatUuidRegex.Match(html);
        return match.Success ? match.Groups[1].Value : string.Empty;
    }

    /// <summary>解析微信长轮询脚本应答（window.wx_errcode / window.wx_code）。/ Parses the WeChat long-poll JS callback.</summary>
    internal static (int ErrCode, string Code)? ParseWeChatPollCallback(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var errMatch = WeChatErrCodeRegex.Match(text);
        if (!errMatch.Success || !int.TryParse(errMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var errCode))
        {
            return null;
        }

        var codeMatch = WeChatCodeRegex.Match(text);
        return (errCode, codeMatch.Success ? codeMatch.Groups[1].Value : string.Empty);
    }

    /// <summary>构造 ptqrshow 二维码请求地址。/ Builds the ptqrshow QR-code image request URL.</summary>
    internal static string BuildPtqrShowUrl(double randomToken) =>
        $"https://ssl.ptlogin2.qq.com/ptqrshow?appid={PtloginAppId}&e=2&l=M&s=3&d=72&v=4&t={randomToken.ToString(CultureInfo.InvariantCulture)}&daid={PtloginDaid}&pt_3rd_aid={QQMusicAppId}&u1={Uri.EscapeDataString(LoginJumpUrl)}";

    /// <summary>构造 ptqrlogin 状态轮询地址。/ Builds the ptqrlogin status polling URL.</summary>
    internal static string BuildPtqrLoginUrl(int ptqrToken, long timestampMs, string? loginSig = null) =>
        $"https://ssl.ptlogin2.qq.com/ptqrlogin?u1={Uri.EscapeDataString(LoginJumpUrl)}&ptqrtoken={ptqrToken.ToString(CultureInfo.InvariantCulture)}&ptredirect=0&h=1&t=1&g=1&from_ui=1&ptlang=2052&action=0-0-{timestampMs.ToString(CultureInfo.InvariantCulture)}&js_ver={PtloginJsVer}&js_type=1&login_sig={Uri.EscapeDataString(loginSig ?? string.Empty)}&pt_uistyle=40&aid={PtloginAppId}&daid={PtloginDaid}&pt_3rd_aid={QQMusicAppId}&has_onekey=1";

    internal static string BuildOAuthShowReferer() =>
        $"https://graph.qq.com/oauth2.0/show?which=Login&display=pc&response_type=code&client_id={QQMusicAppId}&redirect_uri={Uri.EscapeDataString(OAuthRedirectUri)}&scope={Uri.EscapeDataString(OAuthScope)}&state=state";

    /// <summary>
    /// 创建新二维码会话（默认 QQ 扫码）。
    /// Creates a new QR session (QQ scan by default).
    /// </summary>
    public Task<QQMusicQrSession> CreateSessionAsync(CancellationToken cancellationToken = default) =>
        CreateSessionAsync(QQMusicQrLoginMethod.QQ, cancellationToken);

    /// <summary>
    /// 按指定方式（QQ 扫码或微信扫码）创建新二维码会话。
    /// Creates a new QR session for either mobile QQ scan or WeChat scan.
    /// </summary>
    public Task<QQMusicQrSession> CreateSessionAsync(QQMusicQrLoginMethod method, CancellationToken cancellationToken = default) =>
        method == QQMusicQrLoginMethod.WeChat
            ? CreateWeChatSessionAsync(cancellationToken)
            : CreateQQSessionAsync(cancellationToken);

    private async Task<QQMusicQrSession> CreateQQSessionAsync(CancellationToken cancellationToken)
    {
        var handler = new HttpClientHandler
        {
            UseCookies = true,
            AllowAutoRedirect = false
        };
        var client = new HttpClient(handler)
        {
            MaxResponseContentBufferSize = 2 * 1024 * 1024,
            Timeout = TimeSpan.FromSeconds(10)
        };
        try
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd(BrowserUserAgent);
            client.DefaultRequestHeaders.Referrer = new Uri("https://xui.ptlogin2.qq.com/");

            var loginSig = await TryFetchLoginSigAsync(client, handler.CookieContainer, cancellationToken).ConfigureAwait(false);

            var showUrl = BuildPtqrShowUrl(Random.Shared.NextDouble());
            using var resp = await client.GetAsync(showUrl, cancellationToken).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            var bytes = await resp.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var cookies = handler.CookieContainer.GetCookies(new Uri("https://ssl.ptlogin2.qq.com"));
            var qrsig = cookies["qrsig"]?.Value ?? string.Empty;
            var token = ComputePtqrToken(qrsig);

            AppLogService.Current?.Info(
                "QQMusicQr",
                $"已获取登录二维码: bytes={bytes.Length}, hasQrsig={!string.IsNullOrEmpty(qrsig)}, hasLoginSig={!string.IsNullOrEmpty(loginSig)}");

            return new QQMusicQrSession(bytes, qrsig, token, client, handler, loginSig, QQMusicQrLoginMethod.QQ);
        }
        catch
        {
            client.Dispose();
            handler.Dispose();
            throw;
        }
    }

    private async Task<QQMusicQrSession> CreateWeChatSessionAsync(CancellationToken cancellationToken)
    {
        var handler = new HttpClientHandler
        {
            UseCookies = true,
            AllowAutoRedirect = false
        };
        // 微信 lp.open.weixin.qq.com 为 25 秒长轮询，客户端超时需大于长轮询周期。
        // WeChat's lp.open.weixin.qq.com holds each long-poll for ~25s; keep HttpClient timeout comfortably above it.
        var client = new HttpClient(handler)
        {
            MaxResponseContentBufferSize = 2 * 1024 * 1024,
            Timeout = TimeSpan.FromSeconds(35)
        };
        try
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd(BrowserUserAgent);
            var connectUrl = BuildWeChatQrConnectUrl();
            using var pageReq = new HttpRequestMessage(HttpMethod.Get, connectUrl);
            pageReq.Headers.Referrer = new Uri("https://y.qq.com/");
            using var pageResp = await client.SendAsync(pageReq, cancellationToken).ConfigureAwait(false);
            pageResp.EnsureSuccessStatusCode();

            var html = await pageResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var uuid = ExtractWeChatUuid(html);
            if (string.IsNullOrEmpty(uuid))
            {
                throw new InvalidOperationException("WeChat QR UUID not found in qrconnect response.");
            }

            using var qrReq = new HttpRequestMessage(HttpMethod.Get, BuildWeChatQrImageUrl(uuid));
            qrReq.Headers.Referrer = new Uri(connectUrl);
            using var qrResp = await client.SendAsync(qrReq, cancellationToken).ConfigureAwait(false);
            qrResp.EnsureSuccessStatusCode();
            var bytes = await qrResp.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);

            AppLogService.Current?.Info("QQMusicQr", $"已获取微信登录二维码: bytes={bytes.Length}");
            return new QQMusicQrSession(bytes, string.Empty, 0, client, handler, string.Empty, QQMusicQrLoginMethod.WeChat, uuid);
        }
        catch
        {
            client.Dispose();
            handler.Dispose();
            throw;
        }
    }

    private static async Task<string> TryFetchLoginSigAsync(
        HttpClient client,
        CookieContainer container,
        CancellationToken cancellationToken)
    {
        try
        {
            using var xloginReq = new HttpRequestMessage(HttpMethod.Get, XloginUrl);
            xloginReq.Headers.Referrer = new Uri(BuildOAuthShowReferer());
            using var xloginResp = await client.SendAsync(xloginReq, cancellationToken).ConfigureAwait(false);
            var sig = container.GetCookies(new Uri("https://xui.ptlogin2.qq.com"))["pt_login_sig"]?.Value
                ?? container.GetCookies(new Uri("https://ptlogin2.qq.com"))["pt_login_sig"]?.Value
                ?? string.Empty;
            return sig;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("QQMusicQr", $"xlogin 握手跳过（继续拉取二维码）: {ex.GetType().Name}");
            return string.Empty;
        }
    }

    /// <summary>
    /// 标准 hash33 算法将 qrsig 转为 ptqrtoken。
    /// Converts qrsig into ptqrtoken using Tencent's standard hash33 algorithm.
    /// </summary>
    public static int ComputePtqrToken(string qrsig)
    {
        var input = qrsig ?? string.Empty;
        int e = 0;
        for (int i = 0; i < input.Length; i++)
        {
            unchecked
            {
                e += (e << 5) + input[i];
            }
        }
        return 2147483647 & e;
    }

    /// <summary>
    /// 轮询二维码扫码状态。
    /// Polls the current scan/confirmation state of a QR session.
    /// </summary>
    public async Task<QQMusicQrPollResult> PollStatusAsync(QQMusicQrSession session, CancellationToken cancellationToken = default)
    {
        if (session.Method == QQMusicQrLoginMethod.WeChat)
        {
            return await PollWeChatStatusAsync(session, cancellationToken).ConfigureAwait(false);
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var url = BuildPtqrLoginUrl(session.PtqrToken, now, session.LoginSig);
        using var resp = await session.Client.GetAsync(url, cancellationToken).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var text = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        return await ParsePollResponseAsync(text, session, cancellationToken).ConfigureAwait(false);
    }

    private async Task<QQMusicQrPollResult> PollWeChatStatusAsync(QQMusicQrSession session, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var url = BuildWeChatPollUrl(session.WeChatUuid, now, session.WeChatLastCode);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Referrer = new Uri("https://open.weixin.qq.com/");
            using var resp = await session.Client.SendAsync(req, cancellationToken).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var text = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return await ParseWeChatPollResponseAsync(text, session, cancellationToken).ConfigureAwait(false);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // 长轮询单次自然超时属于正常等待，保持当前阶段继续下一轮。
            // Natural long-poll timeout without user cancellation simply means still waiting.
            return session.WeChatLastCode == "404"
                ? new QQMusicQrPollResult(QQMusicQrPhase.Scanned, "已扫码，请在微信上确认登录")
                : new QQMusicQrPollResult(QQMusicQrPhase.WaitingForScan, "等待微信扫码");
        }
    }

    internal static async Task<QQMusicQrPollResult> ParseWeChatPollResponseAsync(string text, QQMusicQrSession session, CancellationToken cancellationToken)
    {
        var parsed = ParseWeChatPollCallback(text);
        if (parsed is null)
        {
            return new QQMusicQrPollResult(QQMusicQrPhase.Error, "未能识别微信登录应答");
        }

        var (errCode, wxCode) = parsed.Value;
        switch (errCode)
        {
            case 408:
                return session.WeChatLastCode == "404"
                    ? new QQMusicQrPollResult(QQMusicQrPhase.Scanned, "已扫码，请在微信上确认登录")
                    : new QQMusicQrPollResult(QQMusicQrPhase.WaitingForScan, "等待微信扫码");
            case 404:
                session.WeChatLastCode = "404";
                return new QQMusicQrPollResult(QQMusicQrPhase.Scanned, "已扫码，请在微信上确认登录");
            case 402:
                return new QQMusicQrPollResult(QQMusicQrPhase.Expired, "二维码已失效");
            case 403:
                return new QQMusicQrPollResult(QQMusicQrPhase.Error, "已在微信中取消授权，请刷新二维码重试");
            case 405:
                if (string.IsNullOrWhiteSpace(wxCode))
                {
                    return new QQMusicQrPollResult(QQMusicQrPhase.Error, "微信未返回授权码，请刷新二维码重试");
                }

                var exchange = await TryExchangeWeChatCodeForMusicTicketAsync(wxCode, session, cancellationToken).ConfigureAwait(false);
                var rawCookie = BuildFinalCookieString(session.Handler.CookieContainer, exchange, isWeChat: true);
                var creds = QQMusicCookiePolicy.Parse(rawCookie);
                if (string.IsNullOrEmpty(creds.MusicTicket))
                {
                    AppLogService.Current?.Info("QQMusicQr", "微信扫码后未能换取有效的 QQ 音乐票据");
                    return new QQMusicQrPollResult(QQMusicQrPhase.Error, "未能完成 QQ 音乐微信授权，请刷新二维码重试");
                }

                var uin = !string.IsNullOrEmpty(creds.Uin)
                    ? creds.Uin
                    : ExtractUin(rawCookie, session.Handler.CookieContainer, exchange?.MusicId);
                var nickName = exchange?.Nick ?? string.Empty;
                AppLogService.Current?.Info(
                    "QQMusicQr",
                    $"微信扫码登录成功: hasMusicKey={!string.IsNullOrEmpty(creds.MusicTicket)}");
                return new QQMusicQrPollResult(QQMusicQrPhase.Success, "登录成功", rawCookie, uin, nickName);
            default:
                return new QQMusicQrPollResult(QQMusicQrPhase.Error, $"微信登录状态异常 ({errCode})");
        }
    }

    internal static async Task<QQMusicQrPollResult> ParsePollResponseAsync(string text, QQMusicQrSession session, CancellationToken cancellationToken)
    {
        var callback = ParsePtuiCallback(text);
        if (callback is null)
        {
            return new QQMusicQrPollResult(QQMusicQrPhase.Error, "未能识别登录服务应答");
        }

        switch (callback.Code)
        {
            case "66":
                return new QQMusicQrPollResult(QQMusicQrPhase.WaitingForScan, callback.Message);
            case "67":
                return new QQMusicQrPollResult(QQMusicQrPhase.Scanned, callback.Message);
            case "65":
                return new QQMusicQrPollResult(QQMusicQrPhase.Expired, callback.Message);
            case "0":
                // 登录成功：依次完成 check_sig、QQ 互联 OAuth 授权码换取、u.y.qq.com QQLogin 换票。
                var exchange = await CompletePostScanAuthAsync(callback.Url, session, cancellationToken).ConfigureAwait(false);
                // A rejected handoff must not turn a cookie set by an earlier step into a login.
                var rawCookie = exchange is null ? string.Empty : BuildFinalCookieString(session.Handler.CookieContainer, exchange);
                var creds = QQMusicCookiePolicy.Parse(rawCookie);
                if (string.IsNullOrEmpty(creds.MusicTicket))
                {
                    AppLogService.Current?.Info("QQMusicQr", "扫码后未能换取有效的 QQ 音乐票据");
                    return new QQMusicQrPollResult(QQMusicQrPhase.Error, "未能完成 QQ 音乐授权，请刷新二维码重试");
                }

                var uin = !string.IsNullOrEmpty(creds.Uin)
                    ? creds.Uin
                    : ExtractUin(rawCookie, session.Handler.CookieContainer, exchange?.MusicId);
                var nickName = !string.IsNullOrWhiteSpace(callback.NickName)
                    ? callback.NickName
                    : (exchange?.Nick ?? string.Empty);

                AppLogService.Current?.Info(
                    "QQMusicQr",
                    $"扫码登录成功: hasMusicKey={!string.IsNullOrEmpty(creds.MusicTicket)}");
                return new QQMusicQrPollResult(QQMusicQrPhase.Success, callback.Message, rawCookie, uin, nickName);
            default:
                return new QQMusicQrPollResult(QQMusicQrPhase.Error, callback.Message);
        }
    }

    private static bool IsLoginHttps(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0;

    internal static bool IsCheckSigAddress(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && IsCheckSig(uri);

    private static bool IsCheckSig(Uri uri) =>
        IsLoginHttps(uri) && uri.AbsolutePath == "/check_sig" &&
        uri.IdnHost is "ptlogin2.graph.qq.com" or "ssl.ptlogin2.graph.qq.com" or
            "ptlogin2.y.qq.com" or "ssl.ptlogin2.qq.com" or "ptlogin2.qq.com";

    private static bool IsMusicCallback(Uri? uri) => uri != null && IsLoginHttps(uri) &&
        uri.IdnHost == "y.qq.com" && uri.AbsolutePath == "/portal/wx_redirect.html";

    private static async Task<QQMusicLoginExchangeData?> CompletePostScanAuthAsync(
        string checkSigUrl,
        QQMusicQrSession session,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(checkSigUrl))
        {
            if (!Uri.TryCreate(checkSigUrl, UriKind.Absolute, out var check) || !IsCheckSig(check))
            {
                AppLogService.Current?.Info("QQMusicQr", "check_sig 回调地址未通过校验");
                return null;
            }
            if (await SendLoginStepAsync(session.Client, check, null, cancellationToken).ConfigureAwait(false) is null)
                return null;
        }

        // Read the cookie for the actual POST path. A cookie restricted to
        // /oauth2.0/ is sent by HttpClient but invisible when queried at "/".
        var authorize = new Uri(OAuthAuthorizeUrl);
        var pSkey = FirstCookieValue(session.Handler.CookieContainer, ["p_skey", "skey"], authorize);
        var form = BuildOAuthAuthorizeForm(QQMusicCookiePolicy.ComputeGtk(pSkey),
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Guid.NewGuid().ToString("D").ToUpperInvariant());
        var oauthCode = await SendLoginStepAsync(session.Client, authorize, form, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(oauthCode)) return null;
        return await TryExchangeCodeForMusicTicketAsync(oauthCode, session, cancellationToken).ConfigureAwait(false);
    }

    // BUG-1388: keep automatic redirects disabled. Rebuild every follow-up as a
    // fresh GET with a fixed referrer. Never replay the form or fetch the final callback.
    // Null means failure, an empty string completes check_sig, otherwise return the OAuth code.
    private static async Task<string?> SendLoginStepAsync(HttpClient client, Uri target,
        Dictionary<string, string>? form, CancellationToken cancellationToken)
    {
        const int maxRedirects = 3;
        bool checking = form is null;
        var stage = checking ? "check_sig" : "OAuth";
        string? Fail(string reason)
        {
            AppLogService.Current?.Info("QQMusicQr", $"{stage} 未完成，{reason}");
            return null;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var seen = new HashSet<Uri>();
            for (int hop = 0; hop <= maxRedirects; hop++)
            {
                timeout.Token.ThrowIfCancellationRequested();
                if (!seen.Add(target)) return Fail("重复跳转");
                bool post = hop == 0 && !checking;
                using var request = new HttpRequestMessage(post ? HttpMethod.Post : HttpMethod.Get, target);
                request.Headers.Referrer = new Uri(checking ? "https://xui.ptlogin2.qq.com/" : BuildOAuthShowReferer());
                if (post)
                {
                    request.Headers.TryAddWithoutValidation("Origin", "https://graph.qq.com");
                    request.Content = new FormUrlEncodedContent(form!);
                }

                using var response = await client.SendAsync(request, timeout.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    if (checking) return string.Empty;
                    var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                    var code = ExtractOAuthCode(response, body);
                    return code.Length > 0 ? code : Fail("未收到有效授权码");
                }

                if (response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found or
                    HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect))
                    return Fail($"HTTP {(int)response.StatusCode}");

                if (response.Headers.Location is not { } location ||
                    !Uri.TryCreate(target, location, out var next) || !IsLoginHttps(next))
                    return Fail("跳转地址无效");

                if (!checking && IsMusicCallback(next))
                {
                    var code = ReadCallbackCode(next);
                    return code.Length > 0 ? code : Fail("回调未提供有效授权码");
                }

                if (post && response.StatusCode is HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                    return Fail("不重复提交授权表单");

                bool loginJump = next.IdnHost == "graph.qq.com" && next.AbsolutePath == "/oauth2.0/login_jump";
                if (!loginJump && !(checking && IsCheckSig(next)))
                    return Fail("跳转目标未通过校验");
                target = next;
            }
            return Fail("跳转次数超限");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or FormatException or System.IO.IOException)
        {
            return Fail(ex.GetType().Name);
        }
    }

    internal static Dictionary<string, string> BuildOAuthAuthorizeForm(int gtk, long authTimeMs, string ui) =>
        new()
        {
            ["response_type"] = "code",
            ["client_id"] = QQMusicAppId,
            ["redirect_uri"] = OAuthRedirectUri,
            ["scope"] = OAuthScope,
            ["state"] = "state",
            ["switch"] = string.Empty,
            ["from_ptlogin"] = "1",
            ["src"] = "1",
            ["update_auth"] = "1",
            ["openapi"] = OAuthOpenApi,
            ["g_tk"] = gtk.ToString(CultureInfo.InvariantCulture),
            ["auth_time"] = authTimeMs.ToString(CultureInfo.InvariantCulture),
            ["ui"] = ui
        };

    internal static string ExtractOAuthCode(HttpResponseMessage response, string? body = null)
    {
        if (response.Headers.Location is { } location) return ReadCallbackCode(location);
        if (!response.IsSuccessStatusCode) return string.Empty;
        if (IsMusicCallback(response.RequestMessage?.RequestUri))
            return ReadCallbackCode(response.RequestMessage!.RequestUri!);
        if (string.IsNullOrWhiteSpace(body)) return string.Empty;
        // BUG-1392: the page may declare redirect_uri before the real callback.
        // Ignore templates, but never pick a winner among conflicting results.
        string result = string.Empty;
        var text = DecodeCallbackSeparators(WebUtility.HtmlDecode(body));
        for (var match = RedirectCodeFallbackRegex.Match(text); match.Success; match = match.NextMatch())
        {
            if (!Uri.TryCreate(match.Groups["callback"].Value, UriKind.Absolute, out var callback))
                return string.Empty;
            var code = ReadCallbackCode(callback, out bool template);
            if (template) continue;
            if (code.Length == 0 || (result.Length > 0 && code != result)) return string.Empty;
            result = code;
        }
        return result;
    }

    // Only unescape separators in the JS string. Decoding the entire URL here
    // would turn encoded values (e.g. a nested URL) into new query parameters.
    private static string DecodeCallbackSeparators(string value) =>
        value.Replace(@"\/", "/").Replace(@"\x26", "&").Replace(@"\u0026", "&");

    private static string ReadCallbackCode(Uri callback) => ReadCallbackCode(callback, out _);

    private static string ReadCallbackCode(Uri callback, out bool template)
    {
        template = false;
        if (!IsMusicCallback(callback)) return string.Empty;
        var query = System.Web.HttpUtility.ParseQueryString(callback.Query);
        if (query["error"] != null || query["error_description"] != null ||
            query["login_type"] is not (null or "1") || query["state"] is not (null or "state"))
            return string.Empty;
        var codes = query.GetValues("code");
        template = codes == null;
        return codes is [var code] && !string.IsNullOrWhiteSpace(code) ? code : string.Empty;
    }

    private static async Task<QQMusicLoginExchangeData?> TryExchangeCodeForMusicTicketAsync(
        string oauthCode,
        QQMusicQrSession session,
        CancellationToken cancellationToken)
    {
        try
        {
            var container = session.Handler.CookieContainer;
            try
            {
                container.Add(new Uri("https://qq.com"), new Cookie("login_type", "1", "/", ".qq.com"));
            }
            catch (CookieException)
            {
                // Ignore host-restricted cookie container exceptions in test environments.
            }

            var loginUri = new Uri(QQMusicLoginUrl);
            var keyForGtk = FirstCookieValue(
                container,
                ["qqmusic_key", "p_skey", "skey", "p_lskey", "lskey"],
                loginUri,
                new Uri("https://y.qq.com"),
                new Uri(OAuthAuthorizeUrl));
            var gtk = QQMusicCookiePolicy.ComputeGtk(keyForGtk);
            var payload = BuildQQLoginRequestBody(oauthCode, gtk);

            // Compare every applicable value, across names and paths. Removing a
            // preferred cookie must not make an older fallback look newly issued.
            var previousTickets = MusicTicketValues(container.GetCookies(loginUri)).ToHashSet(StringComparer.Ordinal);
            using var loginReq = new HttpRequestMessage(HttpMethod.Post, loginUri);
            loginReq.Headers.UserAgent.ParseAdd(BrowserUserAgent);
            loginReq.Headers.Referrer = new Uri(OAuthRedirectUri);
            loginReq.Headers.TryAddWithoutValidation("Origin", "https://y.qq.com");
            loginReq.Content = new StringContent(payload, Encoding.UTF8, "application/x-www-form-urlencoded");

            using var loginResp = await session.Client.SendAsync(loginReq, cancellationToken).ConfigureAwait(false);
            if (!loginResp.IsSuccessStatusCode)
            {
                AppLogService.Current?.Info("QQMusicQr", $"QQLogin 换票 HTTP 失败: {(int)loginResp.StatusCode}");
                return null;
            }

            var responseText = await loginResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var ticket = MusicTicketValues(container.GetCookies(loginUri))
                .FirstOrDefault(value => !previousTickets.Contains(value));
            var data = ParseQQLoginResponse(responseText, cookieTicket: ticket);
            if (data is null)
            {
                AppLogService.Current?.Info("QQMusicQr", "QQLogin 换票返回非 0 业务码或缺少 musickey");
            }
            return data;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("QQMusicQr", $"QQLogin 换票异常: {ex.GetType().Name}");
            return null;
        }
    }

    private static IEnumerable<string> MusicTicketValues(CookieCollection cookies)
    {
        foreach (var name in new[] { "qm_keyst", "qqmusic_key", "musickey" })
            foreach (Cookie cookie in cookies)
                if (name.Equals(cookie.Name, StringComparison.OrdinalIgnoreCase) && MusicCookieFields.Valid(cookie.Value))
                    yield return cookie.Value;
    }

    internal static string BuildQQLoginRequestBody(string oauthCode, int gtk) =>
        JsonSerializer.Serialize(new
        {
            comm = new
            {
                g_tk = gtk,
                platform = "yqq",
                ct = 24,
                cv = 0
            },
            req = new
            {
                module = "QQConnectLogin.LoginServer",
                method = "QQLogin",
                @param = new
                {
                    code = oauthCode
                }
            }
        });

    internal static string BuildWeChatLoginRequestBody(string wxCode, int gtk = 5381) =>
        JsonSerializer.Serialize(new
        {
            comm = new
            {
                tmeAppID = "qqmusic",
                tmeLoginType = "1",
                g_tk = gtk,
                platform = "yqq",
                ct = 24,
                cv = 0
            },
            req = new
            {
                module = "music.login.LoginServer",
                method = "Login",
                @param = new
                {
                    strAppid = WeChatAppId,
                    code = wxCode
                }
            }
        });

    private static async Task<QQMusicLoginExchangeData?> TryExchangeWeChatCodeForMusicTicketAsync(
        string wxCode,
        QQMusicQrSession session,
        CancellationToken cancellationToken)
    {
        var payload = BuildWeChatLoginRequestBody(wxCode);
        foreach (var endpoint in new[] { QQMusicLoginUrl, QQMusicLoginFallbackUrl })
        {
            try
            {
                using var loginReq = new HttpRequestMessage(HttpMethod.Post, endpoint);
                loginReq.Headers.UserAgent.ParseAdd(BrowserUserAgent);
                loginReq.Headers.Referrer = new Uri(WeChatRedirectUri);
                loginReq.Headers.TryAddWithoutValidation("Origin", "https://y.qq.com");
                loginReq.Content = new StringContent(payload, Encoding.UTF8, "application/x-www-form-urlencoded");

                using var loginResp = await session.Client.SendAsync(loginReq, cancellationToken).ConfigureAwait(false);
                if (!loginResp.IsSuccessStatusCode)
                {
                    continue;
                }

                var responseText = await loginResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var data = ParseQQLoginResponse(responseText, defaultLoginType: "1");
                if (data is not null)
                {
                    return data;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLogService.Current?.Info("QQMusicQr", $"WeChat Login 换票异常 ({endpoint}): {ex.GetType().Name}");
            }
        }

        return null;
    }

    internal static QQMusicLoginExchangeData? ParseQQLoginResponse(string jsonText, string defaultLoginType = "2",
        string? cookieTicket = null)
    {
        if (string.IsNullOrWhiteSpace(jsonText))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(jsonText);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (root.TryGetProperty("code", out _) && MusicJsonNumber.ReadInt(root, "code") is not 0)
            {
                return null;
            }

            if (!root.TryGetProperty("req", out var req) || req.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (MusicJsonNumber.ReadInt(req, "code") is not 0)
            {
                return null;
            }

            req.TryGetProperty("data", out var data);
            if (data.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null or JsonValueKind.Undefined))
                return null;

            var musicKey = ReadJsonString(data, "musickey");
            if (string.IsNullOrEmpty(musicKey)) musicKey = ReadJsonString(data, "qm_keyst");
            if (string.IsNullOrEmpty(musicKey)) musicKey = ReadJsonString(data, "qqmusic_key");
            // A cookie-only exchange needs explicit success at both levels,
            // even when the service omits the optional account metadata.
            if (string.IsNullOrEmpty(musicKey) && MusicJsonNumber.ReadInt(root, "code") == 0)
                musicKey = cookieTicket;
            if (string.IsNullOrEmpty(musicKey) || !MusicCookieFields.Valid(musicKey))
            {
                return null;
            }

            var strMusicId = ReadJsonString(data, "str_musicid");
            var musicId = !string.IsNullOrEmpty(strMusicId)
                ? QQMusicCookiePolicy.NormalizeUin(strMusicId)
                : MusicJsonNumber.ReadLong(data, "musicid") is > 0 and var idNum
                    ? idNum.ToString(CultureInfo.InvariantCulture)
                    : QQMusicCookiePolicy.NormalizeUin(ReadJsonString(data, "wxuin"));

            var loginTypeNum = MusicJsonNumber.ReadInt(data, "loginType");
            var loginType = loginTypeNum is > 0
                ? loginTypeNum.Value.ToString(CultureInfo.InvariantCulture)
                : defaultLoginType;

            var openId = ReadJsonString(data, "openid");
            if (string.IsNullOrEmpty(openId))
            {
                openId = ReadJsonString(data, "wxopenid");
            }

            return new QQMusicLoginExchangeData(
                MusicKey: musicKey,
                MusicId: musicId,
                OpenId: openId,
                AccessToken: ReadJsonString(data, "access_token"),
                RefreshToken: ReadJsonString(data, "refresh_token"),
                RefreshKey: ReadJsonString(data, "refresh_key"),
                ExpiredAt: MusicJsonNumber.ReadLong(data, "expired_at") ?? 0,
                LoginType: loginType,
                Nick: ReadJsonString(data, "nick"));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static string BuildFinalCookieString(CookieContainer container, QQMusicLoginExchangeData? exchangeData, bool isWeChat = false)
    {
        // 按域名优先级合并：y.qq.com / u.y.qq.com 覆盖 graph.qq.com / ptlogin2 域下的同名字段。
        var uriPriorityAscending = new[]
        {
            new Uri("https://ssl.ptlogin2.qq.com"),
            new Uri("https://ptlogin2.qq.com"),
            new Uri("https://ptlogin2.y.qq.com"),
            new Uri("https://graph.qq.com"),
            new Uri("https://qq.com"),
            new Uri("https://y.qq.com"),
            new Uri("https://u.y.qq.com"),
            new Uri("https://szu.y.qq.com")
        };

        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var uri in uriPriorityAscending)
        {
            foreach (Cookie c in container.GetCookies(uri))
            {
                if (!string.IsNullOrEmpty(c.Name) && !string.IsNullOrEmpty(c.Value))
                {
                    merged[c.Name] = c.Value;
                }
            }
        }

        if (exchangeData is not null)
        {
            SetIfNonEmpty(merged, "qm_keyst", exchangeData.MusicKey);
            SetIfNonEmpty(merged, "qqmusic_key", exchangeData.MusicKey);
            SetIfNonEmpty(merged, "musickey", exchangeData.MusicKey);
            SetIfNonEmpty(merged, "musicid", exchangeData.MusicId);

            if (!string.IsNullOrEmpty(exchangeData.MusicId)
                && (!merged.TryGetValue("uin", out var existingUin)
                    || string.IsNullOrEmpty(QQMusicCookiePolicy.NormalizeUin(existingUin))))
            {
                merged["uin"] = exchangeData.MusicId;
            }

            SetIfNonEmpty(merged, "openid", exchangeData.OpenId);
            SetIfNonEmpty(merged, "access_token", exchangeData.AccessToken);
            SetIfNonEmpty(merged, "refresh_token", exchangeData.RefreshToken);
            SetIfNonEmpty(merged, "refresh_key", exchangeData.RefreshKey);

            if (isWeChat)
            {
                SetIfNonEmpty(merged, "wxopenid", exchangeData.OpenId);
                SetIfNonEmpty(merged, "wxrefresh_token", exchangeData.RefreshToken);
                SetIfNonEmpty(merged, "wxuin", exchangeData.MusicId);
                merged["tmeLoginType"] = "1";
                merged["login_type"] = "2";
            }
            else
            {
                SetIfNonEmpty(merged, "psrf_qqopenid", exchangeData.OpenId);
                SetIfNonEmpty(merged, "psrf_qqaccess_token", exchangeData.AccessToken);
                SetIfNonEmpty(merged, "psrf_qqrefresh_token", exchangeData.RefreshToken);
                SetIfNonEmpty(merged, "tmeLoginType", exchangeData.LoginType);
                if (!merged.ContainsKey("login_type"))
                {
                    merged["login_type"] = "1";
                }
            }

            if (exchangeData.ExpiredAt > 0)
            {
                merged["psrf_access_token_expiresAt"] = exchangeData.ExpiredAt.ToString(CultureInfo.InvariantCulture);
            }
        }

        return QQMusicCookiePolicy.Serialize(merged);
    }

    private static void SetIfNonEmpty(Dictionary<string, string> target, string key, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            target[key] = value;
        }
    }

    private static string FirstCookieValue(CookieContainer container, string[] names, params Uri[] uris)
    {
        foreach (var uri in uris)
        {
            var cookies = container.GetCookies(uri);
            foreach (var name in names)
            {
                var value = cookies[name]?.Value;
                if (!string.IsNullOrEmpty(value))
                {
                    return value;
                }
            }
        }

        return string.Empty;
    }

    private static string ReadJsonString(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static string ExtractUin(string rawCookie, CookieContainer container, string? fallbackMusicId = null)
    {
        var creds = QQMusicCookiePolicy.Parse(rawCookie);
        if (!string.IsNullOrEmpty(creds.Uin))
        {
            return creds.Uin;
        }

        foreach (var uri in new[] { new Uri("https://y.qq.com"), new Uri("https://qq.com"), new Uri("https://graph.qq.com") })
        {
            var c = container.GetCookies(uri)["uin"] ?? container.GetCookies(uri)["p_uin"];
            if (c is not null)
            {
                var norm = QQMusicCookiePolicy.NormalizeUin(c.Value);
                if (!string.IsNullOrEmpty(norm)) return norm;
            }
        }

        return QQMusicCookiePolicy.NormalizeUin(fallbackMusicId);
    }

    internal static QQMusicQrRawCallback? ParsePtuiCallback(string text)
    {
        var trimmed = text.Trim();
        var start = trimmed.IndexOf('(');
        var end = trimmed.LastIndexOf(')');
        if (start < 0 || end <= start) return null;

        var inside = trimmed.Substring(start + 1, end - start - 1);
        var args = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;
        char quoteChar = '\0';

        for (int i = 0; i < inside.Length; i++)
        {
            char ch = inside[i];
            if (!inQuotes)
            {
                if (ch is '\'' or '"')
                {
                    inQuotes = true;
                    quoteChar = ch;
                }
                else if (ch == ',')
                {
                    args.Add(sb.ToString().Trim());
                    sb.Clear();
                }
                else
                {
                    sb.Append(ch);
                }
            }
            else
            {
                if (ch == quoteChar)
                {
                    inQuotes = false;
                }
                else
                {
                    sb.Append(ch);
                }
            }
        }
        args.Add(sb.ToString().Trim());

        if (args.Count < 5) return null;

        return new QQMusicQrRawCallback(
            Code: args[0],
            Url: DecodeCallbackSeparators(args[2]),
            Message: args.Count > 4 ? args[4] : string.Empty,
            NickName: args.Count > 5 ? args[5] : string.Empty);
    }
}

internal sealed record QQMusicQrRawCallback(string Code, string Url, string Message, string NickName);

internal sealed record QQMusicLoginExchangeData(
    string MusicKey,
    string MusicId,
    string OpenId,
    string AccessToken,
    string RefreshToken,
    string RefreshKey,
    long ExpiredAt,
    string LoginType,
    string Nick);
