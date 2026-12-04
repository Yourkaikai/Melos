using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AFMediaBar.Components;

/// <summary>为窗口、音频区、性能区和 HiFi 窗口选择玻璃材质。 / Selects glass materials for the window, audio, stats, and HiFi window surfaces.</summary>
public enum NeonGlassMaterial { Window, Audio, Stats, HiFiWindow }

/// <summary>
/// Nine-slice photographic glass: all corners stay round when optional sections change
/// the window height. Text, icons, sliders and media commands remain native controls.
/// </summary>
public sealed class NeonGlassSurface : FrameworkElement
{
    public static readonly DependencyProperty MaterialProperty = DependencyProperty.Register(
        nameof(Material), typeof(NeonGlassMaterial), typeof(NeonGlassSurface),
        new FrameworkPropertyMetadata(NeonGlassMaterial.Audio, FrameworkPropertyMetadataOptions.AffectsRender));
    public NeonGlassMaterial Material { get => (NeonGlassMaterial)GetValue(MaterialProperty); set => SetValue(MaterialProperty, value); }

    private static readonly IReadOnlyDictionary<NeonGlassMaterial, Lazy<BitmapSource[]>> Materials = new Dictionary<NeonGlassMaterial, Lazy<BitmapSource[]>>
    {
        [NeonGlassMaterial.Window] = new(() => LoadSlices("window-backdrop.png")),
        [NeonGlassMaterial.Audio] = new(() => LoadSlices("audio-material.png")),
        [NeonGlassMaterial.Stats] = new(() => LoadSlices("stats-material.png")),
        [NeonGlassMaterial.HiFiWindow] = new(() => LoadSlices("hifi-window.png"))
    };
    public NeonGlassSurface() { IsHitTestVisible = false; }

    private static BitmapSource[] LoadSlices(string name)
    {
        var image = new BitmapImage(new Uri($"pack://application:,,,/AFMediaBar;component/Assets/Nocturne/{name}"));
        image.Freeze();
        const int corner = 64;
        int[] xs = [0, corner, image.PixelWidth - corner];
        int[] ys = [0, corner, image.PixelHeight - corner];
        int[] widths = [corner, image.PixelWidth - corner * 2, corner];
        int[] heights = [corner, image.PixelHeight - corner * 2, corner];
        var slices = new BitmapSource[9];
        for (int row = 0; row < 3; row++)
        for (int col = 0; col < 3; col++)
        {
            var slice = new CroppedBitmap(image, new Int32Rect(xs[col], ys[row], widths[col], heights[row]));
            slice.Freeze(); slices[row * 3 + col] = slice;
        }
        return slices;
    }
    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        double inset = Material is NeonGlassMaterial.Window or NeonGlassMaterial.HiFiWindow ? 0 : -3;
        double width = ActualWidth - inset * 2, height = ActualHeight - inset * 2;
        double corner = Math.Min(21.5, Math.Min(width, height) / 2);
        double[] xs = [inset, corner + inset, width - corner + inset];
        double[] ys = [inset, corner + inset, height - corner + inset];
        double[] widths = [corner, Math.Max(0, width - corner * 2), corner];
        double[] heights = [corner, Math.Max(0, height - corner * 2), corner];
        var slices = Materials[Material].Value;
        for (int row = 0; row < 3; row++)
        for (int col = 0; col < 3; col++)
            if (widths[col] > 0 && heights[row] > 0)
                // Slight overlap prevents subpixel sampling seams at fractional DPI.
                context.DrawImage(slices[row * 3 + col], new Rect(xs[col], ys[row], widths[col] + (col < 2 ? 0.35 : 0), heights[row] + (row < 2 ? 0.35 : 0)));
    }
}
