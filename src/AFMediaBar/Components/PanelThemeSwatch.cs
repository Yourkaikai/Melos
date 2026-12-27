using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Components;

/// <summary>展开卡片的静态材质示例。 / Still material samples for the expanded player.</summary>
public sealed class PanelThemeSwatch : FrameworkElement
{
    public static readonly DependencyProperty ThemeProperty = DependencyProperty.Register(
        nameof(Theme), typeof(PlayerVisualTheme), typeof(PanelThemeSwatch),
        new FrameworkPropertyMetadata(PlayerVisualTheme.Default, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ImageSource), typeof(PanelThemeSwatch),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender,
            static (owner, e) => ((PanelThemeSwatch)owner)._cover.ImageSource = e.NewValue as ImageSource));

    // The retained drawing must also release the old cover while the page is detached.
    private readonly ImageBrush _cover = new() { Stretch = Stretch.UniformToFill };

    public PlayerVisualTheme Theme
    {
        get => (PlayerVisualTheme)GetValue(ThemeProperty);
        set => SetValue(ThemeProperty, value);
    }

    public ImageSource? Source
    {
        get => (ImageSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    private static readonly DependencyProperty SamplesProperty = DependencyProperty.Register(
        "Samples", typeof(PanelThemeSamples), typeof(PanelThemeSwatch),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private static BitmapSource Gray(BitmapSource original)
    {
        var gray = new FormatConvertedBitmap(original, PixelFormats.Gray8, null, 0);
        gray.Freeze();
        return gray;
    }

    private static readonly Lazy<BitmapSource> Water = new(() => LoadSample("caustics"));
    private static readonly Lazy<BitmapSource> NorthernLights = new(() => LoadSample("aurora"));
    private static readonly Lazy<BitmapSource> GrayWater = new(() => Gray(Water.Value));
    private static readonly Lazy<BitmapSource> GrayLights = new(() => Gray(NorthernLights.Value));

    internal static BitmapSource? Texture(PlayerVisualTheme theme) => theme switch
    {
        PlayerVisualTheme.Caustics => Water.Value,
        PlayerVisualTheme.Aurora => NorthernLights.Value,
        _ => null
    };

    private static readonly Brush DefaultStageBrush = CreateFrozenBrush(Color.FromRgb(0x15, 0x15, 0x15));
    private static readonly Brush VinylDiscBrush = CreateFrozenBrush(Color.FromRgb(0x0B, 0x0B, 0x0B));
    private static readonly Pen VinylEdgePen = CreateFrozenPen(Color.FromRgb(0x2C, 0x2C, 0x2C), 0.7);
    private static readonly Pen VinylGroovePen = CreateFrozenPen(Color.FromRgb(0x20, 0x20, 0x20), 0.55);
    private static readonly Brush VinylLabelBrush = CreateFrozenBrush(Color.FromRgb(0xDC, 0xDC, 0xDC));
    private static readonly Brush VinylSpindleBrush = CreateFrozenBrush(Color.FromRgb(0x09, 0x09, 0x09));
    private static readonly Brush CoverShadowBrush = CreateFrozenBrush(Color.FromRgb(0x09, 0x09, 0x09));
    private static readonly Pen CoverRimPen = CreateFrozenPen(Color.FromArgb(46, 255, 255, 255), 0.75);
    private static readonly Pen SwatchBezelPen = CreateFrozenPen(Color.FromArgb(40, 224, 224, 224), 0.75);

    public PanelThemeSwatch()
    {
        IsHitTestVisible = false;
        SetResourceReference(SamplesProperty, typeof(PanelThemeSamples));
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (RenderSize.Width < 1 || RenderSize.Height < 1) return;

        var samples = GetValue(SamplesProperty) as PanelThemeSamples;
        var bounds = new Rect(RenderSize);
        dc.PushClip(FrozenDrawing.Value(new RectangleGeometry(bounds, 6, 6)));
        if (Theme == PlayerVisualTheme.Default)
        {
            dc.DrawRectangle(samples?.Stage ?? DefaultStageBrush, null, bounds);
            var center = new Point(bounds.Width * 0.66, bounds.Height * 0.56);
            double discRadius = bounds.Height * 0.72;
            dc.DrawEllipse(VinylDiscBrush, VinylEdgePen, center, discRadius, discRadius);
            for (int ring = 1; ring <= 4; ring++)
            {
                double r = discRadius * (0.42 + ring * 0.13);
                dc.DrawEllipse(null, VinylGroovePen, center, r, r);
            }
            double labelRadius = bounds.Height * 0.21;
            dc.DrawEllipse(samples?.Label ?? VinylLabelBrush, null, center, labelRadius, labelRadius);
            double spindleRadius = bounds.Height * 0.055;
            dc.DrawEllipse(VinylSpindleBrush, null, center, spindleRadius, spindleRadius);

            if (_cover.ImageSource != null)
            {
                double side = bounds.Height * 0.84;
                var sleeve = new Rect(bounds.Width * 0.20, bounds.Height * 0.08, side, side);
                dc.PushTransform(FrozenDrawing.Value(new RotateTransform(-6, sleeve.X + side / 2, sleeve.Y + side / 2)));
                dc.DrawRoundedRectangle(CoverShadowBrush, null,
                    new Rect(sleeve.X + 1.0, sleeve.Y + 1.2, side, side), 1.5, 1.5);
                dc.DrawRoundedRectangle(_cover, CoverRimPen, sleeve, 1.5, 1.5);
                dc.Pop();
            }
        }
        else if (Theme == PlayerVisualTheme.SolidColor)
        {
            dc.DrawRectangle(samples?.Solid ?? DefaultStageBrush, null, bounds);
            var ink = samples?.Ink ?? Brushes.White;
            double y = bounds.Height / 2;
            dc.DrawRoundedRectangle(ink, null, new Rect(9, y - 4, 26, 3), 1.5, 1.5);
            dc.PushOpacity(0.6);
            dc.DrawRoundedRectangle(ink, null, new Rect(9, y + 3, 16, 2), 1, 1);
            dc.Pop();
        }
        else if (samples?.Texture(Theme) is { } image)
            dc.DrawImage(image, bounds);
        else
            dc.DrawImage(Theme == PlayerVisualTheme.Caustics ? GrayWater.Value : GrayLights.Value, bounds);

        var bezelRect = new Rect(bounds.X + 0.375, bounds.Y + 0.375, Math.Max(0, bounds.Width - 0.75), Math.Max(0, bounds.Height - 0.75));
        dc.DrawRoundedRectangle(null, SwatchBezelPen, bezelRect, 5.6, 5.6);
        dc.Pop();
    }

    private static Brush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Pen CreateFrozenPen(Color color, double thickness)
    {
        var brush = CreateFrozenBrush(color);
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }

    private static BitmapSource LoadSample(string name)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri($"pack://application:,,,/AFMediaBar;component/Assets/Nocturne/theme-swatch-{name}.png");
        image.EndInit();
        image.Freeze();
        return image;
    }
}
