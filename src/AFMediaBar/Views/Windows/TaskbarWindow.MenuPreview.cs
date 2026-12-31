using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Components;
using static AFMediaBar.Classes.Interop.NativeMethods;
using Dock = AFMediaBar.Classes.Services.TaskbarDockService.DockBinding;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarWindow
{
    private ShellCapsulePreview? _menuPreview;
    private long _nextMenuCheck;
    private DispatcherTimer? _menuRetry;
    private bool _reportedMenu;
    private (uint Band, ShellHit Hit, MenuResult Result)? _menuObservation;
    private bool _updatingMenuPreview;

    private enum MenuResult { Shown, Original, NoSpace, Unavailable, Hidden }

    private void DismissMenuPreview()
    {
        CancelMenuRetry();
        var preview = _menuPreview;
        _menuPreview = null;
        preview?.Dispose();
    }

    private void CancelMenuRetry()
    {
        if (_menuRetry is not { } retry) return;
        _menuRetry = null;
        retry.Stop();
        retry.Tick -= ResumeMenuCheck;
    }

    private void ResumeMenuCheck(object? sender, EventArgs e)
    {
        if (sender != _menuRetry) return;
        CancelMenuRetry();
        _nextMenuCheck = 0;
        if (_independentDock is { } dock && CanPreviewMenu(dock))
            QueueDockOrderRepair(dock);
    }

    private void ResetMenuPreview()
    {
        if (_menuObservation.HasValue) ReportMenuObservation();
        _nextMenuCheck = 0;
        _reportedMenu = false;
        DismissMenuPreview();
    }

    private void ResetShellWatch()
    {
        _shellBand.Reset();
        ResetMenuPreview();
    }

    // BUG-1451. Only from dispatched dock checks, never from a WinEvent hook or an animation tick.
    private void CheckMenuPreview(Dock dock, bool entered)
    {
        if (_updatingMenuPreview) return;
        if (entered) ResetMenuPreview();
        if (!CanPreviewMenu(dock))
        {
            DismissMenuPreview();
            return;
        }
        long now = Environment.TickCount64;
        if (now < _nextMenuCheck)
        {
            // Start -> Search can replace the panel without ever lowering the tray.
            // Preserve one last signal even after the short reorder burst ends.
            if (_menuRetry == null)
            {
                _menuRetry = new DispatcherTimer(DispatcherPriority.Input, Dispatcher)
                    { Interval = TimeSpan.FromMilliseconds(_nextMenuCheck - now) };
                _menuRetry.Tick += ResumeMenuCheck;
                _menuRetry.Start();
            }
            return;
        }
        CancelMenuRetry();
        _updatingMenuPreview = true;
        MenuResult result = MenuResult.Unavailable;
        var hit = ShellHit.Unknown;
        try
        {
            hit = ReadShellHit(dock);
            result = TryPresentMenuPreview(dock, hit);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException or COMException)
        {
            // A disappearing monitor or closing shell must never abort the dock's normal recovery.
        }
        finally
        {
            if (result != MenuResult.Shown) DismissMenuPreview();
            _updatingMenuPreview = false;
        }

        // Foreground and elevation events can precede the actual occlusion.
        // Keep the latest sample until the preview appears, we settle or the menu closes.
        if (!_shellBand.Holds(dock)) return;
        // Don't rate-limit the first loss of hit testing. Reuse the bounded render
        // burst while the original is still visible, then throttle the geometry scan.
        _nextMenuCheck = now + (result switch
        {
            MenuResult.Original => 0,
            MenuResult.Shown => 80,
            _ => 30
        });
        if (_reportedMenu) return;
        _menuObservation = (TaskbarDockService.ObservedBand(dock.Tray), hit, result);
        if (result == MenuResult.Shown || now - _enteredShellAt >= 1000) ReportMenuObservation();
    }

    private void ReportMenuObservation()
    {
        if (_menuObservation is not { } sample) return;
        _menuObservation = null;
        _reportedMenu = true;
        AppLogService.Current?.Info("Taskbar",
            $"Dock menu: band={sample.Band} hit={sample.Hit} preview={sample.Result}");
    }

    private bool CanPreviewMenu(Dock dock) =>
        _independentDock == dock && _shellBand.Holds(dock) && !HostUnavailable && !_isDragging &&
        !IsBackgroundPruned && !_fullscreenCoversTaskbar && !IsTaskbarPresentationSuspended &&
        IsVisible && MediaControl.IsVisible && CanPresentCapsule && !_hostActions.IsEnvironmentRecovering &&
        _lastAppliedPaintRegion is { HasRect: true } region && region.WindowHandle == dock.Child &&
        dock.IsCurrent && IsWindowVisible(dock.Tray) && IsWindowVisible(dock.Child);

    private MenuResult TryPresentMenuPreview(Dock dock, ShellHit hit)
    {
        if (hit == ShellHit.Capsule) return MenuResult.Original;
        if (!TryGetConfirmedTaskbarViewport(out var viewport) || _lastAppliedPaintRegion is not { } region ||
            !DisplayMonitorService.IsVisibleOnDesktop(dock.Child) || !DisplayMonitorService.IsVisibleOnDesktop(dock.Tray) ||
            !GetWindowRect(dock.Child, out var host) || !IsChildRectAlignedWithTaskbar(host, viewport.ClientOnScreen) ||
            !GetWindowRect(dock.Tray, out var tray) || !_taskbarMotionState.LastRect.Equals(tray) ||
            !(viewport.DpiScale > 0) || Math.Abs(GetDpiForWindow(dock.Child) - 96 * viewport.DpiScale) > 1)
            return MenuResult.Unavailable;

        var body = TaskBarMediaControl.GetScreenBounds(MediaControl);
        var approved = new TrayIconBounds(host.Left + region.Left, host.Top + region.Top,
            host.Left + region.Right, host.Top + region.Bottom);
        if (!TryMenuCrop(body, approved, MediaControl.RenderSize, out var painted, out var crop))
            return MenuResult.Unavailable;

        // Transparent text can yield Unknown even over an ordinary desktop. Require
        // the actual taskbar underneath it as well as a live system band and menu.
        if (hit == ShellHit.Unknown)
        {
            var center = new POINT { X = painted.Left + (painted.Right - painted.Left) / 2,
                Y = painted.Top + (painted.Bottom - painted.Top) / 2 };
            if (GetAncestor(WindowFromPoint(center), GA_ROOT) != dock.Tray) return MenuResult.Hidden;
        }
        // Some panel hosts extend into the tray. A foreign overlay may never
        // qualify just because an unrelated system panel is open on this monitor.
        nint covering = 0;
        if (hit == ShellHit.Other)
        {
            var anchor = MediaControl.GetQuickLaunchAnchor();
            if (anchor.Right <= anchor.Left || anchor.Bottom <= anchor.Top) anchor = painted;
            var center = new POINT { X = anchor.Left + (anchor.Right - anchor.Left) / 2,
                Y = anchor.Top + (anchor.Bottom - anchor.Top) / 2 };
            covering = GetAncestor(WindowFromPoint(center), GA_ROOT);
            if (covering == 0 || covering == dock.Tray || covering == dock.Child) return MenuResult.Hidden;
        }
        var scene = ShellMenuScene.Read(dock, _menuPreview?.Handle ?? 0, covering);
        if (scene == null) return MenuResult.Hidden;
        int gap = (int)Math.Ceiling(5 * viewport.DpiScale);
        if (!scene.HasMenu)
        {
            // A confirmed tray can keep covering the dock after the menu closes.
            // Bridge this interval without moving or creating any window.
            return _menuPreview?.VisibleBounds is { } last && scene.CanKeep(last, gap) &&
                CanPreviewMenu(dock) && TaskbarDockService.IsTrayElevatedBand(dock.Tray, dock.Child)
                ? MenuResult.Shown : MenuResult.Hidden;
        }
        FrameworkElement source = MediaControl;
        var backing = MediaControl.MenuPreviewBacking;
        if (scene.Locate(ShellMenuScene.Bounds(tray), painted, CurrentTaskbarEdge, gap) is not { } target)
        {
            // A compact screen can leave two narrow strips around Start. In that case
            // keep the actual artwork, never a clipped row of transport buttons.
            source = MediaControl.SongImageBorder;
            var cover = MediaControl.GetQuickLaunchAnchor();
            if (!source.IsVisible || !TryMenuCrop(cover, painted, source.RenderSize, out var icon, out crop) ||
                icon != cover || scene.Locate(ShellMenuScene.Bounds(tray), icon, CurrentTaskbarEdge, gap) is not { } small)
                return MenuResult.NoSpace;
            target = small;
            backing = null;
        }

        // Do not show stale content if the taskbar returned or changed while measuring.
        if (!CanPreviewMenu(dock) || !TaskbarDockService.IsTrayElevatedBand(dock.Tray, dock.Child) ||
            !GetWindowRect(dock.Tray, out var current) || !current.Equals(tray))
            return MenuResult.Hidden;
        var preview = _menuPreview ??= new ShellCapsulePreview();
        return preview.Show(source, crop, target, backing) &&
            _menuPreview == preview && CanPreviewMenu(dock) ? MenuResult.Shown : MenuResult.Unavailable;
    }

    internal static bool TryMenuCrop(TrayIconBounds body, TrayIconBounds allowed, Size size,
        out TrayIconBounds painted, out Rect crop)
    {
        painted = new(Math.Max(body.Left, allowed.Left), Math.Max(body.Top, allowed.Top),
            Math.Min(body.Right, allowed.Right), Math.Min(body.Bottom, allowed.Bottom));
        crop = default;
        if (painted.Right <= painted.Left || painted.Bottom <= painted.Top ||
            !(size.Width > 0 && size.Height > 0) || !double.IsFinite(size.Width) || !double.IsFinite(size.Height))
            return false;
        double x = size.Width / (body.Right - body.Left), y = size.Height / (body.Bottom - body.Top);
        crop = new Rect((painted.Left - body.Left) * x, (painted.Top - body.Top) * y,
            (painted.Right - painted.Left) * x, (painted.Bottom - painted.Top) * y);
        return true;
    }
}
