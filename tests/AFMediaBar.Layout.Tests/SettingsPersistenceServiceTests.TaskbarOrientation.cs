using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;
using AFMediaBar.ViewModels.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Part = AFMediaBar.Classes.Settings.TaskbarRestComponent;
using Direction = AFMediaBar.Classes.Settings.LayoutOrientationMode;

namespace AFMediaBar.Layout.Tests;

/// <summary>任务栏方向、真实宽度和目标变更。 / Host orientation, rendered width and target selection.</summary>
public sealed partial class SettingsPersistenceServiceTests
{
    [TestMethod]
    [DataRow(CapsuleBackgroundMode.AlbumColor)]
    [DataRow(CapsuleBackgroundMode.FrostedGlass)]
    [DataRow(CapsuleBackgroundMode.SolidColor)]
    public void Bug1427_OnlyExplicitActionShowsTheMaterialAndPreservesTheActiveCorner(CapsuleBackgroundMode mode)
    {
        SettingsManager.Replace(new AppSettings
        {
            TaskbarExperience = TaskbarExperienceSettings.Default with
            {
                TaskbarCornerEnabled = true, CapsuleBackgroundMode = CapsuleBackgroundMode.Transparent
            }
        });
        var host = new object();
        var limits = new TaskbarLengthConstraintsService();
        var vm = new DisplayModesViewModel(new FakeDisplayMonitorService(), limits, new LocalizationService());
        limits.ReportLayout(host, "display1", TaskbarEdge.Bottom, null, corner: true);
        Assert.IsTrue(vm.TaskbarCornerActive);
        Assert.IsFalse(vm.CanShowCornerMaterial);
        vm.ShowSelectedCapsuleMaterial();
        Assert.IsTrue(vm.TaskbarCornerEnabled);
        vm.CapsuleBackgroundMode = mode;
        Assert.IsTrue(vm.CanShowCornerMaterial);
        limits.ReportLayout(host, "display1", TaskbarEdge.Bottom, null, corner: false);
        vm.ShowSelectedCapsuleMaterial();
        Assert.IsTrue(vm.TaskbarCornerEnabled);
        limits.ReportLayout(host, "display1", TaskbarEdge.Bottom, null, corner: true);
        var chosen = SettingsManager.Current.TaskbarExperience;
        vm.ShowSelectedCapsuleMaterial();
        Assert.IsFalse(vm.CanShowCornerMaterial);
        Assert.IsTrue(vm.TaskbarCornerActive);
        Assert.IsFalse(vm.CornerHidesBackground);
        Assert.AreEqual(chosen with { ShowCornerBackground = true }, SettingsManager.Current.TaskbarExperience);
        Assert.AreEqual(mode, vm.CapsuleBackgroundMode);
        vm.CapsuleBackgroundMode = CapsuleBackgroundMode.Transparent;
        vm.ShowCornerBackground = false;
        vm.UseSystemCapsuleStyle = true;
        Assert.IsTrue(vm.CanShowCornerMaterial);
        vm.ShowSelectedCapsuleMaterial();
        Assert.IsTrue(vm.TaskbarCornerActive && vm.ShowCornerBackground && vm.UseSystemCapsuleStyle);
    }

