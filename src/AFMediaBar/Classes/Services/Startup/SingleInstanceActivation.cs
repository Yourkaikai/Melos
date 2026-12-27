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
    private readonly EventWaitHandle _activation;
    private readonly FileStream? _owner;
    private int _disposed;
    private RegisteredWaitHandle? _listener;
    private EventWaitHandle? _updateExit;
    private RegisteredWaitHandle? _updateListener;

    private SingleInstanceActivation(EventWaitHandle activation, FileStream? owner)
    {
        _activation = activation;
        _owner = owner;
    }

    public static SingleInstanceActivation? StartOrNotify(bool interactive)
    {
        // A fixed-size name also supports long or non-ASCII settings directories.
        var directory = Path.TrimEndingDirectorySeparator(SettingsPersistenceService.ResolveDefaultDataDirectory()).ToUpperInvariant();
        var profile = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory)));
        using var identity = WindowsIdentity.GetCurrent();
        return StartOrNotify($@"Local\Melos.{identity.User!.Value}.{profile}", interactive);
    }

    internal static SingleInstanceActivation? StartOrNotify(string name, bool interactive)
    {
        // The event remembers a click during cold startup, and coalesces rapid clicks before the UI is ready.
        // Elect in the user's profile, not via a predictable, writable kernel object.
        // The session file is held until exit. Only its creator chooses the actual event.
        using var process = Process.GetCurrentProcess();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)));
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Melos", "Sessions");
        var path = Path.Combine(directory, $"{process.SessionId}-{key}.lock");
        try
        {
            Directory.CreateDirectory(directory);
            for (int attempt = 0; attempt < 25; ++attempt)
            {
                FileStream? owner = null;
                EventWaitHandle? signal = null;
                try
                {
                    owner = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read,
                        20, FileOptions.DeleteOnClose);
                    var channel = Guid.NewGuid();
                    signal = new EventWaitHandle(false, EventResetMode.AutoReset, ChannelName(channel),
                        new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true }, out bool created);
                    if (!created) continue;
                    owner.Write(channel.ToByteArray());
                    owner.Write(BitConverter.GetBytes(Environment.ProcessId));
                    owner.Flush();
                    var host = new SingleInstanceActivation(signal, owner);
                    signal = null;
                    owner = null;
                    return host;
                }
                catch (IOException error) when ((error.HResult & 0xffff) is 80 or 183 or 32)
                {
                    if (ReclaimAbandonedLease(path)) continue;
                    if (!interactive || Notify(path, process.SessionId)) return null;
                    Thread.Sleep(30);
                }
                catch (UnauthorizedAccessException) when (File.Exists(path))
                {
                    // A reader can keep the old file pending deletion for a few more ticks.
                    Thread.Sleep(30);
                }
                finally { signal?.Dispose(); owner?.Dispose(); }
            }
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            // If the profile is read-only, retain the ordinary per-session activation path.
            ServiceFailureLog.Report("SingleInstanceActivation", error);
            try
            {
                var signal = new EventWaitHandle(false, EventResetMode.AutoReset, name, out bool created);
                if (created) return new SingleInstanceActivation(signal, null);
                using (signal) { if (interactive) signal.Set(); }
            }
            catch (Exception unavailable) when (unavailable is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
            { ServiceFailureLog.Report("SingleInstanceActivation", unavailable); }
            return null;
        }
    }

    internal void BeginExit()
    {
        // Hold the lease until cleanup ends, but do not advertise a retiring dispatcher.
        try { _owner?.SetLength(0); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or UnauthorizedAccessException)
        { Debug.WriteLine(e.GetType().Name); }
    }

    private static bool ReclaimAbandonedLease(string path)
    {
        try
        {
            // The former writer must be gone. Never delete by path after closing this handle.
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
            using var orphan = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 1,
                FileOptions.DeleteOnClose);
            return true;
        }
        catch (FileNotFoundException) { return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string ChannelName(Guid channel) => $@"Local\Melos.Activate.{channel:N}";

    private static bool Notify(string path, int session)
    {
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> entry = stackalloc byte[20];
            input.ReadExactly(entry);
            var channel = new Guid(entry[..16]);
            if (!EventWaitHandle.TryOpenExisting(ChannelName(channel),
                new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true }, out var signal)) return false;
            using (signal)
            {
                GrantForeground(BitConverter.ToInt32(entry[16..]), session);
                signal.Set();
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        { return false; }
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
