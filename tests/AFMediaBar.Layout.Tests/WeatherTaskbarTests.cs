using System.Runtime.InteropServices;
using System.Windows.Interop;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 核验新旧任务栏的天气、搜索框和真实任务按钮占位，保留任务带的空白部分。
/// Verifies weather, search and button bounds on modern and classic taskbars while preserving free space.
/// </summary>
[TestClass, DoNotParallelize]
public sealed class WeatherTaskbarTests
{
    [TestMethod]
    public void Bug313_WeatherAndSearchLayoutChangesInvalidateOccupancy()
    {
        Assert.IsTrue(TaskbarHostMessagePolicy.IsLayoutChildClass("DynamicContent2"));
        Assert.IsTrue(TaskbarHostMessagePolicy.IsLayoutChildClass("TrayDummySearchControl"));
        Assert.IsFalse(TaskbarHostMessagePolicy.IsLayoutChildClass("DynamicContent1"));
        Assert.IsFalse(TaskbarHostMessagePolicy.IsLayoutChildClass("DynamicContent20"));
    }

    [STATestMethod]
    public void Bug313_OnlyVisibleDirectShellItemsReserveSpaceAndTheEmptyTaskBandRemainsUsable()
    {
        // Private classes and a non-activating offscreen window. No Explorer or desktop settings are touched.
        WithClasses(["DynamicContent2", "TrayDummySearchControl", "DynamicContent1", "MSTaskListWClass"], () =>
        {
            // Windows 10 22H2, 96 DPI. The 344px search box exceeds the generic UIA size cap.
            var wide = Collect(1440, 392, 488, 1051, 1151, 1251);
            CollectionAssert.AreEquivalent(new TaskbarPrimaryRange[] { new(48, 392), new(1151, 1251) }, wide);
            var range = Select(1440, 392, 488, 834, 1251, wide);
            Assert.AreEqual(new TaskbarPrimaryRange(840, 1145), range);
            Assert.AreEqual(860, TaskbarBarPlacementCalculator.Calculate(
                1440, 285, 40, 36, range, TaskbarBarPosition.End, 0, 0, 1, 6).Primary);

            var small = Collect(1024, 368, 464, 739, 757, 835);
            var slit = Select(1024, 368, 464, 737, 835, small);
            Assert.AreEqual(new TaskbarPrimaryRange(743, 751), slit);
            var metrics = new TaskbarRestMetrics(28, 32, 24);
            var layout = TaskbarRestLayoutPolicy.ArrangeIcons(
                [TaskbarRestComponent.Artwork, TaskbarRestComponent.MediaControls], metrics.WidthOf, slit.Length, 6);
            Assert.IsTrue(layout.IsEmpty);
            Assert.AreEqual(TaskbarHostVisibility.Collapsed, TaskbarHostVisibilityPolicy.ResolveForPlacement(
                default, layout.IsEmpty, hasSafeLayout: true, nativePlacementVerified: true, hostUnavailable: false, capsuleEnabled: true));

            List<TaskbarPrimaryRange> Collect(int width, int searchEnd, int taskStart, int taskEnd, int weatherStart, int trayStart)
            {
                using var root = new HwndSource(new HwndSourceParameters("Private weather test")
                {
                    WindowStyle = unchecked((int)0x90000000), ExtendedWindowStyle = 0x08000080,
                    PositionX = -24000, PositionY = -24000, Width = width, Height = 40
                });
                Assert.IsTrue(NativeMethods.GetWindowRect(root.Handle, out var bounds));
                var band = Child(root.Handle, "MSTaskListWClass", taskStart, taskEnd - taskStart);
                Child(root.Handle, "TrayDummySearchControl", 48, searchEnd - 48);
                Child(root.Handle, "DynamicContent2", weatherStart, trayStart - weatherStart);
                Child(root.Handle, "DynamicContent2", taskStart, 80, visible: false);
                Child(root.Handle, "DynamicContent1", taskStart + 100, 60);
                Child(band, "DynamicContent2", 60, 48);
                Child(band, "TrayDummySearchControl", 120, 48);
                var occupied = new List<TaskbarPrimaryRange>();
                TaskbarOccupiedAreaProbe.AddShellFallbackRanges(root.Handle, bounds, LayoutOrientation.Horizontal, occupied, 7);
                return occupied;
            }
        });
    }

