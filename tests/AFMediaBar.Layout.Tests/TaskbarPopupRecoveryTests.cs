using System.IO;
using System.Windows;
using System.Windows.Threading;
using AFMediaBar.Views.Windows;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Interop;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>独立停靠的点击与弹窗时序。 / Independent dock timing and popup coverage.</summary>
[TestClass]
public sealed class TaskbarPopupRecoveryTests
{
    [TestMethod]
    public void Bug1396_StartExitIsStillObservedWhenSettingsHasNoExternalWatch()
    {
        var dock = new TaskbarDockService.DockBinding(1, 2, 0, 3, 4);
        var pending = new TaskbarWindow.ClosingFlyout(5, 6, 7, dock, 100);
        Assert.IsTrue(pending.KeepUntilHidden(dock.Tray, dock, 160));
        Assert.IsTrue(pending.KeepUntilHidden(0, dock, 200), "Melos settings owns the foreground.");
        Assert.IsTrue(pending.Matches(7, NativeMethods.EVENT_OBJECT_CLOAKED, 5, 0, 0, dock, 640));
        Assert.IsFalse(pending.KeepUntilHidden(5, dock, 200), "Menu reopened.");
        Assert.IsFalse(pending.KeepUntilHidden(0, dock with { Tray = 8 }, 200));
        Assert.IsFalse(pending.KeepUntilHidden(0, dock, 2100));
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Windows/TaskbarWindow.xaml.cs"));
        StringAssert.Contains(source, "if (!detaching && hwnd != _watchedForeground");
        StringAssert.Contains(source, "WatchForegroundBounds(IntPtr.Zero, 0, detaching: true)");
    }

    [TestMethod]
    public void Bug1387_FlyoutMayFinishHidingAfterFocusAndTheSixRechecks()
    {
        var dock = new TaskbarDockService.DockBinding(1, 2, 0, 3, 4);
        var closing = new TaskbarWindow.ClosingFlyout(5, 6, 7, dock, 100);
        const uint hide = NativeMethods.EVENT_OBJECT_HIDE, cloak = NativeMethods.EVENT_OBJECT_CLOAKED;
        Assert.IsTrue(closing.Matches(6, hide, 5, 0, 0, dock, 525));
        Assert.IsTrue(closing.Matches(7, cloak, 5, 0, 0, dock, 1200));
        Assert.IsFalse(closing.Matches(6, cloak, 5, 0, 0, dock, 525));
        Assert.IsFalse(closing.Matches(7, cloak, 5, 0, 0, dock, 2100));
        Assert.IsFalse(closing.Matches(6, hide, 5, 0, 0, dock with { Tray = 8 }, 525));
        Assert.IsFalse(closing.Matches(6, hide, 8, 0, 0, dock, 525));
        Assert.IsFalse(closing.Matches(6, hide, 5, -4, 0, dock, 525));
        Assert.IsFalse(closing.Matches(6, hide, 5, 0, 1, dock, 525));

        var host = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Windows/TaskbarWindow.xaml.cs"));
        var watch = host.Split("private void WatchForegroundBounds(")[1].Split("private readonly DispatcherTimer")[0];
        StringAssert.Contains(watch, "TaskbarOverlayOwnerPolicy.IsShellOwned(");
        StringAssert.Contains(watch, "_foregroundHideHook = _foregroundCloakHook = 0;");
        StringAssert.Contains(host, "RecheckAfterShellChange(closing.Dock);");
        var afterShell = host.Split("private void RecheckAfterShellChange(")[1].Split("private void BeginDockOrderChecks(")[0];
        StringAssert.Contains(afterShell, "_wakeAfterShellChange = dock;");
        Assert.IsFalse(afterShell.Contains("_occupiedAreaService."));
        var repair = host.Split("private void RepairDockOrderIfCurrent(")[1].Split("private ")[0];
        StringAssert.Contains(repair, "if (wake && _blockedDock != dock) _occupiedAreaService.WakeAfterShellChange(dock.Tray, _shellProbeCheck);");
        StringAssert.Contains(repair, "if (wake) _wakeAfterShellChange = null;");
        StringAssert.Contains(afterShell, "BeginDockOrderChecks(dock);");
        StringAssert.Contains(host, "UnhookWinEvent(closing.Hide)");
        StringAssert.Contains(host, "UnhookWinEvent(closing.Cloak)");
        StringAssert.Contains(host.Split("private void UnregisterTaskbarLocationHook()")[1].Split("private ")[0],
            "StopClosingFlyoutWatch();");
    }

