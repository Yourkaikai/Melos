using System.Windows;
using System.Windows.Controls;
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

/// <summary>验证封面边距、旋转与各层轮廓。 / Cover insets, rotation and shared shell geometry.</summary>
[TestClass, DoNotParallelize]
public sealed class CapsuleShapeTests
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
    [DataRow(true, false)]
    [DataRow(false, true)]
    public void Issue44_StillCoverCannotAccumulatePressOrCarryRotation(bool square, bool still)
    {
        var saved = SettingsManager.Current;
        try
        {
            SettingsManager.Current = new AppSettings
            {
                TaskbarExperience = TaskbarExperienceSettings.Default with { RoundedCapsuleArtwork = square, CapsuleArtworkStatic = still }
            };
            var bar = new TaskBarMediaControl();
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal);
            bar.UpdateSongInfo(Track(0xFF285980) with { SourceId = "cloudmusic" });
            for (int i = 0; i < 40; i++)
            {
                bar.PressToLift(new ScaleTransform(), 0.5);
                Assert.IsFalse(bar.SongImagePressTurn.HasAnimatedProperties);
                bar.StartCarrySpin(31);
                Assert.AreEqual(0d, bar.AlbumAngle);
                bar.SongImageSpin.Angle = 27;
                bar.EndLift(i % 2 == 0);
                Assert.AreEqual(0d, bar.AlbumAngle);
                Assert.IsFalse(bar.SongImagePressTurn.HasAnimatedProperties);
            }
        }
        finally { SettingsManager.Current = saved; }
    }

    [STATestMethod]
    public void Issue44_DockedShellRetainsMaterialAndMatchesInkEvenWithRimOff()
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
                    ShowCornerBackground = true, Shape = CapsuleShape.Docked, ShapeRadius = 10, CapsuleBackgroundMode = mode,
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
    public void Issue44_VolumeFollowsCornersAndCoverStaysCenteredAcrossDockChanges(int scale)
    {
        var saved = SettingsManager.Current;
        try
        {
            SettingsManager.Current = new AppSettings
            {
                LayoutThicknessScalePercent = scale,
                TaskbarExperience = TaskbarExperienceSettings.Default with
                {
                    ShowCornerBackground = true, Shape = CapsuleShape.Rounded, RoundedCapsuleArtwork = true,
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
    public void Issue44_ChangingOutlineReplacesOldCornersWithoutResizingOrChangingTheHitBox()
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

    [STATestMethod]
    public void Issue44_LongTitleCanUseEllipsisWhileTheCapsuleStaysCenteredAndFixed()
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
    public void Issue44_RoundedAlbumStaysUprightAndFixedWidthSurvivesTrackChanges()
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
    public void Issue44_LateCoverAndLiveManualInkChangesUpdateAllLayers()
    {
        var saved = SettingsManager.Current;
        try
        {
            SettingsManager.Current = new AppSettings
            {
                TaskbarExperience = TaskbarExperienceSettings.Default with
                {
                    CapsuleBackgroundMode = CapsuleBackgroundMode.AlbumColor,
                    Shape = CapsuleShape.Rounded, RoundedCapsuleArtwork = true, InkMode = CapsuleInkMode.Light
                }
            };
            var bar = new TaskBarMediaControl();
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal);
            var track = Track(0xFFEAB337);
            bar.UpdateSongInfo(track with { Artwork = null });
            Assert.IsInstanceOfType<EllipseGeometry>(bar.SongImageDiscArtwork.Clip);
            bar.UpdateSongInfo(track);
            Assert.IsInstanceOfType<RectangleGeometry>(bar.SongImageDiscArtwork.Clip);
            foreach (var (ink, color) in new[]
            {
                (CapsuleInkMode.Dark, CapsuleContrastPolicy.DarkText), (CapsuleInkMode.Light, Colors.White),
                (CapsuleInkMode.Custom, Color.FromRgb(25, 32, 45))
            })
            {
                SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with
                {
                    InkMode = ink, InkHex = "#19202D"
                };
                bar.ApplyTaskbarExperienceSettings();
                Assert.AreEqual(color, ((SolidColorBrush)bar.SongTitle.Foreground).Color);
                Assert.IsNull(bar.CapsuleGlyphInk.AlbumField);
                Assert.AreEqual("Manual", bar.CurrentInk?.Basis);
                Assert.AreEqual(color, bar.CurrentInk?.Color);
            }
            bar.UpdateSongInfo(MediaSnapshot.Disconnected);
            Assert.IsInstanceOfType<EllipseGeometry>(bar.SongImageDiscArtwork.Clip);
        }
        finally { SettingsManager.Current = saved; }
    }

    [TestMethod]
    public void Issue44_RadiusCannotExceedHalfTheShortEdge()
    {
        var bar = TaskbarExperienceSettings.Default with { Shape = CapsuleShape.Docked, ShapeRadius = 24 };
        Assert.AreEqual(new CornerRadius(0, 9, 0, 0), new CapsuleOutline(true, false, false, true).Resolve(bar, 18, 34));
        Assert.AreEqual(new CornerRadius(0, 9, 9, 0), new CapsuleOutline(false, false, true, false).Resolve(
            bar with { AutoShapeEdges = false }, 18, 34));
        Assert.AreEqual(new CornerRadius(0), default(CapsuleOutline).Resolve(bar with { Shape = CapsuleShape.Square }, 36, 48));
        Assert.AreEqual(8d, (bar with { ShapeRadius = double.NaN }).Normalize().ShapeRadius);
        Assert.AreEqual(24d, (bar with { ShapeRadius = 200 }).Normalize().ShapeRadius);
        Assert.AreEqual(CapsuleShape.Pill, (bar with { Shape = (CapsuleShape)500 }).Normalize().Shape);
        Assert.AreEqual(CapsuleInkMode.Inherit, (bar with { InkMode = (CapsuleInkMode)500 }).Normalize().InkMode);
        Assert.AreEqual("#1C1C1C", (bar with { InkHex = "bad value" }).Normalize().InkHex);
    }
}
