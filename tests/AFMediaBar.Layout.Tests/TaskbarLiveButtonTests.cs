using System.Runtime.InteropServices;
using System.Windows.Automation;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Buttons = AFMediaBar.Classes.Services.TaskbarFreeRangeCalculator.LiveButtons;
using Probe = AFMediaBar.Classes.Services.TaskbarOccupiedAreaProbe;
using Slot = AFMediaBar.Classes.Models.Layout.TaskbarPrimaryRange;

namespace AFMediaBar.Layout.Tests;

/// <summary>验证按钮移动时的实际像素边界及原子采样。 / Checks moving taskbar boundaries and atomic samples.</summary>
[TestClass, DoNotParallelize]
public sealed class TaskbarLiveButtonTests
{
    [TestMethod]
    public void Bug1419_NotificationAreaCanOnlyRemovePreviouslyConfirmedPixels()
    {
        var tray = Rect(-1920, 1920);
        var moved = Probe.NotificationBounds(tray, Rect(-420, 420));
        Assert.AreEqual(new Slot(1499, 1920), moved);
        var live = new Buttons(null, null, moved);
        Assert.AreEqual(new Slot(1100, 1499), live.Limit(new Slot(1100, 1600)));
        Assert.AreEqual(new Slot(1100, 1400), live.Limit(new Slot(1100, 1400)));
        Assert.AreEqual(default(Slot), live.Limit(new Slot(1500, 1600)));
        Assert.AreEqual(default(Slot), live.Limit(default));
        Assert.AreEqual(0, live.LimitSlots([]).Count);
        Assert.AreEqual(0, live.LimitSlots([new(1510, 1590)]).Count);
        var mirrored = new Buttons(null, null, Probe.NotificationBounds(tray, Rect(-1920, 375)));
        Assert.AreEqual(new Slot(376, 619), mirrored.Limit(new Slot(330, 619)));
        Assert.IsNull(Probe.NotificationBounds(tray, Rect(-1920, 1920)));
        Assert.IsNull(Probe.NotificationBounds(tray, Rect(0, 300)));
        Assert.IsNull(Probe.NotificationBounds(tray, new NativeMethods.RECT
            { Left = -420, Right = 0, Top = 1800, Bottom = 2076 }));
    }

    [TestMethod]
    [DataRow(1.0, 6)]
    [DataRow(1.25, 8)]
    [DataRow(1.5, 9)]
    [DataRow(1.75, 11)]
    [DataRow(2.0, 12)]
    public void Bug1404_PhysicalSafetyInsetNeverRoundsDown(double scale, int pixels) =>
        Assert.AreEqual(pixels, Probe.ResolveOccupiedGapPixels(scale));

    [TestMethod]
    public void Bug1404_OnlyWideEditsAndButtonsCanTakeTheSearchSlot()
    {
        var tray = Rect(-1250, 1250);
        var occupied = new List<Slot>();
        void Read(ControlType? type, double width) =>
            Probe.AddAutomationRange(new System.Windows.Rect(-1100, 2076, width, 84), tray,
                LayoutOrientation.Horizontal, 1250, 1.75, occupied, type);

        foreach (var type in new[] { ControlType.ListItem, ControlType.SplitButton, ControlType.MenuItem,
                     ControlType.TabItem, null })
            Read(type, 630);
        Read(ControlType.Edit, 690); // Wider than 55% of this taskbar.
        Assert.AreEqual(0, occupied.Count);
        Read(ControlType.Button, 630);
        Read(ControlType.Edit, 630);
        CollectionAssert.AreEqual(new Slot[] { new(150, 780), new(150, 780) }, occupied);
        Assert.IsFalse(Probe.IsUsefulTaskbarElement(new(914, 2076, 701, 84), Rect(0, 3840),
            LayoutOrientation.Horizontal, 3840, 1.75, ControlType.Button));
    }

