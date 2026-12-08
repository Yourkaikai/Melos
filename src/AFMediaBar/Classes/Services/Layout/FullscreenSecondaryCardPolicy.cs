using System.Windows;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services.Layout;

/// <summary>
/// 主屏全屏时副屏自动弹出桌面音乐卡片的目标角落位置。
/// Target corner of the secondary monitor work area where the desktop music card auto-appears during primary fullscreen.
/// </summary>
public enum SecondaryMonitorCorner
{
    /// <summary>副屏工作区右下角（默认）。 / Bottom-right corner of the secondary monitor work area (default).</summary>
    BottomRight = 0,

    /// <summary>副屏工作区左下角。 / Bottom-left corner of the secondary monitor work area.</summary>
    BottomLeft = 1,

    /// <summary>副屏工作区右上角。 / Top-right corner of the secondary monitor work area.</summary>
    TopRight = 2,

    /// <summary>副屏工作区左上角。 / Top-left corner of the secondary monitor work area.</summary>
    TopLeft = 3
}

/// <summary>
/// 主屏全屏时副屏自动弹出桌面音乐卡片的动作指令。
/// Action directive produced by <see cref="FullscreenSecondaryCardPolicy"/>.
/// </summary>
public enum FullscreenSecondaryCardAction
{
    /// <summary>保持当前状态，不做显隐切换。 / Keep current visibility state unchanged.</summary>
    None = 0,

    /// <summary>在副屏工作区角落自动弹出桌面音乐卡片（不修改用户开关与保存坐标）。 / Auto-show the desktop card on a secondary monitor corner without mutating user settings.</summary>
    AutoShow = 1,

    /// <summary>主屏退出全屏、功能关闭或副屏断开时自动收起由策略弹出的卡片。 / Auto-retract the policy-shown desktop card when primary fullscreen ends, feature is disabled, or secondary monitor is gone.</summary>
    AutoRetract = 2
}

/// <summary>
/// 副屏自动弹出桌面音乐卡片的会话态快照（纯值类型，便于确定性单测）。
/// Immutable session state tracked by the primary-fullscreen secondary desktop card policy.
/// </summary>
/// <param name="IsAutoShown">当前桌面卡片是否正由本策略自动展示（非用户手动打开）。 / Whether the card is currently shown purely by this auto-pop policy.</param>
/// <param name="DismissedForCurrentFullscreenSession">用户是否在本轮主屏全屏期间手动关闭了自动弹出的卡片（退出全屏前不再重复弹出）。 / Whether the user dismissed the auto-shown card during the current fullscreen session.</param>
public readonly record struct FullscreenSecondaryCardState(
    bool IsAutoShown,
    bool DismissedForCurrentFullscreenSession)
{
    /// <summary>初始空闲状态。 / Default idle policy state.</summary>
    public static FullscreenSecondaryCardState Default { get; } = new(false, false);
}

/// <summary>
/// 主屏全屏副屏自动弹卡策略的评估结果（动作 + 下一会话态）。
/// Decision output of <see cref="FullscreenSecondaryCardPolicy"/> combining the action and next session state.
/// </summary>
/// <param name="Action">需要执行的显隐动作。 / Action to execute.</param>
/// <param name="NextState">更新后的策略会话态。 / Resulting policy session state.</param>
public readonly record struct FullscreenSecondaryCardDecision(
    FullscreenSecondaryCardAction Action,
    FullscreenSecondaryCardState NextState);

/// <summary>
/// 主屏进入全屏应用/游戏且正在播放音乐时，在副屏工作区角落自动弹出桌面音乐卡片的纯函数决策策略。
/// 核心不变量：绝不自动关闭用户手动打开的卡片（<c>userCardOpen == true</c>）；若用户在当次全屏中手动关闭自动弹出的卡片，
/// 则在本轮全屏结束前不再重复弹出，退出全屏后自动恢复下一次触发能力。
/// Pure decision and placement policy for automatically popping the desktop music card onto a secondary monitor
/// when the primary monitor enters fullscreen during active playback.
/// </summary>
public static class FullscreenSecondaryCardPolicy
{
    /// <summary>副屏工作区右下角默认留白（DIP）。 / Default corner inset inside the secondary monitor work area in DIP.</summary>
    public const double DefaultCornerInsetDip = 24.0;

