using System.Text;
using AFMediaBar.Classes.Models;
using Lyricify.Lyrics.Searchers.Helpers;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>
/// 根据录音匹配分、原生来源与用户排序选择歌词。
/// Compares source match scores, native recordings and the user's source order.
/// </summary>
public static class LyricsAdoptionPolicy
{
    /// <summary>
    /// QQ 排在首位且达到门槛时可提前采纳，已确认的满分录音优先。
    /// A leading QQ source can return early at this score. An already verified perfect match takes precedence.
    /// </summary>
    public const int QQMusicImmediateThreshold = 80;

    /// <summary>匹配等级换算成 0-100 分。/ Maps a match type onto the 0-100 scale.</summary>
    public static int ToScore(CompareHelper.MatchType? matchType) => matchType switch
    {
        CompareHelper.MatchType.Perfect => 100,
        CompareHelper.MatchType.VeryHigh => 85,
        CompareHelper.MatchType.High => 70,
        CompareHelper.MatchType.PrettyHigh => 55,
        CompareHelper.MatchType.Medium => 40,
        CompareHelper.MatchType.Low => 25,
        CompareHelper.MatchType.VeryLow => 10,
        _ => 0
    };

    /// <summary>QQ 直通判定。/ Whether the QQ result passes the immediate-adoption gate.</summary>
    public static bool PassesQQMusicGate(int score) => score >= QQMusicImmediateThreshold;

    internal static bool NativeRequiresPerfectSearchMatch(string? source) =>
        source is LyricsSourceCatalog.NetEaseSearch or LyricsSourceCatalog.Kugou;

    // QQ's legacy LRC uses centiseconds. Only upgrade when the entire lyric and its
    // timing agree across catalogs, including repeated choruses and instrumental gaps.
    internal static bool IsSameTimelineWithWords(LyricDocument native, LyricsResult candidate) =>
        candidate.MatchScore == 100 && native.Lines.Count >= 2 &&
        native.Lines.Count == candidate.Document.Lines.Count &&
        candidate.Document.Lines.Any(line => line.Words.Count > 1) &&
        native.Lines.Zip(candidate.Document.Lines).All(pair =>
            string.Equals(pair.First.Text.Trim(), pair.Second.Text.Trim(), StringComparison.Ordinal) &&
            Math.Abs(pair.First.Start - pair.Second.Start) <= 0.020 &&
            (string.IsNullOrEmpty(pair.First.Translation) || !string.IsNullOrEmpty(pair.Second.Translation)) &&
            (string.IsNullOrEmpty(pair.First.Romanization) || !string.IsNullOrEmpty(pair.Second.Romanization)));

    // Independent NetEase LRC and karaoke transcriptions can split phrases differently.
    // Require the entire sung text in order and check a timed syllable at every native line start.
    internal static bool CanUpgradeNativeLines(LyricsResult native, LyricsResult candidate, double? durationSeconds)
    {
        if (IsSameTimelineWithWords(native.Document, candidate))
            return true;
        if (native.Source is not (LyricsSourceCatalog.NetEase or LyricsSourceCatalog.NetEaseSearch) ||
            durationSeconds is not > 0 || candidate.MatchScore != 100 || native.Document.Lines.Count < 2 ||
            !candidate.Document.Lines.Any(line => line.Words.Count > 1))
            return false;

        var nativeText = new StringBuilder();
        var anchors = new Dictionary<int, double>();
        foreach (var line in native.Document.Lines)
        {
            if (line.Translation is not null || line.Romanization is not null)
                return false;
            var start = nativeText.Length;
            AppendSungText(nativeText, line.Text);
            if (nativeText.Length == start)
                return false;
            anchors.Add(start, line.Start);
        }

        var timedText = new StringBuilder();
        bool usedLateStamp = false;
        foreach (var line in candidate.Document.Lines)
        {
            if (line.Words.Count == 0 || line.IsBackground)
                return false;
            foreach (var word in line.Words)
            {
                var start = timedText.Length;
                AppendSungText(timedText, word.Text);
                if (timedText.Length == start || !anchors.Remove(start, out var nativeStart))
                    continue;
                double difference = nativeStart - word.Start;
                if (Math.Abs(difference) <= 1.25)
                    continue;

                // On 小胡同 one of 48 LRC stamps lands 2.419s into the sung phrase. Allow a
                // single late interior stamp if at least 95% agree and the phrase is still sung.
                if (usedLateStamp || native.Document.Lines.Count < 20 || start == 0 || anchors.Count == 0 ||
                    difference <= 0 || difference > 2.5 || nativeStart >= line.Words[^1].End)
                    return false;
                usedLateStamp = true;
            }
        }
        return anchors.Count == 0 && nativeText.Equals(timedText);
    }

    private static void AppendSungText(StringBuilder target, string text)
    {
        foreach (var character in text)
            if (!char.IsWhiteSpace(character) && !char.IsPunctuation(character))
                target.Append(character);
    }

    /// <summary>
    /// 从候选中选出被采纳的来源。
    /// Picks the adopted source among the candidates.
    /// </summary>
    /// <param name="candidates">候选（来源名 + 匹配分）；分数已由各提供器盖好。/ Candidates (source name + score); scores were stamped by the providers.</param>
    /// <param name="preferredSourceName">当前播放器的曲库；按元数据搜索的同源结果需要满分才优先。/ The player's catalog; a native metadata search needs a perfect match for priority.</param>
    /// <param name="priorityOrder">用户的来源顺序，仅用于分数持平时的裁决。/ The user's source order, only for breaking score ties.</param>
    /// <returns>被采纳的来源名；候选为空时为 null / The adopted source name, or null without candidates.</returns>
    public static string? Adopt(
        IReadOnlyList<(string Source, int Score)> candidates,
        string? preferredSourceName,
        IReadOnlyList<string> priorityOrder)
    {
        if (candidates.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrEmpty(preferredSourceName))
        {
            var preferred = candidates.FirstOrDefault(candidate =>
                string.Equals(candidate.Source, preferredSourceName, StringComparison.Ordinal));
            if (preferred.Source is not null &&
                (!NativeRequiresPerfectSearchMatch(preferredSourceName) || preferred.Score == 100))
            {
                return preferred.Source;
            }
        }

        var highest = candidates.Max(candidate => candidate.Score);
        return candidates
            .Where(candidate => candidate.Score == highest)
            .OrderBy(candidate => PriorityOf(candidate.Source, priorityOrder))
            .First().Source;
    }

    /// <summary>来源在用户顺序里的位次；不在表中的来源排最后。/ The source's rank in the user's order; unknown sources rank last.</summary>
    private static int PriorityOf(string source, IReadOnlyList<string> priorityOrder)
    {
        for (var index = 0; index < priorityOrder.Count; index++)
        {
            if (string.Equals(priorityOrder[index], source, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return int.MaxValue;
    }
}
