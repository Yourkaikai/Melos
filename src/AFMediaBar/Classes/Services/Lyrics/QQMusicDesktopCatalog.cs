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
    private static readonly Regex TranslatedLabel = new(@"^(.+?)\s*\(([^()]+)\)$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private const string SearchEndpoint = "https://u.y.qq.com/cgi-bin/musicu.fcg";

    internal sealed record NamedEntity(string? Name, string? Title);
    internal sealed record Song(long Id, string? Mid, string? Title, string? Name, int Interval,
        NamedEntity[]? Singer, NamedEntity? Album)
    {
        [System.Text.Json.Serialization.JsonPropertyName("index_album")]
        public JsonElement IndexAlbum { get; init; }

        internal long TrackNumber => IndexAlbum.ValueKind switch
        {
            JsonValueKind.Number when IndexAlbum.TryGetInt64(out var number) => number,
            JsonValueKind.String when long.TryParse(IndexAlbum.GetString(), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var number) => number,
            _ => 0
        };
    }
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
        var http = client ?? LyricsHttpClients.Catalog;
        var primaryQuery = BuildQuery(request);
        var fallbackQuery = BuildAlbumFreeQuery(request);

        var (songs, reqCode) = await SearchSongsAsync(http, primaryQuery, budget.Token, cancellationToken).ConfigureAwait(false);
        if (reqCode is not null and not 0)
        {
            AppLogService.Current?.Info("Lyrics",
                $"QQ 桌面目录搜索返回异常码 code={reqCode}，跳过重复查询并交由后续源回退 / QQ desktop catalog returned code={reqCode}; falling back.");
            return default;
        }
        if (songs is { Length: > 0 })
        {
            var matched = SelectRecording(request, songs);
            if (matched.Candidate is not null || matched.Ambiguous)
                return matched;
        }

        // QQ's desktop search occasionally returns zero rows when long foreign/bilingual album
        // names are concatenated into the query string. Retry without album text while keeping
        // SelectRecording's strict album/artist/duration verification intact.
        if (fallbackQuery.Length > 0 && !string.Equals(fallbackQuery, primaryQuery, StringComparison.OrdinalIgnoreCase) &&
            !budget.Token.IsCancellationRequested)
        {
            var (fallbackSongs, fallbackCode) = await SearchSongsAsync(http, fallbackQuery, budget.Token, cancellationToken).ConfigureAwait(false);
            if (fallbackCode is not null and not 0)
            {
                AppLogService.Current?.Info("Lyrics",
                    $"QQ 桌面目录回退搜索返回异常码 code={fallbackCode} / QQ desktop catalog fallback returned code={fallbackCode}.");
                return default;
            }
            if (fallbackSongs is { Length: > 0 })
                return SelectRecording(request, fallbackSongs);
        }

        return default;
    }

    private static async Task<(Song[]? Songs, int? ReqCode)> SearchSongsAsync(
        HttpClient http, string query, CancellationToken budgetToken, CancellationToken callerToken)
    {
        if (string.IsNullOrWhiteSpace(query))
            return default;

        try
        {
            using var response = await http.PostAsJsonAsync(SearchEndpoint, new
            {
                comm = new { ct = 19, cv = 1859 },
                req = new
                {
                    module = "music.search.SearchCgiService",
                    method = "DoSearchForQQMusicDesktop",
                    param = new { search_type = 0, query, page_num = 1, num_per_page = 20 }
                }
            }, budgetToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                LyricsLookupDiagnostics.Observe(response.StatusCode);
                return default;
            }
            var envelope = await response.Content.ReadFromJsonAsync<Envelope>(
                cancellationToken: budgetToken).ConfigureAwait(false);
            if (envelope is { Code: 0, Req: { Code: 0, Data.Body.Song.List: { } songs } })
                return (songs, 0);
            return (null, envelope?.Req?.Code);
        }
        catch (OperationCanceledException ex) when (!callerToken.IsCancellationRequested)
        {
            LyricsLookupDiagnostics.Observe(ex);
            return default;
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or JsonException)
        {
            LyricsLookupDiagnostics.Observe(ex);
            return default;
        }
    }

    private static string SearchTitle(LyricsRequest request) =>
        SearchLabel(request.Title, allowHanOnly: !string.IsNullOrWhiteSpace(request.Album) &&
            request.MatchStrictness != LyricsMatchStrictness.Exact && LyricsSearch.ToDurationMilliseconds(request.DurationSeconds) is > 0);

    internal static string SearchArtist(LyricsRequest request, bool compact = false)
    {
        var artists = ArtistSeparatorPolicy.Split(request.Artist,
            request.ArtistSeparators ?? ArtistSeparatorSettings.Default.Separators);
        if (artists.Length > 4)
            return ArtistName(LyricsSearch.CleanArtist(request.Artist, request.ArtistSeparators));
        // A short query helps QQ find the actual performer after label credits.
        // Selection below still checks every credit, including the labels.
        var primary = artists.Select(ArtistName).ToArray();
        if (primary.SequenceEqual(artists.Select(Normalize)))
            return Normalize(request.Artist);
        return compact ? primary[^1] : string.Join(" ", primary);
    }

    // These two QQ label credits precede the sole vocalist on Key soundtrack
    // releases. Never infer that an arbitrary multi-artist credit is a label.
    internal static string? SoundtrackVocalist(string? artist, IReadOnlyList<string>? separators)
    {
        if (artist?.StartsWith("VISUAL ARTS", StringComparison.OrdinalIgnoreCase) != true) return null;
        var names = ArtistSeparatorPolicy.Split(artist, separators ?? ArtistSeparatorSettings.Default.Separators);
        return names.Length == 3 && SameArtist("VISUAL ARTS", names[0], false) &&
               SameArtist("Key Sounds Label", names[1], true) ? ArtistName(names[2]) : null;
    }

    internal static string BuildQuery(LyricsRequest request) => string.Join(" ",
        new[] { SearchTitle(request), SearchArtist(request), SearchLabel(request.Album) }
            .Where(text => text.Length != 0));

    internal static string BuildAlbumFreeQuery(LyricsRequest request) => string.Join(" ",
        new[] { LyricsMatchPolicy.SearchTitleHint(request.Title), SearchArtist(request, compact: true) }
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
            SameTitle(request, song.Title, allowAlias, duration, song.Interval * 1000d) &&
            song.Album is { } album &&
            (SameAlbum(request.Album, album.Title, allowAlias) ||
             SameAlbum(request.Album, album.Name, allowAlias)) &&
            song.Singer is { Length: > 0 } singers &&
            (SameLabel(request.Artist, string.Join("/", singers.Select(singer => singer.Name)), false) ||
             MatchArtists(requestArtists, singers, (expected, singer) =>
                    SameArtist(expected, singer.Title, allowAlias) || SameArtist(expected, singer.Name, allowAlias))) &&
            (duration is null || song.Interval > 0 && Math.Abs(song.Interval * 1000d - duration.Value) <= 2000))
            .ToArray();

        // The player and a multi-disc catalog may count tracks differently. A number
        // breaks ties; never let it veto a single, independently timed recording.
        var uniqueTimedMatch = request.MatchStrictness == LyricsMatchStrictness.Balanced && duration is > 0 &&
            matches.Length > 0 && matches.All(song => song.Id == matches[0].Id && song.Mid == matches[0].Mid &&
                Math.Abs(song.Interval * 1000d - duration.Value) < 1500);
        if (!uniqueTimedMatch && request.QQTrackNumber > 0 && matches.Any(song => song.TrackNumber > 0))
        {
            matches = matches.Where(song => song.TrackNumber == request.QQTrackNumber).ToArray();
            if (matches.Length == 0)
                return (null, true);
        }
        matches = matches.DistinctBy(static song => (song.Id, song.Mid)).Take(2).ToArray();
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

    private static string AlbumName(string? name) => name?.Contains('/') == true
        ? string.Join("/", name.Split('/', StringSplitOptions.TrimEntries)) : name ?? "";

    internal static bool SameAlbum(string? expected, string? actual, bool allowAlias) =>
        SameLabel(AlbumName(expected), AlbumName(actual), allowAlias);

    internal static bool MatchArtists<T>(string[] expected, T[] singers, Func<string, T, bool> matches)
    {
        if (expected.Length == 0 || expected.Length != singers.Length || singers.Length > 256) return false;
        var used = new bool[singers.Length];
        foreach (var artist in expected)
        {
            int i = 0;
            while (i < singers.Length && (used[i] || !matches(artist, singers[i]))) i++;
            if (i == singers.Length) return false;
            used[i] = true;
        }
        return true;
    }

    internal static bool SameArtist(string? expected, string? actual, bool allowAlias)
    {
        var left = LyricsMatchPolicy.NormalizeText(expected ?? "");
        var right = LyricsMatchPolicy.NormalizeText(actual ?? "");
        if (left.Length == 0 || right.Length == 0) return false;
        if (left.Equals(right, StringComparison.OrdinalIgnoreCase)) return true;
        return allowAlias && (ArtistName(left).Equals(right, StringComparison.OrdinalIgnoreCase) ||
                              ArtistName(right).Equals(left, StringComparison.OrdinalIgnoreCase));
    }

    // Readings belong to individual singer fields only. A title or an album
    // ending in Japanese text can identify a different recording.
    private static string ArtistName(string text)
    {
        var normalized = Normalize(text);
        var parts = TranslatedLabel.Match(normalized);
        if (!parts.Success) return normalized;
        var primary = parts.Groups[1].Value.TrimEnd();
        var reading = parts.Groups[2].Value.Trim();
        var original = GetScript(primary, allowMixedArtist: true);
        var alias = GetScript(reading);
        if (primary.IndexOfAny(['(', ')']) >= 0 || original == LabelScript.Unknown ||
            alias == LabelScript.Unknown || original == alias ||
            LyricsMatchPolicy.IsVersionLabel(reading) || reading.Equals("DJ", StringComparison.OrdinalIgnoreCase))
            return normalized;
        return primary;
    }

    // Both callers also verify every artist and the album when the player supplies it.
    // A Kanji-only title is never evidence for removing a suffix on an artist or album.
    internal static bool SameTitle(LyricsRequest request, string? title, bool allowAlias, int? expectedMs, double? actualMs) =>
        SameLabel(request.Title, title, allowAlias, allowHanOnly: !string.IsNullOrWhiteSpace(request.Album) &&
            expectedMs is > 0 && actualMs is > 0 && Math.Abs(actualMs.Value - expectedMs.Value) < 1500);

    internal static bool SameLabel(string? expected, string? actual, bool allowAlias, bool allowHanOnly = false)
    {
        var left = LyricsMatchPolicy.NormalizeText(expected ?? "");
        var right = LyricsMatchPolicy.NormalizeText(actual ?? "");
        if (left.Length == 0 || right.Length == 0)
            return false;
        if (left.Equals(right, StringComparison.OrdinalIgnoreCase))
            return true;

        // Ignore a translated display suffix only if the primary labels agree. Never match
        // merely on a translation, and never strip parenthetical versions like (Live) or
        // (Instrumental) from Korean/Chinese labels.
        if (!allowAlias) return false;
        var primaryLeft = SearchLabel(left, allowHanOnly);
        var primaryRight = SearchLabel(right, allowHanOnly);
        return primaryLeft.Equals(primaryRight, StringComparison.OrdinalIgnoreCase) &&
               (primaryLeft == left || primaryRight == right);
    }

    private static string SearchLabel(string? text, bool allowHanOnly = false)
    {
        var normalized = Normalize(text);
        if (LyricsMatchPolicy.WithoutChineseSuffix(normalized, allowHanOnly) is { } original)
            return original;
        var parts = TranslatedLabel.Match(normalized);
        if (!parts.Success)
            return normalized;
        var primary = parts.Groups[1].Value.TrimEnd();
        var suffix = parts.Groups[2].Value.Trim();

        // QQ also presents English/Korean artist labels. Never drop a Latin
        // suffix on a non-Latin track here (e.g. Live, DJ, Remix).
        var primaryScript = GetScript(primary);
        var suffixScript = GetScript(suffix);
        if (primary.IndexOfAny(['(', ')']) >= 0 || suffixScript == LabelScript.Unknown)
            return normalized;
        var translated = primaryScript == LabelScript.Latin && suffixScript == LabelScript.Korean;
        if (!translated || VersionWords.Any(word => suffix.Contains(word, StringComparison.OrdinalIgnoreCase)))
            return normalized;
        return primary;
    }

    private static readonly string[] VersionWords =
    [
        "版", "现场", "現場", "伴奏", "翻唱", "纯音乐", "純音樂", "试听", "試聽",
        "라이브", "버전", "반주", "커버", "리믹스", "연주", "무반주"
    ];

    private enum LabelScript { Unknown, Latin, Korean, Han, Japanese, MixedArtist }

    private static LabelScript GetScript(string text, bool allowMixedArtist = false)
    {
        var result = LabelScript.Unknown;
        foreach (var ch in text)
        {
            if (!char.IsLetter(ch)) continue;
            var script = ch switch
            {
                >= '\uac00' and <= '\ud7a3' => LabelScript.Korean,
                >= '\u3041' and <= '\u3096' or >= '\u30a1' and <= '\u30fa' or '\u30fc' => LabelScript.Japanese,
                '々' or >= '\u3400' and <= '\u9fff' => LabelScript.Han,
                >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '\u00c0' and <= '\u024f' or
                    >= '\u1e00' and <= '\u1eff' => LabelScript.Latin,
                _ => LabelScript.Unknown
            };
            if (script == LabelScript.Han && result == LabelScript.Japanese) continue;
            if (script == LabelScript.Japanese && result == LabelScript.Han) result = LabelScript.Japanese;
            if (allowMixedArtist && script is LabelScript.Han or LabelScript.Japanese or LabelScript.Latin &&
                (result == LabelScript.MixedArtist || result == LabelScript.Latin && script != LabelScript.Latin ||
                    result is LabelScript.Han or LabelScript.Japanese && script == LabelScript.Latin))
            {
                result = LabelScript.MixedArtist;
                continue;
            }
            if (script == LabelScript.Unknown || result != LabelScript.Unknown && result != script)
                return LabelScript.Unknown;
            result = script;
        }
        return result;
    }
}
