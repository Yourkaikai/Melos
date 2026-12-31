using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Web;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Utils;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
[DoNotParallelize]
public sealed partial class SpotifyTransportTests
{
    private const string ClientId = "0123456789abcdef0123456789abcdef";
    private const string LocalId = "desktop/id";
    private static readonly object Local = Device(LocalId);
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("MelosSpotifyTests-");
    private string PathName => Path.Combine(_directory.FullName, "spotify.json");
    [TestCleanup] public void Cleanup() => _directory.Delete(recursive: true);

    [TestMethod]
    public async Task BrowserCallbackAndTokenExchange_UseMatchingPkceStateAndExactRedirect_WithNoClientSecret()
    {
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        string? challenge = null;
        Task? callback = null;
        async Task VisitCallback(string state)
        {
            using var bad = await browser.GetAsync(SpotifyAuthorization.RedirectUri + "?state=wrong&code=bad");
            Assert.AreEqual(HttpStatusCode.BadRequest, bad.StatusCode);
            using var incomplete = await browser.GetAsync(SpotifyAuthorization.RedirectUri + "?state=" + state);
            Assert.AreEqual(HttpStatusCode.BadRequest, incomplete.StatusCode);
            using var good = await browser.GetAsync(SpotifyAuthorization.RedirectUri + "?state=" + state + "&code=allowed");
            Assert.AreEqual(HttpStatusCode.OK, good.StatusCode);
        }
        bool Open(string url)
        {
            var request = new Uri(url);
            var query = HttpUtility.ParseQueryString(request.Query);
            Assert.AreEqual("https://accounts.spotify.com/authorize", request.GetLeftPart(UriPartial.Path));
            Assert.AreEqual(ClientId, query["client_id"]);
            Assert.AreEqual(SpotifyAuthorization.RedirectUri, query["redirect_uri"]);
            Assert.AreEqual("S256", query["code_challenge_method"]);
            Assert.AreEqual(SpotifyAuthorization.Scope, query["scope"]);
            challenge = query["code_challenge"];
            callback = VisitCallback(query["state"]!);
            return true;
        }

        using var http = new HttpClient(new Handler(async r =>
        {
            Assert.AreEqual("https://accounts.spotify.com/api/token", r.RequestUri!.ToString());
            var query = HttpUtility.ParseQueryString(await r.Content!.ReadAsStringAsync());
            Assert.AreEqual("authorization_code", query["grant_type"]);
            Assert.AreEqual(ClientId, query["client_id"]);
            Assert.AreEqual("allowed", query["code"]);
            Assert.AreEqual(SpotifyAuthorization.RedirectUri, query["redirect_uri"]);
            Assert.IsNull(query["client_secret"]);
            Assert.IsNull(r.Headers.Authorization);
            var hash = SHA256.HashData(Encoding.ASCII.GetBytes(query["code_verifier"]!));
            Assert.AreEqual(challenge, Convert.ToBase64String(hash).TrimEnd('=').Replace('+', '-').Replace('/', '_'));
            return Json(new { access_token = "transient", refresh_token = "private-refresh", scope = SpotifyAuthorization.Scope, expires_in = 3600 });
        }));
        var service = Create(http);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        await service.ConnectAsync(ClientId, deadline.Token, Open);
        await callback!;
        Assert.IsNull(service.Connection!.DeviceId);
        Assert.IsNull(await service.SendAsync("next", () => true));
        var persisted = File.ReadAllText(PathName);
        Assert.IsFalse(persisted.Contains("private-refresh") || persisted.Contains("transient"));
        Assert.AreEqual("private-refresh", WindowsDataProtector.Unprotect(Create(http).Connection!.ProtectedRefreshToken));
        await service.DisconnectAsync();
        Assert.IsFalse(File.Exists(PathName));
    }

    [TestMethod]
    public async Task CancelInBrowserWait_ReleasesLoopbackPortWithoutPersistingOrExchangingAToken()
    {
        using var http = new HttpClient(new Handler(_ => throw new AssertFailedException("Token exchange after cancellation")));
        using var cancellation = new CancellationTokenSource();
        var service = Create(http);
        var connecting = service.ConnectAsync(ClientId, cancellation.Token, _ =>
        {
            cancellation.Cancel();
            return true;
        });
        try { await connecting; Assert.Fail("Canceled authorization completed"); }
        catch (OperationCanceledException) { }
        using var listener = new TcpListener(IPAddress.Loopback, new Uri(SpotifyAuthorization.RedirectUri).Port);
        listener.ExclusiveAddressUse = true;
        listener.Start();
        Assert.IsNull(service.Connection);
        Assert.IsFalse(File.Exists(PathName));
    }

