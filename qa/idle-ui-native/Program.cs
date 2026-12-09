using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using AFMediaBar;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;
using Microsoft.Extensions.DependencyInjection;
using Windows.Media.Control;
using static WindowsMediaController.MediaManager;

internal static partial class NativeIdle
{
    private const string Title = "MelosQA-Tone-Alpha";
    private const int Rounds = 24;
    private const int PeriodMs = 280;
    private const double TailMs = 35;
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    private static readonly FieldInfo BusyField = typeof(MemoryPruneCoordinator).GetField("_trimWorkerActive", Hidden)!;
    private static readonly FieldInfo TrimUtc = typeof(MemoryPruneCoordinator).GetField("_lastTrimUtc", Hidden)!;
    private static readonly MethodInfo DetectMethod = typeof(MemoryPruneCoordinator).GetMethod("DetectSmtcPlayback", Hidden)!;
    private static readonly MethodInfo CloseMethod = typeof(TaskbarFullPanelWindow).GetMethod("RequestClose", Hidden)!;
    private static StreamWriter? records;
    private static bool tracing;
    private static int callbackCount;
    private static bool? callbackResult;
    private static double? callbackMs;
    private static MemoryPruneCoordinator prune = null!;
    private static MediaSessionCatalog catalog = null!;
    private static MediaSessionService media = null!;
    private static GlobalSystemMediaTransportControlsSessionManager manager = null!;
    private static Window host = null!;
    private static Func<bool> detect = null!;

    private sealed record Sample(string Kind, long Start, long End, bool? Cached, double? CachedMs,
        int CachedCalls, bool? Detected, string? WinRtStatus, string? Error)
    { public double DurationMs => Ms(Start, End); }
    private sealed record Pulse(long Post, long Handle, double WakerLateMs)
    { public double QueueMs => Ms(Post, Handle); }
    private sealed record Witness(MediaSession? Own, int NativeCount, int CatalogCount, string? Playback, bool? Cached, string? Why, string? OwnerRoute = null)
    { public bool Valid => Why is null; }
    private sealed class Inconclusive(string reason) : Exception(reason) { }
    private static double Ms(long from, long to) => 1000.0 * (to - from) / Stopwatch.Frequency;
    private static long Tick() => Stopwatch.GetTimestamp();
    private static void Need(bool b, string message) { if (!b) throw new Inconclusive(message); }
    private static bool IsEdge(string? source) => !string.IsNullOrWhiteSpace(source) && source.Contains("edge", StringComparison.OrdinalIgnoreCase);
    private static void Log(string stage, object data)
    {
        var encoded = JsonSerializer.Serialize(new { stage, data });
        records!.WriteLine(encoded);
        Console.WriteLine("NATIVE_IDLE " + encoded);
    }

    // Report an observed sample, not an estimator with interpolated tails for tiny samples.
    private static object Distribution(IEnumerable<double> input)
    {
        var x = input.Order().ToArray();
        double? P(double p) => x.Length == 0 ? null : x[(int)Math.Ceiling(p * x.Length) - 1];
        return new { n = x.Length, p50 = P(.5), p95 = P(.95), max = P(1), atLeast35ms = x.Count(v => v >= TailMs) };
    }
    private static bool Owns(nint window) { GetWindowThreadProcessId(window, out var pid); return pid == (uint)Environment.ProcessId; }
    private static void RequireTrimOff()
    {
        if (BusyField.GetValue(prune) is not true || TrimUtc.GetValue(prune) is not DateTime dt || dt != default ||
            prune.CurrentLevel != MemoryPruneLevel.None)
            throw new InvalidOperationException("QA process attempted to leave the non-trimming measurement state.");
    }
    private static bool ReadAggregate()
    {
        if (!tracing) return media.IsAnyPlaybackActive;
        var at = Tick();
        try
        {
            var b = media.IsAnyPlaybackActive;
            callbackResult = b;
            return b;
        }
        finally
        {
            callbackCount++;
            callbackMs = Ms(at, Tick());
        }
    }
    private static Sample Measure(string kind, MediaSession? session, Action? work = null)
    {
        host.Dispatcher.VerifyAccess();
        bool? seen = null;
        GlobalSystemMediaTransportControlsSessionPlaybackStatus? state = null;
        string? error = null;
        callbackCount = 0;
        callbackResult = null;
        callbackMs = null;
        tracing = kind == "evaluate";
        long start = Tick(), end;
        try
        {
            switch (kind)
            {
                case "evaluate": prune.Evaluate(); break;
                case "detect": seen = detect(); break;
                case "native": state = session!.ControlSession.GetPlaybackInfo().PlaybackStatus; break;
                default: work!(); break;
            }
        }
        catch (Exception e) { error = e.GetType().Name; }
        finally { end = Tick(); tracing = false; }
        return new Sample(kind, start, end, callbackResult, callbackMs, callbackCount, seen, state?.ToString(), error);
    }

