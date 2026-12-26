using AFMediaBar.ViewModels.Pages;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>连续编辑、选择卡片与撤销的边界。 / Scope and lifetime of reversible edits and card presets.</summary>
[TestClass]
[DoNotParallelize]
public sealed class SurfaceEditHistoryTests
{
    private readonly AppSettings _previous = SettingsManager.Current.Clone();
    private readonly AppSettings? _defaults = SettingsManager.UserDefaults;
    private readonly SurfaceEditHistory _history = new();
    private const SettingsResetScope Bar = SettingsResetScope.DisplayModes;
    private const SettingsResetScope Panel = SettingsResetScope.FullPanel;
    private const SettingsResetScope Desktop = SettingsResetScope.DesktopCard;

    [STATestMethod]
    public void DesktopMotionIsOptInIndependentAndReversible()
    {
        var panel = FullPanelPresentationSettings.Default with { VisualTheme = PlayerVisualTheme.Aurora };
        SettingsManager.SetFullPanelPresentationSettings(panel);
        var vm = new DisplayModesViewModel(new DisplayMonitorService(), new TaskbarLengthConstraintsService(), new LocalizationService());
        vm.SwitchToDesktopCardModeCommand.Execute(null);
        Assert.IsTrue(vm.DesktopFollowsPanel);
        Assert.IsFalse(vm.DesktopFollowPanelMotion);
        vm.DesktopFollowPanelMotion = true;
        Assert.IsTrue(SettingsManager.Current.DesktopCard.FollowPanelMotion);
        vm.Edits.Undo(Desktop);
        Assert.IsFalse(vm.DesktopFollowPanelMotion);
        vm.DesktopFollowPanelMotion = true;
        vm.DesktopMaterial = DesktopCardMaterial.Transparent;
        Assert.IsFalse(vm.DesktopFollowsPanel);
        vm.DesktopMaterial = DesktopCardMaterial.FollowPanel;
        Assert.IsTrue(vm.DesktopFollowPanelMotion);
        Assert.AreEqual(panel, SettingsManager.Current.FullPanelPresentation);
    }

    [STATestMethod]
    public void DesktopMaterialIsIndependentReversibleAndSurvivesSaving()
    {
        var panel = FullPanelPresentationSettings.Default with { VisualTheme = PlayerVisualTheme.Aurora, UseFocusPalette = true };
        SettingsManager.SetFullPanelPresentationSettings(panel);
        var capsule = SettingsManager.Current.TaskbarExperience;
        var vm = new DisplayModesViewModel(new DisplayMonitorService(), new TaskbarLengthConstraintsService(), new LocalizationService());
        vm.DesktopMaterial = DesktopCardMaterial.SolidColor;
        Assert.AreEqual(DesktopCardMaterial.FollowPanel, vm.DesktopMaterial);
        vm.SwitchToDesktopCardModeCommand.Execute(null);
        Assert.AreEqual(panel, SettingsManager.Current.DesktopCard.ResolvePresentation(panel));
        vm.DesktopMaterial = DesktopCardMaterial.SolidColor;
        vm.SetDesktopSolidColorCommand.Execute("#F2F4F8");
        Assert.AreEqual("#F2F4F8", vm.DesktopSolidHex);
        var copy = System.Text.Json.JsonSerializer.Deserialize<DesktopCardSettings>(
            System.Text.Json.JsonSerializer.Serialize(SettingsManager.Current.DesktopCard))!.Normalize();
        Assert.AreEqual(copy, SettingsManager.Current.DesktopCard);
        var presentation = copy.ResolvePresentation(panel);
        Assert.AreEqual(PlayerVisualTheme.SolidColor, presentation.VisualTheme);
        Assert.IsFalse(presentation.SolidFollowArtwork);
        Assert.AreEqual("#F2F4F8", presentation.SolidBackgroundColor);
        vm.DesktopMaterial = DesktopCardMaterial.Transparent;
        vm.DesktopDarkText = true;
        Assert.IsTrue(vm.DesktopClear);
        var clear = SettingsManager.Current.DesktopCard;
        Assert.IsTrue(clear.BackgroundOpacity(false) is > 0 and < .01);
        Assert.AreEqual(1d, clear.BackgroundOpacity(true));
        Assert.IsTrue(vm.Edits.Reset(new SurfaceResetPlan(Desktop)));
        Assert.AreEqual(DesktopCardMaterial.FollowPanel, vm.DesktopMaterial);
        vm.Edits.Undo(Desktop);
        Assert.AreEqual(clear, SettingsManager.Current.DesktopCard);
        Assert.AreEqual(panel, SettingsManager.Current.FullPanelPresentation);
        Assert.AreEqual(capsule, SettingsManager.Current.TaskbarExperience);
    }

