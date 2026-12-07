using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace AFMediaBar.Views.Windows;

public partial class FullPanelPreferencesWindow
{
    private long _disclosureVersion;
    private static readonly IEasingFunction SmoothOutEase = CreateEase(4.5);
    private static readonly IEasingFunction ChoiceSlideEase = CreateEase(5.0);

    private static IEasingFunction CreateEase(double exponent)
    {
        var ease = new ExponentialEase { Exponent = exponent, EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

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

    private void Choices_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
            PlaceChoiceIndicator((Grid)sender, false);
    }

    private void ChoiceIndicator_Checked(object sender, RoutedEventArgs e) => PlaceChoiceIndicator((Grid)sender, true);

    private void PlaceChoiceIndicator(Grid choices, bool animate)
    {
        var indicator = choices == LayoutChoices
            ? LayoutIndicator
            : choices == LyricLanguageChoices
                ? LyricLanguageIndicator
                : ThemeIndicator;
        var track = choices == LayoutChoices
            ? LayoutIndicatorTrack
            : choices == LyricLanguageChoices
                ? LyricLanguageIndicatorTrack
                : ThemeIndicatorTrack;
        if (indicator == null || track == null) return;

        var selected = choices.Children.OfType<RadioButton>()
            .FirstOrDefault(button => button.IsChecked == true);
        bool usesDualLabelPill = choices == LayoutChoices || choices == LyricLanguageChoices;
        if (selected is not { ActualWidth: > 0 })
        {
            if (usesDualLabelPill)
                SyncLayoutChoiceLabels(choices, null, false);
            return;
        }

        var motion = ControlMotion();
        bool travel = animate && choices.IsLoaded && motion.UseDecorativeEffects && indicator.Width > 0;
        var slideDuration = TimeSpan.FromMilliseconds(usesDualLabelPill ? 150 : 155);
        var offset = EnsureTransform<TranslateTransform>(indicator);
        double left = selected.TranslatePoint(new Point(), track).X;
        GlassControlMotion.Animate(offset, TranslateTransform.XProperty, left, slideDuration, travel, easing: ChoiceSlideEase);
        if (travel && Math.Abs(indicator.Width - selected.ActualWidth) > 0.5)
            GlassControlMotion.Animate(indicator, FrameworkElement.WidthProperty, selected.ActualWidth, slideDuration, true, easing: ChoiceSlideEase);
        else
            GlassControlMotion.Animate(indicator, FrameworkElement.WidthProperty, selected.ActualWidth, TimeSpan.Zero, false);

        if (usesDualLabelPill)
            SyncLayoutChoiceLabels(choices, selected, travel);
    }

    private static void SyncLayoutChoiceLabels(Grid choices, RadioButton? selected, bool animate)
    {
        foreach (var button in choices.Children.OfType<RadioButton>())
        {
            button.ApplyTemplate();
            if (button.Template?.FindName("ActiveLabel", button) is not UIElement active ||
                button.Template.FindName("InactiveLabel", button) is not UIElement inactive)
                continue;

            bool isActive = ReferenceEquals(button, selected);
            var duration = TimeSpan.FromMilliseconds(isActive ? 105 : 75);
            TimeSpan? delay = animate && isActive ? TimeSpan.FromMilliseconds(22) : null;
            GlassControlMotion.Animate(active, UIElement.OpacityProperty, isActive ? 1 : 0, duration, animate, delay, easing: SmoothOutEase);
            GlassControlMotion.Animate(inactive, UIElement.OpacityProperty, isActive ? 0 : 1, duration, animate, delay, easing: SmoothOutEase);
        }
    }

    private void Switch_StateChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox check || !check.IsLoaded || !ReferenceEquals(e.OriginalSource, check) ||
            check.Template?.FindName("SwitchKnob", check) is not FrameworkElement knob ||
            check.Template.FindName("SwitchOnTrack", check) is not FrameworkElement track)
            return;

