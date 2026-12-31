using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using AFMediaBar.Classes.Converters;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.ViewModels.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Theme = WindowsThemeDetector.ThemeMode;

namespace AFMediaBar.Layout.Tests;

[TestClass, DoNotParallelize]
public sealed class TaskbarSystemStyleTests
{
    private static readonly TaskbarSystemStyle Light = new(Theme.Light, Colors.DarkOrange, true, false, false);

    [STATestMethod, TestCategory("BUG-1430")]
    public void Bug1430_TheWindowsSignalsRefreshIndependentlyAndReleaseOnShutdown()
    {
        int changes = 0;
        using var coordinator = new ApplicationThemeCoordinator(Dispatcher.CurrentDispatcher,
            (_, _, _) => Assert.Fail("A taskbar-only style observation must not publish application resources."))
        {
            TaskbarThemeChanged = () => changes++
        };
        coordinator.Start();
        coordinator.Start();
        coordinator.ObserveTaskbarStyle(Light);
        changes = 0;
        coordinator.ObserveTaskbarStyle(Light with { Theme = Theme.Unknown });
        Assert.AreEqual(0, changes);
        coordinator.ObserveTaskbarStyle(coordinator.TaskbarStyle with { Accent = Colors.DodgerBlue });
        coordinator.ObserveTaskbarStyle(coordinator.TaskbarStyle with { Transparency = false });
        coordinator.ObserveTaskbarStyle(coordinator.TaskbarStyle with { Animations = true });
        coordinator.ObserveTaskbarStyle(coordinator.TaskbarStyle with { Theme = Theme.Dark });
        coordinator.ObserveTaskbarStyle(coordinator.TaskbarStyle with { HighContrast = true });
        coordinator.ObserveTaskbarStyle(coordinator.TaskbarStyle);
        Assert.AreEqual(5, changes);
        coordinator.RefreshSystemStyle();
        coordinator.Dispose();
        coordinator.ObserveTaskbarStyle(Light);
        coordinator.RefreshSystemStyle();
        Assert.AreEqual(5, changes);
    }

