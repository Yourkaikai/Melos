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
    public static CompareHelper.MatchType ToMinimumMatch(LyricsMatchStrictness strictness) => strictness switch
    {
        LyricsMatchStrictness.Exact => CompareHelper.MatchType.Perfect,
        LyricsMatchStrictness.Strict => CompareHelper.MatchType.VeryHigh,
        _ => CompareHelper.MatchType.High
    };

    // Credits can move between the title and the artist field in different catalogs.
    // Other bracketed or trailing text stays in the title, including the venue or remix name.
    [GeneratedRegex(
        @"(?:[\(\[【]\s*(?:feat(?:uring)?\.?|ft\.?|with)\s+(?<guest>[^)\]】]+)[)\]】]|\s+(?:-\s*)?(?:feat(?:uring)?\.?|ft\.?)\s+(?<guest>[^\(\[【]+)$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FeaturedCreditRegex();

    [GeneratedRegex(@"[\(\[【]\s*(?:电影|电视剧|网剧|动漫)?《[^》]+》(?:片头曲|片尾曲|片尾主题曲|主题曲|插曲|推广曲)\s*[)\]】]")]
    private static partial Regex SoundtrackNoteRegex();

    [GeneratedRegex(@"\s*[\(\)\[\]【】]\s*|\s+[-–—]\s+|\s+")]
    private static partial Regex TitleSeparatorsRegex();

    [GeneratedRegex(@"^(.+?)\s*[\(\[【]([^\(\)\[\]【】]+)[\)\]】]$")]
    private static partial Regex AliasSuffixRegex();

    [GeneratedRegex(
        @"现场|現場|演唱会|演唱會|伴奏|纯音乐|純音樂|翻唱|混音|重制|重製|倍速|版|试听|試聽|カラオケ|\b(?:live|remix|cover|acoustic|instrumental|inst|karaoke|tv\s?size|short|demo|remaster(?:ed)?|ver|version|edit|mix)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionLabelRegex();

    [GeneratedRegex(@"[\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}]")]
    private static partial Regex CjkRegex();

    [GeneratedRegex(
        @"演唱[会會]|[现現][场場]|\blive(?=\s*(?:$|[)\]】]|\d{4}\b|\b(?:at|in|from|on|tour|concert|sessions?|album|recordings?|version)\b))|\bunplugged\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LiveReleaseRegex();

    [GeneratedRegex(
        @"伴奏|[纯純][音樂乐]+|カラオケ|\b(?:instrumentals?|karaoke|off vocal)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstrumentalReleaseRegex();

    [GeneratedRegex(
        @"(?:\s*[\(\[【]\s*(?<version>live|现场版?|現場版?|伴奏版?|instrumental)\s*[)\]】]|\s+[-–—]\s+(?<version>live|现场版?|現場版?|伴奏版?|instrumental))$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GenericVersionRegex();

    [GeneratedRegex(@"(?:\s*[\(\[【](?<label>[^\(\)\[\]【】]+)[\)\]】]|\s+[-–—]\s+(?<label>[^\(\)\[\]【】]+))$")]
    private static partial Regex ReleaseSuffixRegex();

    [GeneratedRegex(@"\s*(?:\((?<rating>explicit|clean)\)|\[(?<rating>explicit|clean)\])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AlbumRatingRegex();

    /// <summary>Score the original recording, retaining duration, version and all credited performers on every query.</summary>
    internal static CompareHelper.MatchType Evaluate(
        TrackMetadata track, ISearchResult candidate, IReadOnlyList<string>? artistSeparators = null)
    {
        if (string.IsNullOrWhiteSpace(track.Title) || string.IsNullOrWhiteSpace(candidate.Title) ||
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
            SameText(track.Album, candidate.Album);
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
        if (!sameAlbum && (requestedEdition is not null || foundEdition is not null))
        {
            // Some catalogs list "Yellow" on both Parachutes and Live 2003. With no
            // corroborating album, only an explicit version in both records can agree.
            if (!string.IsNullOrWhiteSpace(track.Album) && !string.IsNullOrWhiteSpace(candidate.Album) ||
                (requestedEdition ?? ReleaseEdition(expectedTitle)) != (foundEdition ?? ReleaseEdition(foundTitle)))
                return CompareHelper.MatchType.NoMatch;
        }
        if (!SameText(TitleKey(expectedTitle), TitleKey(foundTitle)) &&
            !(sameAlbum && requestedEdition == "live" &&
              SameLiveTrackOnAlbum(expectedTitle, foundTitle, playerAlbum, track.Artist)))
        {
            // A translation or a generic edition moved into the album needs corroboration.
            // Named venues, mixes and other specific version details stay in the title.
            if (!sameAlbum || track.DurationMs is not > 0 || candidate.DurationMs is not > 0 ||
                Math.Abs((long)track.DurationMs.Value - candidate.DurationMs.Value) >= 1500 ||
                !SameText(TitleOnRelease(expectedTitle, requestedEdition), TitleOnRelease(foundTitle, foundEdition)))
                return CompareHelper.MatchType.NoMatch;
        }

        var separators = artistSeparators is { Count: > 0 } ? artistSeparators : ArtistSeparatorSettings.Default.Separators;
        var expected = Credits([track.Artist], expectedTitle, separators);
        var found = Credits(candidate.Artists, foundTitle, separators);
        if (expected.Count == 0 || expected.Count != found.Count)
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
        if (ratingUnconfirmed || !sameAlbum && !string.IsNullOrWhiteSpace(track.Album) && !string.IsNullOrWhiteSpace(candidate.Album))
        {
            // Compilations can carry an identical recording. A contradictory release alone
            // cannot justify a strict match; a known matching duration still supports Balanced.
            if (track.DurationMs is not > 0 || candidate.DurationMs is not > 0)
                return CompareHelper.MatchType.NoMatch;
            return score > CompareHelper.MatchType.High ? CompareHelper.MatchType.High : score;
        }
        return score;
    }

    internal static string WithoutTitleTranslation(string title)
    {
        var match = AliasSuffixRegex().Match(title.Normalize(NormalizationForm.FormKC).Trim());
        if (match.Success && !VersionLabelRegex().IsMatch(match.Groups[2].Value) &&
            CjkRegex().IsMatch(match.Groups[1].Value) != CjkRegex().IsMatch(match.Groups[2].Value))
            return match.Groups[1].Value.Trim();
        return title;
    }

    private static string TitleKey(string title) =>
        SoundtrackNoteRegex().Replace(FeaturedCreditRegex().Replace(TrackMetadataNormalizer.StripVideoNoise(title), ""), "");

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

    private static string TitleOnRelease(string title, string? edition)
    {
        var translated = WithoutTitleTranslation(TitleKey(title));
        var marker = GenericVersionRegex().Match(translated);
        return marker.Success && ReleaseEdition(marker.Groups["version"].Value) == edition
            ? translated[..marker.Index] : translated;
    }

    private static bool SameText(string left, string right) =>
        string.Equals(TextKey(left), TextKey(right), StringComparison.OrdinalIgnoreCase);

    private static string TextKey(string value) =>
        TitleSeparatorsRegex().Replace(NormalizeText(value), " ").Trim();

    private static string NormalizeText(string text) =>
        text.Normalize(NormalizationForm.FormKC).Replace('’', '\'').Trim().ToSC(true);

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
