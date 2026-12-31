using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    private DispatcherTimer? _trackGapTimer;
    private Action? _commitTrackGap;
    internal bool IsHoldingTrackGap => _trackGapTimer is not null;
    internal bool IsRestoringTrackGap(MediaSnapshot sample) => IsHoldingTrackGap && sample.IsConnected &&
        string.Equals(_snapshot.SourceId, sample.SourceId, StringComparison.OrdinalIgnoreCase);

    internal bool MayHoldTrackGap(bool manualSelection)
    {
        var filter = SettingsManager.Current.SmtcSourceFilter;
        return MediaSourceFilterPolicy.IsAllowed(_snapshot.SourceId, filter) &&
            (manualSelection || !MediaSourceKindPolicy.IsBrowser(_snapshot.SourceId) || filter.CanAutoFollowBrowser);
    }

    // Only the docked taskbar calls this. The service has already retired the old
    // command target. Keep its pixels through a short read gap, never its controls.
    internal bool TryHoldTrackGap(MediaSnapshot next, bool manualSelection, Action commit,
        TimeSpan browserRecheckDelay = default)
    {
        if (_currentMode != WindowMode.Taskbar || IsUpdateOverlayActive || IsBackgroundPruned ||
            !_snapshot.IsConnected || string.IsNullOrWhiteSpace(_snapshot.Title) ||
            next.IsConnected && (!string.IsNullOrWhiteSpace(next.Title) ||
                next.Artwork is not null && !ReferenceEquals(_snapshot.Artwork, next.Artwork) ||
                !string.Equals(_snapshot.SourceId, next.SourceId, StringComparison.OrdinalIgnoreCase)))
            return false;

        if (!MayHoldTrackGap(manualSelection)) return false;
        bool browser = MediaSourceKindPolicy.IsBrowser(_snapshot.SourceId);
        // A manual tab has already had its own three-second display grace.
        if (browser && !next.IsConnected && manualSelection) return false;
        if (IsHoldingTrackGap) return true; // Repeated empty events cannot renew the deadline.
        if (!_snapshot.IsPlaying && !_snapshot.IsPlaybackChanging && !next.IsConnected) return false;

        // Extend only for an actual recovery in flight. A closed tab or manual
        // choice must not inherit an automatic tab's audio and admission delays.
        var wait = TimeSpan.FromMilliseconds(750);
        if (browser && !manualSelection) wait += browserRecheckDelay;
        if (NetEaseTransport.IsSource(_snapshot.SourceId) && NetEaseMediaProvider.TrackReadWindow > wait)
            wait = NetEaseMediaProvider.TrackReadWindow;
        _commitTrackGap = commit;
        _trackGapTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = wait };
        _trackGapTimer.Tick += TrackGapExpired;
        _trackGapTimer.Start();

        var position = TaskbarExperiencePolicy.GetLyricPosition(EffectiveSnapshot, DateTimeOffset.UtcNow);
        EndSpotifyCoverWait();
        _uncapturedTransport = null;
        _pressedSurface = null;
        _playbackRequest++;
        _transportPlayback.Clear();
        _capsuleSeek.Cancel();
        _snapshot = _snapshot with
        {
            IsPlaying = false, CanPlayPause = false, CanSkipNext = false, CanSkipPrevious = false,
            CanSeek = false, Position = position, AppleMusicClock = null, SpwClock = null
        };
        _isPaused = true;
        _canPlayPause = _canSkipNext = _canSkipPrevious = false;
        CancelActivePointerCapture();
        InteractionSurface.IsHitTestVisible = false;
        _progressTimer.Stop();
        _lyricHighlightTimer.Stop();
        return true;
    }

    private void TrackGapExpired(object? sender, EventArgs e)
    {
        if (sender is not null && ReferenceEquals(sender, _trackGapTimer)) FinishTrackGap();
    }

    private void FinishTrackGap()
    {
        var commit = _commitTrackGap;
        EndTrackGap();
        commit?.Invoke();
    }

    internal void EndTrackGap()
    {
        if (_trackGapTimer is not { } timer) return;
        _trackGapTimer = null;
        _commitTrackGap = null;
        timer.Stop();
        timer.Tick -= TrackGapExpired;
        InteractionSurface.ClearValue(IsHitTestVisibleProperty);
    }
}
