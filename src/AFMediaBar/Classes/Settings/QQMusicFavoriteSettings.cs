namespace AFMediaBar.Classes.Settings;

/// <summary>
/// QQ 音乐「我喜欢」功能的设置：功能开关与账号凭据。
/// Settings of the QQ Music "I like" feature: the feature toggle and the account credential.
///
/// <para>
/// Cookie 不以明文落盘：设置文件里存的是 <see cref="WindowsDataProtector"/>（DPAPI，当前用户范围）加密后的
/// <c>dpapi:v1:</c> 前缀串。明文只在内存里短暂存在（设置页编辑时、请求发出前）。这个键等于把用户的
/// QQ 音乐账号交出去，一旦泄露别人可以读写他的歌单与红心，因此加密不是可选的加固项，而是底线。
/// </para>
/// <para>
/// The cookie never lands on disk in plaintext: the settings file stores a <c>dpapi:v1:</c>-prefixed string encrypted by
/// <see cref="WindowsDataProtector"/> (DPAPI, current-user scope). Plaintext exists only briefly in memory — while the
/// settings page edits it and right before a request goes out. This key hands over the user's QQ Music account (liked
/// lists and hearts are writable with it), so encryption is a floor here, not an optional hardening.
/// </para>
/// </summary>
public readonly record struct QQMusicFavoriteSettings(bool Enabled, string? CookieCipher)
{
    /// <summary>默认设置：开启红心入口且不含预置凭据（未登录时不产生后台网络请求）。 / Default: enabled with no stored credential (zero background network calls while unconfigured).</summary>
    public static QQMusicFavoriteSettings Default { get; } = new(true, null);

    /// <summary>
    /// 归一化：空串凭据视为未配置。这里不做解密校验——那需要 DPAPI 与用户会话，交给读取方
    /// （<see cref="Services.QQMusic.QQMusicCookieVault"/>）在真正使用凭据时处理，设置模型保持纯数据。
    /// Normalizes: an empty credential counts as unconfigured. Decryption is deliberately not done here — that needs DPAPI
    /// and a user session, so the consumer (<see cref="Services.QQMusic.QQMusicCookieVault"/>) handles it when the
    /// credential is actually used, and this model stays pure data.
    /// </summary>
    public QQMusicFavoriteSettings Normalize() => this with
    {
        CookieCipher = string.IsNullOrWhiteSpace(CookieCipher) ? null : CookieCipher.Trim()
    };
}
