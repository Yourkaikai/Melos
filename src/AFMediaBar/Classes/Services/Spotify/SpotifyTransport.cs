using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security;
using System.Text.Json;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Classes.Services;

internal sealed partial class SpotifyTransport(HttpClient http, SpotifyConnectionStore store, string computerName,
    string? preferredLanguage = null)
{
    private const string Player = "https://api.spotify.com/v1/me/player";
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private static readonly Lazy<SpotifyTransport> Shared = new(() => new(
        new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) },
        new SpotifyConnectionStore(SpotifyConnectionStore.DefaultPath), Environment.MachineName, ResolvePreferredLanguage()));
    internal static SpotifyTransport Current => Shared.Value;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile SpotifyConnection? _connection = store.Load();
    private string? _accessToken;
    private string? _activeLanguage = NormalizeLanguage(preferredLanguage);
    private string? _lastReadDiagnostic;
    private DateTimeOffset _expiresAt, _rateLimitUntil, _lastReadDiagnosticAt;
    private bool _knownRemote;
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

    // The user triggers this once while listening on this PC. A unique active desktop with the
    // Windows computer name is required. Never bind to whichever Connect device happens to be active.
    internal async Task<bool> BindThisComputerAsync(CancellationToken cancellation)
    {
        await _gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var token = await AccessTokenAsync(cancellation).ConfigureAwait(false);
            if (token is null)
            {
                LogSpotify("bind failed: access token unavailable");
                return false;
            }
            using var request = ApiRequest(HttpMethod.Get, Player + "/devices", token);
            using var response = await http.SendAsync(request, cancellation).ConfigureAwait(false);
            Observe(response);
            if (!response.IsSuccessStatusCode)
            {
                LogSpotify($"bind failed: devices GET status={(int)response.StatusCode}");
                return false;
            }
            var devices = await response.Content.ReadFromJsonAsync<DeviceList>(Json, cancellation).ConfigureAwait(false);
            var matches = devices?.Devices?.Where(IsThisComputer).Take(2).ToArray();
            if (matches is not [{ Id: { Length: > 0 } id, IsActive: true, IsRestricted: false }])
            {
                LogSpotify($"bind failed: no unique active unrestricted local device (count={devices?.Devices?.Length ?? 0}, matches={matches?.Length ?? 0})");
                return false;
            }
            cancellation.ThrowIfCancellationRequested();
            SetConnection(_connection! with { DeviceId = id });
            _knownRemote = false;
            LogSpotify($"bound local device (private={matches[0].IsPrivateSession == true})");
            return true;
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
            var token = await AccessTokenAsync(CancellationToken.None).ConfigureAwait(false);
            if (!stillSelected()) return false;
            if (token is null)
            {
                bool? tokenFallback = (_connection is null || _rateLimitUntil > DateTimeOffset.UtcNow || snapshot is null)
                    ? LocalFallback : false;
                LogSpotify($"send {action} token unavailable (connected={_connection is not null}, rateLimited={_rateLimitUntil > DateTimeOffset.UtcNow}) fallback={(tokenFallback is null ? "smtc" : "block")}");
                return tokenFallback;
            }
            expectedTrack ??= snapshot is null ? null : LastObservedTrack(snapshot);
            var read = await ReadLocalPlayerAsync(token, pinned, _activeLanguage).ConfigureAwait(false);
            // A 401 on the preflight GET invalidates the cached token. Refresh once
            // and verify the very same device and track before the first write.
            if (read.Failure == PlayerReadFailure.Unauthorized && _accessToken is null && stillSelected() && _connection?.DeviceId == pinned)
            {
                token = await AccessTokenAsync(CancellationToken.None).ConfigureAwait(false);
                if (token is null || !stillSelected() || _connection?.DeviceId != pinned)
                {
                    LogSpotify($"send {action} token refresh after 401 failed");
                    return false;
                }
                read = await ReadLocalPlayerAsync(token, pinned, _activeLanguage).ConfigureAwait(false);
            }
            if (read.Playback is not { } playback)
            {
                bool? preflightFallback = read.Failure switch
                {
                    PlayerReadFailure.NoActivePlayback or PlayerReadFailure.LocalInactive
                        or PlayerReadFailure.RejectedOrLimited or PlayerReadFailure.InconclusiveDevice => LocalFallback,
                    _ => snapshot is null ? LocalFallback : false
                };
                LogSpotify($"send {action} preflight {read.Failure} ({read.Detail}) knownRemote={_knownRemote} fallback={(preflightFallback is null ? "smtc" : "block")}");
                return preflightFallback;
            }
            if (playback.Device?.IsRestricted != false)
            {
                LogSpotify($"send {action} local device restricted, fallback=smtc");
                return null;
            }
            if (snapshot is not null)
            {
                var (matchedPlayback, track, mismatch) = await MatchTrackWithLocaleRetryAsync(
                    token, pinned, snapshot, playback).ConfigureAwait(false);
                playback = matchedPlayback;
                if (track is null)
                {
                    LogSpotify($"send {action} match rejected: {mismatch} lang={_activeLanguage ?? "default"}");
                    return false;
                }
                if (expectedTrack is not null && !track.SameItem(expectedTrack))
                {
                    LogSpotify($"send {action} stale track: expected={expectedTrack.Uri} actual={track.Uri}");
                    return false;
                }
            }
            if (action == "toggle")
            {
                if (!playback.IsPlaying.HasValue) return null;
                action = playback.IsPlaying.Value ? "pause" : "play";
            }
            if (playback.Blocks(action switch
                {
                    "next" => "skipping_next", "previous" => "skipping_prev", "play" => "resuming", _ => "pausing"
                }))
            {
                LogSpotify($"send {action} disallowed by device actions");
                return false;
            }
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
            bool? writeFallback = reply.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized
                or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.TooManyRequests ? null : false;
            LogSpotify($"send {action} write status={(int)reply.StatusCode} fallback={(writeFallback is null ? "smtc" : "block")}");
            return writeFallback;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException
            or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            bool? exceptionFallback = dispatched ? false : LocalFallback;
            LogSpotify($"send {action} exception={e.GetType().Name} dispatched={dispatched} fallback={(exceptionFallback is null ? "smtc" : "block")}");
            return exceptionFallback;
        }
        finally { _gate.Release(); }
    }

    private bool IsThisComputer(Device device) => string.Equals(device.Type, "Computer", StringComparison.OrdinalIgnoreCase)
        && string.Equals(device.Name, computerName, StringComparison.OrdinalIgnoreCase);

    private async Task<PlayerReadResult> ReadLocalPlayerAsync(string token, string pinned, string? acceptLanguage = null)
    {
        using var read = ApiRequest(HttpMethod.Get, Player, token, acceptLanguage);
        using var response = await http.SendAsync(read).ConfigureAwait(false);
        Observe(response);
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            _knownRemote = false;
            return new(null, PlayerReadFailure.NoActivePlayback, "status=204");
        }
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            return new(null, PlayerReadFailure.Unauthorized, "status=401");
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.TooManyRequests)
            return new(null, PlayerReadFailure.RejectedOrLimited, $"status={(int)response.StatusCode}");
        if (response.StatusCode != HttpStatusCode.OK)
            return new(null, PlayerReadFailure.TransientHttp, $"status={(int)response.StatusCode}");
        var playback = await response.Content.ReadFromJsonAsync<Playback>(Json).ConfigureAwait(false);
        if (playback?.Device is not { } device)
            return new(null, PlayerReadFailure.InconclusiveDevice, "device=null");
        if (device.IsActive != true)
        {
            if (device.Id == pinned && IsThisComputer(device))
            {
                _knownRemote = false;
                return new(null, PlayerReadFailure.LocalInactive, "local active=False");
            }
            return new(null, PlayerReadFailure.InconclusiveDevice,
                $"type={device.Type ?? "null"} active=False");
        }
        // Desktop's Windows media session can itself control another Spotify Connect device.
        if (device.Id is { Length: > 0 } && device.Id != pinned ||
            device.Name is { Length: > 0 } && !string.Equals(device.Name, computerName, StringComparison.OrdinalIgnoreCase) ||
            device.Type is { Length: > 0 } && !string.Equals(device.Type, "Computer", StringComparison.OrdinalIgnoreCase))
            _knownRemote = true;
        if (device.Id != pinned || !IsThisComputer(device))
            return new(null, PlayerReadFailure.RemoteDevice,
                $"type={device.Type ?? "null"} idMatch={device.Id == pinned} nameMatch={IsThisComputer(device)}");
        _knownRemote = false;
        return new(playback, PlayerReadFailure.None);
    }

    private async Task<string?> AccessTokenAsync(CancellationToken cancellation)
    {
        if (_connection is not { } saved || _rateLimitUntil > DateTimeOffset.UtcNow) return null;
        if (_accessToken is not null && _expiresAt > DateTimeOffset.UtcNow) return _accessToken;
        if (WindowsDataProtector.Unprotect(saved.ProtectedRefreshToken) is not { Length: > 0 } refresh)
        {
            LogSpotify("refresh token decrypt failed, clearing connection");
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
        string? rawError = null;
        string? errorCode = null;
        try
        {
            rawError = await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(rawError))
                errorCode = JsonSerializer.Deserialize<TokenError>(rawError, Json)?.Error;
        }
        catch (Exception e) when (e is JsonException or IOException or HttpRequestException) { }
        if (fields["grant_type"] == "refresh_token" && response.StatusCode == HttpStatusCode.BadRequest
            && errorCode == "invalid_grant")
            SetConnection(null);
        LogSpotify($"token {fields["grant_type"]} status={(int)response.StatusCode} error={errorCode ?? "none"}");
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
        if (value is null)
        {
            _accessToken = null;
            _activeLanguage = NormalizeLanguage(preferredLanguage);
        }
        if (!renewed || scopeChanged)
        {
            _trackCacheUntil = _favoriteCacheUntil = default;
            _cachedTrack = null;
            _cachedTrackFailure = PlayerReadFailure.None;
            _cachedTrackRestricted = false;
            _lastReadDiagnostic = null;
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

    private static HttpRequestMessage ApiRequest(HttpMethod method, string url, string token, string? acceptLanguage = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (!string.IsNullOrWhiteSpace(acceptLanguage))
            request.Headers.AcceptLanguage.TryParseAdd(acceptLanguage);
        return request;
    }

    private static string? NormalizeLanguage(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static string? ResolvePreferredLanguage()
    {
        try
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrWhiteSpace(appData))
            {
                var prefs = Path.Combine(appData, "Spotify", "prefs");
                if (File.Exists(prefs))
                {
                    foreach (var line in File.ReadLines(prefs))
                    {
                        if (!line.StartsWith("language=", StringComparison.OrdinalIgnoreCase)) continue;
                        var parsed = line["language=".Length..].Trim().Trim('"');
                        if (!string.IsNullOrWhiteSpace(parsed)) return parsed;
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException) { }

        return NormalizeLanguage(CultureInfo.CurrentUICulture.Name);
    }

    private static void LogSpotify(string message) =>
        AppLogService.Current?.Info("Spotify", message);

    private void LogSpotifyRead(string message)
    {
        var now = DateTimeOffset.UtcNow;
        if (string.Equals(_lastReadDiagnostic, message, StringComparison.Ordinal) &&
            now - _lastReadDiagnosticAt < TimeSpan.FromSeconds(30))
            return;
        _lastReadDiagnostic = message;
        _lastReadDiagnosticAt = now;
        AppLogService.Current?.Info("Spotify", message);
    }

    private enum PlayerReadFailure
    {
        None,
        NoActivePlayback,
        LocalInactive,
        RemoteDevice,
        InconclusiveDevice,
        Unauthorized,
        RejectedOrLimited,
        TransientHttp
    }

    private readonly record struct PlayerReadResult(Playback? Playback, PlayerReadFailure Failure, string? Detail = null);

    private sealed record DeviceList(Device[]? Devices);
    private sealed record Device(string? Id, string? Type, string? Name, bool? IsActive, bool? IsRestricted, bool? IsPrivateSession = null);
    private sealed record Token(string? AccessToken, string? RefreshToken, int ExpiresIn, string? Scope);
    private sealed record TokenError(string? Error);
}
