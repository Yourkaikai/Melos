using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services;

/// <summary>在物理像素工作区内计算曲目通知位置。 / Calculates track-notification placement in a physical-pixel work area.</summary>
public static class NotificationPlacementCalculator
{
    /// <summary>把 WPF DIP 尺寸转换成目标显示器的物理像素。 / Converts a WPF DIP size to physical pixels for the target display.</summary>
    public static Size ToPhysicalSize(Size dipSize, uint dpiX, uint dpiY)
    {
        var scaleX = (dpiX == 0 ? 96u : dpiX) / 96d;
        var scaleY = (dpiY == 0 ? 96u : dpiY) / 96d;
        var width = double.IsFinite(dipSize.Width) ? Math.Max(0, dipSize.Width) : 0;
        var height = double.IsFinite(dipSize.Height) ? Math.Max(0, dipSize.Height) : 0;
        return new Size(
            Math.Ceiling(width * scaleX),
            Math.Ceiling(height * scaleY));
    }

    internal static bool IsVerticalAnchor(Rect area, Rect anchor) =>
        anchor.Height != anchor.Width ? anchor.Height > anchor.Width :
        Math.Min(Math.Abs(anchor.Right - area.Left), Math.Abs(area.Right - anchor.Left)) <
        Math.Min(Math.Abs(anchor.Bottom - area.Top), Math.Abs(area.Bottom - anchor.Top));

    /// <summary>按预设位置或胶囊的物理坐标计算通知左上角。 / Places the notification at a preset or a physical capsule anchor.</summary>
    public static Point Calculate(
        Rect workArea,
        Size windowSize,
        TrackChangeNotificationPosition position,
        double margin, Rect? capsule = null)
    {
        if (workArea.IsEmpty || workArea.Width <= 0 || workArea.Height <= 0 ||
            !double.IsFinite(workArea.X + workArea.Y + workArea.Width + workArea.Height))
            return new Point(0, 0);

        var width = double.IsFinite(windowSize.Width) ? Math.Max(0, windowSize.Width) : 0;
        var height = double.IsFinite(windowSize.Height) ? Math.Max(0, windowSize.Height) : 0;
        var safeMargin = double.IsFinite(margin) ? Math.Max(0, margin) : 0;
        var minX = workArea.Left + Math.Min(safeMargin, width > workArea.Width ? workArea.Width / 2 : (workArea.Width - width) / 2);
        var maxX = Math.Max(minX, workArea.Right - safeMargin - width);
        var minY = workArea.Top + Math.Min(safeMargin, height > workArea.Height ? workArea.Height / 2 : (workArea.Height - height) / 2);
        var maxY = Math.Max(minY, workArea.Bottom - safeMargin - height);

        if (position == TrackChangeNotificationPosition.Capsule && capsule is { Width: > 0, Height: > 0 } anchor &&
            double.IsFinite(anchor.X + anchor.Y + anchor.Width + anchor.Height))
        {
            double cx = anchor.X + anchor.Width / 2, cy = anchor.Y + anchor.Height / 2;
            bool vertical = IsVerticalAnchor(workArea, anchor);
            double left = !vertical ? cx - width / 2 : cx < workArea.Left + workArea.Width / 2
                ? anchor.Right + safeMargin : anchor.Left - safeMargin - width;
            double top = vertical ? cy - height / 2 : cy < workArea.Top + workArea.Height / 2
                ? anchor.Bottom + safeMargin : anchor.Top - safeMargin - height;
            return new Point(Math.Clamp(left, minX, maxX), Math.Clamp(top, minY, maxY));
        }

        var x = position switch
        {
            TrackChangeNotificationPosition.TopCenter or TrackChangeNotificationPosition.BottomCenter =>
                workArea.Left + (workArea.Width - width) / 2,
            TrackChangeNotificationPosition.TopRight or TrackChangeNotificationPosition.BottomRight => maxX,
            _ => minX
        };
        var y = position is TrackChangeNotificationPosition.TopLeft or
            TrackChangeNotificationPosition.TopCenter or TrackChangeNotificationPosition.TopRight
            ? minY
            : maxY;

        return new Point(Math.Clamp(x, minX, maxX), Math.Clamp(y, minY, maxY));
    }
}
