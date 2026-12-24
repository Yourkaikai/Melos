using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AFMediaBar.Classes.Models;
using Windows.Media;

namespace AFMediaBar.Classes.Services;

internal sealed record SpotifyTrackState(string Uri, string DeviceId, long ConnectionGeneration, MediaRepeatMode Mode,
    bool CanChangeMode, bool CanSeek, bool CanPlayPause, bool CanSkipNext, bool CanSkipPrevious,
    bool IsPlaying, double? PositionSeconds, double DurationSeconds)
{
    internal DateTimeOffset ObservedAt { get; init; } = DateTimeOffset.UtcNow;
    internal MediaRepeatMode NextMode { get; init; }
    internal bool ContinuesLocalSeek(SpotifyTrackState? previous, TimeSpan elapsed) =>
        elapsed < TimeSpan.FromMilliseconds(750) && SameItem(previous);

    // A later HTTP completion time is not evidence of a newer player position.
    internal MediaSnapshot FillMissingPlayback(MediaSnapshot snapshot, SpotifyTrackState? confirmedSeek)
    {
        var clock = confirmedSeek ?? this;
        bool useConnectTimeline = clock.DurationSeconds > 0 && clock.PositionSeconds.HasValue &&
            (snapshot.Duration <= 0 || confirmedSeek is not null);
        return snapshot with
        {
            RepeatMode = snapshot.CanChangeRepeat ? snapshot.RepeatMode : this.Mode,
            CanChangeRepeat = snapshot.CanChangeRepeat || this.CanChangeMode,
            CanPlayPause = snapshot.CanPlayPause || this.CanPlayPause,
            CanSkipPrevious = snapshot.CanSkipPrevious || this.CanSkipPrevious,
            CanSkipNext = snapshot.CanSkipNext || this.CanSkipNext,
            CanSeek = snapshot.CanSeek || this.CanSeek && (snapshot.Duration > 0 || useConnectTimeline),
            Duration = snapshot.Duration <= 0 && useConnectTimeline ? clock.DurationSeconds : snapshot.Duration,
            Position = useConnectTimeline ? clock.PositionSeconds!.Value : snapshot.Position,
            TimelineUpdatedAt = useConnectTimeline ? clock.ObservedAt : snapshot.TimelineUpdatedAt
        };
    }

    internal bool SameItem(SpotifyTrackState? other) => other is not null && Uri == other.Uri &&
        DeviceId == other.DeviceId && ConnectionGeneration == other.ConnectionGeneration;
}

internal sealed partial class SpotifyTransport
{
    private const string Library = "https://api.spotify.com/v1/me/library";
    private long _connectionGeneration;
    private RecordingKey _trackCacheKey;
    private DateTimeOffset _trackCacheUntil, _favoriteCacheUntil;
    private SpotifyTrackState? _cachedTrack;
    private string? _favoriteUri;
    private bool? _favorite;

    internal Task<SpotifyTrackState?> ReadTrackAsync(MediaSnapshot snapshot, Func<bool>? current = null) =>
        WithTrackLockAsync(() => ReadTrackLockedAsync(snapshot, fresh: false, current));

    internal Task<bool?> ReadFavoriteAsync(MediaSnapshot snapshot, SpotifyTrackState track) =>
        WithTrackLockAsync<bool?>(async () =>
        {
            if (_connection?.HasLibraryScopes != true ||
                !track.SameItem(await ReadTrackLockedAsync(snapshot, fresh: false).ConfigureAwait(false))) return null;
            return await ReadLibraryLockedAsync(track.Uri, fresh: false).ConfigureAwait(false);
        });

    internal Task<bool?> SetFavoriteAsync(MediaSnapshot snapshot, SpotifyTrackState track, bool liked, Func<bool> stillSelected) =>
        WithTrackLockAsync<bool?>(async () =>
        {
            if (_connection?.HasLibraryScopes != true || !stillSelected() ||
                !track.SameItem(await ReadTrackLockedAsync(snapshot, fresh: true, stillSelected).ConfigureAwait(false)) || !stillSelected())
                return null;
            _favoriteCacheUntil = default;
            await WriteLockedAsync(liked ? HttpMethod.Put : HttpMethod.Delete,
                Library + "?uris=" + Uri.EscapeDataString(track.Uri), stillSelected).ConfigureAwait(false);
            if (!stillSelected()) return null;
            var value = await ReadLibraryLockedAsync(track.Uri, fresh: true).ConfigureAwait(false);
            if (!value.HasValue || !stillSelected()) return null;
            // Two consecutive editions can expose identical SMTC labels yet have different library entries.
            var nowPlaying = await ReadTrackLockedAsync(snapshot, fresh: true, stillSelected).ConfigureAwait(false);
            return track.SameItem(nowPlaying) && stillSelected() ? value : null;
        });