    [TestMethod]
    public async Task UnconfiguredOrOtherSource_RequiresNoHttpOrBrowser()
    {
        using var http = new HttpClient(new Handler(_ => throw new AssertFailedException("Unexpected HTTP request")));
        Assert.IsNull(await Create(http).SendAsync("play", () => true));
        foreach (string source in new[] { "Spotify - Chrome", "SpotifyWebHelper.exe", "notspotify.exe", "msedge", "QQMusic.exe",
                     @"C:\Program Files\Google\Chrome\Application\chrome.exe", "Chrome._crx_spotify", "https://open.spotify.com/Spotify.exe" })
        {
            Assert.IsFalse(SpotifyTransport.IsDesktopSource(source));
            Assert.IsNull(await SpotifyTransport.TrySendAsync(source, "next", () => throw new AssertFailedException()));
        }
        Assert.IsTrue(SpotifyTransport.IsDesktopSource("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"));
        Assert.IsTrue(SpotifyTransport.IsDesktopSource("Spotify.exe"));
        Assert.IsTrue(SpotifyTransport.IsDesktopSource(@"C:\Users\Sample\AppData\Roaming\Spotify\Spotify.exe"));
        Assert.IsTrue(SpotifyTransport.IsDesktopSource(@"C:\Program Files\WindowsApps\SpotifyAB.SpotifyMusic_1.2.0_x64__zpdnekdrzrea0\Spotify.exe"));
    }

    [TestMethod]
    public async Task BindRequiresUniqueActiveLocalDesktop_RenewalPreservesRotatedRefreshTokenAndBinding()
    {
        Seed(device: null);
        object[] devices = [Local, Device("second", active: false)];
        using var http = new HttpClient(new Handler(async r =>
        {
            if (r.RequestUri!.AbsolutePath == "/api/token")
            {
                var fields = HttpUtility.ParseQueryString(await r.Content!.ReadAsStringAsync());
                Assert.AreEqual("previous refresh", fields["refresh_token"]);
                Assert.AreEqual("refresh_token", fields["grant_type"]);
                Assert.AreEqual(ClientId, fields["client_id"]);
                Assert.IsNull(fields["client_secret"]);
                return Json(new { access_token = "token", refresh_token = "rotated", expires_in = 3600 });
            }
            Assert.AreEqual("/v1/me/player/devices", r.RequestUri.AbsolutePath);
            Assert.AreEqual("Bearer token", r.Headers.Authorization!.ToString());
            return Json(new { devices });
        }));
        var service = Create(http);
        Assert.IsFalse(await service.BindThisComputerAsync(default));
        devices = [Device("remote", name: "Other")];
        Assert.IsFalse(await service.BindThisComputerAsync(default));
        devices = [Device(null)];
        Assert.IsFalse(await service.BindThisComputerAsync(default));
        devices = [Device(LocalId, active: false)];
        Assert.IsFalse(await service.BindThisComputerAsync(default));
        devices = [Device(LocalId, restricted: true)];
        Assert.IsFalse(await service.BindThisComputerAsync(default));
        devices = [Device(LocalId, type: "speaker")];
        Assert.IsFalse(await service.BindThisComputerAsync(default));
        devices = [Local, Device("remote", name: "Other", active: false)];
        Assert.IsTrue(await service.BindThisComputerAsync(default));
        var saved = Create(http).Connection!;
        Assert.AreEqual(LocalId, saved.DeviceId);
        Assert.AreEqual("rotated", WindowsDataProtector.Unprotect(saved.ProtectedRefreshToken));
    }

    [TestMethod]
    public async Task AllCommands_UseTheBoundActiveDeviceAndCorrectVerb()
    {
        Seed();
        bool playing = false;
        var commands = new List<string>();
        using var http = PlayerHttp(() => Json(new { device = Local, is_playing = playing }), r =>
        {
            Assert.AreEqual("Bearer token", r.Headers.Authorization!.ToString());
            var query = HttpUtility.ParseQueryString(r.RequestUri!.Query);
            Assert.AreEqual(LocalId, query["device_id"]);
            commands.Add(r.Method + " " + r.RequestUri.AbsolutePath);
            return new(HttpStatusCode.NoContent);
        });
        var service = Create(http);
        foreach (string action in new[] { "play", "pause", "previous", "next", "toggle" })
            Assert.AreEqual(true, await service.SendAsync(action, () => true));
        playing = true;
        Assert.AreEqual(true, await service.SendAsync("toggle", () => true));
        CollectionAssert.AreEqual(new[] { "PUT /v1/me/player/play", "PUT /v1/me/player/pause", "POST /v1/me/player/previous",
            "POST /v1/me/player/next", "PUT /v1/me/player/play", "PUT /v1/me/player/pause" }, commands);
    }