    [STATestMethod]
    public void Bug1382_CenteredShellWithLegacyBandKeepsTheLeftInsetAsLyricsChange()
    {
        WithTaskbar(secondary: false, tray =>
        {
            Child(tray, Bridge, 0, 3840);
            Child(tray, Bridge, 2700, 1140);
            // At 175% the right-hand gap cannot fit a capsule. Both anchors
            // therefore select the same left slot, but grow in opposite directions.
            var ranges = new TaskbarPrimaryRange[] { new(10, 890), new(2647, 2729) };
            var centered = !TaskbarOccupiedAreaProbe.HasClassicTaskList(tray);
            var anchor = TaskbarAutoPositionPolicy.Resolve(TaskbarBarPosition.Auto, TaskbarEdge.Bottom,
                centered, ranges, 574, 3840, 1.75);
            var slot = TaskbarFreeRangeCalculator.Select(ranges, anchor, 574);
            int inset = TaskbarWindow.ResolvePlacementOffset(TaskbarBarPosition.Auto, anchor, 0, slot, 3840, 1.75, false);
            foreach (var size in new[] { 811, 591, 400, 811 })
            {
                var placement = TaskbarBarPlacementCalculator.Calculate(3840, size, 84, 63, slot, anchor, inset, 0, 1.75, 10);
                Assert.AreEqual(21, placement.Primary, $"anchor={anchor}, width={size}");
            }
            Assert.AreEqual(TaskbarBarPosition.End, TaskbarAutoPositionPolicy.Resolve(
                TaskbarBarPosition.End, TaskbarEdge.Bottom, centered, ranges, 574, 3840, 1.75));
            Assert.AreEqual(TaskbarBarPosition.End, TaskbarAutoPositionPolicy.Resolve(
                TaskbarBarPosition.Auto, TaskbarEdge.Bottom, false, ranges, 574, 3840, 1.75));
            // With fewer apps the gap at the right can also fit. Stay on the left.
            ranges[1] = new(2030, 2771);
            var bothFit = TaskbarAutoPositionPolicy.Resolve(TaskbarBarPosition.Auto, TaskbarEdge.Bottom,
                centered, ranges, 574, 3840, 1.75);
            Assert.AreEqual(slot, TaskbarFreeRangeCalculator.Select(ranges, bothFit, 574));

            // Some builds also retain a legacy Start proxy at x=0.
            Child(tray, "Start", 0, 84);
            Assert.IsTrue(NativeMethods.GetWindowRect(tray, out var bounds));
            var occupied = new List<TaskbarPrimaryRange>();
            TaskbarOccupiedAreaProbe.AddShellFallbackRanges(tray, bounds, LayoutOrientation.Horizontal, occupied, 7);
            Assert.AreEqual(0, occupied.Count);
            TaskbarOccupiedAreaProbe.AddShellFallbackRanges(tray, bounds, LayoutOrientation.Horizontal, occupied, 0);
            CollectionAssert.Contains(occupied, new TaskbarPrimaryRange(0, 84));
        });
    }

    [STATestMethod]
    [DataRow(false, 1)]
    [DataRow(true, 1)]
    [DataRow(true, 2)]
    [DataRow(true, 6)]
    public void Bug1382_MixedDpiShellKeepsTheConfiguredSystemAlignment(bool secondary, int depth)
    {
        WithTaskbar(secondary, tray =>
        {
            nint parent = tray;
            for (int i = 1; i < depth; i++)
                parent = Child(parent, "STATIC", 0, 3840);
            Child(parent, Bridge, 0, 3840);
            bool classic = TaskbarOccupiedAreaProbe.HasClassicTaskList(tray);
            foreach (double scale in new[] { 1, 1.25, 1.5, 1.75, 2, 2.5 })
            foreach (var (build, alignment, expected) in new[]
            {
                (19045, 1, TaskbarBarPosition.End),
                (22631, 0, TaskbarBarPosition.End),
                (22631, 1, TaskbarBarPosition.Start),
                (26100, 1, TaskbarBarPosition.Start)
            })
            {
                bool centered = TaskbarAutoPositionPolicy.ResolveSystemTaskbarCentered(build, alignment) && !classic;
                int edge = TaskbarWindow.ResolveEdgePaddingPixels(scale);
                var ranges = new TaskbarPrimaryRange[] { new(edge, 1080), new(2450, 3540) };
                int budget = (int)Math.Round(328 * scale);
                var anchor = TaskbarAutoPositionPolicy.Resolve(TaskbarBarPosition.Auto, TaskbarEdge.Bottom,
                    centered, ranges, budget, 3840, scale);
                Assert.AreEqual(expected, anchor, $"build={build}, scale={scale}, depth={depth}");
                var slot = TaskbarFreeRangeCalculator.Select(ranges, anchor, budget);
                int offset = TaskbarWindow.ResolvePlacementOffset(TaskbarBarPosition.Auto, anchor, 0, slot, 3840, scale, false);
                int x = TaskbarBarPlacementCalculator.Calculate(3840, budget, 84, 63, slot, anchor, offset, 0, scale, edge).Primary;
                Assert.AreEqual(expected == TaskbarBarPosition.Start ? (int)Math.Round(12 * scale) : 3540 - budget, x);
            }
        });
    }

