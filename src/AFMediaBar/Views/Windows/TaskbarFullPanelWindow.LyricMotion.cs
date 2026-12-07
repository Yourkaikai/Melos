using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Components;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarFullPanelWindow
{
    private LyricLine? _panelLyricLine;
    private LyricDocument? _panelLyricDocument;
    private double _panelLyricLastPosition;
    private string? _panelLyricTrackTitle;
    private string? _panelLyricTrackArtist;
    private string? _panelLyricSourceId;
    private readonly TranslateTransform _panelActiveLyricShift = new();
    private readonly ScaleTransform _panelPrevLyricScale = new();
    private readonly ScaleTransform _panelNextLyricScale = new();
    private BlurEffect? _prevDrumBlur;
    private BlurEffect? _activeDrumBlur;
    private BlurEffect? _nextDrumBlur;
    private BlurEffect? _next2DrumBlur;
    private BlurEffect? _departingDrumBlur;
    private bool _prevDrumHovered;
    private bool _nextDrumHovered;
    private bool _next2DrumHovered;
    private double _drumRidgeBaseOpacity = 0.11;
    private PanelLyricGlide? _panelLyricGlide;
    private bool _panelLyricRenderingSubscribed;
    private bool _panelLyricMotionDisposed;

    private readonly record struct LyricPose(
        double Y,
        double Scale = 1,
        double Opacity = 1,
        double StartAngle = 0,
        double EndAngle = 0);
    private sealed record DepartingLyricPose(string Text, double StartY, double TravelY, double StartOpacity);
    private sealed record PanelLyricGlide(
        long StartedAt, double Duration, LyricPose Active, Color PreviewColor,
        LyricPose Previous, LyricPose Next, LyricPose Next2, double TranslationClearance,
        bool PreviewEntry = false, int Direction = 1, DepartingLyricPose? Departing = null);

    private double EffectiveDrumStrength =>
        ResolvePanelMotion().UseDecorativeEffects && !SystemParameters.HighContrast
            ? Math.Clamp(PanelMotionStrength, 0.0, 1.0)
            : 0.0;

    private void InitializePanelLyricMotion()
    {
        IsVisibleChanged += PanelLyricMotion_VisibilityChanged;
        LyricRowsHost.SizeChanged += LyricRowsHost_SizeChanged;
        MelodyStage.PreviousLyricRow = PrevLyricHost;
        KineticLyricStage.RenderTransform = _panelActiveLyricShift;
        PanelPrevLyric.RenderTransform = _panelPrevLyricScale;
        PanelNextLyric.RenderTransform = _panelNextLyricScale;
        PanelPrevLyric.RenderTransformOrigin = new Point(0, 0.5);
        PanelNextLyric.RenderTransformOrigin = new Point(0, 0.5);
        if (PanelDepartingLyricHost is not null)
            PanelDepartingLyricHost.RenderTransformOrigin = new Point(0, 0.5);

        // Cache the reusable Gaussian blur instances and detach whenever radius == 0 so active text stays native-sharp.
        _prevDrumBlur = PrevLyricBlur;
        _activeDrumBlur = ActiveLyricBlur;
        _nextDrumBlur = NextLyricBlur;
        _next2DrumBlur = Next2LyricBlur;
        _departingDrumBlur = PanelDepartingLyricBlur;
        if (PanelLyricViewport is not null)
            PanelLyricViewport.Effect = null;

        WireContextLyricHover(PanelPrevLyricButton, PrevLyricHost, PrevLyricDrumScale, PrevLyricShift, _prevDrumBlur,
            LyricDrumProjectionPolicy.PreviousRestAngleDegrees, restOpacity: 0.65, hoverOpacity: 0.94,
            setHovered: hovered => _prevDrumHovered = hovered);
        WireContextLyricHover(PanelNextLyricButton, NextLyricHost, NextLyricDrumScale, NextLyricShift, _nextDrumBlur,
            LyricDrumProjectionPolicy.NextRestAngleDegrees, restOpacity: 0.70, hoverOpacity: 0.96,
            setHovered: hovered => _nextDrumHovered = hovered);
        WireContextLyricHover(PanelNext2LyricButton, Next2LyricHost, Next2LyricDrumScale, Next2LyricShift, _next2DrumBlur,
            LyricDrumProjectionPolicy.Next2RestAngleDegrees, restOpacity: 0.56, hoverOpacity: 0.88,
            setHovered: hovered => _next2DrumHovered = hovered);

        ApplyRestingDrumGeometry();
        SyncLyricDrumAccentsTheme(_activeColorField, animate: false, TimeSpan.Zero);
    }

    private void LyricRowsHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ShowsMelody && EmphasizesNextLyric)
            MelodyStage?.InvalidateVisual();
    }

    private void WireContextLyricHover(
        Button? button,
        FrameworkElement? host,
        ScaleTransform? drumScale,
        TranslateTransform? shift,
        BlurEffect? blur,
        double restAngleDegrees,
        double restOpacity,
        double hoverOpacity,
        Action<bool> setHovered)
    {
        if (button is null) return;
        void RestoreRest()
        {
            setHovered(false);
            bool animate = ResolvePanelMotion().UseTransitions;
            GlassControlMotion.Animate(button, UIElement.OpacityProperty, restOpacity,
                TimeSpan.FromMilliseconds(210), animate);
            if (_panelLyricGlide is not null)
                return;
            var pose = LyricDrumProjectionPolicy.Evaluate(restAngleDegrees, EffectiveDrumStrength, EffectiveDrumStrength > 0.01);
            AnimateDrumRowToPose(host, drumScale, shift, blur, pose, TimeSpan.FromMilliseconds(210), animate);
        }
        button.MouseEnter += (_, _) =>
        {
            if (!button.IsEnabled || (button == PanelNextLyricButton && EmphasizesNextLyric)) return;
            setHovered(true);
            bool animate = ResolvePanelMotion().UseTransitions;
            GlassControlMotion.Animate(button, UIElement.OpacityProperty, hoverOpacity,
                TimeSpan.FromMilliseconds(160), animate);
            if (_panelLyricGlide is not null)
                return;
            // Hover rack-focus: lean the hovered row slightly forward off the curved drum and clear blur to 0.
            var sharpPose = new LyricDrumSlotPose(ScaleX: 1.0, ScaleY: 1.0, OffsetX: 0.0, Opacity: 1.0, BlurRadius: 0.0);
            AnimateDrumRowToPose(host, drumScale, shift, blur, sharpPose, TimeSpan.FromMilliseconds(160), animate);
        };
        button.MouseLeave += (_, _) => RestoreRest();
        button.IsEnabledChanged += (_, _) =>
        {
            if (!button.IsEnabled) RestoreRest();
        };
    }

    private static void AnimateDrumRowToPose(
        FrameworkElement? host,
        ScaleTransform? drumScale,
        TranslateTransform? shift,
        BlurEffect? blur,
        LyricDrumSlotPose pose,
        TimeSpan duration,
        bool animate)
    {
        if (drumScale is not null)
        {
            GlassControlMotion.Animate(drumScale, ScaleTransform.ScaleXProperty, pose.ScaleX, duration, animate);
            GlassControlMotion.Animate(drumScale, ScaleTransform.ScaleYProperty, pose.ScaleY, duration, animate);
        }
        if (shift is not null)
            GlassControlMotion.Animate(shift, TranslateTransform.XProperty, pose.OffsetX, duration, animate);
        ApplyDrumBlur(host, blur, pose.BlurRadius);
    }

    private static void ApplyDrumBlur(FrameworkElement? host, BlurEffect? blur, double radius)
    {
        if (host is null || blur is null) return;
        if (radius <= 0.05)
        {
            if (!ReferenceEquals(host.Effect, null))
                host.Effect = null;
            if (blur.Radius != 0)
                blur.Radius = 0;
            return;
        }
        blur.Radius = radius;
        if (!ReferenceEquals(host.Effect, blur))
            host.Effect = blur;
    }

    private static void ApplyDrumPoseImmediate(
        FrameworkElement? host,
        ScaleTransform? drumScale,
        TranslateTransform? shift,
        BlurEffect? blur,
        LyricDrumSlotPose pose)
    {
        if (drumScale is not null)
        {
            GlassControlMotion.Cancel(drumScale, ScaleTransform.ScaleXProperty);
            GlassControlMotion.Cancel(drumScale, ScaleTransform.ScaleYProperty);
            drumScale.ScaleX = pose.ScaleX;
            drumScale.ScaleY = pose.ScaleY;
        }
        if (shift is not null)
        {
            GlassControlMotion.Cancel(shift, TranslateTransform.XProperty);
            shift.X = pose.OffsetX;
        }
        ApplyDrumBlur(host, blur, pose.BlurRadius);
    }

    private void ApplyRestingDrumGeometry()
    {
        double strength = EffectiveDrumStrength;
        bool allowBlur = strength > 0.01;

        var activePose = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.ActiveRestAngleDegrees, strength, allowBlur);
        ApplyDrumPoseImmediate(PanelLyricViewport, ActiveLyricDrumScale, _panelActiveLyricShift, _activeDrumBlur, activePose);

        if (!_prevDrumHovered)
        {
            var prevPose = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.PreviousRestAngleDegrees, strength, allowBlur);
            ApplyDrumPoseImmediate(PrevLyricHost, PrevLyricDrumScale, PrevLyricShift, _prevDrumBlur, prevPose);
        }
        if (!_nextDrumHovered)
        {
            var nextPose = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.NextRestAngleDegrees, strength, allowBlur);
            ApplyDrumPoseImmediate(NextLyricHost, NextLyricDrumScale, NextLyricShift, _nextDrumBlur, nextPose);
        }
        if (!_next2DrumHovered)
        {
            var next2Pose = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.Next2RestAngleDegrees, strength, allowBlur);
            ApplyDrumPoseImmediate(Next2LyricHost, Next2LyricDrumScale, Next2LyricShift, _next2DrumBlur, next2Pose);
        }

        if (DrumFocusRidgeGlow is not null)
            DrumFocusRidgeGlow.Opacity = _drumRidgeBaseOpacity * Math.Max(0.45, strength);

        SyncDrumOpticalVisibility();
    }

    private void SyncDrumOpticalVisibility()
    {
        if (DrumOpticalAccentsHost is null) return;
        bool hasLyrics = _panelLyricDocument is { Lines.Count: > 0 } &&
            (_panelLyricLine is not null || _panelLyricRows.Next is not null || ShowsMelody);
        bool show = PanelPreferences.LyricsVisible &&
            MediaControlsSection.Visibility == Visibility.Visible &&
            hasLyrics &&
            !SystemParameters.HighContrast &&
            EffectiveDrumStrength > 0.01;
        DrumOpticalAccentsHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SyncLyricDrumAccentsTheme(PanelColorFieldPolicy.ColorFieldPalette field, bool animate, TimeSpan duration)
    {
        if (DrumTopHairline is null || DrumBottomHairline is null || DrumFocusRidgeGlow is null)
            return;

        bool light = field.IsLightSurface;
        Color filamentColor = light
            ? field.DockInk
            : Mix(field.LyricPeak, Colors.White, 0.58);
        Color ridgeColor = light
            ? Mix(field.FieldStart, Colors.White, 0.55)
            : Mix(field.LyricPeak, Colors.White, 0.42);

        static LinearGradientBrush BuildFilamentBrush(Color c, byte peakAlpha, byte midAlpha) =>
            new(new GradientStopCollection
            {
                new(Alpha(c, 0x00), 0.00),
                new(Alpha(c, peakAlpha), 0.14),
                new(Alpha(c, midAlpha), 0.58),
                new(Alpha(c, 0x00), 1.00)
            }, new Point(0, 0.5), new Point(1, 0.5));

        var topBrush = BuildFilamentBrush(filamentColor, light ? (byte)0x84 : (byte)0xD8, light ? (byte)0x30 : (byte)0x4C);
        topBrush.Freeze();
        DrumTopHairline.Background = topBrush;

        var bottomBrush = BuildFilamentBrush(filamentColor, light ? (byte)0x78 : (byte)0xCC, light ? (byte)0x2A : (byte)0x44);
        bottomBrush.Freeze();
        DrumBottomHairline.Background = bottomBrush;

        var ridgeBrush = new RadialGradientBrush
        {
            Center = new Point(0.26, 0.5),
            GradientOrigin = new Point(0.22, 0.5),
            RadiusX = 0.64,
            RadiusY = 0.58,
            GradientStops = new GradientStopCollection
            {
                new(Alpha(ridgeColor, light ? (byte)0x58 : (byte)0x78), 0.00),
                new(Alpha(ridgeColor, light ? (byte)0x1E : (byte)0x26), 0.48),
                new(Alpha(ridgeColor, 0x00), 1.00)
            }
        };
        ridgeBrush.Freeze();
        DrumFocusRidgeGlow.Background = ridgeBrush;

        _drumRidgeBaseOpacity = light ? 0.16 : 0.12;
        double strength = EffectiveDrumStrength;
        GlassControlMotion.Animate(DrumTopHairline, UIElement.OpacityProperty,
            (light ? 0.22 : 0.24) * Math.Max(0.5, strength), duration, animate);
        GlassControlMotion.Animate(DrumBottomHairline, UIElement.OpacityProperty,
            (light ? 0.20 : 0.22) * Math.Max(0.5, strength), duration, animate);
        if (_panelLyricGlide is null)
            GlassControlMotion.Animate(DrumFocusRidgeGlow, UIElement.OpacityProperty,
                _drumRidgeBaseOpacity * Math.Max(0.45, strength), duration, animate);

        ApplyRestingDrumGeometry();
    }

    private bool PanelLyricPlaying => _toggleLatched ? _latchedPlaying : _snapshot.IsPlaying;

    private bool PanelLyricSeeking => _isSeeking || _isKeyboardSeeking || _seekConfirmation.IsPending;

    private bool PanelLyricCanGlide => IsVisible && LiveLyricsCard.IsVisible &&
        ResolvePanelMotion().UseDecorativeEffects && PanelMotionStrength > 0 && !SystemParameters.HighContrast;

    private double LyricCenter(FrameworkElement element) =>
        element.TranslatePoint(new Point(0, element.ActualHeight / 2), LyricTheaterRoot).Y;

    private void PresentPanelLyric(
        string text,
        LyricLine? line,
        PanelLyricRows rows,
        bool advance,
        bool previewEntry = false,
        int direction = 1,
        bool smoothJump = false)
    {
        bool animate = (advance || previewEntry || smoothJump) && PanelLyricCanGlide && line is not null;
        int flowDir = direction < 0 ? -1 : 1;
        bool forwardStep = animate && advance && !previewEntry && flowDir > 0;
        bool backwardStep = animate && advance && !previewEntry && flowDir < 0;

        bool carryPrevious = forwardStep && rows.Previous is not null && rows.Previous == _panelLyricLine;
        bool carryNextFromNext2 = forwardStep && rows.Next is not null && rows.Next == _panelLyricRows.Next2;
        bool carryNextFromOldActive = backwardStep && rows.Next is not null && rows.Next == _panelLyricLine;
        bool carryNext2FromOldNext = backwardStep && rows.Next2 is not null && rows.Next2 == _panelLyricRows.Next;

        double previewY = animate ? LyricCenter(flowDir > 0 ? PanelNextLyric : PanelPrevLyric) : 0;
        double previewFontSize = flowDir > 0
            ? PanelNextLyric.FontSize * _panelNextLyricScale.ScaleY
            : PanelPrevLyric.FontSize * _panelPrevLyricScale.ScaleY;
        double oldActiveY = (carryPrevious || carryNextFromOldActive) ? LyricCenter(KineticLyricStage) : 0;
        double oldActiveFontSize = KineticLyricStage.DisplayedFontSize;
        double oldFollowingY = carryNextFromNext2 ? LyricCenter(PanelNext2Lyric) : 0;
        double oldNextY = carryNext2FromOldNext ? LyricCenter(PanelNextLyric) : 0;
        double oldFollowingOpacity = PanelNext2LyricButton.Opacity * Next2LyricHost.Opacity;
        double previewOpacity = flowDir > 0
            ? PanelNextLyricButton.Opacity * NextLyricHost.Opacity
            : PanelPrevLyricButton.Opacity * PrevLyricHost.Opacity;

        // 顺播切行时抓取即将离场的上一句作为顶部幽灵行，让它柔和向上浮出消散，不再凭空闪没。
        // Capture the retiring top lyric line as an upward-floating ghost so no line ever pops out of existence.
        DepartingLyricPose? departing = null;
        if (forwardStep && !string.IsNullOrWhiteSpace(PanelPrevLyric.Text) && PanelPrevLyricButton.Visibility == Visibility.Visible)
        {
            double prevTopY = PrevLyricHost.TranslatePoint(new Point(0, 0), LyricLinesFadeHost).Y;
            departing = new DepartingLyricPose(
                PanelPrevLyric.Text,
                prevTopY,
                -22.0 * Math.Max(0.65, PanelMotionStrength),
                PanelPrevLyricButton.Opacity * PrevLyricHost.Opacity);
        }

        var previewSource = flowDir > 0 ? PanelNextLyric : PanelPrevLyric;
        Color previewColor = previewSource.Foreground is SolidColorBrush brush
            ? Color.FromArgb((byte)Math.Round(brush.Color.A * brush.Opacity * previewOpacity),
                brush.Color.R, brush.Color.G, brush.Color.B)
            : Color.FromArgb((byte)Math.Round(255 * previewOpacity), 255, 255, 255);

        SettlePanelLyricTransition();
        PanelCurrentLyric.Text = text;
        ApplyContextLyricLines(rows, line);
        KineticLyricStage.SetLine(text, isPlaceholder: line is null, timing: line);

        if (!animate || line is null)
        {
            ApplyRestingDrumGeometry();
            return;
        }

        // Release any lingering clearance or arrival clock animations so lyric glide writes are never overridden
        SettlePanelLyricRowsOpacity();
        ClearPanelClockAnimation(LiveLyricsCard, OpacityProperty);
        LiveLyricsCard.Opacity = 1.0;
        LiveLyricsCard.IsHitTestVisible = true;
        if (!previewEntry)
        {
            ClearPanelClockAnimation(PrevLyricHost, OpacityProperty);
            ClearPanelClockAnimation(NextLyricHost, OpacityProperty);
            ClearPanelClockAnimation(Next2LyricHost, OpacityProperty);
            ClearPanelClockAnimation(PanelTranslationLyric, OpacityProperty);
            ClearPanelClockAnimation(NextLyricShift, TranslateTransform.YProperty);
            ClearPanelClockAnimation(PrevLyricDrumScale, ScaleTransform.ScaleXProperty);
            ClearPanelClockAnimation(PrevLyricDrumScale, ScaleTransform.ScaleYProperty);
            ClearPanelClockAnimation(PrevLyricShift, TranslateTransform.XProperty);
            ClearPanelClockAnimation(NextLyricDrumScale, ScaleTransform.ScaleXProperty);
            ClearPanelClockAnimation(NextLyricDrumScale, ScaleTransform.ScaleYProperty);
            ClearPanelClockAnimation(NextLyricShift, TranslateTransform.XProperty);
            ClearPanelClockAnimation(Next2LyricDrumScale, ScaleTransform.ScaleXProperty);
            ClearPanelClockAnimation(Next2LyricDrumScale, ScaleTransform.ScaleYProperty);
            ClearPanelClockAnimation(Next2LyricShift, TranslateTransform.XProperty);
        }

        // Measure the resting positions after layout. Adding or removing a translation can move
        // every row, and an interrupted handoff starts from the positions already on screen.
        LyricTheaterRoot.UpdateLayout();
        double strength = PanelMotionStrength;
        double baseDuration = previewEntry
            ? 0.36 + 0.12 * strength
            : smoothJump
                ? 0.38 + 0.12 * strength
                : 0.42 + 0.16 * strength;
        double lineSpan = Math.Max(0.24, (line.End - line.Start) * 0.92);
        double duration = previewEntry || smoothJump
            ? baseDuration
            : Math.Max(0.20, Math.Min(baseDuration, lineSpan));
        double activeY = LyricCenter(KineticLyricStage);
        double translationClearance = !previewEntry && PanelTranslationLyric.IsVisible
            ? PanelTranslationLyric.TranslatePoint(new Point(), LyricTheaterRoot).Y - activeY - KineticLyricStage.ActualHeight / 2
            : 0;

        double activeStartAngle = smoothJump
            ? flowDir * 44.0
            : flowDir > 0
                ? LyricDrumProjectionPolicy.NextRestAngleDegrees
                : LyricDrumProjectionPolicy.PreviousRestAngleDegrees;

        LyricPose activePose = smoothJump
            ? new LyricPose(flowDir * 20 * strength, Math.Clamp(0.86, 0.72, 1), Opacity: 0.28,
                StartAngle: activeStartAngle, EndAngle: LyricDrumProjectionPolicy.ActiveRestAngleDegrees)
            : new LyricPose(previewY - activeY,
                Math.Clamp(previewFontSize / KineticLyricStage.CurrentFontSize, 0.58, 1),
                StartAngle: activeStartAngle, EndAngle: LyricDrumProjectionPolicy.ActiveRestAngleDegrees);

        LyricPose prevPose = carryPrevious
            ? new LyricPose(oldActiveY - LyricCenter(PanelPrevLyric),
                Math.Clamp(oldActiveFontSize / PanelPrevLyric.FontSize, 0.92, 1.42),
                StartAngle: LyricDrumProjectionPolicy.ActiveRestAngleDegrees,
                EndAngle: LyricDrumProjectionPolicy.PreviousRestAngleDegrees)
            : new LyricPose(flowDir * 16 * strength, Scale: 0.94, Opacity: 0,
                StartAngle: flowDir > 0 ? -18.0 : LyricDrumProjectionPolicy.DepartingEndAngleDegrees,
                EndAngle: LyricDrumProjectionPolicy.PreviousRestAngleDegrees);

        LyricPose nextPose = carryNextFromNext2
            ? new LyricPose(oldFollowingY - LyricCenter(PanelNextLyric),
                PanelNext2Lyric.FontSize / PanelNextLyric.FontSize,
                Math.Clamp(oldFollowingOpacity / Math.Max(0.01, PanelNextLyricButton.Opacity), 0, 1),
                StartAngle: LyricDrumProjectionPolicy.Next2RestAngleDegrees,
                EndAngle: LyricDrumProjectionPolicy.NextRestAngleDegrees)
            : carryNextFromOldActive
                ? new LyricPose(oldActiveY - LyricCenter(PanelNextLyric),
                    Math.Clamp(oldActiveFontSize / PanelNextLyric.FontSize, 0.92, 1.42),
                    StartAngle: LyricDrumProjectionPolicy.ActiveRestAngleDegrees,
                    EndAngle: LyricDrumProjectionPolicy.NextRestAngleDegrees)
                : new LyricPose(flowDir * 22 * strength, Scale: 0.95, Opacity: 0,
                    StartAngle: flowDir > 0 ? LyricDrumProjectionPolicy.Next2RestAngleDegrees : 16.0,
                    EndAngle: LyricDrumProjectionPolicy.NextRestAngleDegrees);

        LyricPose next2Pose = carryNext2FromOldNext
            ? new LyricPose(oldNextY - LyricCenter(PanelNext2Lyric),
                PanelNextLyric.FontSize / PanelNext2Lyric.FontSize,
                StartAngle: LyricDrumProjectionPolicy.NextRestAngleDegrees,
                EndAngle: LyricDrumProjectionPolicy.Next2RestAngleDegrees)
            : new LyricPose(flowDir * 24 * strength, Opacity: 0,
                StartAngle: flowDir > 0 ? LyricDrumProjectionPolicy.EmergingStartAngleDegrees : LyricDrumProjectionPolicy.NextRestAngleDegrees,
                EndAngle: LyricDrumProjectionPolicy.Next2RestAngleDegrees);

        if (departing is not null && PanelDepartingLyric is not null && PanelDepartingLyricHost is not null)
        {
            PanelDepartingLyric.Text = departing.Text;
            PanelDepartingLyricHost.Visibility = Visibility.Visible;
        }

        _panelLyricGlide = new PanelLyricGlide(Stopwatch.GetTimestamp(), duration,
            activePose,
            previewColor,
            prevPose,
            nextPose,
            next2Pose,
            translationClearance,
            previewEntry,
            flowDir,
            departing);
        ApplyPanelLyricGlide(_panelLyricGlide, 0);
        SyncDrumOpticalVisibility();
    }

    /// <summary>
    /// 轻欠阻尼物理弹簧进度曲线：t=0 时恒为 0，t=1 时恒为 1，末端带有约 3.2% 的柔和浮托回弹，
    /// 让歌词逐行上浮时拥有 Apple Music / 灵动岛般的流体物理手感。
    /// Lightly underdamped physical spring curve: exact 0 at t=0, exact 1 at t=1, with ~3.2% buoyant settle.
    /// </summary>
    internal static double EvaluateLyricSpringProgress(double t)
    {
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        // Damped harmonic spring: 1 - exp(-6.8 t) * (cos(4.8 t) + 0.55 * sin(4.8 t)), normalized cleanly to reach 1 at t=1.
        const double decay = 6.8;
        const double omega = 4.8;
        const double coeff = 0.55;
        double raw = 1.0 - Math.Exp(-decay * t) * (Math.Cos(omega * t) + coeff * Math.Sin(omega * t));
        double end = 1.0 - Math.Exp(-decay) * (Math.Cos(omega) + coeff * Math.Sin(omega));
        return raw / end;
    }

    private static double EvaluateStaggeredSpring(double globalTime, double delayFraction)
    {
        if (globalTime <= delayFraction) return 0;
        if (globalTime >= 1) return 1;
        double local = (globalTime - delayFraction) / (1.0 - delayFraction);
        return EvaluateLyricSpringProgress(local);
    }

    private static double EvaluateStaggeredEaseOut(double globalTime, double delayFraction)
    {
        if (globalTime <= delayFraction) return 0;
        if (globalTime >= 1) return 1;
        double local = (globalTime - delayFraction) / (1.0 - delayFraction);
        double inv = 1.0 - local;
        return 1.0 - inv * inv * inv;
    }

    private void ApplyPanelLyricGlide(PanelLyricGlide glide, double time)
    {
        double clamped = Math.Clamp(time, 0, 1);
        bool forward = glide.Direction >= 0;
        double drumStrength = EffectiveDrumStrength;
        bool allowBlur = drumStrength > 0.01;

        // 波浪式错峰级联：顺播从上到下依次滚入滚筒，回播从下到上自然倒卷。
        // Staggered wave cascade along the 3D optical cylinder: top-to-bottom on forward advance, bottom-to-top on rewind.
        double prevDelay = forward ? 0.00 : 0.20;
        double activeDelay = 0.05;
        double nextDelay = forward ? 0.13 : 0.08;
        double next2Delay = forward ? 0.21 : 0.00;

        double activeSpring = EvaluateStaggeredSpring(clamped, activeDelay);
        double activeRemaining = 1.0 - activeSpring;
        double focusEase = EvaluateStaggeredEaseOut(clamped, activeDelay);

        // 主唱行沿柱面从俯仰角滚升至 0° 焦点中脊：景深迅速合焦至 0px，同时在落位处泛起一抹克制的光脊微光。
        // Active line rolls onto the 0° focal ridge with optical rack-focus (blur → 0) and a gentle ridge crest glow.
        double crest = Math.Sin(Math.PI * Math.Clamp((clamped - 0.16) / 0.74, 0, 1));
        double buoyantLift = glide.PreviewEntry ? 0 : 0.018 * PanelMotionStrength * crest;
        double activeScale = Math.Max(0.55, 1.0 + (glide.Active.Scale - 1.0) * activeRemaining + buoyantLift);

        double activeAngle = glide.Active.EndAngle + (glide.Active.StartAngle - glide.Active.EndAngle) * Math.Max(0.0, activeRemaining);
        var activeDrum = LyricDrumProjectionPolicy.Evaluate(activeAngle, drumStrength, allowBlur);
        if (ActiveLyricDrumScale is not null)
        {
            ActiveLyricDrumScale.ScaleX = activeDrum.ScaleX;
            ActiveLyricDrumScale.ScaleY = activeDrum.ScaleY;
        }
        _panelActiveLyricShift.X = activeDrum.OffsetX;
        _panelActiveLyricShift.Y = glide.Active.Y * activeRemaining;
        ApplyDrumBlur(PanelLyricViewport, _activeDrumBlur, activeDrum.BlurRadius);
        KineticLyricStage.SetFocus(glide.PreviewColor, activeScale, focusEase);

        if (DrumFocusRidgeGlow is not null && drumStrength > 0.01)
            DrumFocusRidgeGlow.Opacity = (_drumRidgeBaseOpacity + (glide.PreviewEntry ? 0.0 : 0.15 * crest)) * Math.Max(0.45, drumStrength);

        if (glide.Departing is { } departing && PanelDepartingLyricHost is not null)
        {
            double departEase = EvaluateStaggeredEaseOut(clamped, 0);
            double departAngle = LyricDrumProjectionPolicy.PreviousRestAngleDegrees
                + (LyricDrumProjectionPolicy.DepartingEndAngleDegrees - LyricDrumProjectionPolicy.PreviousRestAngleDegrees) * departEase;
            var departDrum = LyricDrumProjectionPolicy.Evaluate(departAngle, drumStrength, allowBlur);
            PanelDepartingLyricShift.X = departDrum.OffsetX;
            PanelDepartingLyricShift.Y = departing.StartY + departing.TravelY * departEase;
            PanelDepartingLyricScale.ScaleX = departDrum.ScaleX;
            PanelDepartingLyricScale.ScaleY = departDrum.ScaleY;
            ApplyDrumBlur(PanelDepartingLyricHost, _departingDrumBlur, departDrum.BlurRadius);
            PanelDepartingLyricHost.Opacity = departing.StartOpacity * Math.Pow(1.0 - departEase, 1.45) * Math.Max(0.25, departDrum.Opacity);
        }

        if (glide.PreviewEntry)
            return;

        ApplyContextPose(glide.Previous, PrevLyricHost, PrevLyricShift, _panelPrevLyricScale,
            PrevLyricDrumScale, _prevDrumBlur, drumStrength, allowBlur,
            1.0 - EvaluateStaggeredSpring(clamped, prevDelay),
            1.0 - EvaluateStaggeredEaseOut(clamped, prevDelay));
        ApplyContextPose(glide.Next, NextLyricHost, NextLyricShift, _panelNextLyricScale,
            NextLyricDrumScale, _nextDrumBlur, drumStrength, allowBlur,
            1.0 - EvaluateStaggeredSpring(clamped, nextDelay),
            1.0 - EvaluateStaggeredEaseOut(clamped, nextDelay));
        ApplyContextPose(glide.Next2, Next2LyricHost, Next2LyricShift, null,
            Next2LyricDrumScale, _next2DrumBlur, drumStrength, allowBlur,
            1.0 - EvaluateStaggeredSpring(clamped, next2Delay),
            1.0 - EvaluateStaggeredEaseOut(clamped, next2Delay));

        // 翻译行随主唱行落位后再柔和浮现，并带轻抬净空。
        double translationBlend = Math.Clamp((clamped - 0.30) / 0.52, 0, 1);
        double translationEase = 1.0 - (1.0 - translationBlend) * (1.0 - translationBlend);
        double focusClearance = glide.TranslationClearance - Math.Max(0, _panelActiveLyricShift.Y);
        PanelTranslationLyric.Opacity = 0.78 * translationEase * Math.Clamp(focusClearance / 3.0, 0, 1);
    }

    private static void ApplyContextPose(
        LyricPose pose,
        FrameworkElement host,
        TranslateTransform shift,
        ScaleTransform? fontScale,
        ScaleTransform? drumScale,
        BlurEffect? drumBlur,
        double drumStrength,
        bool allowBlur,
        double positionRemaining,
        double opacityRemaining)
    {
        double angle = pose.EndAngle + (pose.StartAngle - pose.EndAngle) * Math.Clamp(positionRemaining, -0.15, 1.15);
        var drum = LyricDrumProjectionPolicy.Evaluate(angle, drumStrength, allowBlur);

        shift.X = drum.OffsetX;
        shift.Y = pose.Y * positionRemaining;
        if (drumScale is not null)
        {
            drumScale.ScaleX = drum.ScaleX;
            drumScale.ScaleY = drum.ScaleY;
        }
        ApplyDrumBlur(host, drumBlur, drum.BlurRadius);

        double baseOpacity = Math.Clamp(1.0 + (pose.Opacity - 1.0) * opacityRemaining, 0, 1);
        host.Opacity = Math.Clamp(baseOpacity * (0.42 + 0.58 * drum.Opacity), 0, 1);
        if (fontScale is not null)
        {
            double resolvedScale = Math.Max(0.5, 1.0 + (pose.Scale - 1.0) * positionRemaining);
            fontScale.ScaleX = resolvedScale;
            fontScale.ScaleY = resolvedScale;
        }
    }

    private static void ClearPanelClockAnimation(DependencyObject target, DependencyProperty property) =>
        GlassControlMotion.Cancel(target, property);

    private void SettlePanelLyricRowsOpacity()
    {
        if (LyricRowsHost is null) return;
        GlassControlMotion.Cancel(LyricRowsHost, OpacityProperty);
        LyricRowsHost.Opacity = 1.0;
    }

    private void SettlePanelLyricTransition()
    {
        if (PanelDepartingLyricHost is not null)
        {
            PanelDepartingLyricHost.Opacity = 0;
            PanelDepartingLyricHost.Visibility = Visibility.Collapsed;
            ApplyDrumBlur(PanelDepartingLyricHost, _departingDrumBlur, 0);
        }
        if (_panelLyricGlide is not { } glide)
        {
            ApplyRestingDrumGeometry();
            return;
        }
        _panelLyricGlide = null;
        ApplyPanelLyricGlide(glide, 1);
        if (PanelDepartingLyricHost is not null)
        {
            PanelDepartingLyricHost.Opacity = 0;
            PanelDepartingLyricHost.Visibility = Visibility.Collapsed;
            ApplyDrumBlur(PanelDepartingLyricHost, _departingDrumBlur, 0);
        }
        if (!glide.PreviewEntry && !EmphasizesNextLyric && _melodyMode != PanelMelodyStageMode.Outro)
            PanelTranslationLyric.Opacity = 0.78;
        ApplyRestingDrumGeometry();
    }

    private bool PanelLyricShouldRender() => !_displaySuspended && !_panelLyricMotionDisposed && !_isClosing && IsVisible &&
        LiveLyricsCard.IsVisible &&
        ((_panelLyricGlide is not null && !_isSeeking) ||
         (PanelLyricPlaying && !PanelLyricSeeking && _panelLyricSweepIncomplete));

    private void RefreshPanelLyricRendering() => SetPanelLyricRendering(PanelLyricShouldRender());

    private void SetPanelLyricRendering(bool active)
    {
        if (active == _panelLyricRenderingSubscribed) return;
        if (active) CompositionTarget.Rendering += PanelLyricMotion_Rendering;
        else CompositionTarget.Rendering -= PanelLyricMotion_Rendering;
        _panelLyricRenderingSubscribed = active;
    }

    private void PanelLyricMotion_Rendering(object? sender, EventArgs e)
    {
        if (!PanelLyricShouldRender())
        {
            SettlePanelLyricTransition();
            SetPanelLyricRendering(false);
            return;
        }
        if (_panelLyricGlide is { } glide)
        {
            double progress = Stopwatch.GetElapsedTime(glide.StartedAt).TotalSeconds / glide.Duration;
            if (progress >= 1 || !PanelLyricCanGlide) SettlePanelLyricTransition();
            else ApplyPanelLyricGlide(glide, progress);
        }
        UpdatePanelLyricHighlight(ResolvePanelLyricPosition(DateTimeOffset.UtcNow));
        RefreshPanelLyricRendering();
    }

    private void PanelLyricMotion_VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (PanelCurrentLyric is null || _panelLyricMotionDisposed) return;
        if (!IsVisible) { SetPanelLyricRendering(false); SettlePanelLyricTransition(); }
        else UpdateLyrics();
    }

    private void ResetPanelLyricMotion()
    {
        SetPanelLyricRendering(false);
        SettlePanelLyricTransition();
        SettlePanelLyricRowsOpacity();
        _panelLyricLine = null;
        _panelLyricDocument = null;
        _panelLyricSweepIncomplete = false;
        PanelCurrentLyric.Text = string.Empty;
        KineticLyricStage.SetLine(string.Empty, isPlaceholder: true);
        ApplyRestingDrumGeometry();
    }

    private void DisposePanelLyricMotion()
    {
        _panelLyricMotionDisposed = true;
        IsVisibleChanged -= PanelLyricMotion_VisibilityChanged;
        if (LyricRowsHost is not null)
            LyricRowsHost.SizeChanged -= LyricRowsHost_SizeChanged;
        ResetPanelLyricMotion();
    }
}
