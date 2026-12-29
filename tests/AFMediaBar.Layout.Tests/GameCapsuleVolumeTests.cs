using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass, DoNotParallelize]
public sealed class GameCapsuleVolumeTests
{
    [TestMethod]
    public void Bug1406_OnlyTheRetainedOwnerMayHandleVolumeWithTheTaskbarOff()
    {
        Assert.IsTrue(TaskbarWindow.CanRouteFullscreenWheel(true, true, false));
        Assert.IsTrue(TaskbarWindow.CanRouteFullscreenWheel(false, false, true));
        Assert.IsFalse(TaskbarWindow.CanRouteFullscreenWheel(true, false, true));
        Assert.IsFalse(TaskbarWindow.CanRouteFullscreenWheel(false, false, false));
        Assert.IsFalse(TaskbarWindow.CanRouteFullscreenWheel(true, false, false));
    }

    [STATestMethod]
    public void FullscreenWheel_UsesTheVisiblePlayerAndNeverChangesClickThroughOrFocus()
    {
        var saved = SettingsManager.Current;
        var area = new Rect(-23000, -23000, 1920, 1080);
        var screen = new MonitorUtil.MonitorInfo { monitorArea = area, workArea = area, dpiX = 96, dpiY = 96 };
        var media = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));
        var current = typeof(MediaSessionService).GetProperty(nameof(media.CurrentSnapshot))!;
        var song = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = true, Title = "First", SourceId = "Player A", CanPlayPause = true
        };
        current.SetValue(media, song);
        var window = new GameCapsuleWindow(3, screen, media) { Topmost = false };
        var steps = new List<int>();
        window.VolumeWheelRequested = (_, count) => { steps.Add(count); return true; };
        try
        {
            var profile = TaskbarExperienceSettings.Default with
            {
                GameModeEnabled = true, FullscreenCapsuleEnabled = true, FullscreenCapsuleClickable = true
            };
            SettingsManager.Current = new AppSettings { TaskbarBarEnabled = true, TaskbarExperience = profile };
            window.Present(song, 420);
            window.SetExclusiveFullscreen(false);
            Assert.IsFalse(window.TryVolumeWheel(120, 3)); // Game defaults stay passive, even with a clickable video overlay.
            void Change(GameCapsuleStyle style)
            {
                SettingsManager.Current.TaskbarExperience = profile with { GameCapsule = new(style, true, true, false) };
                window.RefreshPresentation();
                window.UpdateLayout();
            }

            Change(GameCapsuleStyle.TrackNotice);
            Assert.IsFalse(window.TryVolumeWheel(120, 3));
            foreach (var style in new[] { GameCapsuleStyle.Lyrics, GameCapsuleStyle.Full })
            {
                Change(style);
                Assert.IsFalse(window.TryVolumeWheel(0, 3));
                Assert.IsFalse(window.TryVolumeWheel(120, 4));
                Assert.IsTrue(window.TryVolumeWheel(240, 3));
                Assert.IsTrue(window.TryVolumeWheel(-120, 3));
                Assert.IsFalse(window.IsActive || window.ShowActivated || window.Controls.IsHitTestVisible);
                var bar = window.Controls;
                var size = window.RenderSize;
                window.ShowVolumeReadout(42);
                window.UpdateLayout();
                var readout = bar.SongInfoStackPanel.Children.OfType<Viewbox>().Single();
                Assert.IsTrue(readout.IsVisible && readout.ActualWidth > 0 && readout.ActualHeight > 0);
                StringAssert.Contains(((TextBlock)readout.Child).Text, "42%");
                Assert.IsFalse(bar.SongInfoSurface.IsVisible || window.CanSampleAudio);
                Assert.IsTrue(bar.TaskbarMediaControlsSurface.IsVisible);
                Assert.AreEqual(size, window.RenderSize);
                window.ShowVolumeReadout(null);
                Assert.IsFalse(((TextBlock)readout.Child).Text.Contains("42%"));
                window.SetExclusiveFullscreen(true);
                Assert.IsFalse(window.TryVolumeWheel(120, 3));
                Assert.IsTrue(bar.SongInfoSurface.IsVisible);
                window.SetExclusiveFullscreen(false);
            }

            current.SetValue(media, song with { SourceId = "Player B" });
            Assert.IsFalse(window.TryVolumeWheel(120, 3));
            current.SetValue(media, song);
            window.DeferDisconnect();
            Assert.IsFalse(window.TryVolumeWheel(120, 3));
            SettingsManager.Current.TaskbarExperience = profile with { GameModeEnabled = false, FullscreenCapsuleKeepPaused = true };
            window.Update(song with { IsPlaying = false });
            window.RefreshPresentation();
            Assert.IsTrue(window.TryVolumeWheel(60, 3));
            CollectionAssert.AreEqual(new[] { 2, -1, 2, -1, 1 }, steps);
            window.ShowVolumeReadout(62);
            var hold = (DispatcherTimer)typeof(GameCapsuleWindow)
                .GetField("_volumeHold", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            Assert.IsTrue(hold.IsEnabled);
            window.HideVolumeReadout();
            Assert.IsFalse(hold.IsEnabled);
            Assert.IsTrue(window.Controls.SongInfoSurface.IsVisible);
            window.VolumeWheelRequested = (_, _) => false;
            Assert.IsFalse(window.TryVolumeWheel(120, 3));
            window.ShowVolumeReadout(58);
            Assert.IsTrue(hold.IsEnabled);
            window.Close();
            Assert.IsFalse(hold.IsEnabled);
            Assert.IsNull(window.VolumeWheelRequested);
            Assert.IsFalse(window.TryVolumeWheel(120, 3));
        }
        finally
        {
            if (window.VolumeWheelRequested != null) window.Close();
            SettingsManager.Current = saved;
        }
    }
}
