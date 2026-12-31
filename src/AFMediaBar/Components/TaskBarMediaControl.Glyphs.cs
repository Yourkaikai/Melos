using System.Globalization;
using System.Windows.Controls;
using System.Windows.Media;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    private CapsuleLyricCues? _capsuleCues;
    private MarqueeMeasureKey? _capsuleGlyphKey;
    private double _glyphPreviewSize;
    private bool _skipCapsuleLineEntrance;

    private bool UsesCapsuleGlyphs => _currentMode == WindowMode.Taskbar && !_isVertical;
    private static double CapsuleLyricMotionStrength =>
        Math.Clamp(SettingsManager.Current.FullPanelPresentation.MotionIntensityPercent / 100d, 0, 1);

    private void ClearCapsuleGlyphs()
    {
        _capsuleGlyphKey = null;
        CapsuleGlyphInk.Clear();
        SongLyrics.Opacity = 1;
    }

    private void PresentCapsuleGlyphs(double position)
    {
        if (!double.IsFinite(position))
        {
            StopLyricHighlight();
            return;
        }
        var line = _currentLyricLine!;
        var cues = _capsuleCues ??= CapsuleLyricCues.ForDisplay(line, _activeLyric);
        if (position >= cues.SettledAt)
        {
            _lyricHighlightTimer.Stop();
            ClearCapsuleGlyphs();
            RestoreLyricSolidForeground();
            return;
        }

        var state = GetMarqueeState(SongLyrics)!;
        bool preview = IsFittingPreview(state);
        string text = preview && state.Base.StartsWith(_activeLyric, StringComparison.Ordinal)
            ? state.Base : _activeLyric;
        var culture = Translations.ActiveCulture;
        var key = new MarqueeMeasureKey(text, SongLyrics.FontFamily, SongLyrics.FontStyle,
            SongLyrics.FontWeight, SongLyrics.FontStretch, SongLyrics.FontSize,
            VisualTreeHelper.GetDpi(SongLyrics).PixelsPerDip, culture.Name);
        var previewSize = InlinePreviewFontSize;
        if (_capsuleGlyphKey != key || _glyphPreviewSize != previewSize)
        {
            _capsuleGlyphKey = key;
            _glyphPreviewSize = previewSize;
            CapsuleGlyphInk.Shape(text, _activeLyric.Length, SongLyrics, key.PixelsPerDip, culture,
                previewSize, cues.Groups);
            if (state.Following && CapsuleGlyphInk.TrailingInkOverhang > state.TrailingInkOverhang)
            {
                state.TrailingInkOverhang = CapsuleGlyphInk.TrailingInkOverhang;
                PresentFollowWindow(state);
            }
        }

        var color = ResolveKaraokeBrightColor();
        double dim = TaskbarUnsungOpacity(cues.Timed);
        var light = _capsuleField?.LyricHalo ?? CapsuleGlowPolicy.ResolveLuminousAccent(GetEffectiveAccentColor());
        double lightStrength = (cues.Timed ? 1 : 0.72) * (UsesFocusPalette ? PanelColorFieldPolicy.FocusLyricLightScale : 1);
        CapsuleGlyphInk.SetTime(position, color, dim, light,
            lightStrength, CapsuleLyricMotionStrength);
        PositionCapsuleGlyphs(state);
        SongLyrics.Opacity = 0;
        if (!_lyricHighlightTimer.IsEnabled) _lyricHighlightTimer.Start();
    }

    private void PositionCapsuleGlyphs(MarqueeTextState state)
    {
        if (_capsuleGlyphKey is null) return;
        double x;
        if (state.Following)
        {
            // The retained glyph runs use full-line source offsets, even as the ordinary
            // marquee drops UTF-16 prefixes. Apply its exact scroll distance to our origin.
            double prefix = MarqueeFollowPolicy.ResolveWidthAt(state.PrefixWidths, state.PrefixMeasuredCharacters,
                Math.Max(0, state.WindowStart));
            x = (state.RightToLeft ? state.AvailableWidth - CapsuleGlyphInk.InkWidth + prefix : -prefix) + state.Transform.X;
        }
        else
        {
            double slack = Math.Max(0, state.AvailableWidth - CapsuleGlyphInk.InkWidth);
            x = SongLyrics.TextAlignment switch
            {
                TextAlignment.Right => slack,
                TextAlignment.Center => slack / 2,
                _ => 0
            };
        }
        CapsuleGlyphInk.SetHorizontalOffset(x);
    }
}

