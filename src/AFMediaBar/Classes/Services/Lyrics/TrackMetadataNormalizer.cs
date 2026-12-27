using System.Text.RegularExpressions;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>
/// 供歌词检索与在线封面补全使用的规范化曲目元数据。
/// Normalized track metadata used for lyric lookup and online artwork enrichment.
/// </summary>
/// <param name="Title">清洗后的曲名。/ Normalized track title.</param>
/// <param name="Artist">清洗或拆分出的歌手名。/ Normalized or extracted artist name.</param>
public readonly record struct NormalizedTrackMetadata(string Title, string Artist);

/// <summary>
/// 清洗浏览器（如 YouTube / Bilibili）与本地播放器（如 VLC / PotPlayer / AIMP）产生的曲名与歌手噪音，
/// 并在歌手为空时从 <c>歌手 - 曲名</c> 或 <c>歌手【曲名】</c> 中安全拆分元数据。
///
/// 只剥离视频容器、网站后缀、文件扩展名和频道尾缀，刻意保留版本标记（如 Live、Acoustic、Remix、伴奏），
/// 避免破坏录音版本匹配精度。
/// Cleans browser (YouTube/Bilibili) and local-player (VLC/PotPlayer/AIMP) noise from titles and artists,
/// and safely splits <c>Artist - Title</c> or <c>Artist【Title】</c> when the artist field is empty.
///
/// Only strips video/container/site/file-extension/channel noise while deliberately preserving recording edition tags
/// (such as Live, Acoustic, Remix, Instrumental) so strict version matching remains intact.
/// </summary>
public static class TrackMetadataNormalizer
{
    private static readonly string[] ArtistSplitSeparators = [",", "，", "、", "/", ";", " & ", " · "];

