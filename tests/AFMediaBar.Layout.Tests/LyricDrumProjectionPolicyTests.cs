using AFMediaBar.Classes.Services.Lyrics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 3D 光学柱面滚筒歌词投影策略单测：覆盖焦点中脊保真、上下斜坡柱面压扁、景深模糊、
/// 动效降级与线性插值不变量。
/// Unit tests for <see cref="LyricDrumProjectionPolicy"/> covering focal-ridge fidelity,
/// upper/lower slope foreshortening, depth-of-field blur, reduced-motion degradation, and interpolation.
/// </summary>
[TestClass]
public sealed class LyricDrumProjectionPolicyTests
{
    [TestMethod]
    public void Evaluate_AtFocalRidgeZeroDegrees_IsCrispOneToOneWithZeroBlur()
    {
        var pose = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.ActiveRestAngleDegrees, motionStrength: 1.0, allowBlur: true);

        Assert.AreEqual(1.0, pose.ScaleX, 1e-6);
        Assert.AreEqual(1.0, pose.ScaleY, 1e-6);
        Assert.AreEqual(0.0, pose.OffsetX, 1e-6);
        Assert.AreEqual(1.0, pose.Opacity, 1e-6);
        Assert.AreEqual(0.0, pose.BlurRadius, 1e-6);
    }

    [TestMethod]
    public void Evaluate_SymmetricAngles_ProduceSymmetricGeometryAndDepth()
    {
        var upper = LyricDrumProjectionPolicy.Evaluate(-38.0, motionStrength: 1.0, allowBlur: true);
        var lower = LyricDrumProjectionPolicy.Evaluate(38.0, motionStrength: 1.0, allowBlur: true);

        Assert.AreEqual(upper.ScaleX, lower.ScaleX, 1e-6);
        Assert.AreEqual(upper.ScaleY, lower.ScaleY, 1e-6);
        Assert.AreEqual(upper.OffsetX, lower.OffsetX, 1e-6);
        Assert.AreEqual(upper.Opacity, lower.Opacity, 1e-6);
        Assert.AreEqual(upper.BlurRadius, lower.BlurRadius, 1e-6);
    }

    [TestMethod]
    public void Evaluate_MonotonicForeshorteningAndBlur_AsElevationIncreases()
    {
        var active = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.ActiveRestAngleDegrees);
        var next = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.NextRestAngleDegrees);
        var next2 = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.Next2RestAngleDegrees);
        var emerging = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.EmergingStartAngleDegrees);

        Assert.IsTrue(active.ScaleY > next.ScaleY && next.ScaleY > next2.ScaleY && next2.ScaleY > emerging.ScaleY);
        Assert.IsTrue(active.ScaleX > next.ScaleX && next.ScaleX > next2.ScaleX && next2.ScaleX > emerging.ScaleX);
        Assert.IsTrue(active.OffsetX < next.OffsetX && next.OffsetX < next2.OffsetX && next2.OffsetX < emerging.OffsetX);
        Assert.IsTrue(active.Opacity > next.Opacity && next.Opacity > next2.Opacity && next2.Opacity > emerging.Opacity);
        Assert.IsTrue(active.BlurRadius < next.BlurRadius && next.BlurRadius < next2.BlurRadius && next2.BlurRadius < emerging.BlurRadius);
    }

    [TestMethod]
    public void Evaluate_ReducedMotionOrDisallowBlur_DegradesCleanlyToFlatZeroBlur()
    {
        var flat = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.Next2RestAngleDegrees, motionStrength: 0.0, allowBlur: true);
        Assert.AreEqual(1.0, flat.ScaleX, 1e-6);
        Assert.AreEqual(1.0, flat.ScaleY, 1e-6);
        Assert.AreEqual(0.0, flat.OffsetX, 1e-6);
        Assert.AreEqual(0.0, flat.BlurRadius, 1e-6);

        var noBlur = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.Next2RestAngleDegrees, motionStrength: 1.0, allowBlur: false);
        Assert.IsTrue(noBlur.ScaleY < 1.0);
        Assert.AreEqual(0.0, noBlur.BlurRadius, 1e-6);
    }

    [TestMethod]
    public void Lerp_ClampsEndpointsAndInterpolatesMidpoint()
    {
        var from = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.NextRestAngleDegrees);
        var to = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.ActiveRestAngleDegrees);

        Assert.AreEqual(from, LyricDrumProjectionPolicy.Lerp(from, to, -0.5));
        Assert.AreEqual(to, LyricDrumProjectionPolicy.Lerp(from, to, 1.5));

        var mid = LyricDrumProjectionPolicy.Lerp(from, to, 0.5);
        Assert.AreEqual((from.ScaleY + to.ScaleY) / 2.0, mid.ScaleY, 1e-6);
        Assert.AreEqual((from.BlurRadius + to.BlurRadius) / 2.0, mid.BlurRadius, 1e-6);
    }

    [TestMethod]
    public void Evaluate_3DDrumOnVersusFlatOff_HasClearVisualDistinction()
    {
        var flatNext = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.NextRestAngleDegrees, motionStrength: 0.0, allowBlur: false);
        var drumNext = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.NextRestAngleDegrees, motionStrength: 1.0, allowBlur: false);
        var drumNext2 = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.Next2RestAngleDegrees, motionStrength: 1.0, allowBlur: false);

        // Flat mode must be strictly orthographic (1:1 scale, zero curved offset).
        Assert.AreEqual(1.0, flatNext.ScaleX, 1e-6);
        Assert.AreEqual(1.0, flatNext.ScaleY, 1e-6);
        Assert.AreEqual(0.0, flatNext.OffsetX, 1e-6);

        // 3D drum mode must produce unmistakable cylindrical foreshortening and inward arc indentation.
        Assert.IsTrue(drumNext.ScaleY <= 0.83, $"Expected visible 3D foreshortening at NextRestAngle, got {drumNext.ScaleY:0.000}");
        Assert.IsTrue(drumNext.OffsetX >= 6.0, $"Expected clear inward arc offset at NextRestAngle, got {drumNext.OffsetX:0.00}");
        Assert.IsTrue(drumNext2.ScaleY <= 0.62, $"Expected strong horizon foreshortening at Next2RestAngle, got {drumNext2.ScaleY:0.000}");
        Assert.IsTrue(drumNext2.OffsetX >= 14.0, $"Expected deep horizon arc indentation at Next2RestAngle, got {drumNext2.OffsetX:0.00}");
    }
}
