using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AFMediaBar.Classes.Services;

/// <summary>原位菜单投影的驻留进程及应答时限。 / Owns a parked menu frame helper and its response deadlines.</summary>
internal sealed class MenuFrameProcess : IDisposable
{
    private const int ExitGraceMs = 32;
    private readonly MenuFrame _reservation;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _gate = new();
    private readonly Watch _watch = new();
    private MenuFrame _presentation;
    private (MenuFrame Frame, byte[] Pixels)? _pending;
    private bool _writing;
    private int _workerId;

    internal bool OwnsSurface(nint window) =>
        window != 0 && Interop.NativeMethods.GetWindowThreadProcessId(window, out int pid) != 0 &&
        pid > 0 && pid == Volatile.Read(ref _workerId) && IsShowing;
    private Status? _stop;
    private MenuFrameFailure? _failure;

    private MenuFrameProcess(MenuFrame reservation) => _reservation = reservation;

    internal static MenuFrameProcess Reserve(MenuFrame reservation, Action<string> report, Action withdrawn)
    {
        var session = new MenuFrameProcess(reservation);
        session.Completion = Background(() => session.Run(report, withdrawn));
        return session;
    }

    internal Task Completion { get; private set; } = Task.CompletedTask;

    internal bool IsReady
    {
        get { lock (_gate) return _stop == null && _watch.IsReady; }
    }

    internal bool IsShowing
    {
        get { lock (_gate) return _stop == null && _watch.IsShowing; }
    }

    internal bool CanRefresh
    {
        get { lock (_gate) return _stop == null && _watch.CanRefresh; }
    }

    internal bool TryPresent(MenuFrame frame, byte[] pixels)
    {
        if (frame.IsRefresh || !frame.SameDock(_reservation) || pixels == null || pixels.Length != frame.ByteCount)
            return false;
        lock (_gate)
        {
            if (_stop != null || !_watch.TryPresent(_clock.ElapsedMilliseconds, frame.AwaitMenu)) return false;
            _presentation = frame;
            _pending = (frame, pixels);
            Monitor.PulseAll(_gate);
            return true;
        }
    }

    internal bool TryRefresh(MenuFrame frame, byte[] pixels)
    {
        if (frame.IsRefresh || pixels == null || pixels.Length != frame.ByteCount) return false;
        lock (_gate)
        {
            if (_stop != null || !frame.SamePlacement(_presentation) ||
                !_watch.TryRefresh(_clock.ElapsedMilliseconds)) return false;
            _pending = (frame with { IsRefresh = true, AwaitMenu = false }, pixels);
            Monitor.PulseAll(_gate);
            return true;
        }
    }

    // The gate only protects state. Never start a process, write, join, invoke a
    // callback or close a pipe while holding it or on the WPF dispatcher.
    public void Dispose() => Stop(Status.Cancelled);

    private void Stop(Status reason, int code = 0)
    {
        lock (_gate)
        {
            if (_stop != null) return;
            _stop = reason;
            if (reason == Status.Failed && code is > 5 and <= 13 && Enum.IsDefined((MenuFrameFailure)code))
                _failure = (MenuFrameFailure)code;
            _pending = null;
            Monitor.PulseAll(_gate);
        }
    }

    private static Task Background(Action work) => Task.Factory.StartNew(work, CancellationToken.None,
        TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);

    // An unnamed, non-inheritable job closes even if the parent crashes while the
    // helper is stuck in a native call and can no longer poll its input pipe.
    private const int ExtendedLimitInformation = 9;
    private const uint ActiveProcessLimit = 0x0008;
    private const uint KillOnJobClose = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ProcessLimit;
        public nuint Affinity;
        public uint Priority, Scheduling;
        public ulong Reads, Writes, Others, ReadBytes, WrittenBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW")]
    private static extern SafeFileHandle CreateJobObject(nint attributes, nint name);

