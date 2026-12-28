using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.ViewModels.Pages;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>BUG-103 只恢复指定范围的偏好。 / BUG-103 scoped resets must preserve unrelated preferences and personal data.</summary>
[TestClass]
[DoNotParallelize]
public sealed class SettingsResetBoundaryTests
{
    private readonly AppSettings _original = SettingsManager.Current.Clone();
    private readonly AppSettings? _defaults = SettingsManager.UserDefaults;

    [TestInitialize]
    public void SetUp()
    {
        SettingsManager.SetUserDefaults(null);
        SettingsManager.Replace(new AppSettings
        {
            TaskbarExperience = TaskbarExperienceSettings.Default with
            {
                MediaFontSizePercent = 87,
                SpectrumVisible = false,
                FullPanel = TaskbarFullPanelSettings.Compact,
                CapsuleProgressSeekEnabled = false
            },
            DesktopCard = new DesktopCardSettings(IsOpen: true, Topmost: false),
            FullPanelPresentation = new() { LyricDrumEnabled = false, FocusBilingualEnabled = true, Compact = true },
            LaunchAtStartup = false,
            QQMusicFavorite = new(false, "qq-current"),
            NetEaseFavorite = new(false, "cloud-current")
        });
        SettingsManager.SetLyricTimingOffset("song", 12);
        SettingsManager.SetPlayerLyricTimingOffset("player", -5);
    }

    [TestCleanup]
    public void TearDown()
    {
        SettingsManager.SetUserDefaults(_defaults);
        SettingsManager.Replace(_original);
    }

    [STATestMethod]
    public void DetachedCapsulePreviewsChangesAndSavesOnlyItsOwnSettingsOnDismiss()
    {
        var before = SettingsManager.Current.TaskbarExperience;
        (int Width, int Opacity) preview = default;
        int docked = 0;
        FloatingCapsuleSettingsWindow Open() => new(true, (w, o) => preview = (w, o), () => docked++);
        var panel = Open();
        panel.WidthSlider.Value = 492;
        panel.OpacitySlider.Value = 72;
        Assert.AreEqual((492, 72), preview);
        Assert.AreEqual(before, SettingsManager.Current.TaskbarExperience);
        SettingsManager.SetTaskbarExperienceSettings(before with { MediaFontSizePercent = 116 });
        panel.DismissButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Assert.AreEqual(0, docked);
        Assert.AreEqual(before with { MediaFontSizePercent = 116, FloatingCapsuleWidth = 492, FloatingCapsuleOpacityPercent = 72 },
            SettingsManager.Current.TaskbarExperience);
        panel = Open();
        Assert.AreEqual(492d, panel.WidthSlider.Value);
        Assert.AreEqual(72d, panel.OpacitySlider.Value);
        panel.ResetButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Assert.AreEqual((384, 100), preview);
        panel.DockButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Assert.AreEqual(1, docked);
        Assert.AreEqual(before with { MediaFontSizePercent = 116 }, SettingsManager.Current.TaskbarExperience);
    }

    [TestMethod]
    [DataRow(CapsuleHost.Island, CapsuleHost.Taskbar)]
    [DataRow(CapsuleHost.Ball, CapsuleHost.Island)]
    public void Bug625_HostAloneCanRestoreBuiltInOrPersonalPlacementAndUndo(CapsuleHost current, CapsuleHost target)
    {
        var scope = SettingsResetScope.DisplayModes;
        SettingsManager.Replace(new AppSettings { CapsulePlacement = current, TaskbarBarEnabled = false });
        if (target != CapsuleHost.Taskbar)
            SettingsManager.SetUserDefaults(new AppSettings { CapsulePlacement = target });

        Assert.IsTrue(SettingsManager.CanReset(scope));
        var plan = new SurfaceResetPlan(scope);
        Assert.IsTrue(plan.HasSelection);
        Assert.AreEqual("Common.Group.ScreenAndPlacement", plan.Groups.Single().LabelKey);
        var history = new SurfaceEditHistory();
        Assert.IsTrue(history.Reset(plan));
        Assert.AreEqual(target, SettingsManager.Current.CapsulePlacement);
        Assert.AreEqual(target == CapsuleHost.Taskbar ? WindowMode.Taskbar : WindowMode.DynamicIsland, SettingsManager.Current.WindowMode);
        Assert.IsFalse(SettingsManager.Current.TaskbarBarEnabled);
        Assert.IsFalse(SettingsManager.CanReset(scope));

        history.Undo(scope);
        Assert.AreEqual(current, SettingsManager.Current.CapsulePlacement);
        Assert.AreEqual(WindowMode.DynamicIsland, SettingsManager.Current.WindowMode);
        Assert.IsFalse(SettingsManager.Current.TaskbarBarEnabled);
    }

