using System.Windows;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Utils;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 专注模式跨屏飞行轨迹策略单测：覆盖贝塞尔缓动单调性、起止边界精确命中、抛物线抬升、
/// 圆角/画面叠化/倾角收敛、负坐标副屏虚拟画布与目标显示器选择。
/// Unit tests for <see cref="FocusFlightPathPolicy"/> covering cubic-Bezier monotonicity, exact endpoints,
/// parabolic lift, corner/dissolve/tilt convergence, negative-coordinate secondary displays, and monitor selection.
/// </summary>
[TestClass]
public sealed class FocusFlightPathPolicyTests
{
    [TestMethod]
    public void EaseFlightCubic_ExactEndpointsAndStrictlyMonotonic()
    {
        Assert.AreEqual(0.0, FocusFlightPathPolicy.EaseFlightCubic(-0.2), 1e-6);
        Assert.AreEqual(0.0, FocusFlightPathPolicy.EaseFlightCubic(0.0), 1e-6);
        Assert.AreEqual(0.0, FocusFlightPathPolicy.EaseFlightCubic(double.NaN), 1e-6);
        Assert.AreEqual(1.0, FocusFlightPathPolicy.EaseFlightCubic(1.0), 1e-6);
        Assert.AreEqual(1.0, FocusFlightPathPolicy.EaseFlightCubic(1.5), 1e-6);

        double previous = 0.0;
        for (int i = 1; i <= 50; i++)
        {
            double current = FocusFlightPathPolicy.EaseFlightCubic(i / 50.0);
            Assert.IsTrue(current > previous, $"Expected monotonic increase at step {i}: {current} <= {previous}");
            previous = current;
        }
    }

    [TestMethod]
    public void Evaluate_EndpointsMatchExactStartAndTargetRects()
    {
        var start = new Rect(1200, 900, 620, 224);
        var target = new Rect(-1920, 0, 1920, 1080);

        var first = FocusFlightPathPolicy.Evaluate(start, target, 0.0);
        Assert.AreEqual(start.Left, first.Left, 1e-6);
        Assert.AreEqual(start.Top, first.Top, 1e-6);
        Assert.AreEqual(start.Width, first.Width, 1e-6);
        Assert.AreEqual(start.Height, first.Height, 1e-6);
        Assert.AreEqual(FocusFlightPathPolicy.DefaultStartCornerRadius, first.CornerRadius, 1e-6);
        Assert.AreEqual(1.0, first.CardImageOpacity, 1e-6);
        Assert.AreEqual(0.0, first.AmbientFieldOpacity, 1e-6);
        Assert.AreEqual(0.0, first.GlowOpacity, 1e-6);
        Assert.AreEqual(0.0, first.TiltDegrees, 1e-6);

        var last = FocusFlightPathPolicy.Evaluate(start, target, 1.0);
        Assert.AreEqual(target.Left, last.Left, 1e-6);
        Assert.AreEqual(target.Top, last.Top, 1e-6);
        Assert.AreEqual(target.Width, last.Width, 1e-6);
        Assert.AreEqual(target.Height, last.Height, 1e-6);
        Assert.AreEqual(0.0, last.CornerRadius, 1e-6);
        Assert.AreEqual(0.0, last.CardImageOpacity, 1e-6);
        Assert.AreEqual(1.0, last.AmbientFieldOpacity, 1e-6);
        Assert.AreEqual(0.0, last.GlowOpacity, 1e-6);
        Assert.AreEqual(0.0, last.TiltDegrees, 1e-6);
    }

    [TestMethod]
    public void Evaluate_MidFlightHasParabolicLiftNegativeTiltTowardLeftMonitorAndCrossDissolve()
    {
        var start = new Rect(1400, 800, 600, 220);
        var leftSecondary = new Rect(-1920, 0, 1920, 1080);

        var lift = FocusFlightPathPolicy.Evaluate(start, leftSecondary, 0.18);
        Assert.IsTrue(lift.Width > start.Width);
        Assert.AreEqual(FocusFlightPathPolicy.DefaultStartCornerRadius, lift.CornerRadius, 1e-6);

        var mid = FocusFlightPathPolicy.Evaluate(start, leftSecondary, 0.48);
        Assert.IsTrue(mid.CornerRadius > 0.1 && mid.CornerRadius < FocusFlightPathPolicy.DefaultStartCornerRadius - 0.1);
        Assert.IsTrue(mid.CardImageOpacity > 0.05 && mid.CardImageOpacity < 0.95);
        Assert.AreEqual(1.0, mid.CardImageOpacity + mid.AmbientFieldOpacity, 1e-6);
        Assert.IsTrue(mid.GlowOpacity > 0.5);
        Assert.IsTrue(mid.TiltDegrees < 0.0 && mid.TiltDegrees >= -FocusFlightPathPolicy.MaxTiltDegrees);

        var settled = FocusFlightPathPolicy.Evaluate(start, leftSecondary, 0.90);
        Assert.AreEqual(0.0, settled.TiltDegrees, 1e-6);
        Assert.AreEqual(0.0, settled.CornerRadius, 1e-6);
    }

