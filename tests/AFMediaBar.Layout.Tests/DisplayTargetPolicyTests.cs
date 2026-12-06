using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Windows;

namespace AFMediaBar.Layout.Tests;

/// <summary>显示器目标、全屏边界和物理像素放置测试。 / Display-target, fullscreen-boundary, and physical-pixel placement tests.</summary>
[TestClass]
public sealed class DisplayTargetPolicyTests
{
    [TestMethod]
    public void FixedTargetFallsBackWithoutDiscardingReconnectPreference()
    {
        var primary = Monitor("DISPLAY1", true, new Rect(0, 0, 1920, 1040), 96);
        var secondary = Monitor("DISPLAY2", false, new Rect(-2560, 0, 2560, 1400), 144);

        Assert.AreSame(secondary, DisplayTargetPolicy.ResolveFixed([primary, secondary], "display2"));
        Assert.AreSame(primary, DisplayTargetPolicy.ResolveFixed([primary], "DISPLAY2"));
        Assert.AreSame(secondary, DisplayTargetPolicy.ResolveFixed([primary, secondary], "DISPLAY2"));
        Assert.AreSame(secondary, DisplayTargetPolicy.ResolveFixed([secondary], "missing"));
        Assert.IsNull(DisplayTargetPolicy.ResolveFixed([], "missing"));
    }

    [TestMethod]
    public void ExplicitTaskbarTargetsSupportOneOrManyWithPrimaryFirst()
    {
        var primary = Monitor("DISPLAY1", true, new Rect(0, 0, 1920, 1040), 96);
        var left = Monitor("DISPLAY3", false, new Rect(-1920, 0, 1920, 1040), 96);
        var right = Monitor("DISPLAY2", false, new Rect(1920, 0, 2560, 1400), 144);

        CollectionAssert.AreEqual(
            new[] { "DISPLAY1", "DISPLAY2", "DISPLAY3" },
            TaskbarTargetPolicy.ResolveDeviceIds(
                [right, left, primary],
                ["DISPLAY3", "DISPLAY1", "DISPLAY2"]).ToArray());
        CollectionAssert.AreEqual(
            new[] { "DISPLAY2" },
            TaskbarTargetPolicy.ResolveDeviceIds([primary, right], ["DISPLAY2"]).ToArray());
        CollectionAssert.AreEqual(
            new[] { "DISPLAY1" },
            TaskbarTargetPolicy.ResolveDeviceIds([primary, right], ["DISCONNECTED"]).ToArray());
        CollectionAssert.AreEqual(
            new[] { "DISPLAY1", "DISPLAY2" },
            TaskbarTargetPolicy.ResolveDeviceIds(
                [right, primary],
                null,
                TaskbarTargetPolicy.LegacyAllTaskbarsDeviceId).ToArray());
    }

    [TestMethod]
    public void MultipleTaskbarsPublishTheSharedLengthIntersection()
    {
        var constraints = new TaskbarLengthConstraintsService();
        var first = new object();
        var second = new object();

        constraints.Update(first, 240, 900);
        constraints.Update(second, 320, 700);
        Assert.AreEqual(320, constraints.MinimumLengthDip);
        Assert.AreEqual(700, constraints.MaximumLengthDip);

        constraints.Remove(second);
        Assert.AreEqual(240, constraints.MinimumLengthDip);
        Assert.AreEqual(900, constraints.MaximumLengthDip);
    }

    [TestMethod]
    public void NotificationTargetUsesForegroundThenFixedAndPrimaryFallbacks()
    {
        var primary = Monitor("DISPLAY1", true, new Rect(0, 0, 1920, 1040), 96);
        var fixedTarget = Monitor("DISPLAY2", false, new Rect(1920, 0, 2560, 1400), 120);
        var foreground = Monitor("DISPLAY3", false, new Rect(-1920, 0, 1920, 1040), 144);
        var monitors = new[] { primary, fixedTarget, foreground };

        Assert.AreSame(foreground, DisplayTargetPolicy.ResolveNotification(
            monitors, NotificationTargetMode.ForegroundWindow, "DISPLAY2", "DISPLAY3"));
        Assert.AreSame(fixedTarget, DisplayTargetPolicy.ResolveNotification(
            monitors, NotificationTargetMode.ForegroundWindow, "DISPLAY2", null));
        Assert.AreSame(primary, DisplayTargetPolicy.ResolveNotification(
            monitors, NotificationTargetMode.ForegroundWindow, "missing", "missing"));
        Assert.AreSame(fixedTarget, DisplayTargetPolicy.ResolveNotification(
            monitors, NotificationTargetMode.Fixed, "DISPLAY2", "DISPLAY3"));
    }

