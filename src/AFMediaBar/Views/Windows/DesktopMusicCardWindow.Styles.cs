using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Appearance;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace AFMediaBar.Views.Windows;

public partial class DesktopMusicCardWindow
{
    private static readonly SolidColorBrush SquareUnlikedFavoriteInkBrush = CreateFrozenBrush(Color.FromRgb(0xF7, 0xF9, 0xFD));
    private static readonly string[] AllResizeEdges = ["Top", "Bottom", "Left", "Right", "TopLeft", "TopRight", "BottomLeft", "BottomRight"];

    private DesktopCardStyle _activeStyle = DesktopCardStyle.PortraitVinyl;
    private double _activeScale = DesktopCardSettings.DefaultScale;
    private bool _lyricsVisible = true;
    private bool _hideArtwork;
    private (bool Preview, bool Seekable) _lyricPreview;
    private DesktopCardGeometrySpec _activeSpec = DesktopCardLayoutPolicy.Resolve(DesktopCardStyle.PortraitVinyl, DesktopCardSettings.DefaultScale, lyricsVisible: true);

    private FrameworkElement? _activeHairlineProgressHost;
    private bool _isResizing;
    private bool _resizeScaleChanged;
    private bool _wasAtDetent100;
    private FrameworkElement? _activeResizeGrip;
    private string _resizeEdge = string.Empty;
    private string _hoveredResizeEdge = string.Empty;
    private Point _resizeStartScreenDip;
    private double _resizeStartScale;
    private double _resizeAnchorLeft;
    private double _resizeAnchorRight;
    private double _resizeAnchorTop;
    private double _resizeAnchorBottom;

    private bool _resizeBadgeVisible;
    private int _resizeBadgeVersion;
    private int _resizeDetentPulseVersion;
    private int _resizeDetentFlashVersion;
    private bool _desktopDetentArmed;
    private bool _desktopDragCommitted;
    private long _lastDesktopDetentFlashTicks;
    private DispatcherTimer? _desktopHoverLeaveDebounceTimer;
    private long _lastLiveResizeCommitTicks;
    private double _pendingLiveResizeScale = double.NaN;
    private bool _resizeCursorsApplied;
    private PanelColorFieldPolicy.ColorFieldPalette? _lastOpticalResizeField;
    private DesktopCardStyle _lastOpticalResizeStyle = DesktopCardStyle.PortraitVinyl;
    private OpticalResizePalette _opticalResizePalette;
    private RadialGradientBrush? _desktopOpticalOuterSpotlight;
    private RadialGradientBrush? _desktopOpticalInnerSpotlight;
    private Brush? _desktopBadgeBorderBrush;
    private SolidColorBrush? _desktopGaugeFillBrush;
    private SolidColorBrush? _desktopDetentTickBrush;
    private int _lastDesktopBadgePercent = -1;
    private double _lastDesktopBadgeGaugeWidth = double.NaN;
    private bool? _lastDesktopBadgeAtNative;

    private bool _scaleResetSubscribed;
    private long _scaleResetStartTicks;
    private double _scaleResetStartScale;
    private double _scaleResetCenterX;
    private double _scaleResetCenterY;

    // Double-buffered zero-flash GPU resize stage state (eliminates layered SetWindowPos jump/flash on press, drag, reset & release).
    private DesktopCardResizeStageWindow? _desktopResizeStage;
    private readonly List<DesktopCardResizeStageWindow> _dismissingResizeStages = [];
    private int _desktopResizeSessionVersion;
    private bool _gpuDesktopResizeActive;
    private bool _gpuDesktopDragFrameDirty;
    private bool _gpuDesktopResizeDragSubscribed;
    private bool _gpuDesktopResizeIsCenteredReset;
    private double _gpuDesktopResizeBaseScale = DesktopCardSettings.DefaultScale;
    private double _gpuDesktopResizeTargetScale = DesktopCardSettings.DefaultScale;
    private double _gpuDesktopResizeVisualScale = DesktopCardSettings.DefaultScale;
    private double _gpuDesktopResizeEnvOriginX;
    private double _gpuDesktopResizeEnvOriginY;

    private bool IsDesktopResizeStageShowing => _desktopResizeStage is not null || _dismissingResizeStages.Count > 0;

    private DesktopCardGeometrySpec ResolveEffectiveGeometrySpec(
        DesktopCardStyle style,
        double scale,
        bool lyricsVisible,
        bool hideArtwork)
    {
        var spec = DesktopCardLayoutPolicy.Resolve(style, scale, lyricsVisible, hideArtwork);
        if (!_isAutoSecondarySession)
        {
            if (!IsLoaded || IsCardPullActive) return spec;
            var current = MonitorUtil.GetMonitor(new WindowInteropHelper(this).Handle);
            if (current.dpiX == 0 || current.dpiY == 0) return spec;
            return DesktopCardLayoutPolicy.FitToWorkArea(spec, current.workArea.Width * 96 / current.dpiX,
                current.workArea.Height * 96 / current.dpiY);
        }
        if (_autoSecondaryMonitor is { } monitor)
            return DesktopCardLayoutPolicy.FitToWorkArea(spec,
                monitor.WorkArea.Width * 96 / (monitor.DpiX == 0 ? 96 : monitor.DpiX),
                monitor.WorkArea.Height * 96 / (monitor.DpiY == 0 ? 96 : monitor.DpiY));
        return _autoSecondaryWorkAreaDip is { } work
            ? DesktopCardLayoutPolicy.FitToWorkArea(spec, work.Width, work.Height)
            : spec;
    }

    private void ApplyStyleAndScaleGeometry(DesktopCardStyle style, double scale, bool lyricsVisible, bool hideArtwork, bool reposition)
    {
        style = Enum.IsDefined(style) ? style : DesktopCardStyle.PortraitVinyl;
        scale = double.IsFinite(scale)
            ? Math.Clamp(scale, DesktopCardSettings.MinimumScale, DesktopCardSettings.MaximumScale)
            : DesktopCardSettings.DefaultScale;

        bool styleChanged = _activeStyle != style;
        bool geometryChanged = styleChanged || _lyricsVisible != lyricsVisible || _hideArtwork != hideArtwork;
        _activeStyle = style;
        _activeScale = scale;
        _lyricsVisible = lyricsVisible;
        _hideArtwork = hideArtwork;

        var spec = ResolveEffectiveGeometrySpec(style, scale, lyricsVisible, hideArtwork);
        _activeSpec = spec;

        // Toggle active visual stage (strictly 1 visible at a time -> zero cross-stage overlap)
        SyncTurntableHost(style);
        FlagshipWidescreenStage.Visibility = UsesWideStage ? Visibility.Visible : Visibility.Collapsed;
        PortraitVinylStage.Visibility = style == DesktopCardStyle.PortraitVinyl ? Visibility.Visible : Visibility.Collapsed;
        MinimalLyricBarStage.Visibility = style == DesktopCardStyle.MinimalLyricBar ? Visibility.Visible : Visibility.Collapsed;
        SquareSleeveStage.Visibility = style == DesktopCardStyle.SquareSleeve ? Visibility.Visible : Visibility.Collapsed;
        if (style != DesktopCardStyle.SquareSleeve)
        {
            _squareHoverVersion++;
            SquareHoverTransportHost.IsHitTestVisible = false;
            SquareHoverOverlay.BeginAnimation(OpacityProperty, null);
            SquareHoverOverlay.Opacity = 0.0;
            SquareHoverOverlay.Visibility = Visibility.Collapsed;
        }

        // 方封样式底角与顶缘固定叠加深色渐晕，浅色墨水在亮白封面下同样清晰可读；其余样式自适应主题前景色。
        // SquareSleeve renders dark edge vignettes, so keep its 8 whisper resize indicators and active rim crisp light ink.
        SyncResizeIndicatorBrushes(style);
        if (styleChanged) UpdateUtilityActions(IsMouseOver, animate: false);

        // Hide-artwork adaptation per style (SquareSleeve always preserves its full-bleed cover).
        if (geometryChanged)
            ArrangeWideLayout();

        ArtworkStageHost.Visibility = hideArtwork ? Visibility.Collapsed : Visibility.Visible;
        TrackHeaderGrid.Margin = hideArtwork ? new Thickness(24, 4, 20, 2) : new Thickness(24, 11, 20, 2);

        BarArtworkColumn.Width = hideArtwork ? new GridLength(0) : new GridLength(72);
        BarArtworkBorder.Visibility = hideArtwork ? Visibility.Collapsed : Visibility.Visible;
        BarLyricTextStack.Margin = hideArtwork ? new Thickness(18, 0, 10, 2) : new Thickness(4, 0, 10, 2);

        // Lyrics container visibility inside styles that collapse/swap when lyrics are off
        LyricsStageHost.Visibility = lyricsVisible ? Visibility.Visible : Visibility.Collapsed;
        WideLyricsStageHost.Visibility = lyricsVisible ? Visibility.Visible : Visibility.Collapsed;
        WideEditorialShowcase.Visibility = lyricsVisible ? Visibility.Collapsed : Visibility.Visible;
        WideJacketCaptionScrim.Visibility = WideJacketTitleStack.Visibility =
            lyricsVisible && !IsLandscape ? Visibility.Visible : Visibility.Collapsed;

        // Apply crisp vessel dimensions, scale, corner radius, and shadow margins
        CardRoot.Margin = new Thickness(spec.ShadowMarginHorizontal, spec.ShadowMarginTop, spec.ShadowMarginHorizontal, spec.ShadowMarginBottom);
        CardDeck.Width = spec.BaseWidth;
        CardDeck.Height = spec.BaseHeight;
        CardSizeScale.ScaleX = spec.ScaleFactor;
        CardSizeScale.ScaleY = spec.ScaleFactor;

        double r = spec.CornerRadius;
        CardSurface.CornerRadius = new CornerRadius(r);
        CardInnerRim.CornerRadius = new CornerRadius(r);
        ResizeActiveRimGlow.CornerRadius = new CornerRadius(r);
        ResizeOpticalOuterHalo.CornerRadius = new CornerRadius(r);
        ResizeOpticalInnerEdge.CornerRadius = new CornerRadius(r);
        ResizeDetentFlashRim.CornerRadius = new CornerRadius(r);
        SyncDesktopResizeCornerArcs(r);
        EnsureDesktopResizeCursors();
        CardClipGeometry.Rect = new Rect(0, 0, spec.BaseWidth, spec.BaseHeight);
        CardClipGeometry.RadiusX = r;
        CardClipGeometry.RadiusY = r;

        ShadowLayer0.CornerRadius = new CornerRadius(r + 0.5);
        ShadowLayer1.CornerRadius = new CornerRadius(r + 1.5);
        ShadowLayer2.CornerRadius = new CornerRadius(r + 3.0);
        ShadowLayer3.CornerRadius = new CornerRadius(r + 5.0);
        ShadowLayer4.CornerRadius = new CornerRadius(r + 7.0);
        ShadowLayer5.CornerRadius = new CornerRadius(r + 9.0);

        CardContourCore.CornerRadius = new CornerRadius(r + 1.5);
        CardContourRing1.CornerRadius = new CornerRadius(r + 3.5);
        CardContourRing2.CornerRadius = new CornerRadius(r + 6.0);
        CardContourRing3.CornerRadius = new CornerRadius(r + 9.0);

        // Anchor the 3 breathing color-field orbs proportionally to the active vessel aspect ratio
        ArrangeStyleOrbs(spec.BaseWidth, spec.BaseHeight);
        AnchorVolumeFeedbackPill(style, hideArtwork);
        if (geometryChanged)
        {
            FinishSleeveTransition();
            SyncDesktopMelody();
        }
        AnchorResizeScaleBadge(style, hideArtwork);
        SyncResizeGaugeHomeTick();

        // Measure the old HWND before changing WPF dimensions. Left/Top can still use the previous DPI.
        var handle = new WindowInteropHelper(this).Handle;
        System.Drawing.Point? anchor = null;
        if (!reposition && !_isAutoSecondarySession && geometryChanged && IsLoaded &&
            handle != IntPtr.Zero && NativeMethods.GetWindowRect(handle, out var old))
        {
            var monitor = MonitorUtil.GetMonitor(handle);
            anchor = DesktopCardPlacementPolicy.Reflow(
                System.Drawing.Rectangle.FromLTRB(old.Left, old.Top, old.Right, old.Bottom),
                spec.WindowWidth, spec.WindowHeight, ToWorkArea(monitor));
        }

        Width = spec.WindowWidth;
        Height = spec.WindowHeight;
        if (anchor is { } point)
        {
            NativeMethods.SetWindowPos(handle, 0, point.X, point.Y, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            EnsurePlacementOnVisibleWorkArea();
        }

        ApplyWidescreenDrumRestPose();
        SyncStyleSwitcherVisuals();
        if (geometryChanged)
            SyncAmbientMotionSubscription();
    }

    private bool IsLandscape => _activeStyle == DesktopCardStyle.LandscapeVinyl;
    private bool UsesWideStage => IsLandscape || _activeStyle == DesktopCardStyle.FlagshipWidescreen;
    private bool ShowsRecord => IsLandscape && !_hideArtwork && _snapshot.IsConnected;

    private void ArrangeWideLayout()
    {
        bool compact = IsLandscape;
        WideArtworkColumn.Width = new GridLength(_hideArtwork ? 0 : compact ? 190 : 236);
        WideArtworkStageHost.Visibility = _hideArtwork ? Visibility.Collapsed : Visibility.Visible;
        WideArtworkStageHost.Margin = compact ? new Thickness(47, 44, 61, 44) : new Thickness(0);
        WideArtworkStageHost.Clip = compact ? new EllipseGeometry(new Point(41, 41), 41, 41) : null;
        LandscapeRecord.Visibility = LandscapeHardware.Visibility =
            compact && !_hideArtwork ? Visibility.Visible : Visibility.Collapsed;
        WideStandbySleeve.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        WideArtworkPlaceholder.Visibility = compact || _snapshot.Artwork is not null ? Visibility.Collapsed : Visibility.Visible;
        WideArtworkHoverOverlay.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        WideSourceScrim.Visibility = WideSourceNameText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        WideCompactTrackHeader.Visibility = !compact && _hideArtwork && _lyricsVisible ? Visibility.Visible : Visibility.Collapsed;
        LandscapeCredits.Visibility = compact && _lyricsVisible ? Visibility.Visible : Visibility.Collapsed;
        WideHeaderRow.Height = new GridLength(compact && _lyricsVisible ? 59 : 34);
        WideDeckRow.Height = new GridLength(compact ? 59 : 58);
        WideTopActionsHost.VerticalAlignment = compact ? VerticalAlignment.Top : VerticalAlignment.Center;
        WideTopActionsHost.Margin = compact ? new Thickness(0, 10, 10, 0) : new Thickness(0, 6, 12, 0);
        WideLyricViewport.Margin = compact ? new Thickness(14, 0, 18, 0) : new Thickness(22, 0, 20, 0);
        WideDeck.Margin = compact ? new Thickness(14, 0, 18, 9) : new Thickness(20, 0, 18, 12);
        WideCurrentLyricText.FontSize = compact ? 15.5 : 19;
        WideCurrentLyricText.FontWeight = compact ? FontWeights.Medium : FontWeights.SemiBold;
        WideCurrentSubText.FontSize = 12;
        WideShowcaseTitle.FontSize = compact ? 17 : 20;
        WideShowcaseTitle.TextWrapping = compact ? TextWrapping.NoWrap : TextWrapping.Wrap;
        WideShowcaseArtist.Margin = new Thickness(0, compact ? 2 : 6, 0, 0);
        SyncLandscapeRecord(animate: false);
    }

    private bool? _recordPlaying;
    private void SyncLandscapeRecord(bool animate)
    {
        bool playing = ShowsRecord && _snapshot.IsPlaying;
        if (_recordPlaying == playing && animate) return;
        bool glide = animate && IsVisible && DesktopMotion.UseDecorativeEffects && ShowsRecord;
        bool coast = _recordPlaying == true && !playing && glide && _ambientSubscribed;
        _recordPlaying = playing;
        LandscapePlatter.IsPlaying = playing;
        // Lift the stylus first on pause. Let the disc coast on its own bearing.
        GlassControlMotion.Cancel(RecordSpin, RotateTransform.AngleProperty);
        if (!ShowsRecord) RecordSpin.Angle = 0;
        else if (coast)
            GlassControlMotion.Animate(RecordSpin, RotateTransform.AngleProperty, RecordSpin.Angle + 3.6,
                TimeSpan.FromMilliseconds(540), true, easing: EaseOutCubic);
        GlassControlMotion.Animate(RecordArm, RotateTransform.AngleProperty, playing ? 0 : -20,
            TimeSpan.FromMilliseconds(playing ? 570 : 385), glide);
    }

    private void ArrangeStyleOrbs(double w, double h)
    {
        double maxDim = Math.Max(w, h);
        double minDim = Math.Min(w, h);

        ColorOrb1.Width = ColorOrb1.Height = Math.Max(180, maxDim * 0.68);
        Canvas.SetLeft(ColorOrb1, w * 0.52 - ColorOrb1.Width * 0.5);
        Canvas.SetTop(ColorOrb1, -ColorOrb1.Height * 0.32);

        ColorOrb2.Width = ColorOrb2.Height = Math.Max(200, maxDim * 0.72);
        Canvas.SetLeft(ColorOrb2, w * 0.24 - ColorOrb2.Width * 0.5);
        Canvas.SetTop(ColorOrb2, h * 0.58 - ColorOrb2.Height * 0.5);

        ColorOrb3.Width = ColorOrb3.Height = Math.Max(160, Math.Max(minDim * 1.15, maxDim * 0.52));
        Canvas.SetLeft(ColorOrb3, w * 0.84 - ColorOrb3.Width * 0.5);
        Canvas.SetTop(ColorOrb3, h * 0.72 - ColorOrb3.Height * 0.5);
    }

    private UIElement? _volumeSlot;

    private void AnchorVolumeFeedbackPill(DesktopCardStyle style, bool hideArtwork)
    {
        // Reserve the same line as the label. Never cover the artwork centre, transport or seek target.
        var (slot, left, top) = style switch
        {
            DesktopCardStyle.LandscapeVinyl => ((UIElement)LandscapeArtist, hideArtwork ? 14 : 204, _lyricsVisible ? 36 : 13),
            DesktopCardStyle.FlagshipWidescreen when hideArtwork => (WideCompactTrackHeader, 22, 12),
            DesktopCardStyle.FlagshipWidescreen => (WideSourceNameText, 14, 9),
            DesktopCardStyle.MinimalLyricBar => (BarLyricTextStack, hideArtwork ? 18 : 76, 27),
            DesktopCardStyle.SquareSleeve => (SquareSourceNameText, 14, 13),
            _ => (SourceNameText, 20, 13)
        };
        if (_volumeSlot != slot)
        {
            _volumeSlot?.BeginAnimation(OpacityProperty, null);
            _volumeSlot = slot;
            if (_volumePillHideTimer.IsEnabled)
                slot.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.Zero));
        }

