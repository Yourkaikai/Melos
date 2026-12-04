using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace AFMediaBar.Views.Windows;

public partial class FullPanelPreferencesWindow
{
    private static MotionProfile ControlMotion() =>
        FullPanelPresentationPolicy.ResolveMotion(MotionPolicy.ResolveCurrent(), SettingsManager.Current.FullPanelPresentation);

    private void RefreshControlMotionStrength(FullPanelPresentationSettings preferences)
    {
        var profile = FullPanelPresentationPolicy.ResolveMotion(MotionPolicy.ResolveCurrent(), preferences);
        double strength = profile.UseDecorativeEffects ? preferences.MotionIntensityPercent / 100d : 0;
        if (Resources["SheetControlMotionStrength"] is double previous && previous == strength)
            return;

        // The RGB editor opens in a separate visual tree and shares the sheet's resource dictionary.
        Resources["SheetControlMotionStrength"] = strength;
        GlassControlMotion.SetMotionStrength(SheetMotionRoot, strength);
    }

    private void Choices_Loaded(object sender, RoutedEventArgs e) => PlaceChoiceIndicator((Grid)sender, false);

    private void Choices_SizeChanged(object sender, SizeChangedEventArgs e) => PlaceChoiceIndicator((Grid)sender, false);

    private void ChoiceIndicator_Checked(object sender, RoutedEventArgs e) => PlaceChoiceIndicator((Grid)sender, true);

    private void PlaceChoiceIndicator(Grid choices, bool animate)
    {
        var indicator = choices == LayoutChoices ? LayoutIndicator : ThemeIndicator;
        var track = choices == LayoutChoices ? LayoutIndicatorTrack : ThemeIndicatorTrack;
        if (indicator == null || track == null || choices.Children.OfType<RadioButton>()
                .FirstOrDefault(button => button.IsChecked == true) is not { ActualWidth: > 0 } selected)
            return;

        var motion = ControlMotion();
        bool travel = animate && choices.IsLoaded && motion.UseDecorativeEffects && indicator.Width > 0;
        var offset = EnsureTransform<TranslateTransform>(indicator);
        double left = selected.TranslatePoint(new Point(), track).X;
        GlassControlMotion.Animate(offset, TranslateTransform.XProperty, left, motion.StandardDuration, travel);
        indicator.Width = selected.ActualWidth;
    }

    private void Switch_StateChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox check || !check.IsLoaded || !ReferenceEquals(e.OriginalSource, check) ||
            check.Template?.FindName("SwitchKnob", check) is not FrameworkElement knob ||
            check.Template.FindName("SwitchOnTrack", check) is not FrameworkElement track)
            return;

        var motion = ControlMotion();
        bool animate = e.RoutedEvent != LoadedEvent && check.IsVisible && motion.UseTransitions;
        bool enabled = check.IsChecked == true;
        var offset = EnsureTransform<TranslateTransform>(knob);
        GlassControlMotion.Animate(offset, TranslateTransform.XProperty, enabled ? 16 : 0,
            motion.StandardDuration, animate && motion.UseDecorativeEffects);
        GlassControlMotion.Animate(track, OpacityProperty, enabled ? 1 : 0, motion.FastDuration, animate);
    }

    private void Select_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is ComboBox combo)
            SetChevron(combo, combo.IsDropDownOpen, false);
    }

    private void Select_DropDownChanged(object? sender, EventArgs e)
    {
        if (sender is not ComboBox combo) return;
        SetChevron(combo, combo.IsDropDownOpen, true);
        if (!combo.IsDropDownOpen || combo.Template?.FindName("PART_Popup", combo) is not Popup { Child: FrameworkElement body })
            return;

        var motion = ControlMotion();
        var offset = EnsureTransform<TranslateTransform>(body);
        GlassControlMotion.Animate(offset, TranslateTransform.YProperty, motion.UseDecorativeEffects ? -4 : 0, TimeSpan.Zero, false);
        GlassControlMotion.Animate(body, OpacityProperty, motion.UseTransitions ? 0.64 : 1, TimeSpan.Zero, false);
        GlassControlMotion.Animate(offset, TranslateTransform.YProperty, 0, motion.StandardDuration, motion.UseDecorativeEffects);
        GlassControlMotion.Animate(body, OpacityProperty, 1, motion.FastDuration, motion.UseTransitions);
    }

    private static void SetChevron(Control control, bool open, bool animate)
    {
        if (control.Template?.FindName("Chevron", control) is not FrameworkElement chevron) return;

        var motion = ControlMotion();
        var rotate = EnsureTransform<RotateTransform>(chevron);
        GlassControlMotion.Animate(rotate, RotateTransform.AngleProperty, open ? 180 : 0, motion.StandardDuration,
            animate && control.IsLoaded && motion.UseDecorativeEffects);
    }

    private void Disclosure_StateChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not Expander expander || !ReferenceEquals(e.OriginalSource, expander) ||
            expander.Template?.FindName("ExpandViewport", expander) is not Border viewport ||
            viewport.Child is not ContentPresenter content) return;

        var motion = ControlMotion();
        bool opening = expander.IsExpanded;
        bool animate = expander.IsLoaded && expander.IsVisible && e.RoutedEvent != LoadedEvent;
        if (expander.Template.FindName("HeaderSite", expander) is ToggleButton header)
        {
            SetChevron(header, opening, animate);
            if (!opening && viewport.IsKeyboardFocusWithin) header.Focus();
        }

        if (double.IsNaN(viewport.Height)) viewport.Height = viewport.ActualHeight;
        viewport.Visibility = Visibility.Visible;
        viewport.IsEnabled = opening;
        double targetHeight = 0;
        if (opening)
        {
            content.Measure(new Size(Math.Max(1, expander.ActualWidth), double.PositiveInfinity));
            targetHeight = content.DesiredSize.Height;
        }

        GlassControlMotion.Animate(viewport, HeightProperty, targetHeight, motion.StandardDuration,
            animate && motion.UseDecorativeEffects, completed: () =>
            {
                if (opening) viewport.Height = double.NaN;
                else viewport.Visibility = Visibility.Collapsed;
            });
    }

    private static T EnsureTransform<T>(FrameworkElement element) where T : Transform, new()
    {
        if (element.RenderTransform is T existing && !existing.IsFrozen) return existing;
        var transform = new T();
        element.RenderTransform = transform;
        return transform;
    }

    private void SliderRail_Drag(object sender, RoutedEventArgs e)
    {
        if (sender is not Thumb { TemplatedParent: Slider slider } ||
            slider.Template.FindName("PART_Track", slider) is not Track { Thumb: { } handle } track) return;
        double span = track.ActualWidth - handle.ActualWidth;
        if (span <= 0) return;
        slider.Focus();
        double fraction = Math.Clamp((Mouse.GetPosition(track).X - handle.ActualWidth / 2) / span, 0, 1);
        if (slider.IsDirectionReversed) fraction = 1 - fraction;
        double value = slider.Minimum + fraction * (slider.Maximum - slider.Minimum);
        if (slider.IsSnapToTickEnabled && slider.TickFrequency > 0)
            value = slider.Minimum + Math.Round((value - slider.Minimum) / slider.TickFrequency) * slider.TickFrequency;
        slider.SetCurrentValue(RangeBase.ValueProperty, Math.Clamp(value, slider.Minimum, slider.Maximum));
        e.Handled = true;
    }
}
