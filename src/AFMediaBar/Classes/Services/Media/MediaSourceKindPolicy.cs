using System;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 媒体来源的种类判定：默认仅接收内置支持的音乐播放器、专用音乐 PWA 与已核验的 YouTube Music 网页来源；
/// 浏览器普通网页与其他播放器仅在用户于设置中显式开启放行后才列入可选来源，且普通浏览器、夸克、抖音与视频流永不参与自动接管。
/// Media-source kind rules: by default Melos routes only integrated supported music players, dedicated music PWAs, and
/// verified YouTube Music web tabs; generic browser tabs and other players enter selectable sources only when explicitly
/// opted in from settings, and generic browsers, Quark, Douyin, and video/image streams never participate in automatic takeover.
/// </summary>
public static class MediaSourceKindPolicy
{
    internal static readonly string[] NetEaseIdFragments = ["cloudmusic", "netease", "163music", "music.163", "lhcgghjljfebdbicadjanajjcddjjoef"];
    internal static readonly string[] QQMusicIdFragments = ["qqmusic", "y.qq.com", "music.qq.com", "difmhklfbejcgiocghhcofgeaoljlecj"];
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
    internal static readonly string[] AppleDesktopIds = ["applemusic", "apple music", "amplibraryagent"];
    internal static readonly string[] AppleMusicIdFragments =
    [
        .. AppleDesktopIds,
        "appleinc.applemusic",
        "music.apple",
        "nngbgaajkppeekbfcbcoelgkjbhchpac",
        "ecamjejcnilmceaconfagfdflbgcpdhe"
    ];
    internal static readonly string[] MoeKoeIdFragments = ["cn.moekoe.music", "moekoe music", "moekoemusic", "moekoe-music"];
    internal static readonly string[] NeriPlayerIds = ["NeriPlayer", "neri-player-desktop", "moe.ouom.neriplayer.desktop", "音理音理", "音理音理!"];
    internal static readonly string[] HuaweiMusicIds = ["HuaweiMusic", "HUAWEI Music", "华为音乐", "華為音樂"];
    internal static readonly string[] MyPlayerGoIds = ["WhiteBr1ck.MyPlayerGO", "MyPlayerGO.exe"];
    internal static readonly string[] AimpProcessNames = ["AIMP", "AIMP2", "AIMP3", "AIMP4", "AIMP5", "AIMP64"];
    internal static readonly string[] ITunesIds = ["iTunes", "iTunes.SMTC", "iTunes-SMTC", "AppleInc.iTunes", "49586DaveAntoine.MediaControllerforiTunes"];
    // Only an explicit extension identity is a music source. A generic Edge session still needs manual selection.
    private const string Listen1ExtensionId = "kpgjdijijmkpjjfdjdgmlilebmlggdka";
    internal static readonly string[] Listen1IdFragments = ["_crx_" + Listen1ExtensionId, "extension://" + Listen1ExtensionId + "/"];
    internal static readonly string[] YesPlayMusicIdFragments = ["yesplaymusic"];
    internal static readonly string[] CiderIdFragments = ["cider"];
    internal static readonly string[] TidalIdFragments = ["tidal", "hkomlnnppghjdiehabdmefmjdnecddif", "_crx_ilbcbhpbmggihnbldpmmbppiclfnifck"];
    internal static readonly string[] QobuzIdFragments = ["qobuz", "hamejghlmklokphdaggcgcbefiilaomh"];
    internal static readonly string[] DeezerIdFragments = ["deezer", "phmlcjblkiohpdkodikdfbjjfljggbpn"];
    internal static readonly string[] SoundCloudIdFragments = ["soundcloud", "pjdlkkbbcaamnhdihoaeaimmebhbnimo", "_crx_eikjhbkpemdappjfcmdeeeamdpkgabmk"];
    // Keep the manifest-derived app IDs with their original aliases. The browser still owns the audio session.
    internal static readonly string[] SpotifyWebIdFragments =
    [
        "open.spotify",
        "spotify-web",
        "mlagnjgnlogjknoojlbndlaohlggdfip",
        "kecmbcoaefgjpljdlfjcgjkljeimegjj",
        "_crx_pjibgclleladliembfgfagdaldikeohf"
    ];
    internal static readonly string[] SpotifyIdFragments = ["spotify", .. SpotifyWebIdFragments];
    internal static readonly string[] YouTubeMusicIdFragments =
    [
        "cinhimbnkkaeohfgghhklpknlkffjgod",
        "hdlinipmgijhmcflchogagdngjpcmmhp",
        "inhdpcdmembkijpcekdcaaaodakbiban",
        "youtube music",
        "youtube-music",
        "youtubemusic",
        "music.youtube",
        "ytmdesktop",
        "pear-desktop"
    ];

