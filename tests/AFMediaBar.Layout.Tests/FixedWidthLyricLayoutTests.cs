using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Components;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 固定长度（及自动长度限宽）下横向任务栏歌词区域宽度、跑马灯视口与边缘渐隐遮罩的回归测试。
/// Regression tests for horizontal taskbar lyric viewport width, marquee layout, and edge-fade masks under fixed width and clamped follow-content sizing.
/// </summary>
[TestClass]
public sealed partial class FixedWidthLyricLayoutTests
{
    private AppSettings? _previousSettings;

    [TestInitialize]
    public void CaptureSettings() => _previousSettings = SettingsManager.Current;

    [TestCleanup]
    public void RestoreSettings()
    {
        if (_previousSettings is not null)
            SettingsManager.Replace(_previousSettings);
    }

    /// <summary>
    /// 复现 V1.4 真实用户反馈（Saturn / 顾君尘）：固定长度 800 DIP 下，歌曲前奏期先按短标题排版，
    /// 随后时间轴推进进入第一句歌词时，宿主宽度本就已是 800 DIP 不会再次触发 ApplyPrimaryLength；
    /// 歌词容器与文本必须立即自动展开至完整可用文字区，不能残留在旧标题宽度处提前渐隐截断。
    /// Reproduces the V1.4 user reports (Saturn / Gu Junchen): under Fixed 800 DIP, a song's intro lays out
    /// against the short title, and when timeline progression enters the first lyric line the host is already
    /// at 800 DIP and does not re-invoke ApplyPrimaryLength. The lyric container and text must expand
    /// immediately to the full available text zone with zero premature right-edge fade or clipping.
    /// </summary>
    [STATestMethod]
    public void FixedWidth_IntroToFirstLyricViaTimeline_ExpandsLyricContainerToFullWidthWithoutPrematureFade()
    {
        const double fixedLength = 800;
        ConfigureSettings(
            lengthMode: TaskbarLengthMode.Fixed,
            fixedLengthDip: fixedLength,
            lyricsAlignment: LyricsTextAlignment.Left,
            mediaTextAlignment: TaskbarMediaTextAlignment.Left,
            spectrumVisible: true,
            mediaControlsVisible: true,
            restOrder: [TaskbarRestComponent.MediaControls, TaskbarRestComponent.Spectrum]);

        WithHostedControl(fixedLength, (control, _) =>
        {
            var lyrics = CreateLyrics(
                new LyricLine(5, 11, "like you have a theme song playing in your head")
                {
                    Words =
                    [
                        new(5.0, 5.8, "like "),
                        new(5.8, 6.4, "you "),
                        new(6.4, 7.2, "have "),
                        new(7.2, 7.6, "a "),
                        new(7.6, 8.6, "theme "),
                        new(8.6, 11.0, "song playing in your head")
                    ]
                },
                new LyricLine(11, 17, "离去 我也可以一个人旅行看遍世间风景"));

            var baseTime = DateTimeOffset.UtcNow.AddSeconds(-6.8);
            var introSnapshot = CreateSnapshot(
                title: "Intro",
                artist: "Artist",
                lyrics: lyrics,
                position: 1.0,
                duration: 210,
                isPlaying: true,
                timelineUpdatedAt: DateTimeOffset.UtcNow);

            control.UpdateSongInfo(introSnapshot);

            var mainBorder = GetElement<Border>(control, "MainBorder");
            var songInfoPanel = GetElement<StackPanel>(control, "SongInfoStackPanel");
            var lyricsPanel = GetElement<Grid>(control, "SongLyricsPanel");
            var lyricsContainer = GetElement<Border>(control, "SongLyricsContainer");
            var lyricsText = GetElement<TextBlock>(control, "SongLyrics");

            Assert.AreEqual(fixedLength, mainBorder.Width, 0.01, "Host should settle at the configured fixed capsule width.");
            Assert.AreEqual(Visibility.Collapsed, lyricsPanel.Visibility, "Intro before first timestamp shows metadata.");

            // Simulate normal live playback ticks (smooth progression without seek jump) absorbed by TryApplyTimelineSnapshot.
            var firstLineSnapshot = AdvanceTimeline(control, introSnapshot, targetPosition: 7.8, baseTime);
            Assert.IsNotNull(firstLineSnapshot);

            Assert.AreEqual(Visibility.Visible, lyricsPanel.Visibility, "First lyric line must become visible.");
            double widthBeforeSettings = lyricsContainer.Width;

            Assert.IsTrue(songInfoPanel.Width >= 550, $"SongInfoStackPanel should span the full text zone in an 800 DIP capsule, got {songInfoPanel.Width:0.##}.");
            Assert.AreEqual(songInfoPanel.Width, lyricsContainer.Width, 0.01, "SongLyricsContainer must span the full text region.");
            Assert.AreEqual(lyricsContainer.Width, lyricsText.Width, 0.01, "SongLyrics TextBlock must match the full lyric container width.");
            Assert.IsNull(lyricsContainer.OpacityMask, "A lyric line that fits the full 800 DIP text zone must not carry a premature right-edge fade OpacityMask.");

            // Tweaking settings afterwards must produce the exact same full width (no hidden correction needed!).
            control.ApplyTaskbarExperienceSettings();
            Assert.AreEqual(lyricsContainer.Width, widthBeforeSettings, 0.01,
                $"Lyric container width before settings reapply ({widthBeforeSettings:0.##}) must already match post-settings width ({lyricsContainer.Width:0.##}).");
        });
    }

    /// <summary>
    /// 居中模式下前奏短标题会触发 MediaTextAnchorPolicy 收拢锚定宽度（_lastAnchorWidth）；
    /// 切到歌词后必须完整恢复到整段文字区宽度，且不能在后续跑马灯重放或鼠标离开时回弹到窄宽。
    /// Under centered alignment, a short intro title shrinks the centered anchor width; switching to lyrics must
    /// expand to the full text zone and keep that width across subsequent marquee replays.
    /// </summary>
    [STATestMethod]
    public void FixedWidth_CenteredMetadataToLyrics_ReclaimsFullTextWidthAndUpdatesReplayAnchor()
    {
        const double fixedLength = 720;
        ConfigureSettings(
            lengthMode: TaskbarLengthMode.Fixed,
            fixedLengthDip: fixedLength,
            lyricsAlignment: LyricsTextAlignment.Center,
            mediaTextAlignment: TaskbarMediaTextAlignment.Center,
            spectrumVisible: true,
            mediaControlsVisible: true);

        WithHostedControl(fixedLength, (control, _) =>
        {
            var lyrics = CreateLyrics(
                new LyricLine(4, 12, "离去 我也可以一个人旅行看遍这世界最辽阔的风景"));
            var intro = CreateSnapshot("Hi", "A", lyrics, position: 3.4, duration: 180, isPlaying: true, timelineUpdatedAt: DateTimeOffset.UtcNow);
            control.UpdateSongInfo(intro);

            var songInfoPanel = GetElement<StackPanel>(control, "SongInfoStackPanel");
            var lyricsContainer = GetElement<Border>(control, "SongLyricsContainer");
            var lyricsText = GetElement<TextBlock>(control, "SongLyrics");

            AdvanceTimeline(control, intro, targetPosition: 5.0);

            Assert.IsTrue(songInfoPanel.Width >= 480, $"Expected full centered text zone >= 480 DIP, got {songInfoPanel.Width:0.##}.");
            Assert.AreEqual(songInfoPanel.Width, lyricsContainer.Width, 0.01);
            Assert.AreEqual(lyricsContainer.Width, lyricsText.Width, 0.01);
            Assert.IsNull(lyricsContainer.OpacityMask, "Fitting centered lyric must not have a premature fade mask.");

            // Replaying marquee (e.g. hover leave / visibility toggle / appearance refresh) must retain full width.
            double expectedWidth = lyricsContainer.Width;
            control.ApplyAppearanceSettings();
            control.ApplyMarqueeLayout(expectedWidth);
            Assert.AreEqual(expectedWidth, lyricsContainer.Width, 0.01);
            Assert.AreEqual(expectedWidth, lyricsText.Width, 0.01);
            Assert.IsNull(lyricsContainer.OpacityMask);
        });
    }

