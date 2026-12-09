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
    internal static readonly string[] NetEaseIdFragments = ["cloudmusic", "netease", "163music", "music.163"];
    internal static readonly string[] QQMusicIdFragments = ["qqmusic", "y.qq.com", "music.qq.com"];
    internal static readonly string[] KugouIdFragments = ["kugou", "kgmusic"];
    internal static readonly string[] KuwoIdFragments = ["kwmusic", "kuwo"];
    internal static readonly string[] BodianIdFragments = ["bodian_pc", "bodian"];
    internal static readonly string[] SodaMusicIdFragments = ["sodamusic", "qishui"];
    internal static readonly string[] LxMusicIdFragments = ["lx-music", "cn.toside.music"];
    internal static readonly string[] AnyListenIdFragments = ["any-listen", "anylisten"];
    internal static readonly string[] AimpIdFragments = ["aimp"];
    internal static readonly string[] FoobarIdFragments = ["foobar"];
    internal static readonly string[] MusicBeeIdFragments = ["musicbee"];
    internal static readonly string[] MusicPlayer2IdFragments = ["musicplayer2"];
    internal static readonly string[] SaltPlayerIdFragments = ["saltplayer", "moriafly"];
    internal static readonly string[] AppleMusicIdFragments = ["applemusic", "appleinc.applemusic", "music.apple"];
    internal static readonly string[] YesPlayMusicIdFragments = ["yesplaymusic"];
    internal static readonly string[] CiderIdFragments = ["cider"];
    internal static readonly string[] TidalIdFragments = ["tidal"];
    internal static readonly string[] QobuzIdFragments = ["qobuz"];
    internal static readonly string[] DeezerIdFragments = ["deezer"];
    internal static readonly string[] SoundCloudIdFragments = ["soundcloud"];
    internal static readonly string[] SpotifyIdFragments = ["spotify", "open.spotify", "spotify-web"];
    internal static readonly string[] SpotifyWebIdFragments = ["open.spotify", "spotify-web"];
    internal static readonly string[] YouTubeMusicIdFragments =
    [
        "cinhimbnkkaeohfgghhklpknlkffjgod",
        "youtube-music",
        "youtubemusic",
        "music.youtube",
        "ytmdesktop",
        "pear-desktop"
    ];

    internal static readonly string[] DedicatedMusicWebAppIdFragments =
    [
        "music.apple",
        "open.spotify",
        "spotify-web",
        "music.163",
        "y.qq.com",
        "music.qq.com",
        "cider",
        "tidal",
        "qobuz",
        "deezer",
        "soundcloud"
    ];

    internal static readonly string[] QuarkCloudDriveQualifierFragments = ["clouddrive", "drive", "pan", "disk", "cloud"];

    internal static bool MatchesSourceId(string? sourceId, string[] fragments) =>
        sourceId is not null && fragments.Any(fragment => sourceId.Contains(fragment, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 判断来源是否为夸克网盘等非浏览器夸克客户端（如 <c>QuarkCloudDrive</c>），避免其因包含 <c>quark</c> 片段而被误判为夸克浏览器。
    /// Determines whether a source is a non-browser Quark desktop client such as Quark Cloud Drive (<c>QuarkCloudDrive</c>),
    /// preventing it from matching the generic <c>quark</c> browser fragment.
    /// </summary>
    internal static bool IsQuarkCloudDrive(string? sourceId) =>
        !string.IsNullOrWhiteSpace(sourceId) &&
        sourceId.Contains("quark", StringComparison.OrdinalIgnoreCase) &&
        !sourceId.Contains("quarkbrowser", StringComparison.OrdinalIgnoreCase) &&
        MatchesSourceId(sourceId, QuarkCloudDriveQualifierFragments);

    /// <summary>
    /// 判断来源是否为专用音乐 Web 应用或 PWA（如 YouTube Music / Apple Music / Spotify / 网易云 / QQ 音乐 PWA 或独立封装客户端）。
    /// 这类应用即使借用 Chrome/Edge 的代理 AUMId，也按独立音乐播放器对待，不归类为普通浏览器页面音频。
    /// Determines whether a source is a dedicated music web app or PWA (such as YouTube Music, Apple Music, Spotify,
    /// NetEase, or QQ Music PWAs and desktop wrappers). Even when hosted through a Chromium proxy AUMId, these count
    /// as music players rather than generic browser audio.
    /// </summary>
    public static bool IsDedicatedMusicWebApp(string? sourceId) =>
        !string.IsNullOrWhiteSpace(sourceId) &&
        (MatchesSourceId(sourceId, YouTubeMusicIdFragments) || MatchesSourceId(sourceId, DedicatedMusicWebAppIdFragments));

    /// <summary>
    /// 将已知播放器的多个 AUMId 变体归一化到同一家族名（例如 <c>cloudmusic</c> 与 <c>cloudmusic.exe</c>、
    /// <c>kugou</c> 与 <c>KuGou.exe</c>），未知来源返回 <see langword="null"/>。
    /// Normalizes known player AUMId variants to a canonical family identifier (for example <c>cloudmusic</c> and
    /// <c>cloudmusic.exe</c>, or <c>kugou</c> and <c>KuGou.exe</c>); returns <see langword="null"/> for unknown sources.
    /// </summary>
    public static string? TryResolveCanonicalFamily(string? sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
        {
            return null;
        }

        if (MatchesSourceId(sourceId, YouTubeMusicIdFragments)) return "youtubemusic";
        if (MatchesSourceId(sourceId, NetEaseIdFragments)) return "netease";
        if (MatchesSourceId(sourceId, QQMusicIdFragments)) return "qqmusic";
        if (MatchesSourceId(sourceId, KugouIdFragments)) return "kugou";
        if (MatchesSourceId(sourceId, KuwoIdFragments)) return "kuwo";
        if (MatchesSourceId(sourceId, BodianIdFragments)) return "bodian";
        if (MatchesSourceId(sourceId, SodaMusicIdFragments)) return "sodamusic";
        if (MatchesSourceId(sourceId, LxMusicIdFragments)) return "lxmusic";
        if (MatchesSourceId(sourceId, AnyListenIdFragments)) return "anylisten";
        if (MatchesSourceId(sourceId, AimpIdFragments)) return "aimp";
        if (MatchesSourceId(sourceId, FoobarIdFragments)) return "foobar2000";
        if (MatchesSourceId(sourceId, MusicBeeIdFragments)) return "musicbee";
        if (MusicPlayer2ClientControls.IsMusicPlayer2Source(sourceId)) return "musicplayer2";
        if (MatchesSourceId(sourceId, SaltPlayerIdFragments)) return "saltplayer";
        if (MatchesSourceId(sourceId, AppleMusicIdFragments)) return "applemusic";
        if (MatchesSourceId(sourceId, YesPlayMusicIdFragments)) return "yesplaymusic";
        if (MatchesSourceId(sourceId, SpotifyIdFragments)) return "spotify";
        if (MatchesSourceId(sourceId, CiderIdFragments)) return "cider";
        if (MatchesSourceId(sourceId, TidalIdFragments)) return "tidal";
        if (MatchesSourceId(sourceId, QobuzIdFragments)) return "qobuz";
        if (MatchesSourceId(sourceId, DeezerIdFragments)) return "deezer";
        if (MatchesSourceId(sourceId, SoundCloudIdFragments)) return "soundcloud";
        return null;
    }

    /// <summary>浏览器 AUMId/来源 Id 的识别片段（大小写不敏感的包含匹配）。Chromium/Gecko 派生浏览器
    /// （Comet、Arc、Brave、Vivaldi、Opera、QQ 浏览器、360、夸克、Ego 等）使用自有 AUMId，单认 chrome/msedge 会漏。
    /// Browser identification fragments (case-insensitive contains). Chromium and Gecko derivatives
    /// (Comet, Arc, Brave, Vivaldi, Opera, QQBrowser, 360, Quark, Ego, etc.) carry their own AUMIds.</summary>
    public static readonly string[] BrowserIdFragments =
    {
        "chrome", "msedge", "microsoftedge", "firefox", "brave", "vivaldi", "opera", "arc", "comet", "zen", "floorp",
        "chromium", "qqbrowser", "360chrome", "360se", "sogouexplorer", "quark", "librewolf", "waterfox", "ego"
    };

    /// <summary>来源是否为浏览器（专用音乐 PWA/客户端与夸克网盘等非浏览器应用除外）。/ Whether the source is a browser (excluding dedicated music PWAs/apps and non-browser clients such as Quark Cloud Drive).</summary>
    public static bool IsBrowser(string sourceId) => GetBrowserFamily(sourceId) is not null;

    // Windows playback type describes the stream, not whether the source is an integrated music player.
    internal static bool IsBlockedSource(string? sourceId) =>
        sourceId?.Contains("quark", StringComparison.OrdinalIgnoreCase) == true ||
        TryResolveCanonicalFamily(sourceId) is null;

    // Keep established music apps (including their music-video modes) and the existing browser policy.
    // Native video/image sessions must not obtain the desktop music priority just by not being a browser.
    internal static bool IsExcludedFromAutomaticSelection(
        string sourceId, Windows.Media.MediaPlaybackType? playbackType)
    {
        if (IsBlockedSource(sourceId)) return true;

        if (IsDedicatedMusicWebApp(sourceId) || TryResolveCanonicalFamily(sourceId) is not null || IsBrowser(sourceId))
        {
            return false;
        }

        return playbackType is Windows.Media.MediaPlaybackType.Video or Windows.Media.MediaPlaybackType.Image;
    }


    /// <summary>浏览器的家族名（用于会话重建宽限期里的"同一浏览器"判定）；非浏览器返回 null。
    /// The browser's family name (for the same-browser test in the session-recreation grace); null when not a browser.</summary>
    public static string? GetBrowserFamily(string sourceId)
    {
        if (string.IsNullOrEmpty(sourceId) || IsDedicatedMusicWebApp(sourceId))
        {
            return null;
        }

        foreach (var fragment in BrowserIdFragments)
        {
            if (sourceId.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(fragment, "quark", StringComparison.OrdinalIgnoreCase) && IsQuarkCloudDrive(sourceId))
                {
                    continue;
                }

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
