using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Services.QQMusic;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace AFMediaBar.Views.Windows;

/// <summary>任务栏外的完整媒体与音频面板。 / Full media and audio panel outside the taskbar.</summary>
public partial class TaskbarFullPanelWindow : LayeredGlassWindow
{
    private static readonly TimeSpan DeviceWheelApplyDelay =
        TimeSpan.FromMilliseconds(AudioApplyPolicy.OutputDevicePreviewDelayMilliseconds);
    private static readonly TimeSpan VolumeWheelApplyDelay =
        TimeSpan.FromMilliseconds(AudioApplyPolicy.ApplicationVolumeDelayMilliseconds);
    private readonly MediaSessionService _mediaSessionService;
    private readonly AudioInteractionService _audioInteractionService;
    private readonly QQMusicFavoriteService _qqMusicFavorite;
    private readonly AudioMonitorService _audioMonitor;
    private readonly IDisplayMonitorService _displayMonitorService;
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _playbackModeTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _qqModeChangePending;
    private readonly LyricLinePresenter _lyricPresenter = new();
    private string _lastPanelLyric = string.Empty;
    private MediaSnapshot _snapshot = MediaSnapshot.Disconnected;
    private ApplicationVolumeSnapshot? _currentVolume;
    private bool _isLoadingDevices;
    private bool _isSeeking;
    private bool _audioControlsVisible;
    private bool _isClosing;
    private long _panelExitVersion;
    private int _deviceApplyVersion;
    private int _volumeApplyVersion;
    private int _sectionAnimationVersion;
    private Rect? _anchor;
    private Size _panelWorkArea = new(double.PositiveInfinity, double.PositiveInfinity);
    private string? _targetMonitorDeviceId;

    internal string? TargetMonitorDeviceId => _targetMonitorDeviceId;
    internal event EventHandler? DeactivatingForClose;

    public TaskbarFullPanelWindow(
        MediaSessionService mediaSessionService,
        AudioInteractionService audioInteractionService,
        WindowAppearanceService appearanceService,
        IDisplayMonitorService displayMonitorService,
        QQMusicFavoriteService qqMusicFavorite,
        AudioMonitorService audioMonitor)
    {
        InitializeComponent();
        InitializePanelVisuals();
        _mediaSessionService = mediaSessionService;
        _audioInteractionService = audioInteractionService;
        _displayMonitorService = displayMonitorService;
        _displayMonitorService.MonitorsChanged += PanelMonitorsChanged;
        _qqMusicFavorite = qqMusicFavorite;
        _audioMonitor = audioMonitor;
        InitializePanelPreferences();
        InitializePanelLyricMotion();
        InitializePanelInteractions();
        ApplyMotionEffects();
        appearanceService.AttachCustomRoundedSurface(this);
        _mediaSessionService.SnapshotChanged += OnSnapshotChanged;
        _qqMusicFavorite.StateChanged += OnFavoriteStateChanged;
        SettingsManager.TaskbarExperienceSettingsChanged += OnTaskbarExperienceSettingsChanged;
        Translations.LanguageChanged += OnLanguageChanged;
        Closed += OnClosed;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _playbackModeTimer.Tick += PlaybackModeTimer_Tick;
        RepeatButton.IsVisibleChanged += RepeatButton_VisibilityChanged;
        _timer.Tick += Timer_Tick;
        _timer.Start();
        ApplySnapshot(_mediaSessionService.CurrentSnapshot ?? MediaSnapshot.Disconnected);
        ApplyFavoriteState(_qqMusicFavorite.CurrentState);
        ApplyFullPanelSettings(animate: false);
    }

    public void ToggleNear(Rect anchor, string targetMonitorDeviceId)
    {
        // Existing callers supply coordinates expressed at the target monitor's DPI.
        var monitor = _displayMonitorService.ResolveFixedMonitor(targetMonitorDeviceId);
        anchor.Scale((monitor?.DpiX ?? 96) / 96d, (monitor?.DpiY ?? 96) / 96d);
        ToggleNearPhysical(anchor, targetMonitorDeviceId);
    }

    private void ToggleNearPhysical(Rect anchor, string targetMonitorDeviceId, bool showOnly = false)
    {
        if (_isClosing)
        {
            if (IsVisible && !_surfaceDisposed)
                ReversePanelClose();
            return;
        }

        if (IsVisible)
        {
            if (showOnly)
            {
                _anchor = anchor;
                _targetMonitorDeviceId = targetMonitorDeviceId;
                UpdateLayout();
                PositionNear(anchor, targetMonitorDeviceId);
                Activate();
            }
            else RequestClose();
            return;
        }

        _anchor = anchor;
        _targetMonitorDeviceId = targetMonitorDeviceId;
        ApplyMotionEffects();
        SyncPanelGlowColor();
        PreparePanelEntrance();
        Show();
        _qqMusicFavorite.RefreshClientFavorite();
        UpdateLayout();
        PositionNear(anchor, targetMonitorDeviceId);
        // The start state was set before Show; start now so the first rendered
        // frame participates in the reveal instead of painting a transparent frame.
        BeginOpenAnimation();
        _ = RefreshAudioAsync();
        Activate();
    }

