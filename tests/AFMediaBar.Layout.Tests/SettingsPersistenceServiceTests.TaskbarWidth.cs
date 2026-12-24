using System.Xml.Linq;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.ViewModels.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Part = AFMediaBar.Classes.Settings.TaskbarRestComponent;

namespace AFMediaBar.Layout.Tests;

/// <summary>区分固定宽度的存值、可调范围和宿主空位。/ Stored widths, editable ranges and host budgets are distinct.</summary>
public sealed partial class SettingsPersistenceServiceTests
{
    [TestMethod]
    public void Bug711_DockingKeepsWidthAndStyleIndependentWhenCentering()
    {
        SettingsManager.Replace(new AppSettings());
        var limits = new TaskbarLengthConstraintsService();
        limits.Update(150, 450);
        var vm = new DisplayModesViewModel(new FakeDisplayMonitorService(), limits, new LocalizationService());
        vm.TaskbarWidthMode = TaskbarLengthMode.Fixed;
        vm.FixedTaskbarLengthDip = 286;
        vm.TaskbarCornerEnabled = true;
        vm.CapsuleHeightPercent = 89;
        vm.FillCornerHeight = true;
        vm.CapsuleBackgroundMode = CapsuleBackgroundMode.FrostedGlass;
        Assert.AreEqual(CapsuleBackgroundMode.FrostedGlass, vm.CapsuleBackgroundMode);
        vm.CenterCapsule = true;
        Assert.IsFalse(vm.TaskbarCornerEnabled);
        Assert.AreEqual(TaskbarBarPosition.Center, vm.TaskbarPosition);
        Assert.AreEqual(89d, vm.CapsuleHeightPercent);
        Assert.AreEqual(286d, vm.FixedTaskbarLengthDip);
        Assert.IsTrue(vm.UsesFixedTaskbarLength);
    }

    [TestMethod]
    public void Bug712_WholeSurfaceHonorsPanelSwitchAndRestoresRegionBindings()
    {
        SettingsManager.Replace(new AppSettings());
        var vm = new DisplayModesViewModel(new FakeDisplayMonitorService(), new TaskbarLengthConstraintsService(), new LocalizationService());
        vm.FullLayerEnabled = false;
        vm.GapAction = PlayerClickAction.ActivateSource;
        vm.WholeCapsuleClick = true;
        PlayerClickAction Click() => SettingsManager.Current.TaskbarExperience.ResolveCapsuleClick(vm.GapAction);
        Assert.AreEqual(PlayerClickAction.OpenFullPanel, Click());
        vm.FullLayerEnabled = false;
        Assert.AreEqual(PlayerClickAction.Disabled, Click());
        vm.CapsuleAction = PlayerClickAction.TogglePlayPause;
        Assert.AreEqual(PlayerClickAction.TogglePlayPause, Click());
        vm.WholeCapsuleClick = false;
        Assert.AreEqual(PlayerClickAction.ActivateSource, Click());
    }

