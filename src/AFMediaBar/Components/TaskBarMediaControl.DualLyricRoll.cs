using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    private LyricLine? _previewLine;
    private bool _promotePreview;
    private bool _nextLineSecondary;
    private ClockGroup? _dualLyricRoll;

    private bool IsStaticNextLineSecondary => _nextLineSecondary && HasTwoTaskbarRows && !SystemParameters.HighContrast;

    private static double TaskbarUnsungOpacity(bool timed) =>
        Math.Clamp(LyricHighlightBaseOpacity, timed ? 0 : .52, 1);

    private Color ResolveTaskbarUnsungLyricColor()
    {
        // Reuse the shaped line's timing decision, including translations without word timings.
        if (_capsuleCues is null && _currentLyricLine is { } line)
            _capsuleCues = CapsuleLyricCues.ForDisplay(line, _activeLyric);
        return CapsuleGlyphInk.UnsungColor(ResolveKaraokeBrightColor(), TaskbarUnsungOpacity(_capsuleCues?.Timed == true));
    }

    private void ApplyTaskbarSecondaryLyricAppearance()
    {
        bool preview = IsStaticNextLineSecondary;
        SongLyricsSecondary.UseLayoutRounding = !preview;
        SongLyricsSecondary.Opacity = preview || SystemParameters.HighContrast ? 1 : .68;
        if (!preview)
        {
            SongLyricsSecondary.Foreground = SongTitle.Foreground;
            return;
        }

        Color unsung = ResolveTaskbarUnsungLyricColor();
        if (SongLyricsSecondary.Foreground is not SolidColorBrush { IsFrozen: true } ink || ink.Color != unsung)
            SongLyricsSecondary.Foreground = CreateFrozenSolidBrush(unsung);
    }

    private void ApplyDualLyricSpacing()
    {
        // Keep at least a DIP between em boxes on small taskbars. The row viewports
        // keep their original height to protect tall accents and the progress rail.
        double inset = IsStaticNextLineSecondary && double.IsFinite(SongLyricsContainer.Height)
            ? Math.Clamp((SongLyricsContainer.Height - SongLyrics.FontSize - 1) / 2, 0, 2)
            : 0;
        SongLyricsContainer.Margin = new Thickness(0, inset, 0, -inset);
        SongLyricsSecondaryContainer.Margin = new Thickness(0, -inset, 0, inset);
    }

    private bool PrepareDualLyricRoll(bool animate, bool nextLine)
    {
        bool canRoll = nextLine && IsStaticNextLineSecondary && BelievedPlaying && SongLyricsPanel.IsVisible &&
            !IsAdvancePruned && !_skipCapsuleLineEntrance && CapsuleLyricMotionStrength > 0 &&
            CurrentMotion is { UseTransitions: true, UseContinuousMotion: true };
        bool roll = animate && canRoll && _promotePreview && _activeLyric == SongLyricsSecondary.Text &&
            SongLyricsContainer.ActualHeight > 0 && SongLyricsContainer.ActualWidth > 0;
        if (!canRoll || _promotePreview || _activeLyric != _lastDisplayedLyric ||
            _secondaryLyric != SongLyricsSecondary.Text)
            EndDualLyricRoll();
        _promotePreview = false;
        _nextLineSecondary = nextLine;
        if (!IsStaticNextLineSecondary)
        {
            ApplyDualLyricSpacing();
            ApplyTaskbarSecondaryLyricAppearance();
        }
        if (!roll) return false;

        // Snapshot the window that is actually on screen before the marquee is
        // reconfigured. Replaying the whole original line flashes its first words.
        SetCapsuleLyricArrival(false, default);
        AddRollingRow(SongLyrics, SongLyricsContainer, CreateFrozenSolidBrush(ResolveKaraokeBrightColor()));
        AddRollingRow(SongLyricsSecondary, SongLyricsSecondaryContainer, SongLyricsSecondary.Foreground);
        return true;
    }

    private void AddRollingRow(TextBlock source, Border viewport, Brush foreground)
    {
        var text = new MarqueeLyricText
        {
            Text = source.Text,
            FontFamily = source.FontFamily,
            FontWeight = source.FontWeight,
            FontStyle = source.FontStyle,
            FontStretch = source.FontStretch,
            FontSize = source.FontSize,
            Foreground = foreground,
            TextAlignment = source.TextAlignment,
            HorizontalAlignment = source.HorizontalAlignment,
            TextTrimming = TextTrimming.None,
            VerticalAlignment = VerticalAlignment.Center,
            Width = source.Width,
            RenderTransform = new TranslateTransform(GetMarqueeState(source)?.Transform.X ?? 0, 0)
        };
        TextOptions.SetTextFormattingMode(text, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(text, TextRenderingMode.Grayscale);
        DualLyricRollHost.Children.Add(new Border
        {
            Child = text,
            Width = viewport.Width,
            Height = viewport.Height,
            ClipToBounds = true,
            OpacityMask = viewport.OpacityMask is { IsFrozen: false } mask
                ? mask.CloneCurrentValue() : viewport.OpacityMask
        });
    }

    private void StartDualLyricRoll()
    {
        if (DualLyricRollHost.Children.Count != 2 || !IsStaticNextLineSecondary)
        {
            EndDualLyricRoll();
            return;
        }

        AddRollingRow(SongLyricsSecondary, SongLyricsSecondaryContainer, SongLyricsSecondary.Foreground);
        var outgoing = (Border)DualLyricRollHost.Children[0];
        var promoted = (Border)DualLyricRollHost.Children[1];
        var incoming = (Border)DualLyricRollHost.Children[2];
        var shift = new TranslateTransform();
        double inset = SongLyricsContainer.Margin.Top;
        double step = SongLyricsContainer.Height - inset * 2;
        for (int i = 0; i < 3; i++)
        {
            var row = DualLyricRollHost.Children[i];
            row.RenderTransform = shift;
            Canvas.SetTop(row, inset + step * i);
        }

        var travel = TimeSpan.FromMilliseconds(360);
        var fade = TimeSpan.FromMilliseconds(240);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var timeline = new ParallelTimeline();
        timeline.Children.Add(new DoubleAnimation(0, -step, travel) { EasingFunction = ease });
        timeline.Children.Add(new DoubleAnimation(1, 0, fade));
        timeline.Children.Add(new DoubleAnimation(0, 1, travel) { EasingFunction = ease });
        SolidColorBrush? brighten = null;
        if (_capsuleGlyphKey is null && promoted.Child is TextBlock { Foreground: SolidColorBrush ink } text)
        {
            text.Foreground = brighten = new SolidColorBrush(ink.Color);
            timeline.Children.Add(new ColorAnimation(ink.Color, ResolveKaraokeBrightColor(), travel));
        }

        // All tracks share the same clock so a pause, resize or visibility change
        // cannot leave a half-complete fade or hide the live hit targets.
        var clock = _dualLyricRoll = DisplayRefreshRatePolicy.AtCurrentRate(timeline).CreateClock();
        clock.Completed += OnDualLyricRollCompleted;
        shift.ApplyAnimationClock(TranslateTransform.YProperty, (AnimationClock)clock.Children[0]);
        outgoing.ApplyAnimationClock(OpacityProperty, (AnimationClock)clock.Children[1]);
        incoming.ApplyAnimationClock(OpacityProperty, (AnimationClock)clock.Children[2]);
        brighten?.ApplyAnimationClock(SolidColorBrush.ColorProperty, (AnimationClock)clock.Children[3]);
        SongLyricsContainer.Opacity = SongLyricsSecondaryContainer.Opacity = 0;
        DualLyricRollHost.Visibility = Visibility.Visible;
    }

    private void OnDualLyricRollCompleted(object? sender, EventArgs args)
    {
        if (ReferenceEquals(sender, _dualLyricRoll)) EndDualLyricRoll();
    }

    private void EndDualLyricRoll()
    {
        if (_dualLyricRoll is null && DualLyricRollHost.Children.Count == 0) return;
        if (_dualLyricRoll is { } clock)
        {
            _dualLyricRoll = null;
            clock.Completed -= OnDualLyricRollCompleted;
            clock.Controller?.Remove();
        }
        DualLyricRollHost.Visibility = Visibility.Collapsed;
        DualLyricRollHost.Children.Clear();
        SongLyricsContainer.Opacity = SongLyricsSecondaryContainer.Opacity = 1;
    }
}
