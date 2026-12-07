using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Classes.Services.Layout;

/// <summary>
/// 专注歌词模式启动时的目标显示器选择策略。
/// Target display selection strategy when launching Focus lyrics mode.
/// </summary>
public enum FocusDisplayTarget
{
    /// <summary>自动策略：存在副屏时优先副屏，单屏时在主屏展开。/ Automatic: prefers a secondary display when available, otherwise opens on the primary display.</summary>
    Auto = 0,

    /// <summary>飞至副屏：来源已在副屏时停留该副屏，否则滑向第一块可用副屏；无副屏时回退主屏。/ Fly to secondary display: stays on a secondary source display or flies to the first usable secondary display, falling back to primary when none exists.</summary>
    Secondary = 1,

    /// <summary>留在主屏：在主显示器上直接展开专注舞台；无主屏标记时回退来源屏。/ Stay on primary display: expands Focus mode on the primary display, falling back to the source display if none is marked primary.</summary>
    Primary = 2
}

/// <summary>
/// 跨屏飞入专注舞台的单帧几何与光学状态（位置、尺寸、圆角、画面叠化、光晕与倾角）。
/// Single-frame geometry and optical state for the cross-screen flying card transition into the Focus stage
/// (bounds, corner radius, snapshot/field cross-dissolve, aura glow, and banking tilt).
/// </summary>
/// <param name="Left">当前帧卡片左边界（与起止矩形同单位）。/ Card left coordinate in the same coordinate space as start/target rects.</param>
/// <param name="Top">当前帧卡片顶边界（与起止矩形同单位）。/ Card top coordinate in the same coordinate space as start/target rects.</param>
/// <param name="Width">当前帧卡片宽度。/ Card width for the current frame.</param>
/// <param name="Height">当前帧卡片高度。/ Card height for the current frame.</param>
/// <param name="CornerRadius">当前帧圆角半径，从起始圆角平滑收拢至 0。/ Corner radius morphing smoothly from the start radius down to 0.</param>
/// <param name="CardImageOpacity">原始卡片快照的不透明度（1 → 0）。/ Captured card snapshot opacity (1 to 0).</param>
/// <param name="AmbientFieldOpacity">专辑色域幕布的不透明度（0 → 1）。/ Album Rothko ambient color-field opacity (0 to 1).</param>
/// <param name="GlowOpacity">飞行期间专辑边缘光晕的不透明度（0 → 峰值 → 0）。/ Airborne album-aura glow opacity (0 to peak to 0).</param>
/// <param name="TiltDegrees">沿水平飞行方向的轻微倾斜角（度，最大 ±3.2°，落地归零）。/ Subtle banking tilt in degrees along horizontal travel (max ±3.2°, settling to 0°).</param>
public readonly record struct FocusFlightFrame(
    double Left,
    double Top,
    double Width,
    double Height,
    double CornerRadius,
    double CardImageOpacity,
    double AmbientFieldOpacity,
    double GlowOpacity,
    double TiltDegrees);

/// <summary>
/// 计算「全屏专注」卡片跨屏飞入动画的纯数学轨迹、缓动曲线、虚拟画布范围与目标显示器解析策略。
/// Pure trajectory math, easing curve, virtual-canvas bounds, and target-display selection policy
/// for the cross-screen flying card transition into Focus lyrics mode.
/// </summary>
public static class FocusFlightPathPolicy
{
    /// <summary>默认起始卡片圆角半径（与完整播放器卡片外框一致）。/ Default starting card corner radius matching the full panel vessel.</summary>
    public const double DefaultStartCornerRadius = 20.0;

    /// <summary>跨屏覆盖画布在起止外接矩形四周预留的安全边距（像素）。/ Safety padding (in pixels) around the union bounds of the start card and target display.</summary>
    public const double VirtualCanvasPadding = 24.0;

    /// <summary>主飞行阶段持续时长（毫秒）。/ Primary cross-screen flight duration in milliseconds.</summary>
    public const double FlightDurationMilliseconds = 580.0;

    /// <summary>落地后色域幕布向专注舞台淡出的交叉叠化时长（毫秒）。/ Post-landing cross-fade duration (ms) revealing the live Focus stage underneath.</summary>
    public const double ArrivalFadeDurationMilliseconds = 220.0;

