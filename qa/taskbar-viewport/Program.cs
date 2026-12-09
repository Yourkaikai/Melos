using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using AFMediaBar;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Settings;
using AFMediaBar.ViewModels.Windows;
using AFMediaBar.Views.Windows;
using Microsoft.Extensions.DependencyInjection;
using static AFMediaBar.Classes.Interop.NativeMethods;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_REF") != "refs/heads/fix/taskbar-auto-hide-anchor-20261209" ||
            args.Length != 1 || args[0] is not ("old" or "candidate"))
            return 90;

        try
        {
            var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
            // The generated application registers ordinary WPF event delegates. Resources are
            // already loaded; remove the app-wide startup and exit handlers before pumping.
            app.Startup -= (StartupEventHandler)typeof(App).GetMethod("OnStartup", BindingFlags.Instance | BindingFlags.NonPublic,
                null, [typeof(object), typeof(StartupEventArgs)], null)!.CreateDelegate(typeof(StartupEventHandler), app);
            app.Exit -= (ExitEventHandler)typeof(App).GetMethod("OnExit", BindingFlags.Instance | BindingFlags.NonPublic,
                null, [typeof(object), typeof(ExitEventArgs)], null)!.CreateDelegate(typeof(ExitEventHandler), app);
            VerifyFramelessControl();
            VerifyBordered(args[0] == "old");
            VerifyAvoidIconsDisabled(args[0] == "old");
            Console.WriteLine(args[0] == "old" ? "EXACT_OLD_VISIBLE_THEN_COLLAPSED" : "CANDIDATE_CLIENT_RESIZE_PASSES");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void VerifyFramelessControl()
    {
        using var host = new Fixture(bordered: false, avoidIcons: true);
        Check(host.Client.Equals(host.Outer), "Frameless native positive control unexpectedly has insets");
        var budget = Invoke<double>(host.Window, "GetAvailablePrimaryLengthDip", LayoutOrientation.Horizontal);
        Check(Near(budget, host.Probe.Range(host.Client).Length / host.Dpi), "Frameless capacity misses its primary span");
        var before = host.VisibleRegion("frameless before");
        Invoke(host.Window, "ApplyAnimatedBarFrame", 315.0);
        var after = host.VisibleRegion("frameless after");
        Print(new { mode="frameless-control", client=Bounds(host.Client), before=Bounds(before), after=Bounds(after), budget });
    }

    private static void VerifyBordered(bool old)
    {
        using var host = new Fixture(bordered: true, avoidIcons: true);
        Check(host.Client.Left > host.Outer.Left && host.Client.Right < host.Outer.Right &&
            Width(host.Client) + 4 < Width(host.Outer), "Did not obtain real left and right non-client insets");
        // These two distinct, completed probe keys simulate a recent ordinary resize/settings snap.
        // They never change the actual HWND readback; the independent probe is only the occupied-area fixture.
        var expectedClient = host.Probe.Range(host.Client).Length / host.Dpi;
        var expectedOuter = host.Probe.Range(host.Outer).Length / host.Dpi;
        Check(expectedOuter > expectedClient + 40, "The two capacities must be distinct");
        var before = host.VisibleRegion("real bordered WPF before the resize");
        var count = host.Dock.OuterReads;
        var dpiReads = host.Dock.DpiReads;
        var budget = Invoke<double>(host.Window, "GetAvailablePrimaryLengthDip", LayoutOrientation.Horizontal);
        Invoke(host.Window, "ApplyAnimatedBarFrame", 315.0);
        int regionKind = ReadRegion(host.Child, out var after);
        bool visible = host.Window.Visibility == Visibility.Visible && User32Visible(host.Child);
        int extraOuter = host.Dock.OuterReads - count;
        int extraDpi = host.Dock.DpiReads - dpiReads;
        Print(new { mode="bordered", old, outer=Bounds(host.Outer), client=Bounds(host.Client), budget, expectedClient,
            expectedOuter, visibleBefore=true, regionKind, visibleAfter=visible, before=Bounds(before), after=Bounds(after),
            nativeAlignment=Bounds(host.ChildRect()), extraOuter, extraDpi });
        if (old)
        {
            Check(Near(budget, expectedOuter) && !visible && regionKind == 1 && extraOuter >= 2 && extraDpi >= 2,
                "Expected exact old outer budget overwrite and collapsed/empty real WPF resize frame");
            return;
        }

        Check(Near(budget, expectedClient) && visible && regionKind >= 2 && extraOuter == 0 && extraDpi == 0,
            "Expected unchanged client cache and a useful real WPF region with no native reads on the resize path");
        int paintHalo = (int)Math.Ceiling(AFMediaBar.Components.CapsuleRimLight.Extent * host.Dpi);
        var measured = new List<int>();
        for (int i=0; i<16; i++)
        {
            double width = i % 2 == 0 ? 245 : 365;
            var capacity = Invoke<double>(host.Window, "GetAvailablePrimaryLengthDip", LayoutOrientation.Horizontal);
            Check(Near(capacity, expectedClient), "Legitimate repeated resize changed the client budget");
            Invoke(host.Window, "ApplyAnimatedBarFrame", width);
            var region = host.VisibleRegion("legitimate repeated capsule resize " + i);
            Check(region.Left >= 0 && region.Right <= Width(host.Client), "This test's painted region exceeded the verified client");
            int expectedPaint = (int)Math.Round(width * host.Dpi) + 2 * paintHalo;
            int actualPaint = Width(region);
            Check(actualPaint == expectedPaint,
                $"Actual clipped width {actualPaint} != requested physical width plus both paint margins {expectedPaint}");
            measured.Add(actualPaint);
        }
        Check(host.Dock.OuterReads == count && host.Dock.DpiReads == dpiReads, "Repeated frames queried HWND/DPI");
        Check(host.ChildRect().Equals(host.Client), "Aligned child moved during ordinary capsule resize");

        // No new occupancy/size query is allowed to fall back to an outer key while a reveal/reparent is pending.
        Invoke(host.Window, "InvalidateNativeTaskbarPlacement");
        int probes = host.Probe.Started;
        var unresolved = Invoke<double>(host.Window, "GetAvailablePrimaryLengthDip", LayoutOrientation.Horizontal);
        Check(unresolved == 0 && host.Probe.Started == probes && host.Dock.OuterReads == count,
            "Without verified placement, a deferred size must not touch the native outer/probe caches");
        int noProofProbeCalls = host.Probe.Started - probes;
        Invoke(host.Window, "CalculateAndSetPosition", host.Parent.Handle, host.Child);
        host.VisibleRegion("real normal reposition after invalidation");
        Print(new { mode="bordered-repeated-candidate", frames=16, stableAligned=true, noFrameNativeReads=true,
            paintHalo, measured, noProofBudget=unresolved, noProofProbeCalls, returnedVisible=true });
    }

    private static void VerifyAvoidIconsDisabled(bool old)
    {
        using var host = new Fixture(bordered: true, avoidIcons: false);
        int before = host.Probe.Started;
        var capacity = Invoke<double>(host.Window, "GetAvailablePrimaryLengthDip", LayoutOrientation.Horizontal);
        var expected = (Width(old ? host.Outer : host.Client) - 2 * Math.Max(6, (int)Math.Round(6 * Math.Max(1, host.Dpi)))) / host.Dpi;
        Check(Near(capacity, expected), "Unexpected manual-fit width");
        Invoke(host.Window, "ApplyAnimatedBarFrame", 315.0);
        var region = host.VisibleRegion("avoid-icons OFF");
        Check(host.Probe.Started == before, "Turning icon avoidance off must not start occupancy probes");
        Print(new { mode="bordered-avoid-icons-off", old, budget=capacity, region=Bounds(region), probeCalls=0 });
    }

    private sealed class Fixture : IDisposable
    {
        public HwndSource Parent { get; }
        public TaskbarWindow Window { get; }
        public IntPtr Child { get; }
        public RECT Outer { get; }
        public RECT Client { get; }
        public double Dpi { get; }
        public BorderedDock Dock { get; }
        public Ranges Probe { get; }
        public Fixture(bool bordered, bool avoidIcons)
        {
            SettingsManager.Current.WindowMode = WindowMode.Taskbar;
            SettingsManager.Current.LayoutOrientationMode = LayoutOrientationMode.Horizontal;
            SettingsManager.Current.TaskbarBarEnabled = true;
            SettingsManager.Current.TaskbarBarAvoidIcons = avoidIcons;
            SettingsManager.Current.Position = TaskbarBarPosition.Start;
            SettingsManager.Current.LyricsEnabled = false;

            Parent = new HwndSource(new HwndSourceParameters("Melos QA owned test parent")
            {
                Width=800, Height=150, PositionX=58, PositionY=260,
                WindowStyle=bordered ? 0x10cf0000 : unchecked((int)0x90000000),
                ExtendedWindowStyle=WS_EX_NOACTIVATE,
            });
            Check(GetWindowRect(Parent.Handle, out var outer), "No real parent outer bounds");
            Outer = outer;
            Check(GetClient(Parent.Handle, out var client), "No real parent client bounds");
            POINT origin = default;
            Check(ClientToScreen(Parent.Handle, ref origin), "No real client screen origin");
            Client = new RECT { Left=origin.X, Top=origin.Y, Right=origin.X+client.Right, Bottom=origin.Y+client.Bottom };
            Dpi = GetDpiForWindow(Parent.Handle) / 96d;
            Check(Dpi > 0, "No native DPI");
            var sp = App.Services;
            Dock = new BorderedDock(Parent.Handle, sp.GetRequiredService<ITaskbarDockService>());
            Probe = new Ranges(Client, Outer);
            var occupied = new TaskbarOccupiedAreaService(Probe);
            Window = new TaskbarWindow(Dock, "owned-fixture", sp.GetRequiredService<MainWindowViewModel>(),
                new NoHostActions(), sp.GetRequiredService<WindowAppearanceService>(), occupied,
                sp.GetRequiredService<TaskbarLengthConstraintsService>(), sp.GetRequiredService<GlobalInteractionRouter>(),
                sp.GetRequiredService<AudioInteractionService>(), sp.GetRequiredService<AudioMonitorService>(),
                sp.GetRequiredService<MediaSourceActivationService>(), sp.GetRequiredService<SystemMetricsMonitorService>(),
                sp.GetRequiredService<ScreenBackgroundSampler>(), sp.GetRequiredService<NativeMouseInputMonitor>(),
                sp.GetRequiredService<MemoryPruneCoordinator>());
            Child = new WindowInteropHelper(Window).Handle;
            Check(Child != IntPtr.Zero && GetParent(Child) == Parent.Handle, "The real WPF taskbar child did not dock");
            Window.ApplySnapshot(MediaSnapshot.Disconnected with
            {
                IsConnected = true, IsPlaying = true, CanPlayPause = true, SourceId = "melos-local-geometry-fixture",
                SourceName = "Melos isolated fixture", Title = "Native visible test session",
                Artist = "Generated QA metadata"
            });
            var readyBy = DateTime.UtcNow.AddSeconds(4);
            int padding = Math.Max(6, (int)Math.Round(6 * Math.Max(1, Dpi)));
            bool cacheReady;
            do
            {
                Flush();
                if (avoidIcons)
                {
                    occupied.GetSafePrimaryRanges(Parent.Handle, Client, LayoutOrientation.Horizontal, Dpi, padding);
                    occupied.GetSafePrimaryRanges(Parent.Handle, Outer, LayoutOrientation.Horizontal, Dpi, padding);
                }
                cacheReady = !avoidIcons ||
                    occupied.GetSafePrimaryRanges(Parent.Handle, Client, LayoutOrientation.Horizontal, Dpi, padding).Count == 1 &&
                    occupied.GetSafePrimaryRanges(Parent.Handle, Outer, LayoutOrientation.Horizontal, Dpi, padding).Count == 1;
                Invoke(Window, "CalculateAndSetPosition", Parent.Handle, Child);
                if (cacheReady && Window.Visibility == Visibility.Visible && User32Visible(Child) &&
                    ReadRegion(Child, out _) >= 2)
                    break;
                Thread.Sleep(55);
            } while (DateTime.UtcNow < readyBy);
            Print(new { mode="fixture", bordered, avoidIcons, outer=Bounds(Outer), client=Bounds(Client), dpi=Dpi,
                safe=(bool)Field(Window, "_hasSafePlacement")!, confirmed=Field(Window, "_confirmedTaskbarViewport") is not null,
                state=Field(Window, "_taskbarMotionState")?.ToString(), span=(DateTime)Field(Window, "_skipOccupiedAreaProbeUntilUtc")!,
                policyHide=((AFMediaBar.Components.TaskBarMediaControl)Window.FindName("MediaControl")).ShouldHideTaskbarWindow,
                actualProbeStarts=Probe.Started, cacheReady, visible=Window.Visibility.ToString(), nativeVisible=User32Visible(Child) });
            Check(cacheReady, "Could not warm both probe keys for exact A/B");
            Check(ChildRect().Equals(Client), "Independently read real child rect does not match parent client");
            VisibleRegion("initial setup");
        }

        public RECT ChildRect()
        {
            Check(GetWindowRect(Child, out var box), "Cannot read WPF child HWND");
            return box;
        }

        public RECT VisibleRegion(string path)
        {
            int kind = ReadRegion(Child, out var region);
            Check(Window.Visibility == Visibility.Visible && User32Visible(Child) && kind >= 2 && Width(region)>0,
                path + ": real WPF or native region was not visible; WPF=" + Window.Visibility + " region=" + kind);
            return region;
        }

        public void Dispose()
        {
            Window.Close();
            Parent.Dispose();
            Flush();
        }
    }

    private sealed class BorderedDock(IntPtr ownParent, ITaskbarDockService native) : ITaskbarDockService
    {
        public int OuterReads { get; private set; }
        public int DpiReads { get; private set; }
        public IntPtr GetSelectedTaskbarHandle(string? monitor, out bool primary) { primary = true; return ownParent; }
        public double GetTaskbarDpiScale(IntPtr taskbar) { DpiReads++; return taskbar == ownParent ? GetDpiForWindow(ownParent) / 96d : 0; }
        public bool TryGetTaskbarRect(IntPtr taskbar, out RECT rect)
        {
            OuterReads++;
            rect=default;
            return taskbar == ownParent && GetWindowRect(ownParent, out rect);
        }
        public TaskbarEdge GetTaskbarEdge(IntPtr taskbar) => TaskbarEdge.Bottom;
        public bool IsTaskbarVertical(IntPtr taskbar) => false;
        public bool DockWindow(IntPtr child, IntPtr taskbar) => taskbar == ownParent && native.DockWindow(child, ownParent);
        public void UndockWindow(IntPtr child) { if (GetParent(child) == ownParent) native.UndockWindow(child); }
        public void SetWindowPosition(IntPtr child, IntPtr taskbar, RECT outer, int width, int height)
        { if (taskbar == ownParent && GetParent(child) == ownParent) native.SetWindowPosition(child, ownParent, outer, width, height); }
        public void ApplyInputRegion(IntPtr child, IReadOnlyList<RECT> rects)
        { if (GetParent(child) == ownParent) native.ApplyInputRegion(child, rects); }
    }

    private sealed class Ranges(RECT client, RECT outer) : ITaskbarOccupiedAreaProbe
    {
        public int Started { get; private set; }
        public TaskbarPrimaryRange Range(RECT rect) => rect.Equals(client)
            ? new TaskbarPrimaryRange(90, Width(rect)-106)
            : new TaskbarPrimaryRange(46, Width(rect)-48);
        public void Start(IntPtr taskbar, RECT bounds, LayoutOrientation orientation, double dpi, int padding,
            Action<IReadOnlyList<TaskbarPrimaryRange>> ok, Action fail)
        {
            Started++;
            if (!bounds.Equals(client) && !bounds.Equals(outer)) { fail(); return; }
            // Deterministic completed fixture; product service still owns and queries its real caches.
            ok([Range(bounds)]);
        }
    }

    private sealed class NoHostActions : ITaskbarWindowHostActions
    {
        public bool IsEnvironmentRecovering => false;
        public void RecreateTaskbarWindow() { }
        public void RequestTaskbarHostReload() { }
    }

    private static object? Field(TaskbarWindow target, string name) =>
        typeof(TaskbarWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);
    private static object? Invoke(TaskbarWindow target, string method, params object[] args) =>
        typeof(TaskbarWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);
    private static T Invoke<T>(TaskbarWindow target, string method, params object[] args) => (T)Invoke(target, method, args)!;
    private static void Flush() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
    private static void Check(bool pass, string message) { if (!pass) throw new InvalidOperationException(message); }
    private static int Width(RECT r) => r.Right - r.Left;
    private static bool Near(double a, double b) => Math.Abs(a-b) < .01;
    private static int[] Bounds(RECT r) => [r.Left, r.Top, r.Right, r.Bottom];
    private static void Print<T>(T data) => Console.WriteLine(JsonSerializer.Serialize(data));

    [DllImport("user32", EntryPoint="GetClientRect")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClient(IntPtr hwnd, out RECT rect);
    [DllImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr hwnd, ref POINT origin);
    [DllImport("user32", EntryPoint="IsWindowVisible")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool User32Visible(IntPtr hwnd);
    [DllImport("user32", EntryPoint="GetWindowRgnBox")]
    private static extern int ReadRegion(IntPtr hwnd, out RECT rect);
}
