using System.Runtime.InteropServices;
using System.Windows.Interop;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.QQMusic;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class KugouClientControlsTests
{
    [DataTestMethod]
    [DataRow("kugou", true)]
    [DataRow("KuGou", true)]
    [DataRow("KuGou.exe", true)]
    [DataRow(@"C:\Program Files (x86)\KuGou\KGMusic\KuGou.exe", true)]
    [DataRow("kgmusic.exe", true)]
    [DataRow("KuGouMusic.exe", true)]
    [DataRow("KuGouConcept.exe", true)]
    [DataRow("KuGou.KuGouMusic_1234!App", true)]
    [DataRow("58767KuGou.KuGou_abc123!App", true)]
    [DataRow("Tencent.KGMusic_xyz!App", true)]
    [DataRow("com.kugou.music", true)]
    [DataRow("chrome.exe", false)]
    [DataRow("chrome-kugou", false)]
    [DataRow("msedge-kugou", false)]
    [DataRow("Kugou.WAVE", false)]
    public void UsesOnlyTheVerifiedNativeKugouSession(string sourceId, bool expected) =>
        Assert.AreEqual(expected, KugouClientControls.IsSource(sourceId));

    [DataTestMethod]
    [DataRow("00:17/01:30", 17, 90)]
    [DataRow("1:01:10 / 1:14:03", 3670, 4443)]
    [DataRow("01:30/01:30", 90, 90)]
    public void ParsesCurrentAndTotalClockSeconds(string clock, int expectedPosition, int expectedDuration)
    {
        Assert.IsTrue(KugouClientControls.TryReadClock(clock, out var position, out var duration));
        Assert.AreEqual((double)expectedPosition, position);
        Assert.AreEqual((double)expectedDuration, duration);
    }

    [DataTestMethod]
    [DataRow("00:00/00:00")]
    [DataRow("01:33/01:30")]
    [DataRow("00:60/01:30")]
    [DataRow("00:20")]
    public void IgnoresEmptyOrInvalidTiming(string clock) =>
        Assert.IsFalse(KugouClientControls.TryReadClock(clock, out _, out _));

    [TestMethod]
    public void RequiresTheCurrentTrackCaptionRatherThanAnyKugouWindow()
    {
        Assert.IsTrue(KugouClientControls.MatchesCaption("Melo QA sample A - 酷狗音乐 ", "Melo QA sample A", ""));
        Assert.IsTrue(KugouClientControls.MatchesCaption("晴天 - 周杰伦 - 酷狗音乐", "晴天", "周杰伦"));
        Assert.IsTrue(KugouClientControls.MatchesCaption("周杰伦 - 晴天 - 酷狗音乐", "晴天", "周杰伦"));
        Assert.IsFalse(KugouClientControls.MatchesCaption("Melo QA sample B - 酷狗音乐 ", "Melo QA sample A", ""));
        Assert.IsFalse(KugouClientControls.MatchesCaption("桌面歌词 - 酷狗音乐", "Melo QA sample A", ""));
        Assert.IsFalse(KugouClientControls.MatchesCaption("Melo QA sample A - Chrome", "Melo QA sample A", ""));
    }

    [TestMethod]
    public void MatchesRotatedKugouMarqueeWindowCaptions()
    {
        const string expected = "Melo Kugou QA 1 - 酷狗音乐 ";
        for (int shift = 1; shift < expected.Length; shift += 4)
        {
            var rotated = expected[shift..] + expected[..shift];
            Assert.IsTrue(KugouClientControls.MatchesCaption(rotated, "Melo Kugou QA 1", ""));
        }

        const string withArtist = "晴天 - 周杰伦 - 酷狗音乐 ";
        var rotatedWithArtist = withArtist[5..] + withArtist[..5];
        Assert.IsTrue(KugouClientControls.MatchesCaption(rotatedWithArtist, "晴天", "周杰伦"));
        Assert.IsFalse(KugouClientControls.MatchesCaption(rotatedWithArtist, "七里香", "周杰伦"));
        Assert.IsFalse(KugouClientControls.MatchesCaption(expected[1..], "Melo Kugou QA 1", ""));
    }

    [STATestMethod]
    public void FailedModeChangeDismissesOnlyItsOwnedMenuWithoutInterveningInput()
    {
        static HwndSource Popup(string title, nint owner = 0) => new(new HwndSourceParameters(title, 0, 0)
        {
            WindowStyle = NativeMethods.WS_POPUP | 0x10000000, // WS_VISIBLE
            ExtendedWindowStyle = NativeMethods.WS_EX_NOACTIVATE | 0x80, // WS_EX_TOOLWINDOW
            ParentWindow = owner
        });

        using var player = Popup("Test player");
        using var menu = Popup("播放模式", player.Handle);
        using var unrelated = Popup("播放模式");
        using var otherPopup = Popup("播放列表", player.Handle);
        var pid = Environment.ProcessId;

        KugouClientControls.DismissOwnedModeMenu(menu.Handle, player.Handle, pid, 100, 101);
        KugouClientControls.DismissOwnedModeMenu(menu.Handle, player.Handle, pid, null, null);
        KugouClientControls.DismissOwnedModeMenu(menu.Handle, player.Handle, pid + 1, 100, 100);
        KugouClientControls.DismissOwnedModeMenu(unrelated.Handle, player.Handle, pid, 100, 100);
        KugouClientControls.DismissOwnedModeMenu(otherPopup.Handle, player.Handle, pid, 100, 100);
        Assert.IsTrue(NativeMethods.IsWindowVisible(menu.Handle));
        Assert.IsTrue(NativeMethods.IsWindowVisible(unrelated.Handle));
        Assert.IsTrue(NativeMethods.IsWindowVisible(otherPopup.Handle));

        KugouClientControls.DismissOwnedModeMenu(menu.Handle, player.Handle, pid, 100, 100);
        Assert.IsFalse(NativeMethods.IsWindowVisible(menu.Handle));
        Assert.IsTrue(NativeMethods.IsWindowVisible(player.Handle));
    }

    [TestMethod]
    public void SelectBestWindowPrefersVisibleMainWindowAndRejectsMultipleProcesses()
    {
        var sameProcess = new KugouClientControls.WindowCandidate[]
        {
            new(101, 4242, Visible: false, Minimized: false, Area: 1000 * 680),
            new(102, 4242, Visible: true, Minimized: false, Area: 320 * 90),
            new(103, 4242, Visible: true, Minimized: false, Area: 1120 * 720)
        };
        Assert.AreEqual(((nint)103, 4242), KugouClientControls.SelectBestWindow(sameProcess));

        var hiddenTray = new KugouClientControls.WindowCandidate[]
        {
            new(201, 4242, Visible: false, Minimized: false, Area: 320 * 90),
            new(202, 4242, Visible: false, Minimized: false, Area: 1080 * 700)
        };
        Assert.AreEqual(((nint)202, 4242), KugouClientControls.SelectBestWindow(hiddenTray));

        var twoProcesses = new KugouClientControls.WindowCandidate[]
        {
            new(301, 4242, Visible: true, Minimized: false, Area: 1080 * 700),
            new(302, 9999, Visible: true, Minimized: false, Area: 1080 * 700)
        };
        Assert.AreEqual(((nint)0, 0), KugouClientControls.SelectBestWindow(twoProcesses));
    }

    [TestMethod]
    public void MatchesVersionedEditionCollaborationAndZeroOrDoubleSpaceRotatedCaptions()
    {
        Assert.IsTrue(KugouClientControls.MatchesCaption("晴天 - 周杰伦 - 酷狗音乐2024", "晴天", "周杰伦"));
        Assert.IsTrue(KugouClientControls.MatchesCaption("晴天 - 周杰伦 - 酷狗概念版", "晴天", "周杰伦"));
        Assert.IsTrue(KugouClientControls.ArtistsMatchLoosely("Eminem feat. Rihanna", "Eminem / Rihanna"));
        Assert.IsTrue(KugouClientControls.ArtistsMatchLoosely("A × B", "A / B"));

        // Zero-space, double-space, and split-year rotated marquee captions.
        const string zeroSpace = "晴天 - 周杰伦 - 酷狗音乐";
        var rotatedZeroSpace = zeroSpace[3..] + zeroSpace[..3];
        Assert.IsTrue(KugouClientControls.MatchesCaption(rotatedZeroSpace, "晴天", "周杰伦"));

        const string doubleSpace = "晴天 - 周杰伦 - 酷狗音乐  ";
        var rotatedDoubleSpace = doubleSpace[6..] + doubleSpace[..6];
        Assert.IsTrue(KugouClientControls.MatchesCaption(rotatedDoubleSpace, "晴天", "周杰伦"));

        const string splitYear = "24 晴天 - 酷狗音乐20";
        Assert.IsTrue(KugouClientControls.MatchesCaption(splitYear, "晴天", ""));

        Assert.IsFalse(KugouClientControls.MatchesCaption("我爱 - 酷狗", "我爱", ""));
        Assert.IsFalse(KugouClientControls.MatchesCaption("七里香 - 周杰伦 - 酷狗音乐2024", "晴天", "周杰伦"));
    }

    [TestMethod]
    public void SeekClockConfirmationAcceptsVerifiedJumpsAndRejectsUnmovedClock()
    {
        Assert.IsTrue(KugouClientControls.IsSeekClockConfirmed(
            initialPosition: 15, targetPosition: 110, duration: 240, isPlaying: true,
            elapsed: TimeSpan.FromMilliseconds(350), observedPosition: 110));
        Assert.IsTrue(KugouClientControls.IsSeekClockConfirmed(
            initialPosition: 140, targetPosition: 30, duration: 240, isPlaying: false,
            elapsed: TimeSpan.FromMilliseconds(250), observedPosition: 31));
        Assert.IsFalse(KugouClientControls.IsSeekClockConfirmed(
            initialPosition: 15, targetPosition: 110, duration: 240, isPlaying: true,
            elapsed: TimeSpan.FromMilliseconds(350), observedPosition: 16));
        Assert.IsTrue(KugouClientControls.IsSeekClockConfirmed(
            initialPosition: 100, targetPosition: 1800, duration: 3600, isPlaying: true,
            elapsed: TimeSpan.FromMilliseconds(400), observedPosition: 1812, barWidth: 300));
        // Dropped small-delta click (2.5s forward) must NOT be falsely confirmed by scaled tolerance.
        Assert.IsFalse(KugouClientControls.IsSeekClockConfirmed(
            initialPosition: 15, targetPosition: 17.5, duration: 240, isPlaying: true,
            elapsed: TimeSpan.FromMilliseconds(200), observedPosition: 15.2, barWidth: 300));
    }

    [TestMethod]
    public void FallbackTimelineTimersStayActiveUnderIdleAndRecoverQuicklyWhenInitialStateMissing()
    {
        var normal = TimeSpan.FromMilliseconds(1250);
        Assert.AreEqual(TimeSpan.FromMilliseconds(500),
            MediaSessionService.ResolveFallbackTimelinePollInterval(needsInitialRead: true, MemoryPruneLevel.None, normal));
        Assert.AreEqual(TimeSpan.FromMilliseconds(500),
            MediaSessionService.ResolveFallbackTimelinePollInterval(needsInitialRead: true, MemoryPruneLevel.Idle, normal));
        Assert.AreEqual(normal,
            MediaSessionService.ResolveFallbackTimelinePollInterval(needsInitialRead: false, MemoryPruneLevel.None, normal));
        Assert.AreEqual(TimeSpan.FromMilliseconds(2000),
            MediaSessionService.ResolveFallbackTimelinePollInterval(needsInitialRead: false, MemoryPruneLevel.Idle, normal));

        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string mediaService = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Classes", "Services", "Media", "MediaSessionService.cs"));
        Assert.IsFalse(mediaService.Contains("kugou && isPlaying && _pruneLevel < MemoryPruneLevel.Idle", StringComparison.Ordinal),
            "UpdateKugouTimelineTimer must remain active under MemoryPruneLevel.Idle so track 2+ timelines never die.");
        Assert.IsFalse(mediaService.Contains("foobarNeedsTimeline && isPlaying && _pruneLevel < MemoryPruneLevel.Idle", StringComparison.Ordinal),
            "UpdateFoobarTimelineTimer must remain active under MemoryPruneLevel.Idle so track 2+ timelines never die.");
    }

    [TestMethod]
    public void MatchesAllSixteenMarqueeRotationsIncludingShiftNineFullwidthSpaceUnspacedDashAndLeadingArtist()
    {
        // BUG-072: All 16/16 rotations of "杨丞琳 - 雨爱 - 酷狗音乐 " must match, specifically shift=9 ("- 酷狗音乐 杨丞琳 - 雨爱 ").
        const string canonical = "杨丞琳 - 雨爱 - 酷狗音乐 ";
        Assert.AreEqual(16, canonical.Length);
        for (int shift = 0; shift < canonical.Length; shift++)
        {
            var rotated = canonical[shift..] + canonical[..shift];
            Assert.IsTrue(
                KugouClientControls.MatchesCaption(rotated, "雨爱", "杨丞琳"),
                $"Marquee rotation shift={shift} ('{rotated}') failed MatchesCaption.");
        }

        Assert.AreEqual("- 酷狗音乐 杨丞琳 - 雨爱 ", canonical[9..] + canonical[..9]);
        Assert.IsTrue(KugouClientControls.MatchesCaption("- 酷狗音乐 杨丞琳 - 雨爱 ", "雨爱", "杨丞琳"));

        // Fullwidth ideographic space (\u3000) marquee suffix.
        const string fullwidth = "杨丞琳 - 雨爱 - 酷狗音乐\u3000";
        for (int shift = 0; shift < fullwidth.Length; shift++)
        {
            var rotated = fullwidth[shift..] + fullwidth[..shift];
            Assert.IsTrue(
                KugouClientControls.MatchesCaption(rotated, "雨爱", "杨丞琳"),
                $"Fullwidth marquee rotation shift={shift} ('{rotated}') failed MatchesCaption.");
        }

        // Duplicate KuGou suffix must still be rejected.
        Assert.IsFalse(KugouClientControls.MatchesCaption("雨爱 - 酷狗音乐 - 雨爱 - 酷狗音乐", "雨爱", ""));

        // Unspaced dash "Artist-Title" fallback without breaking hyphenated artist/title names.
        Assert.IsTrue(KugouClientControls.MatchesCaption("周杰伦-晴天 - 酷狗音乐", "晴天", "周杰伦"));
        Assert.IsTrue(KugouClientControls.MatchesCaption("G-Eazy-Me, Myself & I - 酷狗音乐", "Me, Myself & I", "G-Eazy"));
        Assert.IsFalse(KugouClientControls.MatchesCaption("G-Eazy-Wrong Song - 酷狗音乐", "Me, Myself & I", "G-Eazy"));

        // Single-vs-multi-artist leading match when title matches, while keeping strict standalone artist check.
        Assert.IsTrue(KugouClientControls.MatchesCaption("千里之外 - 周杰伦 - 酷狗音乐", "千里之外", "周杰伦 / 费玉清"));
        Assert.IsTrue(KugouClientControls.MatchesCaption("千里之外 - 周杰伦、费玉清 - 酷狗音乐", "千里之外", "周杰伦"));
        Assert.IsFalse(KugouClientControls.MatchesCaption("千里之外 - 周杰伦 / 林俊杰 - 酷狗音乐", "千里之外", "周杰伦 / 费玉清"));
        Assert.IsTrue(KugouClientControls.ArtistsMatchLoosely("周杰伦", "周杰伦 / 费玉清", allowLeadingSingleArtist: true));
        Assert.IsTrue(KugouClientControls.ArtistsMatchLoosely("周杰伦 / 费玉清", "周杰伦", allowLeadingSingleArtist: true));
        Assert.IsFalse(KugouClientControls.ArtistsMatchLoosely("林俊杰", "周杰伦 / 费玉清", allowLeadingSingleArtist: true));
        Assert.IsFalse(KugouClientControls.ArtistsMatchLoosely("周杰伦", "周杰伦 / 费玉清"));
    }

    [TestMethod]
    public void ParsesSliderPercentAndSmoothsFallbackPositionWithoutRubberBanding()
    {
        // BUG-068: Parse slider percentage accValue strings and reject non-percentage/out-of-range values.
        Assert.IsTrue(KugouClientControls.TryParseSliderPercent("0%", out var f0));
        Assert.AreEqual(0.0, f0, 1e-6);
        Assert.IsTrue(KugouClientControls.TryParseSliderPercent("21%", out var f21));
        Assert.AreEqual(0.21, f21, 1e-6);
        Assert.IsTrue(KugouClientControls.TryParseSliderPercent("72%", out var f72));
        Assert.AreEqual(0.72, f72, 1e-6);
        Assert.IsTrue(KugouClientControls.TryParseSliderPercent("100%", out var f100));
        Assert.AreEqual(1.0, f100, 1e-6);
        Assert.IsTrue(KugouClientControls.TryParseSliderPercent(" 38.5 % ", out var f385));
        Assert.AreEqual(0.385, f385, 1e-6);

        Assert.IsFalse(KugouClientControls.TryParseSliderPercent(null, out _));
        Assert.IsFalse(KugouClientControls.TryParseSliderPercent("", out _));
        Assert.IsFalse(KugouClientControls.TryParseSliderPercent("限时免费听", out _));
        Assert.IsFalse(KugouClientControls.TryParseSliderPercent("21", out _));
        Assert.IsFalse(KugouClientControls.TryParseSliderPercent("-5%", out _));
        Assert.IsFalse(KugouClientControls.TryParseSliderPercent("105%", out _));
        Assert.IsFalse(KugouClientControls.TryParseSliderPercent("abc%", out _));

        // Monotonic smoothing within the same 1% bucket while playing (~2.31s per 1% on a 231s song).
        const double duration = 231.0;
        var trackKey = KugouClientControls.BuildTrackCacheKey("雨爱", "杨丞琳");
        var t0 = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

        var p0 = KugouClientControls.ResolvePercentFallbackPosition(
            trackKey, 0.21, duration, isPlaying: true, t0, previous: null, out var a0);
        Assert.AreEqual(231.0 * 0.21, p0, 1e-6);

        // 1.25s later still at "21%": advances smoothly instead of snapping back to 48.51s.
        var p1 = KugouClientControls.ResolvePercentFallbackPosition(
            trackKey, 0.21, duration, isPlaying: true, t0.AddSeconds(1.25), a0, out var a1);
        Assert.AreEqual(p0 + 1.25, p1, 1e-6);
        Assert.IsTrue(p1 > p0 && p1 < duration * 0.22);

        // 3.5s later still at "21%": stays strictly below bucketEnd (231 * 0.22 = 50.82).
        var p2 = KugouClientControls.ResolvePercentFallbackPosition(
            trackKey, 0.21, duration, isPlaying: true, t0.AddSeconds(3.5), a1, out var a2);
        Assert.IsTrue(p2 >= p1 && p2 < duration * 0.22);

        // Bucket advances to "22%": anchors cleanly to duration * 0.22.
        var p3 = KugouClientControls.ResolvePercentFallbackPosition(
            trackKey, 0.22, duration, isPlaying: true, t0.AddSeconds(4.0), a2, out var a3);
        Assert.AreEqual(duration * 0.22, p3, 1e-6);
        Assert.IsTrue(p3 > p2);

        // Paused: anchors cleanly to duration * fraction.
        var pPaused = KugouClientControls.ResolvePercentFallbackPosition(
            trackKey, 0.22, duration, isPlaying: false, t0.AddSeconds(5.0), a3, out _);
        Assert.AreEqual(duration * 0.22, pPaused, 1e-6);

        // Track switch with same percentage: anchors to new track's duration * fraction.
        var otherKey = KugouClientControls.BuildTrackCacheKey("晴天", "周杰伦");
        var pOther = KugouClientControls.ResolvePercentFallbackPosition(
            otherKey, 0.22, 269.0, isPlaying: true, t0.AddSeconds(5.5), a3, out _);
        Assert.AreEqual(269.0 * 0.22, pOther, 1e-6);

        // Bounded track duration LRU cache remembers verified durations and evicts beyond capacity (64).
        KugouClientControls.ClearFallbackStateForTests();
        try
        {
            KugouClientControls.RememberTrackDuration("雨爱", "杨丞琳", 231.0);
            Assert.IsTrue(KugouClientControls.TryGetRememberedTrackDuration("雨爱", "杨丞琳", out var remembered));
            Assert.AreEqual(231.0, remembered, 1e-6);

            for (int i = 0; i < 70; i++)
                KugouClientControls.RememberTrackDuration($"Song {i}", "Artist", 180 + i);
            Assert.IsFalse(KugouClientControls.TryGetRememberedTrackDuration("雨爱", "杨丞琳", out _));
            Assert.IsTrue(KugouClientControls.TryGetRememberedTrackDuration("Song 69", "Artist", out var latest));
            Assert.AreEqual(249.0, latest, 1e-6);
        }
        finally
        {
            KugouClientControls.ClearFallbackStateForTests();
        }
    }

    [TestMethod]
    public void MapsSliderBoundsForMinimizedStubTrayHiddenAndVisibleMixedDpiWindows()
    {
        // BUG-069: Live KuGou minimized geometry root=(-32000,-32000,1855x1260), slider=(-32000,-30882,1855x17),
        // clientRect=276x45 stub must NOT scale down to 276x45; maps directly to (0, 1126, width=1855, clampRight=1855).
        Assert.IsTrue(KugouClientControls.TryMapSliderInWindow(
            isMainWindow: true,
            isWindowMinimizedOrHidden: true,
            barLeft: -32000, barTop: -30882, barWidth: 1855, barHeight: 17,
            hasRootBounds: true, rootLeft: -32000, rootTop: -32000, rootWidth: 1855, rootHeight: 1260,
            hasClientBounds: true, clientOriginX: -32000, clientOriginY: -32000, clientRight: 276, clientBottom: 45,
            out var minX, out var minY, out var minWidth, out var minClamp));
        Assert.AreEqual(0, minX);
        Assert.AreEqual(1126, minY);
        Assert.AreEqual(1855, minWidth);
        Assert.AreEqual(1855, minClamp);

        // Tray-hidden (!IsWindowVisible) with zeroed client rect still maps cleanly via unscaled root bounds.
        Assert.IsTrue(KugouClientControls.TryMapSliderInWindow(
            isMainWindow: true,
            isWindowMinimizedOrHidden: true,
            barLeft: 100, barTop: 1198, barWidth: 1855, barHeight: 17,
            hasRootBounds: true, rootLeft: 100, rootTop: 80, rootWidth: 1855, rootHeight: 1260,
            hasClientBounds: false, clientOriginX: 0, clientOriginY: 0, clientRight: 0, clientBottom: 0,
            out var trayX, out var trayY, out var trayWidth, out var trayClamp));
        Assert.AreEqual(0, trayX);
        Assert.AreEqual(1126, trayY);
        Assert.AreEqual(1855, trayWidth);
        Assert.AreEqual(1855, trayClamp);

        // Visible mixed-DPI main window (150% accLocation vs 100% client rect) scales accurately.
        Assert.IsTrue(KugouClientControls.TryMapSliderInWindow(
            isMainWindow: true,
            isWindowMinimizedOrHidden: false,
            barLeft: 150, barTop: 1110, barWidth: 1800, barHeight: 18,
            hasRootBounds: true, rootLeft: 150, rootTop: 150, rootWidth: 1800, rootHeight: 1200,
            hasClientBounds: true, clientOriginX: 100, clientOriginY: 100, clientRight: 1200, clientBottom: 800,
            out var dpiX, out var dpiY, out var dpiWidth, out var dpiClamp));
        Assert.AreEqual(0, dpiX);
        Assert.AreEqual(646, dpiY);
        Assert.AreEqual(1200, dpiWidth);
        Assert.AreEqual(1200, dpiClamp);

        // Visible child HWND with mixed-DPI bounds also scales cleanly.
        Assert.IsTrue(KugouClientControls.TryMapSliderInWindow(
            isMainWindow: false,
            isWindowMinimizedOrHidden: false,
            barLeft: 300, barTop: 900, barWidth: 900, barHeight: 18,
            hasRootBounds: true, rootLeft: 300, rootTop: 870, rootWidth: 900, rootHeight: 90,
            hasClientBounds: true, clientOriginX: 200, clientOriginY: 580, clientRight: 600, clientBottom: 60,
            out var childX, out var childY, out var childWidth, out var childClamp));
        Assert.AreEqual(0, childX);
        Assert.AreEqual(26, childY);
        Assert.AreEqual(600, childWidth);
        Assert.AreEqual(600, childClamp);
    }

    [TestMethod]
    public void ResolvesKugouGuillemetAlbumArtistFallbackOnlyWhenAlbumTitleIsEmpty()
    {
        // BUG-072: KuGou puts "《黑马》" in AlbumArtist while leaving AlbumTitle empty.
        Assert.AreEqual("黑马", MediaSnapshotBuilder.ResolveEffectiveAlbumTitle("KuGou.exe", "", "《黑马》"));
        Assert.AreEqual("黑马", MediaSnapshotBuilder.ResolveEffectiveAlbumTitle("KuGou.KuGouMusic_1234!App", null, "  《 黑马 》 "));
        Assert.AreEqual("原始专辑", MediaSnapshotBuilder.ResolveEffectiveAlbumTitle("KuGou.exe", "原始专辑", "《黑马》"));
        Assert.AreEqual(string.Empty, MediaSnapshotBuilder.ResolveEffectiveAlbumTitle("KuGou.exe", "", "周杰伦"));
        Assert.AreEqual(string.Empty, MediaSnapshotBuilder.ResolveEffectiveAlbumTitle("KuGou.exe", "", "《》"));
        Assert.AreEqual(string.Empty, MediaSnapshotBuilder.ResolveEffectiveAlbumTitle("KuGou.exe", "", "《  》"));
        Assert.AreEqual(string.Empty, MediaSnapshotBuilder.ResolveEffectiveAlbumTitle("QQMusic.exe", "", "《黑马》"));
        Assert.AreEqual(string.Empty, MediaSnapshotBuilder.ResolveEffectiveAlbumTitle("Spotify.exe", "", "《黑马》"));
    }

    [STATestMethod]
    public void DetectsBlockingVerificationModalWithoutFalsePositivesOnNonModalToasts()
    {
        // BUG-071: Disabled owner or modal "安全验证" aborts favorite polling; non-modal toast "歌曲收藏成功" does not.
        static HwndSource Popup(string title, nint owner = 0) => new(new HwndSourceParameters(title, 80, 40)
        {
            WindowStyle = NativeMethods.WS_POPUP | 0x10000000, // WS_VISIBLE
            ExtendedWindowStyle = NativeMethods.WS_EX_NOACTIVATE | 0x80, // WS_EX_TOOLWINDOW
            ParentWindow = owner
        });

        using var player = Popup("雨爱 - 杨丞琳 - 酷狗音乐");
        Assert.IsFalse(KugouClientControls.HasBlockingModalPopup(player.Handle));

        using (Popup("歌曲收藏成功", player.Handle))
        {
            Assert.IsFalse(KugouClientControls.HasBlockingModalPopup(player.Handle));
        }

        // Win32 modal dialogs (such as KuGou's "安全验证" unlike challenge) disable the owner window.
        using (Popup("安全验证", player.Handle))
        {
            EnableWindow(player.Handle, false);
            try
            {
                Assert.IsTrue(KugouClientControls.HasBlockingModalPopup(player.Handle));
            }
            finally
            {
                EnableWindow(player.Handle, true);
            }
        }

        Assert.IsFalse(KugouClientControls.HasBlockingModalPopup(player.Handle));
        Assert.IsTrue(KugouClientControls.IsBlockingModalCaption("安全验证"));
        Assert.IsTrue(KugouClientControls.IsBlockingModalCaption("滑块验证"));
        Assert.IsFalse(KugouClientControls.IsBlockingModalCaption("歌曲收藏成功"));
        Assert.IsFalse(KugouClientControls.IsBlockingModalCaption(""));
    }

    [TestMethod]
    public void KugouFavoriteResolveKeyIgnoresDurationHydrationAndLiveBugInvariantsHold()
    {
        // BUG-068: KuGou Duration 0 -> actual hydration must produce the same favorite resolve key (avoid double fetch).
        var initial = MediaSnapshot.Disconnected with
        {
            IsConnected = true,
            SourceId = "KuGou.exe",
            Title = "雨爱",
            Artist = "杨丞琳",
            Duration = 0
        };
        var hydrated = initial with { Duration = 231.0 };
        Assert.AreEqual(
            QQMusicFavoriteService.BuildClientFavoriteResolveKey(initial, spotify: false, netEase: false),
            QQMusicFavoriteService.BuildClientFavoriteResolveKey(hydrated, spotify: false, netEase: false));

        // Non-KuGou/NetEase desktop sources still keep duration bucketing.
        var spotify0 = initial with { SourceId = "Spotify.exe", Duration = 0 };
        var spotify231 = spotify0 with { Duration = 231.0 };
        Assert.AreNotEqual(
            QQMusicFavoriteService.BuildClientFavoriteResolveKey(spotify0, spotify: true, netEase: false),
            QQMusicFavoriteService.BuildClientFavoriteResolveKey(spotify231, spotify: true, netEase: false));

        // Source-level invariants for BUG-068/069/070/071.
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string playbackMode = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Classes", "Services", "Media", "MediaSessionService.PlaybackMode.cs"));
        string kugouControls = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Classes", "Services", "Media", "KugouClientControls.cs"));

        Assert.IsTrue(playbackMode.Contains("outcome.IsBusy", StringComparison.Ordinal),
            "BUG-068 invariant: ReadKugouStateAsync must short-circuit on outcome.IsBusy without touching _kugouNullReads or _kugouState.");
        Assert.IsFalse(kugouControls.Contains("BackgroundPlayerWindow.TryOpen(", StringComparison.Ordinal),
            "BUG-069 invariant: kugou_ui is permanently WS_EX_LAYERED; TrySeekAsync must not depend on BackgroundPlayerWindow.TryOpen.");
        Assert.IsTrue(kugouControls.Contains("StateInvisible", StringComparison.Ordinal) &&
                      kugouControls.Contains("skipInvisible", StringComparison.Ordinal),
            "BUG-070 invariant: FindFooter must perform a visible-first pass skipping STATE_SYSTEM_INVISIBLE subtrees.");
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnableWindow(nint hWnd, [MarshalAs(UnmanagedType.Bool)] bool bEnable);
}