    [TestMethod]
    public void Bug201_TaskbarWidthKeyboardStepMatchesTheWholeNumberReadout()
    {
        var markup = XDocument.Load(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Pages/DisplayModesPage.xaml"));
        XElement Slider(string key) => markup.Descendants().Single(el => el.Name.LocalName == "Slider" &&
            ((string?)el.Attribute("Value"))?.Contains($"ViewModel.{key}") == true);
        var width = Slider(nameof(DisplayModesViewModel.FixedTaskbarLengthDip));
        Assert.AreEqual("True", (string?)width.Attribute("IsSnapToTickEnabled"));
        Assert.AreEqual("1", (string?)width.Attribute("TickFrequency"));
        Assert.AreEqual("{DynamicResource Loc.DisplayModes.Placement.Row.Offset.Title}",
            (string?)Slider(nameof(DisplayModesViewModel.TaskbarCrossAxisOffsetDip)).Attribute("AutomationProperties.Name"));
    }

    [TestMethod]
    public void Bug201_TaskbarWidthOffersOnlyPersistableValuesOnIdleAndWideHosts()
    {
        SettingsManager.Replace(new AppSettings());
        var limits = new TaskbarLengthConstraintsService();
        limits.Update(49, 5100);
        var vm = new DisplayModesViewModel(new FakeDisplayMonitorService(), limits, new LocalizationService());
        vm.TaskbarWidthMode = TaskbarLengthMode.Fixed;
        Assert.AreEqual(TaskbarExperienceSettings.MinimumStoredFixedLengthDip, vm.FixedTaskbarLengthMinimum);
        Assert.AreEqual(TaskbarExperienceSettings.MaximumStoredFixedLengthDip, vm.FixedTaskbarLengthMaximum);
        vm.FixedTaskbarLengthDip = 89;
        Assert.AreEqual(120d, SettingsManager.Current.TaskbarExperience.FixedLengthDip);
        vm.FixedTaskbarLengthDip = 5100;
        Assert.AreEqual(4096d, SettingsManager.Current.TaskbarExperience.FixedLengthDip);

        limits.Update(160.25, 310.75);
        Assert.AreEqual(161d, vm.FixedTaskbarLengthMinimum);
        Assert.AreEqual(310d, vm.FixedTaskbarLengthMaximum);
        Assert.AreEqual(310.75, vm.TaskbarWidthPreviewDip);
        Assert.IsTrue(vm.CanAdjustFixedTaskbarLength);
        vm.FixedTaskbarLengthDip = vm.FixedTaskbarLengthMaximum;
        Assert.AreEqual(4096d, SettingsManager.Current.TaskbarExperience.FixedLengthDip);
        vm.FixedTaskbarLengthDip = 280;
        Assert.AreEqual(280d, SettingsManager.Current.TaskbarExperience.FixedLengthDip);
    }

    [TestMethod]
    public void Bug202_TaskbarWidthTrackSampleReservesPlayingWidgetsWhileHostIsIdle()
    {
        SettingsManager.Replace(new AppSettings());
        var limits = new TaskbarLengthConstraintsService();
        limits.Update(49, 1200);
        var vm = new DisplayModesViewModel(new FakeDisplayMonitorService(), limits, new LocalizationService());
        vm.TaskbarWidthMode = TaskbarLengthMode.Fixed;
        vm.FixedTaskbarLengthDip = 120;
        Assert.AreEqual(120d, vm.FixedTaskbarLengthDip);
        Assert.AreEqual(160d, vm.TaskbarWidthPreviewDip);
        limits.Update(160, 1200);
        Assert.AreEqual(160d, vm.TaskbarWidthPreviewDip);
        Assert.AreEqual(120d, SettingsManager.Current.TaskbarExperience.FixedLengthDip);
        limits.Update(49, 1200);
        SettingsManager.SetTaskbarExperienceSettings(SettingsManager.Current.TaskbarExperience with
        {
            ComponentSpacingDip = 32, OutputDeviceVisible = true, VolumeVisible = true
        });
        Assert.AreEqual(353d, vm.TaskbarWidthPreviewDip);
        var withHover = SettingsManager.Current.TaskbarExperience with { HoverLayerEnabled = true };
        SettingsManager.SetTaskbarExperienceSettings(withHover);
        double hover = TaskbarExperiencePolicy.CalculateHoverLayerWidth(withHover.HoverControls,
            true, withHover.Density, withHover.ComponentSpacingDip);
        Assert.AreEqual(353 + hover, vm.TaskbarWidthPreviewDip);
        limits.Update(49, 130);
        Assert.AreEqual(130d, vm.TaskbarWidthPreviewDip);
        Assert.AreEqual(120d, SettingsManager.Current.TaskbarExperience.FixedLengthDip);
    }

    [TestMethod]
    public void Bug202_TaskbarWidthSurvivesTemporaryConstraintsModeSwitchesAndReset()
    {
        SettingsManager.Replace(new AppSettings());
        var limits = new TaskbarLengthConstraintsService();
        var vm = new DisplayModesViewModel(new FakeDisplayMonitorService(), limits, new LocalizationService());
        vm.TaskbarWidthMode = TaskbarLengthMode.Fixed;
        vm.FixedTaskbarLengthDip = 325;
        limits.Update(160, 240);
        Assert.IsTrue(vm.CanAdjustFixedTaskbarLength);
        Assert.AreEqual(240d, vm.FixedTaskbarLengthDip);
        Assert.AreEqual(240d, vm.TaskbarWidthPreviewDip);
        foreach (double available in new[] { 160d, 130d, 90d, 0d })
        {
            limits.Update(160, available);
            Assert.IsFalse(vm.CanAdjustFixedTaskbarLength);
            Assert.AreEqual(160d, vm.FixedTaskbarLengthMinimum);
            Assert.AreEqual(160d, vm.FixedTaskbarLengthMaximum);
            Assert.AreEqual(available, vm.TaskbarWidthPreviewDip);
            vm.FixedTaskbarLengthDip = 160;
            vm.TaskbarWidthMode = TaskbarLengthMode.FollowContent;
            Assert.IsTrue(double.IsNaN(vm.TaskbarWidthPreviewDip));
            vm.TaskbarWidthMode = TaskbarLengthMode.Fixed;
            Assert.AreEqual(325d, SettingsManager.Current.TaskbarExperience.FixedLengthDip);
        }

        limits.Update(160, 1200);
        Assert.IsTrue(vm.CanAdjustFixedTaskbarLength);
        Assert.AreEqual(325d, vm.FixedTaskbarLengthDip);
        Assert.AreEqual(325d, vm.TaskbarWidthPreviewDip);
        Assert.AreEqual(string.Empty, vm.FixedTaskbarLengthNotice);
        vm.FixedTaskbarLengthDip = 345;
        Assert.AreEqual(345d, SettingsManager.Current.TaskbarExperience.FixedLengthDip);
        SettingsManager.ResetDisplayModes();
        Assert.AreEqual(TaskbarExperienceSettings.Default.LengthMode, vm.TaskbarWidthMode);
        Assert.AreEqual(TaskbarExperienceSettings.Default.FixedLengthDip, vm.FixedTaskbarLengthDip);
    }

    [TestMethod]
    public void Bug202_TaskbarWidthPublishesNarrowerSlotsEvenWhenSliderBoundsAreUnchanged()
    {
        var limits = new TaskbarLengthConstraintsService();
        var main = new object();
        var second = new object();
        limits.Update(main, 160, 720);
        int updates = 0;
        limits.Changed += (_, _) => updates++;
        limits.Update(second, 49, 130);
        Assert.AreEqual(160d, limits.MaximumLengthDip);
        Assert.AreEqual(130d, limits.AvailableLengthDip);
        limits.Update(main, double.NaN, double.NaN);
        limits.Update(second, 49, 90);
        Assert.AreEqual(90d, limits.AvailableLengthDip);
        Assert.AreEqual(2, updates);
        limits.Update(second, 49, 0);
        Assert.AreEqual(0d, limits.AvailableLengthDip);
        limits.Remove(second);
        Assert.AreEqual(720d, limits.AvailableLengthDip);
        Assert.AreEqual(720d, limits.MaximumLengthDip);
        Assert.AreEqual(4, updates);
    }

    [TestMethod]
    public void Bug202_TaskbarWidthOrderLinksAlwaysTargetVisibleSettings()
    {
        SettingsManager.Replace(new AppSettings());
        var limits = new TaskbarLengthConstraintsService();
        var vm = new DisplayModesViewModel(new FakeDisplayMonitorService(), limits, new LocalizationService());
        TaskbarRestComponentSettingItem Entry(Part part) => vm.RestOrderEntries.Single(item => item.Component == part);
        limits.Update(160, 130);
        Assert.AreEqual("DisplayModes.Placement.Row.Position.Title", Entry(Part.Spectrum).OrderSettingKey);
        Assert.IsFalse(Entry(Part.MediaText).HasOrderStatus);
        limits.Update(160, 0);
        Assert.AreEqual("DisplayModes.Placement.Row.Position.Title", Entry(Part.MediaText).OrderSettingKey);
        Assert.AreEqual("DisplayModes.Rest.Row.VolumeButton.Title", Entry(Part.Volume).OrderSettingKey);
        vm.TaskbarWidthMode = TaskbarLengthMode.Fixed;
        Assert.AreEqual("DisplayModes.Width.Row.Fixed.Title", Entry(Part.Spectrum).OrderSettingKey);
        vm.Orientation = LayoutOrientationMode.Vertical;
        Assert.AreEqual("DisplayModes.Placement.Row.Orientation.Title", Entry(Part.Spectrum).OrderSettingKey);
        vm.Orientation = LayoutOrientationMode.Horizontal;
        limits.Update(160, 1200);
        Assert.IsFalse(Entry(Part.Spectrum).HasOrderStatus);
    }

    [TestMethod]
    public void Bug202_TaskbarWidthFoldsBothPlayingModesAndIdleAgainstTheActualSlot()
    {
        var app = new AppSettings();
        foreach (double requested in new[] { 350d, double.NaN })
        {
            var near = CapsulePreviewLayout.Create(app, false, requested, 130);
            CollectionAssert.AreEqual(new[] { Part.Artwork, Part.MediaText, Part.MediaControls }, near.Parts.ToArray());
            Assert.IsTrue(near.Trimmed && near.PlayOnly && near.ShowProgress);
            var narrow = CapsulePreviewLayout.Create(app, false, requested, 90);
            CollectionAssert.AreEqual(new[] { Part.Artwork, Part.MediaControls }, narrow.Parts.ToArray());
            Assert.IsFalse(narrow.ShowProgress);
            var hidden = CapsulePreviewLayout.Create(app, false, requested, 0);
            Assert.IsTrue(hidden.Trimmed && hidden.Parts.Count == 0);
            Assert.IsFalse(CapsulePreviewLayout.Create(app, false, requested, 1200).Trimmed);
        }

        app.TaskbarExperience = app.TaskbarExperience with { IdleComponents = [Part.Artwork, Part.Volume] };
        var idle = CapsulePreviewLayout.Create(app, true, 350, 49);
        CollectionAssert.AreEqual(new[] { Part.Artwork }, idle.Parts.ToArray());
        Assert.IsTrue(idle.Trimmed);
        CollectionAssert.AreEqual(new[] { Part.Artwork, Part.Volume },
            CapsulePreviewLayout.Create(app, true, 350, 1200).Parts.ToArray());
        Assert.IsTrue(CapsulePreviewLayout.Create(app, true, 350, 0).Trimmed);
        app.TaskbarExperience = app.TaskbarExperience with { IdleComponents = [] };
        Assert.IsFalse(CapsulePreviewLayout.Create(app, true, 350, 0).Trimmed);
    }
}