    [TestMethod]
    public void MaterialPreviewNeverEditsTheSavedCardOrThePlayer()
    {
        var saved = SettingsManager.Current.DesktopCard;
        var panel = SettingsManager.Current.FullPanelPresentation;
        var sample = saved with { Material = DesktopCardMaterial.FrostedGlass };
        Assert.IsTrue(sample.BackgroundOpacity(false) is > 0.5 and < 1);
        Assert.AreEqual(PlayerVisualTheme.SolidColor, sample.ResolvePresentation(panel).VisualTheme);
        Assert.AreEqual(saved, SettingsManager.Current.DesktopCard);
        Assert.AreEqual(DesktopCardMaterial.FollowPanel, (sample with { Material = (DesktopCardMaterial)999 }).Normalize().Material);
        Assert.AreEqual(DesktopCardMaterial.FollowPanel, System.Text.Json.JsonSerializer.Deserialize<DesktopCardSettings>("{}")!.Material);
    }

    [TestInitialize]
    public void Initialize()
    {
        SettingsManager.SetUserDefaults(null);
        SettingsManager.Replace(new AppSettings());
    }

    [TestCleanup]
    public void Cleanup()
    {
        SettingsManager.SetUserDefaults(_defaults);
        SettingsManager.Replace(_previous);
    }

    private static void SetIntensity(int value) => SettingsManager.SetTaskbarExperienceSettings(
        SettingsManager.Current.TaskbarExperience with { CapsuleFrostedIntensityPercent = value });

    [TestMethod]
    public void Bug128_HidingTheCapsuleNotifiesHostsAndIsReversibleWithoutResettingVisibility()
    {
        var vm = new DisplayModesViewModel(new DisplayMonitorService(), new TaskbarLengthConstraintsService(), new LocalizationService());
        var changes = new List<bool>();
        void HostChanged(object? sender, LayoutSettingsChangedEventArgs args) => changes.Add(SettingsManager.Current.TaskbarBarEnabled);
        SettingsManager.LayoutSettingsChanged += HostChanged;
        try
        {
            Assert.IsTrue(vm.IsCapsuleEnabled);
            vm.IsCapsuleEnabled = false;
            Assert.IsFalse(SettingsManager.Current.TaskbarBarEnabled);
            Assert.IsTrue(vm.Edits.CanUndo(Bar));
            Assert.IsFalse(SettingsManager.CanReset(Bar));
            vm.Edits.Undo(Bar);
            Assert.IsTrue(vm.IsCapsuleEnabled);
            CollectionAssert.AreEqual(new[] { false, true }, changes);
            vm.IsCapsuleEnabled = false;
            SetIntensity(23);
            SettingsManager.ResetDisplayModes();
            Assert.IsFalse(vm.IsCapsuleEnabled);
            SettingsManager.ResetAll();
            Assert.IsFalse(vm.IsCapsuleEnabled);
        }
        finally { SettingsManager.LayoutSettingsChanged -= HostChanged; }
    }

    [TestMethod]
    public void Bug134_ExternalDragUpdatesTheSelectionAndSameZoneRealignsInOneUndo()
    {
        var vm = new DisplayModesViewModel(new DisplayMonitorService(), new TaskbarLengthConstraintsService(), new LocalizationService());
        var changes = new List<string?>();
        vm.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        SettingsManager.Current.Position = TaskbarBarPosition.Center;
        SettingsManager.Current.TaskbarBarManualPadding = 18;
        Assert.IsTrue(changes.Contains(nameof(vm.TaskbarPosition)));
        Assert.IsTrue(changes.Contains(nameof(vm.TaskbarDockHint)));
        Assert.IsFalse(vm.Edits.CanUndo(Bar));
        vm.ChooseTaskbarPositionCommand.Execute(TaskbarBarPosition.Center);
        Assert.AreEqual(0, SettingsManager.Current.TaskbarBarManualPadding);
        Assert.IsTrue(vm.Edits.CanUndo(Bar));
        vm.Edits.Undo(Bar);
        Assert.AreEqual(18, SettingsManager.Current.TaskbarBarManualPadding);
        Assert.AreEqual(TaskbarBarPosition.Center, vm.TaskbarPosition);

        SettingsManager.Current.TaskbarBarPositionLocked = !vm.IsTaskbarPositionLocked;
        SettingsManager.Current.TaskbarBarAvoidIcons = !vm.IsTaskbarAvoidingIcons;
        SettingsManager.Current.TaskbarBarCrossAxisOffsetDip = 4;
        Assert.IsTrue(changes.Contains(nameof(vm.IsTaskbarPositionLocked)));
        Assert.IsTrue(changes.Contains(nameof(vm.IsTaskbarAvoidingIcons)));
        Assert.IsTrue(changes.Contains(nameof(vm.TaskbarCrossAxisOffsetDip)));
    }

