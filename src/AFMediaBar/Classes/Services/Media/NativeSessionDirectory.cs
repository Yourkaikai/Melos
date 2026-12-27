using System.Diagnostics;
using Windows.Media.Control;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;
using NativeManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using NativeSession = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 系统媒体会话的一次连接。即使来源名相同，重建连接也不会继承旧的元数据。
/// Represents one native connection. A replacement never inherits a previous wrapper's metadata.
/// </summary>
public sealed class MediaSession
{
    internal MediaSession(string id, NativeSession session)
    {
        Id = id;
        ControlSession = session;
    }

    public string Id { get; }
    public NativeSession ControlSession { get; private set; }
    internal SessionSubscriptions Subscriptions { get; } = new();

    internal void Retire()
    {
        ControlSession = null!;
        Subscriptions.Dispose();
    }
}

// Event bridges hold only weak references. A dead COM server can reject removal,
// but its delegate must not keep the catalog, player or any application service alive.
internal sealed class SessionSubscriptions : IDisposable
{
    private readonly List<Action> _detach = [];

    internal void Add(Action subscribe, Action unsubscribe)
    {
        _detach.Add(unsubscribe);
        subscribe();
    }

    public void Dispose()
    {
        foreach (var remove in _detach)
        {
            try { remove(); }
            catch (Exception ex) { Debug.WriteLine($"[Media] Detach failed: {ex.HResult:X8}"); }
        }
        _detach.Clear();
    }
}

// A native callback, a user retry and a reconnect can race. Only a single
// background worker ever modifies the directory. No WinRT calls under the lock.
internal sealed class SessionScanQueue(Action scan, Action cleanup)
{
    private readonly object _gate = new();
    private Task? _running;
    private bool _pending;
    private bool _stopped;

    internal Task Request(bool stop = false)
    {
        lock (_gate)
        {
            if (_stopped) return _running ?? Task.CompletedTask;
            _stopped = stop;
            _pending = true;
            return _running ??= Task.Run(Drain);
        }
    }

    private void Drain()
    {
        while (true)
        {
            bool stop;
            lock (_gate)
            {
                if (!_pending)
                {
                    _running = null;
                    return;
                }
                _pending = false;
                stop = _stopped;
            }
            try
            {
                if (stop) cleanup();
                else scan();
            }
            catch (Exception ex) { Debug.WriteLine($"[Media] Directory failed: {ex.HResult:X8}"); }
        }
    }
}

// GetCurrentSession and GetSessions can project different COM objects for the same tab.
// Compare the published timeline, never the identity of the focus proxy.
internal readonly record struct NativeSessionSignal(Status? Playback, DateTimeOffset Updated, TimeSpan End)
{
    internal static NativeSessionSignal Read(NativeSession session)
    {
        Status? playback;
        try { playback = session.GetPlaybackInfo()?.PlaybackStatus; }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or
            System.Runtime.InteropServices.COMException) { return default; }
        try
        {
            var timeline = session.GetTimelineProperties();
            return new(playback, timeline?.LastUpdatedTime ?? default, timeline?.EndTime ?? default);
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or
            System.Runtime.InteropServices.COMException) { return new(playback, default, default); }
    }

    internal (int Playing, bool Focus, DateTimeOffset Updated) Rank(NativeSessionSignal? focus)
    {
        int rank = Playback switch
        {
            Status.Playing => 3,
            Status.Paused => 2,
            Status.Changing or Status.Opened or Status.Stopped => 1,
            _ => 0
        };
        return (rank, this == focus && (End > TimeSpan.Zero || !MediaPlaybackClaimPolicy.IsUnsetTimelineTimestamp(Updated)), Updated);
    }
}

internal sealed class NativeSessionDirectory : IDisposable
{
    private readonly object _lifecycle = new();
    private SessionSubscriptions? _directoryLinks;
    private SessionSubscriptions? _duplicateLinks;
    private readonly SessionScanQueue _scans;
    private volatile MediaSession[] _sessions = [];
    private volatile (string Id, NativeSession Session)[] _controls = [];
    internal IReadOnlyList<(string Id, NativeSession Session)> AllControls => _controls;
    private volatile MediaSession? _focused;
    private volatile bool _disposed;
    internal NativeManager? WindowsSessionManager { get; private set; }
    internal bool IsStarted => !_disposed && WindowsSessionManager is not null;
    internal MediaSession[] Sessions => _sessions;
    internal event Action? DirectoryChanged;
    internal event Action<MediaSession>? OnAnyMediaPropertyChanged;
    internal event Action<MediaSession, GlobalSystemMediaTransportControlsSessionPlaybackInfo>? OnAnyPlaybackStateChanged;
    internal event Action<MediaSession, GlobalSystemMediaTransportControlsSessionTimelineProperties>? OnAnyTimelinePropertyChanged;
    internal event Action<MediaSession>? OnAnySessionOpened;
    internal event Action<MediaSession>? OnAnySessionClosed;
    internal event Action<MediaSession?>? OnFocusedSessionChanged;

