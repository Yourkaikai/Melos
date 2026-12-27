using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Components;

/// <summary>可打断的玻璃按钮反馈动效，不触发布局变更也不常驻动画时钟。 / Interruptible glass-button feedback without layout changes or permanent clocks.</summary>
public static class GlassControlMotion
{
    private static readonly CubicEase DefaultEaseOut = CreateDefaultEaseOut();

    private static CubicEase CreateDefaultEaseOut()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(GlassControlMotion), new PropertyMetadata(false, OnEnabledChanged));
    public static readonly DependencyProperty HoverScaleProperty = DependencyProperty.RegisterAttached(
        "HoverScale", typeof(double), typeof(GlassControlMotion), new PropertyMetadata(1.04));
    public static readonly DependencyProperty PressedScaleProperty = DependencyProperty.RegisterAttached(
        "PressedScale", typeof(double), typeof(GlassControlMotion), new PropertyMetadata(0.95));
    public static readonly DependencyProperty MotionStrengthProperty = DependencyProperty.RegisterAttached(
        "MotionStrength", typeof(double), typeof(GlassControlMotion),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.Inherits));
    private static readonly ConditionalWeakTable<Control, Interaction> Interactions = new();
    private static readonly ConditionalWeakTable<DependencyObject, Dictionary<DependencyProperty, long>> AnimationVersions = new();

    public static bool GetEnabled(DependencyObject target) => (bool)target.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject target, bool value) => target.SetValue(EnabledProperty, value);
    public static double GetHoverScale(DependencyObject target) => (double)target.GetValue(HoverScaleProperty);
    public static void SetHoverScale(DependencyObject target, double value) => target.SetValue(HoverScaleProperty, value);
    public static double GetPressedScale(DependencyObject target) => (double)target.GetValue(PressedScaleProperty);
    public static void SetPressedScale(DependencyObject target, double value) => target.SetValue(PressedScaleProperty, value);
    public static double GetMotionStrength(DependencyObject target) => Math.Clamp((double)target.GetValue(MotionStrengthProperty), 0, 1);
    public static void SetMotionStrength(DependencyObject target, double value) => target.SetValue(MotionStrengthProperty, double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 1);

    private static void OnEnabledChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not Control control) return;
        if ((bool)e.NewValue)
            Interactions.GetValue(control, static target => new Interaction(target)).Attach();
        else if (Interactions.TryGetValue(control, out var interaction))
            interaction.Detach();
    }

    // The native preview calls this same visual path without firing media commands.
    internal static void SetVisualState(Control control, bool hovered, bool pressed, bool animate)
    {
        control.ApplyTemplate();
        if (control.Template?.FindName("Surface", control) is not FrameworkElement surface) return;
        if (surface.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
        {
            scale = new ScaleTransform();
            surface.RenderTransform = scale;
        }
        var motion = MotionPolicy.ResolveCurrent();
        double strength = GetMotionStrength(control);
        bool enabled = control.IsEnabled;
        hovered &= enabled;
        pressed &= enabled;
        double requestedScale = pressed ? GetPressedScale(control) : hovered ? GetHoverScale(control) : 1;
        double targetScale = !motion.UseDecorativeEffects ? 1 : 1 + (requestedScale - 1) * strength;
        var duration = TimeSpan.FromMilliseconds(pressed ? 80 : hovered ? 150 : 190);
        bool transitions = animate && motion.UseTransitions && control.IsLoaded && strength > 0;
        Animate(scale, ScaleTransform.ScaleXProperty, targetScale, duration, transitions);
        Animate(scale, ScaleTransform.ScaleYProperty, targetScale, duration, transitions);
        if (control.Template.FindName("HoverSheen", control) is UIElement sheen)
            Animate(sheen, UIElement.OpacityProperty,
                pressed ? 0.35 : hovered ? 0.75 : control.IsKeyboardFocused ? 0.3 : 0,
                duration, transitions);
        if (control.Template.FindName("PressedShade", control) is UIElement shade)
            Animate(shade, UIElement.OpacityProperty, pressed ? 1 : 0, duration, transitions);
    }

    internal static void Animate(DependencyObject target, DependencyProperty property, double value, TimeSpan duration, bool animate, TimeSpan? delay = null, Action? completed = null, IEasingFunction? easing = null)
    {
        double current = (double)target.GetValue(property);
        var versions = AnimationVersions.GetOrCreateValue(target);
        long version = versions.TryGetValue(property, out var previous) ? previous + 1 : 1;
        versions[property] = version;
        ClearAnimation(target, property);
        if (!animate || Math.Abs(current - value) < 0.0001)
        {
            target.SetValue(property, value);
            completed?.Invoke();
            return;
        }
        // Keep the visible base at the interrupted value until the new clock ticks.
        // Use HoldEnd so MIL never blinks back to `current` at t >= duration on 120/240 Hz displays
        // before UI-thread Completed writes `value` and atomically clears the animation clock.
        target.SetValue(property, current);
        var animation = new DoubleAnimation(current, value, duration)
        {
            BeginTime = delay ?? TimeSpan.Zero,
            EasingFunction = easing ?? DefaultEaseOut,
            FillBehavior = FillBehavior.HoldEnd
        };
        Timeline.SetDesiredFrameRate(animation, DisplayRefreshRatePolicy.CurrentDesiredFrameRate);
        animation.Completed += (_, _) =>
        {
            if (versions[property] != version) return;
            target.SetValue(property, value);
            ClearAnimation(target, property);
            completed?.Invoke();
        };
        if (target is Animatable freezable)
            freezable.BeginAnimation(property, animation);
        else if (target is UIElement element)
            element.BeginAnimation(property, animation);
    }

    internal static void Cancel(DependencyObject target, DependencyProperty property)
    {
        double current = (double)target.GetValue(property);
        var versions = AnimationVersions.GetOrCreateValue(target);
        versions[property] = versions.TryGetValue(property, out var previous) ? previous + 1 : 1;
        target.SetValue(property, current);
        ClearAnimation(target, property);
    }

    private static void ClearAnimation(DependencyObject target, DependencyProperty property)
    {
        if (target is Animatable freezable)
            freezable.BeginAnimation(property, null);
        else if (target is UIElement element)
            element.BeginAnimation(property, null);
    }

    private sealed class Interaction(Control control)
    {
        private bool _attached;
        private bool _pointerDown;
        private bool _keyDown;

        public void Attach()
        {
            if (_attached) return;
            _attached = true;
            control.Loaded += Loaded;
            control.Unloaded += Unloaded;
            control.MouseEnter += PointerChanged;
            control.MouseLeave += PointerChanged;
            control.PreviewMouseLeftButtonDown += PointerDown;
            control.PreviewMouseLeftButtonUp += PointerUp;
            control.LostMouseCapture += CaptureLost;
            control.PreviewKeyDown += KeyDown;
            control.PreviewKeyUp += KeyUp;
            control.LostKeyboardFocus += FocusLost;
            control.IsKeyboardFocusedChanged += AvailabilityChanged;
            control.IsEnabledChanged += AvailabilityChanged;
            control.IsVisibleChanged += AvailabilityChanged;
            if (control.IsLoaded) Refresh(false);
        }

        public void Detach()
        {
            if (!_attached) return;
            control.Loaded -= Loaded;
            control.Unloaded -= Unloaded;
            control.MouseEnter -= PointerChanged;
            control.MouseLeave -= PointerChanged;
            control.PreviewMouseLeftButtonDown -= PointerDown;
            control.PreviewMouseLeftButtonUp -= PointerUp;
            control.LostMouseCapture -= CaptureLost;
            control.PreviewKeyDown -= KeyDown;
            control.PreviewKeyUp -= KeyUp;
            control.LostKeyboardFocus -= FocusLost;
            control.IsKeyboardFocusedChanged -= AvailabilityChanged;
            control.IsEnabledChanged -= AvailabilityChanged;
            control.IsVisibleChanged -= AvailabilityChanged;
            Reset();
            _attached = false;
        }

        private void Refresh(bool animate = true) =>
            SetVisualState(control, control.IsMouseOver, _keyDown || (_pointerDown && control.IsMouseOver), animate);
        private void Reset() { _pointerDown = _keyDown = false; SetVisualState(control, false, false, false); }
        private void Loaded(object sender, RoutedEventArgs e) => Refresh(false);
        private void Unloaded(object sender, RoutedEventArgs e) => Reset();
        private void PointerChanged(object sender, MouseEventArgs e)
        {
            if (!control.IsMouseOver && !control.IsMouseCaptureWithin) _pointerDown = false;
            Refresh();
        }
        private void PointerDown(object sender, MouseButtonEventArgs e) { _pointerDown = true; Refresh(); }
        private void PointerUp(object sender, MouseButtonEventArgs e) { _pointerDown = false; Refresh(); }
        private void CaptureLost(object sender, MouseEventArgs e) { _pointerDown = false; Refresh(); }
        private void FocusLost(object sender, KeyboardFocusChangedEventArgs e) { _pointerDown = _keyDown = false; Refresh(); }
        private void AvailabilityChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!control.IsEnabled || !control.IsVisible) { Reset(); return; }
            Refresh();
        }
        private void KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key is Key.Space or Key.Enter) { _keyDown = true; Refresh(); }
        }
        private void KeyUp(object sender, KeyEventArgs e)
        {
            if (e.Key is Key.Space or Key.Enter) { _keyDown = false; Refresh(); }
        }
    }
}