    internal static bool HaveCompatibleArtists(string? systemArtist, string? sampleArtist)
    {
        if (string.IsNullOrWhiteSpace(systemArtist) || string.IsNullOrWhiteSpace(sampleArtist))
            return true;

        static string NormalizeCredit(string credit) => credit.Trim()
            .Replace(" feat. ", " / ", StringComparison.OrdinalIgnoreCase)
            .Replace(" ft. ", " / ", StringComparison.OrdinalIgnoreCase)
            .Replace(" featuring ", " / ", StringComparison.OrdinalIgnoreCase);
        var sys = NormalizeCredit(systemArtist);
        var smp = NormalizeCredit(sampleArtist);
        if (string.Equals(sys, smp, StringComparison.OrdinalIgnoreCase))
            return true;

        // Check raw leading-artist prefix BEFORE splitting so single artists whose name itself contains
        // a comma or slash (e.g. "Tyler, The Creator" vs "Tyler, The Creator,Kali Uchis") still match.
        if (IsRawLeadingArtistPrefix(sys, smp) || IsRawLeadingArtistPrefix(smp, sys))
            return true;

        const StringSplitOptions options = StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries;
        var sysTokens = sys.Split(ArtistSplitSeparators, options);
        var smpTokens = smp.Split(ArtistSplitSeparators, options);
        if (sysTokens.Length == 0 || smpTokens.Length == 0)
            return true;

        if (sysTokens.SequenceEqual(smpTokens, StringComparer.OrdinalIgnoreCase))
            return true;

        // NetEase 3.1.44 SMTC (app.chunk `fe`) reports only `artists[0].name`, while playingList joins all artists.
        if (sysTokens.Length == 1 && string.Equals(sysTokens[0], smpTokens[0], StringComparison.OrdinalIgnoreCase))
            return true;
        if (smpTokens.Length == 1 && string.Equals(smpTokens[0], sysTokens[0], StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private static bool IsRawLeadingArtistPrefix(string shorter, string longer)
    {
        if (longer.Length <= shorter.Length ||
            !longer.StartsWith(shorter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var tail = longer.AsSpan(shorter.Length).TrimStart();
        return tail.Length > 0 && tail[0] is ',' or '，' or '、' or '/' or ';' or '&' or '·';
    }

    private static readonly Regex LeadingPlaybackGlyphRegex = new(
        @"^[\s▶▷▸►⏸♪♫🎵🎶]+",
        RegexOptions.Compiled);

    private static readonly Regex FileExtensionRegex = new(
        @"\.(?:mp3|flac|wav|m4a|aac|ogg|opus|ape|wma|alac|dsf|dff|mp4|mkv|webm|mov)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ChineseWebMusicSuffixRegex = new(
        @"(?:\s*[-–—|·]\s*(?:单曲|专辑|歌单|MV|电台)\s*[-–—|·]\s*(?:网易云音乐|云音乐)|\s*[-–—|·]\s*(?:网易云音乐|云音乐|QQ\s*音乐(?:[-–—][^\r\n]*)?|酷狗音乐|酷我音乐|波点音乐|汽水音乐|咪咕音乐))+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly Regex SiteSuffixRegex = new(
        @"(?:\s*[-–—|·•]\s*(?:YouTube\s*Music|YouTube|bilibili|B站|Apple\s*Music(?:\s+Web\s*Player)?|music\.apple\.com|Web\s*Player|Spotify|SoundCloud|TIDAL|Deezer|Qobuz|单曲\s*[-–—|·]\s*(?:网易云音乐|云音乐)|专辑\s*[-–—|·]\s*(?:网易云音乐|云音乐)|歌单\s*[-–—|·]\s*(?:网易云音乐|云音乐)|网易云音乐|云音乐|QQ\s*音乐(?:[-–—][^\r\n]*)?|酷狗音乐|酷我音乐|波点音乐|汽水音乐|咪咕音乐)|\s+on\s+(?:Apple\s*Music|Spotify|SoundCloud)|\s*[\(\[（【]\s*(?:Apple\s*Music\s+)?Web\s*Player\s*[\)\]）】]|_哔哩哔哩_bilibili)+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly Regex SpotifyWebTitleRegex = new(
        @"^(?<title>.+?)\s*[-–—]\s*song(?:\s+and\s+lyrics)?\s+by\s+(?<artist>.+?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex BulletSeparatorRegex = new(
        @"\s+[•·]\s+",
        RegexOptions.Compiled);

    private static readonly Regex BracketedVideoNoiseRegex = new(
        @"\s*[\(\[（【「]\s*(?:Official\s+(?:Music\s+)?Video|Official\s+Audio|Official\s+MV|Official\s+M/V|Official\s+Lyric(?:s)?\s+Video|Official\s+Visualizer|Music\s+Video|Lyric(?:s)?\s+Video|Audio\s+Only|Visualizer|Lyrics?|M/?V|HD|4K|HQ|UHD|1080P|60FPS|官方\s*MV|官方完整版|完整版|高清(?:版)?|歌词(?:版)?|动态歌词)\s*[\)\]）】」]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled | RegexOptions.NonBacktracking);

    private static readonly Regex TrailingVideoNoiseRegex = new(
        @"(?:\s+[-–—|]\s*|\s+|(?<=[】》\)\]）】」]))(?:Official\s+(?:Music\s+)?Video|Official\s+Audio|Official\s+MV|Official\s+M/V|Official\s+Lyric(?:s)?\s+Video|Official\s+Visualizer|Music\s+Video|Lyric(?:s)?\s+Video)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));

    private static readonly Regex ArtistTopicSuffixRegex = new(
        @"\s*[-–—]\s*Topic\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled | RegexOptions.NonBacktracking);

    private static readonly Regex ArtistOfficialSuffixRegex = new(
        @"(?:\s*[\(\[（【]\s*Official\s*[\)\]）】]|\s+Official\s+Channel|\s+官方频道)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled | RegexOptions.NonBacktracking);

    private static readonly Regex DashSeparatorRegex = new(
        @"\s+[-–—]\s+",
        RegexOptions.Compiled);

    private static readonly Regex SpacedEmDashRegex = new(
        @"\s+—\s+",
        RegexOptions.Compiled);

    private static readonly Regex BracketedTitleRegex = new(
        @"^(?<artist>[^【】《》\(\)\[\]]+?)\s*[【《](?<title>[^【】《》]+)[】》]\s*$",
        RegexOptions.Compiled);

    private static readonly HashSet<string> PlaceholderArtists = new(StringComparer.OrdinalIgnoreCase)
    {
        "youtube",
        "youtube music",
        "unknown",
        "unknown artist",
        "未知",
        "未知歌手",
        "未知艺术家",
        "bilibili",
        "哔哩哔哩",
        "网易云音乐",
        "云音乐",
        "qq音乐",
        "qq 音乐",
        "qq music",
        "酷狗音乐",
        "酷我音乐",
        "波点音乐",
        "汽水音乐",
        "咪咕音乐",
        "apple music",
        "apple music web player",
        "web player",
        "spotify",
        "soundcloud",
        "music.163.com",
        "y.qq.com",
        "open.spotify.com",
        "music.apple.com"
    };

    /// <summary>
    /// 规范化曲名与歌手用于歌词和在线封面检索。
    /// Normalizes a track title and artist for lyric lookup and online artwork enrichment.
    /// </summary>
    public static NormalizedTrackMetadata NormalizeForEnrichment(
        string? title,
        string? artist,
        string? sourceId = null,
        string? album = null)
    {
        var rawTitle = TrackText.Clean(title);
        if (rawTitle.Length > 2048 || artist is { Length: > 2048 } || album is { Length: > 2048 })
            return new(rawTitle, TrackText.Clean(artist));
        var isChineseWebMusicTitle = ChineseWebMusicSuffixRegex.IsMatch(rawTitle);
        var cleanedTitle = StripVideoNoise(rawTitle);
        var cleanedArtist = CleanArtistChannelNoise(artist);
        var strippedAlbumArtist = StripArtistAlbumSuffix(cleanedArtist, sourceId, album);
        if (!string.Equals(strippedAlbumArtist, cleanedArtist, StringComparison.Ordinal))
        {
            cleanedArtist = CleanArtistChannelNoise(strippedAlbumArtist);
        }

        if (IsPlaceholderArtist(cleanedArtist))
        {
            cleanedArtist = string.Empty;
        }

        if (string.IsNullOrEmpty(cleanedArtist) && !string.IsNullOrEmpty(cleanedTitle))
        {
            if (TrySplitTitleFirstWebMetadata(cleanedTitle, isChineseWebMusicTitle, out var webTitle, out var webArtist))
            {
                cleanedTitle = StripVideoNoise(webTitle);
                cleanedArtist = CleanArtistChannelNoise(webArtist);
            }
            else if (TrySplitArtistAndTitle(cleanedTitle, out var extractedArtist, out var extractedTitle))
            {
                cleanedArtist = CleanArtistChannelNoise(extractedArtist);
                cleanedTitle = StripVideoNoise(extractedTitle);
            }
        }

        return new NormalizedTrackMetadata(cleanedTitle, cleanedArtist);
    }

    /// <summary>
    /// 剥离 Windows 版 Apple Music（以及任意带匹配专辑尾缀的来源）在歌手字段中拼接的 <c> — 专辑名</c> 后缀。
    /// 仅匹配带空白的全角破折号（U+2014），保留含连字符的歌手名（如 A-Lin、Jay-Z）与多歌手分隔符。
    /// Strips trailing spaced em-dash album suffixes (<c> — Album</c>) injected into the artist field by Apple Music
    /// for Windows (or any source where the suffix matches the reported album), while preserving hyphenated artist names
    /// (such as A-Lin, Jay-Z) and multi-artist separators.
    /// </summary>
    internal static string StripArtistAlbumSuffix(string? artist, string? sourceId, string? album)
    {
        if (string.IsNullOrWhiteSpace(artist))
        {
            return string.Empty;
        }

        var trimmedArtist = artist.Trim();
        var trimmedAlbum = album?.Trim() ?? string.Empty;

        if (trimmedAlbum.Length > 0)
        {
            var matches = SpacedEmDashRegex.Matches(trimmedArtist);
            for (int i = matches.Count - 1; i >= 0; i--)
            {
                var match = matches[i];
                var candidateAlbum = trimmedArtist[(match.Index + match.Length)..].Trim();
                if (string.Equals(candidateAlbum, trimmedAlbum, StringComparison.OrdinalIgnoreCase))
                {
                    var candidateArtist = trimmedArtist[..match.Index].Trim();
                    if (!string.IsNullOrWhiteSpace(candidateArtist))
                    {
                        return candidateArtist;
                    }
                }
            }
        }

        if (MediaSourceKindPolicy.MatchesSourceId(sourceId, MediaSourceKindPolicy.AppleMusicIdFragments))
        {
            var firstEmDash = SpacedEmDashRegex.Match(trimmedArtist);
            if (firstEmDash.Success)
            {
                var candidateArtist = trimmedArtist[..firstEmDash.Index].Trim();
                if (!string.IsNullOrWhiteSpace(candidateArtist))
                {
                    return candidateArtist;
                }
            }
        }

        return trimmedArtist;
    }

    /// <summary>
    /// 剥离文件扩展名、视频站点后缀与官方 MV/高清等非版本装饰标签。
    /// Strips media file extensions, streaming site suffixes, and non-edition video/upload decorations.
    /// </summary>
    public static string StripVideoNoise(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var value = LeadingPlaybackGlyphRegex.Replace(title.Trim(), string.Empty).Trim();
        value = FileExtensionRegex.Replace(value, string.Empty).Trim();
        value = SiteSuffixRegex.Replace(value, string.Empty).Trim();
        value = BracketedVideoNoiseRegex.Replace(value, string.Empty).Trim();
        value = TrailingVideoNoiseRegex.Replace(value, string.Empty).Trim();
        value = SiteSuffixRegex.Replace(value, string.Empty).Trim();
        value = LeadingPlaybackGlyphRegex.Replace(value, string.Empty).Trim();

        return string.IsNullOrWhiteSpace(value) ? title.Trim() : value;
    }

    /// <summary>
    /// 剥离 YouTube 自动生成频道（<c>- Topic</c>）与官方频道后缀。
    /// Strips YouTube auto-generated channel (<c>- Topic</c>) and official-channel suffixes from an artist name.
    /// </summary>
    public static string CleanArtistChannelNoise(string? artist)
    {
        if (string.IsNullOrWhiteSpace(artist))
        {
            return string.Empty;
        }

        var value = TrackText.Clean(artist);
        value = ArtistTopicSuffixRegex.Replace(value, string.Empty).Trim();
        value = ArtistOfficialSuffixRegex.Replace(value, string.Empty).Trim();
        return string.IsNullOrWhiteSpace(value) ? artist.Trim() : value;
    }

    /// <summary>
    /// 在歌手缺失时尝试从 <c>歌手 - 曲名</c> 或 <c>歌手【曲名】</c> 提取歌手和曲名。
    /// Attempts to extract artist and title from <c>Artist - Title</c> or <c>Artist【Title】</c> when artist is missing.
    /// </summary>
    public static bool TrySplitArtistAndTitle(string rawTitle, out string artist, out string title)
    {
        artist = string.Empty;
        title = string.Empty;
        if (string.IsNullOrWhiteSpace(rawTitle))
        {
            return false;
        }

        var trimmed = rawTitle.Trim();
        var dashMatch = DashSeparatorRegex.Match(trimmed);
        if (dashMatch.Success)
        {
            var left = trimmed[..dashMatch.Index].Trim();
            var right = trimmed[(dashMatch.Index + dashMatch.Length)..].Trim();
            if (!string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right))
            {
                artist = left;
                title = right;
                return true;
            }
        }

        var bracketMatch = BracketedTitleRegex.Match(trimmed);
        if (bracketMatch.Success)
        {
            var left = bracketMatch.Groups["artist"].Value.Trim();
            var inner = bracketMatch.Groups["title"].Value.Trim();
            if (!string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(inner))
            {
                artist = left;
                title = inner;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 处理明确按「曲名在前、歌手在后」排布的网页音乐标题：Spotify 网页（<c>Song - song and lyrics by Artist</c> / <c>Song • Artist</c>）
    /// 与中文音乐网站（如 <c>晴天 - 周杰伦 - 单曲 - 网易云音乐</c>、<c>晴天 - 周杰伦 - QQ音乐</c>）。
    /// Splits title-first web music titles such as Spotify web (<c>Song - song and lyrics by Artist</c>, <c>Song • Artist</c>)
    /// and Chinese web music pages (<c>Title - Artist - 网易云音乐/QQ音乐</c>).
    /// </summary>
    private static bool TrySplitTitleFirstWebMetadata(
        string cleanedTitle,
        bool isChineseWebMusicTitle,
        out string title,
        out string artist)
    {
        title = string.Empty;
        artist = string.Empty;
        if (string.IsNullOrWhiteSpace(cleanedTitle))
            return false;

        var spotifyMatch = SpotifyWebTitleRegex.Match(cleanedTitle);
        if (spotifyMatch.Success)
        {
            var t = spotifyMatch.Groups["title"].Value.Trim();
            var a = spotifyMatch.Groups["artist"].Value.Trim();
            if (!string.IsNullOrWhiteSpace(t) && !string.IsNullOrWhiteSpace(a))
            {
                title = t;
                artist = a;
                return true;
            }
        }

        var bulletMatch = BulletSeparatorRegex.Match(cleanedTitle);
        if (bulletMatch.Success)
        {
            var left = cleanedTitle[..bulletMatch.Index].Trim();
            var right = cleanedTitle[(bulletMatch.Index + bulletMatch.Length)..].Trim();
            if (!string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right))
            {
                title = left;
                artist = right;
                return true;
            }
        }

        if (isChineseWebMusicTitle)
        {
            var dashMatch = DashSeparatorRegex.Match(cleanedTitle);
            if (dashMatch.Success)
            {
                var left = cleanedTitle[..dashMatch.Index].Trim();
                var right = cleanedTitle[(dashMatch.Index + dashMatch.Length)..].Trim();
                if (!string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right))
                {
                    title = left;
                    artist = right;
                    return true;
                }
            }
        }

        return false;
    }

    internal static bool IsPlaceholderArtist(string artist) =>
        string.IsNullOrWhiteSpace(artist) || PlaceholderArtists.Contains(artist.Trim());
}