    internal static readonly string[] DedicatedMusicWebAppIdFragments =
    [
        "music.apple",
        "nngbgaajkppeekbfcbcoelgkjbhchpac",
        "ecamjejcnilmceaconfagfdflbgcpdhe",
        .. SpotifyWebIdFragments,
        "music.163",
        "lhcgghjljfebdbicadjanajjcddjjoef",
        "y.qq.com",
        "music.qq.com",
        "difmhklfbejcgiocghhcofgeaoljlecj",
        "cider",
        .. TidalIdFragments,
        "qobuz",
        "hamejghlmklokphdaggcgcbefiilaomh",
        "deezer",
        "phmlcjblkiohpdkodikdfbjjfljggbpn",
        .. SoundCloudIdFragments,
        .. Listen1IdFragments
    ];

    internal static readonly string[] QuarkCloudDriveQualifierFragments = ["clouddrive", "drive", "pan", "disk", "cloud"];
    internal static readonly string[] AutoFollowBlockedAppFragments = ["douyin", "tiktok", "bilibili", "wechat", "weixin", "qqlive", "qyclient", "kuaishou"];

    internal static bool MatchesSourceId(string? sourceId, string[] fragments)
    {
        if (sourceId is null) return false;
        sourceId = sourceId.Trim();
        if (fragments == MyPlayerGoIds) return MyPlayerGoAudio.IsSource(sourceId);
        // A portable executable can live under another player's folder. Preserve the
        // original session key and compare only the executable, never a URL suffix.
        if (System.IO.Path.IsPathFullyQualified(sourceId) &&
            sourceId.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            sourceId = System.IO.Path.GetFileName(sourceId);

        // Dedicated desktop identities only. A browser title or URL mentioning a player must not opt in.
        if (fragments == NeriPlayerIds || fragments == HuaweiMusicIds || fragments == ITunesIds)
        {
            var id = sourceId.AsSpan().Trim();
            if (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) id = id[..^4];
            foreach (var name in fragments)
            {
                if (id.Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
                if (fragments == ITunesIds && name.Contains('.') && id.StartsWith(name, StringComparison.OrdinalIgnoreCase) &&
                    id.Length > name.Length && id[name.Length] == '_' &&
                    (id.EndsWith("!App", StringComparison.OrdinalIgnoreCase) ||
                     id.EndsWith("!iTunes", StringComparison.OrdinalIgnoreCase))) return true;
            }
            return false;
        }

        // 中文全名只在来源匹配时映射，播控仍使用原标识。
        // Match the exact localized desktop ID without changing the native session key used for transport.
        var matchId = sourceId switch
        {
            "汽水音乐" => "SodaMusic.exe",
            "酷狗音乐" or "酷狗概念版" => "KuGou.exe",
            _ => sourceId
        };
        foreach (var fragment in fragments)
        {
            if (matchId.Contains(fragment, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>
    /// 判断来源是否属于内置支持的音乐播放器、专用音乐 PWA 或已核验的 YouTube Music 网页来源。
    /// Determines whether a source belongs to an integrated supported music player, dedicated music PWA, or verified YouTube Music web source.
    /// </summary>
    public static bool IsSupportedMusicSource(string? sourceId) =>
        TryResolveCanonicalFamily(sourceId) is not null;

    /// <summary>
    /// 判断来源是否为始终拦截的非音乐噪声源（例如会伪报音乐类型的夸克网盘视频播放）。
    /// Determines whether a source is always blocked as non-music noise (such as Quark Cloud Drive video playback that misreports as Music).
    /// </summary>
    internal static bool IsAlwaysBlockedSource(string? sourceId) =>
        IsQuarkCloudDrive(sourceId);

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

        sourceId = sourceId.Trim();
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
        if (MyPlayerGoAudio.IsSource(sourceId)) return "myplayergo";
        if (MatchesSourceId(sourceId, MusicBeeIdFragments)) return "musicbee";
        if (MusicPlayer2ClientControls.IsMusicPlayer2Source(sourceId)) return "musicplayer2";
        if (MatchesSourceId(sourceId, SaltPlayerIdFragments)) return "saltplayer";
        if (MatchesSourceId(sourceId, AppleMusicIdFragments)) return "applemusic";
        if (MatchesSourceId(sourceId, MoeKoeIdFragments)) return "moekoemusic";
        if (MatchesSourceId(sourceId, NeriPlayerIds)) return "neriplayer";
        if (MatchesSourceId(sourceId, HuaweiMusicIds)) return "huaweimusic";
        if (MatchesSourceId(sourceId, ITunesIds)) return "itunes";
        if (MatchesSourceId(sourceId, Listen1IdFragments)) return "listen1";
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
        "360chrome", "chrome", "msedge", "microsoftedge", "firefox", "brave", "vivaldi", "opera", "arc", "comet", "zen", "floorp",
        "chromium", "qqbrowser", "360se", "sogouexplorer", "quark", "librewolf", "waterfox", "ego"
    };

    /// <summary>来源是否为浏览器（专用音乐 PWA/客户端与夸克网盘等非浏览器应用除外）。/ Whether the source is a browser (excluding dedicated music PWAs/apps and non-browser clients such as Quark Cloud Drive).</summary>
    public static bool IsBrowser(string sourceId) => GetBrowserFamily(sourceId) is not null;

    /// <summary>
    /// 判断来源在当前放行设置下是否被拦截：始终拦截夸克网盘等非音乐噪声源；
    /// 默认未开启「允许浏览器网页与其他播放器」时仅接受内置支持的音乐来源。
    /// Determines whether a source is blocked under the given opt-in mode: always blocks non-music noise such as
    /// Quark Cloud Drive, and requires an integrated supported music source unless <paramref name="allowOtherMediaSources"/> is enabled.
    /// </summary>
    internal static bool IsBlockedSource(string? sourceId, bool allowOtherMediaSources = false) =>
        string.IsNullOrWhiteSpace(sourceId) ||
        IsAlwaysBlockedSource(sourceId) ||
        (!allowOtherMediaSources && !IsSupportedMusicSource(sourceId));

    /// <summary>
    /// 判断来源是否应被排除在自动选源与自动接管之外：
    /// 1. 始终排除被拦截来源；
    /// 2. 内置支持的音乐播放器、专用音乐 PWA 与已核验的 YouTube Music 网页可参与自动选源；
    /// 3. 普通浏览器不参与音乐选源。明确开启空闲跟随后另按浏览器播放和音频状态判断。
    /// Determines whether a source is excluded from automatic selection and auto-follow:
    /// integrated players and dedicated PWAs remain eligible. Idle browser following uses a separate opt-in and audio check.
    /// </summary>
    internal static bool IsExcludedFromAutomaticSelection(
        string sourceId,
        Windows.Media.MediaPlaybackType? playbackType,
        bool allowOtherMediaSources = false)
    {
        if (MyPlayerGoAudio.IsSource(sourceId) &&
            playbackType is Windows.Media.MediaPlaybackType.Video or Windows.Media.MediaPlaybackType.Image)
            return true;
        if (IsBlockedSource(sourceId, allowOtherMediaSources))
        {
            return true;
        }

        if (IsSupportedMusicSource(sourceId))
        {
            return false;
        }

        if (IsBrowser(sourceId) ||
            sourceId.Contains("quark", StringComparison.OrdinalIgnoreCase) ||
            MatchesSourceId(sourceId, AutoFollowBlockedAppFragments))
        {
            return true;
        }

        return playbackType is Windows.Media.MediaPlaybackType.Video or Windows.Media.MediaPlaybackType.Image;
    }

    /// <summary>浏览器的家族名（用于会话重建宽限期里的"同一浏览器"判定）；非浏览器返回 null。
    /// The browser's family name (for the same-browser test in the session-recreation grace); null when not a browser.</summary>
    // Default Program Files and Program Files (x86) installation IDs respectively.
    // Arbitrary hexadecimal IDs must not inherit the user's Firefox permission.
    private static readonly HashSet<string> FirefoxInstallIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "308046B0AF4A39CB", "E7CF176E110C211B", // Mozilla Firefox
        "6F193CCC56814779", "E433D88EB334121F", // Firefox Nightly
        "CA9422711AE1A81C", "FFD4EDB6BAA7D4C3"  // Firefox Developer Edition
    };

    internal static bool IsFirefoxInstallId(string value) => FirefoxInstallIds.Contains(value);

    public static string? GetBrowserFamily(string sourceId)
    {
        if (string.IsNullOrEmpty(sourceId) || IsSupportedMusicSource(sourceId) || IsDedicatedMusicWebApp(sourceId))
        {
            return null;
        }

        if (System.IO.Path.IsPathFullyQualified(sourceId)) sourceId = System.IO.Path.GetFileName(sourceId);
        if (IsFirefoxInstallId(sourceId)) return "firefox";
        foreach (var fragment in BrowserIdFragments)
        {
            if (sourceId.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(fragment, "quark", StringComparison.OrdinalIgnoreCase) && IsQuarkCloudDrive(sourceId))
                {
                    continue;
                }

                if (fragment is "arc" or "zen" or "ego" &&
                    !sourceId.StartsWith(fragment, StringComparison.OrdinalIgnoreCase) &&
                    !sourceId.Contains("." + fragment, StringComparison.OrdinalIgnoreCase)) continue;
                return fragment == "microsoftedge" ? "msedge" : fragment;
            }
        }

        return null;
    }

    private static bool IsBrowserAlias(string family, string token) =>
        (family, token.ToLowerInvariant()) switch
        {
            ("ego", "egolite") or ("opera", "operagx" or "operastable" or "operagxstable") or
            ("360se", "360se6") or ("quark", "quarkbrowser") or
            ("firefox", "firefoxnightly" or "firefoxdeveloper" or "firefoxdeveloperedition") or
            ("360chrome", "360chromex") or ("chrome", "chromebeta" or "chromedev" or "chromecanary") or
            ("msedge", "microsoftedge" or "msedgebeta" or "msedgedev" or "msedgecanary" or
                "microsoftedgebeta" or "microsoftedgedev" or "microsoftedgecanary") => true,
            _ => false
        };

    // Permission follows explicit aliases only. Manual selection also allows Quark,
    // but automatic follow must not treat it as an eligible music player.
    internal static string? BrowserPermissionFamily(string sourceId)
    {
        if (GetBrowserFamily(sourceId) is not { } family ||
            sourceId.Contains("_crx_", StringComparison.OrdinalIgnoreCase) ||
            MatchesSourceId(sourceId, AutoFollowBlockedAppFragments)) return null;
        if (System.IO.Path.IsPathFullyQualified(sourceId)) sourceId = System.IO.Path.GetFileName(sourceId);
        if (IsFirefoxInstallId(sourceId)) return family;
        foreach (var token in sourceId.Split(['.', '!', '_', '-', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Equals(family, StringComparison.OrdinalIgnoreCase) ||
                IsBrowserAlias(family, token))
                return family;
        }
        return null;
    }

    internal static bool CanFollowBrowser(string sourceId) =>
        BrowserPermissionFamily(sourceId) is not (null or "quark");

    /// <summary>两个来源是否属于同一浏览器家族。/ Whether both sources belong to the same browser family.</summary>
    public static bool IsSameBrowserSource(string leftSourceId, string rightSourceId)
    {
        var leftFamily = GetBrowserFamily(leftSourceId);
        return leftFamily is not null && string.Equals(leftFamily, GetBrowserFamily(rightSourceId), StringComparison.Ordinal);
    }
}