    [TestMethod]
    public void Bug625_ExternalDockDuringConfirmationOnlyBlocksSelectedPlacement()
    {
        SettingsManager.Current.CapsulePlacement = CapsuleHost.Ball;
        var plan = new SurfaceResetPlan(SettingsResetScope.DisplayModes);
        var history = new SurfaceEditHistory();
        SettingsManager.Current.CapsulePlacement = CapsuleHost.Taskbar;
        Assert.IsFalse(history.Reset(plan));
        Assert.IsFalse(SettingsManager.Current.TaskbarExperience.CapsuleProgressSeekEnabled);

        plan.Groups.Single(group => group.LabelKey == "Common.Group.ScreenAndPlacement").Selected = false;
        Assert.IsTrue(history.Reset(plan));
        Assert.IsTrue(SettingsManager.Current.TaskbarExperience.CapsuleProgressSeekEnabled);
        Assert.AreEqual(CapsuleHost.Taskbar, SettingsManager.Current.CapsulePlacement);
    }

    [TestMethod]
    public void Bug137_CancelAStaleGroupAndKeepTheNewPositionAndExistingUndo()
    {
        var history = new SurfaceEditHistory();
        var scope = SettingsResetScope.DisplayModes;
        history.Edit(scope, () => SettingsManager.Current.TaskbarDock = (TaskbarBarPosition.End, 16, null));
        var plan = new SurfaceResetPlan(scope);
        CollectionAssert.AreEquivalent(new[] { "Settings.Capsule.Progress", "Common.Group.ScreenAndPlacement" },
            plan.Groups.Select(group => group.LabelKey).ToArray());
        history.Edit(scope, () => SettingsManager.Current.TaskbarDock = (TaskbarBarPosition.Center, 5, 0.42));
        Assert.IsFalse(history.Reset(plan));
        Assert.AreEqual(5, SettingsManager.Current.TaskbarBarManualPadding);
        Assert.IsFalse(SettingsManager.Current.TaskbarExperience.CapsuleProgressSeekEnabled);
        Assert.IsTrue(history.CanUndo(scope));
        history.Undo(scope);
        Assert.AreEqual(16, SettingsManager.Current.TaskbarBarManualPadding);
    }

