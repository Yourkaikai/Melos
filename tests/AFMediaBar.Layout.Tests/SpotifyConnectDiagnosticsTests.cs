using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Web;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Utils;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>验证 DBG-057 Spotify 换票超时、状态托管、路径安全与脱敏日志。 / Verifies DBG-057 Spotify token timeout, state coordination, path safety, and sanitized diagnostics.</summary>
[TestClass]
[DoNotParallelize]
public sealed class SpotifyConnectDiagnosticsTests
{
    private const string ClientId = "0123456789abcdef0123456789abcdef";
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("MelosSpotify057-");
    private string StorePath => Path.Combine(_directory.FullName, "spotify.json");

    [TestInitialize]
    public void Init() => SpotifyAuthDiagnostics.ResetRateLimitForTests();

    [TestCleanup]
    public void Cleanup()
    {
        if (!_directory.Exists) return;
        foreach (var entry in _directory.GetDirectories("*", SearchOption.AllDirectories))
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                Directory.Delete(entry.FullName, recursive: false);
        }
        _directory.Delete(recursive: true);
    }

    [TestMethod]
    public async Task TokenExchangeUsesDedicatedTimeout_WhilePlaybackControlKeepsShortTimeout()
    {
        using var http = new HttpClient(new DelayedHandler(async (request, token) =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(160), token);
            if (request.RequestUri!.AbsolutePath == "/api/token")
                return Json(new { access_token = "secret-access", refresh_token = "secret-refresh", scope = SpotifyAuthorization.Scope, expires_in = 3600 });
            return Json(new { device = new { id = "desk", name = "TEST-PC", type = "Computer", is_active = true, is_restricted = false }, is_playing = true });
        })) { Timeout = Timeout.InfiniteTimeSpan };

        var transport = new SpotifyTransport(
            http,
            new SpotifyConnectionStore(StorePath),
            "TEST-PC",
            controlTimeout: TimeSpan.FromMilliseconds(60),
            tokenExchangeTimeout: TimeSpan.FromMilliseconds(600));
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        Task<HttpResponseMessage>? callback = null;
        bool Open(string url)
        {
            var state = HttpUtility.ParseQueryString(new Uri(url).Query)["state"];
            callback = browser.GetAsync(SpotifyAuthorization.RedirectUri + "?state=" + state + "&code=one-time-code");
            return true;
        }

        await transport.ConnectAsync(ClientId, CancellationToken.None, Open);
        using var reply = await callback!;
        Assert.AreEqual(HttpStatusCode.OK, reply.StatusCode);
        Assert.IsNotNull(transport.Connection);

        // Bind directly in store so SendAsync runs a player read under the 60ms control timeout.
        new SpotifyConnectionStore(StorePath).Save(transport.Connection with { DeviceId = "desk" });
        var playbackTransport = new SpotifyTransport(
            http,
            new SpotifyConnectionStore(StorePath),
            "TEST-PC",
            controlTimeout: TimeSpan.FromMilliseconds(60),
            tokenExchangeTimeout: TimeSpan.FromMilliseconds(600));
        Assert.AreEqual(false, await playbackTransport.SendAsync("next", () => true,
            AFMediaBar.Classes.Models.MediaSnapshot.Disconnected with { IsConnected = true, SourceId = "Spotify.exe", Title = "Song", Artist = "Artist" }));
    }

    [TestMethod]
    public async Task TokenExchangeTimeout_IsClassifiedAsTimeoutNotCancelled_AndLogsSanitizedEvent()
    {
        using var log = new AppLogService(Path.Combine(_directory.FullName, "logs"));
        using var http = new HttpClient(new DelayedHandler(async (_, token) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), token);
            return Json(new { });
        })) { Timeout = Timeout.InfiniteTimeSpan };

        var transport = new SpotifyTransport(
            http,
            new SpotifyConnectionStore(StorePath),
            "TEST-PC",
            controlTimeout: TimeSpan.FromMilliseconds(50),
            tokenExchangeTimeout: TimeSpan.FromMilliseconds(120));
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        Task<HttpResponseMessage>? callback = null;
        using var coordinator = new SpotifyConnectionCoordinator(transport, url =>
        {
            var state = HttpUtility.ParseQueryString(new Uri(url).Query)["state"];
            callback = browser.GetAsync(SpotifyAuthorization.RedirectUri + "?state=" + state + "&code=super-secret-code-123");
            return true;
        });

        var final = await coordinator.ConnectAsync(ClientId);
        using var reply = await callback!;
        Assert.AreEqual(HttpStatusCode.OK, reply.StatusCode);
        Assert.IsFalse(final.IsBusy);
        Assert.IsNull(final.Connection);
        Assert.AreEqual(SpotifyAuthStage.TokenExchange, final.LastFailureStage);
        Assert.AreEqual(SpotifyAuthFailureKind.Timeout, final.LastFailure);
        Assert.IsNull(final.LastHttpStatus);
        Assert.IsNull(final.LastOAuthError);

        log.Flush(TimeSpan.FromSeconds(2));
        var lines = log.SnapshotForDiagnostics();
        Assert.IsTrue(lines.Any(l => l.Contains("[Spotify] auth stage=TokenExchange outcome=Timeout", StringComparison.Ordinal)));
        Assert.IsFalse(lines.Any(l => l.Contains("super-secret-code-123", StringComparison.Ordinal) || l.Contains(ClientId, StringComparison.Ordinal)));

        var diag = SupportDiagnostics.RecentEvents(lines, DateTime.Now.AddSeconds(1));
        Assert.IsTrue(diag.Any(d => d.EndsWith("spotify.auth  stage=TokenExchange outcome=Timeout", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task ExplicitCancelDuringTokenExchange_IsClassifiedAsCancelled_AndDetachedFromUiUnsubscribe()
    {
        var tokenRequestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new DelayedHandler(async (_, token) =>
        {
            tokenRequestStarted.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(10), token);
            return Json(new { });
        })) { Timeout = Timeout.InfiniteTimeSpan };

        var transport = new SpotifyTransport(
            http,
            new SpotifyConnectionStore(StorePath),
            "TEST-PC",
            tokenExchangeTimeout: TimeSpan.FromSeconds(10));
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        Task<HttpResponseMessage>? callback = null;
        using var coordinator = new SpotifyConnectionCoordinator(transport, url =>
        {
            var state = HttpUtility.ParseQueryString(new Uri(url).Query)["state"];
            callback = browser.GetAsync(SpotifyAuthorization.RedirectUri + "?state=" + state + "&code=cancel-code");
            return true;
        });

        var states = new List<SpotifyConnectionState>();
        Action<SpotifyConnectionState> handler = state => states.Add(state);
        coordinator.StateChanged += handler;

        var pending = coordinator.ConnectAsync(ClientId);
        // Simulate duplicate click while busy: returns the same in-flight task without starting a second flow.
        var duplicate = coordinator.ConnectAsync(ClientId);
        Assert.AreSame(pending, duplicate);

        await tokenRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        // Simulate page unload unsubscribing from coordinator: must NOT cancel the in-flight operation.
        coordinator.StateChanged -= handler;
        Assert.IsFalse(pending.IsCompleted);
        Assert.IsTrue(coordinator.CurrentState.IsBusy);
        Assert.IsTrue(coordinator.CurrentState.CanCancel);

        Assert.IsTrue(coordinator.CancelPending());
        var final = await pending;
        using var reply = await callback!;
        Assert.AreEqual(HttpStatusCode.OK, reply.StatusCode);
        Assert.AreEqual(SpotifyAuthStage.TokenExchange, final.LastFailureStage);
        Assert.AreEqual(SpotifyAuthFailureKind.Cancelled, final.LastFailure);
        Assert.AreEqual(final, coordinator.CurrentState);
        CollectionAssert.AreEqual(
            new[] { SpotifyOperationKind.Connecting, SpotifyOperationKind.FinishingSignIn },
            states.Select(s => s.ActiveOperation).ToArray());
    }

    [TestMethod]
    public async Task PageUnloadDuringTokenExchange_DoesNotAbortCompletion_AndReopenedReaderSeesReadyState()
    {
        var releaseToken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tokenStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new DelayedHandler(async (_, token) =>
        {
            tokenStarted.TrySetResult();
            await releaseToken.Task.WaitAsync(token);
            return Json(new { access_token = "tok-1", refresh_token = "ref-1", scope = SpotifyAuthorization.Scope, expires_in = 3600 });
        })) { Timeout = Timeout.InfiniteTimeSpan };

        var transport = new SpotifyTransport(http, new SpotifyConnectionStore(StorePath), "TEST-PC");
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        Task<HttpResponseMessage>? callback = null;
        using var coordinator = new SpotifyConnectionCoordinator(transport, url =>
        {
            var state = HttpUtility.ParseQueryString(new Uri(url).Query)["state"];
            callback = browser.GetAsync(SpotifyAuthorization.RedirectUri + "?state=" + state + "&code=keep-going");
            return true;
        });

        Action<SpotifyConnectionState> pageListener = _ => { };
        coordinator.StateChanged += pageListener;
        var inFlight = coordinator.ConnectAsync(ClientId);
        await tokenStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Page closes/unloads while token exchange is still running.
        coordinator.StateChanged -= pageListener;
        releaseToken.TrySetResult();

        var completed = await inFlight;
        using var reply = await callback!;
        Assert.AreEqual(HttpStatusCode.OK, reply.StatusCode);

        // Reopened settings page reads persisted state from coordinator.
        var reopened = coordinator.CurrentState;
        Assert.AreEqual(completed, reopened);
        Assert.IsTrue(reopened.IsConnected);
        Assert.IsTrue(reopened.CanBind);
        Assert.IsFalse(reopened.IsBound);
        Assert.IsFalse(reopened.HasFailure);
        Assert.AreEqual(ClientId, reopened.EffectiveClientId);
    }

    [TestMethod]
    public async Task TokenExchangeHttp400WithOAuthError_CapturesAllowlistedErrorWithoutLeakingDescription()
    {
        using var log = new AppLogService(Path.Combine(_directory.FullName, "logs"));
        using var http = new HttpClient(new DelayedHandler((_, _) => Task.FromResult(
            Json(new { error = "invalid_grant", error_description = "secret-description-C:\\Users\\Alice\\token=xyz" }, HttpStatusCode.BadRequest))))
        { Timeout = Timeout.InfiniteTimeSpan };

        var transport = new SpotifyTransport(http, new SpotifyConnectionStore(StorePath), "TEST-PC");
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        Task<HttpResponseMessage>? callback = null;
        using var coordinator = new SpotifyConnectionCoordinator(transport, url =>
        {
            var state = HttpUtility.ParseQueryString(new Uri(url).Query)["state"];
            callback = browser.GetAsync(SpotifyAuthorization.RedirectUri + "?state=" + state + "&code=bad-code");
            return true;
        });

        var final = await coordinator.ConnectAsync(ClientId);
        using var reply = await callback!;
        Assert.AreEqual(HttpStatusCode.OK, reply.StatusCode);
        Assert.AreEqual(SpotifyAuthStage.TokenExchange, final.LastFailureStage);
        Assert.AreEqual(SpotifyAuthFailureKind.HttpError, final.LastFailure);
        Assert.AreEqual(HttpStatusCode.BadRequest, final.LastHttpStatus);
        Assert.AreEqual("invalid_grant", final.LastOAuthError);

        log.Flush(TimeSpan.FromSeconds(2));
        var lines = log.SnapshotForDiagnostics();
        Assert.IsTrue(lines.Any(l => l.Contains("[Spotify] auth stage=TokenExchange outcome=HttpError status=400 error=invalid_grant", StringComparison.Ordinal)));
        Assert.IsFalse(lines.Any(l => l.Contains("secret-description", StringComparison.Ordinal) || l.Contains("Alice", StringComparison.Ordinal)));

        var diag = SupportDiagnostics.RecentEvents(lines, DateTime.Now.AddSeconds(1));
        Assert.IsTrue(diag.Any(d => d.EndsWith("spotify.auth  stage=TokenExchange outcome=HttpError status=400 error=invalid_grant", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task TokenExchangeMissingScope_ReportsIncompleteScope()
    {
        using var http = new HttpClient(new DelayedHandler((_, _) => Task.FromResult(
            Json(new { access_token = "tok", refresh_token = "ref", scope = "user-read-playback-state", expires_in = 3600 }))))
        { Timeout = Timeout.InfiniteTimeSpan };

        var transport = new SpotifyTransport(http, new SpotifyConnectionStore(StorePath), "TEST-PC");
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        Task<HttpResponseMessage>? callback = null;
        using var coordinator = new SpotifyConnectionCoordinator(transport, url =>
        {
            var state = HttpUtility.ParseQueryString(new Uri(url).Query)["state"];
            callback = browser.GetAsync(SpotifyAuthorization.RedirectUri + "?state=" + state + "&code=partial-scope");
            return true;
        });

        var final = await coordinator.ConnectAsync(ClientId);
        using var reply = await callback!;
        Assert.AreEqual(HttpStatusCode.OK, reply.StatusCode);
        Assert.IsNull(final.Connection);
        Assert.AreEqual(SpotifyAuthStage.TokenExchange, final.LastFailureStage);
        Assert.AreEqual(SpotifyAuthFailureKind.IncompleteScope, final.LastFailure);
    }

    [TestMethod]
    public async Task ProtectedStorageFailure_ReportsProtectedStorage_WithoutPersistingPlaintext()
    {
        using var http = new HttpClient(new DelayedHandler((_, _) => Task.FromResult(
            Json(new { access_token = "tok", refresh_token = "ref-never-saved", scope = SpotifyAuthorization.Scope, expires_in = 3600 }))))
        { Timeout = Timeout.InfiniteTimeSpan };

        var transport = new SpotifyTransport(
            http,
            new SpotifyConnectionStore(StorePath),
            "TEST-PC",
            protect: _ => null);
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        Task<HttpResponseMessage>? callback = null;
        using var coordinator = new SpotifyConnectionCoordinator(transport, url =>
        {
            var state = HttpUtility.ParseQueryString(new Uri(url).Query)["state"];
            callback = browser.GetAsync(SpotifyAuthorization.RedirectUri + "?state=" + state + "&code=dpapi-fail");
            return true;
        });

        var final = await coordinator.ConnectAsync(ClientId);
        using var reply = await callback!;
        Assert.AreEqual(HttpStatusCode.OK, reply.StatusCode);
        Assert.IsNull(final.Connection);
        Assert.IsFalse(File.Exists(StorePath));
        Assert.AreEqual(SpotifyAuthStage.CredentialStore, final.LastFailureStage);
        Assert.AreEqual(SpotifyAuthFailureKind.ProtectedStorage, final.LastFailure);
    }

    [TestMethod]
    public async Task ReparsePointAncestor_StillBlockedByCheckPath_AndReportsRedirectedPath()
    {
        using var log = new AppLogService(Path.Combine(_directory.FullName, "logs"));
        string targetDir = Path.Combine(_directory.FullName, "real-target");
        string junctionDir = Path.Combine(_directory.FullName, "junction-profile");
        Directory.CreateDirectory(targetDir);
        using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionDir}\" \"{targetDir}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        })!)
        {
            mklink.WaitForExit(5000);
            Assert.AreEqual(0, mklink.ExitCode, "Could not create NTFS directory junction for reparse-point test.");
        }

        string redirectedStorePath = Path.Combine(junctionDir, "AFMediaBar", "spotify.json");
        var store = new SpotifyConnectionStore(redirectedStorePath);
        try
        {
            store.Save(new SpotifyConnection(ClientId, WindowsDataProtector.Protect("secret")!, null, SpotifyAuthorization.Scope));
            Assert.Fail("Expected SpotifyRedirectedPathException when saving under a junction.");
        }
        catch (SpotifyRedirectedPathException) { }
        Assert.IsFalse(File.Exists(Path.Combine(targetDir, "AFMediaBar", "spotify.json")));

        using var http = new HttpClient(new DelayedHandler((_, _) => Task.FromResult(
            Json(new { access_token = "tok", refresh_token = "ref", scope = SpotifyAuthorization.Scope, expires_in = 3600 }))))
        { Timeout = Timeout.InfiniteTimeSpan };

        var transport = new SpotifyTransport(http, store, "TEST-PC");
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        Task<HttpResponseMessage>? callback = null;
        using var coordinator = new SpotifyConnectionCoordinator(transport, url =>
        {
            var state = HttpUtility.ParseQueryString(new Uri(url).Query)["state"];
            callback = browser.GetAsync(SpotifyAuthorization.RedirectUri + "?state=" + state + "&code=junction-code");
            return true;
        });

        var final = await coordinator.ConnectAsync(ClientId);
        using var reply = await callback!;
        Assert.AreEqual(HttpStatusCode.OK, reply.StatusCode);
        Assert.IsNull(final.Connection);
        Assert.AreEqual(SpotifyAuthStage.CredentialStore, final.LastFailureStage);
        Assert.AreEqual(SpotifyAuthFailureKind.RedirectedPath, final.LastFailure);

        log.Flush(TimeSpan.FromSeconds(2));
        var lines = log.SnapshotForDiagnostics();
        Assert.IsTrue(lines.Any(l => l.Contains("[Spotify] auth stage=CredentialStore outcome=RedirectedPath", StringComparison.Ordinal)));
        Assert.IsFalse(lines.Any(l => l.Contains("junction-profile", StringComparison.Ordinal) || l.Contains("real-target", StringComparison.Ordinal)));

        var diag = SupportDiagnostics.RecentEvents(lines, DateTime.Now.AddSeconds(1));
        Assert.IsTrue(diag.Any(d => d.EndsWith("spotify.auth  stage=CredentialStore outcome=RedirectedPath", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task NetworkFailureDuringTokenExchange_ReportsNetworkAndSanitizedDiagnostic()
    {
        using var log = new AppLogService(Path.Combine(_directory.FullName, "logs"));
        using var http = new HttpClient(new DelayedHandler((_, _) =>
            throw new HttpRequestException("Connection reset by peer https://accounts.spotify.com/api/token?code=secret")))
        { Timeout = Timeout.InfiniteTimeSpan };

        var transport = new SpotifyTransport(http, new SpotifyConnectionStore(StorePath), "TEST-PC");
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        Task<HttpResponseMessage>? callback = null;
        using var coordinator = new SpotifyConnectionCoordinator(transport, url =>
        {
            var state = HttpUtility.ParseQueryString(new Uri(url).Query)["state"];
            callback = browser.GetAsync(SpotifyAuthorization.RedirectUri + "?state=" + state + "&code=net-code");
            return true;
        });

        var final = await coordinator.ConnectAsync(ClientId);
        using var reply = await callback!;
        Assert.AreEqual(HttpStatusCode.OK, reply.StatusCode);
        Assert.AreEqual(SpotifyAuthStage.TokenExchange, final.LastFailureStage);
        Assert.AreEqual(SpotifyAuthFailureKind.Network, final.LastFailure);

        log.Flush(TimeSpan.FromSeconds(2));
        var lines = log.SnapshotForDiagnostics();
        Assert.IsTrue(lines.Any(l => l.Contains("[Spotify] auth stage=TokenExchange outcome=Network", StringComparison.Ordinal)));
        Assert.IsFalse(lines.Any(l => l.Contains("net-code", StringComparison.Ordinal) || l.Contains("code=secret", StringComparison.Ordinal)));

        var diag = SupportDiagnostics.RecentEvents(lines, DateTime.Now.AddSeconds(1));
        Assert.IsTrue(diag.Any(d => d.EndsWith("spotify.auth  stage=TokenExchange outcome=Network", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task Bug1453_OnlyValidClientIdsMaySurviveClosingThePageAndStateFormattingOmitsCredentials()
    {
        using var http = new HttpClient(new DelayedHandler((_, _) => throw new AssertFailedException("Unexpected HTTP")));
        var store = new SpotifyConnectionStore(StorePath);
        var transport = new SpotifyTransport(http, store, "TEST-PC");
        using var coordinator = new SpotifyConnectionCoordinator(transport, _ => false);
        const string pasted = "https://example.invalid/callback?code=test-never-keep-this";
        var invalid = await coordinator.ConnectAsync(pasted);
        Assert.AreEqual(SpotifyAuthFailureKind.InvalidClientId, invalid.LastFailure);
        Assert.IsNull(coordinator.CurrentState.PendingClientId);
        Assert.IsFalse(invalid.ToString().Contains(pasted, StringComparison.Ordinal));

        var saved = new SpotifyConnection(ClientId, WindowsDataProtector.Protect("test-only-refresh")!,
            "device-test-private", SpotifyAuthorization.Scope);
        store.Save(saved);
        using var reopened = new SpotifyConnectionCoordinator(new SpotifyTransport(http, store, "TEST-PC"));
        Assert.IsTrue(reopened.CurrentState.IsConnected && reopened.CurrentState.IsBound);
        foreach (var value in new[] { ClientId, saved.ProtectedRefreshToken, saved.DeviceId! })
        {
            Assert.IsFalse(reopened.CurrentState.ToString().Contains(value, StringComparison.Ordinal));
            Assert.IsFalse(saved.ToString().Contains(value, StringComparison.Ordinal));
        }
    }

    [TestMethod]
    public async Task AuthorizeWaitTimeout_AndInvalidClientId_AreReportedExplicitly()
    {
        using var http = new HttpClient(new DelayedHandler((_, _) => throw new AssertFailedException("Unexpected HTTP")))
        { Timeout = Timeout.InfiniteTimeSpan };
        var transport = new SpotifyTransport(
            http,
            new SpotifyConnectionStore(StorePath),
            "TEST-PC",
            authorizeTimeout: TimeSpan.FromMilliseconds(120));
        using var coordinator = new SpotifyConnectionCoordinator(transport, _ => true);

        var invalid = await coordinator.ConnectAsync("not-a-client-id");
        Assert.AreEqual(SpotifyAuthFailureKind.InvalidClientId, invalid.LastFailure);
        Assert.AreEqual(SpotifyAuthStage.Authorize, invalid.LastFailureStage);

        var timedOut = await coordinator.ConnectAsync(ClientId);
        Assert.AreEqual(SpotifyAuthFailureKind.Timeout, timedOut.LastFailure);
        Assert.AreEqual(SpotifyAuthStage.Authorize, timedOut.LastFailureStage);
    }

    [TestMethod]
    [DataRow("invalid")]
    [DataRow(ClientId)]
    public async Task Bug1454_IncompleteDisconnectKeepsRetryUntilSavedAccountIsRemoved(string nextClientId)
    {
        using var http = new HttpClient(new DelayedHandler((_, _) => throw new AssertFailedException("Unexpected HTTP")));
        var store = new SpotifyConnectionStore(StorePath);
        store.Save(new SpotifyConnection(ClientId, WindowsDataProtector.Protect("for-test")!, "desk", SpotifyAuthorization.Scope));
        var transport = new SpotifyTransport(http, store, "TEST-PC");
        int opens = 0;
        using var coordinator = new SpotifyConnectionCoordinator(transport, _ => { opens++; return false; });
        using (File.Open(StorePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var blocked = await coordinator.DisconnectAsync();
            Assert.IsTrue(blocked.NeedsDisconnectRetry);
            var outcome = await coordinator.ConnectAsync(nextClientId);
            Assert.IsTrue(outcome.CanDisconnect, "Trying another connection must not lose the only way to remove stored credentials.");
            Assert.IsFalse(blocked.CanConnect);
            Assert.AreEqual(0, opens);
            coordinator.ClearFailure();
            Assert.IsTrue(coordinator.CurrentState.NeedsDisconnectRetry);
            Assert.IsTrue(File.Exists(StorePath));
        }

        var removed = await coordinator.DisconnectAsync();
        Assert.IsFalse(File.Exists(StorePath));
        Assert.IsFalse(removed.CanDisconnect || removed.HasFailure);
        Assert.IsTrue(removed.CanConnect);
        var next = await coordinator.ConnectAsync(ClientId);
        Assert.AreEqual(1, opens);
        Assert.AreEqual(SpotifyAuthFailureKind.BrowserUnavailable, next.LastFailure);
    }

    [TestMethod]
    public async Task Bug1454_DisconnectWithALockedFileStopsPlaybackAndOffersRetry()
    {
        using var log = new AppLogService(Path.Combine(_directory.FullName, "logs"));
        using var http = new HttpClient(new DelayedHandler((_, _) => throw new AssertFailedException("Unexpected HTTP")));
        var store = new SpotifyConnectionStore(StorePath);
        store.Save(new SpotifyConnection(ClientId, WindowsDataProtector.Protect("only-for-test")!, "desk", SpotifyAuthorization.Scope));
        var transport = new SpotifyTransport(http, store, "TEST-PC");
        using var coordinator = new SpotifyConnectionCoordinator(transport);
        using (File.Open(StorePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = await coordinator.DisconnectAsync();
            Assert.IsFalse(result.IsConnected);
            Assert.IsNull(transport.Connection);
            Assert.AreEqual(SpotifyAuthStage.Disconnect, result.LastFailureStage);
            Assert.AreEqual(SpotifyAuthFailureKind.StorageIo, result.LastFailure);
            Assert.IsTrue(result.CanDisconnect);
            Assert.IsTrue(File.Exists(StorePath));
        }
        var retried = await coordinator.DisconnectAsync();
        Assert.IsFalse(retried.IsConnected || retried.HasFailure || retried.CanDisconnect);
        Assert.IsFalse(File.Exists(StorePath));
        log.Flush(TimeSpan.FromSeconds(2));
        var entries = SupportDiagnostics.RecentEvents(log.SnapshotForDiagnostics(), DateTime.Now.AddSeconds(1));
        Assert.IsTrue(entries.Any(s => s.EndsWith("spotify.auth  stage=Disconnect outcome=StorageIo", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task BindAndDisconnect_PersistStateAndExposeSanitizedFailureOutcomes()
    {
        using var log = new AppLogService(Path.Combine(_directory.FullName, "logs"));
        new SpotifyConnectionStore(StorePath).Save(
            new SpotifyConnection(ClientId, WindowsDataProtector.Protect("saved-refresh")!, null, SpotifyAuthorization.Scope));

        int deviceCall = 0;
        using var http = new HttpClient(new DelayedHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/token")
                return Task.FromResult(Json(new { access_token = "tok", expires_in = 3600 }));
            Assert.AreEqual("/v1/me/player/devices", request.RequestUri.AbsolutePath);
            return Task.FromResult(++deviceCall switch
            {
                1 => new HttpResponseMessage(HttpStatusCode.Forbidden),
                2 => Json(new { devices = Array.Empty<object>() }),
                _ => Json(new { devices = new[] { new { id = "desk-1", name = "TEST-PC", type = "Computer", is_active = true, is_restricted = false } } })
            });
        })) { Timeout = Timeout.InfiniteTimeSpan };

        var transport = new SpotifyTransport(http, new SpotifyConnectionStore(StorePath), "TEST-PC");
        using var coordinator = new SpotifyConnectionCoordinator(transport);

        var forbidden = await coordinator.BindThisComputerAsync();
        Assert.AreEqual(SpotifyAuthStage.BindDevice, forbidden.LastFailureStage);
        Assert.AreEqual(SpotifyAuthFailureKind.HttpError, forbidden.LastFailure);
        Assert.AreEqual(HttpStatusCode.Forbidden, forbidden.LastHttpStatus);
        Assert.IsFalse(forbidden.IsBound);

        var missing = await coordinator.BindThisComputerAsync();
        Assert.AreEqual(SpotifyAuthStage.BindDevice, missing.LastFailureStage);
        Assert.AreEqual(SpotifyAuthFailureKind.DeviceMissing, missing.LastFailure);
        Assert.IsFalse(missing.IsBound);

        var bound = await coordinator.BindThisComputerAsync();
        Assert.IsTrue(bound.IsBound);
        Assert.IsFalse(bound.HasFailure);
        Assert.AreEqual("desk-1", transport.Connection!.DeviceId);

        var disconnected = await coordinator.DisconnectAsync();
        Assert.IsFalse(disconnected.IsConnected);
        Assert.IsFalse(disconnected.IsBound);
        Assert.IsFalse(disconnected.HasFailure);

        log.Flush(TimeSpan.FromSeconds(2));
        var diag = SupportDiagnostics.RecentEvents(log.SnapshotForDiagnostics(), DateTime.Now.AddSeconds(1));
        Assert.IsTrue(diag.Any(d => d.EndsWith("spotify.auth  stage=BindDevice outcome=HttpError status=403", StringComparison.Ordinal)));
        Assert.IsTrue(diag.Any(d => d.EndsWith("spotify.auth  stage=BindDevice outcome=DeviceMissing", StringComparison.Ordinal)));
        Assert.IsTrue(diag.Any(d => d.EndsWith("spotify.auth  stage=BindDevice outcome=Ok", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task Bug1453_ApplicationExitCancelsTheListenerWithoutPublishingToAClosedPage()
    {
        using var http = new HttpClient(new DelayedHandler((_, _) => throw new AssertFailedException("Unexpected HTTP")));
        var transport = new SpotifyTransport(http, new SpotifyConnectionStore(StorePath), "TEST-PC");
        var browserOpened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var coordinator = new SpotifyConnectionCoordinator(transport, _ => browserOpened.TrySetResult());
        int updates = 0;
        coordinator.StateChanged += _ => Interlocked.Increment(ref updates);
        var pending = coordinator.ConnectAsync(ClientId);
        await browserOpened.Task.WaitAsync(TimeSpan.FromSeconds(5));
        coordinator.Dispose();
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(SpotifyAuthFailureKind.Cancelled, result.LastFailure);
        Assert.AreEqual(1, updates);
        Assert.IsFalse(File.Exists(StorePath));
        Assert.IsFalse(coordinator.CancelPending());
        using var next = new System.Net.Sockets.TcpListener(IPAddress.Loopback, new Uri(SpotifyAuthorization.RedirectUri).Port);
        next.ExclusiveAddressUse = true;
        next.Start();
    }

    [TestMethod]
    public async Task AccessDeniedCallback_AndImmediateCancelOnStart_ProduceOrderedStates()
    {
        using var http = new HttpClient(new DelayedHandler((_, _) => throw new AssertFailedException("Unexpected HTTP")))
        { Timeout = Timeout.InfiniteTimeSpan };
        var transport = new SpotifyTransport(http, new SpotifyConnectionStore(StorePath), "TEST-PC");
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        Task<HttpResponseMessage>? callback = null;
        using var coordinator = new SpotifyConnectionCoordinator(transport, url =>
        {
            var state = HttpUtility.ParseQueryString(new Uri(url).Query)["state"];
            callback = browser.GetAsync(SpotifyAuthorization.RedirectUri + "?state=" + state + "&error=access_denied");
            return true;
        });

        var denied = await coordinator.ConnectAsync(ClientId);
        using var reply = await callback!;
        Assert.AreEqual(HttpStatusCode.OK, reply.StatusCode);
        Assert.AreEqual(SpotifyAuthStage.Authorize, denied.LastFailureStage);
        Assert.AreEqual(SpotifyAuthFailureKind.AccessDenied, denied.LastFailure);

        // Cancel synchronously during StateChanged(Connecting) notification to verify strict event order.
        var transitions = new List<(SpotifyOperationKind Op, SpotifyAuthFailureKind Failure)>();
        using var immediateCoordinator = new SpotifyConnectionCoordinator(transport, _ => throw new AssertFailedException("Browser must not open after immediate cancel"));
        immediateCoordinator.StateChanged += state =>
        {
            transitions.Add((state.ActiveOperation, state.LastFailure));
            if (state.ActiveOperation == SpotifyOperationKind.Connecting)
                Assert.IsTrue(immediateCoordinator.CancelPending());
        };
        var canceled = await immediateCoordinator.ConnectAsync(ClientId);
        Assert.AreEqual(SpotifyAuthFailureKind.Cancelled, canceled.LastFailure);
        Assert.AreEqual(2, transitions.Count);
        Assert.AreEqual((SpotifyOperationKind.Connecting, SpotifyAuthFailureKind.None), transitions[0]);
        Assert.AreEqual((SpotifyOperationKind.None, SpotifyAuthFailureKind.Cancelled), transitions[1]);
    }

    private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = JsonContent.Create(value) };

    private sealed class DelayedHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
