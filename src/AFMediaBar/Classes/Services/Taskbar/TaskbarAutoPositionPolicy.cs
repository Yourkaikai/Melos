using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Settings;
using Microsoft.Win32;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 根据任务栏停靠边缘、系统对齐方式（Win11 居中/靠左、Win10 经典靠左）与实测空闲区间，解析最稳固的自动停靠位置。
/// Resolves the most stable automatic dock anchor from taskbar edge, OS alignment (Win11 centered/left, Win10 classic left), and measured free ranges.
/// </summary>
public static class TaskbarAutoPositionPolicy
{
    private const string ExplorerAdvancedKeyPath = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string TaskbarAlignmentValueName = "TaskbarAl";
    private const int Windows11FirstBuild = 22000;
    private const int LeftEdgeRangeStartThresholdDip = 180;
    private const int CenteredIconClusterMinimumPixels = 200;

    // Anchor with a stable reading budget. Actual lyric and hover widths are
    // still fitted against the chosen slot by PositionBar.
    internal static int AnchorBudget(TaskbarBarPosition position, bool followsContent,
        double requested, double minimum, double preferred, double dpi) =>
        Math.Max(1, (int)Math.Round((position == TaskbarBarPosition.Auto && followsContent
            ? Math.Max(minimum, preferred) : requested) * dpi));

    /// <summary>
    /// 读取当前系统任务栏是否处于居中对齐状态；Win10 一律为靠左，Win11 优先读取 <c>TaskbarAl</c> 注册表项（缺省为居中）。
    /// Reads whether the OS taskbar uses centered alignment; Win10 is always left-aligned while Win11 reads <c>TaskbarAl</c> (defaulting to centered).
    /// </summary>
    public static bool ReadSystemTaskbarCentered()
    {
        var build = Environment.OSVersion.Version.Build;
        try
        {
            var raw = Registry.GetValue(ExplorerAdvancedKeyPath, TaskbarAlignmentValueName, null);
            return ResolveSystemTaskbarCentered(build, raw);
        }
        catch (Exception)
        {
            return build >= Windows11FirstBuild;
        }
    }

    /// <summary>
    /// 根据系统构建号与 <c>TaskbarAl</c> 注册表值解析系统任务栏是否居中（纯函数，便于单测）。
    /// Pure helper resolving centered alignment from the OS build number and <c>TaskbarAl</c> registry value.
    /// </summary>
    internal static bool ResolveSystemTaskbarCentered(int osBuild, object? taskbarAlRegistryValue)
    {
        if (osBuild < Windows11FirstBuild)
            return false;

        return taskbarAlRegistryValue switch
        {
            int integerValue => integerValue != 0,
            long longValue => longValue != 0,
            uint uintValue => uintValue != 0,
            string text when int.TryParse(text, out var parsed) => parsed != 0,
            _ => true
        };
    }

    /// <summary>
    /// 解析生效的任务栏停靠锚点：若用户显式选择了 <c>Start</c>/<c>Center</c>/<c>End</c> 则原样保留，仅在 <see cref="TaskbarBarPosition.Auto"/> 时自动决策。
    /// Resolves the effective dock anchor, preserving explicit <c>Start</c>/<c>Center</c>/<c>End</c> choices and auto-selecting only for <see cref="TaskbarBarPosition.Auto"/>.
    /// </summary>
    public static TaskbarBarPosition Resolve(
        TaskbarBarPosition configured,
        TaskbarEdge edge,
        bool isTaskbarCentered,
        IReadOnlyList<TaskbarPrimaryRange> safeRanges,
        int requiredPrimaryPixels = 0,
        int primaryLength = 0,
        double dpiScale = 1) =>
        configured == TaskbarBarPosition.Auto
            ? Resolve(edge, isTaskbarCentered, safeRanges, requiredPrimaryPixels, primaryLength, dpiScale)
            : configured;

