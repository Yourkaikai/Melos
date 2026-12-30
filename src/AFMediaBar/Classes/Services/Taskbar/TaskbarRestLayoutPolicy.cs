using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services;

/// <summary>静置层一个组件在某次布局里的横向位置与宽度（均为 DIP，原点在媒体栏左缘）。 / One rest-layer component's horizontal position and width in a single layout, in DIP from the bar's left edge.</summary>
/// <param name="Component">组件。/ The component.</param>
/// <param name="Left">左缘。/ Left edge.</param>
/// <param name="Width">宽度。/ Width.</param>
public readonly record struct TaskbarRestPlacement(TaskbarRestComponent Component, double Left, double Width)
{
    /// <summary>右缘。/ Right edge.</summary>
    public double Right => Left + Width;
}

/// <summary>一次静置层布局的结果：每个可见组件的位置与宽度，以及媒体文字区的范围。 / The result of one rest-layer layout: the position and width of every visible component plus the extent of the media text region.</summary>
/// <param name="Placements">按主轴从左到右排列的可见组件。/ Visible components ordered from left to right along the primary axis.</param>
/// <param name="ContentWidth">这次布局需要的媒体栏长度。/ The bar length this layout needs.</param>
public readonly record struct TaskbarRestLayout(
    IReadOnlyList<TaskbarRestPlacement> Placements,
    double ContentWidth)
{
    /// <summary>媒体文字区的左缘；文字不在布局里时返回 0。 / Left edge of the media text region, or 0 when the text is not part of the layout.</summary>
    public double TextLeft => Find(TaskbarRestComponent.MediaText)?.Left ?? 0;

    /// <summary>媒体文字区的宽度；文字不在布局里时为 0。 / Width of the media text region, or 0 when the text is not part of the layout.</summary>
    public double TextWidth => Find(TaskbarRestComponent.MediaText)?.Width ?? 0;

    /// <summary>取某个组件的位置；它不可见时返回 <see langword="null"/>。 / Returns one component's placement, or <see langword="null"/> when it is not visible.</summary>
    /// <param name="component">组件。/ The component.</param>
    public TaskbarRestPlacement? Find(TaskbarRestComponent component)
    {
        foreach (var placement in Placements)
        {
            if (placement.Component == component)
            {
                return placement;
            }
        }

        return null;
    }

    /// <summary>媒体栏上是否一个组件都没有：没有媒体且用户一个组件都没保留时就是这种状态，宿主据此隐藏整条媒体栏。 / Whether the bar carries no component at all, which is the state with no media and nothing kept; the host hides the whole bar from it.</summary>
    public bool IsEmpty => Placements.Count == 0;
}

/// <summary>
/// 静置层组件的顺序、显隐与横向排布的纯策略：封面与媒体文字固定在最前面，其余组件由用户排序；宽度由各自组件决定，媒体文字吃掉剩余长度。
/// Pure policy for the rest-layer components' order, visibility, and horizontal arrangement: the artwork and the media text are pinned to the front
/// while the user orders the rest; every other component brings its own width and the media text absorbs whatever is left.
/// </summary>
public static class TaskbarRestLayoutPolicy
{
    /// <summary>
    /// 固定在媒体栏最前面的组件，顺序不可更改：封面，然后是媒体文字。
    ///
    /// 这两个是静置层的主干（"谁在放"与"放的是什么"），把它们排到别处只会让这条媒体栏读不出来；用户报告的实际表现是
    /// 顺序一变界面就错乱，因此它们不再参与排序，设置里也不存它们的顺序。
    /// The components pinned to the front of the bar, in a fixed order: the artwork, then the media text.
    ///
    /// These two are the backbone of the rest layer ("who is playing" and "what is playing"), and moving them elsewhere only makes the bar
    /// unreadable; the user reported that reordering them broke the layout, so they no longer take part in ordering and their order is not stored.
    /// </summary>
    public static IReadOnlyList<TaskbarRestComponent> FixedOrder { get; } =
    [
        TaskbarRestComponent.Artwork,
        TaskbarRestComponent.MediaText
    ];

