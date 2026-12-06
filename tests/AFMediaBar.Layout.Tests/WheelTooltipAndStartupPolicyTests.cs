using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 滚轮提示文案、组合键判定与开机启动项命令行。
/// Wheel tooltip text, chord-key resolution, and the run-at-startup command line.
/// </summary>
[TestClass]
public sealed class WheelTooltipAndStartupPolicyTests
{
    /// <summary>
    /// 悬停时普通与组合滚轮各说各的动作，组合那一行必须带上当前按键的名字，否则用户得自己记住绑定。
    /// While hovering, the plain and chord wheels each state their own action, and the chord line has to name the current key or the
    /// user would have to remember the binding.
    /// </summary>
    [TestMethod]
    public void HintsNameTheSlotAndTheCurrentModifier()
    {
        Assert.AreEqual(
            "普通滚轮：下一首 / 上一首",
            WheelTooltipPolicy.BuildHint(WheelGestureSlot.Primary, InteractionModifier.Shift, "下一首 / 上一首"));
        Assert.AreEqual(
            "Shift 键 + 滚轮：切换播放器",
            WheelTooltipPolicy.BuildHint(WheelGestureSlot.Chord, InteractionModifier.Shift, "切换播放器"));
        Assert.AreEqual(
            "鼠标右键 + 滚轮：切换播放器",
            WheelTooltipPolicy.BuildHint(WheelGestureSlot.Chord, InteractionModifier.RightMouseButton, "切换播放器"));
        Assert.AreEqual("鼠标左键", WheelTooltipPolicy.BuildModifierName(InteractionModifier.LeftMouseButton));

        Assert.AreEqual("上一首 / 下一首", WheelTooltipPolicy.BuildActionName(WheelAction.PreviousNext));
        Assert.AreEqual("调节当前媒体音量", WheelTooltipPolicy.BuildActionName(TrayWheelBehavior.AdjustVolume));
        Assert.AreEqual("未绑定", WheelTooltipPolicy.BuildActionName(TrayWheelBehavior.Disabled));
        Assert.AreEqual("未绑定", WheelTooltipPolicy.BuildActionName((WheelAction)99));
    }

    /// <summary>
    /// 滚动之后提示要说结果，并且结果缺失时不能留下一个悬空的冒号。切歌方向按滚轮方向取名。
    /// After a scroll the tooltip states the result, and a missing result must not leave a dangling colon. The skip action is named
    /// after the wheel direction.
    /// </summary>
    [TestMethod]
    public void ResultsCarryTheOutcomeAndFallBackToTheActionName()
    {
        Assert.AreEqual("下一首：夜航", WheelTooltipPolicy.BuildResult("下一首", "夜航"));
        Assert.AreEqual("播放源：Spotify", WheelTooltipPolicy.BuildResult("播放源", "Spotify"));
        Assert.AreEqual("下一首", WheelTooltipPolicy.BuildResult("下一首", null));
        Assert.AreEqual("下一首", WheelTooltipPolicy.BuildResult("下一首", "   "));
        Assert.AreEqual("上一首", WheelTooltipPolicy.BuildSkipActionName(120));
        Assert.AreEqual("下一首", WheelTooltipPolicy.BuildSkipActionName(-120));

        Assert.AreEqual(
            "普通滚轮：切换输出设备（当前：扬声器）",
            WheelTooltipPolicy.BuildHintWithValue("普通滚轮：切换输出设备", "扬声器"));
        Assert.AreEqual(
            "普通滚轮：切换输出设备",
            WheelTooltipPolicy.BuildHintWithValue("普通滚轮：切换输出设备", null));
    }

    /// <summary>
    /// 无媒体时在音符上滚轮挑播放器，提示要显示当前候选的名字；没有名字时退回"快速启动"本身，
    /// 而不是显示一个后面什么都没有的冒号或空字符串。
    /// Wheeling over the note to pick a player while there is no media shows the current candidate's name; with no name it falls back to
    /// "quick launch" itself instead of a dangling colon or an empty string.
    /// </summary>
    [TestMethod]
    public void QuickLaunchPreviewNamesTheCandidate()
    {
        Assert.AreEqual("打开音乐软件：网易云音乐", WheelTooltipPolicy.BuildQuickLaunchPreview("网易云音乐"));
        Assert.AreEqual("打开音乐软件：网易云音乐", WheelTooltipPolicy.BuildQuickLaunchPreview("  网易云音乐  "));
        Assert.AreEqual("打开音乐软件", WheelTooltipPolicy.BuildQuickLaunchPreview(null));
        Assert.AreEqual("打开音乐软件", WheelTooltipPolicy.BuildQuickLaunchPreview("   "));
    }

