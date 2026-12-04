using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Components;

/// <summary>
/// 暂停↔播放形变图标。几何来自 Lucide（ISC），形变由 morphicons v1.7.1（MIT）离线计算：
/// resampleIcon(48) → buildPlan（把两条暂停竖条与播放三角按闭合环配对）→ snappy 弹簧
/// （k=420, c=30，ζ≈0.73）驱动 interpPolar 采样 25 帧；弹簧动力学已编码在帧序列里，
/// 运行时只按进度取帧并在相邻帧之间线性插值重建几何。
/// 运动策略关掉过渡时直接跳到目标帧。字形颜色由 <see cref="GlyphBrush"/> 决定：胶囊传
/// <c>TaskbarHoverForegroundBrush</c>，全屏面板传 <c>AfOnAccentBrush</c>。
/// </summary>
public partial class PlayPauseMorphIcon : UserControl
{
    public static readonly DependencyProperty IsPlayingProperty =
        DependencyProperty.Register(
            nameof(IsPlaying),
            typeof(bool),
            typeof(PlayPauseMorphIcon),
            new PropertyMetadata(false, OnIsPlayingChanged));

    /// <summary>形变进度：0 = 暂停双条，1 = 播放三角。由动画时钟逐帧驱动。/ Morph position, 0 = bars, 1 = triangle.</summary>
    public static readonly DependencyProperty MorphProgressProperty =
        DependencyProperty.Register(
            nameof(MorphProgress),
            typeof(double),
            typeof(PlayPauseMorphIcon),
            new PropertyMetadata(0.0, OnMorphProgressChanged));

    /// <summary>
    /// 字形画刷：描边与填充共用。任务栏胶囊传 <c>TaskbarHoverForegroundBrush</c>（随任务栏取色自适应），
    /// 全屏面板传 <c>AfOnAccentBrush</c>（强调底上的前景）——控件自身不再写死任何颜色。
    /// Glyph brush shared by stroke and fill: the taskbar pill passes <c>TaskbarHoverForegroundBrush</c>
    /// (taskbar-adaptive) and the full panel passes <c>AfOnAccentBrush</c> (foreground on the accent fill) —
    /// the control itself hard-codes no colour.
    /// </summary>
    public static readonly DependencyProperty GlyphBrushProperty =
        DependencyProperty.Register(
            nameof(GlyphBrush),
            typeof(Brush),
            typeof(PlayPauseMorphIcon),
            new PropertyMetadata(null));

    private bool _initialized;

    /// <summary>当前挂在 MorphProgress 上的形变时钟；它脱离可视化树后仍会继续走，卸载时必须摘掉。
    /// The morph clock currently attached to MorphProgress; it keeps ticking out of the visual tree, so it must be detached on unload.</summary>
    private AnimationClock? _morphClock;

    public PlayPauseMorphIcon()
    {
        InitializeComponent();
        _initialized = true;
        // 初始几何必须经由 MorphProgress 依赖属性落位：直接画帧会让属性停在默认值 0，
        // 之后任何形变都从错误的基线起步——开机即播放时，图标会整场显示成"播放三角"。
        // The initial frame must land through the MorphProgress property: painting it directly leaves the DP at
        // its default 0, so every later morph starts from the wrong baseline — with music already playing at
        // launch, the icon would show the play triangle for the whole session.
        MorphProgress = IsPlaying ? 0.0 : 1.0;
        // ApplyAnimationClock 挂上的时钟不随元素卸载而停走：脱离可视化树后它仍随全局动画节拍逐帧回调，
        // 持续写 MorphProgress 并重建几何，还借事件句柄把整个控件钉在内存里——这与 TaskBarMediaControl
        // 卸载时停掉封面旋转与液体摆动是同一类问题，因此卸载时必须把时钟摘下来。
        // A clock attached with ApplyAnimationClock does not stop when the element unloads: out of the visual tree it
        // still ticks with the global animation beat, keeps writing MorphProgress and rebuilding geometry, and pins
        // the whole control in memory through its event handler — the same problem TaskBarMediaControl addresses by
        // stopping its artwork spin and liquid head bob on unload, so the clock has to come off here.
        Unloaded += (_, _) => DetachMorphClock();
    }

