using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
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

    public QQMusicLyricsProvider()
    {
        LyricifyHttpTimeoutConfig.EnsureConfigured(_api);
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
            ? await QQMusicDesktopCatalog.FindAsync(request, cancellationToken)
            : default;
        if (desktop.Ambiguous)
            return null;

        var qq = desktop.Candidate ?? await QQMusicCatalogLookup.FindAsync(_api, request, cancellationToken);
        if (desktop.Candidate is null && (qq is null || qq.MatchType < CompareHelper.MatchType.VeryHigh))
        {
            var searched = await LyricsSearch.MatchWithFallbackAsync(
                track, Searchers.QQMusic, minimumMatch, cancellationToken, request.ArtistSeparators) as QQMusicSearchResult;
            if (searched is not null && (!nativeSession || QQMusicCatalogLookup.MatchesRecording(request, searched)) &&
                (qq is null || searched.MatchType >= qq.MatchType))
                qq = searched;
        }
        if (qq is null)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var (main, translation) = await FetchLyricAsync(qq, eagerLegacy: desktop.Candidate is not null, cancellationToken);
        if (string.IsNullOrWhiteSpace(main))
        {
            return null;
        }

        var document = LyricsTextParser.Parse(
            main,
            translation,
            request: request,
            durationSeconds: request.DurationSeconds,
            filterInfoLines: request.FilterInfoLines);
        return document.Lines.Count > 0
            ? new LyricsResult(SourceName, document, LyricsAdoptionPolicy.ToScore(qq.MatchType))
            {
                TimingKey = string.IsNullOrWhiteSpace(qq.Mid) ? $"{SourceName}:id:{qq.Id}" : $"{SourceName}:mid:{qq.Mid}"
            }
            : null;
    }

    private async Task<(string? Main, string? Translation)> FetchLyricAsync(
        QQMusicSearchResult match,
        bool eagerLegacy,
        CancellationToken cancellationToken)
    {
        // For a verified native recording, prime LRC while the more precise QRC request runs.
        using var legacyCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var legacyTask = eagerLegacy ? FetchLegacyLyricAsync(match.Mid, legacyCancellation.Token) : null;
        LyricifyHttpTimeoutConfig.ObserveFault(legacyTask);

        if (!string.IsNullOrWhiteSpace(match.Id))
        {
            try
            {
                // 新接口（QRC 逐字歌词）：部分曲目或服务端异常时内部 HttpClient 会挂起长达 100 秒。
                // 限制在 1.5 秒内，若超时立即进入旧接口回退，避免吃光上层提供器预算。
                // New endpoint (QRC syllable lyrics): on some tracks or server issues the internal HttpClient hangs for up to 100s.
                // Bound to 1.5s so a timeout falls back to the legacy endpoint immediately without exhausting the provider budget.
                var response = await LyricifyHttpTimeoutConfig
                    .AwaitObservingFaultAsync(_api.GetLyricsAsync(match.Id), TimeSpan.FromMilliseconds(1500), cancellationToken)
                    .ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(response?.Lyrics))
                {
                    legacyCancellation.Cancel();
                    return (response.Lyrics, response.Trans);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // 新接口失败时继续尝试旧接口。 / A failed new endpoint still leaves the legacy endpoint to try.
            }
        }

        return await (legacyTask ?? FetchLegacyLyricAsync(match.Mid, cancellationToken)).ConfigureAwait(false);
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
                // 旧接口通常返回 Base64 编码，但某些曲目（外语歌、老歌等）直接返回未编码的明文 LRC。
                // 优先尝试 Decode()，若格式不符（FormatException）则直接使用未解码的明文字符串。
                // Legacy endpoint usually returns Base64, but some tracks (foreign/older songs) return plain-text LRC directly.
                // Try Decode() first; on FormatException fall back to the unencoded text.
                try
                {
                    var legacy = raw.Decode();
                    if (!string.IsNullOrWhiteSpace(legacy?.Lyric))
                    {
                        return (legacy.Lyric, legacy.Trans);
                    }
                }
                catch (FormatException)
                {
                    // 不是 Base64，说明本就是明文 LRC
                }

                if (!string.IsNullOrWhiteSpace(raw.Lyric))
                {
                    return (raw.Lyric, raw.Trans);
                }
            }

            return (null, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return (null, null);
        }
    }
}
