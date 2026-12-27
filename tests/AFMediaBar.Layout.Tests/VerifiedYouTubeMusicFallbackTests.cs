using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Localization.Strings;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class VerifiedYouTubeMusicFallbackTests
{
    [STATestMethod]
    public void Bug633_AnOnlyStartEventStillReachesDocumentVerificationAfterTheNormalProbeTimeout()
    {
        using var release = new ManualResetEventSlim();
        int scans = 0, refreshes = 0;
        using var probe = new BrowserPlaybackProbe(Dispatcher.CurrentDispatcher, () => 1,
            () =>
            {
                Interlocked.Increment(ref scans);
                release.Wait(TimeSpan.FromSeconds(5));
                return new HashSet<string> { "ego" };
            }, () => refreshes++);
        try
        {
            Assert.IsNull(probe.Read());
            PumpDispatcherUntil(() => refreshes != 0, 2100);
            Assert.AreEqual(0, refreshes);
            Assert.AreEqual(1, Volatile.Read(ref scans));
        }
        finally { release.Set(); }
        PumpDispatcherUntil(() => refreshes > 0, 1500);
        Assert.AreEqual(1, refreshes, "There is no new media event to trigger a retry.");
        Assert.IsTrue(probe.Read()?.SetEquals(["ego"]) == true);
        Assert.AreEqual(1, Volatile.Read(ref scans));
    }

    [STATestMethod]
    public void Bug633_SlowBrowserIsNotOnTheDispatcherAndOnlyTheLatestHintMayStartDiscovery()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int scans = 0, refreshes = 0, connection = 0;
        bool ranOnDispatcher = false;
        IReadOnlySet<string> Scan()
        {
            ranOnDispatcher |= dispatcher.CheckAccess();
            int n = Interlocked.Increment(ref scans);
            if (n == 1)
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(3));
                return new HashSet<string> { "chrome" };
            }
            return new HashSet<string> { n == 2 ? "msedge" : "ego" };
        }
        using var probe = new BrowserPlaybackProbe(dispatcher, () => Volatile.Read(ref connection), Scan, () => refreshes++);
        try
        {
            Assert.IsNull(probe.Read());
            Assert.IsTrue(entered.Wait(1500));
            bool input = false;
            dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => input = true));
            for (int i = 0; i < 40; i++)
            {
                probe.Invalidate();
                Assert.IsNull(probe.Read());
            }
            PumpDispatcherUntil(() => input, 500);
            Assert.IsTrue(input);
            Assert.AreEqual(1, Volatile.Read(ref scans));
            Assert.IsFalse(ranOnDispatcher);
        }
        finally { release.Set(); }

        PumpDispatcherUntil(() => refreshes > 0, 1500);
        Assert.AreEqual(1, refreshes);
        Assert.IsNull(probe.Read(), "The tab changed while Windows was reading it.");
        PumpDispatcherUntil(() => refreshes > 1, 1500);
        Assert.IsTrue(probe.Read()?.SetEquals(["msedge"]) == true);
        for (int i = 0; i < 40; i++) Assert.IsNotNull(probe.Read());
        Assert.AreEqual(2, Volatile.Read(ref scans));
        Interlocked.Increment(ref connection);
        Assert.IsNull(probe.Read(), "Reconnecting must expire the hint before its normal cache timeout.");
        PumpDispatcherUntil(() => refreshes > 2, 1500);
        Assert.IsTrue(probe.Read()?.SetEquals(["ego"]) == true);
        Assert.AreEqual(3, refreshes);
        Assert.IsFalse(ranOnDispatcher);
    }

    [STATestMethod]
    public void Bug633_NoHintsDoNotRescheduleRefreshAndDiscoveryRespectsSleepAndSelection()
    {
        int refreshes = 0, scans = 0;
        using var probe = new BrowserPlaybackProbe(Dispatcher.CurrentDispatcher, () => 0,
            () => { Interlocked.Increment(ref scans); return new HashSet<string>(); }, () => refreshes++);
        Assert.IsNull(probe.Read());
        PumpDispatcherUntil(() => probe.Read() is not null, 1500);
        Assert.AreEqual(0, probe.Read()?.Count);
        Assert.AreEqual(0, refreshes);
        Assert.AreEqual(1, Volatile.Read(ref scans));
        using var web = new YouTubeMusicWebProvider();
        Assert.IsTrue(web.CanDiscover);
        web.SetSelected(true);
        Assert.IsFalse(web.CanDiscover);
        web.SetSelected(false);
        web.Prune(MemoryPruneLevel.DisplayOff);
        Assert.IsFalse(web.CanDiscover);
        web.Prune(MemoryPruneLevel.None);
        Assert.IsTrue(web.CanDiscover);
        web.Discover([], new HashSet<string>());
        Assert.IsFalse(web.CanDiscover);
        web.Dispose();
        Assert.IsFalse(web.CanDiscover);
    }

    [TestMethod]
    public void Bug633_ClosingOneBrowserTabDoesNotDiscardTheNextAndSourceIdIsReadOnce()
    {
        int reads = 0;
        var tabs = MediaSessionCatalog.BrowserSessions(new[] { 1, 2, 3, 4, 5, 6 }, n =>
        {
            reads++;
            return n switch
            {
                1 => throw new System.Runtime.InteropServices.COMException(),
                2 => "chrome.exe",
                3 => throw new ObjectDisposedException("closed"),
                4 => null,
                5 => "cloudmusic.exe",
                _ => "msedge.exe"
            };
        }).ToArray();
        Assert.AreEqual(6, reads);
        CollectionAssert.AreEqual(new[] { 2, 6 }, tabs.Select(t => t.Session).ToArray());
        Assert.AreEqual("chrome.exe", tabs[0].Id);
        Assert.AreEqual("chrome", tabs[0].Family);
        Assert.AreEqual("msedge", tabs[1].Family);
    }

    [TestMethod]
    public async Task Bug633_CancelledBrowserReadDoesNotReachWindows()
    {
        using var catalog = new MediaSessionCatalog();
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => catalog.ReadBrowserSmtcSessionsAsync("chrome", stop.Token));
        Assert.AreEqual(0, (await catalog.ReadBrowserSmtcSessionsAsync("chrome", CancellationToken.None)).Count);
    }

    private static readonly MediaSnapshot VerifiedTab = MediaSnapshot.Disconnected with
    {
        IsConnected = true,
        IsPlaying = true,
        SourceId = "YouTubeMusic.Web:chrome",
    };

    [TestMethod]
    public void Bug446_EgoSpacesNeedOneLiveTrackAndAnExactProcessScope()
    {
        var live = new BrowserSmtcSnapshot("egolite", "Song", "Artist", "", true, 12, 180, DateTimeOffset.UtcNow, null);
        var track = YouTubeMusicWebProvider.GetEgoDiscoveryTrack([live]);
        Assert.IsNotNull(track);
        Assert.IsTrue(YouTubeMusicFavorite.IsCandidateBrowserCaption("Workspace", track, "ego"));
        Assert.IsFalse(YouTubeMusicFavorite.IsCandidateBrowserCaption("Workspace", track));
        Assert.IsFalse(YouTubeMusicFavorite.IsCandidateBrowserCaption("Workspace", track, "chrome"));
        Assert.IsFalse(YouTubeMusicFavorite.IsCandidateBrowserCaption("Workspace", null, "ego"));
        Assert.IsFalse(MediaSourceFilterPolicy.IsAllowed("egolite", SmtcSourceFilterSettings.Default));
        Assert.IsNull(YouTubeMusicWebProvider.GetEgoDiscoveryTrack([]));
        Assert.IsNull(YouTubeMusicWebProvider.GetEgoDiscoveryTrack([live, live]));
        Assert.IsNull(YouTubeMusicWebProvider.GetEgoDiscoveryTrack([live with { IsPlaying = false }]));
        Assert.IsNull(YouTubeMusicWebProvider.GetEgoDiscoveryTrack([live with { SourceId = "chrome.exe" }]));
        Assert.IsNull(YouTubeMusicWebProvider.GetEgoDiscoveryTrack([live with { Artist = " " }]));
        Assert.IsNull(YouTubeMusicWebProvider.GetEgoDiscoveryTrack([live with { Title = "" }]));
        Assert.IsFalse(YouTubeMusicFavorite.MatchesTrack(track with { Title = "Other" }, [], track));
        Assert.IsFalse(YouTubeMusicFavorite.MatchesTrack(track with { Duration = 210 }, [], track));
    }

    [TestMethod]
    public void PlayingVerifiedSourceCanConnectButRawBrowserCannot()
    {
        var filter = SmtcSourceFilterSettings.Default;
        Assert.IsTrue(YouTubeMusicWebProvider.IsEligibleFallback(VerifiedTab, MediaSnapshot.Disconnected, filter));
        Assert.IsFalse(YouTubeMusicWebProvider.IsEligibleFallback(
            VerifiedTab with { SourceId = "chrome.exe" }, MediaSnapshot.Disconnected, filter));
        Assert.IsFalse(YouTubeMusicWebProvider.IsEligibleFallback(
            VerifiedTab with { SourceId = "quark.exe" }, MediaSnapshot.Disconnected, filter));
    }

    [TestMethod]
    public void PausedTabCanRemainSelectedButCannotNewlyTakeOver()
    {
        var filter = SmtcSourceFilterSettings.Default;
        var paused = VerifiedTab with { IsPlaying = false };
        Assert.IsFalse(YouTubeMusicWebProvider.IsEligibleFallback(paused, MediaSnapshot.Disconnected, filter));
        Assert.IsTrue(YouTubeMusicWebProvider.IsEligibleFallback(paused, VerifiedTab, filter));
        Assert.IsFalse(YouTubeMusicWebProvider.IsEligibleFallback(
            paused, VerifiedTab with { SourceId = "YouTubeMusic.Web:msedge" }, filter));
    }

    [TestMethod]
    public void SourceRestrictionsStillApplyToTheVerifiedTab()
    {
        Assert.IsFalse(YouTubeMusicWebProvider.IsEligibleFallback(VerifiedTab, MediaSnapshot.Disconnected,
            new SmtcSourceFilterSettings(true, ["qqmusic.exe"])));
        Assert.IsTrue(YouTubeMusicWebProvider.IsEligibleFallback(VerifiedTab, MediaSnapshot.Disconnected,
            new SmtcSourceFilterSettings(true, ["YouTubeMusic.Web:chrome"])));
    }

    [TestMethod]
    public void AlbumLinkFollowedByReleaseYearIsNotAnArtist()
    {
        var (artists, album) = YouTubeMusicFavorite.ParseByline(
            [(true, "陈奕迅"), (false, " • "), (true, "The Key"), (false, " • 2013年")]);
        CollectionAssert.AreEqual(new[] { "陈奕迅" }, artists);
        Assert.AreEqual("The Key", album);
    }

    [TestMethod]
    public void CollaboratorsArePreservedWithoutAlbumShape()
    {
        var (artists, album) = YouTubeMusicFavorite.ParseByline(
            [(true, "Singer A"), (false, ", "), (true, "Singer B"), (false, " • 2026")]);
        CollectionAssert.AreEqual(new[] { "Singer A", "Singer B" }, artists);
        Assert.AreEqual(string.Empty, album);
    }

    [TestMethod]
    public void PlainTextBylineFallbackPreservesNextTrackWithoutHyperlinks()
    {
        var (artists, album) = YouTubeMusicFavorite.ParseByline(
            [(false, "陈奕迅 • The Key • 2013年")],
            allowPlainTextArtist: true);
        CollectionAssert.AreEqual(new[] { "陈奕迅" }, artists);
        Assert.AreEqual("The Key", album);

        var (topicArtists, topicAlbum) = YouTubeMusicFavorite.ParseByline(
            [(false, "郑润泽"), (false, " • "), (false, "120万次播放")],
            allowPlainTextArtist: true);
        CollectionAssert.AreEqual(new[] { "郑润泽" }, topicArtists);
        Assert.AreEqual(string.Empty, topicAlbum);

        // Polymer ytmusic-player-bar MV byline with split view/like counters (including "700万 人赞").
        var (mvLinkArtists, mvLinkAlbum) = YouTubeMusicFavorite.ParseByline(
            [(true, "酷玩乐队"), (false, "酷玩乐队"), (false, " • "), (false, "13亿次观看"), (false, " • "), (false, "700万 人赞")],
            allowPlainTextArtist: true);
        CollectionAssert.AreEqual(new[] { "酷玩乐队" }, mvLinkArtists);
        Assert.AreEqual(string.Empty, mvLinkAlbum);

        var (mvTextArtists, mvTextAlbum) = YouTubeMusicFavorite.ParseByline(
            [(false, "酷玩乐队 • 13亿次观看 • 700万 人赞")],
            allowPlainTextArtist: true);
        CollectionAssert.AreEqual(new[] { "酷玩乐队" }, mvTextArtists);
        Assert.AreEqual(string.Empty, mvTextAlbum);

        // Polymer split-node album + release year with Chromium UIA inner link text children.
        var (polymerArtists, polymerAlbum) = YouTubeMusicFavorite.ParseByline(
            [(true, "Coldplay"), (false, "Coldplay"), (false, " • "), (true, "Parachutes"), (false, "Parachutes"), (false, " • "), (false, "2000")],
            allowPlainTextArtist: true);
        CollectionAssert.AreEqual(new[] { "Coldplay" }, polymerArtists);
        Assert.AreEqual("Parachutes", polymerAlbum);

        // Real album named "Views" must not be stripped as view-count noise.
        var (drakeArtists, drakeAlbum) = YouTubeMusicFavorite.ParseByline(
            [(true, "Drake"), (false, " • "), (true, "Views"), (false, " • "), (false, "2016")],
            allowPlainTextArtist: true);
        CollectionAssert.AreEqual(new[] { "Drake" }, drakeArtists);
        Assert.AreEqual("Views", drakeAlbum);

        var (yearOnly, _) = YouTubeMusicFavorite.ParseByline(
            [(false, "2024年")],
            allowPlainTextArtist: true);
        Assert.AreEqual(0, yearOnly.Length);
    }

    [TestMethod]
    public void PolymerPlayerBarTimelineExcludesVolumeSliderAndParsesClockAndLikeHost()
    {
        // Polymer host walker must skip internal scoped children (content-info-wrapper / middle-controls)
        // and stop only on the outer <ytmusic-player-bar> ToolBar host.
        Assert.IsFalse(YouTubeMusicFavorite.IsPlayerBarHostCandidate("content-info-wrapper style-scope ytmusic-player-bar", isToolBar: false, isPolymerAnchor: true));
        Assert.IsFalse(YouTubeMusicFavorite.IsPlayerBarHostCandidate("middle-controls style-scope ytmusic-player-bar", isToolBar: false, isPolymerAnchor: true));
        Assert.IsTrue(YouTubeMusicFavorite.IsPlayerBarHostCandidate("style-scope ytmusic-app", isToolBar: true, isPolymerAnchor: true));
        Assert.IsTrue(YouTubeMusicFavorite.IsPlayerBarHostCandidate("style-scope ytmusic-app", isToolBar: false, isPolymerAnchor: true));
        Assert.IsTrue(YouTubeMusicFavorite.IsPlayerBarHostCandidate("ytMusicMiniPlayerHost", isToolBar: false, isPolymerAnchor: false));
        Assert.IsFalse(YouTubeMusicFavorite.IsPlayerBarHostCandidate("style-scope ytmusic-app", isToolBar: true, isPolymerAnchor: false));

        // Playback controls container matches mini-player PLAYBACK_CONTROLS, Polymer left-controls, and Chrome UIA2 ControlView left-controls-buttons.
        Assert.IsTrue(YouTubeMusicFavorite.IsPlaybackControlsContainer("PLAYBACK_CONTROLS", "", ""));
        Assert.IsTrue(YouTubeMusicFavorite.IsPlaybackControlsContainer("", "left-controls", "left-controls style-scope ytmusic-player-bar"));
        Assert.IsTrue(YouTubeMusicFavorite.IsPlaybackControlsContainer("", "", "left-controls-buttons style-scope ytmusic-player-bar"));
        Assert.IsFalse(YouTubeMusicFavorite.IsPlaybackControlsContainer("", "", "right-controls style-scope ytmusic-player-bar"));

        // Volume slider must always be rejected so right-controls 0..100 cannot masquerade as playback progress.
        Assert.IsTrue(YouTubeMusicFavorite.IsVolumeSlider("volume-slider", "volume-slider style-scope ytmusic-player-bar"));
        Assert.IsTrue(YouTubeMusicFavorite.IsVolumeSlider(null, "volume-slider style-scope ytmusic-player-bar"));
        Assert.IsTrue(YouTubeMusicFavorite.IsVolumeSlider(null, null, "音量"));
        Assert.IsTrue(YouTubeMusicFavorite.IsVolumeSlider(null, null, "Volume"));
        Assert.IsFalse(YouTubeMusicFavorite.IsVolumeSlider("progress-bar", "style-scope ytmusic-player-bar", "进度滑块"));

        // Clock text parser handles m:ss, mm:ss, and h:mm:ss cleanly.
        Assert.IsTrue(YouTubeMusicFavorite.TryParsePlaybackClock("0:00 / 4:33", out var pos1, out var dur1));
        Assert.AreEqual(0, pos1);
        Assert.AreEqual(273, dur1);

        Assert.IsTrue(YouTubeMusicFavorite.TryParsePlaybackClock("1:02:05 / 2:10:00", out var pos2, out var dur2));
        Assert.AreEqual(3725, pos2);
        Assert.AreEqual(7800, dur2);

        Assert.IsFalse(YouTubeMusicFavorite.TryParsePlaybackClock("0:00 / 0:00", out _, out _));
        Assert.IsFalse(YouTubeMusicFavorite.TryParsePlaybackClock("13亿次观看", out _, out _));

        // Timeline resolver prefers exact seconds over percentage-only 0..100 range or stale frozen range,
        // and falls back cleanly when range is missing.
        var fromClockOverPercent = YouTubeMusicFavorite.ResolveTimelineSeconds(50, 100, (136, 273));
        Assert.AreEqual((136d, 273d), fromClockOverPercent);

        var fromClockOverStaleRange = YouTubeMusicFavorite.ResolveTimelineSeconds(273, 273, (0, 273));
        Assert.AreEqual((0d, 273d), fromClockOverStaleRange);

        var fromMatchingRange = YouTubeMusicFavorite.ResolveTimelineSeconds(136.4, 273, (136, 273));
        Assert.AreEqual((136.4d, 273d), fromMatchingRange);

        var fromClockOnly = YouTubeMusicFavorite.ResolveTimelineSeconds(null, null, (45, 273));
        Assert.AreEqual((45d, 273d), fromClockOnly);

        // Like host matches both mini-player and Polymer button-shape-like while rejecting thumbs-down.
        Assert.IsTrue(YouTubeMusicFavorite.IsLikeButtonHost("like style-scope ytmusic-like-button-renderer", "button-shape-like", ""));
        Assert.IsTrue(YouTubeMusicFavorite.IsLikeButtonHost("ytLikeButtonViewModelHost", "", ""));
        Assert.IsFalse(YouTubeMusicFavorite.IsLikeButtonHost("dislike style-scope ytmusic-like-button-renderer", "button-shape-dislike", ""));
        Assert.IsTrue(YouTubeMusicFavorite.IsDislikeButtonHost("dislike style-scope ytmusic-like-button-renderer", "button-shape-dislike"));
        Assert.IsFalse(YouTubeMusicFavorite.IsDislikeButtonHost("like style-scope ytmusic-like-button-renderer", "button-shape-like"));
    }

    [TestMethod]
    public void ControlButtonClassifierRecognizesReplayAndLocalizedTransportLabels()
    {
        Assert.AreEqual(YouTubeMusicControlButton.Pause, YouTubeMusicFavorite.ClassifyControlButton("暂停"));
        Assert.AreEqual(YouTubeMusicControlButton.Pause, YouTubeMusicFavorite.ClassifyControlButton("Pause"));
        Assert.AreEqual(YouTubeMusicControlButton.Play, YouTubeMusicFavorite.ClassifyControlButton("播放"));
        Assert.AreEqual(YouTubeMusicControlButton.Replay, YouTubeMusicFavorite.ClassifyControlButton("重播"));
        Assert.AreEqual(YouTubeMusicControlButton.Replay, YouTubeMusicFavorite.ClassifyControlButton("Replay"));
        Assert.AreEqual(YouTubeMusicControlButton.Next, YouTubeMusicFavorite.ClassifyControlButton("下一首歌曲"));
        Assert.AreEqual(YouTubeMusicControlButton.Previous, YouTubeMusicFavorite.ClassifyControlButton("Previous song"));
    }

    [TestMethod]
    public void VerifiedWebTrackQueriesOnceAndPublishesLyricsOnlyForTheSameRecording()
    {
        var source = new RecordingLyricsProvider();
        var builder = new MediaSnapshotBuilder(new LyricsService(source));
        try
        {
            var track = VerifiedTab with { Title = "Song", Artist = "Artist", Position = 10, Duration = 279 };
            var page = new YouTubeMusicPage(0, null!, null!, track, ["Artist"], "id1", null, null, null, "Album");
            var enriched = YouTubeMusicWebProvider.EnrichPageLyrics(builder, page);
            Assert.IsNotNull(enriched.Lyrics);
            Assert.AreEqual("Album", SongLyricsChoice.Request(enriched).Album);
            Assert.IsTrue(enriched.NormalizeLyricsMetadata);
            Assert.IsNotNull(YouTubeMusicWebProvider.EnrichPageLyrics(builder, page with
            {
                Track = track with { Position = 20 }
            }).Lyrics);
            Assert.AreEqual(1, source.Requests.Count);
            Assert.AreEqual("Album", source.Requests[0].Album);
            Assert.AreEqual(279d, source.Requests[0].DurationSeconds);
            Assert.IsNull(YouTubeMusicWebProvider.EnrichPageLyrics(builder, page with { VideoId = "id2" }).Lyrics);
            Assert.AreEqual(2, source.Requests.Count);
        }
        finally { builder.DisposeStandaloneLyrics(); }
    }

    [TestMethod]
    public void SmtcVerificationAndYouTubeVideoIdGuardRejectMismatchedVideosAndInvalidIds()
    {
        var track = VerifiedTab with { Title = "瞬", Artist = "郑润泽", Duration = 246 };
        var page = new YouTubeMusicPage(1, null!, null!, track, ["郑润泽"], "dQw4w9WgXcQ", null, null, null, "瞬");

        var matchingSmtc = new BrowserSmtcSnapshot(
            "chrome.exe", "瞬", "郑润泽 - Topic", "瞬", true, 20, 246, DateTimeOffset.UtcNow, null);
        Assert.IsTrue(YouTubeMusicFavorite.MatchesSmtcTrack(page, matchingSmtc));

        var wrongVideoSmtc = new BrowserSmtcSnapshot(
            "chrome.exe", "B站测试视频", "UP主", "", true, 12, 600, DateTimeOffset.UtcNow, null);
        Assert.IsFalse(YouTubeMusicFavorite.MatchesSmtcTrack(page, wrongVideoSmtc));

        var wrongDurationSmtc = matchingSmtc with { Duration = 310 };
        Assert.IsFalse(YouTubeMusicFavorite.MatchesSmtcTrack(page, wrongDurationSmtc));

        Assert.IsTrue(YouTubeMusicFavorite.IsValidYouTubeVideoId("dQw4w9WgXcQ"));
        Assert.AreEqual("https://i.ytimg.com/vi/dQw4w9WgXcQ/mqdefault.jpg",
            YouTubeMusicFavorite.TryBuildYouTubeThumbnailUrl("dQw4w9WgXcQ"));
        Assert.IsNull(YouTubeMusicFavorite.TryBuildYouTubeThumbnailUrl(""));
        Assert.IsNull(YouTubeMusicFavorite.TryBuildYouTubeThumbnailUrl("short"));
        Assert.IsNull(YouTubeMusicFavorite.TryBuildYouTubeThumbnailUrl("../etc/pass"));
        Assert.IsNull(YouTubeMusicFavorite.TryBuildYouTubeThumbnailUrl("dQw4w9WgXcQ?x=1"));
    }

    [STATestMethod]
    public void Bug752_OnlyMetadataRechecksAnExistingBrowserCoverAndFailurePreservesIt()
    {
        var icon = CreateSolidBitmap(Colors.Gray);
        var real = CreateSolidBitmap(Colors.Orange);
        int calls = 0;
        using var provider = new YouTubeMusicWebProvider(null, null, null, (_, _) =>
            Task.FromResult<(ImageSource?, int)>(++calls switch { 1 => (icon, 1), 2 => (real, 2), _ => (null, 0) }));
        var track = VerifiedTab with { Title = "Iris", Artist = "Test" };
        provider.SetPageForTesting(new YouTubeMusicPage(1, null!, null!, track, ["Test"], "test0000001", null, null, null, "A"));
        provider.EnrichSelectedSnapshot(track);
        PumpDispatcherUntil(() => provider.EnrichSelectedSnapshot(track).Artwork == icon, 1500);
        provider.RefreshBrowserCover();
        Assert.AreSame(icon, provider.EnrichSelectedSnapshot(track).Artwork);
        PumpDispatcherUntil(() => provider.EnrichSelectedSnapshot(track).Artwork == real, 1500);
        provider.RefreshBrowserCover();
        Assert.AreSame(real, provider.EnrichSelectedSnapshot(track).Artwork);
        Assert.AreEqual(3, calls);
    }

    [STATestMethod]
    public void VerifiedWebArtworkClearsImmediatelyOnTrackSwitchAndRejectsLateOldTrackCover()
    {
        var cover1 = CreateSolidBitmap(Color.FromRgb(0xE0, 0x30, 0x30));
        var cover2 = CreateSolidBitmap(Color.FromRgb(0x20, 0x90, 0xE0));
        var track1Gate = new TaskCompletionSource<(ImageSource? Image, int Hash)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var track1Cancelled = false;
        var loadCalls = 0;

        using var provider = new YouTubeMusicWebProvider(
            catalog: null,
            lyricsService: null,
            onlineArtworkService: null,
            artworkLoaderOverride: async (page, token) =>
            {
                Interlocked.Increment(ref loadCalls);
                if (page.VideoId == "track000001")
                {
                    using var reg = token.Register(() =>
                    {
                        track1Cancelled = true;
                        track1Gate.TrySetResult((cover1, 101));
                    });
                    return await track1Gate.Task.ConfigureAwait(false);
                }

                return (cover2, 202);
            });

        var published = new List<MediaSnapshot?>();
        provider.SnapshotChanged += (_, snap) => published.Add(snap);

        var track1 = VerifiedTab with { Title = "我知道", Artist = "BY2", Position = 5, Duration = 230 };
        var page1 = new YouTubeMusicPage(1, null!, null!, track1, ["BY2"], "track000001", null, null, null, "16未成年");
        provider.SetPageForTesting(page1, selected: true);

        // First enrichment starts async artwork lookup for Track 1 without blocking.
        var initial1 = provider.EnrichSelectedSnapshot(track1);
        Assert.IsNull(initial1.Artwork);
        Assert.AreEqual(1, Volatile.Read(ref loadCalls));

        // Switch immediately to Track 2 while Track 1's artwork lookup is still in flight.
        var track2 = VerifiedTab with { Title = "瞬", Artist = "郑润泽", Position = 1, Duration = 246 };
        var page2 = new YouTubeMusicPage(1, null!, null!, track2, ["郑润泽"], "track000002", null, null, null, "瞬");
        provider.SetPageForTesting(page2, selected: true);

        // Track 1's lookup must be cancelled and Track 2 starts with clean null artwork (zero cross-track bleed).
        var initial2 = provider.EnrichSelectedSnapshot(track2);
        Assert.IsTrue(track1Cancelled, "Switching tracks must cancel the previous track's in-flight artwork lookup.");
        Assert.IsNull(initial2.Artwork, "Track 2 must never inherit Track 1's cover.");

        PumpDispatcherUntil(() => published.Count > 0 && provider.EnrichSelectedSnapshot(track2).Artwork is not null, 2000);

        var enriched2 = provider.EnrichSelectedSnapshot(track2);
        Assert.AreSame(cover2, enriched2.Artwork, "Track 2 must display only Track 2's verified cover.");
        Assert.AreEqual(2, Volatile.Read(ref loadCalls));

        // Re-enriching the same recording hits cache without re-fetching.
        var cached2 = provider.EnrichSelectedSnapshot(track2);
        Assert.AreSame(cover2, cached2.Artwork);
        Assert.AreEqual(2, Volatile.Read(ref loadCalls));
        Assert.AreEqual(1, provider.CachedArtworkCount);

        // Idle prune clears artwork cache.
        provider.Prune(MemoryPruneLevel.Idle);
        Assert.AreEqual(0, provider.CachedArtworkCount);
    }

    [TestMethod]
    public void EndOfTrackPollPolicyAcceleratesNearEndForcesRebindAndRecoversFromStalls()
    {
        var t0 = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
        var trackEnd = VerifiedTab with
        {
            Title = "落花流水",
            Artist = "陈奕迅",
            Position = 238,
            Duration = 240,
            TimelineUpdatedAt = t0
        };
        var pageEnd = new YouTubeMusicPage(10, null!, null!, trackEnd, ["陈奕迅"], "vid00000001", null, null, null, "Life Continues");

        // 1. Even under Idle prune, approaching the final 3 seconds accelerates polling to 500ms (RULE-05).
        var normalIdle = YouTubeMusicWebPollPolicy.ResolvePollInterval(
            pageEnd with { Track = trackEnd with { Position = 60 } },
            idlePruned: true,
            hardwareMultiplier: 1.5,
            now: t0);
        Assert.AreEqual(TimeSpan.FromMilliseconds(4500), normalIdle);

        var nearEndIdle = YouTubeMusicWebPollPolicy.ResolvePollInterval(
            pageEnd,
            idlePruned: true,
            hardwareMultiplier: 1.5,
            now: t0);
        Assert.AreEqual(TimeSpan.FromMilliseconds(500), nearEndIdle);

        // 2. Identical frozen reading at 239/240 for >= 2.5s triggers forced document rebind (never silently dropped!).
        var atLastSecond = pageEnd with { Track = trackEnd with { Position = 239, TimelineUpdatedAt = t0 } };
        var sameReadingLater = atLastSecond with { Track = atLastSecond.Track with { TimelineUpdatedAt = t0.AddSeconds(3) } };
        Assert.IsFalse(YouTubeMusicWebPollPolicy.HasTrackOrClockChanged(atLastSecond, sameReadingLater));
        Assert.IsFalse(YouTubeMusicWebPollPolicy.ShouldForceDocumentRebind(atLastSecond, sameReadingLater, t0, t0.AddSeconds(1)));
        Assert.IsTrue(YouTubeMusicWebPollPolicy.ShouldForceDocumentRebind(atLastSecond, sameReadingLater, t0, t0.AddSeconds(3)));

        // 3. VideoId or Track change or single-track loop back to 0 is ALWAYS detected as changed.
        var nextSongSameTitle = atLastSecond with { VideoId = "vid00000002" };
        Assert.IsTrue(YouTubeMusicWebPollPolicy.HasTrackOrClockChanged(atLastSecond, nextSongSameTitle));
        var loopedToStart = atLastSecond with { Track = atLastSecond.Track with { Position = 0 } };
        Assert.IsTrue(YouTubeMusicWebPollPolicy.HasTrackOrClockChanged(atLastSecond, loopedToStart));

        // 4. Stalled at last second while Chrome SMTC moved to next song -> ClearStalePage (never stuck on old song!).
        var smtcNextSong = new BrowserSmtcSnapshot("chrome.exe", "瞬", "郑润泽", "瞬", true, 2, 246, t0.AddSeconds(3), null);
        var movedResolution = YouTubeMusicWebPollPolicy.ResolveStalledSnapshot(
            atLastSecond, [smtcNextSong], t0, t0.AddSeconds(3));
        Assert.AreEqual(YouTubeMusicStallResolutionKind.ClearStalePage, movedResolution.Kind);

        // 5. Stalled at last second while Chrome SMTC reports Paused -> flip IsPlaying=false immediately.
        var smtcPaused = new BrowserSmtcSnapshot("chrome.exe", "落花流水", "陈奕迅", "Life Continues", false, 240, 240, t0.AddSeconds(3), null);
        var pausedResolution = YouTubeMusicWebPollPolicy.ResolveStalledSnapshot(
            atLastSecond, [smtcPaused], t0, t0.AddSeconds(3));
        Assert.AreEqual(YouTubeMusicStallResolutionKind.PublishUpdated, pausedResolution.Kind);
        Assert.IsFalse(pausedResolution.UpdatedTrack!.IsPlaying);
        Assert.AreEqual(240, pausedResolution.UpdatedTrack.Position);

        // 6. Background tab UIA froze mid-track while Chrome SMTC still plays the same song -> advance clock from SMTC.
        var midTrack = pageEnd with { Track = trackEnd with { Position = 100, TimelineUpdatedAt = t0 } };
        var smtcAdvancing = new BrowserSmtcSnapshot("chrome.exe", "落花流水", "陈奕迅", "Life Continues", true, 105, 240, t0.AddSeconds(5), null);
        var advanceResolution = YouTubeMusicWebPollPolicy.ResolveStalledSnapshot(
            midTrack, [smtcAdvancing], t0, t0.AddSeconds(5));
        Assert.AreEqual(YouTubeMusicStallResolutionKind.PublishUpdated, advanceResolution.Kind);
        Assert.IsTrue(advanceResolution.ClockAdvanced);
        Assert.AreEqual(105, advanceResolution.UpdatedTrack!.Position);

        // 7. No SMTC available and frozen past track end >= 3.5s -> freeze to paused at Duration instead of looping/playing forever.
        var noSmtcResolution = YouTubeMusicWebPollPolicy.ResolveStalledSnapshot(
            atLastSecond, null, t0, t0.AddSeconds(4));
        Assert.AreEqual(YouTubeMusicStallResolutionKind.PublishUpdated, noSmtcResolution.Kind);
        Assert.IsFalse(noSmtcResolution.UpdatedTrack!.IsPlaying);
        Assert.AreEqual(240, noSmtcResolution.UpdatedTrack.Position);

        // 8. Repeated identical frozen raw UIA reading stays suppressed instead of oscillating back to Playing,
        // while any real position or track change clears suppression immediately.
        var suppressedSignature = YouTubeMusicWebPollPolicy.BuildRawSampleSignature(atLastSecond);
        Assert.IsTrue(YouTubeMusicWebPollPolicy.IsSuppressedStalledSample(sameReadingLater, suppressedSignature));
        Assert.IsFalse(YouTubeMusicWebPollPolicy.IsSuppressedStalledSample(loopedToStart, suppressedSignature));
        Assert.IsFalse(YouTubeMusicWebPollPolicy.IsSuppressedStalledSample(nextSongSameTitle, suppressedSignature));

        // 9. BrowserProcesses includes ego browser consistently with WebBrowsers.
        CollectionAssert.AreEqual(new[] { "ego", "egolite" }, YouTubeMusicFavorite.BrowserProcesses("ego.exe"));
        CollectionAssert.AreEqual(new[] { "ego", "egolite" }, YouTubeMusicFavorite.BrowserProcesses("YouTubeMusic.Web:ego"));
    }

    [STATestMethod]
    public void RepeatedFrozenPageCannotUndoVerifiedPlayingClockOrLoopCorrection()
    {
        var start = DateTimeOffset.UnixEpoch;
        var raw = VerifiedTab with
        {
            Title = "Track", Artist = "Singer", Position = 100, Duration = 240, TimelineUpdatedAt = start
        };
        var frozen = new YouTubeMusicPage(10, null!, null!, raw, ["Singer"], "vid00000001", null, null, null, "Album");
        using var provider = new YouTubeMusicWebProvider();
        provider.SetPageForTesting(frozen);
        var playing = new BrowserSmtcSnapshot("chrome.exe", "Track", "Singer", "Album", true, 105, 240,
            start.AddSeconds(5), null);
        provider.ApplyReadResultForTesting(frozen, [playing], start.AddSeconds(5));
        Assert.AreEqual(105, provider.SelectedPage!.Track.Position);

        // No expensive cross-process read on the next ordinary poll.
        var signature = YouTubeMusicWebPollPolicy.BuildRawSampleSignature(frozen);
        Assert.IsFalse(YouTubeMusicWebPollPolicy.ShouldCheckBrowserClock(
            provider.SelectedPage, frozen, signature, start.AddSeconds(5), start.AddSeconds(6)));
        Assert.IsTrue(YouTubeMusicWebPollPolicy.ShouldCheckBrowserClock(
            provider.SelectedPage, frozen, signature, start.AddSeconds(5), start.AddSeconds(10)));
        provider.ApplyReadResultForTesting(frozen, null, start.AddSeconds(6));
        Assert.AreEqual(105, provider.SelectedPage!.Track.Position);
        provider.ApplyReadResultForTesting(frozen,
            [playing with { Position = 1, TimelineUpdatedAt = start.AddSeconds(10) }], start.AddSeconds(10));
        Assert.AreEqual(1, provider.SelectedPage!.Track.Position);
        provider.ApplyReadResultForTesting(frozen, null, start.AddSeconds(11));
        Assert.AreEqual(1, provider.SelectedPage!.Track.Position);

        var recovered = frozen with { Track = raw with { Position = 3, TimelineUpdatedAt = start.AddSeconds(12) } };
        provider.ApplyReadResultForTesting(recovered, null, start.AddSeconds(12));
        Assert.AreEqual(3, provider.SelectedPage!.Track.Position);
    }

    [STATestMethod]
    public void FrozenEndOfTrackResumesOnlyOnFreshMatchingPlaybackEvidence()
    {
        var start = DateTimeOffset.UnixEpoch;
        var raw = VerifiedTab with
        {
            Title = "Track", Artist = "Singer", Position = 239, Duration = 240, TimelineUpdatedAt = start
        };
        var frozen = new YouTubeMusicPage(10, null!, null!, raw, ["Singer"], "vid00000001", null, null, null, "Album");
        using var provider = new YouTubeMusicWebProvider();
        provider.SetPageForTesting(frozen);
        var paused = new BrowserSmtcSnapshot("chrome.exe", "Track", "Singer", "Album", false, 240, 240,
            start.AddSeconds(3), null);
        provider.ApplyReadResultForTesting(frozen, [paused], start.AddSeconds(3));
        Assert.IsFalse(provider.SelectedPage!.Track.IsPlaying);
        Assert.IsTrue(YouTubeMusicWebPollPolicy.ShouldCheckBrowserClock(
            provider.SelectedPage, frozen, YouTubeMusicWebPollPolicy.BuildRawSampleSignature(frozen),
            start.AddSeconds(3), start.AddSeconds(4)));
        var resumed = paused with { IsPlaying = true, Position = 2 };
        provider.ApplyReadResultForTesting(frozen, [resumed], start.AddSeconds(4));
        Assert.IsFalse(provider.SelectedPage!.Track.IsPlaying);
        provider.ApplyReadResultForTesting(frozen, [resumed], start.AddSeconds(25));
        Assert.IsFalse(provider.SelectedPage!.Track.IsPlaying);
        provider.ApplyReadResultForTesting(frozen,
            [resumed with { TimelineUpdatedAt = start.AddSeconds(26) }], start.AddSeconds(26));
        Assert.IsTrue(provider.SelectedPage!.Track.IsPlaying);
        Assert.AreEqual(2, provider.SelectedPage!.Track.Position);
        provider.ApplyReadResultForTesting(frozen, null, start.AddSeconds(27));
        Assert.AreEqual(2, provider.SelectedPage!.Track.Position);

        provider.ApplyReadResultForTesting(frozen, [resumed with { Title = "Other" }], start.AddSeconds(31));
        Assert.IsNull(provider.SelectedPage);
    }

    [STATestMethod]
    public void DismissedFrozenStalePageCannotReconnectLoopUntilGenuineNewTrackArrives()
    {
        var t0 = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
        using var provider = new YouTubeMusicWebProvider();
        var published = new List<MediaSnapshot?>();
        provider.SnapshotChanged += (_, snap) => published.Add(snap);

        var frozenTrackA = VerifiedTab with
        {
            Title = "落花流水",
            Artist = "陈奕迅",
            Position = 239,
            Duration = 240,
            TimelineUpdatedAt = t0
        };
        var pageA = new YouTubeMusicPage(10, null!, null!, frozenTrackA, ["陈奕迅"], "vid00000001", null, null, null, "Life Continues");
        provider.SetPageForTesting(pageA, selected: true);

        // 3s later: UIA still returns frozen Track A at 239/240 while Chrome SMTC moved to Track B.
        var smtcTrackB = new BrowserSmtcSnapshot("chrome.exe", "瞬", "郑润泽", "瞬", true, 2, 246, t0.AddSeconds(3), null);
        provider.ApplyReadResultForTesting(
            pageA with { Track = frozenTrackA with { TimelineUpdatedAt = t0.AddSeconds(3) } },
            [smtcTrackB],
            t0.AddSeconds(3));

        // ClearStalePage emits null once and disconnects.
        Assert.AreEqual(1, published.Count);
        Assert.IsNull(published[0]);
        Assert.IsNull(provider.SelectedPage);

        // MediaSessionService deselects the provider after receiving null.
        provider.SetSelected(false);

        // Subsequent Discover / poll reading the EXACT SAME frozen Track A must be suppressed (zero 2.5s reconnect flicker loop).
        provider.ApplyReadResultForTesting(
            pageA with { Track = frozenTrackA with { TimelineUpdatedAt = t0.AddSeconds(4) } },
            [smtcTrackB],
            t0.AddSeconds(4),
            isDiscovery: true);
        Assert.AreEqual(1, published.Count, "Frozen stale sample must not be republished on re-discovery.");
        Assert.IsNull(provider.SelectedPage);

        // As soon as UIA produces a genuine new track (Track B), dismissal clears and Track B publishes immediately.
        var trackB = VerifiedTab with
        {
            Title = "瞬",
            Artist = "郑润泽",
            Position = 5,
            Duration = 246,
            TimelineUpdatedAt = t0.AddSeconds(5)
        };
        var pageB = new YouTubeMusicPage(10, null!, null!, trackB, ["郑润泽"], "vid00000002", null, null, null, "瞬");
        provider.ApplyReadResultForTesting(pageB, [smtcTrackB], t0.AddSeconds(5), isDiscovery: true);
        Assert.AreEqual(2, published.Count);
        Assert.AreEqual("瞬", published[1]!.Title);
    }

    [TestMethod]
    public void SourcePolicyCopyIsAlignedAcrossAllThreeLocalesWithoutDeadKeys()
    {
        var zhHans = new LanguageTable();
        var zhHant = new LanguageTable();
        var en = new LanguageTable();
        StringsZhHans.Register(zhHans);
        StringsZhHant.Register(zhHant);
        StringsEn.Register(en);
        var zh = zhHans.Build();
        var tw = zhHant.Build();
        var us = en.Build();

        Assert.AreEqual(zh.Count, tw.Count);
        Assert.AreEqual(zh.Count, us.Count);

        foreach (var deadKey in new[]
                 {
                     "Media.BrowserAutoFollow.Title",
                     "Media.BrowserAutoFollow.Description",
                     "Onboarding.FirstRun.AppliedWeb",
                     "Onboarding.FirstRun.OptionWeb",
                     "Onboarding.PostUpdate.BrowserFollowActive",
                     "Onboarding.PostUpdate.BrowserFollowFeedbackOff",
                     "Onboarding.PostUpdate.BrowserFollowFeedbackOn",
                     "Onboarding.PostUpdate.EnableBrowserFollow"
                 })
        {
            Assert.IsFalse(zh.ContainsKey(deadKey), $"Dead key still present in ZhHans: {deadKey}");
            Assert.IsFalse(tw.ContainsKey(deadKey), $"Dead key still present in ZhHant: {deadKey}");
            Assert.IsFalse(us.ContainsKey(deadKey), $"Dead key still present in En: {deadKey}");
        }

        Assert.IsTrue(zh.ContainsKey("Media.AllowOtherSources.Title"));
        Assert.IsTrue(tw.ContainsKey("Media.AllowOtherSources.Title"));
        Assert.IsTrue(us.ContainsKey("Media.AllowOtherSources.Title"));
        Assert.IsTrue(zh.ContainsKey("Panel.Connect.EnableWebSources"));
        Assert.IsTrue(tw.ContainsKey("Panel.Connect.EnableWebSources"));
        Assert.IsTrue(us.ContainsKey("Panel.Connect.EnableWebSources"));
        Assert.IsTrue(zh.ContainsKey("Panel.Repeat.NetEaseUnavailable"));
        Assert.IsTrue(tw.ContainsKey("Panel.Repeat.NetEaseUnavailable"));
        Assert.IsTrue(us.ContainsKey("Panel.Repeat.NetEaseUnavailable"));
        StringAssert.Contains(us["Panel.Connect.WebGuide"], "Media & alerts");
        StringAssert.Contains(zh["Onboarding.FirstRun.AppliedDesktop"], "设置 → 媒体与通知");
        Assert.IsFalse(zh["Onboarding.FirstRun.AppliedDesktop"].Contains("网页播歌时也可一键切源", StringComparison.Ordinal));
        Assert.IsFalse(zh["Panel.Connect.BrowserPlayingHint"].Contains("自动跟随网页播放", StringComparison.Ordinal));

        // Web guide offers one-click opt-in when AllowOtherMediaSources is off, and switches to Reconnect once enabled.
        var webGuide = ConnectionPanelStatePolicy.FindManualGuide("web");
        var netEaseGuide = ConnectionPanelStatePolicy.FindManualGuide("netease");
        Assert.IsTrue(ConnectionPanelStatePolicy.ShouldOfferEnableWebSourcesAction(webGuide, allowOtherMediaSources: false));
        Assert.IsFalse(ConnectionPanelStatePolicy.ShouldOfferEnableWebSourcesAction(webGuide, allowOtherMediaSources: true));
        Assert.IsFalse(ConnectionPanelStatePolicy.ShouldOfferEnableWebSourcesAction(netEaseGuide, allowOtherMediaSources: false));

        // Chrome/Edge installed music PWAs (_crx_ app IDs) are recognized as dedicated music apps and never as generic browsers,
        // while video-site PWAs (e.g. Bilibili) remain blocked by default to protect against video hijack.
        foreach (var (aumid, expectedFamily, expectedName) in new[]
                 {
                     ("Chrome._crx_hdlinipmgijhmcflchogagdngjpcmmhp", "youtubemusic", "YouTube Music"),
                     ("MSEdge._crx_inhdpcdmembkijpcekdcaaaodakbiban", "youtubemusic", "YouTube Music"),
                     ("Chrome._crx_mlagnjgnlogjknoojlbndlaohlggdfip", "spotify", "Spotify"),
                     ("MSEdge._crx_nngbgaajkppeekbfcbcoelgkjbhchpac", "applemusic", "Apple Music"),
                     ("Chrome._crx_lhcgghjljfebdbicadjanajjcddjjoef", "netease", MediaSourceNameFormatter.GetDisplayName("cloudmusic.exe", "Unknown")),
                     ("MSEdge._crx_difmhklfbejcgiocghhcofgeaoljlecj", "qqmusic", MediaSourceNameFormatter.GetDisplayName("QQMusic.exe", "Unknown"))
                 })
        {
            Assert.IsTrue(MediaSourceKindPolicy.IsDedicatedMusicWebApp(aumid), aumid);
            Assert.IsTrue(MediaSourceKindPolicy.IsSupportedMusicSource(aumid), aumid);
            Assert.IsFalse(MediaSourceKindPolicy.IsBrowser(aumid), aumid);
            Assert.IsFalse(MediaSourceKindPolicy.IsBlockedSource(aumid, allowOtherMediaSources: false), aumid);
            Assert.AreEqual(expectedFamily, MediaSourceKindPolicy.TryResolveCanonicalFamily(aumid), aumid);
            Assert.AreEqual(expectedName, MediaSourceNameFormatter.GetDisplayName(aumid, "Unknown"), aumid);
        }

        const string bilibiliPwa = "Chrome._crx_lbcjgenimblbafdkichkjmgoloijdbmh";
        Assert.IsFalse(MediaSourceKindPolicy.IsDedicatedMusicWebApp(bilibiliPwa));
        Assert.IsTrue(MediaSourceKindPolicy.IsBrowser(bilibiliPwa));
        Assert.IsTrue(MediaSourceKindPolicy.IsBlockedSource(bilibiliPwa, allowOtherMediaSources: false));
        Assert.IsTrue(MediaSourceKindPolicy.IsExcludedFromAutomaticSelection(bilibiliPwa, null, allowOtherMediaSources: true));

        // RunningPlayerDiagnosticPolicy keeps PotPlayer/VLC quiet when AllowOtherMediaSources is off, and surfaces them on opt-in.
        var quietDiag = RunningPlayerDiagnosticPolicy.Evaluate(
            runningProcessNames: ["PotPlayerMini64", "vlc"],
            audioSessionProcessNames: ["PotPlayerMini64"],
            activeSessionSourceIds: [],
            discoveredSourceIds: [],
            filterSettings: SmtcSourceFilterSettings.Default);
        Assert.AreEqual(0, quietDiag.Count);

        var optInDiag = RunningPlayerDiagnosticPolicy.Evaluate(
            runningProcessNames: ["PotPlayerMini64", "vlc"],
            audioSessionProcessNames: ["PotPlayerMini64"],
            activeSessionSourceIds: [],
            discoveredSourceIds: [],
            filterSettings: new SmtcSourceFilterSettings(false, [], AllowOtherMediaSources: true));
        Assert.AreEqual(2, optInDiag.Count);
    }

    [STATestMethod]
    public void Bug723_YouTubeMusicPwaDetectionDiagnosticAndTrackSwitchReconnect()
    {
        // 1. Space-separated YouTube Music desktop/PWA AUMIds and process resolver stay aligned (including pear-desktop).
        Assert.IsTrue(MediaSourceKindPolicy.IsDedicatedMusicWebApp("YouTube Music.exe"));
        Assert.IsTrue(MediaSourceKindPolicy.IsSupportedMusicSource("YouTube Music"));
        Assert.AreEqual("youtubemusic", MediaSourceKindPolicy.TryResolveCanonicalFamily("YouTube Music.exe"));
        var resolver = new AFMediaBar.Classes.Services.Audio.MediaSourceProcessResolver();
        var ytmProcesses = resolver.ResolveProcessNames("YouTube Music");
        Assert.IsTrue(ytmProcesses.Contains("YouTube Music", StringComparer.OrdinalIgnoreCase));
        var pearProcesses = resolver.ResolveProcessNames("pear-desktop");
        Assert.IsTrue(pearProcesses.Contains("pear-desktop", StringComparer.OrdinalIgnoreCase));

        // 2. Manual connection guide includes YouTube Music with non-empty localized guidance and without web-only opt-in action.
        var ytmGuide = ConnectionPanelStatePolicy.FindManualGuide("youtubemusic");
        Assert.IsNotNull(ytmGuide);
        Assert.IsFalse(ConnectionPanelStatePolicy.ShouldOfferEnableWebSourcesAction(ytmGuide, allowOtherMediaSources: false));

        // 3. RunningPlayerDiagnosticPolicy surfaces both standalone YouTube Music wrappers and blocked/empty-title Chrome/Edge PWAs,
        // while staying completely quiet for ordinary Chrome users without any YouTube Music session.
        var standaloneDiag = RunningPlayerDiagnosticPolicy.Evaluate(
            runningProcessNames: ["YouTube Music"],
            audioSessionProcessNames: ["YouTube Music"],
            activeSessionSourceIds: [],
            discoveredSourceIds: [],
            filterSettings: SmtcSourceFilterSettings.Default);
        Assert.AreEqual(1, standaloneDiag.Count);
        Assert.AreEqual("youtubemusic", standaloneDiag[0].PlayerId);
        Assert.AreEqual(PlayerDiagnosticState.PlayingWithoutSmtc, standaloneDiag[0].EffectiveState);

        const string edgePwaId = "MSEdge._crx_cinhimbnkkaeohfgghhklpknlkffjgod";
        var pwaBlockedDiag = RunningPlayerDiagnosticPolicy.Evaluate(
            runningProcessNames: ["msedge"],
            audioSessionProcessNames: ["msedge"],
            activeSessionSourceIds: [],
            discoveredSourceIds: [edgePwaId],
            filterSettings: new SmtcSourceFilterSettings(true, ["cloudmusic.exe"]));
        Assert.AreEqual(1, pwaBlockedDiag.Count);
        Assert.AreEqual("youtubemusic", pwaBlockedDiag[0].PlayerId);
        Assert.AreEqual(PlayerDiagnosticState.FilteredByAllowList, pwaBlockedDiag[0].EffectiveState);

        var ordinaryChromeDiag = RunningPlayerDiagnosticPolicy.Evaluate(
            runningProcessNames: ["chrome", "msedge"],
            audioSessionProcessNames: ["chrome"],
            activeSessionSourceIds: [],
            discoveredSourceIds: ["chrome.exe"],
            filterSettings: SmtcSourceFilterSettings.Default);
        Assert.AreEqual(0, ordinaryChromeDiag.Count);

        // 4. During a track switch (SMTC already on Song B while UIA briefly returns null), null-hold starts from first null read,
        // keeps 500 ms fast polling even under Idle and across PollSelected ticks, and still releases after 2200 ms.
        var t0 = new DateTimeOffset(2026, 12, 25, 15, 30, 0, TimeSpan.Zero);
        var midTrack = VerifiedTab with { SourceId = "YouTubeMusic.Web:msedge", Title = "Song A", Artist = "Artist A", Position = 60, Duration = 210, TimelineUpdatedAt = t0 };
        var midPage = new YouTubeMusicPage(10, null!, null!, midTrack, ["Artist A"], "vid00000001", null, null, null, "Album");
        var smtcTrackB = new BrowserSmtcSnapshot("msedge.exe", "Song B", "Artist B", "Album B", true, 1, 220, t0.AddSeconds(1), null);
        Assert.IsTrue(YouTubeMusicWebPollPolicy.ShouldHoldNullRead(midPage, [smtcTrackB], elapsedSinceLastSeenMs: 1_000));
        Assert.IsTrue(YouTubeMusicWebPollPolicy.ShouldHoldNullRead(midPage, [smtcTrackB], elapsedSinceLastSeenMs: 2_100));
        Assert.IsFalse(YouTubeMusicWebPollPolicy.ShouldHoldNullRead(midPage, [smtcTrackB], elapsedSinceLastSeenMs: 2_200));
        Assert.AreEqual(TimeSpan.FromMilliseconds(500),
            YouTubeMusicWebPollPolicy.ResolvePollInterval(midPage, idlePruned: true, hardwareMultiplier: 2.0, now: t0, holdingNullTransition: true));

        using (var idleNullProvider = new YouTubeMusicWebProvider())
        {
            idleNullProvider.SetPageForTesting(midPage, selected: true);
            idleNullProvider.Prune(MemoryPruneLevel.Idle);
            idleNullProvider.ApplyReadResultForTesting(null, [smtcTrackB], t0.AddSeconds(3));
            Assert.IsNotNull(idleNullProvider.SelectedPage, "First null read under Idle must hold rather than drop immediately.");
            Assert.AreEqual(TimeSpan.FromMilliseconds(500), idleNullProvider.CurrentPollIntervalForTesting);
            idleNullProvider.RunPollTickForTesting();
            Assert.AreEqual(TimeSpan.FromMilliseconds(500), idleNullProvider.CurrentPollIntervalForTesting,
                "PollSelected must not overwrite the 500 ms fast retry interval while holding a null transition.");
        }

        // 5. Ordinary unrelated browser activity must NEVER bypass the 5s / 15s discovery cooldown (zero 600 ms UIA scan storm).
        using (var ordinaryProvider = new YouTubeMusicWebProvider())
        {
            ordinaryProvider.Discover([], new HashSet<string>());
            Assert.IsFalse(ordinaryProvider.CanDiscover);
            ordinaryProvider.NotifyBrowserActivity("chrome");
            Assert.IsFalse(ordinaryProvider.CanDiscover, "Ordinary Chrome traffic with no recent YTM disconnect must honor cooldown.");

            ordinaryProvider.Prune(MemoryPruneLevel.Idle);
            ordinaryProvider.NotifyBrowserActivity("chrome");
            Assert.IsFalse(ordinaryProvider.CanDiscover, "Idle Chrome traffic with no recent YTM disconnect must honor 15s cooldown.");
        }

        // 6. After DismissStalledPage disconnects from msedge, msedge recovery events clear cooldown (subject to 600 ms floor)
        // while another browser (chrome) still honors cooldown.
        var nearEndTrack = midTrack with { Position = 209 };
        var nearEndPage = midPage with { Track = nearEndTrack };
        using var provider = new YouTubeMusicWebProvider();
        provider.SetPageForTesting(nearEndPage, selected: true);
        provider.ApplyReadResultForTesting(
            nearEndPage with { Track = nearEndTrack with { TimelineUpdatedAt = t0.AddSeconds(3) } },
            [smtcTrackB],
            t0.AddSeconds(3));
        Assert.IsNull(provider.SelectedPage, "Stalled end-of-track page while SMTC moved on must disconnect via DismissStalledPage.");
        provider.SetSelected(false);
        Assert.IsFalse(provider.CanDiscover, "DismissStalledPage initially imposes discovery cooldown.");
        Assert.IsTrue(provider.IsRecentDisconnectedBrowser("msedge"));
        Assert.IsFalse(provider.IsRecentDisconnectedBrowser("chrome"));

        provider.NotifyBrowserActivity("chrome");
        Assert.IsFalse(provider.CanDiscover, "Unrelated browser activity must not clear msedge's post-disconnect cooldown.");

        provider.NotifyBrowserActivity("msedge", allowCooldownClear: false);
        Assert.IsFalse(provider.CanDiscover, "Pause/close browser notifications must not clear discovery cooldown.");

        provider.NotifyBrowserActivity("msedge");
        Assert.IsTrue(provider.CanDiscover, "Track-change activity from the recently disconnected browser must clear cooldown for automatic reconnect.");

        // Rapid burst immediately after a fresh Discover stays throttled inside ActivityDiscoveryFloorMilliseconds.
        provider.Discover([], new HashSet<string>());
        Assert.IsFalse(provider.CanDiscover);
        provider.NotifyBrowserActivity("msedge");
        Assert.IsFalse(provider.CanDiscover, "Rapid browser events right after a discovery scan must stay throttled inside the 600 ms floor.");
    }

    private static BitmapSource CreateSolidBitmap(Color color)
    {
        var bitmap = new WriteableBitmap(64, 64, 96, 96, PixelFormats.Bgra32, null);
        var pixels = new byte[64 * 64 * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = 255;
        }
        bitmap.WritePixels(new System.Windows.Int32Rect(0, 0, 64, 64), pixels, 64 * 4, 0);
        bitmap.Freeze();
        return bitmap;
    }

    private static void PumpDispatcherUntil(Func<bool> condition, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition() && Environment.TickCount64 < deadline)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            if (!condition())
                Thread.Sleep(10);
        }
    }

    private sealed class RecordingLyricsProvider : ILyricsProvider
    {
        public string SourceName => LyricsSourceCatalog.Lrclib;
        public List<LyricsRequest> Requests { get; } = [];
        public Task<LyricsResult?> GetLyricsAsync(LyricsRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult<LyricsResult?>(Requests.Count == 1
                ? new LyricsResult(SourceName, LyricsTextParser.Parse("[00:10.00]test line")) : null);
        }
    }
}
