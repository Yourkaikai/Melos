using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarWindow
{
    private GameCapsuleWindow? _gameCapsule;
    private readonly GameTrackNotice _gameNotice = new();
    private GameCapsuleWindow? _floating;
    private GameCapsuleWindow? _pulling;
    private double _pullAnchor;
    // A successful manual drop hides its source only. Automatic game overlays,
    // cancelled pulls and other monitors keep their own visibility decisions.
    private bool HiddenByFloatingCapsule => _floating != null && SettingsManager.Current.Interaction.HideTaskbarWhenFloating;
    private (TaskbarClientViewport Viewport, Point Center)? _returnAnchor;

    private Point? CapsuleDockPoint()
    {
        if (CanAnchorPanel && MediaControl.IsVisible)
            return MediaControl.PointToScreen(new(MediaControl.ActualWidth / 2, MediaControl.ActualHeight / 2));
        return HiddenByFloatingCapsule && CanPresentDock && _returnAnchor is { } anchor &&
            TryGetConfirmedTaskbarViewport(out var current) && current.Equals(anchor.Viewport) ? anchor.Center : null;
    }

    private void CloseFloatingCapsule()
    {
        StopPullFrames();
        _pulling?.Close();
        _pulling = null;
        _floating?.Close();
        _floating = null;
    }

    internal void RestoreDesktopCapsule()
    {
        if (HostUnavailable || IsBackgroundPruned || _floating != null || _pulling != null ||
            !SettingsManager.Current.TaskbarExperience.FloatingCapsuleEnabled ||
            SettingsManager.Current.WindowMode != WindowMode.Taskbar ||
            Application.Current.Windows.OfType<TaskbarWindow>().Any(w => w._floating != null || w._pulling != null))
            return;

        GameCapsuleWindow? surface = null;
        try
        {
            var saved = SettingsManager.Current.TaskbarExperience.FloatingCapsulePosition;
            var screen = GameCapsuleGesture.DesktopScreen(MonitorUtil.GetMonitors(), saved?.DeviceId, _targetMonitorDeviceId);
            if (screen.monitorArea.Width <= 0 || screen.monitorArea.Height <= 0) return;
            surface = CreateCapsule(0, screen);
            LandCapsule(surface, true, null, restore: true);
        }
        catch (Exception ex)
        {
            surface?.Close();
            AppLogService.Current?.Info("DesktopCapsule", $"Cannot restore capsule: {ex.GetType().Name}");
        }
    }

    private void LandCapsule(GameCapsuleWindow? window, bool commit, TurntableGesture? route, bool restore = false)
    {
        if (window == null) return;
        if (_isClosing) { window.Close(); return; }
        if (!commit) { window.ReturnToDock(); return; }
        foreach (var owner in Application.Current.Windows.OfType<TaskbarWindow>().ToArray())
        {
            owner.DismissGameCapsule();
            owner._floating?.Close();
        }
        if (CapsuleDockPoint() is { } center && TryGetConfirmedTaskbarViewport(out var viewport))
            _returnAnchor = (viewport, center);
        _floating = window;
        if (restore)
        {
            if (!IsBackgroundPruned)
            {
                _fullscreenProbeTimer.Start();
                ProbeFullscreenForeground();
            }
            window.RestoreDesktop();
        }
        else window.Land(route?.Target);
        window.Controls.AudioPresentationChanged += OnAudioPresentationChanged;
        UpdateAudioSampling();
        SynchronizeMetricsSubscription(SettingsManager.Current.PerformanceComponent.Normalize());
        if (HiddenByFloatingCapsule) ApplyMediaBarVisibility();
        // Someone who has already pulled it out does not need a first-use interruption.
        MarkCapsuleGuideSeen();
    }


    private void DismissGameCapsule()
    {
        var capsule = _gameCapsule;
        _gameCapsule = null;
        capsule?.Close();
    }

    private void SyncGameCapsule(nint foreground, bool isGame = false)
    {
        var profile = SettingsManager.Current.TaskbarExperience;
        bool replaceFloating = false;
        if (_floating != null)
        {
            bool covered = _floating.CoveredBy(foreground);
            // Park the desktop surface intact. Only its own host may replace it
            // with the game profile while the game covers that monitor.
            replaceFloating = covered && isGame && profile.GameModeEnabled;
            _floating.SetExclusiveFullscreen(covered && IsExclusiveFullscreenReported());
            _floating.SetPassive(covered, isGame && !replaceFloating);
            UpdateAudioSampling();
            if (!replaceFloating)
            {
                DismissGameCapsule();
                return;
            }
        }
        if (foreground == 0 || _capsuleDisabled || _isClosing || _isEnvironmentSuspended ||
            !profile.ShowOnFullscreen(isGame) ||
            !SettingsManager.Current.TaskbarBarEnabled || FocusFlightTransitionWindow.IsFlightActive)
        {
            DismissGameCapsule();
            return;
        }

        // BUG-698: a paused session can stay connected throughout an entire movie.
        // Only the separate opt-in keeps that track visible.
        bool showTrack = GameCapsuleWindow.CanShowTrack(_lastSnapshot, profile);
        if (_gameCapsule == null && !showTrack) return;

        // Use a single owner even when the taskbar has been enabled on several
        // monitors. Do not depend on Explorer keeping the covered host visible.
        var owner = Application.Current.Windows.OfType<TaskbarWindow>().FirstOrDefault(
            w => !w._isClosing && !w._capsuleDisabled && !w._isEnvironmentSuspended && w.IsLoaded);
        if (!replaceFloating && (owner != this || Application.Current.Windows.OfType<TaskbarWindow>().Any(w => w._floating != null)))
        {
            DismissGameCapsule();
            return;
        }
        var screen = MonitorUtil.GetMonitor(foreground);
        if (screen.monitorArea.IsEmpty || screen.monitorArea.Width <= 0 || screen.monitorArea.Height <= 0)
        {
            DismissGameCapsule();
            return;
        }
        if (_gameCapsule != null && !_gameCapsule.Matches(foreground,screen)) DismissGameCapsule();
        _gameCapsule?.SetExclusiveFullscreen(IsExclusiveFullscreenReported());
        if (!_lastSnapshot.IsConnected)
        {
            // Only a matching, already-present overlay can wait through a track change.
            _gameCapsule?.DeferDisconnect();
            return;
        }
        if (_gameCapsule != null || !showTrack) return;
        if (profile.TrackNoticeOnly && !_gameNotice.Observe(foreground, _lastSnapshot, Environment.TickCount64)) return;
        _gameCapsule = CreateCapsule(foreground,screen);
        _gameCapsule.ApplyBackgroundPruneLevel(_backgroundPruneLevel);
        _gameCapsule.Controls.AudioPresentationChanged += OnAudioPresentationChanged;
        UpdateAudioSampling();
    }

    private GameCapsuleWindow CreateCapsule(nint foreground, MonitorUtil.MonitorInfo screen) =>
        PresentCapsule(new GameCapsuleWindow(foreground, screen, _mediaSessions, _gameNotice));

    // A detached capsule can outlive the taskbar switch. Only the live owner
    // may consume the wheel message or receive the eventual volume readout.
    internal static bool CanRouteFullscreenWheel(bool taskbarDisabled, bool floatingOwner, bool automaticOwner) =>
        floatingOwner || (!taskbarDisabled && automaticOwner);

    private bool CanRouteFullscreenWheel(GameCapsuleWindow window) =>
        !HostUnavailable && _backgroundPruneLevel < MemoryPruneLevel.DisplayOff &&
        CanRouteFullscreenWheel(_capsuleDisabled, window == _floating, window == _gameCapsule);

    private bool TryAdjustFullscreenVolume(GameCapsuleWindow window, int steps)
    {
        if (!CanRouteFullscreenWheel(window)) return false;
        AdjustFullscreenVolume(window, steps);
        return true;
    }

    private async void AdjustFullscreenVolume(GameCapsuleWindow window, int steps)
    {
        // Use the same serialized per-player edits as the taskbar volume wheel. A custom
        // taskbar wheel binding must not switch outputs, players or songs in a game.
        int generation = ++_wheelVolumeGeneration;
        _volume.CancelPending();
        int edit = _volume.EditVersion;
        var result = await _audioInteractionService.AdjustCurrentMediaVolumeDetailedAsync(steps);
        if (generation != _wheelVolumeGeneration || !CanRouteFullscreenWheel(window)) return;
        _lastWheelVolumePercent = result.VolumePercent;
        if (result.VolumePercent is int percent)
        {
            _lastWheelVolumeTick = Environment.TickCount64;
            _volume.ConfirmPercent(percent);
        }
        else _volume.AcceptRefresh(_volume.SourceVersion, edit, null);
        window.ShowVolumeReadout(result.VolumePercent);
    }

    private GameCapsuleWindow PresentCapsule(GameCapsuleWindow window)
    {
        if (!window.Automatic)
        {
            window.Controls.ProgressSeekRequested += MediaControl_ProgressSeekRequested;
            window.Controls.ProgressSeekPrewarmRequested += MediaControl_ProgressSeekPrewarmRequested;
            window.DockPoint = CapsuleDockPoint;
        }
        window.VolumeWheelRequested = TryAdjustFullscreenVolume;
        window.OpenSettings = () => _viewModel.OpenSettingsCommand.Execute(null);
        window.Controls.FavoriteRequested += OnFavoriteRequested;
        window.Controls.UpdateOverlayRestoreRequested += MediaControl_UpdateOverlayRestoreRequested;
        window.Controls.RequestPlaybackAsync = _viewModel.SetPlaybackAsync;
        window.Controls.SkipPreviousRequested += MediaControl_SkipPreviousRequested;
        window.Controls.SkipNextRequested += MediaControl_SkipNextRequested;
        window.Closed += (_, _) =>
        {
            window.OpenSettings = null;
            window.Controls.FavoriteRequested -= OnFavoriteRequested;
            window.Controls.UpdateOverlayRestoreRequested -= MediaControl_UpdateOverlayRestoreRequested;
            window.Controls.ProgressSeekRequested -= MediaControl_ProgressSeekRequested;
            window.Controls.ProgressSeekPrewarmRequested -= MediaControl_ProgressSeekPrewarmRequested;
            window.Controls.SkipPreviousRequested -= MediaControl_SkipPreviousRequested;
            window.Controls.SkipNextRequested -= MediaControl_SkipNextRequested;
            if (ReferenceEquals(_pulling,window)) _pulling = null;
            if (ReferenceEquals(_floating, window))
            {
                bool restore = HiddenByFloatingCapsule;
                _floating = null;
                if (_capsuleDisabled) _fullscreenProbeTimer.Stop();
                window.Controls.AudioPresentationChanged -= OnAudioPresentationChanged;
                UpdateAudioSampling();
                SynchronizeMetricsSubscription(SettingsManager.Current.PerformanceComponent.Normalize());
                _returnAnchor = null;
                // A fast off/on can arrive before the return animation retires this HWND.
                if (window.IsReturning && !HostUnavailable && SettingsManager.Current.TaskbarExperience.FloatingCapsuleEnabled)
                    Dispatcher.BeginInvoke(RestoreDesktopCapsule, System.Windows.Threading.DispatcherPriority.Background);
                // Rebuild the native input region after the floating HWND has retired.
                if (restore && !HostUnavailable) Dispatcher.BeginInvoke(UpdatePosition, System.Windows.Threading.DispatcherPriority.Input);
            }
            if (window.Automatic)
            {
                window.Controls.AudioPresentationChanged -= OnAudioPresentationChanged;
                if (ReferenceEquals(_gameCapsule,window)) _gameCapsule = null;
                UpdateAudioSampling();
            }
        };
        try
        {
            window.Controls.ApplyQuickLaunchEntries(SettingsManager.Current.QuickLaunch.Entries ?? []);
            window.Controls.ApplyFavoriteState(_favorites.CurrentState);
            window.Present(_lastSnapshot, MediaControl.ActualWidth, MediaControl);
            window.Controls.ApplyUpdateOverlay(_banner);
            return window;
        }
        catch
        {
            window.Close();
            throw;
        }
    }
}
