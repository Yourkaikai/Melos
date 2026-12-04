using System.Windows.Media;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 全胶囊自下而上无色晶透纯净水的 OKLCH 光学色板与水平液面物理内核单元测试。
/// Unit tests for the bottom-to-top colorless crystal water OKLCH palette policy and fluid physics kernel.
/// </summary>
[TestClass]
public sealed class CapsuleVolumeWaterTests
{
    /// <summary>
    /// 无论专辑封面颜色如何变化，水体始终保持极低色度的无色晶透水晶质感，同时深浅双极空气与水中读数均保持高对比度。
    /// Across every album hue, the water body stays strictly colorless crystal (ultra-low chroma) while holding
    /// high contrast for both air-chamber and submerged typography in dark and light modes.
    /// </summary>
    [TestMethod]
    public void WaterPaletteRemainsColorlessCrystalWithHighReadoutContrastAcrossAllAlbumHues()
    {
        var albumSamples = new Color?[]
        {
            null,
            Color.FromRgb(0xC6, 0x28, 0x3D), // Crimson
            Color.FromRgb(0xD9, 0x7A, 0x24), // Amber
            Color.FromRgb(0xC9, 0xA2, 0x27), // Gold
            Color.FromRgb(0x28, 0x98, 0x68), // Emerald
            Color.FromRgb(0x1E, 0x88, 0x9E), // Teal
            Color.FromRgb(0x2A, 0x5E, 0xC8), // Cobalt
            Color.FromRgb(0x78, 0x42, 0xC4), // Violet
            Color.FromRgb(0x88, 0x8A, 0x8E), // Neutral gray
        };

        foreach (var dark in new[] { true, false })
        {
            foreach (var focus in new[] { false, true })
            {
                foreach (var album in albumSamples)
                {
                    var palette = CapsuleWaterPalettePolicy.Resolve(album, isDarkSurface: dark, useFocusPalette: focus);
                    Assert.IsTrue(
                        palette.DispersionChroma <= CapsuleWaterPalettePolicy.MaxColorlessBodyChroma + 1e-6,
                        $"Water chroma {palette.DispersionChroma:F4} exceeded colorless crystal ceiling for album={album}, dark={dark}.");

                    var midBodyOk = OklchColor.FromColor(palette.WaterMidTransmittance);
                    Assert.IsTrue(midBodyOk.C <= 0.025,
                        $"Water body should remain colorless crystal, got C={midBodyOk.C:F4} for album={album}.");

                    var chamberBg = Color.FromRgb(
                        (byte)((palette.ChamberTop.R + palette.ChamberBottom.R) / 2),
                        (byte)((palette.ChamberTop.G + palette.ChamberBottom.G) / 2),
                        (byte)((palette.ChamberTop.B + palette.ChamberBottom.B) / 2));
                    double chamberRatio = PanelArtworkPalettePolicy.ContrastRatio(palette.ChamberInk, chamberBg);
                    Assert.IsTrue(chamberRatio >= 8.0,
                        $"Air-chamber contrast too low ({chamberRatio:F2}) for dark={dark}, focus={focus}.");

                    double waterBgAlpha = palette.WaterMidTransmittance.A / 255.0;
                    var waterEffective = Color.FromRgb(
                        (byte)Math.Round(palette.WaterMidTransmittance.R * waterBgAlpha + chamberBg.R * (1.0 - waterBgAlpha)),
                        (byte)Math.Round(palette.WaterMidTransmittance.G * waterBgAlpha + chamberBg.G * (1.0 - waterBgAlpha)),
                        (byte)Math.Round(palette.WaterMidTransmittance.B * waterBgAlpha + chamberBg.B * (1.0 - waterBgAlpha)));
                    double waterRatio = PanelArtworkPalettePolicy.ContrastRatio(palette.WaterInk, waterEffective);
                    Assert.IsTrue(waterRatio >= 7.0,
                        $"Submerged water ink contrast too low ({waterRatio:F2}) for dark={dark}, focus={focus}.");
                }
            }
        }
    }

