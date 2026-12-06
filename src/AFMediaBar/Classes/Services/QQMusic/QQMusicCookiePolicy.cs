namespace AFMediaBar.Classes.Services.QQMusic;

/// <summary>从 Cookie 里解出的 QQ 音乐登录凭据。/ The QQ Music login credentials parsed out of a cookie.</summary>
/// <param name="RawCookie">转发给 c.y.qq.com/u.y.qq.com 的原始 Cookie 头（已去空白）。/ The raw Cookie header forwarded to c.y.qq.com/u.y.qq.com (whitespace trimmed).</param>
/// <param name="Uin">数字 QQ 号（已剥去 y.qq.com 的 o 前缀）；解析失败为空串。/ The numeric QQ uin (y.qq.com's o prefix stripped); empty when unparsable.</param>
/// <param name="MusicTicket">音乐票据（qm_keyst 或旧名 qqmusic_key）。/ The music ticket (qm_keyst, or the legacy qqmusic_key).</param>
/// <param name="Skey">计算 g_tk 防伪参数用的 skey（缺失时退回 p_sck，再缺失用空串）。/ The skey used to derive the g_tk anti-forgery parameter (p_sck as fallback, empty string last).</param>
public sealed record QQMusicCookieCredentials(
    string RawCookie,
    string Uin,
    string MusicTicket,
    string Skey)
{
    /// <summary>
    /// 是否具备"已登录 QQ 音乐"的最低特征：票据是硬条件，uin 缺失时请求仍可能成功（服务端以 Cookie 鉴权），
    /// 但取消红心的旧接口要 uin 参数，因此有 uin 才算完全体。
    /// The minimum signature of "logged in to QQ Music": the ticket is the hard condition — requests may still succeed without a
    /// uin because the server authenticates by cookie — but the legacy unlike endpoint wants the uin parameter, so a uin makes the
    /// credential complete.
    /// </summary>
    public bool HasMusicTicket => !string.IsNullOrEmpty(MusicTicket) || (!string.IsNullOrEmpty(Uin) && !string.IsNullOrEmpty(Skey));

    /// <summary>TME 登录类型标识（"1" 为微信、"2" 为 QQ，未标明时为空）。/ TME login type ("1" for WeChat, "2" for QQ, empty when unspecified).</summary>
    public string TmeLoginType { get; init; } = string.Empty;

    /// <summary>是否为微信登录凭据。/ Whether these credentials belong to a WeChat login.</summary>
    public bool IsWeChatLogin => string.Equals(TmeLoginType, "1", StringComparison.Ordinal);

    /// <summary>第三方登录 OpenID（微信 wxopenid 或 QQ openid）。/ Third-party OpenID (WeChat wxopenid or QQ openid).</summary>
    public string OpenId { get; init; } = string.Empty;
}

/// <summary>
/// QQ 音乐 Cookie 的解析与 g_tk 防伪参数推导。全部为纯函数：输入是用户从浏览器复制的 Cookie 字符串，
/// 输出是凭据或 5381 风格的 g_tk，不碰网络也不碰设置，便于单测钉死行为。
/// QQ Music cookie parsing and the g_tk anti-forgery derivation. Pure functions only: the input is the cookie string the user
/// copied from the browser and the output is either credentials or a 5381-style g_tk — no network, no settings, so unit tests
/// can pin the behavior.
/// </summary>
public static class QQMusicCookiePolicy
{
    /// <summary>Cookie 键比较一律 OrdinalIgnoreCase：RFC 6265 的键大小写敏感，但 QQ 自家页面混用大小写，宽松解析才符合实际。</summary>
    private static readonly StringComparer KeyComparer = StringComparer.OrdinalIgnoreCase;

    /// <summary>
    /// 解析用户粘贴的 Cookie 字符串。允许粘贴完整的多字段串，也容忍末尾分号、换行（浏览器"复制为 cURL"里
    /// Cookie 常带换行）。解析不出音乐票据时凭据仍返回（RawCookie 完整保留），由 <see cref="QQMusicCookieCredentials.HasMusicTicket"/>
    /// 判定可用性——这样设置页能区分"没粘贴"和"粘贴了但没登录"。
    /// Parses the cookie string the user pasted. Accepts a full multi-field string and tolerates trailing semicolons and newlines
    /// ("copy as cURL" cookies often carry line breaks). Without a music ticket the credentials still come back (RawCookie kept in
    /// full) so <see cref="QQMusicCookieCredentials.HasMusicTicket"/> can tell "nothing pasted" from "pasted but not logged in".
    /// </summary>
    public static QQMusicCookieCredentials Parse(string? rawCookie)
    {
        if (string.IsNullOrWhiteSpace(rawCookie))
        {
            return new QQMusicCookieCredentials(string.Empty, string.Empty, string.Empty, string.Empty);
        }

        // 换行不参与键值分隔：浏览器复制的 Cookie 串可能是多行的，先把它们折叠掉再按分号拆。
        // Newlines are not key separators: browser-copied cookie strings can be multiline, so fold them away before splitting on ';'.
        var flattened = rawCookie.Replace("\r", string.Empty).Replace("\n", string.Empty).Trim();
        var fields = new Dictionary<string, string>(KeyComparer);
        foreach (var pair in flattened.Split(';'))
        {
            var separator = pair.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            var key = pair[..separator].Trim();
            var value = pair[(separator + 1)..].Trim();
            fields[key] = value;
        }

        var uin = FirstNonEmpty(
            NormalizeUin(fields.GetValueOrDefault("uin")),
            NormalizeUin(fields.GetValueOrDefault("musicid")),
            NormalizeUin(fields.GetValueOrDefault("wxuin"))) ?? string.Empty;
        // qm_keyst 是现行网页端的票据名；qqmusic_key 是旧名，部分登录路径仍在发。取到任一即算有票。
        // qm_keyst is the current web ticket name; qqmusic_key is the legacy name some login paths still issue. Either one counts.
        var ticket = FirstNonEmpty(fields.GetValueOrDefault("qm_keyst"), fields.GetValueOrDefault("qqmusic_key"), fields.GetValueOrDefault("musickey")) ?? string.Empty;
        var skey = FirstNonEmpty(fields.GetValueOrDefault("skey"), fields.GetValueOrDefault("p_skey"), fields.GetValueOrDefault("p_sck")) ?? string.Empty;
        var openId = FirstNonEmpty(fields.GetValueOrDefault("wxopenid"), fields.GetValueOrDefault("openid"), fields.GetValueOrDefault("psrf_qqopenid")) ?? string.Empty;
        var tmeLoginType = ResolveTmeLoginType(fields);

        return new QQMusicCookieCredentials(flattened, uin, ticket, skey)
        {
            TmeLoginType = tmeLoginType,
            OpenId = openId
        };
    }

