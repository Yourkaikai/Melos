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
    private readonly ScaleTransform _panelPrevLyricScale = new();
    private readonly ScaleTransform _panelNextLyricScale = new();
    private bool _prevDrumHovered;
    private bool _nextDrumHovered;
    private bool _next2DrumHovered;
    private PanelLyricGlide? _panelLyricGlide;
    private bool _panelLyricRenderingSubscribed;
    private bool _panelLyricMotionDisposed;
    private LyricFrameClock _panelLyricClock;

    internal struct LyricFrameClock
    {
        private long _nextFrame;
        private int _rate;

        internal bool Take(long now, int rate)
        {
            long period = Stopwatch.Frequency / rate;
            // Keep the existing 0.8 ms jitter allowance. A 144 Hz display can only
            // present a 60 Hz glide on alternating two- and three-refresh gaps.
            if (_rate != rate || now - _nextFrame >= period)
            {
                _rate = rate;
                _nextFrame = now + period;
                return true;
            }
            if (now + Stopwatch.Frequency / 1250 < _nextFrame) return false;
            _nextFrame += period;
            return true;
        }
    }

    private readonly record struct LyricPose(
        double Y,
        double Scale = 1,
        double Opacity = 1,
        double StartAngle = 0,
        double EndAngle = 0);
    private sealed record DepartingLyricPose(string Text, string SubText, double StartY, double TravelY, double StartOpacity);
    private sealed record PanelLyricGlide(
        long StartedAt, double Duration, LyricPose Active, Color PreviewColor,
        LyricPose Previous, LyricPose Next, LyricPose Next2, bool CarriedActiveSubLyric,
        bool PreviewEntry = false, int Direction = 1, DepartingLyricPose? Departing = null,
        bool FlatScroll = false);

    // The final line and dots share one left edge once there is no next line to roll into.
    private double EffectiveDrumStrength =>
        !_panelLyricRows.InlineOutro && PanelPreferences.LyricDrumEnabled &&
        ResolvePanelMotion().UseDecorativeEffects &&
        !SystemParameters.HighContrast
            ? Math.Clamp(PanelMotionStrength, 0.0, 1.0)
            : 0.0;

    private void InitializePanelLyricMotion()
    {
        IsVisibleChanged += PanelLyricMotion_VisibilityChanged;
        if (PanelPrevLyricStack is not null)
            PanelPrevLyricStack.RenderTransform = _panelPrevLyricScale;
        else
            PanelPrevLyric.RenderTransform = _panelPrevLyricScale;
        if (PanelNextLyricStack is not null)
            PanelNextLyricStack.RenderTransform = _panelNextLyricScale;
        else
            PanelNextLyric.RenderTransform = _panelNextLyricScale;
        PanelPrevLyric.RenderTransformOrigin = new Point(0, 0.5);
        PanelNextLyric.RenderTransformOrigin = new Point(0, 0.5);
        if (PanelDepartingLyricHost is not null)
            PanelDepartingLyricHost.RenderTransformOrigin = new Point(0, 0.5);

        // Optical 3D drum depth is driven purely by cylindrical perspective scale, horizontal arc curvature,
        // optical luminance attenuation, and vertical cylinder fade — zero per-frame BlurEffect or clipped ridge bars.
        WireContextLyricHover(PanelPrevLyricButton, PrevLyricHost, PrevLyricDrumScale, PrevLyricShift,
            LyricDrumProjectionPolicy.PreviousRestAngleDegrees, restOpacity: 0.94, hoverOpacity: 1.0,
            setHovered: hovered => _prevDrumHovered = hovered);
        WireContextLyricHover(PanelNextLyricButton, NextLyricHost, NextLyricDrumScale, NextLyricShift,
            LyricDrumProjectionPolicy.NextRestAngleDegrees, restOpacity: 0.96, hoverOpacity: 1.0,
            setHovered: hovered => _nextDrumHovered = hovered);
        WireContextLyricHover(PanelNext2LyricButton, Next2LyricHost, Next2LyricDrumScale, Next2LyricShift,
            LyricDrumProjectionPolicy.NextRestAngleDegrees, restOpacity: 0.94, hoverOpacity: 1.0,
            setHovered: hovered => _next2DrumHovered = hovered);

        ApplyRestingDrumGeometry();
    }

    private void WireContextLyricHover(
        Button? button,
        FrameworkElement? host,
        ScaleTransform? drumScale,
        TranslateTransform? shift,
        double restAngleDegrees,
        double restOpacity,
        double hoverOpacity,
        Action<bool> setHovered)
    {
        if (button is null) return;
        void RestoreRest()
        {
            HideCue(button);
            setHovered(false);
            bool animate = ResolvePanelMotion().UseTransitions;
            GlassControlMotion.Animate(button, UIElement.OpacityProperty, restOpacity,
                TimeSpan.FromMilliseconds(210), animate);
            if (_panelLyricGlide is not null)
                return;
            double strength = EffectiveDrumStrength;
            var pose = LyricDrumProjectionPolicy.Evaluate(restAngleDegrees, strength, allowBlur: false);
            AnimateDrumRowToPose(drumScale, shift, pose, TimeSpan.FromMilliseconds(210), animate);
            if (host is not null && !EmphasizesNextLyric && !ShowsMelody && (!ShowsMelody || _melodyMode != PanelMelodyStageMode.Outro))
            {
                double hostOpacity = ResolveRestingContextHostOpacity(restAngleDegrees, pose.Opacity, strength);
                GlassControlMotion.Animate(host, UIElement.OpacityProperty, hostOpacity, TimeSpan.FromMilliseconds(210), animate);
            }
        }
        button.MouseEnter += (_, _) =>
        {
            if (!button.IsEnabled || (button == PanelNextLyricButton && EmphasizesNextLyric)) return;
            RefreshLyricCue(button);
            setHovered(true);
            bool animate = ResolvePanelMotion().UseTransitions;
            GlassControlMotion.Animate(button, UIElement.OpacityProperty, hoverOpacity,
                TimeSpan.FromMilliseconds(160), animate);
            if (_panelLyricGlide is not null)
                return;
            // Hover rack-focus: lean the hovered row slightly forward off the curved drum.
            var sharpPose = new LyricDrumSlotPose(ScaleX: 1.0, ScaleY: 1.0, OffsetX: 0.0, Opacity: 1.0, BlurRadius: 0.0);
            AnimateDrumRowToPose(drumScale, shift, sharpPose, TimeSpan.FromMilliseconds(160), animate);
            if (host is not null)
                GlassControlMotion.Animate(host, UIElement.OpacityProperty, 0.94, TimeSpan.FromMilliseconds(160), animate);
        };
        button.MouseLeave += (_, _) => RestoreRest();
        button.IsEnabledChanged += (_, _) =>
        {
            if (!button.IsEnabled) RestoreRest();
        };
    }

    private static void AnimateDrumRowToPose(
        ScaleTransform? drumScale,
        TranslateTransform? shift,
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
    }

    private static void ApplyDrumPoseImmediate(
        ScaleTransform? drumScale,
        TranslateTransform? shift,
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
    }

    private static double ResolveRestingContextHostOpacity(double restAngleDegrees, double poseOpacity, double drumStrength)
    {
        double absAngle = Math.Abs(restAngleDegrees);
        if (drumStrength <= 0.01)
            return absAngle >= 58.0 ? 0.0 : 0.74;
        return absAngle >= 58.0
            ? Math.Clamp(Math.Max(0.20, poseOpacity * 1.45), 0.18, 0.34)
            : Math.Clamp(poseOpacity * 1.48, 0.68, 0.78);
    }

    private void ApplyRestingDrumGeometry()
    {
        double strength = EffectiveDrumStrength;

        var activePose = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.ActiveRestAngleDegrees, strength, allowBlur: false);
        ApplyDrumPoseImmediate(ActiveLyricDrumScale, ActiveLyricShift, activePose);
        if (ActiveLyricShift is not null) ActiveLyricShift.Y = 0;
        if (PanelTranslationShift is not null) PanelTranslationShift.Y = 0;

        bool hideContext = EmphasizesNextLyric || ShowsMelody && _melodyMode == PanelMelodyStageMode.Outro;
        if (!_prevDrumHovered)
        {
            var prevPose = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.PreviousRestAngleDegrees, strength, allowBlur: false);
            ApplyDrumPoseImmediate(PrevLyricDrumScale, PrevLyricShift, prevPose);
            if (!hideContext && !ShowsMelody && PrevLyricHost is not null)
                PrevLyricHost.Opacity = ResolveRestingContextHostOpacity(LyricDrumProjectionPolicy.PreviousRestAngleDegrees, prevPose.Opacity, strength);
        }
        if (!_nextDrumHovered)
        {
            var nextPose = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.NextRestAngleDegrees, strength, allowBlur: false);
            ApplyDrumPoseImmediate(NextLyricDrumScale, NextLyricShift, nextPose);
            if (!hideContext && !ShowsMelody && NextLyricHost is not null)
                NextLyricHost.Opacity = ResolveRestingContextHostOpacity(LyricDrumProjectionPolicy.NextRestAngleDegrees, nextPose.Opacity, strength);
        }
        if (!_next2DrumHovered)
        {
            var next2Pose = LyricDrumProjectionPolicy.Evaluate(LyricDrumProjectionPolicy.NextRestAngleDegrees, strength, allowBlur: false);
            ApplyDrumPoseImmediate(Next2LyricDrumScale, Next2LyricShift, next2Pose);
            if (!hideContext && !ShowsMelody && Next2LyricHost is not null)
                Next2LyricHost.Opacity = ResolveRestingContextHostOpacity(LyricDrumProjectionPolicy.NextRestAngleDegrees, next2Pose.Opacity, strength);
        }

        SyncDrumOpticalVisibility();
    }

    private void SyncDrumOpticalVisibility()
    {
        bool drumActive = EffectiveDrumStrength > 0.01 && !SystemParameters.HighContrast;
        if (LyricLinesFadeHost is not null)
        {
            var desiredMask = drumActive ? TryFindResource(HasBilingualRows ? "BilingualDrumFadeMask" : "DrumCylinderFadeMask") as Brush : null;
            if (!ReferenceEquals(LyricLinesFadeHost.OpacityMask, desiredMask))
                LyricLinesFadeHost.OpacityMask = desiredMask;
        }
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
        LyricLine? timingLine,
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
        bool carryNextFromNext2 = forwardStep && Next2LyricHost.Visibility == Visibility.Visible && rows.Next is not null && rows.Next == _panelLyricRows.Edge;
        bool carryNextFromOldActive = backwardStep && rows.Next is not null && rows.Next == _panelLyricLine;
        bool carryEdge = rows.Edge is not null && ((backwardStep && rows.Edge == _panelLyricRows.Next) ||
            (forwardStep && rows.Edge == _panelLyricRows.Previous));
        bool carryPreviousFromEdge = backwardStep && rows.Previous is not null && rows.Previous == _panelLyricRows.Edge;
        bool edgeStep = (forwardStep || backwardStep) && (rows.Edge is not null || _panelLyricRows.Edge is not null);
        bool carriedActiveSubLyric = (forwardStep && PanelNextSubLyric?.Visibility == Visibility.Visible) ||
            (backwardStep && PanelPrevSubLyric?.Visibility == Visibility.Visible);

        double previewY = animate && !smoothJump ? LyricCenter(EmphasizesNextLyric ? PanelLyricViewport :
            flowDir > 0 ? PanelNextLyric : PanelPrevLyric) : 0;
        var previewHost = flowDir > 0 ? NextLyricHost : PrevLyricHost;
        double previewCenter = animate && !smoothJump ? LyricCenter(previewHost) : 0;
        double previewHeight = previewHost.ActualHeight;
        double previewFontSize = flowDir > 0
            ? PanelNextLyric.FontSize * _panelNextLyricScale.ScaleY
            : PanelPrevLyric.FontSize * _panelPrevLyricScale.ScaleY;
        double oldActiveY = (carryPrevious || carryNextFromOldActive) ? LyricCenter(PanelLyricViewport) : 0;
        double oldActiveFontSize = KineticLyricStage.DisplayedFontSize;
        double oldFollowingY = carryNextFromNext2 || carryPreviousFromEdge ? LyricCenter(PanelNext2Lyric) : 0;
        double edgeY = carryEdge ? LyricCenter(forwardStep ? PanelPrevLyric : PanelNextLyric) : 0;
        double oldFollowingOpacity = PanelNext2LyricButton.Opacity * Next2LyricHost.Opacity;
        double previewOpacity = flowDir > 0
            ? PanelNextLyricButton.Opacity * NextLyricHost.Opacity
            : PanelPrevLyricButton.Opacity * PrevLyricHost.Opacity;

        // 仅在 3D 光学滚轮开启时抓取顶部离场幽灵行沿滚筒上弧顶翻滚；经典平面模式保持干净三行切换，无 3D 翻顶残影。
        // Only capture the upper-crest departing ghost in 3D drum mode; classic flat mode stays crisp 3-line editorial.
        DepartingLyricPose? departing = null;
        if (EffectiveDrumStrength > 0.01 && forwardStep && !carryEdge && !string.IsNullOrWhiteSpace(PanelPrevLyric.Text) && PanelPrevLyricButton.Visibility == Visibility.Visible)
        {
            double prevTopY = PrevLyricHost.TranslatePoint(new Point(0, 0), LyricLinesFadeHost).Y;
            string subText = PanelPrevSubLyric?.Visibility == Visibility.Visible ? PanelPrevSubLyric.Text : string.Empty;
            departing = new DepartingLyricPose(
                PanelPrevLyric.Text,
                subText,
                prevTopY,
                -(subText.Length > 0 ? 34.0 : 28.0) * Math.Max(0.72, PanelMotionStrength),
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
        KineticLyricStage.SetLine(text, isPlaceholder: line is null, timing: timingLine ?? line);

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

        // Measure resting geometry after bilingual/single-line layout so every row starts from its exact on-screen origin.
        // Only this sub-tree needs fresh row centers. Do not flush unrelated windows.
        if (LyricTheaterRoot.RenderSize is { Width: > 0, Height: > 0 })
        {
            var slot = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(LyricTheaterRoot);
            if (!slot.IsEmpty && slot.Width > 0 && slot.Height > 0)
            {
                LyricTheaterRoot.Measure(slot.Size);
                LyricTheaterRoot.Arrange(slot);
            }
        }
        double strength = PanelMotionStrength;
        double drumStrength = EffectiveDrumStrength;
        bool flatMode = drumStrength <= 0.01;
        double activeY = LyricCenter(PanelLyricViewport);
        // For an ordinary line change, a single translation keeps the row spacing
        // constant. Previews and jumps have no matching row to carry into focus.
        bool flatScroll = flatMode && (forwardStep || backwardStep) && !smoothJump &&
            !EmphasizesNextLyric && (previewY - activeY) * flowDir > 0;
        double baseDuration = flatMode
            ? flatScroll ? 0.23 + 0.10 * Math.Min(1, strength) : 0.15
            : previewEntry
                ? 0.38 + 0.05 * strength
                : smoothJump
                    ? 0.40 + 0.04 * strength
                    : 0.42 + 0.06 * strength;
        double lineSpan = Math.Max(0.20, (line.End - line.Start) * 0.92);
        double duration = previewEntry || smoothJump
            ? baseDuration
            : Math.Max(flatMode ? 0.12 : 0.24, Math.Min(baseDuration, lineSpan));

        double activeStartAngle = smoothJump
            ? flowDir * 52.0
            : flowDir > 0
                ? LyricDrumProjectionPolicy.NextRestAngleDegrees
                : LyricDrumProjectionPolicy.PreviousRestAngleDegrees;

        LyricPose activePose = flatMode
            ? new LyricPose(flatScroll || edgeStep ? previewY - activeY : flowDir * 5.0, Scale: 1.0, Opacity: 0.58, StartAngle: 0, EndAngle: 0)
            : smoothJump
                ? new LyricPose(flowDir * 24.0 * strength, Scale: 0.88, Opacity: 0.42,
                    StartAngle: activeStartAngle, EndAngle: LyricDrumProjectionPolicy.ActiveRestAngleDegrees)
                : new LyricPose(previewY - activeY,
                    Math.Clamp(previewFontSize / KineticLyricStage.CurrentFontSize, 0.70, 0.92),
                    Opacity: 0.42,
                    StartAngle: activeStartAngle, EndAngle: LyricDrumProjectionPolicy.ActiveRestAngleDegrees);

        LyricPose prevPose = carryPreviousFromEdge
            ? new LyricPose(oldFollowingY - LyricCenter(PanelPrevLyric), Opacity: oldFollowingOpacity,
                StartAngle: LyricDrumProjectionPolicy.PreviousRestAngleDegrees, EndAngle: LyricDrumProjectionPolicy.PreviousRestAngleDegrees)
            : flatMode && !(edgeStep && carryPrevious)
            ? new LyricPose(flowDir * 4.0, Scale: 1.0, Opacity: 0.42, StartAngle: 0, EndAngle: 0)
            : carryPrevious
                ? new LyricPose(oldActiveY - LyricCenter(PanelPrevLyric),
                    Math.Clamp(oldActiveFontSize / PanelPrevLyric.FontSize, 1.04, 1.36),
                    Opacity: 0.96,
                    StartAngle: LyricDrumProjectionPolicy.ActiveRestAngleDegrees,
                    EndAngle: LyricDrumProjectionPolicy.PreviousRestAngleDegrees)
                : new LyricPose(flowDir * 16.0 * strength, Scale: 0.92, Opacity: 0.10,
                    StartAngle: flowDir > 0 ? -16.0 : LyricDrumProjectionPolicy.DepartingEndAngleDegrees,
                    EndAngle: LyricDrumProjectionPolicy.PreviousRestAngleDegrees);

        LyricPose nextPose = flatMode && !carryNextFromNext2 && !(edgeStep && carryNextFromOldActive)
            ? new LyricPose(flowDir * 4.0, Scale: 1.0, Opacity: 0.36, StartAngle: 0, EndAngle: 0)
            : carryNextFromNext2
                ? new LyricPose(oldFollowingY - LyricCenter(PanelNextLyric),
                    PanelNext2Lyric.FontSize / PanelNextLyric.FontSize,
                    Math.Clamp(oldFollowingOpacity / Math.Max(0.01, PanelNextLyricButton.Opacity), 0.10, 0.85),
                    StartAngle: LyricDrumProjectionPolicy.NextRestAngleDegrees,
                    EndAngle: LyricDrumProjectionPolicy.NextRestAngleDegrees)
                : carryNextFromOldActive
                    ? new LyricPose(oldActiveY - LyricCenter(PanelNextLyric),
                        Math.Clamp(oldActiveFontSize / PanelNextLyric.FontSize, 1.02, 1.32),
                        Opacity: 0.96,
                        StartAngle: LyricDrumProjectionPolicy.ActiveRestAngleDegrees,
                        EndAngle: LyricDrumProjectionPolicy.NextRestAngleDegrees)
                    : new LyricPose(flowDir * 14.0 * strength, Scale: 0.93, Opacity: 0.08,
                        StartAngle: flowDir > 0 ? LyricDrumProjectionPolicy.Next2RestAngleDegrees : 16.0,
                        EndAngle: LyricDrumProjectionPolicy.NextRestAngleDegrees);

        LyricPose next2Pose = flatMode && !carryEdge
            ? new LyricPose(flowDir * 8.0, Scale: 1.0, Opacity: 0.15, StartAngle: 0, EndAngle: 0)
            : carryEdge
                ? new LyricPose(edgeY - LyricCenter(PanelNext2Lyric),
                    PanelNextLyric.FontSize / PanelNext2Lyric.FontSize, Opacity: 0.64,
                    StartAngle: LyricDrumProjectionPolicy.NextRestAngleDegrees,
                    EndAngle: LyricDrumProjectionPolicy.NextRestAngleDegrees)
                : new LyricPose(flowDir * 18.0 * strength, Opacity: 0.04,
                    StartAngle: flowDir > 0 ? LyricDrumProjectionPolicy.EmergingStartAngleDegrees : LyricDrumProjectionPolicy.NextRestAngleDegrees,
                    EndAngle: LyricDrumProjectionPolicy.NextRestAngleDegrees);

        if (flatScroll)
        {
            prevPose = prevPose with { Y = activePose.Y, Opacity = carryPrevious || carryPreviousFromEdge ? 1 : 0 };
            nextPose = nextPose with { Y = activePose.Y, Opacity = carryNextFromOldActive || carryNextFromNext2 ? 1 : 0 };
            next2Pose = next2Pose with { Y = activePose.Y, Opacity = carryEdge ? 1 : 0 };

            // The active pair is taller than the previous preview. Keep its first
            // frame inside the old slot and grow around the row's center as it moves.
            var start = FlatActiveRow(activePose.Y, LyricCenter(LiveLyricsCard), LiveLyricsCard.ActualHeight,
                previewCenter, previewHeight, LyricTheaterRoot.ActualHeight);
            activePose = activePose with { Y = start.Offset, Scale = start.Scale };
        }

        if (!flatMode && departing is not null && PanelDepartingLyric is not null && PanelDepartingLyricHost is not null)
        {
            PanelDepartingLyric.Text = departing.Text;
            if (PanelDepartingSubLyric is not null)
            {
                PanelDepartingSubLyric.Text = departing.SubText;
                PanelDepartingSubLyric.Visibility = departing.SubText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            PanelDepartingLyricHost.Visibility = Visibility.Visible;
        }
        else
        {
            departing = null;
        }

        _panelLyricGlide = new PanelLyricGlide(Stopwatch.GetTimestamp(), duration,
            activePose,
            previewColor,
            prevPose,
            nextPose,
            next2Pose,
            carriedActiveSubLyric,
            previewEntry,
            flowDir,
            departing,
            flatScroll);
        ApplyPanelLyricGlide(_panelLyricGlide, 0);
        SyncDrumOpticalVisibility();
    }

    /// <summary>
    /// 轻欠阻尼物理弹簧进度曲线：t=0 时恒为 0，t=1 时恒为 1，末端带有约 1.8% 的克制浮托微回弹，
    /// 让歌词逐行滚轮转动时拥有流畅沉稳的旗舰回落手感。
    /// Lightly underdamped physical spring curve: exact 0 at t=0, exact 1 at t=1, with ~1.8% subtle buoyant settle.
    /// </summary>
    internal static double EvaluateLyricSpringProgress(double t)
    {
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        const double decay = 6.9;
        const double omega = 4.7;
        const double coeff = 0.48;
        double raw = 1.0 - Math.Exp(-decay * t) * (Math.Cos(omega * t) + coeff * Math.Sin(omega * t));
        double end = 1.0 - Math.Exp(-decay) * (Math.Cos(omega) + coeff * Math.Sin(omega));
        return raw / end;
    }

    private static double EvaluateStaggeredDeceleration(double globalTime, double delayFraction)
    {
        if (globalTime <= delayFraction) return 0;
        if (globalTime >= 1) return 1;
        double local = (globalTime - delayFraction) / (1.0 - delayFraction);
        return LyricDrumProjectionPolicy.EvaluateDecelerationCurve(local);
    }

    internal static (double Offset, double Scale) FlatActiveRow(double offset, double center, double height,
        double previewCenter, double previewHeight, double viewport)
    {
        if (height <= 0 || previewHeight <= 0 || viewport <= 0 ||
            (center + offset >= height / 2 && center + offset <= viewport - height / 2))
            return (offset, 1);

        double slot = Math.Min(Math.Min(height, previewHeight), viewport);
        double start = Math.Clamp(previewCenter, slot / 2, viewport - slot / 2);
        return (start - center, slot / height);
    }

    internal static double FlatScrollProgress(double time)
    {
        double t = Math.Clamp(time, 0, 1);
        double remaining = 1 - t;
        return 1 - (1 + 3 * t) * remaining * remaining * remaining;
    }

    // A fresh line has no previous slot. Bring it in only after the active
    // translation clears it, inside the clipped lyric area in both directions.
    internal static (double Offset, double Opacity) FlatRowEntry(double distanceLeft)
    {
        double opacity = 1 - Math.Min(1, Math.Abs(distanceLeft) / 10);
        return (Math.Clamp(distanceLeft, -4, 4), opacity * opacity);
    }

    private void ApplyPanelLyricGlide(PanelLyricGlide glide, double time)
    {
        double clamped = Math.Clamp(time, 0, 1);
        bool forward = glide.Direction >= 0;
        double drumStrength = EffectiveDrumStrength;
        bool flatMode = drumStrength <= 0.01;

        if (flatMode)
        {
            double eased = glide.FlatScroll ? FlatScrollProgress(clamped) :
                LyricDrumProjectionPolicy.EvaluateDecelerationCurve(clamped);
            double remaining = 1.0 - eased;
            if (ActiveLyricDrumScale is not null)
                ActiveLyricDrumScale.ScaleX = ActiveLyricDrumScale.ScaleY =
                    glide.FlatScroll ? 1.0 - (1.0 - glide.Active.Scale) * remaining : 1.0;
            if (ActiveLyricShift is not null)
            {
                ActiveLyricShift.X = 0.0;
                ActiveLyricShift.Y = glide.Active.Y * remaining;
            }
            KineticLyricStage.SetFocus(glide.PreviewColor, 1.0, 0.58 + 0.42 * eased);

            if (glide.PreviewEntry)
                return;

            ApplyFlatContextPose(glide.Previous, PrevLyricHost, PrevLyricShift, _panelPrevLyricScale, PrevLyricDrumScale,
                ResolveRestingContextHostOpacity(LyricDrumProjectionPolicy.PreviousRestAngleDegrees, 0.64, 0.0), eased);
            ApplyFlatContextPose(glide.Next, NextLyricHost, NextLyricShift, _panelNextLyricScale, NextLyricDrumScale,
                ResolveRestingContextHostOpacity(LyricDrumProjectionPolicy.NextRestAngleDegrees, 0.64, 0.0), eased);
            ApplyFlatContextPose(glide.Next2, Next2LyricHost, Next2LyricShift, null, Next2LyricDrumScale,
                ResolveRestingContextHostOpacity(LyricDrumProjectionPolicy.NextRestAngleDegrees, 0.64, 0.0), eased);

            if (PanelTranslationShift is not null)
                PanelTranslationShift.Y = glide.FlatScroll ? 0 : (forward ? 2.5 : -2.5) * remaining;
            PanelTranslationLyric.Opacity = 0.58 + (TranslationRestOpacity - 0.58) * eased;
            return;
        }

        // Flagship 4-part cylindrical drum choreography (380-440ms, cubic-bezier(0.22, 1.0, 0.36, 1.0), zero EaseIn):
        // 1) Outgoing active -> Prev slot rolls upward immediately (0ms delay)
        // 2) Incoming hero -> Active slot rises with 0.91 -> 1.012 -> 1.00 micro-elastic focal bloom + warm ridge crest
        // 3) Bilingual translation follows 50ms behind (+3.5 DIP -> 0, Opacity 0.22 -> 0.84) like an independent silk ribbon
        // 4) Next preview glides in with 30ms follow-through from lower horizon (+14 DIP -> 0, Opacity 0.08 -> rest)
        double nextFollowDelay = Math.Min(0.14, 0.030 / Math.Max(0.18, glide.Duration));
        double subStaggerDelay = Math.Min(0.22, 0.050 / Math.Max(0.18, glide.Duration));
        double prevDelay = forward ? 0.00 : nextFollowDelay;
        double activeDelay = 0.00;
        double nextDelay = forward ? nextFollowDelay : 0.02;
        double next2Delay = forward ? Math.Min(0.18, nextFollowDelay * 1.65) : 0.00;

        double activeEase = EvaluateStaggeredDeceleration(clamped, activeDelay);
        double activeRemaining = 1.0 - activeEase;
        double activeArcRemaining = LyricDrumProjectionPolicy.EvaluateArcRemaining(
            glide.Active.StartAngle, glide.Active.EndAngle, activeEase, drumStrength);

        double activeScale = glide.PreviewEntry
            ? Math.Max(0.70, glide.Active.Scale + (1.0 - glide.Active.Scale) * activeEase)
            : LyricDrumProjectionPolicy.EvaluateFocalBloomScale(
                clamped,
                startScale: Math.Clamp(glide.Active.Scale, 0.84, 0.92),
                crestOvershoot: 0.018 * PanelMotionStrength);

        double activeAngle = glide.Active.EndAngle + (glide.Active.StartAngle - glide.Active.EndAngle) * activeRemaining;
        var activeDrum = LyricDrumProjectionPolicy.Evaluate(activeAngle, drumStrength, allowBlur: false);
        if (ActiveLyricDrumScale is not null)
        {
            ActiveLyricDrumScale.ScaleX = activeDrum.ScaleX;
            ActiveLyricDrumScale.ScaleY = activeDrum.ScaleY;
        }
        if (ActiveLyricShift is not null)
        {
            ActiveLyricShift.X = activeDrum.OffsetX;
            ActiveLyricShift.Y = glide.Active.Y * activeArcRemaining;
        }
        double focusIllumination = Math.Clamp(glide.Active.Opacity + (1.0 - glide.Active.Opacity) * activeEase, 0.0, 1.0);
        KineticLyricStage.SetFocus(glide.PreviewColor, activeScale, focusIllumination);

        if (glide.Departing is { } departing && PanelDepartingLyricHost is not null)
        {
            double departEase = EvaluateStaggeredDeceleration(clamped, 0);
            double departArcProgress = 1.0 - LyricDrumProjectionPolicy.EvaluateArcRemaining(
                LyricDrumProjectionPolicy.PreviousRestAngleDegrees,
                LyricDrumProjectionPolicy.DepartingEndAngleDegrees,
                departEase,
                drumStrength);
            double departAngle = LyricDrumProjectionPolicy.PreviousRestAngleDegrees
                + (LyricDrumProjectionPolicy.DepartingEndAngleDegrees - LyricDrumProjectionPolicy.PreviousRestAngleDegrees) * departEase;
            var departDrum = LyricDrumProjectionPolicy.Evaluate(departAngle, drumStrength, allowBlur: false);
            PanelDepartingLyricShift.X = departDrum.OffsetX;
            PanelDepartingLyricShift.Y = departing.StartY + departing.TravelY * departArcProgress;
            PanelDepartingLyricScale.ScaleX = departDrum.ScaleX;
            PanelDepartingLyricScale.ScaleY = departDrum.ScaleY;
            PanelDepartingLyricHost.Opacity = departing.StartOpacity * Math.Pow(1.0 - departEase, 1.45) * Math.Max(0.20, departDrum.Opacity);
        }

        if (glide.PreviewEntry)
            return;

        ApplyContextPose(glide.Previous, PrevLyricHost, PrevLyricShift, _panelPrevLyricScale,
            PrevLyricDrumScale, drumStrength,
            LyricDrumProjectionPolicy.PreviousRestAngleDegrees,
            EvaluateStaggeredDeceleration(clamped, prevDelay));
        ApplyContextPose(glide.Next, NextLyricHost, NextLyricShift, _panelNextLyricScale,
            NextLyricDrumScale, drumStrength,
            LyricDrumProjectionPolicy.NextRestAngleDegrees,
            EvaluateStaggeredDeceleration(clamped, nextDelay));
        ApplyContextPose(glide.Next2, Next2LyricHost, Next2LyricShift, null,
            Next2LyricDrumScale, drumStrength,
            LyricDrumProjectionPolicy.NextRestAngleDegrees,
            EvaluateStaggeredDeceleration(clamped, next2Delay));

        // Bilingual translation staggered 50ms silk-ribbon follow-through (+3.5 DIP -> 0, Opacity 0.22 -> 0.84).
        double subEase = EvaluateStaggeredDeceleration(clamped, subStaggerDelay);
        if (PanelTranslationShift is not null)
            PanelTranslationShift.Y = (forward ? 3.5 : -3.5) * (1.0 - subEase);
        double startSubOpacity = glide.CarriedActiveSubLyric ? 0.54 : 0.22;
        PanelTranslationLyric.Opacity = startSubOpacity + (TranslationRestOpacity - startSubOpacity) * subEase;
    }

    private static void ApplyFlatContextPose(
        LyricPose pose,
        FrameworkElement host,
        TranslateTransform shift,
        ScaleTransform? fontScale,
        ScaleTransform? drumScale,
        double targetOpacity,
        double eased)
    {
        double remaining = 1.0 - eased;
        shift.X = 0.0;
        double distanceLeft = pose.Y * remaining;
        if (pose.Opacity == 0)
        {
            var entry = FlatRowEntry(distanceLeft);
            shift.Y = entry.Offset;
            host.Opacity = targetOpacity * entry.Opacity;
        }
        else
        {
            shift.Y = distanceLeft;
            host.Opacity = Math.Clamp(pose.Opacity + (targetOpacity - pose.Opacity) * eased, 0.0, 1.0);
        }
        if (drumScale is not null)
            drumScale.ScaleX = drumScale.ScaleY = 1.0;
        if (fontScale is not null)
            fontScale.ScaleX = fontScale.ScaleY = 1.0;
    }

    private static void ApplyContextPose(
        LyricPose pose,
        FrameworkElement host,
        TranslateTransform shift,
        ScaleTransform? fontScale,
        ScaleTransform? drumScale,
        double drumStrength,
        double restAngleDegrees,
        double easedProgress)
    {
        double remaining = 1.0 - easedProgress;
        double arcRemaining = LyricDrumProjectionPolicy.EvaluateArcRemaining(
            pose.StartAngle, pose.EndAngle, easedProgress, drumStrength);
        double angle = pose.EndAngle + (pose.StartAngle - pose.EndAngle) * remaining;
        var drum = LyricDrumProjectionPolicy.Evaluate(angle, drumStrength, allowBlur: false);
        var restPose = LyricDrumProjectionPolicy.Evaluate(restAngleDegrees, drumStrength, allowBlur: false);
        double targetOpacity = ResolveRestingContextHostOpacity(restAngleDegrees, restPose.Opacity, drumStrength);

        shift.X = drum.OffsetX;
        shift.Y = pose.Y * arcRemaining;
        if (drumScale is not null)
        {
            drumScale.ScaleX = drum.ScaleX;
            drumScale.ScaleY = drum.ScaleY;
        }

        host.Opacity = Math.Clamp(pose.Opacity + (targetOpacity - pose.Opacity) * easedProgress, 0.0, 1.0);
        if (fontScale is not null)
        {
            double resolvedScale = Math.Max(0.55, 1.0 + (pose.Scale - 1.0) * remaining);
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
        }
        if (!glide.PreviewEntry && !EmphasizesNextLyric && (!ShowsMelody || _melodyMode != PanelMelodyStageMode.Outro))
        {
            PanelTranslationLyric.Opacity = TranslationRestOpacity;
            if (PanelTranslationShift is not null) PanelTranslationShift.Y = 0;
        }
        ApplyRestingDrumGeometry();
    }

    private bool _animatingVocalCue;

    private static double InterludePreviewOffset(double remaining)
    {
        double t = Math.Clamp(remaining / .70, 0, 1);
        return 20 * t * t * (3 - 2 * t);
    }

    private void UpdateVocalCue(double position)
    {
        double remaining = _melodyInterval.End - position;
        _animatingVocalCue = remaining is > 0 and <= AFMediaBar.Components.PanelMelodyStage.CueDuration;
        MelodyStage.SetInterludeTiming(remaining);
        // The card hands the last 700 ms to the preview. Keep the drum's own transform intact.
        InterludeRowShift.Y = InterludePreviewOffset(remaining);
    }

    private bool PanelLyricShouldRender() => !_clickForeground.HasValue && !_displaySuspended && !_panelLyricMotionDisposed && !_isClosing && IsVisible &&
        LiveLyricsCard.IsVisible &&
        ((_panelLyricGlide is not null && !_isSeeking) ||
         (PanelLyricPlaying && !PanelLyricSeeking && (_panelLyricSweepIncomplete || _animatingVocalCue)));

    private void RefreshPanelLyricRendering() => SetPanelLyricRendering(PanelLyricShouldRender());

    private void SetPanelLyricRendering(bool active)
    {
        if (active == _panelLyricRenderingSubscribed) return;
        _panelLyricClock = default;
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

        long now = Stopwatch.GetTimestamp();
        bool hasActiveGlide = _panelLyricGlide is not null;
        int tierMaxHz = HardwarePerformanceTierPolicy.CurrentBudget.MaxAnimationFrameRateHz;
        int capHz = Math.Clamp(
            Math.Min(DisplayRefreshRatePolicy.CurrentDesiredFrameRate, tierMaxHz),
            30,
            hasActiveGlide ? 60 : 45);

        bool glideCompleting = _panelLyricGlide is { } pendingGlide &&
            (Stopwatch.GetElapsedTime(pendingGlide.StartedAt, now).TotalSeconds >= pendingGlide.Duration || !PanelLyricCanGlide);
        if (!glideCompleting && !_panelLyricClock.Take(now, capHz))
            return;

        if (_panelLyricGlide is { } glide)
        {
            double progress = Stopwatch.GetElapsedTime(glide.StartedAt, now).TotalSeconds / glide.Duration;
            if (progress >= 1 || !PanelLyricCanGlide) SettlePanelLyricTransition();
            else ApplyPanelLyricGlide(glide, progress);
        }
        double position = ResolvePanelLyricPosition(DateTimeOffset.UtcNow);
        if (_animatingVocalCue) UpdateVocalCue(position);
        UpdatePanelLyricHighlight(position);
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
        ResetPanelLyricMotion();
    }
}
