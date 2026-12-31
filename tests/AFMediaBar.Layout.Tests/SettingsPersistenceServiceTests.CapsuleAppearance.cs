using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.ViewModels.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Text.Json;

namespace AFMediaBar.Layout.Tests;

public sealed partial class SettingsPersistenceServiceTests
{
    [TestMethod]
    public void Issue44_DockingKeepsWidthAndStyleIndependentWhenCentering()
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
    public void Issue44_PreviousCornerProfilesKeepTheirHeightAndHiddenMaterial()
    {
        var old = JsonSerializer.Deserialize<TaskbarExperienceSettings>("""{"TaskbarCornerEnabled":true}""").Normalize();
        Assert.IsTrue(old.TaskbarCornerEnabled && old.FillCornerHeight);
        Assert.IsFalse(old.ShowCornerBackground);
        Assert.IsTrue(old.ScrollLongTitles && old.FollowAlbumInk);
        Assert.AreEqual(CapsuleShape.Pill, old.Shape);
        Assert.IsFalse(old.RoundedCapsuleArtwork);
        Assert.AreEqual(8d, old.ShapeRadius);
        var legacySpectrum = JsonSerializer.Deserialize<SpectrumComponentSettings>("""{"BandCount":10}""").Normalize();
        Assert.IsFalse(legacySpectrum.CustomTaskbarSize);
        Assert.AreEqual(2, legacySpectrum.BarGapDip);
        var changed = old with
        {
            ShowCornerBackground = true, FillCornerHeight = false,
            ScrollLongTitles = false, Shape = CapsuleShape.Docked, ShapeRadius = 14,
            InkMode = CapsuleInkMode.Custom, InkHex = "#4286AB", FollowAlbumInk = false
        };
        var restored = JsonSerializer.Deserialize<TaskbarExperienceSettings>(JsonSerializer.Serialize(changed)).Normalize();
        Assert.IsTrue(restored.ShowCornerBackground);
        Assert.IsFalse(restored.FillCornerHeight || restored.ScrollLongTitles || restored.FollowAlbumInk);
        Assert.AreEqual(14d, restored.ShapeRadius);
        Assert.AreEqual(CapsuleShape.Docked, restored.Shape);
        Assert.AreEqual(CapsuleInkMode.Custom, restored.InkMode);
        Assert.AreEqual("#4286AB", restored.InkHex);
    }

    [TestMethod]
    public void Issue44_CapsuleSizingUndoPreservesOtherAppearanceChanges()
    {
        SettingsManager.Replace(new AppSettings());
        var vm = new DisplayModesViewModel(new FakeDisplayMonitorService(), new TaskbarLengthConstraintsService(), new LocalizationService());
        var scope = SettingsResetScope.DisplayModes;
        double height = vm.CapsuleHeightPercent;
        var font = vm.CapsuleFontPercent;
        vm.Edits.Begin(scope);
        vm.CapsuleHeightPercent = 87;
        vm.CapsuleHeightPercent = 92;
        vm.Edits.End();
        Assert.AreEqual(92d, vm.CapsuleHeightPercent);
        Assert.IsTrue(vm.Edits.CanUndo(scope));
        vm.Edits.Undo(scope);
        Assert.AreEqual(height, vm.CapsuleHeightPercent);

        vm.CapsuleFontPercent = 160;
        Assert.IsTrue(vm.Edits.CanUndo(scope));
        SettingsManager.Current.LayoutThicknessScalePercent = 78;
        vm.Edits.Undo(scope);
        Assert.AreEqual(font, vm.CapsuleFontPercent);
        Assert.AreEqual(78d, vm.CapsuleHeightPercent);

        vm.CapsuleFontPercent = 220;
        SettingsManager.SetTaskbarExperienceSettings(SettingsManager.Current.TaskbarExperience with { MediaFontSizePercent = 90 });
        Assert.IsFalse(vm.Edits.CanUndo(scope));
        vm.Edits.Undo(scope);
        Assert.AreEqual(90, vm.CapsuleFontPercent);
    }
}