    /// <summary>飞行过程中在幕布下方提前拉起 FocusLyricsWindow 的归一化进度阈值。/ Normalized flight progress threshold at which FocusLyricsWindow is spawned beneath the overlay.</summary>
    public const double FocusOpenProgressThreshold = 0.62;

    /// <summary>飞行时的最大水平倾斜角（度）。/ Maximum horizontal banking tilt angle in degrees.</summary>
    public const double MaxTiltDegrees = 3.2;

    // Asymmetric cubic-bezier(0.25, 0.55, 0.30, 1.0): confident launch lift with a long, velvet decelerating glide.
    // Because 0 < X1 <= X2 < 1 and 0 < Y1 <= Y2 <= 1, both x(u) and y(u) are strictly increasing on [0, 1].
    private const double BezierX1 = 0.25;
    private const double BezierY1 = 0.55;
    private const double BezierX2 = 0.30;
    private const double BezierY2 = 1.00;

    private const double LiftPhaseEnd = 0.22;
    private const double BloomPhaseEnd = 0.82;
    private const double LiftScaleFactor = 1.04;
    private const double DissolveStart = 0.25;
    private const double DissolveEnd = 0.70;
    private const double TiltSettleEnd = 0.88;
    private const double PeakGlowOpacity = 0.85;
    private const double MinArcLift = 22.0;
    private const double MaxArcLift = 72.0;
    private const double ArcDistanceRatio = 0.08;
    private const double HorizontalTiltSaturationDistance = 900.0;

    /// <summary>
    /// 评估非对称起飞—滑翔三次贝塞尔缓动曲线：前半段果断抬升、后半段丝滑减速落位。
    /// Evaluates the asymmetric launch-and-settle cubic Bezier easing curve: confident lift followed by a smooth decelerating glide.
    /// </summary>
    /// <param name="t">归一化进度（0 到 1）。/ Normalized progress in [0, 1].</param>
    /// <returns>单调递增的缓动进度；<paramref name="t"/> ≤ 0 精确返回 0，≥ 1 精确返回 1。/ Monotonic eased progress; exact 0 at t ≤ 0 and exact 1 at t ≥ 1.</returns>
    public static double EaseFlightCubic(double t)
    {
        if (double.IsNaN(t) || t <= 0.0)
            return 0.0;
        if (t >= 1.0)
            return 1.0;

        // Solve x(u) = t with Newton-Raphson safeguarded by bisection on [0, 1].
        double low = 0.0;
        double high = 1.0;
        double u = t;

        for (int i = 0; i < 8; i++)
        {
            double x = SampleBezier(u, BezierX1, BezierX2);
            double error = x - t;
            if (Math.Abs(error) < 1e-11)
                break;

            if (error < 0.0)
                low = u;
            else
                high = u;

            double derivative = SampleBezierDerivative(u, BezierX1, BezierX2);
            double candidate = derivative > 1e-9 ? u - error / derivative : (low + high) * 0.5;
            u = candidate > low && candidate < high ? candidate : (low + high) * 0.5;
        }

        return Math.Clamp(SampleBezier(u, BezierY1, BezierY2), 0.0, 1.0);
    }

