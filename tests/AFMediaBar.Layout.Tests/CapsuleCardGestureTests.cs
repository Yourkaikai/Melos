using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PixelRect = System.Drawing.Rectangle;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class CapsuleCardGestureTests
{
    [STATestMethod, DoNotParallelize]
    public void Bug636_DetachedButtonsHaveTheirOwnHitTargetsBeforeDragOrResize()
    {
        var saved = SettingsManager.Current;
        var monitor = new MonitorUtil.MonitorInfo { monitorArea = new Rect(0, 0, 1920, 1080), dpiX = 96, dpiY = 96 };
        GameCapsuleWindow? window = null;
        try
        {
            SettingsManager.Current = new AppSettings
            {
                TaskbarExperience = TaskbarExperienceSettings.Default with
                {
                    MediaControlsVisible = true, SpectrumVisible = false,
                    RestProgressVisible = true, CapsuleProgressSeekEnabled = true
                }
            };
            window = new GameCapsuleWindow(0, monitor,
                (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService)))
                { Left = -20000, Top = -20000, Opacity = 0, Width = 384, Height = 64, SizeToContent = SizeToContent.Manual };
            var bar = window.Controls;
            var song = MediaSnapshot.Disconnected with
            {
                IsConnected = true, SourceId = "test", Title = "First", CanPlayPause = true,
                CanSkipNext = true, CanSkipPrevious = true, IsPlaying = true, CanSeek = true, Duration = 180
            };
            bar.ApplyFloatingLayout(null);
            bar.ApplyPrimaryLength(384);
            window.Update(song);
            window.Show();
            window.UpdateLayout();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            void Set(string name, bool value) => typeof(GameCapsuleWindow).GetField(name, flags)!.SetValue(window, value);
            Point Center(FrameworkElement b) => b.TranslatePoint(new Point(b.ActualWidth/2, b.ActualHeight/2), window);
            bool Hand(FrameworkElement b) => (window.InputHitTest(Center(b)) as FrameworkElement)?.Cursor == System.Windows.Input.Cursors.Hand;
            Set("_landed", true);
            Set("_unlocked", true);
            var buttons = new[] { bar.TaskbarRestPreviousButton, bar.TaskbarRestPlayPauseButton, bar.TaskbarRestNextButton };
            foreach (var button in buttons)
                Assert.IsTrue(button.IsVisible && Hand(button), button.Name);
            var commands = new List<string>();
            bar.SkipPreviousRequested += (_, _) => commands.Add("previous");
            bar.SkipNextRequested += (_, _) => commands.Add("next");
            bar.RequestPlaybackAsync = (_, play) =>
            {
                commands.Add(play ? "play" : "pause");
                return Task.FromResult(true);
            };
            foreach (var button in buttons)
            {
                var point = Center(button);
                Assert.IsTrue(window.BeginTransportPress(point));
                Assert.IsFalse(window.IsMouseCaptured);
                Assert.IsTrue(window.ReleaseTransportPress(point, false));
                Assert.IsFalse(window.ReleaseTransportPress(point, false));
            }
            CollectionAssert.AreEqual(new[] { "previous", "pause", "next" }, commands);
            Assert.IsTrue(window.BeginTransportPress(Center(buttons[0])));
            window.ReleaseTransportPress(Center(buttons[2]), false);
            Assert.IsTrue(window.BeginTransportPress(Center(buttons[2])));
            window.Update(song with { Title = "Second" });
            window.Update(song);
            window.ReleaseTransportPress(Center(buttons[2]), false);
            Assert.IsTrue(window.BeginTransportPress(Center(buttons[2])));
            window.Update(song with { CanSkipNext = false });
            window.Update(song);
            window.ReleaseTransportPress(Center(buttons[2]), false);
            var recording = song with { SourceId = "cloudmusic.exe", NetEaseRecordingId = "1" };
            window.Update(recording);
            Assert.IsTrue(window.BeginTransportPress(Center(buttons[2])));
            window.Update(recording with { NetEaseRecordingId = "2" });
            window.ReleaseTransportPress(Center(buttons[2]), false);
            window.Update(song);
            Assert.IsTrue(window.BeginTransportPress(Center(buttons[1])));
            window.ReleaseTransportPress(Center(buttons[1]), true);
            Assert.AreEqual(3, commands.Count);
            Assert.IsFalse(Hand(bar.SongInfoStackPanel));
            foreach (var name in new[] { "_inFlight", "_returning" })
            {
                Set(name, true);
                Assert.IsFalse(buttons.Any(Hand));
                Set(name, false);
            }
            Set("_unlocked", false);
            Assert.IsFalse(buttons.Any(Hand));
            Set("_playbackOnly", true);
            Assert.IsTrue(buttons.All(Hand));
            window.Update(song with { CanSkipPrevious = false });
            Assert.IsFalse(Hand(buttons[0]));
            Assert.IsTrue(Hand(buttons[1]));
            Assert.IsTrue(window.BeginTransportPress(Center(buttons[0])));
            Assert.IsFalse(window.ReleaseTransportPress(Center(buttons[0]), false));
            Assert.AreEqual(3, commands.Count);
        }
        finally
        {
            window?.Close();
            SettingsManager.Current = saved;
        }
    }

    [STATestMethod, DoNotParallelize]
    [TestCategory("BUG-698")]
    public void Bug698_AutomaticOnlySharesOneGracePeriodAcrossPauseAndDisconnect()
    {
        var saved = SettingsManager.Current;
        var monitor = new MonitorUtil.MonitorInfo { monitorArea = new Rect(0, 0, 1920, 1080), dpiX = 96, dpiY = 96 };
        var media = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));
        var auto = new GameCapsuleWindow(3, monitor, media);
        var manual = new GameCapsuleWindow(0, monitor, media);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var type = typeof(GameCapsuleWindow);
        long? Deadline(GameCapsuleWindow window) => (long?)type.GetField("_inactiveDeadline", flags)!.GetValue(window);
        bool CanControl() => (bool)type.GetProperty("TransportAvailable", flags)!.GetValue(auto)!;
        try
        {
            SettingsManager.Current = new AppSettings { TaskbarBarEnabled = true, TaskbarExperience =
                TaskbarExperienceSettings.Default with { FullscreenCapsuleEnabled = true } };
            var paused = MediaSnapshot.Disconnected with { IsConnected = true, Title = "Test", IsPlaying = false };
            var playing = paused with { IsPlaying = true };
            type.GetField("_playbackOnly", flags)!.SetValue(auto, true);
            auto.Update(playing);
            auto.Update(paused);
            long deadline = Deadline(auto)!.Value;
            Assert.IsTrue(CanControl());
            Assert.IsFalse(auto.ShouldDismiss(3, deadline - 1));
            Assert.IsTrue(auto.ShouldDismiss(3, deadline));
            Assert.IsTrue(auto.ShouldDismiss(4, deadline - 1));
            auto.DeferDisconnect();
            Assert.IsFalse(CanControl());
            auto.Update(paused with { Title = "Next" });
            Assert.IsTrue(CanControl());
            Assert.AreEqual(deadline, Deadline(auto));
            auto.Update(playing);
            Assert.IsNull(Deadline(auto));
            auto.DeferDisconnect();
            var first = Deadline(auto);
            auto.Update(paused);
            auto.Update(paused);
            Assert.AreEqual(first, Deadline(auto));
            manual.Update(paused);
            manual.DeferDisconnect();
            Assert.IsNull(Deadline(manual));

            var path = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Views/Windows");
            var owner = File.ReadAllText(Path.Combine(path, "TaskbarWindow.GameCapsule.cs"));
            StringAssert.Contains(owner, "GameCapsuleWindow.CanShowTrack(_lastSnapshot");
            var create = owner.Split("!_gameCapsule.Matches")[1].Split("_gameCapsule = CreateCapsule")[0];
            StringAssert.Contains(create, "if (_gameCapsule != null || !showTrack) return;");
        }
        finally { auto.Close(); manual.Close(); SettingsManager.Current = saved; }
    }

    [STATestMethod, DoNotParallelize]
    [TestCategory("BUG-1384")]
    public void FullscreenCapsule_OptInRetainsOnlyConnectedTracksAndStopsWhenExclusive()
    {
        var saved = SettingsManager.Current;
        var monitor = new MonitorUtil.MonitorInfo { monitorArea = new Rect(0, 0, 1920, 1080), dpiX = 96, dpiY = 96 };
        var window = new GameCapsuleWindow(1, monitor,
            (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService)));
        try
        {
            var profile = TaskbarExperienceSettings.Default with { FullscreenCapsuleEnabled = true };
            Assert.IsFalse(profile.FullscreenCapsuleKeepPaused || profile.FullscreenCapsuleMotion);
            var paused = MediaSnapshot.Disconnected with { IsConnected = true, Title = "Test", IsPlaying = false };
            Assert.IsFalse(GameCapsuleWindow.CanShowTrack(paused, profile));
            var optIn = profile with { FullscreenCapsuleKeepPaused = true, FullscreenCapsuleMotion = true, FullscreenCapsuleClickable = true };
            SettingsManager.Current = new AppSettings { TaskbarBarEnabled = true, TaskbarExperience = optIn };
            Assert.IsTrue(GameCapsuleWindow.CanShowTrack(paused, optIn));
            Assert.IsFalse(GameCapsuleWindow.CanShowTrack(MediaSnapshot.Disconnected, optIn));
            window.Update(paused);
            Assert.IsFalse(window.ShouldDismiss(1, long.MaxValue));
            Assert.IsFalse(window.FullscreenMotionActive);
            window.Update(paused with { IsPlaying = true });
            Assert.IsTrue(window.FullscreenMotionActive);
            Assert.IsTrue(window.FullscreenInputAllowed);
            window.SetExclusiveFullscreen(true);
            Assert.IsFalse(window.FullscreenInputAllowed);
            Assert.IsFalse(window.FullscreenMotionActive);
            window.SetExclusiveFullscreen(false);
            Assert.IsTrue(window.FullscreenInputAllowed);
            window.DeferDisconnect();
            Assert.IsFalse(window.FullscreenMotionActive);
            Assert.IsTrue(window.ShouldDismiss(1, long.MaxValue));
            window.Update(paused);
            Assert.IsFalse(window.ShouldDismiss(1, long.MaxValue));
            SettingsManager.Current.TaskbarExperience = profile;
            window.RefreshPresentation();
            Assert.IsTrue(window.ShouldDismiss(1, long.MaxValue));
        }
        finally { window.Close(); SettingsManager.Current = saved; }
    }

    [STATestMethod, DoNotParallelize]
    [TestCategory("BUG-1384")]
    public void Bug1384_ExclusiveOverlayReleasesNativeInputAndNeverActivates()
    {
        var saved = SettingsManager.Current;
        var area = new Rect(-23000, -23000, 1920, 1080);
        var monitor = new MonitorUtil.MonitorInfo { monitorArea = area, workArea = area, dpiX = 96, dpiY = 96 };
        var media = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));
        var game = new GameCapsuleWindow(1, monitor, media) { Topmost = false };
        var manual = new GameCapsuleWindow(0, monitor, media) { Topmost = false, Left = -20000, Top = -20000 };
        try
        {
            SettingsManager.Current = new AppSettings { TaskbarBarEnabled = true, TaskbarExperience =
                TaskbarExperienceSettings.Default with { FullscreenCapsuleEnabled = true, FullscreenCapsuleClickable = true,
                    FullscreenCapsuleKeepPaused = true, FullscreenCapsuleMotion = true } };
            var song = MediaSnapshot.Disconnected with { IsConnected = true, Title = "Between tracks", IsPlaying = true };
            foreach (var window in new[] { game, manual })
            {
                window.Present(song, 400);
                var handle = new WindowInteropHelper(window).Handle;
                int Style() => NativeMethods.GetWindowLong(handle, NativeMethods.GWL_EXSTYLE);
                void Switch(bool exclusive)
                {
                    window.SetExclusiveFullscreen(exclusive);
                    if (!window.Automatic)
                    {
                        typeof(GameCapsuleWindow).GetField("_landed", BindingFlags.Instance | BindingFlags.NonPublic)!
                            .SetValue(window, true);
                        window.SetPassive(true);
                    }
                    Assert.AreNotEqual(0, Style() & NativeMethods.WS_EX_NOACTIVATE);
                    Assert.AreEqual(exclusive, (Style() & NativeMethods.WS_EX_TRANSPARENT) != 0);
                    Assert.AreEqual(!exclusive, window.FullscreenMotionActive);
                }
                Switch(false);
                Assert.IsTrue(window.CanSampleAudio);
                Switch(true);
                Assert.IsFalse(window.CanSampleAudio);
                Switch(false);
                window.Update(song with { IsPlaying = false });
                Assert.IsFalse(window.CanSampleAudio);
                Assert.IsTrue(window.Opacity > 0);
                if (!window.Automatic)
                {
                    SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with { FullscreenCapsuleKeepPaused = false };
                    manual.SyncFocus();
                    Assert.AreEqual(0d, manual.Opacity);
                    Assert.AreNotEqual(0, Style() & NativeMethods.WS_EX_TRANSPARENT);
                }
            }
        }
        finally { manual.Close(); game.Close(); SettingsManager.Current = saved; }
    }

    [STATestMethod, DoNotParallelize]
    public void CompactGameCapsule_PreviewsOnlyNewSongsAndDoesNotChangeTaskbarSettings()
    {
        var saved = SettingsManager.Current;
        var area = new Rect(-23000, -23000, 1920, 1080);
        var monitor = new MonitorUtil.MonitorInfo { monitorArea = area, workArea = area, dpiX = 96, dpiY = 96 };
        var game = new GameCapsuleWindow(1, monitor, (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService)))
            { Topmost = false };
        try
        {
            var options = TaskbarExperienceSettings.Default with { FullscreenCapsuleEnabled = true,
                FullscreenCapsuleCompact = true, FullscreenCapsuleMotion = false, FullscreenPosition = new(1, 0),
                FullscreenCapsuleKeepPaused = true, SpectrumVisible = true, MediaControlsVisible = true, RestProgressVisible = true };
            SettingsManager.Current = new AppSettings { TaskbarBarEnabled = true, LyricsEnabled = true, TwoLineLyricsEnabled = true,
                CapsuleNextLinePreviewEnabled = true, TaskbarExperience = options };
            var first = MediaSnapshot.Disconnected with { IsConnected = true, Title = "First", IsPlaying = true, Position = 3,
                PlaybackRate = 1, TimelineUpdatedAt = DateTimeOffset.UtcNow, Duration = 115, CanPlayPause = true,
                Lyrics = new LyricsResult("fixture", new LyricDocument([new LyricLine(0, 40, "Current"),
                    new LyricLine(40, 65, "Later")], LyricsSyncType.LineSynced, "LRC")) };
            game.Present(first, 420);
            var bar = game.Controls;
            Assert.IsTrue(bar.SongLyricsPanel.IsVisible);
            Assert.IsFalse(bar.SongLyricsSecondaryContainer.IsVisible);
            Assert.IsFalse(bar.TaskbarRestProgress.IsVisible);
            Assert.IsFalse(bar.TaskbarSpectrumHoverSurface.IsVisible);
            Assert.IsFalse(bar.TaskbarMediaControlsSurface.IsVisible);
            Assert.AreEqual("Current", bar.SongLyrics.Text);
            Assert.IsFalse(game.CanSampleAudio);
            var next = first with { Title = "Second" };
            game.Update(next);
            Assert.IsTrue(bar.SongMetadataPanel.IsVisible);
            game.EndTitlePreview(long.MaxValue);
            game.Update(next with { Position = 5 });
            Assert.IsTrue(bar.SongLyricsPanel.IsVisible);
            game.Update(next with { IsPlaying = false });
            Assert.IsTrue(bar.SongMetadataPanel.IsVisible);
            game.Update(next);
            Assert.IsTrue(bar.SongLyricsPanel.IsVisible);
            Assert.AreEqual(options, SettingsManager.Current.TaskbarExperience);
            SettingsManager.Current.TaskbarExperience = options with { FullscreenCapsuleCompact = false, FullscreenCapsuleMotion = true };
            game.RefreshPresentation();
            Assert.IsTrue(bar.TaskbarMediaControlsSurface.IsVisible);
            Assert.IsTrue(bar.TaskbarRestProgress.IsVisible);
            Assert.IsTrue(game.CanSampleAudio);
            Assert.IsTrue(bar.IsSpectrumPresented);
            game.ApplyBackgroundPruneLevel(MemoryPruneLevel.DisplayOff);
            Assert.IsFalse(bar.IsSpectrumPresented);
        }
        finally { game.Close(); SettingsManager.Current = saved; }
    }

    [STATestMethod, DoNotParallelize]
    public void GameOverlayClearsThePointerAndOnlyShowsTitlesForBriefNotices()
    {
        var saved = SettingsManager.Current;
        var area = new Rect(-23000, -23000, 1920, 1080);
        var monitor = new MonitorUtil.MonitorInfo { monitorArea = area, workArea = area, dpiX = 96, dpiY = 96 };
        var notice = new GameTrackNotice();
        var game = new GameCapsuleWindow(1, monitor, (MediaSessionService)RuntimeHelpers.GetUninitializedObject(
            typeof(MediaSessionService)), notice) { Topmost = false };
        try
        {
            var profile = TaskbarExperienceSettings.Default with { GameModeEnabled = true, RestProgressVisible = true,
                FullscreenCapsuleClickable = true, GameCapsule = new(GameCapsuleStyle.TrackNotice, true, true, true) };
            SettingsManager.Current = new AppSettings { TaskbarBarEnabled = true, LyricsEnabled = true, TaskbarExperience = profile };
            var song = MediaSnapshot.Disconnected with { IsConnected = true, IsPlaying = true, Title = "First", Artist = "A",
                Position = 3, Duration = 75, PlaybackRate = 1, TimelineUpdatedAt = DateTimeOffset.UtcNow,
                Lyrics = new LyricsResult("fixture", new LyricDocument([new LyricLine(0, 40, "Current")],
                    LyricsSyncType.LineSynced, "LRC")) };
            game.Present(song, 420);
            game.EndTitlePreview(long.MaxValue);
            game.Update(song with { Position = 4 });
            Assert.IsTrue(game.Controls.SongMetadataPanel.IsVisible);
            Assert.IsFalse(game.Controls.SongLyricsPanel.IsVisible || game.Controls.TaskbarMediaControlsSurface.IsVisible);
            Assert.IsFalse(game.FullscreenInputAllowed || game.CanSampleAudio);
            Assert.AreEqual(Orientation.Horizontal, game.Controls.SongMetadataPanel.Orientation);
            Assert.AreEqual(song.Title, game.Controls.SongTitle.Text);
            Assert.AreEqual(song.Artist, game.Controls.SongArtist.Text);
            Assert.IsTrue(game.Controls.SongArtistContainer.IsVisible);
            Assert.IsTrue(game.Controls.SongArtist.FontSize < game.Controls.SongTitle.FontSize);
            var smallWidth = game.ActualWidth;
            game.Update(song with { Title = "Reading a very long title while playing", Artist = "The example artist" });
            game.UpdateLayout();
            Assert.IsTrue(game.ActualWidth > smallWidth && game.ActualWidth <= 353);
            Assert.AreEqual(TextTrimming.CharacterEllipsis, game.Controls.SongTitle.TextTrimming);
            Assert.IsTrue(game.Controls.SongTitleContainer.ActualWidth + game.Controls.SongArtistContainer.ActualWidth
                <= game.Controls.SongInfoStackPanel.ActualWidth);
            game.Update(song with { Artist = "", SourceName = "Player" });
            Assert.IsFalse(game.Controls.SongArtistContainer.IsVisible);
            game.Update(song);
            Assert.IsFalse(game.ShouldDismiss(1, notice.HideAt - 1));
            Assert.IsTrue(game.ShouldDismiss(1, notice.HideAt));
            game.YieldToPointer(true, 100);
            game.YieldToPointer(true, 200);
            game.YieldToPointer(false, 459);
            Assert.IsTrue(game.Yielding);
            game.YieldToPointer(false, 460);
            Assert.IsFalse(game.Yielding);
            game.YieldToPointer(true, 500);
            game.SetExclusiveFullscreen(false);
            SettingsManager.Current.TaskbarExperience = profile.WithOverlayCompact(true);
            game.RefreshPresentation();
            Assert.IsFalse(game.Yielding);
            Assert.IsTrue(game.FullscreenInputAllowed && game.Controls.SongLyricsPanel.IsVisible);
            Assert.AreEqual(Orientation.Vertical, game.Controls.SongMetadataPanel.Orientation);
            game.YieldToPointer(true, 510);
            Assert.IsFalse(game.Yielding);
            Assert.IsFalse(game.ShouldDismiss(1, notice.HideAt + 1));
            SettingsManager.Current.TaskbarExperience = profile with { MediaControlsVisible = true,
                GameCapsule = new(GameCapsuleStyle.Full, false, false, true) };
            game.RefreshPresentation();
            Assert.IsFalse(game.Controls.TaskbarMediaControlsSurface.IsVisible);
            Assert.IsTrue(game.Controls.TaskbarRestProgress.IsVisible);
            SettingsManager.Current.TaskbarExperience = profile.WithOverlayCompact(false);
            game.RefreshPresentation();
            Assert.IsTrue(game.Controls.TaskbarMediaControlsSurface.IsVisible);
            game.SetExclusiveFullscreen(true);
            Assert.IsFalse(game.Controls.TaskbarMediaControlsSurface.IsVisible);
            SettingsManager.Current.TaskbarExperience = profile with { GameModeEnabled = false,
                FullscreenCapsuleEnabled = true, FullscreenCapsuleClickable = false };
            game.RefreshPresentation();
            game.YieldToPointer(true, 520);
            Assert.IsFalse(game.Yielding);
        }
        finally { game.Close(); SettingsManager.Current = saved; }
    }

    [TestMethod]
    public void GameCapsulePresets_KeepDraggedPositionsAndUsePhysicalTravelAcrossMonitors()
    {
        Assert.IsFalse(GameCapsuleGesture.TrySelectPosition(-1, out _));
        Assert.AreEqual(6, GameCapsuleGesture.PositionChoice(new(.23, .72)));
        Assert.IsFalse(GameCapsuleGesture.TrySelectPosition(6, out _));
        foreach (var dpi in new[] { 1, 1.25, 1.75, 2, 2.5 })
        foreach (var area in new[] { new Rect(-2560, 100, 2560, 1440), new Rect(0, 0, 1920, 1080), new Rect(0, -2160, 3840, 2160) })
        {
            var seen = new HashSet<System.Drawing.Point>();
            for (int i = 0; i < 6; i++)
            {
                Assert.IsTrue(GameCapsuleGesture.TrySelectPosition(i, out var anchor));
                Assert.AreEqual(i, GameCapsuleGesture.PositionChoice(anchor));
                var width = (int)Math.Ceiling(340 * dpi);
                var height = (int)Math.Ceiling(36 * dpi);
                var origin = GameCapsuleGesture.Restore(anchor, area, width, height, dpi);
                Assert.IsTrue(seen.Add(origin));
                Assert.IsTrue(area.Contains(new Rect(origin.X, origin.Y, width, height)));
            }
        }
    }

    [STATestMethod, DoNotParallelize]
    [TestCategory("BUG-696")]
    public void Bug696_TrackGapExpiresOnceAndNeverBlocksFullscreenExit()
    {
        var saved = SettingsManager.Current;
        var monitor = new MonitorUtil.MonitorInfo { monitorArea = new Rect(0, 0, 1920, 1080), dpiX = 96, dpiY = 96 };
        var window = new GameCapsuleWindow(1, monitor,
            (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService)));
        try
        {
            var profile = TaskbarExperienceSettings.Default with { FullscreenCapsuleEnabled = true };
            SettingsManager.Current = new AppSettings { TaskbarBarEnabled = true, TaskbarExperience = profile };
            var song = MediaSnapshot.Disconnected with { IsConnected = true, IsPlaying = true, SourceId = "test", Title = "First" };
            window.Update(song);
            Assert.IsFalse(window.ShouldDismiss(1, long.MaxValue));
            window.DeferDisconnect();
            var deadline = typeof(GameCapsuleWindow).GetField("_inactiveDeadline",
                BindingFlags.NonPublic | BindingFlags.Instance)!;
            long expires = (long)deadline.GetValue(window)!;
            Assert.IsFalse(window.ShouldDismiss(1, expires - 1));
            Assert.IsTrue(window.ShouldDismiss(2, expires - 1));
            window.DeferDisconnect();
            Assert.IsTrue(window.ShouldDismiss(1, expires));
            window.Update(song with { Title = "Second" });
            Assert.IsFalse(window.ShouldDismiss(1, long.MaxValue));
            window.DeferDisconnect();
            SettingsManager.Current.TaskbarExperience = profile with { FullscreenCapsuleEnabled = false };
            Assert.IsTrue(window.ShouldDismiss(1, 0));

            var path = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Views/Windows");
            var snapshots = File.ReadAllText(Path.Combine(path, "TaskbarWindow.xaml.cs"));
            var owner = File.ReadAllText(Path.Combine(path, "TaskbarWindow.GameCapsule.cs"));
            StringAssert.Contains(snapshots, "_gameCapsule?.DeferDisconnect();");
            int screenCheck = owner.IndexOf("!_gameCapsule.Matches", StringComparison.Ordinal);
            int gap = owner.IndexOf("_gameCapsule?.DeferDisconnect();", StringComparison.Ordinal);
            int create = owner.IndexOf("_gameCapsule = CreateCapsule", StringComparison.Ordinal);
            Assert.IsTrue(screenCheck >= 0 && gap > screenCheck && create > gap);
        }
        finally
        {
            window.Close();
            SettingsManager.Current = saved;
        }
    }

    [STATestMethod, DoNotParallelize]
    public void Bug637_FullscreenMoveClampsToOneScreenAndRestoresOnCancellation()
    {
        var area = new Rect(-21000, -21000, 1920, 1080);
        var monitor = new MonitorUtil.MonitorInfo { monitorArea = area, workArea = area, dpiX = 168, dpiY = 168 };
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(GameCapsuleWindow);
        foreach (nint foreground in new nint[] { 0, 1 })
        {
            var window = new GameCapsuleWindow(foreground, monitor,
                (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService)))
                { Left = -20000, Top = -20000, Width = 380, Height = 62, Opacity = 0, SizeToContent = SizeToContent.Manual };
            var saved = SettingsManager.Current;
            try
            {
                SettingsManager.Current = new AppSettings();
                window.Show();
                var hwnd = new WindowInteropHelper(window).Handle;
                void Set(string key, object value) => type.GetField(key, flags)!.SetValue(window, value);
                var start = new System.Drawing.Point(-20500, -20600);
                Set("_handle", hwnd);
                Set("_position", start);
                Set("_origin", start);
                Set("_start", start);
                Set("_playbackOnly", true);
                Set("_fullscreenDragOwner", (nint)1);
                var move = type.GetMethod("MoveFullscreen", flags)!;
                var end = type.GetMethod("EndFullscreenMove", flags)!;
                System.Drawing.Point Position() => (System.Drawing.Point)type.GetField("_position", flags)!.GetValue(window)!;
                void Offset(int x, int y) => move.Invoke(window, [new System.Drawing.Point(start.X + x, start.Y + y)]);
                Offset(6, 6);
                Assert.AreEqual(start, Position());
                Offset(14, 21);
                Assert.AreEqual(new System.Drawing.Point(start.X + 14, start.Y + 21), Position());
                // BUG-700: a layered frame may overwrite the last move even in a full-screen drag.
                Assert.IsTrue(NativeMethods.SetWindowPos(hwnd, 0, start.X, start.Y, 0, 0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER));
                Offset(14, 21);
                Assert.IsTrue(NativeMethods.GetWindowRect(hwnd, out var held));
                Assert.AreEqual(Position().X, held.Left);
                Assert.AreEqual(Position().Y, held.Top);
                Offset(-2000, -2000);
                Assert.AreEqual(new System.Drawing.Point(-20982, -20982), Position());
                end.Invoke(window, [false]);
                Assert.IsNull(SettingsManager.Current.TaskbarExperience.FullscreenPosition);
                Assert.AreEqual(start, Position());
                Set("_fullscreenDragOwner", (nint)1);
                Offset(19, 33);
                end.Invoke(window, [true]);
                var remembered = SettingsManager.Current.TaskbarExperience.FullscreenPosition;
                if (foreground == 0) Assert.IsNull(remembered);
                else Assert.AreEqual(Position(), GameCapsuleGesture.Restore(remembered, area, 665, 109, 1.75));
                Assert.AreEqual(new System.Drawing.Point(start.X + 19, start.Y + 33), Position());
                Assert.IsFalse(window.IsMouseCaptured);
                Assert.IsNull(type.GetField("_route", flags)!.GetValue(window));
                Assert.IsNull(type.GetField("_fullscreenDragOwner", flags)!.GetValue(window));
                if (foreground == 0)
                {
                    var clock = (System.Windows.Threading.DispatcherTimer)type.GetField("_watch", flags)!.GetValue(window)!;
                    var poll = type.GetMethod("Poll", flags)!;
                    var expected = Position();
                    clock.Start();
                    void StaleFrame() => Assert.IsTrue(NativeMethods.SetWindowPos(hwnd, 0, start.X, start.Y, 0, 0,
                        NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER));
                    var paint = type.GetMethod("CheckDroppedPosition", flags)!;
                    StaleFrame();
                    paint.Invoke(window, [null, EventArgs.Empty]);
                    Assert.IsTrue(NativeMethods.GetWindowRect(hwnd, out var frame));
                    Assert.AreEqual(expected.X, frame.Left);
                    Assert.AreEqual(expected.Y, frame.Top);
                    // A second old surface can arrive when composition is suspended.
                    StaleFrame();
                    poll.Invoke(window, [null, EventArgs.Empty]);
                    Assert.IsTrue(NativeMethods.GetWindowRect(hwnd, out var restored));
                    Assert.AreEqual(expected.X, restored.Left);
                    Assert.AreEqual(expected.Y, restored.Top);
                    for (int i = 1; i < 14; i++) poll.Invoke(window, [null, EventArgs.Empty]);
                    Assert.IsFalse(clock.IsEnabled);
                    StaleFrame();
                    paint.Invoke(window, [null, EventArgs.Empty]);
                    Assert.IsTrue(NativeMethods.GetWindowRect(hwnd, out var idle));
                    Assert.AreEqual(start.X, idle.Left);
                    Assert.AreEqual(start.Y, idle.Top);
                }
            }
            finally
            {
                window.Close();
                SettingsManager.Current = saved;
            }
        }
    }

    [TestMethod]
    public void Bug578_PreparationUsesOnlyTimeAlreadySpentHolding()
    {
        Assert.AreEqual(350, CapsuleCardGesture.HoldMs);
        Assert.AreEqual(CapsuleCardGesture.HoldMs, CapsuleCardGesture.RemainingHold(0));
        Assert.AreEqual(192, CapsuleCardGesture.RemainingHold(CapsuleCardGesture.PressMs));
        Assert.AreEqual(92, CapsuleCardGesture.RemainingHold(CapsuleCardGesture.PressMs + 100));
        Assert.AreEqual(0, CapsuleCardGesture.RemainingHold(350));
        Assert.AreEqual(0, CapsuleCardGesture.RemainingHold(860));
        var code = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Windows/TaskbarWindow.CardPull.cs"));
        StringAssert.Contains(code, "ScheduleCardPhase(CardPhase.Pressed, CapsuleCardGesture.PressMs)");
        StringAssert.Contains(code, "if (_cardPhase == CardPhase.Held) RequestPullFrames()");
        StringAssert.Contains(code, "press != _cardPressedAt");
    }

    [STATestMethod, DoNotParallelize]
    public void Bug579_OnlyALandedInteractiveCapsuleRoutesTheRealRailAndKeepsTheLyric()
    {
        var before = SettingsManager.Current;
        var monitor = new MonitorUtil.MonitorInfo { workArea = new Rect(0, 0, 1920, 1080), dpiX = 96, dpiY = 96 };
        GameCapsuleWindow? window = null;
        try
        {
            SettingsManager.Current = new AppSettings
            {
                TaskbarExperience = TaskbarExperienceSettings.Default with
                {
                    MediaControlsVisible = false, SpectrumVisible = false,
                    RestProgressVisible = true, CapsuleProgressSeekEnabled = true
                }
            };
            window = new GameCapsuleWindow(0, monitor,
                (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService)))
                { Left = -20000, Top = -20000, Opacity = 0, Width = 380, Height = 64, SizeToContent = SizeToContent.Manual };
            var bar = window.Controls;
            var track = MediaSnapshot.Disconnected with
            {
                Title = "Moonlight", Artist = "Melos", SourceId = "test", IsConnected = true,
                CanSeek = true, Duration = 240, Position = 40, TimelineUpdatedAt = DateTimeOffset.UtcNow
            };
            bar.ApplyFloatingLayout(null);
            bar.ApplyPrimaryLength(380);
            bar.UpdateSongInfo(track);
            window.Show();
            window.UpdateLayout();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(GameCapsuleWindow);
            void Set(string name, bool value) => type.GetField(name, flags)!.SetValue(window, value);
            var rail = bar.TaskbarRestProgressHitRail;
            var grip = rail.TranslatePoint(new Point(rail.ActualWidth / 2, rail.ActualHeight / 2), window);
            var text = bar.SongInfoStackPanel;
            var title = text.TranslatePoint(new Point(text.ActualWidth / 2, text.ActualHeight * .3), window);
            bool Seek(Point point) => (window.InputHitTest(point) as FrameworkElement)?.Cursor == System.Windows.Input.Cursors.Hand;
            Assert.IsTrue(rail.IsVisible && rail.ActualWidth > 0);
            Assert.IsFalse(Seek(grip));
            Set("_landed", true);
            Set("_unlocked", true);
            Assert.IsTrue(Seek(grip));
            Assert.IsFalse(Seek(title));
            foreach (var field in new[] { "_playbackOnly", "_inFlight", "_returning" })
            {
                Set(field, true);
                Assert.IsFalse(Seek(grip), field);
                Set(field, false);
            }
            type.GetMethod("Cue", flags)!.Invoke(window, ["Turntable.Left"]);
            Assert.IsTrue(text.IsVisible);
            Assert.AreEqual(1d, text.GetAnimationBaseValue(UIElement.OpacityProperty));
            bar.UpdateSongInfo(track with { CanSeek = false });
            window.UpdateLayout();
            Assert.IsFalse(Seek(grip));
        }
        finally
        {
            window?.Close();
            SettingsManager.Current = before;
        }
    }

    [STATestMethod]
    public void Bug576_OpeningOrParkingTheRecordPreservesTheChosenOpacity()
    {
        var monitor = new MonitorUtil.MonitorInfo { workArea = new Rect(0, 0, 1920, 1080), dpiX = 96, dpiY = 96 };
        var window = new GameCapsuleWindow(0, monitor,
            (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService)))
            { Left = -20000, Top = -20000, Opacity = 0, Width = 380, Height = 64, SizeToContent = SizeToContent.Manual };
        try
        {
            window.Show();
            window.UpdateLayout();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(GameCapsuleWindow);
            var face = (Border)type.GetField("_back", flags)!.GetValue(window)!;
            var layer = (Canvas?)type.GetField("_carryLayer", flags)!.GetValue(window);
            foreach (double opacity in new[] { .68, .4, 1 })
            {
                face.Opacity = opacity;
                type.GetMethod("BeginCarry", flags)!.Invoke(window, [.5, 320d]);
                type.GetMethod("PaintCarry", flags)!.Invoke(window, [1d]);
                if (layer != null)
                {
                    Assert.AreEqual(opacity, layer.Opacity, .001);
                    Assert.AreEqual(0d, face.Opacity, .001);
                    // BUG-636: the native window can still be showing this folded
                    // frame after the handoff. Its hit area must include the buttons.
                    var footprint = (Border)layer.Children[0];
                    Assert.IsFalse(footprint.IsHitTestVisible);
                    Assert.AreEqual(face.ActualWidth, footprint.Width, .001);
                    Assert.AreEqual(face.ActualHeight, footprint.Height, .001);
                    Assert.AreEqual(face.Margin.Top, Canvas.GetTop(footprint), .001);
                    Assert.AreEqual(face.ActualHeight / 2, footprint.CornerRadius.TopLeft, .001);
                    var fill = (System.Windows.Media.SolidColorBrush)footprint.Background;
                    Assert.IsTrue(fill.IsFrozen && fill.Color.A * layer.Opacity >= 1 && fill.Color.A <= 3);
                }
                type.GetMethod("EndCarry", flags)!.Invoke(window, null);
                Assert.AreEqual(opacity, face.Opacity, .001);
                Assert.AreEqual(0, layer?.Children.Count ?? 0);
            }
        }
        finally { window.Close(); }
    }

    [STATestMethod, DoNotParallelize]
    [TestCategory("BUG-700")]
    public void Bug700_AHeldCapsuleFollowsTheFirstSampleEvenDuringTheFoldingAnimation()
    {
        var monitor = new MonitorUtil.MonitorInfo { monitorArea = new Rect(-24000, -24000, 5000, 5000), dpiX = 96, dpiY = 96 };
        var window = new GameCapsuleWindow(0, monitor,
            (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService)))
            { Left = -20000, Top = -20000, Opacity = 0, Width = 380, Height = 64, SizeToContent = SizeToContent.Manual };
        try
        {
            window.Show();
            var hwnd = new WindowInteropHelper(window).Handle;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            void Set(string field, object value) => typeof(GameCapsuleWindow).GetField(field, flags)!.SetValue(window, value);
            Set("_handle", hwnd);
            Set("_from", new System.Drawing.Point(-20000, -20000));
            Set("_animating", true);
            Set("_holding", true);
            Set("_motionStart", System.Diagnostics.Stopwatch.GetTimestamp());
            foreach (int offset in new[] { 0, 72, -183 })
            {
                var point = new System.Drawing.Point(-21500 + offset, -22400 + offset);
                window.Follow(point, .5, null);
                Assert.IsTrue(NativeMethods.GetWindowRect(hwnd, out var box));
                Assert.AreEqual((double)point.X, (box.Left + box.Right) / 2d, 1);
                Assert.AreEqual((double)point.Y, (box.Top + box.Bottom) / 2d, 1);
                Assert.IsTrue(NativeMethods.SetWindowPos(hwnd, 0, box.Left + 100, box.Top - 120, 0, 0,
                    NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSIZE |
                    NativeMethods.SWP_NOSENDCHANGING));
                window.CheckHeldPosition();
                Assert.IsTrue(NativeMethods.GetWindowRect(hwnd, out var restored));
                Assert.AreEqual(box, restored);
            }

            // A frame just after input may still carry the previous origin. Two frames
            // share one outstanding operation. Parking must abort it before a re-lift.
            var type = typeof(GameCapsuleWindow);
            void Paint() => type.GetMethod("GripFrame", flags)!.Invoke(window, [null, EventArgs.Empty]);
            int Remaining() => (int)type.GetField("_gripFrames", flags)!.GetValue(window)!;
            object? Pending() => type.GetField("_gripCheck", flags)!.GetValue(window);
            Assert.AreEqual(2, Remaining());
            Paint();
            var pending = (System.Windows.Threading.DispatcherOperation)Pending()!;
            Assert.IsNotNull(pending);
            Assert.AreEqual(1, Remaining());
            Paint();
            Assert.AreEqual(0, Remaining());
            Assert.AreSame(pending, Pending());
            window.Park();
            Assert.AreEqual(System.Windows.Threading.DispatcherOperationStatus.Aborted, pending.Status);
            Assert.IsNull(Pending());
            Paint();
            Assert.IsNull(Pending());
        }
        finally { window.Close(); }
    }

    [TestMethod]
    [TestCategory("BUG-700")]
    public void Bug700_TheLastMoveDoesNotNeedAnotherInputOrButtonUp()
    {
        Assert.AreEqual(TaskbarWindow.DragIntervalTicks(60), TaskbarWindow.DragIntervalTicks(30));
        Assert.IsTrue(TaskbarWindow.DragIntervalTicks(144) < TaskbarWindow.DragIntervalTicks(60));
        Assert.AreEqual(TaskbarWindow.DragIntervalTicks(240), TaskbarWindow.DragIntervalTicks(1000));
        var path = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Views/Windows");
        var host = File.ReadAllText(Path.Combine(path, "TaskbarWindow.xaml.cs"));
        StringAssert.Contains(host, "_dragTail.Tick += FlushDragTail");
        StringAssert.Contains(host, "_dragTail.Tick -= FlushDragTail");
        var tail = host.Split("private void FlushDragTail(")[1].Split("private void ApplyDragCursorPrimary(")[0];
        StringAssert.Contains(tail, "_dragTail.Stop()");
        StringAssert.Contains(tail, "ApplyDragCursorPrimary(_pendingDragCursorPrimary");
        var gestures = File.ReadAllText(Path.Combine(path, "TaskbarWindow.CardPull.cs"));
        StringAssert.Contains(gestures, "private void PullFrame(object? sender, EventArgs e) => QueuePullSample()");
        StringAssert.Contains(gestures, "_pullSample ??= Dispatcher.BeginInvoke(DispatcherPriority.Input");
        StringAssert.Contains(gestures, "_pullSample?.Abort()");
        StringAssert.Contains(gestures, "if (!AdvanceCardPress() || _cardPhase != CardPhase.Pressed)");
    }

    [STATestMethod, DoNotParallelize]
    [TestCategory("BUG-700")]
    public void Bug700_CancelledFoldCanReleaseWithoutCreatingAWindowHandle()
    {
        var screen = new MonitorUtil.MonitorInfo { dpiX = 144, dpiY = 144 };
        var window = new GameCapsuleWindow(0, screen,
            (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService)));
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        Assert.AreEqual(nint.Zero, new WindowInteropHelper(window).Handle);
        window.Close();
        Assert.IsTrue(closed);
        Assert.IsFalse(window.IsVisible);
        var path = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Views/Windows");
        var load = File.ReadAllText(Path.Combine(path, "TaskbarWindow.CardPull.cs"))
            .Split("private void PrepareCardPull()")[1].Split("private void RequestPullFrames()")[0];
        StringAssert.Contains(load, "Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(ShowPrepared))");
        var stages = load.Split("PresentCapsule(window);");
        Assert.AreEqual(2, stages.Length);
        foreach (var stage in stages) StringAssert.Contains(stage, "if (Stale()) { window.Close(); return; }");
    }

    [STATestMethod]
    public void Bug575_MovingTheTransparentCapsuleReportsItsPositionWithoutRequestingALayout()
    {
        var monitor = new MonitorUtil.MonitorInfo { workArea = new Rect(0, 0, 1920, 1080), dpiX = 96, dpiY = 96 };
        var window = new GameCapsuleWindow(0, monitor,
            (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService)))
            { Left = -20000, Top = -20000, Opacity = 0, Width = 380, Height = 64, SizeToContent = SizeToContent.Manual };
        try
        {
            window.Show();
            var hwnd = new WindowInteropHelper(window).Handle;
            var source = HwndSource.FromHwnd(hwnd)!;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(GameCapsuleWindow).GetField("_handle", flags)!.SetValue(window, hwnd);
            var move = typeof(GameCapsuleWindow).GetMethod("MoveTo", flags)!;
            Assert.IsTrue(NativeMethods.GetWindowRect(hwnd, out var start));
            int changing = 0, changed = 0;
            nint Observe(nint h, int msg, nint w, nint l, ref bool handled)
            {
                if (msg == NativeMethods.WM_WINDOWPOSCHANGING) changing++;
                if (msg == 0x0047) changed++; // WM_WINDOWPOSCHANGED
                return 0;
            }
            source.AddHook(Observe);
            try
            {
                var target = new System.Drawing.Point(start.Left + 51, start.Top + 24);
                move.Invoke(window, [target]);
                Assert.IsTrue(NativeMethods.GetWindowRect(hwnd, out var end));
                Assert.AreEqual(target.X, end.Left);
                Assert.AreEqual(target.Y, end.Top);
                Assert.AreEqual(start.Right - start.Left, end.Right - end.Left);
                Assert.AreEqual(start.Bottom - start.Top, end.Bottom - end.Top);
                Assert.AreEqual(0, changing);
                Assert.IsTrue(changed > 0);

                // Reproduce a late native move while the cached position still matches the grip.
                Assert.IsTrue(NativeMethods.SetWindowPos(hwnd, 0, start.Left, start.Top, 0, 0,
                    NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER));
                typeof(GameCapsuleWindow).GetField("_goal", flags)!.SetValue(window, target);
                typeof(GameCapsuleWindow).GetField("_animating", flags)!.SetValue(window, true);
                typeof(GameCapsuleWindow).GetMethod("MotionFrame", flags)!.Invoke(window, [null, EventArgs.Empty]);
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                Assert.IsTrue(NativeMethods.GetWindowRect(hwnd, out var settled));
                Assert.AreEqual(target.X, settled.Left);
                Assert.AreEqual(target.Y, settled.Top);
            }
            finally { source.RemoveHook(Observe); }
        }
        finally { window.Close(); }
    }

    [STATestMethod]
    public void Bug587_DeferBothSynchronousAndQueuedDpiChangesOnlyDuringManualCarry()
    {
        var monitor = new MonitorUtil.MonitorInfo { workArea = new Rect(0, 0, 1920, 1080), dpiX = 168, dpiY = 168 };
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(GameCapsuleWindow);
        foreach (nint foreground in new nint[] { 0, 1 })
        {
            var window = new GameCapsuleWindow(foreground, monitor,
                (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService)));
            try
            {
                var proc = type.GetMethod("CapsuleWindowProc", flags)!.CreateDelegate<HwndSourceHook>(window);
                var grip = type.GetField("_dragGrip", flags)!;
                var moving = type.GetField("_positioning", flags)!;
                var hwnd = new WindowInteropHelper(window).EnsureHandle();
                type.GetField("_handle", flags)!.SetValue(window, hwnd);
                bool Intercept(nint target, int message = NativeMethods.WM_DPICHANGED)
                {
                    bool handled = false;
                    proc(target, message, (nint)0x00600060, 0, ref handled);
                    return handled;
                }
                Assert.IsFalse(Intercept(hwnd));
                grip.SetValue(window, (new System.Drawing.Point(-8, 1040), 200d, 30d));
                moving.SetValue(window, true);
                Assert.AreEqual(foreground == 0, Intercept(hwnd));
                moving.SetValue(window, false); // GetMessage can deliver another resize between samples.
                Assert.AreEqual(foreground == 0, Intercept(hwnd));
                Assert.IsFalse(Intercept(0));
                Assert.IsFalse(Intercept(hwnd, 0x0047));
                grip.SetValue(window, null);
                Assert.IsFalse(Intercept(hwnd));
                foreach (var phase in new[] { "_animating", "_returning", "_inFlight" })
                {
                    type.GetField(phase, flags)!.SetValue(window, true);
                    Assert.AreEqual(foreground == 0, Intercept(hwnd));
                    type.GetField(phase, flags)!.SetValue(window, false);
                }
            }
            finally { window.Close(); }
        }
    }

    [STATestMethod]
    public void Bug582_NativeMoveDoesNotReenterAndOnlyTheNewestGripIsApplied()
    {
        var monitor = new MonitorUtil.MonitorInfo { workArea = new Rect(0, 0, 1920, 1080), dpiX = 96, dpiY = 96 };
        var window = new GameCapsuleWindow(0, monitor,
            (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService)))
            { Left = -20000, Top = -20000, Opacity = 0, Width = 380, Height = 64, SizeToContent = SizeToContent.Manual };
        try
        {
            window.Show();
            var hwnd = new WindowInteropHelper(window).Handle;
            var source = HwndSource.FromHwnd(hwnd)!;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(GameCapsuleWindow);
            type.GetField("_handle", flags)!.SetValue(window, hwnd);
            var goal = type.GetField("_goal", flags)!;
            var move = type.GetMethod("MoveTo", flags)!;
            Assert.IsTrue(NativeMethods.GetWindowRect(hwnd, out var start));
            var latest = new System.Drawing.Point(start.Left + 80, start.Top + 30);
            int depth = 0, maxDepth = 0, reports = 0;
            nint Observe(nint h, int msg, nint w, nint l, ref bool handled)
            {
                if (msg != 0x0047) return 0; // WM_WINDOWPOSCHANGED
                maxDepth = Math.Max(maxDepth, ++depth);
                if (++reports == 1)
                {
                    move.Invoke(window, [new System.Drawing.Point(start.Left + 40, start.Top)]);
                    goal.SetValue(window, latest);
                    move.Invoke(window, [latest]);
                }
                depth--;
                return 0;
            }
            source.AddHook(Observe);
            try
            {
                move.Invoke(window, [new System.Drawing.Point(start.Left + 20, start.Top)]);
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                Assert.AreEqual(1, maxDepth);
                Assert.AreEqual(2, reports);
                Assert.IsTrue(NativeMethods.GetWindowRect(hwnd, out var end));
                Assert.AreEqual(latest.X, end.Left);
                Assert.AreEqual(latest.Y, end.Top);
            }
            finally { source.RemoveHook(Observe); }
        }
        finally { window.Close(); }
    }

    [TestMethod]
    public void Bug544_FoldStaysInsideThePressedCapsuleAndStartsAtTheArtwork()
    {
        foreach (double width in new[] { 78, 158.5, 320, 680 })
        {
            double scale = CapsuleCardGesture.PressScale(width);
            Assert.IsTrue(scale >= .96 && scale < 1 && width * (1 - scale) <= 10.001);
            var box = new Rect(18.7, 5, width * scale, 36 * scale);
            foreach (double hand in new[] { box.Left - 1, box.Left + 15, box.Left + width * .65, box.Right + 2 })
            {
                var target = CapsuleCardGesture.FoldTarget(box, 29.5, hand);
                Assert.IsTrue(target.Left >= box.Left && target.Left + target.Width <= box.Right + .001);
                Assert.AreEqual(43.5, target.Width, .001);
            }
        }
        double lead = CapsuleCardGesture.PressMs;
        Assert.AreEqual(360.0 / CapsuleCardGesture.SpinPeriodMs, 2 * CapsuleCardGesture.PressDegrees(0) / lead, .00001);
        string file = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "AFMediaBar",
            "Views", "Windows", "TaskbarWindow.CardPull.cs");
        string code = File.ReadAllText(file);
        StringAssert.Contains(code, "MediaControl.RenderTransform = press;");
        StringAssert.Contains(code, "_pullAnchor = Math.Clamp(press.X/");
        StringAssert.Contains(code, "_pulling.Follow(point,_pullAnchor");
        StringAssert.Contains(code, "MediaControl.ClearValue(OpacityProperty)");
        Assert.IsFalse(code.Contains("cover.Opacity = 0;"));
        Assert.IsFalse(code.Contains("DesktopMusicCardWindow"));
    }

    [TestMethod]
    public void Bug548_FoldAnticipatesCaptureWithoutReachingRestEarly()
    {
        Assert.IsTrue(CapsuleCardGesture.PressMs > 100 && CapsuleCardGesture.PressMs < CapsuleCardGesture.HoldMs);
        var atCapture = (double)(CapsuleCardGesture.HoldMs - CapsuleCardGesture.PressMs) / CapsuleCardGesture.FoldMs;
        Assert.IsTrue(CapsuleCardGesture.DiscTravel(atCapture) is > .85 and < 1);
        Assert.AreEqual(0d, CapsuleCardGesture.DiscTravel(0));
        Assert.AreEqual(1d, CapsuleCardGesture.DiscTravel(1));
        // A short click and the end of a drag both reach the return path.
        var file = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src",
            "AFMediaBar", "Views", "Windows", "TaskbarWindow.CardPull.cs");
        string code = File.ReadAllText(file);
        StringAssert.Contains(code, "if (_cardPhase == CardPhase.Pressed) ReleasePressure();");
    }

    [TestMethod]
    public void Bug548_SpinJoinsBothClocksAtTheirLiveSpeed()
    {
        const int duration = 206;
        const double dt = .00001;
        foreach (double speed in new[] { 0d, 45d, 120d, 200d, 230d })
        {
            double held = speed + 2000 * CapsuleCardGesture.PressDegrees(speed) / CapsuleCardGesture.PressMs;
            double Coast(double t) => CapsuleCardGesture.CoastDegrees(speed, duration, t);
            Assert.AreEqual(CapsuleCardGesture.HeldSpeed, held, .0001);
            Assert.AreEqual(held, Coast(dt) * 1000 / (duration * dt), .002);
            Assert.AreEqual(speed, (Coast(1) - Coast(1 - dt)) * 1000 / (duration * dt), .002);
        }
    }

    [TestMethod]
    public void Bug507_NormalClickAndPositionDragKeepTheirOwnThresholds()
    {
        Assert.AreEqual(350, CapsuleCardGesture.HoldMs);
        Assert.IsTrue(CapsuleCardGesture.HoverMs < CapsuleCardGesture.HoldMs);
        Assert.IsTrue(CapsuleCardGesture.WithinSlop(new(-500, 200), new(-494, 204), 1.75));
        Assert.IsFalse(CapsuleCardGesture.WithinSlop(new(-500, 200), new(-493, 204), 1.75));
        Assert.IsFalse(CapsuleCardGesture.WithinSlop(new(12, 34), new(12, 30), 1));
        Assert.IsFalse(CapsuleCardGesture.CanDrop(0, false, true));
        Assert.IsFalse(CapsuleCardGesture.CanDrop(15, false, false));
        Assert.IsTrue(CapsuleCardGesture.CanDrop(16, false, false));
        Assert.IsFalse(CapsuleCardGesture.CanDrop(50, true, true));
        Assert.IsTrue(CapsuleCardGesture.CanDrop(-200, true, false));
    }

    [TestMethod]
    [TestCategory("BUG-700")]
    public void Bug700_SlowPickupNeedsOnlyOneSmallStepPastTheRim()
    {
        Assert.IsFalse(CapsuleCardGesture.CanDrop(3.99, false, false, true));
        Assert.IsTrue(CapsuleCardGesture.CanDrop(4, false, false, true));
        Assert.IsFalse(CapsuleCardGesture.CanDrop(4, false, false, false));
        Assert.IsTrue(CapsuleCardGesture.CanDrop(16, false, false, false));
        Assert.IsFalse(CapsuleCardGesture.CanDrop(4, true, true, true));
        Assert.IsTrue(CapsuleCardGesture.CanDrop(1, true, false, true));
    }

    [TestMethod]
    [DataRow(TaskbarEdge.Bottom, 40, 72)]
    [DataRow(TaskbarEdge.Top, 40, 188)]
    [DataRow(TaskbarEdge.Left, 228, 120)]
    [DataRow(TaskbarEdge.Right, -28, 120)]
    public void PullFromEveryTaskbarEdgeUsesPhysicalPixels(TaskbarEdge edge, int x, int y)
    {
        var distance = CapsuleCardGesture.InwardDistance(new PixelRect(0, 100, 200, 60), edge, new(x,y), 1.75);
        Assert.AreEqual(16, distance, .001);
    }

    [TestMethod]
    public void RevealGrowsMonotonicallyWithoutOvershoot()
    {
        double last = 0;
        for (var i = -30; i <= 300; i++)
        {
            var scale = CapsuleCardGesture.Reveal(i);
            Assert.IsTrue(scale >= last && scale is >= .63 and <= .961);
            if (i > -30) Assert.IsTrue(scale - last < .01);
            last = scale;
        }
        Assert.AreEqual(.96, last, .00001);
    }

    [TestMethod]
    public void DropAndRestoreUseDestinationDpiAndWorkAreaEvenOnNegativeDisplays()
    {
        var left = new DesktopCardWorkArea(new PixelRect(-2560,-640,2560,1356),168,168);
        var main = new DesktopCardWorkArea(new PixelRect(0,0,1920,1040),96,96);
        var size = new Size(572,208);
        var result = CapsuleCardGesture.Place(new(-1,714), left,size);
        Assert.AreEqual(-1001, result.X);
        Assert.AreEqual(352,result.Y);
        var saved = DesktopCardPlacementPolicy.Capture(result,120);
        Assert.AreEqual(result, DesktopCardPlacementPolicy.Restore(saved.Left,saved.Top,120,[main,left]));
        Assert.AreEqual(main.Bounds.Location, CapsuleCardGesture.Place(new(1,1),main,size));
        Assert.AreEqual(left.Bounds.Location, CapsuleCardGesture.Place(new(-2550,-638),left,size));
    }
}
