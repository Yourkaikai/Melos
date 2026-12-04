using AFMediaBar.Classes.Services.Layout;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public class CapsuleResizeCoordinatorTests
{
    private static CapsuleResizeCoordinator At(double width)
    {
        var motion = new CapsuleResizeCoordinator();
        motion.Reset(width);
        return motion;
    }

    [TestMethod]
    public void ShrinkingWaitsForStableContentAndDuplicateSnapshotsCannotPostponeIt()
    {
        var motion = At(500);
        motion.Request(300, 0);
        Assert.IsFalse(motion.IsAnimating);
        Assert.AreEqual(180, motion.PendingDelayMilliseconds(0));
        motion.Request(300.4, 80);
        motion.Request(300, 160);
        motion.CommitPending(179);
        Assert.AreEqual(500, motion.Value);
        motion.CommitPending(180);
        Assert.IsTrue(motion.IsAnimating);
        Assert.AreEqual(300, motion.Target);
        Assert.IsFalse(motion.HasPending);
    }

    [TestMethod]
    public void NewShortLineReplacesPendingShrinkInsteadOfQueueingOldDestinations()
    {
        var motion = At(500);
        motion.Request(220, 0);
        motion.Request(360, 100);
        motion.CommitPending(180);
        Assert.IsFalse(motion.IsAnimating);
        motion.CommitPending(280);
        Assert.AreEqual(360, motion.Target);
        Settle(motion);
        Assert.AreEqual(360, motion.Value);
    }

    [TestMethod]
    public void ExpansionMakesRoomImmediatelyAndCancelsObsoleteShrink()
    {
        var motion = At(400);
        motion.Request(250, 0);
        motion.Request(520, 90);
        Assert.IsTrue(motion.IsAnimating);
        Assert.AreEqual(520, motion.Target);
        Assert.IsFalse(motion.HasPending);
        motion.CommitPending(1000);
        Settle(motion);
        Assert.AreEqual(520, motion.Value);
    }

    [TestMethod]
    public void SimilarLineLengthsKeepSpaceWhileRealGrowthIsNotClipped()
    {
        var motion = At(400);
        foreach (double target in new[] { 399d, 394, 391, 401 }) motion.Request(target, 0);
        Assert.IsFalse(motion.HasPending);
        Assert.IsFalse(motion.IsAnimating);
        Assert.AreEqual(400, motion.Value);
        motion.Request(404, 0);
        Assert.IsTrue(motion.IsAnimating);
        Assert.AreEqual(404, motion.Target);
    }

    [TestMethod]
    public void PointerRetentionFreezesAnExistingAnimationAndReleasesOnlyTheLatestRequest()
    {
        var motion = At(300);
        motion.Request(600, 0);
        motion.Advance(60);
        double underPointer = motion.Value;
        motion.SetInteraction(true, 60);
        motion.Request(240, 80, interacting: true);
        motion.Request(460, 100, interacting: true);
        motion.Advance(500);
        Assert.AreEqual(underPointer, motion.Value);
        Assert.AreEqual(0, motion.Velocity);
        Assert.IsNull(motion.PendingDelayMilliseconds(100));
        motion.SetInteraction(false, 600);
        motion.CommitPending(699);
        Assert.IsFalse(motion.IsAnimating);
        motion.CommitPending(700);
        Assert.AreEqual(460, motion.Target);
        Settle(motion);
        Assert.AreEqual(460, motion.Value);
    }

    [TestMethod]
    public void ReentryCancelsTheReleaseDeadlineWithoutLosingTheLatestContent()
    {
        var motion = At(400);
        motion.Request(250, 0, interacting: true);
        motion.SetInteraction(false, 100);
        motion.SetInteraction(true, 180);
        motion.CommitPending(600);
        Assert.AreEqual(400, motion.Value);
        Assert.IsFalse(motion.IsAnimating);
        motion.SetInteraction(false, 600);
        motion.CommitPending(700);
        Assert.AreEqual(250, motion.Target);
    }

    [TestMethod]
    public void DuplicateGrowthRequestsPreserveTheOriginalTrajectoryAndMomentum()
    {
        var once = At(300);
        var repeated = At(300);
        once.Request(580, 0);
        repeated.Request(580, 0);
        for (int i = 1; i <= 18; i++)
        {
            once.Advance(16);
            repeated.Request(580, i * 16);
            repeated.Advance(16);
        }
        Assert.AreEqual(once.Value, repeated.Value, 1e-9);
        Assert.AreEqual(once.Velocity, repeated.Velocity, 1e-9);
    }

    [TestMethod]
    public void SafetyLimitWinsDuringInteractionAndCannotReboundToAnOldOversizedTarget()
    {
        var motion = At(500);
        motion.Request(650, 0, interacting: true);
        motion.RestrictMaximum(320);
        Assert.AreEqual(320, motion.Value);
        motion.SetInteraction(false, 100);
        motion.CommitPending(200);
        Settle(motion);
        Assert.AreEqual(320, motion.Value);
        Assert.IsFalse(motion.IsAnimating);
        Assert.IsFalse(motion.HasPending);
    }

    [TestMethod]
    public void ExplicitLayoutChangesBypassContentDelayAndPointerRetention()
    {
        var motion = At(500);
        motion.Request(260, 0, interacting: true, force: true);
        Assert.IsTrue(motion.IsAnimating);
        Assert.AreEqual(260, motion.Target);
        Assert.IsFalse(motion.HasPending);
    }

    [TestMethod]
    public void ReducedMotionAndCancellationLeaveNoPendingAnimation()
    {
        var motion = At(500);
        motion.Request(300, 0, interacting: true);
        motion.Request(260, 10, interacting: true, animate: false);
        Assert.AreEqual(260, motion.Value);
        Assert.IsFalse(motion.IsAnimating);
        Assert.IsFalse(motion.HasPending);
        motion.Request(500, 20);
        motion.Advance(32);
        double value = motion.Value;
        motion.Reset(value);
        motion.CommitPending(1000);
        motion.Advance(1000);
        Assert.AreEqual(value, motion.Value);
        Assert.IsFalse(motion.IsAnimating);
    }

    [TestMethod]
    public void InvalidRequestsCannotPoisonAFiniteTrajectory()
    {
        var motion = At(300);
        motion.Request(500, 0);
        motion.Request(double.NaN, 16);
        motion.Request(double.PositiveInfinity, 32);
        Settle(motion);
        Assert.AreEqual(500, motion.Value);
        Assert.IsTrue(double.IsFinite(motion.Velocity));
    }

    [DataTestMethod]
    [DataRow(300d, 314d)]
    [DataRow(300d, 700d)]
    [DataRow(700d, 300d)]
    public void TravelIsMonotonicAndSettlesWithoutAVisibleLastFrameJump(double from, double to)
    {
        var motion = At(from);
        motion.Request(to, 0, force: true);
        double previous = from;
        for (int i = 0; i < 70 && motion.IsAnimating; i++)
        {
            motion.Advance(8.333333);
            Assert.IsTrue(to > from ? motion.Value >= previous && motion.Value <= to : motion.Value <= previous && motion.Value >= to);
            if (!motion.IsAnimating) Assert.IsTrue(Math.Abs(motion.Value - previous) < 0.2);
            previous = motion.Value;
        }
        Assert.IsFalse(motion.IsAnimating, "The invisible spring tail must release its rendering callback.");
        Assert.AreEqual(to, motion.Value);
    }

    private static void Settle(CapsuleResizeCoordinator motion)
    {
        for (int i = 0; i < 100 && motion.IsAnimating; i++) motion.Advance(16);
    }
}