    /// <summary>
    /// 评估当前环境输入并给出自动弹出 / 自动收起 / 保持现状的决策。
    /// Evaluates current runtime signals and decides whether to auto-show, auto-retract, or leave the card unchanged.
    /// </summary>
    public static FullscreenSecondaryCardDecision Evaluate(
        bool featureEnabled,
        bool isPrimaryMonitorFullscreen,
        bool hasSecondaryMonitor,
        bool isPlaying,
        bool userCardOpen,
        bool currentlyAutoShown,
        bool dismissedForCurrentFullscreenSession = false)
    {
        bool fullscreenSessionActive = featureEnabled && isPrimaryMonitorFullscreen;
        bool nextDismissed = fullscreenSessionActive && dismissedForCurrentFullscreenSession;

        // 核心不变量：用户手动打开的卡片拥有最高所有权，本策略绝不自动关闭或抢占它。
        // Critical invariant: user-opened cards always own their lifecycle and are never auto-retracted.
        if (userCardOpen)
            return new FullscreenSecondaryCardDecision(
                FullscreenSecondaryCardAction.None,
                FullscreenSecondaryCardState.Default);

        if (currentlyAutoShown)
        {
            if (!featureEnabled || !isPrimaryMonitorFullscreen || !hasSecondaryMonitor)
            {
                return new FullscreenSecondaryCardDecision(
                    FullscreenSecondaryCardAction.AutoRetract,
                    new FullscreenSecondaryCardState(IsAutoShown: false, DismissedForCurrentFullscreenSession: nextDismissed));
            }

            return new FullscreenSecondaryCardDecision(
                FullscreenSecondaryCardAction.None,
                new FullscreenSecondaryCardState(IsAutoShown: true, DismissedForCurrentFullscreenSession: false));
        }

        if (featureEnabled &&
            isPrimaryMonitorFullscreen &&
            hasSecondaryMonitor &&
            isPlaying &&
            !nextDismissed)
        {
            return new FullscreenSecondaryCardDecision(
                FullscreenSecondaryCardAction.AutoShow,
                new FullscreenSecondaryCardState(IsAutoShown: true, DismissedForCurrentFullscreenSession: false));
        }

        return new FullscreenSecondaryCardDecision(
            FullscreenSecondaryCardAction.None,
            new FullscreenSecondaryCardState(IsAutoShown: false, DismissedForCurrentFullscreenSession: nextDismissed));
    }

    /// <summary>
    /// 使用 <see cref="FullscreenSecondaryCardState"/> 封装评估当前环境输入。
    /// Evaluates runtime signals against a <see cref="FullscreenSecondaryCardState"/> snapshot.
    /// </summary>
    public static FullscreenSecondaryCardDecision Evaluate(
        bool featureEnabled,
        bool isPrimaryMonitorFullscreen,
        bool hasSecondaryMonitor,
        bool isPlaying,
        bool userCardOpen,
        FullscreenSecondaryCardState state) =>
        Evaluate(
            featureEnabled,
            isPrimaryMonitorFullscreen,
            hasSecondaryMonitor,
            isPlaying,
            userCardOpen,
            state.IsAutoShown,
            state.DismissedForCurrentFullscreenSession);

    /// <summary>
    /// 记录用户手动关闭了自动弹出的卡片：本轮主屏全屏结束前抑制重复弹出。
    /// Marks the auto-shown card as manually dismissed by the user for the remainder of the current fullscreen session.
    /// </summary>
    public static FullscreenSecondaryCardState MarkUserDismissed(
        FullscreenSecondaryCardState state,
        bool isPrimaryMonitorFullscreen) =>
        new(IsAutoShown: false, DismissedForCurrentFullscreenSession: isPrimaryMonitorFullscreen);

    /// <summary>
    /// 从当前活跃显示器列表中选择第一个有效的非主显示器（副屏）。
    /// Selects the first active non-primary monitor with valid work-area dimensions, or null when single-monitor.
    /// </summary>
    public static DisplayMonitorInfo? SelectSecondaryMonitor(IReadOnlyList<DisplayMonitorInfo>? monitors)
    {
        if (monitors is null || monitors.Count == 0)
            return null;

        for (int i = 0; i < monitors.Count; i++)
        {
            var monitor = monitors[i];
            if (!monitor.IsPrimary &&
                monitor.WorkArea.Width > 0 &&
                monitor.WorkArea.Height > 0 &&
                double.IsFinite(monitor.WorkArea.Left) &&
                double.IsFinite(monitor.WorkArea.Top))
            {
                return monitor;
            }
        }

        return null;
    }

    /// <summary>判断显示器列表中是否存在可用副屏。 / Returns whether at least one valid secondary monitor is available.</summary>
    public static bool HasSecondaryMonitor(IReadOnlyList<DisplayMonitorInfo>? monitors) =>
        SelectSecondaryMonitor(monitors) is not null;

