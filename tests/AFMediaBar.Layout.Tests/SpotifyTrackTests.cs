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

    [TestMethod]
    public async Task LocalizedArtistAndTitle_ForwardAcceptLanguageAndAutoSwitchLocale()
    {
        var cjkSong = Song with { Title = "蜚蜚", Artist = "陳僖儀", Duration = 216.4 };
        var enSong = Song with { Title = "蜚蜚", Artist = "Sita Chan", Duration = 216.4 };
        var player = new PlayerState { Name = "蜚蜚", Position = 60000 };
        int reads = 0, writes = 0;
        var languages = new List<string>();
        HttpClient MakeHttp() => new(new Handler(r =>
        {
            var path = r.RequestUri!.AbsolutePath;
            if (path == "/api/token") return Task.FromResult(Json(new { access_token = "token", expires_in = 3600 }));
            if (path == "/v1/me/player")
            {
                reads++;
                var lang = r.Headers.AcceptLanguage.ToString();
                languages.Add(lang);
                player.Artists = lang.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? ["陳僖儀"] : ["Sita Chan"];
                return Task.FromResult(Json(new
                {
                    device = Local, is_playing = true, repeat_state = "off", shuffle_state = false, progress_ms = 60000,
                    currently_playing_type = "track", actions = new { },
                    item = new { type = "track", uri = TrackUri, name = "蜚蜚", duration_ms = 216373,
                        artists = player.Artists.Select(name => new { name }) }
                }));
            }
            writes++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        }));

        // 1) Matching preferredLanguage succeeds on the very first GET.
        Seed(scope: SpotifyAuthorization.Scope);
        using (var http = MakeHttp())
        {
            var service = new SpotifyTransport(http, new SpotifyConnectionStore(PathName), "TEST-PC", "zh-CN");
            var track = await service.ReadTrackAsync(cjkSong);
            Assert.IsNotNull(track);
            Assert.AreEqual(1, reads);
            Assert.AreEqual("zh-CN", languages[0]);
            Assert.AreEqual(true, await service.SendAsync("next", () => true, cjkSong));
            Assert.AreEqual(1, writes);
        }

        // 2) English OS locale with Chinese Spotify auto-switches to zh-* and caches it.
        reads = writes = 0;
        languages.Clear();
        using (var http = MakeHttp())
        {
            var service = new SpotifyTransport(http, new SpotifyConnectionStore(PathName), "TEST-PC", "en-US");
            Assert.AreEqual(true, await service.SendAsync("pause", () => true, cjkSong));
            Assert.AreEqual(2, reads);
            Assert.AreEqual("en-US", languages[0]);
            Assert.IsTrue(languages[1].StartsWith("zh", StringComparison.OrdinalIgnoreCase));
            Assert.AreEqual(true, await service.SendAsync("next", () => true, cjkSong));
            Assert.AreEqual(3, reads, "Cached locale must avoid extra retry on subsequent clicks");
            Assert.AreEqual(2, writes);
        }

        // 3) Chinese OS locale with English Spotify auto-switches to default/unlocalized metadata.
        reads = writes = 0;
        languages.Clear();
        using (var http = MakeHttp())
        {
            var service = new SpotifyTransport(http, new SpotifyConnectionStore(PathName), "TEST-PC", "zh-CN");
            Assert.AreEqual(true, await service.SendAsync("next", () => true, enSong));
            Assert.AreEqual(2, reads);
            Assert.AreEqual("zh-CN", languages[0]);
            Assert.AreEqual("", languages[1]);
            Assert.AreEqual(1, writes);
        }

        // 4) Same-script mismatch during track transition must not issue an extra alternate-locale GET.
        reads = writes = 0;
        languages.Clear();
        using (var http = MakeHttp())
        {
            var service = new SpotifyTransport(http, new SpotifyConnectionStore(PathName), "TEST-PC", "zh-CN");
            var previousCjkSong = cjkSong with { Title = "海闊天空", Artist = "Beyond" };
            Assert.IsNull(await service.ReadTrackAsync(previousCjkSong));
            Assert.AreEqual(1, reads);
            Assert.AreEqual("zh-CN", languages[0]);
        }
    }

    [TestMethod]
    public async Task Preflight204InactiveRestrictedForbiddenOrRevoked_FallsBackToSmtcWithSnapshot()
    {
        Seed();
        var player = new PlayerState();
        Func<HttpResponseMessage> readResponse = () => new(HttpStatusCode.NoContent);
        using var http = PlayerHttp(() => readResponse(), _ => throw new AssertFailedException("Unexpected Connect write"));
        var service = Create(http);

        // Remote device still strictly blocks SMTC fallback.
        readResponse = () => { player.Device = Device("other"); return player.Read(); };
        Assert.AreEqual(false, await service.SendAsync("next", () => true, Song));

        // HTTP 204 (no active Connect playback anywhere, e.g. paused/idle desktop Spotify) clears remote flag and falls back to SMTC.
        readResponse = () => new(HttpStatusCode.NoContent);
        Assert.IsNull(await service.SendAsync("play", () => true, Song));
        Assert.IsNull(await service.SendAsync("next", () => true, Song));
        Assert.IsNull(await service.SeekAsync(Song, 30, () => true));

        // Local device inactive falls back to SMTC.
        readResponse = () => { player.Device = Device(LocalId, active: false); return player.Read(); };
        Assert.IsNull(await service.SendAsync("play", () => true, Song));
        Assert.IsNull(await service.SeekAsync(Song, 30, () => true));

        // Local device restricted falls back to SMTC even with non-null snapshot.
        readResponse = () => { player.Device = Device(LocalId, restricted: true); return player.Read(); };
        Assert.IsNull(await service.SendAsync("pause", () => true, Song));
        Assert.IsNull(await service.SeekAsync(Song, 30, () => true));

        // Explicit 403 / 429 on preflight falls back to SMTC when no remote device is active.
        readResponse = () => new(HttpStatusCode.Forbidden);
        Assert.IsNull(await service.SendAsync("next", () => true, Song));

        readResponse = () =>
        {
            var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            limited.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
            return limited;
        };
        Assert.IsNull(await service.SendAsync("next", () => true, Song));
        // Subsequent click during active rate-limit window also falls back to SMTC with snapshot.
        Assert.IsNull(await service.SendAsync("pause", () => true, Song));

        // Revoked refresh token (invalid_grant) disconnects and falls back to SMTC with non-null snapshot.
        Seed();
        using var revokedHttp = new HttpClient(new Handler(r =>
        {
            Assert.AreEqual("/api/token", r.RequestUri!.AbsolutePath);
            return Task.FromResult(Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest));
        }));
        var revokedService = Create(revokedHttp);
        Assert.IsNull(await revokedService.SendAsync("play", () => true, Song));
        Assert.IsNull(revokedService.Connection);
    }
}
