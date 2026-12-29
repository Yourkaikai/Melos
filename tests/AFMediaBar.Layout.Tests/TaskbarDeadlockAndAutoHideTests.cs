using System.IO;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 覆盖 Win11 任务栏跨进程死锁防护（非阻塞 SetWindowRgn、异步面板/会话派发、WM_CANCELMODE/WM_MOUSEACTIVATE、拖动节流）
/// 以及自动隐藏任务栏客户区 (0,0) 锚定与防提前结算不变量。
/// Unit tests for Win11 taskbar cross-process deadlock prevention (non-blocking SetWindowRgn, async panel/session dispatch,
/// WM_CANCELMODE/WM_MOUSEACTIVATE, drag throttling) and auto-hide taskbar client-(0,0) anchoring and anti-premature-settle invariants.
/// </summary>
[TestClass]
public sealed class TaskbarDeadlockAndAutoHideTests
{
    [TestMethod]
    public void Bug961_CornerEligibilityStaysFixedAtCriticalWidths()
    {
        static double Footprint(double h) =>
            TaskbarRestMetrics.HorizontalLeadingInset(h, true) + TaskbarRestMetrics.ResolveTaskbarDiscSize(h);
        foreach (double dpi in new[] { 1, 1.25, 2.25 })
        foreach (double available in new[] { 32, 40, 48 })
        {
            double target = Footprint(Math.Min(45, available));
            double normal = TaskbarRestMetrics.CornerMinimum(133 + Footprint(26), Footprint(26), available);
            double corner = TaskbarRestMetrics.CornerMinimum(133 + target, target, available);
            Assert.AreEqual(133 + target, normal);
            Assert.AreEqual(normal, corner);
            Assert.AreEqual(133d, TaskbarRestMetrics.CornerMinimum(133, 0, available));
            for (int width = 130; width <= 430; width++)
                Assert.AreEqual(TaskbarWindow.FreeCorner(new(0, width), dpi, normal),
                    TaskbarWindow.FreeCorner(new(0, width), dpi, corner));
        }
    }

    [TestMethod]
    public void Bug962_HoverAndLongLyricsFitInsideOneAutomaticAnchor()
    {
        TaskbarPrimaryRange[] ranges = [new(6, 341), new(1470, 1835)];
        foreach (int request in new[] { 328, 351, 328, 800, 351, 328 })
        {
            int required = TaskbarAutoPositionPolicy.AnchorBudget(TaskbarBarPosition.Auto, true, request, 173, 328, 1);
            var side = TaskbarAutoPositionPolicy.Resolve(TaskbarEdge.Bottom, true, ranges, required, 1920);
            Assert.AreEqual(TaskbarBarPosition.Start, side);
            Assert.AreEqual(ranges[0], TaskbarFreeRangeCalculator.Select(ranges, side, required));
        }
        Assert.AreEqual(351, TaskbarAutoPositionPolicy.AnchorBudget(TaskbarBarPosition.End, true, 351, 180, 328, 1));
        Assert.AreEqual(351, TaskbarAutoPositionPolicy.AnchorBudget(TaskbarBarPosition.Auto, false, 351, 180, 328, 1));
        Assert.AreEqual(360, TaskbarAutoPositionPolicy.AnchorBudget(TaskbarBarPosition.Auto, true, 800, 360, 328, 1));
    }

    [TestMethod]
    public void Bug963_ShellAutoHideDoesNotDismissIndependentMenus()
    {
        var host = File.ReadAllText(Path.Combine(ResolveRepositoryRoot(), "src/AFMediaBar/Views/Windows/TaskbarWindow.xaml.cs"));
        var motion = host.Split("private void ApplyTaskbarPresentationState(")[1].Split("\n    private ")[0];
        StringAssert.Contains(motion, "SuspendTaskbarInput();");
        Assert.IsFalse(motion.Contains("_compactFlyout?.Dismiss()"));
        Assert.IsFalse(motion.Contains("PlayerMenu.IsOpen = false"));
    }

