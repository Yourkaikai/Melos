using System.Globalization;
using System.Text;

namespace AFMediaBar.Classes.Services.QQMusic;

/// <summary>
/// 红心「已喜欢曲库直达 + 同名多版本回绑」策略：
/// - 阶段 0 直达：搜索前先在本地已拉取的「我喜欢」曲库缓存里按统一评分器做高置信唯一匹配，
///   命中即可零搜索直接识别并回绑用户真正收藏的 mid/id；
/// - 搜后别名回绑：曲库搜索命中一条未点赞的 mid 时，在「我喜欢」里按同版本、同歌手、近时长回绑到用户收藏的版本。
///
/// Heart "direct liked-catalog hit + duplicate-version alias remap" policy:
/// - Stage 0 direct hit: before running catalog search, checks the already-fetched "I like" playlist cache via
///   <see cref="QQMusicTrackMatchScorer"/> for a unique high-confidence match;
/// - Post-search alias remap: when catalog search lands on an unhearted sibling mid, remaps onto the user's liked mid
///   while enforcing edition and duration guards.
/// </summary>
public static class QQMusicFavoriteLikedAliasPolicy
{
    /// <summary>
    /// 阶段 0：在已拉取的「我喜欢」列表中直接寻找唯一的高置信度匹配（曲名核心一致 + 歌手重叠 + 版本守卫 + 时长 ≤ 6s）。
    /// Stage 0: finds a unique, high-confidence match directly inside the cached "I like" playlist (core title match +
    /// artist overlap + edition guard + duration within 6s when available).
    /// </summary>
    public static QQMusicFavoriteLikedTrack? FindDirectMatch(
        IReadOnlyList<QQMusicFavoriteLikedTrack> liked,
        string? title,
        string? artist,
        double? durationSeconds,
        IReadOnlyList<string>? artistSeparators = null) =>
        FindDirectMatch(liked, title, artist, durationSeconds, artistSeparators, default);

    internal static QQMusicFavoriteLikedTrack? FindDirectMatch(
        IReadOnlyList<QQMusicFavoriteLikedTrack> liked,
        string? title,
        string? artist,
        double? durationSeconds,
        IReadOnlyList<string>? artistSeparators,
        QQMusicFavoriteEdition edition)
    {
        if (liked.Count == 0 || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist))
        {
            return null;
        }