    [TestMethod]
    public void SixPositionsUseNegativePhysicalWorkAreaAndClampOversizedWindows()
    {
        var area = new Rect(-1920, 0, 1920, 1040);
        var size = new Size(360, 120);

        Assert.AreEqual(new Point(-1904, 16), NotificationPlacementCalculator.Calculate(area, size, TrackChangeNotificationPosition.TopLeft, 16));
        Assert.AreEqual(new Point(-1140, 16), NotificationPlacementCalculator.Calculate(area, size, TrackChangeNotificationPosition.TopCenter, 16));
        Assert.AreEqual(new Point(-376, 16), NotificationPlacementCalculator.Calculate(area, size, TrackChangeNotificationPosition.TopRight, 16));
        Assert.AreEqual(new Point(-1904, 904), NotificationPlacementCalculator.Calculate(area, size, TrackChangeNotificationPosition.BottomLeft, 16));
        Assert.AreEqual(new Point(-1140, 904), NotificationPlacementCalculator.Calculate(area, size, TrackChangeNotificationPosition.BottomCenter, 16));
        Assert.AreEqual(new Point(-376, 904), NotificationPlacementCalculator.Calculate(area, size, TrackChangeNotificationPosition.BottomRight, 16));

        Assert.AreEqual(
            new Point(-1904, 16),
            NotificationPlacementCalculator.Calculate(area, new Size(4000, 2000), TrackChangeNotificationPosition.BottomRight, 16));
    }

    [TestMethod]
    public void DipSizeConvertsAtCommonEffectiveDpiValues()
    {
        Assert.AreEqual(new Size(360, 120), NotificationPlacementCalculator.ToPhysicalSize(new Size(360, 120), 96, 96));
        Assert.AreEqual(new Size(450, 150), NotificationPlacementCalculator.ToPhysicalSize(new Size(360, 120), 120, 120));
        Assert.AreEqual(new Size(540, 180), NotificationPlacementCalculator.ToPhysicalSize(new Size(360, 120), 144, 144));
        Assert.AreEqual(new Size(360, 120), NotificationPlacementCalculator.ToPhysicalSize(new Size(360, 120), 0, 0));
    }

    [TestMethod]
    public void TaskbarFlyoutsUseDesktopPixelsAcrossScaledAndNegativeOrigins()
    {
        // Right of a 1920px primary: a 600×240 DIP panel at 150% occupies 900×360 physical pixels.
        var right = new Rect(1920, 64, 2560, 1376);
        var taskbar = new Rect(2830, 1440, 300, 72);
        Assert.AreEqual(new Point(2530, 1068),
            TaskbarPopupPlacement.CalculateOrigin(right, taskbar, new Size(900, 360), 12));

        var upperLeft = new Rect(-1280, -960, 1280, 912);
        var topTray = new Rect(-80, -992, 36, 32);
        Assert.AreEqual(new Point(-420, -950),
            TaskbarPopupPlacement.CalculateOrigin(upperLeft, topTray, new Size(376, 300), 10, alignRight: true));
    }

    [TestMethod]
    public void TaskbarFlyoutWithOversizedFirstMeasurementHasAValidOrigin()
    {
        var work = new Rect(-800, 40, 800, 480);
        var anchor = new Rect(-120, 520, 70, 40);
        Assert.AreEqual(work.TopLeft,
            TaskbarPopupPlacement.CalculateOrigin(work, anchor, new Size(912, 536), 8, alignRight: true));
    }

