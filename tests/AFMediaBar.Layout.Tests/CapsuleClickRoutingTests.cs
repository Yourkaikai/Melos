using System.Reflection;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Region = AFMediaBar.Classes.Services.PlayerClickBindingPolicy.CapsuleRegion;

namespace AFMediaBar.Layout.Tests;

/// <summary>在离屏胶囊上回放点击，不接触桌面播放器。 / Replay clicks without activating a real player.</summary>
[TestClass, DoNotParallelize]
public sealed class CapsuleClickRoutingTests
{
    private AppSettings _saved = null!;
    private static readonly MediaSnapshot Song = MediaSnapshot.Disconnected with
    {
        IsConnected = true, Title = "Night train", Artist = "Demo", SourceId = "Spotify.exe",
        CanPlayPause = true, CanSkipNext = true, CanSkipPrevious = true,
        Duration = 180, Position = 42, CanSeek = true
    };

    [TestInitialize]
    public void Setup()
    {
        _saved = SettingsManager.Current;
        SettingsManager.Current = new AppSettings
        {
            TaskbarExperience = TaskbarExperienceSettings.Default with
            {
                SpectrumVisible = true, HoverLayerEnabled = true, FullLayerEnabled = true,
                MediaControlsVisible = true, RestProgressVisible = true, CapsuleProgressSeekEnabled = true
            }
        };
    }

    [TestCleanup]
    public void Cleanup() => SettingsManager.Current = _saved;