    /// <summary>
    /// 仅开启频谱、关闭播控按钮时，前奏期频谱会紧随短标题编组在中部；切到歌词后，
    /// 歌词容器不仅要展开到全宽，频谱也必须退回最右侧，不能停留在歌词中间。
    /// With spectrum enabled and transport controls hidden, the intro pairs the spectrum beside the short title;
    /// when lyrics begin, the lyric container must expand to full width and the spectrum must move to the far right.
    /// </summary>
    [STATestMethod]
    public void FixedWidth_SpectrumOnlyWithoutTransport_MovesSpectrumToTrailingEdgeAndExpandsLyric()
    {
        const double fixedLength = 760;
        ConfigureSettings(
            lengthMode: TaskbarLengthMode.Fixed,
            fixedLengthDip: fixedLength,
            lyricsAlignment: LyricsTextAlignment.Left,
            mediaTextAlignment: TaskbarMediaTextAlignment.Left,
            spectrumVisible: true,
            mediaControlsVisible: false);

        WithHostedControl(fixedLength, (control, _) =>
        {
            var lyrics = CreateLyrics(
                new LyricLine(3, 10, "离去 我也可以一个人旅行不用谁陪在身旁"));
            var intro = CreateSnapshot("旅途", "歌手", lyrics, position: 2.4, duration: 200, isPlaying: true, timelineUpdatedAt: DateTimeOffset.UtcNow);
            control.UpdateSongInfo(intro);

            var spectrumSurface = GetElement<Border>(control, "TaskbarSpectrumHoverSurface");
            var songInfoPanel = GetElement<StackPanel>(control, "SongInfoStackPanel");
            var lyricsContainer = GetElement<Border>(control, "SongLyricsContainer");
            var lyricsText = GetElement<TextBlock>(control, "SongLyrics");

            AdvanceTimeline(control, intro, targetPosition: 4.0);

            Assert.IsTrue(songInfoPanel.Width >= 600, $"Expected full text width >= 600 DIP without transport controls, got {songInfoPanel.Width:0.##}.");
            Assert.AreEqual(songInfoPanel.Width, lyricsContainer.Width, 0.01);
            Assert.AreEqual(lyricsContainer.Width, lyricsText.Width, 0.01);
            Assert.IsTrue(spectrumSurface.Margin.Left >= fixedLength - 80,
                $"Spectrum should anchor to the far right (~{fixedLength - 45:0}), got Left={spectrumSurface.Margin.Left:0.##}.");
            Assert.IsNull(lyricsContainer.OpacityMask);
        });
    }

    /// <summary>
    /// 冷启动直接连接正在播放的歌词中段，且宿主经弹簧分步动画将胶囊从闲置宽度拉到固定宽度 800 DIP：
    /// 最终歌词容器、文本块与遮罩必须精确落在完整文字区，无残留窄宽。
    /// Cold start connecting mid-song directly onto an active lyric line while the host springs from idle width
    /// to Fixed 800 DIP must end with the lyric container, TextBlock, and fade mask matching the full text zone.
    /// </summary>
    [STATestMethod]
    public void FixedWidth_ColdStartMidSongWithProgressiveResize_SettlesAtFullLyricWidth()
    {
        const double fixedLength = 800;
        ConfigureSettings(
            lengthMode: TaskbarLengthMode.Fixed,
            fixedLengthDip: fixedLength,
            lyricsAlignment: LyricsTextAlignment.Left,
            mediaTextAlignment: TaskbarMediaTextAlignment.Left,
            spectrumVisible: true,
            mediaControlsVisible: true);

        WithHostedControl(fixedLength, (control, _) =>
        {
            // Simulate cold-start idle shrinkage first.
            control.UpdateSongInfo(MediaSnapshot.Disconnected);
            control.ApplyPrimaryLength(42);

            var lyrics = CreateLyrics(
                new LyricLine(0, 12, "like you have a theme song playing everywhere you go"));
            var active = CreateSnapshot("Theme Song", "Band", lyrics, position: 3.0, duration: 200, isPlaying: true, timelineUpdatedAt: DateTimeOffset.UtcNow);

            // Detach auto-snap and replay spring frames manually from 42 -> 240 -> 520 -> 800.
            control.UpdateSongInfo(active);
            control.ApplyPrimaryLength(240);
            control.ApplyPrimaryLength(520);
            control.ApplyPrimaryLength(fixedLength);

            var songInfoPanel = GetElement<StackPanel>(control, "SongInfoStackPanel");
            var lyricsContainer = GetElement<Border>(control, "SongLyricsContainer");
            var lyricsText = GetElement<TextBlock>(control, "SongLyrics");

            Assert.IsTrue(songInfoPanel.Width >= 550, $"Expected full text zone >= 550 DIP, got {songInfoPanel.Width:0.##}.");
            Assert.AreEqual(songInfoPanel.Width, lyricsContainer.Width, 0.01);
            Assert.AreEqual(lyricsContainer.Width, lyricsText.Width, 0.01);
            Assert.IsNull(lyricsContainer.OpacityMask, "After reaching 800 DIP, a fitting lyric must clear the overflow fade mask.");
        }, autoApplyDesiredSize: false);
    }

    /// <summary>
    /// 跨曲目切换、前奏、间奏空窗、暂停/恢复与无歌词长标题切换：任何阶段都不应沿用上一阶段的窄宽。
    /// Across track switches, intros, instrumental gaps, pause/resume, and long non-lyric titles,
    /// no phase may retain a stale narrow width from the previous phase.
    /// </summary>
    [STATestMethod]
    public void FixedWidth_TrackChangeInterludePauseResumeAndLongTitle_NeverRetainsStaleWidth()
    {
        const double fixedLength = 760;
        ConfigureSettings(
            lengthMode: TaskbarLengthMode.Fixed,
            fixedLengthDip: fixedLength,
            lyricsAlignment: LyricsTextAlignment.Left,
            mediaTextAlignment: TaskbarMediaTextAlignment.Left,
            spectrumVisible: true,
            mediaControlsVisible: true);

        WithHostedControl(fixedLength, (control, _) =>
        {
            var songInfoPanel = GetElement<StackPanel>(control, "SongInfoStackPanel");
            var lyricsContainer = GetElement<Border>(control, "SongLyricsContainer");
            var lyricsText = GetElement<TextBlock>(control, "SongLyrics");
            var titleContainer = GetElement<Border>(control, "SongTitleContainer");
            var titleText = GetElement<TextBlock>(control, "SongTitle");

            var track1Lyrics = CreateLyrics(
                new LyricLine(2, 8, "First track lyric line spanning nicely across the bar"));
            var t0 = DateTimeOffset.UtcNow;
            var track1 = CreateSnapshot("T1", "A1", track1Lyrics, position: 3.0, duration: 180, isPlaying: true, timelineUpdatedAt: t0);
            control.UpdateSongInfo(track1);
            double fullLyricWidth = lyricsContainer.Width;
            Assert.IsTrue(fullLyricWidth >= 510, $"Expected full lyric width >= 510 DIP, got {fullLyricWidth:0.##}.");

            // Track 2 starts with a short title in its intro, then enters verse 1, then an instrumental gap, then chorus.
            var track2Lyrics = CreateLyrics(
                new LyricLine(6, 12, "Track two verse one with plenty of words to test full width"),
                new LyricLine(12, 18, string.Empty),
                new LyricLine(18, 25, "Track two chorus returns after the instrumental interlude"));
            var track2Intro = CreateSnapshot("Go", "X", track2Lyrics, position: 5.4, duration: 220, isPlaying: true, timelineUpdatedAt: DateTimeOffset.UtcNow);
            control.UpdateSongInfo(track2Intro);

            // Verse 1 via timeline fast-path.
            var track2Verse = AdvanceTimeline(control, track2Intro, targetPosition: 7.0);
            Assert.AreEqual(fullLyricWidth, lyricsContainer.Width, 0.01, "Track 2 verse 1 must expand to full lyric width.");
            Assert.AreEqual(fullLyricWidth, lyricsText.Width, 0.01);
            Assert.IsNull(lyricsContainer.OpacityMask);

            // Instrumental gap -> falls back to metadata.
            var track2Gap = AdvanceTimeline(control, track2Verse, targetPosition: 14.0);
            Assert.AreEqual(Visibility.Collapsed, GetElement<Grid>(control, "SongLyricsPanel").Visibility);

            // Chorus resumes after instrumental gap -> must immediately expand back to full lyric width!
            var track2Chorus = AdvanceTimeline(control, track2Gap, targetPosition: 19.0);
            Assert.AreEqual(Visibility.Visible, GetElement<Grid>(control, "SongLyricsPanel").Visibility);
            Assert.AreEqual(fullLyricWidth, songInfoPanel.Width, 0.01, "Chorus after interlude must reclaim full text width.");
            Assert.AreEqual(fullLyricWidth, lyricsContainer.Width, 0.01);
            Assert.AreEqual(fullLyricWidth, lyricsText.Width, 0.01);
            Assert.IsNull(lyricsContainer.OpacityMask);

            // Pause & resume on chorus must keep full lyric width.
            control.UpdateSongInfo(track2Chorus with { Position = 20.0, IsPlaying = false, TimelineUpdatedAt = DateTimeOffset.UtcNow });
            Assert.AreEqual(fullLyricWidth, lyricsContainer.Width, 0.01);
            Assert.IsNull(lyricsContainer.OpacityMask);
            control.UpdateSongInfo(track2Chorus with { Position = 20.2, IsPlaying = true, TimelineUpdatedAt = DateTimeOffset.UtcNow });
            Assert.AreEqual(fullLyricWidth, lyricsContainer.Width, 0.01);
            Assert.IsNull(lyricsContainer.OpacityMask);

            // Track 3 has NO lyrics and a long title — must measure Track 3's title rather than clipping to Track 2's short "Go · X".
            var track3LongTitle = CreateSnapshot(
                "Bohemian Rhapsody (2011 Remastered Edition)",
                "Queen & Orchestra",
                lyrics: null,
                position: 10.0,
                duration: 354,
                isPlaying: true,
                timelineUpdatedAt: t0.AddSeconds(3));
            control.UpdateSongInfo(track3LongTitle);
            Assert.IsTrue(titleContainer.Width >= 300, $"Long non-lyric title should not clip to prior short title width, got {titleContainer.Width:0.##}.");
            Assert.AreEqual(titleContainer.Width, titleText.Width, 0.01);
        });
    }