    /// <summary>
    /// 计算跨屏飞入动画在指定归一化进度下的完整几何与视觉帧。
    /// Evaluates the complete geometry and visual frame of the flying card at a normalized progress value.
    /// </summary>
    /// <param name="startRect">起始卡片边界矩形。/ Starting card bounding rectangle.</param>
    /// <param name="targetRect">目标显示器全屏矩形。/ Target display fullscreen rectangle.</param>
    /// <param name="progress">归一化进度（0 到 1）。/ Normalized flight progress in [0, 1].</param>
    /// <param name="startCornerRadius">起始卡片圆角半径（默认 20）。/ Starting card corner radius (defaults to 20).</param>
    /// <returns>包含坐标、尺寸、圆角、透明度与倾角的不可变帧数据。/ Immutable frame describing bounds, corner radius, opacities, and tilt.</returns>
    public static FocusFlightFrame Evaluate(
        Rect startRect,
        Rect targetRect,
        double progress,
        double startCornerRadius = DefaultStartCornerRadius)
    {
        double t = double.IsNaN(progress) ? 0.0 : Math.Clamp(progress, 0.0, 1.0);
        double safeRadius = double.IsFinite(startCornerRadius) ? Math.Max(0.0, startCornerRadius) : DefaultStartCornerRadius;

        double startLeft = SanitizeCoordinate(startRect.Left);
        double startTop = SanitizeCoordinate(startRect.Top);
        double startWidth = SanitizeDimension(startRect.Width);
        double startHeight = SanitizeDimension(startRect.Height);

        double targetLeft = SanitizeCoordinate(targetRect.Left);
        double targetTop = SanitizeCoordinate(targetRect.Top);
        double targetWidth = SanitizeDimension(targetRect.Width);
        double targetHeight = SanitizeDimension(targetRect.Height);

        double eased = EaseFlightCubic(t);

        double startCenterX = startLeft + startWidth * 0.5;
        double startCenterY = startTop + startHeight * 0.5;
        double targetCenterX = targetLeft + targetWidth * 0.5;
        double targetCenterY = targetTop + targetHeight * 0.5;

        double dx = targetCenterX - startCenterX;
        double dy = targetCenterY - startCenterY;
        double distance = Math.Sqrt(dx * dx + dy * dy);

        double arcAmplitude = Math.Min(MaxArcLift, Math.Max(MinArcLift, distance * ArcDistanceRatio));
        double arcLift = t <= 0.0 || t >= 1.0
            ? 0.0
            : -arcAmplitude * Math.Sin(Math.PI * eased);

        double liftWidth = startWidth * LiftScaleFactor;
        double liftHeight = startHeight * LiftScaleFactor;

        double width;
        double height;
        double cornerRadius;

        if (t <= LiftPhaseEnd)
        {
            double liftEase = SmoothStep(0.0, LiftPhaseEnd, t);
            width = Lerp(startWidth, liftWidth, liftEase);
            height = Lerp(startHeight, liftHeight, liftEase);
            cornerRadius = safeRadius;
        }
        else if (t < BloomPhaseEnd)
        {
            double bloomEase = SmootherStep(LiftPhaseEnd, BloomPhaseEnd, t);
            width = Lerp(liftWidth, targetWidth, bloomEase);
            height = Lerp(liftHeight, targetHeight, bloomEase);
            cornerRadius = safeRadius * (1.0 - bloomEase);
        }
        else
        {
            width = targetWidth;
            height = targetHeight;
            cornerRadius = 0.0;
        }

        double centerX = Lerp(startCenterX, targetCenterX, eased);
        double centerY = Lerp(startCenterY, targetCenterY, eased) + arcLift;

        double left = t <= 0.0 ? startLeft : t >= 1.0 ? targetLeft : centerX - width * 0.5;
        double top = t <= 0.0 ? startTop : t >= 1.0 ? targetTop : centerY - height * 0.5;

        double dissolve = SmootherStep(DissolveStart, DissolveEnd, t);
        double cardImageOpacity = 1.0 - dissolve;
        double ambientFieldOpacity = dissolve;

        double glowOpacity = t <= 0.0 || t >= 1.0
            ? 0.0
            : PeakGlowOpacity * Math.Pow(Math.Sin(Math.PI * t), 0.85);

        double horizontalBias = Math.Abs(dx) < 1.0
            ? 0.0
            : Math.Clamp(dx / HorizontalTiltSaturationDistance, -1.0, 1.0);
        double tiltEnvelope = t <= 0.0 || t >= TiltSettleEnd
            ? 0.0
            : Math.Sin(Math.PI * (t / TiltSettleEnd));
        double tiltDegrees = MaxTiltDegrees * horizontalBias * tiltEnvelope;

        return new FocusFlightFrame(
            Left: left,
            Top: top,
            Width: width,
            Height: height,
            CornerRadius: cornerRadius,
            CardImageOpacity: cardImageOpacity,
            AmbientFieldOpacity: ambientFieldOpacity,
            GlowOpacity: glowOpacity,
            TiltDegrees: tiltDegrees);
    }

