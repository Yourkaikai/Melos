using AFMediaBar.Classes.Services;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.IO;
using static AFMediaBar.Classes.Interop.NativeMethods;
using static AFMediaBar.Views.Windows.TaskbarWindow.BandChange;

namespace AFMediaBar.Layout.Tests;

/// <summary>开始菜单升层、迟降与歌词测量隔离。 / Shell elevation, delayed return and read-only lyric sizing.</summary>
[TestClass, DoNotParallelize]
public sealed class TaskbarBandElevationRecoveryTests
{
    [TestMethod]
    public void Bug1405_EscBeforeDemotionMustNotSpendTheOnlyWake()
    {
        var watch = new TaskbarWindow.ShellBandWatch();
        var dock = new TaskbarDockService.DockBinding(1, 2, 0, 3, 4);
        Assert.AreEqual(None, watch.Observe(dock, false));
        Assert.AreEqual(Entered, watch.Observe(dock, true));
        foreach (int ms in new[] { 200, 300, 450, 0, 0 })
        {
            Assert.AreEqual(ms, watch.NextDelay(dock));
            Assert.AreEqual(Held, watch.Observe(dock, true));
        }
        // Foreground returns before the shell layer. The tail is finite but
        // expiration must never imply that the taskbar has returned.
        watch.RestartTail();
        Assert.AreEqual(Held, watch.Observe(dock, true));
        Assert.AreEqual(200, watch.NextDelay(dock));
        Assert.AreEqual(Returned, watch.Observe(dock, false));
        Assert.AreEqual(0, watch.NextDelay(dock));
        Assert.AreEqual(None, watch.Observe(dock, false));
        Assert.IsFalse(watch.Holds(dock));
    }

    [TestMethod]
    public void Bug1405_NoWakeForARebuiltOrDifferentTray()
    {
        var watch = new TaskbarWindow.ShellBandWatch();
        var dock = new TaskbarDockService.DockBinding(1, 2, 0, 3, 4);
        var other = dock with { Tray = 7 };
        Assert.AreEqual(Entered, watch.Observe(dock, true));
        Assert.AreEqual(0, watch.NextDelay(other));
        Assert.AreEqual(None, watch.Observe(other, false));
        Assert.IsFalse(watch.Holds(dock));
        Assert.AreEqual(Entered, watch.Observe(other, true));
        watch.Reset();
        Assert.AreEqual(None, watch.Observe(other, false));
    }

    [STATestMethod]
    public void Bug1405_DeniedMoveAndCooldownRemainEligibleForRepair()
    {
        using var tray = TestTrayDocking.VisibleTray("Tray", 1200, 84);
        using var child = TestTrayDocking.VisibleTray("Capsule", 150, 30);
        var service = new TaskbarDockService(new DisplayMonitorService());
        Assert.IsTrue(service.DockAndPump(child.Handle, tray.Handle));
        var dock = TaskbarDockService.DockBinding.Capture(child.Handle, tray.Handle);
        Assert.IsTrue(service.TryGetTaskbarRect(tray.Handle, out var area));
        double dpi = service.GetTaskbarDpiScale(tray.Handle);
        int moves = 0;
        var placement = new TaskbarWindow.NativePlacement
        {
            Align = (_, _, move) => { if (move) moves++; return false; }
        };
        for (int i = 0; i < 2; i++)
        {
            Assert.IsFalse(placement.TryMeasure(service, dock, area, dpi, null, out _, out _));
            Assert.AreEqual(dock, placement.AwaitingOrder);
        }
        Assert.AreEqual(1, moves);
        placement.Invalidate();
        Assert.IsNull(placement.AwaitingOrder);
    }

    [TestMethod]
    public void Bug1405_ButtonStormDoesNotPostponeSamplingForever()
    {
        Assert.AreEqual(150, TaskbarWindow.ButtonSettleDelay(0));
        Assert.AreEqual(140, TaskbarWindow.ButtonSettleDelay(260));
        Assert.AreEqual(0, TaskbarWindow.ButtonSettleDelay(400));
        Assert.AreEqual(0, TaskbarWindow.ButtonSettleDelay(2000));
    }

    [TestMethod]
    public void Bug1405_RenderOnlyQueuesTheShellTransitionAndRetainsOnlyRevalidatedGeometry()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Views/Windows");
        var motion = File.ReadAllText(Path.Combine(dir, "TaskbarWindow.CapsuleMotion.cs"));
        int start = motion.IndexOf("private void ApplyAnimatedBarFrame(", StringComparison.Ordinal);
        var frame = motion[start..motion.IndexOf("ApplyPrimaryLength(primaryLength);", start, StringComparison.Ordinal)];
        StringAssert.Contains(frame, "IsTrayElevatedBand(");
        StringAssert.Contains(frame, "QueueDockOrderRepair(active)");
        Assert.IsFalse(frame.Contains("HoldForSystemMenu(", StringComparison.Ordinal));
        var source = File.ReadAllText(Path.Combine(dir, "TaskbarWindow.xaml.cs"));
        start = source.IndexOf("!ConfirmNativeTaskbarPlacement(", StringComparison.Ordinal);
        var guard = source[start..source.IndexOf("_confirmedTaskbarViewport = proof;", start, StringComparison.Ordinal)];
        foreach (var condition in new[] { "IsWindowVisible(dock.Child)", "HoldForSystemMenu(dock)",
            "TryReadTaskbarPlacement(", "IsChildRectAlignedWithTaskbar(", "MatchesNativePaintRegion(clipped)",
            "revision == _nativePlacement.Revision" })
            StringAssert.Contains(guard, condition);
    }

    [TestMethod]
    public void Bug1405_LyricMeasurementCannotMutateOccupancyOrConsumeAProbe()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Windows/TaskbarWindow.xaml.cs"));
        int tick = source.IndexOf("private void PositionTimer_Tick(", StringComparison.Ordinal);
        var beforeShortcut = source[tick..source.IndexOf("TaskbarDockService.AlignIndependent(", tick, StringComparison.Ordinal)];
        StringAssert.Contains(beforeShortcut, "!HoldingShell && !_taskbarButtonsMoved && _nativePlacement.AwaitingOrder is null");
        StringAssert.Contains(source, "if (unchanged && _occupiedAreaService.HasPendingRead(tray))");
        int start = source.IndexOf("private double GetAvailablePrimaryLengthDip(", StringComparison.Ordinal);
        var getter = source[start..source.IndexOf("internal static TaskbarPrimaryRange PendingButtonSlot(", start, StringComparison.Ordinal)];
        foreach (string read in new[] { "TryReuseStableSafeRange(", "ResolveCornerRange(", "ReadLiveButtons(", "PendingButtonSlot(" })
            StringAssert.Contains(getter, read);
        foreach (string write in new[] { "GetPreferredSafeRange(", "TryReadOccupiedArea(", "SetSafePlacement(",
            "_occupiedAreaService", "_expansionProbe", "_lastStableSafeRange =", "HoldForSystemMenu(" })
            Assert.IsFalse(getter.Contains(write, StringComparison.Ordinal), write);
    }
}
