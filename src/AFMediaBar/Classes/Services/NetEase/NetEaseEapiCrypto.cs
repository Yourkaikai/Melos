using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace AFMediaBar.Classes.Services.NetEaseMusic;

/// <summary>
/// 网易云音乐桌面客户端原生 EAPI 加密与请求头构造器（纯内置加密，无第三方依赖）。
/// Native desktop EAPI cipher and PC header builder for NetEase Cloud Music (built-in cryptography only).
/// </summary>
public static class NetEaseEapiCrypto
{
    private static readonly byte[] EapiKey = Encoding.ASCII.GetBytes("e82ckenh8dichen8");
    internal const string PcAppVersion = "3.1.41.205564";
    internal const string PcOsVersion = "Microsoft-Windows-10-Professional-build-22631-64bit";
    internal const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    /// <summary>
    /// 按网易云 EAPI 规范加密业务路径与 JSON 载荷，返回大写十六进制 <c>params</c> 字符串。
    /// Encrypts an API path and JSON payload using NetEase's EAPI scheme, returning the uppercase hex <c>params</c> string.
    /// </summary>
    public static string EncryptParams(string apiPath, string jsonPayload)
    {
        var digestInput = $"nobody{apiPath}use{jsonPayload}md5forencrypt";
        var md5Hex = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(digestInput))).ToLowerInvariant();
        var plain = $"{apiPath}-36cd479b6b5-{jsonPayload}-36cd479b6b5-{md5Hex}";

        using var aes = Aes.Create();
        aes.Key = EapiKey;
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.PKCS7;
        using var encryptor = aes.CreateEncryptor();
        var plainBytes = Encoding.UTF8.GetBytes(plain);
        var cipherBytes = encryptor.TransformFinalBlock(plainBytes, 0, plainBytes.Length);
        return Convert.ToHexString(cipherBytes);
    }

    /// <summary>构造 EAPI 内嵌 <c>header</c> JSON 字段字符串。/ Builds the embedded EAPI <c>header</c> JSON string.</summary>
    public static string BuildHeaderJson(string? requestId = null)
    {
        var reqId = string.IsNullOrEmpty(requestId)
            ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)
            : requestId;
        return $"{{\"os\":\"pc\",\"appver\":\"{PcAppVersion}\",\"osver\":\"{PcOsVersion}\",\"channel\":\"netease\",\"requestId\":\"{reqId}\"}}";
    }

    /// <summary>
    /// 构造带 PC 客户端指纹的 Cookie 头，用于避免网易云无 PC 头请求触发 -460 风控。
    /// Builds a Cookie header with PC client markers to avoid NetEase's -460 risk-control rejection on bare requests.
    /// </summary>
    public static string BuildPcCookieHeader(string? musicU, string? csrf = null)
    {
        var parts = new List<string>(6)
        {
            "os=pc",
            $"appver={PcAppVersion}",
            $"osver={PcOsVersion}",
            "channel=netease"
        };
        if (!string.IsNullOrWhiteSpace(musicU))
        {
            parts.Add($"MUSIC_U={musicU.Trim()}");
        }
        if (!string.IsNullOrWhiteSpace(csrf))
        {
            parts.Add($"__csrf={csrf.Trim()}");
        }
        return string.Join("; ", parts);
    }
}
