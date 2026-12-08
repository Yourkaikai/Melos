using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class QQMusicSeekConfirmationTests
{
    private static readonly DateTimeOffset Dispatch = DateTimeOffset.UnixEpoch.AddMinutes(1);

    [TestMethod]
    public void NativeClockProvidesTheOriginWhenTheSmtcWrapperStillReportsAnOlderPosition()
    {
        var previousUpdate = Dispatch.AddMilliseconds(-500);
        var projected = QQMusicSeekConfirmation.Project(138, previousUpdate, Dispatch, true, 272);

        Assert.AreEqual(147.5, QQMusicSeekConfirmation.ResolveOrigin(projected, 147));
        Assert.AreEqual(147.75, QQMusicSeekConfirmation.ResolveOrigin(147.75, 147));
    }

    [TestMethod]
    public void NaturalPlaybackWithinTheTargetToleranceDoesNotConfirmASeek()
    {
        Assert.IsFalse(QQMusicSeekConfirmation.IsConfirmed(147.3, 148.3, 272, true,
            Dispatch, Dispatch.AddMilliseconds(-100), 148.3, Dispatch.AddSeconds(1)));
    }

    [TestMethod]
    public void PlayingReadbackUsesItsOwnTimestamp()
    {
        Assert.IsTrue(QQMusicSeekConfirmation.IsConfirmed(147.3, 152, 272, true,
            Dispatch, Dispatch.AddMilliseconds(-100), 154.4, Dispatch.AddSeconds(2.4)));
    }

    [TestMethod]
    public void MatchingPositionFromBeforeDispatchDoesNotConfirmASeek()
    {
        Assert.IsFalse(QQMusicSeekConfirmation.IsConfirmed(147.3, 152, 272, true,
            Dispatch, Dispatch.AddSeconds(-3), 152, Dispatch.AddSeconds(-1)));
    }

    [TestMethod]
    public void PausedReadbackDoesNotProjectPastTheRequestedPoint()
    {
        Assert.IsTrue(QQMusicSeekConfirmation.IsConfirmed(147.3, 122, 272, false,
            Dispatch, Dispatch.AddMilliseconds(-100), 122.5, Dispatch.AddSeconds(2.4)));
    }

    [TestMethod]
    public void LongRecordingsAllowTheNearestNativePixelWithoutConfirmingNaturalPlayback()
    {
        var previous = Dispatch.AddMilliseconds(-100);
        var readback = Dispatch.AddSeconds(1);
        Assert.IsTrue(QQMusicSeekConfirmation.IsConfirmed(1440, 1500, 3600, true,
            Dispatch, previous, 1504.2, readback, sliderSteps: 500));
        Assert.IsFalse(QQMusicSeekConfirmation.IsConfirmed(1440, 1443, 3600, true,
            Dispatch, previous, 1441, readback, sliderSteps: 500));
    }

    [TestMethod]
    public void NativeClockFallbackConfirmsRealJumpAndRejectsUnmovedPlayback()
    {
        var observed = Dispatch.AddMilliseconds(450);
        // Real jump from 16s to 91.6s -> native footer clock reads 01:31 (91s) or 01:32 (92s)
        Assert.IsTrue(QQMusicSeekConfirmation.IsNativeClockConfirmed(16.0, 91.61, 187.3, true,
            Dispatch, displayedSeconds: 92, observed, sliderSteps: 400));
        // Unmoved playback still at 00:16 (16s) must NOT confirm
        Assert.IsFalse(QQMusicSeekConfirmation.IsNativeClockConfirmed(16.0, 91.61, 187.3, true,
            Dispatch, displayedSeconds: 16, observed, sliderSteps: 400));
        // Unmoved playback IS eligible for a single recovery retry click
        Assert.IsTrue(QQMusicSeekConfirmation.ShouldRetryNativeClick(16.0, 91.61, 187.3, true,
            Dispatch, displayedSeconds: 16, observed));
        // Already-jumped playback must NOT trigger a duplicate retry click
        Assert.IsFalse(QQMusicSeekConfirmation.ShouldRetryNativeClick(16.0, 91.61, 187.3, true,
            Dispatch, displayedSeconds: 92, observed));
    }

    [TestMethod]
    public void QQMusicProgressFreshSessionNeverReusesStaleSharedManagerAndPanelDoesNotSwapSliderToolTip()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string qqProgress = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Classes", "Services", "Media", "QQMusicProgress.cs"));
        string interactions = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Views", "Windows", "TaskbarFullPanelWindow.Interactions.cs"));

        Assert.IsFalse(qqProgress.Contains("_sharedManager", StringComparison.Ordinal),
            "TryGetFreshQQSessionAsync must request a genuinely fresh SMTC session on demand instead of reusing a 5-10s stale singleton manager.");
        Assert.IsTrue(qqProgress.Contains("GlobalSystemMediaTransportControlsSessionManager.RequestAsync()", StringComparison.Ordinal),
            "TryGetFreshQQSessionAsync must call RequestAsync() fresh on seek.");
        Assert.IsFalse(interactions.Contains("ProgressSlider.ToolTip =", StringComparison.Ordinal),
            "ShowAudioFeedback must never overwrite ProgressSlider's XAML <ToolTip> element with a string (prevents WPF ToolTip parent exception).");
    }

    [TestMethod]
    public void ProjectNativeClockAdvancesPlayingElapsedTimeAndFreezesWhenPaused()
    {
        var observedAt = Dispatch.AddMilliseconds(220);
        var nowUtc = Dispatch.AddMilliseconds(520);
        Assert.AreEqual(92.8, QQMusicProgress.ProjectNativeClock(92, observedAt, nowUtc, paused: false, duration: 200), 1e-6);
        Assert.AreEqual(92.0, QQMusicProgress.ProjectNativeClock(92, observedAt, nowUtc, paused: true, duration: 200), 1e-6);
        Assert.AreEqual(200.0, QQMusicProgress.ProjectNativeClock(200, observedAt, nowUtc, paused: false, duration: 200), 1e-6);
    }

    [TestMethod]
    public void DesktopCardSeekHandlersUseUnifiedCommitAndPrewarm()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string desktopCode = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Views", "Windows", "DesktopMusicCardWindow.xaml.cs"));
        string desktopStyles = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Views", "Windows", "DesktopMusicCardWindow.Styles.cs"));

        Assert.IsFalse(desktopCode.Contains("_mediaSessionService.SeekAsync(", StringComparison.Ordinal),
            "DesktopMusicCardWindow lyric click handlers should route through CommitDesktopSeekAsync.");
        Assert.IsFalse(desktopStyles.Contains("_mediaSessionService.SeekAsync(", StringComparison.Ordinal),
            "DesktopMusicCardWindow hairline progress drag should route through CommitDesktopSeekAsync.");
        Assert.IsTrue(desktopStyles.Contains("_mediaSessionService.PrewarmSeekTarget();", StringComparison.Ordinal),
            "DesktopMusicCardWindow hairline progress press should prewarm native seek targets.");
    }

    [TestMethod]
    public void RedTeamGuardsVerifyQQTransportPrewarmSettingsSearchAndDarkModeBadge()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string qqTransport = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Classes", "Services", "Media", "QQMusicTransport.cs"));
        string qqProgress = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Classes", "Services", "Media", "QQMusicProgress.cs"));
        string settingsWin = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Views", "Windows", "SettingsWindow.xaml.cs"));
        string displayModes = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Views", "Pages", "DisplayModesPage.xaml"));

        Assert.IsFalse(qqTransport.Contains("FileMajorPart != 22", StringComparison.Ordinal),
            "QQMusicTransport must accept MinimumSupportedMajorVersion (>=20), not only v22.");
        Assert.IsTrue(qqProgress.Contains("!NativeMethods.IsWindowVisible(window) || NativeMethods.IsIconic(window)", StringComparison.Ordinal),
            "QQMusicProgress.PrewarmBarCache must never wake a hidden/minimized QQ Music window on hover.");
        Assert.IsFalse(settingsWin.Contains("INavigationView INavigationWindow.GetNavigation()", StringComparison.Ordinal),
            "SettingsWindow must not keep a throwing explicit INavigationWindow.GetNavigation() stub.");
        Assert.IsFalse(displayModes.Contains("Foreground=\"#FFFFFFFF\"", StringComparison.Ordinal),
            "DisplayModesPage AUTO badge must use AfSettingsPopupOnAccentBrush instead of hardcoded white.");

        var licenses = SettingsSearchIndex.Entries.Single(e =>
            e.Page == SettingsPageKey.About &&
            e.Keywords.Any(k => k.Contains("MIT", StringComparison.OrdinalIgnoreCase)));
        Assert.AreEqual(3, licenses.GroupIndex, "AboutPage Licenses group must point to index 3 (after Product, Update, Diagnostics).");

        var desktopOtherModes = SettingsSearchIndex.Entries.Single(e =>
            e.Page == SettingsPageKey.DisplayModes &&
            e.Mode == SettingsSearchMode.DesktopCard &&
            e.Keywords.Any(k => k.Contains("承载模式", StringComparison.Ordinal)));
        Assert.AreEqual(1, desktopOtherModes.GroupIndex, "DesktopCard OtherModes foldout must point to group index 1.");

        Assert.IsTrue(SettingsSearchIndex.Entries.Any(e => e.Keywords.Any(k => k.Contains("隐藏封面", StringComparison.Ordinal))),
            "SettingsSearchIndex should index the hide-artwork feature.");
    }
}
