using System.Windows.Media;
using AFMediaBar.Classes.Services;
using AFMediaBar.Components;

namespace AFMediaBar.Views.Windows;

internal static class FlyoutMotion
{
    internal static void PrepareEntrance(UIElement surface, ScaleTransform scale, MotionProfile motion)
    {
        var initialScale = motion.UseDecorativeEffects ? 0.98 : 1;
        GlassControlMotion.Animate(scale, ScaleTransform.ScaleXProperty, initialScale, TimeSpan.Zero, false);
        GlassControlMotion.Animate(scale, ScaleTransform.ScaleYProperty, initialScale, TimeSpan.Zero, false);
        GlassControlMotion.Animate(surface, UIElement.OpacityProperty, motion.UseTransitions ? 0 : 1, TimeSpan.Zero, false);
    }

    internal static void SetOpen(UIElement surface, ScaleTransform scale, MotionProfile motion, bool open, Action? completed = null)
    {
        var duration = open ? motion.PanelDuration : motion.ExitDuration;
        var targetScale = !open && motion.UseDecorativeEffects ? 0.985 : 1;
        GlassControlMotion.Animate(scale, ScaleTransform.ScaleXProperty, targetScale, duration, motion.UseDecorativeEffects);
        GlassControlMotion.Animate(scale, ScaleTransform.ScaleYProperty, targetScale, duration, motion.UseDecorativeEffects);
        GlassControlMotion.Animate(surface, UIElement.OpacityProperty, open ? 1 : 0, duration, motion.UseTransitions, completed: completed);
    }
}
