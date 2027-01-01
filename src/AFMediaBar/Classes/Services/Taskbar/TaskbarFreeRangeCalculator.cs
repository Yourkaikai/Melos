using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 从任务栏占用区间计算带边距的安全空闲区间。
/// Calculates safe free taskbar ranges from occupied intervals and edge padding.
/// </summary>
public static class TaskbarFreeRangeCalculator
{
    /// <summary>
    /// 合并重叠占用区间并返回按主轴排序的空闲区间。
    /// Merges overlapping occupied intervals and returns ordered free primary-axis ranges.
    /// </summary>
    public static IReadOnlyList<TaskbarPrimaryRange> Calculate(
        int primaryLength,
        IReadOnlyList<TaskbarPrimaryRange> occupied,
        int edgePaddingPixels,
        int gapPixels)
    {
        if (primaryLength <= 0) return [];
        var start = Math.Clamp(edgePaddingPixels, 0, primaryLength);
        var end = Math.Max(start, primaryLength - start);
        gapPixels = Math.Max(0, gapPixels);
        if (end <= start)
            return [];

        var merged = occupied
            .Select(range => new TaskbarPrimaryRange(
                (int)Math.Clamp((long)range.Start - gapPixels, start, end),
                (int)Math.Clamp((long)range.End + gapPixels, start, end)))
            .Where(range => range.End > range.Start)
            .OrderBy(range => range.Start)
            .ToList();

        var result = new List<TaskbarPrimaryRange>();
        var cursor = start;
        foreach (var range in MergeRanges(merged))
        {
            if (range.Start > cursor)
                result.Add(new TaskbarPrimaryRange(cursor, range.Start));
            cursor = Math.Max(cursor, range.End);
        }

        if (cursor < end)
            result.Add(new TaskbarPrimaryRange(cursor, end));

        return result.Where(range => range.Length > 0).ToArray();
    }

    internal const int HardGapPixels = 1;

    // BUG-1407: the worker has already excluded all obstacles plus a physical
    // pixel. Only spend the remaining decorative margin after stabilizing those
    // bounds. Do not charge it a second time at the screen or a live button.
    internal readonly record struct DockMargins(int Length, int Edge, double Dpi, LiveButtons Buttons)
    {
        internal IReadOnlyList<TaskbarPrimaryRange> ForDisplay(IReadOnlyList<TaskbarPrimaryRange> slots) =>
            Dpi > 0 ? slots.Select(Fit).Where(slot => slot.Length > 0).ToArray() : slots;

        internal TaskbarPrimaryRange Fit(TaskbarPrimaryRange slot)
        {
            if (Dpi <= 0 || slot.Length <= 0) return slot; // vertical uses the worker's original margins
            int minimum = (int)Math.Ceiling(TaskbarRestMetrics.MinimumRecordSlotDip * Dpi);
            if (slot.Length < minimum) return default;
            int gap = TaskbarOccupiedAreaProbe.ResolveOccupiedGapPixels(Dpi) - HardGapPixels;
            int left = slot.Start <= Edge || slot.Start == Buttons.Search?.End || slot.Start == Buttons.Start?.End ? 0 : gap;
            int right = slot.End >= Length - Edge || slot.End == Buttons.Start?.Start || slot.End == Buttons.Search?.Start ? 0 : gap;
            int spare = slot.Length - minimum;
            if (left + right > spare)
            {
                left = Math.Min(left, right == 0 ? spare : spare / 2);
                right = spare - left;
            }
            return new(slot.Start + left, slot.End - right);
        }
    }