        var knobOn = check.Template.FindName("SwitchKnobOn", check) as UIElement;
        var motion = ControlMotion();
        bool animate = e.RoutedEvent != LoadedEvent && check.IsVisible && motion.UseTransitions;
        bool enabled = check.IsChecked == true;
        var slideDuration = TimeSpan.FromMilliseconds(155);
        var fadeDuration = TimeSpan.FromMilliseconds(120);
        var offset = EnsureTransform<TranslateTransform>(knob);
        GlassControlMotion.Animate(offset, TranslateTransform.XProperty, enabled ? 16 : 0,
            slideDuration, animate && motion.UseDecorativeEffects, easing: SmoothOutEase);
        GlassControlMotion.Animate(track, OpacityProperty, enabled ? 1 : 0, fadeDuration, animate, easing: SmoothOutEase);
        if (knobOn != null)
            GlassControlMotion.Animate(knobOn, OpacityProperty, enabled ? 1 : 0, fadeDuration, animate, easing: SmoothOutEase);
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
        GlassControlMotion.Animate(body, OpacityProperty, motion.UseTransitions ? 0.72 : 1, TimeSpan.Zero, false);
        GlassControlMotion.Animate(offset, TranslateTransform.YProperty, 0, TimeSpan.FromMilliseconds(150), motion.UseDecorativeEffects, easing: SmoothOutEase);
        GlassControlMotion.Animate(body, OpacityProperty, 1, TimeSpan.FromMilliseconds(115), motion.UseTransitions, easing: SmoothOutEase);
    }

    private static void SetChevron(Control control, bool open, bool animate, TimeSpan? overrideDuration = null)
    {
        if (control.Template?.FindName("Chevron", control) is not FrameworkElement chevron) return;

        var motion = ControlMotion();
        var rotate = EnsureTransform<RotateTransform>(chevron);
        GlassControlMotion.Animate(rotate, RotateTransform.AngleProperty, open ? 180 : 0,
            overrideDuration ?? motion.StandardDuration,
            animate && control.IsLoaded && motion.UseDecorativeEffects,
            easing: SmoothOutEase);
    }

    private void Disclosure_StateChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not Expander expander || !ReferenceEquals(e.OriginalSource, expander) ||
            expander.Template?.FindName("ExpandViewport", expander) is not Border viewport ||
            viewport.Child is not ContentPresenter content) return;

        long version = ++_disclosureVersion;
        var motion = ControlMotion();
        bool opening = expander.IsExpanded;
        bool animate = expander.IsLoaded && expander.IsVisible && e.RoutedEvent != LoadedEvent && motion.UseDecorativeEffects;
        var chevronDuration = TimeSpan.FromMilliseconds(opening ? 210 : 170);

        if (expander.Template.FindName("HeaderSite", expander) is ToggleButton header)
        {
            SetChevron(header, opening, e.RoutedEvent != LoadedEvent && expander.IsLoaded && expander.IsVisible, chevronDuration);
            if (!opening && viewport.IsKeyboardFocusWithin) header.Focus();
        }

        var contentOffset = EnsureTransform<TranslateTransform>(content);
        if (!animate)
        {
            GlassControlMotion.Cancel(viewport, HeightProperty);
            GlassControlMotion.Cancel(content, OpacityProperty);
            GlassControlMotion.Cancel(contentOffset, TranslateTransform.YProperty);
            viewport.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
            viewport.IsEnabled = opening;
            viewport.Height = opening ? double.NaN : 0;
            content.Opacity = opening ? 1 : 0;
            contentOffset.Y = 0;
            return;
        }

        viewport.Visibility = Visibility.Visible;
        viewport.IsEnabled = opening;
        double startViewportHeight = double.IsNaN(viewport.Height) ? viewport.ActualHeight : viewport.Height;

        double maxSheetInner = Math.Max(0, MaxHeight - 20);
        double nonScrollHeight = SheetMotionRoot.ActualHeight > 0 && PreferencesScroll.ActualHeight > 0
            ? Math.Max(0, SheetMotionRoot.ActualHeight - PreferencesScroll.ActualHeight)
            : 78;
        double maxScrollViewport = Math.Max(0, maxSheetInner - nonScrollHeight);
        double baseContentHeight = Math.Max(0, PreferencesScroll.ExtentHeight - startViewportHeight);
        double visibleExpandRoom = Math.Max(0, maxScrollViewport - baseContentHeight);

        double targetViewportHeight = 0;
        double animStartHeight = startViewportHeight;
        if (opening)
        {
            double measureWidth = viewport.ActualWidth > 1 ? viewport.ActualWidth : Math.Max(1, expander.ActualWidth - 2);
            content.Measure(new Size(measureWidth, double.PositiveInfinity));
            double fullContentHeight = content.DesiredSize.Height;
            targetViewportHeight = visibleExpandRoom > 1 ? Math.Min(fullContentHeight, visibleExpandRoom) : fullContentHeight;
        }
        else
        {
            if (PreferencesScroll.VerticalOffset > 0)
                PreferencesScroll.ScrollToTop();
            animStartHeight = visibleExpandRoom > 1 ? Math.Min(startViewportHeight, visibleExpandRoom) : startViewportHeight;
        }

        viewport.Height = animStartHeight;
        if (opening && animStartHeight < 1)
        {
            content.Opacity = 0;
            contentOffset.Y = -6;
        }

        var heightDuration = TimeSpan.FromMilliseconds(opening ? 220 : 180);
        var fadeDuration = TimeSpan.FromMilliseconds(opening ? 160 : 110);
        var glideDuration = TimeSpan.FromMilliseconds(opening ? 210 : 150);

        GlassControlMotion.Animate(content, OpacityProperty, opening ? 1 : 0, fadeDuration, true, easing: SmoothOutEase);
        GlassControlMotion.Animate(contentOffset, TranslateTransform.YProperty, opening ? 0 : -4, glideDuration, true, easing: SmoothOutEase);
        GlassControlMotion.Animate(viewport, HeightProperty, targetViewportHeight, heightDuration, true,
            completed: () =>
            {
                if (version != _disclosureVersion || _closed) return;
                if (opening)
                {
                    viewport.Height = double.NaN;
                    content.Opacity = 1;
                    contentOffset.Y = 0;
                }
                else
                {
                    viewport.Height = 0;
                    viewport.Visibility = Visibility.Collapsed;
                    content.Opacity = 0;
                    contentOffset.Y = 0;
                }
            },
            easing: SmoothOutEase);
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
