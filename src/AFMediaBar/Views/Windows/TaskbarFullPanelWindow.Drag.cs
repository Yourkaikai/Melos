using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarFullPanelWindow
{
    private bool _isDraggingPanel;
    private bool _isReapplyingCustomPlacement;
    private bool _hasCustomPanelPlacement;
    private int _customPanelCardLeft;
    private int _customPanelCardTop;

    private void PanelRoot_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left ||
            !FullPanelDragPolicy.CanStartDrag(IsVisible, IsPanelPinned, _isClosing, _isResizing, _isSpringResetting, _gpuResizeActive))
            return;
        if (IsInteractivePanelDragSource(e.OriginalSource as DependencyObject, PanelRoot, PanelResizeHandlesOverlay))
            return;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out var before))
            return;

        bool shouldReapplyCustomPlacement = false;
        e.Handled = true;
        _isDraggingPanel = true;
        try
        {
            DragMove();
            if (NativeMethods.GetWindowRect(hwnd, out var after) &&
                (after.Left != before.Left || after.Top != before.Top))
            {
                CaptureCustomPanelCardOrigin(hwnd);
                if (IsPanelPinned)
                {
                    EnterCustomPanelPlacement();
                    shouldReapplyCustomPlacement = true;
                }
            }
        }
        catch (InvalidOperationException)
        {
            // The button can be released before WPF enters the modal move loop.
        }
        finally
        {
            _isDraggingPanel = false;
        }

        // Normalize layout once the drag is over: the card may have landed on a different
        // monitor, DPI, or even beyond every work area.
        if (shouldReapplyCustomPlacement)
            ReapplyCustomPanelPlacement();
    }

    internal static bool IsInteractivePanelDragSource(DependencyObject? source, DependencyObject? panelRoot, DependencyObject? resizeOverlay)
    {
        for (var current = source; current is not null && !ReferenceEquals(current, panelRoot); current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, resizeOverlay))
                return true;
            if (current is ButtonBase or Slider or Thumb or TextBoxBase or Selector or ScrollBar or ScrollViewer)
                return true;
        }
        return false;
    }

    private void EnterCustomPanelPlacement()
    {
        _hasCustomPanelPlacement = true;
        // The resize envelope is anchored to the taskbar, so resize grips are only meaningful while anchored.
        if (PanelResizeHandlesOverlay is not null)
            PanelResizeHandlesOverlay.Visibility = Visibility.Collapsed;
    }

    private void ClearPanelCustomPlacement(bool reposition)
    {
        bool hadCustomPlacement = _hasCustomPanelPlacement;
        _hasCustomPanelPlacement = false;
        if (PanelResizeHandlesOverlay is not null)
            PanelResizeHandlesOverlay.Visibility = Visibility.Visible;
        if (reposition)
            InvalidateFixedPanelEnvelopeCache();
        if (reposition && hadCustomPlacement && IsVisible && !_isClosing && !_gpuResizeActive && !_isResizing && !_isSpringResetting &&
            _anchor is { } anchor && _targetMonitorDeviceId is { } monitor)
            PositionNear(anchor, monitor);
    }

    private void CaptureCustomPanelCardOrigin(IntPtr hwnd)
    {
        if (HeroDeck is not null && PresentationSource.FromVisual(this) is not null)
        {
            var topLeft = HeroDeck.PointToScreen(new Point(0, 0));
            if (double.IsFinite(topLeft.X) && double.IsFinite(topLeft.Y))
            {
                _customPanelCardLeft = (int)Math.Round(topLeft.X);
                _customPanelCardTop = (int)Math.Round(topLeft.Y);
                return;
            }
        }
        if (NativeMethods.GetWindowRect(hwnd, out var rect))
        {
            _customPanelCardLeft = rect.Left;
            _customPanelCardTop = rect.Top;
        }
    }

    private void ReapplyCustomPanelPlacement()
    {
        if (!IsVisible || _isClosing || _gpuResizeActive || _isDraggingPanel || _isReapplyingCustomPlacement ||
            HeroDeck is null || PresentationSource.FromVisual(this) is null)
            return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        _isReapplyingCustomPlacement = true;
        try
        {
            // The fixed resize envelope is tied to the taskbar monitor. In custom placement we
            // rebuild it on the monitor that actually holds the card, using that monitor's DPI.
            var cardCenter = HeroDeck.PointToScreen(new Point(HeroDeck.ActualWidth / 2.0, HeroDeck.ActualHeight / 2.0));
            var monitor = MonitorUtil.GetMonitorAt(new NativeMethods.POINT
            {
                X = (int)Math.Round(cardCenter.X),
                Y = (int)Math.Round(cardCenter.Y)
            });
            var work = monitor.workArea;
            if (work.Width <= 0 || work.Height <= 0)
                return;

            double scaleX = Math.Max(1d / 96d, (monitor.dpiX > 0 ? monitor.dpiX : 96) / 96d);
            double scaleY = Math.Max(1d / 96d, (monitor.dpiY > 0 ? monitor.dpiY : 96) / 96d);
            var available = new Size(work.Width / scaleX, work.Height / scaleY);
            if (_panelWorkArea != available)
            {
                _panelWorkArea = available;
                ApplyPanelDensity();
                UpdateLayout();
            }

            // A synthetic anchor just below the work area gives the full work area as the fit
            // budget, unlike the real taskbar anchor which reserves space for the docked capsule.
            var syntheticAnchor = new Rect(
                work.Left + work.Width / 2.0,
                work.Bottom + FullPanelResizePolicy.PanelGap * scaleY,
                Math.Max(1.0, scaleX),
                Math.Max(1.0, scaleY));
            if (!TrySyncFixedPanelEnvelope(syntheticAnchor, work, scaleX, scaleY, TaskbarEdge.Bottom))
                return;

            // Measure the card after layout instead of reconstructing the transform chain.
            var cardTopLeft = HeroDeck.PointToScreen(new Point(0, 0));
            var cardBottomRight = HeroDeck.PointToScreen(new Point(HeroDeck.ActualWidth, HeroDeck.ActualHeight));
            int cardPhysicalWidth = Math.Max(1, (int)Math.Ceiling(cardBottomRight.X - cardTopLeft.X));
            int cardPhysicalHeight = Math.Max(1, (int)Math.Ceiling(cardBottomRight.Y - cardTopLeft.Y));
            var workAreas = MonitorUtil.GetMonitors().Select(item => item.workArea).ToArray();
            var visibleCard = FullPanelDragPolicy.EnsureVisible(
                new Rect(_customPanelCardLeft, _customPanelCardTop, cardPhysicalWidth, cardPhysicalHeight),
                work,
                workAreas);
            _customPanelCardLeft = (int)Math.Round(visibleCard.Left);
            _customPanelCardTop = (int)Math.Round(visibleCard.Top);

            if (!NativeMethods.GetWindowRect(hwnd, out var envelopeRect))
                return;
            int cardOffsetX = (int)Math.Round(cardTopLeft.X) - envelopeRect.Left;
            int cardOffsetY = (int)Math.Round(cardTopLeft.Y) - envelopeRect.Top;
            NativeMethods.SetWindowPos(hwnd, 0,
                _customPanelCardLeft - cardOffsetX,
                _customPanelCardTop - cardOffsetY,
                0, 0,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSIZE);
        }
        finally
        {
            _isReapplyingCustomPlacement = false;
        }
    }
}

