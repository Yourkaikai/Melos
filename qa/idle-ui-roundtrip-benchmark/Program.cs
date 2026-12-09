using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Services;
using Windows.Media.Control;
using static WindowsMediaController.MediaManager;

internal static class Probe
{
    private const int Rounds = 12;
    private const int RoundPeriodMs = 240;
    private const int PulsePeriodMs = 16;
    private const string Baseline = "1c2a1b4689dc63c4f9fde5924b20c535921fc425";
    private enum Work { Empty, Fast, Slow, Exception, PanelSlow, PanelException }
    private sealed record Spec(int Milliseconds, bool Playing = false, bool Fault = false);
    private sealed record Stage(int Round, int Index, int PlannedMs, double ObservedMs, bool RanOnUi, bool Fault);
    private sealed record Pulse(double QueueMs, double ScheduledMs);
    private sealed record Resources(double CpuMs, int Threads, int Handles, long PrivateBytes);
    private sealed record Distribution(double P50, double P95, double Max);
    private sealed record Step(double UiMs, double WholeMs, int Warnings, bool OnUi);
    private sealed class SyntheticException() : Exception("fixture-only read failure") { }
    private sealed class IdleOwner(int index, Action run) : IMemoryPrunable, IPanelIdleMemoryPrunable
    {
        public string PruneParticipantName => "synthetic-owner-" + index;
        public void Prune(MemoryPruneLevel level) { }
        public void PruneAfterPanelIdle() => run();
    }

