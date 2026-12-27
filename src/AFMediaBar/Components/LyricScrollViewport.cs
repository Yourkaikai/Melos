using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Components;

/// <summary>桌面卡片的歌词读窗，只移动当前行，不改变卡片布局。 / A clipped lyric row that follows playback without resizing the card.</summary>
public sealed class LyricScrollViewport : Decorator
{
    private double? _progress;
    private double _contentWidth;
    private double _target;
    private bool _continuous;

    public LyricScrollViewport()
    {
        ClipToBounds = true;
        IsVisibleChanged += (_, _) => Move(false);
    }

    // Keep the full text available to accessibility and the tooltip. Let WPF
    // shape the entire line once, including ligatures and fallback fonts.
    protected override Size MeasureOverride(Size constraint)
    {
        if (Child == null || !_progress.HasValue)
            return base.MeasureOverride(constraint);
        Child.Measure(new Size(double.PositiveInfinity, constraint.Height));
        return new Size(Math.Min(constraint.Width, Child.DesiredSize.Width), Child.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        if (Child == null) return size;
        _contentWidth = _progress.HasValue ? Child.DesiredSize.Width : 0;
        Child.Arrange(new Rect(0, 0, Math.Max(size.Width, _contentWidth), size.Height));
        Move(false, size.Width);
        return size;
    }

    internal void Follow(double? progress, bool continuous, bool playing)
    {
        bool changed = progress.HasValue != _progress.HasValue;
        bool animate = playing && continuous && _continuous && _progress is { } previous &&
            progress is { } next && next >= previous && next - previous < .18;
        _progress = progress;
        _continuous = continuous;
        if (changed) InvalidateMeasure();
        Move(animate);
    }

    internal static double Offset(double content, double viewport, double progress, bool continuous)
    {
        if (!double.IsFinite(content) || !double.IsFinite(viewport) || !double.IsFinite(progress) ||
            viewport <= 0 || content <= viewport) return 0;

        // Leave a pixel for the final glyph's ink. In reduced motion, advance
        // by overlapping pages so a glyph split at the boundary reappears.
        double overflow = content + 1 - viewport;
        double sung = Math.Clamp(progress, 0, 1) * content;
        // These rows have no karaoke cursor. Keep the sung word nearer the
        // middle, leaving time to read the tail before the next line arrives.
        if (continuous)
            return Math.Clamp(sung - viewport * .6, 0, overflow);
        double step = viewport * .8;
        return Math.Min(overflow, Math.Floor(sung / step) * step);
    }

    internal static double DirectedOffset(double content, double viewport, double progress, bool continuous, bool rtl)
    {
        double distance = Offset(content, viewport, progress, continuous);
        return rtl ? Math.Max(0, content - viewport - distance) : distance;
    }

    private void Move(bool animate, double? width = null)
    {
        if (Child == null) return;
        double distance = _progress.HasValue ? DirectedOffset(_contentWidth, width ?? ActualWidth, _progress.Value, _continuous,
            Child is TextBlock text && KineticLyricPresenter.UseRtlShaping(text.Text)) : 0;
        if (distance == 0 && _target == 0 && Child.RenderTransform is not TranslateTransform) return;
        // A secondary lyric may already have a Y translation for a line change.
        if (Child.RenderTransform is not TranslateTransform shift || shift.IsFrozen)
            Child.RenderTransform = shift = new TranslateTransform();
        if (_target == distance && (animate || !shift.HasAnimatedProperties)) return;
        double from = shift.X;
        _target = distance;
        shift.BeginAnimation(TranslateTransform.XProperty, null);
        shift.X = -distance;
        if (animate && IsVisible && Math.Abs(from + distance) > .1)
        {
            var glide = new DoubleAnimation(from, -distance, TimeSpan.FromMilliseconds(95))
                { FillBehavior = FillBehavior.Stop };
            Timeline.SetDesiredFrameRate(glide, Math.Min(60, DisplayRefreshRatePolicy.CurrentDesiredFrameRate));
            shift.BeginAnimation(TranslateTransform.XProperty, glide);
        }
    }
}
