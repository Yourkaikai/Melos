using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using Lyricify.Lyrics.Helpers.General;
using Lyricify.Lyrics.Searchers;

namespace AFMediaBar.Classes.Services.QQMusic;

/// <summary>
/// QQ 音乐曲目候选的录音版本特征标记：用于阻止普通录音误匹配到翻唱、DJ、Remix、伴奏、现场、加速等不同版本，
/// 同时在原曲本身带有对应版本标记时精准锁定同版本录音。
/// Recording edition flags for a QQ Music track candidate: blocks studio recordings from false-matching Cover, DJ,
/// Remix, Instrumental, Live, or speed-edited variants, while locking onto the exact variant when the playing track
/// carries that edition tag.
/// </summary>
[Flags]
public enum QQMusicTrackEditionFlags
{
    /// <summary>常规录音室版本（无特殊版本标记）。/ Standard studio recording (no special edition tag).</summary>
    None = 0,

    /// <summary>现场/演唱会/不插电版。/ Live / concert / unplugged recording.</summary>
    Live = 1 << 0,

    /// <summary>混音/电音重混版。/ Remix / club / dub / mashup mix.</summary>
    Remix = 1 << 1,

    /// <summary>DJ 舞曲/慢摇/串烧版。/ DJ / dance / medley edition.</summary>
    Dj = 1 << 2,

    /// <summary>翻唱/改编/致敬版。/ Cover / tribute rendition.</summary>
    Cover = 1 << 3,

    /// <summary>伴奏/纯音乐/卡拉OK/乐器独奏版。/ Instrumental / karaoke / off-vocal / solo-instrument track.</summary>
    Instrumental = 1 << 4,

    /// <summary>原声/木吉他 Acoustic 版本。/ Acoustic version.</summary>
    Acoustic = 1 << 5,

    /// <summary>倍速/降调/Nightcore/Slowed+Reverb 版本。/ Sped-up / slowed / reverb / pitch-shifted edit.</summary>
    SpeedEdit = 1 << 6,

    /// <summary>Demo/清唱/试听片段/TV Size 版本。/ Demo / acapella / preview / TV-size cut.</summary>
    AlternateCut = 1 << 7
}

/// <summary>
/// QQ 音乐曲目的内容分级标记（Explicit / Clean），与录音版本分开处理：同曲同时存在露骨版与洁净版时
/// 用于优先命中精确分级，但不把仅省略了“(Explicit)”后缀的同曲目误杀为 NoMatch。
/// Content rating tag (Explicit / Clean) kept separate from recording editions: prefers the exact rating when both
/// versions exist without rejecting the same song when the catalog omits an "(Explicit)" suffix.
/// </summary>
public enum QQMusicTrackRating
{
    /// <summary>未标注分级。/ No explicit/clean rating tag present.</summary>
    None = 0,

    /// <summary>Explicit 露骨版。/ Explicit version.</summary>
    Explicit = 1,

    /// <summary>Clean 洁净版。/ Clean version.</summary>
    Clean = 2
}

/// <summary>
/// 曲目匹配引擎的置信度分级。
/// Confidence tier produced by the QQ Music track matching engine.
/// </summary>
public enum QQMusicTrackMatchConfidence
{
    /// <summary>未命中或被安全闸门拒收。/ No match or rejected by a safety gate.</summary>
    None = 0,

    /// <summary>低置信度（仅作诊断，不可用于红心写入）。/ Low confidence (diagnostic only; never accepted for heart writes).</summary>
    Low = 1,

    /// <summary>中等置信度（如多歌手子集且无时长或轻度时长偏差；仅限 QQ 客户端内播放且无歧义时采用）。/ Medium confidence (e.g., partial artist credit without duration; accepted only for native QQ playback when unambiguous).</summary>
    Medium = 2,

    /// <summary>高置信度（曲名与歌手匹配达标，或子集歌手配精准时长印证）。/ High confidence (solid title + artist match, or subset artist corroborated by close duration).</summary>
    High = 3,

    /// <summary>精确置信度（曲名、歌手、版本与时长高度一致，可立即提前终止瀑布搜索）。/ Exact confidence (title, artist, edition, and duration align tightly; allows immediate early exit from the query waterfall).</summary>
    Exact = 4
}

/// <summary>
/// 供匹配评分器消费的 QQ 音乐统一候选模型（屏蔽直连 musicu、Smartbox+GetSong、Lyricify SDK 与本地「我喜欢」缓存的字段差异）。
/// Unified QQ Music track candidate consumed by the scorer, normalizing fields across direct musicu search,
/// Smartbox + GetSong, Lyricify SDK results, and the local "I like" playlist cache.
/// </summary>
/// <param name="Mid">歌曲 mid。/ Song mid.</param>
/// <param name="Id">数字 songId（必须 &gt; 0）。/ Numeric songId (must be &gt; 0).</param>
/// <param name="Title">完整展示曲名（如 <c>Hero (Explicit)</c>）。/ Full display title (e.g., <c>Hero (Explicit)</c>).</param>
/// <param name="Artists">歌手名列表。/ Credited artist names.</param>
/// <param name="Album">专辑名；未知为 null。/ Album name; null when unknown.</param>
/// <param name="DurationMs">时长（毫秒）；未知为 null。/ Duration in milliseconds; null when unknown.</param>
/// <param name="BaseName">曲库原始主名（如 <c>Hero</c>，可能省略后缀）；可选。/ Optional catalog base name (e.g., <c>Hero</c>) without rating suffix.</param>
/// <param name="Subtitle">副标题或影视注记；可选。/ Optional subtitle or OST annotation.</param>
/// <param name="SearchRank">搜索接口返回的顺位（0 起始），仅作等分微弱决胜。/ Zero-based search rank used only as a tiny tie-breaker.</param>
public sealed record QQMusicTrackCandidate(
    string Mid,
    long Id,
    string Title,
    IReadOnlyList<string> Artists,
    string? Album = null,
    int? DurationMs = null,
    string? BaseName = null,
    string? Subtitle = null,
    int SearchRank = 0)
{
    internal long TrackNumber { get; init; }

    /// <summary>从 Lyricify 的 <see cref="QQMusicSearchResult"/> 转换为统一候选。/ Converts a Lyricify <see cref="QQMusicSearchResult"/> into a unified candidate.</summary>
    public static QQMusicTrackCandidate? FromSearchResult(QQMusicSearchResult? result, int searchRank = 0)
    {
        if (result is null || string.IsNullOrWhiteSpace(result.Mid) || !long.TryParse(result.Id, out var id) || id <= 0)
        {
            return null;
        }

        return new QQMusicTrackCandidate(
            Mid: result.Mid.Trim(),
            Id: id,
            Title: result.Title ?? string.Empty,
            Artists: result.Artists ?? [],
            Album: result.Album,
            DurationMs: result.DurationMs > 0 ? result.DurationMs : null,
            SearchRank: searchRank);
    }
}

