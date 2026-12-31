using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass, DoNotParallelize]
public sealed class CapsuleFavoriteTests
{
    private static readonly MediaSnapshot Track = MediaSnapshot.Disconnected with
    {
        IsConnected = true, IsPlaying = true, CanPlayPause = true, CanSkipNext = true, CanSkipPrevious = true,
        SourceId = "MusicPlayer2.exe", SourceName = "MusicPlayer2", Title = "春日散步", Artist = "测试",
        Duration = 180, Position = 50, CanSeek = true, TimelineUpdatedAt = DateTimeOffset.UtcNow
    };

    private static readonly QQMusicFavoriteState Ready = new(QQMusicFavoritePhase.Ready,
        Liked: false, MatchedTitle: Track.Title) { ClientName = Track.SourceName };

    [TestMethod]
    public void Bug474_HeartIsOptInIndependentOfSpectrumAndNeverOccupiesStandby()
    {
        var settings = new AppSettings();
        Assert.IsFalse(settings.TaskbarExperience.FavoriteVisible);
        Assert.IsFalse(CapsulePreviewLayout.Create(settings, false).Parts.Contains(TaskbarRestComponent.Favorite));
        settings.TaskbarExperience = settings.TaskbarExperience with
        {
            SpectrumVisible = false, MediaControlsVisible = false, FavoriteVisible = true,
            IdleComponents = [TaskbarRestComponent.Favorite, TaskbarRestComponent.Artwork],
            RestComponentOrder = [TaskbarRestComponent.Favorite, TaskbarRestComponent.MediaControls]
        };
        var playing = CapsulePreviewLayout.Create(settings, false);
        Assert.IsTrue(playing.Parts.Contains(TaskbarRestComponent.Favorite));
        Assert.IsFalse(playing.Parts.Contains(TaskbarRestComponent.Spectrum));
        Assert.IsFalse(playing.Parts.Contains(TaskbarRestComponent.MediaControls));
        Assert.IsTrue(CapsulePreviewLayout.Create(settings, true).IsRecordOnly);
        Assert.IsTrue(CapsulePreviewLayout.Create(settings, false, width: 88).Parts.Contains(TaskbarRestComponent.Favorite));
        Assert.IsFalse(CapsulePreviewLayout.Create(settings, false, width: 48).Parts.Contains(TaskbarRestComponent.Favorite));
        settings.QQMusicFavorite = settings.QQMusicFavorite with { Enabled = false };
        Assert.IsFalse(CapsulePreviewLayout.Create(settings, false).Parts.Contains(TaskbarRestComponent.Favorite));
        Assert.IsTrue(settings.TaskbarExperience.FavoriteVisible);
        settings.QQMusicFavorite = settings.QQMusicFavorite with { Enabled = true };
        settings.LayoutOrientationMode = LayoutOrientationMode.Vertical;
        Assert.IsFalse(CapsulePreviewLayout.Create(settings, false).Parts.Contains(TaskbarRestComponent.Favorite));
    }

    [TestMethod]
    [DataRow("胶囊红心")]
    [DataRow("膠囊愛心")]
    [DataRow("heart")]
    public void Bug474_SearchOpensTheCapsuleSwitch(string query)
    {
        var hit = SettingsSearchPolicy.Search(query, SettingsSearchIndex.Entries).First();
        Assert.AreEqual("DisplayModes.Rest.Row.Favorite.Title", hit.TargetKey);
        Assert.AreEqual("Settings.Capsule.Content", hit.GroupKey);
    }

    [STATestMethod]
    public void Bug501_CapsuleForwardsTheDisplayedErrorOnlyOnceWhileResolving()
    {
        WithCapsule(bar =>
        {
            bar.UpdateSongInfo(Track with { SourceId = "Tencent.QQMusic", SourceName = "QQ Music" });
            var requested = new List<QQMusicFavoriteState>();
            var error = new QQMusicFavoriteState(QQMusicFavoritePhase.Error);
            bar.FavoriteRequested += (_, state) => requested.Add(state);
            bar.ApplyFavoriteState(error);
            Assert.IsTrue(bar.TaskbarFavoriteButton.IsEnabled);
            Assert.AreSame(Brushes.Transparent, bar.TaskbarFavoriteIcon.Fill);
            bar.TaskbarFavoriteButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            bar.ApplyFavoriteState(new QQMusicFavoriteState(QQMusicFavoritePhase.Resolving));
            Assert.IsFalse(bar.TaskbarFavoriteButton.IsEnabled);
            bar.TaskbarFavoriteButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.AreSame(error, requested.Single());
        });
    }

