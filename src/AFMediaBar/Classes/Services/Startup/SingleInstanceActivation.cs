using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace AFMediaBar.Classes.Services;

/// <summary>One host per user, session and settings directory. Manual launches ask that host to show settings.</summary>
internal sealed class SingleInstanceActivation : IDisposable
{
    private readonly EventWaitHandle _activation;
    private readonly MemoryMappedFile? _owner;
    private int _disposed;
    private RegisteredWaitHandle? _listener;
    private EventWaitHandle? _updateExit;
    private RegisteredWaitHandle? _updateListener;

    private SingleInstanceActivation(EventWaitHandle activation, string ownerName)
    {
        _activation = activation;
        try
        {
            _owner = MemoryMappedFile.CreateOrOpen(ownerName, sizeof(int));
            using var view = _owner.CreateViewAccessor(0, sizeof(int));
            view.Write(0, Environment.ProcessId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _owner?.Dispose();
            _owner = null; // Foreground permission is optional, activation is not.
        }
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
        EventWaitHandle activation;
        bool first;
        try { activation = new EventWaitHandle(false, EventResetMode.AutoReset, name, out first); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException) { return null; } // Windows can deny access to an elevated host.
        var ownerName = name + ".Owner";
        if (first)
        {
            try { return new SingleInstanceActivation(activation, ownerName); }
            catch { activation.Dispose(); throw; }
        }

        using (activation)
        {
            if (interactive)
            {
                try
                {
                    using var owner = MemoryMappedFile.OpenExisting(ownerName, MemoryMappedFileRights.Read);
                    using var view = owner.CreateViewAccessor(0, sizeof(int), MemoryMappedFileAccess.Read);
                    var pid = view.ReadInt32(0);
                    if (pid > 0)
                        AllowSetForegroundWindow(pid);
                }
                catch (Exception ex) when (ex is IOException or ArgumentException) { } // The first process is still publishing its PID.
                catch (UnauthorizedAccessException) { } // Foreground permission is best effort across elevation levels.
                activation.Set();
            }
        }
        return null;
    }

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
