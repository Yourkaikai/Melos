using System.Windows;
using System.Windows.Media;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarFullPanelWindow
{
    private void UpdatePanelGlowFlow() => UpdatePlaybackMotion();

    private void StopPanelGlowFlowForClose()
    {
        PanelGradFlow?.ReleaseResources();
        if (PanelBackgroundLayer is not null)
            Components.AlbumLightEffect.Sync(SleeveSurface, PanelBackgroundLayer, false);
    }

    /// <summary>
    /// Animates the 5-stop base linear gradient along a smooth OKLCH cosine arch so the card's
    /// backdrop transitions seamlessly from sleeve seam through stage body to right shadow depth
    /// with zero mid-card slope ridge or gray RGB dip.
    /// </summary>
    private void AnimateColorFieldBaseGradient(
        in PanelColorFieldPolicy.ColorFieldPalette field,
        bool animate,
        TimeSpan duration)
    {
        var shoulderLeft = BlendOklch(field.FieldStart, field.FieldMid, 0.62);
        var shoulderRight = BlendOklch(field.FieldEnd, field.FieldMid, 0.62);

        AnimateColor(ColorFieldGradStart, GradientStop.ColorProperty, field.FieldStart, animate, duration);
        if (ColorFieldGradMid1 is not null)
            AnimateColor(ColorFieldGradMid1, GradientStop.ColorProperty, shoulderLeft, animate, duration);
        AnimateColor(ColorFieldGradMid, GradientStop.ColorProperty, field.FieldMid, animate, duration);
        if (ColorFieldGradMid2 is not null)
            AnimateColor(ColorFieldGradMid2, GradientStop.ColorProperty, shoulderRight, animate, duration);
        AnimateColor(ColorFieldGradEnd, GradientStop.ColorProperty, field.FieldEnd, animate, duration);
    }

    /// <summary>
    /// Synchronizes the tiled 128x128 zero-mean TPDF blue-noise micro-dither veil over the color-field
    /// background layer to eliminate 8-bit BGRA8888 contour banding while preserving silky clarity.
    /// </summary>
    private void SyncColorFieldDitherVeil(
        in PanelColorFieldPolicy.ColorFieldPalette field,
        bool animate,
        TimeSpan duration)
    {
        if (ColorFieldDitherGrain is null) return;

        bool defaultTheme = PanelPreferences.VisualTheme == PlayerVisualTheme.Default && !SystemParameters.HighContrast;
        bool enableDither = defaultTheme && HardwarePerformanceTierPolicy.CurrentBudget.AllowBlueNoiseDither;
        Components.AlbumLightEffect.Sync(SleeveSurface, PanelBackgroundLayer,
            enableDither && _paletteArtwork is not null && !field.UsesSilverLight);
        if (Components.SilverLightEffect.Sync(ColorFieldDitherGrain, ColorFieldOrbCanvas, field, defaultTheme, enableDither))
            return;
        if (!enableDither)
        {
            if (ColorFieldDitherGrain.Opacity > 0.0005)
                Components.GlassControlMotion.Animate(ColorFieldDitherGrain, UIElement.OpacityProperty, 0.0, duration, animate);
            else
                ColorFieldDitherGrain.Opacity = 0.0;
            return;
        }

        BlueNoiseDitherBrush.Apply(ColorFieldDitherGrain, System.Windows.Shapes.Shape.FillProperty, field.IsLightSurface);

        double targetOpacity;
        if (field.IsLightSurface)
        {
            // Light alabaster paper: whisper-subtle +/-0.9 LSB zero-mean dither.
            targetOpacity = 0.018;
        }
        else
        {
            // Dark velvet fields (L <= 0.24) have the fewest 8-bit sRGB quantization levels and
            // receive exact +/-1.35 LSB zero-mean TPDF dithering (~0.036); luminous daylight chromatic
            // stages taper gently down toward ~0.024 so grain remains imperceptible across all covers.
            double midL = OklchColor.FromColor(field.FieldMid).L;
            double stageBrightness = Math.Clamp((midL - 0.24) / 0.20, 0.0, 1.0);
            targetOpacity = 0.036 - 0.012 * stageBrightness;
        }

        if (Math.Abs(ColorFieldDitherGrain.Opacity - targetOpacity) > 0.0005)
            Components.GlassControlMotion.Animate(ColorFieldDitherGrain, UIElement.OpacityProperty, targetOpacity, duration, animate);
    }

    private static Color BlendOklch(Color first, Color second, double amount)
    {
        double t = Math.Clamp(amount, 0.0, 1.0);
        var a = OklchColor.FromColor(first);
        var b = OklchColor.FromColor(second);
        double l = a.L + (b.L - a.L) * t;
        double c = a.C + (b.C - a.C) * t;
        double h = a.C < 0.008 ? b.H
            : b.C < 0.008 ? a.H
            : OklchColor.LerpHue(a.H, b.H, t);
        return new OklchColor(l, c, h).ToColor();
    }
}