    /// <summary>
    /// 专辑色仅以极微弱的白水晶色散方向温柔联动，专注配色下色散进一步柔和收敛，绝不染成彩色油漆。
    /// Album artwork contributes only a subtle crystal dispersion shift, softened further in focus mode.
    /// </summary>
    [TestMethod]
    public void WaterPaletteAppliesWhisperAlbumDispersionAndSoftensInFocusMode()
    {
        var neutral = CapsuleWaterPalettePolicy.Resolve(null, isDarkSurface: true);
        var crimson = CapsuleWaterPalettePolicy.Resolve(Color.FromRgb(0xC6, 0x28, 0x3D), isDarkSurface: true);
        var focusCrimson = CapsuleWaterPalettePolicy.Resolve(Color.FromRgb(0xC6, 0x28, 0x3D), isDarkSurface: true, useFocusPalette: true);

        Assert.AreEqual(CapsuleWaterPalettePolicy.NeutralQuartzHue, neutral.DispersionHue, 0.001);
        Assert.IsTrue(crimson.DispersionChroma > neutral.DispersionChroma, "Chromatic artwork should add subtle optical dispersion.");
        Assert.IsTrue(focusCrimson.DispersionChroma < crimson.DispersionChroma, "Focus palette should soften dispersion chroma.");
    }

    /// <summary>
    /// 50% 精准收敛到 0.50 中线液位，自下而上注水触发正向冲量与行进涟漪，退水触发负向冲量与玻璃退水薄光膜，停留后干净释放。
    /// 50% converges to 0.50 mid-height, rising volume emits positive ripples, falling volume leaves a wet veil,
    /// and the simulation stops cleanly after hold + exit.
    /// </summary>
    [TestMethod]
    public void FluidPhysicsTracksBottomToTopFiftyPercentAndDirectionalRipples()
    {
        var physics = new CapsuleWaterPhysics();

        physics.TriggerVolume(50, deltaSteps: +2, previousPercent: 44);
        Assert.IsTrue(physics.IsActive);
        Assert.AreEqual(50, physics.VolumePercent);
        Assert.AreEqual(0.50, physics.TargetFill, 1e-6);
        Assert.IsTrue(physics.TargetFlowImpulse > 0.4, "Rising fill should inject positive vertical momentum.");
        Assert.AreEqual(+1, physics.LastDirection);

        bool hasRisingRipple = false;
        foreach (var rip in physics.Ripples)
        {
            if (rip.Active && rip.Direction > 0)
                hasRisingRipple = true;
        }
        Assert.IsTrue(hasRisingRipple, "Increasing volume should spawn an outward-traveling rising surface ripple.");

        double phaseAtStart = physics.FlowPhase;
        for (int i = 0; i < 4; i++)
            physics.Advance(1.0 / 60.0);
        Assert.IsTrue(physics.FlowImpulse > 0.30, "C1-smoothed FlowImpulse should rise cleanly within a few frames.");

        for (int i = 0; i < 38; i++)
            physics.Advance(1.0 / 60.0);

        Assert.IsTrue(physics.FlowPhase > phaseAtStart + 0.15, "Positive flow impulse should advance caustic phase upward.");
        Assert.AreEqual(0.50, physics.DisplayFill, 0.02, "DisplayFill should settle smoothly near 50% mid-height.");
        Assert.AreEqual(1.0, physics.Reveal, 0.01, "Capsule should have transitioned fully into crystal water state.");
        Assert.AreEqual(0.0, physics.MediaPresence, 0.01, "Resting media stage should be fully tucked away.");

        physics.TriggerVolume(34, deltaSteps: -2, previousPercent: 50);
        Assert.IsTrue(physics.TargetFlowImpulse < -0.4, "Falling volume should inject negative vertical momentum.");
        Assert.AreEqual(-1, physics.LastDirection);

        double phaseBeforeDrop = physics.FlowPhase;
        for (int i = 0; i < 12; i++)
            physics.Advance(1.0 / 60.0);

        Assert.IsTrue(physics.FlowImpulse < -0.20, "Smoothed impulse should cross smoothly into negative flow.");
        Assert.IsTrue(physics.FlowPhase < phaseBeforeDrop, "Negative impulse should reverse caustic drift downward.");
        Assert.IsTrue(physics.TrailingFill > physics.DisplayFill + 0.005, "Receding water should leave a thin wet glass veil.");

        bool active = true;
        for (int i = 0; i < 240; i++)
            active = physics.Advance(1.0 / 60.0);

        Assert.IsFalse(active, "Physics should deactivate cleanly after hold and exit duration.");
        Assert.IsFalse(physics.IsActive);
        Assert.AreEqual(0.0, physics.Reveal, 1e-6);
        Assert.AreEqual(1.0, physics.MediaPresence, 1e-6);
    }

