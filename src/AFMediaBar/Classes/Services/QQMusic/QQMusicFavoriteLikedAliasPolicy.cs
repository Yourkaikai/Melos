using System.Globalization;
using System.Text;

namespace AFMediaBar.Classes.Services.QQMusic;

/// <summary>
/// 红心「同名多版本」回绑：曲库搜索常命中一条 mid，用户在 App 里点赞的是另一条同名 mid，
/// 直接用搜索 mid 查红心会得到 false。在本地「我喜欢」列表里按曲名+歌手（可选时长）找别名条。
/// Heart alias remap for duplicate catalog versions: search often hits one mid while the app heart sits on another
/// mid of the same song — querying the search mid returns false. Look up an alias in the local "I like" list by
/// title+artist (optional duration).
/// </summary>
public static class QQMusicFavoriteLikedAliasPolicy
{
    /// <summary>
    /// 在已喜欢列表里找与查询曲目同名同歌手的最佳条目；没有则 null。
    /// 多条命中时优先时长最接近（有时长时），否则取第一条。
    /// Finds the best liked entry matching the query title+artist; null when none. Among several hits, prefers the
    /// closest duration when known, otherwise the first.
    /// </summary>
    public static QQMusicFavoriteLikedTrack? FindBestAlias(
        IReadOnlyList<QQMusicFavoriteLikedTrack> liked,
        string? title,
        string? artist,
        double? durationSeconds)
    {
        if (liked.Count == 0 || string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var titleKey = NormalizeTitle(title);
        if (string.IsNullOrEmpty(titleKey))
        {
            return null;
        }

        var artistTokens = SplitArtistTokens(artist);
        List<QQMusicFavoriteLikedTrack>? matches = null;

        foreach (var entry in liked)
        {
            if (!string.Equals(NormalizeTitle(entry.Title), titleKey, StringComparison.Ordinal))
            {
                continue;
            }

            if (!ArtistsOverlap(artistTokens, SplitArtistTokens(entry.Artist)))
            {
                continue;
            }

            matches ??= new List<QQMusicFavoriteLikedTrack>();
            matches.Add(entry);
        }

        if (matches is null || matches.Count == 0)
        {
            return null;
        }

        if (matches.Count == 1 || durationSeconds is not > 0)
        {
            return matches[0];
        }

        QQMusicFavoriteLikedTrack? best = null;
        var bestDelta = double.MaxValue;
        foreach (var entry in matches)
        {
            if (entry.IntervalSeconds is not > 0)
            {
                continue;
            }

            var delta = Math.Abs(entry.IntervalSeconds.Value - durationSeconds.Value);
            if (delta < bestDelta)
            {
                bestDelta = delta;
                best = entry;
            }
        }

        return best ?? matches[0];
    }

    /// <summary>曲名归一：小写、去括号脚注、去标点、压空白。/ Title normalize: lower, strip parentheticals, strip punctuation, collapse space.</summary>
    public static string NormalizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var withoutParens = StripParentheticals(title);
        return CollapseKey(withoutParens);
    }

    /// <summary>歌手拆成可比对 token（小写）。/ Split artist into comparable lowercase tokens.</summary>
    public static HashSet<string> SplitArtistTokens(string? artist)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(artist))
        {
            return set;
        }

        var cleaned = StripParentheticals(artist)
            .Replace("feat.", " ", StringComparison.OrdinalIgnoreCase)
            .Replace("ft.", " ", StringComparison.OrdinalIgnoreCase)
            .Replace('&', ' ')
            .Replace(',', ' ')
            .Replace('/', ' ')
            .Replace('、', ' ')
            .Replace('；', ' ')
            .Replace(';', ' ');

        foreach (var part in cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var key = CollapseKey(part);
            if (key.Length > 0)
            {
                set.Add(key);
            }
        }

        return set;
    }

    /// <summary>两端歌手 token 有交集，或一方完整归一串包含另一方。/ Artist tokens overlap, or one normalized blob contains the other.</summary>
    public static bool ArtistsOverlap(HashSet<string> left, HashSet<string> right)
    {
        if (left.Count == 0 || right.Count == 0)
        {
            // 缺歌手时只靠曲名太宽，宁可放过。/ Missing artist is too wide on title alone — skip.
            return false;
        }

        if (left.Overlaps(right))
        {
            return true;
        }

        var leftBlob = string.Concat(left);
        var rightBlob = string.Concat(right);
        return leftBlob.Contains(rightBlob, StringComparison.Ordinal)
            || rightBlob.Contains(leftBlob, StringComparison.Ordinal);
    }

    private static string StripParentheticals(string text)
    {
        var builder = new StringBuilder(text.Length);
        var depth = 0;
        foreach (var ch in text)
        {
            if (ch is '(' or '（' or '[' or '【')
            {
                depth++;
                continue;
            }

            if (ch is ')' or '）' or ']' or '】')
            {
                if (depth > 0)
                {
                    depth--;
                }

                continue;
            }

            if (depth == 0)
            {
                builder.Append(ch);
            }
        }

        return builder.ToString();
    }

    private static string CollapseKey(string text)
    {
        var builder = new StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var ch in text.Normalize(NormalizationForm.FormKC))
        {
            if (char.IsLetterOrDigit(ch))
            {
                if (pendingSpace && builder.Length > 0)
                {
                    // 词间不留空：英文连写也能对上「WhenIWasYourMan」。/ No inter-word spaces so English still matches.
                    pendingSpace = false;
                }

                builder.Append(char.ToLower(ch, CultureInfo.InvariantCulture));
                continue;
            }

            if (char.IsWhiteSpace(ch) || ch is '-' or '_' or '\'' or '’' or '.')
            {
                pendingSpace = true;
            }
        }

        return builder.ToString();
    }
}