/// <summary>One retained drawing for the line. WPF shapes and positions its glyphs once;
/// updates to a syllable then touch only its drawing transform and brush.</summary>
public sealed class CapsuleLyricGlyphLayer : FrameworkElement
{
    private sealed class Ink(CapsuleLyricCue cue)
    {
        internal readonly CapsuleLyricCue Cue = cue;
        internal readonly TranslateTransform Shift = new();
        internal readonly ScaleTransform Scale = new();
        internal readonly GradientStop Bright = new();
        internal readonly GradientStop Dim = new();
        internal GradientStop[] Samples = [];
        internal readonly LinearGradientBrush Brush = new() { MappingMode = BrushMappingMode.Absolute };
        internal Rect Bounds = Rect.Empty;
        internal bool RightToLeft;
        internal double DirectionWidth;
        internal double Widening;
        internal double Feather;
        internal CapsuleLyricPose? LastPose;
        internal bool HadLight;
    }

    private readonly LyricInkLight _inkLight = new();
    private DrawingGroup? _drawing;
    private Ink[] _inks = [];
    private readonly TranslateTransform _origin = new();
    private readonly SolidColorBrush _previewBrush = new() { Opacity = 0.62 };
    private double _motionEm;
    private (Color Sung, Color Dim, Color? Peak, double Motion) _lastInkStyle;
    internal double InkWidth { get; private set; }
    internal double TrailingInkOverhang { get; private set; }
    internal PanelColorFieldPolicy.ColorFieldPalette? AlbumField { get; set; }

