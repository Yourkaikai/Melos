namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>
/// 判断一次媒体快照是否值得发起取词。
/// Decides whether one media snapshot is worth starting a lyric retrieval for.
///
/// Windows 的 SMTC 在切歌时会先发一条瞬态快照：标题已经是下一首，可 position 还停在上一首的末尾
/// （实测 <c>"Eldest Daughter" pos=212.1/212.8</c>，约 0.5 秒后才变成真正的下一首）。此时以"新标题"为键的
/// 检索会对一首根本没播的歌白跑一次网络请求，结果取回来又被下一条快照丢掉。一首播到 99% 才第一次被看到的歌，
/// 即使取到词也来不及显示，因此末尾窗口内一律不取；时长未知的会话（duration &lt;= 0）没有末尾可言，照常取词。
/// Windows's SMTC publishes a transient snapshot on every track change: the title already names the next track while the position is
/// still the previous one's end (measured as <c>"Eldest Daughter" pos=212.1/212.8</c>, replaced by the real next track about
/// 0.5&nbsp;s later). Keyed on that new title, a retrieval wastes one request on a track that never started playing and the result is
/// dropped by the following snapshot anyway. A track first seen at 99% of its duration cannot display lyrics in time even when the
/// retrieval succeeds, so the end-of-track window is never fetched; a session with an unknown duration has no end to compare against
/// and is fetched as usual.
/// </summary>
public static class LyricsFetchGatePolicy
{
    /// <summary>
    /// 末尾不取词的窗口宽度（秒）。
    /// Width of the end-of-track window that is not fetched, in seconds.
    /// </summary>
    public const double EndOfTrackWindowSeconds = 2;

    /// <summary>
    /// 参与末尾判定的最小进度（秒）：短于它的会话即使落在窗口内也照常取词。
    /// Smallest position that takes part in the end-of-track check: a session shorter than this is fetched even when it lands inside
    /// the window.
    /// </summary>
    public const double MinimumPositionSeconds = 10;

    /// <summary>
    /// 该进度是否值得发起取词。
    /// Whether this position is worth starting a retrieval for.
    /// </summary>
    /// <param name="positionSeconds">时间轴原始进度（秒）/ The raw timeline position in seconds.</param>
    /// <param name="durationSeconds">时长（秒），非正数表示未知 / The duration in seconds, non-positive meaning unknown.</param>
    /// <returns>落在末尾窗口内为 false，其余（含时长未知）为 true / False inside the end-of-track window, true otherwise, unknown duration included.</returns>
    public static bool ShouldFetch(double positionSeconds, double durationSeconds)
    {
        return !(durationSeconds > 0
                 && positionSeconds > MinimumPositionSeconds
                 && positionSeconds >= durationSeconds - EndOfTrackWindowSeconds);
    }
}