    /// <summary>
    /// 计算覆盖起始卡片与目标显示器的最小外接虚拟画布矩形，并在四边预留 24px 安全边距（支持左侧负坐标副屏）。
    /// Computes the union bounding box covering both the start card and the target display with 24px padding on every side,
    /// including negative coordinates on left-positioned secondary monitors.
    /// </summary>
    /// <param name="startRect">起始卡片矩形。/ Starting card rectangle.</param>
    /// <param name="targetRect">目标显示器矩形。/ Target display rectangle.</param>
    /// <returns>带 24px 边距的联合包围盒；若两者皆为空则返回 <see cref="Rect.Empty"/>。/ Padded union bounding box, or <see cref="Rect.Empty"/> if both inputs are empty.</returns>
    public static Rect ComputeVirtualCanvasBounds(Rect startRect, Rect targetRect)
    {
        bool hasStart = !startRect.IsEmpty && double.IsFinite(startRect.Left) && double.IsFinite(startRect.Top);
        bool hasTarget = !targetRect.IsEmpty && double.IsFinite(targetRect.Left) && double.IsFinite(targetRect.Top);

        if (!hasStart && !hasTarget)
            return Rect.Empty;

        Rect union = hasStart && hasTarget
            ? Rect.Union(startRect, targetRect)
            : hasStart ? startRect : targetRect;

        double left = union.Left - VirtualCanvasPadding;
        double top = union.Top - VirtualCanvasPadding;
        double width = Math.Max(0.0, union.Width + VirtualCanvasPadding * 2.0);
        double height = Math.Max(0.0, union.Height + VirtualCanvasPadding * 2.0);
        return new Rect(left, top, width, height);
    }

    /// <summary>
    /// 判断系统当前是否存在可独立选择的副屏（至少包含两块有效显示器，且其中至少一块为非主屏）。
    /// Determines whether a selectable secondary monitor is present (at least two usable displays, with at least one non-primary display).
    /// </summary>
    /// <param name="monitors">系统枚举到的所有显示器列表。/ All enumerated display monitors.</param>
    /// <returns>存在可切换的副屏时返回 <c>true</c>；单屏或无可用副屏时返回 <c>false</c>。/ <c>true</c> when a selectable secondary monitor exists; otherwise <c>false</c>.</returns>
    public static bool HasSecondaryMonitor(IReadOnlyList<MonitorUtil.MonitorInfo>? monitors)
    {
        if (monitors is null || monitors.Count < 2)
            return false;

        int usableCount = 0;
        bool hasNonPrimary = false;
        for (int i = 0; i < monitors.Count; i++)
        {
            var candidate = monitors[i];
            if (!HasUsableArea(candidate.monitorArea))
                continue;

            usableCount++;
            if (!candidate.isPrimary)
                hasNonPrimary = true;
        }

        return usableCount >= 2 && hasNonPrimary;
    }

    /// <summary>
    /// 从显示器列表中同时解析出主屏与第一块有效副屏，便于界面展示副屏方位提示。
    /// Resolves both the primary monitor and the first usable secondary monitor from an enumerated monitor list for directional UI hints.
    /// </summary>
    /// <param name="monitors">系统枚举到的所有显示器列表。/ All enumerated display monitors.</param>
    /// <param name="primary">解析出的主显示器（若未显式标记则取第一块有效显示器）。/ Resolved primary monitor (or the first usable monitor if unmarked).</param>
    /// <param name="secondary">解析出的副显示器。/ Resolved secondary monitor.</param>
    /// <returns>同时存在有效主屏与副屏时返回 <c>true</c>。/ <c>true</c> when both a usable primary and secondary monitor are present.</returns>
    public static bool TryResolvePrimaryAndSecondary(
        IReadOnlyList<MonitorUtil.MonitorInfo>? monitors,
        out MonitorUtil.MonitorInfo primary,
        out MonitorUtil.MonitorInfo secondary)
    {
        primary = default;
        secondary = default;
        if (monitors is null || monitors.Count < 2)
            return false;

        bool foundPrimary = false;
        bool foundSecondary = false;
        MonitorUtil.MonitorInfo firstUsable = default;
        bool hasFirstUsable = false;

        for (int i = 0; i < monitors.Count; i++)
        {
            var candidate = monitors[i];
            if (!HasUsableArea(candidate.monitorArea))
                continue;

            if (!hasFirstUsable)
            {
                firstUsable = candidate;
                hasFirstUsable = true;
            }

            if (candidate.isPrimary && !foundPrimary)
            {
                primary = candidate;
                foundPrimary = true;
            }
            else if (!candidate.isPrimary && !foundSecondary)
            {
                secondary = candidate;
                foundSecondary = true;
            }
        }

        if (!foundSecondary)
            return false;

        if (!foundPrimary)
        {
            if (!hasFirstUsable || firstUsable.monitorArea == secondary.monitorArea)
                return false;
            primary = firstUsable;
        }

        return true;
    }