    [STATestMethod]
    public void Bug1382_ClassicTaskbarsKeepTheirStartButtonWithModernNotificationArea()
    {
        foreach (var secondary in new[] { false, true })
        {
            WithTaskbar(secondary, tray =>
            {
                Child(tray, "Start", 0, 84);
                var notification = Child(tray, "TrayNotifyWnd", 2700, 1140);
                Child(notification, Bridge, 0, 1140);
                // Oversize descendants are clipped to their parent, even if
                // their reported window rectangles span the whole screen.
                Child(notification, Bridge, -2700, 3840);
                Child(tray, Bridge, 0, 3840, visible: false);
                Child(tray, Bridge, 2700, 1140);
                Assert.IsTrue(TaskbarOccupiedAreaProbe.HasClassicTaskList(tray));
                Assert.IsTrue(NativeMethods.GetWindowRect(tray, out var bounds));
                var occupied = new List<TaskbarPrimaryRange>();
                TaskbarOccupiedAreaProbe.AddShellFallbackRanges(tray, bounds, LayoutOrientation.Horizontal, occupied, 7);
                CollectionAssert.Contains(occupied, new TaskbarPrimaryRange(0, 84));
            });
        }
    }

    private const string Bridge = "Windows.UI.Composition.DesktopWindowContentBridge";

    private static void WithTaskbar(bool secondary, Action<nint> check)
    {
        string band = secondary ? "WorkerW" : "ReBarWindow32";
        string list = secondary ? "MSTaskListWClass" : "MSTaskSwWClass";
        WithClasses([band, list, Bridge, "Start", "TrayNotifyWnd"], () =>
        {
            using var root = new HwndSource(new HwndSourceParameters("Private shell test")
            {
                WindowStyle = unchecked((int)0x90000000), ExtendedWindowStyle = 0x08000080,
                PositionX = -24000, PositionY = -24000, Width = 3840, Height = 84
            });
            var parent = Child(root.Handle, band, 978, 1393);
            Child(parent, list, 0, 1393);
            check(root.Handle);
        });
    }

    private static void WithClasses(string[] names, Action check)
    {
        var module = NativeMethods.GetModuleHandle(null);
        var procedure = NativeLibrary.GetExport(NativeMethods.GetModuleHandle("user32.dll"), "DefWindowProcW");
        var registered = new List<string>();
        try
        {
            foreach (var name in names)
            {
                var wc = new WindowClass { Procedure = procedure, Instance = module, ClassName = name };
                Assert.AreNotEqual(0, (int)RegisterClassW(ref wc), name);
                registered.Add(name);
            }
            check();
        }
        finally
        {
            foreach (var name in registered) UnregisterClassW(name, module);
        }
    }

    private static nint Child(nint parent, string name, int left, int width, bool visible = true)
    {
        Assert.IsTrue(NativeMethods.GetWindowRect(parent, out var bounds));
        var child = CreateWindowExW(0, name, "", visible ? 0x50000000u : 0x40000000u,
            left, 0, width, bounds.Bottom - bounds.Top, parent, 0, NativeMethods.GetModuleHandle(null), 0);
        Assert.AreNotEqual(nint.Zero, child, name);
        return child;
    }

    private static TaskbarPrimaryRange Select(int width, int searchEnd, int taskStart, int lastButtonEnd,
        int trayStart, List<TaskbarPrimaryRange> shell)
    {
        shell.Add(new(0, 48));
        shell.Add(new(searchEnd, taskStart));
        shell.Add(new(trayStart, width));
        // Adjacent app buttons have the same union as this occupied run. The parent may extend much farther.
        Assert.IsTrue(TaskbarOccupiedAreaProbe.TryCalculateSafeRanges(width,
            [new(taskStart + 3, lastButtonEnd)], shell, 6, 6, out var safe));
        return safe.Single();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style;
        public nint Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background, Menu;
        public string ClassName;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern ushort RegisterClassW(ref WindowClass windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool UnregisterClassW(string name, nint instance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateWindowExW(uint extendedStyle, string name, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint data);
}
