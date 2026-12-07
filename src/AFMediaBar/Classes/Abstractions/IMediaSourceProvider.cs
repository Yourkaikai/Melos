using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Abstractions;

/// <summary>
/// 独立媒体来源可执行的播放控制命令。
/// Playback transport commands supported by a controllable media-source provider.
/// </summary>
public enum MediaTransportCommand
{
    /// <summary>开始或恢复播放。/ Starts or resumes playback.</summary>
    Play = 0,

    /// <summary>暂停播放。/ Pauses playback.</summary>
    Pause = 1,

    /// <summary>切换播放/暂停状态。/ Toggles between play and pause.</summary>
    TogglePlayPause = 2,

    /// <summary>切换到上一首。/ Skips to the previous track.</summary>
    Previous = 3,

    /// <summary>切换到下一首。/ Skips to the next track.</summary>
    Next = 4
}

/// <summary>
/// 支持独立发现、手动选择和播放控制的媒体来源提供器。
/// Media-source provider that supports standalone discovery, manual selection, and transport control.
/// </summary>
public interface IControllableMediaSourceProvider : IMediaSourceProvider
{
    /// <summary>
    /// 在“切换媒体源”菜单和选择状态中使用的稳定会话键（例如 <c>provider:aimp</c>）。
    /// Stable session key used in the source switcher and selection state (for example <c>provider:aimp</c>).
    /// </summary>
    string ProviderKey { get; }

    /// <summary>
    /// 本提供器代表的主来源标识（用于来源名称、允许列表和窗口激活）。
    /// Primary source identifier represented by this provider (used for display naming, filtering, and window activation).
    /// </summary>
    string PrimarySourceId { get; }

    /// <summary>
    /// 向播放器发送播放/暂停/切歌命令。
    /// Dispatches a play, pause, toggle, or skip command to the player.
    /// </summary>
    Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, CancellationToken cancellationToken = default);

    /// <summary>
    /// 将播放器进度跳转到指定秒数。
    /// Seeks the player to the requested playback position in seconds.
    /// </summary>
    Task<bool> TrySeekAsync(MediaSnapshot snapshot, double positionSeconds, Func<bool>? stillSelected = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// 切换播放器的循环/随机模式（如支持，由具体提供器覆盖实现）。
    /// Cycles the player's repeat or shuffle mode when supported by the provider.
    /// </summary>
    Task<bool> TryCycleRepeatModeAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);

    /// <summary>
    /// 立即重置失败退避并唤醒后台轮询，用于用户点击“重新连接”后立刻生效。
    /// Immediately resets any failure backoff and wakes background polling so a user reconnect takes effect at once.
    /// </summary>
    void ForceRefreshNow()
    {
    }
}

/// <summary>
/// 可插拔媒体来源扩展：负责提供来源专属快照，并接收当前 SMTC 状态用于仲裁。
/// Pluggable media-source provider: supplies source-specific snapshots and receives current SMTC state for arbitration.
/// </summary>
public interface IMediaSourceProvider : IDisposable
{
    event Action<IMediaSourceProvider, MediaSnapshot?>? SnapshotChanged;

    /// <summary>
    /// 判断此提供者是否负责指定的 SMTC 来源。
    /// Determines whether this provider handles the specified SMTC source.
    /// </summary>
    bool CanHandle(string sourceId);

    /// <summary>
    /// 更新当前 SMTC 会话快照。
    /// Updates the current SMTC session snapshot.
    /// </summary>
    /// <param name="snapshot">统一媒体快照 / Unified media snapshot.</param>
    void UpdateSessionSnapshot(MediaSnapshot snapshot);

    /// <summary>
    /// 启动媒体来源监听。
    /// Starts media-source monitoring.
    /// </summary>
    void Start();
}
