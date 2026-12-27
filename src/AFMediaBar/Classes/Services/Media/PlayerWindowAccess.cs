using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Services.Audio;

namespace AFMediaBar.Classes.Services;

internal static class PlayerWindowAccess
{
    private static readonly AudioProcessInfoService Processes = new();
    private static long _warningAt;
    private static readonly Lazy<bool?> Elevated = new(() => IsElevated(new nint(-1)));

    internal static string? Executable(int processId)
    {
        var path = Processes.GetExecutablePath((uint)processId);
        if (string.IsNullOrWhiteSpace(path)) Warn("process path unavailable", processId);
        return path;
    }

    internal static bool CanControl(int processId)
    {
        if (processId <= 0) return false;
        using var process = OpenProcess(0x1000, false, processId);
        if (process.IsInvalid)
        {
            Warn($"player unavailable, query error {Marshal.GetLastWin32Error()}", processId);
            return false;
        }

        var elevated = Elevated.Value;
        bool? target = IsElevated(process.DangerousGetHandle());
        if (AllowsControl(elevated, target)) return true;
        Warn(target == true ? "player runs with higher privileges" : "cannot verify player privileges", processId);
        return false;
    }

    internal static bool AllowsControl(bool? self, bool? target) =>
        self.HasValue && target.HasValue && (self.Value || !target.Value);

    internal static bool MatchesProcess(int processId, string name) =>
        processId > 0 && string.Equals(Processes.GetProcessName((uint)processId), name, StringComparison.OrdinalIgnoreCase);

    internal static long CreationTime(int processId)
    {
        if (processId <= 0) return 0;
        using var process = OpenProcess(0x1000, false, processId);
        return !process.IsInvalid && GetProcessTimes(process, out long created, out long exited, out _, out _) &&
            exited == 0 ? created : 0;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(SafeProcessHandle handle, out long created, out long exited,
        out long kernel, out long user);

    internal static long Area(nint window)
    {
        if (!NativeMethods.GetWindowRect(window, out var bounds)) return 0;
        return Math.Max(0L, (long)bounds.Right - bounds.Left) * Math.Max(0L, (long)bounds.Bottom - bounds.Top);
    }

    // UIA and MSAA calls may outlive their caller. The live worker, never
    // the waiter, owns the permit until it has really left the player.
    internal static async Task<T?> ReadBoundedAsync<T>(SemaphoreSlim gate, Func<CancellationToken, Task<T?>> read,
        CancellationToken parent, TimeSpan budget, bool waitForAccess = true, T? busyResult = default)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(parent);
        lifetime.CancelAfter(budget);
        var token = lifetime.Token;
        try
        {
            if (!await gate.WaitAsync(waitForAccess ? 800 : 0, token).ConfigureAwait(false)) return busyResult;
            var worker = Task.Run(async () =>
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    return await read(token).ConfigureAwait(false);
                }
                finally { gate.Release(); }
            }, CancellationToken.None);
            return await MediaSessionGuard.ObserveUntilAsync(worker, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested && !parent.IsCancellationRequested)
        {
            return default;
        }
    }

    private static bool? IsElevated(nint process)
    {
        if (!OpenProcessToken(process, 0x0008, out var token)) return null;
        using (token) return GetTokenInformation(token, 20, out int value, sizeof(int), out _) ? value != 0 : null;
    }

    internal static void Warn(string reason, int processId)
    {
        long now = Environment.TickCount64;
        long previous = Volatile.Read(ref _warningAt);
        if (previous != 0 && now - previous < 30_000 ||
            Interlocked.CompareExchange(ref _warningAt, now, previous) != previous) return;
        AppLogService.Current?.Warn("PlayerControl", $"{reason} (PID {processId})");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int processId);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(nint process, int access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind, out int info, int size, out int received);
}