    /// <summary>
    /// 可排序组件的默认顺序：频谱 → 媒体控制 → 红心 → 性能 → 输出设备 → 音量。
    /// 设备与音量排在最后是刻意的：它们默认不显示，一旦打开就落在最右侧，与悬停层里它们的位置一致。
    /// The default order of the reorderable components: spectrum, media controls, favorite, performance, output device, volume.
    /// The device and volume buttons sit last on purpose: they are hidden by default, and once switched on they land on the far right, matching
    /// where they sit in the hover layer.
    /// </summary>
    public static IReadOnlyList<TaskbarRestComponent> DefaultTailOrder { get; } =
    [
        TaskbarRestComponent.Spectrum,
        TaskbarRestComponent.MediaControls,
        TaskbarRestComponent.Favorite,
        TaskbarRestComponent.Performance,
        TaskbarRestComponent.OutputDevice,
        TaskbarRestComponent.Volume
    ];

    /// <summary>默认的完整顺序（固定头 + 可排序段）。 / The full default order: the pinned head followed by the reorderable tail.</summary>
    public static IReadOnlyList<TaskbarRestComponent> DefaultOrder { get; } =
        [.. FixedOrder, .. DefaultTailOrder];

    /// <summary>
    /// 没有媒体时默认保留的组件：只有快速启动小音符。
    ///
    /// 没有媒体时封面与媒体文字都没有内容可显示（它们永远不出现在那一份列表里），默认留下的是音符——它既是"当前没有媒体"的
    /// 状态说明，也是无媒体时挑选播放器的入口。
    /// The component kept by default while there is no media: the quick-launch note alone.
    ///
    /// Without media the artwork and the media text have nothing to show (they never appear in that list), and what stays is the note: it
    /// states "nothing is playing" and is the entry that picks a player while there is no media.
    /// </summary>
    public static IReadOnlyList<TaskbarRestComponent> DefaultIdleComponents { get; } = [TaskbarRestComponent.Artwork];

    /// <summary>
    /// 解析生效的组件顺序：封面与媒体文字固定在前，其后是用户给定的可排序段（原样保留、去重），未出现的可排序组件按默认顺序补在后面。
    ///
    /// 补在后面而不是丢弃，是为了让"旧设置文件 + 新版本新增的组件"仍然能用上那个组件；MUST NOT 对用户给定的相对顺序做排序。
    /// 混进列表里的固定头组件会被忽略：它们的位置不参与排序。
    /// Resolves the effective component order: the artwork and the media text come first, followed by the reorderable part the user gave (kept
    /// exactly, duplicates removed), and a reorderable component missing from it is appended in the default order.
    ///
    /// Appending rather than dropping is what lets "an older settings file plus a component a newer version added" still use that component;
    /// the relative order the user gave MUST NOT be sorted. A pinned component appearing in the list is ignored, because its position is not
    /// part of the ordering.
    /// </summary>
    /// <param name="configured">设置文件里的可排序段顺序；<see langword="null"/> 或空表示默认顺序。/ Reorderable order from the settings file; null or empty means the default order.</param>
    public static IReadOnlyList<TaskbarRestComponent> ResolveOrder(IReadOnlyList<TaskbarRestComponent>? configured)
    {
        var order = new List<TaskbarRestComponent>(DefaultOrder.Count);
        order.AddRange(FixedOrder);

        foreach (var component in configured ?? [])
        {
            if (Enum.IsDefined(component) && !order.Contains(component))
            {
                order.Add(component);
            }
        }

        foreach (var component in DefaultTailOrder)
        {
            if (!order.Contains(component))
            {
                order.Add(component);
            }
        }

        return order;
    }

