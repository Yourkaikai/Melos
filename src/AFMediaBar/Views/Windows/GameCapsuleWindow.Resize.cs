using System.Windows.Input;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Resources;

namespace AFMediaBar.Views.Windows;

internal sealed partial class GameCapsuleWindow
{
    private int _preferredWidth, _shownWidth, _resizeEdge;
    private Size _beforeResize;

    private Rect DesktopBounds => _current.workArea.Width > 0 && _current.workArea.Height > 0
        ? _current.workArea : _current.monitorArea;

    private void ShowCapsuleSettings()
    {
        if (Automatic || !_landed || !NativeMethods.GetWindowRect(_handle, out var bounds)) return;
        var anchor = new Point((bounds.Left + bounds.Right) * .5, (bounds.Top + bounds.Bottom) * .5);
        var panel = new FloatingCapsuleSettingsWindow(_back.Background == Dark,
            (width, opacity) => ApplyFloatingAppearance(width, opacity, anchor), ReturnToDock, SelectCorner) { Owner = this };
        _preferences = panel;
        panel.Closed += (_, _) =>
        {
            _preferences = null;
            // Width previews keep the centre fixed. Persist that new free position,
            // but never overwrite an unplugged display's anchor with the fallback.
            var settings = SettingsManager.Current.TaskbarExperience;
            if (settings.FloatingCapsuleEnabled && settings.FloatingCapsuleWidth != _preferredWidth &&
                _desktopAnchor is { X: > 0 and < 1 } saved && saved.DeviceId == _current.deviceId)
                SaveDesktop(_goal, _preferredWidth);
        };
        panel.ShowNextTo(new(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom));
    }

    internal void RefreshFloatingLayout(TaskBarMediaControl dock)
    {
        if (_closed || _returning || _inFlight) return;
        _bar.ApplyFloatingLayout(dock);
        _bar.ApplyPrimaryLength(_shownWidth);
        if (_snapshot is { } snapshot) Update(snapshot, refreshPresentation: true);
        UpdateLayout();
        if (_landed && _dragGrip == null && !_landing && !_animating && _resizeEdge == 0)
            RestoreAnchor(SettingsManager.Current.TaskbarExperience.FloatingCapsulePosition);
    }

    internal void RefreshFloatingAppearance()
    {
        // A reset in the main settings can also restore the detached capsule.
        if (_closed || !_landed || _preferences != null || _route != null || _resizeEdge != 0 || _returning || _inFlight) return;
        var settings = SettingsManager.Current.TaskbarExperience;
        if (_desktopAnchor != settings.FloatingCapsulePosition) RecoverDesktopPosition();
        ApplyFloatingAppearance(settings.FloatingCapsuleWidth, settings.FloatingCapsuleOpacityPercent,
            new(_position.X + ActualWidth * _dpi / 2, _position.Y + ActualHeight * _dpi / 2));
        if (_desktopAnchor != settings.FloatingCapsulePosition)
            RestoreAnchor(settings.FloatingCapsulePosition);
        ShowResizeCursor(false);
    }

    private void ApplyFloatingAppearance(int width, int opacity, Point anchor)
    {
        _back.Opacity = opacity / 100d;
        if (_preferredWidth == width) return;
        _preferredWidth = width;
        ApplyWidth(width);
        if (_desktopAnchor is { X: 0 or 1 } || _desktopAnchor == null || PositionLocked)
        {
            RestoreAnchor(_desktopAnchor);
            return;
        }
        // Preserve the original centre even after a larger preview hit the edge of the monitor.
        Place(new((int)Math.Round(anchor.X - ActualWidth * _dpi / 2),
                  (int)Math.Round(anchor.Y - ActualHeight * _dpi / 2)), DesktopBounds);
    }

    private void ApplyWidth(int requested)
    {
        int width = GameCapsuleGesture.FitWidth(requested, DesktopBounds, _dpi);
        if (_shownWidth == width) return;
        _shownWidth = width;
        // Keep the cover, type and hit targets at their docked sizes. The text slot takes the extra width.
        _bar.ApplyPrimaryLength(width);
        if (IsLoaded) UpdateLayout();
    }

    private int ResizeEdge(Point point)
    {
        if (PositionLocked || !_landed || !_unlocked || _inFlight || _returning || ButtonAt(point) != null) return 0;
        if (point.X <= 12) return -1;
        return point.X >= ActualWidth - 12 ? 1 : 0;
    }

    private void RefreshResizeTooltip(object? sender, EventArgs e) => Dispatcher.InvokeAsync(() =>
    {
        if (!_closed && _back.ToolTip is not null) _back.ToolTip = Translations.Get("FloatingCapsule.Resize");
    });

    private void ShowResizeCursor(bool resize)
    {
        var cursor = PositionLocked ? Cursors.Arrow : resize ? Cursors.SizeWE : Cursors.SizeAll;
        if (Cursor == cursor && (!resize || _back.ToolTip != null)) return;
        Cursor = cursor;
        _back.ToolTip = resize ? Translations.Get("FloatingCapsule.Resize") : null;
    }

    private void BeginResize(int edge, bool reset)
    {
        _resizeEdge = edge;
        _beforeResize = RenderSize;
        _back.ToolTip = null;
        _atPress = null;
        if (reset)
        {
            ResizeTo(TaskbarExperienceSettings.DefaultFloatingCapsuleWidth);
            FinishResize(true, reset: true);
            return;
        }
        _watch.Interval = TimeSpan.FromMilliseconds(16);
        _watch.Start();
    }

    private void TrackResize()
    {
        if (!NativeMethods.GetCursorPos(out var point)) { FinishResize(false); return; }
        int dx = point.X - _start.X;
        if (!_moving && Math.Abs(dx) < 3 * _dpi) return;
        _moving = true;
        ResizeTo((int)Math.Round(_beforeResize.Width + _resizeEdge * dx / _dpi));
    }

    private void ResizeTo(int width)
    {
        ApplyWidth(width);
        var next = GameCapsuleGesture.ResizeOrigin(_origin, _beforeResize, RenderSize, _resizeEdge, DesktopBounds, _dpi);
        _goal = next;
        if (next != _position) MoveTo(next);
    }

    private void FinishResize(bool commit, bool reset = false)
    {
        _resizeEdge = 0;
        _watch.Stop();
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (_closed) return;
        ShowResizeCursor(false);
        if (!commit)
        {
            ApplyWidth(_preferredWidth);
            _goal = _origin;
            MoveTo(_origin);
            ConfirmPosition(_origin);
            return;
        }
        ConfirmPosition(_goal);
        if (!reset && !_moving) return;
        int width = reset ? TaskbarExperienceSettings.DefaultFloatingCapsuleWidth : _shownWidth;
        if (_preferredWidth == width) return;
        _preferredWidth = width;
        SaveDesktop(_goal, width);
    }
}
