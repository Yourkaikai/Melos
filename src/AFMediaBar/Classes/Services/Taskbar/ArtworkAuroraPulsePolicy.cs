using System;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 唱片日冕光环"慢呼吸"与"切歌涟漪"策略：
/// 播放中、允许连续动效、未剪枝时，日冕微光缓慢扩张与收缩，赋予胶囊生命律动；
/// 暂停时平滑定位于基准半径；切歌时触发一次轻柔的光晕涟漪。
/// Coronal halo organic breathing and track-switch ripple policy:
/// Expands and contracts gently while playing to give the capsule a living pulse;
/// settles smoothly to base radius on pause; ripples softly on track changes.
/// </summary>
public static class ArtworkAuroraPulsePolicy
{
    /// <summary>无有效音频时的共享慢呼吸半周期；有音频时由能量与低频起音带动。/ Shared fallback half-cycle when musical input is unavailable.</summary>
    public static readonly TimeSpan PulseDuration = TimeSpan.FromSeconds(2.5);

    /// <summary>微呼吸半径浮动量（DIP）。外扩 3.0 DIP，形成清晰优雅的日冕脉动。/ Radius delta for organic breathing.</summary>
    public const double PulseRadiusDeltaDip = 3.0;

    /// <summary>呼吸最低不透明度比例（呼气时微弱余晖，吸气时至 1.0）。/ Minimum opacity fraction during exhale.</summary>
    public const double PulseMinOpacityFraction = 0.70;

    /// <summary>切歌涟漪峰值放大倍率。/ Peak expansion multiplier during track switch ripple.</summary>
    public const double RippleScale = 1.35;

    /// <summary>切歌涟漪总时长。/ Total duration of track switch ripple.</summary>
    public static readonly TimeSpan RippleDuration = TimeSpan.FromMilliseconds(650);

    /// <summary>
    /// 是否应该呼吸微动；与封面旋转和环境流动的门控一致。
    /// Whether the coronal halo should pulse; matches artwork spin and ambient flow gating.
    /// </summary>
    public static bool ShouldPulse(bool isPlaying, bool useContinuousMotion, bool isAdvancePruned) =>
        isPlaying && useContinuousMotion && !isAdvancePruned;
}
