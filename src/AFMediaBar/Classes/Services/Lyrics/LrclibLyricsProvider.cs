using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using Lyricify.Lyrics.Providers.Web;
using Lyricify.Lyrics.Providers.Web.LRCLIB;
using Lyricify.Lyrics.Searchers;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>从 LRCLIB 检索匹配录音的歌词。 / Retrieves lyrics for the matching recording from LRCLIB.</summary>
public sealed class LrclibLyricsProvider : ILyricsProvider
{
    // An exact database entry confirms metadata only. Community timestamps can differ
    // by seconds from the original release even when album and duration match exactly.
    private const int TimelineScoreCeiling = 70;

    public string SourceName => LyricsSourceCatalog.Lrclib;

    public async Task<LyricsResult?> GetLyricsAsync(LyricsRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Artist))
            return null;

        var title = request.Title.Trim().Normalize(NormalizationForm.FormKC);
        var artist = request.Artist.Trim().Normalize(NormalizationForm.FormKC);
        var album = request.Album?.Trim().Normalize(NormalizationForm.FormKC);
        var primary = LyricsSearch.CleanArtist(artist, request.ArtistSeparators);
        var searchTitle = LyricsMatchPolicy.WithoutTitleTranslation(LyricsSearch.CleanTitle(title));
        var queries = new List<(string Title, string Artist, string? Album)>();
        if (!string.IsNullOrEmpty(album))
        {
            queries.Add((title, artist, album));
            queries.Add((searchTitle, primary, album));
        }
        queries.Add((title, artist, null));
        if (string.IsNullOrEmpty(album) || title == searchTitle)
            queries.Add((searchTitle, primary, null));
        if (LyricsSearch.ExtractArtistAlias(artist) is { Length: > 0 } alias)
            queries.Add((searchTitle, alias, null));

        foreach (var query in queries.Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var url = $"https://lrclib.net/api/search?track_name={Uri.EscapeDataString(query.Title)}" +
                      $"&artist_name={Uri.EscapeDataString(query.Artist)}";
            if (query.Album is not null)
                url += $"&album_name={Uri.EscapeDataString(query.Album)}";

            SearchResultItem[]? items;
            try
            {
                using var lookup = new HttpRequestMessage(HttpMethod.Get, url);
                lookup.Headers.UserAgent.ParseAdd("AFMediaBar");
                using var response = await BaseApi.HttpClient.SendAsync(lookup, cancellationToken);
                response.EnsureSuccessStatusCode();
                items = await response.Content.ReadFromJsonAsync<SearchResultItem[]>(cancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException)
            {
                return null;
            }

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

        var document = LyricsTextParser.Parse(item.SyncedLyrics, request: request,
            durationSeconds: request.DurationSeconds, filterInfoLines: request.FilterInfoLines);
        return document.Lines.Count > 0
            ? (new LyricsResult(LyricsSourceCatalog.Lrclib, document,
                Math.Min(TimelineScoreCeiling, LyricsAdoptionPolicy.ToScore(match.MatchType)))
                { TimingKey = item.Id > 0 ? FormattableString.Invariant($"{LyricsSourceCatalog.Lrclib}:{item.Id}") : null }, false)
            : (null, false);
    }
}
