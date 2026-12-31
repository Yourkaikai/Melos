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
    private static readonly TimeSpan QqDesktopHeadStart = TimeSpan.FromMilliseconds(650);

    internal MusicPlayer2LocalLyrics LocalLyrics { get; init; } = new();
    internal Func<LyricsRequest, CancellationToken, Task<LyricsResult?>> MyPlayerGoLyrics { get; init; } =
        MyPlayerGoAudio.FindLyricsAsync;
    private volatile LocalLyricsFolder _folder = new();
    private volatile LocalLyricsFolder _recordings = new(recordings: true);
    internal void RefreshLocalFolder()
    {
        _folder = new();
        _recordings = new(recordings: true);
    }
    private readonly IReadOnlyList<ILyricsProvider> _providers;
    private readonly TimeSpan _perSourceBudget;
    private readonly TimeSpan _totalBudget;

    internal KugouLyricsProvider? KugouProvider => _providers.OfType<KugouLyricsProvider>().FirstOrDefault();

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

    // Kugou has three serial network phases. Borrow spare time only inside the
    // existing total deadline. Explicit per-source budgets always take priority.
    private TimeSpan ProviderBudget(ILyricsProvider provider, TimeSpan remaining, bool automatic = false)
    {
        if (_perSourceBudget == DefaultPerSourceBudget &&
            (provider.SourceName == LyricsSourceCatalog.Kugou || automatic && provider is LrclibLyricsProvider))
            return automatic && remaining > TimeSpan.FromSeconds(8) ? TimeSpan.FromSeconds(8) : remaining;
        return remaining < _perSourceBudget ? remaining : _perSourceBudget;
    }

    private static LyricsRequest Prepare(LyricsRequest request, AppSettings settings) => request with
    {
        MatchStrictness = settings.LyricsMatchStrictness,
        FilterInfoLines = settings.LyricsInfoLineFilterEnabled,
        ArtistSeparators = settings.LyricsArtistSeparators.Separators
    };

    private ILyricsProvider[] Sources(LyricsRequest request, AppSettings settings, out string? preferred)
    {
        bool byId = !string.IsNullOrWhiteSpace(request.NetEaseSongId);
        var available = byId ? _providers : _providers.Where(p => p.SourceName != LyricsSourceCatalog.NetEase).ToArray();
        return LyricsSourcePolicy.ResolveActive(available, settings.LyricsSource,
            byId ? "cloudmusic" : request.SourceAppId, out preferred).ToArray();
    }

    // Only an explicit click opens the full comparison. Automatic playback keeps
    // its fast native path and the user's matching / source restrictions.
    internal async Task<LyricsChoices> FindAlternativesAsync(
        LyricsRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(request.Title)) return new([], LyricsEmptyReason.None);
        var settings = SettingsManager.Current;
        request = Prepare(request, settings);
        var providers = Sources(request, settings, out _).DistinctBy(p => p.SourceName).ToArray();
        var paths = settings.LyricsFolders;
        var folder = _folder.FindManyAsync(paths, request, cancellationToken, refresh: true);
        var recordings = settings.PreferEmbeddedLyrics && paths.Count > 0
            ? _recordings.FindManyAsync(paths, request, cancellationToken, refresh: true) : null;
        var attempts = Array.ConvertAll(providers, _ => new LyricsLookupDiagnostics());
        var results = await Task.WhenAll(providers.Select((p, i) =>
            TryProviderAsync(p, request, ProviderBudget(p, _totalBudget), cancellationToken, attempts[i]))).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var choices = (await folder.ConfigureAwait(false)).ToList();
        if (recordings is not null) choices.InsertRange(0, await recordings.ConfigureAwait(false));
        cancellationToken.ThrowIfCancellationRequested();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < results.Length; i++)
        {
            if (results[i] is not { } result || !LyricsAlternative.CanDisplay(result)) continue;
            // A native ID and search can resolve to the very same recording.
            if (!string.IsNullOrWhiteSpace(result.TimingKey) && !seen.Add(result.TimingKey)) continue;
            choices.Add(new(providers[i].SourceName, result));
        }
        var reason = choices.Count == 0
            ? LyricsLookupDiagnostics.Miss(true, settings.LyricsSource, providers, attempts)
            : LyricsEmptyReason.None;
        return new(choices, reason);
    }

    internal async Task<LyricsResult?> GetLyricsAsync(
        LyricsRequest request,
        CancellationToken cancellationToken,
        Action<LyricsResult>? onPlayableLyrics)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var settings = SettingsManager.Current;
        request = Prepare(request, settings);
        var providers = Sources(request, settings, out var preferred);
        var attempts = Array.ConvertAll(providers, _ => new LyricsLookupDiagnostics());
        var choice = SongLyricsChoice.Match(settings.SongLyricsChoices, request);
        int chosenIndex = choice is null ? -1 : Array.FindIndex(providers, p => p.SourceName == choice.Provider);
        var startedAt = Stopwatch.GetTimestamp();
        Task<LyricsResult?>? chosenLookup = null;
        if (chosenIndex >= 0)
        {
            // Revalidate the recording before honoring a saved choice. A replacement
            // search hit must earn its place in the usual ranking, with no second query.
            var preferredBudget = ProviderBudget(providers[chosenIndex], _totalBudget);
            if (providers.Length > 1 && preferredBudget > _perSourceBudget)
                preferredBudget = TimeSpan.FromTicks(Math.Max(_perSourceBudget.Ticks, (_totalBudget - _perSourceBudget).Ticks));
            chosenLookup = TryProviderAsync(providers[chosenIndex], request, preferredBudget, cancellationToken, attempts[chosenIndex]);
            var chosen = await chosenLookup;
            cancellationToken.ThrowIfCancellationRequested();
            if (chosen?.TimingKey == choice!.Entry && LyricsAlternative.CanDisplay(chosen)) return chosen;
        }
        // Explicit choices win. Local lyrics still work with every online catalog disabled.
        var local = await FindLocalAsync(request, settings, choice, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (local is not null) return local;

        if (providers.Length == 0)
        {
            LyricsLookupDiagnostics.Miss(false, settings.LyricsSource, providers, attempts);
            return null;
        }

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
                // QQ desktop normally needs both a catalog match and a QRC request. Give those
                // two calls a chance to finish before sending the track to four more catalogs.
                // An early miss releases all backups immediately, even with a short custom budget.
                var window = nativeIndex == 0 && firstIsQQ &&
                    string.Equals(request.SourceAppId, QQMusicPlaybackMonitor.SourceId, StringComparison.OrdinalIgnoreCase)
                    ? QqDesktopHeadStart : PreferredHeadStart;
                var headStart = TimeSpan.FromTicks(Math.Min(window.Ticks,
                    Math.Min(_perSourceBudget.Ticks, _totalBudget.Ticks) / 4));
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
                var next = Task.WhenAny(pending.Values);
                if (candidates.Count > 0 && !next.IsCompleted && pending.Keys.All(i =>
                    providers[i] is LrclibLyricsProvider || providers[i].SourceName == LyricsSourceCatalog.Kugou))
                {
                    // Never make a usable match wait past the normal window for the slow catalog.
                    var wait = _perSourceBudget - Stopwatch.GetElapsedTime(startedAt);
                    if (wait <= TimeSpan.Zero || (pending.Count == 1 &&
                        providers[pending.Keys.First()] is LrclibLyricsProvider &&
                        (nativeLines is not null || candidates.Any(c => c.Result.MatchScore > LrclibLyricsProvider.TimelineScoreCeiling))))
                        break;
                    try { await next.WaitAsync(wait, lookup.Token); }
                    catch (TimeoutException) { break; }
                }
                var completed = await next;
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

            if (nativeLines is not null)
            {
                var upgrade = candidates.Where(c => c.Result.MatchScore == 100 &&
                    LyricsAdoptionPolicy.CanUpgradeNativeLines(nativeLines, c.Result, request.DurationSeconds))
                    .OrderBy(c => c.Index).FirstOrDefault();
                return Hit(upgrade.Result ?? nativeLines);
            }
            var winner = LyricsAdoptionPolicy.Adopt(
                candidates.Select(candidate => (order[candidate.Index], candidate.Result.MatchScore)).ToArray(),
                preferred, order);
            if (winner is not null)
                return Hit(candidates.First(candidate => order[candidate.Index] == winner).Result);

            cancellationToken.ThrowIfCancellationRequested();
            LyricsLookupDiagnostics.Miss(false, settings.LyricsSource, providers, attempts);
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
            if (index == chosenIndex && chosenLookup is not null) return chosenLookup;
            var remaining = _totalBudget - Stopwatch.GetElapsedTime(startedAt);
            return remaining > TimeSpan.Zero
                ? TryProviderAsync(providers[index], request, ProviderBudget(providers[index], remaining, automatic: true), lookup.Token, attempts[index])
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

    private async Task<LyricsResult?> FindLocalAsync(LyricsRequest request, AppSettings settings,
        SongLyricsChoice? choice, CancellationToken token)
    {
        var paths = settings.LyricsFolders;
        bool preferEmbedded = paths.Count > 0 && settings.PreferEmbeddedLyrics;
        bool player = MusicPlayer2LocalLyrics.Supports(request.SourceAppId) || MyPlayerGoAudio.IsSource(request.SourceAppId);
        if (paths.Count == 0 && !player) return null;

        IReadOnlyList<LyricsAlternative>? sidecars = null, recordings = null;
        if (paths.Count > 0 && choice?.Provider == LocalLyricsFolder.Provider)
        {
            sidecars = await _folder.FindManyAsync(paths, request, token, refresh: false);
            if (sidecars.FirstOrDefault(x => x.Lyrics.TimingKey == choice.Entry) is { } saved) return saved.Lyrics;
        }
        if (preferEmbedded && choice?.Provider == LocalLyricsFolder.Embedded)
        {
            recordings = await _recordings.FindManyAsync(paths, request, token, refresh: false);
            if (recordings.FirstOrDefault(x => x.Lyrics.TimingKey == choice.Entry) is { } saved) return saved.Lyrics;
        }

        Task<LyricsResult?> CurrentFile() => MyPlayerGoAudio.IsSource(request.SourceAppId)
            ? MyPlayerGoLyrics(request, token) : LocalLyrics.FindAsync(request, token);
        LyricsResult? current = null;
        if (preferEmbedded)
        {
            if (player) current = await CurrentFile();
            if (current is { Source: "LocalEmbedded" or "LocalText" }) return current;
            recordings ??= await _recordings.FindManyAsync(paths, request, token, refresh: false);
            if (recordings.Count == 1 && recordings[0].ArtistConfirmed) return recordings[0].Lyrics;
        }
        if (paths.Count > 0)
        {
            sidecars ??= await _folder.FindManyAsync(paths, request, token, refresh: false);
            if (sidecars.Count == 1 || (sidecars.Count > 1 && sidecars[0].ArtistConfirmed && !sidecars[1].ArtistConfirmed))
                return sidecars[0].Lyrics;
        }
        return !preferEmbedded && player ? await CurrentFile() : current;
    }

    private static async Task<LyricsResult?> TryProviderAsync(
        ILyricsProvider provider, LyricsRequest request, TimeSpan budget, CancellationToken cancellationToken,
        LyricsLookupDiagnostics diagnostics)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attempt.CancelAfter(budget);
        Task<LyricsResult?>? task = null;
        try
        {
            task = diagnostics.Start(provider, request, attempt.Token);
            return await task.WaitAsync(attempt.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex)
        {
            // A library call may ignore the token. Observe a later fault on that abandoned task.
            if (task is not null)
                _ = task.ContinueWith(static abandoned => _ = abandoned.Exception, CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously | TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            cancellationToken.ThrowIfCancellationRequested();
            diagnostics.Record(ex);
            AppLogService.Current?.Warn("Lyrics", $"{provider.SourceName} timeout ({budget.TotalMilliseconds:0} ms)");
            return null;
        }
        catch (Exception ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            diagnostics.Record(ex);
            AppLogService.Current?.Warn("Lyrics", $"{provider.SourceName} failed ({ex.GetType().Name})");
            return null;
        }
        finally { await attempt.CancelAsync().ConfigureAwait(false); }
    }
}