    [TestMethod]
    public void Bug135_RecenterAndUndoEvenWhenTheManualOffsetWasZero()
    {
        var vm = new DisplayModesViewModel(new DisplayMonitorService(), new TaskbarLengthConstraintsService(), new LocalizationService());
        SettingsManager.Current.Position = TaskbarBarPosition.Center;
        SettingsManager.Current.TaskbarBarSlotCenter = 0.45;
        var manualHint = vm.TaskbarDockHint;
        vm.ChooseTaskbarPositionCommand.Execute(TaskbarBarPosition.Center);
        Assert.IsNull(SettingsManager.Current.TaskbarBarSlotCenter);
        Assert.AreNotEqual(manualHint, vm.TaskbarDockHint);
        Assert.IsTrue(vm.Edits.CanUndo(Bar));
        vm.Edits.Undo(Bar);
        Assert.AreEqual(0.45, SettingsManager.Current.TaskbarBarSlotCenter);
        Assert.AreEqual(manualHint, vm.TaskbarDockHint);
    }

    [TestMethod]
    public void Bug436_StoredOffsetAndGapNameTheirBaseUntilRealigned()
    {
        var vm = new DisplayModesViewModel(new DisplayMonitorService(), new TaskbarLengthConstraintsService(), new LocalizationService());
        Assert.AreEqual(Translations.Get("DisplayModes.Placement.Row.Position.Description"), vm.TaskbarDockHint);
        vm.ChooseTaskbarPositionCommand.Execute(TaskbarBarPosition.Auto);
        Assert.IsFalse(vm.Edits.CanUndo(Bar));

        SettingsManager.Current.TaskbarBarManualPadding = 24;
        StringAssert.Contains(vm.TaskbarDockHint, Translations.Get("DisplayModes.Placement.Zone.Auto"));
        vm.ChooseTaskbarPositionCommand.Execute(TaskbarBarPosition.Auto);
        Assert.AreEqual(Translations.Get("DisplayModes.Placement.Row.Position.Description"), vm.TaskbarDockHint);
        vm.Edits.Undo(Bar);
        Assert.AreEqual(24, SettingsManager.Current.TaskbarBarManualPadding);

        SettingsManager.Current.TaskbarDock = (TaskbarBarPosition.Center, 0, 0.45);
        var gap = vm.TaskbarDockHint;
        StringAssert.Contains(gap, Translations.Get("DisplayModes.Placement.Zone.Center"));
        Assert.AreNotEqual(Translations.Get("DisplayModes.Placement.Zone.Center.Hint"), gap);
        vm.ChooseTaskbarPositionCommand.Execute(TaskbarBarPosition.End);
        Assert.AreEqual(Translations.Get("DisplayModes.Placement.Zone.End.Hint"), vm.TaskbarDockHint);
        Assert.IsNull(SettingsManager.Current.TaskbarBarSlotCenter);
        vm.Edits.Undo(Bar);
        Assert.AreEqual(0.45, SettingsManager.Current.TaskbarBarSlotCenter);
        Assert.AreEqual(gap, vm.TaskbarDockHint);
        Assert.IsFalse(vm.Edits.CanUndo(Bar));
    }

