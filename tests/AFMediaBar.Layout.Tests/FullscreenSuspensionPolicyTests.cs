using System.Windows;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// "全屏游戏挂起动效"的判定：独占全屏直接挂起；无边框全屏 = 满屏覆盖且无标题栏；
/// 桌面壳、自己的窗口、工具窗与带标题栏的普通最大化窗口（含任务栏自动隐藏导致的满屏）一律不挂起。
/// The fullscreen-game suspension test: exclusive fullscreen suspends outright; borderless fullscreen =
/// monitor-filling coverage without a caption; the desktop shell, our own windows, tool windows, and
/// captioned maximized windows (including auto-hide-taskbar monitor-filling) never suspend.
/// </summary>
[TestClass]
public sealed class FullscreenSuspensionPolicyTests
{
    [TestMethod]
    [DataRow("UnrealWindow", null, true)]
    [DataRow("UnityWndClass", "ZenlessZoneZero", true)]
    [DataRow("SDL_app", "CS2", true)]
    [DataRow("Other", "League of Legends", true)]
    [DataRow("Other", "VALORANT-Win64-Shipping", true)]
    [DataRow("Other", "NewGame-Win64-Shipping", true)]
    [DataRow("Other", "LeagueClientUx", false)]
    [DataRow("Other", null, false)]
    [DataRow("Chrome_WidgetWin_1", "chrome", false)]
    [DataRow("Chrome_WidgetWin_1", "msedge", false)]
    [DataRow("MozillaWindowClass", "firefox", false)]
    [DataRow("SDL_app", "vlc", false)]
    [DataRow("TXGuiFoundation", "QQLive", false)]
    [DataRow("Shell_TrayWnd", "explorer", false)]
    public void GameModeOnlyAdmitsRecognizedForegroundGames(string cls, string? process, bool game)
    {
        var screen = new Rect(-2560, 50, 2560, 1440);
        bool Matches(Rect frame) =>
            FullscreenSuspensionPolicy.CoversDisplay(frame, Rect.Empty, screen, screen, false, false) &&
            FullscreenSuspensionPolicy.IsGame(cls, process);
        Assert.AreEqual(game, Matches(screen));
        Assert.IsFalse(Matches(Rect.Inflate(screen, -100, -100)));
    }

    [TestMethod]
    public void Bug695_CaptionedFullscreenNeedsActualScreenFillingContent()
    {
        var screen = new Rect(-3840, -120, 3840, 2160);
        var frame = Rect.Inflate(screen, 8, 8);
        var workArea = new Rect(-3840, -120, 3840, 2112);
        var withTitle = new Rect(-3840, -88, 3840, 2128);
        Assert.IsTrue(FullscreenSuspensionPolicy.CoversDisplay(frame, screen, screen, workArea, true, false));
        Assert.IsFalse(FullscreenSuspensionPolicy.CoversDisplay(frame, withTitle, screen, workArea, true, false));
        Assert.IsTrue(FullscreenSuspensionPolicy.CoversDisplay(frame, screen, screen, workArea, true, true));
        Assert.IsFalse(FullscreenSuspensionPolicy.CoversDisplay(frame, workArea, screen, workArea, true, true));
        Assert.IsFalse(FullscreenSuspensionPolicy.CoversDisplay(frame, screen, screen, screen, true, true));
        Assert.IsFalse(FullscreenSuspensionPolicy.CoversDisplay(frame, Rect.Empty, screen, workArea, true, false));
        Assert.IsFalse(FullscreenSuspensionPolicy.CoversDisplay(workArea, workArea, screen, workArea, false, false));
        Assert.IsTrue(FullscreenSuspensionPolicy.CoversDisplay(screen, Rect.Empty, screen, workArea, false, false));
    }

    [TestMethod]
    public void Bug695_CrossingDisplaysReleasesOnlyUncoveredDocks()
    {
        var left = new Rect(-2560, -320, 2560, 1440);
        var right = new Rect(0, 0, 1920, 1080);
        foreach (var app in new[] { left, Rect.Inflate(right, 8, 8), left, Rect.Union(left, right) })
        {
            foreach (var screen in new[] { left, right })
            {
                bool covered = !FullscreenSuspensionPolicy.IsUncoveredTaskbar(app, screen);
                Assert.AreEqual(app.Contains(screen), covered);
                Assert.AreEqual(covered ? TaskbarHostVisibility.Collapsed : TaskbarHostVisibility.Visible,
                    TaskbarHostVisibilityPolicy.ResolveForPlacement(default, false, true, true, false, true, covered));
            }
        }
    }

