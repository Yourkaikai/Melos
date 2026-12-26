using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>
/// 逐字擦亮的纯策略：把播放位置换算成"当前行已唱到哪一段"以及对应的裁剪宽度。
/// Pure policy for syllable highlighting: converts a playback position into how far the active line has been sung and
/// the matching clip width.
///
/// 有逐字时间轴时按音节文本长度加权，擦亮边界刚好落在音节上；只有行级窗口时退化为整行线性推进；两者都没有时
/// 返回 null，调用方不启用高亮层，外观与不启用逐字时完全一致。
/// With a syllable timeline the progress is weighted by syllable text length, so the boundary lands exactly on a syllable;
/// with only a line window it degrades to linear progress across the line; with neither it returns null and the caller
/// keeps the highlight layer off, leaving the appearance exactly as before.
/// </summary>
public static class LyricHighlightPolicy
{
    /// <summary>
    /// 歌词时间轴与擦亮层的呈现决策。时间轴决定长歌词如何滚动，擦亮层只是叠在同一轨迹上的视觉效果；
    /// 因此关闭擦亮不得关闭时间轴或改用另一种滚动方式。
    /// Presentation decision for the lyric timeline and highlight layer. The timeline decides how a long lyric scrolls, while the
    /// highlight is only a visual layer over that same trajectory, so hiding it must not disable the timeline or select another scroll mode.
    /// </summary>
    /// <param name="AdvanceTimeline">是否按歌词时间轴推进。/ Whether the lyric timeline advances.</param>
    /// <param name="ShowHighlight">是否显示擦亮层。/ Whether the highlight layer is shown.</param>
    public readonly record struct PresentationState(bool AdvanceTimeline, bool ShowHighlight);

    /// <summary>
    /// 分别决定时间轴是否推进、擦亮层是否显示。用户开关只参与后者，保证开关前后的滚动轨迹完全相同。
    /// Separately decides whether the timeline advances and whether the highlight layer is shown. The user switch participates only
    /// in the latter, keeping the scrolling trajectory identical on both sides of the switch.
    /// </summary>
    public static PresentationState ResolvePresentationState(
        bool highlightEnabled,
        bool hasCurrentLine,
        bool connected,
        bool playing,
        bool lyricsVisible,
        bool controlVisible,
        bool isAdvancePruned,
        bool highContrast,
        bool useContinuousMotion)
    {
        var advanceTimeline = hasCurrentLine &&
                              connected &&
                              playing &&
                              lyricsVisible &&
                              controlVisible &&
                              !isAdvancePruned &&
                              useContinuousMotion;
        return new PresentationState(
            AdvanceTimeline: advanceTimeline,
            ShowHighlight: advanceTimeline && highlightEnabled && !highContrast);
    }

    /// <summary>
    /// 计算当前行的擦亮进度。
    /// Computes the highlight progress of the active line.
    /// </summary>
    /// <param name="line">当前行 / The active line.</param>
    /// <param name="positionSeconds">播放位置（秒）/ Playback position in seconds.</param>
    /// <param name="lineStartedAt">行切换时刻（UTC）；提供时按 SMTC 轮询延迟补偿行首擦亮偏移。/ When the line started (UTC); when provided, compensates for SMTC poll lag at the line start.</param>
    /// <returns>0 到 1 的进度；该行没有可用窗口时返回 null / Progress between 0 and 1, or null when the line has no usable window.</returns>
    public static double? ResolveProgress(LyricLine line, double positionSeconds, DateTimeOffset lineStartedAt = default)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (!double.IsFinite(positionSeconds))
        {
            return null;
        }

        var words = line.Words;
        int wordCount = words.Count;
        if (wordCount >= 2)
        {
            int usableCount = 0;
            double firstStart = 0;
            double lastEnd = 0;
            double totalCharacters = 0;

            for (int i = 0; i < wordCount; i++)
            {
                var word = words[i];
                if (!IsUsableWord(word))
                {
                    continue;
                }

                if (usableCount == 0)
                {
                    firstStart = word.Start;
                }

                lastEnd = usableCount == 0 ? word.End : Math.Max(lastEnd, word.End);
                totalCharacters += word.Text.Length;
                usableCount++;
            }

            if (usableCount >= 2)
            {
                // 行首保护：当外推位置因 SMTC 快照延迟（通常 240 ms）超过第一音节起始时，
                // 若行切换刚发生（时间窗 ≤ SmtcPollWindowSeconds），将位置钳回到第一音节起始，
                // 保证第一帧始终从 progress=0 起步，避免行首几个字"已唱完"而呈灰白色的问题。
                // Line-start guard: when the extrapolated position overshoots the first syllable's start due to SMTC snapshot lag
                // (typically ~240 ms), and the line switch just happened (within SmtcPollWindowSeconds), clamp the position back so
                // the first frame always starts from progress=0 and the first characters are never already dimmed.
                var effectivePosition = ApplyLineStartGuard(firstStart, line.Start, positionSeconds, lineStartedAt);
                return ResolveWordProgress(words, firstStart, lastEnd, totalCharacters, effectivePosition);
            }
        }

