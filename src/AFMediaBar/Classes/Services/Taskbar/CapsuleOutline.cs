using System.Windows;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services;

internal readonly record struct CapsuleOutline(bool Left, bool Top, bool Right, bool Bottom)
{
    internal const double ArtworkRadius = 4;

    internal CornerRadius Resolve(TaskbarExperienceSettings bar, double width, double height)
    {
        double half = Math.Max(0, Math.Min(width, height) / 2);
        if (bar.Shape == CapsuleShape.Pill) return new(half);
        if (bar.Shape == CapsuleShape.Square) return new(0);
        double r = Math.Clamp(bar.ShapeRadius, 0, half);
        if (bar.Shape != CapsuleShape.Docked) return new(r);
        if (!bar.AutoShapeEdges) return new(0, r, r, 0);
        return new(Left || Top ? 0 : r, Right || Top ? 0 : r,
            Right || Bottom ? 0 : r, Left || Bottom ? 0 : r);
    }
}