    internal Task<SpotifyTrackState?> CycleModeAsync(MediaSnapshot snapshot, SpotifyTrackState track, Func<bool> stillSelected) =>
        WithTrackLockAsync<SpotifyTrackState?>(async () =>
        {
            if (!stillSelected()) return null;
            var current = await ReadTrackLockedAsync(snapshot, fresh: true, stillSelected).ConfigureAwait(false);
            if (current is null || !track.SameItem(current) || !stillSelected()) return null;
            if (!current.CanChangeMode) return current;
            var next = current.NextMode;
            string command = SystemPlaybackModePolicy.IsShuffle(next) != SystemPlaybackModePolicy.IsShuffle(current.Mode)
                ? "shuffle?state=" + (SystemPlaybackModePolicy.IsShuffle(next) ? "true" : "false")
                : "repeat?state=" + (SystemPlaybackModePolicy.Repeat(next) switch
                {
                    MediaPlaybackAutoRepeatMode.List => "context", MediaPlaybackAutoRepeatMode.Track => "track", _ => "off"
                });
            bool sent = await WriteLockedAsync(HttpMethod.Put, PlayerCommand(command, track), stillSelected).ConfigureAwait(false);
            return await ConfirmTrackAsync(snapshot, track, stillSelected, sent, seen => seen.Mode == next).ConfigureAwait(false);
        });

    internal Task<bool?> SeekAsync(MediaSnapshot snapshot, double seconds, Func<bool> stillSelected,
        SpotifyTrackState? expectedTrack = null, Action<SpotifyTrackState>? confirmed = null) => WithTrackLockAsync<bool?>(async () =>
    {
        if (!IsDesktopSource(snapshot.SourceId) || _connection?.DeviceId is null) return null;
        if (!stillSelected() || !double.IsFinite(seconds)) return false;
        expectedTrack ??= LastObservedTrack(snapshot);
        var current = await ReadTrackLockedAsync(snapshot, fresh: true, stillSelected).ConfigureAwait(false);
        if (current is not { CanSeek: true } || expectedTrack is not null && !current.SameItem(expectedTrack)) return false;
        long milliseconds = (long)Math.Clamp(seconds * 1000, 0, Math.Round(current.DurationSeconds * 1000) - 1);
        bool sent = await WriteLockedAsync(HttpMethod.Put, PlayerCommand($"seek?position_ms={milliseconds}", current),
            stillSelected).ConfigureAwait(false);
        bool AtTarget(SpotifyTrackState seen) => seen.PositionSeconds is { } position &&
            Math.Abs(position - milliseconds / 1000d) <= 2;
        var result = await ConfirmTrackAsync(snapshot, current, stillSelected, sent, AtTarget).ConfigureAwait(false);
        if (!sent || result is null || !AtTarget(result)) return false;
        confirmed?.Invoke(result);
        return true;
    }, failure: false);

    private static string PlayerCommand(string command, SpotifyTrackState track) =>
        $"{Player}/{command}&device_id={Uri.EscapeDataString(track.DeviceId)}";

    private async Task<SpotifyTrackState?> ConfirmTrackAsync(MediaSnapshot snapshot, SpotifyTrackState expected,
        Func<bool> stillSelected, bool sent, Func<SpotifyTrackState, bool> applied)
    {
        if (!stillSelected()) return null;
        var state = await ReadTrackLockedAsync(snapshot, fresh: true, stillSelected).ConfigureAwait(false);
        if (state is null || !expected.SameItem(state) || !stillSelected()) return null;
        if (sent && !applied(state))
        {
            // Connect may acknowledge before the device reports its new state. Never retry the write.
            await Task.Delay(280).ConfigureAwait(false);
            if (!stillSelected()) return null;
            state = await ReadTrackLockedAsync(snapshot, fresh: true, stillSelected).ConfigureAwait(false);
        }
        return expected.SameItem(state) && stillSelected() ? state : null;
    }