    [TestMethod]
    public void Bug695_ForegroundAndF11DriveVisibilityWithoutWaitingForThePollingTick()
    {
        var host = File.ReadAllText(Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar", "Views", "Windows", "TaskbarWindow.xaml.cs"));
        StringAssert.Contains(host, "SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND,");
        StringAssert.Contains(host, "SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE,");
        StringAssert.Contains(host, "UnhookWinEvent(_foregroundBoundsHook)");
        StringAssert.Contains(host, "_fullscreenProbeTimer.Interval = FullscreenChangeDelay");
        StringAssert.Contains(host, "_fullscreenCoversTaskbar) == TaskbarHostVisibility.Visible");
        var update = host[host.IndexOf("private void SetFullscreenGameFocused(", StringComparison.Ordinal)..
            host.IndexOf("protected override void OnClosed(", StringComparison.Ordinal)];
        StringAssert.Contains(update, "focused && !gameOnOtherMonitor");
        StringAssert.Contains(update, "_fullscreenGameFocused == focused && !coverageChanged");
        StringAssert.Contains(update, "ApplyMediaBarVisibility()");
        StringAssert.Contains(update, "UpdatePosition()");
        Assert.IsFalse(update.Contains("FullscreenCapsuleEnabled", StringComparison.Ordinal));
        Assert.IsFalse(update.Contains("_fullscreenProbeTimer.Stop", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Bug635_GameCapsuleSecondaryCardAndNotificationsShareShellExclusion()
    {
        string app = Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar");
        string windows = Path.Combine(app, "Views", "Windows");
        string taskbar = File.ReadAllText(Path.Combine(windows, "TaskbarWindow.xaml.cs"));
        string main = File.ReadAllText(Path.Combine(windows, "MainWindow.xaml.cs"));
        string display = File.ReadAllText(Path.Combine(app, "Classes", "Services", "Display", "DisplayMonitorService.cs"));
        var probe = taskbar[taskbar.IndexOf("private void ProbeFullscreenForeground()", StringComparison.Ordinal)..
            taskbar.IndexOf("SyncGameCapsule(suspended", StringComparison.Ordinal)];
        StringAssert.Contains(probe, "!DisplayMonitorService.IsShellSurface(className, processId, out processName)");
        StringAssert.Contains(display, "return FullscreenSuspensionPolicy.IsShellSurface(windowClass, processName);");
        foreach (var name in new[] { "IsForegroundFullscreenAppActive", "IsPrimaryMonitorFullscreenActive" })
        {
            int start = main.IndexOf("bool " + name + "()", StringComparison.Ordinal);
            string path = main[start..main.IndexOf("catch", start, StringComparison.Ordinal)];
            StringAssert.Contains(path, "!DisplayMonitorService.IsShellSurface(className, processId)");
        }
        StringAssert.Contains(display, "!IsShellSurface(");
        Assert.IsFalse(DisplayMonitorService.IsShellSurface("Windows.UI.Core.CoreWindow", Environment.ProcessId));
        Assert.IsFalse(DisplayMonitorService.IsShellSurface("UnrealWindow", 0));
        Assert.IsTrue(DisplayMonitorService.IsShellSurface("Progman", 0));
    }

    [TestMethod]
    public void Bug605_HoverRequiresAFreshHostAndTheOriginalDwell()
    {
        var source = File.ReadAllText(Path.Combine(ResolveRepositoryRoot(),
            "src", "AFMediaBar", "Views", "Windows", "TaskbarWindow.CardPull.cs"));
        int begin = source.IndexOf("ScheduleCardPhase(CardPhase.Peeking,", StringComparison.Ordinal);
        int ready = source.IndexOf("await CheckPanelHostAsync()", begin, StringComparison.Ordinal);
        int show = source.IndexOf("ShowCardPeek();", ready, StringComparison.Ordinal);
        StringAssert.Contains(source[begin..ready], "++_peekRequest");
        StringAssert.Contains(source[ready..show], "request != _peekRequest || _cardPhase != CardPhase.Peeking");
        StringAssert.Contains(source[ready..show], "!ready || !CanShowCardPeek || !OverTrackText");
        StringAssert.Contains(source[ready..show], "HasOpenPanel?.Invoke() == true");
        StringAssert.Contains(source[show..], "Taskbar.PreviewShow");
    }

    [TestMethod]
    public void Bug1389_CornerSizingReclaimsOnlyTheLeftInsetAndStopsBeforeStart()
    {
        foreach (double dpi in new[] { 1d, 1.25, 1.75, 2d, 2.25 })
        {
            int edge = TaskbarWindow.ResolveEdgePaddingPixels(dpi);
            var slot = new TaskbarPrimaryRange(edge, 890);
            var fit = TaskbarWindow.ResolveCornerRange(slot, dpi, 168, out bool corner);
            Assert.IsTrue(corner);
            Assert.AreEqual(new TaskbarPrimaryRange(0, slot.End), fit);
            Assert.AreEqual(edge, fit.Length - slot.Length);
            Assert.AreEqual(slot, TaskbarWindow.ResolveCornerRange(slot, dpi, null, out corner));
            Assert.IsFalse(corner);
            foreach (var blocked in new TaskbarPrimaryRange[]
                     { default, new(edge + 1, 890), new(edge, edge + (int)Math.Ceiling(168 * dpi) - 1) })
            {
                Assert.AreEqual(blocked, TaskbarWindow.ResolveCornerRange(blocked, dpi, 168, out corner));
                Assert.IsFalse(corner);
            }
        }

        var host = File.ReadAllText(Path.Combine(ResolveRepositoryRoot(), "src/AFMediaBar/Views/Windows/TaskbarWindow.xaml.cs"));
        foreach (var method in new[] { "private RECT PositionBar(", "private double GetAvailablePrimaryLengthDip(" })
            StringAssert.Contains(host.Split(method)[1].Split("\n    private ")[0], "= ResolveCornerRange(");
    }

    [TestMethod]
    public void CornerNeedsTheLeftEdgeAndEnoughSpaceForTheCapsule()
    {
        foreach (double dpi in new[] { 1d, 1.25, 1.75, 2.0 })
        {
            int start = TaskbarWindow.ResolveEdgePaddingPixels(dpi);
            int width = (int)Math.Ceiling(168 * dpi);
            Assert.IsTrue(TaskbarWindow.FreeCorner(new(start, start + width), dpi, 168));
            Assert.IsFalse(TaskbarWindow.FreeCorner(new(start, start + width - 1), dpi, 168));
            Assert.IsFalse(TaskbarWindow.FreeCorner(new(start + 1, start + width + 200), dpi, 168));
            Assert.IsFalse(TaskbarWindow.FreeCorner(default, dpi, 168));
        }
    }

    [TestMethod]
    public void DetachedCapsuleRightClickRequiresExplicitModifierForGlobalSettings()
    {
        string windows = Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar", "Views", "Windows");
        string shell = File.ReadAllText(Path.Combine(windows, "GameCapsuleWindow.cs"));
        string owner = File.ReadAllText(Path.Combine(windows, "TaskbarWindow.GameCapsule.cs"));
        var rightClick = shell[shell.IndexOf("override void OnMouseRightButtonUp", StringComparison.Ordinal)..
            shell.IndexOf("override void OnLostMouseCapture", StringComparison.Ordinal)];
        StringAssert.Contains(rightClick, "if (!_unlocked || _closed) return;");
        StringAssert.Contains(rightClick, "ShowCapsuleSettings();");
        StringAssert.Contains(rightClick, "TaskbarWindow.OpensSettingsDirectly");
        StringAssert.Contains(owner, "OpenSettingsCommand");
        Assert.IsFalse(TaskbarWindow.OpensSettingsDirectly(false, System.Windows.Input.ModifierKeys.None));
        Assert.IsTrue(TaskbarWindow.OpensSettingsDirectly(false, System.Windows.Input.ModifierKeys.Shift));
    }

    [TestMethod]
    public void Bug555_FocusConsumesTheSourceButAnOrdinaryDropStaysOnTheDesktop()
    {
        string windows = Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar", "Views", "Windows");
        string shell = File.ReadAllText(Path.Combine(windows, "GameCapsuleWindow.cs"));
        string motion = File.ReadAllText(Path.Combine(windows, "GameCapsuleWindow.Motion.cs"));
        string owner = File.ReadAllText(Path.Combine(windows, "TaskbarWindow.GameCapsule.cs"));
        var done = motion[motion.IndexOf("private void EndFlight()", StringComparison.Ordinal)..
            motion.IndexOf("internal void SyncFocus()", StringComparison.Ordinal)];
        StringAssert.Contains(done, "Close();");
        Assert.IsFalse(done.Contains("SyncFocus()", StringComparison.Ordinal));
        StringAssert.Contains(shell, "onFlightCompleted:EndFlight");
        StringAssert.Contains(shell, "if (_inFlight && !FocusFlightTransitionWindow.IsFlightActive) EndFlight();");
        StringAssert.Contains(shell, "DropOnDesktop();");
        var retire = owner[owner.IndexOf("if (ReferenceEquals(_floating, window))", StringComparison.Ordinal)..
            owner.IndexOf("if (ReferenceEquals(_gameCapsule,window))", StringComparison.Ordinal)];
        int clear = retire.IndexOf("_floating = null;", StringComparison.Ordinal);
        int restore = retire.IndexOf("Dispatcher.BeginInvoke(UpdatePosition", StringComparison.Ordinal);
        Assert.IsTrue(clear > 0 && restore > clear);
        StringAssert.Contains(retire[..clear], "bool restore = HiddenByFloatingCapsule;");
        StringAssert.Contains(retire[clear..restore], "if (restore && !HostUnavailable)");
        StringAssert.Contains(owner, "if (HiddenByFloatingCapsule) ApplyMediaBarVisibility();");
        StringAssert.Contains(owner, "_floating != null && SettingsManager.Current.Interaction.HideTaskbarWhenFloating");
        var reuse = shell[shell.IndexOf("if (FocusLyricsWindow.TryActivateExisting", StringComparison.Ordinal)..
            shell.IndexOf("var palette = PanelArtworkPalettePolicy", StringComparison.Ordinal)];
        StringAssert.Contains(reuse, "Close();");
    }

    [STATestMethod]
    public void DockingAHiddenNativeTaskbarHostStartsWithAnEmptyInputRegion()
    {
        static HwndSource Hidden(string title) => new(new HwndSourceParameters(title, 800, 40)
        {
            WindowStyle = WS_POPUP
        });
        using var mockShell = Hidden("Isolated Melos shell test parent");
        using var host = Hidden("Isolated Melos full-width capsule child");
        var service = new TaskbarDockService(new DisplayMonitorService());
        var region = CreateRectRgn(0, 0, 0, 0);
        Assert.AreNotEqual(IntPtr.Zero, region);
        try
        {
            Assert.AreEqual(0, GetWindowRgn(host.Handle, region), "An untouched HWND has no clipping.");
            Assert.IsTrue(service.DockAndPump(host.Handle, mockShell.Handle));
            Assert.AreEqual(IntPtr.Zero, GetParent(host.Handle));
            Assert.AreEqual(1, GetWindowRgn(host.Handle, region), "An attached host without a laid-out capsule must remain click-through.");
            Assert.IsTrue(service.ApplyInputRegion(host.Handle, [RectOf(10, 0, 75, 39)]));
            Assert.AreEqual(2, GetWindowRgn(host.Handle, region), "A valid capsule can regain its bounded hit region.");
            Assert.IsTrue(PtInRegion(region, 30, 20));
            Assert.IsFalse(PtInRegion(region, 400, 20), "The host must not consume taskbar clicks well outside the capsule.");
        }
        finally
        {
            DeleteObject(region);
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowRgn(nint window, nint region);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PtInRegion(nint region, int x, int y);

    [TestMethod]
    public void ShellDockAndPaintCacheRequireAnAcknowledgedInputRegion()
    {
        var root = ResolveRepositoryRoot();
        var dock = File.ReadAllText(Path.Combine(root, "src", "AFMediaBar", "Classes", "Services", "Taskbar", "TaskbarDockService.cs"));
        var dockStart = dock.IndexOf("private bool CommitDock(", StringComparison.Ordinal);
        Assert.IsTrue(dockStart >= 0);
        var gate = dock.IndexOf("if (!ApplyInputRegion(windowHandle, []) || !stillCurrent())", dockStart, StringComparison.Ordinal);
        var enable = dock.IndexOf("SetWindowLong(windowHandle, GWL_EXSTYLE, exStyle | PopupGuards);", dockStart, StringComparison.Ordinal);
        Assert.IsTrue(gate >= 0 && enable > gate, "Never enable an unclipped full-width host.");
        StringAssert.Contains(dock[gate..enable], "return false;");
        Assert.IsFalse(dock.Contains("SetParent("));

        var motion = File.ReadAllText(Path.Combine(root, "src", "AFMediaBar", "Views", "Windows", "TaskbarWindow.CapsuleMotion.cs"));
        StringAssert.Matches(motion, new Regex(@"_lastAppliedPaintRegion = _taskBarService\.ApplyInputRegion\(handle, \[\]\)\s+\? emptyKey\s+: null;"));
        StringAssert.Matches(motion, new Regex(@"_lastAppliedPaintRegion = _taskBarService\.ApplyInputRegion\(handle, \[rect\]\)\s+\? regionKey\s+: null;"));
    }

    [TestMethod]
    public void ApplyInputRegionCore_AlwaysUsesNonBlockingRedrawFalseAndInvalidatesAsynchronously()
    {
        var redrawFlags = new List<bool>();
        var invalidatedHandles = new List<IntPtr>();
        int nextHandle = 100;

        bool ok = TaskbarDockService.ApplyInputRegionCore(
            windowHandle: new IntPtr(51),
            rects: [new RECT { Left = 20, Top = 2, Right = 340, Bottom = 46 }],
            createRectRgn: (_, _, _, _) => new IntPtr(++nextHandle),
            combineRgn: (_, _, _, _) => 2,
            setWindowRgn: (_, _, bRedraw) =>
            {
                redrawFlags.Add(bRedraw);
                return true;
            },
            deleteObject: _ => true,
            invalidateWindow: h => invalidatedHandles.Add(h));

        Assert.IsTrue(ok);
        CollectionAssert.AreEqual(new[] { false }, redrawFlags,
            "SetWindowRgn on a WS_CHILD of Shell_TrayWnd must pass bRedraw=false to avoid synchronous Explorer parent repaints.");
        CollectionAssert.AreEqual(new[] { new IntPtr(51) }, invalidatedHandles,
            "A non-blocking local InvalidateRect should follow a successful SetWindowRgn.");
    }

    [TestMethod]
    public void ApplyInputRegionCore_ErrorFallbackAlsoUsesNonBlockingRedrawFalse()
    {
        var redrawFlags = new List<bool>();
        var invalidatedHandles = new List<IntPtr>();
        var appliedRegions = new List<IntPtr>();
        int nextHandle = 300;

        bool ok = TaskbarDockService.ApplyInputRegionCore(
            windowHandle: new IntPtr(88),
            rects: [new RECT { Left = 0, Top = 0, Right = 200, Bottom = 48 }],
            createRectRgn: (_, _, _, _) => new IntPtr(++nextHandle),
            combineRgn: (_, _, _, _) => 0,
            setWindowRgn: (_, hRgn, bRedraw) =>
            {
                appliedRegions.Add(hRgn);
                redrawFlags.Add(bRedraw);
                return true;
            },
            deleteObject: _ => true,
            invalidateWindow: h => invalidatedHandles.Add(h));

        Assert.IsFalse(ok);
        Assert.AreEqual(1, appliedRegions.Count);
        Assert.AreNotEqual(IntPtr.Zero, appliedRegions[0]);
        CollectionAssert.AreEqual(new[] { false }, redrawFlags);
        CollectionAssert.AreEqual(new[] { new IntPtr(88) }, invalidatedHandles);
    }

    [STATestMethod]
    public void Bug670_IndependentPlacementUsesTheCurrentScreenRectWithoutStealingFocus()
    {
        using var tray = TestTrayDocking.VisibleTray("Position test tray");
        using var host = new HwndSource(new HwndSourceParameters("Local popup", 200, 32) { WindowStyle = WS_POPUP });
        var service = new TaskbarDockService(new DisplayMonitorService());
        Assert.IsTrue(service.DockAndPump(host.Handle, tray.Handle));
        var binding = TaskbarDockService.DockBinding.Capture(host.Handle, tray.Handle);
        var previous = GetForegroundWindow();
        foreach (int top in new[] { -21884, -21924, -21925 })
        {
            var area = RectOf(-24000, top, -22080, top + 48);
            Assert.IsTrue(TaskbarDockService.AlignIndependent(binding, area, move: true));
            Assert.IsTrue(GetWindowRect(host.Handle, out var actual));
            Assert.AreEqual(area, actual);
            Assert.AreEqual(IntPtr.Zero, GetParent(host.Handle));
            Assert.IsFalse(IsWindowVisible(host.Handle));
        }
        Assert.AreNotEqual(host.Handle, GetForegroundWindow());
        Assert.AreNotEqual(host.Handle, previous);
    }

    [STATestMethod]
    public void Bug670_IndependentPlacementRejectsInvalidHandlesOrEmptyDimensions()
    {
        using var tray = TestTrayDocking.VisibleTray("Bounds test tray");
        using var host = new HwndSource(new HwndSourceParameters("Local popup", 200, 32) { WindowStyle = WS_POPUP });
        var service = new TaskbarDockService(new DisplayMonitorService());
        Assert.IsTrue(service.DockAndPump(host.Handle, tray.Handle));
        var target = TaskbarDockService.DockBinding.Capture(host.Handle, tray.Handle);
        Assert.IsTrue(GetWindowRect(host.Handle, out var before));
        Assert.IsFalse(TaskbarDockService.AlignIndependent(target, RectOf(10, 20, 10, 32), true));
        Assert.IsFalse(TaskbarDockService.AlignIndependent(target, RectOf(10, 20, 30, 10), true));
        Assert.IsFalse(TaskbarDockService.AlignIndependent(default, before, true));
        Assert.IsTrue(GetWindowRect(host.Handle, out var after));
        Assert.AreEqual(before, after);
    }

    [TestMethod]
    public void IsChildRectAlignedWithTaskbar_RejectsEvenSmallNonClientInsets()
    {
        var taskbar = RectOf(0, 1032, 1920, 1080);

        Assert.IsTrue(TaskbarWindow.IsChildRectAlignedWithTaskbar(RectOf(0, 1032, 1920, 1080), taskbar));
        Assert.IsFalse(TaskbarWindow.IsChildRectAlignedWithTaskbar(RectOf(0, 1033, 1920, 1080), taskbar),
            "An independent popup has no non-client inset.");

        Assert.IsFalse(TaskbarWindow.IsChildRectAlignedWithTaskbar(RectOf(0, 1020, 1920, 1068), taskbar),
            "Any upward shift (negative Y relative to taskbar) must trigger immediate re-anchoring.");
        Assert.IsFalse(TaskbarWindow.IsChildRectAlignedWithTaskbar(RectOf(0, 1044, 1920, 1092), taskbar),
            "A significant downward drift must trigger re-anchoring.");
        Assert.IsFalse(TaskbarWindow.IsChildRectAlignedWithTaskbar(RectOf(0, 1032, 1280, 1080), taskbar),
            "A width mismatch must trigger re-anchoring.");
    }

    [TestMethod]
    public void TaskbarMotionPolicy_BurstyWinEventCallbacksCannotSettleMidAutoHideSlide()
    {
        var monitor = new Rect(0, 0, 1920, 1080);
        var hidden = RectOf(0, 1078, 1920, 1126);
        var midSlide = RectOf(0, 1054, 1920, 1102);
        var revealed = RectOf(0, 1032, 1920, 1080);

        // Baseline: settled auto-hidden taskbar.
        var state = TaskbarMotionPolicy.Observe(default, hidden, monitor, LayoutOrientation.Horizontal);
        Assert.IsFalse(state.IsMoving);
        Assert.IsTrue(state.IsHidden);

        // First motion event: enters moving state.
        Assert.IsTrue(TaskbarMotionPolicy.ShouldAdvanceObservation(state, midSlide, fromSettleTimer: false));
        state = TaskbarMotionPolicy.Observe(state, midSlide, monitor, LayoutOrientation.Horizontal);
        Assert.IsTrue(state.IsMoving);

        // Duplicate WinEvent bursts reporting the same mid-slide rect within milliseconds MUST NOT advance stability.
        Assert.IsFalse(TaskbarMotionPolicy.ShouldAdvanceObservation(state, midSlide, fromSettleTimer: false));
        Assert.IsFalse(TaskbarMotionPolicy.ShouldAdvanceObservation(state, midSlide, fromSettleTimer: false));
        Assert.IsTrue(state.IsMoving);

        // Final rect arrives via WinEvent: allowed to update LastRect and reset stability count.
        Assert.IsTrue(TaskbarMotionPolicy.ShouldAdvanceObservation(state, revealed, fromSettleTimer: false));
        state = TaskbarMotionPolicy.Observe(state, revealed, monitor, LayoutOrientation.Horizontal);
        Assert.IsTrue(state.IsMoving);
        Assert.AreEqual(0, state.StableSamples);

        // Only timed settle samples advance stability to completion.
        for (int i = 0; i < TaskbarMotionPolicy.RequiredStableSamples - 1; i++)
        {
            Assert.IsTrue(TaskbarMotionPolicy.ShouldAdvanceObservation(state, revealed, fromSettleTimer: true));
            state = TaskbarMotionPolicy.Observe(state, revealed, monitor, LayoutOrientation.Horizontal);
            Assert.IsTrue(state.IsMoving);
        }

        Assert.IsTrue(TaskbarMotionPolicy.ShouldAdvanceObservation(state, revealed, fromSettleTimer: true));
        state = TaskbarMotionPolicy.Observe(state, revealed, monitor, LayoutOrientation.Horizontal);
        Assert.IsFalse(state.IsMoving);
        Assert.IsFalse(state.IsHidden);
    }

    [STATestMethod]
    public void Bug540_EmptyTrayStopsFastSamplingAndTheSlowTickCanRecoverTheSameRectangle()
    {
        var monitor = new Rect(0, 0, 1920, 1080);
        var shown = RectOf(0, 1032, 1920, 1080);
        var state = TaskbarMotionPolicy.Observe(default, RectOf(0, 1078, 1920, 1126), monitor);
        state = TaskbarMotionPolicy.Observe(state, shown, monitor);
        state = TaskbarMotionPolicy.Observe(state, shown, monitor);
        Assert.IsTrue(state.IsMoving && state.IsHidden);
        Assert.AreEqual(1, state.StableSamples);
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Start();
        try
        {
            Assert.IsFalse(TaskbarWindow.PrepareTaskbarMotionSample(ref state, default, true, timer));
            Assert.IsFalse(timer.IsEnabled);
            Assert.AreEqual(0, state.StableSamples);
            Assert.IsFalse(TaskbarWindow.PrepareTaskbarMotionSample(ref state, RectOf(0, 100, 100, 100), false, timer));
            Assert.IsFalse(timer.IsEnabled);
            // Only the existing slow tick or a new location event is needed to resume.
            Assert.IsFalse(TaskbarWindow.PrepareTaskbarMotionSample(ref state, shown, false, timer));
            Assert.IsTrue(timer.IsEnabled);
            Assert.IsFalse(TaskbarWindow.PrepareTaskbarMotionSample(ref state, shown, false, timer));
            Assert.AreEqual(0, state.StableSamples);
            for (int i = 0; i < TaskbarMotionPolicy.RequiredStableSamples; i++)
            {
                Assert.IsTrue(state.IsMoving);
                Assert.IsTrue(TaskbarWindow.PrepareTaskbarMotionSample(ref state, shown, true, timer));
                state = TaskbarMotionPolicy.Observe(state, shown, monitor);
            }
            Assert.IsFalse(state.IsMoving || state.IsHidden);
        }
        finally { timer.Stop(); }

        string host = File.ReadAllText(Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar",
            "Views", "Windows", "TaskbarWindow.xaml.cs"));
        int start = host.IndexOf("private void PositionTimer_Tick(", StringComparison.Ordinal);
        int suspended = host.IndexOf("if (IsTaskbarPresentationSuspended)", start, StringComparison.Ordinal);
        StringAssert.Contains(host[start..suspended], "ObserveTaskbarMotion();");
        int resume = host.IndexOf("private void ResumeOperationalTimers()", StringComparison.Ordinal);
        int moving = host.IndexOf("if (_taskbarMotionState.IsMoving", resume, StringComparison.Ordinal);
        StringAssert.Contains(host[resume..moving], "_timer.Start();");
    }

    [TestMethod]
    public void Bug003_VisibilityWriteFollowsAnEarlyReturnForAnUnresponsiveParent()
    {
        var source = File.ReadAllText(Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar",
            "Views", "Windows", "TaskbarWindow.xaml.cs"));
        int start = source.IndexOf("private void ApplyMediaBarVisibility(", StringComparison.Ordinal);
        Assert.IsTrue(start >= 0);
        int end = source.IndexOf("\n    }", start, StringComparison.Ordinal);
        Assert.IsTrue(end > start);
        var body = Regex.Replace(source[start..end], @"//[^\n]*", "");
        int write = body.IndexOf("Visibility = target;", StringComparison.Ordinal);
        Assert.IsTrue(write > 0);
        StringAssert.Contains(body[..write], "if (target == Visibility.Visible)");
        StringAssert.Matches(body[..write], new Regex(
            @"if\s*\(verified != popup\)\s*\{[^}]*ProbeVisibilityAsync\(popup\)[^}]*\}\s*return;\s*\}"));
        StringAssert.Contains(body[..write], "popup.Child != hwnd || popup.Tray != _lastTaskbarHandle");
        StringAssert.Contains(body[..write], "!popup.IsCurrent || !IsWindowVisible(popup.Tray)");
        Assert.IsFalse(source.Contains("SendMessageTimeout", StringComparison.Ordinal));
        StringAssert.Contains(source, "await binding.GetResponseTickAsync(");
        StringAssert.Contains(source, "TaskbarRecoveryPolicy.FreshReply(response, Environment.TickCount64)");
        Assert.IsFalse(source.Contains("ParkDisabledHostAsync("));
    }

    [TestMethod]
    public void Bug479_ExpiredOrMissingTrayRepliesAreNeverApplied()
    {
        Assert.IsFalse(TaskbarRecoveryPolicy.FreshReply(null, 200));
        Assert.IsFalse(TaskbarRecoveryPolicy.FreshReply(201, 200));
        Assert.IsTrue(TaskbarRecoveryPolicy.FreshReply(80, 200));
        Assert.IsFalse(TaskbarRecoveryPolicy.FreshReply(79, 200));
    }

    [STATestMethod]
    public void Bug479_AttachedHostCanProcessWorkWhileTheTrayIsUnresponsive() =>
        CheckBusyParent(undock: false);

    [STATestMethod]
    public void Bug494_LocalTeardownDoesNotWaitForAnUnresponsiveTray() =>
        CheckBusyParent(undock: true);

    [STATestMethod]
    public void Bug532_RepeatOpenChecksTheAttachedTrayAndRetiresDelayedRequests() =>
        CheckBusyParent(undock: false, repeatOpen: true);

    [TestMethod]
    public void Bug532_PanelCloseCannotReenterActivationAndAReopenedCardIgnoresTheOldClose()
    {
        string windows = Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar", "Views", "Windows");
        string panel = File.ReadAllText(Path.Combine(windows, "TaskbarFullPanelWindow.xaml.cs"));
        int start = panel.IndexOf("private void Window_Deactivated(", StringComparison.Ordinal);
        int end = panel.IndexOf("private async void Window_PreviewKeyDown", start, StringComparison.Ordinal);
        string close = panel[start..end];
        int dispatch = close.IndexOf("Dispatcher.BeginInvoke(", StringComparison.Ordinal);
        StringAssert.Contains(close[..dispatch], "DeactivatingForClose?.Invoke");
        Assert.IsFalse(close[..dispatch].Contains("RequestClose();", StringComparison.Ordinal));
        StringAssert.Contains(close[dispatch..], "version == _panelExitVersion && IsVisible && !IsActive && !KeepOpen()");
        StringAssert.Contains(close[dispatch..], "RequestClose();");
        string host = File.ReadAllText(Path.Combine(windows, "TaskbarWindow.xaml.cs"));
        int show = host.IndexOf("OpenFullPanelRequested?.Invoke(this, releaseId)", StringComparison.Ordinal);
        StringAssert.Contains(host[..show], "if (await CanDispatchPanelAsync(binding, Current))");
    }

    [TestMethod]
    public void Bug594_ReopeningUsesTheRemainingFadeAndRespectsIntensity()
    {
        var full = TaskbarFullPanelWindow.TaskbarFadeIn(0, 1);
        Assert.AreEqual(TimeSpan.FromMilliseconds(202), full);
        Assert.AreEqual(full / 2, TaskbarFullPanelWindow.TaskbarFadeIn(.75, 1));
        Assert.AreEqual(TimeSpan.Zero, TaskbarFullPanelWindow.TaskbarFadeIn(1, 1));
        Assert.IsTrue(TaskbarFullPanelWindow.TaskbarFadeIn(0, .25) < full);
    }

    [TestMethod]
    public void AvoidanceKeepsTheDesktopPlayerHiddenOnlyInsideItsPhysicalBounds()
    {
        var bounds = new RECT { Left = -1080, Top = -50, Right = -640, Bottom = 6 };
        bool Inside(int x, int y) => DesktopPointerAvoidance.ContainsPointer(bounds, new POINT { X = x, Y = y });
        Assert.IsTrue(Inside(-1080, -50));
        Assert.IsTrue(Inside(-641, 5));
        Assert.IsFalse(Inside(-1081, -50));
        Assert.IsFalse(Inside(-1080, -51));
        Assert.IsFalse(Inside(-640, 5));
        Assert.IsFalse(Inside(-641, 6));
    }

    [TestMethod]
    public void Bug650_TrayActivationRepairsIndependentOrderWithoutTreatingFocusAsLayout()
    {
        foreach (var type in new[] { EVENT_SYSTEM_FOREGROUND, EVENT_OBJECT_FOCUS, EVENT_OBJECT_REORDER, EVENT_OBJECT_SHOW })
        {
            Assert.IsTrue(TaskbarHostMessagePolicy.IsDockOrderEvent(type, true, false));
            Assert.IsFalse(TaskbarHostMessagePolicy.IsDockOrderEvent(type, false, false));
            Assert.AreEqual(type == EVENT_OBJECT_FOCUS, TaskbarHostMessagePolicy.IsDockOrderEvent(type, false, true));
        }
        Assert.IsFalse(TaskbarHostMessagePolicy.IsLayoutEvent(EVENT_OBJECT_FOCUS, OBJID_WINDOW));
        Assert.IsFalse(TaskbarHostMessagePolicy.IsDockOrderEvent(EVENT_OBJECT_HIDE, true, false));
        Assert.IsFalse(TaskbarHostMessagePolicy.IsDockOrderEvent(EVENT_OBJECT_LOCATIONCHANGE, true, false));
        var host = File.ReadAllText(Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar", "Views", "Windows", "TaskbarWindow.xaml.cs"));
        StringAssert.Contains(host, "UnhookWinEvent(_taskbarForegroundHook)");
        int start = host.IndexOf("private void QueueDockOrderRepair(", StringComparison.Ordinal);
        int end = host.IndexOf("private static bool IsTaskbarLayoutChild(", start, StringComparison.Ordinal);
        string repair = host[start..end];
        StringAssert.Contains(repair, "_dockOrderQueue.Post(Dispatcher, dock");
        StringAssert.Contains(repair, "if (pending.Priority < priority) pending.Priority = priority;");
        StringAssert.Contains(repair, "_independentDock != dock");
        StringAssert.Contains(repair, "TaskbarDockService.AlignIndependent(dock, default, move: false)");
        StringAssert.Contains(repair, "DispatcherPriority.Input");
    }

    [STATestMethod]
    public void Bug686_DesktopReorderRestoresThePopupBehindTheMenuWithoutMovingIt()
    {
        // The same three windows, with the tray raised after the press checks have ended.
        using var tray = TestTrayDocking.VisibleTray("Late tray");
        using var popup = TestTrayDocking.VisibleTray("Late capsule");
        using var menu = TestTrayDocking.VisibleTray("Flyout");
        var service = new TaskbarDockService(new DisplayMonitorService());
        Assert.IsTrue(service.DockAndPump(popup.Handle, tray.Handle));
        var binding = TaskbarDockService.DockBinding.Capture(popup.Handle, tray.Handle);
        Assert.IsTrue(GetWindowRect(popup.Handle, out var before));
        const uint flags = SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE;
        // HWND_TOPMOST alone does not fix the order within the band on a busy desktop.
        Assert.IsTrue(SetWindowPos(menu.Handle, -1, 0, 0, 0, 0, flags));
        Assert.IsTrue(SetWindowPosAfter(tray.Handle, menu.Handle, 0, 0, 0, 0, flags));
        Assert.IsTrue(SetWindowPosAfter(popup.Handle, tray.Handle, 0, 0, 0, 0, flags));

        nint[] Order()
        {
            var order = new List<nint>();
            Assert.IsTrue(EnumWindows((window, _) =>
            {
                if (window == tray.Handle || window == popup.Handle || window == menu.Handle)
                    order.Add(window);
                return true;
            }, 0));
            return order.ToArray();
        }

        var desktop = GetDesktopWindow();
        Assert.AreNotEqual(IntPtr.Zero, desktop);
        Assert.IsTrue(TaskbarHostMessagePolicy.IsDesktopReorder(EVENT_OBJECT_REORDER, desktop, -4, 0));
        Assert.IsFalse(TaskbarHostMessagePolicy.IsDesktopReorder(EVENT_OBJECT_REORDER, menu.Handle, -4, 0));
        Assert.IsFalse(TaskbarHostMessagePolicy.IsDesktopReorder(EVENT_OBJECT_REORDER, desktop, -4, 1));
        Assert.IsFalse(TaskbarHostMessagePolicy.IsDesktopReorder(EVENT_OBJECT_REORDER, desktop, OBJID_WINDOW, 0));
        Assert.IsFalse(TaskbarHostMessagePolicy.IsDesktopReorder(EVENT_OBJECT_FOCUS, desktop, -4, 0));

        CollectionAssert.AreEqual(new[] { menu.Handle, tray.Handle, popup.Handle }, Order());
        Assert.IsTrue(TaskbarDockService.AlignIndependent(binding, default, move: false, out bool changed));
        Assert.IsTrue(changed);
        Assert.IsTrue(TaskbarDockService.AlignIndependent(binding, default, move: false, out changed));
        Assert.IsFalse(changed, "A healthy sample should neither move the window nor report another repair.");
        CollectionAssert.AreEqual(new[] { menu.Handle, popup.Handle, tray.Handle }, Order());
        Assert.IsTrue(GetWindowRect(popup.Handle, out var after));
        Assert.AreEqual(before, after);
        Assert.AreNotEqual(popup.Handle, GetForegroundWindow());
    }

    [STATestMethod, DoNotParallelize]
    [DataRow(86)]
    [DataRow(1090)]
    public void Bug1377_RepeatedTrayRaisesKeepBothCapsuleSlotsBelowMenuWithTheSameClip(int left)
    {
        using var tray = TestTrayDocking.VisibleTray("Tray", 1600, 84);
        using var popup = TestTrayDocking.VisibleTray("Capsule", 1600, 84);
        using var menu = TestTrayDocking.VisibleTray("Menu", 1600, 84);
        var service = new TaskbarDockService(new DisplayMonitorService());
        Assert.IsTrue(service.DockAndPump(popup.Handle, tray.Handle));
        var binding = TaskbarDockService.DockBinding.Capture(popup.Handle, tray.Handle);
        var clip = new RECT { Left = left, Right = left + 424, Top = 10, Bottom = 72 };
        Assert.IsTrue(service.ApplyInputRegion(popup.Handle, [clip]));
        var dispatcher = Dispatcher.CurrentDispatcher;
        var queue = new TaskbarWindow.DockOrderQueue();
        const uint flags = SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE;
        Assert.IsTrue(SetWindowPos(menu.Handle, -1, 0, 0, 0, 0, flags));
        for (int raise = 0; raise < 2; ++raise)
        {
            Assert.IsTrue(SetWindowPosAfter(tray.Handle, menu.Handle, 0, 0, 0, 0, flags));
            Assert.IsTrue(SetWindowPosAfter(popup.Handle, tray.Handle, 0, 0, 0, 0, flags | SWP_SHOWWINDOW));
            int calls = 0;
            void Repair(TaskbarDockService.DockBinding current)
            {
                calls++;
                Assert.IsTrue(TaskbarDockService.AlignIndependent(current, default, move: false));
            }
            queue.Post(dispatcher, binding, DispatcherPriority.Input, Repair);
            queue.Post(dispatcher, binding, DispatcherPriority.Render, Repair);
            var frame = new DispatcherFrame();
            dispatcher.BeginInvoke(() => frame.Continue = false, DispatcherPriority.Loaded);
            Dispatcher.PushFrame(frame);
            Assert.AreEqual(1, calls);
            var order = new List<nint>();
            Assert.IsTrue(EnumWindows((window, _) =>
            {
                if (window == tray.Handle || window == popup.Handle || window == menu.Handle) order.Add(window);
                return true;
            }, 0));
            CollectionAssert.AreEqual(new[] { menu.Handle, popup.Handle, tray.Handle }, order);
            Assert.IsTrue(TaskbarWindow.MatchesNativePaintRegion((popup.Handle, true, left, 10, left + 424, 72)));
            Assert.IsTrue(IsWindowVisible(popup.Handle));
            Assert.AreNotEqual(popup.Handle, GetForegroundWindow());
        }
    }

    [STATestMethod, DoNotParallelize]
    [TestCategory("BUG-699")]
    public void Bug699_DeniedFlyoutCanBeSkippedOnlyWhenItDoesNotCoverTheTray()
    {
        // Never assume adjacency on the test runner's live desktop. Other applications
        // can legitimately insert windows between any two SetWindowPos calls.
        using var tray = TestTrayDocking.VisibleTray("Tray");
        using var menu = TestTrayDocking.VisibleTray("Flyout");
        Assert.IsTrue(GetWindowRect(tray.Handle, out var bounds));
        Assert.IsFalse(TaskbarDockService.IsClearOfTray(menu.Handle, bounds));
        Assert.IsFalse(TaskbarDockService.IsClearOfTray(0, bounds));
        Assert.IsFalse(TaskbarDockService.IsClearOfTray(menu.Handle, default));

        void Move(int x, int y) => Assert.IsTrue(SetWindowPos(menu.Handle, 0, x, y, 0, 0,
            SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER));
        Move(bounds.Right - 1, bounds.Bottom - 1);
        Assert.IsFalse(TaskbarDockService.IsClearOfTray(menu.Handle, bounds));
        Move(bounds.Right, bounds.Top);
        Assert.IsTrue(TaskbarDockService.IsClearOfTray(menu.Handle, bounds));
        Move(bounds.Left, bounds.Bottom);
        Assert.IsTrue(TaskbarDockService.IsClearOfTray(menu.Handle, bounds));
        Move(bounds.Left, bounds.Top);
        Assert.IsTrue(SetWindowPos(menu.Handle, 0, 0, 0, 0, 0,
            SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER | SWP_NOMOVE | SWP_HIDEWINDOW));
        Assert.IsTrue(TaskbarDockService.IsClearOfTray(menu.Handle, bounds));
    }

    [TestMethod]
    public void Bug1380_AnOpeningMenuMayReplaceTheLastAnchorDuringRevalidation()
    {
        bool change = false, inserted = false;
        var attempts = new List<nint>();
        bool ok = TaskbarDockService.AlignPastClearWindows(1, 9, true,
            h => h == 1 ? 2 : inserted ? 3 : 0, _ => true,
            h => { if (h == 1 && change) inserted = true; return h != 3; },
            h => { attempts.Add(h); change = true; return h == 2 ? 5 : 0; });
        Assert.IsFalse(ok);
        CollectionAssert.AreEqual(new nint[] { 2 }, attempts);
    }

    [STATestMethod, DoNotParallelize]
    [DataRow(1)]
    [DataRow(10)]
    public void Bug1380_TrayRaisedInsideNativePositionChangeCannotReportFalseSuccess(int raises)
    {
        using var imeOwner = TestTrayDocking.VisibleTray("STA", 1, 1);
        using var menu = TestTrayDocking.VisibleTray("Menu");
        using var tray = TestTrayDocking.VisibleTray("Tray");
        using var child = TestTrayDocking.VisibleTray("Capsule");
        var service = new TaskbarDockService(new DisplayMonitorService());
        Assert.IsTrue(service.DockAndPump(child.Handle, tray.Handle));
        var binding = TaskbarDockService.DockBinding.Capture(child.Handle, tray.Handle);
        var clip = new RECT { Left = 12, Top = 3, Right = 322, Bottom = 37 };
        Assert.IsTrue(service.ApplyInputRegion(child.Handle, [clip]));
        const uint flags = SWP_NOACTIVATE | SWP_NOSIZE | SWP_NOMOVE | 0x0200;
        Assert.IsTrue(SetWindowPos(menu.Handle, 0, 0, 0, 0, 0, flags));
        Assert.IsTrue(SetWindowPosAfter(child.Handle, menu.Handle, 0, 0, 0, 0, flags));
        Assert.IsTrue(SetWindowPosAfter(tray.Handle, menu.Handle, 0, 0, 0, 0, flags));
        int raised = 0;
        bool moved = true;
        nint RaiseTray(nint hwnd, int msg, nint wp, nint lp, ref bool handled)
        {
            if (msg == 0x47 && raised < raises) // WM_WINDOWPOSCHANGED
            {
                raised++;
                moved &= SetWindowPosAfter(tray.Handle, menu.Handle, 0, 0, 0, 0, flags);
            }
            return 0;
        }
        child.AddHook(RaiseTray);
        bool success;
        try { success = TaskbarDockService.AlignIndependent(binding, default, false); }
        finally { child.RemoveHook(RaiseTray); }
        var order = new List<nint>();
        Assert.IsTrue(EnumWindows((h, _) =>
        {
            if (h == tray.Handle || h == child.Handle || h == menu.Handle) order.Add(h);
            return true;
        }, 0));
        Assert.IsTrue(moved && raised > 0);
        Assert.IsTrue(raised <= 2, "Do not fight repeated shell raises in a loop.");
        Assert.AreEqual(menu.Handle, order[0]);
        Assert.AreEqual(order[1] == child.Handle, success, "Win32 success alone does not prove the capsule is above the taskbar.");
        Assert.AreEqual(raises == 1, success);
        Assert.IsTrue(TaskbarWindow.MatchesNativePaintRegion((child.Handle, true, 12, 3, 322, 37)));
        Assert.AreNotEqual(child.Handle, GetForegroundWindow());
    }

    [TestMethod]
    public void Bug1378_MaximizedBrowserFrameMayTouchButNotCoverTheTray()
    {
        var bar = new RECT { Left = -3840, Top = 2076, Right = 0, Bottom = 2160 };
        var outer = new RECT { Left = -3854, Top = -14, Right = 14, Bottom = 2090 };
        var frame = new RECT { Left = -3840, Top = 0, Right = 0, Bottom = 2076 };
        Assert.IsTrue(TaskbarDockService.IsMaximizedFrameClear(outer, frame, bar));
        Assert.IsFalse(TaskbarDockService.IsMaximizedFrameClear(outer, frame with { Bottom = 2077 }, bar));
        Assert.IsFalse(TaskbarDockService.IsMaximizedFrameClear(outer, frame with { Left = -3855 }, bar));
        Assert.IsFalse(TaskbarDockService.IsMaximizedFrameClear(outer, default, bar));
        var side = new RECT { Left = -3840, Top = 0, Right = -3760, Bottom = 2160 };
        Assert.IsTrue(TaskbarDockService.IsMaximizedFrameClear(outer, frame with { Left = -3760 }, side));
        Assert.IsFalse(TaskbarDockService.IsMaximizedFrameClear(outer, frame with { Left = -3761 }, side));
    }

    [STATestMethod, DoNotParallelize]
    [DataRow(86, false)]
    [DataRow(1090, false)]
    [DataRow(86, true)]
    [DataRow(1090, true)]
    public void Bug1378_RejectedClippedNeighborDoesNotRequireClosingStartOrClickingAgain(int left, bool topmost)
    {
        // The STA's first window may own a hidden IME window directly above it.
        using var imeOwner = TestTrayDocking.VisibleTray("STA", 1, 1);
        using var menu = TestTrayDocking.VisibleTray("Start", 640, 320);
        using var tray = TestTrayDocking.VisibleTray("Tray", 1600, 84);
        using var capsule = TestTrayDocking.VisibleTray("Capsule", 1600, 84);
        using var browser = TestTrayDocking.VisibleTray("Browser frame", 1600, 128);
        var service = new TaskbarDockService(new DisplayMonitorService());
        Assert.IsTrue(service.DockAndPump(capsule.Handle, tray.Handle));
        var binding = TaskbarDockService.DockBinding.Capture(capsule.Handle, tray.Handle);
        var clip = new RECT { Left = left, Right = left + 424, Top = 10, Bottom = 72 };
        Assert.IsTrue(service.ApplyInputRegion(capsule.Handle, [clip]));
        Assert.IsTrue(GetWindowRect(tray.Handle, out var bar));
        // Establish the four off-screen windows in one band, below the menu.
        // Another app can change the desktop list between two native calls.
        [DllImport("user32.dll", EntryPoint = "GetWindow")]
        static extern nint Above(nint window, uint command = 3);
        const uint flags = SWP_NOACTIVATE | SWP_NOSIZE | 0x0200; // SWP_NOOWNERZORDER
        if (topmost)
            foreach (var window in new[] { capsule, tray, browser, menu })
                Assert.IsTrue(SetWindowPos(window.Handle, -1, 0, 0, 0, 0, flags | SWP_NOMOVE));
        for (int i = 0; i < 3; i++)
        {
            Assert.IsTrue(SetWindowPos(menu.Handle, topmost ? -1 : 0, bar.Left + 480, bar.Top - 320, 0, 0, flags));
            Assert.IsTrue(SetWindowPosAfter(browser.Handle, menu.Handle, bar.Left, bar.Top - 120, 0, 0, flags));
            Assert.IsTrue(SetWindowPosAfter(capsule.Handle, browser.Handle, 0, 0, 0, 0, flags | SWP_NOMOVE));
            Assert.IsTrue(SetWindowPosAfter(tray.Handle, browser.Handle, 0, 0, 0, 0, flags | SWP_NOMOVE));
            if (Above(tray.Handle) == browser.Handle && Above(browser.Handle) == menu.Handle &&
                Above(capsule.Handle) == tray.Handle) break;
        }
        Assert.AreEqual(topmost, (GetWindowLong(tray.Handle, GWL_EXSTYLE) & 8) != 0);
        Assert.AreEqual(menu.Handle, Above(browser.Handle));
        Assert.AreEqual(browser.Handle, Above(tray.Handle));
        Assert.AreEqual(tray.Handle, Above(capsule.Handle));
        Assert.IsTrue(binding.IsCurrent);
        // Inject only the denied insert-after result. The HWNDs, clipping and Z order are real.
        bool Repair() => TaskbarDockService.TryPositionWithoutNeighbor(binding, default, false, browser.Handle, 5);
        Assert.IsTrue(GetWindowRect(browser.Handle, out var initial));
        Assert.IsTrue(initial.Bottom > bar.Top && initial.Top < bar.Top,
            $"Fixture must overlap: tray={bar.Left},{bar.Top},{bar.Right},{bar.Bottom}; outer={initial.Left},{initial.Top},{initial.Right},{initial.Bottom}.");
        Assert.IsFalse(TaskbarDockService.IsClearOfTray(browser.Handle, bar));
        Assert.IsTrue(TaskbarDockService.SameDockBand(binding));
        Assert.IsFalse(Repair(), "An ordinary overlapping window must still win.");
        var content = new RECT { Right = 1600, Bottom = 121 };
        Assert.IsTrue(service.ApplyInputRegion(browser.Handle, [content]));
        Assert.IsFalse(TaskbarDockService.IsClearOfTray(browser.Handle, bar));
        Assert.IsFalse(Repair(), "Even one visible pixel over the tray matters.");
        content.Bottom = 120;
        Assert.IsTrue(service.ApplyInputRegion(browser.Handle, [content]));
        Assert.IsTrue(GetWindowRect(browser.Handle, out var bounds));
        Assert.IsTrue(bounds.Bottom > bar.Top, "The outer frame still overlaps the tray.");
        Assert.AreEqual(GetWindowLong(tray.Handle, GWL_EXSTYLE) & 8, GetWindowLong(browser.Handle, GWL_EXSTYLE) & 8);
        Assert.AreEqual(browser.Handle, Above(tray.Handle));
        Assert.IsTrue(Repair(), "The hidden eight-pixel frame must not block the only safe anchor.");
        var order = new List<nint>();
        Assert.IsTrue(EnumWindows((hwnd, _) =>
        {
            if (hwnd == menu.Handle || hwnd == tray.Handle || hwnd == capsule.Handle) order.Add(hwnd);
            return true;
        }, 0));
        CollectionAssert.AreEqual(new[] { menu.Handle, capsule.Handle, tray.Handle }, order);
        Assert.IsTrue(TaskbarWindow.MatchesNativePaintRegion((capsule.Handle, true, left, 10, left + 424, 72)));
        Assert.AreNotEqual(capsule.Handle, GetForegroundWindow());
    }

    [TestMethod]
    [TestCategory("BUG-699")]
    public void Bug699_ForegroundChangesRepairTheBoundTrayOutsideTheHookEvenWithoutATrayPress()
    {
        Assert.IsTrue(TaskbarOverlayOwnerPolicy.IsShellOwned("ShellHost.exe"));
        Assert.IsFalse(TaskbarOverlayOwnerPolicy.IsShellOwned("AppShellHost.exe"));
        var host = File.ReadAllText(Path.Combine(ResolveRepositoryRoot(),
            "src", "AFMediaBar", "Views", "Windows", "TaskbarWindow.xaml.cs"));
        var transition = host.Split("hook == _taskbarForegroundHook")[1]
            .Split("TaskbarHostMessagePolicy.IsDesktopReorder(")[0];
        StringAssert.Contains(transition, "objectId == OBJID_WINDOW && childId == 0");
        StringAssert.Contains(transition, "bound.Tray == _hookedTaskbarHandle");
        StringAssert.Contains(transition, "RecheckAfterShellChange(bound)");
        var recheck = host.Split("private void RecheckAfterShellChange(")[1].Split("private void BeginDockOrderChecks(")[0];
        StringAssert.Contains(recheck, "BeginDockOrderChecks(dock)");
        Assert.IsFalse(recheck.Contains("AlignIndependent("));
        Assert.IsFalse(recheck.Contains("UpdatePosition("));
        Assert.IsFalse(transition.Contains("AlignIndependent("));
        Assert.IsFalse(transition.Contains("GetProcessById"));
        var checks = host.Split("private void BeginDockOrderChecks(")[1].Split("private static bool IsTaskbarLayoutChild(")[0];
        StringAssert.Contains(checks, "QueueDockOrderRepair(dock)");
        StringAssert.Contains(checks, "_remainingDockPressChecks = 6");
        var reorder = host.Split("TaskbarHostMessagePolicy.IsDesktopReorder(")[1]
            .Split("TaskbarHostMessagePolicy.IsDockOrderEvent(")[0];
        Assert.IsFalse(reorder.Contains("_remainingDockPressChecks"));
        Assert.IsFalse(reorder.Contains("_dockPressRecheck.Stop()"));
        StringAssert.Contains(checks, "_fullscreenCoversTaskbar || IsBackgroundPruned");
        Assert.IsFalse(checks.Contains("UpdatePosition("));
    }

    [TestMethod]
    public void Bug686_OnlyTheBoundShellCanRequestDesktopRepairAndPressChecksStop()
    {
        var host = File.ReadAllText(Path.Combine(ResolveRepositoryRoot(),
            "src", "AFMediaBar", "Views", "Windows", "TaskbarWindow.xaml.cs"));
        var desktop = host.Split("TaskbarHostMessagePolicy.IsDesktopReorder(")[1]
            .Split("TaskbarHostMessagePolicy.IsDockOrderEvent(")[0];
        StringAssert.Contains(desktop, "hook == _taskbarLocationHook");
        StringAssert.Contains(desktop, "current.ThreadId == eventThread");
        StringAssert.Contains(desktop, "current.Tray == _hookedTaskbarHandle");
        StringAssert.Contains(desktop, "QueueDockOrderRepair(current)");
        Assert.IsFalse(desktop.Contains("AlignIndependent("));
        var recheck = host.Split("private void RecheckAfterTaskbarPress(")[1].Split("private void QueueDockOrderRepair(")[0];
        StringAssert.Contains(recheck, "--_remainingDockPressChecks > 0");
        StringAssert.Contains(recheck, "_dockPressRecheck.Stop()");
    }

    [TestMethod]
    public void Bug719_SeekWatchCoversSlowRepliesAndStopsOnTimeoutOrReplacement()
    {
        var watch = new TaskbarRecoveryPolicy.SeekWatch();
        var dock = new TaskbarDockService.DockBinding(1, 2, 0, 3, 4);
        watch.Finish(0);
        Assert.IsFalse(watch.Matches(dock, 1));
        watch.Begin(dock, 10);
        Assert.IsTrue(watch.Matches(dock, 2341));
        Assert.IsFalse(watch.Matches(dock with { ThreadId = 9 }, 2341));
        watch.Finish(2341);
        Assert.IsTrue(watch.Matches(dock, 2641));
        Assert.IsFalse(watch.Matches(dock, 2691));

        watch.Begin(dock, 3000);
        watch.Finish(3120);
        watch.Begin(dock, 3200);
        Assert.IsTrue(watch.Matches(dock, 4000), "A fresh seek replaces the previous tail.");
        long deadline = 3200 + (long)PanelSeekConfirmation.ConfirmationTimeout.TotalMilliseconds;
        Assert.IsFalse(watch.Matches(dock, deadline));
        watch.Finish(deadline + 1);
        Assert.IsFalse(watch.Matches(dock, deadline + 2));
    }

    [TestMethod]
    public void Bug719_SeekRecoveryUsesTheNormalVisibilityAndShellSafetyChecks()
    {
        string windows = Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar", "Views", "Windows");
        string host = File.ReadAllText(Path.Combine(windows, "TaskbarWindow.xaml.cs"));
        string recovery = File.ReadAllText(Path.Combine(windows, "TaskbarWindow.SeekRecovery.cs"));
        StringAssert.Contains(host, "SeekDispatchChanged += OnSeekDispatchChanged");
        StringAssert.Contains(host, "SeekDispatchChanged -= OnSeekDispatchChanged");
        StringAssert.Contains(host, "BeginSeekRecovery(Environment.TickCount64, preview: true)");
        StringAssert.Contains(recovery, "!IsTaskbarPresentationSuspended");
        StringAssert.Contains(recovery, "CanPresentCapsule");
        StringAssert.Contains(recovery, "!IsBackgroundPruned");
        StringAssert.Contains(recovery, "!_isDragging");
        var tick = recovery.Split("private void RecheckDockDuringSeek(")[1].Split("private void LogSeekAnomaly(")[0];
        StringAssert.Contains(tick, "!CanCheckSeekDock");
        StringAssert.Contains(tick, "!MatchesNativePaintRegion(region)");
        StringAssert.Contains(tick, "ApplyMediaBarVisibility(verifyNative: true)");
        StringAssert.Contains(tick, "TaskbarDockService.AlignIndependent(");
        foreach (var bypass in new[] { "ShowWindow(", "SetWindowPos(", "RevealDockedPopup(", "Visibility.Visible", "SeekAsync(" })
            Assert.IsFalse(recovery.Contains(bypass), bypass);
    }

    [TestMethod]
    public void Bug682_FailedRevealDoesNotProbeTheSameUnresponsiveTrayEveryFrame()
    {
        var probe = new TaskbarRecoveryPolicy.VisibilityProbe();
        var dock = new TaskbarDockService.DockBinding(1, 2, 0, 3, 4);
        Assert.IsTrue(probe.TryStart(dock, 0));
        Assert.IsFalse(probe.TryStart(dock, 16));
        probe.Complete(null, 120);
        for (long now = 121; now < 720; now += 4)
            Assert.IsFalse(probe.TryStart(dock, now));
        Assert.IsTrue(probe.TryStart(dock, 720));
        probe.Complete(null, 840);
        var replacement = dock with { Tray = 5 };
        Assert.IsTrue(probe.TryStart(replacement, 841));
        probe.Complete(842, 842);
        Assert.IsTrue(probe.TryStart(replacement, 843));
    }

    [TestMethod]
    public void Bug667_IndependentPressChecksOrderAfterShellProcessingEvenWithoutFocusEvents()
    {
        var root = Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar", "Views", "Windows");
        var main = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));
        StringAssert.Contains(main, "window.ObserveTaskbarPress(e)");
        var host = File.ReadAllText(Path.Combine(root, "TaskbarWindow.xaml.cs"));
        var press = host.Split("internal void ObserveTaskbarPress(")[1].Split("private void QueueDockOrderRepair(")[0];
        StringAssert.Contains(press, "_independentDock is not { } dock");
        StringAssert.Contains(press, "ContainsPointer(_taskbarMotionState.LastRect");
        StringAssert.Contains(press, "_pressedDock = dock;");
        Assert.IsTrue(Regex.IsMatch(press, @"_dockPressRecheck\.Stop\(\);\s*_dockPressRecheck\.Start\(\);"));
        StringAssert.Contains(press, "_pressedDock = null;");
        StringAssert.Contains(press, "_independentDock == dock");
        Assert.AreEqual(2, press.Split("QueueDockOrderRepair(dock);").Length - 1);
        Assert.IsFalse(press.Contains("SetForegroundWindow"));
    }

    [TestMethod]
    public void Bug668_TaskbarGrowthAndCollapseShareAPivotAndRespectReducedMotion()
    {
        var full = MotionPolicy.Resolve(true, false, false);
        Assert.AreEqual(.76, TaskbarFullPanelWindow.TaskbarScale(full, 1), .0001);
        Assert.AreEqual(.88, TaskbarFullPanelWindow.TaskbarScale(full, .5), .0001);
        Assert.AreEqual(1, TaskbarFullPanelWindow.TaskbarScale(full, 0));
        foreach (var profile in new[] { MotionPolicy.Resolve(false, false, false),
            MotionPolicy.Resolve(true, true, false), MotionPolicy.Resolve(true, false, true) })
            Assert.AreEqual(1, TaskbarFullPanelWindow.TaskbarScale(profile, 1));
        var panel = File.ReadAllText(Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar", "Views", "Windows", "TaskbarFullPanelWindow.xaml.cs"));
        var shrink = panel.Split("if (exitScale < 1)")[1].Split("else if")[0];
        StringAssert.Contains(shrink, "AnimateTaskbarScale(Math.Min(PanelScale.ScaleX, exitScale)");
        StringAssert.Contains(shrink, "completed: QueueClose");
        Assert.IsFalse(shrink.Contains("RevealPanel("));
    }

    [TestMethod]
    public void Bug651_IsolatedDockDoesNotFreezeAudioAfterTheClickFrame()
    {
        var content = MotionPolicy.Resolve(true, false, false);
        var shell = TaskbarFullPanelWindow.TransitionFor(content, true);
        Assert.IsFalse(shell.UseContinuousMotion);
        Assert.IsTrue(TaskbarFullPanelWindow.AllowMelodyLoop(content, true, false, 1, false));
        Assert.IsFalse(TaskbarFullPanelWindow.AllowMelodyLoop(content, false, false, 1, false));
        Assert.IsFalse(TaskbarFullPanelWindow.AllowMelodyLoop(content, true, true, 1, false));
        Assert.IsFalse(TaskbarFullPanelWindow.AllowMelodyLoop(content, true, false, 0, false));
        Assert.IsFalse(TaskbarFullPanelWindow.AllowMelodyLoop(content, true, false, 1, true));
        Assert.IsFalse(TaskbarFullPanelWindow.AllowMelodyLoop(MotionPolicy.Resolve(true, false, true), true, false, 1, false));
        var melody = File.ReadAllText(Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar", "Views", "Windows", "TaskbarFullPanelWindow.Melody.cs"));
        Assert.AreEqual(2, melody.Split("var motion = ResolveContentMotion();").Length - 1);
        StringAssert.Contains(melody, "AllowMelodyLoop(motion, stageVisible, _clickForeground.HasValue");
    }

    [TestMethod]
    public void Bug654_BackgroundSurvivesPreferenceChangesDisplaySleepAndIndependentDock()
    {
        var content = MotionPolicy.Resolve(true, false, false);
        foreach (int percent in new[] { 100, 80, 100 })
        {
            var profile = FullPanelPresentationPolicy.ResolveMotion(content,
                new FullPanelPresentationSettings { MotionIntensityPercent = percent });
            Assert.IsTrue(profile.UseContinuousMotion);
            Assert.IsFalse(TaskbarFullPanelWindow.TransitionFor(profile, true).UseContinuousMotion);
        }
        Assert.IsFalse(FullPanelPresentationPolicy.ResolveMotion(content,
            new FullPanelPresentationSettings { MotionIntensityPercent = 0 }).UseContinuousMotion);
        var prefix = Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar", "Views", "Windows", "TaskbarFullPanelWindow.");
        var visuals = File.ReadAllText(prefix + "Visuals.cs");
        StringAssert.Contains(visuals, "materialActive = content.UseContinuousMotion");
        StringAssert.Contains(visuals, "PanelGradFlow.SetPlayback(playing && materialActive");
        StringAssert.Contains(visuals, "PanelGradFlow?.SetPlayback(false, PanelMotionStrength)");
        Assert.IsFalse(visuals.Contains("StopPanelGlowFlowForClose("));
        var host = File.ReadAllText(prefix + "xaml.cs");
        StringAssert.Contains(host, "StopPanelGlowFlowForClose();");
        StringAssert.Contains(host.Split("private void OnPanelPerformanceTierChanged")[1].Split("private void")[0],
            "UpdatePlaybackMotion();");
    }

    [TestMethod]
    public void Bug652_GrowAboutTheAnchorOnlyWithFullMotionWithoutMovingTheNativeWindow()
    {
        var full = MotionPolicy.Resolve(true, false, false);
        Assert.AreEqual(.915, TaskbarFullPanelWindow.EntranceScale(full, 1), .0001);
        Assert.AreEqual(.9575, TaskbarFullPanelWindow.EntranceScale(full, .5), .0001);
        Assert.AreEqual(1, TaskbarFullPanelWindow.EntranceScale(full, 0));
        Assert.AreEqual(1, TaskbarFullPanelWindow.EntranceScale(MotionPolicy.Resolve(false, false, false), 1));
        Assert.AreEqual(1, TaskbarFullPanelWindow.EntranceScale(MotionPolicy.Resolve(true, false, true), 1));
        var panel = File.ReadAllText(Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar", "Views", "Windows", "TaskbarFullPanelWindow.xaml.cs"));
        int resume = panel.IndexOf("Panel.ResumeMotion", StringComparison.Ordinal);
        int scale = panel.IndexOf("ResumeTaskbarScale();", resume, StringComparison.Ordinal);
        Assert.IsTrue(resume > 0 && scale > resume && scale < panel.IndexOf("UpdatePlaybackMotion();", resume, StringComparison.Ordinal));
        StringAssert.Contains(panel, "PanelRoot.RenderTransformOrigin = _panelPivot;");
        StringAssert.Contains(panel, "TaskbarScale(content, PanelMotionStrength)");
        StringAssert.Contains(panel, "EntranceScale(content, PanelMotionStrength)");
    }

    [TestMethod]
    public void Bug553_TaskbarSurfaceKeepsReducedProfileWithoutChangingOtherWindowsOrRefreshBudget()
    {
        var budget = HardwarePerformanceTierPolicy.CurrentBudget;
        var full = MotionPolicy.Resolve(true,false,false);
        var reduced = MotionPolicy.Resolve(true,false,true);
        var instant = MotionPolicy.Resolve(false,false,false);
        Assert.AreEqual(reduced,TaskbarFullPanelWindow.TransitionFor(full, true));
        Assert.AreEqual(reduced,TaskbarFullPanelWindow.TransitionFor(reduced, true));
        Assert.AreEqual(instant,TaskbarFullPanelWindow.TransitionFor(instant, true));
        Assert.AreEqual(full,TaskbarFullPanelWindow.TransitionFor(full, false));
        Assert.AreSame(budget,HardwarePerformanceTierPolicy.CurrentBudget);
    }

    [TestMethod]
    public void Bug553_AFreshParentReplyIsRequiredAfterConstructionAndBeforeActivation()
    {
        string windows = Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar", "Views", "Windows");
        string main = File.ReadAllText(Path.Combine(windows,"MainWindow.xaml.cs"));
        string anchor = File.ReadAllText(Path.Combine(windows,"TaskbarFullPanelWindow.Anchor.cs"));
        string panel = File.ReadAllText(Path.Combine(windows,"TaskbarFullPanelWindow.xaml.cs"));
        StringAssert.Contains(main,"await panel.ToggleFromClickAsync(taskbarWindow, targetDeviceId, foreground)");
        int check = anchor.IndexOf("await taskbar.CheckPanelHostAsync()",StringComparison.Ordinal);
        int show = anchor.IndexOf("ToggleNearTaskbar(taskbar, monitorDeviceId);",StringComparison.Ordinal);
        Assert.IsTrue(check >= 0 && show > check);
        StringAssert.Contains(anchor[check..show],"request != _showRequest");
        StringAssert.Contains(anchor[check..show],"GetForegroundWindow() != foreground");
        int activate = panel.IndexOf("private async Task<bool> ActivatePanelAsync(",StringComparison.Ordinal);
        int native = panel.IndexOf("IsActive || Activate()",activate,StringComparison.Ordinal);
        StringAssert.Contains(panel[activate..native], "if (_anchorEdge.HasValue)");
        StringAssert.Contains(panel,"exitVersion != _panelExitVersion");
        foreach (string stage in new[] {"Show","Layout","Position","Entrance","FirstFrame","Activate","Close"})
            StringAssert.Contains(panel, "UiFreezeWatchdog.Operation(\"Panel." + stage + "\")");
    }

    [TestMethod]
    public void Bug669_ClickValidatesTheHostAfterTheLastColdVisualWork()
    {
        string windows = Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar", "Views", "Windows");
        var anchor = File.ReadAllText(Path.Combine(windows, "TaskbarFullPanelWindow.Anchor.cs"));
        var panel = File.ReadAllText(Path.Combine(windows, "TaskbarFullPanelWindow.xaml.cs"));
        var click = anchor.Split("internal async Task ToggleFromClickAsync(")[1].Split("internal void ToggleNearTaskbar(")[0];
        int prepare = click.IndexOf("PreparePanelSurface();", StringComparison.Ordinal);
        int check = click.IndexOf("await taskbar.CheckPanelHostAsync()", StringComparison.Ordinal);
        int accept = click.IndexOf("_clickForeground = foreground;", StringComparison.Ordinal);
        Assert.IsTrue(prepare > 0 && prepare < check && check < accept);
        StringAssert.Contains(click[check..accept], "Close();");
        var show = panel.Split("private void ToggleNearPhysical(")[1].Split("Panel.Show")[0];
        StringAssert.Contains(show, "if (!fromClick) PreparePanelSurface();");
        Assert.IsFalse(show.Contains("ApplyMotionEffects();"));
        Assert.IsFalse(show.Contains("SyncPanelGlowColor();"));
    }

    [TestMethod]
    public void Bug553_AResponsiveTrayDoesNotAuthorizeSynchronousFocusTransfer()
    {
        string panel = File.ReadAllText(Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar", "Views", "Windows", "TaskbarFullPanelWindow.xaml.cs"));
        var activate = panel.Split("private async Task<bool> ActivatePanelAsync()")[1];
        var guarded = activate.Split("if (_anchorEdge.HasValue)")[1].Split("if (SettingsActivationGuard.Capture()")[0];
        Assert.IsFalse(guarded.Contains("Activate("));
        StringAssert.Contains(guarded, "return false;");
        StringAssert.Contains(activate, "return Current() && !_anchorEdge.HasValue && (IsActive || Activate());");
    }

    [TestMethod]
    public void Bug559_CapsuleClicksLeaveFocusWithExplorerUntilTheCardIsPressed()
    {
        string panel = File.ReadAllText(Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar", "Views", "Windows", "TaskbarFullPanelWindow.xaml.cs"));
        int start = panel.IndexOf("protected override void OnContentRendered", StringComparison.Ordinal);
        var firstFrame = panel[start..panel.IndexOf("private async Task<bool> ActivatePanelAsync", start, StringComparison.Ordinal)];
        StringAssert.Contains(firstFrame, "_passiveForeground = foreground");
        Assert.IsFalse(firstFrame.Contains("ActivatePanelAsync("));
        Assert.IsFalse(firstFrame.Contains("Activate()"));
        StringAssert.Contains(firstFrame, "Panel.ResumeMotion");
    }

    [TestMethod]
    public void Bug553_PassivePanelDismissalIsArmedUntilRealActivation()
    {
        string windows = Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar", "Views", "Windows");
        string panel = File.ReadAllText(Path.Combine(windows, "TaskbarFullPanelWindow.xaml.cs"));
        int start = panel.IndexOf("private async Task<bool> ActivatePanelAsync(", StringComparison.Ordinal);
        int arm = panel.IndexOf("_passiveForeground = NativeMethods.GetForegroundWindow()", start, StringComparison.Ordinal);
        int focus = panel.IndexOf("ShownWithoutActivation", start, StringComparison.Ordinal);
        Assert.IsTrue(arm > start && focus > arm);
        StringAssert.Contains(panel, "foreground != _passiveForeground");
        var anchor = File.ReadAllText(Path.Combine(windows, "TaskbarFullPanelWindow.Anchor.cs"));
        StringAssert.Contains(anchor, "taskbar.GetMediaBarScreenPhysicalBounds().ToRect().Contains(screenX, screenY)");
        StringAssert.Contains(anchor, "protected override void OnActivated");
        StringAssert.Contains(File.ReadAllText(Path.Combine(windows, "MainWindow.xaml.cs")),
            "panel.DismissPassivePanelOutside(e.ScreenX, e.ScreenY)");
    }

    [STATestMethod]
    public void Bug681_DismissBeforeBackgroundAndDiscardPendingWorkOnClose()
    {
        var windows = Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar", "Views", "Windows");
        var main = File.ReadAllText(Path.Combine(windows, "MainWindow.xaml.cs")).Split("private void MouseInputMonitor_OnLeftButtonPressed(")[1];
        int dismiss = main.IndexOf("panel.DismissPassivePanelOutside(", StringComparison.Ordinal);
        Assert.IsTrue(dismiss > 0 && dismiss < main.IndexOf("Dispatcher.BeginInvoke(", StringComparison.Ordinal));
        var panel = File.ReadAllText(Path.Combine(windows, "TaskbarFullPanelWindow.xaml.cs"));
        StringAssert.Contains(panel.Split("private void Window_Deactivated(")[1].Split("private async void Window_PreviewKeyDown")[0],
            "}, PanelTransitionPriority);");
        StringAssert.Contains(panel.Split("internal void RequestClose()")[1].Split("void QueueClose()")[0], "CancelDeferredOpenRefresh();");
        StringAssert.Contains(panel.Split("private void OnClosed(")[1], "CancelDeferredOpenRefresh();");

        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var type = typeof(TaskbarFullPanelWindow);
        var card = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
        var field = type.GetField("_deferredOpenRefresh", flags)!;
        var cancel = type.GetMethod("CancelDeferredOpenRefresh", flags)!;
        for (int i = 0; i < 24; i++)
        {
            var operation = Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,
                new Action(() => Assert.Fail("A retired panel was refreshed.")));
            field.SetValue(card, operation);
            cancel.Invoke(card, null);
            Assert.IsNull(field.GetValue(card));
            Assert.AreEqual(DispatcherOperationStatus.Aborted, operation.Status);
        }
    }

    [STATestMethod]
    public void Bug672_FirstFrameAndCloseAreNotStarvedByQueuedInput()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        int input = 0, whenResumed = -1;
        void NextInput()
        {
            if (++input < 8) dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(NextInput));
            else frame.Continue = false;
        }

        dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(NextInput));
        var resume = dispatcher.BeginInvoke(TaskbarFullPanelWindow.PanelTransitionPriority,
            new Action(() => whenResumed = input));
        Assert.AreEqual(-1, whenResumed, "The transition must still leave the current callback.");
        Dispatcher.PushFrame(frame);
        resume.Abort();
        Assert.AreEqual(0, whenResumed, "A continuous input stream must not block the first frame.");

        var path = Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar", "Views", "Windows", "TaskbarFullPanelWindow.xaml.cs");
        var source = File.ReadAllText(path);
        var first = source.Split("protected override void OnContentRendered(")[1].Split("private async Task<bool> ActivatePanelAsync(")[0];
        StringAssert.Contains(first, "}, PanelTransitionPriority);");
        var close = source.Split("void QueueClose()")[1].Split("if (exitScale < 1)")[0];
        StringAssert.Contains(close, "}, PanelTransitionPriority);");
        var deferred = source.Split("private void ScheduleDeferredOpenRefresh()")[1].Split("}, DispatcherPriority.Background);");
        Assert.IsTrue(deferred.Length > 1);
        StringAssert.Contains(deferred[0], "Panel.Diagnostics");
    }

    [STATestMethod]
    public void Bug553_PreviewIsReleasedImmediatelyButItsHwndClosesAfterInputReturns()
    {
        var old = new Window { ShowActivated=false, ShowInTaskbar=false, Opacity=0, Width=16, Height=16 };
        var replacement = new Window { ShowActivated=false, ShowInTaskbar=false, Opacity=0, Width=16, Height=16 };
        try
        {
            old.Show();
            Window? current = old;
            TaskbarWindow.RetireCardPeek(ref current);
            Assert.IsNull(current);
            Assert.IsTrue(old.IsVisible);
            current = replacement;
            replacement.Show();
            old.Dispatcher.Invoke(() => { }, DispatcherPriority.Input);
            Assert.IsFalse(old.IsVisible);
            Assert.IsTrue(replacement.IsVisible);
            Assert.AreSame(current,replacement);
        }
        finally
        {
            if(old.IsVisible) old.Close();
            replacement.Close();
        }
    }

    [TestMethod]
    public void Bug533_FullscreenSkipsDesktopSamplingButNotMissingRegionRecovery()
    {
        var host = File.ReadAllText(Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar",
            "Views", "Windows", "TaskbarWindow.xaml.cs"));
        int tick = host.IndexOf("private void PositionTimer_Tick(", StringComparison.Ordinal);
        int skip = host.IndexOf("if (_fullscreenGameFocused", tick, StringComparison.Ordinal);
        int end = host.IndexOf("return;", skip, StringComparison.Ordinal);
        StringAssert.Contains(host[tick..skip], "!MatchesNativePaintRegion(cached)");
        StringAssert.Contains(host[skip..end], "if (!_isDragging && CanPresentCapsule &&");
        StringAssert.Contains(host[skip..end], "_lastAppliedPaintRegion is not { HasRect: true }");
        StringAssert.Contains(host[skip..end], "UpdatePosition();");
        StringAssert.Contains(host[tick..skip], "ApplyMediaBarVisibility(verifyNative: true);");
        Assert.IsFalse(host[tick..end].Contains("_foregroundSamplingSession.RequestRefresh", StringComparison.Ordinal));
    }

    [STATestMethod]
    public void Bug1378_RebuildLostClipBeforeRevealingHiddenNativePopup()
    {
        using var tray = TestTrayDocking.VisibleTray("Tray");
        using var child = TestTrayDocking.VisibleTray("Capsule");
        var dock = new TaskbarDockService(new DisplayMonitorService());
        Assert.IsTrue(dock.DockAndPump(child.Handle, tray.Handle));
        var binding = TaskbarDockService.DockBinding.Capture(child.Handle, tray.Handle);
        var clip = new RECT { Left = 10, Top = 2, Right = 328, Bottom = 38 };
        var cached = (child.Handle, true, 10, 2, 328, 38);
        Assert.IsTrue(dock.ApplyInputRegion(child.Handle, [clip]));
        Assert.IsTrue(TaskbarWindow.MatchesNativePaintRegion(cached));
        Assert.IsTrue(SetWindowPos(child.Handle, 0, 0, 0, 0, 0,
            SWP_HIDEWINDOW | SWP_NOACTIVATE | SWP_NOZORDER | SWP_NOMOVE | SWP_NOSIZE));
        Assert.IsTrue(dock.ApplyInputRegion(child.Handle, []));
        Assert.IsFalse(TaskbarWindow.MatchesNativePaintRegion(cached));
        var placement = new TaskbarWindow.NativePlacement();
        Assert.IsTrue(GetWindowRect(tray.Handle, out var area));
        Assert.IsTrue(placement.TryMeasure(dock, binding, area, dock.GetTaskbarDpiScale(tray.Handle),
            null, out _, out bool deferred));
        Assert.IsFalse(deferred);
        Assert.IsTrue(dock.ApplyInputRegion(child.Handle, [clip]));
        Assert.IsFalse(IsWindowVisible(child.Handle));
        Assert.IsTrue(TaskbarWindow.MatchesNativePaintRegion(cached));
        Assert.IsTrue(TaskbarWindow.RevealDockedPopup(binding));
        Assert.IsTrue(IsWindowVisible(child.Handle));
        Assert.IsTrue(TaskbarWindow.MatchesNativePaintRegion(cached));
        Assert.AreNotEqual(GetForegroundWindow(), child.Handle);
    }

    [STATestMethod]
    public void Bug533_RestoreThePopupWithoutRevealingTheTrayOrTouchingARetiredHost()
    {
        using var tray = TestTrayDocking.VisibleTray("Test tray");
        using var child = new HwndSource(new HwndSourceParameters("Test capsule", 740, 42) { WindowStyle = WS_POPUP });
        var dock = new TaskbarDockService(new DisplayMonitorService());
        Assert.IsTrue(dock.DockAndPump(child.Handle, tray.Handle));
        var target = TaskbarDockService.DockBinding.Capture(child.Handle, tray.Handle);
        Assert.IsTrue(GetWindowRect(tray.Handle, out var area));
        Assert.IsTrue(TaskbarDockService.AlignIndependent(target, area, true));
        Assert.IsTrue(TaskbarWindow.RevealDockedPopup(target));
        Assert.IsTrue(IsWindowVisible(child.Handle));
        Assert.IsFalse(TaskbarWindow.RevealDockedPopup(target));
        const uint hide = SWP_HIDEWINDOW | SWP_NOACTIVATE | SWP_NOZORDER | SWP_NOMOVE | SWP_NOSIZE;
        Assert.IsTrue(SetWindowPos(child.Handle, 0, 0, 0, 0, 0, hide));
        Assert.IsTrue(SetWindowPos(tray.Handle, 0, 0, 0, 0, 0, hide));
        Assert.IsFalse(TaskbarWindow.RevealDockedPopup(target));
        Assert.IsFalse(IsWindowVisible(tray.Handle));
        tray.Dispose();
        Assert.IsFalse(TaskbarWindow.RevealDockedPopup(target));
        Assert.IsFalse(IsWindowVisible(child.Handle));
    }

    private static void CheckBusyParent(bool undock, bool repeatOpen = false)
    {
        using var ready = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        nint parent = 0;
        System.Windows.Threading.Dispatcher? remote = null;
        int delay = 0;
        var worker = new Thread(() =>
        {
            using var tray = new HwndSource(new HwndSourceParameters("Delayed test tray", 800, 40) { WindowStyle = WS_POPUP });
            parent = tray.Handle;
            remote = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            tray.AddHook((nint _, int message, nint _, nint _, ref bool handled) =>
            {
                // A waiting STA can pump a nested WM_NULL. Keep every attempt blocked
                // until release so the activation guard's retry sees the same busy tray.
                if (message == 0 && Volatile.Read(ref delay) == 1 && !release.IsSet)
                {
                    entered.Set();
                    release.Wait(TimeSpan.FromSeconds(3));
                    finished.Set();
                }
                return 0;
            });
            ready.Set();
            System.Windows.Threading.Dispatcher.Run();
        }) { IsBackground = true };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        Assert.IsTrue(ready.Wait(TimeSpan.FromSeconds(5)));
        using var child = new HwndSource(new HwndSourceParameters("Test capsule", 120, 32) { WindowStyle = WS_POPUP });
        var dock = new TaskbarDockService(new DisplayMonitorService());
        try
        {
            Assert.IsTrue(dock.DockAndPump(child.Handle, parent));
            var target = TaskbarDockService.DockBinding.Capture(child.Handle, parent);
            if (repeatOpen)
                Assert.IsTrue(TestTrayDocking.Pump(TaskbarWindow.CanDispatchPanelAsync(target, () => true)));
            Volatile.Write(ref delay, 1);
            var style = GetWindowLong(child.Handle, GWL_STYLE);
            var exStyle = GetWindowLong(child.Handle, GWL_EXSTYLE);
            async Task<bool> ProbeVisibilityAsync() =>
                await target.GetResponseTickAsync(CancellationToken.None).ConfigureAwait(false) is not null;
            var probe = repeatOpen ? TaskbarWindow.CanDispatchPanelAsync(target, () => true)
                : ProbeVisibilityAsync();
            Assert.IsFalse(probe.IsCompleted, "A delayed parent must not be probed from the owner thread.");
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(3)));
            if (undock)
            {
                Assert.AreEqual(IntPtr.Zero, GetParent(child.Handle));
                Assert.IsTrue(dock.ApplyInputRegion(child.Handle, []));
                child.Dispose();
                Assert.IsFalse(target.IsCurrent);
                Assert.IsFalse(finished.IsSet, "The local host was retired while the tray was still blocked.");
                Assert.IsFalse(TestTrayDocking.Pump(probe));
                return;
            }
            // Work posted to the actual owner's WPF dispatcher still runs before the tray resumes.
            var frame = new System.Windows.Threading.DispatcherFrame();
            bool processed = false;
            child.Dispatcher.BeginInvoke(() =>
            {
                processed = !finished.IsSet;
                frame.Continue = false;
            });
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            Assert.IsTrue(processed);
            Assert.IsFalse(TestTrayDocking.Pump(probe));
            Assert.IsTrue(target.IsCurrent);
            Assert.AreEqual(style, GetWindowLong(child.Handle, GWL_STYLE));
            Assert.AreEqual(exStyle, GetWindowLong(child.Handle, GWL_EXSTYLE));
            release.Set();
            Assert.IsTrue(finished.Wait(TimeSpan.FromSeconds(2)));
            Assert.IsTrue(target.IsCurrent);
            if (repeatOpen)
            {
                int checks = 0;
                var stale = TaskbarWindow.CanDispatchPanelAsync(target, () => ++checks == 1);
                Assert.IsFalse(TestTrayDocking.Pump(stale));
                Assert.IsTrue(TestTrayDocking.Pump(TaskbarWindow.CanDispatchPanelAsync(target, () => true)));
                child.Dispose();
                Assert.IsFalse(TestTrayDocking.Pump(TaskbarWindow.CanDispatchPanelAsync(target, () => true)));
            }
            else
            {
                Assert.IsTrue(TestTrayDocking.Pump(ProbeVisibilityAsync()));
            }
        }
        finally
        {
            release.Set();
            remote?.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Normal);
            Assert.IsTrue(worker.Join(3000));
        }
    }

