using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AFMediaBar.Classes.Utils;

/// <summary>
/// 生成并缓存可无缝平铺的 128×128 零均值三角分布（TPDF）蓝噪点微抖动画刷，
/// 用于在 WPF 8 位 BGRA8888 合成通道下消除深色/浅色径向与线性渐变上的同心色带（纹路），
/// 同时不抬高暗部黑位、不引入肉眼可见的低频颗粒斑块。
/// Generates and caches seamless tileable 128x128 zero-mean triangular-PDF (TPDF) blue-noise micro-dither brushes.
/// Eliminates concentric 8-bit BGRA8888 quantization banding across dark and light gradients in WPF
/// without lifting black levels or introducing clumpy low-frequency grain.
/// </summary>
public static class BlueNoiseDitherBrush
{
    /// <summary>无缝蓝噪点纹理瓦片的边长（像素 / DIP）。 / Tile dimension in pixels and DIPs for the seamless blue-noise mask.</summary>
    public const int TileSize = 128;

    private static readonly ConditionalWeakTable<FrameworkElement, Grain> Mounted = new();

    internal static ImageBrush ForDpi(bool light, DpiScale scale)
    {
        var source = light ? LightSurface : DarkSurface;
        if (scale.DpiScaleX == 1 && scale.DpiScaleY == 1) return source;
        var brush = source.CloneCurrentValue();
        brush.Viewport = new Rect(0, 0, TileSize / scale.DpiScaleX, TileSize / scale.DpiScaleY);
        brush.Stretch = Stretch.Fill;
        brush.Freeze();
        return brush;
    }

    internal static void Apply(FrameworkElement target, DependencyProperty property, bool light) =>
        Mounted.GetValue(target, el => new Grain(el, property)).Refresh(light, VisualTreeHelper.GetDpi(target));

    private sealed class Grain
    {
        private readonly FrameworkElement _target;
        private readonly DependencyProperty _property;
        private Window? _window;
        private ImageBrush? _brush;
        private bool _light;
        private DpiScale _dpi;

        internal Grain(FrameworkElement target, DependencyProperty property)
        {
            _target = target;
            _property = property;
            target.Loaded += (_, _) => Attach();
            target.Unloaded += (_, _) => Detach();
            if (target.IsLoaded) Attach();
        }

        private void Attach()
        {
            Detach();
            _window = Window.GetWindow(_target);
            if (_window != null) _window.DpiChanged += OnDpiChanged;
            Refresh(_light, VisualTreeHelper.GetDpi(_target));
        }

        private void Detach()
        {
            if (_window != null) _window.DpiChanged -= OnDpiChanged;
            _window = null;
        }

        private void OnDpiChanged(object sender, DpiChangedEventArgs e) => Refresh(_light, e.NewDpi);

        internal void Refresh(bool light, DpiScale dpi)
        {
            if (_brush is null || light != _light || _dpi.DpiScaleX != dpi.DpiScaleX || _dpi.DpiScaleY != dpi.DpiScaleY)
                _brush = ForDpi(_light = light, _dpi = dpi);
            _target.SetCurrentValue(_property, _brush);
        }
    }

    private const int TileMask = TileSize - 1;
    private const int TileArea = TileSize * TileSize;
    private const int SpectralShapingIterations = 4;

    // 5-tap separable Gaussian (sigma ~ 1.05) used toroidally to strip low-frequency clumps
    // while keeping isotropic pixel-scale high-frequency repulsion with zero tile seams.
    private static readonly double[] LowPassKernel = [0.06136, 0.24477, 0.38774, 0.24477, 0.06136];