    /// <summary>
    /// 组合键判定只有一处：媒体栏与托盘各自提供输入状态，但必须得到同一个结论。
    /// The chord rule lives in one place: the media bar and the tray supply their own input state and must reach the same conclusion.
    /// </summary>
    [TestMethod]
    public void ChordHeldFollowsTheSharedModifierOnly()
    {
        var shift = GlobalInteractionSettings.Default with { Modifier = InteractionModifier.Shift };
        var left = shift with { Modifier = InteractionModifier.LeftMouseButton };
        var right = shift with { Modifier = InteractionModifier.RightMouseButton };

        Assert.IsTrue(GlobalWheelGesturePolicy.IsChordHeld(shift, true, false, false));
        Assert.IsFalse(GlobalWheelGesturePolicy.IsChordHeld(shift, false, true, true));
        Assert.IsTrue(GlobalWheelGesturePolicy.IsChordHeld(left, false, true, false));
        Assert.IsFalse(GlobalWheelGesturePolicy.IsChordHeld(left, true, false, true));
        Assert.IsTrue(GlobalWheelGesturePolicy.IsChordHeld(right, false, false, true));
        Assert.IsFalse(GlobalWheelGesturePolicy.IsChordHeld(right, true, true, false));

        // 组合键按住时解析到组合动作，松开时回到普通动作。
        // Holding the chord key resolves to the chord action and releasing it falls back to the plain one.
        Assert.AreEqual(WheelAction.PreviousNext, shift.ChordWheelAction);
        Assert.AreEqual(WheelAction.CurrentApplicationVolume, shift.PrimaryWheelAction);
        Assert.AreEqual(TrayWheelBehavior.AdjustVolume, shift.TrayPrimaryWheelAction);
        Assert.AreEqual(TrayWheelBehavior.SwitchOutputDevice, shift.TrayChordWheelAction);
        Assert.AreEqual(
            shift.ChordWheelAction,
            GlobalWheelGesturePolicy.Resolve(shift, isShiftDown: true, false, false));
        Assert.AreEqual(
            shift.PrimaryWheelAction,
            GlobalWheelGesturePolicy.Resolve(shift, isShiftDown: false, false, false));
        Assert.AreEqual(
            right.TrayChordWheelAction,
            GlobalWheelGesturePolicy.ResolveTray(right, false, false, isRightButtonDown: true));
    }

    /// <summary>
    /// 启动项命令行必须加引号：安装目录可能含空格，不加引号时 Windows 会在第一个空格处断开，于是启动的是另一个路径。
    /// The startup command line has to quote the path: the installation directory can contain spaces, and without quotes Windows
    /// splits at the first space, which launches a different path.
    /// </summary>
    [TestMethod]
    public void StartupCommandLineQuotesThePathAndMatchingIgnoresDecorations()
    {
        Assert.AreEqual("\"C:\\Apps\\AF Media Bar\\AFMediaBar.exe\" --startup",
            StartupRegistrationPolicy.BuildCommandLine("C:\\Apps\\AF Media Bar\\AFMediaBar.exe"));
        // 已经带引号的路径不会变成双重引号。
        // An already quoted path does not become double quoted.
        Assert.AreEqual("\"C:\\Apps\\AFMediaBar.exe\" --startup",
            StartupRegistrationPolicy.BuildCommandLine("\"C:\\Apps\\AFMediaBar.exe\""));

        Assert.IsTrue(StartupRegistrationPolicy.Matches(
            "\"C:\\Apps\\AFMediaBar.exe\"",
            "C:\\Apps\\AFMediaBar.exe"));
        Assert.IsTrue(StartupRegistrationPolicy.Matches(
            "\"c:\\apps\\afmediabar.exe\"",
            "C:\\Apps\\AFMediaBar.exe"));
        Assert.IsTrue(StartupRegistrationPolicy.Matches(
            "\"C:\\Apps\\AFMediaBar.exe\" --minimized",
            "C:\\Apps\\AFMediaBar.exe"));
        // 未加引号的记录也能识别，但只比较第一个空格前的部分。
        // An unquoted entry is still recognized, comparing only the part before the first space.
        Assert.IsTrue(StartupRegistrationPolicy.Matches(
            "C:\\Apps\\AFMediaBar.exe --minimized",
            "C:\\Apps\\AFMediaBar.exe"));

        Assert.IsFalse(StartupRegistrationPolicy.Matches(null, "C:\\Apps\\AFMediaBar.exe"));
        Assert.IsFalse(StartupRegistrationPolicy.Matches("  ", "C:\\Apps\\AFMediaBar.exe"));
        Assert.IsFalse(StartupRegistrationPolicy.Matches("\"C:\\Other\\AFMediaBar.exe\"", "C:\\Apps\\AFMediaBar.exe"));
        Assert.IsFalse(StartupRegistrationPolicy.Matches("\"C:\\Apps\\AFMediaBar.exe\"", "  "));
    }

