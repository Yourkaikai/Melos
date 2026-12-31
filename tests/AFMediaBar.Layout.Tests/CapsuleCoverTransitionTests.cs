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
    [DataRow(false)]
    [DataRow(true)]
    public void Bug1427_ExplicitArtworkTintTracksTheLiveCoverEvenWithAFixedAccent(bool fixedPanelColor)
    {
        var saved = SettingsManager.Current;
        try
        {
            var settings = new AppSettings();
            settings.Appearance = settings.Appearance with { AccentColorMode = AccentColorMode.Custom };
            settings.TaskbarExperience = settings.TaskbarExperience with { CapsuleBackgroundMode = CapsuleBackgroundMode.AlbumColor };
            if (fixedPanelColor)
                settings.FullPanelPresentation = settings.FullPanelPresentation with
                {
                    VisualTheme = PlayerVisualTheme.Aurora,
                    AuroraMaterial = GradFlowMaterialSettings.Aurora with { FollowArtwork = false }
                };
            SettingsManager.Current = settings;
            var bar = new TaskBarMediaControl();
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal);
            bar.ApplyAdaptiveForegroundDecision(new PlayerForegroundDecision(true, false));
            var field = typeof(TaskBarMediaControl).GetField("_capsuleField",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var song = Track(0xFFE42732) with { SourceId = "QQMusic.exe", Title = "Red" };
            bar.UpdateSongInfo(song);
            if (SystemParameters.HighContrast)
            {
                Assert.IsNull(field.GetValue(bar));
                return;
            }
            Color ColorAtCover() => ((PanelColorFieldPolicy.ColorFieldPalette)field.GetValue(bar)!).FieldStart;
            var red = ColorAtCover();
            Assert.IsTrue(red.R > red.B);
            var blue = Track(0xFF1843F5) with { SourceId = song.SourceId, Title = "Blue" };
            bar.UpdateSongInfo(blue with { Artwork = null });
            Assert.IsNull(field.GetValue(bar));
            bar.UpdateSongInfo(blue);
            var updated = ColorAtCover();
            Assert.IsTrue(updated.B > updated.R);
            var preview = CapsuleAlbumPreview.Create(blue.Artwork, true, settings.TaskbarExperience.CapsuleAlbumOpacityPercent);
            Assert.AreEqual(updated, ((RadialGradientBrush)preview.Backdrop).GradientStops[0].Color);
            bar.SetTaskbarCorner(true);
            Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)bar.FindName("CapsuleShellHost")).Visibility);
            bar.UpdateSongInfo(song);
            bar.SetTaskbarCorner(false);
            Assert.AreEqual(red, ColorAtCover());
            Assert.AreEqual(CapsuleBackgroundMode.AlbumColor, SettingsManager.Current.TaskbarExperience.CapsuleBackgroundMode);
        }
        finally { SettingsManager.Current = saved; }
    }

    [STATestMethod]
    public void Bug1426_RefittingIdleCornerThicknessDoesNotCenterTheDiscInThePresetCanvas()
    {
        var saved = SettingsManager.Current;
        try
        {
            SettingsManager.Current = new AppSettings();
            var bar = new TaskBarMediaControl();
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal, 100, 100);
            bar.UpdateSongInfo(MediaSnapshot.Disconnected);
            bar.ApplyPrimaryLength(54);
            foreach (bool corner in new[] { true, false, true })
            {
                bar.SetTaskbarCorner(corner);
                bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal, 100, corner ? 125 : 100);
                Assert.AreEqual(54, bar.CurrentLayout!.Canvas.Width, 0.001);
            }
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
