using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Appearance;

namespace AFMediaBar.Components;

// Reuse the optical damping of the desktop card. WPF drives the clock only
// while a control is moving and GlassControlMotion retargets from presentation.
internal sealed class SettingsSpring : IEasingFunction
{
    internal static readonly SettingsSpring Instance = new();
    public double Ease(double normalizedTime) =>
        OpticalResizeVisualPolicy.EvaluateOpticalSpringProgress(normalizedTime);
}

/// <summary>
/// 设置控件的短促按压和滑动反馈，仅移动底板和开关圆点。 / Brief feedback on settings surfaces, independent of content and hit targets.
/// </summary>
public static class SettingsPressMotion
{
    public static readonly DependencyProperty PressedProperty = DependencyProperty.RegisterAttached(
        "Pressed", typeof(bool), typeof(SettingsPressMotion), new PropertyMetadata(false, OnPressed));
    public static readonly DependencyProperty CheckedProperty = DependencyProperty.RegisterAttached(
        "Checked", typeof(bool), typeof(SettingsPressMotion), new PropertyMetadata(false, OnChecked));
    public static readonly DependencyProperty RailHeightProperty = DependencyProperty.RegisterAttached(
        "RailHeight", typeof(double), typeof(SettingsPressMotion), new PropertyMetadata(6d, OnRailHeight));
    public static readonly DependencyProperty ScrollEmphasisProperty = DependencyProperty.RegisterAttached(
        "ScrollEmphasis", typeof(double), typeof(SettingsPressMotion), new PropertyMetadata(0d, OnScrollEmphasis));
    public static readonly DependencyProperty GripSizeProperty = DependencyProperty.RegisterAttached(
        "GripSize", typeof(double), typeof(SettingsPressMotion), new PropertyMetadata(0d, OnGripSize));

    public static bool GetPressed(DependencyObject target) => (bool)target.GetValue(PressedProperty);
    public static void SetPressed(DependencyObject target, bool value) => target.SetValue(PressedProperty, value);
    public static bool GetChecked(DependencyObject target) => (bool)target.GetValue(CheckedProperty);
    public static void SetChecked(DependencyObject target, bool value) => target.SetValue(CheckedProperty, value);
    public static double GetRailHeight(DependencyObject target) => (double)target.GetValue(RailHeightProperty);
    public static void SetRailHeight(DependencyObject target, double value) => target.SetValue(RailHeightProperty, value);
    public static double GetScrollEmphasis(DependencyObject target) => (double)target.GetValue(ScrollEmphasisProperty);
    public static void SetScrollEmphasis(DependencyObject target, double value) => target.SetValue(ScrollEmphasisProperty, value);
    public static double GetGripSize(DependencyObject target) => (double)target.GetValue(GripSizeProperty);
    public static void SetGripSize(DependencyObject target, double value) => target.SetValue(GripSizeProperty, value);

    private static void OnGripSize(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not Border grip) return;
        if (grip.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
            grip.RenderTransform = scale = new ScaleTransform(0, 0);
        double factor = (double)e.NewValue / grip.Width;
        bool move = CanMove(grip);
        var duration = TimeSpan.FromMilliseconds(factor > 0 ? 205 : 135);
        var ease = factor > 0 ? SettingsSpring.Instance : null;
        GlassControlMotion.Animate(scale, ScaleTransform.ScaleXProperty, factor, duration, move, easing: ease);
        GlassControlMotion.Animate(scale, ScaleTransform.ScaleYProperty, factor, duration, move, easing: ease);
    }

    private static void OnScrollEmphasis(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not FrameworkElement grip || grip.TemplatedParent is not Control thumb ||
            thumb.Template.FindName("GripLight", thumb) is not Border light) return;
        if (grip.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
            grip.RenderTransform = scale = new ScaleTransform(0.6, 1);
        // Animate the ink only. The 14-DIP input area and the scroll ratio stay fixed.
        double amount = Math.Clamp((double)e.NewValue, 0, 1);
        bool move = CanMove(grip);
        var duration = TimeSpan.FromMilliseconds(amount > (double)e.OldValue ? 125 : 230);
        GlassControlMotion.Animate(scale, ScaleTransform.ScaleXProperty, 0.6 + 0.4 * amount, duration, move);
        GlassControlMotion.Animate(light, UIElement.OpacityProperty, amount, duration, move);
    }

    // Settings windows opt in through their scoped glass palette. Shared
    // templates in the player and the high-contrast theme stay still.
    private static bool CanMove(FrameworkElement part) =>
        part.IsLoaded && part.IsVisible && part.IsEnabled &&
        part.TryFindResource("AfSettingsGlassFieldBrush") is Brush field && field != Brushes.Transparent &&
        MotionPolicy.ResolveCurrent().UseDecorativeEffects;

    private static void OnPressed(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not FrameworkElement part) return;
        bool move = CanMove(part);
        if (!move && part.RenderTransform is not ScaleTransform) return;
        if (part.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
            part.RenderTransform = scale = new ScaleTransform();
        bool pressed = move && (bool)e.NewValue;
        var duration = TimeSpan.FromMilliseconds(pressed ? 76 : 270);
        // Cap the indentation in pixels so a wide text button never shrinks more than an icon button.
        double Factor(double extent) => pressed ? 1 - 1.8 / Math.Max(32, extent) : 1;
        var spring = pressed ? null : SettingsSpring.Instance;
        GlassControlMotion.Animate(scale, ScaleTransform.ScaleXProperty, Factor(part.ActualWidth), duration, move, easing: spring);
        GlassControlMotion.Animate(scale, ScaleTransform.ScaleYProperty, Factor(part.ActualHeight), duration, move, easing: spring);
    }

    private static void OnChecked(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not FrameworkElement knob) return;
        if (!CanMove(knob) || VisualTreeHelper.GetParent(knob) is not Border track)
        {
            if (knob.RenderTransform is TranslateTransform { IsFrozen: false } previous)
                GlassControlMotion.Animate(previous, TranslateTransform.XProperty, 0, TimeSpan.Zero, false);
            return;
        }

        // Alignment already chooses the final edge. Offset from it by the remaining travel,
        // preserving the current visual position if the switch changes again mid-slide.
        if (knob.RenderTransform is not TranslateTransform slide || slide.IsFrozen)
            knob.RenderTransform = slide = new TranslateTransform();
        double distance = Math.Max(0, track.ActualWidth - track.BorderThickness.Left - track.BorderThickness.Right
            - knob.Margin.Left - knob.Margin.Right - knob.ActualWidth);
        GlassControlMotion.Cancel(slide, TranslateTransform.XProperty);
        slide.X += (bool)e.NewValue ? -distance : distance;
        GlassControlMotion.Animate(slide, TranslateTransform.XProperty, 0, TimeSpan.FromMilliseconds(285), true,
            easing: SettingsSpring.Instance);
    }

    private static void OnRailHeight(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not FrameworkElement rail) return;
        if (rail.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
            rail.RenderTransform = scale = new ScaleTransform();
        bool move = CanMove(rail);
        double height = (double)e.NewValue;
        // Preserve the old immediate 6/8 rail and 16×24 thumb target in secondary or reduced-motion hosts.
        GlassControlMotion.Animate(scale, ScaleTransform.ScaleYProperty, (move ? height : Math.Min(8, height)) / 6,
            TimeSpan.FromMilliseconds(height == 6 ? 250 : 160), move, easing: SettingsSpring.Instance);
    }
}
