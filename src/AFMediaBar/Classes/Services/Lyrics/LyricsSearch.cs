using System.Text;
using System.Text.RegularExpressions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;
using Lyricify.Lyrics.Models;
using Lyricify.Lyrics.Searchers;
using Lyricify.Lyrics.Searchers.Helpers;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>
/// 歌词请求与库之间的两件共用工作：把请求转成曲目元数据，以及按匹配评分做一次搜索。
/// The two shared jobs between a lyric request and the library: turning the request into track metadata and running one
/// search guarded by the match score.
/// </summary>
public static class LyricsSearch
{
    private static readonly Regex TitleNoiseRegex = new(
        @"\s*[\(\[（【](?:feat\.|ft\.|with\b|Live|Remix|Cover|伴奏|纯音乐|电影|电视剧|网剧|动漫|片尾|片头|主题曲|插曲|推广曲|原声)[^\)\]）】]*[\)\]）】]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TrailingNoiseRegex = new(
        @"\s*-\s*(?:Live|Remix|Cover|伴奏|纯音乐|主题曲|片尾曲).*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // 未配置分隔符时的内置回退：与 ArtistSeparatorSettings.Default 保持同一组字符。
    // The built-in fallback when no configured separators are given: the same characters as ArtistSeparatorSettings.Default.
    private static readonly char[] ArtistSeparators = ['/', '、', ',', '&', '\\', ';'];

    /// <summary>
    /// 清洗曲名中的噪音标记（如 feat.、影视主题曲、Live、伴奏等）。
    /// Cleans noise tags from track title (e.g. feat., OST, Live, instrumental, etc.).
    /// </summary>
    public static string CleanTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var cleaned = TitleNoiseRegex.Replace(TrackMetadataNormalizer.StripVideoNoise(title), string.Empty);
        cleaned = TrailingNoiseRegex.Replace(cleaned, string.Empty);
        cleaned = cleaned.Trim();

        return string.IsNullOrEmpty(cleaned) ? title.Trim() : cleaned;
    }

    private static readonly Regex ArtistParenthesesRegex = new(
        @"(?<=\S)\s*[\(\[（【][^\)\]）】]+[\)\]）】]$",
        RegexOptions.Compiled);

    private static readonly Regex ArtistAliasRegex = new(
        @"(?<=\S)\s*[\(\[（【]([^\)\]）】]+)[\)\]）】]$",
        RegexOptions.Compiled);

    /// <summary>
    /// 提取复合歌手中的第一主歌手，并剥离外文/别名括号后缀（如 "일레인 (Elaine Kim)" -> "일레인"）。
    /// 切分规则来自 <see cref="ArtistSeparatorPolicy"/>：传入了用户配置的分隔符就按它切（支持多字符），
    /// 未传入时保持升级前的内置单字符集——既有调用（含测试）行为不变。
    /// Extracts the primary artist from a composite artist string and strips alias/parenthesis suffixes. The split follows
    /// <see cref="ArtistSeparatorPolicy"/>: configured separators are used when given (multi-character supported); without them the
    /// built-in single-character set keeps the pre-feature behaviour, so existing callers (and tests) stay unchanged.
    /// </summary>
    public static string CleanArtist(string? artist, IReadOnlyList<string>? artistSeparators = null)
    {
        if (string.IsNullOrWhiteSpace(artist))
        {
            return string.Empty;
        }

        // 未传分隔符（旧调用方、直参测试）走内置单字符集，行为与升级前一致；
        // 传了分隔符就完全按用户配置切（多字符、字面量、Ordinal）。
        // Without separators (legacy callers, direct test calls) the built-in single-character set keeps the pre-feature
        // behaviour; with separators configured the split follows the user's list exactly (multi-character, literal, Ordinal).
        var primary = artistSeparators is { Count: > 0 }
            ? ArtistSeparatorPolicy.PrimaryArtist(TrackMetadataNormalizer.CleanArtistChannelNoise(artist), artistSeparators)
            : SplitWithBuiltInSeparators(TrackMetadataNormalizer.CleanArtistChannelNoise(artist));
        var stripped = ArtistParenthesesRegex.Replace(primary, string.Empty).Trim();
        return string.IsNullOrEmpty(stripped) ? primary : stripped;
    }

