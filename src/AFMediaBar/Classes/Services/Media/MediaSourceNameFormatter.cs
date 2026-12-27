using AFMediaBar.Resources;
using System.IO;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 把 SMTC 来源标识（AppUserModelId）格式化为用户可读的名称。
/// Formats a SMTC source identifier (AppUserModelId) into a user-readable name.
/// </summary>
public static class MediaSourceNameFormatter
{
    /// <summary>
    /// 来源标识的匹配令牌。名字要么是**文案键**，要么是品牌名，两者都只在这里出现一次：
    /// 键在调用时按当前语言解析（静态字段只初始化一次，把翻译结果存进来会让来源名永远停在启动时的语言上），
    /// 品牌名（Spotify、Chrome、Firefox、VLC、mpv 一类）在三种语言下写法相同，因此直接写在表里。
    /// Matching tokens for source identifiers. A name is either a *localization key* or a brand name, and each appears
    /// exactly once here: a key is resolved per call in the active language (a static field initializes once, and storing a
    /// translation in it would pin the source name to the language the application started in), while a brand name — Spotify,
    /// Chrome, Firefox, VLC, mpv and the like — reads the same in all three languages and is therefore written out here.
    /// </summary>
    private static readonly (string? Key, string Name, string[] Tokens)[] SourceNames =
    [
        // YouTube Music PWA uses Chrome/Edge proxy AUMIds containing the web-app hash, so match it before generic browsers.
        (null, "YouTube Music", MediaSourceKindPolicy.YouTubeMusicIdFragments),
        ("Service.MediaSource.NetEaseCloudMusic", string.Empty, MediaSourceKindPolicy.NetEaseIdFragments),
        ("Service.MediaSource.QQMusic", string.Empty, MediaSourceKindPolicy.QQMusicIdFragments),
        ("Service.MediaSource.Kugou", string.Empty, MediaSourceKindPolicy.KugouIdFragments),
        ("Service.MediaSource.Kuwo", string.Empty, MediaSourceKindPolicy.KuwoIdFragments),
        ("Service.MediaSource.Bodian", string.Empty, MediaSourceKindPolicy.BodianIdFragments),
        ("Service.MediaSource.SodaMusic", string.Empty, MediaSourceKindPolicy.SodaMusicIdFragments),
        ("Service.MediaSource.LxMusic", string.Empty, MediaSourceKindPolicy.LxMusicIdFragments),
        (null, "AnyListen", MediaSourceKindPolicy.AnyListenIdFragments),
        (null, "AIMP", MediaSourceKindPolicy.AimpIdFragments),
        (null, "MusicBee", MediaSourceKindPolicy.MusicBeeIdFragments),
        ("Service.MediaSource.SaltPlayer", string.Empty, MediaSourceKindPolicy.SaltPlayerIdFragments),
        (null, "Apple Music", MediaSourceKindPolicy.AppleMusicIdFragments),
        (null, "YesPlayMusic", MediaSourceKindPolicy.YesPlayMusicIdFragments),
        (null, "MoeKoe Music", MediaSourceKindPolicy.MoeKoeIdFragments),
        ("Service.MediaSource.NeriPlayer", "NeriPlayer", MediaSourceKindPolicy.NeriPlayerIds),
        ("Service.MediaSource.HuaweiMusic", "HUAWEI Music", MediaSourceKindPolicy.HuaweiMusicIds),
        (null, "iTunes", MediaSourceKindPolicy.ITunesIds),
        (null, "Listen 1", MediaSourceKindPolicy.Listen1IdFragments),
        (null, "Cider", MediaSourceKindPolicy.CiderIdFragments),
        (null, "TIDAL", MediaSourceKindPolicy.TidalIdFragments),
        (null, "Qobuz", MediaSourceKindPolicy.QobuzIdFragments),
        (null, "Deezer", MediaSourceKindPolicy.DeezerIdFragments),
        (null, "SoundCloud", MediaSourceKindPolicy.SoundCloudIdFragments),
        (null, "foobar2000", MediaSourceKindPolicy.FoobarIdFragments),
        (null, "Spotify", MediaSourceKindPolicy.SpotifyIdFragments),
        ("Service.MediaSource.Browser360", string.Empty, ["360chrome", "360se"]),
        (null, "Google Chrome", ["chrome"]),
        (null, "Microsoft Edge", ["msedge", "microsoftedge"]),
        (null, "Chromium", ["chromium"]),
        (null, "Firefox", ["firefox"]),
        (null, "Brave", ["brave"]),
        (null, "Arc", ["arc"]),
        (null, "Opera", ["opera"]),
        (null, "Vivaldi", ["vivaldi"]),
        (null, "Comet", ["comet"]),
        (null, "Zen Browser", ["zen"]),
        (null, "Floorp", ["floorp"]),
        (null, "LibreWolf", ["librewolf"]),
        (null, "Waterfox", ["waterfox"]),
        ("Service.MediaSource.QQBrowser", string.Empty, ["qqbrowser"]),
        ("Service.MediaSource.SogouBrowser", string.Empty, ["sogouexplorer"]),
        ("Service.MediaSource.QuarkBrowser", string.Empty, ["quarkbrowser", "quark"]),
        (null, "Ego Browser", ["ego"]),
        (null, "VLC", ["vlc"]),
        (null, "PotPlayer", ["potplayer", "daum"]),
        (null, "Windows Media Player", ["zunemusic", "media.player", "wmplayer"]),
        (null, "mpv", ["mpv"]),
    ];

