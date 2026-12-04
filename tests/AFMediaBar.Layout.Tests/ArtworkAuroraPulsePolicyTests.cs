using System;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class ArtworkAuroraPulsePolicyTests
{
    [TestMethod]
    public void PulsesOnlyWhilePlayingWithMotion()
    {
        Assert.IsTrue(ArtworkAuroraPulsePolicy.ShouldPulse(
            isPlaying: true, useContinuousMotion: true, isAdvancePruned: false));
    }

    [TestMethod]
    public void PausedNeverPulses()
    {
        Assert.IsFalse(ArtworkAuroraPulsePolicy.ShouldPulse(
            isPlaying: false, useContinuousMotion: true, isAdvancePruned: false));
    }

    [TestMethod]
    public void ReducedMotionNeverPulses()
    {
        Assert.IsFalse(ArtworkAuroraPulsePolicy.ShouldPulse(
            isPlaying: true, useContinuousMotion: false, isAdvancePruned: false));
    }

    [TestMethod]
    public void AdvancePruneNeverPulses()
    {
        Assert.IsFalse(ArtworkAuroraPulsePolicy.ShouldPulse(
            isPlaying: true, useContinuousMotion: true, isAdvancePruned: true));
    }

    [TestMethod]
    public void PulseParamsStaySubtleAndOrganic()
    {
        Assert.IsTrue(ArtworkAuroraPulsePolicy.PulseDuration >= TimeSpan.FromSeconds(2.5));
        Assert.IsTrue(ArtworkAuroraPulsePolicy.PulseDuration <= TimeSpan.FromSeconds(5.0));
        Assert.IsTrue(ArtworkAuroraPulsePolicy.PulseRadiusDeltaDip >= 0.8 && ArtworkAuroraPulsePolicy.PulseRadiusDeltaDip <= 3.0);
        Assert.IsTrue(ArtworkAuroraPulsePolicy.PulseMinOpacityFraction >= 0.3 && ArtworkAuroraPulsePolicy.PulseMinOpacityFraction <= 0.8);
        Assert.IsTrue(ArtworkAuroraPulsePolicy.RippleScale > 1.1 && ArtworkAuroraPulsePolicy.RippleScale < 1.6);
        Assert.IsTrue(ArtworkAuroraPulsePolicy.RippleDuration <= TimeSpan.FromSeconds(1.0));
    }
}