    /// <summary>
    /// 解析"没有媒体时保留哪些组件"：从未配置时为 <see cref="DefaultIdleComponents"/>（快速启动小音符），
    /// 空列表表示用户关掉了全部（一个都不留）。
    /// Resolves which components are kept while there is no media: never configured means <see cref="DefaultIdleComponents"/> (the quick-launch
    /// note), while an empty list means the user turned everything off and nothing is kept.
    /// </summary>
    /// <param name="configured">设置文件里的取值。/ The value from the settings file.</param>
    public static IReadOnlyList<TaskbarRestComponent> ResolveIdleComponents(IReadOnlyList<TaskbarRestComponent>? configured)
    {
        if (configured is null)
        {
            return DefaultIdleComponents;
        }

        var kept = new List<TaskbarRestComponent>(configured.Count);
        foreach (var component in configured)
        {
            if (Enum.IsDefined(component) && !kept.Contains(component))
            {
                kept.Add(component);
            }
        }

        return kept;
    }

    /// <summary>静置层显隐判定所需的输入。 / Inputs the rest-layer visibility decision needs.</summary>
    /// <param name="MediaConnected">是否有已连接的 SMTC 来源。/ Whether a connected SMTC source exists.</param>
    /// <param name="IdleComponents">没有媒体时保留的组件；<see langword="null"/> 表示从未配置（用默认值）。/ Components kept without media; null means never configured (the default applies).</param>
    /// <param name="SpectrumEnabled">用户是否打开了频谱。/ Whether the user enabled the spectrum.</param>
    /// <param name="PerformanceEnabled">用户是否打开了性能组件。/ Whether the user enabled the performance component.</param>
    /// <param name="OutputDeviceEnabled">用户是否把设备按钮放进了静置层。/ Whether the user put the device button into the rest layer.</param>
    /// <param name="VolumeEnabled">用户是否把音量按钮放进了静置层。/ Whether the user put the volume button into the rest layer.</param>
    /// <param name="MediaControlsEnabled">用户是否打开了媒体控制组件。/ Whether the user enabled the media controls component.</param>
    /// <param name="HideArtwork">已连接媒体时是否隐藏封面组件（无媒体时仍按空闲列表控制待机音符）。/ Whether to hide the artwork component while media is connected (idle note visibility still follows IdleComponents).</param>
    /// <param name="FavoriteEnabled">红心已开启且当前播放器支持。 / The user enabled the heart and the active player supports it.</param>
    public readonly record struct Visibility(
        bool MediaConnected,
        IReadOnlyList<TaskbarRestComponent>? IdleComponents,
        bool SpectrumEnabled,
        bool PerformanceEnabled,
        bool OutputDeviceEnabled,
        bool VolumeEnabled,
        bool MediaControlsEnabled = true,
        bool HideArtwork = false,
        bool FavoriteEnabled = false);

    /// <summary>
    /// 判定一个静置层组件这次是否可见。
    ///
    /// 有媒体时媒体文字始终在，封面默认显示、开启 <see cref="Visibility.HideArtwork"/> 后收起，其余按各自开关。没有媒体时由
    /// "没有媒体时显示"列表决定，媒体文字与红心始终隐藏。
    ///
    /// 没有媒体时 `Artwork` 这一项指的是**快速启动小音符**而不是曲目封面：封面那个框在无媒体时画的正是音符
    /// （`UpdateSongInfo` 的断开分支），所以"封面可隐藏"与"无媒体时保留小音符"互不影响——它们是同一个框的两种内容。
    /// Decides whether one rest-layer component is visible this time.
    ///
    /// While media is connected the media text is always present, the artwork is shown unless <see cref="Visibility.HideArtwork"/> is set,
    /// and the rest follow their own switches. Without media the idle list applies except that text and the heart are always hidden.
    ///
    /// Without media the `Artwork` entry means the **quick-launch note** rather than a track's cover: that box draws the note while disconnected
    /// (the disconnected branch of `UpdateSongInfo`), so hiding connected artwork never suppresses the idle quick-launch note.
    /// </summary>
    /// <param name="component">组件。/ The component.</param>
    /// <param name="visibility">当前输入。/ The current inputs.</param>
    public static bool IsVisible(TaskbarRestComponent component, in Visibility visibility)
    {
        if (!visibility.MediaConnected)
        {
            // 待机时没有可显示或收藏的歌曲，忽略手写的保留项。 / Without a track there is nothing to name or save.
            if (component is TaskbarRestComponent.MediaText or TaskbarRestComponent.Favorite)
            {
                return false;
            }

            return ResolveIdleComponents(visibility.IdleComponents).Contains(component);
        }

        return component switch
        {
            TaskbarRestComponent.Artwork => !visibility.HideArtwork,
            TaskbarRestComponent.MediaText => true,
            TaskbarRestComponent.Spectrum => visibility.SpectrumEnabled,
            TaskbarRestComponent.MediaControls => visibility.MediaControlsEnabled,
            TaskbarRestComponent.Favorite => visibility.FavoriteEnabled,
            TaskbarRestComponent.Performance => visibility.PerformanceEnabled,
            TaskbarRestComponent.OutputDevice => visibility.OutputDeviceEnabled,
            TaskbarRestComponent.Volume => visibility.VolumeEnabled,
            _ => false
        };
    }