    [STATestMethod]
    public void Bug474_MusicPlayer2HeartRequestsTheDisplayedStateAndWaitsForReadback()
    {
        Assert.IsNotNull(PlayerFavorites.For(Track));
        WithCapsule(bar =>
        {
            var surface = bar.TaskbarFavoriteHoverSurface;
            var button = bar.TaskbarFavoriteButton;
            var icon = bar.TaskbarFavoriteIcon;
            var requested = new List<QQMusicFavoriteState>();
            int opened = 0;
            bar.FavoriteRequested += (_, state) => requested.Add(state);
            bar.OpenFullPanelRequested += (_, _) => opened++;
            void Click() => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.AreEqual(Visibility.Collapsed, surface.Visibility);
            var settings = SettingsManager.Current;
            settings.TaskbarExperience = settings.TaskbarExperience with { FavoriteVisible = false };
            bar.ApplyFavoriteState(Ready);
            Assert.AreEqual(Visibility.Collapsed, surface.Visibility);
            settings.TaskbarExperience = settings.TaskbarExperience with { FavoriteVisible = true };
            bar.ApplyTaskbarExperienceSettings();
            Assert.AreEqual(Visibility.Visible, surface.Visibility);
            Assert.AreEqual(Visibility.Collapsed, bar.TaskbarSpectrumHoverSurface.Visibility);
            Assert.IsTrue(button.Focusable && button.IsEnabled);
            bar.Measure(new Size(380, 56));
            bar.Arrange(new Rect(0, 0, 380, 56));
            Assert.IsTrue(bar.IsNonDraggableControl(icon));
            Assert.IsTrue(bar.IsNonDraggableControl(surface));
            StringAssert.Contains(AutomationProperties.GetName(button), "MusicPlayer2");
            Assert.AreSame(Brushes.Transparent, icon.Fill);
            Click();
            Assert.AreSame(Ready, requested.Single());
            Assert.AreSame(Brushes.Transparent, icon.Fill);
            bar.SuppressedClickSource = () => true;
            Click();
            bar.SuppressedClickSource = null;
            bar.ApplyFavoriteState(Ready with { IsBusy = true, PendingLiked = true });
            Assert.IsFalse(button.IsEnabled);
            Assert.AreSame(Brushes.Transparent, icon.Fill);
            Click();
            bar.ApplyFavoriteState(Ready with { Liked = true });
            Assert.AreSame(icon.Foreground, icon.Fill);
            Assert.IsTrue(button.IsEnabled);
            bar.ApplyFavoriteState(new(QQMusicFavoritePhase.ClientUnavailable) { ClientName = "MusicPlayer2" });
            Assert.IsFalse(button.IsEnabled);
            Assert.IsTrue(ToolTipService.GetShowOnDisabled(button));
            Click();
            bar.ApplyFavoriteState(QQMusicFavoriteState.Disabled);
            Assert.AreEqual(Visibility.Collapsed, surface.Visibility);
            Click();
            Assert.AreEqual(1, requested.Count);
            Assert.AreEqual(0, opened);
        });
    }

