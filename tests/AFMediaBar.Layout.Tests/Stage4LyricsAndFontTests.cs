using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.ViewModels.Pages;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// Stage 4 歌词与字体体验测试：按播放器默认歌词校准、专注模式双语与字体载荷、外观页字体同步开关。
/// Stage 4 tests for per-player default lyric timing offsets, Focus Mode bilingual/font payload resolution, and the Appearance font-sync toggle.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class Stage4LyricsAndFontTests
{
    private string _directory = string.Empty;

    [TestInitialize]
    public void SetUp()
    {
        _directory = Path.Combine(Path.GetTempPath(), "AFMediaBarTests", Guid.NewGuid().ToString("N"));
        SettingsManager.SetUserDefaults(null);
        SettingsManager.ResetAll();
    }

    [TestCleanup]
    public void TearDown()
    {
        SettingsManager.SetUserDefaults(null);
        SettingsManager.ResetAll();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    [TestMethod]
    public void PlayerKeyNormalizationIsStableAcrossPathsCasesAndKnownAliases()
    {
        Assert.AreEqual("qqmusic", LyricTimingPolicy.CreatePlayerKey("QQMusic.exe"));
        Assert.AreEqual("qqmusic", LyricTimingPolicy.CreatePlayerKey(@"C:\Program Files\Tencent\QQMusic\qqmusic.exe"));
        Assert.AreEqual("qqmusic", LyricTimingPolicy.CreatePlayerKey("Tencent.QQMusic"));

        Assert.AreEqual("netease", LyricTimingPolicy.CreatePlayerKey("cloudmusic.exe"));
        Assert.AreEqual("netease", LyricTimingPolicy.CreatePlayerKey("CLOUDMUSIC"));

        Assert.AreEqual("spotify", LyricTimingPolicy.CreatePlayerKey("Spotify.exe"));
        Assert.AreEqual("spotify", LyricTimingPolicy.CreatePlayerKey("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"));
        Assert.AreEqual("spotify", LyricTimingPolicy.CreatePlayerKey("open.spotify.com"));

        Assert.AreEqual("applemusic", LyricTimingPolicy.CreatePlayerKey("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App"));
        Assert.AreEqual("musicplayer2", LyricTimingPolicy.CreatePlayerKey(@"D:\Audio\MusicPlayer2\MusicPlayer2.exe"));
        Assert.AreEqual("musicplayer2", LyricTimingPolicy.CreatePlayerKey("MUSICPLAYER2.EXE"));
        Assert.AreEqual("somevendor.customplayer", LyricTimingPolicy.CreatePlayerKey("SomeVendor.CustomPlayer_8wekyb3d8bbwe!App"));
        Assert.AreEqual("microsoft.zunemusic", LyricTimingPolicy.CreatePlayerKey("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic"));
        Assert.AreEqual("msedge", LyricTimingPolicy.CreatePlayerKey("MicrosoftEdge.exe"));

        Assert.AreEqual("custom player", LyricTimingPolicy.CreatePlayerKey("   ", "Custom Player"));
        Assert.IsNull(LyricTimingPolicy.CreatePlayerKey(" ", " "));
        Assert.IsNull(LyricTimingPolicy.CreatePlayerKey(null, null));
    }

    [TestMethod]
    public void PlayerDefaultAppliesToNewTracksAndTrackDeltaOverridesEvenToZero()
    {
        const string trackA = "QQMusic:songA";
        const string trackB = "QQMusic:songB";
        const string trackOther = "Netease:songC";
        const string qqSource = "QQMusic.exe";
        const string neteaseSource = "cloudmusic.exe";
        var qqKey = LyricTimingPolicy.CreatePlayerKey(qqSource);

        // Tune song A to +0.4s, then promote it to QQ Music default.
        Assert.AreEqual(4, LyricTimingPolicy.ApplyTrackEffectiveOffset(trackA, qqKey, 4));
        Assert.AreEqual(4, SettingsManager.GetLyricTimingOffset(trackA));
        Assert.AreEqual(4, LyricTimingPolicy.SaveAsPlayerDefault(trackA, qqKey, 4));
        Assert.AreEqual(0, SettingsManager.GetLyricTimingOffset(trackA));
        Assert.AreEqual(4, SettingsManager.GetPlayerLyricTimingOffset(qqKey));
        Assert.AreEqual(4, LyricTimingPolicy.ResolveEffectiveOffsetTenths(trackA, qqSource));

        // Next track on QQ Music inherits +0.4s; another player remains unaffected at 0.0s.
        Assert.AreEqual(4, LyricTimingPolicy.ResolveEffectiveOffsetTenths(trackB, qqSource));
        Assert.AreEqual(0, LyricTimingPolicy.ResolveEffectiveOffsetTenths(trackOther, neteaseSource));

        // Adjusting song B to 0.0s while player default is +0.4s stores a -4 delta so 0.0s sticks.
        Assert.AreEqual(0, LyricTimingPolicy.ApplyTrackEffectiveOffset(trackB, qqKey, 0));
        Assert.AreEqual(-4, SettingsManager.GetLyricTimingOffset(trackB));
        Assert.AreEqual(0, LyricTimingPolicy.ResolveEffectiveOffsetTenths(trackB, qqSource));

        // Adjusting song B to +0.2s stores -2 delta.
        Assert.AreEqual(2, LyricTimingPolicy.ApplyTrackEffectiveOffset(trackB, qqKey, 2));
        Assert.AreEqual(-2, SettingsManager.GetLyricTimingOffset(trackB));
        Assert.AreEqual(2, LyricTimingPolicy.ResolveEffectiveOffsetTenths(trackB, qqSource));

        // Persistence round-trip preserves both per-player default and per-track delta.
        Directory.CreateDirectory(_directory);
        using (var persistence = new SettingsPersistenceService(_directory))
        {
            persistence.Initialize();
            LyricTimingPolicy.SaveAsPlayerDefault(trackA, qqKey, 4);
            LyricTimingPolicy.ApplyTrackEffectiveOffset(trackB, qqKey, 0);
            persistence.Flush();
        }

        SettingsManager.ResetAll();
        using (var reloaded = new SettingsPersistenceService(_directory))
        {
            reloaded.Initialize();
            Assert.AreEqual(4, LyricTimingPolicy.ResolveEffectiveOffsetTenths(trackA, qqSource));
            Assert.AreEqual(0, LyricTimingPolicy.ResolveEffectiveOffsetTenths(trackB, qqSource));
        }
    }

    [TestMethod]
    public void EffectiveOffsetRespectsClampBounds()
    {
        Assert.AreEqual(LyricTimingAdjustment.MaximumTenths, LyricTimingPolicy.ResolveEffectiveOffsetTenths(80, 60));
        Assert.AreEqual(LyricTimingAdjustment.MinimumTenths, LyricTimingPolicy.ResolveEffectiveOffsetTenths(-80, -60));
        Assert.AreEqual(0, LyricTimingPolicy.ResolveEffectiveOffsetTenths(-40, 40));

        const string track = "Spotify:track1";
        var spotifyKey = LyricTimingPolicy.CreatePlayerKey("Spotify.exe");
        LyricTimingPolicy.SaveAsPlayerDefault(track, spotifyKey, 50);
        Assert.AreEqual(LyricTimingAdjustment.MaximumTenths, LyricTimingPolicy.ApplyTrackEffectiveOffset(track, spotifyKey, 150));
        Assert.AreEqual(LyricTimingAdjustment.MaximumTenths, LyricTimingPolicy.ResolveEffectiveOffsetTenths(track, "Spotify.exe"));
    }

    [TestMethod]
    public void ResetAndClearPlayerDefaultFollowZeroSurpriseSemantics()
    {
        const string track = "QQMusic:songReset";
        var qqKey = LyricTimingPolicy.CreatePlayerKey("QQMusic.exe");

        LyricTimingPolicy.SaveAsPlayerDefault(track, qqKey, 5);
        LyricTimingPolicy.ApplyTrackEffectiveOffset(track, qqKey, 3);
        Assert.AreEqual(-2, SettingsManager.GetLyricTimingOffset(track));
        Assert.AreEqual(3, LyricTimingPolicy.ResolveEffectiveOffsetTenths(track, "QQMusic.exe"));

        // First reset clears the track delta and returns to the player default (+0.5s).
        Assert.AreEqual(5, LyricTimingPolicy.ResetTrackOrPlayerOffset(track, qqKey));
        Assert.AreEqual(0, SettingsManager.GetLyricTimingOffset(track));
        Assert.AreEqual(5, SettingsManager.GetPlayerLyricTimingOffset(qqKey));

        // Second reset (already matching non-zero player default) clears player default to 0.0s.
        Assert.AreEqual(0, LyricTimingPolicy.ResetTrackOrPlayerOffset(track, qqKey));
        Assert.AreEqual(0, SettingsManager.GetPlayerLyricTimingOffset(qqKey));

        // Clearing player default on a track that explicitly cancelled it back to 0.0s keeps 0.0s instead of inverting to -0.5s.
        LyricTimingPolicy.SaveAsPlayerDefault(null, qqKey, 5);
        Assert.AreEqual(0, LyricTimingPolicy.ApplyTrackEffectiveOffset(track, qqKey, 0));
        Assert.AreEqual(0, LyricTimingPolicy.ClearPlayerDefault(track, qqKey));
        Assert.AreEqual(0, SettingsManager.GetLyricTimingOffset(track));
        Assert.AreEqual(0, SettingsManager.GetPlayerLyricTimingOffset(qqKey));
    }

    [TestMethod]
    public void FocusBilingualToggleAndPresentationPayloadReflectSettings()
    {
        Assert.IsFalse(SettingsManager.Current.FullPanelPresentation.FocusBilingualEnabled);
        var initial = FocusLyricsWindow.BuildPresentationPayload(SettingsManager.Current);
        Assert.IsFalse(initial.BilingualEnabled);
        Assert.AreEqual(string.Empty, initial.FontFamilyCss);
        Assert.IsFalse(string.IsNullOrWhiteSpace(initial.BilingualGlyph));
        Assert.IsFalse(string.IsNullOrWhiteSpace(initial.BilingualLabel));
        Assert.IsFalse(string.IsNullOrWhiteSpace(initial.BilingualTooltip));

        Assert.IsTrue(FocusLyricsWindow.ToggleBilingualSetting());
        Assert.IsTrue(SettingsManager.Current.FullPanelPresentation.FocusBilingualEnabled);

        SettingsManager.SetAppearanceSettings(AppearanceSettings.Default with
        {
            LatinFont = LatinFontPreset.Consolas,
            CjkFont = CjkFontPreset.KaiTi,
            ApplyFontsToPlayerAndLyrics = true
        });
        var customSynced = FocusLyricsWindow.BuildPresentationPayload(SettingsManager.Current);
        Assert.IsTrue(customSynced.BilingualEnabled);
        StringAssert.Contains(customSynced.FontFamilyCss, "Consolas");
        StringAssert.Contains(customSynced.FontFamilyCss, "KaiTi");
        StringAssert.Contains(customSynced.FontFamilyCss, "Inter");
        StringAssert.Contains(customSynced.FontFamilyCss, "Noto Sans SC");

        SettingsManager.SetAppearanceSettings(SettingsManager.Current.Appearance with
        {
            ApplyFontsToPlayerAndLyrics = false
        });
        var syncDisabled = FocusLyricsWindow.BuildPresentationPayload(SettingsManager.Current);
        Assert.AreEqual(string.Empty, syncDisabled.FontFamilyCss);

        Assert.IsFalse(FocusLyricsWindow.ToggleBilingualSetting());
        Assert.IsFalse(SettingsManager.Current.FullPanelPresentation.FocusBilingualEnabled);
    }

    [TestMethod]
    [DataRow("你好", "nei5 hou2", "nei hou", "nei hou")]
    [DataRow("你好", "nei5 hou2", null, "nei5 hou2")]
    [DataRow("你好", "你好 2026", "nei hou", "你好 2026")]
    [DataRow("你好", "Hello there", "nei5 hou2", "Hello there")]
    [DataRow("你好", "Model3 v2", "nei hou", "Model3 v2")]
    [DataRow("你好", "nei5 hou2", "hello", "nei5 hou2")]
    [DataRow("こんにちは", "nei5 hou2", "nei hou", "nei5 hou2")]
    public void Bug1372_FocusKeepsTranslationsAndSingleSourceReadings(
        string text, string translation, string? romanization, string expected)
    {
        var line = new LyricLine(1, 3, text) { Translation = translation, Romanization = romanization };
        Assert.AreEqual(expected, FocusLyricsWindow.ResolveFocusLineTranslation(line));
        Assert.AreEqual(translation, line.Translation);
    }

    [TestMethod]
    public void FocusLineTranslationFiltersBlankAndDuplicateTranslations()
    {
        var translated = new LyricLine(0, 3, "You are my everything") { Translation = "  你是我的一切  " };
        Assert.AreEqual("你是我的一切", FocusLyricsWindow.ResolveFocusLineTranslation(translated));

        var romanizedOnly = new LyricLine(0, 3, "君は私のすべて") { Romanization = "kimi wa watashi no subete" };
        Assert.AreEqual("kimi wa watashi no subete", FocusLyricsWindow.ResolveFocusLineTranslation(romanizedOnly));

        var duplicate = new LyricLine(0, 3, "Hello world") { Translation = "Hello world" };
        Assert.IsNull(FocusLyricsWindow.ResolveFocusLineTranslation(duplicate));

        var blank = new LyricLine(0, 3, "Instrumental") { Translation = "   " };
        Assert.IsNull(FocusLyricsWindow.ResolveFocusLineTranslation(blank));
        Assert.IsNull(FocusLyricsWindow.ResolveFocusLineTranslation(null));
    }

    [TestMethod]
    public void CustomPlayerFontRoundTripsWithoutChangingInterfaceOrPresets()
    {
        Directory.CreateDirectory(_directory);
        using var localization = new LocalizationService();
        using (var writer = new SettingsPersistenceService(_directory))
        {
            writer.Initialize();
            var vm = new AppearanceViewModel(localization);
            var choices = vm.PlayerFontChoices.ToArray();
            Assert.AreEqual(string.Empty, choices[0].Key);
            Assert.IsTrue(choices.Any(p => p.Key == "Georgia"));
            vm.LatinFont = LatinFontPreset.Consolas;
            var ui = SettingsManager.Current.Appearance.ResolveFontFamilySource("Microsoft YaHei UI");
            vm.CustomPlayerFont = "Georgia";
            vm.MediaFontSizePercent = 300;
            vm.FontWeight = 500;
            var current = SettingsManager.Current.Appearance;
            Assert.AreEqual(ui, current.ResolveFontFamilySource("Microsoft YaHei UI"));
            StringAssert.StartsWith(current.ResolvePlayerFontFamilySource("Microsoft YaHei UI"), "Georgia, Consolas, ");
            var focus = FocusLyricsWindow.BuildPresentationPayload(SettingsManager.Current);
            StringAssert.StartsWith(focus.FontFamilyCss, "\"Georgia\", \"Consolas\"");
            StringAssert.StartsWith(focus.LatinFontCss, "\"Georgia\"");
            vm.ApplyFontsToPlayerAndLyrics = false;
            Assert.AreEqual(string.Empty, SettingsManager.Current.Appearance.ActivePlayerFont);
            Assert.AreEqual(string.Empty, SettingsManager.Current.Appearance.ResolveFocusFontFamilyCss());
            Assert.AreEqual("Georgia", vm.CustomPlayerFont);
            vm.ApplyFontsToPlayerAndLyrics = true;
            writer.Flush();
        }

        SettingsManager.ResetAll();
        using var reader = new SettingsPersistenceService(_directory);
        reader.Initialize();
        var reloaded = new AppearanceViewModel(localization);
        Assert.AreEqual("Georgia", reloaded.CustomPlayerFont);
        Assert.AreEqual(300, reloaded.MediaFontSizePercent);
        reloaded.CustomPlayerFont = string.Empty;
        StringAssert.StartsWith(SettingsManager.Current.Appearance.ResolvePlayerFontFamilySource(""), "Consolas, ");
        reloaded.ResetAppearance();
        Assert.AreEqual(TaskbarExperienceSettings.Default.MediaFontSizePercent, reloaded.MediaFontSizePercent);
        Assert.AreEqual(string.Empty, reloaded.CustomPlayerFont);
    }

    [TestMethod]
    [DataRow("Melos_Uninstalled_Font_A2F917")]
    [DataRow("Georgia, Arial")]
    [DataRow("file:///test.ttf#Font")]
    [DataRow("Georgia\";color:red")]
    public void MissingOrInvalidPlayerFontUsesOriginalStack(string name)
    {
        var defaults = AppearanceSettings.Default;
        var customized = defaults with { CustomPlayerFont = name };
        Assert.AreEqual(string.Empty, customized.Normalize().CustomPlayerFont);
        Assert.AreEqual(defaults.ResolvePlayerFontFamilySource(""), customized.ResolvePlayerFontFamilySource(""));
        Assert.AreEqual(string.Empty, customized.ResolveFocusFontFamilyCss());
    }

    [TestMethod]
    public void Bug994_RefreshKeepsUnavailableSelectionAndLocalizesBothFontNames()
    {
        var labels = new InstalledPlayerFonts.Labels("简体", "繁體");
        Assert.AreEqual("简体", labels.Name("Face", LocalizationLanguage.SimplifiedChinese));
        Assert.AreEqual("繁體", labels.Name("Face", LocalizationLanguage.TraditionalChinese));
        Assert.AreEqual("Face", labels.Name("Face", LocalizationLanguage.English));

        const string missing = "Melos_Uninstalled_Font_A2F917";
        var current = SettingsManager.Current;
        var original = current.Appearance;
        var field = typeof(AppSettings).GetField("_appearance",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        try
        {
            // Simulate WM_FONTCHANGE after a previously valid family was removed.
            field.SetValue(current, original with { CustomPlayerFont = missing });
            using var locale = new LocalizationService();
            var vm = new AppearanceViewModel(locale);
            _ = vm.PlayerFontChoices;
            vm.RefreshInstalledFonts();
            var choice = vm.PlayerFontChoices.Single(x => x.Key == missing);
            StringAssert.Contains(choice.Value, missing);
            vm.FontWeight = vm.FontWeight == 500 ? 600 : 500;
            Assert.AreEqual(missing, current.Appearance.CustomPlayerFont);
            Assert.AreEqual("", current.Appearance.ActivePlayerFont);
            vm.CustomPlayerFont = "";
            Assert.AreEqual("", current.Appearance.CustomPlayerFont);
            Assert.IsFalse(vm.PlayerFontChoices.Any(x => x.Key == missing));
        }
        finally { current.Appearance = original; }
    }

    [TestMethod]
    public void CapsuleSizeSupportsThreeHundredPercentAndFitsShorterBars()
    {
        Assert.AreEqual(300, (TaskbarExperienceSettings.Default with { MediaFontSizePercent = 380 }).Normalize().MediaFontSizePercent);
        Assert.AreEqual(260, (TaskbarExperienceSettings.Default with { MediaFontSizePercent = 260 }).Normalize().MediaFontSizePercent);
        Assert.AreEqual(36d, Components.TaskBarMediaControl.FitMediaLine(36, 60, 1.2, true));
        Assert.AreEqual(25d, Components.TaskBarMediaControl.FitMediaLine(36, 36, 1.2, true));
        Assert.AreEqual(12d, Components.TaskBarMediaControl.FitMediaLine(12, 36, 1.2, true));
    }

    [TestMethod]
    public void AppearanceViewModelApplyFontsTogglePersistsAndSurvivesOtherEdits()
    {
        var localization = new LocalizationService();
        var viewModel = new AppearanceViewModel(localization);
        Assert.IsTrue(viewModel.ApplyFontsToPlayerAndLyrics);
        Assert.IsTrue(SettingsManager.Current.Appearance.ApplyFontsToPlayerAndLyrics);

        int appearanceEvents = 0;
        EventHandler<AppearanceSettingsChangedEventArgs> handler = (_, _) => appearanceEvents++;
        SettingsManager.AppearanceSettingsChanged += handler;
        try
        {
            viewModel.ApplyFontsToPlayerAndLyrics = false;
            Assert.IsFalse(SettingsManager.Current.Appearance.ApplyFontsToPlayerAndLyrics);
            Assert.AreEqual(1, appearanceEvents);

            // Editing other AppearanceViewModel properties must NOT silently reset ApplyFontsToPlayerAndLyrics back to true.
            viewModel.LatinFont = LatinFontPreset.Consolas;
            viewModel.CjkFont = CjkFontPreset.KaiTi;
            Assert.IsFalse(viewModel.ApplyFontsToPlayerAndLyrics);
            Assert.IsFalse(SettingsManager.Current.Appearance.ApplyFontsToPlayerAndLyrics);
            Assert.AreEqual(string.Empty, SettingsManager.Current.Appearance.ResolveFocusFontFamilyCss());

            // External setting change updates the ViewModel back to true.
            SettingsManager.SetAppearanceSettings(SettingsManager.Current.Appearance with
            {
                ApplyFontsToPlayerAndLyrics = true
            });
            Assert.IsTrue(viewModel.ApplyFontsToPlayerAndLyrics);
            StringAssert.Contains(SettingsManager.Current.Appearance.ResolveFocusFontFamilyCss(), "Consolas");

            // ResetAppearance restores factory default (true).
            viewModel.ApplyFontsToPlayerAndLyrics = false;
            viewModel.ResetAppearance();
            Assert.IsTrue(viewModel.ApplyFontsToPlayerAndLyrics);
            Assert.IsTrue(SettingsManager.Current.Appearance.ApplyFontsToPlayerAndLyrics);
        }
        finally
        {
            SettingsManager.AppearanceSettingsChanged -= handler;
        }

        // Persistence round-trip.
        Directory.CreateDirectory(_directory);
        using (var writer = new SettingsPersistenceService(_directory))
        {
            writer.Initialize();
            viewModel.ApplyFontsToPlayerAndLyrics = false;
            writer.Flush();
        }

        SettingsManager.ResetAll();
        using (var reader = new SettingsPersistenceService(_directory))
        {
            reader.Initialize();
            Assert.IsFalse(SettingsManager.Current.Appearance.ApplyFontsToPlayerAndLyrics);
            var reloadedVm = new AppearanceViewModel(localization);
            Assert.IsFalse(reloadedVm.ApplyFontsToPlayerAndLyrics);
        }
    }
}
