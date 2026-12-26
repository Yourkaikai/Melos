using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>
/// 艺术家分隔符的切分规则：把用户可管理的分隔符列表（支持多字符，如 "feat."）应用到一个复合歌手串上。
/// 全部为纯函数——歌词搜索的降级清洗与 QQ 音乐红心的曲目识别共用这一份规则，"搜到的"与"点到的"才会是同一个歌手。
///
/// 匹配采用 Ordinal 精确比较，是刻意的保守选择：分隔符是用户手输的短串，宽松匹配（忽略大小写）会让
/// 一个手滑的 "X " 吞掉所有含 x 的歌手名；精确匹配下打错的分隔符只会"不生效"，用户能立刻发现并修正。
///
/// The artist-separator split rules: applies the user-managed separator list (multi-character ones such as "feat." included) to a
/// composite artist string. Pure functions only — lyric-search cleaning and the QQ Music heart's track matching share these rules,
/// so "the artist that was searched" and "the artist that receives the heart" stay the same person.
///
/// Matching is exact Ordinal, a deliberately conservative choice: separators are short user-typed strings, and case-insensitive
/// matching would let one accidental "X " swallow every artist name containing an x. With exact matching a mistyped separator just
/// does nothing, which the user notices and fixes immediately.
/// </summary>
public static class ArtistSeparatorPolicy
{
    /// <summary>
    /// 按分隔符列表切分并清洗：逐个分隔符轮番切分（多字符按 Ordinal 精确匹配），段落 trim、空段丢弃。
    /// Splits and cleans by the separator list: one separator after another (multi-character, exact Ordinal), trimming segments
    /// and dropping empty ones.
    /// </summary>
    /// <param name="value">复合歌手串，如 "A feat. B / C"。/ A composite artist string such as "A feat. B / C".</param>
    /// <param name="separators">用户配置的分隔符；null 或空表返回原串的单段切分。/ The configured separators; null or empty yields the value as a single segment.</param>
    /// <returns>切分后的歌手段（非空、已 trim）。/ The artist segments (non-empty, trimmed).</returns>
    public static string[] Split(string? value, IReadOnlyList<string>? separators)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }

        if (separators is not { Count: > 0 })
        {
            return [value.Trim()];
        }

        // 轮番切分而不是一次正则：分隔符是字面量，任何字符（包括正则元字符）都必须按字面生效。
        // Split round-robin instead of one regex: separators are literals, and every character — regex metacharacters included —
        // must work literally.
        var segments = new List<string> { value.Replace('，', ',').Replace('／', '/').Replace('；', ';').Replace('＆', '&') };
        foreach (var separator in separators)
        {
            if (string.IsNullOrEmpty(separator))
            {
                continue;
            }

            var next = new List<string>(segments.Count);
            foreach (var segment in segments)
            {
                next.AddRange(segment.Split(separator.Replace('，', ',').Replace('／', '/').Replace('；', ';').Replace('＆', '&'), StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }

            segments = next;
        }

        return segments
            .Where(static segment => segment.Length > 0)
            .ToArray();
    }

    /// <summary>
    /// 取主歌手：切分后的第一段；无分隔符命中时整段（trim 后）就是主歌手。
    /// Extracts the primary artist: the first segment; without a separator hit the whole trimmed value is the primary.
    /// </summary>
    public static string PrimaryArtist(string? value, IReadOnlyList<string>? separators)
    {
        var segments = Split(value, separators);
        return segments.Length > 0 ? segments[0] : string.Empty;
    }
}
