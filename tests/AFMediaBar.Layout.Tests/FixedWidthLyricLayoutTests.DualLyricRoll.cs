using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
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
    [DataRow(true, true)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(false, false)]
    public void Issue49_DualLyricRollPreservesTheOutgoingViewportAndPromotesThePreview(bool dark, bool highlight)
    {
        ConfigureSettings(TaskbarLengthMode.Fixed, 342, LyricsTextAlignment.Center, TaskbarMediaTextAlignment.Left, false, false);
        SettingsManager.Current.TwoLineLyricsEnabled = true;
        SettingsManager.Current.LyricsSyllableHighlightEnabled = highlight;
        SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with
        {
            CapsuleLyricsItalic = true,
            CapsuleBackgroundMode = CapsuleBackgroundMode.SolidColor,
            CapsuleSolidColor = dark ? "#1F2024" : "#F1F2F6",
            CapsuleSolidOpacityPercent = 100
        };
        WithHostedControl(342, (bar, host) =>
        {
            string first = dark ? "候车室里最后一排的长椅，窗外的山脊仍藏在远处尚未散去的白雾里"
                : "At the far end of the station platform the last passenger folds the morning paper";
            string second = dark ? "山顶的风吹着云" : "At the foot of the hill";
            string third = dark ? "站台上亮起一盏小灯" : "The station lamps turn on";
            var lyrics = CreateLyrics(new LyricLine(0, 5, first), new LyricLine(5, 9, second), new LyricLine(9, 12, third));
            bar.ApplyAdaptiveForegroundDecision(new PlayerForegroundDecision(dark, false));
            var snapshot = CreateSnapshot("Station", "Artist", lyrics, 4.4, 12, true, DateTimeOffset.UtcNow.AddSeconds(1));
            bar.UpdateSongInfo(snapshot);
            bar.ApplyPrimaryLength(342);
            host.UpdateLayout();
            Assert.AreEqual(second, bar.SongLyricsSecondary.Text);
            Assert.AreEqual(FontStyles.Italic, bar.SongLyricsSecondary.FontStyle);
            Assert.AreEqual(FontStyles.Italic, bar.SongLyrics.FontStyle);
            Assert.AreEqual(FontStyles.Normal, bar.SongTitle.FontStyle);
            if (!SystemParameters.HighContrast)
            {
                Assert.AreEqual(1d, bar.SongLyricsSecondary.Opacity);
                Assert.AreEqual(TextTrimming.None, bar.SongLyricsSecondary.TextTrimming);
                Assert.IsTrue(bar.SongLyricsContainer.Margin.Top > 0);
                Assert.AreEqual(-bar.SongLyricsContainer.Margin.Top, bar.SongLyricsSecondaryContainer.Margin.Top);
                Assert.IsFalse(bar.SongLyricsSecondary.UseLayoutRounding);
            }
            var oldText = bar.SongLyrics.Text;
            var oldOffset = bar.SongLyrics.RenderTransform.Value.OffsetX;
            var oldMask = bar.SongLyricsContainer.OpacityMask;
            var unsung = (SolidColorBrush)bar.SongLyricsSecondary.Foreground;
            Assert.IsTrue(unsung.IsFrozen);
            var promoted = AdvanceTimeline(bar, snapshot, 5.04);
            host.UpdateLayout();
            Assert.AreEqual(second, bar.SongLyrics.Text);
            Assert.AreEqual(third, bar.SongLyricsSecondary.Text);
            var overlay = bar.DualLyricRollHost;
            if (!MotionPolicy.ResolveCurrent().UseContinuousMotion || SystemParameters.HighContrast)
            {
                Assert.AreEqual(Visibility.Collapsed, overlay.Visibility);
                return;
            }
            Assert.AreEqual(Visibility.Visible, overlay.Visibility);
            Assert.IsFalse(overlay.IsHitTestVisible);
            Assert.IsTrue(overlay.ClipToBounds);
            Assert.AreEqual(3, overlay.Children.Count);
            var outgoing = (Border)overlay.Children[0];
            var lifted = (Border)overlay.Children[1];
            var incoming = (Border)overlay.Children[2];
            var previous = (TextBlock)outgoing.Child;
            Assert.AreEqual(oldText, previous.Text);
            Assert.AreEqual(oldOffset, previous.RenderTransform.Value.OffsetX, .01);
            Assert.IsTrue(oldOffset < 0 || oldText != first, "The fixture must exercise a horizontally scrolled window.");
            Assert.IsNotNull(oldMask);
            Assert.IsNotNull(outgoing.OpacityMask);
            Assert.AreEqual(second, ((TextBlock)lifted.Child).Text);
            Assert.AreEqual(third, ((TextBlock)incoming.Child).Text);
            Assert.AreSame(lifted.RenderTransform, incoming.RenderTransform);
            Assert.AreEqual(0d, bar.CapsuleLyricShift.Y);
            var clock = (ClockGroup)typeof(TaskBarMediaControl).GetField("_dualLyricRoll", BindingFlags.NonPublic |
                BindingFlags.Instance)!.GetValue(bar)!;
            Assert.AreEqual(highlight ? 3 : 4, clock.Children.Count);
            double step = Canvas.GetTop(lifted) - Canvas.GetTop(outgoing);
            Assert.IsTrue(step > 0 && step < bar.SongLyricsContainer.Height);
            var bright = (SolidColorBrush)((TextBlock)lifted.Child).Foreground;
            var background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(
                SettingsManager.Current.TaskbarExperience.CapsuleSolidColor));
            double previousShift = 1;
            foreach (int elapsed in new[] { 0, 80, 240, 355 })
            {
                clock.Controller!.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(elapsed), TimeSeekOrigin.BeginTime);
                host.UpdateLayout();
                var shift = lifted.RenderTransform.Value.OffsetY;
                Assert.IsTrue(shift < previousShift, $"{elapsed}: {shift} >= {previousShift}");
                previousShift = shift;
                Assert.AreEqual(Math.Max(0, 1 - elapsed / 240d), outgoing.Opacity, .02);
                Assert.AreEqual(1 - Math.Pow(1 - elapsed / 360d, 3), incoming.Opacity, .02);
                if (elapsed == 0 || highlight) Assert.AreEqual(unsung.Color, bright.Color);
                else Assert.IsTrue(bright.Color.A > unsung.Color.A);
                if (dark == highlight) RenderDetail(bar.SongLyricsPanel, 2, $"Roll-{dark}-{elapsed:D3}", background);
            }
            Assert.AreEqual(-step, previousShift, .05);
            bar.UpdateSongInfo(promoted with { IsPlaying = false, TimelineUpdatedAt = DateTimeOffset.UtcNow.AddSeconds(2) });
            Assert.AreEqual(Visibility.Collapsed, overlay.Visibility);
            Assert.AreEqual(0, overlay.Children.Count);
            Assert.AreEqual(1d, bar.SongLyricsContainer.Opacity);
            Assert.AreEqual(1d, bar.SongLyricsSecondaryContainer.Opacity);
        }, autoApplyDesiredSize: false);
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Issue49_LongNextLineIsStaticAtTheReadingEdge(bool rtl)
    {
        ConfigureSettings(TaskbarLengthMode.Fixed, 245, rtl ? LyricsTextAlignment.Left : LyricsTextAlignment.Right,
            TaskbarMediaTextAlignment.Left, false, false);
        SettingsManager.Current.TwoLineLyricsEnabled = true;
        WithHostedControl(245, (bar, host) =>
        {
            string second = rtl ? "בוקר טוב " + new string('א', 90) + " סוף" : "Start here " + new string('W', 90) + " end";
            var lyrics = CreateLyrics(new LyricLine(0, 5, "Before"), new LyricLine(5, 10, second));
            var snapshot = CreateSnapshot("Song", "Artist", lyrics, .1, 10, true, DateTimeOffset.UtcNow.AddSeconds(1));
            bar.ApplyAdaptiveForegroundDecision(new PlayerForegroundDecision(true, false));
            bar.UpdateSongInfo(snapshot);
            bar.ApplyPrimaryLength(245);
            host.UpdateLayout();
            var preview = bar.SongLyricsSecondary;
            if (!SystemParameters.HighContrast)
            {
                Assert.AreEqual(TextTrimming.None, preview.TextTrimming);
                Assert.AreEqual(rtl ? TextAlignment.Right : TextAlignment.Left, preview.TextAlignment);
                Assert.AreEqual(second, preview.Text);
                Assert.AreEqual(0d, preview.RenderTransform.Value.OffsetX);
                AdvanceTimeline(bar, snapshot, 4.3);
                host.UpdateLayout();
                Assert.AreEqual(second, preview.Text);
                Assert.AreEqual(0d, preview.RenderTransform.Value.OffsetX);
                if (rtl)
                {
                    var viewport = bar.SongLyricsSecondaryContainer;
                    double start = preview.TranslatePoint(default, viewport).X;
                    Assert.IsTrue(start < 0, "Right-aligned overflowing text needs a viewport showing its logical start.");
                    Assert.AreEqual(viewport.ActualWidth, start + preview.ActualWidth, 1);
                }
                RenderDetail(bar.SongLyricsPanel, 2, $"ReadingEdge-{rtl}", Brushes.Black);
            }
        }, autoApplyDesiredSize: false);
    }

    [STATestMethod]
    [DataRow("translation")]
    [DataRow("romanization")]
    [DataRow("late")]
    [DataRow("seek")]
    [DataRow("pause")]
    [DataRow("disabled")]
    [DataRow("pruned")]
    [DataRow("vertical")]
    [DataRow("document")]
    [DataRow("last")]
    public void Issue49_NonSequentialAndNonPreviewRowsDoNotRoll(string scenario)
    {
        ConfigureSettings(TaskbarLengthMode.Fixed, 340, LyricsTextAlignment.Center, TaskbarMediaTextAlignment.Left, false, false);
        SettingsManager.Current.TwoLineLyricsEnabled = true;
        if (scenario == "disabled")
            SettingsManager.Current.FullPanelPresentation = SettingsManager.Current.FullPanelPresentation with { MotionIntensityPercent = 0 };
        WithHostedControl(340, (bar, host) =>
        {
            if (scenario == "vertical") bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Vertical, 100, 100);
            var first = new LyricLine(0, 5, "First")
            {
                Translation = scenario == "translation" ? "Second" : null,
                Romanization = scenario == "romanization" ? "Second" : null
            };
            var second = new LyricLine(5, 9, "Second");
            var third = new LyricLine(9, 12, "Third");
            var lyrics = scenario == "last" ? CreateLyrics(first, second) : CreateLyrics(first, second, third);
            var snapshot = CreateSnapshot("Before", "Artist", lyrics, scenario == "seek" ? 1 : 4.48,
                12, scenario != "pause", DateTimeOffset.UtcNow.AddSeconds(1));
            bar.UpdateSongInfo(snapshot);
            bar.ApplyPrimaryLength(340);
            host.UpdateLayout();
            if (scenario is "translation" or "romanization" or "vertical")
            {
                Assert.AreEqual("Second", bar.SongLyricsSecondary.Text);
                Assert.AreEqual(SystemParameters.HighContrast ? 1 : .68, bar.SongLyricsSecondary.Opacity);
                Assert.AreEqual(0d, bar.SongLyricsContainer.Margin.Top);
                Assert.IsTrue(bar.SongLyricsSecondary.UseLayoutRounding);
            }
            if (scenario == "pruned") bar.ApplyHostVisibilitySuspension(true);
            bar.UpdateSongInfo(snapshot with
            {
                Title = scenario == "document" ? "After" : snapshot.Title,
                Lyrics = scenario == "document" ? CreateLyrics(first, second, third) : lyrics,
                Position = scenario == "late" ? 5.46 : 5.05,
                TimelineUpdatedAt = DateTimeOffset.UtcNow.AddSeconds(2)
            });
            host.UpdateLayout();
            Assert.AreEqual(Visibility.Collapsed, bar.DualLyricRollHost.Visibility, scenario);
            Assert.AreEqual(0, bar.DualLyricRollHost.Children.Count);
            Assert.AreEqual(1d, bar.SongLyricsContainer.Opacity);
            if (scenario == "last") Assert.AreEqual(Visibility.Collapsed, bar.SongLyricsSecondaryContainer.Visibility);
        }, autoApplyDesiredSize: false);
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Issue49_RepeatedTextStillPromotesOnlyTheNextLineAndReleasesTheOverlay(bool suspend)
    {
        ConfigureSettings(TaskbarLengthMode.Fixed, 340, LyricsTextAlignment.Center, TaskbarMediaTextAlignment.Left, false, false);
        SettingsManager.Current.TwoLineLyricsEnabled = true;
        SettingsManager.Current.LyricsUnsungOpacityPercent = 34;
        WithHostedControl(340, (bar, host) =>
        {
            var first = new LyricLine(0, 5, "Same") { Words = [new LyricWord(0, 5, "Same")] };
            var next = new LyricLine(5, 11, "Same") { Words = [new LyricWord(5, 11, "Same")] };
            var lyrics = CreateLyrics(first, next, new LyricLine(11, 20, "After"));
            var snapshot = CreateSnapshot("Station", "Artist", lyrics, 4.5, 20, true, DateTimeOffset.UtcNow.AddSeconds(1));
            bar.UpdateSongInfo(snapshot);
            bar.ApplyPrimaryLength(340);
            host.UpdateLayout();
            if (!SystemParameters.HighContrast)
            {
                var ink = (SolidColorBrush)bar.SongLyricsSecondary.Foreground;
                var bright = (SolidColorBrush)bar.SongLyrics.Foreground;
                Assert.AreEqual(bar.CapsuleGlyphInk.UnsungColor(bright.Color, .34), ink.Color);
            }
            AdvanceTimeline(bar, snapshot, 5.05);
            if (MotionPolicy.ResolveCurrent().UseContinuousMotion && !SystemParameters.HighContrast)
            {
                var overlay = bar.DualLyricRollHost;
                Assert.AreEqual(Visibility.Visible, overlay.Visibility);
                if (suspend) bar.ApplyHostVisibilitySuspension(true);
                else
                {
                    var frame = new System.Windows.Threading.DispatcherFrame();
                    var guard = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                    guard.Tick += (_, _) => frame.Continue = false;
                    overlay.IsVisibleChanged += (_, _) => { if (!overlay.IsVisible) frame.Continue = false; };
                    guard.Start();
                    try { System.Windows.Threading.Dispatcher.PushFrame(frame); }
                    finally { guard.Stop(); }
                }
                Assert.AreEqual(Visibility.Collapsed, overlay.Visibility);
                Assert.AreEqual(0, overlay.Children.Count);
                Assert.AreEqual(1d, bar.SongLyricsSecondaryContainer.Opacity);
                Assert.AreEqual(1d, bar.SongLyricsContainer.Opacity);
                Assert.AreEqual("After", bar.SongLyricsSecondary.Text);
            }
        }, autoApplyDesiredSize: false);
    }
}
