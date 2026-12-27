using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Services;
using AFMediaBar.Components;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarFullPanelWindow
{
    private UIElement? _playbackAura;
    private bool _auraBreathing;
    private double _activeAuraStrength = -1;
    private bool _surfaceDisposed;
    private readonly MemoryPruneCoordinator _pruneCoordinator;
    private bool _displaySuspended;

    private void PanelPruneLevelChanged(object? sender, MemoryPruneLevelChangedEventArgs e)
    {
        var suspended = e.Level >= MemoryPruneLevel.DisplayOff;
        if (_surfaceDisposed || suspended == _displaySuspended) return;
        _displaySuspended = suspended;
        if (_isClosing) return;
        ConfigureProgressTimer();
        UpdatePlaybackModePolling();
        if (suspended)
        {
            StopPlaybackMotion();
            SettlePanelLyricTransition();
            RefreshPanelLyricRendering();
            RefreshTrackTransitionPolicy();
        }
        else if (IsVisible)
        {
            ApplySnapshot(_mediaSessionService.CurrentSnapshot ?? _snapshot);
            _ = RefreshAudioCoreAsync(force: true);
            UpdatePlaybackMotion();
        }
    }

    private void InitializePanelVisuals()
    {
        Loaded += Panel_VisualsLoaded;
        PlayButton.IsVisibleChanged += Panel_VisibilityChanged;
        IsVisibleChanged += Panel_VisibilityChanged;
        PanelRoot.SizeChanged += Panel_SurfaceSizeChanged;
        MediaInfoSection.IsVisibleChanged += Panel_VisibilityChanged;
        MediaControlsSection.IsVisibleChanged += Panel_VisibilityChanged;
    }

    private void Panel_VisualsLoaded(object sender, RoutedEventArgs e)
    {
        EnsurePanelResizeCursors();
        UpdatePlaybackMotion();
    }

    private void Panel_VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible) _anchorTaskbar = null;
        UpdatePanelGlowFlow();
    }

    private void Panel_SurfaceSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsVisible && !_gpuResizeActive && !_isResizing && !_isSpringResetting && _anchor is not null)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!_isClosing && IsVisible && !_gpuResizeActive && !_isResizing && !_isSpringResetting &&
                    _anchor is { } anchor && _targetMonitorDeviceId is { } monitor)
                {
                    PositionNear(anchor, monitor);
                }
            }));
    }

    // Layered per-pixel alpha handles the rounded rectangular card natively without GDI regions.
    private void UpdatePanelOutline() { }

    private void TrackPanelOutline(AnimationTimeline animation) { }

    private void StopOutlineTracking() { }

    private void UpdatePlaybackMotion()
    {
        if (PlayButton is null || _surfaceDisposed || _clickForeground.HasValue) return;
        var content = ResolveContentMotion();
        var motion = TransitionFor(content, LightTaskbarEffects);
        double strength = PanelMotionStrength;
        bool playing = !_isClosing && IsVisible && _snapshot.IsConnected &&
            (_toggleLatched ? _latchedPlaying : _snapshot.IsPlaying);

        UpdateMusicLightSubscription();
        UpdateMelodyStageRendering();
        // BUG-654: the selected material is content, independent of the taskbar host.
        bool materialActive = content.UseContinuousMotion && IsVisible && !_isClosing && !SystemParameters.HighContrast;
        PanelGradFlow.SetPlayback(playing && materialActive, strength, materialActive);

        PlayButton.ApplyTemplate();
        if (PlayButton.Template.FindName("PlaybackAura", PlayButton) is not UIElement aura) return;
        bool breathe = playing && !_displaySuspended && PlayButton.IsVisible && CantileverDockHost.Opacity > 0 && motion.UseContinuousMotion;
        if (ReferenceEquals(aura, _playbackAura) && breathe == _auraBreathing && _activeAuraStrength == strength) return;
        _playbackAura?.BeginAnimation(OpacityProperty, null);
        _playbackAura = aura;
        _auraBreathing = breathe;
        _activeAuraStrength = strength;
        double opacity = aura.Opacity;
        aura.BeginAnimation(OpacityProperty, null);
        aura.Opacity = opacity;
        if (breathe)
        {
            var pulse = new DoubleAnimation(0.14, 0.14 + 0.18 * strength, TimeSpan.FromMilliseconds(3200))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            DisplayRefreshRatePolicy.ApplyDesiredFrameRate(pulse);
            aura.BeginAnimation(OpacityProperty, pulse);
        }
        else
            GlassControlMotion.Animate(aura, OpacityProperty, 0.10, TimeSpan.FromMilliseconds(260), IsVisible && motion.UseTransitions);
    }

    private FrameworkElement[] EntranceElements() =>
        [MediaInfoSection, MediaControlsSection, CantileverDockHost];

    private void RestoreEntranceContent()
    {
        foreach (var element in EntranceElements())
        {
            GlassControlMotion.Animate(element, OpacityProperty, 1, TimeSpan.Zero, false);
            if (element.RenderTransform is TranslateTransform translate)
                GlassControlMotion.Animate(translate, TranslateTransform.YProperty, 0, TimeSpan.Zero, false);
        }
    }

    private void StopPlaybackMotion()
    {
        // Preserve the shader, time and pointer host across display sleep and live preference changes.
        // OnClosed tears down the surface once the window is actually retired.
        PanelGradFlow?.SetPlayback(false, PanelMotionStrength);
        StopMusicLight();
        StopMelodyStageRendering(resetVisual: true);
        _playbackAura?.BeginAnimation(OpacityProperty, null);
        if (_playbackAura is not null) _playbackAura.Opacity = 0.18;
        _auraBreathing = false;
    }

    private void StopPanelVisuals()
    {
        _pruneCoordinator.LevelChanged -= PanelPruneLevelChanged;
        _surfaceDisposed = true;
        PanelStack.Clip = null;
        StopPlaybackMotion();
        if (StandbySleeveVisual is not null)
            GlassControlMotion.Cancel(StandbySleeveVisual, StandbySleeveArt.TonearmEngagementProperty);
        PanelRoot.BeginAnimation(OpacityProperty, null);
        PanelScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        PanelScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        PanelTranslate.BeginAnimation(TranslateTransform.XProperty, null);
        PanelTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        PlayButton.IsVisibleChanged -= Panel_VisibilityChanged;
        Loaded -= Panel_VisualsLoaded;
        IsVisibleChanged -= Panel_VisibilityChanged;
        PanelRoot.SizeChanged -= Panel_SurfaceSizeChanged;
        MediaInfoSection.IsVisibleChanged -= Panel_VisibilityChanged;
        MediaControlsSection.IsVisibleChanged -= Panel_VisibilityChanged;
    }
}
