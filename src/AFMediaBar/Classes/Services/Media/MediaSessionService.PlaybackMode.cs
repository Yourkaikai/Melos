using AFMediaBar.Classes.Models;
using System.Windows.Threading;

namespace AFMediaBar.Classes.Services;

public sealed partial class MediaSessionService
{
    private readonly SemaphoreSlim _nativeModeAccess = new(1, 1);
    private string? _nativeModeSource;
    private MediaRepeatMode _nativeMode;
    private SpotifyTrackState? _spotifyTrack;
    private SpotifyTrackState? _spotifySeekClock;
    private DateTimeOffset _spotifyReadAt;
    private readonly DispatcherTimer _kugouTimelineTimer;
    private CancellationTokenSource? _kugouContext;
    private KugouClientState? _kugouState;
    private DateTimeOffset _kugouReadAt;
    private readonly SemaphoreSlim _foobarTimelineAccess = new(1, 1);
    private readonly DispatcherTimer _foobarTimelineTimer;
    private CancellationTokenSource? _foobarTimelineContext;
    private FoobarTimelineState? _foobarTimelineState;
    private DateTimeOffset _foobarTimelineReadAt;
    private string? _foobarTimelineTrackKey;
    private void OnKugouTimelineTick(object? sender, EventArgs args) => _ = RefreshPlaybackModeAsync();
    private void OnFoobarTimelineTick(object? sender, EventArgs args) => _ = RefreshFoobarTimelineAsync(force: false);
    internal bool HasUniqueSpotifySession => SpotifyTransport.IsDesktopSource(SelectedSourceId) &&
        _catalog.HasUniqueNativeSession(SpotifyTransport.IsDesktopSource);

    internal bool ObservesPlaybackMode(string source) => MediaRepeatAvailability.UsesNativeMode(source) ||
        SpotifyTransport.IsDesktopSource(source) && SpotifyTransport.Current.Connection?.DeviceId is not null;

    private bool IsDisplayedRecording(MediaSnapshot expected) => !_isDisposed && CurrentSnapshot is { } actual &&
        expected.SourceId == actual.SourceId && expected.Title == actual.Title && expected.Artist == actual.Artist &&
        (expected.Duration <= 0 || actual.Duration <= 0 || Math.Abs(actual.Duration - expected.Duration) < 2);

    private void OnSpotifyConnectionChanged() => _dispatcher.BeginInvoke(() =>
    {
        if (_isDisposed || CurrentSnapshot is not { } snapshot || !SpotifyTransport.IsDesktopSource(snapshot.SourceId)) return;
        _spotifyTrack = null;
        _spotifySeekClock = null;
        _spotifyReadAt = default;
        PublishDisplay(_lastResolvedSnapshot);
        _ = RefreshPlaybackModeAsync();
    });

    // The panel polls only while its mode button is visible. Never let a poll queue behind
    // a click or an earlier read. A click always reads the resulting state from the client.
    internal async Task RefreshPlaybackModeAsync()
    {
        if (_isDisposed || CurrentSnapshot is not { } snapshot || !ObservesPlaybackMode(snapshot.SourceId) || !_nativeModeAccess.Wait(0)) return;
        try
        {
            if (SpotifyTransport.IsDesktopSource(snapshot.SourceId))
            {
                if (DateTimeOffset.UtcNow - _spotifyReadAt >= TimeSpan.FromSeconds(4))
                    await RefreshSpotifyTrackAsync(snapshot);
            }
            else if (KugouClientControls.IsSource(snapshot.SourceId))
            {
                if (DateTimeOffset.UtcNow - _kugouReadAt >= TimeSpan.FromSeconds(1))
                    await ReadKugouStateAsync(snapshot);
            }
            else await ReadNativeModeAsync(snapshot.SourceId);
        }
        finally { _nativeModeAccess.Release(); }
    }

    public Task CycleRepeatModeAsync() => CycleRepeatModeAsync(SelectedSourceId);

