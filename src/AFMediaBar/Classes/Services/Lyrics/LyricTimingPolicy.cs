using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>
/// 解析阶段的行草稿：结束时间可以缺失，由 <see cref="LyricTimingPolicy"/> 统一补齐。
/// A parsed line draft whose end time may be absent; <see cref="LyricTimingPolicy"/> completes it uniformly.
/// </summary>
/// <param name="Start">起始秒数 / Start in seconds.</param>
/// <param name="End">结束秒数，缺失为 null / End in seconds, null when the source has none.</param>
/// <param name="Text">行文本 / Line text.</param>
public readonly record struct LyricLineDraft(
    double Start,
    double? End,
    string Text,
    IReadOnlyList<LyricWord>? Words = null,
    string? Translation = null,
    string? Romanization = null,
    bool IsBackground = false);

/// <summary>
/// 把行草稿规范化为可直接呈现的行集合：排序、补齐结束时间、把音节夹进行窗口。
/// Normalizes line drafts into renderable lines: sorted, with completed end times and syllables clamped into the window.
///
/// 结束时间缺失时取下一行起点（最后一行取曲目时长，仍不可用时取固定的尾部时长），这样"当前行"永远有一个有限窗口。
/// A missing end falls back to the next line's start, the track duration for the last line, and finally a fixed tail,
/// so the active line always has a finite window.
/// </summary>
public static class LyricTimingPolicy
{
    private static readonly HashSet<string> GenericAumidAppIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "App", "Application", "Main", "Player", "Music", "Default"
    };

    /// <summary>
    /// 把 SMTC 来源标识（或显示名称）规范化为稳定的播放器默认校准键（大小写不敏感、跨路径/跨版本一致）。
    /// Normalizes an SMTC source identifier (or fallback display name) into a stable, case-insensitive player key for default lyric timing offsets.
    /// </summary>
    public static string? CreatePlayerKey(string? sourceId, string? sourceDisplayName = null)
    {
        var raw = sourceId?.Trim();
        if (!string.IsNullOrEmpty(raw))
        {
            if (MediaSourceKindPolicy.TryResolveCanonicalFamily(raw) is { Length: > 0 } canonical)
                return canonical;

            if (raw.Contains("spotify", StringComparison.OrdinalIgnoreCase))
                return "spotify";

            if (MediaSourceKindPolicy.GetBrowserFamily(raw) is { Length: > 0 } browser)
                return string.Equals(browser, "microsoftedge", StringComparison.OrdinalIgnoreCase) ? "msedge" : browser;

            var normalized = NormalizeRawPlayerId(raw);
            if (!string.IsNullOrEmpty(normalized))
                return normalized;
        }

        var fallback = sourceDisplayName?.Trim();
        return string.IsNullOrEmpty(fallback) ? null : fallback.ToLowerInvariant();
    }

    internal static string NormalizeRawPlayerId(string value, bool preserveCase = false)
    {
        var candidate = value;
        int bangIndex = candidate.LastIndexOf('!');
        if (bangIndex >= 0 && bangIndex < candidate.Length - 1)
        {
            var appId = candidate[(bangIndex + 1)..].Trim();
            candidate = string.IsNullOrEmpty(appId) || GenericAumidAppIds.Contains(appId)
                ? candidate[..bangIndex]
                : appId;
        }

        int slashIndex = candidate.LastIndexOfAny(['\\', '/']);
        if (slashIndex >= 0 && slashIndex < candidate.Length - 1)
            candidate = candidate[(slashIndex + 1)..];

        if (candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            candidate.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            candidate = candidate[..^4];
        }

        int underscoreIndex = candidate.IndexOf('_');
        if (underscoreIndex > 0)
        {
            var suffix = candidate[(underscoreIndex + 1)..];
            if (suffix.Length >= 8 && suffix.All(char.IsLetterOrDigit))
                candidate = candidate[..underscoreIndex];
        }

        return preserveCase ? candidate.Trim() : candidate.Trim().ToLowerInvariant();
    }

    /// <summary>
    /// 按“播放器默认偏移 + 单曲相对增量”计算最终生效偏移，并夹取至合法区间（单位：十分之一秒）。
    /// Computes the effective lyric timing offset from the player default and per-track delta, clamped to the valid range (tenths of a second).
    /// </summary>
    public static int ResolveEffectiveOffsetTenths(int trackDeltaTenths, int playerDefaultTenths) =>
        LyricTimingAdjustment.Normalize(playerDefaultTenths + trackDeltaTenths);

    /// <summary>
    /// 从当前设置中解析指定曲目与播放器的生效歌词偏移（单位：十分之一秒）。
    /// Resolves the effective lyric timing offset (in tenths of a second) for a track and player from current settings.
    /// </summary>
    public static int ResolveEffectiveOffsetTenths(string? trackKey, string? sourceId, string? sourceDisplayName = null)
    {
        var playerKey = CreatePlayerKey(sourceId, sourceDisplayName);
        int playerDefault = SettingsManager.GetPlayerLyricTimingOffset(playerKey);
        int trackDelta = string.IsNullOrWhiteSpace(trackKey) ? 0 : SettingsManager.GetLyricTimingOffset(trackKey);
        return ResolveEffectiveOffsetTenths(trackDelta, playerDefault);
    }

    /// <summary>
    /// 计算为达到目标生效偏移所需写入单曲字典的相对增量（单位：十分之一秒）。
    /// Computes the per-track delta required to achieve the desired effective offset on top of the active player default.
    /// </summary>
    public static int ComputeTrackDeltaTenths(int desiredEffectiveTenths, int playerDefaultTenths) =>
        LyricTimingAdjustment.Normalize(desiredEffectiveTenths) - LyricTimingAdjustment.Normalize(playerDefaultTenths);

    /// <summary>
    /// 为当前曲目应用目标生效偏移：保持播放器默认不变，只调整单曲相对增量；返回实际生效偏移。
    /// Applies a desired effective offset to a track by storing its delta relative to the active player default. Returns the resulting effective offset.
    /// </summary>
    public static int ApplyTrackEffectiveOffset(string trackKey, string? playerKey, int desiredEffectiveTenths)
    {
        if (string.IsNullOrWhiteSpace(trackKey))
            return 0;

        int playerDefault = SettingsManager.GetPlayerLyricTimingOffset(playerKey);
        int delta = ComputeTrackDeltaTenths(desiredEffectiveTenths, playerDefault);
        SettingsManager.SetLyricTimingOffset(trackKey, delta);
        return ResolveEffectiveOffsetTenths(SettingsManager.GetLyricTimingOffset(trackKey), playerDefault);
    }

    /// <summary>
    /// 将当前生效偏移保存为播放器默认值，并清空本曲相对增量，使本曲与后续新曲无缝保持同一偏移。
    /// Saves the effective offset as the player's default and clears the current track's delta so playback stays seamless.
    /// </summary>
    public static int SaveAsPlayerDefault(string? trackKey, string? playerKey, int effectiveTenths)
    {
        if (string.IsNullOrWhiteSpace(playerKey))
            return string.IsNullOrWhiteSpace(trackKey) ? 0 : SettingsManager.GetLyricTimingOffset(trackKey);

        int normalized = LyricTimingAdjustment.Normalize(effectiveTenths);
        SettingsManager.Current.SetPlayerLyricTimingOffset(playerKey, normalized, clearTrackKey: trackKey);
        return ResolveEffectiveOffsetTenths(
            string.IsNullOrWhiteSpace(trackKey) ? 0 : SettingsManager.GetLyricTimingOffset(trackKey),
            SettingsManager.GetPlayerLyricTimingOffset(playerKey));
    }

    /// <summary>
    /// 清除播放器默认偏移并返回当前曲目在清除后的生效偏移；若当前曲目此前恰好以相反增量抵消该默认值回到 0.0 秒，则一并清除该抵消增量。
    /// Clears the player's default lyric timing offset and returns the track's resulting effective offset, removing an exact zeroing cancellation delta if present.
    /// </summary>
    public static int ClearPlayerDefault(string? trackKey, string? playerKey)
    {
        int previousDefault = SettingsManager.GetPlayerLyricTimingOffset(playerKey);
        if (!string.IsNullOrWhiteSpace(playerKey))
        {
            bool cancelsDefault = !string.IsNullOrWhiteSpace(trackKey) && previousDefault != 0 &&
                SettingsManager.GetLyricTimingOffset(trackKey) == -previousDefault;
            SettingsManager.Current.SetPlayerLyricTimingOffset(playerKey, 0, clearTrackKey: cancelsDefault ? trackKey : null);
        }

        return ResolveEffectiveOffsetTenths(
            string.IsNullOrWhiteSpace(trackKey) ? 0 : SettingsManager.GetLyricTimingOffset(trackKey),
            0);
    }

    /// <summary>
    /// 执行重置语义：若本曲存在相对增量则先清除单曲增量回到播放器默认；若已与非零播放器默认一致则清除播放器默认回到原始时间。
    /// Resets timing: clears a per-track delta back to the player default first; if already at a non-zero player default, clears the player default back to zero.
    /// </summary>
    public static int ResetTrackOrPlayerOffset(string trackKey, string? playerKey)
    {
        if (string.IsNullOrWhiteSpace(trackKey))
            return 0;

        int trackDelta = SettingsManager.GetLyricTimingOffset(trackKey);
        if (trackDelta != 0)
        {
            SettingsManager.SetLyricTimingOffset(trackKey, 0);
            return ResolveEffectiveOffsetTenths(0, SettingsManager.GetPlayerLyricTimingOffset(playerKey));
        }

        if (!string.IsNullOrWhiteSpace(playerKey) && SettingsManager.GetPlayerLyricTimingOffset(playerKey) != 0)
            SettingsManager.SetPlayerLyricTimingOffset(playerKey, 0);

        return 0;
    }

    internal static LyricsResult WithDisplayOffset(LyricsResult source, int offsetTenths) =>
        WithAdvanceSeconds(source, offsetTenths / 10d);

    internal static LyricsResult WithAdvanceSeconds(LyricsResult source, double advance)
    {
        if (advance == 0)
            return source;

        // Keep timings before audio zero intact so the opening syllable can already be partly sung.
        var sourceLines = source.Document.Lines;
        var lines = new LyricLine[sourceLines.Count];
        for (int i = 0; i < sourceLines.Count; i++)
        {
            var line = sourceLines[i];
            IReadOnlyList<LyricWord> shiftedWords;
            if (line.Words.Count == 0)
            {
                shiftedWords = line.Words;
            }
            else
            {
                var srcWords = line.Words;
                var dstWords = new LyricWord[srcWords.Count];
                for (int w = 0; w < srcWords.Count; w++)
                {
                    var word = srcWords[w];
                    dstWords[w] = word with { Start = word.Start - advance, End = word.End - advance };
                }
                shiftedWords = dstWords;
            }

            lines[i] = new LyricLine(line.Start - advance, line.End - advance, line.Text)
            {
                HasExplicitEnd = line.HasExplicitEnd,
                Words = shiftedWords,
                Translation = line.Translation,
                Romanization = line.Romanization,
                IsBackground = line.IsBackground
            };
        }

        return source with { Document = source.Document with { Lines = lines } };
    }

    /// <summary>末行既没有结束时间也没有曲目时长时使用的尾部时长（秒）。
    /// Tail length in seconds used when the last line has neither an end time nor a track duration.</summary>
    public const double DefaultTailSeconds = 5;

    /// <summary>
    /// 规范化行草稿。
    /// Normalizes line drafts.
    /// </summary>
    /// <param name="drafts">解析得到的行草稿 / Line drafts produced by the parser.</param>
    /// <param name="durationSeconds">曲目时长（秒），未知时传 0 或非有限值 / Track duration in seconds; pass 0 or a non-finite value when unknown.</param>
    /// <returns>按起始时间升序排列、结束时间已补齐的行集合 / Lines ordered by start time with completed end times.</returns>
    public static IReadOnlyList<LyricLine> Resolve(IReadOnlyList<LyricLineDraft> drafts, double durationSeconds)
    {
        if (drafts.Count == 0)
        {
            return [];
        }

        var trackDuration = double.IsFinite(durationSeconds) && durationSeconds > 0 ? durationSeconds : 0;

        // 空白行不占呈现位置，但它仍参与了下一行起点的计算，因此只在这里丢弃，不参与"结束时间补齐"之外的处理。
        // Blank lines take no display slot, yet they still take part in the next-line start that completes the timing.
        var ordered = new List<LyricLineDraft>(drafts.Count);
        bool alreadySorted = true;
        double previousStart = double.NegativeInfinity;
        for (int i = 0; i < drafts.Count; i++)
        {
            var draft = drafts[i];
            if (!double.IsFinite(draft.Start)) continue;
            if (draft.Start < previousStart) alreadySorted = false;
            previousStart = draft.Start;
            ordered.Add(draft);
        }
        if (ordered.Count == 0)
        {
            return [];
        }
        if (!alreadySorted)
        {
            ordered = ordered.OrderBy(static draft => draft.Start).ToList();
        }

        var lines = new List<LyricLine>(ordered.Count);
        int nextIndex = 0, nextLead = 0;
        for (var i = 0; i < ordered.Count; i++)
        {
            var draft = ordered[i];
            if (string.IsNullOrWhiteSpace(draft.Text)) continue;
            var start = draft.Start;
            while (nextIndex < ordered.Count && ordered[nextIndex].Start <= start) nextIndex++;
            nextLead = Math.Max(nextLead, nextIndex);
            while (nextLead < ordered.Count && ordered[nextLead].IsBackground) nextLead++;
            int boundary = draft.IsBackground ? nextIndex : nextLead;
            var end = draft.End.GetValueOrDefault(double.NaN);
            bool explicitEnd = double.IsFinite(end) && end > start;
            if (!explicitEnd)
            {
                end = trackDuration > start ? trackDuration : start + DefaultTailSeconds;
                if (boundary < ordered.Count) end = ordered[boundary].Start;
            }
            lines.Add(new LyricLine(start, end, draft.Text.Trim())
            {
                HasExplicitEnd = explicitEnd || (boundary < ordered.Count && string.IsNullOrWhiteSpace(ordered[boundary].Text)),
                Words = ClampWords(draft.Words, start, end, draft.Text.Trim()),
                Translation = string.IsNullOrWhiteSpace(draft.Translation) ? null : draft.Translation.Trim(),
                Romanization = string.IsNullOrWhiteSpace(draft.Romanization) ? null : draft.Romanization.Trim(),
                IsBackground = draft.IsBackground
            });
        }

        return lines;
    }

    private static IReadOnlyList<LyricWord> ClampWords(IReadOnlyList<LyricWord>? words, double start, double end, string text)
    {
        if (words is not { Count: > 0 })
        {
            return [];
        }

        var ordered = new List<LyricWord>(words.Count);
        int cursor = 0;
        double previousStart = double.NegativeInfinity;
        for (int i = 0; i < words.Count; i++)
        {
            var word = words[i];
            if (string.IsNullOrEmpty(word.Text) || !double.IsFinite(word.Start) || !double.IsFinite(word.End))
                continue;
            // Consume the text of invalid syllables as well. A later occurrence
            // then keeps its own character range even when the first cue is gone.
            var token = word.Text.Trim();
            int offsetInText = token.Length == 0 ? -1 : text.IndexOf(token, cursor, StringComparison.Ordinal);
            if (offsetInText >= 0) cursor = offsetInText + token.Length;
            if (word.End <= word.Start) continue;
            var onset = Math.Max(previousStart, word.Start);
            previousStart = onset;
            ordered.Add(word with { Start = onset, End = Math.Max(onset + .001, word.End),
                TextStart = offsetInText < 0 ? null : offsetInText });
        }
        if (ordered.Count == 0)
        {
            return [];
        }

        // QRC 一类的逐字文本把音节时间写成相对行起的偏移：整条音节时间轴落在行起之前且自身有长度时，
        // 按相对偏移还原，否则音节会被夹成零长度而丢掉逐字信息。
        // Some syllable formats (QRC among them) write syllable times as offsets from the line start: when the whole
        // timeline sits before the line start yet has a positive span, it is restored as relative offsets, otherwise
        // clamping would collapse every syllable to zero length and lose the per-syllable information.
        // A relative timeline may run past the absolute start of an early line.
        // Only re-anchor in that case if the first word starts at zero and the span fits.
        var maxEnd = ordered.Max(static w => w.End);
        var offset = ordered[0].Start >= 0 && ordered[0].Start < start &&
            (maxEnd <= start || ordered[0].Start == 0 && maxEnd <= end - start + 0.001) ? start : 0d;

        var clamped = new List<LyricWord>(ordered.Count);
        foreach (var word in ordered)
        {
            var wordStart = Math.Max(start, Math.Min(end, word.Start + offset));
            var wordEnd = Math.Max(start, Math.Min(end, word.End + offset));

            // 夹取后没有长度的音节不再参与进度，否则擦亮会被一个落在行外的片段拖住。
            // A syllable with no length after clamping no longer drives the progress, otherwise a span outside the window would
            // stall the highlight.
            if (wordEnd <= wordStart)
            {
                continue;
            }

            clamped.Add(word with { Start = wordStart, End = wordEnd });
        }

        return clamped;
    }
}
