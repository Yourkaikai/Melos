using System.Globalization;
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
    internal bool SameItem(SpotifyTrackState? other) => other is not null && Uri == other.Uri &&
        DeviceId == other.DeviceId && ConnectionGeneration == other.ConnectionGeneration;
}

internal sealed partial class SpotifyTransport
{
    private const string Library = "https://api.spotify.com/v1/me/library";
    private long _connectionGeneration;
    private (string Source, string Title, string Artist) _trackCacheKey;
    private DateTimeOffset _trackCacheUntil, _favoriteCacheUntil;
    private SpotifyTrackState? _cachedTrack;
    private PlayerReadFailure _cachedTrackFailure;
    private bool _cachedTrackRestricted;
    private string? _favoriteUri;
    private bool? _favorite;

    internal Task<SpotifyTrackState?> ReadTrackAsync(MediaSnapshot snapshot) => WithTrackLockAsync(
        () => ReadTrackLockedAsync(snapshot, fresh: false));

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
                !track.SameItem(await ReadTrackLockedAsync(snapshot, fresh: true).ConfigureAwait(false)) || !stillSelected())
                return null;
            _favoriteCacheUntil = default;
            await WriteLockedAsync(liked ? HttpMethod.Put : HttpMethod.Delete,
                Library + "?uris=" + Uri.EscapeDataString(track.Uri), stillSelected).ConfigureAwait(false);
            if (!stillSelected()) return null;
            var value = await ReadLibraryLockedAsync(track.Uri, fresh: true).ConfigureAwait(false);
            if (!value.HasValue || !stillSelected()) return null;
            // Two consecutive editions can expose identical SMTC labels yet have different library entries.
            var nowPlaying = await ReadTrackLockedAsync(snapshot, fresh: true).ConfigureAwait(false);
            return track.SameItem(nowPlaying) && stillSelected() ? value : null;
        });

    internal Task<SpotifyTrackState?> CycleModeAsync(MediaSnapshot snapshot, SpotifyTrackState track, Func<bool> stillSelected) =>
        WithTrackLockAsync<SpotifyTrackState?>(async () =>
        {
            if (!stillSelected()) return null;
            var current = await ReadTrackLockedAsync(snapshot, fresh: true).ConfigureAwait(false);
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
        var (current, failure, restricted) = await ReadTrackWithStatusLockedAsync(snapshot, fresh: true).ConfigureAwait(false);
        if (current is null)
        {
            if (restricted)
            {
                LogSpotify("seek local device restricted, fallback=smtc");
                return null;
            }
            if (_rateLimitUntil <= DateTimeOffset.UtcNow &&
                failure is PlayerReadFailure.NoActivePlayback or PlayerReadFailure.LocalInactive)
            {
                bool? fallback = LocalFallback;
                LogSpotify($"seek preflight {failure}, fallback={(fallback is null ? "smtc" : "block")}");
                return fallback;
            }
            return false;
        }
        if (restricted)
        {
            LogSpotify("seek local device restricted, fallback=smtc");
            return null;
        }
        if (!current.CanSeek || expectedTrack is not null && !current.SameItem(expectedTrack)) return false;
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
        var state = await ReadTrackLockedAsync(snapshot, fresh: true).ConfigureAwait(false);
        if (state is null || !expected.SameItem(state) || !stillSelected()) return null;
        if (sent && !applied(state))
        {
            // Connect may acknowledge before the device reports its new state. Never retry the write.
            await Task.Delay(280).ConfigureAwait(false);
            if (!stillSelected()) return null;
            state = await ReadTrackLockedAsync(snapshot, fresh: true).ConfigureAwait(false);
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
        if (response.StatusCode != HttpStatusCode.OK)
        {
            LogSpotifyRead($"library/contains status={(int)response.StatusCode}");
            return null;
        }
        if (await response.Content.ReadFromJsonAsync<bool?[]>(Json).ConfigureAwait(false) is [bool saved])
            _favorite = saved;
        return _favorite;
    }

    private static (string, string, string) TrackKey(MediaSnapshot snapshot) =>
        (snapshot.SourceId, snapshot.Title, snapshot.Artist);

    private SpotifyTrackState? LastObservedTrack(MediaSnapshot snapshot) =>
        _trackCacheKey == TrackKey(snapshot) ? _cachedTrack : null;

    private async Task<SpotifyTrackState?> ReadTrackLockedAsync(MediaSnapshot snapshot, bool fresh) =>
        (await ReadTrackWithStatusLockedAsync(snapshot, fresh).ConfigureAwait(false)).Track;

    private async Task<(SpotifyTrackState? Track, PlayerReadFailure Failure, bool Restricted)> ReadTrackWithStatusLockedAsync(
        MediaSnapshot snapshot, bool fresh)
    {
        if (!snapshot.IsConnected || !IsDesktopSource(snapshot.SourceId) || _connection?.DeviceId is not { Length: > 0 } pinned)
            return (null, PlayerReadFailure.None, false);
        var key = TrackKey(snapshot);
        if (!fresh && _trackCacheKey == key && _trackCacheUntil > DateTimeOffset.UtcNow)
            return (_cachedTrack, _cachedTrackFailure, _cachedTrackRestricted);
        _trackCacheKey = key;
        _cachedTrack = null;
        _cachedTrackFailure = PlayerReadFailure.None;
        _cachedTrackRestricted = false;
        _trackCacheUntil = DateTimeOffset.UtcNow.AddSeconds(5);
        if (await AccessTokenAsync(default).ConfigureAwait(false) is not { } token)
            return (null, PlayerReadFailure.None, false);
        var read = await ReadLocalPlayerAsync(token, pinned, _activeLanguage).ConfigureAwait(false);
        if (read.Failure == PlayerReadFailure.Unauthorized && _accessToken is null && _connection?.DeviceId == pinned)
        {
            token = await AccessTokenAsync(default).ConfigureAwait(false);
            if (token is null || _connection?.DeviceId != pinned)
            {
                _cachedTrackFailure = PlayerReadFailure.Unauthorized;
                return (null, PlayerReadFailure.Unauthorized, false);
            }
            read = await ReadLocalPlayerAsync(token, pinned, _activeLanguage).ConfigureAwait(false);
        }
        if (read.Playback is not { } playback)
        {
            _cachedTrackFailure = read.Failure;
            LogSpotifyRead($"read track failed ({read.Failure}: {read.Detail})");
            return (null, read.Failure, false);
        }
        bool restricted = playback.Device?.IsRestricted != false;
        _cachedTrackRestricted = restricted;
        var (_, track, mismatch) = await MatchTrackWithLocaleRetryAsync(token, pinned, snapshot, playback).ConfigureAwait(false);
        if (track is null && mismatch is not null)
            LogSpotifyRead($"read track match rejected: {mismatch} lang={_activeLanguage ?? "default"}");
        return (_cachedTrack = track, PlayerReadFailure.None, restricted);
    }

    private async Task<(Playback Playback, SpotifyTrackState? Track, string? Mismatch)> MatchTrackWithLocaleRetryAsync(
        string token, string pinned, MediaSnapshot snapshot, Playback playback)
    {
        var track = MatchTrack(snapshot, playback, out var mismatch);
        if (track is not null) return (playback, track, null);
        if (!IsLocalizedTextCandidate(snapshot, playback) ||
            TryGetAlternateLanguage(snapshot, playback.Item!, _activeLanguage) is not { } alternate)
            return (playback, null, mismatch);

        var retry = await ReadLocalPlayerAsync(token, pinned, string.IsNullOrEmpty(alternate) ? null : alternate)
            .ConfigureAwait(false);
        if (retry.Playback is not { } retryPlayback)
            return (playback, null, mismatch);
        var retryTrack = MatchTrack(snapshot, retryPlayback, out var retryMismatch);
        if (retryTrack is not null)
        {
            _activeLanguage = string.IsNullOrEmpty(alternate) ? null : alternate;
            LogSpotify($"locale switched to '{_activeLanguage ?? "default"}'");
            return (retryPlayback, retryTrack, null);
        }
        return (playback, null, $"{mismatch}; retry({(string.IsNullOrEmpty(alternate) ? "default" : alternate)}): {retryMismatch}");
    }

    private async Task<T> WithTrackLockAsync<T>(Func<Task<T>> operation, T failure = default!)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { return await operation().ConfigureAwait(false); }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or JsonException
            or UnauthorizedAccessException or InvalidOperationException) { return failure; }
        finally { _gate.Release(); }
    }

    private static bool IsValidTrackUri(string uri) =>
        uri.StartsWith("spotify:track:", StringComparison.Ordinal) &&
        uri.Length == "spotify:track:".Length + 22 &&
        uri["spotify:track:".Length..].All(char.IsAsciiLetterOrDigit);

    private static bool IsLocalizedTextCandidate(MediaSnapshot snapshot, Playback state) =>
        snapshot.IsConnected && IsDesktopSource(snapshot.SourceId) && state.Device?.Id is { Length: > 0 } &&
        state.CurrentlyPlayingType == "track" && state.Item is { Type: "track", Uri: { } uri } item &&
        item.IsLocal != true && IsValidTrackUri(uri) &&
        !(item.DurationMs is > 0 && snapshot.Duration > 0 && Math.Abs(snapshot.Duration - item.DurationMs.Value / 1000d) > 2);

    private static string? TryGetAlternateLanguage(MediaSnapshot snapshot, TrackItem item, string? usedLanguage)
    {
        bool titleDiff = !SameText(item.Name, snapshot.Title);
        bool artistDiff = !MatchArtists(item.Artists, snapshot.Artist);
        bool smtcTitleNonAscii = ContainsNonAscii(snapshot.Title);
        bool apiTitleNonAscii = ContainsNonAscii(item.Name);
        bool smtcArtistNonAscii = ContainsNonAscii(snapshot.Artist);
        bool apiArtistNonAscii = item.Artists?.Any(a => ContainsNonAscii(a?.Name)) == true;

        // If either differing field is already non-ASCII on both sides, it is a different track, not a locale mismatch.
        if (titleDiff && smtcTitleNonAscii && apiTitleNonAscii) return null;
        if (artistDiff && smtcArtistNonAscii && apiArtistNonAscii) return null;

        bool smtcHasLocalized = (titleDiff && smtcTitleNonAscii && !apiTitleNonAscii) ||
            (artistDiff && smtcArtistNonAscii && !apiArtistNonAscii);
        bool apiHasLocalized = (titleDiff && !smtcTitleNonAscii && apiTitleNonAscii) ||
            (artistDiff && !smtcArtistNonAscii && apiArtistNonAscii);

        bool usedEnglishOrNone = string.IsNullOrWhiteSpace(usedLanguage) ||
            usedLanguage.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        if (smtcHasLocalized && usedEnglishOrNone)
        {
            if (ContainsHangul(snapshot.Artist) || ContainsHangul(snapshot.Title)) return "ko";
            if (ContainsKana(snapshot.Artist) || ContainsKana(snapshot.Title)) return "ja";
            var ui = CultureInfo.CurrentUICulture.Name;
            return ui.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? ui : "zh-CN";
        }
        if (apiHasLocalized && !usedEnglishOrNone)
            return "";
        return null;
    }

    private static bool ContainsNonAscii(string? value) =>
        !string.IsNullOrEmpty(value) && value.Any(c => c > 0x7F);

    private static bool ContainsHangul(string? value) =>
        !string.IsNullOrEmpty(value) && value.Any(c => (c >= '\uAC00' && c <= '\uD7AF') || (c >= '\u1100' && c <= '\u11FF'));

    private static bool ContainsKana(string? value) =>
        !string.IsNullOrEmpty(value) && value.Any(c => c >= '\u3040' && c <= '\u30FF');

    private SpotifyTrackState? MatchTrack(MediaSnapshot snapshot, Playback state, out string? mismatchReason)
    {
        mismatchReason = null;
        if (!snapshot.IsConnected || !IsDesktopSource(snapshot.SourceId))
        {
            mismatchReason = "disconnected or non-spotify snapshot";
            return null;
        }
        if (state.Device?.Id is not { Length: > 0 } id)
        {
            mismatchReason = "missing device id";
            return null;
        }
        if (state.CurrentlyPlayingType != "track")
        {
            mismatchReason = $"currently_playing_type={state.CurrentlyPlayingType ?? "null"}";
            return null;
        }
        if (state.Item is not { Type: "track", Uri: { } uri } item)
        {
            mismatchReason = $"item type={state.Item?.Type ?? "null"} hasUri={state.Item?.Uri is not null}";
            return null;
        }
        if (item.IsLocal == true)
        {
            mismatchReason = "local track";
            return null;
        }
        if (!IsValidTrackUri(uri))
        {
            mismatchReason = "invalid track uri";
            return null;
        }
        if (!SameText(item.Name, snapshot.Title))
        {
            mismatchReason = "title mismatch";
            return null;
        }
        if (!MatchArtists(item.Artists, snapshot.Artist))
        {
            mismatchReason = "artist mismatch";
            return null;
        }
        if (item.DurationMs is > 0 && snapshot.Duration > 0 && Math.Abs(snapshot.Duration - item.DurationMs.Value / 1000d) > 2)
        {
            mismatchReason = $"duration mismatch api={item.DurationMs.Value / 1000d:F1}s smtc={snapshot.Duration:F1}s";
            return null;
        }

        var repeat = state.RepeatState switch
        {
            "off" => MediaPlaybackAutoRepeatMode.None, "track" => MediaPlaybackAutoRepeatMode.Track,
            "context" => MediaPlaybackAutoRepeatMode.List, _ => (MediaPlaybackAutoRepeatMode?)null
        };
        var mode = repeat.HasValue && state.ShuffleState.HasValue ? SystemPlaybackModePolicy.From(repeat, state.ShuffleState)
            : MediaRepeatMode.Unavailable;
        var next = NextMode(state, mode);
        bool writable = state.Device.IsRestricted == false;
        return new(uri, id, _connectionGeneration, mode, writable && mode != next,
            writable && item.DurationMs > 0 && !state.Blocks("seeking"),
            writable && state.IsPlaying.HasValue && !state.Blocks(state.IsPlaying.Value ? "pausing" : "resuming"),
            writable && !state.Blocks("skipping_next"), writable && !state.Blocks("skipping_prev"),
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
