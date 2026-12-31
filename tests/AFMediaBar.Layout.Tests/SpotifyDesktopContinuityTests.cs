using System.Net;
using System.Net.Http;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

public sealed partial class SpotifyTransportTests
{
    [TestMethod]
    public void Bug1432_VerifyArtworkOnceAfterASkipAndDropLateArtworkFromADifferentTrack()
    {
        var next = Song with { Title = "Next", LyricsAlbum = "B" };
        Assert.IsTrue(MediaSessionService.NeedsSpotifyArtworkCheck(Song, next));
        Assert.IsTrue(MediaSessionService.NeedsSpotifyArtworkCheck(Song, Song with { Duration = 240 }));
        Assert.IsFalse(MediaSessionService.NeedsSpotifyArtworkCheck(next, next with { Position = 123, IsPlaying = true }));
        Assert.IsFalse(MediaSessionService.NeedsSpotifyArtworkCheck(next, next with { Title = " " }));
        Assert.IsFalse(MediaSessionService.NeedsSpotifyArtworkCheck(next, next with { SourceId = "chrome.exe" }));
        bool Matches(MediaSnapshot current) =>
            MediaSessionService.MatchesSpotifyArtworkReadback(current, next.Title, next.Artist, next.LyricsAlbum);
        Assert.IsTrue(Matches(next));
        Assert.IsFalse(Matches(Song));
        Assert.IsFalse(Matches(next with { LyricsAlbum = "A" }));
        Assert.IsFalse(Matches(next with { SourceId = "cloudmusic.exe" }));
    }

    [TestMethod]
    public async Task Bug1434_PreserveDesktopClockAndApplyOnlyExplicitMatchingConnectSeek()
    {
        Seed();
        using var http = PlayerHttp(new PlayerState().Read, _ => throw new AssertFailedException());
        var service = Create(http);
        var desktop = Song with
        {
            Position = 64, TimelineUpdatedAt = DateTimeOffset.UtcNow.AddSeconds(-1),
            CanChangeRepeat = true, RepeatMode = MediaRepeatMode.One, CanSeek = true, CanPlayPause = true
        };
        var track = await service.ReadTrackAsync(desktop);
        Assert.IsNotNull(track);
        var late = track with { CanPlayPause = false, CanSeek = false };
        var merged = late.FillMissingPlayback(desktop, null);
        Assert.AreEqual(desktop.Position, merged.Position);
        Assert.AreEqual(desktop.TimelineUpdatedAt, merged.TimelineUpdatedAt);
        Assert.IsTrue(merged.CanSeek && merged.CanPlayPause);
        Assert.AreEqual(MediaRepeatMode.One, merged.RepeatMode);
        Assert.AreEqual(21d, track.FillMissingPlayback(desktop with { Duration = 0 }, null).Position);
        var confirmed = track with { PositionSeconds = 122 };
        Assert.AreEqual(122d, late.FillMissingPlayback(desktop, confirmed).Position);
        Assert.AreEqual(64d, late.FillMissingPlayback(desktop, confirmed with { Uri = "new" }).Position);
        Assert.AreEqual(64d, late.FillMissingPlayback(desktop, confirmed with { ConnectionGeneration = -1 }).Position);
    }

    [TestMethod]
    public async Task Bug1434_VerifiedDesktopSeekAndModeUseOneTargetAndNeverIgnoreRemoteOrDisallowed()
    {
        Seed();
        var state = new PlayerState();
        using var http = PlayerHttp(state.Read, _ => throw new AssertFailedException("Unexpected network write"));
        var service = Create(http);
        var now = Song with { IsPlaying = true, CanSeek = true };
        var track = await service.ReadTrackAsync(now);
        Assert.IsNotNull(track);
        bool Direct(string action) => service.CanSendDirectly(now, action, track, audible: true);
        MediaRepeatMode? Mode(bool repeat, bool shuffle) =>
            service.DesktopModeTarget(now, track, MediaRepeatMode.Off, repeat, shuffle, audible: true);
        Assert.IsTrue(Direct("seek"));
        Assert.AreEqual(MediaRepeatMode.All, Mode(true, true));
        Assert.IsNull(Mode(false, false));
        Assert.IsNull(await service.SeekAsync(now, 32, () => true, track, preferWindows: true));
        Assert.IsFalse(service.CanSendDirectly(now, "next", track with { ConnectionGeneration = -1 }, true));
        Assert.IsFalse(service.CanSendDirectly(now with { Duration = 240 }, "next", track, true));
        state.Actions = new { disallows = new { seeking = true, skipping_next = true, toggling_repeat_context = true } };
        Assert.AreEqual(false, await service.SeekAsync(now, 12, () => true, track, preferWindows: true));
        Assert.IsFalse(Direct("seek"));
        Assert.IsFalse(Direct("next"));
        Assert.AreNotEqual(MediaRepeatMode.All, Mode(true, true));
        state.Device = Device("phone");
        Assert.AreEqual(false, await service.SendAsync("previous", () => true, now, track));
        Assert.IsFalse(Direct("previous"));
        Assert.IsNull(Mode(true, true));
        state.Device = Device(LocalId, restricted: true);
        state.Actions = new { };
        Assert.IsNull(await service.SendAsync("previous", () => true, now, track));
        Assert.IsFalse(Direct("previous"));
        Assert.IsNull(Mode(true, true));
    }