    private static async Task<Witness> ReadWitness(bool? expectPlaying)
    {
        bool good = catalog.TryGetSnapshot(out var wrappers);
        var sessions = manager.GetSessions();
        if (!good) return new(null, sessions.Count, wrappers.Length, null, null, "catalog not ready");
        if (expectPlaying is null)
        {
            var activity = media.IsAnyPlaybackActive;
            bool empty = sessions.Count == 0 && wrappers.Length == 0 && !activity &&
                media.CurrentSnapshot is not { IsConnected: true };
            return new(null, sessions.Count, wrappers.Length, null, activity, empty ? null : "not empty/stable");
        }
        if (sessions.Count != 1 || wrappers.Length != 1)
            return new(null, sessions.Count, wrappers.Length, null, null, "did not see exactly one native session and one Melos wrapper");
        var s = sessions[0]; var wrapper = wrappers[0];
        var projected = wrapper.ControlSession;
        if (projected is null)
            return new(null, sessions.Count, wrappers.Length, null, null, "wrapper did not expose a live WinRT control");
        var props = await s.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        var wrapperProps = await projected.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        if (!string.Equals(Title, props?.Title, StringComparison.Ordinal) ||
            !string.Equals(Title, wrapperProps?.Title, StringComparison.Ordinal) ||
            props?.Artist != "Melos QA Fixture" || wrapperProps?.Artist != "Melos QA Fixture")
            return new(null, sessions.Count, wrappers.Length, null, null, "native and wrapper did not both present our owned fixture metadata");
        var status = s.GetPlaybackInfo().PlaybackStatus.ToString();
        var wrapperStatus = projected.GetPlaybackInfo().PlaybackStatus.ToString();
        var expected = expectPlaying.Value ? "Playing" : "Paused";
        var cached = media.IsAnyPlaybackActive;
        var snapshot = media.CurrentSnapshot;
        // Do not assume the catalogue key equals the Windows app ID. Only log
        // alias categories, never unrelated session details. The fixture title and
        // artist are checked on both controls and the real published snapshot.
        var tag = (IsEdge(s.SourceAppUserModelId) ? "native-edge" : "native-opaque") +
            (IsEdge(projected.SourceAppUserModelId) ? "/wrapped-edge" : "/wrapped-opaque") +
            (string.Equals(s.SourceAppUserModelId, projected.SourceAppUserModelId, StringComparison.OrdinalIgnoreCase) ? "/same-aumid" : "/alias-aumid") +
            (string.Equals(wrapper.Id, s.SourceAppUserModelId, StringComparison.OrdinalIgnoreCase) ? "/matching-wrapper-key" : "/distinct-wrapper-key");
        var pass = status == expected && status == wrapperStatus && cached == expectPlaying &&
            snapshot is { IsConnected: true } && snapshot.IsPlaying == expectPlaying &&
            string.Equals(snapshot.Title, Title, StringComparison.Ordinal);
        return new(wrapper, sessions.Count, wrappers.Length, status, cached,
            pass ? null : $"expected {expected} confirmed by Windows, wrapper and Melos", tag);
    }

    private static async Task<Witness> AwaitWitness(string label, bool? playing)
    {
        var limit = Stopwatch.StartNew();
        Witness w = new(null, -1, -1, null, null, "not read");
        while (limit.Elapsed < TimeSpan.FromSeconds(12))
        {
            try { w = await ReadWitness(playing); }
            catch (Exception e) { w = new(null, -1, -1, null, null, e.GetType().Name); }
            if (w.Valid) break;
            await Task.Delay(160);
        }
        Log("witness", new { label, playing, w.NativeCount, w.CatalogCount, w.Playback, w.Cached, w.Why, w.OwnerRoute });
        Need(w.Valid, label + ": " + w.Why);
        return w;
    }

