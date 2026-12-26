using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 计算任务栏媒体栏在安全区间内的物理像素位置。
/// Calculates the media bar's physical pixel position within a safe taskbar range.
/// </summary>
public static class TaskbarBarPlacementCalculator
{
    /// <summary>
    /// 根据主轴/横轴尺寸、位置偏好和偏移量计算放置结果。
    /// Calculates placement from primary/cross-axis sizes, position preference, and offsets.
    /// </summary>
    public static TaskbarBarPlacement Calculate(
        int primaryLength,
        int primarySize,
        int crossLength,
        int crossSize,
        TaskbarPrimaryRange preferredRange,
        TaskbarBarPosition position,
        int manualPadding,
        double crossAxisOffsetDip,
        double dpiScale,
        int edgePadding)
    {
        var rangeStart = preferredRange.Length > 0 ? preferredRange.Start : Math.Min(edgePadding, primaryLength);
        var rangeEnd = preferredRange.Length > 0
            ? preferredRange.End
            : Math.Max(Math.Min(edgePadding, primaryLength), primaryLength - edgePadding);
        var primaryPosition = position switch
        {
            TaskbarBarPosition.Start or TaskbarBarPosition.Auto => rangeStart,
            TaskbarBarPosition.End => rangeEnd - primarySize,
            _ => rangeStart + (rangeEnd - rangeStart - primarySize) / 2
        } + manualPadding;
        // 当任务栏与胶囊横轴像素差为奇数（如 125% DPI 下 60-45=15px、175% DPI 下 84-63=21px）时，
        // 向下整除会把余数压到底部、令顶部比底部少 1px，叠合 Win11 任务栏顶部 1px 分隔线后会表现为肉眼可见的“偏高”。
        // 正余量采用向上取半（(slack + 1) / 2），偶数余量不变，奇数余量把多出的 1px 留给顶部呼吸感，溢出仍夹回 0。
        // When the cross-axis pixel slack is odd (e.g. 60-45=15 px at 125% DPI, 84-63=21 px at 175% DPI),
        // integer floor division leaves 1 px less above than below, making the capsule sit visibly high against
        // the Win11 top taskbar hairline. Rounding positive slack upward preserves even cases while preventing upward bias.
        var crossSlack = crossLength - crossSize;
        var centeredCross = crossSlack > 0 ? (crossSlack + 1) / 2 : crossSlack / 2;
        var crossPosition = centeredCross +
                            (int)Math.Round(crossAxisOffsetDip * Math.Max(0, dpiScale));

        primaryPosition = Math.Clamp(primaryPosition, rangeStart, Math.Max(rangeStart, rangeEnd - primarySize));
        crossPosition = Math.Clamp(crossPosition, 0, Math.Max(0, crossLength - crossSize));
        return new TaskbarBarPlacement(primaryPosition, crossPosition);
    }

    /// <summary>
    /// 把"鼠标想把媒体栏放到哪里"换算成手动偏移（相对**空闲区间起点**，与 <see cref="Calculate"/> 的加法基准一致）。
    ///
    /// 这一步 MUST 用同一个基准：`Calculate` 算的是 `rangeStart + manualPadding`，若拖动时按"任务栏边缘留白"为基准写偏移，
    /// 两者相差 `rangeStart - edgePadding`——媒体栏会整体偏离鼠标（自动避让打开、区间起点不在最左边时，实测偏出整整一个
    /// 区间起点的距离，表现为"拖不动/位置和鼠标不对应"）。这里同时把结果夹进区间，因此写回去的位置与拖到的位置完全一致。
    /// Converts "where the mouse wants the bar" into the manual offset, measured from the **free range's start**, which is the same base
    /// <see cref="Calculate"/> adds it to.
    ///
    /// Sharing the base matters: `Calculate` computes `rangeStart + manualPadding`, so an offset written against the taskbar's edge
    /// padding differs from it by `rangeStart - edgePadding` — the bar then misses the mouse by exactly that distance (with "avoid
    /// icons" on and a range that does not start at the left edge, that is a whole range offset, which feels like "it will not drag
    /// where I point"). Clamping into the range here keeps the stored offset and the resulting position identical.
    /// </summary>
    /// <param name="desiredPrimary">鼠标希望媒体栏所在的物理主轴位置。/ Physical primary-axis position the mouse asks for.</param>
    /// <param name="rangeStart">当前空闲区间的起点。/ Start of the current free range.</param>
    /// <param name="rangeEnd">当前空闲区间的终点。/ End of the current free range.</param>
    /// <param name="primarySize">媒体栏的主轴长度（物理像素）。/ Bar length along the primary axis, in physical pixels.</param>
    public static int ResolveManualPadding(int desiredPrimary, int rangeStart, int rangeEnd, int primarySize)
    {
        var maximum = Math.Max(rangeStart, rangeEnd - primarySize);
        return Math.Clamp(desiredPrimary, rangeStart, maximum) - rangeStart;
    }

