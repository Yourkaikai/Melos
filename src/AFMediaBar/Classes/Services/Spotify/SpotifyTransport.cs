using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Classes.Services;

internal sealed partial class SpotifyTransport(HttpClient http, SpotifyConnectionStore store, string computerName,
    string? playerLanguage = null)
{
    private const string Player = "https://api.spotify.com/v1/me/player";
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private static readonly Lazy<SpotifyTransport> Shared = new(() => new(
        new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) },
        new SpotifyConnectionStore(SpotifyConnectionStore.DefaultPath), Environment.MachineName));
    internal static SpotifyTransport Current => Shared.Value;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile SpotifyConnection? _connection = store.Load();
    private string? _accessToken;
    private DateTimeOffset _expiresAt, _rateLimitUntil;
    private string _playerLanguage = playerLanguage ?? CultureInfo.CurrentUICulture.Name;
    private sealed record IdleRead(RecordingKey Track, string Device, long Generation);
    private volatile IdleRead? _verifiedIdle;
    private volatile bool _knownRemote;
    private volatile Playback? _localPlayback;

    // Negative evidence survives an inconclusive read. Missing metadata is not a reason to
    // queue a Windows command behind the Web API. Never fall through after dispatch.
    private volatile Playback? _desktopPolicy;

    internal bool AllowsDesktopCommand(MediaSnapshot snapshot, string action)
    {
        if (_knownRemote || !snapshot.IsConnected || !IsDesktopSource(snapshot.SourceId)) return false;
        var policy = _desktopPolicy;
        if (policy is null || policy.Device?.Id != _connection?.DeviceId) return true;
        if (policy.Device?.IsRestricted == true) return false;
        if (policy.Item is { Name.Length: > 0 } item && !SameText(item.Name, snapshot.Title)) return true;
        // Connect normally disallows resuming while playing (and pausing while paused).
        // That tells us nothing about a newer, opposite Windows state.
        if (action == "resuming" && policy.IsPlaying == true || action == "pausing" && policy.IsPlaying == false)
            return true;
        return !policy.Blocks(action);
    }

    internal bool AllowsModeChange(MediaSnapshot snapshot, MediaRepeatMode mode, MediaRepeatMode next)
    {
        if (SystemPlaybackModePolicy.IsShuffle(mode) != SystemPlaybackModePolicy.IsShuffle(next))
            return AllowsDesktopCommand(snapshot, "toggling_shuffle");
        var from = SystemPlaybackModePolicy.Repeat(mode);
        var to = SystemPlaybackModePolicy.Repeat(next);
        return (from != Windows.Media.MediaPlaybackAutoRepeatMode.Track && to != Windows.Media.MediaPlaybackAutoRepeatMode.Track ||
                AllowsDesktopCommand(snapshot, "toggling_repeat_track")) &&
               (from != Windows.Media.MediaPlaybackAutoRepeatMode.List && to != Windows.Media.MediaPlaybackAutoRepeatMode.List ||
                AllowsDesktopCommand(snapshot, "toggling_repeat_context"));
    }

    internal async Task<bool> DispatchDesktopAsync(MediaSnapshot snapshot, string action,
        Func<bool> current, Func<Task<bool>>? windows, Func<Task<bool>> connect)
    {
        if (!current() || !AllowsDesktopCommand(snapshot, action)) return false;
        if (windows is null) return await connect();
        try { return await windows(); }
        catch (TimeoutException) { return false; }
    }

    internal MediaRepeatMode? LocalModeTarget(MediaSnapshot snapshot, SpotifyTrackState expected, MediaRepeatMode current)
    {
        var local = _localPlayback;
        if (local is null || local.Device?.Id != _connection?.DeviceId ||
            MatchTrack(snapshot, local) is not { CanChangeMode: true } matched || !matched.SameItem(expected))
            return null;
        var next = NextMode(local, current);
        return next == current ? null : next;
    }

    // Only for a unique, selected Windows session that explicitly reports Paused.
    internal bool CanResumeLocally(SpotifyTrackState? track, MediaSnapshot snapshot, out string reason)
    {
        var local = _localPlayback;
        if (_knownRemote) reason = "known-remote";
        else if (_connection?.DeviceId is not { Length: > 0 } pinned) reason = "unbound";
        else if (!snapshot.IsConnected || !IsDesktopSource(snapshot.SourceId)) reason = "source-changed";
        else if (track is not null && (track.DeviceId != pinned || track.ConnectionGeneration != _connectionGeneration))
            reason = "binding-changed";
        else if (local is null && _verifiedIdle is { } idle && idle.Device == pinned &&
            idle.Generation == _connectionGeneration && idle.Track.Matches(snapshot))
        {
            // Connect can drop the active player during a long pause.
            reason = "connect-unavailable";
            return true;
        }
        else if (local is null) reason = "idle-unverified";
        else if (local.Device?.IsRestricted != false) reason = "restricted";
        else if (CanControlLocally("play", track, snapshot))
        {
            reason = "verified-local";
            return true;
        }
        else reason = "track-or-capability-mismatch";
        return false;
    }

    internal bool CanControlLocally(string action, SpotifyTrackState? track, MediaSnapshot snapshot)
    {
        var local = _localPlayback;
        if (_connection?.DeviceId is not { Length: > 0 } pinned ||
            local?.Device is not { IsActive: true, IsRestricted: false } device || device.Id != pinned ||
            track is not null && track.DeviceId != pinned) return false;
        if (action is "play" or "pause" or "seek")
        {
            // Spotify reports "resuming" as blocked while playing (and vice versa).
            // Windows can already have changed state since the last Connect sample.
            var matched = MatchTrack(snapshot, local);
            if (matched is null || track is not null && !matched.SameItem(track)) return false;
            if (action == "seek") return matched.CanSeek && track?.CanSeek != false;
            return matched.CanPlayPause && (action == "play" ? !snapshot.IsPlaying : snapshot.IsPlaying);
        }
        return action switch
        {
            "next" => !local.Blocks("skipping_next") && track?.CanSkipNext != false,
            "previous" => !local.Blocks("skipping_prev") && track?.CanSkipPrevious != false,
            _ => false
        };
    }
    private bool? LocalFallback => _knownRemote ? false : null;
    internal SpotifyConnection? Connection => _connection;
    internal event Action? ConnectionChanged;

    internal static bool IsDesktopSource(string? sourceId) =>
        string.Equals(sourceId, "Spotify.exe", StringComparison.OrdinalIgnoreCase)
        || string.Equals(sourceId, "Spotify", StringComparison.OrdinalIgnoreCase)
        || string.Equals(sourceId, "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", StringComparison.OrdinalIgnoreCase)
        || string.Equals(sourceId, "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!App", StringComparison.OrdinalIgnoreCase)
        || (!string.IsNullOrEmpty(sourceId) && Path.IsPathFullyQualified(sourceId)
            && string.Equals(Path.GetFileName(sourceId), "Spotify.exe", StringComparison.OrdinalIgnoreCase));

    internal static Task<bool?> TrySendAsync(string? sourceId, string action, Func<bool> stillSelected) =>
        IsDesktopSource(sourceId) ? Current.SendAsync(action, stillSelected) : Task.FromResult<bool?>(null);

    internal static Task<bool?> TrySendAsync(MediaSnapshot snapshot, string action, Func<bool> stillSelected,
        SpotifyTrackState? expectedTrack = null) => IsDesktopSource(snapshot.SourceId)
        ? Current.SendAsync(action, stillSelected, snapshot, expectedTrack) : Task.FromResult<bool?>(null);

    internal async Task ConnectAsync(string clientId, CancellationToken cancellation, Func<string, bool>? openBrowser = null)
    {
        if (!SpotifyAuthorization.IsClientId(clientId)) throw new ArgumentException("Invalid client ID");
        var grant = await SpotifyAuthorization.AuthorizeAsync(clientId, cancellation, openBrowser).ConfigureAwait(false);
        await _gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var token = await RequestTokenAsync(new()
            {
                ["grant_type"] = "authorization_code", ["redirect_uri"] = SpotifyAuthorization.RedirectUri,
                ["client_id"] = clientId, ["code"] = grant.Code, ["code_verifier"] = grant.Verifier
            }, cancellation).ConfigureAwait(false);
            if (token?.RefreshToken is not { Length: > 0 } refresh || token.AccessToken is not { Length: > 0 }
                || !SpotifyAuthorization.Scope.Split(' ').All(s => (token.Scope ?? "").Split(' ').Contains(s)))
                throw new InvalidOperationException("Spotify authorization was incomplete");
            cancellation.ThrowIfCancellationRequested();
            var boundDevice = _connection?.ClientId == clientId ? _connection.DeviceId : null;
            SetConnection(new SpotifyConnection(clientId, Protect(refresh), boundDevice, token.Scope));
            Cache(token);
            _rateLimitUntil = default;
        }
        finally { _gate.Release(); }
    }

    internal async Task DisconnectAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { SetConnection(null); }
        finally { _gate.Release(); }
    }

    internal enum BindingResult
    {
        Bound, DeviceMissing, DeviceName, DeviceDuplicate, DeviceInactive, DeviceRestricted,
        DeviceNoId, BindingDenied, BindingLimited, BindingExpired, Error
    }

    // The user triggers this once while listening on this PC. A unique active desktop with the
    // Windows computer name is required. Never bind to whichever Connect device happens to be active.
    internal async Task<BindingResult> BindThisComputerAsync(CancellationToken cancellation)
    {
        await _gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                var token = await AccessTokenAsync(cancellation).ConfigureAwait(false);
                if (token is null)
                    return _rateLimitUntil > DateTimeOffset.UtcNow ? BindingResult.BindingLimited :
                        _connection is null ? BindingResult.BindingExpired : BindingResult.Error;
                using var request = ApiRequest(HttpMethod.Get, Player + "/devices", token);
                using var response = await http.SendAsync(request, cancellation).ConfigureAwait(false);
                Observe(response);
                if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0) continue;
                if (!response.IsSuccessStatusCode)
                    return response.StatusCode switch
                    {
                        HttpStatusCode.Unauthorized => BindingResult.BindingExpired,
                        HttpStatusCode.Forbidden => BindingResult.BindingDenied,
                        HttpStatusCode.TooManyRequests => BindingResult.BindingLimited,
                        _ => BindingResult.Error
                    };

                var list = await response.Content.ReadFromJsonAsync<DeviceList>(Json, cancellation).ConfigureAwait(false);
                var devices = list?.Devices ?? [];
                var matches = devices.Where(IsThisComputer).Take(2).ToArray();
                if (matches.Length > 1) return BindingResult.DeviceDuplicate;
                if (matches.Length == 0)
                    return devices.Any(d => string.Equals(d.Type, "Computer", StringComparison.OrdinalIgnoreCase))
                        ? BindingResult.DeviceName : BindingResult.DeviceMissing;
                var device = matches[0];
                if (device.IsActive != true) return BindingResult.DeviceInactive;
                if (device.IsRestricted != false) return BindingResult.DeviceRestricted;
                if (string.IsNullOrWhiteSpace(device.Id)) return BindingResult.DeviceNoId;
                cancellation.ThrowIfCancellationRequested();
                SetConnection(_connection! with { DeviceId = device.Id });
                _knownRemote = false;
                return BindingResult.Bound;
            }
        }
        finally { _gate.Release(); }
    }

    // null means Windows can safely handle this click. After dispatch, only explicit rejections
    // may fall back. A timeout or server failure could have occurred after a successful skip.
    internal async Task<bool?> SendAsync(string action, Func<bool> stillSelected, MediaSnapshot? snapshot = null,
        SpotifyTrackState? expectedTrack = null)
    {
        if (action is not ("previous" or "next" or "play" or "pause" or "toggle") || _connection?.DeviceId is null)
            return null;
        bool dispatched = false;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!stillSelected()) return false;
            if (_connection?.DeviceId is not { Length: > 0 } pinned) return null;
            expectedTrack ??= snapshot is null ? null : LastObservedTrack(snapshot);
            var read = await ReadPlayerLockedAsync(pinned, snapshot, stillSelected).ConfigureAwait(false);
            if (!stillSelected()) return false;
            if (expectedTrack is not null && (expectedTrack.DeviceId != pinned ||
                expectedTrack.ConnectionGeneration != _connectionGeneration)) return false;
            if (read.State is not { } playback)
            {
                // A paused desktop can drop out of Connect. No item is available to verify a skip.
                if (snapshot is null) return LocalFallback;
                bool resume = action == "play" || action == "toggle" && !snapshot.IsPlaying;
                if (!read.Idle || !snapshot.IsConnected || !resume ||
                    read.Track is not null && expectedTrack is not null && !read.Track.SameItem(expectedTrack))
                    return false;
                return LocalFallback;
            }
            if (snapshot is not null && (read.Track is null || expectedTrack is not null && !read.Track.SameItem(expectedTrack)))
                return false;
            if (action == "toggle")
            {
                if (!playback.IsPlaying.HasValue) return snapshot is null ? LocalFallback : false;
                action = playback.IsPlaying.Value ? "pause" : "play";
            }
            if (playback.Blocks(action switch
                {
                    "next" => "skipping_next", "previous" => "skipping_prev", "play" => "resuming", _ => "pausing"
                })) return false;
            if (playback.Device?.IsRestricted == true) return LocalFallback;
            if (playback.Device?.IsRestricted != false || _accessToken is not { } token) return false;
            using var command = ApiRequest(action is "next" or "previous" ? HttpMethod.Post : HttpMethod.Put,
                $"{Player}/{action}?device_id={Uri.EscapeDataString(pinned)}", token);
            // SocketsHttpHandler can replay a bodyless request on a connection closed before the
            // response. Explicit zero-length content suppresses that retry without sending a payload.
            command.Content = new ByteArrayContent([]);
            if (!stillSelected()) return false;
            dispatched = true;
            _trackCacheUntil = default;
            using var reply = await http.SendAsync(command, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            Observe(reply);
            if (action == "play")
                AppLogService.Current?.Info("Transport", $"Spotify resume connect-write http={(int)reply.StatusCode}");
            if (reply.IsSuccessStatusCode) return true;
            return reply.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized
                or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.TooManyRequests ? null : false;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException
            or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            return dispatched || snapshot is not null ? false : LocalFallback;
        }
        finally { _gate.Release(); }
    }

    private bool IsThisComputer(Device device) => string.Equals(device.Type, "Computer", StringComparison.OrdinalIgnoreCase)
        && string.Equals(device.Name?.Trim(), computerName, StringComparison.OrdinalIgnoreCase);

    private readonly record struct PlayerRead(Playback? State, SpotifyTrackState? Track, bool Idle = false);

    // Caller owns _gate. Only the read can be retried. A translated response must still
    // identify the original recording, on the same bound desktop, before any write.
    private async Task<PlayerRead> ReadPlayerLockedAsync(string pinned, MediaSnapshot? snapshot, Func<bool>? stillSelected = null)
    {
        // A pending or failed read is not evidence of idle playback. Bind any later
        // confirmation to the requested song, even if Windows has moved on meanwhile.
        _verifiedIdle = null;
        IdleRead? ConfirmIdle() => !_knownRemote && snapshot is { IsConnected: true } &&
            !string.IsNullOrWhiteSpace(snapshot.Title)
                ? new(TrackKey(snapshot), pinned, _connectionGeneration) : null;

        bool refreshed = false;
        string? retryUri = null;
        var language = _playerLanguage;
        while (true)
        {
            if (await AccessTokenAsync(default).ConfigureAwait(false) is not { } token ||
                _connection?.DeviceId != pinned || stillSelected?.Invoke() == false) return default;
            using var read = ApiRequest(HttpMethod.Get, Player, token);
            if (language.Length != 0) read.Headers.AcceptLanguage.TryParseAdd(language);
            using var response = await http.SendAsync(read).ConfigureAwait(false);
            Observe(response);
            if (stillSelected?.Invoke() == false) return default;
            if (response.StatusCode == HttpStatusCode.Unauthorized && !refreshed)
            {
                refreshed = true;
                continue;
            }
            _localPlayback = null;
            if (response.StatusCode == HttpStatusCode.NoContent)
            {
                _verifiedIdle = retryUri is null ? ConfirmIdle() : null;
                return new(null, null, Idle: retryUri is null);
            }
            if (response.StatusCode != HttpStatusCode.OK) return default;

            var playback = await response.Content.ReadFromJsonAsync<Playback>(Json).ConfigureAwait(false);
            if (stillSelected?.Invoke() == false || playback?.Device is not { } device) return default;
            // The Windows media session can also control a remote Connect device.
            // An inconclusive response, including 204, must not forget that device.
            if (device.Id != pinned || !IsThisComputer(device))
            {
                if (device.Id is { Length: > 0 } && device.Id != pinned ||
                    device.Name is { Length: > 0 } && !string.Equals(device.Name, computerName, StringComparison.OrdinalIgnoreCase) ||
                    device.Type is { Length: > 0 } && !string.Equals(device.Type, "Computer", StringComparison.OrdinalIgnoreCase))
                    _knownRemote = true;
                return default;
            }
            if (retryUri is not null && playback.Item?.Uri != retryUri) return default;
            _desktopPolicy = playback;
            if (device.IsActive != true)
            {
                if (device.IsActive != false || retryUri is not null || playback.Blocks("resuming")) return default;
                var idleTrack = snapshot is null ? null : MatchTrack(snapshot, playback);
                bool idle = playback.Item is null || idleTrack is not null;
                if (idle && device.IsRestricted == false) _verifiedIdle = ConfirmIdle();
                return new(null, idleTrack, Idle: idle);
            }
            _knownRemote = false;
            _localPlayback = playback;
            if (snapshot is null) return new(playback, null);
            var track = MatchTrack(snapshot, playback);
            if (track is not null)
            {
                _playerLanguage = language;
                return new(playback, track);
            }
            if (retryUri is not null || !IsTrackCandidate(snapshot, playback) ||
                AlternateLanguage(snapshot, playback.Item!, language) is not { } alternate) return default;
            retryUri = playback.Item!.Uri;
            language = alternate;
        }
    }

    private async Task<string?> AccessTokenAsync(CancellationToken cancellation)
    {
        if (_connection is not { } saved || _rateLimitUntil > DateTimeOffset.UtcNow) return null;
        if (_accessToken is not null && _expiresAt > DateTimeOffset.UtcNow) return _accessToken;
        if (WindowsDataProtector.Unprotect(saved.ProtectedRefreshToken) is not { Length: > 0 } refresh)
        {
            SetConnection(null);
            return null;
        }
        var token = await RequestTokenAsync(new()
        {
            ["grant_type"] = "refresh_token", ["client_id"] = saved.ClientId, ["refresh_token"] = refresh
        }, cancellation).ConfigureAwait(false);
        if (token?.AccessToken is not { Length: > 0 }) return null;
        var updated = saved with { Scope = token.Scope ?? saved.Scope };
        if (token.RefreshToken is { Length: > 0 } next && next != refresh)
            updated = updated with { ProtectedRefreshToken = Protect(next) };
        if (updated != saved) SetConnection(updated, renewed: true);
        Cache(token);
        return _accessToken;
    }

    private async Task<Token?> RequestTokenAsync(Dictionary<string, string> fields, CancellationToken cancellation)
    {
        using var body = new FormUrlEncodedContent(fields);
        using var response = await http.PostAsync("https://accounts.spotify.com/api/token", body, cancellation).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
            return await response.Content.ReadFromJsonAsync<Token>(Json, cancellation).ConfigureAwait(false);
        if (fields["grant_type"] == "refresh_token" && response.StatusCode == HttpStatusCode.BadRequest
            && (await response.Content.ReadFromJsonAsync<TokenError>(Json, cancellation).ConfigureAwait(false))?.Error == "invalid_grant")
            SetConnection(null);
        Observe(response);
        return null;
    }

    private void Cache(Token token)
    {
        _accessToken = token.AccessToken;
        _expiresAt = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(token.ExpiresIn - 30, 0, 86400));
    }

    private void SetConnection(SpotifyConnection? value, bool renewed = false)
    {
        store.Save(value);
        if (value?.DeviceId is null) _knownRemote = false;
        bool scopeChanged = value?.HasLibraryScopes != _connection?.HasLibraryScopes;
        _connection = value;
        if (value is null) _accessToken = null;
        if (!renewed || scopeChanged)
        {
            if (!renewed) _playerLanguage = playerLanguage ?? CultureInfo.CurrentUICulture.Name;
            _trackCacheUntil = _favoriteCacheUntil = default;
            _cachedTrack = null;
            _verifiedIdle = null;
            _localPlayback = null;
            _desktopPolicy = null;
            _connectionGeneration++;
            ConnectionChanged?.Invoke();
        }
    }

    private void Observe(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.Unauthorized) _accessToken = null;
        if (response.StatusCode != HttpStatusCode.TooManyRequests) return;
        var retry = response.Headers.RetryAfter;
        _rateLimitUntil = retry?.Date ?? DateTimeOffset.UtcNow.Add(retry?.Delta ?? TimeSpan.FromSeconds(30));
    }

    private static string Protect(string token) =>
        WindowsDataProtector.Protect(token) ?? throw new InvalidOperationException("Windows credential encryption failed");

    private static HttpRequestMessage ApiRequest(HttpMethod method, string url, string token) =>
        new(method, url) { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", token) } };

    private sealed record DeviceList(Device[]? Devices);
    private sealed record Device(string? Id, string? Type, string? Name, bool? IsActive, bool? IsRestricted);
    private sealed record Token(string? AccessToken, string? RefreshToken, int ExpiresIn, string? Scope);
    private sealed record TokenError(string? Error);
}