    internal void Shape(string text, int primaryLength, TextBlock source, double dpi, CultureInfo culture,
        double previewSize, CapsuleLyricCue[] cues)
    {
        primaryLength = Math.Clamp(primaryLength, 0, text.Length);
        bool rtl = KineticLyricPresenter.UseRtlShaping(text);
        var formatted = new FormattedText(text, culture, rtl ? FlowDirection.RightToLeft : source.FlowDirection,
            new Typeface(source.FontFamily, source.FontStyle, source.FontWeight, source.FontStretch),
            source.FontSize, Brushes.Transparent, dpi);
        if (text.Length > primaryLength)
            formatted.SetFontSize(previewSize, primaryLength, text.Length - primaryLength);

        // Frozen run brushes carry the cue identity through fallback fonts, ligatures and
        // bidirectional shaping. Substitute the retained ink only after the formatter draws.
        var markers = new Dictionary<Brush, Ink>(cues.Length);
        _inks = new Ink[cues.Length];
        for (int i = 0; i < cues.Length; i++)
        {
            var cue = cues[i];
            var marker = new SolidColorBrush(Color.FromRgb((byte)(i >> 16), (byte)(i >> 8), (byte)i));
            marker.Freeze();
            var ink = _inks[i] = new Ink(cue);
            markers.Add(marker, ink);
            if (cue.Start >= 0 && cue.Start < primaryLength && cue.Length > 0)
                formatted.SetForegroundBrush(marker, cue.Start, Math.Min(cue.Length, primaryLength - cue.Start));
        }
        var drawing = new DrawingGroup();
        using (var context = drawing.Open()) context.DrawText(formatted, new Point(rtl ? formatted.WidthIncludingTrailingWhitespace : 0, 0));
        InkWidth = formatted.WidthIncludingTrailingWhitespace;
        TrailingInkOverhang = Math.Max(0, drawing.Bounds.Right - InkWidth);
        _motionEm = Math.Min(16, source.FontSize);
        AttachInk(drawing, markers);
        foreach (var ink in _inks)
        {
            if (ink.Bounds.IsEmpty) continue;
            var bounds = ink.Bounds;
            ink.Scale.CenterX = bounds.Left + bounds.Width / 2;
            ink.Scale.CenterY = bounds.Top + bounds.Height / 2;
            ink.Widening = Math.Min(0.023, 0.052 * _motionEm / Math.Max(1, bounds.Width));
            ink.Feather = Math.Clamp(0.53 * _motionEm / Math.Max(1, bounds.Width), 0.10, 0.62);
            ink.Brush.StartPoint = new Point(ink.RightToLeft ? bounds.Right : bounds.Left, 0);
            ink.Brush.EndPoint = new Point(ink.RightToLeft ? bounds.Left : bounds.Right, 0);
            ink.Brush.GradientStops.Add(ink.Bright);
            ink.Brush.GradientStops.Add(ink.Dim);
            int count = Math.Clamp((int)Math.Ceiling(bounds.Width / (_motionEm * 0.30)), 4, 48) + 1;
            ink.Samples = new GradientStop[count];
            for (int i = 0; i < count; i++)
            {
                var sample = ink.Samples[i] = new GradientStop(Colors.Transparent, i / (double)(count - 1));
                ink.Brush.GradientStops.Add(sample);
            }
        }
        var spans = _inks.Where(i => !i.Bounds.IsEmpty && i.Cue.End > i.Cue.Onset)
            .Select(i => new LyricInkLight.Span(i.Cue, i.RightToLeft ? i.Bounds.Right : i.Bounds.Left,
                i.RightToLeft ? i.Bounds.Left : i.Bounds.Right)).ToArray();
        _inkLight.SetLine(spans, source.FontSize);
        _drawing = drawing;
        InvalidateVisual();
    }

    private void AttachInk(DrawingGroup group, Dictionary<Brush, Ink> markers)
    {
        for (int i = 0; i < group.Children.Count; i++)
        {
            if (group.Children[i] is DrawingGroup nested)
            {
                if (nested.IsFrozen) group.Children[i] = nested = nested.Clone();
                AttachInk(nested, markers);
            }
            else if (group.Children[i] is GlyphRunDrawing glyphs)
            {
                if (markers.TryGetValue(glyphs.ForegroundBrush, out var ink))
                {
                    var bounds = glyphs.Bounds;
                    ink.Bounds.Union(bounds);
                    // A trailing space can form its own run in the paragraph direction.
                    // Follow the widest visible part of the word, regardless of run order.
                    if (bounds.Width > ink.DirectionWidth &&
                        (glyphs.GlyphRun.Characters is not { Count: > 0 } chars || !chars.All(char.IsWhiteSpace)))
                    {
                        ink.DirectionWidth = bounds.Width;
                        ink.RightToLeft = (glyphs.GlyphRun.BidiLevel & 1) != 0;
                    }
                    var part = new DrawingGroup
                    {
                        Transform = new TransformGroup { Children = { ink.Scale, ink.Shift } }
                    };
                    part.Children.Add(new GlyphRunDrawing(ink.Brush, glyphs.GlyphRun));
                    group.Children[i] = part;
                }
                else
                    group.Children[i] = new GlyphRunDrawing(_previewBrush, glyphs.GlyphRun);
            }
        }
    }

    internal Color UnsungColor(Color color, double unsungOpacity)
    {
        Color dim = AlbumField?.LyricUnsung ?? color;
        dim.A = (byte)Math.Round(color.A * unsungOpacity);
        return dim;
    }

