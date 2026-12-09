using Windows.Media.Control;
using static WindowsMediaController.MediaManager;

namespace Windows.Media.Control
{
    // These are fixture boundary names, not the WinRT APIs. No OS media discovery or external process is loaded.
    public enum GlobalSystemMediaTransportControlsSessionPlaybackStatus { Paused, Playing }
    public sealed record GlobalSystemMediaTransportControlsSessionPlaybackInfo(
        GlobalSystemMediaTransportControlsSessionPlaybackStatus PlaybackStatus);
    public sealed class Control(Func<GlobalSystemMediaTransportControlsSessionPlaybackInfo> read)
    {
        public GlobalSystemMediaTransportControlsSessionPlaybackInfo GetPlaybackInfo() => read();
    }
}

namespace WindowsMediaController
{
    public static class MediaManager
    {
        public sealed record MediaSession(string Id, Control? ControlSession);
    }
}

namespace AFMediaBar.Classes.Services
{
    public sealed class MediaSessionCatalog
    {
        public MediaSession[] Sessions { get; set; } = [];
        public bool Available { get; set; } = true;
        public Action? Reading { get; set; }
        public event Action? ConnectionChanged { add { } remove { } }
        public event Action<MediaSession>? AnySessionOpened { add { } remove { } }
        public event Action<MediaSession>? AnySessionClosed { add { } remove { } }
        public event Action<MediaSession, GlobalSystemMediaTransportControlsSessionPlaybackInfo>? AnyPlaybackStateChanged
            { add { } remove { } }
        public bool TryGetSnapshot(out MediaSession[] sessions)
        {
            Reading?.Invoke();
            sessions = Available ? Sessions : [];
            return Available;
        }
    }

    public sealed class PowerStateMonitor
    {
        public TimeSpan UserIdle { get; set; } = TimeSpan.Zero;
        public bool IsSuspended => false;
        public bool IsSessionLocked => false;
        public bool IsDisplayOff => false;
        public event EventHandler? StateChanged;
        public void Signal() => StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public sealed class AppLogService
    {
        private int _warningCount;
        public int WarningCount => Volatile.Read(ref _warningCount);
        public void Warn(string category, string message) => Interlocked.Increment(ref _warningCount);
        public void Info(string category, string message) { }
    }

    public readonly record struct Counters
    {
        public string Describe() => "fixture only";
    }
    public readonly record struct WorkingSetTrimResult(MemoryTrimStrength Strength, Counters Before,
        Counters After, bool ReturnedWorkingSet);
    public readonly record struct MemoryReclaimResult(Counters Before, Counters After, bool EmptiedWorkingSet,
        uint MemoryPriority, bool EcoQosEnabled);

    public sealed class ProcessMemoryTrimmer
    {
        // No system memory API, collection, priority change, or resource enumeration in this shim.
        public Counters Capture() => default;
        public bool ApplyIdleThrottling() => false;
        public void Restore() { }
        public WorkingSetTrimResult TrimWorkingSet(MemoryTrimStrength s) => new(s, default, default, false);
        public MemoryReclaimResult Reclaim(AFMediaBar.Classes.Abstractions.MemoryPruneLevel level) => default;
    }
}
