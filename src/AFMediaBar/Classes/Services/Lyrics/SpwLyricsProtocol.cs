using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services.Lyrics;

internal enum SpwStatusKind { Waiting, Active, NoMatch, Unavailable, Denied }

internal sealed record SpwFrame(LyricsResult Lyrics, SpwLyricClock? Clock);

// One instance per SSE connection. The same plugin can restart its event
// server without changing sessionId, resetting playbackRevision to zero.
internal sealed partial class SpwLyricsProtocol(LyricsRequest selected)
{
    private string? _session, _trackKey;
    private long _revision = -1, _trackRevision = -1, _playbackRevision = -1;
    internal SpwFrame? Current { get; private set; }

    internal bool Apply(string name, string json, string? eventId)
    {
        if (name is not ("snapshot" or "playback")) return false;
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 24 });
        var message = doc.RootElement;
        if (Number(message, "protocolVersion") != 1 || Text(message, "sessionId") is not { Length: > 0 } session ||
            Number(message, "revision") is not (>= 0 and var revision) ||
            Number(message, "trackRevision") is not (>= 0 and var trackRevision))
            throw new JsonException("Unsupported SPW event.");

        if (name == "playback")
        {
            if (Current is null || session != _session || revision != _revision || trackRevision != _trackRevision ||
                Text(message, "trackKey") != _trackKey || Number(message, "playbackRevision") is not (>= 0 and var pb) ||
                pb < _playbackRevision) return false;
            _playbackRevision = pb;
            Current = Text(message, "state") is "stopped" or "ended" ? null : Current with
            {
                Clock = ReadClock(message, Number(message, "durationMs") ?? 0, Current.Clock?.Duration)
            };
            return true;
        }

        if (session == _session && (revision < _revision || trackRevision < _trackRevision)) return false;
        long baseline = -1;
        if (eventId?.StartsWith(FormattableString.Invariant($"{session}:{revision}:"), StringComparison.Ordinal) == true &&
            long.TryParse(eventId.AsSpan(eventId.LastIndexOf(':') + 1), out var id)) baseline = id;
        if (session == _session && revision == _revision && baseline < _playbackRevision) return false;
        _playbackRevision = session == _session ? Math.Max(baseline, _playbackRevision) : baseline;
        _session = session;
        _revision = revision;
        _trackRevision = trackRevision;
        Current = null;
        _trackKey = null;
        var identity = Child(message, "identity");
        var track = Child(message, "track");
        var lyrics = Child(message, "lyrics");
        var playback = Child(message, "playback");
        if (Child(message, "active").ValueKind != JsonValueKind.True ||
            Text(identity, "sessionId") != session || Number(identity, "trackRevision") != trackRevision ||
            Text(identity, "trackKey") is not { Length: > 0 and <= 256 } key ||
            Text(playback, "state") is "stopped" or "ended" ||
            Text(lyrics, "status") != "ready" || Child(lyrics, "available").ValueKind != JsonValueKind.True ||
            !Matches(track)) return true;

        long duration = Number(track, "durationMs") ?? 0;
        var request = selected with { DurationSeconds = duration > 0 ? duration / 1000d : selected.DurationSeconds };
        if (ParseLyrics(lyrics, request) is not { } result) return true;
        _trackKey = key;
        if (key.Length == 64 && key.All(char.IsAsciiHexDigit)) result = result with { TimingKey = "spw:" + key };
        // SPL/TTML file offsets were already applied upstream. Positive plugin
        // offset delays the lyric. Melos' independent manual adjustment comes later.
        double shift = -Math.Clamp(Number(lyrics, "offsetMs") ?? 0, -600000, 600000) / 1000d;
        Current = new(LyricTimingPolicy.WithAdvanceSeconds(result, shift), ReadClock(playback, duration, null));
        return true;
    }

    private bool Matches(JsonElement track)
    {
        static bool Same(string? a, string? b) =>
            string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
        if (!Same(selected.Title, Text(track, "title"))) return false;
        var album = Text(track, "album");
        if (!string.IsNullOrWhiteSpace(selected.Album) && !string.IsNullOrWhiteSpace(album) && !Same(selected.Album, album))
            return false;
        long duration = Number(track, "durationMs") ?? 0;
        bool known = duration > 0 && selected.DurationSeconds is > 0;
        if (known && Math.Abs(duration / 1000d - selected.DurationSeconds!.Value) > 2) return false;
        var artist = Text(track, "artist");
        if (string.IsNullOrWhiteSpace(selected.Artist) || string.IsNullOrWhiteSpace(artist))
            return known && string.IsNullOrWhiteSpace(selected.Artist) && string.IsNullOrWhiteSpace(artist);
        if (Same(selected.Artist, artist)) return true;
        var credits = Child(track, "artists");
        return credits.ValueKind == JsonValueKind.Array &&
            ArtistSeparatorPolicy.Split(selected.Artist, selected.ArtistSeparators)
                .SequenceEqual(credits.EnumerateArray().Select(a => a.GetString()?.Trim()), StringComparer.OrdinalIgnoreCase);
    }

    private SpwLyricClock? ReadClock(JsonElement state, long duration, double? prior)
    {
        if (Number(state, "positionMs") is not (>= 0 and var position) ||
            Number(state, "sampledAtMs") is not (> 0 and var sampled)) return null;
        double rate = 0;
        if (Text(state, "state") == "playing" && Child(state, "playing").ValueKind == JsonValueKind.True)
            rate = Child(state, "playbackRate") is { ValueKind: JsonValueKind.Number } speed &&
                speed.TryGetDouble(out var r) && r > 0 && double.IsFinite(r) ? r : 1;
        return new(position / 1000d, sampled, rate, duration > 0 ? duration / 1000d : prior ?? selected.DurationSeconds ?? 0);
    }

    private static JsonElement Child(JsonElement node, string field) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(field, out var value) ? value : default;
    private static string? Text(JsonElement node, string field) =>
        Child(node, field) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
    private static long? Number(JsonElement node, string field) =>
        Child(node, field) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out long n) ? n : null;

    private static LyricsResult? ParseLyrics(JsonElement lyrics, LyricsRequest request)
    {
        const string source = "SPW Lyrics";
        if (Text(lyrics, "ttml") is { Length: > 0 } ttml &&
            !ttml.Contains("<!DOCTYPE", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var timed = LyricsTextParser.Parse(ttml, request: request, filterInfoLines: request.FilterInfoLines);
                if (timed.Lines.Any(line => !string.IsNullOrWhiteSpace(line.Text))) return new(source, timed);
            }
            catch (Exception e) when (e is not OutOfMemoryException) { /* Try the public SPL representation. */ }
        }

        if (Text(lyrics, "spl") is not { Length: > 0 } spl) return null;
        if (Text(lyrics, "format") == "plain")
            return MusicPlayer2LocalLyrics.PlainText(spl, request) is { } plain ? plain with { Source = source } : null;

        // SPW closes a syllable row with [mm:ss.fff] and puts its translation
        // on the next line at the same timestamp. Preserve the final word's end.
        var primary = new StringBuilder();
        var translation = new StringBuilder();
        string? priorStamp = null;
        foreach (var row in spl.AsSpan().EnumerateLines())
        {
            var text = row.Trim().ToString();
            var stamp = InitialStamp().Match(text);
            if (!stamp.Success) continue;
            if (stamp.Value == priorStamp && !text.Contains('<'))
            {
                translation.AppendLine(text);
                continue;
            }
            priorStamp = stamp.Value;
            primary.AppendLine(text.Contains('<') ? ClosingStamp().Replace(text, "<$1>") : text);
        }
        var result = new LyricsResult(source, LyricsTextParser.Parse(primary.ToString(), translation.ToString(),
            request: request, filterInfoLines: request.FilterInfoLines));
        return LyricsAlternative.CanDisplay(result) ? result : null;
    }

    [GeneratedRegex(@"^\[[0-9]{1,4}:[0-9]{1,2}(?:[.:][0-9]{1,3})?\]")]
    private static partial Regex InitialStamp();

    [GeneratedRegex(@"\[([0-9]{1,4}:[0-9]{1,2}(?:[.:][0-9]{1,3})?)\]$")]
    private static partial Regex ClosingStamp();
}