    internal async Task CycleRepeatModeAsync(string displayedSource)
    {
        if (_isDisposed || CurrentSnapshot is not { IsConnected: true, CanChangeRepeat: true } current ||
            current.SourceId != displayedSource) return;

        var repeatProvider = GetActiveDisplayedStandaloneProvider(current)
            ?? FindMatchingControlProvider(current, sample => sample.CanChangeRepeat);
        if (repeatProvider is not null)
        {
            await _nativeModeAccess.WaitAsync();
            try
            {
                if (_isDisposed || CurrentSnapshot is not { IsConnected: true, CanChangeRepeat: true } latest ||
                    latest.SourceId != displayedSource) return;
                var providerChanged = await repeatProvider.TryCycleRepeatModeAsync();
                AppLogService.Current?.Info("Transport",
                    $"playback mode source={displayedSource} provider={repeatProvider.ProviderKey} changed={providerChanged}");
            }
            finally { _nativeModeAccess.Release(); }
            return;
        }

        if (!ObservesPlaybackMode(displayedSource))
        {
            await CycleSystemRepeatModeAsync();
            return;
        }

        var displayed = CurrentSnapshot;
        await _nativeModeAccess.WaitAsync();
        try
        {
            if (_isDisposed || CurrentSnapshot is not { CanChangeRepeat: true } latest || latest.SourceId != displayedSource) return;
            if (KugouClientControls.IsSource(displayedSource))
            {
                if (displayed is null || !IsDisplayedRecording(displayed) || _kugouContext is null ||
                    !_catalog.HasUniqueNativeSession(KugouClientControls.IsSource)) return;
                var token = _kugouContext.Token;
                try
                {
                    await KugouClientControls.CycleModeAsync(displayed, token);
                    if (!token.IsCancellationRequested) await ReadKugouStateAsync(displayed);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                return;
            }
            if (SpotifyTransport.IsDesktopSource(displayedSource))
            {
                if (displayed is null || !IsDisplayedRecording(displayed)) return;
                var expected = _spotifyTrack ?? await RefreshSpotifyTrackAsync(displayed);
                if (expected is null) return;
                var actual = await SpotifyTransport.Current.CycleModeAsync(displayed, expected, () => IsDisplayedRecording(displayed));
                PublishSpotifyTrack(displayed, actual);
                return;
            }
            var changed = MediaRepeatAvailability.IsQQMusic(displayedSource)
                ? await QQMusicPlaybackMode.CycleAsync()
                : await NetEasePlaybackMode.CycleAsync();
            var mode = await ReadNativeModeAsync(displayedSource);
            AppLogService.Current?.Info("Transport", $"playback mode source={displayedSource} changed={changed} mode={mode}");
        }
        finally { _nativeModeAccess.Release(); }
    }

    private async Task ReadKugouStateAsync(MediaSnapshot snapshot)
    {
        if (_kugouContext is null) return;
        var token = _kugouContext.Token;
        try
        {
            var state = _catalog.HasUniqueNativeSession(KugouClientControls.IsSource)
                ? await KugouClientControls.ReadAsync(snapshot, token) : null;
            if (token.IsCancellationRequested || !IsDisplayedRecording(snapshot)) return;
            _kugouState = state;
            _kugouReadAt = DateTimeOffset.UtcNow;
            _nativeMode = state?.RepeatMode ?? MediaRepeatMode.Unavailable;
            PublishDisplay(_lastResolvedSnapshot);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task RefreshFoobarTimelineAsync(bool force)
    {
        if (_isDisposed || !_foobarTimelineAccess.Wait(0))
        {
            return;
        }

        try
        {
            var baseline = _lastResolvedSnapshot;
            if (!baseline.IsConnected ||
                !FoobarClientTimeline.IsSource(baseline.SourceId) ||
                baseline.Duration > 0 ||
                _foobarTimelineContext is not { } context)
            {
                return;
            }

            if (!force && DateTimeOffset.UtcNow - _foobarTimelineReadAt < TimeSpan.FromMilliseconds(900))
            {
                return;
            }

            var token = context.Token;
            var state = await FoobarClientTimeline.ReadAsync(baseline, token);
            if (_isDisposed || token.IsCancellationRequested || !IsDisplayedRecording(baseline))
            {
                return;
            }

            _foobarTimelineState = state;
            _foobarTimelineReadAt = DateTimeOffset.UtcNow;
            PublishDisplay(_lastResolvedSnapshot);
        }
        catch (OperationCanceledException)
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
        if (!_isDisposed && ReferenceEquals(_spotifySeekClock, confirmed))
            PublishDisplay(_lastResolvedSnapshot);
    }

    internal static bool KeepSpotifySeekClock(MediaSnapshot system, SpotifyTrackState confirmed, DateTimeOffset now)
    {
        if (confirmed.PositionSeconds is not { } target ||
            now - confirmed.ObservedAt >= PanelSeekConfirmation.ConfirmationTimeout) return false;
        if (system.TimelineUpdatedAt < confirmed.ObservedAt) return true;
        var elapsed = (system.TimelineUpdatedAt - confirmed.ObservedAt).TotalSeconds;
        if (confirmed.IsPlaying) target = Math.Min(confirmed.DurationSeconds, target + elapsed);
        return Math.Abs(system.Position - target) > PanelSeekConfirmation.ConfirmationToleranceSeconds;
    }

    private void PublishSpotifyTrack(MediaSnapshot expected, SpotifyTrackState? actual)
    {
        lock (_publishGate)
        {
            if (!IsDisplayedRecording(expected)) return;
            _spotifyTrack = actual;
            _spotifyReadAt = DateTimeOffset.UtcNow;
            PublishDisplay(_lastResolvedSnapshot);
        }
    }

    private async Task<MediaRepeatMode> ReadNativeModeAsync(string source)
    {
        var mode = MediaRepeatAvailability.IsQQMusic(source)
            ? await QQMusicPlaybackMode.ReadAsync()
            : await NetEasePlaybackMode.ReadAsync();
        lock (_publishGate)
        {
            if (!_isDisposed && CurrentSnapshot?.SourceId == source && _nativeMode != mode)
            {
                _nativeMode = mode;
                PublishDisplay(_lastResolvedSnapshot);
            }
        }
        return mode;
    }
}