    [TestMethod]
    public void TaskbarHostMessagePolicy_HandlesWmCancelModeAndWmMouseActivate()
    {
        Assert.IsTrue(TaskbarHostMessagePolicy.ShouldCancelDrag(TaskbarHostMessagePolicy.WmCancelMode));
        Assert.IsFalse(TaskbarHostMessagePolicy.ShouldCancelDrag(NativeMethods.WM_LBUTTONUP));

        Assert.IsTrue(TaskbarHostMessagePolicy.ShouldPreventMouseActivation(TaskbarHostMessagePolicy.WmMouseActivate));
        Assert.AreEqual(3, TaskbarHostMessagePolicy.MaNoActivate);
        Assert.IsFalse(TaskbarHostMessagePolicy.ShouldPreventMouseActivation(NativeMethods.WM_LBUTTONDOWN));
    }

    [TestMethod]
    public void DragFrameThrottle_SkipsRedundantHighRateMovesAndFlushesOnIntervalOrLargeJump()
    {
        const long minInterval = 140_000; // 14 ms in 100ns ticks
        const int immediateJump = 48;

        // First move always applies.
        Assert.IsTrue(TaskbarWindow.ShouldApplyDragFrame(0, 1_000_000, minInterval, 500, 505, immediateJump));

        // Identical primary cursor coordinate is always skipped.
        Assert.IsFalse(TaskbarWindow.ShouldApplyDragFrame(1_000_000, 1_500_000, minInterval, 505, 505, immediateJump));

        // Small move within 14ms budget is throttled.
        Assert.IsFalse(TaskbarWindow.ShouldApplyDragFrame(1_000_000, 1_050_000, minInterval, 505, 512, immediateJump));

        // Small move after 14ms budget applies.
        Assert.IsTrue(TaskbarWindow.ShouldApplyDragFrame(1_000_000, 1_140_000, minInterval, 505, 512, immediateJump));

        // Large rapid flick (>= 48px) applies immediately even within 14ms.
        Assert.IsTrue(TaskbarWindow.ShouldApplyDragFrame(1_000_000, 1_020_000, minInterval, 505, 560, immediateJump));
    }

