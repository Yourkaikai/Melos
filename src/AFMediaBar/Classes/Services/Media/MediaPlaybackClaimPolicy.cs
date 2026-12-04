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

    /// <summary>时间轴是否新鲜（有更新记录且落在新鲜窗口内）。从未更新过时间轴的会话（默认零值）一律不新鲜。
    /// Whether the timeline is fresh (updated at all and within the window); a session that never updated its timeline (default zero value) is never fresh.</summary>
    public static bool IsTimelineFresh(DateTimeOffset timelineLastUpdated, DateTimeOffset now) =>
        timelineLastUpdated != default &&
        now - timelineLastUpdated <= FreshClaimWindow;

    /// <summary>"正在播放"宣称是否可信：宣称本身为 Playing 且时间轴新鲜。
    /// Whether a playing claim is trusted: the claim says Playing and the timeline is fresh.</summary>
    public static bool IsPlayingClaimTrusted(bool claimedPlaying, DateTimeOffset timelineLastUpdated, DateTimeOffset now) =>
        claimedPlaying && IsTimelineFresh(timelineLastUpdated, now);
}
