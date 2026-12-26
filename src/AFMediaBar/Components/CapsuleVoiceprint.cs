using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using System.Windows;
using System.Windows.Media;

namespace AFMediaBar.Components;

/// <summary>
/// 歌词后方的声纹沿用展开卡旋律频段，不参与测量或输入，也不单独开定时器。
/// A layout-neutral lyric backdrop driven by the panel's melody bands and the host's existing clock.
/// </summary>
internal sealed class CapsuleVoiceprint : FrameworkElement
{
    private const int Channels = 44;
    private readonly double[] _levels = new double[Channels];
    private SolidColorBrush _brush = Brushes.Transparent;
    private bool _hasSignal;

    public CapsuleVoiceprint() { }

    internal void SetTint(Color color)
    {
        if (_brush.Color == color) return;
        _brush = new SolidColorBrush(color);
        _brush.Freeze();
        if (_hasSignal) InvalidateVisual();
    }

    internal void Reset()
    {
        if (!_hasSignal) return;
        Array.Clear(_levels);
        _hasSignal = false;
        InvalidateVisual();
    }

    internal void SetFrame(ReadOnlySpan<float> bands, double elapsedSeconds)
    {
        if (bands.IsEmpty)
        {
            Reset();
            return;
        }
        Span<double> targets = stackalloc double[Channels];
        PanelMelodyPolicy.MapAcousticField(bands, PanelMelodyStyle.VelvetFilaments, targets, 1);
        double dt = Math.Clamp(elapsedSeconds, 1.0 / 120, .25);
        double rise = 1 - Math.Exp(-dt / .046);
        double fall = 1 - Math.Exp(-dt / .145);
        bool changed = false;
        bool audible = false;
        for (int i = 0; i < Channels; i++)
        {
            double target = double.IsFinite(targets[i]) ? targets[i] : 0;
            double last = _levels[i];
            double next = last + (target - last) * (target > last ? rise : fall);
            if (Math.Abs(next - target) < .002) next = target;
            changed |= next != last;
            audible |= next > .012;
            _levels[i] = next;
        }
        bool redraw = audible != _hasSignal || audible && changed;
        _hasSignal = audible;
        if (redraw) InvalidateVisual();
    }

    internal static bool Fits(Size size) => size.Width >= 24 && size.Height >= 8;

    protected override void OnRender(DrawingContext dc)
    {
        var size = RenderSize;
        if (!_hasSignal || !Fits(size)) return;
        double center = size.Height * .5;
        double reach = Math.Min(13, center - 1);
        int count = Math.Clamp((int)Math.Round(size.Width / 5.3), 6, Channels);
        double pitch = size.Width / count;
        double radius = Math.Min(pitch * .24, 1.45);
        // Leave a soft edge next to the sleeve and controls. No baseline crosses the text.
        for (int i = 0; i < count; i++)
        {
            double u = (i + .5) / count;
            double index = u * (Channels - 1);
            int left = (int)index;
            double value = _levels[left] + (_levels[left + 1] - _levels[left]) * (index - left);
            if (value <= .012) continue;
            double envelope = Math.Min(1, Math.Min(u, 1 - u) * 6);
            double halfHeight = reach * Math.Sqrt(value) * envelope;
            if (halfHeight < .45) continue;
            dc.DrawEllipse(_brush, null, new Point(size.Width * u, center), radius, halfHeight);
        }
    }
}
