using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Views.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>封面停转与胶囊描边的一致性。 / Cover transitions and matching preview rims.</summary>
[TestClass, DoNotParallelize]
public sealed class CapsuleCoverTransitionTests
{
    private static MediaSnapshot Track(uint argb)
    {
        var art = BitmapSource.Create(32, 32, 96, 96, PixelFormats.Bgra32, null,
            Enumerable.Repeat(argb, 32 * 32).ToArray(), 128);
        art.Freeze();
        return MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = true, Title = "Test", SourceId = "local.fixture", Artwork = art
        };
    }

    [STATestMethod]
    [DataRow(PlayerClickAction.OpenFullPanel)]
    [DataRow(PlayerClickAction.Disabled)]
    public void Bug714_ExplicitPlayPauseButtonsBypassWholeCapsuleBinding(PlayerClickAction action)
    {
        var saved = SettingsManager.Current;
        try
        {
            SettingsManager.Current = new AppSettings
            {
                TaskbarExperience = TaskbarExperienceSettings.Default with
                {
                    WholeCapsuleClick = true, CapsuleAction = action, FullLayerEnabled = true
                }
            };
            var bar = new TaskBarMediaControl();
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal);
            var requests = new List<bool>();
            int panels = 0;
            bar.OpenFullPanelRequested += (_, _) => panels++;
            bar.RequestPlaybackAsync = (_, play) => { requests.Add(play); return Task.FromResult(true); };
            var song = Track(0xFF285980) with { CanPlayPause = true, IsPlaying = false };
            bar.UpdateSongInfo(song);
            bar.TaskbarRestPlayPauseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            bar.UpdateSongInfo(song with { IsPlaying = true });
            bar.TaskbarPlayPauseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CollectionAssert.AreEqual(new[] { true, false }, requests);
            Assert.AreEqual(0, panels);
            bar.ActivateCorner();
            Assert.AreEqual(action == PlayerClickAction.OpenFullPanel ? 1 : 0, panels);
            Assert.AreEqual(2, requests.Count);
        }
        finally { SettingsManager.Current = saved; }
    }

    [STATestMethod]
    [DataRow("Spotify.exe", true, 1)]
    [DataRow("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", true, 1)]
    [DataRow("Spotify.exe", false, 0)]
    [DataRow("open.spotify.com", true, 0)]
    [DataRow("QQMusic.exe", true, 0)]
    [DataRow("cloudmusic", true, 1)]
    [DataRow("cloudmusic.exe", true, 1)]
    [DataRow(@"C:\Program Files\NetEase\CloudMusic\cloudmusic.exe", true, 1)]
    [DataRow("cloudmusic", false, 0)]
    [DataRow("music.163.com", true, 0)]
    public void Bug716_OnlySupportedDesktopCoversBypassDragAndActivate(string source, bool enabled, int expected)
    {
        var saved = SettingsManager.Current;
        try
        {
            SettingsManager.Current = new AppSettings
            {
                TaskbarExperience = TaskbarExperienceSettings.Default with
                {
                    WholeCapsuleClick = true, CapsuleAction = PlayerClickAction.Disabled,
                    OpenPlayerOnCoverClick = enabled
                }
            };
            var bar = new TaskBarMediaControl();
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal);
            bar.UpdateSongInfo(Track(0xFF285980) with { SourceId = source, CanPlayPause = true });
            var coverHit = (Grid)bar.SongImageBorder.Child;
            Assert.AreEqual(expected == 1, bar.IsNonDraggableControl(coverHit));
            Assert.AreEqual(expected == 0, bar.IsCardPullTarget(coverHit, true));
            int activations = 0;
            bar.ActivateSourceRequested += (_, _) => activations++;
            bar.OpenFullPanelRequested += (_, _) => Assert.Fail("Unexpected panel");
            bar.RequestPlaybackAsync = (_, _) => throw new AssertFailedException("Unexpected playback");
            coverHit.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = Mouse.MouseUpEvent });
            Assert.AreEqual(expected, activations);
            bar.ActivateCorner();
            Assert.AreEqual(expected, activations);
        }
        finally { SettingsManager.Current = saved; }
    }

    [STATestMethod]
    public void Bug716_RoundedCoverCannotAccumulatePressOrCarryRotation()
    {
        var saved = SettingsManager.Current;
        try
        {
            SettingsManager.Current = new AppSettings
            {
                TaskbarExperience = TaskbarExperienceSettings.Default with { RoundedCapsuleArtwork = true }
            };
            var bar = new TaskBarMediaControl();
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal);
            bar.UpdateSongInfo(Track(0xFF285980) with { SourceId = "cloudmusic" });
            foreach (var coast in new[] { true, false, true })
            {
                bar.PressToLift(new ScaleTransform(), 0.5);
                Assert.IsFalse(bar.SongImagePressTurn.HasAnimatedProperties);
                bar.StartCarrySpin(31);
                Assert.AreEqual(0d, bar.AlbumAngle);
                bar.SongImageSpin.Angle = 27;
                bar.EndLift(coast);
                Assert.AreEqual(0d, bar.AlbumAngle);
                Assert.IsFalse(bar.SongImagePressTurn.HasAnimatedProperties);
            }
        }
        finally { SettingsManager.Current = saved; }
    }

    [STATestMethod]
    public void Bug713_DockedShellRetainsMaterialAndMatchesInkEvenWithRimOff()
    {
        var saved = SettingsManager.Current;
        try
        {
            SettingsManager.Current = new AppSettings();
            var bar = new TaskBarMediaControl();
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal);
            bar.UpdateSongInfo(Track(0xFF285980));
            bar.SetTaskbarCorner(true);
            bar.SetScreenEdges(new(true, false, false, false));
            foreach (var mode in Enum.GetValues<CapsuleBackgroundMode>())
            {
                SettingsManager.Current.TaskbarExperience = TaskbarExperienceSettings.Default with
                {
                    Shape = CapsuleShape.Docked, ShapeRadius = 10, CapsuleBackgroundMode = mode,
                    CapsuleRimLightEnabled = false, InkMode = CapsuleInkMode.Custom, InkHex = "#172B39"
                };
                bar.ApplyTaskbarExperienceSettings();
                bar.ApplyPrimaryLength(334);
                bar.UpdateCapsuleAppearance(false, immediate: true);
                bar.Measure(new Size(400, 48));
                bar.Arrange(new Rect(0, 0, 334, 48));
                bar.UpdateLayout();
                Assert.AreEqual(Visibility.Visible, bar.CapsuleShellHost.Visibility, mode.ToString());
                Assert.AreEqual(Color.FromRgb(23, 43, 57), ((SolidColorBrush)bar.SongTitle.Foreground).Color);
                var outline = bar.CapsuleRimGlow.ShellGeometry;
                Assert.IsTrue(outline.FillContains(new Point(1, 1)));
                Assert.IsFalse(outline.FillContains(new Point(333, 1)));
                Assert.AreEqual(333, outline.Bounds.Width, 0.01);
                bar.SetScreenEdges(new(false, false, true, false));
                Assert.IsFalse(outline.FillContains(new Point(1, 1)));
                Assert.IsTrue(outline.FillContains(new Point(333, 1)));
                bar.SetScreenEdges(new(true, false, false, false));
            }
        }
        finally { SettingsManager.Current = saved; }
    }

    [STATestMethod]
    [DataRow(70)]
    [DataRow(100)]
    [DataRow(125)]
    public void Bug715_VolumeFollowsCornersAndCoverStaysCenteredAcrossDockChanges(int scale)
    {
        var saved = SettingsManager.Current;
        try
        {
            SettingsManager.Current = new AppSettings
            {
                LayoutThicknessScalePercent = scale,
                TaskbarExperience = TaskbarExperienceSettings.Default with
                {
                    Shape = CapsuleShape.Rounded, RoundedCapsuleArtwork = true,
                    LengthMode = TaskbarLengthMode.Fixed, FixedLengthDip = 334
                }
            };
            var bar = new TaskBarMediaControl();
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal);
            bar.UpdateSongInfo(Track(0xFF285980));
            bar.RefreshDesiredSize();
            bar.SetTaskbarCorner(true);
            bar.ApplyPrimaryLength(334);
            bar.UpdateCapsuleAppearance(false, immediate: true);
            bar.Measure(new Size(334, 48));
            bar.Arrange(new Rect(0, 0, 334, 48));
            bar.UpdateLayout();
            var cover = (Border)bar.FindName("SongImageDiscArtwork");
            var clip = (RectangleGeometry)cover.Clip;
            var frame = (Border)bar.FindName("MainBorder");
            var image = cover.Child; // The one-unit artwork border sits outside the visible image.
            var center = image.TranslatePoint(new Point(0, image.RenderSize.Height / 2), frame);
            Assert.AreEqual(frame.ActualHeight / 2, center.Y, 0.5);
            var origin = image.TranslatePoint(new Point(), frame);
            Assert.AreEqual(origin.Y, origin.X, 0.5);
            Assert.AreEqual(frame.ActualHeight, origin.Y * 2 + image.RenderSize.Height, 1);
            if (scale == 100) Assert.AreEqual(frame.CornerRadius.TopLeft - origin.Y, clip.RadiusX, 0.5);
            bar.ShowVolumeWaterFeedback(68, 1, 65);
            try
            {
                var water = (CapsuleVolumeWaterOverlay)bar.FindName("CapsuleVolumeWaterLayer");
                Assert.IsFalse(water.WaterClip!.FillContains(new Point(1, 1)));
                Assert.IsTrue(water.WaterClip.FillContains(new Point(8, 1)));
                SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with
                    { Shape = CapsuleShape.Docked };
                bar.ApplyTaskbarExperienceSettings();
                bar.SetScreenEdges(new(true, false, false, false));
                Assert.IsTrue(water.WaterClip!.FillContains(new Point(1, 1)));
                Assert.IsFalse(water.WaterClip.FillContains(new Point(333, 1)));
                bar.SetScreenEdges(new(false, false, true, false));
                Assert.IsFalse(water.WaterClip.FillContains(new Point(1, 1)));
                Assert.IsTrue(water.WaterClip.FillContains(new Point(333, 1)));
            }
            finally { bar.CapsuleVolumeWaterLayer.Dismiss(true); }
        }
        finally { SettingsManager.Current = saved; }
    }

    [STATestMethod]
    public void Bug713_ChangingOutlineReplacesOldCornersWithoutResizingOrChangingTheHitBox()
    {
        var light = new CapsuleRimLight();
        var box = new Size(320, 36);
        var shell = light.ShellGeometry;
        light.UpdateShellGeometry(box, null);
        Assert.IsFalse(shell.FillContains(new Point(5, 3)));
        light.UpdateShellGeometry(box, new CornerRadius(6));
        Assert.IsTrue(shell.FillContains(new Point(5, 3)));
        Assert.IsFalse(shell.FillContains(new Point(1, 1)));
        light.UpdateShellGeometry(box, new CornerRadius(0));
        Assert.IsTrue(shell.FillContains(new Point(1, 1)));
        Assert.IsTrue(shell.FillContains(new Point(319, 35)));
        light.UpdateShellGeometry(box, null);
        Assert.IsFalse(shell.FillContains(new Point(319, 35)));
        Assert.AreEqual(319d, shell.Bounds.Width, .01);
    }

    [TestMethod]
    public void Bug713_LegacyCornerOverrideMigratesOnceAndDoesNotBlockLaterMaterialChanges()
    {
        var migrated = (TaskbarExperienceSettings.Default with
        {
            TaskbarCornerEnabled = true, HideCornerBackground = true,
            CapsuleBackgroundMode = CapsuleBackgroundMode.AlbumColor
        }).Normalize();
        Assert.AreEqual(CapsuleBackgroundMode.Transparent, migrated.CapsuleBackgroundMode);
        Assert.IsFalse(migrated.CapsuleRimLightEnabled);
        var edited = (migrated with { CapsuleBackgroundMode = CapsuleBackgroundMode.FrostedGlass }).Normalize();
        Assert.AreEqual(CapsuleBackgroundMode.FrostedGlass, edited.CapsuleBackgroundMode);
        var edges = new CapsuleOutline(true, false, false, true);
        var bar = edited with { Shape = CapsuleShape.Docked, ShapeRadius = 24 };
        Assert.AreEqual(new CornerRadius(0, 15, 0, 0), edges.Resolve(bar, 334, 30));
        Assert.AreEqual(new CornerRadius(0, 15, 15, 0), edges.Resolve(bar with { AutoShapeEdges = false }, 334, 30));
    }

    [STATestMethod]
    public void Bug711_LongTitleCanUseEllipsisWhileTheCapsuleStaysCenteredAndFixed()
    {
        var saved = SettingsManager.Current;
        try
        {
            SettingsManager.Current = new AppSettings
            {
                TaskbarExperience = TaskbarExperienceSettings.Default with
                {
                    LengthMode = TaskbarLengthMode.Fixed, FixedLengthDip = 285,
                    ScrollLongTitles = false, MediaTextAlignment = TaskbarMediaTextAlignment.Center
                }
            };
            var bar = new TaskBarMediaControl();
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal, 100, 90);
            bar.UpdateSongInfo(Track(0xFF407080) with { Title = new string('W', 80) });
            bar.ApplyPrimaryLength(285);
            bar.ApplyMarqueeLayout(90);
            var title = (TextBlock)bar.FindName("SongTitle");
            Assert.AreEqual(System.Windows.TextTrimming.CharacterEllipsis, title.TextTrimming);
            Assert.AreEqual(System.Windows.TextAlignment.Center, title.TextAlignment);
            Assert.AreEqual(285d, bar.CurrentLayout!.Canvas.Width);
        }
        finally { SettingsManager.Current = saved; }
    }

    [STATestMethod]
    public void Bug709_RoundedAlbumStaysUprightAndFixedWidthSurvivesTrackChanges()
    {
        var saved = SettingsManager.Current;
        try
        {
            SettingsManager.Current = new AppSettings
            {
                TaskbarExperience = TaskbarExperienceSettings.Default with
                {
                    LengthMode = TaskbarLengthMode.Fixed, FixedLengthDip = 320, RoundedCapsuleArtwork = true
                },
                SpectrumComponent = SpectrumComponentSettings.Default with
                {
                    CustomTaskbarSize = true, BandCount = 10, BarGapDip = 1, ContentHeightDip = 18
                }
            };
            var bar = new TaskBarMediaControl();
            double width = 0;
            bar.DesiredSizeChanged += (_, e) => width = e.Request.Width;
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal);
            var spin = (RotateTransform)bar.FindName("SongImageSpin");
            spin.Angle = 30;
            var cover = (Border)bar.FindName("SongImageDiscArtwork");
            foreach (var title in new[] { "A", new string('W', 80) })
            {
                bar.UpdateSongInfo(Track(0xFF407080) with { Title = title });
                bar.RefreshDesiredSize();
                Assert.AreEqual(320d, width);
                Assert.AreEqual(0d, spin.Angle);
                Assert.IsInstanceOfType<RectangleGeometry>(cover.Clip);
                Assert.AreEqual(29d, bar.TaskbarSpectrum.Width);
            }
            SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with { RoundedCapsuleArtwork = false };
            bar.ApplyTaskbarExperienceSettings();
            Assert.IsInstanceOfType<EllipseGeometry>(cover.Clip);
        }
        finally { SettingsManager.Current = saved; }
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OnlyClearingTheCoverResetsTheRecordAngle(bool disconnect)
    {
        var saved = SettingsManager.Current;
        try
        {
            SettingsManager.Current = new AppSettings();
            var bar = new TaskBarMediaControl();
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal);
            var track = Track(0xFF404040);
            bar.UpdateSongInfo(track);
            var spin = (RotateTransform)bar.FindName("SongImageSpin");
            spin.Angle = 47;
            bar.UpdateSongInfo(track with { IsPlaying = false });
            Assert.AreEqual(47d, spin.Angle);
            bar.UpdateSongInfo(disconnect ? MediaSnapshot.Disconnected : track with { Artwork = null });
            Assert.IsNull(((ImageBrush)bar.FindName("SongImage")).ImageSource);
            Assert.AreEqual(Visibility.Visible, ((VinylPlaceholder)bar.FindName("SongImagePlaceholderEmblem")).Visibility);
            Assert.AreEqual(0d, spin.Angle);
        }
        finally { SettingsManager.Current = saved; }
    }

    [STATestMethod]
    [DataRow(CapsuleBackgroundMode.SolidColor, true)]
    [DataRow(CapsuleBackgroundMode.SolidColor, false)]
    [DataRow(CapsuleBackgroundMode.AlbumColor, true)]
    [DataRow(CapsuleBackgroundMode.AlbumColor, false)]
    public void PreviewRimMatchesTheCapsuleWhenItsSurfaceOpposesTheTaskbar(CapsuleBackgroundMode mode, bool dark)
    {
        var saved = SettingsManager.Current;
        try
        {
            string hex = dark ? "#F2F4F8" : "#181C24";
            SettingsManager.Current = new AppSettings
            {
                TaskbarExperience = TaskbarExperienceSettings.Default with
                {
                    CapsuleBackgroundMode = mode, CapsuleSolidColor = hex,
                    CapsuleSolidOpacityPercent = 86, CapsuleAlbumOpacityPercent = 86
                }
            };
            var track = Track(mode == CapsuleBackgroundMode.SolidColor ? 0 : dark ? 0xFFF2F4F8u : 0xFF181C24u);
            var bar = new TaskBarMediaControl();
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal);
            bar.ApplyAdaptiveForegroundDecision(new PlayerForegroundDecision(dark, false));
            bar.UpdateSongInfo(track);
            bar.ApplyAppearanceSettings();
            bool lightText = mode == CapsuleBackgroundMode.AlbumColor
                ? !CapsuleAlbumPreview.Create(track.Artwork, dark, 86).IsLightSurface
                : CapsuleContrastPolicy.SolidInk(TaskBarMediaControl.ResolveSolidCapsuleStyle(hex, 86, true, false).FillColor,
                    CapsuleContrastPolicy.ReferenceTaskbar(dark), PlayerForegroundMode.Automatic) == Colors.White;
            Assert.AreNotEqual(dark, lightText);
            var frame = new Border();
            DisplayModesPage.ApplyPreviewCover(frame, new VinylPlaceholder(), track.Artwork, lightText, SystemParameters.HighContrast);
            Assert.AreSame(((Border)bar.FindName("SongImageBorder")).BorderBrush, frame.BorderBrush);
        }
        finally { SettingsManager.Current = saved; }
    }

    [TestMethod]
    public void PreviewAppliesTheCoverAfterResolvingBothSurfaceColors()
    {
        // 不在测试进程创建全局 Application。 / Avoid creating a process-wide WPF Application.
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Pages/DisplayModesPage.xaml.cs"));
        int start = source.IndexOf("private void UpdateCapsuleBackgroundPreview(", StringComparison.Ordinal);
        int end = source.IndexOf("PreviewTrackTitle.Foreground = text", start, StringComparison.Ordinal);
        string update = source[start..end];
        int rim = update.IndexOf("ApplyPreviewCover(PreviewCover,", StringComparison.Ordinal);
        int solid = update.IndexOf("case CapsuleBackgroundMode.SolidColor:", StringComparison.Ordinal);
        int album = update.IndexOf("case CapsuleBackgroundMode.AlbumColor:", StringComparison.Ordinal);
        Assert.IsTrue(solid > 0 && album > 0 && rim > update.LastIndexOf("lightText =", StringComparison.Ordinal)
            && rim > Math.Max(solid, album), "The artwork rim must use the final capsule foreground.");
    }

    [STATestMethod]
    public void CapsuleReservesTheReadingColumnForTheSongBeforeTheArtist()
    {
        var saved = SettingsManager.Current;
        try
        {
            SettingsManager.Current = new AppSettings();
            var bar = new TaskBarMediaControl();
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal);
            bar.ApplyPrimaryLength(304);
            var track = Track(0xFF404040) with { Title = "Echo", Artist = "Mira" };
            var title = (TextBlock)bar.FindName("SongTitle");
            bar.UpdateSongInfo(track);
            Assert.AreEqual("Echo · Mira", title.Text);
            bar.UpdateSongInfo(track with { Artist = "The Northern Lights Orchestra" });
            Assert.AreEqual("Echo", title.Text);
            bar.UpdateSongInfo(track);
            Assert.AreEqual("Echo · Mira", title.Text);
        }
        finally { SettingsManager.Current = saved; }
    }
}