    [TestMethod]
    public async Task Bug1434_DisconnectingDropsTheDesktopModeAndPlaybackGrantEvenIfAudioContinues()
    {
        Seed();
        var state = new PlayerState();
        using var http = PlayerHttp(state.Read, _ => throw new AssertFailedException("Unexpected network write"));
        var service = Create(http);
        var now = Song with { IsPlaying = true };
        var track = await service.ReadTrackAsync(now);
        Assert.IsNotNull(track);
        Assert.IsNotNull(service.DesktopModeTarget(now, track, MediaRepeatMode.Off, true, true, true));
        await service.DisconnectAsync();
        Assert.IsNull(service.DesktopModeTarget(now, track, MediaRepeatMode.Off, true, true, true));
        Assert.IsNull(service.DesktopModeTarget(now, null, MediaRepeatMode.Off, true, true, true));
        Assert.IsFalse(service.CanSendDirectly(now, "next", track, true));
    }

    [TestMethod]
    public void Bug1434_NoUriDesktopNeedsLocalAudioUntilConnectConfirmsThePlayer()
    {
        Seed();
        using var http = new HttpClient(new Handler(_ => throw new AssertFailedException()));
        var service = Create(http);
        var now = Song with { IsPlaying = true };
        Assert.IsFalse(service.CanSendDirectly(now, "next", null, audible: false));
        Assert.IsTrue(service.CanSendDirectly(now, "next", null, audible: true));
        Assert.IsFalse(service.CanSendDirectly(now with { SourceId = "chrome.exe" }, "next", null, true));
        Assert.IsFalse(service.CanSendDirectly(now with { IsConnected = false }, "next", null, true));
        Assert.IsFalse(service.CanSendDirectly(Song, "play", null, true));
        Assert.IsNull(service.DesktopModeTarget(Song, null, MediaRepeatMode.All, true, true, true));
    }

    [TestMethod]
    public async Task Bug1433_OnlyTheSamePausedDesktopRecordingCanUseAnIdleReadUpFront()
    {
        Seed();
        int reads = 0;
        var paused = Song with { CanPlayPause = true };
        using var http = PlayerHttp(() => ++reads switch
        {
            1 => new(HttpStatusCode.NoContent),
            2 => new PlayerState { Device = Device("phone") }.Read(),
            _ => new(HttpStatusCode.NoContent)
        }, _ => throw new AssertFailedException("Unexpected Connect write"));
        var service = Create(http);
        Assert.IsNull(await service.ReadTrackAsync(paused));
        Task<bool?> Resume(MediaSnapshot current, bool selected = true) =>
            service.SendAsync("play", () => selected, current, preferWindows: true);

        Assert.IsNull(await Resume(paused));
        Assert.AreEqual(false, await Resume(paused, selected: false));
        Assert.AreEqual(1, reads, "A recent idle read must not require an additional round trip for play.");
        Assert.IsFalse(service.HasLocalPlayback(paused, "next", null));
        Assert.IsFalse(service.HasLocalPlayback(paused with { IsPlaying = true }, "pause", null));
        Assert.AreEqual(false, await Resume(paused with { Duration = 240 }));
        Assert.AreEqual(2, reads);
        Assert.AreEqual(false, await Resume(paused));
        Assert.AreEqual(3, reads);
        Assert.IsFalse(service.HasLocalPlayback(paused, "play", null));
    }

    [TestMethod]
    public async Task Bug1433_PlayerChangedDuringLateIdleReadCannotGrantTheNewRecordingLocalControl()
    {
        Seed();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;
        using var http = new HttpClient(new Handler(r =>
        {
            if (r.RequestUri!.AbsolutePath == "/api/token")
                return Task.FromResult(Json(new { access_token = "token", expires_in = 3600 }));
            Assert.AreEqual(HttpMethod.Get, r.Method);
            if (++reads != 1) return Task.FromResult(new PlayerState { Device = Device("phone") }.Read());
            start.TrySetResult();
            return reply.Task;
        }));
        var service = Create(http);
        var first = service.ReadTrackAsync(Song);
        await start.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var latest = Song with { Duration = 240 };
        var queued = service.ReadTrackAsync(latest);
        reply.SetResult(new(HttpStatusCode.NoContent));
        Assert.IsNull(await first);
        Assert.IsNull(await queued);
        Assert.AreEqual(2, reads);
        Assert.IsFalse(service.HasLocalPlayback(latest, "play", null));
        Assert.IsFalse(service.HasLocalPlayback(Song, "play", null));
    }

    [TestMethod]
    public async Task Bug1433_AFavoriteTimeoutReadsBackOnceAndDoesNotHoldAConfirmedLocalSkip()
    {
        Seed(scope: SpotifyAuthorization.Scope);
        var playing = Song with { IsPlaying = true };
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        int writes = 0, contains = 0;
        using var http = new HttpClient(new Handler(r =>
        {
            switch (r.RequestUri!.AbsolutePath)
            {
                case "/api/token": return Task.FromResult(Json(new { access_token = "token", expires_in = 3600 }));
                case "/v1/me/player": return Task.FromResult(new PlayerState().Read());
                case "/v1/me/library/contains":
                    contains++;
                    return Task.FromResult(Json(new[] { true }));
                case "/v1/me/library":
                    writes++;
                    start.TrySetResult();
                    return reply.Task;
                default: throw new AssertFailedException("Duplicate send");
            }
        }));
        var service = Create(http);
        var track = await service.ReadTrackAsync(playing);
        Assert.IsNotNull(track);
        var write = service.SetFavoriteAsync(playing, track, true, () => true);
        await start.Task.WaitAsync(TimeSpan.FromSeconds(2));
        try
        {
            var skip = service.SendAsync("next", () => true, playing, track, preferWindows: true);
            Assert.IsTrue(skip.IsCompletedSuccessfully);
            Assert.IsNull(await skip);
        }
        finally { reply.TrySetException(new TaskCanceledException("timeout")); }
        Assert.AreEqual(true, await write);
        Assert.AreEqual((1, 1), (writes, contains));
    }
}
