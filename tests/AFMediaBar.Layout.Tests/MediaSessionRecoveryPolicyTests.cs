using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>会话目录重建判定的纯策略测试。 / Pure policy tests for the session-catalog rebuild decision.</summary>
[TestClass]
public sealed class MediaSessionRecoveryPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Interval = MediaSessionRecoveryPolicy.MinimumInterval;

    [TestMethod]
    public void ReconnectWaitsForThePinnedSourceEvenIfAnotherPlayerRegistersFirst()
    {
        Assert.AreEqual(MediaSessionRecoveryPolicy.Retry.ReconnectDirectory,
            MediaSessionRecoveryPolicy.NextRetry(true, true, false, false));
        Assert.AreEqual(MediaSessionRecoveryPolicy.Retry.ReadMetadata,
            MediaSessionRecoveryPolicy.NextRetry(true, false, true, false));
        Assert.AreEqual(MediaSessionRecoveryPolicy.Retry.None,
            MediaSessionRecoveryPolicy.NextRetry(true, false, true, true));
    }

    [TestMethod]
    public void EmptyDirectoryRetriesWhileAnUnselectedOrFilteredPlayerDoesNot()
    {
        Assert.AreEqual(MediaSessionRecoveryPolicy.Retry.ReconnectDirectory,
            MediaSessionRecoveryPolicy.NextRetry(false, false, false, false));
        Assert.AreEqual(MediaSessionRecoveryPolicy.Retry.None,
            MediaSessionRecoveryPolicy.NextRetry(true, false, false, false));
    }

    [TestMethod]
    public void RebuildsWhenStaleWrapperCoexistsWithLiveSameAumIdSession()
    {
        // 替换成立的形态：失效包装仍持有 ControlSession，系统里又挂着同 AUMId 的活会话。
        // The replacement shape: the dead wrapper still holds a ControlSession while a live session with the
        // same AUMId exists in the system.
        var should = MediaSessionRecoveryPolicy.ShouldRebuild(
            isStaleWrapperHoldingSession: true,
            isSourceListedByManager: true,
            Now,
            lastRebuildAt: null,
            Interval);

        Assert.IsTrue(should);
    }

    [TestMethod]
    public void ReleasedWrapperDefersToOrdinaryCloseFlow()
    {
        // 包装已交出 ControlSession：这是常规关闭，目录自身的事件流会处理。
        // The wrapper already released its ControlSession: an ordinary close handled by the catalog's events.
        var should = MediaSessionRecoveryPolicy.ShouldRebuild(
            isStaleWrapperHoldingSession: false,
            isSourceListedByManager: true,
            Now,
            lastRebuildAt: null,
            Interval);

        Assert.IsFalse(should);
    }

    [TestMethod]
    public void UnlistedSourceLeavesRebuildToCloseOpenFlow()
    {
        // 系统已无该 AUMId：没有活会话可接上，交给常规关闭/打开流程。
        // The AUMId is gone from the system: no live session to attach to; leave it to close/open.
        var should = MediaSessionRecoveryPolicy.ShouldRebuild(
            isStaleWrapperHoldingSession: true,
            isSourceListedByManager: false,
            Now,
            lastRebuildAt: null,
            Interval);

        Assert.IsFalse(should);
    }

    [TestMethod]
    public void RebuildIsRateLimitedByMinimumInterval()
    {
        var lastRebuild = Now - Interval + TimeSpan.FromSeconds(1);
        var withinInterval = MediaSessionRecoveryPolicy.ShouldRebuild(true, true, Now, lastRebuild, Interval);
        var afterInterval = MediaSessionRecoveryPolicy.ShouldRebuild(
            true, true, Now, Now - Interval, Interval);

        Assert.IsFalse(withinInterval);
        Assert.IsTrue(afterInterval);
    }
}