    private static readonly Lazy<double[]> SharedBlueNoiseField = new(GenerateZeroMeanTpdfBlueNoiseField, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<ImageBrush> DarkSurfaceBrush = new(() => BuildBrush(forLightSurface: false), LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<ImageBrush> LightSurfaceBrush = new(() => BuildBrush(forLightSurface: true), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>适用于深色及中高饱和专辑色域的冻结蓝噪点抖动画刷（默认实例）。 / Frozen blue-noise dither brush calibrated for dark and chromatic album color fields (default instance).</summary>
    public static ImageBrush Instance => DarkSurfaceBrush.Value;

    /// <summary>针对深色丝绒底面校准零均值正负微扰的冻结蓝噪点画刷。 / Frozen blue-noise brush balanced for symmetric zero-mean perturbation on dark velvet color fields.</summary>
    public static ImageBrush DarkSurface => DarkSurfaceBrush.Value;

    /// <summary>针对浅色雪花石膏纸面校准零均值正负微扰的冻结蓝噪点画刷。 / Frozen blue-noise brush balanced for symmetric zero-mean perturbation on light alabaster paper fields.</summary>
    public static ImageBrush LightSurface => LightSurfaceBrush.Value;

    /// <summary>
    /// 按表面明暗极性生成冻结的 128×128 Pbgra32 蓝噪点抖动位图。
    /// Creates a frozen 128x128 premultiplied BGRA32 blue-noise dither bitmap calibrated for the requested surface polarity.
    /// </summary>
    /// <param name="forLightSurface">为 true 时按浅色纸面校准正负透明权重；否则按深色丝绒底面校准。 / When true, balances bright/dark alpha weights for light paper; otherwise balances for dark velvet surfaces.</param>
    /// <returns>已冻结的无缝 128×128 Pbgra32 位图。 / Frozen seamless 128x128 Pbgra32 bitmap source.</returns>
    public static BitmapSource CreateTile(bool forLightSurface = false)
    {
        var noise = SharedBlueNoiseField.Value;
        var pixels = new byte[TileArea * 4];

        // Standard SrcOver alpha blending produces asymmetric steps on very dark (C ≈ 38) vs
        // very light (C ≈ 215) surfaces: black pixels shift by (-a * C), while white pixels shift
        // by (+a * (255 - C)). Scaling the opposite-polarity alpha peak by ~46/255 restores exact
        // zero-mean +/-1.3 LSB dithering with zero black-level lift and zero white-level dimming.
        double positiveMaxAlpha = forLightSurface ? 255.0 : 46.0;
        double negativeMaxAlpha = forLightSurface ? 48.0 : 255.0;

        for (int i = 0; i < TileArea; i++)
        {
            double sample = noise[i];
            int offset = i * 4;
            if (sample > 0.0)
            {
                byte alpha = (byte)Math.Clamp((int)Math.Round(sample * positiveMaxAlpha), 0, 255);
                // Premultiplied white in Pbgra32: B = G = R = A.
                pixels[offset] = alpha;
                pixels[offset + 1] = alpha;
                pixels[offset + 2] = alpha;
                pixels[offset + 3] = alpha;
            }
            else if (sample < 0.0)
            {
                byte alpha = (byte)Math.Clamp((int)Math.Round(-sample * negativeMaxAlpha), 0, 255);
                // Premultiplied black in Pbgra32: B = G = R = 0, A = alpha.
                pixels[offset] = 0;
                pixels[offset + 1] = 0;
                pixels[offset + 2] = 0;
                pixels[offset + 3] = alpha;
            }
        }

        var bitmap = BitmapSource.Create(
            TileSize,
            TileSize,
            96.0,
            96.0,
            PixelFormats.Pbgra32,
            null,
            pixels,
            TileSize * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static ImageBrush BuildBrush(bool forLightSurface)
    {
        var brush = new ImageBrush(CreateTile(forLightSurface))
        {
            TileMode = TileMode.Tile,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, TileSize, TileSize),
            Stretch = Stretch.None
        };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.NearestNeighbor);
        RenderOptions.SetCachingHint(brush, CachingHint.Cache);
        brush.Freeze();
        return brush;
    }

    private static double[] GenerateZeroMeanTpdfBlueNoiseField()
    {
        var field = new double[TileArea];
        var scratch = new double[TileArea];
        var highPass = new double[TileArea];
        var indices = new int[TileArea];

        // Deterministic SplitMix64 seed so the dither mask is identical across runs and platforms.
        ulong state = 0x9E3779B97F4A7C15UL;
        for (int i = 0; i < TileArea; i++)
            field[i] = NextUnit(ref state) * 2.0 - 1.0;

        double k0 = LowPassKernel[0];
        double k1 = LowPassKernel[1];
        double k2 = LowPassKernel[2];
        double k3 = LowPassKernel[3];
        double k4 = LowPassKernel[4];

        for (int iteration = 0; iteration < SpectralShapingIterations; iteration++)
        {
            // Horizontal toroidal Gaussian pass.
            for (int y = 0; y < TileSize; y++)
            {
                int row = y * TileSize;
                for (int x = 0; x < TileSize; x++)
                {
                    scratch[row + x] =
                        field[row + ((x - 2) & TileMask)] * k0 +
                        field[row + ((x - 1) & TileMask)] * k1 +
                        field[row + x] * k2 +
                        field[row + ((x + 1) & TileMask)] * k3 +
                        field[row + ((x + 2) & TileMask)] * k4;
                }
            }

            // Vertical toroidal Gaussian pass and high-pass extraction.
            for (int y = 0; y < TileSize; y++)
            {
                int rm2 = ((y - 2) & TileMask) * TileSize;
                int rm1 = ((y - 1) & TileMask) * TileSize;
                int r0 = y * TileSize;
                int rp1 = ((y + 1) & TileMask) * TileSize;
                int rp2 = ((y + 2) & TileMask) * TileSize;
                for (int x = 0; x < TileSize; x++)
                {
                    double low =
                        scratch[rm2 + x] * k0 +
                        scratch[rm1 + x] * k1 +
                        scratch[r0 + x] * k2 +
                        scratch[rp1 + x] * k3 +
                        scratch[rp2 + x] * k4;
                    highPass[r0 + x] = field[r0 + x] - low;
                }
            }

            // Reset pixel index map before sorting so each highPass[i] remains paired with pixel i.
            for (int i = 0; i < TileArea; i++)
                indices[i] = i;

            // Rank-map the high-pass spatial order onto an exact zero-mean Triangular PDF [-1, +1].
            Array.Sort(highPass, indices);
            for (int rank = 0; rank < TileArea; rank++)
            {
                double p = (rank + 0.5) / TileArea;
                double tpdf = p < 0.5
                    ? Math.Sqrt(2.0 * p) - 1.0
                    : 1.0 - Math.Sqrt(2.0 * (1.0 - p));
                field[indices[rank]] = tpdf;
            }
        }

        return field;
    }

    private static double NextUnit(ref ulong state)
    {
        state += 0x9E3779B97F4A7C15UL;
        ulong z = state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;
        return (z >> 11) * (1.0 / (1UL << 53));
    }
}