        VolumeFeedbackPill.Margin = new Thickness(left, top, 0, 0);
        bool overArt = style == DesktopCardStyle.SquareSleeve ||
                       (style == DesktopCardStyle.FlagshipWidescreen && !hideArtwork);
        void SetInk(FrameworkElement element, DependencyProperty property)
        {
            if (overArt) element.SetValue(property, Brushes.White);
            else element.SetResourceReference(property, "HiFiDockInkStrongBrush");
        }
        SetInk(VolumeFeedbackIcon, ForegroundProperty);
        SetInk(VolumeFeedbackText, ForegroundProperty);
        SetInk(VolumeFeedbackFill, Border.BackgroundProperty);
        SetInk(VolumeFeedbackTrack, Border.BackgroundProperty);
    }

    private bool ApplyLyricFadeMasks()
    {
        bool drumEnabled = SettingsManager.Current.FullPanelPresentation.LyricDrumEnabled &&
                           !SystemParameters.HighContrast &&
                           DesktopMotion.UseTransitions;
        var seekMask = drumEnabled && _snapshot.CanSeek && LyricsFadeHost is not null
            ? (Brush)Resources["CardSeekLyricFade"]
            : null;
        if (WideLyricsStageHost is not null)
        {
            var desiredWideMask = drumEnabled && !IsLandscape ? seekMask ?? _wideLyricsCylinderFadeMask : null;
            if (!ReferenceEquals(WideLyricsStageHost.OpacityMask, desiredWideMask))
                WideLyricsStageHost.OpacityMask = desiredWideMask;
        }
        if (LyricsFadeHost is not null)
        {
            var desiredPortraitMask = drumEnabled ? seekMask ?? _portraitLyricsCylinderFadeMask : null;
            if (!ReferenceEquals(LyricsFadeHost.OpacityMask, desiredPortraitMask))
                LyricsFadeHost.OpacityMask = desiredPortraitMask;
        }

        return drumEnabled;
    }

    private void ApplyWidescreenDrumRestPose()
    {
        bool drumEnabled = ApplyLyricFadeMasks();
        double strength = drumEnabled ? 1.0 : 0.0;

        var prevPose = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.PreviousRestAngleDegrees, strength, allowBlur: false);
        var nextPose = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.NextRestAngleDegrees, strength, allowBlur: false);

        WidePrevDrumScale.ScaleX = prevPose.ScaleX;
        WidePrevDrumScale.ScaleY = prevPose.ScaleY;
        WidePrevDrumShift.X = prevPose.OffsetX;

        WideNextDrumScale.ScaleX = nextPose.ScaleX;
        WideNextDrumScale.ScaleY = nextPose.ScaleY;
        WideNextDrumShift.X = nextPose.OffsetX;

        PortraitPrevDrumScale.ScaleX = prevPose.ScaleX;
        PortraitPrevDrumScale.ScaleY = prevPose.ScaleY;
        PortraitNextDrumScale.ScaleX = nextPose.ScaleX;
        PortraitNextDrumScale.ScaleY = nextPose.ScaleY;

        if (!drumEnabled)
        {
            CurrentLyricScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            CurrentLyricScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            CurrentLyricScale.ScaleX = 1.0;
            CurrentLyricScale.ScaleY = 1.0;
            CurrentSubLyricShift.BeginAnimation(TranslateTransform.YProperty, null);
            CurrentSubLyricShift.Y = 0.0;

            WideActiveLyricScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            WideActiveLyricScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            WideActiveLyricScale.ScaleX = 1.0;
            WideActiveLyricScale.ScaleY = 1.0;
            WideCurrentSubShift.BeginAnimation(TranslateTransform.YProperty, null);
            WideCurrentSubShift.Y = 0.0;
        }
    }

    private void SyncStandbyContrast(bool highContrast)
    {
        _desktopMelody?.SetHighContrastMode(highContrast);
        StandbySleeveVisual.HighContrastMode = highContrast;
        WideStandbySleeve.HighContrastMode = highContrast;
        SquareStandbySleeve.HighContrastMode = highContrast;
        BarArtworkPlaceholder.BorderBrush = VinylPlaceholder.RimBrush(dark: true, highContrast, hasArtwork: false);
        BarStandbySleeve.ApplyAppearance(highContrast);
    }

    private void SyncMultiStyleSnapshot(MediaSnapshot snapshot, bool connected, bool playing, bool hasCover, string sourceName, string title, string artist)
    {
        // Widescreen
        WideSourceNameText.Text = sourceName;
        WideSourceNameText.Opacity = playing ? 1.0 : (connected ? 0.92 : 0.82);
        WideTitleText.Text = title;
        WideArtistText.Text = artist;
        WideCompactTrackHeader.Text = string.IsNullOrWhiteSpace(artist) ? title : $"{title} · {artist}";
        WideShowcaseTitle.Text = title;
        WideShowcaseArtist.Text = artist;
        WideArtworkImage.Source = hasCover ? snapshot.Artwork : null;
        WideArtworkImage.Visibility = hasCover ? Visibility.Visible : Visibility.Collapsed;
        WideArtworkPlaceholder.Visibility = IsLandscape || hasCover ? Visibility.Collapsed : Visibility.Visible;
        if (WideStandbySleeve is not null)
        {
            WideStandbySleeve.IsConnected = connected;
            WideStandbySleeve.IsPlaying = playing;
            WideStandbySleeve.TonearmEngagement = playing ? 1.0 : (connected ? 0.35 : 0.0);
        }
        WidePlayPauseIcon.IsPlaying = playing;
        WideArtworkHoverIcon.IsPlaying = playing;
        WidePlayButton.IsEnabled = connected && snapshot.CanPlayPause;
        WideArtworkPlaybackButton.IsEnabled = WidePlayButton.IsEnabled;
        WidePrevButton.IsEnabled = connected && snapshot.CanSkipPrevious;
        WideNextButton.IsEnabled = connected && snapshot.CanSkipNext;
        WideRepeatButton.IsEnabled = connected && CanRepeat(snapshot);
        WideRepeatButton.Visibility = connected && !CanRepeat(snapshot) && MediaRepeatAvailability.ShouldHideWhenUnavailable(snapshot.SourceId)
            ? Visibility.Collapsed : Visibility.Visible;
        WideProgressSlider.IsEnabled = CanSeekProgress(snapshot, hairline: false);

        // Minimal Lyric Bar
        BarArtworkImage.Source = hasCover ? snapshot.Artwork : null;
        BarArtworkImage.Visibility = hasCover ? Visibility.Visible : Visibility.Collapsed;
        BarArtworkPlaceholder.Visibility = hasCover ? Visibility.Collapsed : Visibility.Visible;
        if (!hasCover)
            SyncStandbyContrast(SystemParameters.HighContrast);
        BarPlayPauseIcon.IsPlaying = playing;
        BarArtworkHoverIcon.IsPlaying = playing;
        BarPlayButton.IsEnabled = connected && snapshot.CanPlayPause;
        BarArtworkPlaybackButton.IsEnabled = BarPlayButton.IsEnabled;
        BarPrevButton.IsEnabled = connected && snapshot.CanSkipPrevious;
        BarNextButton.IsEnabled = connected && snapshot.CanSkipNext;

        // Square Sleeve
        SquareSourceNameText.Text = sourceName;
        SquareSourceNameText.Opacity = playing ? 1.0 : (connected ? 0.92 : 0.82);
        SquareTitleText.Text = title;
        SquareArtistText.Text = artist;
        SquareArtworkImage.Source = hasCover ? snapshot.Artwork : null;
        SquareArtworkImage.Visibility = hasCover ? Visibility.Visible : Visibility.Collapsed;
        SquareArtworkPlaceholder.Visibility = hasCover ? Visibility.Collapsed : Visibility.Visible;
        if (SquareStandbySleeve is not null)
        {
            SquareStandbySleeve.IsConnected = connected;
            SquareStandbySleeve.IsPlaying = playing;
            SquareStandbySleeve.TonearmEngagement = playing ? 1.0 : (connected ? 0.35 : 0.0);
        }
        SquarePlayPauseIcon.IsPlaying = playing;
        SquarePlayButton.IsEnabled = connected && snapshot.CanPlayPause;
        SquarePrevButton.IsEnabled = connected && snapshot.CanSkipPrevious;
        SquareNextButton.IsEnabled = connected && snapshot.CanSkipNext;

        bool canSeek = CanSeekProgress(snapshot, hairline: true);
        BarProgressHitHost.IsEnabled = SquareProgressHitHost.IsEnabled = canSeek;
        BarProgressHitHost.Cursor = SquareProgressHitHost.Cursor = canSeek ? Cursors.Hand : null;
    }

    private void SyncMultiStyleProgress(string posText, string durText, double ratio, bool syncAllStyles)
    {
        if (syncAllStyles || _activeStyle == DesktopCardStyle.PortraitVinyl)
        {
            if (!string.Equals(PositionText.Text, posText, StringComparison.Ordinal))
                PositionText.Text = posText;
            if (!string.Equals(DurationText.Text, durText, StringComparison.Ordinal))
                DurationText.Text = durText;
            if (!_isSeeking && Math.Abs(ProgressSlider.Value - ratio) > 0.0001)
            {
                _updatingSlider = true;
                try
                {
                    ProgressSlider.Value = ratio;
                }
                finally
                {
                    _updatingSlider = false;
                }
            }
        }

        if (syncAllStyles || UsesWideStage)
        {
            if (!string.Equals(WidePositionText.Text, posText, StringComparison.Ordinal))
                WidePositionText.Text = posText;
            if (!string.Equals(WideDurationText.Text, durText, StringComparison.Ordinal))
                WideDurationText.Text = durText;
            if (!_isSeeking && Math.Abs(WideProgressSlider.Value - ratio) > 0.0001)
            {
                _updatingSlider = true;
                try
                {
                    WideProgressSlider.Value = ratio;
                }
                finally
                {
                    _updatingSlider = false;
                }
            }
        }

        if (syncAllStyles || _activeStyle == DesktopCardStyle.MinimalLyricBar)
        {
            double barTrackW = BarProgressHitHost.ActualWidth > 1 ? BarProgressHitHost.ActualWidth : 504;
            double barFillW = Math.Clamp(barTrackW * ratio, 0, barTrackW);
            if (Math.Abs(BarProgressFill.Width - barFillW) > 0.05)
                BarProgressFill.Width = barFillW;
        }

        if (syncAllStyles || _activeStyle == DesktopCardStyle.SquareSleeve)
        {
            double sqTrackW = SquareProgressHitHost.ActualWidth > 1 ? SquareProgressHitHost.ActualWidth : 242;
            double sqFillW = Math.Clamp(sqTrackW * ratio, 0, sqTrackW);
            if (Math.Abs(SquareProgressFill.Width - sqFillW) > 0.05)
                SquareProgressFill.Width = sqFillW;
        }
    }

    private void SetLyricPreviewEmphasis(bool preview)
    {
        bool seekable = _snapshot.CanSeek;
        if (_lyricPreview == (preview, seekable))
            return;
        var ink = seekable ? "CardNeighborLyricBrush" : "HiFiContextLyricBrush";
        if (_lyricPreview.Seekable != seekable)
        {
            ApplyLyricFadeMasks();
            PrevLyricText.SetResourceReference(TextBlock.ForegroundProperty, ink);
            WidePrevLyricText.SetResourceReference(TextBlock.ForegroundProperty, ink);
            WidePrevSubText.SetResourceReference(TextBlock.ForegroundProperty, ink);
            PrevLyricText.Opacity = seekable ? 0.94 : 0.46;
            WidePrevLyricText.Opacity = seekable ? 0.94 : 0.54;
            WidePrevSubText.Opacity = seekable ? 0.72 : 0.40;
        }

        // 间奏时突出即将唱的下一句，悬停仍可再增强。/ Emphasize the upcoming line during gaps, leaving room for hover.
        if (preview)
            NextLyricButton.Resources["CardSeekLyricOpacity"] = WideNextLyricButton.Resources["CardSeekLyricOpacity"] = 0.90;
        else if (_lyricPreview.Preview)
        {
            NextLyricButton.Resources.Remove("CardSeekLyricOpacity");
            WideNextLyricButton.Resources.Remove("CardSeekLyricOpacity");
        }
        _lyricPreview = (preview, seekable);

        if (preview && !seekable)
            ink = "HiFiDockInkStrongBrush";
        NextLyricText.SetResourceReference(TextBlock.ForegroundProperty, ink);
        WideNextLyricText.SetResourceReference(TextBlock.ForegroundProperty, ink);
        WideNextSubText.SetResourceReference(TextBlock.ForegroundProperty, ink);
        NextLyricText.Opacity = preview ? 1 : seekable ? 0.94 : 0.50;
        WideNextLyricText.Opacity = preview ? 1 : seekable ? 0.94 : 0.58;
        WideNextSubText.Opacity = preview ? 0.78 : seekable ? 0.72 : 0.42;
        NextLyricText.FontSize = preview ? 13 : 11.5;
        WideNextLyricText.FontSize = preview ? 16 : 12.5;
        WideNextSubText.FontSize = preview ? 12 : 10.5;
    }

    private void SyncMultiStyleLyrics(
        LyricLine? prev,
        LyricLine? current,
        LyricLine? next,
        bool animateRoll,
        string fallbackCurrent)
    {
        var languageMode = LyricLanguagePresentationPolicy.OutsideCapsule(SettingsManager.Current.LyricsLanguageMode);
        var prevView = LyricLanguagePresentationPolicy.ResolveLine(prev, languageMode);
        var curView = LyricLanguagePresentationPolicy.ResolveLine(current, languageMode);
        var nextView = LyricLanguagePresentationPolicy.ResolveLine(next, languageMode);

        // Keep an upcoming line on its seek button instead of repeating it as the current lyric.
        string activePrimary = curView.PrimaryText.Length > 0
            ? curView.PrimaryText
            : prev is not null || next is not null ? "♪" : fallbackCurrent;
        string activeSub = curView.SecondaryText;
        _hasCurrentTranslation = !string.IsNullOrWhiteSpace(activeSub);
        bool instrumental = current is null && (prev is not null || next is not null);
        CurrentLyricText.Opacity = WideCurrentLyricText.Opacity = instrumental ? 0.42 : 1;
        SetLyricPreviewEmphasis(instrumental && next is not null);

        // 1. Portrait Vinyl (now full bilingual!)
        PrevLyricText.Text = prevView.PrimaryText;
        PrevLyricButton.Visibility = !string.IsNullOrWhiteSpace(prevView.PrimaryText) ? Visibility.Visible : Visibility.Hidden;
        PrevLyricButton.IsEnabled = _snapshot.CanSeek && prev is not null;

        CurrentLyricText.Text = activePrimary;
        CurrentSubLyricText.Text = activeSub;
        CurrentSubLyricText.Visibility = !string.IsNullOrWhiteSpace(activeSub) ? Visibility.Visible : Visibility.Collapsed;

        NextLyricText.Text = nextView.PrimaryText;
        NextLyricButton.Visibility = !string.IsNullOrWhiteSpace(nextView.PrimaryText) ? Visibility.Visible : Visibility.Hidden;
        NextLyricButton.IsEnabled = _snapshot.CanSeek && next is not null;

        // 2. Flagship Widescreen (3-row bilingual 3D optical cylinder!)
        WidePrevLyricText.Text = prevView.PrimaryText;
        WidePrevSubText.Text = prevView.SecondaryText;
        WidePrevSubText.Visibility = !string.IsNullOrWhiteSpace(prevView.SecondaryText) ? Visibility.Visible : Visibility.Collapsed;
        WidePrevLyricButton.Visibility = !IsLandscape && !string.IsNullOrWhiteSpace(prevView.PrimaryText) ? Visibility.Visible : Visibility.Collapsed;
        WidePrevLyricButton.IsEnabled = _snapshot.CanSeek && prev is not null;

        WideCurrentLyricText.Text = activePrimary;
        // With one lyric row the translation takes priority, otherwise show the next phrase.
        string supportingLine = IsLandscape && string.IsNullOrWhiteSpace(activeSub) && current is not null
            ? nextView.PrimaryText : activeSub;
        WideCurrentSubText.Text = supportingLine;
        WideCurrentSubText.Visibility = !string.IsNullOrWhiteSpace(supportingLine) ? Visibility.Visible : Visibility.Collapsed;

        WideNextLyricText.Text = nextView.PrimaryText;
        WideNextSubText.Text = nextView.SecondaryText;
        WideNextSubText.Visibility = !string.IsNullOrWhiteSpace(nextView.SecondaryText) ? Visibility.Visible : Visibility.Collapsed;
        WideNextLyricButton.Visibility = !IsLandscape && !string.IsNullOrWhiteSpace(nextView.PrimaryText) ? Visibility.Visible : Visibility.Collapsed;
        WideNextLyricButton.IsEnabled = _snapshot.CanSeek && next is not null;

        // 3. Minimal Lyric Bar (crisp 2-line lyric focus, falling back cleanly to Title/Artist)
        bool hasRealLyric = _snapshot.IsConnected && !string.IsNullOrWhiteSpace(curView.PrimaryText);
        if (_hasCurrentLyric != (_lyricsVisible && hasRealLyric))
        {
            _hasCurrentLyric = _lyricsVisible && hasRealLyric;
            UpdateCustomLyricInk();
        }
        if (_lyricsVisible && hasRealLyric)
        {
            BarPrimaryText.Text = activePrimary;
            string secondLine = !string.IsNullOrWhiteSpace(activeSub)
                ? activeSub
                : (!string.IsNullOrWhiteSpace(nextView.PrimaryText) ? nextView.PrimaryText : $"{_snapshot.Title} · {_snapshot.Artist}".Trim(' ', '·'));
            BarSecondaryText.Text = secondLine;
            BarSecondaryText.Visibility = !string.IsNullOrWhiteSpace(secondLine) ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            BarPrimaryText.Text = TitleText.Text;
            BarSecondaryText.Text = ArtistText.Text;
            BarSecondaryText.Visibility = !string.IsNullOrWhiteSpace(ArtistText.Text) ? Visibility.Visible : Visibility.Collapsed;
        }

        // 4. Square Sleeve (quiet single-line whisper lyric above progress bar)
        if (_lyricsVisible && hasRealLyric)
        {
            SquareLyricText.Text = activePrimary;
            SquareLyricText.Visibility = Visibility.Visible;
        }
        else
        {
            SquareLyricText.Text = string.Empty;
            SquareLyricText.Visibility = Visibility.Collapsed;
        }

        if (animateRoll)
        {
            bool drumEnabled = SettingsManager.Current.FullPanelPresentation.LyricDrumEnabled;
            int fps = DisplayRefreshRatePolicy.CurrentDesiredFrameRate;

            if (!drumEnabled)
            {
                // Crisp 1:1 flat editorial switch: 150ms subtle 4-5 DIP vertical glide, zero zoom, zero staggered follow-through.
                var flatDur = TimeSpan.FromMilliseconds(150);
                if (_activeStyle == DesktopCardStyle.PortraitVinyl)
                {
                    CurrentLyricScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    CurrentLyricScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    CurrentLyricScale.ScaleX = 1.0;
                    CurrentLyricScale.ScaleY = 1.0;
                    CurrentSubLyricShift.BeginAnimation(TranslateTransform.YProperty, null);
                    CurrentSubLyricShift.Y = 0.0;

                    var shiftAnim = new DoubleAnimation(4, 0, flatDur) { EasingFunction = EaseOutCubic };
                    Timeline.SetDesiredFrameRate(shiftAnim, fps);
                    LyricGlideShift.BeginAnimation(TranslateTransform.YProperty, shiftAnim);
                }
                else if (UsesWideStage)
                {
                    WideActiveLyricScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    WideActiveLyricScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    WideActiveLyricScale.ScaleX = 1.0;
                    WideActiveLyricScale.ScaleY = 1.0;
                    WideCurrentSubShift.BeginAnimation(TranslateTransform.YProperty, null);
                    WideCurrentSubShift.Y = 0.0;

                    var shiftAnim = new DoubleAnimation(5, 0, flatDur) { EasingFunction = EaseOutCubic };
                    Timeline.SetDesiredFrameRate(shiftAnim, fps);
                    WideLyricGlideShift.BeginAnimation(TranslateTransform.YProperty, shiftAnim);
                }
            }
            else
            {
                var dur = TimeSpan.FromMilliseconds(390);
                var subDur = TimeSpan.FromMilliseconds(340);
                var ease = EaseOutLyricRoll;

                if (_activeStyle == DesktopCardStyle.PortraitVinyl)
                {
                    var shiftAnim = new DoubleAnimation(17, 0, dur) { EasingFunction = ease };
                    var scaleAnim = new DoubleAnimation(0.92, 1.0, dur) { EasingFunction = ease };
                    Timeline.SetDesiredFrameRate(shiftAnim, fps);
                    Timeline.SetDesiredFrameRate(scaleAnim, fps);
                    LyricGlideShift.BeginAnimation(TranslateTransform.YProperty, shiftAnim);
                    CurrentLyricScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
                    CurrentLyricScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);

                    if (CurrentSubLyricText.Visibility == Visibility.Visible)
                    {
                        var subShift = new DoubleAnimation(7, 0, subDur)
                        {
                            BeginTime = TimeSpan.FromMilliseconds(30),
                            EasingFunction = ease
                        };
                        Timeline.SetDesiredFrameRate(subShift, fps);
                        CurrentSubLyricShift.BeginAnimation(TranslateTransform.YProperty, subShift);
                    }
                }
                else if (UsesWideStage)
                {
                    var shiftAnim = new DoubleAnimation(IsLandscape ? 5 : 22, 0, dur) { EasingFunction = ease };
                    var scaleAnim = new DoubleAnimation(IsLandscape ? 0.98 : 0.91, 1.0, dur) { EasingFunction = ease };
                    Timeline.SetDesiredFrameRate(shiftAnim, fps);
                    Timeline.SetDesiredFrameRate(scaleAnim, fps);
                    WideLyricGlideShift.BeginAnimation(TranslateTransform.YProperty, shiftAnim);
                    WideActiveLyricScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
                    WideActiveLyricScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);

                    if (WideCurrentSubText.Visibility == Visibility.Visible)
                    {
                        var subShift = new DoubleAnimation(IsLandscape ? 2 : 8, 0, subDur)
                        {
                            BeginTime = TimeSpan.FromMilliseconds(32),
                            EasingFunction = ease
                        };
                        Timeline.SetDesiredFrameRate(subShift, fps);
                        WideCurrentSubShift.BeginAnimation(TranslateTransform.YProperty, subShift);
                    }
                }
            }
        }
    }

    private void SyncMultiStyleFavorites(QQMusicFavoriteState state, bool liked, SolidColorBrush activeIconBrush, string tooltip)
    {
        var vis = state.IsVisible && _snapshot.IsConnected ? Visibility.Visible : Visibility.Collapsed;
        bool enabled = PlaybackFavoritePresentation.CanInvoke(state, _snapshot.SourceId);
        double op = state.IsBusy && !state.PendingLiked.HasValue ? 0.7 : 1.0;

        ApplyStyleFavorite(WideFavoriteButton, WideFavoriteIcon, alwaysLightInk: false);
        ApplyStyleFavorite(BarFavoriteButton, BarFavoriteIcon, alwaysLightInk: false);
        ApplyStyleFavorite(SquareFavoriteButton, SquareFavoriteIcon, alwaysLightInk: true);

        void ApplyStyleFavorite(Wpf.Ui.Controls.Button btn, HiFiTransportIcon icon, bool alwaysLightInk)
        {
            btn.Visibility = vis;
            btn.IsEnabled = enabled;
            btn.Opacity = op;
            PlaybackFavoritePresentation.ApplyDescription(btn, tooltip);
            // The square jacket always has a dark scrim, even with a light solid theme.
            var ink = activeIconBrush;
            if (alwaysLightInk && _activeColorField.UsesNeutralSolidInk)
                ink = Brushes.White;
            else if (alwaysLightInk && !liked)
                ink = SquareUnlikedFavoriteInkBrush;
            icon.Foreground = ink;
            icon.Fill = liked ? ink : Brushes.Transparent;
            icon.Opacity = liked ? 1.0 : 0.84;
        }
    }

    private void UpdateSquarePinOpacity() =>
        SquarePinIcon.Opacity = SquarePinIcon.Filled || SquareArtworkImage.Source is not null ? 1.0 : 0.68;

    private void SyncMultiStylePin(bool topmost)
    {
        var sym = topmost ? SymbolRegular.Pin20 : SymbolRegular.PinOff20;
        string tipKey = topmost ? "Loc.DesktopCard.Unpin" : "Loc.DesktopCard.Pin";
        const string inkKey = "HiFiDockInkStrongBrush";

        WidePinIcon.Symbol = sym;
        WidePinIcon.Filled = topmost;
        WidePinIcon.SetResourceReference(ForegroundProperty, inkKey);
        WidePinIcon.Opacity = 1;
        WidePinButton.SetResourceReference(ToolTipProperty, tipKey);

        BarPinIcon.Symbol = sym;
        BarPinIcon.Filled = topmost;
        BarPinIcon.SetResourceReference(ForegroundProperty, inkKey);
        BarPinIcon.Opacity = 1;
        BarPinButton.SetResourceReference(ToolTipProperty, tipKey);

        SquarePinIcon.Symbol = sym;
        SquarePinIcon.Filled = topmost;
        UpdateSquarePinOpacity();
        SquarePinButton.SetResourceReference(ToolTipProperty, tipKey);
    }

    private void SyncMultiStyleRepeat(MediaRepeatMode mode)
    {
        bool isOne = mode == MediaRepeatMode.One;
        bool active = mode is not (MediaRepeatMode.Off or MediaRepeatMode.Unavailable);
        WideRepeatIcon.IsRepeatOne = isOne;
        WideRepeatIcon.SetResourceReference(ForegroundProperty, active ? "HiFiDockInkStrongBrush" : "HiFiDockInkBrush");
        WideRepeatIcon.Opacity = active ? 1.0 : 0.72;
    }

    private void SyncStyleSwitcherPopoverPalette(PanelColorFieldPolicy.ColorFieldPalette field)
    {
        bool light = field.IsLightSurface;
        void Tint(string key, Color color)
        {
            if (SystemParameters.HighContrast)
            {
                color = key switch
                {
                    "CardPopoverSurfaceBrush" or "CardPopoverTileBgBrush" => SystemColors.WindowColor,
                    "CardPopoverTileActiveBgBrush" => SystemColors.HighlightColor,
                    _ => SystemColors.WindowTextColor
                };
            }
            else if (_activeColorField.UsesNeutralSolidInk)
                color = NeutralInk(color);
            TintResourceSolid(key, color);
        }
        TintResourceSolid("CardJacketLabelInk", SystemParameters.HighContrast ? SystemColors.WindowTextColor : Color.FromRgb(247,249,253));
        Tint("CardPopoverSurfaceBrush", Mix(light ? Color.FromRgb(249,248,245) : Color.FromRgb(20,21,23), field.Orb1Core, .10));
        Tint("CardPopoverBorderBrush", light ? Color.FromArgb(0x28, 0x18, 0x16, 0x14) : Color.FromArgb(0x32, 0xFF, 0xFF, 0xFF));
        Tint("CardPopoverTileBgBrush", light ? Color.FromArgb(0x10, 0x18, 0x16, 0x14) : Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
        Tint("CardPopoverTileActiveBgBrush", Alpha(Mix(field.DockInkStrong, field.Orb1Core, .54), light ? (byte)50 : (byte)76));
        Tint("CardPopoverTileActiveBorderBrush", light ? Alpha(field.DockInkStrong, 0x78) : Alpha(field.LyricPeak, 0x86));
        Tint("CardPopoverInkStrongBrush", light ? Color.FromRgb(0x18, 0x18, 0x1B) : Color.FromRgb(0xF7, 0xF9, 0xFD));
        Tint("CardPopoverInkMutedBrush", light ? Color.FromArgb(0x9E, 0x24, 0x24, 0x2A) : Color.FromArgb(0xA8, 0xC8, 0xD6, 0xEC));
        SyncStyleSwitcherVisuals();
    }

    private void SyncStyleSwitcherVisuals()
    {
        var activeBg = TryFindResource("CardPopoverTileActiveBgBrush") as Brush ?? Brushes.Transparent;
        var normalBg = TryFindResource("CardPopoverTileBgBrush") as Brush ?? Brushes.Transparent;
        var activeBorder = TryFindResource("CardPopoverTileActiveBorderBrush") as Brush ?? Brushes.Transparent;
        var strongInk = TryFindResource("CardPopoverInkStrongBrush") as Brush ?? Brushes.White;
        var mutedInk = TryFindResource("CardPopoverInkMutedBrush") as Brush ?? Brushes.Gray;

        void MarkTile(Button btn, DesktopCardStyle target)
        {
            bool selected = _activeStyle == target;
            btn.Background = selected ? activeBg : normalBg;
            btn.Foreground = selected && SystemParameters.HighContrast ? SystemColors.HighlightTextBrush : selected ? strongInk : mutedInk;
            if (selected) SelectedStyleHint.SetResourceReference(TextBlock.TextProperty, $"Loc.DesktopCard.Style.{target}.Hint");
            btn.BorderBrush = selected ? activeBorder : Brushes.Transparent;
        }
        MarkTile(PopStyleTurntable, DesktopCardStyle.Turntable);
        MarkTile(PopStyleLandscape, DesktopCardStyle.LandscapeVinyl);
        MarkTile(PopStyleWide, DesktopCardStyle.FlagshipWidescreen);
        MarkTile(PopStylePortrait, DesktopCardStyle.PortraitVinyl);
        MarkTile(PopStyleBar, DesktopCardStyle.MinimalLyricBar);
        MarkTile(PopStyleSquare, DesktopCardStyle.SquareSleeve);

        void SyncSwitch(Border track, System.Windows.Shapes.Ellipse dot, bool on)
        {
            track.Background = on ? strongInk : activeBg;
            dot.Fill = on ? TryFindResource("CardPopoverSurfaceBrush") as Brush : mutedInk;
            dot.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        }
        PopLyricsToggleButton.Foreground = PopHideArtworkToggleButton.Foreground = strongInk;
        PopLyricsToggleButton.IsChecked = _lyricsVisible;
        SyncSwitch(PopLyricsTrack, PopLyricsDot, _lyricsVisible);
        bool hideArtSupported = _activeStyle != DesktopCardStyle.SquareSleeve;
        PopHideArtworkToggleButton.IsChecked = hideArtSupported && _hideArtwork;
        PopHideArtworkToggleButton.IsEnabled = hideArtSupported;
        PopHideArtworkToggleButton.Opacity = hideArtSupported ? 1.0 : .46;
        SyncSwitch(PopHideArtworkTrack, PopHideArtworkDot, hideArtSupported && _hideArtwork);
    }

    private void StyleButton_Click(object sender, RoutedEventArgs e)
    {
        if (StyleSwitcherPopup.IsOpen)
        {
            StyleSwitcherPopup.IsOpen = false;
            return;
        }

        SyncStyleSwitcherVisuals();
        StyleSwitcherPopup.PlacementTarget = sender as UIElement ?? CardDeck;
        StyleSwitcherPopup.Placement = _activeStyle == DesktopCardStyle.MinimalLyricBar
            ? PlacementMode.Top
            : PlacementMode.Bottom;
        StyleSwitcherPopup.HorizontalOffset = _activeStyle == DesktopCardStyle.Turntable
            ? Math.Max(0, CardDeck.ActualWidth * _activeScale - 376) : -272;
        StyleSwitcherPopup.VerticalOffset = _activeStyle == DesktopCardStyle.MinimalLyricBar ? -8 : 8;
        StyleSwitcherPopup.PopupAnimation = !SystemParameters.HighContrast && DesktopMotion.UseTransitions ?
            PopupAnimation.Fade : PopupAnimation.None;
        StyleSwitcherPopup.IsOpen = true;
        Dispatcher.InvokeAsync(() =>
        {
            if (StyleSwitcherPopup.IsOpen) PopStyleTurntable.Focus();
        }, DispatcherPriority.Input);
    }

    private void StyleChoice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DesktopCardStyle chosen }) return;
        StyleSwitcherPopup.IsOpen = false;
        if (chosen == _activeStyle) return;

        CancelScaleResetAnimation();
        ApplyStyleAndScaleGeometry(chosen, _activeScale, _lyricsVisible, _hideArtwork, reposition: false);
        RefreshAccent();
        SyncAmbientMotionSubscription();
        if (_isAutoSecondarySession)
            PlaceForAutoSecondarySession(showWindow: false);
        UpdateTimingAndLyrics(forceLyricUpdate: true);

        PersistLayout(SettingsManager.Current.DesktopCard with { Style = chosen });
    }

    private void PopLyricsToggleButton_Click(object sender, RoutedEventArgs e)
    {
        bool next = !_lyricsVisible;
        _updatingLyricsToggle = true;
        try
        {
            LyricsToggleButton.IsChecked = next;
            WideLyricsToggleButton.IsChecked = next;
        }
        finally
        {
            _updatingLyricsToggle = false;
        }

        ApplyStyleAndScaleGeometry(_activeStyle, _activeScale, next, _hideArtwork, reposition: false);
        if (_isAutoSecondarySession)
            PlaceForAutoSecondarySession(showWindow: false);
        UpdateLyricsToggleTooltip(next);
        UpdateTimingAndLyrics(forceLyricUpdate: true);

        PersistLayout(SettingsManager.Current.DesktopCard with { LyricsVisible = next });
    }

    private void PopHideArtworkToggleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeStyle == DesktopCardStyle.SquareSleeve)
            return;

        bool next = !_hideArtwork;
        CancelScaleResetAnimation();
        ApplyStyleAndScaleGeometry(_activeStyle, _activeScale, _lyricsVisible, next, reposition: false);
        if (_isAutoSecondarySession)
            PlaceForAutoSecondarySession(showWindow: false);

        PersistLayout(SettingsManager.Current.DesktopCard with { HideArtwork = next });
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        RefreshDesktopResizeCursors();
        if (_secondaryDpiRefreshPending || !_isAutoSecondarySession || _isClosing) return;
        _secondaryDpiRefreshPending = true;
        Dispatcher.InvokeAsync(() =>
        {
            _secondaryDpiRefreshPending = false;
            if (!_isAutoSecondarySession || _isClosing || !IsVisible || _autoSecondaryMonitor is not { } target) return;
            var screen = MonitorUtil.GetMonitors().FirstOrDefault(m =>
                string.Equals(m.deviceId, target.DeviceId, StringComparison.OrdinalIgnoreCase));
            if (screen.workArea.Width <= 0 || screen.workArea.Height <= 0) return;
            RefreshAutoSecondaryMonitor(target with { WorkArea = screen.workArea, MonitorArea = screen.monitorArea,
                DpiX = screen.dpiX, DpiY = screen.dpiY });
        }, DispatcherPriority.Loaded);
    }

    private void EnsureDesktopResizeCursors()
    {
        if (_resizeCursorsApplied)
            return;
        RefreshDesktopResizeCursors();
    }

    private void RefreshDesktopResizeCursors()
    {
        _resizeCursorsApplied = true;
        LuxuryResizeCursorFactory.ApplyToGrips(
            this,
            ResizeGripTop,
            ResizeGripBottom,
            ResizeGripLeft,
            ResizeGripRight,
            ResizeGripTopLeft,
            ResizeGripTopRight,
            ResizeGripBottomLeft,
            ResizeGripBottomRight);
    }

    private static bool CanUseResizeTransitions() =>
        DesktopMotion.UseTransitions && !SystemParameters.HighContrast;

    private void SyncResizeIndicatorBrushes(DesktopCardStyle style) =>
        SyncDesktopResizeOpticalBrushes(style, force: true);

    private void SyncDesktopResizeOpticalBrushes(DesktopCardStyle style, bool force = false)
    {
        if (!force &&
            _lastOpticalResizeStyle == style &&
            _lastOpticalResizeField.HasValue &&
            _lastOpticalResizeField.Value == _activeColorField)
        {
            return;
        }

        _lastOpticalResizeStyle = style;
        _lastOpticalResizeField = _activeColorField;
        bool forceDarkGlass = style == DesktopCardStyle.SquareSleeve;
        var palette = OpticalResizeVisualPolicy.ResolvePalette(_activeColorField, forceDarkGlass);
        _opticalResizePalette = palette;

        ResizeActiveRimGlow.BorderBrush = OpticalResizeVisualPolicy.CreatePerimeterRimBrush(palette);
        ResizeDetentFlashRim.BorderBrush = OpticalResizeVisualPolicy.CreateTaperedFiligreeBrush(
            "TopLeft", palette.DetentFlashCore, palette.DetentFlashWing);

        _desktopOpticalOuterSpotlight = OpticalResizeVisualPolicy.CreateMutableSpotlightBrush(
            palette.OuterHaloCore, palette.SpotlightEdge, palette.OuterHaloEdge, radiusX: 0.30, radiusY: 0.36);
        _desktopOpticalInnerSpotlight = OpticalResizeVisualPolicy.CreateMutableSpotlightBrush(
            palette.SpotlightCore, palette.SpotlightMid, palette.SpotlightEdge, radiusX: 0.24, radiusY: 0.30);
        // The square sleeve has dark edges, but its scale badge still follows the selected surface.
        var badge = forceDarkGlass && _activeColorField.UsesNeutralSolidInk && _activeColorField.IsLightSurface
            ? OpticalResizeVisualPolicy.ResolvePalette(_activeColorField)
            : palette;
        _desktopBadgeBorderBrush = OpticalResizeVisualPolicy.CreatePillSpecularBorderBrush(
            badge.IsLightSurface, badge.LuminousAccent, _activeColorField.UsesNeutralSolidInk);
        _desktopGaugeFillBrush = CreateFrozenBrush(badge.GaugeFill);
        _desktopDetentTickBrush = CreateFrozenBrush(badge.DetentHomeTick);
        _lastDesktopBadgeAtNative = null;

        ResizeOpticalOuterHalo.BorderBrush = _desktopOpticalOuterSpotlight;
        ResizeOpticalInnerEdge.BorderBrush = _desktopOpticalInnerSpotlight;

        ResizeArcTopLeft.Stroke = OpticalResizeVisualPolicy.CreateTaperedFiligreeBrush("TopLeft", palette.FiligreePeak, palette.FiligreeWing);
        ResizeArcTopRight.Stroke = OpticalResizeVisualPolicy.CreateTaperedFiligreeBrush("TopRight", palette.FiligreePeak, palette.FiligreeWing);
        ResizeArcBottomLeft.Stroke = OpticalResizeVisualPolicy.CreateTaperedFiligreeBrush("BottomLeft", palette.FiligreePeak, palette.FiligreeWing);
        ResizeArcBottomRight.Stroke = OpticalResizeVisualPolicy.CreateTaperedFiligreeBrush("BottomRight", palette.FiligreePeak, palette.FiligreeWing);
        ResizeBarTop.Background = OpticalResizeVisualPolicy.CreateTaperedFiligreeBrush("Top", palette.FiligreePeak, palette.FiligreeWing);
        ResizeBarBottom.Background = OpticalResizeVisualPolicy.CreateTaperedFiligreeBrush("Bottom", palette.FiligreePeak, palette.FiligreeWing);
        ResizeBarLeft.Background = OpticalResizeVisualPolicy.CreateTaperedFiligreeBrush("Left", palette.FiligreePeak, palette.FiligreeWing);
        ResizeBarRight.Background = OpticalResizeVisualPolicy.CreateTaperedFiligreeBrush("Right", palette.FiligreePeak, palette.FiligreeWing);
    }

    private void UpdateDesktopOpticalSpotlight(MouseEventArgs? e, string edge, bool activeDrag)
    {
        SyncDesktopResizeOpticalBrushes(_activeStyle);
        if (_desktopOpticalOuterSpotlight is null || _desktopOpticalInnerSpotlight is null)
            return;

        double w = CardDeck.ActualWidth > 1 ? CardDeck.ActualWidth : _activeSpec.BaseWidth;
        double h = CardDeck.ActualHeight > 1 ? CardDeck.ActualHeight : _activeSpec.BaseHeight;
        Point localPos = e is not null ? e.GetPosition(CardDeck) : DefaultDesktopEdgePoint(edge, w, h);
        // Continuous perimeter projection prevents abrupt jumps when sweeping from an edge into a corner.
        double u = Math.Clamp(localPos.X / Math.Max(1.0, w), 0.0, 1.0);
        double v = Math.Clamp(localPos.Y / Math.Max(1.0, h), 0.0, 1.0);
        Point uv = edge switch
        {
            "Top" => new Point(u, 0.0),
            "Bottom" => new Point(u, 1.0),
            "Left" => new Point(0.0, v),
            "Right" => new Point(1.0, v),
            _ => new Point(u, v)
        };

        _desktopOpticalOuterSpotlight.Center = uv;
        _desktopOpticalOuterSpotlight.GradientOrigin = uv;
        _desktopOpticalInnerSpotlight.Center = uv;
        _desktopOpticalInnerSpotlight.GradientOrigin = uv;

        _desktopOpticalOuterSpotlight.RadiusX = activeDrag ? 0.26 : 0.17;
        _desktopOpticalOuterSpotlight.RadiusY = activeDrag ? 0.32 : 0.22;
        _desktopOpticalInnerSpotlight.RadiusX = activeDrag ? 0.21 : 0.14;
        _desktopOpticalInnerSpotlight.RadiusY = activeDrag ? 0.26 : 0.18;
    }

    private void SyncDesktopResizeCornerArcs(double cornerRadius)
    {
        double r = Math.Max(8.0, cornerRadius);
        double arcR = r - 0.75;
        double box = r + 2.0;
        double far = box - 0.75;

        ResizeArcTopLeft.Width = ResizeArcTopLeft.Height = box;
        ResizeArcTopRight.Width = ResizeArcTopRight.Height = box;
        ResizeArcBottomLeft.Width = ResizeArcBottomLeft.Height = box;
        ResizeArcBottomRight.Width = ResizeArcBottomRight.Height = box;

        ResizeArcTopLeft.Data = CreateQuarterArcGeometry(new Point(0.75, r), new Point(r, 0.75), arcR);
        ResizeArcTopRight.Data = CreateQuarterArcGeometry(new Point(2.0, 0.75), new Point(far, r), arcR);
        ResizeArcBottomLeft.Data = CreateQuarterArcGeometry(new Point(r, far), new Point(0.75, 2.0), arcR);
        ResizeArcBottomRight.Data = CreateQuarterArcGeometry(new Point(far, 2.0), new Point(2.0, far), arcR);
    }

    private static StreamGeometry CreateQuarterArcGeometry(Point start, Point end, double radius)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(start, isFilled: false, isClosed: false);
            ctx.ArcTo(end, new Size(radius, radius), 0.0, isLargeArc: false, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private static Point DefaultDesktopEdgePoint(string edge, double w, double h) => edge switch
    {
        "Top" => new Point(w * 0.5, 0),
        "Bottom" => new Point(w * 0.5, h),
        "Left" => new Point(0, h * 0.5),
        "Right" => new Point(w, h * 0.5),
        "TopLeft" => new Point(0, 0),
        "TopRight" => new Point(w, 0),
        "BottomLeft" => new Point(0, h),
        "BottomRight" => new Point(w, h),
        _ => new Point(w * 0.5, h * 0.5)
    };

    private void SetDesktopOpticalSpotlightOpacity(double outerTarget, double innerTarget, int durationMs, bool immediate = false)
    {
        bool animate = !immediate && !_isClosing && CanUseResizeTransitions();
        var dur = TimeSpan.FromMilliseconds(durationMs);
        GlassControlMotion.Animate(ResizeOpticalOuterHalo, OpacityProperty, outerTarget, dur, animate, easing: EaseOutCubic);
        GlassControlMotion.Animate(ResizeOpticalInnerEdge, OpacityProperty, innerTarget, dur, animate, easing: EaseOutCubic);
    }

    private void TriggerDesktopDetentRimFlash()
    {
        if (_isClosing || !CanUseResizeTransitions())
            return;

        long now = Stopwatch.GetTimestamp();
        if (_lastDesktopDetentFlashTicks != 0 && Stopwatch.GetElapsedTime(_lastDesktopDetentFlashTicks, now).TotalMilliseconds < 400.0)
            return;
        _lastDesktopDetentFlashTicks = now;

        SyncDesktopResizeOpticalBrushes(_activeStyle);
        int version = ++_resizeDetentFlashVersion;
        GlassControlMotion.Cancel(ResizeDetentFlashRim, OpacityProperty);
        ResizeDetentFlashRim.Opacity = 0.0;
        // Whisper-calm 0.22 crystal breath instead of a harsh 0.92 white strobe.
        GlassControlMotion.Animate(
            ResizeDetentFlashRim,
            OpacityProperty,
            0.22,
            TimeSpan.FromMilliseconds(95),
            true,
            easing: EaseOutCubic,
            completed: () =>
            {
                if (!_isClosing && _resizeDetentFlashVersion == version)
                    GlassControlMotion.Animate(ResizeDetentFlashRim, OpacityProperty, 0.0, TimeSpan.FromMilliseconds(220), true, easing: EaseOutCubic);
            });
    }

    private void AnchorResizeScaleBadge(DesktopCardStyle style, bool hideArtwork)
    {
        bool deck = style == DesktopCardStyle.Turntable;
        ResizeScaleGaugeHost.Visibility = deck ? Visibility.Collapsed : Visibility.Visible;
        ResizeScaleBadgeText.TextAlignment = deck ? TextAlignment.Center : TextAlignment.Right;
        ResizeScaleBadge.Padding = deck ? new Thickness(6, 2, 6, 2) : new Thickness(10, 4.5, 10, 4.5);
        switch (style)
        {
            case DesktopCardStyle.Turntable:
                // Outside the platter's tangent and the arm sweep, in deck coordinates.
                ResizeScaleBadge.HorizontalAlignment = HorizontalAlignment.Left;
                ResizeScaleBadge.VerticalAlignment = VerticalAlignment.Top;
                ResizeScaleBadge.Margin = new Thickness(16, 12, 0, 0);
                break;
            case DesktopCardStyle.MinimalLyricBar:
                ResizeScaleBadge.HorizontalAlignment = HorizontalAlignment.Right;
                ResizeScaleBadge.VerticalAlignment = VerticalAlignment.Center;
                ResizeScaleBadge.Margin = new Thickness(0, 0, 14, 0);
                break;
            case DesktopCardStyle.LandscapeVinyl:
            case DesktopCardStyle.FlagshipWidescreen:
                if (hideArtwork)
                {
                    ResizeScaleBadge.HorizontalAlignment = HorizontalAlignment.Center;
                    ResizeScaleBadge.VerticalAlignment = VerticalAlignment.Top;
                    ResizeScaleBadge.Margin = new Thickness(0, 38, 0, 0);
                }
                else
                {
                    // Clean upper-left corner over the album jacket: zero collision with bottom title, lyrics, or top-right icons.
                    ResizeScaleBadge.HorizontalAlignment = HorizontalAlignment.Left;
                    ResizeScaleBadge.VerticalAlignment = VerticalAlignment.Top;
                    ResizeScaleBadge.Margin = new Thickness(12, 12, 0, 0);
                }
                break;
            case DesktopCardStyle.SquareSleeve:
                ResizeScaleBadge.HorizontalAlignment = HorizontalAlignment.Center;
                ResizeScaleBadge.VerticalAlignment = VerticalAlignment.Top;
                ResizeScaleBadge.Margin = new Thickness(0, 14, 0, 0);
                break;
            default:
                // PortraitVinyl: centered gracefully near the top edge, clear of both top bar and bottom transport/lyrics toggle.
                ResizeScaleBadge.HorizontalAlignment = HorizontalAlignment.Center;
                ResizeScaleBadge.VerticalAlignment = VerticalAlignment.Top;
                ResizeScaleBadge.Margin = new Thickness(0, hideArtwork ? 38 : 52, 0, 0);
                break;
        }
    }

    private void SyncResizeGaugeHomeTick()
    {
        double homeRatio = DesktopCardResizePolicy.ComputeNativeTickRatio();
        double tickWidth = ResizeScaleHomeTick.Width > 0 ? ResizeScaleHomeTick.Width : 1.5;
        double tickLeft = Math.Round(DesktopCardResizePolicy.GaugeTrackWidth * homeRatio - tickWidth * 0.5, 2);
        ResizeScaleHomeTick.Margin = new Thickness(tickLeft, 0, 0, 0);
    }

    private (UIElement? Visual, ScaleTransform? Scale) ResolveResizeIndicator(string edge) => edge switch
    {
        "Top" => (ResizeBarTop, ResizeBarTopScale),
        "Bottom" => (ResizeBarBottom, ResizeBarBottomScale),
        "Left" => (ResizeBarLeft, ResizeBarLeftScale),
        "Right" => (ResizeBarRight, ResizeBarRightScale),
        "TopLeft" => (ResizeArcTopLeft, ResizeArcTopLeftScale),
        "TopRight" => (ResizeArcTopRight, ResizeArcTopRightScale),
        "BottomLeft" => (ResizeArcBottomLeft, ResizeArcBottomLeftScale),
        "BottomRight" => (ResizeArcBottomRight, ResizeArcBottomRightScale),
        _ => (null, null)
    };

    private void AnimateResizeIndicator(string edge, double targetOpacity, double targetScale, int durationMs, bool immediate = false)
    {
        // Keep straight edges calm and single-source: only corner arcs illuminate alongside the pointer spotlight.
        if (edge is "Top" or "Bottom" or "Left" or "Right")
            targetOpacity = 0.0;

        var (visual, scale) = ResolveResizeIndicator(edge);
        if (visual is null || scale is null)
            return;

        bool animate = !immediate && !_isClosing && CanUseResizeTransitions();
        var duration = TimeSpan.FromMilliseconds(durationMs);
        GlassControlMotion.Animate(visual, OpacityProperty, targetOpacity, duration, animate, easing: EaseOutCubic);
        GlassControlMotion.Animate(scale, ScaleTransform.ScaleXProperty, targetScale, duration, animate, easing: EaseOutCubic);
        GlassControlMotion.Animate(scale, ScaleTransform.ScaleYProperty, targetScale, duration, animate, easing: EaseOutCubic);
    }

    private void ScheduleDesktopHoverLeaveFadeOut()
    {
        if (_desktopHoverLeaveDebounceTimer is null)
        {
            _desktopHoverLeaveDebounceTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(45)
            };
            _desktopHoverLeaveDebounceTimer.Tick += DesktopHoverLeaveDebounceTimer_Tick;
        }
        _desktopHoverLeaveDebounceTimer.Stop();
        _desktopHoverLeaveDebounceTimer.Start();
    }

    private void CancelDesktopHoverLeaveFadeOut() => _desktopHoverLeaveDebounceTimer?.Stop();

    private void DesktopHoverLeaveDebounceTimer_Tick(object? sender, EventArgs e)
    {
        _desktopHoverLeaveDebounceTimer?.Stop();
        if (_isClosing || _isResizing || _scaleResetSubscribed || !string.IsNullOrEmpty(_hoveredResizeEdge))
            return;

        ClearHoveredResizeIndicators(immediate: false);
    }

    private void ClearHoveredResizeIndicators(bool immediate = false)
    {
        _hoveredResizeEdge = string.Empty;
        foreach (string edge in AllResizeEdges)
        {
            if (_isResizing && string.Equals(edge, _resizeEdge, StringComparison.Ordinal))
                continue;
            AnimateResizeIndicator(edge, 0.0, 0.985, 160, immediate);
        }
        if (!_isResizing)
            SetDesktopOpticalSpotlightOpacity(0.0, 0.0, 180, immediate);
    }

    private void ResizeGrip_MouseEnter(object sender, MouseEventArgs e)
    {
        if (IsDesktopPositionLocked) return;
        EnsureDesktopResizeCursors();
        if (sender is not FrameworkElement { Tag: string edge })
            return;

        CancelDesktopHoverLeaveFadeOut();
        if (_isResizing)
        {
            _hoveredResizeEdge = edge;
            return;
        }

        if (!string.IsNullOrEmpty(_hoveredResizeEdge) && !string.Equals(_hoveredResizeEdge, edge, StringComparison.Ordinal))
            AnimateResizeIndicator(_hoveredResizeEdge, 0.0, 0.985, 120);

        _hoveredResizeEdge = edge;
        SyncDesktopResizeOpticalBrushes(_activeStyle);
        UpdateDesktopOpticalSpotlight(e, edge, activeDrag: false);
        AnimateResizeIndicator(edge, 0.58, 1.0, 140);
        SetDesktopOpticalSpotlightOpacity(0.28, 0.62, 150);
    }

    private void ResizeGrip_MouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string edge })
            return;

        if (string.Equals(_hoveredResizeEdge, edge, StringComparison.Ordinal))
            _hoveredResizeEdge = string.Empty;

        if (_isResizing && string.Equals(_resizeEdge, edge, StringComparison.Ordinal))
            return;

        AnimateResizeIndicator(edge, 0.0, 0.985, 140);
        if (string.IsNullOrEmpty(_hoveredResizeEdge) && !_isResizing)
            ScheduleDesktopHoverLeaveFadeOut();
    }

    private Point GetScreenCursorDip()
    {
        if (!NativeMethods.GetCursorPos(out var raw))
            return new Point(0, 0);

        var dpi = VisualTreeHelper.GetDpi(this);
        double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
        return new Point(raw.X / scaleX, raw.Y / scaleY);
    }

    private void ResizeGrip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsDesktopPositionLocked) return;
        if (sender is not FrameworkElement grip || grip.Tag is not string edge)
            return;

        e.Handled = true;
        CancelDesktopHoverLeaveFadeOut();
        StyleSwitcherPopup.IsOpen = false;
        CancelScaleResetAnimation();
        CancelResizeBadgeHideTimer();

        if (e.ClickCount >= 2)
        {
            ResetCardScaleToDefault();
            return;
        }

        if (!string.IsNullOrEmpty(_hoveredResizeEdge) && !string.Equals(_hoveredResizeEdge, edge, StringComparison.Ordinal))
            AnimateResizeIndicator(_hoveredResizeEdge, 0.0, 0.985, 120);

        if (!grip.CaptureMouse() || !grip.IsMouseCaptured) return;
        _desktopResizeSessionVersion++;
        _isResizing = true;
        _desktopDragCommitted = false;
        _resizeScaleChanged = false;
        _activeResizeGrip = grip;
        _resizeEdge = edge;
        _hoveredResizeEdge = edge;
        _resizeStartScreenDip = GetScreenCursorDip();
        _resizeStartScale = _activeScale;
        _wasAtDetent100 = DesktopCardResizePolicy.IsAtNativeDetent(_activeScale);
        // Escape-first detent: zero deadzone when starting drag from 100%.
        _desktopDetentArmed = Math.Abs(_activeScale - DesktopCardSettings.DefaultScale) >= 0.005;
        _lastLiveResizeCommitTicks = 0;
        _pendingLiveResizeScale = double.NaN;

        double w = ActualWidth > 1 ? ActualWidth : _activeSpec.WindowWidth;
        double h = ActualHeight > 1 ? ActualHeight : _activeSpec.WindowHeight;
        _resizeAnchorLeft = Left + _activeSpec.ShadowMarginHorizontal;
        _resizeAnchorRight = Left + w - _activeSpec.ShadowMarginHorizontal;
        _resizeAnchorTop = Top + _activeSpec.ShadowMarginTop;
        _resizeAnchorBottom = Top + h - _activeSpec.ShadowMarginBottom;

        SyncDesktopResizeOpticalBrushes(_activeStyle);
        UpdateDesktopOpticalSpotlight(e, edge, activeDrag: true);
        AnimateResizeIndicator(edge, 0.76, 1.0, 110);
        SetDesktopOpticalSpotlightOpacity(0.42, 0.78, 120);
        GlassControlMotion.Animate(ResizeActiveRimGlow, OpacityProperty, 0.24, TimeSpan.FromMilliseconds(150), CanUseResizeTransitions(), easing: EaseOutCubic);
        // Defer creating the double-buffered resize stage until pointer movement exceeds 2 DIP so single clicks and click 1 of double-click never flicker.
    }

    private Rect ComputeDesktopWindowRectForScale(double scale, string edge, bool centeredReset)
    {
        var spec = ResolveEffectiveGeometrySpec(_activeStyle, scale, _lyricsVisible, _hideArtwork);
        if (centeredReset)
        {
            double winLeft = _scaleResetCenterX - spec.WindowWidth * 0.5;
            double winTop = _scaleResetCenterY - spec.WindowHeight * 0.5;
            return new Rect(winLeft, winTop, spec.WindowWidth, spec.WindowHeight);
        }

        bool anchorRightEdge = edge is "Left" or "TopLeft" or "BottomLeft";
        bool anchorBottomEdge = edge is "Top" or "TopLeft" or "TopRight";
        double left = anchorRightEdge
            ? _resizeAnchorRight + spec.ShadowMarginHorizontal - spec.WindowWidth
            : _resizeAnchorLeft - spec.ShadowMarginHorizontal;
        double top = anchorBottomEdge
            ? _resizeAnchorBottom + spec.ShadowMarginBottom - spec.WindowHeight
            : _resizeAnchorTop - spec.ShadowMarginTop;
        return new Rect(left, top, spec.WindowWidth, spec.WindowHeight);
    }

    private RenderTargetBitmap? CaptureCardSnapshotForStage()
    {
        double winW = ActualWidth > 1 ? ActualWidth : _activeSpec.WindowWidth;
        double winH = ActualHeight > 1 ? ActualHeight : _activeSpec.WindowHeight;
        if (winW <= 1 || winH <= 1)
            return null;

        var dpi = VisualTreeHelper.GetDpi(this);
        double supersample = Math.Clamp(Math.Max(1.0, DesktopCardSettings.MaximumScale / Math.Max(0.5, _activeScale)), 1.0, 1.6);
        double renderDpiX = Math.Max(96.0, dpi.PixelsPerInchX * supersample);
        double renderDpiY = Math.Max(96.0, dpi.PixelsPerInchY * supersample);
        int pxW = Math.Clamp((int)Math.Ceiling(winW * renderDpiX / 96.0), 1, 4096);
        int pxH = Math.Clamp((int)Math.Ceiling(winH * renderDpiY / 96.0), 1, 4096);

        // Temporarily suppress interactive resize overlays so the snapshot captures only the clean card & shadow.
        double prevRim = ResizeActiveRimGlow.Opacity;
        double prevOuter = ResizeOpticalOuterHalo.Opacity;
        double prevInner = ResizeOpticalInnerEdge.Opacity;
        double prevFlash = ResizeDetentFlashRim.Opacity;
        Visibility prevBadgeVis = ResizeScaleBadge.Visibility;
        ResizeActiveRimGlow.Opacity = 0;
        ResizeOpticalOuterHalo.Opacity = 0;
        ResizeOpticalInnerEdge.Opacity = 0;
        ResizeDetentFlashRim.Opacity = 0;
        ResizeScaleBadge.Visibility = Visibility.Collapsed;
        try
        {
            var rtb = new RenderTargetBitmap(pxW, pxH, renderDpiX, renderDpiY, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            var visualBrush = new VisualBrush(CardRoot) { Stretch = Stretch.None };
            try
            {
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(visualBrush, null, new Rect(0, 0, winW, winH));
                }
                rtb.Render(dv);
                rtb.Freeze();
                return rtb;
            }
            finally
            {
                visualBrush.Visual = null;
                using (dv.RenderOpen()) { }
            }
        }
        catch (Exception ex) when (ex is OutOfMemoryException or InvalidOperationException or
            System.Runtime.InteropServices.COMException or ArgumentException or NotSupportedException)
        {
            return null; // Keep the live vector card during a device reset or allocation failure.
        }
        finally
        {
            ResizeActiveRimGlow.Opacity = prevRim;
            ResizeOpticalOuterHalo.Opacity = prevOuter;
            ResizeOpticalInnerEdge.Opacity = prevInner;
            ResizeDetentFlashRim.Opacity = prevFlash;
            ResizeScaleBadge.Visibility = prevBadgeVis;
        }
    }

    private static DesktopCardStageBadgeAnchor ResolveStageBadgeAnchor(DesktopCardStyle style) => style switch
    {
        DesktopCardStyle.FlagshipWidescreen or DesktopCardStyle.LandscapeVinyl => DesktopCardStageBadgeAnchor.TopLeft,
        DesktopCardStyle.Turntable => DesktopCardStageBadgeAnchor.Turntable,
        DesktopCardStyle.MinimalLyricBar => DesktopCardStageBadgeAnchor.RightCenter,
        DesktopCardStyle.SquareSleeve => DesktopCardStageBadgeAnchor.TopCenter,
        _ => DesktopCardStageBadgeAnchor.PortraitUpper
    };

    private void CloseAllDesktopResizeStagesImmediate()
    {
        _desktopResizeStage?.ForceCloseImmediate();
        _desktopResizeStage = null;
        if (_dismissingResizeStages.Count > 0)
        {
            var pending = _dismissingResizeStages.ToArray();
            _dismissingResizeStages.Clear();
            foreach (var stage in pending)
                stage.ForceCloseImmediate();
        }
    }

    private bool TryBeginGpuDesktopResizeEnvelope(double minScale, double maxScale, string edge, bool centeredReset)
    {
        if (_gpuDesktopResizeActive || !IsVisible || _isClosing || PresentationSource.FromVisual(this) is null ||
            (centeredReset && _isAutoSecondarySession))
        {
            return false;
        }

        double clampedMin = Math.Clamp(minScale, DesktopCardSettings.MinimumScale, DesktopCardSettings.MaximumScale);
        double clampedMax = Math.Clamp(maxScale, clampedMin, DesktopCardSettings.MaximumScale);
        double baseScale = Math.Clamp(_activeScale, DesktopCardSettings.MinimumScale, DesktopCardSettings.MaximumScale);

        Rect rectMin = ComputeDesktopWindowRectForScale(clampedMin, edge, centeredReset);
        Rect rectMax = ComputeDesktopWindowRectForScale(clampedMax, edge, centeredReset);
        Rect rectBase = ComputeDesktopWindowRectForScale(baseScale, edge, centeredReset);
        Rect unionDip = Rect.Union(Rect.Union(rectMin, rectMax), rectBase);
        unionDip.Inflate(4.0, 4.0);

        // Clamp stage envelope to the target monitor's work area so active dragging never drops behind the taskbar.
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero && double.IsFinite(Left) && double.IsFinite(Top))
        {
            var monitor = MonitorUtil.GetMonitor(hwnd);
            if (!monitor.workArea.IsEmpty && monitor.workArea.Width > 0 && monitor.workArea.Height > 0)
            {
                Point workTopLeftLocal = PointFromScreen(new Point(monitor.workArea.Left, monitor.workArea.Top));
                Point workBottomRightLocal = PointFromScreen(new Point(monitor.workArea.Right, monitor.workArea.Bottom));
                Rect monitorWorkDip = new(
                    new Point(Left + workTopLeftLocal.X, Top + workTopLeftLocal.Y),
                    new Point(Left + workBottomRightLocal.X, Top + workBottomRightLocal.Y));
                unionDip.Intersect(monitorWorkDip);
            }
        }

        if (unionDip.IsEmpty || !double.IsFinite(unionDip.Left) || !double.IsFinite(unionDip.Top) ||
            unionDip.Width <= 1 || unionDip.Height <= 1)
        {
            return false;
        }

        var snapshot = CaptureCardSnapshotForStage();
        if (snapshot is null)
            return false;

        CloseAllDesktopResizeStagesImmediate();
        HideResizeScaleBadge(immediate: true);

        var stage = new DesktopCardResizeStageWindow();
        _desktopResizeStage = stage;

        _gpuDesktopResizeBaseScale = baseScale;
        _gpuDesktopResizeTargetScale = baseScale;
        _gpuDesktopResizeVisualScale = baseScale;
        _gpuDesktopResizeIsCenteredReset = centeredReset;
        _gpuDesktopResizeEnvOriginX = Math.Floor(unionDip.Left);
        _gpuDesktopResizeEnvOriginY = Math.Floor(unionDip.Top);
        _gpuDesktopDragFrameDirty = false;
        _gpuDesktopResizeActive = true;

        var baseSpec = _activeSpec;
        double initialCardLeft = rectBase.Left + baseSpec.ShadowMarginHorizontal;
        double initialCardTop = rectBase.Top + baseSpec.ShadowMarginTop;

        SyncDesktopResizeOpticalBrushes(_activeStyle);
        var origin = PointToScreen(new(_gpuDesktopResizeEnvOriginX - Left, _gpuDesktopResizeEnvOriginY - Top));
        stage.Present(
            unionDip, origin, VisualTreeHelper.GetDpi(this),
            baseScale,
            baseSpec.BaseWidth,
            baseSpec.BaseHeight,
            baseSpec.ShadowMarginHorizontal,
            baseSpec.ShadowMarginTop,
            baseSpec.ShadowMarginBottom,
            baseSpec.CornerRadius,
            snapshot,
            ResizeActiveRimGlow.BorderBrush,
            ResizeDetentFlashRim.BorderBrush,
            ResizeScaleBadge.Background,
            _desktopBadgeBorderBrush,
            ResizeScaleBadgeText.Foreground,
            TryFindResource("CardResizeGaugeTrackBrush") as Brush,
            _desktopGaugeFillBrush,
            _desktopDetentTickBrush,
            ResolveStageBadgeAnchor(_activeStyle),
            initialCardLeft,
            initialCardTop,
            onFirstFramePainted: () =>
            {
                if (_gpuDesktopResizeActive && ReferenceEquals(_desktopResizeStage, stage) && !_isClosing)
                    CardRoot.Opacity = 0.0;
            });

        return true;
    }

    private void ApplyGpuDesktopResizeFrame(double scale, string edge)
    {
        if (!_gpuDesktopResizeActive)
            return;

        double clamped = Math.Clamp(scale, DesktopCardSettings.MinimumScale, DesktopCardSettings.MaximumScale);
        var spec = ResolveEffectiveGeometrySpec(_activeStyle, clamped, _lyricsVisible, _hideArtwork);
        _activeScale = spec.ScaleFactor;
        _activeSpec = spec;
        _gpuDesktopResizeVisualScale = spec.ScaleFactor;

        Rect targetWin = ComputeDesktopWindowRectForScale(spec.ScaleFactor, edge, _gpuDesktopResizeIsCenteredReset);
        double cardLeftDip = targetWin.Left + spec.ShadowMarginHorizontal;
        double cardTopDip = targetWin.Top + spec.ShadowMarginTop;

        _desktopResizeStage?.UpdateFrame(
            spec.ScaleFactor,
            cardLeftDip,
            cardTopDip,
            TryFindResource("HiFiDockInkStrongBrush") as Brush,
            _desktopDetentTickBrush);
    }

    private void EndGpuDesktopResizeEnvelope(double commitScale, string edge, bool clampToWorkArea, Action? onCommitted = null)
    {
        UnsubscribeGpuDesktopDragRendering();
        _gpuDesktopDragFrameDirty = false;
        bool wasCentered = _gpuDesktopResizeIsCenteredReset;
        var stage = _desktopResizeStage;
        _desktopResizeStage = null;

        if (_gpuDesktopResizeActive)
        {
            _gpuDesktopResizeActive = false;
            _gpuDesktopResizeIsCenteredReset = false;
        }

        if (_isClosing)
        {
            CardRoot.Opacity = 1.0;
            stage?.ForceCloseImmediate();
            onCommitted?.Invoke();
            return;
        }

        // Commit final vector scale and position while CardRoot is invisible underneath the frozen stage,
        // then reveal CardRoot and wait 2 MIL frames before dismissing the stage -> 0.00 px jump, 0 flash!
        if (wasCentered || string.IsNullOrEmpty(edge) && clampToWorkArea)
            ApplyResetScaleFrame(commitScale, _scaleResetCenterX, _scaleResetCenterY, clampToWorkArea);
        else
            ApplyAnchoredLiveDesktopResize(commitScale, edge);

        UpdateLayout();
        CardRoot.Opacity = 1.0;

        if (stage is not null)
        {
            _dismissingResizeStages.Add(stage);
            stage.DismissAfterFrames(2, () =>
            {
                _dismissingResizeStages.Remove(stage);
                onCommitted?.Invoke();
            });
        }
        else
        {
            onCommitted?.Invoke();
        }
    }

    private void SubscribeGpuDesktopDragRendering()
    {
        if (_gpuDesktopResizeDragSubscribed)
            return;
        CompositionTarget.Rendering += OnGpuDesktopDragRendering;
        _gpuDesktopResizeDragSubscribed = true;
    }

    private void UnsubscribeGpuDesktopDragRendering()
    {
        if (!_gpuDesktopResizeDragSubscribed)
            return;
        CompositionTarget.Rendering -= OnGpuDesktopDragRendering;
        _gpuDesktopResizeDragSubscribed = false;
    }

    private void OnGpuDesktopDragRendering(object? sender, EventArgs e)
    {
        if (!_isResizing || !_gpuDesktopResizeActive || _isClosing)
        {
            UnsubscribeGpuDesktopDragRendering();
            return;
        }

        if (!_gpuDesktopDragFrameDirty)
            return;
        _gpuDesktopDragFrameDirty = false;

        // Direct 1:1 cursor-locked VSync commit (zero artificial exponential lag).
        ApplyGpuDesktopResizeFrame(_gpuDesktopResizeTargetScale, _resizeEdge);
    }

    private void ApplyAnchoredLiveDesktopResize(double targetScale, string edge)
    {
        ApplyStyleAndScaleGeometry(_activeStyle, targetScale, _lyricsVisible, _hideArtwork, reposition: false);

        bool anchorRightEdge = edge is "Left" or "TopLeft" or "BottomLeft";
        bool anchorBottomEdge = edge is "Top" or "TopLeft" or "TopRight";

        double targetLeft = anchorRightEdge
            ? _resizeAnchorRight + _activeSpec.ShadowMarginHorizontal - _activeSpec.WindowWidth
            : _resizeAnchorLeft - _activeSpec.ShadowMarginHorizontal;

        double targetTop = anchorBottomEdge
            ? _resizeAnchorBottom + _activeSpec.ShadowMarginBottom - _activeSpec.WindowHeight
            : _resizeAnchorTop - _activeSpec.ShadowMarginTop;

        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero &&
            PresentationSource.FromVisual(this) is { CompositionTarget: { } compositionTarget } &&
            double.IsFinite(Left) && double.IsFinite(Top))
        {
            // Convert relative DIP shift via PointToScreen + TransformToDevice so mixed-DPI secondary monitors never teleport.
            Point targetOriginPhys = PointToScreen(new Point(targetLeft - Left, targetTop - Top));
            Vector sizePhys = compositionTarget.TransformToDevice.Transform(
                new Vector(_activeSpec.WindowWidth, _activeSpec.WindowHeight));
            NativeMethods.SetWindowPos(
                handle,
                0,
                (int)Math.Round(targetOriginPhys.X),
                (int)Math.Round(targetOriginPhys.Y),
                Math.Max(1, (int)Math.Ceiling(sizePhys.X)),
                Math.Max(1, (int)Math.Ceiling(sizePhys.Y)),
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }
        else
        {
            Left = targetLeft;
            Top = targetTop;
        }
    }

    private void ResizeGrip_MouseMove(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string hoverEdge } && !_isResizing)
        {
            if (!_isClosing && !_scaleResetSubscribed)
                UpdateDesktopOpticalSpotlight(e, hoverEdge, activeDrag: false);
            return;
        }

        if (!_isResizing || !ReferenceEquals(sender, _activeResizeGrip))
            return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            FinishActiveResize(persist: true);
            return;
        }

        Point cursor = GetScreenCursorDip();
        double dx = cursor.X - _resizeStartScreenDip.X;
        double dy = cursor.Y - _resizeStartScreenDip.Y;
        if (!_desktopDragCommitted)
        {
            if (Math.Sqrt(dx * dx + dy * dy) < DesktopCardResizePolicy.DragStartThresholdDip)
                return;
            _desktopDragCommitted = true;
            if (TryBeginGpuDesktopResizeEnvelope(DesktopCardSettings.MinimumScale, DesktopCardSettings.MaximumScale, _resizeEdge, centeredReset: false))
                SubscribeGpuDesktopDragRendering();
            else
                ShowResizeScaleBadge(_activeScale, triggerDetentPulse: false);
        }

        UpdateDesktopOpticalSpotlight(e, _resizeEdge, activeDrag: true);

        var (targetScale, snappedToNative, nextArmed) = DesktopCardResizePolicy.ComputeInteractiveDraggedScale(
            _resizeEdge,
            _resizeStartScale,
            dx,
            dy,
            _activeSpec.BaseWidth,
            _activeSpec.BaseHeight,
            _desktopDetentArmed,
            _wasAtDetent100);

        _desktopDetentArmed = nextArmed;
        if (Math.Abs(targetScale - _activeScale) < 0.001 && !_gpuDesktopResizeActive)
            return;

        if (_gpuDesktopResizeActive)
        {
            if (Math.Abs(targetScale - _gpuDesktopResizeTargetScale) < 0.0005 && !(snappedToNative && !_wasAtDetent100))
                return;

            _resizeScaleChanged = true;
            bool enteredNative = snappedToNative && !_wasAtDetent100;
            _wasAtDetent100 = snappedToNative;
            _pendingLiveResizeScale = targetScale;
            _gpuDesktopResizeTargetScale = targetScale;
            _gpuDesktopDragFrameDirty = true;
            if (enteredNative)
            {
                _gpuDesktopDragFrameDirty = false;
                ApplyGpuDesktopResizeFrame(targetScale, _resizeEdge);
                _desktopResizeStage?.TriggerDetentFlash();
            }
            return;
        }

        _resizeScaleChanged = true;
        bool crossedIntoNativeDetent = snappedToNative && !_wasAtDetent100;
        _wasAtDetent100 = snappedToNative;
        _pendingLiveResizeScale = targetScale;

        long nowTicks = Stopwatch.GetTimestamp();
        if (!crossedIntoNativeDetent &&
            _lastLiveResizeCommitTicks != 0 &&
            Stopwatch.GetElapsedTime(_lastLiveResizeCommitTicks, nowTicks).TotalMilliseconds < OpticalResizeVisualPolicy.LiveResizeFrameThrottleMs)
        {
            ShowResizeScaleBadge(targetScale, triggerDetentPulse: false);
            return;
        }

        _lastLiveResizeCommitTicks = nowTicks;
        _pendingLiveResizeScale = double.NaN;
        ApplyAnchoredLiveDesktopResize(targetScale, _resizeEdge);
        ShowResizeScaleBadge(_activeScale, triggerDetentPulse: crossedIntoNativeDetent);
    }

    private void ResizeGrip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isResizing) return;
        e.Handled = true;
        FinishActiveResize(persist: true);
    }

    private void ResizeGrip_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_isResizing || !ReferenceEquals(_activeResizeGrip, sender)) return;
        CancelActiveResize();
    }

    private void CancelActiveResize() => FinishActiveResize(persist: false);

    private void FinishActiveResize(bool persist)
    {
        bool wasResizing = _isResizing;
        bool wasCommitted = _desktopDragCommitted;
        bool scaleChanged = _resizeScaleChanged;
        string finishedEdge = _resizeEdge;
        var grip = _activeResizeGrip;
        double pendingScale = _pendingLiveResizeScale;

        _isResizing = false;
        _desktopDragCommitted = false;
        _resizeScaleChanged = false;
        _activeResizeGrip = null;
        _resizeEdge = string.Empty;
        _pendingLiveResizeScale = double.NaN;

        int releaseSessionVersion = _desktopResizeSessionVersion;
        void ReleaseCaptureAfterCommit()
        {
            if (releaseSessionVersion != _desktopResizeSessionVersion)
                return;
            if (grip is { IsMouseCaptured: true })
                grip.ReleaseMouseCapture();
        }

        double finalScale = double.IsFinite(pendingScale) ? pendingScale : _activeScale;
        ReleaseCaptureAfterCommit();
        if (_gpuDesktopResizeActive)
        {
            double commitScale = persist && wasCommitted && !_isClosing ? finalScale : _resizeStartScale;
            bool showSettledBadge = persist && wasCommitted && !_isClosing;
            EndGpuDesktopResizeEnvelope(commitScale, finishedEdge, clampToWorkArea: false, onCommitted: () =>
            {
                if (showSettledBadge && !_isClosing && !_isResizing && !_scaleResetSubscribed &&
                    releaseSessionVersion == _desktopResizeSessionVersion)
                {
                    ShowResizeScaleBadge(_activeScale, triggerDetentPulse: false);
                    ScheduleResizeBadgeHide();
                }
            });
        }
        else
        {
            if (wasResizing && wasCommitted && persist && !_isClosing && double.IsFinite(pendingScale) && Math.Abs(pendingScale - _activeScale) >= 0.001)
            {
                ApplyAnchoredLiveDesktopResize(pendingScale, finishedEdge);
                ShowResizeScaleBadge(_activeScale, triggerDetentPulse: false);
            }
            if (wasResizing && !persist && !_isClosing && wasCommitted)
                ApplyAnchoredLiveDesktopResize(_resizeStartScale, finishedEdge);
        }

        bool allowTransition = persist && !_isClosing && CanUseResizeTransitions();
        GlassControlMotion.Animate(ResizeActiveRimGlow, OpacityProperty, 0.0, TimeSpan.FromMilliseconds(200), allowTransition, easing: EaseOutCubic);

        if (!persist || _isClosing)
        {
            CancelScaleResetAnimation();
            CancelResizeBadgeHideTimer();
            SetDesktopOpticalSpotlightOpacity(0.0, 0.0, 0, immediate: true);
            GlassControlMotion.Cancel(ResizeDetentFlashRim, OpacityProperty);
            ResizeDetentFlashRim.Opacity = 0.0;
            HideResizeScaleBadge(immediate: true);
            ClearHoveredResizeIndicators(immediate: true);
            return;
        }

        if (!string.IsNullOrEmpty(finishedEdge))
        {
            if (grip?.IsMouseOver == true)
            {
                _hoveredResizeEdge = finishedEdge;
                AnimateResizeIndicator(finishedEdge, 0.58, 1.0, 160);
                SetDesktopOpticalSpotlightOpacity(0.28, 0.62, 180);
            }
            else
            {
                if (string.Equals(_hoveredResizeEdge, finishedEdge, StringComparison.Ordinal))
                    _hoveredResizeEdge = string.Empty;
                AnimateResizeIndicator(finishedEdge, 0.0, 0.985, 160);
                if (string.IsNullOrEmpty(_hoveredResizeEdge))
                    SetDesktopOpticalSpotlightOpacity(0.0, 0.0, 180);
            }
        }
        else if (string.IsNullOrEmpty(_hoveredResizeEdge))
        {
            SetDesktopOpticalSpotlightOpacity(0.0, 0.0, 180);
        }

        if (!string.IsNullOrEmpty(_hoveredResizeEdge) && !string.Equals(_hoveredResizeEdge, finishedEdge, StringComparison.Ordinal))
        {
            AnimateResizeIndicator(_hoveredResizeEdge, 0.58, 1.0, 140);
            SetDesktopOpticalSpotlightOpacity(0.28, 0.62, 160);
        }

        if (wasResizing && wasCommitted)
            ScheduleResizeBadgeHide();

        if (!wasResizing || !wasCommitted || !scaleChanged)
            return;

        if (_isAutoSecondarySession)
            PlaceForAutoSecondarySession(showWindow: false);
        else
            EnsurePlacementOnVisibleWorkArea();
        PersistCurrentScale(_activeScale);
    }

    private void PersistCurrentScale(double scale)
    {
        if (_isClosing)
            return;

        PersistLayout(SettingsManager.Current.DesktopCard with { Scale = Math.Round(scale, 3) });
    }

    private void ResetCardScaleToDefault()
    {
        if (_isClosing)
            return;

        CancelScaleResetAnimation();
        CancelResizeBadgeHideTimer();

        if (Math.Abs(_activeScale - DesktopCardSettings.DefaultScale) < 0.002)
        {
            ShowResizeScaleBadge(DesktopCardSettings.DefaultScale, triggerDetentPulse: true);
            ScheduleResizeBadgeHide();
            return;
        }

        double centerX = Left + (ActualWidth > 1 ? ActualWidth : _activeSpec.WindowWidth) * 0.5;
        double centerY = Top + (ActualHeight > 1 ? ActualHeight : _activeSpec.WindowHeight) * 0.5;

        bool animateReset = IsVisible && DesktopCardResizePolicy.ShouldAnimateScaleReset(
            DesktopMotion.UseTransitions,
            SystemParameters.HighContrast,
            HardwarePerformanceTierPolicy.CurrentTier);

        if (!animateReset)
        {
            ApplyResetScaleFrame(DesktopCardSettings.DefaultScale, centerX, centerY, clampToWorkArea: true);
            PersistCurrentScale(DesktopCardSettings.DefaultScale);
            ShowResizeScaleBadge(DesktopCardSettings.DefaultScale, triggerDetentPulse: false);
            ScheduleResizeBadgeHide();
            return;
        }

        _desktopResizeSessionVersion++;
        _scaleResetStartScale = _activeScale;
        _scaleResetCenterX = centerX;
        _scaleResetCenterY = centerY;
        _scaleResetStartTicks = Stopwatch.GetTimestamp();

        double envMin = Math.Min(_scaleResetStartScale, DesktopCardSettings.DefaultScale) - 0.05;
        double envMax = Math.Max(_scaleResetStartScale, DesktopCardSettings.DefaultScale) + 0.05;
        TryBeginGpuDesktopResizeEnvelope(envMin, envMax, string.Empty, centeredReset: true);

        SyncDesktopResizeOpticalBrushes(_activeStyle);
        GlassControlMotion.Animate(ResizeActiveRimGlow, OpacityProperty, 0.24, TimeSpan.FromMilliseconds(120), CanUseResizeTransitions(), easing: EaseOutCubic);
        if (!_gpuDesktopResizeActive)
            ShowResizeScaleBadge(_activeScale, triggerDetentPulse: false);
        _nextOnScaleResetRenderingTick = 0;
        CompositionTarget.Rendering += OnScaleResetRendering;
        _scaleResetSubscribed = true;
    }

    private long _nextOnScaleResetRenderingTick;

    private void OnScaleResetRendering(object? sender, EventArgs e)
    {
        if (!_scaleResetSubscribed || _isClosing || !IsVisible)
        {
            CancelScaleResetAnimation();
            return;
        }

        if (!AFMediaBar.Classes.Services.DisplayRefreshRatePolicy.AcceptAnimationFrame(ref _nextOnScaleResetRenderingTick, Stopwatch.GetTimestamp())) return;
        double elapsedMs = Stopwatch.GetElapsedTime(_scaleResetStartTicks, Stopwatch.GetTimestamp()).TotalMilliseconds;
        double progress = elapsedMs / DesktopCardResizePolicy.ResetAnimationDurationMs;
        double nextScale = DesktopCardResizePolicy.EvaluateSpringResetScale(
            _scaleResetStartScale,
            DesktopCardSettings.DefaultScale,
            progress);

        bool finished = progress >= 1.0;
        double appliedScale = finished ? DesktopCardSettings.DefaultScale : nextScale;

        if (finished)
        {
            int resetSessionVersion = _desktopResizeSessionVersion;
            CancelScaleResetAnimation(restoreEnvelope: false);
            EndGpuDesktopResizeEnvelope(DesktopCardSettings.DefaultScale, string.Empty, clampToWorkArea: true, onCommitted: () =>
            {
                if (!_isClosing && !_isResizing && !_scaleResetSubscribed &&
                    resetSessionVersion == _desktopResizeSessionVersion)
                {
                    ShowResizeScaleBadge(DesktopCardSettings.DefaultScale, triggerDetentPulse: true);
                    ScheduleResizeBadgeHide();
                }
            });
            PersistCurrentScale(DesktopCardSettings.DefaultScale);
            GlassControlMotion.Animate(ResizeActiveRimGlow, OpacityProperty, 0.0, TimeSpan.FromMilliseconds(220), CanUseResizeTransitions(), easing: EaseOutCubic);
        }
        else
        {
            if (_gpuDesktopResizeActive)
                ApplyGpuDesktopResizeFrame(appliedScale, string.Empty);
            else
            {
                ApplyResetScaleFrame(appliedScale, _scaleResetCenterX, _scaleResetCenterY, clampToWorkArea: false);
                UpdateResizeScaleBadgeVisual(appliedScale);
            }
        }
    }

    private void ApplyResetScaleFrame(double scale, double centerX, double centerY, bool clampToWorkArea)
    {
        ApplyStyleAndScaleGeometry(_activeStyle, scale, _lyricsVisible, _hideArtwork, reposition: false);
        if (_isAutoSecondarySession)
        {
            PlaceForAutoSecondarySession();
        }
        else if (double.IsFinite(centerX) && double.IsFinite(centerY))
        {
            Left = centerX - _activeSpec.WindowWidth * 0.5;
            Top = centerY - _activeSpec.WindowHeight * 0.5;
            if (clampToWorkArea)
                EnsurePlacementOnVisibleWorkArea();
        }
    }

    private void CancelScaleResetAnimation(bool restoreEnvelope = true)
    {
        if (!_scaleResetSubscribed)
            return;

        CompositionTarget.Rendering -= OnScaleResetRendering;
        _scaleResetSubscribed = false;
        if (restoreEnvelope && _gpuDesktopResizeActive && !_isResizing)
            EndGpuDesktopResizeEnvelope(_activeScale, string.Empty, clampToWorkArea: true);
    }

    private void ShowResizeScaleBadge(double scale, bool triggerDetentPulse)
    {
        if (_isClosing || IsDesktopResizeStageShowing)
            return;

        CancelResizeBadgeHideTimer();
        UpdateResizeScaleBadgeVisual(scale);

        if (!_resizeBadgeVisible)
        {
            _resizeBadgeVisible = true;
            _resizeBadgeVersion++;
            _resizeDetentPulseVersion++;
            ResizeScaleBadge.Visibility = Visibility.Visible;

            if (!CanUseResizeTransitions())
            {
                GlassControlMotion.Cancel(ResizeScaleBadge, OpacityProperty);
                GlassControlMotion.Cancel(ResizeScaleBadgeScale, ScaleTransform.ScaleXProperty);
                GlassControlMotion.Cancel(ResizeScaleBadgeScale, ScaleTransform.ScaleYProperty);
                GlassControlMotion.Cancel(ResizeScaleBadgeShift, TranslateTransform.YProperty);
                ResizeScaleBadge.Opacity = 1.0;
                ResizeScaleBadgeScale.ScaleX = 1.0;
                ResizeScaleBadgeScale.ScaleY = 1.0;
                ResizeScaleBadgeShift.Y = 0.0;
            }
            else
            {
                if (ResizeScaleBadge.Opacity < 0.05)
                {
                    ResizeScaleBadge.Opacity = 0.0;
                    ResizeScaleBadgeScale.ScaleX = 0.92;
                    ResizeScaleBadgeScale.ScaleY = 0.92;
                    ResizeScaleBadgeShift.Y = 4.0;
                }

                var enterDur = TimeSpan.FromMilliseconds(160);
                GlassControlMotion.Animate(ResizeScaleBadge, OpacityProperty, 1.0, enterDur, true, easing: EaseOutCubic);
                if (!triggerDetentPulse)
                {
                    GlassControlMotion.Animate(ResizeScaleBadgeScale, ScaleTransform.ScaleXProperty, 1.0, enterDur, true, easing: EaseOutCubic);
                    GlassControlMotion.Animate(ResizeScaleBadgeScale, ScaleTransform.ScaleYProperty, 1.0, enterDur, true, easing: EaseOutCubic);
                }
                GlassControlMotion.Animate(ResizeScaleBadgeShift, TranslateTransform.YProperty, 0.0, enterDur, true, easing: EaseOutCubic);
            }
        }

        if (triggerDetentPulse)
        {
            TriggerResizeDetentPulse();
            TriggerDesktopDetentRimFlash();
        }
    }

    private void UpdateResizeScaleBadgeVisual(double scale)
    {
        SyncDesktopResizeOpticalBrushes(_activeStyle);

        int percent = (int)Math.Round(scale * 100.0);
        if (percent != _lastDesktopBadgePercent)
        {
            _lastDesktopBadgePercent = percent;
            ResizeScaleBadgeText.Text = string.Format(CultureInfo.InvariantCulture, "{0:0}%", percent);
        }

        if (_desktopBadgeBorderBrush is not null && !ReferenceEquals(ResizeScaleBadge.BorderBrush, _desktopBadgeBorderBrush))
            ResizeScaleBadge.BorderBrush = _desktopBadgeBorderBrush;

        double fillRatio = DesktopCardResizePolicy.ComputeGaugeRatio(scale);
        double gaugeWidth = Math.Clamp(DesktopCardResizePolicy.GaugeTrackWidth * fillRatio, 3.0, DesktopCardResizePolicy.GaugeTrackWidth);
        if (double.IsNaN(_lastDesktopBadgeGaugeWidth) || Math.Abs(gaugeWidth - _lastDesktopBadgeGaugeWidth) >= 0.05)
        {
            _lastDesktopBadgeGaugeWidth = gaugeWidth;
            ResizeScaleGaugeFillScale.ScaleX = Math.Clamp(gaugeWidth / DesktopCardResizePolicy.GaugeTrackWidth, 0.05, 1.0);
        }

        if (_desktopGaugeFillBrush is not null && !ReferenceEquals(ResizeScaleGaugeFill.Background, _desktopGaugeFillBrush))
            ResizeScaleGaugeFill.Background = _desktopGaugeFillBrush;

        bool atNative = DesktopCardResizePolicy.IsAtNativeDetent(scale);
        if (_lastDesktopBadgeAtNative != atNative)
        {
            _lastDesktopBadgeAtNative = atNative;
            ResizeScaleBadgeText.FontWeight = atNative ? FontWeights.Bold : FontWeights.SemiBold;
            if (atNative)
            {
                ResizeScaleHomeTick.Background = _desktopDetentTickBrush ?? Brushes.White;
                ResizeScaleHomeTick.Opacity = 1.0;
            }
            else
            {
                ResizeScaleHomeTick.SetResourceReference(Border.BackgroundProperty, "HiFiDockInkStrongBrush");
                ResizeScaleHomeTick.Opacity = 0.45;
            }
        }
    }

    private void DisposeDesktopResizeResources()
    {
        CancelDesktopHoverLeaveFadeOut();
        if (_desktopHoverLeaveDebounceTimer is not null)
        {
            _desktopHoverLeaveDebounceTimer.Stop();
            _desktopHoverLeaveDebounceTimer.Tick -= DesktopHoverLeaveDebounceTimer_Tick;
            _desktopHoverLeaveDebounceTimer = null;
        }
        _desktopResizeSessionVersion++;
        UnsubscribeGpuDesktopDragRendering();
        CancelScaleResetAnimation(restoreEnvelope: false);
        CancelResizeBadgeHideTimer();
        CloseAllDesktopResizeStagesImmediate();
        CardRoot.Opacity = 1.0;
        _gpuDesktopResizeActive = false;
        _gpuDesktopResizeIsCenteredReset = false;
        CardDeck.RenderTransform = null;
        ResizeActiveRimGlow.BorderBrush = null;
        ResizeDetentFlashRim.BorderBrush = null;
        ResizeOpticalOuterHalo.BorderBrush = null;
        ResizeOpticalInnerEdge.BorderBrush = null;
        ResizeScaleBadge.BorderBrush = null;
        ResizeScaleGaugeFill.Background = null;
        ResizeScaleHomeTick.Background = null;
        _lastOpticalResizeField = null;
        _desktopOpticalOuterSpotlight = null;
        _desktopOpticalInnerSpotlight = null;
        _desktopBadgeBorderBrush = null;
        _desktopGaugeFillBrush = null;
        _desktopDetentTickBrush = null;
    }

    private void TriggerResizeDetentPulse()
    {
        if (_isClosing || !CanUseResizeTransitions() || !_resizeBadgeVisible)
            return;

        int pulseVersion = ++_resizeDetentPulseVersion;
        GlassControlMotion.Cancel(ResizeScaleBadgeScale, ScaleTransform.ScaleXProperty);
        GlassControlMotion.Cancel(ResizeScaleBadgeScale, ScaleTransform.ScaleYProperty);

        ResizeScaleBadgeScale.ScaleX = 1.0;
        ResizeScaleBadgeScale.ScaleY = 1.0;

        var pulseX = CreateDetentPulseAnimation();
        var pulseY = CreateDetentPulseAnimation();
        pulseX.Completed += (_, _) =>
        {
            if (_isClosing || pulseVersion != _resizeDetentPulseVersion)
                return;

            if (_resizeBadgeVisible)
            {
                ResizeScaleBadgeScale.ScaleX = 1.0;
                ResizeScaleBadgeScale.ScaleY = 1.0;
            }
            ResizeScaleBadgeScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            ResizeScaleBadgeScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        };

        ResizeScaleBadgeScale.BeginAnimation(ScaleTransform.ScaleXProperty, pulseX);
        ResizeScaleBadgeScale.BeginAnimation(ScaleTransform.ScaleYProperty, pulseY);
    }

    private static DoubleAnimationUsingKeyFrames CreateDetentPulseAnimation()
    {
        var anim = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.HoldEnd };
        anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(1.035, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(65)), EaseOutCubic));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(180)), EaseOutCubic));
        Timeline.SetDesiredFrameRate(anim, DisplayRefreshRatePolicy.CurrentDesiredFrameRate);
        return anim;
    }

    private void ScheduleResizeBadgeHide()
    {
        if (_isClosing)
            return;

        _resizeBadgeHideTimer.Stop();
        _resizeBadgeHideTimer.Start();
    }

    private void CancelResizeBadgeHideTimer()
    {
        if (_resizeBadgeHideTimer.IsEnabled)
            _resizeBadgeHideTimer.Stop();
    }

    private void OnResizeBadgeHideTimerTick(object? sender, EventArgs e)
    {
        _resizeBadgeHideTimer.Stop();
        if (_isClosing || _isResizing || _scaleResetSubscribed)
            return;

        HideResizeScaleBadge(immediate: false);
    }

    private void HideResizeScaleBadge(bool immediate)
    {
        _resizeBadgeVisible = false;
        int hideVersion = ++_resizeBadgeVersion;
        _resizeDetentPulseVersion++;

        if (immediate || _isClosing || !CanUseResizeTransitions())
        {
            GlassControlMotion.Cancel(ResizeScaleBadge, OpacityProperty);
            GlassControlMotion.Cancel(ResizeScaleBadgeScale, ScaleTransform.ScaleXProperty);
            GlassControlMotion.Cancel(ResizeScaleBadgeScale, ScaleTransform.ScaleYProperty);
            GlassControlMotion.Cancel(ResizeScaleBadgeShift, TranslateTransform.YProperty);
            ResizeScaleBadge.Opacity = 0.0;
            ResizeScaleBadgeScale.ScaleX = 0.92;
            ResizeScaleBadgeScale.ScaleY = 0.92;
            ResizeScaleBadgeShift.Y = 4.0;
            ResizeScaleBadge.Visibility = Visibility.Collapsed;
            return;
        }

        var exitDur = TimeSpan.FromMilliseconds(180);
        GlassControlMotion.Animate(
            ResizeScaleBadge,
            OpacityProperty,
            0.0,
            exitDur,
            true,
            completed: () =>
            {
                if (!_isClosing && hideVersion == _resizeBadgeVersion && !_resizeBadgeVisible)
                    ResizeScaleBadge.Visibility = Visibility.Collapsed;
            },
            easing: EaseOutCubic);
        GlassControlMotion.Animate(ResizeScaleBadgeScale, ScaleTransform.ScaleXProperty, 0.95, exitDur, true, easing: EaseOutCubic);
        GlassControlMotion.Animate(ResizeScaleBadgeScale, ScaleTransform.ScaleYProperty, 0.95, exitDur, true, easing: EaseOutCubic);
        GlassControlMotion.Animate(ResizeScaleBadgeShift, TranslateTransform.YProperty, 3.0, exitDur, true, easing: EaseOutCubic);
    }

    private void WideArtworkHoverChanged(object sender, MouseEventArgs e) => UpdateWideArtworkHover();

    private void WideArtworkEnabledChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateWideArtworkHover();

    private void UpdateWideArtworkHover()
    {
        bool show = WideArtworkPlaybackButton.IsEnabled && WideArtworkPlaybackButton.IsMouseOver;
        GlassControlMotion.Animate(WideArtworkHoverOverlay, OpacityProperty, show ? 1.0 : 0.0, TimeSpan.FromMilliseconds(160), DesktopMotion.UseTransitions);
    }

    private void BarArtworkHoverChanged(object sender, MouseEventArgs e) => UpdateBarArtworkHover();

    private void BarArtworkEnabledChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateBarArtworkHover();

    private void UpdateBarArtworkHover()
    {
        bool show = BarArtworkPlaybackButton.IsEnabled && BarArtworkPlaybackButton.IsMouseOver;
        GlassControlMotion.Animate(BarArtworkHoverOverlay, OpacityProperty, show ? 1.0 : 0.0, TimeSpan.FromMilliseconds(140), DesktopMotion.UseTransitions);
    }

    private static bool CanSeekProgress(MediaSnapshot snapshot, bool hairline) =>
        snapshot.IsConnected && snapshot.CanSeek && snapshot.Duration > (hairline ? 0.1 : 0.5);

    private void HairlineProgress_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement host || !CanSeekProgress(_snapshot, hairline: true) || host.ActualWidth <= 1)
            return;

        _seekDispatchVersion++;
        _seekConfirmation.Cancel();
        _activeHairlineProgressHost = host;
        _isSeeking = true;
        _mediaSessionService.PrewarmSeekTarget();
        ApplyHairlineSeekPreview(host, e.GetPosition(host).X);
        if (!host.CaptureMouse())
            CancelActiveHairlineSeek(restoreProgress: true);
    }

    private void HairlineProgress_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isSeeking || !ReferenceEquals(sender, _activeHairlineProgressHost) || sender is not FrameworkElement host || host.ActualWidth <= 1)
            return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            CancelActiveHairlineSeek(restoreProgress: true);
            return;
        }

        ApplyHairlineSeekPreview(host, e.GetPosition(host).X);
    }

    private async void HairlineProgress_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement host)
        {
            CancelActiveHairlineSeek(restoreProgress: true);
            return;
        }

        if (!ReferenceEquals(_activeHairlineProgressHost, host))
            return;

        if (!CanSeekProgress(_snapshot, hairline: true) || host.ActualWidth <= 1)
        {
            CancelActiveHairlineSeek(restoreProgress: true);
            return;
        }

        // Releasing outside the window can clear the mouse input source and invalidate the local point.
        double ratio = ApplyHairlineSeekPreview(host, e.GetPosition(host).X);
        CancelActiveHairlineSeek();
        await CommitDesktopSeekAsync(ratio * _snapshot.Duration);
    }

    private void HairlineProgress_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (ReferenceEquals(sender, _activeHairlineProgressHost))
            CancelActiveHairlineSeek(restoreProgress: true);
    }

    private void CancelActiveHairlineSeek(bool restoreProgress = false)
    {
        var host = _activeHairlineProgressHost;
        _activeHairlineProgressHost = null;
        if (host is not null)
        {
            _isSeeking = false;
            if (host.IsMouseCaptured)
                host.ReleaseMouseCapture();
            if (restoreProgress && !_isClosing)
                UpdateTimingAndLyrics(forceLyricUpdate: true);
        }
    }

    private double ApplyHairlineSeekPreview(FrameworkElement host, double x)
    {
        double ratio = Math.Clamp(x / host.ActualWidth, 0, 1);
        _updatingSlider = true;
        try
        {
            ProgressSlider.Value = ratio;
            WideProgressSlider.Value = ratio;
        }
        finally
        {
            _updatingSlider = false;
        }

        double barTrackW = BarProgressHitHost.ActualWidth > 1 ? BarProgressHitHost.ActualWidth : 504;
        BarProgressFill.Width = Math.Clamp(barTrackW * ratio, 0, barTrackW);

        double sqTrackW = SquareProgressHitHost.ActualWidth > 1 ? SquareProgressHitHost.ActualWidth : 242;
        SquareProgressFill.Width = Math.Clamp(sqTrackW * ratio, 0, sqTrackW);

        return ratio;
    }
}

