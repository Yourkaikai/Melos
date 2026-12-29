using System;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// "全屏游戏挂起动效"的判定：前台窗口是独占全屏（shell 宣告 D3D 独占），或无边框全屏
/// （窗口几乎完全覆盖所在显示器、且没有标题栏样式）时，媒体条挂起装饰动画——
/// 游戏吃满 GPU/DWM 的时候，胶囊的旋转、辉光、液面都在和游戏抢合成预算，而且没人看它。
/// 三个排除项缺一不可：桌面壳（Progman/WorkerW 恰好满屏且无标题栏）、自己的窗口、
/// 工具窗；带标题栏的普通最大化窗口（即便因任务栏自动隐藏而满屏）不判定为全屏。
/// The fullscreen-game suspension test: when the foreground window is exclusive fullscreen (the shell
/// reports D3D exclusive) or borderless fullscreen (covering its monitor almost fully, with no caption
/// style), the bar suspends decorative animations — a game saturates the GPU/DWM and the capsule's spin,
/// glow, and liquid bob compete for composition budget that nobody is watching. Three exclusions are all
/// load-bearing: the desktop shell (Progman/WorkerW cover the monitor exactly and have no caption), our
/// own windows, and tool windows; a normal maximized window (even monitor-filling thanks to an auto-hide
/// taskbar) is never fullscreen because it keeps its caption style.
/// </summary>
public static class FullscreenSuspensionPolicy
{
    // The caller first checks display coverage, foreground ownership and shell exclusions.
    // Reuse the foreground name. Never enumerate processes or inspect game content.
    private static readonly HashSet<string> GameProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "VALORANT-Win64-Shipping", "cs2", "csgo", "League of Legends", "dota2",
        "ZenlessZoneZero", "YuanShen", "GenshinImpact", "StarRail", "Overwatch",
        "r5apex", "r5apex_dx12", "TslGame", "RainbowSix", "RainbowSix_Vulkan",
        "Destiny2", "GTA5", "GTA5_Enhanced", "Minecraft.Windows", "RocketLeague"
    };

    internal static bool IsGame(string windowClass, string? processName) =>
        windowClass is "UnrealWindow" or "UnityWndClass" or "Valve001" ||
        processName != null && (GameProcesses.Contains(processName) ||
            processName.EndsWith("-Win64-Shipping", StringComparison.OrdinalIgnoreCase));

    // BUG-695: a 4K work area alone can clear a 97% coverage test. Some video
    // surfaces retain WS_CAPTION. Require screen-filling client bounds there;
    // with WS_MAXIMIZE too, they must extend beyond a reserved taskbar band.
    internal static bool CoversDisplay(Rect frame, Rect client, Rect monitor, Rect workArea,
        bool hasCaption, bool maximized)
    {
        if (!ForegroundFullscreenPolicy.IsFullscreen(frame, monitor)) return false;
        if (!hasCaption) return true;
        if (!ForegroundFullscreenPolicy.IsFullscreen(client, monitor)) return false;
        return !maximized || (!workArea.IsEmpty && workArea.Width > 0 && workArea.Height > 0 &&
            !ForegroundFullscreenPolicy.IsFullscreen(workArea, monitor));
    }

    // A focused video control or menu can be a small owned popup. Only its
    // own visible, same-screen, same-process parent may supply coverage.
    internal static bool CanUseFullscreenOwner(int popupPid, int ownerPid, int ownerExStyle,
        bool visible, bool minimized, bool sameMonitor) =>
        popupPid > 0 && popupPid == ownerPid && popupPid != Environment.ProcessId &&
        visible && !minimized && sameMonitor &&
        (ownerExStyle & (0x80 | AFMediaBar.Classes.Interop.NativeMethods.WS_EX_TRANSPARENT)) == 0;

    internal static Rect ContentBounds(Rect frame, Rect client) => client.IsEmpty ? frame : client;

    // A fullscreen game may span several displays. Treat unknown geometry
    // as covered and do not hide a neighbouring bar just for a frame overhang.
    internal static bool IsUncoveredTaskbar(Rect content, Rect trayMonitor) =>
        !content.IsEmpty && content.Width > 0 && content.Height > 0 &&
        !trayMonitor.IsEmpty && trayMonitor.Width > 0 && trayMonitor.Height > 0 &&
        !ForegroundFullscreenPolicy.IsFullscreen(content, trayMonitor);

    /// <summary>覆盖比阈值：满屏判定线。普通最大化窗口连越界边框一起算也显著超过它，但被
    /// 标题栏排除项拦下；无边框全屏恰好等于 1。/ Coverage threshold for "fills the monitor". A normal
    /// maximized window (borders overflowing off-screen) also clears it but is caught by the caption
    /// exclusion; true borderless fullscreen measures 1.</summary>
    public const double CoverageThreshold = 0.97;

    /// <summary>桌面壳与任务栏的窗口类名：它们天然满屏无边框，必须显式排除。
    /// Shell/taskbar class names: naturally borderless and monitor-filling, so explicitly excluded.</summary>
    public static readonly string[] ExcludedClassNames =
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "MultitaskingViewFrame"
    };

    /// <summary>是否应该挂起动效。/ Whether animations should suspend.</summary>
    /// <param name="isOwnProcess">前台窗口是否属于本进程。/ Whether the foreground window belongs to this process.</param>
    /// <param name="isToolWindow">前台窗口是否带 WS_EX_TOOLWINDOW（浮动工具条一类）。/ Whether the foreground window has WS_EX_TOOLWINDOW.</param>
    /// <param name="hasCaption">前台窗口是否带 WS_CAPTION 样式。/ Whether the foreground window has the WS_CAPTION style.</param>
    /// <param name="foregroundClassName">前台窗口类名。/ The foreground window's class name.</param>
    /// <param name="coverageRatio">前台窗口面积与其所在显示器面积之比。/ Foreground window area over its monitor's area.</param>
    /// <param name="exclusiveFullscreenReported">shell 是否宣告 D3D 独占全屏。/ Whether the shell reports D3D exclusive fullscreen.</param>
    public static bool ShouldSuspendAnimations(
        bool isOwnProcess,
        bool isToolWindow,
        bool hasCaption,
        string foregroundClassName,
        double coverageRatio,
        bool exclusiveFullscreenReported)
    {
        // 独占全屏是 shell 的直接宣判，绕过一切几何推断。
        // Exclusive fullscreen is the shell's own verdict and bypasses every geometric inference.
        if (exclusiveFullscreenReported)
        {
            return true;
        }

        if (isOwnProcess || isToolWindow)
        {
            return false;
        }

        if (IsShellClassName(foregroundClassName))
        {
            return false;
        }

        return coverageRatio >= CoverageThreshold && !hasCaption;
    }

    // BUG-635. Start, Search and regular UWP games can all use CoreWindow.
    // Explorer also owns ordinary File Explorer windows, including F11 fullscreen.
    internal static bool IsShellSurface(string className, string? processName)
    {
        if (IsShellClassName(className)) return true;
        if (System.IO.Path.GetFileNameWithoutExtension(processName)?.ToUpperInvariant() is
            "SCREENCLIPPINGHOST" or "SNIPPINGTOOL" or "WIDGETS" or "LOCKAPP" or "GAMEBAR" or "GAMEBARFTSERVER") return true;
        if (!TaskbarOverlayOwnerPolicy.IsShellOwned(processName)) return false;
        return !string.Equals(System.IO.Path.GetFileNameWithoutExtension(processName), "explorer",
                   StringComparison.OrdinalIgnoreCase) ||
               string.Equals(className, "XamlExplorerHostIslandWindow", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>类名是否属于桌面壳/任务栏。/ Whether the class name belongs to the desktop shell or the taskbar.</summary>
    public static bool IsShellClassName(string className)
    {
        if (string.IsNullOrEmpty(className))
        {
            return false;
        }

        foreach (var excluded in ExcludedClassNames)
        {
            if (string.Equals(className, excluded, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
