namespace AFMediaBar.Classes.Settings;

/// <summary>
/// 网易云音乐「我喜欢」功能的设置：功能开关与账号凭据（DPAPI 密文）。
/// Settings of the NetEase Cloud Music "I like" feature: the feature toggle and the DPAPI-encrypted account credential.
/// </summary>
public readonly record struct NetEaseFavoriteSettings(bool Enabled, string? CookieCipher)
{
    /// <summary>默认设置：开启红心入口且不含预置凭据（未扫码时退回免登录客户端模式，零后台网络请求）。/ Default: enabled with no stored credential (falls back to client mode with zero background network calls).</summary>
    public static NetEaseFavoriteSettings Default { get; } = new(true, null);

    /// <summary>归一化：空白凭据归零。/ Normalizes blank credentials to null.</summary>
    public NetEaseFavoriteSettings Normalize() => this with
    {
        CookieCipher = string.IsNullOrWhiteSpace(CookieCipher) ? null : CookieCipher.Trim()
    };
}