    /// <summary>
    /// 根据拖放目标主轴坐标与全部可用空闲区间，解析目标停靠锚点、相对偏移与命中的空闲区间。
    /// 支持跨空闲区间拖动（如从居中图标左侧拖到右侧）以及单空闲区间（Win11 靠左 / Win10 / 竖向任务栏）自动吸附近端锚点。
    /// Resolves target anchor position, relative manual padding, and chosen free range from a drag target and all available safe ranges.
    /// Supports dragging across multiple free ranges (e.g. left gap to right gap across centered icons) and automatic Start/End anchoring on single-range taskbars.
    /// </summary>
    /// <param name="desiredPrimary">鼠标希望媒体栏起点所在的物理主轴坐标。/ Desired physical primary-axis start position from dragging.</param>
    /// <param name="safeRanges">按主轴排序的全部安全空闲区间。/ All safe free ranges ordered along the primary axis.</param>
    /// <param name="primarySize">媒体栏主轴长度（物理像素）。/ Bar length along the primary axis in physical pixels.</param>
    /// <param name="primaryLength">任务栏主轴总长度（物理像素）。/ Total taskbar primary-axis length in physical pixels.</param>
    /// <param name="edgePadding">边缘留白（物理像素）。/ Edge padding in physical pixels.</param>
    public static TaskbarDragPlacement ResolveDragPlacement(
        int desiredPrimary,
        IReadOnlyList<TaskbarPrimaryRange> safeRanges,
        int primarySize,
        int primaryLength,
        int edgePadding)
    {
        primarySize = Math.Max(0, primarySize);
        var fallbackStart = Math.Min(Math.Max(0, edgePadding), Math.Max(0, primaryLength));
        var fallbackEnd = Math.Max(fallbackStart, Math.Max(0, primaryLength) - Math.Max(0, edgePadding));
        var fallbackRange = new TaskbarPrimaryRange(fallbackStart, fallbackEnd);

        var candidates = safeRanges
            .Where(range => range.Length > 0)
            .OrderBy(range => range.Start)
            .ToArray();
        if (candidates.Length == 0)
            candidates = [fallbackRange];

        var fitting = candidates.Where(range => range.Length >= primarySize).ToArray();
        var pool = fitting.Length > 0
            ? fitting
            : [candidates.OrderByDescending(range => range.Length).First()];

        var chosen = pool[0];
        var bestClamped = ClampToRange(desiredPrimary, chosen, primarySize);
        var bestDistance = Math.Abs((long)desiredPrimary - bestClamped);
        for (var i = 1; i < pool.Length; i++)
        {
            var range = pool[i];
            var clamped = ClampToRange(desiredPrimary, range, primarySize);
            var distance = Math.Abs((long)desiredPrimary - clamped);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                chosen = range;
                bestClamped = clamped;
            }
        }

        var maximumInChosen = Math.Max(chosen.Start, chosen.End - primarySize);
        TaskbarBarPosition position;
        if (pool.Length == 1)
        {
            var distanceToStart = Math.Abs((long)bestClamped - chosen.Start);
            var distanceToEnd = Math.Abs((long)maximumInChosen - bestClamped);
            position = distanceToEnd < distanceToStart
                ? TaskbarBarPosition.End
                : TaskbarBarPosition.Start;
        }
        else if (chosen == pool[0])
        {
            position = TaskbarBarPosition.Start;
        }
        else if (chosen == pool[^1])
        {
            position = TaskbarBarPosition.End;
        }
        else
        {
            position = TaskbarBarPosition.Center;
        }

        var anchorBase = position switch
        {
            TaskbarBarPosition.Start => chosen.Start,
            TaskbarBarPosition.End => chosen.End - primarySize,
            _ => chosen.Start + (chosen.End - chosen.Start - primarySize) / 2
        };

        return new TaskbarDragPlacement(position, bestClamped - anchorBase, chosen)
        {
            SlotCenter = position == TaskbarBarPosition.Center && primaryLength > 0
                ? (chosen.Start + chosen.Length * 0.5) / primaryLength
                : null
        };
    }

    private static int ClampToRange(int desiredPrimary, TaskbarPrimaryRange range, int primarySize)
    {
        var maximum = Math.Max(range.Start, range.End - primarySize);
        return Math.Clamp(desiredPrimary, range.Start, maximum);
    }
}

/// <summary>
/// 任务栏媒体栏拖动后解析出的停靠锚点、相对偏移与命中空闲区间。
/// Resolved taskbar dock anchor, relative manual padding, and selected free range after dragging.
/// </summary>
public readonly record struct TaskbarDragPlacement(
    TaskbarBarPosition Position,
    int ManualPadding,
    TaskbarPrimaryRange SelectedRange)
{
    internal double? SlotCenter { get; init; }
}

/// <summary>
/// 任务栏媒体栏的主轴和横轴物理像素位置。
/// Physical primary- and cross-axis position of the taskbar media bar.
/// </summary>
public readonly record struct TaskbarBarPlacement(int Primary, int Cross);
