using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AFMediaBar.Classes.Models.Layout;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    private const double ResizeExpressionReferenceSpeed = 360;
    private const double ResizeExpressionTravel = 2.65;

    // Only targets that can move under the pointer need a size hold. Use the actual input hit
    // so clipped, collapsed, or covered surfaces do not take ownership of the pointer.
    internal bool IsTaskbarResizeTarget(Point point)
    {
        if (GetTaskbarHitVisual(point) is not { } hit) return false;

        return IsWithinTaskbarSurface(hit, TaskbarMediaControlsHoverSurface) ||
            IsWithinTaskbarSurface(hit, TaskbarSpectrumHoverSurface) ||
            IsWithinTaskbarSurface(hit, TaskbarPerformanceHoverSurface) ||
            IsWithinTaskbarSurface(hit, TaskbarOutputDeviceHoverSurface) ||
            IsWithinTaskbarSurface(hit, TaskbarVolumeHoverSurface) ||
            IsWithinTaskbarSurface(hit, HoverRevealHost) ||
            IsWithinTaskbarSurface(hit, TaskbarDirectFullPanelHandle);
    }

    internal bool IsTaskbarReadingTarget(Point point) =>
        GetTaskbarHitVisual(point) is { } hit &&
        (IsWithinTaskbarSurface(hit, SongImageBorder) || IsWithinTaskbarSurface(hit, SongInfoStackPanel));

    private Visual? GetTaskbarHitVisual(Point point)
    {
        var hit = InputHitTest(point) as DependencyObject;
        while (hit is ContentElement content)
            hit = ContentOperations.GetParent(content) ?? (content as FrameworkContentElement)?.Parent;

        return hit as Visual;
    }

    private static bool IsWithinTaskbarSurface(Visual hit, FrameworkElement target) =>
        ReferenceEquals(hit, target) || target.IsAncestorOf(hit);

    /// <summary>Applies the host spring's signed primary-axis speed in DIP per second.</summary>
    internal void ApplyResizeExpression(double velocity)
    {
        if (velocity == 0 || !double.IsFinite(velocity) || _currentMode != WindowMode.Taskbar ||
            !SongImageBorder.IsVisible || IsAdvancePruned || !CurrentMotion.UseContinuousMotion)
        {
            SongImageResizeOffset.X = SongImageResizeOffset.Y = SongImageResizeTilt.Angle = 0;
            SongImageResizeScale.ScaleX = SongImageResizeScale.ScaleY = 1;
            return;
        }

        var border = MainBorder.BorderThickness;
        double length = _isVertical ? MainBorder.Height - border.Top - border.Bottom
            : MainBorder.Width - border.Left - border.Right;
        double origin = _isVertical ? Canvas.GetTop(SongImageBorder) : Canvas.GetLeft(SongImageBorder);
        double size = _isVertical ? SongImageBorder.Height : SongImageBorder.Width;
        // A disc at either end leans into the space opening beside it; a closing shell reverses the lean.
        double response = Math.Tanh(velocity / ResizeExpressionReferenceSpeed);
        double direction = origin + size / 2 > length / 2 + 0.5 ? -response : response;
        double shift = ResizeExpressionTravel * direction;
        double amount = Math.Abs(response);
        double primaryScale = 1 - 0.036 * amount;
        double crossScale = 1 + 0.034 * amount;

        SongImageResizeOffset.X = _isVertical ? 0 : shift;
        SongImageResizeOffset.Y = _isVertical ? shift : 0;
        SongImageResizeScale.ScaleX = _isVertical ? crossScale : primaryScale;
        SongImageResizeScale.ScaleY = _isVertical ? primaryScale : crossScale;
        SongImageResizeTilt.Angle = 5.5 * direction;
    }
}