    private static double Ms(long from, long to) => (to - from) * 1000.0 / Stopwatch.Frequency;
    private static long Ticks(int ms) => Stopwatch.Frequency * (long)ms / 1000;
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }
    private static Resources Take(Process own)
    {
        own.Refresh();
        return new(own.TotalProcessorTime.TotalMilliseconds, own.Threads.Count, own.HandleCount, own.PrivateMemorySize64);
    }
    private static Distribution Stats(IEnumerable<double> samples)
    {
        var a = samples.OrderBy(v => v).ToArray();
        Check(a.Length > 0, "missing observations");
        double At(double p) => Math.Round(a[(int)Math.Ceiling(p * a.Length) - 1], 3);
        return new(At(.50), At(.95), At(1));
    }
    private static Spec[] Plan(Work work, int r) => work switch
    {
        Work.Empty => [],
        Work.Fast => [new(1), new(3)],
        Work.Slow => [new(55), new(70 + (r % 3) * 20)],
        Work.Exception => [new(45, Fault: true), new(35, Playing: true)],
        Work.PanelSlow => [new(52), new(82 + (r % 3) * 12)],
        _ => [new(45, Fault: true), new(28)]
    };
    private static bool IsPanel(Work work) => work is Work.PanelSlow or Work.PanelException;

    private sealed class Heartbeats : IDisposable
    {
        private readonly Dispatcher _dispatcher;
        private readonly ManualResetEventSlim _stop = new(false);
        private readonly Thread _thread;
        private int _disposed;
        public ConcurrentQueue<Pulse> Values { get; } = new();

        public Heartbeats(Dispatcher dispatcher)
        {
            _dispatcher = dispatcher;
            _thread = new Thread(Send) { IsBackground = true, Name = "fixture-heartbeat" };
            _thread.Start();
        }
        private void Send()
        {
            long next = Stopwatch.GetTimestamp() + Ticks(PulsePeriodMs);
            while (!_stop.IsSet)
            {
                long current = Stopwatch.GetTimestamp();
                if (current < next)
                {
                    _stop.Wait(Math.Max(1, (int)Math.Ceiling(Ms(current, next))));
                    continue;
                }
                long due = next;
                next += Ticks(PulsePeriodMs);
                long posted = Stopwatch.GetTimestamp();
                _dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                {
                    long entered = Stopwatch.GetTimestamp();
                    Values.Enqueue(new Pulse(Ms(posted, entered), Ms(due, entered)));
                }));
            }
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
            _stop.Set();
            Check(_thread.Join(3000), "heartbeat sender did not stop");
            _stop.Dispose();
        }
    }

    private static MemoryPruneCoordinator Make(MediaSessionCatalog catalog, AppLogService log,
        PowerStateMonitor? power = null, IReadOnlyList<IMemoryPrunable>? owners = null) =>
        new(power ?? new PowerStateMonitor(), catalog, new ProcessMemoryTrimmer(), owners ?? [], log);

    // Before timings, prove the real production timer reaches the same synthetic catalog on the WPF STA.
    // Only the fixture's private last-media timestamp is aged; interval and callback are unmodified production code.
    private static async Task<object> VerifyIdleTimer(Dispatcher d)
    {
        var hit = new TaskCompletionSource<(long At, bool OnUi)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var setup = await d.InvokeAsync(() =>
        {
            var log = new AppLogService();
            var power = new PowerStateMonitor { UserIdle = TimeSpan.FromMinutes(12) };
            var catalog = new MediaSessionCatalog();
            var c = Make(catalog, log, power);
            try
            {
                bool armed = false;
                catalog.Reading = () =>
                {
                    if (armed) hit.TrySetResult((Stopwatch.GetTimestamp(), d.CheckAccess()));
                };
                c.SetPlaybackActivityProvider(() => false);
                c.Start();
                Check(c.CurrentLevel == MemoryPruneLevel.None, "first evaluation should be normal");
                var timerField = typeof(MemoryPruneCoordinator).GetField("_timer", BindingFlags.Instance | BindingFlags.NonPublic);
                var timer = timerField?.GetValue(c) as DispatcherTimer ?? throw new InvalidOperationException("missing actual timer");
                Check(timer.Interval == TimeSpan.FromSeconds(30), "production L0 interval");
                var ageField = typeof(MemoryPruneCoordinator).GetField("_mediaActiveAtUtc",
                    BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new InvalidOperationException("missing fixture age seam");
                ageField.SetValue(c, DateTime.UtcNow.AddMinutes(-12));
                power.Signal();
                Check(c.CurrentLevel == MemoryPruneLevel.Idle && timer.Interval == TimeSpan.FromSeconds(2),
                    "production L1 interval/transition");
                long armedAt = Stopwatch.GetTimestamp();
                armed = true;
                return (Coordinator: c, ArmedAt: armedAt);
            }
            catch { c.Dispose(); throw; }
        });
        try
        {
            var observed = await hit.Task.WaitAsync(TimeSpan.FromSeconds(8));
            var delta = Ms(setup.ArmedAt, observed.At);
            Check(observed.OnUi && delta >= 1300 && delta < 7000, "expected the unmodified Idle timer on the dispatcher");
            var output = new { source = "unmodified WPF Background DispatcherTimer", l0Ms = 30000,
                l1Ms = 2000, observedCallbackMs = Math.Round(delta, 3), ranOnUiSta = observed.OnUi };
            Console.WriteLine("TIMER_WITNESS " + JsonSerializer.Serialize(output));
            return output;
        }
        finally { await d.InvokeAsync(setup.Coordinator.Dispose); }
    }

    private static async Task VerifyReadbackRules(Dispatcher d)
    {
        await d.InvokeAsync(() =>
        {
            var log = new AppLogService();
            var catalog = new MediaSessionCatalog { Available = false };
            using var c = Make(catalog, log);
            c.SetPlaybackActivityProvider(() => false);
            Check(c.IsPlaybackActive(), "unavailable directory must assume activity");
            catalog.Available = true;
            catalog.Reading = () => throw new InvalidOperationException("known-active standalone must short circuit");
            c.SetPlaybackActivityProvider(() => true);
            Check(c.IsPlaybackActive(), "known-active standalone should short-circuit SMTC");
            catalog.Reading = null;
            c.SetPlaybackActivityProvider(() => throw new SyntheticException());
            catalog.Sessions = [
                new("missing control is skipped", null),
                new("fixture", new Control(() => new(GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)))];
            Check(c.IsPlaybackActive() && log.WarningCount == 1, "failed standalone callback must fall back to SMTC");
            Console.WriteLine("READBACK_RULES unavailable=active standalone=true-short-circuits standalone-error=fallback null-control=skipped");
        });
    }

    private static async Task<object> Phase(Dispatcher d, Work work, bool worker, int repeat)
    {
        var stages = new ConcurrentQueue<Stage>();
        var observed = new List<Step>();
        var resources = new List<Resources>();
        using var own = Process.GetCurrentProcess();
        using var hearts = new Heartbeats(d);
        await Task.Delay(125);
        var before = Take(own);
        resources.Add(before);
        long measureStart = Stopwatch.GetTimestamp();
        long t0 = measureStart + Ticks(100);

        for (var i = 0; i < Rounds; i++)
        {
            int round = i;
            long due = t0 + Ticks(i * RoundPeriodMs);
            long now = Stopwatch.GetTimestamp();
            if (now < due) await Task.Delay((int)Math.Ceiling(Ms(now, due)));
            var plan = Plan(work, round);
            long start = Stopwatch.GetTimestamp();

            Spec Measure(Spec spec, int provider)
            {
                long entered = Stopwatch.GetTimestamp();
                if (spec.Milliseconds != 0) Thread.Sleep(spec.Milliseconds);
                stages.Enqueue(new Stage(round, provider, spec.Milliseconds, Ms(entered, Stopwatch.GetTimestamp()),
                    d.CheckAccess(), spec.Fault));
                return spec;
            }
            // Same simulated work and errors in both arms. A ready slot represents a worker-safe immutable
            // outcome. No real WinRT object is passed to another apartment or claimed safe to move.
            Spec[]? ready = worker && plan.Length != 0
                ? await Task.Run(() => plan.Select((spec, p) => Measure(spec, p)).ToArray()) : null;
            var step = await d.InvokeAsync(() =>
            {
                var catalog = new MediaSessionCatalog();
                var log = new AppLogService();
                Spec Fetch(int p)
                {
                    var v = ready is null ? Measure(plan[p], p) : ready[p];
                    if (v.Fault) throw new SyntheticException();
                    return v;
                }
                IReadOnlyList<IMemoryPrunable> owners = [];
                if (IsPanel(work))
                    owners = Enumerable.Range(0, plan.Length).Select(p => (IMemoryPrunable)new IdleOwner(p, () => { Fetch(p); })).ToArray();
                else
                    catalog.Sessions = plan.Select((_, p) => new MediaSession("synthetic-" + p,
                        new Control(() => new(Fetch(p).Playing ? GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                            : GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)))).ToArray();

                using var c = Make(catalog, log, owners: owners);
                c.SetPlaybackActivityProvider(() => false);
                long uiStart = Stopwatch.GetTimestamp();
                if (IsPanel(work)) c.PruneAfterPanelIdle();
                else c.Evaluate();
                long uiEnd = Stopwatch.GetTimestamp();
                return new Step(Ms(uiStart, uiEnd), Ms(start, uiEnd), log.WarningCount,
                    d.CheckAccess() && Thread.CurrentThread.GetApartmentState() == ApartmentState.STA);
            }, DispatcherPriority.Background);
            observed.Add(step);
            if (i % 3 == 2) resources.Add(Take(own));
        }

        // Fixed end of the observation window; let already-posted independent input samples complete.
        var tickEnd = t0 + Ticks(Rounds * RoundPeriodMs + 80);
        var n = Stopwatch.GetTimestamp();
        if (n < tickEnd) await Task.Delay((int)Math.Ceiling(Ms(n, tickEnd)));
        hearts.Dispose();
        await d.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        long measureEnd = Stopwatch.GetTimestamp();
        var after = Take(own);
        resources.Add(after);
        var pulses = hearts.Values.ToArray();
        var staged = stages.ToArray();
        int expectedStages = Enumerable.Range(0, Rounds).Sum(r => Plan(work, r).Length);
        int expectedWarnings = work is Work.Exception or Work.PanelException ? Rounds : 0;
        Check(observed.Count == Rounds && observed.All(x => x.OnUi), "coordinator must actually run on the owned STA");
        Check(pulses.Length >= 90, "observability incomplete");
        Check(staged.Length == expectedStages && staged.All(s => s.RanOnUi != worker), "wrong stage count/thread route");
        Check(observed.Sum(x => x.Warnings) == expectedWarnings && staged.Count(s => s.Fault) == expectedWarnings,
            "exception case did not exercise the actual coordinator catch/fallback");
        if (!worker && (work is Work.Slow or Work.PanelSlow))
            Check(observed.Min(x => x.UiMs) >= 82 && pulses.Max(x => x.QueueMs) >= 45,
                "bounded slow positive control did not delay the real dispatcher");
        double wallMs = Ms(measureStart, measureEnd);
        var summary = new
        {
            scenario = work.ToString(), variant = worker ? "ready-worker-result" : "direct-ui", repeat,
            evaluations = observed.Count, pulseSamples = pulses.Length, stageCount = staged.Length,
            warnings = expectedWarnings, wallMs = Math.Round(wallMs, 1),
            cpuMs = Math.Round(after.CpuMs - before.CpuMs, 3),
            cpuPercentOfOneCore = Math.Round(100.0 * (after.CpuMs - before.CpuMs) / wallMs, 3),
            uiEvalMs = Stats(observed.Select(x => x.UiMs)), wholeRoundtripMs = Stats(observed.Select(x => x.WholeMs)),
            inputQueueMs = Stats(pulses.Select(x => x.QueueMs)), plannedInputToRunMs = Stats(pulses.Select(x => x.ScheduledMs)),
            threadsBefore = before.Threads, threadsSampledPeak = resources.Max(x => x.Threads), threadsAfter = after.Threads,
            handlesBefore = before.Handles, handlesSampledPeak = resources.Max(x => x.Handles), handlesAfter = after.Handles,
            privateBytesBefore = before.PrivateBytes, privateBytesSampledPeak = resources.Max(x => x.PrivateBytes), privateBytesAfter = after.PrivateBytes
        };
        Console.WriteLine("IDLE_UI_SAMPLE " + JsonSerializer.Serialize(summary));
        return new { summary, stages = staged, evaluations = observed, pulses, resources };
    }

    private static async Task<int> Run(Dispatcher dispatcher, string output)
    {
        var result = new List<object>();
        object? witness = null;
        try
        {
            await VerifyReadbackRules(dispatcher);
            witness = await VerifyIdleTimer(dispatcher);
            var workloads = Enum.GetValues<Work>();
            for (int repeat = 1; repeat <= 2; repeat++)
            {
                foreach (var work in repeat == 1 ? workloads : workloads.Reverse().ToArray())
                {
                    bool firstWorker = repeat == 2;
                    result.Add(await Phase(dispatcher, work, firstWorker, repeat));
                    result.Add(await Phase(dispatcher, work, !firstWorker, repeat));
                }
            }
            Console.WriteLine("PASS OWNED_STA_BALANCED_WORK phases=" + result.Count + " real_player_or_system_signal_access=0");
            return 0;
        }
        finally
        {
            var info = new
            {
                baseline = Baseline,
                environment = RuntimeInformation.OSDescription,
                arch = RuntimeInformation.ProcessArchitecture.ToString(),
                dotnet = RuntimeInformation.FrameworkDescription,
                logicalCpus = Environment.ProcessorCount,
                pulsePeriodMs = PulsePeriodMs, acceleratedRoundPeriodMs = RoundPeriodMs,
                witness, result
            };
            File.WriteAllText(output, JsonSerializer.Serialize(info, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 1 || !OperatingSystem.IsWindows() ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
        {
            Console.Error.WriteLine("Only this disposable GitHub-hosted Windows harness may run.");
            return 64;
        }
        string root = Environment.GetEnvironmentVariable("RUNNER_TEMP") ?? throw new InvalidOperationException("missing temp root");
        string output = Path.GetFullPath(args[0]);
        string relative = Path.GetRelativePath(root, output);
        if (Path.IsPathRooted(relative) || relative.Split(Path.DirectorySeparatorChar).Contains("..") ||
            Path.GetFileName(output) != "evidence.json")
        {
            Console.Error.WriteLine("Evidence output must be the harness file inside runner temp.");
            return 64;
        }
        var dispatcher = Dispatcher.CurrentDispatcher;
        var task = Task.Run(() => Run(dispatcher, output));
        _ = task.ContinueWith(_ => dispatcher.BeginInvokeShutdown(DispatcherPriority.Background),
            CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        Dispatcher.Run();
        try { return task.GetAwaiter().GetResult(); }
        catch (Exception e) { Console.Error.WriteLine(e); return 2; }
    }
}