    [TestMethod]
    public async Task PlaybackChanges_CannotWriteToRemoteRestrictedInactiveOrNewlyDeselectedSource()
    {
        Seed();
        object device = Device("remote");
        bool selected = true, changeDuringRead = false;
        using var http = PlayerHttp(() =>
        {
            if (changeDuringRead) selected = false;
            return Json(new { device, is_playing = true });
        }, _ => throw new AssertFailedException("Unexpected write"));
        var service = Create(http);
        foreach (var other in new[] { Device("remote"), Device(LocalId, name: "Elsewhere"), Device(LocalId, type: "phone") })
        {
            device = other;
            Assert.AreEqual(false, await service.SendAsync("next", () => selected), "SMTC could remote-control that same device");
        }
        device = Device(null, active: false);
        Assert.AreEqual(false, await service.SendAsync("next", () => selected), "An inconclusive read cannot clear the known remote device");
        foreach (var other in new[] { Device(LocalId, restricted: true), Device(LocalId, active: false) })
        {
            device = other;
            Assert.IsNull(await service.SendAsync("next", () => selected));
        }
        device = Local;
        changeDuringRead = true;
        Assert.AreEqual(false, await service.SendAsync("next", () => selected));
    }

    [DataTestMethod]
    [DataRow(401, true)]
    [DataRow(403, true)]
    [DataRow(404, true)]
    [DataRow(429, true)]
    [DataRow(408, false)]
    [DataRow(500, false)]
    [DataRow(0, false)]
    public async Task AfterWrite_OnlyDefiniteRejectionsPermitSmtcFallback(int status, bool fallback)
    {
        Seed();
        int writes = 0, reads = 0;
        using var http = PlayerHttp(() =>
        {
            reads++;
            return Json(new { device = Local });
        }, _ =>
        {
            writes++;
            if (status == 0) throw new HttpRequestException("connection lost");
            return new((HttpStatusCode)status);
        });
        var service = Create(http);
        Assert.AreEqual(fallback ? (bool?)null : false, await service.SendAsync("next", () => true));
        if (status == 429) Assert.IsNull(await service.SendAsync("next", () => true));
        Assert.AreEqual(1, writes);
        Assert.AreEqual(1, reads);
    }

