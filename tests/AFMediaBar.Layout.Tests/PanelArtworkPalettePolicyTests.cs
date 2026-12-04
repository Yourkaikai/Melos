using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class PanelArtworkPalettePolicyTests
{
    private static readonly Color Surface = Color.FromRgb(0x30, 0x34, 0x3A);

    [DataTestMethod]
    [DataRow(0, 0, 0)]
    [DataRow(255, 255, 255)]
    [DataRow(20, 2, 8)]
    [DataRow(2, 8, 20)]
    [DataRow(96, 108, 113)]
    [DataRow(220, 10, 40)]
    [DataRow(255, 255, 0)]
    public void ExtremeAndMutedCovers_KeepReadableControlAndProgressLayers(int r, int g, int b)
    {
        var palette = PanelArtworkPalettePolicy.Resolve(Solid(Color.FromRgb((byte)r, (byte)g, (byte)b)));
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.Ink, Surface) >= 4.48);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.Highlight, Surface) >= 6.98);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.ProgressStart, Surface) >= 4.98);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.ProgressEnd, Surface) >= 6.98);
        Assert.IsTrue(Brightness(palette.Highlight) >= Brightness(palette.Ink));
        Assert.AreEqual((byte)255, palette.Accent.A);
    }

    [DataTestMethod]
    [DataRow(0)]
    [DataRow(128)]
    [DataRow(255)]
    public void GrayscaleCovers_RemainNeutralInsteadOfUsingAnUnrelatedSharedHue(int gray)
    {
        var palette = PanelArtworkPalettePolicy.Resolve(Solid(Color.FromRgb((byte)gray, (byte)gray, (byte)gray)), Colors.Magenta);
        int maximum = Math.Max(palette.Accent.R, Math.Max(palette.Accent.G, palette.Accent.B));
        int minimum = Math.Min(palette.Accent.R, Math.Min(palette.Accent.G, palette.Accent.B));
        Assert.IsTrue(maximum - minimum <= 2);
    }

    [TestMethod]
    public void MutedCover_PreservesSubduedSaturationAndHue()
    {
        var palette = PanelArtworkPalettePolicy.Resolve(Solid(Color.FromRgb(96, 108, 113)));
        Assert.IsTrue(palette.Accent.B > palette.Accent.R);
        Assert.IsTrue(palette.Accent.B - palette.Accent.R < 45, "A subdued blue-gray should not become neon blue.");
    }

    [TestMethod]
    public void VeryDarkChromaticCover_RetainsItsHueAndLiftsItsLightness()
    {
        var palette = PanelArtworkPalettePolicy.Resolve(Solid(Color.FromRgb(20, 2, 8)));
        Assert.IsTrue(palette.Accent.R > palette.Accent.G + 40);
        Assert.IsTrue(palette.Accent.R > palette.Accent.B);
        Assert.IsTrue(Brightness(palette.Accent) > 80);
    }

    [TestMethod]
    public void MulticoloredCover_ChoosesDominantHueInsteadOfAveragingComplementaryColors()
    {
        var bitmap = Pattern((x, _) => x < 24 ? Color.FromRgb(55, 80, 220) : Color.FromRgb(225, 150, 30));
        var palette = PanelArtworkPalettePolicy.Resolve(bitmap);
        Assert.IsTrue(palette.Accent.B > palette.Accent.R + 30);
        Assert.IsTrue(palette.Accent.B > palette.Accent.G + 30);
    }

    [TestMethod]
    public void TinyColoredSpeck_DoesNotRecolorAnOtherwiseNeutralCover()
    {
        var palette = PanelArtworkPalettePolicy.Resolve(Pattern((x, y) => x == 0 && y == 0 ? Colors.Red : Colors.Gray));
        Assert.IsTrue(Math.Abs(palette.Accent.R - palette.Accent.B) <= 2);
    }

    [TestMethod]
    public void TransparentPixelsAndMissingArtwork_UseTheSameSafeFallback()
    {
        var missing = PanelArtworkPalettePolicy.Resolve(null);
        var transparent = PanelArtworkPalettePolicy.Resolve(Solid(Color.FromArgb(0, 255, 0, 0)), Colors.Red);
        Assert.AreEqual(missing, transparent);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(missing.Ink, Surface) >= 4.48);
    }

    [TestMethod]
    public void PremultipliedAlpha_TransparentResidueDoesNotHijackVisibleHue()
    {
        var bitmap = Pattern((x, _) => x < 16 ? Color.FromArgb(0, 255, 0, 0) : Color.FromRgb(35, 180, 210));
        var premultiplied = new FormatConvertedBitmap(bitmap, PixelFormats.Pbgra32, null, 0);
        premultiplied.Freeze();
        var palette = PanelArtworkPalettePolicy.Resolve(premultiplied);
        Assert.IsTrue(palette.Accent.B > palette.Accent.R);
        Assert.IsTrue(palette.Accent.G > palette.Accent.R);
    }

    [TestMethod]
    public void RepeatedResolve_IsDeterministicAndDoesNotMutateSharedAccent()
    {
        var artwork = Pattern((x, _) => x < 18 ? Colors.Purple : Colors.Blue);
        var accent = Color.FromRgb(95, 60, 210);
        var first = PanelArtworkPalettePolicy.Resolve(artwork, accent);
        Assert.AreEqual(first, PanelArtworkPalettePolicy.Resolve(artwork, accent));
        Assert.AreEqual(Color.FromRgb(95, 60, 210), accent);
    }

    [TestMethod]
    public void ResolveAmbient_MonochromeAndGrayscaleCovers_StayNeutralMoonlightInsteadOfCyan()
    {
        Color?[] neutralSeeds =
        [
            null,
            Color.FromRgb(0, 0, 0),
            Color.FromRgb(106, 107, 107),
            Color.FromRgb(128, 128, 128),
            Color.FromRgb(255, 255, 255)
        ];

        foreach (bool isDark in new[] { true, false })
        {
            foreach (var seed in neutralSeeds)
            {
                var ambient = PanelArtworkPalettePolicy.ResolveAmbient(seed, isDark);
                foreach (var c in new[] { ambient.Primary, ambient.Secondary, ambient.Sheen })
                {
                    int spread = Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B));
                    Assert.IsTrue(spread <= 8, $"Neutral cover {seed} on {(isDark ? "dark" : "light")} produced colored ambient {c} (spread={spread}).");
                }
            }
        }
    }

    [TestMethod]
    public void ResolveAmbient_FullHueWheel_KeepsPerceptualBrightnessAndRefinedChroma()
    {
        Color[] hues =
        [
            Color.FromRgb(198, 40, 65),   // crimson
            Color.FromRgb(210, 95, 60),   // terracotta
            Color.FromRgb(222, 165, 45),  // amber
            Color.FromRgb(215, 235, 50),  // yellow-green
            Color.FromRgb(35, 185, 105),  // emerald
            Color.FromRgb(35, 185, 200),  // cyan
            Color.FromRgb(50, 115, 220),  // cobalt
            Color.FromRgb(145, 75, 215),  // violet
            Color.FromRgb(96, 108, 113)   // muted slate
        ];

        foreach (var seed in hues)
        {
            var dark = PanelArtworkPalettePolicy.ResolveAmbient(seed, isDarkTheme: true);
            var light = PanelArtworkPalettePolicy.ResolveAmbient(seed, isDarkTheme: false);
            Assert.IsTrue(Brightness(light.Primary) < Brightness(dark.Primary),
                $"Light theme rim {light.Primary} should deepen below dark theme rim {dark.Primary} for {seed}.");
            Assert.IsTrue(Brightness(dark.Primary) >= 135,
                $"Dark theme rim {dark.Primary} should stay luminous for {seed}.");
        }
    }

    private static double Brightness(Color color) => 0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B;
    private static BitmapSource Solid(Color color) => Pattern((_, _) => color);
    private static BitmapSource Pattern(Func<int, int, Color> pixel)
    {
        const int side = 32;
        var bytes = new byte[side * side * 4];
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                var color = pixel(x, y);
                int offset = (y * side + x) * 4;
                bytes[offset] = color.B;
                bytes[offset + 1] = color.G;
                bytes[offset + 2] = color.R;
                bytes[offset + 3] = color.A;
            }
        var bitmap = BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgra32, null, bytes, side * 4);
        bitmap.Freeze();
        return bitmap;
    }
}