/// <summary>
/// 桌面音乐卡片自由缩放交互的纯函数数学与手感策略（磁吸 100% 停顿、比例微槽、四次方回弹与动效降级门控）。
/// Pure interaction policy for desktop music card resizing: 100% magnetic detent, proportional micro-gauge math,
/// QuarticEase spring-reset curve, and reduced-motion/Minimal-tier gating.
/// </summary>
internal static class DesktopCardResizePolicy
{
    /// <summary>100% 原生缩放的磁吸容差（±1.5%）。 / Magnetic detent half-width around native 100% scale (±1.5%).</summary>
    internal const double NativeDetentTolerance = 0.015;

    /// <summary>双击平滑还原至 100% 的动画时长（毫秒）。 / Duration in milliseconds for the double-click spring reset to 100%.</summary>
    internal const double ResetAnimationDurationMs = OpticalResizeVisualPolicy.SpringResetDurationMs;

    /// <summary>松手后缩放胶囊静置停留时长（毫秒）。 / Calm linger delay in milliseconds before the scale telemetry pill glides out.</summary>
    internal const int BadgeLingerMs = 380;

    /// <summary>微槽标尺轨道宽度（DIP）。 / Width in DIP of the proportional micro-bar gauge inside the telemetry pill.</summary>
    internal const double GaugeTrackWidth = 38.0;

