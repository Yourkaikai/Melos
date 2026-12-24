using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Web;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

public sealed partial class SpotifyTransportTests
{
    private const string TrackUri = "spotify:track:1234567890ABCDEFGHIJKL";
    private static MediaSnapshot Song => MediaSnapshot.Disconnected with
    {
        IsConnected = true, SourceId = "Spotify.exe", Title = "Example", Artist = "One, Two", Duration = 180
    };

    private sealed class PlayerState
    {
        public string Uri = TrackUri, Type = "track", PlayingType = "track", Name = "Example", Repeat = "off";
        public string[] Artists = ["One", "Two"];
        public object Device = Local, Actions = new { };
        public bool Shuffle;
        public int Position = 21000;
        public HttpResponseMessage Read() => Json(new
        {
            device = Device, is_playing = true, repeat_state = Repeat, shuffle_state = Shuffle, progress_ms = Position,
            currently_playing_type = PlayingType, actions = Actions,
            item = new { type = Type, uri = Uri, name = Name, duration_ms = 180000, artists = Artists.Select(name => new { name }) }
        });
    }

    [TestMethod]
    public async Task Bug708_LocalModeFollowsWindowsAndRejectsAReplacedTrack()
    {
        Seed();
        var player = new PlayerState();
        using var http = PlayerHttp(player.Read, _ => throw new AssertFailedException("Unexpected write"));
        var service = Create(http);
        var track = await service.ReadTrackAsync(Song);
        Assert.IsNotNull(track);
        Assert.AreEqual(MediaRepeatMode.ShuffleOne, service.LocalModeTarget(Song, track, MediaRepeatMode.One));
        Assert.IsNull(service.LocalModeTarget(Song with { Title = "Different" }, track, MediaRepeatMode.One));
    }

