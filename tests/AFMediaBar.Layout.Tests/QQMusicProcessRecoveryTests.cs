using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Track = AFMediaBar.Classes.Services.QQMusicTrackPreview.Track;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class QQMusicProcessRecoveryTests
{
    private static readonly DateTimeOffset Restart = DateTimeOffset.Parse("2026-12-02T23:00:41+08:00");
    private static readonly MediaSnapshot Old = MediaSnapshot.Disconnected with
    {
        IsConnected = true, IsPlaying = true, SourceId = QQMusicPlaybackMonitor.SourceId,
        Title = "讲真的", Artist = "曾惜", Duration = 239.2, Position = 32, CanSeek = true,
        Lyrics = new LyricsResult("NetEase", LyricDocument.Empty)
    };

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ReplacedQQProcessDropsOldRecordingBeforeWindowsEnumeratesTheNewOne(bool observedExit)
    {
        var recovery = new QQMusicProcessRecovery();
        Assert.IsFalse(recovery.Observe(new(1, Restart.AddHours(-1)), Old, Restart.AddMinutes(-1)));
        if (observedExit)
        {
            Assert.IsTrue(recovery.Observe(null, Old, Restart.AddSeconds(-2)));
            Assert.AreEqual(MediaSnapshot.Disconnected, recovery.Preview(null, "QQ音乐"));
        }
        Assert.IsTrue(recovery.Observe(new(2, Restart), Old, Restart));
        var newTrack = Track.From("一页", "张泽历");
        var stale = new QQMusicPlaybackMonitor.Sample(true, 32, 239.2, Restart.AddSeconds(-4), Old.Title, Old.Artist);
        Assert.IsFalse(recovery.CanAccept(stale, newTrack));
        var preview = recovery.Preview(newTrack, "QQ音乐");
        Assert.AreEqual("一页", preview.Title);
        Assert.IsNull(preview.Lyrics);
        Assert.IsNull(preview.Artwork);
        Assert.IsFalse(preview.CanSeek);
        Assert.AreEqual(0d, preview.Duration);
        Assert.IsFalse(recovery.CanAccept(stale with { Title = "一页", Artist = "张泽历" }, newTrack));
        var healthy = new QQMusicPlaybackMonitor.Sample(true, 9, 248.2, Restart.AddSeconds(9), "一页", "张泽历");
        Assert.IsTrue(recovery.CanAccept(healthy, newTrack));
        recovery.Complete();
        Assert.IsFalse(recovery.Waiting);
    }

    [TestMethod]
    public void SameTrackAfterRestartNeedsCurrentClockEvenWithMatchingWindowTitle()
    {
        var recovery = new QQMusicProcessRecovery();
        recovery.Observe(new(1, Restart.AddDays(-1)), Old, Restart.AddMinutes(-1));
        recovery.Observe(new(2, Restart), Old, Restart);
        var track = Track.From(Old.Title, Old.Artist);
        var sample = new QQMusicPlaybackMonitor.Sample(true, 32, Old.Duration, Restart.AddSeconds(-2), Old.Title, Old.Artist);
        Assert.IsFalse(recovery.CanAccept(sample, track));
        Assert.IsFalse(recovery.CanAccept(sample, null));
        Assert.IsTrue(recovery.CanAccept(sample with { Position = 1, UpdatedAt = Restart.AddSeconds(1) }, track));
    }

    [TestMethod]
    public void RestartReleasesThePreviousTimelineAndAnyPendingSeek()
    {
        var timeline = new QQMusicTrackTimeline();
        timeline.Select(new object(), Old.Title, Old.Artist);
        timeline.Observe(new(32, 239.2, Restart.AddSeconds(-2)));
        timeline.ResetAfterProcessExit();
        Assert.IsFalse(timeline.CanSeek(239.2));
        timeline.Select(new object(), "一页", "张泽历");
        Assert.AreEqual(248.2, timeline.Observe(new(9, 248.2, Restart.AddSeconds(9)))?.Duration);
    }
}