    /// <summary>
    /// 四通道入退场严格隔离原媒体与音量数字（零文字重影），且在退场中途再次滚轮时各通道均连续衔接不跳变。
    /// Four-channel enter/exit choreography keeps media content and volume UI mutually clear (zero text overlap)
    /// and recovers seamlessly without discontinuities when interrupted mid-exit.
    /// </summary>
    [TestMethod]
    public void StageChoreographyPreventsMediaAndVolumeUiOverlapAcrossEnterExitAndMidExitInterrupt()
    {
        const double dt = 1.0 / 60.0;
        var physics = new CapsuleWaterPhysics();
        physics.TriggerVolume(50, deltaSteps: +1, previousPercent: 48);

        // Full Enter -> Hold -> Exit pass: check zero mutual overlap at every single frame.
        double maxOverlap = 0;
        for (int i = 0; i < 180; i++)
        {
            physics.Advance(dt);
            double overlap = physics.MediaPresence * physics.UiPresence;
            if (overlap > maxOverlap)
                maxOverlap = overlap;
        }
        Assert.IsTrue(maxOverlap <= 0.03, $"Media stage and volume UI overlapped excessively (max={maxOverlap:F4}).");
        Assert.IsFalse(physics.IsActive, "Physics should finish exiting cleanly.");

        // Mid-Exit interruption test: scroll again while halfway through exit and verify smooth continuous recovery.
        physics.TriggerVolume(50, deltaSteps: +1, previousPercent: 48);
        for (int i = 0; i < 105; i++) // 1.75s -> hold ended at 1.45s, ~0.30s into exit
            physics.Advance(dt);

        Assert.IsTrue(physics.MediaPresence > 0.15 && physics.MediaPresence < 0.95,
            $"Expected mid-exit media recovery, got MediaPresence={physics.MediaPresence:F3}.");

        var before = physics.Stage;
        double fillBefore = physics.DisplayFill;
        physics.TriggerVolume(54, deltaSteps: +2, previousPercent: 50);

        // Synchronous trigger must not teleport any presence channel or water level.
        Assert.AreEqual(before.MediaPresence, physics.MediaPresence, 1e-6);
        Assert.AreEqual(before.ShellPresence, physics.ShellPresence, 1e-6);
        Assert.AreEqual(before.WaterPresence, physics.WaterPresence, 1e-6);
        Assert.AreEqual(before.UiPresence, physics.UiPresence, 1e-6);
        Assert.AreEqual(fillBefore, physics.DisplayFill, 1e-6);

        // Advance smoothly back into full water mode and verify smooth monotonic recovery without overlap.
        for (int i = 0; i < 22; i++)
        {
            var prev = physics.Stage;
            physics.Advance(dt);
            Assert.IsTrue(Math.Abs(physics.MediaPresence - prev.MediaPresence) <= 0.18);
            Assert.IsTrue(Math.Abs(physics.ShellPresence - prev.ShellPresence) <= 0.14);
            Assert.IsTrue(Math.Abs(physics.WaterPresence - prev.WaterPresence) <= 0.12);
            Assert.IsTrue(Math.Abs(physics.UiPresence - prev.UiPresence) <= 0.14);
            Assert.IsTrue(physics.MediaPresence * physics.UiPresence <= 0.03);
        }

        Assert.AreEqual(0.0, physics.MediaPresence, 0.01);
        Assert.AreEqual(1.0, physics.ShellPresence, 0.01);
        Assert.AreEqual(1.0, physics.WaterPresence, 0.01);
        Assert.AreEqual(1.0, physics.UiPresence, 0.01);
    }

