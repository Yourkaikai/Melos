using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using AFMediaBar.Classes.Services;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Layout.Tests;

// Only test-owned STA threads pump a nested frame. Production always yields to WPF.
internal static class TestTrayDocking
{
    internal static bool DockAndPump(this ITaskbarDockService service, nint child, nint tray,
        Func<bool>? canAttach = null) =>
        Pump(service.DockWindowAsync(child, tray, canAttach ?? (() => true)));

    // Off-screen, non-activating tray for tests that require native visibility.
    internal static HwndSource VisibleTray(string name, int width = 800, int height = 40)
    {
        var tray = new HwndSource(new HwndSourceParameters(name, width, height)
        {
            WindowStyle = WS_POPUP, ExtendedWindowStyle = WS_EX_NOACTIVATE | 0x80,
            PositionX = -24000, PositionY = -24000
        });
        if (SetWindowPos(tray.Handle, 0, -24000, -24000, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_NOZORDER))
            return tray;

        tray.Dispose();
        throw new InvalidOperationException("Failed to prepare a non-activating test tray.");
    }

    internal static bool Pump(Task<bool> operation)
    {
        var bounded = operation.WaitAsync(TimeSpan.FromSeconds(5));
        if (!bounded.IsCompleted)
        {
            var frame = new DispatcherFrame();
            _ = bounded.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
        }
        return bounded.GetAwaiter().GetResult();
    }
}

/// <summary>
/// BUG-001、BUG-493：使用隔离的窗口验证挂接期间界面响应和过期回执保护。
/// Checks responsiveness and stale reply rejection while docking to an isolated tray.
/// </summary>
[TestClass, DoNotParallelize]
public sealed class TaskbarDockRequestTests
{
    private static HwndSource Hidden(string name, nint owner = 0) =>
        new(new HwndSourceParameters(name, 800, 40) { WindowStyle = WS_POPUP, ParentWindow = owner });

    [DllImport("user32.dll")]
    private static extern int GetWindowRgn(nint window, nint region);

    [STATestMethod]
    public void Bug493_BusyTrayDoesNotBlockDispatcherOrChangeOwnerAndCanRecover()
    {
        using var busy = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var resumed = new ManualResetEventSlim();
        var ready = new TaskCompletionSource<(nint Handle, Dispatcher Ui)>(TaskCreationOptions.RunContinuationsAsynchronously);
        int delay = 1;
        var thread = new Thread(() =>
        {
            using var tray = Hidden("Delayed test tray");
            tray.AddHook((nint _, int message, nint _, nint _, ref bool handled) =>
            {
                if (message == 0 && Interlocked.Exchange(ref delay, 0) == 1)
                {
                    busy.Set();
                    release.Wait(TimeSpan.FromSeconds(5));
                    resumed.Set();
                }
                return 0;
            });
            ready.SetResult((tray.Handle, Dispatcher.CurrentDispatcher));
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        var (parent, remote) = ready.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        using var owner = Hidden("Local popup owner");
        using var child = Hidden("Local child", owner.Handle);
        var service = new TaskbarDockService(new DisplayMonitorService());
        int style = GetWindowLong(child.Handle, GWL_STYLE);
        int exStyle = GetWindowLong(child.Handle, GWL_EXSTYLE);
        var region = CreateRectRgn(0, 0, 0, 0);
        try
        {
            var pending = service.DockWindowAsync(child.Handle, parent, () => true);
            Assert.IsFalse(pending.IsCompleted, "A delayed tray must never be probed inline.");
            Assert.IsTrue(busy.Wait(TimeSpan.FromSeconds(3)));
            var frame = new DispatcherFrame();
            bool interactive = false;
            child.Dispatcher.BeginInvoke(() =>
            {
                interactive = !resumed.IsSet;
                frame.Continue = false;
            }, DispatcherPriority.Input);
            Dispatcher.PushFrame(frame);
            Assert.IsTrue(interactive);
            Assert.IsFalse(TestTrayDocking.Pump(pending));
            Assert.AreEqual(owner.Handle, GetParent(child.Handle));
            Assert.AreEqual(style, GetWindowLong(child.Handle, GWL_STYLE));
            Assert.AreEqual(exStyle, GetWindowLong(child.Handle, GWL_EXSTYLE));
            Assert.AreEqual(0, GetWindowRgn(child.Handle, region));

            release.Set();
            Assert.IsTrue(resumed.Wait(TimeSpan.FromSeconds(3)));
            // A reply to a request cancelled by disable/replacement must not mutate the HWND.
            bool current = true;
            var cancelled = service.DockWindowAsync(child.Handle, parent, () => current);
            current = false;
            Assert.IsFalse(TestTrayDocking.Pump(cancelled));
            Assert.AreEqual(owner.Handle, GetParent(child.Handle));
            Assert.AreEqual(0, GetWindowRgn(child.Handle, region));

            Assert.IsTrue(service.DockAndPump(child.Handle, parent));
            Assert.AreEqual(owner.Handle, GetParent(child.Handle));
            Assert.AreEqual(0, GetWindowLong(child.Handle, GWL_STYLE) & WS_CHILD);
            Assert.AreEqual(1, GetWindowRgn(child.Handle, region), "Empty until safe placement.");
            Assert.AreNotEqual(0, GetWindowLong(child.Handle, GWL_EXSTYLE) & WS_EX_NOACTIVATE);
        }
        finally
        {
            release.Set();
            DeleteObject(region);
            remote.BeginInvokeShutdown(DispatcherPriority.Send);
            Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(5)));
        }
    }