/// <summary>
/// 单个候选曲目的四维透明评分详情（便于单元测试断言与日志排障）。
/// Transparent four-dimension score breakdown for a single candidate (for unit tests and log diagnostics).
/// </summary>
public sealed record QQMusicTrackMatchScore(
    QQMusicTrackCandidate Candidate,
    double TotalScore,
    QQMusicTrackMatchConfidence Confidence,
    double TitleScore,
    double ArtistScore,
    double DurationScore,
    double EditionScore,
    bool IsRejected,
    string Reason);

/// <summary>
/// 在候选池中完成评分与消歧后的最终选择结果。
/// Final candidate selection after scoring and disambiguation across a candidate pool.
/// </summary>
public sealed record QQMusicTrackMatchSelection(
    QQMusicTrackCandidate? Best,
    QQMusicTrackMatchScore? BestScore,
    bool IsAmbiguous,
    string Reason);

/// <summary>
/// QQ 音乐红心曲目匹配与评分核心（纯函数、确定性、零 I/O）：
/// 1. 构造多阶段去重搜索瀑布（原串规范化 → 清洗曲名+主歌手 → 清洗曲名+副歌手/别名 → 去标点核心曲名 → 纯曲名兜底）；
/// 2. 识别并守卫录音版本（Live/DJ/Remix/Cover/伴奏/Acoustic/倍速），同时优雅兼容 (Explicit)/(Clean)/(|Explicit) 等分级标记；
/// 3. 按多分隔符与中英脚本边界拆分歌手（如「桃德李Todd Li/柳戈」「Kian / Kristian Kostov」「Selin（西琳）」），杜绝误用子串匹配；
/// 4. 结合曲名、歌手、时长接近度（±2.5s / ±6s / &gt;15s / &gt;30s）和版本/分级分四维打分并消歧。
///
/// Pure, deterministic, zero-I/O QQ Music heart track matching and scoring engine:
/// 1. Builds a deduplicated multi-pass search query waterfall (normalized raw → cleaned title + primary artist →
///    cleaned title + secondary artists/aliases → punctuation-stripped core → title-only fallback);
/// 2. Detects and guards recording editions (Live/DJ/Remix/Cover/Instrumental/Acoustic/SpeedEdit) while cleanly
///    handling content ratings such as (Explicit), (Clean), and pipe-joined tags like (Acoustic Version|Explicit);
/// 3. Tokenizes artists across multi-artist delimiters, parenthetical aliases, and CJK/Latin script boundaries without
///    naive substring false positives;
/// 4. Scores every candidate transparently across title, artist, duration proximity, and edition/rating dimensions.
/// </summary>
public static class QQMusicTrackMatchScorer
{
    private const int MaxWaterfallQueries = 8;

