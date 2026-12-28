using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using Lyricify.Lyrics.Models;
using Lyricify.Lyrics.Providers.Web.QQMusic;
using Lyricify.Lyrics.Searchers;
using Lyricify.Lyrics.Searchers.Helpers;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>
/// QQ 音乐歌词源：按曲名与歌手搜索曲目，再取解密后的 QRC 逐字歌词与独立译文。
/// The QQ Music source: searches a track by title and artist, then retrieves the decrypted QRC syllable lyrics plus the
/// separate translation.
///
/// 两条取词路径按可用性依次尝试：新接口按数字歌曲 id 返回解密后的正文，旧接口按 songmid 返回 base64 正文；
/// 两条都拿不到正文时按未命中处理。
/// Two retrieval paths are tried in order: the new endpoint returns decrypted text for the numeric song id, and the legacy
/// endpoint returns base64 text for the songmid; when neither yields text the source counts as a miss.
/// </summary>
public sealed class QQMusicLyricsProvider : ILyricsProvider
{
    private readonly Api _api = new();
    private static readonly System.Text.UTF8Encoding StrictUtf8 = new(false, true);

    internal static string? DecodeLegacyField(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return value;
        try { return StrictUtf8.GetString(Convert.FromBase64String(value)); }
        catch (Exception e) when (e is FormatException or System.Text.DecoderFallbackException) { return value; }
    }
    private readonly Func<LyricsRequest, CancellationToken, Task<(QQMusicSearchResult? Candidate, bool Ambiguous)>> _desktopLookup;
    private readonly Func<LyricsRequest, CancellationToken, Task<QQMusicSearchResult?>> _catalogLookup;
    private readonly Func<TrackMetadata, CompareHelper.MatchType, CancellationToken, IReadOnlyList<string>?, Task<QQMusicSearchResult?>> _fallbackSearch;
    private readonly Func<QQMusicSearchResult, CancellationToken, Task<(string? Main, string? Translation)>> _lyricFetcher;
    private readonly Func<string, CancellationToken, Task<(string? Main, string? Translation)>> _legacyFetcher;

    public QQMusicLyricsProvider()
    {
        LyricifyHttpTimeoutConfig.EnsureConfigured(_api);
        _desktopLookup = static (request, token) => QQMusicDesktopCatalog.FindAsync(request, token);
        _catalogLookup = (request, token) => QQMusicCatalogLookup.FindAsync(_api, request, token);
        _fallbackSearch = static async (track, minimumMatch, token, separators) =>
            await LyricsSearch.MatchWithFallbackAsync(track, Searchers.QQMusic, minimumMatch, token, separators)
                .ConfigureAwait(false) as QQMusicSearchResult;
        _lyricFetcher = FetchLyricAsync;
        _legacyFetcher = FetchLegacyLyricAsync;
    }

    internal QQMusicLyricsProvider(
        Func<LyricsRequest, CancellationToken, Task<(QQMusicSearchResult? Candidate, bool Ambiguous)>> desktopLookup,
        Func<LyricsRequest, CancellationToken, Task<QQMusicSearchResult?>> catalogLookup,
        Func<TrackMetadata, CompareHelper.MatchType, CancellationToken, IReadOnlyList<string>?, Task<QQMusicSearchResult?>> fallbackSearch,
        Func<QQMusicSearchResult, CancellationToken, Task<(string? Main, string? Translation)>> lyricFetcher,
        Func<string, CancellationToken, Task<(string? Main, string? Translation)>> legacyFetcher)
    {
        _desktopLookup = desktopLookup;
        _catalogLookup = catalogLookup;
        _fallbackSearch = fallbackSearch;
        _lyricFetcher = lyricFetcher;
        _legacyFetcher = legacyFetcher;
    }

    public string SourceName => LyricsSourceCatalog.QQMusic;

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
        var nativeSession = LyricsSourcePolicy.ResolvePreferredSourceName(request.SourceAppId) == SourceName;
        var desktop = nativeSession && !string.IsNullOrWhiteSpace(request.Album)
            ? await _desktopLookup(request, cancellationToken).ConfigureAwait(false)
            : default;

