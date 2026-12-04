namespace AFMediaBar.Classes.Services.QQMusic;

/// <summary>
/// 红心曲目识别的去重键。切歌瞬间 SMTC 常先带着上一首的时长上报新曲名，若键不含时长，
/// 一次 NoMatch 会把整首歌锁死，即使几秒后时长纠正也无法重试——这正是「Somebody Like You」等曲红心发灰的根因。
/// Dedup key for heart track resolution. At a track switch SMTC often reports the new title with the previous track's
/// duration; without duration in the key, one NoMatch locks the whole track out of retries even after duration settles —
/// the root cause of hearts staying grey on tracks like "Somebody Like You".
/// </summary>
public static class QQMusicFavoriteResolveKey
{
    /// <summary>
    /// 拼出去重键：来源 + 曲名 + 歌手 + 时长桶（秒，四舍五入；未知为 0）。
    /// Builds the dedup key: source + title + artist + duration bucket (seconds, rounded; 0 when unknown).
    /// </summary>
    public static string Build(string sourceId, string title, string artist, double durationSeconds)
    {
        var durationBucket = durationSeconds > 0.5 ? (int)Math.Round(durationSeconds) : 0;
        return $"{sourceId}\u001f{title}\u001f{artist}\u001f{durationBucket}";
    }

    /// <summary>
    /// 当前 SMTC 来源是否就是 QQ 音乐客户端（正在 QQ 里播的歌必然在其曲库里）。
    /// Whether the current SMTC source is the QQ Music client (a track playing inside QQ is in its catalog by definition).
    /// </summary>
    public static bool IsQqMusicSource(string? sourceId) =>
        !string.IsNullOrWhiteSpace(sourceId) &&
        sourceId.Contains("qqmusic", StringComparison.OrdinalIgnoreCase);
}
