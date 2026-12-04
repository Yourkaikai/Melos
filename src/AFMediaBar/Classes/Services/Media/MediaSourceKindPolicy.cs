using System;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 媒体来源的种类判定：媒体条只管音乐——浏览器（Chromium 系/Gecko 系，含 Comet/Arc/Brave
/// 等 Chromium 派生浏览器的自有 AUMId）的页面音频会话不参与自动选择，永远不会把正在
/// 管理的音乐来源抢走；只有用户在来源菜单里手动选中时才会被管理。
/// Media-source kind rules: the bar manages music only — browser page-audio sessions (Chromium and
/// Gecko families, including Chromium-derived browsers' own AUMIds like Comet/Arc/Brave) never take
/// part in automatic selection and can never steal the bar from a music source; they are managed only
/// when the user picks one by hand from the source menu.
/// </summary>
public static class MediaSourceKindPolicy
{
    internal static readonly string[] NetEaseIdFragments = ["cloudmusic", "netease", "163music"];
    internal static readonly string[] QQMusicIdFragments = ["qqmusic"];
    internal static readonly string[] KugouIdFragments = ["kugou", "kgmusic"];

    internal static bool MatchesSourceId(string? sourceId, string[] fragments) =>
        sourceId is not null && fragments.Any(fragment => sourceId.Contains(fragment, StringComparison.OrdinalIgnoreCase));

    /// <summary>浏览器 AUMId/来源 Id 的识别片段（大小写不敏感的包含匹配）。Chromium 派生浏览器
    /// （Comet、Arc、Brave、Vivaldi、Opera）使用自有 AUMId，单认 chrome/msedge 会漏。
    /// Browser identification fragments (case-insensitive contains). Chromium-derived browsers
    /// (Comet, Arc, Brave, Vivaldi, Opera) carry their own AUMIds — matching only chrome/msedge misses them.</summary>
    public static readonly string[] BrowserIdFragments =
    {
        "chrome", "msedge", "microsoftedge", "firefox", "brave", "vivaldi", "opera", "arc", "comet"
    };

    /// <summary>来源是否为浏览器。/ Whether the source is a browser.</summary>
    public static bool IsBrowser(string sourceId)
    {
        if (string.IsNullOrEmpty(sourceId))
        {
            return false;
        }

        foreach (var fragment in BrowserIdFragments)
        {
            if (sourceId.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>浏览器的家族名（用于会话重建宽限期里的"同一浏览器"判定）；非浏览器返回 null。
    /// The browser's family name (for the same-browser test in the session-recreation grace); null when not a browser.</summary>
    public static string? GetBrowserFamily(string sourceId)
    {
        if (string.IsNullOrEmpty(sourceId))
        {
            return null;
        }

        foreach (var fragment in BrowserIdFragments)
        {
            if (sourceId.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                return fragment;
            }
        }

        return null;
    }

    /// <summary>两个来源是否属于同一浏览器家族。/ Whether both sources belong to the same browser family.</summary>
    public static bool IsSameBrowserSource(string leftSourceId, string rightSourceId)
    {
        var leftFamily = GetBrowserFamily(leftSourceId);
        return leftFamily is not null && string.Equals(leftFamily, GetBrowserFamily(rightSourceId), StringComparison.Ordinal);
    }
}
