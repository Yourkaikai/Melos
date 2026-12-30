using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Services;
using AFMediaBar.Components;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class SettingsSelectionLensTests
{
    [STATestMethod]
    public void ScrolledContentAppearsAtTheBarOnceAndClearsOnDetach()
    {
        var source = new StackPanel { Width = 200 };
        foreach (var brush in new[] { Brushes.Red, Brushes.Lime, Brushes.Blue })
            source.Children.Add(new Border { Background = brush, Height = 60 });
        var parent = new Canvas();
        parent.Children.Add(source);
        var glass = new SettingsScrollGlass(new Grid(), new Button(), new Button()) { Visibility = Visibility.Visible };
        var bounds = new Rect(0, 0, 200, 40);
        Color Centre()
        {
            glass.Measure(bounds.Size);
            glass.Arrange(bounds);
            var bitmap = new RenderTargetBitmap(200, 40, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(glass);
            var pixel = new byte[4];
            bitmap.CopyPixels(new Int32Rect(100, 20, 1, 1), pixel, 4, 0);
            return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
        }

        foreach (int distance in new[] { 60, 120, 60 })
        {
            Canvas.SetTop(source, -distance);
            parent.Measure(bounds.Size);
            parent.Arrange(bounds);
            glass.Sample(source, new Rect(0, distance, 200, 40));
            Color c = Centre();
            Assert.IsTrue(distance == 60 ? c.G > c.B + 60 : c.B > c.G + 60, $"offset={distance}, got {c}");
        }
        glass.ClearSource();
        Assert.AreEqual(0, Centre().A);
        var sample = (Border)((Grid)glass.Children[0]).Children[0];
        Assert.IsNull(((VisualBrush)sample.Background).Visual);
    }

    [TestMethod]
    public void SpringStretchesInTransitButCannotReboundOutsideTheInset()
    {
        foreach (double distance in new[] { -540d, -42d, 42d, 540d })
        {
            bool crossed = false;
            bool stretched = false;
            for (int i = 0; i <= 100; i++)
            {
                double t = SettingsSpring.Instance.Ease(i / 100d);
                var (offset, stretch) = SettingsSelectionLens.TravelAxis(distance, 160, t);
                crossed |= Math.Abs(offset) > Math.Abs(distance);
                stretched |= stretch > 0.025;
                Assert.IsTrue(Math.Abs(offset) <= Math.Abs(distance) + 1.5);
                Assert.IsTrue(stretch is > -0.02 and <= 0.18);
                if (i is 0 or 100)
                {
                    Assert.AreEqual(i == 0 ? 0 : distance, offset);
                    Assert.AreEqual(0d, stretch);
                }
            }
            Assert.IsTrue(crossed && stretched);
        }
    }

    [STATestMethod]
    public void HeaderGlassLeavesNativeButtonsAloneAndReleasesTheSurfaceOnFallback()
    {
        var header = new Grid();
        var eye = new Button { HorizontalAlignment = HorizontalAlignment.Right, Width = 40, Margin = new Thickness(8, 0, 46, 0) };
        var undo = new Button { HorizontalAlignment = HorizontalAlignment.Right, Width = 40, IsEnabled = false };
        header.Children.Add(eye);
        header.Children.Add(undo);
        var glass = new SettingsScrollGlass(header, eye, undo);
        var bounds = new Rect(0, 0, 294, 40);
        header.Measure(bounds.Size);
        header.Arrange(bounds);
        var origin = eye.TranslatePoint(default, header);
        for (int i = 0; i < 2; i++)
        {
            glass.Activate();
            glass.Activate();
            Assert.AreEqual(1, header.Resources.MergedDictionaries.Count);
            Assert.IsFalse(glass.IsHitTestVisible);
            Assert.AreEqual(Visibility.Visible, glass.Visibility);
            var effect = (SettingsStripEffect)glass.Effect;
            glass.Sample(new Border(), bounds);
            glass.Deactivate();
            Assert.IsFalse(effect.HasAnimatedProperties);
            Assert.IsNull(glass.Effect);
            Assert.AreEqual(Visibility.Hidden, glass.Visibility);
            Assert.AreEqual(0, header.Resources.MergedDictionaries.Count);
            Assert.AreEqual(origin, eye.TranslatePoint(default, header));
            Assert.IsTrue(eye.IsEnabled);
            Assert.IsFalse(undo.IsEnabled);
        }
    }

    [STATestMethod]
    public void GlassJoinsOnlyTheRequestedPairAndKeepsAConcaveNeck()
    {
        var effect = new SettingsStripEffect();
        effect.SetBounds(new Size(294, 40), 180, 228);
        var surface = new DrawingVisual { Effect = effect };
        using (var dc = surface.RenderOpen())
            dc.DrawRectangle(Brushes.Gray, null, new Rect(0, 0, 294, 40));
        void Check(double left, double right)
        {
            effect.SetValue(SettingsStripEffect.LeftJoinProperty, left);
            effect.SetValue(SettingsStripEffect.RightJoinProperty, right);
            var image = new RenderTargetBitmap(588, 80, 192, 192, PixelFormats.Pbgra32);
            image.Render(surface);
            byte Alpha(int x, int y)
            {
                var pixel = new byte[4];
                image.CopyPixels(new Int32Rect(x * 2, y * 2, 1, 1), pixel, 4, 0);
                return pixel[3];
            }
            Assert.AreEqual(left > 0 ? 255 : 0, Alpha(204, 20));
            Assert.AreEqual(right > 0 ? 255 : 0, Alpha(251, 20));
            Assert.AreEqual(0, Alpha(204, 2));
            Assert.AreEqual(0, Alpha(251, 2));
            Assert.AreEqual(255, Alpha(228, 2));
            if (left == 1)
            {
                // The highlight must not swap sides at the join's centre line.
                var bgra = new byte[8];
                for (int y = 0; y < 80; y++)
                {
                    image.CopyPixels(new Int32Rect(407, y, 2, 1), bgra, 8, 0);
                    Assert.IsTrue(Math.Abs(bgra[0] - bgra[4]) < 15, $"Split highlight at y={y}");
                }
            }
        }
        Check(0, 0);
        Check(0.76, 0);
        Check(0, 1);
        Check(1, 1);
        Check(0, 0);
    }

    [TestMethod]
    public void LensRequiresAnAcceleratedBudgetAndAShader()
    {
        foreach (var tier in Enum.GetValues<HardwarePerformanceTier>())
        {
            Assert.IsFalse(SettingsSelectionLens.SupportsLens(tier, shaderAvailable: false));
            Assert.AreEqual(tier is HardwarePerformanceTier.High or HardwarePerformanceTier.Balanced,
                SettingsSelectionLens.SupportsLens(tier, shaderAvailable: true));
        }
    }

    [STATestMethod]
    public void MenuRefractsThePageAndBoundsTheContrastOfTransmittedHighlightsAt192Dpi()
    {
        const int width = 250, height = 208;
        foreach (var dark in new[] { true, false })
        {
            var surface = new DrawingVisual { Effect = new SettingsLensEffect(new Size(width, height), 32, lightSheet: !dark) };
            var background = dark ? Brushes.Black : Brushes.White;
            var opposite = dark ? Brushes.White : Brushes.Black;
            using (var dc = surface.RenderOpen())
            {
                dc.DrawRectangle(background, null, new Rect(0, 0, width, height));
                // A narrow stripe only 7–12 units inside the edge is bent into the rim.
                dc.DrawRectangle(opposite, null, new Rect(7, 0, 5, height));
                dc.DrawRectangle(opposite, null, new Rect(100, 0, 50, height));
            }
            var bitmap = new RenderTargetBitmap(2 * width, 2 * height, 192, 192, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            Color At(int x)
            {
                var pixel = new byte[4];
                bitmap.CopyPixels(new Int32Rect(x * 2, height, 1, 1), pixel, 4, 0);
                return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
            }
            var plain = At(60);
            var transmitted = At(125);
            Assert.IsTrue(surface.Effect.IsFrozen);
            Assert.AreEqual(255, plain.A);
            Assert.IsTrue(dark ? plain.G is >= 50 and <= 59 : plain.G >= 246, $"{plain}");
            Assert.IsTrue(Math.Abs(transmitted.G - plain.G) >= 32, $"{plain}, {transmitted}");
            Assert.IsTrue(Math.Abs(At(2).G - plain.G) >= 30, $"Rim {At(2)} on {plain}");
            Assert.AreEqual(plain, At(98));
            Assert.AreEqual(plain, At(151));
            var palette = SettingsGlassPalette.CreateWindowGlass(dark, solidFallback: false);
            var text = ((SolidColorBrush)palette["AfSettingsPrimaryTextBrush"]).Color;
            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(transmitted, text) >= 4.5, $"{transmitted}, {text}");
        }
    }

    [STATestMethod]
    public void LensBendsLightFromInsideTheRimButLeavesTheCentreUndisturbed()
    {
        // A constant white outline cannot pull the two different coloured bars into the rim.
        const int width = 164, height = 38;
        var glass = new DrawingVisual { Effect = new SettingsLensEffect(new Size(width, height), 13) };
        using (var dc = glass.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, width, height));
            dc.DrawRectangle(Brushes.Red, null, new Rect(5, 0, 6, height));
            dc.DrawRectangle(Brushes.Blue, null, new Rect(width - 11, 0, 6, height));
            dc.DrawRectangle(Brushes.Lime, null, new Rect(80, 0, 4, height));
        }
        var image = new RenderTargetBitmap(2 * width, 2 * height, 192, 192, PixelFormats.Pbgra32);
        image.Render(glass);
        Color At(int x)
        {
            var row = new byte[4];
            image.CopyPixels(new Int32Rect(x, height, 1, 1), row, 4, 0);
            return Color.FromRgb(row[2], row[1], row[0]);
        }
        Assert.IsTrue(glass.Effect.IsFrozen);
        Assert.IsTrue(At(4).R > At(4).B + 100, $"Left rim: {At(4)}");
        Assert.IsTrue(At(2 * width - 5).B > At(2 * width - 5).R + 100, $"Right rim: {At(2 * width - 5)}");
        Assert.AreEqual(Colors.Black, At(158));
        Assert.AreEqual(Colors.Lime, At(162));
        Assert.AreEqual(Colors.Black, At(170));
    }
}
