using AFMediaBar.Classes.Converters;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Resources;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.ViewModels.Pages;
using AFMediaBar.Views.Windows;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace AFMediaBar.Layout.Tests;

/// <summary>设置持久化服务的纯文件和恢复测试。 / Pure file and recovery tests for settings persistence.</summary>
[TestClass]
[DoNotParallelize]
public sealed partial class SettingsPersistenceServiceTests
{
    private string _directory = string.Empty;

    [TestMethod]
    public void Bug728_PartialSectionsRetainIntentAndSchemaIsCheckedFirst()
    {
        Directory.CreateDirectory(_directory);
        string main = Path.Combine(_directory, "settings.json");
        File.WriteAllText(main, """
            {"schemaVersion":2,"settings":{"update":{"lastCheckUtc":null},"netEaseFavorite":{},"qqMusicFavorite":{},
              "lyricsArtistSeparators":{"separators":[null," / "]},
              "spectrumComponent":{"sensitivityPercent":2147483647,"style":"retired"},
              "taskbarExperience":{"fullPanel":null},"interaction":{},
              "fullPanelPresentation":{"interludeStyle":"FlutedGlass","causticsMaterial":{"speed":1,"color1":null}}}}
            """);
        using var store = new SettingsPersistenceService(_directory);
        store.Initialize();
        var settings = SettingsManager.Current;
        Assert.IsTrue(settings.Update.AutoCheckEnabled && settings.QQMusicFavorite.Enabled && settings.NetEaseFavorite.Enabled);
        Assert.AreEqual(400, settings.SpectrumComponent.SensitivityPercent);
        Assert.AreEqual(30, settings.SpectrumComponent.RefreshRateHz);
        Assert.AreEqual(SpectrumComponentSettings.Default.Style, settings.SpectrumComponent.Style);
        Assert.IsTrue(settings.TaskbarExperience.FullLayerEnabled);
        Assert.AreEqual(GlobalInteractionSettings.Default.ChordWheelAction, settings.Interaction.ChordWheelAction);
        Assert.AreEqual(PanelMelodyStyle.Dots, settings.FullPanelPresentation.InterludeStyle);
        Assert.AreEqual(GradFlowMaterialSettings.Caustics.Color1, settings.FullPanelPresentation.CausticsMaterial.Color1);
        Assert.AreEqual("/", settings.LyricsArtistSeparators.Separators!.Single());
    }

    [TestMethod]
    public void Bug732_CrashFlushIsOrderedAndRedacted()
    {
        using var log = new AppLogService(_directory);
        for (var i = 0; i < 20; i++)
        {
            log.Error("Case", $"marker-{i:D3} uid=123456, nick=private, https://example.org/login?ticket=secret");
            log.Flush(TimeSpan.FromSeconds(2));
            var text = File.ReadAllText(log.FilePath);
            StringAssert.Contains(text, $"marker-{i:D3}");
            Assert.IsFalse(text.Contains("123456") || text.Contains("private") || text.Contains("secret"));
        }
    }

    [TestInitialize]
    public void SetUp() => _directory = Path.Combine(Path.GetTempPath(), "AFMediaBarTests", Guid.NewGuid().ToString("N"));

    [TestCleanup]
    public void TearDown()
    {
        SettingsManager.SetUserDefaults(null);
        SettingsManager.Replace(new AppSettings());
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
        if (File.Exists(_directory)) File.Delete(_directory);
    }

    [TestMethod]
    public void TrayBindingsCanBeDisabledSeparatelyWithoutChangingLegacyDefaults()
    {
        var defaults = GlobalInteractionSettings.Default;
        Assert.AreEqual(defaults.TrayClickAction, (defaults with { TrayClickAction = TrayClickAction.None }).Normalize().TrayClickAction);
        var disabled = defaults with
        {
            TrayClickAction = TrayClickAction.Disabled,
            TrayPrimaryWheelAction = TrayWheelBehavior.Disabled,
            TrayChordWheelAction = TrayWheelBehavior.Disabled
        };
        Assert.AreEqual(disabled, disabled.Normalize());
        using (var writer = new SettingsPersistenceService(_directory))
        {
            writer.Initialize();
            SettingsManager.Current.Interaction = disabled;
            writer.Flush();
        }
        SettingsManager.ResetAll();
        using var reader = new SettingsPersistenceService(_directory);
        reader.Initialize();
        Assert.AreEqual(disabled, SettingsManager.Current.Interaction);
        var restored = disabled with { TrayClickAction = TrayClickAction.OpenSettings };
        Assert.AreEqual(restored, restored.Normalize());
    }

    [TestMethod]
    public void CapsuleAndDesktopSwitchesPersistIndependentlyOfTrayAndTaskbarVisibility()
    {
        using var language = new LocalizationService();
        var view = new InteractionViewModel(language, new FakeDisplayMonitorService(), new TaskbarLengthConstraintsService());
        using (var writer = new SettingsPersistenceService(_directory))
        {
            writer.Initialize();
            Assert.IsTrue(view.CapsuleTrackPreviewEnabled && view.KeepTaskbarCapsuleEnabled && view.ShiftRightClickSettingsEnabled);
            Assert.IsFalse(view.DesktopPointerAvoidanceEnabled);
            view.CapsuleTrackPreviewEnabled = false;
            view.KeepTaskbarCapsuleEnabled = false;
            view.DesktopPointerAvoidanceEnabled = true;
            view.ShiftRightClickSettingsEnabled = false;
            writer.Flush();
        }
        SettingsManager.ResetAll();
        using var reader = new SettingsPersistenceService(_directory);
        reader.Initialize();
        Assert.IsFalse(view.CapsuleTrackPreviewEnabled);
        Assert.IsFalse(view.KeepTaskbarCapsuleEnabled);
        Assert.IsFalse(view.ShiftRightClickSettingsEnabled);
        Assert.IsTrue(view.DesktopPointerAvoidanceEnabled);
        Assert.IsTrue(view.TrayTrackPreviewEnabled);
        Assert.IsTrue(SettingsManager.Current.TaskbarBarEnabled);
        view.ResetInteraction();
        Assert.AreEqual(GlobalInteractionSettings.Default, SettingsManager.Current.Interaction);
    }

    [TestMethod]
    public void TrayTrackPreviewDefaultsOnAndPersistsSeparatelyFromWheelHintsAndClicks()
    {
        using var language = new LocalizationService();
        var view = new InteractionViewModel(language, new FakeDisplayMonitorService(), new TaskbarLengthConstraintsService());
        var defaults = GlobalInteractionSettings.Default;
        using (var writer = new SettingsPersistenceService(_directory))
        {
            writer.Initialize();
            Assert.IsTrue(view.TrayTrackPreviewEnabled);
            view.TrayTrackPreviewEnabled = false;
            Assert.AreEqual(defaults with { HideTrayTrackPreview = true }, SettingsManager.Current.Interaction);
            view.WheelHintsEnabled = false;
            view.TrayClickAction = TrayClickAction.OpenSettings;
            writer.Flush();
        }
        SettingsManager.ResetAll();
        using var reader = new SettingsPersistenceService(_directory);
        reader.Initialize();
        Assert.IsFalse(view.TrayTrackPreviewEnabled);
        Assert.IsFalse(view.WheelHintsEnabled);
        view.TrayTrackPreviewEnabled = true;
        Assert.AreEqual(defaults with { DisableWheelHints = true, TrayClickAction = TrayClickAction.OpenSettings },
            SettingsManager.Current.Interaction);
        view.TrayTrackPreviewEnabled = false;
        view.ResetInteraction();
        Assert.IsTrue(view.TrayTrackPreviewEnabled);
        Assert.AreEqual(defaults, SettingsManager.Current.Interaction);
    }

    [TestMethod]
    public void Bug603_LegacyDockPreferenceSurvivesForRollbackWithoutChangingRendering()
    {
        using (var writer = new SettingsPersistenceService(_directory))
        {
            writer.Initialize();
            Assert.IsFalse(SettingsManager.Current.UseIndependentTaskbar);
            SettingsManager.Current.UseIndependentTaskbar = true;
            writer.Flush();
        }
        SettingsManager.ResetAll();
        using var reader = new SettingsPersistenceService(_directory);
        reader.Initialize();
        Assert.IsTrue(SettingsManager.Current.UseIndependentTaskbar);
        Assert.IsFalse(SettingsManager.Current.UseSoftwareRendering);
    }

    [TestMethod]
    public void Bug592_SoftwareRenderingIsOptInAndIndependentOfFrameRate()
    {
        using (var writer = new SettingsPersistenceService(_directory))
        {
            writer.Initialize();
            Assert.IsFalse(SettingsManager.Current.UseSoftwareRendering);
            SettingsManager.Current.PerformanceMode = PerformanceTierPreference.Balanced;
            SettingsManager.Current.UseSoftwareRendering = true;
            writer.Flush();
        }
        SettingsManager.ResetAll();
        using (var reader = new SettingsPersistenceService(_directory))
        {
            reader.Initialize();
            Assert.IsTrue(SettingsManager.Current.UseSoftwareRendering);
            Assert.AreEqual(PerformanceTierPreference.Balanced, SettingsManager.Current.PerformanceMode);
            SettingsManager.Current.UseSoftwareRendering = false;
            reader.Flush();
        }
        using var verify = new SettingsPersistenceService(_directory);
        verify.Initialize();
        Assert.IsFalse(SettingsManager.Current.UseSoftwareRendering);
        Assert.AreEqual(PerformanceTierPreference.Balanced, SettingsManager.Current.PerformanceMode);
    }

    [TestMethod]
    [DataRow(-1340.5, 200.0)]
    [DataRow(360.0, -895.5)]
    [DataRow(-794.5, -112.5)]
    public void Bug563_SecondaryMonitorCoordinatesSurviveRestart(double x, double y)
    {
        using (var writer = new SettingsPersistenceService(_directory))
        {
            writer.Initialize();
            SettingsManager.Current.DynamicIslandLeft = x;
            SettingsManager.Current.DynamicIslandTop = y;
            SettingsManager.SetDesktopCardSettings(DesktopCardSettings.Default with { Left = x, Top = y });
            writer.Flush();
        }
        SettingsManager.ResetAll();
        using var reader = new SettingsPersistenceService(_directory);
        reader.Initialize();
        Assert.AreEqual(x, SettingsManager.Current.DynamicIslandLeft);
        Assert.AreEqual(y, SettingsManager.Current.DynamicIslandTop);
        Assert.AreEqual(x, SettingsManager.Current.DesktopCard.Left);
        Assert.AreEqual(y, SettingsManager.Current.DesktopCard.Top);
        var invalid = new AppSettings { DynamicIslandLeft = double.NaN, DynamicIslandTop = double.NegativeInfinity }.Normalize();
        Assert.IsNull(invalid.DynamicIslandLeft);
        Assert.IsNull(invalid.DynamicIslandTop);
        var incomplete = new AppSettings { DynamicIslandTop = 45 }.Normalize();
        Assert.IsNull(incomplete.DynamicIslandTop);
    }