    [TestMethod]
    public void Bug436_ManualHintTracksTheVisibleDockLabelsWhenDirectionChanges()
    {
        var vm = new DisplayModesViewModel(new DisplayMonitorService(), new TaskbarLengthConstraintsService(), new LocalizationService());
        SettingsManager.Current.TaskbarDock = (TaskbarBarPosition.Start, 24, null);
        StringAssert.Contains(vm.TaskbarDockHint, vm.DockStartLabel);
        var changes = new List<string?>();
        vm.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        SettingsManager.Current.LayoutOrientationMode = LayoutOrientationMode.Vertical;
        CollectionAssert.Contains(changes, nameof(vm.TaskbarDockHint));
        StringAssert.Contains(vm.TaskbarDockHint, Translations.Get("DisplayModes.Placement.Zone.Top"));
        SettingsManager.Current.TaskbarDock = (TaskbarBarPosition.End, -24, null);
        StringAssert.Contains(vm.TaskbarDockHint, Translations.Get("DisplayModes.Placement.Zone.Bottom"));
    }

    [TestMethod]
    public void OneDragIsOneUndoAndKeepsOtherSettingsAndCalibrations()
    {
        var original = SettingsManager.Current.TaskbarExperience.CapsuleFrostedIntensityPercent;
        _history.Begin(Bar);
        for (int i = 30; i <= 79; i++)
        {
            SetIntensity(i);
            _history.Observe(Bar, true);
        }
        _history.End();
        SettingsManager.SetLyricTimingOffset("track", 15);
        SettingsManager.SetTaskbarExperienceSettings(SettingsManager.Current.TaskbarExperience with { MediaFontSizePercent = 110 });
        _history.Observe(Bar, false);
        Assert.IsTrue(_history.CanUndo(Bar));
        _history.Undo(Bar);
        Assert.AreEqual(original, SettingsManager.Current.TaskbarExperience.CapsuleFrostedIntensityPercent);
        Assert.AreEqual(110, SettingsManager.Current.TaskbarExperience.MediaFontSizePercent);
        Assert.AreEqual(15, SettingsManager.GetLyricTimingOffset("track"));
        Assert.IsFalse(_history.CanUndo(Bar));
    }

    [TestMethod]
    public void Bug125_PopupAndAutomationWritesOwnTheirUndoWithoutInputEvents()
    {
        var vm = new DisplayModesViewModel(new DisplayMonitorService(), new TaskbarLengthConstraintsService(), new LocalizationService());
        var original = vm.CapsuleProgressSeekEnabled;
        var align = vm.MediaTextAlignment;
        vm.CapsuleProgressSeekEnabled = !original;
        Assert.IsTrue(vm.Edits.CanUndo(Bar));
        vm.MediaTextAlignment = align == TaskbarMediaTextAlignment.Left ? TaskbarMediaTextAlignment.Right : TaskbarMediaTextAlignment.Left;
        Assert.AreNotEqual(align, vm.MediaTextAlignment);
        vm.Edits.Undo(Bar);
        Assert.AreEqual(align, vm.MediaTextAlignment);
        Assert.AreEqual(!original, vm.CapsuleProgressSeekEnabled);
        Assert.IsFalse(vm.Edits.CanUndo(Bar));
    }

    [TestMethod]
    public void Bug125_AnAbandonedDragPreservesThePreviousUndo()
    {
        SetIntensity(21);
        _history.Edit(Bar, () => SetIntensity(50));
        _history.Begin(Bar);
        _history.Edit(Bar, () => SetIntensity(65));
        _history.Edit(Bar, () => SetIntensity(50));
        _history.End();
        Assert.IsTrue(_history.CanUndo(Bar));
        _history.Undo(Bar);
        Assert.AreEqual(21, SettingsManager.Current.TaskbarExperience.CapsuleFrostedIntensityPercent);
    }

    [TestMethod]
    public void Bug125_ReorderBoundsUpdateAtBothEndsAndUndoRestoresOrder()
    {
        var vm = new DisplayModesViewModel(new DisplayMonitorService(), new TaskbarLengthConstraintsService(), new LocalizationService());
        var first = vm.RestOrderEntries.First(x => x.CanMove);
        var last = vm.RestOrderEntries.Last();
        Assert.IsFalse(first.CanMoveUp);
        Assert.IsFalse(last.CanMoveDown);
        vm.MoveRestComponentDownCommand.Execute(first);
        Assert.IsTrue(first.CanMoveUp);
        Assert.IsFalse(vm.RestOrderEntries.First(x => x.CanMove).CanMoveUp);
        vm.Edits.Undo(Bar);
        Assert.AreEqual(first.Component, vm.RestOrderEntries.First(x => x.CanMove).Component);
        Assert.IsFalse(vm.RestOrderEntries.First(x => x.CanMove).CanMoveUp);
    }

