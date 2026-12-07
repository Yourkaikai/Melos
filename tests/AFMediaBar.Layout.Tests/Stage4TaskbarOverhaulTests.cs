using System.Windows;
using System.Windows.Media;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.ViewModels.Pages;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class Stage4TaskbarOverhaulTests
{
    [TestMethod]
    public void TaskbarExperienceSettingsNormalizesSolidColorOpacityRimLightAndProgressSeek()
    {
        var defaults = TaskbarExperienceSettings.Default;
        Assert.AreEqual(CapsuleBackgroundMode.Transparent, defaults.CapsuleBackgroundMode);
        Assert.AreEqual(TaskbarExperienceSettings.DefaultCapsuleSolidColorHex, defaults.CapsuleSolidColor);
        Assert.AreEqual(TaskbarExperienceSettings.DefaultCapsuleSolidOpacityPercent, defaults.CapsuleSolidOpacityPercent);
        Assert.IsTrue(defaults.CapsuleRimLightEnabled);
        Assert.IsTrue(defaults.CapsuleProgressSeekEnabled);

        var solidNormalized = (defaults with
        {
            CapsuleBackgroundMode = CapsuleBackgroundMode.SolidColor,
            CapsuleSolidColor = "  181c24 ",
            CapsuleSolidOpacityPercent = 140,
            CapsuleRimLightEnabled = false,
            CapsuleProgressSeekEnabled = false
        }).Normalize();

        Assert.AreEqual(CapsuleBackgroundMode.SolidColor, solidNormalized.CapsuleBackgroundMode);
        Assert.AreEqual("#181C24", solidNormalized.CapsuleSolidColor);
        Assert.AreEqual(TaskbarExperienceSettings.MaximumCapsuleSolidOpacityPercent, solidNormalized.CapsuleSolidOpacityPercent);
        Assert.IsFalse(solidNormalized.CapsuleRimLightEnabled);
        Assert.IsFalse(solidNormalized.CapsuleProgressSeekEnabled);

        var clampedLowAndFallback = (defaults with
        {
            CapsuleSolidColor = "not-a-hex",
            CapsuleSolidOpacityPercent = 5
        }).Normalize();
        Assert.AreEqual(TaskbarExperienceSettings.DefaultCapsuleSolidColorHex, clampedLowAndFallback.CapsuleSolidColor);
        Assert.AreEqual(TaskbarExperienceSettings.MinimumCapsuleSolidOpacityPercent, clampedLowAndFallback.CapsuleSolidOpacityPercent);

        var legacyZeroOpacity = (defaults with { CapsuleSolidOpacityPercent = 0 }).Normalize();
        Assert.AreEqual(TaskbarExperienceSettings.DefaultCapsuleSolidOpacityPercent, legacyZeroOpacity.CapsuleSolidOpacityPercent);
    }

    [TestMethod]
    public void ResolveSolidCapsuleStyleAppliesOpacityAndLuminanceAdaptiveBorder()
    {
        var darkSolid = TaskBarMediaControl.ResolveSolidCapsuleStyle("#181C24", 86, isPlaying: true, isHovered: false);
        Assert.IsFalse(darkSolid.IsLightSurface);
        Assert.AreEqual(0x18, darkSolid.FillColor.R);
        Assert.AreEqual(0x1C, darkSolid.FillColor.G);
        Assert.AreEqual(0x24, darkSolid.FillColor.B);
        Assert.AreEqual((byte)Math.Round(0.86 * 255), darkSolid.FillColor.A);
        Assert.AreEqual(0xFF, darkSolid.BorderStart.R, "Dark solid capsule must use a subtle light hairline border.");
        Assert.AreEqual(0xFF, darkSolid.BorderStart.G);
        Assert.AreEqual(0xFF, darkSolid.BorderStart.B);

        var lightSolid = TaskBarMediaControl.ResolveSolidCapsuleStyle("#F2F4F8", 90, isPlaying: true, isHovered: false);
        Assert.IsTrue(lightSolid.IsLightSurface);
        Assert.AreEqual(0xF2, lightSolid.FillColor.R);
        Assert.AreEqual(0xF4, lightSolid.FillColor.G);
        Assert.AreEqual(0xF8, lightSolid.FillColor.B);
        Assert.AreEqual(0x18, lightSolid.BorderStart.R, "Light solid capsule must use a subtle dark hairline border.");

        var hoveredDark = TaskBarMediaControl.ResolveSolidCapsuleStyle("#181C24", 86, isPlaying: true, isHovered: true);
        Assert.IsTrue(hoveredDark.FillColor.A > darkSolid.FillColor.A, "Hover should gently lift solid fill opacity.");
        Assert.IsTrue(hoveredDark.BorderStart.A > darkSolid.BorderStart.A);

        var fallbackSolid = TaskBarMediaControl.ResolveSolidCapsuleStyle("bad", 0, isPlaying: false, isHovered: false);
        Assert.IsFalse(fallbackSolid.IsLightSurface);
        Assert.AreEqual(0x1C, fallbackSolid.FillColor.R);
        Assert.AreEqual(0x20, fallbackSolid.FillColor.G);
        Assert.AreEqual(0x29, fallbackSolid.FillColor.B);
    }

    [TestMethod]
    public void ProgressSeekHelpersClampRatiosAndFormatTooltipsCleanly()
    {
        Assert.AreEqual(0.0, TaskBarMediaControl.ComputeProgressSeekRatio(-20, 200), 1e-9);
        Assert.AreEqual(0.5, TaskBarMediaControl.ComputeProgressSeekRatio(100, 200), 1e-9);
        Assert.AreEqual(1.0, TaskBarMediaControl.ComputeProgressSeekRatio(260, 200), 1e-9);
        Assert.AreEqual(0.0, TaskBarMediaControl.ComputeProgressSeekRatio(50, 0), 1e-9);

        Assert.AreEqual(120.0, TaskBarMediaControl.ComputeProgressSeekSeconds(100, 200, 240), 1e-9);
        Assert.AreEqual("01:05 / 04:00", TaskBarMediaControl.FormatProgressSeekTooltip(65.7, 240));
        Assert.AreEqual("1:02:03 / 1:10:00", TaskBarMediaControl.FormatProgressSeekTooltip(3723, 4200));
    }

    [TestMethod]
    public void Win11LeftGapCalibrationReclaimsDeadSpaceAndRejectsPhantomWidgets()
    {
        // Crisp 6-DIP edge padding and 6-DIP icon safety gap across common laptop DPIs.
        Assert.AreEqual(6, TaskbarWindow.ResolveEdgePaddingPixels(1.0));
        Assert.AreEqual(8, TaskbarWindow.ResolveEdgePaddingPixels(1.25));
        Assert.AreEqual(9, TaskbarWindow.ResolveEdgePaddingPixels(1.5));
        Assert.AreEqual(12, TaskbarWindow.ResolveEdgePaddingPixels(2.0));

        Assert.AreEqual(6, TaskbarOccupiedAreaProbe.ResolveOccupiedGapPixels(1.0));
        Assert.AreEqual(8, TaskbarOccupiedAreaProbe.ResolveOccupiedGapPixels(1.25));
        Assert.AreEqual(9, TaskbarOccupiedAreaProbe.ResolveOccupiedGapPixels(1.5));

        // Win11 XAML taskbar with live UIA hits skips legacy far-left Start Win32 proxy; Win10/classic keeps fallback.
        Assert.IsFalse(TaskbarOccupiedAreaProbe.ShouldIncludeLegacyStartFallback(hasXamlTaskbarHost: true, automationHitCount: 5));
        Assert.IsTrue(TaskbarOccupiedAreaProbe.ShouldIncludeLegacyStartFallback(hasXamlTaskbarHost: false, automationHitCount: 5));
        Assert.IsTrue(TaskbarOccupiedAreaProbe.ShouldIncludeLegacyStartFallback(hasXamlTaskbarHost: true, automationHitCount: 0));

        // 1920x1080 laptop @ 125% DPI with Win11 centered taskbar and Widgets disabled:
        // centered icons span 700..1220, system tray spans 1680..1920.
        var taskbarRect = RectOf(0, 1020, 1920, 1080);
        var uiaOccupied = new List<TaskbarPrimaryRange>();

        // Zero-width, empty, offscreen-left, and tiny-sliver phantom widget rects must all be ignored.
        TaskbarOccupiedAreaProbe.AddAutomationRange(Rect.Empty, taskbarRect, LayoutOrientation.Horizontal, 1920, 1.25, uiaOccupied);
        TaskbarOccupiedAreaProbe.AddAutomationRange(new Rect(0, 1020, 0, 60), taskbarRect, LayoutOrientation.Horizontal, 1920, 1.25, uiaOccupied);
        TaskbarOccupiedAreaProbe.AddAutomationRange(new Rect(-180, 1020, 180, 60), taskbarRect, LayoutOrientation.Horizontal, 1920, 1.25, uiaOccupied);
        TaskbarOccupiedAreaProbe.AddAutomationRange(new Rect(0, 1078, 160, 2), taskbarRect, LayoutOrientation.Horizontal, 1920, 1.25, uiaOccupied);
        Assert.AreEqual(0, uiaOccupied.Count, "Phantom/0-width/offscreen widget rects must not claim left-edge space.");

        // Genuine centered Start + apps + tray buttons are recorded.
        TaskbarOccupiedAreaProbe.AddAutomationRange(new Rect(700, 1024, 48, 52), taskbarRect, LayoutOrientation.Horizontal, 1920, 1.25, uiaOccupied);
        TaskbarOccupiedAreaProbe.AddAutomationRange(new Rect(752, 1024, 300, 52), taskbarRect, LayoutOrientation.Horizontal, 1920, 1.25, uiaOccupied);
        TaskbarOccupiedAreaProbe.AddAutomationRange(new Rect(1680, 1024, 240, 52), taskbarRect, LayoutOrientation.Horizontal, 1920, 1.25, uiaOccupied);

        var edgePadding = TaskbarWindow.ResolveEdgePaddingPixels(1.25);
        var gap = TaskbarOccupiedAreaProbe.ResolveOccupiedGapPixels(1.25);
        Assert.IsTrue(TaskbarOccupiedAreaProbe.TryCalculateSafeRanges(1920, uiaOccupied, [], edgePadding, gap, out var safeRanges));
        Assert.AreEqual(new TaskbarPrimaryRange(8, 692), safeRanges[0],
            "Left gap should start cleanly at 6 DIP (8px) and leave 6 DIP (8px) before centered Start at x=700.");

        // Phantom zero-width shell fallback window must also be rejected.
        Assert.IsFalse(TaskbarOccupiedAreaProbe.TryCreateShellFallbackRange(
            RectOf(0, 1020, 0, 1080), taskbarRect, LayoutOrientation.Horizontal, isVisible: true, out _));
        Assert.IsFalse(TaskbarOccupiedAreaProbe.TryCreateShellFallbackRange(
            RectOf(0, 1020, 4, 1080), taskbarRect, LayoutOrientation.Horizontal, isVisible: true, out _));
    }

    [TestMethod]
    public void AvoidIconsOffUnlocksFullUsableTaskbarWidth()
    {
        var fullAt100 = TaskbarWindow.ResolveFullUsableRange(primaryLength: 1920, dpiScale: 1.0);
        Assert.AreEqual(new TaskbarPrimaryRange(6, 1914), fullAt100);
        Assert.AreEqual(1908, fullAt100.Length);

        var fullAt125 = TaskbarWindow.ResolveFullUsableRange(primaryLength: 1920, dpiScale: 1.25);
        Assert.AreEqual(new TaskbarPrimaryRange(8, 1912), fullAt125);
        Assert.AreEqual(1904, fullAt125.Length);

        var constraints = new TaskbarLengthConstraintsService();
        constraints.Update(220, fullAt125.Length / 1.25);
        Assert.IsTrue(constraints.MaximumLengthDip > 1500,
            "Disabling Avoid Icons must unlock fixed-length constraints to the full usable horizontal span.");
    }

    [TestMethod]
    public void DisplayModesViewModelSupportsThreeZoneDockSolidColorRimLightProgressSeekAndFullscreenSecondary()
    {
        SettingsManager.Replace(new AppSettings());
        var viewModel = new DisplayModesViewModel(
            new FakeDisplayMonitorService(),
            new TaskbarLengthConstraintsService(),
            new LocalizationService());

        // 1. Visual 3-zone dock cards bind cleanly to Start / Auto / End and preserve legacy Center reads.
        viewModel.TaskbarPosition = TaskbarBarPosition.Start;
        Assert.AreEqual(TaskbarBarPosition.Start, SettingsManager.Current.Position);
        viewModel.TaskbarPosition = TaskbarBarPosition.End;
        Assert.AreEqual(TaskbarBarPosition.End, SettingsManager.Current.Position);
        viewModel.TaskbarPosition = TaskbarBarPosition.Auto;
        Assert.AreEqual(TaskbarBarPosition.Auto, SettingsManager.Current.Position);

        SettingsManager.Current.Position = TaskbarBarPosition.Center;
        Assert.AreEqual(TaskbarBarPosition.Center, viewModel.TaskbarPosition);
        viewModel.TaskbarPosition = TaskbarBarPosition.Start;
        Assert.AreEqual(TaskbarBarPosition.Start, SettingsManager.Current.Position);

        // 2. Solid color swatches, live hex validation, opacity slider clamping, and preview brush.
        Assert.AreEqual(8, DisplayModesViewModel.CuratedCapsuleSolidColors.Count);
        Assert.IsFalse(viewModel.IsSolidCapsuleBackground);

        viewModel.SetCapsuleSolidColorCommand.Execute("#162620");
        Assert.AreEqual(CapsuleBackgroundMode.SolidColor, viewModel.CapsuleBackgroundMode);
        Assert.IsTrue(viewModel.IsSolidCapsuleBackground);
        Assert.AreEqual("#162620", viewModel.CapsuleSolidColorHex);
        Assert.AreEqual("#162620", SettingsManager.Current.TaskbarExperience.CapsuleSolidColor);
        Assert.IsFalse(viewModel.ShowCapsuleSolidColorError);
        var previewSolid = viewModel.CapsuleSolidPreviewBrush as SolidColorBrush;
        Assert.IsNotNull(previewSolid);
        Assert.AreEqual(Color.FromRgb(0x16, 0x26, 0x20), previewSolid.Color);

        // Partial/invalid hex does not clobber persisted setting; Validate flags error.
        viewModel.CapsuleSolidColorHex = "#12Z";
        Assert.AreEqual("#162620", SettingsManager.Current.TaskbarExperience.CapsuleSolidColor);
        viewModel.ValidateCapsuleSolidColor();
        Assert.IsTrue(viewModel.ShowCapsuleSolidColorError);

        // Valid hex clears error and persists normalized uppercase #RRGGBB.
        viewModel.CapsuleSolidColorHex = "f2f4f8";
        Assert.IsFalse(viewModel.ShowCapsuleSolidColorError);
        Assert.AreEqual("#F2F4F8", SettingsManager.Current.TaskbarExperience.CapsuleSolidColor);
        viewModel.ValidateCapsuleSolidColor();
        Assert.AreEqual("#F2F4F8", viewModel.CapsuleSolidColorHex);

        viewModel.CapsuleSolidOpacityPercent = 64;
        Assert.AreEqual(64, SettingsManager.Current.TaskbarExperience.CapsuleSolidOpacityPercent);
        Assert.AreEqual("64%", viewModel.CapsuleSolidOpacityText);
        viewModel.CapsuleSolidOpacityPercent = 10;
        Assert.AreEqual(TaskbarExperienceSettings.MinimumCapsuleSolidOpacityPercent, SettingsManager.Current.TaskbarExperience.CapsuleSolidOpacityPercent);

        // 3. Rim light & progress drag seek toggles.
        Assert.IsTrue(viewModel.CapsuleRimLightEnabled);
        Assert.IsTrue(viewModel.CapsuleProgressSeekEnabled);
        viewModel.CapsuleRimLightEnabled = false;
        viewModel.CapsuleProgressSeekEnabled = false;
        Assert.IsFalse(SettingsManager.Current.TaskbarExperience.CapsuleRimLightEnabled);
        Assert.IsFalse(SettingsManager.Current.TaskbarExperience.CapsuleProgressSeekEnabled);

        // 4. Desktop card fullscreen-secondary auto-pop toggle works even when DesktopCard mode is selected!
        viewModel.SwitchToDesktopCardModeCommand.Execute(null);
        Assert.IsTrue(viewModel.IsDesktopCardMode);
        Assert.IsFalse(viewModel.DesktopCardAutoShowOnSecondaryFullscreen);
        viewModel.DesktopCardAutoShowOnSecondaryFullscreen = true;
        Assert.IsTrue(SettingsManager.Current.DesktopCard.AutoShowOnSecondaryWhenPrimaryFullscreen);
        Assert.IsTrue(viewModel.DesktopCardAutoShowOnSecondaryFullscreen);

        // Reset restores defaults cleanly.
        SettingsManager.ResetDisplayModes();
        Assert.AreEqual(CapsuleBackgroundMode.Transparent, viewModel.CapsuleBackgroundMode);
        Assert.IsTrue(viewModel.CapsuleRimLightEnabled);
        Assert.IsTrue(viewModel.CapsuleProgressSeekEnabled);
        Assert.IsFalse(viewModel.DesktopCardAutoShowOnSecondaryFullscreen);
    }

    private static NativeMethods.RECT RectOf(int left, int top, int right, int bottom) =>
        new() { Left = left, Top = top, Right = right, Bottom = bottom };

    private sealed class FakeDisplayMonitorService : IDisplayMonitorService
    {
        private readonly IReadOnlyList<DisplayMonitorInfo> _monitors =
        [
            new("DISPLAY1", "DISPLAY1", true, new Rect(0, 0, 1920, 1080), new Rect(0, 0, 1920, 1040), 96, 96),
            new("DISPLAY2", "DISPLAY2", false, new Rect(1920, 0, 1920, 1080), new Rect(1920, 0, 1920, 1040), 96, 96)
        ];

        public event EventHandler? MonitorsChanged;

        public IReadOnlyList<DisplayMonitorInfo> GetMonitors() => _monitors;

        public void Refresh() => MonitorsChanged?.Invoke(this, EventArgs.Empty);

        public DisplayMonitorInfo? ResolveFixedMonitor(string? deviceId) =>
            DisplayTargetPolicy.ResolveFixed(_monitors, deviceId);

        public DisplayMonitorInfo? ResolveNotificationMonitor(NotificationTargetMode mode, string? fixedDeviceId) =>
            ResolveFixedMonitor(fixedDeviceId);

        public bool IsForegroundWindowFullscreen() => false;
    }
}
