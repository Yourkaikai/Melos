using System.Windows.Media;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>多频声光剧场包络与色板纯逻辑单元测试。 / Unit tests for the Acoustic Kinetic Stage envelope and palette policies.</summary>
[TestClass]
public sealed class KineticStageEnvelopeTests
{
    [TestMethod]
    public void ThreeBandsDriveShockwavesSpringAndTrebleSeparately()
    {
        var env = new KineticStageEnvelope();
        for (int i = 0; i < 60; i++)
            env.Advance(new MusicBandSample(0.02, 0.004, 0.008, 0.002), audioAvailable: true, 1d / 60);

        double quietBounce = env.Current.DiscBounce;

        // A strong bass transient drives the primary wave, beat accent, and shell pulse.
        double peakShellPunch = 0;
        for (int i = 0; i < 6; i++)
        {
            env.Advance(new MusicBandSample(0.16, 0.14, 0.02, 0.004), audioAvailable: true, 1d / 60);
            peakShellPunch = Math.Max(peakShellPunch, env.Current.ShellPunch);
        }

        Assert.IsTrue(env.Current.BassPulse > 0.4, $"Expected strong bass pulse, got {env.Current.BassPulse:F3}");
        Assert.IsTrue(env.Current.DiscBounce > quietBounce + 0.08 && env.Current.DiscBounce <= 1.25,
            $"Expected poised disc breath lift without overshoot, got {env.Current.DiscBounce:F3}");
        Assert.IsTrue(peakShellPunch > 0.25, $"Expected acoustic shell swell on kick, got {peakShellPunch:F3}");
        Assert.IsTrue(env.Current.OrbitSpeedMultiplier > 1.8, $"Expected expressive rim orbit acceleration, got {env.Current.OrbitSpeedMultiplier:F2}");

        bool sawPrimary = false;
        foreach (var wave in env.Shockwaves)
        {
            if (wave.Strength > 0 && !wave.IsSecondary)
                sawPrimary = true;
        }
        Assert.IsTrue(sawPrimary, "Expected kick transient to spawn a primary optical tide.");

        Assert.IsTrue(env.Current.BeatAccent > 0.25, "Expected the strong kick to light the bottom accent.");

        // The accent fades before a mid-band transient drives the secondary interior wave.
        for (int i = 0; i < 20; i++)
            env.Advance(new MusicBandSample(0.02, 0.004, 0.006, 0.002), audioAvailable: true, 1d / 60);
        for (int i = 0; i < 5; i++)
            env.Advance(new MusicBandSample(0.12, 0.01, 0.10, 0.005), audioAvailable: true, 1d / 60);

        bool sawSecondary = false;
        foreach (var wave in env.Shockwaves)
        {
            if (wave.Strength > 0 && wave.IsSecondary)
                sawSecondary = true;
        }
        Assert.IsTrue(sawSecondary, "Expected mid-band snare attack to spawn a secondary optical tide.");

        Assert.AreEqual(0d, env.Current.BeatAccent, "A mid-band transient should leave the bottom accent off.");
        Assert.IsTrue(env.Current.MidSwell > 0.25 && env.Current.SnareSnap > 0.2);

        // Treble transient raises TrebleSpark sharply.
        env.Advance(new MusicBandSample(0.09, 0.005, 0.01, 0.08), audioAvailable: true, 1d / 60);
        Assert.IsTrue(env.Current.TrebleSpark > 0.35, $"Expected treble spark lift, got {env.Current.TrebleSpark:F3}");
    }

    [TestMethod]
    public void BeatAccentSkipsWeakAndCloselySpacedHits()
    {
        var env = new KineticStageEnvelope();
        var verse = new MusicBandSample(0.035, 0.008, 0.012, 0.004);
        var weakHit = new MusicBandSample(0.09, 0.025, 0.048, 0.008);
        var kick = new MusicBandSample(0.16, 0.14, 0.03, 0.008);

        void Feed(MusicBandSample sample, int frames)
        {
            for (int i = 0; i < frames; i++)
                env.Advance(sample, audioAvailable: true, 1d / 60);
        }

        Feed(verse, 60);
        env.TriggerTrackBurst();
        Feed(weakHit, 6);
        Assert.AreEqual(0d, env.Current.BeatAccent, "Track changes and weak bass should leave the accent off.");

        Feed(verse, 16);
        Feed(kick, 6);
        Assert.IsTrue(env.Current.BeatAccent > 0.25);

        Feed(verse, 16);
        Assert.AreEqual(0d, env.Current.BeatAccent, "The accent should fade between beats.");
        Feed(kick, 8);
        Assert.AreEqual(0d, env.Current.BeatAccent, "A strong hit within the cooldown should be skipped.");

        Feed(kick, 30);
        Assert.AreEqual(0d, env.Current.BeatAccent, "Sustained bass should stay dark as the cooldown expires.");

        Feed(verse, 20);
        Feed(kick, 6);
        Assert.IsTrue(env.Current.BeatAccent > 0.25, "A new strong transient after the cooldown should light the accent.");
    }