    [TestMethod]
    public void DisabledCapsule_CannotMoveAnOpenPanelOrHonorAnEarlierClick()
    {
        string windows = Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar", "Views", "Windows");
        string host = File.ReadAllText(Path.Combine(windows, "TaskbarWindow.xaml.cs"));
        string refresh = File.ReadAllText(Path.Combine(windows, "TaskbarFullPanelWindow.Anchor.cs"));
        string main = File.ReadAllText(Path.Combine(windows, "MainWindow.xaml.cs"));

        StringAssert.Contains(host, "CanAnchorPanel => !_capsuleDisabled && !HostUnavailable && SettingsManager.Current.TaskbarBarEnabled");
        int start = host.IndexOf("private void ScheduleOpenFullPanelRequested(", StringComparison.Ordinal);
        int invoke = host.IndexOf("OpenFullPanelRequested?.Invoke", start, StringComparison.Ordinal);
        StringAssert.Contains(host[start..invoke], "if (!CanAnchorPanel)");
        StringAssert.Contains(refresh, "_anchorTaskbar is not { CanAnchorPanel: true }");
        Assert.IsFalse(main.Contains("_taskbarWindows.FirstOrDefault(window => window.IsVisible", StringComparison.Ordinal),
            "Settings, onboarding and connection panels must ignore a disabled host even before WPF Hide succeeds.");
    }

