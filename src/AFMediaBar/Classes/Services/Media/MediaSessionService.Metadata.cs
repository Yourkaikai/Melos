using System.Runtime.CompilerServices;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Abstractions;
using Windows.Media.Control;
using MediaProperties = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionMediaProperties;

namespace AFMediaBar.Classes.Services;

public sealed partial class MediaSessionService
{
    // A replacement session may have the same AUMId as its predecessor.
    private readonly ConditionalWeakTable<MediaSession, SessionMetadataRead<MediaProperties>> _sessionMetadata = new();
    private MediaSession? _snapshotSession;

    private SessionMetadataRead<MediaProperties> GetMetadata(
        MediaSession session, GlobalSystemMediaTransportControlsSession control, bool refresh = false, bool titleOnly = false)
    {
        var state = _sessionMetadata.GetValue(session, static _ => new());
        var now = DateTimeOffset.UtcNow;
        // 仅当 Apple Music 真正进入看门狗失活窗口时才强制重读跨进程元数据，健康事件流期间零额外 IPC。
        // Only force a cross-process metadata refresh when Apple Music actually crosses the stalled-feed watchdog window.
        refresh |= IsAppleMusic(session.Id) &&
                   _appleSnapshotTimer.IsEnabled &&
                   (now < state.CompletedAt || now - state.CompletedAt >= _appleSnapshotTimer.Interval) &&
                   ShouldRunAppleWatchdogRefresh(now, _lastAppleNativeEventAt, _appleSnapshotTimer.Interval);
        refresh |= _selection.SelectedKey == session.Id && state.NetEaseRetryDue(now) &&
                   (state.AlternateControl == null || !ReferenceEquals(state.AlternateControl, _observedAlternate));
        if (state.TryBeginRead(refresh, now, out var revision))
            _ = ReadMetadataAsync(session, control, state, revision, _catalog.ConnectionVersion, titleOnly);
        return state;
    }

