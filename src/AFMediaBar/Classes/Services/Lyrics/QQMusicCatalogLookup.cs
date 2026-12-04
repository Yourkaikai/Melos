using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;
using Lyricify.Lyrics.Providers.Web;
using Lyricify.Lyrics.Providers.Web.QQMusic;
using Lyricify.Lyrics.Searchers;
using Lyricify.Lyrics.Searchers.Helpers;

namespace AFMediaBar.Classes.Services.Lyrics;

internal static class QQMusicCatalogLookup
{
    private sealed record Suggestion(string? Mid, string? Name, string? Singer);
    private sealed record SongSuggestions(Suggestion[]? Itemlist);
    private sealed record SuggestionsData(SongSuggestions? Song);
    private sealed record Suggestions(int? Code, SuggestionsData? Data);

    // Smartbox often returns a precise MID in one query while the SDK search returns
    // no results. Inspect the song details before accepting that suggestion.
    internal static async Task<QQMusicSearchResult?> FindAsync(
        Api api, LyricsRequest request, CancellationToken cancellationToken) =>
        (await FindCandidateAsync(api, request,
            LyricsSourcePolicy.ResolvePreferredSourceName(request.SourceAppId) == LyricsSourceCatalog.QQMusic,
            cancellationToken)).Candidate;

    internal static Task<(QQMusicSearchResult? Candidate, bool Ambiguous)> FindWithStatusAsync(
        Api api, LyricsRequest request, CancellationToken cancellationToken) =>
        FindCandidateAsync(api, request, requireSameRelease: true, cancellationToken);

    private static async Task<(QQMusicSearchResult? Candidate, bool Ambiguous)> FindCandidateAsync(
        Api api, LyricsRequest request, bool requireSameRelease, CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromMilliseconds(1500));
        try
        {
            var query = Uri.EscapeDataString($"{request.Title} {request.Artist}");
            var suggestions = await BaseApi.HttpClient.GetFromJsonAsync<Suggestions>(
                $"https://c.y.qq.com/splcloud/fcgi-bin/smartbox_new.fcg?format=json&key={query}", budget.Token);
            if (suggestions?.Code != 0 || suggestions.Data?.Song?.Itemlist is not { } items)
                return (null, false);

            var mids = items.Where(s => SameText(request.Title, s.Name) &&
                                        SameArtists(request, s.Singer?.Split('/')) &&
                                        !string.IsNullOrWhiteSpace(s.Mid))
                .Select(s => s.Mid!).Distinct(StringComparer.Ordinal).Take(2).ToArray();
            if (mids.Length != 1)
                return (null, mids.Length > 1);

            var detail = await api.GetSong(mids[0]).WaitAsync(budget.Token);
            var song = detail?.Data?.FirstOrDefault();
            if (detail?.Code != 0 || song?.Mid != mids[0] || string.IsNullOrWhiteSpace(song.Id) ||
                song.Singer is null || song.Album is null)
                return (null, false);

            var candidate = new QQMusicSearchResult(song);
            if (requireSameRelease && !MatchesRecording(request, candidate))
                return (null, false);

            var track = LyricsSearch.ToTrackMetadata(request);
            candidate.MatchType = requireSameRelease ? CompareHelper.CompareTrack(track, candidate)
                : LyricsMatchPolicy.Evaluate(track, candidate, request.ArtistSeparators);
            return (candidate.MatchType != CompareHelper.MatchType.NoMatch &&
                candidate.MatchType >= LyricsMatchPolicy.ToMinimumMatch(request.MatchStrictness) ? candidate : null, false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, false);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or Newtonsoft.Json.JsonException)
        {
            return (null, false);
        }
    }

    internal static bool MatchesRecording(LyricsRequest request, QQMusicSearchResult candidate) =>
        MatchesRecording(request, candidate.Title, candidate.Artists, candidate.Album, candidate.DurationMs);

    internal static bool MatchesRecording(
        LyricsRequest request, string? title, string[]? artists, string? album, double? durationMs) =>
        SameText(request.Title, title) && SameArtists(request, artists) &&
        (string.IsNullOrWhiteSpace(request.Album) || SameText(request.Album, album)) &&
        (LyricsSearch.ToDurationMilliseconds(request.DurationSeconds) is not { } expectedMs ||
         durationMs is > 0 && Math.Abs(durationMs.Value - expectedMs) <= 2000);

    // Keep version suffixes and all credited singers. QQ song detail reports whole seconds.
    private static bool SameText(string? left, string? right) => !string.IsNullOrWhiteSpace(left) &&
        string.Equals(left.Trim().Normalize(NormalizationForm.FormKC),
            right?.Trim().Normalize(NormalizationForm.FormKC), StringComparison.OrdinalIgnoreCase);

    private static bool SameArtists(LyricsRequest request, string[]? singers)
    {
        if (singers is not { Length: > 0 })
            return false;
        if (SameText(request.Artist, string.Join("/", singers)))
            return true;

        var separators = request.ArtistSeparators ?? ArtistSeparatorSettings.Default.Separators;
        var expected = ArtistSeparatorPolicy.Split(request.Artist, separators);
        return expected.Length == singers.Length && expected.Zip(singers, SameText).All(match => match);
    }
}