    [DataTestMethod]
    [DataRow(401)]
    [DataRow(429)]
    [DataRow(200)]
    public async Task Bug1455_FailedReauthorizationCannotStallOrRevokeExistingPlayback(int status)
    {
        Seed(scope: "user-read-playback-state user-modify-playback-state");
        var oldFile = File.ReadAllBytes(PathName);
        int refreshes = 0, skips = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new Handler(async request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/token")
            {
                var form = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync());
                if (form["grant_type"] == "refresh_token")
                {
                    Interlocked.Increment(ref refreshes);
                    return Json(new { access_token = "working", expires_in = 3600 });
                }
                entered.TrySetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(8));
                if (status != 200) return Json(new { error = "invalid_client" }, (HttpStatusCode)status);
                var html = new StringContent("<p>gateway</p>", Encoding.UTF8, "text/html");
                html.Headers.ContentType!.CharSet = "not-an-encoding";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = html };
            }
            Assert.AreEqual("working", request.Headers.Authorization?.Parameter);
            if (request.Method == HttpMethod.Get) return Json(new { device = Local });
            Assert.AreEqual("/v1/me/player/next", request.RequestUri.AbsolutePath);
            Interlocked.Increment(ref skips);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }));
        var transport = Create(http);
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        Task<HttpResponseMessage>? callback = null;
        using var coordinator = new SpotifyConnectionCoordinator(transport, url =>
        {
            var state = HttpUtility.ParseQueryString(new Uri(url).Query)["state"];
            callback = browser.GetAsync(SpotifyAuthorization.RedirectUri + "?state=" + state + "&code=reauth");
            return true;
        });
        var attempt = coordinator.ConnectAsync(ClientId);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
        var click = transport.SendAsync("next", () => true);
        bool timely;
        try { timely = await Task.WhenAny(click, Task.Delay(TimeSpan.FromSeconds(2))) == click; }
        finally { release.TrySetResult(); }
        var result = await attempt;
        using var reply = await callback!;
        var played = await click;
        Assert.IsTrue(timely, "A separate authorization must not block the playback queue.");
        Assert.AreEqual(SpotifyAuthStage.TokenExchange, result.LastFailureStage);
        Assert.AreEqual(status == 200 ? SpotifyAuthFailureKind.Unexpected : SpotifyAuthFailureKind.HttpError, result.LastFailure);
        Assert.IsTrue(result.IsBound && result.CanConnect);
        Assert.AreEqual(true, played);
        Assert.AreEqual(true, await transport.SendAsync("next", () => true));
        Assert.AreEqual(1, refreshes);
        Assert.AreEqual(2, skips);
        CollectionAssert.AreEqual(oldFile, File.ReadAllBytes(PathName));
    }

    [DataTestMethod]
    [DataRow(400, " INVALID_GRANT ")]
    [DataRow(400, "Invalid_Grant")]
    [DataRow(400, "invalid_grant ")]
    [DataRow(400, "server_error")]
    [DataRow(503, "invalid_grant")]
    public async Task Bug1453_OnlyAnExactRevocationCanRemoveASavedConnection(int status, string error)
    {
        Seed();
        var before = File.ReadAllBytes(PathName);
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.AreEqual("/api/token", request.RequestUri!.AbsolutePath);
            return Task.FromResult(Json(new { error }, (HttpStatusCode)status));
        }));
        var service = Create(http);
        Assert.IsNull(await service.SendAsync("previous", () => true));
        Assert.IsNotNull(service.Connection);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(PathName));
    }

    [TestMethod]
    public async Task ExpiredRefreshGrant_DisconnectsAndFallsBackBeforeAnyPlayerRequests()
    {
        Seed();
        using var http = new HttpClient(new Handler(r =>
        {
            Assert.AreEqual("/api/token", r.RequestUri!.AbsolutePath);
            return Task.FromResult(Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest));
        }));
        var service = Create(http);
        Assert.IsNull(await service.SendAsync("previous", () => true));
        Assert.IsNull(service.Connection);
        Assert.IsFalse(File.Exists(PathName));
    }

    [TestMethod]
    public async Task SocketClosedAfterReceivingNext_DoesNotReplayThePostOnAnotherConnection()
    {
        Seed();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port, posts = 0;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        async Task DropReplies()
        {
            try
            {
                while (true)
                {
                    using var socket = await listener.AcceptTcpClientAsync(stop.Token);
                    using var stream = socket.GetStream();
                    using var reader = new StreamReader(stream);
                    var line = await reader.ReadLineAsync(stop.Token);
                    Assert.AreEqual("POST /next HTTP/1.1", line);
                    while (!string.IsNullOrEmpty(await reader.ReadLineAsync(stop.Token))) { }
                    Interlocked.Increment(ref posts);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        var server = DropReplies();
        using var wire = new HttpMessageInvoker(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        using var http = new HttpClient(new Handler(async r =>
        {
            if (r.RequestUri!.AbsolutePath == "/api/token") return Json(new { access_token = "token", expires_in = 3600 });
            if (r.Method == HttpMethod.Get) return Json(new { device = Local });
            r.RequestUri = new Uri($"http://127.0.0.1:{port}/next");
            return await wire.SendAsync(r, stop.Token);
        }));
        try { Assert.AreEqual(false, await Create(http).SendAsync("next", () => true)); }
        finally
        {
            await stop.CancelAsync();
            await server;
        }
        Assert.AreEqual(1, posts);
    }

    private void Seed(string? device = LocalId, string? scope = null) =>
        new SpotifyConnectionStore(PathName).Save(new(ClientId, WindowsDataProtector.Protect("previous refresh")!, device, scope));

    private SpotifyTransport Create(HttpClient http) => new(http, new SpotifyConnectionStore(PathName), "TEST-PC");

    private static object Device(string? id, string name = "TEST-PC", string type = "Computer",
        bool active = true, bool restricted = false) => new { id, name, type, is_active = active, is_restricted = restricted };

    private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = JsonContent.Create(value) };

    private static HttpClient PlayerHttp(Func<HttpResponseMessage> playback, Func<HttpRequestMessage, HttpResponseMessage> write) =>
        new(new Handler(r => Task.FromResult(r.RequestUri!.AbsolutePath switch
        {
            "/api/token" => Json(new { access_token = "token", expires_in = 3600 }),
            "/v1/me/player" when HttpUtility.ParseQueryString(r.RequestUri.Query)["additional_types"] == "episode" => playback(),
            _ => write(r)
        })));

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
}