        return ResolveLineProgress(line, positionSeconds);
    }

    /// <summary>
    /// SMTC 轮询窗口（秒）：快照最多延迟这么久才送达；超出这个窗口说明行已经播了一段，无需保护。
    /// SMTC poll window in seconds: the maximum snapshot delivery lag; beyond it the line has been playing long enough that no guard is needed.
    /// </summary>
    private const double SmtcPollWindowSeconds = 0.5;

    private static double ApplyLineStartGuard(
        double firstWordStart,
        double lineStart,
        double positionSeconds,
        DateTimeOffset lineStartedAt)
    {
        // 没有切换时刻信息（默认值）→ 不做任何调整，沿用原有行为。
        // No line-start timestamp provided (default) → no adjustment, preserve existing behaviour.
        if (lineStartedAt == default)
        {
            return positionSeconds;
        }

        // 切换时刻与当前时刻的差值超出轮询窗口 → 行已经稳定播放，不需要保护。
        // The switch happened longer ago than the poll window → the line is well into playback, no guard needed.
        var secondsSinceSwitch = (DateTimeOffset.UtcNow - lineStartedAt).TotalSeconds;
        if (secondsSinceSwitch > SmtcPollWindowSeconds)
        {
            return positionSeconds;
        }

        // Don't turn a first word timestamp into a synthetic seek. Only soften an early, small
        // lead on a line whose first word has already started; leave explicit seeks alone.
        if (firstWordStart > lineStart || positionSeconds <= lineStart ||
            positionSeconds - lineStart > SmtcPollWindowSeconds || secondsSinceSwitch < 0)
            return positionSeconds;
        double mix = Math.Clamp(secondsSinceSwitch / 0.12, 0, 1);
        return positionSeconds - (positionSeconds - lineStart) * (1 - mix);

    }

    /// <summary>
    /// 把进度换算成高亮层的裁剪宽度。
    /// Converts progress into the clip width of the highlight layer.
    /// </summary>
    /// <param name="progress">进度，越界时被夹取 / Progress, clamped into range.</param>
    /// <param name="measuredTextWidth">当前行文本的实测宽度（DIP）/ Measured width of the active line in DIP.</param>
    /// <returns>裁剪宽度（DIP）；无有效宽度时返回 0 / Clip width in DIP, or 0 without a usable width.</returns>
    public static double ResolveClipWidth(double progress, double measuredTextWidth)
    {
        if (!double.IsFinite(measuredTextWidth) || measuredTextWidth <= 0 || !double.IsFinite(progress))
        {
            return 0;
        }

        return Math.Clamp(progress, 0, 1) * measuredTextWidth;
    }

    internal static bool HasWordTiming(LyricLine line)
    {
        var words = line.Words;
        int count = words.Count;
        if (count < 2)
        {
            return false;
        }

        int usable = 0;
        for (int i = 0; i < count; i++)
        {
            if (IsUsableWord(words[i]) && ++usable >= 2)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsUsableWord(LyricWord word) =>
        !string.IsNullOrEmpty(word.Text) && word.End > word.Start;

    private static double? ResolveWordProgress(
        IReadOnlyList<LyricWord> words,
        double firstStart,
        double lastEnd,
        double totalCharacters,
        double positionSeconds)
    {
        if (totalCharacters <= 0)
        {
            return null;
        }

        if (positionSeconds <= firstStart)
        {
            return 0;
        }

        if (positionSeconds >= lastEnd)
        {
            return 1;
        }

        var sungCharacters = 0d;
        int count = words.Count;
        for (int i = 0; i < count; i++)
        {
            var word = words[i];
            if (!IsUsableWord(word))
            {
                continue;
            }

            if (positionSeconds >= word.End)
            {
                sungCharacters += word.Text.Length;
                continue;
            }

            if (positionSeconds > word.Start)
            {
                // 音节内部按时间线性插值：字符数权重让中英文混排的擦亮速度看起来一致。
                // Inside one syllable the progress is interpolated linearly; the character weight keeps the wipe speed
                // consistent between CJK and Latin text.
                sungCharacters += word.Text.Length * (positionSeconds - word.Start) / (word.End - word.Start);
            }

            if (positionSeconds <= word.Start) break;
        }

        return Math.Clamp(sungCharacters / totalCharacters, 0, 1);
    }

    private static double? ResolveLineProgress(LyricLine line, double positionSeconds)
    {
        if (!double.IsFinite(line.Start) || !double.IsFinite(line.End) || line.End <= line.Start)
        {
            return null;
        }

        return Math.Clamp((positionSeconds - line.Start) / (line.End - line.Start), 0, 1);
    }
}
