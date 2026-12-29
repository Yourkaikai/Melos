using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Windows;
using System.IO;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Appearance;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;
namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class VisualR4Tests
{
    private static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar", file));

    [TestMethod]
    public void Bug1142_TranslationUsesRenderedLineInWidthAndCache()
    {
        var source = Source("Components/TaskBarMediaControl.Lyrics.cs");
        StringAssert.Contains(source, "MeasureTextWidthExact(_activeLyric, SongLyrics)");
        StringAssert.Contains(source, "_measuredLyricText, _activeLyric");
        StringAssert.Contains(Source("Views/Windows/DesktopMusicCardWindow.Styles.cs"), "RefreshAutoSecondaryMonitor(target with");
    }

    [TestMethod]
    public void Bug1143_HookRetryBacksOffAndDoesNotLeaveTheMessageLoop()
    {
        Assert.AreEqual(250, Classes.Services.NativeMouseInputMonitor.HookRetryMilliseconds(0));
        Assert.AreEqual(16000, Classes.Services.NativeMouseInputMonitor.HookRetryMilliseconds(100));
        var code = Source("Classes/Services/Input/NativeMouseInputMonitor.cs");
        Assert.IsTrue(code.IndexOf("PeekMessage", StringComparison.Ordinal) < code.IndexOf("Volatile.Write(ref _hookThreadId", StringComparison.Ordinal));
        StringAssert.Contains(code, "retry.Change(HookRetryMilliseconds");
    }


    [TestMethod]
    public void Bug1146_VisibleMotionOnly()
    {
        StringAssert.Contains(Source("Components/TaskBarMediaControl.Animation.cs"), "!SongImageBorder.IsVisible");
        StringAssert.Contains(Source("Components/TaskBarMediaControl.Animation.cs"), "!AmbientGlow.IsVisible");
        StringAssert.Contains(Source("Components/TaskBarMediaControl.Animation.cs"), "NotifyAudioPresentationChanged();");
        StringAssert.Contains(Source("Views/Windows/TaskbarFullPanelWindow.Visuals.cs"), "PlayButton.IsVisibleChanged +=");
        StringAssert.Contains(Source("Views/Windows/TaskbarFullPanelWindow.Visuals.cs"), "DisplayRefreshRatePolicy.ApplyDesiredFrameRate(pulse)");
        StringAssert.Contains(Source("Components/TaskBarMediaControl.xaml.cs"), "_feedbackDismiss.Stop();");
    }


    [TestMethod]
    public void Bug1147_DetachedSurfaceRouting()
    {
        StringAssert.Contains(Source("Views/Windows/TaskbarWindow.GameCapsule.cs"), "FavoriteRequested +=");
        StringAssert.Contains(Source("Views/Windows/TaskbarWindow.GameCapsule.cs"), "ApplyUpdateOverlay(_banner)");
        StringAssert.Contains(Source("Views/Windows/GameCapsuleWindow.cs"), "Hit(_bar.TaskbarFavoriteButton)");
        StringAssert.Contains(Source("Views/Windows/GameCapsuleWindow.cs"), "_bar.RefreshDesiredSize();");
        StringAssert.Contains(Source("Views/Windows/GameCapsuleWindow.cs"), "_bar.RestoreUpdateOverlay();");
        StringAssert.Contains(Source("Views/Windows/GameCapsuleWindow.cs"), "if (_passive) SyncFocus();");
        StringAssert.Contains(Source("Views/Windows/GameCapsuleWindow.Desktop.cs"), "if (PositionLocked ||");
        StringAssert.Contains(Source("Views/Windows/TaskbarWindow.xaml.cs"), "_gameCapsule?.Controls.ApplyTaskbarExperienceSettings();");
    }


    [TestMethod]
    public void Bug1148_IslandSharesSettingsAndMenu()
    {
        StringAssert.Contains(Source("Views/Windows/DynamicIslandWindow.xaml.cs"), "MainWindow.OpenInputMenuAsync");
        StringAssert.Contains(Source("Views/Windows/DynamicIslandWindow.xaml.cs"), "interactionRouter.ExecuteWheelAsync");
        StringAssert.Contains(Source("Views/Windows/DynamicIslandWindow.xaml.cs"), "TierChanged -= IslandTierChanged");
        StringAssert.Contains(Source("Views/Windows/GameCapsuleWindow.cs"), "TaskbarWindow.OpensSettingsDirectly");
        StringAssert.Contains(Source("Components/TaskBarMediaControl.xaml.cs"), "corner: _currentMode == WindowMode.DynamicIsland");
    }


    [TestMethod]
    public void Bug1149_PointerPauseAndMonotonicAnimation()
    {
        StringAssert.Contains(Source("Views/Windows/GameCapsuleWindow.cs"), "_bar.ApplyHostVisibilitySuspension(hidden)");
        StringAssert.Contains(Source("Views/Windows/DesktopMusicCardWindow.xaml.cs"), "!_pointerAvoidance.IsHidden && IsLoaded");
        StringAssert.Contains(Source("Views/Windows/DynamicIslandWindow.Animation.cs"), "GetElapsedTime(_lastSizeTick, now)");
        StringAssert.Contains(Source("Components/CapsuleVolumeWaterOverlay.cs"), "if (reducedMotion || _staticHold.IsEnabled) StopRendering");
    }


    [TestMethod]
    public void Bug1150_ShrinkIntoMiddleGapAndReturnToThePreferredSide()
    {
        TaskbarPrimaryRange[] gaps = [new(0, 150), new(350, 460), new(600, 1000)];
        var drag = TaskbarBarPlacementCalculator.ResolveDragPlacement(350, gaps, 300, 1000, 0);
        Assert.AreEqual(TaskbarBarPosition.Center, drag.Position);
        Assert.AreEqual(0, drag.ManualPadding);
        Assert.AreEqual(.405, drag.SlotCenter);
        IReadOnlyList<TaskbarPrimaryRange>? probe = null;
        Assert.AreEqual(gaps[2], TaskbarFreeRangeCalculator.SelectStable(gaps, TaskbarBarPosition.Start, 80, gaps[2], ref probe));
        Assert.AreEqual(gaps[0], TaskbarFreeRangeCalculator.SelectStable(gaps.ToArray(), TaskbarBarPosition.Start, 80, gaps[2], ref probe));
    }

    [TestMethod]
    public void Bug1151_RetryConfiguredIconsAfterTextNoLongerFits()
    {
        List<TaskbarRestComponent> parts = [TaskbarRestComponent.MediaText, TaskbarRestComponent.Volume];
        var layout = TaskbarRestLayoutPolicy.Fit(parts, true, 36, 96, 4, _ => 24, 24);
        Assert.IsTrue(layout.IconsOnly);
        Assert.IsNotNull(TaskbarRestLayoutPolicy.ArrangeIcons(parts, _ => 24, 36, 4).Find(TaskbarRestComponent.Volume));
    }

    [TestMethod]
    public void Bug1152_AutoHiddenTraySquareAnchorsUseTheNearestEdge()
    {
        Rect work = new(-1920, 0, 1920, 1080);
        Assert.AreEqual(TaskbarEdge.Right, TaskbarPopupPlacement.ResolveAnchorEdge(work, new Rect(-33, 800, 22, 22)));
        Assert.AreEqual(TaskbarEdge.Top, TaskbarPopupPlacement.ResolveAnchorEdge(work, new Rect(-124, 10, 22, 22)));
        Assert.AreEqual(TaskbarEdge.Left, TaskbarPopupPlacement.ResolveAnchorEdge(work, new Rect(-1910, 800, 22, 22)));
    }

    [TestMethod]
    public void Bug1153_BackwardsClockDoesNotExtendTheRevealCooldown()
    {
        Assert.IsTrue(TaskbarWindow.RevealVerificationDelay(TimeSpan.FromHours(3)) < TimeSpan.FromSeconds(1));
    }


    [TestMethod]
    public void Bug1154_IncompleteProbeNeverPublishesPartialRanges()
    {
        StringAssert.Contains(Source("Classes/Services/Taskbar/TaskbarOccupiedAreaProbe.cs"), "if (!TryCollectAutomationRanges");
        StringAssert.Contains(Source("Classes/Services/Taskbar/TaskbarOccupiedAreaProbe.cs"), "\"ClockButton\"");
        StringAssert.Contains(Source("Classes/Services/Taskbar/TaskbarOccupiedAreaProbe.cs"), "\"WorkerW\"");
        var host = Source("Views/Windows/TaskbarWindow.xaml.cs");
        StringAssert.Contains(host, "FitPhysicalPixels(barWidth, dpiScale, isVertical ? taskbarWidth : preferredRange.Length)");
        StringAssert.Contains(host, "FitPhysicalPixels(barHeight, dpiScale, isVertical ? preferredRange.Length : taskbarHeight)");
        Assert.AreEqual(101, TaskbarWindow.FitPhysicalPixels(80.1, 1.25, 110));
        Assert.AreEqual(100, TaskbarWindow.FitPhysicalPixels(80.1, 1.25, 100));
        StringAssert.Contains(Source("Views/Windows/TaskbarWindow.xaml.cs"), "_pendingDock != null || taskbarHandle == IntPtr.Zero");
        StringAssert.Contains(Source("Components/TaskBarMediaControl.xaml.cs"), "SetZIndex(TaskbarDirectFullPanelHandle");
    }


    [TestMethod]
    public void Bug1155_MidToneAccentKeepsReadableInkInEveryState()
    {
        foreach (bool dark in new[] { true, false })
        for (int i = 0; i < 256; i++)
        {
            var c = System.Windows.Media.Color.FromRgb((byte)i, (byte)(255-i), 120);
            var p = AccentColorPolicy.Build(c, dark, false);
            foreach (var state in new[] { p.Accent, p.Pressed, p.Hover })
                Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(p.OnAccent, state) >= 4.5);
        }
    }

    [TestMethod]
    public void Bug1156_OnlyShaderThemesReadShaderMaterials()
    {
        foreach (var theme in Enum.GetValues<PlayerVisualTheme>())
            Assert.AreEqual(theme is PlayerVisualTheme.Caustics or PlayerVisualTheme.Aurora,
                new FullPanelPresentationSettings { VisualTheme = theme }.HasShaderMaterial);
        StringAssert.Contains(Source("Components/TaskBarMediaControl.VisualThemes.cs"), "if (_capsuleField is null) effectiveTheme = PlayerVisualTheme.Default;");
    }


    [TestMethod]
    public void Bug1157_LiveAccentAndPickerRestore()
    {
        StringAssert.Contains(Source("Views/Windows/DesktopMusicCardWindow.xaml.cs"), "BitmapHelper.UseAlbumArtAsAccentColor");
        StringAssert.Contains(Source("Views/Windows/DesktopMusicCardWindow.xaml.cs"), "TintResourceSolid(\"HiFiAccentSoft\"");
        StringAssert.Contains(Source("Views/Windows/MainWindow.xaml.cs"), "_desktopMusicCardWindow?.RefreshAccent();");
        StringAssert.Contains(Source("Views/Windows/FullPanelPreferencesWindow.xaml.cs"), "SolidFollowArtwork = opening.Value.SolidFollowArtwork");
        StringAssert.Contains(Source("Views/Windows/FullPanelPreferencesWindow.xaml.cs"), "!SolidCustomColorPicker.IsEditing");
    }


    [TestMethod]
    public void Bug1158_MutedAtMaximumCanUnmuteAndInitialKeepsTheFirstGrapheme()
    {
        int written = -1;
        var row = new ViewModels.Windows.ApplicationVolumeItemViewModel(
            new ApplicationVolumeSnapshot("p", "  👩‍🎤 Artist", 100, true, true, null),
            (_, value, _) => written = value);
        Assert.AreEqual("👩‍🎤", row.Initial);
        row.AdjustVolume(2);
        Assert.AreEqual(100, written);
    }

    [TestMethod]
    public void Bug1159_DisconnectingClearsAPausedNotification()
    {
        var policy = new TrackChangeNotificationPolicy();
        var song = MediaSnapshot.Disconnected with { IsConnected = true, IsPlaying = true, Title = "one", SourceId = "local" };
        Assert.IsFalse(policy.ShouldNotify(song));
        var next = song with { Title = "two" };
        Assert.IsFalse(policy.ShouldNotify(next with { IsPlaying = false }));
        Assert.IsFalse(policy.ShouldNotify(MediaSnapshot.Disconnected));
        Assert.IsFalse(policy.ShouldNotify(next));
        Assert.IsTrue(policy.ShouldNotify(next with { Title = "three" }));
    }

    [TestMethod]
    public void Bug1160_ExtraLongTracksAndPlaybackGlyphs()
    {
        Assert.AreEqual("24:01:02", DesktopMusicCardWindow.FormatClockSeconds(86462));
        Assert.IsTrue(FoobarClientTimeline.TryParseStatusBarClock("100:01 / 24:01:02", out var elapsed, out var total));
        Assert.AreEqual(6001d, elapsed);
        Assert.AreEqual(86462d, total);
        Assert.AreNotEqual(TaskbarFullPanelWindow.PlaybackModeGlyph(MediaRepeatMode.Shuffle),
            TaskbarFullPanelWindow.PlaybackModeGlyph(MediaRepeatMode.All));
    }

    [TestMethod]
    public void Bug1161_ResetPreservesTheOriginalNarrowScreenScale()
    {
        Assert.AreEqual(.43, FullPanelResizePolicy.EvaluateResetScale(.43, .7, 0), .0001);
        Assert.AreEqual(.7, FullPanelResizePolicy.EvaluateResetScale(.43, .7, 1), .0001);
    }


    [TestMethod]
    public void Bug1162_IndependentSurfacesRespectState()
    {
        StringAssert.Contains(Source("Views/Windows/TaskbarFullPanelWindow.Interactions.cs"), "_audioDockOpen || DeviceCombo.IsDropDownOpen");
        StringAssert.Contains(Source("Views/Windows/TaskbarFullPanelWindow.Interactions.cs"), "_audioMonitor.DefaultOutputChanged +=");
        StringAssert.Contains(Source("Views/Windows/TaskbarFullPanelWindow.Interactions.cs"), "Task RefreshAfterDeviceAsync()");
        StringAssert.Contains(Source("Views/Windows/TaskbarFullPanelWindow.Lyrics.cs"), "PanelPreferences.InterludeStyle == PanelMelodyStyle.Off");
        StringAssert.Contains(Source("Views/Windows/DesktopMusicCardWindow.Turntable.cs"), "NeedsFrames => _near || _inspecting || _rowTravel > 0");
        StringAssert.Contains(Source("Views/Windows/DesktopMusicCardWindow.Styles.cs"), "RefreshAccent();");
    }


    [TestMethod]
    public void Bug1163_TooltipAndMarqueeLifecycle()
    {
        StringAssert.Contains(Source("Views/Windows/TrayTrackPreview.cs"), "_retiring?.Close();");
        StringAssert.Contains(Source("Views/Windows/TrayPreviewContent.xaml.cs"), "FitCaption(Artist, ArtistSlot);");
        StringAssert.Contains(Source("Views/Windows/TrayPreviewContent.xaml.cs"), "rtl ? overhang : -overhang");
        StringAssert.Contains(Source("Components/HoverTitleMarquee.cs"), "rtl ? overflow : -overflow");
        StringAssert.Contains(Source("Views/Windows/TaskbarCompactFlyoutWindow.xaml.cs"), "SetVolumePreview(value);");
    }


    [TestMethod]
    public void Bug1164_PanelFocusAndModalOwnership()
    {
        StringAssert.Contains(Source("Views/Windows/TaskbarFullPanelWindow.Anchor.cs"), "HeroDeck.PointToScreen");
        StringAssert.Contains(Source("Views/Windows/TaskbarFullPanelWindow.Preferences.cs"), "_passiveForeground ??=");
        StringAssert.Contains(Source("Views/Windows/TaskbarFullPanelWindow.Preferences.cs"), "previous.MaterialDialogActive");
        StringAssert.Contains(Source("Views/Windows/TaskbarFullPanelWindow.xaml.cs"), "quick.IsOpen = false");
        StringAssert.Contains(Source("Views/Windows/FullPanelPreferencesWindow.xaml.cs"), "m.workArea.Contains(grip)");
        StringAssert.Contains(Source("Views/Windows/TaskbarWindow.xaml.cs"), "trayPress.HasValue && anchor is null");
    }


    [STATestMethod]
    public void Bug1165_ClickableCardsKeepToolStyleWithoutPermanentNoActivate()
    {
        using var source = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("card dpi", 16, 16)
            { WindowStyle = unchecked((int)0x80000000) });
        AFMediaBar.Classes.Utils.WindowHelper.MarkCardAsToolWindow(source.Handle);
        int style = AFMediaBar.Classes.Interop.NativeMethods.GetWindowLong(source.Handle, -20);
        Assert.AreEqual(0x80, style & 0x08000080);
        Assert.IsTrue(AFMediaBar.Classes.Utils.WindowHelper.GuardDpiActivation(false, true));
        Assert.IsFalse(AFMediaBar.Classes.Utils.WindowHelper.GuardDpiActivation(false, false));
        Assert.IsTrue(AFMediaBar.Classes.Utils.WindowHelper.GuardDpiActivation(true, false));
    }


    [TestMethod]
    public void Bug1165_CardPositionRecovery()
    {
        StringAssert.Contains(Source("Views/Windows/DesktopMusicCardWindow.xaml.cs"), "RefitUserCard();");
        StringAssert.Contains(Source("Views/Windows/TaskbarFullPanelWindow.xaml.cs"), "_anchorTaskbar is { CanAnchorPanel: false }");
        StringAssert.Contains(Source("Views/Windows/TaskbarFullPanelWindow.xaml.cs"), "OnPassiveWindowDpiChanged");
        StringAssert.Contains(Source("Views/Windows/FocusFlightTransitionWindow.cs"), "WindowHelper.SetNoActivate(this)");
    }


    [TestMethod]
    public void Bug1167_FullscreenAndGuideMutualExclusion()
    {
        StringAssert.Contains(Source("Views/Windows/TaskbarWindow.xaml.cs"), "GameCapsuleWindow.IsSystemGameOverlay(hwnd)");
        StringAssert.Contains(Source("Views/Windows/TaskbarWindow.xaml.cs"), "DismissCapsuleGuide();");
        StringAssert.Contains(Source("Views/Windows/TaskbarWindow.CapsuleGuide.cs"), "!IsCompactFlyoutVisible");
        StringAssert.Contains(Source("Views/Windows/TaskbarWindow.CapsuleGuide.cs"), "elapsed >= 2300");
        StringAssert.Contains(Source("Views/Windows/TaskbarWindow.CapsuleGuide.cs"), "GetAsyncKeyState(0x1B) & 0x8001");
        StringAssert.Contains(Source("Views/Windows/DynamicIslandWindow.xaml.cs"), "Topmost = !covered;");
        StringAssert.Contains(Source("Views/Windows/GameCapsuleWindow.cs"), "TaskbarWindow.IsExclusiveFullscreenReported()");
    }


    [TestMethod]
    public void Bug1168_TopologyRecoveryAndReset()
    {
        StringAssert.Contains(Source("Views/Windows/DynamicIslandWindow.xaml.cs"), "_temporaryMonitor = point.HasValue");
        StringAssert.Contains(Source("Views/Windows/DynamicIslandWindow.xaml.cs"), "TaskbarHostMessagePolicy.SpiSetWorkArea");
        StringAssert.Contains(Source("Views/Windows/DynamicIslandWindow.xaml.cs"), "if (DisplaySuspended || _temporaryMonitor");
        StringAssert.Contains(Source("Views/Windows/DynamicIslandWindow.AudioMenu.cs"), "Collapse(animated: true)");
        StringAssert.Contains(Source("Views/Windows/GameCapsuleWindow.Resize.cs"), "RecoverDesktopPosition();");
        StringAssert.Contains(Source("Views/Windows/MainWindow.xaml.cs"), "_taskbarCreatedDuringRecovery = true;");
    }


    [TestMethod]
    public void Bug1169_LanguageAndFlyoutRefresh()
    {
        StringAssert.Contains(Source("Components/TaskBarMediaControl.xaml.cs"), "RefreshTranslatedTooltips");
        StringAssert.Contains(Source("Views/Windows/GameCapsuleWindow.cs"), "Translations.LanguageChanged -= RefreshResizeTooltip");
        StringAssert.Contains(Source("Views/Windows/TaskbarFullPanelWindow.xaml.cs"), "SyncQQMusicLegacyNotice();");
        StringAssert.Contains(Source("Views/Windows/FullPanelPreferencesWindow.xaml.cs"), "solidColorChanged || reconcileControls || rebuildPresetOptions");
        StringAssert.Contains(Source("Views/Windows/DesktopMusicCardWindow.TurntableZoom.cs"), "Loc.Turntable.Close");
        StringAssert.Contains(Source("Components/GradFlowColorPicker.cs"), "Translations.LanguageChanged -= OnLanguageChanged");
        StringAssert.Contains(Source("Views/Windows/AudioControlFlyoutWindow.xaml.cs"), "RefreshFlyoutEffects");
        StringAssert.Contains(Source("Views/Windows/TaskbarCompactFlyoutWindow.xaml.cs"), "RefreshFlyoutEffects");
        StringAssert.Contains(Source("Views/Windows/FloatingCapsuleSettingsWindow.xaml.cs"), "RefreshFlyoutEffects");
    }


    [TestMethod]
    public void Bug1170_RtlScrollStartsAtContentRightAndEndsAtLeft()
    {
        foreach (bool smooth in new[] { false, true })
        {
            Assert.AreEqual(180d, AFMediaBar.Components.LyricScrollViewport.DirectedOffset(300, 120, 0, smooth, true));
            Assert.AreEqual(0d, AFMediaBar.Components.LyricScrollViewport.DirectedOffset(300, 120, 1, smooth, true));
            Assert.AreEqual(0d, AFMediaBar.Components.LyricScrollViewport.DirectedOffset(300, 120, 0, smooth, false));
        }
    }


    [TestMethod]
    public void Bug1171_VerticalLightingAndWater()
    {
        // Trace one complete 62 x 240 host. The edge must stay exactly 16 DIP
        // from the inner 30 x 208 rectangle, including each rotated corner.
        for (int i = -180; i <= 180; i++)
        {
            var p = AFMediaBar.Components.CapsuleRimLight.SamplePerimeter(
                (178 + Math.PI * 31) * i / 180, 178, 31, 16, out var direction, out _);
            var inside = new Point(Math.Clamp(p.X, 16, 224), Math.Clamp(p.Y, 16, 46));
            Assert.AreEqual(16, (p - inside).Length, 1e-6);
            Assert.AreEqual(1, direction.Length, 1e-6);
        }
        StringAssert.Contains(Source("Components/CapsuleVolumeWaterOverlay.cs"), "EndCap(true)");
        StringAssert.Contains(Source("Components/CapsuleVolumeWaterOverlay.cs"), "SampleWaterSurface(rect, surfaceBaseY, exposure, radius)");
        StringAssert.Contains(Source("Components/CapsuleVolumeWaterOverlay.cs"), "SystemColors.WindowTextBrush");
        StringAssert.Contains(Source("Components/CapsuleKineticStage.cs"), "if (Vertical) dc.PushTransform");
        StringAssert.Contains(Source("Components/CapsuleRimLight.Reflection.cs"), "vertical ? edge.Y : edge.X");
        StringAssert.Contains(Source("Components/CapsuleUpdateOverlay.cs"), "SystemColors.HighlightBrush : RailTrackBrush");
    }


    [TestMethod]
    public void Bug1172_SurfacePressAndRelease()
    {
        StringAssert.Contains(Source("Components/TaskBarMediaControl.xaml.cs"), "OwnsSurfaceRelease(sender, e)");
        StringAssert.Contains(Source("Components/TaskBarMediaControl.xaml.cs"), "TaskbarFavoriteButton, TaskbarDeviceButton, TaskbarVolumeButton");
        StringAssert.Contains(Source("Components/TaskBarMediaControl.xaml.cs"), "TaskbarDirectFullPanelHandle })");
    }


    [STATestMethod]
    public void Bug1173_TrayKeyCursorAndDisplayContracts()
    {
        Assert.IsTrue(ShellTrayIconService.ContextFromKeyboard(0x43211234, null, 50));
        Assert.IsFalse(ShellTrayIconService.ContextFromKeyboard(0x43211234, 32, 50));
        Assert.IsTrue(ShellTrayIconService.ContextFromKeyboard(-1, 32, 50));
        var pixels = LuxuryResizeCursorFactory.RenderCursorBgraPixels(LuxuryResizeCursorKind.NorthSouth, 40);
        var mask = LuxuryResizeCursorFactory.BuildCursorMask(pixels, 40);
        Assert.AreEqual(240, mask.Length);
        Assert.IsTrue(mask.Any(b => b != 0));
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int a = pixels[i + 3];
            Assert.IsTrue(pixels[i] <= a && pixels[i + 1] <= a && pixels[i + 2] <= a);
        }
        var names = AFMediaBar.Classes.Utils.MonitorUtil.ActiveDisplayNames();
        foreach (var screen in AFMediaBar.Classes.Utils.MonitorUtil.GetMonitors(includeDisplayNames: true))
        {
            Assert.IsTrue(screen.dpiX > 0 && screen.workArea.Width > 0);
            if (names.TryGetValue(screen.deviceId, out var expected))
                Assert.AreEqual(expected, screen.deviceName);
        }
    }

    [TestMethod]
    public void Bug1173_FloatingSampleRequiresAnUncoveredHostAndSeparateStrip()
    {
        var box = new Int32Rect(10, 10, 100, 30);
        var surface = new ScreenBackgroundSampler.TaskbarSurface(1, 0, box);
        var strip = new Int32Rect(10, 42, 100, 4);
        Assert.IsFalse(ScreenBackgroundSampler.CanSample(strip, surface, _ => 1, (h, _) => h));
        Assert.IsFalse(ScreenBackgroundSampler.CanSample(strip, surface, _ => 2, (h, _) => h));
        Assert.IsTrue(ScreenBackgroundSampler.CanSample(strip, surface, p => p.Y > 40 ? 2 : 1, (h, _) => h));
    }


    [TestMethod]
    public void Bug1174_HighRefreshDoesNotOverrunTheTier()
    {
        long next = 0;
        Assert.IsTrue(DisplayRefreshRatePolicy.AcceptAnimationFrame(ref next, 100));
        Assert.IsTrue(next > 100);
        Assert.IsFalse(DisplayRefreshRatePolicy.AcceptAnimationFrame(ref next, next - 1));
        Assert.IsTrue(DisplayRefreshRatePolicy.AcceptAnimationFrame(ref next, next));
        var geometry = AFMediaBar.Components.FrozenDrawing.Value(new System.Windows.Media.TranslateTransform(1, 2));
        Assert.IsTrue(geometry.IsFrozen);
    }


    [TestMethod]
    public void Bug1175_KeyboardPressedInkAndSystemPalette()
    {
        StringAssert.Contains(Source("Resources/SettingsCaption.xaml"), "MouseOverButtonsForeground");
        StringAssert.Contains(Source("Resources/SettingsAppearanceResources.xaml"), "Stroke=\"{TemplateBinding Foreground}\"");
        StringAssert.Contains(Source("Views/Windows/FullPanelPreferencesWindow.xaml"), "AutomationProperties.LiveSetting=\"Polite\"");
        StringAssert.Contains(Source("Components/GradFlowColorPicker.cs"), "Loc.Panel.Preferences.Material.Channel.");
        StringAssert.Contains(Source("Views/Windows/TaskbarWindow.xaml"), "AfPopupShadowVisibility");
        StringAssert.Contains(Source("Views/Windows/CapsuleGestureGuide.cs"), "SystemColors.WindowTextBrush");
    }


    [TestMethod]
    public void Bug1176_DesktopKeyboardAndPopup()
    {
        StringAssert.Contains(Source("Views/Windows/DesktopMusicCardWindow.xaml"), "KeyboardNavigation.TabNavigation=\"Cycle\"");
        StringAssert.Contains(Source("Views/Windows/DesktopMusicCardWindow.xaml"), "<ToggleButton x:Name=\"PopLyricsToggleButton\"");
        StringAssert.Contains(Source("Views/Windows/DesktopMusicCardWindow.xaml"), "IsKeyboardFocusWithinChanged=\"SquareStageFocusChanged\"");
        StringAssert.Contains(Source("Views/Windows/DesktopMusicCardWindow.Styles.cs"), "PopLyricsToggleButton.IsChecked = _lyricsVisible");
        StringAssert.Contains(Source("Views/Windows/DesktopMusicCardWindow.Styles.cs"), "SystemColors.HighlightTextBrush");
        StringAssert.Contains(Source("Views/Windows/DesktopMusicCardWindow.xaml.cs"), "BarProgressHitHost.IsKeyboardFocused");
    }


    [TestMethod]
    public void Bug1177_HighContrastPaletteRefresh()
    {
        StringAssert.Contains(Source("Components/StandbySleeveArt.cs"), "_systemInks != inks");
        StringAssert.Contains(Source("Components/PanelMelodyStage.cs"), "_systemInks == inks");
        for (int i = 0; i <= 255; i++)
        {
            var background = System.Windows.Media.Color.FromRgb((byte)i, (byte)i, (byte)i);
            var ink = DesktopMusicCardWindow.ReadableTurntableInk(background, background);
            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(ink, background) >= 4.5);
        }
        StringAssert.Contains(Source("Views/Windows/DesktopMusicCardWindow.Sleeve.cs"), "SystemColors.WindowTextBrush");
        StringAssert.Contains(Source("Components/CardSettingsPreview.xaml.cs"), "ContrastTurntable.Visibility");
    }

}
