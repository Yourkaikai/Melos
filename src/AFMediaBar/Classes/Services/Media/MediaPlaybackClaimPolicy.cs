using System;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// "正在播放"宣称的可信度判定：SMTC 的 Playing 宣称必须有实时佐证才算数——
/// 真正在播的来源每秒都在刷新时间轴（位置推进 → LastUpdatedTime 更新），
/// 而浏览器页面停播后仍会长期谎报 Playing（实测：时间轴停在 0:00/0:00 从不更新），
/// 这个谎报曾把自动跟随永久钉死在一个死会话上，真正的音乐在响它也不切回去。
/// Trust test for a "playing" claim: an SMTC Playing claim only counts while the timeline backs it up —
/// a genuinely playing source refreshes its timeline every second (position advances → LastUpdatedTime
/// updates), while a browser page keeps claiming Playing long after its audio stopped (measured: timeline
/// frozen at 0:00/0:00, never updates). That stale claim used to pin auto-follow to a dead session forever
/// while real music was audibly playing.
/// </summary>
public static class MediaPlaybackClaimPolicy
{
    /// <summary>
    /// 宣称的新鲜窗口：播放中来源的时间轴更新节奏是秒级（QQ 音乐的状态回声滞后约 10 秒，
    /// 但时间轴持续更新），15 秒盖过最慢的更新节奏与一次状态回声；超过即视为"没有佐证的宣称"。
    /// Freshness window: playing sources refresh their timeline at second cadence (QQ Music's status echo
    /// lags ~10 s but its timeline keeps updating), so 15 s covers the slowest rhythm plus one echo; past
    /// that the claim has no evidence behind it.
    /// </summary>
    public static readonly TimeSpan FreshClaimWindow = TimeSpan.FromSeconds(15);

    /// <summary>
    /// WinRT <c>Windows.Foundation.DateTime</c> 的零值纪元（1601-01-01 UTC）。
    /// 未曾调用 <c>UpdateTimelineProperties</c> 的 SMTC 会话在 C#/WinRT 中常返回此值而非 <c>default</c>（0001-01-01）。
    /// WinRT <c>Windows.Foundation.DateTime</c> zero epoch (1601-01-01 UTC), which C#/WinRT projects for
    /// SMTC sessions that never called <c>UpdateTimelineProperties</c>.
    /// </summary>
    public static readonly DateTimeOffset WinRtEpoch = DateTimeOffset.FromFileTime(0);

    /// <summary>
    /// 判断时间轴更新时间是否为"从未上报"的零值（兼容 .NET <c>default</c> 与 WinRT FileTime 零值 1601-01-01）。
    /// Checks whether a timeline timestamp represents an unset/never-reported value (both .NET <c>default</c> and WinRT FileTime epoch 1601-01-01).
    /// </summary>
    public static bool IsUnsetTimelineTimestamp(DateTimeOffset timelineLastUpdated) =>
        timelineLastUpdated == default || timelineLastUpdated <= WinRtEpoch;

    /// <summary>时间轴是否新鲜（有更新记录且落在新鲜窗口内）。从未更新过时间轴的会话（默认零值或 WinRT 零纪元）一律不新鲜。
    /// Whether the timeline is fresh (updated at all and within the window); a session that never updated its timeline (default zero or WinRT epoch) is never fresh.</summary>
    public static bool IsTimelineFresh(DateTimeOffset timelineLastUpdated, DateTimeOffset now) =>
        !IsUnsetTimelineTimestamp(timelineLastUpdated) &&
        timelineLastUpdated - now <= TimeSpan.FromSeconds(2) && now - timelineLastUpdated <= FreshClaimWindow;

    /// <summary>"正在播放"宣称是否可信：宣称本身为 Playing 且时间轴新鲜。
    /// Whether a playing claim is trusted: the claim says Playing and the timeline is fresh.</summary>
    public static bool IsPlayingClaimTrusted(bool claimedPlaying, DateTimeOffset timelineLastUpdated, DateTimeOffset now) =>
        claimedPlaying && IsTimelineFresh(timelineLastUpdated, now);

    /// <summary>
    /// "正在播放"宣称的完整可信度判定：优先用新鲜时间轴佐证；对从未上报 SMTC 时间轴的
    /// 非浏览器桌面音乐播放器（如默认配置下的 foobar2000，其 <c>Duration &lt;= 0</c> 且
    /// <c>LastUpdatedTime</c> 为零值/WinRT 1601 零纪元），若系统 WASAPI 音频会话确认该进程当前处于活动输出状态，
    /// 也视为可信播放。浏览器标签页和已停止更新的过期时间轴永不享受该豁免。
    /// Full playing-claim trust check: prefers a fresh timeline; for non-browser desktop music players
    /// that never publish SMTC timeline properties (such as stock foobar2000 with <c>Duration &lt;= 0</c>
    /// and an unset/WinRT-epoch <c>LastUpdatedTime</c>), falls back to verifying an active WASAPI audio session.
    /// Browser tabs and stale timelines never qualify for this fallback.
    /// </summary>
    public static bool IsPlayingClaimTrusted(
        bool claimedPlaying,
        DateTimeOffset timelineLastUpdated,
        double durationSeconds,
        bool isBrowser,
        bool hasActiveAudioSession,
        DateTimeOffset now)
    {
        if (!claimedPlaying)
        {
            return false;
        }

        if (IsTimelineFresh(timelineLastUpdated, now))
        {
            return true;
        }

        return hasActiveAudioSession && CanVerifyByAudio(timelineLastUpdated, durationSeconds, isBrowser, null);
    }

    // BUG-938: a positive length without a timestamp is not a running clock.
    // Only the native Store session can use Apple's audio owners to bridge that gap.
    internal static bool CanVerifyByAudio(DateTimeOffset lastUpdated, double duration, bool isBrowser, string? sourceId) =>
        !isBrowser && IsUnsetTimelineTimestamp(lastUpdated) &&
        (duration <= 0 || NativeMediaTransport.IsStoreAppleMusic(sourceId));
}
