using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using Lyricify.Lyrics.Models;
using Lyricify.Lyrics.Providers.Web.Kugou;
using Lyricify.Lyrics.Searchers;
using Lyricify.Lyrics.Searchers.Helpers;
using KrcHelper = Lyricify.Lyrics.Decrypter.Krc.Helper;
using System.Net.Http;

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
    // A cold proxied search can take 3–4 seconds before the two lyric requests.
    // The caller's token still bounds the whole attempt, including both downloads.
    private static readonly TimeSpan CatalogBudget = TimeSpan.FromSeconds(6);
    private readonly KugouSearcher _searcher = new();

    public KugouLyricsProvider()
    {
        LyricifyHttpTimeoutConfig.TryCapTimeout(KrcHelper.Client);
        LyricifyHttpTimeoutConfig.EnsureConfigured(_searcher);
    }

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
            minimumMatch, cancellationToken, request.ArtistSeparators, searchBudget: CatalogBudget);
        if (match is not KugouSearchResult kugou || string.IsNullOrWhiteSpace(kugou.Hash))
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var candidate = await FindCandidateAsync(kugou, request.ArtistSeparators, cancellationToken);
        if (candidate is null)
        {
            return null;
        }

        return await BuildResultAsync(request, kugou.Hash, candidate,
            LyricsAdoptionPolicy.ToScore(kugou.MatchType), cancellationToken);
    }

    internal async Task<LyricsResult?> GetLyricsForShareAsync(
        LyricsRequest request, string? link, CancellationToken cancellationToken,
        System.Net.Http.HttpClient? shareClient = null)
    {
        if (!KugouShareLyrics.IsKugouSource(request.SourceAppId) ||
            request.DurationSeconds is not double duration || !double.IsFinite(duration) || duration <= 0)
            return null;

        cancellationToken.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            var hash = await KugouShareLyrics.ResolveHashAsync(link, deadline.Token, shareClient).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(hash))
                return null;

            var response = await SearchByHashAsync(LyricsHttpClients.Catalog, hash, deadline.Token).ConfigureAwait(false);
            var candidate = SelectSharedCandidate(request, response?.Candidates ?? []);
            return candidate is null ? null :
                await BuildResultAsync(request, hash, candidate, 100, deadline.Token, fromShare: true).ConfigureAwait(false);
        }
        catch (Newtonsoft.Json.JsonException)
        {
            return null;
        }
    }

    internal static SearchLyricsResponse.Candidate? SelectSharedCandidate(
        LyricsRequest request, IEnumerable<SearchLyricsResponse.Candidate> candidates)
    {
        if (request.DurationSeconds is not double duration)
            return null;
        return candidates
            .Where(c => !string.IsNullOrWhiteSpace(c.Id) && !string.IsNullOrWhiteSpace(c.AccessKey) &&
                        KugouShareLyrics.MatchesRecording(request, c.Song, c.Singer, c.Duration))
            .OrderBy(c => Math.Abs(duration * 1000 - c.Duration))
            .ThenByDescending(c => c.Score)
            .FirstOrDefault();
    }

    private async Task<LyricsResult?> BuildResultAsync(
        LyricsRequest request, string hash, SearchLyricsResponse.Candidate candidate, int score,
        CancellationToken cancellationToken, bool fromShare = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string? krc;
        try
        {
            krc = await LyricifyHttpTimeoutConfig
                .AwaitObservingFaultAsync(
                    KrcHelper.GetLyricsAsync(candidate.Id, candidate.AccessKey),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (!fromShare || ex is not (System.Net.Http.HttpRequestException or System.IO.IOException))
        {
            LyricsLookupDiagnostics.Observe(ex);
            return null;
        }

        if (string.IsNullOrWhiteSpace(krc))
        {
            return null;
        }

        var document = LyricsTextParser.Parse(
            RestoreFirstCue(krc),
            request: request,
            durationSeconds: request.DurationSeconds,
            filterInfoLines: request.FilterInfoLines);
        return document.Lines.Count > 0
            ? new LyricsResult(SourceName, document, score)
            {
                TimingKey = $"{SourceName}:{hash}:{candidate.Id}"
            }
            : null;
    }

    // BUG-648. Search and download use the same HTTPS host but the SDK's Api and
    // Krc.Helper have separate pools. Use the KRC pool for both without replacing
    // any process-wide client. The full PC query preserves all timing candidates.
    internal static async Task<SearchLyricsResponse?> SearchByHashAsync(
        HttpClient client, string hash, CancellationToken cancellationToken)
    {
        var url = "https://lyrics.kugou.com/search?ver=1&man=yes&client=pc&hash=" + Uri.EscapeDataString(hash);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(LyricifyHttpTimeoutConfig.DefaultHttpTimeout);
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(512 * 1024, deadline.Token).ConfigureAwait(false);
        var json = await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false);
        return Newtonsoft.Json.JsonConvert.DeserializeObject<SearchLyricsResponse>(json);
    }

    private static async Task<SearchLyricsResponse.Candidate?> FindCandidateAsync(
        KugouSearchResult recording, IReadOnlyList<string>? artistSeparators,
        CancellationToken cancellationToken)
    {
        SearchLyricsResponse? response;
        try
        {
            response = await SearchByHashAsync(LyricsHttpClients.Catalog, recording.Hash, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LyricsLookupDiagnostics.Observe(ex);
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return SelectCandidate(recording, response?.Candidates ?? [], artistSeparators);
    }

    internal static SearchLyricsResponse.Candidate? SelectCandidate(
        KugouSearchResult recording, IEnumerable<SearchLyricsResponse.Candidate> candidates, IReadOnlyList<string>? artistSeparators = null)
    {
        // Both the catalog result and the lyric candidates report milliseconds. A hash can
        // have several user-contributed timings, each with its own song and singer fields.
        // BUG-648. KRC titles on the same hash often omit the space after a comma.
        // Keep the punctuation and all edition labels, including Live and Instrumental.
        static string KrcTitle(string? title) => (title ?? "").Replace('，', ',').Replace(", ", ",");
        var track = new TrackMetadata { Title = KrcTitle(recording.Title), Artist = string.Join("、", recording.Artists),
            Album = recording.Album, DurationMs = recording.DurationMs };
        return candidates
            .Where(c => !string.IsNullOrWhiteSpace(c.Id) && !string.IsNullOrWhiteSpace(c.AccessKey) &&
                        !string.IsNullOrWhiteSpace(c.Singer))
            // The lookup used this recording's exact file hash. Its album supplies the release context,
            // and for variety/live albums without "Live" in the album name (e.g. "明日之子 第十三期"),
            // allow an omitted generic "(Live)" suffix only when artists and timing (<= 1.5s) strictly agree.
            .Where(c =>
            {
                var candidate = new KugouSearchResult(KrcTitle(c.Song), [c.Singer], recording.Album, null, c.Duration, recording.Hash);
                return LyricsMatchPolicy.Evaluate(track, candidate, artistSeparators) >= CompareHelper.MatchType.High ||
                       LyricsMatchPolicy.MatchesSameHashOmittedGenericLiveSuffix(track, candidate, artistSeparators);
            })
            .OrderBy(c => recording.DurationMs is > 0 ? Math.Abs((long)c.Duration - recording.DurationMs.Value) : 0)
            .ThenByDescending(c => c.Score)
            .FirstOrDefault();
    }

    // Some SDK versions remove the first character even for BOM-less KRC.
    // Recover only the missing delimiter of a complete timing and syllable header.
    internal static string RestoreFirstCue(string text) =>
        text.Length > 0 && char.IsAsciiDigit(text[0]) &&
        System.Text.RegularExpressions.Regex.IsMatch(text,
            @"\A[0-9]{1,10},[0-9]{1,10}\]<-?[0-9]{1,10},[0-9]{1,10},[0-9]{1,10}>")
            ? "[" + text
            : text;
}
