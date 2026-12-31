using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

public sealed partial class FixedWidthLyricLayoutTests
{
    [STATestMethod]
    [DataRow(70, 120, false, false)]
    [DataRow(100, 100, false, true)]
    [DataRow(125, 60, false, true)]
    [DataRow(70, 60, true, true)]
    [DataRow(100, 120, true, false)]
    [DataRow(125, 100, true, true)]
    public void Issue44_SquareArtworkAndCustomSpectrumStayInsideTheMeasuredEdge(int thickness, int scale, bool right, bool material)
    {
        TaskbarRestComponent[] parts = right ?
            [TaskbarRestComponent.Spectrum, TaskbarRestComponent.MediaText, TaskbarRestComponent.Artwork] :
            [TaskbarRestComponent.Artwork, TaskbarRestComponent.MediaText, TaskbarRestComponent.Spectrum];
        ConfigureSettings(TaskbarLengthMode.Fixed, 334, LyricsTextAlignment.Left, TaskbarMediaTextAlignment.Center, true, false, parts);
        var settings = SettingsManager.Current;
        settings.TaskbarExperience = settings.TaskbarExperience with
        {
            TaskbarCornerEnabled = true, ShowCornerBackground = material, FillCornerHeight = false,
            RoundedCapsuleArtwork = true, Shape = CapsuleShape.Docked, ShapeRadius = 8, CapsuleArtworkScalePercent = scale,
            InkMode = CapsuleInkMode.Custom, InkHex = "#F9FAFB", CapsuleBackgroundMode = CapsuleBackgroundMode.SolidColor,
            CapsuleSolidColor = "#181C24", CapsuleSolidOpacityPercent = 95, ScrollLongTitles = false
        };
        settings.SpectrumComponent = SpectrumComponentSettings.Default with
        {
            CustomTaskbarSize = true, BandCount = 12, BarGapDip = 3, ContentHeightDip = 34
        };
        settings.LayoutThicknessScalePercent = thickness;
        WithHostedControl(334, (bar, host) =>
        {
            var art = new DrawingImage(new GeometryDrawing(new LinearGradientBrush(Colors.DodgerBlue, Colors.MistyRose, 42),
                null, new RectangleGeometry(new Rect(0, 0, 72, 72))));
            art.Freeze();
            bar.UpdateSongInfo(CreateSnapshot(right ? "Quiet Evening" : "蓝色夜晚", right ? "Artist" : "演唱者", null, 20, 85, true,
                DateTimeOffset.UtcNow) with { Artwork = art, CanSeek = true });
            bar.SetTaskbarCorner(true);
            bar.SetScreenEdges(new(!right, false, right, false));
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal, 100, thickness);
            bar.ApplyTaskbarExperienceSettings();
            bar.RefreshDesiredSize();
            bar.ApplyPrimaryLength(334);
            bar.UpdateCapsuleAppearance(false, immediate: true);
            bar.SongInfoStackPanel.BeginAnimation(UIElement.OpacityProperty, null);
            bar.SongInfoStackPanel.Opacity = 1;
            host.UpdateLayout();

            var shell = bar.MainBorder;
            Rect Bounds(FrameworkElement element) => element.TransformToAncestor(shell).TransformBounds(new Rect(element.RenderSize));
            Rect cover = Bounds(bar.SongImageBorder);
            Rect text = Bounds(bar.SongInfoStackPanel);
            Rect spectrum = Bounds(bar.TaskbarSpectrum);
            Assert.AreEqual(material ? 1d : 0, shell.BorderThickness.Left);
            Assert.AreEqual(cover.Top, shell.ActualHeight - cover.Bottom, 1);
            Assert.AreEqual(cover.Top, right ? shell.ActualWidth - cover.Right : cover.Left, 1,
                $"Unbalanced cover {cover} in {shell.RenderSize}");
            Assert.AreEqual(bar.MinimumPrimaryLength, bar.CornerMinimumPrimaryLength(48), 1);
            Assert.AreEqual(CapsulePreviewLayout.MinimumPlayingWidth(settings), bar.MinimumPrimaryLength, 1);
            Assert.AreEqual(12 * 2 + 11 * 3d, bar.TaskbarSpectrum.Width);
            Assert.IsTrue(spectrum.Top >= -0.5 && spectrum.Bottom <= shell.ActualHeight + 0.5,
                $"Spectrum {spectrum} lies outside {shell.RenderSize}");
            Assert.IsFalse(cover.IntersectsWith(text) || spectrum.IntersectsWith(text));
            Assert.AreEqual(Color.FromRgb(249, 250, 251), ((SolidColorBrush)bar.SongTitle.Foreground).Color);
            Assert.IsNull(bar.CapsuleGlyphInk.AlbumField);
            var backdrop = new SolidColorBrush(Color.FromRgb(36, 39, 45));
            var name = $"{thickness}-{scale}-{(right ? "right" : "left")}";
            RenderDetail(shell, 2, "Shape-" + name, backdrop, bar);
            if (!material) return;
            bar.ShowVolumeWaterFeedback(68, 1, 65);
            try
            {
                for (int frame = 0; frame < 20; frame++) bar.CapsuleVolumeWaterLayer.StepForPreview(1d / 60);
                host.UpdateLayout();
                Assert.AreSame(bar.CapsuleRimGlow.ShellGeometry, bar.CapsuleVolumeWaterLayer.WaterClip);
                RenderDetail(shell, 2, "Water-" + name, backdrop, bar);
                bar.SetScreenEdges(new(right, false, !right, false));
                var live = bar.CapsuleVolumeWaterLayer.WaterClip!;
                Assert.AreEqual(right, live.FillContains(new Point(1, 1)));
                Assert.AreEqual(!right, live.FillContains(new Point(333, 1)));
                host.UpdateLayout();
                RenderDetail(shell, 2, "Switched-" + name, backdrop, bar);
            }
            finally { bar.CapsuleVolumeWaterLayer.Dismiss(true); }
        });
    }
}
