using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>固定卡片拖动、跨屏和缩放回归。 / Pinned player dragging, monitor changes and resize regressions.</summary>
[TestClass]
public sealed class FullPanelDragTests
{
    private static string Source(string name)
    {
        // CI maps compiler paths to /_/. Locate the checkout from the running test assembly.
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string app = Path.Combine(dir.FullName, "src", "AFMediaBar");
            if (File.Exists(Path.Combine(app, "AFMediaBar.csproj")))
                return File.ReadAllText(Path.Combine(app, "Views", "Windows", name));
        }
        throw new DirectoryNotFoundException($"Cannot locate Melos source from {AppContext.BaseDirectory}.");
    }

    [TestMethod]
    public void Bug1449_MappedBuildReadsTheCompiledPanelAndHostSourceFromDisk()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        foreach (Type window in new[] { typeof(TaskbarFullPanelWindow), typeof(MainWindow) })
        {
            var markup = XDocument.Parse(Source(window.Name + ".xaml"));
            Assert.AreEqual(window.FullName, markup.Root?.Attribute(x + "Class")?.Value);
            StringAssert.Contains(Source(window.Name + ".xaml.cs"), "partial class " + window.Name);
        }
    }

    [TestMethod]
    public void Bug1438_DragOnlyOwnsTheDedicatedHandleOnAnIdlePinnedPlayer()
    {
        for (int flags = 0; flags < 64; flags++)
            Assert.AreEqual(flags == 3, PinnedPanelPlacement.CanStart((flags & 1) != 0, (flags & 2) != 0,
                (flags & 4) != 0, (flags & 8) != 0, (flags & 16) != 0, (flags & 32) != 0));

        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var markup = XDocument.Parse(Source("TaskbarFullPanelWindow.xaml"));
        var grip = markup.Descendants().Single(e => e.Attribute(x + "Name")?.Value == "PanelDragHandle");
        Assert.AreEqual("PanelQuickActions", grip.Parent!.Attribute(x + "Name")?.Value);
        Assert.AreEqual("#01000000", grip.Attribute("Background")?.Value);
        Assert.AreEqual("SizeAll", grip.Attribute("Cursor")?.Value);
        foreach (string ev in new[] { "MouseLeftButtonDown", "MouseMove", "MouseLeftButtonUp", "LostMouseCapture" })
            Assert.AreSame(grip, markup.Descendants().Single(e => e.Attribute(ev)?.Value == "PanelDragHandle_" + ev));

        string code = Source("TaskbarFullPanelWindow.Drag.cs");
        StringAssert.Contains(code, "Mouse.Captured != null");
        StringAssert.Contains(code, "PanelDragHandle.ReleaseMouseCapture()");
        StringAssert.Contains(code, "NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE");
        StringAssert.Contains(Source("TaskbarFullPanelWindow.Preferences.cs"),
            "PanelDragHandle.Visibility = pinned ? Visibility.Visible : Visibility.Collapsed");
    }

    [TestMethod]
    public void Bug1439_PhysicalPointerSelectsMonitorAtSharedEdgeAndAcrossGaps()
    {
        var left = new DisplayMonitorInfo("left", "", false, new(-2560, -360, 2560, 1440), new(-2496, -360, 2496, 1440), 144, 144);
        var right = new DisplayMonitorInfo("primary", "", true, new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), 96, 96);
        var upper = new DisplayMonitorInfo("above", "", false, new(0, -2200, 3840, 2160), new(0, -2140, 3840, 2100), 192, 192);
        DisplayMonitorInfo[] displays = [left, upper, right];
        Assert.AreSame(left, PinnedPanelPlacement.DropMonitor(displays, new(-1, 0)));
        Assert.AreSame(right, PinnedPanelPlacement.DropMonitor(displays, new(0, 0)));
        Assert.AreSame(upper, PinnedPanelPlacement.DropMonitor(displays, new(600, -38)));
        Assert.AreSame(right, PinnedPanelPlacement.DropMonitor(displays, new(600, -2)));
        Assert.AreSame(left, PinnedPanelPlacement.DropMonitor(displays, new(-2580, -200)));
        Assert.IsNull(PinnedPanelPlacement.DropMonitor([], new()));
        Assert.AreSame(right, DisplayTargetPolicy.ResolveFixed([right], left.DeviceId));
    }

    [TestMethod]
    [DataRow(1d, 0d, 0d)]
    [DataRow(1.25d, 1920d, -220d)]
    [DataRow(1.5d, -2560d, -360d)]
    [DataRow(1.75d, -3840d, 64d)]
    [DataRow(2d, 0d, -2160d)]
    public void Bug1439_MixedDpiDropKeepsTheGripAndBothNoticeStripsInsideTheWorkArea(double dpi, double x, double y)
    {
        var work = new Rect(x / dpi, y / dpi, 1920 / dpi, 1024 / dpi);
        var size = new Size(636, 224 + 50 + 42);
        double fit = FullPanelResizePolicy.ComputeMaxFitScale(size.Width, 224, 92, work.Size);
        var inset = new Point(90, 26 + 92);
        var cursor = new Point(work.Left + 720, work.Top + 188);
        var place = PinnedPanelPlacement.Drop("display", work, size, fit, cursor, inset);
        var dropped = place.Card(work, size, fit);
        Assert.AreEqual(cursor.X, dropped.Right - inset.X, .001);
        Assert.AreEqual(cursor.Y, dropped.Top + inset.Y, .001);
        foreach (double px in new[] { work.Left - 900, work.Left + 1, work.Right - 1, work.Right + 900 })
        foreach (double py in new[] { work.Top - 900, work.Top + 1, work.Bottom - 1, work.Bottom + 900 })
        {
            var moved = PinnedPanelPlacement.Drop("display", work, size, fit, new(px, py), inset);
            foreach (var target in new[] { work, new Rect(100, -420, 872, 410), new Rect(0, 0, 520, 380) })
            {
                double max = FullPanelResizePolicy.ComputeMaxFitScale(636, 224, 92, target.Size);
                var shown = moved.Card(target, new(636 * max, size.Height * max), max);
                Assert.IsTrue(target.Contains(shown), $"Moved or removed display must recover the entire player, got {shown} on {target}");
                Assert.IsTrue(shown.Left - target.Left >= 6 && target.Right - shown.Right >= 6);
                Assert.IsTrue(shown.Top - target.Top >= 6 && target.Bottom - shown.Bottom >= 6);
            }
        }
    }

    [TestMethod]
    public void Bug1439_NearEdgeSnapsButOrdinaryPlacementKeepsItsRelativeCenter()
    {
        var work = new Rect(-1920, 40, 1920, 1040);
        var card = new Size(636, 224);
        var safe = PinnedPanelPlacement.Bounds(work, 1.35);
        var grip = new Point(90, 26);
        var edge = PinnedPanelPlacement.Drop("left", work, card, 1.35, new(safe.Right - 94, safe.Top + 30), grip);
        Assert.AreEqual(safe.Right, edge.Card(work, card, 1.35).Right, .001);
        Assert.AreEqual(safe.Top, edge.Card(work, card, 1.35).Top, .001);
        var free = PinnedPanelPlacement.Drop("left", work, card, 1.35, new(-732, 474), grip);
        var larger = new Rect(400, -1400, 2500, 1300);
        var after = free.Card(larger, card, 1.35);
        Assert.AreEqual(larger.Left + larger.Width * .5, after.Left + card.Width / 2, .001);
        Assert.AreEqual(larger.Top + larger.Height * .5, after.Top + card.Height / 2, .001);
    }

    [STATestMethod]
    public void Bug1440_DetachedResizeExposesAllEightGripsThenReinstatesTheCurrentDockEdge()
    {
        var type = typeof(TaskbarFullPanelWindow);
        var panel = (TaskbarFullPanelWindow)RuntimeHelpers.GetUninitializedObject(type);
        typeof(FrameworkElement).GetConstructor(Type.EmptyTypes)!.Invoke(panel, null);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var grips = new[] { "Left", "Top", "Right", "Bottom", "TopLeft", "TopRight", "BottomLeft", "BottomRight" }
            .ToDictionary(edge => edge, _ => new Border());
        foreach (var (edge, grip) in grips) type.GetField("PanelResizeGrip" + edge, flags)!.SetValue(panel, grip);
        var sync = type.GetMethod("SyncAnchoredEdgeGripAvailability", flags)!;
        foreach (var edge in new TaskbarEdge?[] { TaskbarEdge.Top, null, TaskbarEdge.Left, null, TaskbarEdge.Bottom, null, TaskbarEdge.Right })
        {
            sync.Invoke(panel, [edge]);
            foreach (var (name, grip) in grips)
                Assert.AreEqual(!edge.HasValue || !name.Contains(edge.Value.ToString(), StringComparison.Ordinal), grip.IsHitTestVisible);
        }
    }

    [TestMethod]
    public void Bug1440_AllScalesStayInsideOneFixedEnvelopeAtEveryEdge()
    {
        var work = new Rect(-1706.666, -240, 1664, 960);
        foreach (var size in new[] { new Size(636, 224), new Size(292, 374), new Size(432, 282) })
        foreach (double cx in new[] { 0d, .12, .25, .5, .85, 1d })
        foreach (double cy in new[] { 0d, .15, .5, .75, 1d })
        {
            var place = new PinnedPanelPlacement("monitor", new(cx, cy));
            Rect At(double scale) => place.Card(work, new Size(size.Width * scale, size.Height * scale), 1.35);
            var max = At(1.35);
            max.Inflate(.001, .001);
            for (int i = 80; i <= 135; i++)
                Assert.IsTrue(max.Contains(At(i / 100d)));
        }
    }

    [TestMethod]
    public void Bug1440_InterruptingResetOnUnpinOrMonitorLossRetiresTheScaleHint()
    {
        const string cancel = "CancelResizeForPanelPlacement()";
        StringAssert.Contains(Source("TaskbarFullPanelWindow.xaml.cs"), cancel);
        StringAssert.Contains(Source("TaskbarFullPanelWindow.Preferences.cs"), cancel);
        string helper = Source("TaskbarFullPanelWindow.Resize.cs").Split("private void " + cancel)[1].Split("private void")[0];
        StringAssert.Contains(helper, "StopPanelScaleSpringReset();");
        StringAssert.Contains(helper, "SetPanelResizeRimGlow(0, 0, forceAnimate: false)");
        StringAssert.Contains(helper, "HidePanelResizeScaleBadge(animate: false)");
    }

    [TestMethod]
    public void Bug1440_HostReplacementPreservesAUniqueDetachedPlayerAndUnpinRestoresCurrentBounds()
    {
        var host = Source("MainWindow.xaml.cs");
        StringAssert.Contains(host, "CloseTaskbarWindows(preserveMovedPanels: true)");
        StringAssert.Contains(host, "RebindMovedPanels();");
        StringAssert.Contains(host, "_fullPanelWindows.ContainsKey(host.HostMonitorDeviceId)");
        StringAssert.Contains(host, "panel.RebindPanelAnchor(host);");
        var prefs = Source("TaskbarFullPanelWindow.Preferences.cs");
        StringAssert.Contains(prefs, "!pinned && (_pinnedPlacement.HasValue || _panelGrab.HasValue)");
        StringAssert.Contains(Source("TaskbarFullPanelWindow.xaml.cs"), "_lastPanelPreferences.StayOpen != IsPanelPinned");
        StringAssert.Contains(prefs, "_pinnedPlacement = null;");
        StringAssert.Contains(prefs, "RestorePanelAnchor();");
        var anchor = Source("TaskbarFullPanelWindow.Anchor.cs");
        StringAssert.Contains(anchor, "taskbar.GetMediaBarScreenPhysicalBounds().ToRect()");
        StringAssert.Contains(anchor, "_anchorEdge = taskbar.CurrentTaskbarEdge;");
    }
}
