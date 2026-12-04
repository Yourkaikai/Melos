using System.Diagnostics;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>
/// 并行检索已启用的歌词源，优先采用当前录音的原生歌词。
/// Retrieves enabled lyric sources concurrently and prefers the active recording's native lyrics.
/// </summary>
public sealed class LyricsService
{
    public static readonly TimeSpan DefaultPerSourceBudget = TimeSpan.FromSeconds(3.5);
    public static readonly TimeSpan DefaultTotalBudget = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PreferredHeadStart = TimeSpan.FromMilliseconds(150);

    private readonly IReadOnlyList<ILyricsProvider> _providers;
    private readonly TimeSpan _perSourceBudget;
    private readonly TimeSpan _totalBudget;

    public LyricsService(params ILyricsProvider[] providers)
        : this(DefaultPerSourceBudget, DefaultTotalBudget, providers)
    {
    }

    public LyricsService(TimeSpan perSourceBudget, TimeSpan totalBudget, params ILyricsProvider[] providers)
    {
        _providers = providers;
        _perSourceBudget = perSourceBudget > TimeSpan.Zero ? perSourceBudget : DefaultPerSourceBudget;
        _totalBudget = totalBudget > TimeSpan.Zero ? totalBudget : DefaultTotalBudget;
    }

    public Task<LyricsResult?> GetLyricsAsync(LyricsRequest request, CancellationToken cancellationToken) =>
        GetLyricsAsync(request, cancellationToken, onPlayableLyrics: null);

    internal async Task<LyricsResult?> GetLyricsAsync(
        LyricsRequest request,
        CancellationToken cancellationToken,
        Action<LyricsResult>? onPlayableLyrics)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var settings = SettingsManager.Current;
        var hasNetEaseId = !string.IsNullOrWhiteSpace(request.NetEaseSongId);
        request = request with
        {
            MatchStrictness = settings.LyricsMatchStrictness,
            FilterInfoLines = settings.LyricsInfoLineFilterEnabled,
            ArtistSeparators = settings.LyricsArtistSeparators.Separators
        };
        // The memory reader can identify a recording by NetEase song ID even without an SMTC session.
        var sourceAppId = hasNetEaseId ? "cloudmusic" : request.SourceAppId;
        var available = hasNetEaseId ? _providers : _providers.Where(p => p.SourceName != LyricsSourceCatalog.NetEase).ToArray();
        var providers = LyricsSourcePolicy.ResolveActive(available, settings.LyricsSource, sourceAppId, out var preferred).ToArray();
        if (providers.Length == 0) return null;

        var startedAt = Stopwatch.GetTimestamp();
        var order = providers.Select(provider => provider.SourceName).ToArray();
        var nativeIndex = Array.IndexOf(order, preferred);
        var firstIsQQ = order[0] == LyricsSourceCatalog.QQMusic;
        var checkNativeWords = preferred is LyricsSourceCatalog.QQMusic or LyricsSourceCatalog.NetEase or LyricsSourceCatalog.NetEaseSearch;
        AppLogService.Current?.Info("Lyrics",
            $"取词开始 / retrieving: \"{request.Title}\" — \"{request.Artist}\" sources=[{string.Join(", ", order)}]");