    [STATestMethod, TestCategory("BUG-1430")]
    public void Bug1430_TranslucencyAndAccentPreserveReadabilityOnOppositeWallpapers()
    {
        foreach (var mode in new[] { Theme.Light, Theme.Dark })
        foreach (var accent in new[] { Colors.White, Colors.Black, Colors.Orange, Colors.Purple, Colors.RoyalBlue })
        foreach (bool transparent in new[] { true, false })
        foreach (bool hovered in new[] { true, false })
        {
            var style = Light with { Theme = mode, Accent = accent, Transparency = transparent };
            var surface = style.Fill(hovered);
            Assert.AreEqual(transparent, surface.A < 255);
            foreach (var wallpaper in new[] { Colors.White, Colors.Black })
            {
                var effective = CapsuleContrastPolicy.Composite(surface, wallpaper);
                Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(style.Ink, effective) >= 4.5);
                Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(style.Progress, effective) >= 3);
            }
            var high = style with { HighContrast = true };
            Assert.AreEqual(SystemColors.WindowColor, high.Fill(hovered));
            Assert.AreEqual(SystemColors.WindowTextColor, high.Ink);
            Assert.AreEqual(high.Ink, high.Progress);
        }
    }

    [STATestMethod, TestCategory("BUG-1430")]
    public void Bug1430_OnlyTheDockedCapsuleReceivesWindowsStyleAndTheCornerRemainsClear()
    {
        var previous = SettingsManager.Current;
        var custom = TaskbarExperienceSettings.Default with
        {
            UseSystemCapsuleStyle = true, CapsuleRimLightEnabled = true,
            CapsuleMotionMode = CapsuleMotionMode.KineticStage, CapsuleBackgroundMode = CapsuleBackgroundMode.FrostedGlass,
            MediaControlsVisible = true, RestProgressVisible = true, SpectrumVisible = false
        };
        try
        {
            SettingsManager.Current = new AppSettings { TaskbarExperience = custom };
            var saved = SettingsManager.Current.TaskbarExperience;
            var song = MediaSnapshot.Disconnected with
            {
                IsConnected = true, SourceId = "test", IsPlaying = false, CanPlayPause = true,
                Title = "Evening", Duration = 180, Position = 72, TimelineUpdatedAt = DateTimeOffset.UtcNow
            };
            var bar = new TaskBarMediaControl { DockedSystemStyle = Light };
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal, 100, 100);
            bar.UpdateSongInfo(song);
            bar.ApplyPrimaryLength(384);
            bar.ApplyAppearanceSettings();
            var play = (HiFiTransportIcon)bar.TaskbarRestPlayPauseButton.Content;
            foreach (var style in new[] { Light, Light with { Theme = Theme.Dark, Transparency = false, Accent = Colors.Purple }, Light })
            {
                bar.DockedSystemStyle = style;
                bar.ApplyAppearanceSettings();
                bar.ApplyAdaptiveForegroundDecision(PlayerForegroundPolicy.Resolve([style.Dark ? Colors.White : Colors.Black]));
                Assert.IsTrue(play.UseWindowsGlyph);
                Assert.AreEqual(6d, bar.MainBorder.CornerRadius.TopLeft);
                Assert.AreEqual(6d, bar.CapsuleRimGlow.HostCornerRadius);
                Assert.IsFalse(bar.IsKineticStageActive);
                Assert.IsFalse(bar.NeedsExteriorRimLightRegion);
                if (!SystemParameters.HighContrast)
                {
                    Assert.AreEqual(style.Ink, ((SolidColorBrush)bar.SongTitle.Foreground).Color);
                    Assert.AreEqual(style.Fill(false), ((SolidColorBrush)bar.CapsuleShellFill.Fill).Color);
                    Assert.IsTrue(((LinearGradientBrush)bar.Resources["TaskbarRestProgressBrush"]).GradientStops
                        .All(stop => stop.Color == style.Progress));
                }
                Assert.AreEqual(saved, SettingsManager.Current.TaskbarExperience);
            }

            bar.SetTaskbarCorner(true);
            Assert.IsNull(bar.ActiveSystemStyle);
            Assert.AreEqual(Visibility.Collapsed, bar.CapsuleShellHost.Visibility);
            Assert.IsFalse(play.UseWindowsGlyph);
            var shown = saved with { ShowCornerBackground = true, InkMode = CapsuleInkMode.Custom,
                InkHex = "#E82362", Shape = CapsuleShape.Square };
            SettingsManager.SetTaskbarExperienceSettings(shown);
            bar.ApplyTaskbarExperienceSettings();
            Assert.IsTrue(bar.IsTaskbarCorner);
            Assert.AreEqual(Light, bar.ActiveSystemStyle);
            Assert.IsTrue(play.UseWindowsGlyph);
            Assert.AreEqual(Visibility.Visible, bar.CapsuleShellHost.Visibility);
            Assert.AreEqual(6d, bar.MainBorder.CornerRadius.TopLeft);
            if (!SystemParameters.HighContrast)
            {
                Assert.AreEqual(Light.Ink, ((SolidColorBrush)bar.SongTitle.Foreground).Color);
                Assert.AreEqual("System", bar.CurrentInk?.Basis);
            }
            SettingsManager.SetTaskbarExperienceSettings(shown with { UseSystemCapsuleStyle = false });
            bar.ApplyTaskbarExperienceSettings();
            Assert.IsTrue(bar.IsTaskbarCorner);
            Assert.AreEqual(0d, bar.MainBorder.CornerRadius.TopLeft);
            if (!SystemParameters.HighContrast)
                Assert.AreEqual(Color.FromRgb(232, 35, 98), ((SolidColorBrush)bar.SongTitle.Foreground).Color);
            SettingsManager.SetTaskbarExperienceSettings(saved);
            bar.ApplyTaskbarExperienceSettings();
            bar.SetTaskbarCorner(false);
            Assert.AreEqual(Light, bar.ActiveSystemStyle);
            Assert.IsTrue(play.UseWindowsGlyph);

            var detached = new TaskBarMediaControl();
            detached.ApplyFloatingLayout(bar);
            detached.UpdateSongInfo(song);
            Assert.IsNull(detached.ActiveSystemStyle);
            Assert.IsTrue(detached.IsKineticStageActive);
            Assert.IsFalse(((HiFiTransportIcon)detached.TaskbarRestPlayPauseButton.Content).UseWindowsGlyph);

            SettingsManager.SetTaskbarExperienceSettings(saved with { UseSystemCapsuleStyle = false });
            bar.ApplyTaskbarExperienceSettings();
            Assert.IsNull(bar.ActiveSystemStyle);
            Assert.IsFalse(play.UseWindowsGlyph);
            Assert.IsTrue(bar.IsKineticStageActive);
            Assert.AreNotEqual(6d, bar.MainBorder.CornerRadius.TopLeft);
            Assert.AreEqual(CapsuleBackgroundMode.FrostedGlass, SettingsManager.Current.TaskbarExperience.CapsuleBackgroundMode);
        }
        finally { SettingsManager.Current = previous; }
    }

    [STATestMethod, TestCategory("BUG-1430")]
    public void Bug1430_ManualMaterialCanRestoreTheSameSwatchWithoutLosingItsTuning()
    {
        var previous = SettingsManager.Current;
        try
        {
            var custom = TaskbarExperienceSettings.Default with
            {
                CapsuleBackgroundMode = CapsuleBackgroundMode.SolidColor, CapsuleSolidColor = "#426184",
                CapsuleSolidOpacityPercent = 73, CapsuleMotionMode = CapsuleMotionMode.KineticStage,
            };
            SettingsManager.Current = new AppSettings { TaskbarExperience = custom };
            var vm = new DisplayModesViewModel(new DisplayMonitorService(), new TaskbarLengthConstraintsService(), new LocalizationService());
            Assert.IsFalse(vm.UseSystemCapsuleStyle);
            var swatch = new RadioButton();
            swatch.SetBinding(RadioButton.IsCheckedProperty, new Binding(nameof(DisplayModesViewModel.SelectedCapsuleMaterial))
            {
                Source = vm, Mode = BindingMode.TwoWay, Converter = new GenericEnumToBooleanConverter(), ConverterParameter = "SolidColor"
            });
            Assert.IsTrue(swatch.IsChecked);
            vm.UseSystemCapsuleStyle = true;
            Assert.IsFalse(swatch.IsChecked);
            Assert.IsFalse(vm.IsSolidCapsuleBackground);
            Assert.IsTrue(SettingsManager.Current.Clone().TaskbarExperience.UseSystemCapsuleStyle);
            var plan = new SurfaceResetPlan(SettingsResetScope.DisplayModes);
            Assert.IsFalse(plan.GetConfirmedSettings()!.TaskbarExperience.UseSystemCapsuleStyle);
            swatch.SetCurrentValue(RadioButton.IsCheckedProperty, true);
            Assert.IsFalse(vm.UseSystemCapsuleStyle);
            Assert.IsTrue(vm.IsSolidCapsuleBackground);
            Assert.AreEqual("#426184", vm.CapsuleSolidColorHex);
            Assert.AreEqual(73, vm.CapsuleSolidOpacityPercent);
            Assert.AreEqual(CapsuleMotionMode.KineticStage, SettingsManager.Current.TaskbarExperience.CapsuleMotionMode);
            vm.UseSystemCapsuleStyle = true;
            vm.UseSystemCapsuleStyle = false;
            Assert.IsTrue(swatch.IsChecked);
            Assert.IsTrue(vm.IsSolidCapsuleBackground);
            BindingOperations.ClearAllBindings(swatch);
        }
        finally { SettingsManager.Current = previous; }
    }

    [TestMethod, TestCategory("BUG-1430")]
    public void Bug1430_TheAppThemeAndTheWindowsTaskbarRemainSeparateSearchTargets()
    {
        foreach (var language in Enum.GetValues<LocalizationLanguage>())
        {
            var entries = SettingsSearchIndex.Build(language);
            foreach (string query in new[] { "系统风格", "工作列跟隨系統", "taskbar theme", "Windows 11" })
            {
                var hit = SettingsSearchPolicy.Search(query, entries).First();
                Assert.AreEqual("DisplayModes.CapsuleBackground.SystemStyle", hit.TargetKey, query);
                Assert.AreEqual(SettingsSearchMode.Taskbar, hit.Mode);
            }
            Assert.AreEqual("Settings.Appearance.SystemTheme", SettingsSearchPolicy.Search("跟随系统", entries).First().TargetKey);
        }
    }
}