    [TestMethod]
    public void ComputeVirtualCanvasBounds_CoversNegativeLeftSecondaryMonitorWithPadding()
    {
        var start = new Rect(1200, 1800, 620, 224);
        var leftSecondary = new Rect(-1920, 0, 1920, 1080);

        var bounds = FocusFlightPathPolicy.ComputeVirtualCanvasBounds(start, leftSecondary);

        Assert.AreEqual(-1920 - FocusFlightPathPolicy.VirtualCanvasPadding, bounds.Left, 1e-6);
        Assert.AreEqual(0 - FocusFlightPathPolicy.VirtualCanvasPadding, bounds.Top, 1e-6);
        Assert.AreEqual(1820 + FocusFlightPathPolicy.VirtualCanvasPadding, bounds.Right, 1e-6);
        Assert.AreEqual(2024 + FocusFlightPathPolicy.VirtualCanvasPadding, bounds.Bottom, 1e-6);
    }

    [TestMethod]
    public void SelectTargetMonitor_PrefersSecondaryWhenLaunchedFromPrimaryAndStaysOnSecondary()
    {
        var primary = new MonitorUtil.MonitorInfo
        {
            deviceName = @"\\.\DISPLAY1",
            isPrimary = true,
            monitorArea = new Rect(0, 0, 3840, 2160)
        };
        var secondary = new MonitorUtil.MonitorInfo
        {
            deviceName = @"\\.\DISPLAY2",
            isPrimary = false,
            monitorArea = new Rect(-1920, 0, 1920, 1080)
        };

        var fromPrimary = FocusFlightPathPolicy.SelectTargetMonitorArea(primary, [primary, secondary]);
        Assert.AreEqual(secondary.monitorArea, fromPrimary);

        var fromSecondary = FocusFlightPathPolicy.SelectTargetMonitorArea(secondary, [primary, secondary]);
        Assert.AreEqual(secondary.monitorArea, fromSecondary);

        var singleDisplay = FocusFlightPathPolicy.SelectTargetMonitorArea(primary, [primary]);
        Assert.AreEqual(primary.monitorArea, singleDisplay);
    }

    [TestMethod]
    public void FocusDisplayTarget_ExplicitPrimaryAndSecondaryAndDirectionHint()
    {
        var primary = new MonitorUtil.MonitorInfo
        {
            deviceName = @"\\.\DISPLAY1",
            isPrimary = true,
            monitorArea = new Rect(0, 0, 3840, 2160)
        };
        var leftSecondary = new MonitorUtil.MonitorInfo
        {
            deviceName = @"\\.\DISPLAY2",
            isPrimary = false,
            monitorArea = new Rect(-1920, 0, 1920, 1080)
        };
        var rightSecondary = new MonitorUtil.MonitorInfo
        {
            deviceName = @"\\.\DISPLAY3",
            isPrimary = false,
            monitorArea = new Rect(3840, 0, 1920, 1080)
        };

        Assert.IsFalse(FocusFlightPathPolicy.HasSecondaryMonitor([primary]));
        Assert.IsTrue(FocusFlightPathPolicy.HasSecondaryMonitor([primary, leftSecondary]));

        Assert.AreEqual(primary.monitorArea,
            FocusFlightPathPolicy.SelectTargetMonitorArea(primary, [primary, leftSecondary], FocusDisplayTarget.Primary));
        Assert.AreEqual(leftSecondary.monitorArea,
            FocusFlightPathPolicy.SelectTargetMonitorArea(primary, [primary, leftSecondary], FocusDisplayTarget.Secondary));

        Assert.AreEqual("left", FocusFlightPathPolicy.ResolveSecondaryDirectionHint(primary, leftSecondary));
        Assert.AreEqual("right", FocusFlightPathPolicy.ResolveSecondaryDirectionHint(primary, rightSecondary));
    }
}
