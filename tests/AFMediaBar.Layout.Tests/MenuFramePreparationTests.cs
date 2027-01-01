using AFMediaBar.Classes.Services;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Layout.Tests;

/// <summary>提前准备和原位显示必须独立判断。 / Start press hints never grant permission to paint.</summary>
[TestClass]
public sealed class MenuFramePreparationTests
{
    [TestMethod]
    [DataRow(925, 2118, 881, true)]
    [DataRow(925, 2118, 733, true)]  // Left edge changed while the taskbar was animating.
    [DataRow(925, 2118, 0, true)]    // Pending occupancy result.
    [DataRow(925, 2118, 3610, true)] // Right-hand slot.
    [DataRow(47, 2118, 881, true)]
    [DataRow(1500, 2118, 881, false)]
    [DataRow(3750, 2118, 0, false)]
    [DataRow(925, 2075, 881, false)]
    [DataRow(925, 2160, 881, false)]
    [DataRow(-1, 2118, 881, false)]
    public void Bug1464_PressHintUsesPhysicalCoordinatesAndToleratesARelocatedButton(
        int x, int y, int end, bool expected)
    {
        foreach (int offset in new[] { -3840, 0, 1920 })
        {
            var tray = new RECT { Left = offset, Top = 2076, Right = offset + 3840, Bottom = 2160 };
            var point = new POINT { X = x + offset, Y = y };
            Assert.AreEqual(expected, TaskbarWindow.NearStart(tray, point, end == 0 ? null : end));
        }
    }

