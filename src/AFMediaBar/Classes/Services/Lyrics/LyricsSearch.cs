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
        @"\s*[\(\[（【](?:feat\.|ft\.|with\b|Live|Remix|Cover|伴奏|纯音乐|电影|大电影|动画电影|电视剧|网剧|网络剧|动漫|动画片|动画|番剧|国漫|剧场版|游戏|手游|纪录片|综艺|广播剧|片尾|片头|主题曲|插曲|推广曲|宣传曲|概念曲|角色曲|印象曲|人物曲|原声|《[^》]+》)[^\)\]）】]*[\)\]）】]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex TrailingNoiseRegex = new(
        @"\s*[-–—]\s*(?:Live|Remix|Cover|伴奏|纯音乐|主题曲|片尾曲|片头曲|插曲|推广曲|宣传曲|概念曲|角色曲|印象曲|人物曲|原声|电影|大电影|动画电影|电视剧|网剧|网络剧|动漫|动画片|动画|番剧|国漫|剧场版|游戏|手游|纪录片|综艺|广播剧|《[^》]+》).*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // 未配置分隔符时的内置回退：与 ArtistSeparatorSettings.Default 保持同一组字符。
    // The built-in fallback when no configured separators are given: the same characters as ArtistSeparatorSettings.Default.
    private static readonly char[] ArtistSeparators = ['/', '、', ',', '&', '\\', ';'];

    /// <summary>
    /// 清洗曲名中的噪音标记（如 feat.、影视/动画插曲主题曲、Live、伴奏等）。
    /// Cleans noise tags from track title (e.g. feat., film/anime OST notes, Live, instrumental, etc.).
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

    // Leave room in a 3.5s lyric-source window for the actual lyric download, while reserving
    // a short guaranteed fallback window for album-free queries if dirty or slow album queries stall.
    private static readonly TimeSpan SearchBudget = TimeSpan.FromMilliseconds(2350);
    private static readonly TimeSpan SearchHedgeDelay = TimeSpan.FromMilliseconds(800);
    private static readonly TimeSpan AlbumFreeFallbackBudget = TimeSpan.FromMilliseconds(750);

    private readonly record struct QueryPlan(string Keyword, bool IncludesAlbum);
    private readonly record struct PendingQuery(
        QueryPlan Plan,
        Task<List<ISearchResult>?> RawTask,
        Task<List<ISearchResult>?> BoundedTask);

    internal static async Task<ISearchResult?> FindAsync(
        TrackMetadata track, Func<string, Task<List<ISearchResult>?>> search, CompareHelper.MatchType minimumMatch,
        CancellationToken cancellationToken, IReadOnlyList<string>? artistSeparators = null, bool includeAliases = true,
        TimeSpan? hedgeDelay = null, TimeSpan? searchBudget = null, TimeSpan? fallbackBudget = null,
        Func<string, CancellationToken, Task<List<ISearchResult>?>>? cancelableSearch = null, bool boundedArtwork = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(track.Title))
            return null;

        // Title-only artwork lacks the artist evidence required for recording-aware matching.
        var boundedRecordingSearch = boundedArtwork || includeAliases && minimumMatch >= CompareHelper.MatchType.High;
        using var searchWindow = boundedRecordingSearch
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : null;
        searchWindow?.CancelAfter(searchBudget ?? SearchBudget);
        var searchToken = searchWindow?.Token ?? cancellationToken;
        var plans = BuildQueryPlans(track, artistSeparators, includeAliases, boundedRecordingSearch)
            .DistinctBy(static plan => plan.Keyword, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var tentative = new List<ISearchResult>();
        var pending = new List<PendingQuery>(2);
        var nextIndex = 0;

        static async Task<List<ISearchResult>?> ObserveAsync(Task<List<ISearchResult>?> rawTask, CancellationToken token)
        {
            try
            {
                return await LyricifyHttpTimeoutConfig.AwaitObservingFaultAsync(rawTask, token)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Returning an early match cancels the parallel search lane.
                // Only the owner of a canceled search window knows if it expired.
                if (ex is not OperationCanceledException || !token.IsCancellationRequested)
                    LyricsLookupDiagnostics.Observe(ex);
                return null; // The caller checks its cancellation separately.
            }
        }

        Task<List<ISearchResult>?> StartRaw(string query, CancellationToken token)
        {
            try
            {
                // The SDK has no transport cancellation. Observe late faults without waiting
                // beyond our window, and never free a slot just because its hedge timer fired.
                LyricifyHttpTimeoutConfig.EnsureConfigured();
                var raw = cancelableSearch is null ? search(query) : cancelableSearch(query, token);
                LyricifyHttpTimeoutConfig.ObserveFault(raw);
                return raw;
            }
            catch (Exception ex)
            {
                LyricsLookupDiagnostics.Observe(ex);
                return Task.FromResult<List<ISearchResult>?>(null);
            }
        }

        void StartNext(CancellationToken token)
        {
            var plan = plans[nextIndex++];
            var raw = StartRaw(plan.Keyword, token);
            pending.Add(new PendingQuery(plan, raw, ObserveAsync(raw, token)));
        }

        try
        {
            if (!boundedRecordingSearch)
            {
                foreach (var plan in plans)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var candidates = await ObserveAsync(StartRaw(plan.Keyword, cancellationToken), cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (candidates is null)
                        continue;

                    var best = SelectRecording(track, candidates, minimumMatch, out var ambiguous, artistSeparators);
                    if (ambiguous)
                        return null;
                    if (best is not null)
                        return best;
                }

                return null;
            }

            while (!searchToken.IsCancellationRequested && (nextIndex < plans.Length || pending.Count > 0))
            {
                if (pending.Count == 0)
                    StartNext(searchToken);
                if (pending.Count == 1 && nextIndex < plans.Length && !pending[0].BoundedTask.IsCompleted)
                {
                    // A slow first query gets a second lane, not a shorter deadline.
                    var hedge = Task.Delay(hedgeDelay ?? SearchHedgeDelay, searchToken);
                    if (await Task.WhenAny(pending[0].BoundedTask, hedge).ConfigureAwait(false) == hedge &&
                        !searchToken.IsCancellationRequested && !pending[0].BoundedTask.IsCompleted)
                    {
                        StartNext(searchToken);
                    }
                }

                var completedTask = await Task.WhenAny(pending.Select(static item => item.BoundedTask)).ConfigureAwait(false);
                var completedIndex = pending.FindIndex(item => ReferenceEquals(item.BoundedTask, completedTask));
                var completedItem = pending[completedIndex];
                if (!searchToken.IsCancellationRequested || completedItem.RawTask.IsCompleted)
                    pending.RemoveAt(completedIndex);
                var candidates = await completedTask.ConfigureAwait(false);

                cancellationToken.ThrowIfCancellationRequested();
                if (candidates is null)
                    continue;

                var best = SelectRecording(track, candidates, minimumMatch, out var ambiguous, artistSeparators);
                if (ambiguous)
                    return null;
                if (best is null)
                    continue;
                if (boundedArtwork || !HasConflictingAlbum(track, best) || best.MatchType > CompareHelper.MatchType.High)
                    return best;

                // Compilations can contain the same recording. Keep this as a Balanced fallback
                // rather than letting it hide the actual release from a later query.
                tentative.Add(best);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Guaranteed album-free fallback: if dirty or stalled album-scoped queries exhausted
            // the primary search window before any album-free query completed, give one album-free
            // query a short bounded rescue window rather than returning empty.
            if (tentative.Count == 0 && !string.IsNullOrWhiteSpace(track.Album))
            {
                using var rescueWindow = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                rescueWindow.CancelAfter(fallbackBudget ?? AlbumFreeFallbackBudget);
                var inFlightAlbumFree = pending.FirstOrDefault(static item => !item.Plan.IncludesAlbum);
                Task<List<ISearchResult>?>? rescueRaw = inFlightAlbumFree.RawTask;
                if (rescueRaw is not null && cancelableSearch is not null && searchToken.IsCancellationRequested &&
                    !rescueRaw.IsCompletedSuccessfully)
                    rescueRaw = StartRaw(inFlightAlbumFree.Plan.Keyword, rescueWindow.Token);
                if (rescueRaw is null)
                {
                    for (var i = nextIndex; i < plans.Length; i++)
                    {
                        if (!plans[i].IncludesAlbum)
                        {
                            rescueRaw = StartRaw(plans[i].Keyword, rescueWindow.Token);
                            break;
                        }
                    }
                }

                if (rescueRaw is not null)
                {
                    var rescueCandidates = await ObserveAsync(rescueRaw, rescueWindow.Token).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (rescueCandidates is not null)
                    {
                        var rescueBest = SelectRecording(track, rescueCandidates, minimumMatch, out var rescueAmbiguous, artistSeparators);
                        if (rescueAmbiguous)
                            return null;
                        if (rescueBest is not null)
                            return rescueBest;
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            var result = SelectRecording(track, tentative, minimumMatch, out _, artistSeparators);
            if (result is null && searchToken.IsCancellationRequested)
                LyricsLookupDiagnostics.ObserveTimeout();
            return result;
        }
        finally
        {
            searchWindow?.Cancel();
        }
    }

    private static bool HasConflictingAlbum(TrackMetadata track, ISearchResult result) =>
        !string.IsNullOrWhiteSpace(track.Album) && !string.IsNullOrWhiteSpace(result.Album) &&
        // A translated album suffix already verified by the recording matcher should
        // not consume the entire catalog window before Kugou can start the KRC lookup.
        !(result is KugouSearchResult && track.DurationMs is > 0 && result.DurationMs is > 0 &&
          Math.Abs((long)track.DurationMs.Value - result.DurationMs.Value) <= 1500 &&
          QQMusicDesktopCatalog.SameAlbum(track.Album, result.Album, allowAlias: true)) &&
        !string.Equals(LyricsMatchPolicy.NormalizeText(track.Album),
            LyricsMatchPolicy.NormalizeText(result.Album), StringComparison.OrdinalIgnoreCase);

    internal static ISearchResult? SelectRecording(
        TrackMetadata track, IEnumerable<ISearchResult> candidates, CompareHelper.MatchType minimumMatch,
        out bool ambiguous, IReadOnlyList<string>? artistSeparators = null)
    {
        // Artwork permits a low minimum for title-only requests.
        var recordingRequired = minimumMatch >= CompareHelper.MatchType.High;
        long DurationDelta(ISearchResult candidate) => track.DurationMs is > 0 && candidate.DurationMs is > 0
            ? Math.Abs((long)track.DurationMs.Value - candidate.DurationMs.Value) : long.MaxValue;

        var matches = candidates.Select(candidate => (Candidate: candidate,
                Score: recordingRequired ? LyricsMatchPolicy.Evaluate(track, candidate, artistSeparators)
                                         : CompareHelper.CompareTrack(track, candidate)))
            .Where(match => match.Score != CompareHelper.MatchType.NoMatch && match.Score >= minimumMatch)
            .OrderByDescending(match => match.Score)
            .ThenBy(match => DurationDelta(match.Candidate))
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
        if (recordingRequired && best is QQMusicSearchResult && matches.Length > 1)
        {
            // The SDK does not expose track numbers. Do not let list order break a tie
            // between different song IDs when neither timing nor the album identifies one.
            var delta = DurationDelta(best);
            var tied = matches.TakeWhile(m => m.Score == bestScore && DurationDelta(m.Candidate) == delta)
                .Select(m => m.Candidate).OfType<QQMusicSearchResult>().ToArray();
            var sameAlbum = tied.Where(song => QQMusicDesktopCatalog.SameLabel(track.Album, song.Album,
                allowAlias: delta <= 1500)).ToArray();
            var distinct = (sameAlbum.Length > 0 ? sameAlbum : tied)
                .DistinctBy(song => string.IsNullOrWhiteSpace(song.Mid) ? song.Id : song.Mid, StringComparer.Ordinal)
                .Take(2).ToArray();
            ambiguous = distinct.Length > 1;
            if (ambiguous)
                return null;
            best = distinct[0];
        }
        SetScore(best, bestScore);
        return best;
    }

    // Search summaries may only list four performers. Do not put an entire
    // ensemble into a search box. This never changes the metadata used for scoring.
    internal static bool HasLongCredits(string? artist, IReadOnlyList<string>? separators) =>
        artist is { Length: > 0 } &&
            ArtistSeparatorPolicy.Split(artist, separators is { Count: > 0 }
                ? separators : ArtistSeparatorSettings.Default.Separators).Length > 4;

    private static IEnumerable<QueryPlan> BuildQueryPlans(
        TrackMetadata track, IReadOnlyList<string>? separators, bool includeAliases, bool recordingSearch)
    {
        var hasAlbum = !string.IsNullOrWhiteSpace(track.Album);
        var compact = recordingSearch && HasLongCredits(track.Artist, separators);
        var vocalist = recordingSearch ? QQMusicDesktopCatalog.SoundtrackVocalist(track.Artist, separators) : null;
        var primary = vocalist ?? CleanArtist(track.Artist, separators);
        var title = recordingSearch ? LyricsMatchPolicy.SearchTitleHint(track.Title)
            : LyricsMatchPolicy.WithoutTitleTranslation(CleanTitle(track.Title), searchHint: true);
        var cleaned = $"{title} {primary}".Replace(" - ", " ").Trim();
        var artist = compact ? primary : track.Artist?.Replace(", ", " ");
        if (compact || vocalist is not null)
            yield return new QueryPlan(cleaned, IncludesAlbum: false);
        // For soundtrack credits, give the verified vocalist + release the other
        // search lane before falling back to literal label and alias strings.
        if (vocalist is not null && hasAlbum)
            yield return new QueryPlan($"{cleaned} {track.Album}".Replace(" - ", " ").Trim(), IncludesAlbum: true);
        var titleAndArtist = $"{track.Title} {artist}".Trim();
        var exact = titleAndArtist.Replace(" - ", " ").Trim();
        if (hasAlbum)
            yield return new QueryPlan($"{titleAndArtist} {track.Album}".Replace(" - ", " ").Trim(), IncludesAlbum: true);
        else
            yield return new QueryPlan(exact, IncludesAlbum: false);

        if (!includeAliases)
        {
            if (hasAlbum)
                yield return new QueryPlan(exact, IncludesAlbum: false);
            yield break;
        }

        var firstCredit = ArtistSeparatorPolicy.PrimaryArtist(track.Artist,
            separators is { Count: > 0 } ? separators : ArtistSeparatorSettings.Default.Separators);
        var alias = ExtractArtistAlias(firstCredit);
        var aliasQuery = alias is { Length: > 0 } ? $"{title} {alias}".Replace(" - ", " ").Trim() : null;

        if (hasAlbum)
        {
            // Place a clean album-free query immediately after the first album-scoped attempt so a dirty
            // local album tag (e.g. "[FLAC] Disc 1") or slow initial query cannot starve fallback retrieval.
            // Subsequent album-scoped variants still run while any conflicting-album hit waits in tentative.
            yield return new QueryPlan(cleaned, IncludesAlbum: false);
            yield return new QueryPlan($"{cleaned} {track.Album}".Replace(" - ", " ").Trim(), IncludesAlbum: true);
            if (aliasQuery is not null)
                yield return new QueryPlan($"{aliasQuery} {track.Album}".Replace(" - ", " ").Trim(), IncludesAlbum: true);
        }

        yield return new QueryPlan(exact, IncludesAlbum: false);
        yield return new QueryPlan(cleaned, IncludesAlbum: false);
        yield return new QueryPlan(cleaned.Normalize(NormalizationForm.FormKC), IncludesAlbum: false);
        if (aliasQuery is not null)
            yield return new QueryPlan(aliasQuery, IncludesAlbum: false);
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
