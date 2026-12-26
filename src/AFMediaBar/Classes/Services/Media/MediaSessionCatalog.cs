using System.Diagnostics;
using System.Threading;
using System.Windows.Threading;
using Windows.Media.Control;
using WindowsMediaController;
using static WindowsMediaController.MediaManager;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 管理 SMTC 媒体会话生命周期，并将第三方动态集合复制为稳定快照。
/// Owns the SMTC session lifecycle and copies the third-party dynamic collection into stable snapshots.
/// </summary>
public sealed class MediaSessionCatalog : IDisposable
{
    private const int SnapshotRetryCount = 4;
    private readonly object _nativeSessionCacheLock = new();
    private readonly Dictionary<Func<string?, bool>, GlobalSystemMediaTransportControlsSession?> _uniqueNativeSessionCache = new();
    private int _nativeSessionCacheVersion;
    private MediaManager? _mediaManager;
    private Task _connection = Task.CompletedTask;
    private int _connectionVersion;
    private DateTimeOffset _lastRecoveryAt;
    private bool _isDisposed;

    public bool IsStarted => _mediaManager?.IsStarted == true;
    internal bool SystemMediaServiceDisabled { get; private set; }
    internal int ConnectionVersion => _connectionVersion;
    internal event Action? ConnectionChanging;
    internal event Action? ConnectionChanged;

    public event Action<MediaSession, GlobalSystemMediaTransportControlsSessionMediaProperties>? AnyMediaPropertyChanged;
    public event Action<MediaSession, GlobalSystemMediaTransportControlsSessionPlaybackInfo>? AnyPlaybackStateChanged;
    public event Action<MediaSession>? AnySessionOpened;
    public event Action<MediaSession>? AnySessionClosed;
    public event Action<MediaSession>? FocusedSessionChanged;
    public event Action<MediaSession, GlobalSystemMediaTransportControlsSessionTimelineProperties>? AnyTimelinePropertyChanged;

    /// <summary>
    /// 尝试从"同 AUMId 会话被替换"中恢复。
    ///
    /// 第三方目录按 <c>SourceAppUserModelId</c> 键控会话：QQ 音乐"选中片段播放"这类销毁并重建会话的
    /// 行为会被重扫误判为"键已存在"，旧包装（<c>ControlSession</c> 已失效）被留下且**不发出任何事件**，
    /// 应用从此读到冻结值、命令发进死对象。这里在"调用方观察到选中会话读不出媒体属性"时探测：包装仍
    /// 持有会话、且系统会话管理器里仍挂着同一 AUMId 的活会话，即确认替换成立，整体重建底层目录——
    /// 换用新目录后重新读取列表、时间轴与曲目，应用按原 AUMId 接上。
    /// Attempts to recover from a session replaced under the same AUMId.
    ///
    /// The third-party catalog keys sessions by <c>SourceAppUserModelId</c>: re-creating a session — what QQ
    /// Music's "play a selected segment" does — is mistaken by the rescan for "key already known", leaving the
    /// old wrapper (dead ControlSession) in place **without firing any event**, so the app reads frozen values
    /// and sends commands into a dead object. When the caller observes the selected session failing to read its
    /// media properties, this probes: the wrapper still holds a session and the system session manager still
    /// lists a live one under the same AUMId, which confirms the replacement and rebuilds the underlying
    /// catalog. Consumers read the new directory and its initial metadata under the same AUMId.
    /// </summary>
    /// <param name="staleSession">读不出媒体属性的选中会话。/ The selected session whose media properties failed to read.</param>
    /// <returns>是否请求了重建。/ Whether a rebuild was requested.</returns>
    public bool TryRecoverReplacedSession(MediaSession staleSession, bool listedByFreshManager = false)
    {
        var manager = _mediaManager;
        if (_isDisposed || staleSession is null || manager is null ||
            !TryGetSnapshot(out var sessions) || !sessions.Contains(staleSession))
        {
            return false;
        }

        var now = DateTimeOffset.UtcNow;

        // 探测系统会话管理器：抛异常或读不到都按"未列出"处理——保守路线只放过常规关闭流程，不重建。
        // Probe the system session manager: an exception or an empty read counts as "not listed" — the
        // conservative path leaves ordinary close flows alone instead of rebuilding.
        bool isListedByManager;
        try
        {
            isListedByManager = listedByFreshManager || manager.WindowsSessionManager?.GetSessions()?.Any(session => string.Equals(
                    MediaSessionGuard.SourceId(session),
                    staleSession.Id,
                    StringComparison.Ordinal)) == true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[MediaSessionCatalog] Failed to probe sessions for recovery: {ex.Message}");
            return false;
        }

        if (!MediaSessionRecoveryPolicy.ShouldRebuild(
                MediaSessionGuard.IsUsable(staleSession),
                isListedByManager,
                now,
                _lastRecoveryAt,
                MediaSessionRecoveryPolicy.MinimumInterval))
        {
            return false;
        }

        _lastRecoveryAt = now;
        InvalidateNativeSessionCache();
        _ = ReconnectAsync();
        return true;
    }

