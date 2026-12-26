using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Abstractions;
using System.Windows.Threading;

namespace AFMediaBar.Classes.Services;

public sealed partial class MediaSessionService
{
    private readonly SemaphoreSlim _nativeModeAccess = new(1, 1);
    private int _modeRefreshPending;
    private string? _nativeModeSource;
    private MediaRepeatMode _nativeMode;
    private SpotifyTrackState? _spotifyTrack;
    private SpotifyTrackState? _spotifySeekClock;
    private DateTimeOffset _spotifyReadAt;
    private const int MaxConsecutiveFallbackNullReads = 3;
    private readonly DispatcherTimer _kugouTimelineTimer;
    private CancellationTokenSource? _kugouContext;
    private KugouClientState? _kugouState;
    private DateTimeOffset _kugouReadAt;
    private int _kugouNullReads;
    private int _kugouMisses, _foobarMisses;

    internal static TimeSpan TimelineProbeDelay(int misses, bool playing, bool idle)
    {
        if (misses < 3) return TimeSpan.FromMilliseconds(450);
        int floor = idle || !playing ? 4 : 1;
        return TimeSpan.FromSeconds(Math.Min(15, floor << Math.Min(4, misses - 3)));
    }

    private static void RecordProbe(ref int misses, bool success, string name)
    {
        misses = success ? 0 : Math.Min(8, misses + 1);
        if (misses == 3) AppLogService.Current?.Info("Timeline", name + " timeline unavailable, backing off");
    }
    private readonly SemaphoreSlim _foobarTimelineAccess = new(1, 1);
    private readonly DispatcherTimer _foobarTimelineTimer;
    private CancellationTokenSource? _foobarTimelineContext;
    private FoobarTimelineState? _foobarTimelineState;
    private DateTimeOffset _foobarTimelineReadAt;
    private int _foobarNullReads;
    private string? _foobarTimelineTrackKey;
    private void OnKugouTimelineTick(object? sender, EventArgs args) => _ = RefreshPlaybackModeAsync();
    private void OnFoobarTimelineTick(object? sender, EventArgs args) => _ = RefreshFoobarTimelineAsync(force: false);
    internal bool HasUniqueSpotifySession => SpotifyTransport.IsDesktopSource(SelectedSourceId) &&
        _catalog.HasUniqueNativeSession(SpotifyTransport.IsDesktopSource);

    internal bool ObservesPlaybackMode(string source) => MediaRepeatAvailability.UsesNativeMode(source) ||
        SpotifyTransport.IsDesktopSource(source) && SpotifyTransport.Current.Connection?.DeviceId is not null;

    private bool IsDisplayedRecording(MediaSnapshot expected) => !_isDisposed && CurrentSnapshot is { } actual &&
        expected.SourceId == actual.SourceId && expected.Title == actual.Title && expected.Artist == actual.Artist &&
        expected.ITunesRecordingId == actual.ITunesRecordingId &&
        expected.NetEaseRecordingId == actual.NetEaseRecordingId &&
        (expected.Duration <= 0 || actual.Duration <= 0 || Math.Abs(actual.Duration - expected.Duration) < 2);

    private void OnSpotifyConnectionChanged() => _dispatcher.BeginInvoke(() =>
    {
        PublishDisplayResult result;
        lock (_publishGate)
        {
            if (_isDisposed || CurrentSnapshot is not { } snapshot || !SpotifyTransport.IsDesktopSource(snapshot.SourceId)) return;
            _spotifyTrack = null;
            _spotifySeekClock = null;
            _spotifyReadAt = default;
            result = PreparePublishDisplayLocked(_lastResolvedSnapshot);
        }

        FinalizePublishDisplay(result);
        _ = RefreshPlaybackModeAsync();
    });

    private bool TryAcquireKugouToken(out CancellationTokenSource context, out CancellationToken token)
    {
        lock (_publishGate)
        {
            return TryAcquireTokenLocked(_kugouContext, out context, out token);
        }
    }

    private bool TryAcquireTokenLocked(
        CancellationTokenSource? source,
        out CancellationTokenSource context,
        out CancellationToken token)
    {
        if (_isDisposed || source is null)
        {
            context = null!;
            token = default;
            return false;
        }

        try
        {
            token = source.Token;
            if (token.IsCancellationRequested)
            {
                context = null!;
                token = default;
                return false;
            }

            context = source;
            return true;
        }
        catch (ObjectDisposedException)
        {
            context = null!;
            token = default;
            return false;
        }
    }