internal static class FullPanelDragPolicy
{
    internal static bool CanStartDrag(
        bool isVisible,
        bool isPinned,
        bool isClosing,
        bool isResizing,
        bool isSpringResetting,
        bool isGpuResizeActive) =>
        isVisible && isPinned && !isClosing && !isResizing && !isSpringResetting && !isGpuResizeActive;

    /// <summary>
    /// 自定义位置的卡片只要还与任一显示器工作区相交就保持原位；若完全移出所有屏幕，则收回到目标显示器工作区内。
    /// A custom-placed card stays put while it intersects any monitor work area; if it no longer touches any display, it is recovered into the target work area.
    /// </summary>
    internal static Rect EnsureVisible(Rect card, Rect targetWorkArea, IReadOnlyList<Rect> allWorkAreas)
    {
        if (card.Width <= 0 || card.Height <= 0 || targetWorkArea.Width <= 0 || targetWorkArea.Height <= 0)
            return card;

        for (int index = 0; index < allWorkAreas.Count; index++)
        {
            var area = allWorkAreas[index];
            if (area.Width > 0 && area.Height > 0 &&
                card.Left < area.Right && card.Right > area.Left &&
                card.Top < area.Bottom && card.Bottom > area.Top)
                return card;
        }

        double left = Math.Clamp(card.Left, targetWorkArea.Left, Math.Max(targetWorkArea.Left, targetWorkArea.Right - card.Width));
        double top = Math.Clamp(card.Top, targetWorkArea.Top, Math.Max(targetWorkArea.Top, targetWorkArea.Bottom - card.Height));
        return new Rect(left, top, card.Width, card.Height);
    }
}
