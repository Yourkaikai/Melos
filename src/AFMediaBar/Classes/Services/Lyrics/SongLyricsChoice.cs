using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>
/// 用户为单首歌选定的歌词条目。仅保存曲目标识和来源条目，不保存歌词或歌名。
/// A user-selected lyric entry for one recording. Stores identifiers, never lyrics or titles.
/// </summary>
public sealed record SongLyricsChoice(string Track, string Provider, string Entry)
{
    internal const int Capacity = 64;
    private static readonly ConditionalWeakTable<SongLyricsChoice, WeakReference<LyricsResult>> Applied = new();

    // Only for players whose actual duration arrives after their SMTC snapshot.
    // Never store title, album, performer or the song text in the settings file.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? OverlayTrack { get; init; }

    internal bool TryGetApplied(out LyricsResult? result)
    {
        result = null;
        return Applied.TryGetValue(this, out var weak) && weak.TryGetTarget(out result);
    }

    // A user can select the first saved row again after a provider failure.
    // Its stable identity is unchanged, but a live result replaces the fallback.
    internal static bool Changed(SongLyricsChoice? previous, SongLyricsChoice? current) =>
        !ReferenceEquals(previous, current) && (previous != current || current is not null && Applied.TryGetValue(current, out _));

    internal bool Valid =>
        (OverlayTrack is null || OverlayTrack.Length == 64 && OverlayTrack.All(char.IsAsciiHexDigit)) &&
        Track is { Length: 64 } && Track.All(char.IsAsciiHexDigit) &&
        (LyricsSourceCatalog.IsKnown(Provider) || Provider is LocalLyricsFolder.Provider or LocalLyricsFolder.Embedded &&
            Entry is not null && Entry.Length == Provider.Length + 6 + 64 &&
            Entry.StartsWith(Provider + ":file:", StringComparison.Ordinal) &&
            Entry.AsSpan(Entry.Length - 64).IndexOfAnyExcept("0123456789ABCDEF") < 0) && Entry is { Length: > 0 and <= 256 } &&
        !string.IsNullOrWhiteSpace(Entry);

    internal static LyricsRequest Request(MediaSnapshot track)
    {
        var source = track.LyricsSourceId ?? track.SourceId;
        var album = track.LyricsAlbum ?? track.QQAlbumTitle ?? track.KugouSession?.Album ?? "";
        var artist = track.LyricsArtist ?? track.Artist;
        var metadata = track.NormalizeLyricsMetadata
            ? TrackMetadataNormalizer.NormalizeForEnrichment(track.Title, artist, source, album)
            : new NormalizedTrackMetadata(track.Title, artist);
        var duration = track.LyricsSourceDuration ?? track.Duration;
        var kuwo = KuwoShareLyrics.IsSource(source);
        var hint = kuwo ? KuwoClientControls.ResolveLyricsDurationHint(duration) : duration;
        return new LyricsRequest(string.IsNullOrWhiteSpace(metadata.Title) ? track.Title : metadata.Title,
            metadata.Artist, album, hint,
            track.NetEaseRecordingId is { Length: > 0 } id && id.All(char.IsAsciiDigit) ? id : null,
            SourceAppId: source) { QQTrackNumber = track.QQTrackNumber, ChoiceDurationSeconds = kuwo ? duration : null };
    }

