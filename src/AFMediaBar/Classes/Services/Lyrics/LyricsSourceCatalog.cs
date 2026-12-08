using AFMediaBar.Resources;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>
/// 歌词来源的词汇表：id、默认优先级顺序与显示名。
/// The vocabulary of lyric sources: ids, the default priority order, and display names.
///
/// 来源 id 就是提供器的 <c>SourceName</c>，它们在设置文件里参与序列化，因此只能追加、不能改名；显示名一律走文案键，
/// 界面因此不会出现内部 id。设置页的来源列表、取词链的顺序与完整层的来源显示都读这里，避免同一份顺序写两遍。
/// A source id is a provider's <c>SourceName</c>; ids take part in settings serialization, so they may only be appended and
/// never renamed, while every display name goes through a text key so the interface never shows an internal id. The settings
/// page's source list, the retrieval chain's order, and the full panel's source line all read this table, which keeps that one
/// order from being written twice.
/// </summary>
public static class LyricsSourceCatalog
{
    /// <summary>网易云来源专用提供器（播放器本身是网易云时按 id 精确取词）。/ The NetEase source-specific provider, retrieving by id while NetEase itself plays.</summary>
    public const string NetEase = "Netease";

    /// <summary>网易云搜索兜底提供器（其他播放器时按曲名与歌手搜索 song id）。/ The NetEase search fallback, which looks the song id up by title and artist for other players.</summary>
    public const string NetEaseSearch = "NeteaseSearch";

    /// <summary>LRCLIB。/ LRCLIB.</summary>
    public const string Lrclib = "LRCLIB";

    /// <summary>QQ 音乐。/ QQ Music.</summary>
    public const string QQMusic = "QQMusic";

    /// <summary>酷狗音乐。/ Kugou Music.</summary>
    public const string Kugou = "Kugou";

    /// <summary>汽水音乐。/ Soda Music.</summary>
    public const string SodaMusic = "SodaMusic";

    /// <summary>
    /// 默认优先级顺序：精确来源在前，模糊搜索在后。
    /// The default priority order: exact sources first, fuzzy searches last.
    /// </summary>
    public static IReadOnlyList<string> DefaultOrder { get; } =
    [
        NetEase,
        QQMusic,
        NetEaseSearch,
        Kugou,
        SodaMusic,
        Lrclib
    ];

    /// <summary>
    /// 判断来源 id 是否已收录。
    /// Decides whether a source id is known.
    /// </summary>
    /// <param name="sourceId">来源 id / Source id.</param>
    public static bool IsKnown(string? sourceId) =>
        !string.IsNullOrWhiteSpace(sourceId) && DefaultOrder.Contains(sourceId.Trim(), StringComparer.Ordinal);

