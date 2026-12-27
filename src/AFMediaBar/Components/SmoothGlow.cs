using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AFMediaBar.Components;

/// <summary>A cached light texture, quantized once at physical-pixel resolution.
/// Opacity and drift reuse the texture; no timer or rendering subscription is needed.</summary>
public sealed class SmoothGlow : Border
{
    private readonly SmoothGlowRaster _raster = new();
    private BitmapSource? _texture;
    private RadialGradientBrush? _sampledGradient;
    private TextureGeometry _geometry;
    private Rect _textureBounds;

    internal ReusableTexture? SharedTexture { get; set; }

    /// <summary>创建平滑光晕图层，并在元素离开可视化树时释放当前强引用的离屏位图以允许后台压缩回收。 / Initializes the smooth glow layer and drops its strong bitmap reference on unload so idle compaction can reclaim it.</summary>
    public SmoothGlow()
    {
        Unloaded += (_, _) => ReleaseTexture();
    }

    /// <summary>主动释放当前持有的量化光晕纹理强引用。 / Releases the strong reference to the quantized glow bitmap.</summary>
    public void ReleaseTexture()
    {
        _texture = null;
        _sampledGradient = null;
    }

    internal readonly record struct TextureGeometry(Size Size, double DpiX, double DpiY,
        double Overscan, bool Dither, bool SoftFalloff);

    // One exact, frozen texture per panel layer can survive a quick reopen.
    // Keep only a weak bitmap reference so closing the player still permits memory reclamation.
    internal sealed class ReusableTexture
    {
        private WeakReference<BitmapSource>? _image;
        private TextureGeometry _geometry;
        private RadialGradientBrush? _gradient;

        internal (BitmapSource Image, RadialGradientBrush Gradient)? Find(TextureGeometry geometry, RadialGradientBrush gradient)
        {
            if (_geometry == geometry && _gradient is { } sampled && HasSameColors(sampled, gradient) &&
                _image is { } image && image.TryGetTarget(out var frozen))
                return (frozen, sampled);

            return null;
        }

        internal void Remember(TextureGeometry geometry, RadialGradientBrush gradient, BitmapSource image)
        {
            _geometry = geometry;
            _gradient = gradient;
            if (_image is null)
                _image = new WeakReference<BitmapSource>(image);
            else
                _image.SetTarget(image);
        }
    }

    public static readonly DependencyProperty DitherProperty = DependencyProperty.Register(
        nameof(Dither), typeof(bool), typeof(SmoothGlow),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender, ClearTexture));

    public bool Dither { get => (bool)GetValue(DitherProperty); set => SetValue(DitherProperty, value); }

    public static readonly DependencyProperty OverscanProperty = DependencyProperty.Register(
        nameof(Overscan), typeof(double), typeof(SmoothGlow),
        new FrameworkPropertyMetadata(24d, FrameworkPropertyMetadataOptions.AffectsRender, ClearTexture,
            (_, value) => double.IsFinite((double)value) ? Math.Clamp((double)value, 0, 128) : 24d));

    public double Overscan { get => (double)GetValue(OverscanProperty); set => SetValue(OverscanProperty, value); }

    public static readonly DependencyProperty SoftFalloffProperty = DependencyProperty.Register(
        nameof(SoftFalloff), typeof(bool), typeof(SmoothGlow),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, ClearTexture));

    public bool SoftFalloff { get => (bool)GetValue(SoftFalloffProperty); set => SetValue(SoftFalloffProperty, value); }
    private static void ClearTexture(DependencyObject target, DependencyPropertyChangedEventArgs args) =>
        ((SmoothGlow)target)._texture = null;

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _texture = null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (Background is not RadialGradientBrush gradient || ActualWidth <= 0 || ActualHeight <= 0) return;
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        var geometry = new TextureGeometry(RenderSize, dpi.DpiScaleX, dpi.DpiScaleY, Overscan, Dither, SoftFalloff);
        if (_texture is null || _geometry != geometry || _sampledGradient is null || !HasSameColors(_sampledGradient, gradient))
        {
            _geometry = geometry;
            // Overscan prevents a moving light from exposing a straight texture edge.
            double padX = Math.Ceiling(Overscan * dpi.DpiScaleX) / dpi.DpiScaleX;
            double padY = Math.Ceiling(Overscan * dpi.DpiScaleY) / dpi.DpiScaleY;
            _textureBounds = new Rect(-padX, -padY, ActualWidth + 2 * padX, ActualHeight + 2 * padY);
            if (SharedTexture?.Find(geometry, gradient) is { } shared)
            {
                (_texture, _sampledGradient) = shared;
            }
            else
            {
                _texture = _raster.Create(gradient, RenderSize, _textureBounds, dpi, Dither, SoftFalloff);
                _sampledGradient = gradient.CloneCurrentValue();
                _sampledGradient.RelativeTransform = Transform.Identity;
                _sampledGradient.Freeze();
                SharedTexture?.Remember(geometry, _sampledGradient, _texture);
            }
        }
        Matrix translation = gradient.RelativeTransform.Value;
        translation.OffsetX *= ActualWidth;
        translation.OffsetY *= ActualHeight;
        drawing.PushClip(FrozenDrawing.Value(new RectangleGeometry(new Rect(RenderSize))));
        drawing.PushTransform(FrozenDrawing.Value(new MatrixTransform(translation)));
        drawing.DrawImage(_texture, _textureBounds);
        drawing.Pop();
        drawing.Pop();
    }

    private static bool HasSameColors(RadialGradientBrush sampled, RadialGradientBrush gradient)
    {
        if (sampled.Center != gradient.Center || sampled.RadiusX != gradient.RadiusX || sampled.RadiusY != gradient.RadiusY ||
            sampled.GradientStops.Count != gradient.GradientStops.Count) return false;
        for (int i = 0; i < sampled.GradientStops.Count; i++)
            if (sampled.GradientStops[i].Color != gradient.GradientStops[i].Color ||
                sampled.GradientStops[i].Offset != gradient.GradientStops[i].Offset) return false;
        return true;
    }
}