    // The preview and real taskbar use different icon sizes. Both must shorten playback controls,
    // then drop optional widgets from the configured tail before sacrificing the track title.
    internal static (bool PlayOnly, bool IconsOnly) Fit(List<TaskbarRestComponent> visible, bool connected,
        double available, double required, double gap, Func<TaskbarRestComponent, double> widthOf, double playWidth)
    {
        bool playOnly = required > available && visible.Contains(TaskbarRestComponent.MediaControls);
        if (playOnly) required -= widthOf(TaskbarRestComponent.MediaControls) - playWidth;
        if (connected && required > available)
        {
            var configured = visible.ToArray();
            if (visible.Remove(TaskbarRestComponent.Spectrum))
                required -= widthOf(TaskbarRestComponent.Spectrum) + gap;
            for (int i = visible.Count - 1; required > available && i >= 0; i--)
            {
                var item = visible[i];
                if (item is TaskbarRestComponent.Performance or TaskbarRestComponent.OutputDevice or TaskbarRestComponent.Volume)
                {
                    required -= widthOf(item) + gap;
                    visible.RemoveAt(i);
                }
            }

            // 最后才让出红心，保留可读的歌名与播放键。 / Yield the heart last to keep a readable title and play button.
            if (required > available && visible.Remove(TaskbarRestComponent.Favorite))
                required -= widthOf(TaskbarRestComponent.Favorite) + gap;

            if (required > available)
            {
                // Icon-only layout pays no text budget. Retry all configured controls.
                visible.Clear();
                visible.AddRange(configured.Where(item => item is TaskbarRestComponent.Artwork or TaskbarRestComponent.MediaControls));
                double requiredIcons = visible.Sum(widthOf) + gap * Math.Max(0, visible.Count - 1);
                playOnly = visible.Contains(TaskbarRestComponent.MediaControls) && requiredIcons + 12 > available;
                if (playOnly) requiredIcons -= widthOf(TaskbarRestComponent.MediaControls) - playWidth;
                // Reserve playback before optional sections even if the user places spectrum first.
                foreach (var item in configured.OrderBy(item => item == TaskbarRestComponent.Spectrum))
                {
                    if (item == TaskbarRestComponent.MediaText || visible.Contains(item)) continue;
                    double width = widthOf(item) + (visible.Count == 0 ? 0 : gap);
                    if (requiredIcons + width + (visible.Count == 0 ? 4 : 12) > available) continue;
                    requiredIcons += width;
                    visible.Add(item);
                }
                visible.Sort((a, b) => Array.IndexOf(configured, a).CompareTo(Array.IndexOf(configured, b)));
            }
        }
        return (playOnly, required > available || (visible.Count == 1 && visible[0] != TaskbarRestComponent.MediaText));
    }

