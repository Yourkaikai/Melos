using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 固定长度（及自动长度限宽）下横向任务栏歌词区域宽度、跑马灯视口与边缘渐隐遮罩的回归测试。
/// Regression tests for horizontal taskbar lyric viewport width, marquee layout, and edge-fade masks under fixed width and clamped follow-content sizing.
/// </summary>
[TestClass]
public sealed class FixedWidthLyricLayoutTests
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
