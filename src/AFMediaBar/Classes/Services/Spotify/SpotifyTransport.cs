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
        new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(5), MaxResponseContentBufferSize = 4 * 1024 * 1024 },
        new SpotifyConnectionStore(SpotifyConnectionStore.DefaultPath), Environment.MachineName));
    internal static SpotifyTransport Current => Shared.Value;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile SpotifyConnection? _connection = store.Load();
    private string? _accessToken;
    private long _expiresAt, _rateLimitUntil;
    private bool _pendingSave;
    private string? _pendingRefresh;
    private RecordingKey? _languageTrack;
    private sealed record LocalPlayback(RecordingKey Recording, SpotifyTrackState Track, long Until);
    private sealed record IdlePlayback(RecordingKey Recording, string Device, long Generation, long Until, string? Uri);
    private volatile LocalPlayback? _localPlayback;
    private volatile IdlePlayback? _idlePlayback;
    private volatile Playback? _desktopPolicy;
    internal long ConnectionGeneration => Interlocked.Read(ref _connectionGeneration);
    private volatile bool _knownRemote;
    private string _playerLanguage = playerLanguage ?? CultureInfo.CurrentUICulture.Name;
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
        SpotifyTrackState? expectedTrack = null, bool preferWindows = false, Func<Task<bool>>? audibleHere = null) => IsDesktopSource(snapshot.SourceId)
        ? Current.SendAsync(action, stillSelected, snapshot, expectedTrack, preferWindows, audibleHere) : Task.FromResult<bool?>(null);

    // One dispatch only. A null result hands the command to the selected Windows
    // session. Never replay a Windows command through Connect on timeout.
    internal bool HasLocalPlayback(MediaSnapshot snapshot, string action, SpotifyTrackState? expected)
    {
        if (_knownRemote || !snapshot.IsConnected || !IsDesktopSource(snapshot.SourceId)) return false;
        if (!snapshot.IsPlaying && action is "play" or "toggle" && _idlePlayback is { } idle &&
            idle.Until > Environment.TickCount64 && idle.Device == _connection?.DeviceId &&
            idle.Generation == ConnectionGeneration && idle.Recording.Matches(snapshot))
            return expected is null || expected.DeviceId == idle.Device &&
                expected.ConnectionGeneration == idle.Generation && expected.Uri == idle.Uri;
        var local = _localPlayback;
        if (local is null || !local.Recording.Matches(snapshot) ||
            local.Until <= Environment.TickCount64 || local.Track.DeviceId != _connection?.DeviceId ||
            local.Track.ConnectionGeneration != ConnectionGeneration ||
            expected is not null && !local.Track.SameItem(expected)) return false;
        return action switch
        {
            "seek" => local.Track.CanSeek,
            "mode" => local.Track.CanChangeMode,
            "next" => local.Track.CanSkipNext,
            "previous" => local.Track.CanSkipPrevious,
            "play" or "pause" or "toggle" => local.Track.CanPlayPause &&
                local.Track.IsPlaying == snapshot.IsPlaying &&
                (action == "toggle" || action == (snapshot.IsPlaying ? "pause" : "play")),
            _ => false
        };
    }

    // Called only for an enabled button in the unique selected Windows session.
    // Verified audio from the local Spotify process also covers files without a
    // web track URI. A known remote or restricted device always wins.
    internal bool CanSendDirectly(MediaSnapshot snapshot, string action, SpotifyTrackState? expected, bool audible)
    {
        if (HasLocalPlayback(snapshot, action, expected)) return true;
        if (!audible || !snapshot.IsConnected || !snapshot.IsPlaying || !IsDesktopSource(snapshot.SourceId) ||
            _knownRemote || _connection?.DeviceId is not { Length: > 0 } device ||
            expected is not null && (expected.ConnectionGeneration != ConnectionGeneration || expected.DeviceId != device))
            return false;
        string? permission = action switch
        {
            "next" => "skipping_next", "previous" => "skipping_prev",
            "pause" or "toggle" => "pausing", "seek" => "seeking", _ => null
        };
        if (permission is null) return false;
        var playback = _desktopPolicy;
        if (playback is null) return !_knownRemote;
        if (playback.Device is not { IsRestricted: false, IsActive: true } local || local.Id != device ||
            playback.Blocks(permission) || expected is not null && expected.Uri != playback.Item?.Uri) return false;
        return !_knownRemote && (MatchTrack(snapshot, playback) is not null || MatchesWindowsItem(snapshot, playback));
    }

    internal MediaRepeatMode? DesktopModeTarget(MediaSnapshot snapshot, SpotifyTrackState? expected,
        MediaRepeatMode current, bool repeat, bool shuffle, bool audible)
    {
        if (!repeat && !shuffle || current == MediaRepeatMode.Unavailable ||
            _connection?.DeviceId is not { Length: > 0 } device) return null;
        if (!HasLocalPlayback(snapshot, "mode", expected) &&
            (!audible || !snapshot.IsPlaying || !snapshot.IsConnected || !IsDesktopSource(snapshot.SourceId) ||
             _knownRemote || expected is not null &&
             (expected.ConnectionGeneration != ConnectionGeneration || expected.DeviceId != device)))
            return null;
        var policy = _desktopPolicy;
        if (_knownRemote || device != _connection?.DeviceId) return null;
        if (policy is null) return SystemPlaybackModePolicy.Next(current, repeat, shuffle);
        if (policy.Device is not { IsRestricted: false, IsActive: true } local ||
            local.Id != device || expected is not null && expected.Uri != policy.Item?.Uri ||
            MatchTrack(snapshot, policy) is null && !MatchesWindowsItem(snapshot, policy)) return null;
        var target = NextMode(policy, current);
        if (target == current) return null;
        bool togglesShuffle = SystemPlaybackModePolicy.IsShuffle(current) != SystemPlaybackModePolicy.IsShuffle(target);
        return (togglesShuffle ? shuffle : repeat) ? target : null;
    }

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
            string? boundDevice = null; // An OAuth client ID does not identify the signed-in account.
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

    // The user triggers this once while listening on this PC. A unique active desktop with the
    // Windows computer name is required. Never bind to whichever Connect device happens to be active.
    internal async Task<bool> BindThisComputerAsync(CancellationToken cancellation)
    {
        await _gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            using var response = await ReadAuthorizedAsync(Player + "/devices", false, cancellation).ConfigureAwait(false);
            if (response is null) throw new InvalidOperationException("Spotify authorization unavailable");
            response.EnsureSuccessStatusCode();
            var devices = await response.Content.ReadFromJsonAsync<DeviceList>(Json, cancellation).ConfigureAwait(false);
            var matches = devices?.Devices?.Where(IsThisComputer).Take(2).ToArray();
            if (matches is not [{ Id: { Length: > 0 } id, IsActive: true, IsRestricted: false }]) return false;
            cancellation.ThrowIfCancellationRequested();
            SetConnection(_connection! with { DeviceId = id });
            _knownRemote = false;
            return true;
        }
        finally { _gate.Release(); }
    }

    // null means Windows can safely handle this click. After dispatch, only explicit rejections
    // may fall back. A timeout or server failure could have occurred after a successful skip.
    internal async Task<bool?> SendAsync(string action, Func<bool> stillSelected, MediaSnapshot? snapshot = null,
        SpotifyTrackState? expectedTrack = null, bool preferWindows = false, Func<Task<bool>>? audibleHere = null)
    {
        if (action is not ("previous" or "next" or "play" or "pause" or "toggle") || _connection?.DeviceId is null)
            return null;
        if (preferWindows && snapshot is not null && HasLocalPlayback(snapshot, action, expectedTrack))
            return stillSelected() ? null : false;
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
                if (read.WindowsItem is { } local)
                {
                    if (!preferWindows || expectedTrack is not null ||
                        local.Blocks(action switch
                        {
                            "next" => "skipping_next", "previous" => "skipping_prev",
                            "play" => "resuming", "pause" => "pausing",
                            _ => local.IsPlaying == true ? "pausing" : "resuming"
                        })) return false;
                    return LocalFallback;
                }
                // A paused desktop can drop out of Connect. No item is available to verify a skip.
                if (snapshot is null) return LocalFallback;
                // A 204 can outlast local playback recovery. Only an audible local
                // Spotify process can back an enabled control on the selected desktop.
                if ((read.NoDevice || read.Unavailable) && !_knownRemote && preferWindows && audibleHere is not null &&
                    snapshot.IsConnected && snapshot.IsPlaying && action is ("next" or "previous" or "pause" or "toggle") &&
                    await audibleHere().ConfigureAwait(false) && stillSelected())
                    return LocalFallback;
                bool resume = action == "play" || action == "toggle" && !snapshot.IsPlaying;
                bool pausedDesktop = read.Unavailable && preferWindows && !snapshot.IsPlaying &&
                    IsDesktopSource(snapshot.SourceId);
                if (!(read.Idle || pausedDesktop) || !snapshot.IsConnected || !resume ||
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
            if (preferWindows && snapshot is not null && HasLocalPlayback(snapshot, action, expectedTrack))
                return LocalFallback;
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
            if (reply.IsSuccessStatusCode) return true;
            return reply.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized
                or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.TooManyRequests ? null : false;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException
            or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (e is not OperationCanceledException) ServiceFailureLog.Report("Spotify", e);
            return dispatched || snapshot is not null ? false : LocalFallback;
        }
        finally { _gate.Release(); }
    }

    private bool IsThisComputer(Device device) => string.Equals(device.Type, "Computer", StringComparison.OrdinalIgnoreCase)
        && string.Equals(device.Name, computerName, StringComparison.OrdinalIgnoreCase);

    private readonly record struct PlayerRead(Playback? State, SpotifyTrackState? Track, bool Idle = false,
        bool NoDevice = false, bool Unavailable = false, Playback? WindowsItem = null);

    // Only a matching item on the active bound computer may use Windows instead
    // of Connect. Never turn an ad, stale display or ordinary track mismatch into
    // an implicit handoff. These items do not become library or repeat targets.
    private static bool MatchesWindowsItem(MediaSnapshot snapshot, Playback state)
    {
        if (!snapshot.IsConnected || !IsDesktopSource(snapshot.SourceId) ||
            state.Device?.IsRestricted is null || state.IsPlaying != snapshot.IsPlaying ||
            state.Item is not { Name: { Length: > 0 } name, Uri: { } uri } item ||
            !SameText(name, snapshot.Title) ||
            item.DurationMs is > 0 && snapshot.Duration > 0 && Math.Abs(item.DurationMs.Value / 1000d - snapshot.Duration) > 2)
            return false;
        if (state.CurrentlyPlayingType == "episode" && item.Type == "episode")
            return uri.StartsWith("spotify:episode:", StringComparison.Ordinal);
        return state.CurrentlyPlayingType == "track" && item is { Type: "track", IsLocal: true } &&
            uri.StartsWith("spotify:local:", StringComparison.Ordinal) &&
            (item.Artists is not { Length: > 0 } || string.IsNullOrWhiteSpace(snapshot.Artist) ||
             MatchArtists(item.Artists, snapshot.Artist));
    }

    // Caller owns _gate. Only the read can be retried. A translated response must still
    // identify the original recording, on the same bound desktop, before any write.
    private async Task<PlayerRead> ReadPlayerLockedAsync(string pinned, MediaSnapshot? snapshot, Func<bool>? stillSelected = null)
    {
        bool refreshed = false;
        string? retryUri = null;
        var language = snapshot is not null && _languageTrack?.Matches(snapshot) == true
            ? _playerLanguage : playerLanguage ?? CultureInfo.CurrentUICulture.Name;
        while (true)
        {
            HttpResponseMessage status;
            try
            {
                if (await AccessTokenAsync(default).ConfigureAwait(false) is not { } token ||
                    _connection?.DeviceId != pinned || stillSelected?.Invoke() == false)
                    return new(null, null, Unavailable: retryUri is null && _connection?.DeviceId == pinned);
                using var read = ApiRequest(HttpMethod.Get, Player + "?additional_types=episode", token);
                if (language.Length != 0) read.Headers.AcceptLanguage.TryParseAdd(language);
                status = await http.SendAsync(read).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
            {
                if (ex is not OperationCanceledException) ServiceFailureLog.Report("Spotify", ex);
                return new(null, null, Unavailable: retryUri is null);
            }
            using var response = status;
            Observe(response);
            if (stillSelected?.Invoke() == false) return default;
            if (response.StatusCode == HttpStatusCode.Unauthorized && !refreshed)
            {
                refreshed = true;
                continue;
            }
            if (response.StatusCode == HttpStatusCode.NoContent)
            {
                _desktopPolicy = null;
                _localPlayback = null;
                _trackCacheUntil = default;
                // A 204 can unblock play for the one paused desktop recording.
                // It is never a negative lookup cache or permission to skip.
                _idlePlayback = !_knownRemote && retryUri is null &&
                    snapshot is { IsConnected: true, IsPlaying: false } && IsDesktopSource(snapshot.SourceId) &&
                    !string.IsNullOrWhiteSpace(snapshot.Title)
                    ? new(TrackKey(snapshot), pinned, ConnectionGeneration, Environment.TickCount64 + 5000,
                        LastObservedTrack(snapshot)?.Uri)
                    : null;
                return new(null, null, Idle: retryUri is null, NoDevice: retryUri is null);
            }
            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
                return new(null, null, Unavailable: retryUri is null);
            if (response.StatusCode != HttpStatusCode.OK) return default;

            _idlePlayback = null;
            var playback = await response.Content.ReadFromJsonAsync<Playback>(Json).ConfigureAwait(false);
            if (playback?.Device is not { } device) return default;
            // Only an authoritative read invalidates existing proofs. A transient
            // failure never extends, or prematurely erases, the five-second lease.
            _localPlayback = null;
            _trackCacheUntil = default;
            // The Windows media session can also control a remote Connect device.
            // An inconclusive response, including 204, must not forget that device.
            _desktopPolicy = playback;
            if (device.Id != pinned || !IsThisComputer(device))
            {
                if (device.Id is { Length: > 0 } && device.Id != pinned ||
                    device.Name is { Length: > 0 } && !string.Equals(device.Name, computerName, StringComparison.OrdinalIgnoreCase) ||
                    device.Type is { Length: > 0 } && !string.Equals(device.Type, "Computer", StringComparison.OrdinalIgnoreCase))
                    _knownRemote = true;
                return default;
            }
            if (retryUri is not null && playback.Item?.Uri != retryUri) return default;
            if (device.IsActive != true)
            {
                if (device.IsActive != false || retryUri is not null || playback.Blocks("resuming")) return default;
                var idleTrack = snapshot is null ? null : MatchTrack(snapshot, playback);
                return new(null, idleTrack, Idle: playback.Item is null || idleTrack is not null);
            }
            _knownRemote = false;
            if (snapshot is null) return new(playback, null);
            if (retryUri is null && MatchesWindowsItem(snapshot, playback))
            {
                _cachedTrack = null;
                return new(null, null, WindowsItem: playback);
            }
            var track = MatchTrack(snapshot, playback);
            if (track is not null)
            {
                var key = TrackKey(snapshot);
                if (key.Duration <= 0 && track.DurationSeconds > 0) key = key with { Duration = track.DurationSeconds };
                if (device.IsRestricted == false) _localPlayback = new(key, track, Environment.TickCount64 + 5000);
                _languageTrack = key;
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
        if (_connection is not { } saved || _rateLimitUntil > Environment.TickCount64) return null;
        if (_pendingRefresh is { } pending && WindowsDataProtector.Protect(pending) is { } encrypted)
        {
            _pendingRefresh = null;
            saved = saved with { ProtectedRefreshToken = encrypted };
            SetConnection(saved, renewed: true);
        }
        else if (_pendingSave) SaveRenewal(saved);
        if (_accessToken is not null && _expiresAt > Environment.TickCount64) return _accessToken;
        if ((_pendingRefresh ?? WindowsDataProtector.Unprotect(saved.ProtectedRefreshToken)) is not { Length: > 0 } refresh)
        {
            // A transient DPAPI failure does not revoke the grant. Only invalid_grant or explicit disconnect can remove it.
            return null;
        }
        var token = await RequestTokenAsync(new()
        {
            ["grant_type"] = "refresh_token", ["client_id"] = saved.ClientId, ["refresh_token"] = refresh
        }, cancellation).ConfigureAwait(false);
        if (token?.AccessToken is not { Length: > 0 }) return null;
        var updated = saved with { Scope = token.Scope ?? saved.Scope };
        if (token.RefreshToken is { Length: > 0 } next && next != refresh)
        {
            // Never persist a plaintext token or refresh again with the superseded grant.
            if (WindowsDataProtector.Protect(next) is { } cipher)
            {
                _pendingRefresh = null;
                updated = updated with { ProtectedRefreshToken = cipher };
            }
            else _pendingRefresh = next;
        }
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
        if (fields["grant_type"] == "refresh_token" && response.StatusCode == HttpStatusCode.BadRequest)
        {
            try
            {
                if ((await response.Content.ReadFromJsonAsync<TokenError>(Json, cancellation).ConfigureAwait(false))?.Error == "invalid_grant")
                    SetConnection(null);
            }
            catch (JsonException) { /* not an authoritative revocation */ }
        }
        Observe(response);
        return null;
    }

    private void Cache(Token token)
    {
        _accessToken = token.AccessToken;
        _expiresAt = Environment.TickCount64 + Math.Clamp((long)token.ExpiresIn - 30, 0, 86400) * 1000;
    }

    private void SetConnection(SpotifyConnection? value, bool renewed = false)
    {
        if (!renewed)
        {
            if (value is not null) store.Save(value);
            if (value is null || value.ProtectedRefreshToken != _connection?.ProtectedRefreshToken) _pendingRefresh = null;
            _pendingSave = false;
            _languageTrack = null;
        }
        if (value?.DeviceId is null) _knownRemote = false;
        bool scopeChanged = value?.HasLibraryScopes != _connection?.HasLibraryScopes;
        _connection = value;
        if (renewed && value is not null) SaveRenewal(value);
        if (value is null) _accessToken = null;
        if (!renewed || scopeChanged)
        {
            if (!renewed) _playerLanguage = playerLanguage ?? CultureInfo.CurrentUICulture.Name;
            _trackCacheUntil = _favoriteCacheUntil = default;
            _cachedTrack = null;
            _localPlayback = null;
            _desktopPolicy = null;
            _idlePlayback = null;
            Interlocked.Increment(ref _connectionGeneration);
            ConnectionChanged?.Invoke();
        }
        if (value is null) store.Save(null);
    }

    private void SaveRenewal(SpotifyConnection current)
    {
        try { store.Save(current); _pendingSave = false; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _pendingSave = true;
            AppLogService.Current?.Warn("Spotify", "Unable to persist refreshed access. Retrying on next request.");
        }
    }

    private async Task<HttpResponseMessage?> ReadAuthorizedAsync(string url, bool requireLibrary, CancellationToken cancellation)
    {
        for (int attempt = 0; attempt < 2; ++attempt)
        {
            if (await AccessTokenAsync(cancellation).ConfigureAwait(false) is not { } token ||
                requireLibrary && _connection?.HasLibraryScopes != true) return null;
            using var request = ApiRequest(HttpMethod.Get, url, token);
            var response = await http.SendAsync(request, cancellation).ConfigureAwait(false);
            Observe(response);
            if (response.StatusCode != HttpStatusCode.Unauthorized) return response;
            response.Dispose();
        }
        return null;
    }

    private void Observe(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            ServiceFailureLog.Report("Spotify", status: (int)response.StatusCode);
        if (response.StatusCode == HttpStatusCode.Unauthorized) _accessToken = null;
        if (response.StatusCode != HttpStatusCode.TooManyRequests) return;
        var retry = response.Headers.RetryAfter;
        var delay = retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromSeconds(30);
        _rateLimitUntil = Environment.TickCount64 + (long)Math.Clamp(delay.TotalMilliseconds, 1000, 300_000);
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