    internal void SetTime(double time, Color color, double unsungOpacity, Color light, double lightStrength,
        double motionStrength = 1)
    {
        _inkLight.Accent = light;
        _inkLight.SetTime(time, 0.68 * lightStrength * motionStrength);
        var context = AlbumField?.LyricContext ?? color;
        context.A = color.A;
        if (_previewBrush.Color != context) _previewBrush.Color = context;
        Color dim = UnsungColor(color, unsungOpacity);
        Color? peak = AlbumField?.LyricPeak;
        var style = (color, dim, peak, motionStrength);
        bool styleChanged = _lastInkStyle != style;
        _lastInkStyle = style;
        foreach (var ink in _inks)
        {
            var pose = ink.Cue.At(time);
            bool litNow = _inkLight.Reaches(ink.Bounds.Left, ink.Bounds.Right);
            // A settled glyph stays painted in the retained drawing until the moving
            // light crosses it, its pose changes (including seeks), or its palette changes.
            if (!styleChanged && !litNow && !ink.HadLight && ink.LastPose == pose) continue;
            ink.HadLight = litNow;
            ink.LastPose = pose;
            double y = -_motionEm * pose.LiftEm * motionStrength;
            double x = _motionEm * pose.DriftEm * motionStrength * (ink.RightToLeft ? -1 : 1);
            double scaleX = 1 + ink.Widening * pose.Expansion * motionStrength;
            double scaleY = 1 + 0.012 * pose.Expansion * motionStrength;
            double front = (1 + ink.Feather) * pose.Fill;
            if (ink.Shift.Y != y) ink.Shift.Y = y;
            if (ink.Shift.X != x) ink.Shift.X = x;
            if (ink.Scale.ScaleX != scaleX) ink.Scale.ScaleX = scaleX;
            if (ink.Scale.ScaleY != scaleY) ink.Scale.ScaleY = scaleY;
            if (ink.Bright.Offset != front - ink.Feather) ink.Bright.Offset = front - ink.Feather;
            if (ink.Dim.Offset != front) ink.Dim.Offset = front;
            double from = ink.Brush.StartPoint.X;
            double advance = ink.Brush.EndPoint.X - from;
            void Paint(GradientStop stop, Color baseInk)
            {
                var tinted = _inkLight.Tint(baseInk, from + advance * Math.Clamp(stop.Offset, 0, 1));
                if (stop.Color != tinted) stop.Color = tinted;
            }
            Paint(ink.Bright, color);
            Paint(ink.Dim, dim);
            foreach (var sample in ink.Samples)
            {
                double lit = Math.Clamp((front - sample.Offset) / ink.Feather, 0, 1);
                byte alpha = (byte)Math.Round(dim.A + (color.A - dim.A) * lit);
                Color inkColor = color;
                if (peak is { } crestColor)
                {
                    // The panel settles into the sung pigment and briefly crests at
                    // the moving edge. Preserve glyph coverage and the opacity setting.
                    double crest = 4 * lit * (1 - lit) * 0.65 * motionStrength;
                    byte Channel(byte unsung, byte sung, byte peak)
                    {
                        double body = unsung + (sung - unsung) * lit;
                        return (byte)Math.Round(body + (peak - body) * crest);
                    }
                    inkColor = Color.FromRgb(Channel(dim.R, color.R, crestColor.R),
                        Channel(dim.G, color.G, crestColor.G), Channel(dim.B, color.B, crestColor.B));
                }
                inkColor.A = alpha;
                Paint(sample, inkColor);
            }
        }
    }

    internal void SetHorizontalOffset(double x)
    {
        if (_origin.X != x) _origin.X = x;
    }

    internal void Clear()
    {
        if (_drawing is null) return;
        _drawing = null;
        _inkLight.SetLine([], 0);
        _inks = [];
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_drawing is null) return;
        dc.PushTransform(_origin);
        dc.DrawDrawing(_drawing);
        dc.Pop();
    }
}
