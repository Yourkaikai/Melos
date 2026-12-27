using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services.Lyrics;

// Explicit user action only. No account, media URL, browser cookies, or automatic lookup.
internal static class SodaShareLyrics
{
    private const int MaxPageBytes = 1024 * 1024;
    private const string Marker = "\"audioWithLyricsOption\"";

    internal sealed record Match(string Title, string Artist, double Duration, LyricsResult Lyrics);

    internal static Task<Match?> FetchAsync(string input, CancellationToken cancellationToken = default, bool filterInfoLines = true) =>
        FetchAsync(LyricsHttpClients.SharePage, input, cancellationToken, filterInfoLines);

    internal static async Task<Match?> FetchAsync(
        HttpClient client, string input, CancellationToken cancellationToken = default, bool filterInfoLines = true)
    {
        if (!TryUrl(input, out var url, out var id)) return null;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(6));
        for (int hop = 0; hop < 4; hop++)
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, budget.Token)
                .ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                var next = response.Headers.Location;
                if (next is null || !Uri.TryCreate(url, next, out var resolved) ||
                    !TrySingleUrl(resolved.AbsoluteUri, out url, out id, redirect: true)) return null;
                continue;
            }

            if (!LyricsHttpClients.IsSuccessfulShareResponse(response) || id is null ||
                response.Content.Headers.ContentLength > MaxPageBytes) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(budget.Token).ConfigureAwait(false);
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(buffer, budget.Token).ConfigureAwait(false)) > 0)
            {
                if (output.Length + read > MaxPageBytes) return null;
                output.Write(buffer, 0, read);
            }
            return Parse(output.ToArray(), id, filterInfoLines);
        }
        return null;
    }

    internal static bool TryUrl(string? input, out Uri url, out string? trackId)
    {
        url = null!;
        trackId = null;
        foreach (var candidate in ShareLinkExtractor.ExtractHttpsCandidates(input))
        {
            if (TrySingleUrl(candidate, out url, out trackId))
                return true;
        }
        return false;
    }

    private static bool TrySingleUrl(string input, out Uri url, out string? trackId, bool redirect = false)
    {
        url = null!;
        trackId = null;
        if (input.Length > ShareLinkExtractor.MaxUrlLength || !Uri.TryCreate(input.Trim(), UriKind.Absolute, out var source) ||
            (source.Scheme != Uri.UriSchemeHttps && !(redirect && source.Scheme == Uri.UriSchemeHttp)) ||
            !source.IsDefaultPort || source.UserInfo.Length != 0) return false;
        if (source.Host == "qishui.douyin.com" && source.AbsolutePath.StartsWith("/s/", StringComparison.Ordinal))
        {
            var token = source.AbsolutePath[3..].TrimEnd('/');
            if (token.Length is < 4 or > 40 || !token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return false;
            url = new Uri($"https://qishui.douyin.com/s/{token}/");
            return true;
        }
        if (source.Host != "music.douyin.com" || source.AbsolutePath.TrimEnd('/') != "/qishui/share/track") return false;
        var ids = source.Query.TrimStart('?').Split('&')
            .Where(p => p.StartsWith("track_id=", StringComparison.Ordinal)).Select(p => p[9..]).ToArray();
        if (ids is not [var id] || id.Length is < 10 or > 20 || !id.All(char.IsAsciiDigit)) return false;
        trackId = id;
        url = new Uri($"https://music.douyin.com/qishui/share/track?track_id={id}");
        return true;
    }

    internal static Match? Parse(ReadOnlySpan<byte> page, string trackId, bool filterInfoLines = true)
    {
        int begin = page.IndexOf(Encoding.UTF8.GetBytes(Marker));
        if (begin < 0 || page.Length > MaxPageBytes) return null;
        var rest = page[(begin + Marker.Length)..];
        int colon = rest.IndexOf((byte)':');
        if (colon is < 0 or > 16) return null;
        try
        {
            var reader = new Utf8JsonReader(rest[(colon + 1)..], new JsonReaderOptions { MaxDepth = 32 });
            using var doc = JsonDocument.ParseValue(ref reader);
            var item = doc.RootElement;
            var title = Str(item, "trackName");
            var artist = Str(item, "artistName");
            var duration = Num(item, "duration");
            if (title.Length == 0 || artist.Length == 0 || !(duration is > 0 and <= 86400) ||
                !item.TryGetProperty("lyrics", out var lyric) || lyric.ValueKind != JsonValueKind.Object ||
                !lyric.TryGetProperty("sentences", out var sentences) || sentences.ValueKind != JsonValueKind.Array ||
                sentences.GetArrayLength() > 1500) return null;
            // An excerpt with a declared offset cannot be aligned to the full player timeline.
            if (Math.Abs(Num(item, "offsetDuration")) > .001) return null;
            var lines = new List<LyricLine>();
            foreach (var s in sentences.EnumerateArray())
            {
                string wordsText = Str(s, "text");
                double start = Num(s, "startMs") / 1000;
                double end = Math.Min(Num(s, "endMs") / 1000, duration);
                if (wordsText.Length is 0 or > 1024 || start < 0 || start >= duration || end <= start) continue;
                var words = new List<LyricWord>();
                if (s.TryGetProperty("words", out var spans) && spans.ValueKind == JsonValueKind.Array &&
                    spans.GetArrayLength() <= 512)
                {
                    foreach (var w in spans.EnumerateArray())
                    {
                        var wStart = Num(w, "startMs") / 1000;
                        var wEnd = Num(w, "endMs") / 1000;
                        var value = Str(w, "text");
                        if (value.Length is > 0 and <= 256 && wStart >= start - .001001 && wEnd <= end + .001001 && Math.Min(end, wEnd) > Math.Max(start, wStart))
                            words.Add(new LyricWord(Math.Max(start, wStart), Math.Min(end, wEnd), LyricTextEncoding.DecodePlain(value)));
                    }
                }
                wordsText = LyricTextEncoding.DecodePlain(wordsText);
                if (LyricPlaceholderPolicy.IsPlaceholder(wordsText)) continue;
                words = words.OrderBy(word => word.Start).ToList();
                LyricTextEncoding.RepairWordBoundaries(words, wordsText);
                lines.Add(new LyricLine(start, end, wordsText) { Words = words.AsReadOnly() });
            }
            lines = lines.OrderBy(line => line.Start).ToList();
            if (filterInfoLines)
                LyricsTextParser.FilterSharedLines(lines, new LyricsRequest(title, artist, "", duration, null));
            if (lines.Count < 2) return null;
            var sync = lines.All(l => l.Words.Count > 0) ? LyricsSyncType.SyllableSynced :
                       lines.Any(l => l.Words.Count > 0) ? LyricsSyncType.MixedSynced : LyricsSyncType.LineSynced;
            return new Match(title, artist, duration, new LyricsResult(LyricsSourceCatalog.SodaMusic,
                new LyricDocument(lines.ToArray(), sync, "SodaShare"))
                { TimingKey = $"SodaShare:{trackId}" });
        }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    internal static bool SameSong(MediaSnapshot snapshot, Match match) =>
        snapshot.IsConnected && MediaSourceKindPolicy.MatchesSourceId(snapshot.SourceId, MediaSourceKindPolicy.SodaMusicIdFragments) &&
        Key(snapshot.Title) == Key(match.Title) && SameArtists(snapshot, match.Artist) &&
        snapshot.Duration > 0 && Math.Abs(snapshot.Duration - match.Duration) <= 2;

    private static bool SameArtists(MediaSnapshot snapshot, string shared)
    {
        if (string.IsNullOrWhiteSpace(snapshot.Artist) || string.IsNullOrWhiteSpace(shared)) return false;
        if (Key(snapshot.Artist) == Key(shared)) return true;

        // An individual performer can be called AC/DC, R&B, or even "Smith, John".
        // Trust the client's links. With only display text, prefer explicit separators.
        var expected = snapshot.ArtistCredits ?? SplitArtists(snapshot.Artist);
        if (expected.Count < 2) return false;

        var names = SplitArtists(shared);
        if (names.Length != expected.Count)
            names = shared.Normalize(NormalizationForm.FormKC).Split(['/', '&', ',', '、', ';']);
        return names.Length == expected.Count && names.All(name => !string.IsNullOrWhiteSpace(name)) &&
            expected.Select(Key).Order(StringComparer.Ordinal).SequenceEqual(names.Select(Key).Order(StringComparer.Ordinal));
    }

    private static string[] SplitArtists(string value) => value.Normalize(NormalizationForm.FormKC)
        .Replace(" / ", "、").Replace(" & ", "、").Split([',', '、', ';']);

    private static string Key(string s) => new string(s.Normalize(NormalizationForm.FormKC)
        .Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();

    private static string Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() ?? "" : "";
    private static double Num(JsonElement e, string key) =>
        e.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetDouble(out var d) && double.IsFinite(d) ? d : 0;
}
