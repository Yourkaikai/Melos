using System.Windows;
using System.Windows.Media;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Views.Windows;

public partial class UpdateCeremonyCardWindow
{
    // One sample on open. Changing tracks must not recolor a download in progress.
    private void ApplyAlbumTone(ImageSource? artwork)
    {
        var accent = artwork is null ? default : OklchColor.FromColor(PanelArtworkPalettePolicy.Resolve(artwork).Accent);
        var strength = OpticalColorCurve.IsNeutralChroma(accent.C) ? 0 : Math.Clamp(accent.C / 0.12, 0, 1);
        Color Tone(double lightness, double chroma) =>
            new OklchColor(lightness, chroma * strength, accent.H).ToColor();

        static SolidColorBrush Ink(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        var surface = new RadialGradientBrush
        {
            Center = new Point(0.14, 0.28),
            GradientOrigin = new Point(0.14, 0.28),
            RadiusX = 0.88,
            RadiusY = 1.18,
            Opacity = 0.98,
            GradientStops =
            {
                new GradientStop(Tone(0.365, 0.054), 0),
                new GradientStop(Tone(0.242, 0.026), 0.53),
                new GradientStop(Tone(0.187, 0.009), 1)
            }
        };
        surface.Freeze();
        var sleeve = new LinearGradientBrush(Tone(0.48, 0.075), Tone(0.65, 0.082), 65);
        sleeve.Freeze();
        var accentInk = Ink(Tone(0.82, 0.065));
        Turntable.SetPrintColors(sleeve, Ink(Tone(0.49, 0.09)), accentInk);

        Resources["UpdatePaper"] = surface;
        Resources["UpdatePrimary"] = Ink(Tone(0.94, 0.023));
        Resources["UpdateArrow"] = Resources["UpdateDoneArrow"] = accentInk;
        Resources["UpdateVersion"] = Resources["UpdateMeta"] = Ink(Tone(0.80, 0.014));
        Resources["UpdateDetail"] = Ink(Tone(0.88, 0.012));
        Resources["UpdateQuiet"] = Ink(Tone(0.49, 0.018));
    }
}