    /// <summary>
    /// 根据主屏与副屏的中心坐标差，返回副屏相对主屏的直观方位标识（<c>"left"</c>、<c>"right"</c>、<c>"top"</c> 或 <c>"bottom"</c>）。
    /// Computes an intuitive relative direction hint (<c>"left"</c>, <c>"right"</c>, <c>"top"</c>, or <c>"bottom"</c>)
    /// describing where the secondary monitor sits relative to the primary monitor based on their center delta.
    /// </summary>
    /// <param name="primary">主显示器信息。/ Primary monitor information.</param>
    /// <param name="secondary">副显示器信息。/ Secondary monitor information.</param>
    /// <returns>方位标识字符串：<c>"left"</c>、<c>"right"</c>、<c>"top"</c> 或 <c>"bottom"</c>。/ Direction token: <c>"left"</c>, <c>"right"</c>, <c>"top"</c>, or <c>"bottom"</c>.</returns>
    public static string ResolveSecondaryDirectionHint(MonitorUtil.MonitorInfo primary, MonitorUtil.MonitorInfo secondary)
    {
        double primaryCenterX = SanitizeCoordinate(primary.monitorArea.Left) + SanitizeDimension(primary.monitorArea.Width) * 0.5;
        double primaryCenterY = SanitizeCoordinate(primary.monitorArea.Top) + SanitizeDimension(primary.monitorArea.Height) * 0.5;
        double secondaryCenterX = SanitizeCoordinate(secondary.monitorArea.Left) + SanitizeDimension(secondary.monitorArea.Width) * 0.5;
        double secondaryCenterY = SanitizeCoordinate(secondary.monitorArea.Top) + SanitizeDimension(secondary.monitorArea.Height) * 0.5;

        double dx = secondaryCenterX - primaryCenterX;
        double dy = secondaryCenterY - primaryCenterY;

        if (Math.Abs(dx) >= Math.Abs(dy))
            return dx < 0.0 ? "left" : "right";

        return dy < 0.0 ? "top" : "bottom";
    }

    /// <summary>
    /// 根据来源窗口句柄与目标策略解析专注舞台的目标显示器（<see cref="FocusDisplayTarget.Auto"/> 与 <c>FocusLyricsWindow.SelectStartupMonitor()</c> 完全一致）。
    /// Resolves the target display for Focus mode from a source window handle and display target policy
    /// (<see cref="FocusDisplayTarget.Auto"/> matches <c>FocusLyricsWindow.SelectStartupMonitor()</c> exactly).
    /// </summary>
    /// <param name="sourceWindowHandle">触发飞行动画的来源窗口句柄；为空时回退到当前前台窗口。/ Handle of the source window initiating the flight; falls back to the foreground window when zero.</param>
    /// <param name="target">目标显示器选择策略（默认自动）。/ Target display selection policy (defaults to Auto).</param>
    /// <returns>目标显示器信息。/ Resolved target monitor information.</returns>
    public static MonitorUtil.MonitorInfo ResolveFocusTargetMonitor(
        IntPtr sourceWindowHandle,
        FocusDisplayTarget target = FocusDisplayTarget.Auto)
    {
        var handle = sourceWindowHandle != IntPtr.Zero
            ? sourceWindowHandle
            : NativeMethods.GetForegroundWindow();
        var sourceMonitor = handle != IntPtr.Zero
            ? MonitorUtil.GetMonitor(handle)
            : default;
        return SelectTargetMonitor(sourceMonitor, MonitorUtil.GetMonitors(), target);
    }