    [DllImport("kernel32.dll")]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, in JobLimits limits, uint size);

    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    internal static SafeFileHandle CreateWorkerJob()
    {
        var job = CreateJobObject(0, 0);
        try
        {
            var limits = new JobLimits { Flags = KillOnJobClose | ActiveProcessLimit, ProcessLimit = 1 };
            if (job.IsInvalid || !SetInformationJobObject(job, ExtendedLimitInformation, in limits,
                    (uint)Marshal.SizeOf<JobLimits>()))
                throw new InvalidOperationException();
            return job;
        }
        catch
        {
            job.Dispose();
            throw;
        }
    }

    internal static ProcessStartInfo? LaunchInfo(string? current, string directory)
    {
        if (current is null || !Path.IsPathFullyQualified(current) ||
            !string.Equals(current, Path.Combine(directory, "AFMediaBar.exe"), StringComparison.OrdinalIgnoreCase))
            return null;

        return new ProcessStartInfo(current)
        {
            WorkingDirectory = directory,
            ArgumentList = { "--menu-frame" },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            // Process wraps the redirected pipe in an auto-flushing StreamWriter
            // before BaseStream is available. Even an empty flush must not add a BOM.
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        };
    }

    internal enum Status
    {
        Starting, Ready, Reserved, Parked, Busy, Prepared, Shown, Heartbeat, Hidden,
        Refreshed, Drained, Failed, Timeout, Exited, Cancelled
    }

    // BUG-1461/1462. A window message and a draw both begin with Busy. Keep the
    // frame's deadline separate so an unrelated Busy -> Parked cannot consume it.
    internal sealed class Watch
    {
        internal const int StartupMs = 2000;
        internal const int HeartbeatMs = 96;
        // Even if the OS hasn't yet scheduled the child to report Busy, a
        // submitted frame must arm a deadline independently of the message pump.
        internal const int ResponseMs = 120;
        private long _operation = StartupMs;
        private long _response = long.MaxValue;
        private long _refresh = long.MaxValue;
        private Status _phase;
        private bool _awaitMenu;

        internal bool IsReady => (_phase is Status.Parked or Status.Busy) &&
            _response == long.MaxValue && _refresh == long.MaxValue;
        internal bool IsShowing => _phase == Status.Shown;
        internal bool CanRefresh => IsShowing && _refresh == long.MaxValue;

        internal int NextWait(long now)
        {
            long deadline = Math.Min(_operation, Math.Min(_response, _refresh));
            return deadline == long.MaxValue ? Timeout.Infinite : (int)Math.Max(0, deadline - now);
        }

        internal bool TryPresent(long now, bool awaitMenu = false)
        {
            if (!IsReady || NextWait(now) == 0) return false;
            _awaitMenu = awaitMenu;
            _response = now + ResponseMs;
            return true;
        }

        internal bool TryRefresh(long now)
        {
            if (!CanRefresh || NextWait(now) == 0) return false;
            _refresh = now + ResponseMs;
            return true;
        }

        internal Status Receive(int code, long now)
        {
            if (NextWait(now) == 0) return Status.Timeout;
            switch (code)
            {
                case 1 when _phase == Status.Starting:
                    _operation = now + HeartbeatMs;
                    return _phase = Status.Ready;
                case 15 when _phase is Status.Ready or Status.Busy:
                    bool first = _phase == Status.Ready;
                    _operation = long.MaxValue;
                    _phase = Status.Parked;
                    return first ? Status.Reserved : Status.Parked;
                case 16 when _phase == Status.Parked:
                    _operation = now + HeartbeatMs;
                    return _phase = Status.Busy;
                case 17 when _phase == Status.Busy && _awaitMenu && _response != long.MaxValue:
                    // BUG-1464. Only a completed hidden draw can extend the initial
                    // response deadline. Pulses prove liveness, never a menu opening.
                    _response = now + MenuFrame.PreparationMs + HeartbeatMs;
                    _operation = now + HeartbeatMs;
                    return _phase = Status.Prepared;
                case 2 when (_phase is Status.Busy or Status.Prepared) && _response != long.MaxValue:
                    _response = long.MaxValue;
                    _operation = now + HeartbeatMs;
                    return _phase = Status.Shown;
                case 3 when _phase is Status.Prepared or Status.Shown:
                    _operation = now + HeartbeatMs;
                    return Status.Heartbeat;
                case 18 when _refresh != long.MaxValue && (_phase is Status.Shown or Status.Busy):
                    // BUG-1465. A refresh receipt is not a heartbeat. If Hidden won
                    // the race, the idle worker has now discarded the old pixels.
                    _refresh = long.MaxValue;
                    return IsShowing ? Status.Refreshed : Status.Drained;
                case 4 when _phase is Status.Prepared or Status.Shown || (_phase == Status.Busy && _response != long.MaxValue):
                    _awaitMenu = false;
                    // Keep a submitted refresh and its deadline until its own receipt.
                    _operation = _response = long.MaxValue;
                    _phase = Status.Parked;
                    return Status.Hidden;
                case -1: return Status.Exited;
                default: return Status.Failed;
            }
        }
    }

    private void Run(Action<string> report, Action withdrawn)
    {
        try
        {
            lock (_gate) if (_stop != null) return;
            var info = LaunchInfo(Environment.ProcessPath, AppContext.BaseDirectory);
            if (info == null) return;
            using var lifetime = CreateWorkerJob();
            lock (_gate) if (_stop != null) return;
            using var child = Process.Start(info);
            if (child == null) return;
            try
            {
                // Respect the host job. Do not send even the reservation if nesting fails.
                if (!AssignProcessToJobObject(lifetime, child.SafeHandle)) return;
                lock (_gate)
                {
                    if (_stop != null) return;
                    if (_watch.NextWait(_clock.ElapsedMilliseconds) == 0) { Stop(Status.Timeout); return; }
                }
                Volatile.Write(ref _workerId, child.Id);
                var input = child.StandardInput.BaseStream;
                var output = child.StandardOutput.BaseStream;
                // Either pipe can block. The watchdog must already own its own thread
                // when the worker is first permitted to touch the native taskbar.
                _ = Background(() => ReadStatus(output, report, withdrawn));
                _ = Background(() => WriteFrames(input));
                lock (_gate)
                {
                    while (_stop == null)
                    {
                        int wait = _watch.NextWait(_clock.ElapsedMilliseconds);
                        if (wait == 0) { Stop(Status.Timeout); break; }
                        Monitor.Wait(_gate, wait);
                    }
                }
            }
            finally
            {
                Stop(Status.Failed);
                StopChild(child, lifetime);
            }
        }
        catch (Exception) { /* Startup failures must not reach the main window. */ }
        finally
        {
            Stop(Status.Failed);
            if (_failure is { } detail) Notify(report, detail.ToString());
            if (_stop is { } status && status != Status.Cancelled) Notify(report, status.ToString());
        }
    }

    private void WriteFrames(Stream input)
    {
        try
        {
            lock (_gate)
            {
                if (_stop != null) return;
                _writing = true;
            }
            _reservation.WriteReservation(input);
            input.Flush();
            while (WriteNext(input)) { }
        }
        catch (Exception) { Stop(Status.Failed); }
    }

    // Keep the pixel array local to one write. A parked worker must not retain
    // the last image or ask its owner to capture a frame until another request.
    private bool WriteNext(Stream input)
    {
        (MenuFrame Frame, byte[] Pixels) next;
        lock (_gate)
        {
            _writing = false;
            while (_stop == null && _pending == null) Monitor.Wait(_gate);
            if (_stop != null) return false;
            next = _pending!.Value;
            _pending = null;
            _writing = true;
        }
        next.Frame.Write(input, next.Pixels);
        input.Flush();
        return true;
    }

    private void ReadStatus(Stream output, Action<string> report, Action withdrawn)
    {
        try
        {
            while (true)
            {
                // EOF also wakes a fully parked worker's owner on an unexpected exit.
                int code = output.ReadByte();
                Status status;
                lock (_gate)
                {
                    if (_stop != null) return;
                    status = _watch.Receive(code, _clock.ElapsedMilliseconds);
                    if (status is Status.Failed or Status.Exited or Status.Timeout)
                    {
                        Stop(status, code);
                        return;
                    }
                    if (status is not (Status.Heartbeat or Status.Refreshed)) Monitor.PulseAll(_gate);
                }
                if (status is Status.Ready or Status.Reserved or Status.Prepared or Status.Shown or Status.Hidden)
                    Notify(report, status.ToString());
                if (status is Status.Hidden or Status.Drained)
                {
                    // Hidden withdraws immediately. If a refresh was still in flight,
                    // recheck the menu once more when the next draw can be accepted.
                    try { withdrawn(); }
                    catch (Exception) { /* The dispatcher may already be shutting down. */ }
                }
            }
        }
        catch (Exception) { Stop(Status.Failed); }
    }

    private static void Notify(Action<string> report, string status)
    {
        try { report(status); }
        catch (Exception) { /* Diagnostics cannot own the worker lifetime. */ }
    }

    private void StopChild(Process child, SafeFileHandle lifetime)
    {
        // Once stopped, no new writer can enter. Never flush a blocked write.
        // Only this exact process may be terminated, never another Melos instance.
        bool grace;
        lock (_gate) grace = !_writing && _stop != Status.Timeout;
        if (grace)
        {
            try { child.StandardInput.Dispose(); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { grace = false; }
        }
        try
        {
            if (!grace || !child.WaitForExit(ExitGraceMs))
            {
                if (!child.HasExited) child.Kill();
                child.WaitForExit(250);
            }
        }
        finally
        {
            lifetime.Dispose();
            try { child.StandardInput.Dispose(); }
            finally { child.StandardOutput.Dispose(); }
        }
    }
}
