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