    /// <summary>
    /// 按位置偏好在空闲区间里挑一个：Start 取第一个**放得下**的区间，End 取最后一个放得下的，Center 取最长的。
    ///
    /// "放得下"是必须的：空闲区间里可能有比媒体栏最小长度还窄的缝隙（例如图标之间被挤出来的那一段），取到它会把媒体栏
    /// 压成一条细条并钉在缝隙里。所有区间都放不下时退回最长的那个，此时长度由调用方夹到区间宽度——至少是"尽可能大的位置"，
    /// 而不是"最左边那条缝"。
    /// Picks a free range by position preference: Start takes the first one that **fits**, End the last that fits, and Center the
    /// longest.
    ///
    /// Fitting matters: the free ranges can include a gap narrower than the bar's minimum length (the sliver squeezed between two
    /// icons, for instance), and picking it would squash the bar into a strip pinned inside that gap. When nothing fits, the longest
    /// range is returned instead, so the caller clamps the length to a range's width — "as much room as possible" rather than "the
    /// leftmost sliver".
    /// </summary>
    /// <param name="ranges">按主轴排序的空闲区间。/ Free ranges ordered along the primary axis.</param>
    /// <param name="position">位置偏好。/ Position preference.</param>
    /// <param name="requiredPrimaryPixels">媒体栏当前占用的主轴长度（物理像素），0 表示不做放得下判断。/ The bar's current primary-axis length in physical pixels; 0 skips the fitting test.</param>
    public static TaskbarPrimaryRange Select(
        IReadOnlyList<TaskbarPrimaryRange> ranges,
        TaskbarBarPosition position,
        int requiredPrimaryPixels) => Select(ranges, position, requiredPrimaryPixels, default);

    private static TaskbarPrimaryRange Select(IReadOnlyList<TaskbarPrimaryRange> ranges,
        TaskbarBarPosition position, int requiredPrimaryPixels, DockMargins margins)
    {
        if (ranges.Count == 0)
            return default;

        var longest = ranges.OrderByDescending(range => margins.Fit(range).Length).First();
        if (requiredPrimaryPixels <= 0)
        {
            return position switch
            {
                TaskbarBarPosition.End => ranges[^1],
                TaskbarBarPosition.Center => longest,
                _ => ranges[0]
            };
        }

        var fitting = ranges.Where(range => margins.Fit(range).Length >= requiredPrimaryPixels).ToArray();
        if (fitting.Length == 0)
            return longest;

        return position switch
        {
            TaskbarBarPosition.End => fitting[^1],
            TaskbarBarPosition.Center => longest,
            _ => fitting[0]
        };
    }

    /// <summary>
    /// 当前探测结果仍完整包含上一次选区时保留原选区，避免 UI Automation 的短暂缺项把媒体栏推入图标区。
    /// Keeps the previous selection while the current probe still fully contains it, preventing a transiently incomplete UI Automation result
    /// from moving the media bar into the icon band.
    /// </summary>
    public static bool TryKeepSelection(
        IReadOnlyList<TaskbarPrimaryRange> ranges,
        TaskbarPrimaryRange previous,
        int requiredPrimaryPixels,
        out TaskbarPrimaryRange selection)
    {
        selection = default;
        if (previous.Length <= 0 || requiredPrimaryPixels > 0 && previous.Length < requiredPrimaryPixels)
            return false;

        if (!ranges.Any(range => range.Start <= previous.Start && range.End >= previous.End))
            return false;

        selection = previous;
        return true;
    }

    // The live boundary can only subtract pixels. Never infer free space
    // between Start and the adjacent Search control from a single HWND.
    internal static TaskbarPrimaryRange LimitBeforeStart(TaskbarPrimaryRange slot, TaskbarPrimaryRange? start)
    {
        if (start is not { } button || slot.Start >= button.End || slot.End <= button.Start)
            return slot;
        return slot.Start < button.Start ? new(slot.Start, button.Start) : default;
    }

    // Keep the actual probe identity. Clipping a cached UIA array twice is
    // still one measurement, even if Start moved between the two reads.
    private sealed class LimitedSlots(IReadOnlyList<TaskbarPrimaryRange> source)
        : List<TaskbarPrimaryRange>(source.Count)
    {
        internal IReadOnlyList<TaskbarPrimaryRange> Source { get; } = source;
    }

    private static IReadOnlyList<TaskbarPrimaryRange> SourceOf(IReadOnlyList<TaskbarPrimaryRange> slots) =>
        slots is LimitedSlots limited ? limited.Source : slots;

    internal static IReadOnlyList<TaskbarPrimaryRange> LimitSlots(
        IReadOnlyList<TaskbarPrimaryRange> slots, TaskbarPrimaryRange? liveStart) =>
        new LiveButtons(liveStart, null).LimitSlots(slots);

