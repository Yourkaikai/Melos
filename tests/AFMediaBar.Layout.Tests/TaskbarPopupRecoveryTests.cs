using System.IO;
using System.Windows;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>独立停靠的点击与弹窗时序。 / Independent dock timing and popup coverage.</summary>
[TestClass]
public sealed class TaskbarPopupRecoveryTests
{
    [TestMethod]
    public void Bug833_SixChecksRecoverEarlyTrayRaisesWithoutLosingTheLateTail()
    {
        double now = 0;
        var checks = Enumerable.Range(0, 6)
            .Select(index => now += TaskbarHostMessagePolicy.DockOrderDelay(6 - index).TotalMilliseconds)
            .ToArray();
        foreach (var raisedAt in new[] { 1, 5, 12, 18, 26, 38, 45 })
        {
            double delay = checks.First(t => t >= raisedAt) - raisedAt;
            Assert.IsTrue(delay <= 24 && delay <= 48 - raisedAt);
        }
        Assert.AreEqual(288d, checks.Last());
        Assert.IsTrue(checks.Count(t => t >= 160) >= 2);
    }

    [TestMethod]
    public void Bug834_OnlyAVisibleSameProcessOwnerCanSupplyPopupCoverage()
    {
        int external = Environment.ProcessId + 1;
        Assert.IsTrue(FullscreenSuspensionPolicy.CanUseFullscreenOwner(external, external, 0, true, false, true));
        Assert.IsFalse(FullscreenSuspensionPolicy.CanUseFullscreenOwner(0, 0, 0, true, false, true));
        Assert.IsFalse(FullscreenSuspensionPolicy.CanUseFullscreenOwner(external, external + 1, 0, true, false, true));
        Assert.IsFalse(FullscreenSuspensionPolicy.CanUseFullscreenOwner(Environment.ProcessId, Environment.ProcessId, 0, true, false, true));
        Assert.IsFalse(FullscreenSuspensionPolicy.CanUseFullscreenOwner(external, external, 0x80, true, false, true));
        Assert.IsFalse(FullscreenSuspensionPolicy.CanUseFullscreenOwner(external, external, 0x20, true, false, true));
        Assert.IsFalse(FullscreenSuspensionPolicy.CanUseFullscreenOwner(external, external, 0, true, true, true));
        Assert.IsFalse(FullscreenSuspensionPolicy.CanUseFullscreenOwner(external, external, 0, false, false, true));
        Assert.IsFalse(FullscreenSuspensionPolicy.CanUseFullscreenOwner(external, external, 0, true, false, false));
    }

    [TestMethod]
    public void Bug834_FocusedControllerDoesNotInvalidateFullScreenClientGeometry()
    {
        Rect display = new(-1920, -280, 1920, 1080);
        Rect work = new(-1920, -280, 1920, 1032);
        Rect controls = new(-1870, 734, 600, 56);
        Assert.IsFalse(FullscreenSuspensionPolicy.CoversDisplay(controls, Rect.Empty, display, work, false, false));
        Assert.IsTrue(FullscreenSuspensionPolicy.CoversDisplay(display, display, display, work, true, true));
        Assert.IsFalse(FullscreenSuspensionPolicy.CoversDisplay(display, work, display, work, true, true));
        Assert.IsTrue(FullscreenSuspensionPolicy.IsUncoveredTaskbar(display, new Rect(0, 0, 1920, 1080)));
    }

    [TestMethod]
    public void Bug833_RepairsStayAsynchronousAndPopupCoverageDoesNotPromoteGameMode()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Views/Windows/TaskbarWindow.xaml.cs");
        var source = File.ReadAllText(path);
        var checks = source.Split("private void BeginDockOrderChecks(")[1].Split("private static bool IsTaskbarLayoutChild(")[0];
        StringAssert.Contains(checks, "TaskbarHostMessagePolicy.DockOrderDelay(_remainingDockPressChecks)");
        StringAssert.Contains(checks, "_pressedDock == dock ? DispatcherPriority.Render : DispatcherPriority.Input");
        StringAssert.Contains(checks, "Dispatcher.BeginInvoke");
        Assert.IsFalse(checks.Contains("SetParent("));
        Assert.IsFalse(checks.Contains("SetForegroundWindow("));
        StringAssert.Contains(source, "DisplayMonitorService.CoversDisplay(owner,");
        StringAssert.Contains(source, "WatchForegroundBounds(watch, foregroundThread)");
        StringAssert.Contains(source, "SyncGameCapsule(suspended && watch == hwnd");
    }
}