    [TestMethod]
    public void NoOpKeepsPreviousEditAndExternalChangeBlocksStaleUndo()
    {
        _history.Begin(Bar);
        SetIntensity(80);
        _history.Observe(Bar, true);
        _history.End();
        _history.Begin(Bar);
        _history.End();
        Assert.IsTrue(_history.CanUndo(Bar));
        SetIntensity(85);
        _history.Observe(Bar, false);
        _history.Undo(Bar);
        Assert.AreEqual(85, SettingsManager.Current.TaskbarExperience.CapsuleFrostedIntensityPercent);
        Assert.IsFalse(_history.CanUndo(Bar));
    }

    [TestMethod]
    public void ResetToPersonalValuesIsReversibleAndScoped_Bug103()
    {
        SetIntensity(74);
        SettingsManager.SetUserDefaults(SettingsManager.Current.Clone());
        SetIntensity(33);
        Assert.IsTrue(_history.Reset(new SurfaceResetPlan(Bar)));
        Assert.AreEqual(74, SettingsManager.Current.TaskbarExperience.CapsuleFrostedIntensityPercent);
        Assert.IsFalse(_history.CanUndo(Desktop));
        _history.Undo(Bar);
        Assert.AreEqual(33, SettingsManager.Current.TaskbarExperience.CapsuleFrostedIntensityPercent);
        Assert.AreEqual(74, SettingsManager.UserDefaults!.TaskbarExperience.CapsuleFrostedIntensityPercent);
    }

    [TestMethod]
    public void Bug901_ThemeSupportsResetAndUndoWhileVisibilityOnlySupportsUndo()
    {
        var current = SettingsManager.Current;
        var theme = current.FullPanelPresentation.VisualTheme;
        _history.Begin(Panel);
        SettingsManager.SetFullPanelPresentationSettings(current.FullPanelPresentation with { VisualTheme = PlayerVisualTheme.Aurora });
        _history.Observe(Panel, true);
        _history.End();
        Assert.IsTrue(SettingsManager.CanReset(Panel));
        _history.Undo(Panel);
        Assert.AreEqual(theme, SettingsManager.Current.FullPanelPresentation.VisualTheme);
        bool open = SettingsManager.Current.DesktopCard.IsOpen;
        _history.Begin(Desktop);
        SettingsManager.SetDesktopCardSettings(SettingsManager.Current.DesktopCard with { IsOpen = !open });
        _history.Observe(Desktop, true);
        _history.End();
        Assert.IsFalse(SettingsManager.CanReset(Desktop));
        _history.Undo(Desktop);
        Assert.AreEqual(open, SettingsManager.Current.DesktopCard.IsOpen);
    }

    [TestMethod]
    public void Bug503_LyricsLayoutDoesNotRestoreHiddenPlaybackControls()
    {
        var bar = SettingsManager.Current.TaskbarExperience;
        var sections = bar.FullPanel with { MediaControlsVisible = false, AudioControlsVisible = false, MediaInfoVisible = true };
        SettingsManager.SetTaskbarExperienceSettings(bar with { FullPanel = sections });
        SettingsManager.SetFullPanelPresentationSettings(SettingsManager.Current.FullPanelPresentation with { LyricsVisible = false });
        PanelLayoutSelection.Select(PanelLayoutChoice.Lyrics);
        Assert.AreEqual(sections, SettingsManager.Current.TaskbarExperience.FullPanel);
        Assert.AreEqual(PanelLayoutChoice.Lyrics, PanelLayoutSelection.Read(SettingsManager.Current));
    }