    [TestMethod]
    [DataRow(177.0, true)]
    [DataRow(176.0, false)]
    [DataRow(183.0, false)]
    public async Task Bug704_DesktopClockCanOmitThreeSecondsFromTheSameTrack(double duration, bool accepted)
    {
        Seed();
        int writes = 0;
        using var http = PlayerHttp(new PlayerState().Read, request =>
        {
            Assert.AreEqual("/v1/me/player/next", request.RequestUri!.AbsolutePath);
            writes++;
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        var snapshot = Song with { Duration = duration, Artist = "One" };
        Assert.AreEqual(accepted, await Create(http).SendAsync("next", () => true, snapshot));
        Assert.AreEqual(accepted ? 1 : 0, writes);
    }

    [TestMethod]
    [DataRow("zh-CN", 1)]
    [DataRow("en-US", 2)]
    public async Task Bug689_ChineseArtistSupportsTransportAndVerifiedLibraryOnTheSameRecording(string language, int reads)
    {
        Seed(scope: SpotifyAuthorization.Scope);
        var song = Song with { Title = "音樂", Artist = "陳僖儀" };
        var player = new PlayerState { Name = song.Title };
        var commands = new List<string>();
        var languages = new List<string>();
        bool liked = false;
        using var http = new HttpClient(new Handler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/me/player")
            {
                var header = request.Headers.AcceptLanguage.ToString();
                languages.Add(header);
                player.Artists = [header == "zh-CN" ? song.Artist : "Sita Chan"];
                return Task.FromResult(player.Read());
            }
            Assert.AreEqual(0, request.Headers.AcceptLanguage.Count);
            if (path == "/api/token") return Task.FromResult(Json(new { access_token = "token", expires_in = 3600 }));
            if (path.StartsWith("/v1/me/library", StringComparison.Ordinal))
            {
                Assert.AreEqual(TrackUri, HttpUtility.ParseQueryString(request.RequestUri.Query)["uris"]);
                if (request.Method == HttpMethod.Get) return Task.FromResult(Json(new[] { liked }));
                Assert.AreEqual(HttpMethod.Put, request.Method);
                liked = true;
            }
            else
            {
                Assert.AreEqual(LocalId, HttpUtility.ParseQueryString(request.RequestUri.Query)["device_id"]);
                commands.Add(path);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        }));
        var service = new SpotifyTransport(http, new SpotifyConnectionStore(PathName), "TEST-PC", language);
        var track = await service.ReadTrackAsync(song);
        Assert.IsNotNull(track);
        Assert.AreEqual(reads, languages.Count);
        Assert.AreEqual(language, languages[0]);
        Assert.AreEqual(false, await service.ReadFavoriteAsync(song, track));
        Assert.AreEqual(true, await service.SetFavoriteAsync(song, track, true, () => true));
        foreach (var action in new[] { "pause", "play", "previous", "next" })
            Assert.AreEqual(true, await service.SendAsync(action, () => true, song, track));
        CollectionAssert.AreEqual(new[] { "/v1/me/player/pause", "/v1/me/player/play", "/v1/me/player/previous", "/v1/me/player/next" }, commands);
        Assert.IsTrue(languages.Skip(1).All(l => l == "zh-CN"));
    }

    [TestMethod]
    [DataRow("play")]
    [DataRow("toggle")]
    public async Task Bug689_IdleResumeWithDisplayedSongCanUseWindowsButNeverAStaleOrKnownRemoteSession(string action)
    {
        Seed();
        var paused = Song with { IsPlaying = false };
        bool selected = true;
        Func<HttpResponseMessage> read = () => new(HttpStatusCode.NoContent);
        using var http = PlayerHttp(() => read(), _ => throw new AssertFailedException("Unexpected Connect write"));
        var service = Create(http);
        Task<bool?> Resume() => service.SendAsync(action, () => selected, paused);
        Assert.IsNull(await Resume());
        read = () => new PlayerState { Device = Device(LocalId, active: false) }.Read();
        Assert.IsNull(await Resume());
        read = () => new PlayerState { Device = Device("phone") }.Read();
        Assert.AreEqual(false, await Resume());
        read = () => new(HttpStatusCode.NoContent);
        Assert.AreEqual(false, await Resume());
        read = () => new PlayerState { Device = Device(LocalId, restricted: true) }.Read();
        Assert.IsNull(await Resume());
        read = () => { selected = false; return new(HttpStatusCode.NoContent); };
        Assert.AreEqual(false, await Resume());
    }

    [TestMethod]
    [DataRow("track")]
    [DataRow("device")]
    [DataRow("idle")]
    [DataRow("selection")]
    [DataRow("unmatched")]
    public async Task Bug689_LanguageRetryCannotApproveAnotherRecordingOrAnUnverifiedDesktop(string change)
    {
        Seed();
        var song = Song with { Artist = "王菲" };
        var player = new PlayerState { Artists = ["Faye Wong"] };
        int reads = 0;
        bool selected = true;
        using var http = PlayerHttp(() =>
        {
            if (++reads == 2)
            {
                if (change != "unmatched") player.Artists = [song.Artist];
                if (change == "track") player.Uri = "spotify:track:1234567890ABCDEFGHIJKM";
                if (change == "device") player.Device = Device("other");
                if (change == "idle") return new(HttpStatusCode.NoContent);
                if (change == "selection") selected = false;
            }
            return player.Read();
        }, _ => throw new AssertFailedException("No write after an inconclusive second read"));
        var service = new SpotifyTransport(http, new SpotifyConnectionStore(PathName), "TEST-PC", "en-US");
        Assert.AreEqual(false, await service.SendAsync("play", () => selected, song));
        Assert.AreEqual(2, reads);
    }

    [TestMethod]
    public async Task Bug689_LocalizedTitleRetryUsesOneReadAfterRefreshAndKeepsSeekAndRepeatOnTheSameUri()
    {
        Seed();
        var player = new PlayerState { Name = "中文歌名" };
        int grants = 0, writes = 0;
        var languages = new List<string>();
        using var http = new HttpClient(new Handler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/token") return Task.FromResult(Json(new { access_token = "token" + ++grants, expires_in = 3600 }));
            if (path == "/v1/me/player")
            {
                languages.Add(request.Headers.AcceptLanguage.ToString());
                if (languages.Count == 1) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
                Assert.AreEqual("token2", request.Headers.Authorization!.Parameter);
                if (languages[^1] != "zh-CN") player.Name = Song.Title;
                return Task.FromResult(player.Read());
            }
            Assert.AreEqual(LocalId, HttpUtility.ParseQueryString(request.RequestUri.Query)["device_id"]);
            if (path == "/v1/me/player/seek") player.Position = 30000;
            else if (path == "/v1/me/player/repeat") player.Repeat = "context";
            else Assert.Fail(path);
            writes++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        }));
        var service = new SpotifyTransport(http, new SpotifyConnectionStore(PathName), "TEST-PC", "zh-CN");
        var track = await service.ReadTrackAsync(Song);
        Assert.IsNotNull(track);
        Assert.AreEqual(2, grants);
        Assert.AreEqual(3, languages.Count);
        Assert.AreEqual(true, await service.SeekAsync(Song, 30, () => true, track));
        Assert.AreEqual(MediaRepeatMode.All, (await service.CycleModeAsync(Song, track, () => true))?.Mode);
        Assert.AreEqual(2, writes);
        Assert.IsTrue(languages.Skip(2).All(string.IsNullOrEmpty));
    }

    [TestMethod]
    public async Task Bug689_RestrictedDesktopKeepsOnlyEnabledSystemButtonsAndRejectsStaleAndUnconfirmedActions()
    {
        Seed();
        var player = new PlayerState { Device = Device(LocalId, restricted: true) };
        var song = Song with { CanPlayPause = true, CanSkipNext = true, CanSkipPrevious = false };
        Func<HttpResponseMessage> read = player.Read;
        int writes = 0;
        using var http = PlayerHttp(() => read(), _ => { writes++; throw new HttpRequestException("reply lost"); });
        var service = Create(http);
        var track = await service.ReadTrackAsync(song);
        Assert.IsNotNull(track);
        Assert.IsTrue(track.CanPlayPause && track.CanSkipNext && !track.CanSkipPrevious);
        Assert.IsNull(await service.SendAsync("pause", () => true, song, track));
        player.Actions = new { disallows = new { skipping_next = true } };
        Assert.AreEqual(false, await service.SendAsync("next", () => true, song, track));
        player.Actions = new { };
        player.Device = Local;
        Assert.AreEqual(false, await service.SendAsync("next", () => true, song, track));
        Assert.AreEqual(1, writes);
        player.Device = Device(LocalId, active: false);
        player.Uri = "spotify:track:1234567890ABCDEFGHIJKM";
        Assert.AreEqual(false, await service.SendAsync("play", () => true, song, track));
        foreach (var status in new[] { HttpStatusCode.NoContent, HttpStatusCode.Forbidden, HttpStatusCode.ServiceUnavailable })
        {
            read = () => new(status);
            Assert.AreEqual(false, await service.SendAsync("next", () => true, song, track));
        }
        Assert.AreEqual(1, writes);
    }

    [TestMethod]
    [DataRow("next", false, true)]
    [DataRow("pause", false, true)]
    [DataRow("next", true, false)]
    public async Task Bug562_Preflight401RefreshesOnceAndRechecksDeviceBeforeAnyWrite(
        string action, bool remote, bool accepted)
    {
        Seed();
        var player = new PlayerState { Device = remote ? Device("other") : Local };
        int reads = 0, grants = 0, writes = 0;
        using var http = new HttpClient(new Handler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/token")
                return Task.FromResult(Json(new { access_token = "token" + ++grants, expires_in = 3600 }));
            if (path == "/v1/me/player")
                return Task.FromResult(++reads == 1 ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : player.Read());
            Assert.AreEqual("/v1/me/player/" + action, path);
            Assert.AreEqual("token2", request.Headers.Authorization!.Parameter);
            writes++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        }));
        Assert.AreEqual(accepted, await Create(http).SendAsync(action, () => true, Song));
        Assert.AreEqual(2, grants);
        Assert.AreEqual(2, reads);
        Assert.AreEqual(accepted ? 1 : 0, writes);
    }

    [TestMethod]
    public async Task Bug562_SecondUnauthorizedReadStopsWithoutSendingOrFallingBack()
    {
        Seed();
        int reads = 0;
        using var http = PlayerHttp(() => { reads++; return new(HttpStatusCode.Unauthorized); },
            _ => throw new AssertFailedException("No verified playback"));
        Assert.AreEqual(false, await Create(http).SendAsync("next", () => true, Song));
        Assert.AreEqual(2, reads);
    }

    [TestMethod]
    public async Task LibraryCommands_UseThePlayingUriAndVerifiedState_AfterSuccessAndRejection()
    {
        Seed(scope: SpotifyAuthorization.Scope);
        var player = new PlayerState();
        bool liked = false, denied = false;
        int reads = 0, contains = 0;
        var writes = new List<HttpMethod>();
        using var http = PlayerHttp(() => { reads++; return player.Read(); }, r =>
        {
            Assert.AreEqual(TrackUri, HttpUtility.ParseQueryString(r.RequestUri!.Query)["uris"]);
            if (r.Method == HttpMethod.Get)
            {
                Assert.AreEqual("/v1/me/library/contains", r.RequestUri.AbsolutePath);
                contains++;
                return Json(new[] { liked });
            }
            Assert.AreEqual("/v1/me/library", r.RequestUri.AbsolutePath);
            writes.Add(r.Method);
            if (denied) return new(HttpStatusCode.Forbidden);
            liked = r.Method == HttpMethod.Put;
            return new(HttpStatusCode.OK);
        });
        var service = Create(http);
        var track = (await service.ReadTrackAsync(Song))!;
        Assert.AreEqual(TrackUri, track.Uri);
        var cached = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => service.ReadTrackAsync(Song)));
        Assert.IsTrue(cached.All(t => t?.ObservedAt == track.ObservedAt));
        Assert.AreEqual(false, await service.ReadFavoriteAsync(Song, track));
        Assert.AreEqual(false, await service.ReadFavoriteAsync(Song, track));
        Assert.AreEqual(1, reads);
        Assert.AreEqual(1, contains);
        Assert.AreEqual(true, await service.SetFavoriteAsync(Song, track, true, () => true));
        denied = true;
        Assert.AreEqual(true, await service.SetFavoriteAsync(Song, track, false, () => true));
        denied = false;
        Assert.AreEqual(false, await service.SetFavoriteAsync(Song, track, false, () => true));
        Assert.AreEqual(4, contains);
        CollectionAssert.AreEqual(new[] { HttpMethod.Put, HttpMethod.Delete, HttpMethod.Delete }, writes);
    }

    [TestMethod]
    public async Task AllSixModes_CycleUsingOneTargetedWriteAndReadbackPerClick()
    {
        Seed(); // Existing playback-only grants can use mode and seek, without granting library access.
        var player = new PlayerState();
        int writes = 0;
        using var http = PlayerHttp(player.Read, r =>
        {
            Assert.AreEqual(HttpMethod.Put, r.Method);
            var query = HttpUtility.ParseQueryString(r.RequestUri!.Query);
            Assert.AreEqual(LocalId, query["device_id"]);
            if (r.RequestUri.AbsolutePath == "/v1/me/player/shuffle") player.Shuffle = query["state"] == "true";
            else
            {
                Assert.AreEqual("/v1/me/player/repeat", r.RequestUri.AbsolutePath);
                player.Repeat = query["state"]!;
            }
            writes++;
            return new(HttpStatusCode.NoContent);
        });
        var service = Create(http);
        Assert.IsFalse(service.Connection!.HasLibraryScopes);
        var track = (await service.ReadTrackAsync(Song))!;
        Assert.IsNull(await service.ReadFavoriteAsync(Song, track));
        Assert.IsNull(await service.SetFavoriteAsync(Song, track, true, () => true));
        foreach (var expected in new[] { MediaRepeatMode.All, MediaRepeatMode.One, MediaRepeatMode.ShuffleOne,
            MediaRepeatMode.ShuffleAll, MediaRepeatMode.Shuffle, MediaRepeatMode.Off })
        {
            track = (await service.CycleModeAsync(Song, track, () => true))!;
            Assert.AreEqual(expected, track.Mode);
            Assert.IsTrue(track.CanChangeMode);
        }
        Assert.AreEqual(6, writes);
    }

    [TestMethod]
    public async Task StaleClick_RejectsNewUriIncludingSameTitleAndArtistBeforeAnyWrite()
    {
        Seed(scope: SpotifyAuthorization.Scope);
        var player = new PlayerState();
        using var http = PlayerHttp(player.Read, _ => throw new AssertFailedException("Unexpected command or library lookup"));
        var service = Create(http);
        var seen = (await service.ReadTrackAsync(Song))!;
        var setters = new Action[]
        {
            () => player.Uri = "spotify:track:1234567890ABCDEFGHIJKM",
            () => { player.Uri = TrackUri; player.Artists = ["Someone else"]; },
            () => { player.Artists = ["One", "Two"]; player.Name = "A different track"; },
            () => { player.Name = "Example"; player.PlayingType = "ad"; },
            () => { player.PlayingType = "track"; player.Type = "episode"; },
            () => { player.Type = "track"; player.Device = Device("remote"); },
            () => { player.Device = Local; player.Uri = "spotify:local:123"; }
        };
        foreach (var change in setters)
        {
            change();
            Assert.IsNull(await service.SetFavoriteAsync(Song, seen, true, () => true));
            Assert.IsNull(await service.CycleModeAsync(Song, seen, () => true));
            Assert.AreEqual(false, await service.SeekAsync(Song, 20, () => true, seen));
            Assert.AreEqual(false, await service.SendAsync("next", () => true, Song, seen));
        }
    }

    [TestMethod]
    public async Task Bug705_LocalSkipRequiresVerifiedDeviceAndHonorsRestrictionsAcrossTrackChanges()
    {
        Seed();
        var player = new PlayerState { Actions = new { disallows = new { skipping_prev = true } } };
        using var http = PlayerHttp(player.Read, _ => throw new AssertFailedException("Unexpected write"));
        var service = Create(http);
        Assert.IsFalse(service.CanControlLocally("next", null, Song));
        var track = await service.ReadTrackAsync(Song);
        Assert.IsNotNull(track);
        Assert.IsTrue(service.CanControlLocally("next", track, Song));
        Assert.IsFalse(service.CanControlLocally("previous", null, Song));
        Assert.IsFalse(service.CanControlLocally("pause", track, Song with { IsPlaying = false }));
        player.Device = Device("remote", name: "Other");
        Assert.IsNull(await service.ReadTrackAsync(Song with { Title = "Other" }));
        Assert.IsFalse(service.CanControlLocally("next", track, Song));
    }

    [TestMethod]
    [DataRow("before-query")]
    [DataRow("pending")]
    [DataRow("timeout")]
    [DataRow("offline")]
    [DataRow("late-a")]
    [DataRow("503")]
    [DataRow("phone")]
    [DataRow("idle-b")]
    public async Task Bug718_OnlyTheDisplayedTrackCanUseItsOwnIdleRead(string scenario)
    {
        Seed();
        var a = Song with { IsPlaying = false };
        var b = a with { Title = "Another song" };
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;
        using var http = new HttpClient(new Handler(r =>
        {
            if (r.RequestUri!.AbsolutePath == "/api/token")
                return Task.FromResult(Json(new { access_token = "token", expires_in = 3600 }));
            Assert.AreEqual(HttpMethod.Get, r.Method);
            Assert.AreEqual("/v1/me/player", r.RequestUri.AbsolutePath);
            if (++reads == 1 && scenario != "late-a")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            return scenario switch
            {
                "timeout" => Task.FromException<HttpResponseMessage>(new TaskCanceledException()),
                "offline" => Task.FromException<HttpResponseMessage>(new HttpRequestException()),
                "503" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)),
                "phone" => Task.FromResult(new PlayerState { Device = Device("other", "Phone", "Smartphone") }.Read()),
                "idle-b" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)),
                _ => pending.Task
            };
        }));
        var service = Create(http);
        var first = service.ReadTrackAsync(a);
        if (scenario == "late-a")
        {
            Assert.IsFalse(service.CanResumeLocally(null, b, out _));
            pending.SetResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        }
        Assert.IsNull(await first);
        if (scenario != "late-a") Assert.IsTrue(service.CanResumeLocally(null, a, out _));
        if (scenario is not ("before-query" or "late-a"))
        {
            var second = service.ReadTrackAsync(b);
            Assert.AreEqual(2, reads);
            if (scenario == "pending")
            {
                bool allowed = service.CanResumeLocally(null, b, out var pendingReason);
                pending.SetResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                await second;
                Assert.IsFalse(allowed, pendingReason);
            }
            Assert.IsNull(await second);
        }
        bool resume = service.CanResumeLocally(null, b, out var reason);
        Assert.AreEqual(scenario == "idle-b", resume, reason);
    }

    [TestMethod]
    public async Task Bug710_IdleResumeAllowsMissingPlayerButRetainsRemoteEvidence()
    {
        Seed();
        var player = new PlayerState();
        bool idle = false;
        using var http = PlayerHttp(() => idle ? new HttpResponseMessage(HttpStatusCode.NoContent) : player.Read(),
            _ => throw new AssertFailedException("Unexpected write"));
        var service = Create(http);
        var track = await service.ReadTrackAsync(Song);
        Assert.IsNotNull(track);
        var paused = Song with { IsPlaying = false, Duration = 177 };
        idle = true;
        Assert.IsNull(await service.SendAsync("play", () => true, paused, track));
        Assert.IsTrue(service.CanResumeLocally(track, paused, out _));
        Assert.IsFalse(service.CanControlLocally("seek", track, paused));
        idle = false;
        player.Device = Device("other", name: "Remote");
        await service.SendAsync("play", () => true, paused, track);
        idle = true;
        await service.SendAsync("play", () => true, paused, track);
        Assert.IsFalse(service.CanResumeLocally(null, paused, out _));
    }

    [TestMethod]
    [DataRow(240d, false, false)]
    [DataRow(240d, true, false)]
    [DataRow(177d, false, true)]
    [DataRow(183d, false, true)]
    [DataRow(0d, false, true)]
    public async Task Bug721_IdleAndReadCacheDistinguishSameNameEditions(double duration, bool late, bool compatible)
    {
        Seed();
        var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;
        using var http = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/token")
                return Task.FromResult(Json(new { access_token = "token", expires_in = 3600 }));
            Assert.AreEqual(HttpMethod.Get, request.Method);
            if (++reads > 1)
                return Task.FromResult(new PlayerState { Device = Device("other", "Phone", "Smartphone") }.Read());
            started.SetResult();
            return reply.Task;
        }));
        var service = Create(http);
        var b = Song with { Duration = duration };
        var a = service.ReadTrackAsync(Song);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (late) Assert.IsFalse(service.CanResumeLocally(null, b, out _));
        reply.SetResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        Assert.IsNull(await a);
        Assert.IsTrue(service.CanResumeLocally(null, Song, out _));
        bool idle = service.CanResumeLocally(null, b, out _);
        Assert.IsNull(await service.ReadTrackAsync(b));
        Assert.AreEqual(compatible ? 1 : 2, reads, "A distinct edition must query the device again.");
        Assert.AreEqual(compatible, idle, "An idle response belongs only to a compatible recording.");
        Assert.AreEqual(compatible, service.CanResumeLocally(null, b, out var reason));
        if (!compatible) Assert.AreEqual("known-remote", reason);
    }

    [TestMethod]
    public async Task Bug718_SameSongNeedsFreshEvidenceAfterFailedRecheckOrDisconnect()
    {
        Seed();
        bool fail = false;
        using var http = PlayerHttp(() => fail ? throw new HttpRequestException() : new(HttpStatusCode.NoContent),
            _ => throw new AssertFailedException("Unexpected write"));
        var service = Create(http);
        var a = Song with { IsPlaying = false };
        await service.ReadTrackAsync(a);
        Assert.IsTrue(service.CanResumeLocally(null, a with { Position = 90 }, out _));
        Assert.IsFalse(service.CanResumeLocally(null, a with { Artist = "Another artist" }, out _));
        fail = true;
        await service.SendAsync("play", () => true, a);
        Assert.IsFalse(service.CanResumeLocally(null, a, out _));
        fail = false;
        await service.SendAsync("play", () => true, a);
        Assert.IsTrue(service.CanResumeLocally(null, a, out _));
        await service.DisconnectAsync();
        Assert.IsFalse(service.CanResumeLocally(null, a, out _));
    }

    [TestMethod]
    public async Task Bug718_RebindingEvenTheSameDesktopRevokesItsIdleConfirmation()
    {
        Seed();
        using var http = PlayerHttp(() => new(HttpStatusCode.NoContent), request =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            Assert.AreEqual("/v1/me/player/devices", request.RequestUri!.AbsolutePath);
            return Json(new { devices = new[] { Local } });
        });
        var service = Create(http);
        await service.ReadTrackAsync(Song);
        Assert.IsTrue(service.CanResumeLocally(null, Song, out _));
        Assert.AreEqual(SpotifyTransport.BindingResult.Bound, await service.BindThisComputerAsync(default));
        Assert.IsFalse(service.CanResumeLocally(null, Song, out _));
    }

    [TestMethod]
    public async Task Bug710_InactiveDesktopCanResumeUnlessRestricted()
    {
        Seed();
        var player = new PlayerState { Device = Device(LocalId, active: false) };
        using var http = PlayerHttp(player.Read, _ => throw new AssertFailedException("Unexpected write"));
        var service = Create(http);
        await service.ReadTrackAsync(Song);
        Assert.IsTrue(service.CanResumeLocally(null, Song, out _));
        player.Device = Device(LocalId, active: false, restricted: true);
        await service.ReadTrackAsync(Song with { Title = "Other" });
        Assert.IsFalse(service.CanResumeLocally(null, Song, out _));
    }

    [TestMethod]
    public async Task Bug706_LocalPauseAndResumeFollowWindowsWhileConnectStillReportsPlaying()
    {
        Seed();
        var player = new PlayerState { Actions = new { disallows = new { resuming = true } } };
        using var http = PlayerHttp(player.Read, _ => throw new AssertFailedException("Unexpected write"));
        var service = Create(http);
        var track = await service.ReadTrackAsync(Song);
        Assert.IsNotNull(track);
        var paused = Song with { IsPlaying = false, Duration = 180 };
        Assert.IsTrue(service.CanControlLocally("pause", track, Song with { IsPlaying = true, Duration = 177 }));
        Assert.IsTrue(service.CanControlLocally("play", track, paused));
        Assert.IsFalse(service.CanControlLocally("play", track, paused with { Title = "Other" }));
        player.Device = Device("other", name: "Remote");
        await service.ReadTrackAsync(paused with { Title = "Other" });
        Assert.IsFalse(service.CanControlLocally("play", track, paused));
    }

    [TestMethod]
    public async Task Bug707_LocalSeekRequiresTheSameSeekableRecordingEvenWhenPaused()
    {
        Seed();
        var player = new PlayerState();
        using var http = PlayerHttp(player.Read, _ => throw new AssertFailedException("Unexpected write"));
        var service = Create(http);
        var paused = Song with { IsPlaying = false };
        Assert.IsFalse(service.CanControlLocally("seek", null, paused));
        var track = await service.ReadTrackAsync(paused);
        Assert.IsNotNull(track);
        Assert.IsTrue(service.CanControlLocally("seek", track, paused));
        var gap = TimeSpan.FromMilliseconds(200);
        Assert.IsTrue(track.ContinuesLocalSeek(track, gap));
        Assert.IsFalse(track.ContinuesLocalSeek(track, TimeSpan.FromSeconds(1)));
        Assert.IsFalse(track.ContinuesLocalSeek(track with { Uri = "different" }, gap));
        Assert.IsFalse(track.ContinuesLocalSeek(track with { DeviceId = "remote" }, gap));
        Assert.IsFalse(track.ContinuesLocalSeek(track with { ConnectionGeneration = track.ConnectionGeneration + 1 }, gap));
        Assert.IsTrue(service.CanControlLocally("seek", track, paused with { IsPlaying = true, Duration = 177 }));
        Assert.IsFalse(service.CanControlLocally("seek", track, paused with { Artist = "Other" }));
        player.Actions = new { disallows = new { seeking = true } };
        await service.ReadTrackAsync(paused with { Artist = "One" });
        Assert.IsFalse(service.CanControlLocally("seek", track, paused));
    }

    [TestMethod]
    public async Task SeekBoundsAndCapabilityRestrictions_UseActualPositionAndTheBoundDevice()
    {
        Seed();
        var player = new PlayerState();
        int writes = 0;
        using var http = PlayerHttp(player.Read, r =>
        {
            Assert.AreEqual(HttpMethod.Put, r.Method);
            var query = HttpUtility.ParseQueryString(r.RequestUri!.Query);
            Assert.AreEqual(LocalId, query["device_id"]);
            Assert.AreEqual("/v1/me/player/seek", r.RequestUri.AbsolutePath);
            player.Position = int.Parse(query["position_ms"]!);
            writes++;
            return new(HttpStatusCode.NoContent);
        });
        var service = Create(http);
        SpotifyTrackState? confirmed = null;
        Assert.AreEqual(true, await service.SeekAsync(Song, double.MaxValue, () => true, confirmed: sample => confirmed = sample));
        Assert.AreEqual(179.999, confirmed?.PositionSeconds);
        var later = confirmed!.ObservedAt.AddMilliseconds(200);
        var stalePosition = Song with { TimelineUpdatedAt = later, Position = 23 };
        Assert.IsTrue(MediaSessionService.KeepSpotifySeekClock(stalePosition, confirmed, later));
        Assert.IsFalse(MediaSessionService.KeepSpotifySeekClock(stalePosition with { Position = 179.95 }, confirmed, later));
        Assert.IsFalse(MediaSessionService.KeepSpotifySeekClock(stalePosition, confirmed,
            later + PanelSeekConfirmation.ConfirmationTimeout));
        Assert.AreEqual(179999, player.Position);
        Assert.AreEqual(true, await service.SeekAsync(Song, 0, () => true));
        Assert.AreEqual(0, player.Position);
        Assert.AreEqual(false, await service.SeekAsync(Song, double.NaN, () => true));
        player.Actions = new { disallows = new { seeking = true, skipping_prev = true, pausing = true,
            toggling_repeat_context = true, toggling_repeat_track = true, toggling_shuffle = true } };
        Assert.AreEqual(false, await service.SeekAsync(Song, 42, () => true));
        var disabled = (await service.ReadTrackAsync(Song))!;
        Assert.IsFalse(disabled.CanSeek || disabled.CanPlayPause || disabled.CanSkipPrevious || disabled.CanChangeMode);
        Assert.IsTrue(disabled.CanSkipNext);
        Assert.AreEqual(false, await service.SendAsync("previous", () => true, Song, disabled));
        Assert.AreEqual(false, await service.SendAsync("toggle", () => true, Song, disabled));
        Assert.AreEqual(2, writes);
    }

    [TestMethod]
    public async Task RateLimitDuringReadback_SuppressesNewCallsAndNeverPretendsAWriteSucceeded()
    {
        Seed(scope: SpotifyAuthorization.Scope);
        int calls = 0;
        var player = new PlayerState();
        using var http = PlayerHttp(() => { calls++; return player.Read(); }, r =>
        {
            calls++;
            if (r.Method == HttpMethod.Put) return new(HttpStatusCode.OK);
            var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            limited.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
            return limited;
        });
        var service = Create(http);
        var track = (await service.ReadTrackAsync(Song))!;
        Assert.IsNull(await service.SetFavoriteAsync(Song, track, true, () => true));
        int before = calls;
        Assert.IsNull(await service.SetFavoriteAsync(Song, track, true, () => true));
        Assert.IsNull(await service.CycleModeAsync(Song, track, () => true));
        Assert.AreEqual(false, await service.SeekAsync(Song, 10, () => true));
        Assert.AreEqual(before, calls);
    }

    [TestMethod]
    public async Task ReadbackWins_WhenDeviceAcknowledgesWithoutApplyingOrChangesSongDuringLibraryWrite()
    {
        Seed(scope: SpotifyAuthorization.Scope);
        var player = new PlayerState();
        int modeWrites = 0, seekWrites = 0, libraryWrites = 0;
        using var http = PlayerHttp(player.Read, r =>
        {
            switch (r.RequestUri!.AbsolutePath)
            {
                case "/v1/me/player/repeat": modeWrites++; break;
                case "/v1/me/player/seek": seekWrites++; break;
                case "/v1/me/library": libraryWrites++; player.Uri = "spotify:track:1234567890ABCDEFGHIJKM"; break;
                case "/v1/me/library/contains": return Json(new[] { true });
                default: throw new AssertFailedException("Unexpected API");
            }
            return new(HttpStatusCode.NoContent);
        });
        var service = Create(http);
        var track = (await service.ReadTrackAsync(Song))!;
        Assert.AreEqual(MediaRepeatMode.Off, (await service.CycleModeAsync(Song, track, () => true))?.Mode);
        Assert.AreEqual(false, await service.SeekAsync(Song, 120, () => true, track));
        Assert.IsNull(await service.SetFavoriteAsync(Song, track, true, () => true));
        Assert.AreEqual((1, 1, 1), (modeWrites, seekWrites, libraryWrites));
    }
}
