using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Pixel = System.Drawing.Point;

namespace AFMediaBar.Layout.Tests;

[TestClass, DoNotParallelize]
public sealed class DesktopCapsuleTests
{
    [TestMethod]
    public void TrackNoticesIgnoreTimelineChangesLateMetadataAndShortInterruptions()
    {
        var notice = new GameTrackNotice();
        var song = MediaSnapshot.Disconnected with { IsConnected = true, IsPlaying = true,
            SourceId = "One", Title = "First", Artist = "" };
        Assert.IsFalse(notice.Observe(1, song with { Title = " " }, 1));
        Assert.IsFalse(notice.Observe(1, song with { IsPlaying = false }, 2));
        Assert.IsTrue(notice.Observe(1, song, 50));
        Assert.AreEqual(4050L, notice.HideAt);
        song = song with { Artist = "A" };
        Assert.IsTrue(notice.Observe(1, song, 4049));
        Assert.IsFalse(notice.Observe(1, song with { Position = 80 }, 4050));
        Assert.IsFalse(notice.Observe(1, MediaSnapshot.Disconnected, 4500));
        Assert.IsFalse(notice.Observe(1, song with { IsPlaying = false }, 4999));
        Assert.IsFalse(notice.Observe(1, song with { SourceId = "ONE" }, 5000));
        Assert.IsTrue(notice.Observe(1, song with { Artist = "B" }, 5050));
        Assert.IsTrue(notice.Observe(1, song with { Title = "Second" }, 5100));
        Assert.AreEqual(9100L, notice.HideAt);
        Assert.IsTrue(notice.Observe(1, song with { Title = "Second", SourceId = "Two" }, 9500));
        Assert.IsTrue(notice.Observe(2, song with { Title = "Second", SourceId = "Two" }, 15000));
        notice.Reset();
        Assert.IsTrue(notice.Observe(2, song with { Title = "Second", SourceId = "Two" }, 20000));
    }

    [TestMethod]
    public void QuickGameShortcutRestoresTheLastScopeButExplicitOffDisablesBoth()
    {
        var off = TaskbarExperienceSettings.Default.WithFullscreenScope(OverlayScope.Off);
        Assert.AreEqual(OverlayScope.Off, off.FullscreenScope);
        var all = off.WithFullscreenScope(OverlayScope.AllFullscreen);
        foreach (var initial in new[] { off, all })
        {
            var game = initial.WithFullscreenScope(OverlayScope.Games);
            Assert.AreEqual(OverlayScope.Games, game.FullscreenScope);
            Assert.IsTrue(game.ShowOnFullscreen(true));
            Assert.IsFalse(game.ShowOnFullscreen(false));
            Assert.AreEqual(initial, game with { GameModeEnabled = false });
            Assert.AreEqual(off, game.WithFullscreenScope(OverlayScope.Off));
            Assert.AreEqual(all, game.WithFullscreenScope(OverlayScope.AllFullscreen));
            Assert.AreEqual(game, game.WithFullscreenScope((OverlayScope)(-1)));
        }
    }

    [TestMethod]
    [DataRow(GameCapsuleStyle.Full)]
    [DataRow(GameCapsuleStyle.Lyrics)]
    public void GameTimingRemembersLayoutAndControlsAcrossNoticesAndRestarts(GameCapsuleStyle layout)
    {
        var initial = TaskbarExperienceSettings.Default with
        {
            GameModeEnabled = true, GameCapsule = new(layout, true, false, true),
            FullscreenCapsuleEnabled = true, FullscreenCapsuleCompact = true
        };
        var paused = MediaSnapshot.Disconnected with { IsConnected = true, IsPlaying = false };
        Assert.AreEqual(OverlayTiming.Playing, initial.DisplayTiming);
        Assert.IsFalse(GameCapsuleWindow.CanShowTrack(paused, initial));
        var notice = initial.WithDisplayTiming(OverlayTiming.TrackNotice);
        var restored = JsonSerializer.Deserialize<TaskbarExperienceSettings>(JsonSerializer.Serialize(notice)).Normalize();
        Assert.AreEqual(OverlayTiming.TrackNotice, restored.DisplayTiming);
        Assert.IsFalse(restored.OverlayClickable || restored.OverlayMotion || restored.OverlayKeepPaused);
        var keep = restored.WithDisplayTiming(OverlayTiming.IncludePaused);
        Assert.AreEqual(layout, keep.GameCapsule.Style);
        Assert.IsTrue(keep.OverlayClickable && keep.OverlayMotion && keep.OverlayKeepPaused);
        Assert.IsTrue(GameCapsuleWindow.CanShowTrack(paused, keep));
        Assert.IsFalse(GameCapsuleWindow.CanShowTrack(MediaSnapshot.Disconnected, keep));
        Assert.AreEqual(initial, keep.WithDisplayTiming(OverlayTiming.Playing));
        var normal = keep with { GameModeEnabled = false };
        Assert.AreEqual(OverlayTiming.Playing, normal.DisplayTiming);
        Assert.AreEqual(normal, normal.WithDisplayTiming(OverlayTiming.TrackNotice));
        Assert.AreEqual(normal, normal.WithDisplayTiming((OverlayTiming)(-1)));
        var normalPaused = normal.WithDisplayTiming(OverlayTiming.IncludePaused);
        Assert.IsTrue(normalPaused.FullscreenCapsuleKeepPaused);
        Assert.AreEqual(keep.GameCapsule, normalPaused.GameCapsule);
    }

