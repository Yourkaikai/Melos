using System.Windows.Media;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Track = AFMediaBar.Classes.Services.QQMusicTrackPreview.Track;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class QQMusicTrackPreviewTests
{
    private static MediaSnapshot Recording => MediaSnapshot.Disconnected with
    {
        IsConnected = true, SourceId = QQMusicPlaybackMonitor.SourceId, Title = "电台情歌", Artist = "莫文蔚",
        Position = 63, Duration = 248, CanSeek = true, TimelineUpdatedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
        Artwork = new DrawingImage(), Lyrics = new LyricsResult("QQMusic", LyricDocument.Empty)
    };

    [TestMethod]
    public void ActualChangedCaptionPublishesOnlyNewMetadataUntilSmtcCatchesUp()
    {
        var first = Recording;
        var now = DateTimeOffset.UtcNow;
        var preview = new QQMusicTrackPreview();
        string caption = "上一首残留 - 另一歌手";
        preview.Begin("qq", first, now, () => QQMusicTrackPreviewWindow.Parse(caption));
        Assert.IsFalse(preview.Poll("qq", true, now));
        Assert.AreSame(first, preview.Apply(first, first));
        caption = "听说我喜欢你 - 老番茄 / Bo Peep   ";
        Assert.IsTrue(preview.Poll("qq", true, now.AddMilliseconds(230)));
        var shown = preview.Apply(first, first);
        Assert.AreEqual("听说我喜欢你", shown.Title);
        Assert.AreEqual("老番茄/Bo Peep", shown.Artist);
        Assert.IsNull(shown.Artwork);
        Assert.IsNull(shown.Lyrics);
        Assert.AreEqual(0d, shown.Position);
        Assert.AreEqual(0d, shown.Duration);
        Assert.IsFalse(shown.CanSeek);
        var second = first with { Title = shown.Title, Artist = shown.Artist };
        Assert.AreSame(second, preview.Apply(second, second));
        Assert.AreEqual(shown, preview.Apply(first, first), "A late update for the old song must not retake the screen.");
    }

    [TestMethod]
    public void RapidReturnToTheFirstSongDoesNotReuseItsPreSkipPosition()
    {
        var first = Recording;
        var now = DateTimeOffset.UtcNow;
        var a = Track.From(first.Title, first.Artist);
        var b = Track.From("房间里开始下起雨", "GS.L");
        var caption = a;
        var preview = new QQMusicTrackPreview();
        preview.Begin("qq", first, now, () => caption);
        caption = b;
        Assert.AreEqual(b, preview.Begin("qq", first, now.AddMilliseconds(260), null),
            "The bound main window can already show B even while the daemon used for rebinding still shows A.");
        Assert.AreEqual(b.Title, preview.Apply(first, first).Title);
        caption = a;
        Assert.IsTrue(preview.Poll("qq", true, now.AddMilliseconds(500)));
        Assert.AreEqual(a.Title, preview.Apply(first, first).Title);
        Assert.AreEqual(0d, preview.Apply(first, first).Duration);
        var restarted = first with { Position = 0.8, TimelineUpdatedAt = now.AddSeconds(1) };
        Assert.AreSame(restarted, preview.Apply(restarted, restarted));
    }

    [DataTestMethod]
    [DataRow("other", true, 0)]
    [DataRow("qq", false, 0)]
    [DataRow("qq", true, 12)]
    public void AChangedSelectionAmbiguityOrTimeoutEndsWindowAccess(string key, bool unique, int seconds)
    {
        var first = Recording;
        var now = DateTimeOffset.UtcNow;
        var caption = Track.From(first.Title, first.Artist);
        var reads = 0;
        var preview = new QQMusicTrackPreview();
        preview.Begin("qq", first, now, () => { reads++; return caption; });
        caption = Track.From("新歌", "艺人");
        preview.Poll("qq", true, now);
        Assert.AreEqual("新歌", preview.Apply(first, first).Title);
        preview.Poll(key, unique, now.AddSeconds(seconds));
        Assert.AreSame(first, preview.Apply(first, first));
        Assert.IsFalse(preview.Active);
        Assert.AreEqual(2, reads);
    }

    [DataTestMethod]
    [DataRow("QQ音乐")]
    [DataRow("已开始播放提示")]
    [DataRow("歌名 - 混音版 - 艺人")]
    public void AnAmbiguousOrMissingIdentityLeavesTheOriginalSnapshot(string text)
    {
        var first = Recording;
        var preview = new QQMusicTrackPreview();
        Assert.IsNull(QQMusicTrackPreviewWindow.Parse(text));
        preview.Begin("qq", first, DateTimeOffset.UtcNow, () => QQMusicTrackPreviewWindow.Parse(text));
        Assert.IsFalse(preview.Active);
        Assert.AreSame(first, preview.Apply(first, first));
    }
}