    [TestMethod]
    public void Bug137_ApplyOnlyReviewedGroupsToCurrentDataAndUndoInOneStep()
    {
        var scope = SettingsResetScope.DisplayModes;
        var history = new SurfaceEditHistory();
        var current = SettingsManager.Current;
        current.TaskbarDock = (TaskbarBarPosition.Center, 5, 0.42);
        current.TaskbarTargetMonitorDeviceIds = ["Screen 2"];
        current.TaskbarExperience = current.TaskbarExperience with
        {
            IdleComponents = [], ComponentSpacingDip = 14, CapsuleSolidColor = "#AABBCC",
            FloatingCapsuleWidth = 480, FloatingCapsuleOpacityPercent = 70,
            GameModeEnabled = true, GameCapsule = new(GameCapsuleStyle.Full, true, true, true), GameCapsulePosition = new(.17, .32),
            TaskbarCornerEnabled = true, FullscreenCapsuleClickable = true, FullscreenPosition = new(0, 1),
            FullscreenCapsuleKeepPaused = true, FullscreenCapsuleMotion = true, FullscreenCapsuleCompact = true,
            CapsuleMotionIntensityPercent = 60, VolumeVisible = true, HoverLayerEnabled = !current.TaskbarExperience.HoverLayerEnabled
        };
        var plan = new SurfaceResetPlan(scope);
        Assert.AreEqual(9, plan.Groups.Count);
        foreach (var group in plan.Groups) group.Selected = false;
        Assert.IsFalse(plan.HasSelection);
        Assert.IsFalse(history.Reset(plan));
        foreach (var group in plan.Groups)
            group.Selected = group.LabelKey is "Settings.Capsule.Taskbar" or "Settings.Capsule.Arrangement";
        current.TaskbarBarManualPadding = 71;
        current.TaskbarBarEnabled = false;
        current.TaskbarExperience = current.TaskbarExperience with { VolumeVisible = false, MediaFontSizePercent = 116 };
        SettingsManager.SetLyricTimingOffset("newer", -9);
        var atConfirmation = current.Clone();
        Assert.IsTrue(history.Reset(plan));
        var saved = SettingsManager.Current;
        Assert.AreEqual(TaskbarExperienceSettings.Default.CapsuleSolidColor, saved.TaskbarExperience.CapsuleSolidColor);
        Assert.IsFalse(saved.TaskbarExperience.GameModeEnabled);
        Assert.AreEqual(default(GameCapsuleOptions), saved.TaskbarExperience.GameCapsule);
        Assert.AreEqual(new FullscreenCapsulePosition(1, 0), saved.TaskbarExperience.GameCapsulePosition);
        Assert.IsFalse(saved.TaskbarExperience.TaskbarCornerEnabled);
        Assert.IsFalse(saved.TaskbarExperience.FullscreenCapsuleClickable);
        Assert.IsFalse(saved.TaskbarExperience.FullscreenCapsuleKeepPaused);
        Assert.IsFalse(saved.TaskbarExperience.FullscreenCapsuleMotion);
        Assert.IsFalse(saved.TaskbarExperience.FullscreenCapsuleCompact);
        Assert.IsNull(saved.TaskbarExperience.FullscreenPosition);
        Assert.AreEqual(100, saved.TaskbarExperience.FloatingCapsuleOpacityPercent);
        Assert.AreEqual(384, saved.TaskbarExperience.FloatingCapsuleWidth);
        Assert.AreEqual(TaskbarExperienceSettings.Default.ComponentSpacingDip, saved.TaskbarExperience.ComponentSpacingDip);
        Assert.AreEqual(0, saved.TaskbarExperience.IdleComponents!.Count);
        Assert.AreEqual(71, saved.TaskbarBarManualPadding);
        Assert.AreEqual(116, saved.TaskbarExperience.MediaFontSizePercent);
        Assert.IsFalse(saved.TaskbarBarEnabled);
        Assert.IsFalse(saved.TaskbarExperience.VolumeVisible);
        Assert.IsTrue(history.CanUndo(scope));
        history.Undo(scope);
        Assert.IsFalse(SettingsResetPolicy.CanRestoreSurface(scope, atConfirmation, SettingsManager.Current));
        Assert.AreEqual(-9, SettingsManager.Current.LyricTimingOffsets["newer"]);
        Assert.IsFalse(history.CanUndo(scope));
    }

    [TestMethod]
    public void Bug137_ResetUsesTheReviewedPersonalDefaultsAndProtectsTheOtherSurface()
    {
        var scope = SettingsResetScope.DesktopCard;
        var history = new SurfaceEditHistory();
        SettingsManager.SetUserDefaults(new AppSettings { DesktopCard = new(Left: -720, Top: 10, Scale: 1.3) });
        var plan = new SurfaceResetPlan(scope);
        SettingsManager.SetUserDefaults(new AppSettings { DesktopCard = new(Left: -660, Top: 44, Scale: 1.1) });
        Assert.IsFalse(history.Reset(plan));
        Assert.IsNull(SettingsManager.Current.DesktopCard.Left);
        plan = new SurfaceResetPlan(scope);
        plan.Groups.Single(x => x.LabelKey == "Settings.Reset.Pin").Selected = false;
        SettingsManager.Current.DesktopCard = SettingsManager.Current.DesktopCard with { IsOpen = false };
        SettingsManager.Current.FullPanelPresentation = new() { VisualTheme = PlayerVisualTheme.Aurora };
        Assert.IsTrue(history.Reset(plan));
        Assert.AreEqual(-660, SettingsManager.Current.DesktopCard.Left);
        Assert.IsFalse(SettingsManager.Current.DesktopCard.IsOpen);
        Assert.IsFalse(SettingsManager.Current.DesktopCard.Topmost);
        Assert.AreEqual(PlayerVisualTheme.Aurora, SettingsManager.Current.FullPanelPresentation.VisualTheme);
        history.Undo(scope);
        Assert.IsNull(SettingsManager.Current.DesktopCard.Left);
        Assert.IsFalse(SettingsManager.Current.DesktopCard.IsOpen);
    }