    /// <summary>判断给定倍率是否已吸附于原生 100% 档位。 / Returns whether the scale is snapped to the native 100% detent.</summary>
    internal static bool IsAtNativeDetent(double scale) =>
        double.IsFinite(scale) && Math.Abs(scale - DesktopCardSettings.DefaultScale) < 0.0005;

    /// <summary>
    /// 根据原始缩放倍率应用合法区间夹紧与 100% 磁吸停顿。
    /// Clamps a candidate scale into the valid range and applies the magnetic 100% native detent.
    /// </summary>
    internal static (double Scale, bool SnappedToNative) ResolveDraggedScale(
        double rawScale,
        double minScale = DesktopCardSettings.MinimumScale,
        double maxScale = DesktopCardSettings.MaximumScale)
    {
        double clamped = double.IsFinite(rawScale)
            ? Math.Clamp(rawScale, minScale, maxScale)
            : DesktopCardSettings.DefaultScale;

        if (Math.Abs(clamped - DesktopCardSettings.DefaultScale) < NativeDetentTolerance)
            return (DesktopCardSettings.DefaultScale, true);

        return (clamped, false);
    }

    /// <summary>开始拖拽的最小指针移动阈值（DIP），避免单击或双击首击触发舞台切换。/ Minimum pointer travel (DIP) before entering drag stage so clicks & click 1 of double-click never flicker.</summary>
    internal const double DragStartThresholdDip = 2.0;

