using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace AFMediaBar.Classes.Services.QQMusic;

/// <summary>
/// 刷新 QQ 音乐网页登录态的 musickey（qm_keyst）。
///
/// 实测：粘贴的 Cookie 里 qm_keyst 常已过期——CgiGetDiss 仍可读「我喜欢」，但
/// musicasset 写模块与 IsSongFanByMid / GetLoginUserInfo 一律返回业务码 1000。
/// 用 Cookie 内的 openid / access_token / refresh_token 调
/// <c>music.login.LoginServer/Login</c>（loginMode=2）可换新 musickey；换票后 IsSongFan 恢复，
/// 自定义歌单 AddSonglist 也可写通（「我喜欢」dirId=201 仍可能被服务端以 80105 拒绝，另案处理）。
///
/// Refreshes the QQ Music web login musickey (qm_keyst).
///
/// Measured: the pasted cookie's qm_keyst is often stale — CgiGetDiss can still read "I like", but
/// musicasset writes and IsSongFanByMid / GetLoginUserInfo all answer business code 1000. Calling
/// <c>music.login.LoginServer/Login</c> (loginMode=2) with openid / access_token / refresh_token from the
/// cookie yields a fresh musickey; after that IsSongFan works again and AddSonglist to a custom playlist
/// lands (dirId=201 "I like" may still be rejected with 80105 — tracked separately).
/// </summary>
public static class QQMusicSessionRefresh
{
    /// <summary>
    /// 尝试刷新凭据。成功返回带新票据的凭据；失败返回 null（调用方继续用旧票或按未登录处理）。
    /// Tries to refresh credentials. On success returns credentials with a new ticket; on failure null
    /// (caller keeps the old ticket or treats as not logged in).
    /// </summary>
    public static async Task<QQMusicCookieCredentials?> TryRefreshAsync(
        HttpClient http,
        QQMusicCookieCredentials credentials,
        CancellationToken cancellationToken)
    {
        try { return await RefreshCoreAsync(http, credentials, cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or
            System.IO.IOException or JsonException or InvalidOperationException) { return null; }
    }

    private static async Task<QQMusicCookieCredentials?> RefreshCoreAsync(HttpClient http,
        QQMusicCookieCredentials credentials, CancellationToken cancellationToken)
    {
        var fields = ParseFields(credentials.RawCookie);
        var openid = First(fields, "openid", "wxopenid", "psrf_qqopenid");
        var accessToken = First(fields, "access_token", "psrf_qqaccess_token");
        var refreshToken = First(fields, "refresh_token", "wxrefresh_token", "psrf_qqrefresh_token");
        var refreshKey = First(fields, "refresh_key") ?? string.Empty;
        if (string.IsNullOrEmpty(openid) || (string.IsNullOrEmpty(refreshToken) && string.IsNullOrEmpty(refreshKey)) || string.IsNullOrEmpty(credentials.MusicTicket))
        {
            return null;
        }

        if (!long.TryParse(credentials.Uin, out var musicid) || musicid <= 0)
        {
            return null;
        }

        _ = long.TryParse(fields.GetValueOrDefault("psrf_access_token_expiresAt"), out var expiredAt);
        var resolvedLoginType = QQMusicCookiePolicy.ResolveTmeLoginType(fields);
        var tmeLoginType = string.IsNullOrEmpty(resolvedLoginType) ? "2" : resolvedLoginType;
        var gtk = QQMusicCookiePolicy.ComputeGtk(credentials.Skey);

        var body = BuildLoginBody(
            credentials.Uin,
            credentials.MusicTicket,
            gtk,
            tmeLoginType,
            openid,
            accessToken ?? string.Empty,
            refreshToken ?? string.Empty,
            refreshKey,
            musicid,
            expiredAt);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://u.y.qq.com/cgi-bin/musicu.fcg?g_tk={gtk}");
        request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
        request.Headers.TryAddWithoutValidation("Referer", "https://y.qq.com/");
        request.Headers.TryAddWithoutValidation("Origin", "https://y.qq.com");
        request.Headers.TryAddWithoutValidation("Cookie", credentials.RawCookie);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("req", out var req) || req.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (MusicJsonNumber.ReadInt(req, "code") != 0)
        {
            return null;
        }

        if (!req.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!data.TryGetProperty("musickey", out var keyEl) || keyEl.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var newKey = keyEl.GetString();
        if (string.IsNullOrEmpty(newKey))
        {
            return null;
        }

        var patched = PatchField(credentials.RawCookie, "qm_keyst", newKey);
        patched = PatchField(patched, "qqmusic_key", newKey);
        patched = PatchField(patched, "musickey", newKey);
        patched = PatchField(patched, "musicid", musicid.ToString());

        if (data.TryGetProperty("refresh_key", out var rk) && rk.ValueKind == JsonValueKind.String
            && !string.IsNullOrEmpty(rk.GetString()))
        {
            patched = PatchField(patched, "refresh_key", rk.GetString()!);
        }

        if (data.TryGetProperty("access_token", out var at) && at.ValueKind == JsonValueKind.String
            && !string.IsNullOrEmpty(at.GetString()))
        {
            patched = PatchField(patched, "access_token", at.GetString()!);
            foreach (var channel in new[] { "psrf_qqaccess_token", "wxaccess_token" })
                if (fields.ContainsKey(channel)) patched = PatchField(patched, channel, at.GetString()!);
        }

        if (data.TryGetProperty("refresh_token", out var rt) && rt.ValueKind == JsonValueKind.String
            && !string.IsNullOrEmpty(rt.GetString()))
        {
            patched = PatchField(patched, "refresh_token", rt.GetString()!);
            foreach (var channel in new[] { "psrf_qqrefresh_token", "wxrefresh_token" })
                if (fields.ContainsKey(channel)) patched = PatchField(patched, channel, rt.GetString()!);
        }

        if (MusicJsonNumber.ReadLong(data, "expired_at") is > 0 and var expiry)
            patched = PatchField(patched, "psrf_access_token_expiresAt", expiry.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return QQMusicCookiePolicy.Parse(patched);
    }

    private static string BuildLoginBody(
        string uin,
        string musickey,
        int gtk,
        string tmeLoginType,
        string openid,
        string accessToken,
        string refreshToken,
        string refreshKey,
        long musicid,
        long expiredAt)
    {
        object tme = int.TryParse(tmeLoginType, out var t) ? t : tmeLoginType;
        return JsonSerializer.Serialize(new
        {
            comm = new
            {
                ct = 24,
                cv = 4747474,
                platform = "yqq.json",
                uin,
                g_tk = gtk,
                format = "json",
                qm_keyst = musickey,
                authst = musickey,
                tmeAppID = "qqmusic",
                tmeLoginType = tme
            },
            req = new
            {
                module = "music.login.LoginServer",
                method = "Login",
                @param = new Dictionary<string, object?>
                {
                    ["openid"] = openid,
                    ["access_token"] = accessToken,
                    ["refresh_token"] = refreshToken,
                    ["expired_in"] = expiredAt,
                    ["musicid"] = musicid,
                    ["musickey"] = musickey,
                    ["refresh_key"] = refreshKey,
                    ["loginMode"] = 2
                }
            }
        });
    }

    private static Dictionary<string, string> ParseFields(string raw)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in raw.Split(';'))
        {
            var i = pair.IndexOf('=');
            if (i <= 0) continue;
            fields[pair[..i].Trim()] = pair[(i + 1)..].Trim();
        }

        return fields;
    }

    private static string? First(Dictionary<string, string> fields, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (fields.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value))
            {
                return value;
            }
        }

        return null;
    }

    private static string PatchField(string rawCookie, string key, string value)
    {
        var parts = rawCookie.Split(';').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        var found = false;
        for (var i = 0; i < parts.Count; i++)
        {
            var eq = parts[i].IndexOf('=');
            if (eq <= 0) continue;
            if (!parts[i][..eq].Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            parts[i] = $"{key}={value}";
            found = true;
        }

        if (!found)
        {
            parts.Add($"{key}={value}");
        }

        return string.Join("; ", parts);
    }
}
