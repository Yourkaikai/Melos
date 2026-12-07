using AFMediaBar.Classes.Settings;
using Lyricify.Lyrics.Searchers.Helpers;

namespace AFMediaBar.Classes.Services.QQMusic;

/// <summary>
/// 「把红心点到哪首歌」的把关规则。歌词匹配错一句只是那一句译文不对；红心点错是写操作，会真的进入
/// 用户的「我喜欢」列表，因此这里的门槛比歌词更高：跟随用户设置的匹配严格度，但**下限是 High**——
/// Balanced 档在歌词里是 High，在红心里也是 High，用户即使在歌词页选了 Exact 也不会被强制降到宽松档。
/// The gate deciding which song receives the heart. A wrong lyric match only mistranslates one line; a wrong heart is a write
/// that really lands in the user's "I like" list, so the bar here is higher than for lyrics: the user's match strictness is
/// followed but **floored at High** — Balanced maps to High for lyrics and for hearts alike, and choosing Exact on the lyrics
/// page never drags hearts down to a looser level.
/// </summary>
public static class QQMusicFavoriteMatchPolicy
{
    /// <summary>
    /// 红心要求的最低匹配等级：Exact → Perfect、Strict → VeryHigh、Balanced → High。
    /// 正在 QQ 音乐客户端播放时放宽到 Medium：歌已在其曲库里，切歌瞬间时长滞后常把 High 打成 Medium，
    /// 若仍按 High 拒收，红心会永久停在 NoMatch（同时歌词侧 Medium 降级却能命中）。
    /// The minimum match level for a heart: Exact → Perfect, Strict → VeryHigh, Balanced → High.
    /// When the track is playing inside the QQ Music client, the bar drops to Medium: the song is already in that
    /// catalog, and a stale duration at track-switch often scores High as Medium — keeping the High bar would leave
    /// the heart stuck on NoMatch while the lyrics path still hits via its Medium fallback.
    /// </summary>
    public static CompareHelper.MatchType ToMinimumMatch(
        LyricsMatchStrictness strictness,
        bool playingFromQqMusic = false)
    {
        if (playingFromQqMusic)
        {
            return CompareHelper.MatchType.Medium;
        }

        return strictness switch
        {
            LyricsMatchStrictness.Exact => CompareHelper.MatchType.Perfect,
            LyricsMatchStrictness.Strict => CompareHelper.MatchType.VeryHigh,
            _ => CompareHelper.MatchType.High
        };
    }

    /// <summary>
    /// 复核搜索器返回的匹配是否达标。搜索器在智能降级路径里可能返回低于调用方门槛的结果
    /// （清洗曲名后按 Medium 重试），那是歌词场景的有意行为——红心场景在这里把结果重新审一遍，
    /// 达不到门槛宁可显示"未识别"也不点亮红心。
    /// Re-checks the searcher's match against the bar. The searcher may return a result below the caller's threshold on its
    /// smart-fallback path (retrying at Medium after cleaning the title) — deliberate for lyrics, but hearts re-audit the
    /// result here: below the bar it shows "not identified" rather than lighting up the heart.
    /// </summary>
    /// <remarks>
    /// 库的 MatchType 枚举把 NoMatch 放在**末尾**（数值最大），直接 `value >= minimumMatch` 会把"没有匹配"
    /// 当成最高档放行——这是写操作的闸门，必须显式排除 NoMatch。
    /// The library's MatchType enum puts NoMatch **last** (highest value), so a plain `value >= minimumMatch` would wave
    /// "no match" through as the top tier — on a write gate, NoMatch has to be excluded explicitly.
    /// </remarks>
    /// <param name="matchType">搜索器标注的匹配等级；未知视为未达标。/ The match level the searcher stamped; unknown counts as below the bar.</param>
    /// <param name="minimumMatch">门槛等级。/ The bar.</param>
    public static bool IsAcceptable(CompareHelper.MatchType? matchType, CompareHelper.MatchType minimumMatch) =>
        matchType is { } value
        && value != CompareHelper.MatchType.NoMatch
        && value >= minimumMatch;

    /// <summary>
    /// 复核新版四维曲目评分结果是否达到红心写入门槛：QQ 客户端内播放时（已通过版本守卫与歌手重叠闸门）允许
    /// <see cref="QQMusicTrackMatchConfidence.Medium"/> 及以上；外部来源严格遵循用户设置的匹配严格度。
    /// Audits a four-dimension track match score against the heart write gate: native QQ Music playback accepts
    /// <see cref="QQMusicTrackMatchConfidence.Medium"/> and above once all hard safety gates pass; external sources
    /// strictly follow the user's configured match strictness.
    /// </summary>
    public static bool IsAcceptableScore(
        QQMusicTrackMatchScore? score,
        LyricsMatchStrictness strictness,
        bool playingFromQqMusic = false,
        double? queryDurationSeconds = null) =>
        score is not null &&
        QQMusicTrackMatchScorer.IsAcceptableForPolicy(score, strictness, playingFromQqMusic, queryDurationSeconds);
}