    /// <summary>100% 磁吸进入与退出滞回容差。/ Hysteresis enter/exit tolerances around 100% native scale.</summary>
    internal const double DetentEnterTolerance = 0.012;
    internal const double DetentExitTolerance = 0.018;
    internal const double DetentArmThreshold = 0.035;

    /// <summary>
    /// 按拖拽边缘/四角方向与鼠标位移计算目标缩放倍率及磁吸状态（四角使用连续向量投影，杜绝跨对角线反跳）。
    /// Computes the dragged scale factor and native-detent status using continuous corner projection (zero sign-flip teleport).
    /// </summary>
    internal static (double Scale, bool SnappedToNative) ComputeDraggedScale(
        string edge,
        double startScale,
        double dx,
        double dy,
        double baseWidth,
        double baseHeight)
    {
        double signedDelta = ComputeContinuousScaleDelta(edge, dx, dy, baseWidth, baseHeight);
        return ResolveDraggedScale(startScale + signedDelta);
    }

    internal static double ComputeContinuousScaleDelta(
        string edge,
        double dx,
        double dy,
        double baseWidth,
        double baseHeight)
    {
        double safeW = Math.Max(60.0, baseWidth);
        double safeH = Math.Max(40.0, baseHeight);
        double safeDx = double.IsFinite(dx) ? dx : 0.0;
        double safeDy = double.IsFinite(dy) ? dy : 0.0;

        static double ProjectCorner(double pdx, double pdy, double vx, double vy)
        {
            double denom = vx * vx + vy * vy;
            return denom > 1e-6 ? (pdx * vx + pdy * vy) / denom : 0.0;
        }

        return edge switch
        {
            "Right" => safeDx / safeW,
            "Left" => -safeDx / safeW,
            "Bottom" => safeDy / safeH,
            "Top" => -safeDy / safeH,
            "BottomRight" => ProjectCorner(safeDx, safeDy, safeW, safeH),
            "TopLeft" => ProjectCorner(safeDx, safeDy, -safeW, -safeH),
            "TopRight" => ProjectCorner(safeDx, safeDy, safeW, -safeH),
            "BottomLeft" => ProjectCorner(safeDx, safeDy, -safeW, safeH),
            _ => 0.0
        };
    }