    [TestMethod]
    public void Bug1464_HiddenPreparationCannotShowOnAPressOrByTimeout()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar");
        string host = File.ReadAllText(Path.Combine(root, "Classes/Services/Taskbar/MenuFrameHost.cs"));
        string app = File.ReadAllText(Path.Combine(root, "Views/Windows/TaskbarWindow.MenuFrame.cs"));
        string normal = host.Split("private static bool Present(")[1].Split("private static bool TryOrigin(")[0];
        int paint = normal.IndexOf("surface.Paint(", StringComparison.Ordinal);
        int wait = normal.IndexOf("WaitForCover(frame,", StringComparison.Ordinal);
        int cover = normal.IndexOf("!StillCovered(frame)) return surface.Hide();", StringComparison.Ordinal);
        int show = normal.IndexOf("surface.Show(frame)", StringComparison.Ordinal);
        Assert.IsTrue(paint >= 0 && paint < wait && wait < cover && cover < show);
        StringAssert.Contains(normal, "elapsed >= MenuFrame.PreparationMs");
        StringAssert.Contains(normal, "if (!SameGeometry(frame))");
        StringAssert.Contains(app, "GetAncestor(WindowFromPoint(point), GA_ROOT) == dock.Tray");
        StringAssert.Contains(app, "SubmitMenuFrame(dock, prepare: false)");
        StringAssert.Contains(app, "MenuFrameHost.StillCovered(prepared)");
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(51)]
    [DataRow(90)]
    [DataRow(6000)]
    public void Bug1461_OpeningDoesNotDependOnAClickOrOnTheLengthOfAPress(int pressDuration)
    {
        // The worker already owns just an empty hidden surface. An opening at t=0
        // represents a keyboard or shell invocation without a mouse notification.
        var watch = new MenuFrameProcess.Watch();
        var delivery = new TaskbarWindow.FrameDelivery();
        Assert.AreEqual(MenuFrameProcess.Status.Ready, watch.Receive(1, 105));
        Assert.AreEqual(MenuFrameProcess.Status.Reserved, watch.Receive(15, 110));
        long now = 60_000 + pressDuration;
        for (int cycle = 0; cycle < 10; ++cycle)
        {
            Assert.AreEqual(Timeout.Infinite, watch.NextWait(now));
            Assert.IsTrue(delivery.CanSubmit && watch.TryPresent(now));
            delivery.Submitted();
            Assert.IsFalse(delivery.CanSubmit);
            Assert.AreEqual(MenuFrameProcess.Status.Busy, watch.Receive(16, now += 2));
            Assert.AreEqual(MenuFrameProcess.Status.Shown, watch.Receive(2, now += 5));
            Assert.AreEqual(MenuFrameProcess.Status.Hidden, watch.Receive(4, now += 15));
            delivery.Reset();
            now += 40;
        }
    }

    [TestMethod]
    public void Bug1461_OneMissedTransitionCanBeRepairedButDoesNotCauseAnEndlessLoop()
    {
        var delivery = new TaskbarWindow.FrameDelivery();
        delivery.Submitted();
        Assert.IsFalse(delivery.CanSubmit);
        delivery.Withdrawn();
        Assert.IsTrue(delivery.CanSubmit);
        delivery.Submitted();
        for (int i = 0; i < 10; ++i)
        {
            delivery.Withdrawn();
            Assert.IsFalse(delivery.CanSubmit);
        }
        delivery.Reset();
        delivery.Withdrawn();
        Assert.IsTrue(delivery.CanSubmit);
    }

    [TestMethod]
    public void Bug1461_TheReservationHasNoPixelsAndNeverGrantsPermissionToShow()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar");
        var service = Path.Combine(root, "Classes/Services/Taskbar");
        string app = File.ReadAllText(Path.Combine(root, "Views/Windows/TaskbarWindow.MenuFrame.cs"));
        string native = File.ReadAllText(Path.Combine(service, "MenuFrameSurface.cs"));
        string host = File.ReadAllText(Path.Combine(service, "MenuFrameHost.cs"));
        string hidden = native.Split("internal bool CreateHidden(")[1].Split("internal bool Paint(")[0];
        Assert.IsFalse(hidden.Contains("SWP_SHOWWINDOW") || hidden.Contains("WS_VISIBLE") ||
            hidden.Contains("Upload(") || hidden.Contains("UpdateLayeredWindow("));
        int reserve = hidden.IndexOf("!MenuFrameHost.CanReserve(frame)", StringComparison.Ordinal);
        Assert.IsTrue(reserve >= 0 && reserve < hidden.IndexOf("CreateWindowExW(", StringComparison.Ordinal));
        StringAssert.Contains(host, "TaskbarDockService.ObservedBand(frame.Tray) == 1");
        StringAssert.Contains(host, "TaskbarDockService.ObservedBand(frame.Source) == 1");
        int gate = native.IndexOf("!MenuFrameHost.StillCovered(frame)", StringComparison.Ordinal);
        Assert.IsTrue(gate > 0 && gate < native.IndexOf("SWP_SHOWWINDOW", StringComparison.Ordinal));
        StringAssert.Contains(host, "if (!StillCovered(frame)) return true;");
        StringAssert.Contains(host, "if (!frame.SameDock(reservation)");
        Assert.IsFalse(app.Contains("FindWindowEx(") || app.Contains("IsStartHint("));
        Assert.IsFalse(app.Split("private void ReserveMenuFrame(")[1].Split("private async Task")[0].Contains("RenderMenuFrame("));
    }

    [TestMethod]
    public void Bug1462_ParkedPumpSleepsAndRearmsTheWatchdogBeforeDispatch()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar");
        string host = File.ReadAllText(Path.Combine(root, "Classes/Services/Taskbar/MenuFrameHost.cs"));
        StringAssert.Contains(host, "WaitForRequest(1, ref handle, uint.MaxValue, AllInput, InputAvailable)");
        string wake = host.Split("while (inbox.Wait())")[1];
        int guard = wake.IndexOf("status.WriteByte(Busy)", StringComparison.Ordinal);
        Assert.IsTrue(guard >= 0 && guard < wake.IndexOf("surface.Pump()", StringComparison.Ordinal));
        StringAssert.Contains(host, "var reader = new Thread(");
        Assert.IsFalse(wake.Contains("MenuFrame.Read(") || wake.Contains("PeekNamedPipe("));
        var script = File.ReadAllText(Path.Combine(root, "../../tools/relaunch-app.ps1"));
        StringAssert.Contains(script, "Where-Object Path -eq $targetExe | Sort-Object StartTime");
    }

    [TestMethod]
    [DataRow(0, 2, 2, 2)]
    [DataRow(0, 0, 0, 2)]
    [DataRow(0, 1, 1, 2)]
    [DataRow(1, 2, 1, 1)]
    [DataRow(2, 0, 2, 1)]
    [DataRow(3, 2, 3, 1)]
    public void Bug1460_ARealEmptyRegionIsNeverReplacedByAPreviousRead(int first, int next, int expected, int count)
    {
        int calls = 0;
        int Sample(nint window, out RECT rect)
        {
            Assert.AreEqual((nint)4, window);
            rect = new RECT { Left = ++calls, Right = 107, Bottom = 74 };
            return calls == 1 ? first : next;
        }
        Assert.AreEqual(expected, ReadCapsuleRegion(4, out var crop, Sample));
        Assert.AreEqual(count, calls);
        Assert.AreEqual(count, crop.Left);
    }

    [TestMethod]
    [DataRow(51)]
    [DataRow(5900)]
    [DataRow(8400)]
    [DataRow(600000)]
    public void Bug1463_ConsecutiveMenusSpendOnlyTheRemainingProbeBudget(int covered)
    {
        var probe = new TaskbarFreeRangeCalculator.PendingProbe();
        const int timeout = TaskbarOccupiedAreaProbe.WorkerHardTimeoutMilliseconds;
        Assert.IsTrue(probe.CanKeepPosition(true, 10, 2));
        Assert.IsTrue(probe.CanKeepPosition(false, 100, 2));
        probe.ExcludeCoveredInterval(150, 150 + covered);
        Assert.IsTrue(probe.CanKeepPosition(false, 151 + covered, 0));
        probe.ExcludeCoveredInterval(152 + covered, 152 + covered * 2);
        Assert.IsTrue(probe.CanKeepPosition(false, 99 + timeout + covered * 2));
        Assert.IsFalse(probe.CanKeepPosition(false, 100 + timeout + covered * 2));
        probe.ExcludeCoveredInterval(100 + timeout + covered * 2, 100 + timeout + covered * 3);
        Assert.IsFalse(probe.CanKeepPosition(false, 101 + timeout + covered * 3));
        Assert.IsTrue(probe.CanKeepPosition(true, 102 + timeout + covered * 3, 4));
    }

    [TestMethod]
    public void Bug1463_NeverCarryAPreviousCropAcrossAResetOrAChangedDisplay()
    {
        var probe = new TaskbarFreeRangeCalculator.PendingProbe();
        Assert.IsTrue(probe.CanKeepPosition(false, 500));
        probe.ExcludeCoveredInterval(200, 800);
        probe.ExcludeCoveredInterval(900, 800);
        Assert.IsFalse(probe.CanKeepPosition(false, 500 + TaskbarOccupiedAreaProbe.WorkerHardTimeoutMilliseconds));
        var root = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Views/Windows");
        string shell = File.ReadAllText(Path.Combine(root, "TaskbarWindow.ShellElevation.cs"));
        StringAssert.Contains(shell, "TryReadFrame(dock, out var current) && current == prior");
        StringAssert.Contains(shell, "_pendingRangeProbe.ExcludeCoveredInterval(_enteredShellAt");
        StringAssert.Contains(shell, "TaskbarDockService.ObservedBand(dock.Tray) == 1");
        StringAssert.Contains(shell, "TaskbarDockService.ObservedBand(dock.Child) == 1");
    }

    [TestMethod]
    public void Bug1459_ATooltipCannotCancelTheFrameOrCreateARecoveryLoop()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar");
        string host = File.ReadAllText(Path.Combine(root, "Classes/Services/Taskbar/MenuFrameHost.cs"));
        string app = File.ReadAllText(Path.Combine(root, "Views/Windows/TaskbarWindow.MenuFrame.cs"));
        string live = host.Split("private static bool StillCurrent(")[1].Split("internal static bool MatchesCrop(")[0];
        StringAssert.Contains(live, "TaskbarDockService.IsTrayElevatedBand(");
        StringAssert.Contains(live, "MatchesCrop(host, clip, frame.Paint)");
        Assert.IsFalse(live.Contains("WindowFromPoint("));
        StringAssert.Contains(app, "if (withdrawn) _delivery.Withdrawn();");
        StringAssert.Contains(app, "!_delivery.CanSubmit");
        StringAssert.Contains(app, "_menuFrame != session");
        StringAssert.Contains(app, "QueueDockOrderRepair(dock)");
    }
}