    /// <summary>
    /// 计算副屏工作区指定角落无裁切的停放坐标（默认右下角，距边缘各留白 24 DIP，小屏时自动夹紧在工作区内）。
    /// Computes a non-clipped corner position inside the secondary monitor work area with the requested inset and corner.
    /// </summary>
    public static Point ComputeSecondaryCornerPosition(
        Rect secondaryWorkArea,
        double cardWidth,
        double cardHeight,
        double inset = DefaultCornerInsetDip,
        SecondaryMonitorCorner corner = SecondaryMonitorCorner.BottomRight)
    {
        double safeInset = double.IsFinite(inset) ? Math.Max(0, inset) : DefaultCornerInsetDip;
        double safeWidth = double.IsFinite(cardWidth) ? Math.Max(0, cardWidth) : 0;
        double safeHeight = double.IsFinite(cardHeight) ? Math.Max(0, cardHeight) : 0;
        SecondaryMonitorCorner safeCorner = Enum.IsDefined(corner) ? corner : SecondaryMonitorCorner.BottomRight;

        bool isLeft = safeCorner is SecondaryMonitorCorner.BottomLeft or SecondaryMonitorCorner.TopLeft;
        bool isTop = safeCorner is SecondaryMonitorCorner.TopLeft or SecondaryMonitorCorner.TopRight;

        double desiredX = isLeft
            ? secondaryWorkArea.Left + safeInset
            : secondaryWorkArea.Right - safeWidth - safeInset;
        double desiredY = isTop
            ? secondaryWorkArea.Top + safeInset
            : secondaryWorkArea.Bottom - safeHeight - safeInset;

        double minX = secondaryWorkArea.Left;
        double maxX = Math.Max(minX, secondaryWorkArea.Right - safeWidth);
        double minY = secondaryWorkArea.Top;
        double maxY = Math.Max(minY, secondaryWorkArea.Bottom - safeHeight);

        return new Point(
            Math.Clamp(desiredX, minX, maxX),
            Math.Clamp(desiredY, minY, maxY));
    }

    /// <summary>
    /// 按目标副屏的有效 DPI 将卡片 DIP 尺寸与留白换算为物理像素，并计算副屏工作区指定角落物理矩形。
    /// Computes the physical-pixel corner placement rect on the target secondary monitor using its effective DPI.
    /// </summary>
    public static Rect ComputePhysicalSecondaryCornerRect(
        DisplayMonitorInfo secondaryMonitor,
        double cardWidthDip,
        double cardHeightDip,
        double insetDip = DefaultCornerInsetDip,
        SecondaryMonitorCorner corner = SecondaryMonitorCorner.BottomRight)
    {
        double scaleX = (secondaryMonitor.DpiX == 0 ? 96u : secondaryMonitor.DpiX) / 96.0;
        double scaleY = (secondaryMonitor.DpiY == 0 ? 96u : secondaryMonitor.DpiY) / 96.0;

        double safeInsetDip = double.IsFinite(insetDip) ? Math.Max(0, insetDip) : DefaultCornerInsetDip;
        double widthPx = Math.Max(0, (double.IsFinite(cardWidthDip) ? cardWidthDip : 0) * scaleX);
        double heightPx = Math.Max(0, (double.IsFinite(cardHeightDip) ? cardHeightDip : 0) * scaleY);
        double insetX = safeInsetDip * scaleX;
        double insetY = safeInsetDip * scaleY;
        SecondaryMonitorCorner safeCorner = Enum.IsDefined(corner) ? corner : SecondaryMonitorCorner.BottomRight;

        bool isLeft = safeCorner is SecondaryMonitorCorner.BottomLeft or SecondaryMonitorCorner.TopLeft;
        bool isTop = safeCorner is SecondaryMonitorCorner.TopLeft or SecondaryMonitorCorner.TopRight;

        var work = secondaryMonitor.WorkArea;
        double desiredX = isLeft
            ? work.Left + insetX
            : work.Right - widthPx - insetX;
        double desiredY = isTop
            ? work.Top + insetY
            : work.Bottom - heightPx - insetY;

        double minX = work.Left;
        double maxX = Math.Max(minX, work.Right - widthPx);
        double minY = work.Top;
        double maxY = Math.Max(minY, work.Bottom - heightPx);

        return new Rect(
            Math.Clamp(desiredX, minX, maxX),
            Math.Clamp(desiredY, minY, maxY),
            widthPx,
            heightPx);
    }
}
