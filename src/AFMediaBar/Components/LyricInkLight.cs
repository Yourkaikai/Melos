using System.Windows.Media;
using AFMediaBar.Classes.Services.Lyrics;

namespace AFMediaBar.Components;

/// <summary>Samples a short album-coloured highlight along the sung strokes. The
/// presenters use the returned RGB in their existing foreground brushes. Glyph
/// coverage, alpha and geometry are never changed by the colour animation.</summary>
internal sealed class LyricInkLight
{
    internal readonly record struct Span(CapsuleLyricCue Cue, double From, double To);

    private Span[] _spans = [];
    private double _em, _head, _behind, _ahead, _direction;
    internal double Strength { get; private set; }
    internal Color Accent { get; set; }

    internal void SetLine(Span[] spans, double em)
    {
        _spans = spans;
        _em = em;
        Strength = 0;
    }

    internal void SetTime(double position, double strength)
    {
        Strength = 0;
        if (strength <= 0 || !double.IsFinite(position)) return;
        int i = LastStartedSpan(position);
        if (i < 0 || position >= _spans[i].Cue.RestAt) return;

        var span = _spans[i];
        var cue = span.Cue;
        double duration = cue.End - cue.Onset;
        double age = position - cue.Onset;
        double u = Math.Clamp(age / duration, 0, 1);
        _head = CursorX(span, position);
        double previousTime = position - 0.24;
        int previous = i;
        while (previous > 0 && previousTime < _spans[previous].Cue.Onset) previous--;
        _direction = span.To >= span.From ? 1 : -1;
        double wake = Math.Clamp((_head - CursorX(_spans[previous], previousTime)) * _direction, 0, 1.4 * _em);
        _behind = _em * 0.95 + wake;
        _ahead = _em * (0.66 + 0.15 * Math.Sin(Math.PI * u));

        bool joined = i > 0 && cue.Onset - _spans[i - 1].Cue.End <= 0.055;
        double attack = joined ? 1 : Smooth(age / Math.Min(0.10, duration * 0.35));
        double releaseStart = cue.End - Math.Min(0.07, duration * 0.18);
        bool carries = i + 1 < _spans.Length && _spans[i + 1].Cue.Onset - cue.End <= 0.055;
        double release = carries ? 1 : 1 - Smooth((position - releaseStart) / Math.Max(0.005, cue.RestAt - releaseStart));
        Strength = Math.Clamp(strength * attack * release * (0.84 + 0.16 * Math.Sin(Math.PI * u)), 0, 1);
    }

    // Keep the panel's foreground and pan on the same measured glyph as the light,
    // including the hold between syllables and the silence after a line.
    internal double? GetCursorX(double position)
    {
        if (_spans.Length == 0 || !double.IsFinite(position)) return null;
        int index = LastStartedSpan(position);
        return index < 0 ? _spans[0].From : CursorX(_spans[index], position);
    }

    internal bool Reaches(double left, double right)
    {
        if (Strength <= 0) return false;
        double start = _head - (_direction > 0 ? _behind : _ahead);
        double end = _head + (_direction > 0 ? _ahead : _behind);
        return right >= start && left <= end;
    }

    private int LastStartedSpan(double position)
    {
        int index = -1;
        while (index + 1 < _spans.Length && _spans[index + 1].Cue.Onset <= position) index++;
        return index;
    }

    internal Color Tint(Color ink, double x)
    {
        if (Strength <= 0) return ink;
        double distance = (x - _head) * _direction;
        double envelope = 1 - Smooth(distance < 0 ? -distance / _behind : distance / _ahead);
        if (envelope <= 0) return ink;
        // A narrow pearl highlight runs through a wider ribbon of album colour.
        // Dark text on a light taskbar retains a dark crest for contrast.
        bool lightInk = (ink.R * 0.299 + ink.G * 0.587 + ink.B * 0.114) >= 112;
        double crest = 1 - Smooth(Math.Abs(distance + _em * 0.10) / (_em * 0.56));
        double tint = lightInk ? 0.12 + 0.76 * crest : 0.32 + 0.48 * crest;
        double pole = lightInk ? 255 : 0;
        double amount = Strength * envelope;
        byte Channel(byte source, byte accent) =>
            (byte)Math.Round(source + (accent + (pole - accent) * tint - source) * amount);
        return Color.FromArgb(ink.A, Channel(ink.R, Accent.R), Channel(ink.G, Accent.G), Channel(ink.B, Accent.B));
    }

    private static double CursorX(Span span, double time)
    {
        double u = Math.Clamp((time - span.Cue.Onset) / (span.Cue.End - span.Cue.Onset), 0, 1);
        return span.From + (span.To - span.From) * (0.25 * u + 0.75 * Smooth(u));
    }

    private static double Smooth(double u)
    {
        u = Math.Clamp(u, 0, 1);
        return u * u * (3 - 2 * u);
    }
}