    [TestMethod]
    public void Bug135_ManualGapSurvivesRestartAndResetsWithItsSurface()
    {
        using (var writer = new SettingsPersistenceService(_directory))
        {
            writer.Initialize();
            SettingsManager.Current.Position = TaskbarBarPosition.Center;
            SettingsManager.Current.TaskbarBarSlotCenter = 925d / 1920;
            SettingsManager.Current.TaskbarBarManualPadding = 5;
            writer.Flush();
        }
        SettingsManager.ResetAll();
        Assert.IsNull(SettingsManager.Current.TaskbarBarSlotCenter);
        using var reader = new SettingsPersistenceService(_directory);
        reader.Initialize();
        Assert.AreEqual(TaskbarBarPosition.Center, SettingsManager.Current.Position);
        Assert.AreEqual(925d / 1920, SettingsManager.Current.TaskbarBarSlotCenter);
        Assert.AreEqual(5, SettingsManager.Current.TaskbarBarManualPadding);
        var invalid = SettingsManager.Current.Clone();
        invalid.Position = TaskbarBarPosition.Auto;
        Assert.IsNull(invalid.Normalize().TaskbarBarSlotCenter);
        foreach (var value in new[] { -1, 0, 1, double.NaN, double.PositiveInfinity })
        {
            invalid.TaskbarBarSlotCenter = value;
            Assert.IsNull(invalid.TaskbarBarSlotCenter);
        }
    }

    [TestMethod]
    public void RoundTripPersistsAllFieldsAndStringEnums()
    {
        var settings = new AppSettings
        {
            Appearance = AppearanceSettings.Default with { FontWeight = 700, BackdropMode = ApplicationBackdropMode.Acrylic },
            TrayWheelBehavior = TrayWheelBehavior.Disabled,
            LyricsEnabled = false,
            TwoLineLyricsEnabled = true,
            LyricsSecondaryLine = new LyricsSecondaryLineSettings(
            [
                LyricsSecondaryLineMode.Romanization,
                LyricsSecondaryLineMode.Translation
            ]),
            TaskbarBarEnabled = false,
            TaskbarTargetMonitorDeviceIds = [@"\\.\DISPLAY1", @"\\.\DISPLAY2"],
            Position = TaskbarBarPosition.End,
            TaskbarBarBackgroundBlur = true,
            TaskbarBarManualPadding = 14,
            WindowMode = WindowMode.DynamicIsland,
            LayoutOrientationMode = LayoutOrientationMode.Vertical,
            LayoutLengthScalePercent = 115,
            LayoutThicknessScalePercent = 85,
            DynamicIslandBackgroundMode = DynamicIslandBackgroundMode.Transparent,
            TaskbarBarCrossAxisOffsetDip = -10,
            TaskbarBarAvoidIcons = false,
            TaskbarBarPositionLocked = true,
            DynamicIslandLeft = 120,
            DynamicIslandTop = 240,
            DynamicIslandEdge = DynamicIslandEdge.Right,
            DynamicIslandEdgeDocked = false,
            TaskbarExperience = new TaskbarExperienceSettings(
                true,
                true,
                TaskbarInformationDensity.Information,
                TaskbarContentLayout.CenteredStack,
                new TaskbarFullPanelSettings(true, false, true, false),
                TaskbarLengthMode.Fixed,
                444)
            {
                ComponentSpacingDip = 12,
                MediaTextAlignment = TaskbarMediaTextAlignment.Right,
                SpectrumVisible = false,
                PerformanceVisible = true,
                RhythmModeEnabled = false,
                CapsuleMotionMode = CapsuleMotionMode.Quiet,
                FullPanelEntryVisible = true,
                MediaFontSizePercent = 100,
                HoverControls = new TaskbarHoverControlsSettings(true, true, false, false, false),
                // 静置层组件顺序与"无媒体时保留"是列表字段：列表在记录生成的 ToString 里只打印类型名，
                // 因此只有真正写进文件再读回来才能证明它们被序列化了。
                // The rest-layer component order and the "kept without media" list are list fields, and a record's generated ToString prints
                // only their type name, so only a real write-then-read proves they are serialized at all.
                OutputDeviceVisible = true,
                VolumeVisible = true,
                FavoriteVisible = true,
                RestComponentOrder =
                [
                    TaskbarRestComponent.Volume,
                    TaskbarRestComponent.Favorite,
                    TaskbarRestComponent.Spectrum
                ],
                IdleComponents = [TaskbarRestComponent.Performance, TaskbarRestComponent.Volume]
            },
            Interaction = new GlobalInteractionSettings(
                PlayerClickAction.ActivateSource,
                PlayerClickAction.TogglePlayPause,
                WheelAction.SwitchMediaSource,
                InteractionModifier.RightMouseButton,
                WheelAction.OutputDevice,
                TrayClickAction.OpenSettings,
                TrayWheelBehavior.SwitchOutputDevice,
                TrayWheelBehavior.AdjustVolume,
                DisableWheelHints: false),
            TaskbarSurface = new ModeSurfaceSettings(PlayerSurfaceStyle.ThemeTint, 72, 12),
            LyricsTextAlignment = LyricsTextAlignment.Right,
            TrackChangeNotification = new TrackChangeNotificationSettings(
                true,
                true,
                7000,
                TrackChangeNotificationPosition.TopRight,
                NotificationTargetMode.ForegroundWindow,
                @"\\.\DISPLAY3"),
            SmtcSourceFilter = new SmtcSourceFilterSettings(true, ["QQMusic.exe", "Spotify.exe"]),
            QuickLaunch = new QuickLaunchSettings([
                new QuickLaunchEntry("player", "Player", QuickLaunchTargetKind.Executable, @"C:\Apps\Player.exe", "Player.One")]),
            SpectrumComponent = new SpectrumComponentSettings(7, 25, 180),
            PerformanceComponent = new PerformanceComponentSettings(
                [MetricKind.SystemCpu, MetricKind.ProcessMemory], 1800, true),
            Update = new UpdateSettings(
                AutoCheckEnabled: false,
                SkippedVersion: "1.2.0",
                LastCheckUtc: new DateTimeOffset(2026, 9, 16, 8, 30, 0, TimeSpan.Zero),
                LastCheckSucceeded: false),
            // 刻意带完整前缀的密文：证明 record struct（位置参数构造器）能被 STJ 往返，而不是默认值掩盖失败。
            // A full-prefixed cipher on purpose: proves the record struct (positional constructor) survives the STJ round trip
            // instead of a default value masking the failure.
            QQMusicFavorite = new QQMusicFavoriteSettings(true, "dpapi:v1:round-trip"),
            // 刻意取一个非默认的选项：默认值（跟随系统）即使序列化失败也会"看起来正确"。
            // A deliberately non-default option: the default (follow the system) would look correct even if serialization failed.
            InterfaceLanguage = InterfaceLanguage.TraditionalChinese
        };
        using (var writer = new SettingsPersistenceService(_directory)) { writer.Initialize(); SettingsManager.Replace(settings); writer.Flush(); }
        SettingsManager.ResetAll();
        using var reader = new SettingsPersistenceService(_directory);
        reader.Initialize();

        Assert.AreEqual(TrayWheelBehavior.Disabled, SettingsManager.Current.TrayWheelBehavior);
        CollectionAssert.AreEqual(
            new[] { LyricsSecondaryLineMode.Romanization, LyricsSecondaryLineMode.Translation },
            SettingsManager.Current.LyricsSecondaryLine.Order!.ToArray());
        Assert.AreEqual(WindowMode.Taskbar, SettingsManager.Current.WindowMode);
        Assert.AreEqual(DynamicIslandEdge.Right, SettingsManager.Current.DynamicIslandEdge);
        Assert.AreEqual(700, SettingsManager.Current.Appearance.FontWeight);
        Assert.AreEqual(120, SettingsManager.Current.DynamicIslandLeft);
        Assert.AreEqual(PlayerClickAction.ActivateSource, SettingsManager.Current.Interaction.ArtworkClickAction);
        Assert.AreEqual(PlayerClickAction.TogglePlayPause, SettingsManager.Current.Interaction.TextClickAction);
        Assert.AreEqual(WheelAction.SwitchMediaSource, SettingsManager.Current.Interaction.PrimaryWheelAction);
        Assert.AreEqual(WheelAction.OutputDevice, SettingsManager.Current.Interaction.ChordWheelAction);
        Assert.AreEqual(TrayWheelBehavior.SwitchOutputDevice, SettingsManager.Current.Interaction.TrayPrimaryWheelAction);
        Assert.AreEqual(TrayWheelBehavior.AdjustVolume, SettingsManager.Current.Interaction.TrayChordWheelAction);
        Assert.AreEqual(InteractionModifier.RightMouseButton, SettingsManager.Current.Interaction.Modifier);
        Assert.IsTrue(SettingsManager.Current.TaskbarExperience.HoverLayerEnabled);
        Assert.AreEqual(TaskbarInformationDensity.Information, SettingsManager.Current.TaskbarExperience.Density);
        Assert.AreEqual(new TaskbarFullPanelSettings(true, false, true, false), SettingsManager.Current.TaskbarExperience.FullPanel);
        Assert.AreEqual(TaskbarLengthMode.Fixed, SettingsManager.Current.TaskbarExperience.LengthMode);
        Assert.AreEqual(444, SettingsManager.Current.TaskbarExperience.FixedLengthDip);
        Assert.AreEqual(12, SettingsManager.Current.TaskbarExperience.ComponentSpacingDip);
        Assert.AreEqual(TaskbarMediaTextAlignment.Right, SettingsManager.Current.TaskbarExperience.MediaTextAlignment);
        Assert.IsFalse(SettingsManager.Current.TaskbarExperience.SpectrumVisible);
        Assert.IsFalse(SettingsManager.Current.TaskbarExperience.PerformanceVisible);
        Assert.IsFalse(SettingsManager.Current.TaskbarExperience.RhythmModeEnabled);
        Assert.AreEqual(CapsuleMotionMode.Quiet, SettingsManager.Current.TaskbarExperience.CapsuleMotionMode);
        Assert.IsTrue(SettingsManager.Current.TaskbarExperience.FullPanelEntryVisible);
        Assert.AreEqual(100, SettingsManager.Current.TaskbarExperience.MediaFontSizePercent);
        Assert.IsTrue(SettingsManager.Current.TaskbarExperience.OutputDeviceVisible);
        Assert.IsTrue(SettingsManager.Current.TaskbarExperience.VolumeVisible);
        Assert.IsTrue(SettingsManager.Current.TaskbarExperience.FavoriteVisible);
        CollectionAssert.AreEqual(
            new[]
            {
                TaskbarRestComponent.Volume,
                TaskbarRestComponent.Favorite,
                TaskbarRestComponent.Spectrum
            },
            SettingsManager.Current.TaskbarExperience.RestComponentOrder!.ToArray());
        CollectionAssert.AreEqual(
            new[]
            {
                TaskbarRestComponent.Volume
            },
            SettingsManager.Current.TaskbarExperience.IdleComponents!.ToArray());
        Assert.AreEqual(72, SettingsManager.Current.TaskbarSurface.BackgroundOpacityPercent);
        Assert.AreEqual(LyricsTextAlignment.Right, SettingsManager.Current.LyricsTextAlignment);
        CollectionAssert.AreEqual(
            new[] { @"\\.\DISPLAY1", @"\\.\DISPLAY2" },
            SettingsManager.Current.TaskbarTargetMonitorDeviceIds!.ToArray());
        Assert.IsNull(SettingsManager.Current.TaskbarTargetMonitorDeviceId);
        Assert.AreEqual(7000, SettingsManager.Current.TrackChangeNotification.DurationMilliseconds);
        Assert.AreEqual(TrackChangeNotificationPosition.TopRight, SettingsManager.Current.TrackChangeNotification.Position);
        Assert.AreEqual(NotificationTargetMode.ForegroundWindow, SettingsManager.Current.TrackChangeNotification.TargetMode);
        Assert.AreEqual(@"\\.\DISPLAY3", SettingsManager.Current.TrackChangeNotification.FixedMonitorDeviceId);
        Assert.IsTrue(SettingsManager.Current.SmtcSourceFilter.Enabled);
        CollectionAssert.AreEquivalent(
            new[] { "QQMusic.exe", "Spotify.exe" },
            SettingsManager.Current.SmtcSourceFilter.AllowedSourceIds!.ToArray());
        Assert.AreEqual("Player", SettingsManager.Current.QuickLaunch.Entries!.Single().DisplayName);
        // 柱数 7 低于新的下限 9，写入时被夹取；采样间隔 1800 ms 不在 0.5 秒网格上，被吸附到 2000 ms。
        // A bar count of seven is below the new minimum of nine and is clamped on write, and a 1800 ms interval does not sit
        // on the 0.5-second grid, so it snaps to 2000 ms.
        Assert.AreEqual(new SpectrumComponentSettings(9, 25, 180), SettingsManager.Current.SpectrumComponent);
        CollectionAssert.AreEqual(
            new[] { MetricKind.SystemCpu, MetricKind.ProcessMemory },
            SettingsManager.Current.PerformanceComponent.Metrics!.ToArray());
        Assert.AreEqual(2000, SettingsManager.Current.PerformanceComponent.RefreshIntervalMilliseconds);
        Assert.IsTrue(SettingsManager.Current.PerformanceComponent.OpenTaskManagerOnClick);
        Assert.IsFalse(SettingsManager.Current.Update.AutoCheckEnabled);
        Assert.AreEqual("1.2.0", SettingsManager.Current.Update.SkippedVersion);
        Assert.AreEqual(
            new DateTimeOffset(2026, 9, 16, 8, 30, 0, TimeSpan.Zero),
            SettingsManager.Current.Update.LastCheckUtc);
        Assert.IsFalse(SettingsManager.Current.Update.LastCheckSucceeded);
        Assert.IsTrue(SettingsManager.Current.QQMusicFavorite.Enabled);
        Assert.AreEqual("dpapi:v1:round-trip", SettingsManager.Current.QQMusicFavorite.CookieCipher);
        Assert.AreEqual(InterfaceLanguage.TraditionalChinese, SettingsManager.Current.InterfaceLanguage);
        var persisted = File.ReadAllText(reader.SettingsPath);
        // 断言取当前 schema 常量而不是写死的数字：版本号每升一级都要改七处断言，而这里要证明的是
        // "文件被按当前 schema 重写过"，不是某一个具体数字。
        // The assertion reads the current schema constant instead of a hardcoded number: a version bump would otherwise mean
        // editing seven assertions, while what this proves is "the file was rewritten at the current schema", not one number.
        StringAssert.Contains(persisted, $"\"schemaVersion\": {SettingsPersistenceService.CurrentSchemaVersion}");
        StringAssert.Contains(persisted, "\"Disabled\"");
        StringAssert.Contains(persisted, "\"TraditionalChinese\"");
    }

