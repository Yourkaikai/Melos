using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Components;

/// <summary>Still material samples used by the expanded player's theme selector.</summary>
public sealed class PanelThemeSwatch : FrameworkElement
{
    public static readonly DependencyProperty ThemeProperty = DependencyProperty.Register(
        nameof(Theme), typeof(PlayerVisualTheme), typeof(PanelThemeSwatch),
        new FrameworkPropertyMetadata(PlayerVisualTheme.Default, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ImageSource), typeof(PanelThemeSwatch),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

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

    private static readonly Lazy<BitmapSource> Water = new(() => LoadSample("caustics"));
    private static readonly Lazy<BitmapSource> NorthernLights = new(() => LoadSample("aurora"));

    private static readonly Brush DefaultStageBrush = CreateFrozenBrush(Color.FromRgb(0x14, 0x14, 0x18));
    private static readonly Brush VinylDiscBrush = CreateFrozenBrush(Color.FromRgb(0x0B, 0x0B, 0x0E));
    private static readonly Pen VinylEdgePen = CreateFrozenPen(Color.FromRgb(0x28, 0x28, 0x32), 0.7);
    private static readonly Pen VinylGroovePen = CreateFrozenPen(Color.FromRgb(0x1E, 0x1E, 0x25), 0.55);
    private static readonly Brush VinylLabelBrush = CreateFrozenBrush(Color.FromRgb(0xD8, 0xD8, 0xE0));
    private static readonly Brush VinylSpindleBrush = CreateFrozenBrush(Color.FromRgb(0x09, 0x09, 0x0B));
    private static readonly Brush CoverShadowBrush = CreateFrozenBrush(Color.FromRgb(0x09, 0x09, 0x0B));
    private static readonly Pen CoverRimPen = CreateFrozenPen(Color.FromArgb(46, 255, 255, 255), 0.75);
    private static readonly Pen SwatchBezelPen = CreateFrozenPen(Color.FromArgb(40, 224, 224, 236), 0.75);

    public PanelThemeSwatch()
    {
        IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (RenderSize.Width < 1 || RenderSize.Height < 1) return;

        var bounds = new Rect(RenderSize);
        dc.PushClip(new RectangleGeometry(bounds, 6, 6));
        if (Theme == PlayerVisualTheme.Default)
        {
            dc.DrawRectangle(DefaultStageBrush, null, bounds);
            var center = new Point(bounds.Width * 0.66, bounds.Height * 0.56);
            double discRadius = bounds.Height * 0.72;
            dc.DrawEllipse(VinylDiscBrush, VinylEdgePen, center, discRadius, discRadius);
            for (int ring = 1; ring <= 4; ring++)
            {
                double r = discRadius * (0.42 + ring * 0.13);
                dc.DrawEllipse(null, VinylGroovePen, center, r, r);
            }
            double labelRadius = bounds.Height * 0.21;
            dc.DrawEllipse(VinylLabelBrush, null, center, labelRadius, labelRadius);
            double spindleRadius = bounds.Height * 0.055;
            dc.DrawEllipse(VinylSpindleBrush, null, center, spindleRadius, spindleRadius);

            if (Source is { } cover)
            {
                double side = bounds.Height * 0.84;
                var sleeve = new Rect(bounds.Width * 0.20, bounds.Height * 0.08, side, side);
                dc.PushTransform(new RotateTransform(-6, sleeve.X + side / 2, sleeve.Y + side / 2));
                dc.DrawRoundedRectangle(CoverShadowBrush, null,
                    new Rect(sleeve.X + 1.0, sleeve.Y + 1.2, side, side), 1.5, 1.5);
                dc.DrawRoundedRectangle(new ImageBrush(cover) { Stretch = Stretch.UniformToFill }, CoverRimPen, sleeve, 1.5, 1.5);
                dc.Pop();
            }
        }
        else
        {
            var image = Theme == PlayerVisualTheme.Caustics ? Water.Value : NorthernLights.Value;
            dc.DrawImage(image, bounds);
        }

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
