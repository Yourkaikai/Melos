using System.Net.Http;
using System.Text;
using System.Text.Json;
using AFMediaBar.Classes.Models;
using Lyricify.Lyrics.Searchers;

namespace AFMediaBar.Classes.Services.QQMusic;

/// <summary>
/// 一次多通道曲库搜索的聚合结果（含最终裁决、尝试过的查询词、去重候选数与命中通道，便于日志排障）。
/// Aggregated result of one multi-channel catalog search (final selection, queries tried, deduplicated candidate count,
/// and winning channel for diagnostics).
/// </summary>
internal sealed record QQMusicCatalogSearchReport(
    QQMusicTrackMatchSelection Selection,
    IReadOnlyList<string> QueriesTried,
    int CandidateCount,
    string Channel);

/// <summary>
/// QQ 音乐曲库多通道搜索器：
/// - 主通道：直连 <c>u.y.qq.com/cgi-bin/musicu.fcg</c>（<c>DoSearchForQQMusicMobile</c>），展开主结果与 <c>grp[]</c> 同曲多版本，
///   绕开 Lyricify SDK 偶发返回 null 的稳定性问题；
/// - 备通道：<c>c.y.qq.com/splcloud/fcgi-bin/smartbox_new.fcg</c> + <c>fcg_play_single_song.fcg</c> 详情补全，
///   宽松预筛后再拿全量歌手/标题/时长交统一评分器裁决；
/// - 兜底通道：仅当直连与 Smartbox 全部无候选时回退至 Lyricify <see cref="Searchers.QQMusic"/>。
/// 任意一轮命中 <see cref="QQMusicTrackMatchConfidence.Exact"/> 即刻早停，正常曲目仅需 1 次 HTTP 请求。
///
/// Multi-channel QQ Music catalog searcher:
/// - Primary: direct <c>u.y.qq.com/cgi-bin/musicu.fcg</c> (<c>DoSearchForQQMusicMobile</c>), flattening both top songs and
///   <c>grp[]</c> sibling editions while avoiding Lyricify SDK's intermittent null replies;
/// - Secondary: <c>c.y.qq.com/splcloud/fcgi-bin/smartbox_new.fcg</c> + <c>fcg_play_single_song.fcg</c> hydration,
///   pre-filtering loosely before scoring full title/singers/duration through <see cref="QQMusicTrackMatchScorer"/>;
/// - Fallback: Lyricify <see cref="Searchers.QQMusic"/> only when both direct channels yielded zero candidates.
/// Stops immediately once any pass hits <see cref="QQMusicTrackMatchConfidence.Exact"/> (1 HTTP call for normal tracks).
/// </summary>
internal static class QQMusicCatalogSearcher
{
    private const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36";

    private const string QQReferer = "https://y.qq.com/";
    private static readonly TimeSpan TotalSearchBudget = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan PerRequestTimeout = TimeSpan.FromMilliseconds(2500);
    private static readonly TimeSpan TransientRetryDelay = TimeSpan.FromMilliseconds(350);

    internal static async Task<QQMusicCatalogSearchReport> SearchAsync(
        HttpClient http,
        LyricsRequest request,
        bool playingFromQqMusic,
        IReadOnlySet<string>? preferredLikedMids,
        IReadOnlySet<long>? preferredLikedIds,
        CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TotalSearchBudget);

