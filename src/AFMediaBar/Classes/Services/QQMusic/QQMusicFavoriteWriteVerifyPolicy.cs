using System.Text.Json;

namespace AFMediaBar.Classes.Services.QQMusic;

/// <summary>
/// 红心写后读校验的纯策略：签名写通道的应答是加密字节，无法从回包判断落库成败，
/// 必须以只读的 <c>IsSongFanByMid</c>（应答 <c>data.m_fan[mid]=bool</c>）裁决，并带短重试吸收最终一致。
/// Pure policy for heart write-then-read: the signed write channel replies with encrypted bytes so success cannot be
/// judged from the response body; only the read-side <c>IsSongFanByMid</c> (<c>data.m_fan[mid]=bool</c>) may verdict,
/// with short retries to absorb eventual consistency.
/// </summary>
public static class QQMusicFavoriteWriteVerifyPolicy
{
    /// <summary>写后读最大次数（含首次）。Changelog 约定重试两次 = 共 3 次。/ Max post-write reads (including the first). Changelog: two retries → 3 total.</summary>
    public const int MaxVerifyAttempts = 3;

    /// <summary>两次读之间的间隔，给服务端传播留窗。/ Delay between reads so the server can propagate.</summary>
    public static readonly TimeSpan VerifyRetryDelay = TimeSpan.FromMilliseconds(400);

    /// <summary>
    /// 是否还应再读一次：已读次数 &lt; <see cref="MaxVerifyAttempts"/>。
    /// Whether another read should run: attempts so far &lt; <see cref="MaxVerifyAttempts"/>.
    /// </summary>
    public static bool ShouldRetryVerify(int attemptsSoFar) =>
        attemptsSoFar > 0 && attemptsSoFar < MaxVerifyAttempts;

    /// <summary>
    /// 从 IsSongFanByMid 应答根元素取出 mid 对应的红心布尔值。
    /// 结构残缺返回 null（调用方应重试或判失败）；m_fan 在但没有该 mid 视为未红心。
    /// Reads the heart bool for <paramref name="songMid"/> from an IsSongFanByMid root element.
    /// Broken structure returns null (caller retries or fails); m_fan present without the mid means not liked.
    /// </summary>
    public static bool? TryReadFan(JsonElement root, string songMid)
    {
        if (string.IsNullOrEmpty(songMid) || root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!root.TryGetProperty("req", out var req) || req.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!req.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!data.TryGetProperty("m_fan", out var mFan) || mFan.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (mFan.TryGetProperty(songMid, out var direct))
        {
            return ReadBoolish(direct);
        }

        foreach (var property in mFan.EnumerateObject())
        {
            if (string.Equals(property.Name, songMid, StringComparison.OrdinalIgnoreCase))
            {
                return ReadBoolish(property.Value);
            }
        }

        return false;
    }

    /// <summary>
    /// 写后读是否与目标一致：actual 必须有值且等于 expected。
    /// Whether the post-write read matches the target: actual must be present and equal to expected.
    /// </summary>
    public static bool MatchesTarget(bool? actual, bool expected) =>
        actual is { } value && value == expected;

    private static bool? ReadBoolish(JsonElement value)
    {
        try { return DecodeBoolish(value); }
        catch (InvalidOperationException) { return null; }
    }

    private static bool? DecodeBoolish(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number when value.TryGetInt32(out var number) => number != 0,
        JsonValueKind.String when bool.TryParse(value.GetString(), out var parsed) => parsed,
        JsonValueKind.String when value.GetString() is "1" or "true" or "True" => true,
        JsonValueKind.String when value.GetString() is "0" or "false" or "False" => false,
        _ => null
    };
}