    /// <summary>
    /// 纯函数版本的目标显示器选择策略（便于单元测试）：支持按 <see cref="FocusDisplayTarget"/> 指定留在主屏、飞到副屏或自动决策。
    /// Pure target-monitor selection policy for unit testing supporting <see cref="FocusDisplayTarget.Primary"/>,
    /// <see cref="FocusDisplayTarget.Secondary"/>, and <see cref="FocusDisplayTarget.Auto"/>.
    /// </summary>
    /// <param name="sourceMonitor">来源窗口所在显示器。/ Monitor hosting the source window.</param>
    /// <param name="monitors">系统枚举到的所有显示器列表。/ All enumerated display monitors.</param>
    /// <param name="target">目标显示器选择策略（默认自动）。/ Target display selection policy (defaults to Auto).</param>
    /// <returns>选中的目标显示器信息。/ Selected target monitor information.</returns>
    public static MonitorUtil.MonitorInfo SelectTargetMonitor(
        MonitorUtil.MonitorInfo sourceMonitor,
        IReadOnlyList<MonitorUtil.MonitorInfo> monitors,
        FocusDisplayTarget target = FocusDisplayTarget.Auto)
    {
        if (target == FocusDisplayTarget.Primary)
        {
            if (sourceMonitor.isPrimary && HasUsableArea(sourceMonitor.monitorArea))
                return sourceMonitor;

            if (monitors is not null)
            {
                for (int i = 0; i < monitors.Count; i++)
                {
                    var candidate = monitors[i];
                    if (candidate.isPrimary && HasUsableArea(candidate.monitorArea))
                        return candidate;
                }
            }

            if (HasUsableArea(sourceMonitor.monitorArea))
                return sourceMonitor;

            if (monitors is not null)
            {
                for (int i = 0; i < monitors.Count; i++)
                {
                    var candidate = monitors[i];
                    if (HasUsableArea(candidate.monitorArea))
                        return candidate;
                }
            }

            return sourceMonitor;
        }

        // Auto and Secondary both prefer a non-primary source monitor, otherwise the first usable secondary monitor,
        // falling back cleanly to the source/primary monitor when only a single monitor is attached.
        if (!sourceMonitor.isPrimary && HasUsableArea(sourceMonitor.monitorArea))
            return sourceMonitor;

        if (monitors is not null)
        {
            for (int i = 0; i < monitors.Count; i++)
            {
                var candidate = monitors[i];
                if (!candidate.isPrimary && HasUsableArea(candidate.monitorArea))
                    return candidate;
            }
        }

        if (HasUsableArea(sourceMonitor.monitorArea))
            return sourceMonitor;

        if (monitors is not null)
        {
            for (int i = 0; i < monitors.Count; i++)
            {
                var candidate = monitors[i];
                if (HasUsableArea(candidate.monitorArea))
                    return candidate;
            }
        }

        return sourceMonitor;
    }

    /// <summary>
    /// 纯函数版本的目标显示器区域选择策略，直接返回选中显示器的完整物理区域矩形。
    /// Pure target-monitor area selection overload returning the full physical monitor rectangle for unit testing.
    /// </summary>
    /// <param name="sourceMonitor">来源窗口所在显示器。/ Monitor hosting the source window.</param>
    /// <param name="monitors">系统枚举到的所有显示器列表。/ All enumerated display monitors.</param>
    /// <param name="target">目标显示器选择策略（默认自动）。/ Target display selection policy (defaults to Auto).</param>
    /// <returns>目标显示器完整区域；无可用显示器时返回 <see cref="Rect.Empty"/>。/ Target monitor area, or <see cref="Rect.Empty"/> when unavailable.</returns>
    public static Rect SelectTargetMonitorArea(
        MonitorUtil.MonitorInfo sourceMonitor,
        IReadOnlyList<MonitorUtil.MonitorInfo> monitors,
        FocusDisplayTarget target = FocusDisplayTarget.Auto)
    {
        var selected = SelectTargetMonitor(sourceMonitor, monitors, target);
        return HasUsableArea(selected.monitorArea) ? selected.monitorArea : Rect.Empty;
    }

    private static bool HasUsableArea(Rect area) =>
        !area.IsEmpty && double.IsFinite(area.Width) && double.IsFinite(area.Height) && area.Width > 0.0 && area.Height > 0.0;

    private static double SampleBezier(double u, double p1, double p2)
    {
        double inv = 1.0 - u;
        return 3.0 * inv * inv * u * p1
            + 3.0 * inv * u * u * p2
            + u * u * u;
    }

    private static double SampleBezierDerivative(double u, double p1, double p2)
    {
        double inv = 1.0 - u;
        return 3.0 * inv * inv * p1
            + 6.0 * inv * u * (p2 - p1)
            + 3.0 * u * u * (1.0 - p2);
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        if (edge1 <= edge0)
            return x >= edge1 ? 1.0 : 0.0;
        double s = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return s * s * (3.0 - 2.0 * s);
    }

    private static double SmootherStep(double edge0, double edge1, double x)
    {
        if (edge1 <= edge0)
            return x >= edge1 ? 1.0 : 0.0;
        double s = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return s * s * s * (s * (s * 6.0 - 15.0) + 10.0);
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    private static double SanitizeCoordinate(double value) => double.IsFinite(value) ? value : 0.0;

    private static double SanitizeDimension(double value) => double.IsFinite(value) ? Math.Max(0.0, value) : 0.0;
}