    [TestMethod]
    public void FirstRunOnboardingCardOpensOnlyOnceOnFreshInstall()
    {
        Assert.IsTrue(ConnectionPanelStatePolicy.ShouldShowFirstRunOnboardingCard(isFirstRun: true, alreadyShown: false));
        Assert.IsFalse(ConnectionPanelStatePolicy.ShouldShowFirstRunOnboardingCard(isFirstRun: true, alreadyShown: true));
        Assert.IsFalse(ConnectionPanelStatePolicy.ShouldShowFirstRunOnboardingCard(isFirstRun: false, alreadyShown: false));
    }

    [TestMethod]
    public void UpdateRedDotOnlyAppearsForAvailableOrReady()
    {
        Assert.IsTrue(ConnectionPanelStatePolicy.ShouldShowUpdateRedDot(UpdatePhase.Available));
        Assert.IsTrue(ConnectionPanelStatePolicy.ShouldShowUpdateRedDot(UpdatePhase.Ready));
        Assert.IsFalse(ConnectionPanelStatePolicy.ShouldShowUpdateRedDot(UpdatePhase.Idle));
        Assert.IsFalse(ConnectionPanelStatePolicy.ShouldShowUpdateRedDot(UpdatePhase.Checking));
        Assert.IsFalse(ConnectionPanelStatePolicy.ShouldShowUpdateRedDot(UpdatePhase.UpToDate));
        Assert.IsFalse(ConnectionPanelStatePolicy.ShouldShowUpdateRedDot(UpdatePhase.Downloading));
        Assert.IsFalse(ConnectionPanelStatePolicy.ShouldShowUpdateRedDot(UpdatePhase.Verifying));
        Assert.IsFalse(ConnectionPanelStatePolicy.ShouldShowUpdateRedDot(UpdatePhase.Skipped));
        Assert.IsFalse(ConnectionPanelStatePolicy.ShouldShowUpdateRedDot(UpdatePhase.ManualOnly));
        Assert.IsFalse(ConnectionPanelStatePolicy.ShouldShowUpdateRedDot(UpdatePhase.Failed));
    }

    [TestMethod]
    public void DataDirectoryOverrideHonorsEnvironmentVariable()
    {
        var sandboxPath = Path.Combine(Path.GetTempPath(), "MelosSandboxProbe");
        Assert.AreEqual(
            Path.GetFullPath(sandboxPath),
            SettingsPersistenceService.ResolveDefaultDataDirectory($"  {sandboxPath}  "));

        var defaultPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AFMediaBar");
        var previous = Environment.GetEnvironmentVariable(SettingsPersistenceService.DataDirectoryEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(SettingsPersistenceService.DataDirectoryEnvironmentVariable, null);
            Assert.IsFalse(SettingsPersistenceService.HasIsolatedDataDirectoryOverride);
            Assert.AreEqual(defaultPath, SettingsPersistenceService.ResolveDefaultDataDirectory(string.Empty));
        }
        finally
        {
            Environment.SetEnvironmentVariable(SettingsPersistenceService.DataDirectoryEnvironmentVariable, previous);
        }
    }