    /// <summary>Center complete icons when there is no room for a readable text row.</summary>
    public static TaskbarRestLayout ArrangeIcons(IReadOnlyList<TaskbarRestComponent> visible,
        Func<TaskbarRestComponent, double> widthOf, double innerWidth, double sectionGap)
    {
        var placements = new List<TaskbarRestPlacement>();
        double used = 0;
        foreach (var component in visible)
        {
            if (component == TaskbarRestComponent.MediaText)
                continue;

            double left = placements.Count == 0 ? 0 : used + sectionGap;
            double width = widthOf(component);
            // A single disc nests in the curved cap. A row of controls needs more clearance at both ends.
            if (!double.IsFinite(width) || width <= 0 || !double.IsFinite(innerWidth)) continue;
            bool single = placements.Count == 0 && component is TaskbarRestComponent.Artwork or TaskbarRestComponent.Volume
                or TaskbarRestComponent.OutputDevice or TaskbarRestComponent.Favorite or TaskbarRestComponent.MediaControls;
            double endInset = single ? 2 : 6;
            if (left + width + 2 * endInset > innerWidth)
                continue;

            placements.Add(new TaskbarRestPlacement(component, left, width));
            used = left + width;
        }

        // If a custom order spent the last pixels on a button, prefer one
        // complete record. Its own circular edge needs no extra end inset.
        if (visible.Contains(TaskbarRestComponent.Artwork) &&
            !placements.Any(item => item.Component == TaskbarRestComponent.Artwork))
        {
            double diameter = widthOf(TaskbarRestComponent.Artwork);
            if (double.IsFinite(innerWidth) && diameter > 0 && diameter <= innerWidth)
                return new([new(TaskbarRestComponent.Artwork, (innerWidth - diameter) / 2, diameter)], innerWidth);
        }

        double offset = (innerWidth - used) / 2;
        for (int i = 0; i < placements.Count; i++)
            placements[i] = placements[i] with { Left = placements[i].Left + offset };

        return new TaskbarRestLayout(placements, placements.Count == 0 ? 0 : innerWidth);
    }

