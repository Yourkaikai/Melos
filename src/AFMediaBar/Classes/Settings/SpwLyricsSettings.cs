using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Classes.Settings;

/// <summary>椒盐音乐本机歌词接口的端口和当前 Windows 用户保护的令牌。/ Salt Player loopback port and per-user protected token.</summary>
public readonly record struct SpwLyricsSettings(bool Enabled, int Port, string? TokenCipher)
{
    internal const int DefaultPort = 47831;
    internal static SpwLyricsSettings Default => new(false, DefaultPort, null);

    internal SpwLyricsSettings Normalize() =>
        Enabled && Port is >= 1024 and <= 65535 && TokenCipher is { Length: <= 8192 } &&
        TokenCipher.StartsWith(WindowsDataProtector.Prefix, StringComparison.Ordinal) ? this : Default;

    // Bind the grant to its port. Never send a legacy plaintext value, a cookie
    // from another integration, or an old token after a port change.
    private static string Prefix(int port) => FormattableString.Invariant($"spw-lyrics:v1:{port}:");
    private static bool Valid(string token) => token.Length is > 0 and <= 1024 &&
        token.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~' or '+' or '/' or '=');

    internal static SpwLyricsSettings Connect(int port, string token)
    {
        token = token.Trim();
        return port is >= 1024 and <= 65535 && Valid(token) &&
            WindowsDataProtector.Protect(Prefix(port) + token) is { } cipher ? new(true, port, cipher) : Default;
    }

    internal string? ReadToken()
    {
        if (!Normalize().Enabled || WindowsDataProtector.Unprotect(TokenCipher) is not { } value) return null;
        string prefix = Prefix(Port);
        return value.StartsWith(prefix, StringComparison.Ordinal) && Valid(value[prefix.Length..])
            ? value[prefix.Length..] : null;
    }

    public override string ToString() => Enabled ? $"SPW Lyrics ({Port})" : "SPW Lyrics (off)";
}