    // Only a measured Search HWND can prove its far edge. Even then we
    // subtract from the accepted slot, never create space beyond the old end.
    internal readonly record struct LiveButtons(TaskbarPrimaryRange? Start, TaskbarPrimaryRange? Search,
        TaskbarPrimaryRange? Notification = null)
    {
        internal TaskbarPrimaryRange Limit(TaskbarPrimaryRange slot)
        {
            // A notification-area expansion is observable before the next UIA
            // snapshot. Only remove pixels from an already confirmed range.
            if (Notification is { } area && slot.Start < area.End && slot.End > area.Start)
            {
                if (slot.Start < area.Start) slot = new(slot.Start, area.Start);
                else if (slot.End > area.End) slot = new(area.End, slot.End);
                else return default;
            }
            if (Search is not { } search || slot.End <= search.Start || slot.Start >= search.End)
                return LimitBeforeStart(slot, Start);

            // Leave a left-anchored capsule on the left. If the front of a
            // right-hand slot was consumed, retreat past Search's measured end.
            if (slot.Start < search.Start &&
                !(Start is { } start && slot.Start >= start.Start && slot.Start < start.End))
                return LimitBeforeStart(new(slot.Start, search.Start), Start);

            return search.End < slot.End ? LimitBeforeStart(new(search.End, slot.End), Start) : default;
        }

        internal IReadOnlyList<TaskbarPrimaryRange> LimitSlots(IReadOnlyList<TaskbarPrimaryRange> slots)
        {
            if (Start is null && Search is null && Notification is null) return slots;
            LimitedSlots? limited = null;
            for (int i = 0; i < slots.Count; i++)
            {
                var clipped = Limit(slots[i]);
                if (limited is null)
                {
                    if (clipped == slots[i]) continue;
                    limited = new(SourceOf(slots));
                    for (int j = 0; j < i; j++) limited.Add(slots[j]);
                }
                if (clipped.Length > 0) limited.Add(clipped);
            }
            return limited ?? slots;
        }
    }

    internal static TaskbarPrimaryRange Intersect(TaskbarPrimaryRange a, TaskbarPrimaryRange b)
    {
        int start = Math.Max(a.Start, b.Start), end = Math.Min(a.End, b.End);
        return start < end ? new(start, end) : default;
    }

    /// <summary>Give up occupied pixels immediately. Confirm newly free space on a second independent probe before growing into it.</summary>
    internal static TaskbarPrimaryRange SelectStable(
        IReadOnlyList<TaskbarPrimaryRange> ranges,
        TaskbarBarPosition position,
        int requiredPrimaryPixels,
        TaskbarPrimaryRange? previousSelection,
        ref IReadOnlyList<TaskbarPrimaryRange>? expansionProbe,
        double? preferredCenterPixel = null,
        TaskbarPrimaryRange? liveStart = null,
        DockMargins margins = default)
    {
        // Never pin recovery to a saved anchor that Start now occupies.
        ranges = LimitSlots(ranges, liveStart);
        var previous = LimitBeforeStart(previousSelection.GetValueOrDefault(), liveStart);
        bool previousSafe = previousSelection.HasValue &&
            (previous.Length == 0 || TryKeepSelection(ranges, previous, 0, out _));
        // A drag can choose a middle gap that is not the largest. The saved point is
        // only a preference among measured ranges, never permission to cover icons.
        static bool Contains(TaskbarPrimaryRange range, double? point) =>
            point >= range.Start && point < range.End;
        var preferred = position == TaskbarBarPosition.Center && preferredCenterPixel.HasValue
            ? ranges.FirstOrDefault(range =>
            {
                var fitted = margins.Fit(range);
                return fitted.Length >= requiredPrimaryPixels && Contains(fitted, preferredCenterPixel);
            })
            : default;
        var selected = preferred.Length > 0 ? preferred : Select(ranges, position, requiredPrimaryPixels, margins);
        if (margins.Dpi > 0 && margins.Fit(selected).Length == 0)
        {
            expansionProbe = null;
            return default;
        }
        // A moving group can take pixels on one side while apparently releasing
        // pixels on the other. Only the intersection is safe on the first sample.
        if (previousSelection.HasValue && !previousSafe && Intersect(previous, selected) is { Length: > 0 } sharedSlot)
        {
            previous = sharedSlot;
            previousSafe = true;
        }
        bool returnToEdge = position is TaskbarBarPosition.Start or TaskbarBarPosition.End &&
            margins.Fit(selected).Length >= requiredPrimaryPixels && (selected.End <= previous.Start || selected.Start >= previous.End);
        bool returning = returnToEdge || (preferred.Length > 0 && !Contains(margins.Fit(previous), preferredCenterPixel));
        if (!returning && previousSafe && margins.Fit(previous).Length >= requiredPrimaryPixels && selected.Length <= previous.Length)
        {
            expansionProbe = null;
            return previous;
        }

        if (previousSafe && (returning || selected.Length > previous.Length))
        {
            // Only space independently seen clear twice qualifies. Explorer can report
            // slightly different endpoints while buttons settle.
            if (expansionProbe is not null && !ReferenceEquals(SourceOf(expansionProbe), SourceOf(ranges)))
            {
                // BUG-1379: after the last gap vanished there is no occupied slot to
                // move away from. Rounding may shift a reopened gap by one pixel.
                // Restore only the intersection, never borrow that pixel from icons.
                int reopenWidth = Math.Max(1, Math.Min(selected.Length, requiredPrimaryPixels) - 1);
                var shared = expansionProbe.Select(range => new TaskbarPrimaryRange(
                        Math.Max(range.Start, selected.Start), Math.Min(range.End, selected.End)))
                    .Where(range => previous.Length == 0
                        ? range.Length >= reopenWidth && (preferred.Length == 0 || Contains(range, preferredCenterPixel))
                        : returning
                        ? margins.Fit(range).Length >= requiredPrimaryPixels && (returnToEdge || Contains(margins.Fit(range), preferredCenterPixel))
                        : range.Length > previous.Length)
                    .ToArray();
                if (shared.Length > 0)
                {
                    expansionProbe = null;
                    return Select(shared, position, requiredPrimaryPixels, margins);
                }
            }
            expansionProbe = ranges;
            return previous;
        }

        expansionProbe = null;
        return selected;
    }

