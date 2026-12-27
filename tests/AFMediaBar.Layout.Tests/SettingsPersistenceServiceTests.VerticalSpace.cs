using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using AFMediaBar.ViewModels.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Windows;
using System.Windows.Controls;

namespace AFMediaBar.Layout.Tests;

/// <summary>短竖栏的空位、进度和恢复。 / Short sidebars, timeline reservation and recovery.</summary>
public sealed partial class SettingsPersistenceServiceTests
{
    [STATestMethod]
    [DataRow(100, 1.25, true)]
    [DataRow(100, 1.5, true)]
    [DataRow(100, 1.75, true)]
    [DataRow(100, 2d, true)]
    [DataRow(48, 1d, true)]
    [DataRow(48, 1.5, false)]
    [DataRow(48, 2d, false)]
    public void Bug657_MeasureASidebarBeforeHidingItsTextOrClippingItsCover(int pixels, double scale, bool room)
    {
        SettingsManager.Replace(new AppSettings());
        double percent = TaskbarVerticalLayout.ResolveThicknessScalePercent(pixels / scale, 100);
        var bar = new TaskBarMediaControl();
        var frame = new Border { Child = bar };
        var text = (FrameworkElement)bar.FindName("SongInfoStackPanel");
        var cover = (FrameworkElement)bar.FindName("SongImageBorder");
        var title = (TextBlock)bar.FindName("SongTitle");
        double requested = 0;
        bar.DesiredSizeChanged += (_, e) => requested = e.Request.Height;
        bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Vertical, 100, percent);
        var song = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = true, Duration = 156, Title = "小夜曲", Artist = "Mozart"
        };
        bar.UpdateSongInfo(song);
        double width = bar.CurrentLayout!.Canvas.Width;
        Assert.IsTrue(width * scale <= pixels + 0.001, $"width={width}");
        void Fit(double height, bool showTitle)
        {
            bar.ApplyPrimaryLength(height);
            frame.Height = height;
            frame.Width = width;
            frame.Measure(new Size(width, height));
            frame.Arrange(new Rect(0, 0, width, height));
            frame.UpdateLayout();
            Assert.AreEqual(showTitle, text.Visibility == Visibility.Visible, $"size={width}×{height}");
            var disc = cover.TranslatePoint(new Point(), frame);
            Assert.IsTrue(disc.X >= -0.01 && disc.Y >= -0.01 && disc.X + cover.ActualWidth <= width + 0.01 &&
                          disc.Y + cover.ActualHeight <= height + 0.01, $"cover={disc}, {cover.ActualWidth}×{cover.ActualHeight}");
            Assert.AreEqual(!showTitle, bar.IsCardPullTarget(cover, false));
            if (!showTitle)
            {
                StringAssert.Contains(((ToolTip)cover.ToolTip).Content.ToString(), song.Title);
                var original = SettingsManager.Current.Interaction;
                SettingsManager.SetInteractionSettings(original with { HideCapsuleTrackPreview = true });
                bar.RefreshWheelTooltip();
                Assert.IsFalse(ToolTipService.GetIsEnabled(cover));
                Assert.AreEqual(string.Empty, ((ToolTip)cover.ToolTip).Content);
                SettingsManager.SetInteractionSettings(original);
                bar.RefreshWheelTooltip();
                return;
            }
            var origin = title.TranslatePoint(new Point(), text);
            Assert.IsTrue(title.ActualHeight > 0 && origin.Y >= -0.01 && origin.Y + title.ActualHeight <= text.Height + 0.01,
                $"title={origin} height={title.ActualHeight}, slot={text.Height}");
        }
        var full = requested;
        Fit(full, room);
        Fit(TaskbarVerticalLayout.MinimumCoverHeightDip, false);
        Fit(full, room);
        bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal, 100, 100);
        Assert.IsFalse(bar.IsCardPullTarget(cover, false));
    }

    [TestMethod]
    public void Bug657_TightSlotsDoNotStretchTheEmptyCoverOrSplitTheLastCharacter()
    {
        Assert.AreEqual(0d, TaskbarVerticalLayout.FitSlot(44, 17, true, 20, 40));
        Assert.AreEqual(28d, TaskbarVerticalLayout.FitSlot(44, 28, true, 20, 40));
        Assert.AreEqual(44d, TaskbarVerticalLayout.FitSlot(44, 60, true, 20, 40));
        double titleHeight = TaskbarVerticalLayout.ResolveTextGeometry(44, true).HeightWithText(20);
        Assert.AreEqual(titleHeight, TaskbarVerticalLayout.FitSlot(44, titleHeight + 9, true, 20, 40));
        Assert.AreEqual(240d, TaskbarVerticalLayout.FitSlot(44, 240, true, 20, 40));
        Assert.AreEqual(21d, TaskBarMediaControl.BalancedSideCaption("海上月光", 32, 10));
        Assert.AreEqual(32d, TaskBarMediaControl.BalancedSideCaption("Moon", 32, 10));
        Assert.AreEqual(32d, TaskBarMediaControl.BalancedSideCaption("月光落在窗前", 32, 10));
    }

    [TestMethod]
    public void Bug657_LeftAndRightSidebarsReuseTheMeasuredPrimaryHeightForThePreview()
    {
        var displays = new FakeDisplayMonitorService();
        var limits = new TaskbarLengthConstraintsService();
        var settings = new AppSettings();
        var host = new object();
        const double width = 44;
        var minimum = TaskbarVerticalLayout.ResolveTextGeometry(width, true).HeightWithText(34);
        foreach (var edge in new[] { TaskbarEdge.Left, TaskbarEdge.Right })
        {
            foreach (var height in new[] { minimum - 1, minimum, 170d, 30d })
            {
                limits.ReportLayout(host, "DISPLAY1", edge, width, height, true, 34, 50);
                var reported = limits.ResolveDirection(settings, displays.GetMonitors());
                Assert.AreEqual(height >= minimum, reported.WideVertical);
                Assert.AreEqual(height >= minimum && height < minimum + 16, reported.TitleOnly);
            }
        }
    }

    [TestMethod]
    [DataRow(68d, 88d, true)]
    [DataRow(68d, 84d, false)]
    [DataRow(72d, 92d, true)]
    [DataRow(72d, 88d, false)]
    [DataRow(80d, 94d, true)]
    [DataRow(80d, 90d, false)]
    [DataRow(100d, 94d, true)]
    public void Bug261_SidebarNeedsSpaceForArtworkTextAndTheOptionalTimeline(double width, double minimum, bool progress)
    {
        var geometry = TaskbarVerticalLayout.ResolveTextGeometry(width, progress);
        Assert.AreEqual(minimum, geometry.HeightWithText(0));
        Assert.AreEqual(minimum, geometry.HeightWithText(12));
        Assert.AreEqual(minimum + 20, geometry.HeightWithText(32));
        Assert.IsTrue(TaskbarVerticalLayout.UsesCompactPureCover(width, minimum - 0.1, progress));
        Assert.IsFalse(TaskbarVerticalLayout.UsesCompactPureCover(width, minimum, progress));
        Assert.IsFalse(TaskbarVerticalLayout.UsesCompactPureCover(width, double.PositiveInfinity, progress));
        Assert.IsTrue(TaskbarVerticalLayout.UsesCompactPureCover(width, double.NaN, progress));
        Assert.IsTrue(TaskbarVerticalLayout.UsesCompactPureCover(67.9, 400, progress));
    }

    [TestMethod]
    public void Bug261_OnlyConfirmedChangesBetweenTextCoverAndNoSpaceRefreshThePreview()
    {
        SettingsManager.Replace(new AppSettings());
        var host = new object();
        var limits = new TaskbarLengthConstraintsService();
        var displays = new FakeDisplayMonitorService();
        var language = new LocalizationService();
        var vm = new DisplayModesViewModel(displays, limits, language);
        var interaction = new InteractionViewModel(language, displays, limits);
        int updates = 0;
        limits.DirectionChanged += (_, _) => updates++;

        void Publish(double available, bool progress = true) =>
            limits.ReportLayout(host, "DISPLAY1", TaskbarEdge.Left, 80, available, progress);
        Publish(180);
        Assert.IsTrue(vm.IsWideVertical);
        Assert.IsFalse(interaction.HasHiddenTarget);
        for (int height = 300; height >= 94; height--)
            Publish(height);
        Assert.AreEqual(1, updates);

        Publish(93.9);
        Assert.IsFalse(vm.IsWideVertical);
        Assert.AreEqual("DisplayModes.Placement.Row.Orientation.Title", interaction.HiddenTargetKey);
        CollectionAssert.AreEqual(new[] { TaskbarRestComponent.Artwork }, vm.CreateCapsulePreview(false).Parts.ToArray());
        Publish(93.9, progress: false);
        Assert.IsTrue(vm.IsWideVertical);
        Assert.IsTrue(vm.CreateCapsulePreview(false).Parts.Contains(TaskbarRestComponent.MediaText));
        Assert.AreEqual(3, updates);
        Publish(0);
        Publish(0);
        Assert.IsFalse(vm.IsWideVertical);
        Assert.AreEqual("DisplayModes.Placement.Row.Position.Title", interaction.HiddenTargetKey);
        Assert.AreEqual(Translations.Get("Interaction.Hidden.NoRoom"), interaction.HiddenTargetLabel);
        Assert.IsTrue(vm.CreateCapsulePreview(false).Trimmed);
        Assert.AreEqual(0, vm.CreateCapsulePreview(false).Parts.Count);
        Assert.AreEqual(0, vm.CreateCapsulePreview(true).Parts.Count);
        Assert.AreEqual(4, updates);

        SettingsManager.Current.TaskbarBarEnabled = false;
        Assert.AreEqual("DisplayModes.Placement.Row.Enabled.Title", interaction.HiddenTargetKey);
        SettingsManager.Current.TaskbarBarEnabled = true;
        Publish(65);
        Assert.AreEqual("DisplayModes.Placement.Row.Orientation.Title", interaction.HiddenTargetKey);
        Publish(180);
        Assert.IsTrue(vm.IsWideVertical);
        Assert.IsFalse(interaction.HasHiddenTarget);
        Assert.AreEqual(6, updates);
    }

    [TestMethod]
    public void Bug261_AnEmptySlotOnAnotherDisplayDoesNotOverrideTheActiveTarget()
    {
        SettingsManager.Replace(new AppSettings { TaskbarTargetMonitorDeviceIds = ["DISPLAY2", "DISPLAY1"] });
        var limits = new TaskbarLengthConstraintsService();
        var monitors = new FakeDisplayMonitorService().GetMonitors();
        var main = new object();
        var other = new object();
        limits.ReportLayout(main, "DISPLAY1", TaskbarEdge.Right, 72, 120);
        limits.ReportLayout(other, "DISPLAY2", TaskbarEdge.Left, 70, 0);
        var settings = SettingsManager.Current;
        Assert.AreEqual(new TaskbarPreviewDirection(LayoutOrientationMode.Vertical, true, false, false), limits.ResolveDirection(settings, monitors));
        settings.TaskbarTargetMonitorDeviceIds = ["DISPLAY2"];
        Assert.AreEqual(new TaskbarPreviewDirection(LayoutOrientationMode.Vertical, false, true, false), limits.ResolveDirection(settings, monitors));
        settings.LayoutOrientationMode = LayoutOrientationMode.Horizontal;
        Assert.AreEqual(new TaskbarPreviewDirection(LayoutOrientationMode.Vertical, false, true, false), limits.ResolveDirection(settings, monitors),
            "A manual window preference must not rotate the physical tray probe.");
        limits.Remove(other);
        settings.LayoutOrientationMode = LayoutOrientationMode.Auto;
        Assert.AreEqual(new TaskbarPreviewDirection(LayoutOrientationMode.Horizontal, false, false, false), limits.ResolveDirection(settings, monitors));
    }

    [TestMethod]
    public void Bug261_RetainACompleteTitleBeforeTheArtistAndNeverClipAnOversizeLine()
    {
        var limits = new TaskbarLengthConstraintsService();
        var monitors = new FakeDisplayMonitorService().GetMonitors();
        var settings = new AppSettings();
        var host = new object();
        var geo = TaskbarVerticalLayout.ResolveTextGeometry(80, true);
        Assert.AreEqual(140d, geo.DesiredHeight(80, 40, 58));
        Assert.AreEqual(122d, geo.DesiredHeight(80, 40, 200));
        Assert.AreEqual(80d, geo.DesiredHeight(80, 200, 200));
        int changes = 0;
        limits.DirectionChanged += (_, _) => changes++;
        void Check(double available, double title, double full, bool wide, bool titleOnly)
        {
            limits.ReportLayout(host, "DISPLAY1", TaskbarEdge.Right, 80, available, true, title, full);
            var layout = limits.ResolveDirection(settings, monitors);
            Assert.AreEqual(wide, layout.WideVertical);
            Assert.AreEqual(titleOnly, layout.TitleOnly);
        }
        Check(121.9, 40, 58, false, false);
        Check(122, 40, 58, true, true);
        Check(139, 40, 58, true, true);
        Check(140, 40, 58, true, false);
        Check(140, 20, 39, true, false);
        Assert.AreEqual(3, changes);
        Check(140, 80, 99, false, false);
        Check(140, 40, 40, true, false);
        Check(500, 200, 200, false, false);
        Check(0, 40, 58, false, false);
        Check(140, 40, 58, true, false);
        Assert.AreEqual(8, changes);
    }

    [STATestMethod]
    public void Bug261_ChangingTracksAtTheSameHeightMeasuresTheCurrentTextAndRestoresTheArtist()
    {
        SettingsManager.Replace(new AppSettings
        {
            TaskbarExperience = TaskbarExperienceSettings.Default with { RestProgressVisible = true }
        });
        var bar = new TaskBarMediaControl();
        var surface = new Border { Width = 80, Child = bar };
        var text = (FrameworkElement)bar.FindName("SongInfoStackPanel");
        var title = (TextBlock)bar.FindName("SongTitle");
        var artist = (FrameworkElement)bar.FindName("SongArtistContainer");
        var artwork = (FrameworkElement)bar.FindName("SongImageBorder");
        double requested = 0;
        bar.DesiredSizeChanged += (_, e) => requested = e.Request.Height;
        bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Vertical, 100, 100);
        var shortSong = MediaSnapshot.Disconnected with
        {
            IsConnected = true, Title = "Luna", Artist = "Noa", Duration = 160
        };
        void Fit(double height)
        {
            bar.ApplyPrimaryLength(height);
            surface.Height = height;
            surface.Measure(new Size(80, height));
            surface.Arrange(new Rect(0, 0, 80, height));
            surface.UpdateLayout();
        }

        bar.UpdateSongInfo(shortSong);
        var geometry = TaskbarVerticalLayout.ResolveTextGeometry(80, true);
        double titleOnly = geometry.HeightWithText(bar.VerticalPrimaryTextHeightDip);
        double full = requested;
        Assert.IsTrue(full > titleOnly);
        Fit(titleOnly);
        Assert.AreEqual(Visibility.Visible, text.Visibility);
        Assert.AreEqual(Visibility.Hidden, artist.Visibility);
        var start = title.TranslatePoint(new Point(), text).Y;
        Assert.IsTrue(start >= -0.01 && start + title.ActualHeight <= text.Height + 0.01);
        bar.RefreshDesiredSize();
        Assert.AreEqual(full, requested, 0.01);
        Fit(full);
        Assert.AreEqual(Visibility.Visible, artist.Visibility);

        var longSong = shortSong with { Title = "Small windows and far away lights" };
        bar.UpdateSongInfo(longSong);
        Assert.AreEqual(Visibility.Collapsed, text.Visibility);
        Assert.IsFalse(text.IsHitTestVisible);
        Assert.AreEqual((full - 2 - artwork.Height) / 2, Canvas.GetTop(artwork), 0.01);
        StringAssert.Contains(((ToolTip)artwork.ToolTip).Content.ToString(), longSong.Title);
        bar.UpdateSongInfo(shortSong);
        Assert.AreEqual(Visibility.Visible, text.Visibility);
        Assert.AreEqual(Visibility.Visible, artist.Visibility);
        Assert.AreEqual(full, requested, 0.01);
    }

    [TestMethod]
    public void Bug296_FractionalSideWidthsReserveWholeTextRowsBelowTheHeightLimit()
    {
        foreach (var width in new[] { 68d, 68.2, 72.625, 74d, 80d, 99.75 })
        foreach (var progress in new[] { true, false })
        {
            var geometry = TaskbarVerticalLayout.ResolveTextGeometry(width, progress);
            var textHeight = Math.Ceiling(geometry.MaximumTextHeight);
            Assert.IsTrue(geometry.Fits(240, textHeight));
            Assert.IsFalse(geometry.Fits(240, textHeight + 1));
        }
    }

    [STATestMethod]
    public void Bug296_VeryLongSideTitlesRemainReadableAndKeepTheOriginalText()
    {
        foreach (bool progress in new[] { true, false })
        {
            SettingsManager.Replace(new AppSettings
            {
                TaskbarExperience = TaskbarExperienceSettings.Default with
                {
                    RestProgressVisible = progress, MediaFontSizePercent = progress ? 100 : 125
                }
            });
            var bar = new TaskBarMediaControl();
            var host = new Border { Width = 80, Child = bar };
            var slot = (FrameworkElement)bar.FindName("SongInfoStackPanel");
            var title = (TextBlock)bar.FindName("SongTitle");
            var artist = (FrameworkElement)bar.FindName("SongArtistContainer");
            double requested = 0;
            bar.DesiredSizeChanged += (_, e) => requested = e.Request.Height;
            void Fit(double height)
            {
                bar.ApplyPrimaryLength(height);
                host.Height = height;
                host.Measure(new Size(80, height));
                host.Arrange(new Rect(0, 0, 80, height));
                host.UpdateLayout();
            }

            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Vertical, 100, 100);
            var song = MediaSnapshot.Disconnected with
            {
                IsConnected = true, Duration = 160, Artist = "Noa",
                Title = string.Concat(Enumerable.Repeat("月光下的第七乐章 🎵 ", 15)).Trim()
            };
            bar.UpdateSongInfo(song);
            double tall = requested;
            Assert.IsTrue(tall > 100 && tall <= 240, $"Title requested {tall} at width 80");
            Fit(tall);
            Assert.AreEqual(Visibility.Visible, slot.Visibility);
            Assert.AreEqual(song.Title, title.Text);
            Assert.AreEqual(TextTrimming.CharacterEllipsis, title.TextTrimming);
            Assert.IsTrue(title.ActualHeight > title.FontSize * 2 && title.ActualHeight <= slot.Height + 0.01);
            var top = title.TranslatePoint(new Point(), slot).Y;
            Assert.IsTrue(top >= -0.01 && top + title.ActualHeight <= slot.Height + 0.01);
            Fit(80);
            Assert.AreEqual(Visibility.Collapsed, slot.Visibility);
            Fit(tall);
            Assert.AreEqual(Visibility.Visible, slot.Visibility);
            bar.UpdateSongInfo(song with { Title = "Luna" });
            Assert.IsTrue(requested < tall);
            Fit(requested);
            Assert.AreEqual(Visibility.Visible, artist.Visibility);
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal, 100, 100);
            Assert.IsTrue(double.IsPositiveInfinity(title.MaxHeight));
            Assert.AreEqual(TextWrapping.NoWrap, title.TextWrapping);
        }
    }
}