    [TestMethod]
    [DataRow(SettingsResetScope.DisplayModes)]
    [DataRow(SettingsResetScope.DesktopCard)]
    [DataRow(SettingsResetScope.FullPanel)]
    public void Bug137_AllCheckedMatchesTheOriginalSurfaceBoundary(SettingsResetScope scope)
    {
        var live = SettingsManager.Current;
        live.TaskbarBarEnabled = false;
        live.TaskbarExperience = live.TaskbarExperience with
        {
            LengthMode = TaskbarLengthMode.Fixed, FixedLengthDip = 477, CapsuleSolidOpacityPercent = 60,
            ComponentSpacingDip = 12, RestComponentOrder = [TaskbarRestComponent.Volume], IdleComponents = [],
            HoverLayerEnabled = false, HideCapsuleArtwork = true, FavoriteVisible = true, CapsuleMotionIntensityPercent = 80
        };
        live.TaskbarDock = (TaskbarBarPosition.Center, 64, 0.61);
        live.TaskbarTargetMonitorDeviceIds = ["2"];
        live.DesktopCard = live.DesktopCard with
        {
            Left = -380, Top = 240, Scale = 1.3, LyricsVisible = false, AutoShowOnSecondaryWhenPrimaryFullscreen = true
        };
        live.FullPanelPresentation = live.FullPanelPresentation with
        {
            MotionIntensityPercent = 42, PanelScale = 1.2, VisualTheme = PlayerVisualTheme.SolidColor, LyricsVisible = false
        };
        var expected = SettingsResetPolicy.RestoreSurface(scope, live, new AppSettings());
        var plan = new SurfaceResetPlan(scope);
        Assert.IsTrue(plan.HasSelection);
        Assert.IsTrue(new SurfaceEditHistory().Reset(plan));
        Assert.IsFalse(new SurfaceResetPlan(scope).HasSelection);
        foreach (var other in new[] { SettingsResetScope.DisplayModes, SettingsResetScope.FullPanel, SettingsResetScope.DesktopCard })
            Assert.IsFalse(SettingsResetPolicy.CanRestoreSurface(other, expected, SettingsManager.Current), other.ToString());
        Assert.IsFalse(SettingsManager.Current.TaskbarBarEnabled);
        Assert.IsTrue(SettingsManager.Current.DesktopCard.IsOpen);
        Assert.AreEqual(expected.FullPanelPresentation.VisualTheme, SettingsManager.Current.FullPanelPresentation.VisualTheme);
        Assert.AreEqual(87, SettingsManager.Current.TaskbarExperience.MediaFontSizePercent);
        Assert.AreEqual(12, SettingsManager.Current.LyricTimingOffsets["song"]);
    }

    [TestMethod]
    public void CapsuleResetLeavesOtherSurfacesAndTheirEventsAlone()
    {
        var before = SettingsManager.Current.Clone();
        var events = new List<string>();
        void OnCard(object? sender, EventArgs e) => events.Add("card");
        void OnLyrics(object? sender, EventArgs e) => events.Add("lyrics");
        void OnTaskbar(object? sender, EventArgs e) => events.Add("capsule");
        void OnLayout(object? sender, LayoutSettingsChangedEventArgs e) => events.Add("layout");
        SettingsManager.DesktopCardSettingsChanged += OnCard;
        SettingsManager.LyricsSettingsChanged += OnLyrics;
        SettingsManager.TaskbarExperienceSettingsChanged += OnTaskbar;
        SettingsManager.LayoutSettingsChanged += OnLayout;
        try
        {
            SettingsManager.ResetDisplayModes();
            var after = SettingsManager.Current;
            Assert.IsTrue(after.TaskbarExperience.CapsuleProgressSeekEnabled);
            Assert.AreEqual(87, after.TaskbarExperience.MediaFontSizePercent);
            Assert.IsFalse(after.TaskbarExperience.SpectrumVisible);
            Assert.AreEqual(before.TaskbarExperience.FullPanel, after.TaskbarExperience.FullPanel);
            Assert.AreEqual(before.FullPanelPresentation, after.FullPanelPresentation);
            Assert.AreEqual(before.DesktopCard, after.DesktopCard);
            CollectionAssert.AreEqual(new[] { "capsule" }, events);
        }
        finally
        {
            SettingsManager.DesktopCardSettingsChanged -= OnCard;
            SettingsManager.LyricsSettingsChanged -= OnLyrics;
            SettingsManager.TaskbarExperienceSettingsChanged -= OnTaskbar;
            SettingsManager.LayoutSettingsChanged -= OnLayout;
        }
    }

