using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Components;

/// <summary>Timeline feedback changes the rail and thumb, never the slider's layout or value.</summary>
public static class GlassSliderMotion
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(GlassSliderMotion), new PropertyMetadata(false, OnEnabledChanged));
    private static readonly ConditionalWeakTable<Slider, Interaction> Interactions = new();
    public static bool GetEnabled(DependencyObject target) => (bool)target.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject target, bool value) => target.SetValue(EnabledProperty, value);

    private static void OnEnabledChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        if (target is not Slider slider) return;
        if ((bool)e.NewValue) Interactions.GetValue(slider, static control => new Interaction(control)).Attach();
        else if (Interactions.TryGetValue(slider, out var interaction)) interaction.Detach();
    }

    internal static void SetVisualState(Slider slider, bool hovered, bool dragging, bool animate)
    {
        slider.ApplyTemplate();
        var motion = MotionPolicy.ResolveCurrent();
        double strength = GlassControlMotion.GetMotionStrength(slider);
        bool active = slider.IsEnabled && (hovered || dragging || slider.IsKeyboardFocusWithin);
        bool transitions = animate && slider.IsLoaded && motion.UseTransitions && strength > 0;
        var duration = TimeSpan.FromMilliseconds(dragging ? 90 : active ? 150 : 210);
        if (slider.Template?.FindName("RailSurface", slider) is FrameworkElement rail)
        {
            if (rail.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
                rail.RenderTransform = scale = new ScaleTransform();
            GlassControlMotion.Animate(scale, ScaleTransform.ScaleYProperty,
                active && motion.UseDecorativeEffects ? 1 + (dragging ? 0.75 : 0.50) * strength : 1, duration, transitions);
        }
        if (slider.Template?.FindName("ProgressOuterGlow", slider) is UIElement outerGlow)
            GlassControlMotion.Animate(outerGlow, UIElement.OpacityProperty,
                !motion.UseDecorativeEffects ? 0.24 : (dragging ? 0.78 : active ? 0.60 : 0.36) * strength, duration, transitions);
        if (slider.Template?.FindName("TrackLight", slider) is UIElement light)
            GlassControlMotion.Animate(light, UIElement.OpacityProperty,
                !motion.UseDecorativeEffects ? 0 : (dragging ? 0.32 : active ? 0.20 : 0.08) * strength, duration, transitions);
        if (slider.Template?.FindName("HoverPreviewBar", slider) is UIElement preview)
            GlassControlMotion.Animate(preview, UIElement.OpacityProperty,
                slider.IsEnabled && hovered && !dragging ? 1 : 0, duration, transitions);
        if (slider.Template?.FindName("PART_Track", slider) is Track { Thumb: { } thumb })
        {
            thumb.ApplyTemplate();
            if (thumb.Template?.FindName("ThumbSurface", thumb) is FrameworkElement surface)
            {
                GlassControlMotion.Animate(surface, UIElement.OpacityProperty, active ? 1 : 0, duration, transitions);
                if (thumb.Template?.FindName("ThumbHead", thumb) is FrameworkElement head)
                {
                    if (head.RenderTransform is not ScaleTransform headScale || headScale.IsFrozen)
                        head.RenderTransform = headScale = new ScaleTransform();
                    double targetX = !motion.UseDecorativeEffects ? 1 : dragging ? 1 + 0.08 * strength : active ? 1 : 1 - 0.15 * strength;
                    double targetY = !motion.UseDecorativeEffects ? 1 : dragging ? 1 + 0.14 * strength : active ? 1 : 1 - 0.40 * strength;
                    GlassControlMotion.Animate(headScale, ScaleTransform.ScaleXProperty, targetX, duration, transitions);
                    GlassControlMotion.Animate(headScale, ScaleTransform.ScaleYProperty, targetY, duration, transitions);
                }
                else
                {
                    if (surface.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
                        surface.RenderTransform = scale = new ScaleTransform();
                    double target = !motion.UseDecorativeEffects ? 1 : 1 + (dragging ? 0.20 : active ? 0.08 : 0) * strength;
                    GlassControlMotion.Animate(scale, ScaleTransform.ScaleXProperty, target, duration, transitions);
                    GlassControlMotion.Animate(scale, ScaleTransform.ScaleYProperty, target, duration, transitions);
                }
                if (thumb.Template?.FindName("ThumbHalo", thumb) is UIElement halo)
                    GlassControlMotion.Animate(halo, UIElement.OpacityProperty,
                        motion.UseDecorativeEffects && active ? (dragging ? 0.40 : 0.24) * strength : 0, duration, transitions);
            }
        }
    }

    internal static void SetHoverPreviewPosition(Slider slider, double? x)
    {
        if (slider.Template?.FindName("HoverPreviewBar", slider) is FrameworkElement preview)
            preview.Width = x is double pos && double.IsFinite(pos) ? Math.Clamp(pos, 0, Math.Max(0, slider.ActualWidth)) : 0;
    }

    private sealed class Interaction
    {
        private readonly Slider _slider;
        private readonly MouseButtonEventHandler _pointerDownHandler;
        private readonly MouseButtonEventHandler _pointerUpHandler;
        private bool _attached;
        private bool _pointerDown;

        public Interaction(Slider slider)
        {
            _slider = slider;
            _pointerDownHandler = PointerDown;
            _pointerUpHandler = PointerUp;
        }

        public void Attach()
        {
            if (_attached) return;
            _attached = true;
            _slider.Loaded += Loaded;
            _slider.Unloaded += Unloaded;
            _slider.MouseEnter += PointerChanged;
            _slider.MouseLeave += PointerChanged;
            _slider.MouseMove += PointerMoved;
            _slider.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, _pointerDownHandler, handledEventsToo: true);
            _slider.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, _pointerUpHandler, handledEventsToo: true);
            _slider.LostMouseCapture += CaptureLost;
            _slider.IsKeyboardFocusWithinChanged += AvailabilityChanged;
            _slider.IsEnabledChanged += AvailabilityChanged;
            _slider.IsVisibleChanged += AvailabilityChanged;
            if (_slider.IsLoaded) Refresh(false);
        }
        public void Detach()
        {
            if (!_attached) return;
            _slider.Loaded -= Loaded;
            _slider.Unloaded -= Unloaded;
            _slider.MouseEnter -= PointerChanged;
            _slider.MouseLeave -= PointerChanged;
            _slider.MouseMove -= PointerMoved;
            _slider.RemoveHandler(UIElement.PreviewMouseLeftButtonDownEvent, _pointerDownHandler);
            _slider.RemoveHandler(UIElement.PreviewMouseLeftButtonUpEvent, _pointerUpHandler);
            _slider.LostMouseCapture -= CaptureLost;
            _slider.IsKeyboardFocusWithinChanged -= AvailabilityChanged;
            _slider.IsEnabledChanged -= AvailabilityChanged;
            _slider.IsVisibleChanged -= AvailabilityChanged;
            Reset();
            _attached = false;
        }
        private void Refresh(bool animate = true) => SetVisualState(_slider, _slider.IsMouseOver, _pointerDown, animate);
        private void Reset() { _pointerDown = false; SetHoverPreviewPosition(_slider, null); SetVisualState(_slider, false, false, false); }
        private void Loaded(object sender, RoutedEventArgs e) => Refresh(false);
        private void Unloaded(object sender, RoutedEventArgs e) => Reset();
        private void PointerChanged(object sender, MouseEventArgs e)
        {
            if (!_slider.IsMouseOver && !_slider.IsMouseCaptureWithin) { Reset(); return; }
            if (_slider.IsMouseOver && _slider.IsEnabled && !_pointerDown)
                SetHoverPreviewPosition(_slider, e.GetPosition(_slider).X);
            Refresh();
        }
        private void PointerMoved(object sender, MouseEventArgs e)
        {
            if (_slider.IsEnabled && !_pointerDown)
                SetHoverPreviewPosition(_slider, e.GetPosition(_slider).X);
        }
        private void PointerDown(object sender, MouseButtonEventArgs e) { _pointerDown = true; Refresh(); }
        private void PointerUp(object sender, MouseButtonEventArgs e)
        {
            _pointerDown = false;
            if (_slider.IsMouseOver && _slider.IsEnabled)
                SetHoverPreviewPosition(_slider, e.GetPosition(_slider).X);
            Refresh();
        }
        private void CaptureLost(object sender, MouseEventArgs e) { _pointerDown = false; Refresh(); }
        private void AvailabilityChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!_slider.IsEnabled || !_slider.IsVisible || (e.Property == UIElement.IsKeyboardFocusWithinProperty && !_slider.IsKeyboardFocusWithin && !_slider.IsMouseCaptureWithin))
            {
                _pointerDown = false;
                SetHoverPreviewPosition(_slider, null);
            }
            Refresh();
        }
    }
}