    internal static (double Scale, bool SnappedToNative, bool DetentArmed) ComputeInteractiveDraggedScale(
        string edge,
        double startScale,
        double dx,
        double dy,
        double baseWidth,
        double baseHeight,
        bool detentArmed,
        bool wasAtDetent)
    {
        double delta = ComputeContinuousScaleDelta(edge, dx, dy, baseWidth, baseHeight);
        double clamped = double.IsFinite(startScale + delta)
            ? Math.Clamp(startScale + delta, DesktopCardSettings.MinimumScale, DesktopCardSettings.MaximumScale)
            : DesktopCardSettings.DefaultScale;

        double dist = Math.Abs(clamped - DesktopCardSettings.DefaultScale);
        bool nextArmed = detentArmed || dist >= DetentArmThreshold;
        if (nextArmed)
        {
            double tol = wasAtDetent ? DetentExitTolerance : DetentEnterTolerance;
            if (dist <= tol)
                return (DesktopCardSettings.DefaultScale, true, true);
        }

        return (clamped, false, nextArmed);
    }

    /// <summary>
    /// 计算当前倍率在 [minScale, maxScale] 区间内的归一化比例（0..1），用于驱动胶囊内微槽填充条。
    /// Computes the normalized [0, 1] fill ratio for the telemetry pill's proportional micro-bar gauge.
    /// </summary>
    internal static double ComputeGaugeRatio(
        double scale,
        double minScale = DesktopCardSettings.MinimumScale,
        double maxScale = DesktopCardSettings.MaximumScale)
    {
        double span = maxScale - minScale;
        if (!double.IsFinite(scale) || !double.IsFinite(span) || span <= 0.0001)
            return 0.0;

        return Math.Clamp((scale - minScale) / span, 0.0, 1.0);
    }

