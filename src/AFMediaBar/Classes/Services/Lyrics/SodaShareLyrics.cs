using System.Globalization;
using System.IO;
using System.Net;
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
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All
    });

    internal sealed record Match(string Title, string Artist, double Duration, LyricsResult Lyrics);

    internal static async Task<Match?> FetchAsync(string input, CancellationToken cancellationToken = default)
    {
        if (!TryUrl(input, out var url, out var id)) return null;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(6));
        for (int hop = 0; hop < 4; hop++)
        {
            using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, budget.Token);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                var next = response.Headers.Location;
                if (next is null || !Uri.TryCreate(url, next, out var resolved) ||
                    !TryUrl(resolved.AbsoluteUri, out url, out id)) return null;
                continue;
            }

            if (!response.IsSuccessStatusCode || id is null ||
                response.Content.Headers.ContentLength > MaxPageBytes) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(budget.Token);
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(buffer, budget.Token)) > 0)
            {
                if (output.Length + read > MaxPageBytes) return null;
                output.Write(buffer, 0, read);
            }
            return Parse(output.ToArray(), id);
        }
        return null;
    }

    internal static bool TryUrl(string input, out Uri url, out string? trackId)
    {
        url = null!;
        trackId = null;
        if (input.Length > 2048 || !Uri.TryCreate(input.Trim(), UriKind.Absolute, out var source) ||
            source.Scheme != Uri.UriSchemeHttps || !source.IsDefaultPort || source.UserInfo.Length != 0) return false;
        if (source.Host == "qishui.douyin.com" && source.AbsolutePath.StartsWith("/s/", StringComparison.Ordinal))
        {
            var token = source.AbsolutePath[3..].TrimEnd('/');
            if (token.Length is < 4 or > 40 || !token.All(char.IsAsciiLetterOrDigit)) return false;
            url = new Uri($"https://qishui.douyin.com/s/{token}/");
            return true;
        }
        if (source.Host != "music.douyin.com" || source.AbsolutePath != "/qishui/share/track") return false;
        var ids = source.Query.TrimStart('?').Split('&')
            .Where(p => p.StartsWith("track_id=", StringComparison.Ordinal)).Select(p => p[9..]).ToArray();
        if (ids is not [var id] || id.Length is < 10 or > 20 || !id.All(char.IsAsciiDigit)) return false;
        trackId = id;
        url = new Uri($"https://music.douyin.com/qishui/share/track?track_id={id}");
        return true;
    }

    internal static Match? Parse(ReadOnlySpan<byte> page, string trackId)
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
            if (title.Length == 0 || artist.Length == 0 || !(duration is > 0 and <= 3600) ||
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
                        if (value.Length is > 0 and <= 256 && wStart >= start && wEnd > wStart && wEnd <= end)
                            words.Add(new LyricWord(wStart, wEnd, value));
                    }
                }
                lines.Add(new LyricLine(start, end, wordsText) { Words = words.AsReadOnly() });
            }
            if (lines.Count < 2) return null;
            var sync = lines.All(l => l.Words.Count > 0) ? LyricsSyncType.SyllableSynced :
                       lines.Any(l => l.Words.Count > 0) ? LyricsSyncType.MixedSynced : LyricsSyncType.LineSynced;
            return new Match(title, artist, duration, new LyricsResult(LyricsSourceCatalog.SodaMusic,
                new LyricDocument(lines.OrderBy(l => l.Start).ToArray(), sync, "SodaShare"))
                { TimingKey = $"{LyricsSourceCatalog.SodaMusic}:{trackId}" });
        }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    internal static bool SameSong(MediaSnapshot snapshot, Match match) =>
        snapshot.IsConnected && MediaSourceKindPolicy.MatchesSourceId(snapshot.SourceId, MediaSourceKindPolicy.SodaMusicIdFragments) &&
        Key(snapshot.Title) == Key(match.Title) && ArtistKey(snapshot.Artist) == ArtistKey(match.Artist) &&
        snapshot.Duration > 0 && Math.Abs(snapshot.Duration - match.Duration) <= 2;

    internal static bool SamePlayback(MediaSnapshot a, MediaSnapshot b) =>
        a.IsConnected && b.IsConnected && string.Equals(a.SourceId,b.SourceId,StringComparison.OrdinalIgnoreCase) &&
        Key(a.Title) == Key(b.Title) && ArtistKey(a.Artist) == ArtistKey(b.Artist) &&
        a.Duration > 0 && b.Duration > 0 && Math.Abs(a.Duration - b.Duration) <= 2;

    private static string Key(string s) => new string(s.Normalize(NormalizationForm.FormKC)
        .Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();

    private static string ArtistKey(string s) => string.Join("/", s.Split(['/', '／', '、', ';', '；'],
        StringSplitOptions.RemoveEmptyEntries).Select(Key).OrderBy(x => x, StringComparer.Ordinal));

    private static string Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() ?? "" : "";
    private static double Num(JsonElement e, string key) =>
        e.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetDouble(out var d) && double.IsFinite(d) ? d : 0;
}