        return await ExecuteWaterfallAsync(
            request,
            playingFromQqMusic,
            preferredLikedMids,
            preferredLikedIds,
            primarySearch: (query, ct) => QueryDirectMobileSearchAsync(http, query, ct),
            secondarySearch: (query, existingMids, ct) => QuerySmartboxHydratedAsync(http, query, request, existingMids, ct),
            fallbackSearch: QueryLyricifyFallbackAsync,
            budget.Token).ConfigureAwait(false);
    }

    internal static async Task<QQMusicCatalogSearchReport> ExecuteWaterfallAsync(
        LyricsRequest request,
        bool playingFromQqMusic,
        IReadOnlySet<string>? preferredLikedMids,
        IReadOnlySet<long>? preferredLikedIds,
        Func<string, CancellationToken, Task<IReadOnlyList<QQMusicTrackCandidate>>> primarySearch,
        Func<string, IReadOnlySet<string>, CancellationToken, Task<IReadOnlyList<QQMusicTrackCandidate>>> secondarySearch,
        Func<string, CancellationToken, Task<IReadOnlyList<QQMusicTrackCandidate>>>? fallbackSearch,
        CancellationToken cancellationToken)
    {
        var queries = QQMusicTrackMatchScorer.BuildSearchQueries(request.Title, request.Artist, request.ArtistSeparators);
        if (queries.Count == 0)
        {
            return new QQMusicCatalogSearchReport(
                new QQMusicTrackMatchSelection(null, null, false, "no-queries"),
                queries,
                0,
                "none");
        }

        var pool = new Dictionary<string, QQMusicTrackCandidate>(StringComparer.OrdinalIgnoreCase);
        var tried = new List<string>(queries.Count);
        var winningChannel = "none";

        void AddCandidates(IReadOnlyList<QQMusicTrackCandidate> incoming, string channel)
        {
            foreach (var candidate in incoming)
            {
                if (candidate is null || string.IsNullOrWhiteSpace(candidate.Mid) || candidate.Id <= 0)
                {
                    continue;
                }

                if (!pool.ContainsKey(candidate.Mid))
                {
                    pool[candidate.Mid] = candidate with { SearchRank = pool.Count };
                    if (winningChannel == "none")
                    {
                        winningChannel = channel;
                    }
                }
            }
        }

        QQMusicTrackMatchSelection EvaluatePool() =>
            QQMusicTrackMatchScorer.SelectBest(
                request.Title,
                request.Artist,
                request.DurationSeconds,
                pool.Values,
                request.MatchStrictness,
                playingFromQqMusic,
                request.Album,
                request.ArtistSeparators,
                preferredLikedMids,
                preferredLikedIds);

        // Stage 1A: Primary channel (Direct DoSearchForQQMusicMobile) waterfall with instant early exit on Exact.
        var primaryLimit = Math.Min(queries.Count, 4);
        for (var i = 0; i < primaryLimit; i++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            var query = queries[i];
            tried.Add(query);
            var incoming = await SafeCallAsync(() => primarySearch(query, cancellationToken), cancellationToken).ConfigureAwait(false);
            if (incoming.Count > 0)
            {
                AddCandidates(incoming, "musicu");
                var current = EvaluatePool();
                if (current.Best is not null && !current.IsAmbiguous)
                {
                    if (current.BestScore!.Confidence == QQMusicTrackMatchConfidence.Exact)
                    {
                        return new QQMusicCatalogSearchReport(current, tried, pool.Count, "musicu");
                    }

                    // Once we have tried at least 2 passes (raw + cleaned/split) and already hold a solid High hit,
                    // avoid extra round-trips.
                    if (i >= 1 && current.BestScore.Confidence >= QQMusicTrackMatchConfidence.High)
                    {
                        return new QQMusicCatalogSearchReport(current, tried, pool.Count, "musicu");
                    }
                }
            }
        }

        // Stage 1B: Secondary channel (Smartbox + GetSong hydration) if we haven't locked onto an Exact match yet.
        var afterPrimary = EvaluatePool();
        if (!cancellationToken.IsCancellationRequested &&
            (afterPrimary.Best is null || afterPrimary.BestScore?.Confidence < QQMusicTrackMatchConfidence.Exact))
        {
            var smartboxQueries = SelectSmartboxQueries(queries);
            foreach (var query in smartboxQueries)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                if (!tried.Contains(query, StringComparer.OrdinalIgnoreCase))
                {
                    tried.Add(query);
                }

                var hydrated = await SafeCallAsync(
                    () => secondarySearch(query, pool.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), cancellationToken),
                    cancellationToken).ConfigureAwait(false);
                if (hydrated.Count > 0)
                {
                    AddCandidates(hydrated, "smartbox");
                    var current = EvaluatePool();
                    if (current.Best is not null && !current.IsAmbiguous &&
                        current.BestScore!.Confidence == QQMusicTrackMatchConfidence.Exact)
                    {
                        return new QQMusicCatalogSearchReport(current, tried, pool.Count, "smartbox");
                    }
                }
            }
        }

        // Stage 1C: Remaining waterfall queries on primary channel (e.g., punctuation-stripped / title-only fallback)
        // when we still have no acceptable match.
        var afterSecondary = EvaluatePool();
        if (!cancellationToken.IsCancellationRequested && afterSecondary.Best is null && queries.Count > primaryLimit)
        {
            for (var i = primaryLimit; i < queries.Count; i++)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                var query = queries[i];
                tried.Add(query);
                var incoming = await SafeCallAsync(() => primarySearch(query, cancellationToken), cancellationToken).ConfigureAwait(false);
                if (incoming.Count > 0)
                {
                    AddCandidates(incoming, "musicu");
                    var current = EvaluatePool();
                    if (current.Best is not null && !current.IsAmbiguous)
                    {
                        return new QQMusicCatalogSearchReport(current, tried, pool.Count, "musicu");
                    }
                }
            }
        }

        // Stage 1D: If BOTH direct channels yielded zero candidates (transient blip or schema shift),
        // retry once after a short pause, and invoke the Lyricify SDK fallback if provided.
        if (!cancellationToken.IsCancellationRequested && pool.Count == 0)
        {
            try
            {
                await Task.Delay(TransientRetryDelay, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new QQMusicCatalogSearchReport(EvaluatePool(), tried, pool.Count, winningChannel);
            }

            foreach (var query in queries.Take(2))
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                var retried = await SafeCallAsync(() => primarySearch(query, cancellationToken), cancellationToken).ConfigureAwait(false);
                if (retried.Count > 0)
                {
                    AddCandidates(retried, "musicu-retry");
                    var current = EvaluatePool();
                    if (current.Best is not null && !current.IsAmbiguous)
                    {
                        return new QQMusicCatalogSearchReport(current, tried, pool.Count, "musicu-retry");
                    }
                }
            }

            if (pool.Count == 0 && fallbackSearch is not null && !cancellationToken.IsCancellationRequested)
            {
                foreach (var query in queries.Take(2))
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }

                    var sdkCandidates = await SafeCallAsync(() => fallbackSearch(query, cancellationToken), cancellationToken).ConfigureAwait(false);
                    if (sdkCandidates.Count > 0)
                    {
                        AddCandidates(sdkCandidates, "lyricify");
                        var current = EvaluatePool();
                        if (current.Best is not null && !current.IsAmbiguous)
                        {
                            return new QQMusicCatalogSearchReport(current, tried, pool.Count, "lyricify");
                        }
                    }
                }
            }
        }

        var finalSelection = EvaluatePool();
        return new QQMusicCatalogSearchReport(finalSelection, tried, pool.Count, winningChannel);
    }

    /// <summary>
    /// 直连 QQ 音乐 <c>DoSearchForQQMusicMobile</c> 搜索并解析主列表与 <c>grp[]</c> 同曲多版本。
    /// Queries QQ Music's <c>DoSearchForQQMusicMobile</c> endpoint directly and flattens both top items and <c>grp[]</c> sibling editions.
    /// </summary>
    private static async Task<IReadOnlyList<QQMusicTrackCandidate>> QueryDirectMobileSearchAsync(
        HttpClient http,
        string query,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(PerRequestTimeout);

        var body = JsonSerializer.Serialize(new
        {
            comm = new
            {
                ct = 11,
                cv = "1003006",
                v = "1003006",
                os_ver = "12",
                phonetype = "0",
                devicelevel = "31",
                tmeAppID = "qqmusiclight",
                nettype = "NETWORK_WIFI"
            },
            req = new
            {
                module = "music.search.SearchCgiService",
                method = "DoSearchForQQMusicMobile",
                param = new
                {
                    search_type = 0,
                    query,
                    page_num = 1,
                    num_per_page = 15,
                    highlight = 0,
                    nqc_flag = 0,
                    multi_zhida = 0,
                    cat = 2,
                    grp = 1,
                    sin = 0,
                    sem = 0
                }
            }
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://u.y.qq.com/cgi-bin/musicu.fcg");
        request.Headers.TryAddWithoutValidation("Referer", QQReferer);
        request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await http.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return [];
        }

        await using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeoutCts.Token).ConfigureAwait(false);
        return ParseMobileSearchCandidates(document.RootElement);
    }

    /// <summary>
    /// 通过 Smartbox 搜索候选 mid，对核心曲名与歌手宽松预筛后，调用 <c>fcg_play_single_song.fcg</c> 补全完整曲名、全歌手列表与时长。
    /// Queries Smartbox for candidate mids, pre-filters loosely on core title + artist overlap, and hydrates full
    /// title/singers/duration via <c>fcg_play_single_song.fcg</c>.
    /// </summary>
    private static async Task<IReadOnlyList<QQMusicTrackCandidate>> QuerySmartboxHydratedAsync(
        HttpClient http,
        string query,
        LyricsRequest trackRequest,
        IReadOnlySet<string> existingMids,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(PerRequestTimeout);

        var url = $"https://c.y.qq.com/splcloud/fcgi-bin/smartbox_new.fcg?format=json&key={Uri.EscapeDataString(query)}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Referer", QQReferer);
        request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);

        using var response = await http.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return [];
        }

        await using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeoutCts.Token).ConfigureAwait(false);

        var suggestions = ParseSmartboxSuggestions(document.RootElement);
        if (suggestions.Count == 0)
        {
            return [];
        }

        var expectedCoreTitle = QQMusicTrackMatchScorer.NormalizeCoreTitleCompact(trackRequest.Title);
        var midsToHydrate = new List<string>(3);
        var seen = new HashSet<string>(existingMids, StringComparer.OrdinalIgnoreCase);

        foreach (var suggestion in suggestions)
        {
            if (string.IsNullOrWhiteSpace(suggestion.Mid) || !seen.Add(suggestion.Mid))
            {
                continue;
            }

            var sugCore = QQMusicTrackMatchScorer.NormalizeCoreTitleCompact(suggestion.Name);
            var titleCompatible = !string.IsNullOrEmpty(expectedCoreTitle) &&
                (string.Equals(expectedCoreTitle, sugCore, StringComparison.Ordinal) ||
                 (expectedCoreTitle.Length >= 5 && sugCore.Length >= 5 &&
                  (sugCore.Contains(expectedCoreTitle, StringComparison.Ordinal) ||
                   expectedCoreTitle.Contains(sugCore, StringComparison.Ordinal))));
            if (!titleCompatible)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(trackRequest.Artist) &&
                !string.IsNullOrWhiteSpace(suggestion.Singer) &&
                !QQMusicTrackMatchScorer.HasArtistOverlap(trackRequest.Artist, suggestion.Singer, trackRequest.ArtistSeparators))
            {
                continue;
            }

            midsToHydrate.Add(suggestion.Mid);
            if (midsToHydrate.Count >= 3)
            {
                break;
            }
        }

        if (midsToHydrate.Count == 0)
        {
            return [];
        }

        var hydrated = new List<QQMusicTrackCandidate>(midsToHydrate.Count);
        foreach (var mid in midsToHydrate)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            var detail = await SafeCallSingleAsync(() => FetchSingleSongDetailAsync(http, mid, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            if (detail is not null)
            {
                hydrated.Add(detail);
            }
        }

        return hydrated;
    }

    private static async Task<QQMusicTrackCandidate?> FetchSingleSongDetailAsync(
        HttpClient http,
        string songMid,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(PerRequestTimeout);

        var url = $"https://c.y.qq.com/v8/fcg-bin/fcg_play_single_song.fcg?songmid={Uri.EscapeDataString(songMid)}&platform=yqq&format=json";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Referer", QQReferer);
        request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);

        using var response = await http.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeoutCts.Token).ConfigureAwait(false);
        return ParseSingleSongDetail(document.RootElement);
    }

    private static async Task<IReadOnlyList<QQMusicTrackCandidate>> QueryLyricifyFallbackAsync(
        string query,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(PerRequestTimeout);

        var results = await Searchers.QQMusic.GetSearcher()
            .SearchForResults(query)
            .WaitAsync(timeoutCts.Token)
            .ConfigureAwait(false);
        if (results is null || results.Count == 0)
        {
            return [];
        }

        var candidates = new List<QQMusicTrackCandidate>(results.Count);
        for (var i = 0; i < results.Count; i++)
        {
            if (results[i] is QQMusicSearchResult qq &&
                QQMusicTrackCandidate.FromSearchResult(qq, i) is { } candidate)
            {
                candidates.Add(candidate);
            }
        }

        return candidates;
    }

    /// <summary>
    /// 解析 <c>DoSearchForQQMusicMobile</c> 响应体中的 <c>item_song[]</c> 及其嵌套 <c>grp[]</c> 同曲多版本。
    /// Parses <c>item_song[]</c> and nested <c>grp[]</c> sibling editions from a <c>DoSearchForQQMusicMobile</c> payload.
    /// </summary>
    internal static IReadOnlyList<QQMusicTrackCandidate> ParseMobileSearchCandidates(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        if (!TryLocateSongArray(root, out var songArray))
        {
            return [];
        }

        var result = new List<QQMusicTrackCandidate>();
        var seenMids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddSongObject(JsonElement song)
        {
            var candidate = ParseSongObject(song, result.Count);
            if (candidate is not null && seenMids.Add(candidate.Mid))
            {
                result.Add(candidate);
            }
        }

        foreach (var song in songArray.EnumerateArray())
        {
            if (song.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            TryAddSongObject(song);

            if (song.TryGetProperty("grp", out var group) && group.ValueKind == JsonValueKind.Array)
            {
                foreach (var variant in group.EnumerateArray())
                {
                    if (variant.ValueKind == JsonValueKind.Object)
                    {
                        TryAddSongObject(variant);
                    }
                }
            }
        }

        return result;
    }

    /// <summary>解析 <c>smartbox_new.fcg</c> 的歌曲建议项。/ Parses song suggestions from <c>smartbox_new.fcg</c>.</summary>
    internal static IReadOnlyList<(string Mid, string Name, string Singer)> ParseSmartboxSuggestions(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            ReadInt(root, "code") != 0 ||
            !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("song", out var song) || song.ValueKind != JsonValueKind.Object ||
            !song.TryGetProperty("itemlist", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<(string Mid, string Name, string Singer)>();
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var mid = ReadNonEmptyString(item, "mid");
            var name = ReadNonEmptyString(item, "name");
            var singer = ReadNonEmptyString(item, "singer") ?? string.Empty;
            if (!string.IsNullOrEmpty(mid) && !string.IsNullOrEmpty(name))
            {
                result.Add((mid, QQMusicTrackMatchScorer.StripHtml(name), QQMusicTrackMatchScorer.StripHtml(singer)));
            }
        }

        return result;
    }

    /// <summary>解析 <c>fcg_play_single_song.fcg</c> 单曲详情为完整候选。/ Parses <c>fcg_play_single_song.fcg</c> into a full candidate.</summary>
    internal static QQMusicTrackCandidate? ParseSingleSongDetail(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            ReadInt(root, "code") != 0 ||
            !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in data.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object)
            {
                return ParseSongObject(item, searchRank: 0);
            }
        }

        return null;
    }

    private static bool TryLocateSongArray(JsonElement root, out JsonElement array)
    {
        foreach (var reqKey in new[] { "req", "req_1", "req_0" })
        {
            if (!root.TryGetProperty(reqKey, out var req) || req.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (ReadInt(req, "code") is { } code && code != 0)
            {
                continue;
            }

            if (!req.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
                !data.TryGetProperty("body", out var body) || body.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (body.TryGetProperty("item_song", out var itemSong) && itemSong.ValueKind == JsonValueKind.Array)
            {
                array = itemSong;
                return true;
            }

            if (body.TryGetProperty("song", out var songObj) && songObj.ValueKind == JsonValueKind.Object &&
                songObj.TryGetProperty("list", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                array = list;
                return true;
            }
        }

        array = default;
        return false;
    }

    private static QQMusicTrackCandidate? ParseSongObject(JsonElement song, int searchRank)
    {
        var mid = ReadNonEmptyString(song, "mid") ?? ReadNonEmptyString(song, "songmid");
        var id = ReadLong(song, "id") ?? ReadLong(song, "songid") ?? 0;
        if (string.IsNullOrEmpty(mid) || id <= 0)
        {
            return null;
        }

        var rawTitle = ReadNonEmptyString(song, "title");
        var rawName = ReadNonEmptyString(song, "name") ?? ReadNonEmptyString(song, "songname");
        var displayTitle = QQMusicTrackMatchScorer.StripHtml(rawTitle ?? rawName ?? string.Empty).Trim();
        var baseName = QQMusicTrackMatchScorer.StripHtml(rawName ?? string.Empty).Trim();
        var subtitle = QQMusicTrackMatchScorer.StripHtml(ReadNonEmptyString(song, "subtitle") ?? string.Empty).Trim();

        if (string.IsNullOrEmpty(displayTitle))
        {
            return null;
        }

        var artists = ReadArtists(song);
        var album = ReadAlbum(song);
        var intervalSeconds = ReadInt(song, "interval");
        int? durationMs = intervalSeconds is > 0 ? intervalSeconds.Value * 1000 : null;

        return new QQMusicTrackCandidate(
            Mid: mid,
            Id: id,
            Title: displayTitle,
            Artists: artists,
            Album: album,
            DurationMs: durationMs,
            BaseName: string.IsNullOrEmpty(baseName) ? null : baseName,
            Subtitle: string.IsNullOrEmpty(subtitle) ? null : subtitle,
            SearchRank: searchRank);
    }

    private static IReadOnlyList<string> ReadArtists(JsonElement song)
    {
        var list = new List<string>();
        if (song.TryGetProperty("singer", out var singer))
        {
            if (singer.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in singer.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    // Prefer clean "name" before "title" because search results sometimes wrap "title" in <em> tags.
                    var name = ReadNonEmptyString(entry, "name") ?? ReadNonEmptyString(entry, "title");
                    if (!string.IsNullOrEmpty(name))
                    {
                        var cleaned = QQMusicTrackMatchScorer.StripHtml(name).Trim();
                        if (cleaned.Length > 0)
                        {
                            list.Add(cleaned);
                        }
                    }
                }
            }
            else if (singer.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(singer.GetString()))
            {
                list.Add(QQMusicTrackMatchScorer.StripHtml(singer.GetString()!).Trim());
            }
        }

        return list;
    }

    private static string? ReadAlbum(JsonElement song)
    {
        if (song.TryGetProperty("album", out var album) && album.ValueKind == JsonValueKind.Object)
        {
            var name = ReadNonEmptyString(album, "name") ?? ReadNonEmptyString(album, "title");
            if (!string.IsNullOrEmpty(name))
            {
                return QQMusicTrackMatchScorer.StripHtml(name).Trim();
            }
        }

        var flat = ReadNonEmptyString(song, "albumname");
        return string.IsNullOrEmpty(flat) ? null : QQMusicTrackMatchScorer.StripHtml(flat).Trim();
    }

    private static IReadOnlyList<string> SelectSmartboxQueries(IReadOnlyList<string> waterfall)
    {
        // Smartbox indexes base names (not "(Explicit)") and single artists cleanly, so prioritize cleaned queries
        // and secondary-artist queries over parenthetical raw queries.
        var prioritized = new List<string>(4);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string q)
        {
            if (prioritized.Count < 4 && seen.Add(q))
            {
                prioritized.Add(q);
            }
        }

        foreach (var q in waterfall)
        {
            if (!q.Contains('(') && !q.Contains('[') && !q.Contains('（') && !q.Contains('|'))
            {
                Add(q);
            }
        }

        foreach (var q in waterfall)
        {
            Add(q);
        }

        return prioritized;
    }

    private static async Task<IReadOnlyList<QQMusicTrackCandidate>> SafeCallAsync(
        Func<Task<IReadOnlyList<QQMusicTrackCandidate>>> action,
        CancellationToken cancellationToken)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return [];
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return [];
        }
    }

    private static async Task<QQMusicTrackCandidate?> SafeCallSingleAsync(
        Func<Task<QQMusicTrackCandidate?>> action,
        CancellationToken cancellationToken)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadNonEmptyString(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty(property, out var value) ||
            value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static int? ReadInt(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
        {
            return null;
        }

        if (value.TryGetInt32(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out var parsed)) return parsed;
        return null;
    }

    private static long? ReadLong(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
        {
            return null;
        }

        if (value.TryGetInt64(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), out var parsed)) return parsed;
        return null;
    }
}
