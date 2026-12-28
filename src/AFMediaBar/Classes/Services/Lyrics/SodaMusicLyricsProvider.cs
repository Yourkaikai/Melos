using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using Lyricify.Lyrics.Providers.Web.SodaMusic;
using Lyricify.Lyrics.Searchers;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>
/// 汽水音乐歌词源：按曲名与歌手搜索曲目，再从曲目详情里取歌词正文与中文译文。
/// The Soda Music source: searches a track by title and artist and reads the lyric body plus the Chinese translation from
/// the track detail.
/// </summary>
public sealed class SodaMusicLyricsProvider : ILyricsProvider
{
    private readonly Api _api = new();
    private readonly SodaMusicSearcher _searcher = new();
    private long _retrySearchAfter;

    public SodaMusicLyricsProvider()
    {
        LyricifyHttpTimeoutConfig.EnsureConfigured(_api);
        LyricifyHttpTimeoutConfig.EnsureConfigured(_searcher);
    }

    public string SourceName => LyricsSourceCatalog.SodaMusic;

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
        var match = await LyricsSearch.FindAsync(
            track,
            query => SearchCatalogAsync(query, cancellationToken),
            minimumMatch,
            cancellationToken,
            request.ArtistSeparators, cancelableSearch: SearchCatalogAsync);
        if (match is not SodaMusicSearchResult soda || string.IsNullOrWhiteSpace(soda.Id))
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        TrackDetailResult? detail;
        try
        {
            detail = await LyricifyHttpTimeoutConfig
                .AwaitObservingFaultAsync(_api.GetDetail(soda.Id), cancellationToken)
                .ConfigureAwait(false);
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

        if (!string.Equals(detail?.Track?.Id, soda.Id, StringComparison.Ordinal))
            return null;

        var main = detail?.Lyric?.Content;
        if (string.IsNullOrWhiteSpace(main))
        {
            return null;
        }

        var document = LyricsTextParser.Parse(
            main,
            ResolveTranslation(detail!.Lyric),
            request: request,
            durationSeconds: request.DurationSeconds,
            filterInfoLines: request.FilterInfoLines);
        return document.Lines.Count > 0
            ? new LyricsResult(SourceName, document, LyricsAdoptionPolicy.ToScore(soda.MatchType))
            {
                TimingKey = $"{SourceName}:{soda.Id}"
            }
            : null;
    }

    private async Task<List<ISearchResult>?> SearchCatalogAsync(string query, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested || Environment.TickCount64 < Volatile.Read(ref _retrySearchAfter))
            return null;

        var candidates = await LyricifyHttpTimeoutConfig
            .AwaitObservingFaultAsync(_searcher.SearchForResults(query), cancellationToken)
            .ConfigureAwait(false);
        if (cancellationToken.IsCancellationRequested)
            return null;

        // A valid empty search returns an empty list. An empty HTTP body or a broken
        // catalog response returns null; changing the song or its spelling cannot repair that.
        if (candidates is null)
        {
            Volatile.Write(ref _retrySearchAfter, Environment.TickCount64 + 60_000);
            if (!cancellationToken.IsCancellationRequested)
            {
                AppLogService.Current?.Info("Lyrics", "汽水音乐搜索接口未返回有效数据，60 秒后重试。");
            }
        }
        return candidates;
    }

    /// <summary>
    /// 取中文译文：优先逐语言翻译表里的中文，其次曲目详情自带的译文对象。
    /// Resolves the Chinese translation: the per-language translation table first, then the translation object carried by the
    /// track detail.
    /// </summary>
    private static string? ResolveTranslation(LyricInfo? lyric)
    {
        if (lyric?.LangTranslations is { Count: > 0 } translations &&
            translations.TryGetValue("zh", out var chinese) &&
            !string.IsNullOrWhiteSpace(chinese?.Content))
        {
            return chinese!.Content;
        }

        var fallback = lyric?.Translations?.ChineseTranslation;
        return string.IsNullOrWhiteSpace(fallback) ? null : fallback;
    }
}
