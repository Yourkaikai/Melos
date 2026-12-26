using System.ComponentModel;
using System.Diagnostics;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

// QQ may leave an apparently playing Windows session behind when its process dies.
// The daemon window belongs to the desktop client and survives minimizing it.
internal sealed class QQMusicProcessRecovery
{
    internal readonly record struct Owner(int Pid, DateTimeOffset Started);
    // Publish the HWND and owner together to the native reader. The other transitions run on the dispatcher.
    private sealed record WindowOwner(nint Window, Owner? Process);
    private volatile WindowOwner _active = new(0, null);
    internal Owner? Current => _active.Process;
    public bool Waiting { get; private set; }
    public int Generation { get; private set; }
    private QQMusicTrackPreview.Track? _retired;
    private bool _processChanged;
    private DateTimeOffset _changed;

    public bool ObserveProcess(MediaSnapshot previous)
    {
        var window = NativeMethods.FindWindow("QQMusic_Daemon_Wnd", null);
        if (window != 0 && NativeMethods.FindWindowEx(0, window, "QQMusic_Daemon_Wnd", null) != 0)
            return false;
        NativeMethods.GetWindowThreadProcessId(window, out int pid);
        if (Current is { } old && old.Pid == pid)
        {
            _active = new(window, old);
            return false;
        }
        if (Current is null && pid == 0)
            return false;

        Owner? observed = null;
        try
        {
            if (pid != 0)
            {
                using var process = Process.GetProcessById(pid);
                if (!process.ProcessName.Equals("QQMusic", StringComparison.OrdinalIgnoreCase)) return false;
                observed = new(pid, process.StartTime);
            }
            else if (Current is { } last)
            {
                using var process = Process.GetProcessById(last.Pid);
                if (!process.HasExited && process.StartTime == last.Started) return false;
            }
        }
        catch (ArgumentException) { } // Exited between the HWND query and opening the process.
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { return false; }
        return Observe(observed, previous, DateTimeOffset.UtcNow, window);
    }

    internal bool Observe(Owner? observed, MediaSnapshot previous, DateTimeOffset now, nint window = 0)
    {
        if (observed == Current) return false;
        if (Current is null && !Waiting)
        {
            _active = new(window, observed);
            return false;
        }
        if (previous.SourceId == QQMusicPlaybackMonitor.SourceId && !string.IsNullOrWhiteSpace(previous.Title))
            _retired = QQMusicTrackPreview.Track.From(previous.Title, previous.Artist);
        _active = new(window, observed);
        _processChanged = true;
        Waiting = true;
        _changed = now;
        Generation++;
        return true;
    }

    internal void LostSession(MediaSnapshot previous, DateTimeOffset now)
    {
        if (Waiting || Current is null) return;
        _retired = QQMusicTrackPreview.Track.From(previous.Title, previous.Artist);
        _processChanged = false;
        _changed = now;
        Waiting = true;
        Generation++;
    }

    internal QQMusicTrackPreview.Track? ReadCaption(QQMusicTrackPreview.Track? expected = null) =>
        _active is { Window: not 0, Process: { } owner } active
            ? QQMusicTrackPreviewWindow.Read(active.Window, owner.Pid, expected) : null;

    internal bool CanAccept(QQMusicPlaybackMonitor.Sample sample, QQMusicTrackPreview.Track? caption)
    {
        if (!Waiting || Current is not { } owner || string.IsNullOrWhiteSpace(sample.Title)) return false;
        var track = QQMusicTrackPreview.Track.From(sample.Title, sample.Artist);
        if (caption.HasValue && caption != track) return false;
        // When the previous instance played the same recording, its timeline can still
        // arrive with the correct title. Wait for a clock belonging to this process.
        if (sample.Duration > 0 && sample.UpdatedAt != default && sample.UpdatedAt < owner.Started)
            return false;
        return (caption.HasValue && track != _retired) || sample.UpdatedAt >= owner.Started;
    }

    internal MediaSnapshot Preview(QQMusicTrackPreview.Track? caption, string sourceName)
        => caption is not { } track || (!_processChanged && track == _retired)
        ? MediaSnapshot.Disconnected : MediaSnapshot.Disconnected with
        {
            IsConnected = true, SourceId = QQMusicPlaybackMonitor.SourceId, SourceName = sourceName,
            Title = track.Title, Artist = track.Artist
        };

    public bool WatchWithoutSession(DateTimeOffset now) => Waiting && now - _changed < TimeSpan.FromSeconds(30);

    public void Complete() { Waiting = false; _retired = null; }
}