    /// <summary>
    /// Request a fresh Windows directory and fresh session wrappers, even for existing AUMIds.
    /// Lifecycle calls run on the UI dispatcher. A newer request during acquisition supersedes
    /// that acquisition (Explorer may have restarted while RequestAsync was in flight).
    /// </summary>
    internal Task ReconnectAsync()
    {
        if (_isDisposed) return Task.CompletedTask;
        InvalidateNativeSessionCache();
        _connectionVersion++;
        if (_connection.IsCompleted)
            _connection = ConnectAsync();
        return _connection;
    }

    private async Task ConnectAsync()
    {
        // Return the shared task before any synchronous completion can raise a catalog event.
        await Task.Yield();
        while (!_isDisposed)
        {
            var version = _connectionVersion;
            ReleaseManager(Interlocked.Exchange(ref _mediaManager, null));
            ConnectionChanging?.Invoke();
            if (_isDisposed) return;
            var manager = new MediaManager();
            bool serviceDisabled = false;
            try
            {
                await manager.StartAsync();
                if (_isDisposed || version != _connectionVersion) continue;

                _mediaManager = manager;
                AttachMediaManager(manager);
                // 2.5.6 enumerates before subscribing to Windows' directory events. Rescan once
                // after subscription and explicitly refresh consumers even for an empty directory.
                manager.ForceUpdate();
                if (!manager.IsStarted || manager.WindowsSessionManager is null)
                    serviceDisabled = IsServiceDisabled(null, ReadServiceStart());
                _lastRecoveryAt = DateTimeOffset.UtcNow;
            }
            catch (Exception ex)
            {
                _mediaManager = null;
                serviceDisabled = IsServiceDisabled(ex, ReadServiceStart());
                AppLogService.Current?.Warn("Media", $"无法连接 Windows 媒体会话 (0x{ex.HResult:X8}, disabled={serviceDisabled})：{ex.Message}");
            }
            finally
            {
                if (!ReferenceEquals(_mediaManager, manager)) ReleaseManager(manager);
            }

            if (!_isDisposed && version == _connectionVersion)
            {
                SystemMediaServiceDisabled = serviceDisabled;
                ConnectionChanged?.Invoke();
                if (version == _connectionVersion) return;
            }
        }
    }

    // Only read the per-user service template after a failed connection. An empty
    // but healthy session list, paused playback and access denied are not evidence.
    private static int? ReadServiceStart()
    {
        try
        {
            return Microsoft.Win32.Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\NPSMSvc", "Start", null) as int?;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return null;
        }
    }

    internal static bool IsServiceDisabled(Exception? error, int? start)
    {
        if (start == 4) return true;
        for (var ex = error; ex is not null; ex = ex.InnerException)
        {
            if (ex.HResult == unchecked((int)0x80070422) ||
                ex is System.ComponentModel.Win32Exception { NativeErrorCode: 1058 }) return true;
        }
        return false;
    }

    private void AttachMediaManager(MediaManager mediaManager)
    {
        if (mediaManager.WindowsSessionManager is { } native)
            native.SessionsChanged += OnNativeSessionsChanged;
        mediaManager.OnAnyMediaPropertyChanged += OnAnyMediaPropertyChanged;
        mediaManager.OnAnyPlaybackStateChanged += OnAnyPlaybackStateChanged;
        mediaManager.OnAnySessionOpened += OnAnySessionOpened;
        mediaManager.OnAnySessionClosed += OnAnySessionClosed;
        mediaManager.OnFocusedSessionChanged += OnFocusedSessionChanged;
        mediaManager.OnAnyTimelinePropertyChanged += OnAnyTimelinePropertyChanged;
    }

