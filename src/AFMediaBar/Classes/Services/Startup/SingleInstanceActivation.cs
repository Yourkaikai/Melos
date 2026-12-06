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
    private readonly MemoryMappedFile _owner;
    private RegisteredWaitHandle? _listener;

    private SingleInstanceActivation(EventWaitHandle activation, string ownerName)
    {
        _activation = activation;
        _owner = MemoryMappedFile.CreateOrOpen(ownerName, sizeof(int));
        using var view = _owner.CreateViewAccessor();
        view.Write(0, Environment.ProcessId);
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
        catch (UnauthorizedAccessException) { return null; } // Windows can deny access to an elevated host.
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
                catch (FileNotFoundException) { } // The first process is still publishing its PID.
                catch (UnauthorizedAccessException) { } // Foreground permission is best effort across elevation levels.
                activation.Set();
            }
        }
        return null;
    }

    public void Listen(Action showSettings) =>
        _listener = ThreadPool.RegisterWaitForSingleObject(_activation, (_, _) => showSettings(), null, Timeout.Infinite, false);

    public void Dispose()
    {
        _listener?.Unregister(null);
        _owner.Dispose();
        _activation.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