    /// <summary>
    /// 快速上滚后立刻反向下滚时，FlowImpulse 与 SloshEnergy 保持 C¹ 连续平滑过零，绝不出现单帧水面倾斜跳变。
    /// Rapid Up->Down wheel reversals smoothly cross zero in FlowImpulse and SloshEnergy without 1-frame tilt snaps.
    /// </summary>
    [TestMethod]
    public void RapidDirectionReversalMaintainsC1SmoothImpulseAndSloshWithoutSnapping()
    {
        const double dt = 1.0 / 60.0;
        var physics = new CapsuleWaterPhysics();
        physics.TriggerVolume(50, deltaSteps: +2, previousPercent: 44);
        for (int i = 0; i < 5; i++)
            physics.Advance(dt);

        double impulseBeforeReversal = physics.FlowImpulse;
        double sloshBeforeReversal = physics.SloshEnergy;
        double velocityBeforeReversal = physics.FillVelocity;
        double filmBeforeReversal = physics.TrailingFill;
        double crestBeforeReversal = physics.SampleSurfaceDisplacement(0.7);
        Assert.IsTrue(impulseBeforeReversal > 0.35, $"Expected strong upward impulse before reversal, got {impulseBeforeReversal:F3}.");

        // Immediately reverse scroll direction downward!
        physics.TriggerVolume(44, deltaSteps: -2, previousPercent: 50);

        // Zero instantaneous jump on the trigger frame itself.
        Assert.AreEqual(impulseBeforeReversal, physics.FlowImpulse, 1e-6, "FlowImpulse must not teleport on reversal.");
        Assert.AreEqual(sloshBeforeReversal, physics.SloshEnergy, 1e-6, "SloshEnergy must not teleport on reversal.");
        Assert.AreEqual(velocityBeforeReversal, physics.FillVelocity, 1e-9, "The rising fill must brake through its current velocity.");
        Assert.AreEqual(filmBeforeReversal, physics.TrailingFill, 1e-9, "Wet glass follows the actual level reached before reversal.");
        Assert.AreEqual(crestBeforeReversal, physics.SampleSurfaceDisplacement(0.7), 1e-9);

        bool crossedZeroSmoothly = false;
        double prevImpulse = physics.FlowImpulse;
        for (int i = 0; i < 18; i++)
        {
            physics.Advance(dt);
            double stepDelta = Math.Abs(physics.FlowImpulse - prevImpulse);
            Assert.IsTrue(stepDelta <= 0.38, $"Single-frame FlowImpulse jump too sharp ({stepDelta:F3}) at frame {i}.");
            if (prevImpulse >= 0 && physics.FlowImpulse < 0)
                crossedZeroSmoothly = true;
            prevImpulse = physics.FlowImpulse;
        }

        Assert.IsTrue(crossedZeroSmoothly, "FlowImpulse should cross smoothly from positive to negative after reversal.");
        Assert.IsTrue(physics.FlowImpulse < -0.15, "FlowImpulse should establish downward drawdown after braking.");
    }

    /// <summary>
    /// 逐位数字光学滚轮在连续滚动时平滑推进、在音频异步微调 1% 时不重复跳滚，且静音图标按连续渐变变形。
    /// Per-digit optical roll progresses smoothly, reconciles minor async confirmation deltas in flight without
    /// double-rolling, and MuteMorph transitions continuously across 0%.
    /// </summary>
    [TestMethod]
    public void PerDigitOpticalRollAndMuteMorphTransitionContinuouslyAndReconcileInFlight()
    {
        const double dt = 1.0 / 60.0;
        var physics = new CapsuleWaterPhysics();

        // Fresh entrance settles cleanly without busy double-rolling while UI fades in.
        physics.TriggerVolume(50, deltaSteps: +1, previousPercent: 48);
        Assert.AreEqual(1.0, physics.DigitRollProgress, 1e-6);
        for (int i = 0; i < 18; i++)
            physics.Advance(dt);

        // Next scroll while visible launches per-digit roll 50 -> 52.
        physics.TriggerVolume(52, deltaSteps: +1, previousPercent: 50);
        Assert.AreEqual(50, physics.PreviousVolumePercent);
        Assert.AreEqual(52, physics.VolumePercent);
        Assert.AreEqual(0.0, physics.DigitRollProgress, 1e-6);
        Assert.AreEqual(+1, physics.DigitRollDirection);

        physics.Advance(dt);
        physics.Advance(dt);
        double midProgress = physics.DigitRollProgress;
        Assert.IsTrue(midProgress > 0.10 && midProgress < 0.45);

        // Async audio confirmation adjusts 52 -> 51 in flight without resetting roll progress to 0!
        physics.SyncConfirmedVolume(51);
        Assert.AreEqual(51, physics.VolumePercent);
        Assert.AreEqual(midProgress, physics.DigitRollProgress, 1e-6, "Minor in-flight confirmation must not restart digit roll.");

        for (int i = 0; i < 12; i++)
            physics.Advance(dt);
        Assert.AreEqual(1.0, physics.DigitRollProgress, 1e-6);
        Assert.AreEqual(51, physics.PreviousVolumePercent);

        // Continuous MuteMorph when dropping to 0% and returning to 4%.
        physics.TriggerVolume(0, deltaSteps: -2, previousPercent: 2);
        Assert.IsTrue(physics.MuteMorph < 0.05, "MuteMorph should start near 0 and morph smoothly instead of snapping.");
        for (int i = 0; i < 4; i++)
            physics.Advance(dt);
        Assert.IsTrue(physics.MuteMorph > 0.30 && physics.MuteMorph < 0.96, "MuteMorph should pass through intermediate crossfade.");
        for (int i = 0; i < 16; i++)
            physics.Advance(dt);
        Assert.AreEqual(1.0, physics.MuteMorph, 0.02);
    }

