using System.Runtime.InteropServices;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Layout.Tests;

/// <summary>验证单击任务栏与菜单退出后胶囊的原生顺序及命中恢复。 / Native order and hit recovery after taskbar clicks and shell dismissal.</summary>
[TestClass, DoNotParallelize]
public sealed class TaskbarShellReturnTests
{
    private const uint Preserve = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | 0x0200;

    [TestMethod]
    [DataRow(1d)]
    [DataRow(1.25)]
    [DataRow(1.5)]
    [DataRow(1.75)]
    [DataRow(2d)]
    public void Bug1426_PendingMeasurementDoesNotChargeTheInsetTwiceForADockedDisc(double dpi)
    {
        const LayoutOrientation horizontal = LayoutOrientation.Horizontal;
        var viewport = new TaskbarWindow.TaskbarClientViewport(10, 20, new RECT { Right = 3840, Bottom = 84 }, dpi);
        int disc = (int)Math.Ceiling(54 * dpi);
        int inset = TaskbarWindow.ResolveFullUsableRange(3840, dpi).Start;
        var free = new TaskbarPrimaryRange(inset, 656);
        var bounded = TaskbarWindow.PendingPaintBudget(free, horizontal, dpi, true, 54);
        var actual = TaskbarWindow.PendingButtonSlot(bounded, horizontal, viewport.Child, (10, true, 0, 0, disc, 84));
        Assert.IsTrue(TaskbarWindow.FreeCorner(actual, dpi, 54));
        Assert.AreEqual(new TaskbarPrimaryRange(0, disc), actual);
        var lost = new TaskbarWindow.LostPaintLimit(viewport, horizontal, actual);
        Assert.AreEqual(actual, lost.Limit(bounded, horizontal, viewport));
        var buttons = new TaskbarFreeRangeCalculator.LiveButtons(new(disc - 2, disc + 40), null);
        var reduced = TaskbarWindow.PendingPaintBudget(buttons.Limit(free), horizontal, dpi, true, 54);
        Assert.IsFalse(TaskbarWindow.FreeCorner(lost.Limit(reduced, horizontal, viewport), dpi, 54));
        Assert.AreEqual(disc - 2, reduced.End);
        var blocked = new TaskbarPrimaryRange(inset + 1, 656);
        Assert.AreEqual(blocked, TaskbarWindow.PendingPaintBudget(blocked, horizontal, dpi, true, 54));
        Assert.AreEqual(free, TaskbarWindow.PendingPaintBudget(free, horizontal, dpi, false, 54));
        Assert.AreEqual(free, TaskbarWindow.PendingPaintBudget(free, horizontal, dpi, true, null));
        Assert.AreEqual(free, TaskbarWindow.PendingPaintBudget(free, LayoutOrientation.Vertical, dpi, true, 54));
        Assert.AreEqual(0, TaskbarWindow.PendingButtonSlot(bounded, horizontal, viewport.Child, null).Length);
        Assert.AreEqual(0, TaskbarWindow.PendingButtonSlot(bounded, horizontal, viewport.Child, (11, true, 0, 0, disc, 84)).Length);
    }

