using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class QqMetadataNotificationTests
{
    [TestMethod]
    public void OlderMetadataReadDoesNotAcknowledgeAChangeThatArrivesDuringRead()
    {
        var change = new QQMusicPlaybackMonitor.MetadataChangeStamp();
        var readingA = change.Capture();
        change.Invalidate(); // QQ starts playing B before the response for A finishes.
        change.MarkRead(readingA);
        Assert.IsFalse(change.IsFresh(change.Capture()));
        var readingB = change.Capture();
        change.MarkRead(readingB);
        Assert.IsTrue(change.IsFresh(change.Capture()));
    }

    [TestMethod]
    public void WarmCacheIsReusedUntilAnActualNotification()
    {
        var change = new QQMusicPlaybackMonitor.MetadataChangeStamp();
        Assert.IsFalse(change.IsFresh(change.Capture()));
        change.MarkRead(change.Capture());
        var warm = change.Capture();
        Assert.IsTrue(change.IsFresh(warm));
        change.Invalidate();
        change.Invalidate();
        Assert.IsFalse(change.IsFresh(warm));
        Assert.IsFalse(change.IsFresh(change.Capture()));
    }
}