    /// <summary>
    /// 满管（100%）继续上滚激发水晶棱镜全扫光；空腔（0%）继续下滚激发底壁微光提示；精简动效瞬间落位。
    /// Boundary scrolls at 100% and 0% trigger subtle pulses, and reduced motion snaps fill cleanly.
    /// </summary>
    [TestMethod]
    public void FluidPhysicsHandlesBoundaryPulsesAndReducedMotion()
    {
        var physics = new CapsuleWaterPhysics();
        physics.TriggerVolume(100, deltaSteps: +1, previousPercent: 100);
        Assert.AreEqual(1.0, physics.FullBoundaryPulse, 1e-6);

        physics.TriggerVolume(0, deltaSteps: -1, previousPercent: 0);
        Assert.AreEqual(1.0, physics.EmptyBoundaryPulse, 1e-6);

        var reduced = new CapsuleWaterPhysics();
        reduced.TriggerVolume(50, deltaSteps: +1, previousPercent: 48, reducedMotion: true);
        Assert.AreEqual(0.50, reduced.DisplayFill, 1e-6);
        Assert.AreEqual(1.0, reduced.Reveal, 1e-6);
        Assert.AreEqual(0.0, reduced.FlowImpulse, 1e-6);
    }

    [TestMethod]
    public void SurfaceImpulseTravelsAndSettlesAtDifferentRefreshRates()
    {
        foreach (var refreshRate in new[] { 30, 60, 144 })
        {
            var physics = new CapsuleWaterPhysics();
            physics.TriggerVolume(50, +1, 48);
            double dt = 1.0 / refreshRate;
            for (int i = 0; i < (int)Math.Round(0.15 * refreshRate); i++)
                physics.Advance(dt);

            Assert.IsTrue(physics.SampleSurfaceDisplacement(0.6) > 0.02, "A single notch should raise a visible crest at the inlet.");
            Assert.IsTrue(physics.SampleSurfaceDisplacement(0.1) < -0.02, "Water displaced at the inlet must draw down elsewhere.");

            for (int i = 0; i < (int)Math.Round(0.15 * refreshRate); i++)
                physics.Advance(dt);

            Assert.IsTrue(physics.SampleSurfaceDisplacement(0.9) > physics.SampleSurfaceDisplacement(0.6) + 0.02,
                "The crest must travel to the end of the chamber.");
            for (int i = 0; i < refreshRate; i++)
                physics.Advance(dt);

            Assert.IsTrue(physics.IsHolding);
            for (int x = 0; x <= 10; x++)
                Assert.IsTrue(Math.Abs(physics.SampleSurfaceDisplacement(x / 10.0)) < 0.002, "The held water should settle before dismissal.");
        }
    }

    [TestMethod]
    public void ANotchSendsTwoDistinctCrestsAwayFromTheInlet()
    {
        var physics = new CapsuleWaterPhysics();
        physics.TriggerVolume(50, +1, 48);
        physics.Advance(0.15);
        double inlet = physics.SampleSurfaceDisplacement(0.70);
        Assert.IsTrue(physics.SampleSurfaceDisplacement(0.58) > inlet + 0.025);
        Assert.IsTrue(physics.SampleSurfaceDisplacement(0.82) > inlet + 0.025);

        physics.Advance(0.10);
        Assert.IsTrue(physics.SampleSurfaceDisplacement(0.49) > physics.SampleSurfaceDisplacement(0.58) + 0.015);
        Assert.IsTrue(physics.SampleSurfaceDisplacement(0.92) > physics.SampleSurfaceDisplacement(0.82) + 0.015);
    }

    [TestMethod]
    public void ContinuedBoundaryScrollAndReducedMotionDoNotExciteTheSurface()
    {
        foreach (var (level, direction) in new[] { (0, -1), (100, 1) })
        {
            var physics = new CapsuleWaterPhysics();
            for (int notch = 0; notch < 10; notch++)
            {
                physics.TriggerVolume(level, direction, level);
                physics.Advance(0.05);
            }
            Assert.AreEqual(0.0, physics.FlowImpulse);
            Assert.AreEqual(0.0, physics.SloshEnergy);
            Assert.AreEqual(0.0, physics.FlowPhase);
            Assert.AreEqual(0.0, physics.SampleSurfaceDisplacement(0.75));
        }

        var reduced = new CapsuleWaterPhysics();
        reduced.TriggerVolume(50, +1, 48);
        reduced.Advance(0.15);
        Assert.IsTrue(Math.Abs(reduced.SampleSurfaceDisplacement(0.6)) > 0.02);
        reduced.TriggerVolume(48, -1, 50, reducedMotion: true);
        reduced.Advance(0.15);
        Assert.AreEqual(0.0, reduced.SampleSurfaceDisplacement(0.6));
        Assert.AreEqual(0.48, reduced.DisplayFill, 1e-9);
    }
}
