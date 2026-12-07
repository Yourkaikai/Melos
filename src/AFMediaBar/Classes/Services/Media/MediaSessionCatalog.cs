using System.Diagnostics;
using System.Threading;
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
    private MediaManager? _mediaManager;
    private Task _connection = Task.CompletedTask;
    private int _connectionVersion;
    private DateTimeOffset _lastRecoveryAt;
    private bool _isDisposed;

    public bool IsStarted => _mediaManager?.IsStarted == true;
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
                    session.SourceAppUserModelId,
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
            try
            {
                await manager.StartAsync();
                if (_isDisposed || version != _connectionVersion) continue;

                _mediaManager = manager;
                AttachMediaManager(manager);
                // 2.5.6 enumerates before subscribing to Windows' directory events. Rescan once
                // after subscription and explicitly refresh consumers even for an empty directory.
                manager.ForceUpdate();
                _lastRecoveryAt = DateTimeOffset.UtcNow;
            }
            catch (Exception ex)
            {
                _mediaManager = null;
                AppLogService.Current?.Warn("Media", $"无法连接 Windows 媒体会话：{ex.Message}");
            }
            finally
            {
                if (!ReferenceEquals(_mediaManager, manager)) ReleaseManager(manager);
            }

            if (!_isDisposed && version == _connectionVersion)
            {
                ConnectionChanged?.Invoke();
                if (version == _connectionVersion) return;
            }
        }
    }

    private void AttachMediaManager(MediaManager mediaManager)
    {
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
        catch (InvalidOperationException ex)
        {
            Debug.WriteLine($"[MediaSessionCatalog] Failed to get focused session: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 请求底层媒体管理器立即重新枚举会话。
    /// Requests an immediate session enumeration from the underlying media manager.
    /// </summary>
    public void ForceUpdate() => _mediaManager?.ForceUpdate();

    internal bool HasUniqueNativeSession(Func<string?, bool> belongsToPlayer) =>
        GetUniqueNativeSession(belongsToPlayer) is not null;

    internal GlobalSystemMediaTransportControlsSession? GetUniqueNativeSession(Func<string?, bool> belongsToPlayer)
    {
        try
        {
            if (_mediaManager?.WindowsSessionManager?.GetSessions() is not { } sessions) return null;
            GlobalSystemMediaTransportControlsSession? match = null;
            foreach (var session in sessions)
            {
                if (!belongsToPlayer(session.SourceAppUserModelId)) continue;
                if (match is not null) return null;
                match = session;
            }
            return match;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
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
        ReleaseManager(Interlocked.Exchange(ref _mediaManager, null));
    }

    private void ReleaseManager(MediaManager? manager)
    {
        if (manager is null) return;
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

    private void OnAnySessionOpened(MediaSession session) => AnySessionOpened?.Invoke(session);

    private void OnAnySessionClosed(MediaSession session) => AnySessionClosed?.Invoke(session);

    private void OnFocusedSessionChanged(MediaSession session) => FocusedSessionChanged?.Invoke(session);

    private void OnAnyTimelinePropertyChanged(
        MediaSession session,
        GlobalSystemMediaTransportControlsSessionTimelineProperties timelineProperties) =>
        AnyTimelinePropertyChanged?.Invoke(session, timelineProperties);
}
