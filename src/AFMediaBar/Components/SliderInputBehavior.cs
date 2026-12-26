using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Components;

/// <summary>
/// 设置页滑杆的选中与调节输入。
///
/// 滑杆的选中就是键盘焦点：点击或拖动滑杆即获得焦点（行的强调色内圈随之亮起），因此鼠标入口与 Tab 完全一致。
/// 选中时左右方向键按一下走一格、按住则按时间加长每次的距离，滚轮按一下走一格；未选中时滚轮不拦截，页面照常滚动。
/// Selection and adjustment input for settings-page sliders.
///
/// A slider's selection is its keyboard focus: clicking or dragging it takes focus, which lights the row's accent ring, so the
/// mouse entry and Tab behave identically. While selected, an arrow key moves one step and accelerates the longer it is held,
/// and a wheel notch moves one step; while unselected the wheel is left alone so the page keeps scrolling.
/// </summary>
public static class SliderInputBehavior
{
    /// <summary>是否启用该行为；设置页滑杆样式默认开启，任务栏表面的滑杆显式关闭。 / Whether the behavior is attached; settings-row styles enable it and taskbar-surface sliders opt out explicitly.</summary>
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled",
        typeof(bool),
        typeof(SliderInputBehavior),
        new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly DependencyProperty HoldProperty = DependencyProperty.RegisterAttached(
        "Hold",
        typeof(HoldState),
        typeof(SliderInputBehavior),
        new PropertyMetadata(null));

    /// <summary>复用同一个委托实例，使 AddHandler 与 RemoveHandler 一定配对。 / One shared delegate instance so AddHandler and RemoveHandler always pair up.</summary>
    private static readonly MouseButtonEventHandler MouseDownHandler = OnPreviewMouseLeftButtonDown;

