using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>
/// 按用户的来源设置挑出本次取词要用的提供器：启用了哪些、按什么顺序。
/// Picks the providers one retrieval uses according to the user's source settings: which are enabled and in what order.
///
/// 三条规则：
/// 1. 从未配置（null）表示"全部来源按默认顺序"——旧设置文件与新增来源都能自动生效；
/// 2. 空数组表示用户明确关掉了全部来源，此时不返回任何提供器（一次网络请求都不发）；
/// 3. 非空数组的顺序就是优先级，不做二次排序，用户把某个来源排到最前就是这个意思；未知 id 直接忽略（它来自旧设置文件或
///    已删除的来源），因此它不会让整条链失效。
/// Three rules: never configured (null) means every source in the default order, so an old settings file and a newly added source
/// both keep working; an empty array means the user turned every source off, so no provider is returned and not a single request is
/// sent; and a non-empty array's order is the priority and is never re-sorted, since putting a source first means exactly that,
/// while an unknown id is ignored (it comes from an old settings file or a removed source) rather than invalidating the chain.
/// </summary>
public static class LyricsSourcePolicy
{
    /// <summary>
    /// 解析本次取词要用的提供器。
    /// Resolves the providers one retrieval uses.
    /// </summary>
    /// <param name="providers">全部提供器（组合根构造的默认顺序）/ Every provider in the default order built at the composition root.</param>
    /// <param name="settings">用户的来源设置 / The user's source settings.</param>
    /// <returns>启用的提供器，按用户顺序；用户关掉全部来源时为空 / The enabled providers in the user's order, empty when every source is off.</returns>
    public static IReadOnlyList<ILyricsProvider> ResolveActive(
        IReadOnlyList<ILyricsProvider> providers,
        LyricsSourceSettings settings,
        string? sourceAppId = null) =>
        ResolveActive(providers, settings, sourceAppId, out _);

    internal static IReadOnlyList<ILyricsProvider> ResolveActive(
        IReadOnlyList<ILyricsProvider> providers,
        LyricsSourceSettings settings,
        string? sourceAppId,
        out string? preferred)
    {
        preferred = null;
        ArgumentNullException.ThrowIfNull(providers);
        if (providers.Count == 0)
        {
            return [];
        }

        var enabledIds = settings.Normalize().EnabledSourceIds;
        List<ILyricsProvider> active;
        if (enabledIds is null)
        {
            active = new List<ILyricsProvider>(providers);
        }
        else if (enabledIds.Count == 0)
        {
            return [];
        }
        else
        {
            var byId = new Dictionary<string, ILyricsProvider>(StringComparer.Ordinal);
            foreach (var provider in providers)
            {
                byId.TryAdd(provider.SourceName, provider);
            }

            active = new List<ILyricsProvider>(enabledIds.Count);
            foreach (var id in enabledIds)
            {
                if (byId.TryGetValue(id, out var provider) && !active.Contains(provider))
                {
                    active.Add(provider);
                }
            }
        }

        // 播放器感知直通提权：当识别到特定播放器时，将该平台的原生歌词源无条件提升至第一位，消除跨平台搜索与网络等待。
        // Session-aware elevation: when an active player is recognized, promote its native source to first place.
        var nativeSource = ResolvePreferredSourceName(sourceAppId);
        if (nativeSource == LyricsSourceCatalog.NetEase && !active.Any(p => p.SourceName == LyricsSourceCatalog.NetEase))
            nativeSource = LyricsSourceCatalog.NetEaseSearch;
        if (nativeSource is not null)
        {
            var index = active.FindIndex(p => string.Equals(p.SourceName, nativeSource, StringComparison.Ordinal));
            if (index >= 0) preferred = nativeSource;
            if (index > 0)
            {
                var provider = active[index];
                active.RemoveAt(index);
                active.Insert(0, provider);
            }
        }
        else if (LyricsSourceCatalog.IsInternationalCatalogSource(sourceAppId))
        {
            // Apple Music 与 Spotify（含桌面端与网页版）海外发行曲目比例高：将已启用的 LRCLIB 提升至主源梯队（紧邻 QQ 音乐），
            // 不设 preferred 以保留 QQ 音乐高分逐字歌词优先权。
            // Apple Music and Spotify desktop/web frequently play international catalog tracks: boost enabled LRCLIB alongside
            // primary sources (right after QQMusic) without overriding verified word-synced matches.
            var lrclibIndex = active.FindIndex(p => string.Equals(p.SourceName, LyricsSourceCatalog.Lrclib, StringComparison.Ordinal));
            if (lrclibIndex > 0)
            {
                var qqIndex = active.FindIndex(p => string.Equals(p.SourceName, LyricsSourceCatalog.QQMusic, StringComparison.Ordinal));
                var targetIndex = qqIndex >= 0 ? Math.Min(qqIndex + 1, active.Count - 1) : 0;
                if (lrclibIndex > targetIndex)
                {
                    var lrclib = active[lrclibIndex];
                    active.RemoveAt(lrclibIndex);
                    active.Insert(targetIndex, lrclib);
                }
            }
        }

        return active;
    }

    /// <summary>根据 SMTC 标识识别播放器所属曲库。/ Identifies the player's catalog from its SMTC identifier.</summary>
    public static string? ResolvePreferredSourceName(string? sourceAppId)
    {
        if (MediaSourceKindPolicy.MatchesSourceId(sourceAppId, MediaSourceKindPolicy.QQMusicIdFragments) ||
            MediaSourceKindPolicy.MatchesSourceId(sourceAppId, MediaSourceKindPolicy.BodianIdFragments) ||
            MediaSourceKindPolicy.MatchesSourceId(sourceAppId, MediaSourceKindPolicy.KuwoIdFragments))
            return LyricsSourceCatalog.QQMusic;
        if (MediaSourceKindPolicy.MatchesSourceId(sourceAppId, MediaSourceKindPolicy.NetEaseIdFragments))
            return LyricsSourceCatalog.NetEase;
        if (MediaSourceKindPolicy.MatchesSourceId(sourceAppId, MediaSourceKindPolicy.KugouIdFragments))
            return LyricsSourceCatalog.Kugou;
        if (MediaSourceKindPolicy.MatchesSourceId(sourceAppId, MediaSourceKindPolicy.SodaMusicIdFragments))
            return LyricsSourceCatalog.SodaMusic;
        return null;
    }
}