        using var lookup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = new Dictionary<int, Task<LyricsResult?>>();
        var candidates = new List<(int Index, LyricsResult Result)>();
        LyricsResult? nativeLines = null;
        var previewPublished = false;
        try
        {
            // A fast native/first QQ hit saves the other requests. For a slow preferred endpoint,
            // overlap its remaining wait with fallback searches instead of paying two full budgets.
            var first = Query(0);
            if ((nativeIndex == 0 || firstIsQQ) && !first.IsCompleted && providers.Length > 1)
            {
                var headStart = TimeSpan.FromTicks(Math.Min(PreferredHeadStart.Ticks, _perSourceBudget.Ticks / 4));
                await Task.WhenAny(first, Task.Delay(headStart, lookup.Token));
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (first.IsCompletedSuccessfully && first.Result is { } fast && IsImmediate(0, fast))
                return Hit(fast);

            pending.Add(0, first);
            for (var i = 1; i < providers.Length; i++)
                pending.Add(i, Query(i));

            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var completed = await Task.WhenAny(pending.Values);
                var index = pending.First(pair => ReferenceEquals(pair.Value, completed)).Key;
                pending.Remove(index);
                var result = await completed;
                cancellationToken.ThrowIfCancellationRequested();
                if (result is not null)
                {
                    if (IsImmediate(index, result)) return Hit(result);
                    candidates.Add((index, result));
                    if (index == nativeIndex && checkNativeWords && result.Document.SyncType == LyricsSyncType.LineSynced &&
                        (!LyricsAdoptionPolicy.NativeRequiresPerfectSearchMatch(preferred) || result.MatchScore == 100))
                    {
                        nativeLines = result;
                        onPlayableLyrics?.Invoke(result);
                        previewPublished = true;
                    }
                }

                // A perfect match cannot be beaten once the native and all higher-priority
                // sources have reported. A native line-only result needs a verified word upgrade.
                var best = candidates.Where(candidate => candidate.Result.MatchScore == 100 &&
                        (nativeLines is null || LyricsAdoptionPolicy.CanUpgradeNativeLines(nativeLines, candidate.Result, request.DurationSeconds)))
                    .OrderBy(candidate => candidate.Index).FirstOrDefault();
                if (best.Result is not null && (!pending.ContainsKey(nativeIndex) ||
                    LyricsAdoptionPolicy.NativeRequiresPerfectSearchMatch(preferred)))
                {
                    if (!pending.Keys.Any(index => index < best.Index))
                        return Hit(best.Result);
                    // A higher-priority search can still tie this verified recording. Let the
                    // current track show it while that last choice is being resolved.
                    if (!previewPublished)
                    {
                        onPlayableLyrics?.Invoke(best.Result);
                        previewPublished = true;
                    }
                }
            }

            if (nativeLines is not null) return Hit(nativeLines);
            var winner = LyricsAdoptionPolicy.Adopt(
                candidates.Select(candidate => (order[candidate.Index], candidate.Result.MatchScore)).ToArray(),
                preferred, order);
            if (winner is not null)
                return Hit(candidates.First(candidate => order[candidate.Index] == winner).Result);

            AppLogService.Current?.Info("Lyrics",
                $"全部来源未命中 / no source hit ({Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds:0} ms): " +
                $"\"{request.Title}\" — \"{request.Artist}\" album=\"{request.Album}\" " +
                $"duration={(request.DurationSeconds is { } seconds ? $"{seconds:0.###}s" : "unknown")}");
            return null;
        }
        finally
        {
            lookup.Cancel();
        }

        bool IsImmediate(int index, LyricsResult result)
        {
            if (index == nativeIndex)
                return (!LyricsAdoptionPolicy.NativeRequiresPerfectSearchMatch(preferred) || result.MatchScore == 100) &&
                    (!checkNativeWords || result.Document.SyncType != LyricsSyncType.LineSynced);
            return index == 0 && (result.MatchScore == 100 ||
                (firstIsQQ && LyricsAdoptionPolicy.PassesQQMusicGate(result.MatchScore) &&
                    !candidates.Any(candidate => candidate.Result.MatchScore == 100)));
        }

        Task<LyricsResult?> Query(int index)
        {
            var remaining = _totalBudget - Stopwatch.GetElapsedTime(startedAt);
            return remaining > TimeSpan.Zero
                ? TryProviderAsync(providers[index], request, remaining < _perSourceBudget ? remaining : _perSourceBudget, lookup.Token)
                : Task.FromResult<LyricsResult?>(null);
        }

        LyricsResult Hit(LyricsResult result)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AppLogService.Current?.Info("Lyrics",
                $"取词命中 / hit: {result.Source} {result.Document.SourceFormat}/{result.Document.SyncType} " +
                $"lines={result.Document.Lines.Count} ({Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds:0} ms) score={result.MatchScore}");
            return result;
        }
    }

    private static async Task<LyricsResult?> TryProviderAsync(
        ILyricsProvider provider, LyricsRequest request, TimeSpan budget, CancellationToken cancellationToken)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attempt.CancelAfter(budget);
        Task<LyricsResult?>? task = null;
        try
        {
            task = provider.GetLyricsAsync(request, attempt.Token);
            return await task.WaitAsync(attempt.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // A library call may ignore the token. Observe a later fault on that abandoned task.
            if (task is not null)
                _ = task.ContinueWith(static abandoned => _ = abandoned.Exception, CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously | TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
        catch
        {
            return null;
        }
    }
}