    /// <summary>读取行为是否启用。/ Reads whether the behavior is attached.</summary>
    /// <param name="element">目标滑杆。/ Target slider.</param>
    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    /// <summary>启用或关闭行为。/ Attaches or detaches the behavior.</summary>
    /// <param name="element">目标滑杆。/ Target slider.</param>
    /// <param name="value">是否启用。/ Whether to attach.</param>
    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Slider slider)
            return;

        if (e.NewValue is true)
        {
            // 鼠标按下必须用 AddHandler + handledEventsToo 注册：Slider 自己处理"点击轨道直接跳到该点"
            // （IsMoveToPointEnabled 为真时），并在同一个预览事件里把它标记为已处理。用 += 注册的处理器收不到已处理的事件，
            // 于是点滑块圆点能选中、点空白轨道却连焦点都没拿到——这正是"只有点圆点才能选中"的根因。
            // The mouse-down handler must be attached with AddHandler and handledEventsToo: when IsMoveToPointEnabled is true the
            // Slider itself handles "click the track to jump there" and marks that same preview event handled. A handler attached
            // with += never receives a handled event, so clicking the thumb selected the slider while clicking the empty track did
            // not even take focus - the exact reason only the thumb worked.
            slider.AddHandler(Mouse.PreviewMouseDownEvent, MouseDownHandler, handledEventsToo: true);
            slider.PreviewKeyDown += OnPreviewKeyDown;
            slider.PreviewKeyUp += OnPreviewKeyUp;
            slider.PreviewMouseWheel += OnPreviewMouseWheel;
            slider.LostKeyboardFocus += OnLostKeyboardFocus;
            slider.Unloaded += OnUnloaded;
            return;
        }

        slider.RemoveHandler(Mouse.PreviewMouseDownEvent, MouseDownHandler);
        slider.PreviewKeyDown -= OnPreviewKeyDown;
        slider.PreviewKeyUp -= OnPreviewKeyUp;
        slider.PreviewMouseWheel -= OnPreviewMouseWheel;
        slider.LostKeyboardFocus -= OnLostKeyboardFocus;
        slider.Unloaded -= OnUnloaded;
        StopHold(slider);
    }

    /// <summary>
    /// 点击滑杆即选中：这里只补焦点，事件不标记为已处理，因此滑块拖动与点击轨道定位仍然照旧。
    /// A click selects the slider: this only supplies focus and leaves the event unhandled, so thumb dragging and
    /// click-to-position keep working unchanged.
    /// </summary>
    private static void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && sender is Slider slider && !slider.IsKeyboardFocusWithin)
            slider.Focus();
    }

    internal static SliderAdjustmentDirection? DirectionFor(Key key) => key switch
    {
        Key.Left or Key.Down => SliderAdjustmentDirection.Decrease,
        Key.Right or Key.Up => SliderAdjustmentDirection.Increase,
        _ => null
    };

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not Slider slider || DirectionFor(e.Key) is not { } direction)
            return;

        // 重复由当前方向的计时器独占，系统连发不能重启已取消的按键或抢回方向。
        // The active timer owns repeat. OS repeats cannot revive a cancelled key or reclaim the direction.
        e.Handled = true;
        if (e.IsRepeat || GetHold(slider)?.Direction == direction)
            return;

        StopHold(slider);
        var state = new HoldState { Direction = direction };
        slider.SetValue(HoldProperty, state);
        // A locally declared one-tick SmallChange keeps the first arrow precise even when the
        // taskbar's available span changes. Holding or scrolling still covers large ranges quickly.
        var step = slider.IsSnapToTickEnabled && slider.ReadLocalValue(Slider.SmallChangeProperty) is double declared &&
            declared > 0 && declared == slider.TickFrequency ? declared : ResolveBaseStep(slider);
        if (!AdvanceHold(slider, state, step))
            return;

        state.StartedAt = Stopwatch.GetTimestamp();
        state.Timer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = SliderAdjustmentPolicy.AccelerationStartDelay,
            Tag = slider
        };
        state.Timer.Tick += OnHoldTick;
        state.Timer.Start();
    }

    // Alt can be pressed between the initial arrow and its release.
    internal static Key ReleasedKey(KeyEventArgs e) => e.Key == Key.System ? e.SystemKey : e.Key;

    private static void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        var key = ReleasedKey(e);
        if (sender is Slider slider && GetHold(slider) is { } state && DirectionFor(key) == state.Direction)
            StopHold(slider);
    }

    private static void OnHoldTick(object? sender, EventArgs e)
    {
        if (sender is not DispatcherTimer { Tag: Slider slider } timer ||
            GetHold(slider) is not { } state || state.Timer != timer)
            return;

        if (timer.Interval != SliderAdjustmentPolicy.RepeatInterval)
            timer.Interval = SliderAdjustmentPolicy.RepeatInterval;

        var held = Stopwatch.GetElapsedTime(state.StartedAt);
        var step = SliderAdjustmentPolicy.ResolveRepeatStep(
            ResolveBaseStep(slider),
            held,
            slider.Minimum,
            slider.Maximum);
        AdvanceHold(slider, state, step);
    }

    private static bool AdvanceHold(Slider slider, HoldState state, double step)
    {
        var moved = ApplyStep(slider, step, state.Direction);
        // ValueChanged 可同步失焦、卸载或切换方向。旧按键不能再启动计时器，也不能结束新按键。
        // ValueChanged can cancel or replace this hold synchronously. Never arm a retired timer or stop its successor.
        if (GetHold(slider) != state)
            return false;

        if (moved && (state.Direction == SliderAdjustmentDirection.Increase
            ? slider.Value < slider.Maximum : slider.Value > slider.Minimum))
            return true;

        StopHold(slider);
        return false;
    }

    /// <summary>
    /// 滚轮只在滑杆已选中时调节，并标记为已处理以阻止页面同时滚动；未选中时完全放行，滚轮仍然是滚页面。
    /// The wheel adjusts only while the slider is selected and marks the event handled so the page does not scroll at the same
    /// time; while unselected the event is left alone and the wheel still scrolls the page.
    /// </summary>
    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not Slider slider || !slider.IsKeyboardFocusWithin || e.Delta == 0)
            return;

        var direction = e.Delta > 0 ? SliderAdjustmentDirection.Increase : SliderAdjustmentDirection.Decrease;
        StopHold(slider);
        ApplyStep(slider, ResolveBaseStep(slider) * Math.Max(1, Math.Abs((long)e.Delta) / 120), direction);
        e.Handled = true;
    }

    private static void OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is Slider slider)
            StopHold(slider);
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is Slider slider)
            StopHold(slider);
    }

    /// <summary>按当前步长调节一次，并返回取值是否真的发生了变化。 / Adjusts once by the given step and reports whether the value actually moved.</summary>
    private static bool ApplyStep(Slider slider, double step, SliderAdjustmentDirection direction)
    {
        if (!double.IsFinite(step) || step <= 0)
            return false;

        var next = SliderAdjustmentPolicy.Adjust(slider.Value, step, direction, slider.Minimum, slider.Maximum);
        if (Math.Abs(next - slider.Value) < double.Epsilon)
            return false;

        slider.Value = next;
        return true;
    }

    private static double ResolveBaseStep(Slider slider) =>
        SliderAdjustmentPolicy.ResolveBaseStep(
            slider.Minimum,
            slider.Maximum,
            slider.IsSnapToTickEnabled ? slider.TickFrequency : 0,
            slider.SmallChange);

    private static HoldState? GetHold(DependencyObject element) => (HoldState?)element.GetValue(HoldProperty);

    private static void StopHold(Slider slider)
    {
        if (GetHold(slider) is not { } state)
            return;

        if (state.Timer is { } timer)
        {
            timer.Stop();
            timer.Tick -= OnHoldTick;
            timer.Tag = null;
        }
        slider.ClearValue(HoldProperty);
    }

    /// <summary>一次长按的进行时状态：方向、起始时刻与重复计时器。 / State of one in-progress hold: direction, start timestamp, and repeat timer.</summary>
    private sealed class HoldState
    {
        public SliderAdjustmentDirection Direction { get; init; }

        public long StartedAt { get; set; }

        public DispatcherTimer? Timer { get; set; }
    }
}
