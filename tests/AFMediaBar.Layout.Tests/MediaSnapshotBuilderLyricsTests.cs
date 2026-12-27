using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class MediaSnapshotBuilderLyricsTests
{
    [TestMethod]
    [DataRow("Spotify.exe")]
    [DataRow("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify")]
    public async Task Bug640_SpotifyFillingInPlaybackMetadataKeepsTheLineUntilAReplacementArrives(string source)
    {
        var paused = new LyricsResult("QQMusic", LyricsTextParser.Parse("[00:01]Before\n[00:15]Second"));
        var corrected = new LyricsResult("QQMusic", LyricsTextParser.Parse("[00:02]After\n[00:16]Second"));
        var pending = new TaskCompletionSource<LyricsResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new RecordingProvider(respond: r => r.DurationSeconds is null
            ? Task.FromResult<LyricsResult?>(paused) : pending.Task);
        var builder = new MediaSnapshotBuilder(new LyricsService(provider));
        LyricsResult? Read(string album, double duration) =>
            builder.GetLyrics("spotify-session", source, "Same", "Singer", album, 8, duration, false);
        try
        {
            Assert.AreSame(paused, Read("", 0));
            Assert.AreSame(paused, Read("Studio", 200));
            Assert.AreSame(paused, Read("Studio", 200.03));
            Assert.AreEqual(2, provider.Requests.Count);
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            builder.EnrichmentCompleted += () => done.TrySetResult();
            pending.SetResult(corrected);
            await done.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.AreSame(corrected, Read("Studio", 200));
        }
        finally { pending.TrySetResult(null); builder.DisposeStandaloneLyrics(); }
    }

    [TestMethod]
    public void Bug640_SpotifyMissKeepsOnlyCompatibleSyncedLyricsAndNeverCachesThemUnderTheNewRecording()
    {
        var hit = new LyricsResult("QQMusic", LyricsTextParser.Parse("[00:01]One\n[01:30]Last"));
        foreach (var (session, source, artist, title, album, duration, compatible) in new[]
        {
            ("s", "Spotify", "Singer", "Song", "Studio", 200d, true),
            ("s2", "Spotify", "Singer", "Song", "Studio", 200d, false),
            ("s", "Spotify.exe", "Singer", "Song", "Studio", 200d, false),
            ("s", "Spotify", "Singer", "Song", "Live", 200d, false),
            ("s", "Spotify", "Singer", "Song", "Studio", 60d, false),
            ("s", "Spotify", "Duet", "Song", "Studio", 200d, false),
            ("s", "Spotify", "Singer", "Next", "Studio", 200d, false)
        })
        {
            var provider = new RecordingProvider(respond: r => Task.FromResult(r.DurationSeconds is null ? hit : null));
            var builder = new MediaSnapshotBuilder(new LyricsService(provider));
            LyricsResult? Next(double length) => builder.GetLyrics(session, source, title, artist, album, 12, length, false);
            try
            {
                Assert.AreSame(hit, builder.GetLyrics("s", "Spotify", "Song", "Singer", "Studio", 0, 0, false));
                Assert.AreSame(compatible ? hit : null, Next(duration));
                Assert.AreSame(compatible ? hit : null, Next(duration));
                Assert.AreEqual(2, provider.Requests.Count);
                Assert.IsNull(Next(240));
                builder.ResetSelectedLyrics();
                Assert.IsNull(Next(duration));
            }
            finally { builder.DisposeStandaloneLyrics(); }
        }
    }

    [TestMethod]
    [DataRow("Spotify", 95, true)]
    [DataRow("Spotify", 100, false)]
    [DataRow("OtherPlayer", 100, true)]
    public void Bug640_RefinementDoesNotPromoteWeakOrUnsyncedResultsOrAffectOtherPlayers(
        string source, int score, bool synced)
    {
        var candidate = new LyricsResult("QQMusic",
            LyricsTextParser.Parse(synced ? "[00:01]One\n[00:15]Last" : "One\nLast"), score);
        var provider = new RecordingProvider(respond: r => Task.FromResult(r.DurationSeconds is null ? candidate : null));
        var builder = new MediaSnapshotBuilder(new LyricsService(provider));
        try
        {
            Assert.AreSame(candidate, builder.GetLyrics("s", source, "Song", "Singer", "", 0, 0, false));
            Assert.IsNull(builder.GetLyrics("s", source, "Song", "Singer", "Studio", 1, 200, false));
            Assert.AreEqual(2, provider.Requests.Count);
        }
        finally { builder.DisposeStandaloneLyrics(); }
    }

    [TestMethod]
    public void Bug936_ElapsedTimeWithoutDurationCanDriveLyricsWithVerifiedCreditsAndNoFooter()
    {
        var now = DateTimeOffset.UnixEpoch.AddMinutes(3);
        var track = MediaSnapshot.Disconnected with { SourceId = "KuGou.exe", IsConnected = true,
            IsPlaying = true, Title = "今夜情为证", Artist = "酷狗音乐", Position = 12,
            TimelineUpdatedAt = now.AddSeconds(-1), KugouSession = ("session", "") };
        var clock = KugouClientControls.ConfirmHiddenClock(track, "谭咏麟",
            "谭咏麟 - 今夜情为证 - 酷狗音乐", now, null, 101, 12);
        Assert.IsNotNull(clock);
        var response = new LyricsResult("Test", LyricsTextParser.Parse("[00:01]First\n[00:13]Second"));
        var provider = new RecordingProvider(respond: r => Task.FromResult<LyricsResult?>(r.Artist == "谭咏麟" ? response : null));
        var builder = new MediaSnapshotBuilder(new LyricsService(provider));
        try
        {
            var result = builder.EnrichKugouSession(MediaSessionService.WithKugouTimeline(track, clock), clock);
            Assert.AreSame(response, result.Lyrics);
            Assert.AreEqual("谭咏麟", provider.Requests.Single().Artist);
            Assert.IsNull(provider.Requests.Single().DurationSeconds);
            Assert.AreEqual("酷狗音乐", result.Artist);
            Assert.AreEqual(0d, result.Duration);
            Assert.IsFalse(result.CanSeek);
            Assert.AreEqual(13d, TaskbarExperiencePolicy.GetLyricPosition(result, now));
        }
        finally { builder.DisposeStandaloneLyrics(); }
    }

    [TestMethod]
    public void Bug930_KugouCanRecoverTheLyricsRequestWithoutBroadeningControls()
    {
        const string song = "东北民谣 (Live)", artist = "小沈阳", caption = "小沈阳 - 东北民谣 (Live) - 酷狗音乐";
        var track = MediaSnapshot.Disconnected with { IsConnected = true, SourceId = "KuGou.exe",
            Title = song, KugouSession = ("session", "") };
        Assert.IsFalse(KugouClientControls.MatchesCaption(caption, song, ""));
        Assert.IsTrue(KugouClientControls.CanRecoverCaptionArtist(track, true));
        Assert.IsFalse(KugouClientControls.CanRecoverCaptionArtist(track, false));
        Assert.IsFalse(KugouClientControls.CanRecoverCaptionArtist(track with { Artist = "其他" }, true));
        Assert.IsFalse(KugouClientControls.CanRecoverCaptionArtist(track with { KugouSession = null }, true));
        Assert.IsFalse(KugouClientControls.CanRecoverCaptionArtist(track with { IsPlaybackChanging = true }, true));
        var samples = new KugouClientControls.WindowCandidate[] { new(1, 7, true, false, 10), new(2, 7, true, false, 20) };
        Assert.AreEqual((nint)0, KugouClientControls.SelectBestWindow(samples, requireSingle: true).Window);
        Assert.AreEqual((nint)2, KugouClientControls.SelectBestWindow(samples).Window);

        var now = DateTimeOffset.UnixEpoch;
        var clock = KugouClientControls.ConfirmCaptionClock(track, artist, caption, 13, 223, now);
        Assert.IsNotNull(clock);
        var response = new LyricsResult("QQMusic", LyricsTextParser.Parse("[00:01]First\n[00:13]Second"));
        var provider = new RecordingProvider(respond: r => Task.FromResult<LyricsResult?>(r.Artist == artist ? response : null));
        var builder = new MediaSnapshotBuilder(new LyricsService(provider));
        try
        {
            var timed = MediaSessionService.WithKugouTimeline(track, clock);
            var result = builder.EnrichKugouSession(timed, clock);
            Assert.AreSame(response, result.Lyrics);
            var request = provider.Requests.Single();
            Assert.AreEqual(song, request.Title);
            Assert.AreEqual(artist, request.Artist);
            Assert.AreEqual(223d, request.DurationSeconds);
            Assert.AreEqual(13d, result.Position);
            var selection = SongLyricsChoice.Request(result);
            Assert.AreEqual(artist, selection.Artist);
            Assert.IsNotNull(SongLyricsChoice.Key(selection));
            Assert.AreEqual("", result.Artist);
            Assert.IsFalse(result.CanSeek);
            Assert.AreEqual(MediaRepeatMode.Unavailable, clock.RepeatMode);
        }
        finally { builder.DisposeStandaloneLyrics(); }
    }

    [TestMethod]
    [DataRow("酷狗音乐")]
    [DataRow("  酷狗概念版　")]
    public void Bug934_KugouApplicationNameIsNotACreditOrAControlIdentity(string brand)
    {
        const string title = "Live Title (Live)", artist = "演唱者";
        var track = MediaSnapshot.Disconnected with { IsConnected = true, SourceId = "KuGou.exe", Title = title,
            Artist = brand, Duration = 223, Position = 13, KugouSession = ("session", "") };
        Assert.IsTrue(KugouClientControls.CanRecoverCaptionArtist(track, uniqueNativeSession: true));
        Assert.IsFalse(KugouClientControls.CanRecoverCaptionArtist(track, uniqueNativeSession: false));
        var actual = track with { Artist = brand.Trim() + "人" };
        Assert.IsFalse(KugouClientControls.CanRecoverCaptionArtist(actual, uniqueNativeSession: true));
        var now = DateTimeOffset.UnixEpoch;
        Assert.IsNull(KugouClientControls.ConfirmCaptionClock(track, brand.Trim(),
            $"{brand.Trim()} - {title} - 酷狗音乐", 13, 223, now));
        var caption = $"{artist} - {title} - 酷狗音乐";
        var clock = KugouClientControls.ConfirmCaptionClock(track, artist, caption, 13, 223, now);
        Assert.IsNotNull(clock);
        Assert.IsFalse(KugouClientControls.MatchesCaption(caption, title, brand));
        var provider = new RecordingProvider();
        var builder = new MediaSnapshotBuilder(new LyricsService(provider));
        try
        {
            var visible = builder.EnrichKugouSession(track, clock);
            Assert.AreEqual(brand, visible.Artist);
            Assert.AreEqual(artist, provider.Requests.Single().Artist);
            Assert.IsFalse(visible.CanSeek);
            Assert.IsFalse(visible.CanChangeRepeat);
            Assert.AreEqual(actual.Artist, builder.EnrichKugouSession(actual, clock).Artist);
            Assert.AreEqual(actual.Artist, provider.Requests.Last().Artist);
            builder.EnrichKugouSession(track, clock with { CaptionLyricsArtist = brand });
            Assert.IsFalse(provider.Requests.Any(r => r.Artist.Trim() == brand.Trim()));
        }
        finally { builder.DisposeStandaloneLyrics(); }
    }

    [TestMethod]
    public void Bug930_KugouRejectsDifferentEditAmbiguousCaptionAndPreviousTimeline()
    {
        const string artist = "小沈阳", caption = "小沈阳 - 东北民谣 (Live) - 酷狗音乐";
        var now = DateTimeOffset.UnixEpoch;
        var track = MediaSnapshot.Disconnected with { IsConnected = true, SourceId = "KuGou.exe",
            Title = "东北民谣 (Live)", KugouSession = ("s", ""), IsPlaying = true, Position = 10,
            Duration = 223.1, TimelineUpdatedAt = now.AddSeconds(-3) };
        foreach (var other in new[] { "小沈阳 - 东北民谣 - 酷狗音乐", "其他 - 东北民谣 (Live) - 酷狗音乐",
            "小沈阳 - 东北民谣 (Studio) - 酷狗音乐", "小沈阳 - 东北… - 酷狗音乐", "东北民谣 (Live) - 酷狗音乐" })
            Assert.IsNull(KugouClientControls.ConfirmCaptionClock(track, artist, other, 13, 223, now));
        Assert.IsNull(KugouClientControls.ConfirmCaptionClock(track, artist, caption, 13, 301, now));
        Assert.IsNull(KugouClientControls.ConfirmCaptionClock(track, artist, caption, 175, 223, now));
        Assert.IsNull(KugouClientControls.ConfirmCaptionClock(track, artist, caption, 0, 0, now));
        Assert.IsNotNull(KugouClientControls.ConfirmCaptionClock(track, artist, caption, 13, 223, now));
    }

    [TestMethod]
    public void Bug535_NativeKugouUsesCheckedCaptionAndFooterDurationForLyricsAndDisplay()
    {
        const string title = "隐喻 (我在等你读懂我的隐喻)", artist = "廖泽蓝", duet = "廖泽蓝、蘑菇鼠牙";
        var credits = KugouClientControls.VerifiedCaptionCredits($"{duet} - {title} - 酷狗音乐", title, artist);
        Assert.AreEqual(duet, credits);
        foreach (var caption in new[] { $"{duet} - 隐喻 (Live) - 酷狗音乐", $"其他、{artist} - {title} - 酷狗音乐",
            $"{duet}… - {title} - 酷狗音乐", $"{artist} - {title} - 酷狗音乐" })
            Assert.IsNull(KugouClientControls.VerifiedCaptionCredits(caption, title, artist));
        var provider = new RecordingProvider();
        var builder = new MediaSnapshotBuilder(new LyricsService(provider));
        try
        {
            var raw = MediaSnapshot.Disconnected with { IsConnected = true, SourceId = "KuGou.exe",
                Title = title, Artist = artist, KugouSession = ("session", "") };
            var clock = new KugouClientState(18, 200, DateTimeOffset.UtcNow, default, VerifiedCredits: credits);
            var timed = MediaSessionService.WithKugouTimeline(raw, clock);
            var visible = builder.EnrichKugouSession(timed, clock);
            Assert.AreEqual(duet, visible.Artist);
            var request = provider.Requests.Single();
            Assert.AreEqual(title, request.Title);
            Assert.AreEqual(duet, request.Artist);
            Assert.AreEqual(200d, request.DurationSeconds);
            builder.EnrichKugouSession(timed with { Position = 19 }, clock);
            Assert.AreEqual(1, provider.Requests.Count);
            Assert.AreEqual(artist, builder.EnrichKugouSession(timed with { Duration = 300 }, clock).Artist);
        }
        finally { builder.DisposeStandaloneLyrics(); }
    }

    [TestMethod]
    public void Bug469_AnIndependentCardCanRequestLyricsWithCapsuleLyricsOff()
    {
        var settings = new AppSettings { LyricsEnabled = false };
        settings.FullPanelPresentation = settings.FullPanelPresentation with { LyricsVisible = false };
        settings.DesktopCard = settings.DesktopCard with { LyricsVisible = false };
        Assert.IsFalse(MediaSnapshotBuilder.CanRetryHandoverLyrics("MSEdge", settings));
        settings.FullPanelPresentation = settings.FullPanelPresentation with { LyricsVisible = true };
        Assert.IsTrue(MediaSnapshotBuilder.CanRetryHandoverLyrics("MSEdge", settings));
        settings.FullPanelPresentation = settings.FullPanelPresentation with { LyricsVisible = false };
        settings.DesktopCard = settings.DesktopCard with { LyricsVisible = true };
        Assert.IsTrue(MediaSnapshotBuilder.CanRetryHandoverLyrics("Firefox", settings));
        Assert.IsFalse(MediaSnapshotBuilder.CanRetryHandoverLyrics("MoeKoe Music.exe", settings));
    }

    [TestMethod]
    public Task Bug469_BrowserMissRetriesOnceForTheCurrentRecordingOnly() =>
        AssertOneRetryForCurrentTrack("MSEdge");

    [TestMethod]
    public Task Bug932_KugouMissRetriesOnceAndCancelsThePreviousRecording() =>
        AssertOneRetryForCurrentTrack("KuGou.exe");

    private static async Task AssertOneRetryForCurrentTrack(string source)
    {
        var found = new LyricsResult("QQMusic", LyricsTextParser.Parse("[00:01]第一句\n[00:05]下一句"));
        var requests = new List<string>();
        var provider = new RecordingProvider(respond: request =>
        {
            requests.Add(request.Title);
            return Task.FromResult(requests.Count == 3 ? found : null);
        });
        var builder = new MediaSnapshotBuilder(new LyricsService(provider));
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        builder.EnrichmentCompleted += () => finished.TrySetResult();
        LyricsResult? Read(string title) => builder.GetLyrics("session", source, title, "Artist", "Album", 5, 180, false);
        try
        {
            Assert.IsNull(Read("Old"));
            Assert.IsNull(Read("New"));
            Assert.IsNull(Read("New"));
            CollectionAssert.AreEqual(new[] { "Old", "New" }, requests);
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(8));
            CollectionAssert.AreEqual(new[] { "Old", "New", "New" }, requests);
            Assert.AreSame(found, Read("New"));
            Assert.AreEqual(3, requests.Count);
        }
        finally { builder.DisposeStandaloneLyrics(); }
    }

    [TestMethod]
    public async Task Bug469_TwoBrowserMissesAreCachedAndDesktopDoesNotRetry()
    {
        var provider = new RecordingProvider(respond: _ => Task.FromResult<LyricsResult?>(null));
        var builder = new MediaSnapshotBuilder(new LyricsService(provider));
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        LyricsResult? Read(string source) => builder.GetLyrics("session", source, "Demo", "Artist", "", 15, 180, false);
        try
        {
            Assert.IsNull(Read("Spotify.exe"));
            Assert.IsNull(Read("Spotify.exe"));
            Assert.AreEqual(1, provider.Requests.Count);
            builder.EnrichmentCompleted += () => finished.TrySetResult();
            const string listen1 = "MSEdge._crx_kpgjdijijmkpjjfdjdgmlilebmlggdka";
            Assert.IsNull(Read(listen1));
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.IsNull(Read(listen1));
            Assert.AreEqual(3, provider.Requests.Count);
            Assert.AreEqual(listen1, provider.Requests[2].SourceAppId);
        }
        finally { builder.DisposeStandaloneLyrics(); }
    }

    [TestMethod]
    public void Issue006_GenericBrowserWithAValidClockAdvancesThroughTheMiddleLyrics()
    {
        var start = DateTimeOffset.UtcNow;
        var snapshot = MediaSnapshot.Disconnected with
        {
            IsConnected = true, SourceId = "Firefox", IsPlaying = true, Duration = 40, TimelineUpdatedAt = start,
            PlaybackRate = 1, Lyrics = new LyricsResult("Test",
                LyricsTextParser.Parse("[00:01]第一句\n[00:06]第二句\n[00:11]第三句\n[00:16]第四句"))
        };
        var presenter = new LyricLinePresenter();
        var clock = new PanelSeekConfirmation();
        foreach (var (seconds, lyric) in new[] { (2, "第一句"), (7, "第二句"), (12, "第三句"), (17, "第四句") })
        {
            var position = clock.Peek(snapshot, start.AddSeconds(seconds)).Position;
            Assert.AreEqual(lyric, presenter.Update(snapshot.Lyrics, position).Text);
        }
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void RapidReturnDoesNotRequestLyricsForTheInterveningSongsUnattributedClock(bool smtcReportedOtherTitle)
    {
        var provider = new RecordingProvider();
        var builder = new MediaSnapshotBuilder(new LyricsService(provider));
        var timeline = builder.QQTimeline;
        var session = new object();
        var current = QQMusicTrackPreview.Track.From("拜托拜托了", "吴子健REmi");
        var other = QQMusicTrackPreview.Track.From("讲真的", "曾惜");
        var now = DateTimeOffset.UtcNow;
        void GetLyrics(QQMusicTrackTimeline.Reading? reading) =>
            builder.GetLyrics("session", QQMusicPlaybackMonitor.SourceId, current.Title, current.Artist, current.Title,
                reading?.Position ?? 0, reading?.Duration ?? 0, timeline.WaitingForTrack);
        try
        {
            timeline.Select(session, current.Title, current.Artist, current.Title, 1);
            timeline.Observe(new(30, 185.8, now.AddSeconds(-10)));
            timeline.OnSkip(true, current);
            if (smtcReportedOtherTitle)
                timeline.Select(session, other.Title, other.Artist, other.Title, 1);
            timeline.OnSkip(false, other);
            timeline.Select(session, current.Title, current.Artist, current.Title, 1);
            var wrong = timeline.Observe(new(1.7, 239.177, now));
            Assert.IsNull(wrong);
            Assert.IsTrue(timeline.WaitingForTrack);
            GetLyrics(wrong);
            Assert.AreEqual(0, provider.Requests.Count);
            var corrected = timeline.Observe(new(4.7, 185.8, now.AddSeconds(4.8)));
            Assert.AreEqual(4.7, corrected?.Position);
            GetLyrics(corrected);
            Assert.AreEqual(185.8, provider.Requests.Single().DurationSeconds);
        }
        finally { provider.OldLookup.TrySetResult(null); }
    }

    [DataTestMethod]
    [DataRow("同类", 21.3, 21.8, 207.1, 1.0, 212.7)]
    [DataRow("PEACE & VIOLENCE", 189.1, 189.1, 190.2, 1.3, 176.4)]
    public void TrackHandoverOnlyRequestsLyricsForTheConfirmedDuration(string title, double oldPosition,
        double heartbeatPosition, double oldDuration, double nextPosition, double nextDuration)
    {
        var provider = new RecordingProvider();
        var builder = new MediaSnapshotBuilder(new LyricsService(provider));
        var timeline = builder.QQTimeline;
        var session = new object();
        var start = DateTimeOffset.UtcNow;
        void BuildLyrics(QQMusicTrackTimeline.Reading? reading) => builder.GetLyrics("session",
            QQMusicPlaybackMonitor.SourceId, title, "歌手", "", reading?.Position ?? 0,
            reading?.Duration ?? 0, timeline.WaitingForTrack);

        try
        {
            timeline.Select(session, "上一首", "歌手");
            timeline.Observe(new(oldPosition, oldDuration, start));
            timeline.Select(session, title, "歌手");
            var stale = timeline.Observe(new(heartbeatPosition, oldDuration, start.AddMilliseconds(600)));
            Assert.IsNull(stale);
            BuildLyrics(stale);
            Assert.AreEqual(0, provider.Requests.Count);
            var next = timeline.Observe(new(nextPosition, nextDuration, start.AddSeconds(1.3)));
            Assert.AreEqual(nextDuration, next?.Duration);
            BuildLyrics(next);
            BuildLyrics(timeline.Observe(new(heartbeatPosition, oldDuration, start.AddSeconds(1.5))));
            Assert.AreEqual(1, provider.Requests.Count);
            Assert.AreEqual(nextDuration, provider.Requests[0].DurationSeconds);
        }
        finally
        {
            provider.OldLookup.TrySetResult(null);
        }
    }

    [TestMethod]
    public void CorrectedQQDurationStartsANewLookupWhileTheOldRecordingIsInFlight()
    {
        var provider = new RecordingProvider();
        var builder = new MediaSnapshotBuilder(new LyricsService(provider));
        void Request(double duration) => builder.RequestOnlineLyrics("session", "假贵族（The Guilt）", "门尼",
            duration, QQMusicPlaybackMonitor.SourceId);

        try
        {
            Request(200.6);
            Request(220.3);
            Request(220.25);
            Assert.AreEqual(2, provider.Requests.Count);
            Assert.AreEqual(220.3, provider.Requests[1].DurationSeconds);
            Assert.AreEqual(QQMusicPlaybackMonitor.SourceId, provider.Requests[1].SourceAppId);
        }
        finally
        {
            provider.OldLookup.TrySetResult(null);
        }
    }

    [TestMethod]
    public void SmtcAlbumAndDurationCorrectionsSupersedeActiveAndCachedLookupsForAnyPlayer()
    {
        var provider = new RecordingProvider();
        var builder = new MediaSnapshotBuilder(new LyricsService(provider));
        void Build(string album, double duration) =>
            builder.GetLyrics("session", "Spotify", "Song", "Artist", album, 1, duration, false);
        try
        {
            Build("", 0);
            Build("Studio", 200);
            Assert.IsTrue(provider.Tokens[0].IsCancellationRequested);
            Build("Studio", 200.15);
            Build("Concert", 200);
            Build("Concert", 211);
            Assert.AreEqual(4, provider.Requests.Count);
            Assert.AreEqual("Concert", provider.Requests[2].Album);
            Assert.AreEqual(211d, provider.Requests[3].DurationSeconds);
        }
        finally
        {
            provider.OldLookup.TrySetResult(null);
        }
    }

    [TestMethod]
    public void NativeReaderFallbackUsesSelectedAlbumAndSuppressesDuplicatePolls()
    {
        var provider = new RecordingProvider();
        var builder = new MediaSnapshotBuilder(new LyricsService(provider));
        builder.GetLyrics("session", "cloudmusic.exe", "Song", "Artist", "Concert", 30, 211, false);
        Assert.AreEqual(0, provider.Requests.Count);
        try
        {
            builder.RequestSelectedOnlineLyrics();
            builder.RequestSelectedOnlineLyrics();
            Assert.AreEqual(1, provider.Requests.Count);
            Assert.AreEqual("Concert", provider.Requests[0].Album);
            Assert.AreEqual(211d, provider.Requests[0].DurationSeconds);
        }
        finally
        {
            provider.OldLookup.TrySetResult(null);
        }
    }

    [TestMethod]
    public void NativeLinePreviewIsImmediatelyAvailableAndClearedOnRecordingChange()
    {
        var line = new LyricsResult("QQMusic", LyricsTextParser.Parse("[00:01.00]第一句\n[00:03.00]第二句"));
        var next = new LyricsResult("QQMusic", LyricsTextParser.Parse("[1000,800]下(1000,400)首(1400,400)"));
        var qq = new RecordingProvider("QQMusic", request =>
            Task.FromResult<LyricsResult?>(request.Album == "First" ? line : next));
        var fallback = new RecordingProvider("Kugou");
        var builder = new MediaSnapshotBuilder(new LyricsService(qq, fallback));
        LyricsResult? Read(string album) =>
            builder.GetLyrics("session", "Tencent.QQMusic", "Song", "Artist", album, 10, 220, false);
        try
        {
            Assert.AreSame(line, Read("First"));
            Assert.IsFalse(fallback.OldLookup.Task.IsCompleted);
            Assert.AreSame(next, Read("Second"));
            Assert.IsTrue(fallback.Tokens[0].IsCancellationRequested);
            fallback.OldLookup.TrySetResult(line);
            Assert.AreSame(next, Read("Second"));
        }
        finally
        {
            fallback.OldLookup.TrySetResult(null);
        }
    }

    private sealed class RecordingProvider(string source = LyricsSourceCatalog.QQMusic,
        Func<LyricsRequest, Task<LyricsResult?>>? respond = null) : ILyricsProvider
    {
        public string SourceName => source;
        public List<CancellationToken> Tokens { get; } = [];
        public List<LyricsRequest> Requests { get; } = [];
        public TaskCompletionSource<LyricsResult?> OldLookup { get; } = new();

        public Task<LyricsResult?> GetLyricsAsync(LyricsRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Tokens.Add(cancellationToken);
            if (respond is not null) return respond(request);
            return Requests.Count == 1 ? OldLookup.Task : Task.FromResult<LyricsResult?>(null);
        }
    }
}
