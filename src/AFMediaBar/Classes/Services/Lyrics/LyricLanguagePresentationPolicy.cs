using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>
/// 经过歌词语言模式解析后的单行呈现内容（主行文本、副行文本与对应的时间轴对象）。
/// Resolved lyric line presentation content (primary text, secondary text, and matching timing line) for a language mode.
/// </summary>
/// <param name="PrimaryText">主唱行显示的文本。/ Text displayed on the primary lyric line.</param>
/// <param name="SecondaryText">双语副行显示的译文或音译（非双语模式或无副行时为空）。/ Secondary translation or romanization text (empty when hidden or absent).</param>
/// <param name="TimingLine">供逐字/行级高亮使用的时间轴对象（译文置顶时自动退化为行级时间轴，避免与原文音节错位）。/ Timing line for highlight sweep (falls back to line-level timing when translation replaces original text).</param>
/// <param name="UsedTranslationAsPrimary">主行是否使用了译文替代原文。/ Whether the translation replaced the original text as the primary line.</param>
public readonly record struct LyricDisplayContent(
    string PrimaryText,
    string SecondaryText,
    LyricLine? TimingLine,
    bool UsedTranslationAsPrimary);

/// <summary>
/// 根据显示区域选择歌词语言，并保留主行对应的时间轴。
/// Selects the lyric language for each surface and keeps timing aligned with the primary line.
/// </summary>
public static class LyricLanguagePresentationPolicy
{
    // 只有任务栏胶囊用译文替换原文。卡片和灵动岛保留原文时间轴与双语副行。
    // Only the taskbar capsule replaces the original. Cards and the island retain original timing and bilingual rows.
    internal static LyricsLanguageMode OutsideCapsule(LyricsLanguageMode mode) =>
        mode == LyricsLanguageMode.TranslationFirst ? LyricsLanguageMode.Bilingual : mode;

    // Only compare two readings of the same Han line. Keep the source text intact,
    // including tones when no matching plain reading exists.
    internal static bool PreferPlainReading(string original, string numbered, string plain)
    {
        if (plain.Length == 0 || !numbered.AsSpan().ContainsAnyInRange('1', '6')) return false;
        int count = 0;
        foreach (char c in original)
        {
            if (c is >= '\u3400' and <= '\u9fff') count++;
            else if (!char.IsWhiteSpace(c) && !char.IsPunctuation(c)) return false;
        }
        return count >= 2 && MatchesReading(numbered, true, count) && MatchesReading(plain, false, count);

        static bool MatchesReading(ReadOnlySpan<char> text, bool toned, int remaining)
        {
            foreach (var part in text.SplitAny(" \t\r\n,.;:!?，。；：！？、…-"))
            {
                var token = text[part];
                if (token.IsEmpty) continue;
                if (toned)
                {
                    if (token[^1] is < '1' or > '6') return false;
                    token = token[..^1];
                }
                if (--remaining < 0 || token.Length is 0 or > 7 ||
                    (!token.ContainsAny("aeiouyAEIOUY") && !token.Equals("ng", StringComparison.OrdinalIgnoreCase) &&
                     !token.Equals("m", StringComparison.OrdinalIgnoreCase))) return false;
                foreach (char c in token)
                    if (!char.IsAsciiLetter(c)) return false;
            }
            return remaining == 0;
        }
    }

    /// <summary>
    /// 按给定语言模式解析单句歌词的主行文本、副行文本与高亮时间轴。
    /// Resolves the primary text, secondary text, and highlight timing line for one lyric line under the given language mode.
    /// </summary>
    /// <param name="line">原始歌词行；为 null 时返回空内容。/ Source lyric line, or null for empty content.</param>
    /// <param name="mode">当前歌词语言模式。/ Active lyric language display mode.</param>
    /// <returns>可直接呈现的解析结果。/ Presentation-ready resolved content.</returns>
    public static LyricDisplayContent ResolveLine(LyricLine? line, LyricsLanguageMode mode)
    {
        if (line is null)
            return new LyricDisplayContent(string.Empty, string.Empty, null, UsedTranslationAsPrimary: false);

        string original = line.Text?.Trim() ?? string.Empty;
        string translation = LyricsTextParser.CleanSecondaryLyricText(line.Translation) ?? string.Empty;
        string romanization = LyricsTextParser.CleanSecondaryLyricText(line.Romanization) ?? string.Empty;

        switch (mode)
        {
            case LyricsLanguageMode.OriginalOnly:
                return new LyricDisplayContent(original, string.Empty, line, UsedTranslationAsPrimary: false);

            case LyricsLanguageMode.TranslationFirst:
                if (!string.IsNullOrEmpty(translation))
                {
                    var timingLine = string.Equals(translation, original, StringComparison.Ordinal)
                        ? line
                        : new LyricLine(line.Start, line.End, translation)
                            { HasExplicitEnd = line.HasExplicitEnd, IsBackground = line.IsBackground };
                    return new LyricDisplayContent(translation, string.Empty, timingLine, UsedTranslationAsPrimary: true);
                }
                return new LyricDisplayContent(original, string.Empty, line, UsedTranslationAsPrimary: false);

            case LyricsLanguageMode.Bilingual:
            default:
            {
                string secondary = translation.Length > 0 && translation != original ? translation : romanization;
                if (secondary == translation && PreferPlainReading(original, translation, romanization))
                    secondary = romanization;
                if (string.Equals(secondary, original, StringComparison.Ordinal))
                    secondary = string.Empty;
                return new LyricDisplayContent(original, secondary, line, UsedTranslationAsPrimary: false);
            }
        }
    }

    /// <summary>
    /// 解析下一句在任务栏胶囊行内预告中应展示的文本；关闭预告或无下一句时返回空串。
    /// Resolves the inline next-line preview text for the taskbar capsule, returning empty when preview is disabled or absent.
    /// </summary>
    /// <param name="nextLine">下一句歌词对象。/ Upcoming lyric line.</param>
    /// <param name="mode">当前歌词语言模式。/ Active lyric language display mode.</param>
    /// <param name="previewEnabled">是否启用任务栏胶囊下句预告。/ Whether taskbar capsule next-line preview is enabled.</param>
    /// <returns>预告文本。/ Resolved preview text.</returns>
    public static string ResolveCapsuleNextPreview(LyricLine? nextLine, LyricsLanguageMode mode, bool previewEnabled)
    {
        if (!previewEnabled || nextLine is null)
            return string.Empty;

        return ResolveLine(nextLine, mode).PrimaryText;
    }
}