    private async Task<bool> WriteLockedAsync(HttpMethod method, string url, Func<bool> stillSelected)
    {
        if (await AccessTokenAsync(default).ConfigureAwait(false) is not { } token || !stillSelected()) return false;
        using var request = ApiRequest(method, url, token);
        request.Content = new ByteArrayContent([]);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            Observe(response);
            return response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException) { return false; }
    }

    private async Task<bool?> ReadLibraryLockedAsync(string uri, bool fresh)
    {
        if (!fresh && _favoriteUri == uri && _favoriteCacheUntil > DateTimeOffset.UtcNow) return _favorite;
        _favoriteUri = uri;
        _favorite = null;
        _favoriteCacheUntil = DateTimeOffset.UtcNow.AddSeconds(10);
        if (await AccessTokenAsync(default).ConfigureAwait(false) is not { } token || _connection?.HasLibraryScopes != true)
            return null;
        using var request = ApiRequest(HttpMethod.Get, Library + "/contains?uris=" + Uri.EscapeDataString(uri), token);
        using var response = await http.SendAsync(request).ConfigureAwait(false);
        Observe(response);
        if (response.StatusCode != HttpStatusCode.OK) return null;
        if (await response.Content.ReadFromJsonAsync<bool?[]>(Json).ConfigureAwait(false) is [bool saved])
            _favorite = saved;
        return _favorite;
    }

    private readonly record struct RecordingKey(string Source, string Title, string Artist, double Duration)
    {
        internal bool Matches(MediaSnapshot snapshot)
        {
            if (Source != snapshot.SourceId || Title != snapshot.Title || Artist != snapshot.Artist) return false;
            // Either desktop observation can be the shorter clock (BUG-704).
            return Duration <= 0 || snapshot.Duration <= 0 ||
                CompatibleClockDifference(Math.Abs(Duration - snapshot.Duration));
        }
    }

    private static RecordingKey TrackKey(MediaSnapshot snapshot) =>
        new(snapshot.SourceId, snapshot.Title, snapshot.Artist, snapshot.Duration);

    private SpotifyTrackState? LastObservedTrack(MediaSnapshot snapshot) =>
        _trackCacheKey.Matches(snapshot) ? _cachedTrack : null;

    private async Task<SpotifyTrackState?> ReadTrackLockedAsync(MediaSnapshot snapshot, bool fresh, Func<bool>? current = null)
    {
        if (!snapshot.IsConnected || !IsDesktopSource(snapshot.SourceId) || _connection?.DeviceId is not { Length: > 0 } pinned)
            return null;
        if (current?.Invoke() == false) return null;
        if (!fresh && _trackCacheKey.Matches(snapshot) && _trackCacheUntil > DateTimeOffset.UtcNow) return _cachedTrack;
        _trackCacheKey = TrackKey(snapshot);
        _cachedTrack = null;
        _trackCacheUntil = DateTimeOffset.UtcNow.AddSeconds(5);
        var read = await ReadPlayerLockedAsync(pinned, snapshot, current).ConfigureAwait(false);
        if (current?.Invoke() == false)
        {
            _trackCacheUntil = default;
            return null;
        }
        return _cachedTrack = read.Idle ? null : read.Track;
    }

    private async Task<T> WithTrackLockAsync<T>(Func<Task<T>> operation, T failure = default!)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { return await operation().ConfigureAwait(false); }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or JsonException
            or UnauthorizedAccessException or InvalidOperationException) { return failure; }
        finally { _gate.Release(); }
    }

    // BUG-704: during playback the desktop SMTC clock can exclude exactly
    // three seconds included in Spotify's duration_ms. Pausing restores the full length.
    private static bool CompatibleClockDifference(double difference) =>
        Math.Abs(difference) <= 2 || Math.Abs(difference - 3) <= 0.05;

    private static bool DurationMatches(double desktop, int apiMilliseconds) =>
        CompatibleClockDifference(apiMilliseconds / 1000d - desktop);

    private static bool IsTrackCandidate(MediaSnapshot snapshot, Playback state) =>
        snapshot.IsConnected && IsDesktopSource(snapshot.SourceId) && state.Device?.Id is { Length: > 0 } &&
        state.CurrentlyPlayingType == "track" && state.Item is { Type: "track", Uri: { } uri } item &&
        item.IsLocal != true && uri.StartsWith("spotify:track:", StringComparison.Ordinal) &&
        uri.Length == "spotify:track:".Length + 22 && uri["spotify:track:".Length..].All(char.IsAsciiLetterOrDigit) &&
        (item.DurationMs is not > 0 || snapshot.Duration <= 0 || DurationMatches(snapshot.Duration, item.DurationMs.Value));

    // A script difference justifies one alternate read, never a weaker artist match.
    private static string? AlternateLanguage(MediaSnapshot snapshot, TrackItem item, string language)
    {
        static bool HasHan(string? text) => text?.Any(c => c is >= '\u3400' and <= '\u9fff') == true;
        if (string.IsNullOrWhiteSpace(item.Name) || string.IsNullOrWhiteSpace(snapshot.Title) ||
            string.IsNullOrWhiteSpace(snapshot.Artist) || item.Artists is not { Length: > 0 } artists ||
            artists.Any(a => string.IsNullOrWhiteSpace(a?.Name))) return null;
        bool title = !SameText(item.Name, snapshot.Title);
        bool artist = !MatchArtists(artists, snapshot.Artist);
        if (title && HasHan(snapshot.Title) || artist && HasHan(snapshot.Artist))
            return language.Equals("zh-CN", StringComparison.OrdinalIgnoreCase) ? null : "zh-CN";
        if (title && HasHan(item.Name) || artist && artists.Any(a => HasHan(a.Name)))
            return language.Length == 0 ? null : string.Empty;
        return null;
    }

    private SpotifyTrackState? MatchTrack(MediaSnapshot snapshot, Playback state)
    {
        if (!IsTrackCandidate(snapshot, state) || state.Item is not { Uri: { } uri } item ||
            state.Device?.Id is not { } id || !SameText(item.Name, snapshot.Title) ||
            !MatchArtists(item.Artists, snapshot.Artist)) return null;

        var repeat = state.RepeatState switch
        {
            "off" => MediaPlaybackAutoRepeatMode.None, "track" => MediaPlaybackAutoRepeatMode.Track,
            "context" => MediaPlaybackAutoRepeatMode.List, _ => (MediaPlaybackAutoRepeatMode?)null
        };
        var mode = repeat.HasValue && state.ShuffleState.HasValue ? SystemPlaybackModePolicy.From(repeat, state.ShuffleState)
            : MediaRepeatMode.Unavailable;
        var next = NextMode(state, mode);
        bool writable = state.Device.IsRestricted == false;
        bool system = state.Device.IsRestricted == true;
        return new(uri, id, _connectionGeneration, mode, writable && mode != next,
            writable && item.DurationMs > 0 && !state.Blocks("seeking"),
            (writable || system && snapshot.CanPlayPause) && state.IsPlaying.HasValue &&
                !state.Blocks(state.IsPlaying.Value ? "pausing" : "resuming"),
            (writable || system && snapshot.CanSkipNext) && !state.Blocks("skipping_next"),
            (writable || system && snapshot.CanSkipPrevious) && !state.Blocks("skipping_prev"),
            state.IsPlaying == true, state.ProgressMs / 1000d, (item.DurationMs ?? 0) / 1000d) { NextMode = next };
    }

    private static MediaRepeatMode NextMode(Playback state, MediaRepeatMode current)
    {
        if (current == MediaRepeatMode.Unavailable) return current;
        var repeat = SystemPlaybackModePolicy.Repeat(current);
        var shuffle = SystemPlaybackModePolicy.IsShuffle(current);
        var next = current;
        // Skip transitions the device prohibits. Change one switch per click, including when one is fixed.
        while ((next = SystemPlaybackModePolicy.Next(next, true, true)) != current)
        {
            var nextRepeat = SystemPlaybackModePolicy.Repeat(next);
            if (shuffle != SystemPlaybackModePolicy.IsShuffle(next))
            {
                if (repeat == nextRepeat && !state.Blocks("toggling_shuffle")) return next;
                continue;
            }
            if ((repeat == MediaPlaybackAutoRepeatMode.Track || nextRepeat == MediaPlaybackAutoRepeatMode.Track) &&
                state.Blocks("toggling_repeat_track")) continue;
            if ((repeat == MediaPlaybackAutoRepeatMode.List || nextRepeat == MediaPlaybackAutoRepeatMode.List) &&
                state.Blocks("toggling_repeat_context")) continue;
            return next;
        }
        return current;
    }

    private static bool SameText(string? first, string? second) => !string.IsNullOrWhiteSpace(first) &&
        !string.IsNullOrWhiteSpace(second) && string.Equals(first.Trim().Normalize(NormalizationForm.FormKC),
            second.Trim().Normalize(NormalizationForm.FormKC), StringComparison.OrdinalIgnoreCase);

    private static bool MatchArtists(Artist[]? artists, string label)
    {
        if (artists is not { Length: > 0 } || artists.Any(a => string.IsNullOrWhiteSpace(a?.Name))) return false;
        if (SameText(artists[0].Name, label)) return true;
        var names = artists.Select(a => a.Name!.Trim());
        return new[] { ", ", " & ", "; ", " / ", "/", "、", "，" }.Any(s => SameText(string.Join(s, names), label));
    }

    private sealed record Playback(Device? Device, bool? IsPlaying, string? CurrentlyPlayingType, TrackItem? Item,
        string? RepeatState, bool? ShuffleState, int? ProgressMs, JsonElement Actions)
    {
        internal bool Blocks(string action)
        {
            if (Actions.ValueKind != JsonValueKind.Object) return false;
            var disallows = Actions.TryGetProperty("disallows", out var nested) ? nested : Actions;
            return disallows.ValueKind == JsonValueKind.Object && disallows.TryGetProperty(action, out var flag) &&
                flag.ValueKind == JsonValueKind.True;
        }
    }
    private sealed record TrackItem(string? Type, string? Uri, string? Name, Artist[]? Artists, int? DurationMs, bool? IsLocal);
    private sealed record Artist(string? Name);
}
