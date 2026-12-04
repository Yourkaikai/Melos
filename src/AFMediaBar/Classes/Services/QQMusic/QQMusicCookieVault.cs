using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Classes.Services.QQMusic;

/// <summary>
/// 「存储的凭据串 → 可用凭据」的唯一入口：从设置里取出密文，用 DPAPI 解开，再按
/// <see cref="QQMusicCookiePolicy"/> 解析。三步都允许失败，失败统一塌缩为 null（未配置），调用方
/// 不需要区分"没存过""解不开""没登录"——那三种情况的用户动作都是去设置页重新粘贴。
/// The single entry from a stored credential string to usable credentials: the cipher comes out of settings, DPAPI opens it,
/// and <see cref="QQMusicCookiePolicy"/> parses the result. Every step may fail and every failure collapses into null
/// (unconfigured); callers do not distinguish "never stored", "cannot decrypt", or "not logged in" — the user action for all
/// three is re-pasting in the settings page.
/// </summary>
public static class QQMusicCookieVault
{
    /// <summary>
    /// 读取并解析凭据。<paramref name="cookieCipher"/> 是设置文件里的原样值：带 <c>dpapi:v1:</c> 前缀的走
    /// 解密，不带前缀的当作明文（<see cref="WindowsDataProtector.Unprotect"/> 的宽容语义），因此高级用户
    /// 手写 settings.json 也能用。
    /// Reads and parses the credential. <paramref name="cookieCipher"/> is the verbatim value from the settings file: a
    /// <c>dpapi:v1:</c> prefix means decrypt, no prefix means plaintext (<see cref="WindowsDataProtector.Unprotect"/>'s lenient
    /// semantics), so a power user hand-editing settings.json still works.
    /// </summary>
    public static QQMusicCookieCredentials? Load(string? cookieCipher)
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

        var credentials = QQMusicCookiePolicy.Parse(plaintext);
        return credentials.RawCookie.Length == 0 ? null : credentials;
    }

    /// <summary>加密要保存的明文 Cookie；加密失败返回 null，调用方不得把明文落盘。/ Encrypts the plaintext cookie for saving; null on failure, and the caller must never persist plaintext instead.</summary>
    public static string? Save(string? plaintextCookie) => string.IsNullOrWhiteSpace(plaintextCookie)
        ? null
        : WindowsDataProtector.Protect(plaintextCookie.Trim());
}
