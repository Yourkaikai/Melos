using System.Text.RegularExpressions;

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
    private static readonly Regex FileExtensionRegex = new(
        @"\.(?:mp3|flac|wav|m4a|aac|ogg|opus|ape|wma|alac|dsf|dff|mp4|mkv|webm|mov)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SiteSuffixRegex = new(
        @"(?:\s*[-–—|]\s*(?:YouTube\s*Music|YouTube|bilibili|B站)|_哔哩哔哩_bilibili)+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex BracketedVideoNoiseRegex = new(
        @"\s*[\(\[（【「]\s*(?:Official\s+(?:Music\s+)?Video|Official\s+Audio|Official\s+MV|Official\s+M/V|Official\s+Lyric(?:s)?\s+Video|Official\s+Visualizer|Music\s+Video|Lyric(?:s)?\s+Video|Audio\s+Only|Visualizer|Lyrics?|M/?V|HD|4K|HQ|UHD|1080P|60FPS|官方\s*MV|官方完整版|完整版|高清(?:版)?|纯享(?:版)?|歌词(?:版)?|动态歌词)\s*[\)\]）】」]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex TrailingVideoNoiseRegex = new(
        @"(?:\s+[-–—|]\s*|\s+|(?<=[】》\)\]）】」])\s*)(?:Official\s+(?:Music\s+)?Video|Official\s+Audio|Official\s+MV|Official\s+M/V|Official\s+Lyric(?:s)?\s+Video|Official\s+Visualizer|Music\s+Video|Lyric(?:s)?\s+Video)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ArtistTopicSuffixRegex = new(
        @"\s*[-–—]\s*Topic\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ArtistOfficialSuffixRegex = new(
        @"(?:\s*[\(\[（【]\s*Official\s*[\)\]）】]|\s+Official\s+Channel|\s+官方频道)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex DashSeparatorRegex = new(
        @"\s+[-–—]\s+",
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
        "哔哩哔哩"
    };

    /// <summary>
    /// 规范化曲名与歌手用于歌词和在线封面检索。
    /// Normalizes a track title and artist for lyric lookup and online artwork enrichment.
    /// </summary>
    public static NormalizedTrackMetadata NormalizeForEnrichment(string? title, string? artist, string? sourceId = null)
    {
        var cleanedTitle = StripVideoNoise(title);
        var cleanedArtist = CleanArtistChannelNoise(artist);

        if (IsPlaceholderArtist(cleanedArtist))
        {
            cleanedArtist = string.Empty;
        }

        if (string.IsNullOrEmpty(cleanedArtist) && !string.IsNullOrEmpty(cleanedTitle))
        {
            if (TrySplitArtistAndTitle(cleanedTitle, out var extractedArtist, out var extractedTitle))
            {
                cleanedArtist = CleanArtistChannelNoise(extractedArtist);
                cleanedTitle = StripVideoNoise(extractedTitle);
            }
        }

        return new NormalizedTrackMetadata(cleanedTitle, cleanedArtist);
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

        var value = title.Trim();
        value = FileExtensionRegex.Replace(value, string.Empty).Trim();
        value = SiteSuffixRegex.Replace(value, string.Empty).Trim();
        value = BracketedVideoNoiseRegex.Replace(value, string.Empty).Trim();
        value = TrailingVideoNoiseRegex.Replace(value, string.Empty).Trim();
        value = SiteSuffixRegex.Replace(value, string.Empty).Trim();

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

        var value = artist.Trim();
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

    private static bool IsPlaceholderArtist(string artist) =>
        string.IsNullOrWhiteSpace(artist) || PlaceholderArtists.Contains(artist.Trim());
}
