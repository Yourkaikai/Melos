using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;
using Lyricify.Lyrics.Providers.Web.QQMusic;
using Lyricify.Lyrics.Searchers;
using Lyricify.Lyrics.Searchers.Helpers;

namespace AFMediaBar.Classes.Services.Lyrics;

internal static class QQMusicCatalogLookup
{
    private const int MaxResolvedMidsPerQuery = 3;

    private sealed record Suggestion(string? Mid, string? Name, string? Singer);
    private sealed record SongSuggestions(Suggestion[]? Itemlist);
    private sealed record SuggestionsData(SongSuggestions? Song);
    private sealed record Suggestions(int? Code, SuggestionsData? Data);

    // Smartbox often returns a precise MID in one query while u.y.qq.com desktop search
    // returns code=2001 or the SDK search returns no results. Always inspect full song
    // details before accepting any suggestion.
    internal static async Task<QQMusicSearchResult?> FindAsync(
        Api api, LyricsRequest request, CancellationToken cancellationToken) =>
        (await FindCandidateAsync(api, request,
            LyricsSourcePolicy.ResolvePreferredSourceName(request.SourceAppId) == LyricsSourceCatalog.QQMusic,
            cancellationToken)).Candidate;

    internal static Task<(QQMusicSearchResult? Candidate, bool Ambiguous)> FindWithStatusAsync(
        Api api, LyricsRequest request, CancellationToken cancellationToken) =>
        FindCandidateAsync(api, request, requireSameRelease: true, cancellationToken);

    private static Task<(QQMusicSearchResult? Candidate, bool Ambiguous)> FindCandidateAsync(
        Api api, LyricsRequest request, bool requireSameRelease, CancellationToken cancellationToken) =>
        FindCandidateAsync(
            request,
            requireSameRelease,
            cancellationToken,
            LyricsHttpClients.Catalog,
            async (mid, token) =>
            {
                var detail = await LyricifyHttpTimeoutConfig
                    .AwaitObservingFaultAsync(api.GetSong(mid), token)
                    .ConfigureAwait(false);
                var song = detail?.Data?.FirstOrDefault();
                if (detail?.Code != 0 || song?.Mid != mid || string.IsNullOrWhiteSpace(song.Id) ||
                    song.Singer is null || song.Album is null)
                    return null;
                var candidate = new QQMusicSearchResult(song);
                var expected = ArtistSeparatorPolicy.Split(request.Artist,
                    request.ArtistSeparators ?? ArtistSeparatorSettings.Default.Separators);
                if (candidate.Artists is { } names && names.Length == expected.Length &&
                    song.Singer.Count() == names.Length && request.MatchStrictness != LyricsMatchStrictness.Exact &&
                    LyricsSearch.ToDurationMilliseconds(request.DurationSeconds) is > 0)
                {
                    // Lyricify keeps only Name. QQ sometimes publishes the player's
                    // spelling in Title instead. Never mix credits across singers.
                    foreach (var (singer, i) in song.Singer.Select((value, i) => (value, i)))
                        if (!SameText(expected[i], names[i]) && SameText(expected[i], singer.Title))
                            names[i] = singer.Title;
                }
                return candidate;
            });