    /// <summary>
    /// 当单句歌词确实超过固定宽度可用文字区时，跑马灯视口与右侧渐隐遮罩必须以完整文字区为边界，
    /// 而非停留在前奏短标题的窄宽度；切回较短歌词后遮罩必须清除。
    /// When a lyric genuinely exceeds the full fixed-width text region, the marquee viewport and right-edge
    /// fade mask must span the full text region (not the stale intro width), and switching to a shorter line
    /// must clear the mask.
    /// </summary>
    [STATestMethod]
    public void FixedWidth_UltraLongLyric_UsesFullRegionForFollowMarqueeAndClearsFadeWhenShortLineArrives()
    {
        const double fixedLength = 560;
        ConfigureSettings(
            lengthMode: TaskbarLengthMode.Fixed,
            fixedLengthDip: fixedLength,
            lyricsAlignment: LyricsTextAlignment.Left,
            mediaTextAlignment: TaskbarMediaTextAlignment.Left,
            spectrumVisible: true,
            mediaControlsVisible: true);

        WithHostedControl(fixedLength, (control, _) =>
        {
            var ultraLong = "This is an intentionally very long lyric line that definitely exceeds four hundred DIP even inside a wide fixed-width taskbar capsule so follow marquee engages cleanly";
            var shortLine = "Short clean line";
            var lyrics = CreateLyrics(
                new LyricLine(4, 14, ultraLong),
                new LyricLine(14, 20, shortLine));

            var intro = CreateSnapshot("Hi", "A", lyrics, position: 3.4, duration: 180, isPlaying: true, timelineUpdatedAt: DateTimeOffset.UtcNow);
            control.UpdateSongInfo(intro);

            var songInfoPanel = GetElement<StackPanel>(control, "SongInfoStackPanel");
            var lyricsContainer = GetElement<Border>(control, "SongLyricsContainer");
            var lyricsText = GetElement<TextBlock>(control, "SongLyrics");

            // Advance into ultra-long line via timeline.
            var longLine = AdvanceTimeline(control, intro, targetPosition: 4.5);

            Assert.IsTrue(songInfoPanel.Width >= 340, $"Full text region in 560 DIP capsule should be >= 340 DIP, got {songInfoPanel.Width:0.##}.");
            Assert.AreEqual(songInfoPanel.Width, lyricsContainer.Width, 0.01);
            Assert.AreEqual(lyricsContainer.Width, lyricsText.Width, 0.01);
            Assert.IsInstanceOfType<LinearGradientBrush>(lyricsContainer.OpacityMask,
                "An ultra-long lyric exceeding the full region should dissolve cleanly at the right edge of the full container.");

            // Advance into short line -> OpacityMask must clear completely.
            AdvanceTimeline(control, longLine, targetPosition: 15.0);
            Assert.AreEqual(songInfoPanel.Width, lyricsContainer.Width, 0.01);
            Assert.AreEqual(lyricsContainer.Width, lyricsText.Width, 0.01);
            Assert.IsNull(lyricsContainer.OpacityMask, "Short lyric line must clear the overflow OpacityMask.");
        });
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bug665_AutomaticLyricsRequestTheWholeWiderRowAndRecoverAfterAHostClamp(bool bilingual)
    {
        ConfigureSettings(TaskbarLengthMode.FollowContent, 285, LyricsTextAlignment.Left,
            TaskbarMediaTextAlignment.Left, true, true);
        SettingsManager.Current.TwoLineLyricsEnabled = bilingual;
        const string wide = "A long line of lyrics with enough empty space beside the taskbar to show every single word";
        WithHostedControl(1400, (bar, host) =>
        {
            double requested = 0;
            bar.DesiredSizeChanged += (_, args) => requested = args.Request.Width;
            var lyrics = CreateLyrics(new LyricLine(0, 10, bilingual ? "月光" : wide)
                { Translation = bilingual ? wide : null }, new LyricLine(10, 20, "夜色"));
            var song = CreateSnapshot("Song", "Artist", lyrics, 1, 20, false, DateTimeOffset.UtcNow);
            bar.UpdateSongInfo(song);
            host.UpdateLayout();
            var line = bilingual ? bar.SongLyricsSecondary : bar.SongLyrics;
            Assert.IsTrue(requested > 360, $"Only requested {requested} DIP");
            double full = requested;
            var probe = new TextBlock { FontFamily = line.FontFamily, FontWeight = line.FontWeight, FontSize = line.FontSize, Text = wide };
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            bar.ApplyPrimaryLength(320);
            host.UpdateLayout();
            var viewport = GetElement<Border>(bar, "SongLyricsContainer");
            Assert.IsTrue(viewport.Width < probe.DesiredSize.Width, $"Clamp left {viewport.Width} DIP for lyrics");
            bar.ApplyPrimaryLength(full);
            host.UpdateLayout();
            Assert.AreEqual(wide, line.Text);
            Assert.IsTrue(viewport.Width >= probe.DesiredSize.Width, $"{viewport.Width} < {probe.DesiredSize.Width}");
            bar.UpdateSongInfo(song with { Position = 12, TimelineUpdatedAt = DateTimeOffset.UtcNow });
            host.UpdateLayout();
            Assert.IsTrue(requested < full);
        });
    }

    /// <summary>
    /// 自动跟随内容模式在宿主可用上限夹住（前奏与歌词请求长度相同、宿主不重调 ApplyPrimaryLength）时，
    /// 同样必须把歌词区扩展到当前胶囊的全部可用文字区。
    /// Under FollowContent mode clamped to a host maximum where intro and lyric resolve to the same capsule width,
    /// transitioning from metadata to lyrics must still expand the lyric viewport to the full available text zone.
    /// </summary>
    [STATestMethod]
    public void FollowContent_ClampedAtConstantHostWidth_MetadataToLyricStillExpandsToFullTextRegion()
    {
        const double clampedHostLength = 340;
        ConfigureSettings(
            lengthMode: TaskbarLengthMode.FollowContent,
            fixedLengthDip: 285,
            lyricsAlignment: LyricsTextAlignment.Left,
            mediaTextAlignment: TaskbarMediaTextAlignment.Left,
            spectrumVisible: true,
            mediaControlsVisible: true);

        WithHostedControl(clampedHostLength, (control, _) =>
        {
            double appliedLength = clampedHostLength;
            control.DesiredSizeChanged += (_, args) =>
            {
                var clamped = Math.Min(clampedHostLength, Math.Max(clampedHostLength, args.Request.Width));
                if (Math.Abs(appliedLength - clamped) > 0.01)
                {
                    appliedLength = clamped;
                    control.ApplyPrimaryLength(clamped);
                }
            };

            var lyrics = CreateLyrics(
                new LyricLine(4, 12, "Every lyric uses the full available zone"));
            var intro = CreateSnapshot("X", "Y", lyrics, position: 3.4, duration: 180, isPlaying: true, timelineUpdatedAt: DateTimeOffset.UtcNow);

            // Host clamps capsule at 340 DIP before intro and keeps it at 340 DIP when lyrics start.
            control.ApplyPrimaryLength(clampedHostLength);
            control.UpdateSongInfo(intro);
            control.ApplyPrimaryLength(clampedHostLength);

            var songInfoPanel = GetElement<StackPanel>(control, "SongInfoStackPanel");
            var lyricsContainer = GetElement<Border>(control, "SongLyricsContainer");
            var lyricsText = GetElement<TextBlock>(control, "SongLyrics");

            // During the intro with short "X · Y", metadata layout shrinks MediaText to ~50 DIP.
            Assert.IsTrue(songInfoPanel.Width < 120, $"Intro with short title should initially pack tightly, got {songInfoPanel.Width:0.##}.");

            AdvanceTimeline(control, intro, targetPosition: 5.0);

            double widthBeforeSettings = lyricsContainer.Width;
            control.ApplyTaskbarExperienceSettings();
            double expectedFullWidth = lyricsContainer.Width;

            Assert.AreEqual(expectedFullWidth, widthBeforeSettings, 0.01,
                $"FollowContent clamped capsule must immediately expand to full text region ({expectedFullWidth:0.##}) rather than staying at {widthBeforeSettings:0.##}.");
            Assert.AreEqual(songInfoPanel.Width, lyricsContainer.Width, 0.01);
            Assert.AreEqual(lyricsContainer.Width, lyricsText.Width, 0.01);
        }, autoApplyDesiredSize: false);
    }

    /// <summary>
    /// 启用悬停层（HoverLayerEnabled = true）且歌词异步到达（先无歌词快照，再收到完整歌词）时，
    /// 歌词容器、悬停层与跑马灯视口都必须同步扩展到完整文字区，不残留在悬停最小宽（~220 DIP）处截断。
    /// With HoverLayerEnabled = true and asynchronous lyric arrival (null -> loaded), the lyric container,
    /// hover layer, and marquee viewport must all expand to the full text zone rather than clipping at the hover minimum width.
    /// </summary>
    [STATestMethod]
    public void FixedWidth_AsyncLyricsArrivalWithHoverLayerEnabled_ExpandsLyricAndHoverLayerToFullWidth()
    {
        const double fixedLength = 800;
        var experience = TaskbarExperienceSettings.Default with
        {
            LengthMode = TaskbarLengthMode.Fixed,
            FixedLengthDip = fixedLength,
            MediaTextAlignment = TaskbarMediaTextAlignment.Left,
            SpectrumVisible = true,
            MediaControlsVisible = true,
            HoverLayerEnabled = true,
            RestProgressVisible = true
        };
        SettingsManager.Replace(new AppSettings
        {
            LyricsEnabled = true,
            LyricsTextAlignment = LyricsTextAlignment.Left,
            CapsuleNextLinePreviewEnabled = true,
            LyricsSyllableHighlightEnabled = true,
            TaskbarExperience = experience.Normalize()
        });

        WithHostedControl(fixedLength, (control, _) =>
        {
            var t0 = DateTimeOffset.UtcNow;
            var initialNoLyrics = CreateSnapshot("Song", "Artist", lyrics: null, position: 6.0, duration: 200, isPlaying: true, timelineUpdatedAt: t0);
            control.UpdateSongInfo(initialNoLyrics);

            var songInfoPanel = GetElement<StackPanel>(control, "SongInfoStackPanel");
            var lyricsContainer = GetElement<Border>(control, "SongLyricsContainer");
            var lyricsText = GetElement<TextBlock>(control, "SongLyrics");
            var hoverLayer = GetElement<Border>(control, "TaskbarHoverLayer");

            // Async lyric load completes while playback is already inside line 1.
            var loadedLyrics = CreateLyrics(
                new LyricLine(4, 12, "like you have a theme song playing in your head right now"));
            control.UpdateSongInfo(initialNoLyrics with
            {
                Lyrics = loadedLyrics,
                Position = 6.5,
                TimelineUpdatedAt = t0.AddMilliseconds(250)
            });

            Assert.IsTrue(songInfoPanel.Width >= 550, $"Expected full text zone >= 550 DIP, got {songInfoPanel.Width:0.##}.");
            Assert.AreEqual(songInfoPanel.Width, lyricsContainer.Width, 0.01);
            Assert.AreEqual(lyricsContainer.Width, lyricsText.Width, 0.01);
            Assert.AreEqual(songInfoPanel.Width, hoverLayer.Width, 0.01);
            Assert.IsNull(lyricsContainer.OpacityMask);
        });
    }

    [STATestMethod]
    public void Bug251_EmptyOrNarrowHoverRetainsTheTitleAndDirectEntry()
    {
        var onlyProgress = new TaskbarHoverControlsSettings(false, false, false, false, true);
        var bar = TaskbarExperienceSettings.Default with
        {
            HoverLayerEnabled = true, HoverControls = onlyProgress, SpectrumVisible = false,
            MediaControlsVisible = false, FullLayerEnabled = true, FullPanelEntryVisible = true,
            LengthMode = TaskbarLengthMode.Fixed, FixedLengthDip = 340
        };
        SettingsManager.Replace(new AppSettings { TaskbarExperience = bar });
        Assert.AreEqual(0d, TaskbarExperiencePolicy.CalculateHoverLayerWidth(onlyProgress, false, bar.Density));
        Assert.AreEqual(0d, TaskbarExperiencePolicy.CalculateHoverLayerWidth(default(TaskbarHoverControlsSettings), true, bar.Density));
        WithHostedControl(340, (control, _) =>
        {
            var song = CreateSnapshot("May", "Rain", null, 12, 128, false, DateTimeOffset.UtcNow);
            var entry = GetElement<Button>(control, "TaskbarDirectFullPanelHandle");
            void Apply(int available, bool direct)
            {
                control.ApplyPrimaryLength(available);
                Assert.AreEqual(direct, entry.Visibility == Visibility.Visible);
                Assert.AreEqual(direct, entry.IsHitTestVisible);
            }
            control.UpdateSongInfo(song);
            Apply(340, false);
            Apply(120, true);
            Apply(340, false);
            control.UpdateSongInfo(song with { Duration = 0 });
            Apply(340, true);
            control.UpdateSongInfo(song);
            Apply(340, false);
            SettingsManager.SetTaskbarExperienceSettings(bar with { HoverControls = default });
            control.ApplyTaskbarExperienceSettings();
            Apply(340, true);
            SettingsManager.SetTaskbarExperienceSettings(bar with { HoverControls = default, FullPanelEntryVisible = false });
            control.ApplyTaskbarExperienceSettings();
            Apply(340, false);
        }, autoApplyDesiredSize: false);
    }

    [STATestMethod]
    public void Bug252_AllHoverCombinationsRenderWithTheReservedWidthAndGaps()
    {
        var bar = TaskbarExperienceSettings.Default with { HoverLayerEnabled = true };
        SettingsManager.Replace(new AppSettings { TaskbarExperience = bar });
        WithHostedControl(540, (control, _) =>
        {
            control.UpdateSongInfo(CreateSnapshot("May", "Rain", null, 12, 128, false, DateTimeOffset.UtcNow));
            var items = new[] { "TaskbarPreviousButton", "TaskbarPlayPauseButton", "TaskbarNextButton",
                "TaskbarDeviceButton", "TaskbarVolumeButton", "TaskbarHoverProgress" }
                .Select(name => GetElement<FrameworkElement>(control, name)).ToArray();
            var content = GetElement<Grid>(control, "TaskbarHoverContent");
            foreach (var gap in new[] { 4, 5, 18 })
            for (int mask = 0; mask < 32; mask++)
            {
                var controls = new TaskbarHoverControlsSettings((mask & 1) != 0, (mask & 2) != 0, (mask & 4) != 0,
                    (mask & 8) != 0, (mask & 16) != 0);
                SettingsManager.SetTaskbarExperienceSettings(bar with { HoverControls = controls, ComponentSpacingDip = gap });
                control.ApplyTaskbarExperienceSettings();
                var shown = items.Where(x => x.Visibility == Visibility.Visible).ToArray();
                Assert.AreEqual(mask == 0, shown.Length == 0);
                for (int i = 0; i < shown.Length; i++)
                    Assert.AreEqual(i == 0 ? 0d : gap, shown[i].Margin.Left, $"mask={mask} item={i}");
                double actual = shown.Length == 0 ? 0 : content.Margin.Left + content.Margin.Right +
                    shown.Sum(el => el.Width + el.Margin.Left + el.Margin.Right);
                Assert.AreEqual(TaskbarExperiencePolicy.CalculateHoverLayerWidth(controls, true, bar.Density, gap),
                    actual, 0.01, $"mask={mask} gap={gap}");
            }
        });
    }

    [STATestMethod]
    public void Bug495_JoiningAnOverflowingLineNearItsEndShowsTheTailWithoutQuadraticWork()
    {
        if (!MotionPolicy.ResolveCurrent().UseContinuousMotion)
            return; // The reduced motion path never starts the marquee.
        ConfigureSettings(TaskbarLengthMode.Fixed, 475, LyricsTextAlignment.Left,
            TaskbarMediaTextAlignment.Left, spectrumVisible: false, mediaControlsVisible: true);
        SettingsManager.Current.LyricsSyllableHighlightEnabled = false;
        WithHostedControl(475, (control, host) =>
        {
            void Play(int repeats)
            {
                var line = string.Concat(Enumerable.Repeat("初夏微风 Home ", repeats)) + "尾声";
                var lyrics = CreateLyrics(new LyricLine(0, 200, line));
                control.UpdateSongInfo(CreateSnapshot("First light", "依晨", lyrics, 185, 220, true, DateTimeOffset.UtcNow));
                host.UpdateLayout();
            }

            Play(4); // Warm the font and layout caches.
            long before = GC.GetAllocatedBytesForCurrentThread();
            Play(128);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            var text = GetElement<TextBlock>(control, "SongLyrics").Text;
            Assert.IsTrue(text.EndsWith("尾声", StringComparison.Ordinal));
            Assert.IsTrue(text.Length < 300, "The viewport should follow the current playback position.");
            Assert.IsTrue(allocated < 24 * 1024 * 1024, $"Joining the line allocated {allocated:N0} bytes.");
        });
    }

    [STATestMethod]
    public void Bug529_DesktopLyrics_ExposeTheWholeLineWithoutChangingSizeOrLosingTheVerticalTransform()
    {
        var shift = new TranslateTransform(0, 2);
        string original = string.Concat(Enumerable.Repeat("冬の花 · 세상 · cœur · звезда 🎶 ", 4));
        var label = new TextBlock { Text = original, FontSize = 16, TextTrimming = TextTrimming.CharacterEllipsis, RenderTransform = shift };
        var viewport = new LyricScrollViewport { Child = label };
        void Arrange(double width)
        {
            viewport.Measure(new Size(width, 36));
            viewport.Arrange(new Rect(0, 0, width, 36));
            viewport.UpdateLayout();
        }

        viewport.Follow(0, true, true);
        Arrange(172);
        Assert.IsTrue(viewport.ClipToBounds && label.ActualWidth > viewport.ActualWidth);
        Assert.AreEqual(0d, shift.X);
        viewport.Follow(.55, true, false);
        var middle = shift.X;
        Assert.IsTrue(middle < 0);
        viewport.Follow(.55, true, false);
        Assert.AreEqual(middle, shift.X);
        viewport.Follow(1, true, false);
        Assert.IsTrue(shift.X < middle && shift.X + label.ActualWidth <= 172);
        Assert.AreEqual(2d, shift.Y);
        Assert.AreEqual(original, label.Text);
        Arrange(2400);
        Assert.AreEqual(0d, shift.X);
        Arrange(172);
        Assert.IsTrue(shift.X < 0);
        label.Text = "星光如初";
        Arrange(172);
        Assert.AreEqual(0d, shift.X);
        label.Text = original;
        viewport.Follow(null, true, false);
        Arrange(172);
        Assert.AreEqual(0d, shift.X);
        Assert.IsTrue(label.ActualWidth <= 172);
    }

    [TestMethod]
    public void Bug529_ReadWindow_ReachesTheLastCharacterAndNeverSkipsAPage()
    {
        foreach (bool continuous in new[] { true, false })
        {
            double previous = 0;
            for (int i = 0; i <= 100; ++i)
            {
                double x = LyricScrollViewport.Offset(884, 210, i / 100d, continuous);
                Assert.IsTrue(x >= previous && x - previous < 210 && x <= 675);
                previous = x;
            }
            Assert.AreEqual(675d, previous);
            Assert.AreEqual(0d, LyricScrollViewport.Offset(80, 210, .7, continuous));
            Assert.AreEqual(0d, LyricScrollViewport.Offset(884, 0, .7, continuous));
            Assert.AreEqual(0d, LyricScrollViewport.Offset(884, 210, double.NaN, continuous));
        }
    }

    [STATestMethod]
    [DataRow(LayoutOrientation.Horizontal)]
    [DataRow(LayoutOrientation.Vertical)]
    public void TaskbarBilingualLyricsKeepTheTranslationInBothOrientations(LayoutOrientation direction)
    {
        ConfigureSettings(TaskbarLengthMode.Fixed, 400, LyricsTextAlignment.Left, TaskbarMediaTextAlignment.Left, false, true);
        SettingsManager.Current.TwoLineLyricsEnabled = true;
        WithHostedControl(400, (bar, host) =>
        {
            bar.ApplyLayout(WindowMode.Taskbar, direction, 100, 100);
            var lyrics = CreateLyrics(new LyricLine(0, 10, "Moonlight") { Translation = "月光" },
                new LyricLine(10, 20, "Starlight"));
            bar.UpdateSongInfo(CreateSnapshot("歌曲", "歌手", lyrics, .1, 20, false, DateTimeOffset.UtcNow));
            bar.ApplyPrimaryLength(400);
            host.UpdateLayout();
            Assert.AreEqual("Moonlight", bar.SongLyrics.Text);
            Assert.AreEqual("月光", bar.SongLyricsSecondary.Text);
            Assert.AreEqual(Visibility.Visible, bar.SongLyricsSecondaryContainer.Visibility);
            Assert.IsTrue(bar.SongLyricsSecondary.ActualHeight > 0 && bar.SongLyricsSecondary.ActualWidth > 0);
        });
    }

    [STATestMethod]
    public void Bug529_Island_PausedSeekMovesBothRowsOnlyWhenTheyBelongToTheSameLine()
    {
        ConfigureSettings(TaskbarLengthMode.Fixed, 400, LyricsTextAlignment.Left, TaskbarMediaTextAlignment.Left, false, true);
        SettingsManager.Current.TwoLineLyricsEnabled = true;
        string line = new string('月', 72) + "到家";
        string translation = new string('光', 80) + "入梦";
        WithHostedControl(400, (control, host) =>
        {
            control.ApplyLayout(WindowMode.DynamicIsland, LayoutOrientation.Horizontal, 100, 100);
            var lyrics = CreateLyrics(new LyricLine(0, 10, line) { Translation = translation }, new LyricLine(10, 20, "星光"));
            var snapshot = CreateSnapshot("歌曲", "歌手", lyrics, .1, 20, false, DateTimeOffset.UtcNow);
            control.UpdateSongInfo(snapshot);
            control.ApplyPrimaryLength(400);
            host.UpdateLayout();
            var primary = GetElement<TextBlock>(control, "SongLyrics");
            var secondary = GetElement<TextBlock>(control, "SongLyricsSecondary");
            Assert.AreEqual(line, primary.Text);
            Assert.AreEqual(translation, secondary.Text);
            control.UpdateSongInfo(snapshot with { Position = 9.9, TimelineUpdatedAt = DateTimeOffset.UtcNow });
            host.UpdateLayout();
            Assert.IsTrue(primary.Text.Length < line.Length && primary.Text.EndsWith("到家", StringComparison.Ordinal), primary.Text);
            Assert.IsTrue(secondary.Text.Length < translation.Length && secondary.Text.EndsWith("入梦", StringComparison.Ordinal), secondary.Text);
            foreach (var text in new[] { primary, secondary })
            {
                // The suffix can be wider than the viewport by a fractional glyph.
                // The moving layout clip would hide that glyph after translating.
                Assert.IsNull(VisualTreeHelper.GetClip(text));
                Assert.IsTrue(text.ActualWidth + text.RenderTransform.Value.OffsetX <= text.Width + 1);
            }
            Assert.IsTrue(GetElement<Border>(control, "SongLyricsContainer").ClipToBounds);
            Assert.IsTrue(GetElement<Border>(control, "SongLyricsSecondaryContainer").ClipToBounds);
            control.UpdateSongInfo(snapshot with { TimelineUpdatedAt = DateTimeOffset.UtcNow });
            Assert.AreEqual(line, primary.Text);
            Assert.AreEqual(translation, secondary.Text);
        }, autoApplyDesiredSize: false);
    }

    [STATestMethod]
    public void Bug529_OtherMonitor_KeepsOnlyTheLyricProgressClockAndHonorsDisplayOff()
    {
        ConfigureSettings(TaskbarLengthMode.Fixed, 400, LyricsTextAlignment.Left, TaskbarMediaTextAlignment.Left, false, true);
        WithHostedControl(400, (control, host) =>
        {
            var lyrics = CreateLyrics(new LyricLine(0, 10, new string('光', 80) + "结尾"));
            var snapshot = CreateSnapshot("歌曲", "歌手", lyrics, 2, 12, true, DateTimeOffset.UtcNow);
            control.UpdateSongInfo(snapshot);
            host.UpdateLayout();
            System.Windows.Threading.DispatcherTimer Timer(string name) =>
                (System.Windows.Threading.DispatcherTimer)typeof(TaskBarMediaControl).GetField(name,
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(control)!;
            var progress = Timer("_progressTimer");
            control.SetFullscreenGameSuspension(true, false);
            Assert.IsFalse(progress.IsEnabled);
            control.SetFullscreenGameSuspension(true, true);
            Assert.IsTrue(progress.IsEnabled && progress.Interval.TotalMilliseconds >= 100);
            Assert.IsFalse(Timer("_marqueeTimer").IsEnabled || Timer("_lyricHighlightTimer").IsEnabled);
            control.ApplyBackgroundPruneLevel(AFMediaBar.Classes.Abstractions.MemoryPruneLevel.DisplayOff);
            Assert.IsFalse(progress.IsEnabled);
            control.ApplyBackgroundPruneLevel(AFMediaBar.Classes.Abstractions.MemoryPruneLevel.None);
            Assert.IsTrue(progress.IsEnabled);
            control.UpdateSongInfo(snapshot with { IsPlaying = false, TimelineUpdatedAt = DateTimeOffset.UtcNow });
            Assert.IsFalse(progress.IsEnabled);
        });
    }

    [TestMethod]
    public void Bug529_FullscreenBounds_RespectNegativeOriginsAndSpanningGames()
    {
        var primary = new System.Windows.Rect(0, 0, 1920, 1080);
        var left = new System.Windows.Rect(-1920, 0, 1920, 1080);
        var above = new System.Windows.Rect(0, -1080, 1920, 1080);
        var both = new System.Windows.Rect(-1920, 0, 3840, 1080);
        Assert.IsTrue(FullscreenSuspensionPolicy.IsUncoveredTaskbar(primary, left));
        Assert.IsTrue(FullscreenSuspensionPolicy.IsUncoveredTaskbar(primary, above));
        Assert.IsFalse(FullscreenSuspensionPolicy.IsUncoveredTaskbar(both, left));
        Assert.IsFalse(FullscreenSuspensionPolicy.IsUncoveredTaskbar(primary, primary));
        Assert.IsFalse(FullscreenSuspensionPolicy.IsUncoveredTaskbar(primary, default));
    }

    [STATestMethod]
    [DataRow("#F1F2F4")]
    [DataRow("#16191D")]
    public void Bug577_SolidCapsulePreviewUsesTheSameInkAsTheCurrentLine(string fill)
    {
        ConfigureSettings(TaskbarLengthMode.Fixed, 480, LyricsTextAlignment.Left,
            TaskbarMediaTextAlignment.Left, false, true);
        SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with
        {
            CapsuleBackgroundMode = CapsuleBackgroundMode.SolidColor,
            CapsuleSolidColor = fill,
            CapsuleSolidOpacityPercent = 100
        };
        WithHostedControl(480, (bar, host) =>
        {
            bar.UpdateSongInfo(CreateSnapshot("Song", "Artist",
                CreateLyrics(new LyricLine(0, 10, "Moonlit sky"), new LyricLine(10, 20, "The distant shore")),
                1, 20, false, DateTimeOffset.UtcNow));
            host.UpdateLayout();
            if (SystemParameters.HighContrast)
            {
                Assert.IsInstanceOfType<SolidColorBrush>(bar.SongLyrics.Foreground);
                return;
            }
            // A palette from the cover can still be present for the spectrum.
            var field = PanelColorFieldPolicy.Resolve(null, Colors.Blue) with { LyricContext = Colors.Pink };
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(TaskBarMediaControl).GetField("_capsuleField", flags)!.SetValue(bar, field);
            typeof(TaskBarMediaControl).GetMethod("ApplyInlinePreviewForeground", flags)!.Invoke(bar, null);
            var gradient = (LinearGradientBrush)bar.SongLyrics.Foreground;
            var current = gradient.GradientStops[0].Color;
            var preview = gradient.GradientStops[^1].Color;
            Assert.AreEqual((current.R, current.G, current.B), (preview.R, preview.G, preview.B));
            Assert.AreEqual((byte)Math.Round(current.A * .62), preview.A);
        });
    }

    [STATestMethod]
    [DataRow(100d, false, false)]
    [DataRow(80d, false, true)]
    [DataRow(125d, true, true)]
    public void Bug574_DetachedWidthExpandsTheLyricViewportWithoutScalingTheFace(
        double thickness, bool corner, bool twoLines)
    {
        ConfigureSettings(TaskbarLengthMode.FollowContent, 320, LyricsTextAlignment.Left,
            TaskbarMediaTextAlignment.Left, true, true);
        SettingsManager.Current.TwoLineLyricsEnabled = twoLines;
        SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with { MediaFontSizePercent = 125 };
        var song = CreateSnapshot("海边", "歌手", CreateLyrics(new LyricLine(0, 30, new string('风', 72))
            { Translation = "A quiet afternoon by the sea" }), .1, 30, false, DateTimeOffset.UtcNow);

        WithHostedControl(360, (dock, host) =>
        {
            dock.SetTaskbarCorner(corner);
            dock.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal, 100, thickness);
            dock.UpdateSongInfo(song);
            dock.ApplyPrimaryLength(360);
            host.UpdateLayout();

            var monitor = new MonitorUtil.MonitorInfo { workArea = new Rect(0, 0, 1920, 1080), dpiX = 96, dpiY = 96 };
            var window = new GameCapsuleWindow(0, monitor,
                (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService)))
                { Left = -20000, Top = -20000, Opacity = 0 };
            try
            {
                var bar = window.Controls;
                bar.ApplyFloatingLayout(dock);
                window.Update(song);
                window.Show();
                var resize = typeof(GameCapsuleWindow).GetMethod("ApplyWidth", BindingFlags.Instance | BindingFlags.NonPublic)!;
                double previous = 0;
                int previousWidth = 0;
                foreach (int width in new[] { 280, 320, 384, 472, 640, 384 })
                {
                    resize.Invoke(window, [width]);
                    window.UpdateLayout();
                    Assert.AreEqual(width, window.ActualWidth, 1);
                    Assert.AreEqual(dock.SongLyrics.FontSize, bar.SongLyrics.FontSize, .01);
                    Assert.AreEqual(twoLines, bar.SongLyricsSecondaryContainer.IsVisible);
                    if (twoLines) Assert.AreEqual(dock.SongLyricsSecondary.FontSize, bar.SongLyricsSecondary.FontSize, .01);
                    Assert.AreEqual(1d, bar.TransformToAncestor(window).TransformBounds(new Rect(0, 0, 1, 1)).Height, .001);
                    Assert.AreEqual(dock.SongImageBorder.ActualWidth, bar.SongImageBorder.ActualWidth, .01);
                    Assert.AreEqual(dock.TaskbarRestPlayPauseButton.ActualWidth, bar.TaskbarRestPlayPauseButton.ActualWidth, .01);
                    Assert.IsTrue(bar.TaskbarRestPreviousButton.IsVisible && bar.TaskbarRestNextButton.IsVisible);
                    double text = bar.SongLyricsContainer.ActualWidth;
                    Assert.AreEqual(Math.Sign(width - previousWidth), Math.Sign(text - previous));
                    previous = text;
                    previousWidth = width;
                }
            }
            finally { window.Close(); }
        }, autoApplyDesiredSize: false);
    }