    /// <summary>true = 正在播放（显示暂停双条）；false = 已暂停（显示播放三角）。/ Playing shows the pause bars.</summary>
    public bool IsPlaying
    {
        get => (bool)GetValue(IsPlayingProperty);
        set => SetValue(IsPlayingProperty, value);
    }

    public double MorphProgress
    {
        get => (double)GetValue(MorphProgressProperty);
        set => SetValue(MorphProgressProperty, value);
    }

    /// <summary>字形画刷（描边与填充）。/ The glyph brush applied to both stroke and fill.</summary>
    public Brush? GlyphBrush
    {
        get => (Brush?)GetValue(GlyphBrushProperty);
        set => SetValue(GlyphBrushProperty, value);
    }

    private static void OnIsPlayingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var glyph = (PlayPauseMorphIcon)d;
        if (!glyph._initialized)
            return;

        var playing = (bool)e.NewValue;

        var target = playing ? 0.0 : 1.0;   // 播放中 → 双条（帧 0）；已暂停 → 三角（帧 1）。

        // 控件不在可视化树里就不挂时钟：ApplyAnimationClock 的时钟脱离树后仍会一直走（见构造函数里的
        // Unloaded 清理）。此时先摘掉已有时钟，再直接把进度落位到目标帧——这样"卸载期间播放状态变化→
        // 重新加载"之后，图标的第一帧就是正确状态，而不是停在半途的旧形变上。
        // Never attach a clock while the control is out of the visual tree: an ApplyAnimationClock clock keeps
        // ticking after the element leaves the tree (see the Unloaded cleanup in the constructor). Detach any clock
        // first and land the progress on the target frame directly, so after a play-state change during unload and a
        // reload the icon's first frame is the correct state, not a morph frozen halfway.
        if (!glyph.IsLoaded)
        {
            glyph.DetachMorphClock();
            glyph.MorphProgress = target;
            return;
        }

        if (!MotionPolicy.ResolveCurrent().UseTransitions)
        {
            // 直接落位前先摘掉旧时钟：换挡（过渡开关切换）前挂上的 To-only 时钟仍会逐帧覆盖直接赋值，
            // 不摘的话图标会停在旧目标帧而不是本次的目标帧。
            // Detach the old clock before landing directly: a To-only clock attached before the policy switch still
            // overwrites a direct assignment frame by frame, which would freeze the icon on the previous target frame.
            glyph.DetachMorphClock();
            glyph.MorphProgress = target;
            return;
        }