    // Match the worker's hard timeout. One transient UIA miss may keep the last placement,
    // but an unverified position cannot stay interactive indefinitely, even across drag frames.
    internal struct PendingProbe
    {
        private long? _since;
        private long _lastCompletedProbeId;

        // A cold UIA tree often reports zero controls once. Only the first miss of
        // a missing or changed placement deserves a fast recheck, never steady polling.
        internal readonly bool ShouldRecheck(bool confirmed, bool stable) =>
            !confirmed && !stable && !_since.HasValue;

        // BUG-1463. A second menu can interrupt the read requested by the first
        // return. Only exclude time that this same crop was held by the shell.
        // Keep all prior miss time. Never renew an already expired slot.
        internal void ExcludeCoveredInterval(long entered, long returned)
        {
            if (_since is not { } since || since < 0 || entered < since || returned <= entered) return;
            long elapsed = entered - since;
            if (elapsed < TaskbarOccupiedAreaProbe.WorkerHardTimeoutMilliseconds)
                _since = returned - elapsed;
        }

        internal bool CanKeepPosition(bool confirmed, long now, long lastCompletedProbeId = 0)
        {
            // Identical results refresh silently. Only a newer *completed* measurement
            // breaks a run of misses. Queuing work or failing it never extends hit testing.
            if (lastCompletedProbeId > _lastCompletedProbeId)
            {
                _lastCompletedProbeId = lastCompletedProbeId;
                _since = null;
            }
            if (confirmed)
            {
                _since = null;
                return true;
            }

            _since ??= now;
            return now - _since.Value < TaskbarOccupiedAreaProbe.WorkerHardTimeoutMilliseconds;
        }
    }

    private static IEnumerable<TaskbarPrimaryRange> MergeRanges(IEnumerable<TaskbarPrimaryRange> ranges)
    {
        TaskbarPrimaryRange? current = null;
        foreach (var range in ranges)
        {
            if (current is not { } active)
            {
                current = range;
                continue;
            }

            if (range.Start <= active.End)
            {
                current = new TaskbarPrimaryRange(active.Start, Math.Max(active.End, range.End));
                continue;
            }

            yield return active;
            current = range;
        }

        if (current is { } last)
            yield return last;
    }
}
