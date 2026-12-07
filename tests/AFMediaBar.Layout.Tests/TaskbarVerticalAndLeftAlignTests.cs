using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Windows;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 竖向侧边任务栏与靠左任务栏适配测试：覆盖停靠边缘检测、窄任务栏缩放与字号可读性保底。
/// Vertical side-taskbar and left-aligned taskbar adaptation tests: edge detection, narrow thickness scaling, and legible font floors.
/// </summary>
[TestClass]
public sealed class TaskbarVerticalAndLeftAlignTests
{
    [TestMethod]
    public void TaskbarDockServiceResolveEdgeDetectsAllFourEdgesAndAutoHide()
    {
        var primary = new Rect(0, 0, 1920, 1080);
        Assert.AreEqual(TaskbarEdge.Bottom, TaskbarDockService.ResolveEdge(RectOf(0, 1032, 1920, 1080), primary));
        Assert.AreEqual(TaskbarEdge.Top, TaskbarDockService.ResolveEdge(RectOf(0, 0, 1920, 48), primary));
        Assert.AreEqual(TaskbarEdge.Left, TaskbarDockService.ResolveEdge(RectOf(0, 0, 62, 1080), primary));
        Assert.AreEqual(TaskbarEdge.Right, TaskbarDockService.ResolveEdge(RectOf(1858, 0, 1920, 1080), primary));

        // 负坐标多显示器上的左右侧边任务栏。
        // Left and right side taskbars on a negative-coordinate secondary monitor.
        var secondaryLeft = new Rect(-1920, 0, 1920, 1080);
        Assert.AreEqual(TaskbarEdge.Left, TaskbarDockService.ResolveEdge(RectOf(-1920, 0, -1872, 1080), secondaryLeft));
        Assert.AreEqual(TaskbarEdge.Right, TaskbarDockService.ResolveEdge(RectOf(-48, 0, 0, 1080), secondaryLeft));

        // 自动隐藏缩进边缘（包含部分移出屏幕边界的情况）。
        // Auto-hide strips tucked at or partially past monitor edges.
        Assert.AreEqual(TaskbarEdge.Left, TaskbarDockService.ResolveEdge(RectOf(-58, 0, 2, 1080), primary));
        Assert.AreEqual(TaskbarEdge.Right, TaskbarDockService.ResolveEdge(RectOf(1918, 0, 1978, 1080), primary));
        Assert.AreEqual(TaskbarEdge.Top, TaskbarDockService.ResolveEdge(RectOf(0, -46, 1920, 2), primary));
        Assert.AreEqual(TaskbarEdge.Bottom, TaskbarDockService.ResolveEdge(RectOf(0, 1078, 1920, 1126), primary));

        // 缺少显示器边界时回退到 AppBar 边缘。
        // Falls back to the AppBar edge when monitor bounds are unavailable.
        Assert.AreEqual(TaskbarEdge.Right, TaskbarDockService.ResolveEdge(RectOf(0, 0, 48, 1080), Rect.Empty, TaskbarEdge.Right));
        Assert.AreEqual(TaskbarEdge.Top, TaskbarDockService.ResolveEdge(default, primary, TaskbarEdge.Top));
    }