    // The panel polls only while its mode button is visible. Never let a poll queue behind
    // a click or an earlier read. A click always reads the resulting state from the client.
    internal async Task RefreshPlaybackModeAsync()
    {
        if (_isDisposed || _pruneLevel >= MemoryPruneLevel.DisplayOff || CurrentSnapshot is not { } snapshot ||
            !ObservesPlaybackMode(snapshot.SourceId) || Interlocked.Exchange(ref _modeRefreshPending, 1) != 0) return;
        await _nativeModeAccess.WaitAsync();
        Interlocked.Exchange(ref _modeRefreshPending, 0);
        try
        {
            if (_isDisposed || _pruneLevel >= MemoryPruneLevel.DisplayOff || CurrentSnapshot is not { } latest ||
                !ObservesPlaybackMode(latest.SourceId)) return;
            snapshot = latest;
            if (SpotifyTransport.IsDesktopSource(snapshot.SourceId))
            {
                if (DateTimeOffset.UtcNow < _spotifyReadAt || DateTimeOffset.UtcNow - _spotifyReadAt >= TimeSpan.FromSeconds(4))
                    await RefreshSpotifyTrackAsync(snapshot);
            }
            else if (KugouClientControls.IsSource(snapshot.SourceId))
            {
                var minInterval = _kugouState is null ? TimelineProbeDelay(_kugouMisses, snapshot.IsPlaying, _pruneLevel >= MemoryPruneLevel.Idle) : TimeSpan.FromSeconds(1);
                if (DateTimeOffset.UtcNow < _kugouReadAt || DateTimeOffset.UtcNow - _kugouReadAt >= minInterval)
                    await ReadKugouStateAsync(snapshot);
            }
            else await ReadNativeModeAsync(snapshot.SourceId);
        }
        finally { _nativeModeAccess.Release(); }
    }

    public Task CycleRepeatModeAsync() => CycleRepeatModeAsync(SelectedSourceId);

