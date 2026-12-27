using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Settings;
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
    public void Bug1141_ShadowAcrossASeamDoesNotChangeTheBodyDpi()
    {
        DesktopCardWorkArea main = new(new Rectangle(0, 0, 3840, 2110), 216, 216);
        DesktopCardWorkArea above = new(new Rectangle(0, -1080, 1920, 1080));
        DesktopCardWorkArea left = new(new Rectangle(-1920, 0, 1920, 1080));
        foreach (var point in new[] { new Point(-40, 250), new Point(200, -32) })
        {
            var bounds = DesktopCardPlacementPolicy.WindowAt(point, 96, 672, 272, [above, left, main]);
            Assert.AreEqual(new Rectangle(point.X, point.Y, 1512, 612), bounds);
        }
    }

    [TestMethod]
    public void Bug964_RestoreAcrossNegativeSeamUsesTargetDpiForTheEntireRectangle()
    {
        DesktopCardWorkArea left = new(new Rectangle(-1920, 0, 1920, 1040));
        DesktopCardWorkArea right = new(new Rectangle(0, 0, 3840, 2110), 216, 216);
        foreach (int width in new[] { 308, 382, 672 })
        {
            var saved = DesktopCardPlacementPolicy.Capture(new Point(-width, 250), 216);
            var origin = DesktopCardPlacementPolicy.Restore(saved.Left, saved.Top, 216, [right, left]);
            Assert.IsNotNull(origin);
            var restored = DesktopCardPlacementPolicy.WindowAt(origin.Value, 216, width, 200, [right, left]);
            Assert.AreEqual(new Rectangle(-width, 250, width, 200), restored);
            Assert.AreEqual(0, restored.Right);
            var main = DesktopCardPlacementPolicy.WindowAt(new Point(120, 250), 216, width, 200, [right, left]);
            Assert.AreEqual((int)Math.Round(width * 2.25), main.Width);
        }
    }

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

    [TestMethod]
    public void Bug141_TemporaryCardFitsSecondaryWithoutChangingTheRequestedScale()
    {
        foreach (var style in Enum.GetValues<DesktopCardStyle>())
        foreach (bool lyrics in new[] { false, true })
        foreach (double scale in new[] { 0.72, 1, 1.33, 1.65 })
        {
            var requested = DesktopCardLayoutPolicy.Resolve(style, scale, lyrics);
            foreach (var (width, height) in new[] { (1080, 1872), (800, 560), (640, 336), (367, 720), (3840, 2076) })
            {
                var fitted = DesktopCardLayoutPolicy.FitToWorkArea(requested, width, height);
                Assert.IsTrue(fitted.WindowWidth <= width && fitted.WindowHeight <= height);
                Assert.IsTrue(fitted.ScaleFactor > 0 && fitted.ScaleFactor <= scale);
                Assert.AreEqual(requested.Style, fitted.Style);
                if (requested.WindowWidth <= width && requested.WindowHeight <= height)
                    Assert.AreEqual(requested, fitted);
            }
            Assert.AreEqual(scale, requested.ScaleFactor);
            Assert.AreEqual(requested, DesktopCardLayoutPolicy.FitToWorkArea(requested, 0, 0));
        }
    }

    [TestMethod]
    public void Bug142_StyleChangeAlignsToTheCurrentWorkAreaAndKeepsTheControlsReachable()
    {
        var left = new DesktopCardWorkArea(new Rectangle(-1080, 363, 1080, 1872));
        var vinyl = new Rectangle(-364, 1629, 340, 582);
        Assert.AreEqual(new Point(-696, 1937), DesktopCardPlacementPolicy.Reflow(vinyl, 672, 274, left));
        Assert.AreEqual(new Point(-364, 1629), DesktopCardPlacementPolicy.Reflow(new(-696, 1937, 672, 274), 340, 582, left));
        Assert.AreEqual(new Point(-1010, 406), DesktopCardPlacementPolicy.Reflow(new(-1010, 406, 340, 582), 672, 274, left));
        Assert.AreEqual(new Point(-1080, 363), DesktopCardPlacementPolicy.Reflow(vinyl, 1200, 1980, left));
        Assert.AreEqual(new Point(3279, 700), DesktopCardPlacementPolicy.Reflow(new(3762, 580, 595, 1019), 616, 400, HighDpiRight));
    }

    [TestMethod]
    public void Bug140_PhysicalOriginRoundTripsAcrossMixedDpiAndNegativeCoordinates()
    {
        DesktopCardWorkArea[] monitors =
        [
            new(new Rectangle(0, 0, 3840, 2076), 168, 168),
            new(new Rectangle(-1080, 363, 1080, 1872))
        ];
        foreach (uint dpi in new uint[] { 0, 96, 120, 144, 168, 192, 240, 288, 384, 480 })
        foreach (var point in new[] { new Point(-944, 1224), new(-920, 504), new(-510, 987), new(1357, 451),
                     new(2900, 828), new(-648, 721), new(0, 0), new(3839, 2075), new(-1080, 363) })
        {
            var saved = DesktopCardPlacementPolicy.Capture(point, dpi);
            Assert.AreEqual<Point?>(point, DesktopCardPlacementPolicy.Restore(saved.Left, saved.Top, dpi, monitors));
        }
    }

    [TestMethod]
    public void Bug140_OldSecondaryDipsRecoveredOnlyWhenSystemOriginIsOutsideWorkAreas()
    {
        DesktopCardWorkArea[] monitors =
        [
            new(new Rectangle(-1080, 363, 1080, 1872)),
            new(new Rectangle(0, 0, 3840, 2076), 168, 168)
        ];
        Assert.AreEqual<Point?>(new Point(-920, 504), DesktopCardPlacementPolicy.Restore(-920, 504, 168, monitors));
        Assert.AreEqual<Point?>(new Point(-944, 1224), DesktopCardPlacementPolicy.Restore(-539.4, 699.4, 168, monitors));
        Assert.AreEqual<Point?>(new Point(-12600, 43750), DesktopCardPlacementPolicy.Restore(-7200, 25000, 168, monitors));
        Assert.IsNull(DesktopCardPlacementPolicy.Restore(double.MaxValue, 0, 168, monitors));
        Assert.IsNull(DesktopCardPlacementPolicy.Restore(0, double.NaN, 96, monitors));
    }

    [TestMethod]
    public void Bug563_TemporaryFallbackMustNotReplaceTheSavedSecondaryScreen()
    {
        var saved = DesktopCardPlacementPolicy.Capture(new Point(-1200, 590), 168);
        bool Missing(params DesktopCardWorkArea[] screens) =>
            DesktopCardPlacementPolicy.IsTemporarilyOffscreen(saved.Left, saved.Top, 168, 350, 220, screens);
        Assert.IsFalse(Missing(Primary, OffsetLeft));
        Assert.IsTrue(Missing(Primary));
        Assert.IsTrue(Missing());
        Assert.IsFalse(Missing(OffsetLeft, Primary));
        Assert.AreEqual(new Point(-1200, 590),
            DesktopCardPlacementPolicy.Restore(saved.Left, saved.Top, 168, [OffsetLeft, Primary]));
    }

    [TestMethod]
    public void Bug140_DragAndResizeCaptureTheNativeWindowBeforePersisting()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "AFMediaBar.slnx")))
            root = root.Parent;
        Assert.IsNotNull(root);
        string Read(string suffix) => File.ReadAllText(Path.Combine(root.FullName, "src", "AFMediaBar", "Views",
            "Windows", "DesktopMusicCardWindow." + suffix + ".cs"));
        string card = Read("xaml");
        StringAssert.Contains(card, "NativeMethods.GetWindowRect(handle, out var rect)");
        Assert.IsTrue(card.Contains("DesktopCardPlacementPolicy.Capture(", StringComparison.Ordinal));
        StringAssert.Contains(card, "DesktopCardPlacementPolicy.Restore(");
        StringAssert.Contains(card, "PersistLayout(SettingsManager.Current.DesktopCard);");
        StringAssert.Contains(card, "_isAutoSecondarySession ? updated : CapturePosition(updated)");
        StringAssert.Contains(Read("Styles"), "PersistLayout(SettingsManager.Current.DesktopCard with { Scale = Math.Round(scale, 3) })");
        Assert.IsFalse(card.Contains("Left = Math.Round(Left, 1)", StringComparison.Ordinal));
    }
}