    /// <summary>
    /// 返回当前动态会话集合的稳定数组快照，并剔除已被第三方库关闭的会话；目录尚未就绪时返回 <see langword="false"/>。
    /// 字典由 WinRT 事件线程改写而本方法在 UI 线程读取，因此剔除只能缩小竞态窗口，消费者仍须通过
    /// <see cref="MediaSessionGuard"/> 判定可用性。
    /// Returns a stable array snapshot of the dynamic session collection with sessions already closed by the third-party
    /// library removed, or <see langword="false"/> while the catalog is unavailable. The dictionary is mutated on WinRT event
    /// threads while this method reads it on the UI thread, so filtering only narrows the race window and consumers must
    /// still check usability through <see cref="MediaSessionGuard"/>.
    /// </summary>
    public bool TryGetSnapshot(out MediaSession[] sessions)
    {
        var manager = _mediaManager;
        if (manager is null)
        {
            sessions = [];
            return false;
        }

        for (var attempt = 0; attempt < SnapshotRetryCount; attempt++)
        {
            try
            {
                sessions = manager.CurrentMediaSessions.Values
                    .Where(MediaSessionGuard.IsUsable)
                    .ToArray();
                return true;
            }
            catch (InvalidOperationException)
            {
                if (attempt + 1 < SnapshotRetryCount)
                {
                    Thread.Yield();
                }
            }
        }

        sessions = Array.Empty<MediaSession>();
        Debug.WriteLine("[MediaSessionCatalog] Failed to copy CurrentMediaSessions after retries.");
        return false;
    }

