using AFMediaBar.Views.Windows;
using System.Windows;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Text.Json;

namespace AFMediaBar.Layout.Tests;

[TestClass]
[DoNotParallelize]
public sealed class FullPanelPresentationSettingsTests
{
    [TestMethod]
    public void CardLyricColorIsOptionalNormalizedAndResetWithPanelColorsOnly()
    {
        Assert.IsNull(JsonSerializer.Deserialize<FullPanelPresentationSettings>("{}").Normalize().CardLyricColor);
        Assert.IsNull(new FullPanelPresentationSettings { CardLyricColor = "bad" }.Normalize().CardLyricColor);
        var custom = new FullPanelPresentationSettings { CardLyricColor = "80ffaa22" }.Normalize();
        var saved = JsonSerializer.Deserialize<FullPanelPresentationSettings>(JsonSerializer.Serialize(custom));
        Assert.AreEqual("#FFAA22", saved.CardLyricColor);
        var original = SettingsManager.Current;
        var defaults = SettingsManager.UserDefaults;
        try
        {
            SettingsManager.SetUserDefaults(null);
            SettingsManager.Current = new AppSettings { FullPanelPresentation = saved };
            var plan = new SurfaceResetPlan(SettingsResetScope.FullPanel);
            Assert.AreEqual("Settings.Reset.PanelColor", plan.Groups.Single().LabelKey);
            Assert.IsNull(plan.GetConfirmedSettings()!.FullPanelPresentation.CardLyricColor);
            SettingsManager.ResetLyrics();
            Assert.AreEqual("#FFAA22", SettingsManager.Current.FullPanelPresentation.CardLyricColor);
            SettingsManager.ResetFullPanel();
            Assert.IsNull(SettingsManager.Current.FullPanelPresentation.CardLyricColor);
        }
        finally
        {
            SettingsManager.SetUserDefaults(defaults);
            SettingsManager.Current = original;
        }
    }

    [TestMethod]
    public void TranslationShortcutFollowsWholeDocumentEvenWhenCurrentLineHasNoSecondRow()
    {
        static bool Available(string? translation, string? romanization = null) =>
            TaskbarFullPanelWindow.HasSecondaryLyrics(new AFMediaBar.Classes.Models.LyricDocument(
                [new(0, 1, "Intro"), new(1, 2, "月") { Translation = translation, Romanization = romanization }],
                AFMediaBar.Classes.Models.LyricsSyncType.LineSynced, "lrc"));
        Assert.IsFalse(TaskbarFullPanelWindow.HasSecondaryLyrics(null));
        Assert.IsFalse(Available(" "));
        Assert.IsFalse(Available("月"));
        Assert.IsTrue(Available("Moon"));
        Assert.IsTrue(Available(null, "tsuki"));
    }

