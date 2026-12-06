using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Classes.Services.QQMusic;

/// <summary>
/// QQ 音乐二维码登录状态。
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
/// </summary>
public sealed record QQMusicQrPollResult(
    QQMusicQrPhase Phase,
    string Message,
    string RawCookie = "",
    string Uin = "",
    string NickName = "");

/// <summary>
/// 二维码会话，持有用于本次轮询的 HTTP 客户端与 CookieJar。
/// </summary>
public sealed class QQMusicQrSession : IDisposable
{
    public byte[] QrBytes { get; }
    public string QrSig { get; }
    public int PtqrToken { get; }
    public HttpClient Client { get; }
    public HttpClientHandler Handler { get; }

    public QQMusicQrSession(byte[] qrBytes, string qrSig, int ptqrToken, HttpClient client, HttpClientHandler handler)
    {
        QrBytes = qrBytes;
        QrSig = qrSig;
        PtqrToken = ptqrToken;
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
/// 通过腾讯官方统一统一登录网关（ptlogin2）拉取二维码图片并轮询登录授权，
/// 扫码授权成功后自动拉取 target 域下的完整 Cookie 并打包持久化。
/// </summary>
public sealed class QQMusicQrLoginService
{
    private const string PtqrShowUrl = "https://ssl.ptlogin2.qq.com/ptqrshow?appid=716027609&e=2&l=M&s=3&d=72&v=4&t={0}&daid=383&pt_3rd_aid=102015885";
    private const string PtqrLoginUrl = "https://ssl.ptlogin2.qq.com/ptqrlogin?u1=https%3A%2F%2Fgraph.qq.com%2Foauth2.0%2Flogin_jump&ptqrtoken={0}&ptredirect=0&h=1&t=1&g=1&from_ui=1&ptlang=2052&action=0-0-{1}&js_ver=24030616&js_type=1&login_sig=&pt_uistyle=40&aid=716027609&daid=383&pt_3rd_aid=102015885&has_onekey=1";

    /// <summary>
    /// 创建新二维码会话：向 ptlogin2 请求图片并初始化会话 Cookie 容器。
    /// </summary>
    public async Task<QQMusicQrSession> CreateSessionAsync(CancellationToken cancellationToken = default)
    {
        var handler = new HttpClientHandler
        {
            UseCookies = true,
            AllowAutoRedirect = true
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        try
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
            client.DefaultRequestHeaders.Referrer = new Uri("https://xui.ptlogin2.qq.com/");

            var showUrl = string.Format(CultureInfo.InvariantCulture, PtqrShowUrl, Random.Shared.NextDouble());
            using var resp = await client.GetAsync(showUrl, cancellationToken).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            var bytes = await resp.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var cookies = handler.CookieContainer.GetCookies(new Uri("https://ssl.ptlogin2.qq.com"));
            var qrsig = cookies["qrsig"]?.Value ?? string.Empty;
            var token = ComputePtqrToken(qrsig);

            AppLogService.Current?.Info("QQMusicQr", $"已获取登录二维码: bytes={bytes.Length}, hasQrsig={!string.IsNullOrEmpty(qrsig)}");

            return new QQMusicQrSession(bytes, qrsig, token, client, handler);
        }
        catch
        {
            client.Dispose();
            handler.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 标准 hash33 算法将 qrsig 转为 ptqrtoken。
    /// </summary>
    public static int ComputePtqrToken(string qrsig)
    {
        int e = 0;
        for (int i = 0; i < qrsig.Length; i++)
        {
            e += (e << 5) + qrsig[i];
        }
        return 2147483647 & e;
    }

    /// <summary>
    /// 轮询二维码扫码状态。
    /// </summary>
    public async Task<QQMusicQrPollResult> PollStatusAsync(QQMusicQrSession session, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var url = string.Format(CultureInfo.InvariantCulture, PtqrLoginUrl, session.PtqrToken, now);
        using var resp = await session.Client.GetAsync(url, cancellationToken).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        return await ParsePollResponseAsync(text, session, cancellationToken).ConfigureAwait(false);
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
                // 登录成功，访问 check_sig 完成票据绑定
                var rawCookie = await ResolveFinalCookiesAsync(callback.Url, session, cancellationToken).ConfigureAwait(false);
                var uin = ExtractUin(rawCookie, session.Handler.CookieContainer);
                AppLogService.Current?.Info("QQMusicQr", $"扫码登录成功: uin={uin}, nick={callback.NickName}");
                return new QQMusicQrPollResult(QQMusicQrPhase.Success, callback.Message, rawCookie, uin, callback.NickName);
            default:
                return new QQMusicQrPollResult(QQMusicQrPhase.Error, callback.Message);
        }
    }

    private static async Task<string> ResolveFinalCookiesAsync(string checkSigUrl, QQMusicQrSession session, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(checkSigUrl))
        {
            try
            {
                using var checkReq = new HttpRequestMessage(HttpMethod.Get, checkSigUrl);
                checkReq.Headers.Referrer = new Uri("https://xui.ptlogin2.qq.com/");
                checkReq.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
                using var checkResp = await session.Client.SendAsync(checkReq, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLogService.Current?.Info("QQMusicQr", $"check_sig 请求异常 (继续提取 Cookie): {ex.Message}");
            }
        }

        var uriList = new[]
        {
            new Uri("https://qq.com"),
            new Uri("https://y.qq.com"),
            new Uri("https://ptlogin2.qq.com"),
            new Uri("https://ptlogin2.y.qq.com"),
            new Uri("https://ssl.ptlogin2.qq.com")
        };

        var cookieList = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var uri in uriList)
        {
            foreach (Cookie c in session.Handler.CookieContainer.GetCookies(uri))
            {
                if (seen.Add(c.Name))
                {
                    cookieList.Add($"{c.Name}={c.Value}");
                }
            }
        }

        return string.Join("; ", cookieList);
    }

    private static string ExtractUin(string rawCookie, CookieContainer container)
    {
        var creds = QQMusicCookiePolicy.Parse(rawCookie);
        if (!string.IsNullOrEmpty(creds.Uin))
        {
            return creds.Uin;
        }

        foreach (var uri in new[] { new Uri("https://qq.com"), new Uri("https://y.qq.com") })
        {
            var c = container.GetCookies(uri)["uin"] ?? container.GetCookies(uri)["p_uin"];
            if (c is not null)
            {
                var norm = QQMusicCookiePolicy.NormalizeUin(c.Value);
                if (!string.IsNullOrEmpty(norm)) return norm;
            }
        }

        return string.Empty;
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
            Url: args.Count > 2 ? args[2] : string.Empty,
            Message: args.Count > 4 ? args[4] : string.Empty,
            NickName: args.Count > 5 ? args[5] : string.Empty);
    }
}

internal sealed record QQMusicQrRawCallback(string Code, string Url, string Message, string NickName);
