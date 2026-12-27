using System.Buffers;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>
/// 歌词占位文本的识别：来源用一行字表示"这首歌没有歌词"，那种行不是歌词，不能占着静置层的歌词位置。
/// Recognition of placeholder lyric text: a source sometimes answers with a single line that means "this song has no lyrics",
/// and such a line is not a lyric and must not take up the rest layer's lyric slot.
///
/// 实测（2026-09-17）：网易云两个端点在无词曲目上都返回 `[00:00.00]暂无歌词`，它会带着时间戳通过解析，于是静置层会把它
/// 当成唯一一句歌词显示出来。识别按标记词做，并要求整行就是一个标记（去掉空白与首尾标点后相等），或整行很短且含有标记：
/// 真正的歌词偶尔也会出现"歌词"二字，但不会短到只剩一句"暂无歌词"。
/// Measured on 2026-09-17: both NetEase endpoints answer `[00:00.00]暂无歌词` for a track without lyrics, which passes parsing
/// with a timestamp and would then be shown as the only lyric line. Detection works on marker phrases and requires either that
/// the whole line is one marker (equal after whitespace and edge punctuation are removed) or that a short line contains one:
/// real lyrics may mention the word "歌词", but never as a line as short as "暂无歌词".
/// </summary>
public static class LyricPlaceholderPolicy
{
    /// <summary>整行含有标记词时允许的最大长度（字符）；超过它的行不再按占位文本处理。
    /// Maximum length in characters for a line containing a marker to still count as a placeholder; longer lines are left alone.</summary>
    public const int MaximumContainedMarkerLength = 24;

    private static readonly string[] Markers =
    [
        "暂无歌词",
        "暫無歌詞",
        "暂无歌词。",
        "该歌曲暂无歌词",
        "該歌曲暫無歌詞",
        "此歌曲暂无歌词",
        "歌词加载中",
        "歌詞載入中",
        "歌词制作中",
        "純音樂，請欣賞",
        "纯音乐，请欣赏",
        "纯音乐请欣赏",
        "纯音乐请您欣赏",
        "純音樂請您欣賞",
        "此歌曲为没有填词的纯音乐",
        "此歌曲為沒有填詞的純音樂",
        "instrumental",
        "no lyrics",
        "lyrics not available",
        "no lyrics available",
        "lyrics unavailable"
    ];

    private static readonly char[] EdgeTrimChars =
    [
        '（', '）', '(', ')', '[', ']', '【', '】', '《', '》',
        '，', ',', '。', '.', '、', '~', '～', '-', '—', ':', '：', ';', '；', '!', '！', '♪', '♫'
    ];

    private static readonly string[] NormalizedMarkers = BuildNormalizedMarkers();

    /// <summary>
    /// 判断一行文本是否为"没有歌词"的占位。
    /// Decides whether one line of text is a "no lyrics" placeholder.
    /// </summary>
    /// <param name="text">行文本 / Line text.</param>
    /// <returns>是占位文本时为 true / True when the text is a placeholder.</returns>
    public static bool IsPlaceholder(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var normalized = Normalize(text);
        if (normalized.Length == 0)
        {
            return true;
        }

        for (int i = 0; i < NormalizedMarkers.Length; i++)
        {
            if (normalized.Equals(NormalizedMarkers[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (normalized.Length > MaximumContainedMarkerLength)
        {
            return false;
        }

        for (int i = 0; i < NormalizedMarkers.Length; i++)
        {
            if (!char.IsAsciiLetter(NormalizedMarkers[i][0]) &&
                normalized.Contains(NormalizedMarkers[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string[] BuildNormalizedMarkers()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>(Markers.Length);
        for (int i = 0; i < Markers.Length; i++)
        {
            var normalized = Normalize(Markers[i]);
            if (normalized.Length > 0 && seen.Add(normalized))
                list.Add(normalized);
        }
        return [.. list];
    }

    /// <summary>
    /// 去掉空白与首尾标点，便于按内容比较。
    /// Removes whitespace and edge punctuation so the comparison is about content.
    /// </summary>
    private static string Normalize(string text)
    {
        text = TrackText.Clean(text);
        var span = text.AsSpan().Trim().Trim(EdgeTrimChars).Trim();
        if (span.IsEmpty)
            return string.Empty;

        int wsIndex = span.IndexOfAny(" \u3000\t，,、！!♪♫\u200b\uFEFF\u2060");
        if (wsIndex < 0)
            return span.Length == text.Length ? text : span.ToString();

        int kept = 0;
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i] is not (' ' or '\u3000' or '\t' or '，' or ',' or '、' or '！' or '!' or '♪' or '♫' or '\u200b' or '\uFEFF' or '\u2060'))
                kept++;
        }

        if (kept == 0)
            return string.Empty;

        char[]? rented = null;
        Span<char> buffer = kept <= 128
            ? stackalloc char[kept]
            : (rented = ArrayPool<char>.Shared.Rent(kept)).AsSpan(0, kept);
        try
        {
            int write = 0;
            for (int i = 0; i < span.Length; i++)
            {
                char ch = span[i];
                if (ch is not (' ' or '\u3000' or '\t' or '，' or ',' or '、' or '！' or '!' or '♪' or '♫' or '\u200b' or '\uFEFF' or '\u2060'))
                    buffer[write++] = ch;
            }

            return buffer.Trim().ToString();
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented);
        }
    }
}