    [TestMethod]
    public void MissingFieldsUseDefaultsAndInvalidValuesNormalize()
    {
        // 缺字段取声明处的默认值，写坏的值由 Normalize() 夹回合法区间；显式写出的 null 不参与反序列化
        // （这五个字段在模型里是非空数值，JSON null 会让反序列化直接失败）。
        // A missing field takes the declared default and a corrupt one is clamped back into range by Normalize(); an explicit JSON null
        // is dropped before deserialization, because those five fields are non-nullable numbers in the model.
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            Path.Combine(_directory, "settings.json"),
            $"{{\"schemaVersion\":{SettingsPersistenceService.CurrentSchemaVersion},\"settings\":{{\"layoutLengthScalePercent\":999,\"layoutThicknessScalePercent\":null,\"taskbarBarCrossAxisOffsetDip\":-999,\"dynamicIslandLeft\":-1,\"windowMode\":\"bad\",\"trayWheelBehavior\":\"bad\"}}}}");
        using var service = new SettingsPersistenceService(_directory);
        service.Initialize();

        Assert.AreEqual(125, SettingsManager.Current.LayoutLengthScalePercent);
        Assert.AreEqual(100, SettingsManager.Current.LayoutThicknessScalePercent);
        Assert.AreEqual(-20, SettingsManager.Current.TaskbarBarCrossAxisOffsetDip);
        Assert.IsNull(SettingsManager.Current.DynamicIslandLeft);
        Assert.AreEqual(WindowMode.Taskbar, SettingsManager.Current.WindowMode);
        Assert.AreEqual(TrayWheelBehavior.AdjustVolume, SettingsManager.Current.TrayWheelBehavior);
        Assert.IsTrue(SettingsManager.Current.LyricsEnabled);
        Assert.AreEqual(GlobalInteractionSettings.Default, SettingsManager.Current.Interaction);
    }

    [TestMethod]
    public void LegacySingleTaskbarTargetNormalizesToExplicitSelection()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            Path.Combine(_directory, "settings.json"),
            $"{{\"schemaVersion\":{SettingsPersistenceService.CurrentSchemaVersion},\"settings\":{{\"taskbarTargetMonitorDeviceId\":\"  DISPLAY2  \"}}}}");
        using var service = new SettingsPersistenceService(_directory);
        service.Initialize();

        CollectionAssert.AreEqual(
            new[] { "DISPLAY2" },
            SettingsManager.Current.TaskbarTargetMonitorDeviceIds!.ToArray());
        Assert.IsNull(SettingsManager.Current.TaskbarTargetMonitorDeviceId);
    }

    [TestMethod]
    public void SettingsGlassCanStayOffAcrossThemeChangesAndReloadUntilAppearanceReset()
    {
        using var language = new LocalizationService();
        using (var writer = new SettingsPersistenceService(_directory))
        {
            writer.Initialize();
            Assert.IsTrue(SettingsManager.Current.Appearance.SettingsGlassEnabled);
            var page = new AppearanceViewModel(language);
            SettingsManager.SetAppearanceSettings(SettingsManager.Current.Appearance with { SettingsGlassEnabled = false });
            page.ApplicationThemeMode = ApplicationThemeMode.Dark;
            page.FontWeight = 700;
            Assert.IsFalse(SettingsManager.Current.Appearance.SettingsGlassEnabled);
            writer.Flush();
        }

        SettingsManager.ResetAll();
        Assert.IsTrue(SettingsManager.Current.Appearance.SettingsGlassEnabled);
        using var reader = new SettingsPersistenceService(_directory);
        reader.Initialize();
        Assert.IsFalse(SettingsManager.Current.Appearance.SettingsGlassEnabled);
        Assert.AreEqual(ApplicationThemeMode.Dark, SettingsManager.Current.Appearance.ApplicationThemeMode);
        Assert.AreEqual(700, SettingsManager.Current.Appearance.FontWeight);
        SettingsManager.ResetAppearance();
        Assert.IsTrue(SettingsManager.Current.Appearance.SettingsGlassEnabled);
    }

    [TestMethod]
    public void AppearanceAccentAndMaterialFieldsNormalizeWithoutRelyingOnMissingFields()
    {
        // 外观这三项是纯新增字段：文件里没有它们，因此必须是文档化的默认值（跟随系统、默认色、浓度 60%），
        // 而写坏的值必须在 `Normalize()` 里被夹回合法区间，不靠"缺字段恰好等于 0"这种巧合——浓度尤其危险：
        // 缺字段给的是 null，若按 0 处理会被夹到下限 30%，用户会看到与文档默认值不同的窗口。
        // These three appearance fields are purely additive: a file that lacks them must produce the documented defaults (follow the
        // system, the default colour, 60% concentration), and corrupt values must be clamped back into range rather than resting on the
        // coincidence that a missing field equals zero. The concentration is the dangerous one: a missing field hands over null, and
        // treating that as 0 would clamp to the 30% floor, so the window would not look like the documented default.
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            Path.Combine(_directory, "settings.json"),
            $"{{\"schemaVersion\":{SettingsPersistenceService.CurrentSchemaVersion},\"settings\":{{\"appearance\":{{\"latinFont\":\"SegoeUi\",\"cjkFont\":\"SystemDefault\",\"fontWeight\":700,\"playerForegroundMode\":\"Automatic\",\"enhancedReadability\":false,\"applicationThemeMode\":\"Dark\",\"backdropMode\":\"Acrylic\"}}}}}}");
        using var service = new SettingsPersistenceService(_directory);
        service.Initialize();

        var loaded = SettingsManager.Current.Appearance.Normalize();
        Assert.IsTrue(loaded.SettingsGlassEnabled);
        Assert.AreEqual(ApplicationBackdropMode.Acrylic, loaded.BackdropMode);
        Assert.AreEqual(700, loaded.FontWeight);
        Assert.AreEqual(AccentColorMode.System, loaded.AccentColorMode);
        Assert.AreEqual(AppearanceSettings.DefaultAccentColorHex, loaded.AccentColor);
        Assert.AreEqual(
            AppearanceSettings.DefaultBackdropTintOpacityPercent,
            loaded.ResolveBackdropTintOpacityPercent());

        var corrupt = (AppearanceSettings.Default with
        {
            AccentColor = "not-a-colour",
            BackdropTintOpacityPercent = 900
        }).Normalize();
        Assert.AreEqual(AppearanceSettings.DefaultAccentColorHex, corrupt.AccentColor);
        Assert.AreEqual(
            AppearanceSettings.MaximumBackdropTintOpacityPercent,
            corrupt.ResolveBackdropTintOpacityPercent());

        // 自选色按规范写法回写：大小写与是否带 # 都会被统一，避免同一颜色在文件里出现两种写法。
        // A custom colour is written back in its canonical form: case and the leading # are unified, so one colour never appears
        // in two spellings in the file.
        var custom = (AppearanceSettings.Default with
        {
            AccentColorMode = AccentColorMode.Custom,
            AccentColor = "7c3aed",
            BackdropTintOpacityPercent = 1
        }).Normalize();
        Assert.AreEqual("#7C3AED", custom.AccentColor);
        Assert.AreEqual(
            AppearanceSettings.MinimumBackdropTintOpacityPercent,
            custom.ResolveBackdropTintOpacityPercent());
    }

    [TestMethod]
    [DataRow("not-json")]
    [DataRow("""{"schemaVersion":SCHEMA}""")]
    [DataRow("""{"schemaVersion":SCHEMA,"settings":null}""")]
    public void CorruptMainRecoversBackupAtTheCurrentSchemaAndQuarantinesMain(string contents)
    {
        Directory.CreateDirectory(_directory);
        var main = Path.Combine(_directory, "settings.json");
        File.WriteAllText(main, contents.Replace("SCHEMA", SettingsPersistenceService.CurrentSchemaVersion.ToString()));
        File.WriteAllText(
            main + ".bak",
            $"{{\"schemaVersion\":{SettingsPersistenceService.CurrentSchemaVersion},\"settings\":{{\"lyricsEnabled\":false}}}}");
        using var service = new SettingsPersistenceService(_directory);
        service.Initialize();

        Assert.IsFalse(SettingsManager.Current.LyricsEnabled, "损坏的主文件必须回退到当前编号的备份。");
        Assert.IsTrue(Directory.GetFiles(_directory, "settings.json.invalid-*").Length == 1);
        Assert.IsTrue(File.Exists(main));
    }

    [TestMethod]
    public void UnsupportedSchemaIsQuarantinedAndDefaultsAreWritten()
    {
        Directory.CreateDirectory(_directory);
        var main = Path.Combine(_directory, "settings.json");
        File.WriteAllText(main, "{\"schemaVersion\":99,\"settings\":{\"lyricsEnabled\":false}}");
        using var service = new SettingsPersistenceService(_directory);
        service.Initialize();

        Assert.IsTrue(SettingsManager.Current.LyricsEnabled);
        Assert.IsTrue(Directory.GetFiles(_directory, "settings.json.unsupported-*").Length == 1);
        StringAssert.Contains(File.ReadAllText(main), $"\"schemaVersion\": {SettingsPersistenceService.CurrentSchemaVersion}");
    }

    /// <summary>
    /// 编号不同的设置文件整份不读取：文件改名留档（不删除），内存里是内置默认值，磁盘上随即写回当前编号的新文件。
    /// 取 14 作为样本是刻意的——1.1.1 写出的就是 14，它比当前编号"大"，因此这条用例同时证明了拦截不是靠"编号太小"。
    /// A settings file with a different number is not read at all: the file is renamed and kept (never deleted), memory holds the
    /// built-in defaults, and a fresh file at the current number is written straight away. The sample number 14 is deliberate —
    /// 1.1.1 wrote 14, which is larger than the current number, so this also proves the rejection is not "the number was too small".
    /// </summary>
    [TestMethod]
    public void PreviousSchemaIsQuarantinedAndNeverRead()
    {
        Directory.CreateDirectory(_directory);
        var main = Path.Combine(_directory, "settings.json");
        File.WriteAllText(
            main,
            "{\"schemaVersion\":14,\"settings\":{\"lyricsEnabled\":false,\"interfaceLanguage\":\"TraditionalChinese\",\"windowMode\":\"DynamicIsland\",\"launchAtStartup\":false}}");

        using var service = new SettingsPersistenceService(_directory);
        service.Initialize();

        Assert.IsTrue(SettingsManager.Current.LyricsEnabled, "旧编号文件里的取值不得参与读取。");
        Assert.AreEqual(InterfaceLanguage.System, SettingsManager.Current.InterfaceLanguage);
        Assert.AreEqual(WindowMode.Taskbar, SettingsManager.Current.WindowMode);
        // BUG-235: a quarantined payload is not a fresh install or consent to register.
        Assert.IsFalse(SettingsManager.Current.LaunchAtStartup);
        Assert.IsTrue(service.RecoveredStartupUnknown);
        Assert.IsFalse(service.ShouldApplyStartupRegistration);

        var quarantined = Directory.GetFiles(_directory, "settings.json.unsupported-*");
        Assert.AreEqual(1, quarantined.Length, "旧文件必须改名留档，而不是被删除。");
        StringAssert.Contains(
            File.ReadAllText(quarantined[0]),
            "\"schemaVersion\":14",
            "留档文件仍应是用户原来那份内容，可以手工找回。");
        StringAssert.Contains(File.ReadAllText(main), $"\"schemaVersion\": {SettingsPersistenceService.CurrentSchemaVersion}");
    }

    [TestMethod]
    public void StaleBackupInAnOlderSchemaIsNotUsed()
    {
        Directory.CreateDirectory(_directory);
        var main = Path.Combine(_directory, "settings.json");
        File.WriteAllText(main, "not-json");
        File.WriteAllText(main + ".bak", "{\"schemaVersion\":14,\"settings\":{\"lyricsEnabled\":false}}");
        using var service = new SettingsPersistenceService(_directory);
        service.Initialize();

        Assert.IsTrue(
            SettingsManager.Current.LyricsEnabled,
            "编号不同的备份不得顶上主文件：宁可回到默认值，也不要读一份读不准的旧设置。");
        Assert.AreEqual(1, Directory.GetFiles(_directory, "settings.json.invalid-*").Length);
    }

    /// <summary>
    /// 已经是当前编号的文件在加载后**不被重写**：每次启动都重写用户文件，除了一次多余的磁盘写入，还会把文件里
    /// 那些无关的空白与顺序抹掉，让"用户自己改过什么"再也看不出来。
    /// A file that already carries the current number is **not rewritten** on load: rewriting the user's file on every start costs a
    /// needless write and erases the incidental spacing and ordering that show what the user changed by hand.
    /// </summary>
    [TestMethod]
    public void CurrentSchemaFileIsLeftUntouchedOnLoad()
    {
        Directory.CreateDirectory(_directory);
        var main = Path.Combine(_directory, "settings.json");
        var original = $"{{\"schemaVersion\":{SettingsPersistenceService.CurrentSchemaVersion},   \"settings\":{{\"lyricsEnabled\":false}}}}";
        File.WriteAllText(main, original);

        using var service = new SettingsPersistenceService(_directory);
        service.Initialize();

        Assert.IsFalse(SettingsManager.Current.LyricsEnabled, "当前编号的文件必须被读取。");
        Assert.AreEqual(original, File.ReadAllText(main), "当前编号的文件不得在加载时被重写。");
    }

    [TestMethod]
    public void FullPanelPresetsAndInvalidAllHiddenValueNormalizePredictably()
    {
        Assert.AreEqual(new TaskbarFullPanelSettings(true, true, false, false), TaskbarFullPanelSettings.Compact);
        Assert.AreEqual(new TaskbarFullPanelSettings(true, true, true, false), TaskbarFullPanelSettings.Full);
        Assert.AreEqual(
            TaskbarFullPanelSettings.Compact,
            new TaskbarFullPanelSettings(false, false, false, false).Normalize());
        Assert.AreEqual(
            TaskbarFullPanelSettings.Compact,
            new TaskbarFullPanelSettings(false, false, false, true).Normalize());
        Assert.AreEqual(
            new TaskbarFullPanelSettings(true, false, true, false),
            new TaskbarFullPanelSettings(true, false, true, true).Normalize());
    }

    [TestMethod]
    public void InvalidNotificationValuesNormalizeToSafeDefaults()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            Path.Combine(_directory, "settings.json"),
            $"{{\"schemaVersion\":{SettingsPersistenceService.CurrentSchemaVersion},\"settings\":{{\"trackChangeNotification\":{{\"enabled\":true,\"showWhenFullscreen\":false,\"durationMilliseconds\":60000,\"position\":\"bad\",\"targetMode\":99,\"fixedMonitorDeviceId\":\"  DISPLAY2  \"}}}}}}");

        using var service = new SettingsPersistenceService(_directory);
        service.Initialize();

        Assert.IsTrue(SettingsManager.Current.TrackChangeNotification.Enabled);
        Assert.AreEqual(10000, SettingsManager.Current.TrackChangeNotification.DurationMilliseconds);
        Assert.AreEqual(TrackChangeNotificationPosition.BottomLeft, SettingsManager.Current.TrackChangeNotification.Position);
        Assert.AreEqual(NotificationTargetMode.Fixed, SettingsManager.Current.TrackChangeNotification.TargetMode);
        Assert.AreEqual("DISPLAY2", SettingsManager.Current.TrackChangeNotification.FixedMonitorDeviceId);
    }

    [TestMethod]
    public void PartialSectionsUseDocumentedDefaults()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            Path.Combine(_directory, "settings.json"),
            $"{{\"schemaVersion\":{SettingsPersistenceService.CurrentSchemaVersion},\"settings\":{{\"trackChangeNotification\":{{\"enabled\":true}}}}}}");

        using var service = new SettingsPersistenceService(_directory);
        service.Initialize();

        Assert.IsTrue(SettingsManager.Current.TrackChangeNotification.Enabled);
        Assert.IsFalse(SettingsManager.Current.TrackChangeNotification.ShowWhenFullscreen);
        Assert.AreEqual(1000, SettingsManager.Current.TrackChangeNotification.DurationMilliseconds);
        Assert.AreEqual(TrackChangeNotificationPosition.BottomLeft, SettingsManager.Current.TrackChangeNotification.Position);
        Assert.AreEqual(NotificationTargetMode.Fixed, SettingsManager.Current.TrackChangeNotification.TargetMode);
        Assert.AreEqual(TaskbarLengthMode.FollowContent, SettingsManager.Current.TaskbarExperience.LengthMode);
        Assert.AreEqual(TaskbarExperienceSettings.Default.FixedLengthDip, SettingsManager.Current.TaskbarExperience.FixedLengthDip);
    }

    [TestMethod]
    public void MissingSectionsTakeTheirDeclaredDefaultsInsteadOfBeingInferredAsOff()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            Path.Combine(_directory, "settings.json"),
            $"{{\"schemaVersion\":{SettingsPersistenceService.CurrentSchemaVersion},\"settings\":{{\"taskbarExperience\":{{\"density\":\"Information\"}}}}}}");

        using var service = new SettingsPersistenceService(_directory);
        service.Initialize();

        Assert.AreEqual(TaskbarInformationDensity.Information, SettingsManager.Current.TaskbarExperience.Density);
        Assert.IsTrue(
            SettingsManager.Current.Update.AutoCheckEnabled,
            "文件里没有更新设置时必须取默认值（自动检查开启），而不是被推断成关闭。");
        Assert.AreEqual(UpdateSettings.Default, SettingsManager.Current.Update);
        Assert.AreEqual(SmtcSourceFilterSettings.Default, SettingsManager.Current.SmtcSourceFilter);
        Assert.AreEqual(SpectrumComponentSettings.Default, SettingsManager.Current.SpectrumComponent);
        CollectionAssert.AreEqual(
            PerformanceComponentSettings.Default.Metrics!.ToArray(),
            SettingsManager.Current.PerformanceComponent.Metrics!.ToArray());
        Assert.AreEqual(2500, SettingsManager.Current.PerformanceComponent.RefreshIntervalMilliseconds);
    }

    /// <summary>
    /// 偏离网格的取值由各自的 Normalize 吸附与夹取，与文件编号无关；未定义的枚举值回落到柱状图。
    /// Off-grid values are snapped and clamped by their own Normalize regardless of the file's number, and an undefined enum value
    /// falls back to bars.
    /// </summary>
    [TestMethod]
    public void OffGridSpectrumAndFontWeightValuesAreSnappedAndClamped()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            Path.Combine(_directory, "settings.json"),
            $"{{\"schemaVersion\":{SettingsPersistenceService.CurrentSchemaVersion},\"settings\":{{\"appearance\":{{\"fontWeight\":350}},\"spectrumComponent\":{{\"bandCount\":3,\"refreshRateHz\":25,\"sensitivityPercent\":7}},\"performanceComponent\":{{\"metrics\":[\"SystemCpu\"],\"refreshIntervalMilliseconds\":250}}}}}}");

        using var service = new SettingsPersistenceService(_directory);
        service.Initialize();

        var spectrum = SettingsManager.Current.SpectrumComponent;
        Assert.AreEqual(SpectrumComponentSettings.MinimumBandCount, spectrum.BandCount, "柱数 3 必须抬到下限 9。");
        Assert.AreEqual(25, spectrum.RefreshRateHz);
        Assert.AreEqual(10, spectrum.SensitivityPercent, "灵敏度 7 必须抬到步进下限 10。");
        Assert.AreEqual(500, SettingsManager.Current.PerformanceComponent.RefreshIntervalMilliseconds, "250 毫秒必须吸附到 0.5 秒网格。");
        Assert.AreEqual(400, SettingsManager.Current.Appearance.FontWeight, "350 必须吸附到最近的真实字重 400。");
        Assert.AreEqual(
            SpectrumStyle.Bars,
            (new SpectrumComponentSettings(12, 20, 100) { Style = (SpectrumStyle)99 }).Normalize().Style,
            "未定义的样式值回落到柱状图。");
    }

    [TestMethod]
    public void ResetExtraFeaturesKeepsCurrentQuickLaunchEvenWithAnOlderDefaultsSnapshot()
    {
        var previous = new QuickLaunchEntry("old", "Old", QuickLaunchTargetKind.Executable, @"C:\Apps\Old.exe");
        var current = new QuickLaunchEntry("player", "Player", QuickLaunchTargetKind.Executable, @"C:\Apps\Player.exe");
        SettingsManager.SetUserDefaults(new AppSettings { QuickLaunch = new QuickLaunchSettings([previous]) });
        SettingsManager.SetQuickLaunchSettings(new QuickLaunchSettings([current]));
        SettingsManager.ResetExtraFeatures();
        Assert.AreEqual(current, SettingsManager.Current.QuickLaunch.Entries!.Single());

        // Removing a quick-launch entry is also a choice. An old snapshot must not revive it.
        SettingsManager.SetQuickLaunchSettings(new QuickLaunchSettings([]));
        SettingsManager.ResetExtraFeatures();
        Assert.AreEqual(0, SettingsManager.Current.QuickLaunch.Entries!.Count);
    }

    /// <summary>
    /// 「我的默认设置」快照保存、读回与清除。 / User defaults round trip and reject incompatible schema versions.
    /// </summary>
    [TestMethod]
    public void UserDefaultsSnapshotRoundTripsAndAnOlderSchemaIsIgnored()
    {
        Directory.CreateDirectory(_directory);
        using var service = new SettingsPersistenceService(_directory);
        service.Initialize();

        SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with { SpectrumVisible = false };
        Assert.IsNull(service.SaveCurrentAsUserDefaults());
        Assert.IsNotNull(SettingsManager.UserDefaults);
        var snapshot = service.LoadUserDefaults();
        Assert.IsNotNull(snapshot);
        Assert.IsFalse(snapshot!.TaskbarExperience.SpectrumVisible);

        // 重置现在回到用户快照而不是内置默认值。
        // A reset now lands on the user snapshot rather than the built-in defaults.
        SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with { SpectrumVisible = true };
        SettingsManager.ResetExtraFeatures();
        Assert.IsFalse(
            SettingsManager.Current.TaskbarExperience.SpectrumVisible,
            "重置必须回到用户保存的默认设置。");

        // 旧编号的快照：不读取、改名留档，页面据此显示"未保存"。
        var snapshotPath = Path.Combine(_directory, "user-defaults.json");
        File.WriteAllText(snapshotPath, "{\"schemaVersion\":14,\"settings\":{\"lyricsEnabled\":false}}");
        Assert.IsNull(service.LoadUserDefaults(), "旧编号的快照不得被读成当前默认值。");
        Assert.AreEqual(1, Directory.GetFiles(_directory, "user-defaults.json.unsupported-*").Length);

        Assert.IsNull(service.ClearUserDefaults());
        Assert.IsNull(SettingsManager.UserDefaults);
        SettingsManager.ResetExtraFeatures();
        Assert.IsTrue(
            SettingsManager.Current.TaskbarExperience.SpectrumVisible,
            "清除快照之后重置必须回到程序内置默认值。");
    }
    [TestMethod]
    public void Bug600_NewPlacementPersistsAndLegacyWindowHintsCannotActivateIt()
    {
        Assert.AreEqual(WindowMode.Taskbar, new AppSettings { WindowMode = WindowMode.DynamicIsland }.Normalize().WindowMode);
        Assert.AreEqual(CapsuleHost.Taskbar, new AppSettings { CapsulePlacement = (CapsuleHost)999 }.Normalize().CapsulePlacement);
        foreach (var host in new[] { CapsuleHost.Island, CapsuleHost.Ball, CapsuleHost.Taskbar })
        {
            using (var writer = new SettingsPersistenceService(_directory))
            {
                writer.Initialize();
                SettingsManager.Current.CapsulePlacement = host;
                writer.Flush();
            }
            SettingsManager.ResetAll();
            using var reader = new SettingsPersistenceService(_directory);
            reader.Initialize();
            Assert.AreEqual(host, SettingsManager.Current.CapsulePlacement);
            Assert.AreEqual(host == CapsuleHost.Taskbar ? WindowMode.Taskbar : WindowMode.DynamicIsland, SettingsManager.Current.WindowMode);
        }
    }

    [TestMethod]
    public void Bug600_PlacementIsIndependentOfSettingsTabAndSupportsUndo()
    {
        SettingsManager.Replace(new AppSettings());
        var vm = new DisplayModesViewModel(new FakeDisplayMonitorService(), new TaskbarLengthConstraintsService(), new LocalizationService());
        vm.SwitchToTaskbarModeCommand.Execute(null);
        vm.ChooseCapsuleHostCommand.Execute(CapsuleHost.Island);
        Assert.IsTrue(vm.IsTaskbarMode);
        Assert.IsFalse(vm.IsTaskbarHostingActive);
        vm.ChooseCapsuleHostCommand.Execute(CapsuleHost.Ball);
        Assert.AreEqual(CapsuleHost.Ball, vm.CapsulePlacement);
        Assert.IsTrue(vm.Edits.CanUndo(SettingsResetScope.DisplayModes));
        vm.Edits.Undo(SettingsResetScope.DisplayModes);
        Assert.AreEqual(CapsuleHost.Island, vm.CapsulePlacement);
        SettingsManager.ResetLayout();
        Assert.AreEqual(CapsuleHost.Taskbar, vm.CapsulePlacement);
    }

    [STATestMethod]
    public void Bug626_ExternalDockRefreshesOpenPlacementControlsAndHint()
    {
        SettingsManager.Replace(new AppSettings());
        using var localization = new LocalizationService();
        var vm = new DisplayModesViewModel(new FakeDisplayMonitorService(), new TaskbarLengthConstraintsService(), localization);
        var taskbar = new RadioButton();
        var options = new StackPanel();
        var hint = new TextBlock();
        taskbar.SetBinding(RadioButton.IsCheckedProperty, new Binding(nameof(vm.CapsulePlacement))
        {
            Source = vm, Mode = BindingMode.OneWay, Converter = new GenericEnumToBooleanConverter(),
            ConverterParameter = nameof(CapsuleHost.Taskbar)
        });
        options.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(vm.IsTaskbarHostingActive))
            { Source = vm, Converter = new BooleanToVisibilityConverter() });
        hint.SetBinding(TextBlock.TextProperty, new Binding(nameof(vm.PlacementHint)) { Source = vm });
        try
        {
            vm.ChooseCapsuleHostCommand.Execute(CapsuleHost.Ball);
            Assert.AreEqual(false, taskbar.IsChecked);
            Assert.AreEqual(Visibility.Collapsed, options.Visibility);
            Assert.AreEqual(Translations.Get("DisplayModes.Host.Ball"), hint.Text);

            // DynamicIslandWindow.ReturnToTaskbar changes the settings directly.
            SettingsManager.Current.TaskbarBarEnabled = true;
            SettingsManager.Current.CapsulePlacement = CapsuleHost.Taskbar;
            Assert.AreEqual(true, taskbar.IsChecked);
            Assert.AreEqual(Visibility.Visible, options.Visibility);
            Assert.AreEqual(Translations.Get("DisplayModes.Host.Taskbar"), hint.Text);

            SettingsManager.Replace(new AppSettings { CapsulePlacement = CapsuleHost.Island });
            Assert.AreEqual(false, taskbar.IsChecked);
            Assert.AreEqual(Visibility.Collapsed, options.Visibility);
            Assert.AreEqual(Translations.Get("DisplayModes.Host.Island"), hint.Text);
        }
        finally
        {
            BindingOperations.ClearAllBindings(taskbar);
            BindingOperations.ClearAllBindings(options);
            BindingOperations.ClearAllBindings(hint);
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
            SettingsManager.SettingsChanged -= typeof(DisplayModesViewModel)
                .GetMethod("OnSettingsChanged", instance)!.CreateDelegate<EventHandler<SettingsChangedEventArgs>>(vm);
            SettingsManager.DesktopCardSettingsChanged -= typeof(DisplayModesViewModel)
                .GetMethod("OnDesktopCardSettingsChanged", instance)!.CreateDelegate<EventHandler>(vm);
        }
    }

    [TestMethod]
    public void UnimplementedDisplayModeSelectionDoesNotChangeRuntimeModeOrTaskbarSettings()
    {
        SettingsManager.Replace(new AppSettings());
        var viewModel = new DisplayModesViewModel(new FakeDisplayMonitorService(), new TaskbarLengthConstraintsService(), new LocalizationService());
        var original = SettingsManager.Current.TaskbarExperience;

        viewModel.SwitchToFloatingBallModeCommand.Execute(null);
        viewModel.HoverLayerEnabled = true;

        Assert.IsTrue(viewModel.IsFloatingBallMode);
        Assert.IsTrue(viewModel.IsUnimplementedMode);
        Assert.AreEqual(WindowMode.Taskbar, SettingsManager.Current.WindowMode);
        Assert.AreEqual(original, SettingsManager.Current.TaskbarExperience);
    }

    [TestMethod]
    public void DisplayModesProtectsLastFullPanelGroupAndRecognizesPresets()
    {
        SettingsManager.Replace(new AppSettings
        {
            TaskbarExperience = TaskbarExperienceSettings.Default with
            {
                FullPanel = new TaskbarFullPanelSettings(true, false, false, false)
            }
        });
        var viewModel = new DisplayModesViewModel(new FakeDisplayMonitorService(), new TaskbarLengthConstraintsService(), new LocalizationService());

        viewModel.FullPanelMediaInfoVisible = false;
        Assert.IsTrue(viewModel.FullPanelMediaInfoVisible);
        Assert.IsFalse(viewModel.CanToggleFullPanelMediaInfo);

        viewModel.FullPanelMediaControlsVisible = true;
        viewModel.FullPanelMediaInfoVisible = false;
        Assert.IsFalse(viewModel.FullPanelMediaInfoVisible);
        Assert.AreEqual("自定义", viewModel.FullPanelLayoutStatus);

        viewModel.FullPanelMediaInfoVisible = true;
        Assert.AreEqual("紧凑", viewModel.FullPanelLayoutStatus);
        viewModel.FullPanelAudioControlsVisible = true;
        Assert.AreEqual("完整", viewModel.FullPanelLayoutStatus);

        viewModel.ApplyCompactFullPanelPresetCommand.Execute(null);
        Assert.AreEqual("紧凑", viewModel.FullPanelLayoutStatus);
        viewModel.ApplyFullFullPanelPresetCommand.Execute(null);
        Assert.AreEqual("完整", viewModel.FullPanelLayoutStatus);
    }

    [TestMethod]
    public void Bug144_SecondaryCornerCanBePreparedWhileOffAndFollowsTheRuntimeDisplay()
    {
        SettingsManager.Replace(new AppSettings());
        var monitors = new FakeDisplayMonitorService();
        var vm = new DisplayModesViewModel(monitors, new TaskbarLengthConstraintsService(), new LocalizationService());
        vm.SwitchToDesktopCardModeCommand.Execute(null);
        var initial = SettingsManager.Current.DesktopCard;
        string inactive = vm.SecondaryCornerHint;
        var topLeft = SecondaryMonitorCorner.TopLeft;
        vm.DesktopCardAutoShowSecondaryCorner = topLeft;
        Assert.AreEqual(initial with { AutoShowSecondaryCorner = topLeft }, SettingsManager.Current.DesktopCard);
        StringAssert.Contains(vm.SecondaryTargetSummary, "1920 × 1080");
        StringAssert.Contains(vm.SecondaryTargetSummary, Translations.Get("DisplayModes.SecondaryCorner.TopLeft"));
        vm.Edits.Undo(SettingsResetScope.DesktopCard);
        Assert.AreEqual(initial, SettingsManager.Current.DesktopCard);

        vm.DesktopCardAutoShowOnSecondaryFullscreen = true;
        string enabled = vm.SecondaryCornerHint;
        Assert.AreNotEqual(inactive, enabled);
        SettingsManager.SetDesktopCardSettings(SettingsManager.Current.DesktopCard with { IsOpen = true });
        Assert.AreEqual(Translations.Get("DisplayModes.SecondaryCorner.Manual"), vm.SecondaryCornerHint);
        var snapshot = SettingsManager.Current.DesktopCard;
        var primary = Monitor("DISPLAY1", true);
        monitors.Replace(primary);
        Assert.AreEqual(Translations.Get("DisplayModes.SecondaryCorner.Waiting"), vm.SecondaryCornerHint);
        Assert.IsFalse(vm.SecondaryTargetSummary.Contains("1920", StringComparison.Ordinal));
        var secondary = Monitor("DISPLAY3", false) with { MonitorArea = new Rect(-1080, 363, 1080, 1920) };
        monitors.Replace(primary, secondary, Monitor("DISPLAY4", false));
        StringAssert.Contains(vm.SecondaryTargetSummary, "1080 × 1920");
        Assert.AreEqual(snapshot, SettingsManager.Current.DesktopCard);
    }

    [TestMethod]
    public void Bug133_SingleScreenSelectionPreservesTheReconnectChoiceUntilExplicitlyChanged()
    {
        SettingsManager.Replace(new AppSettings { TaskbarTargetMonitorDeviceIds = ["DISPLAY7"] });
        var monitors = new FakeDisplayMonitorService();
        var vm = new DisplayModesViewModel(monitors, new TaskbarLengthConstraintsService(), new LocalizationService());
        var first = vm.TaskbarMonitorOptions.Single(item => item.DeviceId == "DISPLAY1");
        var offline = vm.TaskbarMonitorOptions.Single(item => item.DeviceId == "DISPLAY7");
        Assert.IsTrue(vm.UsesPrimaryFallback);
        Assert.IsFalse(offline.CanToggle);
        vm.ShowOnlyOnMonitor(offline);
        Assert.AreEqual("DISPLAY7", SettingsManager.Current.TaskbarTargetMonitorDeviceIds!.Single());
        monitors.Refresh();
        first.IsSelected = true;
        vm.ShowOnlyOnMonitor(first);
        Assert.IsTrue(vm.UsesPrimaryFallback, "An element from before hot-plug cannot overwrite the selection.");
        var second = vm.TaskbarMonitorOptions.Single(item => item.DeviceId == "DISPLAY2");
        vm.ShowOnlyOnMonitor(second);
        Assert.IsFalse(vm.UsesPrimaryFallback);
        Assert.AreEqual("DISPLAY2", SettingsManager.Current.TaskbarTargetMonitorDeviceIds!.Single());
        Assert.IsFalse(second.CanToggle);
        vm.ShowOnlyOnMonitor(second);
        Assert.IsTrue(vm.Edits.CanUndo(SettingsResetScope.DisplayModes));
        vm.Edits.Undo(SettingsResetScope.DisplayModes);
        Assert.IsTrue(vm.UsesPrimaryFallback);
        Assert.AreEqual("DISPLAY7", SettingsManager.Current.TaskbarTargetMonitorDeviceIds!.Single());
    }

    [TestMethod]
    public void DisplayModesUpdatesIndependentNotificationAndTaskbarTargets()
    {
        SettingsManager.Replace(new AppSettings());
        var viewModel = new DisplayModesViewModel(new FakeDisplayMonitorService(), new TaskbarLengthConstraintsService(), new LocalizationService());

        viewModel.TrackChangeNotificationEnabled = true;
        viewModel.ShowTrackChangeNotificationWhenFullscreen = true;
        viewModel.TrackChangeNotificationDurationSeconds = 6;
        viewModel.TrackChangeNotificationPosition = TrackChangeNotificationPosition.TopCenter;
        viewModel.TrackChangeNotificationTargetMode = NotificationTargetMode.Fixed;
        viewModel.TrackChangeNotificationFixedMonitorDeviceId = "DISPLAY2";
        var primary = viewModel.TaskbarMonitorOptions.Single(option => option.DeviceId == "DISPLAY1");
        var secondary = viewModel.TaskbarMonitorOptions.Single(option => option.DeviceId == "DISPLAY2");
        secondary.IsSelected = true;

        Assert.AreEqual("DISPLAY2", SettingsManager.Current.TrackChangeNotification.FixedMonitorDeviceId);
        CollectionAssert.AreEqual(
            new[] { "DISPLAY1", "DISPLAY2" },
            SettingsManager.Current.TaskbarTargetMonitorDeviceIds!.ToArray());
        Assert.IsNull(SettingsManager.Current.TaskbarTargetMonitorDeviceId);
        Assert.IsTrue(primary.CanToggle);
        primary.IsSelected = false;
        CollectionAssert.AreEqual(
            new[] { "DISPLAY2" },
            SettingsManager.Current.TaskbarTargetMonitorDeviceIds!.ToArray());
        Assert.IsFalse(secondary.CanToggle);
        secondary.IsSelected = false;
        Assert.IsTrue(secondary.IsSelected);
        Assert.IsFalse(viewModel.MonitorOptions.Any(option =>
            option.DeviceId == TaskbarTargetPolicy.LegacyAllTaskbarsDeviceId));
        Assert.AreEqual(6000, SettingsManager.Current.TrackChangeNotification.DurationMilliseconds);
        Assert.AreEqual(TrackChangeNotificationPosition.TopCenter, SettingsManager.Current.TrackChangeNotification.Position);
        Assert.IsTrue(SettingsManager.Current.TrackChangeNotification.ShowWhenFullscreen);
        Assert.IsTrue(viewModel.CanSelectTrackChangeNotificationMonitor);
    }

    [TestMethod]
    public void DisplayModesClampsFixedLengthToLiveTaskbarRange()
    {
        SettingsManager.Replace(new AppSettings());
        var constraints = new TaskbarLengthConstraintsService();
        constraints.Update(280, 520);
        var viewModel = new DisplayModesViewModel(new FakeDisplayMonitorService(), constraints, new LocalizationService());

        viewModel.TaskbarWidthMode = TaskbarLengthMode.Fixed;
        viewModel.FixedTaskbarLengthDip = 900;

        Assert.IsTrue(viewModel.UsesFixedTaskbarLength);
        Assert.AreEqual(520, viewModel.FixedTaskbarLengthDip);
        Assert.AreEqual(520, SettingsManager.Current.TaskbarExperience.FixedLengthDip);

        constraints.Update(320, 460);
        Assert.AreEqual(320, viewModel.FixedTaskbarLengthMinimum);
        Assert.AreEqual(460, viewModel.FixedTaskbarLengthMaximum);
    }

    [TestMethod]
    public void ResetScopesOnlyChangeTheirOwnedFields()
    {
        SettingsManager.Replace(new AppSettings
        {
            LyricsEnabled = false,
            Appearance = AppearanceSettings.Default with { FontWeight = 700 },
            WindowMode = WindowMode.DynamicIsland,
            DynamicIslandLeft = 50
        });
        SettingsManager.ResetGeneral();
        Assert.IsFalse(SettingsManager.Current.LyricsEnabled);
        Assert.AreEqual(700, SettingsManager.Current.Appearance.FontWeight);
        Assert.AreEqual(WindowMode.Taskbar, SettingsManager.Current.WindowMode);
        SettingsManager.ResetLayout();
        Assert.AreEqual(WindowMode.Taskbar, SettingsManager.Current.WindowMode);
        Assert.AreEqual(700, SettingsManager.Current.Appearance.FontWeight);
        SettingsManager.ResetAppearance();
        Assert.AreEqual(AppearanceSettings.Default, SettingsManager.Current.Appearance);

        SettingsManager.Current.Interaction = GlobalInteractionSettings.Default with
        {
            PrimaryWheelAction = WheelAction.SwitchMediaSource
        };
        SettingsManager.Current.TrayWheelBehavior = TrayWheelBehavior.Disabled;
        SettingsManager.ResetInteraction();
        Assert.AreEqual(GlobalInteractionSettings.Default, SettingsManager.Current.Interaction);
        Assert.AreEqual(TrayWheelBehavior.Disabled, SettingsManager.Current.TrayWheelBehavior);

        SettingsManager.Current.TaskbarExperience = TaskbarExperienceSettings.Default with
        {
            FullPanel = TaskbarFullPanelSettings.Compact
        };
        SettingsManager.Current.TrackChangeNotification = TrackChangeNotificationSettings.Default with { Enabled = true };
        SettingsManager.Current.TaskbarTargetMonitorDeviceIds = ["DISPLAY2"];
        SettingsManager.ResetDisplayModes();
        Assert.AreEqual(TaskbarFullPanelSettings.Compact, SettingsManager.Current.TaskbarExperience.FullPanel);
        SettingsManager.ResetFullPanel();
        Assert.AreEqual(TaskbarFullPanelSettings.Full, SettingsManager.Current.TaskbarExperience.FullPanel);
        Assert.IsTrue(SettingsManager.Current.TrackChangeNotification.Enabled);
        Assert.AreEqual(0, SettingsManager.Current.TaskbarTargetMonitorDeviceIds?.Count ?? 0);
        SettingsManager.Current.SmtcSourceFilter = new SmtcSourceFilterSettings(true, ["player"]);
        SettingsManager.Current.QuickLaunch = new QuickLaunchSettings([
            new QuickLaunchEntry("player", "Player", QuickLaunchTargetKind.AppUserModelId, "Player.App!App")]);
        SettingsManager.Current.SpectrumComponent = new SpectrumComponentSettings(3, 8, 250);
        SettingsManager.Current.PerformanceComponent = new PerformanceComponentSettings([MetricKind.SystemGpu], 900, true);
        var performance = SettingsManager.Current.PerformanceComponent;
        SettingsManager.ResetExtraFeatures();
        Assert.AreEqual(TrackChangeNotificationSettings.Default, SettingsManager.Current.TrackChangeNotification);
        Assert.AreEqual(SmtcSourceFilterSettings.Default, SettingsManager.Current.SmtcSourceFilter);
        Assert.AreEqual("Player", SettingsManager.Current.QuickLaunch.Entries!.Single().DisplayName);
        Assert.AreEqual(SpectrumComponentSettings.Default, SettingsManager.Current.SpectrumComponent);
        // The retired performance component has no controls on Media & Notifications.
        Assert.AreEqual(MetricKind.SystemGpu, SettingsManager.Current.PerformanceComponent.Metrics!.Single());
        Assert.AreEqual(performance.RefreshIntervalMilliseconds, SettingsManager.Current.PerformanceComponent.RefreshIntervalMilliseconds);
        Assert.IsTrue(SettingsManager.Current.PerformanceComponent.OpenTaskManagerOnClick);
    }

    [TestMethod]
    public void DebounceAndFlushPersistLatestValue()
    {
        using var service = new SettingsPersistenceService(_directory, TimeSpan.FromMilliseconds(50));
        service.Initialize();
        SettingsManager.Current.LyricsEnabled = false;
        SettingsManager.Current.LyricsEnabled = true;
        Thread.Sleep(150);
        var text = File.ReadAllText(service.SettingsPath);
        StringAssert.Contains(text, "\"lyricsEnabled\": true");
    }

    [TestMethod]
    public void CommentAndTrailingCommaInCurrentSettingsCanBeLoaded()
    {
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "settings.json");
        var source = $$"""
            {
                // User-edited settings
                "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}},
                "settings": { "layoutLengthScalePercent": 110, },
            }
            """;
        File.WriteAllText(path, source);
        using (var service = new SettingsPersistenceService(_directory))
        {
            service.Initialize();
            Assert.AreEqual(110, SettingsManager.Current.LayoutLengthScalePercent);
        }
        Assert.AreEqual(source, File.ReadAllText(path));
    }

    [TestMethod]
    public void ShutdownPreservesTheBackupAfterAnExplicitFlush()
    {
        string path = Path.Combine(_directory, "settings.json");
        using (var service = new SettingsPersistenceService(_directory, TimeSpan.FromSeconds(30)))
        {
            service.Initialize();
            var original = File.ReadAllText(path);
            SettingsManager.Current.LyricsEnabled = !SettingsManager.Current.LyricsEnabled;
            service.Flush();
            Assert.AreNotEqual(original, File.ReadAllText(path));
            Assert.AreEqual(original, File.ReadAllText(path + ".bak"));
        }
        Assert.AreNotEqual(File.ReadAllText(path), File.ReadAllText(path + ".bak"));
    }

    [TestMethod]
    public void LockedSettingsFileCanBeRetriedWithoutLeavingTemporaryFiles()
    {
        using var service = new SettingsPersistenceService(_directory, TimeSpan.FromSeconds(30));
        service.Initialize();
        string path = service.SettingsPath;
        var old = File.ReadAllText(path);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            SettingsManager.Current.LyricsEnabled = !SettingsManager.Current.LyricsEnabled;
            service.Flush();
            Assert.AreEqual(old, File.ReadAllText(path));
            Assert.AreEqual(0, Directory.GetFiles(_directory, "*.tmp").Length);
        }
        service.Flush();
        Assert.AreNotEqual(old, File.ReadAllText(path));
    }

    [TestMethod]
    public void SaveFailureKeepsInMemorySettings()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_directory)!);
        File.WriteAllText(_directory, "blocks-directory-creation");
        using var service = new SettingsPersistenceService(_directory);
        service.Initialize();
        SettingsManager.Current.LyricsEnabled = false;
        service.Flush();
        Assert.IsFalse(SettingsManager.Current.LyricsEnabled);
        Assert.IsTrue(service.SaveFailed);
    }

    [TestMethod]
    public async Task FailedWritesStayVisibleUntilRetryPersistsNewestChange_Bug115()
    {
        using var service = new SettingsPersistenceService(_directory, TimeSpan.FromMinutes(5));
        service.Initialize();
        var changes = new List<bool>();
        service.SaveStatusChanged += (_, _) => changes.Add(service.SaveFailed);
        using (File.Open(service.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            SettingsManager.Current.LyricsEnabled = false;
            await service.FlushAsync();
            Assert.IsTrue(service.SaveFailed);
            SettingsManager.Current.LyricsEnabled = true;
            SettingsManager.Current.TaskbarBarAvoidIcons = !SettingsManager.Current.TaskbarBarAvoidIcons;
            await service.FlushAsync();
            Assert.IsTrue(service.SaveFailed);
        }
        bool expected = SettingsManager.Current.TaskbarBarAvoidIcons;
        await service.FlushAsync();
        Assert.IsFalse(service.SaveFailed);
        CollectionAssert.AreEqual(new[] { true, false }, changes);
        service.Dispose();
        using var reopened = new SettingsPersistenceService(_directory);
        reopened.Initialize();
        Assert.IsTrue(SettingsManager.Current.LyricsEnabled);
        Assert.AreEqual(expected, SettingsManager.Current.TaskbarBarAvoidIcons);
    }

    [TestMethod]
    public void ResetEventsRefreshSingletonViewModelState()
    {
        SettingsManager.Replace(new AppSettings { WindowMode = WindowMode.DynamicIsland, LayoutLengthScalePercent = 125 });
        var viewModel = new LayoutViewModel();
        var layoutEvents = 0;
        EventHandler<LayoutSettingsChangedEventArgs> handler = (_, _) => layoutEvents++;
        SettingsManager.LayoutSettingsChanged += handler;
        try
        {
            SettingsManager.ResetLayout();
            Assert.AreEqual(WindowMode.Taskbar, viewModel.CurrentWindowMode);
            Assert.AreEqual(100, viewModel.LayoutLengthScalePercent);
            Assert.AreEqual(1, layoutEvents);
        }
        finally { SettingsManager.LayoutSettingsChanged -= handler; }
    }

    [TestMethod]
    public void CapsuleMotionModeAndIntensityRoundTripAndNormalize()
    {
        using (var writer = new SettingsPersistenceService(_directory))
        {
            writer.Initialize();
            SettingsManager.SetTaskbarExperienceSettings(TaskbarExperienceSettings.Default with
            {
                CapsuleMotionMode = CapsuleMotionMode.Quiet,
                CapsuleMotionIntensityPercent = 134
            });
            writer.Flush();
        }

        SettingsManager.ResetAll();
        using var reader = new SettingsPersistenceService(_directory);
        reader.Initialize();

        Assert.AreEqual(CapsuleMotionMode.Quiet, SettingsManager.Current.TaskbarExperience.CapsuleMotionMode);
        Assert.AreEqual(130, SettingsManager.Current.TaskbarExperience.CapsuleMotionIntensityPercent);

        var invalidMode = (TaskbarExperienceSettings.Default with { CapsuleMotionMode = (CapsuleMotionMode)99 }).Normalize();
        Assert.AreEqual(CapsuleMotionMode.KineticStage, invalidMode.CapsuleMotionMode);

        var zeroNormalized = (TaskbarExperienceSettings.Default with { CapsuleMotionIntensityPercent = 0 }).Normalize();
        Assert.AreEqual(100, zeroNormalized.CapsuleMotionIntensityPercent);

        var lowNormalized = (TaskbarExperienceSettings.Default with { CapsuleMotionIntensityPercent = 10 }).Normalize();
        Assert.AreEqual(30, lowNormalized.CapsuleMotionIntensityPercent);

        var highNormalized = (TaskbarExperienceSettings.Default with { CapsuleMotionIntensityPercent = 240 }).Normalize();
        Assert.AreEqual(150, highNormalized.CapsuleMotionIntensityPercent);
    }

    [DataTestMethod]
    [DataRow(null, CapsuleBackgroundMode.Transparent)]
    [DataRow("1.4.3", CapsuleBackgroundMode.FrostedGlass)]
    [DataRow("2.0.5", CapsuleBackgroundMode.SolidColor)]
    [DataRow("2.0.6", CapsuleBackgroundMode.AlbumColor)]
    [DataRow("2.0.7", CapsuleBackgroundMode.Transparent)]
    [DataRow("2.1.0", CapsuleBackgroundMode.SolidColor)]
    public void Bug484_ExistingInstallationOpensThePlayerWithoutChangingItsCapsule(
        string? lastSeen, CapsuleBackgroundMode material)
    {
        using (var fresh = new SettingsPersistenceService(_directory))
        {
            fresh.Initialize();
            Assert.IsTrue(ConnectionPanelStatePolicy.ShouldShowFirstRunOnboardingCard(fresh.IsFirstRun, false));
            SettingsManager.SetTaskbarExperienceSettings(SettingsManager.Current.TaskbarExperience with
            {
                CapsuleBackgroundMode = material,
                CapsuleSolidColor = "#C33240",
                CapsuleSolidOpacityPercent = 57,
                CapsuleAlbumOpacityPercent = 65
            });
            SettingsManager.SetUpdateSettings(SettingsManager.Current.Update with { LastSeenVersion = lastSeen });
            fresh.Flush();
        }

        SettingsManager.Replace(new AppSettings());
        using var reopened = new SettingsPersistenceService(_directory);
        reopened.Initialize();
        Assert.IsFalse(ConnectionPanelStatePolicy.ShouldShowFirstRunOnboardingCard(reopened.IsFirstRun, false));
        Assert.AreEqual(lastSeen, SettingsManager.Current.Update.LastSeenVersion);
        var capsule = SettingsManager.Current.TaskbarExperience;
        Assert.AreEqual(material, capsule.CapsuleBackgroundMode);
        Assert.AreEqual("#C33240", capsule.CapsuleSolidColor);
        Assert.AreEqual(57, capsule.CapsuleSolidOpacityPercent);
        Assert.AreEqual(65, capsule.CapsuleAlbumOpacityPercent);
        Assert.IsFalse(Enum.IsDefined(typeof(PanelOnboardingBannerMode), "PostUpdate"),
            "Opening a player after an upgrade must have no second route into the old color promotion.");
    }

    [TestMethod]
    public void BrandNewInstallPersistsPromoParityDefaultsAndMarksFirstRunOnlyOnce()
    {
        using (var firstLaunch = new SettingsPersistenceService(_directory))
        {
            firstLaunch.Initialize();
            Assert.IsTrue(firstLaunch.IsFirstRun, "全新目录首次加载必须标记为首次启动。");

            var current = SettingsManager.Current;
            Assert.AreEqual(PlayerClickAction.OpenFullPanel, current.Interaction.ArtworkClickAction);
            Assert.AreEqual(PlayerClickAction.OpenFullPanel, current.Interaction.TextClickAction);
            Assert.AreEqual(WheelAction.CurrentApplicationVolume, current.Interaction.PrimaryWheelAction);
            Assert.AreEqual(InteractionModifier.Shift, current.Interaction.Modifier);
            Assert.AreEqual(WheelAction.PreviousNext, current.Interaction.ChordWheelAction);
            Assert.AreEqual(TrayWheelBehavior.AdjustVolume, current.Interaction.TrayPrimaryWheelAction);
            Assert.AreEqual(TrayWheelBehavior.SwitchOutputDevice, current.Interaction.TrayChordWheelAction);
            Assert.AreEqual(TrayWheelBehavior.AdjustVolume, current.TrayWheelBehavior);

            Assert.AreEqual(TaskbarBarPosition.Auto, current.Position);
            Assert.IsTrue(current.TaskbarBarBackgroundBlur);
            Assert.AreEqual(34, current.FullPanelPresentation.CoverRevolutionSeconds);
            Assert.AreEqual(0.5, current.FullPanelPresentation.CausticsMaterial.Speed, 0.0001);
            Assert.IsTrue(current.QQMusicFavorite.Enabled);
            Assert.IsNull(current.QQMusicFavorite.CookieCipher);

            Assert.IsFalse(current.TaskbarExperience.HoverLayerEnabled);
            Assert.IsTrue(current.TaskbarExperience.FullLayerEnabled);
            Assert.IsFalse(current.TaskbarExperience.FullPanelEntryVisible);
            Assert.IsFalse(current.TaskbarExperience.PerformanceVisible);
            Assert.AreEqual(5, current.TaskbarExperience.ComponentSpacingDip);
            Assert.IsTrue(current.TaskbarExperience.RhythmModeEnabled);
            Assert.AreEqual(CapsuleMotionMode.KineticStage, current.TaskbarExperience.CapsuleMotionMode);
            Assert.AreEqual(125, current.TaskbarExperience.MediaFontSizePercent);
            Assert.AreEqual(TaskbarContentLayout.CompactInline, current.TaskbarExperience.ContentLayout);
            Assert.AreEqual(285, current.TaskbarExperience.FixedLengthDip);
            Assert.AreEqual(TaskbarHoverControlsSettings.Default, current.TaskbarExperience.HoverControls);

            Assert.AreEqual(LyricsTextAlignment.Left, current.LyricsTextAlignment);
            Assert.AreEqual(SpectrumStyle.MirroredBars, current.SpectrumComponent.Style);
            Assert.AreEqual(30, current.SpectrumComponent.RefreshRateHz);
            Assert.AreEqual(18, current.SpectrumComponent.ContentHeightDip);

            Assert.AreEqual(AccentColorMode.FollowArtwork, current.Appearance.AccentColorMode);
            Assert.AreEqual(ApplicationBackdropMode.FluentSolid, current.Appearance.BackdropMode);
            Assert.AreEqual(200, current.Appearance.FontWeight);
            Assert.AreEqual("#00D2FF", current.Appearance.AccentColor);
            Assert.AreEqual(55, current.Appearance.ResolveBackdropTintOpacityPercent());
            Assert.AreEqual(new ModeSurfaceSettings(PlayerSurfaceStyle.Automatic, 65, 10), current.TaskbarSurface);
            Assert.AreEqual(new ModeSurfaceSettings(PlayerSurfaceStyle.Automatic, 70, 12), current.DynamicIslandSurface);
        }

        using var secondLaunch = new SettingsPersistenceService(_directory);
        secondLaunch.Initialize();
        Assert.IsFalse(secondLaunch.IsFirstRun, "已存在设置文件后的二次启动不得再触发首次引导。");
    }

    [TestMethod]
    public void ExistingV1SettingsFileLoadsUntouchedAndPreservesUserChoices()
    {
        Directory.CreateDirectory(_directory);
        var main = Path.Combine(_directory, "settings.json");
        var v1Json = $$"""
            {
              "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}},
              "settings": {
                "appearance": {
                  "latinFont": "Inter",
                  "cjkFont": "NotoSansSc",
                  "fontWeight": 400,
                  "playerForegroundMode": "Automatic",
                  "enhancedReadability": false,
                  "applicationThemeMode": "Automatic",
                  "backdropMode": "Mica",
                  "accentColorMode": "System",
                  "accentColor": "#0078D4",
                  "backdropTintOpacityPercent": 60
                },
                "trayWheelBehavior": "SwitchOutputDevice",
                "lyricsTextAlignment": "Center",
                "taskbarExperience": {
                  "hoverLayerEnabled": true,
                  "fullLayerEnabled": true,
                  "density": "Balanced",
                  "contentLayout": "AdaptiveStack",
                  "fullPanel": {
                    "mediaInfoVisible": true,
                    "mediaControlsVisible": true,
                    "audioControlsVisible": true,
                    "lyricsVisible": false
                  },
                  "lengthMode": "FollowContent",
                  "fixedLengthDip": 360,
                  "componentSpacingDip": 12,
                  "performanceVisible": true,
                  "rhythmModeEnabled": false,
                  "capsuleMotionMode": "Quiet",
                  "fullPanelEntryVisible": true,
                  "mediaFontSizePercent": 100
                },
                "interaction": {
                  "artworkClickAction": "TogglePlayPause",
                  "textClickAction": "ActivateSource",
                  "primaryWheelAction": "PreviousNext",
                  "modifier": "Shift",
                  "chordWheelAction": "SwitchMediaSource",
                  "trayClickAction": "OpenAudioControl",
                  "trayPrimaryWheelAction": "SwitchOutputDevice",
                  "trayChordWheelAction": "AdjustVolume",
                  "disableWheelHints": false
                },
                "spectrumComponent": {
                  "bandCount": 9,
                  "refreshRateHz": 20,
                  "sensitivityPercent": 100,
                  "style": "Bars",
                  "contentHeightDip": 26
                }
              }
            }
            """;
        File.WriteAllText(main, v1Json);

        using var service = new SettingsPersistenceService(_directory);
        service.Initialize();

        Assert.IsFalse(service.IsFirstRun, "升级自已有 V1.0 配置文件不得判定为首次安装。");
        Assert.AreEqual(v1Json, File.ReadAllText(main), "既有 schemaVersion=2 配置文件不得在加载时被改写。");

        var current = SettingsManager.Current;
        Assert.AreEqual(AccentColorMode.System, current.Appearance.AccentColorMode);
        Assert.AreEqual(TrayWheelBehavior.SwitchOutputDevice, current.TrayWheelBehavior);
        Assert.AreEqual(LyricsTextAlignment.Center, current.LyricsTextAlignment);
        Assert.IsTrue(current.TaskbarExperience.HoverLayerEnabled);
        Assert.IsTrue(current.TaskbarExperience.FullPanelEntryVisible);
        Assert.IsFalse(current.TaskbarExperience.PerformanceVisible, "已下线的任务栏性能监测必须在归一化时强制关闭。");
        Assert.AreEqual(12, current.TaskbarExperience.ComponentSpacingDip);
        Assert.IsFalse(current.TaskbarExperience.RhythmModeEnabled);
        Assert.AreEqual(CapsuleMotionMode.Quiet, current.TaskbarExperience.CapsuleMotionMode);
        Assert.AreEqual(100, current.TaskbarExperience.MediaFontSizePercent);
        Assert.AreEqual(TaskbarContentLayout.AdaptiveStack, current.TaskbarExperience.ContentLayout);
        Assert.AreEqual(PlayerClickAction.TogglePlayPause, current.Interaction.ArtworkClickAction);
        Assert.AreEqual(PlayerClickAction.ActivateSource, current.Interaction.TextClickAction);
        Assert.AreEqual(WheelAction.PreviousNext, current.Interaction.PrimaryWheelAction);
        Assert.AreEqual(WheelAction.SwitchMediaSource, current.Interaction.ChordWheelAction);
        Assert.AreEqual(TrayWheelBehavior.SwitchOutputDevice, current.Interaction.TrayPrimaryWheelAction);
        Assert.AreEqual(TrayWheelBehavior.AdjustVolume, current.Interaction.TrayChordWheelAction);
        Assert.AreEqual(SpectrumStyle.Bars, current.SpectrumComponent.Style);
        Assert.AreEqual(20, current.SpectrumComponent.RefreshRateHz);
    }

    [TestMethod]
    public void ResetDisplayModesClearsManualPaddingAndPlacementChangesNotifyLayout()
    {
        SettingsManager.Replace(new AppSettings());
        var layoutEvents = 0;
        EventHandler<LayoutSettingsChangedEventArgs> handler = (_, _) => layoutEvents++;
        SettingsManager.LayoutSettingsChanged += handler;
        try
        {
            SettingsManager.Current.Position = TaskbarBarPosition.End;
            Assert.AreEqual(1, layoutEvents, "修改停靠位置必须触发 LayoutSettingsChanged。");

            SettingsManager.Current.TaskbarBarManualPadding = 48;
            Assert.AreEqual(2, layoutEvents, "修改手动偏移必须触发 LayoutSettingsChanged。");

            SettingsManager.ResetDisplayModes();
            Assert.AreEqual(TaskbarBarPosition.Auto, SettingsManager.Current.Position);
            Assert.AreEqual(0, SettingsManager.Current.TaskbarBarManualPadding, "重置显示模式必须同步清空手动偏移。");
        }
        finally
        {
            SettingsManager.LayoutSettingsChanged -= handler;
        }
    }

    private static DisplayMonitorInfo Monitor(string id, bool primary) =>
        new(id, id, primary, new Rect(0, 0, 1920, 1080), new Rect(0, 0, 1920, 1040), 96, 96);

    private sealed class FakeDisplayMonitorService : IDisplayMonitorService
    {
        private IReadOnlyList<DisplayMonitorInfo> _monitors =
            [Monitor("DISPLAY1", true), Monitor("DISPLAY2", false)];

        public event EventHandler? MonitorsChanged;

        public IReadOnlyList<DisplayMonitorInfo> GetMonitors() => _monitors;

        public void Replace(params DisplayMonitorInfo[] monitors)
        {
            _monitors = monitors;
            Refresh();
        }

        public void Refresh() => MonitorsChanged?.Invoke(this, EventArgs.Empty);

        public DisplayMonitorInfo? ResolveFixedMonitor(string? deviceId) =>
            DisplayTargetPolicy.ResolveFixed(_monitors, deviceId);

        public DisplayMonitorInfo? ResolveNotificationMonitor(NotificationTargetMode mode, string? fixedDeviceId) =>
            ResolveFixedMonitor(fixedDeviceId);

        public bool IsForegroundWindowFullscreen() => false;
    }
}
