using System.Buffers;
using System.Globalization;
using System.Text.RegularExpressions;
using AFMediaBar.Classes.Models;
using Lyricify.Lyrics.Helpers;
using Lyricify.Lyrics.Helpers.Optimization;
using Lyricify.Lyrics.Models;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>
/// 把任意来源的原始歌词文本解析成统一的歌词文档。
/// Parses raw lyric text from any source into the unified lyric document.
///
/// 解析由 Lyricify 承担：先用 <see cref="LyricsFormatDetector.Detect"/> 按内容识别真实格式（LRC、YRC、QRC、KRC、Lyricify Syllable、TTML 等），
/// 再用 <see cref="ParseHelper"/> 得到行与音节模型，最后在这里映射成项目的不可变模型，并在映射过程中完成三件事：
/// 1. 丢弃作者/作曲/制作等信息行（静置层只有两行位置，见 <see cref="LyricInfoLinePolicy"/>）；
/// 2. 把独立传入的译文与音译文本按时间戳贴到对应行（容差 500 毫秒，对不上就不沿用上一句）；
/// 3. 补齐行与音节的结束时间（<see cref="LyricTimingPolicy"/>）。
/// The heavy lifting belongs to Lyricify: <see cref="LyricsFormatDetector.Detect"/> identifies the real format from the content and
/// <see cref="ParseHelper"/>
/// yields the line and syllable model, and this type maps that into the project's immutable model while doing three things:
/// dropping credit lines (the rest layer only has two rows, see <see cref="LyricInfoLinePolicy"/>), attaching separately supplied
/// translation and romanization text by timestamp with a 500 ms tolerance (never carrying a previous line forward), and
/// completing line and syllable end times (<see cref="LyricTimingPolicy"/>).
/// </summary>
public static partial class LyricsTextParser
{
    /// <summary>独立译文文本与主行匹配时允许的最大时间差（秒）。
    /// Maximum time difference in seconds allowed when matching separately supplied translation text to a main line.</summary>
    public const double TranslationMatchToleranceSeconds = 0.5;

    /// <summary>
    /// 解析歌词文本。
    /// Parses lyric text.
    /// </summary>
    /// <param name="rawText">主歌词文本，格式由内容识别 / Main lyric text; the format is detected from the content.</param>
    /// <param name="translationText">可选的独立译文文本 / Optional separately supplied translation text.</param>
    /// <param name="romanizationText">可选的独立音译文本 / Optional separately supplied romanization text.</param>
    /// <param name="request">曲目元数据，用于信息行判定 / Track metadata, used for info-line classification.</param>
    /// <param name="durationSeconds">曲目时长（秒），用于补齐末行结束时间 / Track duration in seconds, used to complete the last line's end.</param>
    /// <param name="filterInfoLines">是否丢弃作者、作曲、制作等信息行 / Whether credit lines such as writer, composer, and producer are dropped.</param>
    /// <returns>歌词文档；无法识别、解析失败、没有时间轴或只剩占位文本时返回空行文档，界面因此回落到标题与歌手。
    /// The lyric document; an unrecognized, unparsable, untimed, or placeholder-only input yields a document without lines, so
    /// the UI falls back to title and artist.</returns>
    public static LyricDocument Parse(
        string? rawText,
        string? translationText = null,
        string? romanizationText = null,
        LyricsRequest? request = null,
        double? durationSeconds = null,
        bool filterInfoLines = true) =>
        Parse(rawText, translationText, romanizationText, request, durationSeconds, filterInfoLines, null, null);

