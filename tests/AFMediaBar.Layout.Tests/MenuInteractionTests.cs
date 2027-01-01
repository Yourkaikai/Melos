using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>原位画面只能执行可见胶囊中的有效点击。 / Verify menu actions against the original offscreen WPF capsule.</summary>
[TestClass, DoNotParallelize]
public sealed class MenuInteractionTests
{
    private AppSettings _saved = null!;
    private static readonly MediaSnapshot Song = MediaSnapshot.Disconnected with
    {
        IsConnected = true, IsPlaying = true, CanPlayPause = true, CanSkipPrevious = true, CanSkipNext = true,
        Title = "Night train", Artist = "Demo", SourceId = "Tencent.QQMusic", SourceName = "QQ Music",
        Position = 42, Duration = 180, CanSeek = true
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
                MediaControlsVisible = true, CapsuleProgressSeekEnabled = true, RestProgressVisible = true,
                HoverControls = new(true, true, true, true, true)
            },
            Interaction = GlobalInteractionSettings.Default with
            {
                WholeCapsuleClick = false, OpenPlayerOnCoverClick = false,
                ArtworkClickAction = PlayerClickAction.ActivateSource, GapAction = PlayerClickAction.OpenFullPanel,
                TextClickAction = PlayerClickAction.OpenFullscreenLyrics, SpectrumAction = PlayerClickAction.TogglePlayPause
            }
        };
    }

    [TestCleanup]
    public void Cleanup() => SettingsManager.Current = _saved;

    private static void Arrange(TaskBarMediaControl bar)
    {
        bar.Measure(new Size(540, 60));
        bar.Arrange(new Rect(bar.DesiredSize));
        bar.UpdateLayout();
    }

    private static void WithBar(double dpi, Action<TaskBarMediaControl> check)
    {
        var bar = new TaskBarMediaControl();
        VisualTreeHelper.SetRootDpi(bar, new DpiScale(dpi, dpi));
        using var source = new CapsuleFavoriteTests.OffscreenSource { RootVisual = bar };
        bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal);
        bar.UpdateSongInfo(Song);
        bar.ApplyPrimaryLength(540);
        bar.SongInfoStackPanel.BeginAnimation(UIElement.OpacityProperty, null);
        bar.SongInfoStackPanel.Opacity = 1;
        Arrange(bar);
        check(bar);
    }

    private static Point Center(FrameworkElement element, TaskBarMediaControl bar) =>
        element.TranslatePoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2), bar);

    private static void Click(TaskBarMediaControl bar, FrameworkElement control)
    {
        var target = bar.MenuHitAt(Center(control, bar));
        Assert.AreSame(control, target, control.Name);
        Assert.IsTrue(bar.InvokeMenuHit(control), control.Name);
    }

    [STATestMethod]
    [DataRow(1.0)]
    [DataRow(1.75)]
    [DataRow(2.0)]
    public void Bug1466_OriginalTransportAndBindingsRouteWithoutDesktopInput(double dpi)
    {
        WithBar(dpi, bar =>
        {
            var events = new List<string>();
            bar.RequestPlaybackAsync = (_, play) => { events.Add(play ? "play" : "pause"); return Task.FromResult(false); };
            bar.SkipPreviousRequested += (_, _) => events.Add("previous");
            bar.SkipNextRequested += (_, _) => events.Add("next");
            bar.ActivateSourceRequested += (_, _) => events.Add("cover");
            bar.OpenFullPanelRequested += (_, _) => events.Add("gap");
            bar.OpenFullscreenLyricsRequested += (_, _) => events.Add("text");
            Click(bar, bar.TaskbarRestPlayPauseButton);
            Click(bar, bar.TaskbarRestPreviousButton);
            Click(bar, bar.TaskbarRestNextButton);
            Click(bar, bar.SongImageBorder);
            Click(bar, bar.TaskbarSpectrumHoverSurface);
            Assert.IsTrue(bar.InvokeMenuHit(bar.SongTitleContainer));
            Assert.IsTrue(bar.InvokeMenuHit(bar.MainBorder));
            CollectionAssert.AreEqual(new[] { "pause", "previous", "next", "cover", "pause", "text", "gap" }, events);
        });
    }

    [STATestMethod]
    public void Bug1466_DisabledStaleUnknownAndSuppressedTargetsCannotBecomeOtherClicks()
    {
        WithBar(1.75, bar =>
        {
            int invoked = 0, suppressionReads = 0;
            bar.RequestPlaybackAsync = (_, _) => { invoked++; return Task.FromResult(false); };
            bar.OpenFullPanelRequested += (_, _) => invoked++;
            var button = bar.TaskbarRestPlayPauseButton;
            var point = Center(button, bar);
            Assert.IsNull(bar.MenuHitAt(new Point(-1, point.Y)));
            Assert.IsNull(bar.MenuHitAt(Center(bar.TaskbarRestProgressHitRail, bar)));
            Assert.IsFalse(bar.InvokeMenuHit(bar.TaskbarRestProgressHitRail));
            Assert.IsFalse(bar.InvokeMenuHit(bar.MainCanvas));
            Assert.IsFalse(bar.InvokeMenuHit(bar.TaskbarPlayPauseButton));
            Assert.IsFalse(bar.InvokeMenuHit(new System.Windows.Controls.Button()));
            button.IsEnabled = false;
            Assert.IsNull(bar.MenuHitAt(point));
            Assert.IsFalse(bar.InvokeMenuHit(button));
            button.IsEnabled = true;
            bar.TaskbarMediaControlsHoverSurface.Opacity = 0;
            Assert.IsFalse(bar.InvokeMenuHit(button));
            bar.TaskbarMediaControlsHoverSurface.Opacity = 1;
            bar.SuppressedClickSource = () => { suppressionReads++; return true; };
            Assert.AreSame(button, bar.MenuHitAt(point));
            Assert.AreEqual(0, suppressionReads);
            Assert.IsFalse(bar.InvokeMenuHit(button));
            Assert.AreEqual(1, suppressionReads);
            Assert.AreEqual(0, invoked);
        });
    }

    [STATestMethod]
    [DataRow(1.0)]
    [DataRow(1.75)]
    [DataRow(2.0)]
    public void Bug1467_OnlyEnabledCapsuleButtonsOfferAHand(double dpi)
    {
        WithBar(dpi, bar =>
        {
            foreach (var button in new[]
            {
                bar.TaskbarRestPreviousButton, bar.TaskbarRestPlayPauseButton, bar.TaskbarRestNextButton,
                bar.TaskbarPreviousButton, bar.TaskbarPlayPauseButton, bar.TaskbarNextButton,
                bar.TaskbarFavoriteButton, bar.TaskbarVolumeButton, bar.TaskbarDeviceButton
            })
            {
                button.IsEnabled = true;
                Assert.AreSame(Cursors.Hand, button.Cursor, button.Name);
                button.IsEnabled = false;
                Assert.AreSame(Cursors.Arrow, button.Cursor, button.Name);
                button.IsEnabled = true;
                Assert.AreSame(Cursors.Hand, button.Cursor, button.Name);
            }
        });
    }

    [STATestMethod]
    public void Bug1466_HoverButtonsRetainTheirOwnTargetsAndNeverSeek()
    {
        WithBar(1.75, bar =>
        {
            typeof(TaskBarMediaControl).GetMethod("AnimateTaskbarHoverLayerOpen", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(bar, null);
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
            var events = new List<string>();
            bar.RequestPlaybackAsync = (_, play) => { events.Add(play ? "play" : "pause"); return Task.FromResult(true); };
            bar.OutputDeviceMenuRequested += (_, _) => events.Add("device");
            bar.VolumeMenuRequested += (_, _) => events.Add("volume");
            Click(bar, bar.TaskbarPlayPauseButton);
            Click(bar, bar.TaskbarDeviceButton);
            Click(bar, bar.TaskbarVolumeButton);
            Assert.IsNull(bar.MenuHitAt(Center(bar.TaskbarHoverProgress, bar)));
            CollectionAssert.AreEqual(new[] { "pause", "device", "volume" }, events);
        });
    }
}