    [TestMethod]
    public void Bug1404_OnlyACompleteReplacementTreeMayPublish()
    {
        var ranges = new List<Slot>();
        int attempts = 0;
        Assert.IsTrue(Probe.TryReadCompleteTree(ranges, () =>
        {
            if (++attempts == 1)
            {
                ranges.Add(new(220, 490));
                throw new ElementNotAvailableException();
            }
            ranges.Add(new(110, 400));
        }, () => false));
        Assert.AreEqual(2, attempts);
        CollectionAssert.AreEqual(new Slot[] { new(110, 400) }, ranges);
    }

    [TestMethod]
    [DataRow(false, false, 1)]
    [DataRow(true, false, 2)]
    [DataRow(true, true, 1)]
    public void Bug1404_ElevatedOrNonTransientFailuresDoNotRetry(bool transient, bool elevated, int expected)
    {
        var ranges = new List<Slot>();
        int attempts = 0;
        Assert.IsFalse(Probe.TryReadCompleteTree(ranges, () =>
        {
            attempts++;
            ranges.Add(new(1, 100));
            if (transient) throw new ElementNotAvailableException();
            throw new InvalidOperationException();
        }, () => elevated));
        Assert.AreEqual(expected, attempts);
        Assert.AreEqual(0, ranges.Count);
    }

    [TestMethod]
    public void Bug1404_UnknownSearchDoesNotInventARightHandSlot()
    {
        var tray = Rect(-3840, 3840);
        Assert.IsNull(Probe.CenteredStartBounds(tray, Rect(-3840, 84), 1.75));
        Assert.IsNull(Probe.CenteredStartBounds(tray, Rect(-3000, 800), 1.75));
        Assert.IsNull(Probe.CenteredStartBounds(tray, Rect(120, 78), 1.75));
        Assert.IsNull(Probe.SearchBounds(tray, Rect(-3800, 3840), 1.75));
        var buttons = new Buttons(Probe.CenteredStartBounds(tray, Rect(-2926, 78), 1.75), null);
        Assert.AreEqual(new Slot(10, 903), buttons.Limit(new(10, 1390)));
        Assert.AreEqual(0, buttons.Limit(new(958, 1390)).Length);
        Assert.AreEqual(new Slot(1990, 2650), buttons.Limit(new(1990, 2650)));
    }

    [TestMethod]
    public void Bug1404_ClippingBothEndsCannotManufactureIndependentSamples()
    {
        Slot[] sample = [new(10, 1080), new(1360, 1850)];
        Buttons buttons = new(new(903, 1003), new(991, 1420));
        CollectionAssert.AreEqual(new Slot[] { new(10, 903), new(1420, 1850) }, buttons.LimitSlots(sample).ToArray());
        IReadOnlyList<Slot>? pending = null;
        Slot previous = default;
        Slot Observe(Slot[] input) => previous = TaskbarFreeRangeCalculator.SelectStable(
            buttons.LimitSlots(input), TaskbarBarPosition.End, 300, previous, ref pending);

        Assert.AreEqual(0, Observe(sample).Length);
        buttons = new(new(880, 980), new(964, 1450));
        Assert.AreEqual(0, Observe(sample).Length);
        Assert.AreEqual(new Slot(1450, 1850), Observe(sample.ToArray()));
        Assert.IsNull(pending);
        Assert.AreEqual(new Slot(1450, 1850), buttons.Limit(new(925, 1850)));
        Assert.AreEqual(0, buttons.Limit(new(925, 1000)).Length);
    }