    [TestMethod]
    public void Bug1401_VisibleButBlockedTrayRechecksAfterConfirmedOrderNotJustForeground()
    {
        var host = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Windows/TaskbarWindow.xaml.cs"));
        var repair = host.Split("private void RepairDockOrderIfCurrent(")[1].Split("private ")[0];
        StringAssert.Contains(repair, "else if (_blockedDock == dock || (wake && _nativePlacement.AwaitingOrder == dock))");
        var measure = host.Split("private void CalculateAndSetPosition(")[1].Split("private void UpdateRegionRecovery")[0];
        StringAssert.Contains(measure, "if (_dockOrderDeferred)");
        StringAssert.Contains(measure, "else if (_blockedDock == dock)");
        StringAssert.Contains(measure, "ScheduleShellExitCheck(dock, restored: true);");
        var timer = host.Split("private void VerifyShellExit(")[1].Split("private void RecheckAfterShellChange(")[0];
        StringAssert.Contains(timer, "_shellExitCheck.Stop();");
        StringAssert.Contains(timer, "TaskbarDockService.HasConfirmedOrder(dock)");
        StringAssert.Contains(timer, "MatchesNativePaintRegion(region)");
        StringAssert.Contains(timer, "_fullscreenCoversTaskbar");
        Assert.IsFalse(timer.Contains(".Start();"));
        var report = host.Split("private void ReportDockOrderBlock(")[1].Split("private void ReportDockRecovery(")[0];
        Assert.IsTrue(report.IndexOf("_blockedDock = dock;", StringComparison.Ordinal) <
            report.IndexOf("if (now < _nextDockOrderReport)", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Bug1378_OnlyAnotherThreadOnTheCurrentDesktopHookCanSupplementTheTrayHook()
    {
        var dock = new TaskbarDockService.DockBinding(1, 2, 0, 3, 4);
        bool Accept(nint hook, nint active, uint thread, TaskbarDockService.DockBinding? pressed) =>
            TaskbarHostMessagePolicy.IsCrossThreadDockReorder(hook, active, thread, pressed, dock);

        Assert.IsTrue(Accept(11, 11, 7, dock));
        Assert.IsFalse(Accept(11, 11, dock.ThreadId, dock), "The permanent hook already handles this thread.");
        Assert.IsFalse(Accept(11, 11, 0, dock));
        Assert.IsFalse(Accept(0, 0, 7, dock));
        Assert.IsFalse(Accept(11, 0, 7, dock));
        Assert.IsFalse(Accept(11, 12, 7, dock));
        Assert.IsFalse(Accept(11, 11, 7, null));
        Assert.IsFalse(Accept(11, 11, 7, dock with { Tray = 5 }));
        Assert.IsFalse(Accept(11, 11, 7, dock with { ThreadId = 5 }));
        Assert.IsFalse(Accept(11, 11, 7, dock with { Child = 5 }));
    }

    [TestMethod]
    public void Bug1378_DesktopReordersCannotExtendTheHookOrScheduleButtonLayout()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Windows/TaskbarWindow.xaml.cs"));
        var begin = source.Split("private void BeginDockOrderChecks(")[1].Split("private void StopDockReorderHook(")[0];
        StringAssert.Contains(begin, "_dockReorderHook == IntPtr.Zero");
        StringAssert.Contains(begin, "SetWinEventHook(EVENT_OBJECT_REORDER, EVENT_OBJECT_REORDER,");
        StringAssert.Contains(begin, "_taskbarLocationCallback, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS");
        var callback = source.Split("TaskbarHostMessagePolicy.IsDesktopReorder(")[1]
            .Split("TaskbarHostMessagePolicy.IsDockOrderEvent(")[0];
        StringAssert.Contains(callback, "IsCrossThreadDockReorder(hook, _dockReorderHook, eventThread, _pressedDock, current)");
        StringAssert.Contains(callback, "QueueDockOrderRepair(current)");
        StringAssert.Contains(callback, "hook != _taskbarLocationHook) return;");
        Assert.IsFalse(callback.Contains("BeginDockOrderChecks("));
        var stop = source.Split("private void StopDockReorderHook(")[1].Split("private void StopDockFrameChecks(")[0];
        StringAssert.Contains(stop, "_dockReorderHook = IntPtr.Zero;");
        StringAssert.Contains(stop, "UnhookWinEvent(hook)");
        foreach (var method in new[] { "RecheckAfterTaskbarPress", "UnregisterTaskbarLocationHook" })
            StringAssert.Contains(source.Split($"private void {method}(")[1].Split("private ")[0], "StopDockReorderHook();");
    }

    [STATestMethod]
    public void Bug1377_PressPromotesPendingRepairAndCancelsStaleBindingBeforeRender()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var queue = new TaskbarWindow.DockOrderQueue();
        var dock = new TaskbarDockService.DockBinding(1, 2, 0, 3, 4);
        List<nint> order = [];
        void Marker() => dispatcher.BeginInvoke(() => order.Add(0), DispatcherPriority.Loaded);
        void Pump()
        {
            var frame = new DispatcherFrame();
            dispatcher.BeginInvoke(() => frame.Continue = false, DispatcherPriority.ContextIdle);
            Dispatcher.PushFrame(frame);
        }
        void Repair(TaskbarDockService.DockBinding binding) => order.Add(binding.Tray);
        queue.Post(dispatcher, dock, DispatcherPriority.Input, Repair);
        Marker();
        queue.Post(dispatcher, dock, DispatcherPriority.Render, Repair);
        queue.Post(dispatcher, dock, DispatcherPriority.Input, Repair);
        Assert.AreEqual(0, order.Count);
        Pump();
        CollectionAssert.AreEqual(new nint[] { 2, 0 }, order);
        order.Clear();
        queue.Post(dispatcher, dock, DispatcherPriority.Render, Repair);
        queue.Post(dispatcher, dock with { Tray = 5 }, DispatcherPriority.Input, Repair);
        Marker();
        Pump();
        CollectionAssert.AreEqual(new nint[] { 0, 5 }, order);
        order.Clear();
        queue.Post(dispatcher, dock, DispatcherPriority.Render, Repair);
        queue.Cancel();
        Pump();
        Assert.AreEqual(0, order.Count);
    }

    [TestMethod]
    public void Bug1377_OnlyTheMatchingPressRearmsTheEarlyFrameWindow()
    {
        var watch = new NativeMouseInputMonitor.TaskbarRelease(4, (_, _) => { });
        Assert.IsTrue(watch.Matches(9));
        Assert.IsFalse(watch.Matches(8));
        Assert.IsFalse(watch.Matches(11));
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Classes/Services/Input/NativeMouseInputMonitor.cs"));
        var up = source.Split("case NativeMethods.WM_LBUTTONUP:")[1].Split("case NativeMethods.WM_RBUTTONDOWN:")[0];
        StringAssert.Contains(up, "watch.Matches(held)");
        StringAssert.Contains(up, "LastLeftButtonPressId == watch.PressId");
        int post = up.IndexOf("Post(", StringComparison.Ordinal);
        Assert.IsTrue(post >= 0 && post < up.IndexOf("watch.Notify(", StringComparison.Ordinal));
        StringAssert.Contains(source, "new NativeMouseButtonEventArgs(screenX, screenY) { PressId = pressId }");
        StringAssert.Contains(source, "if (!watch.Matches(state)) return;");
        Assert.IsFalse(up.Contains("LeftButtonPressed"));
        Assert.IsFalse(up.Contains("SetWindowPos"));

        // Replay both observed re-raises relative to foreground change, not trace origin.
        foreach (int hz in new[] { 90, 120, 144, 165, 240 })
        foreach (double raisedAt in new[] { 326.82 - 304.34, 338.18 - 304.34 })
        {
            double frame = 1000d / hz;
            Assert.IsTrue(Enumerable.Range(0, TaskbarHostMessagePolicy.DockFrameLimit)
                .Select(index => index * frame)
                .Any(time => time >= raisedAt && time < TaskbarHostMessagePolicy.DockFrameWindowMs && time < raisedAt + frame));
        }
    }

    [TestMethod]
    public void Bug984_ReinstallTheMouseHookOnceWhenDesktopInteractionResumes()
    {
        bool inactive = false;
        Assert.IsFalse(NativeMouseInputMonitor.NeedsHookRefresh(ref inactive, false));
        Assert.IsFalse(NativeMouseInputMonitor.NeedsHookRefresh(ref inactive, true));
        Assert.IsFalse(NativeMouseInputMonitor.NeedsHookRefresh(ref inactive, true));
        Assert.IsTrue(NativeMouseInputMonitor.NeedsHookRefresh(ref inactive, false));
        Assert.IsFalse(NativeMouseInputMonitor.NeedsHookRefresh(ref inactive, false));
    }

    [TestMethod]
    public void Bug1385_InvisibleRunIsBoundedAndCannotJumpOverOpeningMenu()
    {
        const int menu = 18;
        var attempts = new List<nint>();
        bool Run(int opening, int limit = menu)
        {
            bool walked = false;
            return TaskbarDockService.AlignPastClearWindows(1, 100, true,
                h =>
                {
                    if (h == 17) walked = true;
                    return h + 1;
                }, _ => true,
                h => h < limit && !(walked && h == opening),
                h => { attempts.Add(h); return 0; }, h => h < limit);
        }

        Assert.IsTrue(Run(0));
        CollectionAssert.AreEqual(new nint[] { menu }, attempts, "Stay below the first visible menu.");
        attempts.Clear();
        Assert.IsFalse(Run(3), "An earlier window now covers the tray. Do not promote.");
        Assert.IsFalse(Run(17), "The last hidden window opened during revalidation.");
        Assert.IsFalse(Run(0, 80), "An unbounded invisible chain must not stall the UI.");
        Assert.AreEqual(0, attempts.Count);
    }

    [TestMethod]
    public void Bug1378_ASecondDenialMustNotJumpOverAnExpandingMenu()
    {
        bool expanded = false;
        var attempts = new List<nint>();
        Assert.IsFalse(TaskbarDockService.AlignPastClearWindows(1, 9, true,
            h => h == 2 ? 0 : h + 1, _ => true, h => h != 1 || !expanded,
            h => { attempts.Add(h); expanded = true; return 5; }));
        CollectionAssert.AreEqual(new nint[] { 2 }, attempts);
    }

    [TestMethod]
    public void Bug981_OnlyClearRejectedWindowsCanBeSkippedBeforeDocking()
    {
        List<nint> attempts = [];
        bool Run(int blocked, int error = 5) => TaskbarDockService.AlignPastClearWindows(1, 9, true,
            h => h == 3 ? 0 : h + 1, _ => true, h => h != blocked,
            h => { attempts.Add(h); return h == -1 ? 0 : error; });
        Assert.IsTrue(Run(0));
        CollectionAssert.AreEqual(new nint[] { 2, 3, -1 }, attempts);
        attempts.Clear();
        Assert.IsFalse(Run(2));
        CollectionAssert.AreEqual(new nint[] { 2 }, attempts);
        attempts.Clear();
        Assert.IsFalse(Run(0, 1400));
        CollectionAssert.AreEqual(new nint[] { 2 }, attempts);
        Assert.IsFalse(TaskbarDockService.AlignPastClearWindows(1, 9, true,
            h => h, _ => true, _ => true, _ => throw new AssertFailedException("loop")));
        int count = 0;
        Assert.IsFalse(TaskbarDockService.AlignPastClearWindows(1, 99, true,
            h => h + 1, _ => true, _ => true, _ => { count++; return 5; }));
        Assert.AreEqual(6, count);
    }

    [TestMethod]
    public void Bug983_LogicalPressedButtonAndShiftWheelMapToPhysicalInput()
    {
        Assert.AreEqual(1, NativeMouseInputMonitor.PhysicalButton(1, false));
        Assert.AreEqual(2, NativeMouseInputMonitor.PhysicalButton(1, true));
        Assert.AreEqual(1, NativeMouseInputMonitor.PhysicalButton(2, true));
        Assert.AreEqual(2, NativeMouseInputMonitor.PhysicalButton(2, false));
        foreach (int delta in new[] { -120, 120, -7, 7 })
        {
            uint data = unchecked((uint)(delta << 16));
            Assert.AreEqual(delta, NativeMouseInputMonitor.TrayDelta(NativeMethods.WM_MOUSEWHEEL, data));
            Assert.AreEqual(-delta, NativeMouseInputMonitor.TrayDelta(NativeMethods.WM_MOUSEHWHEEL, data));
        }
    }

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
    public void Bug1391_LeftControllerKeepsOnlyDocksCoveredByThePlayerHidden()
    {
        Rect left = new(-2560, -320, 2560, 1440);
        Rect right = new(0, 0, 1920, 1080);
        Rect both = Rect.Union(left, right);
        Rect controls = new(-1800, 950, 720, 60);
        Assert.IsTrue(left.Contains(controls));
        Assert.IsFalse(FullscreenSuspensionPolicy.CoversDisplay(controls, Rect.Empty, left, left, false, false));

        foreach (var (frame, client, rightVisible) in new[]
        {
            (both, Rect.Empty, false), (both, both, false),
            (left, Rect.Empty, true), (both, left, true)
        })
        {
            Assert.IsTrue(FullscreenSuspensionPolicy.CoversDisplay(frame, client, left, left, !client.IsEmpty, false));
            var content = FullscreenSuspensionPolicy.ContentBounds(frame, client);
            Assert.IsFalse(FullscreenSuspensionPolicy.IsUncoveredTaskbar(content, left));
            Assert.AreEqual(rightVisible, FullscreenSuspensionPolicy.IsUncoveredTaskbar(content, right));
        }

        var root = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar");
        var service = File.ReadAllText(Path.Combine(root, "Classes/Services/Display/DisplayMonitorService.cs"));
        var taskbar = File.ReadAllText(Path.Combine(root, "Views/Windows/TaskbarWindow.xaml.cs"));
        StringAssert.Contains(service, "ownerContent = FullscreenSuspensionPolicy.ContentBounds(Physical(bounds), client)");
        StringAssert.Contains(taskbar, "frame = ownerContent;");
    }

    [TestMethod]
    public void Bug1365_FlyoutCloakingAndEarlyFrameChecksHaveBoundedLifetimes()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Windows/TaskbarWindow.xaml.cs"));
        StringAssert.Contains(source, "SetWinEventHook(EVENT_OBJECT_CLOAKED, EVENT_OBJECT_CLOAKED,");
        StringAssert.Contains(source, "UnhookWinEvent(_foregroundCloakHook)");
        StringAssert.Contains(source, "EVENT_OBJECT_HIDE or EVENT_OBJECT_CLOAKED && hwnd == _watchedForeground");
        var checks = source.Split("private void BeginDockOrderChecks(")[1].Split("private static bool IsTaskbarLayoutChild(")[0];
        StringAssert.Contains(checks, "if (_dockFramesLeft == 0) CompositionTarget.Rendering += CheckDockBeforeRender");
        StringAssert.Contains(checks, "_dockFramesLeft = TaskbarHostMessagePolicy.DockFrameLimit");
        Assert.AreEqual(12, TaskbarHostMessagePolicy.DockFrameLimit);
        Assert.AreEqual(48, TaskbarHostMessagePolicy.DockFrameWindowMs);
        StringAssert.Contains(source, "_mouseInputMonitor.WatchTaskbarRelease(press.PressId,");
        StringAssert.Contains(checks, "(_pressedDock != dock && !CanRecheckDock(dock))");
        var repair = checks.Split("private void RepairDockOrderIfCurrent(")[1];
        var beforeHide = repair.Split("if (!IsWindowVisible(dock.Child))")[0];
        StringAssert.Contains(beforeHide, "!MatchesNativePaintRegion(clip)");
        StringAssert.Contains(beforeHide, "ApplyMediaBarVisibility(verifyNative: true)");
        StringAssert.Contains(repair, "if (allowReveal && CanRecheckDock(dock)");
        Assert.IsFalse(repair.Contains("_pressedDock"));
        StringAssert.Contains(source, "_dockOrderQueue.Cancel()");
        StringAssert.Contains(checks, "Environment.TickCount64 >= _dockFrameDeadline");
        StringAssert.Contains(checks, "CompositionTarget.Rendering -= CheckDockBeforeRender");
        StringAssert.Contains(checks, "RepairDockOrderIfCurrent(dock, allowReveal: false)");
        StringAssert.Contains(checks, "if (allowReveal) ApplyMediaBarVisibility(verifyNative: true)");
        StringAssert.Contains(checks, "_fullscreenCoversTaskbar || IsBackgroundPruned");
        StringAssert.Contains(source.Split("private void UnregisterTaskbarLocationHook(")[1], "StopDockFrameChecks()");
    }

