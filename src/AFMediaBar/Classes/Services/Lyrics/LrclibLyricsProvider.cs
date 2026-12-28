using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using Lyricify.Lyrics.Providers.Web.LRCLIB;
using Lyricify.Lyrics.Searchers;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>从 LRCLIB 检索匹配录音的歌词。 / Retrieves lyrics for the matching recording from LRCLIB.</summary>
public sealed class LrclibLyricsProvider : ILyricsProvider
{
    // An exact database entry confirms metadata only. Community timestamps can differ
    // by seconds from the original release even when album and duration match exactly.
    internal const int TimelineScoreCeiling = 70;

    private static readonly TimeSpan ExactLookupBudget = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan SearchQueryBudget = TimeSpan.FromMilliseconds(1600);
    // A search response includes plain and synced lyrics for every candidate. Compression
    // reduces a typical 300 KB response to about 15 KB on a slow connection.
    private static readonly HttpClient Shared = LyricsHttpClients.Catalog;
    private readonly HttpClient _client;

    public LrclibLyricsProvider() : this(Shared) { }

    internal LrclibLyricsProvider(HttpClient client) => _client = client;

    private async Task<(LyricsResult? Result, bool StopSearch)> TryExactAsync(
        LyricsRequest request, string title, string artist, string? album, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(album) ||
            request.DurationSeconds is not double duration || !double.IsFinite(duration) ||
            duration <= 0 || duration > int.MaxValue)
            return default;

        var seconds = Math.Max(1, (int)Math.Round(duration, MidpointRounding.AwayFromZero));
        var url = "https://lrclib.net/api/get?" +
                  $"track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}" +
                  $"&album_name={Uri.EscapeDataString(album)}&duration={seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(ExactLookupBudget);
        try
        {
            using var lookup = new HttpRequestMessage(HttpMethod.Get, url);
            lookup.Headers.UserAgent.ParseAdd("AFMediaBar");
            using var response = await _client.SendAsync(lookup, budget.Token);
            LyricsLookupDiagnostics.Observe(response.StatusCode);
            if (StopOnRefusal(response.StatusCode))
                return (null, true);
            if (!response.IsSuccessStatusCode)
                return default;

            var item = await response.Content.ReadFromJsonAsync<SearchResultItem>(budget.Token);
            cancellationToken.ThrowIfCancellationRequested();
            if (item is null || !ExactMetadata(item.TrackName, title) || !ExactMetadata(item.ArtistName, artist) ||
                !ExactMetadata(item.AlbumName, album) || !double.IsFinite(item.Duration) ||
                item.Duration <= 0 || Math.Abs(item.Duration - duration) > 2)
                return default;

            if (item.Instrumental)
                return (null, true);

            return (CreateResult(request, item, TimelineScoreCeiling), false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            LyricsLookupDiagnostics.Observe(ex);
            return default;
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or JsonException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LyricsLookupDiagnostics.Observe(ex);
            return default;
        }
    }

    private static bool ExactMetadata(string? actual, string expected) =>
        string.Equals(actual?.Trim().Normalize(NormalizationForm.FormKC), expected, StringComparison.OrdinalIgnoreCase);

    private static bool StopOnRefusal(HttpStatusCode status) =>
        status is HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized;

    public string SourceName => LyricsSourceCatalog.Lrclib;

