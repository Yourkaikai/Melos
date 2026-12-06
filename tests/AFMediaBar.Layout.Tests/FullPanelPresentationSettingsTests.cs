using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Text.Json;

namespace AFMediaBar.Layout.Tests;

[TestClass]
[DoNotParallelize]
public sealed class FullPanelPresentationSettingsTests
{
    [TestMethod]
    public void ExistingSettingsWithoutPresentationKeepTheCurrentAppearance()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("{}");
        Assert.IsNotNull(settings);
        Assert.AreEqual(FullPanelPresentationSettings.Default, settings.FullPanelPresentation);
        Assert.AreEqual(34, settings.FullPanelPresentation.CoverRevolutionSeconds);
        Assert.AreEqual(100, settings.FullPanelPresentation.MotionIntensityPercent);
        Assert.IsFalse(settings.FullPanelPresentation.Compact);
        Assert.IsFalse(settings.FullPanelPresentation.StayOpen);
        Assert.IsFalse(settings.FullPanelPresentation.UseFocusPalette);
        Assert.IsTrue(settings.FullPanelPresentation.LyricsVisible);
    }

    [TestMethod]
    public void OlderPresentationObjectWithMissingFieldsUsesDefaults()
    {
        var settings = JsonSerializer.Deserialize<FullPanelPresentationSettings>("{\"Compact\":true}");
        Assert.IsTrue(settings.Compact);
        Assert.AreEqual(34, settings.CoverRevolutionSeconds);
        Assert.AreEqual(100, settings.MotionIntensityPercent);
        Assert.IsTrue(settings.LyricsVisible);
        Assert.IsFalse(settings.UseFocusPalette);
    }

    [TestMethod]
    public void InvalidCurrentAndLegacySettingsValuesAreNormalized()
    {
        Assert.AreEqual(12, (new FullPanelPresentationSettings { CoverRevolutionSeconds = 0 }).Normalize().CoverRevolutionSeconds);
        Assert.AreEqual(60, (new FullPanelPresentationSettings { CoverRevolutionSeconds = 900 }).Normalize().CoverRevolutionSeconds);
        Assert.AreEqual(34, (new FullPanelPresentationSettings { CoverRevolutionSeconds = double.NaN }).Normalize().CoverRevolutionSeconds);
        Assert.AreEqual(34, (new FullPanelPresentationSettings { CoverRevolutionSeconds = double.PositiveInfinity }).Normalize().CoverRevolutionSeconds);
        Assert.AreEqual(30, (new FullPanelPresentationSettings { MotionIntensityPercent = 34 }).Normalize().MotionIntensityPercent);
        Assert.AreEqual(100, (new FullPanelPresentationSettings { MotionIntensityPercent = int.MaxValue }).Normalize().MotionIntensityPercent);
        Assert.AreEqual(0, (new FullPanelPresentationSettings { MotionIntensityPercent = int.MinValue }).Normalize().MotionIntensityPercent);
        Assert.AreEqual(PanelMelodyStyle.Auto, (new FullPanelPresentationSettings { MelodyStyle = (PanelMelodyStyle)99 }).Normalize().MelodyStyle);
        Assert.AreEqual(PanelMelodyStyle.Auto, (new FullPanelPresentationSettings { MelodyStyle = (PanelMelodyStyle)2 }).Normalize().MelodyStyle);
        Assert.AreEqual(PanelMelodyStyle.FrostedCadence, (new FullPanelPresentationSettings { MelodyStyle = PanelMelodyStyle.FrostedCadence }).Normalize().MelodyStyle);
    }

    [TestMethod]
    public void PersonalPreferencesCannotReenableSystemReducedMotion()
    {
        var reduced = MotionPolicy.Resolve(clientAreaAnimation: true, highContrast: true, lowPerformance: false);
        var result = FullPanelPresentationPolicy.ResolveMotion(reduced, FullPanelPresentationSettings.Default);
        Assert.IsFalse(result.UseContinuousMotion);
        Assert.IsFalse(result.UseDecorativeEffects);
        Assert.AreEqual(MotionMode.Reduced, result.Mode);

        var instant = MotionPolicy.Resolve(clientAreaAnimation: false, highContrast: false, lowPerformance: false);
        result = FullPanelPresentationPolicy.ResolveMotion(instant, FullPanelPresentationSettings.Default);
        Assert.IsFalse(result.UseTransitions);
        Assert.IsFalse(result.UseContinuousMotion);
    }

    [TestMethod]
    public void ZeroIntensityDisablesTransitionsAndLowIntensityRemovesLoops()
    {
        var full = MotionPolicy.Resolve(clientAreaAnimation: true, highContrast: false, lowPerformance: false);
        var instant = FullPanelPresentationPolicy.ResolveMotion(full, new FullPanelPresentationSettings { MotionIntensityPercent = 0 });
        Assert.IsFalse(instant.UseTransitions);
        Assert.AreEqual(TimeSpan.Zero, instant.PanelDuration);
        var gentle = FullPanelPresentationPolicy.ResolveMotion(full, new FullPanelPresentationSettings { MotionIntensityPercent = 20 });
        Assert.IsTrue(gentle.UseTransitions);
        Assert.IsFalse(gentle.UseContinuousMotion);
        Assert.IsFalse(gentle.UseDecorativeEffects);
    }

    [TestMethod]
    public void CloneAndResetDefaultsRetainTheWholePresentationChoice()
    {
        var original = SettingsManager.Current.Clone();
        var savedDefaults = SettingsManager.UserDefaults;
        try
        {
            var preference = new FullPanelPresentationSettings
            { CoverRevolutionSeconds = 38, MotionIntensityPercent = 60, Compact = true, StayOpen = true, LyricsVisible = false };
            var configured = new AppSettings { FullPanelPresentation = preference };
            Assert.AreEqual(preference, configured.Clone().FullPanelPresentation);
            Assert.AreEqual(preference, configured.Normalize().FullPanelPresentation);
            SettingsManager.SetUserDefaults(configured);
            SettingsManager.Replace(new AppSettings());
            SettingsManager.ResetDisplayModes();
            Assert.AreEqual(preference, SettingsManager.Current.FullPanelPresentation);
        }
        finally
        {
            SettingsManager.SetUserDefaults(savedDefaults);
            SettingsManager.Replace(original);
        }
    }

    [TestMethod]
    public void PreferencesPersistThroughAnActualSaveAndRestart()
    {
        string directory = Path.Combine(Path.GetTempPath(), "AFMediaBarTests", Guid.NewGuid().ToString("N"));
        var original = SettingsManager.Current.Clone();
        var preference = new FullPanelPresentationSettings
        { CoverRevolutionSeconds = 44, MotionIntensityPercent = 50, Compact = true, StayOpen = true, LyricsVisible = false, UseFocusPalette = true };
        try
        {
            using (var writer = new SettingsPersistenceService(directory))
            {
                writer.Initialize();
                SettingsManager.SetFullPanelPresentationSettings(preference);
                writer.Flush();
            }
            SettingsManager.Replace(new AppSettings());
            using (var reader = new SettingsPersistenceService(directory))
            {
                reader.Initialize();
                Assert.AreEqual(preference, SettingsManager.Current.FullPanelPresentation);
            }
        }
        finally
        {
            SettingsManager.Replace(original);
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