    [TestMethod]
    public void LyricsResetRestoresDrumWithoutChangingCalibrationsOrFocus()
    {
        SettingsManager.ResetLyrics();
        var after = SettingsManager.Current;
        Assert.IsTrue(after.FullPanelPresentation.LyricDrumEnabled);
        Assert.IsTrue(after.FullPanelPresentation.FocusBilingualEnabled);
        Assert.IsTrue(after.FullPanelPresentation.Compact);
        Assert.AreEqual(12, SettingsManager.GetLyricTimingOffset("song"));
        Assert.AreEqual(-5, SettingsManager.GetPlayerLyricTimingOffset("PLAYER"));
    }

    [TestMethod]
    public void MediaResetRestoresSpectrumAndHeartVisibilityButDoesNotLogOut()
    {
        SettingsManager.ResetExtraFeatures();
        var after = SettingsManager.Current;
        Assert.IsTrue(after.TaskbarExperience.SpectrumVisible);
        Assert.AreEqual(87, after.TaskbarExperience.MediaFontSizePercent);
        Assert.IsTrue(after.QQMusicFavorite.Enabled);
        Assert.IsTrue(after.NetEaseFavorite.Enabled);
        Assert.AreEqual("qq-current", after.QQMusicFavorite.CookieCipher);
        Assert.AreEqual("cloud-current", after.NetEaseFavorite.CookieCipher);
        Assert.IsFalse(after.TaskbarExperience.CapsuleProgressSeekEnabled);
    }

    [TestMethod]
    public void PersonalSurfaceResetAndUndoRespectIndependentEditsAndListContents()
    {
        var before = SettingsManager.Current.Clone();
        SettingsManager.SetUserDefaults(new AppSettings
        {
            TaskbarTargetMonitorDeviceIds = ["D2"],
            TaskbarExperience = TaskbarExperienceSettings.Default with
            {
                IdleComponents = [],
                RestComponentOrder = [TaskbarRestComponent.Volume, TaskbarRestComponent.Artwork]
            }
        });
        Assert.IsTrue(SettingsManager.CanReset(SettingsResetScope.DisplayModes));
        SettingsManager.ResetDisplayModes();
        Assert.AreEqual("D2", SettingsManager.Current.TaskbarTargetMonitorDeviceIds!.Single());
        Assert.AreEqual(0, SettingsManager.Current.TaskbarExperience.IdleComponents!.Count);
        Assert.AreEqual(TaskbarRestComponent.Volume, SettingsManager.Current.TaskbarExperience.RestComponentOrder![0]);
        Assert.IsFalse(SettingsManager.CanReset(SettingsResetScope.DisplayModes));
        Assert.IsTrue(SettingsManager.CanReset(SettingsResetScope.DisplayModes, before));

        SettingsManager.SetTaskbarExperienceSettings(SettingsManager.Current.TaskbarExperience with
        {
            FullPanel = TaskbarFullPanelSettings.Full, MediaFontSizePercent = 101, SpectrumVisible = true
        });
        SettingsManager.ResetDisplayModes(before);
        var after = SettingsManager.Current.TaskbarExperience;
        Assert.AreEqual(101, after.MediaFontSizePercent);
        Assert.IsTrue(after.SpectrumVisible);
        Assert.AreEqual(TaskbarFullPanelSettings.Full, after.FullPanel);
        Assert.IsNull(after.IdleComponents);
        Assert.IsFalse(after.CapsuleProgressSeekEnabled);
        Assert.IsFalse(SettingsManager.CanReset(SettingsResetScope.DisplayModes, before));
    }

