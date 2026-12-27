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