    [TestMethod]
    public void LegacyNoticeHintCanBeChangedToKeepPausedWithoutEnablingClicks()
    {
        var game = TaskbarExperienceSettings.Default with
        {
            GameModeEnabled = true, GameCapsule = new(GameCapsuleStyle.TrackNotice, false, true, false)
        };
        Assert.AreEqual(OverlayTiming.TrackNotice, game.DisplayTiming);
        var keep = game.WithDisplayTiming(OverlayTiming.IncludePaused);
        Assert.IsTrue(keep.OverlayKeepPaused && keep.OverlayCompact);
        Assert.IsFalse(keep.TrackNoticeOnly || keep.OverlayClickable);
    }

    [TestMethod]
    public void GameControlsAreIndependentAndNeverCaptureInputInNoticeMode()
    {
        var initial = TaskbarExperienceSettings.Default with { FullscreenCapsuleEnabled = true,
            FullscreenCapsuleClickable = true, FullscreenCapsuleKeepPaused = true, FullscreenCapsuleMotion = true };
        var game = initial with { GameModeEnabled = true };
        Assert.IsFalse(game.OverlayClickable || game.OverlayKeepPaused || game.OverlayMotion);
        game = game with { GameCapsule = new(GameCapsuleStyle.TrackNotice, true, true, true) };
        var saved = JsonSerializer.Deserialize<TaskbarExperienceSettings>(JsonSerializer.Serialize(game)).Normalize();
        Assert.IsTrue(saved.TrackNoticeOnly && saved.OverlayCompact);
        Assert.IsFalse(saved.OverlayClickable || saved.OverlayKeepPaused || saved.OverlayMotion);
        var full = saved.WithOverlayCompact(false);
        Assert.IsTrue(full.OverlayClickable && full.OverlayKeepPaused && full.OverlayMotion);
        var normal = saved with { GameModeEnabled = false };
        Assert.IsFalse(normal.TrackNoticeOnly);
        Assert.IsTrue(normal.OverlayClickable && normal.OverlayKeepPaused && normal.OverlayMotion);
        var unknown = (game with { GameCapsule = new((GameCapsuleStyle)99, true, true, true) }).Normalize();
        Assert.IsTrue(unknown.OverlayCompact && !unknown.OverlayClickable);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void GameModeRemembersItsOwnPositionAndRestoresThePreviousFullscreenProfile(bool keep)
    {
        var before = SettingsManager.Current;
        try
        {
            var original = JsonSerializer.Deserialize<TaskbarExperienceSettings>("{}").Normalize() with
            {
                FullscreenPosition = new(.25, .91), FullscreenCapsuleEnabled = keep,
                FullscreenCapsuleCompact = false, FullscreenCapsuleMotion = true
            };
            Assert.IsFalse(original.GameModeEnabled);
            SettingsManager.Current = new AppSettings { TaskbarExperience = original };
            SettingsManager.SetGameMode(true);
            var game = SettingsManager.Current.TaskbarExperience;
            Assert.IsTrue(game.ShowOnFullscreen(true) && game.OverlayCompact && game.OverlayEnabled);
            Assert.IsFalse(game.ShowOnFullscreen(false));
            Assert.IsFalse(game.FullscreenCapsuleClickable);
            Assert.AreEqual(new FullscreenCapsulePosition(1, 0), game.OverlayPosition);
            Assert.AreEqual(new Pixel(1583, 12),
                GameCapsuleGesture.Restore(game.OverlayPosition, new(0, 0, 1920, 1080), 325, 45, 1.25));
            var moved = game.WithOverlayPosition(new(.1, .8)).WithOverlayCompact(false);
            SettingsManager.SetTaskbarExperienceSettings(JsonSerializer.Deserialize<TaskbarExperienceSettings>(
                JsonSerializer.Serialize(moved)).Normalize());
            SettingsManager.SetGameMode(false);
            var normal = SettingsManager.Current.TaskbarExperience;
            Assert.AreEqual(keep, normal.ShowOnFullscreen(true));
            Assert.AreEqual(keep, normal.ShowOnFullscreen(false));
            Assert.AreEqual(original.FullscreenPosition, normal.OverlayPosition);
            Assert.IsFalse(normal.OverlayCompact);
            Assert.IsTrue(normal.FullscreenCapsuleMotion);
            SettingsManager.SetGameMode(true);
            var restored = SettingsManager.Current.TaskbarExperience;
            Assert.IsFalse(restored.OverlayCompact);
            Assert.AreEqual(new FullscreenCapsulePosition(.1, .8), restored.OverlayPosition);
            Assert.IsNull(restored.WithOverlayPosition(null).Normalize().OverlayPosition);
            Assert.AreEqual(new FullscreenCapsulePosition(1, 0),
                restored.WithOverlayPosition(new(double.NaN, .5)).Normalize().OverlayPosition);
        }
        finally { SettingsManager.Current = before; }
    }

    [TestMethod]
    public void CornersStayOnTheWorkAreaAcrossDpiWidthAndMonitorChanges()
    {
        var work = new Rect(-2550, -120, 2510, 1360);
        var snapped = GameCapsuleGesture.SnapDesktop(new(-2518, 1134), work, 600, 80, 1.5);
        Assert.AreEqual(new Pixel(-2535, 1145), snapped);
        Assert.AreEqual(new Pixel(-2535, 480), GameCapsuleGesture.SnapDesktop(new(-2522, 480), work, 600, 80, 1.5));
        Assert.AreEqual(new Pixel(-2500, 480), GameCapsuleGesture.SnapDesktop(new(-2500, 480), work, 600, 80, 1.5));
        var remembered = GameCapsuleGesture.Remember(snapped, work, 600, 80, 1.5, null);
        var saved = new DesktopCapsulePosition("A", remembered.X, remembered.Y);
        var smaller = new Rect(40, 60, 1280, 660);
        Assert.AreEqual(new Pixel(60, 580), GameCapsuleGesture.RestoreDesktop(saved, smaller, 900, 120, 2));
        Assert.AreEqual(new Pixel(400, 580), GameCapsuleGesture.RestoreDesktop(null, smaller, 900, 120, 2));
        var first = new MonitorUtil.MonitorInfo { deviceId = "A", monitorArea = work };
        var second = new MonitorUtil.MonitorInfo { deviceId = "B", monitorArea = smaller, isPrimary = true };
        Assert.AreEqual("B", GameCapsuleGesture.DesktopScreen([second], saved.DeviceId, null).deviceId);
        Assert.AreEqual("A", GameCapsuleGesture.DesktopScreen([second, first], "a", "B").deviceId);
        Assert.AreEqual("A", GameCapsuleGesture.DesktopScreen([second, first], null, "A").deviceId);
    }

    [TestMethod]
    public void IndependentOfFullscreenAndCompatibleWithOldSettings()
    {
        var old = JsonSerializer.Deserialize<TaskbarExperienceSettings>("{}").Normalize();
        Assert.IsFalse(old.FloatingCapsuleEnabled || old.FloatingCapsuleLocked);
        Assert.IsNull(old.FloatingCapsulePosition);
        var updated = old with
        {
            FloatingCapsuleEnabled = true, FloatingCapsuleLocked = true,
            FloatingCapsulePosition = new("secondary", .18, .64), FullscreenPosition = new(.83, .24)
        };
        var read = JsonSerializer.Deserialize<TaskbarExperienceSettings>(JsonSerializer.Serialize(updated)).Normalize();
        Assert.AreEqual(updated.FloatingCapsulePosition, read.FloatingCapsulePosition);
        Assert.AreEqual(updated.FullscreenPosition, read.FullscreenPosition);
        Assert.IsTrue(read.FloatingCapsuleEnabled && read.FloatingCapsuleLocked);
        Assert.IsNull((read with { FloatingCapsulePosition = new("secondary", double.NaN, 1) }).Normalize().FloatingCapsulePosition);
        Assert.IsNull((read with { FloatingCapsulePosition = new("", .5, .5) }).Normalize().FloatingCapsulePosition);
    }

    [STATestMethod]
    public void IdleCapsuleRestoresBehindFullscreenAndCanDockWhileLocked()
    {
        const int origin = -20000;
        var area = new Rect(origin, origin, 1280, 800);
        var screen = new MonitorUtil.MonitorInfo
            { deviceId = "A", workArea = area, monitorArea = area, dpiX = 96, dpiY = 96 };
        var original = SettingsManager.Current;
        GameCapsuleWindow? window = null;
        var saved = new DesktopCapsulePosition("A", 0, 0);
        try
        {
            SettingsManager.Current = new AppSettings
            {
                TaskbarExperience = TaskbarExperienceSettings.Default with
                {
                    FloatingCapsuleEnabled = true, FloatingCapsuleLocked = true,
                    FloatingCapsulePosition = saved, FullscreenCapsuleEnabled = false
                }
            };
            window = new GameCapsuleWindow(0, screen,
                (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService)))
                { Left = origin, Top = origin, Topmost = false, Opacity = 0 };
            window.Present(MediaSnapshot.Disconnected, 384);
            window.RestoreDesktop();
            Assert.AreEqual(1d, window.Opacity);
            Assert.AreEqual(Visibility.Hidden, window.Controls.Visibility);
            Assert.AreEqual(Cursors.Arrow, window.Cursor);
            window.SetPassive(true);
            Assert.AreEqual(0d, window.Opacity);
            window.Update(MediaSnapshot.Disconnected with { IsConnected = true, IsPlaying = true, Title = "Melos", SourceId = "test" });
            Assert.AreEqual(Visibility.Visible, window.Controls.Visibility);
            Assert.AreEqual(0d, window.Opacity);
            SettingsManager.SetGameMode(true);
            window.SetPassive(true, isGame: false);
            Assert.AreEqual(0d, window.Opacity);
            window.SetPassive(true, isGame: true);
            Assert.AreEqual(1d, window.Opacity);
            window.SetPassive(true, isGame: false);
            Assert.AreEqual(0d, window.Opacity);
            window.SetPassive(false);
            Assert.AreEqual(1d, window.Opacity);
            window.ReturnToDock();
            Assert.IsFalse(SettingsManager.Current.TaskbarExperience.FloatingCapsuleEnabled);
            Assert.AreEqual(saved, SettingsManager.Current.TaskbarExperience.FloatingCapsulePosition);
        }
        finally
        {
            window?.Close();
            SettingsManager.Current = original;
        }
    }