    [TestMethod]
    public void Bug1416_OnlyAnActuallyDockedCornerOnTheSelectedMonitorSuppressesThePreviewMaterial()
    {
        var settings = new AppSettings
        {
            TaskbarExperience = TaskbarExperienceSettings.Default with
            {
                TaskbarCornerEnabled = true, CapsuleBackgroundMode = CapsuleBackgroundMode.SolidColor
            }
        };
        SettingsManager.Replace(settings);
        var host = new object();
        var limits = new TaskbarLengthConstraintsService();
        var vm = new DisplayModesViewModel(new FakeDisplayMonitorService(), limits, new LocalizationService());
        int changed = 0;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.PreviewDirection)) changed++; };
        CapsuleBackgroundMode Preview() => CapsulePreviewLayout.ResolveBackground(vm.CapsuleBackgroundMode,
            false, false, true, true, vm.TaskbarCornerEnabled && vm.PreviewDirection.Corner);
        limits.ReportLayout(new object(), "display2", TaskbarEdge.Bottom, null, corner: true);
        limits.ReportLayout(host, "display1", TaskbarEdge.Bottom, null);
        Assert.AreEqual(CapsuleBackgroundMode.SolidColor, Preview());
        int before = changed;
        limits.ReportLayout(host, "display1", TaskbarEdge.Bottom, null, corner: true);
        Assert.AreEqual(CapsuleBackgroundMode.Transparent, Preview());
        Assert.AreEqual(before + 1, changed);
        limits.ReportLayout(host, "display1", TaskbarEdge.Bottom, null, corner: true);
        Assert.AreEqual(before + 1, changed);
        limits.ReportLayout(host, "display1", TaskbarEdge.Bottom, null);
        Assert.AreEqual(CapsuleBackgroundMode.SolidColor, Preview());
        limits.ReportLayout(host, "display1", TaskbarEdge.Top, null, corner: true);
        Assert.AreEqual(CapsuleBackgroundMode.SolidColor, Preview());
        Assert.IsTrue(SettingsManager.Current.TaskbarExperience.TaskbarCornerEnabled);
        Assert.AreEqual(CapsuleBackgroundMode.SolidColor, SettingsManager.Current.TaskbarExperience.CapsuleBackgroundMode);
    }

    [TestMethod]
    [DataRow(TaskbarEdge.Left, true)]
    [DataRow(TaskbarEdge.Right, true)]
    [DataRow(TaskbarEdge.Top, false)]
    [DataRow(TaskbarEdge.Bottom, false)]
    public void Bug256_AutoTracksThePhysicalEdgeWithoutOverwritingSettings(TaskbarEdge edge, bool vertical)
    {
        var settings = new AppSettings
        {
            LayoutOrientationMode = Direction.Auto,
            TaskbarExperience = TaskbarExperienceSettings.Default with
            {
                HideCapsuleArtwork = true, VolumeVisible = true, IdleComponents = [Part.Volume]
            }
        };
        SettingsManager.Replace(settings);
        var host = new object();
        var limits = new TaskbarLengthConstraintsService();
        var displays = new FakeDisplayMonitorService();
        var language = new LocalizationService();
        var vm = new DisplayModesViewModel(displays, limits, language);
        var interaction = new InteractionViewModel(language, displays, limits);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        var saved = SettingsManager.Current.TaskbarExperience;
        limits.ReportLayout(host, "display1", edge, vertical ? 48 : null);
        Assert.AreEqual(Direction.Auto, SettingsManager.Current.LayoutOrientationMode);
        Assert.AreEqual(vertical ? Direction.Vertical : Direction.Horizontal, vm.EffectiveOrientation);
        Assert.AreEqual(!vertical, vm.CanHideCapsuleArtwork);
        Assert.IsFalse(vm.IsWideVertical);
        Assert.AreEqual(Translations.Get(vertical ? "DisplayModes.Placement.Zone.Top" : "DisplayModes.Placement.Zone.Start"), vm.DockStartLabel);
        Assert.AreEqual(Translations.Get(vertical ? "DisplayModes.Placement.Zone.Bottom" : "DisplayModes.Placement.Zone.End"), vm.DockEndLabel);
        Assert.AreEqual(vertical ? "DisplayModes.Placement.Row.Orientation.Title" : "DisplayModes.Rest.Row.HideArtwork.Title", interaction.HiddenTargetKey);
        Assert.AreEqual(vertical, vm.RestOrderEntries.Single(i => i.Component == Part.Volume).HasOrderStatus);
        var playing = CapsulePreviewLayout.Create(SettingsManager.Current, false, effectiveOrientation: vm.EffectiveOrientation);
        var idle = CapsulePreviewLayout.Create(SettingsManager.Current, true, effectiveOrientation: vm.EffectiveOrientation);
        Assert.AreEqual(vertical, playing.Parts.Contains(Part.Artwork));
        Assert.AreEqual(!vertical, playing.Parts.Contains(Part.MediaText));
        Assert.AreEqual(!vertical, idle.Parts.Contains(Part.Volume));
        Assert.AreEqual(vertical, idle.Parts.Count == 0);
        Assert.AreEqual(saved, SettingsManager.Current.TaskbarExperience);
        if (vertical)
        {
            CollectionAssert.Contains(changed, nameof(DisplayModesViewModel.TaskbarWidthPreviewDip));
            CollectionAssert.Contains(changed, nameof(DisplayModesViewModel.EffectiveOrientation));
        }
    }

    [TestMethod]
    public void Bug256_TheSelectedHostWinsRegardlessOfArrivalOrderAndMonitorTopology()
    {
        SettingsManager.Replace(new AppSettings { TaskbarTargetMonitorDeviceIds = ["DISPLAY2", "DISPLAY1"] });
        var main = new object();
        var side = new object();
        var limits = new TaskbarLengthConstraintsService();
        var displays = new FakeDisplayMonitorService();
        var language = new LocalizationService();
        var vm = new DisplayModesViewModel(displays, limits, language);
        var interaction = new InteractionViewModel(language, displays, limits);
        limits.ReportLayout(main, "DISPLAY1", TaskbarEdge.Top, null);
        limits.ReportLayout(side, "DISPLAY2", TaskbarEdge.Left, 44);
        Assert.AreEqual(Direction.Horizontal, vm.EffectiveOrientation);
        Assert.IsFalse(interaction.HasHiddenTarget);
        vm.ShowOnlyOnMonitor(vm.TaskbarMonitorOptions.Single(item => item.DeviceId == "DISPLAY2"));
        Assert.AreEqual(Direction.Vertical, vm.EffectiveOrientation);
        Assert.IsTrue(interaction.HasHiddenTarget);
        displays.Replace(Monitor("DISPLAY1", true));
        Assert.AreEqual(Direction.Horizontal, vm.EffectiveOrientation);
        Assert.IsFalse(interaction.HasHiddenTarget);
        CollectionAssert.AreEqual(new[] { "DISPLAY2" }, SettingsManager.Current.TaskbarTargetMonitorDeviceIds!.ToArray());
        displays.Replace(Monitor("DISPLAY1", true), Monitor("DISPLAY2", false));
        Assert.AreEqual(Direction.Vertical, vm.EffectiveOrientation);
        Assert.IsTrue(interaction.HasHiddenTarget);
        limits.Remove(main);
        limits.ReportLayout(main, "DISPLAY1", TaskbarEdge.Top, null);
        Assert.AreEqual(Direction.Vertical, vm.EffectiveOrientation);
        SettingsManager.Current.TaskbarTargetMonitorDeviceIds = ["DISPLAY2", "DISPLAY1"];
        Assert.AreEqual(Direction.Horizontal, vm.EffectiveOrientation);
        limits.Remove(main);
        Assert.AreEqual(Direction.Vertical, vm.EffectiveOrientation);
        limits.Remove(side);
        Assert.AreEqual(Direction.Horizontal, vm.EffectiveOrientation);
        Assert.IsFalse(interaction.HasHiddenTarget);
    }

    [TestMethod]
    public void Bug256_ReloadAndResetReevaluateDirectionForTheCurrentTarget()
    {
        SettingsManager.Replace(new AppSettings());
        var limits = new TaskbarLengthConstraintsService();
        var displays = new FakeDisplayMonitorService();
        var language = new LocalizationService();
        var vm = new DisplayModesViewModel(displays, limits, language);
        var interaction = new InteractionViewModel(language, displays, limits);
        limits.ReportLayout(new object(), "DISPLAY1", TaskbarEdge.Bottom, null);
        limits.ReportLayout(new object(), "DISPLAY2", TaskbarEdge.Left, 48);
        Assert.AreEqual(Direction.Horizontal, vm.EffectiveOrientation);
        SettingsManager.Replace(new AppSettings { TaskbarTargetMonitorDeviceIds = ["DISPLAY2"] });
        Assert.AreEqual(Direction.Vertical, vm.EffectiveOrientation);
        Assert.AreEqual("DisplayModes.Placement.Row.Orientation.Title", interaction.HiddenTargetKey);
        SettingsManager.Current.TaskbarBarEnabled = false;
        Assert.AreEqual("DisplayModes.Placement.Row.Enabled.Title", interaction.HiddenTargetKey);
        SettingsManager.Replace(new AppSettings(), SettingsResetScope.All);
        Assert.AreEqual(Direction.Auto, vm.Orientation);
        Assert.AreEqual(Direction.Horizontal, vm.EffectiveOrientation);
        Assert.IsFalse(interaction.HasHiddenTarget);
        SettingsManager.Replace(new AppSettings { LayoutOrientationMode = Direction.Vertical }, SettingsResetScope.Layout);
        Assert.AreEqual(Direction.Vertical, vm.Orientation);
        Assert.AreEqual(Direction.Horizontal, vm.EffectiveOrientation);
        Assert.IsFalse(interaction.HasHiddenTarget);
        SettingsManager.Current.TaskbarTargetMonitorDeviceIds = ["DISPLAY2"];
        Assert.AreEqual(Direction.Vertical, vm.EffectiveOrientation);
        Assert.AreEqual("DisplayModes.Placement.Row.Orientation.Title", interaction.HiddenTargetKey);
    }

    [TestMethod]
    public void Bug256_WideSidebarsDoNotReportHiddenTextOrRespectHorizontalArtworkHiding()
    {
        SettingsManager.Replace(new AppSettings
        {
            TaskbarExperience = TaskbarExperienceSettings.Default with { HideCapsuleArtwork = true }
        });
        var host = new object();
        var limits = new TaskbarLengthConstraintsService();
        var displays = new FakeDisplayMonitorService();
        var language = new LocalizationService();
        var updates = 0;
        limits.DirectionChanged += (_, _) => updates++;
        limits.Update(host, 110, 360);
        limits.ReportLayout(host, "DISPLAY1", TaskbarEdge.Right, 67.9);
        limits.ClearLength(host);
        var vm = new DisplayModesViewModel(displays, limits, language);
        var interaction = new InteractionViewModel(language, displays, limits);
        var text = vm.RestOrderEntries.Single(i => i.Component == Part.MediaText);
        Assert.AreEqual(Direction.Vertical, vm.EffectiveOrientation);
        Assert.IsTrue(text.HasOrderStatus);
        Assert.AreEqual("DisplayModes.Placement.Row.Orientation.Title", interaction.HiddenTargetKey);
        limits.ReportLayout(host, "DISPLAY1", TaskbarEdge.Right, 68);
        Assert.IsTrue(vm.IsWideVertical);
        Assert.IsFalse(text.HasOrderStatus);
        Assert.IsFalse(interaction.HasHiddenTarget);
        Assert.IsFalse(vm.CanHideCapsuleArtwork);
        limits.ReportLayout(host, "DISPLAY1", TaskbarEdge.Left, 82);
        Assert.AreEqual(2, updates);
        vm.Orientation = Direction.Horizontal;
        Assert.IsTrue(vm.IsWideVertical, "The Left host remains vertical.");
        limits.ReportLayout(host, "DISPLAY1", TaskbarEdge.Bottom, null);
        Assert.AreEqual(Direction.Horizontal, vm.EffectiveOrientation);
        Assert.IsFalse(vm.IsWideVertical);
        Assert.AreEqual("DisplayModes.Rest.Row.HideArtwork.Title", interaction.HiddenTargetKey);
        vm.Orientation = Direction.Vertical;
        Assert.AreEqual(Direction.Horizontal, vm.EffectiveOrientation);
        Assert.IsTrue(interaction.HasHiddenTarget);
        limits.ReportLayout(host, "DISPLAY1", TaskbarEdge.Right, 80);
        Assert.IsTrue(vm.IsWideVertical);
        Assert.IsFalse(interaction.HasHiddenTarget);
        vm.Orientation = Direction.Auto;
        Assert.AreEqual(Direction.Vertical, vm.EffectiveOrientation);
        limits.Remove(host);
        Assert.AreEqual(5, updates);
    }
}