    /// <summary>
    /// 按生效顺序排布可见组件。除媒体文字外的每个组件都用调用方给出的固定宽度，媒体文字吃掉剩余长度（不小于 0）；
    /// 当给出实测文本宽度与对齐方式时，媒体文字按实测宽度紧凑排布，若其后紧随频谱则两者紧密编组（间距为 <paramref name="sectionGap"/>），
    /// 并根据对齐方式居中或居左居右分布在两端锚定组件之间，消除文字与频谱之间脱节的巨大空隙；
    /// 组件之间按 <paramref name="sectionGap"/> 排布，相邻的频谱与媒体控制可利用余量加宽间距，尾部再留 <paramref name="trailingMargin"/>。
    /// </summary>
    /// <param name="order">生效顺序（<see cref="ResolveOrder"/> 的结果）。/ The effective order, as returned by <see cref="ResolveOrder"/>.</param>
    /// <param name="widthOf">取某个组件固定宽度的函数；媒体文字不会被问到。/ Supplies one component's fixed width; the media text is never asked.</param>
    /// <param name="isVisible">某个组件这次是否可见。/ Whether one component is visible this time.</param>
    /// <param name="leadingInset">第一个组件之前的留白（DIP）。/ Padding before the first component, in DIP.</param>
    /// <param name="availableWidth">媒体栏长度（DIP）。/ Bar length in DIP.</param>
    /// <param name="sectionGap">组件间距（DIP）。/ Gap between components, in DIP.</param>
    /// <param name="trailingMargin">尾部留白（DIP）。/ Trailing margin in DIP.</param>
    /// <param name="measuredTextWidth">实测媒体文字宽度（DIP）；为 null 时沿用整区吞噬的传统排布。/ Measured text width; null falls back to full-zone absorption.</param>
    /// <param name="alignment">媒体文字排布对齐方式。/ Text alignment for spacing distribution.</param>
    /// <param name="protectedTextWidth">为文字和悬停控件保留的宽度，频谱与媒体控制之间的额外间距不占用这部分空间。/ Width reserved for text and hover controls before adding extra spacing between spectrum and transport.</param>
    public static TaskbarRestLayout Arrange(
        IReadOnlyList<TaskbarRestComponent> order,
        Func<TaskbarRestComponent, double> widthOf,
        Func<TaskbarRestComponent, bool> isVisible,
        double leadingInset,
        double availableWidth,
        double sectionGap,
        double trailingMargin,
        double? measuredTextWidth = null,
        TaskbarMediaTextAlignment alignment = TaskbarMediaTextAlignment.Left,
        double protectedTextWidth = 0)
    {
        var visible = new List<TaskbarRestComponent>(order.Count);
        foreach (var component in order)
        {
            if (isVisible(component))
            {
                visible.Add(component);
            }
        }

        if (visible.Count == 0)
        {
            return new TaskbarRestLayout([], 0);
        }

        var textIndex = visible.IndexOf(TaskbarRestComponent.MediaText);
        var hasText = textIndex >= 0;

        var fixedWidth = 0.0;
        foreach (var component in visible)
        {
            if (component == TaskbarRestComponent.MediaText)
            {
                continue;
            }

            fixedWidth += Math.Max(0, widthOf(component));
        }

        var gap = Math.Max(0, sectionGap);
        var remainingWidth = availableWidth - leadingInset - trailingMargin - fixedWidth - (visible.Count - 1) * gap;
        if (!double.IsFinite(remainingWidth) || remainingWidth < 0)
            return ArrangeIcons(visible, widthOf, availableWidth, gap);
        var spectrumIndex = visible.IndexOf(TaskbarRestComponent.Spectrum);
        var controlsIndex = visible.IndexOf(TaskbarRestComponent.MediaControls);
        var transportGapIndex = spectrumIndex >= 0 && controlsIndex >= 0 && Math.Abs(spectrumIndex - controlsIndex) == 1
            ? Math.Min(spectrumIndex, controlsIndex)
            : -1;
        const double preferredExtraGap = 4;
        var extraGap = transportGapIndex >= 0
            ? Math.Clamp(remainingWidth - (hasText ? Math.Max(0, protectedTextWidth) : 0), 0, preferredExtraGap)
            : 0;
        double GapAfter(int index) => gap + (index == transportGapIndex ? extraGap : 0);
        double GapSpan(int start, int end) => Math.Max(0, end - start - 1) * gap +
            (transportGapIndex >= start && transportGapIndex < end - 1 ? extraGap : 0);

        var maxTextWidth = hasText ? Math.Max(0, remainingWidth - extraGap) : 0;

        // 如果未给出实测文字宽度、没有文字组件或文字已超出可用空间，沿用经典全区排布（确保已有测试与溢出跑马灯完全兼容）
        if (!measuredTextWidth.HasValue || !hasText || maxTextWidth <= 0 || measuredTextWidth.Value >= maxTextWidth)
        {
            var legacyPlacements = new List<TaskbarRestPlacement>(visible.Count);
            var legacyCursor = Math.Max(0, leadingInset);
            for (var index = 0; index < visible.Count; index++)
            {
                var component = visible[index];
                var width = component == TaskbarRestComponent.MediaText ? maxTextWidth : Math.Max(0, widthOf(component));
                legacyPlacements.Add(new TaskbarRestPlacement(component, legacyCursor, width));
                legacyCursor += width;
                if (index < visible.Count - 1)
                {
                    legacyCursor += GapAfter(index);
                }
            }

            return new TaskbarRestLayout(legacyPlacements, legacyCursor + Math.Max(0, trailingMargin));
        }

        // 内容感知的紧凑排布：文字按实测宽度收拢，若紧随其后是频谱则两者编为一个紧凑内容组（间距为 sectionGap）
        var effectiveTextWidth = Math.Min(maxTextWidth, Math.Max(0, measuredTextWidth.Value));

        // 头部组件（在文字之前的组件，如封面）
        var headWidth = 0.0;
        for (var i = 0; i < textIndex; i++)
        {
            headWidth += Math.Max(0, widthOf(visible[i]));
        }
        var headGapTotal = GapSpan(0, textIndex);
        var headSpan = textIndex > 0 ? headWidth + headGapTotal : 0.0;
        var headRight = textIndex > 0 ? Math.Max(0, leadingInset) + headSpan : Math.Max(0, leadingInset);

        // 尾部组件（在文字及紧随频谱之后的组件，如播控组、性能、设备、音量）
        var tailStartIndex = textIndex + 1;
        var hasPairedSpectrum = false;
        if (tailStartIndex < visible.Count && visible[tailStartIndex] == TaskbarRestComponent.Spectrum)
        {
            // Keep spectrum beside the title only when nothing follows it; with transport after EQ,
            // both ride in the tail so they stay grouped and anchor to the trailing margin.
            var controlsFollowSpectrum = tailStartIndex + 1 < visible.Count &&
                visible[tailStartIndex + 1] == TaskbarRestComponent.MediaControls;
            if (!controlsFollowSpectrum)
            {
                hasPairedSpectrum = true;
                tailStartIndex++;
            }
        }

        var tailCount = visible.Count - tailStartIndex;
        var tailWidth = 0.0;
        for (var i = tailStartIndex; i < visible.Count; i++)
        {
            tailWidth += Math.Max(0, widthOf(visible[i]));
        }
        var tailGapTotal = GapSpan(tailStartIndex, visible.Count);
        var tailSpan = tailCount > 0 ? tailWidth + tailGapTotal : 0.0;
        var tailLeft = tailCount > 0 ? availableWidth - Math.Max(0, trailingMargin) - tailSpan : availableWidth - Math.Max(0, trailingMargin);

        // 内容区可用跨度
        var contentAreaLeft = textIndex > 0 ? headRight + GapAfter(textIndex - 1) : Math.Max(0, leadingInset);
        var contentAreaRight = tailCount > 0 ? tailLeft - GapAfter(tailStartIndex - 1) : availableWidth - Math.Max(0, trailingMargin);
        var availableSpan = Math.Max(0, contentAreaRight - contentAreaLeft);

        var pairedSpectrumWidth = hasPairedSpectrum ? Math.Max(0, widthOf(TaskbarRestComponent.Spectrum)) : 0.0;
        var contentGroupWidth = hasPairedSpectrum
            ? effectiveTextWidth + GapAfter(textIndex) + pairedSpectrumWidth
            : effectiveTextWidth;

        var slack = Math.Max(0, availableSpan - contentGroupWidth);
        var offset = alignment switch
        {
            TaskbarMediaTextAlignment.Center => slack / 2.0,
            TaskbarMediaTextAlignment.Right => slack,
            _ => 0.0
        };

        var contentStart = contentAreaLeft + offset;

        var placements = new List<TaskbarRestPlacement>(visible.Count);
        // 1. 头部组件
        var cursor = Math.Max(0, leadingInset);
        for (var i = 0; i < textIndex; i++)
        {
            var comp = visible[i];
            var w = Math.Max(0, widthOf(comp));
            placements.Add(new TaskbarRestPlacement(comp, cursor, w));
            cursor += w + GapAfter(i);
        }

        // 2. 媒体文字
        placements.Add(new TaskbarRestPlacement(TaskbarRestComponent.MediaText, contentStart, effectiveTextWidth));

        // 3. 紧随其后的频谱（与文字保持紧凑间距）
        if (hasPairedSpectrum)
        {
            placements.Add(new TaskbarRestPlacement(
                TaskbarRestComponent.Spectrum,
                contentStart + effectiveTextWidth + GapAfter(textIndex),
                pairedSpectrumWidth));
        }

        // 4. 尾部组件（频谱、播控等）：锚定在尾部留白内侧，避免短标题时播控右侧留下大片死区。
        //    The tail anchors inside the trailing margin so a short title does not strand controls with empty pill to their right.
        var tailCursor = tailCount > 0
            ? tailLeft
            : contentStart + contentGroupWidth + gap;
        for (var i = tailStartIndex; i < visible.Count; i++)
        {
            var comp = visible[i];
            var w = Math.Max(0, widthOf(comp));
            placements.Add(new TaskbarRestPlacement(comp, tailCursor, w));
            tailCursor += w + GapAfter(i);
        }

        return new TaskbarRestLayout(placements, availableWidth);
    }
}
