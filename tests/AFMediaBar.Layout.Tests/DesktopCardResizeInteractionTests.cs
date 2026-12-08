using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 独立桌面音乐卡片自由缩放交互、分层窗口非零透明命中修复、8 方向微光指示器、比例微槽与窗口关闭清理回归测试。
/// Regression tests for desktop card resize hit-testing on layered windows, magnetic 100% detent,
/// proportional gauge math, QuarticEase spring reset, non-overlapping hairline progress geometry, and close cleanup.
/// </summary>
[TestClass]
public sealed class DesktopCardResizeInteractionTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly string[] ExpectedGripNames =
    [
        "ResizeGripTop",
        "ResizeGripBottom",
        "ResizeGripLeft",
        "ResizeGripRight",
        "ResizeGripTopLeft",
        "ResizeGripTopRight",
        "ResizeGripBottomLeft",
        "ResizeGripBottomRight"
    ];

    private static readonly string[] ExpectedIndicatorNames =
    [
        "ResizeArcTopLeft",
        "ResizeArcTopRight",
        "ResizeArcBottomLeft",
        "ResizeArcBottomRight",
        "ResizeBarTop",
        "ResizeBarBottom",
        "ResizeBarLeft",
        "ResizeBarRight"
    ];

    [TestMethod]
    public void ResizeGrips_UseNonZeroAlphaHitTestBackingOnLayeredWindow()
    {
        var doc = LoadDesktopCardXaml();
        var overlay = FindByName(doc, "ResizeHandlesOverlay");

        Assert.AreEqual("10", (string?)overlay.Attribute("Panel.ZIndex"),
            "ResizeHandlesOverlay must sit at Panel.ZIndex=10 above the card surface perimeter.");
        Assert.AreEqual("-6", (string?)overlay.Attribute("Margin"),
            "ResizeHandlesOverlay must extend 6px outside the card edge.");
        Assert.AreEqual("{x:Null}", (string?)overlay.Attribute("Background"),
            "ResizeHandlesOverlay itself must use Background={x:Null} so inner controls remain 100% clickable.");

        foreach (string gripName in ExpectedGripNames)
        {
            var grip = FindByName(doc, gripName);
            string? bg = (string?)grip.Attribute("Background");
            Assert.IsFalse(string.IsNullOrWhiteSpace(bg), $"{gripName} must declare an explicit Background.");
            Assert.IsFalse(string.Equals(bg, "Transparent", StringComparison.OrdinalIgnoreCase),
                $"{gripName} must not use Transparent (alpha==0 is click-through on AllowsTransparency layered windows).");
            Assert.AreEqual("#01000000", bg,
                $"{gripName} must use #01000000 (1/255 alpha) so DWM reliably delivers hit-testing on layered windows.");

            Assert.AreEqual("ResizeGrip_MouseEnter", (string?)grip.Attribute("MouseEnter"), $"{gripName} must wire MouseEnter.");
            Assert.AreEqual("ResizeGrip_MouseLeave", (string?)grip.Attribute("MouseLeave"), $"{gripName} must wire MouseLeave.");
            Assert.AreEqual("ResizeGrip_MouseLeftButtonDown", (string?)grip.Attribute("MouseLeftButtonDown"), $"{gripName} must wire MouseLeftButtonDown.");
            Assert.AreEqual("ResizeGrip_MouseMove", (string?)grip.Attribute("MouseMove"), $"{gripName} must wire MouseMove.");
            Assert.AreEqual("ResizeGrip_MouseLeftButtonUp", (string?)grip.Attribute("MouseLeftButtonUp"), $"{gripName} must wire MouseLeftButtonUp.");
            Assert.AreEqual("ResizeGrip_LostMouseCapture", (string?)grip.Attribute("LostMouseCapture"), $"{gripName} must wire LostMouseCapture.");
        }

        Assert.AreEqual("10", (string?)FindByName(doc, "ResizeGripTop").Attribute("Height"));
        Assert.AreEqual("18,0,18,0", (string?)FindByName(doc, "ResizeGripTop").Attribute("Margin"));
        Assert.AreEqual("10", (string?)FindByName(doc, "ResizeGripBottom").Attribute("Height"));
        Assert.AreEqual("18,0,18,0", (string?)FindByName(doc, "ResizeGripBottom").Attribute("Margin"));
        Assert.AreEqual("10", (string?)FindByName(doc, "ResizeGripLeft").Attribute("Width"));
        Assert.AreEqual("0,18,0,18", (string?)FindByName(doc, "ResizeGripLeft").Attribute("Margin"));
        Assert.AreEqual("10", (string?)FindByName(doc, "ResizeGripRight").Attribute("Width"));
        Assert.AreEqual("0,18,0,18", (string?)FindByName(doc, "ResizeGripRight").Attribute("Margin"));

        foreach (string corner in new[] { "ResizeGripTopLeft", "ResizeGripTopRight", "ResizeGripBottomLeft" })
        {
            var elem = FindByName(doc, corner);
            Assert.AreEqual("18", (string?)elem.Attribute("Width"), $"{corner} width should be 18.");
            Assert.AreEqual("18", (string?)elem.Attribute("Height"), $"{corner} height should be 18.");
        }

        var bottomRight = FindByName(doc, "ResizeGripBottomRight");
        Assert.AreEqual("20", (string?)bottomRight.Attribute("Width"));
        Assert.AreEqual("20", (string?)bottomRight.Attribute("Height"));
    }

    [TestMethod]
    public void WhisperIndicatorsAndTelemetryPill_AreSymmetricalRestingAtZeroWithZeroDropShadows()
    {
        var doc = LoadDesktopCardXaml();

        Assert.IsFalse(doc.Descendants().Any(e => e.Name.LocalName == "DropShadowEffect"),
            "DesktopMusicCardWindow.xaml must remain completely free of GPU DropShadowEffect passes.");

        var rimGlow = FindByName(doc, "ResizeActiveRimGlow");
        Assert.AreEqual("5", (string?)rimGlow.Attribute("Panel.ZIndex"));
        Assert.AreEqual("1.15", (string?)rimGlow.Attribute("BorderThickness"));
        Assert.AreEqual("0", (string?)rimGlow.Attribute("Opacity"));
        Assert.AreEqual("False", (string?)rimGlow.Attribute("IsHitTestVisible"));

        foreach (string opticalLayerName in new[] { "ResizeOpticalOuterHalo", "ResizeOpticalInnerEdge", "ResizeDetentFlashRim" })
        {
            var opticalLayer = FindByName(doc, opticalLayerName);
            Assert.AreEqual("0", (string?)opticalLayer.Attribute("Opacity"), $"{opticalLayerName} must rest invisible at Opacity=0.");
            Assert.AreEqual("False", (string?)opticalLayer.Attribute("IsHitTestVisible"), $"{opticalLayerName} must never intercept pointer events.");
        }

        // ResizeOpticalOuterHalo must sit strictly inside CardClipGrid with Margin=0 so WPF never layout-clips it to a 90° square corner
        var cardClipGrid = FindByName(doc, "CardClipGrid");
        var outerHaloInClip = cardClipGrid.Descendants().SingleOrDefault(e => string.Equals((string?)e.Attribute(XamlNs + "Name"), "ResizeOpticalOuterHalo", StringComparison.Ordinal));
        Assert.IsNotNull(outerHaloInClip, "ResizeOpticalOuterHalo must sit inside CardClipGrid for 100% rounded-corner conformity.");
        Assert.AreEqual("0", (string?)outerHaloInClip.Attribute("Margin"), "ResizeOpticalOuterHalo must use Margin=0.");

        foreach (string indicatorName in ExpectedIndicatorNames)
        {
            var indicator = FindByName(doc, indicatorName);
            Assert.AreEqual("6", (string?)indicator.Attribute("Panel.ZIndex"), $"{indicatorName} should sit on Z=6.");
            Assert.AreEqual("0", (string?)indicator.Attribute("Opacity"), $"{indicatorName} must rest at Opacity=0.");
            Assert.AreEqual("False", (string?)indicator.Attribute("IsHitTestVisible"), $"{indicatorName} must be non-hit-testable.");
            string expectedOrigin = indicatorName switch
            {
                "ResizeArcTopLeft" => "0.25,0.25",
                "ResizeArcTopRight" => "0.75,0.25",
                "ResizeArcBottomLeft" => "0.25,0.75",
                "ResizeArcBottomRight" => "0.75,0.75",
                _ => "0.5,0.5"
            };
            Assert.AreEqual(expectedOrigin, (string?)indicator.Attribute("RenderTransformOrigin"), $"{indicatorName} must scale from its optical anchor.");
            Assert.IsTrue(indicator.Descendants().Any(d => d.Name.LocalName == "ScaleTransform"),
                $"{indicatorName} must provide a ScaleTransform for hover/drag glide.");
        }

        var badge = FindByName(doc, "ResizeScaleBadge");
        Assert.AreEqual("6", (string?)badge.Attribute("Panel.ZIndex"));
        Assert.AreEqual("0", (string?)badge.Attribute("Opacity"));
        Assert.AreEqual("Collapsed", (string?)badge.Attribute("Visibility"));
        Assert.AreEqual("False", (string?)badge.Attribute("IsHitTestVisible"));

        var badgeText = FindByName(doc, "ResizeScaleBadgeText");
        Assert.AreEqual("Tabular", (string?)badgeText.Attribute("Typography.NumeralAlignment"));

        var gaugeHost = FindByName(doc, "ResizeScaleGaugeHost");
        Assert.AreEqual("38", (string?)gaugeHost.Attribute("Width"));
        Assert.IsNotNull(FindByName(doc, "ResizeScaleGaugeFill"));
        Assert.IsNotNull(FindByName(doc, "ResizeScaleHomeTick"));
    }

    [TestMethod]
    public void BottomResizeGrip_HasZeroOverlapWithHairlineProgressHitHosts()
    {
        var doc = LoadDesktopCardXaml();

        var overlay = FindByName(doc, "ResizeHandlesOverlay");
        double overlayMargin = ParseUniformOrBottomMargin((string?)overlay.Attribute("Margin"));
        Assert.IsTrue(overlayMargin < 0, "ResizeHandlesOverlay margin must be negative to reach outside the card edge.");

        var bottomGrip = FindByName(doc, "ResizeGripBottom");
        double bottomGripHeight = double.Parse((string)bottomGrip.Attribute("Height")!, CultureInfo.InvariantCulture);
        double bottomGripInnerPenetration = bottomGripHeight + overlayMargin; // e.g., 10 + (-6) = 4.0px inside card bottom
        Assert.AreEqual(4.0, bottomGripInnerPenetration, 0.001);

        var barProgress = FindByName(doc, "BarProgressHitHost");
        double barProgressBottomOffset = ParseBottomMargin((string?)barProgress.Attribute("Margin"));
        Assert.IsTrue(barProgressBottomOffset > bottomGripInnerPenetration,
            $"BarProgressHitHost bottom margin ({barProgressBottomOffset}px) must stay strictly above ResizeGripBottom inner reach ({bottomGripInnerPenetration}px).");

        var squareProgress = FindByName(doc, "SquareProgressHitHost");
        var squareStack = squareProgress.Parent;
        Assert.IsNotNull(squareStack);
        double squareStackBottomOffset = ParseBottomMargin((string?)squareStack.Attribute("Margin"));
        Assert.IsTrue(squareStackBottomOffset > bottomGripInnerPenetration,
            $"SquareProgressHitHost bottom margin ({squareStackBottomOffset}px) must stay strictly above ResizeGripBottom inner reach ({bottomGripInnerPenetration}px).");
    }

    [TestMethod]
    public void ResizePolicy_AppliesMagnetic100DetentAndClampingAcrossAllEdges()
    {
        var (snappedBelow, isSnappedBelow) = DesktopCardResizePolicy.ResolveDraggedScale(0.988);
        Assert.AreEqual(DesktopCardSettings.DefaultScale, snappedBelow, 0.0001);
        Assert.IsTrue(isSnappedBelow);
        Assert.IsTrue(DesktopCardResizePolicy.IsAtNativeDetent(snappedBelow));

        var (snappedAbove, isSnappedAbove) = DesktopCardResizePolicy.ResolveDraggedScale(1.012);
        Assert.AreEqual(DesktopCardSettings.DefaultScale, snappedAbove, 0.0001);
        Assert.IsTrue(isSnappedAbove);

        var (outsideAbove, isOutsideAbove) = DesktopCardResizePolicy.ResolveDraggedScale(1.02);
        Assert.AreEqual(1.02, outsideAbove, 0.0001);
        Assert.IsFalse(isOutsideAbove);
        Assert.IsFalse(DesktopCardResizePolicy.IsAtNativeDetent(outsideAbove));

        var (clampedMin, isMinSnapped) = DesktopCardResizePolicy.ResolveDraggedScale(0.25);
        Assert.AreEqual(DesktopCardSettings.MinimumScale, clampedMin, 0.0001);
        Assert.IsFalse(isMinSnapped);

        var (clampedMax, isMaxSnapped) = DesktopCardResizePolicy.ResolveDraggedScale(3.2);
        Assert.AreEqual(DesktopCardSettings.MaximumScale, clampedMax, 0.0001);
        Assert.IsFalse(isMaxSnapped);

        var (nanFallback, isNanSnapped) = DesktopCardResizePolicy.ResolveDraggedScale(double.NaN);
        Assert.AreEqual(DesktopCardSettings.DefaultScale, nanFallback, 0.0001);
        Assert.IsTrue(isNanSnapped);

        // Directional drag signs across opposite edges & corners (continuous vector projection -> zero sign-flip jumps)
        Assert.IsTrue(DesktopCardResizePolicy.ComputeDraggedScale("Right", 1.0, +60, 0, 300, 300).Scale > 1.15);
        Assert.IsTrue(DesktopCardResizePolicy.ComputeDraggedScale("Left", 1.0, -60, 0, 300, 300).Scale > 1.15);
        Assert.IsTrue(DesktopCardResizePolicy.ComputeDraggedScale("Bottom", 1.0, 0, +60, 300, 300).Scale > 1.15);
        Assert.IsTrue(DesktopCardResizePolicy.ComputeDraggedScale("Top", 1.0, 0, -60, 300, 300).Scale > 1.15);
        Assert.IsTrue(DesktopCardResizePolicy.ComputeDraggedScale("TopLeft", 1.0, -60, -30, 300, 300).Scale >= 1.149);
        Assert.IsTrue(DesktopCardResizePolicy.ComputeDraggedScale("TopRight", 1.0, +60, -30, 300, 300).Scale >= 1.149);
        Assert.IsTrue(DesktopCardResizePolicy.ComputeDraggedScale("BottomLeft", 1.0, -60, +30, 300, 300).Scale >= 1.149);
        Assert.IsTrue(DesktopCardResizePolicy.ComputeDraggedScale("BottomRight", 1.0, +60, +30, 300, 300).Scale >= 1.149);

        // Continuity across opposing-sign corner diagonal |rx| == |ry| (previously teleported from 110% to 89% in 1px!)
        double beforeDiag = DesktopCardResizePolicy.ComputeContinuousScaleDelta("BottomRight", +30, -29, 300, 300);
        double afterDiag = DesktopCardResizePolicy.ComputeContinuousScaleDelta("BottomRight", +30, -31, 300, 300);
        Assert.IsTrue(Math.Abs(afterDiag - beforeDiag) < 0.01,
            $"Corner drag must be strictly continuous across |rx|==|ry| without sign-flip teleport (before={beforeDiag:F4}, after={afterDiag:F4}).");

        // Escape-first hysteresis detent: starting at 100% moves smoothly from pixel 1 with zero deadzone
        var initialEscape = DesktopCardResizePolicy.ComputeInteractiveDraggedScale("Right", 1.0, +3, 0, 300, 300, detentArmed: false, wasAtDetent: true);
        Assert.IsFalse(initialEscape.SnappedToNative, "Starting a drag from 100% must escape smoothly without a sticky deadzone.");
        Assert.AreEqual(1.01, initialEscape.Scale, 0.001);
        Assert.IsFalse(initialEscape.DetentArmed);

        // After escaping past ±3.5%, returning within ±1.2% snaps cleanly and stays snapped until ±1.8%
        var armed = DesktopCardResizePolicy.ComputeInteractiveDraggedScale("Right", 1.0, +15, 0, 300, 300, detentArmed: false, wasAtDetent: false);
        Assert.IsTrue(armed.DetentArmed);
        var reEnter = DesktopCardResizePolicy.ComputeInteractiveDraggedScale("Right", 1.0, +3, 0, 300, 300, detentArmed: true, wasAtDetent: false);
        Assert.IsTrue(reEnter.SnappedToNative);
        Assert.AreEqual(1.0, reEnter.Scale, 1e-6);
        var holdHysteresis = DesktopCardResizePolicy.ComputeInteractiveDraggedScale("Right", 1.0, +4.5, 0, 300, 300, detentArmed: true, wasAtDetent: true);
        Assert.IsTrue(holdHysteresis.SnappedToNative, "1.5% excursion must stay inside 1.8% exit hysteresis without boundary chatter.");
    }

    [TestMethod]
    public void ResizePolicy_ComputesExactProportionalGaugeAndNativeTickRatios()
    {
        Assert.AreEqual(0.0, DesktopCardResizePolicy.ComputeGaugeRatio(DesktopCardSettings.MinimumScale), 0.0001);
        Assert.AreEqual(1.0, DesktopCardResizePolicy.ComputeGaugeRatio(DesktopCardSettings.MaximumScale), 0.0001);
        Assert.AreEqual(0.0, DesktopCardResizePolicy.ComputeGaugeRatio(0.1), 0.0001);
        Assert.AreEqual(1.0, DesktopCardResizePolicy.ComputeGaugeRatio(5.0), 0.0001);

        double expectedNativeTick = (DesktopCardSettings.DefaultScale - DesktopCardSettings.MinimumScale) /
                                    (DesktopCardSettings.MaximumScale - DesktopCardSettings.MinimumScale);
        Assert.AreEqual(expectedNativeTick, DesktopCardResizePolicy.ComputeNativeTickRatio(), 0.0001);
        Assert.AreEqual(expectedNativeTick, DesktopCardResizePolicy.ComputeGaugeRatio(DesktopCardSettings.DefaultScale), 0.0001);

        // Explicit custom range verification (e.g., [0.75, 1.45])
        Assert.AreEqual(0.25 / 0.70, DesktopCardResizePolicy.ComputeNativeTickRatio(0.75, 1.45), 0.0001);
        Assert.AreEqual(0.5, DesktopCardResizePolicy.ComputeGaugeRatio(1.10, 0.75, 1.45), 0.0001);
    }

    [TestMethod]
    public void ResizePolicy_OpticalSpringResetConvergesSmoothlyToExactNativeScale()
    {
        double start = 1.42;
        double target = DesktopCardSettings.DefaultScale;

        double s0 = DesktopCardResizePolicy.EvaluateSpringResetScale(start, target, 0.0);
        double s20 = DesktopCardResizePolicy.EvaluateSpringResetScale(start, target, 0.20);
        double s50 = DesktopCardResizePolicy.EvaluateSpringResetScale(start, target, 0.50);
        double s80 = DesktopCardResizePolicy.EvaluateSpringResetScale(start, target, 0.80);
        double s100 = DesktopCardResizePolicy.EvaluateSpringResetScale(start, target, 1.0);
        double sOver = DesktopCardResizePolicy.EvaluateSpringResetScale(start, target, 1.5);

        Assert.AreEqual(start, s0, 0.00001);
        Assert.IsTrue(s20 < s0 && s20 > target, "Spring reset must move rapidly toward target during initial travel.");
        // Lightly-underdamped spring (ζ ≈ 0.78) reaches subtle ~2% tactile settle past target around t=0.5 before settling cleanly.
        Assert.IsTrue(s50 < target && s50 > target - 0.015, $"Expected subtle tactile settle near target at t=0.5, got {s50}");
        Assert.IsTrue(Math.Abs(s80 - target) < 0.005, $"Expected damped settle near target at t=0.8, got {s80}");
        Assert.AreEqual(target, s100, 0.0, "At t=1.0 the spring reset must converge to exact 1.0 with zero floating-point drift.");
        Assert.AreEqual(target, sOver, 0.0);

        // Growing back up from minimum scale also settles smoothly to exact 1.0
        double upEarly = DesktopCardResizePolicy.EvaluateSpringResetScale(DesktopCardSettings.MinimumScale, target, 0.20);
        double upEnd = DesktopCardResizePolicy.EvaluateSpringResetScale(DesktopCardSettings.MinimumScale, target, 1.0);
        Assert.IsTrue(upEarly > DesktopCardSettings.MinimumScale && upEarly < target);
        Assert.AreEqual(target, upEnd, 0.0);

        // Reduced-motion & Minimal-tier gating
        Assert.IsTrue(DesktopCardResizePolicy.ShouldAnimateScaleReset(true, false, HardwarePerformanceTier.High));
        Assert.IsTrue(DesktopCardResizePolicy.ShouldAnimateScaleReset(true, false, HardwarePerformanceTier.Balanced));
        Assert.IsTrue(DesktopCardResizePolicy.ShouldAnimateScaleReset(true, false, HardwarePerformanceTier.Efficiency));
        Assert.IsFalse(DesktopCardResizePolicy.ShouldAnimateScaleReset(true, false, HardwarePerformanceTier.Minimal));
        Assert.IsFalse(DesktopCardResizePolicy.ShouldAnimateScaleReset(false, false, HardwarePerformanceTier.High));
        Assert.IsFalse(DesktopCardResizePolicy.ShouldAnimateScaleReset(true, true, HardwarePerformanceTier.High));
    }

    [TestMethod]
    public void WindowCloseCleanup_UnsubscribesScaleResetRenderingAndBadgeTimer()
    {
        string repoRoot = ResolveRepoRoot();
        string windowCode = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Views", "Windows", "DesktopMusicCardWindow.xaml.cs"));
        string stylesCode = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Views", "Windows", "DesktopMusicCardWindow.Styles.cs"));

        var onClosedMatch = Regex.Match(windowCode, @"private void OnClosed\(object\? sender, EventArgs e\)\s*\{(?<body>[\s\S]*?)\n    \}");
        Assert.IsTrue(onClosedMatch.Success, "OnClosed handler must be present in DesktopMusicCardWindow.xaml.cs.");
        string onClosedBody = onClosedMatch.Groups["body"].Value;

        Assert.IsTrue(onClosedBody.Contains("CancelScaleResetAnimation();", StringComparison.Ordinal),
            "OnClosed must cancel any in-flight spring reset rendering callback.");
        Assert.IsTrue(onClosedBody.Contains("CancelActiveResize();", StringComparison.Ordinal),
            "OnClosed must cancel any active drag resize.");
        Assert.IsTrue(onClosedBody.Contains("_resizeBadgeHideTimer.Stop();", StringComparison.Ordinal),
            "OnClosed must stop _resizeBadgeHideTimer.");
        Assert.IsTrue(onClosedBody.Contains("_resizeBadgeHideTimer.Tick -= OnResizeBadgeHideTimerTick;", StringComparison.Ordinal),
            "OnClosed must detach OnResizeBadgeHideTimerTick to avoid timer leaks.");

        Assert.IsTrue(stylesCode.Contains("CompositionTarget.Rendering += OnScaleResetRendering;", StringComparison.Ordinal),
            "Spring reset should subscribe to CompositionTarget.Rendering while animating.");
        Assert.IsTrue(stylesCode.Contains("CompositionTarget.Rendering -= OnScaleResetRendering;", StringComparison.Ordinal),
            "Spring reset must explicitly unsubscribe from CompositionTarget.Rendering on completion/cancel/close.");
    }

    private static XDocument LoadDesktopCardXaml()
    {
        string xamlPath = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Views", "Windows", "DesktopMusicCardWindow.xaml");
        return XDocument.Load(xamlPath);
    }

    private static XElement FindByName(XDocument doc, string name)
    {
        var element = doc.Descendants().SingleOrDefault(e => string.Equals((string?)e.Attribute(XamlNs + "Name"), name, StringComparison.Ordinal));
        Assert.IsNotNull(element, $"Expected element x:Name='{name}' in DesktopMusicCardWindow.xaml.");
        return element;
    }

    private static double ParseUniformOrBottomMargin(string? raw)
    {
        Assert.IsFalse(string.IsNullOrWhiteSpace(raw));
        string[] parts = raw.Split(',');
        return parts.Length == 1
            ? double.Parse(parts[0].Trim(), CultureInfo.InvariantCulture)
            : double.Parse(parts[^1].Trim(), CultureInfo.InvariantCulture);
    }

    private static double ParseBottomMargin(string? raw)
    {
        Assert.IsFalse(string.IsNullOrWhiteSpace(raw));
        string[] parts = raw.Split(',');
        return parts.Length switch
        {
            1 => double.Parse(parts[0].Trim(), CultureInfo.InvariantCulture),
            2 => double.Parse(parts[1].Trim(), CultureInfo.InvariantCulture),
            4 => double.Parse(parts[3].Trim(), CultureInfo.InvariantCulture),
            _ => throw new AssertFailedException($"Unexpected Margin format: {raw}")
        };
    }

    private static string ResolveRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "AFMediaBar.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root containing src/AFMediaBar.slnx.");
    }
}