    [TestMethod]
    public void SleeveRestoresRequiredSectionsAndUndoReturnsToCustom()
    {
        SettingsManager.SetFullPanelPresentationSettings(SettingsManager.Current.FullPanelPresentation with { LyricsVisible = false });
        var bar = SettingsManager.Current.TaskbarExperience;
        SettingsManager.SetTaskbarExperienceSettings(bar with
        {
            FullPanel = bar.FullPanel with { MediaControlsVisible = false, MediaInfoVisible = false }
        });
        var before = SettingsManager.Current.Clone();
        Assert.AreEqual(PanelLayoutChoice.Custom, PanelLayoutSelection.Read(before));
        _history.Begin(Panel);
        PanelLayoutSelection.Select(PanelLayoutChoice.Square);
        _history.Observe(Panel, true);
        _history.End();
        Assert.AreEqual(PanelLayoutChoice.Square, PanelLayoutSelection.Read(SettingsManager.Current));
        Assert.IsTrue(SettingsManager.Current.TaskbarExperience.FullPanel.MediaControlsVisible);
        Assert.IsTrue(SettingsManager.Current.TaskbarExperience.FullPanel.MediaInfoVisible);
        _history.Undo(Panel);
        Assert.AreEqual(before.TaskbarExperience.FullPanel, SettingsManager.Current.TaskbarExperience.FullPanel);
        Assert.AreEqual(before.FullPanelPresentation, SettingsManager.Current.FullPanelPresentation);
    }

    [TestMethod]
    public void Bug461_LyricsExampleSeparatesCapsulePreferencesFromCardLyrics()
    {
        var both = LyricSettingsExample.Create(LyricsLanguageMode.Bilingual, true, true);
        var card = LyricSettingsExample.Create(LyricsLanguageMode.Bilingual, false, true);
        Assert.IsFalse(string.IsNullOrWhiteSpace(both.Translation));
        Assert.IsFalse(string.IsNullOrWhiteSpace(both.Next));
        Assert.AreEqual(both.Sung + both.Unsung, both.Capsule);
        Assert.AreEqual(both.Translation, card.Translation);
        Assert.AreEqual(both.Sung, card.Sung);
        Assert.AreNotEqual(both.Capsule, card.Capsule);
        Assert.AreEqual(string.Empty, card.Next);
        var original = LyricSettingsExample.Create(LyricsLanguageMode.OriginalOnly, true, false);
        Assert.AreEqual(string.Empty, original.Next);
        Assert.AreEqual(string.Empty, original.Translation);
        Assert.AreEqual(both.Capsule, original.Capsule);
        var translated = LyricSettingsExample.Create(LyricsLanguageMode.TranslationFirst, true, true);
        Assert.AreEqual(both.Translation, translated.Capsule);
        Assert.AreEqual(both.Sung, translated.Sung);
        Assert.AreEqual(both.Unsung, translated.Unsung);
        Assert.AreEqual(both.Translation, translated.Translation);
        Assert.AreEqual(card, LyricSettingsExample.Create(LyricsLanguageMode.TranslationFirst, false, true));
        Assert.AreNotEqual(both.Next, translated.Next);
    }

    private static void MoveSlider(SettingsResetScope scope, int step)
    {
        var current = SettingsManager.Current;
        switch (scope)
        {
            case Bar: SetIntensity(30 + step * 10); break;
            case Panel: SettingsManager.SetFullPanelPresentationSettings(
                current.FullPanelPresentation with { PanelScale = 1 + step / 10d }); break;
            case Desktop: SettingsManager.SetDesktopCardSettings(
                current.DesktopCard with { Scale = 1 + step / 10d }); break;
            default: throw new ArgumentOutOfRangeException(nameof(scope));
        }
    }

    private static (double Slider, bool Other) Read(SettingsResetScope scope) => scope switch
    {
        Bar => (SettingsManager.Current.TaskbarExperience.CapsuleFrostedIntensityPercent,
            SettingsManager.Current.TaskbarBarManualPadding == 42),
        Panel => (SettingsManager.Current.FullPanelPresentation.PanelScale,
            SettingsManager.Current.FullPanelPresentation.StayOpen),
        Desktop => (SettingsManager.Current.DesktopCard.Scale, SettingsManager.Current.DesktopCard.Left == 320d),
        _ => throw new ArgumentOutOfRangeException(nameof(scope))
    };

    private static void SetOther(SettingsResetScope scope, bool value)
    {
        var current = SettingsManager.Current;
        switch (scope)
        {
            case Bar: current.TaskbarBarManualPadding = value ? 42 : 0; break;
            case Panel: SettingsManager.SetFullPanelPresentationSettings(
                current.FullPanelPresentation with { StayOpen = value }); break;
            case Desktop: SettingsManager.SetDesktopCardSettings(
                current.DesktopCard with { Left = value ? 320 : null, Top = value ? 180 : null }); break;
            default: throw new ArgumentOutOfRangeException(nameof(scope));
        }
    }