    /// <summary>
    /// 判断媒体来源标识是否为 Apple Music（桌面端或网页版 <c>music.apple.com</c>）。
    /// Determines whether a media source identifier belongs to Apple Music (desktop app or <c>music.apple.com</c> web player).
    /// </summary>
    /// <param name="sourceAppId">媒体来源标识（SMTC AUMId 或播放器名）。/ Media source identifier (SMTC AUMId or player name).</param>
    public static bool IsAppleMusicSource(string? sourceAppId) =>
        !string.IsNullOrWhiteSpace(sourceAppId) &&
        (MediaSourceKindPolicy.MatchesSourceId(sourceAppId, MediaSourceKindPolicy.AppleMusicIdFragments) ||
         sourceAppId.Contains("Apple Music", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 判断媒体来源标识是否为 Spotify（桌面端、微软商店版或网页版 <c>open.spotify.com</c>）。
    /// Determines whether a media source identifier belongs to Spotify (desktop app, Microsoft Store package, or <c>open.spotify.com</c> web player).
    /// </summary>
    /// <param name="sourceAppId">媒体来源标识（SMTC AUMId 或播放器名）。/ Media source identifier (SMTC AUMId or player name).</param>
    public static bool IsSpotifySource(string? sourceAppId) =>
        !string.IsNullOrWhiteSpace(sourceAppId) &&
        MediaSourceKindPolicy.MatchesSourceId(sourceAppId, MediaSourceKindPolicy.SpotifyIdFragments);

    /// <summary>
    /// 判断媒体来源是否属于海外曲库占比高的播放器（涵盖 Apple Music 与 Spotify 桌面端及网页版）。
    /// Determines whether a media source belongs to an international-catalog-heavy player (Apple Music and Spotify desktop/web).
    /// </summary>
    /// <param name="sourceAppId">媒体来源标识（SMTC AUMId 或播放器名）。/ Media source identifier (SMTC AUMId or player name).</param>
    public static bool IsInternationalCatalogSource(string? sourceAppId) =>
        IsAppleMusicSource(sourceAppId) || IsSpotifySource(sourceAppId);

    /// <summary>
    /// 按播放来源返回推荐的歌词源优先级顺序：Apple Music 与 Spotify（含桌面端与网页版）会将 <see cref="Lrclib"/>
    /// 提升至主源梯队（紧邻 <see cref="QQMusic"/>，若无 QQ 音乐则置顶），避免美区或海外曲目因 LRCLIB 沉底而错过匹配。
    /// Returns the recommended lyric source priority order for the given player source: for Apple Music and Spotify
    /// (desktop and web), boosts <see cref="Lrclib"/> alongside primary sources (immediately after <see cref="QQMusic"/>,
    /// or first when QQ Music is absent) instead of leaving it last.
    /// </summary>
    /// <param name="sourceAppId">媒体来源标识。/ Media source identifier.</param>
    /// <param name="baseOrder">基础来源顺序；省略时使用 <see cref="DefaultOrder"/>。/ Base source order; defaults to <see cref="DefaultOrder"/>.</param>
    public static IReadOnlyList<string> GetPreferredOrderForSource(
        string? sourceAppId,
        IReadOnlyList<string>? baseOrder = null)
    {
        var order = (baseOrder ?? DefaultOrder).ToList();
        if (!IsInternationalCatalogSource(sourceAppId) || order.Count <= 1)
        {
            return order;
        }

        var lrclibIndex = order.FindIndex(id => string.Equals(id, Lrclib, StringComparison.Ordinal));
        if (lrclibIndex <= 0)
        {
            return order;
        }

        var qqIndex = order.FindIndex(id => string.Equals(id, QQMusic, StringComparison.Ordinal));
        var targetIndex = qqIndex >= 0 ? Math.Min(qqIndex + 1, order.Count - 1) : 0;
        if (lrclibIndex > targetIndex)
        {
            order.RemoveAt(lrclibIndex);
            order.Insert(targetIndex, Lrclib);
        }

        return order;
    }

    /// <summary>
    /// 清洗歌词检索标题中的网页与播放器后缀（如 <c>- Apple Music</c>、<c>| Apple Music</c>、<c>(Web Player)</c>）。
    /// Strips browser and player suffixes (such as <c>- Apple Music</c>, <c>| Apple Music</c>, <c>(Web Player)</c>) from a lyric lookup title.
    /// </summary>
    /// <param name="title">原始曲目标题。/ Raw track title.</param>
    public static string CleanLookupTitle(string? title) =>
        TrackMetadataNormalizer.StripVideoNoise(title);

    /// <summary>
    /// 取来源的显示名。
    /// Resolves a source's display name.
    ///
    /// 未知 id 原样返回：它只会出现在诊断或旧设置文件里，界面显示原始 id 好过显示一片空白。
    /// An unknown id is returned as-is: it can only come from diagnostics or an old settings file, and showing the raw id beats
    /// showing nothing.
    /// </summary>
    /// <param name="sourceId">来源 id / Source id.</param>
    public static string GetDisplayName(string? sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
        {
            return Translations.Get("Lyrics.Source.Unknown");
        }

        var id = sourceId.Trim();
        var key = $"Lyrics.Source.{id}";
        var text = Translations.Get(key);
        return string.IsNullOrWhiteSpace(text) || string.Equals(text, key, StringComparison.Ordinal) ? id : text;
    }
}