    [TestMethod]
    public void SideTaskbarPopupsOpenInwardWithMatchingTransformOrigin()
    {
        var popup = new Size(420, 320);

        // 左侧竖向停靠任务栏：面板应向右打开，且缩放原点在左侧中点 (0, 0.5)。
        var leftWork = new Rect(62, 0, 1858, 1080);
        var leftAnchor = new Rect(4, 380, 54, 160);
        var leftOrigin = TaskbarPopupPlacement.CalculateOrigin(leftWork, leftAnchor, popup, 8, alignRight: false, TaskbarEdge.Left);
        Assert.AreEqual(new Point(70, 300), leftOrigin);
        Assert.AreEqual(new Point(0, 0.5),
            TaskbarPopupPlacement.ResolveTransformOrigin(leftWork, leftAnchor, leftOrigin, alignRight: false, TaskbarEdge.Left));
        // 未显式传边时，按工作区边界也能自动识别左侧任务栏。
        Assert.AreEqual(leftOrigin, TaskbarPopupPlacement.CalculateOrigin(leftWork, leftAnchor, popup, 8));

        // 右侧竖向停靠任务栏（负坐标副屏）：面板应向左打开，且缩放原点在右侧中点 (1, 0.5)。
        var rightWork = new Rect(-1920, 0, 1858, 1080);
        var rightAnchor = new Rect(-58, 920, 54, 140);
        var rightOrigin = TaskbarPopupPlacement.CalculateOrigin(rightWork, rightAnchor, popup, 8, alignRight: false, TaskbarEdge.Right);
        Assert.AreEqual(new Point(-62 - 420 - 8, 1080 - 320), rightOrigin);
        Assert.AreEqual(new Point(1, 0.5),
            TaskbarPopupPlacement.ResolveTransformOrigin(rightWork, rightAnchor, rightOrigin, alignRight: false, TaskbarEdge.Right));
        Assert.AreEqual(rightOrigin, TaskbarPopupPlacement.CalculateOrigin(rightWork, rightAnchor, popup, 8));

        // 自动隐藏右侧竖向任务栏（workArea 覆盖全屏，anchor 贴右缘且高 > 宽）。
        var autoHideWork = new Rect(0, 0, 1920, 1080);
        var autoHideRightAnchor = new Rect(1862, 400, 54, 160);
        var autoHideOrigin = TaskbarPopupPlacement.CalculateOrigin(autoHideWork, autoHideRightAnchor, popup, 8);
        Assert.AreEqual(new Point(1862 - 420 - 8, 320), autoHideOrigin);

        // 4 边缘显式缩放原点契约：Bottom(0.5,1), Top(0.5,0), Left(0,0.5), Right(1,0.5)。
        Assert.AreEqual(new Point(0.5, 1), TaskbarPopupPlacement.ResolveTransformOrigin(TaskbarEdge.Bottom));
        Assert.AreEqual(new Point(0.5, 0), TaskbarPopupPlacement.ResolveTransformOrigin(TaskbarEdge.Top));
        Assert.AreEqual(new Point(0, 0.5), TaskbarPopupPlacement.ResolveTransformOrigin(TaskbarEdge.Left));
        Assert.AreEqual(new Point(1, 0.5), TaskbarPopupPlacement.ResolveTransformOrigin(TaskbarEdge.Right));
    }

    [TestMethod]
    public void FullscreenCoverageAllowsSmallFrameToleranceOnly()
    {
        var monitor = new Rect(-1920, 0, 1920, 1080);
        Assert.IsTrue(ForegroundFullscreenPolicy.IsFullscreen(new Rect(-1921, -1, 1922, 1082), monitor));
        Assert.IsTrue(ForegroundFullscreenPolicy.IsFullscreen(new Rect(-1919, 1, 1918, 1078), monitor));
        Assert.IsFalse(ForegroundFullscreenPolicy.IsFullscreen(new Rect(-1900, 20, 1880, 1040), monitor));
        Assert.IsFalse(ForegroundFullscreenPolicy.IsFullscreen(Rect.Empty, monitor));
    }

    private static DisplayMonitorInfo Monitor(string id, bool primary, Rect workArea, uint dpi) =>
        new(id, id, primary, workArea, workArea, dpi, dpi);
}
