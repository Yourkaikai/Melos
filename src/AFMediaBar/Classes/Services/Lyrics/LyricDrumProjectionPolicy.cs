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
/// 大气渐隐、柱面正弦弧线位移与光学景深模糊，并保证焦点中脊（0°）恒保持 1:1 零模糊清晰度。
/// Pure cylindrical projection policy for the 3D optical lyric drum: maps angular elevation on a virtual
/// horizontal cylinder to vertical foreshortening, horizontal recession, atmospheric depth opacity,
/// cylindrical sine-arc travel, and optical depth-of-field blur while keeping the focal ridge (0°) crisp at 1:1 with zero blur.
/// </summary>
public static class LyricDrumProjectionPolicy
{
    /// <summary>上一句歌词在滚筒上坡的静置俯仰角（度）。/ Resting elevation angle (degrees) of the previous lyric row on the upper drum slope.</summary>
    public const double PreviousRestAngleDegrees = -44.0;

    /// <summary>主唱焦点行在中脊的静置俯仰角（度）。/ Resting elevation angle (degrees) of the active hero lyric on the focal ridge.</summary>
    public const double ActiveRestAngleDegrees = 0.0;

    /// <summary>下一句歌词在滚筒下坡的静置俯仰角（度）。/ Resting elevation angle (degrees) of the next lyric row on the lower drum slope.</summary>
    public const double NextRestAngleDegrees = 41.0;

    /// <summary>下下句歌词在下地平线处的静置俯仰角（度）。/ Resting elevation angle (degrees) of the second upcoming lyric near the lower horizon.</summary>
    public const double Next2RestAngleDegrees = 64.0;

    /// <summary>顶部退场幽灵行翻过上弧顶时的终态俯仰角（度）。/ Terminal elevation angle (degrees) as the departing top line rolls over the upper crest.</summary>
    public const double DepartingEndAngleDegrees = -78.0;

    /// <summary>下地平线新进歌词刚滚出时的起始俯仰角（度）。/ Initial elevation angle (degrees) as a newly emerging bottom lyric rolls up from the lower rim.</summary>
    public const double EmergingStartAngleDegrees = 82.0;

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

        // 雕塑感 3D 光学柱面透视曲线：焦点中脊 (0°) 恒保持 1:1 绝对清晰；上下坡面 (±41°–±44°) 呈鲜明柱面压扁 (0.76–0.79)
        // 与清晰弧面内收（OffsetX 最大 ~34 DIP），远景行（64°）大幅收窄溶入弧底，与关闭时的经典平面模式拉开一眼可见的差异。
        double targetScaleY = 0.18 + 0.82 * cos;
        double targetScaleX = 0.68 + 0.32 * cos;
        double scaleY = 1.0 + (targetScaleY - 1.0) * strength;
        double scaleX = 1.0 + (targetScaleX - 1.0) * strength;
        double offsetX = (1.0 - cos) * 34.0 * strength;

        // 大气景深渐隐：中脊 1.0 耀眼清晰，相邻行呈柱面斜坡景深衰减，远景行柔和隐入专辑色场弧底。
        double opacity = Math.Clamp(Math.Pow(Math.Max(0.0, cos), 2.65), 0.0, 1.0);
        if (strength < 1.0)
        {
            double flatFallback = Math.Clamp(1.0 - absSin * 0.42, 0.56, 1.0);
            opacity = flatFallback + (opacity - flatFallback) * strength;
        }

        // 光学景深模糊半径保留纯数学计算供调用方选择；卡片渲染管线默认传 allowBlur=false 实现零 BlurEffect 60-240Hz GPU 合成。
        double blurRadius = allowBlur && strength > 0.01 && absSin > 0.001
            ? Math.Pow(absSin, 1.8) * 3.25 * strength
            : 0.0;