    /// <summary>
    /// 计算原生 100% 基准刻度在微槽轨道上的归一化位置（0..1）。
    /// Computes the exact normalized [0, 1] tick position for native 100% scale on the micro-bar gauge.
    /// </summary>
    internal static double ComputeNativeTickRatio(
        double minScale = DesktopCardSettings.MinimumScale,
        double maxScale = DesktopCardSettings.MaximumScale) =>
        ComputeGaugeRatio(DesktopCardSettings.DefaultScale, minScale, maxScale);

    /// <summary>
    /// 使用轻欠阻尼光学物理弹簧曲线评估双击还原至目标倍率的中间值，t=1 时精确收敛到 targetScale。
    /// Evaluates the lightly-underdamped optical spring-reset curve, converging cleanly to exact targetScale at t=1.
    /// </summary>
    internal static double EvaluateSpringResetScale(
        double startScale,
        double targetScale,
        double normalizedProgress)
    {
        if (!double.IsFinite(normalizedProgress) || normalizedProgress >= 1.0)
            return targetScale;
        if (normalizedProgress <= 0.0)
            return startScale;

        double eased = OpticalResizeVisualPolicy.EvaluateOpticalSpringProgress(normalizedProgress);
        return Math.Clamp(
            startScale + (targetScale - startScale) * eased,
            DesktopCardSettings.MinimumScale,
            DesktopCardSettings.MaximumScale);
    }

    /// <summary>
    /// 判断当前环境是否允许播放双击缩放还原的帧级回弹动画（在减弱动效、高对比度或极简性能档位下直接瞬时还原）。
    /// Determines whether the frame-driven spring reset animation should run (snaps immediately under reduced motion,
    /// high contrast, or the Minimal performance tier).
    /// </summary>
    internal static bool ShouldAnimateScaleReset(
        bool clientAreaAnimation,
        bool highContrast,
        HardwarePerformanceTier tier) =>
        clientAreaAnimation && !highContrast && tier != HardwarePerformanceTier.Minimal;
}