        var hasDuration = durationSeconds is > 10;
        var scored = new List<(QQMusicFavoriteLikedTrack Entry, QQMusicTrackMatchScore Score)>();
        var seenMids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in liked)
        {
            if (entry.Id is <= 0 or > int.MaxValue || !edition.Accepts(entry) ||
                string.IsNullOrWhiteSpace(entry.Mid) ||
                string.IsNullOrWhiteSpace(entry.Title) ||
                !seenMids.Add(entry.Mid))
            {
                continue;
            }

            if (hasDuration && entry.IntervalSeconds is > 0 &&
                Math.Abs(entry.IntervalSeconds.Value - durationSeconds!.Value) > 6.0)
            {
                continue;
            }

            var candidate = ToCandidate(entry);
            var score = QQMusicTrackMatchScorer.ScoreCandidate(
                title,
                artist,
                durationSeconds,
                candidate,
                queryAlbum: null,
                artistSeparators: artistSeparators);

            if (score.IsRejected || score.Confidence < QQMusicTrackMatchConfidence.High)
            {
                continue;
            }

            // When player duration is known:
            // - if the liked entry has a duration, require >= 85 (exact/core title + strong artist + close duration <= 6s);
            // - if the liked entry lacks duration, require exact artist credit match (>= 35) so a partial-credit hit never hijacks Stage 0.
            if (hasDuration)
            {
                if (entry.IntervalSeconds is > 0 && score.TotalScore < 85)
                {
                    continue;
                }

                if (entry.IntervalSeconds is not > 0 && score.ArtistScore < 35)
                {
                    continue;
                }
            }

            scored.Add((entry, score));
        }

        if (scored.Count == 0)
        {
            return null;
        }

        scored.Sort((a, b) =>
        {
            var scoreCompare = b.Score.TotalScore.CompareTo(a.Score.TotalScore);
            if (scoreCompare != 0)
            {
                return scoreCompare;
            }

            if (hasDuration)
            {
                var deltaA = a.Entry.IntervalSeconds is > 0 ? Math.Abs(a.Entry.IntervalSeconds.Value - durationSeconds!.Value) : double.MaxValue;
                var deltaB = b.Entry.IntervalSeconds is > 0 ? Math.Abs(b.Entry.IntervalSeconds.Value - durationSeconds!.Value) : double.MaxValue;
                return deltaA.CompareTo(deltaB);
            }

            return 0;
        });

        var top = scored[0];
        if (!hasDuration && scored.Count > 1)
        {
            // Without player timing, refuse to pick when two tied liked entries have conflicting durations (> 6s).
            var topTierDurations = scored
                .Where(item => top.Score.TotalScore - item.Score.TotalScore <= 2.0 && item.Entry.IntervalSeconds is > 0)
                .Select(item => item.Entry.IntervalSeconds!.Value)
                .ToArray();
            if (topTierDurations.Length > 1 && topTierDurations.Max() - topTierDurations.Min() > 6)
            {
                return null;
            }
        }

        return top.Entry;
    }

    /// <summary>
    /// 在已喜欢列表里找与查询曲目同名同歌手同版本的最佳条目；没有则 null。
    /// 多条命中时优先评分最高且时长最接近（有时长时），否则取第一条。
    /// Finds the best liked entry matching the query title, artist, and edition; null when none. Among several hits,
    /// prefers the highest score and closest duration when known, otherwise the first.
    /// </summary>
    public static QQMusicFavoriteLikedTrack? FindBestAlias(
        IReadOnlyList<QQMusicFavoriteLikedTrack> liked,
        string? title,
        string? artist,
        double? durationSeconds,
        IReadOnlyList<string>? artistSeparators = null) =>
        FindBestAlias(liked, title, artist, durationSeconds, artistSeparators, default);

    internal static QQMusicFavoriteLikedTrack? FindBestAlias(
        IReadOnlyList<QQMusicFavoriteLikedTrack> liked,
        string? title,
        string? artist,
        double? durationSeconds,
        IReadOnlyList<string>? artistSeparators,
        QQMusicFavoriteEdition edition)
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

        var expectedEditions = QQMusicTrackMatchScorer.DetectEditionFlags(title);
        var artistTokens = SplitArtistTokens(artist);
        List<QQMusicFavoriteLikedTrack>? matches = null;

        foreach (var entry in liked)
        {
            if (!string.Equals(NormalizeTitle(entry.Title), titleKey, StringComparison.Ordinal) || !edition.Accepts(entry))
            {
                continue;
            }

            // Edition guard: never alias studio <-> Live / DJ / Remix / Cover / Instrumental / Acoustic / SpeedEdit.
            if (QQMusicTrackMatchScorer.DetectEditionFlags(entry.Title) != expectedEditions)
            {
                continue;
            }

            var artistsMatch = QQMusicTrackMatchScorer.HasArtistOverlap(artist, entry.Artist, artistSeparators)
                || ArtistsOverlap(artistTokens, SplitArtistTokens(entry.Artist));
            if (!artistsMatch)
            {
                continue;
            }

            if (durationSeconds is > 10 && entry.IntervalSeconds is > 0 &&
                Math.Abs(entry.IntervalSeconds.Value - durationSeconds.Value) > 15.0)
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

    /// <summary>曲名归一：小写、去括号脚注与分级标签、去标点、压空白、繁转简。/ Title normalize: lowercase, strip parentheticals/rating tags, strip punctuation, collapse whitespace, traditional to simplified.</summary>
    public static string NormalizeTitle(string? title) =>
        QQMusicTrackMatchScorer.NormalizeCoreTitleCompact(title);

    /// <summary>歌手拆成可比对 token（小写，兼容多分隔符与中英脚本边界）。/ Split artist into comparable lowercase tokens across delimiters and CJK/Latin boundaries.</summary>
    public static HashSet<string> SplitArtistTokens(string? artist)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(artist))
        {
            return set;
        }

        var cleaned = StripParentheticals(artist)
            .Replace("featuring", "/", StringComparison.OrdinalIgnoreCase)
            .Replace("feat.", "/", StringComparison.OrdinalIgnoreCase)
            .Replace("ft.", "/", StringComparison.OrdinalIgnoreCase)
            .Replace(" with ", "/", StringComparison.OrdinalIgnoreCase)
            .Replace('&', '/')
            .Replace('＆', '/')
            .Replace(',', '/')
            .Replace('，', '/')
            .Replace('、', '/')
            .Replace('；', '/')
            .Replace(';', '/')
            .Replace('×', '/');

        foreach (var part in cleaned.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var key = CollapseKey(part);
            if (key.Length > 0)
            {
                set.Add(key);
            }
        }

        return set;
    }

    /// <summary>两端歌手 token 有交集。/ Whether the two artist token sets overlap.</summary>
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
        return leftBlob.Length >= 3 && rightBlob.Length >= 3
            && string.Equals(leftBlob, rightBlob, StringComparison.Ordinal);
    }

    private static QQMusicTrackCandidate ToCandidate(QQMusicFavoriteLikedTrack entry)
    {
        var artists = string.IsNullOrWhiteSpace(entry.Artist)
            ? Array.Empty<string>()
            : entry.Artist.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return new QQMusicTrackCandidate(
            Mid: entry.Mid.Trim(),
            Id: entry.Id,
            Title: entry.Title,
            Artists: artists,
            Album: null,
            DurationMs: entry.IntervalSeconds is > 0 and <= int.MaxValue / 1000 ? entry.IntervalSeconds.Value * 1000 : null);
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
        foreach (var ch in text.Normalize(NormalizationForm.FormKC))
        {
            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(char.ToLower(ch, CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString();
    }
}
