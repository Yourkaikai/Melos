using System.Text;
using System.Text.RegularExpressions;
using AFMediaBar.Classes.Settings;
using Lyricify.Lyrics.Helpers.General;
using Lyricify.Lyrics.Models;
using Lyricify.Lyrics.Searchers;
using Lyricify.Lyrics.Searchers.Helpers;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>按歌曲、艺人和录音版本匹配歌词候选。 / Matches lyric candidates by track, artist, and recording version.</summary>
public static partial class LyricsMatchPolicy
{
    // Serialize first dictionary initialization before parallel catalog comparisons.
    internal static void InitializeConversion() => _ = "體".ToSC(true);

    public static CompareHelper.MatchType ToMinimumMatch(LyricsMatchStrictness strictness) => strictness switch
    {
        LyricsMatchStrictness.Exact => CompareHelper.MatchType.Perfect,
        LyricsMatchStrictness.Strict => CompareHelper.MatchType.VeryHigh,
        _ => CompareHelper.MatchType.High
    };

    // Credits can move between the title and the artist field in different catalogs.
    // Other bracketed or trailing text stays in the title, including the venue or remix name.
    [GeneratedRegex(
        @"(?:[\(\[【]\s*(?:(?:feat(?:uring)?|ft)(?:\.\s*|\s+)|with\s+)(?<guest>[^)\]】]+)[)\]】]|\s+(?:-\s*)?(?:feat(?:uring)?|ft)(?:\.\s*|\s+)(?<guest>[^\(\[【]+)(?=$|[\(\[【]))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex FeaturedCreditRegex();

    [GeneratedRegex(
        @"(?:[\(\[（【]\s*(?:动画电影|大电影|电影|电视剧|网剧|网络剧|动漫|动画片|动画|番剧|国漫|剧场版|游戏|手游|纪录片|综艺|广播剧)?《[^》]+》\s*(?:动画电影|大电影|电影|电视剧|网剧|网络剧|动漫|动画片|动画|番剧|国漫|剧场版|游戏|手游|纪录片|综艺|广播剧)?\s*(?:片头主题曲|片尾主题曲|片头曲|片尾曲|片尾插曲|主题曲|插曲|推广曲|宣传曲|概念曲|角色曲|印象曲|人物曲|原声带|原声|OST)\s*[\)\]）】]|\s*[-–—]\s*(?:动画电影|大电影|电影|电视剧|网剧|网络剧|动漫|动画片|动画|番剧|国漫|剧场版|游戏|手游|纪录片|综艺|广播剧)?《[^》]+》\s*(?:动画电影|大电影|电影|电视剧|网剧|网络剧|动漫|动画片|动画|番剧|国漫|剧场版|游戏|手游|纪录片|综艺|广播剧)?\s*(?:片头主题曲|片尾主题曲|片头曲|片尾曲|片尾插曲|主题曲|插曲|推广曲|宣传曲|概念曲|角色曲|印象曲|人物曲|原声带|原声|OST)(?=$|\s*[\(\[（【]))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex SoundtrackNoteRegex();

    [GeneratedRegex(@"\s*[\(\)\[\]【】「」『』《》〈〉]\s*|\s+[-–—]\s+|\s+", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex TitleSeparatorsRegex();

    [GeneratedRegex(@"^(.+?)\s*[\(\[【]([^\(\)\[\]【】]+)[\)\]】]$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex AliasSuffixRegex();

    [GeneratedRegex(
        @"现场|現場|演唱会|演唱會|伴奏|纯音乐|純音樂|翻唱|混音|重制|重製|倍速|版|试听|試聽|加速|降[调調]|合唱|[纯純]享|原唱|カラオケ|ライブ|ライヴ|カバー|リミックス|インスト|라이브|버전|반주|커버|리믹스|연주|\b(?:кавер|версия|ремикс|минусовка|live|remix|cover|acoustic|instrumental|inst|karaoke|tv\s?size|short|demo|remaster(?:ed)?|ver|version|edit|mix)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionLabelRegex();

    internal static bool IsVersionLabel(string text) => VersionLabelRegex().IsMatch(text);

    [GeneratedRegex(@"[\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}]")]
    private static partial Regex CjkRegex();

    [GeneratedRegex(@"^(?=.*[\u3400-\u9FFF])[\u3400-\u9FFF\p{P}\s\d]+$")]
    private static partial Regex HanLabelRegex();

    [GeneratedRegex(@"(?:\((?<text>[^()]+)\)|\[(?<text>[^\[\]]+)\]|【(?<text>[^【】]+)】|〔(?<text>[^〔〕]+)〕|「(?<text>[^「」]+)」)$")]
    private static partial Regex ChineseSuffixRegex();

    [GeneratedRegex(
        @"演唱[会會]|[现現][场場]|ライブ|ライヴ|라이브|\blive(?=\s*(?:$|[)\]】]|\d{4}\b|\b(?:at|in|from|on|tour|concert|sessions?|album|recordings?|version)\b))|\bunplugged\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LiveReleaseRegex();

    [GeneratedRegex(
        @"伴奏|[纯純][音樂乐]+|カラオケ|インスト|(?<!무)반주|\b(?:instrumentals?|inst|karaoke|off vocal|минусовка)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstrumentalReleaseRegex();

    [GeneratedRegex(
        @"(?:\s*[\(\[【]\s*(?<version>live|现场版?|現場版?|伴奏版?|instrumental)\s*[)\]】]|\s+[-–—]\s+(?<version>live|现场版?|現場版?|伴奏版?|instrumental))$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex GenericVersionRegex();

    [GeneratedRegex(@"(?:\s*[\(\[【](?<label>[^\(\)\[\]【】]+)[\)\]】]|\s+[-–—]\s+(?<label>[^\(\)\[\]【】]+))$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex ReleaseSuffixRegex();

    [GeneratedRegex(@"\s*(?:\((?<rating>explicit|clean)\)|\[(?<rating>explicit|clean)\])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex AlbumRatingRegex();

    /// <summary>Score the original recording, retaining duration, version and all credited performers on every query.</summary>
    internal static CompareHelper.MatchType Evaluate(
        TrackMetadata track, ISearchResult candidate, IReadOnlyList<string>? artistSeparators = null)
    {
        if (track.Title is { Length: > 2048 } || candidate.Title is { Length: > 2048 } ||
            track.Artist is { Length: > 2048 } || track.Album is { Length: > 2048 } ||
            candidate.Album is { Length: > 2048 } || candidate.Artists?.Any(x => x is { Length: > 2048 }) == true ||
            string.IsNullOrWhiteSpace(track.Title) || string.IsNullOrWhiteSpace(candidate.Title) ||
            string.IsNullOrWhiteSpace(track.Artist) || candidate.Artists is not { Length: > 0 } ||
            candidate.Artists.Any(string.IsNullOrWhiteSpace))
            return CompareHelper.MatchType.NoMatch;

        // Lyricify rates a difference of 3.5 s or more as NoMatch for duration.
        // An exact title and artist can still mask that contradiction in its aggregate score.
        if (CompareHelper.CompareDuration(track.DurationMs, candidate.DurationMs) == CompareHelper.DurationMatchType.NoMatch)
            return CompareHelper.MatchType.NoMatch;

        var expectedTitle = track.Title.Normalize(NormalizationForm.FormKC);
        var foundTitle = candidate.Title.Normalize(NormalizationForm.FormKC);
        var (playerAlbum, playerRating) = AlbumAndRating(track.Album);
        var (catalogAlbum, catalogRating) = AlbumAndRating(candidate.Album);
        if (playerRating is not null && catalogRating is not null && playerRating != catalogRating)
            return CompareHelper.MatchType.NoMatch;

        var sameAlbum = !string.IsNullOrWhiteSpace(track.Album) && !string.IsNullOrWhiteSpace(candidate.Album) &&
            (SameText(track.Album, candidate.Album) ||
             (track.DurationMs is > 0 && candidate.DurationMs is > 0 &&
              Math.Abs((long)track.DurationMs.Value - candidate.DurationMs.Value) <= 1500 &&
              QQMusicDesktopCatalog.SameAlbum(track.Album, candidate.Album, allowAlias: true)));
        // Kugou appends "(Explicit)" to some otherwise identical release names. If
        // playback omits this label (or vice versa), require close timing and cap at Balanced.
        var ratingUnconfirmed = !sameAlbum && playerRating != catalogRating && (playerRating == "explicit" || catalogRating == "explicit") &&
            playerAlbum.Length > 0 && SameText(playerAlbum, catalogAlbum);
        if (ratingUnconfirmed)
        {
            if (track.DurationMs is not > 0 || candidate.DurationMs is not > 0 ||
                Math.Abs((long)track.DurationMs.Value - candidate.DurationMs.Value) >= 1500)
                return CompareHelper.MatchType.NoMatch;
            sameAlbum = true;
        }
        var requestedEdition = ReleaseEdition(playerAlbum);
        var foundEdition = ReleaseEdition(catalogAlbum);
        if (!sameAlbum && (requestedEdition is not null || foundEdition is not null) &&
            !(playerRating == catalogRating && track.DurationMs is > 0 && candidate.DurationMs is > 0 &&
              Math.Abs((long)track.DurationMs.Value - candidate.DurationMs.Value) < 1500 &&
              SameLiveAlbumWithOptionalSuffix(expectedTitle, foundTitle, playerAlbum, catalogAlbum)))
        {
            // Some catalogs list "Yellow" on both Parachutes and Live 2003. With no
            // corroborating album, only an explicit version in both records can agree.
            bool explicitLive = playerRating == catalogRating && track.DurationMs is > 0 && candidate.DurationMs is > 0 &&
                Math.Abs((long)track.DurationMs.Value - candidate.DurationMs.Value) < 1500 &&
                SameText(expectedTitle, foundTitle) && TitleOnRelease(expectedTitle, "live") != expectedTitle &&
                (requestedEdition is null && SameText(catalogAlbum, foundTitle) &&
                    !SameText(playerAlbum, TitleOnRelease(expectedTitle, "live")) ||
                 foundEdition is null && SameText(playerAlbum, expectedTitle) &&
                    !SameText(catalogAlbum, TitleOnRelease(foundTitle, "live")));
            if (!explicitLive && !string.IsNullOrWhiteSpace(track.Album) && !string.IsNullOrWhiteSpace(candidate.Album) ||
                (requestedEdition ?? ReleaseEdition(expectedTitle)) != (foundEdition ?? ReleaseEdition(foundTitle)))
                return CompareHelper.MatchType.NoMatch;
        }
        var translationWithoutAlbum = false;
        var quotedChorus = false;
        if (!SameText(TitleKey(expectedTitle), TitleKey(foundTitle)) &&
            !(sameAlbum && requestedEdition == "live" &&
              SameLiveTrackOnAlbum(expectedTitle, foundTitle, playerAlbum, track.Artist)))
        {
            // A translation or a generic edition moved into the album needs corroboration.
            // Named venues, mixes and other specific version details stay in the title.
            // A standalone player may report only the displayed title and a clock.
            // In that case accept a single verified alias at Balanced, never two
            // different subtitles or a translation-only catalog entry.
            var expectedKey = TitleKey(expectedTitle);
            var foundKey = TitleKey(foundTitle);
            var expectedPrimary = WithoutChineseSuffix(expectedKey, allowHanOnly: sameAlbum);
            var foundPrimary = WithoutChineseSuffix(foundKey, allowHanOnly: sameAlbum);
            // BUG-535: a Chinese release may append a sung line containing
            // the original title. Without album evidence require a full duet
            // credit as well as the short title, close duration and no version.
            if (expectedPrimary is null && (playerAlbum.Length == 0 || catalogAlbum.Length == 0) &&
                WithoutChineseSuffix(expectedKey, allowHanOnly: true) is { Length: >= 2 } title &&
                title.All(ch => ch is >= '\u3400' and <= '\u9fff') &&
                ChineseSuffixRegex().Match(expectedKey).Groups["text"].Value is { } lyric &&
                lyric.Length >= title.Length + 3 && lyric.Contains(title, StringComparison.Ordinal))
            {
                expectedPrimary = title;
                quotedChorus = true;
            }
            if (expectedPrimary is not null && foundPrimary is not null)
                return CompareHelper.MatchType.NoMatch;
            translationWithoutAlbum = (playerAlbum.Length == 0 || catalogAlbum.Length == 0) &&
                (expectedPrimary is not null && SameText(expectedPrimary, foundKey) ||
                 foundPrimary is not null && SameText(foundPrimary, expectedKey));
            if ((!sameAlbum && !translationWithoutAlbum) || track.DurationMs is not > 0 || candidate.DurationMs is not > 0 ||
                Math.Abs((long)track.DurationMs.Value - candidate.DurationMs.Value) >= 1500 ||
                !SameText(TitleOnRelease(expectedPrimary ?? WithoutForeignSuffix(expectedKey) ?? expectedKey, requestedEdition),
                          TitleOnRelease(foundPrimary ?? WithoutForeignSuffix(foundKey) ?? foundKey, foundEdition)))
                return CompareHelper.MatchType.NoMatch;
        }

        var separators = artistSeparators is { Count: > 0 } ? artistSeparators : ArtistSeparatorSettings.Default.Separators;
        var expected = Credits([track.Artist], expectedTitle, separators);
        var found = Credits(candidate.Artists, foundTitle, separators);
        // BUG-647. Only these catalogs omit the two verified label credits.
        // Even a confirmed vocalist cannot identify a different take or compilation.
        if (candidate is NeteaseSearchResult or KugouSearchResult &&
            expected.Count == 3 && found.Count == 1 && candidate.Artists.Length == 1 &&
            sameAlbum && !ratingUnconfirmed && track.DurationMs is > 0 && candidate.DurationMs is > 0 &&
            Math.Abs((long)track.DurationMs.Value - candidate.DurationMs.Value) < 1000 &&
            QQMusicDesktopCatalog.SoundtrackVocalist(track.Artist, separators) is { } vocalist &&
            QQMusicDesktopCatalog.SameArtist(vocalist, candidate.Artists[0], true) &&
            (string.Equals(expectedTitle, foundTitle, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(WithoutChineseSuffix(expectedTitle), foundTitle, StringComparison.OrdinalIgnoreCase)))
            return CompareHelper.MatchType.High;

        if (expected.Count == 0 || expected.Count != found.Count || quotedChorus && expected.Count < 2)
            return CompareHelper.MatchType.NoMatch;

        foreach (var artist in expected)
        {
            var index = found.FindIndex(names => names.Overlaps(artist));
            if (index < 0)
                return CompareHelper.MatchType.NoMatch;
            found.RemoveAt(index);
        }

        // Catalog-equivalent title spellings and artist credits have now been verified.
        // Keep the player's album and duration in the SDK comparison, including on alias searches.
        var equivalent = TrackMultiArtistMetadata.GetTrackMultiArtistMetadata(track);
        equivalent.Title = candidate.Title;
        equivalent.Artists = candidate.Artists.ToList();
        if (string.IsNullOrWhiteSpace(equivalent.Album))
            equivalent.Album = null;
        var score = CompareHelper.CompareTrack(equivalent, candidate);
        if (translationWithoutAlbum || ratingUnconfirmed || !sameAlbum && !string.IsNullOrWhiteSpace(track.Album) && !string.IsNullOrWhiteSpace(candidate.Album))
        {
            // Compilations can carry an identical recording. A contradictory release alone
            // cannot justify a strict match; a known matching duration still supports Balanced.
            if (track.DurationMs is not > 0 || candidate.DurationMs is not > 0)
                return CompareHelper.MatchType.NoMatch;
            return score > CompareHelper.MatchType.High ? CompareHelper.MatchType.High : score;
        }
        return score;
    }

    // Kana, Hangul, Cyrillic and other scripts can all occur alongside Han.
    // Pure Kanji is ambiguous: use it as a search hint, but require the album
    // as well as the artist credits and duration before accepting a recording.
    internal static string? WithoutChineseSuffix(string normalized, bool allowHanOnly = false)
    {
        var suffix = ChineseSuffixRegex().Match(normalized);
        var edition = "";
        if (suffix.Success && VersionLabelRegex().IsMatch(suffix.Groups["text"].Value))
        {
            edition = normalized[suffix.Index..];
            normalized = normalized[..suffix.Index].TrimEnd();
            suffix = ChineseSuffixRegex().Match(normalized);
        }
        if (!suffix.Success || suffix.Index == 0) return null;
        var label = suffix.Groups["text"].Value.Trim();
        if (!HanLabelRegex().IsMatch(label) || VersionLabelRegex().IsMatch(label)) return null;
        var primary = normalized[..suffix.Index].TrimEnd();
        if (!primary.Any(char.IsLetter)) return null;
        if (!allowHanOnly && !primary.Any(ch => char.IsLetter(ch) && ch is not (>= '\u3400' and <= '\u9fff' or '々')))
            return null;
        return edition.Length == 0 ? primary : primary + " " + edition;
    }

    // Catalog suggestions can omit a version label. This is a query hint only.
    // Evaluate and MatchesRecording always see the original title, including the edition.
    internal static string SearchTitleHint(string? title)
    {
        var cleaned = WithoutTitleTranslation(LyricsSearch.CleanTitle(title), searchHint: true);
        var suffix = ReleaseSuffixRegex().Match(cleaned);
        return suffix.Success && suffix.Index > 0 && VersionLabelRegex().IsMatch(suffix.Groups["label"].Value)
            ? cleaned[..suffix.Index].TrimEnd() : cleaned;
    }

    internal static string WithoutTitleTranslation(string title, bool searchHint = false)
    {
        var normalized = title.Normalize(NormalizationForm.FormKC).Trim();
        if (WithoutChineseSuffix(normalized, searchHint) is { } original) return original;
        return WithoutForeignSuffix(normalized) ?? title;
    }

    private static string? WithoutForeignSuffix(string normalized)
    {
        var match = AliasSuffixRegex().Match(normalized);
        if (!match.Success) return null;
        var primary = match.Groups[1].Value.Trim();
        var suffix = match.Groups[2].Value;
        if (suffix.Any(char.IsLetter) && !VersionLabelRegex().IsMatch(suffix) &&
            CjkRegex().IsMatch(primary) && !CjkRegex().IsMatch(suffix))
            return primary;
        return null;
    }

    /// <summary>
    /// 仅供已锁定精确音频文件 hash 的酷狗 KRC 候选校验：当录音曲名仅带通用现场尾缀（如 <c>(Live)</c>/<c>(现场)</c>）、
    /// 而同 hash 下的 KRC 候选省略该尾缀且自身不含任何冲突版本标签（如巡演地/DJ/伴奏/Remix）时，在严格校验全部歌手与 ±1.5s 时长后放行。
    /// Strictly for Kugou KRC candidates already looked up by exact audio file hash: permits an omitted generic live
    /// suffix on the candidate title when the candidate carries no conflicting edition/version tag, all credited artists
    /// match, and duration agrees within 1500 ms. Never strips instrumental suffixes.
    /// </summary>
    internal static bool MatchesSameHashOmittedGenericLiveSuffix(TrackMetadata recording, ISearchResult candidate, IReadOnlyList<string>? artistSeparators = null)
    {
        if (string.IsNullOrWhiteSpace(recording.Title) || string.IsNullOrWhiteSpace(candidate.Title) ||
            recording.DurationMs is not > 0 || candidate.DurationMs is not > 0 ||
            Math.Abs((long)recording.DurationMs.Value - candidate.DurationMs.Value) > 1500)
            return false;

        var normalizedRecordingTitle = TitleKey(recording.Title.Normalize(NormalizationForm.FormKC));
        var generic = GenericVersionRegex().Match(normalizedRecordingTitle);
        if (!generic.Success || ReleaseEdition(generic.Groups["version"].Value) != "live")
            return false;

        var baseTitle = normalizedRecordingTitle[..generic.Index].Trim();
        if (baseTitle.Length == 0)
            return false;

        var normalizedCandidateTitle = TitleKey(candidate.Title.Normalize(NormalizationForm.FormKC));
        if (VersionLabelRegex().IsMatch(normalizedCandidateTitle) ||
            LiveReleaseRegex().IsMatch(normalizedCandidateTitle) ||
            InstrumentalReleaseRegex().IsMatch(normalizedCandidateTitle))
            return false;

        var baseTrack = new TrackMetadata
        {
            Title = baseTitle,
            Artist = recording.Artist,
            Album = recording.Album,
            DurationMs = recording.DurationMs
        };
        return Evaluate(baseTrack, candidate, artistSeparators) >= CompareHelper.MatchType.High;
    }

    private static string TitleKey(string title)
    {
        var stripped = SoundtrackNoteRegex().Replace(
            FeaturedCreditRegex().Replace(TrackMetadataNormalizer.StripVideoNoise(title), ""),
            "").Trim();
        return stripped.Length > 0 ? stripped : title.Trim();
    }

    private static (string Name, string? Rating) AlbumAndRating(string? text)
    {
        var album = text?.Trim().Normalize(NormalizationForm.FormKC) ?? "";
        var match = AlbumRatingRegex().Match(album);
        return match.Success
            ? (album[..match.Index].Trim(), match.Groups["rating"].Value.ToLowerInvariant())
            : (album, null);
    }

    // NetEase labels "Yellow (Live 2012)" as "Yellow (Live)" on the same named release.
    // Both titles must explicitly identify a live take; an unverified venue or year stays distinct.
    private static bool SameLiveTrackOnAlbum(string left, string right, string album, string artist)
    {
        string? BaseTitle(string title)
        {
            title = TitleKey(title).Trim();
            var generic = GenericVersionRegex().Match(title);
            if (generic.Success && ReleaseEdition(generic.Groups["version"].Value) == "live")
                return title[..generic.Index];
            var suffix = ReleaseSuffixRegex().Match(title);
            if (!suffix.Success || suffix.Index == 0)
                return null;
            var label = suffix.Groups["label"].Value.Trim();
            if (ReleaseEdition(label) != "live")
                return null;
            return SameText(label, album) || SameText($"{artist} {label}", album)
                ? title[..suffix.Index] : null;
        }

        return BaseTitle(left) is { } first && BaseTitle(right) is { } second && SameText(first, second);
    }

    private static string? ReleaseEdition(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (InstrumentalReleaseRegex().IsMatch(text)) return "instrumental";
        return LiveReleaseRegex().IsMatch(text) ? "live" : null;
    }

    // BUG-939: only the album's generic live suffix may be omitted. Keep both title
    // markers, all credits and the normal mismatched-album score ceiling (High).
    private static bool SameLiveAlbumWithOptionalSuffix(string title, string otherTitle, string album, string otherAlbum)
    {
        var left = TitleOnRelease(album, "live");
        var right = TitleOnRelease(otherAlbum, "live");
        return (left != album) != (right != otherAlbum) &&
            !string.IsNullOrWhiteSpace(left) && SameText(left, right) && ReleaseEdition(left) is null &&
            SameText(title, otherTitle) && TitleOnRelease(title, "live") != title &&
            TitleOnRelease(otherTitle, "live") != otherTitle;
    }

    private static string TitleOnRelease(string title, string? edition)
    {
        var marker = GenericVersionRegex().Match(title);
        return marker.Success && ReleaseEdition(marker.Groups["version"].Value) == edition
            ? title[..marker.Index] : title;
    }

    private static bool SameText(string left, string right) =>
        string.Equals(TextKey(left), TextKey(right), StringComparison.OrdinalIgnoreCase);

    private static string TextKey(string value) =>
        TitleSeparatorsRegex().Replace(NormalizeText(value), " ").Trim();

    internal static string NormalizeText(string text) =>
        TrackText.Clean(text).Normalize(NormalizationForm.FormKC).Replace('’', '\'').Replace('‘', '\'').Replace('〜', '~')
            .Replace('・', '·').Replace('−', '-').Replace('桜', '樱').Replace('気', '气').Replace('駅', '驿').Trim().ToSC(true);

    private static List<HashSet<string>> Credits(
        IEnumerable<string> artists, string title, IReadOnlyList<string>? separators)
    {
        var guests = FeaturedCreditRegex().Matches(title).Select(match => match.Groups["guest"].Value);
        var result = new List<HashSet<string>>();
        foreach (var name in artists.Select(TrackMetadataNormalizer.CleanArtistChannelNoise)
                     .Concat(guests)
                     .SelectMany(value => ArtistSeparatorPolicy.Split(value, separators)))
        {
            var normalized = NormalizeText(name);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { normalized };
            var alias = AliasSuffixRegex().Match(normalized);
            if (alias.Success)
            {
                names.Add(alias.Groups[1].Value.Trim());
                names.Add(alias.Groups[2].Value.Trim());
            }
            if (!result.Any(existing => existing.Overlaps(names)))
                result.Add(names);
        }
        return result;
    }
}
