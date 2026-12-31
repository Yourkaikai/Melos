using System.IO;
using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace AFMediaBar.Classes.Services;

/// <summary>One host per user, session and settings directory. Manual launches ask that host to show settings.</summary>
internal sealed class SingleInstanceActivation : IDisposable
{
    private const int DefaultMaxAttempts = 25;
    private const int DefaultRetryDelayMs = 30;

    private readonly EventWaitHandle _activation;
    private readonly FileStream? _owner;
    private int _disposed;
    private RegisteredWaitHandle? _listener;
    private EventWaitHandle? _updateExit;
    private RegisteredWaitHandle? _updateListener;

    /// <summary>主会话锁不可用且已退回内核事件宿主时的脱敏诊断摘要。 / Sanitized diagnostic summary when the primary lease failed and startup fell back to a kernel event host.</summary>
    internal string? FallbackDiagnostic { get; }

    private SingleInstanceActivation(EventWaitHandle activation, FileStream? owner, string? fallbackDiagnostic = null)
    {
        _activation = activation;
        _owner = owner;
        FallbackDiagnostic = fallbackDiagnostic;
    }

    public static SingleInstanceActivation? StartOrNotify(bool interactive)
    {
        // A fixed-size name also supports long or non-ASCII settings directories.
        var directory = Path.TrimEndingDirectorySeparator(SettingsPersistenceService.ResolveDefaultDataDirectory()).ToUpperInvariant();
        var profile = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory)));
        using var identity = WindowsIdentity.GetCurrent();
        return StartOrNotify($@"Local\Melos.{identity.User!.Value}.{profile}", interactive);
    }

    internal static SingleInstanceActivation? StartOrNotify(string name, bool interactive) =>
        StartOrNotify(name, interactive, sessionDirectory: null, diagnosticDataDirectory: null);

    internal static SingleInstanceActivation? StartOrNotify(
        string name,
        bool interactive,
        string? sessionDirectory,
        string? diagnosticDataDirectory = null,
        int maxAttempts = DefaultMaxAttempts,
        int retryDelayMs = DefaultRetryDelayMs,
        Func<string, (EventWaitHandle Signal, bool Created)>? openFallbackEvent = null)
    {
        // The event remembers a click during cold startup, and coalesces rapid clicks before the UI is ready.
        // Elect in the user's profile, not via a predictable, writable kernel object.
        // The session file is held until exit. Only its creator chooses the actual event.
        int attemptsLimit = Math.Max(1, maxAttempts);
        int delayMs = Math.Max(0, retryDelayMs);
        using var process = Process.GetCurrentProcess();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)));
        var directory = string.IsNullOrWhiteSpace(sessionDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Melos", "Sessions")
            : sessionDirectory;
        var path = Path.Combine(directory, $"{process.SessionId}-{key}.lock");
        string primaryStage = "PrepareSessionDirectory";
        string? lastLockStage = null;
        Exception? lastLockError = null;
        string? lastProbeStage = null;
        Exception? lastProbeError = null;
        bool sawReparsePoint = false;
        bool retriedReclaimedLease = false;
        try
        {
            Directory.CreateDirectory(directory);
            for (int attempt = 0; attempt < attemptsLimit; ++attempt)
            {
                FileStream? owner = null;
                EventWaitHandle? signal = null;
                try
                {
                    primaryStage = "CreateSessionLease";
                    owner = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read,
                        20, FileOptions.DeleteOnClose);
                    primaryStage = "CreateActivationChannel";
                    var channel = Guid.NewGuid();
                    signal = new EventWaitHandle(false, EventResetMode.AutoReset, ChannelName(channel),
                        new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true }, out bool created);
                    if (!created)
                    {
                        lastLockStage = "CreateActivationChannel.Collision";
                        lastLockError = null;
                        continue;
                    }
                    primaryStage = "WriteSessionLease";
                    owner.Write(channel.ToByteArray());
                    owner.Write(BitConverter.GetBytes(Environment.ProcessId));
                    owner.Flush();
                    var host = new SingleInstanceActivation(signal, owner);
                    signal = null;
                    owner = null;
                    return host;
                }
                catch (IOException error) when (owner is null && (error.HResult & 0xffff) is 80 or 183 or 32)
                {
                    lastLockStage = "CreateSessionLease";
                    lastLockError = error;
                    if (ReclaimAbandonedLease(path, out bool reparsePoint))
                    {
                        // Deletion alone does not elect us. If the old host finally exited on the last
                        // probe, allow exactly one immediate CreateNew, even under repeated contention.
                        if (!retriedReclaimedLease && attempt + 1 == attemptsLimit && attemptsLimit < int.MaxValue)
                        {
                            retriedReclaimedLease = true;
                            attemptsLimit++;
                        }
                        continue;
                    }
                    sawReparsePoint |= reparsePoint;
                    if (!reparsePoint)
                    {
                        if (ProbeOrNotifyExistingHost(path, process.SessionId, interactive, out var probeStage, out var probeError))
                            return null;
                        lastProbeStage = probeStage;
                        lastProbeError = probeError;
                    }
                    if (attempt + 1 < attemptsLimit && delayMs > 0) Thread.Sleep(delayMs);
                }
                catch (UnauthorizedAccessException error) when (owner is null && File.Exists(path))
                {
                    // A reader can keep the old file pending deletion for a few more ticks.
                    lastLockStage = "CreateSessionLease";
                    lastLockError = error;
                    if (ProbeOrNotifyExistingHost(path, process.SessionId, interactive, out var probeStage, out var probeError))
                        return null;
                    lastProbeStage = probeStage;
                    lastProbeError = probeError;
                    if (attempt + 1 < attemptsLimit && delayMs > 0) Thread.Sleep(delayMs);
                }
                finally { signal?.Dispose(); owner?.Dispose(); }
            }

            var lockSummary = FormatStage(lastLockStage ?? "CreateSessionLease", lastLockError);
            var probeSummary = sawReparsePoint
                ? "ReclaimSessionLease · ReparsePoint"
                : FormatStage(lastProbeStage ?? "None", lastProbeError);
            var detail = $"Interactive={interactive}; Attempts={attemptsLimit}; Lock={lockSummary}; Probe={probeSummary}";
            RecordAbortedStartup("LockRetryExhausted", detail, lastLockError ?? lastProbeError, diagnosticDataDirectory);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            // If the profile is read-only, retain the ordinary per-session activation path.
            var primarySummary = ServiceFailureLog.Describe(primaryStage, error, null);
            ServiceFailureLog.Report("SingleInstanceActivation", error);
            try
            {
                var (signal, created) = openFallbackEvent is not null
                    ? openFallbackEvent(name)
                    : OpenDefaultFallbackEvent(name);
                if (created)
                    return new SingleInstanceActivation(signal, null, fallbackDiagnostic: $"PrimaryLockFallback | {primarySummary}");
                using (signal) { if (interactive) signal.Set(); }
                return null;
            }
            catch (Exception unavailable) when (unavailable is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
            {
                var fallbackSummary = ServiceFailureLog.Describe("FallbackEvent", unavailable, null);
                var detail = $"Interactive={interactive}; Primary={primarySummary}; Fallback={fallbackSummary}";
                RecordAbortedStartup("FallbackEventFailed", detail, unavailable, diagnosticDataDirectory);
                return null;
            }
        }
    }

    private static (EventWaitHandle Signal, bool Created) OpenDefaultFallbackEvent(string name)
    {
        var signal = new EventWaitHandle(false, EventResetMode.AutoReset, name, out bool created);
        return (signal, created);
    }

    private static string FormatStage(string stage, Exception? error) =>
        error is not null ? ServiceFailureLog.Describe(stage, error, null) : stage;

    private static void RecordAbortedStartup(
        string stage,
        string detail,
        Exception? error,
        string? diagnosticDataDirectory)
    {
        ServiceFailureLog.Report("SingleInstanceActivation", error);
        StartupCrashLogWriter.WriteStartupDiagnostic(
            source: "SingleInstanceActivation",
            stage: stage,
            outcome: "Aborted",
            detail: detail,
            dataDirectoryOverride: diagnosticDataDirectory);
    }

    internal void BeginExit()
    {
        // Hold the lease until cleanup ends, but do not advertise a retiring dispatcher.
        try { _owner?.SetLength(0); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or UnauthorizedAccessException)
        { Debug.WriteLine(e.GetType().Name); }
    }

    private static bool ReclaimAbandonedLease(string path, out bool isReparsePoint)
    {
        isReparsePoint = false;
        try
        {
            // The former writer must be gone. Never delete by path after closing this handle.
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                isReparsePoint = true;
                return false;
            }
            using var orphan = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 1,
                FileOptions.DeleteOnClose);
            return true;
        }
        catch (FileNotFoundException) { return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string ChannelName(Guid channel) => $@"Local\Melos.Activate.{channel:N}";

    private static bool ProbeOrNotifyExistingHost(
        string path,
        int session,
        bool signalHost,
        out string? failureStage,
        out Exception? failureError)
    {
        failureStage = null;
        failureError = null;
        string stage = "OpenSessionLease";
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                failureStage = "OpenSessionLease.ReparsePoint";
                return false;
            }
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stage = "ReadSessionLease";
            Span<byte> entry = stackalloc byte[20];
            input.ReadExactly(entry);
            var channel = new Guid(entry[..16]);
            stage = "OpenActivationChannel";
            if (!EventWaitHandle.TryOpenExisting(ChannelName(channel),
                new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true }, out var signal))
            {
                failureStage = "OpenActivationChannel.NotFound";
                return false;
            }
            using (signal)
            {
                if (signalHost)
                {
                    stage = "SignalActivationChannel";
                    GrantForeground(BitConverter.ToInt32(entry[16..]), session);
                    signal.Set();
                }
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            failureStage = stage;
            failureError = ex;
            return false;
        }
    }

    private static void GrantForeground(int pid, int session)
    {
        if (pid <= 0 || Environment.ProcessPath is not { } path ||
            !string.Equals(Audio.AudioProcessInfoService.QueryImagePath((uint)pid), path, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            using var candidate = Process.GetProcessById(pid);
            if (candidate.SessionId != session || !OpenProcessToken(candidate.Handle, 8, out var target)) return;
            using (target)
            using (var current = WindowsIdentity.GetCurrent())
            using (var other = new WindowsIdentity(target.DangerousGetHandle()))
                if (current.User == other.User && Integrity(current.AccessToken) is int level && level == Integrity(target))
                    AllowSetForegroundWindow(pid);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { }
    }

    private static int? Integrity(SafeAccessTokenHandle token)
    {
        var data = Marshal.AllocHGlobal(128);
        try
        {
            if (!GetTokenInformation(token, 25, data, 128, out _)) return null;
            var sid = Marshal.ReadIntPtr(data);
            return Marshal.ReadByte(sid, 1) == 1 ? Marshal.ReadInt32(sid, 8) : null;
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    [DllImport("advapi32.dll")]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll")]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind, IntPtr data, int size, out int returned);

    internal static string UpdateExitName(int processId)
    {
        using var identity = WindowsIdentity.GetCurrent();
        return $@"Local\Melos.{identity.User!.Value}.ExitForUpdate.{processId}";
    }

    public void Listen(Action showSettings, Action? onLocalUpdate = null)
    {
        _listener = ThreadPool.RegisterWaitForSingleObject(_activation, (_, _) => { if (Volatile.Read(ref _disposed) == 0) showSettings(); }, null, Timeout.Infinite, false);
        if (onLocalUpdate is null) return;

        // The hidden taskbar host has no Process.MainWindowHandle. The updater can also run
        // on another desktop. Give this process a dedicated, same-session graceful exit signal.
        try
        {
            _updateExit = new EventWaitHandle(false, EventResetMode.AutoReset,
                UpdateExitName(Environment.ProcessId), out bool created);
            if (!created)
            {
                _updateExit.Dispose();
                _updateExit = null;
                return;
            }
            _updateListener = ThreadPool.RegisterWaitForSingleObject(_updateExit, (_, _) => { if (Volatile.Read(ref _disposed) == 0) onLocalUpdate(); },
                null, Timeout.Infinite, false);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            System.Diagnostics.Debug.WriteLine($"[Update] Local exit signal unavailable: {error.Message}");
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _updateListener?.Unregister(null);
        _updateExit?.Dispose();
        _listener?.Unregister(null);
        _owner?.Dispose();
        _activation.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
