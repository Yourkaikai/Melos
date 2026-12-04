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

    private static readonly Lazy<BitmapSource> Record = new(() => LoadSample("default"));
    private static readonly Lazy<BitmapSource> Water = new(() => LoadSample("caustics"));
    private static readonly Lazy<BitmapSource> NorthernLights = new(() => LoadSample("aurora"));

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
        var image = Theme switch
        {
            PlayerVisualTheme.Caustics => Water.Value,
            PlayerVisualTheme.Aurora => NorthernLights.Value,
            _ => Record.Value
        };
        dc.DrawImage(image, bounds);

        if (Theme == PlayerVisualTheme.Default && Source is { } cover)
        {
            double side = bounds.Height * 0.86;
            var sleeve = new Rect(bounds.Width * 0.22, bounds.Height * 0.08, side, side);
            dc.PushTransform(new RotateTransform(-7, sleeve.X + side / 2, sleeve.Y + side / 2));
            dc.DrawRoundedRectangle(Brushes.DimGray, null,
                new Rect(sleeve.X + 0.8, sleeve.Y + 1.2, side, side), 1.2, 1.2);
            dc.DrawRoundedRectangle(new ImageBrush(cover) { Stretch = Stretch.UniformToFill }, null, sleeve, 1, 1);
            dc.Pop();
        }
        dc.Pop();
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