    private static TaskBarMediaControl Create(bool corner = false, string source = "Spotify.exe")
    {
        var bar = new TaskBarMediaControl();
        VisualTreeHelper.SetRootDpi(bar, new DpiScale(2, 2));
        bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal);
        bar.SetTaskbarCorner(corner);
        bar.UpdateSongInfo(Song with { SourceId = source });
        bar.ApplyPrimaryLength(450);
        Arrange(bar);
        return bar;
    }

    private static void Arrange(TaskBarMediaControl bar)
    {
        bar.Measure(new Size(450, 60));
        bar.Arrange(new Rect(bar.DesiredSize));
        bar.UpdateLayout();
    }

    // Raise the paired WPF mouse routes on the actual nested element. There is no HWND,
    // cursor movement, button capture, player process or desktop-wide input injection.
    private static void Down(UIElement element) => element.RaiseEvent(
        new MouseButtonEventArgs(Mouse.PrimaryDevice, 10, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent });

    private static void Up(UIElement element, int duration = 60) => element.RaiseEvent(
        new MouseButtonEventArgs(Mouse.PrimaryDevice, 10 + duration, MouseButton.Left) { RoutedEvent = Mouse.MouseUpEvent });

    private static void Click(UIElement element)
    {
        Down(element);
        Up(element);
    }

    [TestMethod]
    public void Bug1441_WholeClickIsLimitedToConnectedSurfacesAndObeysTheExpandedCardSwitch()
    {
        foreach (var action in Enum.GetValues<PlayerClickAction>())
        foreach (bool enablePanel in new[] { true, false })
        foreach (bool whole in new[] { true, false })
        foreach (var region in Enum.GetValues<Region>())
        {
            var map = GlobalInteractionSettings.Default with
            {
                WholeCapsuleClick = whole, CapsuleAction = action, ArtworkClickAction = action,
                TextClickAction = action, SpectrumAction = action, GapAction = action
            };
            var expected = !whole && region == Region.Corner ? PlayerClickAction.OpenFullPanel : action;
            if (expected == PlayerClickAction.OpenFullPanel && !enablePanel) expected = PlayerClickAction.Disabled;
            Assert.AreEqual(expected, PlayerClickBindingPolicy.ResolveCapsule(map, region, enablePanel));
            Assert.AreEqual(action == PlayerClickAction.OpenFullPanel ? PlayerClickAction.TogglePlayPause : action,
                PlayerClickBindingPolicy.Resolve(map, artwork: true, supportsFullPanel: false));
        }
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bug1441_OnlyTheRegionOwningBothHalvesOfTheClickCanDispatch(bool corner)
    {
        var settings = SettingsManager.Current;
        settings.Interaction = settings.Interaction with
        {
            ArtworkClickAction = PlayerClickAction.ActivateSource, TextClickAction = PlayerClickAction.OpenFullPanel,
            GapAction = PlayerClickAction.OpenFullscreenLyrics, SpectrumAction = PlayerClickAction.TogglePlayPause
        };
        var bar = Create(corner);
        var calls = new List<string>();
        bar.ActivateSourceRequested += (_, _) => calls.Add("source");
        bar.CoverPlayerRequested += (_, _) => calls.Add("cover");
        bar.OpenFullPanelRequested += (_, _) => calls.Add("panel");
        bar.OpenFullscreenLyricsRequested += (_, _) => calls.Add("lyrics");
        bar.RequestPlaybackAsync = (_, _) => { calls.Add("pause"); return Task.FromResult(false); };
        UIElement[] zones = [bar.SongImageBorder, bar.SongTitleContainer, bar.TaskbarSpectrumHoverSurface, bar.MainCanvas];
        foreach (var zone in zones) Click(zone);
        CollectionAssert.AreEqual(new[] { "source", "panel", "pause", "lyrics" }, calls);
        calls.Clear();
        foreach (var first in zones)
        foreach (var second in zones.Where(item => item != first))
        {
            Down(first);
            Up(second);
            Up(first);
        }
        Assert.AreEqual(0, calls.Count);

        settings.Interaction = settings.Interaction with { WholeCapsuleClick = true, CapsuleAction = PlayerClickAction.OpenFullPanel };
        foreach (var zone in zones) Click(zone);
        bar.ActivateCorner();
        CollectionAssert.AreEqual(Enumerable.Repeat("panel", 5).ToArray(), calls);
        calls.Clear();
        settings.TaskbarExperience = settings.TaskbarExperience with { FullLayerEnabled = false };
        foreach (var zone in zones) Click(zone);
        bar.ActivateCorner();
        Assert.AreEqual(0, calls.Count);
        bar.UpdateSongInfo(MediaSnapshot.Disconnected);
        Click(bar.SongImageBorder);
        CollectionAssert.AreEqual(new[] { "panel" }, calls, "The standby record retains its connection panel.");
    }

    [STATestMethod]
    [DataRow("Spotify.exe", false)]
    [DataRow("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", true)]
    [DataRow("cloudmusic.exe", false)]
    [DataRow("cloudmusic", true)]
    public void Bug1442_TheExplicitCoverShortcutDoesNotPullDragOrDispatchTwice(string source, bool corner)
    {
        var settings = SettingsManager.Current;
        settings.Interaction = settings.Interaction with
        {
            OpenPlayerOnCoverClick = true, WholeCapsuleClick = true, CapsuleAction = PlayerClickAction.OpenFullPanel
        };
        var bar = Create(corner, source);
        var cover = bar.SongImageDiscArtwork;
        Assert.IsTrue(bar.IsNonDraggableControl(cover));
        Assert.IsFalse(bar.IsCardPullTarget(cover, includeCover: true));
        Assert.IsTrue(bar.IsCardPullTarget(bar.SongTitleContainer, includeCover: true));
        var activations = new List<string>();
        int panels = 0, other = 0;
        bar.CoverPlayerRequested += (_, requested) => activations.Add(requested);
        bar.OpenFullPanelRequested += (_, _) => panels++;
        bar.ActivateSourceRequested += (_, _) => other++;
        bar.RequestPlaybackAsync = (_, _) => { other++; return Task.FromResult(false); };
        for (int i = 0; i < 40; i++)
        {
            Click(cover);
            Up(cover);
            Assert.AreEqual(i + 1, activations.Count);
            Assert.AreEqual(source, activations[^1]);
        }
        Down(cover);
        Up(cover, CapsuleCardGesture.HoldMs);
        Down(cover);
        bar.CancelActivePointerCapture();
        Up(cover);
        bar.SuppressedClickSource = () => true;
        Click(cover);
        bar.SuppressedClickSource = null;
        Down(cover);
        cover.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 25, 120) { RoutedEvent = Mouse.PreviewMouseWheelEvent });
        Up(cover);
        Down(cover);
        bar.UpdateSongInfo(Song with { SourceId = source, Title = "Next" });
        Up(cover);
        Down(cover);
        bar.UpdateSongInfo(Song with { SourceId = "QQMusic.exe" });
        Up(cover);
        Assert.AreEqual(40, activations.Count);
        Assert.AreEqual(0, panels + other);
        Assert.IsFalse(bar.IsNonDraggableControl(cover), "Other players keep the existing press gesture.");
        Click(cover);
        Assert.AreEqual(1, panels);
        settings.Interaction = settings.Interaction with { OpenPlayerOnCoverClick = false };
        bar.UpdateSongInfo(Song with { SourceId = source });
        Assert.IsTrue(bar.IsCardPullTarget(cover, includeCover: true));
        Click(cover);
        Assert.AreEqual(2, panels);
        Assert.AreEqual(40, activations.Count);
    }

    [TestMethod]
    public void Bug1442_NoBrowserAliasOrUnrelatedApplicationCanClaimTheCover()
    {
        foreach (string id in new[] { "open.spotify.com", "Chrome._crx_spotify", "NetEase", "QQMusic.exe",
                     "SpotifyHelper.exe", "chrome.exe", "cloudmusic_helper.exe", "msedge.exe",
                     "https://example.test/cloudmusic.exe", "other/cloudmusic.exe", "" })
            Assert.IsNull(MediaSourceActivationService.CoverPlayerProcess(id), id);
        foreach (string id in new[] { @"C:\Music\Spotify.exe", "Spotify", "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!App" })
            Assert.AreEqual("Spotify", MediaSourceActivationService.CoverPlayerProcess(id), id);
        Assert.AreEqual("cloudmusic", MediaSourceActivationService.CoverPlayerProcess(@"C:\Music\CloudMusic.exe"));
        Assert.IsFalse(TaskBarMediaControl.MovedBeyondClick(new(10, 20), new(13.9, 16.1)));
        Assert.IsTrue(TaskBarMediaControl.MovedBeyondClick(new(10, 20), new(6, 20)));
        Assert.IsTrue(TaskBarMediaControl.MovedBeyondClick(new(10, 20), new(10, 24)));
    }

    [TestMethod]
    public void Bug1442_PendingActivationCannotFollowASwitchEvenBackToTheOriginalPlayer()
    {
        bool Current(int version, string? selection, MediaSnapshot? snapshot) =>
            MediaSourceActivationService.IsCoverSelectionCurrent(Song.SourceId, 17, version, selection, snapshot);
        Assert.IsTrue(Current(17, Song.SourceId, Song));
        Assert.IsFalse(Current(18, Song.SourceId, Song));
        Assert.IsFalse(Current(17, "cloudmusic", Song));
        Assert.IsFalse(Current(17, Song.SourceId, Song with { SourceId = "cloudmusic" }));
        Assert.IsFalse(Current(17, null, Song));
        Assert.IsFalse(Current(17, Song.SourceId, null));
        Assert.IsFalse(Current(17, Song.SourceId, Song with { IsConnected = false }));
    }

    [STATestMethod]
    public void Bug1442_ArtOnlySidebarsKeepTheTrackPreviewWhenTheirClickIsReserved()
    {
        var settings = SettingsManager.Current;
        settings.Interaction = settings.Interaction with { OpenPlayerOnCoverClick = true };
        var bar = Create();
        bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Vertical);
        bar.ApplyPrimaryLength(TaskbarVerticalLayout.MinimumCoverHeightDip);
        var viewport = new Size(bar.CurrentLayout!.Canvas.Width, TaskbarVerticalLayout.MinimumCoverHeightDip);
        bar.Measure(viewport);
        bar.Arrange(new Rect(viewport));
        bar.UpdateLayout();
        Assert.IsTrue(bar.IsCardPullTarget(bar.SongImageBorder, false));
        Assert.IsFalse(bar.IsCardPullTarget(bar.SongImageBorder, true));
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bug1443_RestAndHoverTransportAndProgressHaveIndependentVisibilityAndPriority(bool corner)
    {
        var settings = SettingsManager.Current;
        settings.Interaction = settings.Interaction with { WholeCapsuleClick = true, CapsuleAction = PlayerClickAction.OpenFullPanel };
        var bar = Create(corner);
        int panels = 0, playback = 0, skips = 0;
        bar.OpenFullPanelRequested += (_, _) => panels++;
        bar.RequestPlaybackAsync = (_, _) => { playback++; return Task.FromResult(false); };
        bar.SkipPreviousRequested += (_, _) => skips++;
        bar.SkipNextRequested += (_, _) => skips++;
        for (int mask = 0; mask < 16; mask++)
        {
            bool restPlay = (mask & 1) != 0, hoverPlay = (mask & 2) != 0;
            bool restProgress = (mask & 4) != 0, hoverProgress = (mask & 8) != 0;
            settings.TaskbarExperience = settings.TaskbarExperience with
            {
                MediaControlsVisible = restPlay, RestProgressVisible = restProgress,
                HoverControls = new(hoverPlay, true, false, false, hoverProgress)
            };
            bar.ApplyTaskbarExperienceSettings();
            Arrange(bar);
            Assert.AreEqual(restPlay, bar.TaskbarMediaControlsHoverSurface.Visibility == Visibility.Visible);
            Assert.AreEqual(hoverPlay, bar.TaskbarPlayPauseButton.Visibility == Visibility.Visible);
            Assert.AreEqual(restProgress, bar.TaskbarRestProgressHitRail.Visibility == Visibility.Visible);
            Assert.AreEqual(hoverProgress, bar.TaskbarHoverProgress.Visibility == Visibility.Visible);
        }
        foreach (var button in new ButtonBase[] { bar.TaskbarRestPlayPauseButton, bar.TaskbarPlayPauseButton,
                     bar.TaskbarRestPreviousButton, bar.TaskbarPreviousButton, bar.TaskbarRestNextButton, bar.TaskbarNextButton })
        {
            Assert.IsFalse(bar.IsCardPullTarget(button, true));
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            bar.SuppressedClickSource = () => true;
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            bar.SuppressedClickSource = null;
        }
        Assert.AreEqual(2, playback);
        Assert.AreEqual(4, skips);
        Assert.AreEqual(0, panels);
        foreach (var group in new UIElement[] { bar.TaskbarTransportButtons, bar.TaskbarMediaControlsSurface })
        {
            Assert.IsFalse(bar.IsCardPullTarget(group, true));
            Click(group);
        }
        Assert.AreEqual(0, panels, "A disabled button or its padding must not fall through to the capsule action.");
        Assert.IsFalse(bar.IsCardPullTarget(bar.TaskbarRestProgressHitRail, true));
        settings.TaskbarExperience = settings.TaskbarExperience with { CapsuleProgressSeekEnabled = false };
        bar.ApplyTaskbarExperienceSettings();
        Assert.IsFalse(bar.TaskbarRestProgressHitRail.IsHitTestVisible);
        Assert.IsTrue(bar.TaskbarRestProgress.IsHitTestVisible);
        Click(bar.TaskbarRestProgress);
        Assert.AreEqual(0, panels);
        typeof(TaskBarMediaControl).GetMethod("AnimateTaskbarHoverLayerOpen", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(bar, null);
        Arrange(bar);
        Assert.IsFalse(bar.TaskbarRestProgressHitRail.IsHitTestVisible);
        Assert.IsFalse(bar.TaskbarRestProgress.IsHitTestVisible);
        var progress = bar.TaskbarHoverProgress;
        Assert.IsTrue(progress.IsHitTestVisible);
        Assert.IsFalse(bar.IsCardPullTarget(progress, true));
        Click(progress);
        Assert.AreEqual(0, panels);
    }

    [STATestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void Bug1443_ActualHitRegionsAt192DpiIncludeMovedArtworkAndBothProgressLayers(bool corner, bool dark)
    {
        var settings = SettingsManager.Current;
        settings.Interaction = settings.Interaction with { OpenPlayerOnCoverClick = true, WholeCapsuleClick = true };
        settings.TaskbarExperience = settings.TaskbarExperience with
        {
            HoverControls = new(true, true, false, false, true),
            RestComponentOrder = corner
                ? [TaskbarRestComponent.MediaText, TaskbarRestComponent.Artwork, TaskbarRestComponent.Favorite]
                : [TaskbarRestComponent.Artwork, TaskbarRestComponent.MediaText, TaskbarRestComponent.Favorite]
        };
        var art = new DrawingImage(new GeometryDrawing(new LinearGradientBrush(Colors.SteelBlue, Colors.PeachPuff, 55),
            null, new RectangleGeometry(new Rect(0, 0, 48, 48))));
        art.Freeze();
        var bar = Create(corner);
        using var source = new CapsuleFavoriteTests.OffscreenSource { RootVisual = bar };
        bar.HasCornerTarget = corner;
        bar.UpdateSongInfo(Song with { Title = corner ? "夜行列车" : "Night train", Artwork = art });
        bar.ApplyAdaptiveForegroundDecision(new PlayerForegroundDecision(dark, false));
        bar.SongInfoStackPanel.BeginAnimation(UIElement.OpacityProperty, null);
        bar.SongInfoStackPanel.Opacity = 1;
        Arrange(bar);
        void CheckHit(FrameworkElement item)
        {
            var point = item.TranslatePoint(new Point(item.ActualWidth / 2, item.ActualHeight / 2), bar);
            var hit = bar.InputHitTest(point) as DependencyObject;
            Assert.IsTrue(hit == item || hit != null && item.IsAncestorOf(hit),
                $"{item.Name} at {point} hit {(hit as FrameworkElement)?.Name}");
        }
        void Capture(string state)
        {
            string name = $"capsule-hit-{(corner ? "corner-zh" : "normal-en")}-{(dark ? "dark" : "light")}-{state}";
            var image = FixedWidthLyricLayoutTests.RenderDetail(bar.MainBorder, 2, name,
                new SolidColorBrush(dark ? Color.FromRgb(28, 29, 32) : Color.FromRgb(244, 245, 246)), bar);
            Assert.AreEqual(192d, image.DpiX);
        }
        CheckHit(bar.SongImageBorder);
        CheckHit(bar.TaskbarRestPlayPauseButton);
        CheckHit(bar.TaskbarRestProgressHitRail);
        Capture("rest");
        typeof(TaskBarMediaControl).GetMethod("AnimateTaskbarHoverLayerOpen", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(bar, null);
        // Sample the settled layer, after the title and the resting rail have faded.
        typeof(TaskBarMediaControl).GetMethod("AnimateSongInfoCovered", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(bar, [true, true]);
        GlassControlMotion.Cancel(bar.HoverRevealHost, UIElement.OpacityProperty);
        bar.HoverRevealHost.Opacity = 1;
        if (bar.HoverRevealHost.RenderTransform is TranslateTransform shift)
        {
            GlassControlMotion.Cancel(shift, TranslateTransform.YProperty);
            shift.Y = 0;
        }
        Arrange(bar);
        Assert.AreEqual(0d, bar.TaskbarRestProgress.Opacity);
        CheckHit(bar.SongImageBorder);
        CheckHit(bar.TaskbarPlayPauseButton);
        CheckHit(bar.TaskbarHoverProgress);
        Capture("hover");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Bug1444_DismissalsAreConsumedOnlyOnceForTheirOwnMonitorAndCanBeReversed(bool closeOnRepeat)
    {
        var presses = new Dictionary<string, long> { ["left"] = 17, ["right"] = 18 };
        Assert.IsFalse(MainWindow.ConsumeFullPanelDismissalPress(presses, "left", 0, closeOnRepeat));
        Assert.AreEqual(closeOnRepeat, MainWindow.ConsumeFullPanelDismissalPress(presses, "left", 17, closeOnRepeat));
        Assert.IsFalse(presses.ContainsKey("left"));
        Assert.IsFalse(MainWindow.ConsumeFullPanelDismissalPress(presses, "left", 17, closeOnRepeat));
        Assert.IsTrue(presses.ContainsKey("right"));
        Assert.IsFalse(MainWindow.ConsumeFullPanelDismissalPress(presses, "right", 19, closeOnRepeat));
        Assert.AreEqual(0, presses.Count);
    }
}
