using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Services.QQMusic;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace AFMediaBar.Views.Windows;

/// <summary>
/// QQ 音乐风格的独立桌面悬浮音乐卡片窗口：竖版塑形通透玻璃机身、实时专辑色场（带蓝噪去色带）、
/// 大封面唱片展示、三行滚动歌词、可拖拽进度缝、真红心收藏、滚轮音量胶囊、置顶图钉、位置记忆与多屏专注飞卡入口。
/// Standalone QQ-Music-inspired floating desktop music card: portrait sculpted glass vessel, living album color field
/// with blue-noise anti-banding, large rounded cover art, 3-line rolling synced lyrics, seekable progress slit, real
/// favorite heart, wheel volume pill, topmost pinning, remembered screen placement, and multi-monitor Focus flight launch.
/// </summary>
public partial class DesktopMusicCardWindow : LayeredGlassWindow
{
    private readonly MediaSessionService _mediaSessionService;
    private readonly AudioInteractionService _audioInteractionService;
    private readonly QQMusicFavoriteService _qqMusicFavorite;
    private readonly LyricLinePresenter _lyricPresenter = new();
    private readonly DispatcherTimer _tickTimer;
    private readonly DispatcherTimer _volumePillHideTimer;

    private MediaSnapshot _snapshot = MediaSnapshot.Disconnected;
    private QQMusicFavoriteState? _lastFavoriteState;
    private ImageSource? _paletteArtwork;
    private bool _hasPalette;
    private PanelColorFieldPolicy.ColorFieldPalette _activeColorField =
        PanelColorFieldPolicy.BuildFromColor(Color.FromRgb(0x28, 0x36, 0x52), null, isLightCover: false, isChromatic: true);

    private LyricLine? _activeLyricLine;
    private double? _prevLyricSeekSeconds;
    private double? _nextLyricSeekSeconds;
    private bool _isSeeking;
    private bool _updatingSlider;
    private bool _updatingLyricsToggle;
    private bool _isClosing;
    private bool _settingsUpdateInFlight;
    private double _ambientPhase;
    private long _lastAmbientFrameTicks;
    private bool _ambientSubscribed;

