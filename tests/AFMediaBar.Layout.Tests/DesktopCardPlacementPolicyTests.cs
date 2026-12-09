using AFMediaBar.Classes.Services.Layout;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class DesktopCardPlacementPolicyTests
{
    private static readonly DesktopCardWorkArea Primary = new(new Rectangle(0, 0, 1920, 1040));
    private static readonly DesktopCardWorkArea OffsetLeft = new(new Rectangle(-1600, 450, 1600, 860));
    private static readonly DesktopCardWorkArea HighDpiRight = new(new Rectangle(1920, 0, 2560, 1400), 168, 168);

    [TestMethod]
    public void WindowInsideVirtualDesktopButBetweenDisplaysRecoversToNearestWorkArea()
    {
        var window = new Rectangle(-550, 80, 370, 250);
        var oldVirtualScreen = new Rectangle(-1600, 0, 3520, 1350);

        Assert.IsTrue(oldVirtualScreen.Contains(window));
        Assert.AreEqual(Rectangle.Empty, Rectangle.Intersect(window, Primary.Bounds));
        Assert.AreEqual(Rectangle.Empty, Rectangle.Intersect(window, OffsetLeft.Bounds));
        Assert.AreEqual<Point?>(new Point(-396, 1038),
            DesktopCardPlacementPolicy.FindRecoveryPosition(window, 370, 250, [Primary, OffsetLeft]));
    }

    [TestMethod]
    public void UnpluggedLeftDisplayFallsBackToRemainingWorkArea()
    {
        var window = new Rectangle(-1100, 600, 370, 250);
        Assert.IsNull(DesktopCardPlacementPolicy.FindRecoveryPosition(window, 370, 250, [Primary, OffsetLeft]));
        Assert.AreEqual<Point?>(new Point(1524, 768),
            DesktopCardPlacementPolicy.FindRecoveryPosition(window, 370, 250, [Primary]));
    }

    [TestMethod]
    public void FullyVisibleMixedDpiWindowIsNotMoved()
    {
        var highDpiWindow = new Rectangle(2300, 120, 560, 420);
        Assert.IsNull(DesktopCardPlacementPolicy.FindRecoveryPosition(
            highDpiWindow, 320, 240, [Primary, HighDpiRight]));
    }

    [TestMethod]
    public void PartialReachabilityUsesEachMonitorsDpiAndPreservesEnoughVisibleArea()
    {
        var primary60PxVisible = new Rectangle(-500, 100, 560, 420);
        var highDpi60PxVisible = new Rectangle(4420, 100, 560, 420);
        var highDpi70PxVisible = new Rectangle(4410, 100, 560, 420);

        Assert.IsNull(DesktopCardPlacementPolicy.FindRecoveryPosition(
            primary60PxVisible, 320, 240, [Primary, HighDpiRight]));
        Assert.AreEqual<Point?>(new Point(3874, 942),
            DesktopCardPlacementPolicy.FindRecoveryPosition(highDpi60PxVisible, 320, 240, [Primary, HighDpiRight]));
        Assert.IsNull(DesktopCardPlacementPolicy.FindRecoveryPosition(
            highDpi70PxVisible, 320, 240, [Primary, HighDpiRight]));
    }

    [TestMethod]
    public void RecoveredPositionIsReachableAndIsNotMovedAgain()
    {
        var recovered = new Rectangle(3874, 942, 560, 420);
        Assert.IsTrue(HighDpiRight.Bounds.Contains(recovered));
        Assert.IsNull(DesktopCardPlacementPolicy.FindRecoveryPosition(
            recovered, 320, 240, [Primary, HighDpiRight]));
    }

    [TestMethod]
    public void TaskbarOnlyOverlapDoesNotCountAsReachableWorkArea()
    {
        var window = new Rectangle(500, 1040, 370, 250);
        Assert.AreEqual<Point?>(new Point(1524, 768),
            DesktopCardPlacementPolicy.FindRecoveryPosition(window, 370, 250, [Primary]));
    }

    [TestMethod]
    public void OversizedCardKeepsItsUpperLeftCornerOnTinyWorkArea()
    {
        var tiny = new DesktopCardWorkArea(new Rectangle(-100, -50, 100, 80));
        Assert.AreEqual<Point?>(new Point(-100, -50),
            DesktopCardPlacementPolicy.FindRecoveryPosition(new Rectangle(120, 120, 370, 250), 370, 250, [tiny]));
    }

    [TestMethod]
    public void RecoveredCardsFitAndStayReachableAcrossSeededMixedDpiLayouts()
    {
        var random = new Random(20341);
        uint[] dpi = [96, 120, 144, 168, 192];
        for (int i = 0; i < 500; i++)
        {
            int leftDpi = random.Next(dpi.Length);
            int rightDpi = random.Next(dpi.Length);
            int leftWidth = random.Next(1280, 1921);
            var left = new DesktopCardWorkArea(
                new Rectangle(-leftWidth, random.Next(-700, 721), leftWidth, 800), dpi[leftDpi], dpi[leftDpi]);
            var right = new DesktopCardWorkArea(
                new Rectangle(0, random.Next(-700, 721), 1920, 1040), dpi[rightDpi], dpi[rightDpi]);
            var missing = new Rectangle(random.Next(-5000, -3200), random.Next(-1500, 2400), 640, 480);

            var point = DesktopCardPlacementPolicy.FindRecoveryPosition(missing, 320, 240, [right, left]);
            Assert.IsTrue(point.HasValue);
            var position = point.GetValueOrDefault();
            var workArea = position.X < 0 ? left : right;
            var recovered = new Rectangle(position, new System.Drawing.Size(
                (int)(320 * workArea.DpiX / 96.0), (int)(240 * workArea.DpiY / 96.0)));
            Assert.IsTrue(workArea.Bounds.Contains(recovered));
            Assert.IsNull(DesktopCardPlacementPolicy.FindRecoveryPosition(recovered, 320, 240, [right, left]));
        }
    }

    [TestMethod]
    public void MissingNativeGeometryDoesNotMoveWindow()
    {
        Assert.IsNull(DesktopCardPlacementPolicy.FindRecoveryPosition(Rectangle.Empty, 370, 250, [Primary]));
        Assert.IsNull(DesktopCardPlacementPolicy.FindRecoveryPosition(
            new Rectangle(-550, 80, 370, 250), 370, 250, [new DesktopCardWorkArea(Rectangle.Empty)]));
    }
}
