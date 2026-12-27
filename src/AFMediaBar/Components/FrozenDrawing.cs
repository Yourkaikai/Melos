using System.Windows;

namespace AFMediaBar.Components;

internal static class FrozenDrawing
{
    internal static T Value<T>(T item) where T : Freezable
    {
        if (item is System.Windows.Media.Pen pen && pen.Brush is { IsFrozen: false }) return item;
        if (item.CanFreeze) item.Freeze();
        return item;
    }
}
