namespace AFMediaBar.Classes.Services;

/// <summary>
/// 判定"会话目录是否需要整体重建"。
///
/// 背景：第三方目录按 <c>SourceAppUserModelId</c> 键控会话。QQ 音乐的"选中片段播放"会销毁并重建同
/// AUMId 的 SMTC 会话，目录重扫时发现键已存在，便跳过为新会话建立包装——旧包装（持有已失效的
/// <c>ControlSession</c>）被留下，应用从此只能读到冻结值、命令发进死对象，胶囊因此一直显示旧状态。
/// 判据是两条同时成立：旧包装仍持有 <c>ControlSession</c>（排除"正常关闭"的竞态），且系统会话
/// 管理器里仍挂着同一 AUMId 的会话（证明包装后面有一个活会话，只是包装本身失效了）。重建有最低
/// 间隔：探测本身不完美，限频把最坏情况下的抖动封住。
/// Decides whether the session catalog needs a full rebuild.
///
/// Background: the third-party catalog keys sessions by <c>SourceAppUserModelId</c>. QQ Music's "play a
/// selected segment" destroys and re-creates an SMTC session under the same AUMId; the catalog rescan sees
/// the key already present and skips wrapping the new session, so the old wrapper (holding a dead
/// <c>ControlSession</c>) survives and the app reads frozen values and sends commands into a dead object —
/// which is why the pill keeps showing stale state. Both conditions must hold: the stale wrapper still
/// holds a <c>ControlSession</c> (ruling out the ordinary close race), and the system session manager
/// still lists a session with the same AUMId (proving a live session exists behind the dead wrapper).
/// Rebuilds are rate-limited because the probe is not perfect; the interval bounds the worst-case churn.
/// </summary>
public static class MediaSessionRecoveryPolicy
{
    internal enum Retry { None, ReconnectDirectory, ReadMetadata }

    internal static Retry NextRetry(bool directoryHasSessions, bool waitingForManualSession,
        bool selectedSessionListed, bool selectedMetadataReady)
    {
        if (!directoryHasSessions || waitingForManualSession) return Retry.ReconnectDirectory;
        if (selectedSessionListed && !selectedMetadataReady) return Retry.ReadMetadata;
        return Retry.None;
    }

    /// <summary>两次重建之间的最低间隔。探测误判时的最坏代价被限制在每间隔一次重建。
    /// Minimum interval between rebuilds; a misread probe costs at most one rebuild per interval.</summary>
    public static readonly TimeSpan MinimumInterval = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 判定此刻是否应当重建会话目录。
    /// Decides whether the catalog should be rebuilt now.
    /// </summary>
    /// <param name="isStaleWrapperHoldingSession">失效包装是否仍持有 ControlSession。/ Whether the stale wrapper still holds a ControlSession.</param>
    /// <param name="isSourceListedByManager">系统会话管理器是否仍列出该 AUMId 的会话。/ Whether the system session manager still lists a session with this AUMId.</param>
    /// <param name="now">当前时间。/ The current time.</param>
    /// <param name="lastRebuildAt">上一次重建的时间；从未重建过为 null。/ When the catalog last rebuilt, or null if never.</param>
    /// <param name="minimumInterval">两次重建的最低间隔。/ The minimum interval between rebuilds.</param>
    public static bool ShouldRebuild(
        bool isStaleWrapperHoldingSession,
        bool isSourceListedByManager,
        DateTimeOffset now,
        DateTimeOffset? lastRebuildAt,
        TimeSpan minimumInterval)
    {
        // 包装已经交出 ControlSession：这是"正常关闭"，目录自身的事件流会处理，重建只会添乱。
        // The wrapper already released its ControlSession: an ordinary close that the catalog's own event
        // flow handles, and a rebuild would only add churn.
        if (!isStaleWrapperHoldingSession)
        {
            return false;
        }

        // 系统已经没有这个 AUMId 的会话：没有活会话可接上，交给常规的关闭/打开流程。
        // The system no longer hosts this AUMId: there is no live session to attach to; leave it to the
        // ordinary close/open flow.
        if (!isSourceListedByManager)
        {
            return false;
        }

        return lastRebuildAt is null || now < lastRebuildAt.Value || now - lastRebuildAt.Value >= minimumInterval;
    }
}