    // A stable ID wins. Otherwise keep versions, album, player and a whole-second
    // duration in the lookup key. Never fall back to a title-only preference.
    internal static string? Key(LyricsRequest request)
    {
        if (request.DurationSeconds is null && request.ChoiceDurationSeconds is > 0 and < 86400)
            request = request with { DurationSeconds = request.ChoiceDurationSeconds };
        if (string.IsNullOrWhiteSpace(request.SourceAppId) || string.IsNullOrWhiteSpace(request.Title))
            return null;

        static string Field(string? value)
        {
            var s = value?.Trim().ToUpperInvariant() ?? "";
            return s.Length.ToString(CultureInfo.InvariantCulture) + ":" + s;
        }

        string identity;
        if (request.NetEaseSongId is { Length: > 0 } id && id.All(char.IsAsciiDigit))
            identity = "netease:" + id;
        else if (request.DurationSeconds is > 0 and < 86400 && !string.IsNullOrWhiteSpace(request.Artist))
            identity = Field(request.SourceAppId) + Field(request.Title) + Field(request.Artist) + Field(request.Album) +
                Math.Round(request.DurationSeconds.Value, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture);
        else
            return null;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    private static string? OverlayKey(LyricsRequest request) =>
        (SpotifyTransport.IsDesktopSource(request.SourceAppId) || FoobarClientTimeline.IsSource(request.SourceAppId)) &&
        request.NetEaseSongId is null
            ? Key(request with { DurationSeconds = 1 }) : null;

    internal static SongLyricsChoice? Find(AppSettings settings, LyricsRequest request) =>
        Match(settings.SongLyricsChoices, request, allowOverlay: false);

    internal static SongLyricsChoice? Match(IReadOnlyList<SongLyricsChoice> records, LyricsRequest request, bool allowOverlay = true)
    {
        if (records.Count == 0) return null;
        if (request.ChoiceDurationSeconds is > 0 and < 86400)
            request = request with { DurationSeconds = request.ChoiceDurationSeconds };
        if (Key(request) is not { } key)
        {
            if (!allowOverlay || request.DurationSeconds is > 0 || OverlayKey(request) is not { } overlay)
                return null;
            // No clock is available yet. Accept only a unique metadata match, then
            // LyricsService still rechecks the provider's exact entry ID.
            var hits = records.Where(x => x.OverlayTrack == overlay).Take(2).ToArray();
            return hits.Length == 1 ? hits[0] : null;
        }

        if (records.FirstOrDefault(choice => choice.Track == key) is { } exact) return exact;
        if (request.NetEaseSongId is not null || request.DurationSeconds is not double duration) return null;
        // Match the same two-second drift accepted during live playback. Competing
        // saved recordings never resolve by list order.
        var rounded = Math.Round(duration, MidpointRounding.AwayFromZero);
        SongLyricsChoice? match = null;
        for (int i = -2; i <= 2; i++)
        {
            if (i == 0) continue;
            var adjacent = Key(request with { DurationSeconds = rounded + i });
            if (records.FirstOrDefault(choice => choice.Track == adjacent) is not { } hit) continue;
            if (match is not null) return null;
            match = hit;
        }
        return match;
    }

    internal static bool Remember(AppSettings settings, LyricsRequest request, LyricsAlternative? selected)
    {
        if (Key(request) is not { } key) return false;
        var previous = Find(settings, request);
        var next = settings.SongLyricsChoices.Where(x => x.Track != key && x != previous).ToList();
        if (selected is not null)
        {
            var choice = new SongLyricsChoice(key, selected.Provider, selected.Lyrics.TimingKey ?? "")
                { OverlayTrack = OverlayKey(request) };
            if (!choice.Valid) return false;
            Applied.Add(choice, new WeakReference<LyricsResult>(selected.Lyrics));
            next.Insert(0, choice);
        }
        settings.SongLyricsChoices = next;
        return true;
    }
}

internal sealed record LyricsAlternative(string Provider, LyricsResult Lyrics)
{
    internal bool ArtistConfirmed { get; init; }
    internal string? LocalName { get; init; }

    internal bool IsPlaying(LyricsResult? playing)
    {
        if (ReferenceEquals(playing, Lyrics)) return true;
        if (playing?.TimingKey is not { Length: > 0 } key || key != Lyrics.TimingKey) return false;
        if (LocalName is null) return true;
        // Re-reading an edited file retains the calibration key but must allow reapplication.
        var lines = Lyrics.Document.Lines;
        return lines.Count == playing.Document.Lines.Count && lines.Zip(playing.Document.Lines).All(pair =>
        {
            var (a, b) = pair;
            return a.Start == b.Start && a.End == b.End && a.Text == b.Text && a.HasExplicitEnd == b.HasExplicitEnd &&
                   a.IsBackground == b.IsBackground && a.Translation == b.Translation &&
                   a.Romanization == b.Romanization && a.Words.SequenceEqual(b.Words);
        });
    }

    internal static bool CanDisplay(LyricsResult? result) => result is not null &&
        result.Document.Lines.Any(line => !string.IsNullOrWhiteSpace(line.Text));
}
