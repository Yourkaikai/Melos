using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static AFMediaBar.Classes.Interop.NativeMethods;
using static AFMediaBar.Views.Windows.TaskbarWindow.BandChange;

namespace AFMediaBar.Layout.Tests;

/// <summary>系统菜单期间只保留原胶囊。 / Verify one stationary surface throughout a shell menu.</summary>
[TestClass, DoNotParallelize]
public sealed class TaskbarInPlaceTests
{
    [STATestMethod]
    [DataRow(1280, 48, 6, 5, 48, 43)]
    [DataRow(3840, 84, 21, 10, 578, 73)]
    [DataRow(3840, 84, 2960, 9, 3825, 72)]
    [DataRow(1600, 80, 350, 2, 725, 78)]
    [DataRow(48, 1080, 4, 52, 44, 332)]
    [DataRow(84, 1800, 11, 1100, 74, 1675)]
    public void Bug1456_MenuSwitchesAndDelayedReturnKeepTheExactNativeClip(
        int width, int height, int x1, int y1, int x2, int y2)
    {
        using var tray = TestTrayDocking.VisibleTray("Tray", width, height);
        using var host = TestTrayDocking.VisibleTray("Media", width, height);
        var service = new TaskbarDockService(new DisplayMonitorService());
        Assert.IsTrue(service.DockAndPump(host.Handle, tray.Handle));
        var dock = TaskbarDockService.DockBinding.Capture(host.Handle, tray.Handle);
        Assert.IsTrue(service.ApplyInputRegion(host.Handle, [new RECT { Left = x1, Top = y1, Right = x2, Bottom = y2 }]));
        Assert.IsTrue(GetWindowRect(host.Handle, out var original));
        var proposed = original;
        if (width > height) { proposed.Top -= height; proposed.Bottom -= height; }
        else { proposed.Left += width; proposed.Right += width; }
        uint trayBand = 1;
        bool Read(nint window, out uint band)
        {
            band = window == tray.Handle ? trayBand : 1u;
            return true;
        }

        var watch = new TaskbarWindow.ShellBandWatch();
        for (int cycle = 0; cycle < 3; cycle++)
        {
            trayBand = 6;
            Assert.AreEqual(Entered, watch.Observe(dock, true));
            // A hide followed by another panel isn't a return to the desktop.
            foreach (var message in new[] { EVENT_OBJECT_HIDE, EVENT_OBJECT_CLOAKED, EVENT_OBJECT_SHOW })
            {
                watch.NoteHide(dock, true, message, 30);
                Assert.AreEqual(Held, watch.Observe(dock, TaskbarDockService.DetectShellBand(dock.Tray, dock.Child, Read)));
                Assert.IsFalse(TaskbarDockService.AlignIndependentCore(dock, proposed, true, Read, out _));
                Assert.IsTrue(GetWindowRect(host.Handle, out var current) && current.Equals(original));
                Assert.IsTrue(TaskbarWindow.MatchesNativePaintRegion((host.Handle, true, x1, y1, x2, y2)));
                Assert.IsTrue(IsWindowVisible(host.Handle));
                Assert.AreEqual(0, GetWindowLong(host.Handle, GWL_STYLE) & WS_CHILD);
            }
            trayBand = 1;
            Assert.AreEqual(Returned, watch.Observe(dock, TaskbarDockService.DetectShellBand(dock.Tray, dock.Child, Read)));
            Assert.IsTrue(TaskbarDockService.AlignIndependentCore(dock, original, false, Read, out _));
            Assert.IsTrue(TaskbarWindow.MatchesNativePaintRegion((host.Handle, true, x1, y1, x2, y2)));
            Assert.IsTrue(TaskbarDockService.HasConfirmedOrder(dock));
            Assert.AreEqual(None, watch.Observe(dock, false));
        }
    }

    [STATestMethod]
    [DataRow(LayoutOrientation.Horizontal, 46, 36)]
    [DataRow(LayoutOrientation.Horizontal, 412, 36)]
    [DataRow(LayoutOrientation.Vertical, 36, 290)]
    public void Bug1456_LyricsAndMotionFramesWaitForTheSameTrayToReturn(
        LayoutOrientation orientation, int width, int height)
    {
        // No WPF content is installed. Any attempt to resize or draw would touch a missing control.
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var host = (TaskbarWindow)RuntimeHelpers.GetUninitializedObject(typeof(TaskbarWindow));
        var watch = new TaskbarWindow.ShellBandWatch();
        var dock = new TaskbarDockService.DockBinding(1, 2, 0, 3, 4);
        typeof(TaskbarWindow).GetField("_independentDock", flags)!.SetValue(host, dock);
        typeof(TaskbarWindow).GetField("_shellBand", flags)!.SetValue(host, watch);
        var deferred = typeof(TaskbarWindow).GetField("_sizeDeferredForSafeRange", flags)!;
        var resize = typeof(TaskbarWindow).GetMethod("ApplyDesiredSizeRequest", flags)!;
        var frame = typeof(TaskbarWindow).GetMethod("ApplyAnimatedBarFrame", flags)!;
        Assert.AreEqual(Entered, watch.Observe(dock, true));
        foreach (bool forced in new[] { false, true })
        {
            deferred.SetValue(host, false);
            var request = new MediaBarSizeRequest(orientation, width, height, "fixture", forced);
            resize.Invoke(host, [request, orientation]);
            frame.Invoke(host, [request.PrimaryLength]);
            Assert.AreEqual(true, deferred.GetValue(host));
            Assert.IsTrue(watch.Holds(dock));
        }
        Assert.AreEqual(Returned, watch.Observe(dock, false));
    }

    [TestMethod]
    public void Bug1456_AnUnmovedHostMustNotBeDuplicatedByAPreview()
    {
        // The previous popup left the original rect intact, so geometry checks alone cannot catch it.
        var dir = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Views/Windows");
        string source = File.ReadAllText(Path.Combine(dir, "TaskbarWindow.ShellElevation.cs"));
        int start = source.IndexOf("private bool HoldForSystemMenu(", StringComparison.Ordinal);
        string hold = source[start..source.IndexOf("_returnCount =", start, StringComparison.Ordinal)];
        foreach (var forbidden in new[] { "CheckMenuPreview(", "new HwndSource(", "VisualBrush", "SetWindowPos(",
                     "PositionBar(", "ApplyPrimaryLength(", "SetWindowRgn(", "SetParent(", "ShowWindow(" })
            Assert.IsFalse(hold.Contains(forbidden, StringComparison.Ordinal), forbidden);
        Assert.IsNull(typeof(TaskbarWindow).Assembly.GetType("AFMediaBar.Views.Windows.ShellCapsulePreview"));
        StringAssert.Contains(hold, "StopSizeAnimation()");
        StringAssert.Contains(source, "_occupiedAreaService.ResumeAfterShellElevation(");
        StringAssert.Contains(source, "ScheduleShellExitCheck(dock, restored: true)");
    }
}
