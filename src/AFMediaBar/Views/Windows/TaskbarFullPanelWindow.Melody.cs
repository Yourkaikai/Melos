using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarFullPanelWindow
{
    private readonly float[] _melodySpectrumBuffer = new float[PanelMelodyPolicy.MelodyBandCount];
    private (double Start, double End) _melodyInterval;
    private double _unattendedMelodySeconds;
    private PanelMelodyStageMode _melodyMode = PanelMelodyStageMode.Hidden;
    private PanelMelodyStyle _melodyEffectiveStyle = PanelMelodyStyle.VelvetFilaments;
    private PanelMelodyStyle _melodyStyleCacheConfigured = (PanelMelodyStyle)(-1);
    private string? _melodyStyleCacheTitle;
    private string? _melodyStyleCacheArtist;
    private bool _melodyLastPlaying;
    private bool _melodyLastHighContrast;
    private bool _melodyRenderingSubscribed;
    private bool _melodyAudioAvailable = true;
    private long _melodyLastFrame;
    private long _melodyNextFrame;
    private long _melodyLastSample;
    private bool _melodyHoverQaOverride;
    private bool _melodyFadeOutPendingCollapse;
    private bool OffersMelodyStyles => _melodyMode is PanelMelodyStageMode.NoLyrics or PanelMelodyStageMode.Interlude or PanelMelodyStageMode.Outro;
    private bool ShowsMelody => _melodyEffectiveStyle != PanelMelodyStyle.Off && OffersMelodyStyles;
    private PanelMelodyStyle ConfiguredMelodyStyle => _melodyMode == PanelMelodyStageMode.NoLyrics
        ? PanelPreferences.MelodyStyle : PanelPreferences.InterludeStyle;
    private bool ShowsOutroLyric => _melodyMode == PanelMelodyStageMode.Outro &&
        _melodyEffectiveStyle == PanelMelodyStyle.Dots && MelodyStage.DotsInLyricLine;
    private bool EmphasizesNextLyric => _melodyEffectiveStyle != PanelMelodyStyle.Off && _melodyMode is PanelMelodyStageMode.Interlude or PanelMelodyStageMode.VocalLeadIn;
    private bool HasTopStageOverlay =>
        _onboardingBannerMode != PanelOnboardingBannerMode.None ||
        ConnectionGuideOverlay?.Visibility == Visibility.Visible;

    /// <summary>
    /// 当用户启用 Caustics / Aurora 流体着色器主题时，即使专辑封面为纯白/浅纸色，底层着色器仍渲染深海暗底；
    /// 此处将浅底极性显式映射到与着色器同色系的深底色板，彻底避免浅底深炭音丝隐身在黑底上的反相缺陷。
    /// Ensures MelodyStage always matches the actual rendered background polarity (dark fluid under Caustics/Aurora).
    /// </summary>
    private PanelColorFieldPolicy.ColorFieldPalette ResolveMelodyColorField(PanelColorFieldPolicy.ColorFieldPalette field)
    {
        var theme = PanelPreferences.VisualTheme;
        if (theme == PlayerVisualTheme.Default)
            return field;

        return GradFlowSurface.ResolveMaterialField(theme, PanelPreferences.GetMaterial(), HasActivePlayerPalette ? _coverAccent : null);
    }

    private void SyncMelodyStageState(PanelMelodyStageMode mode, bool animate)
    {
        if (MelodyStage is null || _isClosing || _surfaceDisposed)
            return;

        var previousMode = _melodyMode;
        bool wasVisible = ShowsMelody;
        bool wasInterlude = EmphasizesNextLyric;
        bool wasShowingOutroLyric = ShowsOutroLyric;
        MelodyStage.SetDotsInLyricLine(PanelPreferences.DotsInLyricLine, mode == PanelMelodyStageMode.Outro);
        bool modeChanged = mode != _melodyMode;
        _melodyMode = mode;

        var configured = ConfiguredMelodyStyle;
        if (modeChanged && OffersMelodyStyles && MelodyHoverHintButton?.ContextMenu is { } menu)
        {
            // A late lyric document can switch an open menu from "no lyrics" to an interlude.
            if (menu.IsOpen) menu.IsOpen = false;
            string key = mode == PanelMelodyStageMode.NoLyrics ? "Loc.Panel.Melody.ChooseStyle" : "Loc.Panel.Melody.ChooseInterlude";
            MelodyHoverHintButton.SetResourceReference(ToolTipProperty, key);
            menu.SetResourceReference(System.Windows.Automation.AutomationProperties.NameProperty, key);
        }
        var title = _snapshot.Title;
        var artist = _snapshot.Artist;
        PanelMelodyStyle resolvedStyle;
        if (configured == _melodyStyleCacheConfigured &&
            string.Equals(title, _melodyStyleCacheTitle, StringComparison.Ordinal) &&
            string.Equals(artist, _melodyStyleCacheArtist, StringComparison.Ordinal))
        {
            resolvedStyle = _melodyEffectiveStyle;
        }
        else
        {
            resolvedStyle = PanelMelodyPolicy.ResolveEffectiveStyle(configured, title, artist);
            _melodyStyleCacheConfigured = configured;
            _melodyStyleCacheTitle = title;
            _melodyStyleCacheArtist = artist;
        }
        bool styleChanged = resolvedStyle != _melodyEffectiveStyle;
        _melodyEffectiveStyle = resolvedStyle;

        bool highContrast = SystemParameters.HighContrast;
        bool playing = _snapshot.IsConnected && (_toggleLatched ? _latchedPlaying : _snapshot.IsPlaying);
        bool active = ShowsMelody;
        if (!EmphasizesNextLyric || resolvedStyle == PanelMelodyStyle.Off)
        {
            _animatingVocalCue = false;
            InterludeRowShift.Y = 0;
        }

        // 20Hz steady-state fast path when lyrics are actively showing and melody stage is collapsed/idle.
        if (!modeChanged && !styleChanged && !active && !wasVisible &&
            !_melodyFadeOutPendingCollapse &&
            _melodyLastPlaying == playing &&
            _melodyLastHighContrast == highContrast &&
            !_melodyRenderingSubscribed &&
            MelodyStage.Visibility == Visibility.Collapsed &&
            (MelodyHoverHintButton is null || MelodyHoverHintButton.Visibility == Visibility.Collapsed))
        {
            return;
        }
        _melodyLastPlaying = playing;
        _melodyLastHighContrast = highContrast;

        var motion = ResolveContentMotion();
        bool allowTransitions = animate && IsVisible && motion.UseTransitions && !highContrast;
        bool allowContinuous = motion.UseContinuousMotion && PanelMotionStrength > 0 && !highContrast;

        MelodyStage.SetHighContrastMode(highContrast);
        // Only animate internal spring/blend values when the continuous loop can actually tick them
        // (paused Interlude intentionally freezes the frame, so style switches must snap cleanly instead of stalling at 0%).
        bool canAnimateStage = allowTransitions && allowContinuous && active && (playing || !EmphasizesNextLyric);
        if (active)
        {
            MelodyStage.SetStyle(resolvedStyle, animate: canAnimateStage && !modeChanged);
            MelodyStage.SetInterludeMode(EmphasizesNextLyric, animate: false);
        }

        bool hideContextNow = EmphasizesNextLyric || (ShowsMelody && _melodyMode == PanelMelodyStageMode.Outro);
        if (modeChanged || wasShowingOutroLyric != ShowsOutroLyric ||
            (hideContextNow && !ShowsOutroLyric && PrevLyricHost is { Opacity: > 0.01 }))
            UpdateMelodyInterludeClearance(allowTransitions, previewGlideActive: _panelLyricGlide is { PreviewEntry: true });

        if (wasVisible != active)
        {
            if (active)
            {
                _melodyFadeOutPendingCollapse = false;
                double liveOpacity = MelodyStage.Visibility == Visibility.Visible ? MelodyStage.Opacity : 0.0;
                GlassControlMotion.Cancel(MelodyStage, OpacityProperty);
                if (MelodyStage.Visibility != Visibility.Visible)
                {
                    MelodyStage.Opacity = allowTransitions ? 0.0 : 1.0;
                    MelodyStage.Visibility = Visibility.Visible;
                }
                else
                {
                    MelodyStage.Opacity = allowTransitions ? liveOpacity : 1.0;
                }
                // Briefly stagger entry after visible lyrics dissolve (Hidden -> Interlude/Outro) to eliminate text/wave overlap.
                bool staggerAfterLyrics = allowTransitions && liveOpacity < 0.05 &&
                    previousMode == PanelMelodyStageMode.Hidden &&
                    (_melodyMode is PanelMelodyStageMode.Interlude or PanelMelodyStageMode.Outro);
                TimeSpan enterDelay = staggerAfterLyrics ? TimeSpan.FromMilliseconds(65) : TimeSpan.Zero;
                TimeSpan enterDuration = staggerAfterLyrics ? TimeSpan.FromMilliseconds(225) : TimeSpan.FromMilliseconds(250);
                GlassControlMotion.Animate(MelodyStage, OpacityProperty, 1.0, enterDuration, allowTransitions, delay: enterDelay);
            }
            else if (MelodyStage.Visibility == Visibility.Visible)
            {
                if (!allowTransitions)
                {
                    CollapseMelodyStageImmediately();
                }
                else
                {
                    _melodyFadeOutPendingCollapse = true;
                    GlassControlMotion.Animate(MelodyStage, OpacityProperty, 0.0, TimeSpan.FromMilliseconds(210), true, completed: () =>
                    {
                        if (_isClosing || _surfaceDisposed || !_melodyFadeOutPendingCollapse || ShowsMelody)
                            return;
                        CollapseMelodyStageImmediately();
                        UpdateMelodyStageRendering();
                    });
                }
            }
        }
        else if (!active && !allowTransitions && (_melodyFadeOutPendingCollapse || MelodyStage.Visibility == Visibility.Visible))
        {
            // Cancel any in-flight fade-out immediately on seek/track-switch/reduced-motion/high-contrast.
            CollapseMelodyStageImmediately();
        }
        else if (active && wasInterlude != EmphasizesNextLyric && allowTransitions)
        {
            // Smoothly re-materialize when layout switches directly between centered and interlude framing (e.g. lyrics arriving mid-intro).
            GlassControlMotion.Cancel(MelodyStage, OpacityProperty);
            MelodyStage.Opacity = 0.0;
            GlassControlMotion.Animate(MelodyStage, OpacityProperty, 1.0, TimeSpan.FromMilliseconds(220), true);
        }

        SyncMelodyShortcut();
        UpdateMelodyStageRendering();
    }

    private void CollapseMelodyStageImmediately()
    {
        _melodyFadeOutPendingCollapse = false;
        GlassControlMotion.Cancel(MelodyStage, OpacityProperty);
        MelodyStage.Opacity = 0;
        MelodyStage.Visibility = Visibility.Collapsed;
        MelodyStage.ResetToRest();
    }

    private void UpdateMelodyInterludeClearance(bool animate, bool previewGlideActive = false)
    {
        if (PrevLyricHost is null || LiveLyricsCard is null || Next2LyricHost is null || NextLyricShift is null)
            return;

        bool preview = EmphasizesNextLyric;
        bool hideContext = preview || (ShowsMelody && _melodyMode == PanelMelodyStageMode.Outro);
        PreviewLyricSeekButton.Visibility = preview ? Visibility.Visible : Visibility.Collapsed;
        // The centered stack must reserve the same row heights as the upcoming sung line,
        // including its translation, even while the surrounding text is hidden.
        NextLyricHost.IsHitTestVisible = !hideContext;
        PrevLyricHost.IsHitTestVisible = ShowsOutroLyric || !hideContext;
        Next2LyricHost.IsHitTestVisible = !hideContext;
        LiveLyricsCard.IsHitTestVisible = _melodyMode != PanelMelodyStageMode.Outro;
        if (!hideContext && _panelLyricGlide is { PreviewEntry: false }) return;

        var duration = TimeSpan.FromMilliseconds(hideContext ? 150 : 190);
        GlassControlMotion.Animate(PrevLyricHost, OpacityProperty,
            ShowsOutroLyric ? .82 : hideContext ? 0 : 1, duration, animate);
        // When KineticLyricStage is gliding the upcoming line upward from NextLyricHost, clear NextLyricHost
        // immediately so the same lyric never appears duplicated in two rows; also clear translation before swapping.
        GlassControlMotion.Animate(NextLyricHost, OpacityProperty, hideContext ? 0 : 1, duration, animate && !previewGlideActive);
        GlassControlMotion.Animate(Next2LyricHost, OpacityProperty, hideContext ? 0 : 1, duration, animate);
        GlassControlMotion.Animate(LiveLyricsCard, OpacityProperty, ShowsMelody && _melodyMode == PanelMelodyStageMode.Outro ? 0 : 1, duration, animate);
        GlassControlMotion.Animate(PanelTranslationLyric, OpacityProperty, hideContext ? 0 : Math.Max(0.78, _translationOpacityFloor), duration, animate && !preview);
    }

    private void SyncMelodyShortcut()
    {
        if (MelodyHoverHintButton is null) return;
        // The picker remains reachable with the visualizer switched off.
        bool available = OffersMelodyStyles && LyricTheaterRoot?.Visibility == Visibility.Visible && !HasTopStageOverlay;
        if (!available && PanelMenuIsOpen) MelodyHoverHintButton.ContextMenu.IsOpen = false;
        var next = available ? Visibility.Visible : Visibility.Collapsed;
        if (MelodyHoverHintButton.Visibility != next) MelodyHoverHintButton.Visibility = next;
    }

    internal static bool AllowMelodyLoop(MotionProfile content, bool visible, bool awaitingClickFrame,
        double strength, bool highContrast) =>
        visible && !awaitingClickFrame && content.UseContinuousMotion && strength > 0 && !highContrast;

    private void UpdateMelodyStageRendering()
    {
        if (MelodyStage is null)
            return;

        var motion = ResolveContentMotion();
        bool highContrast = SystemParameters.HighContrast;
        bool stageVisible = !_surfaceDisposed && !_isClosing && IsVisible &&
                            LyricTheaterRoot.Visibility == Visibility.Visible &&
                            (ShowsMelody || _melodyFadeOutPendingCollapse);
        bool playing = _snapshot.IsConnected && (_toggleLatched ? _latchedPlaying : _snapshot.IsPlaying);
        bool allowLoop = AllowMelodyLoop(motion, stageVisible, _clickForeground.HasValue, PanelMotionStrength, highContrast);
        bool wanted = allowLoop && MelodyStage.ActiveStyle != PanelMelodyStyle.Dots && (playing || !EmphasizesNextLyric && MelodyStage.HasPendingMotion);

        MelodyStage.SetHighContrastMode(highContrast);
        if (!allowLoop && stageVisible && ShowsMelody)
            MelodyStage.SetReducedMotionPose(playing, _melodyMode == PanelMelodyStageMode.Interlude);

        if (wanted == _melodyRenderingSubscribed)
            return;

        if (!wanted)
        {
            StopMelodyStageRendering(resetVisual: !stageVisible);
            return;
        }

        _melodyRenderingSubscribed = true;
        _melodyLastFrame = _melodyNextFrame = Stopwatch.GetTimestamp();
        _melodyLastSample = 0;
        CompositionTarget.Rendering += MelodyStage_Frame;
    }

    private void MelodyStage_Frame(object? sender, EventArgs e)
    {
        if (_surfaceDisposed || _isClosing || !IsVisible || MelodyStage is null ||
            LyricTheaterRoot.Visibility != Visibility.Visible ||
            (!ShowsMelody && !_melodyFadeOutPendingCollapse))
        {
            StopMelodyStageRendering(resetVisual: !ShowsMelody);
            return;
        }

        long now = Stopwatch.GetTimestamp();
        int targetFps = Math.Max(15, HardwarePerformanceTierPolicy.CurrentBudget.MelodyTargetFps);
        if (now < _melodyNextFrame)
            return;

        long frameInterval = Stopwatch.Frequency / targetFps;
        _melodyNextFrame = Math.Max(_melodyNextFrame + frameInterval, now + frameInterval / 4);
        double dt = Math.Clamp((now - _melodyLastFrame) / (double)Stopwatch.Frequency, 0.001, 0.065);
        _melodyLastFrame = now;

        bool playing = _snapshot.IsConnected && (_toggleLatched ? _latchedPlaying : _snapshot.IsPlaying);
        double sampleInterval = 1.0 / targetFps;
        if (playing && (now - _melodyLastSample) / (double)Stopwatch.Frequency >= sampleInterval)
        {
            _melodyLastSample = now;
            _melodyAudioAvailable = _audioMonitor.GetMelodyBands(_melodySpectrumBuffer);
        }
        else if (!playing)
        {
            Array.Clear(_melodySpectrumBuffer);
        }

        var experience = SettingsManager.Current.TaskbarExperience;
        if (IsMouseOver || IsKeyboardFocusWithin || experience.RhythmModeEnabled ||
            experience.CapsuleMotionMode == CapsuleMotionMode.KineticStage)
            _unattendedMelodySeconds = 0;
        else if (playing)
            _unattendedMelodySeconds = Math.Min(600, _unattendedMelodySeconds + dt);
        var calm = TaskBarMediaControl.CompanionDepth(_unattendedMelodySeconds);
        MelodyStage.UpdateFrame(_melodySpectrumBuffer, _melodyAudioAvailable, playing, dt, PanelMotionStrength * (1 - .21 * calm));

        if (!playing && (EmphasizesNextLyric || !MelodyStage.HasPendingMotion))
        {
            CompositionTarget.Rendering -= MelodyStage_Frame;
            _melodyRenderingSubscribed = false;
        }
    }

    private void StopMelodyStageRendering(bool resetVisual = false)
    {
        if (_melodyRenderingSubscribed)
            CompositionTarget.Rendering -= MelodyStage_Frame;
        _melodyRenderingSubscribed = false;
        _melodyLastFrame = _melodyNextFrame = _melodyLastSample = 0;
        Array.Clear(_melodySpectrumBuffer);
        if (resetVisual)
        {
            if (_melodyFadeOutPendingCollapse && !ShowsMelody && MelodyStage is not null)
                CollapseMelodyStageImmediately();
            else
                MelodyStage?.ResetToRest();
        }
    }

    private void MelodyHoverHintButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        MelodyHoverHintButton.ContextMenu.IsOpen = true;
    }

    private void MelodyStyleMenu_Opened(object sender, RoutedEventArgs e)
    {
        var menu = (ContextMenu)sender;
        foreach (MenuItem item in menu.Items)
        {
            if (item.Tag is PanelMelodyStyle style)
            {
                item.IsChecked = style == ConfiguredMelodyStyle;
                continue;
            }

            // The position is shared by both dot styles, independent of the style selector.
            item.Visibility = ConfiguredMelodyStyle == PanelMelodyStyle.Dots ? Visibility.Visible : Visibility.Collapsed;
            item.IsChecked = PanelPreferences.DotsInLyricLine;
        }
        UpdateGearVisibility();
    }

    private void MelodyStyleItem_Click(object sender, RoutedEventArgs e)
    {
        if (MelodyHoverHintButton?.ContextMenu is { IsOpen: true } menu)
            menu.IsOpen = false;
        if (!OffersMelodyStyles || sender is not MenuItem item) return;
        if (item.Tag is not PanelMelodyStyle style)
        {
            if (ConfiguredMelodyStyle == PanelMelodyStyle.Dots)
                SettingsManager.SetFullPanelPresentationSettings(PanelPreferences with { DotsInLyricLine = item.IsChecked });
            return;
        }
        if (style != ConfiguredMelodyStyle)
            SettingsManager.SetFullPanelPresentationSettings(_melodyMode == PanelMelodyStageMode.NoLyrics
                ? PanelPreferences with { MelodyStyle = style }
                : PanelPreferences with { InterludeStyle = style });
    }

    private void MelodyStyleMenu_Closed(object sender, RoutedEventArgs e)
    {
        UpdateGearVisibility();
        ReviewPanelFocusAfterPopup();
    }

    /// <summary>供 Nocturne.Preview 确定性渲染无歌词/间奏 C1/C2/C3 验收图。 / Deterministic QA preview helper for Nocturne.Preview.</summary>
    internal void SetMelodyPreviewForQA(
        PanelMelodyStyle style,
        ReadOnlySpan<double> levels,
        double focus = 0.52,
        double activity = 1.0,
        bool isInterlude = false,
        bool showHoverHint = false)
    {
        StopMelodyStageRendering(resetVisual: false);
        _melodyHoverQaOverride = showHoverHint;
        var mode = isInterlude ? PanelMelodyStageMode.Interlude : PanelMelodyStageMode.NoLyrics;
        _melodyMode = mode;
        _melodyEffectiveStyle = PanelMelodyPolicy.ResolveEffectiveStyle(style, _snapshot.Title, _snapshot.Artist);
        _melodyFadeOutPendingCollapse = false;
        GlassControlMotion.Cancel(MelodyStage, OpacityProperty);
        MelodyStage.Opacity = 1.0;
        MelodyStage.Visibility = Visibility.Visible;
        MelodyStage.ConfigurePalette(ResolveMelodyColorField(_activeColorField), animate: false);
        MelodyStage.SetStaticPreviewState(_melodyEffectiveStyle, levels, focus, activity, isInterlude);
        UpdateMelodyInterludeClearance(animate: false);
        SyncMelodyShortcut();
        UpdateGearVisibility();
    }

    /// <summary>供 Nocturne.Preview 驱动真实 MapAcousticField + UpdateFrame 弹簧物理管线做动态快照验收。 / Drives the real MapAcousticField + UpdateFrame physics pipeline for QA captures.</summary>
    internal void SimulateMelodyAudioForQA(
        PanelMelodyStyle style,
        ReadOnlySpan<float> fftBands,
        int frames = 36,
        double dt = 1.0 / 60.0,
        bool isInterlude = false,
        bool showHoverHint = false,
        bool isOutro = false)
    {
        StopMelodyStageRendering(resetVisual: false);
        _melodyHoverQaOverride = showHoverHint;
        var mode = isInterlude
            ? PanelMelodyStageMode.Interlude
            : isOutro
                ? PanelMelodyStageMode.Outro
                : PanelMelodyStageMode.NoLyrics;
        _melodyMode = mode;
        _melodyEffectiveStyle = PanelMelodyPolicy.ResolveEffectiveStyle(style, _snapshot.Title, _snapshot.Artist);
        _melodyFadeOutPendingCollapse = false;
        GlassControlMotion.Cancel(MelodyStage, OpacityProperty);
        MelodyStage.Opacity = 1.0;
        MelodyStage.Visibility = Visibility.Visible;
        MelodyStage.ConfigurePalette(ResolveMelodyColorField(_activeColorField), animate: false);
        MelodyStage.SetStyle(_melodyEffectiveStyle, animate: false);
        MelodyStage.SetInterludeMode(isInterlude, animate: false);
        MelodyStage.ResetToRest();
        for (int i = 0; i < frames; i++)
            MelodyStage.UpdateFrame(fftBands, audioAvailable: true, playing: true, deltaSeconds: dt, motionStrength: 1.0);
        UpdateMelodyInterludeClearance(animate: false);
        SyncMelodyShortcut();
        UpdateGearVisibility();
    }
}
