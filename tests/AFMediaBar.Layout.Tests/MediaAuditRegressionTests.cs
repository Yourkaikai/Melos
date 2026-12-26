using System.Runtime.InteropServices;
using System.Text.Json;
using AFMediaBar.Classes.Services.QQMusic;
using AFMediaBar.Classes.Services.Players;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class MediaAuditRegressionTests
{
    [TestMethod]
    public void Bug750_KugouRefusalAndStaleComObjectsAreRecoverableWithoutSwallowingCancellation()
    {
        Assert.IsTrue(KugouClientControls.IsAccessibilityFailure(new UnauthorizedAccessException()));
        Assert.IsTrue(KugouClientControls.IsAccessibilityFailure(new InvalidComObjectException()));
        Assert.IsTrue(KugouClientControls.IsAccessibilityFailure(new InvalidCastException()));
        Assert.IsFalse(KugouClientControls.IsAccessibilityFailure(new OperationCanceledException()));
    }

    [TestMethod]
    public void Bug751_SeparateDesktopAliasesAndBrowserHosts()
    {
        var resolver = new AFMediaBar.Classes.Services.Audio.MediaSourceProcessResolver();
        Assert.AreEqual("360chrome", MediaSourceKindPolicy.GetBrowserFamily("360chrome.exe"));
        Assert.AreEqual("msedge", MediaSourceKindPolicy.GetBrowserFamily("Microsoft.MicrosoftEdge_8wekyb3d8bbwe!App"));
        Assert.IsNull(MediaSourceKindPolicy.GetBrowserFamily(@"C:\arc\QQMusic.exe"));
        Assert.IsFalse(resolver.Matches("com.tidal.desktop", "TIDAL", "chrome", "TIDAL"));
        Assert.IsTrue(resolver.Matches("com.tidal.desktop", "TIDAL", "TIDAL", ""));
        Assert.IsTrue(resolver.Matches("MusicPlayer2", "", "MusicPlayer2", ""));
        Assert.IsTrue(resolver.Matches("Brave._crx_lhcgghjljfebdbicadjanajjcddjjoef", "", "brave", ""));
        Assert.IsFalse(resolver.Matches("Brave._crx_lhcgghjljfebdbicadjanajjcddjjoef", "", "cloudmusic", ""));
        Assert.IsTrue(resolver.Matches("_crx_kpgjdijijmkpjjfdjdgmlilebmlggdka", "", "msedge", ""));
    }

    [TestMethod]
    public void Bug753_DroppedReadCannotRetainMenuAndOldCleanupCannotCancelTheNextRead()
    {
        var state = new SessionMetadataRead<string>();
        var now = DateTimeOffset.UtcNow;
        Assert.IsTrue(state.TryBeginRead(false, now, out var old));
        state.WaitForTitle(() => Assert.Fail("Retained menu"));
        state.Invalidate();
        state.AbandonRead(old);
        Assert.IsTrue(state.TryBeginRead(false, now, out var next));
        state.AbandonRead(old);
        Assert.IsTrue(state.IsReading);
        state.NotifyTitleReaders();
        Assert.IsTrue(state.TryComplete(next, "new", now));
    }

    [TestMethod]
    public void Bug754_ShortOrUnreadablePlayerStateCannotBeMistakenForSilence()
    {
        using var memory = new AFMediaBar.Classes.Services.Win32.ProcessMemory(Environment.ProcessId);
        Assert.ThrowsException<IOException>(() => memory.ReadInt32(0));
        memory.Dispose();
        Assert.ThrowsException<ObjectDisposedException>(() => memory.ReadInt32(0));
    }

    [TestMethod]
    public void Bug755_LiveStreamsCannotOverflowSeekAndTimestampSentinelsNeverLatch()
    {
        Assert.AreEqual(0d, MediaSessionGuard.Duration(TimeSpan.FromSeconds(-5), TimeSpan.MaxValue));
        Assert.AreEqual(240d, MediaSessionGuard.Duration(TimeSpan.FromSeconds(-4), TimeSpan.FromSeconds(236)));
        Assert.AreEqual(0d, MediaSessionGuard.Position(TimeSpan.MaxValue, TimeSpan.Zero, 20));
        Assert.IsTrue(MediaPlaybackClaimPolicy.IsUnsetTimelineTimestamp(DateTimeOffset.FromFileTime(0)));
    }

    [TestMethod]
    public void Bug759_OnlyExpectedHttpsCheckSigTargetsAreAccepted()
    {
        Assert.IsTrue(QQMusicQrLoginService.IsCheckSigAddress("https://ptlogin2.graph.qq.com/check_sig?pttype=1"));
        Assert.IsFalse(QQMusicQrLoginService.IsCheckSigAddress("http://ptlogin2.graph.qq.com/check_sig"));
        Assert.IsFalse(QQMusicQrLoginService.IsCheckSigAddress("https://ptlogin2.graph.qq.com.invalid/check_sig"));
        Assert.IsFalse(QQMusicQrLoginService.IsCheckSigAddress("https://ptlogin2.graph.qq.com@other.invalid/check_sig"));
    }

    [TestMethod]
    public async Task Bug760_GreyedTracksMayEndAPlaylistWithoutTruncatingAnError()
    {
        var page = await QQMusicFavoriteService.ReadLikedPlaylistAsync((offset, _) =>
            Task.FromResult(JsonSerializer.SerializeToDocument(new {
                code = 0, req = new { code = 0, data = new { dirinfo = new { songnum = 5, mtime = 1 },
                    songlist = Enumerable.Range(1, offset == 0 ? 2 : 0).Select(id => new { id, mid = "mid" + id }) } }
            })), default);
        Assert.AreEqual(QQMusicFavoriteOutcome.Success, page.Outcome);
        Assert.AreEqual(2, page.Playlist!.Tracks.Count);
        Assert.IsNull(QQMusicFavoriteLikedAliasPolicy.FindBestAlias(
            [new("a", 1, "Song", "John Smith", 160)], "Song", "John Doe", 160));
    }

    [TestMethod]
    public void Bug761_FmFallbackCannotClaimAOneWordSubstring()
    {
        Assert.IsFalse(NetEaseTrackMetadataReader.TitlesDescribeTheSameTrack("长夜", "夜"));
        Assert.IsFalse(NetEaseTrackMetadataReader.TitlesDescribeTheSameTrack("You", "You and I"));
        Assert.IsTrue(NetEaseTrackMetadataReader.TitlesDescribeTheSameTrack("You", "You (Live)"));
    }

    [TestMethod]
    public async Task Bug763_CancelAndRestartDoesNotDropTheNewOwner()
    {
        CancellationTokenSource? owner = null;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0;
        async Task Poll(CancellationTokenSource self, CancellationToken token)
        {
            Interlocked.Increment(ref started);
            await release.Task;
            Interlocked.CompareExchange(ref owner, null, self);
            self.Dispose();
        }

        MediaProviderPolling.Start(ref owner, () => false, Poll);
        Assert.IsNull(owner);
        Parallel.For(0, 12, _ => MediaProviderPolling.Start(ref owner, () => true, Poll));
        var original = owner!;
        MediaProviderPolling.Stop(ref owner);
        MediaProviderPolling.Start(ref owner, () => true, Poll);
        Assert.AreNotSame(original, owner);
        Assert.IsTrue(original.IsCancellationRequested);
        Assert.IsFalse(owner!.IsCancellationRequested);
        release.SetResult();
        await Task.Run(() => Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref started) == 2 &&
            Volatile.Read(ref owner) is null, TimeSpan.FromSeconds(5))));
    }

    [TestMethod]
    public void Bug764_PlayerOrderAndRecordingChangesAreNotGuessed()
    {
        string[] order = ["默认", "列表循环", "重複 (單曲)", "随机", "?"];
        CollectionAssert.AreEqual(new[] { MediaRepeatMode.Off, MediaRepeatMode.All, MediaRepeatMode.One,
                MediaRepeatMode.Shuffle, MediaRepeatMode.Unavailable },
            Enumerable.Range(0, order.Length).Select(i => FoobarBeefwebProvider.MapPlaybackOrderToRepeatMode(order, i)).ToArray());
        var track = MediaSnapshot.Disconnected with { IsConnected = true, SourceId = "AIMP.exe", Title = "T", Duration = 120 };
        Assert.IsTrue(MediaProviderPolling.SameTrack(track, track with { Position = 21 }));
        Assert.IsFalse(MediaProviderPolling.SameTrack(track, track with { Duration = 102 }));
        Assert.IsFalse(MediaProviderPolling.SameTrack(track, track with { Title = "T live" }));
        var lx = new LxMusicMediaProvider.LxMusicStatus("T", "", "a", "", 4, 101, 1, true, false);
        Assert.AreNotEqual(LxMusicMediaProvider.TrackKey(lx), LxMusicMediaProvider.TrackKey(lx with { AlbumName = "b" }));
    }

    [TestMethod]
    public void Bug765_CurrentPlayingProviderKeepsOwnershipWhenAnotherIsEnumeratedFirst()
    {
        var selection = new StandaloneMediaSelection();
        var active = MediaSnapshot.Disconnected with { IsConnected = true, IsPlaying = true, SourceId = "B", Title = "1" };
        selection.Resolve([active], false);
        var next = active with { Title = "2" };
        Assert.AreSame(next, selection.Resolve([active with { SourceId = "A" }, next], false));
    }

    private sealed class TestTime : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [TestMethod]
    public void Bug766_AutoAdvanceCannotReassignTheNextDurationEvenAfterThreeSeconds()
    {
        var clock = new TestTime();
        var session = new object();
        var timeline = new QQMusicTrackTimeline(clock);
        timeline.Select(session, "A", "Singer");
        var end = new QQMusicTrackTimeline.Reading(214, 215, clock.Now);
        timeline.Observe(end);
        clock.Now = clock.Now.AddSeconds(1);
        Assert.AreEqual(end, timeline.Observe(new(0, 180, clock.Now)));
        clock.Now = clock.Now.AddSeconds(4);
        var next = new QQMusicTrackTimeline.Reading(4, 180, clock.Now);
        Assert.AreEqual(end, timeline.Observe(next));
        timeline.Select(session, "B", "Singer");
        Assert.AreEqual(next, timeline.Observe(next));
        timeline.Select(session, "C", "Singer");
        Assert.IsNull(timeline.Observe(new(0, 180, clock.Now.AddMilliseconds(100))));
        Assert.AreEqual(240d, timeline.Observe(new(0, 240, clock.Now.AddMilliseconds(140)))?.Duration);
    }

    [TestMethod]
    public void Bug767_HiddenWindowProbeDoesNotSetATaskbarButton()
    {
        const int app = 0x40000, tool = 0x80;
        Assert.AreEqual(tool, BackgroundPlayerWindow.ProbeStyle(app, true) & (tool | app));
        Assert.AreEqual(app, BackgroundPlayerWindow.ProbeStyle(app, false) & (tool | app));
        Assert.IsTrue(NetEaseTransport.HostPriority(1200, 700, true) > NetEaseTransport.HostPriority(256, 128, true));
        Assert.IsTrue(NetEaseTransport.HostPriority(0, 0, true) > NetEaseTransport.HostPriority(256, 128, false));
    }

    [TestMethod]
    public void Bug768_ArtistlessAndMultiSeparatorCaptionsNeedPositiveIdentity()
    {
        var expected = QQMusicTrackPreview.Track.From("T - A", "B");
        Assert.AreEqual(expected, QQMusicTrackPreviewWindow.ResolveCaption("T - A - B", expected));
        Assert.IsNull(QQMusicTrackPreviewWindow.ResolveCaption("T - A - B", null));
        var bare = MediaSnapshot.Disconnected with { Title = "音频 1", Artist = "" };
        Assert.IsTrue(QQMusicClientFavorite.MatchesCaption(bare, "音频 1"));
        Assert.IsFalse(QQMusicClientFavorite.MatchesCaption(bare, "音频 1 - 其他"));
        Assert.IsNull(NetEaseMediaProvider.CreateCaptionFallback(bare, "音频 1", false, false));
        Assert.AreEqual("音频 1", NetEaseMediaProvider.CreateCaptionFallback(bare, "音频 1", true, true)?.Title);
    }

    [TestMethod]
    public async Task Bug769_TimedOutAccessibilityProbeKeepsItsPermitUntilTheWorkerExits()
    {
        using var gate = new SemaphoreSlim(1, 1);
        var pending = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = PlayerWindowAccess.ReadBoundedAsync<bool?>(gate, _ =>
        {
            started.SetResult();
            return pending.Task;
        }, cancel.Token, TimeSpan.FromMilliseconds(350));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            Assert.IsNull(await read);
            Assert.IsFalse(gate.Wait(0));
        }
        finally { pending.SetResult(true); }
        Assert.IsTrue(await gate.WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [TestMethod]
    public void Bug770_BodianKeepsChineseCharactersAcrossPartialWrites()
    {
        var directory = Directory.CreateTempSubdirectory("BodianSplit-");
        var path = Path.Combine(directory.FullName, "log");
        try
        {
            var local = new DateTime(2026, 12, 7, 8, 0, 0, DateTimeKind.Local);
            var started = new DateTimeOffset(local).ToUniversalTime();
            const string line = "2026-12-07 08:00:02.000 [I] 歌曲的完整参数信息:{id: 7, name: 月亮, albumId: 2, album: 小梦, albumPic: https://example.com/a, albumPic120: https://example.com/b, artist: 陈粒, artistId: 1, duration: 297, releaseDate: 2016-07-26}\n";
            var data = System.Text.Encoding.UTF8.GetBytes(line);
            int split = System.Text.Encoding.UTF8.GetByteCount(line.AsSpan(0, line.IndexOf('月'))) + 1;
            var reader = new BodianLocalStateReader(path, path + ".db", path + ".json");
            File.WriteAllBytes(path, data[..split]);
            Assert.IsNull(reader.Read(4, started, true, started.AddSeconds(3)).Track);
            using (var stream = File.Open(path, FileMode.Append)) stream.Write(data.AsSpan(split));
            Assert.AreEqual("月亮", reader.Read(4, started, true, started.AddSeconds(4)).Track?.Title);
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public void Bug771_ArtistlessLocalFavoritesMatchNumericDurationStrings()
    {
        var track = MediaSnapshot.Disconnected with { Title = "Local", Artist = "", Duration = 78 };
        using var response = JsonDocument.Parse("""{"status":"paused","name":"Local","singer":null,"duration":"78.1","collect":true}""");
        Assert.AreEqual(true, LxMusicFavorite.ParseFavorite(track, response.RootElement));
        Assert.IsNull(LxMusicFavorite.ParseFavorite(track with { Duration = 82 }, response.RootElement));
    }
}