    [TestMethod]
    public void ConnectionPanelStatePolicyCoversAllSixStatesAndFormatting()
    {
        var playing = MediaSnapshot.Disconnected with { IsConnected = true, IsPlaying = true, Title = "晴天", SourceName = "QQ音乐" };
        var paused = playing with { IsPlaying = false };
        var emptyTitle = playing with { Title = string.Empty };

        var runningDiag = new UnconnectedPlayerDiagnostic(
            "netease", "网易云音乐", "cloudmusic", false, false, "Media.Diagnostic.Guide.NetEase",
            PlayerDiagnosticState.RunningWithoutSmtc, "cloudmusic");
        var playingDiag = new UnconnectedPlayerDiagnostic(
            "netease", "网易云音乐", "cloudmusic", false, true, "Media.Diagnostic.Guide.NetEase",
            PlayerDiagnosticState.PlayingWithoutSmtc, "cloudmusic");
        var emptyTitleDiag = new UnconnectedPlayerDiagnostic(
            "qqmusic", "QQ音乐", "QQMusic", false, true, "Media.Diagnostic.Guide.QQMusic",
            PlayerDiagnosticState.ConnectedEmptyTitle, "Tencent.QQMusic");
        var filteredDiag = new UnconnectedPlayerDiagnostic(
            "qqmusic", "QQ音乐", "QQMusic", true, true, "Media.Diagnostic.Guide.FilteredByAllowList",
            PlayerDiagnosticState.FilteredByAllowList, "Tencent.QQMusic");

        var qqPausedSession = new MediaSessionOption("qq", "Tencent.QQMusic", "QQ音乐", IsPlaying: false, IsSelected: true, TrackTitle: "晴天", IsBrowser: false);
        var chromePlayingSession = new MediaSessionOption("chrome", "chrome.exe", "Chrome", IsPlaying: true, IsSelected: false, TrackTitle: "Lo-Fi Study Beats Live 24/7 Stream", IsBrowser: true);

        // 1. ConnectedWithTitle
        var state1 = ConnectionPanelStatePolicy.Resolve(playing, [], [qqPausedSession], hasManualSelection: false);
        Assert.AreEqual(ConnectionPanelState.ConnectedWithTitle, state1.State);
        Assert.IsFalse(state1.ShowFullGuideOverlay);

        // 2. RunningWithoutSmtc
        var state2 = ConnectionPanelStatePolicy.Resolve(MediaSnapshot.Disconnected, [runningDiag], [], hasManualSelection: false);
        Assert.AreEqual(ConnectionPanelState.RunningWithoutSmtc, state2.State);
        Assert.IsTrue(state2.ShowFullGuideOverlay);
        Assert.AreEqual("netease", state2.Diagnostic?.PlayerId);

        // 3. PlayingWithoutSmtc (and ConnectedEmptyTitle treated identically)
        var state3a = ConnectionPanelStatePolicy.Resolve(MediaSnapshot.Disconnected, [playingDiag], [], hasManualSelection: false);
        Assert.AreEqual(ConnectionPanelState.PlayingWithoutSmtc, state3a.State);
        Assert.IsTrue(state3a.ShowFullGuideOverlay);

        var state3b = ConnectionPanelStatePolicy.Resolve(emptyTitle, [emptyTitleDiag], [], hasManualSelection: false);
        Assert.AreEqual(ConnectionPanelState.PlayingWithoutSmtc, state3b.State);
        Assert.IsTrue(state3b.ShowFullGuideOverlay);

        // 4. FilteredByAllowList
        var state4 = ConnectionPanelStatePolicy.Resolve(MediaSnapshot.Disconnected, [filteredDiag], [], hasManualSelection: false);
        Assert.AreEqual(ConnectionPanelState.FilteredByAllowList, state4.State);
        Assert.IsTrue(state4.ShowFullGuideOverlay);
        Assert.AreEqual("Tencent.QQMusic", state4.Diagnostic?.SourceId);

        // 5. DesktopPausedBrowserPlaying (non-destructive banner over player card)
        var state5 = ConnectionPanelStatePolicy.Resolve(paused, [], [qqPausedSession, chromePlayingSession], hasManualSelection: true);
        Assert.AreEqual(ConnectionPanelState.DesktopPausedBrowserPlaying, state5.State);
        Assert.IsFalse(state5.ShowFullGuideOverlay);
        Assert.IsTrue(state5.ShowRestoreAutoFollow);

        // 6. NoPlayerDetected + web manual guide option + chip truncation
        var state6 = ConnectionPanelStatePolicy.Resolve(MediaSnapshot.Disconnected, [], [], hasManualSelection: false);
        Assert.AreEqual(ConnectionPanelState.NoPlayerDetected, state6.State);
        Assert.IsTrue(state6.ShowFullGuideOverlay);

        var webGuide = ConnectionPanelStatePolicy.FindManualGuide("web");
        Assert.IsNotNull(webGuide);
        Assert.IsTrue(webGuide.ShowCopyWebFlagsButton);
        Assert.AreEqual("chrome://flags/#hardware-media-key-handling", ConnectionPanelStatePolicy.ChromeMediaKeysFlagUrl);
        Assert.AreEqual("QQ音乐 · 晴天", ConnectionPanelStatePolicy.FormatSessionChipLabel(qqPausedSession));
        StringAssert.StartsWith(ConnectionPanelStatePolicy.FormatSessionChipLabel(chromePlayingSession), "Chrome · ");
        StringAssert.EndsWith(ConnectionPanelStatePolicy.FormatSessionChipLabel(chromePlayingSession), "…");
    }
}
