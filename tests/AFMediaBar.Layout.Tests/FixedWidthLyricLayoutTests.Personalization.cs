using System.IO;
using System.Reflection;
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
    internal static RenderTargetBitmap RenderDetail(FrameworkElement visual, double scale, string? capture = null,
        Brush? background = null, Visual? root = null)
    {
        var bounds = new Rect(visual.RenderSize);
        var drawing = new DrawingVisual();
        var content = new VisualBrush(root ?? visual)
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = root is null ? bounds : visual.TransformToAncestor(root).TransformBounds(bounds)
        };
        using (var dc = drawing.RenderOpen())
        {
            if (background is not null) dc.DrawRectangle(background, null, bounds);
            dc.DrawRectangle(content, null, bounds);
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(bounds.Width * scale), (int)Math.Ceiling(bounds.Height * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        try { bitmap.Render(drawing); }
        finally { content.Visual = null; }
        if (capture != null && Environment.GetEnvironmentVariable("MELOS_LAYOUT_CAPTURE") is { Length: > 0 } path)
        {
            Directory.CreateDirectory(path);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(Path.Combine(path, capture + ".png"));
            encoder.Save(output);
        }
        return bitmap;
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bug1425_ContactRimAndMovingLightRespectTheRoundedHitEnvelope(bool dark)
    {
        ConfigureSettings(TaskbarLengthMode.Fixed, 356, LyricsTextAlignment.Left, TaskbarMediaTextAlignment.Left, false, false);
        SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with
        {
            CapsuleRimLightEnabled = true, CapsuleBackgroundMode = CapsuleBackgroundMode.FrostedGlass
        };
        WithHostedControl(356, (bar, host) =>
        {
            bar.ApplyAdaptiveForegroundDecision(new PlayerForegroundDecision(dark, false));
            bar.UpdateSongInfo(CreateSnapshot("Raindrops", "Artist", null, 9, 180, true, DateTimeOffset.UtcNow));
            var rim = GetElement<CapsuleRimLight>(bar, "CapsuleRimGlow");
            var light = GetElement<Grid>(bar, "CapsuleRimBreathHost");
            var contact = GetElement<Canvas>(bar, "ContactLight");
            var wire = GetElement<Grid>(bar, "CapsuleWireframeHost");
            Assert.IsNull(rim.Clip, "An undocked capsule keeps the space allocated for an outside halo.");
            foreach (int width in new[] { 356, 28, 97 })
            {
                bar.ApplyPrimaryLength(width);
                host.UpdateLayout();
                bar.SetExteriorPaintBounds(new Rect(rim.RenderSize));
                Assert.AreSame(rim.ShellGeometry, contact.Clip);
                Assert.AreSame(rim.ShellGeometry, rim.Clip);
                Assert.AreSame(rim.ShellGeometry, wire.Clip);
                Assert.AreEqual(rim.ActualWidth - 1, rim.ShellGeometry.Bounds.Width, .1);
                Assert.AreEqual(rim.ActualHeight - 1, rim.ShellGeometry.Bounds.Height, .1);
                rim.SetAccentColor(dark ? Colors.CornflowerBlue : Colors.MidnightBlue, animate: false);
                rim.SetPhraseLight(vocal: true, elapsed: .45, beat: .7);
                rim.AdvanceOrbit(.18, .6);
                // Freeze a peak contact frame so a missing clip is detectable on slow hosts too.
                var mist = GetElement<System.Windows.Shapes.Path>(bar, "ContactMist");
                mist.Stroke = dark ? Brushes.AliceBlue : Brushes.MidnightBlue;
                mist.Opacity = .48;
                host.UpdateLayout();
                foreach (double scale in new[] { 1d, 1.25, 1.5, 2 })
                {
                    var bmp = RenderDetail(light, scale, scale == 2 ? $"Light-{width}-{dark}" : null);
                    var origin = contact.TranslatePoint(default, light);
                    var bytes = new byte[bmp.PixelWidth * bmp.PixelHeight * 4];
                    bmp.CopyPixels(bytes, bmp.PixelWidth * 4, 0);
                    int inside = 0;
                    for (int y = 0; y < bmp.PixelHeight; y++)
                    for (int x = 0; x < bmp.PixelWidth; x++)
                    {
                        if (bytes[(y * bmp.PixelWidth + x) * 4 + 3] < 5) continue;
                        double px = (x + .5) / scale - origin.X, py = (y + .5) / scale - origin.Y;
                        var rect = rim.ShellGeometry.Bounds;
                        double r = Math.Min(rect.Width, rect.Height) / 2;
                        double dx = Math.Max(0, Math.Abs(px - rect.Left - rect.Width / 2) - rect.Width / 2 + r);
                        double dy = Math.Max(0, Math.Abs(py - rect.Top - rect.Height / 2) - rect.Height / 2 + r);
                        Assert.IsTrue(Math.Sqrt(dx * dx + dy * dy) <= r + 1 / scale, $"Contact outside shell {x},{y} at {scale}x. local={px}/{py}, origin={origin}, shell={rect}, r={r}, alpha={bytes[(y * bmp.PixelWidth + x) * 4 + 3]}");
                        inside++;
                    }
                    Assert.IsTrue(inside > 8, "The contact light should remain visible just inside the edge.");
                    if (scale == 2) RenderDetail(light, scale, $"Rim-{width}-{dark}", dark ? Brushes.Black : Brushes.WhiteSmoke);
                }
            }
            bar.SetExteriorPaintBounds(Rect.Empty);
            Assert.IsNull(rim.Clip);
            Assert.IsNull(wire.Clip);
        }, autoApplyDesiredSize: false);
    }

    [STATestMethod]
    [DataRow(60, true)]
    [DataRow(60, false)]
    [DataRow(100, true)]
    [DataRow(100, false)]
    [DataRow(120, true)]
    [DataRow(120, false)]
    public void CapsuleArrangement_HeartLyricsAndCoverUseTheirOwnSlots(int scale, bool dark)
    {
        TaskbarRestComponent[] order = [TaskbarRestComponent.Favorite, TaskbarRestComponent.MediaText, TaskbarRestComponent.Artwork];
        ConfigureSettings(TaskbarLengthMode.Fixed, 445, LyricsTextAlignment.Right, TaskbarMediaTextAlignment.Left,
            false, false, order);
        SettingsManager.Current.QQMusicFavorite = new(true, null);
        SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with
        {
            TaskbarCornerEnabled = true, FavoriteVisible = true, CapsuleArtworkStatic = true, CapsuleLyricsItalic = true,
            CapsuleArtworkScalePercent = scale, HoverLayerEnabled = true, RestProgressVisible = true
        };
        WithHostedControl(445, (bar, host) =>
        {
            var art = new DrawingImage(new GeometryDrawing(
                new LinearGradientBrush(Colors.DodgerBlue, Colors.MistyRose, 42), null, new RectangleGeometry(new Rect(0, 0, 72, 72))));
            art.Freeze();
            var lyrics = CreateLyrics(new LyricLine(0, 40, dark ? "安静的窗台落满阳光" : "An open window on a quiet evening"));
            bar.ApplyAdaptiveForegroundDecision(new PlayerForegroundDecision(dark, false));
            bar.UpdateSongInfo(CreateSnapshot("At home", "Artist", lyrics, 10, 40, true, DateTimeOffset.UtcNow) with { Artwork = art, CanSeek = true });
            bar.ApplyFavoriteState(new(QQMusicFavoritePhase.Ready, Liked: true));
            var slot = AFMediaBar.Views.Windows.TaskbarWindow.ResolveCornerRange(new(12, 890), 2, bar.CornerMinimumPrimaryLength(48), out bool corner);
            Assert.IsTrue(corner);
            bar.SetTaskbarCorner(corner);
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal, 100, 100);
            bar.ApplyPrimaryLength(slot.Length / 2d);
            host.UpdateLayout();
            var preview = CapsulePreviewLayout.Create(SettingsManager.Current, false, 445);
            CollectionAssert.AreEqual(order, preview.Parts.ToArray());
            var shell = bar.MainBorder;
            Rect Bounds(FrameworkElement element) => element.TransformToAncestor(shell).TransformBounds(new Rect(element.RenderSize));
            var artRect = Bounds(bar.SongImageBorder);
            var lyricRect = Bounds(bar.SongLyricsContainer);
            var heartRect = Bounds(bar.TaskbarFavoriteHoverSurface);
            var railRect = Bounds(bar.TaskbarRestProgressHitRail);
            Assert.AreEqual(445, shell.ActualWidth, 1);
            Assert.AreEqual(TaskbarRestMetrics.ResolveTaskbarDiscSize(shell.Height, scale), artRect.Width, 1);
            Assert.IsTrue(heartRect.Width > 0 && heartRect.Right < lyricRect.Left && lyricRect.Right < artRect.Left,
                $"The slots must remain distinct. Heart {heartRect}, text {lyricRect}, cover {artRect}.");
            Assert.IsTrue(artRect.Right <= shell.ActualWidth && artRect.Right >= shell.ActualWidth - 18);
            Assert.IsTrue(railRect.Width > 0 && railRect.Left >= heartRect.Right && railRect.Right <= artRect.Left,
                $"Progress {railRect} must stay off the heart and cover.");
            Assert.AreEqual(TextAlignment.Right, bar.SongLyrics.TextAlignment);
            Assert.AreEqual(FontStyles.Italic, bar.SongLyrics.FontStyle);
            Assert.AreEqual(bar.HoverRevealHost.Margin.Left, Canvas.GetLeft(bar.SongInfoStackPanel), 2);
            Assert.AreEqual(bar.TaskbarHoverLayer.Width, bar.SongInfoStackPanel.Width, 2);
            var spin = typeof(TaskBarMediaControl).GetField("_artworkSpinActive", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Assert.AreEqual(false, spin.GetValue(bar));
            bar.SongInfoStackPanel.BeginAnimation(UIElement.OpacityProperty, null);
            bar.SongInfoStackPanel.Opacity = 1;
            host.UpdateLayout();
            RenderDetail(shell, 2, $"Arrangement-{dark}-{scale}", new SolidColorBrush(dark ? Color.FromRgb(28,29,32) : Color.FromRgb(244,245,246)), bar);
            SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with
            {
                CapsuleArtworkStatic = false, CapsuleLyricsItalic = false,
                RestComponentOrder = [TaskbarRestComponent.MediaText, TaskbarRestComponent.Artwork, TaskbarRestComponent.Favorite]
            };
            bar.ApplyTaskbarExperienceSettings();
            host.UpdateLayout();
            Assert.AreEqual(FontStyles.Normal, bar.SongLyrics.FontStyle);
            Assert.IsTrue(Bounds(bar.TaskbarRestProgressHitRail).Right <= Bounds(bar.SongImageBorder).Left);
            Assert.IsTrue(Bounds(bar.SongImageBorder).Right < Bounds(bar.TaskbarFavoriteHoverSurface).Left);
            if (MotionPolicy.ResolveCurrent().UseContinuousMotion)
                Assert.AreEqual(true, spin.GetValue(bar));
            bar.SongImageSpin.Angle = 35;
            SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with { CapsuleArtworkStatic = true };
            bar.ApplyTaskbarExperienceSettings();
            Assert.AreEqual(0d, bar.SongImageSpin.Angle);
            Assert.AreEqual(false, spin.GetValue(bar));
        }, autoApplyDesiredSize: false);
    }
}