    /// <summary>按内置单字符集取主歌手（<see cref="ArtistSeparatorSettings.Default"/> 的同组字符）。/ Splits by the built-in single-character set (the same characters as <see cref="ArtistSeparatorSettings.Default"/>).</summary>
    private static string SplitWithBuiltInSeparators(string artist)
    {
        var parts = artist.Split(ArtistSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length > 0 ? parts[0] : artist.Trim();
    }

    /// <summary>
    /// 提取歌手括号中的副别名（如从 "일레인 (Elaine Kim)" 提取 "Elaine Kim"）。
    /// Extracts the secondary alias within artist parentheses.
    /// </summary>
    public static string? ExtractArtistAlias(string? artist)
    {
        if (string.IsNullOrWhiteSpace(artist))
        {
            return null;
        }

        var match = ArtistAliasRegex.Match(artist.Trim());
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }

    /// <summary>
    /// 把歌词请求转成曲目元数据；时长优先取调用方传入的值，其次取请求自身的值。
    /// Converts a lyric request into track metadata; the duration comes from the caller when given, otherwise from the request.
    /// </summary>
    /// <param name="request">歌词请求 / Lyric request.</param>
    /// <param name="durationSeconds">调用方已知的时长（秒）/ Duration in seconds known by the caller.</param>
    public static TrackMetadata ToTrackMetadata(LyricsRequest? request, double? durationSeconds = null) => new()
    {
        Title = request?.Title,
        Artist = request?.Artist,
        Album = request?.Album,
        DurationMs = ToDurationMilliseconds(durationSeconds ?? request?.DurationSeconds)
    };

    /// <summary>
    /// 秒转毫秒；无效或非正数返回 null。
    /// Converts seconds into milliseconds, returning null for an invalid or non-positive value.
    /// </summary>
    public static int? ToDurationMilliseconds(double? durationSeconds) =>
        durationSeconds is { } seconds && seconds > 0 && seconds <= int.MaxValue / 1000d
            ? (int)Math.Round(seconds * 1000)
            : null;

    /// <summary>Search using the player's metadata and its configured minimum score.</summary>
    public static Task<ISearchResult?> MatchAsync(
        TrackMetadata track,
        Searchers searcher,
        CompareHelper.MatchType minimumMatch,
        CancellationToken cancellationToken) =>
        FindAsync(track, searcher.GetSearcher().SearchForResults, minimumMatch, cancellationToken, null,
            includeAliases: false);

    /// <summary>Try distinct catalog queries, verifying every candidate against the same original recording.</summary>
    public static Task<ISearchResult?> MatchWithFallbackAsync(
        TrackMetadata track,
        Searchers searcher,
        CompareHelper.MatchType minimumMatch,
        CancellationToken cancellationToken,
        IReadOnlyList<string>? artistSeparators = null) =>
        FindAsync(track, searcher.GetSearcher().SearchForResults, minimumMatch, cancellationToken, artistSeparators);

    // Leave room in a 3.5s lyric-source window for the actual lyric download.
    private static readonly TimeSpan SearchBudget = TimeSpan.FromMilliseconds(2350);
    private static readonly TimeSpan SearchHedgeDelay = TimeSpan.FromMilliseconds(1050);

    internal static async Task<ISearchResult?> FindAsync(
        TrackMetadata track, Func<string, Task<List<ISearchResult>?>> search, CompareHelper.MatchType minimumMatch,
        CancellationToken cancellationToken, IReadOnlyList<string>? artistSeparators = null, bool includeAliases = true,
        TimeSpan? hedgeDelay = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(track.Title))
            return null;

        // Artwork intentionally uses a looser match and a separate timing budget. Do not
        // change its behavior just to improve provider fallback during lyric retrieval.
        var boundedRecordingSearch = includeAliases && minimumMatch >= CompareHelper.MatchType.High;
        using var searchWindow = boundedRecordingSearch
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : null;
        searchWindow?.CancelAfter(SearchBudget);
        var searchToken = searchWindow?.Token ?? cancellationToken;
        var keywords = Queries(track, artistSeparators, includeAliases).Distinct(StringComparer.OrdinalIgnoreCase);
        var tentative = new List<ISearchResult>();

        async Task<List<ISearchResult>?> Read(string query)
        {
            try
            {
                // The SDK has no transport cancellation. Observe late faults without waiting
                // beyond our window, and never free a slot just because its hedge timer fired.
                LyricifyHttpTimeoutConfig.EnsureConfigured();
                return await LyricifyHttpTimeoutConfig.AwaitObservingFaultAsync(search(query), searchToken)
                    .ConfigureAwait(false);
            }
            catch (Exception)
            {
                return null; // The caller checks its cancellation separately.
            }
        }

        async IAsyncEnumerable<List<ISearchResult>?> ReadCandidates()
        {
            if (!boundedRecordingSearch)
            {
                foreach (var keyword in keywords)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    yield return await Read(keyword).ConfigureAwait(false);
                }
                yield break;
            }

            using var remaining = keywords.GetEnumerator();
            var hasNext = remaining.MoveNext();
            var pending = new List<Task<List<ISearchResult>?>>(2);
            void StartNext()
            {
                pending.Add(Read(remaining.Current));
                hasNext = remaining.MoveNext();
            }

            while (!searchToken.IsCancellationRequested && (hasNext || pending.Count > 0))
            {
                if (pending.Count == 0)
                    StartNext();
                if (pending.Count == 1 && hasNext && !pending[0].IsCompleted)
                {
                    // A slow first query gets a second lane, not a shorter deadline.
                    var hedge = Task.Delay(hedgeDelay ?? SearchHedgeDelay, searchToken);
                    if (await Task.WhenAny(pending[0], hedge).ConfigureAwait(false) == hedge &&
                        !searchToken.IsCancellationRequested && !pending[0].IsCompleted)
                    {
                        StartNext();
                    }
                }

                var completed = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(completed);
                yield return await completed.ConfigureAwait(false);
            }
        }

