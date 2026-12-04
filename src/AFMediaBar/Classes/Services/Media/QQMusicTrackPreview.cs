using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

/// <summary>QQ updates its main window before SMTC after a skip. A change from the
/// actual pre-command caption can supply the new title while SMTC catches up.</summary>
internal sealed class QQMusicTrackPreview
{
    internal readonly record struct Track(string Title, string Artist)
    {
        public static Track From(string title, string artist) =>
            new(title.Trim(), string.Join("/", artist.Split('/', StringSplitOptions.TrimEntries)));
    }

    internal static readonly TimeSpan Window = TimeSpan.FromSeconds(12);
    private Func<Track?>? _read;
    private string? _sessionKey;
    private DateTimeOffset _started;
    private Track _lastCaption;
    private Track? _target;
    private Track _smtcAtStart;
    private bool _smtcChanged;
    public bool Active => _read is not null;

    public Track? Begin(string key, MediaSnapshot smtc, DateTimeOffset now, Func<Track?>? read)
    {
        var continuing = Active && key == _sessionKey && now - _started < Window;
        // On a rapid reverse the daemon caption can still trail the main window.
        // The previously verified HWND continues to check its owning PID on every read.
        read ??= continuing ? _read : null;
        if (read?.Invoke() is not { } before)
            return null;
        if (continuing)
            Observe(before); // An earlier skip may have landed between two rapid clicks.
        else
            _target = null;
        _lastCaption = before;
        _started = now;
        _sessionKey = key;
        _read = read;
        _smtcAtStart = Track.From(smtc.Title, smtc.Artist);
        _smtcChanged = false;
        return before;
    }

    public bool Poll(string? key, bool unique, DateTimeOffset now)
    {
        if (!Active) return false;
        if (key != _sessionKey || !unique || now - _started >= Window)
        {
            Clear();
            return true;
        }
        return _read!() is { } caption && Observe(caption);
    }

    private bool Observe(Track caption)
    {
        if (_lastCaption == caption) return false;
        _lastCaption = caption;
        _target = caption;
        return true;
    }

    public void Clear()
    {
        _read = null;
        _target = null;
        _sessionKey = null;
    }

    public MediaSnapshot Apply(MediaSnapshot snapshot, MediaSnapshot smtc)
    {
        if (!Active || !snapshot.IsConnected || snapshot.SourceId != QQMusicPlaybackMonitor.SourceId)
            return snapshot;
        var current = Track.From(smtc.Title, smtc.Artist);
        _smtcChanged |= current != _smtcAtStart;
        if (_target is not { } target)
            return snapshot;

        // On A -> B -> A, SMTC may still carry the original A and its old position.
        // A real identity change or a new clock for A is needed before reusing it.
        if (current == target && Track.From(snapshot.Title, snapshot.Artist) == target &&
            (_smtcChanged || (smtc.Duration > 0 && smtc.TimelineUpdatedAt >= _started)))
            return snapshot;

        return snapshot with { Title = target.Title, Artist = target.Artist, Artwork = null,
            Lyrics = null, LyricTimingOffsetTenths = 0, Duration = 0, Position = 0,
            TimelineUpdatedAt = default, CanSeek = false };
    }
}

internal static class QQMusicTrackPreviewWindow
{
    internal static QQMusicTrackPreview.Track? Parse(string text)
    {
        var trimmed = text.Trim();
        const string delimiter = " - ";
        var split = trimmed.IndexOf(delimiter, StringComparison.Ordinal);
        if (split <= 0 || split != trimmed.LastIndexOf(delimiter, StringComparison.Ordinal))
            return null;
        var track = QQMusicTrackPreview.Track.From(trimmed[..split], trimmed[(split + delimiter.Length)..]);
        return track.Title.Length > 0 && track.Artist.Length > 0 ? track : null;
    }

    public static Func<QQMusicTrackPreview.Track?>? Bind()
    {
        // The daemon and the main window have identical captions. The queue, tooltips
        // and lyric overlays do not. Do not require visibility, including in the tray.
        const string daemonClass = "QQMusic_Daemon_Wnd";
        var daemon = NativeMethods.FindWindow(daemonClass, null);
        if (daemon == 0 || NativeMethods.FindWindowEx(0, daemon, daemonClass, null) != 0)
            return null;
        NativeMethods.GetWindowThreadProcessId(daemon, out int pid);
        try
        {
            using var process = Process.GetProcessById(pid);
            using var self = Process.GetCurrentProcess();
            if (process.SessionId != self.SessionId || !process.ProcessName.Equals("QQMusic", StringComparison.OrdinalIgnoreCase))
                return null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
        if (Read(daemon, pid) is not { } initial) return null;
        nint window = 0;
        nint candidate = 0;
        while ((candidate = NativeMethods.FindWindowEx(0, candidate, "TXGuiFoundation", null)) != 0)
        {
            if (Read(candidate, pid) != initial) continue;
            if (window != 0) return null;
            window = candidate;
        }
        return window == 0 ? null : () => Read(window, pid);
    }

    internal static QQMusicTrackPreview.Track? Read(nint hwnd, int pid)
    {
        NativeMethods.GetWindowThreadProcessId(hwnd, out int owner);
        if (owner != pid) return null;
        var text = new StringBuilder(512);
        var count = GetWindowText(hwnd, text, text.Capacity);
        return count > 0 && count < text.Capacity - 1 ? Parse(text.ToString()) : null;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, StringBuilder text, int capacity);
}