    [TestMethod]
    public void Bug901_PanelResetAndUndoIncludeThemeAndBilingualFocus()
    {
        var before = SettingsManager.Current.Clone();
        SettingsManager.SetUserDefaults(new AppSettings
        {
            FullPanelPresentation = new() { StayOpen = true, PanelScale = 1.23, VisualTheme = PlayerVisualTheme.SolidColor },
            LyricsLanguageMode = LyricsLanguageMode.OriginalOnly,
            CapsuleNextLinePreviewEnabled = false
        });
        Assert.IsTrue(SettingsManager.CanReset(SettingsResetScope.FullPanel));
        SettingsManager.ResetFullPanel();
        var panel = SettingsManager.Current.FullPanelPresentation;
        Assert.AreEqual(1.23, panel.PanelScale);
        Assert.IsTrue(panel.StayOpen);
        Assert.IsFalse(panel.Compact);
        Assert.IsFalse(panel.LyricDrumEnabled);
        Assert.IsFalse(panel.FocusBilingualEnabled);
        Assert.AreEqual(PlayerVisualTheme.SolidColor, panel.VisualTheme);
        Assert.AreEqual(LyricsLanguageMode.Bilingual, SettingsManager.Current.LyricsLanguageMode);
        Assert.IsTrue(SettingsManager.Current.CapsuleNextLinePreviewEnabled);
        Assert.AreEqual(TaskbarFullPanelSettings.Full, SettingsManager.Current.TaskbarExperience.FullPanel);
        Assert.IsFalse(SettingsManager.CanReset(SettingsResetScope.FullPanel));

        SettingsManager.SetFullPanelPresentationSettings(panel with { LyricDrumEnabled = true, FocusBilingualEnabled = false });
        SettingsManager.ResetFullPanel(before);
        Assert.AreEqual(before.FullPanelPresentation with { LyricDrumEnabled = true },
            SettingsManager.Current.FullPanelPresentation);
        Assert.AreEqual(TaskbarFullPanelSettings.Compact, SettingsManager.Current.TaskbarExperience.FullPanel);
    }

    [TestMethod]
    public void DesktopResetAndUndoNeverChangeVisibility()
    {
        var before = SettingsManager.Current.Clone();
        SettingsManager.ResetDesktopCard();
        Assert.AreEqual(DesktopCardSettings.Default with { IsOpen = true }, SettingsManager.Current.DesktopCard);
        Assert.IsFalse(SettingsManager.CanReset(SettingsResetScope.DesktopCard));
        SettingsManager.SetDesktopCardSettings(SettingsManager.Current.DesktopCard with { IsOpen = false });
        SettingsManager.ResetDesktopCard(before);
        Assert.AreEqual(before.DesktopCard with { IsOpen = false }, SettingsManager.Current.DesktopCard);
        Assert.AreEqual(before.FullPanelPresentation, SettingsManager.Current.FullPanelPresentation);
    }

    [TestMethod]
    public void AllPreferencesNeverRestoreLoggedOutAccountsOrReapplyStartup()
    {
        var old = new AppSettings
        {
            LaunchAtStartup = true,
            QQMusicFavorite = new(true, "qq-old"),
            NetEaseFavorite = new(true, "cloud-old"),
            LyricTimingOffsets = new Dictionary<string, int> { ["song"] = -10 },
            QuickLaunch = new QuickLaunchSettings([new QuickLaunchEntry("old", "Old", QuickLaunchTargetKind.Executable, @"C:\Apps\Old.exe")])
        };
        SettingsManager.SetUserDefaults(old);
        SettingsManager.SetNetEaseFavoriteSettings(NetEaseFavoriteSettings.Default);
        SettingsManager.ResetAll();
        var current = SettingsManager.Current;
        Assert.IsTrue(current.TaskbarExperience.CapsuleProgressSeekEnabled);
        Assert.IsFalse(current.LaunchAtStartup);
        Assert.IsTrue(current.DesktopCard.IsOpen);
        Assert.IsTrue(current.QQMusicFavorite.Enabled);
        Assert.AreEqual("qq-current", current.QQMusicFavorite.CookieCipher);
        Assert.IsNull(current.NetEaseFavorite.CookieCipher);
        Assert.AreEqual(0, current.QuickLaunch.Entries!.Count);
        Assert.AreEqual(12, SettingsManager.GetLyricTimingOffset("song"));
        Assert.AreEqual(-5, SettingsManager.GetPlayerLyricTimingOffset("PLAYER"));
    }

