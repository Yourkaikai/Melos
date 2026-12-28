using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Services;
using System.Windows.Controls;
using System.Windows.Media;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class KineticLyricViewportTests
{
    private const string LongLine = "明月几时有把酒问青天不知天上宫阙今夕是何年我欲乘风归去又恐琼楼玉宇高处不胜寒";
    private const string NextLine = "春江潮水连海平海上明月共潮生滟滟随波千万里";

    [STATestMethod]
    [DoNotParallelize]
    public void ExpandedCardRendersOnlyTheCurrentLineInTheChosenColorAndRestoresAutoAt192Dpi()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(TaskbarFullPanelWindow);
        var panel = (TaskbarFullPanelWindow)RuntimeHelpers.GetUninitializedObject(type);
        typeof(FrameworkElement).GetConstructor(Type.EmptyTypes)!.Invoke(panel, null);
        var stage = panel.KineticLyricStage = CreateStage();
        var surface = Color.FromRgb(18, 20, 23);
        var field = SolidCardThemePalette.BuildColorFieldPalette(surface, false, false);
        type.GetField("_activeColorField", flags)!.SetValue(panel, field);
        var root = new Grid { Background = new SolidColorBrush(surface), Children = { stage } };
        VisualTreeHelper.SetRootDpi(root, new DpiScale(2, 2));
        var previous = SettingsManager.Current;
        try
        {
            SettingsManager.Current = new AppSettings();
            stage.SetLine("星光落在湖面上", false);
            stage.SetProgress(null, false, false, 0);
            Color Check(string? hex, Color expected)
            {
                SettingsManager.Current.FullPanelPresentation = new() { CardLyricColor = hex };
                type.GetMethod("ApplyCurrentLyricColor", flags)!.Invoke(panel, [false, false, TimeSpan.Zero]);
                Arrange(root, 360);
                var bitmap = new RenderTargetBitmap(720, 96, 192, 192, PixelFormats.Pbgra32);
                bitmap.Render(root);
                var pixels = new byte[720 * 96 * 4];
                bitmap.CopyPixels(pixels, 720 * 4, 0);
                int matches = 0;
                for (int i = 0; i < pixels.Length; i += 4)
                    if (Math.Abs(pixels[i] - expected.B) < 4 && Math.Abs(pixels[i + 1] - expected.G) < 4 &&
                        Math.Abs(pixels[i + 2] - expected.R) < 4) matches++;
                Assert.IsTrue(matches > 32, $"Expected {expected} on rendered glyphs, found {matches} pixels.");
                return (Color)typeof(KineticLyricPresenter).GetField("_unsungColor", flags)!.GetValue(stage)!;
            }
            var preview = Check("#FFBD79", SystemParameters.HighContrast ? field.LyricSung : Color.FromRgb(255, 189, 121));
            Assert.AreEqual(preview, Check(null, field.LyricSung));
        }
        finally
        {
            stage.ReleaseResources();
            SettingsManager.Current = previous;
        }
    }

    [STATestMethod]
    public void Bug480_PausedSeekDoesNotSlideTheNewLineOutOfViewAfterChangingDisplays()
    {
        var stage = CreateStage();
        var root = new Grid { UseLayoutRounding = true, Children = { stage } };
        foreach (double scale in new[] { 1, 1.25, 1.5, 1.75, 2, 1 })
        {
            VisualTreeHelper.SetRootDpi(root, new DpiScale(scale, scale));
            stage.SetLine(LongLine, false);
            stage.SetProgress(0.8, true, true, 0.65);
            Arrange(root, 300);
            Assert.IsTrue(stage.CurrentLineWidth > 500);

            // The jump sets the next line and its position in one turn. A paused
            // player will not deliver a later frame to correct the offset.
            stage.SetLine(NextLine, false);
            stage.SetProgress(0.75, true, true, 0.65);
            Arrange(root, 300);
            var start = FirstToken(stage).TranslatePoint(default, stage).X;
            var end = start + stage.CurrentLineWidth;
            Assert.AreEqual(stage.ActualWidth - 10, end, 1, $"Scale {scale}: start={start}, end={end}");
            Assert.AreEqual(0.75, stage.Progress);
        }
    }

    [STATestMethod]
    public void Bug480_NarrowLyricViewportKeepsTheEdgeFadeWithinItsBounds()
    {
        var stage = CreateStage();
        var root = new Grid { Children = { stage } };
        VisualTreeHelper.SetRootDpi(root, new DpiScale(1.5, 1.5));
        stage.SetLine(LongLine, false);
        stage.SetProgress(0.4, true, true, 0.65);
        foreach (double width in new[] { 300, 82, 48, 300 })
        {
            Arrange(root, width);
            var mask = (LinearGradientBrush)stage.OpacityMask;
            Assert.AreEqual(stage.ActualWidth, mask.EndPoint.X, 0.01);
            Assert.IsTrue(mask.GradientStops.All(stop => stop.Offset is >= 0 and <= 1));
        }
    }

    [STATestMethod]
    public void Bug480_TrimmedChineseLyricsUseDisplayedOffsetsAndRetainWordTiming()
    {
        var line = new LyricLine(0, 4, "　月光 ")
        {
            Words = [new LyricWord(0, 3, "月"), new LyricWord(3, 4, "光")]
        };
        var content = LyricLanguagePresentationPolicy.ResolveLine(line, LyricsLanguageMode.Bilingual);
        var stage = CreateStage();
        stage.SetLine(content.PrimaryText, false, content.TimingLine);
        Arrange(stage, 300);
        Assert.AreEqual("月", FirstToken(stage).Text);
        Assert.AreEqual(0.5, stage.ResolveProgress(line, 3)!.Value, 0.01);
    }

    [STATestMethod]
    [DataRow(PlayerVisualTheme.Caustics, "雨停了，云还没散")]
    [DataRow(PlayerVisualTheme.Aurora, "Rain on the window")]
    public void Bug1366_InterludePreviewKeepsLightInkOnDarkMaterial(PlayerVisualTheme theme, string text)
    {
        var material = theme == PlayerVisualTheme.Aurora ? GradFlowMaterialSettings.Aurora : GradFlowMaterialSettings.Caustics;
        var field = GradFlowSurface.ResolveMaterialField(theme, material, Colors.Gray);
        var stage = CreateStage();
        stage.ConfigurePalette(field.LyricSung, field.LyricPeak, field.LyricUnsung, field.LyricHalo);
        stage.SetLine(text, false);
        var parent = new Grid { Children = { stage } };
        stage.Margin = new Thickness(20, 0, 20, 0);
        Arrange(parent, 480);
        stage.SetProgress(0, true, false, 0);

        if (Environment.GetEnvironmentVariable("MELOS_AUDIT_VISUALS") is { Length: > 0 } output)
        {
            var colors = GradFlowSurface.ResolveMaterialColors(theme, material, Colors.Gray);
            var shader = new GradFlowEffect(theme)
            {
                Color1 = colors.Primary, Color2 = colors.Ground, Color3 = colors.Crest,
                Layout = new(2, material.Scale, 0, 0), Strength = 1, Noise = material.Noise
            };
            var background = GradFlowReferenceRenderer.Render(theme, shader, 960, 480, 2);
            parent.Background = new ImageBrush(new CroppedBitmap(background, new Int32Rect(0, 192, 960, 96)));
            parent.UpdateLayout();
            var image = new RenderTargetBitmap(960, 96, 192, 192, PixelFormats.Pbgra32);
            image.Render(parent);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var stream = File.Create(Path.Combine(output, $"interlude-{theme}.png"));
            encoder.Save(stream);
        }

        foreach (var progress in new[] { 0d, .03, .5, 1 })
        {
            stage.SetProgress(progress, true, false, 0);
            var stops = ((LinearGradientBrush)FirstToken(stage).Foreground).GradientStops;
            Assert.IsTrue(stops.Count > 0);
            foreach (var stop in stops)
            {
                if (progress == 0) Assert.AreEqual(field.LyricUnsung, stop.Color);
                AssertProjectedInk(stop.Color, field.FieldMid, 4.5);
            }
        }
    }

    [TestMethod]
    public void Bug1366_ProjectedLyricsStayReadableAcrossExposureAndPaletteChanges()
    {
        foreach (var theme in new[] { PlayerVisualTheme.Caustics, PlayerVisualTheme.Aurora })
        foreach (var accent in new Color?[] { null, Colors.Black, Colors.Gray, Colors.White, Colors.Blue, Colors.OrangeRed })
        {
            var material = theme == PlayerVisualTheme.Aurora ? GradFlowMaterialSettings.Aurora : GradFlowMaterialSettings.Caustics;
            var artwork = GradFlowSurface.ResolveMaterialField(theme, material, accent);
            var custom = GradFlowSurface.ResolveMaterialField(theme, material with
                { FollowArtwork = false, Color1 = "#050505", Color2 = "#FCFCFC", Color3 = "#FF8080" }, accent);
            foreach (var field in new[] { artwork, PanelColorFieldPolicy.Soften(artwork), custom, PanelColorFieldPolicy.Soften(custom) })
            {
                var limit = Color.FromRgb(118, 118, 118);
                foreach (var requested in new[] { "#000000", "#707070", "#FF8833", "#11CCDD", "#FFFFFF" })
                {
                    var chosen = CardLyricColor.Resolve(requested, field, false)!.Value;
                    AssertProjectedInk(chosen, limit, 4.5);
                    AssertProjectedInk(chosen, Colors.Black, 4.5);
                }
                foreach (var ink in new[] { field.LyricSung, field.LyricPeak, field.LyricUnsung, field.LyricContext,
                    field.DockInk, field.DockInkStrong, field.HeartActive })
                {
                    AssertProjectedInk(ink, limit, ink == field.LyricSung || ink == field.LyricPeak ? 4.5 : 3);
                    AssertProjectedInk(ink, Color.FromRgb(59, 59, 59), 4.5);
                    AssertProjectedInk(ink, Colors.Black, 4.5);
                }
                Assert.AreNotEqual(field.LyricSung, field.LyricUnsung);
            }
        }
    }

    private static void AssertProjectedInk(Color ink, Color surface, double minimum)
    {
        byte Composite(byte fg, byte bg) => (byte)Math.Round(bg + (fg - bg) * ink.A / 255d);
        var painted = Color.FromRgb(Composite(ink.R, surface.R), Composite(ink.G, surface.G), Composite(ink.B, surface.B));
        double ratio = PanelArtworkPalettePolicy.ContrastRatio(painted, surface);
        Assert.IsTrue(ratio >= minimum && PanelArtworkPalettePolicy.ContrastRatio(painted, Colors.Black) >
            PanelArtworkPalettePolicy.ContrastRatio(surface, Colors.Black), $"{ink} on {surface} gave {ratio:F2}.");
    }

    private static KineticLyricPresenter CreateStage() => new()
    {
        VerticalAlignment = VerticalAlignment.Center,
        LyricFontFamily = AppearanceSettings.CreateFontFamily(AppearanceSettings.Default.ResolvePlayerFontFamilySource("Microsoft YaHei UI"))
    };

    private static void Arrange(FrameworkElement root, double width)
    {
        var bounds = new Size(width, 48);
        root.Measure(bounds);
        root.Arrange(new Rect(bounds));
        root.UpdateLayout();
    }

    private static TextBlock FirstToken(DependencyObject parent)
    {
        while (parent is not TextBlock)
            parent = VisualTreeHelper.GetChild(parent, 0);
        return (TextBlock)parent;
    }
}
