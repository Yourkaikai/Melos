using System.Runtime.CompilerServices;
using System.Windows.Threading;
using Windows.Media.Control;
using static WindowsMediaController.MediaManager;
using MediaProperties = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionMediaProperties;

namespace AFMediaBar.Classes.Services;

public sealed partial class MediaSessionService
{
    // A replacement session may have the same AUMId as its predecessor.
    private readonly ConditionalWeakTable<MediaSession, SessionMetadataRead<MediaProperties>> _sessionMetadata = new();
    private MediaSession? _snapshotSession;

    private SessionMetadataRead<MediaProperties> GetMetadata(
        MediaSession session, GlobalSystemMediaTransportControlsSession control, bool refresh = false)
    {
        var state = _sessionMetadata.GetValue(session, static _ => new());
        var now = DateTimeOffset.UtcNow;
        // Frequent timeline updates can postpone the Apple fallback timer indefinitely.
        refresh |= IsAppleMusic(session.Id) && _appleSnapshotTimer.IsEnabled && now - state.CompletedAt >= _appleSnapshotTimer.Interval;
        if (state.TryBeginRead(refresh, now, out var revision))
            _ = ReadMetadataAsync(session, control, state, revision, _catalog.ConnectionVersion);
        return state;
    }

    private async Task ReadMetadataAsync(MediaSession session, GlobalSystemMediaTransportControlsSession control,
        SessionMetadataRead<MediaProperties> state, int revision, int connection)
    {
        // Let the menu register its title callback even when Windows fails synchronously.
        await Task.Yield();
        bool StillCurrent() => !_isDisposed && connection == _catalog.ConnectionVersion && MediaSessionGuard.IsUsable(session) &&
            _sessionMetadata.TryGetValue(session, out var current) && ReferenceEquals(current, state);
        MediaProperties? properties = null;
        Exception? failure = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (!StillCurrent()) return;
            if (!state.IsCurrent(revision)) break;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                properties = await control.TryGetMediaPropertiesAsync().AsTask(timeout.Token).WaitAsync(timeout.Token);
                failure = null;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            if (properties is not null || !state.ShouldRetryForTitleReaders(revision, attempt)) break;
            await Task.Delay(SessionMetadataRead<MediaProperties>.RetryDelay);
        }
        if (!StillCurrent()) return;
        var oldTitle = state.Value?.Title;
        if (!state.TryComplete(revision, properties, DateTimeOffset.UtcNow))
        {
            if (GetCurrentControlSession(session) is { } live) GetMetadata(session, live);
            return;
        }

        if (failure is not null) LogRefreshError("metadata", failure);
        if (_selection.SelectedKey == session.Id)
        {
            if (!string.Equals(oldTitle, properties?.Title, StringComparison.Ordinal))
                Interlocked.Exchange(ref _artworkRefreshNeeded, 1);
            ScheduleRefresh();
        }
        else if (oldTitle != properties?.Title) ScheduleSessionsRefresh();
        state.NotifyTitleReaders();
    }

    private void OnAnyMediaPropertyChanged(MediaSession session, MediaProperties _)
    {
        if (_isDisposed || _dispatcher.HasShutdownStarted) return;
        var connection = _catalog.ConnectionVersion;
        _dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_isDisposed || connection != _catalog.ConnectionVersion || !_catalog.IsStarted ||
                (_catalog.TryGetSnapshot(out var sessions) && !sessions.Any(candidate => ReferenceEquals(candidate, session))) ||
                GetCurrentControlSession(session) is not { } control) return;
            // 2.5.6 raises this callback after its own await. Its payload can be older than a
            // callback already delivered for this wrapper. Read the live source after the signal.
            var state = _sessionMetadata.GetValue(session, static _ => new());
            state.Invalidate();
            Interlocked.Exchange(ref _artworkRefreshNeeded, 1);
            GetMetadata(session, control);
        }));
    }

    private string? TryReadSessionTitle(MediaSession session, Action? titlesReady)
    {
        if (session.ControlSession is not { } control) return string.Empty;
        if (_sessionMetadata.TryGetValue(session, out var cached) && cached.Value is { } properties)
        {
            if (cached.IsReading) cached.WaitForTitle(titlesReady);
            return properties.Title?.Trim() ?? string.Empty;
        }
        var state = GetMetadata(session, IsAppleMusic(session.Id) ? _catalog.GetUniqueNativeSession(IsAppleMusic) ?? control : control);
        if (state.HasResult) return state.Value?.Title?.Trim() ?? string.Empty;
        state.WaitForTitle(titlesReady);
        return null;
    }

    /// <summary>
    /// 释放所有非当前选中 SMTC 会话缓存的 WinRT <c>MediaProperties</c>（及其内部跨进程封面流引用），
    /// 防止后台浏览器标签页与非活跃播放器的 COM 对象在面板关闭后长期滞留于 Gen2 堆。
    /// Drops cached WinRT <c>MediaProperties</c> (and their cross-process thumbnail stream references) for non-selected SMTC sessions
    /// so background browser tabs and inactive players do not retain COM RCWs in Gen2 after panels close.
    /// </summary>
    private void PruneInactiveSessionMetadata()
    {
        var active = _snapshotSession;
        SessionMetadataRead<MediaProperties>? activeState = null;
        if (active is not null)
        {
            _sessionMetadata.TryGetValue(active, out activeState);
        }

        _sessionMetadata.Clear();
        if (active is not null && activeState is not null)
        {
            _sessionMetadata.AddOrUpdate(active, activeState);
        }
    }
}

// Dispatcher-owned. Timeline ticks and menu readers share the initial WinRT operation.
// Any number of events during that operation require one subsequent read of the live source.
internal sealed class SessionMetadataRead<T> where T : class
{
    internal static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);
    private int _revision;
    private bool _invalidated;
    private HashSet<Action>? _titleReaders;
    internal DateTimeOffset CompletedAt { get; private set; }
    internal bool HasResult { get; private set; }
    internal T? Value { get; private set; }
    internal bool IsReading { get; private set; }
    internal bool IsCurrent(int revision) => revision == _revision;
    internal bool ShouldRetryForTitleReaders(int revision, int attempt) =>
        attempt == 0 && IsCurrent(revision) && _titleReaders is { Count: > 0 };

    internal void Invalidate()
    {
        _revision++;
        _invalidated = true;
    }

    internal bool TryBeginRead(bool refresh, DateTimeOffset now, out int revision)
    {
        revision = _revision;
        if (IsReading || (!_invalidated && HasResult && (Value is null ? now - CompletedAt < RetryDelay : !refresh)))
            return false;
        _invalidated = false;
        IsReading = true;
        if (Value is null) HasResult = false;
        return true;
    }

    internal bool TryComplete(int revision, T? value, DateTimeOffset now)
    {
        IsReading = false;
        if (revision != _revision) return false;
        Value = value;
        HasResult = true;
        CompletedAt = now;
        return true;
    }

    internal void WaitForTitle(Action? ready)
    {
        if (ready is not null) (_titleReaders ??= []).Add(ready);
    }

    internal void NotifyTitleReaders()
    {
        var readers = _titleReaders;
        _titleReaders = null;
        if (readers is null) return;
        foreach (var reader in readers) reader();
    }
}