    [TestMethod]
    public void TaskbarAndIslandHosts_NeverUseBlockingDispatcherInvokeOrSyncPanelShowOnMouseUp()
    {
        string repoRoot = ResolveRepositoryRoot();
        string taskbarSource = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Views", "Windows", "TaskbarWindow.xaml.cs"));
        string islandSource = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Views", "Windows", "DynamicIslandWindow.xaml.cs"));
        string fullPanelSource = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Views", "Windows", "TaskbarFullPanelWindow.xaml.cs"));
        string dockServiceSource = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Classes", "Services", "Taskbar", "TaskbarDockService.cs"));

        // Zero blocking Dispatcher.Invoke calls in TaskbarWindow or DynamicIslandWindow.
        Assert.IsFalse(Regex.IsMatch(taskbarSource, @"\bDispatcher\.Invoke\s*\("),
            "TaskbarWindow must not use synchronous Dispatcher.Invoke (deadlock hazard with Explorer-attached input queue).");
        Assert.IsFalse(Regex.IsMatch(islandSource, @"\bDispatcher\.Invoke\s*\("),
            "DynamicIslandWindow must not use synchronous Dispatcher.Invoke.");

        // OpenFullPanelRequested must be scheduled asynchronously off the mouse-up callback.
        Assert.IsTrue(taskbarSource.Contains("ScheduleOpenFullPanelRequested(_mediaBarLeftReleaseId);", StringComparison.Ordinal),
            "MediaControl_OpenFullPanelRequested must defer panel opening asynchronously.");
        Assert.IsTrue(taskbarSource.Contains("OpenFullPanelRequested?.Invoke(this, releaseId);", StringComparison.Ordinal),
            "Deferred OpenFullPanelRequested dispatch must preserve the captured releaseId.");

        // TaskbarFullPanelWindow.ToggleNearPhysical must defer diagnostics & favorite refresh off the synchronous Show/Activate frame.
        int toggleStart = fullPanelSource.IndexOf("private void ToggleNearPhysical(", StringComparison.Ordinal);
        int toggleEnd = fullPanelSource.IndexOf("private void ScheduleDeferredOpenRefresh()", StringComparison.Ordinal);
        Assert.IsTrue(toggleStart >= 0 && toggleEnd > toggleStart, "Expected ToggleNearPhysical followed by ScheduleDeferredOpenRefresh.");
        string toggleBody = fullPanelSource[toggleStart..toggleEnd];
        Assert.IsFalse(toggleBody.Contains("RefreshConnectionPanelUi(", StringComparison.Ordinal),
            "ToggleNearPhysical must not run synchronous RefreshConnectionPanelUi on the Show/Activate frame.");
        Assert.IsFalse(toggleBody.Contains("RefreshClientFavorite(", StringComparison.Ordinal),
            "ToggleNearPhysical must not run synchronous RefreshClientFavorite on the Show/Activate frame.");
        Assert.IsTrue(toggleBody.Contains("ScheduleDeferredOpenRefresh();", StringComparison.Ordinal),
            "ToggleNearPhysical must schedule deferred diagnostics and favorite refresh.");

        string nativePlacement = File.ReadAllText(Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar", "Views",
            "Windows", "TaskbarWindow.NativePlacement.cs"));
        StringAssert.Contains(nativePlacement, "MapDockedTaskbarClientRect(");
        StringAssert.Contains(nativePlacement, "!outerBefore.Equals(outerAfter)");
        Assert.IsFalse(nativePlacement.Contains("ScreenToClient("));
        int applyRegionStart = dockServiceSource.IndexOf("public bool ApplyInputRegion(", StringComparison.Ordinal);
        Assert.IsTrue(applyRegionStart >= 0);

