using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Localization.Strings;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.ViewModels.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// Stage 5（Carbon &amp; Neon 联合深度审计 + 社区反馈）专项回归测试：
/// 覆盖纯色主题着色器禁跑、低配档封面升级阈值、WASAPI 隐藏会话回环回退、底轨进度条对齐与圆角弦长、
/// 浅色胶囊自适应底色、专注模式分脚本自定义字体以及边光联动禁用。
/// Targeted regression tests for Stage-5 Carbon &amp; Neon audit fixes and community issues.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class Stage5CarbonNeonFixesTests
{
    [TestCleanup]
    public void TearDown()
    {
        SettingsManager.ResetAll();
    }

    [TestMethod]
    public void GradFlowAndCapsuleShaderResolveNonShaderThemesForDefaultSolidAndRimOff()
    {
        Assert.IsFalse(GradFlowEffect.SupportsShader(PlayerVisualTheme.Default));
        Assert.IsFalse(GradFlowEffect.SupportsShader(PlayerVisualTheme.SolidColor));
        Assert.IsTrue(GradFlowEffect.SupportsShader(PlayerVisualTheme.Aurora));
        Assert.IsTrue(GradFlowEffect.SupportsShader(PlayerVisualTheme.Caustics));

        // SolidColor visual theme, SolidColor capsule background, rim-light OFF, disconnected, non-taskbar, or high contrast
        // must all resolve to PlayerVisualTheme.Default so no GPU shader stays visible.
        Assert.AreEqual(PlayerVisualTheme.Default, TaskBarMediaControl.ResolveCapsuleShaderTheme(
            PlayerVisualTheme.SolidColor, CapsuleBackgroundMode.AlbumColor, rimLightEnabled: true, isConnected: true, isTaskbarMode: true, highContrast: false));
        Assert.AreEqual(PlayerVisualTheme.Default, TaskBarMediaControl.ResolveCapsuleShaderTheme(
            PlayerVisualTheme.Aurora, CapsuleBackgroundMode.SolidColor, rimLightEnabled: true, isConnected: true, isTaskbarMode: true, highContrast: false));
        Assert.AreEqual(PlayerVisualTheme.Default, TaskBarMediaControl.ResolveCapsuleShaderTheme(
            PlayerVisualTheme.Aurora, CapsuleBackgroundMode.AlbumColor, rimLightEnabled: false, isConnected: true, isTaskbarMode: true, highContrast: false));
        Assert.AreEqual(PlayerVisualTheme.Default, TaskBarMediaControl.ResolveCapsuleShaderTheme(
            PlayerVisualTheme.Aurora, CapsuleBackgroundMode.AlbumColor, rimLightEnabled: true, isConnected: false, isTaskbarMode: true, highContrast: false));
        Assert.AreEqual(PlayerVisualTheme.Default, TaskBarMediaControl.ResolveCapsuleShaderTheme(
            PlayerVisualTheme.Aurora, CapsuleBackgroundMode.AlbumColor, rimLightEnabled: true, isConnected: true, isTaskbarMode: true, highContrast: true));

        // Valid shader theme passes through cleanly when rim-light is ON and capsule is connected.
        Assert.AreEqual(PlayerVisualTheme.Aurora, TaskBarMediaControl.ResolveCapsuleShaderTheme(
            PlayerVisualTheme.Aurora, CapsuleBackgroundMode.AlbumColor, rimLightEnabled: true, isConnected: true, isTaskbarMode: true, highContrast: false));
        Assert.AreEqual(PlayerVisualTheme.Caustics, TaskBarMediaControl.ResolveCapsuleShaderTheme(
            PlayerVisualTheme.Caustics, CapsuleBackgroundMode.Transparent, rimLightEnabled: true, isConnected: true, isTaskbarMode: true, highContrast: false));
    }

    [TestMethod]
    public void AudioMonitorLoopbackIncludesHiddenSessionFlagsAndFallsBackCleanly()
    {
        // Hidden session flags: AUDCLNT_STREAMFLAGS_LOOPBACK (0x00020000) | EXPIREWHENUNOWNED | DISPLAY_HIDE | DISPLAY_HIDEWHENEXPIRED
        const uint expected = 0x00020000u | 0x10000000u | 0x20000000u | 0x40000000u;
        Assert.AreEqual(expected, AudioMonitorService.LoopbackHiddenSessionFlags);

        var attempts = new List<uint>();
        Assert.IsTrue(AudioMonitorService.TryInitializeLoopback(flags =>
        {
            attempts.Add(flags);
            return 0;
        }));
        CollectionAssert.AreEqual(new[] { AudioMonitorService.LoopbackHiddenSessionFlags }, attempts);

        // Exotic driver rejecting session flags cleanly falls back to plain Loopback flag.
        attempts.Clear();
        Assert.IsTrue(AudioMonitorService.TryInitializeLoopback(flags =>
        {
            attempts.Add(flags);
            return flags == AudioMonitorService.LoopbackHiddenSessionFlags ? unchecked((int)0x80070057) : 0;
        }));
        CollectionAssert.AreEqual(new[] { AudioMonitorService.LoopbackHiddenSessionFlags, 0x00020000u }, attempts);

        // Returns false when both fail.
        Assert.IsFalse(AudioMonitorService.TryInitializeLoopback(_ => unchecked((int)0x80004005)));
    }

    [TestMethod]
    public void OnlineArtworkUpgradeThresholdRespectsEfficiencyDecodeCap()
    {
        Assert.AreEqual(160, OnlineArtworkService.ResolveMinimumAcceptableThumbnailPixels(160));
        Assert.AreEqual(200, OnlineArtworkService.ResolveMinimumAcceptableThumbnailPixels(256));
        Assert.AreEqual(200, OnlineArtworkService.ResolveMinimumAcceptableThumbnailPixels(0));

        var efficiencyDecoded = CreateBitmap(160, 160);
        var genuinelyLowRes = CreateBitmap(120, 120);

        // 160x160 decoded under Efficiency cap (160 px) must NOT trigger redundant online cover download.
        Assert.IsFalse(OnlineArtworkService.NeedsResolutionUpgrade(efficiencyDecoded, activeDecodeCap: 160));
        // Under Balanced/High (256 px cap), 160x160 IS low-res and qualifies for upgrade.
        Assert.IsTrue(OnlineArtworkService.NeedsResolutionUpgrade(efficiencyDecoded, activeDecodeCap: 256));
        // 120x120 is still genuinely low-res even in Efficiency tier.
        Assert.IsTrue(OnlineArtworkService.NeedsResolutionUpgrade(genuinelyLowRes, activeDecodeCap: 160));
    }

    [TestMethod]
    public void TaskbarProgressRailChordInsetScrubCenterAndMusicLightCapAreExact()
    {
        // Corner radius 20, progressBottom 2.25 -> chord inset = 20 - sqrt(400 - 17.75^2) ≈ 10.78 DIP.
        double inset = TaskBarMediaControl.ResolveCapsuleChordInset(20.0, 2.25);
        Assert.AreEqual(20.0 - Math.Sqrt(400.0 - 17.75 * 17.75), inset, 0.01);
        Assert.AreEqual(0.0, TaskBarMediaControl.ResolveCapsuleChordInset(0.0, 2.25), 0.001);

        // 8 DIP hit rail at bottom 0, 1.5 DIP rail at bottom 2.25 -> centerY = 8 - (2.25 - 0 + 0.75) = 5.0 DIP.
        double centerY = TaskBarMediaControl.ResolveProgressScrubCenterY(8.0, 2.25, 0.0, 1.5);
        Assert.AreEqual(5.0, centerY, 0.001);

        // High-refresh VSync cap keeps 144-240 Hz displays bounded while allowing Minimal 30 Hz tier to drop cleanly.
        Assert.AreEqual(60, TaskBarMediaControl.ResolveCapsuleMusicLightCapHz(240));
        Assert.AreEqual(60, TaskBarMediaControl.ResolveCapsuleMusicLightCapHz(144));
        Assert.AreEqual(60, TaskBarMediaControl.ResolveCapsuleMusicLightCapHz(60));
        Assert.AreEqual(30, TaskBarMediaControl.ResolveCapsuleMusicLightCapHz(30));
        Assert.AreEqual(20, TaskBarMediaControl.ResolveCapsuleMusicLightCapHz(15));
        Assert.AreEqual(24, TaskBarMediaControl.ResolveArtworkSpinCapHz(240));
        Assert.AreEqual(24, TaskBarMediaControl.ResolveArtworkSpinCapHz(120));
        Assert.AreEqual(20, TaskBarMediaControl.ResolveArtworkSpinCapHz(60));
        Assert.AreEqual(15, TaskBarMediaControl.ResolveArtworkSpinCapHz(30));

        // Adaptive widget chips use dark tint on light taskbars and white tint on dark taskbars.
        var darkChip = TaskBarMediaControl.ResolveTaskbarWidgetChipColors(isDarkAppearance: true);
        var lightChip = TaskBarMediaControl.ResolveTaskbarWidgetChipColors(isDarkAppearance: false);
        Assert.AreEqual(0xFF, darkChip.Background.R);
        Assert.IsTrue(lightChip.Background.R < 0x40 && lightChip.Border.R < 0x40);
    }

    [TestMethod]
    public void FocusScriptAwareFontHelpersIsolateLatinAndCjkOverrides()
    {
        var def = AppearanceSettings.Default;
        Assert.AreEqual(string.Empty, def.ResolveFocusLatinFontCss());
        Assert.AreEqual(string.Empty, def.ResolveFocusCjkFontCss());

        var latinOnly = def with { LatinFont = LatinFontPreset.Consolas, CjkFont = def.CjkFont, ApplyFontsToPlayerAndLyrics = true };
        StringAssert.Contains(latinOnly.ResolveFocusLatinFontCss(), "Consolas");
        Assert.AreEqual(string.Empty, latinOnly.ResolveFocusCjkFontCss());

        var cjkOnly = def with { LatinFont = def.LatinFont, CjkFont = CjkFontPreset.KaiTi, ApplyFontsToPlayerAndLyrics = true };
        Assert.AreEqual(string.Empty, cjkOnly.ResolveFocusLatinFontCss());
        StringAssert.Contains(cjkOnly.ResolveFocusCjkFontCss(), "KaiTi");

        var syncOff = cjkOnly with { ApplyFontsToPlayerAndLyrics = false };
        Assert.AreEqual(string.Empty, syncOff.ResolveFocusLatinFontCss());
        Assert.AreEqual(string.Empty, syncOff.ResolveFocusCjkFontCss());
    }

    [TestMethod]
    public void DisplayModesViewModelDisablesMotionSubControlsWhenRimLightOff()
    {
        SettingsManager.Replace(new AppSettings());
        var vm = new DisplayModesViewModel(
            new FakeMonitorService(),
            new TaskbarLengthConstraintsService(),
            new LocalizationService());

        vm.CapsuleRimLightEnabled = true;
        Assert.IsTrue(vm.IsQuietCapsuleMode || vm.IsKineticStageMode);

        vm.CapsuleRimLightEnabled = false;
        Assert.IsFalse(vm.IsQuietCapsuleMode);
        Assert.IsFalse(vm.IsKineticStageMode);
    }

    [TestMethod]
    public void TrilingualLocalizationDictionariesStayStrictlyInParity()
    {
        var zhHansTable = new LanguageTable();
        var zhHantTable = new LanguageTable();
        var enTable = new LanguageTable();
        StringsZhHans.Register(zhHansTable);
        StringsZhHant.Register(zhHantTable);
        StringsEn.Register(enTable);
        var zhHans = zhHansTable.Build();
        var zhHant = zhHantTable.Build();
        var en = enTable.Build();

        Assert.AreEqual(zhHans.Count, zhHant.Count, "ZhHans and ZhHant key counts drifted.");
        Assert.AreEqual(zhHans.Count, en.Count, "ZhHans and En key counts drifted.");
        Assert.IsTrue(zhHans.ContainsKey("Panel.LyricTiming.ClearPlayerDefault"));
        Assert.IsTrue(zhHans.ContainsKey("Panel.LyricTiming.PlayerDefaultOverriddenFormat"));
        Assert.IsTrue(en.ContainsKey("Appearance.LatinFont.Inter"));
        Assert.IsTrue(zhHans.ContainsKey("DisplayModes.CapsuleBackground.AlbumOpacity"));
        Assert.IsTrue(zhHant.ContainsKey("DisplayModes.CapsuleBackground.AlbumOpacity"));
        Assert.IsTrue(en.ContainsKey("DisplayModes.CapsuleBackground.AlbumOpacity"));
    }

    [STATestMethod]
    public void CapsuleShellGeometryTracksMainBorderEvenWhenRimLightCollapsed()
    {
        SettingsManager.Replace(new AppSettings
        {
            TaskbarExperience = TaskbarExperienceSettings.Default with
            {
                CapsuleRimLightEnabled = false,
                LengthMode = TaskbarLengthMode.FollowContent,
                SpectrumVisible = true,
                MediaControlsVisible = true,
                RestProgressVisible = true
            }
        });

        var control = new TaskBarMediaControl();
        control.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal);
        control.UpdateSongInfo(MediaSnapshot.Disconnected with
        {
            IsConnected = true,
            IsPlaying = true,
            CanPlayPause = true,
            CanSkipNext = true,
            CanSkipPrevious = true,
            CanSeek = true,
            SourceId = "QQMusic.exe",
            Title = "短标题",
            Artist = "周杰伦",
            Duration = 240,
            Position = 96,
            TimelineUpdatedAt = DateTimeOffset.UtcNow
        });

        var rimHost = (FrameworkElement)control.FindName("CapsuleRimBreathHost");
        var shellHost = (FrameworkElement)control.FindName("CapsuleShellHost");
        var rimGlow = (CapsuleRimLight)control.FindName("CapsuleRimGlow");
        var mainBorder = (Border)control.FindName("MainBorder");

        foreach (double targetLength in new[] { 260.0, 390.0, 305.0 })
        {
            control.ApplyPrimaryLength(targetLength);
            control.Measure(new Size(600, 60));
            control.Arrange(new Rect(0, 0, targetLength, 48));
            control.UpdateLayout();

            Assert.AreEqual(Visibility.Collapsed, rimHost.Visibility, $"Rim host should remain collapsed at width {targetLength}.");
            Assert.AreEqual(Visibility.Visible, shellHost.Visibility, $"Shell host must stay visible at width {targetLength}.");
            Assert.AreEqual(
                mainBorder.Width - 1.0,
                rimGlow.ShellGeometry.Bounds.Width,
                0.5,
                $"ShellGeometry width must track MainBorder when rim light is collapsed (target={targetLength}).");
            Assert.AreEqual(
                mainBorder.Height - 1.0,
                rimGlow.ShellGeometry.Bounds.Height,
                0.5,
                $"ShellGeometry height must track MainBorder when rim light is collapsed (target={targetLength}).");
            Assert.AreEqual(
                mainBorder.ActualWidth,
                shellHost.ActualWidth,
                0.5,
                $"CapsuleShellHost ActualWidth must match MainBorder ActualWidth (target={targetLength}).");
        }
    }

    [TestMethod]
    public void SettingsPersistencePreservesTrueDefaultsForLegacyJsonMissingStage4Booleans()
    {
        var directory = Path.Combine(Path.GetTempPath(), "AFMediaBarTests", $"legacy_stage4_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(directory);
            var settingsPath = Path.Combine(directory, "settings.json");

            // 模拟 V1.3 既有配置文件：缺少 Stage-4 新增布尔键（capsuleRimLightEnabled / capsuleProgressSeekEnabled / applyFontsToPlayerAndLyrics）
            File.WriteAllText(
                settingsPath,
                $$"""
                {
                  "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}},
                  "settings": {
                    "appearance": {
                      "latinFont": "Inter",
                      "cjkFont": "NotoSansSc",
                      "fontWeight": 200,
                      "playerForegroundMode": "Automatic",
                      "enhancedReadability": false,
                      "applicationThemeMode": "Automatic",
                      "backdropMode": "Acrylic",
                      "accentColorMode": "FollowArtwork",
                      "accentColor": "#00D2FF",
                      "backdropTintOpacityPercent": 55
                    },
                    "taskbarExperience": {
                      "hoverLayerEnabled": false,
                      "fullLayerEnabled": true,
                      "density": "Balanced",
                      "contentLayout": "CompactInline",
                      "fullPanel": {
                        "mediaInfoVisible": true,
                        "mediaControlsVisible": true,
                        "audioControlsVisible": true,
                        "performanceVisible": false
                      },
                      "lengthMode": "FollowContent",
                      "fixedLengthDip": 285,
                      "componentSpacingDip": 5,
                      "mediaTextAlignment": "Left",
                      "rhythmModeEnabled": true,
                      "capsuleBackgroundMode": "Transparent",
                      "capsuleMotionMode": "KineticStage",
                      "fullPanelEntryVisible": false,
                      "mediaFontSizePercent": 125
                    },
                    "spectrumComponent": {
                      "bandCount": 9,
                      "refreshRateHz": 30,
                      "sensitivityPercent": 100
                    }
                  }
                }
                """);

            using (var legacyReader = new SettingsPersistenceService(directory))
            {
                legacyReader.Initialize();
            }

            Assert.IsTrue(SettingsManager.Current.TaskbarExperience.CapsuleRimLightEnabled, "Missing capsuleRimLightEnabled must default to true.");
            Assert.IsTrue(SettingsManager.Current.TaskbarExperience.CapsuleProgressSeekEnabled, "Missing capsuleProgressSeekEnabled must default to true.");
            Assert.AreEqual(
                TaskbarExperienceSettings.DefaultCapsuleFrostedIntensityPercent,
                SettingsManager.Current.TaskbarExperience.CapsuleFrostedIntensityPercent,
                "Missing capsuleFrostedIntensityPercent must default to DefaultCapsuleFrostedIntensityPercent.");
            Assert.AreEqual(
                TaskbarExperienceSettings.DefaultCapsuleAlbumOpacityPercent,
                SettingsManager.Current.TaskbarExperience.CapsuleAlbumOpacityPercent,
                "Missing capsuleAlbumOpacityPercent must default to DefaultCapsuleAlbumOpacityPercent.");
            Assert.IsTrue(SettingsManager.Current.TaskbarExperience.SpectrumVisible, "Missing spectrumVisible must default to true.");
            Assert.IsTrue(SettingsManager.Current.TaskbarExperience.MediaControlsVisible, "Missing mediaControlsVisible must default to true.");
            Assert.IsTrue(SettingsManager.Current.TaskbarExperience.RestProgressVisible, "Missing restProgressVisible must default to true.");
            Assert.IsFalse(SettingsManager.Current.TaskbarExperience.FullPanelEntryVisible, "Explicit fullPanelEntryVisible=false must be preserved.");
            Assert.IsTrue(SettingsManager.Current.Appearance.ApplyFontsToPlayerAndLyrics, "Missing applyFontsToPlayerAndLyrics must default to true.");
            Assert.AreEqual(
                SpectrumComponentSettings.DefaultContentHeightDip,
                SettingsManager.Current.SpectrumComponent.ContentHeightDip,
                0.01,
                "Missing contentHeightDip must use SpectrumComponentSettings.DefaultContentHeightDip.");

            // 再验证显式写入 false 不会被默认值覆盖
            File.WriteAllText(
                settingsPath,
                $$"""
                {
                  "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}},
                  "settings": {
                    "appearance": {
                      "latinFont": "Inter",
                      "cjkFont": "NotoSansSc",
                      "fontWeight": 200,
                      "playerForegroundMode": "Automatic",
                      "enhancedReadability": false,
                      "applicationThemeMode": "Automatic",
                      "backdropMode": "Acrylic",
                      "accentColorMode": "FollowArtwork",
                      "accentColor": "#00D2FF",
                      "backdropTintOpacityPercent": 55,
                      "applyFontsToPlayerAndLyrics": false
                    },
                    "taskbarExperience": {
                      "hoverLayerEnabled": false,
                      "fullLayerEnabled": true,
                      "density": "Balanced",
                      "contentLayout": "CompactInline",
                      "fullPanel": {
                        "mediaInfoVisible": true,
                        "mediaControlsVisible": true,
                        "audioControlsVisible": true,
                        "performanceVisible": false
                      },
                      "lengthMode": "FollowContent",
                      "fixedLengthDip": 285,
                      "capsuleRimLightEnabled": false,
                      "capsuleProgressSeekEnabled": false
                    }
                  }
                }
                """);

            SettingsManager.ResetAll();
            using (var explicitFalseReader = new SettingsPersistenceService(directory))
            {
                explicitFalseReader.Initialize();
            }

            Assert.IsFalse(SettingsManager.Current.TaskbarExperience.CapsuleRimLightEnabled, "Explicit capsuleRimLightEnabled=false must stay false.");
            Assert.IsFalse(SettingsManager.Current.TaskbarExperience.CapsuleProgressSeekEnabled, "Explicit capsuleProgressSeekEnabled=false must stay false.");
            Assert.IsFalse(SettingsManager.Current.Appearance.ApplyFontsToPlayerAndLyrics, "Explicit applyFontsToPlayerAndLyrics=false must stay false.");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    [TestMethod]
    public void FrostedGlassCapsuleModeNormalizesResolvesOpticalLayersAndCollapsesShader()
    {
        Assert.AreEqual(15, TaskbarExperienceSettings.MinimumCapsuleFrostedIntensityPercent);
        Assert.AreEqual(90, TaskbarExperienceSettings.MaximumCapsuleFrostedIntensityPercent);
        Assert.AreEqual(48, TaskbarExperienceSettings.DefaultCapsuleFrostedIntensityPercent);
        Assert.AreEqual(25, TaskbarExperienceSettings.MinimumCapsuleAlbumOpacityPercent);
        Assert.AreEqual(100, TaskbarExperienceSettings.MaximumCapsuleAlbumOpacityPercent);
        Assert.AreEqual(88, TaskbarExperienceSettings.DefaultCapsuleAlbumOpacityPercent);

        var defaults = TaskbarExperienceSettings.Default.Normalize();
        Assert.AreEqual(TaskbarExperienceSettings.DefaultCapsuleFrostedIntensityPercent, defaults.CapsuleFrostedIntensityPercent);
        Assert.AreEqual(TaskbarExperienceSettings.DefaultCapsuleAlbumOpacityPercent, defaults.CapsuleAlbumOpacityPercent);

        var frosted = (defaults with
        {
            CapsuleBackgroundMode = CapsuleBackgroundMode.FrostedGlass,
            CapsuleFrostedIntensityPercent = 0,
            CapsuleAlbumOpacityPercent = 0
        }).Normalize();
        Assert.AreEqual(CapsuleBackgroundMode.FrostedGlass, frosted.CapsuleBackgroundMode);
        Assert.AreEqual(TaskbarExperienceSettings.DefaultCapsuleFrostedIntensityPercent, frosted.CapsuleFrostedIntensityPercent);
        Assert.AreEqual(TaskbarExperienceSettings.DefaultCapsuleAlbumOpacityPercent, frosted.CapsuleAlbumOpacityPercent);

        var clampedLow = (frosted with
        {
            CapsuleFrostedIntensityPercent = 5,
            CapsuleAlbumOpacityPercent = 10
        }).Normalize();
        Assert.AreEqual(TaskbarExperienceSettings.MinimumCapsuleFrostedIntensityPercent, clampedLow.CapsuleFrostedIntensityPercent);
        Assert.AreEqual(TaskbarExperienceSettings.MinimumCapsuleAlbumOpacityPercent, clampedLow.CapsuleAlbumOpacityPercent);

        var clampedHigh = (frosted with
        {
            CapsuleFrostedIntensityPercent = 180,
            CapsuleAlbumOpacityPercent = 140
        }).Normalize();
        Assert.AreEqual(TaskbarExperienceSettings.MaximumCapsuleFrostedIntensityPercent, clampedHigh.CapsuleFrostedIntensityPercent);
        Assert.AreEqual(TaskbarExperienceSettings.MaximumCapsuleAlbumOpacityPercent, clampedHigh.CapsuleAlbumOpacityPercent);

        Assert.AreEqual(
            PlayerVisualTheme.Default,
            TaskBarMediaControl.ResolveCapsuleShaderTheme(
                PlayerVisualTheme.Aurora,
                CapsuleBackgroundMode.FrostedGlass,
                rimLightEnabled: true,
                isConnected: true,
                isTaskbarMode: true,
                highContrast: false),
            "Matte frosted capsule must collapse GradFlow shader so the surface stays clean matte frost with minimal GPU overhead.");

        var darkLow = TaskBarMediaControl.ResolveFrostedCapsuleStyle(isLightSurface: false, intensityPercent: 15, isPlaying: true, isHovered: false);
        var darkDefault = TaskBarMediaControl.ResolveFrostedCapsuleStyle(isLightSurface: false, intensityPercent: 48, isPlaying: true, isHovered: false);
        var darkHigh = TaskBarMediaControl.ResolveFrostedCapsuleStyle(isLightSurface: false, intensityPercent: 90, isPlaying: true, isHovered: false);
        var darkHover = TaskBarMediaControl.ResolveFrostedCapsuleStyle(isLightSurface: false, intensityPercent: 48, isPlaying: true, isHovered: true);
        var lightLow = TaskBarMediaControl.ResolveFrostedCapsuleStyle(isLightSurface: true, intensityPercent: 15, isPlaying: true, isHovered: false);
        var lightDefault = TaskBarMediaControl.ResolveFrostedCapsuleStyle(isLightSurface: true, intensityPercent: 48, isPlaying: true, isHovered: false);
        var lightHigh = TaskBarMediaControl.ResolveFrostedCapsuleStyle(isLightSurface: true, intensityPercent: 90, isPlaying: true, isHovered: false);

        Assert.IsFalse(darkDefault.IsLightSurface);
        Assert.IsTrue(lightDefault.IsLightSurface);

        // Anti-grease flat matte invariant: uniform RGB & alpha across top/mid/bottom (zero plastic dome gradient).
        Assert.AreEqual(darkDefault.TopFill, darkDefault.MidFill, "Dark matte frost must be flat and uniform from top to middle.");
        Assert.AreEqual(darkDefault.TopFill, darkDefault.BottomFill, "Dark matte frost must be flat and uniform from top to bottom.");
        Assert.AreEqual(0x1C, darkDefault.TopFill.R);
        Assert.AreEqual(0x1C, darkDefault.TopFill.G);
        Assert.AreEqual(0x1C, darkDefault.TopFill.B);

        Assert.AreEqual(lightDefault.TopFill, lightDefault.MidFill, "Light matte frost must be flat and uniform from top to middle.");
        Assert.AreEqual(lightDefault.TopFill, lightDefault.BottomFill, "Light matte frost must be flat and uniform from top to bottom.");
        Assert.AreEqual(0xF8, lightDefault.TopFill.R);
        Assert.AreEqual(0xF8, lightDefault.TopFill.G);
        Assert.AreEqual(0xF8, lightDefault.TopFill.B);

        // Alpha scales smoothly from sheer (15%) -> airy matte (48%) -> deep matte (90%) with subtle hover lift.
        Assert.IsTrue(darkDefault.MidFill.A > darkLow.MidFill.A && darkHigh.MidFill.A > darkDefault.MidFill.A,
            "Higher frost density must smoothly increase dark matte body alpha.");
        Assert.IsTrue(lightDefault.MidFill.A > lightLow.MidFill.A && lightHigh.MidFill.A > lightDefault.MidFill.A,
            "Higher frost density must smoothly increase light matte body alpha.");
        Assert.IsTrue(darkHover.MidFill.A > darkDefault.MidFill.A && darkHover.BorderStart.A > darkDefault.BorderStart.A,
            "Hovering matte frost must gently lift body alpha and 1px rim contrast.");

        // Zero Vista white dome sheen & restrained architectural 1px border (never bright glowing white).
        Assert.AreEqual(0.0, darkDefault.SheenOpacity, 1e-6, "Matte frost must never render a milky white dome sheen.");
        Assert.AreEqual(0.0, darkHover.SheenOpacity, 1e-6, "Hovering matte frost must keep SheenOpacity at zero.");
        Assert.AreEqual(0.0, lightDefault.SheenOpacity, 1e-6, "Light matte frost must keep SheenOpacity at zero.");
        Assert.AreEqual(0x24, darkDefault.BorderStart.A);
        Assert.AreEqual(0x36, darkHover.BorderStart.A);
        Assert.AreEqual(0x24, lightDefault.BorderStart.A);

        // Ultra-fine matte micro-grain stays within [0.035, 0.065].
        Assert.IsTrue(darkLow.GrainOpacity is >= 0.035 and <= 0.065);
        Assert.IsTrue(darkDefault.GrainOpacity is >= 0.035 and <= 0.065);
        Assert.IsTrue(darkHigh.GrainOpacity is >= 0.035 and <= 0.065);
        Assert.IsTrue(darkHigh.GrainOpacity > darkLow.GrainOpacity);

        var darkSheen = TaskBarMediaControl.CreateFrostedSheenBrush(isLightSurface: false);
        var lightSheen = TaskBarMediaControl.CreateFrostedSheenBrush(isLightSurface: true);
        Assert.IsTrue(darkSheen.IsFrozen && lightSheen.IsFrozen, "Frosted sheen brushes must be frozen for zero per-frame allocation.");

        var viewModel = new DisplayModesViewModel(
            new FakeMonitorService(),
            new TaskbarLengthConstraintsService(),
            new LocalizationService());
        viewModel.CapsuleBackgroundMode = CapsuleBackgroundMode.FrostedGlass;
        Assert.IsTrue(viewModel.IsFrostedCapsuleBackground);
        Assert.IsFalse(viewModel.IsAlbumCapsuleBackground);
        Assert.IsFalse(viewModel.IsSolidCapsuleBackground);
        viewModel.CapsuleFrostedIntensityPercent = 82;
        Assert.AreEqual(82, viewModel.CapsuleFrostedIntensityPercent);
        Assert.AreEqual("82%", viewModel.CapsuleFrostedIntensityText);
        viewModel.CapsuleFrostedIntensityPercent = 120;
        Assert.AreEqual(90, viewModel.CapsuleFrostedIntensityPercent);
        viewModel.CapsuleFrostedIntensityPercent = 5;
        Assert.AreEqual(15, viewModel.CapsuleFrostedIntensityPercent);

        viewModel.CapsuleBackgroundMode = CapsuleBackgroundMode.AlbumColor;
        Assert.IsTrue(viewModel.IsAlbumCapsuleBackground);
        Assert.IsFalse(viewModel.IsFrostedCapsuleBackground);
        Assert.IsFalse(viewModel.IsSolidCapsuleBackground);
        Assert.AreEqual(88, viewModel.CapsuleAlbumOpacityPercent);
        Assert.AreEqual("88%", viewModel.CapsuleAlbumOpacityText);
        viewModel.CapsuleAlbumOpacityPercent = 64;
        Assert.AreEqual(64, viewModel.CapsuleAlbumOpacityPercent);
        Assert.AreEqual("64%", viewModel.CapsuleAlbumOpacityText);
        viewModel.CapsuleAlbumOpacityPercent = 10;
        Assert.AreEqual(25, viewModel.CapsuleAlbumOpacityPercent);
        viewModel.CapsuleAlbumOpacityPercent = 150;
        Assert.AreEqual(100, viewModel.CapsuleAlbumOpacityPercent);

        // Capsule material search queries must land on the promoted top always-visible card (group index 0).
        foreach (var query in new[] { "胶囊材质", "哑光", "磨砂", "matte", "material" })
        {
            var matches = SettingsSearchPolicy.Search(query, SettingsSearchIndex.Entries)
                .Where(entry => entry.Page == SettingsPageKey.DisplayModes && entry.Mode == SettingsSearchMode.Taskbar)
                .ToArray();
            Assert.IsTrue(matches.Length > 0, $"Expected DisplayModes search hit for '{query}'.");
            Assert.AreEqual(0, matches[0].GroupIndex, $"Search query '{query}' must point to the top always-visible capsule card (group 0).");
        }
    }

    private static BitmapSource CreateBitmap(int w, int h)
    {
        var stride = w * 4;
        var pixels = new byte[stride * h];
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bmp.Freeze();
        return bmp;
    }

    private sealed class FakeMonitorService : IDisplayMonitorService
    {
        private readonly IReadOnlyList<DisplayMonitorInfo> _monitors =
        [
            new("DISPLAY1", "DISPLAY1", true, new Rect(0, 0, 1920, 1080), new Rect(0, 0, 1920, 1040), 96, 96)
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
