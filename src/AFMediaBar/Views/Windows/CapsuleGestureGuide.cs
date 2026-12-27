using System.Globalization;
using System.Windows.Media;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Resources;

namespace AFMediaBar.Views.Windows;

// A passive miniature of the current track. No real cursor, playback or window moves.
internal sealed class CapsuleGestureGuide : FrameworkElement
{
    private readonly TaskbarEdge _edge;
    private readonly int _side;
    private readonly bool _reduced;
    private readonly Brush _plate, _accent, _cover, _light, _bloom, _shell;
    private readonly Pen _rim, _track;
    private readonly string _title, _line, _previous, _next;
    private readonly double _position;
    private readonly Dictionary<(string, double, double, double), FormattedText> _labels = new();
    private CapsuleGuideFrame _frame;
    private static Brush Ink => SystemParameters.HighContrast ? SystemColors.WindowTextBrush : Brushes.White;
    private static readonly Brush QuietInk = Solid(255, 255, 255, 196);
    private static Brush Subtle => SystemParameters.HighContrast ? SystemColors.WindowTextBrush : QuietInk;
    private static readonly Brush Glass = Solid(255, 255, 255, 32);
    private static readonly Brush Shade = Solid(0, 0, 0, 55);
    private static readonly Pen Edge = Frozen(new Pen(Glass, 1));
    private static readonly Pen Hair = Frozen(new Pen(Solid(255, 255, 255, 20), .65));
    private static readonly Pen CursorEdge = Frozen(new Pen(Brushes.Black, 1.25) { LineJoin = PenLineJoin.Round });
    private static readonly Geometry Pointer = Frozen(Geometry.Parse("M0,0 L1,17 L5,13 L9,21 L12.5,19.2 L8.6,11.7 L15,11.4 Z"));
    private static readonly Geometry Skip = Frozen(Geometry.Parse("M0,-4 L6.6,0 0,4 Z M7,-4 L8.4,-4 8.4,4 7,4 Z"));
    private static readonly RectangleGeometry Bounds = Frozen(new RectangleGeometry(new Rect(1,1,336,191), 22, 22));
    private static readonly RadialGradientBrush Fade = Frozen(new RadialGradientBrush(
        Color.FromArgb(56, 255, 255, 255), Colors.Transparent));
    private static readonly FontFamily Interface = new("Segoe UI, Microsoft YaHei UI");

    internal CapsuleGestureGuide(MediaSnapshot song, TaskbarEdge edge, int side, bool reduced)
    {
        Width = 338;
        Height = 193;
        _edge = edge;
        _side = side;
        _reduced = reduced;
        _title = string.IsNullOrWhiteSpace(song.Title) ? "Melos" : SingleLine(song.Title);
        _position = song.Duration > 0 && double.IsFinite(song.Position) ? Math.Clamp(song.Position / song.Duration, 0, 1) : 0;
        var lines = song.Lyrics?.Document.Lines;
        int current = lines is { Count: > 0 } ? LyricLineIndexPolicy.FindIndex(lines, song.Position) : -1;
        string Row(int n) => lines != null && n >= 0 && n < lines.Count ? SingleLine(lines[n].Text) : "";
        _line = Row(current);
        if (_line.Length == 0)
        {
            _previous = "";
            _line = _title;
            _next = SingleLine(song.Artist);
        }
        else
        {
            _previous = Row(current - 1);
            _next = Row(current + 1);
        }

        var palette = PanelArtworkPalettePolicy.Resolve(song.Artwork);
        bool contrast = SystemParameters.HighContrast;
        var primary = palette.Accent;
        var secondary = ArtworkColorSampler.TrySample(song.Artwork, out var sample) && sample.IsChromatic
            ? sample.RawSecondary : primary;
        var deep = Color.FromRgb(10, 11, 16);
        _accent = contrast ? SystemColors.WindowTextBrush : Frozen(new SolidColorBrush(Mix(primary, Colors.White, .54)));
        _cover = song.Artwork == null ? Brushes.Transparent :
            Frozen(new ImageBrush(song.Artwork) { Stretch = Stretch.UniformToFill });
        _plate = contrast ? SystemColors.WindowBrush : Frozen(new LinearGradientBrush(
            Mix(deep, primary, .10), Mix(deep, secondary, .28), 20));
        _shell = contrast ? SystemColors.WindowBrush : Frozen(new LinearGradientBrush(
            Mix(deep, primary, .19), Mix(deep, primary, .055), 8));
        _light = contrast ? Brushes.Transparent : Pool(primary, 102);
        _bloom = contrast ? Brushes.Transparent : Pool(secondary, 112);
        _rim = Frozen(new Pen(_accent, .9));
        _track = Frozen(new Pen(_accent, 1.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        Advance(0);
    }

    private static string SingleLine(string? text) => text?.Trim().Replace('\n', ' ').Replace('\r', ' ') ?? "";
    internal int Duration => CapsuleGuideTimeline.Duration(_side);

    internal void Advance(double ms)
    {
        var frame = CapsuleGuideTimeline.Sample(ms, _side, _reduced);
        if (_frame == frame) return;
        _frame = frame;
        Opacity = frame.Opacity;
        InvalidateVisual();
    }

    private static T Frozen<T>(T item) where T : Freezable
    {
        if (item.CanFreeze) item.Freeze();
        return item;
    }

    private static Brush Solid(byte r, byte g, byte b, byte alpha = 255) =>
        Frozen(new SolidColorBrush(Color.FromArgb(alpha, r, g, b)));

    private static Brush Pool(Color color, byte opacity) => Frozen(new RadialGradientBrush(
        Color.FromArgb(opacity, color.R, color.G, color.B), Color.FromArgb(0, color.R, color.G, color.B)));

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + t * (b.R - a.R)), (byte)(a.G + t * (b.G - a.G)), (byte)(a.B + t * (b.B - a.B)));

