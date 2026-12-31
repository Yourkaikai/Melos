using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.ViewModels.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Part = AFMediaBar.Classes.Settings.TaskbarRestComponent;

namespace AFMediaBar.Layout.Tests;

public sealed partial class SettingsPersistenceServiceTests
{
    [TestMethod]
    public void CapsuleArrangement_LegacyOrderAndUnspecifiedValuesKeepTheOldLayout()
    {
        CollectionAssert.AreEqual(new[] { Part.Artwork, Part.MediaText, Part.Volume, Part.Spectrum },
            TaskbarRestLayoutPolicy.ResolveOrder([Part.Volume, Part.Spectrum]).Take(4).ToArray());
        Assert.AreEqual(100, default(TaskbarExperienceSettings).Normalize().CapsuleArtworkScalePercent);
        var bar = TaskbarExperienceSettings.Default;
        Assert.AreEqual(60, (bar with { CapsuleArtworkScalePercent = 7 }).Normalize().CapsuleArtworkScalePercent);
        Assert.AreEqual(120, (bar with { CapsuleArtworkScalePercent = 175 }).Normalize().CapsuleArtworkScalePercent);
        Assert.IsFalse(bar.CapsuleLyricsItalic || bar.CapsuleArtworkStatic);
    }

    [TestMethod]
    public void CapsuleArrangement_EditorMovesTheCoverAndLyricsPersistsAndResetsOnlySelectedGroups()
    {
        var scope = SettingsResetScope.DisplayModes;
        using (var writer = new SettingsPersistenceService(_directory))
        {
            writer.Initialize();
            var vm = new DisplayModesViewModel(new FakeDisplayMonitorService(), new TaskbarLengthConstraintsService(), new LocalizationService());
            var art = vm.RestOrderEntries[0];
            Assert.AreEqual(Part.Artwork, art.Component);
            Assert.IsTrue(art.CanMoveDown);
            vm.MoveRestComponentDownCommand.Execute(art);
            Assert.AreEqual(Part.MediaText, vm.RestOrderEntries[0].Component);
            Assert.IsTrue(vm.RestOrderEntries[1].CanMoveUp);
            vm.Edits.Undo(scope);
            Assert.AreEqual(Part.Artwork, vm.RestOrderEntries[0].Component);
            vm.MoveRestComponentUpCommand.Execute(vm.RestOrderEntries[1]);
            Assert.AreEqual(Part.MediaText, vm.RestOrderEntries[0].Component);
            vm.CapsuleArtworkScalePercent = 75;
            vm.CapsuleArtworkStatic = true;
            vm.CapsuleLyricsItalic = true;
            vm.Edits.Undo(scope);
            Assert.IsFalse(vm.CapsuleLyricsItalic);
            Assert.IsTrue(vm.CapsuleArtworkStatic);
            vm.CapsuleLyricsItalic = true;
            writer.Flush();
        }

        SettingsManager.ResetAll();
        using var reader = new SettingsPersistenceService(_directory);
        reader.Initialize();
        var saved = SettingsManager.Current.TaskbarExperience;
        Assert.IsTrue(saved.CapsuleLyricsItalic && saved.CapsuleArtworkStatic);
        Assert.AreEqual(75, saved.CapsuleArtworkScalePercent);
        CollectionAssert.AreEqual(new[] { Part.MediaText, Part.Artwork }, saved.RestComponentOrder!.Take(2).ToArray());
        var reset = new SurfaceResetPlan(scope);
        foreach (var group in reset.Groups) group.Selected = group.LabelKey == "Settings.Capsule.Content";
        var restored = reset.GetConfirmedSettings()!.TaskbarExperience;
        Assert.AreEqual(100, restored.CapsuleArtworkScalePercent);
        Assert.IsFalse(restored.CapsuleArtworkStatic || restored.CapsuleLyricsItalic);
        CollectionAssert.AreEqual(saved.RestComponentOrder!.ToArray(), restored.RestComponentOrder!.ToArray());
    }
}