    [TestMethod]
    public void TaskbarVerticalLayoutThicknessScaleFitsNarrowSideTaskbarsWithMargins()
    {
        // Windhawk / StartAllBack 48 DIP 窄竖向任务栏：留出 6 DIP 留白 -> 42 DIP 宽（52.5%）。
        var windhawkScale = TaskbarVerticalLayout.ResolveThicknessScalePercent(48, 100);
        Assert.AreEqual(52.5, windhawkScale, 0.01);
        Assert.AreEqual(42, TaskbarVerticalLayout.WidthDip * windhawkScale / 100, 0.01);

        // Windows 10 默认 62 DIP 竖向任务栏：留出 8 DIP 留白 -> 54 DIP 宽（67.5%）。
        var win10Scale = TaskbarVerticalLayout.ResolveThicknessScalePercent(62, 100);
        Assert.AreEqual(67.5, win10Scale, 0.01);
        Assert.AreEqual(54, TaskbarVerticalLayout.WidthDip * win10Scale / 100, 0.01);

        // 80 DIP 宽竖向任务栏：留出 8 DIP 留白 -> 72 DIP 宽（90%）。
        Assert.AreEqual(90.0, TaskbarVerticalLayout.ResolveThicknessScalePercent(80, 100), 0.01);

        // 100 DIP 宽竖向任务栏：不超过用户请求的 100%。
        Assert.AreEqual(100.0, TaskbarVerticalLayout.ResolveThicknessScalePercent(100, 100), 0.01);

        // 超窄 40 DIP 任务栏：下限守在 45%（36 DIP）。
        Assert.AreEqual(45.0, TaskbarVerticalLayout.ResolveThicknessScalePercent(40, 100), 0.01);
    }