    [TestMethod]
    [DataRow("Windows.UI.Core.CoreWindow", "StartMenuExperienceHost", false)]
    [DataRow("Windows.UI.Core.CoreWindow", "SEARCHHOST.EXE", false)]
    [DataRow("Windows.UI.Core.CoreWindow", "SearchUI.exe", false)]
    [DataRow("Windows.UI.Core.CoreWindow", "SearchApp", false)]
    [DataRow("Windows.UI.Core.CoreWindow", "ShellExperienceHost", false)]
    [DataRow("Windows.UI.Core.CoreWindow", "ShellHost.exe", false)]
    [DataRow("XamlExplorerHostIslandWindow", "SHELLHOST", false)]
    [DataRow("Windows.UI.Core.CoreWindow", "OtherShellHost.exe", true)]
    [DataRow("XamlExplorerHostIslandWindow", "explorer", false)]
    [DataRow("Shell_TrayWnd", null, false)]
    [DataRow("WorkerW", "explorer", false)]
    [DataRow("Windows.UI.Core.CoreWindow", "MusicPlayer", true)]
    [DataRow("Windows.UI.Core.CoreWindow", null, true)]
    [DataRow("ApplicationFrameWindow", "ApplicationFrameHost.exe", true)]
    [DataRow("CabinetWClass", "explorer", true)]
    [DataRow("UnrealWindow", "Game", true)]
    [DataRow("Chrome_WidgetWin_1", "msedge", true)]
    public void Bug635_StartAndSearchAreNotGamesEvenWhenTheirHostCoversTheMonitor(
        string windowClass, string? process, bool isApplication)
    {
        // A CoreWindow may be Start, a media player or a genuine game. Geometry alone is insufficient.
        var screen = new System.Windows.Rect(-1920, 0, 1920, 1080);
        Assert.IsTrue(ForegroundFullscreenPolicy.IsFullscreen(screen, screen));
        var isShell = FullscreenSuspensionPolicy.IsShellSurface(windowClass, process);
        Assert.AreEqual(isApplication, !isShell);
        foreach (var exclusive in new[] { false, true })
            Assert.AreEqual(isApplication, !isShell && FullscreenSuspensionPolicy.ShouldSuspendAnimations(
                false, false, false, windowClass, 1, exclusive));
    }

    [TestMethod]
    public void ExclusiveFullscreenSuspendsOutright()
    {
        Assert.IsTrue(FullscreenSuspensionPolicy.ShouldSuspendAnimations(
            isOwnProcess: false, isToolWindow: false, hasCaption: true,
            foregroundClassName: "Whatever", coverageRatio: 0.5, exclusiveFullscreenReported: true));
    }

    [TestMethod]
    public void BorderlessFullscreenSuspends()
    {
        Assert.IsTrue(FullscreenSuspensionPolicy.ShouldSuspendAnimations(
            isOwnProcess: false, isToolWindow: false, hasCaption: false,
            foregroundClassName: "UnrealWindow", coverageRatio: 1.0, exclusiveFullscreenReported: false));
    }

    [TestMethod]
    public void CaptionedMaximizedWindowNeverSuspends()
    {
        // 任务栏自动隐藏时，普通最大化的浏览器/文档恰好满屏（连越界边框一起算覆盖比 > 1），
        // 但它带标题栏样式——这正是与无边框全屏的唯一可靠区分。
        // With an auto-hide taskbar a maximised browser/document fills the monitor exactly (coverage > 1
        // counting the off-screen borders), but it keeps the caption style — the one reliable discriminator
        // against borderless fullscreen.
        Assert.IsFalse(FullscreenSuspensionPolicy.ShouldSuspendAnimations(
            isOwnProcess: false, isToolWindow: false, hasCaption: true,
            foregroundClassName: "Chrome_WidgetWin_1", coverageRatio: 1.02, exclusiveFullscreenReported: false));
    }

    [TestMethod]
    public void DesktopShellNeverSuspends()
    {
        // Progman/WorkerW 天然满屏且无标题栏。/ Progman/WorkerW are naturally borderless and monitor-filling.
        Assert.IsFalse(FullscreenSuspensionPolicy.ShouldSuspendAnimations(
            isOwnProcess: false, isToolWindow: false, hasCaption: false,
            foregroundClassName: "Progman", coverageRatio: 1.0, exclusiveFullscreenReported: false));
        Assert.IsTrue(FullscreenSuspensionPolicy.IsShellClassName("WORKERW"));
        Assert.IsTrue(FullscreenSuspensionPolicy.IsShellClassName("Shell_SecondaryTrayWnd"));
    }

    [TestMethod]
    public void OwnProcessAndToolWindowsNeverSuspend()
    {
        Assert.IsFalse(FullscreenSuspensionPolicy.ShouldSuspendAnimations(
            isOwnProcess: true, isToolWindow: false, hasCaption: false,
            foregroundClassName: "HwndWrapper[AFMediaBar]", coverageRatio: 1.0, exclusiveFullscreenReported: false));
        Assert.IsFalse(FullscreenSuspensionPolicy.ShouldSuspendAnimations(
            isOwnProcess: false, isToolWindow: true, hasCaption: false,
            foregroundClassName: "SomeOverlay", coverageRatio: 1.0, exclusiveFullscreenReported: false));
    }

    [TestMethod]
    public void PartialCoverageWindowNeverSuspends()
    {
        Assert.IsFalse(FullscreenSuspensionPolicy.ShouldSuspendAnimations(
            isOwnProcess: false, isToolWindow: false, hasCaption: false,
            foregroundClassName: "SomeWindow", coverageRatio: 0.8, exclusiveFullscreenReported: false));
    }
}