        return new LyricDrumSlotPose(scaleX, scaleY, offsetX, opacity, blurRadius);
    }

    /// <summary>
    /// 高级强减速缓出曲线（等价于 CSS <c>cubic-bezier(0.22, 1.0, 0.36, 1.0)</c>）：起势果断无滞涩（无 EaseIn），
    /// 尾段丝滑延展落位，用于 3D 滚轮歌词与卡片切换的主动效时序。
    /// High-craft deceleration ease-out curve equivalent to <c>cubic-bezier(0.22, 1.0, 0.36, 1.0)</c>: immediate launch
    /// with zero ease-in sluggishness and a silky deceleration landing for lyric wheel glide.
    /// </summary>
    /// <param name="t">归一化进度（0..1）。/ Normalized time progress (0..1).</param>
    /// <returns>缓出后的进度值（0..1）。/ Eased progress value (0..1).</returns>
    public static double EvaluateDecelerationCurve(double t)
    {
        if (t <= 0.0) return 0.0;
        if (t >= 1.0) return 1.0;

        // Solve x(u) = t for cubic Bezier control points P1=(0.22, 1.0), P2=(0.36, 1.0) via 5 Newton-Raphson iterations.
        const double x1 = 0.22;
        const double x2 = 0.36;
        double u = t;
        for (int i = 0; i < 5; i++)
        {
            double inv = 1.0 - u;
            double x = 3.0 * inv * inv * u * x1 + 3.0 * inv * u * u * x2 + u * u * u;
            double dx = 3.0 * inv * inv * x1 + 6.0 * inv * u * (x2 - x1) + 3.0 * u * u * (1.0 - x2);
            if (Math.Abs(dx) < 1e-6) break;
            u = Math.Clamp(u - (x - t) / dx, 0.0, 1.0);
        }

        // Since y1 = 1.0 and y2 = 1.0, y(u) = 3(1-u)^2 u + 3(1-u)u^2 + u^3 = 1 - (1-u)^3.
        double invU = 1.0 - u;
        return 1.0 - invU * invU * invU;
    }

    /// <summary>
    /// 焦点主唱行切入时的微弹性缩放绽放曲线（0.91 → 1.012 → 1.00）：无廉价弹跳，细腻呈现聚焦落定感。
    /// Micro-elastic focal scale bloom curve (0.91 → 1.012 → 1.00) for incoming active lyrics without tacky bounce.
    /// </summary>
    /// <param name="t">归一化进度（0..1）。/ Normalized time progress (0..1).</param>
    /// <param name="startScale">起始缩放倍率（默认 0.91）。/ Starting scale factor (default 0.91).</param>
    /// <param name="crestOvershoot">中后段微绽放超调量（默认 0.012）。/ Gentle focal crest bloom amount (default 0.012).</param>
    /// <returns>当前帧的主唱缩放倍率。/ Resolved hero lyric scale for the frame.</returns>
    public static double EvaluateFocalBloomScale(double t, double startScale = 0.91, double crestOvershoot = 0.012)
    {
        if (t <= 0.0) return startScale;
        if (t >= 1.0) return 1.0;

        double eased = EvaluateDecelerationCurve(t);
        double crest = Math.Sin(Math.PI * Math.Clamp((t - 0.16) / 0.84, 0.0, 1.0));
        return startScale + (1.0 - startScale) * eased + crestOvershoot * crest * crest;
    }

    /// <summary>
    /// 按柱面角速度计算垂直投影剩余比例：开启滚轮时遵循 <c>sin θ</c> 曲面正弦投影，使行距在弧顶/弧底自然压缩、
    /// 经过 0° 焦点中脊时舒展滑过；关闭滚轮（strength == 0）时严格退化为线性垂直位移 <c>1 - progress</c>。
    /// Evaluates the remaining vertical displacement fraction along the virtual cylinder using <c>sin θ</c> projection
    /// when drum curvature is active, and degrades cleanly to linear <c>1 - progress</c> when disabled.
    /// </summary>
    /// <param name="startAngleDegrees">起始柱面俯仰角（度）。/ Starting cylinder angle in degrees.</param>
    /// <param name="endAngleDegrees">目标柱面俯仰角（度）。/ Ending cylinder angle in degrees.</param>
    /// <param name="progress">归一化滚动进度（可含轻微弹簧超调）。/ Normalized roll progress (may include gentle spring overshoot).</param>
    /// <param name="drumStrength">滚轮曲率强度（0..1）。/ Drum curvature strength (0..1).</param>
    public static double EvaluateArcRemaining(
        double startAngleDegrees,
        double endAngleDegrees,
        double progress,
        double drumStrength)
    {
        double linearRemaining = 1.0 - progress;
        double strength = Math.Clamp(drumStrength, 0.0, 1.0);
        if (strength <= 0.001 || Math.Abs(startAngleDegrees - endAngleDegrees) < 0.5)
            return linearRemaining;

        double clampedStart = Math.Clamp(startAngleDegrees, -86.0, 86.0);
        double clampedEnd = Math.Clamp(endAngleDegrees, -86.0, 86.0);
        double startRad = clampedStart * (Math.PI / 180.0);
        double endRad = clampedEnd * (Math.PI / 180.0);
        double sinSpan = Math.Sin(startRad) - Math.Sin(endRad);
        if (Math.Abs(sinSpan) < 1e-4)
            return linearRemaining;

        double currentAngle = Math.Clamp(
            clampedStart + (clampedEnd - clampedStart) * progress,
            -88.0,
            88.0);
        double cylRemaining = (Math.Sin(currentAngle * (Math.PI / 180.0)) - Math.Sin(endRad)) / sinSpan;
        return linearRemaining + (cylRemaining - linearRemaining) * strength;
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
