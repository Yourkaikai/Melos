using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AFMediaBar;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;
using Microsoft.Extensions.DependencyInjection;
using Windows.Media.Control;

internal static partial class NativeIdle
{
    private const int ExplicitQaTrigger = 0x8000 + 0x516;
    private const nint PrivateInputTag = 0x12AC7;
    private static readonly long ProcessBirthUtc = DateTime.UtcNow.Ticks;
    private static readonly List<Mark> Boots = [];
    private static readonly MethodInfo ShowAtWorkArea = typeof(TaskbarFullPanelWindow).GetMethod("ShowAtWorkArea", Hidden)!;
    private static readonly MethodInfo WarmPresentation = typeof(TaskbarFullPanelWindow).GetMethod("WarmPresentation", Hidden)!;
    private sealed record Mark(string Name, long At, double JitMs, long Methods, long AllocBytes, int Gc0, int Gc1, int Gc2);
    private static Mark Timestamp(string name)
    {
        var now = Tick();
        return new(name, now, JitInfo.GetCompilationTime(currentThread:true).TotalMilliseconds,
            JitInfo.GetCompiledMethodCount(currentThread:true), GC.GetAllocatedBytesForCurrentThread(),
            GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
    }
    private static readonly string[] VisualNames =
        ["PanelRoot", "HeroDeck", "PlayButton", "KineticLyricStage", "MelodyStage", "StandbySleeveVisual", "PanoramicPortrait", "PanoramicBackdrop"];
    private static void MarkBoot(string name) => Boots.Add(Timestamp(name));

    private static async Task RunPanel(string edge, string node, string script, string owned, string mode)
    {
        MarkBoot("dispatcher-first-operation");
        double preManagedWallApprox;
        using (var process = Process.GetCurrentProcess())
            preManagedWallApprox = Math.Max(0, MsTicks(ProcessBirthUtc - process.StartTime.ToUniversalTime().Ticks));
        MarkBoot("before-log-service");
        var auditLogger = App.Services.GetRequiredService<AppLogService>();
        MarkBoot("after-log-service");
        auditLogger.LogSessionStart();
        MarkBoot("after-session-start-log-enqueue");
        var settings = App.Services.GetRequiredService<SettingsPersistenceService>();
        settings.Initialize();
        SettingsManager.SetLyricsEnabled(false);
        MarkBoot("after-isolated-settings");
        prune = App.Services.GetRequiredService<MemoryPruneCoordinator>();
        media = App.Services.GetRequiredService<MediaSessionService>();
        catalog = App.Services.GetRequiredService<MediaSessionCatalog>();
        BusyField.SetValue(prune, true);
        Need(!prune.RequestTrim(MemoryTrimTrigger.ManualRequest), "QA panel experiment could not gate background trim");
        prune.SetPlaybackActivityProvider(ReadAggregate);
        prune.Start();
        RequireTrimOff();
        var display = App.Services.GetRequiredService<IDisplayMonitorService>();
        display.Refresh();
        var target = display.ResolveFixedMonitor(null) ?? throw new Inconclusive("no real display for stock work-area open");
        manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        MarkBoot("actual-media-services-ready");

        await AwaitWitness("cold-panel-clean-catalog", null);
        var profile = Path.Combine(owned, "own-edge-panel-" + Guid.NewGuid().ToString("N"));
        var uri = new Uri(Path.Combine(owned, "media", "fixture.html")).AbsoluteUri;
        var ps = new ProcessStartInfo(edge) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(edge)! };
        foreach (var v in new[] { "--no-first-run", "--no-default-browser-check", "--disable-background-networking",
            "--disable-component-update", "--disable-sync", "--disable-background-mode",
            "--proxy-server=http://127.0.0.1:9", "--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE localhost",
            "--remote-debugging-address=127.0.0.1", "--remote-debugging-port=0", "--user-data-dir=" + profile, uri })
            ps.ArgumentList.Add(v);
        using var ownEdge = Process.Start(ps) ?? throw new Inconclusive("cold panel could not start signed Edge");
        try
        {
            await Browser(node, script, profile, uri, "play");
            await AwaitWitness("cold-panel-control-playing", true);
            await Browser(node, script, profile, uri, "pause");
            var original = await AwaitWitness("cold-panel-actual-paused", false);
            MarkBoot("real-edge-confirmed-paused");
            // In every arm, initialize a tiny independent WPF launcher before the measurement.
            // This makes comparisons show panel-specific cold cost, not the first WPF HWND in a bare CLR process.
            var launch = new Button { Content = "打开 Melos 实测卡片（仅隔离 QA）", MinHeight = 34 };
            host = new Window { Title = "Own native input launch pad", Content = launch,
                Width = 428, Height = 176, Left = target.WorkArea.Left + 30, Top = target.WorkArea.Top + 23,
                ShowActivated = true, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
            var padReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            host.ContentRendered += (_, _) => padReady.TrySetResult();
            host.Show();
            await padReady.Task.WaitAsync(TimeSpan.FromSeconds(4));
            MarkBoot("owned-launcher-first-content-rendered");

            if (mode == "template-warm")
            {
                MarkBoot("counterfactual-before-template-construction");
                var warm = App.Services.GetRequiredService<TaskbarFullPanelWindow>();
                bool everNative = false, disposed = false;
                warm.SourceInitialized += (_, _) => everNative = true;
                warm.Closed += (_, _) => disposed = true;
                MarkBoot("counterfactual-before-unshown-layout");
                WarmPresentation.CreateDelegate<Action>(warm)();
                MarkBoot("counterfactual-after-unshown-layout");
                Need(!everNative && !warm.IsVisible && disposed && new WindowInteropHelper(warm).Handle == 0,
                    "counterfactual unexpectedly created an HWND or did not close its unshown panel");
            }
            await Task.Delay(300);
            MarkBoot("before-first-press");
            Log("panel-boot", new { mode, approximateNativeEntryMs = preManagedWallApprox,
                os = Environment.OSVersion.VersionString, architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                assembly = typeof(TaskbarFullPanelWindow).Assembly.GetName().Version?.ToString(),
                appHostStartup = "not started; real resources, log, settings, media services",
                wpfTier = RenderCapability.Tier >> 16, dpi = VisualTreeHelper.GetDpi(host).PixelsPerInchX,
                phases = Relative(Boots[0], Boots), deviceCache = "process-cold, not fresh OS boot" });

            if (Environment.GetEnvironmentVariable("MELOS_QA_R2R_CONTROLS") == "true")
                ReadMemoryCounters("before-first-open",0);
            for (var n = 1; n <= 3; n++)
            {
                await PressAndMeasure(n, mode, launch, target.WorkArea, target.DeviceId);
                var stillPaused = await AwaitWitness($"after-actual-panel-n{n}", false);
                Need(ReferenceEquals(original.Own, stillPaused.Own), "actual Edge SMTC was replaced during matched panel runs");
                await Task.Delay(230);
            }
            await Browser(node, script, profile, uri, "state");
            RequireTrimOff();
            Log("result", new { conditionCoverage = "complete", mode, actualOpenings = 3, productionSourcesUnchanged = true,
                scope = "target-verified Windows input or explicit own-queue control; read per-opening mode", noBackgroundWorkingSetTrim = true });
        }
        finally
        {
            if (!ownEdge.HasExited)
            {
                ownEdge.CloseMainWindow();
                try { await ownEdge.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
                catch (TimeoutException) { ownEdge.Kill(entireProcessTree:true); await ownEdge.WaitForExitAsync(); }
            }
        }
    }

    private static double MsTicks(long ticks) => TimeSpan.FromTicks(ticks).TotalMilliseconds;

    private static object[] Relative(Mark origin, IEnumerable<Mark> marks) => marks.Select(m => (object)new
    {
        name = m.Name, ms = Ms(origin.At,m.At), uiJitMs = m.JitMs-origin.JitMs,
        compiledOnUi = m.Methods-origin.Methods, bytesOnUi = m.AllocBytes-origin.AllocBytes,
        gc = new[] { m.Gc0-origin.Gc0,m.Gc1-origin.Gc1,m.Gc2-origin.Gc2 }
    }).ToArray();

    private static async Task PressAndMeasure(int n, string mode, Button launch, Rect work, string device)
    {
        var trigger = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dictionary<string, Mark> marks = [];
        Mark StartMark = null!;
        void Add(string key) { if (!marks.ContainsKey(key)) marks.Add(key,Timestamp(key)); }
        TaskbarFullPanelWindow? panel = null;
        nint hwnd = new WindowInteropHelper(host).Handle, panelHwnd = 0;
        Need(hwnd != 0 && Owns(hwnd), "foreign launch window rejected");
        var source = HwndSource.FromHwnd(hwnd) ?? throw new Inconclusive("no owned launcher native hook");
        bool sent = false, wasVisible = false;
        var children = new List<(string Tag, FrameworkElement Child)>();
        var motionRootVisible = false;
        var nativeMessageCount = 0;
        var routedMouseDown = false;
        string inputRoute = "unassigned";

        nint Hook(nint window, int msg, nint wp, nint lp, ref bool handled)
        {
            if (window != hwnd || !sent) return 0;
            if (msg == ExplicitQaTrigger && wp == PrivateInputTag && inputRoute == "own-HWND-command-control")
            {
                handled = true;
                nativeMessageCount++;
                Add("reserved-command-received");
                OpenActualPanel();
            }
            return 0;
        }

        void ObserveOsQueue(ref MSG message, ref bool handled)
        {
            // Observe the WPF thread's retrieved native input before WPF handles or translates it.
            // Leave 'handled' untouched.
            if (message.hwnd == hwnd && message.message == 0x201 && GetMessageExtraInfo() == PrivateInputTag &&
                sent && inputRoute == "verified-window-mouse")
            {
                nativeMessageCount++;
                Add("tagged-WM_LBUTTONDOWN");
            }
        }

        void ObserveVisuals()
        {
            foreach (var (tag,child) in children)
            {
                if (child.IsLoaded && child.IsVisible && child.ActualWidth > 0 && child.ActualHeight > 0)
                    Add("visual-ready-" + tag);
            }
        }

        void Frame(object? _, EventArgs __)
        {
            if (panel is null || panelHwnd == 0 || !IsWindowVisible(panelHwnd) || !panel.IsLoaded)
                return;
            var root=panel.FindName("PanelRoot") as FrameworkElement;
            var play=panel.FindName("PlayButton") as FrameworkElement;
            if (root?.Opacity > .05 && play is { IsVisible:true, ActualWidth: > 0 })
            {
                Add("wpf-render-callback-opacity-over-5pct");
                motionRootVisible = true;
            }
            if (root?.Opacity >= .90)
            {
                Add("wpf-render-callback-opacity-over-90pct");
                finished.TrySetResult();
            }
            ObserveVisuals();
        }

        void MousePress(object sender, MouseButtonEventArgs e)
        {
            if (!sent || inputRoute != "verified-window-mouse" || panel is not null)
                return;
            e.Handled = true;
            routedMouseDown = true;
            OpenActualPanel();
        }

        void OpenActualPanel()
        {
            if (panel is not null) return;
            try
            {
                Add(routedMouseDown ? "wpf-owned-control-mouse-handler" : "wpf-owned-hwnd-control-handler");
                Add("before-stock-panel-factory");
                panel = App.Services.GetRequiredService<TaskbarFullPanelWindow>();
                Add("after-stock-panel-factory");
                foreach (var visual in VisualNames)
                    if (panel.FindName(visual) is FrameworkElement child)
                        children.Add((visual,child));

                panel.SourceInitialized += (_, _) =>
                {
                    panelHwnd = new WindowInteropHelper(panel).Handle;
                    Need(panelHwnd != 0 && Owns(panelHwnd), "production panel handle not owned");
                    Add("source-initialized-hwnd-created");
                };
                panel.IsVisibleChanged += (_, _) =>
                {
                    if (panel.IsVisible) Add("wpf-window-visible");
                };
                panel.Loaded += (_, _) =>
                {
                    Add("wpf-loaded");
                    ObserveVisuals();
                };
                panel.ContentRendered += (_, _) =>
                {
                    wasVisible = panel.IsVisible && panel.IsLoaded && panelHwnd != 0 && IsWindowVisible(panelHwnd) && Owns(panelHwnd);
                    Add("wpf-content-rendered");
                    ObserveVisuals();
                    if (wasVisible) ready.TrySetResult();
                };
                panel.Closed += (_, _) => closed.TrySetResult();
                CompositionTarget.Rendering += Frame;
                Add("before-stock-show-at-work-area");
                ShowAtWorkArea.CreateDelegate<Action<Rect,string>>(panel)(work, device);
                if (panelHwnd != 0 && IsWindowVisible(panelHwnd)) Add("win32-visible-by-show-return");
                Add("after-stock-show-at-work-area");
                trigger.TrySetResult();
            }
            catch (Exception ex) { trigger.TrySetException(ex); }
        }

        try
        {
            // Identify our actual on-screen target. No click goes to foreign or obscured windows.
            host.Topmost = true;
            await host.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(50);
            source.AddHook(Hook);
            ComponentDispatcher.ThreadPreprocessMessage += ObserveOsQueue;
            launch.PreviewMouseLeftButtonDown += MousePress;
            using var queue = new InputProbe(host);
            await Task.Delay(190);
            var onScreen = launch.PointToScreen(new Point(launch.ActualWidth/2, launch.ActualHeight/2));
            var point = new ScreenPoint { X=(int)Math.Round(onScreen.X), Y=(int)Math.Round(onScreen.Y) };
            var verifiedPoint = IsWindowVisible(hwnd) && Owns(hwnd) && WindowFromPoint(point) == hwnd &&
                SetCursorPos(point.X, point.Y) && GetCursorPos(out var observed) &&
                observed.X==point.X && observed.Y==point.Y && WindowFromPoint(observed)==hwnd;
            if (verifiedPoint)
            {
                inputRoute = "verified-window-mouse";
                var events = new[]
                {
                    new NativeInput { Type=0, Union = new() { Mouse = new() { Flags=2, ExtraInfo=PrivateInputTag } } },
                    new NativeInput { Type=0, Union = new() { Mouse = new() { Flags=4, ExtraInfo=PrivateInputTag } } }
                };
                StartMark = Timestamp("sendinput-target-verified-lmb-start");
                sent = true;
                Need(SendInput((uint)events.Length, events, Marshal.SizeOf<NativeInput>()) == events.Length,
                    "actual Windows mouse injection was not accepted");
                Add("sendinput-return");
            }
            else
            {
                inputRoute = "own-HWND-command-control";
                StartMark = Timestamp("reserved-command-enqueue");
                sent = true;
                Need(Owns(hwnd) && PostMessageW(hwnd, ExplicitQaTrigger, PrivateInputTag, 0),
                    "native command to our own WPF window failed");
                Add("posted-own-command");
            }
            await trigger.Task.WaitAsync(TimeSpan.FromSeconds(6));
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(6));
            // Opacity checkpoints separate "render notification" from the animation reaching its final appearance.
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(4));
            await Task.Delay(95);
            await queue.Finish();
            Need(panel is { IsVisible:true, ActualWidth: > 100 } && wasVisible && motionRootVisible && nativeMessageCount == 1 &&
                (inputRoute != "verified-window-mouse" || routedMouseDown),
                "did not capture the labelled native-input route through our visible rendered WPF panel");
            var openQueue = queue.WindowSamples;
            var start = marks["before-stock-panel-factory"];
            var end = marks["after-stock-show-at-work-area"];
            Log("panel-open", new
            {
                mode, n, cold = n==1, inputRoute, source="owned WPF -> original stock work-area open",
                width=panel.ActualWidth,height=panel.ActualHeight,
                landmarks = Relative(StartMark, marks.Values.OrderBy(x=>x.At)),
                requestToNative = Ms(StartMark.At,marks[inputRoute == "verified-window-mouse" ? "tagged-WM_LBUTTONDOWN" : "reserved-command-received"].At),
                constructMs = Ms(start.At,marks["after-stock-panel-factory"].At),
                constructionJitMs = marks["after-stock-panel-factory"].JitMs-start.JitMs,
                visibilityUpperBoundMs = Ms(StartMark.At,marks["win32-visible-by-show-return"].At),
                stockShowRouteMs = Ms(marks["before-stock-show-at-work-area"].At,end.At),
                showJitMs= end.JitMs-marks["before-stock-show-at-work-area"].JitMs,
                nativeMessagesDuringFactoryOrShow = Distribution(openQueue.Where(p=>p.Post<end.At && p.Handle>start.At).Select(p=>p.QueueMs)),
                nativeMessagesTotal = Distribution(openQueue.Select(p=>p.QueueMs)), failedNativePosts = queue.FailedNativePosts,
                clipboardUsed=false, shellEmbedded=false, physicalPixelsMeasured=false
            });
            records!.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { stage="panel-input-clocks",mode,n,
                frequency=Stopwatch.Frequency,points=marks.Values.OrderBy(x=>x.At), pulses=openQueue }));
            if (Environment.GetEnvironmentVariable("MELOS_QA_R2R_CONTROLS") == "true")
            {
                var controls = new string[] { "PreviousButton","PlayButton","NextButton","ProgressSlider","PanelLyricsToggle","AudioPopoverButton","PanelMoreButton" };
                Log("first-screen-controls", new { n, items=controls.Select(name =>
                {
                    if (panel.FindName(name) is not FrameworkElement control) throw new Inconclusive("missing stock control " + name);
                    var box=control.TransformToAncestor(panel).TransformBounds(new Rect(new Point(0,0),control.RenderSize));
                    return new { name, control.IsEnabled, control.IsHitTestVisible, control.IsVisible,
                        box=new[] { Math.Round(box.X,2),Math.Round(box.Y,2),Math.Round(box.Width,2),Math.Round(box.Height,2) } };
                }).ToArray() });
                ReadMemoryCounters("panel-open",n);
            }
            var c0=Timestamp("before-stock-close-request");
            CloseMethod.CreateDelegate<Action>(panel)();
            var c1=Timestamp("after-stock-close-request");
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(4));
            Need(!IsWindow(panelHwnd) && !panel.IsVisible, "closing did not destroy owned panel HWND");
            Log("panel-close",new {mode,n,requestUiMs=Ms(c0.At,c1.At),elapsedToDestroyMs=Ms(c0.At,Tick()),jitUiMs=c1.JitMs-c0.JitMs});
        }
        finally
        {
            CompositionTarget.Rendering -= Frame;
            source.RemoveHook(Hook);
            ComponentDispatcher.ThreadPreprocessMessage -= ObserveOsQueue;
            launch.PreviewMouseLeftButtonDown -= MousePress;
            host.Topmost = false;
            if (panel is { IsVisible:true }) panel.Close();
        }
    }

    private static void ReadMemoryCounters(string label,int n)
    {
        using var p=Process.GetCurrentProcess();
        Log("probe-memory",new {label,n,privateBytes=p.PrivateMemorySize64,workingSet=p.WorkingSet64});
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeInput { public uint Type; public NativeInputUnion Union; }
    [StructLayout(LayoutKind.Explicit)]
    private struct NativeInputUnion
    {
        [FieldOffset(0)] public NativeMouse Mouse;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMouse { public int X,Y; public uint Data,Flags,Time; public nint ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint { public int X,Y; }
    [DllImport("user32.dll")] private static extern nint GetMessageExtraInfo();
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(ScreenPoint point);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetCursorPos(out ScreenPoint point);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll", SetLastError=true)] private static extern uint SendInput(uint count, [In] NativeInput[] events, int nativeSize);
}
