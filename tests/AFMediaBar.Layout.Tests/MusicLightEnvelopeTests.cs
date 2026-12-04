using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public class MusicLightEnvelopeTests
{
    [TestMethod]
    public void QuietMusicRemainsVisibleButSilenceDoesNotBecomeABeat()
    {
        var envelope = new MusicLightEnvelope();
        for (int i = 0; i < 120; i++) envelope.Advance(0.004, 0.002, 1d / 60);
        Assert.IsTrue(envelope.Energy > 0.3);
        for (int i = 0; i < 300; i++) envelope.Advance(0, 0, 1d / 60);
        Assert.IsTrue(envelope.Energy < 0.001);
        Assert.IsTrue(envelope.Pulse < 0.001);
    }

    [TestMethod]
    public void BassAttackRespondsImmediatelyThenReleasesInsteadOfFlashing()
    {
        var envelope = new MusicLightEnvelope();
        envelope.Advance(0.1, 0.09, 1d / 60);
        Assert.IsTrue(envelope.Pulse > 0.9);
        envelope.Advance(0, 0, 1d / 60);
        Assert.IsTrue(envelope.Pulse > 0.8);
        for (int i = 0; i < 60; i++) envelope.Advance(0, 0, 1d / 60);
        Assert.IsTrue(envelope.Pulse < 0.04);
    }

    [TestMethod]
    public void RenderingRateDoesNotChangeSustainedEnergy()
    {
        var slow = new MusicLightEnvelope();
        var fast = new MusicLightEnvelope();
        for (int i = 0; i < 30; i++) slow.Advance(0.1, 0.03, 1d / 30);
        for (int i = 0; i < 144; i++) fast.Advance(0.1, 0.03, 1d / 144);
        Assert.AreEqual(slow.Energy, fast.Energy, 0.005);
    }

    [TestMethod]
    public void InvalidSamplesAndResetCannotPoisonTheRenderer()
    {
        var envelope = new MusicLightEnvelope();
        envelope.Advance(double.NaN, double.PositiveInfinity, double.NaN);
        Assert.AreEqual(0, envelope.Energy);
        envelope.Advance(8, 8, 100);
        Assert.IsTrue(envelope.Energy is >= 0 and <= 1);
        envelope.Reset();
        Assert.AreEqual(0, envelope.Energy);
        Assert.AreEqual(0, envelope.Pulse);
    }
}
