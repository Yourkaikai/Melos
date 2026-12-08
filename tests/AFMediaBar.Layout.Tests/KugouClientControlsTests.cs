using System.Windows.Interop;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Services;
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
    [DataRow("chrome.exe", false)]
    [DataRow("chrome-kugou", false)]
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
}