    /// <summary>幂等关闭完整层，避免失活事件重入窗口关闭。 / Closes the full panel idempotently without deactivation reentrancy.</summary>
    internal void RequestClose()
    {
        if (_isClosing)
            return;

        _isClosing = true;
        long exitVersion = ++_panelExitVersion;
        if (AudioFlyoutPopup is not null) AudioFlyoutPopup.IsOpen = false;
        CloseOwnedPanelPreferences();
        if (MelodyHoverHintButton?.ContextMenu?.IsOpen == true) MelodyHoverHintButton.ContextMenu.IsOpen = false;
        PanelRoot.IsHitTestVisible = false;
        ConfigureProgressTimer();
        var motion = ResolvePanelMotion();
        if (!IsVisible || !motion.UseTransitions)
        {
            Close();
            return;
        }

        // Continue from the displayed state, including a close during entrance.
        GlassControlMotion.Animate(PanelRoot, OpacityProperty, 0, motion.ExitDuration, true);
        double endScale = motion.UseDecorativeEffects ? 0.985 : 1;
        GlassControlMotion.Animate(PanelScale, ScaleTransform.ScaleXProperty, endScale, motion.ExitDuration, true);
        var closeAnimation = new DoubleAnimation
        {
            From = PanelScale.ScaleY,
            To = endScale,
            Duration = motion.ExitDuration,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        TrackPanelOutline(closeAnimation);
        closeAnimation.Completed += (_, _) =>
        {
            if (_isClosing && !_surfaceDisposed && exitVersion == _panelExitVersion)
                Close();
        };
        PanelScale.BeginAnimation(ScaleTransform.ScaleYProperty, closeAnimation, HandoffBehavior.SnapshotAndReplace);
    }

    private void ReversePanelClose()
    {
        _isClosing = false;
        _panelExitVersion++;
        PanelRoot.IsHitTestVisible = true;
        AnimatePanelOpen(ResolvePanelMotion());
        ApplySnapshot(_mediaSessionService.CurrentSnapshot ?? _snapshot);
        ConfigureProgressTimer();
        _ = RefreshAudioCoreAsync(force: true);
        Activate();
    }

    private void PreparePanelEntrance()
    {
        var motion = ResolvePanelMotion();
        StopOutlineTracking();
        PanelRoot.BeginAnimation(OpacityProperty, null);
        PanelScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        PanelScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        PanelTranslate.BeginAnimation(TranslateTransform.XProperty, null);
        PanelTranslate.BeginAnimation(TranslateTransform.YProperty, null);

        PanelRoot.Opacity = motion.UseTransitions ? 0 : 1;
        PanelRoot.IsHitTestVisible = true;
        PanelScale.ScaleX = motion.UseDecorativeEffects ? 1 - 0.015 * PanelMotionStrength : 1;
        PanelScale.ScaleY = PanelScale.ScaleX;
        PanelTranslate.X = 0;
        PanelTranslate.Y = 0;
        RestoreEntranceContent();
    }

    private void BeginOpenAnimation()
    {
        if (_isClosing || _surfaceDisposed) return;
        PreparePanelEntrance();
        UpdatePanelOutline();
        UpdatePlaybackMotion();
        var motion = ResolvePanelMotion();
        AnimatePanelOpen(motion);
    }

    private void AnimatePanelOpen(MotionProfile motion)
    {
        // One quiet expansion: the bottom edge stays anchored and the entire card
        // remains inside the HWND. Content shares this motion without a second stagger.
        var duration = motion.UseDecorativeEffects ? TimeSpan.FromMilliseconds(240) : motion.PanelDuration;
        GlassControlMotion.Animate(PanelRoot, OpacityProperty, 1,
            motion.UseDecorativeEffects ? TimeSpan.FromMilliseconds(160) : duration, motion.UseTransitions);
        GlassControlMotion.Animate(PanelScale, ScaleTransform.ScaleXProperty, 1, duration, motion.UseTransitions);
        GlassControlMotion.Animate(PanelScale, ScaleTransform.ScaleYProperty, 1, duration, motion.UseTransitions);
    }

    private void ApplyMotionEffects()
    {
        DeviceCombo.ApplyTemplate();
        if (DeviceCombo.Template.FindName("PART_Popup", DeviceCombo) is System.Windows.Controls.Primitives.Popup popup)
            popup.PopupAnimation = ResolvePanelMotion().UseTransitions
                ? System.Windows.Controls.Primitives.PopupAnimation.Fade
                : System.Windows.Controls.Primitives.PopupAnimation.None;
        UpdatePanelGlowFlow();
        RefreshTrackTransitionPolicy();
    }

    private void ArtworkBorder_MouseEnter(object sender, MouseEventArgs e)
    {
        if (!_snapshot.IsConnected || !_snapshot.CanPlayPause) return;
        GlassControlMotion.Animate(ArtworkHoverOverlay, OpacityProperty, 1,
            TimeSpan.FromMilliseconds(150), ResolvePanelMotion().UseTransitions);
    }

    private void ArtworkBorder_MouseLeave(object sender, MouseEventArgs e)
    {
        GlassControlMotion.Animate(ArtworkHoverOverlay, OpacityProperty, 0,
            TimeSpan.FromMilliseconds(190), ResolvePanelMotion().UseTransitions);
    }

    private void PositionNear(Rect anchor, string targetMonitorDeviceId)
    {
        var monitor = _displayMonitorService.ResolveFixedMonitor(targetMonitorDeviceId);
        var scaleX = Math.Max(1d / 96d, (monitor?.DpiX ?? 96) / 96d);
        var scaleY = Math.Max(1d / 96d, (monitor?.DpiY ?? 96) / 96d);
        var work = monitor?.WorkArea ?? Rect.Empty;
        if (work.Width <= 0 || work.Height <= 0)
            return;
        var available = new Size(work.Width / scaleX, work.Height / scaleY);
        if (_panelWorkArea != available)
        {
            _panelWorkArea = available;
            ApplyPanelDensity();
            UpdateLayout();
        }
        var height = HeroDeck.Height * WorkAreaScale.ScaleY + PanelRoot.Margin.Top + PanelRoot.Margin.Bottom;
        var origin = TaskbarPopupPlacement.CalculateOrigin(work, anchor,
            new Size(Math.Ceiling(Width * scaleX), Math.Ceiling(height * scaleY)), 8 * scaleY);
        // WPF Left/Top still use this window's previous DPI when it first opens on another screen.
        NativeMethods.SetWindowPos(new WindowInteropHelper(this).Handle, 0,
            (int)Math.Round(origin.X), (int)Math.Round(origin.Y), 0, 0,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSIZE);
    }

    private void PanelMonitorsChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        if (IsVisible && !_isClosing && _anchor is { } anchor && _targetMonitorDeviceId is { } monitor)
            PositionNear(anchor, monitor);
    });

    private void OnSnapshotChanged(object? sender, MediaSnapshot snapshot) => Dispatcher.BeginInvoke(() => ApplySnapshot(snapshot));

    private void ApplySnapshot(MediaSnapshot snapshot)
    {
        if (_isClosing)
            return;
        if (_toggleLatched && (!snapshot.IsConnected || snapshot.SourceId != _snapshot.SourceId ||
                               snapshot.Title != _snapshot.Title || snapshot.Artist != _snapshot.Artist ||
                               snapshot.IsPlaying == _latchedPlaying ||
                               DateTimeOffset.UtcNow - _lastToggleSentUtc > PanelToggleLatchTimeout))
            _toggleLatched = false;
        HandleInteractionSnapshotChange(snapshot);
        BeginTrackPresentationTransition(snapshot);
        var previous = _snapshot;
        var sourceChanged = snapshot.SourceId != previous.SourceId;
        _snapshot = snapshot;
        if (sourceChanged) UpdatePlaybackModePolling();
        if (PanelLyricTimingTarget.FromSnapshot(previous) != PanelLyricTimingTarget.FromSnapshot(snapshot))
            LyricTimingTargetChanged?.Invoke();
        TitleText.Text = ResolvePanelTrackTitle();
        ArtistText.Text = ResolvePanelTrackSubtitle();
        ArtistText.Visibility = string.IsNullOrWhiteSpace(ArtistText.Text) ? Visibility.Collapsed : Visibility.Visible;
        ApplyLyricsSourceLine(snapshot);
        ArtworkImage.Source = snapshot.Artwork;
        ArtworkImageClipHost.Visibility = snapshot.Artwork is null ? Visibility.Collapsed : Visibility.Visible;
        // Keep the matte vinyl sleeve visible underneath while incoming artwork cross-dissolves in, eliminating blank flashes.
        ArtworkPlaceholder.Visibility = snapshot.Artwork is null || _fadeIncomingArtwork ? Visibility.Visible : Visibility.Collapsed;
        SetButtonAvailability(PreviousButton, snapshot.CanSkipPrevious);
        SetButtonAvailability(NextButton, snapshot.CanSkipNext);
        SetButtonAvailability(PlayButton, snapshot.CanPlayPause);
        SetButtonAvailability(RepeatButton, snapshot.CanChangeRepeat && MediaRepeatAvailability.IsClickable(snapshot.RepeatMode, snapshot.SourceId));
        UpdatePlaybackModeLabelAndGlyph(snapshot.RepeatMode);
        UpdateRepeatButtonVisual(snapshot.RepeatMode);
        bool displayedPlaying = _toggleLatched ? _latchedPlaying : snapshot.IsPlaying;
        PanelPlayPauseMorph.IsPlaying = displayedPlaying;
        ArtworkHoverPlayIcon.IsPlaying = displayedPlaying;
        UpdatePanelGlowFlow();
        ProgressSlider.IsEnabled = snapshot.CanSeek && snapshot.Duration > 0;
        TimelineAvailable.Visibility = snapshot.Duration > 0 ? Visibility.Visible : Visibility.Collapsed;
        TimelineUnavailableText.Visibility = snapshot.Duration > 0 ? Visibility.Collapsed : Visibility.Visible;
        _isWritingProgress = true;
        try { ProgressSlider.Maximum = Math.Max(1, snapshot.Duration); }
        finally { _isWritingProgress = false; }
        DurationText.Text = FormatTime(snapshot.Duration);
        UpdateProgress();
        UpdateLyrics();
        SyncStandbyVisualState();
        SyncPanelGlowColor();
        ApplyFavoriteState(_qqMusicFavorite.CurrentState);
        if (_currentVolume is null && IsVisible)
            _ = RefreshAudioAsync();
        CompleteTrackPresentationTransition();
    }

    private string ResolvePanelTrackTitle()
    {
        if (!_snapshot.IsConnected)
            return Translations.Get("Panel.FullPanel.NoMedia");

        return string.IsNullOrWhiteSpace(_snapshot.Title)
            ? Translations.Get("Panel.FullPanel.Untitled")
            : _snapshot.Title;
    }

    private string ResolvePanelTrackSubtitle()
    {
        if (!_snapshot.IsConnected)
            return Translations.Get("Panel.FullPanel.WaitingForMedia");

        return string.IsNullOrWhiteSpace(_snapshot.Artist) ? _snapshot.SourceName : _snapshot.Artist;
    }

    private void SyncStandbyVisualState()
    {
        bool connected = _snapshot.IsConnected;
        bool playing = connected && (_toggleLatched ? _latchedPlaying : _snapshot.IsPlaying);
        if (StandbySleeveVisual is not null)
        {
            StandbySleeveVisual.IsConnected = connected;
            StandbySleeveVisual.IsPlaying = playing;
            StandbySleeveVisual.UseFocusPalette = UsesFocusPalette;
            StandbySleeveVisual.HighContrastMode = SystemParameters.HighContrast;

            // Smooth mechanical tonearm sweep: parked on rest (0.0) -> poised beside rim (0.22) -> stylus on groove (1.0)
            double targetEngagement = !connected ? 0.0 : (playing ? 1.0 : 0.22);
            bool animateArm = IsVisible && !_isClosing && ResolvePanelMotion().UseTransitions && !SystemParameters.HighContrast;
            GlassControlMotion.Animate(
                StandbySleeveVisual,
                StandbySleeveArt.TonearmEngagementProperty,
                targetEngagement,
                TimeSpan.FromMilliseconds(460),
                animateArm);
        }

        if (StandbyStageHost is not null)
        {
            bool showStandbyStage = !connected && PanelPreferences.LyricsVisible &&
                                    MediaControlsSection.Visibility == Visibility.Visible;
            StandbyStageHost.Visibility = showStandbyStage ? Visibility.Visible : Visibility.Collapsed;
        }

        if (PanelLyricsToggle is not null)
            PanelLyricsToggle.Opacity = connected ? 1.0 : 0.60;
    }

    private void OnTaskbarExperienceSettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() => ApplyFullPanelSettings(animate: true));

    /// <summary>
    /// Recomputes text composed in code after a language change. Bound text refreshes from WPF resources.
    /// </summary>
    private void OnLanguageChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            TitleText.Text = ResolvePanelTrackTitle();
            ArtistText.Text = ResolvePanelTrackSubtitle();
            ArtistText.Visibility = string.IsNullOrWhiteSpace(ArtistText.Text) ? Visibility.Collapsed : Visibility.Visible;
            ApplyLyricsSourceLine(_snapshot);
            UpdatePanelPreferenceButtons();
            UpdatePlaybackModeLabelAndGlyph(_snapshot.RepeatMode);
            UpdateLyrics();
            // 红心提示语由代码拼接，语言切换后必须重算；无状态（按钮还没渲染过）时跳过。
            // The heart tooltip is composed in code and must be recomposed after a language change; skipped when no state has
            // been rendered yet.
            if (_lastFavoriteState is { } favorite)
            {
                FavoriteButton.ToolTip = BuildFavoriteTooltip(favorite);
            }
        });

    private static string PlaybackModeTextKey(MediaRepeatMode mode) => mode switch
    {
        MediaRepeatMode.Shuffle => "Panel.Repeat.Shuffle",
        MediaRepeatMode.ShuffleAll => "Panel.Repeat.ShuffleAll",
        MediaRepeatMode.ShuffleOne => "Panel.Repeat.ShuffleOne",
        MediaRepeatMode.Radar => "Panel.Repeat.Radar",
        MediaRepeatMode.One => "Panel.Repeat.One",
        MediaRepeatMode.Once => "Panel.Repeat.Once",
        MediaRepeatMode.All => "Panel.Repeat.All",
        MediaRepeatMode.Off => "Panel.Repeat.Sequential",
        _ => "Panel.Repeat.Unavailable"
    };

    private void UpdatePlaybackModeLabelAndGlyph(MediaRepeatMode mode)
    {
        var label = Translations.Get(PlaybackModeTextKey(mode));
        var hint = mode == MediaRepeatMode.Radar ? "Panel.Repeat.RadarToOne" : "Panel.Repeat.ClickToChange";
        RepeatButton.ToolTip = _snapshot.CanChangeRepeat ? Translations.Format(hint, label) : label;
        RepeatIcon.Glyph = mode switch
        {
            MediaRepeatMode.Shuffle => HiFiTransportGlyph.Shuffle,
            MediaRepeatMode.ShuffleAll => HiFiTransportGlyph.ShuffleAll,
            MediaRepeatMode.ShuffleOne => HiFiTransportGlyph.ShuffleOne,
            MediaRepeatMode.Radar => HiFiTransportGlyph.Radar,
            MediaRepeatMode.Off => HiFiTransportGlyph.Sequential,
            MediaRepeatMode.Once => HiFiTransportGlyph.Once,
            _ => HiFiTransportGlyph.Repeat
        };
    }

    private void UpdateRepeatButtonVisual(MediaRepeatMode mode, bool animate = false, TimeSpan? duration = null)
    {
        RepeatIcon.IsRepeatOne = mode == MediaRepeatMode.One;
        bool active = mode is not (MediaRepeatMode.Off or MediaRepeatMode.Unavailable);
        RepeatButton.ClearValue(BackgroundProperty);
        RepeatButton.ClearValue(BorderBrushProperty);
        if (RepeatActiveDot is not null)
            RepeatActiveDot.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (RepeatIcon is not null)
        {
            var ink = active ? "HiFiDockInkStrongBrush" : "HiFiDockInkBrush";
            if (!ReferenceEquals(RepeatIcon.Foreground, TryFindResource(ink)))
                RepeatIcon.SetResourceReference(ForegroundProperty, ink);
            double opacity = active ? 1.0 : 0.80;
            if (animate || RepeatIcon.Opacity != opacity)
                GlassControlMotion.Animate(RepeatIcon, OpacityProperty, opacity, duration ?? TimeSpan.Zero, animate);
        }
    }

    /// <summary>
    /// 显示当前曲目的歌词来源。
    /// Shows the lyric source of the current track.
    ///
    /// 没有歌词时整行收起：这一行的存在意义是回答"这句歌词是哪来的"，没有歌词时它没有可回答的问题。
    /// 当播放器本身已提供来源徽章（如 QQ音乐）且与歌词来源一致时，抑制冗余重复，保持信息层级简洁纯粹。
    /// The line collapses without lyrics: its whole point is to answer "where did this lyric come from", and without lyrics there
    /// is no such question. When the player already provides a source badge matching the lyric provider, suppress the redundant
    /// duplicate to maintain a clean visual hierarchy.
    /// </summary>
    private void ApplyLyricsSourceLine(MediaSnapshot snapshot)
    {
        if (snapshot.Lyrics is not { } lyrics || string.IsNullOrWhiteSpace(lyrics.Source))
        {
            LyricsSourceText.Text = string.Empty;
            LyricsSourceText.Visibility = Visibility.Collapsed;
            return;
        }

        var sourceDisplayName = LyricsSourceCatalog.GetDisplayName(lyrics.Source);

        // 若当前播放会话已有来源徽章（如 QQ音乐、网易云等），且歌词提供方与该播放器一致，
        // 则不再在旁边重复显示"歌词来源：QQ 音乐"，保持元数据区极致清爽。
        if (IsSameSourceProvider(snapshot.SourceName, sourceDisplayName))
        {
            LyricsSourceText.Text = string.Empty;
            LyricsSourceText.Visibility = Visibility.Collapsed;
            return;
        }

        var wasHidden = LyricsSourceText.Visibility != Visibility.Visible;
        var prefix = string.IsNullOrWhiteSpace(snapshot.SourceName) ? string.Empty : "· ";
        LyricsSourceText.Text = prefix + Translations.Format(
            "Panel.FullPanel.LyricsSource",
            sourceDisplayName);
        LyricsSourceText.Visibility = Visibility.Visible;

        // 从隐藏切到可见时做一个微入场淡入。/ A subtle fade-in entrance when transitioning from hidden to visible.
        if (wasHidden && ResolvePanelMotion().UseTransitions)
        {
            LyricsSourceText.Opacity = 0;
            LyricsSourceText.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0.55, TimeSpan.FromMilliseconds(250))
                {
                    EasingFunction = new PowerEase { Power = 3, EasingMode = EasingMode.EaseOut }
                });
        }
    }

    private static bool IsSameSourceProvider(string? sessionSource, string? lyricsSource)
    {
        if (string.IsNullOrWhiteSpace(sessionSource) || string.IsNullOrWhiteSpace(lyricsSource))
            return false;

        var s1 = sessionSource.Replace(" ", string.Empty).ToLowerInvariant();
        var s2 = lyricsSource.Replace(" ", string.Empty).ToLowerInvariant();
        return s1.Contains(s2) || s2.Contains(s1);
    }

    private void SyncPanelGlowColor() => ApplyCapsuleGlassAppearance();

    private void ApplyFullPanelSettings(bool animate)
    {
        if (_isClosing)
            return;

        var settings = SettingsManager.Current.TaskbarExperience.FullPanel.Normalize();
        var animationVersion = ++_sectionAnimationVersion;
        var audioBecameVisible = !_audioControlsVisible && settings.AudioControlsVisible;
        var mediaInfoWasVisible = MediaInfoSection.Visibility == Visibility.Visible;
        var mediaControlsWereVisible = MediaControlsSection.Visibility == Visibility.Visible;
        var audioWasVisible = AudioControlsSection.Visibility == Visibility.Visible;
        _audioControlsVisible = settings.AudioControlsVisible;

        var motion = ResolvePanelMotion();
        if (animate && motion.UseTransitions)
        {
            var exitingSections = new[]
            {
                (Section: (UIElement)MediaInfoSection, ShouldBeVisible: settings.MediaInfoVisible),
                (Section: (UIElement)MediaControlsSection, ShouldBeVisible: settings.MediaControlsVisible),
                (Section: (UIElement)AudioControlsSection, ShouldBeVisible: settings.AudioControlsVisible)
            }
            .Where(state => !state.ShouldBeVisible && state.Section.Visibility == Visibility.Visible)
            .Select(state => state.Section)
            .ToArray();

            if (exitingSections.Length > 0)
            {
                var ease = new PowerEase { Power = 3, EasingMode = EasingMode.EaseInOut };
                void CompleteExitAnimations()
                {
                    if (_isClosing || animationVersion != _sectionAnimationVersion)
                        return;

                    foreach (var section in exitingSections)
                    {
                        section.BeginAnimation(OpacityProperty, null);
                        section.Visibility = Visibility.Collapsed;
                        section.Opacity = 1;
                    }

                    ApplyFullPanelSettings(animate: true);
                }

                for (var index = 0; index < exitingSections.Length; index++)
                {
                    var animation = new DoubleAnimation(0, motion.ExitDuration)
                    {
                        EasingFunction = ease,
                        FillBehavior = FillBehavior.Stop
                    };
                    if (index == exitingSections.Length - 1)
                        animation.Completed += (_, _) => CompleteExitAnimations();

                    exitingSections[index].BeginAnimation(
                        OpacityProperty,
                        animation,
                        HandoffBehavior.SnapshotAndReplace);
                }
                return;
            }
        }

        MediaInfoSection.Visibility = settings.MediaInfoVisible ? Visibility.Visible : Visibility.Collapsed;
        MediaControlsSection.Visibility = settings.MediaControlsVisible ? Visibility.Visible : Visibility.Collapsed;
        AudioControlsSection.Visibility = settings.AudioControlsVisible ? Visibility.Visible : Visibility.Collapsed;
        TransportButtons.Visibility = settings.MediaControlsVisible ? Visibility.Visible : Visibility.Collapsed;
        RefreshHeroDeckLayout();

        if (animate)
        {
            SetSectionEntryState(MediaInfoSection, settings.MediaInfoVisible &&
                (!mediaInfoWasVisible || MediaInfoSection.Opacity < 0.999));
            SetSectionEntryState(MediaControlsSection, settings.MediaControlsVisible &&
                (!mediaControlsWereVisible || MediaControlsSection.Opacity < 0.999));
            SetSectionEntryState(AudioControlsSection, settings.AudioControlsVisible &&
                (!audioWasVisible || AudioControlsSection.Opacity < 0.999));
        }

        if (audioBecameVisible && IsVisible)
            _ = RefreshAudioAsync();

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            UpdateLayout();
            if (IsVisible && _anchor is Rect anchor && _targetMonitorDeviceId is { } targetMonitorDeviceId)
                PositionNear(anchor, targetMonitorDeviceId);
            if (animate)
                AnimateVisibleSections();
        }));
    }

    private void SetSectionEntryState(UIElement section, bool entering)
    {
        section.BeginAnimation(OpacityProperty, null);
        section.Opacity = entering && ResolvePanelMotion().UseTransitions ? 0 : 1;
    }

    private void AnimateVisibleSections()
    {
        var motion = ResolvePanelMotion();
        if (!motion.UseTransitions)
            return;

        var ease = new PowerEase { Power = 3, EasingMode = EasingMode.EaseOut };
        foreach (var section in new UIElement[]
                 {
                     MediaInfoSection,
                     MediaControlsSection,
                     AudioControlsSection
                 })
        {
            if (section.Visibility != Visibility.Visible || section.Opacity >= 1)
                continue;

            section.BeginAnimation(OpacityProperty, new DoubleAnimation(1, motion.FastDuration)
            {
                EasingFunction = ease
            });
        }
    }

    private Task RefreshAudioAsync() => RefreshAudioCoreAsync();

    private void Timer_Tick(object? sender, EventArgs e)
    {
        if (IsVisible)
            _qqMusicFavorite.RefreshClientFavorite();
        RefreshTaskbarAnchor();
        ConfigureProgressTimer();
        if (MediaControlsSection.Visibility == Visibility.Visible)
            UpdateProgress();
        UpdateLyrics();
    }

    /// <summary>
    /// 更新完整面板中的实时歌词卡片。
    /// Updates the live lyrics card in the full panel.
    /// </summary>
    private void UpdateLyrics()
    {
        UpdatePanelLyricLine();
    }

    private void UpdateProgress()
    {
        ConfigureProgressTimer();
        var presentation = _seekConfirmation.Read(_snapshot, DateTimeOffset.UtcNow);
        var position = presentation.Position;
        if (!_isSeeking && !_isKeyboardSeeking && Math.Abs(ProgressSlider.Value - position) > 0.00001)
        {
            _isWritingProgress = true;
            try { ProgressSlider.Value = position; }
            finally { _isWritingProgress = false; }
        }
        DisplayPositionText(_isSeeking || _isKeyboardSeeking ? ProgressSlider.Value : position);
        if (presentation.Outcome == PanelSeekOutcome.TimedOut)
            ShowAudioFeedback("Panel.Feedback.SeekUnconfirmed", error: true);
    }

    private static string FormatTime(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0)
            seconds = 0;
        long total = (long)Math.Min(seconds, TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerSecond);
        long minutes = total / 60;
        return minutes >= 60
            ? $"{minutes / 60}:{minutes % 60:00}:{total % 60:00}"
            : $"{minutes}:{total % 60:00}";
    }

    private static void SetButtonAvailability(System.Windows.Controls.Button button, bool enabled)
    {
        // 只写 IsEnabled：禁用视觉交给模板触发器的 0.4 档。此前这里同时写本地 Opacity=0.32，
        // 依赖属性"本地值 > 模板触发器"的优先级让它永远压过模板精心定下的 0.4——
        // 循环键在 QQ 音乐等 CanChangeRepeat=false 的会话上就以 0.32 渲染，深底上接近隐身。
        // Write IsEnabled only; the disabled look belongs to the template trigger's 0.4 step. This used to also
        // assign a local Opacity=0.32, and dependency-property precedence (local value > template trigger) let it
        // override the template's researched 0.4 forever — the repeat key rendered at 0.32 on sessions like QQ
        // Music's (CanChangeRepeat=false), nearly invisible on the dark body.
        button.IsEnabled = enabled;
    }

    private async void PreviousButton_Click(object sender, RoutedEventArgs e) => await _mediaSessionService.SkipPreviousAsync();
    /// <summary>
    /// 播放/暂停的乐观闩锁：QQ 音乐对 SMTC 状态的上报滞后约 10 秒（实测：点暂停 0.3 秒内音频已停、点恢复约 10 秒才出声，
    /// PlaybackStatus 都要 ~10 秒才翻转），跟着快照画图标会让按钮看起来毫无反应。点按即翻图标并闩住所信状态，
    /// 快照追上（或 15 秒兜底）后交还。
    /// Optimistic latch for play/pause: QQ Music reports its SMTC status ~10 s late (measured: audio stops within 0.3 s of a
    /// pause click and resumes only after ~10 s, with PlaybackStatus flipping at the ~10 s mark either way), so painting the
    /// icon from the snapshot makes the button look dead. Flip on click, latch the believed state, and hand control back when
    /// the snapshot catches up — or at the 15 s backstop.
    /// </summary>
    private static readonly TimeSpan PanelToggleLatchTimeout = TimeSpan.FromSeconds(15);
    private DateTimeOffset _lastToggleSentUtc = DateTimeOffset.MinValue;
    private bool _toggleLatched;
    private bool _latchedPlaying;

    /// <summary>
    /// 乐观播放/暂停：意图取自当前呈现的状态（闩锁或快照），图标立即翻转并发送绝对命令。
    /// 按钮与封面点击绑定共用这一条路径，任何入口都不再对滞后会话发盲切换。
    /// Optimistic play/pause: the intent comes from the currently presented state (latch or snapshot); the icon
    /// flips immediately and an absolute command goes out. The button and the artwork click binding share this
    /// one path, so no entry point blind-toggles a lagging session any more.
    /// </summary>
    private async Task TogglePlaybackOptimisticallyAsync()
    {
        var displayedPlaying = _toggleLatched ? _latchedPlaying : _snapshot.IsPlaying;
        _latchedPlaying = !displayedPlaying;
        _toggleLatched = true;
        _lastToggleSentUtc = DateTimeOffset.UtcNow;
        PanelPlayPauseMorph.IsPlaying = _latchedPlaying;
        ArtworkHoverPlayIcon.IsPlaying = _latchedPlaying;
        var request = _mediaSessionService.SetPlaybackAsync(_latchedPlaying);
        LatchPanelLyricPlayback(_latchedPlaying);
        SyncStandbyVisualState();
        SyncPanelGlowColor();
        UpdatePanelGlowFlow();
        await request;
    }

    private async void PlayButton_Click(object sender, RoutedEventArgs e) => await TogglePlaybackOptimisticallyAsync();
    private async void NextButton_Click(object sender, RoutedEventArgs e) => await _mediaSessionService.SkipNextAsync();
    private async void RepeatButton_Click(object sender, RoutedEventArgs e)
    {
        var source = _snapshot.SourceId;
        if (!MediaRepeatAvailability.IsQQMusic(source))
        {
            await _mediaSessionService.CycleRepeatModeAsync(source);
            return;
        }
        if (_qqModeChangePending) return;
        _qqModeChangePending = true;
        var before = _snapshot.RepeatMode;
        ShowAudioFeedback("Panel.Repeat.Changing");
        try
        {
            await _mediaSessionService.CycleRepeatModeAsync(source);
            var after = _mediaSessionService.CurrentSnapshot;
            if (!IsVisible || _isClosing || after?.SourceId != source) return;
            if (after.RepeatMode != before && after.RepeatMode != MediaRepeatMode.Unavailable)
                ShowAudioFeedback(PlaybackModeTextKey(after.RepeatMode));
            else
                ShowAudioFeedback("Panel.Repeat.QQUnconfirmed", error: true);
        }
        finally { _qqModeChangePending = false; }
    }

    private void RepeatButton_VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdatePlaybackModePolling();

    private void UpdatePlaybackModePolling()
    {
        _playbackModeTimer.IsEnabled = !_isClosing && RepeatButton.IsVisible &&
            (MediaRepeatAvailability.UsesNativeMode(_snapshot.SourceId) || SpotifyTransport.IsDesktopSource(_snapshot.SourceId));
        if (_playbackModeTimer.IsEnabled)
            _ = _mediaSessionService.RefreshPlaybackModeAsync();
    }

    private void PlaybackModeTimer_Tick(object? sender, EventArgs e) => _ = _mediaSessionService.RefreshPlaybackModeAsync();

    private async void ArtworkBorder_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            // 面板封面的点击绑定就是播放/暂停：与按钮同一条乐观路径，不能再走盲切换。
            // The panel artwork's click binding is play/pause: it shares the button's optimistic path and must
            // not fall back to a blind toggle.
            await TogglePlaybackOptimisticallyAsync();
            e.Handled = true;
        }
    }

    /// <summary>
    /// 下拉展开时只在列表为空时补载（面板刚打开、初始加载还没回来）：绝不能在下拉开着期间重设
    /// ItemsSource/SelectedItem——那会重建条目宿主，把刚弹出的下拉直接顶没（用户实测"点一下
    /// 不弹出下拉"）。列表就绪由面板每次打开时的 RefreshAudioAsync 负责，展开动作零干扰。
    /// The dropdown refreshes only when its list is still empty (the panel just opened and the initial
    /// load has not returned): never reassign ItemsSource/SelectedItem while the popup is open — that
    /// rebuilds the items host and collapses the freshly opened dropdown (user-reported "clicking does
    /// not pop the dropdown"). A populated list is guaranteed by RefreshAudioAsync on every panel open,
    /// so expanding the dropdown touches nothing.
    /// </summary>
    private async void DeviceCombo_DropDownOpened(object sender, EventArgs e)
    {
        if (DeviceCombo.Items.Count == 0)
            await RefreshAudioAsync();
    }
    private async void DeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isLoadingDevices && DeviceCombo.SelectedItem is AudioDeviceOption device)
        {
            var version = ++_deviceApplyVersion;
            await ApplyOutputDeviceAsync(device, version, TimeSpan.Zero);
        }
    }

    private void DeviceCombo_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var devices = DeviceCombo.Items.OfType<AudioDeviceOption>().ToList();
        var signedSteps = TrayWheelPolicy.GetDeviceSteps(e.Delta);
        if (devices.Count == 0 || signedSteps == 0)
            return;

        var current = DeviceCombo.SelectedItem is AudioDeviceOption selected
            ? Math.Max(0, devices.IndexOf(selected))
            : 0;
        var target = devices[WheelInput.MoveCircular(current, signedSteps, devices.Count)];
        _isLoadingDevices = true;
        try
        {
            DeviceCombo.SelectedItem = target;
        }
        finally
        {
            _isLoadingDevices = false;
        }

        var version = ++_deviceApplyVersion;
        _ = ApplyOutputDeviceAsync(target, version, DeviceWheelApplyDelay);
        e.Handled = true;
    }

    private Task ApplyOutputDeviceAsync(AudioDeviceOption device, int version, TimeSpan delay) =>
        ApplyOutputDeviceCoreAsync(device, version, delay);

    /// <summary>鼠标正按住音量滑块（拖动中）：拖动期间的 ValueChanged 不逐格下发，落点仍由松手路径统一应用。
    /// Mouse is holding the volume slider (dragging): ValueChanged stays passive so per-tick changes do not spam
    /// the mixer; the release path applies the landing value as before.</summary>
    private bool _isVolumeMouseAdjusting;

    private void VolumeSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        _isVolumeMouseAdjusting = true;

    private async void VolumeSlider_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_isVolumeMouseAdjusting)
            return;
        _isVolumeMouseAdjusting = false;
        if (!_isClosing && Mouse.LeftButton == MouseButtonState.Released)
            await QueueVolumeApplyAsync((int)Math.Round(VolumeSlider.Value), TimeSpan.Zero);
        else
            ApplyVolumeToUi();
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // 鼠标（拖动/点选/滚轮）各有自己的下发路径，程序化回写被 _isLoadingDevices 挡住；
        // 能走到这里的改动来自键盘，与滚轮同一去抖节奏下发，百分号文本即时跟手。
        // Mouse paths (drag / click-to-point / wheel) apply on their own and programmatic writes are gated by
        // _isLoadingDevices; what reaches here comes from the keyboard, debounced like the wheel, with the
        // percentage text following immediately.
        if (VolumeText is null || _isApplyingAudioUi || _isLoadingDevices || _currentVolume is null)
            return;

        var value = (int)Math.Round(e.NewValue);
        VolumeText.Text = $"{value}%";
        if (_isVolumeMouseAdjusting)
            return;
        _ = QueueVolumeApplyAsync(value, VolumeWheelApplyDelay);
    }

    private async void VolumeSlider_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isVolumeMouseAdjusting || _currentVolume is null)
            return;
        _isVolumeMouseAdjusting = false;
        var value = (int)Math.Round(VolumeSlider.Value);
        VolumeText.Text = $"{value}%";
        await QueueVolumeApplyAsync(value, TimeSpan.Zero);
    }

    private void VolumeSlider_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_currentVolume is null)
            return;

        var steps = TrayWheelPolicy.GetVolumeSteps(e.Delta);
        if (steps == 0)
            return;
        var value = Math.Clamp((int)Math.Round(VolumeSlider.Value) + steps * 2, 0, 100);
        _isApplyingAudioUi = true;
        try { VolumeSlider.Value = value; VolumeText.Text = $"{value}%"; }
        finally { _isApplyingAudioUi = false; }
        _ = QueueVolumeApplyAsync(value, VolumeWheelApplyDelay);
        e.Handled = true;
    }

    private Task QueueVolumeApplyAsync(int value, TimeSpan delay) => QueueVolumeCoreAsync(value, delay);

    /// <summary>把当前应用音量快照落到控件上：滑块可用性/数值、百分比文本与静音图标字形。
    /// Applies the current application-volume snapshot to the controls: slider availability/value, the
    /// percentage text, and the mute glyph.</summary>
    private void ApplyVolumeToUi()
    {
        _isApplyingAudioUi = true;
        try
        {
            VolumeSlider.IsEnabled = _currentVolume is not null;
            VolumeUnavailableText.ToolTip = null;
            MuteIconButton.IsEnabled = _currentVolume is not null;
            VolumeAvailableControls.Visibility = _currentVolume is not null ? Visibility.Visible : Visibility.Collapsed;
            VolumeUnavailableText.Visibility = _currentVolume is not null ? Visibility.Collapsed : Visibility.Visible;
            VolumeSlider.Value = _currentVolume?.VolumePercent ?? 0;
            VolumeText.Text = _currentVolume is null ? Translations.Get("Panel.Volume.Unavailable") : $"{_currentVolume.VolumePercent}%";
            var speakerSymbol = _currentVolume is { IsMuted: true } ? SymbolRegular.SpeakerMute20 : SymbolRegular.Speaker220;
            MuteIcon.Symbol = speakerSymbol;
            if (AudioTriggerIcon is not null)
                AudioTriggerIcon.Symbol = speakerSymbol;
            if (AudioPopoverButton is not null)
                AudioPopoverButton.ToolTip = _currentVolume is null
                    ? Translations.Get("Panel.FullPanel.Volume")
                    : $"{Translations.Get("Panel.FullPanel.Volume")} · {_currentVolume.VolumePercent}%";
        }
        finally { _isApplyingAudioUi = false; }
    }

    private void AudioPopoverButton_Click(object sender, RoutedEventArgs e)
    {
        if (AudioFlyoutPopup is null) return;
        AudioFlyoutPopup.IsOpen = !AudioFlyoutPopup.IsOpen;
        if (AudioFlyoutPopup.IsOpen && DeviceCombo.Items.Count == 0)
            _ = RefreshAudioAsync();
        e.Handled = true;
    }

    private void HeroSection_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        RefreshHeroDeckLayout();

    private void RefreshHeroDeckLayout()
    {
        if (HeroDeck is null || MediaInfoSection is null || MediaControlsSection is null || MediaTextPanel is null)
            return;

        var infoVisible = MediaInfoSection.Visibility == Visibility.Visible;
        var controlsVisible = MediaControlsSection.Visibility == Visibility.Visible;
        var dockVisible = TransportButtons.Visibility == Visibility.Visible || AudioControlsSection.Visibility == Visibility.Visible;
        HeroDeck.Visibility = infoVisible || controlsVisible || dockVisible ? Visibility.Visible : Visibility.Collapsed;
        ApplyPanelDensity();
    }

    /// <summary>
    /// 齿轮图标 = 打开设备下拉：它看上去可点（用户反馈"点了没反应"），现在它的行为与
    /// 用户预期一致——展开旁边的设备选择框。
    /// The gear icon looked clickable but did nothing (user-reported); it now matches expectations —
    /// expanding the device dropdown beside it.
    /// </summary>
    private void DeviceIconButton_Click(object sender, RoutedEventArgs e)
    {
        DeviceCombo.IsDropDownOpen = true;
    }

    /// <summary>
    /// 扬声器图标 = 静音切换：对当前媒体来源的进程下发 SetMute，然后重读快照落 UI——
    /// 不信任本地翻转值（系统策略可能改写会话状态）。滑块数值照旧显示真实音量。
    /// The speaker icon toggles mute: it sends SetMute for the current media source's process and re-reads
    /// the snapshot to update the UI — the local flip is never trusted (system policy may override session
    /// state). The slider keeps showing the real volume.
    /// </summary>
    private async void MuteIconButton_Click(object sender, RoutedEventArgs e) => await ToggleMuteAsync();

    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (_isClosing || KeepsPanelOpen)
            return;

        DeactivatingForClose?.Invoke(this, EventArgs.Empty);
        RequestClose();
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        try { await HandlePanelShortcutAsync(e); }
        catch (Exception exception)
        {
            Debug.WriteLine($"[TaskbarFullPanelWindow] Keyboard command failed: {exception}");
        }
    }

    /// <summary>标记窗口已进入关闭流程，覆盖所有外部关闭入口。 / Marks the window as closing for every external close path.</summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _isClosing = true;
        base.OnClosing(e);
        if (e.Cancel)
            _isClosing = false;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _displayMonitorService.MonitorsChanged -= PanelMonitorsChanged;
        if (AudioFlyoutPopup is not null) AudioFlyoutPopup.IsOpen = false;
        DisposePanelLyrics();
        DisposePanelInteractions();
        DisposePanelPreferences();
        StopTrackPresentationTransitions();
        _deviceApplyVersion++;
        _volumeApplyVersion++;
        _timer.Stop();
        _playbackModeTimer.Stop();
        _playbackModeTimer.Tick -= PlaybackModeTimer_Tick;
        RepeatButton.IsVisibleChanged -= RepeatButton_VisibilityChanged;
        StopPanelVisuals();
        StopPanelGlowFlowForClose();
        _mediaSessionService.SnapshotChanged -= OnSnapshotChanged;
        _qqMusicFavorite.StateChanged -= OnFavoriteStateChanged;
        SettingsManager.TaskbarExperienceSettingsChanged -= OnTaskbarExperienceSettingsChanged;
        Translations.LanguageChanged -= OnLanguageChanged;
        Closed -= OnClosed;
    }

    private void OnFavoriteStateChanged(object? sender, QQMusicFavoriteState state) =>
        ApplyFavoriteState(state);

    /// <summary>
    /// 点击后立即绘制请求的红心状态，账号读回后落定或恢复。
    /// Draw the requested heart on click, then settle or restore it after account readback.
    /// </summary>
    private void ApplyFavoriteState(QQMusicFavoriteState state)
    {
        _lastFavoriteState = state;
        FavoriteButton.Visibility = state.IsVisible && _snapshot.IsConnected ? Visibility.Visible : Visibility.Collapsed;
        FavoriteButton.IsEnabled = state.CanToggle;
        FavoriteButton.Opacity = state.IsBusy && !state.PendingLiked.HasValue ? 0.7 : 1;

        if ((state.PendingLiked ?? state.Liked) == true)
        {
            FavoriteIcon.Foreground = new SolidColorBrush(_activeColorField.HeartActive);
            FavoriteIcon.Fill = new SolidColorBrush(_activeColorField.HeartActive);
            FavoriteIcon.Opacity = 1.0;
            FavoriteGlowEffect.Color = _activeColorField.HeartActive;
            FavoriteGlowEffect.Opacity = _activeColorField.IsLightSurface ? 0.24 : 0.50;
        }
        else
        {
            FavoriteIcon.Foreground = new SolidColorBrush(_activeColorField.DockInk);
            FavoriteIcon.Fill = Brushes.Transparent;
            FavoriteIcon.Opacity = 0.84;
            FavoriteGlowEffect.Opacity = 0.0;
        }

        FavoriteButton.ToolTip = BuildFavoriteTooltip(state);
    }

    private QQMusicFavoriteState? _lastFavoriteState;

    /// <summary>
    /// 红心提示语：Ready 相位带出识别到的曲目（写操作前给用户过目"这颗心点到哪了"），其余相位各自说明
    /// 该做什么。语言切换后由 OnLanguageChanged 重算——提示语是代码拼的，绑定不会自己刷新它。
    /// The heart tooltip: the Ready phase carries the resolved track (so the user sees where the heart is about to land before a
    /// write), and every other phase says what to do next. A language change recomposes it in OnLanguageChanged — the tooltip is
    /// built in code and no binding refreshes it.
    /// </summary>
    private string BuildFavoriteTooltip(QQMusicFavoriteState state) => state.Phase switch
    {
        _ when state.AwaitingClientConfirmation => Translations.Get("Panel.FullPanel.Favorite.QQConfirmation"),
        _ when state.PendingLiked.HasValue => Translations.Get("Panel.FullPanel.Favorite.QQSyncing"),
        QQMusicFavoritePhase.Ready when state.WriteUnconfirmed => Translations.Get("Panel.FullPanel.Favorite.QQWriteUnconfirmed"),
        QQMusicFavoritePhase.ClientUnavailable => Translations.Format("Panel.FullPanel.Favorite.ClientUnavailable", state.ClientName),
        QQMusicFavoritePhase.SpotifySetup => Translations.Get("Panel.FullPanel.Favorite.SpotifySetup"),
        QQMusicFavoritePhase.Resolving when state.ClientName.Length > 0 =>
            Translations.Format("Panel.FullPanel.Favorite.ClientResolving", state.ClientName),
        QQMusicFavoritePhase.Ready when state.ClientName.Length > 0 =>
            $"{state.ClientName} · {Translations.Get(state.Liked == true ? "Panel.FullPanel.Favorite.Unlike" : "Panel.FullPanel.Favorite.Like")} · {state.MatchedTitle}",
        QQMusicFavoritePhase.Ready when !string.IsNullOrEmpty(state.MatchedTitle) => string.Format(
            CultureInfo.CurrentCulture,
            "{0} · {1}",
            Translations.Get(state.Liked == true ? "Panel.FullPanel.Favorite.Unlike" : "Panel.FullPanel.Favorite.Like"),
            Translations.Format("Panel.FullPanel.Favorite.Matched", $"{state.MatchedTitle} — {state.MatchedArtist}")),
        QQMusicFavoritePhase.Ready => Translations.Get(state.Liked == true ? "Panel.FullPanel.Favorite.Unlike" : "Panel.FullPanel.Favorite.Like"),
        QQMusicFavoritePhase.Resolving => Translations.Get("Panel.FullPanel.Favorite.Resolving"),
        QQMusicFavoritePhase.NoMatch => Translations.Get("Panel.FullPanel.Favorite.NoMatch"),
        QQMusicFavoritePhase.LoginExpired => Translations.Get("Panel.FullPanel.Favorite.LoginExpired"),
        QQMusicFavoritePhase.Unconfigured => Translations.Get("Panel.FullPanel.Favorite.Unconfigured"),
        QQMusicFavoritePhase.Error => Translations.Get("Panel.FullPanel.Favorite.Error"),
        _ => Translations.Get("Panel.FullPanel.Favorite.Unconfigured")
    };

    private async void FavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_lastFavoriteState is { } displayed)
                await _qqMusicFavorite.ToggleLikeAsync(displayed);
        }
        catch (Exception ex)
        {
            // async void 事件处理器的兜底：ToggleLikeAsync 内部已把失败塌缩进状态机，这里只挡住
            // 未预期异常不让它打断应用。
            // The async-void handler's backstop: ToggleLikeAsync already collapses failures into the state machine; this only
            // stops an unexpected exception from taking down the app.
            AppLogService.Current?.Info("QQMusicLike", $"红心点击异常 / heart click error: {ex.Message}");
        }
    }
}