    private static readonly Regex HtmlTagRegex = new(@"</?(?:em|b|strong|span)(?:\s+[^<>]*)?>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex FeaturedCreditRegex = new(
        @"(?:[\(\[（【]\s*(?:feat(?:uring)?\.?|ft\.?|with)\s+(?<guest>[^)\]）】]+)[)\]）】]|\s+(?:-\s*)?(?:feat(?:uring)?\.?|ft\.?|featuring)\s+(?<guest>[^\(\[（【]+)$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled | RegexOptions.NonBacktracking);

    private static readonly Regex ParentheticalSegmentRegex = new(
        @"[\(\[（【「](?<inner>[^\(\)\[\]（）【】「」]*)[\)\]）】」]",
        RegexOptions.Compiled);

    private static readonly Regex TrailingDashSuffixRegex = new(
        @"\s+[-–—|]\s+(?<suffix>[^-–—|]+)$",
        RegexOptions.Compiled);

    private static readonly Regex TrailingEditionWordRegex = new(
        @"(?<=\S)\s+(?<suffix>(?:dj\s*版?|dj加快|伴奏版?|纯音乐|純音樂|翻唱版?|现场版?|現場版?|live版?|remix|cover|instrumental|acoustic|sped\s*up|slowed(?:\s*\+\s*reverb)?|nightcore|explicit|clean))$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex CjkCharRegex = new(@"[\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}\p{IsHangulSyllables}]", RegexOptions.Compiled);
    private static readonly Regex LatinLetterRegex = new(@"[A-Za-z]", RegexOptions.Compiled);
    private static readonly Regex MultiSpaceRegex = new(@"\s+", RegexOptions.Compiled);

    private static readonly Regex LiveEditionRegex = new(
        @"演唱[会會]|[现現][场場]|音乐会|音樂會|livehouse|(?<![a-z])live(?![a-z])|(?<![a-z])unplugged(?![a-z])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex DjEditionRegex = new(
        @"(?<![a-z])dj(?![a-z])|夜店|蹦迪|慢摇|慢搖|串烧|串燒|舞曲版?|电音舞曲",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex RemixEditionRegex = new(
        @"(?<![a-z])remix(?:es)?(?![a-z])|(?<![a-z])rework(?![a-z])|(?<![a-z])bootleg(?![a-z])|(?<![a-z])mashup(?![a-z])|(?<![a-z])(?:club|dub|vip|extended)\s*mix(?![a-z])|混音版?|电音版?|電音版?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex CoverEditionRegex = new(
        @"(?<![a-z])cover(?![a-z])|(?<![a-z])tribute(?![a-z])|翻唱|翻自|原唱|改编版?|改編版?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex InstrumentalEditionRegex = new(
        @"伴奏|[纯純][音音楽乐]+|无人声|無人聲|去人声|消音|钢琴版|鋼琴版|吉他版|八音盒|音乐盒|音樂盒|カラオケ|(?<![a-z])instrumentals?(?![a-z])|(?<![a-z])inst\.?(?![a-z])|(?<![a-z])karaoke(?![a-z])|(?<![a-z])off\s*vocal(?![a-z])|(?<![a-z])backing\s*track(?![a-z])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex AcousticEditionRegex = new(
        @"(?<![a-z])acoustic(?![a-z])|原声版|原聲版|不插电|不插電|木吉他版?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SpeedEditRegex = new(
        @"(?<![a-z])sped\s*up(?![a-z])|(?<![a-z])speed\s*up(?![a-z])|(?<![a-z])slowed(?![a-z])|(?<![a-z])nightcore(?![a-z])|(?<![a-z])reverb(?![a-z])|倍速|降调|降調|升调|升調|加快版?|放慢版?|(?<![0-9])0\.[789]x(?![a-z])|(?<![0-9])1\.[12345]x(?![a-z])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex AlternateCutRegex = new(
        @"(?<![a-z])demo(?![a-z])|(?<![a-z])a\s*cappella(?![a-z])|(?<![a-z])acapella(?![a-z])|(?<![a-z])tv\s*size(?![a-z])|(?<![a-z])short\s*ver(?:sion)?(?![a-z])|清唱|试听|試聽|片段|铃声|鈴聲",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ExplicitRatingRegex = new(
        @"(?<![a-z])explicit(?![a-z])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex CleanRatingRegex = new(
        @"(?<![a-z])clean(?:\s+ver(?:sion)?|\s+edit)?(?![a-z])|(?<![a-z])censored(?![a-z])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex TransparentSegmentRegex = new(
        @"^(?:explicit|clean|e|single(?:\s+version)?|album(?:\s+version)?|deluxe(?:\s+edition)?|expanded(?:\s+edition)?|standard(?:\s+edition)?|bonus\s+track|original(?:\s+(?:mix|version))?|radio\s+edit|remaster(?:ed)?(?:\s+\d{4})?|\d{4}\s+remaster(?:ed)?|official\s+(?:audio|video|mv|lyric(?:s)?\s+video|visualizer)|music\s+video|audio\s+only|lyrics?|mv|hd|hq|4k|完整版|高清版?|纯享版?|官方版?|正式版|无损|母带|feat(?:uring)?\.?\s+.*|ft\.?\s+.*|with\s+.*|from\s+.*|(?:电影|电视剧|网剧|动漫|综艺|游戏)?《[^》]+》.*|(?:电影|电视剧|网剧|动漫)?(?:主题曲|片头曲|片尾曲|插曲|推广曲|原声).*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ArtistWordSeparatorRegex = new(
        @"\s+(?:feat(?:uring)?\.?|ft\.?|with|x)\s+|[/、,;；，＆&×]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ScriptBoundaryRunRegex = new(
        @"[\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}\p{IsHangulSyllables}]+|[A-Za-z0-9]+(?:[\s'\-\.][A-Za-z0-9]+)*",
        RegexOptions.Compiled);

    private static readonly Regex TrailingPunctuationRegex = new(
        @"[!！?？~～…·•,，.。;；:：]+$",
        RegexOptions.Compiled);

    /// <summary>
    /// 为指定曲目构造去重、有序的多阶段搜索词瀑布（优先精准原串，随后清洗版、多歌手拆搜、去标点版，最后纯曲名兜底）。
    /// Builds a deduplicated, ordered multi-pass search query waterfall (normalized raw → cleaned + primary artist →
    /// cleaned + secondary artists/aliases → punctuation-stripped → title-only fallback).
    /// </summary>
    public static IReadOnlyList<string> BuildSearchQueries(
        string? title,
        string? artist,
        IReadOnlyList<string>? artistSeparators = null)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return [];
        }

        var queries = new List<string>(MaxWaterfallQueries);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddQuery(string? value)
        {
            if (queries.Count >= MaxWaterfallQueries || string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            var normalized = MultiSpaceRegex.Replace(StripHtml(value).Trim(), " ");
            if (normalized.Length > 0 && seen.Add(normalized))
            {
                queries.Add(normalized);
            }
        }

        var rawTitle = StripHtml(title).Trim();
        var rawArtist = StripHtml(artist ?? string.Empty).Trim();
        var titleProfile = ParseTitle(rawTitle);
        var artistNames = ExtractSearchArtistNames(rawArtist, titleProfile.FeaturedCredits, artistSeparators);

        var spacedRawArtists = artistNames.Count > 0
            ? string.Join(" ", artistNames.Take(3))
            : NormalizeArtistSpacingForQuery(rawArtist);

        // Pass 1: raw title + space-normalized artists (hits exact catalog titles like "Hero (Explicit)" or "Shh!" on first shot).
        if (!string.IsNullOrEmpty(spacedRawArtists))
        {
            AddQuery($"{rawTitle} {spacedRawArtists}");
        }
        else
        {
            AddQuery(rawTitle);
        }

        // Compute cleaned title variants (strip (Explicit)/(Deluxe)/etc., keep Acoustic/Live keyword when present).
        var cleanedCore = titleProfile.CleanSearchTitle;
        var editionKeyword = GetPrimaryEditionQueryKeyword(titleProfile.Editions);
        var cleanedWithEdition = !string.IsNullOrEmpty(editionKeyword) &&
            !cleanedCore.Contains(editionKeyword, StringComparison.OrdinalIgnoreCase)
            ? $"{cleanedCore} {editionKeyword}"
            : cleanedCore;
        var punctuationTrimmedCore = TrailingPunctuationRegex.Replace(cleanedCore, string.Empty).Trim();
        if (punctuationTrimmedCore.Length == 0)
        {
            punctuationTrimmedCore = cleanedCore;
        }

        // Pass 2: cleaned title + primary artist (critical for "Hero (Explicit)" -> "Hero Charlie Puth" and "Lavender Haze Acoustic Taylor Swift").
        if (artistNames.Count > 0)
        {
            var primary = artistNames[0];
            AddQuery($"{cleanedWithEdition} {primary}");
            AddQuery($"{cleanedCore} {primary}");

            // If primary artist has CJK/Latin mixed form or parenthetical alias (e.g. "桃德李Todd Li" -> "桃德李"), add that too.
            foreach (var subName in ExtractArtistSearchAliases(primary))
            {
                AddQuery($"{cleanedCore} {subName}");
            }
        }

        // Pass 3: cleaned title + secondary artists (critical for "Shh!" + "Kristian Kostov" when "Kian" is less indexed!).
        for (var i = 1; i < Math.Min(artistNames.Count, 3); i++)
        {
            var secondary = artistNames[i];
            AddQuery($"{cleanedWithEdition} {secondary}");
            AddQuery($"{cleanedCore} {secondary}");
            if (!string.Equals(punctuationTrimmedCore, cleanedCore, StringComparison.OrdinalIgnoreCase))
            {
                AddQuery($"{punctuationTrimmedCore} {secondary}");
            }
        }

        // Pass 4: punctuation-stripped core + primary artist (e.g., "Shh Kian").
        if (artistNames.Count > 0 && !string.Equals(punctuationTrimmedCore, cleanedCore, StringComparison.OrdinalIgnoreCase))
        {
            AddQuery($"{punctuationTrimmedCore} {artistNames[0]}");
        }

        // Pass 5: core title alone (strictly guarded by artist overlap & edition checks in ScoreCandidate).
        AddQuery(cleanedWithEdition);
        AddQuery(cleanedCore);
        AddQuery(punctuationTrimmedCore);

        return queries;
    }

    /// <summary>
    /// 对单个 QQ 音乐候选执行四维透明打分，并强制执行所有防误写安全闸门。
    /// Scores a single QQ Music candidate across all four dimensions while enforcing every anti-false-write safety gate.
    /// </summary>
    public static QQMusicTrackMatchScore ScoreCandidate(
        string? queryTitle,
        string? queryArtist,
        double? queryDurationSeconds,
        QQMusicTrackCandidate candidate,
        string? queryAlbum = null,
        IReadOnlyList<string>? artistSeparators = null)
    {
        if (candidate is null || string.IsNullOrWhiteSpace(candidate.Mid) || candidate.Id <= 0)
        {
            return Reject(candidate!, "invalid-id-or-mid");
        }

        if (string.IsNullOrWhiteSpace(queryTitle) || string.IsNullOrWhiteSpace(candidate.Title))
        {
            return Reject(candidate, "missing-title");
        }

        var queryTitleProfile = ParseTitle(queryTitle);
        var candidateTitleProfile = ParseTitle(candidate.Title, candidate.BaseName, candidate.Subtitle);

        // Gate 1: Recording edition mismatch guard (NEVER match studio <-> Cover / DJ / Remix / Live / Instrumental / Acoustic / SpeedEdit).
        var extraCandidateEditions = candidateTitleProfile.Editions & ~queryTitleProfile.Editions;
        var missingQueryEditions = queryTitleProfile.Editions & ~candidateTitleProfile.Editions;
        if (extraCandidateEditions != QQMusicTrackEditionFlags.None)
        {
            return Reject(candidate, $"unrequested-edition:{extraCandidateEditions}");
        }

        if (missingQueryEditions != QQMusicTrackEditionFlags.None)
        {
            return Reject(candidate, $"missing-edition:{missingQueryEditions}");
        }

        // Gate 2: Title similarity gate.
        var (titleScore, titleMatched, titleReason) = ScoreTitles(queryTitleProfile, candidateTitleProfile);
        if (!titleMatched)
        {
            return Reject(candidate, $"title-mismatch:{titleReason}");
        }

        // Gate 3: Artist overlap gate (strict when query artist is known; never accept zero-overlap candidate).
        var queryCredits = ExtractArtistCredits(
            string.IsNullOrWhiteSpace(queryArtist) ? [] : [queryArtist],
            queryTitleProfile.FeaturedCredits,
            artistSeparators);
        var candidateCredits = ExtractArtistCredits(
            candidate.Artists,
            candidateTitleProfile.FeaturedCredits,
            artistSeparators);

        var (artistScore, artistMatched, artistReason) = ScoreArtists(queryCredits, candidateCredits);
        if (!artistMatched)
        {
            return Reject(candidate, $"artist-mismatch:{artistReason}");
        }

        // Gate 4: Duration proximity (huge disambiguator; >30s gap hard-rejects wrong edits/clips).
        var (durationScore, durationRejected, durationReason) = ScoreDuration(queryDurationSeconds, candidate.DurationMs);
        if (durationRejected)
        {
            return Reject(candidate, $"duration-mismatch:{durationReason}");
        }

        // Dimension 4: Edition / Rating / Album / Rank tie-breakers.
        var editionScore = ScoreEditionAndMetadata(
            queryTitleProfile,
            candidateTitleProfile,
            queryAlbum,
            candidate.Album,
            candidate.SearchRank);

        var totalScore = Math.Round(titleScore + artistScore + durationScore + editionScore, 2);
        var confidence = ClassifyConfidence(totalScore);
        var reason = $"title={titleScore:F1}({titleReason}) artist={artistScore:F1}({artistReason}) dur={durationScore:F1}({durationReason}) ed={editionScore:F1}";

        return new QQMusicTrackMatchScore(
            Candidate: candidate,
            TotalScore: totalScore,
            Confidence: confidence,
            TitleScore: titleScore,
            ArtistScore: artistScore,
            DurationScore: durationScore,
            EditionScore: editionScore,
            IsRejected: confidence == QQMusicTrackMatchConfidence.None,
            Reason: reason);
    }

    /// <summary>
    /// 在候选列表中选出最佳匹配并完成歧义裁决；当存在等价同录音（同曲名、同版本、时长差 &lt;= 3s）且其中一个已在用户
    /// 「我喜欢」缓存中时，优先绑定用户已喜欢的那条 mid。
    /// Selects the best candidate from a pool with ambiguity checking. When equivalent recordings (same track/edition,
    /// duration within 3s) tie near the top and one is already in the user's liked cache, prefers that liked mid.
    /// </summary>
    public static QQMusicTrackMatchSelection SelectBest(
        string? queryTitle,
        string? queryArtist,
        double? queryDurationSeconds,
        IEnumerable<QQMusicTrackCandidate> candidates,
        LyricsMatchStrictness strictness = LyricsMatchStrictness.Balanced,
        bool playingFromQqMusic = false,
        string? queryAlbum = null,
        IReadOnlyList<string>? artistSeparators = null,
        IReadOnlySet<string>? preferredLikedMids = null,
        IReadOnlySet<long>? preferredLikedIds = null)
    {
        if (string.IsNullOrWhiteSpace(queryTitle))
        {
            return new QQMusicTrackMatchSelection(null, null, false, "empty-title");
        }

        var scored = new List<QQMusicTrackMatchScore>();
        var seenMids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        QQMusicTrackMatchScore? bestRejected = null;

        foreach (var candidate in candidates)
        {
            if (candidate is null || string.IsNullOrWhiteSpace(candidate.Mid) || !seenMids.Add(candidate.Mid))
            {
                continue;
            }

            var result = ScoreCandidate(queryTitle, queryArtist, queryDurationSeconds, candidate, queryAlbum, artistSeparators);
            if (!result.IsRejected && IsAcceptableForPolicy(result, strictness, playingFromQqMusic, queryDurationSeconds))
            {
                scored.Add(result);
            }
            else if (bestRejected is null || result.TotalScore > bestRejected.TotalScore)
            {
                bestRejected = result;
            }
        }

        if (scored.Count == 0)
        {
            var reason = bestRejected is null ? "no-candidates" : $"all-rejected(top={bestRejected.Reason})";
            return new QQMusicTrackMatchSelection(null, bestRejected, false, reason);
        }

        bool IsLiked(QQMusicTrackCandidate c) =>
            (preferredLikedMids is not null && preferredLikedMids.Contains(c.Mid)) ||
            (preferredLikedIds is not null && c.Id > 0 && preferredLikedIds.Contains(c.Id));

        scored.Sort((a, b) =>
        {
            var scoreCompare = b.TotalScore.CompareTo(a.TotalScore);
            if (scoreCompare != 0)
            {
                return scoreCompare;
            }

            var likedCompare = IsLiked(b.Candidate).CompareTo(IsLiked(a.Candidate));
            if (likedCompare != 0)
            {
                return likedCompare;
            }

            return a.Candidate.SearchRank.CompareTo(b.Candidate.SearchRank);
        });

        var top = scored[0];

        // Ambiguity check: only flag ambiguous when query duration is unknown AND two top-tied candidates
        // clearly represent different recordings (durations conflict by > 6 seconds).
        if (queryDurationSeconds is not > 10 && scored.Count > 1)
        {
            var topTier = scored.Where(s => top.TotalScore - s.TotalScore <= 2.0).ToList();
            var knownDurations = topTier
                .Select(s => s.Candidate.DurationMs)
                .Where(ms => ms is > 0)
                .Select(ms => ms!.Value)
                .ToArray();
            if (knownDurations.Length > 1 && knownDurations.Max() - knownDurations.Min() > 6_000)
            {
                return new QQMusicTrackMatchSelection(null, top, true, $"ambiguous-duration-spread:{knownDurations.Min()}..{knownDurations.Max()}ms");
            }
        }

        // If an equivalent recording (within 3.5 pts and same duration <= 3s) is already in the user's liked list,
        // prefer that exact mid so the heart immediately reflects the user's liked edition.
        if (preferredLikedMids is { Count: > 0 } || preferredLikedIds is { Count: > 0 })
        {
            var likedEquivalent = scored.FirstOrDefault(s =>
                IsLiked(s.Candidate) &&
                top.TotalScore - s.TotalScore <= 3.5 &&
                AreDurationsCompatible(top.Candidate.DurationMs, s.Candidate.DurationMs, maxDiffMs: 3_500));
            if (likedEquivalent is not null)
            {
                top = likedEquivalent;
            }
        }

        return new QQMusicTrackMatchSelection(top.Candidate, top, false, top.Reason);
    }

    /// <summary>
    /// 判定单条评分是否满足当前播放来源与用户严格度门槛。
    /// Checks whether a candidate score passes the threshold for the current playback source and strictness setting.
    /// </summary>
    public static bool IsAcceptableForPolicy(
        QQMusicTrackMatchScore score,
        LyricsMatchStrictness strictness,
        bool playingFromQqMusic,
        double? queryDurationSeconds)
    {
        if (score.IsRejected || score.Confidence == QQMusicTrackMatchConfidence.None)
        {
            return false;
        }

        if (playingFromQqMusic)
        {
            // Song is playing inside QQ Music right now: accept Medium+ (>= 60) once all hard safety gates passed.
            return score.Confidence >= QQMusicTrackMatchConfidence.Medium;
        }

        var hasDuration = queryDurationSeconds is > 10;
        return strictness switch
        {
            LyricsMatchStrictness.Exact => hasDuration
                ? score.Confidence >= QQMusicTrackMatchConfidence.Exact
                : score.TotalScore >= 80,
            LyricsMatchStrictness.Strict => hasDuration
                ? score.TotalScore >= 85
                : score.TotalScore >= 78,
            _ => score.Confidence >= QQMusicTrackMatchConfidence.High
        };
    }

    /// <summary>
    /// 供 Smartbox 预筛与别名策略复用的快速版本分类接口。
    /// Classifies recording edition flags from a track title (shared with Smartbox pre-filtering and liked-alias policy).
    /// </summary>
    public static QQMusicTrackEditionFlags DetectEditionFlags(string? title) =>
        string.IsNullOrWhiteSpace(title) ? QQMusicTrackEditionFlags.None : ParseTitle(title).Editions;

    /// <summary>
    /// 供 Smartbox 预筛与别名策略复用的核心曲名归一（剥离透明标签、分级、括号脚注与标点，繁转简、小写紧凑）。
    /// Core title normalization shared with Smartbox pre-filtering and liked-alias policy.
    /// </summary>
    public static string NormalizeCoreTitleCompact(string? title) =>
        string.IsNullOrWhiteSpace(title) ? string.Empty : ParseTitle(title).CoreCompact;

    /// <summary>
    /// 供 Smartbox 预筛与别名策略复用的快速歌手重叠检测（无子串误判，支持中英脚本边界拆词与括号别名）。
    /// Fast artist credit overlap check shared with Smartbox pre-filtering and liked-alias policy.
    /// </summary>
    public static bool HasArtistOverlap(
        string? leftArtist,
        string? rightArtist,
        IReadOnlyList<string>? artistSeparators = null)
    {
        var left = ExtractArtistCredits(
            string.IsNullOrWhiteSpace(leftArtist) ? [] : [leftArtist],
            [],
            artistSeparators);
        var right = ExtractArtistCredits(
            string.IsNullOrWhiteSpace(rightArtist) ? [] : [rightArtist],
            [],
            artistSeparators);
        if (left.Count == 0 || right.Count == 0)
        {
            return false;
        }

        return left.Any(l => right.Any(r => l.Overlaps(r)));
    }

    /// <summary>剥离 HTML 高亮标签（如搜索接口返回的 <c>&lt;em&gt;</c>）。/ Strips HTML highlight tags such as <c>&lt;em&gt;</c>.</summary>
    public static string StripHtml(string? text) =>
        string.IsNullOrWhiteSpace(text) ? string.Empty : HtmlTagRegex.Replace(text, string.Empty);

    private static QQMusicTrackMatchScore Reject(QQMusicTrackCandidate candidate, string reason) =>
        new(candidate, 0, QQMusicTrackMatchConfidence.None, 0, 0, 0, 0, true, reason);

    private static QQMusicTrackMatchConfidence ClassifyConfidence(double totalScore) => totalScore switch
    {
        >= 95 => QQMusicTrackMatchConfidence.Exact,
        >= 75 => QQMusicTrackMatchConfidence.High,
        >= 60 => QQMusicTrackMatchConfidence.Medium,
        >= 45 => QQMusicTrackMatchConfidence.Low,
        _ => QQMusicTrackMatchConfidence.None
    };

    private static bool AreDurationsCompatible(int? leftMs, int? rightMs, int maxDiffMs) =>
        leftMs is not > 0 || rightMs is not > 0 || Math.Abs(leftMs.Value - rightMs.Value) <= maxDiffMs;

    private static (double Score, bool Matched, string Reason) ScoreTitles(TitleProfile query, TitleProfile candidate)
    {
        if (string.IsNullOrEmpty(query.CoreCompact) || string.IsNullOrEmpty(candidate.CoreCompact))
        {
            return (0, false, "empty-core");
        }

        if (string.Equals(query.FullCompact, candidate.FullCompact, StringComparison.Ordinal))
        {
            return (45, true, "exact-full");
        }

        if (string.Equals(query.CoreCompact, candidate.CoreCompact, StringComparison.Ordinal))
        {
            return (42, true, "exact-core");
        }

        if (!string.IsNullOrEmpty(candidate.BaseNameCompact) &&
            string.Equals(query.CoreCompact, candidate.BaseNameCompact, StringComparison.Ordinal))
        {
            return (42, true, "exact-base");
        }

        if (query.AliasesCompact.Overlaps(candidate.AliasesCompact))
        {
            return (40, true, "alias-exact");
        }

        // Short titles (<= 4 chars like "Shh", "Hero", "Stay") MUST match their core exactly to prevent
        // false matches like "Shh" <-> "She" or "Hero" <-> "Zero".
        var minLen = Math.Min(query.CoreCompact.Length, candidate.CoreCompact.Length);
        if (minLen <= 4)
        {
            return (0, false, $"short-core-diff:{query.CoreCompact}!={candidate.CoreCompact}");
        }

        var similarity = ComputeNormalizedSimilarity(query.CoreCompact, candidate.CoreCompact);
        if (similarity >= 0.85)
        {
            var score = 32 + (similarity - 0.85) / 0.15 * 6.0;
            return (score, true, $"fuzzy:{similarity:F2}");
        }

        return (0, false, $"low-sim:{similarity:F2}");
    }

    private static (double Score, bool Matched, string Reason) ScoreArtists(
        List<HashSet<string>> queryCredits,
        List<HashSet<string>> candidateCredits)
    {
        if (queryCredits.Count == 0)
        {
            // Without an artist on the playing snapshot, title-only matching is too risky for a write operation.
            return (0, false, "empty-query-artist");
        }

        if (candidateCredits.Count == 0)
        {
            return (0, false, "empty-candidate-artist");
        }

        var unmatchedCandidateIndexes = Enumerable.Range(0, candidateCredits.Count).ToList();
        var matched = 0;

        foreach (var expected in queryCredits)
        {
            var hitIndex = unmatchedCandidateIndexes.FindIndex(idx => candidateCredits[idx].Overlaps(expected));
            if (hitIndex >= 0)
            {
                matched++;
                unmatchedCandidateIndexes.RemoveAt(hitIndex);
            }
        }

        if (matched == 0)
        {
            return (0, false, "zero-overlap");
        }

        var queryCoverage = (double)matched / queryCredits.Count;
        var candidateCoverage = (double)matched / candidateCredits.Count;
        var f1 = 2.0 * queryCoverage * candidateCoverage / (queryCoverage + candidateCoverage);

        if (matched == queryCredits.Count && matched == candidateCredits.Count)
        {
            return (35.0, true, $"exact-{matched}/{queryCredits.Count}");
        }

        var score = Math.Round(35.0 * f1, 2);
        return (score, true, $"overlap-{matched}/{queryCredits.Count}vs{candidateCredits.Count}");
    }

    private static (double Score, bool Rejected, string Reason) ScoreDuration(
        double? queryDurationSeconds,
        int? candidateDurationMs)
    {
        if (queryDurationSeconds is not > 10 || candidateDurationMs is not > 10_000)
        {
            return (0, false, "unknown");
        }

        var diff = Math.Abs(queryDurationSeconds.Value - candidateDurationMs.Value / 1000.0);
        if (diff <= 2.5)
        {
            return (25.0, false, $"close:{diff:F1}s");
        }

        if (diff <= 6.0)
        {
            return (12.0, false, $"near:{diff:F1}s");
        }

        if (diff <= 15.0)
        {
            return (0.0, false, $"ok:{diff:F1}s");
        }

        if (diff <= 30.0)
        {
            return (-25.0, false, $"far:{diff:F1}s");
        }

        return (-40.0, true, $"extreme:{diff:F1}s");
    }

    private static double ScoreEditionAndMetadata(
        TitleProfile query,
        TitleProfile candidate,
        string? queryAlbum,
        string? candidateAlbum,
        int searchRank)
    {
        double score = 0;

        if (query.Editions != QQMusicTrackEditionFlags.None && query.Editions == candidate.Editions)
        {
            score += 6.0;
        }

        if (query.Rating != QQMusicTrackRating.None || candidate.Rating != QQMusicTrackRating.None)
        {
            if (query.Rating == candidate.Rating)
            {
                score += 6.0;
            }
            else if (query.Rating != QQMusicTrackRating.None && candidate.Rating != QQMusicTrackRating.None)
            {
                // Explicit vs Clean direct conflict.
                score -= 15.0;
            }
            else
            {
                // One side carries "(Explicit)"/"(Clean)" while the other omits the label.
                // Prefer exact-labeled match without blocking an untagged catalog entry.
                score -= 2.0;
            }
        }

        if (!string.IsNullOrWhiteSpace(queryAlbum) && !string.IsNullOrWhiteSpace(candidateAlbum))
        {
            var leftAlbum = CollapseCompactKey(StripAllParentheticals(queryAlbum));
            var rightAlbum = CollapseCompactKey(StripAllParentheticals(candidateAlbum));
            if (leftAlbum.Length > 0 && string.Equals(leftAlbum, rightAlbum, StringComparison.Ordinal))
            {
                score += 5.0;
            }
        }

        // Micro tie-breaker favoring higher catalog rank only when scores are otherwise identical.
        score += Math.Max(0, 1.0 - Math.Max(0, searchRank) * 0.05);
        return score;
    }

    private static TitleProfile ParseTitle(string rawTitle, string? baseName = null, string? subtitle = null)
    {
        var cleaned = StripHtml(rawTitle).Trim();
        var cleanedBase = StripHtml(baseName).Trim();
        var cleanedSubtitle = StripHtml(subtitle).Trim();

        var editions = QQMusicTrackEditionFlags.None;
        var rating = QQMusicTrackRating.None;
        var featuredCredits = new List<string>();
        var aliasesCompact = new HashSet<string>(StringComparer.Ordinal);

        // Extract featured guest credits from title before stripping parentheticals.
        foreach (Match match in FeaturedCreditRegex.Matches(cleaned))
        {
            var guest = match.Groups["guest"].Value.Trim();
            if (guest.Length > 0)
            {
                featuredCredits.Add(guest);
            }
        }

        // Inspect all parenthetical/bracketed segments for edition flags, ratings, and cross-script aliases.
        var stripped = cleaned;
        var mainWithoutParens = StripAllParentheticals(cleaned).Trim();
        var hasOutsideCore = CollapseCompactKey(mainWithoutParens).Length > 0;

        if (hasOutsideCore)
        {
            foreach (Match match in ParentheticalSegmentRegex.Matches(cleaned))
            {
                var inner = match.Groups["inner"].Value.Trim();
                if (inner.Length == 0)
                {
                    continue;
                }

                ClassifyMetadataText(inner, ref editions, ref rating);

                // Cross-script alias inside parentheses (e.g. "SHH (嘘)" or "红豆 (Red Bean)") when not an edition/transparent tag.
                if (ClassifySingleSegmentEditions(inner) == QQMusicTrackEditionFlags.None &&
                    !TransparentSegmentRegex.IsMatch(inner) &&
                    !ExplicitRatingRegex.IsMatch(inner) &&
                    !CleanRatingRegex.IsMatch(inner) &&
                    CjkCharRegex.IsMatch(mainWithoutParens) != CjkCharRegex.IsMatch(inner))
                {
                    var aliasKey = CollapseCompactKey(inner);
                    if (aliasKey.Length >= 2)
                    {
                        aliasesCompact.Add(aliasKey);
                    }
                }
            }

            stripped = mainWithoutParens;
        }

        // Inspect trailing dash/pipe suffix (e.g. "Hero - Live", "Hero - DJ Remix", "Hero - Acoustic Version").
        while (true)
        {
            var dashMatch = TrailingDashSuffixRegex.Match(stripped);
            if (!dashMatch.Success)
            {
                break;
            }

            var prefix = stripped[..dashMatch.Index].Trim();
            var suffix = dashMatch.Groups["suffix"].Value.Trim();
            if (CollapseCompactKey(prefix).Length == 0 || suffix.Length == 0)
            {
                break;
            }

            var suffixEditions = QQMusicTrackEditionFlags.None;
            var suffixRating = QQMusicTrackRating.None;
            ClassifyMetadataText(suffix, ref suffixEditions, ref suffixRating);

            var isFeatured = FeaturedCreditRegex.IsMatch(" - " + suffix);
            if (suffixEditions != QQMusicTrackEditionFlags.None ||
                suffixRating != QQMusicTrackRating.None ||
                TransparentSegmentRegex.IsMatch(suffix) ||
                isFeatured)
            {
                editions |= suffixEditions;
                if (rating == QQMusicTrackRating.None && suffixRating != QQMusicTrackRating.None)
                {
                    rating = suffixRating;
                }

                stripped = prefix;
                continue;
            }

            break;
        }

        // Inspect trailing bare edition words (e.g. "晴天 伴奏", "Hero DJ版", "Hero Remix") without touching leading words like "Live Forever".
        while (true)
        {
            var wordMatch = TrailingEditionWordRegex.Match(stripped);
            if (!wordMatch.Success)
            {
                break;
            }

            var prefix = stripped[..wordMatch.Index].Trim();
            var suffix = wordMatch.Groups["suffix"].Value.Trim();
            if (CollapseCompactKey(prefix).Length == 0)
            {
                break;
            }

            ClassifyMetadataText(suffix, ref editions, ref rating);
            stripped = prefix;
        }

        // Also inspect subtitle (if provided) for edition/rating cues without polluting the core title.
        if (cleanedSubtitle.Length > 0)
        {
            ClassifyMetadataText(cleanedSubtitle, ref editions, ref rating);
        }

        var cleanSearchTitle = string.IsNullOrWhiteSpace(stripped) ? cleaned : stripped;
        var coreCompact = CollapseCompactKey(cleanSearchTitle);
        var fullCompact = CollapseCompactKey(cleaned);
        var baseCompact = string.IsNullOrWhiteSpace(cleanedBase)
            ? string.Empty
            : CollapseCompactKey(StripAllParentheticals(cleanedBase));

        if (coreCompact.Length > 0)
        {
            aliasesCompact.Add(coreCompact);
        }

        if (baseCompact.Length > 0)
        {
            aliasesCompact.Add(baseCompact);
        }

        return new TitleProfile(
            CleanSearchTitle: cleanSearchTitle,
            CoreCompact: coreCompact,
            FullCompact: fullCompact,
            BaseNameCompact: baseCompact,
            Editions: editions,
            Rating: rating,
            FeaturedCredits: featuredCredits,
            AliasesCompact: aliasesCompact);
    }

    private static void ClassifyMetadataText(
        string text,
        ref QQMusicTrackEditionFlags editions,
        ref QQMusicTrackRating rating)
    {
        // Split pipe/slash/comma-joined segments like "Acoustic Version|Explicit" so every sub-tag is classified accurately.
        var parts = text.Split(['|', '/', ',', '，', '·', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts.Length > 0 ? parts : [text])
        {
            editions |= ClassifySingleSegmentEditions(part);

            if (ExplicitRatingRegex.IsMatch(part))
            {
                rating = QQMusicTrackRating.Explicit;
            }
            else if (CleanRatingRegex.IsMatch(part) && rating == QQMusicTrackRating.None)
            {
                rating = QQMusicTrackRating.Clean;
            }
        }
    }

    private static QQMusicTrackEditionFlags ClassifySingleSegmentEditions(string part)
    {
        var flags = QQMusicTrackEditionFlags.None;
        if (LiveEditionRegex.IsMatch(part)) flags |= QQMusicTrackEditionFlags.Live;
        if (DjEditionRegex.IsMatch(part)) flags |= QQMusicTrackEditionFlags.Dj;
        if (RemixEditionRegex.IsMatch(part)) flags |= QQMusicTrackEditionFlags.Remix;
        if (CoverEditionRegex.IsMatch(part)) flags |= QQMusicTrackEditionFlags.Cover;
        if (InstrumentalEditionRegex.IsMatch(part)) flags |= QQMusicTrackEditionFlags.Instrumental;
        if (AcousticEditionRegex.IsMatch(part)) flags |= QQMusicTrackEditionFlags.Acoustic;
        if (SpeedEditRegex.IsMatch(part)) flags |= QQMusicTrackEditionFlags.SpeedEdit;
        if (AlternateCutRegex.IsMatch(part)) flags |= QQMusicTrackEditionFlags.AlternateCut;
        return flags;
    }

    private static string GetPrimaryEditionQueryKeyword(QQMusicTrackEditionFlags editions)
    {
        if (editions.HasFlag(QQMusicTrackEditionFlags.Acoustic)) return "Acoustic";
        if (editions.HasFlag(QQMusicTrackEditionFlags.Live)) return "Live";
        if (editions.HasFlag(QQMusicTrackEditionFlags.Remix)) return "Remix";
        if (editions.HasFlag(QQMusicTrackEditionFlags.Instrumental)) return "伴奏";
        if (editions.HasFlag(QQMusicTrackEditionFlags.Dj)) return "DJ";
        if (editions.HasFlag(QQMusicTrackEditionFlags.Cover)) return "Cover";
        return string.Empty;
    }

    private static List<string> ExtractSearchArtistNames(
        string rawArtist,
        IReadOnlyList<string> featuredCredits,
        IReadOnlyList<string>? artistSeparators)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddName(string? segment)
        {
            var cleaned = TrackMetadataNormalizer.CleanArtistChannelNoise(StripHtml(segment)).Trim();
            if (cleaned.Length > 0 && seen.Add(cleaned))
            {
                names.Add(cleaned);
            }
        }

        if (!string.IsNullOrWhiteSpace(rawArtist))
        {
            var primarySplits = artistSeparators is { Count: > 0 }
                ? ArtistSeparatorPolicy.Split(rawArtist, artistSeparators)
                : [rawArtist];

            foreach (var part in primarySplits)
            {
                foreach (var sub in ArtistWordSeparatorRegex.Split(part))
                {
                    AddName(sub);
                }
            }
        }

        foreach (var guest in featuredCredits)
        {
            foreach (var sub in ArtistWordSeparatorRegex.Split(guest))
            {
                AddName(sub);
            }
        }

        return names;
    }

    private static IEnumerable<string> ExtractArtistSearchAliases(string artistName)
    {
        var trimmed = artistName.Trim();
        var outer = StripAllParentheticals(trimmed).Trim();
        if (outer.Length > 0 && !string.Equals(outer, trimmed, StringComparison.OrdinalIgnoreCase))
        {
            yield return outer;
        }

        foreach (Match match in ParentheticalSegmentRegex.Matches(trimmed))
        {
            var inner = match.Groups["inner"].Value.Trim();
            if (inner.Length >= 2)
            {
                yield return inner;
            }
        }

        // Mixed CJK + Latin name (e.g. "桃德李Todd Li"): expose both the CJK run and Latin run for search fallback.
        if (CjkCharRegex.IsMatch(outer) && LatinLetterRegex.IsMatch(outer))
        {
            foreach (Match run in ScriptBoundaryRunRegex.Matches(outer))
            {
                var value = run.Value.Trim();
                if (value.Length >= 2 && !string.Equals(value, outer, StringComparison.OrdinalIgnoreCase))
                {
                    yield return value;
                }
            }
        }
    }

    private static List<HashSet<string>> ExtractArtistCredits(
        IEnumerable<string> artists,
        IReadOnlyList<string> featuredCredits,
        IReadOnlyList<string>? artistSeparators)
    {
        var result = new List<HashSet<string>>();
        var effectiveSeparators = artistSeparators is { Count: > 0 }
            ? artistSeparators
            : ArtistSeparatorSettings.Default.Separators;

        var rawItems = artists
            .Where(static a => !string.IsNullOrWhiteSpace(a))
            .Select(static a => TrackMetadataNormalizer.CleanArtistChannelNoise(StripHtml(a)))
            .Concat(featuredCredits);

        foreach (var item in rawItems)
        {
            var firstPass = ArtistSeparatorPolicy.Split(item, effectiveSeparators);
            foreach (var piece in firstPass)
            {
                var subPieces = ArtistWordSeparatorRegex.Split(piece);
                foreach (var rawCredit in subPieces)
                {
                    var credit = rawCredit.Trim();
                    if (credit.Length == 0)
                    {
                        continue;
                    }

                    var aliases = BuildArtistAliasSet(credit);
                    if (aliases.Count == 0)
                    {
                        continue;
                    }

                    if (!result.Any(existing => existing.Overlaps(aliases)))
                    {
                        result.Add(aliases);
                    }
                }
            }
        }

        return result;
    }

    private static HashSet<string> BuildArtistAliasSet(string credit)
    {
        var aliases = new HashSet<string>(StringComparer.Ordinal);

        void AddAlias(string? text, int minLength = 1)
        {
            var key = CollapseCompactKey(text);
            if (key.Length >= minLength)
            {
                aliases.Add(key);
            }
        }

        AddAlias(credit);

        var outer = StripAllParentheticals(credit).Trim();
        if (outer.Length > 0)
        {
            AddAlias(outer);
        }

        foreach (Match match in ParentheticalSegmentRegex.Matches(credit))
        {
            var inner = match.Groups["inner"].Value.Trim();
            if (inner.Length > 0)
            {
                AddAlias(inner, minLength: 2);
            }
        }

        // Script-boundary decomposition for mixed CJK + Latin stage names (e.g., "桃德李Todd Li" -> {"桃德李", "toddli"}).
        if (CjkCharRegex.IsMatch(outer) && LatinLetterRegex.IsMatch(outer))
        {
            foreach (Match run in ScriptBoundaryRunRegex.Matches(outer))
            {
                var piece = run.Value.Trim();
                AddAlias(piece, minLength: 2);
            }
        }

        return aliases;
    }

    private static string NormalizeArtistSpacingForQuery(string artist)
    {
        if (string.IsNullOrWhiteSpace(artist))
        {
            return string.Empty;
        }

        return MultiSpaceRegex.Replace(
            artist.Replace('/', ' ').Replace('、', ' ').Replace(';', ' ').Replace('；', ' '),
            " ").Trim();
    }

    private static string StripAllParentheticals(string text)
    {
        var builder = new StringBuilder(text.Length);
        var depth = 0;
        foreach (var ch in text)
        {
            if (ch is '(' or '（' or '[' or '【' or '「')
            {
                depth++;
                continue;
            }

            if (ch is ')' or '）' or ']' or '】' or '」')
            {
                if (depth > 0)
                {
                    depth--;
                }

                continue;
            }

            if (depth == 0)
            {
                builder.Append(ch);
            }
        }

        return builder.ToString();
    }

    private static string CollapseCompactKey(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var simplified = ToSimplifiedChineseSafe(text.Normalize(NormalizationForm.FormKC));
        var folded = FoldLatinDiacritics(simplified);
        var builder = new StringBuilder(folded.Length);
        foreach (var ch in folded)
        {
            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(char.ToLower(ch, CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString();
    }

    private static string ToSimplifiedChineseSafe(string text)
    {
        try
        {
            return text.ToSC(true);
        }
        catch
        {
            return text;
        }
    }

    /// <summary>
    /// 折叠拉丁字母变音符（如 <c>Ledé</c> → <c>Lede</c>），同时严格保留日文浊音符与韩文音节不受影响。
    /// Folds Latin diacritics (e.g., <c>Ledé</c> → <c>Lede</c>) while leaving Japanese dakuten and Korean syllables intact.
    /// </summary>
    private static string FoldLatinDiacritics(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        var lastBaseIsLatin = false;

        foreach (var ch in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                if (!lastBaseIsLatin)
                {
                    builder.Append(ch);
                }

                continue;
            }

            lastBaseIsLatin = ch <= '\u024F' && char.IsLetter(ch);
            builder.Append(ch);
        }

        return builder.ToString().Normalize(NormalizationForm.FormKC);
    }

    private static double ComputeNormalizedSimilarity(string left, string right)
    {
        var maxLen = Math.Max(left.Length, right.Length);
        if (maxLen == 0)
        {
            return 1.0;
        }

        var distance = ComputeLevenshteinDistance(left, right);
        return Math.Max(0.0, 1.0 - (double)distance / maxLen);
    }

    private static int ComputeLevenshteinDistance(string left, string right)
    {
        var prev = new int[right.Length + 1];
        var curr = new int[right.Length + 1];
        for (var j = 0; j <= right.Length; j++)
        {
            prev[j] = j;
        }

        for (var i = 1; i <= left.Length; i++)
        {
            curr[0] = i;
            for (var j = 1; j <= right.Length; j++)
            {
                var cost = left[i - 1] == right[j - 1] ? 0 : 1;
                curr[j] = Math.Min(
                    Math.Min(curr[j - 1] + 1, prev[j] + 1),
                    prev[j - 1] + cost);
            }

            (prev, curr) = (curr, prev);
        }

        return prev[right.Length];
    }

    private sealed record TitleProfile(
        string CleanSearchTitle,
        string CoreCompact,
        string FullCompact,
        string BaseNameCompact,
        QQMusicTrackEditionFlags Editions,
        QQMusicTrackRating Rating,
        List<string> FeaturedCredits,
        HashSet<string> AliasesCompact);
}