        // Standard SDK results lack track numbers. They cannot resolve an ambiguous numbered
        // recording, but can still disambiguate unnumbered releases using the normal scoring.
        if (request.QQTrackNumber > 0 && desktop.Ambiguous)
            return null;
        var qq = desktop.Candidate ?? await _catalogLookup(request, cancellationToken).ConfigureAwait(false);
        if (desktop.Candidate is null && (qq is null || qq.MatchType < CompareHelper.MatchType.VeryHigh))
        {
            var searched = await _fallbackSearch(
                track, minimumMatch, cancellationToken, request.ArtistSeparators).ConfigureAwait(false);
            if (searched is not null && (!nativeSession || QQMusicCatalogLookup.MatchesRecording(request, searched)) &&
                (qq is null || searched.MatchType >= qq.MatchType))
                qq = searched;
        }
        if (qq is null)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var document = await FetchDocumentAsync(qq, request, desktop.Candidate is not null, cancellationToken)
            .ConfigureAwait(false);
        return document.Lines.Count > 0
            ? new LyricsResult(SourceName, document, LyricsAdoptionPolicy.ToScore(qq.MatchType))
            {
                TimingKey = string.IsNullOrWhiteSpace(qq.Mid) ? $"{SourceName}:id:{qq.Id}" : $"{SourceName}:mid:{qq.Mid}"
            }
            : null;
    }

    private async Task<LyricDocument> FetchDocumentAsync(
        QQMusicSearchResult match, LyricsRequest request, bool eagerLegacy, CancellationToken cancellationToken)
    {
        LyricDocument Parse((string? Main, string? Translation) text)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return LyricsTextParser.Parse(text.Main, text.Translation, request: request,
                durationSeconds: request.DurationSeconds, filterInfoLines: request.FilterInfoLines);
        }

        // A nonempty response can contain only credits, a placeholder or invalid
        // timestamps. Keep this recording's LRC until the QRC is actually usable.
        using var legacy = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var canUseLegacy = !string.IsNullOrWhiteSpace(match.Mid);
        var pending = eagerLegacy && canUseLegacy ? _legacyFetcher(match.Mid!, legacy.Token) : null;
        LyricifyHttpTimeoutConfig.ObserveFault(pending);
        try
        {
            if (!string.IsNullOrWhiteSpace(match.Id))
            {
                var precise = Parse(await _lyricFetcher(match, cancellationToken).ConfigureAwait(false));
                if (precise.Lines.Count > 0) return precise;
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (!canUseLegacy) return LyricDocument.Empty;
            return Parse(await (pending ?? _legacyFetcher(match.Mid!, legacy.Token)).ConfigureAwait(false));
        }
        finally { legacy.Cancel(); }
    }

    private async Task<(string? Main, string? Translation)> FetchLyricAsync(
        QQMusicSearchResult match, CancellationToken cancellationToken)
    {
        try
        {
            // Leave time in the source budget for line-synced lyrics.
            var response = await LyricifyHttpTimeoutConfig
                .AwaitObservingFaultAsync(_api.GetLyricsAsync(match.Id), TimeSpan.FromMilliseconds(1500), cancellationToken)
                .ConfigureAwait(false);
            return (response?.Lyrics, response?.Trans);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LyricsLookupDiagnostics.Observe(ex);
            return default;
        }
    }

    private async Task<(string? Main, string? Translation)> FetchLegacyLyricAsync(
        string? mid, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(mid))
        {
            return (null, null);
        }

        try
        {
            var raw = await LyricifyHttpTimeoutConfig
                .AwaitObservingFaultAsync(_api.GetLyric(mid), cancellationToken)
                .ConfigureAwait(false);
            if (raw is not null)
            {
                // The main and translated fields may use different encodings.
                if (!string.IsNullOrWhiteSpace(raw.Lyric))
                    return (DecodeLegacyField(raw.Lyric), DecodeLegacyField(raw.Trans));
            }

            return (null, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LyricsLookupDiagnostics.Observe(ex);
            return (null, null);
        }
    }
}
