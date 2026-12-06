using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Classes.Services.NetEaseMusic;

/// <summary>
/// 网易云音乐凭据 DPAPI 保险箱：与 QQMusicCookieVault 共享同一加密边界，不落明文。
/// DPAPI vault for NetEase Cloud Music credentials, ensuring plaintext never lands on disk.
/// </summary>
public static class NetEaseCookieVault
{
    /// <summary>读取并解析密文凭据；无效或缺失时返回 null。/ Loads and parses stored credentials; returns null when missing or invalid.</summary>
    public static NetEaseCookieCredentials? Load(string? cookieCipher)
    {
        if (string.IsNullOrWhiteSpace(cookieCipher))
        {
            return null;
        }

        var plaintext = WindowsDataProtector.Unprotect(cookieCipher);
        if (string.IsNullOrWhiteSpace(plaintext))
        {
            return null;
        }

        var credentials = NetEaseCookiePolicy.Parse(plaintext);
        return credentials.HasMusicU ? credentials : null;
    }

    /// <summary>用当前用户 DPAPI 加密明文凭据串。/ Protects a plaintext credential string with current-user DPAPI.</summary>
    public static string? Save(string? plaintextCookie) => string.IsNullOrWhiteSpace(plaintextCookie)
        ? null
        : WindowsDataProtector.Protect(plaintextCookie.Trim());
}
