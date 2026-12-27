using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;
using AFMediaBar.ViewModels.Windows;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

// Exercise the actual Dispatcher paths without constructing a Shell icon or installing WH_MOUSE_LL.
[TestClass, DoNotParallelize]
public sealed class TrayInteractionBoundsTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static T Detached<T>() where T : class => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    [TestMethod]
    public void Bug506_HoverDoesNotReplacePendingAudioReadsAtPointerPollRate()
    {
        Assert.IsFalse(AudioControlViewModel.ShouldRefreshTrayValue(false, false, true, true));
        Assert.IsFalse(AudioControlViewModel.ShouldRefreshTrayValue(false, false, false, false));
        Assert.IsFalse(AudioControlViewModel.ShouldRefreshTrayValue(false, true, false, true));
        Assert.IsTrue(AudioControlViewModel.ShouldRefreshTrayValue(false, false, false, true));
        Assert.IsTrue(AudioControlViewModel.ShouldRefreshTrayValue(true, true, true, false));
    }

    [STATestMethod]
    public void Bug512_TrackPreviewReservesTheVolumeReadoutAndClearsItOnGestureChange()
    {
        var before = Translations.ActiveLanguage;
        try
        {
            foreach (var lang in Enum.GetValues<LocalizationLanguage>())
            {
                Translations.SetActiveLanguage(lang);
                VerifyVolumePreview();
            }
        }
        finally { Translations.SetActiveLanguage(before); }
    }

    private static void VerifyVolumePreview()
    {
        var shell = Detached<ShellTrayIconService>();
        var card = new TrayPreviewContent();
        var song = MediaSnapshot.Disconnected with { IsConnected = true, IsPlaying = true, Title = "洗澡时唱的歌", Artist = "莫文蔚" };
        var tip = "普通滚轮：调节当前媒体音量（当前：播放列表 30% - " + new string('X', 80) + " 100%）";
        foreach (var modifier in new InteractionModifier?[] { null, InteractionModifier.Shift,
                     InteractionModifier.LeftMouseButton, InteractionModifier.RightMouseButton })
        {
            shell.UpdateTooltip(tip, new PreviewVolume(100, Modifier: modifier));
            card.Update(song, shell.AudioHint, shell.AudioLevel);
            card.Measure(new System.Windows.Size(card.Width, card.Height));
            card.Arrange(new System.Windows.Rect(0, 0, card.Width, card.Height));
            card.UpdateLayout();
            Assert.AreEqual("100%", card.Level.Text);
            Assert.AreEqual(100d, card.Filled.Width.Value);
            Assert.AreEqual(System.Windows.Visibility.Collapsed, card.Hint.Visibility);
            Assert.IsTrue(card.Meter.ActualWidth > 18);
            Assert.IsTrue(card.Level.TranslatePoint(new System.Windows.Point(card.Level.ActualWidth, card.Level.ActualHeight), card).X < card.Width);
            card.UpdateHint(tip, new PreviewVolume(0));
            Assert.AreEqual("0%", card.Level.Text);
            Assert.AreEqual(0d, card.Filled.Width.Value);
            card.UpdateHint(tip, new PreviewVolume(72, Muted: true));
            Assert.AreNotEqual("72%", card.Level.Text);
            Assert.AreEqual(0d, card.Filled.Width.Value);
            card.UpdateHint(tip, new PreviewVolume(null));
            Assert.AreEqual(System.Windows.Visibility.Collapsed, card.Meter.Visibility);
            Assert.AreEqual(System.Windows.Visibility.Collapsed, card.Level.Visibility);
        }
        shell.UpdateTooltip("输出设备");
        Assert.IsNull(shell.AudioLevel);
        card.Update(song with { IsPlaying = false }, shell.AudioHint, shell.AudioLevel);
        Assert.AreEqual(System.Windows.Visibility.Collapsed, card.VolumeRow.Visibility);
        Assert.AreEqual(System.Windows.Visibility.Visible, card.Paused.Visibility);
        card.UpdateHint(null);
        Assert.AreEqual(System.Windows.Visibility.Collapsed, card.Footer.Visibility);
    }

    [STATestMethod]
    public void PreviewNeverScalesOrStartsAtFullBrightnessBeforeItsFirstFrame()
    {
        var card = new TrayPreviewContent { Opacity = 0 };
        card.Reveal();
        bool animated = SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast &&
            MotionPolicy.ResolveCurrent().UseDecorativeEffects;
        Assert.AreEqual(animated ? 0d : 1d, card.Opacity);
        Assert.AreEqual(animated ? 0d : 1d, card.Caption.Opacity);
        Assert.IsTrue(card.RenderTransform.Value.IsIdentity);
    }

    [STATestMethod]
    public void WheelFeedbackIsTransientAndIndependentOfTooltipReadsAndPlaybackTicks()
    {
        var shell = Detached<ShellTrayIconService>();
        var card = new TrayPreviewContent();
        var song = MediaSnapshot.Disconnected with { Title = "海上月光", Artist = "Melos" };
        card.UpdateSong(song);
        int notifications = 0;
        shell.WheelFeedbackChanged += () => { notifications++; card.ShowFeedback(shell.WheelFeedback); };
        var level = new PreviewVolume(100);
        shell.UpdateTooltip("100%", level);
        Assert.AreEqual(0, notifications);
        Assert.AreEqual(Visibility.Visible, card.ArtistSlot.Visibility);
        shell.UpdateTooltip("100%", level, wheelFeedback: true);
        shell.UpdateTooltip("100%", level, wheelFeedback: true);
        Assert.AreEqual(2, notifications);
        Assert.AreEqual("100%", card.Level.Text);
        Assert.AreEqual(Visibility.Hidden, card.ArtistSlot.Visibility);
        card.UpdateSong(song with { Artist = "告五人" });
        Assert.AreEqual(Visibility.Visible, card.VolumeRow.Visibility);
        card.ShowFeedback(shell.WheelFeedback with { Until = Environment.TickCount64 - 1 });
        Assert.AreEqual(Visibility.Collapsed, card.Footer.Visibility);
        Assert.AreEqual(Visibility.Visible, card.ArtistSlot.Visibility);
        Assert.AreEqual("告五人", card.Artist.Text);
        shell.UpdateTooltip("耳机", null, wheelFeedback: true);
        Assert.AreEqual("耳机", card.Hint.Text);
        shell.ClearWheelFeedback();
        Assert.AreEqual(Visibility.Collapsed, card.Footer.Visibility);
    }

    [STATestMethod]
    public void Bug590_VolumeChangesKeepTheSameRailAndUseRealRoundedWidths()
    {
        var preview = new TrayPreviewContent();
        var song = MediaSnapshot.Disconnected with { IsConnected = true, Title = "法兰西多士", Artist = "告五人" };
        void Draw(PreviewVolume level)
        {
            preview.Update(song, null, level);
            preview.Measure(new Size(preview.Width, preview.Height));
            preview.Arrange(new Rect(0, 0, preview.Width, preview.Height));
            preview.UpdateLayout();
        }

        Draw(new PreviewVolume(100));
        double width = preview.Meter.ActualWidth;
        double right = preview.Level.TranslatePoint(new Point(preview.Level.ActualWidth, 0), preview).X;
        Assert.IsTrue(width > 110);
        foreach (int value in new[] { 0, 1, 8, 49, 50, 99, 100 })
        {
            Draw(new PreviewVolume(value));
            Assert.AreEqual(Visibility.Collapsed, preview.Gesture.Visibility);
            Assert.AreEqual(width, preview.Meter.ActualWidth, .01);
            Assert.AreEqual(right, preview.Level.TranslatePoint(new Point(preview.Level.ActualWidth, 0), preview).X, .01);
            Assert.AreEqual(width * value / 100, preview.VolumeInk.ActualWidth, 1.1);
            Assert.IsTrue(preview.VolumeInk.RenderTransform.Value.IsIdentity);
            Assert.AreEqual(value == 0, preview.Silent.Visibility == Visibility.Visible);
            Assert.AreEqual(value >= 50, preview.Loud.Visibility == Visibility.Visible);
        }
        Draw(new PreviewVolume(84, Muted: true));
        Assert.AreEqual(0d, preview.VolumeInk.ActualWidth);
        Assert.AreEqual(Visibility.Collapsed, preview.Loud.Visibility);
        Draw(new PreviewVolume(null));
        Assert.AreEqual(Visibility.Visible, preview.Gesture.Visibility);
        Draw(new PreviewVolume(75, Modifier: InteractionModifier.Shift));
        Assert.AreEqual(Visibility.Visible, preview.Gesture.Visibility);
        Assert.IsTrue(preview.Meter.ActualWidth < width);
    }

    [STATestMethod]
    public void CapsuleHintsFitBothTitleLinesInEveryLanguage()
    {
        var before = Translations.ActiveLanguage;
        try
        {
            var card = new TrayPreviewContent();
            var song = MediaSnapshot.Disconnected with
            {
                IsConnected = true, Title = "Sweeter Than Fiction (From One Chance)", Artist = "Taylor Swift"
            };
            foreach (var language in Enum.GetValues<LocalizationLanguage>())
            foreach (var key in new[] { "DesktopCard.Pull.Hint", "DesktopCard.Pull.Ready" })
            {
                Translations.SetActiveLanguage(language);
                card.Update(song, Translations.Get(key), pullHint: true);
                card.Measure(new Size(card.Width, card.Height));
                card.Arrange(new Rect(0, 0, card.Width, card.Height));
                card.UpdateLayout();
                var hint = card.Hint;
                var line = new FormattedText(hint.Text, Translations.ActiveCulture, hint.FlowDirection,
                    new Typeface(hint.FontFamily, hint.FontStyle, hint.FontWeight, hint.FontStretch),
                    hint.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(hint).PixelsPerDip);
                Assert.IsTrue(line.Width <= ((Grid)hint.Parent).ActualWidth, $"{language} {key}");
                Assert.IsNull(((Grid)hint.Parent).OpacityMask);
                var bottom = card.Footer.TranslatePoint(new Point(0, card.Footer.ActualHeight), card.Plate).Y;
                Assert.IsTrue(bottom <= card.Plate.ActualHeight - 5, $"{language} {key}");
            }
        }
        finally { Translations.SetActiveLanguage(before); }
    }

    [STATestMethod]
    public void Bug588_PreviewKeepsTheSleeveAndFeedbackSeparateFromLongTitles()
    {
        var art = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new[] { -1 }, 4);
        var song = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = true, Artwork = art, Artist = "Taylor Swift",
            Title = "Sweeter Than Fiction (From One Chance)"
        };
        var card = new TrayPreviewContent();
        void Layout()
        {
            card.Measure(new Size(card.Width, card.Height));
            card.Arrange(new Rect(0, 0, card.Width, card.Height));
            card.UpdateLayout();
        }
        Rect Bounds(FrameworkElement element) => new(element.TranslatePoint(new Point(), card), element.RenderSize);
        card.Update(song, Translations.Get("DesktopCard.Pull.Hint"), pullHint: true);
        Layout();
        Assert.AreEqual(Visibility.Visible, card.Lift.Visibility);
        Assert.AreEqual(Visibility.Visible, card.Record.Visibility);
        Assert.AreEqual(Visibility.Collapsed, card.Fallback.Visibility);
        Assert.IsTrue(card.Disc.IsPlaying);
        Assert.IsTrue(Bounds(card.Record).Contains(Bounds(card.Status)));
        Assert.IsTrue(Bounds(card.Record).Right < Bounds(card.Track).Left);
        Assert.AreEqual(TextWrapping.Wrap, card.Track.TextWrapping);
        Assert.IsTrue(card.Track.ActualHeight > card.Track.LineHeight * 1.5);
        Assert.IsTrue(Bounds(card.Track).Bottom <= Bounds(card.Artist).Top + 1);
        Assert.AreEqual(Visibility.Hidden, card.ArtistSlot.Visibility);
        Assert.IsTrue(Bounds(card.Track).Bottom < Bounds(card.Footer).Top);
        Assert.IsTrue(Bounds(card.Footer).Bottom < Bounds(card.Plate).Bottom);

        var title = string.Concat(Enumerable.Repeat("Merry Christmas Mr. Lawrence (劳伦斯先生，圣诞快乐) ", 3));
        card.Update(song with { Title = title, IsPlaying = false }, null, new PreviewVolume(100));
        Layout();
        var surface = card.Plate.Background;
        Assert.IsFalse(card.Disc.IsPlaying);
        Assert.AreEqual(Visibility.Collapsed, card.Lift.Visibility);
        Assert.AreEqual("100%", card.Level.Text);
        Assert.IsTrue(((Grid)card.Track.Parent).ClipToBounds);
        if (card.Track.TextTrimming == TextTrimming.None)
        {
            Assert.IsTrue(card.Track.ActualWidth > ((Grid)card.Track.Parent).ActualWidth);
            Assert.IsNull(LayoutInformation.GetLayoutClip(card.Track));
        }
        var reveal = card.Track.RenderTransform;
        card.Update(song with { Title = title, Position = 7 }, null, new PreviewVolume(23));
        Assert.AreSame(surface, card.Plate.Background);
        Assert.AreSame(reveal, card.Track.RenderTransform);
        card.Update(song with { Title = "法兰西多士", Artist = "告五人", Artwork = null }, null);
        Layout();
        Assert.AreEqual(Visibility.Collapsed, card.Record.Visibility);
        Assert.AreEqual(Visibility.Visible, card.Fallback.Visibility);
        Assert.IsTrue(Bounds(card.Fallback).Contains(Bounds(card.Status)));
        Assert.IsNull(((Grid)card.Track.Parent).OpacityMask);
        Assert.IsTrue(card.Track.RenderTransform.Value.IsIdentity);
        Assert.IsTrue(double.IsNaN(card.Track.Width));
        Assert.AreEqual(Visibility.Collapsed, card.Footer.Visibility);
    }

    [STATestMethod]
    public void Bug591_PreviewFeedbackUsesArtistSlotWithoutShiftingTitleOrCaptionEdge()
    {
        var art = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new[] { -1 }, 4);
        var song = MediaSnapshot.Disconnected with { IsConnected = true, Artwork = art, Title = "海上月光", Artist = "Melos" };
        foreach (double scale in new[] { 1, 1.25, 1.5, 1.75, 2 })
        {
            var card = new TrayPreviewContent();
            VisualTreeHelper.SetRootDpi(card, new DpiScale(scale, scale));
            Rect Bounds(FrameworkElement e) => new(e.TranslatePoint(new Point(), card), e.RenderSize);
            Rect Draw(MediaSnapshot current, PreviewVolume? level = null)
            {
                card.Update(current, null);
                var viewport = new Size(card.Width, card.Height);
                card.Measure(viewport);
                card.Arrange(new Rect(viewport));
                card.UpdateLayout();
                Assert.AreEqual(Visibility.Visible, card.ArtistSlot.Visibility);
                Assert.AreEqual(Visibility.Collapsed, card.Footer.Visibility);
                var title = Bounds(card.Track);
                var artist = Bounds(card.ArtistSlot);
                card.UpdateHint("长按拖出", level, pullHint: !level.HasValue);
                var size = new Size(card.Width, card.Height);
                card.Measure(size);
                card.Arrange(new Rect(size));
                card.UpdateLayout();
                Assert.IsTrue(Bounds(card.Track).Top > Bounds(card.Plate).Top);
                Assert.AreEqual(Visibility.Hidden, card.ArtistSlot.Visibility);
                Assert.AreEqual(title, Bounds(card.Track));
                Assert.AreEqual(artist, Bounds(card.Footer));
                Assert.IsTrue(title.Bottom < artist.Top && artist.Bottom < Bounds(card.Plate).Bottom);
                Assert.AreEqual(Bounds(card.Track).Left, Bounds(card.Footer).Left, .01);
                return Bounds(card.Footer);
            }

            var original = Draw(song);
            Assert.AreEqual(25, Bounds(card.Plate).Bottom - original.Bottom, 1.6);
            var longer = song with { Title = "Sweeter Than Fiction (From One Chance)" };
            var wrapped = Draw(longer);
            Assert.AreEqual(original.Left, wrapped.Left, .01);
            Assert.AreEqual(10, wrapped.Top - original.Top, 1);
            Assert.AreEqual(TextWrapping.Wrap, card.Track.TextWrapping);
            Assert.AreEqual(original, Draw(song with { Artwork = null }, new PreviewVolume(48)));
            var bare = Bounds(card.Fallback);
            Assert.AreEqual(16, original.Left - bare.Right, 1);
            Assert.AreEqual(bare.Left + bare.Width / 2, Bounds(card.Status).Left + card.Status.ActualWidth / 2, .6);
            Assert.AreEqual(wrapped, Draw(longer, new PreviewVolume(1)));
            Assert.AreEqual(14, original.Left - Bounds(card.Record).Right, 1);
            Assert.AreEqual(original, Draw(song, new PreviewVolume(100)));
        }
    }

    [STATestMethod]
    public void Bug591_SleeveSharesThePlateEdgesAndStatusCentersOnTheExposedRecord()
    {
        var art = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new[] { -1 }, 4);
        foreach (double scale in new[] { 1, 1.25, 1.5, 1.75, 2 })
        {
            var card = new TrayPreviewContent();
            VisualTreeHelper.SetRootDpi(card, new DpiScale(scale, scale));
            card.Update(MediaSnapshot.Disconnected with { Artwork = art, Title = "海上月光" }, null);
            var size = new Size(card.Width, card.Height);
            card.Measure(size);
            card.Arrange(new Rect(size));
            card.UpdateLayout();

            Rect Bounds(FrameworkElement e) => new(e.TranslatePoint(new Point(), card), e.RenderSize);
            var face = Bounds(card.Plate);
            var cover = Bounds(card.Sleeve);
            Assert.AreEqual(face.TopLeft, cover.TopLeft);
            Assert.AreEqual(face.Bottom, cover.Bottom, .01);
            Assert.AreEqual(cover.Height, card.Sleeve.Clip.Bounds.Height, .01);
            Assert.IsTrue(card.Sleeve.Clip.IsFrozen);
            double seam = cover.Right - cover.Height / 12;
            double center = (seam + Bounds(card.Record).Right) / 2;
            Assert.AreEqual(center, Bounds(card.Status).Left + card.Status.ActualWidth / 2, .85);
            Assert.IsTrue(card.Disc.RimIntensity is > 0 and < 1);
            Assert.AreEqual(1d, new AFMediaBar.Components.MatteVinylDisc().RimIntensity);
        }
    }

    [STATestMethod]
    public void PreviewFitsTrayAndCapsuleAnchorsOnOffsetScreens()
    {
        var card = new TrayPreviewContent();
        foreach (double scale in new[] { 1, 1.25, 1.75, 2 })
        foreach (var area in new[] { new Rect(-1080, 363, 1080, 1872), new Rect(0, 0, 1920, 1032) })
        foreach (var edge in Enum.GetValues<TaskbarEdge>())
        {
            Size size = new(card.Width * scale, card.Height * scale);
            var anchor = edge switch
            {
                TaskbarEdge.Left => new Rect(area.Left - 40, area.Bottom - 35, 40, 35),
                TaskbarEdge.Right => new Rect(area.Right, area.Top, 40, 35),
                TaskbarEdge.Top => new Rect(area.Left, area.Top - 40, 320, 40),
                _ => new Rect(area.Right - 32, area.Bottom, 32, 40)
            };
            var origin = TaskbarPopupPlacement.CalculateOrigin(area, anchor, size, 8, false, edge);
            Assert.IsTrue(area.Contains(new Rect(origin, size)));
        }
    }

    [STATestMethod]
    public void Bug505_PreviewKeepsItsOwnSizeAndNeverActivates()
    {
        var content = new TrayPreviewContent();
        var window = TrayTrackPreview.CreateWindow(content);
        try
        {
            Assert.IsTrue(window.ReadLocalValue(System.Windows.FrameworkElement.StyleProperty) is null);
            Assert.AreEqual(content.Width, window.Width);
            Assert.AreEqual(content.Height, window.Height);
            Assert.IsTrue(window.MinWidth <= content.Width && window.MinHeight <= content.Height);
            Assert.IsFalse(window.ShowActivated || window.Focusable || window.IsHitTestVisible || window.ShowInTaskbar);
        }
        finally { window.Close(); }
    }

    [STATestMethod]
    public void HidingTrayMusicCancelsPreviewAndRedactsNativeTooltipAcrossTrackChanges()
    {
        var shell = Detached<ShellTrayIconService>();
        var song = MediaSnapshot.Disconnected with { IsConnected = true, Title = "冬の花", Artist = "宮本浩次" };
        string Tip() => (string)typeof(ShellTrayIconService).GetField("_tooltipText", Private)!.GetValue(shell)!;
        using var host = new TrayTrackPreview(shell, Detached<MediaSessionService>());
        shell.UpdateTrack(song);
        Assert.IsTrue(shell.HasTrackPreview);
        var cancellations = 0;
        shell.TooltipClosing += () => cancellations++;
        shell.SetTrackHidden(true);
        Assert.AreEqual(1, cancellations);
        Assert.IsFalse(shell.HasTrackPreview);
        Assert.AreEqual("Melos", Tip());
        shell.UpdateTooltip("音量 58%");
        shell.UpdateTrack(song with { Title = "法兰西多士", Artist = "告五人" });
        shell.SetTrackHidden(true);
        Assert.AreEqual(1, cancellations);
        Assert.IsFalse(shell.HasTrackPreview);
        Assert.AreEqual("音量 58%", Tip());
        shell.UpdateTooltip(null);
        Assert.AreEqual("Melos", Tip());
        shell.SetTrackHidden(false);
        Assert.IsTrue(shell.HasTrackPreview);
        Assert.AreEqual("法兰西多士 - 告五人", Tip());

        // A failed custom window falls back to the Windows tooltip. Respect
        // the preference there, and never revive the failed window on toggling.
        shell.EnableTrackPreview(false);
        shell.SetTrackHidden(true);
        Assert.AreEqual("Melos", Tip());
        shell.SetTrackHidden(false);
        Assert.IsFalse(shell.HasTrackPreview);
        Assert.AreEqual("法兰西多士 - 告五人", Tip());
        shell.UpdateTrack(null);
        Assert.AreEqual("Melos", Tip());
    }

    [STATestMethod]
    public void TrayPreviewFollowsPlaybackAndReplacesOnlyTheConnectedShellTip()
    {
        var shell = Detached<ShellTrayIconService>();
        var media = Detached<MediaSessionService>();
        var song = MediaSnapshot.Disconnected with { IsConnected = true, Title = "冬の花", Artist = "宮本浩次" };
        shell.UpdateTrack(song);
        Assert.IsFalse(shell.HasTrackPreview);
        using (var host = new TrayTrackPreview(shell, media))
        {
            Assert.IsTrue(shell.HasTrackPreview);
            var content = new TrayPreviewContent();
            content.Update(song, "音量 58%");
            Assert.AreEqual("冬の花", content.Track.Text);
            Assert.AreEqual("宮本浩次", content.Artist.Text);
            Assert.AreEqual("音量 58%", content.Hint.Text);
            var artwork = System.Windows.Media.Imaging.BitmapSource.Create(1, 1, 96, 96,
                System.Windows.Media.PixelFormats.Bgra32, null, new[] { -1 }, 4);
            content.Update(song with { Title = "Катюша", Artwork = artwork }, null);
            Assert.AreEqual("Катюша", content.Track.Text);
            Assert.AreEqual(System.Windows.Visibility.Collapsed, content.Hint.Visibility);
            Assert.AreEqual(System.Windows.Visibility.Collapsed, content.Fallback.Visibility);
            content.Update(song, null);
            Assert.IsNull(content.Cover.ImageSource);
            Assert.AreEqual(System.Windows.Visibility.Visible, content.Fallback.Visibility);
            shell.UpdateTrack(MediaSnapshot.Disconnected);
            Assert.IsFalse(shell.HasTrackPreview);
            shell.UpdateTrack(song);
        }
        Assert.IsFalse(shell.HasTrackPreview);
    }

    [TestMethod]
    public void TooltipFollowsSamePlayerWhileKeepingWheelFeedbackIndependent()
    {
        var shell = Detached<ShellTrayIconService>();
        var view = Detached<AudioControlViewModel>();
        Set(view, "_trayIconService", shell);
        var interaction = Detached<AFMediaBar.Classes.Services.Audio.AudioInteractionService>();
        Set(interaction, "_mediaSessionService", Detached<MediaSessionService>());
        Set(interaction, "_audioMonitorService", Detached<AudioMonitorService>());
        Set(view, "_audioInteraction", interaction);
        Set(view, "_tooltipSourceVersion", interaction.CurrentVolumeContext.SourceVersion);
        Set(view, "_tooltipSourceId", "player");
        Set(view, "_tooltipSourceName", "Player");
        var update = typeof(AudioControlViewModel).GetMethod("OnMediaSnapshotChanged", Private)!;
        string Text() => (string)typeof(ShellTrayIconService).GetField("_tooltipText", Private)!.GetValue(shell)!;
        var song = MediaSnapshot.Disconnected with
            { IsConnected = true, SourceId = "player", SourceName = "Player", Title = "冬の花（冬之花）", Artist = "宮本浩次" };
        update.Invoke(view, [null, song]);
        Assert.AreEqual("冬の花（冬之花） - 宮本浩次", Text());
        shell.UpdateTooltip("音量 70%");
        update.Invoke(view, [null, song with { Title = "Группа крови", Artist = "Кино" }]);
        Assert.AreEqual("Группа крови - Кино\n音量 70%", Text());
        var before = Text();
        update.Invoke(view, [null, song with { Title = "Группа крови", Artist = "Кино", Position = 4 }]);
        Assert.AreSame(before, Text());
        shell.UpdateTooltip(null);
        Assert.AreEqual("Группа крови - Кино", Text());
        update.Invoke(view, [null, song with { IsConnected = false }]);
        Assert.AreEqual("Melos", Text());
    }

    [TestMethod]
    public void TooltipReservesArtistAndHintWithoutSplittingTextElements()
    {
        var text = ShellTrayIconService.FormatTooltip(string.Concat(Enumerable.Repeat("👩‍🎤", 80)),
            "  歌手\0A ", new string('x', 200));
        Assert.IsTrue(text.Length <= 127);
        StringAssert.Contains(text, "👩‍🎤… - 歌手 A\n");
        Assert.AreEqual("曲名", ShellTrayIconService.FormatTooltip("曲名", "", null));
        Assert.AreEqual("音箱", ShellTrayIconService.FormatTooltip(null, "旧歌手", "音箱"));
        Assert.AreEqual("夜 空 - 音乐人", ShellTrayIconService.FormatTooltip("夜\n空", "音乐人", "Melos"));
    }
    private static void Set(object obj, string field, object value) =>
        obj.GetType().GetField(field, Private)!.SetValue(obj, value);

    private static void PumpUntil(Func<bool> finished)
    {
        var frame = new DispatcherFrame();
        var clock = Stopwatch.StartNew();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(5), DispatcherPriority.Normal,
            (_, _) => frame.Continue = !finished() && clock.ElapsedMilliseconds < 4_000, Dispatcher.CurrentDispatcher);
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Assert.IsTrue(finished(), "The tray request did not complete.");
    }

    private sealed class Host : IDisposable
    {
        private readonly AppSettings _before = SettingsManager.Current;
        internal readonly DispatcherTimer Timer = new() { Interval = TimeSpan.FromMinutes(10) };
        internal readonly AudioControlViewModel View = Detached<AudioControlViewModel>();
        internal readonly NativeMouseInputMonitor Mouse = Detached<NativeMouseInputMonitor>();
        internal readonly TrayIconBoundsCache Cache;
        internal readonly List<(TrayClickAction Action, TrayIconBounds? Area, long Press)> Opened = [];

        internal Host(TrayClickAction action, Func<TrayIconBounds?> read)
        {
            SettingsManager.Replace(new AppSettings { Interaction = GlobalInteractionSettings.Default with { TrayClickAction = action } });
            var shell = Detached<ShellTrayIconService>();
            Cache = new(read);
            Set(shell, "_isAdded", true);
            Set(shell, "_messageWindowHandle", (nint)1);
            Set(shell, "_bounds", Cache);
            Set(Mouse, "_trayIcon", shell);
            Set(View, "_mouseInputMonitor", Mouse);
            Set(View, "_trayIconService", shell);
            Set(View, "_trayTooltipTimer", Timer);
            View.FlyoutToggleRequested += (b, p) => Opened.Add((TrayClickAction.OpenAudioControl, b, p));
            View.OutputDeviceMenuRequested += (b, p) => Opened.Add((TrayClickAction.OpenOutputDeviceMenu, b, p));
            View.CurrentAppVolumeMenuRequested += (b, p) => Opened.Add((TrayClickAction.OpenCurrentAppVolumeMenu, b, p));
            Timer.Start();
        }

        internal Task Invoke(bool tooltip, long press = 0)
        {
            var method = tooltip ? "AdvanceTrayTooltipPoll" : "DispatchTrayLeftClick";
            object?[] args = tooltip ? [] : [press, new TrayMenuRequest(press == 0, null, 0)];
            return typeof(AudioControlViewModel).GetMethod(method, Private)!.Invoke(View, args) as Task ?? Task.CompletedTask;
        }

        public void Dispose()
        {
            Timer.Stop();
            SettingsManager.Replace(_before);
        }
    }

    [STATestMethod]
    [DataRow(TrayClickAction.OpenAudioControl, true)]
    [DataRow(TrayClickAction.OpenAudioControl, false)]
    [DataRow(TrayClickAction.OpenOutputDeviceMenu, false)]
    [DataRow(TrayClickAction.OpenCurrentAppVolumeMenu, false)]
    public void Bug396_BlockedBoundsNeverHoldTheTooltipOrAudioDispatcher(TrayClickAction action, bool tooltip)
    {
        var ui = Dispatcher.CurrentDispatcher;
        using var release = new ManualResetEventSlim();
        using var returned = new ManualResetEventSlim();
        bool onUi = false, responsive = false;
        int calls = 0;
        using var host = new Host(action, () =>
        {
            Interlocked.Increment(ref calls);
            onUi = ui.CheckAccess();
            release.Wait(TimeSpan.FromSeconds(onUi ? .35 : 5));
            returned.Set();
            return null;
        });
        try
        {
            Task? request = null;
            ui.InvokeAsync(() =>
            {
                ui.InvokeAsync(() => responsive = !returned.IsSet, DispatcherPriority.Send);
                request = host.Invoke(tooltip);
            });
            PumpUntil(() => request?.IsCompleted == true);
            request!.GetAwaiter().GetResult();
            Assert.AreEqual(1, calls);
            Assert.IsTrue(responsive && !onUi, "The Dispatcher waited on the Shell query.");
            Assert.IsFalse(returned.IsSet);
            Assert.AreEqual(!tooltip, host.Timer.IsEnabled);
            Assert.AreEqual(tooltip ? 0 : 1, host.Opened.Count);
            if (!tooltip) Assert.AreEqual((action, (TrayIconBounds?)null, 0L), host.Opened.Single());
        }
        finally { release.Set(); returned.Wait(TimeSpan.FromSeconds(2)); }
    }

    [STATestMethod]
    [DataRow(TrayClickAction.OpenAudioControl)]
    [DataRow(TrayClickAction.OpenOutputDeviceMenu)]
    [DataRow(TrayClickAction.OpenCurrentAppVolumeMenu)]
    public void Bug396_ColdAndWarmClicksKeepTheSameBoundsAndPress(TrayClickAction action)
    {
        var area = new TrayIconBounds(-80, 10, -40, 50);
        var count = 0;
        using var host = new Host(action, () => { Interlocked.Increment(ref count); return area; });
        Set(host.Mouse, "_leftButtonState", 6L);
        for (var i = 0; i < 2; i++)
        {
            var dispatch = Dispatcher.CurrentDispatcher.InvokeAsync(() => host.Invoke(false, 3));
            var pending = dispatch.Task.Unwrap();
            PumpUntil(() => pending.IsCompleted);
            pending.GetAwaiter().GetResult();
        }
        Assert.AreEqual(1, count);
        Assert.AreEqual(2, host.Opened.Count);
        foreach (var entry in host.Opened) Assert.AreEqual((action, (TrayIconBounds?)area, 3L), entry);
    }

    [STATestMethod]
    [DataRow("new-left")]
    [DataRow("new-right")]
    [DataRow("wheel")]
    [DataRow("restart")]
    [DataRow("disposed")]
    [DataRow("reconfigured")]
    public void Bug396_AStaleLookupNeverOpensAnOldFlyout(string change)
    {
        using var release = new ManualResetEventSlim();
        using var host = new Host(TrayClickAction.OpenAudioControl, () =>
        {
            release.Wait(TimeSpan.FromSeconds(2));
            return new(10, 10, 50, 50);
        });
        Set(host.Mouse, "_leftButtonState", 6L);
        var dispatch = Dispatcher.CurrentDispatcher.InvokeAsync(() =>
        {
            var pending = host.Invoke(false, 3);
            switch (change)
            {
                case "new-left": Set(host.Mouse, "_leftButtonState", 8L); break;
                case "new-right": Set(host.Mouse, "_rightButtonState", 2L); break;
                case "wheel": Set(host.View, "_trayLeftWheelPress", 3L); break;
                case "restart": host.Cache.Invalidate(); break;
                case "disposed": Set(host.View, "_disposed", true); break;
                case "reconfigured":
                    SettingsManager.Replace(new AppSettings { Interaction = GlobalInteractionSettings.Default with
                        { TrayClickAction = TrayClickAction.OpenOutputDeviceMenu } });
                    break;
            }
            release.Set();
            return pending;
        }).Task.Unwrap();
        PumpUntil(() => dispatch.IsCompleted);
        dispatch.GetAwaiter().GetResult();
        Assert.AreEqual(0, host.Opened.Count);
    }
}
