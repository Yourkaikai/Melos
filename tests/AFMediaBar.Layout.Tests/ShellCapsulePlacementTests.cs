using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 系统菜单期间胶囊的跨屏边界、避让与缩放回归。
/// Verifies screen boundaries, menu clearance and scaling for the temporary capsule.
/// </summary>
[TestClass]
public sealed class ShellCapsulePlacementTests
{
    private static readonly TrayIconBounds Monitor = new(0, 0, 1000, 800);
    private static readonly TrayIconBounds Tray = new(0, 750, 1000, 800);
    private static readonly TrayIconBounds Painted = new(400, 755, 600, 795);

    private static TrayIconBounds? Bottom(params TrayIconBounds[] menus) =>
        ShellCapsulePlacement.Find(Monitor, new(0, 0, 1000, 750), Tray, Painted, TaskbarEdge.Bottom, 8, menus);

    [TestMethod]
    public void Bug1451_ProjectsThePaintedCapsuleAndOnlyAvoidsMenusThatReachTheLane()
    {
        var original = new TrayIconBounds(400, 702, 600, 742);
        Assert.AreEqual(original, Bottom());
        Assert.AreEqual(original, Bottom(new(400, 0, 550, 694), new(400, 750, 550, 800)));
        Assert.AreEqual(new TrayIconBounds(558, 702, 758, 742), Bottom(new TrayIconBounds(400, 0, 550, 695)));
        Assert.AreEqual(new TrayIconBounds(558, 702, 758, 742), Bottom(new TrayIconBounds(400, 749, 550, 800)));
    }

    [TestMethod]
    public void Bug1451_UsesTheNearestWholeSlotAcrossUnorderedAndNestedMenus()
    {
        var start = new TrayIconBounds(250, 0, 450, 720);
        var search = new TrayIconBounds(400, 100, 680, 750);
        var quickSettings = new TrayIconBounds(700, 200, 1000, 750);
        var expected = new TrayIconBounds(42, 702, 242, 742);
        Assert.AreEqual(expected, Bottom(quickSettings, start, search, new(430, 300, 480, 720)));
        Assert.AreEqual(expected, Bottom(search, start, quickSettings));
        // Equidistant positions must not alternate between samples.
        Assert.AreEqual(new TrayIconBounds(192, 702, 392, 742), Bottom(new TrayIconBounds(400, 0, 600, 750)));
    }

    [TestMethod]
    public void Bug1451_AFurtherFullSizeSlotBeatsShrinkingNearTheOriginal()
    {
        var result = ShellCapsulePlacement.Find(Monitor, Monitor, Tray, new(10, 755, 210, 795),
            TaskbarEdge.Bottom, 8, [new(200, 300, 780, 750)]);
        Assert.AreEqual(new TrayIconBounds(788, 702, 988, 742), result);
    }

    [TestMethod]
    public void Bug1451_RevealedAutoHideTrayAtTheTopHasNoWorkAreaInset()
    {
        var screen = new TrayIconBounds(-1600, -1000, 0, 0);
        var result = ShellCapsulePlacement.Find(screen, screen, new(-1600, -1000, 0, -930),
            new(-1500, -990, -1300, -940), TaskbarEdge.Top, 14, [new(-1500, -866 + 14, 0, 0)]);
        Assert.AreEqual(new TrayIconBounds(-1500, -916, -1300, -866), result);
    }

    [TestMethod]
    public void Bug1451_VerticalTraysMoveAlongYWithoutRotatingTheVisual()
    {
        var left = ShellCapsulePlacement.Find(new(-1280, -200, 0, 824), new(-1220, -200, 0, 824),
            new(-1280, -200, -1220, 824), new(-1270, 300, -1230, 500), TaskbarEdge.Left, 10,
            [new(-1215, 100, -400, 450)]);
        Assert.AreEqual(new TrayIconBounds(-1210, 460, -1170, 660), left);
        var right = ShellCapsulePlacement.Find(Monitor, Monitor, new(940, 0, 1000, 800),
            new(950, 100, 990, 300), TaskbarEdge.Right, 10, [new(0, 0, 930, 500)]);
        Assert.AreEqual(new TrayIconBounds(890, 510, 930, 710), right);
    }

