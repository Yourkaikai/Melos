using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class TaskbarOccupiedAreaServiceTests
{
    [TestMethod]
    public void Bug1399_ShiftingStartDoesNotTurnOneSampleIntoTwo()
    {
        IReadOnlyList<TaskbarPrimaryRange>? pending = null;
        TaskbarPrimaryRange previous = default;
        TaskbarPrimaryRange[] sample = [new(12, 580)];
        TaskbarPrimaryRange Observe(TaskbarPrimaryRange[] raw, int start) => previous =
            TaskbarFreeRangeCalculator.SelectStable(raw, TaskbarBarPosition.Start, 140,
                previous, ref pending, liveStart: new(start, start + 46));

        Assert.AreEqual(0, Observe(sample, 200).Length);
        Assert.AreEqual(0, Observe(sample, 510).Length);
        Assert.AreEqual(new TaskbarPrimaryRange(12, 510), Observe(sample.ToArray(), 510));
        Assert.IsNull(pending);
        Assert.AreSame(sample, TaskbarFreeRangeCalculator.LimitSlots(sample, new(610, 656)));
        Assert.AreEqual(0, TaskbarFreeRangeCalculator.LimitSlots([new(220, 630)], new(200, 252)).Count);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Bug1399_StartCoversFirstGapButAnotherSlotIsStillFree(bool customAnchor)
    {
        IReadOnlyList<TaskbarPrimaryRange>? pending = null;
        TaskbarPrimaryRange? previous = default(TaskbarPrimaryRange);
        TaskbarPrimaryRange[] sample = customAnchor ? [new(12, 580)] : [new(220, 630), new(1340, 1720)];
        var expected = customAnchor ? new TaskbarPrimaryRange(12, 200) : new TaskbarPrimaryRange(1340, 1720);
        TaskbarPrimaryRange Observe(TaskbarPrimaryRange[] raw)
        {
            var chosen = TaskbarFreeRangeCalculator.SelectStable(raw,
                customAnchor ? TaskbarBarPosition.Center : TaskbarBarPosition.Start,
                customAnchor ? 140 : 300, previous, ref pending, customAnchor ? 400 : null, new(200, 252));
            previous = chosen;
            return chosen;
        }

        Assert.AreEqual(0, Observe(sample).Length);
        Assert.AreEqual(0, Observe(sample).Length, "Re-reading a cached array cannot count as independent evidence.");
        Assert.AreEqual(expected, Observe(sample.ToArray()));
        Assert.IsNull(pending);
        Assert.AreEqual(expected, Observe(sample.ToArray()));
        Assert.IsNull(pending, "No endless 380ms checks for a clipped preferred point.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bug1404_ChangedWindowChainRestartsOnceOnlyOnDesktop(bool elevated)
    {
        List<nint> windows = [];
        int calls = 0;
        nint? Above(nint hwnd) => hwnd == 5 && ++calls >= 2 ? 2 : hwnd - 1;
        Assert.AreEqual(!elevated, TaskbarOccupiedAreaProbe.TryReadStablePredecessors(5, windows, Above, () => elevated));
        Assert.AreEqual(elevated ? 2 : 4, calls);
        if (!elevated) CollectionAssert.AreEqual(new nint[] { 2, 1 }, windows);
        calls = 0;
        Assert.IsFalse(TaskbarOccupiedAreaProbe.TryReadStablePredecessors(5, windows,
            h => h == 5 && ++calls % 2 == 0 ? 1 : h - 1, () => false));
        Assert.AreEqual(4, calls);
    }

    [TestMethod]
    public void Bug1397_TrayMissingFromEnumerationDiscardsUntrustedWindowsAndChecksEveryLink()
    {
        List<nint> windows = [700, 800];
        Assert.IsTrue(TaskbarOccupiedAreaProbe.TryReadPredecessors(15, windows, h => h - 1));
        Assert.AreEqual(14, windows.Count);
        Assert.AreEqual((nint)14, windows[0]);
        Assert.AreEqual((nint)1, windows[^1]);
        Assert.IsFalse(TaskbarOccupiedAreaProbe.TryReadPredecessors(15, windows, h => h == 1 ? 15 : h - 1));
        Assert.IsTrue(TaskbarOccupiedAreaProbe.TryReadPredecessors(513, windows, h => h - 1));
        Assert.AreEqual(512, windows.Count);
        Assert.IsFalse(TaskbarOccupiedAreaProbe.TryReadPredecessors(514, windows, h => h - 1));
        int passes = 0;
        Assert.IsFalse(TaskbarOccupiedAreaProbe.TryReadPredecessors(15, windows,
            h => h == 4 && ++passes == 2 ? 0 : h - 1));
        Assert.IsFalse(TaskbarOccupiedAreaProbe.TryReadPredecessors(1, windows, _ => null));
        Assert.IsFalse(TaskbarOccupiedAreaProbe.TryReadPredecessors(15, windows, h => h == 1 ? null : h - 1));
        Assert.IsTrue(TaskbarOccupiedAreaProbe.TryReadPredecessors(1, windows, _ => 0));
        Assert.AreEqual(0, windows.Count);
    }

    [TestMethod]
    [DataRow(1.75, 257.14285714285717)]
    [DataRow(1.25, 360.005)]
    public void Bug1398_RoundedNativeClipCannotStealAButtonPixel(double scale, double width)
    {
        Assert.AreEqual(451, (int)Math.Ceiling(width * scale));
        Assert.AreEqual(450, AFMediaBar.Views.Windows.TaskbarWindow.FitPhysicalPixels(width, scale, 450));
        Assert.AreEqual(451, AFMediaBar.Views.Windows.TaskbarWindow.FitPhysicalPixels(width, scale, 500));
    }

    [TestMethod]
    [DataRow(0, 1.0)]
    [DataRow(-1920, 1.75)]
    public void Bug1398_PlayerOpeningRespectsLiveStartBeforeCachedIdleWidth(int origin, double dpi)
    {
        var tray = CreateRect(origin, 1032, origin + 1920, 1080);
        TaskbarPrimaryRange Limit(int x, TaskbarPrimaryRange slot) =>
            TaskbarFreeRangeCalculator.LimitBeforeStart(slot, TaskbarOccupiedAreaProbe.CenteredStartBounds(tray,
                CreateRect(origin + x, 1032, origin + x + 46, 1080), dpi));
        TaskbarPrimaryRange idle = new(12, 580);
        var clipped = Limit(206, idle);
        Assert.AreEqual(new TaskbarPrimaryRange(12, 206 - TaskbarOccupiedAreaProbe.ResolveOccupiedGapPixels(dpi)), clipped);
        Assert.AreEqual(clipped, Limit(550, clipped));
        Assert.AreEqual(idle, Limit(0, idle));
        Assert.AreEqual(default(TaskbarPrimaryRange), Limit(15, idle));
        Assert.AreEqual(new TaskbarPrimaryRange(700, 900), Limit(206, new(700, 900)));
    }

    [TestMethod]
    public void Bug1398_WaitingForSearchToMoveDoesNotReserveTheAnimationTarget()
    {
        TaskbarPrimaryRange idle = new(12, 580);
        var painted = ((nint)42, true, 12, 6, 61, 42);
        Assert.AreEqual(new TaskbarPrimaryRange(12, 61), AFMediaBar.Views.Windows.TaskbarWindow.PendingButtonSlot(
            idle, LayoutOrientation.Horizontal, 42, painted));
        Assert.AreEqual(0, AFMediaBar.Views.Windows.TaskbarWindow.PendingButtonSlot(
            idle, LayoutOrientation.Horizontal, 43, painted).Length);
        Assert.AreEqual(0, AFMediaBar.Views.Windows.TaskbarWindow.PendingButtonSlot(
            idle, LayoutOrientation.Horizontal, 42, null).Length);
        Assert.AreEqual(new TaskbarPrimaryRange(12, 42), AFMediaBar.Views.Windows.TaskbarWindow.PendingButtonSlot(
            idle, LayoutOrientation.Vertical, 42, painted));

        IReadOnlyList<TaskbarPrimaryRange>? pending = null;
        var capped = TaskbarFreeRangeCalculator.SelectStable([idle], TaskbarBarPosition.Start, 140, idle,
            ref pending, liveStart: new(200, 252));
        Assert.AreEqual(new TaskbarPrimaryRange(12, 200), capped);
        Assert.IsNull(pending, "A contradictory UIA reading must not keep asking for expansion.");
    }

    [TestMethod]
    [DataRow(6, 200, 35, 450, 35, 200)]
    [DataRow(152, 634, 6, 610, 152, 610)]
    public void Bug1398_ShiftingButtonsGiveUpOccupiedPixelsBeforeGrowing(
        int start, int end, int nextStart, int nextEnd, int safeStart, int safeEnd)
    {
        IReadOnlyList<TaskbarPrimaryRange>? pending = null;
        TaskbarPrimaryRange last = new(start, end);
        TaskbarPrimaryRange[] moved = [new(nextStart, nextEnd)];
        TaskbarPrimaryRange Observe(TaskbarPrimaryRange[] sample) => last =
            TaskbarFreeRangeCalculator.SelectStable(sample, TaskbarBarPosition.Start, 140, last, ref pending);

        Assert.AreEqual(new TaskbarPrimaryRange(safeStart, safeEnd), Observe(moved));
        Assert.AreEqual(last, Observe(moved));
        Assert.AreEqual(moved[0], Observe(moved.ToArray()));
        Assert.IsNull(pending);
    }

    [TestMethod]
    [DataRow(TaskbarBarPosition.Start)]
    [DataRow(TaskbarBarPosition.End)]
    [DataRow(TaskbarBarPosition.Center)]
    public void Bug1379_AnEmptySlotRecoversWithOnePixelOfRounding(TaskbarBarPosition position)
    {
        IReadOnlyList<TaskbarPrimaryRange>? pending = null;
        TaskbarPrimaryRange? last = new TaskbarPrimaryRange(6, 306);
        TaskbarPrimaryRange Observe(TaskbarPrimaryRange[] ranges)
        {
            var selected = TaskbarFreeRangeCalculator.SelectStable(ranges, position, 300, last, ref pending, 150);
            last = selected;
            return selected;
        }

        Assert.AreEqual(0, Observe([]).Length);
        var first = new TaskbarPrimaryRange[] { new(6, 306) };
        Assert.AreEqual(0, Observe(first).Length);
        Assert.AreEqual(0, Observe(first).Length, "Reusing the cached sample must not authorize a reveal.");
        for (int i = 0; i < 10; i++)
        {
            int edge = 7 - i % 2;
            Assert.AreEqual(new TaskbarPrimaryRange(7, 306), Observe([new(edge, edge + 300)]));
        }
        Assert.AreEqual(0, Observe([]).Length);
        Assert.AreEqual(0, Observe(first).Length);
        Assert.AreEqual(0, Observe([new(305, 605)]).Length, "A one-pixel intersection cannot restore the bar.");
    }

    [TestMethod]
    [DataRow(1160, 1219, 1160, 1607, 1224)]
    [DataRow(1150, 1270, 1150, 1405, 1214)]
    [DataRow(1150, 890, 1150, 1375, 1214)]
    [DataRow(1140, 1102, 1140, 1266, 1204)]
    [DataRow(1130, 971, 1128, 1162, 1200)]
    [DataRow(1120, 984, 1120, 1202, 1200)]
    public void Bug452_OnlyTheInputOwningSodaWidgetReservesSpace(int top, int left, int widgetTop, int right, int bottom)
    {
        var tray = CreateRect(0, top, 1920, 1200);
        var widget = CreateRect(left, widgetTop, right, bottom);
        const string name = "Chrome_WidgetWin_1";
        Assert.IsTrue(TaskbarOverlayOwnerPolicy.IsSodaTaskbarWidget("SodaMusic", name, widget, tray, true));
        Assert.IsFalse(TaskbarOverlayOwnerPolicy.IsSodaTaskbarWidget("SodaMusic", name, widget, tray, false));
        Assert.IsFalse(TaskbarOverlayOwnerPolicy.IsSodaTaskbarWidget("Other", name, widget, tray, true));
        Assert.IsFalse(TaskbarOverlayOwnerPolicy.IsSodaTaskbarWidget("SodaMusic", "Popup", widget, tray, true));
        Assert.IsFalse(TaskbarOverlayOwnerPolicy.IsSodaTaskbarWidget("SodaMusic", name, CreateRect(left, top - 20, right, bottom), tray, true));
        Assert.IsFalse(TaskbarOverlayOwnerPolicy.IsSodaTaskbarWidget("SodaMusic", name, CreateRect(left, top, right, 1400), tray, true));
        Assert.IsTrue(TaskbarOverlayRangePolicy.TryResolve(widget, tray, LayoutOrientation.Horizontal, out var range));
        Assert.AreEqual(new TaskbarPrimaryRange(left, right), range);
        Assert.IsTrue(TaskbarOccupiedAreaProbe.TryCalculateSafeRanges(1920, [new(0, 600)], [range], 4, 2, out var safe));
        Assert.IsTrue(safe.Any(r => r.Length >= 400));
        Assert.IsTrue(safe.All(r => r.End <= left || r.Start >= right));
    }

    [TestMethod]
    [DataRow(1.0)]
    [DataRow(1.25)]
    [DataRow(1.75)]
    [DataRow(2.0)]
    public void CrowdedTaskbarKeepsTheScaledSearchBoxOutOfThePlayerSlot(double dpiScale)
    {
        const int taskbarWidth = 3840;
        var tray = CreateRect(0, 2076, taskbarWidth, 2160);
        var search = new System.Windows.Rect(380, 2090, 220 * dpiScale, 56);
        var occupied = new List<TaskbarPrimaryRange>
        {
            new(300, 376),                         // Start button
            new((int)search.Right + 3, taskbarWidth) // App and system tray buttons
        };
        TaskbarOccupiedAreaProbe.AddAutomationRange(
            search, tray, LayoutOrientation.Horizontal, taskbarWidth, dpiScale, occupied);

        var free = TaskbarFreeRangeCalculator.Calculate(taskbarWidth, occupied, 20, 14);
        CollectionAssert.AreEqual(new[] { new TaskbarPrimaryRange(20, 286) }, free.ToArray());
    }

    [TestMethod]
    public void MatchingProbeResultIsCachedWithoutStartingAnotherProbe()
    {
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var service = new TaskbarOccupiedAreaService(probe);
        var rect = CreateRect(0, 0, 1000, 48);

        var pending = service.GetSafePrimaryRanges((IntPtr)1, rect, LayoutOrientation.Horizontal, 1, 20);
        probe.SucceedNext([new TaskbarPrimaryRange(100, 800)]);
        var cached = service.GetSafePrimaryRanges((IntPtr)1, rect, LayoutOrientation.Horizontal, 1, 20);

        Assert.AreEqual(0, pending.Count);
        Assert.AreEqual(1, probe.StartCount);
        Assert.AreEqual(1, cached.Count);
        Assert.AreEqual(new TaskbarPrimaryRange(100, 800), cached[0]);
    }

    [TestMethod]
    public void CompletedFullTaskbarIsDistinctFromPendingOrInvalidatedProbe()
    {
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var service = new TaskbarOccupiedAreaService(probe);
        var rect = CreateRect(0, 0, 1000, 48);
        var handle = new IntPtr(1);
        bool Read(out IReadOnlyList<TaskbarPrimaryRange> free) =>
            service.TryGetSafePrimaryRanges(handle, rect, LayoutOrientation.Horizontal, 1, 20, out free);

        Assert.IsFalse(Read(out _));
        probe.SucceedNext([]);
        Assert.IsTrue(Read(out var full));
        Assert.AreEqual(0, full.Count);
        service.InvalidateCache(handle);
        Assert.IsFalse(Read(out _));
        probe.SucceedNext([new(20, 920)]);
        Assert.IsTrue(Read(out var restored));
        Assert.AreEqual(900, restored.Single().Length);
    }

    [TestMethod]
    public void ConstrainedBarRestoresItsRequestedLengthOnlyAfterIndependentConfirmation()
    {
        IReadOnlyList<TaskbarPrimaryRange>? pending = null;
        var narrow = new TaskbarPrimaryRange(80, 160);
        var wide = new TaskbarPrimaryRange(80, 580);
        TaskbarPrimaryRange Select(IReadOnlyList<TaskbarPrimaryRange> ranges, TaskbarPrimaryRange? previous) =>
            TaskbarFreeRangeCalculator.SelectStable(ranges, TaskbarBarPosition.Start, 400, previous, ref pending);

        Assert.AreEqual(narrow, Select([narrow], wide));
        var first = new TaskbarPrimaryRange[] { new(25, 35), wide };
        Assert.AreEqual(narrow, Select(first, narrow));
        Assert.AreEqual(narrow, Select(first, narrow));
        Assert.AreEqual(narrow, Select([narrow], narrow));
        Assert.AreEqual(narrow, Select(first, narrow));
        Assert.AreEqual(wide, Select(first.ToArray(), narrow));
        Assert.AreEqual(default(TaskbarPrimaryRange), Select([], wide));
        Assert.AreEqual(default(TaskbarPrimaryRange), Select(first, default(TaskbarPrimaryRange)));
        Assert.AreEqual(new TaskbarPrimaryRange(82, 580),
            Select([new(82, 583)], default(TaskbarPrimaryRange)));
    }

    [TestMethod]
    public void TaskbarButtonMoveDiscardsItsOldProbeAndPreservesTheOtherMonitor()
    {
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var service = new TaskbarOccupiedAreaService(probe);
        var tray = CreateRect(0, 0, 1000, 48);
        var main = new IntPtr(1);
        var secondary = new IntPtr(2);
        IReadOnlyList<TaskbarPrimaryRange> Read(IntPtr handle) =>
            service.GetSafePrimaryRanges(handle, tray, LayoutOrientation.Horizontal, 1, 20);

        Read(main);
        Read(secondary);
        service.InvalidateCache(main);
        Read(main);
        probe.SucceedNext([new(20, 600)]);
        Assert.AreEqual(0, Read(main).Count);
        probe.SucceedNext([new(20, 800)]);
        probe.SucceedNext([new(20, 500)]);

        Assert.AreEqual(new TaskbarPrimaryRange(20, 500), Read(main).Single());
        Assert.AreEqual(new TaskbarPrimaryRange(20, 800), Read(secondary).Single());
        Assert.AreEqual(3, probe.StartCount);
    }

    [TestMethod]
    public void InvalidatedGenerationDoesNotPublishAnOlderProbeResult()
    {
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var service = new TaskbarOccupiedAreaService(probe);
        var rect = CreateRect(0, 0, 1000, 48);

        service.GetSafePrimaryRanges((IntPtr)1, rect, LayoutOrientation.Horizontal, 1, 20);
        service.InvalidateCache();
        probe.SucceedNext([new TaskbarPrimaryRange(100, 800)]);

        var afterInvalidation = service.GetSafePrimaryRanges((IntPtr)1, rect, LayoutOrientation.Horizontal, 1, 20);
        probe.SucceedNext([new TaskbarPrimaryRange(200, 700)]);
        var refreshed = service.GetSafePrimaryRanges((IntPtr)1, rect, LayoutOrientation.Horizontal, 1, 20);

        Assert.AreEqual(0, afterInvalidation.Count);
        Assert.AreEqual(2, probe.StartCount);
        Assert.AreEqual(new TaskbarPrimaryRange(200, 700), refreshed[0]);
    }

    [TestMethod]
    public void DifferentCacheKeyDoesNotExposeUnrelatedRanges()
    {
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var service = new TaskbarOccupiedAreaService(probe);
        var firstRect = CreateRect(0, 0, 1000, 48);
        var secondRect = CreateRect(0, 0, 1200, 48);

        service.GetSafePrimaryRanges((IntPtr)1, firstRect, LayoutOrientation.Horizontal, 1, 20);
        probe.SucceedNext([new TaskbarPrimaryRange(100, 800)]);
        var unrelated = service.GetSafePrimaryRanges((IntPtr)1, secondRect, LayoutOrientation.Horizontal, 1, 20);

        Assert.AreEqual(0, unrelated.Count);
        Assert.AreEqual(2, probe.StartCount);
    }

    [TestMethod]
    public void CompletedResultsRemainIndependentForTwoTaskbars()
    {
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var service = new TaskbarOccupiedAreaService(probe);
        var firstRect = CreateRect(0, 0, 1000, 48);
        var secondRect = CreateRect(1000, 0, 2200, 48);

        service.GetSafePrimaryRanges((IntPtr)1, firstRect, LayoutOrientation.Horizontal, 1, 20);
        probe.SucceedNext([new TaskbarPrimaryRange(100, 800)]);
        service.GetSafePrimaryRanges((IntPtr)2, secondRect, LayoutOrientation.Horizontal, 1.5, 30);
        probe.SucceedNext([new TaskbarPrimaryRange(200, 900)]);

        var first = service.GetSafePrimaryRanges((IntPtr)1, firstRect, LayoutOrientation.Horizontal, 1, 20);
        var second = service.GetSafePrimaryRanges((IntPtr)2, secondRect, LayoutOrientation.Horizontal, 1.5, 30);
        Assert.AreEqual(new TaskbarPrimaryRange(100, 800), first.Single());
        Assert.AreEqual(new TaskbarPrimaryRange(200, 900), second.Single());
        Assert.AreEqual(2, probe.StartCount);
    }

    [TestMethod]
    public void OnlyShellOwnedOverlaysCanBecomeTaskbarOccupiedAreas()
    {
        Assert.IsTrue(TaskbarOverlayOwnerPolicy.IsShellOwned("explorer"));
        Assert.IsTrue(TaskbarOverlayOwnerPolicy.IsShellOwned("SearchHost.exe"));
        Assert.IsFalse(TaskbarOverlayOwnerPolicy.IsShellOwned("SnippingTool"));
        Assert.IsFalse(TaskbarOverlayOwnerPolicy.IsShellOwned("ShareX.exe"));
        Assert.IsFalse(TaskbarOverlayOwnerPolicy.IsShellOwned(null));
    }

    [TestMethod]
    public void InProgressProbePreventsDuplicatePlatformProbeForTheSameTaskbar()
    {
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var service = new TaskbarOccupiedAreaService(probe);
        var rect = CreateRect(0, 0, 1000, 48);

        service.GetSafePrimaryRanges(
            (IntPtr)1,
            rect,
            LayoutOrientation.Horizontal,
            1,
            20);
        service.GetSafePrimaryRanges(
            (IntPtr)1,
            rect,
            LayoutOrientation.Horizontal,
            1,
            20);

        Assert.AreEqual(1, probe.StartCount);
    }

    [TestMethod]
    public void DifferentTaskbarsProbeIndependently()
    {
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var service = new TaskbarOccupiedAreaService(probe);

        service.GetSafePrimaryRanges(
            (IntPtr)1,
            CreateRect(0, 0, 1000, 48),
            LayoutOrientation.Horizontal,
            1,
            20);
        service.GetSafePrimaryRanges(
            (IntPtr)2,
            CreateRect(1000, 0, 1048, 1200),
            LayoutOrientation.Vertical,
            1.5,
            30);

        Assert.AreEqual(2, probe.StartCount);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void Bug435_OneColdRecheckSurvivesEitherFailureOrder(bool lateFailure, bool retryFails)
    {
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var service = new TaskbarOccupiedAreaService(probe);
        var owner = new ColdCheckQueue();
        var check = new TaskbarOccupiedAreaService.ColdProbeCheck(owner);
        var pending = new TaskbarFreeRangeCalculator.PendingProbe();
        int updates = 0;
        service.SafeRangesUpdated += (_, _) => updates++;
        bool Read(long now)
        {
            var confirmed = service.TryGetSafePrimaryRanges((IntPtr)1, CreateRect(0, 0, 1000, 48),
                LayoutOrientation.Horizontal, 1, 20, out _, out long id, coldCheck: check);
            if (pending.ShouldRecheck(confirmed, stable: false))
                check.Schedule();
            return pending.CanKeepPosition(confirmed, now, id);
        }

        Assert.IsTrue(Read(0));
        if (!lateFailure)
            probe.FailNext();
        check.Tick();
        Assert.IsTrue(Read(220));
        if (lateFailure)
        {
            Assert.AreEqual(1, probe.StartCount);
            probe.FailNext();
            Assert.AreEqual(1, probe.StartCount);
            owner.Flush();
        }
        Assert.AreEqual(2, probe.StartCount);
        Assert.AreEqual(0, updates);
        if (retryFails)
        {
            probe.FailNext();
            owner.Flush();
            Assert.AreEqual(2, probe.StartCount);
            Assert.IsFalse(Read(4000));
            probe.FailNext();
            owner.Flush();
            Assert.AreEqual(3, probe.StartCount);
            Assert.AreEqual(0, updates);
            return;
        }

        probe.SucceedNext([new(20, 920)]);
        Assert.IsTrue(Read(4000));
        Assert.AreEqual(1, updates);
        Assert.AreEqual(2, probe.StartCount);
    }

    [TestMethod]
    [DataRow("close")]
    [DataRow("tray")]
    [DataRow("generation")]
    [DataRow("resize")]
    [DataRow("other-monitor")]
    [DataRow("cancel-during-retry")]
    public void Bug435_CancelledOrReplacedColdProbeCannotRetryOrPublishItsRetry(string change)
    {
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var service = new TaskbarOccupiedAreaService(probe);
        var owner = new ColdCheckQueue();
        var check = new TaskbarOccupiedAreaService.ColdProbeCheck(owner);
        int updates = 0;
        service.SafeRangesUpdated += (_, _) => updates++;
        void Read(int handle = 1, int width = 1000) =>
            service.TryGetSafePrimaryRanges((IntPtr)handle, CreateRect(0, 0, width, 48),
                LayoutOrientation.Horizontal, 1, 20, out _, out _, coldCheck: check);
        Read();
        check.Schedule();
        check.Tick();
        Read();
        probe.FailNext();
        switch (change)
        {
            case "close": check.Cancel(); break;
            case "tray": service.InvalidateCache((IntPtr)1); break;
            case "generation": service.InvalidateCache(); break;
            case "resize": Read(width: 900); break;
            case "other-monitor": Read(handle: 2); break;
            case "cancel-during-retry":
                owner.Flush();
                check.Cancel();
                Read(handle: 2);
                check.Schedule();
                check.Tick();
                Read(handle: 2);
                probe.SucceedNext([new(20, 920)]);
                Assert.AreEqual(0, updates);
                probe.SucceedNext([new(25, 900)]);
                Assert.AreEqual(1, updates);
                Assert.AreEqual(3, probe.StartCount);
                return;
        }

        int starts = probe.StartCount;
        owner.Flush();
        Assert.AreEqual(starts, probe.StartCount);
        Assert.AreEqual(0, updates);
    }

    private sealed class ColdCheckQueue : SynchronizationContext
    {
        private readonly Queue<Action> _queue = new();
        public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue(() => d(state));
        public void Flush()
        {
            while (_queue.TryDequeue(out var callback))
                callback();
        }
    }

    [TestMethod]
    public void Bug1400_FlyoutExitWakesOnlyTheAffectedTrayOnceDuringBackoff()
    {
        long now = 100;
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var service = new TaskbarOccupiedAreaService(probe) { Ticks = () => now };
        var rect = CreateRect(0, 0, 1920, 48);
        void Read(nint tray) => service.GetSafePrimaryRanges(tray, rect, LayoutOrientation.Horizontal, 1, 6);

        foreach (int wait in new[] { 0, 500, 1000, 2000, 0 })
        {
            Read(1);
            Read(2);
            probe.FailNext();
            probe.FailNext();
            now += wait;
        }
        Read(1);
        Assert.AreEqual(10, probe.StartCount);
        service.WakeAfterShellChange(1);
        Read(1);
        Read(2);
        service.WakeAfterShellChange(1);
        Read(1);
        Assert.AreEqual(11, probe.StartCount);
        probe.FailNext();
        now += 288;
        service.WakeAfterShellChange(1);
        Read(1);
        Assert.AreEqual(11, probe.StartCount);
        now += 2712;
        Read(1);
        Read(2);
        Assert.AreEqual(11, probe.StartCount, "Preserve the original four second retry delay after another miss.");
        service.WakeAfterShellChange(1);
        Read(1);
        probe.SucceedNext([new(12, 200)]);
        Read(1);
        Assert.AreEqual(12, probe.StartCount);
    }

    [TestMethod]
    public void Bug1401_ExitWhileProbeIsInFlightCannotSpendRecoveryBeforeItFails()
    {
        long now = 100;
        var owner = new ColdCheckQueue();
        var recovery = new TaskbarOccupiedAreaService.ColdProbeCheck(owner);
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var service = new TaskbarOccupiedAreaService(probe) { Ticks = () => now };
        var rect = CreateRect(0, 2076, 3840, 2160);
        void Read(nint tray) => service.GetSafePrimaryRanges(tray, rect, LayoutOrientation.Horizontal, 1.75, 10);
        foreach (int wait in new[] { 0, 500, 1000, 2000, 4000 })
        {
            Read(1);
            Read(2);
            probe.FailNext();
            probe.FailNext();
            now += wait;
        }
        Read(1);
        Read(2);
        service.WakeAfterShellChange(1, recovery);
        Read(1);
        Assert.AreEqual(12, probe.StartCount, "Do not replace a running probe.");
        probe.FailNext();
        probe.FailNext();
        Read(2);
        Assert.AreEqual(12, probe.StartCount);
        owner.Flush();
        Assert.AreEqual(13, probe.StartCount, "The tray returned just before the stale failure arrived.");
        service.WakeAfterShellChange(1, recovery);
        probe.FailNext();
        now += 288;
        owner.Flush();
        Read(1);
        Assert.AreEqual(13, probe.StartCount, "An event burst must not create a retry loop.");
        now += 272;
        service.WakeAfterShellChange(1, recovery);
        Read(1);
        Assert.AreEqual(14, probe.StartCount);
        probe.SucceedNext([new(10, 904)]);
        Assert.AreEqual(new TaskbarPrimaryRange(10, 904),
            service.GetSafePrimaryRanges(1, rect, LayoutOrientation.Horizontal, 1.75, 10).Single());
    }

    [TestMethod]
    public async Task Bug1401_RestoredTrayNeedsPublicationEvenIfPendingResultReproducesTheOldSlot()
    {
        var owner = new ColdCheckQueue();
        var recovery = new TaskbarOccupiedAreaService.ColdProbeCheck(owner);
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var service = new TaskbarOccupiedAreaService(probe);
        var rect = CreateRect(0, 2076, 3840, 2160);
        void Read() => service.GetSafePrimaryRanges(1, rect, LayoutOrientation.Horizontal, 1.75, 10);
        var slot = new TaskbarPrimaryRange(10, 904);
        int updates = 0;
        service.SafeRangesUpdated += (_, _) => ++updates;
        Read();
        probe.SucceedNext([slot]);
        await Task.Delay(400); // expire the 350 ms cache before joining a normal refresh
        Read();
        service.WakeAfterShellChange(1, recovery);
        probe.SucceedNext([slot]);
        Assert.AreEqual(2, updates);
        Read();
        Assert.AreEqual(2, probe.StartCount);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Bug1401_DetachOrTrayReplacementRetiresPostedShellRetry(bool detach)
    {
        var owner = new ColdCheckQueue();
        var recovery = new TaskbarOccupiedAreaService.ColdProbeCheck(owner);
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var service = new TaskbarOccupiedAreaService(probe);
        service.GetSafePrimaryRanges(1, CreateRect(0, 2076, 3840, 2160), LayoutOrientation.Horizontal, 1.75, 10);
        service.WakeAfterShellChange(1, recovery);
        probe.FailNext();
        if (detach) recovery.Cancel();
        else service.InvalidateCache(1);
        owner.Flush();
        Assert.AreEqual(1, probe.StartCount);
    }

    [TestMethod]
    public void FailedProbeAllowsLaterRetry()
    {
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var service = new TaskbarOccupiedAreaService(probe);
        var rect = CreateRect(0, 0, 1000, 48);

        service.GetSafePrimaryRanges((IntPtr)1, rect, LayoutOrientation.Horizontal, 1, 20);
        probe.FailNext();
        service.GetSafePrimaryRanges((IntPtr)1, rect, LayoutOrientation.Horizontal, 1, 20);

        Assert.AreEqual(2, probe.StartCount);
    }

    [TestMethod]
    public void PublishedRangesRaiseAnImmediateTaskbarSpecificUpdate()
    {
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var service = new TaskbarOccupiedAreaService(probe);
        TaskbarSafeRangesUpdatedEventArgs? updated = null;
        service.SafeRangesUpdated += (_, args) => updated = args;
        var rect = CreateRect(0, 0, 1000, 48);

        service.GetSafePrimaryRanges((IntPtr)7, rect, LayoutOrientation.Horizontal, 1.25, 20);
        probe.SucceedNext([new TaskbarPrimaryRange(320, 900)]);

        Assert.IsNotNull(updated);
        Assert.AreEqual((IntPtr)7, updated.TaskbarHandle);
        Assert.AreEqual(LayoutOrientation.Horizontal, updated.Orientation);
        Assert.AreEqual(new TaskbarPrimaryRange(320, 900), updated.Ranges.Single());
    }

    [TestMethod]
    [DataRow(500)]
    [DataRow(800)]
    public void Bug1403_SlowReadSurvivesRepeatedUnchangedNotifications(int latencyMs)
    {
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var started = DateTime.UtcNow;
        var now = started;
        var service = new TaskbarOccupiedAreaService(probe) { UtcNow = () => now, IsTrayShellElevated = _ => false };
        var rect = CreateRect(0, 2076, 3840, 2160);
        IReadOnlyList<TaskbarPrimaryRange> Read() =>
            service.GetSafePrimaryRanges(1, rect, LayoutOrientation.Horizontal, 1.75, 10);

        Assert.IsFalse(service.HasPendingRead(1));
        Read();
        for (int ms = 350; ms < latencyMs; ms += 350)
        {
            now = started.AddMilliseconds(ms);
            Assert.IsTrue(service.HasPendingRead(1));
            Assert.IsFalse(service.HasPendingRead(2));
            Read();
        }
        now = started.AddMilliseconds(latencyMs);
        probe.SucceedNext([new(10, 904)]);
        Assert.IsFalse(service.HasPendingRead(1));
        Assert.AreEqual(new TaskbarPrimaryRange(10, 904), Read().Single());
        Assert.AreEqual(1, probe.StartCount);
    }

    [TestMethod]
    public void Bug1403_ExpiredAndRetiredReadsCannotDeferTrailingRefresh()
    {
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var started = DateTime.UtcNow;
        var now = started;
        var service = new TaskbarOccupiedAreaService(probe) { UtcNow = () => now, IsTrayShellElevated = _ => false };
        var rect = CreateRect(0, 0, 1200, 48);
        void Read(nint tray) => service.GetSafePrimaryRanges(tray, rect, LayoutOrientation.Horizontal, 1, 10);

        Read(1);
        now = started.AddMilliseconds(TaskbarOccupiedAreaProbe.WorkerHardTimeoutMilliseconds);
        Assert.IsTrue(service.HasPendingRead(1));
        now = now.AddMilliseconds(1);
        Assert.IsFalse(service.HasPendingRead(1));
        Read(1);
        Read(2);
        probe.SucceedNext([new(10, 1000)]); // The expired callback cannot retire its successor.
        Assert.IsTrue(service.HasPendingRead(1));
        service.ResumeAfterShellElevation(1);
        Assert.IsFalse(service.HasPendingRead(1));
        Assert.IsTrue(service.HasPendingRead(2));
        service.InvalidateCache();
        Assert.IsFalse(service.HasPendingRead(2));
        Read(2);
        Assert.IsTrue(service.HasPendingRead(2));
        now = started;
        Assert.IsFalse(service.HasPendingRead(2));
    }

    [TestMethod]
    public void Bug1403_CancelledShellRetryDoesNotHoldButtonRefresh()
    {
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var owner = new ColdCheckQueue();
        var recovery = new TaskbarOccupiedAreaService.ColdProbeCheck(owner);
        var service = new TaskbarOccupiedAreaService(probe) { IsTrayShellElevated = _ => false };
        service.GetSafePrimaryRanges(1, CreateRect(0, 0, 1200, 48), LayoutOrientation.Horizontal, 1, 10);
        service.WakeAfterShellChange(1, recovery);
        probe.FailNext();
        owner.Flush();
        Assert.AreEqual(2, probe.StartCount);
        Assert.IsTrue(service.HasPendingRead(1));
        recovery.Cancel();
        Assert.IsFalse(service.HasPendingRead(1));
    }

    [TestMethod]
    public void Bug1403_LongSearchFreezesHealthySlotAndExitRevalidatesOnlyThatTray()
    {
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var now = DateTime.UtcNow;
        bool elevated = false;
        var service = new TaskbarOccupiedAreaService(probe)
        {
            IsTrayShellElevated = tray => tray == 1 && elevated,
            UtcNow = () => now
        };
        int updates = 0;
        service.SafeRangesUpdated += (_, args) => { if (args.TaskbarHandle == 1) updates++; };
        var rect = CreateRect(0, 2076, 3840, 2160);
        var slot = new TaskbarPrimaryRange(10, 904);
        IReadOnlyList<TaskbarPrimaryRange> Read(nint tray) =>
            service.GetSafePrimaryRanges(tray, rect, LayoutOrientation.Horizontal, 1.75, 10);

        Read(1);
        probe.SucceedNext([slot]);
        elevated = true;
        for (int i = 0; i < 20; i++)
        {
            now = now.AddMilliseconds(500);
            Assert.AreEqual(slot, Read(1).Single());
        }
        Assert.AreEqual(1, probe.StartCount);
        Read(2);
        probe.SucceedNext([new(10, 680)]);
        elevated = false;
        service.ResumeAfterShellElevation(1);
        Assert.AreEqual(0, Read(1).Count);
        Assert.AreEqual(new TaskbarPrimaryRange(10, 680), Read(2).Single());
        Assert.AreEqual(3, probe.StartCount);
        probe.SucceedNext([slot]);
        Assert.AreEqual(2, updates, "The matching coordinates after Escape still need a new placement.");
    }

    [TestMethod]
    public void Bug1403_ColdSuspensionsDoNotCountAsFailuresOrBlockTheFirstValidMeasurement()
    {
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var service = new TaskbarOccupiedAreaService(probe) { IsTrayShellElevated = _ => true, Ticks = () => 100 };
        int updates = 0;
        service.SafeRangesUpdated += (_, _) => updates++;
        var rect = CreateRect(0, 0, 1200, 48);
        bool Read() => service.TryGetSafePrimaryRanges(1, rect, LayoutOrientation.Horizontal, 1, 10, out _);
        for (int i = 0; i < 4; i++)
        {
            Assert.IsFalse(Read());
            Assert.AreEqual(i + 1, probe.StartCount);
            if (i % 2 == 0) probe.SuspendNext();
            else probe.FailNext();
        }
        Assert.AreEqual(0, updates);
        Assert.IsFalse(Read());
        probe.SucceedNext([new(10, 420)]);
        Assert.IsTrue(Read());
        Assert.AreEqual(1, updates);
    }

    [TestMethod]
    [DataRow("success")]
    [DataRow("failure")]
    [DataRow("suspension")]
    public void Bug1403_PreExitCallbacksCannotOverwriteOrRemoveTheNewRead(string completion)
    {
        var probe = new FakeTaskbarOccupiedAreaProbe();
        bool elevated = true;
        var service = new TaskbarOccupiedAreaService(probe) { IsTrayShellElevated = _ => elevated };
        var rect = CreateRect(0, 0, 1200, 48);
        int updates = 0;
        service.SafeRangesUpdated += (_, _) => updates++;
        IReadOnlyList<TaskbarPrimaryRange> Read() =>
            service.GetSafePrimaryRanges(1, rect, LayoutOrientation.Horizontal, 1, 10);

        Read();
        elevated = false;
        service.ResumeAfterShellElevation(1);
        Read();
        if (completion == "success") probe.SucceedNext([new(10, 1120)]);
        else if (completion == "failure") probe.FailNext();
        else probe.SuspendNext();
        Assert.AreEqual(0, updates);
        Assert.AreEqual(0, Read().Count);
        Assert.AreEqual(2, probe.StartCount);
        probe.SucceedNext([new(10, 430)]);
        Assert.AreEqual(new TaskbarPrimaryRange(10, 430), Read().Single());
        Assert.AreEqual(1, updates);
    }

    [TestMethod]
    public void Bug1403_ElevatedRefreshCannotDestroyAHealthySlotOrRenewItsAge()
    {
        var probe = new FakeTaskbarOccupiedAreaProbe();
        bool elevated = false;
        var now = DateTime.UtcNow;
        var service = new TaskbarOccupiedAreaService(probe) { IsTrayShellElevated = _ => elevated, UtcNow = () => now };
        var rect = CreateRect(0, 0, 1200, 48);
        var slot = new TaskbarPrimaryRange(10, 430);
        IReadOnlyList<TaskbarPrimaryRange> Read() =>
            service.GetSafePrimaryRanges(1, rect, LayoutOrientation.Horizontal, 1, 10);

        Read();
        probe.SucceedNext([slot]);
        now = now.AddMilliseconds(400);
        Read();
        elevated = true;
        probe.SucceedNext([]);
        Assert.AreEqual(slot, Read().Single());
        elevated = false; // No explicit exit wake: a normal read must now start a refresh.
        Read();
        Assert.AreEqual(3, probe.StartCount);
    }

    [TestMethod]
    public void Bug1403_RealFailureDropsStaleGraceAndIdenticalRecoveryStillWakesTheWindow()
    {
        var probe = new FakeTaskbarOccupiedAreaProbe();
        var now = DateTime.UtcNow;
        var service = new TaskbarOccupiedAreaService(probe) { IsTrayShellElevated = _ => false, UtcNow = () => now };
        var rect = CreateRect(0, 0, 1200, 48);
        int updates = 0;
        service.SafeRangesUpdated += (_, _) => updates++;
        bool Read(TimeSpan? maxAge = null) =>
            service.TryGetSafePrimaryRanges(1, rect, LayoutOrientation.Horizontal, 1, 10, out _, maxAge);

        Assert.IsFalse(Read());
        probe.SucceedNext([new(10, 430)]);
        now = now.AddMilliseconds(400);
        Assert.IsTrue(Read(), "Normal refresh can still use the previous slot.");
        probe.FailNext();
        Assert.IsFalse(Read());
        Assert.IsFalse(Read(TimeSpan.FromSeconds(8)), "A longer cache preference must not revive a failed slot.");
        probe.SucceedNext([new(10, 430)]);
        Assert.AreEqual(2, updates);
        Assert.IsTrue(Read());
        now = now.AddSeconds(6);
        Assert.IsFalse(Read());
        probe.SucceedNext([new(10, 430)]);
        Assert.AreEqual(3, updates, "An expired result must wake a waiter even without a recorded failure.");
    }

    private static NativeMethods.RECT CreateRect(int left, int top, int right, int bottom)
    {
        return new NativeMethods.RECT
        {
            Left = left,
            Top = top,
            Right = right,
            Bottom = bottom
        };
    }

    /// <summary>
    /// 盖在任务栏上的外部窗口（Windows 10 的搜索框与任务视图）要计入占用，而浮层与桌面窗口不能计入。
    /// Foreign windows lying over the taskbar (the Windows 10 search box and Task View) count as occupied; flyouts and the desktop
    /// must not.
    /// </summary>
    [TestMethod]
    public void OverlayRangePolicyAcceptsTaskbarBandWindowsAndRejectsFlyouts()
    {
        var taskbar = CreateRect(0, 1392, 2560, 1440);

        // Windows 10 的搜索框：高度与任务栏相当，横向只占一小段。
        // The Windows 10 search box: about as tall as the taskbar and only a short stretch of it.
        Assert.IsTrue(TaskbarOverlayRangePolicy.TryResolve(
            CreateRect(48, 1392, 248, 1440), taskbar, LayoutOrientation.Horizontal, out var searchBox));
        Assert.AreEqual(new TaskbarPrimaryRange(48, 248), searchBox);

        // 搜索宿主窗口比任务栏高得多（展开后的搜索结果会与任务栏同处一个窗口）时不接受：它与"开始菜单打开"在几何上无法区分，
        // 接受它会让空闲区间消失、媒体栏跳到最左边，而在菜单关闭后又跳回来。
        // A search host window far taller than the taskbar (expanded results share the window with the box) is not accepted: it is
        // geometrically indistinguishable from "the Start menu is open", and accepting it would wipe out the free ranges, push the bar
        // to the far left, and bounce it back once the menu closes.
        Assert.IsFalse(TaskbarOverlayRangePolicy.TryResolve(
            CreateRect(48, 900, 248, 1440), taskbar, LayoutOrientation.Horizontal, out _, out var tooTall));
        Assert.AreEqual(TaskbarOverlayRejection.TooTall, tooTall);

        // 比任务栏高一些（6 倍以内）仍然接受：Windows 10 的搜索宿主窗口未必恰好与任务栏等高。
        // Somewhat taller than the taskbar (within six times) is still accepted: the Windows 10 search host is not necessarily exactly
        // as tall as the taskbar.
        Assert.IsTrue(TaskbarOverlayRangePolicy.TryResolve(
            CreateRect(48, 1300, 248, 1440), taskbar, LayoutOrientation.Horizontal, out var tallerSearchBox));
        Assert.AreEqual(new TaskbarPrimaryRange(48, 248), tallerSearchBox);

        // 开始菜单：比任务栏高得多，不是任务栏的一部分。
        // The Start menu: far taller than the taskbar, so not part of it.
        Assert.IsFalse(TaskbarOverlayRangePolicy.TryResolve(
            CreateRect(0, 700, 700, 1440), taskbar, LayoutOrientation.Horizontal, out _));

        // 占掉任务栏大半宽度（全宽浮层）：计入会让空闲区间归零，媒体栏反而跳到最左边。
        // A window taking most of the taskbar's width (a full-width flyout): counting it would leave no free range and push the bar
        // to the far left.
        Assert.IsFalse(TaskbarOverlayRangePolicy.TryResolve(
            CreateRect(100, 1392, 2400, 1440), taskbar, LayoutOrientation.Horizontal, out _, out var tooWide));
        Assert.AreEqual(TaskbarOverlayRejection.TooWide, tooWide);

        // 桌面窗口：尺寸远超任务栏。
        // The desktop window: far larger than the taskbar.
        Assert.IsFalse(TaskbarOverlayRangePolicy.TryResolve(
            CreateRect(0, 0, 2560, 1440), taskbar, LayoutOrientation.Horizontal, out _));

        // 只是擦到任务栏底边（横轴只重叠 6 / 48 像素）。
        // Merely grazing the taskbar's bottom edge: only 6 of the taskbar's 48 pixels overlap on the cross axis.
        Assert.IsFalse(TaskbarOverlayRangePolicy.TryResolve(
            CreateRect(100, 1434, 300, 1500), taskbar, LayoutOrientation.Horizontal, out _));

        // 完全在任务栏外。
        // Entirely outside the taskbar.
        Assert.IsFalse(TaskbarOverlayRangePolicy.TryResolve(
            CreateRect(100, 1200, 300, 1300), taskbar, LayoutOrientation.Horizontal, out _));

        // 竖向任务栏用同一套判断，只是主轴换成纵轴。
        // A vertical taskbar uses the same rules with the primary axis turned.
        var vertical = CreateRect(0, 0, 48, 1440);
        Assert.IsTrue(TaskbarOverlayRangePolicy.TryResolve(
            CreateRect(0, 48, 48, 248), vertical, LayoutOrientation.Vertical, out var verticalRange));
        Assert.AreEqual(new TaskbarPrimaryRange(48, 248), verticalRange);
    }

    /// <summary>
    /// 位置偏好 MUST 在放得下的区间里选：空闲区间里可能有比媒体栏还窄的缝隙，取它会把媒体栏压成细条。
    /// The position preference MUST choose among the ranges that fit: a free range can be narrower than the bar, and picking it would
    /// squash the bar into a sliver.
    /// </summary>
    [TestMethod]
    public void FreeRangeSelectionSkipsRangesTooNarrowForTheBar()
    {
        IReadOnlyList<TaskbarPrimaryRange> ranges =
        [
            new TaskbarPrimaryRange(50, 90),
            new TaskbarPrimaryRange(300, 900),
            new TaskbarPrimaryRange(1000, 1800)
        ];

        Assert.AreEqual(
            new TaskbarPrimaryRange(300, 900),
            TaskbarFreeRangeCalculator.Select(ranges, TaskbarBarPosition.Start, requiredPrimaryPixels: 300));
        Assert.AreEqual(
            new TaskbarPrimaryRange(1000, 1800),
            TaskbarFreeRangeCalculator.Select(ranges, TaskbarBarPosition.End, requiredPrimaryPixels: 300));
        Assert.AreEqual(
            new TaskbarPrimaryRange(1000, 1800),
            TaskbarFreeRangeCalculator.Select(ranges, TaskbarBarPosition.Center, requiredPrimaryPixels: 300));

        // 没有任何区间放得下时退回最长的那个，而不是最左边那条缝。
        // When nothing fits, the longest range wins rather than the leftmost sliver.
        Assert.AreEqual(
            new TaskbarPrimaryRange(1000, 1800),
            TaskbarFreeRangeCalculator.Select(ranges, TaskbarBarPosition.Start, requiredPrimaryPixels: 2000));

        // Explicitly omitting the size constraint preserves raw position preference.
        Assert.AreEqual(
            new TaskbarPrimaryRange(50, 90),
            TaskbarFreeRangeCalculator.Select(ranges, TaskbarBarPosition.Start, requiredPrimaryPixels: 0));
        Assert.AreEqual(
            new TaskbarPrimaryRange(1000, 1800),
            TaskbarFreeRangeCalculator.Select(ranges, TaskbarBarPosition.End, requiredPrimaryPixels: 0));
        Assert.AreEqual(
            new TaskbarPrimaryRange(1000, 1800),
            TaskbarFreeRangeCalculator.Select(ranges, TaskbarBarPosition.Center, requiredPrimaryPixels: 0));
    }

    [TestMethod]
    public void StableSelectionIsKeptWhileTheLatestSafeRangeStillContainsIt()
    {
        IReadOnlyList<TaskbarPrimaryRange> expandedRanges =
        [
            new TaskbarPrimaryRange(20, 1000),
            new TaskbarPrimaryRange(1200, 1900)
        ];
        var previous = new TaskbarPrimaryRange(360, 1000);

        Assert.IsTrue(TaskbarFreeRangeCalculator.TryKeepSelection(
            expandedRanges,
            previous,
            requiredPrimaryPixels: 500,
            out var kept));
        Assert.AreEqual(previous, kept);
    }

    [TestMethod]
    public void StableSelectionIsRejectedWhenItIsNoLongerSafeOrNoLongerFits()
    {
        IReadOnlyList<TaskbarPrimaryRange> movedRanges = [new TaskbarPrimaryRange(20, 700)];
        var previous = new TaskbarPrimaryRange(360, 1000);

        Assert.IsFalse(TaskbarFreeRangeCalculator.TryKeepSelection(
            movedRanges,
            previous,
            requiredPrimaryPixels: 500,
            out _));
        Assert.IsFalse(TaskbarFreeRangeCalculator.TryKeepSelection(
            [new TaskbarPrimaryRange(20, 1200)],
            previous,
            requiredPrimaryPixels: 800,
            out _));
    }

    /// <summary>
    /// 拖动写回的偏移 MUST 与放置时的加法基准一致：否则媒体栏会与鼠标差出"空闲区间起点 − 边缘留白"，
    /// 自动避让打开、区间起点不在最左边时表现为"拖不动/位置和鼠标不对应"。
    /// The offset written by a drag MUST share the base the placement adds it to: otherwise the bar misses the mouse by
    /// "free range start - edge padding", which with "avoid icons" on and a range that does not start at the left edge is exactly what
    /// makes dragging feel broken.
    /// </summary>
    [TestMethod]
    public void DragOffsetRoundTripsIntoThePlacedPosition()
    {
        // 空闲区间从 625 开始（Windows 11 / 自动避让打开时的实测起点），媒体栏宽 400，鼠标把它的左边拖到 900。
        // The free range starts at 625 (measured on Windows 11 with "avoid icons" on), the bar is 400 wide, and the mouse drags its left
        // edge to 900.
        const int rangeStart = 625;
        const int rangeEnd = 2118;
        const int primarySize = 400;
        const int desired = 900;

        var padding = TaskbarBarPlacementCalculator.ResolveManualPadding(desired, rangeStart, rangeEnd, primarySize);
        var placement = TaskbarBarPlacementCalculator.Calculate(
            primaryLength: 2560,
            primarySize,
            crossLength: 48,
            crossSize: 44,
            preferredRange: new TaskbarPrimaryRange(rangeStart, rangeEnd),
            position: TaskbarBarPosition.Start,
            manualPadding: padding,
            crossAxisOffsetDip: 0,
            dpiScale: 1,
            edgePadding: 4);

        Assert.AreEqual(desired, placement.Primary, "the bar must land exactly where the mouse asked");

        // 拖到区间外时被夹进区间，写入的偏移与放置结果仍然一致（不会越拖越偏）。
        // Dragging outside the range clamps into it, and the stored offset still matches the placed position (no drift).
        var clampedPadding = TaskbarBarPlacementCalculator.ResolveManualPadding(
            desiredPrimary: 2500, rangeStart, rangeEnd, primarySize);
        var clampedPlacement = TaskbarBarPlacementCalculator.Calculate(
            2560, primarySize, 48, 44, new TaskbarPrimaryRange(rangeStart, rangeEnd),
            TaskbarBarPosition.Start, clampedPadding, 0, 1, 4);
        Assert.AreEqual(rangeEnd - primarySize, clampedPlacement.Primary);
        Assert.AreEqual(clampedPlacement.Primary - rangeStart, clampedPadding);
    }

    [TestMethod]
    public void LeftAlignedExpandedFreeRangeRecoversAfterTwoIndependentProbes()
    {
        // Win11 靠左 / Win10 单空闲区间：打开应用后右移到 620..1600（足够放下 320px 媒体栏），
        // 关闭应用后空闲区间左扩回 460..1600；一次探测仍防御瞬时漏检，两次独立探测后必须回收左扩空间。
        IReadOnlyList<TaskbarPrimaryRange>? expansionProbe = null;
        var shiftedRight = new TaskbarPrimaryRange(620, 1600);
        var recovered = new TaskbarPrimaryRange(460, 1600);

        // Single transient wider probe must not jump into icons immediately.
        var transient = new[] { new TaskbarPrimaryRange(20, 1600) };
        Assert.AreEqual(shiftedRight,
            TaskbarFreeRangeCalculator.SelectStable(transient, TaskbarBarPosition.Start, 320, shiftedRight, ref expansionProbe));
        Assert.AreEqual(shiftedRight,
            TaskbarFreeRangeCalculator.SelectStable([shiftedRight], TaskbarBarPosition.Start, 320, shiftedRight, ref expansionProbe));

        // Two independent probes showing the real expanded slot recover leftward cleanly.
        var probe1 = new[] { recovered };
        var probe2 = new[] { recovered };
        Assert.AreEqual(shiftedRight,
            TaskbarFreeRangeCalculator.SelectStable(probe1, TaskbarBarPosition.Start, 320, shiftedRight, ref expansionProbe));
        Assert.AreEqual(recovered,
            TaskbarFreeRangeCalculator.SelectStable(probe2, TaskbarBarPosition.Start, 320, shiftedRight, ref expansionProbe));
    }

    [TestMethod]
    public void ShellFallbackRangeIgnoresInvisibleAndOversizedContainers()
    {
        var taskbar = CreateRect(0, 1032, 1920, 1080);

        // Visible Start button and system tray are accepted.
        Assert.IsTrue(TaskbarOccupiedAreaProbe.TryCreateShellFallbackRange(
            CreateRect(0, 1032, 48, 1080), taskbar, LayoutOrientation.Horizontal, isVisible: true, out var startRange));
        Assert.AreEqual(new TaskbarPrimaryRange(0, 48), startRange);

        Assert.IsTrue(TaskbarOccupiedAreaProbe.TryCreateShellFallbackRange(
            CreateRect(1660, 1032, 1920, 1080), taskbar, LayoutOrientation.Horizontal, isVisible: true, out var trayRange));
        Assert.AreEqual(new TaskbarPrimaryRange(1660, 1920), trayRange);

        // Hidden shell children (e.g., disabled TrayButton) and oversized taskband containers (MSTaskSwWClass) are rejected.
        Assert.IsFalse(TaskbarOccupiedAreaProbe.TryCreateShellFallbackRange(
            CreateRect(48, 1032, 96, 1080), taskbar, LayoutOrientation.Horizontal, isVisible: false, out _));
        Assert.IsFalse(TaskbarOccupiedAreaProbe.TryCreateShellFallbackRange(
            CreateRect(120, 1032, 1660, 1080), taskbar, LayoutOrientation.Horizontal, isVisible: true, out _));

        // Vertical taskbar tray works along the Y axis.
        var verticalTaskbar = CreateRect(0, 0, 62, 1080);
        Assert.IsTrue(TaskbarOccupiedAreaProbe.TryCreateShellFallbackRange(
            CreateRect(0, 900, 62, 1080), verticalTaskbar, LayoutOrientation.Vertical, isVisible: true, out var verticalTray));
        Assert.AreEqual(new TaskbarPrimaryRange(900, 1080), verticalTray);
    }

    [TestMethod]
    public void Bug135_DragIntoAnInnerGapStaysThereAcrossIndependentProbes()
    {
        TaskbarPrimaryRange[] gaps = [new(20, 680), new(770, 1080), new(1420, 1850)];
        var drag = TaskbarBarPlacementCalculator.ResolveDragPlacement(840, gaps, 180, 1920, 20);
        Assert.AreEqual(TaskbarBarPosition.Center, drag.Position);
        Assert.AreEqual(gaps[1], drag.SelectedRange);
        Assert.AreEqual(925d / 1920, drag.SlotCenter);
        var anchor = drag.SlotCenter * 1920;
        IReadOnlyList<TaskbarPrimaryRange>? confirmation = null;
        var slot = drag.SelectedRange;
        for (int i = 0; i < 3; i++)
            slot = TaskbarFreeRangeCalculator.SelectStable(gaps.ToArray(), drag.Position, 180, slot, ref confirmation, anchor);
        var final = TaskbarBarPlacementCalculator.Calculate(1920, 180, 48, 36, slot,
            drag.Position, drag.ManualPadding, 0, 1, 20);
        Assert.AreEqual(840, final.Primary, "A larger, unrelated gap is not an expansion of the chosen slot.");

        // An occupied slot must still be surrendered immediately.
        var shifted = TaskbarFreeRangeCalculator.SelectStable([gaps[0], gaps[2]], drag.Position, 180, slot, ref confirmation, anchor);
        Assert.AreEqual(gaps[0], shifted);
        // A single uncorroborated report must not restore the old slot over icons.
        var probe = TaskbarFreeRangeCalculator.SelectStable(gaps, drag.Position, 180, shifted, ref confirmation, anchor);
        Assert.AreEqual(shifted, probe);
        Assert.AreEqual(shifted, TaskbarFreeRangeCalculator.SelectStable(gaps, drag.Position, 180, probe, ref confirmation, anchor));
        Assert.AreEqual(slot, TaskbarFreeRangeCalculator.SelectStable(gaps.ToArray(), drag.Position, 180, probe, ref confirmation, anchor));
    }

    [TestMethod]
    public void Bug135_SlotPreferenceScalesAndIsNeverUsedAsFreeSpace()
    {
        TaskbarPrimaryRange[] gaps = [new(20, 680), new(770, 1080), new(1420, 1850)];
        var drag = TaskbarBarPlacementCalculator.ResolveDragPlacement(835, gaps, 180, 1920, 20);
        Assert.AreEqual(0, drag.ManualPadding);
        var scaled = gaps.Select(g => new TaskbarPrimaryRange(g.Start * 2, g.End * 2)).ToArray();
        IReadOnlyList<TaskbarPrimaryRange>? confirmation = null;
        var anchor = drag.SlotCenter * 3840;
        TaskbarPrimaryRange Pick(int width, TaskbarBarPosition position = TaskbarBarPosition.Center) =>
            TaskbarFreeRangeCalculator.SelectStable(scaled, position, width, null, ref confirmation, anchor);
        Assert.AreEqual(scaled[1], Pick(360));
        Assert.AreEqual(scaled[0], Pick(700));
        Assert.AreEqual(scaled[2], Pick(360, TaskbarBarPosition.End));
        Assert.AreEqual(scaled[0], TaskbarFreeRangeCalculator.SelectStable(scaled, drag.Position, 360, null, ref confirmation));
        Assert.AreEqual(default(TaskbarPrimaryRange),
            TaskbarFreeRangeCalculator.SelectStable([], drag.Position, 360, null, ref confirmation, anchor));
        Assert.IsNull(TaskbarBarPlacementCalculator.ResolveDragPlacement(1600, gaps, 180, 1920, 20).SlotCenter);
    }

    [TestMethod]
    public void MultiRangeDragPlacementSwitchesBetweenFreeSlotsAndAnchorsSingleRange()
    {
        // Win11 居中任务栏：左侧空闲 20..620，右侧空闲 1300..1680，胶囊宽 260。
        IReadOnlyList<TaskbarPrimaryRange> centeredRanges =
        [
            new TaskbarPrimaryRange(20, 620),
            new TaskbarPrimaryRange(1300, 1680)
        ];

        // 拖入右侧空闲区间 -> 自动切换为 End 锚点并精确落位。
        var rightDrag = TaskbarBarPlacementCalculator.ResolveDragPlacement(
            desiredPrimary: 1360, centeredRanges, primarySize: 260, primaryLength: 1920, edgePadding: 20);
        Assert.AreEqual(TaskbarBarPosition.End, rightDrag.Position);
        Assert.AreEqual(centeredRanges[1], rightDrag.SelectedRange);
        var rightPlaced = TaskbarBarPlacementCalculator.Calculate(
            1920, 260, 48, 36, rightDrag.SelectedRange, rightDrag.Position, rightDrag.ManualPadding, 0, 1, 20);
        Assert.AreEqual(1360, rightPlaced.Primary);

        // 再拖回左侧空闲区间 -> 自动切换回 Start 锚点并精确落位。
        var leftDrag = TaskbarBarPlacementCalculator.ResolveDragPlacement(
            desiredPrimary: 180, centeredRanges, primarySize: 260, primaryLength: 1920, edgePadding: 20);
        Assert.AreEqual(TaskbarBarPosition.Start, leftDrag.Position);
        Assert.AreEqual(centeredRanges[0], leftDrag.SelectedRange);
        var leftPlaced = TaskbarBarPlacementCalculator.Calculate(
            1920, 260, 48, 36, leftDrag.SelectedRange, leftDrag.Position, leftDrag.ManualPadding, 0, 1, 20);
        Assert.AreEqual(180, leftPlaced.Primary);

        // Win11 靠左 / Win10 单空闲区间：拖到靠右侧托盘附近时自动以 End 为锚点，图标增减不推偏。
        IReadOnlyList<TaskbarPrimaryRange> leftAlignedRanges = [new TaskbarPrimaryRange(520, 1660)];
        var nearTrayDrag = TaskbarBarPlacementCalculator.ResolveDragPlacement(
            desiredPrimary: 1340, leftAlignedRanges, primarySize: 260, primaryLength: 1920, edgePadding: 20);
        Assert.AreEqual(TaskbarBarPosition.End, nearTrayDrag.Position);
        Assert.AreEqual(-60, nearTrayDrag.ManualPadding);
        var afterMoreAppsOpen = TaskbarBarPlacementCalculator.Calculate(
            1920, 260, 48, 36, new TaskbarPrimaryRange(680, 1660), nearTrayDrag.Position, nearTrayDrag.ManualPadding, 0, 1, 20);
        Assert.AreEqual(1340, afterMoreAppsOpen.Primary);
    }

    [TestMethod]
    public void IncompleteUiaProbeWithZeroAutomationHitsRefusesToPublishAllEmptyRanges()
    {
        // UIA 返回 0 个控件时（如经典/第三方任务栏未暴露树）绝不能只凭 Start + TrayNotifyWnd 把中间整段判成安全空闲区。
        Assert.IsFalse(TaskbarOccupiedAreaProbe.TryCalculateSafeRanges(
            primaryLength: 1920,
            automationOccupied: [],
            shellAndOverlayOccupied: [new(0, 48), new(1660, 1920)],
            edgePaddingPixels: 20,
            gapPixels: 8,
            out var unsafeResult));
        Assert.AreEqual(0, unsafeResult.Count);

        // 正常拿到 UIA 命中时计算真实空闲区间。
        Assert.IsTrue(TaskbarOccupiedAreaProbe.TryCalculateSafeRanges(
            primaryLength: 1920,
            automationOccupied: [new(0, 48), new(48, 420)],
            shellAndOverlayOccupied: [new(1660, 1920)],
            edgePaddingPixels: 20,
            gapPixels: 8,
            out var safeResult));
        Assert.AreEqual(new TaskbarPrimaryRange(428, 1652), safeResult.Single());
    }

    private sealed class FakeTaskbarOccupiedAreaProbe : ITaskbarOccupiedAreaProbe
    {
        private readonly Queue<(Action<IReadOnlyList<TaskbarPrimaryRange>> Succeeded, Action Failed, Action Suspended)> _callbacks = new();

        public int StartCount { get; private set; }

        public void Start(
            IntPtr taskbarHandle,
            NativeMethods.RECT taskbarRect,
            LayoutOrientation orientation,
            double dpiScale,
            int edgePaddingPixels,
            Action<IReadOnlyList<TaskbarPrimaryRange>> succeeded,
            Action failed) =>
            Start(taskbarHandle, taskbarRect, orientation, dpiScale, edgePaddingPixels, succeeded, failed, failed);

        public void Start(IntPtr taskbarHandle, NativeMethods.RECT taskbarRect, LayoutOrientation orientation,
            double dpiScale, int edgePaddingPixels, Action<IReadOnlyList<TaskbarPrimaryRange>> succeeded,
            Action failed, Action suspended)
        {
            StartCount++;
            _callbacks.Enqueue((succeeded, failed, suspended));
        }

        public void SuspendNext() => _callbacks.Dequeue().Suspended();

        public void SucceedNext(IReadOnlyList<TaskbarPrimaryRange> ranges)
        {
            _callbacks.Dequeue().Succeeded(ranges);
        }

        public void FailNext()
        {
            _callbacks.Dequeue().Failed();
        }
    }
}
