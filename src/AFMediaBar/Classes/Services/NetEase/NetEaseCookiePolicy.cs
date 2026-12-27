namespace AFMediaBar.Classes.Services.NetEaseMusic;

/// <summary>
/// 从存储串中解析出的网易云音乐账号凭据。
/// NetEase Cloud Music account credentials parsed from a stored cookie string.
/// </summary>
/// <param name="RawCookie">完整 Cookie 串（仅含已规范化的键值）。/ Normalized cookie string.</param>
/// <param name="MusicU">网易云核心会话票据 MUSIC_U。/ Core NetEase session ticket MUSIC_U.</param>
/// <param name="Csrf">__csrf 令牌（可为空）。/ Optional __csrf token.</param>
/// <param name="Uid">网易云用户数字 ID（可为空，首次校验自动补齐）。/ Numeric NetEase user ID.</param>
/// <param name="NickName">用户昵称（可为空）。/ User nickname.</param>
/// <param name="StarPlaylistId">「我喜欢的音乐」歌单 ID（可为空）。/ "My Favorite Music" playlist ID.</param>
public sealed record NetEaseCookieCredentials(
    string RawCookie,
    string MusicU,
    string Csrf = "",
    string Uid = "",
    string NickName = "",
    string StarPlaylistId = "")
{
    /// <summary>是否具备有效的网易云登录票据。/ Whether a usable NetEase session ticket is present.</summary>
    public bool HasMusicU => !string.IsNullOrEmpty(MusicU);

    /// <summary>用于设置页状态行展示的账号标签（昵称优先，否则回退 UID）。/ Display label for settings UI (nickname first, UID fallback).</summary>
    public string DisplayIdentity => !string.IsNullOrWhiteSpace(NickName) ? NickName : Uid;
}

/// <summary>
/// 网易云音乐 Cookie 解析与构建策略（纯函数，无网络与设置副作用）。
/// Pure parser and builder for NetEase Cloud Music cookie credentials.
/// </summary>
public static class NetEaseCookiePolicy
{
    private static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase)
        { "MUSIC_U", "__csrf", "netease_uid", "netease_nick", "netease_star_pid" };

    /// <summary>解析网易云 Cookie 字符串。/ Parses a NetEase cookie string.</summary>
    public static NetEaseCookieCredentials Parse(string? rawCookie)
    {
        if (string.IsNullOrWhiteSpace(rawCookie))
        {
            return new NetEaseCookieCredentials(string.Empty, string.Empty);
        }

        var fields = MusicCookieFields.Parse(rawCookie, Allowed);
        var musicU = fields.GetValueOrDefault("MUSIC_U") ?? string.Empty;
        var csrf = fields.GetValueOrDefault("__csrf") ?? string.Empty;
        var uid = NormalizeDigits(fields.GetValueOrDefault("netease_uid"));
        var nick = DecodeMetadata(fields.GetValueOrDefault("netease_nick"));
        var starPid = NormalizeDigits(fields.GetValueOrDefault("netease_star_pid"));

        return new NetEaseCookieCredentials(BuildCookieString(musicU, csrf, uid, nick, starPid), musicU, csrf, uid, nick, starPid);
    }

    /// <summary>将扫码结果组装为可持久化存储的规范 Cookie 串。/ Builds a normalized cookie string for secure storage.</summary>
    public static string BuildCookieString(
        string musicU,
        string? csrf = null,
        string? uid = null,
        string? nickName = null,
        string? starPlaylistId = null)
    {
        if (!MusicCookieFields.Valid(musicU))
        {
            return string.Empty;
        }

        var parts = new List<string>(5) { $"MUSIC_U={musicU.Trim()}" };
        if (MusicCookieFields.Valid(csrf))
        {
            parts.Add($"__csrf={csrf!}");
        }
        var normUid = NormalizeDigits(uid);
        if (!string.IsNullOrEmpty(normUid))
        {
            parts.Add($"netease_uid={normUid}");
        }
        if (!string.IsNullOrWhiteSpace(nickName))
        {
            parts.Add($"netease_nick={Uri.EscapeDataString(nickName.Trim())}");
        }
        var normPid = NormalizeDigits(starPlaylistId);
        if (!string.IsNullOrEmpty(normPid))
        {
            parts.Add($"netease_star_pid={normPid}");
        }

        return string.Join("; ", parts);
    }

    private static string NormalizeDigits(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var digits = value.Trim().TakeWhile(char.IsAsciiDigit).ToArray();
        return digits.Length > 0 ? new string(digits) : string.Empty;
    }

    private static string DecodeMetadata(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        try
        {
            return Uri.UnescapeDataString(value);
        }
        catch (UriFormatException)
        {
            return value;
        }
    }
}