    [STATestMethod]
    public void Bug504_OpeningClipIncludesLyricsAndControlsFromTheFirstFrame()
    {
        var previous = SettingsManager.Current.FullPanelPresentation;
        try
        {
            SettingsManager.Current.FullPanelPresentation = FullPanelPresentationSettings.Default with { HideArtwork = true };
            var type = typeof(TaskbarFullPanelWindow);
            var panel = (TaskbarFullPanelWindow)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
            typeof(FrameworkElement).GetConstructor(Type.EmptyTypes)!.Invoke(panel, null);
            panel.PanelStack = new System.Windows.Controls.StackPanel();
            panel.PanelStack.Measure(new Size(476, 240));
            panel.PanelStack.Arrange(new Rect(0, 0, 476, 240));
            panel.MediaTextPanel = new();
            panel.PanoramicCaption = new();
            panel.CantileverDockHost = new();
            panel.TimelineAvailable = new();
            panel.LyricTheaterRoot = new();
            panel.PanelMoreButton = new();
            panel.PanelFocusButton = new();
            panel.PanelTranslationButton = new();

            var motion = MotionPolicy.Resolve(clientAreaAnimation: true, highContrast: false, lowPerformance: false);
            var reveal = type.GetMethod("RevealPanel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            void Reveal(bool opening) => reveal.Invoke(panel, [opening, motion, TimeSpan.FromMilliseconds(482)]);
            Reveal(true);
            Assert.IsNotNull(panel.PanelStack.Clip);
            Assert.IsFalse(panel.LyricTheaterRoot.HasAnimatedProperties);
            Assert.IsFalse(panel.CantileverDockHost.HasAnimatedProperties);
            Assert.IsFalse(panel.PanoramicCaption.HasAnimatedProperties);
            Assert.IsTrue(panel.PanelMoreButton.HasAnimatedProperties);
            Assert.IsTrue(panel.PanelFocusButton.HasAnimatedProperties);
            Reveal(false);
            Assert.IsTrue(panel.LyricTheaterRoot.HasAnimatedProperties);
            Reveal(true);
            Assert.IsTrue(panel.CantileverDockHost.HasAnimatedProperties);
        }
        finally
        {
            SettingsManager.Current.FullPanelPresentation = previous;
        }
    }

    [TestMethod]
    public void Bug451_PreferencesAlignPaintedEdgesAcrossTaskbarSidesAndFractionalDpi()
    {
        var work = new Rect(0, 0, 1200, 900);
        foreach (double scale in new[] { 1, 1.25, 1.5, 1.75, 2, 2.25 })
        foreach (bool left in new[] { false, true })
        foreach (bool top in new[] { false, true })
        {
            var card = new Rect(left ? 12 : 552, top ? 12 : 660, 636, 224);
            var inset = FullPanelPreferencesWindow.ResolveShadowInsets(scale, scale);
            var face = FullPanelPreferencesWindow.ResolveSheetBounds(work, card,
                new Size(396 - inset.Left - inset.Right, 620));
            var window = FullPanelPreferencesWindow.ResolveDockedPixels(face, inset, !top, -2160, -320, scale, scale);
            Assert.IsTrue(work.Contains(face));
            Assert.AreEqual(12, left ? face.Left - card.Right : card.Left - face.Right, 0.001);
            double edge = top ? window.Y + inset.Top * scale : window.Y + window.H - inset.Bottom * scale;
            Assert.AreEqual(Math.Round((top ? card.Top : card.Bottom) * scale) - 320, edge, 0.001);
            Assert.AreEqual(Math.Round(inset.Top * scale), inset.Top * scale, 0.001);
        }
    }

    [TestMethod]
    public void Bug451_NarrowWorkAreaPlacesSettingsAboveOrBelowRatherThanOverTheCard()
    {
        var work = new Rect(0, 0, 800, 720);
        foreach (var card in new[] { new Rect(24, 465, 636, 224), new Rect(24, 12, 636, 224) })
        {
            var sheet = FullPanelPreferencesWindow.ResolveSheetBounds(work, card, new Size(376, 620));
            Assert.IsTrue(work.Contains(sheet));
            Assert.IsFalse(card.IntersectsWith(sheet));
            Assert.AreEqual(card.Right, sheet.Right);
            Assert.AreEqual(12, card.Top > sheet.Top ? card.Top - sheet.Bottom : sheet.Top - card.Bottom, 0.001);
        }
    }

    [TestMethod]
    public void Bug145_AudioAndTransportOccupyIndependentSectionsInEveryLayout()
    {
        foreach (var lyrics in new[] { true, false })
        foreach (var square in new[] { true, false })
        foreach (var hide in new[] { true, false })
        foreach (var compact in new[] { true, false })
        for (int mask = 1; mask < 8; mask++)
        {
            var sections = new TaskbarFullPanelSettings((mask & 1) != 0, (mask & 2) != 0, (mask & 4) != 0, false);
            var preferences = FullPanelPresentationSettings.Default with
            {
                LyricsVisible = lyrics, SquareSleeve = square, HideArtwork = hide, Compact = compact
            };
            var card = FullPanelContentLayout.Resolve(sections, preferences);
            Assert.AreEqual(sections.MediaInfoVisible && !hide, card.Cover);
            Assert.AreEqual(sections.MediaControlsVisible, card.Transport);
            Assert.AreEqual(sections.AudioControlsVisible, card.Audio);
            Assert.AreEqual(sections.MediaControlsVisible || sections.AudioControlsVisible, card.Dock);
            Assert.AreEqual(lyrics, card.Lyrics);
            Assert.IsTrue(card.Lyrics || card.Cover || card.Caption);
            if (lyrics)
            {
                Assert.AreEqual(PanelLayoutChoice.Lyrics, card.Choice);
                Assert.IsFalse(card.Caption);
                Assert.IsTrue(card.Height >= 214);
                Assert.IsTrue(!card.Cover || card.Width >= 568);
            }
            else if (!card.Transport)
            {
                Assert.AreEqual(PanelLayoutChoice.Custom, card.Choice);
                Assert.IsTrue(card.Caption);
                Assert.IsTrue(card.Width <= 476 && card.Height <= 132);
            }
        }
    }

    [TestMethod]
    public void Bug145_TrackNameFallsBackWhenBothArtworkAndLyricsAreUnavailable()
    {
        var sections = new TaskbarFullPanelSettings(false, true, false, false);
        var card = FullPanelContentLayout.Resolve(sections, FullPanelPresentationSettings.Default);
        Assert.IsTrue(card.ShowTrackHeader(false));
        Assert.IsFalse(card.ShowTrackHeader(true));
        var covered = FullPanelContentLayout.Resolve(TaskbarFullPanelSettings.Full, FullPanelPresentationSettings.Default);
        Assert.IsFalse(covered.ShowTrackHeader(false));
        var text = FullPanelContentLayout.Resolve(TaskbarFullPanelSettings.Full,
            FullPanelPresentationSettings.Default with { HideArtwork = true });
        Assert.IsTrue(text.ShowTrackHeader(true));
    }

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
            Assert.AreEqual(FullPanelPresentationSettings.Default, SettingsManager.Current.FullPanelPresentation);
            SettingsManager.ResetFullPanel();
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