    internal static LyricDocument Parse(string? rawText, string? translationText, string? romanizationText,
        LyricsRequest? request, double? durationSeconds, bool filterInfoLines,
        string? fallbackTranslation, string? fallbackRomanization)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return LyricDocument.Empty;
        }

        var rawType = LyricsFormatDetector.Detect(rawText);
        if (rawType == LyricsRawTypes.Unknown)
        {
            return LyricDocument.Empty;
        }

        // 只用枚举名做格式标识：库的显示名辅助在不同版本里位置不同，诊断不依赖它。
        // The enum name alone identifies the format: the library's display-name helper moved between versions, and diagnostics
        // must not depend on it.
        var formatName = rawType.ToString();
        var body = LyricsFormatDetector.TryUnwrap(rawText, rawType);
        Dictionary<int, List<LyricWord>>? enhanced = null;
        var data = body is null ? null : ParseTimedLyrics(body, rawType, out enhanced);
        if (data?.Lines is not { Count: > 0 })
        {
            return new LyricDocument([], LyricsSyncType.Unsynced, formatName);
        }

        var track = CreateTrackMetadata(request, durationSeconds);
        var dropMask = filterInfoLines ? ResolveDropMask(data.Lines, track) : new bool[data.Lines.Count];
        var drafts = new List<LyricLineDraft>(data.Lines.Count);

        for (var i = 0; i < data.Lines.Count; i++)
        {
            var line = data.Lines[i];
            if (line.StartTime is not { } startMilliseconds)
            {
                // 没有时间戳的行无法参与按位置选行；整首都没有时间戳时下面会按"无时间轴"处理。
                // A line without a timestamp cannot take part in position-based selection; a document that has none at all
                // is reported as unsynced below.
                continue;
            }

            if (i < dropMask.Length && dropMask[i])
            {
                continue;
            }

            var start = startMilliseconds / 1000d;
            var text = DecodeText(line.SubLine is not null ? line.FullText : line.Text, rawType);
            if (string.IsNullOrWhiteSpace(text))
            {
                drafts.Add(new LyricLineDraft(start, null, string.Empty));
                continue;
            }

            // "暂无歌词"一类的占位行不是歌词：它带着时间戳通过解析后，会成为静置层唯一的一句歌词。
            // A placeholder line such as "暂无歌词" is not a lyric: it passes parsing with a timestamp and would then be the only
            // line the rest layer shows.
            if (LyricPlaceholderPolicy.IsPlaceholder(text))
            {
                continue;
            }

            drafts.Add(new LyricLineDraft(
                start,
                line.EndTime is { } endMilliseconds ? endMilliseconds / 1000d : null,
                text,
                enhanced?.GetValueOrDefault(i) ?? ResolveWords(line, rawType, text),
                CleanSecondaryLyricText(DecodeText(ResolveInlineTranslation(line), rawType)),
                CleanSecondaryLyricText(DecodeText(ResolveInlineRomanization(line), rawType)),
                line.SubLine is not null));
        }

        var syncType = ResolveSyncType(data);
        if (drafts.Count == 0)
        {
            return new LyricDocument([], syncType == LyricsSyncType.Unknown ? LyricsSyncType.Unsynced : syncType, formatName);
        }

        // Only surviving, non-empty lines can own a translation. In particular, a
        // discarded loading message must not absorb the first sung line's text.
        if (translationText is not null || romanizationText is not null || fallbackTranslation is not null || fallbackRomanization is not null)
        {
            static int Milliseconds(LyricLineDraft draft) => (int)Math.Round(draft.Start * 1000);
            int[] starts = drafts.Where(d => d.Text.Length > 0).Select(Milliseconds).Order().ToArray();
            var occurrences = new Dictionary<int, int>();
            var translations = MatchTimestampedText(translationText, starts);
            var romanizations = MatchTimestampedText(romanizationText, starts);
            var fallbackTranslations = MatchTimestampedText(fallbackTranslation, starts);
            var fallbackRomanizations = MatchTimestampedText(fallbackRomanization, starts);
            for (var i = 0; i < drafts.Count; ++i)
            {
                var draft = drafts[i];
                if (draft.Text.Length == 0) continue;
                int ms = Milliseconds(draft);
                int slot = occurrences.GetValueOrDefault(ms);
                occurrences[ms] = slot + 1;
                drafts[i] = draft with
                {
                    Translation = draft.Translation ?? translations?.GetValueOrDefault((ms, slot)).Text ?? fallbackTranslations?.GetValueOrDefault((ms, slot)).Text,
                    Romanization = draft.Romanization ?? romanizations?.GetValueOrDefault((ms, slot)).Text ?? fallbackRomanizations?.GetValueOrDefault((ms, slot)).Text
                };
            }
        }

        var resolvedDuration = durationSeconds ?? request?.DurationSeconds ?? 0d;
        var lines = LyricTimingPolicy.Resolve(drafts, resolvedDuration);
        return new LyricDocument(lines, enhanced is not null || syncType == LyricsSyncType.Unknown ? InferSyncType(lines) : syncType, formatName);
    }

    // Assign each fragment to one main timestamp before comparing candidates. Otherwise a
    // short line can borrow its neighbour's exact translation and hide its own fallback.
    private static Dictionary<(int Start, int Slot), (int Start, string Text)>? MatchTimestampedText(string? text, int[] starts)
    {
        if (starts.Length == 0 || string.IsNullOrWhiteSpace(text))
            return null;

        var rawType = LyricsFormatDetector.Detect(text);
        if (rawType == LyricsRawTypes.Unknown || LyricsFormatDetector.TryUnwrap(text, rawType) is not { } body ||
            ParseTimedLyrics(body, rawType, out _)?.Lines is not { Count: > 0 } lines)
            return null;

        var matches = new Dictionary<(int, int), (int Start, string Text)>(lines.Count);
        var counts = starts.CountBy(t => t).ToDictionary();
        var seen = new Dictionary<int, int>();
        foreach (var line in lines)
        {
            if (line.StartTime is not { } start || CleanSecondaryLyricText(DecodeText(line.Text, rawType)) is not { } value)
                continue;

            int index = Array.BinarySearch(starts, start);
            if (index < 0)
            {
                index = ~index;
                if (index == starts.Length || index > 0 && (long)start - starts[index - 1] < (long)starts[index] - start)
                    index--;
            }

            int owner = starts[index];
            long distance = Math.Abs((long)start - owner);
            if (distance > TranslationMatchToleranceSeconds * 1000)
                continue;
            int slot = seen.GetValueOrDefault(start);
            if (slot >= counts[owner]) continue;
            seen[start] = slot + 1;
            if (matches.TryGetValue((owner, slot), out var best))
            {
                int bestDistance = Math.Abs(best.Start - owner);
                if (distance > bestDistance || distance == bestDistance && start < best.Start)
                    continue;
            }
            matches[(owner, slot)] = (start, value);
        }

        return matches;
    }

    // Only consume metadata at a line's start or immediately after another tag (\G).
    // An [offset:...] inside timed lyric text must remain literal.
    [GeneratedRegex(@"(?:^|\G)[\uFEFF \t]*\[([a-z]+)[ \t]*:([^\]\r\n]*)\]",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex LrcMetadataRegex();

    private static int StripLrcOffset(ref string body)
    {
        // Lyricify 0.2.1 treats signs and spaces as digits in LRC only.
        int offset = 0;
        body = LrcMetadataRegex().Replace(body, match =>
        {
            if (!match.Groups[1].ValueSpan.Equals("offset", StringComparison.OrdinalIgnoreCase))
                return match.Value;
            if (int.TryParse(match.Groups[2].ValueSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                offset = value;
            return string.Empty;
        });
        return offset;
    }

    [GeneratedRegex(@"<(?<minute>[0-9]{1,4}):(?<second>[0-5]?[0-9])(?:[.:](?<fraction>[0-9]{1,3}))?>")]
    private static partial Regex EnhancedLrcStamp();

    [GeneratedRegex(@"\((-?[0-9]+),-[0-9]+\)")]
    private static partial Regex NegativeQrcDuration();

    private static LyricsData? ParseTimedLyrics(string body, LyricsRawTypes rawType,
        out Dictionary<int, List<LyricWord>>? enhanced)
    {
        enhanced = null;
        if (NormalizeRawType(rawType) == LyricsRawTypes.Qrc && body.Contains(",-", StringComparison.Ordinal))
            body = NegativeQrcDuration().Replace(body, "($1,0)");
        if (rawType != LyricsRawTypes.Ttml)
            body = LyricTextEncoding.RestoreFrenchSpacing(body);
        int offset = rawType == LyricsRawTypes.Lrc && body.Contains("[offset", StringComparison.OrdinalIgnoreCase)
            ? StripLrcOffset(ref body)
            : 0;
        LyricsData? data;
        try { data = ParseHelper.ParseLyrics(body, NormalizeRawType(rawType)); }
        catch (Exception e) when (e is OverflowException or FormatException or ArgumentException or IndexOutOfRangeException)
        {
            return null;
        }
        // QRC may contain an empty timed row. Lyricify 0.2.0 reads First()/Last()
        // for its boundaries, so discard that row before any timestamp or credit lookup.
        data?.Lines?.RemoveAll(line => line is SyllableLineInfo { Syllables.Count: 0 });
        // AddOffset subtracts the header value from 32-bit millisecond timestamps.
        if (offset != 0 && data?.Lines is { Count: > 0 } lines &&
            !lines.Any(line => (long?)line.StartTime - offset is < int.MinValue or > int.MaxValue))
        {
            OffsetHelper.AddOffset(lines, offset);
        }
        else offset = 0;

        if (rawType != LyricsRawTypes.Lrc || data?.Lines is not { Count: > 0 } rows || !body.Contains('<')) return data;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.StartTime is not { } start || row.Text is not { } text || !text.Contains('<')) continue;
            var marks = EnhancedLrcStamp().Matches(text);
            if (marks.Count == 0) continue;
            // Parse the raw text first. Escaped angle brackets in the lyric itself must stay literal.
            var clean = EnhancedLrcStamp().Replace(text, "");
            rows[i] = new LineInfo(clean, start, row.EndTime);
            var words = new List<LyricWord>();
            int cursor = 0;
            double onset = start / 1000d;
            foreach (Match mark in marks)
            {
                var fraction = mark.Groups["fraction"].Value.PadRight(3, '0');
                var stamp = int.Parse(mark.Groups["minute"].Value, CultureInfo.InvariantCulture) * 60d +
                    int.Parse(mark.Groups["second"].Value, CultureInfo.InvariantCulture) +
                    (int.Parse(fraction, CultureInfo.InvariantCulture) - (double)offset) / 1000;
                if (mark.Index > cursor && stamp > onset)
                    words.Add(new(onset, stamp, LyricTextEncoding.DecodePlain(text[cursor..mark.Index])));
                cursor = mark.Index + mark.Length;
                onset = stamp;
            }
            if (cursor < text.Length)
            {
                var next = i + 1 < rows.Count ? rows[i + 1].StartTime : null;
                double end = (row.EndTime ?? next) / 1000d ?? onset + 1;
                if (end > onset) words.Add(new(onset, end, LyricTextEncoding.DecodePlain(text[cursor..])));
            }
            if (words.Count == 0) continue;
            LyricTextEncoding.RepairWordBoundaries(words, LyricTextEncoding.DecodePlain(clean));
            (enhanced ??= new())[i] = words;
        }
        return data;
    }

    private static readonly SearchValues<char> SecondaryPlaceholderTrimChars =
        SearchValues.Create("/／\\-—–·•~～_ \u3000");

    // Decode only parsed text. Decoding raw input can turn escaped brackets into
    // timing tags. TTML's XML parser already resolves character references.
    private static string? DecodeText(string? value, LyricsRawTypes type) =>
        value is null ? null : type == LyricsRawTypes.Ttml
            ? LyricTextEncoding.Repair(value)
            : LyricTextEncoding.DecodePlain(value);

    private static IReadOnlyList<LyricWord> ResolveWords(ILineInfo line, LyricsRawTypes rawType, string text)
    {
        if (line is not SyllableLineInfo syllableLine || syllableLine.Syllables is not { Count: > 0 } syllables)
        {
            return [];
        }

        var words = new List<LyricWord>(syllables.Count);
        foreach (var syllable in syllables)
        {
            if (string.IsNullOrEmpty(syllable.Text))
            {
                continue;
            }

            words.Add(new LyricWord(syllable.StartTime / 1000d, syllable.EndTime / 1000d, DecodeText(syllable.Text, rawType)!));
        }

        LyricTextEncoding.RepairWordBoundaries(words, text);
        return words;
    }

    private static string? ResolveInlineTranslation(ILineInfo line)
    {
        if (line is not IFullLineInfo full || full.Translations is not { Count: > 0 } translations)
        {
            return null;
        }

        if (translations.TryGetValue("zh", out var chinese) && !string.IsNullOrWhiteSpace(chinese))
        {
            return chinese.Trim();
        }

        foreach (var pair in translations)
        {
            if (!string.IsNullOrWhiteSpace(pair.Value))
            {
                return pair.Value.Trim();
            }
        }

        return null;
    }

    private static string? ResolveInlineRomanization(ILineInfo line) =>
        line is IFullLineInfo { Pronunciation: { } pronunciation } && !string.IsNullOrWhiteSpace(pronunciation)
            ? pronunciation.Trim()
            : null;

    /// <summary>
    /// 清理译文/音译里的纯斜杠或纯标点空占位符（例如 QQ 音乐在无译文行填入的 <c>//</c>）。
    /// Drops slash-only or punctuation-only placeholder secondary lines (such as QQ Music's <c>//</c> on untranslated lines).
    /// </summary>
    internal static string? CleanSecondaryLyricText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var trimmed = value.AsSpan().Trim();
        if (trimmed.IndexOfAnyExcept(SecondaryPlaceholderTrimChars) < 0 || LyricPlaceholderPolicy.IsPlaceholder(value))
            return null;

        return trimmed.Length == value.Length ? value : trimmed.ToString();
    }

    internal static void FilterSharedLines(List<LyricLine> lines, LyricsRequest request)
    {
        var metadata = lines.Select(l => (ILineInfo)new LineInfo(l.Text, (int)Math.Round(l.Start * 1000))).ToList();
        var mask = ResolveDropMask(metadata, CreateTrackMetadata(request, request.DurationSeconds));
        for (int i = lines.Count - 1; i >= 0; --i)
            if (mask[i]) lines.RemoveAt(i);
    }

    private static bool[] ResolveDropMask(List<ILineInfo> lines, ITrackMetadata track)
    {
        try
        {
            var flagged = InfoLines.CheckInfoLines(lines, track);
            if (flagged.Count != lines.Count) return new bool[lines.Count];
            // Some ensemble headers list only the first few singers. Match a
            // complete prefix ending on a credit boundary, never a sung line.
            if (lines.Count > 1 && !flagged[0] && lines[0].StartTime is >= 0 and < 2000 &&
                track.Title is { Length: > 0 } title && track.Artist is { Length: > 0 } artists &&
                lines[0].Text?.Trim() is { } text && text.StartsWith(title + " - ", StringComparison.OrdinalIgnoreCase))
            {
                var credits = text[(title.Length + 3)..].Trim();
                if (credits.Count(ch => ch == '/') >= 3 &&
                    artists.StartsWith(credits + "/", StringComparison.OrdinalIgnoreCase))
                    flagged[0] = true;
            }
            return LyricInfoLinePolicy.ResolveDropMask(flagged);
        }
        catch
        {
            // 信息行判定只是显示优化，它自身的异常不得影响歌词本身。 / Info-line classification is a display nicety; its failure must not affect the lyrics.
            return new bool[lines.Count];
        }
    }

    private static TrackMetadata CreateTrackMetadata(LyricsRequest? request, double? durationSeconds) => new()
    {
        Title = request?.Title,
        Artist = request?.Artist,
        Album = request?.Album,
        DurationMs = ToDurationMilliseconds(durationSeconds ?? request?.DurationSeconds)
    };

    private static int? ToDurationMilliseconds(double? durationSeconds) =>
        durationSeconds is { } seconds && double.IsFinite(seconds) && seconds > 0
            ? (int)Math.Round(seconds * 1000)
            : null;

    /// <summary>
    /// 把包装格式退回库能直接解析的文本形式。
    /// Falls back from wrapper formats to a textual form the library parses directly.
    ///
    /// "Full" 变体是同一份歌词的 XML/JSON 包装，库的 <c>ParseHelper</c> 不为它们分发解析器：正文由
    /// <see cref="LyricsFormatDetector.TryUnwrap"/> 取出后按文本形式解析，取不出来时返回空文档并让兜底链继续走下一个来源。
    /// The "Full" variants wrap the same lyrics in XML or JSON and the library's <c>ParseHelper</c> dispatches no parser for
    /// them: the body comes out of <see cref="LyricsFormatDetector.TryUnwrap"/> and is parsed as text, and an unextractable
    /// payload yields an empty document so the fallback chain moves on to the next source.
    /// </summary>
    private static LyricsRawTypes NormalizeRawType(LyricsRawTypes rawType) => rawType switch
    {
        LyricsRawTypes.QrcFull => LyricsRawTypes.Qrc,
        LyricsRawTypes.YrcFull => LyricsRawTypes.Yrc,
        _ => rawType
    };

    private static LyricsSyncType ResolveSyncType(LyricsData data) => data.File?.SyncTypes switch
    {
        SyncTypes.SyllableSynced => LyricsSyncType.SyllableSynced,
        SyncTypes.LineSynced => LyricsSyncType.LineSynced,
        SyncTypes.MixedSynced => LyricsSyncType.MixedSynced,
        SyncTypes.Unsynced => LyricsSyncType.Unsynced,
        _ => LyricsSyncType.Unknown
    };

    private static LyricsSyncType InferSyncType(IReadOnlyList<LyricLine> lines)
    {
        var withWords = 0;
        var withoutWords = 0;
        foreach (var line in lines)
        {
            if (line.Words.Count >= 2)
            {
                withWords++;
            }
            else
            {
                withoutWords++;
            }
        }

        if (withWords == 0)
        {
            return LyricsSyncType.LineSynced;
        }

        return withoutWords == 0 ? LyricsSyncType.SyllableSynced : LyricsSyncType.MixedSynced;
    }
}
