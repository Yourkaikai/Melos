using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    private const string InlineLyricSeparator = "\u2002–\u2002";
    private MarqueeMeasureKey? _inlinePreviewMeasureKey;
    private int _inlinePrimaryLength;
    private double _inlinePairWidth;
    private double _inlineCurrentWidth;
    private Brush? _inlineLyricForeground;

    private bool HasInlineLyricPreview => _currentMode == WindowMode.Taskbar && !_isVertical &&
        !_compactGame && !HasTwoTaskbarRows && SettingsManager.Current.CapsuleNextLinePreviewEnabled &&
        !string.IsNullOrWhiteSpace(_activeLyric) && !string.IsNullOrWhiteSpace(_nextLyric) &&
        !string.Equals(_activeLyric, _nextLyric, StringComparison.Ordinal);

    private string ResolveFittingLyricText(double available)
    {
        if (!HasInlineLyricPreview) return _activeLyric;
        string pair = _activeLyric + InlineLyricSeparator + _nextLyric;
        var text = SongLyrics;
        var key = new MarqueeMeasureKey(pair, text.FontFamily, text.FontStyle,
            text.FontWeight, text.FontStretch, text.FontSize, VisualTreeHelper.GetDpi(text).PixelsPerDip,
            Translations.ActiveCulture.Name);
        if (_inlinePreviewMeasureKey != key || _inlinePrimaryLength != _activeLyric.Length)
        {
            _inlinePreviewMeasureKey = key;
            _inlinePrimaryLength = _activeLyric.Length;
            _inlineCurrentWidth = MeasureTextWidthExact(_activeLyric, text);
            _inlinePairWidth = _inlineCurrentWidth +
                MeasureTextWidthExact(InlineLyricSeparator + _nextLyric, text, InlinePreviewFontSize);
        }
        // Keep a little clearance between the last glyph and the adjoining controls.
        return _inlinePairWidth + text.FontSize * 0.5 <= available ? pair : _activeLyric;
    }

    private double InlinePreviewFontSize => Math.Min(SongLyrics.FontSize,
        Math.Max(10, Math.Round(SongLyrics.FontSize * 0.8, 1)));

    private bool IsFittingPreview(MarqueeTextState state) =>
        ReferenceEquals(state.Element, SongLyrics) && HasInlineLyricPreview &&
        state.Base.Length > _activeLyric.Length && state.Base == _inlinePreviewMeasureKey?.Text;

    private void ApplyPreviewTypeSize()
    {
        var text = SongLyrics;
        if (text.Inlines.LastInline is not Run preview || text.Inlines.FirstInline is not Run primary ||
            ReferenceEquals(primary, preview) || primary.Text != _activeLyric)
        {
            text.Inlines.Clear();
            text.Inlines.Add(new Run(_activeLyric));
            preview = new Run(InlineLyricSeparator + _nextLyric);
            text.Inlines.Add(preview);
        }
        preview.FontSize = InlinePreviewFontSize;
    }

    private void SetCapsuleLyricArrival(bool animate, MotionProfile motion)
    {
        if (!animate && !CapsuleLyricShift.HasAnimatedProperties && !CapsuleLyricInk.HasAnimatedProperties)
            return;
        CapsuleLyricShift.BeginAnimation(TranslateTransform.XProperty, null);
        CapsuleLyricShift.BeginAnimation(TranslateTransform.YProperty, null);
        CapsuleLyricInk.BeginAnimation(OpacityProperty, null);
        // 换行时让新歌词带轻盈弹力从下方柔和浮入，替代原先几乎不可察的 6px 水平微移。
        // Lift incoming taskbar capsule lyrics upward with a soft buoyant spring settle and opacity bloom.
        double strength = CapsuleLyricMotionStrength;
        animate &= _capsuleGlyphKey is null && strength > 0 && motion.UseTransitions && !SystemParameters.HighContrast;
        double verticalTravel = animate && motion.UseContinuousMotion
            ? Math.Min(10, SongLyrics.FontSize * 0.62) * strength
            : 0;
        CapsuleLyricShift.X = 0;
        CapsuleLyricShift.Y = verticalTravel;
        CapsuleLyricInk.Opacity = animate ? 1 - 0.82 * strength : 1;
        if (verticalTravel > 0)
        {
            var rise = new System.Windows.Media.Animation.DoubleAnimation
            {
                From = verticalTravel,
                To = 0,
                Duration = TimeSpan.FromMilliseconds(320),
                EasingFunction = new System.Windows.Media.Animation.BackEase
                {
                    Amplitude = 0.24,
                    EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut
                },
                FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop
            };
            CapsuleLyricShift.Y = 0;
            CapsuleLyricShift.BeginAnimation(TranslateTransform.YProperty, rise, System.Windows.Media.Animation.HandoffBehavior.SnapshotAndReplace);
        }
        GlassControlMotion.Animate(CapsuleLyricInk, OpacityProperty, 1, TimeSpan.FromMilliseconds(220), animate);
    }

    private double? ResolveInlinePreviewStartDip(double leftInset) =>
        HasInlineLyricPreview && GetMarqueeState(SongLyrics) is { Advancing: false } state &&
        state.Base.Length > _activeLyric.Length ? leftInset + _inlineCurrentWidth : null;

    private void ApplyInlinePreviewForeground()
    {
        if (_inlineLyricForeground is not SolidColorBrush solid) return;
        if (SystemParameters.HighContrast || !HasInlineLyricPreview)
        {
            SongLyrics.Foreground = solid;
            return;
        }
        var width = Math.Max(1, ResolveLyricGradientWidth());
        var start = ResolveInlinePreviewStartDip(ResolveLyricInset(SongLyrics.TextAlignment));
        if (start is null || start >= width)
        {
            SongLyrics.Foreground = solid;
            return;
        }
        var bright = solid.Color;
        // Solid capsules keep the album palette for the spectrum, but use their own text colour.
        var preview = CapsuleGlyphInk.AlbumField?.LyricContext ?? bright;
        preview.A = (byte)Math.Round(bright.A * 0.62);
        var gradient = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 0), EndPoint = new Point(width, 0),
            GradientStops = [new GradientStop(bright, 0),
                new GradientStop(bright, Math.Max(0, start.Value - 0.01) / width),
                new GradientStop(preview, start.Value / width), new GradientStop(preview, 1)]
        };
        gradient.Freeze();
        SongLyrics.Foreground = gradient;
    }
}
