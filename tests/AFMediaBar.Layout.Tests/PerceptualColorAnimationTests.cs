using System.Windows.Media;
using System.Windows.Media.Animation;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class PerceptualColorAnimationTests
{
    [TestMethod]
    public void Lerp_ReturnsExactEndpointsAtZeroAndOne()
    {
        var from = Color.FromArgb(0xD8, 0x7A, 0x16, 0x34);
        var to = Color.FromArgb(0x9A, 0x14, 0x3E, 0x78);

        Assert.AreEqual(from, PerceptualColorAnimation.Lerp(from, to, 0.0));
        Assert.AreEqual(to, PerceptualColorAnimation.Lerp(from, to, 1.0));
        Assert.AreEqual(from, PerceptualColorAnimation.Lerp(from, to, -0.5));
        Assert.AreEqual(to, PerceptualColorAnimation.Lerp(from, to, 1.5));
    }

    [TestMethod]
    public void Lerp_DistantHuesAvoidSrgbGrayMudAtMidpoint()
    {
        var crimson = Color.FromRgb(0x8C, 0x16, 0x36);
        var cobalt = Color.FromRgb(0x18, 0x44, 0x8C);

        var okMid = PerceptualColorAnimation.Lerp(crimson, cobalt, 0.5);
        var srgbMid = Color.FromRgb(
            (byte)((crimson.R + cobalt.R) / 2),
            (byte)((crimson.G + cobalt.G) / 2),
            (byte)((crimson.B + cobalt.B) / 2));

        var okC = OklchColor.FromColor(okMid).C;
        var srgbC = OklchColor.FromColor(srgbMid).C;
        Assert.IsTrue(okC > srgbC * 1.4,
            $"OKLCH midpoint chroma ({okC:F3}) should stay significantly richer than muddy sRGB midpoint ({srgbC:F3}).");
    }

    [TestMethod]
    public void Lerp_NeutralToChromaticLocksDestinationHueWithoutColorFlash()
    {
        var slate = Color.FromRgb(0x26, 0x28, 0x2C);
        var amber = Color.FromRgb(0xC6, 0x84, 0x1E);
        double targetHue = OklchColor.FromColor(amber).H;

        for (int i = 2; i <= 9; i++)
        {
            var sample = PerceptualColorAnimation.Lerp(slate, amber, i / 10.0);
            var ok = OklchColor.FromColor(sample);
            double hueErr = OklchColor.HueDistance(ok.H, targetHue);
            Assert.IsTrue(hueErr <= 6.0,
                $"At t={i / 10.0:F1}, expected neutral->amber sample to stay locked near hue {targetHue:F1}°, got {ok.H:F1}° (err={hueErr:F1}°).");
        }
    }

    [TestMethod]
    public void Lerp_ComplementaryJumpSoftensMidArcChromaWithoutGrayCollapse()
    {
        var warmRed = Color.FromRgb(0xA4, 0x22, 0x28);
        var deepTeal = Color.FromRgb(0x16, 0x6C, 0x6E);

        var a = OklchColor.FromColor(warmRed);
        var b = OklchColor.FromColor(deepTeal);
        Assert.IsTrue(OklchColor.HueDistance(a.H, b.H) > 140.0);

        var mid = OklchColor.FromColor(PerceptualColorAnimation.Lerp(warmRed, deepTeal, 0.5));
        double linearAvgC = (a.C + b.C) * 0.5;
        Assert.IsTrue(mid.C < linearAvgC * 0.92,
            $"Near-complementary midpoint chroma ({mid.C:F3}) should inhale softly below linear average ({linearAvgC:F3}).");
        Assert.IsTrue(mid.C >= linearAvgC * 0.55,
            $"Near-complementary midpoint chroma ({mid.C:F3}) should retain editorial tint instead of collapsing to dead gray.");
    }

    [TestMethod]
    public void Lerp_TransparentEndpointHoldsVisiblePigment()
    {
        var transparentRed = Color.FromArgb(0x00, 0xFF, 0x00, 0x00);
        var navy = Color.FromArgb(0xFF, 0x14, 0x28, 0x48);

        var mid = PerceptualColorAnimation.Lerp(transparentRed, navy, 0.5);
        Assert.AreEqual(navy.R, mid.R);
        Assert.AreEqual(navy.G, mid.G);
        Assert.AreEqual(navy.B, mid.B);
        Assert.IsTrue(Math.Abs(mid.A - 128) <= 1);
    }

    [TestMethod]
    public void CreateTimeline_DistantHuesBuildMonotonicKeyFramesEndingAtDestination()
    {
        var from = Color.FromRgb(0x52, 0x0E, 0x22);
        var to = Color.FromRgb(0x12, 0x2A, 0x54);

        var timeline = PerceptualColorAnimation.CreateTimeline(from, to, TimeSpan.FromMilliseconds(840), easeInOut: true);
        Assert.IsInstanceOfType<ColorAnimationUsingKeyFrames>(timeline);

        var frames = ((ColorAnimationUsingKeyFrames)timeline).KeyFrames;
        Assert.IsTrue(frames.Count >= 9);
        Assert.AreEqual(from, frames[0].Value);
        Assert.AreEqual(to, frames[^1].Value);

        double previousPct = -1;
        foreach (ColorKeyFrame frame in frames)
        {
            Assert.IsTrue(frame.KeyTime.Type == KeyTimeType.Percent);
            Assert.IsTrue(frame.KeyTime.Percent > previousPct);
            previousPct = frame.KeyTime.Percent;
        }
        Assert.AreEqual(1.0, previousPct, 1e-6);
    }

    [TestMethod]
    public void Lerp_DarkBlueToWarmAlabasterPolarityFlipAvoidsRosyMauveCast()
    {
        var mistyBlue = Color.FromRgb(0x22, 0x28, 0x3B);
        var warmAlabaster = Color.FromRgb(0xD8, 0xD0, 0xC6);

        var mid = PerceptualColorAnimation.Lerp(mistyBlue, warmAlabaster, 0.5);
        // Clean morning silver-mist midpoint: red should never surge ahead of green into a mauve/pink cast.
        Assert.IsTrue(mid.R <= mid.G + 4 && mid.B >= mid.G,
            $"Dark blue -> warm alabaster midpoint #{mid.R:X2}{mid.G:X2}{mid.B:X2} should glide through clean silver-mist without rosy/mauve cast.");
    }

    [TestMethod]
    public void EaseFluidCrossfade_RespondsPromptlyAndIsMonotonic()
    {
        Assert.AreEqual(0.0, PerceptualColorAnimation.EaseFluidCrossfade(0.0), 1e-6);
        Assert.AreEqual(1.0, PerceptualColorAnimation.EaseFluidCrossfade(1.0), 1e-6);

        double prev = -1;
        for (int i = 0; i <= 20; i++)
        {
            double val = PerceptualColorAnimation.EaseFluidCrossfade(i / 20.0);
            Assert.IsTrue(val >= prev, $"Curve must be monotonic at i={i}: {val} < {prev}");
            prev = val;
        }

        double at17Pct = PerceptualColorAnimation.EaseFluidCrossfade(0.17);
        double at50Pct = PerceptualColorAnimation.EaseFluidCrossfade(0.50);
        Assert.IsTrue(at17Pct is >= 0.14 and <= 0.28, $"Expected responsive early lift at 17%, got {at17Pct:F3}");
        Assert.IsTrue(at50Pct is >= 0.68 and <= 0.85, $"Expected lush settling past midpoint at 50%, got {at50Pct:F3}");
    }
}
