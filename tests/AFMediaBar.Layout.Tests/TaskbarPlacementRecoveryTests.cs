using System.Windows;
using System.Windows.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Layout.Tests;

/// <summary>混合缩放的显隐与宿主重建。/ Mixed-DPI auto-hide and host recovery.</summary>
[TestClass, DoNotParallelize]
public sealed class TaskbarPlacementRecoveryTests
{
    [TestMethod]
    public void Bug1402_CustomTitleBarStillRequiresProofOfZeroOverlap()
    {
        const int maximize = 0x01000000;
        Assert.IsTrue(TaskbarDockService.CanCheckFrame(maximize, false, false));
        Assert.IsTrue(TaskbarDockService.CanCheckFrame(0x00040000, false, false));
        Assert.IsFalse(TaskbarDockService.CanCheckFrame(0, false, false));
        Assert.IsFalse(TaskbarDockService.CanCheckFrame(maximize, true, false));
        Assert.IsFalse(TaskbarDockService.CanCheckFrame(maximize, false, true));
        var tray = new RECT { Top = 2076, Right = 3840, Bottom = 2160 };
        var outer = new RECT { Left = -10, Top = -10, Right = 3850, Bottom = 2086 };
        var frame = new RECT { Right = 3840, Bottom = 2076 };
        Assert.IsTrue(TaskbarDockService.IsMaximizedFrameClear(outer, frame, tray));
        frame.Bottom++;
        Assert.IsFalse(TaskbarDockService.IsMaximizedFrameClear(outer, frame, tray));
    }