    /// <summary>
    /// 创建独立桌面悬浮音乐卡片并订阅当前媒体会话、收藏服务与设置变化。
    /// Creates the standalone desktop music card window and binds live media, favorite, and settings feeds.
    /// </summary>
    /// <param name="mediaSessionService">全局媒体会话服务。 / Global media session service.</param>
    /// <param name="audioInteractionService">当前播放源音量控制服务。 / Active media volume interaction service.</param>
    /// <param name="appearanceService">窗口外观管理服务。 / Window appearance service.</param>
    /// <param name="qqMusicFavorite">跨播放器红心收藏服务。 / Cross-player favorite service.</param>
    public DesktopMusicCardWindow(
        MediaSessionService mediaSessionService,
        AudioInteractionService audioInteractionService,
        WindowAppearanceService appearanceService,
        QQMusicFavoriteService qqMusicFavorite)
    {
        InitializeComponent();

        _mediaSessionService = mediaSessionService;
        _audioInteractionService = audioInteractionService;
        _qqMusicFavorite = qqMusicFavorite;

        appearanceService.AttachCustomRoundedSurface(this);

        _tickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _tickTimer.Tick += TickTimer_Tick;

        _volumePillHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1250) };
        _volumePillHideTimer.Tick += (_, _) =>
        {
            _volumePillHideTimer.Stop();
            HideVolumeFeedbackPill();
        };

        _mediaSessionService.SnapshotChanged += OnSnapshotChanged;
        _qqMusicFavorite.StateChanged += OnFavoriteStateChanged;
        SettingsManager.DesktopCardSettingsChanged += OnDesktopCardSettingsChanged;
        Translations.LanguageChanged += OnLanguageChanged;
        Loaded += OnLoaded;
        Closed += OnClosed;

        ApplyDesktopCardSettings(SettingsManager.Current.DesktopCard, reposition: true);
        ApplySnapshot(_mediaSessionService.CurrentSnapshot ?? MediaSnapshot.Disconnected);
        ApplyFavoriteState(_qqMusicFavorite.CurrentState);
        ApplyColorFieldAppearance(animate: false);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_isClosing) return;
        UpdateCardClip();
        EnsurePlacementOnVisibleWorkArea();
        _tickTimer.Start();
        SyncAmbientMotionSubscription();
        PlayEntranceMotion();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _isClosing = true;
        _tickTimer.Stop();
        _volumePillHideTimer.Stop();
        StopAmbientMotion();

        _mediaSessionService.SnapshotChanged -= OnSnapshotChanged;
        _qqMusicFavorite.StateChanged -= OnFavoriteStateChanged;
        SettingsManager.DesktopCardSettingsChanged -= OnDesktopCardSettingsChanged;
        Translations.LanguageChanged -= OnLanguageChanged;
    }

    private void PlayEntranceMotion()
    {
        if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
            return;

        CardRoot.Opacity = 0;
        CardScale.ScaleX = 0.94;
        CardScale.ScaleY = 0.94;
        CardTranslate.Y = 12;

        var duration = TimeSpan.FromMilliseconds(260);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        CardRoot.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, 1, duration) { EasingFunction = ease });
        CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1, duration) { EasingFunction = ease });
        CardTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, duration) { EasingFunction = ease });
    }

    private void SyncAmbientMotionSubscription()
    {
        bool shouldRun = !_isClosing && IsVisible && _snapshot.IsConnected && _snapshot.IsPlaying &&
            SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        if (shouldRun == _ambientSubscribed)
            return;

        if (shouldRun)
        {
            _lastAmbientFrameTicks = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnAmbientRendering;
            _ambientSubscribed = true;
        }
        else
        {
            StopAmbientMotion();
        }
    }

    private void StopAmbientMotion()
    {
        if (!_ambientSubscribed) return;
        CompositionTarget.Rendering -= OnAmbientRendering;
        _ambientSubscribed = false;
    }

    private void OnAmbientRendering(object? sender, EventArgs e)
    {
        if (_isClosing || !IsVisible)
        {
            StopAmbientMotion();
            return;
        }

        long now = Stopwatch.GetTimestamp();
        double dt = Math.Clamp(Stopwatch.GetElapsedTime(_lastAmbientFrameTicks, now).TotalSeconds, 0.0, 0.1);
        _lastAmbientFrameTicks = now;
        _ambientPhase += dt;

        // Gentle Rothko aurora breathing across the 3 portrait light orbs
        ColorOrb1Shift.X = Math.Sin(_ambientPhase * 0.27) * 18.0;
        ColorOrb1Shift.Y = Math.Cos(_ambientPhase * 0.21) * 14.0;
        ColorOrb2Shift.X = Math.Cos(_ambientPhase * 0.23 + 1.1) * 20.0;
        ColorOrb2Shift.Y = Math.Sin(_ambientPhase * 0.19 + 0.6) * 16.0;
        ColorOrb3Shift.X = Math.Sin(_ambientPhase * 0.18 + 2.3) * 14.0;
        ColorOrb3Shift.Y = Math.Cos(_ambientPhase * 0.25 + 1.7) * 14.0;

        if (_snapshot.Artwork is null && StandbySleeveVisual is not null)
            StandbySleeveVisual.SheenAngle = (_ambientPhase * 18.0) % 360.0;
    }

    private void OnDesktopCardSettingsChanged(object? sender, EventArgs e)
    {
        if (_isClosing || _settingsUpdateInFlight) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing || _settingsUpdateInFlight) return;
            ApplyDesktopCardSettings(SettingsManager.Current.DesktopCard, reposition: false);
        });
    }

    /// <summary>
    /// 同步桌面卡片配置（置顶状态、同步歌词显隐与停放坐标）。
    /// Synchronizes desktop card settings (topmost pin, lyrics visibility, and screen placement).
    /// </summary>
    /// <param name="settings">目标卡片设置。 / Target desktop card settings.</param>
    /// <param name="reposition">是否根据配置重新定位窗口。 / Whether to reposition the window from settings.</param>
    public void ApplyDesktopCardSettings(DesktopCardSettings settings, bool reposition = false)
    {
        if (_isClosing) return;

        Topmost = settings.Topmost;
        UpdatePinVisual(settings.Topmost);

        _updatingLyricsToggle = true;
        try
        {
            LyricsToggleButton.IsChecked = settings.LyricsVisible;
            LyricsStageHost.Visibility = settings.LyricsVisible ? Visibility.Visible : Visibility.Collapsed;
            UpdateLyricsToggleTooltip(settings.LyricsVisible);
        }
        finally
        {
            _updatingLyricsToggle = false;
        }

        if (reposition)
        {
            if (settings.Left is { } savedLeft && settings.Top is { } savedTop)
            {
                Left = savedLeft;
                Top = savedTop;
            }
            else
            {
                var work = SystemParameters.WorkArea;
                Left = work.Right - Width - 26;
                Top = Math.Max(work.Top + 24, work.Bottom - 548);
            }
            EnsurePlacementOnVisibleWorkArea();
        }
    }

    private void EnsurePlacementOnVisibleWorkArea()
    {
        double cardW = ActualWidth > 0 ? ActualWidth : Width;
        double cardH = ActualHeight > 0 ? ActualHeight : 534;
        double vx = SystemParameters.VirtualScreenLeft;
        double vy = SystemParameters.VirtualScreenTop;
        double vw = SystemParameters.VirtualScreenWidth;
        double vh = SystemParameters.VirtualScreenHeight;

        if (!double.IsFinite(Left) || !double.IsFinite(Top) ||
            Left + cardW < vx + 40 || Left > vx + vw - 40 ||
            Top + cardH < vy + 40 || Top > vy + vh - 40)
        {
            var work = SystemParameters.WorkArea;
            Left = work.Right - cardW - 26;
            Top = Math.Max(work.Top + 24, work.Bottom - cardH - 22);
        }
    }

    private void OnSnapshotChanged(object? sender, MediaSnapshot snapshot)
    {
        if (_isClosing) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ApplySnapshot(snapshot));
            return;
        }
        ApplySnapshot(snapshot);
    }

    private void ApplySnapshot(MediaSnapshot snapshot)
    {
        if (_isClosing) return;
        _snapshot = snapshot;

        bool connected = snapshot.IsConnected;
        bool playing = connected && snapshot.IsPlaying;

        SourceNameText.Text = connected && !string.IsNullOrWhiteSpace(snapshot.SourceName)
            ? snapshot.SourceName
            : "Melos";
        SourceStatusDot.Opacity = playing ? 0.92 : (connected ? 0.56 : 0.34);

        TitleText.Text = connected && !string.IsNullOrWhiteSpace(snapshot.Title)
            ? snapshot.Title
            : Translations.Get("Panel.FullPanel.NoMedia");
        ArtistText.Text = connected && !string.IsNullOrWhiteSpace(snapshot.Artist)
            ? snapshot.Artist
            : (connected ? string.Empty : Translations.Get("Panel.FullPanel.StandbyHint"));

        bool hasCover = connected && snapshot.Artwork is not null;
        ArtworkImage.Source = hasCover ? snapshot.Artwork : null;
        ArtworkImage.Visibility = hasCover ? Visibility.Visible : Visibility.Collapsed;
        ArtworkPlaceholder.Visibility = hasCover ? Visibility.Collapsed : Visibility.Visible;
        if (StandbySleeveVisual is not null)
        {
            StandbySleeveVisual.IsConnected = connected;
            StandbySleeveVisual.IsPlaying = playing;
            StandbySleeveVisual.HighContrastMode = SystemParameters.HighContrast;
            StandbySleeveVisual.TonearmEngagement = playing ? 1.0 : (connected ? 0.35 : 0.0);
        }

        PlayPauseIcon.IsPlaying = playing;
        ArtworkHoverPlayIcon.IsPlaying = playing;
        PlayButton.IsEnabled = connected && snapshot.CanPlayPause;
        PreviousButton.IsEnabled = connected && snapshot.CanSkipPrevious;
        NextButton.IsEnabled = connected && snapshot.CanSkipNext;
        RepeatButton.IsEnabled = connected && snapshot.CanChangeRepeat;
        UpdateRepeatVisual(snapshot.RepeatMode);

        ProgressSlider.IsEnabled = connected && snapshot.CanSeek && snapshot.Duration > 0.5;
        UpdateTimingAndLyrics(forceLyricUpdate: true);
        ApplyFavoriteState(_qqMusicFavorite.CurrentState);
        ApplyColorFieldAppearance(animate: _hasPalette && IsVisible);
        SyncAmbientMotionSubscription();
    }

    private void TickTimer_Tick(object? sender, EventArgs e)
    {
        if (_isClosing || !IsVisible) return;
        UpdateTimingAndLyrics(forceLyricUpdate: false);
    }

    private double ResolveLivePositionSeconds()
    {
        if (!_snapshot.IsConnected) return 0;
        double position = _snapshot.Position;
        if (_snapshot.IsPlaying && _snapshot.TimelineUpdatedAt > DateTimeOffset.MinValue)
        {
            double elapsed = (DateTimeOffset.UtcNow - _snapshot.TimelineUpdatedAt).TotalSeconds;
            if (elapsed > 0 && elapsed < 120)
                position += elapsed * (_snapshot.PlaybackRate > 0 ? _snapshot.PlaybackRate : 1.0);
        }
        return _snapshot.Duration > 0
            ? Math.Clamp(position, 0, _snapshot.Duration)
            : Math.Max(0, position);
    }

    private void UpdateTimingAndLyrics(bool forceLyricUpdate)
    {
        double duration = Math.Max(0, _snapshot.Duration);
        double position = _isSeeking
            ? ProgressSlider.Value * duration
            : ResolveLivePositionSeconds();

        PositionText.Text = FormatClock(position);
        DurationText.Text = FormatClock(duration);

        if (!_isSeeking)
        {
            _updatingSlider = true;
            try
            {
                ProgressSlider.Value = duration > 0.1 ? Math.Clamp(position / duration, 0, 1) : 0;
            }
            finally
            {
                _updatingSlider = false;
            }
        }

        if (LyricsStageHost.Visibility != Visibility.Visible)
            return;

        var document = _snapshot.Lyrics?.Document;
        var update = _lyricPresenter.Update(_snapshot.Lyrics, position);
        var currentLine = string.IsNullOrWhiteSpace(update.Text) ? null : update.CurrentLine;

        if (!forceLyricUpdate && !update.Changed && ReferenceEquals(currentLine, _activeLyricLine))
            return;

        bool animateRoll = !forceLyricUpdate && currentLine is not null && !ReferenceEquals(currentLine, _activeLyricLine) &&
            SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

        _activeLyricLine = currentLine;

        if (!_snapshot.IsConnected)
        {
            PrevLyricText.Text = string.Empty;
            PrevLyricButton.Visibility = Visibility.Hidden;
            CurrentLyricText.Text = Translations.Get("DesktopCard.LyricsStandby");
            NextLyricText.Text = string.Empty;
            NextLyricButton.Visibility = Visibility.Hidden;
            _prevLyricSeekSeconds = null;
            _nextLyricSeekSeconds = null;
            return;
        }

        if (document is not { Lines.Count: > 0 })
        {
            PrevLyricText.Text = string.Empty;
            PrevLyricButton.Visibility = Visibility.Hidden;
            CurrentLyricText.Text = Translations.Get("Panel.FullPanel.LyricsEmpty");
            NextLyricText.Text = string.Empty;
            NextLyricButton.Visibility = Visibility.Hidden;
            _prevLyricSeekSeconds = null;
            _nextLyricSeekSeconds = null;
            return;
        }

        var (prev, next) = ResolveNeighborLines(document, currentLine, position);
        PrevLyricText.Text = prev?.Text ?? string.Empty;
        PrevLyricButton.Visibility = prev is not null ? Visibility.Visible : Visibility.Hidden;
        PrevLyricButton.IsEnabled = _snapshot.CanSeek && prev is not null;
        _prevLyricSeekSeconds = _snapshot.CanSeek ? prev?.Start : null;

        CurrentLyricText.Text = currentLine?.Text ?? next?.Text ?? Translations.Get("Panel.FullPanel.LyricsEmpty");

        NextLyricText.Text = next?.Text ?? string.Empty;
        NextLyricButton.Visibility = next is not null ? Visibility.Visible : Visibility.Hidden;
        NextLyricButton.IsEnabled = _snapshot.CanSeek && next is not null;
        _nextLyricSeekSeconds = _snapshot.CanSeek ? next?.Start : null;

        if (animateRoll)
        {
            var dur = TimeSpan.FromMilliseconds(320);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            LyricGlideShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, dur) { EasingFunction = ease });
            CurrentLyricScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.95, 1.0, dur) { EasingFunction = ease });
            CurrentLyricScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.95, 1.0, dur) { EasingFunction = ease });
        }
    }

    private static (LyricLine? Prev, LyricLine? Next) ResolveNeighborLines(LyricDocument document, LyricLine? current, double position)
    {
        var lines = document.Lines;
        int currentIndex = -1;
        if (current is not null)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                if (ReferenceEquals(lines[i], current))
                {
                    currentIndex = i;
                    break;
                }
            }
        }

        LyricLine? prev = null;
        LyricLine? next = null;
        if (currentIndex >= 0)
        {
            for (int i = currentIndex - 1; i >= 0; i--)
            {
                if (!string.IsNullOrWhiteSpace(lines[i].Text)) { prev = lines[i]; break; }
            }
            for (int i = currentIndex + 1; i < lines.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(lines[i].Text)) { next = lines[i]; break; }
            }
        }
        else
        {
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].Start >= position && !string.IsNullOrWhiteSpace(lines[i].Text))
                {
                    next = lines[i];
                    break;
                }
            }
        }
        return (prev, next);
    }

    private void ApplyColorFieldAppearance(bool animate)
    {
        bool coverChanged = !_hasPalette || !ReferenceEquals(_paletteArtwork, _snapshot.Artwork);
        if (!coverChanged)
            return;

        _paletteArtwork = _snapshot.Artwork;
        _hasPalette = true;

        var palette = PanelArtworkPalettePolicy.Resolve(_snapshot.Artwork);
        var extracted = _snapshot.Artwork is not null
            ? CapsuleGlowPolicy.ExtractArtworkProgressColors(_snapshot.Artwork)
            : null;
        Color primary = extracted?.Primary ?? palette.Accent;
        Color secondary = extracted?.Secondary ?? Mix(palette.Accent, palette.Highlight, 0.45);
        var field = PanelColorFieldPolicy.Resolve(_snapshot.Artwork, primary, secondary, followArtwork: true, useAlbumLights: true);
        _activeColorField = field;

        TimeSpan duration = animate && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast
            ? TimeSpan.FromMilliseconds(520)
            : TimeSpan.Zero;

        AnimateColor(ColorFieldGradStart, GradientStop.ColorProperty, field.FieldStart, duration);
        AnimateColor(ColorFieldGradMid, GradientStop.ColorProperty, field.FieldMid, duration);
        AnimateColor(ColorFieldGradEnd, GradientStop.ColorProperty, field.FieldEnd, duration);

        ApplyOrbStops(ColorOrb1Brush, field.AccentHighlight ?? field.Orb1Core, field.IsLightSurface ? (byte)0xB0 : (byte)0xA2, duration);
        ApplyOrbStops(ColorOrb2Brush, field.Orb2Core, field.IsLightSurface ? (byte)0x84 : (byte)0xAE, duration);
        ApplyOrbStops(ColorOrb3Brush, field.ShadowUndertone ?? field.Orb3Core, field.IsLightSurface ? (byte)0x7A : (byte)0x98, duration);

        var sheenColor = Mix(field.Orb1Core, field.CardTopSheen, 0.45);
        AnimateColor(CardTopSheenStop0, GradientStop.ColorProperty, Alpha(sheenColor, field.IsLightSurface ? (byte)0x5A : (byte)0x38), duration);
        AnimateColor(CardTopSheenStop1, GradientStop.ColorProperty, Alpha(sheenColor, field.IsLightSurface ? (byte)0x20 : (byte)0x14), duration);

        if (ColorFieldDitherGrain is not null)
        {
            if (SystemParameters.HighContrast)
            {
                ColorFieldDitherGrain.Opacity = 0;
            }
            else
            {
                ColorFieldDitherGrain.Fill = field.IsLightSurface ? BlueNoiseDitherBrush.LightSurface : BlueNoiseDitherBrush.DarkSurface;
                ColorFieldDitherGrain.Opacity = field.IsLightSurface ? 0.018 : 0.032;
            }
        }

        AnimateColor(CardContourBrush, SolidColorBrush.ColorProperty, Alpha(field.OuterAura, 0x6E), duration);

        var rail = CapsuleGlowPolicy.ResolveProgressRailPalette(primary, secondary, isDarkTheme: !field.IsLightSurface, isChromatic: extracted?.IsChromatic ?? true);
        TintResourceSolid("HiFiDockInkBrush", field.DockInk);
        TintResourceSolid("HiFiDockInkStrongBrush", field.DockInkStrong);
        TintResourceSolid("HiFiDockHoverBrush", field.DockHover);
        TintResourceSolid("HiFiDockDividerBrush", field.DockBorder);
        TintResourceSolid("HiFiContextLyricBrush", field.LyricContext);
        TintResourceSolid("HiFiWhisperPillBgBrush", field.IsLightSurface ? Color.FromArgb(0x46, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x16, 0xF0, 0xF5, 0xFF));
        TintResourceSolid("HiFiWhisperPillBorderBrush", field.IsLightSurface ? Color.FromArgb(0x22, 0x18, 0x16, 0x14) : Color.FromArgb(0x1F, 0xE6, 0xEE, 0xFA));
        TintResourceSolid("CardVolumePillBgBrush", field.IsLightSurface ? Color.FromArgb(0xDC, 0xFA, 0xFA, 0xFC) : Color.FromArgb(0xD8, 0x14, 0x18, 0x22));
        TintResourceSolid("CardVolumePillBorderBrush", field.IsLightSurface ? Color.FromArgb(0x26, 0x18, 0x16, 0x14) : Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));
        TintResourceSolid("CardCoverRimBrush", field.IsLightSurface ? Color.FromArgb(0x36, 0x18, 0x16, 0x14) : Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));

        TintResourceGradient("HiFiPlayOrbFillBrush", [field.OrbButtonStart, field.OrbButtonEnd]);
        TintResourceGradient("HiFiPlayOrbBorderBrush", field.IsLightSurface
            ? [Color.FromArgb(0x72, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x1A, 0x18, 0x16, 0x14), Color.FromArgb(0x14, 0x18, 0x16, 0x14)]
            : [field.OrbButtonBorder, Alpha(field.OrbButtonBorder, (byte)(field.OrbButtonBorder.A / 3)), Alpha(field.OrbButtonBorder, 0x06)]);
        TintResourceSolid("HiFiPlayOrbInkBrush", field.OrbButtonInk);

        TintResourceGradient("HiFiProgressTrackBrush", [rail.TrackStart, rail.TrackStart, rail.TrackEnd]);
        TintResourceGradient("HiFiProgressFill", [Alpha(rail.Tail, 0xEE), Alpha(rail.Body, 0xF8), Alpha(rail.Tip, 0xFF)]);
        TintResourceGradient("HiFiProgressRimBrush", [rail.RimStart, rail.RimEnd]);
        TintResourceGradient("HiFiProgressGlowBrush", [rail.GlowStart, rail.GlowEnd]);
        TintResourceGradient("HiFiProgressWideGlowBrush", [Alpha(rail.Tail, 0x24), Alpha(rail.Tip, 0x48)]);
        TintResourceGradient("HiFiProgressTipSheenBrush", [Alpha(rail.TipSheen, 0), rail.TipSheen]);
        TintResourceSolid("HiFiProgressGlow", rail.Tip);
        TintResourceGradient("HiFiThumbFill", [Mix(palette.Highlight, Colors.White, 0.45), Colors.White]);
        TintResourceSolid("HiFiThumbGlow", palette.Accent);

        var bevelPearl = Mix(field.LyricPeak, Colors.White, 0.52);
        AnimateColor(CardInnerRimTop, GradientStop.ColorProperty, field.IsLightSurface ? Color.FromArgb(0x78, 0xFF, 0xFF, 0xFF) : Alpha(bevelPearl, 0x34), duration);
        AnimateColor(CardInnerRimMid, GradientStop.ColorProperty, field.IsLightSurface ? Color.FromArgb(0x1E, 0x18, 0x16, 0x14) : Alpha(bevelPearl, 0x14), duration);
        AnimateColor(CardInnerRimBottom, GradientStop.ColorProperty, field.IsLightSurface ? Color.FromArgb(0x14, 0x18, 0x16, 0x14) : Alpha(bevelPearl, 0x0A), duration);

        if (_lastFavoriteState is { } fav)
            ApplyFavoriteState(fav);
    }

    private void ApplyOrbStops(RadialGradientBrush brush, Color core, byte peakAlpha, TimeSpan duration)
    {
        double[] weights = [1.0, 0.78, 0.44, 0.14, 0.0];
        for (int i = 0; i < Math.Min(brush.GradientStops.Count, weights.Length); i++)
        {
            byte a = (byte)Math.Clamp(Math.Round(peakAlpha * weights[i]), 0, 255);
            AnimateColor(brush.GradientStops[i], GradientStop.ColorProperty, Alpha(core, a), duration);
        }
    }

    private void TintResourceSolid(string key, Color color)
    {
        if (Resources[key] is SolidColorBrush brush && !brush.IsFrozen)
            brush.Color = color;
        else
            Resources[key] = new SolidColorBrush(color);
    }

    private void TintResourceGradient(string key, Color[] colors)
    {
        if (Resources[key] is LinearGradientBrush lg && !lg.IsFrozen && lg.GradientStops.Count == colors.Length)
        {
            for (int i = 0; i < colors.Length; i++)
                lg.GradientStops[i].Color = colors[i];
            return;
        }

        var stops = new GradientStopCollection(colors.Length);
        for (int i = 0; i < colors.Length; i++)
        {
            double offset = colors.Length == 1 ? 0 : i / (double)(colors.Length - 1);
            stops.Add(new GradientStop(colors[i], offset));
        }
        Resources[key] = new LinearGradientBrush(stops, new Point(0, 0.5), new Point(1, 0.5));
    }

    private static void AnimateColor(Animatable target, DependencyProperty property, Color to, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            target.BeginAnimation(property, null);
            target.SetValue(property, to);
            return;
        }
        target.BeginAnimation(property, new ColorAnimation(to, duration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private static Color Alpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Clamp(Math.Round(a.R + (b.R - a.R) * t), 0, 255),
        (byte)Math.Clamp(Math.Round(a.G + (b.G - a.G) * t), 0, 255),
        (byte)Math.Clamp(Math.Round(a.B + (b.B - a.B) * t), 0, 255));

    private void UpdatePinVisual(bool topmost)
    {
        PinIcon.Symbol = topmost ? SymbolRegular.Pin20 : SymbolRegular.PinOff20;
        PinActiveDot.Visibility = topmost ? Visibility.Visible : Visibility.Collapsed;
        PinButton.SetResourceReference(ToolTipProperty, topmost ? "Loc.DesktopCard.Unpin" : "Loc.DesktopCard.Pin");
    }

    private void UpdateLyricsToggleTooltip(bool visible)
    {
        LyricsToggleButton.SetResourceReference(ToolTipProperty, visible ? "Loc.DesktopCard.LyricsHide" : "Loc.DesktopCard.LyricsShow");
    }

    private void UpdateRepeatVisual(MediaRepeatMode mode)
    {
        RepeatIcon.IsRepeatOne = mode == MediaRepeatMode.One;
        bool active = mode is not (MediaRepeatMode.Off or MediaRepeatMode.Unavailable);
        RepeatActiveDot.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnFavoriteStateChanged(object? sender, QQMusicFavoriteState state)
    {
        if (_isClosing) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ApplyFavoriteState(state));
            return;
        }
        ApplyFavoriteState(state);
    }

    private void ApplyFavoriteState(QQMusicFavoriteState state)
    {
        _lastFavoriteState = state;
        FavoriteButton.Visibility = state.IsVisible && _snapshot.IsConnected ? Visibility.Visible : Visibility.Collapsed;
        FavoriteButton.IsEnabled = state.CanToggle || OpensFavoriteSetup(state.Phase, _snapshot.SourceId);
        FavoriteButton.Opacity = state.IsBusy && !state.PendingLiked.HasValue ? 0.7 : 1.0;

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

        FavoriteButton.ToolTip = state.Phase == QQMusicFavoritePhase.Ready
            ? Translations.Get(state.Liked == true ? "Panel.FullPanel.Favorite.Unlike" : "Panel.FullPanel.Favorite.Like")
            : Translations.Get("Panel.FullPanel.Favorite.Unconfigured");
    }

    private static bool OpensFavoriteSetup(QQMusicFavoritePhase phase, string? sourceId) =>
        phase is QQMusicFavoritePhase.Unconfigured or QQMusicFavoritePhase.LoginExpired or QQMusicFavoritePhase.SpotifySetup
        || (phase == QQMusicFavoritePhase.ClientUnavailable && NetEaseTransport.IsSource(sourceId));

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_isClosing) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing) return;
            ApplySnapshot(_snapshot);
            if (_lastFavoriteState is { } fav)
                ApplyFavoriteState(fav);
        });
    }

    private void UpdateCardClip()
    {
        if (CardSurface.ActualWidth > 0 && CardSurface.ActualHeight > 0)
            CardClipGeometry.Rect = new Rect(0, 0, CardSurface.ActualWidth, CardSurface.ActualHeight);
    }

    private void CardSurface_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateCardClip();

    private void CardSurface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || IsInsideInteractiveControl(e.OriginalSource as DependencyObject))
            return;

        try
        {
            DragMove();
            PersistCurrentPosition();
        }
        catch (InvalidOperationException)
        {
            // Ignore transient mouse release during drag start.
        }
    }

    private void PersistCurrentPosition()
    {
        if (_isClosing || !double.IsFinite(Left) || !double.IsFinite(Top))
            return;

        _settingsUpdateInFlight = true;
        try
        {
            var current = SettingsManager.Current.DesktopCard;
            SettingsManager.SetDesktopCardSettings(current with { Left = Math.Round(Left, 1), Top = Math.Round(Top, 1) });
        }
        finally
        {
            _settingsUpdateInFlight = false;
        }
    }

    private static bool IsInsideInteractiveControl(DependencyObject? source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is ButtonBase or Slider or Thumb)
                return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        GlassControlMotion.Animate(TopActionsHost, OpacityProperty, 0.96, TimeSpan.FromMilliseconds(160), SystemParameters.ClientAreaAnimation);
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        GlassControlMotion.Animate(TopActionsHost, OpacityProperty, 0.56, TimeSpan.FromMilliseconds(220), SystemParameters.ClientAreaAnimation);
    }

    private async void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_snapshot.IsConnected || e.Delta == 0)
            return;

        e.Handled = true;
        int steps = e.Delta > 0 ? 1 : -1;
        try
        {
            var result = await _audioInteractionService.AdjustCurrentMediaVolumeDetailedAsync(steps);
            if (result.VolumePercent is { } percent)
                ShowVolumeFeedbackPill(percent);
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("DesktopCard", $"音量调节失败 / volume adjust failed: {ex.Message}");
        }
    }

    private void ShowVolumeFeedbackPill(int percent)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        VolumeFeedbackText.Text = $"{clamped}%";
        VolumeFeedbackFill.Width = 54.0 * (clamped / 100.0);
        VolumeFeedbackIcon.Symbol = clamped == 0
            ? SymbolRegular.SpeakerMute20
            : clamped < 45
                ? SymbolRegular.Speaker120
                : SymbolRegular.Speaker220;

        VolumeFeedbackPill.Visibility = Visibility.Visible;
        GlassControlMotion.Animate(VolumeFeedbackPill, OpacityProperty, 1.0, TimeSpan.FromMilliseconds(140), SystemParameters.ClientAreaAnimation);
        _volumePillHideTimer.Stop();
        _volumePillHideTimer.Start();
    }

    private void HideVolumeFeedbackPill()
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            VolumeFeedbackPill.Opacity = 0;
            VolumeFeedbackPill.Visibility = Visibility.Collapsed;
            return;
        }
        var anim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200));
        anim.Completed += (_, _) =>
        {
            if (!_volumePillHideTimer.IsEnabled)
                VolumeFeedbackPill.Visibility = Visibility.Collapsed;
        };
        VolumeFeedbackPill.BeginAnimation(OpacityProperty, anim);
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && _snapshot.IsConnected && _snapshot.CanPlayPause)
        {
            e.Handled = true;
            await _mediaSessionService.TogglePlayPauseAsync();
        }
        else if (e.Key == Key.Left && _snapshot.IsConnected && _snapshot.CanSkipPrevious)
        {
            e.Handled = true;
            await _mediaSessionService.SkipPreviousAsync();
        }
        else if (e.Key == Key.Right && _snapshot.IsConnected && _snapshot.CanSkipNext)
        {
            e.Handled = true;
            await _mediaSessionService.SkipNextAsync();
        }
    }

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        bool next = !Topmost;
        Topmost = next;
        UpdatePinVisual(next);
        _settingsUpdateInFlight = true;
        try
        {
            SettingsManager.SetDesktopCardSettings(SettingsManager.Current.DesktopCard with { Topmost = next });
        }
        finally
        {
            _settingsUpdateInFlight = false;
        }
    }

    private void FocusModeButton_Click(object sender, RoutedEventArgs e)
    {
        FocusFlightTransitionWindow.ShowTargetPickerNear(
            this,
            FocusModeButton,
            _activeColorField,
            target => FocusFlightTransitionWindow.FlyFromElement(
                this,
                CardDeck,
                _mediaSessionService,
                _activeColorField,
                startCornerRadius: 22.0,
                dismissSourceWindow: false,
                target: target));
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        PersistCurrentPosition();
        _settingsUpdateInFlight = true;
        try
        {
            SettingsManager.SetDesktopCardSettings(SettingsManager.Current.DesktopCard with { IsOpen = false });
        }
        finally
        {
            _settingsUpdateInFlight = false;
        }
        Close();
    }

    private async void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot.IsConnected && _snapshot.CanPlayPause)
            await _mediaSessionService.TogglePlayPauseAsync();
    }

    private async void PreviousButton_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot.IsConnected && _snapshot.CanSkipPrevious)
            await _mediaSessionService.SkipPreviousAsync();
    }

    private async void NextButton_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot.IsConnected && _snapshot.CanSkipNext)
            await _mediaSessionService.SkipNextAsync();
    }

    private async void RepeatButton_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot.IsConnected)
            await _mediaSessionService.CycleRepeatModeAsync(_snapshot.SourceId);
    }

    private async void FavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_lastFavoriteState is not { } state)
                return;
            if (OpensFavoriteSetup(state.Phase, _snapshot.SourceId))
            {
                Application.Current.Windows.OfType<MainWindow>().FirstOrDefault()?.OpenFavoriteSetupSettings();
                return;
            }
            await _qqMusicFavorite.ToggleLikeAsync(state);
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("DesktopCard", $"红心点击异常 / heart click error: {ex.Message}");
        }
    }

    private void LyricsToggleButton_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingLyricsToggle || _isClosing) return;
        bool visible = LyricsToggleButton.IsChecked == true;
        LyricsStageHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        UpdateLyricsToggleTooltip(visible);
        if (visible) UpdateTimingAndLyrics(forceLyricUpdate: true);

        _settingsUpdateInFlight = true;
        try
        {
            SettingsManager.SetDesktopCardSettings(SettingsManager.Current.DesktopCard with { LyricsVisible = visible });
        }
        finally
        {
            _settingsUpdateInFlight = false;
        }
    }

    private async void PrevLyricButton_Click(object sender, RoutedEventArgs e)
    {
        if (_prevLyricSeekSeconds is { } target)
            await _mediaSessionService.SeekAsync(target);
    }

    private async void NextLyricButton_Click(object sender, RoutedEventArgs e)
    {
        if (_nextLyricSeekSeconds is { } target)
            await _mediaSessionService.SeekAsync(target);
    }

    private void ArtworkPlaybackButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!ArtworkPlaybackButton.IsEnabled || !SystemParameters.ClientAreaAnimation) return;
        GlassControlMotion.Animate(ArtworkPressScale, ScaleTransform.ScaleXProperty, 0.975, TimeSpan.FromMilliseconds(90), true);
        GlassControlMotion.Animate(ArtworkPressScale, ScaleTransform.ScaleYProperty, 0.975, TimeSpan.FromMilliseconds(90), true);
    }

    private void ArtworkPlaybackButton_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        GlassControlMotion.Animate(ArtworkPressScale, ScaleTransform.ScaleXProperty, 1.0, TimeSpan.FromMilliseconds(160), SystemParameters.ClientAreaAnimation);
        GlassControlMotion.Animate(ArtworkPressScale, ScaleTransform.ScaleYProperty, 1.0, TimeSpan.FromMilliseconds(160), SystemParameters.ClientAreaAnimation);
    }

    private void ArtworkActionInputChanged(object sender, RoutedEventArgs e)
    {
        bool show = ArtworkPlaybackButton.IsEnabled && (ArtworkPlaybackButton.IsMouseOver || ArtworkPlaybackButton.IsKeyboardFocused);
        GlassControlMotion.Animate(ArtworkHoverOverlay, OpacityProperty, show ? 1.0 : 0.0, TimeSpan.FromMilliseconds(160), SystemParameters.ClientAreaAnimation);
    }

    private void ArtworkPlaybackButton_MouseLeave(object sender, MouseEventArgs e)
    {
        ArtworkPlaybackButton_PreviewMouseLeftButtonUp(sender, null!);
        ArtworkActionInputChanged(sender, e);
    }

    private void ArtworkActionStateChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        ArtworkActionInputChanged(sender, new RoutedEventArgs());

    private void ProgressSlider_MouseMove(object sender, MouseEventArgs e)
    {
        if (ProgressSlider.ActualWidth <= 1 || _snapshot.Duration <= 0.1)
            return;
        double ratio = Math.Clamp(e.GetPosition(ProgressSlider).X / ProgressSlider.ActualWidth, 0, 1);
        ProgressHoverTime.Text = FormatClock(ratio * _snapshot.Duration);

        if (e.LeftButton == MouseButtonState.Pressed && ProgressSlider.IsEnabled)
        {
            _isSeeking = true;
            _updatingSlider = true;
            try { ProgressSlider.Value = ratio; }
            finally { _updatingSlider = false; }
            PositionText.Text = FormatClock(ratio * _snapshot.Duration);
        }
    }

    private async void ProgressSlider_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!ProgressSlider.IsEnabled || _snapshot.Duration <= 0.1)
            return;

        double ratio = ProgressSlider.ActualWidth > 1
            ? Math.Clamp(e.GetPosition(ProgressSlider).X / ProgressSlider.ActualWidth, 0, 1)
            : ProgressSlider.Value;
        _isSeeking = false;
        _updatingSlider = true;
        try { ProgressSlider.Value = ratio; }
        finally { _updatingSlider = false; }
        await _mediaSessionService.SeekAsync(ratio * _snapshot.Duration);
    }

    private void ProgressSlider_LostMouseCapture(object sender, MouseEventArgs e) => _isSeeking = false;

    private async void ProgressSlider_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!ProgressSlider.IsEnabled || _snapshot.Duration <= 0.1)
            return;

        double delta = e.Key switch
        {
            Key.Left => -5.0,
            Key.Right => 5.0,
            _ => 0
        };
        if (delta == 0) return;
        e.Handled = true;
        double next = Math.Clamp(ResolveLivePositionSeconds() + delta, 0, _snapshot.Duration);
        await _mediaSessionService.SeekAsync(next);
    }

    private void ProgressSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingSlider || !ProgressSlider.IsMouseCaptureWithin)
            return;
        _isSeeking = true;
        PositionText.Text = FormatClock(e.NewValue * _snapshot.Duration);
    }

    private static string FormatClock(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0)
            seconds = 0;
        int total = (int)Math.Floor(seconds);
        int mins = total / 60;
        int secs = total % 60;
        return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", mins, secs);
    }
}