    public async Task<LyricsResult?> GetLyricsAsync(LyricsRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Artist))
            return null;

        var title = request.Title.Trim().Normalize(NormalizationForm.FormKC);
        var artist = request.Artist.Trim().Normalize(NormalizationForm.FormKC);
        var album = request.Album?.Trim().Normalize(NormalizationForm.FormKC);
        // Some stores append a release-type suffix to self-titled singles. Avoid two
        // album-specific misses, but never strip an edition or change an unrelated album.
        if (string.Equals(album, title + " - Single", StringComparison.OrdinalIgnoreCase))
            album = title;
        var started = Stopwatch.GetTimestamp();
        var primary = LyricsSearch.CleanArtist(artist, request.ArtistSeparators);
        if (LyricsSearch.HasLongCredits(artist, request.ArtistSeparators))
            artist = primary; // Select still compares all credits on the original request.
        else
        {
            var (exact, stopExact) = await TryExactAsync(request, title, artist, album, cancellationToken);
            if (exact is not null || stopExact)
                return exact;
        }
        var searchTitle = LyricsMatchPolicy.SearchTitleHint(title);
        var queries = new List<(string Title, string Artist, string? Album)>();
        if (!string.IsNullOrEmpty(album))
            queries.Add((title, artist, album));
        // Always include clean album-free queries early so dirty local albums and OST suffixes
        // never starve album-free fallback retrieval.
        queries.Add((searchTitle, primary, null));
        if (!string.IsNullOrEmpty(album))
            queries.Add((searchTitle, primary, album));
        queries.Add((title, artist, null));
        if (LyricsSearch.ExtractArtistAlias(artist) is { Length: > 0 } alias)
            queries.Add((searchTitle, alias, null));

        var distinct = queries.Distinct().ToArray();
        for (var i = 0; i < distinct.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var query = distinct[i];
            var url = $"https://lrclib.net/api/search?track_name={Uri.EscapeDataString(query.Title)}" +
                      $"&artist_name={Uri.EscapeDataString(query.Artist)}";
            if (query.Album is not null)
                url += $"&album_name={Uri.EscapeDataString(query.Album)}";

            SearchResultItem[]? items;
            using var queryBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            // BUG-461: A missing album often leaves exactly one search. Give it the whole
            // remaining source budget, reserving time for an album-free retry only when needed.
            var remaining = LyricsService.DefaultTotalBudget - Stopwatch.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero)
                return null;
            var limit = query.Album is null ? remaining : remaining / 2;
            if (i < distinct.Length - 1 && limit > SearchQueryBudget)
                limit = SearchQueryBudget;
            queryBudget.CancelAfter(limit);
            try
            {
                using var lookup = new HttpRequestMessage(HttpMethod.Get, url);
                lookup.Headers.UserAgent.ParseAdd("AFMediaBar");
                using var response = await _client.SendAsync(lookup, queryBudget.Token).ConfigureAwait(false);
                LyricsLookupDiagnostics.Observe(response.StatusCode);
                if (StopOnRefusal(response.StatusCode))
                    return null;
                response.EnsureSuccessStatusCode();
                items = await response.Content.ReadFromJsonAsync<SearchResultItem[]>(queryBudget.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                LyricsLookupDiagnostics.Observe(ex);
                continue;
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or JsonException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                LyricsLookupDiagnostics.Observe(ex);
                if (query.Album is not null)
                    continue;
                return null;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var (result, stopSearch) = Select(request, items ?? []);
            if (result is not null || stopSearch)
                return result;
        }

        return null;
    }

    internal static (LyricsResult? Result, bool StopSearch) Select(
        LyricsRequest request, IEnumerable<SearchResultItem> items)
    {
        // Keep plain-text entries in the identity check: two recordings can have the same
        // title and artist even when only one has synced lyrics.
        var entries = items.Where(item => !string.IsNullOrWhiteSpace(item?.ArtistName))
            .OrderByDescending(item => item.Instrumental || !string.IsNullOrWhiteSpace(item.SyncedLyrics))
            .Select(item => (Metadata: new LRCLIBSearchResult(item), Item: item)).ToArray();
        var match = LyricsSearch.SelectRecording(LyricsSearch.ToTrackMetadata(request),
            entries.Select(e => e.Metadata), LyricsMatchPolicy.ToMinimumMatch(request.MatchStrictness),
            out var ambiguous, request.ArtistSeparators);
        if (match is null)
            return (null, ambiguous);

        var item = entries.First(entry => ReferenceEquals(entry.Metadata, match)).Item;
        if (item.Instrumental)
            return (null, true);

        var result = CreateResult(request, item, LyricsAdoptionPolicy.ToScore(match.MatchType));
        if (result is not null) return (result, false);
        // An unusable timeline should not conceal another copy of this same recording.
        var track = LyricsSearch.ToTrackMetadata(request);
        foreach (var entry in entries)
        {
            if (entry.Item == item || entry.Item.Instrumental ||
                !string.Equals(entry.Item.AlbumName, item.AlbumName, StringComparison.OrdinalIgnoreCase) ||
                Math.Abs(entry.Item.Duration - item.Duration) > 2) continue;
            var score = LyricsMatchPolicy.Evaluate(track, entry.Metadata, request.ArtistSeparators);
            if (score < LyricsMatchPolicy.ToMinimumMatch(request.MatchStrictness)) continue;
            if (CreateResult(request, entry.Item, LyricsAdoptionPolicy.ToScore(score)) is { } playable)
                return (playable, false);
        }
        return (null, false);
    }

    private static LyricsResult? CreateResult(LyricsRequest request, SearchResultItem item, int score)
    {
        var document = LyricsTextParser.Parse(item.SyncedLyrics, request: request,
            durationSeconds: request.DurationSeconds, filterInfoLines: request.FilterInfoLines);
        return document.Lines.Count > 0
            ? new LyricsResult(LyricsSourceCatalog.Lrclib, document, Math.Min(TimelineScoreCeiling, score))
                { TimingKey = item.Id > 0 ? FormattableString.Invariant($"{LyricsSourceCatalog.Lrclib}:{item.Id}") : null }
            : null;
    }
}
