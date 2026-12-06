using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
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
    private PanelLyricGlide? _panelLyricGlide;
    private bool _panelLyricRenderingSubscribed;
    private bool _panelLyricMotionDisposed;

    private readonly record struct LyricPose(double Y, double Scale = 1, double Opacity = 1);
    private sealed record DepartingLyricPose(string Text, double StartY, double TravelY, double StartOpacity);
    private sealed record PanelLyricGlide(
        long StartedAt, double Duration, LyricPose Active, Color PreviewColor,
        LyricPose Previous, LyricPose Next, LyricPose Next2, double TranslationClearance,
        bool PreviewEntry = false, int Direction = 1, DepartingLyricPose? Departing = null);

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
        WireContextLyricHover(PanelPrevLyricButton, restOpacity: 0.65, hoverOpacity: 0.92);
        WireContextLyricHover(PanelNextLyricButton, restOpacity: 0.68, hoverOpacity: 0.94);
        WireContextLyricHover(PanelNext2LyricButton, restOpacity: 0.60, hoverOpacity: 0.84);
    }

    private void LyricRowsHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ShowsMelody && EmphasizesNextLyric)
            MelodyStage?.InvalidateVisual();
    }

    private void WireContextLyricHover(
        Button? button,
        double restOpacity,
        double hoverOpacity)
    {
        if (button is null) return;
        void RestoreRest()
        {
            GlassControlMotion.Animate(button, UIElement.OpacityProperty, restOpacity,
                TimeSpan.FromMilliseconds(200), ResolvePanelMotion().UseTransitions);
        }
        button.MouseEnter += (_, _) =>
        {
            if (!button.IsEnabled || (button == PanelNextLyricButton && EmphasizesNextLyric)) return;
            GlassControlMotion.Animate(button, UIElement.OpacityProperty, hoverOpacity,
                TimeSpan.FromMilliseconds(160), ResolvePanelMotion().UseTransitions);
        };
        button.MouseLeave += (_, _) => RestoreRest();
        button.IsEnabledChanged += (_, _) =>
        {
            if (!button.IsEnabled) RestoreRest();
        };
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

        if (!animate || line is null) return;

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
        }

        // Measure the resting positions after layout. Adding or removing a translation can move
        // every row, and an interrupted handoff starts from the positions already on screen.
        LyricTheaterRoot.UpdateLayout();
        double strength = PanelMotionStrength;
        double baseDuration = previewEntry
            ? 0.34 + 0.12 * strength
            : smoothJump
                ? 0.36 + 0.12 * strength
                : 0.40 + 0.16 * strength;
        double lineSpan = Math.Max(0.24, (line.End - line.Start) * 0.92);
        double duration = previewEntry || smoothJump
            ? baseDuration
            : Math.Max(0.20, Math.Min(baseDuration, lineSpan));
        double activeY = LyricCenter(KineticLyricStage);
        double translationClearance = !previewEntry && PanelTranslationLyric.IsVisible
            ? PanelTranslationLyric.TranslatePoint(new Point(), LyricTheaterRoot).Y - activeY - KineticLyricStage.ActualHeight / 2
            : 0;

        LyricPose activePose = smoothJump
            ? new LyricPose(flowDir * 20 * strength, Math.Clamp(0.86, 0.72, 1), Opacity: 0.28)
            : new LyricPose(previewY - activeY,
                Math.Clamp(previewFontSize / KineticLyricStage.CurrentFontSize, 0.58, 1));

        LyricPose prevPose = carryPrevious
            ? new LyricPose(oldActiveY - LyricCenter(PanelPrevLyric),
                Math.Clamp(oldActiveFontSize / PanelPrevLyric.FontSize, 0.92, 1.42))
            : new LyricPose(flowDir * 16 * strength, Scale: 0.94, Opacity: 0);

        LyricPose nextPose = carryNextFromNext2
            ? new LyricPose(oldFollowingY - LyricCenter(PanelNextLyric),
                PanelNext2Lyric.FontSize / PanelNextLyric.FontSize,
                Math.Clamp(oldFollowingOpacity / Math.Max(0.01, PanelNextLyricButton.Opacity), 0, 1))
            : carryNextFromOldActive
                ? new LyricPose(oldActiveY - LyricCenter(PanelNextLyric),
                    Math.Clamp(oldActiveFontSize / PanelNextLyric.FontSize, 0.92, 1.42))
                : new LyricPose(flowDir * 22 * strength, Scale: 0.95, Opacity: 0);

        LyricPose next2Pose = carryNext2FromOldNext
            ? new LyricPose(oldNextY - LyricCenter(PanelNext2Lyric),
                PanelNextLyric.FontSize / PanelNext2Lyric.FontSize)
            : new LyricPose(flowDir * 24 * strength, Opacity: 0);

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

        // 波浪式错峰级联：顺播从上到下依次轻弹跟进，回播从下到上自然垂落。
        // Staggered wave cascade: top-to-bottom on forward advance, bottom-to-top on backward step.
        double prevDelay = forward ? 0.00 : 0.20;
        double activeDelay = 0.05;
        double nextDelay = forward ? 0.13 : 0.08;
        double next2Delay = forward ? 0.21 : 0.00;

        double activeSpring = EvaluateStaggeredSpring(clamped, activeDelay);
        double activeRemaining = 1.0 - activeSpring;
        double focusEase = EvaluateStaggeredEaseOut(clamped, activeDelay);

        // 主唱行在抵达落点时给一抹克制的 1.02 浮托缩放，随后柔稳回落至 1.00。
        // Gentle 1.02 buoyant scale crest as the active hero lyric lands into focus.
        double crest = Math.Sin(Math.PI * Math.Clamp((clamped - 0.18) / 0.72, 0, 1));
        double buoyantLift = glide.PreviewEntry ? 0 : 0.018 * PanelMotionStrength * crest;
        double activeScale = Math.Max(0.55, 1.0 + (glide.Active.Scale - 1.0) * activeRemaining + buoyantLift);

        _panelActiveLyricShift.Y = glide.Active.Y * activeRemaining;
        KineticLyricStage.SetFocus(glide.PreviewColor, activeScale, focusEase);

        if (glide.Departing is { } departing && PanelDepartingLyricHost is not null)
        {
            double departEase = EvaluateStaggeredEaseOut(clamped, 0);
            PanelDepartingLyricShift.Y = departing.StartY + departing.TravelY * departEase;
            double departScale = 1.0 - 0.07 * departEase;
            PanelDepartingLyricScale.ScaleX = departScale;
            PanelDepartingLyricScale.ScaleY = departScale;
            PanelDepartingLyricHost.Opacity = departing.StartOpacity * Math.Pow(1.0 - departEase, 1.6);
        }

        if (glide.PreviewEntry)
            return;

        ApplyContextPose(glide.Previous, PrevLyricHost, PrevLyricShift, _panelPrevLyricScale,
            1.0 - EvaluateStaggeredSpring(clamped, prevDelay),
            1.0 - EvaluateStaggeredEaseOut(clamped, prevDelay));
        ApplyContextPose(glide.Next, NextLyricHost, NextLyricShift, _panelNextLyricScale,
            1.0 - EvaluateStaggeredSpring(clamped, nextDelay),
            1.0 - EvaluateStaggeredEaseOut(clamped, nextDelay));
        ApplyContextPose(glide.Next2, Next2LyricHost, Next2LyricShift, null,
            1.0 - EvaluateStaggeredSpring(clamped, next2Delay),
            1.0 - EvaluateStaggeredEaseOut(clamped, next2Delay));

        // 翻译行随主唱行落位后再柔和浮现，并带 4px 轻抬。
        double translationBlend = Math.Clamp((clamped - 0.30) / 0.52, 0, 1);
        double translationEase = 1.0 - (1.0 - translationBlend) * (1.0 - translationBlend);
        double focusClearance = glide.TranslationClearance - Math.Max(0, _panelActiveLyricShift.Y);
        PanelTranslationLyric.Opacity = 0.78 * translationEase * Math.Clamp(focusClearance / 3.0, 0, 1);
    }

    private static void ApplyContextPose(LyricPose pose, FrameworkElement host,
        TranslateTransform shift, ScaleTransform? scale, double positionRemaining, double opacityRemaining)
    {
        shift.Y = pose.Y * positionRemaining;
        host.Opacity = Math.Clamp(1.0 + (pose.Opacity - 1.0) * opacityRemaining, 0, 1);
        if (scale is not null)
        {
            double resolvedScale = Math.Max(0.5, 1.0 + (pose.Scale - 1.0) * positionRemaining);
            scale.ScaleX = resolvedScale;
            scale.ScaleY = resolvedScale;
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
        if (_panelLyricGlide is not { } glide) return;
        _panelLyricGlide = null;
        ApplyPanelLyricGlide(glide, 1);
        if (PanelDepartingLyricHost is not null)
        {
            PanelDepartingLyricHost.Opacity = 0;
            PanelDepartingLyricHost.Visibility = Visibility.Collapsed;
        }
        if (!glide.PreviewEntry && !EmphasizesNextLyric && _melodyMode != PanelMelodyStageMode.Outro)
            PanelTranslationLyric.Opacity = 0.78;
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