    [TestMethod]
    public void Bug1421_OnlyTheLostPaintedPixelsCanBridgeAnIconMeasurement()
    {
        var screen = new RECT { Left = -3840, Top = 2076, Right = 0, Bottom = 2160 };
        var viewport = new TaskbarWindow.TaskbarClientViewport(10, 20, screen, 1.75);
        const LayoutOrientation horizontal = LayoutOrientation.Horizontal;
        var painted = TaskbarWindow.PendingButtonSlot(new(15, 850), horizontal, viewport.Child, (10, true, 50, 3, 486, 66));
        var lost = new TaskbarWindow.LostPaintLimit(viewport, horizontal, painted);
        Assert.AreEqual(new TaskbarPrimaryRange(50, 486), lost.Limit(new(10, 920), horizontal, viewport));
        Assert.AreEqual(new TaskbarPrimaryRange(65, 325), lost.Limit(new(65, 325), horizontal, viewport));
        Assert.AreEqual(0, lost.Limit(new(486, 950), horizontal, viewport).Length);
        Assert.AreEqual(0, lost.Limit(new(10, 920), LayoutOrientation.Vertical, viewport).Length);
        screen.Top--;
        foreach (var next in new[] { viewport with { Child = 11 }, viewport with { Parent = 21 },
                     viewport with { DpiScale = 2 }, viewport with { ClientOnScreen = screen } })
            Assert.AreEqual(0, lost.Limit(new(10, 920), horizontal, next).Length);
        var vertical = new TaskbarWindow.LostPaintLimit(viewport, LayoutOrientation.Vertical, new(12, 40));
        Assert.AreEqual(new TaskbarPrimaryRange(20, 40), vertical.Limit(new(20, 92), LayoutOrientation.Vertical, viewport));

        var dir = System.IO.Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Views/Windows");
        string Read(string file) => System.IO.File.ReadAllText(System.IO.Path.Combine(dir, "TaskbarWindow." + file + ".cs"));
        var host = Read("xaml");
        var invalidate = host.Split("private void InvalidateLostPaint()")[1].Split("private ")[0];
        StringAssert.Contains(invalidate, "_lastAppliedPaintRegion = null;");
        StringAssert.Contains(invalidate, "TryGetConfirmedTaskbarViewport");
        StringAssert.Contains(invalidate, "IsVisible && CanPresentCapsule");
        StringAssert.Contains(host, "previousRange = PendingButtonSlot(previousRange, orientation, viewport);");
        StringAssert.Contains(Read("NativePlacement").Split("private void InvalidateNativeTaskbarPlacement()")[1].Split("private ")[0],
            "_lostPaintLimit = null;");
        StringAssert.Contains(Read("NativePlacement").Split("private void RetryUnconfirmedTaskbarPlacement()")[1].Split("private ")[0],
            "_lostPaintLimit = null;");
        StringAssert.Contains(Read("CapsuleMotion").Split("private void ApplyCapsulePaintRegion(")[1].Split("if (!canPresent)")[0],
            "_lostPaintLimit = null;");
    }

    [TestMethod]
    public void Bug1420_AnEightSecondHoldMustNotTreatAHideAsPermissionOrLoseTheLastWake()
    {
        var watch = new TaskbarWindow.ShellBandWatch();
        var dock = new TaskbarDockService.DockBinding(1, 2, 0, 3, 4);
        var other = dock with { Tray = 5 };
        watch.NoteHide(dock, true, EVENT_OBJECT_HIDE, 0);
        Assert.AreEqual(TaskbarWindow.BandChange.Entered, watch.Observe(dock, true));
        watch.NoteHide(other, true, EVENT_OBJECT_CLOAKED, 100);
        watch.NoteHide(dock, true, EVENT_OBJECT_SHOW, 101);
        Assert.IsNull(watch.TakeHide(dock));
        watch.NoteHide(dock, false, EVENT_OBJECT_HIDE, 500);
        watch.NoteHide(dock, false, EVENT_OBJECT_CLOAKED, 512);
        Assert.IsNull(watch.TakeHide(other));
        Assert.AreEqual(("foregroundHide", 500L), watch.TakeHide(dock)!.Value);
        watch.NoteHide(dock, true, EVENT_OBJECT_CLOAKED, 1300);
        watch.NoteHide(dock, true, EVENT_OBJECT_HIDE, 1400);
        Assert.AreEqual(("flyoutCloak", 1300L), watch.TakeHide(dock)!.Value);
        foreach (int delay in new[] { 200, 300, 450, 0 })
        {
            Assert.AreEqual(delay, watch.NextDelay(dock));
            Assert.AreEqual(TaskbarWindow.BandChange.Held, watch.Observe(dock, true));
        }
        watch.NoteHide(dock, false, EVENT_OBJECT_HIDE, 7999);
        Assert.IsNull(watch.TakeHide(dock));
        Assert.IsTrue(watch.Holds(dock));
        Assert.AreEqual(TaskbarWindow.BandChange.Returned, watch.Observe(dock, false));
        Assert.AreEqual(TaskbarWindow.BandChange.Entered, watch.Observe(dock, true));
        watch.NoteHide(dock, false, EVENT_OBJECT_CLOAKED, 8510);
        watch.NoteHide(dock, true, EVENT_OBJECT_HIDE, 8520);
        Assert.AreEqual(("flyoutHide", 8520L), watch.TakeHide(dock)!.Value);
        watch.Reset();
        Assert.IsFalse(watch.Holds(dock));

        var host = System.IO.File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Windows/TaskbarWindow.xaml.cs"));
        var check = host.Split("if (((msg == 0x0047")[1].Split("if (TaskbarHostMessagePolicy.ShouldPreventMouseActivation")[0];
        StringAssert.Contains(check, "_shellBand.Holds(current) ||");
        StringAssert.Contains(check, "QueueDockOrderRepair(current);");
        Assert.IsFalse(check.Contains("!HoldingShell"));
        Assert.IsFalse(check.Contains("HoldForSystemMenu("));
        StringAssert.Contains(host, "_shellBand.NoteHide(closing.Dock, true, eventType,");
        StringAssert.Contains(host, "_shellBand.NoteHide(activeDock, false, eventType,");
    }