        // 时钟逐帧驱动 MorphProgress；To-only 让中断的形变从当前位置自然续走。
        var from = glyph.MorphProgress;
        var animation = new DoubleAnimation(target, TimeSpan.FromMilliseconds(420))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        var clock = animation.CreateClock();
        clock.CurrentTimeInvalidated += (_, _) =>
            glyph.MorphProgress = from + (target - from) * (clock.CurrentProgress ?? 1);
        // ApplyAnimationClock 会顶掉旧时钟，但 _morphClock 只记得最后挂上的那个：引用必须跟着换成新时钟，
        // Unloaded 时的清理摘掉的才是真正还在走的那个。
        // ApplyAnimationClock displaces the old clock, but _morphClock only remembers the last one attached: the
        // reference must be swapped to the new clock in step, so the Unloaded cleanup detaches the one still running.
        glyph.ApplyAnimationClock(MorphProgressProperty, clock);
        glyph._morphClock = clock;
    }

    /// <summary>
    /// 摘掉挂在 MorphProgress 上的形变时钟并清空引用：引用必须始终指向实际还挂着的那个时钟，
    /// 卸载时的清理才能精确摘下仍在走的它。
    /// Detaches the morph clock attached to MorphProgress and clears the reference: the reference must always name
    /// the clock actually attached, so the unload cleanup detaches precisely the one still running.
    /// </summary>
    private void DetachMorphClock()
    {
        if (_morphClock is null)
            return;
        ApplyAnimationClock(MorphProgressProperty, null);
        _morphClock = null;
    }

    private static void OnMorphProgressChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((PlayPauseMorphIcon)d).RebuildFrame((double)e.NewValue);
    }

    private void RebuildFrame(double progress)
    {
        var t = Math.Clamp(progress, 0, 1) * (MorphFrameTable.Frames - 1);
        var frameA = (int)t;
        var frameB = Math.Min(frameA + 1, MorphFrameTable.Frames - 1);
        var frac = t - frameA;

        // 先求本帧全部插值点的墨迹包围盒，再把墨迹平移到 21×21 槽的正中。
        // WHY：帧表墨迹不从原点起画（暂停帧 x∈[5,19]、播放帧 x∈[5,21]），而 WPF 的 Path 布局槽
        // 从 (0,0) 起算——槽宽 = 墨迹最远端，Viewbox 居中的是槽而不是墨迹，整个字形因此系统性
        // 右偏（实测面板播放键右偏 ~1.5 DIP，暂停键同病）。21 = 帧表墨迹的历史最大纵向跨度，
        // 以它为槽则两表面所有帧的 Viewbox 缩放与旧渲染逐帧一致，只有位置被归正。
        // Compute the interpolated frame's ink bbox first, then translate the ink to the centre of a 21×21
        // slot. WHY: the table's ink does not start at the origin (pause x∈[5,19], play x∈[5,21]), while a WPF
        // Path layout slot starts at (0,0) — the slot spans to the ink's far edge, so the Viewbox centres the
        // slot, not the ink, and the whole glyph sits systematically right of centre (measured ~1.5 DIP on the
        // panel's play key; the pause key shares the defect). 21 is the table's historical largest vertical
        // span, so using it as the slot keeps every frame's Viewbox scale identical to the old rendering and
        // only recentres the position.
        var count = MorphFrameTable.ItemsPerFrame * MorphFrameTable.PointsPerItem;
        var points = new Point[count];
        for (var item = 0; item < MorphFrameTable.ItemsPerFrame; item++)
        {
            for (var i = 0; i < MorphFrameTable.PointsPerItem; i++)
            {
                points[item * MorphFrameTable.PointsPerItem + i] = FramePoint(frameA, item, i, frameB, frac);
            }
        }

        var minX = double.MaxValue;
        var maxX = double.MinValue;
        var minY = double.MaxValue;
        var maxY = double.MinValue;
        foreach (var p in points)
        {
            if (p.X < minX) minX = p.X;
            if (p.X > maxX) maxX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.Y > maxY) maxY = p.Y;
        }

        const double slotExtent = 21.0;
        var offsetX = (slotExtent - (maxX - minX)) / 2 - minX;
        var offsetY = (slotExtent - (maxY - minY)) / 2 - minY;

        var geometry = new StreamGeometry();
        geometry.FillRule = FillRule.Nonzero;
        using (var ctx = geometry.Open())
        {
            for (var item = 0; item < MorphFrameTable.ItemsPerFrame; item++)
            {
                var baseIndex = item * MorphFrameTable.PointsPerItem;
                var first = points[baseIndex];
                ctx.BeginFigure(new Point(first.X + offsetX, first.Y + offsetY), isFilled: true, isClosed: true);
                for (var i = 1; i < MorphFrameTable.PointsPerItem; i++)
                {
                    var p = points[baseIndex + i];
                    ctx.LineTo(new Point(p.X + offsetX, p.Y + offsetY), isStroked: true, isSmoothJoin: false);
                }
            }
        }
        geometry.Freeze();
        GlyphPath.Data = geometry;
    }

    private static Point FramePoint(int frameA, int item, int index, int frameB, double frac)
    {
        var stride = MorphFrameTable.PointsPerItem * 2;
        var offset = item * stride + index * 2;
        var beginA = frameA * MorphFrameTable.ItemsPerFrame * stride + offset;
        var beginB = frameB * MorphFrameTable.ItemsPerFrame * stride + offset;
        var ax = MorphFrameTable.FramesFlat[beginA];
        var ay = MorphFrameTable.FramesFlat[beginA + 1];
        var bx = MorphFrameTable.FramesFlat[beginB];
        var by = MorphFrameTable.FramesFlat[beginB + 1];
        return new Point(ax + (bx - ax) * frac, ay + (by - ay) * frac);
    }
}
