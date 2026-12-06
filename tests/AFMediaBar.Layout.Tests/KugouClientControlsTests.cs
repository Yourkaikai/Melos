using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class KugouClientControlsTests
{
    [DataTestMethod]
    [DataRow("kugou", true)]
    [DataRow("KuGou", true)]
    [DataRow("KuGou.exe", true)]
    [DataRow(@"C:\Program Files (x86)\KuGou\KGMusic\KuGou.exe", true)]
    [DataRow("kgmusic.exe", true)]
    [DataRow("KuGouMusic.exe", true)]
    [DataRow("chrome.exe", false)]
    [DataRow("chrome-kugou", false)]
    [DataRow("Kugou.WAVE", false)]
    public void UsesOnlyTheVerifiedNativeKugouSession(string sourceId, bool expected) =>
        Assert.AreEqual(expected, KugouClientControls.IsSource(sourceId));

    [DataTestMethod]
    [DataRow("00:17/01:30", 17, 90)]
    [DataRow("1:01:10 / 1:14:03", 3670, 4443)]
    [DataRow("01:30/01:30", 90, 90)]
    public void ParsesCurrentAndTotalClockSeconds(string clock, int expectedPosition, int expectedDuration)
    {
        Assert.IsTrue(KugouClientControls.TryReadClock(clock, out var position, out var duration));
        Assert.AreEqual((double)expectedPosition, position);
        Assert.AreEqual((double)expectedDuration, duration);
    }

    [DataTestMethod]
    [DataRow("00:00/00:00")]
    [DataRow("01:33/01:30")]
    [DataRow("00:60/01:30")]
    [DataRow("00:20")]
    public void IgnoresEmptyOrInvalidTiming(string clock) =>
        Assert.IsFalse(KugouClientControls.TryReadClock(clock, out _, out _));

    [TestMethod]
    public void RequiresTheCurrentTrackCaptionRatherThanAnyKugouWindow()
    {
        Assert.IsTrue(KugouClientControls.MatchesCaption("Melo QA sample A - 酷狗音乐 ", "Melo QA sample A", ""));
        Assert.IsTrue(KugouClientControls.MatchesCaption("晴天 - 周杰伦 - 酷狗音乐", "晴天", "周杰伦"));
        Assert.IsTrue(KugouClientControls.MatchesCaption("周杰伦 - 晴天 - 酷狗音乐", "晴天", "周杰伦"));
        Assert.IsFalse(KugouClientControls.MatchesCaption("Melo QA sample B - 酷狗音乐 ", "Melo QA sample A", ""));
        Assert.IsFalse(KugouClientControls.MatchesCaption("桌面歌词 - 酷狗音乐", "Melo QA sample A", ""));
        Assert.IsFalse(KugouClientControls.MatchesCaption("Melo QA sample A - Chrome", "Melo QA sample A", ""));
    }
}