        // TaskbarDockService.ApplyInputRegionCore must never pass bRedraw=true.
        string applyRegionSection = dockServiceSource[applyRegionStart..];
        Assert.IsFalse(Regex.IsMatch(applyRegionSection, @"setWindowRgn\s*\([^;]+,\s*true\s*\)"),
            "ApplyInputRegionCore must never pass bRedraw=true to SetWindowRgn.");
    }

    [TestMethod]
    public void Bug118And119_DelayedShellAttachObservesTheCurrentTrayBeforePositioning()
    {
        var source = File.ReadAllText(Path.Combine(ResolveRepositoryRoot(), "src", "AFMediaBar", "Views", "Windows", "TaskbarWindow.xaml.cs"));
        var start = source.IndexOf("private void CalculateAndSetPosition(", StringComparison.Ordinal);
        var observe = source.IndexOf("ObserveTaskbarMotion(taskbarRect,", start, StringComparison.Ordinal);
        var confirm = source.IndexOf("ConfirmNativeTaskbarPlacement(", start, StringComparison.Ordinal);
        Assert.IsTrue(observe > start && confirm > observe);
        StringAssert.Contains(source[observe..confirm], "IsTaskbarPresentationSuspended");

        start = source.IndexOf("private void ObserveTaskbarMotion(", StringComparison.Ordinal);
        var end = source.IndexOf("private void ApplyTaskbarPresentationState(", start, StringComparison.Ordinal);
        var motion = source[start..end];
        Assert.IsFalse(motion.Contains("_appliedOrientation", StringComparison.Ordinal));
        StringAssert.Contains(motion, "GetTaskbarMonitorBounds(");
        StringAssert.Contains(motion, "Dispatcher.BeginInvoke(_hostActions.RequestTaskbarHostReload,");
    }

    private static RECT RectOf(int left, int top, int right, int bottom) => new()
    {
        Left = left,
        Top = top,
        Right = right,
        Bottom = bottom
    };

    private static string ResolveRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "AFMediaBar.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing src/AFMediaBar.slnx.");
    }
}