    [TestMethod]
    public void DesktopRestorationPublishesTheScopeForNonEmptyWindowCoordinates()
    {
        var initial = SettingsManager.Current.Clone();
        SettingsManager.SetUserDefaults(new AppSettings { DesktopCard = new(Left: 45, Top: 85) });
        var scopes = new List<SettingsResetScope?>();
        void Observe(object? sender, EventArgs e) => scopes.Add((e as SettingsChangedEventArgs)?.ResetScope);
        SettingsManager.DesktopCardSettingsChanged += Observe;
        try
        {
            SettingsManager.ResetDesktopCard();
            Assert.AreEqual(45d, SettingsManager.Current.DesktopCard.Left);
            Assert.AreEqual(85d, SettingsManager.Current.DesktopCard.Top);
            Assert.IsTrue(SettingsManager.Current.DesktopCard.IsOpen);
            SettingsManager.ResetDesktopCard(initial);
            SettingsManager.ResetAll();
            CollectionAssert.AreEqual(new SettingsResetScope?[]
                { SettingsResetScope.DesktopCard, SettingsResetScope.DesktopCard, SettingsResetScope.All }, scopes);
        }
        finally
        {
            SettingsManager.DesktopCardSettingsChanged -= Observe;
        }
    }

    [TestMethod]
    public void ApplicationSaveReplaceClearAndGlobalResetKeepTheLatestLoginAndCalibration()
    {
        var folder = Path.Combine(Path.GetTempPath(), "AFMediaBarTests", Guid.NewGuid().ToString("N"));
        try
        {
            using var store = new SettingsPersistenceService(folder);
            using var localization = new LocalizationService();
            var app = new ApplicationViewModel(store, null!, localization);
            var builtInLabel = app.UserDefaultsSourceText;
            var original = FullPanelPresentationSettings.Default with
            {
                VisualTheme = PlayerVisualTheme.SolidColor, SolidBackgroundColor = "#223344",
                SolidFollowArtwork = false, UseFocusPalette = true, StayOpen = true
            };
            SettingsManager.SetFullPanelPresentationSettings(original);
            app.SaveUserDefaults();
            Assert.IsTrue(app.HasUserDefaults);
            Assert.AreNotEqual(builtInLabel, app.UserDefaultsSourceText);
            Assert.AreEqual(original, store.LoadUserDefaults()!.FullPanelPresentation);

            SettingsManager.SetFullPanelPresentationSettings(FullPanelPresentationSettings.Default);
            SettingsManager.SetQQMusicFavoriteSettings(QQMusicFavoriteSettings.Default);
            SettingsManager.SetNetEaseFavoriteSettings(new(true, "new-login"));
            SettingsManager.SetLyricTimingOffset("song", 6);
            SettingsManager.SetPlayerLyricTimingOffset("player", 4);
            SettingsManager.ResetFullPanel();
            SettingsManager.ResetDesktopCard();
            Assert.AreEqual(original,
                SettingsManager.Current.FullPanelPresentation);

            app.ResetAll();
            Assert.AreEqual(original, SettingsManager.Current.FullPanelPresentation);
            var updated = original with { VisualTheme = PlayerVisualTheme.Aurora };
            SettingsManager.SetFullPanelPresentationSettings(updated);
            app.SaveUserDefaults();
            Assert.AreEqual(updated, store.LoadUserDefaults()!.FullPanelPresentation);
            app.ClearUserDefaults();
            Assert.IsFalse(app.HasUserDefaults);
            Assert.AreEqual(builtInLabel, app.UserDefaultsSourceText);
            Assert.IsNull(store.LoadUserDefaults());
            Assert.AreEqual(updated, SettingsManager.Current.FullPanelPresentation);

            app.ResetAll();
            Assert.AreEqual(FullPanelPresentationSettings.Default, SettingsManager.Current.FullPanelPresentation);
            Assert.IsNull(SettingsManager.Current.QQMusicFavorite.CookieCipher);
            Assert.AreEqual("new-login", SettingsManager.Current.NetEaseFavorite.CookieCipher);
            Assert.AreEqual(6, SettingsManager.GetLyricTimingOffset("song"));
            Assert.AreEqual(4, SettingsManager.GetPlayerLyricTimingOffset("player"));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [TestMethod]
    public void LockedDefaultsPreventOverwriteOrDeletionAndNeverLeaveATemporaryCopy()
    {
        var folder = Path.Combine(Path.GetTempPath(), "AFMediaBarTests", Guid.NewGuid().ToString("N"));
        try
        {
            using var store = new SettingsPersistenceService(folder);
            using var localization = new LocalizationService();
            var app = new ApplicationViewModel(store, null!, localization);
            app.SaveUserDefaults();
            var saved = SettingsManager.UserDefaults;
            using (File.OpenRead(Path.Combine(folder, "user-defaults.json")))
            {
                app.SaveUserDefaults();
                Assert.IsFalse(string.IsNullOrEmpty(app.DefaultsStatusText));
                Assert.AreSame(saved, SettingsManager.UserDefaults);
                app.ClearUserDefaults();
                Assert.IsFalse(string.IsNullOrEmpty(app.DefaultsStatusText));
                Assert.AreSame(saved, SettingsManager.UserDefaults);
                Assert.AreEqual(0, Directory.GetFiles(folder, "*.tmp").Length);
            }
            app.ClearUserDefaults();
            Assert.IsFalse(app.HasUserDefaults);
            Assert.AreEqual(string.Empty, app.DefaultsStatusText);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [TestMethod]
    public void SavingPersonalDefaultsExcludesPrivateDataButRegularSaveStillPersistsIt()
    {
        var folder = Path.Combine(Path.GetTempPath(), "AFMediaBarTests", Guid.NewGuid().ToString("N"));
        var current = SettingsManager.Current.Clone();
        current.QuickLaunch = new QuickLaunchSettings([new QuickLaunchEntry("player", "Player", QuickLaunchTargetKind.Executable, @"C:\Apps\Player.exe")]);
        try
        {
            using (var store = new SettingsPersistenceService(folder))
            {
                store.Initialize();
                SettingsManager.Replace(current);
                Assert.IsNull(store.SaveCurrentAsUserDefaults());
                var saved = store.LoadUserDefaults()!;
                Assert.IsFalse(saved.TaskbarExperience.CapsuleProgressSeekEnabled);
                Assert.IsNull(saved.QQMusicFavorite.CookieCipher);
                Assert.IsNull(saved.NetEaseFavorite.CookieCipher);
                Assert.AreEqual(0, saved.LyricTimingOffsets.Count);
                Assert.AreEqual(0, saved.PlayerLyricTimingOffsets.Count);
                Assert.AreEqual(0, saved.QuickLaunch.Entries!.Count);
                var path = Path.Combine(folder, "user-defaults.json");
                var json = File.ReadAllText(path);
                foreach (string privateValue in new[] { "qq-current", "cloud-current", "Player.exe", "\"song\"" })
                    Assert.IsFalse(json.Contains(privateValue, StringComparison.Ordinal));

                store.Flush();
                // A legacy defaults file could contain the whole profile. Never retain stale
                // account or timing data in memory, and leave the ordinary settings file alone.
                File.Copy(store.SettingsPath, path, overwrite: true);
                var legacy = store.LoadUserDefaults()!;
                Assert.IsFalse(legacy.TaskbarExperience.CapsuleProgressSeekEnabled);
                Assert.IsNull(legacy.QQMusicFavorite.CookieCipher);
                Assert.IsNull(legacy.NetEaseFavorite.CookieCipher);
                Assert.AreEqual(0, legacy.PlayerLyricTimingOffsets.Count);
                Assert.AreEqual(0, legacy.LyricTimingOffsets.Count);
                Assert.AreEqual(0, legacy.QuickLaunch.Entries!.Count);
            }

            SettingsManager.Replace(new AppSettings());
            using var reader = new SettingsPersistenceService(folder);
            reader.Initialize();
            Assert.AreEqual(12, SettingsManager.GetLyricTimingOffset("song"));
            Assert.AreEqual(-5, SettingsManager.GetPlayerLyricTimingOffset("player"));
            Assert.AreEqual("qq-current", SettingsManager.Current.QQMusicFavorite.CookieCipher);
            Assert.AreEqual("cloud-current", SettingsManager.Current.NetEaseFavorite.CookieCipher);
            Assert.AreEqual("Player", SettingsManager.Current.QuickLaunch.Entries!.Single().DisplayName);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }
}
