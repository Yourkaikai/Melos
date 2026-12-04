using System;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 封面旋转的启停策略：只有播放中、有封面、允许连续动效、未被后台剪枝时才转，
/// 无封面的音符占位、精简/即时动效、低性能路径与熄屏剪枝下保持静止。
/// Spin gate for the artwork disc: it spins only while playing, with artwork,
/// with continuous motion allowed, and without background pruning; the note
/// placeholder without artwork, reduced/instant motion, low-performance paths,
/// and background pruning all keep it still.
/// </summary>
public static class ArtworkSpinPolicy
{
    /// <summary>转一圈的时间。/ Time for one revolution.</summary>
    public static readonly TimeSpan RevolutionDuration = TimeSpan.FromSeconds(10);

    /// <summary>暂停时减速停下的时间。/ Time to ease to a stop on pause.</summary>
    public static readonly TimeSpan SlowStopDuration = TimeSpan.FromMilliseconds(600);

    /// <summary>
    /// 是否应该旋转封面；四个条件缺一即停。
    /// Whether the artwork should spin; missing any of the four conditions stops it.
    /// </summary>
    /// <param name="isPlaying">是否正在播放。/ Whether currently playing.</param>
    /// <param name="hasArtwork">是否有封面（无封面时只显示音符占位）。/ Whether artwork exists (otherwise only the note placeholder shows).</param>
    /// <param name="useContinuousMotion">动效策略是否允许连续动效。/ Whether the motion policy allows continuous motion.</param>
    /// <param name="isAdvancePruned">是否处于后台剪枝（熄屏等）。/ Whether background pruning is active (screen off and the like).</param>
    public static bool ShouldSpin(bool isPlaying, bool hasArtwork, bool useContinuousMotion, bool isAdvancePruned) =>
        isPlaying && hasArtwork && useContinuousMotion && !isAdvancePruned;
}
