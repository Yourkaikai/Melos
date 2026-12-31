using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Views.Windows;

/// <summary>系统面板遮挡期间的只读投影。 / A live, input-transparent view of the existing capsule.</summary>
internal sealed class ShellCapsulePreview : IDisposable
{
    private const int ToolWindow = 0x80;
    private const int Layered = 0x80000;
    private const int Passive = WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | ToolWindow;
    private readonly VisualBrush _brush = new()
    {
        AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Uniform
    };
    private readonly DrawingVisual _drawing = new();
    private HwndSource? _host;
    private TrayIconBounds _bounds;
    private Color? _backing;

    internal nint Handle => _host?.Handle ?? 0;
    internal TrayIconBounds? VisibleBounds
    {
        get
        {
            var hwnd = Handle;
            return DisplayMonitorService.IsVisibleOnDesktop(hwnd) && GetWindowRect(hwnd, out var actual) &&
                ShellMenuScene.Bounds(actual) == _bounds ? _bounds : null;
        }
    }

    // A distinct desktop popup avoids moving the dock, reparenting into the shell or
    // changing the source's layout, window region, input queue or activation policy.
    internal bool Show(Visual source, Rect crop, TrayIconBounds target, Color? backing)
    {
        int width = target.Right - target.Left, height = target.Bottom - target.Top;
        if (width <= 0 || height <= 0 || !(crop.Width > 0 && crop.Height > 0)) return false;
        // An absolute VisualBrush viewbox includes the visual's offset in its parent.
        // The docked control seldom starts at (0, 0), especially on right-aligned trays.
        if (VisualTreeHelper.GetParent(source) is Visual parent)
            crop = source.TransformToAncestor(parent).TransformBounds(crop);
        if (crop.IsEmpty || !(crop.Width > 0 && crop.Height > 0)) return false;
        if (_host is null || _host.IsDisposed)
        {
            _bounds = default;
            _host = new HwndSource(new HwndSourceParameters("Melos.MenuPreview", width, height)
            {
                WindowStyle = WS_POPUP, ExtendedWindowStyle = Passive,
                PositionX = target.Left, PositionY = target.Top,
                UsesPerPixelOpacity = true, TreatAsInputRoot = false, AcquireHwndFocusInMenuMode = false
            });
            _host.CompositionTarget.BackgroundColor = Colors.Transparent;
            _host.RootVisual = _drawing;
        }
        nint hwnd = _host.Handle;
        if (hwnd == 0 || (GetWindowLong(hwnd, GWL_EXSTYLE) & (Passive | Layered)) != (Passive | Layered))
            return false;

        bool move = _bounds != target;
        if (move || _brush.Visual != source || _brush.Viewbox != crop || _backing != backing)
        {
            _brush.Visual = source;
            _brush.Viewbox = crop;
            var size = _host.CompositionTarget.TransformFromDevice.Transform(new Vector(width, height));
            var frame = new Rect(0, 0, size.X, size.Y);
            using var context = _drawing.RenderOpen();
            if (backing is { } color)
            {
                // Text-only capsules need a local contrast surface over arbitrary application pixels.
                var fill = new SolidColorBrush(color);
                fill.Freeze();
                double radius = Math.Min(size.X, size.Y) / 2;
                context.DrawRoundedRectangle(fill, null, frame, radius, radius);
            }
            context.DrawRectangle(_brush, null, frame);
            _backing = backing;
        }
        if ((move || !IsWindowVisible(hwnd)) &&
            !SetWindowPos(hwnd, -1, target.Left, target.Top, width, height,
                SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_NOSENDCHANGING))
            return false;
        _bounds = target;
        return VisibleBounds == target;
    }

    public void Dispose()
    {
        _brush.Visual = null;
        var host = _host;
        _host = null;
        _bounds = default;
        if (host == null || host.IsDisposed) return;
        try { host.RootVisual = null; }
        finally { host.Dispose(); }
    }
}
