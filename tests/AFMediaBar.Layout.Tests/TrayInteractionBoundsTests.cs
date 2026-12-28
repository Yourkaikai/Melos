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
        Assert.AreEqual(Visibility.Visible, card.Credit.Visibility);
        shell.UpdateTooltip("100%", level, wheelFeedback: true);
        shell.UpdateTooltip("100%", level, wheelFeedback: true);
        Assert.AreEqual(2, notifications);
        Assert.AreEqual("100%", card.Level.Text);
        Assert.AreEqual(Visibility.Hidden, card.Credit.Visibility);
        card.UpdateSong(song with { Artist = "告五人" });
        Assert.AreEqual(Visibility.Visible, card.VolumeRow.Visibility);
        card.ShowFeedback(shell.WheelFeedback with { Until = Environment.TickCount64 - 1 });
        Assert.AreEqual(Visibility.Collapsed, card.Footer.Visibility);
        Assert.AreEqual(Visibility.Visible, card.Credit.Visibility);
        Assert.AreEqual("告五人", card.Artist.Text);
        shell.UpdateTooltip("耳机", null, wheelFeedback: true);
        Assert.AreEqual("耳机", card.Hint.Text);
        shell.ClearWheelFeedback();
        Assert.AreEqual(Visibility.Collapsed, card.Footer.Visibility);
    }

    [STATestMethod]
    [DataRow("法兰西多士", 50)]
    [DataRow("Sweeter Than Fiction (From One Chance)", 110)]
    public void Bug590_VolumeChangesKeepTheSameRailAndUseRealRoundedWidths(string title, int minimumRail)
    {
        var preview = new TrayPreviewContent();
        var song = MediaSnapshot.Disconnected with { IsConnected = true, Title = title, Artist = "告五人" };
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
        Assert.IsTrue(width > minimumRail, $"Rail {width} for {title}");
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
    public void Bug588_PreviewKeepsStatusAndFeedbackSeparateFromLongTitles()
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
        Assert.AreSame(art, card.Cover.ImageSource);
        Assert.AreEqual(Visibility.Visible, card.Playing.Visibility);
        Assert.IsTrue(Bounds(card.Plate).Contains(Bounds(card.Status)));
        Assert.IsTrue(Bounds(card.Status).Top > Bounds(card.Track).Bottom);
        Assert.AreEqual(TextWrapping.Wrap, card.Track.TextWrapping);
        Assert.IsTrue(card.Track.ActualHeight > card.Track.LineHeight * 1.5);
        Assert.IsTrue(Bounds(card.Track).Bottom <= Bounds(card.Artist).Top + 1);
        Assert.AreEqual(Visibility.Hidden, card.Credit.Visibility);
        Assert.IsTrue(Bounds(card.Track).Bottom < Bounds(card.Footer).Top);
        Assert.IsTrue(Bounds(card.Footer).Bottom < Bounds(card.Plate).Bottom);

        var title = string.Concat(Enumerable.Repeat("Merry Christmas Mr. Lawrence (劳伦斯先生，圣诞快乐) ", 3));
        card.Update(song with { Title = title, IsPlaying = false }, null, new PreviewVolume(100));
        Layout();
        var surface = card.Plate.Background;
        Assert.AreEqual(Visibility.Visible, card.Paused.Visibility);
        Assert.AreEqual(Visibility.Collapsed, card.Playing.Visibility);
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
        card.UpdateSong(song with { Title = title, Artwork = art.Clone() });
        Layout();
        Assert.AreSame(reveal, card.Track.RenderTransform, "Refreshing just the cover must not restart a long title.");
        card.Update(song with { Title = "法兰西多士", Artist = "告五人", Artwork = null }, null);
        Layout();
        Assert.AreEqual(Visibility.Collapsed, card.Sleeve.Visibility);
        Assert.IsNull(card.Cover.ImageSource);
        Assert.IsTrue(Bounds(card.Plate).Contains(Bounds(card.Status)));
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
                Assert.AreEqual(Visibility.Visible, card.Credit.Visibility);
                Assert.AreEqual(Visibility.Collapsed, card.Footer.Visibility);
                var title = Bounds(card.Track);
                var artist = Bounds(card.Credit);
                var byline = Bounds(card.Byline);
                card.UpdateHint("长按拖出", level, pullHint: !level.HasValue);
                var size = new Size(card.Width, card.Height);
                card.Measure(size);
                card.Arrange(new Rect(size));
                card.UpdateLayout();
                Assert.IsTrue(Bounds(card.Track).Top > Bounds(card.Plate).Top);
                Assert.AreEqual(Visibility.Hidden, card.Credit.Visibility);
                Assert.AreEqual(title, Bounds(card.Track));
                Assert.AreEqual(byline, Bounds(card.Footer));
                Assert.IsTrue(title.Bottom < artist.Top && artist.Bottom < Bounds(card.Plate).Bottom);
                Assert.AreEqual(artist.Right, Bounds(card.Footer).Right, 1);
                Assert.AreEqual(title.Right, Bounds(card.Footer).Right, 1);
                return Bounds(card.Footer);
            }

            var original = Draw(song);
            Assert.AreEqual(Bounds(card.TitleSlot).Top - Bounds(card.Plate).Top,
                Bounds(card.Plate).Bottom - original.Bottom, 1.1);
            double inset = original.Left - Bounds(card.Plate).Left;
            var longer = song with { Title = "Sweeter Than Fiction (From One Chance)" };
            var wrapped = Draw(longer);
            Assert.AreEqual(inset, wrapped.Left - Bounds(card.Plate).Left, 1);
            Assert.IsTrue(wrapped.Top > original.Top);
            Assert.IsTrue(Bounds(card.Plate).Bottom - wrapped.Bottom >= 4);
            Assert.AreEqual(TextWrapping.Wrap, card.Track.TextWrapping);
            var bare = Draw(song with { Artwork = null }, new PreviewVolume(48));
            Assert.AreEqual(16, bare.Left - Bounds(card.Plate).Left, 1);
            Assert.AreEqual(original.Top, bare.Top, 1);
            Assert.AreEqual(wrapped, Draw(longer, new PreviewVolume(1)));
            Assert.IsTrue(card.Surface.ActualWidth < card.Width);
            Assert.IsTrue(card.TitleSlot.ActualWidth - card.Track.ActualWidth <= 4);
            Assert.AreEqual(Bounds(card.Credit).Right, wrapped.Right, 1);
            Assert.IsTrue(Bounds(card.Credit).Contains(Bounds(card.Status)));
            Assert.AreEqual(original, Draw(song, new PreviewVolume(100)));
        }
    }

    [STATestMethod]
    public void HoverPreview_SongAndCreditsShareARightEdgeAndStatusLeadsTheArtist()
    {
        var art = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null,
            new[] { unchecked((int)0xFFAE657B) }, 4);
        var song = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = true, Artwork = art, Title = "明明", Artist = "晴海 / Harumi Ensemble"
        };
        foreach (double scale in new[] { 1, 1.25, 1.5, 1.75, 2 })
        {
            var card = new TrayPreviewContent();
            VisualTreeHelper.SetRootDpi(card, new DpiScale(scale, scale));
            Rect Bounds(FrameworkElement e) => new(e.TranslatePoint(new Point(), card), e.RenderSize);
            void Layout()
            {
                var size = new Size(card.Width, card.Height);
                card.Measure(size);
                card.Arrange(new Rect(size));
                card.UpdateLayout();
            }

            card.Update(song, null);
            Layout();
            var title = Bounds(card.TitleSlot);
            var credit = Bounds(card.Credit);
            var artist = Bounds(card.ArtistSlot);
            var status = Bounds(card.Status);
            Assert.AreEqual(TextAlignment.Right, card.Track.TextAlignment);
            Assert.AreEqual(TextAlignment.Right, card.Artist.TextAlignment);
            Assert.IsTrue(card.Track.FontSize >= 2 * card.Artist.FontSize);
            Assert.AreEqual(title.Right, artist.Right, 1);
            Assert.AreEqual(credit.Left, status.Left, 1);
            Assert.AreEqual(4, artist.Left - status.Right, 1);
            Assert.AreEqual(artist.Top + artist.Height / 2, status.Top + status.Height / 2, 1);
            Assert.IsTrue(title.Bottom < credit.Top && credit.Bottom < Bounds(card.Plate).Bottom);
            Assert.IsTrue(double.IsNaN(card.Artist.Width));

            var byline = Bounds(card.Byline);
            card.UpdateHint(null, new PreviewVolume(100));
            Layout();
            Assert.AreEqual(title, Bounds(card.TitleSlot));
            Assert.AreEqual(Visibility.Hidden, card.Credit.Visibility);
            Assert.AreEqual(artist.Right, Bounds(card.Level).Right, 1);
            Assert.AreEqual(byline, Bounds(card.VolumeRow));
            card.UpdateHint(null);
            Layout();
            Assert.AreEqual(Visibility.Visible, card.Credit.Visibility);
            Assert.AreEqual(credit, Bounds(card.Credit));
        }
    }

    [STATestMethod]
    public void HoverPreview_RestoresDisplayTitleAndPlaybackMarkAcrossTrackChanges()
    {
        var art = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new[] { -1 }, 4);
        var first = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = true, Artwork = art, Title = "明明", Artist = "Joysaaaa"
        };
        foreach (double scale in new[] { 1, 1.25, 1.5, 1.75, 2 })
        {
            var card = new TrayPreviewContent();
            VisualTreeHelper.SetRootDpi(card, new DpiScale(scale, scale));
            Rect Bounds(FrameworkElement e) => new(e.TranslatePoint(new Point(), card.Plate), e.RenderSize);
            void Draw(MediaSnapshot song)
            {
                card.UpdateSong(song);
                var size = new Size(card.Width, card.Height);
                card.Measure(size);
                card.Arrange(new Rect(size));
                card.UpdateLayout();
                Assert.IsTrue(Bounds(card.Plate).Contains(Bounds(card.Status)));
                Assert.IsTrue(Bounds(card.TitleSlot).Top >= 0);
                Assert.IsTrue(Bounds(card.TitleSlot).Bottom <= card.Plate.ActualHeight);
                Assert.IsFalse(Bounds(card.Status).IntersectsWith(Bounds(card.TitleSlot)));
            }

            Draw(first);
            var title = Bounds(card.TitleSlot);
            var status = Bounds(card.Status);
            var displaySize = card.Track.FontSize;
            Draw(first with { Title = "Sweeter Than Fiction (From One Chance)" });
            Assert.IsTrue(card.Track.FontSize < displaySize);
            Assert.AreEqual(TextWrapping.Wrap, card.Track.TextWrapping);
            Assert.IsTrue(Bounds(card.Track).Bottom < Bounds(card.Credit).Top);
            Draw(first with { Artist = "", Artwork = null, IsPlaying = false });
            Assert.AreEqual(Visibility.Collapsed, card.Byline.Visibility);
            Assert.AreEqual(Visibility.Visible, card.Paused.Visibility);
            Assert.IsTrue(Bounds(card.TitleSlot).Right < Bounds(card.Status).Left);
            Draw(first);
            Assert.AreEqual(title, Bounds(card.TitleSlot));
            Assert.AreEqual(status, Bounds(card.Status));
            Assert.AreEqual(displaySize, card.Track.FontSize);
            Assert.AreEqual(TextWrapping.NoWrap, card.Track.TextWrapping);
            Assert.AreEqual(Visibility.Visible, card.Playing.Visibility);
        }
    }

    [STATestMethod]
    public void Bug591_ArtworkFillsTheEntirePreviewAndStatusStaysClearOfText()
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
            if (SystemParameters.HighContrast)
            {
                Assert.AreEqual(Visibility.Collapsed, card.Sleeve.Visibility);
                continue;
            }
            Assert.AreEqual(face, cover);
            Assert.AreEqual(card.Plate.CornerRadius, card.Sleeve.CornerRadius);
            Assert.AreEqual(Stretch.UniformToFill, card.Cover.Stretch);
            Assert.AreSame(art, ((ImageBrush)card.Detail.Background).ImageSource);
            Assert.IsTrue(Bounds(card.Status).Left > Bounds(card.Track).Right);
            Assert.AreEqual(14, face.Right - Bounds(card.Status).Right, 1);
            Assert.AreEqual(face.Top + face.Height / 2, Bounds(card.Status).Top + card.Status.ActualHeight / 2, .85);
        }
    }

    [STATestMethod]
    public void HoverSleeveFitsTheSongWithoutResizingThePassiveWindow()
    {
        var artwork = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null,
            new[] { unchecked((int)0xFFB0697C) }, 4);
        artwork.Freeze();
        var song = MediaSnapshot.Disconnected with { IsConnected = true, Title = "明明", Artist = "Joysaaaa", Artwork = artwork };
        var card = new TrayPreviewContent();
        var size = new Size(card.Width, card.Height);
        void Layout()
        {
            card.Measure(size);
            card.Arrange(new Rect(size));
            card.UpdateLayout();
            Assert.AreEqual(size, card.RenderSize);
        }
        card.Update(song, null);
        Layout();
        var compact = card.Plate.RenderSize;
        Assert.AreEqual(64, compact.Height, 1);
        Assert.IsTrue(compact.Width / compact.Height is > 3 and < 3.5);
        Assert.IsTrue(card.Track.FontSize > card.Artist.FontSize);
        Assert.IsTrue(card.Plate.CornerRadius.TopLeft < compact.Height / 4);
        if (!SystemParameters.HighContrast)
        {
            Assert.AreEqual(compact, card.Sleeve.RenderSize);
            Assert.IsTrue(card.Cover.Opacity > 0);
            var tone = ((SolidColorBrush)card.Plate.Background).Color;
            foreach (var pixel in new byte[] { 0, 255 })
            {
                byte Composite(byte value) => (byte)(value + (pixel - value) * card.Cover.Opacity);
                var background = Color.FromRgb(Composite(tone.R), Composite(tone.G), Composite(tone.B));
                foreach (var label in new[] { card.Track, card.Artist })
                    Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(
                        ((SolidColorBrush)label.Foreground).Color, background) >= 4.5);
            }
        }
        card.Update(song with { Title = "A Long Song Title That Needs A Second Line" }, null);
        Layout();
        Assert.IsTrue(card.Plate.ActualWidth > compact.Width);
        Assert.AreEqual(compact.Height, card.Plate.ActualHeight);
        card.Update(song with { Artist = "" }, null);
        Layout();
        Assert.AreEqual(compact, card.Plate.RenderSize);
        Assert.AreEqual(Visibility.Collapsed, card.Byline.Visibility);
        var mid = card.Track.TranslatePoint(new Point(0, card.Track.ActualHeight / 2), card.Plate);
        Assert.AreEqual(compact.Height / 2, mid.Y, 1);
        card.UpdateHint(null, new PreviewVolume(81));
        Layout();
        Assert.AreEqual(Visibility.Visible, card.Byline.Visibility);
        Assert.AreEqual(compact, card.Plate.RenderSize);
        card.UpdateHint(null);
        Assert.AreEqual(Visibility.Collapsed, card.Byline.Visibility);
    }

    [STATestMethod]
    public void PreviewFitsTrayAndCapsuleAnchorsOnOffsetScreens()
    {
        var card = new TrayPreviewContent();
        foreach (double scale in new[] { 1, 1.25, 1.75, 2 })
        foreach (var area in new[] { new Rect(-1080, 363, 1080, 1872), new Rect(0, 0, 1920, 1032) })
        foreach (var edge in Enum.GetValues<TaskbarEdge>())
        {
            card.RenderTransformOrigin = TaskbarPopupPlacement.ResolveTransformOrigin(edge);
            card.Reveal();
            Assert.AreEqual(edge switch
            {
                TaskbarEdge.Left => HorizontalAlignment.Left,
                TaskbarEdge.Right => HorizontalAlignment.Right,
                _ => HorizontalAlignment.Center
            }, card.Surface.HorizontalAlignment);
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
            Assert.AreSame(artwork, content.Cover.ImageSource);
            content.Update(song, null);
            Assert.IsNull(content.Cover.ImageSource);
            Assert.AreEqual(Visibility.Collapsed, content.Sleeve.Visibility);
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