    [TestMethod]
    public void SilenceDecaysCleanlyToZeroWithoutPhantomBeats()
    {
        var env = new KineticStageEnvelope();
        for (int i = 0; i < 24; i++)
            env.Advance(new MusicBandSample(0.14, 0.12, 0.08, 0.04), audioAvailable: true, 1d / 60);

        for (int i = 0; i < 300; i++)
            env.Advance(default, audioAvailable: true, 1d / 60);

        Assert.IsTrue(env.Current.Energy < 0.002);
        Assert.IsTrue(env.Current.BassPulse < 0.002);
        Assert.IsTrue(env.Current.MidSwell < 0.002);
        Assert.IsTrue(env.Current.SnareSnap < 0.002);
        Assert.IsTrue(env.Current.TrebleSpark < 0.002);
        Assert.IsTrue(env.Current.WireBloom < 0.002);
        Assert.IsTrue(Math.Abs(env.Current.DiscBounce) < 0.005);
        Assert.IsTrue(env.Current.ShellPunch < 0.002);
        Assert.IsFalse(env.Current.AudioPresent);

        foreach (var wave in env.Shockwaves)
            Assert.AreEqual(0, wave.Strength);
        Assert.AreEqual(0d, env.Current.BeatAccent);
    }

    [TestMethod]
    public void FrameRateDoesNotDistortEnergyOrOrbitAcceleration()
    {
        var slow = new KineticStageEnvelope();
        var fast = new KineticStageEnvelope();
        var steady = new MusicBandSample(0.06, 0.03, 0.025, 0.012);

        for (int i = 0; i < 90; i++)
            slow.Advance(steady, audioAvailable: true, 1d / 30);
        for (int i = 0; i < 432; i++)
            fast.Advance(steady, audioAvailable: true, 1d / 144);

        Assert.AreEqual(slow.Current.Energy, fast.Current.Energy, 0.01);
        Assert.AreEqual(slow.Current.MidSwell, fast.Current.MidSwell, 0.015);
        Assert.AreEqual(slow.Current.OrbitSpeedMultiplier, fast.Current.OrbitSpeedMultiplier, 0.05);
    }

    [TestMethod]
    public void IntensityScalesKineticMotionMonotonicallyAndInvalidInputsStayFinite()
    {
        var low = new KineticStageEnvelope();
        var mid = new KineticStageEnvelope();
        var high = new KineticStageEnvelope();

        for (int i = 0; i < 15; i++)
        {
            var sample = i < 5
                ? new MusicBandSample(0.02, 0.004, 0.004, 0.002)
                : new MusicBandSample(0.15, 0.13, 0.04, 0.01);
            low.Advance(sample, true, 1d / 60, 0.4);
            mid.Advance(sample, true, 1d / 60, 1.0);
            high.Advance(sample, true, 1d / 60, 1.5);
        }

        Assert.IsTrue(low.Current.WireBloom < mid.Current.WireBloom && mid.Current.WireBloom <= high.Current.WireBloom);
        Assert.IsTrue(low.Current.OrbitSpeedMultiplier < mid.Current.OrbitSpeedMultiplier &&
                      mid.Current.OrbitSpeedMultiplier < high.Current.OrbitSpeedMultiplier);
        Assert.IsTrue(low.Current.DiscBounce < mid.Current.DiscBounce && mid.Current.DiscBounce < high.Current.DiscBounce);
        Assert.IsTrue(low.Current.ShellPunch < mid.Current.ShellPunch && mid.Current.ShellPunch < high.Current.ShellPunch);

        mid.Advance(new MusicBandSample(double.NaN, double.PositiveInfinity, double.NegativeInfinity, 99), true, double.NaN, double.NaN);
        Assert.IsTrue(double.IsFinite(mid.Current.Energy));
        Assert.IsTrue(double.IsFinite(mid.Current.DiscBounce));
        Assert.IsTrue(double.IsFinite(mid.Current.OrbitSpeedMultiplier));
        Assert.IsTrue(double.IsFinite(mid.Current.ShellPunch));

        mid.Reset();
        Assert.AreEqual(0, mid.Current.Energy);
        Assert.AreEqual(0, mid.Current.DiscBounce);
        Assert.AreEqual(0, mid.Current.ShellPunch);
        Assert.AreEqual(0d, mid.Current.BeatAccent);
    }

    [TestMethod]
    public void PalettePolicyPreservesNeutralCoversAndProducesDistinctChromaticPair()
    {
        var neutral = CapsuleGlowPolicy.ResolveKineticStagePalette(
            Color.FromRgb(0x70, 0x70, 0x72), null, isChromatic: false, isDarkTheme: true);
        Assert.IsTrue(Math.Abs(neutral.Primary.R - neutral.Primary.B) <= 18);
        Assert.IsTrue(Math.Abs(neutral.Secondary.R - neutral.Secondary.B) <= 22);

        var chromatic = CapsuleGlowPolicy.ResolveKineticStagePalette(
            Color.FromRgb(0xE0, 0x48, 0x58), null, isChromatic: true, isDarkTheme: true);
        Assert.AreNotEqual(chromatic.Primary, chromatic.Secondary);
        Assert.IsTrue(chromatic.Core.R > 200 || chromatic.Core.G > 200 || chromatic.Core.B > 200);
    }
}