    /// <summary>
    /// 将来源标识规范化为稳定的用户可见名称，并为未知或空标识提供本地化回退。
    /// Normalizes a source identifier into a stable display name with a localized fallback for unknown or empty identifiers.
    /// </summary>
    /// <param name="sourceId">来源应用标识。/ Source application identifier.</param>
    /// <param name="unknownSourceName">无法识别时的回退名称，由调用方按当前语言给出。/ Fallback name when the identifier is unrecognized, given by the caller in the active language.</param>
    public static string GetDisplayName(string? sourceId, string unknownSourceName) =>
        Resolve(sourceId, unknownSourceName, false);

    internal static string Localize(string? sourceId, string fallback) =>
        Resolve(sourceId, fallback, true);

    private static string Resolve(string? sourceId, string unknownSourceName, bool onlyLocalized)
    {
        var value = TrackText.Clean(sourceId);
        if (Path.IsPathFullyQualified(value)) value = Path.GetFileName(value);
        if (onlyLocalized && (string.IsNullOrWhiteSpace(unknownSourceName) ||
            !SourceNames.Any(mapping => mapping.Key is not null && MediaSourceKindPolicy.MatchesSourceId(value, mapping.Tokens))))
            return unknownSourceName;
        if (MyPlayerGoAudio.IsSource(value)) return "MyPlayerGO";
        if (MusicPlayer2ClientControls.IsMusicPlayer2Source(value))
        {
            return MusicPlayer2ClientControls.DisplayName;
        }

        if (MediaSourceKindPolicy.IsFirefoxInstallId(value)) return "Firefox";
        foreach (var mapping in SourceNames)
        {
            if (mapping.Tokens[0] is "ego" or "arc" or "zen" &&
                MediaSourceKindPolicy.GetBrowserFamily(value) != mapping.Tokens[0]) continue;
            if (MediaSourceKindPolicy.MatchesSourceId(value, mapping.Tokens))
            {
                if (mapping.Key == "Service.MediaSource.QuarkBrowser" && MediaSourceKindPolicy.IsQuarkCloudDrive(value))
                {
                    return Translations.Get("Service.MediaSource.QuarkDrive");
                }

                return mapping.Key is null ? mapping.Name : Translations.Get(mapping.Key);
            }
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            return unknownSourceName;
        }

        if (onlyLocalized) return unknownSourceName;
        value = Lyrics.LyricTimingPolicy.NormalizeRawPlayerId(value, preserveCase: true);
        return string.IsNullOrWhiteSpace(value) ? unknownSourceName : value;
    }
}