    [TestMethod]
    public void Bug1402_RecognizeOnlyProvenDesktopToSystemBandTransitions()
    {
        static bool Read(nint window, out uint band)
        {
            band = (uint)window;
            return window != 42;
        }
        Assert.IsTrue(TaskbarDockService.DetectShellBand(6, 1, Read));
        Assert.IsTrue(TaskbarDockService.DetectShellBand(6, 0, Read));
        Assert.IsFalse(TaskbarDockService.DetectShellBand(6, 6, Read));
        Assert.IsFalse(TaskbarDockService.DetectShellBand(1, 1, Read));
        Assert.IsTrue(TaskbarDockService.DetectShellBand(16, 1, Read));
        Assert.IsFalse(TaskbarDockService.DetectShellBand(6, 2, Read));
        Assert.IsFalse(TaskbarDockService.DetectShellBand(6, 1, null));
        Assert.IsFalse(TaskbarDockService.DetectShellBand(42, 1, Read));
        Assert.IsFalse(TaskbarDockService.DetectShellBand(6, 42, Read));
        Assert.IsFalse(TaskbarDockService.IsTrayElevatedBand(0));
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bug1402_ShellBandBlocksNativeMovesAndRaisesUntilItReturns(bool topmost)
    {
        using var imeOwner = TestTrayDocking.VisibleTray("STA", 1, 1);
        using var menu = TestTrayDocking.VisibleTray("Flyout");
        using var tray = TestTrayDocking.VisibleTray("Tray");
        using var child = TestTrayDocking.VisibleTray("Capsule", 380, 30);
        var dock = new TestDock();
        Assert.IsTrue(dock.DockAndPump(child.Handle, tray.Handle));
        var binding = TaskbarDockService.DockBinding.Capture(child.Handle, tray.Handle);
        Assert.IsTrue(dock.ApplyInputRegion(child.Handle, [new RECT { Left = 10, Top = 4, Right = 300, Bottom = 24 }]));
        Assert.IsTrue(GetWindowRect(child.Handle, out var original));
        Assert.IsTrue(GetWindowRect(tray.Handle, out var target));
        const uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | 0x0200;
        if (topmost) Assert.IsTrue(SetWindowPos(tray.Handle, -1, 0, 0, 0, 0, flags));
        Assert.IsTrue(SetWindowPos(menu.Handle, topmost ? -1 : 0, 0, 0, 0, 0, flags));
        Assert.IsTrue(SetWindowPosAfter(tray.Handle, menu.Handle, 0, 0, 0, 0, flags));
        uint trayBand = 6;
        bool Read(nint window, out uint band)
        {
            band = window == tray.Handle ? trayBand : 1u;
            return true;
        }
        int requests = 0;
        nint Count(nint hwnd, int msg, nint wp, nint lp, ref bool handled)
        {
            if (msg == 0x46) requests++;
            return 0;
        }

        child.AddHook(Count);
        try
        {
            for (int i = 0; i < 20; i++)
                Assert.IsFalse(TaskbarDockService.AlignIndependentCore(binding, target, i % 2 == 0, Read, out _));
            Assert.AreEqual(0, requests);
            Assert.IsTrue(GetWindowRect(child.Handle, out var current) && original.Equals(current));
            Assert.IsTrue(IsWindowVisible(child.Handle));
            Assert.IsTrue(TaskbarWindow.MatchesNativePaintRegion((child.Handle, true, 10, 4, 300, 24)));
            trayBand = 1;
            Assert.IsTrue(TaskbarDockService.AlignIndependentCore(binding, target, true, Read, out _));
            Assert.IsTrue(requests > 0);
            Assert.IsTrue(TaskbarDockService.HasConfirmedOrder(binding));
            Assert.IsTrue(GetWindowRect(child.Handle, out current) && target.Equals(current));
        }
        finally { child.RemoveHook(Count); }
    }

    [STATestMethod]
    public void Bug1402_AcceptedButUnappliedDemotionYieldsThenInsertsBelowTheRealMenu()
    {
        using var imeOwner = TestTrayDocking.VisibleTray("STA", 1, 1);
        using var menu = TestTrayDocking.VisibleTray("Menu");
        using var tray = TestTrayDocking.VisibleTray("Tray");
        using var child = TestTrayDocking.VisibleTray("Capsule");
        Assert.IsTrue(new TestDock().DockAndPump(child.Handle, tray.Handle));
        var binding = TaskbarDockService.DockBinding.Capture(child.Handle, tray.Handle);
        const uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | 0x0200;
        Assert.IsTrue(SetWindowPos(menu.Handle, 0, 0, 0, 0, 0, flags));
        Assert.IsTrue(SetWindowPosAfter(tray.Handle, menu.Handle, 0, 0, 0, 0, flags));
        Assert.IsTrue(SetWindowPos(child.Handle, -1, 0, 0, 0, 0, flags));
        Assert.IsFalse(TaskbarDockService.SameDockBand(binding));
        var anchors = new List<nint>();
        nint IgnoreFirst(nint hwnd, int msg, nint wp, nint lp, ref bool handled)
        {
            if (msg != 0x46) return 0; // WM_WINDOWPOSCHANGING
            anchors.Add(System.Runtime.InteropServices.Marshal.ReadIntPtr(lp, IntPtr.Size));
            if (anchors.Count == 1)
            {
                // Let SetWindowPos succeed but leave this popup topmost.
                int offset = 2 * IntPtr.Size + 4 * sizeof(int);
                int bits = System.Runtime.InteropServices.Marshal.ReadInt32(lp, offset);
                System.Runtime.InteropServices.Marshal.WriteInt32(lp, offset, bits | (int)SWP_NOZORDER);
            }
            return 0;
        }

        child.AddHook(IgnoreFirst);
        try { Assert.IsTrue(TaskbarDockService.AlignIndependent(binding, default, false)); }
        finally { child.RemoveHook(IgnoreFirst); }
        CollectionAssert.AreEqual(new nint[] { menu.Handle, 1, menu.Handle }, anchors);
        Assert.IsTrue(TaskbarDockService.SameDockBand(binding));
        Assert.AreEqual(menu.Handle, TaskbarDockService.WindowAbove(child.Handle));
        Assert.AreEqual(child.Handle, TaskbarDockService.WindowAbove(tray.Handle));
        Assert.AreNotEqual(child.Handle, GetForegroundWindow());
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bug1379_ClippedShellOverlayCannotConsumeTheLastSlot(bool vertical)
    {
        using var tray = TestTrayDocking.VisibleTray("Tray", vertical ? 48 : 1280, vertical ? 1280 : 48);
        using var flyout = TestTrayDocking.VisibleTray("Shell flyout", vertical ? 124 : 400, vertical ? 400 : 124);
        Assert.IsTrue(GetWindowRect(tray.Handle, out var bar));
        Assert.IsTrue(SetWindowPos(flyout.Handle, 0, bar.Left - (vertical ? 100 : 0),
            bar.Top - (vertical ? 0 : 100), 0, 0, SWP_NOACTIVATE | SWP_NOSIZE | SWP_NOZORDER));
        Assert.IsTrue(GetWindowRect(flyout.Handle, out var frame));
        Assert.IsTrue(TaskbarOverlayOwnerPolicy.IsAllowedOverlayOwner("ShellHost", frame, bar));
        var dock = new TaskbarDockService(new DisplayMonitorService());
        var axis = vertical ? LayoutOrientation.Vertical : LayoutOrientation.Horizontal;
        int Available(bool hit)
        {
            bool occupied = TaskbarOccupiedAreaProbe.TryResolveOverlayBounds(flyout.Handle, hit, bar, axis, out _, out var range);
            Assert.IsTrue(TaskbarOccupiedAreaProbe.TryCalculateSafeRanges(1280, [new(400, 1280)],
                occupied ? [range] : [], 6, 6, out var slots));
            return slots.Sum(s => s.Length);
        }
        Assert.AreEqual(0, Available(false));
        var clip = new RECT { Right = vertical ? 100 : 400, Bottom = vertical ? 400 : 100 };
        Assert.IsTrue(dock.ApplyInputRegion(flyout.Handle, [clip]));
        Assert.AreEqual(0, Available(true), "A real hit is stronger evidence than the geometry sample.");
        Assert.AreEqual(388, Available(false));
        if (vertical) clip.Right++; else clip.Bottom++;
        Assert.IsTrue(dock.ApplyInputRegion(flyout.Handle, [clip]));
        Assert.AreEqual(0, Available(false));
    }

    [STATestMethod]
    public void Bug1381_FullSizeWindowClippedToWorkingAreaDoesNotHideTaskbar()
    {
        using var browser = TestTrayDocking.VisibleTray("Browser", 1920, 1080);
        var dock = new TaskbarDockService(new DisplayMonitorService());
        Assert.IsTrue(GetWindowRect(browser.Handle, out var frame));
        var screen = new MONITORINFOEX { rcMonitor = frame, rcWork = frame with { Bottom = frame.Bottom - 48 } };
        bool Covers() => DisplayMonitorService.CoversDisplay(browser.Handle,
            GetWindowLong(browser.Handle, GWL_STYLE), frame, screen);
        Assert.IsTrue(Covers());
        var content = new RECT { Right = 1920, Bottom = 1032 };
        Assert.IsTrue(dock.ApplyInputRegion(browser.Handle, [content]));
        Assert.IsFalse(Covers());
        screen.rcWork = frame;
        Assert.IsTrue(Covers(), "Auto-hide leaves no reserved strip to disprove fullscreen.");
        screen.rcWork.Bottom -= 48;
        content.Bottom++;
        Assert.IsTrue(dock.ApplyInputRegion(browser.Handle, [content]));
        Assert.IsTrue(Covers(), "Never float above a window extending into the tray.");
        Assert.IsTrue(dock.ApplyInputRegion(browser.Handle, []));
        Assert.IsTrue(Covers(), "An empty transitional clip does not authorize a reveal.");
        content.Bottom = 1080;
        Assert.IsTrue(dock.ApplyInputRegion(browser.Handle, [content]));
        Assert.IsTrue(Covers());
    }

    [TestMethod]
    public void Bug131_OnlyLostOrReassignedChildrenAreReplaced()
    {
        TaskbarRecoveryPolicy.Target primary = new("A", 10);
        TaskbarRecoveryPolicy.Target secondary = new("B", 20);
        TaskbarRecoveryPolicy.Target replacement = new("b", 21);
        CollectionAssert.AreEqual(new[] { 0 }, TaskbarRecoveryPolicy.MatchHosts([primary], [primary, secondary]));
        CollectionAssert.AreEqual(new[] { 0, -1 }, TaskbarRecoveryPolicy.MatchHosts([primary, replacement], [primary, secondary]));
        CollectionAssert.AreEqual(new[] { -1, 0 }, TaskbarRecoveryPolicy.MatchHosts([secondary, primary], [primary]));
        CollectionAssert.AreEqual(new[] { 1, 0 }, TaskbarRecoveryPolicy.MatchHosts([primary, secondary], [new("b", 20), primary]));
        CollectionAssert.AreEqual(new[] { -1, -1 }, TaskbarRecoveryPolicy.MatchHosts([primary, secondary], [new("A", 0), new("C", 20)]));
    }

    [TestMethod]
    public void Bug129_ShellStructureChangesRefreshLayoutButFocusAndProgressDoNot()
    {
        foreach (var type in new[] { EVENT_OBJECT_SHOW, EVENT_OBJECT_HIDE, EVENT_OBJECT_REORDER, EVENT_OBJECT_LOCATIONCHANGE })
            Assert.IsTrue(TaskbarHostMessagePolicy.IsLayoutEvent(type, OBJID_WINDOW));
        Assert.IsTrue(TaskbarHostMessagePolicy.IsLayoutEvent(EVENT_OBJECT_REORDER, -4));
        Assert.IsFalse(TaskbarHostMessagePolicy.IsLayoutEvent(0x8005, OBJID_WINDOW));
        Assert.IsFalse(TaskbarHostMessagePolicy.IsLayoutEvent(0x800A, OBJID_WINDOW));
        Assert.IsFalse(TaskbarHostMessagePolicy.IsLayoutEvent(EVENT_OBJECT_LOCATIONCHANGE, -4));
        foreach (var name in new[] { "Button", "TrayButton", "ToolbarWindow32", "Windows.UI.Composition.DesktopWindowContentBridge" })
            Assert.IsTrue(TaskbarHostMessagePolicy.IsLayoutChildClass(name));
        Assert.IsFalse(TaskbarHostMessagePolicy.IsLayoutChildClass("tooltips_class32"));
    }

    [TestMethod]
    public void Bug138_IdenticalRefreshDuringAutoHideSeparatesMissesButFailuresStillExpire()
    {
        var pending = new TaskbarFreeRangeCalculator.PendingProbe();
        Assert.IsTrue(pending.CanKeepPosition(true, 0, 2));
        Assert.IsTrue(pending.CanKeepPosition(false, 8500, 2));
        // #3 completed silently while hidden. The next 3-second tick sees expired data again.
        Assert.IsTrue(pending.CanKeepPosition(false, 17500, 3));
        Assert.IsTrue(pending.CanKeepPosition(false, 20500, 3));
        Assert.IsFalse(pending.CanKeepPosition(false, 21500, 3));
        Assert.IsFalse(pending.CanKeepPosition(false, 24500, 0));
        Assert.IsFalse(pending.CanKeepPosition(false, 27500, 2));
        Assert.IsTrue(pending.CanKeepPosition(true, 30500, 7));
        var cooldown = TimeSpan.FromMilliseconds(280.8);
        Assert.IsTrue(TaskbarWindow.RevealVerificationDelay(cooldown) > cooldown);
        Assert.AreEqual(TimeSpan.FromMilliseconds(220), TaskbarWindow.RevealVerificationDelay(TimeSpan.Zero));
    }

    [TestMethod]
    public void Bug132_ColdTaskbarGetsOneEarlyRecheckWithoutAcceleratingSteadyPolling()
    {
        var pending = new TaskbarFreeRangeCalculator.PendingProbe();
        Assert.IsFalse(pending.ShouldRecheck(confirmed: true, stable: false));
        Assert.IsFalse(pending.ShouldRecheck(confirmed: false, stable: true));
        Assert.IsTrue(pending.ShouldRecheck(confirmed: false, stable: false));
        Assert.IsTrue(pending.CanKeepPosition(false, 100));
        Assert.IsFalse(pending.ShouldRecheck(confirmed: false, stable: false));
        Assert.IsFalse(pending.CanKeepPosition(false, 8000));
        Assert.IsFalse(pending.ShouldRecheck(confirmed: false, stable: false));
        Assert.IsTrue(pending.CanKeepPosition(true, 8100));
        Assert.IsTrue(pending.ShouldRecheck(confirmed: false, stable: false));
    }

    [TestMethod]
    public void Bug130_LostIconTreeCannotRenewTheLastHitRegionForever()
    {
        var pending = new TaskbarFreeRangeCalculator.PendingProbe();
        long timeout = TaskbarOccupiedAreaProbe.WorkerHardTimeoutMilliseconds;
        Assert.IsTrue(pending.CanKeepPosition(true, 20));
        Assert.IsTrue(pending.CanKeepPosition(false, 25));
        Assert.IsTrue(pending.CanKeepPosition(false, 24 + timeout));
        Assert.IsFalse(pending.CanKeepPosition(false, 25 + timeout));
        Assert.IsFalse(pending.CanKeepPosition(false, 25 + 20 * timeout));
        Assert.IsTrue(pending.CanKeepPosition(true, 26 + 20 * timeout));
        Assert.IsTrue(pending.CanKeepPosition(false, 27 + 20 * timeout));
    }

    [DataTestMethod]
    [DataRow(TaskbarEdge.Bottom, 0, 1078, 1920, 1126, 0, 1080)]
    [DataRow(TaskbarEdge.Top, 0, -46, 1920, 2, 0, -1080)]
    [DataRow(TaskbarEdge.Left, -46, 0, 2, 1080, -1920, 0)]
    [DataRow(TaskbarEdge.Right, 1918, 0, 1966, 1080, 1920, 0)]
    public void Bug118_HiddenTrayKeepsItsOwnEdgeAndStaysCollapsedUntilRevealSettles(
        TaskbarEdge edge, int left, int top, int right, int bottom, int neighbourX, int neighbourY)
    {
        var hidden = new RECT { Left = left, Top = top, Right = right, Bottom = bottom };
        var ownerBounds = new Rect(0, 0, 1920, 1080);
        var nextBounds = new Rect(neighbourX, neighbourY, 1920, 1080);
        foreach (bool main in new[] { false, true })
        {
            var owner = new DisplayMonitorInfo("A", "A", main, ownerBounds, ownerBounds, 144, 144);
            var next = new DisplayMonitorInfo("B", "B", !main, nextBounds, nextBounds, 96, 96);
            var monitor = TaskbarMonitorPolicy.ResolveOwner([next, owner], hidden, main);
            Assert.IsNotNull(monitor);
            Assert.AreSame(owner, monitor, "The 2 px trigger strip belongs to A. The other 46 px overlap B.");
            Assert.AreEqual(edge, TaskbarDockService.ResolveEdge(hidden, monitor.MonitorArea));

            double primaryScale = main ? 1.5 : 1.0;
            double targetScale = owner.DpiX / 96d;
            var origin = TaskbarMonitorPolicy.InitialOrigin(hidden, monitor.MonitorArea, new Size(320, 40), primaryScale, targetScale);
            foreach (var scale in new[] { primaryScale, targetScale })
                Assert.IsTrue(ownerBounds.Contains(new Rect(origin.X * primaryScale, origin.Y * primaryScale,
                    320 * scale, 40 * scale)));

            var state = TaskbarMotionPolicy.Observe(default, hidden, monitor.MonitorArea);
            Assert.IsTrue(state.IsHidden);
            Assert.AreEqual(TaskbarHostVisibility.Collapsed, TaskbarHostVisibilityPolicy.Resolve(state, false));
            var visible = new RECT
            {
                Left = left - Math.Sign(neighbourX) * 46, Right = right - Math.Sign(neighbourX) * 46,
                Top = top - Math.Sign(neighbourY) * 46, Bottom = bottom - Math.Sign(neighbourY) * 46
            };
            for (int i = 0; i < TaskbarMotionPolicy.RequiredStableSamples; i++)
            {
                state = TaskbarMotionPolicy.Observe(state, visible, monitor.MonitorArea);
                Assert.AreEqual(TaskbarHostVisibility.Collapsed, TaskbarHostVisibilityPolicy.Resolve(state, false));
            }
            state = TaskbarMotionPolicy.Observe(state, visible, monitor.MonitorArea);
            Assert.AreEqual(TaskbarHostVisibility.Visible, TaskbarHostVisibilityPolicy.Resolve(state, false));
        }
    }

    [TestMethod]
    public void Bug118_AdjacentSecondaryDisplaysUseTheTriggerStripOnlyWhileItOverlaps()
    {
        var a = new Rect(-1920, 0, 1920, 1080);
        var b = new Rect(-1920, 1080, 1920, 1080);
        var c = new Rect(0, 0, 1920, 1080);
        var upper = new DisplayMonitorInfo("A", "A", false, a, a, 120, 120);
        var lower = new DisplayMonitorInfo("B", "B", false, b, b, 192, 192);
        var primary = new DisplayMonitorInfo("C", "C", true, c, c, 96, 96);
        var hidden = new RECT { Left = -1920, Top = 1078, Right = 0, Bottom = 1126 };
        var visible = new RECT { Left = -1920, Top = 1080, Right = 0, Bottom = 1128 };
        Assert.AreSame(upper, TaskbarMonitorPolicy.ResolveOwner([primary, lower, upper], hidden, false));
        Assert.AreSame(lower, TaskbarMonitorPolicy.ResolveOwner([primary, upper, lower], visible, false));
        Assert.IsNull(TaskbarMonitorPolicy.ResolveOwner([], visible, false));
        var right = new RECT { Left = -2, Top = 1080, Right = 94, Bottom = 2160 };
        var origin = TaskbarMonitorPolicy.InitialOrigin(right, b, new Size(320, 40), 1, 2);
        // The initial WPF position is in target DIPs. The lower screen starts at 1080 physical pixels.
        Assert.IsTrue(b.Contains(new Rect(origin.X * 2, origin.Y * 2, 640, 80)));
    }

    [STATestMethod]
    public void Bug119_NativeResizeRejectsChangesDuringWindowPosChangedAndCanRecover()
    {
        // Off-screen process-local trays. Replacement invalidates the binding during a native resize.
        // DPI and placement invalidation are injected on a real nested WM_WINDOWPOSCHANGED.
        foreach (var change in new[] { "DPI", "Invalidated", "Parent" })
        {
            using var parent = TestTrayDocking.VisibleTray("First");
            using var replacement = TestTrayDocking.VisibleTray("Replacement");
            using var child = HiddenSource("Capsule", 150, 28);
            var dock = new TestDock();
            var placement = new TaskbarWindow.NativePlacement();
            Assert.IsTrue(dock.DockAndPump(child.Handle, parent.Handle));
            Assert.IsTrue(dock.TryGetTaskbarRect(parent.Handle, out var initial));
            bool entered = false;
            child.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            {
                const int WindowPosChanged = 0x0047;
                if (!entered && msg == WindowPosChanged)
                {
                    entered = true;
                    switch (change)
                    {
                        case "DPI": dock.Scale = 1.5; break;
                        case "Invalidated": placement.Invalidate(); break;
                        case "Parent": placement.Invalidate(); dock.DockAndPump(hwnd, replacement.Handle); break;
                    }
                }
                return IntPtr.Zero;
            });
            Assert.IsFalse(placement.TryMeasure(dock, TaskbarDockService.DockBinding.Capture(child.Handle, parent.Handle), initial, 1, null, out var stale, out _), change);
            Assert.IsTrue(entered, change);
            Assert.AreEqual(default(RECT), stale, change);

            var expected = change == "Parent" ? replacement.Handle : parent.Handle;
            Assert.AreEqual(IntPtr.Zero, GetParent(child.Handle), "Rebinding must leave the popup independent.");
            Assert.IsTrue(dock.TryGetTaskbarRect(expected, out var current));
            Assert.IsTrue(placement.TryMeasure(dock, TaskbarDockService.DockBinding.Capture(child.Handle, expected), current, dock.Scale, null, out var fresh, out _), change);
            Assert.AreEqual(current, fresh, change);
        }
    }

    [STATestMethod]
    public void Bug685_DeniedOrDestroyedNeighborMustNotCancelPlacementOrRaiseThePopup()
    {
        var dock = new TestDock();
        using var tray = TestTrayDocking.VisibleTray("Independent tray");
        using var other = HiddenSource("Other popup", 100, 30);
        using var child = HiddenSource("Capsule", 150, 28);
        Assert.IsTrue(dock.DockAndPump(child.Handle, tray.Handle));
        var binding = TaskbarDockService.DockBinding.Capture(child.Handle, tray.Handle);
        Assert.IsTrue(dock.TryGetTaskbarRect(tray.Handle, out var target));
        nint neighbor = other.Handle;
        bool Place(int error) => TaskbarDockService.TryPositionWithoutNeighbor(binding, target, true, neighbor, error);
        Assert.IsFalse(Place(87), "An unrelated native error must still reject the placement.");
        Assert.IsFalse(TaskbarDockService.TryPositionWithoutNeighbor(binding, target, true, -1, 5));
        Assert.IsTrue(Place(5));
        Assert.IsTrue(GetWindowRect(child.Handle, out var measured));
        Assert.AreEqual(target, measured);
        Assert.IsFalse(IsWindowVisible(child.Handle));
        Assert.AreEqual(0, GetWindowLong(child.Handle, GWL_EXSTYLE) & 0x8, "Never force topmost.");
        Assert.AreEqual(IntPtr.Zero, GetParent(child.Handle));
        other.Dispose();
        Assert.IsTrue(Place(1400));
        Assert.IsFalse(TaskbarDockService.TryPositionWithoutNeighbor(binding, default, false, neighbor, 5),
            "A destroyed anchor cannot prove a hidden popup was reordered.");
        tray.Dispose();
        Assert.IsFalse(Place(1400));
    }

    [STATestMethod]
    public void Bug1396_EmptyClipCanRequestAMeasureButNeverAuthorizesAnOldHitTarget()
    {
        using var tray = TestTrayDocking.VisibleTray("Tray");
        using var child = TestTrayDocking.VisibleTray("Capsule");
        var dock = new TestDock();
        Assert.IsTrue(dock.DockAndPump(child.Handle, tray.Handle));
        var binding = TaskbarDockService.DockBinding.Capture(child.Handle, tray.Handle);
        Assert.IsTrue(dock.TryGetTaskbarRect(tray.Handle, out var trayRect));
        var placement = new TaskbarWindow.NativePlacement();
        Assert.IsTrue(placement.TryMeasure(dock, binding, trayRect, 1, null, out _, out _));
        Assert.IsTrue(dock.ApplyInputRegion(child.Handle, []));
        Assert.IsTrue(SetWindowPos(child.Handle, 0, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_HIDEWINDOW));
        placement.AwaitRegionRecovery(binding);
        Assert.IsTrue(TaskbarHostMessagePolicy.CanRecheckDock(false, placement.AwaitingOrder, binding));
        Assert.IsFalse(TaskbarHostMessagePolicy.CanRecheckDock(false, placement.AwaitingOrder, binding with { Tray = 0 }));
        Assert.IsFalse(placement.TryMeasure(dock, binding, default, 1, null, out _, out _));
        Assert.AreEqual(binding, placement.AwaitingOrder);
        // BUG-1397: two geometry passes while Search closes must not clear
        // the token until the region pass has actually finished.
        for (int i = 0; i < 2; i++)
        {
            Assert.IsTrue(placement.TryMeasure(dock, binding, trayRect, 1, null, out _, out _));
            Assert.IsTrue(TaskbarHostMessagePolicy.CanRecheckDock(false, placement.AwaitingOrder, binding));
            Assert.AreEqual(binding, placement.AwaitingRegion);
        }
        placement.EndRegionRecovery();
        Assert.IsNull(placement.AwaitingOrder);
        Assert.IsFalse(IsWindowVisible(child.Handle));
        Assert.IsTrue(TaskbarWindow.MatchesNativePaintRegion((child.Handle, false, 0, 0, 0, 0)));
        placement.AwaitRegionRecovery(binding);
        placement.Invalidate();
        Assert.IsNull(placement.AwaitingOrder);
    }

    [STATestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void Bug1396_StartLeavesVisibleNonOverlappingAnchorsWhichAcceptButIgnoreReorder(bool topmost, bool hiddenFirst)
    {
        using var menu = TestTrayDocking.VisibleTray("Menu");
        using var clear = TestTrayDocking.VisibleTray("Settings");
        using var next = hiddenFirst ? HiddenSource("Tip", 40, 20) : TestTrayDocking.VisibleTray("Search");
        using var tray = TestTrayDocking.VisibleTray("Tray");
        using var child = TestTrayDocking.VisibleTray("Capsule");
        var dock = new TestDock();
        Assert.IsTrue(dock.DockAndPump(child.Handle, tray.Handle));
        var binding = TaskbarDockService.DockBinding.Capture(child.Handle, tray.Handle);
        const uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | 0x0200;
        var chain = new[] { menu.Handle, clear.Handle, next.Handle, tray.Handle, child.Handle };
        foreach (var h in chain)
            Assert.IsTrue(SetWindowPos(h, topmost ? -1 : -2, 0, 0, 0, 0, flags));
        for (int i = 1; i < chain.Length; i++)
            Assert.IsTrue(SetWindowPosAfter(chain[i], chain[i - 1], 0, 0, 0, 0, flags));
        foreach (nint h in new[] { clear.Handle, next.Handle })
            Assert.IsTrue(SetWindowPos(h, 0, -24000, -24100, 0, 0, SWP_NOACTIVATE | SWP_NOSIZE | SWP_NOZORDER));
        Assert.IsTrue(GetWindowRect(tray.Handle, out var area));
        Assert.IsTrue(TaskbarDockService.IsClearOfTray(clear.Handle, area));
        Assert.IsFalse(TaskbarDockService.IsClearOfTray(menu.Handle, area));
        var requests = new List<nint>();
        nint Redirect(nint hwnd, int msg, nint wp, nint lp, ref bool handled)
        {
            if (msg != 0x46) return 0;
            var anchor = System.Runtime.InteropServices.Marshal.ReadIntPtr(lp, IntPtr.Size);
            requests.Add(anchor);
            if (anchor == next.Handle || anchor == clear.Handle)
                System.Runtime.InteropServices.Marshal.WriteIntPtr(lp, IntPtr.Size, tray.Handle);
            return 0;
        }
        child.AddHook(Redirect);
        try
        {
            Assert.IsTrue(TaskbarDockService.AlignIndependent(binding, default, false),
                "A native success is not proof that the capsule was raised.");
            CollectionAssert.AreEqual(new[] { next.Handle, clear.Handle, menu.Handle }, requests);
            Assert.IsTrue(TaskbarDockService.AlignIndependent(binding, default, false, out bool changed));
            Assert.IsFalse(changed, "Do not sink the recovered capsule on the next check.");
            Assert.AreEqual(3, requests.Count);
            var order = new List<nint>();
            Assert.IsTrue(EnumWindows((h, _) =>
            {
                if (chain.Contains(h)) order.Add(h);
                return true;
            }, 0));
            CollectionAssert.AreEqual(new[] { menu.Handle, child.Handle, clear.Handle, next.Handle, tray.Handle }, order);
            Assert.AreNotEqual(child.Handle, GetForegroundWindow());
        }
        finally { child.RemoveHook(Redirect); }
    }

    [STATestMethod]
    [DataRow(false, false, -1)]
    [DataRow(true, false, -1)]
    [DataRow(false, true, -1)]
    [DataRow(true, true, -1)]
    [DataRow(false, false, 4)]
    [DataRow(true, false, 16)]
    public void Bug1385_StartOverAppChecksVisibleOrderAcrossHiddenShellWindows(bool topmost, bool clamped, int cloaked)
    {
        using var imeOwner = TestTrayDocking.VisibleTray("STA", 1, 1);
        using var menu = TestTrayDocking.VisibleTray("Menu");
        using var tray = TestTrayDocking.VisibleTray("Tray");
        using var child = TestTrayDocking.VisibleTray("Capsule");
        var dock = new TestDock();
        Assert.IsTrue(dock.DockAndPump(child.Handle, tray.Handle));
        var binding = TaskbarDockService.DockBinding.Capture(child.Handle, tray.Handle);
        Assert.IsTrue(dock.ApplyInputRegion(child.Handle, [new RECT { Left = 6, Top = 4, Right = 320, Bottom = 36 }]));
        var tips = new List<HwndSource>();
        const uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | 0x0200;
        try
        {
            for (int i = 0; i < 17; i++)
            {
                if (i != cloaked) tips.Add(HiddenSource("Tip", 40, 20));
                else
                {
                    tips.Add(TestTrayDocking.VisibleTray("Cloaked"));
                    int on = 1;
                    Assert.AreEqual(0, DwmSetWindowAttribute(tips[i].Handle, 13, ref on, sizeof(int)));
                    Assert.IsTrue(TaskbarOccupiedAreaProbe.IsWindowCloaked(tips[i].Handle));
                }
            }
            // Inserting after the last topmost window need not promote a normal
            // window. Set the test tray's band explicitly before arranging the stack.
            if (topmost) Assert.IsTrue(SetWindowPos(tray.Handle, -1, 0, 0, 0, 0, flags));
            Assert.IsTrue(SetWindowPos(menu.Handle, topmost ? -1 : 0, 0, 0, 0, 0, flags));
            nint anchor = menu.Handle;
            foreach (var tip in tips)
            {
                if (topmost) Assert.IsTrue(SetWindowPos(tip.Handle, -1, 0, 0, 0, 0, flags));
                Assert.IsTrue(SetWindowPosAfter(tip.Handle, anchor, 0, 0, 0, 0, flags));
                anchor = tip.Handle;
            }
            Assert.IsTrue(SetWindowPosAfter(tray.Handle, anchor, 0, 0, 0, 0, flags));
            Assert.IsTrue(SetWindowPosAfter(child.Handle, tray.Handle, 0, 0, 0, 0, flags));
            Assert.AreEqual(topmost, (GetWindowLong(tray.Handle, GWL_EXSTYLE) & 8) != 0, "Test tray band");
            int requests = 0;
            nint Redirect(nint hwnd, int message, nint wp, nint lp, ref bool handled)
            {
                // Emulate a shell boundary that accepts the request but places
                // the popup at the end of the allowed band, or leaves it below.
                if (message == 0x46 && tips.Any(t => t.Handle == System.Runtime.InteropServices.Marshal.ReadIntPtr(lp, IntPtr.Size)))
                {
                    requests++;
                    System.Runtime.InteropServices.Marshal.WriteIntPtr(lp, IntPtr.Size, clamped ? menu.Handle : tray.Handle);
                }
                return 0;
            }
            child.AddHook(Redirect);
            bool ok;
            try
            {
                ok = TaskbarDockService.AlignIndependent(binding, default, false);
                if (ok)
                {
                    int before = requests;
                    Assert.IsTrue(TaskbarDockService.AlignIndependent(binding, default, false, out bool changed));
                    Assert.IsFalse(changed, "An invisible gap alone must not trigger another reorder.");
                    Assert.AreEqual(before, requests);
                }
            }
            finally { child.RemoveHook(Redirect); }
            Assert.IsTrue(ok, $"The capsule must recover without a second click. Hidden anchors requested {requests} times.");
            var order = new List<nint>();
            Assert.IsTrue(EnumWindows((h, _) =>
            {
                if (h == tray.Handle || h == child.Handle || h == menu.Handle) order.Add(h);
                return true;
            }, 0));
            CollectionAssert.AreEqual(new[] { menu.Handle, child.Handle, tray.Handle }, order);
            Assert.AreEqual(topmost, (GetWindowLong(child.Handle, GWL_EXSTYLE) & 8) != 0);
            Assert.IsTrue(TaskbarWindow.MatchesNativePaintRegion((child.Handle, true, 6, 4, 320, 36)));
            Assert.AreNotEqual(child.Handle, GetForegroundWindow());
            Assert.IsTrue(requests <= 1, "Do not repeat the same rejected order.");
        }
        finally { foreach (var tip in tips) tip.Dispose(); }
    }

    [STATestMethod]
    public void Bug1386_StartTakingFocusFromFullscreenMayRaiseTrayAfterPopupWasRevealed()
    {
        using var menu = TestTrayDocking.VisibleTray("Start");
        using var tray = TestTrayDocking.VisibleTray("Tray");
        using var child = HiddenSource("Capsule", 800, 40);
        var dock = new TestDock();
        Assert.IsTrue(dock.DockAndPump(child.Handle, tray.Handle));
        var binding = TaskbarDockService.DockBinding.Capture(child.Handle, tray.Handle);

        // When the foreground event arrives the bar is still hidden by fullscreen.
        // Rebuilding its clip does not prevent Explorer from raising the tray later.
        Assert.IsFalse(TaskbarHostMessagePolicy.CanRecheckDock(false, null, binding));
        Assert.IsTrue(GetWindowRect(tray.Handle, out var area));
        var placement = new TaskbarWindow.NativePlacement();
        Assert.IsTrue(placement.TryMeasure(dock, binding, area, 1, null, out _, out bool deferred));
        Assert.IsFalse(deferred);
        Assert.IsTrue(dock.ApplyInputRegion(child.Handle, [new RECT { Left = 8, Top = 2, Right = 360, Bottom = 38 }]));
        Assert.IsTrue(TaskbarWindow.RevealDockedPopup(binding));
        Assert.IsTrue(TaskbarHostMessagePolicy.CanRecheckDock(IsWindowVisible(child.Handle), null, binding));
        const uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | 0x0200;
        Assert.IsTrue(SetWindowPos(menu.Handle, 0, 0, 0, 0, 0, flags));
        Assert.IsTrue(SetWindowPosAfter(child.Handle, menu.Handle, 0, 0, 0, 0, flags));
        Assert.IsTrue(SetWindowPosAfter(tray.Handle, menu.Handle, 0, 0, 0, 0, flags));
        Assert.IsTrue(TaskbarDockService.AlignIndependent(binding, default, false, out bool repaired));
        Assert.IsTrue(repaired);
        Assert.IsTrue(TaskbarWindow.MatchesNativePaintRegion((child.Handle, true, 8, 2, 360, 38)));
        Assert.AreNotEqual(child.Handle, GetForegroundWindow());

        var host = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Windows/TaskbarWindow.xaml.cs"));
        var coverage = host.Split("private void SetFullscreenGameFocused(")[1].Split("UpdateAudioSampling();")[0];
        StringAssert.Contains(coverage, "_recheckAfterFullscreen = covered ? null : _independentDock;");
        var reveal = host.Split("Visibility = target;")[1].Split("internal static bool RevealDockedPopup(")[0];
        StringAssert.Contains(reveal, "_recheckAfterFullscreen == shown");
        StringAssert.Contains(reveal, "_recheckAfterFullscreen = null;");
        StringAssert.Contains(reveal, "BeginDockOrderChecks(shown);");
        var unregister = host.Split("private void UnregisterTaskbarLocationHook()")[1].Split("private ")[0];
        StringAssert.Contains(unregister, "_recheckAfterFullscreen = null;");
    }

    [STATestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void Bug1390_DemotionMustNotOvertakeMenuBehindHiddenNeighbor(bool move, bool destroyed)
    {
        using var imeOwner = TestTrayDocking.VisibleTray("STA", 1, 1);
        using var menu = TestTrayDocking.VisibleTray("Menu");
        using var tip = HiddenSource("Hidden IME", 20, 20);
        using var tray = TestTrayDocking.VisibleTray("Tray");
        using var child = TestTrayDocking.VisibleTray("Capsule");
        var service = new TestDock();
        Assert.IsTrue(service.DockAndPump(child.Handle, tray.Handle));
        var binding = TaskbarDockService.DockBinding.Capture(child.Handle, tray.Handle);
        var neighbor = tip.Handle;
        const uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | 0x0200;
        Assert.IsTrue(SetWindowPos(menu.Handle, 0, 0, 0, 0, 0, flags));
        Assert.IsTrue(SetWindowPosAfter(neighbor, menu.Handle, 0, 0, 0, 0, flags));
        Assert.IsTrue(SetWindowPosAfter(tray.Handle, neighbor, 0, 0, 0, 0, flags));
        Assert.IsTrue(SetWindowPos(child.Handle, -1, 0, 0, 0, 0, flags));
        Assert.IsFalse(TaskbarDockService.SameDockBand(binding));
        Assert.IsTrue(GetWindowRect(tray.Handle, out var target));
        Assert.IsFalse(TaskbarDockService.IsClearOfTray(menu.Handle, target));
        Assert.IsTrue(TaskbarDockService.IsClearOfTray(neighbor, target));
        if (destroyed) tip.Dispose();

        // Only the first failed insert-after is injected. The actual layer
        // transition, current anchor, visibility and order are all native.
        Assert.IsTrue(TaskbarDockService.TryPositionWithoutNeighbor(binding, target, move,
            neighbor, destroyed ? 1400 : 5));
        Assert.IsTrue(TaskbarDockService.SameDockBand(binding));
        var order = new List<nint>();
        Assert.IsTrue(EnumWindows((h, _) =>
        {
            if (h == tray.Handle || h == child.Handle || h == menu.Handle) order.Add(h);
            return true;
        }, 0));
        CollectionAssert.AreEqual(new[] { menu.Handle, child.Handle, tray.Handle }, order);
        Assert.IsTrue(IsWindowVisible(child.Handle));
        Assert.AreNotEqual(child.Handle, GetForegroundWindow());
    }

    [STATestMethod]
    public void Bug1380_DemotionCannotLeaveCapsuleInFrontOfAnOverlappingMenu()
    {
        using var imeOwner = TestTrayDocking.VisibleTray("STA", 1, 1);
        using var menu = TestTrayDocking.VisibleTray("Menu");
        using var tray = TestTrayDocking.VisibleTray("Tray");
        using var child = TestTrayDocking.VisibleTray("Capsule");
        Assert.IsTrue(new TestDock().DockAndPump(child.Handle, tray.Handle));
        var binding = TaskbarDockService.DockBinding.Capture(child.Handle, tray.Handle);
        const uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | 0x0200;
        Assert.IsTrue(SetWindowPos(menu.Handle, 0, 0, 0, 0, 0, flags));
        Assert.IsTrue(SetWindowPosAfter(tray.Handle, menu.Handle, 0, 0, 0, 0, flags));
        Assert.IsTrue(SetWindowPos(child.Handle, -1, 0, 0, 0, 0, flags | SWP_HIDEWINDOW));
        Assert.IsFalse(TaskbarDockService.SameDockBand(binding));
        bool accepted = TaskbarDockService.TryPositionWithoutNeighbor(binding, default, false, menu.Handle, 5);
        Assert.IsTrue(TaskbarDockService.SameDockBand(binding));
        Assert.IsFalse(IsWindowVisible(child.Handle));
        var order = new List<nint>();
        Assert.IsTrue(EnumWindows((h, _) =>
        {
            if (h == tray.Handle || h == child.Handle || h == menu.Handle) order.Add(h);
            return true;
        }, 0));
        if (accepted) CollectionAssert.AreEqual(new[] { menu.Handle, child.Handle, tray.Handle }, order);
        Assert.AreEqual(menu.Handle, order[0], "Even on denial the menu must stay above the capsule.");
    }

    [STATestMethod]
    public void Bug1140_DeniedNeighborRespectsBothTrayBandsBeforeReveal()
    {
        using var tray = TestTrayDocking.VisibleTray("Independent tray");
        using var child = HiddenSource("Capsule", 150, 28);
        using var other = HiddenSource("Other popup", 100, 30);
        Assert.IsTrue(new TestDock().DockAndPump(child.Handle, tray.Handle));
        var binding = TaskbarDockService.DockBinding.Capture(child.Handle, tray.Handle);
        const uint flags = SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE;
        foreach (bool top in new[] { true, false })
        {
            Assert.IsTrue(SetWindowPos(child.Handle, top ? -2 : -1, 0, 0, 0, 0, flags));
            Assert.IsTrue(SetWindowPos(tray.Handle, top ? -1 : -2, 0, 0, 0, 0, flags));
            // Keep the foreign Z chain deterministic. Real always-on-top processes can insert
            // windows above the tray even during SetWindowPos. Apply the selected band to a real HWND.
            if (top)
            {
                Assert.IsTrue(GetWindowRect(tray.Handle, out var bounds));
                Assert.IsTrue(TaskbarDockService.AlignPastClearWindows(other.Handle, tray.Handle, true,
                    _ => 0, _ => true, h => TaskbarDockService.IsClearOfTray(h, bounds),
                    after => SetWindowPos(child.Handle, (int)after, 0, 0, 0, 0, flags) ? 0 : 5));
            }
            else
                Assert.IsTrue(TaskbarDockService.TryPositionWithoutNeighbor(binding, default, false, other.Handle, 5));
            Assert.AreEqual(top, (GetWindowLong(child.Handle, GWL_EXSTYLE) & 8) != 0);
            Assert.IsFalse(IsWindowVisible(child.Handle));
        }
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    [STATestMethod]
    public void Bug1365_OnlyCloakedShellSurfacesMayBeSkippedWhenBoundsOverlap()
    {
        using var tray = TestTrayDocking.VisibleTray("Tray");
        using var menu = TestTrayDocking.VisibleTray("Flyout");
        Assert.IsTrue(GetWindowRect(tray.Handle, out var rect));
        const int cloak = 13;
        foreach (int requested in new[] { 0, 1, 0 })
        {
            int value = requested;
            Assert.AreEqual(0, DwmSetWindowAttribute(menu.Handle, cloak, ref value, sizeof(int)));
            Assert.IsTrue(IsWindowVisible(menu.Handle));
            Assert.IsTrue(GetWindowRect(menu.Handle, out var current));
            Assert.AreEqual(rect, current);
            bool placed = false;
            bool result = TaskbarDockService.AlignPastClearWindows(menu.Handle, tray.Handle, false,
                _ => 0, _ => true, h => TaskbarDockService.IsClearOfTray(h, rect),
                _ => { placed = true; return 0; });
            Assert.AreEqual(requested == 1, result);
            Assert.AreEqual(result, placed);
        }
    }

    [STATestMethod]
    public void Bug1371_CloakedOwnerCannotSupplyFullscreenCoverageToItsPopup()
    {
        using var owner = new HwndSource(new HwndSourceParameters("Video owner", 800, 480)
        {
            WindowStyle = WS_POPUP, ExtendedWindowStyle = WS_EX_NOACTIVATE,
            PositionX = -24000, PositionY = -24000
        });
        using var popup = new HwndSource(new HwndSourceParameters("Video controls", 260, 36)
        {
            WindowStyle = WS_POPUP, ExtendedWindowStyle = WS_EX_NOACTIVATE,
            ParentWindow = owner.Handle, PositionX = -23900, PositionY = -23600
        });
        const uint show = SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER;
        Assert.IsTrue(SetWindowPos(owner.Handle, 0, 0, 0, 0, 0, show));
        Assert.IsTrue(SetWindowPos(popup.Handle, 0, 0, 0, 0, 0, show));
        var root = GetAncestor(popup.Handle, 3); // GA_ROOTOWNER
        Assert.AreEqual(owner.Handle, root);
        Assert.IsTrue(GetWindowRect(root, out var bounds));

        // The production policy excludes Melos itself. Model the player's PID only.
        int external = Environment.ProcessId + 1;
        foreach (int requested in new[] { 0, 1, 0 })
        {
            int cloak = requested;
            Assert.AreEqual(0, DwmSetWindowAttribute(root, 13, ref cloak, sizeof(int)));
            Assert.IsTrue(IsWindowVisible(root));
            Assert.IsTrue(GetWindowRect(root, out var current));
            Assert.AreEqual(bounds, current);
            Assert.AreEqual(requested == 0, FullscreenSuspensionPolicy.CanUseFullscreenOwner(
                external, external, GetWindowLong(root, GWL_EXSTYLE),
                DisplayMonitorService.IsVisibleOnDesktop(root), IsIconic(root), sameMonitor: true));
        }
    }

    [STATestMethod]
    public void Bug1365_DeniedOrderKeepsOnlyTheSameProvenVisibleViewport()
    {
        using var tray = TestTrayDocking.VisibleTray("Tray");
        using var child = HiddenSource("Capsule", 150, 28);
        using var menu = TestTrayDocking.VisibleTray("Flyout");
        var dock = new TestDock();
        Assert.IsTrue(dock.DockAndPump(child.Handle, tray.Handle));
        var binding = TaskbarDockService.DockBinding.Capture(child.Handle, tray.Handle);
        Assert.IsTrue(dock.TryGetTaskbarRect(tray.Handle, out var area));
        Assert.IsTrue(TaskbarDockService.AlignIndependent(binding, area, true));
        Assert.IsTrue(dock.ApplyInputRegion(child.Handle, [new RECT { Left = 4, Top = 3, Right = 127, Bottom = 37 }]));
        const uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE;
        Assert.IsTrue(SetWindowPos(child.Handle, -2, 0, 0, 0, 0, flags | SWP_SHOWWINDOW));
        var previous = new TaskbarWindow.TaskbarClientViewport(child.Handle, tray.Handle, area, 1);
        bool deny = true;
        var placement = new TaskbarWindow.NativePlacement
        {
            Align = (target, bounds, move) => deny
                ? TaskbarDockService.TryPositionWithoutNeighbor(target, bounds, move, menu.Handle, 5)
                : TaskbarDockService.AlignIndependent(target, bounds, move)
        };

        void Check(TaskbarWindow.TaskbarClientViewport? proof, bool expected)
        {
            bool ok = placement.TryMeasure(dock, binding, area, 1, proof, out var measured, out bool deferred);
            Assert.AreEqual(expected, ok);
            Assert.AreEqual(expected && deny, deferred);
            Assert.AreEqual(expected ? area : default, measured);
        }

        var unstable = area with { Top = area.Top + 1 };
        Assert.IsFalse(placement.TryMeasure(dock, binding, unstable, 1, previous, out _, out _));
        Assert.AreEqual(binding, placement.AwaitingOrder);
        placement.Invalidate();
        Assert.IsNull(placement.AwaitingOrder);
        Assert.IsFalse(placement.TryMeasure(dock, binding, unstable, 1, previous with { Parent = menu.Handle }, out _, out _));
        Assert.IsNull(placement.AwaitingOrder);
        Check(null, false);
        Check(previous with { Parent = menu.Handle }, false);
        Check(previous with { Child = menu.Handle }, false);
        Check(previous with { ClientOnScreen = default }, false);
        Check(previous with { DpiScale = 1.5 }, false);
        dock.Scale = 1.5;
        Check(previous, false);
        dock.Scale = 1;
        Check(previous, true);
        // A later paint-region check can still invalidate a deferred placement.
        Assert.AreEqual(binding, placement.AwaitingOrder);
        Assert.IsTrue(TaskbarWindow.MatchesNativePaintRegion((child.Handle, true, 4, 3, 127, 37)));
        Assert.IsTrue(IsWindowVisible(child.Handle));

        Assert.IsTrue(SetWindowPos(child.Handle, -1, 0, 0, 0, 0, flags));
        Assert.IsFalse(TaskbarDockService.SameDockBand(binding));
        // Force the demotion itself to fail. A successful demotion would already be safe.
        bool blockOrder = true;
        var failed = new TaskbarWindow.NativePlacement
        {
            Align = (target, bounds, move) => !blockOrder && TaskbarDockService.AlignIndependent(target, bounds, move)
        };
        Assert.IsFalse(failed.TryMeasure(dock, binding, area, 1, previous, out _, out _));
        // BUG-1377: a band transition invalidates the geometry proof for display.
        // Only that binding may schedule remeasurement while the host is collapsed.
        Assert.IsTrue(TaskbarHostMessagePolicy.CanRecheckDock(false, failed.AwaitingOrder, binding));
        Assert.IsFalse(TaskbarHostMessagePolicy.CanRecheckDock(false, failed.AwaitingOrder, binding with { Tray = menu.Handle }));
        Assert.IsTrue(SetWindowPos(child.Handle, -2, 0, 0, 0, 0, flags | SWP_HIDEWINDOW));
        Assert.IsFalse(failed.TryMeasure(dock, binding, area, 1, null, out _, out _));
        Assert.AreEqual(binding, failed.AwaitingOrder);
        // BUG-1378: a transitory geometry mismatch during the menu animation must
        // not disarm the next same-tray reorder after the six timer checks.
        Assert.IsFalse(failed.TryMeasure(dock, binding, unstable, 1, null, out _, out _));
        Assert.AreEqual(binding, failed.AwaitingOrder);
        Assert.IsFalse(IsWindowVisible(child.Handle));
        blockOrder = false;
        Assert.IsTrue(failed.TryMeasure(dock, binding, area, 1, null, out var recovered, out var deferred));
        Assert.IsFalse(deferred);
        Assert.AreEqual(area, recovered);
        Assert.IsFalse(IsWindowVisible(child.Handle), "Measurement must not reveal the popup.");
        Assert.IsFalse(TaskbarHostMessagePolicy.CanRecheckDock(false, failed.AwaitingOrder, binding));
        Assert.IsTrue(TaskbarHostMessagePolicy.CanRecheckDock(true, null, binding));
        // The first placement after leaving fullscreen has a measured viewport
        // but no visible child. A denial may only authorize another measurement.
        placement.Invalidate();
        Check(previous, false);
        Assert.IsTrue(TaskbarHostMessagePolicy.CanRecheckDock(false, placement.AwaitingOrder, binding));
        Assert.IsFalse(IsWindowVisible(child.Handle));
        Assert.IsTrue(SetWindowPos(child.Handle, -2, 0, 0, 0, 0, flags | SWP_SHOWWINDOW));
        deny = false;
        Check(previous, true);
        Assert.IsTrue(SetWindowPos(tray.Handle, 0, area.Left + 1, area.Top, 0, 0,
            SWP_NOZORDER | SWP_NOSIZE | SWP_NOACTIVATE));
        Check(previous, false);
    }

    [STATestMethod]
    public void Bug119_DestroyedTrayCannotPublishAndAReplacementCan()
    {
        var dock = new TestDock();
        var placement = new TaskbarWindow.NativePlacement();
        using var child = HiddenSource("Capsule", 150, 28);
        IntPtr previousChild = child.Handle;
        IntPtr previousParent;
        RECT initial;
        using (var parent = TestTrayDocking.VisibleTray("First"))
        {
            previousParent = parent.Handle;
            Assert.IsTrue(dock.DockAndPump(previousChild, previousParent));
            Assert.IsTrue(dock.TryGetTaskbarRect(previousParent, out initial));
            Assert.IsTrue(placement.TryMeasure(dock, TaskbarDockService.DockBinding.Capture(previousChild, previousParent), initial, 1, null, out _, out _));
        }
        Assert.AreEqual(previousChild, child.Handle, "Losing the tray must not destroy the popup.");
        Assert.IsFalse(dock.TryGetTaskbarRect(previousParent, out _));
        Assert.IsFalse(placement.TryMeasure(dock, TaskbarDockService.DockBinding.Capture(previousChild, previousParent), initial, 1, null, out _, out _));

        using var replacement = TestTrayDocking.VisibleTray("Replacement", 1200, 60);
        using var freshChild = HiddenSource("New capsule", 150, 28);
        dock.Scale = 1.5;
        Assert.IsTrue(dock.DockAndPump(freshChild.Handle, replacement.Handle));
        Assert.IsTrue(dock.TryGetTaskbarRect(replacement.Handle, out var current));
        Assert.IsTrue(placement.TryMeasure(dock, TaskbarDockService.DockBinding.Capture(freshChild.Handle, replacement.Handle), current, 1.5, null, out var fresh, out _));
        Assert.AreEqual(current, fresh);
    }

    [STATestMethod]
    public void Bug232_LateShellBroadcastRetainsAnAlreadyRecoveredWindowAndRepairsOnlyMissingOnes()
    {
        using var tray = HiddenSource("Already recovered", 960, 60);
        using var other = HiddenSource("Secondary", 1280, 48);
        using var child = HiddenSource("Ready capsule", 116, 38);
        var dock = new TestDock();
        Assert.IsTrue(dock.DockAndPump(child.Handle, tray.Handle));
        TaskbarRecoveryPolicy.Target[] targets = [new("A", tray.Handle), new("B", other.Handle)];
        var attached = BoundHost("a", child.Handle, tray.Handle);
        CollectionAssert.AreEqual(new[] { 0, -1 },
            TaskbarRecoveryPolicy.MatchHosts(targets, [attached, new("B", IntPtr.Zero)]));
        using var second = HiddenSource("Restored secondary", 76, 35);
        Assert.IsTrue(dock.DockAndPump(second.Handle, other.Handle));
        CollectionAssert.AreEqual(new[] { 0, 1 }, TaskbarRecoveryPolicy.MatchHosts(targets,
            [attached, BoundHost("B", second.Handle, other.Handle)]));

        var host = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Windows/MainWindow.xaml.cs"));
        var broadcast = host[host.IndexOf("msg == _taskbarCreatedMessage", StringComparison.Ordinal)..
            host.IndexOf("else if (msg == WM_DISPLAYCHANGE)", StringComparison.Ordinal)];
        StringAssert.Contains(broadcast, "ReconnectSystemSessions()");
        StringAssert.Contains(broadcast, "RequestTaskbarEnvironmentRecovery(preserveMatchingHosts: true)");
        var manual = host[host.IndexOf("void RequestTaskbarHostReload()", StringComparison.Ordinal)..
            host.IndexOf("private async Task RecoverTaskbarEnvironmentAsync", StringComparison.Ordinal)];
        StringAssert.Contains(manual, "RequestTaskbarEnvironmentRecovery(preserveMatchingHosts: false)");
    }

    [STATestMethod]
    public void Bug127_ClosedChildOnUnchangedTrayTriggersRecoveryButHiddenOneDoesNot()
    {
        using var tray = HiddenSource("Unchanged taskbar", 900, 52);
        var dock = new TestDock();
        var expected = TaskbarRecoveryPolicy.ResolveTargets(["A", "B", "C"],
            id => id == "C" ? IntPtr.Zero : tray.Handle);
        Assert.AreEqual(1, expected.Length, "The secondary monitor falls back to the primary tray.");
        using var child = HiddenSource("Hidden child", 80, 40);
        Assert.IsTrue(dock.DockAndPump(child.Handle, tray.Handle));
        Assert.IsFalse(TaskbarRecoveryPolicy.NeedsRebuild(expected, [BoundHost("a", child.Handle, tray.Handle)]));
        child.Dispose();
        Assert.IsTrue(dock.TryGetTaskbarRect(tray.Handle, out _));
        Assert.IsTrue(TaskbarRecoveryPolicy.NeedsRebuild(expected, [new("A", IntPtr.Zero)]));
        Assert.IsTrue(TaskbarRecoveryPolicy.NeedsRebuild(expected, []));
        Assert.IsFalse(TaskbarRecoveryPolicy.NeedsRebuild([], expected), "No repeated recovery while the shell is absent.");
        using var replacement = HiddenSource("Second child", 80, 40);
        Assert.IsTrue(dock.DockAndPump(replacement.Handle, tray.Handle));
        Assert.IsFalse(TaskbarRecoveryPolicy.NeedsRebuild(expected, [BoundHost("A", replacement.Handle, tray.Handle)]));
    }

    [TestMethod]
    public void Bug127_PartialRecoveryAndUnchangedCountsStillRequireMatchingParents()
    {
        var targets = TaskbarRecoveryPolicy.ResolveTargets(["A", "B"], id => id == "A" ? 1 : 2);
        Assert.IsTrue(TaskbarRecoveryPolicy.NeedsRebuild(targets, [new("A", 1)]));
        Assert.IsTrue(TaskbarRecoveryPolicy.NeedsRebuild(targets, [new("A", 1), new("B", 1)]));
        Assert.IsTrue(TaskbarRecoveryPolicy.NeedsRebuild(targets, [new("C", 1), new("B", 2)]));
        Assert.IsFalse(TaskbarRecoveryPolicy.NeedsRebuild(targets, targets));
    }

    private static TaskbarRecoveryPolicy.Target BoundHost(string device, nint popup, nint tray)
    {
        var binding = TaskbarDockService.DockBinding.Capture(popup, tray);
        Assert.IsTrue(binding.IsCurrent);
        Assert.AreEqual(IntPtr.Zero, GetParent(popup));
        return new(device, binding.Tray);
    }

    private static HwndSource HiddenSource(string name, int width, int height) =>
        new(new HwndSourceParameters(name, width, height) { WindowStyle = WS_POPUP });

    private sealed class TestDock() : TaskbarDockService(new DisplayMonitorService()), ITaskbarDockService
    {
        internal double Scale { get; set; } = 1;
        double ITaskbarDockService.GetTaskbarDpiScale(IntPtr taskbarHandle) => Scale;
    }
}
