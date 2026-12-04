using System.Security.Cryptography;
using System.Text;

namespace AFMediaBar.Classes.Services.QQMusic;

/// <summary>
/// QQ 音乐 musics.fcg 网关的 zzc 请求签名（移植自社区开源实现，与网页版播放器同一算法）。
///
/// 为什么写入必须走它：写模块在无签名通道上一律返回 80105——与 Cookie 无关（网页版自己签发的
/// Cookie 同样被拒），是网关对写操作的传输层要求；实测 `musics.fcg?sign=zzc…` 携带与
/// `musicu.fcg` 相同的明文 JSON body 即可真实落库（应答是加密的、不可解析，写没写成功由
/// 读接口裁决，见 <see cref="QQMusicFavoriteService"/> 的写后读校验）。
///
/// 算法：SHA1(UTF-8 payload) 大写十六进制 → 7 个散位字符 + 8 个散位字符 + 20 字节扰动异或的
/// Base64（剥掉 / \ + =）+ 8 个散位字符，前缀 zzc，整体小写。
/// The zzc request signature for the musics.fcg gateway (ported from the community open-source implementation, the same
/// algorithm the web player uses).
///
/// Why writes need it: write modules on the unsigned channel always answer 80105 — unrelated to the cookie (the web's own
/// freshly-issued cookie is rejected too); it is the gateway's transport-level requirement for writes. Verified empirically:
/// `musics.fcg?sign=zzc…` carrying the same plaintext JSON body as musicu.fcg really lands the write (the reply is encrypted and
/// unparsable, so whether the write landed is decided by the read-back check — see the write-then-verify flow in
/// <see cref="QQMusicFavoriteService"/>).
///
/// Algorithm: SHA1(UTF-8 payload) as upper-case hex → 7 picked digits + a 20-byte XOR-scrambled Base64 (stripped of / \ + =)
/// + 8 picked digits, prefixed zzc, all lower-cased.
/// </summary>
public static class QQMusicRequestSigner
{
    private static readonly int[] Part1Indexes = [23, 14, 6, 36, 16, 7, 19];
    private static readonly int[] Part2Indexes = [16, 1, 32, 12, 19, 27, 8, 5];
    private static readonly int[] ScrambleValues = [89, 39, 179, 150, 218, 82, 58, 252, 177, 52, 186, 123, 120, 64, 242, 133, 143, 161, 121, 179];

    /// <summary>计算 payload 的 zzc 签名。/ Computes the zzc signature of the payload.</summary>
    /// <param name="payload">请求体原文（签名必须覆盖逐字节发出的同一字符串）。/ The exact request body — the signature has to cover the very string that goes on the wire.</param>
    public static string ZzcSign(string payload)
    {
        var digest = SHA1.HashData(Encoding.UTF8.GetBytes(payload));
        var hex = Convert.ToHexString(digest); // 大写十六进制 / upper-case hex

        var part1 = Pick(hex, Part1Indexes);
        var part2 = Pick(hex, Part2Indexes);

        // 扰动异或：20 个固定值逐字节异或散列，Base64 后剥掉 URL 不友好的字符——网页版同款处理。
        // XOR scramble: 20 fixed values XOR the digest bytes, Base64 with URL-hostile characters stripped — same as the web.
        var scrambled = new byte[ScrambleValues.Length];
        for (var i = 0; i < ScrambleValues.Length; i++)
        {
            scrambled[i] = (byte)(ScrambleValues[i] ^ Convert.ToByte(hex.Substring(i * 2, 2), 16));
        }

        var part3 = Convert.ToBase64String(scrambled)
            .Replace("/", string.Empty)
            .Replace("+", string.Empty)
            .Replace("=", string.Empty);

        return $"zzc{part1}{part3}{part2}".ToLowerInvariant();
    }

    private static string Pick(string hex, int[] indexes)
    {
        var chars = new char[indexes.Length];
        for (var i = 0; i < indexes.Length; i++)
        {
            chars[i] = hex[indexes[i]];
        }

        return new string(chars);
    }
}
