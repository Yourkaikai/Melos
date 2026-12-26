using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 用离屏绘制验证频谱预览的实际形状、尺寸与采样节奏。
/// Checks the spectrum preview's actual shapes, dimensions and sample cadence using offscreen rendering.
/// </summary>
[TestClass]
public sealed class SpectrumSettingsPreviewTests
{
    [STATestMethod]
    public void Bug174_AllFourStylesRespondToCountHeightAndSensitivity()
    {
        var plot = new SpectrumSettingsPreview.Plot();
        var shapes = new List<byte[]>();
        foreach (var style in Enum.GetValues<SpectrumStyle>())
        {
            var normal = new SpectrumComponentSettings(9, 30, 100) { Style = style, ContentHeightDip = 14 };
            plot.Configure(normal, TimeSpan.Zero);
            var original = Render(plot);
            Assert.IsTrue(original.Any(a => a > 0));
            Assert.IsFalse(shapes.Any(frame => frame.SequenceEqual(original)), $"{style} duplicated another style.");
            shapes.Add(original);

            plot.Configure(normal with { BandCount = 24 }, TimeSpan.Zero);
            Assert.IsTrue(Width(Render(plot)) > 2 * Width(original), style.ToString());
            plot.Configure(normal with { ContentHeightDip = 34 }, TimeSpan.Zero);
            Assert.IsTrue(Height(Render(plot)) > Height(original), style.ToString());

            plot.Configure(normal with { SensitivityPercent = 10 }, TimeSpan.Zero);
            var quiet = Render(plot);
            plot.Configure(normal with { SensitivityPercent = 400 }, TimeSpan.Zero);
            Assert.IsTrue(Render(plot).Sum(x => (int)x) > quiet.Sum(x => (int)x), style.ToString());
        }
    }

    [STATestMethod]
    public void Bug174_RefreshRateChangesWhenTheNextSampleArrivesAndStopRestoresTheStill()
    {
        var plot = new SpectrumSettingsPreview.Plot();
        var time = TimeSpan.FromMilliseconds(100);
        var motion = MotionPolicy.Resolve(true, false, false);
        foreach (var rate in new[] { 5, 30 })
        {
            plot.Configure(SpectrumComponentSettings.Default with { RefreshRateHz = rate }, TimeSpan.Zero);
            var initial = Render(plot);
            plot.Advance(time, time, motion.FastDuration);
            Assert.AreEqual(rate == 5, initial.SequenceEqual(Render(plot)));
            plot.Advance(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero);
            CollectionAssert.AreEqual(initial, Render(plot));
        }
    }

    [TestMethod]
    public void Bug174_TaskbarSamplingAndDrawingStayCompactEvenAtFullSize()
    {
        foreach (int count in new[] { 9, 24 })
        foreach (double height in new[] { 14d, 18d, 34d })
        {
            var settings = SpectrumComponentSettings.Default with { BandCount = count, ContentHeightDip = height };
            Assert.AreEqual(4, SpectrumPresentationPolicy.ResolveTaskbarBandCount(count, false));
            Assert.AreEqual(5, SpectrumPresentationPolicy.ResolveTaskbarBandCount(count, true));
            Assert.AreEqual(14d, SpectrumPresentationPolicy.ResolveTaskbarHeightDip(settings, false));
            Assert.AreEqual(Math.Min(16, height), SpectrumPresentationPolicy.ResolveTaskbarHeightDip(settings, true));
        }
    }