    /// <summary>
    /// 识别 TME 登录类型：显式 <c>tmeLoginType</c> 优先；否则 y.qq.com Cookie 里的 <c>login_type=2</c> 或微信字段映射为 <c>"1"</c>（微信），<c>login_type=1</c> 映射为 <c>"2"</c>（QQ）。
    /// Resolves the TME login type: explicit <c>tmeLoginType</c> wins; otherwise y.qq.com's <c>login_type=2</c> or WeChat fields map to <c>"1"</c> (WeChat) and <c>login_type=1</c> maps to <c>"2"</c> (QQ).
    /// </summary>
    internal static string ResolveTmeLoginType(IReadOnlyDictionary<string, string> fields)
    {
        if (fields.TryGetValue("tmeLoginType", out var explicitType) && explicitType is "1" or "2")
        {
            return explicitType;
        }

        if (fields.TryGetValue("login_type", out var loginType))
        {
            if (string.Equals(loginType, "2", StringComparison.Ordinal))
            {
                return "1";
            }

            if (string.Equals(loginType, "1", StringComparison.Ordinal))
            {
                return "2";
            }
        }

        if (fields.ContainsKey("wxopenid") || fields.ContainsKey("wxuin") || fields.ContainsKey("wxrefresh_token"))
        {
            return "1";
        }

        return string.Empty;
    }

    /// <summary>按优先级取第一个非空值。/ Returns the first non-empty value by priority.</summary>
    private static string? FirstNonEmpty(string? first, string? second, string? third = null) =>
        !string.IsNullOrEmpty(first) ? first : (!string.IsNullOrEmpty(second) ? second : third);

    /// <summary>
    /// 把 y.qq.com 的 uin 归一成纯数字：QQ 账号是 <c>o</c> 前缀（如 o12345678），去掉前缀取数字段；
    /// 微信等第三方登录的 uin 不是数字（无法用于旧接口的 uin 参数），此时返回空串而不是硬凑一个错号。
    /// Normalizes y.qq.com's uin into digits: QQ accounts carry an o prefix (o12345678), so strip the prefix and keep the numeric
    /// part; third-party logins (WeChat and friends) carry a non-numeric uin that cannot serve the legacy uin parameter — return an
    /// empty string then instead of inventing a wrong number.
    /// </summary>
    public static string NormalizeUin(string? rawUin)
    {
        if (string.IsNullOrWhiteSpace(rawUin))
        {
            return string.Empty;
        }

        var value = rawUin.Trim();
        if (value.Length > 1 && (value[0] == 'o' || value[0] == 'O'))
        {
            value = value[1..];
        }

        // "12345678/qqmusic" 这类带路径尾巴的形式也见过：只取开头连续数字。
        // Trailing garbage such as "12345678/qqmusic" has been seen too: keep only the leading digit run.
        var digits = value.TakeWhile(char.IsDigit).ToArray();
        return digits.Length > 0 ? new string(digits) : string.Empty;
    }

    /// <summary>
    /// 计算 g_tk 防伪参数（qzone/y.qq.com 家族的 hash5381 算法）。skey 缺失时返回 5381——它正是空串的
    /// 算法结果，也是历史上无登录请求一直在用的值，因此这个回退与真实行为一致而不是猜的。
    /// Computes the g_tk anti-forgery parameter (the qzone/y.qq.com hash5381 family). A missing skey yields 5381 — which is both
    /// the algorithm's result for the empty string and the value guest requests have always used, so the fallback matches real
    /// behavior rather than guessing.
    /// </summary>
    public static int ComputeGtk(string? skey)
    {
        // JS 的 += (hash << 5) + code 在 32 位上回绕：C# 用 unchecked int 复现同一条模 2^32 算术，
        // 最后 & 0x7fffffff 与 JS 的位与一致。
        // JS's += (hash << 5) + code wraps on 32 bits: unchecked int arithmetic reproduces the same mod-2^32 math, and the final
        // & 0x7fffffff matches JS's bitwise and.
        var hash = 5381;
        foreach (var c in skey ?? string.Empty)
        {
            unchecked
            {
                hash = (hash << 5) + hash + c;
            }
        }

        return hash & 0x7fffffff;
    }
}
