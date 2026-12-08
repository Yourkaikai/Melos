using System.IO;

namespace AFMediaBar.Classes.Services.Audio;

/// <summary>
/// 在 SMTC 来源标识与进程名之间建立共享映射。
/// Provides the shared mapping between SMTC source identifiers and process names.
/// </summary>
public sealed class MediaSourceProcessResolver
{
    private const int MaximumRememberedSources = 64;
    private static readonly (string[] Tokens, string[] ProcessNames)[] KnownSources =
    [
        (["cinhimbnkkaeohfgghhklpknlkffjgod", "youtube-music", "youtubemusic", "music.youtube", "ytmdesktop", "pear-desktop"], ["YouTube Music", "ytmdesktop", "chrome_proxy", "msedge_proxy", "chrome", "msedge"]),
        (["cloudmusic", "netease", "163music", "music.163"], ["cloudmusic", "chrome_proxy", "msedge_proxy", "chrome", "msedge"]),
        (["qqmusic", "y.qq.com", "music.qq.com"], ["QQMusic", "chrome_proxy", "msedge_proxy", "chrome", "msedge"]),
        (["kugou", "kgmusic"], ["KuGou", "KuGouMusic", "kgmusic"]),
        (["kwmusic", "kuwo"], ["KwMusic", "KwService"]),
        (["bodian_pc", "bodian"], ["bodian_pc"]),
        (["sodamusic", "qishui"], ["SodaMusic"]),
        (["lx-music", "cn.toside.music"], ["lx-music-desktop"]),
        (["any-listen", "anylisten"], ["any-listen", "AnyListen"]),
        (["aimp"], ["AIMP"]),
        (["musicbee"], ["MusicBee"]),
        (["saltplayer", "moriafly"], ["SaltPlayer", "SaltPlayerDesktop"]),
        (["applemusic", "appleinc.applemusic", "music.apple"], ["AppleMusic", "AMPLibraryAgent", "chrome_proxy", "msedge_proxy", "chrome", "msedge"]),
        (["yesplaymusic"], ["YesPlayMusic"]),
        (["cider"], ["Cider"]),
        (["tidal"], ["TIDAL", "chrome_proxy", "msedge_proxy", "chrome", "msedge"]),
        (["qobuz"], ["Qobuz", "chrome_proxy", "msedge_proxy", "chrome", "msedge"]),
        (["deezer"], ["Deezer", "chrome_proxy", "msedge_proxy", "chrome", "msedge"]),
        (["soundcloud"], ["chrome_proxy", "msedge_proxy", "chrome", "msedge"]),
        (["spotify", "open.spotify", "spotify-web"], ["Spotify", "chrome_proxy", "msedge_proxy", "chrome", "msedge"]),
        (["chrome"], ["chrome", "chrome_proxy"]),
        (["msedge", "microsoftedge"], ["msedge", "msedge_proxy"]),
        (["chromium"], ["chrome", "chromium"]),
        (["firefox"], ["firefox"]),
        (["brave"], ["brave"]),
        (["arc"], ["Arc"]),
        (["opera"], ["opera"]),
        (["vivaldi"], ["vivaldi"]),
        (["comet"], ["Comet"]),
        (["zen"], ["zen"]),
        (["floorp"], ["floorp"]),
        (["librewolf"], ["librewolf"]),
        (["waterfox"], ["waterfox"]),
        (["qqbrowser"], ["QQBrowser"]),
        (["360chrome", "360se"], ["360chrome", "360se"]),
        (["sogouexplorer"], ["SogouExplorer"]),
        (["quark"], ["quark"]),
        (["ego"], ["ego", "Ego"]),
        (["vlc"], ["vlc"]),
        (["potplayer", "daum"], ["PotPlayerMini64", "PotPlayerMini", "PotPlayer64", "PotPlayer"]),
        (["zunemusic", "media.player", "wmplayer"], ["Microsoft.Media.Player", "Music.UI", "wmplayer"]),
        (["mpv"], ["mpv"]),
        (["foobar"], ["foobar2000"])
    ];

    private readonly object _gate = new();
    private readonly Dictionary<string, string> _rememberedProcesses = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _rememberedOrder = new();

    /// <summary>
    /// 返回来源标识对应的候选进程名，并优先包含运行期记忆的成功映射。
    /// Returns candidate process names for a source identifier, preferring mappings learned successfully at runtime.
    /// </summary>
    public IReadOnlyList<string> ResolveProcessNames(string? sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
        {
            return [];
        }

        if (sourceId.StartsWith(YouTubeMusicFavorite.WebSource, StringComparison.Ordinal))
            return YouTubeMusicFavorite.BrowserProcesses(sourceId);

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mapping in KnownSources)
        {
            if (mapping.Tokens.Any(token => sourceId.Contains(token, StringComparison.OrdinalIgnoreCase)))
            {
                names.UnionWith(mapping.ProcessNames);
            }
        }

        if (sourceId.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            names.Add(Path.GetFileNameWithoutExtension(sourceId));
        }

        return names.ToArray();
    }

    /// <summary>
    /// 判断指定进程是否是当前媒体来源最近一次记住的音频会话进程（用于在多候选进程间优先保持稳定）。
    /// Checks whether the process was the most recently remembered audio-session process for this media source.
    /// </summary>
    internal bool IsRemembered(string? sourceId, string? sourceName, string processName)
    {
        var key = GetSourceKey(sourceId, sourceName);
        if (key is null)
        {
            return false;
        }

        lock (_gate)
        {
            return _rememberedProcesses.TryGetValue(key, out var remembered) &&
                string.Equals(remembered, processName, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// 使用规范化标识、显示名和已知别名判断音频会话是否属于指定媒体来源。
    /// Determines whether an audio session belongs to a media source using normalized identifiers, display names, and known aliases.
    /// </summary>
    public bool Matches(string? sourceId, string? sourceName, string processName, string displayName)
    {
        if (sourceId?.StartsWith(YouTubeMusicFavorite.WebSource, StringComparison.Ordinal) == true)
            return ResolveProcessNames(sourceId).Contains(processName, StringComparer.OrdinalIgnoreCase);
        return IsRemembered(sourceId, sourceName, processName) ||
            ResolveProcessNames(sourceId).Contains(processName, StringComparer.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(sourceId) && sourceId.Contains(processName, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(sourceName) &&
             (string.Equals(sourceName, displayName, StringComparison.OrdinalIgnoreCase) ||
              processName.Contains(sourceName, StringComparison.OrdinalIgnoreCase) ||
              sourceName.Contains(processName, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// 记录一次已确认的来源到进程映射，供本次应用生命周期内后续解析复用。
    /// Remembers a confirmed source-to-process mapping for reuse during the current application lifetime.
    /// </summary>
    public void Remember(string? sourceId, string? sourceName, string processName)
    {
        var key = GetSourceKey(sourceId, sourceName);
        if (key is null)
        {
            return;
        }

        lock (_gate)
        {
            if (!_rememberedProcesses.ContainsKey(key))
            {
                while (_rememberedProcesses.Count >= MaximumRememberedSources &&
                       _rememberedOrder.TryDequeue(out var oldest))
                {
                    _rememberedProcesses.Remove(oldest);
                }

                _rememberedOrder.Enqueue(key);
            }

            _rememberedProcesses[key] = processName;
        }
    }

    private static string? GetSourceKey(string? sourceId, string? sourceName) =>
        !string.IsNullOrWhiteSpace(sourceId)
            ? $"id:{sourceId}"
            : string.IsNullOrWhiteSpace(sourceName) ? null : $"name:{sourceName}";
}