    // Use local window classes on an off-screen tray. Neither the test nor the
    // production reader queries any system window title or changes focus.
    [STATestMethod]
    public void Bug1404_RealStartAndSearchChildrenProtectTheFirstExpandedFrame()
    {
        var module = NativeMethods.GetModuleHandle(null);
        var proc = NativeLibrary.GetExport(NativeMethods.GetModuleHandle("user32.dll"), "DefWindowProcW");
        var registered = new List<string>();
        try
        {
            foreach (var name in new[] { "Start", "TrayDummySearchControl", "TrayNotifyWnd", "NotifyIconOverflowWindow" })
            {
                var wc = new WindowClass { Procedure = proc, Instance = module, ClassName = name };
                Assert.AreNotEqual(0, (int)RegisterClassW(ref wc));
                registered.Add(name);
            }
            using var root = TestTrayDocking.VisibleTray("Test taskbar", 3840, 84);
            nint Child(string name, int x, int width) => CreateWindowExW(0, name, "", 0x50000000u,
                x, 0, width, 84, root.Handle, 0, module, 0);
            var start = Child("Start", 914, 78);
            var search = Child("TrayDummySearchControl", 992, 385);
            Assert.AreNotEqual((nint)0, start);
            Assert.AreNotEqual((nint)0, search);
            Assert.IsTrue(NativeMethods.GetWindowRect(root.Handle, out var bounds));
            Buttons Read() => Probe.ReadLiveButtons(root.Handle, bounds, 1.75, true);
            var original = Read();
            Assert.AreEqual(new Slot(10, 903), original.Limit(new(10, 1360)));
            Assert.AreEqual(new Slot(1388, 1830), original.Limit(new(1300, 1830)));
            const uint flags = NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER;
            Assert.IsTrue(NativeMethods.SetWindowPos(start, 0, 800, 0, 78, 84, flags));
            Assert.IsTrue(NativeMethods.SetWindowPos(search, 0, 878, 0, 630, 84, flags));
            var moved = Read();
            Assert.AreEqual(new Slot(10, 789), moved.Limit(new(10, 903)));
            Assert.AreEqual(new Slot(1519, 1830), moved.Limit(new(1388, 1830)));
            Assert.IsTrue(NativeMethods.SetWindowPos(search, 0, 878, 0, 630, 84, flags | NativeMethods.SWP_HIDEWINDOW));
            Assert.IsNull(Read().Search);
            var tray = Child("TrayNotifyWnd", 3480, 360);
            Assert.AreNotEqual((nint)0, tray);
            var old = new Slot(3020, 3430);
            Assert.AreEqual(old, Read().Limit(old));
            Assert.IsTrue(NativeMethods.SetWindowPos(tray, 0, 3270, 0, 570, 84, flags));
            var smaller = Probe.ReadLiveButtons(root.Handle, bounds, 1.75, false).Limit(old);
            Assert.AreEqual(new Slot(3020, 3269), smaller);
            Assert.IsTrue(NativeMethods.SetWindowPos(tray, 0, 3270, 0, 570, 84, flags | NativeMethods.SWP_HIDEWINDOW));
            Assert.IsNull(Read().Notification);
            Assert.AreEqual(smaller, Read().Limit(smaller));

            // The overflow is a separate popup, not a child in LastRect. The
            // test owner disposes this hidden popup when the test tray closes.
            var popup = CreateWindowExW(NativeMethods.WS_EX_NOACTIVATE, "NotifyIconOverflowWindow", "",
                unchecked((uint)NativeMethods.WS_POPUP), bounds.Left, bounds.Top - 120, 220, 120, root.Handle, 0, module, 0);
            Assert.AreNotEqual(0, popup);
            using var capsule = TestTrayDocking.VisibleTray("Capsule");
            var dock = TaskbarDockService.DockBinding.Capture(capsule.Handle, root.Handle);
            Assert.IsTrue(TaskbarWindow.IsNotificationOverflow(dock, popup));
            Assert.IsFalse(TaskbarWindow.IsNotificationOverflow(dock with { ProcessId = dock.ProcessId + 1 }, popup));
            Assert.IsFalse(TaskbarWindow.IsNotificationOverflow(dock with { ThreadId = dock.ThreadId + 1 }, popup));
            Assert.IsFalse(TaskbarWindow.IsNotificationOverflow(dock, tray));
            Assert.IsFalse(TaskbarWindow.IsNotificationOverflow(dock, Child("NotifyIconOverflowWindow", 3300, 250)));
        }
        finally
        {
            foreach (string name in registered) UnregisterClassW(name, module);
        }
    }

    private static NativeMethods.RECT Rect(int x, int width) =>
        new() { Left = x, Right = x + width, Top = 2076, Bottom = 2160 };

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
