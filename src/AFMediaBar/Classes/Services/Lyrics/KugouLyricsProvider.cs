using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using Lyricify.Lyrics.Models;
using Lyricify.Lyrics.Providers.Web.Kugou;
using Lyricify.Lyrics.Searchers;
using Lyricify.Lyrics.Searchers.Helpers;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>
/// 酷狗歌词源：按曲名歌手搜索曲目拿到文件 hash，再按 hash 找到歌词候选并取解密后的 KRC 逐字歌词。
/// The Kugou source: searches a track by title and artist to obtain its file hash, looks up the lyric candidates by that
/// hash, and retrieves the decrypted KRC syllable lyrics.
///
/// 候选按曲目时长挑最接近的一个：同一个 hash 下可能同时存在原词、译词与不同版本。
/// The candidate closest in duration is chosen, because one hash can carry the original lyrics, a translation, and several
/// versions at the same time.
///
/// 已知限制：KRC 自带的译文行本轮不解析（提供译文的是网易云、QQ 音乐与汽水音乐）。
/// Known limitation: the translation lines a KRC file may carry are not parsed in this round (NetEase, QQ Music and
/// SodaMusic are the sources that supply translations); .
/// </summary>
public sealed class KugouLyricsProvider : ILyricsProvider
{
    private readonly Api _api = new();
    private readonly KugouSearcher _searcher = new();

    public string SourceName => LyricsSourceCatalog.Kugou;

    public async Task<LyricsResult?> GetLyricsAsync(
        LyricsRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Artist))
        {
            return null;
        }

        var track = LyricsSearch.ToTrackMetadata(request);
        var minimumMatch = LyricsMatchPolicy.ToMinimumMatch(request.MatchStrictness);
        // The SDK inserts the keyword directly into Kugou's query string. Preserve
        // an ampersand or plus sign in a title or a pair of credited artists.
        var match = await LyricsSearch.FindAsync(track, query => _searcher.SearchForResults(Uri.EscapeDataString(query)),
            minimumMatch, cancellationToken, request.ArtistSeparators);
        if (match is not KugouSearchResult kugou || string.IsNullOrWhiteSpace(kugou.Hash))
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var candidate = await FindCandidateAsync(kugou, cancellationToken);
        if (candidate is null)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        string? krc;
        try
        {
            krc = await Lyricify.Lyrics.Decrypter.Krc.Helper.GetLyricsAsync(candidate.Id, candidate.AccessKey)
                .WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(krc))
        {
            return null;
        }

        var document = LyricsTextParser.Parse(
            krc,
            request: request,
            durationSeconds: request.DurationSeconds,
            filterInfoLines: request.FilterInfoLines);
        return document.Lines.Count > 0
            ? new LyricsResult(SourceName, document, LyricsAdoptionPolicy.ToScore(kugou.MatchType))
            {
                TimingKey = $"{SourceName}:{kugou.Hash}:{candidate.Id}"
            }
            : null;
    }

    private async Task<SearchLyricsResponse.Candidate?> FindCandidateAsync(
        KugouSearchResult recording,
        CancellationToken cancellationToken)
    {
        SearchLyricsResponse? response;
        try
        {
            response = await _api.GetSearchLyrics(hash: recording.Hash).WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return SelectCandidate(recording, response?.Candidates ?? []);
    }

    internal static SearchLyricsResponse.Candidate? SelectCandidate(
        KugouSearchResult recording, IEnumerable<SearchLyricsResponse.Candidate> candidates)
    {
        // Both the catalog result and the lyric candidates report milliseconds. A hash can
        // have several user-contributed timings, each with its own song and singer fields.
        var track = new TrackMetadata { Title = recording.Title, Artist = string.Join("、", recording.Artists),
            Album = recording.Album, DurationMs = recording.DurationMs };
        return candidates
            .Where(c => !string.IsNullOrWhiteSpace(c.Id) && !string.IsNullOrWhiteSpace(c.AccessKey) &&
                        !string.IsNullOrWhiteSpace(c.Singer))
            // The lookup used this recording's hash alone. Its album supplies the release
            // context when a lyric title omits a generic "(Live)" suffix.
            .Where(c => LyricsMatchPolicy.Evaluate(track, new KugouSearchResult(
                c.Song, [c.Singer], recording.Album, null, c.Duration, recording.Hash)) >= CompareHelper.MatchType.High)
            .OrderBy(c => recording.DurationMs is > 0 ? Math.Abs((long)c.Duration - recording.DurationMs.Value) : 0)
            .ThenByDescending(c => c.Score)
            .FirstOrDefault();
    }
}