    private static async Task<JsonElement> Browser(string node, string script, string profile, string url, string action)
    {
        ProcessStartInfo cmd = new(node) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var r in new[] { script, profile, url, action }) cmd.ArgumentList.Add(r);
        using var proc = Process.Start(cmd) ?? throw new Inconclusive("could not start own loopback witness");
        try
        {
            var read = proc.StandardOutput.ReadToEndAsync(); var err = proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(27));
            Need(proc.ExitCode == 0, "own Edge fixture command failed: " + action + " exit=" + proc.ExitCode);
            var raw = await read;
            using var doc = JsonDocument.Parse(raw.Trim());
            var r = doc.RootElement.Clone();
            if (action == "state")
                Need(r.GetProperty("title").GetString() == Title && r.GetProperty("paused").GetBoolean() &&
                    r.GetProperty("ready").GetInt32() >= 2, "exact Edge media was not paused before/after the work");
            else
                Need(r.GetProperty("witnessed").GetBoolean(), "local Edge playhead did not witness " + action);
            Log("edge-" + action, r);
            return r;
        }
        finally { if (!proc.HasExited) proc.Kill(entireProcessTree: true); }
    }

    private static async Task RunPhase(string name, bool? playing, int rounds)
    {
        var start = await AwaitWitness(name + "-start", playing);
        List<Sample> r = [];
        using var probe = new InputProbe(host);
        for (int i = 0; i != rounds; ++i)
        {
            await Task.Delay(PeriodMs);
            await host.Dispatcher.InvokeAsync(() =>
            {
                // Reorder the same categories deterministically to reduce systematic warm-cache effects.
                var selector = start.Own is null || playing == true ?
                    new[] { "evaluate", "detect" } : new[] { "evaluate", "detect", "native" };
                for (int j = 0; j != selector.Length; ++j) r.Add(Measure(selector[(j+i)%selector.Length], start.Own));
                RequireTrimOff();
            }, DispatcherPriority.Background);
        }
        await probe.Finish();
        var last = await AwaitWitness(name + "-end", playing);
        Need(ReferenceEquals(start.Own, last.Own), name + " system wrapper was replaced mid-phase");
        Need(r.All(x => x.Error is null), name + " observed an exception in a measured routine");
        Need(r.Where(x => x.Kind == "evaluate").All(x => x.CachedCalls == 1 && x.Cached == (playing == true)),
            name + " observed a different aggregate callback path");
        Need(r.Where(x => x.Kind == "detect").All(x => x.Detected == (playing == true)),
            name + " observed transition in system fallback result");
        Need(r.Where(x => x.Kind == "native").All(x => x.WinRtStatus == "Paused"),
            name + " native samples were not all actual paused session reads");
        Report(name, r, probe, new { state = playing, rounds, sameWrapper = start.Own is not null, level = prune.CurrentLevel.ToString() });
    }
    private static void Report(string condition, List<Sample> times, InputProbe probe, object context)
    {
        var dp = probe.DispatcherSamples;
        var wm = probe.WindowSamples;
        // Need actual overlap in the raw clock domain before crediting a slow callback to a timed method.
        string[] SlowlyInside(Pulse[] pulse) => pulse.Where(p => p.QueueMs >= TailMs).SelectMany(
            p => times.Where(s => p.Post < s.End && p.Handle > s.Start).Select(s => s.Kind)).Distinct().ToArray();
        var d = times.GroupBy(x => x.Kind).ToDictionary(g => g.Key, g => Distribution(g.Select(x => x.DurationMs)));
        var sources = new { dp = Distribution(dp.Select(x => x.QueueMs)), wm = Distribution(wm.Select(x => x.QueueMs)),
            wakerLateness = Distribution(dp.Select(x => x.WakerLateMs)), dpOverlapping35ms = SlowlyInside(dp),
            wmOverlapping35ms = SlowlyInside(wm), probe.FailedNativePosts, probe.Posted };
        // Buffered output happens after the sample window, never on the measured hot path.
        Log("phase", new { condition, timing = d, sources,
            cachedCallback = Distribution(times.Where(x => x.CachedMs.HasValue).Select(x => x.CachedMs!.Value)), context });
        records!.WriteLine(JsonSerializer.Serialize(new { stage = "raw", condition, samples = times, dispatch = dp, nativeWindow = wm }));
    }
    private static async Task Calibrate()
    {
        using var probe = new InputProbe(host);
        await Task.Delay(300);
        var control = await host.Dispatcher.InvokeAsync(() => Measure("own-WPF-65ms-positive-control", null,
            () => Thread.Sleep(65)), DispatcherPriority.Background);
        await Task.Delay(300);
        await probe.Finish();
        Report("independent-queue-calibration", [control], probe, new { synthetic = true });
        Need(probe.DispatcherSamples.Any(x => x.QueueMs >= TailMs) &&
            probe.WindowSamples.Any(x => x.QueueMs >= TailMs) && probe.FailedNativePosts == 0,
            "positive control could not show the synthetic UI occupation on both input clocks");
    }

    private static async Task ObservePanelCycle(int run)
    {
        using var probe = new InputProbe(host);
        TaskbarFullPanelWindow? panel = null;
        List<Sample> samples = [];
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstLayout = Stopwatch.StartNew();
        panel = App.Services.GetRequiredService<TaskbarFullPanelWindow>();
        panel.Left = 55; panel.Top = 65;
        panel.Closed += (_, _) => closed.TrySetResult();
        try
        {
            panel.Show();
            await host.Dispatcher.InvokeAsync(() => panel.UpdateLayout(), DispatcherPriority.Render);
            await Task.Delay(350);
            nint panelHwnd = new WindowInteropHelper(panel).Handle;
            Need(panel.IsVisible && panel.IsLoaded && panel.ActualWidth > 120 && Owns(panelHwnd) && IsWindow(panelHwnd),
                "production expanded WPF panel did not make a real own native HWND");
            var panelShowMs = firstLayout.Elapsed.TotalMilliseconds;
            var request = await host.Dispatcher.InvokeAsync(() => Measure("real-panel-request-close", null,
                () => CloseMethod.Invoke(panel, null)), DispatcherPriority.Background);
            samples.Add(request);
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(4));
            await host.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Need(!IsWindow(panelHwnd) && !panel.IsVisible && request.Error is null, "panel close did not destroy own original HWND");
            var closeElapsedMs = Ms(request.Start, Tick());
            var read = await AwaitWitness($"cycle-{run}-after-panel-hwnd-close", false);
            var delay = (TimeSpan)typeof(MainWindow).GetField("AuxiliarySurfaceIdleTimeout", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            var fired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = delay };
            var clock = Stopwatch.StartNew();
            double timerMs = -1;
            timer.Tick += (_, _) =>
            {
                timer.Stop(); timerMs = clock.Elapsed.TotalMilliseconds;
                samples.Add(Measure("post-idle-synchronous-participants", null, prune.PruneAfterPanelIdle));
                fired.TrySetResult();
            };
            timer.Start();
            try { await fired.Task.WaitAsync(delay + TimeSpan.FromSeconds(6)); }
            finally { timer.Stop(); }
            await Task.Delay(300);
            await probe.Finish();
            RequireTrimOff();
            Need(samples.All(x => x.Error is null), "real close path threw an error");
            var again = await AwaitWitness($"cycle-{run}-after-panel-prune", false);
            Need(ReferenceEquals(read.Own, again.Own), "paused Edge was replaced between close and prune");
            Report($"actual-panel-close-and-idle-{run}", samples, probe,
                new { panelShowAndSettleMs = panelShowMs, nativeWindowDestroyed = true, closeElapsedMs, productTimerMs = delay.TotalMilliseconds,
                    measuredTimerMs = timerMs, shellAuxiliariesStarted = false, backgroundTrim = false,
                    participantCount = prune.ParticipantNames.Count });
        }
        finally { if (panel.IsVisible) panel.Close(); }
    }

    private static async Task Run(string edge, string node, string script, string owned)
    {
        host = new Window { Title = "Melos QA: sole owned pulse host", Content = new Button { Content = "QA only" },
            Width = 470, Height = 180, Left = 25, Top = 25, ShowInTaskbar = false };
        host.Show();
        var h = new WindowInteropHelper(host).Handle;
        Need(IsWindow(h) && Owns(h) && Thread.CurrentThread.GetApartmentState() == ApartmentState.STA, "no real owned WPF STA window");
        SettingsManager.SetLyricsEnabled(false);
        prune = App.Services.GetRequiredService<MemoryPruneCoordinator>();
        media = App.Services.GetRequiredService<MediaSessionService>();
        catalog = App.Services.GetRequiredService<MediaSessionCatalog>();
        detect = DetectMethod.CreateDelegate<Func<bool>>(prune);
        // This is an admission sentinel in this throwaway process, not a production behavior/memory patch.
        BusyField.SetValue(prune, true);
        Need(!prune.RequestTrim(MemoryTrimTrigger.ManualRequest), "QA process could not gate background trim");
        prune.SetPlaybackActivityProvider(ReadAggregate);
        prune.Start();
        RequireTrimOff();
        manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask()
            .WaitAsync(TimeSpan.FromSeconds(10));
        Log("scope", new { clocksFrequency = Stopwatch.Frequency, os = Environment.OSVersion.VersionString,
            ownWindow = h != 0, wpfThread = Environment.CurrentManagedThreadId, assembly = typeof(MemoryPruneCoordinator).Assembly.GetName().Version?.ToString(),
            arch = RuntimeInformation.ProcessArchitecture.ToString(), sourceCadenceMs = MemoryPrunePolicy.EvaluationInterval.TotalMilliseconds,
            actualParticipantCount = prune.ParticipantNames.Count, smtcManager = manager is not null,
            trimUiWorkOnly = true, syntheticMediaFile = true });
        await Calibrate();
        await RunPhase("no-player-before-edge", null, Rounds);

        var profile = Path.Combine(owned, "own-edge-profile");
        var html = Path.Combine(owned, "media", "fixture.html");
        var uri = new Uri(html).AbsoluteUri;
        var start = new ProcessStartInfo(edge) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(edge)! };
        foreach (var arg in new[] { "--no-first-run", "--no-default-browser-check", "--disable-background-networking",
            "--disable-sync", "--disable-component-update", "--disable-background-mode",
            "--proxy-server=http://127.0.0.1:9", "--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE localhost",
            "--remote-debugging-address=127.0.0.1", "--remote-debugging-port=0", "--user-data-dir=" + profile, uri })
            start.ArgumentList.Add(arg);
        using (var ownEdge = Process.Start(start) ?? throw new Inconclusive("could not launch signed fresh Edge"))
        {
            try
            {
                await Browser(node, script, profile, uri, "play");
                await RunPhase("playing-positive-source", true, 12);
                await Browser(node, script, profile, uri, "pause");
                await RunPhase("actually-paused-before-panel", false, Rounds);
                for (var i = 1; i <= 2; ++i)
                {
                    await ObservePanelCycle(i);
                    await RunPhase($"actually-paused-after-panel-{i}", false, Rounds);
                }
                await Browser(node, script, profile, uri, "state");
            }
            finally
            {
                // Only the process started with this unique owned profile and its descendants.
                if (!ownEdge.HasExited)
                {
                    ownEdge.CloseMainWindow();
                    try { await ownEdge.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
                    catch (TimeoutException) { ownEdge.Kill(entireProcessTree: true); await ownEdge.WaitForExitAsync(); }
                }
            }
        }

        await RunPhase("no-player-after-edge", null, Rounds);
        RequireTrimOff();
        Log("result", new { conditionCoverage = "complete", noProductionChanges = true, tailMs = TailMs,
            instance = "actual WPF/Windows SMTC of isolated own Edge session",
            noWpfOrWindowInputBlockedOutsideProbe = true, reclaimsAdmitted = 0 });
    }

    [STAThread]
    private static int Main(string[] a)
    {
        if ((a.Length != 5 && (a.Length != 6 || a[5] is not ("cold" or "template-warm"))) || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AFMEDIABAR_DATA_DIR")))
            return 2;
        using var output = new StreamWriter(a[4], append: false) { AutoFlush = true };
        records = output;
        var panelMode = a.Length == 6 ? a[5] : null;
        if (panelMode is not null) MarkBoot("managed-entry");
        var app = new App();
        if (panelMode is not null) MarkBoot("app-constructor-return");
        app.InitializeComponent();
        if (panelMode is not null) MarkBoot("app-xaml-resources-ready");
        app.Startup -= typeof(App).GetMethod("OnStartup", Hidden)!.CreateDelegate<StartupEventHandler>(app);
        app.Exit -= typeof(App).GetMethod("OnExit", Hidden)!.CreateDelegate<ExitEventHandler>(app);
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Dispatcher.BeginInvoke(new Action(async () =>
        {
            var code = 0;
            try
            {
                if (panelMode is null) await Run(a[0], a[1], a[2], a[3]);
                else await RunPanel(a[0], a[1], a[2], a[3], panelMode);
            }
            catch (Inconclusive e) { Log("result", new { conditionCoverage = "partial/inconclusive", reason = e.Message }); code = 3; }
            catch (Exception e) { Log("error", new { type = e.GetType().FullName, e.HResult, e.Message }); code = 4; }
            finally
            {
                prune?.Dispose();
                host?.Close();
                app.Shutdown(code);
            }
        }), DispatcherPriority.Normal);
        return app.Run();
    }

    private sealed class InputProbe : IDisposable
    {
        private const int PulseMessage = 0x8000 + 0x515;
        public int Posted => Volatile.Read(ref posted);
        private int posted;
        private readonly Thread worker;
        private readonly ManualResetEvent stop = new(false);
        private readonly HwndSource source;
        private readonly nint hwnd;
        private readonly Dispatcher dispatcher;
        private readonly ConcurrentDictionary<nint, (long At, double Late)> awaitingNative = new();
        private readonly ConcurrentQueue<Pulse> dp = new(), wp = new();
        public Pulse[] DispatcherSamples => dp.ToArray();
        public Pulse[] WindowSamples => wp.ToArray();
        private int failed;
        public int FailedNativePosts => Volatile.Read(ref failed);
        public InputProbe(Window owner)
        {
            dispatcher = owner.Dispatcher;
            dispatcher.VerifyAccess();
            hwnd = new WindowInteropHelper(owner).Handle;
            if (!Owns(hwnd)) throw new InvalidOperationException("foreign HWND rejected.");
            source = HwndSource.FromHwnd(hwnd) ?? throw new InvalidOperationException("own HWND source missing");
            source.AddHook(Receive);
            worker = new Thread(Send) { IsBackground = true, Name = "Own WPF queue witness" };
            worker.Start();
        }
        private void Send()
        {
            long stride = Math.Max(1, Stopwatch.Frequency * 16 / 1000);
            long due = Tick() + stride;
            while (!stop.WaitOne(TimeSpan.Zero))
            {
                long now = Tick();
                if (now < due)
                {
                    if (stop.WaitOne((int)Math.Max(1, Math.Ceiling(Ms(now, due))))) return;
                    continue;
                }
                var post = Tick();
                var late = Ms(due, post);
                nint id = Interlocked.Increment(ref posted);
                _ = dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => dp.Enqueue(new Pulse(post, Tick(), late))));
                awaitingNative[id] = (Tick(), late);
                if (!PostMessageW(hwnd, PulseMessage, id, 0))
                {
                    awaitingNative.TryRemove(id, out _);
                    Interlocked.Increment(ref failed);
                }
                due += Math.Max(1, (post - due) / stride + 1) * stride;
            }
        }
        private nint Receive(nint window, int m, nint id, nint _, ref bool handled)
        {
            if (window != hwnd || m != PulseMessage) return 0;
            if (awaitingNative.TryRemove(id, out var ticket)) wp.Enqueue(new Pulse(ticket.At, Tick(), ticket.Late));
            handled = true;
            return 0;
        }
        public async Task Finish()
        {
            stop.Set();
            if (!worker.Join(TimeSpan.FromSeconds(1))) throw new TimeoutException("pulse thread did not stop");
            await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
        public void Dispose()
        {
            stop.Set(); worker.Join(TimeSpan.FromSeconds(1));
            source.RemoveHook(Receive);
            stop.Dispose();
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint hWnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint hWnd);
}
