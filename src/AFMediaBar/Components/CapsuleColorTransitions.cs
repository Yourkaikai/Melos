using System.Windows.Media;
using System.Windows.Media.Animation;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Components;

/// <summary>Retargets a group of capsule tints from the colour currently on screen along a perceptual OKLCH arc.</summary>
internal sealed class CapsuleColorTransitions
{
    private readonly Dictionary<Animatable, (Color Destination, ColorAnimationBase? Clock)> _colors = new();

    internal void Set(Animatable? tint, Color destination, bool animate, TimeSpan? duration = null, IEasingFunction? easing = null)
    {
        if (tint is null) return;
        var property = tint is GradientStop ? GradientStop.ColorProperty : SolidColorBrush.ColorProperty;
        bool initialized = _colors.TryGetValue(tint, out var previous);
        if (initialized && previous.Destination == destination)
        {
            if (!animate && previous.Clock is not null) Finish(tint);
            return;
        }
        var current = (Color)tint.GetValue(property);
        tint.BeginAnimation(property, null);
        if (!animate || !initialized || current == destination)
        {
            _colors[tint] = (destination, null);
            tint.SetValue(property, destination);
            return;
        }

        tint.SetValue(property, current);
        var fadeDuration = duration ?? TimeSpan.FromMilliseconds(460);
        ColorAnimationBase fade = easing is not null
            ? DisplayRefreshRatePolicy.AtCurrentRate(new ColorAnimation(current, destination, fadeDuration) { EasingFunction = easing })
            : PerceptualColorAnimation.CreateTimeline(current, destination, fadeDuration, easeInOut: true, FillBehavior.HoldEnd);
        _colors[tint] = (destination, fade);
        fade.Completed += (_, _) =>
        {
            if (_colors.TryGetValue(tint, out var state) && ReferenceEquals(state.Clock, fade)) Finish(tint);
        };
        tint.BeginAnimation(property, fade);
    }

    internal void Finish(Animatable tint)
    {
        if (!_colors.TryGetValue(tint, out var state) || state.Clock is null) return;
        var property = tint is GradientStop ? GradientStop.ColorProperty : SolidColorBrush.ColorProperty;
        _colors[tint] = (state.Destination, null);
        tint.BeginAnimation(property, null);
        tint.SetValue(property, state.Destination);
    }

    internal void FinishAll()
    {
        foreach (var tint in _colors.Keys) Finish(tint);
    }
}
