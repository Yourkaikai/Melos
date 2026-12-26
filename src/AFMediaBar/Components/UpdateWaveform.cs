using System.Windows;
using System.Windows.Media;

namespace AFMediaBar.Components;

/// <summary>
/// 唱片更新卡的波形进度尺，游标位置只由下载进度决定。
/// A waveform ruler with a playhead locked to the displayed transfer fraction.
/// </summary>
public sealed class UpdateWaveform : FrameworkElement
{
    private static readonly Brush Ink = InkBrush(35, 34, 31);
    private static readonly Brush Quiet = InkBrush(184, 181, 170);
    private static readonly Brush Needle = InkBrush(213, 57, 18);
    private Brush _played = Ink;
    private Brush _remaining = Quiet;
    private Brush _marker = Needle;
    private double _fraction;
    private bool _waiting;

    internal void SetInk(Brush played, Brush remaining, Brush marker)
    {
        (_played, _remaining, _marker) = (played, remaining, marker);
        InvalidateVisual();
    }

    internal void SetPosition(double fraction, bool waiting)
    {
        if ((_fraction, _waiting) == (fraction, waiting))
            return;

        (_fraction, _waiting) = (fraction, waiting);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth - 4;
        if (width < 4 || ActualHeight < 6)
            return;

        double center = ActualHeight / 2;
        double cursor = 2 + _fraction * width;
        int intervals = (int)(width / 3.6);
        for (int i = 0; i <= intervals; i++)
        {
            double u = (double)i / intervals;
            double x = 2 + width * u;
            double envelope = .5 + .26 * Math.Sin(18 * u - .9) + .18 * Math.Sin(43 * u);
            double amplitude = .35 + .65 * Math.Abs(Math.Sin(1.41 * i) * Math.Cos(2.18 * i));
            double h = 1.3 + (center - 4) * envelope * amplitude;
            var brush = !_waiting && x <= cursor ? _played : _remaining;
            dc.DrawRoundedRectangle(brush, null, new Rect(x - .95, center - h, 1.9, h * 2), .95, .95);
        }

        if (!_waiting)
        {
            dc.DrawRectangle(_marker, null, new Rect(cursor - 1, 1, 2, ActualHeight - 2));
            dc.DrawEllipse(_marker, null, new Point(cursor, 2.5), 2.5, 2.5);
        }
    }

    private static Brush InkBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
