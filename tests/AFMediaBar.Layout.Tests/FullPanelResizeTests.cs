using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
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

        // Verify zero-collision top-right telemetry pill placement aligned beside PanelMoreButton (clear of lyrics)
        var badge = FindByName("PanelResizeScaleBadge");
        Assert.AreEqual("Right", (string?)badge.Attribute("HorizontalAlignment"));
        Assert.AreEqual("Top", (string?)badge.Attribute("VerticalAlignment"));
        Assert.AreEqual("0,14,50,0", (string?)badge.Attribute("Margin"));

        // Verify micro-gauge & home tick inside scale telemetry pill
        Assert.IsNotNull(FindByName("PanelResizeScaleBadgeText"));
        var gaugeTrack = FindByName("PanelResizeScaleGaugeTrack");
        Assert.AreEqual("38", (string?)gaugeTrack.Attribute("Width"));
        Assert.IsNotNull(FindByName("PanelResizeScaleGaugeFill"));
        Assert.IsNotNull(FindByName("PanelResizeScaleGaugeHomeTick"));

        // Verify geometric non-overlap against PanelMoreButton and unobstructed ProgressSlider across all card layouts
        var moreButton = FindByName("PanelMoreButton");
        var moreMargin = ParseThickness((string?)moreButton.Attribute("Margin"));
        double moreW = ParseDouble((string?)moreButton.Attribute("Width"));
        double moreH = ParseDouble((string?)moreButton.Attribute("Height"));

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
            var moreRect = new Rect(cardW - moreMargin.Right - moreW, moreMargin.Top, moreW, moreH);
            var progressInteractiveRect = new Rect(16, cardH - progressH, cardW - 32, progressH); // full unobstructed progress slider height

            var gripRects = new List<(string Name, Rect Bounds)>();
            foreach (var (name, el) in gripElements)
            {
                var bounds = ResolveGripBounds(el, cardW, cardH, overlayMargin);
                gripRects.Add((name, bounds));

                Assert.IsFalse(bounds.IntersectsWith(moreRect),
                    $"Resize grip {name} ({bounds}) overlaps PanelMoreButton ({moreRect}) at card size {cardW}x{cardH}.");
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

        StringAssert.Contains(mainSource, "_isClosing || _isResizing",
            "Window_Deactivated must not dismiss the panel while dragging a resize grip.");
        StringAssert.Contains(mainSource, "CleanupPanelResizeForClose();",
            "RequestClose must clean up active resize state, animations, and timers.");
        StringAssert.Contains(mainSource, "DisposePanelResize();",
            "OnClosed must dispose resize timers and unsubscribe CompositionTarget.Rendering.");
        StringAssert.Contains(anchorSource, "_isResizing",
            "RefreshTaskbarAnchor must skip anchor polling while resizing.");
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