    [TestMethod]
    public void Bug1410_ChecksTheRealCoverInPhysicalPixelsAndDoesNotPromoteOverAnotherApp()
    {
        var dock = new TaskbarDockService.DockBinding(1, 2, 0, 3, 4);
        var bounds = new TrayIconBounds(-3819, 2087, -3033, 2150);
        var cover = new TrayIconBounds(-3810, 2092, -3758, 2144);
        foreach (var (window, expected) in new[] { (1, TaskbarWindow.ShellHit.Capsule), (2, TaskbarWindow.ShellHit.Tray),
            (3, TaskbarWindow.ShellHit.Other), (0, TaskbarWindow.ShellHit.Unknown) })
            Assert.AreEqual(expected, TaskbarWindow.SampleShellHit(dock, cover, bounds,
                p => p.X == -3784 && p.Y == 2118 ? window : 0));
        Assert.AreEqual(TaskbarWindow.ShellHit.Unknown, TaskbarWindow.SampleShellHit(dock, default, bounds, _ => 2));
        Assert.AreEqual(TaskbarWindow.ShellHit.Other, TaskbarWindow.SampleShellHit(dock, default, bounds, _ => 3));
        int count = 0;
        Assert.AreEqual(TaskbarWindow.ShellHit.Capsule, TaskbarWindow.SampleShellHit(dock, default, bounds,
            _ => ++count > 1 ? 1 : 3));
        Assert.AreEqual(TaskbarWindow.ShellHit.Capsule, TaskbarWindow.SampleShellHit(dock, new(0, 0, 1, 1), bounds,
            p => bounds.Contains(p.X, p.Y) ? 1 : 2));
        Assert.AreEqual(TaskbarWindow.ShellHit.Unknown, TaskbarWindow.SampleShellHit(dock, cover, default,
            _ => throw new AssertFailedException("The inactive monitor must never be sampled.")));
    }

    [STATestMethod]
    public void Bug1410_LateNativeClipLossMustBeRestoredEvenForAnUnchangedLayout()
    {
        using var tray = TestTrayDocking.VisibleTray("Tray");
        using var child = TestTrayDocking.VisibleTray("Capsule");
        var service = new TaskbarDockService(new DisplayMonitorService());
        Assert.IsTrue(service.DockAndPump(child.Handle, tray.Handle));
        var dock = TaskbarDockService.DockBinding.Capture(child.Handle, tray.Handle);
        var area = new RECT { Left = 6, Top = 4, Right = 298, Bottom = 36 };
        var key = (child.Handle, true, area.Left, area.Top, area.Right, area.Bottom);
        Assert.IsTrue(service.ApplyInputRegion(child.Handle, [area]));
        Assert.IsTrue(TaskbarWindow.MatchesNativePaintRegion(key));
        var queue = new TaskbarWindow.DockOrderQueue();
        var dispatcher = Dispatcher.CurrentDispatcher;
        int calls = 0;
        void OnNativeMove()
        {
            if (queue.Repairing) return;
            queue.Post(dispatcher, dock, DispatcherPriority.Input, current =>
            {
                calls++;
                Assert.IsTrue(queue.Repairing);
                Assert.AreEqual(dock, current);
                Assert.IsFalse(TaskbarWindow.CanReuseCapsuleRegion(key, key, true));
                Assert.IsTrue(service.ApplyInputRegion(current.Child, [area]));
            });
        }
        nint Observe(nint hwnd, int msg, nint wp, nint lp, ref bool handled)
        {
            if (msg == 0x47) OnNativeMove();
            return 0;
        }
        child.AddHook(Observe);
        try
        {
            Assert.IsTrue(service.ApplyInputRegion(child.Handle, []));
            Assert.IsFalse(TaskbarWindow.MatchesNativePaintRegion(key));
            Assert.AreEqual(0, calls);
            var frame = new DispatcherFrame();
            dispatcher.BeginInvoke(() => frame.Continue = false, DispatcherPriority.ContextIdle);
            Dispatcher.PushFrame(frame);
            Assert.AreEqual(1, calls);
            Assert.IsFalse(queue.Repairing);
            Assert.IsTrue(TaskbarWindow.MatchesNativePaintRegion(key));
        }
        finally { child.RemoveHook(Observe); queue.Cancel(); }
    }

