using System.Reflection;
using System.Windows;
using System.Windows.Media;
using AFMediaBar.Classes.Services;
using AFMediaBar.Components;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class CapsuleLightPulseTests
{
    [TestMethod]
    public void BassAttackLiftsSharedLightAndReleasesSoftly()
    {
        var light = new CapsuleLightPulse();
        for (int i = 0; i < 180; i++) light.Advance(0.04, 0.004, true, 1d / 60);
        double before = light.OpacityGain;
        for (int i = 0; i < 8; i++) light.Advance(0.12, 0.10, true, 1d / 60);
        double hit = light.OpacityGain;
        Assert.IsTrue(hit - before > 0.1, $"No musical lift: {before:F3} -> {hit:F3}");
        light.Advance(0.04, 0.004, true, 1d / 60);
        Assert.IsTrue(light.OpacityGain > hit - 0.04, "Release flashes off.");
        for (int i = 0; i < 120; i++) light.Advance(0.04, 0.004, true, 1d / 60);
        Assert.IsTrue(light.OpacityGain < hit - 0.1);
    }

    [TestMethod]
    [DataRow(90)]
    [DataRow(140)]
    public void DifferentBeatRatesProduceFreshLiftOnEveryBassAttack(int bpm)
    {
        var light = new CapsuleLightPulse();
        for (int i = 0; i < 180; i++) light.Advance(0.04, 0.003, true, 1d / 120);
        int frames = (int)Math.Round(120d * 60 / bpm);
        for (int beat = 0; beat < 8; beat++)
        {
            double before = light.OpacityGain, peak = before;
            for (int i = 0; i < frames; i++)
            {
                bool hit = i < 9;
                light.Advance(hit ? 0.12 : 0.04, hit ? 0.10 : 0.003, true, 1d / 120);
                if (i < 18) peak = Math.Max(peak, light.OpacityGain);
            }
            Assert.IsTrue(peak - before > 0.035, $"Beat {beat} at {bpm} BPM did not lift within 150 ms.");
        }
    }

    [TestMethod]
    public void MissingAudioHasSlowSmoothBreathAndInvalidFramesStayFinite()
    {
        var light = new CapsuleLightPulse();
        double minimum = 1, maximum = 0, step = 0, previous = light.OpacityGain;
        for (int i = 0; i < 360; i++)
        {
            light.Advance(0, 0, false, 1d / 60);
            minimum = Math.Min(minimum, light.OpacityGain);
            maximum = Math.Max(maximum, light.OpacityGain);
            step = Math.Max(step, Math.Abs(previous - light.OpacityGain));
            previous = light.OpacityGain;
        }
        Assert.IsTrue(minimum >= 0.69, "The breath must retain a visible light at its low point.");
        Assert.IsTrue(maximum - minimum is > 0.25 and < 0.32, "The breath should remain legible without a deep fade.");
        Assert.IsTrue(step < 0.012);
        light.Advance(double.NaN, double.PositiveInfinity, true, double.NaN);
        light.Advance(double.NaN, double.PositiveInfinity, true, 1d / 60);
        Assert.IsTrue(double.IsFinite(light.OpacityGain));
        Assert.IsTrue(light.OpacityGain is >= 0.5 and <= 1);
    }

    [TestMethod]
    public void FrameRateDoesNotChangeTheMusicalEnvelopeOrFallbackPeriod()
    {
        var slow = new CapsuleLightPulse();
        var fast = new CapsuleLightPulse();
        for (int i = 0; i < 180; i++) slow.Advance(0.04, 0.005, true, 1d / 30);
        for (int i = 0; i < 864; i++) fast.Advance(0.04, 0.005, true, 1d / 144);
        Assert.AreEqual(slow.OpacityGain, fast.OpacityGain, 0.008);
        slow.Reset(); fast.Reset();
        for (int i = 0; i < 90; i++) slow.Advance(0, 0, false, 1d / 30);
        for (int i = 0; i < 432; i++) fast.Advance(0, 0, false, 1d / 144);
        Assert.AreEqual(slow.OpacityGain, fast.OpacityGain, 0.008);
    }

    [TestMethod]
    public void TrackRippleKeepsTheUnderlyingMusicPhase()
    {
        var normal = new CapsuleLightPulse();
        var ripple = new CapsuleLightPulse();
        for (int i = 0; i < 100; i++)
        { normal.Advance(0, 0, false, 1d / 60); ripple.Advance(0, 0, false, 1d / 60); }
        ripple.TriggerRipple();
        for (int i = 0; i < 60; i++)
        { normal.Advance(0, 0, false, 1d / 60); ripple.Advance(0, 0, false, 1d / 60); }
        Assert.AreEqual(normal.OpacityGain, ripple.OpacityGain, 0.000001);
        Assert.AreEqual(0, ripple.Ripple);
    }

    [TestMethod]
    public void MidRangeMelodyDrivesSmoothInstrumentalBreathWithoutBass()
    {
        var light = new CapsuleLightPulse();
        double minBreath = 1, maxBreath = 0, maxStep = 0;
        double previous = light.InstrumentalBreath;

        for (int i = 0; i < 240; i++)
        {
            double t = i / 60d;
            double phrase = 0.015 + 0.045 * (0.5 - 0.5 * Math.Cos(Math.Tau * t / 2.0));
            light.Advance(new MusicBandSample(phrase, 0, phrase, phrase * 0.35), audioAvailable: true, 1d / 60);
            maxStep = Math.Max(maxStep, Math.Abs(light.InstrumentalBreath - previous));
            previous = light.InstrumentalBreath;
            if (i >= 30)
            {
                minBreath = Math.Min(minBreath, light.InstrumentalBreath);
                maxBreath = Math.Max(maxBreath, light.InstrumentalBreath);
            }
        }

        Assert.IsTrue(light.MelodySwell > 0.25, $"Expected melody swell without bass, got {light.MelodySwell:F3}.");
        Assert.IsTrue(maxBreath > 0.35, $"Expected melodic breath peak > 0.35, got {maxBreath:F3}.");
        Assert.IsTrue(maxBreath - minBreath > 0.08, $"Expected clear melodic breath excursion, got {minBreath:F3}..{maxBreath:F3}.");
        Assert.IsTrue(maxStep < 0.06, $"Breath step too abrupt: {maxStep:F3}.");
    }

    [TestMethod]
    public void DigitalSilenceDecaysCleanlyWhileUnavailableAudioBreathesSoftly()
    {
        var light = new CapsuleLightPulse();
        for (int i = 0; i < 60; i++)
            light.Advance(new MusicBandSample(0.08, 0.02, 0.07, 0.03), audioAvailable: true, 1d / 60);

        Assert.IsTrue(light.InstrumentalBreath > 0.3);

        for (int i = 0; i < 180; i++)
            light.Advance(default, audioAvailable: true, 1d / 60);

        Assert.IsTrue(light.MelodySwell < 0.01, $"MelodySwell should settle in digital silence: {light.MelodySwell:F4}");
        Assert.IsTrue(light.InstrumentalBreath < 0.01, $"InstrumentalBreath should settle in digital silence: {light.InstrumentalBreath:F4}");

        double minFallback = 1, maxFallback = 0;
        for (int i = 0; i < 240; i++)
        {
            light.Advance(default, audioAvailable: false, 1d / 60);
            if (i >= 60)
            {
                minFallback = Math.Min(minFallback, light.InstrumentalBreath);
                maxFallback = Math.Max(maxFallback, light.InstrumentalBreath);
            }
        }

        Assert.IsTrue(minFallback >= 0.14 && maxFallback <= 0.55 && maxFallback - minFallback > 0.12,
            $"Expected gentle fallback breath, got {minFallback:F3}..{maxFallback:F3}.");
    }

    [TestMethod]
    public void ReleaseDecaysOutlineBeatAndInstrumentalBreathSmoothly()
    {
        var light = new CapsuleLightPulse();
        for (int i = 0; i < 30; i++)
            light.Advance(new MusicBandSample(0.03, 0.002, 0.028, 0.01), audioAvailable: true, 1d / 60);
        for (int i = 0; i < 6; i++)
            light.Advance(new MusicBandSample(0.14, 0.12, 0.05, 0.02), audioAvailable: true, 1d / 60);

        double peakBeat = light.OutlineBeat;
        double peakBreath = light.InstrumentalBreath;
        Assert.IsTrue(peakBeat > 0.2 && peakBreath > 0.3);

        light.Release(1d / 60);
        Assert.IsTrue(light.OutlineBeat > peakBeat * 0.7 && light.InstrumentalBreath > peakBreath * 0.7,
            "Release should decay softly rather than snapping to zero.");

        for (int i = 0; i < 60; i++)
            light.Release(1d / 60);

        Assert.IsTrue(light.OutlineBeat < 0.01 && light.InstrumentalBreath < 0.02,
            $"Expected released state to settle, got beat={light.OutlineBeat:F4}, breath={light.InstrumentalBreath:F4}.");
    }

    [STATestMethod]
    public void RimLightStateMachineAndWireframeBrushesTransitionCleanly()
    {
        var rim = new CapsuleRimLight { Width = 320, Height = 44 };
        rim.SetAccentColor(Color.FromRgb(80, 165, 240), animate: false);
        rim.SourcePosition = 0.12;
        rim.Measure(new Size(320, 44));
        rim.Arrange(new Rect(0, 0, 320, 44));

        var tintLayer = (DrawingGroup)typeof(CapsuleRimLight).GetField("_wireframeBreathTint", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(rim)!;
        var coreLayer = (DrawingGroup)typeof(CapsuleRimLight).GetField("_wireframeBreathCore", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(rim)!;
        var innerLayer = (DrawingGroup)typeof(CapsuleRimLight).GetField("_innerBreathOverlay", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(rim)!;
        var phraseOriginField = typeof(CapsuleRimLight).GetField("_phraseOrigin", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var headFootprint = (EllipseGeometry)typeof(CapsuleRimLight).GetField("_headFootprint", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(rim)!;

        // 1. Interlude breathing modulates wireframe & inner glow opacities clearly
        rim.SetPhraseLight(vocal: false, elapsed: 1d / 60, beat: 0, instrumentalBreath: 0.05);
        Assert.AreEqual(CapsuleRimMode.Breathing, rim.ActiveMode);
        double lowTint = tintLayer.Opacity;
        double lowCore = coreLayer.Opacity;
        double lowInner = innerLayer.Opacity;

        rim.SetPhraseLight(vocal: false, elapsed: 1d / 60, beat: 0, instrumentalBreath: 0.85);
        Assert.AreEqual(CapsuleRimMode.Breathing, rim.ActiveMode);
        Assert.IsTrue(tintLayer.Opacity > lowTint + 0.4, $"Wireframe tint did not breathe: {lowTint:F3} -> {tintLayer.Opacity:F3}");
        Assert.IsTrue(coreLayer.Opacity > lowCore + 0.3, $"Wireframe core did not breathe: {lowCore:F3} -> {coreLayer.Opacity:F3}");
        Assert.IsTrue(innerLayer.Opacity > lowInner + 0.3, $"Inner breath did not lift: {lowInner:F3} -> {innerLayer.Opacity:F3}");
        Assert.IsNull(phraseOriginField.GetValue(rim));

        // 2. Vocal phrase entrance -> TransitioningToFlow -> Flowing
        rim.SetPhraseLight(vocal: true, elapsed: 0.12, beat: 0, instrumentalBreath: 0.4);
        Assert.AreEqual(CapsuleRimMode.TransitioningToFlow, rim.ActiveMode);
        Assert.AreEqual(0.12, (double?)phraseOriginField.GetValue(rim) ?? -1, 0.001);

        // Interrupted handoff back toward breath does not jump VocalFlow
        double midFlow = rim.VocalFlow;
        rim.SetPhraseLight(vocal: false, elapsed: 0.02, beat: 0, instrumentalBreath: 0.3);
        Assert.AreEqual(CapsuleRimMode.TransitioningToBreath, rim.ActiveMode);
        Assert.IsTrue(rim.VocalFlow < midFlow && rim.VocalFlow > 0);

        // Resume to full Flowing
        for (int i = 0; i < 45; i++)
        {
            rim.SetPhraseLight(vocal: true, elapsed: 1d / 60, beat: 0, instrumentalBreath: 0.2);
            rim.AdvanceOrbit(1d / 60, 0.6);
        }
        Assert.AreEqual(CapsuleRimMode.Flowing, rim.ActiveMode);
        Assert.AreEqual(1, rim.VocalFlow, 0.001);

        // Updating SourcePosition mid-flight does not teleport the travelling head
        Point headBefore = headFootprint.Center;
        rim.SourcePosition = 0.72;
        rim.AdvanceOrbit(0);
        Assert.IsTrue((headFootprint.Center - headBefore).Length < 0.01, "SourcePosition change moved an active phrase.");

        // 3. Return to interlude clears _phraseOrigin once fully settled
        for (int i = 0; i < 70; i++)
            rim.SetPhraseLight(vocal: false, elapsed: 1d / 60, beat: 0, instrumentalBreath: 0.3);

        Assert.AreEqual(CapsuleRimMode.Breathing, rim.ActiveMode);
        Assert.AreEqual(0, rim.VocalFlow);
        Assert.IsNull(phraseOriginField.GetValue(rim), "_phraseOrigin should release when returning to interlude.");

        // 4. ResetToResting clears flow and enters Resting cleanly
        rim.SetPhraseLight(vocal: true, elapsed: 0, beat: 0, immediate: true);
        rim.AdvanceOrbit(0.2, 0.5);
        rim.ResetToResting(resetOrbitPhase: true);
        Assert.AreEqual(CapsuleRimMode.Resting, rim.ActiveMode);
        Assert.AreEqual(0, rim.VocalFlow);
        Assert.AreEqual(0, rim.MelodyBreathLevel);
        Assert.IsNull(phraseOriginField.GetValue(rim));
    }
}