    [STATestMethod]
    [DataRow(70, TaskbarInformationDensity.Minimal, 1.0)]
    [DataRow(70, TaskbarInformationDensity.Information, 1.25)]
    [DataRow(100, TaskbarInformationDensity.Balanced, 1.25)]
    [DataRow(100, TaskbarInformationDensity.Balanced, 1.5)]
    [DataRow(125, TaskbarInformationDensity.Information, 2.0)]
    public void Bug474_RealButtonUsesItsOwnSlotAndYieldsBeforeClipping(int thickness, TaskbarInformationDensity density, double scale)
    {
        WithCapsule(bar =>
        {
            bar.ApplyFavoriteState(Ready);
            Assert.AreEqual(scale, VisualTreeHelper.GetDpi(bar).DpiScaleX, 0.01);
            foreach (double width in new[] { 380d, 160, 96, 54, 380 })
            {
                bar.ApplyPrimaryLength(width);
                var size = new Size(width, 56);
                bar.Measure(size);
                bar.Arrange(new Rect(size));
                bar.UpdateLayout();
                var heart = bar.TaskbarFavoriteHoverSurface;
                if (width <= 54)
                {
                    Assert.AreEqual(Visibility.Collapsed, heart.Visibility);
                    Assert.IsFalse(heart.IsHitTestVisible);
                    continue;
                }
                if (width == 380)
                {
                    Assert.AreEqual(Visibility.Visible, heart.Visibility);
                    Assert.IsTrue(bar.TaskbarRestProgressHitRail.IsHitTestVisible);
                    var play = bar.TaskbarRestPlayPauseButton;
                    var lower = play.TranslatePoint(new Point(play.ActualWidth / 2 - 3, play.ActualHeight / 2 + 5), bar);
                    Assert.IsTrue(bar.InputHitTest(lower) is DependencyObject hitPlay &&
                        (hitPlay == play || play.IsAncestorOf(hitPlay)),
                        $"Play at {lower} hit {(bar.InputHitTest(lower) as FrameworkElement)?.Name}");

                    var line = bar.TaskbarRestProgress;
                    double y = line.TranslatePoint(new Point(0, line.ActualHeight / 2), bar).Y;
                    Assert.AreSame(bar.TaskbarRestProgressHitRail, bar.InputHitTest(new Point(lower.X, y)));
                }
                if (heart.Visibility != Visibility.Visible) continue;
                var button = bar.TaskbarFavoriteButton;
                Assert.IsTrue(button.ActualHeight >= 20);
                Assert.AreEqual(TaskbarDensityMetrics.From(density).ButtonSize, button.ActualWidth, 0.01);
                var center = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), bar);
                Assert.IsTrue(center.X - button.ActualWidth / 2 >= 0 && center.X + button.ActualWidth / 2 <= width);
                Assert.IsTrue(bar.IsTaskbarResizeTarget(center));
                foreach (var point in new[] { center, center + new Vector(0, 5), center + new Vector(-4, -4) })
                {
                    var hit = bar.InputHitTest(point) as DependencyObject;
                    Assert.IsTrue(hit == button || (hit != null && button.IsAncestorOf(hit)),
                        $"Width {width}, point {point} hit {(hit as FrameworkElement)?.Name}");
                }
            }
        }, thickness, density, scale);
    }

    [STATestMethod]
    [DataRow(1.0)]
    [DataRow(1.25)]
    [DataRow(1.75)]
    [DataRow(2.0)]
    public void Bug507_CapsuleSongTextTakesPreviewAndHoldWithoutTakingPlayerControls(double dpi)
    {
        WithCapsule(bar =>
        {
            SettingsManager.Current.TaskbarBarPositionLocked = true;
            bar.ApplyFavoriteState(Ready);
            var size = new Size(380, 56);
            bar.Measure(size);
            bar.Arrange(new Rect(size));
            bar.UpdateLayout();
            var text = bar.SongInfoSurface;
            var center = text.TranslatePoint(new Point(text.ActualWidth / 2, text.ActualHeight / 2), bar);
            var hit = bar.InputHitTest(center) as DependencyObject;
            Assert.IsTrue(bar.IsCardPullTarget(hit, false), $"Text area hit {(hit as FrameworkElement)?.Name}");
            Assert.IsTrue(bar.IsCardPullTarget(bar.SongTitle, true));
            Assert.IsTrue(bar.IsCardPullTarget(bar.SongImageBorder, true));
            // BUG-700: the passive gaps can be held, without extending the hover preview.
            foreach (var gap in new FrameworkElement[] { bar.MainBorder, bar.TopBorder,
                         bar.InteractionSurface, bar.TaskbarSpectrumHoverSurface })
            {
                Assert.IsTrue(bar.IsCardPullTarget(gap, true), gap.Name);
                Assert.IsFalse(bar.IsCardPullTarget(gap, false), gap.Name);
            }
            Assert.IsFalse(bar.IsCardPullTarget(bar.SongImageBorder, false));
            foreach (var control in new FrameworkElement[] { bar.TaskbarRestProgressHitRail,
                bar.TaskbarFavoriteButton, bar.TaskbarRestPlayPauseButton, bar.TaskbarOutputDeviceSurface,
                bar.TaskbarDirectFullPanelHandle, bar.TaskbarVolumeSurface, bar.TaskbarPerformanceHoverSurface })
                Assert.IsFalse(bar.IsCardPullTarget(control, true), control.Name);
            var original = bar.SongInfoStackPanel.ToolTip;
            bar.SetCardPeekVisible(true);
            bar.RefreshWheelTooltip();
            bar.SetCardPeekVisible(false);
            Assert.AreSame(original, bar.SongInfoStackPanel.ToolTip);
        }, scale: dpi);
    }

    // 给 WPF 命中测试提供可见的视觉树，不挂接任务栏或打开窗口。 / Exercise WPF hit testing without a desktop window.
    internal sealed class OffscreenSource : PresentationSource, IDisposable
    {
        private readonly VisualTarget _target = new(new HostVisual());
        private bool _disposed;
        public override bool IsDisposed => _disposed;
        protected override CompositionTarget GetCompositionTargetCore() => _target;
        public override Visual RootVisual
        {
            get => _target.RootVisual;
            set
            {
                var previous = _target.RootVisual;
                _target.RootVisual = value;
                RootChanged(previous, value);
            }
        }
        public void Dispose()
        {
            RootVisual = null!;
            _target.Dispose();
            _disposed = true;
        }
    }

    private static void WithCapsule(Action<TaskBarMediaControl> inspect, int thickness = 100,
        TaskbarInformationDensity density = TaskbarInformationDensity.Balanced, double scale = 1)
    {
        var previous = SettingsManager.Current;
        try
        {
            SettingsManager.Current = new AppSettings
            {
                LayoutThicknessScalePercent = thickness,
                TaskbarExperience = TaskbarExperienceSettings.Default with
                {
                    SpectrumVisible = false, FavoriteVisible = true, Density = density,
                    CapsuleProgressSeekEnabled = true, RestProgressVisible = true
                }
            };
            var bar = new TaskBarMediaControl();
            VisualTreeHelper.SetRootDpi(bar, new DpiScale(scale, scale));
            using var visual = new OffscreenSource { RootVisual = bar };
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal);
            bar.UpdateSongInfo(Track);
            bar.ApplyPrimaryLength(380);
            inspect(bar);
        }
        finally { SettingsManager.Current = previous; }
    }
}
