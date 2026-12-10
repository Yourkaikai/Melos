using System.Globalization;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;
using Lyricify.Lyrics.Searchers;
using Lyricify.Lyrics.Searchers.Helpers;

namespace AFMediaBar.Classes.Services.Lyrics;

internal static class QQMusicDesktopCatalog
{
    private static readonly HttpClient Http = new();
    private static readonly Regex TranslatedLabel = new(@"^(.+?)\s*\(([^()]+)\)$", RegexOptions.CultureInvariant);
    private const string SearchEndpoint = "https://u.y.qq.com/cgi-bin/musicu.fcg";

    internal sealed record NamedEntity(string? Name, string? Title);
    internal sealed record Song(long Id, string? Mid, string? Title, string? Name, int Interval,
        NamedEntity[]? Singer, NamedEntity? Album);
    private sealed record SongList(Song[]? List);
    private sealed record Body(SongList? Song);
    private sealed record Data(Body? Body);
    private sealed record SearchResponse(int? Code, Data? Data);
    private sealed record Envelope(int? Code, SearchResponse? Req);

    internal static async Task<(QQMusicSearchResult? Candidate, bool Ambiguous)> FindAsync(
        LyricsRequest request, CancellationToken cancellationToken, HttpClient? client = null)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromMilliseconds(1500));
        try
        {
            using var response = await (client ?? Http).PostAsJsonAsync(SearchEndpoint, new
            {
                comm = new { ct = 19, cv = 1859 },
                req = new
                {
                    module = "music.search.SearchCgiService",
                    method = "DoSearchForQQMusicDesktop",
                    param = new { search_type = 0, query = BuildQuery(request), page_num = 1, num_per_page = 20 }
                }
            }, budget.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return default;
            var envelope = await response.Content.ReadFromJsonAsync<Envelope>(
                cancellationToken: budget.Token).ConfigureAwait(false);
            return envelope is { Code: 0, Req: { Code: 0, Data.Body.Song.List: { } songs } }
                ? SelectRecording(request, songs) : default;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return default;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            return default;
        }
    }

    internal static string BuildQuery(LyricsRequest request) => string.Join(" ",
        new[] { SearchLabel(request.Title), SearchLabel(request.Artist), SearchLabel(request.Album) }
            .Where(text => text.Length != 0));

    internal static (QQMusicSearchResult? Candidate, bool Ambiguous) SelectRecording(
        LyricsRequest request, IEnumerable<Song> songs)
    {
        if (string.IsNullOrWhiteSpace(request.Album))
            return default;

        var separators = request.ArtistSeparators ?? ArtistSeparatorSettings.Default.Separators;
        var requestArtists = ArtistSeparatorPolicy.Split(request.Artist, separators);
        var duration = LyricsSearch.ToDurationMilliseconds(request.DurationSeconds);
        var allowAlias = duration is > 0 && request.MatchStrictness != LyricsMatchStrictness.Exact;
        var matches = songs.Where(song =>
            song.Id > 0 && song.Interval is >= 0 and <= int.MaxValue / 1000 && !string.IsNullOrWhiteSpace(song.Mid) &&
            SameLabel(request.Title, song.Title, allowAlias) &&
            song.Album is { } album &&
            (SameLabel(request.Album, album.Title, allowAlias) ||
             SameLabel(request.Album, album.Name, allowAlias)) &&
            song.Singer is { Length: > 0 } singers &&
            (SameLabel(request.Artist, string.Join("/", singers.Select(singer => singer.Name)), allowAlias) ||
             requestArtists.Length == singers.Length && requestArtists.Zip(singers,
                 (expected, singer) => SameLabel(expected, singer.Title, allowAlias) ||
                                       SameLabel(expected, singer.Name, allowAlias)).All(static same => same)) &&
            (duration is null || song.Interval > 0 && Math.Abs(song.Interval * 1000d - duration.Value) <= 2000))
            .DistinctBy(static song => (song.Id, song.Mid)).Take(2).ToArray();

        if (matches.Length != 1)
            return (null, matches.Length > 1);

        var match = matches[0];
        var candidate = new QQMusicSearchResult(
            match.Title!, match.Singer!.Select(singer => singer.Name ?? singer.Title ?? "").ToArray(),
            match.Album!.Name ?? match.Album.Title ?? "", null, match.Interval * 1000,
            match.Id.ToString(CultureInfo.InvariantCulture), match.Mid!);
        // Candidate is already identified by title, every singer, album and any available duration.
        // Exact mode still requires the SDK's Perfect score and does not ignore translated suffixes.
        candidate.MatchType = request.MatchStrictness == LyricsMatchStrictness.Exact
            ? CompareHelper.CompareTrack(LyricsSearch.ToTrackMetadata(request), candidate)
            : CompareHelper.MatchType.VeryHigh;
        return candidate.MatchType >= LyricsMatchPolicy.ToMinimumMatch(request.MatchStrictness)
            ? (candidate, false) : default;
    }

    private static string Normalize(string? text) => (text ?? "").Trim().Normalize(NormalizationForm.FormKC);

    private static bool SameLabel(string? expected, string? actual, bool allowAlias)
    {
        var left = Normalize(expected);
        var right = Normalize(actual);
        if (left.Length == 0 || right.Length == 0)
            return false;
        if (left.Equals(right, StringComparison.OrdinalIgnoreCase))
            return true;

        // Ignore a translated display suffix only if the primary labels agree. Never match
        // merely on a translation, and never strip parenthetical versions like (Live) or
        // (Instrumental) from Korean/Chinese labels.
        return allowAlias && SearchLabel(left).Equals(SearchLabel(right), StringComparison.OrdinalIgnoreCase) &&
               !(TranslatedLabel.IsMatch(left) && TranslatedLabel.IsMatch(right));
    }

    private static string SearchLabel(string? text)
    {
        var normalized = Normalize(text);
        var parts = TranslatedLabel.Match(normalized);
        if (!parts.Success)
            return normalized;
        var primary = parts.Groups[1].Value.TrimEnd();
        var suffix = parts.Groups[2].Value.Trim();

        // QQ presents bilingual Korean/Chinese track and album labels and English/Korean artist
        // labels in this shape. Only accept the proposed script pair. In particular, a Latin
        // suffix on a non-Latin track is not treated as a translation (e.g. Live, DJ, Remix).
        var primaryScript = GetScript(primary);
        var suffixScript = GetScript(suffix);
        if (primary.IndexOfAny(['(', ')']) >= 0 || suffixScript == LabelScript.Unknown)
            return normalized;
        var translated = primaryScript == LabelScript.Korean && suffixScript == LabelScript.Han ||
                         primaryScript == LabelScript.Latin && suffixScript == LabelScript.Korean;
        if (!translated || VersionWords.Any(word => suffix.Contains(word, StringComparison.OrdinalIgnoreCase)))
            return normalized;
        return primary;
    }

    private static readonly string[] VersionWords =
    [
        "版", "现场", "現場", "伴奏", "翻唱", "纯音乐", "純音樂", "试听", "試聽",
        "라이브", "버전", "반주", "커버", "리믹스", "연주", "무반주"
    ];

    private enum LabelScript { Unknown, Latin, Korean, Han }

    private static LabelScript GetScript(string text)
    {
        var result = LabelScript.Unknown;
        foreach (var ch in text)
        {
            if (!char.IsLetter(ch)) continue;
            var script = ch switch
            {
                >= '\uac00' and <= '\ud7a3' => LabelScript.Korean,
                >= '\u3400' and <= '\u9fff' => LabelScript.Han,
                >= 'A' and <= 'Z' or >= 'a' and <= 'z' => LabelScript.Latin,
                _ => LabelScript.Unknown
            };
            if (script == LabelScript.Unknown || result != LabelScript.Unknown && result != script)
                return LabelScript.Unknown;
            result = script;
        }
        return result;
    }
}
