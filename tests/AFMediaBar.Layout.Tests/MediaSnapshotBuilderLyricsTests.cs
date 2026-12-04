using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class MediaSnapshotBuilderLyricsTests
{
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