    [STATestMethod]
    public void SettingsChooseCornersAndLockWithoutChangingPlaybackOrFullscreen()
    {
        var original = SettingsManager.Current;
        try
        {
            var settings = TaskbarExperienceSettings.Default with { FloatingCapsuleEnabled = true, FullscreenPosition = new(.3,.6) };
            SettingsManager.Current = new AppSettings { TaskbarExperience = settings };
            (double X, double Y)? anchor = null;
            FloatingCapsuleSettingsWindow Open() => new(true, (_, _) => { }, () => { }, (x,y) => anchor = (x,y));
            var panel = Open();
            bool closed = false;
            panel.Closed += (_, _) => closed = true;
            Assert.IsTrue(panel.BottomRight.IsChecked);
            panel.TopLeft.RaiseEvent(new RoutedEventArgs(RadioButton.ClickEvent));
            Assert.AreEqual((0d, 0d), anchor);
            Assert.IsTrue(closed);
            panel = Open();
            panel.BottomLeft.RaiseEvent(new RoutedEventArgs(RadioButton.ClickEvent));
            Assert.AreEqual((0d, 1d), anchor);
            panel = Open();
            panel.TopRight.RaiseEvent(new RoutedEventArgs(RadioButton.ClickEvent));
            Assert.AreEqual((1d, 0d), anchor);
            panel = Open();
            panel.BottomRight.RaiseEvent(new RoutedEventArgs(RadioButton.ClickEvent));
            Assert.AreEqual((1d, 1d), anchor);
            panel = Open();
            panel.LockSwitch.IsChecked = true;
            SettingsManager.SetTaskbarExperienceSettings(settings with { FloatingCapsulePosition = new("A", 1, 1) });
            panel.Close();
            var committed = SettingsManager.Current.TaskbarExperience;
            Assert.IsTrue(committed.FloatingCapsuleLocked);
            Assert.AreEqual(new DesktopCapsulePosition("A", 1, 1), committed.FloatingCapsulePosition);
            Assert.AreEqual(settings.FullscreenPosition, committed.FullscreenPosition);
            Assert.IsTrue(committed.FloatingCapsuleEnabled);
        }
        finally { SettingsManager.Current = original; }
    }
}