        try
        {
            await foreach (var candidates in ReadCandidates().ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (candidates is null)
                    continue;

                var best = SelectRecording(track, candidates, minimumMatch, out var ambiguous, artistSeparators);
                if (ambiguous)
                    return null;
                if (best is null)
                    continue;
                if (!boundedRecordingSearch || !HasConflictingAlbum(track, best) ||
                    best.MatchType > CompareHelper.MatchType.High)
                    return best;

                // Compilations can contain the same recording. Keep this as a Balanced fallback
                // rather than letting it hide the actual release from a later query.
                tentative.Add(best);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return SelectRecording(track, tentative, minimumMatch, out _, artistSeparators);
        }
        finally
        {
            searchWindow?.Cancel();
        }
    }

    private static bool HasConflictingAlbum(TrackMetadata track, ISearchResult result) =>
        !string.IsNullOrWhiteSpace(track.Album) && !string.IsNullOrWhiteSpace(result.Album) &&
        !string.Equals(track.Album.Trim().Normalize(NormalizationForm.FormKC),
            result.Album.Trim().Normalize(NormalizationForm.FormKC), StringComparison.OrdinalIgnoreCase);

    internal static ISearchResult? SelectRecording(
        TrackMetadata track, IEnumerable<ISearchResult> candidates, CompareHelper.MatchType minimumMatch,
        out bool ambiguous, IReadOnlyList<string>? artistSeparators = null)
    {
        // OnlineArtworkService asks for Low and also supports title-only searches.
        var recordingRequired = minimumMatch >= CompareHelper.MatchType.High;
        var matches = candidates.Select(candidate => (Candidate: candidate,
                Score: recordingRequired ? LyricsMatchPolicy.Evaluate(track, candidate, artistSeparators)
                                         : CompareHelper.CompareTrack(track, candidate)))
            .Where(match => match.Score != CompareHelper.MatchType.NoMatch && match.Score >= minimumMatch)
            .OrderByDescending(match => match.Score)
            .ThenBy(match => track.DurationMs is > 0 && match.Candidate.DurationMs is > 0
                ? Math.Abs((long)track.DurationMs.Value - match.Candidate.DurationMs.Value) : long.MaxValue)
            .ToArray();

        ambiguous = false;
        if (matches.Length == 0)
            return null;
        var (best, bestScore) = matches[0];
        if (recordingRequired && track.DurationMs is not > 0)
        {
            // Without player timing, catalog order cannot distinguish tied recordings whose timings conflict.
            var durations = matches.TakeWhile(match => match.Score == bestScore).Select(match => match.Candidate.DurationMs)
                .OfType<int>().Where(ms => ms > 0).ToArray();
            ambiguous = durations.Length > 1 &&
                CompareHelper.CompareDuration(durations.Min(), durations.Max()) == CompareHelper.DurationMatchType.NoMatch;
            if (ambiguous)
                return null;
        }
        SetScore(best, bestScore);
        return best;
    }