    private void Tick(SettingsResetScope scope, int step) => _history.Edit(scope, () => MoveSlider(scope, step));

    [TestMethod]
    [DataRow(Bar, true)]
    [DataRow(Bar, false)]
    [DataRow(Panel, true)]
    [DataRow(Panel, false)]
    [DataRow(Desktop, true)]
    [DataRow(Desktop, false)]
    public void Bug357_ContinuousInputAfterAnExternalChangeUndoesToThatChange(SettingsResetScope scope, bool notified)
    {
        MoveSlider(scope, 0);
        SetOther(scope, false);
        _history.Begin(scope);
        Tick(scope, 1);
        SetOther(scope, true);
        var boundary = Read(scope);
        Assert.IsTrue(boundary.Other);
        // A background notification may already have run or still be queued at the next tick.
        if (notified) _history.ObserveExternalChange();
        Assert.IsFalse(_history.CanUndo(scope));
        Tick(scope, 2);
        Tick(scope, 3);
        _history.End();
        Assert.AreNotEqual(boundary, Read(scope));
        _history.Undo(scope);
        Assert.AreEqual(boundary, Read(scope));
        Assert.IsFalse(_history.CanUndo(scope));
    }

    [TestMethod]
    [DataRow(Bar)]
    [DataRow(Panel)]
    [DataRow(Desktop)]
    public void Bug357_RepeatedBeginDuringOneGestureKeepsOnlyAValidPreviousEdit(SettingsResetScope scope)
    {
        MoveSlider(scope, 0);
        SetOther(scope, false);
        var initial = Read(scope);
        Tick(scope, 1);
        _history.Begin(scope);
        Tick(scope, 2);
        _history.Begin(scope);
        Tick(scope, 1);
        _history.End();
        _history.Undo(scope);
        Assert.AreEqual(initial, Read(scope));

        Tick(scope, 1);
        SetOther(scope, true);
        Assert.IsFalse(_history.CanUndo(scope));
        _history.Begin(scope);
        Tick(scope, 2);
        Tick(scope, 1);
        _history.End();
        SetOther(scope, false);
        Assert.IsFalse(_history.CanUndo(scope), "Returning another value to its prior state revived an obsolete step.");
    }

    [TestMethod]
    [DataRow(Bar, Panel)]
    [DataRow(Panel, Desktop)]
    [DataRow(Desktop, Bar)]
    public void Bug357_UndoOnAnotherSurfaceDoesNotSplitAnActiveGesture(SettingsResetScope scope, SettingsResetScope other)
    {
        MoveSlider(scope, 0);
        MoveSlider(other, 0);
        var first = Read(scope);
        var second = Read(other);
        Tick(other, 1);
        _history.Begin(scope);
        Tick(scope, 1);
        _history.Undo(other);
        Assert.AreEqual(second, Read(other));
        Tick(scope, 2);
        _history.End();
        _history.Undo(scope);
        Assert.AreEqual(first, Read(scope));
        Assert.AreEqual(second, Read(other));
    }

    [TestMethod]
    public void Bug357_ReopeningKeepsAllSurfaceValuesWithoutRevivingTheirUndo()
    {
        var directory = Directory.CreateTempSubdirectory("Melos-Surfaces-");
        try
        {
            SettingsResetScope[] scopes = [Bar, Panel, Desktop];
            using (var store = new SettingsPersistenceService(directory.FullName, TimeSpan.FromMinutes(1)))
            {
                store.Initialize();
                foreach (var scope in scopes)
                {
                    Tick(scope, 1);
                    var first = Read(scope);
                    Tick(scope, 2);
                    _history.Undo(scope);
                    Assert.AreEqual(first, Read(scope));
                    Tick(scope, 3);
                    Assert.IsTrue(_history.CanUndo(scope));
                }
                store.Flush();
            }

            var values = scopes.Select(Read).ToArray();
            _history.Clear();
            SettingsManager.Replace(new AppSettings());
            using var next = new SettingsPersistenceService(directory.FullName, TimeSpan.FromMinutes(1));
            next.Initialize();
            foreach (var scope in scopes)
            {
                Assert.IsFalse(_history.CanUndo(scope));
                _history.Undo(scope);
            }
            CollectionAssert.AreEqual(values, scopes.Select(Read).ToArray());
        }
        finally { directory.Delete(recursive: true); }
    }
}
