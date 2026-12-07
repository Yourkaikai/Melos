namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>
/// 3D 光学柱面滚筒歌词在某一俯仰角上的视觉投影姿态（纯数据，供渲染层零分配应用）。
/// Projected visual pose of a lyric row at a given angular elevation on the 3D optical cylinder drum.
/// </summary>
/// <param name="ScaleX">水平透视缩放（远离焦点中脊时轻微内收）。/ Horizontal perspective scale receding subtly away from the focal ridge.</param>
/// <param name="ScaleY">垂直柱面压扁比例（遵循 <c>cos θ</c> 曲率映射）。/ Vertical cylindrical foreshortening driven by <c>cos θ</c>.</param>
/// <param name="OffsetX">景深水平微移，增强曲面弧度纵深感。/ Subtle horizontal depth parallax enhancing curved drum silhouette.</param>
/// <param name="Opacity">大气景深透明度。/ Atmospheric depth opacity.</param>
/// <param name="BlurRadius">光学景深高斯模糊半径（仅在开启装饰动效时应用）。/ Optical depth-of-field Gaussian blur radius (applied when decorative effects are enabled).</param>
public readonly record struct LyricDrumSlotPose(
    double ScaleX,
    double ScaleY,
    double OffsetX,
    double Opacity,
    double BlurRadius);

/// <summary>
/// 3D 光学柱面滚筒歌词投影策略：把上下文歌词按柱面俯仰角映射到垂直压扁、水平景深微缩、
/// 大气渐隐与光学景深模糊，并保证焦点中脊（0°）恒保持 1:1 零模糊清晰度。
/// Pure cylindrical projection policy for the 3D optical lyric drum: maps angular elevation on a virtual
/// horizontal cylinder to vertical foreshortening, subtle horizontal recession, atmospheric depth opacity,
/// and optical depth-of-field blur while keeping the focal ridge (0°) crisp at 1:1 with zero blur.
/// </summary>
public static class LyricDrumProjectionPolicy
{
    /// <summary>上一句歌词在滚筒上坡的静置俯仰角（度）。/ Resting elevation angle (degrees) of the previous lyric row on the upper drum slope.</summary>
    public const double PreviousRestAngleDegrees = -38.0;

    /// <summary>主唱焦点行在中脊的静置俯仰角（度）。/ Resting elevation angle (degrees) of the active hero lyric on the focal ridge.</summary>
    public const double ActiveRestAngleDegrees = 0.0;

    /// <summary>下一句歌词在滚筒下坡的静置俯仰角（度）。/ Resting elevation angle (degrees) of the next lyric row on the lower drum slope.</summary>
    public const double NextRestAngleDegrees = 36.0;

    /// <summary>下下句歌词在下地平线处的静置俯仰角（度）。/ Resting elevation angle (degrees) of the second upcoming lyric near the lower horizon.</summary>
    public const double Next2RestAngleDegrees = 58.0;

    /// <summary>顶部退场幽灵行翻过上弧顶时的终态俯仰角（度）。/ Terminal elevation angle (degrees) as the departing top line rolls over the upper crest.</summary>
    public const double DepartingEndAngleDegrees = -74.0;

    /// <summary>下地平线新进歌词刚滚出时的起始俯仰角（度）。/ Initial elevation angle (degrees) as a newly emerging bottom lyric rolls up from the lower rim.</summary>
    public const double EmergingStartAngleDegrees = 78.0;

    /// <summary>
    /// 按给定俯仰角（度）与动效强度计算柱面投影姿态。
    /// Evaluates the 3D optical drum pose for an angular elevation (degrees) and decorative motion intensity.
    /// </summary>
    /// <param name="angleDegrees">相对焦点中脊的俯仰角（负值在上坡、正值在下坡）。/ Angular elevation relative to the focal ridge (negative above, positive below).</param>
    /// <param name="motionStrength">动效强度（0..1，为 0 时平滑退回平面无景深态）。/ Motion intensity (0..1; 0 degrades gracefully to flat zero-blur text).</param>
    /// <param name="allowBlur">是否启用景深模糊（高对比度或低性能模式传 false）。/ Whether depth-of-field blur is permitted (false in High Contrast or reduced effects).</param>
    public static LyricDrumSlotPose Evaluate(double angleDegrees, double motionStrength = 1.0, bool allowBlur = true)
    {
        double clampedAngle = Math.Clamp(angleDegrees, -86.0, 86.0);
        double strength = Math.Clamp(motionStrength, 0.0, 1.0);
        double radians = clampedAngle * (Math.PI / 180.0);
        double cos = Math.Cos(radians);
        double absSin = Math.Abs(Math.Sin(radians));

        // 柱面垂直压扁与轻度水平远景收缩：中心 0° 恒为 (1.0, 1.0, 0)，上下沿曲率形成立体弧面轮廓。
        double targetScaleY = 0.36 + 0.64 * cos;
        double targetScaleX = 0.84 + 0.16 * cos;
        double scaleY = 1.0 + (targetScaleY - 1.0) * strength;
        double scaleX = 1.0 + (targetScaleX - 1.0) * strength;
        double offsetX = (1.0 - cos) * 10.5 * strength;

        // 大气景深渐隐：中心 1.0，上下沿曲率自然淡入专辑色场雾气。
        double opacity = Math.Clamp(Math.Pow(Math.Max(0.0, cos), 1.38), 0.0, 1.0);
        if (strength < 1.0)
        {
            double flatFallback = Math.Clamp(1.0 - absSin * 0.52, 0.30, 1.0);
            opacity = flatFallback + (opacity - flatFallback) * strength;
        }

        // 光学景深模糊：中脊 0° 严格为 0，近景微柔失焦（~1.2px 可清晰辨认），远景渐入薄雾（~2.3-3.0px）。
        double blurRadius = allowBlur && strength > 0.01 && absSin > 0.001
            ? Math.Pow(absSin, 1.85) * 3.15 * strength
            : 0.0;

        return new LyricDrumSlotPose(scaleX, scaleY, offsetX, opacity, blurRadius);
    }

    /// <summary>在两个柱面姿态之间线性插值，供逐帧滚动与悬停回焦使用。/ Linearly interpolates between two drum poses for smooth per-frame roll and hover focus.</summary>
    public static LyricDrumSlotPose Lerp(LyricDrumSlotPose from, LyricDrumSlotPose to, double t)
    {
        double clamped = Math.Clamp(t, 0.0, 1.0);
        return new LyricDrumSlotPose(
            from.ScaleX + (to.ScaleX - from.ScaleX) * clamped,
            from.ScaleY + (to.ScaleY - from.ScaleY) * clamped,
            from.OffsetX + (to.OffsetX - from.OffsetX) * clamped,
            from.Opacity + (to.Opacity - from.Opacity) * clamped,
            from.BlurRadius + (to.BlurRadius - from.BlurRadius) * clamped);
    }
}
