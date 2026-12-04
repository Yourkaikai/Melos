using AFMediaBar.Classes.Services.Lyrics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class LyricsFetchGatePolicyTests
{
    [TestMethod]
    public void TransientSwitchSnapshotStillAtPreviousTrackEndIsNotFetched()
    {
        // 切歌瞬态快照：标题已是下一首，position 还停在上一首末尾。
        // The transient switch snapshot: the title is already the next track while the position is still the previous one's end.
        Assert.IsFalse(LyricsFetchGatePolicy.ShouldFetch(212.1, 212.8));
    }

    [TestMethod]
    public void TrackThatJustStartedPlayingIsFetched()
    {
        Assert.IsTrue(LyricsFetchGatePolicy.ShouldFetch(1.2, 207.4));
    }

    [TestMethod]
    public void UnknownDurationIsFetched()
    {
        Assert.IsTrue(LyricsFetchGatePolicy.ShouldFetch(0, 0));
    }

    [TestMethod]
    public void PositionBeforeTheEndOfTrackWindowIsFetched()
    {
        Assert.IsTrue(LyricsFetchGatePolicy.ShouldFetch(205.0, 207.4));
    }

    [TestMethod]
    public void ShortSessionInsideTheWindowIsStillFetched()
    {
        Assert.IsTrue(LyricsFetchGatePolicy.ShouldFetch(5.0, 6.5));
    }
}
