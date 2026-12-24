using System.Net;
using System.Net.Http;
using System.Web;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>本地播控与收藏隔离。/ Local playback and Spotify library isolation.</summary>
public sealed partial class SpotifyTransportTests
{
    private static Task<bool> UnexpectedConnect() =>
        throw new AssertFailedException("A Windows command must not be replayed through Connect.");

    [TestMethod]
    public async Task Bug719_PendingReadCannotDelaySkipOrApplyOldRestrictions()
    {
        Seed();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/token")
                return Task.FromResult(Json(new { access_token = "token", expires_in = 3600 }));
            started.TrySetResult();
            return reply.Task;
        }));
        var service = Create(http);
        int revision = 1, sends = 0;
        var poll = service.ReadTrackAsync(Song, () => Volatile.Read(ref revision) == 1);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Leave HTTP unresolved until Windows has finished. No elapsed-time assumptions.
        var skip = service.DispatchDesktopAsync(Song, "skipping_next", () => true,
            () => Task.FromResult(++sends == 1), UnexpectedConnect);
        bool immediate = skip.IsCompletedSuccessfully;
        Interlocked.Increment(ref revision);
        reply.SetResult(new PlayerState { Device = Device("phone", type: "Smartphone") }.Read());
        Assert.IsNull(await poll);
        Assert.IsTrue(immediate && await skip);
        Assert.AreEqual(1, sends);
        Assert.IsTrue(service.AllowsDesktopCommand(Song with { Title = "B" }, "resuming"));
    }

    [TestMethod]
    public async Task Bug719_LateConnectSampleCannotRewindLocalTimelineOrDisableWindowsControls()
    {
        Seed();
        var player = new PlayerState
        {
            Actions = new { disallows = new { skipping_next = true, seeking = true, resuming = true } }
        };
        using var http = PlayerHttp(player.Read, _ => throw new AssertFailedException());
        var service = Create(http);
        var system = Song with
        {
            CanChangeRepeat = true, RepeatMode = MediaRepeatMode.One, CanSkipNext = true, CanSeek = true,
            Position = 98, TimelineUpdatedAt = DateTimeOffset.UtcNow.AddSeconds(-2)
        };
        var connect = await service.ReadTrackAsync(system);
        Assert.IsNotNull(connect);
        var merged = connect.FillMissingPlayback(system, null);
        Assert.AreEqual(system.TimelineUpdatedAt, merged.TimelineUpdatedAt);
        Assert.AreEqual(system.Position, merged.Position);
        Assert.AreEqual(system.RepeatMode, merged.RepeatMode);
        Assert.IsTrue(merged.CanSkipNext && merged.CanSeek);
        // Preserve actual prohibitions but ignore "cannot resume while playing" after Windows paused.
        Assert.IsFalse(service.AllowsDesktopCommand(system, "skipping_next"));
        Assert.IsFalse(service.AllowsDesktopCommand(system, "seeking"));
        Assert.IsTrue(service.AllowsDesktopCommand(system, "resuming"));
        Assert.IsTrue(service.AllowsDesktopCommand(system with { Title = "B" }, "skipping_next"));
        var fallback = connect.FillMissingPlayback(system with { Duration = 0 }, null);
        Assert.AreEqual(21d, fallback.Position);
        Assert.AreEqual(180d, fallback.Duration);
    }

    [TestMethod]
    [DataRow("offline")]
    [DataRow("empty")]
    [DataRow("missing")]
    public async Task Bug719_NoRecordingStillAllowsWindowsButNotLibrary(string failure)
    {
        Seed(scope: SpotifyAuthorization.Scope);
        using var http = PlayerHttp(() => failure switch
        {
            "offline" => throw new HttpRequestException(),
            "empty" => new HttpResponseMessage(HttpStatusCode.NoContent),
            _ => new PlayerState { Name = "", Uri = "" }.Read()
        }, _ => throw new AssertFailedException("No Spotify writes without a recording."));
        var service = Create(http);
        var snapshot = Song with { Title = "", Artist = "" };
        Assert.IsNull(await service.ReadTrackAsync(snapshot));
        int sends = 0;
        foreach (var action in new[] { "resuming", "pausing", "skipping_next", "skipping_prev" })
            Assert.IsTrue(await service.DispatchDesktopAsync(snapshot, action, () => true,
                () => { sends++; return Task.FromResult(true); }, UnexpectedConnect));
        Assert.AreEqual(4, sends);
        Assert.IsTrue(service.AllowsDesktopCommand(snapshot, "seeking"));
        Assert.IsTrue(service.AllowsModeChange(snapshot, MediaRepeatMode.Off, MediaRepeatMode.All));
        Assert.IsTrue(service.AllowsModeChange(snapshot, MediaRepeatMode.One, MediaRepeatMode.ShuffleOne));
    }

    [TestMethod]
    public async Task Bug719_OnlyUnsupportedWindowsActionMayUseConnect()
    {
        Seed();
        using var http = PlayerHttp(new PlayerState().Read, _ => throw new AssertFailedException());
        var service = Create(http);
        int sends = 0;
        Assert.IsFalse(await service.DispatchDesktopAsync(Song, "skipping_next", () => true,
            () => { sends++; return Task.FromException<bool>(new TimeoutException()); }, UnexpectedConnect));
        Assert.IsFalse(await service.DispatchDesktopAsync(Song, "skipping_next", () => true,
            () => { sends++; return Task.FromResult(false); }, UnexpectedConnect));
        Assert.IsFalse(await service.DispatchDesktopAsync(Song, "skipping_next", () => false,
            () => { sends++; return Task.FromResult(true); }, UnexpectedConnect));
        Assert.AreEqual(2, sends);
        Assert.IsTrue(await service.DispatchDesktopAsync(Song, "skipping_next", () => true, null,
            () => Task.FromResult(true)));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Bug719_KnownPhoneOrRestrictedDeviceRemainsBlockedAfterEmptyResponse(bool phone)
    {
        Seed();
        var player = new PlayerState { Device = phone ? Device("phone", type: "Smartphone") : Device(LocalId, restricted: true) };
        bool empty = false;
        using var http = PlayerHttp(() => empty ? new HttpResponseMessage(HttpStatusCode.NoContent) : player.Read(),
            _ => throw new AssertFailedException());
        var service = Create(http);
        await service.ReadTrackAsync(Song);
        empty = true;
        var next = Song with { Title = "B" };
        await service.ReadTrackAsync(next);
        Assert.IsFalse(await service.DispatchDesktopAsync(next, "resuming", () => true, UnexpectedConnect, UnexpectedConnect));
        Assert.IsFalse(service.AllowsDesktopCommand(next, "seeking"));
        Assert.IsFalse(service.AllowsModeChange(next, MediaRepeatMode.One, MediaRepeatMode.ShuffleOne));
    }

    [TestMethod]
    [DataRow("skip")]
    [DataRow("timeout")]
    [DataRow("undo")]
    [DataRow("undo-again")]
    public async Task Bug719_LibraryWritesStayOnOriginalSongAndRespectLastClick(string scenario)
    {
        Seed(scope: SpotifyAuthorization.Scope);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = new List<HttpMethod>();
        bool liked = false, selected = true;
        int confirmations = 0;
        using var http = new HttpClient(new Handler(async request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/token") return Json(new { access_token = "token", expires_in = 3600 });
            if (path == "/v1/me/player") return new PlayerState().Read();
            Assert.AreEqual(TrackUri, HttpUtility.ParseQueryString(request.RequestUri.Query)["uris"]);
            if (path == "/v1/me/library/contains")
            {
                confirmations++;
                return Json(new[] { liked });
            }
            Assert.AreEqual("/v1/me/library", path);
            writes.Add(request.Method);
            started.TrySetResult();
            await finish.Task;
            liked = request.Method == HttpMethod.Put;
            if (scenario == "timeout") throw new TaskCanceledException();
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        var service = Create(http);
        var track = await service.ReadTrackAsync(Song);
        Assert.IsNotNull(track);
        var state = new QQMusicFavoriteState(QQMusicFavoritePhase.Ready, IsBusy: true, Liked: false)
            { PendingLiked = true, CanReviseSpotifyFavorite = true };
        var save = service.SetFavoriteAsync(Song, track, true, () => Volatile.Read(ref selected));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (scenario == "skip")
        {
            var skip = service.DispatchDesktopAsync(Song, "skipping_next", () => true,
                () => { Volatile.Write(ref selected, false); return Task.FromResult(true); }, UnexpectedConnect);
            Assert.IsTrue(skip.IsCompletedSuccessfully && await skip);
        }
        if (scenario.StartsWith("undo", StringComparison.Ordinal))
        {
            Assert.IsTrue(state.CanToggle);
            state = state with { PendingLiked = state.NextFavorite };
            if (scenario == "undo-again") state = state with { PendingLiked = state.NextFavorite };
        }
        finish.SetResult();
        var observed = await save;
        if (state.SpotifyFollowUp(true, observed) is bool latest)
            observed = await service.SetFavoriteAsync(Song, track, latest, () => selected);
        Assert.AreEqual(scenario == "skip" ? (bool?)null : scenario != "undo", observed);
        Assert.AreEqual(scenario switch { "skip" => 0, "undo" => 2, _ => 1 }, confirmations);
        CollectionAssert.AreEqual(scenario == "undo" ? new[] { HttpMethod.Put, HttpMethod.Delete } : new[] { HttpMethod.Put }, writes);
    }
}