    /// <summary>
    /// 按双信号（系统对齐 + 实测空闲区间几何）为自动模式解析最稳固停靠位置：
    /// 1. 左右侧竖向任务栏：图标自上而下排布，统一停靠 <see cref="TaskbarBarPosition.End"/>（托盘上方最稳固）。
    /// 2. Win11 靠左 / Win10 / 经典第三方横栏（仅右侧存在单空闲区间）：停靠 <see cref="TaskbarBarPosition.End"/>（贴近托盘，开关应用不跳位）。
    /// 3. Win11 居中横栏（居中图标两侧皆有可用空闲，或仅左侧可用/处于任务栏左半侧，或空副屏左起整段空闲）：停靠 <see cref="TaskbarBarPosition.Start"/>（经典左侧留白区）。
    /// Resolves the steadiest automatic dock anchor using dual signals (OS alignment + observed free-range geometry):
    /// vertical sidebars and left-aligned/Win10/classic third-party horizontal bars dock at <see cref="TaskbarBarPosition.End"/> beside the tray,
    /// while centered Win11 horizontal bars whose usable slot sits on the left side dock at <see cref="TaskbarBarPosition.Start"/>.
    /// </summary>
    public static TaskbarBarPosition Resolve(
        TaskbarEdge edge,
        bool isTaskbarCentered,
        IReadOnlyList<TaskbarPrimaryRange> safeRanges,
        int requiredPrimaryPixels = 0,
        int primaryLength = 0,
        double dpiScale = 1)
    {
        if (edge is TaskbarEdge.Left or TaskbarEdge.Right)
            return TaskbarBarPosition.End;

        if (!isTaskbarCentered)
            return TaskbarBarPosition.End;

        if (safeRanges is null || safeRanges.Count == 0)
            return TaskbarBarPosition.Start;

        var usableRanges = requiredPrimaryPixels > 0
            ? safeRanges.Where(range => range.Length >= requiredPrimaryPixels).ToArray()
            : safeRanges.Where(range => range.Length > 0).ToArray();
        if (usableRanges.Length >= 2)
            return TaskbarBarPosition.Start;

        // 仅剩一段可用空闲（或所有区间均短于目标长度而退回最长区间）时：
        // 若该目标区间本身位于任务栏左端（例如 Win11 居中任务栏打开大量应用导致右侧缝隙缩窄，仅左侧放得下；或空副屏左起整段空闲），
        // 或其右侧仍隔着居中图标集群存在右侧空闲区（例如左侧开启了小组件按钮），
        // 或在已知任务栏总长时其右端仍完全落在任务栏左半侧（开启小组件且右侧已被图标+托盘完全占满时），
        // 仍应保持 Start 左锚定，避免胶囊在左侧空闲区内被 End 右对齐后莫名贴到「开始」按钮左侧并随歌词伸缩左跳。
        // When only one usable range remains (or none fits and placement falls back to the longest range):
        // if that candidate sits at the left edge, or sits to the left of a centered icon cluster with another free range beyond it,
        // or ends wholly within the left half of the taskbar (e.g. centered taskbar with Widgets enabled and zero right gap),
        // keep Start anchoring instead of flipping to End and gluing the capsule against the Start button.
        var candidate = usableRanges.Length == 1
            ? usableRanges[0]
            : safeRanges.OrderByDescending(range => range.Length).First();

        var scale = double.IsFinite(dpiScale) && dpiScale > 0 ? dpiScale : 1;
        if (candidate.Start <= LeftEdgeRangeStartThresholdDip * scale)
            return TaskbarBarPosition.Start;

        if (safeRanges.Any(range => range.Length > 0 && (long)range.Start - candidate.End >= CenteredIconClusterMinimumPixels))
            return TaskbarBarPosition.Start;

        if (primaryLength > 0 && (long)candidate.Start + candidate.End <= primaryLength)
            return TaskbarBarPosition.Start;

        return TaskbarBarPosition.End;
    }
}
