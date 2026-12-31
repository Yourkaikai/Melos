using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services;

internal readonly record struct TaskbarPreviewDirection(
    LayoutOrientationMode Orientation, bool WideVertical, bool NoRoom, bool TitleOnly, bool Corner = false);

/// <summary>
/// 向设置页提供实际任务栏的可用长度、停靠方向和竖栏宽度类别，不持久化显示环境状态。
/// Reports taskbar length bounds, orientation and vertical width class without persisting display state.
/// </summary>
public sealed class TaskbarLengthConstraintsService
{
    private static readonly object LegacySource = new();
    private readonly Dictionary<object, (double Minimum, double Maximum)> _sources =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, (string DeviceId, TaskbarPreviewDirection Layout)> _directions =
        new(ReferenceEqualityComparer.Instance);
    private double _minimumLengthDip = 120;
    private double _availableLengthDip = 1200;

    /// <summary>当前悬停层和固定组件所需的最小长度。 / Current minimum required by the hover layer and fixed components.</summary>
    public double MinimumLengthDip => _minimumLengthDip;

    /// <summary>设置范围的上界，可用区间过窄时与下界重合。/ Upper edit bound, equal to the minimum if the safe range is narrower.</summary>
    public double MaximumLengthDip => Math.Max(_minimumLengthDip, _availableLengthDip);

    // A narrow slot can be smaller than every widget combined. Keep the measured budget
    // independently of the ordered edit bounds so the preview can fold the same widgets.
    internal double AvailableLengthDip => _availableLengthDip;

    /// <summary>运行时长度范围变化时触发。 / Raised when the runtime length range changes.</summary>
    public event EventHandler? Changed;

    internal event EventHandler? DirectionChanged;

    // 记录实际停靠边缘，不将用户强制选择的方向当成自动方向。
    // Remember the shell edge, not a forced layout override.
    internal void ReportLayout(object source, string deviceId, TaskbarEdge edge, double? verticalWidthDip,
        double availableHeightDip = double.PositiveInfinity, bool showProgress = true,
        double primaryTextHeightDip = 0, double fullTextHeightDip = 0, bool corner = false)
    {
        var direction = edge is TaskbarEdge.Left or TaskbarEdge.Right
            ? LayoutOrientationMode.Vertical : LayoutOrientationMode.Horizontal;
        bool wide = verticalWidthDip is { } width &&
            !TaskbarVerticalLayout.UsesCompactPureCover(width, availableHeightDip, showProgress, primaryTextHeightDip);
        bool titleOnly = wide && fullTextHeightDip > primaryTextHeightDip &&
            !TaskbarVerticalLayout.ResolveTextGeometry(verticalWidthDip.GetValueOrDefault(), showProgress)
                .Fits(availableHeightDip, fullTextHeightDip);
        var next = (deviceId, new TaskbarPreviewDirection(direction, wide,
            verticalWidthDip.HasValue && availableHeightDip < TaskbarVerticalLayout.MinimumCoverHeightDip, titleOnly,
            corner && edge == TaskbarEdge.Bottom));
        if (_directions.TryGetValue(source, out var previous) && previous == next) return;
        _directions[source] = next;
        DirectionChanged?.Invoke(this, EventArgs.Empty);
    }

    internal TaskbarPreviewDirection ResolveDirection(
        AppSettings settings, IReadOnlyList<DisplayMonitorInfo> monitors)
    {
        // 与宿主使用同一目标顺序，主屏优先，不受各任务栏上报先后影响。
        // Follow host target order, with the primary first, regardless of notification order.
        var targets = TaskbarTargetPolicy.ResolveDeviceIds(monitors,
            settings.TaskbarTargetMonitorDeviceIds, settings.TaskbarTargetMonitorDeviceId);
        var requested = settings.LayoutOrientationMode;
        foreach (string target in targets)
        {
            foreach (var host in _directions.Values)
            {
                if (!string.Equals(host.DeviceId, target, StringComparison.OrdinalIgnoreCase)) continue;
                return host.Layout;
            }
        }
        return new(requested == LayoutOrientationMode.Auto ? LayoutOrientationMode.Horizontal : requested, false, false, false);
    }

    /// <summary>
    /// 更新有效长度范围；非有限输入沿用上次值，最大值始终不小于最小值。
    /// Updates the effective range; non-finite inputs retain the previous value and the maximum
    /// is always at least the minimum.
    /// </summary>
    public void Update(double minimumLengthDip, double maximumLengthDip)
        => Update(LegacySource, minimumLengthDip, maximumLengthDip);

    /// <summary>
    /// 更新一个任务栏宿主的长度范围；多显示器同时显示时对所有宿主取“最小值的最大值、最大值的最小值”。
    /// Updates one taskbar host's length range; when multiple taskbars are active the aggregate takes the largest minimum and the smallest maximum.
    /// </summary>
    /// <param name="source">宿主身份；关闭时传给 <see cref="Remove"/>。/ Host identity, later passed to <see cref="Remove"/> on close.</param>
    /// <param name="minimumLengthDip">该宿主所需最小长度。/ Minimum required by this host.</param>
    /// <param name="maximumLengthDip">该宿主可用最大长度。/ Maximum available to this host.</param>
    public void Update(object source, double minimumLengthDip, double maximumLengthDip)
    {
        ArgumentNullException.ThrowIfNull(source);
        var (priorMinimum, priorAvailable) = _sources.GetValueOrDefault(source, (_minimumLengthDip, _availableLengthDip));
        var minimum = double.IsFinite(minimumLengthDip)
            ? Math.Max(1, minimumLengthDip)
            : priorMinimum;
        var maximum = double.IsFinite(maximumLengthDip) && maximumLengthDip >= 0
            ? maximumLengthDip
            : priorAvailable;
        _sources[source] = (minimum, maximum);
        PublishAggregate();
    }

    /// <summary>移除已关闭宿主的范围。/ Removes the range published by a closed host.</summary>
    public void Remove(object source)
    {
        ArgumentNullException.ThrowIfNull(source);
        bool removed = _directions.Remove(source);
        ClearLength(source);
        if (removed) DirectionChanged?.Invoke(this, EventArgs.Empty);
    }

    // 竖排宿主没有横向宽度，但仍要参与方向选择。 / Vertical hosts still contribute their edge.
    internal void ClearLength(object source)
    {
        if (_sources.Remove(source))
            PublishAggregate();
    }

    private void PublishAggregate()
    {
        var minimum = _sources.Count == 0 ? 120 : _sources.Values.Max(value => value.Minimum);
        var maximum = _sources.Count == 0 ? 1200 : _sources.Values.Min(value => value.Maximum);
        if (Math.Abs(_minimumLengthDip - minimum) < 0.1 &&
            Math.Abs(_availableLengthDip - maximum) < 0.1)
            return;

        _minimumLengthDip = minimum;
        _availableLengthDip = maximum;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