    [STATestMethod]
    public void Bug836_UnknownEndKeepsReportedLyricClockWithoutEnablingSeek()
    {
        var duration = MediaSessionGuard.Duration(TimeSpan.Zero, TimeSpan.MaxValue);
        Assert.AreEqual(0d, duration);
        var reported = MediaSessionGuard.Position(TimeSpan.FromSeconds(12), TimeSpan.Zero, duration);
        var now = DateTimeOffset.UtcNow;
        var lyrics = CreateLyrics(new LyricLine(2, 14, new string('测', 80)), new LyricLine(14, 19, "Next"));
        var snapshot = CreateSnapshot("Track", "Test", lyrics, reported, duration, true, now);
        var later = now.AddSeconds(1);
        Assert.AreEqual(0d, TaskbarExperiencePolicy.GetPosition(snapshot, later));
        Assert.AreEqual(13d, TaskbarExperiencePolicy.GetLyricPosition(snapshot, later));
        Assert.AreEqual(12d, TaskbarExperiencePolicy.GetLyricPosition(snapshot with { IsPlaying = false }, later));
        Assert.AreEqual(12d, TaskbarExperiencePolicy.GetLyricPosition(snapshot with { TimelineUpdatedAt = default }, later));
        Assert.AreEqual(0d, TaskbarExperiencePolicy.GetLyricPosition(snapshot with { Lyrics = null }, later));
        Assert.AreEqual(0d, TaskbarExperiencePolicy.GetLyricPosition(snapshot with { Position = 0 }, later));

        ConfigureSettings(TaskbarLengthMode.Fixed, 420, LyricsTextAlignment.Left,
            TaskbarMediaTextAlignment.Left, spectrumVisible: true, mediaControlsVisible: true);
        WithHostedControl(420, (control, host) =>
        {
            var intro = snapshot with { Position = 0, TimelineUpdatedAt = DateTimeOffset.UtcNow };
            control.UpdateSongInfo(intro);
            var verse = AdvanceTimeline(control, intro, 6);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var timer = (System.Windows.Threading.DispatcherTimer)control.GetType()
                .GetField("_marqueeTimer", flags)!.GetValue(control)!;
            timer.Stop();
            control.GetType().GetMethod("OnMotionPreferenceChanged", flags)!.Invoke(control,
                [null, new System.ComponentModel.PropertyChangedEventArgs(nameof(SystemParameters.ClientAreaAnimation))]);
            Assert.AreEqual(MotionPolicy.ResolveCurrent().UseContinuousMotion, timer.IsEnabled);
            void AdvanceFrame()
            {
                if (timer.IsEnabled) control.GetType().GetMethod("AdvanceMarqueeStep", flags)!.Invoke(control, null);
            }
            AdvanceFrame();
            Assert.IsTrue(control.TryGetFollowWindow(out _, out _, out var before, out _));
            var laterVerse = AdvanceTimeline(control, verse, 11);
            AdvanceFrame();
            Assert.IsTrue(control.TryGetFollowWindow(out _, out _, out var after, out _));
            Assert.IsTrue(after > before, $"Expected sung position to advance from {before}, got {after}");
            AdvanceTimeline(control, laterVerse, 15);
            StringAssert.Contains(GetElement<TextBlock>(control, "SongLyrics").Text, "Next");
            Assert.AreEqual(Visibility.Collapsed, GetElement<FrameworkElement>(control, "TaskbarRestProgress").Visibility);
        });
    }

