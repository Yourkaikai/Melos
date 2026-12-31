using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass, DoNotParallelize]
public sealed class GameCapsuleTransportTests
{
    [STATestMethod, TestCategory("BUG-1413")]
    public void Bug1413_FullscreenTransportOwnsOneButtonPairWithoutMovingThePointerOrCapturing()
    {
        var saved = SettingsManager.Current;
        var area = new Rect(-23000, -23000, 1920, 1080);
        var screen = new MonitorUtil.MonitorInfo { monitorArea = area, workArea = area, dpiX = 168, dpiY = 168 };
        var media = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));
        var current = typeof(MediaSessionService).GetProperty(nameof(media.CurrentSnapshot))!;
        var song = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = true, Title = "First", SourceId = "Player A", CanPlayPause = true,
            CanSkipNext = true, CanSkipPrevious = true, Duration = 220, Position = 37, TimelineUpdatedAt = DateTimeOffset.UtcNow
        };
        current.SetValue(media, song);
        using var host = new HwndSource(new HwndSourceParameters("Hidden game fixture", 1920, 1080)
        {
            WindowStyle = unchecked((int)0x80000000), PositionX = -23000, PositionY = -23000
        });
        bool cursorVisible = true;
        nint foreground = host.Handle;
        var window = new GameCapsuleWindow(0, screen, media, readFullscreenPointer: () => (foreground, cursorVisible))
        {
            Topmost = false, Left = -22000, Top = -22000
        };
        window.VolumeWheelRequested = (_, _) => true;
        var requested = new List<string>();
        var bar = window.Controls;
        bar.RequestPlaybackAsync = (_, playing) => { requested.Add(playing ? "play" : "pause"); return Task.FromResult(false); };
        bar.SkipNextRequested += (_, _) => requested.Add("next");
        bar.SkipPreviousRequested += (_, _) => requested.Add("previous");
        try
        {
            var profile = TaskbarExperienceSettings.Default with
            {
                FullscreenCapsuleEnabled = true, FullscreenCapsuleClickable = true, FullscreenCapsuleKeepPaused = true
            };
            SettingsManager.Current = new AppSettings { TaskbarBarEnabled = true, TaskbarExperience = profile };
            window.Present(song, 420);
            window.RestoreDesktop();
            window.SetPassive(true);
            window.ShowVolumeReadout(48);
            window.UpdateLayout();

            // A floating capsule entering fullscreen uses the same playback-only
            // hook as the automatic one, without needing an active game in CI.
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var hook = typeof(GameCapsuleWindow).GetMethod("CapsuleWindowProc", flags)!.CreateDelegate<HwndSourceHook>(window);
            var hwnd = new WindowInteropHelper(window).Handle;
            var button = bar.TaskbarRestPlayPauseButton;
            Point Center(Button target) => target.TranslatePoint(new(target.ActualWidth / 2, target.ActualHeight / 2), window);
            bool Send(int message, Point point, int buttons = 0)
            {
                var px = PresentationSource.FromVisual(window)!.CompositionTarget!.TransformToDevice.Transform(point);
                int packed = ((int)Math.Round(px.Y) << 16) | ((int)Math.Round(px.X) & 65535);
                bool handled = false;
                hook(hwnd, message, buttons, packed, ref handled);
                return handled;
            }
            void Down(Button target)
            {
                var center = Center(target);
                Assert.AreEqual(Cursors.Hand, (window.InputHitTest(center) as FrameworkElement)?.Cursor);
                Assert.IsTrue(Send(NativeMethods.WM_LBUTTONDOWN, center, 1));
                Assert.IsFalse(window.IsActive || window.IsMouseCaptured);
            }
            void Up(Button target) => Assert.IsTrue(Send(NativeMethods.WM_LBUTTONUP, Center(target)));
            void Drain() => window.Dispatcher.Invoke(static () => { }, DispatcherPriority.Input);

            Assert.IsFalse(bar.SongInfoSurface.IsVisible);
            Assert.IsFalse(NativeMethods.IsWindowVisible(host.Handle));
            Assert.IsTrue(window.CoveredBy(host.Handle));
            Assert.IsFalse(window.CoveredBy(hwnd));
            bool activated = false;
            Assert.AreEqual((nint)3, hook(hwnd, 0x0021, hwnd, 0, ref activated));
            Assert.IsTrue(activated);
            Assert.IsFalse(Send(NativeMethods.WM_LBUTTONDOWN, new Point(-1, -1), 1));
            foreground = hwnd;
            Down(button);
            Assert.IsFalse(Send(NativeMethods.WM_LBUTTONUP, Center(button)), "Unrelated foreground owns another screen");
            foreground = host.Handle;
            cursorVisible = false;
            Down(button);
            Assert.IsFalse(Send(NativeMethods.WM_LBUTTONUP, Center(button)));
            Assert.IsTrue(window.BeginTransportPress(Center(button)), "Consume routed presses with a hidden cursor");
            Assert.IsFalse(window.ReleaseTransportPress(Center(button), false));
            cursorVisible = true;
            Down(button);
            cursorVisible = false;
            Up(button);
            cursorVisible = true;
            Drain();
            Down(button);
            Up(button);
            foreground = hwnd;
            Drain();
            foreground = host.Handle;
            Assert.AreEqual(0, requested.Count, "Hidden pointers and stale fullscreen ownership cannot send commands");
            Down(button);
            window.Update(song with { Position = 37.3, TimelineUpdatedAt = DateTimeOffset.UtcNow });
            window.UpdateLayout();
            Up(button);
            Assert.IsFalse(window.ReleaseTransportPress(Center(button), false));
            Assert.AreEqual(0, requested.Count, "No command inside the window procedure");
            Drain();
            foreach (var skip in new[] { bar.TaskbarRestPreviousButton, bar.TaskbarRestNextButton })
            {
                Down(skip);
                Up(skip);
                Drain();
            }
            var paused = song with { IsPlaying = false };
            current.SetValue(media, paused);
            window.Update(paused);
            window.UpdateLayout();
            Down(button);
            Up(button);
            Drain();
            CollectionAssert.AreEqual(new[] { "pause", "previous", "next", "play" }, requested);
            requested.Clear();
            Down(button);
            var nearEdge = button.TranslatePoint(new Point(button.ActualWidth / 2, -1), window);
            Assert.IsTrue(Send(0x0200, nearEdge, 1), "Keep a small excursion in the same press");
            Up(button);
            Drain();
            CollectionAssert.AreEqual(new[] { "play" }, requested);
            requested.Clear();
            Down(button);
            Assert.IsTrue(Send(0x0200, nearEdge, 1));
            Assert.IsTrue(Send(NativeMethods.WM_LBUTTONUP, nearEdge), "An excursion does not extend the release area");
            Down(button);
            Assert.IsFalse(window.TryVolumeWheel(120, foreground));
            Assert.IsFalse(Send(NativeMethods.WM_MOUSEWHEEL, Center(button), 120 << 16));
            Assert.IsTrue(window.TryVolumeWheel(120, foreground), "Wheel without a held button clears a missing release");
            Assert.IsFalse(Send(NativeMethods.WM_LBUTTONUP, Center(button)));

            foreach (int cancel in new[] { 0x001F, 0x0200, 0x0204, 0x0215, 0x02A3 })
            {
                Down(button);
                Assert.IsFalse(Send(cancel, new Point(-1, -1), 1));
                Assert.IsFalse(Send(NativeMethods.WM_LBUTTONUP, Center(button)));
            }
            Down(button);
            Up(bar.TaskbarRestNextButton);
            Down(button);
            window.Update(song with { Title = "Other" });
            Assert.IsFalse(Send(NativeMethods.WM_LBUTTONUP, Center(button)));
            current.SetValue(media, song);
            window.Update(song);
            window.UpdateLayout();
            foreach (var changed in new[] { song with { SourceId = "Player B" }, song with { Duration = 420 }, paused })
            {
                Down(button);
                Up(button);
                current.SetValue(media, changed);
                Drain();
                current.SetValue(media, song);
            }
            Down(button);
            Up(button);
            typeof(MediaSessionService).GetField("_transportSourceVersion", flags)!.SetValue(media, 2);
            Drain();
            Down(button);
            Up(button);
            SettingsManager.Current.TaskbarExperience = profile with { FullscreenCapsuleClickable = false };
            Drain();
            SettingsManager.Current.TaskbarExperience = profile;
            Assert.AreEqual(0, requested.Count, "A changed player, state or permission must retire a queued tap");
            Down(button);
            Up(button);
            window.SetExclusiveFullscreen(true);
            window.SetPassive(true);
            Drain();
            Assert.IsFalse(Send(NativeMethods.WM_LBUTTONDOWN, Center(button), 1));
            Assert.IsFalse(Send(NativeMethods.WM_LBUTTONUP, Center(button)));
            Assert.AreEqual(0, requested.Count);
            Assert.IsFalse(window.IsActive || window.IsMouseCaptured || window.ShowActivated);
        }
        finally
        {
            window.Close();
            SettingsManager.Current = saved;
        }
    }
}