    /// <summary>
    /// 获取当前由 Windows 判定为焦点的媒体会话，底层目录异常时返回空值。
    /// Gets the media session currently focused by Windows, returning null if the underlying catalog is unavailable.
    /// </summary>
    public MediaSession? GetFocusedSession()
    {
        try
        {
            return _mediaManager?.GetFocusedSession();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"[MediaSessionCatalog] Failed to get focused session: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 请求底层媒体管理器立即重新枚举会话。
    /// Requests an immediate session enumeration from the underlying media manager.
    /// </summary>
    public void ForceUpdate()
    {
        InvalidateNativeSessionCache();
        _mediaManager?.ForceUpdate();
    }

    // BUG-633. A tab can disappear between GetSessions and reading its AUMID.
    // Read the id once per session and keep the later, still valid tabs.
    internal static IEnumerable<(T Session, string Id, string Family)> BrowserSessions<T>(
        IEnumerable<T> sessions, Func<T, string?> sourceId)
    {
        foreach (var session in sessions)
        {
            string? id;
            try { id = sourceId(session); }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
            { continue; }
            if (id is not null && MediaSourceKindPolicy.GetBrowserFamily(id) is { } family)
                yield return (session, id, family);
        }
    }

    // The dedicated YouTube Music path uses browser playback only as a discovery hint
    // and reads properties on demand only to verify matching YouTube Music web tracks.
    internal HashSet<string> GetPlayingBrowserFamilies()
    {
        var families = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (_mediaManager?.WindowsSessionManager?.GetSessions() is not { } sessions) return families;
            foreach (var (session, _, family) in BrowserSessions(sessions, static s => s.SourceAppUserModelId))
            {
                if (!YouTubeMusicFavorite.WebBrowsers.Contains(family, StringComparer.OrdinalIgnoreCase)) continue;
                try
                {
                    if (session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                        families.Add(family);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        return families;
    }

    /// <summary>
    /// 使用现有的长生命周期 SMTC 管理器按需读取指定浏览器家族的实时会话元数据与缩略图引用（绝不调用 RequestAsync，遵守 RULE-01）。
    /// Reads live SMTC metadata and thumbnail references for a browser family through the existing long-lived session manager
    /// (never calling RequestAsync, complying with RULE-01).
    /// </summary>
    internal async Task<IReadOnlyList<BrowserSmtcSnapshot>> ReadBrowserSmtcSessionsAsync(
        string browserFamily,
        CancellationToken cancellationToken)
    {
        // The caller can be polling on the UI dispatcher. GetSessions and
        // GetPlaybackInfo are synchronous even though the metadata read isn't.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        cancellationToken.ThrowIfCancellationRequested();
        if (_isDisposed || string.IsNullOrWhiteSpace(browserFamily))
            return Array.Empty<BrowserSmtcSnapshot>();

        IReadOnlyList<GlobalSystemMediaTransportControlsSession>? nativeSessions;
        try
        {
            nativeSessions = _mediaManager?.WindowsSessionManager?.GetSessions();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return Array.Empty<BrowserSmtcSnapshot>();
        }

        if (nativeSessions is null || nativeSessions.Count == 0)
            return Array.Empty<BrowserSmtcSnapshot>();

        var results = new List<BrowserSmtcSnapshot>();
        foreach (var (session, id, family) in BrowserSessions(nativeSessions, static s => s.SourceAppUserModelId))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.Equals(family, browserFamily, StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                var playback = session.GetPlaybackInfo();
                var timeline = session.GetTimelineProperties();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                var properties = await MediaSessionGuard.WaitForReadAsync(session.TryGetMediaPropertiesAsync(), timeout.Token)
                    .ConfigureAwait(false);
                var duration = timeline is null ? 0 : MediaSessionGuard.Duration(timeline.StartTime, timeline.EndTime);
                var position = timeline is null
                    ? 0
                    : MediaSessionGuard.Position(timeline.Position, timeline.StartTime, duration);
                results.Add(new BrowserSmtcSnapshot(
                    id,
                    properties?.Title?.Trim() ?? string.Empty,
                    properties?.Artist?.Trim() ?? string.Empty,
                    properties?.AlbumTitle?.Trim() ?? string.Empty,
                    playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                    position,
                    duration,
                    timeline?.LastUpdatedTime ?? default,
                    properties?.Thumbnail));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException or TimeoutException or OperationCanceledException)
            {
                // Transient browser SMTC close or read timeout; skip this session safely.
            }

            if (results.Count >= 4)
                break;
        }

        return results;
    }

    // WindowsMediaController indexes by AUMID, but NetEase can publish both
    // a CEF placeholder and a music session under the exact same identifier.
    internal async Task<(GlobalSystemMediaTransportControlsSession Session,
        GlobalSystemMediaTransportControlsSessionMediaProperties Properties)?> ReadPlayingNetEaseTrackAsync(
        string sourceId, GlobalSystemMediaTransportControlsSession shell)
    {
        if (_isDisposed || !NetEaseTransport.IsSource(sourceId)) return null;
        var manager = _mediaManager?.WindowsSessionManager;
        if (manager == null) return null;
        return await Task.Run(() => ReadSinglePlayingTrackAsync(
            manager.GetSessions(), shell, sourceId,
            static session => session.SourceAppUserModelId,
            static session => session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
            static async session =>
            {
                var properties = await MediaSessionGuard.ReadNativePropertiesAsync(session).ConfigureAwait(false);
                if (properties == null || string.IsNullOrWhiteSpace(properties.Title)) return null;
                if (NetEaseMediaProvider.IsLoadingShell(session.SourceAppUserModelId,
                        properties.Title, properties.Artist, properties.AlbumTitle, 0))
                {
                    var timeline = session.GetTimelineProperties();
                    if (timeline == null || timeline.EndTime <= timeline.StartTime) return null;
                }
                return properties;
            }));
    }

    // Read only matching streams. A paused/disappearing stream during the
    // asynchronous read, or two plausible tracks, cannot establish ownership.
    internal static async Task<(T Session, TTrack Properties)?> ReadSinglePlayingTrackAsync<T, TTrack>(
        IEnumerable<T> sessions, T shell, string sourceId, Func<T, string?> source,
        Func<T, bool> playing, Func<T, Task<TTrack?>> readTrack) where T : class where TTrack : class
    {
        (T Session, TTrack Properties)? match = null;
        foreach (var candidate in sessions)
        {
            try
            {
                if (ReferenceEquals(candidate, shell) ||
                    !string.Equals(sourceId, source(candidate), StringComparison.OrdinalIgnoreCase) || !playing(candidate))
                    continue;
                var properties = await readTrack(candidate).ConfigureAwait(false);
                if (properties == null || !playing(candidate)) continue;
                if (match.HasValue) return null;
                match = (candidate, properties);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                // A CEF session can disappear while Windows enumerates the player.
            }
        }
        return match;
    }

    private void OnNativeSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args) =>
        InvalidateNativeSessionCache();

    internal void InvalidateNativeSessionCache()
    {
        lock (_nativeSessionCacheLock)
        {
            _nativeSessionCacheVersion++;
            _uniqueNativeSessionCache.Clear();
        }
    }

    internal bool HasUniqueNativeSession(Func<string?, bool> belongsToPlayer) =>
        GetUniqueNativeSession(belongsToPlayer) is not null;

    internal GlobalSystemMediaTransportControlsSession? GetUniqueNativeSession(Func<string?, bool> belongsToPlayer)
    {
        int observedVersion;
        lock (_nativeSessionCacheLock)
        {
            if (_uniqueNativeSessionCache.TryGetValue(belongsToPlayer, out var cached))
                return cached;
            observedVersion = _nativeSessionCacheVersion;
        }

        try
        {
            if (_mediaManager?.WindowsSessionManager?.GetSessions() is not { } sessions) return null;
            GlobalSystemMediaTransportControlsSession? match = null;
            foreach (var session in sessions)
            {
                if (MediaSessionGuard.SourceId(session) is not { } id || !belongsToPlayer(id)) continue;
                if (match is not null)
                {
                    match = null;
                    break;
                }
                match = session;
            }
            lock (_nativeSessionCacheLock)
            {
                if (_nativeSessionCacheVersion == observedVersion && !_isDisposed &&
                    belongsToPlayer.Target is null && _uniqueNativeSessionCache.Count < 16)
                {
                    _uniqueNativeSessionCache[belongsToPlayer] = match;
                }
            }
            return match;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            InvalidateNativeSessionCache();
            return null;
        }
    }

    /// <summary>
    /// 幂等解除底层媒体管理器事件并释放会话目录。
    /// Idempotently detaches media-manager events and disposes the session catalog.
    /// </summary>
    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        InvalidateNativeSessionCache();
        ReleaseManager(Interlocked.Exchange(ref _mediaManager, null));
    }

    private void ReleaseManager(MediaManager? manager)
    {
        InvalidateNativeSessionCache();
        if (manager is null) return;
        try
        {
            if (manager.WindowsSessionManager is { } native)
                native.SessionsChanged -= OnNativeSessionsChanged;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { }
        manager.OnAnyMediaPropertyChanged -= OnAnyMediaPropertyChanged;
        manager.OnAnyPlaybackStateChanged -= OnAnyPlaybackStateChanged;
        manager.OnAnySessionOpened -= OnAnySessionOpened;
        manager.OnAnySessionClosed -= OnAnySessionClosed;
        manager.OnFocusedSessionChanged -= OnFocusedSessionChanged;
        manager.OnAnyTimelinePropertyChanged -= OnAnyTimelinePropertyChanged;
        // 2.5.6 Dispose unconditionally dereferences WindowsSessionManager. RequestAsync
        // can fail before it exists, in which case no native subscriptions were installed.
        if (manager.WindowsSessionManager is null) return;
        try
        {
            manager.Dispose();
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Warn("Media", $"释放 Windows 媒体会话时出错：{ex.Message}");
        }
    }

    private void OnAnyMediaPropertyChanged(
        MediaSession session,
        GlobalSystemMediaTransportControlsSessionMediaProperties properties) =>
        AnyMediaPropertyChanged?.Invoke(session, properties);

    private void OnAnyPlaybackStateChanged(
        MediaSession session,
        GlobalSystemMediaTransportControlsSessionPlaybackInfo playbackInfo) =>
        AnyPlaybackStateChanged?.Invoke(session, playbackInfo);

    private void OnAnySessionOpened(MediaSession session)
    {
        InvalidateNativeSessionCache();
        AnySessionOpened?.Invoke(session);
    }

    private void OnAnySessionClosed(MediaSession session)
    {
        InvalidateNativeSessionCache();
        AnySessionClosed?.Invoke(session);
    }

    private void OnFocusedSessionChanged(MediaSession session) => FocusedSessionChanged?.Invoke(session);

    private void OnAnyTimelinePropertyChanged(
        MediaSession session,
        GlobalSystemMediaTransportControlsSessionTimelineProperties timelineProperties) =>
        AnyTimelinePropertyChanged?.Invoke(session, timelineProperties);
}

// BUG-633. A slow browser must not hold the taskbar dispatcher. Re-evaluate
// selection on completion, without storing an old list of eligible sessions.
internal sealed class BrowserPlaybackProbe : IDisposable
{
    private sealed record Hint(int Activity, int Connection, IReadOnlySet<string> Playing);
    private readonly PlayerPresenceProbe<Hint> _probe;
    private readonly Func<int> _connection;
    private readonly Action _refresh;
    private int _activity;

    internal BrowserPlaybackProbe(Dispatcher dispatcher, Func<int> connection,
        Func<IReadOnlySet<string>> scan, Action refresh)
    {
        _connection = connection;
        _refresh = refresh;
        // A browser's start event can be its last event. Accept a late hint:
        // it can only start a fresh document check, never publish a song.
        // One outstanding worker, no wait on the dispatcher and no retry timer.
        _probe = new(dispatcher, () => new Hint(Volatile.Read(ref _activity), connection(), scan()),
            Timeout.InfiniteTimeSpan);
    }

    internal void Invalidate() => Interlocked.Increment(ref _activity);
    private bool IsCurrent(Hint hint) =>
        hint.Activity == Volatile.Read(ref _activity) && hint.Connection == _connection();

    internal IReadOnlySet<string>? Read() => _probe.Read(Ready, IsCurrent)?.Playing;

    private void Ready()
    {
        // No follow-up session enumeration for the common case of a silent browser.
        if (_probe.Read(null) is { } hint && (!IsCurrent(hint) || hint.Playing.Count > 0))
            _refresh();
    }

    public void Dispose() => _probe.Dispose();
}