    [STATestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public void VoiceprintFollowsPlaybackWithoutChangingTheTextSlot(bool dark, bool showCompactSpectrum)
    {
        ConfigureSettings(TaskbarLengthMode.Fixed, 348, LyricsTextAlignment.Left,
            TaskbarMediaTextAlignment.Left, showCompactSpectrum, true);
        SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with
        {
            CapsuleBackgroundMode = CapsuleBackgroundMode.SolidColor,
            CapsuleSolidColor = dark ? "#18191C" : "#F1F2F6",
            CapsuleSolidOpacityPercent = 100
        };
        WithHostedControl(348, (bar, host) =>
        {
            var lyrics = CreateLyrics(new LyricLine(0, 40, dark ? "声音渐渐落在窗前" : "The quiet sea"));
            var track = CreateSnapshot("Track", "Artist", lyrics, 12, 100, true, DateTimeOffset.UtcNow);
            bar.ApplyAdaptiveForegroundDecision(new PlayerForegroundDecision(dark, false));
            bar.UpdateSongInfo(track);
            bar.ApplyAppearanceSettings();
            host.UpdateLayout();
            var wave = GetElement<CapsuleVoiceprint>(bar, "SongVoiceprint");
            var text = GetElement<Grid>(bar, "SongInfoSurface");
            Assert.IsFalse(wave.IsHitTestVisible);
            Assert.IsFalse(bar.NeedsVoiceprintSamples);
            double before = text.ActualWidth;
            Assert.IsTrue(before > 50, $"text width {before}");
            SettingsManager.Current.SpectrumComponent = SettingsManager.Current.SpectrumComponent with { VoiceprintEnabled = true };
            bar.ApplyTaskbarExperienceSettings();
            host.UpdateLayout();
            bool continuous = MotionPolicy.ResolveCurrent().UseContinuousMotion;
            Assert.AreEqual(continuous, bar.NeedsVoiceprintSamples);
            Assert.AreEqual(showCompactSpectrum, bar.IsSpectrumPresented);
            Assert.AreEqual(before, text.ActualWidth, .01);
            Assert.AreEqual(before, wave.ActualWidth, .01);
            var sample = Enumerable.Range(0, PanelMelodyPolicy.MelodyBandCount)
                .Select(i => (float)(.05 + .94 * Math.Pow(Math.Cos(i * .42), 6))).ToArray();
            bar.ApplyVoiceprintSample(sample, System.Diagnostics.Stopwatch.GetTimestamp());
            host.UpdateLayout();
            if (Environment.GetEnvironmentVariable("MELOS_AUDIT_VISUALS") is { Length: > 0 } path)
            {
                System.IO.Directory.CreateDirectory(path);
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    (int)Math.Ceiling(bar.ActualWidth * 2), (int)Math.Ceiling(bar.ActualHeight * 2),
                    192, 192, PixelFormats.Pbgra32);
                bmp.Render(bar);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                using var output = System.IO.File.Create(System.IO.Path.Combine(path, $"Voiceprint-{dark}-192.png"));
                encoder.Save(output);
            }
            bar.ApplyHostVisibilitySuspension(true);
            Assert.IsFalse(bar.NeedsVoiceprintSamples);
            bar.ApplyHostVisibilitySuspension(false);
            Assert.AreEqual(continuous, bar.NeedsVoiceprintSamples);
            bar.UpdateSongInfo(track with { IsPlaying = false });
            Assert.IsFalse(bar.NeedsVoiceprintSamples);
            bar.UpdateSongInfo(track);
            Assert.AreEqual(continuous, bar.NeedsVoiceprintSamples);
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Vertical);
            Assert.IsFalse(bar.NeedsVoiceprintSamples);
        });
    }

    [STATestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Bug1432_SpotifyFastSkipsCommitLatestTextOnceAndNeverHoldAnotherPlayer(bool timeout)
    {
        ConfigureSettings(TaskbarLengthMode.Fixed, 420, LyricsTextAlignment.Left,
            TaskbarMediaTextAlignment.Left, spectrumVisible: false, mediaControlsVisible: true);
        WithHostedControl(420, (bar, _) =>
        {
            var cover = new DrawingImage(new GeometryDrawing(Brushes.Indigo, null,
                new RectangleGeometry(new Rect(0, 0, 24, 24))));
            cover.Freeze();
            var song = CreateSnapshot("First", "Artist", null, 24, 100, true, DateTimeOffset.UtcNow)
                with { SourceId = "Spotify.exe", Artwork = cover };
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            object? Field(string name) => bar.GetType().GetField(name, flags)!.GetValue(bar);
            bar.UpdateSongInfo(song);
            var next = song with { Title = "Next", Artwork = null, Position = 0 };
            bar.UpdateSongInfo(next);
            var timer = (System.Windows.Threading.DispatcherTimer)Field("_spotifyCoverWait")!;
            Assert.AreEqual(TimeSpan.FromMilliseconds(150), timer.Interval);
            Assert.IsTrue(timer.IsEnabled);
            var latest = next with { Title = "Latest" };
            bar.UpdateSongInfo(latest);
            Assert.AreSame(timer, Field("_spotifyCoverWait"));
            Assert.AreEqual("First", Field("_actualTitle"));
            if (timeout)
                bar.GetType().GetMethod("OnSpotifyCoverTimeout", flags)!.Invoke(bar, [null, EventArgs.Empty]);
            else
                bar.UpdateSongInfo(latest with { Artwork = cover });
            Assert.AreEqual("Latest", Field("_actualTitle"));
            Assert.AreEqual(1d, GetElement<FrameworkElement>(bar, "SongInfoStackPanel").Opacity, .001);
            Assert.IsFalse(timer.IsEnabled);
            Assert.IsNull(Field("_pendingSpotifySnapshot"));
            bar.UpdateSongInfo(latest with { Artwork = cover });
            Assert.AreEqual(Visibility.Collapsed, GetElement<FrameworkElement>(bar, "SongImagePlaceholder").Visibility);
            bar.UpdateSongInfo(next);
            Assert.IsTrue(timer.IsEnabled);
            bar.UpdateSongInfo(next with { Title = "Other", SourceId = "cloudmusic.exe" });
            Assert.IsFalse(timer.IsEnabled);
            bar.GetType().GetMethod("OnSpotifyCoverTimeout", flags)!.Invoke(bar, [null, EventArgs.Empty]);
            Assert.AreEqual("Other", Field("_actualTitle"));
        });
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bug927_SpotifyKeepsLyricsWithCoverWithoutFreezingCommandsOrProgress(bool timeout)
    {
        ConfigureSettings(TaskbarLengthMode.Fixed, 420, LyricsTextAlignment.Left,
            TaskbarMediaTextAlignment.Left, spectrumVisible: false, mediaControlsVisible: true);
        WithHostedControl(420, (bar, _) =>
        {
            static ImageSource Cover(Brush brush)
            {
                var image = new DrawingImage(new GeometryDrawing(brush, null, new RectangleGeometry(new Rect(0, 0, 24, 24))));
                image.Freeze();
                return image;
            }

            var first = CreateSnapshot("A", "Artist", CreateLyrics(new LyricLine(0, 90, "Moonlight")),
                70, 100, true, DateTimeOffset.UtcNow) with { SourceId = "Spotify.exe", Artwork = Cover(Brushes.Purple) };
            bar.UpdateSongInfo(first);
            var text = GetElement<TextBlock>(bar, "SongLyrics");
            StringAssert.Contains(text.Text, "Moonlight");
            var next = first with { Title = "B", Artwork = null, Position = 4, CanSkipNext = false,
                Lyrics = CreateLyrics(new LyricLine(0, 90, "Sunlight")) };
            bar.UpdateSongInfo(next);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            bar.GetType().GetMethod("RefreshTaskbarTimeline", flags)!.Invoke(bar, null);
            StringAssert.Contains(text.Text, "Moonlight");
            Assert.IsFalse(GetElement<Button>(bar, "TaskbarRestNextButton").IsEnabled);
            Assert.IsTrue(GetElement<ProgressBar>(bar, "TaskbarRestProgress").Value < 10);

            bar.UpdateSongInfo(next with { Position = 7 });
            StringAssert.Contains(text.Text, "Moonlight");
            if (timeout)
                bar.GetType().GetMethod("OnSpotifyCoverTimeout", flags)!.Invoke(bar, [null, EventArgs.Empty]);
            else
                bar.UpdateSongInfo(next with { Artwork = Cover(Brushes.Teal) });
            StringAssert.Contains(text.Text, "Sunlight");
            Assert.AreEqual(timeout ? Visibility.Visible : Visibility.Collapsed,
                GetElement<FrameworkElement>(bar, "SongImagePlaceholder").Visibility);
        });
    }

    private static void ConfigureSettings(
        TaskbarLengthMode lengthMode,
        double fixedLengthDip,
        LyricsTextAlignment lyricsAlignment,
        TaskbarMediaTextAlignment mediaTextAlignment,
        bool spectrumVisible,
        bool mediaControlsVisible,
        IReadOnlyList<TaskbarRestComponent>? restOrder = null)
    {
        var experience = TaskbarExperienceSettings.Default with
        {
            LengthMode = lengthMode,
            FixedLengthDip = fixedLengthDip,
            MediaTextAlignment = mediaTextAlignment,
            SpectrumVisible = spectrumVisible,
            MediaControlsVisible = mediaControlsVisible,
            RestComponentOrder = restOrder,
            HoverLayerEnabled = false,
            RestProgressVisible = true
        };
        SettingsManager.Replace(new AppSettings
        {
            LyricsEnabled = true,
            LyricsTextAlignment = lyricsAlignment,
            CapsuleNextLinePreviewEnabled = true,
            LyricsSyllableHighlightEnabled = true,
            TaskbarExperience = experience.Normalize()
        });
    }

    [STATestMethod]
    public void Bug991_FontOnlyChangesPublishNewGeometryWithoutAnotherTrack()
    {
        SettingsManager.Replace(new AppSettings());
        WithHostedControl(460, (control, _) =>
        {
            int layouts = 0;
            control.DesiredSizeChanged += (_, _) => layouts++;
            control.Resources["AppPlayerTextFontFamily"] = new FontFamily("Georgia");
            control.ApplyAppearanceSettings();
            Assert.IsTrue(layouts > 0);
            int first = layouts;
            control.ApplyAppearanceSettings();
            Assert.AreEqual(first, layouts, "Repainting the same surface should not remeasure it.");
            control.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Vertical, 100, 100);
            int vertical = layouts;
            control.Resources["AppPlayerTextFontFamily"] = new FontFamily("Consolas");
            control.ApplyAppearanceSettings();
            Assert.IsTrue(layouts > vertical);
        }, autoApplyDesiredSize: false);
    }

    [STATestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Bug1389_CornerRenderingAt192Dpi(bool dark)
    {
        ConfigureSettings(TaskbarLengthMode.Fixed, 445, LyricsTextAlignment.Left,
            TaskbarMediaTextAlignment.Left, true, true);
        SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with
        {
            TaskbarCornerEnabled = true,
            CapsuleBackgroundMode = CapsuleBackgroundMode.SolidColor,
            CapsuleSolidColor = dark ? "#18191C" : "#F1F2F6",
            CapsuleSolidOpacityPercent = 100
        };
        WithHostedControl(445, (bar, host) =>
        {
            var lyrics = CreateLyrics(new LyricLine(0, 40, dark ? "风穿过窗前的树影" : "A quiet afternoon by the sea"));
            bar.ApplyAdaptiveForegroundDecision(new PlayerForegroundDecision(dark, false));
            bar.UpdateSongInfo(CreateSnapshot("Track", "Artist", lyrics, 12, 100, true, DateTimeOffset.UtcNow));
            var slot = TaskbarWindow.ResolveCornerRange(new(12, 890), 2, bar.CornerMinimumPrimaryLength(48), out bool corner);
            Assert.IsTrue(corner);
            bar.SetTaskbarCorner(corner);
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal, 100, 100);
            bar.ApplyPrimaryLength(slot.Length / 2d);
            host.UpdateLayout();
            var surface = GetElement<FrameworkElement>(bar, "MainBorder");
            Assert.AreEqual(445d, bar.CurrentLayout!.Canvas.Width, .01);
            Assert.AreEqual(445d, surface.Width, .01);
            Assert.AreEqual(445d, surface.ActualWidth, 1 / VisualTreeHelper.GetDpi(surface).DpiScaleX);
            if (Environment.GetEnvironmentVariable("MELOS_AUDIT_VISUALS") is { Length: > 0 } path)
            {
                System.IO.Directory.CreateDirectory(path);
                // Corner mode draws over the taskbar itself. Sample the actual border
                // in its own coordinates, without the offscreen host's centering offset.
                var visual = new DrawingVisual();
                var bounds = new Rect(surface.RenderSize);
                using (var dc = visual.RenderOpen())
                {
                    dc.DrawRectangle(new SolidColorBrush((Color)ColorConverter.ConvertFromString(
                        SettingsManager.Current.TaskbarExperience.CapsuleSolidColor)), null, bounds);
                    var content = new VisualBrush(bar)
                    {
                        ViewboxUnits = BrushMappingMode.Absolute,
                        Viewbox = surface.TransformToAncestor(bar).TransformBounds(bounds)
                    };
                    dc.DrawRectangle(content, null, bounds);
                }
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    slot.Length, (int)Math.Ceiling(bounds.Height * 2), 192, 192, PixelFormats.Pbgra32);
                bmp.Render(visual);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                using var output = System.IO.File.Create(System.IO.Path.Combine(path, $"Corner-{dark}-192.png"));
                encoder.Save(output);
            }
        }, autoApplyDesiredSize: false);
    }

    private static void WithHostedControl(
        double hostWidth,
        Action<TaskBarMediaControl, Window> body,
        bool autoApplyDesiredSize = true)
    {
        Window? host = null;
        try
        {
            var control = new TaskBarMediaControl();
            double appliedLength = double.NaN;
            if (autoApplyDesiredSize)
            {
                control.DesiredSizeChanged += (_, args) =>
                {
                    // Mirror TaskbarWindow.ApplyDesiredSizeRequest: only call ApplyPrimaryLength when length actually changes.
                    var requested = args.Request.Width;
                    if (!double.IsFinite(appliedLength) || Math.Abs(appliedLength - requested) > 0.01)
                    {
                        appliedLength = requested;
                        control.ApplyPrimaryLength(requested);
                    }
                };
            }

            host = new Window
            {
                Content = control,
                Left = -20000,
                Top = -20000,
                Width = Math.Max(400, hostWidth + 40),
                Height = 90,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None
            };
            host.Show();
            control.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal, 100, 100);
            control.ApplyAppearanceSettings();
            control.ApplyTaskbarExperienceSettings();
            control.RefreshDesiredSize();

            body(control, host);
        }
        finally
        {
            host?.Close();
        }
    }

    private static LyricsResult CreateLyrics(params LyricLine[] lines) =>
        new("fixture", new LyricDocument(lines, LyricsSyncType.SyllableSynced, "YRC"));

    private static MediaSnapshot CreateSnapshot(
        string title,
        string artist,
        LyricsResult? lyrics,
        double position,
        double duration,
        bool isPlaying,
        DateTimeOffset timelineUpdatedAt) =>
        MediaSnapshot.Disconnected with
        {
            IsConnected = true,
            IsPlaying = isPlaying,
            CanPlayPause = true,
            CanSkipPrevious = true,
            CanSkipNext = true,
            SourceId = "test-player",
            SourceName = "TestPlayer",
            Title = title,
            Artist = artist,
            Lyrics = lyrics,
            Position = position,
            Duration = duration,
            PlaybackRate = 1.0,
            TimelineUpdatedAt = timelineUpdatedAt
        };

    private static MediaSnapshot AdvanceTimeline(
        TaskBarMediaControl control,
        MediaSnapshot current,
        double targetPosition,
        DateTimeOffset? unused = null)
    {
        var snapshot = current;
        var stamp = snapshot.TimelineUpdatedAt;
        // Advance in small <= 0.8 s timeline steps so TryApplyTimelineSnapshot treats each tick as smooth playback,
        // matching live SMTC/provider polling without triggering a seek-driven full UpdateSongInfo.
        while (snapshot.Position < targetPosition - 0.001)
        {
            var nextPos = Math.Min(targetPosition, snapshot.Position + 0.8);
            stamp = stamp.AddMilliseconds(1);
            snapshot = snapshot with { Position = nextPos, TimelineUpdatedAt = stamp };
            Assert.IsTrue(control.TryApplyTimelineSnapshot(snapshot),
                $"Smooth timeline step to {nextPos:0.##}s should use TryApplyTimelineSnapshot.");
        }

        return snapshot;
    }

    private static T GetElement<T>(TaskBarMediaControl control, string name) where T : class =>
        (T)(control.FindName(name) ?? throw new InvalidOperationException($"Element '{name}' not found."));
}
