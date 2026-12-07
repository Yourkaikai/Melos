using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace AFMediaBar.Views.Windows;

public partial class DesktopMusicCardWindow
{
    private static readonly SolidColorBrush SquareSleeveResizeArcStroke = CreateFrozenBrush(Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush SquareUnlikedFavoriteInkBrush = CreateFrozenBrush(Color.FromRgb(0xF7, 0xF9, 0xFD));

    private DesktopCardStyle _activeStyle = DesktopCardStyle.PortraitVinyl;
    private double _activeScale = DesktopCardSettings.DefaultScale;
    private bool _lyricsVisible = true;
    private DesktopCardGeometrySpec _activeSpec = DesktopCardLayoutPolicy.Resolve(DesktopCardStyle.PortraitVinyl, DesktopCardSettings.DefaultScale, lyricsVisible: true);

    private FrameworkElement? _activeHairlineProgressHost;
    private bool _isResizing;
    private FrameworkElement? _activeResizeGrip;
    private string _resizeEdge = string.Empty;
    private Point _resizeStartScreenDip;
    private double _resizeStartScale;
    private double _resizeAnchorLeft;
    private double _resizeAnchorRight;
    private double _resizeAnchorTop;
    private double _resizeAnchorBottom;

    private void ApplyStyleAndScaleGeometry(DesktopCardStyle style, double scale, bool lyricsVisible, bool reposition)
    {
        style = Enum.IsDefined(style) ? style : DesktopCardStyle.PortraitVinyl;
        scale = double.IsFinite(scale)
            ? Math.Clamp(scale, DesktopCardSettings.MinimumScale, DesktopCardSettings.MaximumScale)
            : DesktopCardSettings.DefaultScale;

        bool styleChanged = _activeStyle != style;
        _activeStyle = style;
        _activeScale = scale;
        _lyricsVisible = lyricsVisible;

        var spec = DesktopCardLayoutPolicy.Resolve(style, scale, lyricsVisible);
        _activeSpec = spec;

        // Toggle active visual stage (strictly 1 visible at a time -> zero cross-stage overlap)
        FlagshipWidescreenStage.Visibility = style == DesktopCardStyle.FlagshipWidescreen ? Visibility.Visible : Visibility.Collapsed;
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

        // 方封样式底角固定叠加深色渐晕，白色半透明弧线在浅色纯色/亮白封面下同样清晰可见。
        // SquareSleeve always renders a dark bottom vignette, so keep its resize corner arc crisp light ink.
        if (style == DesktopCardStyle.SquareSleeve)
            ResizeCornerArc.Stroke = SquareSleeveResizeArcStroke;
        else
            ResizeCornerArc.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "HiFiDockInkStrongBrush");

        // Lyrics container visibility inside styles that collapse/swap when lyrics are off
        LyricsStageHost.Visibility = lyricsVisible ? Visibility.Visible : Visibility.Collapsed;
        WideLyricsStageHost.Visibility = lyricsVisible ? Visibility.Visible : Visibility.Collapsed;
        WideEditorialShowcase.Visibility = lyricsVisible ? Visibility.Collapsed : Visibility.Visible;
        WideJacketCaptionScrim.Visibility = lyricsVisible ? Visibility.Visible : Visibility.Collapsed;
        WideJacketTitleStack.Visibility = lyricsVisible ? Visibility.Visible : Visibility.Collapsed;

        // Apply crisp vessel dimensions, scale, corner radius, and shadow margins
        CardRoot.Margin = new Thickness(spec.ShadowMarginHorizontal, spec.ShadowMarginTop, spec.ShadowMarginHorizontal, spec.ShadowMarginBottom);
        CardDeck.Width = spec.BaseWidth;
        CardDeck.Height = spec.BaseHeight;
        CardSizeScale.ScaleX = spec.ScaleFactor;
        CardSizeScale.ScaleY = spec.ScaleFactor;

        double r = spec.CornerRadius;
        CardSurface.CornerRadius = new CornerRadius(r);
        CardInnerRim.CornerRadius = new CornerRadius(r);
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
        AnchorVolumeFeedbackPill(style);

        // Resize window cleanly to exact resolved bounds (keep current center/edge on-screen when morphing)
        double oldRight = double.IsFinite(Left) && ActualWidth > 0 ? Left + ActualWidth : double.NaN;
        double oldBottom = double.IsFinite(Top) && ActualHeight > 0 ? Top + ActualHeight : double.NaN;

        Width = spec.WindowWidth;
        Height = spec.WindowHeight;

        if (!reposition && !_isAutoSecondarySession && styleChanged && double.IsFinite(oldRight) && double.IsFinite(oldBottom))
        {
            // Keep right/bottom alignment anchored smoothly when docked near the right/bottom desktop edges
            var work = SystemParameters.WorkArea;
            if (oldRight > work.Left + work.Width * 0.55)
                Left = oldRight - spec.WindowWidth;
            if (oldBottom > work.Top + work.Height * 0.55)
                Top = oldBottom - spec.WindowHeight;
            EnsurePlacementOnVisibleWorkArea();
        }

        ApplyWidescreenDrumRestPose();
        SyncStyleSwitcherVisuals();
        if (styleChanged)
            SyncAmbientMotionSubscription();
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

    private void AnchorVolumeFeedbackPill(DesktopCardStyle style)
    {
        switch (style)
        {
            case DesktopCardStyle.FlagshipWidescreen:
                VolumeFeedbackPill.HorizontalAlignment = HorizontalAlignment.Left;
                VolumeFeedbackPill.VerticalAlignment = VerticalAlignment.Top;
                VolumeFeedbackPill.Margin = new Thickness(42, 102, 0, 0);
                break;
            case DesktopCardStyle.MinimalLyricBar:
                VolumeFeedbackPill.HorizontalAlignment = HorizontalAlignment.Center;
                VolumeFeedbackPill.VerticalAlignment = VerticalAlignment.Center;
                VolumeFeedbackPill.Margin = new Thickness(0);
                break;
            case DesktopCardStyle.SquareSleeve:
                VolumeFeedbackPill.HorizontalAlignment = HorizontalAlignment.Center;
                VolumeFeedbackPill.VerticalAlignment = VerticalAlignment.Top;
                VolumeFeedbackPill.Margin = new Thickness(0, 56, 0, 0);
                break;
            default:
                VolumeFeedbackPill.HorizontalAlignment = HorizontalAlignment.Center;
                VolumeFeedbackPill.VerticalAlignment = VerticalAlignment.Top;
                VolumeFeedbackPill.Margin = new Thickness(0, 256, 0, 0);
                break;
        }
    }

    private void ApplyWidescreenDrumRestPose()
    {
        bool drumEnabled = SettingsManager.Current.FullPanelPresentation.LyricDrumEnabled &&
                           !SystemParameters.HighContrast &&
                           SystemParameters.ClientAreaAnimation;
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
    }

    private void SyncMultiStyleSnapshot(MediaSnapshot snapshot, bool connected, bool playing, bool hasCover, string sourceName, string title, string artist)
    {
        // Widescreen
        WideSourceNameText.Text = sourceName;
        WideSourceNameText.Opacity = playing ? 0.90 : (connected ? 0.72 : 0.56);
        WideTitleText.Text = title;
        WideArtistText.Text = artist;
        WideShowcaseTitle.Text = title;
        WideShowcaseArtist.Text = artist;
        WideArtworkImage.Source = hasCover ? snapshot.Artwork : null;
        WideArtworkImage.Visibility = hasCover ? Visibility.Visible : Visibility.Collapsed;
        WideArtworkPlaceholder.Visibility = hasCover ? Visibility.Collapsed : Visibility.Visible;
        if (WideStandbySleeve is not null)
        {
            WideStandbySleeve.IsConnected = connected;
            WideStandbySleeve.IsPlaying = playing;
            WideStandbySleeve.HighContrastMode = SystemParameters.HighContrast;
            WideStandbySleeve.TonearmEngagement = playing ? 1.0 : (connected ? 0.35 : 0.0);
        }
        WidePlayPauseIcon.IsPlaying = playing;
        WideArtworkHoverIcon.IsPlaying = playing;
        WidePlayButton.IsEnabled = connected && snapshot.CanPlayPause;
        WideArtworkPlaybackButton.IsEnabled = WidePlayButton.IsEnabled;
        WidePrevButton.IsEnabled = connected && snapshot.CanSkipPrevious;
        WideNextButton.IsEnabled = connected && snapshot.CanSkipNext;
        WideRepeatButton.IsEnabled = connected && snapshot.CanChangeRepeat;
        WideProgressSlider.IsEnabled = connected && snapshot.CanSeek && snapshot.Duration > 0.5;

        // Minimal Lyric Bar
        BarArtworkImage.Source = hasCover ? snapshot.Artwork : null;
        BarArtworkImage.Visibility = hasCover ? Visibility.Visible : Visibility.Collapsed;
        BarArtworkPlaceholder.Visibility = hasCover ? Visibility.Collapsed : Visibility.Visible;
        if (BarStandbySleeve is not null)
        {
            BarStandbySleeve.IsConnected = connected;
            BarStandbySleeve.IsPlaying = playing;
            BarStandbySleeve.HighContrastMode = SystemParameters.HighContrast;
            BarStandbySleeve.TonearmEngagement = playing ? 1.0 : (connected ? 0.35 : 0.0);
        }
        BarPlayPauseIcon.IsPlaying = playing;
        BarArtworkHoverIcon.IsPlaying = playing;
        BarPlayButton.IsEnabled = connected && snapshot.CanPlayPause;
        BarPrevButton.IsEnabled = connected && snapshot.CanSkipPrevious;
        BarNextButton.IsEnabled = connected && snapshot.CanSkipNext;

        // Square Sleeve
        SquareSourceNameText.Text = sourceName;
        SquareSourceNameText.Opacity = playing ? 0.90 : (connected ? 0.72 : 0.56);
        SquareTitleText.Text = title;
        SquareArtistText.Text = artist;
        SquareArtworkImage.Source = hasCover ? snapshot.Artwork : null;
        SquareArtworkImage.Visibility = hasCover ? Visibility.Visible : Visibility.Collapsed;
        SquareArtworkPlaceholder.Visibility = hasCover ? Visibility.Collapsed : Visibility.Visible;
        if (SquareStandbySleeve is not null)
        {
            SquareStandbySleeve.IsConnected = connected;
            SquareStandbySleeve.IsPlaying = playing;
            SquareStandbySleeve.HighContrastMode = SystemParameters.HighContrast;
            SquareStandbySleeve.TonearmEngagement = playing ? 1.0 : (connected ? 0.35 : 0.0);
        }
        SquarePlayPauseIcon.IsPlaying = playing;
        SquarePlayButton.IsEnabled = connected && snapshot.CanPlayPause;
        SquarePrevButton.IsEnabled = connected && snapshot.CanSkipPrevious;
        SquareNextButton.IsEnabled = connected && snapshot.CanSkipNext;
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

        if (syncAllStyles || _activeStyle == DesktopCardStyle.FlagshipWidescreen)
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

    private void SyncMultiStyleLyrics(
        LyricLine? prev,
        LyricLine? current,
        LyricLine? next,
        bool animateRoll,
        string fallbackCurrent)
    {
        var languageMode = SettingsManager.Current.LyricsLanguageMode;
        var prevView = LyricLanguagePresentationPolicy.ResolveLine(prev, languageMode);
        var curView = LyricLanguagePresentationPolicy.ResolveLine(current, languageMode);
        var nextView = LyricLanguagePresentationPolicy.ResolveLine(next, languageMode);

        string activePrimary = !string.IsNullOrWhiteSpace(curView.PrimaryText)
            ? curView.PrimaryText
            : (!string.IsNullOrWhiteSpace(nextView.PrimaryText) ? nextView.PrimaryText : fallbackCurrent);
        string activeSub = !string.IsNullOrWhiteSpace(curView.PrimaryText) ? curView.SecondaryText : string.Empty;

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
        WidePrevLyricButton.Visibility = !string.IsNullOrWhiteSpace(prevView.PrimaryText) ? Visibility.Visible : Visibility.Collapsed;
        WidePrevLyricButton.IsEnabled = _snapshot.CanSeek && prev is not null;

        WideCurrentLyricText.Text = activePrimary;
        WideCurrentSubText.Text = activeSub;
        WideCurrentSubText.Visibility = !string.IsNullOrWhiteSpace(activeSub) ? Visibility.Visible : Visibility.Collapsed;

        WideNextLyricText.Text = nextView.PrimaryText;
        WideNextSubText.Text = nextView.SecondaryText;
        WideNextSubText.Visibility = !string.IsNullOrWhiteSpace(nextView.SecondaryText) ? Visibility.Visible : Visibility.Collapsed;
        WideNextLyricButton.Visibility = !string.IsNullOrWhiteSpace(nextView.PrimaryText) ? Visibility.Visible : Visibility.Collapsed;
        WideNextLyricButton.IsEnabled = _snapshot.CanSeek && next is not null;

        // 3. Minimal Lyric Bar (crisp 2-line lyric focus, falling back cleanly to Title/Artist)
        bool hasRealLyric = _snapshot.IsConnected && !string.IsNullOrWhiteSpace(curView.PrimaryText);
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
            SquareLyricText.Text = !string.IsNullOrWhiteSpace(activeSub) && languageMode == LyricsLanguageMode.TranslationFirst
                ? activePrimary
                : activePrimary;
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
            var dur = TimeSpan.FromMilliseconds(drumEnabled ? 390 : 280);
            var subDur = TimeSpan.FromMilliseconds(drumEnabled ? 340 : 250);
            var ease = EaseOutLyricRoll;

            if (_activeStyle == DesktopCardStyle.PortraitVinyl)
            {
                var shiftAnim = new DoubleAnimation(drumEnabled ? 17 : 10, 0, dur) { EasingFunction = ease };
                var scaleAnim = new DoubleAnimation(drumEnabled ? 0.92 : 0.97, 1.0, dur) { EasingFunction = ease };
                Timeline.SetDesiredFrameRate(shiftAnim, fps);
                Timeline.SetDesiredFrameRate(scaleAnim, fps);
                LyricGlideShift.BeginAnimation(TranslateTransform.YProperty, shiftAnim);
                CurrentLyricScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
                CurrentLyricScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);

                if (CurrentSubLyricText.Visibility == Visibility.Visible)
                {
                    var subShift = new DoubleAnimation(drumEnabled ? 7 : 4, 0, subDur)
                    {
                        BeginTime = TimeSpan.FromMilliseconds(30),
                        EasingFunction = ease
                    };
                    Timeline.SetDesiredFrameRate(subShift, fps);
                    CurrentSubLyricShift.BeginAnimation(TranslateTransform.YProperty, subShift);
                }
            }
            else if (_activeStyle == DesktopCardStyle.FlagshipWidescreen)
            {
                var shiftAnim = new DoubleAnimation(drumEnabled ? 22 : 12, 0, dur) { EasingFunction = ease };
                var scaleAnim = new DoubleAnimation(drumEnabled ? 0.91 : 0.96, 1.0, dur) { EasingFunction = ease };
                Timeline.SetDesiredFrameRate(shiftAnim, fps);
                Timeline.SetDesiredFrameRate(scaleAnim, fps);
                WideLyricGlideShift.BeginAnimation(TranslateTransform.YProperty, shiftAnim);
                WideActiveLyricScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
                WideActiveLyricScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);

                if (WideCurrentSubText.Visibility == Visibility.Visible)
                {
                    var subShift = new DoubleAnimation(drumEnabled ? 8 : 4, 0, subDur)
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

    private void SyncMultiStyleFavorites(QQMusicFavoriteState state, bool liked, SolidColorBrush activeIconBrush, string tooltip)
    {
        var vis = state.IsVisible && _snapshot.IsConnected ? Visibility.Visible : Visibility.Collapsed;
        bool enabled = state.CanToggle || OpensFavoriteSetup(state.Phase, _snapshot.SourceId);
        double op = state.IsBusy && !state.PendingLiked.HasValue ? 0.7 : 1.0;

        ApplyStyleFavorite(WideFavoriteButton, WideFavoriteIcon, alwaysLightInk: false);
        ApplyStyleFavorite(BarFavoriteButton, BarFavoriteIcon, alwaysLightInk: false);
        ApplyStyleFavorite(SquareFavoriteButton, SquareFavoriteIcon, alwaysLightInk: true);

        void ApplyStyleFavorite(Wpf.Ui.Controls.Button btn, HiFiTransportIcon icon, bool alwaysLightInk)
        {
            btn.Visibility = vis;
            btn.IsEnabled = enabled;
            btn.Opacity = op;
            btn.ToolTip = tooltip;
            if (liked)
            {
                icon.Foreground = activeIconBrush;
                icon.Fill = activeIconBrush;
                icon.Opacity = 1.0;
            }
            else
            {
                icon.Foreground = alwaysLightInk ? SquareUnlikedFavoriteInkBrush : activeIconBrush;
                icon.Fill = Brushes.Transparent;
                icon.Opacity = 0.84;
            }
        }
    }

    private void SyncMultiStylePin(bool topmost)
    {
        var sym = topmost ? SymbolRegular.Pin20 : SymbolRegular.PinOff20;
        string tipKey = topmost ? "Loc.DesktopCard.Unpin" : "Loc.DesktopCard.Pin";
        string inkKey = topmost ? "HiFiDockInkStrongBrush" : "HiFiDockInkBrush";
        double iconOpacity = topmost ? 1.0 : 0.62;
        double pillOpacity = topmost ? 0.48 : 0.0;

        WidePinIcon.Symbol = sym;
        WidePinIcon.Filled = topmost;
        WidePinIcon.SetResourceReference(ForegroundProperty, inkKey);
        WidePinIcon.Opacity = iconOpacity;
        WidePinActiveBg.Opacity = pillOpacity;
        WidePinButton.SetResourceReference(ToolTipProperty, tipKey);

        BarPinIcon.Symbol = sym;
        BarPinIcon.Filled = topmost;
        BarPinIcon.SetResourceReference(ForegroundProperty, inkKey);
        BarPinIcon.Opacity = iconOpacity;
        BarPinActiveBg.Opacity = pillOpacity;
        BarPinButton.SetResourceReference(ToolTipProperty, tipKey);

        SquarePinIcon.Symbol = sym;
        SquarePinIcon.Filled = topmost;
        SquarePinIcon.Opacity = topmost ? 1.0 : 0.68;
        SquarePinActiveBg.Opacity = topmost ? 0.85 : 0.0;
        SquarePinButton.SetResourceReference(ToolTipProperty, tipKey);
    }

    private void SyncMultiStyleRepeat(MediaRepeatMode mode)
    {
        bool isOne = mode == MediaRepeatMode.One;
        bool active = mode is not (MediaRepeatMode.Off or MediaRepeatMode.Unavailable);
        WideRepeatIcon.IsRepeatOne = isOne;
        WideRepeatIcon.SetResourceReference(ForegroundProperty, active ? "HiFiDockInkStrongBrush" : "HiFiDockInkBrush");
        WideRepeatIcon.Opacity = active ? 1.0 : 0.56;
        WideRepeatActiveBg.Opacity = active ? 0.46 : 0.0;
    }

    private void SyncStyleSwitcherPopoverPalette(PanelColorFieldPolicy.ColorFieldPalette field)
    {
        bool light = field.IsLightSurface;
        TintResourceSolid("CardPopoverSurfaceBrush", light ? Color.FromArgb(0xF4, 0xFA, 0xFA, 0xFC) : Color.FromArgb(0xF2, 0x13, 0x17, 0x22));
        TintResourceSolid("CardPopoverBorderBrush", light ? Color.FromArgb(0x28, 0x18, 0x16, 0x14) : Color.FromArgb(0x32, 0xFF, 0xFF, 0xFF));
        TintResourceSolid("CardPopoverTileBgBrush", light ? Color.FromArgb(0x10, 0x18, 0x16, 0x14) : Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
        TintResourceSolid("CardPopoverTileActiveBgBrush", light ? Color.FromArgb(0x22, 0x18, 0x16, 0x14) : Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
        TintResourceSolid("CardPopoverTileActiveBorderBrush", light ? Alpha(field.DockInkStrong, 0x78) : Alpha(field.LyricPeak, 0x86));
        TintResourceSolid("CardPopoverInkStrongBrush", light ? Color.FromRgb(0x18, 0x18, 0x1B) : Color.FromRgb(0xF7, 0xF9, 0xFD));
        TintResourceSolid("CardPopoverInkMutedBrush", light ? Color.FromArgb(0x9E, 0x24, 0x24, 0x2A) : Color.FromArgb(0xA8, 0xC8, 0xD6, 0xEC));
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
            btn.BorderBrush = selected ? activeBorder : Brushes.Transparent;
        }
        MarkTile(PopStyleWide, DesktopCardStyle.FlagshipWidescreen);
        MarkTile(PopStylePortrait, DesktopCardStyle.PortraitVinyl);
        MarkTile(PopStyleBar, DesktopCardStyle.MinimalLyricBar);
        MarkTile(PopStyleSquare, DesktopCardStyle.SquareSleeve);

        PopLyricsToggleButton.Background = _lyricsVisible ? activeBg : normalBg;
        PopLyricsToggleButton.Foreground = _lyricsVisible ? strongInk : mutedInk;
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
        StyleSwitcherPopup.HorizontalOffset = -272;
        StyleSwitcherPopup.VerticalOffset = _activeStyle == DesktopCardStyle.MinimalLyricBar ? -8 : 8;
        StyleSwitcherPopup.IsOpen = true;
    }

    private void StyleChoice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DesktopCardStyle chosen }) return;
        StyleSwitcherPopup.IsOpen = false;
        if (chosen == _activeStyle) return;

        ApplyStyleAndScaleGeometry(chosen, _activeScale, _lyricsVisible, reposition: false);
        if (_isAutoSecondarySession)
            PlaceForAutoSecondarySession();
        UpdateTimingAndLyrics(forceLyricUpdate: true);

        _settingsUpdateInFlight = true;
        try
        {
            var current = SettingsManager.Current.DesktopCard;
            SettingsManager.SetDesktopCardSettings(_isAutoSecondarySession
                ? current with { Style = chosen }
                : current with
                {
                    Style = chosen,
                    Left = double.IsFinite(Left) ? Math.Round(Left, 1) : null,
                    Top = double.IsFinite(Top) ? Math.Round(Top, 1) : null
                });
        }
        finally
        {
            _settingsUpdateInFlight = false;
        }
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

        ApplyStyleAndScaleGeometry(_activeStyle, _activeScale, next, reposition: false);
        UpdateLyricsToggleTooltip(next);
        UpdateTimingAndLyrics(forceLyricUpdate: true);

        _settingsUpdateInFlight = true;
        try
        {
            SettingsManager.SetDesktopCardSettings(SettingsManager.Current.DesktopCard with { LyricsVisible = next });
        }
        finally
        {
            _settingsUpdateInFlight = false;
        }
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
        if (sender is not FrameworkElement grip || grip.Tag is not string edge)
            return;

        e.Handled = true;
        StyleSwitcherPopup.IsOpen = false;

        if (e.ClickCount >= 2)
        {
            ResetCardScaleToDefault();
            return;
        }

        _isResizing = true;
        _activeResizeGrip = grip;
        _resizeEdge = edge;
        _resizeStartScreenDip = GetScreenCursorDip();
        _resizeStartScale = _activeScale;

        double w = ActualWidth > 1 ? ActualWidth : _activeSpec.WindowWidth;
        double h = ActualHeight > 1 ? ActualHeight : _activeSpec.WindowHeight;
        _resizeAnchorLeft = Left + _activeSpec.ShadowMarginHorizontal;
        _resizeAnchorRight = Left + w - _activeSpec.ShadowMarginHorizontal;
        _resizeAnchorTop = Top + _activeSpec.ShadowMarginTop;
        _resizeAnchorBottom = Top + h - _activeSpec.ShadowMarginBottom;

        grip.CaptureMouse();
        ResizeCornerArc.Opacity = 0.85;
        ShowResizeScaleBadge(_activeScale);
    }

    private void ResizeGrip_MouseMove(object sender, MouseEventArgs e)
    {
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

        double baseW = Math.Max(60.0, _activeSpec.BaseWidth);
        double baseH = Math.Max(40.0, _activeSpec.BaseHeight);

        double signedScaleDelta = _resizeEdge switch
        {
            "Right" => dx / baseW,
            "Left" => -dx / baseW,
            "Bottom" => dy / baseH,
            "Top" => -dy / baseH,
            "BottomRight" => Math.Abs(dx / baseW) >= Math.Abs(dy / baseH) ? dx / baseW : dy / baseH,
            "TopLeft" => Math.Abs(dx / baseW) >= Math.Abs(dy / baseH) ? -dx / baseW : -dy / baseH,
            "TopRight" => Math.Abs(dx / baseW) >= Math.Abs(dy / baseH) ? dx / baseW : -dy / baseH,
            "BottomLeft" => Math.Abs(dx / baseW) >= Math.Abs(dy / baseH) ? -dx / baseW : dy / baseH,
            _ => 0.0
        };

        double targetScale = Math.Clamp(
            _resizeStartScale + signedScaleDelta,
            DesktopCardSettings.MinimumScale,
            DesktopCardSettings.MaximumScale);

        // Subtle magnetic detent at native 100% so users can effortlessly return to crisp 1:1 scale.
        if (Math.Abs(targetScale - DesktopCardSettings.DefaultScale) < 0.015)
            targetScale = DesktopCardSettings.DefaultScale;

        if (Math.Abs(targetScale - _activeScale) < 0.002)
            return;

        ApplyStyleAndScaleGeometry(_activeStyle, targetScale, _lyricsVisible, reposition: false);

        // Lock opposite anchor edge/corner so the anchored side stays rock-solid with zero pixel drift.
        bool anchorRightEdge = _resizeEdge is "Left" or "TopLeft" or "BottomLeft";
        bool anchorBottomEdge = _resizeEdge is "Top" or "TopLeft" or "TopRight";

        Left = anchorRightEdge
            ? _resizeAnchorRight + _activeSpec.ShadowMarginHorizontal - _activeSpec.WindowWidth
            : _resizeAnchorLeft - _activeSpec.ShadowMarginHorizontal;

        Top = anchorBottomEdge
            ? _resizeAnchorBottom + _activeSpec.ShadowMarginBottom - _activeSpec.WindowHeight
            : _resizeAnchorTop - _activeSpec.ShadowMarginTop;

        ShowResizeScaleBadge(_activeScale);
    }

    private void ResizeGrip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isResizing) return;
        e.Handled = true;
        FinishActiveResize(persist: true);
    }

    private void ResizeGrip_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_isResizing) return;
        FinishActiveResize(persist: true);
    }

    private void CancelActiveResize() => FinishActiveResize(persist: false);

    private void FinishActiveResize(bool persist)
    {
        bool wasResizing = _isResizing;
        _isResizing = false;

        if (_activeResizeGrip is { IsMouseCaptured: true } grip)
            grip.ReleaseMouseCapture();
        _activeResizeGrip = null;

        HideResizeScaleBadge();
        if (!IsMouseOver)
            GlassControlMotion.Animate(ResizeCornerArc, OpacityProperty, 0.0, TimeSpan.FromMilliseconds(200), SystemParameters.ClientAreaAnimation);
        else
            GlassControlMotion.Animate(ResizeCornerArc, OpacityProperty, 0.42, TimeSpan.FromMilliseconds(160), SystemParameters.ClientAreaAnimation);

        if (!wasResizing || !persist || _isClosing)
            return;

        if (!_isAutoSecondarySession)
            EnsurePlacementOnVisibleWorkArea();
        _settingsUpdateInFlight = true;
        try
        {
            double roundedScale = Math.Round(_activeScale, 3);
            var current = SettingsManager.Current.DesktopCard;
            SettingsManager.SetDesktopCardSettings(_isAutoSecondarySession
                ? current with { Scale = roundedScale }
                : current with
                {
                    Scale = roundedScale,
                    Left = double.IsFinite(Left) ? Math.Round(Left, 1) : null,
                    Top = double.IsFinite(Top) ? Math.Round(Top, 1) : null
                });
        }
        finally
        {
            _settingsUpdateInFlight = false;
        }
    }

    private void ResetCardScaleToDefault()
    {
        if (Math.Abs(_activeScale - DesktopCardSettings.DefaultScale) < 0.002)
            return;

        double centerX = Left + (ActualWidth > 1 ? ActualWidth : _activeSpec.WindowWidth) * 0.5;
        double centerY = Top + (ActualHeight > 1 ? ActualHeight : _activeSpec.WindowHeight) * 0.5;

        ApplyStyleAndScaleGeometry(_activeStyle, DesktopCardSettings.DefaultScale, _lyricsVisible, reposition: false);
        if (_isAutoSecondarySession)
        {
            PlaceForAutoSecondarySession();
        }
        else
        {
            Left = centerX - _activeSpec.WindowWidth * 0.5;
            Top = centerY - _activeSpec.WindowHeight * 0.5;
            EnsurePlacementOnVisibleWorkArea();
        }

        _settingsUpdateInFlight = true;
        try
        {
            var current = SettingsManager.Current.DesktopCard;
            SettingsManager.SetDesktopCardSettings(_isAutoSecondarySession
                ? current with { Scale = DesktopCardSettings.DefaultScale }
                : current with
                {
                    Scale = DesktopCardSettings.DefaultScale,
                    Left = double.IsFinite(Left) ? Math.Round(Left, 1) : null,
                    Top = double.IsFinite(Top) ? Math.Round(Top, 1) : null
                });
        }
        finally
        {
            _settingsUpdateInFlight = false;
        }
    }

    private void ShowResizeScaleBadge(double scale)
    {
        ResizeScaleBadgeText.Text = string.Format(CultureInfo.InvariantCulture, "{0:0}%", Math.Round(scale * 100.0));
        ResizeScaleBadge.Visibility = Visibility.Visible;
        ResizeScaleBadge.Opacity = 1.0;
    }

    private void HideResizeScaleBadge()
    {
        ResizeScaleBadge.Opacity = 0.0;
        ResizeScaleBadge.Visibility = Visibility.Collapsed;
    }

    private void WideArtworkHoverChanged(object sender, MouseEventArgs e)
    {
        bool show = WideArtworkPlaybackButton.IsEnabled && WideArtworkPlaybackButton.IsMouseOver;
        GlassControlMotion.Animate(WideArtworkHoverOverlay, OpacityProperty, show ? 1.0 : 0.0, TimeSpan.FromMilliseconds(160), SystemParameters.ClientAreaAnimation);
    }

    private void BarArtworkHoverChanged(object sender, MouseEventArgs e)
    {
        bool show = BarPlayButton.IsEnabled && (sender as UIElement)?.IsMouseOver == true;
        GlassControlMotion.Animate(BarArtworkHoverOverlay, OpacityProperty, show ? 1.0 : 0.0, TimeSpan.FromMilliseconds(140), SystemParameters.ClientAreaAnimation);
    }

    private void HairlineProgress_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement host || !_snapshot.IsConnected || !_snapshot.CanSeek || _snapshot.Duration <= 0.1 || host.ActualWidth <= 1)
            return;

        _activeHairlineProgressHost = host;
        _isSeeking = true;
        ApplyHairlineSeekPreview(host, e.GetPosition(host).X);
        host.CaptureMouse();
    }

    private void HairlineProgress_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isSeeking || !ReferenceEquals(sender, _activeHairlineProgressHost) || sender is not FrameworkElement host || host.ActualWidth <= 1)
            return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            CancelActiveHairlineSeek();
            return;
        }

        ApplyHairlineSeekPreview(host, e.GetPosition(host).X);
    }

    private async void HairlineProgress_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement host)
        {
            CancelActiveHairlineSeek();
            return;
        }

        bool wasCapturedHost = ReferenceEquals(_activeHairlineProgressHost, host);
        _activeHairlineProgressHost = null;
        _isSeeking = false;
        if (host.IsMouseCaptured)
            host.ReleaseMouseCapture();

        if (!wasCapturedHost)
            return;
        if (!_snapshot.IsConnected || !_snapshot.CanSeek || _snapshot.Duration <= 0.1 || host.ActualWidth <= 1)
            return;

        double ratio = ApplyHairlineSeekPreview(host, e.GetPosition(host).X);
        await _mediaSessionService.SeekAsync(ratio * _snapshot.Duration);
    }

    private void HairlineProgress_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (ReferenceEquals(sender, _activeHairlineProgressHost))
        {
            _activeHairlineProgressHost = null;
            _isSeeking = false;
        }
    }

    private void CancelActiveHairlineSeek()
    {
        var host = _activeHairlineProgressHost;
        _activeHairlineProgressHost = null;
        if (host is not null)
        {
            _isSeeking = false;
            if (host.IsMouseCaptured)
                host.ReleaseMouseCapture();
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