    [TestMethod]
    public void Bug1410_VerifiesPlainPressAndReleaseAndDoesNotWaitForAnotherForegroundEvent()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Views/Windows");
        var code = File.ReadAllText(Path.Combine(dir, "TaskbarWindow.xaml.cs"));
        var press = code.Split("internal void ObserveTaskbarPress(")[1].Split("private ")[0];
        Assert.AreEqual(2, press.Split("RecheckAfterShellChange(dock)").Length - 1);
        var recheck = code.Split("private void RecheckAfterShellChange(")[1].Split("private void BeginDockOrderChecks(")[0];
        StringAssert.Contains(recheck, "if (_pressedDock == dock && !HoldingShell) ScheduleShellExitCheck(dock);");
        var wnd = code.Split("private IntPtr WindowProc(")[1].Split("TaskbarHostMessagePolicy.ShouldPreventMouseActivation")[0];
        foreach (var guard in new[] { "0x0047", "IsInputSuspensionMessage(hwnd, msg, wParam)", "!_dockOrderQueue.Repairing", "!_isDragging",
            "!_fullscreenCoversTaskbar", "!_sizeAnimationFrameCallbackActive", "QueueDockOrderRepair(current)" })
            StringAssert.Contains(wnd, guard);
        var verify = code.Split("private void VerifyShellExit(")[1].Split("private void RecheckAfterShellChange(")[0];
        StringAssert.Contains(verify, "ReadShellHit(dock)");
        StringAssert.Contains(verify, "_lastAppliedPaintRegion = null;");
        Assert.IsTrue(verify.IndexOf("_lastAppliedPaintRegion = null;", StringComparison.Ordinal) <
            verify.IndexOf("CalculateAndSetPosition(", StringComparison.Ordinal));
        StringAssert.Contains(verify, "!followUp");
        StringAssert.Contains(verify, "ordered && clipped && !_taskbarButtonsMoved && (inputSuspended || (hit == ShellHit.Tray && !followUp))");
        StringAssert.Contains(verify, "RestoreDockSurfaceInput();");
        StringAssert.Contains(verify, "if (!followUp && hit == ShellHit.Tray && !inputSuspended) _lastAppliedPaintRegion = null;");
        StringAssert.Contains(verify, "RestoreTaskbarInput();");
        var repair = code.Split("private void RepairDockOrderIfCurrent(")[1].Split("private TaskbarDockService.DockBinding? _blockedDock")[0];
        foreach (var guard in new[] { "aligned && HasTransparentInput(dock.Child)", "CanPresentCapsule",
            "MatchesNativePaintRegion(current)", "TaskbarDockService.HasConfirmedOrder(dock)",
            "ReadShellHit(dock) != ShellHit.Other", "RestoreDockSurfaceInput();" })
            StringAssert.Contains(repair, guard);
        var motion = File.ReadAllText(Path.Combine(dir, "TaskbarWindow.CapsuleMotion.cs"));
        StringAssert.Contains(motion, "_nativePlacement.AwaitingRegion is not null");
        var tick = code.Split("private void PositionTimer_Tick(")[1].Split("private ")[0];
        StringAssert.Contains(tick, "HasTransparentInput(active.Child)");
        StringAssert.Contains(tick, "QueueDockOrderRepair(active)");
    }

    [STATestMethod]
    public void Bug1410_LatePassThroughRaisesItsOwnRepairEvenWithNoFurtherPressOrMove()
    {
        using var tray = TestTrayDocking.VisibleTray("Tray");
        using var child = TestTrayDocking.VisibleTray("Capsule");
        var service = new TaskbarDockService(new DisplayMonitorService());
        Assert.IsTrue(service.DockAndPump(child.Handle, tray.Handle));
        var dock = TaskbarDockService.DockBinding.Capture(child.Handle, tray.Handle);
        int style = GetWindowLong(child.Handle, GWL_EXSTYLE) & ~WS_EX_TRANSPARENT;
        SetWindowLong(child.Handle, GWL_EXSTYLE, style);
        var queue = new TaskbarWindow.DockOrderQueue();
        var dispatcher = Dispatcher.CurrentDispatcher;
        int calls = 0;
        nint OnMessage(nint hwnd, int msg, nint wp, nint lp, ref bool handled)
        {
            if (!queue.Repairing && TaskbarWindow.IsInputSuspensionMessage(hwnd, msg, wp))
                queue.Post(dispatcher, dock, DispatcherPriority.Input, current =>
                {
                    calls++;
                    Assert.IsTrue(TaskbarDockService.HasConfirmedOrder(current));
                    SetWindowLong(current.Child, GWL_EXSTYLE, style);
                });
            return 0;
        }
        child.AddHook(OnMessage);
        try
        {
            SetWindowLong(child.Handle, GWL_EXSTYLE, style | WS_EX_TRANSPARENT);
            Assert.AreEqual(0, calls, "No synchronous repair inside a native callback.");
            Assert.IsTrue(TaskbarWindow.IsInputSuspensionMessage(child.Handle, 0x007D, GWL_EXSTYLE));
            Assert.IsFalse(TaskbarWindow.IsInputSuspensionMessage(child.Handle, 0x007C, GWL_EXSTYLE));
            Assert.IsFalse(TaskbarWindow.IsInputSuspensionMessage(child.Handle, 0x007D, GWL_STYLE));
            var frame = new DispatcherFrame();
            dispatcher.BeginInvoke(() => frame.Continue = false, DispatcherPriority.ContextIdle);
            Dispatcher.PushFrame(frame);
            Assert.AreEqual(1, calls, "Restoring input must not enqueue itself.");
            Assert.IsFalse(TaskbarWindow.IsInputSuspensionMessage(child.Handle, 0x007D, GWL_EXSTYLE));
            Assert.AreEqual(style, GetWindowLong(child.Handle, GWL_EXSTYLE));
        }
        finally { child.RemoveHook(OnMessage); queue.Cancel(); }
    }

    [TestMethod]
    [DataRow(4)]
    [DataRow(6)]
    [DataRow(13)]
    public void Bug1409_DesktopPopupWaitsForTheActualTrayBandNotOnlyStart(int observed)
    {
        static bool Read(nint hwnd, out uint band)
        {
            band = (uint)hwnd;
            return hwnd != 42;
        }
        Assert.IsTrue(TaskbarDockService.DetectShellBand(observed, 1, Read));
        Assert.IsTrue(TaskbarDockService.DetectShellBand(observed, 0, Read));
        Assert.IsFalse(TaskbarDockService.DetectShellBand(observed, observed, Read));
        Assert.IsFalse(TaskbarDockService.DetectShellBand(observed, 42, Read));
        Assert.IsFalse(TaskbarDockService.DetectShellBand(0, 1, Read));
        Assert.IsFalse(TaskbarDockService.DetectShellBand(1, 1, Read));
    }

    [STATestMethod]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    [DataRow(false, true)]
    public void Bug1409_NeverUseForeignShellBandForInsertAfter(bool topmost, bool clearNeighbor)
    {
        using var foreign = TestTrayDocking.VisibleTray("Boundary");
        using var tip = TestTrayDocking.VisibleTray("Flyout margin");
        using var tray = TestTrayDocking.VisibleTray("Tray");
        using var child = TestTrayDocking.VisibleTray("Capsule");
        var service = new TaskbarDockService(new DisplayMonitorService());
        Assert.IsTrue(service.DockAndPump(child.Handle, tray.Handle));
        var binding = TaskbarDockService.DockBinding.Capture(child.Handle, tray.Handle);
        Assert.IsTrue(service.ApplyInputRegion(child.Handle, [new RECT { Left = 6, Top = 3, Right = 280, Bottom = 36 }]));
        Assert.IsTrue(SetWindowPos(tip.Handle, 0, -24000, -24100, 0, 0, SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOSIZE));
        var chain = clearNeighbor ? new[] { foreign.Handle, tip.Handle, tray.Handle, child.Handle }
                                  : new[] { foreign.Handle, tray.Handle, child.Handle };
        foreach (var h in chain) Assert.IsTrue(SetWindowPos(h, topmost ? -1 : -2, 0, 0, 0, 0, Preserve));
        for (int i = 1; i < chain.Length; i++)
            Assert.IsTrue(SetWindowPosAfter(chain[i], chain[i - 1], 0, 0, 0, 0, Preserve));
        bool Read(nint hwnd, out uint band)
        {
            band = hwnd == foreign.Handle ? 16u : 1u;
            return true;
        }
        List<nint> requests = [];
        nint Record(nint hwnd, int msg, nint wp, nint lp, ref bool handled)
        {
            if (msg != 0x46) return 0;
            nint anchor = Marshal.ReadIntPtr(lp, IntPtr.Size);
            requests.Add(anchor);
            // The native call can return success and place the popup back below Explorer.
            if (anchor == tip.Handle || anchor == foreign.Handle)
                Marshal.WriteIntPtr(lp, IntPtr.Size, tray.Handle);
            // Windows normalizes TOP(MOST) to 0 or a predecessor before this
            // message. All test windows live in band 1. Simulate the real
            // system band by keeping its window above the desktop group.
            else if (anchor != tray.Handle && anchor != child.Handle)
                Marshal.WriteIntPtr(lp, IntPtr.Size, foreign.Handle);
            return 0;
        }
        child.AddHook(Record);
        bool ok;
        try { ok = TaskbarDockService.AlignIndependentCore(binding, default, false, Read, out _); }
        finally { child.RemoveHook(Record); }
        Assert.IsFalse(requests.Contains(foreign.Handle), "A different system band cannot be an insertion target.");
        Assert.IsTrue(ok, "The last eligible position in the desktop band must remain usable.");
        Assert.AreEqual(foreign.Handle, TaskbarDockService.WindowAbove(child.Handle));
        Assert.AreEqual(clearNeighbor ? 2 : 1, requests.Count);
        Assert.IsTrue(TaskbarDockService.HasConfirmedOrder(binding));
        Assert.IsTrue(TaskbarWindow.MatchesNativePaintRegion((child.Handle, true, 6, 3, 280, 36)));
        Assert.AreNotEqual(child.Handle, GetForegroundWindow());
    }

    [TestMethod]
    public void Bug1409_DoNotWalkPastANeighborThatChangedBandDuringRetry()
    {
        foreach (int transition in new[] { 1, 2 })
        {
            int reads = 0;
            Assert.IsFalse(TaskbarDockService.AlignPastClearWindows(1, 9, true, h => h + 1,
                _ => true, _ => true, _ => throw new AssertFailedException("A new system boundary needs revalidation."),
                outsideBand: h => h == 1 && ++reads >= transition));
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bug1409_BoundaryMustBeConfirmedAgainBeforeCrossingClearNeighbors(bool topmost)
    {
        List<nint> anchors = [];
        int reads = 0;
        bool Run(bool stable, bool overlaps) => TaskbarDockService.AlignPastClearWindows(1, 9, topmost,
            h => h + 1, _ => true, h => !overlaps && h == 1, h => { anchors.Add(h); return 0; },
            _ => true, h => h == 2 && (++reads == 1 || stable));
        Assert.IsFalse(Run(false, false));
        Assert.IsFalse(Run(true, true));
        Assert.AreEqual(0, anchors.Count);
        Assert.IsTrue(Run(true, false));
        Assert.AreEqual(topmost ? (nint)(-1) : 0, anchors.Single());
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bug1409_WhenFlyoutReturnsToDesktopItMustStayAboveTheCapsule(bool topmost)
    {
        using var flyout = TestTrayDocking.VisibleTray("Closing overlay");
        using var tray = TestTrayDocking.VisibleTray("Tray");
        using var child = TestTrayDocking.VisibleTray("Capsule");
        var service = new TaskbarDockService(new DisplayMonitorService());
        Assert.IsTrue(service.DockAndPump(child.Handle, tray.Handle));
        var binding = TaskbarDockService.DockBinding.Capture(child.Handle, tray.Handle);
        foreach (var window in new[] { flyout, tray, child })
            Assert.IsTrue(SetWindowPos(window.Handle, topmost ? -1 : -2, 0, 0, 0, 0, Preserve));
        Assert.IsTrue(SetWindowPosAfter(tray.Handle, flyout.Handle, 0, 0, 0, 0, Preserve));
        Assert.IsTrue(SetWindowPosAfter(child.Handle, tray.Handle, 0, 0, 0, 0, Preserve));
        int reads = 0;
        bool Read(nint hwnd, out uint band)
        {
            // The immediate neighbor changes from protected to ordinary between
            // the initial scan and validating the target for a native write.
            band = hwnd == flyout.Handle && ++reads <= 2 ? 6u : 1u;
            return true;
        }
        List<nint> requests = [];
        nint Observe(nint hwnd, int msg, nint wp, nint lp, ref bool handled)
        {
            if (msg == 0x46) requests.Add(Marshal.ReadIntPtr(lp, IntPtr.Size));
            return 0;
        }
        child.AddHook(Observe);
        try { Assert.IsTrue(TaskbarDockService.AlignIndependentCore(binding, default, false, Read, out _)); }
        finally { child.RemoveHook(Observe); }
        Assert.IsTrue(reads >= 3);
        Assert.AreEqual(flyout.Handle, requests.Single());
        Assert.AreEqual(flyout.Handle, TaskbarDockService.WindowAbove(child.Handle));
        Assert.AreEqual(child.Handle, TaskbarDockService.WindowAbove(tray.Handle));
        Assert.AreNotEqual(child.Handle, GetForegroundWindow());
    }

    [STATestMethod]
    public void Bug1409_MoveOnlyResultIsNotProofOfOrder()
    {
        using var tray = TestTrayDocking.VisibleTray("Tray", 800, 52);
        using var child = TestTrayDocking.VisibleTray("Capsule", 120, 24);
        var service = new TaskbarDockService(new DisplayMonitorService());
        Assert.IsTrue(service.DockAndPump(child.Handle, tray.Handle));
        var dock = TaskbarDockService.DockBinding.Capture(child.Handle, tray.Handle);
        Assert.IsTrue(service.TryGetTaskbarRect(tray.Handle, out var area));
        Assert.IsTrue(SetWindowPos(tray.Handle, -1, 0, 0, 0, 0, Preserve));
        Assert.IsTrue(SetWindowPos(child.Handle, -2, 0, 0, 0, 0, Preserve));
        bool denied = true;
        var placement = new TaskbarWindow.NativePlacement
        {
            Align = (b, r, move) => denied
                ? move && SetWindowPos(b.Child, 0, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, SWP_NOZORDER | SWP_NOACTIVATE)
                : TaskbarDockService.AlignIndependent(b, r, move)
        };
        double scale = service.GetTaskbarDpiScale(tray.Handle);
        Assert.IsFalse(placement.TryMeasure(service, dock, area, scale, null, out _, out _));
        Assert.AreEqual(dock, placement.AwaitingOrder);
        denied = false;
        Assert.IsTrue(placement.TryMeasure(service, dock, area, scale, null, out _, out bool deferred));
        Assert.IsFalse(deferred);
        Assert.IsNull(placement.AwaitingOrder);
        Assert.IsTrue(TaskbarDockService.HasConfirmedOrder(dock));
    }
}