    internal async Task CycleRepeatModeAsync(string displayedSource)
    {
        var sourceVersion = _transportSourceVersion;
        bool StillSelected() => !_isDisposed && sourceVersion == _transportSourceVersion &&
            CurrentSnapshot is { IsConnected: true, CanChangeRepeat: true } latest && latest.SourceId == displayedSource;
        if (CurrentSnapshot is not { } current || !StillSelected()) return;

        // Native-mode sources (NetEase standalone "cloudmusic" or SMTC "cloudmusic.exe", QQ, Kugou) route to their dedicated
        // native playback-mode controller instead of falling into the default IMediaSourceProvider.TryCycleRepeatModeAsync() no-op.
        var repeatProvider = MediaRepeatAvailability.ShouldUseProviderRepeatControl(displayedSource)
            ? GetActiveDisplayedStandaloneProvider(current)
                ?? FindMatchingControlProvider(current, sample => sample.CanChangeRepeat)
            : null;
        if (repeatProvider is not null)
        {
            await _nativeModeAccess.WaitAsync();
            try
            {
                if (!StillSelected()) return;
                var providerChanged = repeatProvider is ITunesMediaProvider itunes
                    ? await itunes.TryCycleRepeatModeAsync(() => !_isDisposed && sourceVersion == _transportSourceVersion)
                    : await repeatProvider.TryCycleRepeatModeAsync(SourceCommandToken());
                AppLogService.Current?.Info("Transport",
                    $"playback mode source={displayedSource} provider={repeatProvider.ProviderKey} changed={providerChanged}");
            }
            finally { _nativeModeAccess.Release(); }
            return;
        }

        if (!ObservesPlaybackMode(displayedSource))
        {
            await _nativeModeAccess.WaitAsync();
            try
            {
                if (StillSelected()) await CycleSystemRepeatModeAsync();
            }
            finally { _nativeModeAccess.Release(); }
            return;
        }

        var displayed = CurrentSnapshot;
        await _nativeModeAccess.WaitAsync();
        try
        {
            if (!StillSelected()) return;
            if (KugouClientControls.IsSource(displayedSource))
            {
                if (displayed is null || !IsDisplayedRecording(displayed) ||
                    (!_catalog.HasUniqueNativeSession(KugouClientControls.IsSource) && string.IsNullOrWhiteSpace(displayed.Title)) ||
                    !TryAcquireKugouToken(out _, out var token)) return;
                try
                {
                    await KugouClientControls.CycleModeAsync(displayed, token);
                    if (!token.IsCancellationRequested) await ReadKugouStateAsync(displayed);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (ObjectDisposedException) { }
                return;
            }
            if (SpotifyTransport.IsDesktopSource(displayedSource))
            {
                if (displayed is null || !IsDisplayedRecording(displayed)) return;
                var expected = _spotifyTrack ?? await RefreshSpotifyTrackAsync(displayed);
                if (expected is null || !StillSelected()) return;
                var actual = await SpotifyTransport.Current.CycleModeAsync(displayed, expected, () => StillSelected() && IsDisplayedRecording(displayed));
                if (StillSelected()) PublishSpotifyTrack(displayed, actual);
                return;
            }
            var changed = MediaRepeatAvailability.IsQQMusic(displayedSource)
                ? await QQMusicPlaybackMode.CycleAsync()
                : await NetEasePlaybackMode.CycleAsync(StillSelected);
            if (!StillSelected()) return;
            var mode = await ReadNativeModeAsync(displayedSource);
            AppLogService.Current?.Info("Transport", $"playback mode source={displayedSource} changed={changed} mode={mode}");
        }
        finally { _nativeModeAccess.Release(); }
    }

    private async Task ReadKugouStateAsync(MediaSnapshot snapshot)
    {
        if (!TryAcquireKugouToken(out var kugouContext, out var token)) return;
        try
        {
            var uniqueKugouSession = _catalog.HasUniqueNativeSession(KugouClientControls.IsSource);
            var canReadKugou = uniqueKugouSession || !string.IsNullOrWhiteSpace(snapshot.Title);
            double knownDuration = 0;
            lock (_publishGate)
            {
                if (snapshot.Duration > 0 && double.IsFinite(snapshot.Duration))
                    knownDuration = snapshot.Duration;
                else if (CurrentSnapshot is { Duration: > 0 } current &&
                         IsDisplayedRecording(snapshot) &&
                         double.IsFinite(current.Duration))
                    knownDuration = current.Duration;
                else if (_kugouState is { Duration: > 0 } existingKugou &&
                         double.IsFinite(existingKugou.Duration))
                    knownDuration = existingKugou.Duration;
            }

            var outcome = canReadKugou
                ? await KugouClientControls.TryReadAsync(snapshot, token, knownDuration, uniqueKugouSession)
                : new KugouReadOutcome(null, IsBusy: false);
            // 锁被收藏/跳转/切模式占用属于短暂忙态，不是窗口不可读：不得累加 _kugouNullReads，
            // 不得清空已有 _kugouState，也不写入 _kugouReadAt，以便下一次节拍立即重试。
            // Lock contention from Favorite/Seek/Mode is transient busy state, not unreadable: leave _kugouNullReads,
            // _kugouState, and _kugouReadAt untouched so the next tick retries promptly.
            if (outcome.IsBusy)
                return;

            PublishDisplayResult result;
            lock (_publishGate)
            {
                if (_isDisposed || token.IsCancellationRequested ||
                    !ReferenceEquals(_kugouContext, kugouContext) || !IsDisplayedRecording(snapshot))
                    return;
                if (outcome.State?.CaptionLyricsArtist is not null &&
                    (!_catalog.HasUniqueNativeSession(KugouClientControls.IsSource) ||
                     _lastResolvedSnapshot.KugouSession != snapshot.KugouSession || _lastResolvedSnapshot.IsPlaybackChanging))
                    outcome = new KugouReadOutcome(null, IsBusy: false);
                RecordProbe(ref _kugouMisses, outcome.State is not null, "Kugou");
                _kugouReadAt = DateTimeOffset.UtcNow;
                // Preserve the last verified Kugou clock across up to 2 transient null reads (e.g. tray hide or UI rebuild);
                // clear stale state after 3 consecutive null reads so a hidden/unreadable client does not linger indefinitely.
                if (outcome.State is { } state)
                {
                    _kugouNullReads = 0;
                    _kugouState = KugouClientControls.ReconcileClock(
                        _kugouState, state, snapshot.IsPlaying, snapshot.PlaybackRate);
                    _nativeMode = _kugouState.RepeatMode;
                }
                else if (_kugouState is not null)
                {
                    if (_kugouState.CaptionLyricsArtist is null && ++_kugouNullReads < MaxConsecutiveFallbackNullReads)
                        return;
                    _kugouNullReads = 0;
                    _kugouState = null;
                    _nativeMode = MediaRepeatMode.Unavailable;
                }
                result = PreparePublishDisplayLocked(_lastResolvedSnapshot);
            }

            FinalizePublishDisplay(result);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (ObjectDisposedException) { }
    }

    private async Task RefreshFoobarTimelineAsync(bool force)
    {
        if (_isDisposed || (!force && _pruneLevel >= MemoryPruneLevel.DisplayOff) || !_foobarTimelineAccess.Wait(0))
        {
            return;
        }

        try
        {
            MediaSnapshot baseline;
            FoobarTimelineState? previous;
            CancellationTokenSource foobarContext;
            CancellationToken token;
            lock (_publishGate)
            {
                baseline = _lastResolvedSnapshot;
                previous = _foobarTimelineState;
                var minInterval = previous is null
                    ? TimelineProbeDelay(_foobarMisses, baseline.IsPlaying, _pruneLevel >= MemoryPruneLevel.Idle)
                    : TimeSpan.FromMilliseconds(900);
                if (_isDisposed ||
                    !baseline.IsConnected ||
                    !FoobarClientTimeline.IsSource(baseline.SourceId) ||
                    baseline.Duration > 0 ||
                    (!force && DateTimeOffset.UtcNow >= _foobarTimelineReadAt && DateTimeOffset.UtcNow - _foobarTimelineReadAt < minInterval) ||
                    !TryAcquireTokenLocked(_foobarTimelineContext, out foobarContext, out token))
                {
                    return;
                }
            }

            var state = await FoobarClientTimeline.ReadAsync(baseline, previous, token);
            PublishDisplayResult result;
            lock (_publishGate)
            {
                if (_isDisposed ||
                    token.IsCancellationRequested ||
                    !ReferenceEquals(_foobarTimelineContext, foobarContext) ||
                    !ReferenceEquals(_foobarTimelineState, previous) ||
                    !IsDisplayedRecording(baseline))
                {
                    return;
                }

                RecordProbe(ref _foobarMisses, state is not null, "foobar");
                _foobarTimelineReadAt = DateTimeOffset.UtcNow;
                if (state is not null)
                {
                    _foobarNullReads = 0;
                    // Same track in the tray. The display already advances and clamps this anchor.
                    if (ReferenceEquals(state, previous)) return;
                    _foobarTimelineState = state;
                }
                else if (_foobarTimelineState is not null)
                {
                    if (++_foobarNullReads < MaxConsecutiveFallbackNullReads)
                        return;
                    _foobarNullReads = 0;
                    _foobarTimelineState = null;
                }
                result = PreparePublishDisplayLocked(_lastResolvedSnapshot);
            }

            FinalizePublishDisplay(result);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            _foobarTimelineAccess.Release();
        }
    }

    private async Task<SpotifyTrackState?> RefreshSpotifyTrackAsync(MediaSnapshot snapshot)
    {
        var actual = _catalog.HasUniqueNativeSession(SpotifyTransport.IsDesktopSource)
            ? await SpotifyTransport.Current.ReadTrackAsync(snapshot) : null;
        PublishSpotifyTrack(snapshot, actual);
        return actual;
    }

    private async Task RefreshSpotifySeekAfterGraceAsync(SpotifyTrackState confirmed)
    {
        await Task.Delay(PanelSeekConfirmation.ConfirmationTimeout);
        PublishDisplayResult result;
        lock (_publishGate)
        {
            if (_isDisposed || !ReferenceEquals(_spotifySeekClock, confirmed)) return;
            result = PreparePublishDisplayLocked(_lastResolvedSnapshot);
        }

        FinalizePublishDisplay(result);
    }

    internal static bool KeepSpotifySeekClock(MediaSnapshot system, SpotifyTrackState confirmed, DateTimeOffset now)
    {
        if (now < confirmed.ObservedAt || confirmed.PositionSeconds is not { } target ||
            now - confirmed.ObservedAt >= PanelSeekConfirmation.ConfirmationTimeout) return false;
        if (system.TimelineUpdatedAt < confirmed.ObservedAt) return true;
        var elapsed = (system.TimelineUpdatedAt - confirmed.ObservedAt).TotalSeconds;
        if (confirmed.IsPlaying) target = Math.Min(confirmed.DurationSeconds, target + elapsed);
        return Math.Abs(system.Position - target) > PanelSeekConfirmation.ConfirmationToleranceSeconds;
    }

    private void PublishSpotifyTrack(MediaSnapshot expected, SpotifyTrackState? actual)
    {
        PublishDisplayResult result;
        lock (_publishGate)
        {
            if (_isDisposed || _pruneLevel >= MemoryPruneLevel.DisplayOff || !IsDisplayedRecording(expected) ||
                actual is not null && actual.ConnectionGeneration != SpotifyTransport.Current.ConnectionGeneration) return;
            _spotifyTrack = actual;
            _spotifyReadAt = DateTimeOffset.UtcNow;
            result = PreparePublishDisplayLocked(_lastResolvedSnapshot);
        }

        FinalizePublishDisplay(result);
    }

    private async Task<MediaRepeatMode> ReadNativeModeAsync(string source)
    {
        var mode = MediaRepeatAvailability.IsQQMusic(source)
            ? await QQMusicPlaybackMode.ReadAsync()
            : await NetEasePlaybackMode.ReadAsync();
        PublishDisplayResult result = default;
        lock (_publishGate)
        {
            if (!_isDisposed && CurrentSnapshot?.SourceId == source && _nativeMode != mode)
            {
                _nativeMode = mode;
                result = PreparePublishDisplayLocked(_lastResolvedSnapshot);
            }
        }

        FinalizePublishDisplay(result);
        return mode;
    }
}
