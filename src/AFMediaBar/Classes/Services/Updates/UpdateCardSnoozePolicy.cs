using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services.Updates;

/// <summary>
/// 新版本流光更新卡片的自动展示与“稍后再更”暂缓策略。
///
/// 本策略保持纯函数与零时钟依赖：调用方显式传入当前 UTC 时间、全屏占用标记与本次会话展示记录，
/// 既能让主窗口避免在全屏游戏/视频期间打扰用户，也让“24 小时内不再重复弹出同一版本，但遇到更新的新版本立即恢复提示”
/// 具备完全可单测的确定性行为。
/// Presentation and "snooze" suppression policy for the floating update invitation card.
///
/// Kept pure and clock-injected: callers pass the current UTC timestamp, fullscreen state, and per-session flag explicitly,
/// so the host never interrupts fullscreen games or videos while snoozing a specific version for 24 hours remains completely
/// deterministic and unit-testable.
/// </summary>
public static class UpdateCardSnoozePolicy
{
    /// <summary>点击“稍后再更”后的默认暂缓时长（24 小时）。/ Default snooze duration after clicking "Remind me later" (24 hours).</summary>
    public static readonly TimeSpan DefaultSnoozeDuration = TimeSpan.FromHours(24);

    /// <summary>
    /// 判断当前时刻是否应当向用户自动呈现更新邀请卡片。
    /// Determines whether the floating update invitation card should be presented right now.
    /// </summary>
    /// <param name="state">当前更新服务状态。/ Current state published by the update service.</param>
    /// <param name="settings">当前持久化的更新设置。/ Persisted update settings.</param>
    /// <param name="nowUtc">当前 UTC 时间。/ Current UTC timestamp.</param>
    /// <param name="isFullscreenAppActive">前景是否存在全屏独占应用或游戏。/ Whether a fullscreen app or game is currently active.</param>
    /// <param name="alreadyPresentedThisSession">本次应用运行期间是否已经展示过更新卡片。/ Whether the update card has already been shown during this session.</param>
    /// <returns>满足全部条件且未被暂缓时返回 true，否则返回 false。/ True when the card should be presented, false otherwise.</returns>
    public static bool ShouldPresentUpdateCard(
        UpdateState state,
        UpdateSettings settings,
        DateTimeOffset nowUtc,
        bool isFullscreenAppActive,
        bool alreadyPresentedThisSession)
    {
        if (state is null ||
            isFullscreenAppActive ||
            alreadyPresentedThisSession ||
            state.Phase is not (UpdatePhase.Available or UpdatePhase.Ready))
        {
            return false;
        }

        if (state.IsSkipped ||
            state.IsInstallBlocked ||
            string.IsNullOrWhiteSpace(state.AvailableVersion))
        {
            return false;
        }

        return ResolveDeferral(settings, state.AvailableVersion, nowUtc) is null;
    }

    // Apply the same absolute deadline to the invitation and to automatic installation.
    // Moving the clock backwards must not turn a deferral into approval to install.
    internal static UpdateInstallDeferral? ResolveDeferral(UpdateSettings settings, string? version, DateTimeOffset nowUtc)
    {
        if (settings.PendingInstallDeferral is { } pending && pending.UntilUtc > nowUtc &&
            UpdateVersionPolicy.IsSameVersion(pending.Version, version))
            return pending;

        return settings.SnoozedUntilUtc is { } until && until > nowUtc &&
            UpdateVersionPolicy.IsSameVersion(settings.SnoozedVersion, version)
                ? new UpdateInstallDeferral(version!, until) : null;
    }

    internal static UpdateSettings Snooze(UpdateSettings current, UpdateState state, DateTimeOffset nowUtc)
    {
        var version = state.AvailableVersion;
        if (state.IsAutomaticInstall && current.SnoozedUntilUtc > nowUtc &&
            !UpdateVersionPolicy.IsSameVersion(current.SnoozedVersion, version))
        {
            // Extending a package delay must likewise leave a different reminder intact.
            return current with { PendingInstallDeferral = new UpdateInstallDeferral(version!, nowUtc + DefaultSnoozeDuration) };
        }

        var pending = state.DeferredInstall ?? current.PendingInstallDeferral;
        return CreateSnoozedSettings(current, version, nowUtc) with
        {
            PendingInstallDeferral = pending?.UntilUtc > nowUtc && !UpdateVersionPolicy.IsSameVersion(pending.Version, version)
                ? pending : null
        };
    }

    /// <summary>
    /// 基于现有更新设置构造一份将指定版本暂缓提示的新设置并归一化。
    /// Creates a normalized <see cref="UpdateSettings"/> snapshot that snoozes the specified version until the deadline.
    /// </summary>
    /// <param name="current">当前更新设置。/ Current update settings.</param>
    /// <param name="version">要暂缓的版本号；为空时归一化会同时清空截止时间。/ Version to snooze; blank values clear the snooze deadline during normalization.</param>
    /// <param name="nowUtc">当前 UTC 时间。/ Current UTC timestamp.</param>
    /// <param name="duration">可选暂缓时长；为 null 时使用 <see cref="DefaultSnoozeDuration"/>。/ Optional snooze duration; defaults to <see cref="DefaultSnoozeDuration"/>.</param>
    /// <returns>归一化后的更新设置。/ Normalized update settings with snooze state applied.</returns>
    public static UpdateSettings CreateSnoozedSettings(
        UpdateSettings current,
        string? version,
        DateTimeOffset nowUtc,
        TimeSpan? duration = null)
    {
        var effectiveDuration = duration ?? DefaultSnoozeDuration;
        return (current with
        {
            SnoozedVersion = version,
            SnoozedUntilUtc = nowUtc + effectiveDuration
        }).Normalize();
    }
}
