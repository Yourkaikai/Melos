using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class GradFlowCompatibilityTests
{
    [STATestMethod]
    public void SoftwareWindowDrawsBoundedMaterialWithoutStartingTheAnimation()
    {
        var size = new Size(768, 240);
        // Create a hidden window and select software composition for this target only.
        using var source = new HwndSource(new HwndSourceParameters("GradFlow software rendering")
        {
            WindowStyle = 0,
            Width = (int)size.Width,
            Height = (int)size.Height,
        });
        source.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
        var surface = new GradFlowSurface();
        source.RootVisual = surface;
        surface.Configure(PlayerVisualTheme.Aurora, null, capsule: false);
        surface.Measure(size);
        surface.Arrange(new Rect(size));
        surface.UpdateLayout();
        surface.SetPlayback(active: true, strength: 1);

        Assert.IsFalse(surface.HardwareSupported);
        Assert.IsFalse(surface.IsRunning);
        Assert.IsInstanceOfType<Image>(surface.Child);
        var bitmap = (BitmapSource)((Image)surface.Child).Source;
        Assert.IsTrue(bitmap.PixelWidth is > 0 and <= 256);
        Assert.AreEqual((double)bitmap.PixelWidth / bitmap.PixelHeight, size.Width / size.Height, 0.05);
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        Assert.IsTrue(pixels.Chunk(4).Select(pixel => pixel[1]).Distinct().Count() > 1);
    }
}
