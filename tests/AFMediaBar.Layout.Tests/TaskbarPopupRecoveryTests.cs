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
        StringAssert.Contains(checks, "(!IsVisible && _pressedDock != dock && _nativePlacement.AwaitingOrder != dock)");
        var repair = checks.Split("private void RepairDockOrderIfCurrent(")[1];
        var beforeHide = repair.Split("if (!IsWindowVisible(dock.Child))")[0];
        StringAssert.Contains(beforeHide, "!MatchesNativePaintRegion(clip)");
        StringAssert.Contains(beforeHide, "ApplyMediaBarVisibility(verifyNative: true)");
        StringAssert.Contains(repair, "if (allowReveal && _nativePlacement.AwaitingOrder == dock");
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