    internal NativeSessionDirectory() => _scans = new(Scan, Release);

    internal async Task StartAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = deadline.Token;
        var worker = Task.Run(async () =>
        {
            if (_disposed) return false;
            var native = await MediaSessionGuard.WaitForReadAsync(NativeManager.RequestAsync(), token).ConfigureAwait(false);
            if (native is null || _disposed) return false;
            var bridge = new DirectoryBridge(this);
            var links = new SessionSubscriptions();
            try
            {
                links.Add(() => native.SessionsChanged += bridge.Changed,
                    () => native.SessionsChanged -= bridge.Changed);
                links.Add(() => native.CurrentSessionChanged += bridge.FocusChanged,
                    () => native.CurrentSessionChanged -= bridge.FocusChanged);
                lock (_lifecycle)
                {
                    if (!_disposed && !token.IsCancellationRequested && _directoryLinks is null)
                    {
                        WindowsSessionManager = native;
                        _directoryLinks = links;
                        links = null;
                    }
                }
            }
            finally { links?.Dispose(); }
            await _scans.Request().ConfigureAwait(false);
            return IsStarted;
        }, token);
        await MediaSessionGuard.ObserveUntilAsync(worker, token).ConfigureAwait(false);
    }

    private sealed class DirectoryBridge(NativeSessionDirectory directory)
    {
        private readonly WeakReference<NativeSessionDirectory> _owner = new(directory);
        internal void Playback(NativeSession sender, PlaybackInfoChangedEventArgs args)
        {
            if (_owner.TryGetTarget(out var owner) && !owner._disposed) _ = owner._scans.Request();
        }
        internal void Changed(NativeManager sender, SessionsChangedEventArgs args)
        {
            if (_owner.TryGetTarget(out var owner)) owner.ForceUpdate();
        }
        internal void FocusChanged(NativeManager sender, CurrentSessionChangedEventArgs args)
        {
            if (_owner.TryGetTarget(out var owner)) owner.ForceUpdate();
        }
    }

    internal MediaSession? GetFocusedSession() => _focused;

    internal void ForceUpdate()
    {
        if (_disposed) return;
        DirectoryChanged?.Invoke();
        _ = _scans.Request();
    }

    internal static Dictionary<string, T> SelectControls<T>(IEnumerable<(string Id, T Session)> sessions,
        string? focusId, T? focused, Func<T, NativeSessionSignal> read, Action<T> observeDuplicate) where T : class
    {
        Dictionary<string, T> selected = new(StringComparer.Ordinal);
        foreach (var group in sessions.GroupBy(row => row.Id, StringComparer.Ordinal))
        {
            var handles = group.Select(row => row.Session).ToArray();
            if (handles.Length == 1)
            {
                selected[group.Key] = handles[0];
                continue;
            }

            // A background tab can start without changing the session list or system focus.
            // Listen before reading, so a change during this scan schedules another pass.
            foreach (var handle in handles) observeDuplicate(handle);
            NativeSessionSignal? focus = focused != null && group.Key == focusId ? read(focused) : null;
            selected[group.Key] = handles.MaxBy(handle => read(handle).Rank(focus))!;
        }
        return selected;
    }

    private void Scan()
    {
        if (_disposed || WindowsSessionManager is not { } native) return;
        NativeSession? focused = null;
        try { focused = native.GetCurrentSession(); }
        catch (Exception ex) { Debug.WriteLine($"[Media] Focus unavailable: {ex.HResult:X8}"); }
        var controls = native.GetSessions().Select(session =>
            (Id: MediaSessionGuard.SourceId(session) ?? string.Empty, Session: session))
            .Where(row => row.Id.Length != 0).ToArray();
        var focusId = MediaSessionGuard.SourceId(focused);
        var bridge = new DirectoryBridge(this);
        var links = new SessionSubscriptions();
        var candidates = SelectControls(controls, focusId, focused, NativeSessionSignal.Read, control =>
            Notify(() => links.Add(() => control.PlaybackInfoChanged += bridge.Playback,
                () => control.PlaybackInfoChanged -= bridge.Playback)));
        _duplicateLinks?.Dispose();
        _duplicateLinks = links;
        var old = _sessions;
        List<MediaSession> next = new(candidates.Count);
        List<MediaSession> added = [];
        foreach (var (id, control) in candidates)
        {
            var previous = Array.Find(old, row => row.Id == id && ReferenceEquals(control, row.ControlSession));
            if (previous != null)
            {
                next.Add(previous);
                continue;
            }
            var row = new MediaSession(id, control);
            try
            {
                Subscribe(row, control);
                next.Add(row);
                added.Add(row);
            }
            catch (Exception ex)
            {
                row.Retire();
                Debug.WriteLine($"[Media] Player vanished while subscribing: {ex.HResult:X8}");
            }
        }

        var priorFocus = _focused;
        _controls = controls;
        _sessions = next.ToArray();
        if (!_disposed) Notify(() => DirectoryChanged?.Invoke());
        _focused = next.Find(row => row.Id == focusId);
        foreach (var row in old)
        {
            if (next.Contains(row)) continue;
            row.Retire();
            if (!_disposed) Notify(() => OnAnySessionClosed?.Invoke(row));
        }
        if (_disposed) return;
        foreach (var row in added) Notify(() => OnAnySessionOpened?.Invoke(row));
        if (!ReferenceEquals(_focused, priorFocus)) Notify(() => OnFocusedSessionChanged?.Invoke(_focused));
    }

    private void Subscribe(MediaSession row, NativeSession control)
    {
        var bridge = new PlayerBridge(this, row);
        row.Subscriptions.Add(() => control.PlaybackInfoChanged += bridge.Playback,
            () => control.PlaybackInfoChanged -= bridge.Playback);
        row.Subscriptions.Add(() => control.MediaPropertiesChanged += bridge.Metadata,
            () => control.MediaPropertiesChanged -= bridge.Metadata);
        row.Subscriptions.Add(() => control.TimelinePropertiesChanged += bridge.Timeline,
            () => control.TimelinePropertiesChanged -= bridge.Timeline);
    }

    private static void Notify(Action callback)
    {
        try { callback(); }
        catch (Exception ex) { Debug.WriteLine($"[Media] Event unavailable: {ex.HResult:X8}"); }
    }

    private sealed class PlayerBridge(NativeSessionDirectory directory, MediaSession session)
    {
        private readonly WeakReference<NativeSessionDirectory> _owner = new(directory);
        private readonly WeakReference<MediaSession> _row = new(session);
        private void Forward(Action<NativeSessionDirectory, MediaSession> action)
        {
            if (_owner.TryGetTarget(out var owner) && !owner._disposed && _row.TryGetTarget(out var row) &&
                row.ControlSession is not null)
                Notify(() => action(owner, row));
        }
        internal void Playback(NativeSession sender, PlaybackInfoChangedEventArgs args) =>
            Forward((owner, row) => owner.OnAnyPlaybackStateChanged?.Invoke(row, sender.GetPlaybackInfo()));
        // The selected reader fetches fresh metadata once; do not race a second read in the callback.
        internal void Metadata(NativeSession sender, MediaPropertiesChangedEventArgs args) =>
            Forward(static (owner, row) => owner.OnAnyMediaPropertyChanged?.Invoke(row));
        internal void Timeline(NativeSession sender, TimelinePropertiesChangedEventArgs args) =>
            Forward((owner, row) => owner.OnAnyTimelinePropertyChanged?.Invoke(row, sender.GetTimelineProperties()));
    }

    public void Dispose()
    {
        lock (_lifecycle) _disposed = true;
        _ = _scans.Request(stop: true);
    }

    private void Release()
    {
        _directoryLinks?.Dispose();
        _directoryLinks = null;
        _duplicateLinks?.Dispose();
        _duplicateLinks = null;
        var sessions = _sessions;
        _sessions = [];
        _controls = [];
        _focused = null;
        WindowsSessionManager = null;
        foreach (var row in sessions) row.Retire();
    }
}