    [TestMethod]
    public void Bug174_SettingsDiagramUsesThePageModelWithoutStartingAudioCapture()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src", "AFMediaBar", "AFMediaBar.csproj")))
            root = root.Parent;
        Assert.IsNotNull(root);
        var app = Path.Combine(root.FullName, "src", "AFMediaBar");
        var diagrams = XDocument.Load(Path.Combine(app, "Resources", "SettingsDiagrams.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var diagram = diagrams.Descendants().Single(el => (string?)el.Attribute(x + "Key") == "AfDiagramSpectrum");
        var preview = diagram.Descendants().Single(el => el.Name.LocalName == nameof(SpectrumSettingsPreview));
        Assert.AreEqual("{Binding ViewModel}", (string?)preview.Attribute("DataContext"));
        Assert.IsFalse(diagram.Descendants().Any(el => (string?)el.Attribute("Tag") == "demo-pulse"));

        var source = File.ReadAllText(Path.Combine(app, "Components", "SpectrumSettingsPreview.xaml.cs"));
        foreach (var dependency in new[] { "AudioMonitorService", "Wasapi", "GetSpectrum(", "SettingsManager.Set" })
            Assert.IsFalse(source.Contains(dependency, StringComparison.OrdinalIgnoreCase));
        StringAssert.Contains(source, "_timer.Tick -= OnFrame");
        StringAssert.Contains(source, "_source.PropertyChanged -= OnParameterChanged");
        StringAssert.Contains(source, "MotionPolicy.ResolveCurrent()");
    }

    [TestMethod]
    public void VoiceprintIsOptInAndPersistsIndependentlyOfTheCompactSpectrum()
    {
        var old = System.Text.Json.JsonSerializer.Deserialize<SpectrumComponentSettings>(
            """{"BandCount":24,"ContentHeightDip":30,"SensitivityPercent":140,"RefreshRateHz":15}""");
        Assert.IsFalse(old.Normalize().VoiceprintEnabled);
        var enabled = old with { VoiceprintEnabled = true };
        var restored = System.Text.Json.JsonSerializer.Deserialize<SpectrumComponentSettings>(
            System.Text.Json.JsonSerializer.Serialize(enabled)).Normalize();
        Assert.AreEqual(enabled, restored);
        Assert.IsFalse(SpectrumComponentSettings.Default.VoiceprintEnabled);
    }

    [STATestMethod]
    public void VoiceprintRendersRealBandPositionsAndClearsOnSignalLoss()
    {
        Assert.IsFalse(CapsuleVoiceprint.Fits(new Size(23, 26)));
        Assert.IsTrue(CapsuleVoiceprint.Fits(new Size(24, 26)));
        var wave = new CapsuleVoiceprint();
        wave.SetTint(Color.FromArgb(42, 255, 245, 235));
        Assert.AreEqual(0, Render(wave).Max());
        var sample = new float[PanelMelodyPolicy.MelodyBandCount];
        sample[4] = .9f;
        wave.SetFrame(sample, .1);
        var first = Render(wave);
        Assert.IsTrue(first.Max() is > 0 and <= 42);
        Array.Clear(sample);
        sample[^5] = .9f;
        wave.SetFrame(sample, .25);
        var second = Render(wave);
        Assert.IsFalse(first.SequenceEqual(second));
        Assert.IsTrue(first.Select((a, i) => (i % PixelWidth < PixelWidth / 2 ? 1 : -1) * a).Sum() > 0);
        Assert.IsTrue(second.Select((a, i) => (i % PixelWidth < PixelWidth / 2 ? 1 : -1) * a).Sum() < 0);
        wave.SetFrame([], .1);
        Assert.AreEqual(0, Render(wave).Max());
    }

    private const int PixelWidth = 440;
    private const int PixelHeight = 128;

    private static byte[] Render(FrameworkElement plot)
    {
        TextElement.SetForeground(plot, Brushes.Black);
        var size = new Size(PixelWidth / 2d, PixelHeight / 2d);
        plot.Measure(size);
        plot.Arrange(new Rect(size));
        plot.UpdateLayout();
        var bitmap = new RenderTargetBitmap(PixelWidth, PixelHeight, 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(plot);
        var pixels = new byte[PixelWidth * PixelHeight * 4];
        bitmap.CopyPixels(pixels, PixelWidth * 4, 0);
        var alpha = new byte[PixelWidth * PixelHeight];
        for (int i = 0; i < alpha.Length; i++) alpha[i] = pixels[i * 4 + 3];
        return alpha;
    }

    private static int Height(byte[] alpha) =>
        Array.FindLastIndex(alpha, value => value > 0) / PixelWidth - Array.FindIndex(alpha, value => value > 0) / PixelWidth + 1;

    private static int Width(byte[] alpha) =>
        Enumerable.Range(0, PixelWidth).Count(x => Enumerable.Range(0, PixelHeight).Any(y => alpha[y * PixelWidth + x] > 0));
}
