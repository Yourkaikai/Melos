using AFMediaBar.Classes.Services.Layout;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public class CapsuleSpringTests
{
    [TestMethod]
    public void NewTargetKeepsMomentumInsteadOfStoppingAtEveryLyric()
    {
        var opening = MediaBarSizeAnimationCalculator.AdvanceSpring(200, 0, 600, 55, 350);
        var retarget = MediaBarSizeAnimationCalculator.AdvanceSpring(opening.Value, opening.Velocity, 220, 0, 280);
        Assert.AreEqual(opening.Value, retarget.Value, 1e-9);
        Assert.AreEqual(opening.Velocity, retarget.Velocity, 1e-9);
        var next = MediaBarSizeAnimationCalculator.AdvanceSpring(retarget.Value, retarget.Velocity, 220, 8, 280);
        Assert.IsTrue(next.Value > retarget.Value, "Reversal first decelerates the existing movement.");
        for (int i = 0; i < 90; i++) next = MediaBarSizeAnimationCalculator.AdvanceSpring(next.Value, next.Velocity, 220, 8, 280);
        Assert.AreEqual(220, next.Value, 0.08);
        Assert.IsTrue(next.IsCompleted);
    }

    [TestMethod]
    public void AnalyticSpringIsIndependentOfDisplayRefreshRate()
    {
        var once = MediaBarSizeAnimationCalculator.AdvanceSpring(200, 80, 500, 32, 350);
        var twice = MediaBarSizeAnimationCalculator.AdvanceSpring(200, 80, 500, 16, 350);
        twice = MediaBarSizeAnimationCalculator.AdvanceSpring(twice.Value, twice.Velocity, 500, 16, 350);
        Assert.AreEqual(once.Value, twice.Value, 1e-8);
        Assert.AreEqual(once.Velocity, twice.Velocity, 1e-8);
    }

    [TestMethod]
    public void CloseTargetCannotBeOvershotByPreviousLargeMovement()
    {
        var frame = MediaBarSizeAnimationCalculator.AdvanceSpring(400, 3000, 401, 16, 250);
        Assert.IsTrue(frame.Value <= 401);
        Assert.IsTrue(frame.IsCompleted);
        Assert.AreEqual(0, frame.Velocity);
    }

    [TestMethod]
    public void InvalidTimingAndLongStallsCannotProduceNaNOrEndlessCallbacks()
    {
        var neutral = MediaBarSizeAnimationCalculator.AdvanceSpring(100, double.NaN, 200, double.NaN, 300);
        Assert.AreEqual(100, neutral.Value);
        Assert.AreEqual(0, neutral.Velocity);
        var complete = MediaBarSizeAnimationCalculator.AdvanceSpring(100, 0, 200, 1000, 300);
        Assert.IsTrue(complete.IsCompleted);
        Assert.AreEqual(200, complete.Value);
        Assert.AreEqual(0, complete.Velocity);
    }
}