    [STATestMethod]
    public void Bug493_StyleReentryCanRetireADockBeforePlacement()
    {
        using var tray = Hidden("Test tray");
        using var owner = Hidden("Local owner");
        using var child = Hidden("Reentrant capsule", owner.Handle);
        var service = new TaskbarDockService(new DisplayMonitorService());
        var style = GetWindowLong(child.Handle, GWL_STYLE);
        var exStyle = GetWindowLong(child.Handle, GWL_EXSTYLE);
        bool current = true;
        child.AddHook((nint handle, int message, nint _, nint _, ref bool handled) =>
        {
            const int WM_STYLECHANGED = 0x007d;
            if (message == WM_STYLECHANGED && (GetWindowLong(handle, GWL_EXSTYLE) & WS_EX_NOACTIVATE) != 0)
                current = false;
            return 0;
        });
        Assert.IsFalse(service.DockAndPump(child.Handle, tray.Handle, () => current));
        Assert.IsFalse(current);
        Assert.AreEqual(owner.Handle, GetParent(child.Handle));
        Assert.AreEqual(style, GetWindowLong(child.Handle, GWL_STYLE));
        Assert.AreEqual(exStyle, GetWindowLong(child.Handle, GWL_EXSTYLE));
    }

    [TestMethod]
    public void Bug670_DockingHasNoShellReparentOrPreferenceBypass()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar"));
        string service = File.ReadAllText(Path.Combine(root, "Classes", "Services", "Taskbar", "TaskbarDockService.cs"));
        string interop = File.ReadAllText(Path.Combine(root, "Classes", "Interop", "NativeMethods.cs"));
        foreach (var text in new[] { service, interop })
        {
            Assert.IsFalse(text.Contains("SetParent("));
            Assert.IsFalse(text.Contains("AttachThreadInput("));
            Assert.IsFalse(text.Contains("GWLP_HWNDPARENT"));
        }
        Assert.IsFalse(File.ReadAllText(Path.Combine(root, "App.xaml.cs")).Contains("UseIndependentTaskbar"));
        Assert.IsFalse(File.ReadAllText(Path.Combine(root, "Views", "Pages", "ApplicationPage.xaml")).Contains("IndependentTaskbarToggle"));
        StringAssert.Contains(File.ReadAllText(Path.Combine(root, "Views", "Windows", "TaskbarWindow.xaml")), "ShowActivated=\"False\"");
        StringAssert.Contains(service, "binding.IsCurrent");
        StringAssert.Contains(service, "WS_EX_NOACTIVATE | ToolWindow");
    }

    [STATestMethod]
    public void Bug1448_AReplyThatAgesDuringPanelIdentityChecksCanRecoverOnTheOriginalClick()
    {
        using var tray = Hidden("Panel host");
        using var owner = Hidden("Local owner");
        using var popup = Hidden("Panel anchor", owner.Handle);
        var service = new TaskbarDockService(new DisplayMonitorService());
        Assert.IsTrue(service.DockAndPump(popup.Handle, tray.Handle));
        var binding = TaskbarDockService.DockBinding.Capture(popup.Handle, tray.Handle);
        int replies = 0;
        tray.AddHook((nint _, int message, nint _, nint _, ref bool handled) =>
        {
            if (message == 0) Interlocked.Increment(ref replies);
            return 0;
        });
        bool paused = false;
        bool Current()
        {
            if (!paused && Volatile.Read(ref replies) > 0)
            {
                paused = true;
                Thread.Sleep(165);
            }
            return binding.IsCurrent;
        }
        Assert.IsTrue(TestTrayDocking.Pump(TaskbarWindow.CanDispatchPanelAsync(binding, Current)));
        Assert.IsTrue(paused);
        Assert.IsTrue(Volatile.Read(ref replies) >= 2, "The old reply cannot be reused.");
    }

    [STATestMethod]
    public void Bug558_PopupKeepsLocalOwnerAndCannotOutliveItsTray()
    {
        using var owner = Hidden("Local owner");
        using var popup = Hidden("Standalone capsule", owner.Handle);
        var service = new TaskbarDockService(new DisplayMonitorService());
        TaskbarDockService.DockBinding binding;
        using (var tray = Hidden("Simulated shell"))
        {
            binding = TaskbarDockService.DockBinding.Capture(popup.Handle, tray.Handle);
            Assert.IsTrue(TestTrayDocking.Pump(service.DockWindowAsync(popup.Handle, tray.Handle, () => true)));
            Assert.AreEqual(owner.Handle, GetParent(popup.Handle));
            Assert.AreEqual(0, GetWindowLong(popup.Handle, GWL_STYLE) & WS_CHILD);
            Assert.AreNotEqual(0, GetWindowLong(popup.Handle, GWL_EXSTYLE) & WS_EX_NOACTIVATE);
            Assert.AreEqual(1, GetWindowRgnBox(popup.Handle, out _), "An unplaced popup must have an empty region.");
            Assert.IsTrue(binding.IsCurrent);
            Assert.IsFalse((binding with { Owner = tray.Handle }).IsCurrent);
            Assert.IsFalse(TaskbarDockService.AlignIndependent(binding, default, false), "Hidden shell cannot reveal a popup.");
        }
        Assert.IsFalse(binding.IsCurrent);
        Assert.AreEqual(owner.Handle, GetParent(popup.Handle));
        Assert.IsFalse(TestTrayDocking.Pump(TaskbarWindow.CanDispatchPanelAsync(binding, () => true)));
    }

    [STATestMethod]
    public void Bug558_IndependentDockRejectsShellOwnershipAndRollsBackOnReentry()
    {
        using var tray = Hidden("Simulated shell");
        using var owned = Hidden("Invalid shell-owned window", tray.Handle);
        using var popup = Hidden("Local popup");
        var service = new TaskbarDockService(new DisplayMonitorService());
        Assert.IsFalse(TestTrayDocking.Pump(service.DockWindowAsync(owned.Handle, tray.Handle, () => true)));
        int style = GetWindowLong(popup.Handle, GWL_STYLE);
        int extended = GetWindowLong(popup.Handle, GWL_EXSTYLE);
        bool current = true;
        popup.AddHook((nint h, int msg, nint _, nint _, ref bool handled) =>
        {
            if (msg == 0x007d) current = false; // WM_STYLECHANGED
            return 0;
        });
        Assert.IsFalse(TestTrayDocking.Pump(service.DockWindowAsync(popup.Handle, tray.Handle, () => current)));
        Assert.IsFalse(current);
        Assert.AreEqual(style, GetWindowLong(popup.Handle, GWL_STYLE));
        Assert.AreEqual(extended, GetWindowLong(popup.Handle, GWL_EXSTYLE));
        Assert.AreEqual(0, GetParent(popup.Handle));
    }

    [TestMethod]
    public void Bug558_ShellVisibilityWithoutMotionStillRestoresInput()
    {
        var rect = new RECT { Left = -1080, Top = 2235, Right = 0, Bottom = 2283 };
        var screen = new System.Windows.Rect(-1080, 363, 1080, 1920);
        var shown = TaskbarMotionPolicy.Observe(default, rect, screen);
        var hidden = shown with { IsHidden = true, IsMoving = false };
        Assert.IsTrue(TaskbarMotionPolicy.ShouldAdvanceObservation(hidden, rect, fromSettleTimer: false));
        Assert.AreEqual(shown, TaskbarMotionPolicy.Observe(hidden, rect, screen));

        // A native hide must take the same suspension/reveal path as edge auto-hide,
        // or the WPF window returns with WS_EX_TRANSPARENT still set.
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src", "AFMediaBar.slnx")))
            root = root.Parent;
        var windows = Path.Combine(root!.FullName, "src", "AFMediaBar", "Views", "Windows");
        string host = File.ReadAllText(Path.Combine(windows, "TaskbarWindow.xaml.cs"));
        int nativeHide = host.IndexOf("!IsWindowVisible(dock.Tray)", StringComparison.Ordinal);
        int motion = host.IndexOf("previous with { IsHidden = true, IsMoving = false }", nativeHide, StringComparison.Ordinal);
        int suspend = host.IndexOf("ApplyTaskbarPresentationState(previous);", motion, StringComparison.Ordinal);
        Assert.IsTrue(nativeHide >= 0 && motion > nativeHide && suspend > motion);
        StringAssert.Contains(host, "DockWindowAsync(child, tray, Current)");
        var preferences = File.ReadAllText(Path.Combine(windows, "TaskbarFullPanelWindow.Preferences.cs"));
        StringAssert.Contains(preferences, "TransitionFor(ResolveContentMotion(), LightTaskbarEffects)");
        StringAssert.Contains(preferences, "Environment.OSVersion.Version.Build < 22000");
        Assert.IsFalse(preferences.Contains("HasIndependentDock"));
    }

    [TestMethod]
    public void Bug493_AllDockPathsShareThePendingRequestAndRetireItBeforeShutdown()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src", "AFMediaBar.slnx")))
            root = root.Parent;
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "AFMediaBar", "Views", "Windows", "TaskbarWindow.xaml.cs"));
        Assert.AreEqual(1, source.Split("_taskBarService.DockWindowAsync(").Length - 1);
        StringAssert.Contains(source, "RequestDock(_lastTaskbarHandle);");
        StringAssert.Contains(source, "RequestDock(taskbarHandle);");
        StringAssert.Contains(source, "_independentDock.HasValue && CanPresentCapsule && _lastAppliedPaintRegion is { HasRect: true }");
        StringAssert.Contains(source, "if (_independentDock is not { } dock)");
        var service = File.ReadAllText(Path.Combine(root.FullName, "src", "AFMediaBar", "Classes", "Services", "Taskbar", "TaskbarDockService.cs"));
        Assert.IsFalse(service.Contains("SHAppBarMessage(", StringComparison.Ordinal),
            "Missing geometry must not reintroduce an earlier synchronous shell probe.");
        foreach (string marker in new[] { "private void SyncCapsuleVisibility(", "internal void SuspendForEnvironmentRecovery(",
                     "if (msg == WM_NCDESTROY)", "if (taskbarHandle != _lastTaskbarHandle)" })
        {
            var start = source.IndexOf(marker, StringComparison.Ordinal);
            Assert.IsTrue(start >= 0, marker);
            int end = source.IndexOf("\n    }", start, StringComparison.Ordinal);
            StringAssert.Contains(source[start..end], "_pendingDock = null;", marker);
        }
    }
}