    internal static async Task<(QQMusicSearchResult? Candidate, bool Ambiguous)> FindCandidateAsync(
        LyricsRequest request,
        bool requireSameRelease,
        CancellationToken cancellationToken,
        HttpClient httpClient,
        Func<string, CancellationToken, Task<QQMusicSearchResult?>> loadSongDetail)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromMilliseconds(1500));
        var cleanedTitle = LyricsMatchPolicy.SearchTitleHint(request.Title);
        var primaryArtist = QQMusicDesktopCatalog.SearchArtist(request, compact: true);
        if (SameText(primaryArtist, request.Artist))
            primaryArtist = LyricsSearch.CleanArtist(request.Artist, request.ArtistSeparators);
        var queries = BuildSmartboxQueries(request, cleanedTitle, primaryArtist);

        try
        {
            foreach (var rawQuery in queries)
            {
                budget.Token.ThrowIfCancellationRequested();
                var escaped = Uri.EscapeDataString(rawQuery);
                var suggestions = await httpClient.GetFromJsonAsync<Suggestions>(
                    $"https://c.y.qq.com/splcloud/fcgi-bin/smartbox_new.fcg?format=json&key={escaped}",
                    budget.Token).ConfigureAwait(false);
                if (suggestions?.Code != 0 || suggestions.Data?.Song?.Itemlist is not { } items || items.Length == 0)
                    continue;

                var suggestionsToCheck = SelectSuggestions(request, cleanedTitle, items);
                if (suggestionsToCheck.Length == 0)
                    continue;

                var verified = new List<QQMusicSearchResult>();
                var track = LyricsSearch.ToTrackMetadata(request);
                var minimumMatch = LyricsMatchPolicy.ToMinimumMatch(request.MatchStrictness);
                foreach (var suggestion in suggestionsToCheck)
                {
                    budget.Token.ThrowIfCancellationRequested();
                    var candidate = await loadSongDetail(suggestion.Mid!, budget.Token).ConfigureAwait(false);
                    budget.Token.ThrowIfCancellationRequested();
                    if (candidate is null || candidate.Mid != suggestion.Mid)
                        continue;
                    if (requireSameRelease && !MatchesRecording(request, candidate))
                    {
                        if (IsVerifiedShortDisplay(request, suggestion, candidate))
                        {
                            candidate.MatchType = CompareHelper.MatchType.VeryHigh;
                            verified.Add(candidate);
                        }
                        continue;
                    }

                    var sdkScore = CompareHelper.CompareTrack(track, candidate);
                    var policyScore = LyricsMatchPolicy.Evaluate(track, candidate, request.ArtistSeparators);
                    if (!requireSameRelease && policyScore == CompareHelper.MatchType.NoMatch)
                        continue;
                    candidate.MatchType = request.MatchStrictness == LyricsMatchStrictness.Exact
                        ? sdkScore
                        : (requireSameRelease ? (policyScore > sdkScore ? policyScore : sdkScore) : policyScore);
                    if (candidate.MatchType != CompareHelper.MatchType.NoMatch && candidate.MatchType >= minimumMatch)
                        verified.Add(candidate);
                }

                var distinct = verified.DistinctBy(static c => c.Mid, StringComparer.Ordinal).ToArray();
                if (distinct.Length == 1)
                    return (distinct[0], false);
                if (distinct.Length > 1)
                    return (null, true);
            }

            return (null, false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or JsonException or Newtonsoft.Json.JsonException)
        {
            return (null, false);
        }
    }

    internal static string[] BuildSmartboxQueries(LyricsRequest request, string cleanedTitle, string primaryArtist)
    {
        var list = new List<string>(2);
        var compact = LyricsSearch.HasLongCredits(request.Artist, request.ArtistSeparators);
        var exact = $"{request.Title} {QQMusicDesktopCatalog.SearchArtist(request)}".Trim();
        var cleaned = $"{cleanedTitle} {primaryArtist}".Trim();
        if (compact) (exact, cleaned) = (cleaned, exact);
        if (exact.Length > 0) list.Add(exact);
        if (cleaned.Length > 0 && !SameText(exact, cleaned)) list.Add(cleaned);
        return list.ToArray();
    }

    // QQ can use its own compact display label for a large ensemble. Resolve
    // that label only on this native lyric path, never for likes, seeks or
    // another player. The same album and clock must independently identify it.
    private static bool IsVerifiedShortDisplay(LyricsRequest request, Suggestion summary, QQMusicSearchResult detail)
    {
        if (request.MatchStrictness != LyricsMatchStrictness.Balanced ||
            !MediaSourceKindPolicy.MatchesSourceId(request.SourceAppId, MediaSourceKindPolicy.QQMusicIdFragments) ||
            !SameText(request.Album, detail.Album) || detail.DurationMs is not > 0 ||
            LyricsSearch.ToDurationMilliseconds(request.DurationSeconds) is not { } duration ||
            Math.Abs((long)duration - detail.DurationMs.Value) >= 1500 ||
            detail.Artists is not { Length: > 4 } || detail.Artists.Any(string.IsNullOrWhiteSpace))
            return false;

        // The album itself must give the unabridged edition if the player omitted it.
        if (!SameText(request.Title, detail.Title) &&
            !(SameText(request.Title, summary.Name) && SameText(detail.Title, detail.Album) &&
              SameText(request.Title, LyricsMatchPolicy.SearchTitleHint(detail.Title))))
            return false;
        if (SameArtists(request, detail.Artists)) return true;
        var shown = summary.Singer?.Split('/');
        return shown is { Length: 4 } && SameArtists(request, shown) &&
            shown.Zip(detail.Artists).All(pair => SameText(pair.First, pair.Second));
    }

    private static Suggestion[] SelectSuggestions(
        LyricsRequest request, string cleanedTitle, Suggestion[] items)
    {
        // Smartbox displays only the first four credits, and sometimes just the
        // base title. Never use these hints as the recording identity.
        var expected = ArtistSeparatorPolicy.Split(request.Artist,
            request.ArtistSeparators ?? ArtistSeparatorSettings.Default.Separators);
        var allowAlias = LyricsSearch.ToDurationMilliseconds(request.DurationSeconds) is > 0 &&
            request.MatchStrictness != LyricsMatchStrictness.Exact;

        bool MayBeSameArtists(string? text)
        {
            var singers = text?.Split('/');
            if (SameArtists(request, singers, allowAlias)) return true;
            return singers is { Length: 4 } && expected.Length > singers.Length &&
                singers.Zip(expected).All(pair => QQMusicDesktopCatalog.SameArtist(pair.First, pair.Second, allowAlias));
        }

        return items.Where(s => !string.IsNullOrWhiteSpace(s.Mid) &&
                (SameText(request.Title, s.Name) || SameText(cleanedTitle, s.Name) ||
                 QQMusicDesktopCatalog.SameLabel(request.Title, s.Name, allowAlias)) &&
                MayBeSameArtists(s.Singer))
            .OrderByDescending(s => SameText(request.Title, s.Name))
            .DistinctBy(s => s.Mid, StringComparer.Ordinal)
            .Take(MaxResolvedMidsPerQuery)
            .ToArray();
    }

    internal static bool MatchesRecording(LyricsRequest request, QQMusicSearchResult candidate) =>
        MatchesRecording(request, candidate.Title, candidate.Artists, candidate.Album, candidate.DurationMs);

    internal static bool MatchesRecording(
        LyricsRequest request, string? title, string[]? artists, string? album, double? durationMs)
    {
        var expectedMs = LyricsSearch.ToDurationMilliseconds(request.DurationSeconds);
        var allowAlias = expectedMs is > 0 && request.MatchStrictness != LyricsMatchStrictness.Exact;
        return QQMusicDesktopCatalog.SameTitle(request, title, allowAlias, expectedMs, durationMs) &&
            SameArtists(request, artists, allowAlias) &&
            (string.IsNullOrWhiteSpace(request.Album) || QQMusicDesktopCatalog.SameAlbum(request.Album, album, allowAlias)) &&
            (expectedMs is null || durationMs is > 0 && Math.Abs(durationMs.Value - expectedMs.Value) <= 2000);
    }

    // Keep version suffixes and all credited singers. QQ song detail reports whole seconds.
    private static bool SameText(string? left, string? right) => !string.IsNullOrWhiteSpace(left) &&
        string.Equals(left.Trim().Normalize(NormalizationForm.FormKC),
            right?.Trim().Normalize(NormalizationForm.FormKC), StringComparison.OrdinalIgnoreCase);

    private static bool SameArtists(LyricsRequest request, string[]? singers, bool allowAlias = false)
    {
        if (singers is not { Length: > 0 })
            return false;
        if (QQMusicDesktopCatalog.SameLabel(request.Artist, string.Join("/", singers), false))
            return true;

        var separators = request.ArtistSeparators ?? ArtistSeparatorSettings.Default.Separators;
        var expected = ArtistSeparatorPolicy.Split(request.Artist, separators);
        return expected.Length == singers.Length &&
            QQMusicDesktopCatalog.MatchArtists(expected, singers, (exp, act) => QQMusicDesktopCatalog.SameArtist(exp, act, allowAlias));
    }
}