    private async Task ReadMetadataAsync(MediaSession session, GlobalSystemMediaTransportControlsSession control,
        SessionMetadataRead<MediaProperties> state, int revision, int connection, bool titleOnly)
    {
        try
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
                    // Only the native call (including a possible Apple catalog lookup)
                    // leaves the dispatcher. The title readers and selection stay here.
                    properties = titleOnly
                        ? await Task.Run(() => MediaSessionGuard.ReadNativePropertiesAsync(
                            IsAppleMusic(session.Id) ? _catalog.GetUniqueNativeSession(IsAppleMusic) ?? control : control))
                        : await MediaSessionGuard.ReadNativePropertiesAsync(control);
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
            GlobalSystemMediaTransportControlsSession? alternate = null;
            bool loading = NetEaseMediaProvider.NeedsTrackRecovery(
                session.Id, properties?.Title, properties?.Artist, properties?.AlbumTitle, 0);
            bool selectedRead = _selection.SelectedKey == session.Id;
            if (loading && state.IsCurrent(revision))
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(properties?.Title))
                        loading = await HasNoTrackClockAsync(control);
                    if (!StillCurrent()) return;
                    selectedRead = loading && state.IsCurrent(revision) && _selection.SelectedKey == session.Id;
                    if (selectedRead && await _catalog.ReadPlayingNetEaseTrackAsync(session.Id, control) is { } match)
                    {
                        alternate = match.Session;
                        properties = match.Properties;
                    }
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                if (!StillCurrent()) return;
            }
            // MyPlayerGO also reports videos as Music. Classify before we expose a title
            // to session selection, cover lookup, lyrics or the manual source menu.
            bool mixedPlayer = MyPlayerGoAudio.IsSource(session.Id);
            bool excluded = false;
            if (mixedPlayer && properties is not null && state.IsCurrent(revision))
            {
                try
                {
                    var type = control.GetPlaybackInfo()?.PlaybackType;
                    excluded = type is Windows.Media.MediaPlaybackType.Video or Windows.Media.MediaPlaybackType.Image ||
                        properties.PlaybackType is Windows.Media.MediaPlaybackType.Video or Windows.Media.MediaPlaybackType.Image;
                    if (!excluded && !await MyPlayerGoAudio.IsMusicAsync(session.Id, properties.PlaybackType ?? type,
                            properties.Title, properties.Artist, properties.AlbumTitle))
                        properties = null;
                }
                catch (Exception ex)
                {
                    properties = null;
                    failure = ex;
                }
                if (!StillCurrent()) return;
            }
            var oldTitle = state.Value?.Title;
            var oldArtist = state.Value?.Artist;
            var oldAlbum = state.Value?.AlbumTitle;
            var completedAt = DateTimeOffset.UtcNow;
            if (!state.TryComplete(revision, properties, completedAt, excluded))
            {
                if (GetCurrentControlSession(session) is { } live) GetMetadata(session, live);
                return;
            }
            state.NoteNetEaseRead(loading, alternate, selectedRead);
            if (state.PendingNetEaseTrack && selectedRead && _selection.SelectedKey == session.Id && state.NetEaseRetryDelay is { } delay)
                _ = RetryLoadingAsync(delay);
            async Task RetryLoadingAsync(TimeSpan wait)
            {
                await Task.Delay(wait);
                if (StillCurrent() && state.IsCurrent(revision) && _selection.SelectedKey == session.Id &&
                    GetCurrentControlSession(session) is { } live)
                    GetMetadata(session, live, refresh: true);
            }

            if (properties is not null && IsAppleMusic(session.Id))
                _lastAppleNativeEventAt = completedAt;

            if (failure is not null) LogRefreshError("metadata", failure);
            if (mixedPlayer)
            {
                if (excluded && _selection.SelectedKey == session.Id && ReferenceEquals(_snapshotSession, session))
                {
                    _selection.ClearSelection();
                    _snapshotBuilder.ResetSelectedLyrics();
                }
                if (!excluded && properties is null && state.AllowMixedRetry())
                    _ = RetryMixedAsync();
                async Task RetryMixedAsync()
                {
                    await Task.Delay(SessionMetadataRead<MediaProperties>.RetryDelay);
                    if (StillCurrent() && state.IsCurrent(revision) && _pruneLevel < MemoryPruneLevel.DisplayOff &&
                        GetCurrentControlSession(session) is { } live)
                        GetMetadata(session, live, refresh: true);
                }
                ScheduleSessionsRefresh(refreshArtwork: !excluded);
            }
            else
            {
                RefreshAfterMetadata(session, titleOnly, (oldTitle, oldArtist, oldAlbum),
                    (properties?.Title, properties?.Artist, properties?.AlbumTitle),
                    properties?.Thumbnail is not null);
            }
            state.NotifyTitleReaders();
        }
        catch (Exception ex) { LogRefreshError("metadata", ex); }
        finally { state.AbandonRead(revision); }
    }

    private void RefreshAfterMetadata(MediaSession session, bool titleOnly,
        (string? Title, string? Artist, string? Album) previous,
        (string? Title, string? Artist, string? Album) current, bool hasThumbnail)
    {
        // A session the menu asked about can become the active source during the read.
        if (_selection.SelectedKey == session.Id)
        {
            if (ShouldRefreshArtworkAfterMetadata(session.Id, previous, current, _lastSnapshot.Artwork is not null, hasThumbnail))
                Interlocked.Exchange(ref _artworkRefreshNeeded, 1);
            ScheduleRefresh();
        }
        else if (previous.Title != current.Title)
        {
            // A first menu lookup is not a playback or selection event. A real
            // media change invalidates this read and still triggers normal selection.
            if (!titleOnly) ScheduleSessionsRefresh(refreshArtwork: false);
            else if (_catalog.TryGetSnapshot(out var sessions) && sessions.Any(s => ReferenceEquals(s, session)))
                PublishCachedSessions(FilterSessions(sessions));
        }
    }

    internal static bool ShouldRefreshArtworkAfterMetadata(string sourceId,
        (string? Title, string? Artist, string? Album) previous,
        (string? Title, string? Artist, string? Album) current, bool hasArtwork, bool hasThumbnail = false) =>
        // BUG-566 / BUG-677 / BUG-725: players, browsers and web PWAs can publish the new title
        // with a stale cover or browser icon first, then deliver the real cover via a thumbnail-only
        // MediaPropertiesChanged. This runs on metadata reads (never timeline ticks), and identical
        // thumbnails hit ArtworkLoader's SHA-256 cache without re-decoding or churning snapshots.
        IsAppleMusic(sourceId) || hasThumbnail || previous.Title is null || previous != current || !hasArtwork;

    private static Task<bool> HasNoTrackClockAsync(GlobalSystemMediaTransportControlsSession control) =>
        Task.Run(() =>
        {
            var timeline = control.GetTimelineProperties();
            return timeline == null || timeline.EndTime <= timeline.StartTime;
        });

    // The wrapper can keep listening to the loading shell. Subscribe only to
    // the selected alternate stream, and route changes through the same
    // coalesced, revision-checked read used for normal Windows notifications.
    private GlobalSystemMediaTransportControlsSession? _observedAlternate;
    private void ObserveAlternateTrack(GlobalSystemMediaTransportControlsSession? next)
    {
        if (ReferenceEquals(next, _observedAlternate)) return;
        var previous = _observedAlternate;
        _observedAlternate = null;
        if (previous != null)
        {
            try { previous.MediaPropertiesChanged -= OnAlternateTrackChanged; }
            catch (Exception ex) { LogRefreshError("detach-alternate", ex); }
            try { previous.TimelinePropertiesChanged -= OnAlternateClockChanged; }
            catch (Exception ex) { LogRefreshError("detach-alternate-clock", ex); }
            try { previous.PlaybackInfoChanged -= OnAlternatePlaybackChanged; }
            catch (Exception ex) { LogRefreshError("detach-alternate-playback", ex); }
        }
        if (next == null || _isDisposed) return;
        _observedAlternate = next;
        try
        {
            next.MediaPropertiesChanged += OnAlternateTrackChanged;
            next.TimelinePropertiesChanged += OnAlternateClockChanged;
            next.PlaybackInfoChanged += OnAlternatePlaybackChanged;
        }
        catch (Exception ex)
        {
            ObserveAlternateTrack(null);
            LogRefreshError("attach-alternate", ex);
        }
    }

    private void OnAlternateTrackChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        if (ReferenceEquals(sender, _observedAlternate) && _snapshotSession is { } session)
            QueueMediaChange(session);
    }

    private void OnAlternateClockChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
    {
        if (ReferenceEquals(sender, _observedAlternate)) ScheduleRefresh();
    }

    private void OnAlternatePlaybackChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
    {
        if (ReferenceEquals(sender, _observedAlternate)) ScheduleRefresh();
    }

    private void OnAnyMediaPropertyChanged(MediaSession session)
    {
        QueueMediaChange(session);
        if (!ReferenceEquals(session, _snapshotSession)) NotifyNetEaseTrackAvailable(session);
    }

    // A sibling can start after the finite retry schedule has ended. Re-read
    // the selected wrapper instead of applying an unverified event payload.
    private void NotifyNetEaseTrackAvailable(MediaSession signal)
    {
        if (_snapshotSession is not { } selected || !NetEaseTransport.IsSource(selected.Id) ||
            !string.Equals(selected.Id, signal.Id, StringComparison.OrdinalIgnoreCase) ||
            !_sessionMetadata.TryGetValue(selected, out var state) || !state.PendingNetEaseTrack) return;
        QueueMediaChange(selected);
    }

    private void QueueMediaChange(MediaSession session)
    {
        if (_isDisposed || _dispatcher.HasShutdownStarted) return;
        NotifyYouTubeWebBrowserActivity(session, metadataChanged: true);
        var connection = _catalog.ConnectionVersion;
        var signal = _sessionMetadata.GetValue(session, static _ => new());
        if (!signal.TryQueueSignal(connection)) return;
        _dispatcher.BeginInvoke(MediaRefreshPriority, new Action(() =>
        {
            // Clear before reading so an event during the read can still supersede it.
            signal.DequeueSignal(connection);
            if (_isDisposed || connection != _catalog.ConnectionVersion || !_catalog.IsStarted ||
                !MediaSourceFilterPolicy.IsAllowed(MediaSessionGuard.GetSourceId(session), SettingsManager.Current.SmtcSourceFilter) ||
                (_catalog.TryGetSnapshot(out var sessions) && !sessions.Any(candidate => ReferenceEquals(candidate, session))) ||
                GetCurrentControlSession(session) is not { } control) return;
            // 2.5.6 raises this callback after its own await. Its payload can be older than a
            // callback already delivered for this wrapper. Read the live source after the signal.
            var state = _sessionMetadata.GetValue(session, static _ => new());
            state.Invalidate();
            if (_qqPlayback.GetFreshControlSession(session) is not null)
            {
                _qqPlayback.InvalidateMetadata();
                OnQQNativeStateChanged();
            }
            GetMetadata(session, control);
        }));
    }

    private string? TryReadSessionTitle(MediaSession session, Action? titlesReady)
    {
        if (session.ControlSession is not { } control) return string.Empty;
        if (_sessionMetadata.TryGetValue(session, out var cached) && cached.Value is { } properties)
        {
            if (cached.IsReading) cached.WaitForTitle(titlesReady);
            return cached.PendingNetEaseTrack ? string.Empty : properties.Title?.Trim() ?? string.Empty;
        }
        var state = GetMetadata(session, control, titleOnly: true);
        if (state.HasResult) return state.PendingNetEaseTrack ? string.Empty : state.Value?.Title?.Trim() ?? string.Empty;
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

// Except for the signal flag, this state belongs to the dispatcher.
// Timeline ticks and menu readers share the initial WinRT operation.
// Any number of events during that operation require one subsequent read of the live source.
internal sealed class SessionMetadataRead<T> where T : class
{
    internal static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);
    private int _queuedConnection = -1;
    internal bool TryQueueSignal(int connection) => Interlocked.Exchange(ref _queuedConnection, connection) != connection;
    internal void DequeueSignal(int connection) => Interlocked.CompareExchange(ref _queuedConnection, -1, connection);

    private int _revision;
    private int _activeRevision;
    private bool _invalidated;
    private HashSet<Action>? _titleReaders;
    internal DateTimeOffset CompletedAt { get; private set; }
    internal bool HasResult { get; private set; }
    internal T? Value { get; private set; }
    internal bool IsReading { get; private set; }

    // Recovery belongs to this wrapper, not the account or source id. Stop
    // scheduling after three retries. Later timeline events can still recover.
    private int _loadingReads;
    internal GlobalSystemMediaTransportControlsSession? AlternateControl { get; private set; }
    private bool _needsSelectedRead;
    internal bool PendingNetEaseTrack => _loadingReads > 0 && AlternateControl == null;
    internal TimeSpan? NetEaseRetryDelay => _loadingReads switch
    {
        1 => TimeSpan.FromMilliseconds(750),
        2 => TimeSpan.FromSeconds(2),
        3 => TimeSpan.FromSeconds(5),
        _ => null
    };

    internal bool NetEaseRetryDue(DateTimeOffset now) => _needsSelectedRead || _loadingReads > 0 &&
        (now < CompletedAt || now - CompletedAt >= (AlternateControl != null ? TimeSpan.FromSeconds(4) :
            NetEaseRetryDelay ?? TimeSpan.FromSeconds(15)));

    internal void NoteNetEaseRead(bool loading, GlobalSystemMediaTransportControlsSession? alternate, bool selectedRead = true)
    {
        AlternateControl = alternate;
        // A title read for the source menu cannot spend the selected player's
        // recovery budget or leave the user waiting for an unrelated event.
        bool startRecovery = _needsSelectedRead || !selectedRead || alternate != null || _loadingReads == 0;
        _needsSelectedRead = loading && !selectedRead;
        _loadingReads = !loading ? 0 : startRecovery ? 1 : Math.Min(4, _loadingReads + 1);
    }
    internal int Revision => _revision;
    internal bool IsCurrent(int revision) => revision == _revision;
    internal bool ShouldRetryForTitleReaders(int revision, int attempt) =>
        attempt == 0 && IsCurrent(revision) && _titleReaders is { Count: > 0 };

    internal void Invalidate()
    {
        _revision++;
        _mixedAttempts = 0;
        _invalidated = true;
    }

    // A classified video is not a failed read. Reconsider it only on a new signal.
    private bool _excluded;
    private int _mixedAttempts;
    internal bool AllowMixedRetry() => ++_mixedAttempts <= 3;

    internal bool TryBeginRead(bool refresh, DateTimeOffset now, out int revision)
    {
        revision = _revision;
        if (IsReading || (!_invalidated && HasResult &&
            (_excluded || (Value is null && !PendingNetEaseTrack ? now >= CompletedAt && now - CompletedAt < RetryDelay : !refresh))))
            return false;
        revision = _activeRevision = ++_revision;
        _invalidated = false;
        IsReading = true;
        if (Value is null) HasResult = false;
        return true;
    }

    internal bool TryComplete(int revision, T? value, DateTimeOffset now, bool excluded = false)
    {
        IsReading = false;
        if (revision != _revision) return false;
        _excluded = excluded;
        if (value is not null) _mixedAttempts = 0;
        Value = excluded ? null : value;
        HasResult = true;
        CompletedAt = now;
        return true;
    }

    // A track event or a newer menu lookup may finish while a native watchdog read is pending.
    internal bool SeedFromExternalRead(T value, DateTimeOffset now, int revision, bool thumbnailOnly = false)
    {
        if (IsReading || !IsCurrent(revision))
            return false;
        _invalidated = false;
        // A late thumbnail must not sever a verified alternate CloudMusic session.
        if (!thumbnailOnly) NoteNetEaseRead(false, null);
        Value = value;
        HasResult = true;
        CompletedAt = now;
        return true;
    }

    internal void WaitForTitle(Action? ready)
    {
        if (ready is not null) (_titleReaders ??= []).Add(ready);
    }

    internal void AbandonRead(int revision)
    {
        if (_activeRevision != revision) return;
        IsReading = false;
        _titleReaders = null;
    }

    internal void NotifyTitleReaders()
    {
        var readers = _titleReaders;
        _titleReaders = null;
        if (readers is null) return;
        foreach (var reader in readers) reader();
    }
}