    [TestMethod]
    public void Bug1451_ClipsToBothWorkAreaAndMonitorAndDoesNotReserveTheAdjacentScreen()
    {
        var work = new TrayIconBounds(120, 0, 1050, 723);
        var left = ShellCapsulePlacement.Find(Monitor, work, Tray, new(10, 755, 210, 795),
            TaskbarEdge.Bottom, 8, []);
        Assert.AreEqual(new TrayIconBounds(120, 683, 320, 723), left);
        var right = ShellCapsulePlacement.Find(Monitor, work, Tray, new(800, 755, 1000, 795),
            TaskbarEdge.Bottom, 8, [new(1000, 0, 2000, 800)]);
        Assert.AreEqual(new TrayIconBounds(800, 683, 1000, 723), right);
        var straddling = ShellCapsulePlacement.Find(Monitor, work, Tray, new(800, 755, 1000, 795),
            TaskbarEdge.Bottom, 8, [new(999, 0, 2000, 800)]);
        Assert.AreEqual(new TrayIconBounds(791, 683, 991, 723), straddling);
    }

    [TestMethod]
    public void Bug1451_SelectsLargestUniformFitDownToExactlyEightyPercent()
    {
        Assert.AreEqual(new TrayIconBounds(820, 706, 1000, 742), Bottom(new TrayIconBounds(168, 0, 812, 750)));
        Assert.AreEqual(new TrayIconBounds(0, 710, 160, 742), Bottom(new TrayIconBounds(168, 0, 1000, 750)));
        Assert.IsNull(Bottom(new TrayIconBounds(167, 0, 1000, 750)));
        Assert.IsNull(Bottom(Monitor));
    }

    [TestMethod]
    public void Bug1451_AThinOverlapCanBeClearedByReducingDepthAtTheSameCenter()
    {
        // The near edge at y=698 leaves 36 px, better than squeezing into the 160 px slot at left.
        Assert.AreEqual(new TrayIconBounds(410, 706, 590, 742), Bottom(new TrayIconBounds(168, 0, 1000, 698)));
        Assert.AreEqual(new TrayIconBounds(420, 710, 580, 742), Bottom(new TrayIconBounds(0, 0, 1000, 702)));
        Assert.IsNull(Bottom(new TrayIconBounds(0, 0, 1000, 703)));
        Assert.IsNull(ShellCapsulePlacement.Find(Monitor, new(0, 711, 1000, 750), Tray, Painted,
            TaskbarEdge.Bottom, 8, []));
    }

    [TestMethod]
    public void Bug1451_FractionalScaledEdgesRoundOutWithoutCrossingTheMargin()
    {
        var odd = new TrayIconBounds(400, 755, 601, 794);
        Assert.AreEqual(new TrayIconBounds(0, 710, 161, 742), ShellCapsulePlacement.Find(
            Monitor, Monitor, Tray, odd, TaskbarEdge.Bottom, 8, [new(169, 0, 1000, 750)]));
        Assert.IsNull(ShellCapsulePlacement.Find(Monitor, Monitor, Tray, odd,
            TaskbarEdge.Bottom, 8, [new(168, 0, 1000, 750)]));
    }

    [TestMethod]
    public void Bug1451_HiddenTriggerStripsAndStaleCoordinatesMustNotCreateAnOverlay()
    {
        Assert.IsNull(ShellCapsulePlacement.Find(Monitor, Monitor, new(0, 796, 1000, 846),
            new(400, 797, 600, 837), TaskbarEdge.Bottom, 8, []));
        Assert.IsNull(ShellCapsulePlacement.Find(Monitor, Monitor, new(-47, 0, 1, 800),
            new(-40, 300, 1, 500), TaskbarEdge.Left, 8, []));
        Assert.IsNull(ShellCapsulePlacement.Find(Monitor, Monitor, Tray, new(-300, 755, -100, 795),
            TaskbarEdge.Bottom, 8, []));
        Assert.IsNull(ShellCapsulePlacement.Find(Monitor, new(1000, 0, 2000, 800), Tray, Painted,
            TaskbarEdge.Bottom, 8, []));
        Assert.IsNull(ShellCapsulePlacement.Find(Monitor, Monitor, Tray, default, TaskbarEdge.Bottom, 8, []));
        Assert.IsNull(ShellCapsulePlacement.Find(Monitor, Monitor, Tray, Painted, TaskbarEdge.Bottom, int.MaxValue, []));
    }
}
