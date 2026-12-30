using System.Windows;
using System.Windows.Controls;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mode = AFMediaBar.Classes.Settings.ApplicationBackdropMode;

namespace AFMediaBar.Layout.Tests;

public sealed partial class SettingsPersistenceServiceTests
{
    [TestMethod]
    [DataRow("Acrylic", Mode.Acrylic, 55)]
    [DataRow("Acrylic", Mode.Acrylic, 75)]
    [DataRow("Mica", Mode.Mica, 30)]
    [DataRow("MicaAlt", Mode.MicaAlt, 100)]
    [DataRow("FluentSolid", Mode.FluentSolid, 45)]
    [DataRow("Broken", Mode.FluentSolid, 65)]
    public void Bug328_StoredMaterialsAndTintSurviveReloadAndOnlyFactoryResetChoosesSolid(
        string stored, Mode expected, int percent)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "settings.json"), $$"""
            {
              "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}},
              "settings": {
                "appearance": {
                  "backdropMode": "{{stored}}",
                  "backdropTintOpacityPercent": {{percent}}
                }
              }
            }
            """);
        using (var service = new SettingsPersistenceService(_directory))
        {
            service.Initialize();
            Assert.AreEqual(expected, SettingsManager.Current.Appearance.BackdropMode);
            SettingsManager.Current.LyricsEnabled = !SettingsManager.Current.LyricsEnabled;
            service.Flush();
        }
        using var reader = new SettingsPersistenceService(_directory);
        reader.Initialize();
        Assert.AreEqual(expected, SettingsManager.Current.Appearance.BackdropMode);
        Assert.AreEqual(percent, SettingsManager.Current.Appearance.ResolveBackdropTintOpacityPercent());
        SettingsManager.ResetAll();
        Assert.AreEqual(Mode.FluentSolid, SettingsManager.Current.Appearance.BackdropMode);
    }
}

/// <summary>设置窗口实际材质、降级说明及浓度定位。 / Applied settings backdrop, fallback notices and tint search.</summary>
[TestClass, DoNotParallelize]
public sealed class SettingsBackdropTests
{
    private const string Backdrop = "Appearance.Row.Backdrop.Title";
    private const string Tint = "Appearance.Row.BackdropTint.Title";
    private static readonly LocalizationLanguage[] Languages =
        [LocalizationLanguage.SimplifiedChinese, LocalizationLanguage.TraditionalChinese, LocalizationLanguage.English];

    [TestMethod]
    [DataRow(17763, Mode.MicaAlt, Mode.Acrylic, true, "UsingAcrylic")]
    [DataRow(19045, Mode.Mica, Mode.Acrylic, true, "UsingAcrylic")]
    [DataRow(19045, Mode.Acrylic, Mode.Acrylic, true, null)]
    [DataRow(22000, Mode.MicaAlt, Mode.Mica, false, "UsingMica")]
    [DataRow(22620, Mode.Acrylic, Mode.Acrylic, true, null)]
    [DataRow(22621, Mode.Acrylic, Mode.Acrylic, false, null)]
    [DataRow(22631, Mode.Mica, Mode.Mica, false, null)]
    [DataRow(22631, Mode.MicaAlt, Mode.MicaAlt, false, null)]
    public void Bug328_OnlyLegacyAcrylicUsesConcentration(int build, Mode choice, Mode expected, bool tint, string? reason)
    {
        var state = WindowBackdropPolicy.ResolveSettings(choice, build, false, false, true, true, true);
        Assert.AreEqual(expected, state.Mode);
        Assert.AreEqual(tint, state.UsesLegacyTint);
        Assert.AreEqual(tint ? 0.84 : 0.76, state.CanvasOpacity);
        Assert.AreEqual(reason == null ? null : "Appearance.Backdrop." + reason, state.NoticeKey);
        foreach (bool dark in new[] { false, true })
        {
            Assert.AreEqual(77, WindowBackdropPolicy.ResolveLegacyTint(dark, 30) >>> 24);
            Assert.AreEqual(140, WindowBackdropPolicy.ResolveLegacyTint(dark, 55) >>> 24);
            Assert.AreEqual(255, WindowBackdropPolicy.ResolveLegacyTint(dark, 100) >>> 24);
        }
    }

