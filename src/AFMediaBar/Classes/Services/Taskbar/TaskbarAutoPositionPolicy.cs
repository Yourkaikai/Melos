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
    private const int LeftEdgeRangeStartThresholdPixels = 80;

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
        int requiredPrimaryPixels = 0) =>
        configured == TaskbarBarPosition.Auto
            ? Resolve(edge, isTaskbarCentered, safeRanges, requiredPrimaryPixels)
            : configured;

    /// <summary>
    /// 按双信号（系统对齐 + 实测空闲区间几何）为自动模式解析最稳固停靠位置：
    /// 1. 左右侧竖向任务栏：图标自上而下排布，统一停靠 <see cref="TaskbarBarPosition.End"/>（托盘上方最稳固）。
    /// 2. Win11 靠左 / Win10 / 经典第三方横栏（仅右侧存在单空闲区间）：停靠 <see cref="TaskbarBarPosition.End"/>（贴近托盘，开关应用不跳位）。
    /// 3. Win11 居中横栏（居中图标两侧皆有可用空闲，或空副屏左起整段空闲）：停靠 <see cref="TaskbarBarPosition.Start"/>（经典左侧留白区）。
    /// Resolves the steadiest automatic dock anchor using dual signals (OS alignment + observed free-range geometry):
    /// vertical sidebars and left-aligned/Win10/classic third-party horizontal bars dock at <see cref="TaskbarBarPosition.End"/> beside the tray,
    /// while centered Win11 horizontal bars with straddling free space dock at <see cref="TaskbarBarPosition.Start"/>.
    /// </summary>
    public static TaskbarBarPosition Resolve(
        TaskbarEdge edge,
        bool isTaskbarCentered,
        IReadOnlyList<TaskbarPrimaryRange> safeRanges,
        int requiredPrimaryPixels = 0)
    {
        if (edge is TaskbarEdge.Left or TaskbarEdge.Right)
            return TaskbarBarPosition.End;

        if (!isTaskbarCentered)
            return TaskbarBarPosition.End;

        if (safeRanges is null || safeRanges.Count == 0)
            return TaskbarBarPosition.Start;

        var usableCount = requiredPrimaryPixels > 0
            ? safeRanges.Count(range => range.Length >= requiredPrimaryPixels)
            : safeRanges.Count(range => range.Length > 0);
        if (usableCount >= 2)
            return TaskbarBarPosition.Start;

        // 空副屏居中任务栏无居中图标时，单段空闲从最左边缘起步（Start <= 80 px），保持与主屏一致靠左。
        // An empty centered secondary taskbar has a single free range starting near the left edge (Start <= 80 px), so keep Start parity with primary.
        if (safeRanges.Count == 1 && safeRanges[0].Start <= LeftEdgeRangeStartThresholdPixels)
            return TaskbarBarPosition.Start;

        return TaskbarBarPosition.End;
    }
}