    private void Text(DrawingContext dc, string s, double size, Brush brush, double x, double y,
        double width, bool bold = false, bool center = false)
    {
        if (s.Length == 0) return;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var key = (s, size, width, dpi);
        if (!_labels.TryGetValue(key, out var text))
        {
            var face = new Typeface(TryFindResource("AppPlayerTextFontFamily") as FontFamily ?? Interface,
                FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal);
            text = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, brush,
                dpi) { MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
                TextAlignment = center ? TextAlignment.Center : TextAlignment.Left };
            if (center && bold && size >= 10 && width >= 90)
            {
                // Keep the sung line legible on both screens, including a long bilingual title.
                text.MaxTextWidth = 0;
                double fit = width / Math.Max(1, text.WidthIncludingTrailingWhitespace);
                // Balance both lines rather than orphaning the final word.
                if (fit < 1)
                {
                    if (fit >= .83) text.SetFontSize(size * fit * .99);
                    else
                    {
                        if (fit < .52) text.SetFontSize(size * .86);
                        double balanced = Math.Clamp(text.WidthIncludingTrailingWhitespace * .55, width * .7, width);
                        text.MaxTextWidth = balanced;
                        text.MaxLineCount = 2;
                        if (balanced < width && text.Height > size * 2.9) text.MaxTextWidth = width;
                    }
                }
                if (text.MaxTextWidth == 0) text.MaxTextWidth = width;
            }
            _labels[key] = text;
        }
        dc.DrawText(text, new(x + (width - text.MaxTextWidth) * .5, y - text.Height * .5));
    }

    private static void Box(DrawingContext dc, Brush brush, Rect bounds, double radius, Pen? pen = null) =>
        dc.DrawRoundedRectangle(brush, pen, bounds, radius, radius);

    protected override void OnRender(DrawingContext dc)
    {
        var f = _frame;
        bool vertical = _edge is TaskbarEdge.Left or TaskbarEdge.Right;
        var dock = _edge switch
        {
            TaskbarEdge.Top => new Point(157, 87), TaskbarEdge.Left => new Point(26, 127),
            TaskbarEdge.Right => new Point(312, 127), _ => new Point(157, 169)
        };
        var home = new Point(169, _edge == TaskbarEdge.Top ? 144 : 116);
        Point start = f.Lesson == CapsuleLesson.Lift ? dock : home;
        Point end = f.Lesson switch
        {
            CapsuleLesson.Focus => new(169, 87),
            CapsuleLesson.Throw => new(169 + _side * 35, 124),
            CapsuleLesson.Dock => dock,
            _ => home
        };
        double t = _reduced && vertical && f.Lesson is CapsuleLesson.Lift or CapsuleLesson.Dock
            ? f.Lesson == CapsuleLesson.Lift ? 1 : 0 : f.Travel;
        double atDock = f.Lesson == CapsuleLesson.Lift ? 1 - t : f.Lesson == CapsuleLesson.Dock ? t : 0;
        var center = start + (end - start) * t;
        double scale = (1 - f.Squeeze) * (1 - .145 * atDock);
        if (f.Lesson == CapsuleLesson.Throw) scale *= 1 - .26 * t;
        double folded = vertical ? atDock : 0;
        var target = f.Lesson == CapsuleLesson.Focus ? new Rect(12, 69, 314, 112) :
            new Rect(_side > 0 ? 211 : 15, 84, 112, 78);
        dc.PushClip(Bounds);
        dc.DrawGeometry(_plate, null, Bounds);
        dc.DrawEllipse(_bloom, null, new(315, 140), 208, 165);
        dc.DrawEllipse(_light, null, new(61, 185), 218, 119);
        if (_cover != Brushes.Transparent && !SystemParameters.HighContrast)
        {
            dc.PushOpacityMask(Fade);
            dc.DrawRectangle(_cover, null, new(75, 51, 303, 188));
            dc.Pop();
        }
        DrawHeading(dc);

        // The desktop copy remains in place between the first lift and the next press.
        double scene = _reduced ? 1 : Math.Min(1, Math.Min(f.Fraction, 1 - f.Fraction) * 10);
        dc.PushOpacity(scene);
        if (f.Lesson == CapsuleLesson.Throw)
        {
            Box(dc, Shade, target, 10, Edge);
            Box(dc, Glass, new(target.X + 39, target.Bottom + 5, 34, 2), 1);
        }
        else if (f.Lesson == CapsuleLesson.Focus)
        {
            dc.DrawLine(Edge, new(30, 69), new(308, 69));
            dc.DrawLine(_track, new(148, 69), new(190, 69));
        }
        else DrawDock(dc, dock, vertical);
        if (_reduced)
        {
            // Keep the direction visible even when a static capsule covers both endpoints.
            var delta = end - start;
            bool sideways = Math.Abs(delta.X) > Math.Abs(delta.Y);
            Point arrow = sideways ? new(169, 80) : new(50, 120);
            double direction = Math.Sign(sideways ? delta.X : delta.Y);
            var v = sideways ? new Vector(direction, 0) : new Vector(0, direction);
            var n = new Vector(-v.Y, v.X);
            dc.DrawLine(_track, arrow - v * 10, arrow + v * 10);
            dc.DrawLine(_track, arrow + v * 10, arrow + v * 5 + n * 5);
            dc.DrawLine(_track, arrow + v * 10, arrow + v * 5 - n * 5);
        }
        dc.Pop();
        bool keep = f.Lesson == CapsuleLesson.Lift && f.Fraction > .5 || f.Lesson == CapsuleLesson.Focus && f.Fraction < .5;
        dc.PushOpacity(keep ? 1 : scene);
        if (f.Reveal > 0) DrawFlight(dc, center, scale, target);
        else DrawCapsule(dc, center, scale, folded);
        var cursor = new Point(center.X + 2 * (1 - folded) * scale + (1 - f.Approach) * 35,
            center.Y + 4 + (1 - f.Approach) * 7);
        DrawPointer(dc, cursor);
        dc.Pop();
        dc.Pop();
        dc.DrawGeometry(null, Edge, Bounds);
    }

    private void DrawHeading(DrawingContext dc)
    {
        var f = _frame;
        var main = Translations.Get("CapsuleGuide." + f.Lesson);
        var sub = Translations.Get("CapsuleGuide." + (f.Lesson == CapsuleLesson.Throw ?
            _side == 1 ? "RightHint" : "LeftHint" : f.Lesson + "Hint"));
        double enter = _reduced ? 1 : Math.Min(1, f.Fraction * 14);
        dc.PushOpacity(_reduced ? 1 : Math.Min(enter, (1 - f.Fraction) * 20));
        Text(dc, main, 18, Ink, 21, 27 + 3 * (1 - enter), 245, true);
        Text(dc, sub, 12.5, Subtle, 21, 51 + 3 * (1 - enter), 257);
        dc.Pop();

        // One turn around the spindle for the whole guide. The etched rings
        // and the advancing arc replace the row of separate progress bars.
        Point spindle = new(297, 37);
        for (int i = 0; i < 6; i++)
        {
            dc.PushOpacity(1 - i * .17);
            dc.DrawEllipse(null, Hair, spindle, 21 + i * 3.5, 21 + i * 3.5);
            dc.Pop();
        }
        dc.DrawEllipse(Shade, Edge, spindle, 17, 17);
        double progress = (f.Index + f.Fraction) / (_side == 0 ? 3 : 4);
        double a = Math.Tau * Math.Min(.9999, progress);
        var groove = new StreamGeometry();
        using (var path = groove.Open())
        {
            path.BeginFigure(new(spindle.X, spindle.Y - 17), false, false);
            path.ArcTo(new(spindle.X + Math.Sin(a) * 17, spindle.Y - Math.Cos(a) * 17),
                new Size(17, 17), 0, a > Math.PI, SweepDirection.Clockwise, true, true);
        }
        groove.Freeze();
        dc.DrawGeometry(null, _track, groove);
        Text(dc, $"{f.Index + 1:00}", 11.5, _accent, 282, 37, 30, true, true);
    }

    private static void DrawDock(DrawingContext dc, Point dock, bool vertical)
    {
        // A short run of neutral Windows glyphs leaves the album as the only colour.
        Rect shelf = vertical ? new(dock.X - 21, 69, 42, 116) :
            new(0, dock.Y - 21, 338, 42);
        Box(dc, Shade, shelf, vertical ? 18 : 0);
        double x = vertical ? dock.X - 6 : 34, y = vertical ? 80 : dock.Y - 6;
        for (int i = 0; i < 4; i++)
            Box(dc, Glass, new(x + i % 2 * 6.6, y + i / 2 * 6.6, 5.6, 5.6), .55);
        if (vertical) return;
        dc.DrawEllipse(null, Edge, new(61, dock.Y - 1.5), 4.5, 4.5);
        dc.DrawLine(Edge, new(64, dock.Y + 2), new(68, dock.Y + 6));
        dc.DrawLine(Edge, new(269, dock.Y + 2), new(273, dock.Y - 2));
        dc.DrawLine(Edge, new(273, dock.Y - 2), new(277, dock.Y + 2));
        Box(dc, Brushes.Transparent, new(289, dock.Y - 4, 14, 8), 2, Edge);
        Box(dc, Glass, new(291, dock.Y - 2, 9, 4), .8);
        Box(dc, Glass, new(304.5, dock.Y - 1.5, 1, 3), .5);
    }

    private void DrawFlight(DrawingContext dc, Point center, double scale, Rect target)
    {
        var src = new Rect(center.X - 94 * scale, center.Y - 19 * scale, 188 * scale, 38 * scale);
        var flight = CapsuleFlight.Frame(src, target, _frame.Reveal);
        var bounds = new Rect(flight.Left, flight.Top, flight.Width, flight.Height);
        var pos = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        var handoff = CapsuleFlight.TypeHandoff(flight.AmbientFieldOpacity);
        double r = Math.Max(flight.CornerRadius, 10);
        dc.DrawEllipse(_light, null, pos, bounds.Width * .8, bounds.Height);
        dc.PushClip(Frozen(new RectangleGeometry(bounds, r, r)));
        Box(dc, _shell, bounds, r);
        if (handoff.Image > 0)
        {
            dc.PushOpacity(handoff.Image);
            DrawCapsule(dc, pos, scale, 0);
            dc.Pop();
        }
        dc.PushOpacity(flight.AmbientFieldOpacity);
        dc.DrawEllipse(_bloom, null, target.TopRight, target.Width, target.Height * 1.35);
        dc.DrawEllipse(_light, null, target.BottomLeft, target.Width * .82, target.Height);
        dc.Pop();
        if (handoff.Line > 0 && _frame.Reveal > .5)
        {
            double y = target.Y + target.Height / 2 + (1 - _frame.Reveal) * 16;
            bool wide = _frame.Lesson == CapsuleLesson.Focus;
            double size = wide ? 15.5 : 10.5, spacing = wide ? 32 : 22;
            dc.PushOpacity(handoff.Line * CapsuleCardGesture.Ease(_frame.Reveal, .5, .82));
            Text(dc, _line, size, Ink, target.X + 10, y, target.Width - 20, true, true);
            dc.PushOpacity(.68);
            Text(dc, _previous, size * .78, Subtle, target.X + 10, y - spacing, target.Width - 20, false, true);
            Text(dc, _next, size * .78, Subtle, target.X + 10, y + spacing, target.Width - 20, false, true);
            dc.Pop();
            dc.Pop();
        }
        dc.Pop();
        Box(dc, Brushes.Transparent, bounds, r, Edge);
    }

    private void DrawPointer(DrawingContext dc, Point cursor)
    {
        var f = _frame;
        double visibility = _reduced ? 1 : Math.Min(f.Approach * 2, Math.Clamp((.88 - f.Fraction) * 6, 0, 1));
        dc.PushOpacity(Math.Min(1, visibility) * (1 - Math.Min(1, f.Reveal * 4)));
        if (f.Pressure > 0)
        {
            dc.PushOpacity(.6 * f.Pressure);
            dc.DrawEllipse(Glass, _rim, cursor, 7.5, 7.5);
            dc.Pop();
        }
        dc.PushTransform(Frozen(new TranslateTransform(cursor.X, cursor.Y)));
        dc.PushTransform(Frozen(new ScaleTransform(.9 - .15 * f.Pressure, .9 - .15 * f.Pressure)));
        dc.DrawGeometry(Ink, SystemParameters.HighContrast ? null : CursorEdge, Pointer);
        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    private void DrawCapsule(DrawingContext dc, Point center, double scale, double folded)
    {
        dc.PushTransform(Frozen(new TranslateTransform(center.X, center.Y)));
        dc.PushTransform(Frozen(new ScaleTransform(scale, scale)));
        double width = 188 - 150 * folded;
        // Slow the real pickup down just enough to see the little album card.
        double fold = !_reduced && _frame.Lesson == CapsuleLesson.Lift ?
            CapsuleCardGesture.Ease(_frame.Travel, .02, .32) * (1 - CapsuleCardGesture.Ease(_frame.Travel, .46, .94)) : 0;
        var pose = CapsuleLift.Frame(new(-width / 2, -19, width, 38),
            new(-width / 2 + 19, 0), 14.5, 2, fold);
        var shell = pose.Shell;
        dc.DrawEllipse(_light, null, new(0, 0), width * .89, 57);
        Box(dc, Shade, new(shell.X, shell.Y + 3, shell.Width, shell.Height + 1), pose.Corner);
        Box(dc, _shell, shell, pose.Corner, Edge);
        dc.PushOpacity(.92 * _frame.Pressure);
        Box(dc, Brushes.Transparent, shell, pose.Corner, _rim);
        dc.Pop();
        Point pivot = pose.Album;
        dc.PushTransform(Frozen(new RotateTransform(_frame.Angle, pivot.X, 0)));
        dc.DrawEllipse(_cover, Edge, pivot, pose.Radius, pose.Radius);
        if (_cover == Brushes.Transparent)
        {
            dc.DrawEllipse(null, Edge, pivot, 12, 12);
            dc.DrawEllipse(_accent, null, pivot, 6.5, 6.5);
            dc.DrawEllipse(_shell, null, pivot, 1.25, 1.25);
        }
        dc.Pop();
        if (folded < .8 && pose.Content > 0)
        {
            dc.PushClip(Frozen(new RectangleGeometry(new Rect(pivot.X + 17, -13, width - 40, 26))));
            dc.PushTransform(Frozen(new TranslateTransform(75 * folded, 0)));
            dc.PushOpacity((1 - folded / .8) * pose.Content);
            Text(dc, _title, 12, Ink, -54, -3, 80, true);
            Box(dc, Glass, new(-54, 8, 76, 1.5), .75);
            Box(dc, _accent, new(-54, 8, 76 * _position, 1.5), .75);
            if (_frame.Lesson == CapsuleLesson.Focus && (_frame.Travel > .81 || _reduced))
                Text(dc, Translations.Get("CapsuleGuide.Badge"), 11, _accent, 34, 0, 45, true, true);
            else
            {
                dc.PushTransform(Frozen(new TranslateTransform(42, 0)));
                dc.PushTransform(Frozen(new ScaleTransform(-1, 1)));
                dc.DrawGeometry(Subtle, null, Skip);
                dc.Pop();
                dc.Pop();
                Box(dc, Ink, new(53, -5, 2.5, 10), .6);
                Box(dc, Ink, new(58, -5, 2.5, 10), .6);
                dc.PushTransform(Frozen(new TranslateTransform(72, 0)));
                dc.DrawGeometry(Subtle, null, Skip);
                dc.Pop();
            }
            dc.Pop();
            dc.Pop();
            dc.Pop();
        }
        dc.Pop();
        dc.Pop();
    }
}
