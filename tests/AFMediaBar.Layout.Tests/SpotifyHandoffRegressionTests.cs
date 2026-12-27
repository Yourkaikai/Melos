using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Web;
using System.Windows.Threading;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

public sealed partial class SpotifyTransportTests
{
    [STATestMethod]
    public void Bug970_AudioHandoffJoinsThePendingDispatcherScanAndTimesOutSafely()
    {
        var ui = Dispatcher.CurrentDispatcher;
        using var release = new ManualResetEventSlim();
        int scans = 0;
        using var probe = new PlayerPresenceProbe<IReadOnlyCollection<string>>(ui, () =>
        {
            Interlocked.Increment(ref scans);
            release.Wait(TimeSpan.FromSeconds(3));
            return ["Spotify"];
        });
        Assert.IsNull(probe.Read(null));
        var timeout = MediaSessionSelectionService.AwaitSpotifyAudioAsync(probe, TimeSpan.FromMilliseconds(25));
        Assert.IsFalse(TestTrayDocking.Pump(timeout));
        var pending = MediaSessionSelectionService.AwaitSpotifyAudioAsync(probe, TimeSpan.FromSeconds(2));
        Assert.IsFalse(pending.IsCompleted);
        release.Set();
        Assert.IsTrue(TestTrayDocking.Pump(pending));
        Assert.IsTrue(TestTrayDocking.Pump(MediaSessionSelectionService.AwaitSpotifyAudioAsync(probe, TimeSpan.Zero)));
        Assert.AreEqual(1, scans);
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Bug971_PodcastAndLocalFilesUseOnlyTheMatchingDesktopSession(bool episode)
    {
        Seed();
        var song = Song with { IsPlaying = true };
        var type = episode ? "episode" : "track";
        string title = song.Title;
        object device = Local;
        bool block = false;
        using var http = PlayerHttp(() => Json(new
        {
            device, is_playing = true, currently_playing_type = type,
            item = new { type, is_local = !episode, uri = episode ? "spotify:episode:123" : "spotify:local:123",
                name = title, duration_ms = 180000 },
            actions = new { disallows = new { skipping_next = block, seeking = block } }
        }), _ => throw new AssertFailedException("Unexpected Connect write"));
        var service = Create(http);
        Task<bool?> Skip() => service.SendAsync("next", () => true, song, preferWindows: true);
        Task<bool?> Seek() => service.SeekAsync(song, 45, () => true);
        Assert.IsNull(await Skip());
        Assert.IsNull(await Seek());
        Assert.IsNull(await service.ReadTrackAsync(song));
        block = true;
        Assert.AreEqual(false, await Skip());
        Assert.AreEqual(false, await Seek());
        block = false;
        title = "Other";
        Assert.AreEqual(false, await Skip());
        Assert.AreEqual(false, await Seek());
        title = song.Title;
        device = Device(LocalId, restricted: true);
        Assert.IsNull(await Skip());
        Assert.IsNull(await Seek());
        device = Device("phone");
        Assert.AreEqual(false, await Skip());
        Assert.AreEqual(false, await Seek());
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Bug971_RateLimitOrOfflineRequiresFreshLocalEvidenceAndNeverResends(bool limited)
    {
        Seed();
        var song = Song with { IsPlaying = true };
        bool audible = false, selected = true;
        int reads = 0;
        using var http = PlayerHttp(() =>
        {
            reads++;
            if (limited) return new(HttpStatusCode.TooManyRequests);
            throw new HttpRequestException("offline");
        }, _ => throw new AssertFailedException("Unexpected Connect write"));
        var service = Create(http);
        Task<bool> Audio() => Task.FromResult(audible);
        Task<bool?> Skip() => service.SendAsync("next", () => selected, song, preferWindows: true, audibleHere: Audio);
        Task<bool?> Seek() => service.SeekAsync(song, 45, () => selected, audibleHere: Audio);
        Assert.AreEqual(false, await Skip());
        Assert.AreEqual(false, await Seek());
        audible = true;
        Assert.IsNull(await Skip());
        Assert.IsNull(await Seek());
        Assert.AreEqual(false, await service.SendAsync("next", () => selected, song,
            preferWindows: true, audibleHere: () => { selected = false; return Audio(); }));
        Assert.AreEqual(limited ? 1 : 5, reads);
    }

    [DataTestMethod]
    [DataRow(429)]
    [DataRow(503)]
    public async Task Bug1040_OfflineResumeStillRequiresTheSelectedDesktop(int status)
    {
        Seed();
        using var http = PlayerHttp(() => new((HttpStatusCode)status), _ => throw new AssertFailedException());
        var service = Create(http);
        Assert.IsNull(await service.SendAsync("play", () => true, Song, preferWindows: true));
        Assert.IsNull(await service.SendAsync("toggle", () => true, Song, preferWindows: true));
        Assert.AreEqual(false, await service.SendAsync("next", () => true, Song, preferWindows: true));
        Assert.AreEqual(false, await service.SendAsync("play", () => false, Song, preferWindows: true));
        Assert.IsNull(await service.SeekAsync(Song with { IsPlaying = true }, 5, () => true, audibleHere: () => Task.FromResult(true)));
    }

    [TestMethod]
    public async Task Bug1041_UnreadableGrantDoesNotPinTransportOrDeleteTheFile()
    {
        new SpotifyConnectionStore(PathName).Save(new(ClientId, "dpapi:v1:bad", LocalId));
        using var http = new HttpClient(new Handler(_ => throw new AssertFailedException()));
        var service = Create(http);
        Assert.IsNull(service.Connection);
        Assert.IsNull(await service.SendAsync("toggle", () => true, Song, preferWindows: true));
        Assert.IsTrue(File.Exists(PathName));
    }

    [TestMethod]
    public async Task Bug971_KnownRemoteSurvivesCooldownEvenWhenDesktopProcessIsActive()
    {
        Seed();
        var song = Song with { IsPlaying = true };
        int reads = 0;
        using var http = PlayerHttp(() => ++reads == 1
            ? new PlayerState { Device = Device("phone") }.Read()
            : new(HttpStatusCode.TooManyRequests), _ => throw new AssertFailedException("Unexpected Connect write"));
        var service = Create(http);
        Task<bool> Audio() => Task.FromResult(true);
        Task<bool?> Skip() => service.SendAsync("pause", () => true, song, preferWindows: true, audibleHere: Audio);
        Assert.AreEqual(false, await Skip());
        Assert.AreEqual(false, await Skip());
        Assert.AreEqual(false, await service.SeekAsync(song, 45, () => true, audibleHere: Audio));
        Assert.AreEqual(2, reads);
    }

    [TestMethod]
    public async Task Bug974_ShortIdleAndTransientFailuresCannotInstallNegativeTrackCache()
    {
        Seed();
        int reads = 0;
        using var http = PlayerHttp(() => ++reads switch
        {
            1 => new(HttpStatusCode.NoContent),
            2 => new PlayerState().Read(),
            3 => new(HttpStatusCode.ServiceUnavailable),
            _ => new PlayerState { Device = Device("phone") }.Read()
        }, _ => throw new AssertFailedException("Unexpected Connect write"));
        var service = Create(http);
        Assert.IsNull(await service.ReadTrackAsync(Song));
        var track = await service.ReadTrackAsync(Song);
        Assert.IsNotNull(track);
        Assert.AreEqual(false, await service.SeekAsync(Song, 15, () => true, track));
        Assert.IsTrue(service.HasLocalPlayback(Song, "next", track));
        Assert.AreSame(track, await service.ReadTrackAsync(Song));
        Assert.AreEqual(3, reads);
        Assert.AreEqual(false, await service.SeekAsync(Song, 15, () => true, track));
        Assert.IsFalse(service.HasLocalPlayback(Song, "next", track));
        Assert.IsNull(await service.ReadTrackAsync(Song));
        Assert.AreEqual(5, reads);
    }

    [TestMethod]
    public async Task Bug975_AnIdleBrowserPreconnectionDoesNotDelayTheRealRedirect()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        using var idle = new TcpClient();
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        Task<HttpResponseMessage>? browserResponse = null;
        var result = await SpotifyAuthorization.AuthorizeAsync(ClientId, cancellation.Token, url =>
        {
            var state = HttpUtility.ParseQueryString(new Uri(url).Query)["state"];
            idle.Connect(IPAddress.Loopback, new Uri(SpotifyAuthorization.RedirectUri).Port);
            browserResponse = browser.GetAsync(SpotifyAuthorization.RedirectUri + "?state=" + state + "&code=accepted", cancellation.Token);
            return true;
        });
        using var response = await browserResponse!;
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("accepted", result.Code);
    }

    [TestMethod]
    public void Bug975_ConnectionStoreRejectsOversizedInputAndRetainsThePreviousValidFile()
    {
        Seed();
        var store = new SpotifyConnectionStore(PathName);
        var original = store.Load();
        Assert.IsNotNull(original);
        try
        {
            store.Save(original with { Scope = new string('a', 70_000) });
            Assert.Fail("Oversized connection should be rejected.");
        }
        catch (IOException) { }
        Assert.AreEqual(original, store.Load());
        File.AppendAllText(PathName, new string(' ', 70_000));
        Assert.IsNull(store.Load());
    }
}