    private static IEnumerable<string> Queries(TrackMetadata track, IReadOnlyList<string>? separators, bool includeAliases)
    {
        var artist = track.Artist?.Replace(", ", " ");
        var titleAndArtist = $"{track.Title} {artist}".Trim();
        var exact = titleAndArtist.Replace(" - ", " ").Trim();
        yield return $"{titleAndArtist} {track.Album}".Replace(" - ", " ").Trim();
        if (!includeAliases)
        {
            yield return exact;
            yield break;
        }

        var title = LyricsMatchPolicy.WithoutTitleTranslation(CleanTitle(track.Title));
        var primary = CleanArtist(track.Artist, separators);
        var cleaned = $"{title} {primary}".Replace(" - ", " ").Trim();
        var firstCredit = ArtistSeparatorPolicy.PrimaryArtist(track.Artist,
            separators is { Count: > 0 } ? separators : ArtistSeparatorSettings.Default.Separators);
        var alias = ExtractArtistAlias(firstCredit);
        var aliasQuery = alias is { Length: > 0 } ? $"{title} {alias}".Replace(" - ", " ").Trim() : null;

        if (!string.IsNullOrWhiteSpace(track.Album))
        {
            // Catalogs often index only one of the artist spellings; keep the recording's
            // album in the cleaned and alias queries instead of broadening immediately.
            yield return $"{cleaned} {track.Album}".Replace(" - ", " ").Trim();
            if (aliasQuery is not null)
                yield return $"{aliasQuery} {track.Album}".Replace(" - ", " ").Trim();
        }

        yield return exact;
        yield return cleaned;
        yield return cleaned.Normalize(NormalizationForm.FormKC);
        if (aliasQuery is not null)
            yield return aliasQuery;
    }

    // The SDK's keyword overload leaves MatchType unset. ISearchResult has a
    // protected setter; its eight concrete result types expose that setter publicly.
    private static void SetScore(ISearchResult result, CompareHelper.MatchType score)
    {
        switch (result)
        {
            case QQMusicSearchResult qq: qq.MatchType = score; break;
            case NeteaseSearchResult netease: netease.MatchType = score; break;
            case KugouSearchResult kugou: kugou.MatchType = score; break;
            case SodaMusicSearchResult soda: soda.MatchType = score; break;
            case LRCLIBSearchResult lrclib: lrclib.MatchType = score; break;
            case AppleMusicSearchResult apple: apple.MatchType = score; break;
            case MusixmatchSearchResult musixmatch: musixmatch.MatchType = score; break;
            case SpotifySearchResult spotify: spotify.MatchType = score; break;
        }
    }
}