    [TestMethod]
    public void Bug328_SolidAndRestrictedSurfacesAreOpaqueWithSpecificLocalizedReasons()
    {
        Assert.AreEqual(Mode.FluentSolid, AppearanceSettings.Default.BackdropMode);
        Assert.AreEqual(default(SettingsBackdrop),
            WindowBackdropPolicy.ResolveSettings(Mode.FluentSolid, 22631, true, true, false, false, false));
        foreach (var (state, key) in new[]
        {
            (WindowBackdropPolicy.ResolveSettings(Mode.Acrylic, 19045, true, true, false, false, false), "HighContrast"),
            (WindowBackdropPolicy.ResolveSettings(Mode.Mica, 22631, false, true, false, false, false), "BatterySaver"),
            (WindowBackdropPolicy.ResolveSettings(Mode.Mica, 22631, false, false, false, false, false), "NoAnimations"),
            (WindowBackdropPolicy.ResolveSettings(Mode.Mica, 22631, false, false, true, false, false), "Performance"),
            (WindowBackdropPolicy.ResolveSettings(Mode.Acrylic, 19045, false, false, true, true, false), "NoTransparency"),
            (SettingsBackdrop.Solid("Appearance.Backdrop.Unavailable"), "Unavailable"),
        })
        {
            Assert.AreEqual(Mode.FluentSolid, state.Mode);
            Assert.AreEqual(1d, state.CanvasOpacity);
            Assert.IsFalse(state.UsesLegacyTint);
            string reason = "Appearance.Backdrop." + key;
            Assert.AreEqual(reason, state.NoticeKey);
            foreach (var language in Languages)
            {
                var text = Translations.Get(reason, language);
                Assert.IsFalse(string.IsNullOrWhiteSpace(text));
                Assert.AreNotEqual(reason, text);
            }
        }
    }

    [STATestMethod]
    public void Bug328_HiddenTintSearchExplainsAtThePickerWithoutSelectingAnything()
    {
        foreach (var language in Languages)
        {
            var entries = SettingsSearchIndex.Build(language);
            foreach (var typed in Languages)
            foreach (var key in new[] { Backdrop, Tint })
                Assert.AreEqual(key, SettingsSearchPolicy.Search(Translations.Get(key, typed), entries).First().TargetKey);
            foreach (var alias in new[] { "浓度", "濃度", "backdrop tint" })
                Assert.AreEqual(Tint, SettingsSearchPolicy.Search(alias, entries).First().TargetKey);
        }

        var picker = new ComboBox { ItemsSource = Enum.GetValues<Mode>(), SelectedItem = Mode.Mica };
        var row = new SettingsRow { Title = Translations.Get(Backdrop), Content = picker };
        var slider = new Slider { Maximum = 100, Value = 65 };
        var tint = new SettingsRow { Title = Translations.Get(Tint), Content = slider, Visibility = Visibility.Collapsed };
        var group = new SettingsGroup { Content = new StackPanel { Children = { row, tint } } };
        group.Measure(new Size(440, 460));
        group.Arrange(new Rect(0, 0, 440, 460));
        var hit = SettingsSearchIndex.FindTarget(Tint)!.Value;
        var hidden = SettingsSearchLocator.Locate(group, hit);
        Assert.AreSame(row, hidden.Anchor);
        Assert.AreSame(picker, hidden.Focus);
        Assert.AreEqual(Translations.Get("Appearance.BackdropTint.Hint"), hidden.Notice);
        Assert.IsFalse(hidden.FollowAfterActivation);
        Assert.AreEqual(Mode.Mica, picker.SelectedItem);
        Assert.IsFalse(picker.IsDropDownOpen);
        Assert.AreEqual(Visibility.Collapsed, tint.Visibility);

        tint.Visibility = Visibility.Visible;
        var shown = SettingsSearchLocator.Locate(group, hit);
        Assert.AreSame(slider, shown.Focus);
        Assert.IsNull(shown.Notice);
        Assert.AreEqual(65d, slider.Value);
    }
}