    [TestMethod]
    public void Bug833_RepairsStayAsynchronousAndPopupCoverageDoesNotPromoteGameMode()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Views/Windows/TaskbarWindow.xaml.cs");
        var source = File.ReadAllText(path);
        var checks = source.Split("private void BeginDockOrderChecks(")[1].Split("private static bool IsTaskbarLayoutChild(")[0];
        StringAssert.Contains(checks, "TaskbarHostMessagePolicy.DockOrderDelay(_remainingDockPressChecks)");
        StringAssert.Contains(checks, "_pressedDock == dock ? DispatcherPriority.Render : DispatcherPriority.Input");
        StringAssert.Contains(checks, "dispatcher.BeginInvoke");
        Assert.IsFalse(checks.Contains("SetParent("));
        Assert.IsFalse(checks.Contains("SetForegroundWindow("));
        StringAssert.Contains(source, "DisplayMonitorService.TryGetFullscreenOwner(");
        var service = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Classes/Services/Display/DisplayMonitorService.cs"));
        StringAssert.Contains(service, "DisplayMonitorService.CoversDisplay(owner,");
        StringAssert.Contains(service, "TryGetFullscreenOwner(foreground,");
        StringAssert.Contains(service, "QUNS_RUNNING_D3D_FULL_SCREEN");
        var main = File.ReadAllText(Path.Combine(Path.GetDirectoryName(path)!, "MainWindow.xaml.cs"));
        Assert.AreEqual(2, main.Split("DisplayMonitorService.TryGetFullscreenOwner(").Length - 1);
        StringAssert.Contains(source, "WatchForegroundBounds(watch, foregroundThread)");
        StringAssert.Contains(source, "SyncGameCapsule(suspended && watch == hwnd");
    }
}
