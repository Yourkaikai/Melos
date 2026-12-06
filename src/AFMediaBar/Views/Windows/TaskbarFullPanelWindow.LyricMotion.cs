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
    private sealed record PanelLyricGlide(
        long StartedAt, double Duration, LyricPose Active, Color PreviewColor,
        LyricPose Previous, LyricPose Next, LyricPose Next2, double TranslationClearance,
        bool PreviewEntry = false);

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

    private void PresentPanelLyric(string text, LyricLine? line, PanelLyricRows rows, bool advance, bool previewEntry = false)
    {
        bool animate = (advance || previewEntry) && PanelLyricCanGlide && line is not null;
        bool carryPrevious = animate && !previewEntry && rows.Previous is not null && rows.Previous == _panelLyricLine;
        bool carryNext = animate && !previewEntry && rows.Next is not null && rows.Next == _panelLyricRows.Next2;
        double previewY = animate ? LyricCenter(PanelNextLyric) : 0;
        double previewFontSize = PanelNextLyric.FontSize * _panelNextLyricScale.ScaleY;
        double oldActiveY = carryPrevious ? LyricCenter(KineticLyricStage) : 0;
        double oldActiveFontSize = KineticLyricStage.DisplayedFontSize;
        double oldFollowingY = carryNext ? LyricCenter(PanelNext2Lyric) : 0;
        double oldFollowingOpacity = PanelNext2LyricButton.Opacity * Next2LyricHost.Opacity;
        double previewOpacity = PanelNextLyricButton.Opacity * NextLyricHost.Opacity;
        Color previewColor = PanelNextLyric.Foreground is SolidColorBrush brush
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
        double duration = previewEntry
            ? 0.24 + 0.06 * strength
            : Math.Max(0.13, Math.Min(0.22 + 0.08 * strength, (line.End - line.Start) * 0.85));
        double activeY = LyricCenter(KineticLyricStage);
        double translationClearance = !previewEntry && PanelTranslationLyric.IsVisible
            ? PanelTranslationLyric.TranslatePoint(new Point(), LyricTheaterRoot).Y - activeY - KineticLyricStage.ActualHeight / 2
            : 0;
        _panelLyricGlide = new PanelLyricGlide(Stopwatch.GetTimestamp(), duration,
            new LyricPose(previewY - activeY,
                Math.Clamp(previewFontSize / KineticLyricStage.CurrentFontSize, 0.55, 1)),
            previewColor,
            carryPrevious
                ? new LyricPose(oldActiveY - LyricCenter(PanelPrevLyric),
                    Math.Clamp(oldActiveFontSize / PanelPrevLyric.FontSize, 0.9, 1.4))
                : new LyricPose(3, Opacity: 0),
            carryNext
                ? new LyricPose(oldFollowingY - LyricCenter(PanelNextLyric),
                    PanelNext2Lyric.FontSize / PanelNextLyric.FontSize,
                    Math.Clamp(oldFollowingOpacity / Math.Max(0.01, PanelNextLyricButton.Opacity), 0, 1))
                : new LyricPose(5, Opacity: 0),
            new LyricPose(8 * strength, Opacity: 0), translationClearance, previewEntry);
        ApplyPanelLyricGlide(_panelLyricGlide, 0);
    }

    private void ApplyPanelLyricGlide(PanelLyricGlide glide, double time)
    {
        double remaining = 1 - time;
        double travel = remaining * remaining * remaining;
        double focus = 1 - remaining * remaining;
        _panelActiveLyricShift.Y = glide.Active.Y * travel;
        KineticLyricStage.SetFocus(glide.PreviewColor, 1 + (glide.Active.Scale - 1) * travel, focus);
        if (glide.PreviewEntry)
            return;

        ApplyContextPose(glide.Previous, PrevLyricHost, PrevLyricShift, _panelPrevLyricScale, travel);
        ApplyContextPose(glide.Next, NextLyricHost, NextLyricShift, _panelNextLyricScale, travel);
        ApplyContextPose(glide.Next2, Next2LyricHost, Next2LyricShift, null, remaining * remaining);
        // Keep the new translation clear of the active line while that line is still moving through its row.
        double translationBlend = Math.Clamp((time - 0.35) / 0.45, 0, 1);
        double focusClearance = glide.TranslationClearance - Math.Max(0, _panelActiveLyricShift.Y);
        PanelTranslationLyric.Opacity = 0.78 * translationBlend * Math.Clamp(focusClearance / 3.5, 0, 1);
    }

    private static void ApplyContextPose(LyricPose pose, FrameworkElement host,
        TranslateTransform shift, ScaleTransform? scale, double remaining)
    {
        shift.Y = pose.Y * remaining;
        host.Opacity = 1 + (pose.Opacity - 1) * remaining;
        if (scale is not null)
        {
            scale.ScaleX = 1 + (pose.Scale - 1) * remaining;
            scale.ScaleY = scale.ScaleX;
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
        if (_panelLyricGlide is not { } glide) return;
        _panelLyricGlide = null;
        ApplyPanelLyricGlide(glide, 1);
        if (!glide.PreviewEntry && !EmphasizesNextLyric && _melodyMode != PanelMelodyStageMode.Outro)
            PanelTranslationLyric.Opacity = 0.78;
    }

    private bool PanelLyricShouldRender() => !_displaySuspended && !_panelLyricMotionDisposed && !_isClosing && IsVisible &&
        LiveLyricsCard.IsVisible && PanelLyricPlaying && !PanelLyricSeeking &&
        (_panelLyricGlide is not null || _panelLyricSweepIncomplete);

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
