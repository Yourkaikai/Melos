using System;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 环境微光"流动"的启停策略：播放中、允许连续动效、未被后台剪枝时，对角光晕沿对角线缓缓漂移；
/// 暂停、精简/即时动效与熄屏剪枝下光晕静止（暂停时从当前位置缓退回原位，与封面慢停同语义）。
/// Flow gate for the ambient glow: while playing, with continuous motion allowed, and without background
/// pruning, the diagonal aura drifts slowly along its diagonal; paused, reduced/instant motion, and
/// background pruning all keep it still (pausing eases it back home, the same semantics as the artwork's
/// slow stop).
/// </summary>
public static class AmbientGlowFlowPolicy
{
    /// <summary>漂移单程时长：环境循环必须慢到"察觉不到在动、但光确实活了"。/ One drift leg; an ambient loop must be slow enough to be felt rather than watched.</summary>
    public static readonly TimeSpan DriftDuration = TimeSpan.FromSeconds(7);

    /// <summary>暂停/门控关闭时光晕缓退回原位的时间。/ Time for the glow to ease back home when flow stops.</summary>
    public static readonly TimeSpan SettleDuration = TimeSpan.FromMilliseconds(1400);

    /// <summary>漂移幅度（相对包围盒的对角分量，X=Y 同值沿对角线走）。微幅限制在唱片侧，避免杂光溢入文字区。/ Drift span in bounding-box fractions (X = Y, travelling the diagonal).</summary>
    public const double DriftDistance = 0.08;

    /// <summary>
    /// 是否应该流动；三个条件缺一即停。无媒体的判定不在这里：光晕不透明度本就为 0，流动与否不可见。
    /// Whether the glow should flow; missing any of the three conditions stops it. Media presence is not part
    /// of this gate: the glow's opacity is zero without media, so flowing or not is invisible either way.
    /// </summary>
    /// <param name="isPlaying">是否正在播放。/ Whether currently playing.</param>
    /// <param name="useContinuousMotion">动效策略是否允许连续动效。/ Whether the motion policy allows continuous motion.</param>
    /// <param name="isAdvancePruned">是否处于后台剪枝（熄屏等）。/ Whether background pruning is active (screen off and the like).</param>
    public static bool ShouldFlow(bool isPlaying, bool useContinuousMotion, bool isAdvancePruned) =>
        isPlaying && useContinuousMotion && !isAdvancePruned;
}
