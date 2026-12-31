using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 任务栏展开卡片自由拖拽缩放的设置归一化、XAML 命中几何与非遮挡校验、
/// 工作区防溢出、100% 磁吸刻度与 QuarticEase 复位收敛单测。
/// Unit tests for expanded taskbar panel free-drag resizing: settings normalization & legacy JSON compatibility,
/// XAML #01000000 hit-testing & zero-overlap geometry, work-area fit clamping, 100% magnetic detent, and QuarticEase spring reset convergence.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class FullPanelResizeTests
{
    private static readonly XNamespace WpfXNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

    [STATestMethod]
    public void Bug412_ExpandedPanelScaleBadgeKeepsManualGrayAndOriginalArtworkColors()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(TaskbarFullPanelWindow);
        var panel = (TaskbarFullPanelWindow)RuntimeHelpers.GetUninitializedObject(type);
        typeof(FrameworkElement).GetConstructor(Type.EmptyTypes)!.Invoke(panel, null);
        panel.PanelResizeScaleBadge = new Border();
        panel.PanelResizeScaleGaugeBg = new Border();
        panel.PanelResizeBarRight = new Border();
        var sync = type.GetMethod("SyncPanelResizeBadgeSurface", flags)!;
        foreach (var hex in new[] { "#232323", "#DDDDDD" })
        {
            foreach (var (art, contrast) in new[] { (false, false), (true, false), (false, true), (false, false) })
            {
                var field = SolidCardThemePalette.BuildColorFieldPalette(
                    SolidCardThemePalette.ParseSolidColor(hex), art, contrast);
                bool neutral = !art && !contrast;
                Assert.AreEqual(neutral, field.UsesNeutralSolidInk);
                type.GetField("_activeColorField", flags)!.SetValue(panel, field);
                sync.Invoke(panel, null);
                static bool Gray(Color c) => c.R == c.G && c.G == c.B;
                Assert.AreEqual(neutral, Gray(((SolidColorBrush)panel.PanelResizeScaleBadge.Background).Color));
                foreach (var brush in new[] { panel.PanelResizeScaleBadge.BorderBrush, panel.PanelResizeBarRight.Background })
                    Assert.AreEqual(neutral, ((GradientBrush)brush).GradientStops.All(stop => Gray(stop.Color)));
                var gauge = (SolidColorBrush)type.GetField("_panelGaugeFillBrush", flags)!.GetValue(panel)!;
                Assert.AreEqual(neutral, Gray(gauge.Color));
                sync.Invoke(panel, null);
                Assert.AreSame(gauge, type.GetField("_panelGaugeFillBrush", flags)!.GetValue(panel));
            }
        }
    }

    [TestMethod]
    public void Bug658_QuickActionsStayAvailableUntilLeaveAndNeverCoverEachOther()
    {
        Assert.AreEqual(0d, TaskbarFullPanelWindow.QuickActionOpacity(false, false, false));
        Assert.IsTrue(TaskbarFullPanelWindow.QuickActionOpacity(true, false, false) > .7);
        Assert.AreEqual(1d, TaskbarFullPanelWindow.QuickActionOpacity(false, true, false));
        Assert.AreEqual(1d, TaskbarFullPanelWindow.QuickActionOpacity(false, false, true));
        string directory = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Views", "Windows");
        var panel = XDocument.Load(Path.Combine(directory, "TaskbarFullPanelWindow.xaml"));
        var group = panel.Descendants().Single(e => (string?)e.Attribute(WpfXNamespace + "Name") == "PanelQuickActions");
        Assert.AreEqual("StackPanel", group.Name.LocalName);
        Assert.AreEqual("Horizontal", group.Attribute("Orientation")?.Value);
        Assert.AreEqual("Right", group.Attribute("HorizontalAlignment")?.Value);
        CollectionAssert.AreEqual(new[] { "MelodyHoverHintButton", "PanelTranslationButton", "PanelDragHandle", "PanelFocusButton", "PanelMoreButton" },
            group.Elements().Select(e => (string?)e.Attribute(WpfXNamespace + "Name")).ToArray());
        foreach (var button in group.Elements())
        {
            if (button.Attribute(WpfXNamespace + "Name")?.Value == "PanelDragHandle")
            {
                Assert.AreEqual("28", button.Attribute("Width")?.Value);
                Assert.AreEqual("28", button.Attribute("Height")?.Value);
                Assert.AreEqual("Collapsed", button.Attribute("Visibility")?.Value);
            }
            else Assert.AreEqual("{StaticResource HiFiPanelMoreButton}", button.Attribute("Style")?.Value);
            Assert.IsTrue(button.Attributes().Any(a => a.Name.LocalName.EndsWith("AutomationProperties.Name", StringComparison.Ordinal)));
            Assert.IsTrue(ParseThickness(button.Attribute("Margin")?.Value ?? "0").Right >= 0);
        }
        var code = File.ReadAllText(Path.Combine(directory, "TaskbarFullPanelWindow.Preferences.cs"));
        Assert.IsFalse(code.Contains("_gearIdle", StringComparison.Ordinal));
        StringAssert.Contains(code, "PanelRoot.MouseEnter");
        StringAssert.Contains(code, "PanelRoot.MouseLeave");
        StringAssert.Contains(code, "PanelQuickActions.IsHitTestVisible = opacity > 0");
    }

    [TestMethod]
    public void Bug658_CompactTitleLeavesReadableArtistSpaceIncludingDuringResize()
    {
        foreach (double width in new double[] { 192, 212, 244, 302, 368 })
        {
            double cap = TaskbarFullPanelWindow.CompactTitleLimit(width, artist: true);
            Assert.IsTrue(cap >= width * .60 && width - cap >= 64);
            Assert.AreEqual(width, TaskbarFullPanelWindow.CompactTitleLimit(width, artist: false));
        }
    }

    [TestMethod]
    public void Bug457_GearUsesOnlyTheGlyphForPressedAndOpenFeedback()
    {
        string project = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar");
        var panel = XDocument.Load(Path.Combine(project, "Views", "Windows", "TaskbarFullPanelWindow.xaml"));
        var styles = XDocument.Load(Path.Combine(project, "Resources", "HiFiPanelResources.xaml"));
        var button = panel.Descendants().Single(e => (string?)e.Attribute(WpfXNamespace + "Name") == "PanelMoreButton");
        var template = styles.Descendants().Single(e => (string?)e.Attribute(WpfXNamespace + "Key") == "HiFiPanelMoreButton");
        Assert.IsFalse(template.Descendants().Any(e => e.Attribute("CornerRadius") != null ||
            (string?)e.Attribute("Property") == "BorderThickness"));
        Assert.IsFalse(button.Descendants().Any(e => e.Name.LocalName == "Border"));
        StringAssert.Contains(button.ToString(), "Binding IsPressed");
        StringAssert.Contains(button.ToString(), "PreferencesOpen");
        StringAssert.Contains(button.ToString(), "UpdateBadgeDot");

        // BUG-463: pressing or pinning the sheet may change Filled, never paint
        // a second silhouette or replace the surface-aware foreground with white.
        var glyph = button.Descendants().Single(e => e.Name.LocalName == "SymbolIcon");
        var foreground = glyph.Descendants().Single(e => (string?)e.Attribute("Property") == "Foreground");
        Assert.AreEqual("{Binding Foreground, ElementName=PanelMoreButton}", (string?)foreground.Attribute("Value"));
        Assert.IsNull(glyph.Attribute("Foreground"));
        StringAssert.Contains(template.ToString(), "{DynamicResource HiFiDockInkStrongBrush}");
    }

    [STATestMethod]
    public void Bug463_SettingsGearReadsTheVisibleCropAndReleasesInkOnLayoutChange()
    {
        const int n = 108;
        var pixels = new byte[n * n * 4];
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            int i = (y * n + x) * 4;
            byte light = x >= n * .75 && y < n * .2 ? (byte)248 : (byte)16;
            pixels[i] = pixels[i + 1] = pixels[i + 2] = light;
            pixels[i + 3] = 255;
        }
        var bitmap = BitmapSource.Create(n, n, 96, 96, PixelFormats.Bgra32, null, pixels, n * 4);
        bitmap.Freeze();
        Assert.IsTrue(ArtworkColorSampler.TrySample(bitmap, out var sample));
        Assert.IsFalse(sample.IsChromatic);
        Assert.IsTrue(SolidCardThemePalette.IsLightSurface(sample.SquareCorner!.Value));
        Assert.IsFalse(SolidCardThemePalette.IsLightSurface(sample.PanoramaCorner!.Value));

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(TaskbarFullPanelWindow);
        var panel = (TaskbarFullPanelWindow)RuntimeHelpers.GetUninitializedObject(type);
        typeof(FrameworkElement).GetConstructor(Type.EmptyTypes)!.Invoke(panel, null);
        panel.PanelMoreButton = new Button();
        panel.ArtworkImage = new Image { Source = bitmap };
        panel.PanoramicPortrait = new ContentPresenter { Visibility = Visibility.Collapsed };
        var refresh = type.GetMethod("RefreshGearInk", flags)!;
        var square = type.GetField("_showSquareSleeve", flags)!;
        square.SetValue(panel, true);
        refresh.Invoke(panel, null);
        if (!SystemParameters.HighContrast)
            Assert.AreEqual(SolidCardThemePalette.ResolvePrimaryInk(Colors.White),
                ((SolidColorBrush)panel.PanelMoreButton.Foreground).Color);

        square.SetValue(panel, false);
        panel.PanoramicPortrait.Visibility = Visibility.Visible;
        refresh.Invoke(panel, null);
        if (!SystemParameters.HighContrast)
            Assert.AreEqual(Colors.White, ((SolidColorBrush)panel.PanelMoreButton.Foreground).Color);

        panel.PanoramicPortrait.Visibility = Visibility.Collapsed;
        refresh.Invoke(panel, null);
        Assert.AreSame(DependencyProperty.UnsetValue, panel.PanelMoreButton.ReadLocalValue(Control.ForegroundProperty));
    }

    [TestMethod]
    public void PanelScale_Normalize_HandlesDefaultLegacyZeroNonFiniteClampingAndRounding()
    {
        Assert.AreEqual(1.0, FullPanelPresentationSettings.Default.PanelScale);
        Assert.AreEqual(0.80, FullPanelPresentationSettings.MinimumPanelScale);
        Assert.AreEqual(1.35, FullPanelPresentationSettings.MaximumPanelScale);
        Assert.AreEqual(1.0, FullPanelPresentationSettings.DefaultPanelScale);

        // Legacy zero / default struct / negative -> clean fallback to 1.0
        Assert.AreEqual(1.0, default(FullPanelPresentationSettings).Normalize().PanelScale);
        Assert.AreEqual(1.0, (new FullPanelPresentationSettings { PanelScale = 0 }).Normalize().PanelScale);
        Assert.AreEqual(1.0, (new FullPanelPresentationSettings { PanelScale = -0.5 }).Normalize().PanelScale);

        // Non-finite -> clean fallback to 1.0
        Assert.AreEqual(1.0, (new FullPanelPresentationSettings { PanelScale = double.NaN }).Normalize().PanelScale);
        Assert.AreEqual(1.0, (new FullPanelPresentationSettings { PanelScale = double.PositiveInfinity }).Normalize().PanelScale);
        Assert.AreEqual(1.0, (new FullPanelPresentationSettings { PanelScale = double.NegativeInfinity }).Normalize().PanelScale);

        // Clamped to [0.80, 1.35]
        Assert.AreEqual(0.80, (new FullPanelPresentationSettings { PanelScale = 0.42 }).Normalize().PanelScale);
        Assert.AreEqual(0.80, (new FullPanelPresentationSettings { PanelScale = 0.799 }).Normalize().PanelScale);
        Assert.AreEqual(1.35, (new FullPanelPresentationSettings { PanelScale = 1.351 }).Normalize().PanelScale);
        Assert.AreEqual(1.35, (new FullPanelPresentationSettings { PanelScale = 2.40 }).Normalize().PanelScale);

        // Valid scales preserved and rounded to 3 decimal places
        Assert.AreEqual(0.80, (new FullPanelPresentationSettings { PanelScale = 0.80 }).Normalize().PanelScale);
        Assert.AreEqual(1.0, (new FullPanelPresentationSettings { PanelScale = 1.0 }).Normalize().PanelScale);
        Assert.AreEqual(1.126, (new FullPanelPresentationSettings { PanelScale = 1.1256 }).Normalize().PanelScale);
        Assert.AreEqual(1.35, (new FullPanelPresentationSettings { PanelScale = 1.35 }).Normalize().PanelScale);
    }

    [TestMethod]
    public void LegacyJson_WithoutPanelScaleOrWithZero_DeserializesCleanlyToDefault()
    {
        var camelOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        var missingField = JsonSerializer.Deserialize<FullPanelPresentationSettings>(
            """{"compact":true,"lyricsVisible":false}""", camelOptions).Normalize();
        Assert.AreEqual(1.0, missingField.PanelScale);
        Assert.IsTrue(missingField.Compact);
        Assert.IsFalse(missingField.LyricsVisible);

        var zeroField = JsonSerializer.Deserialize<FullPanelPresentationSettings>(
            """{"panelScale":0}""", camelOptions).Normalize();
        Assert.AreEqual(1.0, zeroField.PanelScale);

        var validField = JsonSerializer.Deserialize<FullPanelPresentationSettings>(
            """{"panelScale":1.225}""", camelOptions).Normalize();
        Assert.AreEqual(1.225, validField.PanelScale);

        var legacyApp = JsonSerializer.Deserialize<AppSettings>("{}", camelOptions);
        Assert.IsNotNull(legacyApp);
        Assert.AreEqual(1.0, legacyApp.Normalize().FullPanelPresentation.PanelScale);
    }

    [TestMethod]
    public void PanelScale_PersistsAcrossSettingsSaveAndReload()
    {
        string directory = Path.Combine(Path.GetTempPath(), "AFMediaBarTests", Guid.NewGuid().ToString("N"));
        var original = SettingsManager.Current.Clone();
        var updated = FullPanelPresentationSettings.Default with { PanelScale = 1.245 };
        try
        {
            using (var writer = new SettingsPersistenceService(directory))
            {
                writer.Initialize();
                SettingsManager.SetFullPanelPresentationSettings(updated);
                writer.Flush();
            }

            SettingsManager.Replace(new AppSettings());
            using (var reader = new SettingsPersistenceService(directory))
            {
                reader.Initialize();
                Assert.AreEqual(1.245, SettingsManager.Current.FullPanelPresentation.PanelScale);
            }
        }
        finally
        {
            SettingsManager.Replace(original);
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [TestMethod]
    public void TaskbarFullPanelWindow_Xaml_ResizeGripsUseLayeredHitTestBrushAndAvoidControls()
    {
        string xamlPath = Path.Combine(
            ResolveRepoRoot(), "src", "AFMediaBar", "Views", "Windows", "TaskbarFullPanelWindow.xaml");
        var doc = XDocument.Load(xamlPath);
        var root = doc.Root;
        Assert.IsNotNull(root);

        // Win10 borderless safety on the layered window root
        Assert.AreEqual("Transparent", (string?)root.Attribute("BorderBrush"));
        Assert.AreEqual("0", (string?)root.Attribute("BorderThickness"));

        XElement FindByName(string name)
        {
            var found = doc.Descendants().FirstOrDefault(e => (string?)e.Attribute(WpfXNamespace + "Name") == name);
            Assert.IsNotNull(found, $"Expected XAML element x:Name='{name}' in TaskbarFullPanelWindow.xaml.");
            return found;
        }

        // Overlay wrapper configuration
        var overlay = FindByName("PanelResizeHandlesOverlay");
        Assert.AreEqual("10", (string?)overlay.Attribute("Panel.ZIndex"));
        Assert.AreEqual("-6", (string?)overlay.Attribute("Margin"));

        // Verify all 8 grips use #01000000 (never Transparent) and exact expected Tag & Cursor
        var expectedGrips = new (string Name, string Tag, string Cursor)[]
        {
            ("PanelResizeGripTop", "Top", "SizeNS"),
            ("PanelResizeGripBottom", "Bottom", "SizeNS"),
            ("PanelResizeGripLeft", "Left", "SizeWE"),
            ("PanelResizeGripRight", "Right", "SizeWE"),
            ("PanelResizeGripTopLeft", "TopLeft", "SizeNWSE"),
            ("PanelResizeGripTopRight", "TopRight", "SizeNESW"),
            ("PanelResizeGripBottomLeft", "BottomLeft", "SizeNESW"),
            ("PanelResizeGripBottomRight", "BottomRight", "SizeNWSE")
        };

        var gripElements = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var (name, tag, cursor) in expectedGrips)
        {
            var el = FindByName(name);
            gripElements[name] = el;
            Assert.AreEqual("#01000000", (string?)el.Attribute("Background"),
                $"{name} must use #01000000 for 100% reliable DWM layered-window hit-testing.");
            Assert.AreEqual(tag, (string?)el.Attribute("Tag"));
            Assert.AreEqual(cursor, (string?)el.Attribute("Cursor"));
            Assert.IsFalse(string.IsNullOrWhiteSpace((string?)el.Attribute("MouseLeftButtonDown")));
            Assert.IsFalse(string.IsNullOrWhiteSpace((string?)el.Attribute("MouseEnter")));
            Assert.IsFalse(string.IsNullOrWhiteSpace((string?)el.Attribute("MouseLeave")));
        }

        // Verify whisper cues, optical rim spotlight layers, detent flash rim, and scale telemetry pill exist, are non-hit-testable, rest at Opacity 0, and use zero DropShadowEffect
        var nonHitCues = new[]
        {
            "PanelResizeActiveRimGlow",
            "PanelResizeOpticalOuterHalo",
            "PanelResizeOpticalInnerEdge",
            "PanelResizeDetentFlashRim",
            "PanelResizeArcTopLeft", "PanelResizeArcTopRight", "PanelResizeArcBottomLeft", "PanelResizeArcBottomRight",
            "PanelResizeBarTop", "PanelResizeBarBottom", "PanelResizeBarLeft", "PanelResizeBarRight",
            "PanelResizeScaleBadge"
        };
        foreach (var cueName in nonHitCues)
        {
            var cue = FindByName(cueName);
            Assert.AreEqual("False", (string?)cue.Attribute("IsHitTestVisible"), $"{cueName} must never intercept clicks.");
            Assert.AreEqual("0", (string?)cue.Attribute("Opacity"), $"{cueName} must rest invisible at Opacity=0.");
            Assert.IsFalse(cue.Descendants().Any(d => d.Name.LocalName == "DropShadowEffect"),
                $"{cueName} must not use GPU DropShadowEffect.");
        }

        // Outer halo must sit strictly inside CardClipGrid with Margin=0 (never negative Margin outside SleeveSurface, which WPF layout-clips to a 90° square)
        var cardClipGrid = FindByName("CardClipGrid");
        var outerHaloInClip = cardClipGrid.Descendants().FirstOrDefault(e => (string?)e.Attribute(WpfXNamespace + "Name") == "PanelResizeOpticalOuterHalo");
        Assert.IsNotNull(outerHaloInClip, "PanelResizeOpticalOuterHalo must live inside CardClipGrid so rounded clipping stays 100% conformal with CornerRadius=20.");
        Assert.AreEqual("0", (string?)outerHaloInClip.Attribute("Margin"), "PanelResizeOpticalOuterHalo must use Margin=0 (zero negative-margin square clipping).");
        Assert.AreEqual("20", (string?)outerHaloInClip.Attribute("CornerRadius"), "PanelResizeOpticalOuterHalo must match the card's CornerRadius=20.");

        // Default feedback belongs on the artwork, away from the top lyric and the actions.
        var badge = FindByName("PanelResizeScaleBadge");
        Assert.AreEqual("Left", (string?)badge.Attribute("HorizontalAlignment"));
        Assert.AreEqual("Top", (string?)badge.Attribute("VerticalAlignment"));
        Assert.AreEqual("16,14,0,0", (string?)badge.Attribute("Margin"));

        // Verify micro-gauge & home tick inside scale telemetry pill
        Assert.IsNotNull(FindByName("PanelResizeScaleBadgeText"));
        var gaugeTrack = FindByName("PanelResizeScaleGaugeTrack");
        Assert.AreEqual("38", (string?)gaugeTrack.Attribute("Width"));
        Assert.IsNotNull(FindByName("PanelResizeScaleGaugeFill"));
        Assert.IsNotNull(FindByName("PanelResizeScaleGaugeHomeTick"));

        // Check the entire expanded action group, including the two optional buttons.
        var actions = FindByName("PanelQuickActions");
        var margin = ParseThickness((string?)actions.Attribute("Margin"));
        var styles = XDocument.Load(Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Resources", "HiFiPanelResources.xaml"));
        var style = styles.Descendants().Single(e => (string?)e.Attribute(WpfXNamespace + "Key") == "HiFiPanelMoreButton");
        double SizeOf(string key) => ParseDouble((string?)style.Elements().Single(e => (string?)e.Attribute("Property") == key).Attribute("Value"));
        var buttons = actions.Elements().ToArray();
        double groupW = buttons.Sum(b => SizeOf("Width") + ParseThickness((string?)b.Attribute("Margin") ?? "0").Right);
        double groupH = SizeOf("Height");

        var progressSlider = FindByName("ProgressSlider");
        double progressH = ParseDouble((string?)progressSlider.Attribute("Height"));

        var testCardSizes = new (double Width, double Height)[]
        {
            (636, 224), // Normal widescreen
            (592, 214), // Compact widescreen
            (292, 374), // Square sleeve
            (636, 86)   // Compact strip
        };

        const double overlayMargin = -6.0;
        foreach (var (cardW, cardH) in testCardSizes)
        {
            var actionRect = new Rect(cardW - margin.Right - groupW, margin.Top, groupW, groupH);
            var progressInteractiveRect = new Rect(16, cardH - progressH, cardW - 32, progressH); // full unobstructed progress slider height

            var gripRects = new List<(string Name, Rect Bounds)>();
            foreach (var (name, el) in gripElements)
            {
                var bounds = ResolveGripBounds(el, cardW, cardH, overlayMargin);
                gripRects.Add((name, bounds));

                Assert.IsFalse(bounds.IntersectsWith(actionRect),
                    $"Resize grip {name} ({bounds}) overlaps top actions ({actionRect}) at card size {cardW}x{cardH}.");
            }

            // Bottom grip sits strictly outside the bottom rim (6px outside card, 0px inside) -> full 14px ProgressSlider stays 100% unobstructed
            var bottomGripBounds = gripRects.Single(g => g.Name == "PanelResizeGripBottom").Bounds;
            Assert.AreEqual(cardH, bottomGripBounds.Top, 1e-6,
                $"PanelResizeGripBottom top ({bottomGripBounds.Top}) must sit flush outside the bottom rim at height {cardH} so ProgressSlider is 100% unobstructed.");
            Assert.AreEqual(cardH + 6.0, bottomGripBounds.Bottom, 1e-6,
                $"PanelResizeGripBottom bottom ({bottomGripBounds.Bottom}) must extend 6px outside the card at height {cardH}.");
            var sliderIntersection = Rect.Intersect(bottomGripBounds, progressInteractiveRect);
            bool obstructsSlider = !sliderIntersection.IsEmpty && sliderIntersection.Width > 1e-6 && sliderIntersection.Height > 1e-6;
            Assert.IsFalse(obstructsSlider,
                $"PanelResizeGripBottom ({bottomGripBounds}) must not obstruct ProgressSlider interactive zone ({progressInteractiveRect}).");

            // All 8 grips must be pairwise non-overlapping (strict interior disjointness)
            for (int i = 0; i < gripRects.Count; i++)
            {
                for (int j = i + 1; j < gripRects.Count; j++)
                {
                    var intersection = Rect.Intersect(gripRects[i].Bounds, gripRects[j].Bounds);
                    bool hasAreaOverlap = !intersection.IsEmpty && intersection.Width > 1e-6 && intersection.Height > 1e-6;
                    Assert.IsFalse(hasAreaOverlap,
                        $"Grips {gripRects[i].Name} and {gripRects[j].Name} overlap ({intersection}) at {cardW}x{cardH}.");
                }
            }
        }
    }

    [TestMethod]
    public void FullPanelResizePolicy_ComputeDraggedScale_CoversAllEdgesDetentAndWorkAreaCap()
    {
        const double baseW = 636.0;
        const double baseH = 224.0;
        const double fullCap = FullPanelPresentationSettings.MaximumPanelScale;

        // Pure edges: outward grows, inward shrinks
        Assert.AreEqual(1.10, FullPanelResizePolicy.ComputeDraggedScale(1.0, "Right", 63.6, 0, baseW, baseH, fullCap).Scale, 1e-6);
        Assert.AreEqual(0.90, FullPanelResizePolicy.ComputeDraggedScale(1.0, "Right", -63.6, 0, baseW, baseH, fullCap).Scale, 1e-6);
        Assert.AreEqual(1.10, FullPanelResizePolicy.ComputeDraggedScale(1.0, "Left", -63.6, 0, baseW, baseH, fullCap).Scale, 1e-6);
        Assert.AreEqual(1.10, FullPanelResizePolicy.ComputeDraggedScale(1.0, "Top", 0, -22.4, baseW, baseH, fullCap).Scale, 1e-6);
        Assert.AreEqual(1.10, FullPanelResizePolicy.ComputeDraggedScale(1.0, "Bottom", 0, 22.4, baseW, baseH, fullCap).Scale, 1e-6);

        // All 4 corners: exact 1:1 on aspect-matched outward diagonal
        Assert.AreEqual(1.20, FullPanelResizePolicy.ComputeDraggedScale(1.0, "TopRight", 127.2, -44.8, baseW, baseH, fullCap).Scale, 1e-6);
        Assert.AreEqual(1.20, FullPanelResizePolicy.ComputeDraggedScale(1.0, "TopLeft", -127.2, -44.8, baseW, baseH, fullCap).Scale, 1e-6);
        Assert.AreEqual(1.20, FullPanelResizePolicy.ComputeDraggedScale(1.0, "BottomRight", 127.2, 44.8, baseW, baseH, fullCap).Scale, 1e-6);
        Assert.AreEqual(1.20, FullPanelResizePolicy.ComputeDraggedScale(1.0, "BottomLeft", -127.2, 44.8, baseW, baseH, fullCap).Scale, 1e-6);

        // Magnetic 100% detent [0.985, 1.015]
        var snapLow = FullPanelResizePolicy.ComputeDraggedScale(1.0, "Right", -636 * 0.014, 0, baseW, baseH, fullCap);
        Assert.IsTrue(snapLow.SnappedToDefault);
        Assert.AreEqual(1.0, snapLow.Scale, 1e-9);

        var snapHigh = FullPanelResizePolicy.ComputeDraggedScale(1.0, "Right", 636 * 0.015, 0, baseW, baseH, fullCap);
        Assert.IsTrue(snapHigh.SnappedToDefault);
        Assert.AreEqual(1.0, snapHigh.Scale, 1e-9);

        var outsideLow = FullPanelResizePolicy.ComputeDraggedScale(1.0, "Right", -636 * 0.02, 0, baseW, baseH, fullCap);
        Assert.IsFalse(outsideLow.SnappedToDefault);
        Assert.AreEqual(0.98, outsideLow.Scale, 1e-6);

        var outsideHigh = FullPanelResizePolicy.ComputeDraggedScale(1.0, "Right", 636 * 0.02, 0, baseW, baseH, fullCap);
        Assert.IsFalse(outsideHigh.SnappedToDefault);
        Assert.AreEqual(1.02, outsideHigh.Scale, 1e-6);

        // Clamping to [0.80, 1.35] and monitor work-area cap
        Assert.AreEqual(0.80, FullPanelResizePolicy.ComputeDraggedScale(1.0, "Right", -500, 0, baseW, baseH, fullCap).Scale, 1e-6);
        Assert.AreEqual(1.35, FullPanelResizePolicy.ComputeDraggedScale(1.0, "Right", 500, 0, baseW, baseH, fullCap).Scale, 1e-6);
        Assert.AreEqual(1.18, FullPanelResizePolicy.ComputeDraggedScale(1.0, "Right", 500, 0, baseW, baseH, 1.18).Scale, 1e-6);

        // Tight display where maxFitScale < 1.0 must never snap upward to 1.0
        var tightCap = FullPanelResizePolicy.ComputeDraggedScale(0.92, "Right", 200, 0, baseW, baseH, 0.99);
        Assert.IsFalse(tightCap.SnappedToDefault);
        Assert.AreEqual(0.99, tightCap.Scale, 1e-6);
    }

    [TestMethod]
    public void FullPanelResizePolicy_ResolveLayout_PreventsShadowClippingAndWorkAreaOverflow()
    {
        // Spacious 1080p work area: full 1.35x scale allowed and shadows grow proportionally (bottom shadow -19 * 1.35 = 25.65 < 30 margin)
        var spacious = FullPanelResizePolicy.ResolveLayout(636, 224, 0, 1.35, new Size(1920, 1040));
        Assert.AreEqual(1.35, spacious.EffectiveScale, 1e-6);
        Assert.IsTrue(spacious.MarginBottom >= 19.0 * 1.35 + 3.0, "Bottom margin must clear scaled -19 shadow halo at 1.35x.");
        Assert.IsTrue(spacious.MarginHorizontal >= 9.0 * 1.35 + 3.0, "Horizontal margin must clear scaled -9 outer contour halo at 1.35x.");
        Assert.IsTrue(spacious.WindowWidth <= 1920);
        Assert.IsTrue(spacious.WindowHeight <= 1040);

        // Compact / high-DPI work areas (e.g. 1280x720 @ 150% DPI = 853.3x448 DIP, plus narrow 600x400 DIP, plus SourceFollowStrip)
        var constrainedCases = new (double CardW, double CardH, double StripH, double Req, Size Work)[]
        {
            (636, 224, 0, 1.35, new Size(853.3, 448)),
            (636, 224, 82, 1.35, new Size(853.3, 360)),
            (636, 224, 0, 1.00, new Size(600, 400)),
            (292, 374, 0, 1.35, new Size(500, 460))
        };

        foreach (var (cardW, cardH, stripH, req, work) in constrainedCases)
        {
            var layout = FullPanelResizePolicy.ResolveLayout(cardW, cardH, stripH, req, work);
            Assert.IsTrue(layout.EffectiveScale <= layout.MaxFitScale + 1e-9);
            Assert.IsTrue(layout.WindowWidth <= work.Width + 1e-6,
                $"WindowWidth {layout.WindowWidth} exceeded work width {work.Width} at scale {layout.EffectiveScale}.");
            Assert.IsTrue(layout.WindowHeight <= work.Height + 1e-6,
                $"WindowHeight {layout.WindowHeight} exceeded work height {work.Height} at scale {layout.EffectiveScale}.");
        }
    }

    [TestMethod]
    public void FullPanelResizePolicy_OpticalSpringReset_ConvergesSmoothlyWithSubtleTactileSettleToDefault()
    {
        Assert.AreEqual(0.0, FullPanelResizePolicy.EvaluateResetSpringProgress(-0.3), 1e-9);
        Assert.AreEqual(0.0, FullPanelResizePolicy.EvaluateResetSpringProgress(0.0), 1e-9);
        double mid = FullPanelResizePolicy.EvaluateResetSpringProgress(0.5);
        Assert.IsTrue(mid is > 0.98 and < 1.04, $"Expected lightly-underdamped spring near 1.02 at t=0.5, got {mid}");
        Assert.AreEqual(1.0, FullPanelResizePolicy.EvaluateResetSpringProgress(1.0), 1e-9);
        Assert.AreEqual(1.0, FullPanelResizePolicy.EvaluateResetSpringProgress(1.4), 1e-9);
        Assert.AreEqual(1.0, FullPanelResizePolicy.EvaluateResetSpringProgress(double.NaN), 1e-9);

        double lastDown = 1.35;
        double lastUp = 0.80;
        double minDown = 1.35;
        double maxUp = 0.80;
        for (int step = 1; step <= 40; step++)
        {
            double t = step / 40.0;
            double scaleDown = FullPanelResizePolicy.EvaluateResetScale(1.35, 1.0, t);
            double scaleUp = FullPanelResizePolicy.EvaluateResetScale(0.80, 1.0, t);

            // Lightly-underdamped spring stays tightly bounded (<= 3% of total travel overshoot) and never escapes [0.80, 1.35]
            Assert.IsTrue(scaleDown >= 0.988 && scaleDown <= 1.35, $"Downward spring reset out of bounded settle envelope at t={t}: {scaleDown}");
            Assert.IsTrue(scaleUp >= 0.80 && scaleUp <= 1.008, $"Upward spring reset out of bounded settle envelope at t={t}: {scaleUp}");

            minDown = Math.Min(minDown, scaleDown);
            maxUp = Math.Max(maxUp, scaleUp);
            lastDown = scaleDown;
            lastUp = scaleUp;
        }

        Assert.IsTrue(minDown < 1.0 && minDown > 0.99, $"Expected gentle tactile settle (< 1.0) on downward reset, got {minDown}");
        Assert.IsTrue(maxUp > 1.0 && maxUp < 1.008, $"Expected gentle tactile settle (> 1.0) on upward reset, got {maxUp}");
        Assert.AreEqual(1.0, lastDown, 1e-9);
        Assert.AreEqual(1.0, lastUp, 1e-9);

        // Telemetry micro-gauge monotonically tracks [0.80..1.35] and lands on the 100% home tick (~13.8px)
        double gMin = FullPanelResizePolicy.ComputeGaugeFillWidth(0.80);
        double gHome = FullPanelResizePolicy.ComputeGaugeFillWidth(1.00);
        double gMax = FullPanelResizePolicy.ComputeGaugeFillWidth(1.35);
        Assert.AreEqual(3.0, gMin, 1e-6);
        Assert.AreEqual(13.8, gHome, 0.1);
        Assert.AreEqual(38.0, gMax, 1e-6);
    }

    [TestMethod]
    public void TaskbarFullPanelWindow_ResizeLifecycleGuards_ProtectDeactivationAnchorAndClose()
    {
        string windowsDir = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Views", "Windows");
        string mainSource = File.ReadAllText(Path.Combine(windowsDir, "TaskbarFullPanelWindow.xaml.cs"));
        string anchorSource = File.ReadAllText(Path.Combine(windowsDir, "TaskbarFullPanelWindow.Anchor.cs"));
        string visualsSource = File.ReadAllText(Path.Combine(windowsDir, "TaskbarFullPanelWindow.Visuals.cs"));
        string resizeSource = File.ReadAllText(Path.Combine(windowsDir, "TaskbarFullPanelWindow.Resize.cs"));
        string interactionsSource = File.ReadAllText(Path.Combine(windowsDir, "TaskbarFullPanelWindow.Interactions.cs"));
        string desktopMainSource = File.ReadAllText(Path.Combine(windowsDir, "DesktopMusicCardWindow.xaml.cs"));
        string desktopStylesSource = File.ReadAllText(Path.Combine(windowsDir, "DesktopMusicCardWindow.Styles.cs"));
        string focusSource = File.ReadAllText(Path.Combine(windowsDir, "FocusLyricsWindow.cs"));
        string qqProgressSource = File.ReadAllText(Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Classes", "Services", "Media", "QQMusicProgress.cs"));

        StringAssert.Contains(mainSource, "_isClosing || _isResizing",
            "Window_Deactivated must not dismiss the panel while dragging a resize grip.");
        StringAssert.Contains(mainSource, "CleanupPanelResizeForClose();",
            "RequestClose must clean up active resize state, animations, and timers.");
        StringAssert.Contains(mainSource, "DisposePanelResize();",
            "OnClosed must dispose resize timers and unsubscribe CompositionTarget.Rendering.");
        StringAssert.Contains(anchorSource, "_isResizing",
            "RefreshTaskbarAnchor must skip anchor polling while resizing.");

        // Anti-drop-onto-taskbar positioning guards during GPU resize envelope
        StringAssert.Contains(visualsSource, "!_gpuResizeActive && !_isResizing && !_isSpringResetting",
            "Panel_SurfaceSizeChanged must never queue PositionNear while GPU resize envelope owns PanelRoot.Margin=0.");
        StringAssert.Contains(mainSource.Replace("\r\n", "\n"), "private void PositionNear(Rect anchor, string targetMonitorDeviceId)\n    {\n        if (_gpuResizeActive)\n            return;",
            "PositionNear must short-circuit while _gpuResizeActive is true so the envelope HWND never shifts onto the taskbar.");
        int firstSetPos = resizeSource.IndexOf("NativeMethods.SetWindowPos(hwnd, 0, physX, physY, physW, physH,", StringComparison.Ordinal);
        int widthAssign = resizeSource.IndexOf("Width = physW / sx;", StringComparison.Ordinal);
        Assert.IsTrue(firstSetPos > 0 && widthAssign > firstSetPos,
            "TryBeginGpuPanelResizeEnvelope must call SetWindowPos atomically BEFORE assigning Width/Height so the HWND never expands downward into the taskbar.");

        // Zero per-frame brush allocation in telemetry badge hot paths
        int showBadgeStart = resizeSource.IndexOf("private void ShowPanelResizeScaleBadge(", StringComparison.Ordinal);
        int showBadgeEnd = resizeSource.IndexOf("private void PulsePanelResizeScaleBadgeDetent(", StringComparison.Ordinal);
        Assert.IsTrue(showBadgeStart > 0 && showBadgeEnd > showBadgeStart);
        string showBadgeBody = resizeSource[showBadgeStart..showBadgeEnd];
        Assert.IsFalse(showBadgeBody.Contains("CreateFrozenBrush(", StringComparison.Ordinal),
            "ShowPanelResizeScaleBadge must reuse cached brushes instead of allocating new brushes per frame.");
        Assert.IsFalse(showBadgeBody.Contains("CreatePillSpecularBorderBrush(", StringComparison.Ordinal),
            "ShowPanelResizeScaleBadge must reuse cached border brush instead of allocating a gradient brush per frame.");

        int updateDesktopBadgeStart = desktopStylesSource.IndexOf("private void UpdateResizeScaleBadgeVisual(", StringComparison.Ordinal);
        int updateDesktopBadgeEnd = desktopStylesSource.IndexOf("private void DisposeDesktopResizeResources(", StringComparison.Ordinal);
        Assert.IsTrue(updateDesktopBadgeStart > 0 && updateDesktopBadgeEnd > updateDesktopBadgeStart);
        string updateDesktopBadgeBody = desktopStylesSource[updateDesktopBadgeStart..updateDesktopBadgeEnd];
        Assert.IsFalse(updateDesktopBadgeBody.Contains("CreateFrozenBrush(", StringComparison.Ordinal),
            "Desktop UpdateResizeScaleBadgeVisual must reuse cached brushes instead of allocating new brushes per frame.");
        Assert.IsFalse(updateDesktopBadgeBody.Contains("CreatePillSpecularBorderBrush(", StringComparison.Ordinal),
            "Desktop UpdateResizeScaleBadgeVisual must reuse cached border brush instead of allocating a gradient brush per frame.");

        // Resource, timer, and event-handler leak cleanup checks across windows
        StringAssert.Contains(resizeSource, "UnsubscribeGpuPanelDragRendering();",
            "DisposePanelResize must unsubscribe GPU drag rendering.");
        StringAssert.Contains(desktopMainSource, "DisposeDesktopResizeResources();",
            "DesktopMusicCardWindow.OnClosed must dispose GPU resize resources and cached optical brushes.");
        StringAssert.Contains(interactionsSource, "ProgressSlider.RemoveHandler(UIElement.PreviewMouseLeftButtonDownEvent,",
            "DisposePanelInteractions must detach ProgressSlider PreviewMouseLeftButtonDownEvent.");
        StringAssert.Contains(desktopMainSource, "ProgressSlider.RemoveHandler(UIElement.PreviewMouseLeftButtonDownEvent,",
            "DesktopMusicCardWindow.OnClosed must detach ProgressSlider PreviewMouseLeftButtonDownEvent.");
        StringAssert.Contains(focusSource, "_occlusionTimer.Stop();",
            "FocusLyricsWindow.OnClosed must stop _occlusionTimer before detaching.");
        StringAssert.Contains(focusSource, "_stateAckRetryTimer.Stop();",
            "FocusLyricsWindow.OnClosed must stop _stateAckRetryTimer before detaching.");
        Assert.IsTrue(mainSource.Contains("_closeFallbackTimer", StringComparison.Ordinal),
            "TaskbarFullPanelWindow must track and stop its close fallback timer.");
        Assert.IsTrue(qqProgressSource.Contains("_lastPrewarmAttemptTicks", StringComparison.Ordinal),
            "QQMusicProgress.PrewarmBarCache must throttle repeated hover prewarm attempts.");

        // 240 Hz blink-free GlassControlMotion + Settings tab-switch zero-blur/zero-drift contracts
        string glassMotionSource = File.ReadAllText(Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Components", "GlassControlMotion.cs"));
        Assert.IsFalse(glassMotionSource.Contains("FillBehavior.Stop", StringComparison.Ordinal),
            "GlassControlMotion must use FillBehavior.HoldEnd so 240 Hz MIL animations never blink back to base value at completion.");
        StringAssert.Contains(glassMotionSource, "FillBehavior.HoldEnd",
            "GlassControlMotion must use FillBehavior.HoldEnd with atomic SetValue-before-ClearAnimation handoff.");

        string settingsWindowXaml = File.ReadAllText(Path.Combine(windowsDir, "SettingsWindow.xaml"));
        StringAssert.Contains(settingsWindowXaml, "TextOptions.TextRenderingMode=\"Grayscale\"",
            "SettingsWindow must render consistent Grayscale text so switching tabs never pops from soft grayscale to ClearType.");
        StringAssert.Contains(settingsWindowXaml, "Transition=\"None\"",
            "SettingsWindow RootNavigation must disable WPF-UI FadeInWithSlide so tab switches have zero sub-pixel text drift.");
        Assert.AreEqual(0d, SettingsRevealPolicy.EntranceOffsetDip,
            "SettingsRevealPolicy must keep zero vertical offset so settings text never nudges on load.");
        Assert.IsFalse(SettingsRevealPolicy.Resolve(0, MotionPolicy.Resolve(true, false, false)).ShouldAnimate,
            "SettingsRevealPolicy must keep tab switches immediately crisp without blurry fade-in.");

        // 1:1 cursor-locked symmetric drag & escape-first hysteresis detent on TaskbarFullPanelWindow
        double symDelta = FullPanelResizePolicy.ComputeInteractiveScaleDelta("Right", +63.6, 0, 636, 224, horizontalSymmetryFactor: 2.0);
        Assert.AreEqual(0.20, symDelta, 1e-6, "Centered panel Right drag must grow total width 2x so the grabbed right edge stays 1:1 locked to the cursor.");
        var escape100 = FullPanelResizePolicy.ComputeInteractiveDraggedScale(1.0, "Right", +3.18, 0, 636, 224, 1.35, 2.0, detentArmed: false, wasAtDetent: true);
        Assert.IsFalse(escape100.SnappedToDefault, "Starting drag from 100% must move immediately with zero deadzone.");
        Assert.AreEqual(1.01, escape100.Scale, 0.001);
    }

    [TestMethod]
    public void Bug034_AutoHideWorkAreaStopsAboveTheRevealedCapsule()
    {
        var work = new Rect(-1920, -120, 1920, 1080);
        var capsule = new Rect(-500, 912, 260, 48);
        var available = FullPanelResizePolicy.ResolveEffectiveWorkArea(work, capsule, TaskbarEdge.Bottom);
        Assert.AreEqual(new Size(1920, 1024), available);
        var reserved = new Rect(-1920, -120, 1920, 1000);
        Assert.AreEqual(reserved.Size, FullPanelResizePolicy.ResolveEffectiveWorkArea(reserved, capsule, TaskbarEdge.Bottom));
        Assert.AreEqual(new Size(1864, 1080), FullPanelResizePolicy.ResolveEffectiveWorkArea(work, new Rect(-1920, 30, 48, 260), TaskbarEdge.Left));
        Assert.AreEqual(new Size(1864, 1080), FullPanelResizePolicy.ResolveEffectiveWorkArea(work, new Rect(-48, 30, 48, 260), TaskbarEdge.Right));
        Assert.AreEqual(new Size(1920, 1024), FullPanelResizePolicy.ResolveEffectiveWorkArea(work, new Rect(-500, -120, 260, 48), TaskbarEdge.Top));
    }

    [TestMethod]
    public void GpuResizeEnvelope_BottomTaskbarAllDpis_CardNeverCrossesBelowWorkAreaIntoCapsule()
    {
        var displays = new (string Name, double WorkW, double WorkH, double TaskbarH, double DpiScale)[]
        {
            ("1080p@100%", 1920, 1032, 48, 1.0),
            ("1440p@125%", 2560, 1380, 60, 1.25),
            ("1440p@150%", 2560, 1368, 72, 1.5),
            ("4K@200%", 3840, 2064, 96, 2.0)
        };

        const double cardW = 636.0;
        const double cardH = 224.0;
        foreach (var (name, workW, workH, taskbarH, dpi) in displays)
        {
            var workPhys = new Rect(0, 0, workW, workH);
            var workDip = new Size(workW / dpi, workH / dpi);
            // Capsule sits inside bottom taskbar just below work area
            var capsuleAnchorPhys = new Rect(workW * 0.5 - 180 * dpi, workH + 4 * dpi, 360 * dpi, taskbarH - 8 * dpi);
            double gapPhys = 8.0 * dpi;

            Rect ComputeWinDip(double s)
            {
                var layout = FullPanelResizePolicy.ResolveLayout(cardW, cardH, 0, s, workDip);
                var origin = TaskbarPopupPlacement.CalculateOrigin(
                    workPhys,
                    capsuleAnchorPhys,
                    new Size(Math.Ceiling(layout.WindowWidth * dpi), Math.Ceiling(layout.WindowHeight * dpi)),
                    gapPhys,
                    alignRight: false,
                    TaskbarEdge.Bottom);
                return new Rect(origin.X / dpi, origin.Y / dpi, layout.WindowWidth, layout.WindowHeight);
            }

            double maxFit = FullPanelResizePolicy.ComputeMaxFitScale(cardW, cardH, 0, workDip);
            Rect unionDip = Rect.Union(
                Rect.Union(ComputeWinDip(FullPanelPresentationSettings.MinimumPanelScale), ComputeWinDip(maxFit)),
                ComputeWinDip(1.0));
            unionDip.Inflate(2.0, 2.0);
            double envOriginY = Math.Floor(unionDip.Top * dpi) / dpi;
            double envBottomY = Math.Ceiling(unionDip.Bottom * dpi) / dpi;

            // Envelope bottom must never intrude into the taskbar capsule
            Assert.IsTrue(envBottomY <= workDip.Height + 3.0,
                $"{name}: GPU envelope bottom ({envBottomY:F1}) intruded past work area bottom ({workDip.Height:F1}).");

            for (int pct = 80; pct <= 135; pct++)
            {
                double s = Math.Min(pct / 100.0, maxFit);
                var layout = FullPanelResizePolicy.ResolveLayout(cardW, cardH, 0, s, workDip);
                Rect winDip = ComputeWinDip(layout.EffectiveScale);
                double cardTopDip = winDip.Top + layout.MarginTop;
                double cardBottomDip = cardTopDip + cardH * layout.EffectiveScale;
                double translateY = cardTopDip - envOriginY;

                Assert.IsTrue(translateY >= 0,
                    $"{name} @ {pct}%: card top ({cardTopDip:F1}) escaped above envelope origin ({envOriginY:F1}).");
                Assert.IsTrue(cardBottomDip <= envBottomY + 0.5,
                    $"{name} @ {pct}%: card bottom ({cardBottomDip:F1}) clipped outside envelope bottom ({envBottomY:F1}).");
                Assert.IsTrue(cardBottomDip <= workDip.Height - 16.0,
                    $"{name} @ {pct}%: rendered card bottom ({cardBottomDip:F1}) dropped too close to / covered bottom taskbar (workBottom={workDip.Height:F1}).");
            }
        }
    }

    private static Rect ResolveGripBounds(XElement grip, double cardWidth, double cardHeight, double overlayMargin)
    {
        double hostW = cardWidth - overlayMargin * 2.0;
        double hostH = cardHeight - overlayMargin * 2.0;
        var margin = ParseThickness((string?)grip.Attribute("Margin"));
        double? explicitW = TryParseDouble((string?)grip.Attribute("Width"));
        double? explicitH = TryParseDouble((string?)grip.Attribute("Height"));
        string hAlign = (string?)grip.Attribute("HorizontalAlignment") ?? "Stretch";
        string vAlign = (string?)grip.Attribute("VerticalAlignment") ?? "Stretch";

        double left, width;
        if (hAlign == "Left" && explicitW is { } lw)
        {
            left = margin.Left;
            width = lw;
        }
        else if (hAlign == "Right" && explicitW is { } rw)
        {
            left = hostW - margin.Right - rw;
            width = rw;
        }
        else
        {
            left = margin.Left;
            width = hostW - margin.Left - margin.Right;
        }

        double top, height;
        if (vAlign == "Top" && explicitH is { } th)
        {
            top = margin.Top;
            height = th;
        }
        else if (vAlign == "Bottom" && explicitH is { } bh)
        {
            top = hostH - margin.Bottom - bh;
            height = bh;
        }
        else
        {
            top = margin.Top;
            height = hostH - margin.Top - margin.Bottom;
        }

        return new Rect(left + overlayMargin, top + overlayMargin, width, height);
    }

    private static Thickness ParseThickness(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return new Thickness(0);

        var parts = value.Split(',', StringSplitOptions.TrimEntries)
            .Select(p => double.Parse(p, CultureInfo.InvariantCulture))
            .ToArray();
        return parts.Length switch
        {
            1 => new Thickness(parts[0]),
            2 => new Thickness(parts[0], parts[1], parts[0], parts[1]),
            4 => new Thickness(parts[0], parts[1], parts[2], parts[3]),
            _ => throw new FormatException($"Unexpected Thickness format: '{value}'")
        };
    }

    private static double ParseDouble(string? value) =>
        double.Parse(value ?? throw new FormatException("Missing numeric attribute."), CultureInfo.InvariantCulture);

    private static double? TryParseDouble(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ? parsed : null;

    private static string ResolveRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "src", "AFMediaBar", "AFMediaBar.csproj")))
                return current.FullName;
            current = current.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root.");
    }
}