    [TestMethod]
    public void ScaledLayoutFactoryAllowsNarrowVerticalWidthWhileKeepingLegibleFonts()
    {
        var vertical = LayoutPresets.GetLayout(WindowMode.Taskbar, LayoutOrientation.Vertical);
        var scaled = ScaledLayoutFactory.Create(vertical, lengthScale: 1.0, thicknessScale: 0.525, mediaFontScale: 1.0);

        Assert.AreEqual(42.0, scaled.Canvas.Width, 0.01);
        var songInfo = scaled.Components.Single(component => component.Id == "song-info");
        Assert.IsTrue((double)songInfo.Properties["titleFontSize"] >= 10.0);
        Assert.IsTrue((double)songInfo.Properties["artistFontSize"] >= 10.0);
        Assert.IsTrue((double)songInfo.Properties["lyricsFontSize"] >= 10.0);

        // 横向布局维持原有 0.70 横轴下限不变。
        var horizontal = LayoutPresets.GetLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal);
        var scaledHorizontal = ScaledLayoutFactory.Create(horizontal, lengthScale: 1.0, thicknessScale: 0.5);
        Assert.AreEqual(TaskbarHorizontalLayout.HeightDip * 0.7, scaledHorizontal.Canvas.Height, 0.01);
    }

    [TestMethod]
    public void LayoutSizeCalculatorSupportsNarrowVerticalThicknessScale()
    {
        var vertical = LayoutPresets.GetLayout(WindowMode.Taskbar, LayoutOrientation.Vertical);
        var request = LayoutSizeCalculator.Calculate(vertical, spacingScale: 1.0, thicknessScale: 0.525, measuredTextWidthDip: 64, maximumPrimaryLengthDip: 240, contentFingerprint: "narrow-v");

        Assert.AreEqual(42.0, request.Width, 0.01);
        Assert.IsTrue(request.Height > 42.0 && request.Height <= 240.0);
    }

    [TestMethod]
    public void TaskbarVerticalLayoutFits48PxAt150PercentDpiAs32DipPureCover()
    {
        // 48 physical px @ 150% DPI = 32 DIP -> 28 DIP capsule (35% scale) with 2 DIP breathing margin on each side.
        const double fortyEightPxAt150DpiDip = 48.0 / 1.5;
        var scalePercent = TaskbarVerticalLayout.ResolveThicknessScalePercent(fortyEightPxAt150DpiDip, 100);
        Assert.AreEqual(35.0, scalePercent, 0.01);

        var vertical = LayoutPresets.GetLayout(WindowMode.Taskbar, LayoutOrientation.Vertical);
        var scaled = ScaledLayoutFactory.Create(vertical, lengthScale: 1.0, thicknessScale: scalePercent / 100.0);
        Assert.AreEqual(28.0, scaled.Canvas.Width, 0.01);
        Assert.IsTrue(scaled.Canvas.Width <= fortyEightPxAt150DpiDip - 4.0);

        var request = LayoutSizeCalculator.Calculate(vertical, 1.0, scalePercent / 100.0, 0, 240, "32dip");
        Assert.AreEqual(28.0, request.Width, 0.01);

        // 48px@150% (28 DIP), 48px@100% (42 DIP), 62px@100% (54 DIP) all use pure-cover compact totem; 80+ DIP sidebars show vertical text.
        Assert.IsTrue(TaskbarVerticalLayout.UsesCompactPureCover(28.0));
        Assert.IsTrue(TaskbarVerticalLayout.UsesCompactPureCover(42.0));
        Assert.IsTrue(TaskbarVerticalLayout.UsesCompactPureCover(54.0));
        Assert.IsFalse(TaskbarVerticalLayout.UsesCompactPureCover(72.0));
        Assert.IsFalse(TaskbarVerticalLayout.UsesCompactPureCover(80.0));
    }

    [TestMethod]
    public void TaskbarAutoPositionPolicyResolvesCenteredLeftAlignedThirdPartyAndVerticalEdges()
    {
        // OS alignment registry parsing (Win10 always left; Win11 reads TaskbarAl).
        Assert.IsFalse(TaskbarAutoPositionPolicy.ResolveSystemTaskbarCentered(19045, 1));
        Assert.IsFalse(TaskbarAutoPositionPolicy.ResolveSystemTaskbarCentered(22631, 0));
        Assert.IsTrue(TaskbarAutoPositionPolicy.ResolveSystemTaskbarCentered(22631, 1));
        Assert.IsTrue(TaskbarAutoPositionPolicy.ResolveSystemTaskbarCentered(26100, null));

        // Win11 centered taskbar with straddling free slots -> Start (left blank area).
        IReadOnlyList<TaskbarPrimaryRange> centeredRanges = [new(20, 620), new(1300, 1680)];
        Assert.AreEqual(TaskbarBarPosition.Start,
            TaskbarAutoPositionPolicy.Resolve(TaskbarBarPosition.Auto, TaskbarEdge.Bottom, isTaskbarCentered: true, centeredRanges, 260));

        // Crowded Win11 centered taskbar where many pinned icons + tray shrink the right gap below the capsule width:
        // only the left-edge range fits -> MUST stay Start (far-left edge), never flip to End and glue onto the Start button.
        IReadOnlyList<TaskbarPrimaryRange> crowdedCenteredRanges = [new(11, 714), new(2570, 2670)];
        Assert.AreEqual(TaskbarBarPosition.Start,
            TaskbarAutoPositionPolicy.Resolve(TaskbarBarPosition.Auto, TaskbarEdge.Bottom, isTaskbarCentered: true, crowdedCenteredRanges, 632));

        // Crowded Win11 centered taskbar with Widgets occupying the far left ([0..280]) and a narrow non-fitting right gap:
        // candidate sits left of the centered icon cluster -> stays Start beside Widgets rather than gluing to Start button.
        IReadOnlyList<TaskbarPrimaryRange> crowdedCenteredWithWidgets = [new(291, 960), new(2570, 2670)];
        Assert.AreEqual(TaskbarBarPosition.Start,
            TaskbarAutoPositionPolicy.Resolve(TaskbarBarPosition.Auto, TaskbarEdge.Bottom, isTaskbarCentered: true, crowdedCenteredWithWidgets, 632));

        // Crowded Win11 centered taskbar with Widgets occupying the far left ([0..280]) and ZERO right gap left:
        // candidate ends entirely in the left half of the 3840px taskbar -> stays Start beside Widgets.
        Assert.AreEqual(TaskbarBarPosition.Start,
            TaskbarAutoPositionPolicy.Resolve(TaskbarBarPosition.Auto, TaskbarEdge.Bottom, isTaskbarCentered: true, [new(291, 960)], 632, primaryLength: 3840));

        // Centered Win11 taskbar where left gap is too narrow and ONLY the right gap beside the tray fits -> End (hugs tray cleanly).
        Assert.AreEqual(TaskbarBarPosition.End,
            TaskbarAutoPositionPolicy.Resolve(TaskbarBarPosition.Auto, TaskbarEdge.Bottom, isTaskbarCentered: true, [new(220, 480), new(1220, 1680)], 400, primaryLength: 1920));

        // Crowded Win11 centered taskbar where even the left range is shorter than desired width (longest falls back to left range) -> stays Start.
        Assert.AreEqual(TaskbarBarPosition.Start,
            TaskbarAutoPositionPolicy.Resolve(TaskbarBarPosition.Auto, TaskbarEdge.Bottom, isTaskbarCentered: true, [new(11, 500), new(2570, 2670)], 632, primaryLength: 3840));

        // Win11 centered empty secondary taskbar (single full-width range starting near 0) -> Start.
        Assert.AreEqual(TaskbarBarPosition.Start,
            TaskbarAutoPositionPolicy.Resolve(TaskbarBarPosition.Auto, TaskbarEdge.Bottom, isTaskbarCentered: true, [new(20, 1900)], 260));

        // Win11 left-aligned / Win10 -> End (stable next to system tray).
        Assert.AreEqual(TaskbarBarPosition.End,
            TaskbarAutoPositionPolicy.Resolve(TaskbarBarPosition.Auto, TaskbarEdge.Bottom, isTaskbarCentered: false, [new(540, 1660)], 260));

        // ExplorerPatcher / StartAllBack on Win11 (TaskbarAl=1 in registry, but single free slot starts past left icons) -> End.
        Assert.AreEqual(TaskbarBarPosition.End,
            TaskbarAutoPositionPolicy.Resolve(TaskbarBarPosition.Auto, TaskbarEdge.Bottom, isTaskbarCentered: true, [new(540, 1660)], 260));

        // Left / Right vertical sidebars always anchor to End (above bottom system tray).
        Assert.AreEqual(TaskbarBarPosition.End,
            TaskbarAutoPositionPolicy.Resolve(TaskbarBarPosition.Auto, TaskbarEdge.Left, isTaskbarCentered: true, [new(480, 900)], 54));
        Assert.AreEqual(TaskbarBarPosition.End,
            TaskbarAutoPositionPolicy.Resolve(TaskbarBarPosition.Auto, TaskbarEdge.Right, isTaskbarCentered: false, [new(480, 900)], 54));

        // Explicit user position choices are always respected verbatim.
        Assert.AreEqual(TaskbarBarPosition.Start,
            TaskbarAutoPositionPolicy.Resolve(TaskbarBarPosition.Start, TaskbarEdge.Left, isTaskbarCentered: false, [new(480, 900)], 54));
        Assert.AreEqual(TaskbarBarPosition.Center,
            TaskbarAutoPositionPolicy.Resolve(TaskbarBarPosition.Center, TaskbarEdge.Bottom, isTaskbarCentered: true, centeredRanges, 260));
        Assert.AreEqual(TaskbarBarPosition.End,
            TaskbarAutoPositionPolicy.Resolve(TaskbarBarPosition.End, TaskbarEdge.Bottom, isTaskbarCentered: true, centeredRanges, 260));
    }

    [TestMethod]
    public void TaskbarHostMessagePolicyDetectsLiveTaskbarSettingChanges()
    {
        Assert.IsTrue(TaskbarHostMessagePolicy.IsTaskbarSettingChange(TaskbarHostMessagePolicy.WmSettingChange, 0, "TraySettings"));
        Assert.IsTrue(TaskbarHostMessagePolicy.IsTaskbarSettingChange(TaskbarHostMessagePolicy.WmSettingChange, TaskbarHostMessagePolicy.SpiSetWorkArea, null));
        Assert.IsFalse(TaskbarHostMessagePolicy.IsTaskbarSettingChange(TaskbarHostMessagePolicy.WmSettingChange, 0, "ImmersiveColorSet"));
        Assert.IsFalse(TaskbarHostMessagePolicy.IsTaskbarSettingChange(0x000F, TaskbarHostMessagePolicy.SpiSetWorkArea, "TraySettings"));
    }

    private static NativeMethods.RECT RectOf(int left, int top, int right, int bottom) =>
        new() { Left = left, Top = top, Right = right, Bottom = bottom };
}
