using System.Buffers;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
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
        var annotations = rawType == LyricsRawTypes.Ttml && body is not null ? ExtractTtmlAnnotations(ref body) : null;
        Dictionary<int, List<LyricWord>>? enhanced = null;
        var resolvedDuration = durationSeconds ?? request?.DurationSeconds ?? 0d;
        int? mainOffset = null;
        var data = body is null ? null : ParseTimedLyrics(body, rawType, out enhanced, out mainOffset, resolvedDuration);
        if (data?.Lines is not { Count: > 0 })
        {
            return new LyricDocument([], LyricsSyncType.Unsynced, formatName);
        }

        var track = CreateTrackMetadata(request, durationSeconds);
        var dropMask = filterInfoLines ? ResolveDropMask(data.Lines, track) : new bool[data.Lines.Count];
        var drafts = new List<LyricLineDraft>(data.Lines.Count);
        bool placeholder = false;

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
            var text = TrackText.Clean(DecodeText(line.Text, rawType));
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
                placeholder = true;
                continue;
            }

            // A background vocal has its own timing. Marking the lead as
            // background instead hides it in views which filter backing vocals.
            var annotation = annotations?.Count == data.Lines.Count ? annotations[i] : default;
            drafts.Add(new LyricLineDraft(
                start,
                line.EndTime is { } endMilliseconds ? endMilliseconds / 1000d : null,
                text,
                enhanced?.GetValueOrDefault(i) ?? ResolveWords(line, rawType, text),
                CleanSecondaryLyricText(DecodeText(ResolveInlineTranslation(line) ?? annotation.Translation, rawType)),
                CleanSecondaryLyricText(DecodeText(ResolveInlineRomanization(line) ?? annotation.Romanization, rawType))));
            if (line.SubLine is { } background && DecodeText(background.Text, rawType) is { Length: > 0 } harmony &&
                !LyricPlaceholderPolicy.IsPlaceholder(harmony))
                drafts.Add(new LyricLineDraft((background.StartTime ?? startMilliseconds) / 1000d,
                    background.EndTime / 1000d, harmony, ResolveWords(background, rawType, harmony),
                    IsBackground: true));
        }

        // If every surviving timed row is an explicit credit, let the provider
        // try a plain LRC fallback. Retain the conservative heuristic for lyrics.
        if (filterInfoLines && (placeholder || NormalizeRawType(rawType) is LyricsRawTypes.Qrc or LyricsRawTypes.Yrc) &&
            drafts.Any(line => ExplicitCredit().IsMatch(line.Text)) &&
            drafts.All(line => string.IsNullOrWhiteSpace(line.Text) || ExplicitCredit().IsMatch(line.Text) ||
                line == drafts[0] && CreditTitle().IsMatch(line.Text)))
            drafts.Clear();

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
            int[] starts = drafts.Where(d => d.Text.Length > 0 && !d.IsBackground).Select(Milliseconds).Order().ToArray();
            var occurrences = new Dictionary<int, int>();
            Dictionary<(int, int), Secondary>? Match(string? content) =>
                MatchTimestampedText(content, starts, track, filterInfoLines, mainOffset.GetValueOrDefault());
            var translations = Match(translationText);
            var romanizations = Match(romanizationText);
            var fallbackTranslations = Match(fallbackTranslation);
            var fallbackRomanizations = Match(fallbackRomanization);
            for (var i = 0; i < drafts.Count; ++i)
            {
                var draft = drafts[i];
                if (draft.Text.Length == 0 || draft.IsBackground) continue;
                int ms = Milliseconds(draft);
                int slot = occurrences.GetValueOrDefault(ms);
                occurrences[ms] = slot + 1;
                drafts[i] = draft with
                {
                    Translation = draft.Translation ?? Choose(ms, slot, translations, fallbackTranslations),
                    Romanization = draft.Romanization ?? Choose(ms, slot, romanizations, fallbackRomanizations, draft.Text)
                };
            }
        }

        var lines = LyricTimingPolicy.Resolve(drafts, resolvedDuration);
        return new LyricDocument(lines, enhanced is not null || syncType == LyricsSyncType.Unknown ? InferSyncType(lines) : syncType, formatName);
    }

    [GeneratedRegex(@"^\s*(?:作[词詞曲]|填[词詞]|[编編]曲|[制製]作人|混音|母[带帶]|作[词詞]人|词|詞|曲|lyricist|composer|written by|producer|arranged by|lyrics(?: by)?|produced by)\s*[:：]\s*\S",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitCredit();

    [GeneratedRegex(@"\S\s+[-—–]\s+\S", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex CreditTitle();

    private static List<(string? Translation, string? Romanization)>? ExtractTtmlAnnotations(ref string body)
    {
        if (!(body.Contains("x-translation", StringComparison.Ordinal) || body.Contains("x-roman", StringComparison.Ordinal)))
            return null;
        // Strip annotation spans before Lyricify creates the final syllable.
        // Only attach them when the paragraph count agrees with the timed rows.
        if (LyricsFormatDetector.ReadMarkup(body) is not { } document) return null;
        var annotations = new List<(string?, string?)>();
        foreach (var paragraph in document.Descendants().Where(element => element.Name.LocalName == "p"))
        {
            string? translation = null, romanization = null;
            foreach (var span in paragraph.Descendants().Where(element => element.Name.LocalName == "span").ToArray())
            {
                var role = span.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "role")?.Value;
                if (role is not ("x-translation" or "x-roman")) continue;
                if (span.Ancestors().Any(a => a.Attributes().Any(attr => attr.Name.LocalName == "role" && attr.Value == "x-bg")))
                {
                    span.Remove();
                    continue;
                }
                if (role == "x-translation") translation ??= span.Value;
                else if (role == "x-roman") romanization ??= span.Value;
                else continue;
                span.Remove();
            }
            if (!string.IsNullOrWhiteSpace((string?)paragraph.Attribute("begin")) &&
                !string.IsNullOrWhiteSpace(paragraph.Value))
                annotations.Add((translation, romanization));
        }
        body = document.ToString(SaveOptions.DisableFormatting);
        return annotations;
    }

    private sealed record Secondary(int Start, string Text, int Order);

    private static string? Choose(int owner, int slot, Dictionary<(int, int), Secondary>? preferred,
        Dictionary<(int, int), Secondary>? fallback, string? readingFor = null)
    {
        var primary = preferred?.GetValueOrDefault((owner, slot));
        var other = fallback?.GetValueOrDefault((owner, slot));
        if (readingFor is not null && primary is not null && other is not null)
        {
            if (LyricLanguagePresentationPolicy.PreferPlainReading(readingFor, primary.Text, other.Text)) return other.Text;
            if (LyricLanguagePresentationPolicy.PreferPlainReading(readingFor, other.Text, primary.Text)) return primary.Text;
        }
        // One centisecond is ordinary LRC rounding noise, not a reason to
        // discard the provider's preferred translation for a legacy copy.
        return primary is not null && (other is null ||
            Math.Abs(primary.Start - owner) <= Math.Abs(other.Start - owner) + 10) ? primary.Text : other?.Text;
    }

    private static Dictionary<(int, int), Secondary>? MatchTimestampedText(string? text, int[] starts,
        ITrackMetadata track, bool filterInfoLines, int mainOffset)
    {
        if (starts.Length == 0 || string.IsNullOrWhiteSpace(text)) return null;
        var rawType = LyricsFormatDetector.Detect(text);
        if (rawType == LyricsRawTypes.Unknown || LyricsFormatDetector.TryUnwrap(text, rawType) is not { } body ||
            ParseTimedLyrics(body, rawType, out _, out var ownOffset)?.Lines is not { Count: > 0 } lines)
            return null;

        var mask = filterInfoLines ? ResolveDropMask(lines, track) : null;
        var fragments = new List<Secondary>();
        for (int i = 0; i < lines.Count; ++i)
        {
            var line = lines[i];
            if (mask?[i] == true || line.StartTime is not { } start) continue;
            var value = CleanSecondaryLyricText(DecodeText(line.SubLine is null ? line.Text : line.FullText, rawType));
            if (value is not null && (!filterInfoLines || !ExplicitCredit().IsMatch(value)))
                fragments.Add(new(start, value, i));
        }
        var counts = starts.CountBy(t => t).ToDictionary();
        int[] owners = counts.Keys.Order().ToArray();

        Dictionary<(int, int), Secondary> Align(int shift)
        {
            var assigned = new Dictionary<(int, int), Secondary>();
            var groups = new Dictionary<int, List<Secondary>>();
            foreach (var fragment in fragments)
            {
                long shifted = (long)fragment.Start - shift;
                if (shifted is < int.MinValue or > int.MaxValue) continue;
                int start = (int)shifted;
                int index = Array.BinarySearch(owners, start);
                if (index < 0)
                {
                    index = ~index;
                    if (index == owners.Length || index > 0 && shifted - owners[index - 1] < owners[index] - shifted)
                        index--;
                }
                if (Math.Abs(shifted - owners[index]) > TranslationMatchToleranceSeconds * 1000) continue;
                if (!groups.TryGetValue(index, out var group)) groups[index] = group = [];
                group.Add(shift == 0 ? fragment : fragment with { Start = start });
            }

            // Reserve each actual main-line slot once. Rank excess fragments
            // by distance but preserve their original duet order when retained.
            var extra = new List<(int Index, Secondary Fragment)>();
            foreach (var (index, sourceGroup) in groups)
            {
                var group = sourceGroup;
                int owner = owners[index];
                int capacity = counts[owner];
                if (group.Count > capacity)
                {
                    var chosen = group.Select((line, position) => (line, position))
                        .OrderBy(entry => Math.Abs(entry.line.Start - owner))
                        .ThenByDescending(entry => entry.line.Start).Take(capacity)
                        .Select(entry => entry.position).ToHashSet();
                    var kept = new List<Secondary>(capacity);
                    for (int i = 0; i < group.Count; ++i)
                    {
                        if (chosen.Contains(i)) kept.Add(group[i]);
                        else extra.Add((index, group[i]));
                    }
                    group = kept;
                }
                for (int i = 0; i < group.Count; ++i) assigned[(owner, i)] = group[i];
            }
            // In the reverse case LRC rounds two distinct lead-in times to
            // one stamp. Only fill a vacant adjacent slot, never steal a match.
            var used = groups.ToDictionary(g => g.Key, g => Math.Min(counts[owners[g.Key]], g.Value.Count));
            foreach (var (index, fragment) in extra)
            {
                int best = -1;
                foreach (int candidate in new[] { index - 1, index + 1 })
                {
                    if (candidate < 0 || candidate >= owners.Length ||
                        used.GetValueOrDefault(candidate) >= counts[owners[candidate]]) continue;
                    long distance = Math.Abs((long)fragment.Start - owners[candidate]);
                    if (distance <= TranslationMatchToleranceSeconds * 1000 &&
                        (best < 0 || distance < Math.Abs((long)fragment.Start - owners[best]))) best = candidate;
                }
                if (best < 0) continue;
                int slot = used.GetValueOrDefault(best);
                assigned[(owners[best], slot)] = fragment;
                used[best] = slot + 1;
            }
            // Rounding both fragments up to the second timestamp can fill the
            // preceding vacant slot last. Preserve source order within that stamp.
            if (extra.Count > 0)
            {
                foreach (var group in assigned.GroupBy(pair => pair.Value.Start).Where(g => g.Count() > 1).ToArray())
                {
                    var slots = group.Select(pair => pair.Key).Order().ToArray();
                    var values = group.Select(pair => pair.Value).OrderBy(x => x.Order).ToArray();
                    for (int i = 0; i < slots.Length; ++i) assigned[slots[i]] = values[i];
                }
            }
            return assigned;
        }

        var original = Align(0);
        if (ownOffset.HasValue || mainOffset == 0) return original;
        var inherited = Align(mainOffset);
        static long Distance(Dictionary<(int, int), Secondary> matches) =>
            matches.Sum(pair => Math.Abs((long)pair.Value.Start - pair.Key.Item1));
        return inherited.Count > original.Count ||
            inherited.Count == original.Count && Distance(inherited) < Distance(original) ? inherited : original;
    }

    // Only consume metadata at a line's start or immediately after another tag (\G).
    // An [offset:...] inside timed lyric text must remain literal.
    [GeneratedRegex(@"(?:^|\G)[\uFEFF \t]*\[([a-z]+)[ \t]*:([^\]\r\n]*)\]",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex LrcMetadataRegex();

    private static int? StripLrcOffset(ref string body)
    {
        // Lyricify 0.2.1 treats signs and spaces as digits in LRC only.
        int? offset = null;
        body = LrcMetadataRegex().Replace(body, match =>
        {
            if (!match.Groups[1].ValueSpan.Equals("offset", StringComparison.OrdinalIgnoreCase))
                return match.Value;
            if (int.TryParse(match.Groups[2].ValueSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                offset = Math.Abs((long)value) <= 86_400_000 ? value : null;
            return string.Empty;
        });
        return offset;
    }

    [GeneratedRegex(@"<(?<minute>[0-9]{1,4}):(?<second>[0-5]?[0-9])(?:[.:](?<fraction>[0-9]{1,3}))?>")]
    private static partial Regex EnhancedLrcStamp();

    [GeneratedRegex(@"\((-?[0-9]+),-[0-9]+\)")]
    private static partial Regex NegativeQrcDuration();

    [GeneratedRegex(@"^[ \t]*(?:\[(?<minutes>[0-9]{1,5}):(?<seconds>[0-5]?[0-9])(?:[.:](?<fraction>[0-9]{1,3})|(?<fraction>))\][ \t]*){2,}(?<text>[^\r\n]+)",
        RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex RepeatedLrcRows();

    [GeneratedRegex(@"\[[0-9]{6,}:[0-9]", RegexOptions.CultureInvariant)]
    private static partial Regex OversizedLrcStamp();

    // Lyricify expands [00:10][01:20] into separate rows, but both rows retain
    // the original absolute word stamps. Track the shift only for those aliases.
    private static Dictionary<(int, string), int> RepeatedWordShifts(string body)
    {
        var shifts = new Dictionary<(int, string), int>();
        foreach (Match row in RepeatedLrcRows().Matches(body))
        {
            string text = row.Groups["text"].Value.Trim();
            if (!text.Contains('<')) continue;
            var minutes = row.Groups["minutes"].Captures;
            var seconds = row.Groups["seconds"].Captures;
            var fractions = row.Groups["fraction"].Captures;
            long Stamp(int i) => long.Parse(minutes[i].ValueSpan, CultureInfo.InvariantCulture) * 60_000 +
                int.Parse(seconds[i].ValueSpan, CultureInfo.InvariantCulture) * 1000 +
                int.Parse(fractions[i].Value.PadRight(3, '0'), CultureInfo.InvariantCulture);
            long first = Enumerable.Range(0, minutes.Count).Min(Stamp);
            if (first > int.MaxValue) continue;
            for (int i = 0; i < minutes.Count; i++)
            {
                long stamp = Stamp(i);
                if (stamp <= int.MaxValue) shifts[((int)stamp, text)] = (int)(stamp - first);
            }
        }
        return shifts;
    }

    private static LyricsData? ParseTimedLyrics(string body, LyricsRawTypes rawType,
        out Dictionary<int, List<LyricWord>>? enhanced, out int? appliedOffset, double duration = 0)
    {
        enhanced = null;
        appliedOffset = null;
        if (rawType == LyricsRawTypes.Lrc && OversizedLrcStamp().IsMatch(body)) return null;
        if (NormalizeRawType(rawType) == LyricsRawTypes.Qrc && body.Contains(",-", StringComparison.Ordinal))
            body = NegativeQrcDuration().Replace(body, "($1,0)");
        if (rawType != LyricsRawTypes.Ttml)
            body = LyricTextEncoding.RestoreFrenchSpacing(body);
        if (NormalizeRawType(rawType) is LyricsRawTypes.Lrc or LyricsRawTypes.Qrc or LyricsRawTypes.Krc or LyricsRawTypes.Yrc &&
            body.Contains("[offset", StringComparison.OrdinalIgnoreCase))
            appliedOffset = StripLrcOffset(ref body);
        int offset = appliedOffset.GetValueOrDefault();
        LyricsData? data;
        try { data = ParseHelper.ParseLyrics(body, NormalizeRawType(rawType)); }
        catch (Exception e) when (e is OverflowException or FormatException or ArgumentException or IndexOutOfRangeException
            or Newtonsoft.Json.JsonException or System.Xml.XmlException or InvalidOperationException)
        {
            return null;
        }
        // QRC may contain an empty timed row. Lyricify 0.2.0 reads First()/Last()
        // for its boundaries, so discard that row before any timestamp or credit lookup.
        data?.Lines?.RemoveAll(line => line is SyllableLineInfo { Syllables.Count: 0 });
        if (data?.Lines is { } parsed)
            foreach (var line in parsed)
                if (line.SubLine is SyllableLineInfo { Syllables.Count: 0 })
                {
                    if (line is LineInfo plain) plain.SubLine = null;
                    else if (line is SyllableLineInfo syllables) syllables.SubLine = null;
                }
        // Lyricify caches a syllable line's start and end on first access.
        // Check its raw syllables before applying offsets so the line and its
        // words never end up on different clocks.
        bool Overflows(int? value) => (long?)value - offset is < int.MinValue or > int.MaxValue;
        bool InvalidTime(ILineInfo line) => line is SyllableLineInfo timed
            ? timed.Syllables.Any(word => Overflows(word.StartTime) || Overflows(word.EndTime))
            : Overflows(line.StartTime) || Overflows(line.EndTime);
        if (offset != 0 && data?.Lines is { Count: > 0 } lines && !lines.Any(InvalidTime))
            OffsetHelper.AddOffset(lines, offset);
        else if (offset != 0) { appliedOffset = null; offset = 0; }

        if (rawType != LyricsRawTypes.Lrc || data?.Lines is not { Count: > 0 } rows || !body.Contains('<')) return data;
        var shifts = RepeatedWordShifts(body);
        var boundaries = rows.Where(row => row.StartTime.HasValue).Select(row => row.StartTime!.Value).Distinct().Order().ToArray();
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
            int shift = shifts.GetValueOrDefault((start + offset, text.Trim()));
            string prefix = "";
            double onset = start / 1000d;
            foreach (Match mark in marks)
            {
                var fraction = mark.Groups["fraction"].Value.PadRight(3, '0');
                var stamp = int.Parse(mark.Groups["minute"].Value, CultureInfo.InvariantCulture) * 60d +
                    int.Parse(mark.Groups["second"].Value, CultureInfo.InvariantCulture) +
                    (int.Parse(fraction, CultureInfo.InvariantCulture) - (double)offset + shift) / 1000;
                if (mark.Index > cursor) prefix += text[cursor..mark.Index];
                if (stamp > onset && prefix.Length > 0)
                {
                    words.Add(new(onset, stamp, LyricTextEncoding.DecodePlain(prefix)));
                    prefix = "";
                }
                cursor = mark.Index + mark.Length;
                onset = stamp;
            }
            if (cursor < text.Length || prefix.Length != 0)
            {
                int next = Array.BinarySearch(boundaries, start) + 1;
                double end = row.EndTime is { } explicitEnd && explicitEnd > start ? explicitEnd / 1000d :
                    next < boundaries.Length ? boundaries[next] / 1000d :
                    double.IsFinite(duration) && duration > onset ? duration : onset + LyricTimingPolicy.DefaultTailSeconds;
                if (end > onset) words.Add(new(onset, end, LyricTextEncoding.DecodePlain(prefix + text[cursor..])));
            }
            if (words.Count == 0) continue;
            LyricTextEncoding.RepairWordBoundaries(words, LyricTextEncoding.DecodePlain(clean));
            (enhanced ??= new())[i] = words;
        }
        return data;
    }

    private static readonly SearchValues<char> SecondaryPlaceholderTrimChars =
        SearchValues.Create("/／\\-—–·•~～_ …♪♫*\u200B\uFEFF\u2060\u3000");

    // Decode only parsed text. Decoding raw input can turn escaped brackets into
    // timing tags. TTML's XML parser already resolves character references.
    private static string? DecodeText(string? value, LyricsRawTypes type) =>
        value is null ? null : type is LyricsRawTypes.Ttml or LyricsRawTypes.QrcFull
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

        if (value.AsSpan().IndexOfAny('\u200B', '\uFEFF', '\u2060') >= 0)
            value = value.Replace("\u200B", "").Replace("\uFEFF", "").Replace("\u2060", "");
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
