using System.Runtime.InteropServices;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 仅在已显示的原位胶囊内，向原窗口核对可点击位置。始终让点击穿透。
/// Ask the original WPF tree about a hovered pixel without taking input from the shell.
/// </summary>
internal sealed class MenuFrameCursor
{
    internal const int Query = WM_APP + 181, Reply = WM_APP + 182;
    private const int ArrowId = 32512, HandId = 32649;
    private readonly nint _arrow = LoadCursorW(0, ArrowId), _hand = LoadCursorW(0, HandId);
    private readonly Hover _hover = new();
    private nint _changedTray;

    // Relative to the validated physical crop. Zero denotes a miss. The crop's
    // maximum extent is 32768 per axis, even on negative-coordinate monitors.
    internal static int Pixel(RECT crop, POINT p)
    {
        long x = (long)p.X - crop.Left, y = (long)p.Y - crop.Top;
        if (x is < 0 or >= 32768 || y is < 0 or >= 32768 || p.X >= crop.Right || p.Y >= crop.Bottom) return 0;
        return 1 + (int)x + ((int)y << 15);
    }

    // At most one outstanding query. A busy dispatcher cannot stall the tray
    // or leave a hand on a disabled button. A new opening invalidates all replies.
    internal sealed class Hover
    {
        private int _serial, _pending, _point, _approved;
        private long _sent, _expires;

        internal void Clear()
        {
            _pending = _point = _approved = 0;
            _expires = 0;
        }

        internal int Request(int point, long now)
        {
            if (point == 0) { Clear(); return 0; }
            if (_pending != 0 && now - _sent < 100) return 0;
            if (_point == point && now - _sent < 48) return 0;
            _point = point;
            _sent = now;
            _serial = _serial == int.MaxValue ? 1 : _serial + 1;
            return _pending = _serial;
        }

        internal void Accept(nint serial, nint point, long now)
        {
            if (_pending == 0 || _pending != serial) return;
            _pending = 0;
            _approved = point == _point && now - _sent is >= 0 and < 100 ? _point : 0;
            _expires = _sent + 120;
        }

        internal bool Approved(int point, long now) => point > 0 && point == _approved && now < _expires;
    }

    internal void Answer(nint serial, nint pixel) => _hover.Accept(serial, pixel, Environment.TickCount64);

    // BUG-1467. Only the disposable native child shares the taskbar input
    // queue. It remains disabled and transparent, so it never gets WM_SETCURSOR.
    internal void Update(nint window, MenuFrame frame)
    {
        if (_arrow == 0 || _hand == 0 || _arrow == _hand ||
            !TryGetVisibleCursor(out var p, out var shape) || GetCapture() != 0 ||
            (shape != _arrow && shape != _hand) || GetCursor() != shape ||
            Pixel(frame.Paint, p) == 0 || GetAncestor(WindowFromPoint(p), GA_ROOT) != frame.Tray)
        {
            Reset();
            return;
        }

        var now = Environment.TickCount64;
        int pixel = Pixel(frame.Paint, p);
        int serial = _hover.Request(pixel, now);
        if (serial != 0) PostMessageW(frame.Source, Query, window, serial);
        if (!_hover.Approved(pixel, now))
        {
            Restore();
            return;
        }
        if (shape == _arrow && GetCursorPos(out var current) && Pixel(frame.Paint, current) == pixel &&
            GetCursor() == _arrow && SetCursor(_hand) == _arrow) _changedTray = frame.Tray;
    }

    internal void Reset()
    {
        _hover.Clear();
        Restore();
    }

    private void Restore()
    {
        var tray = _changedTray;
        _changedTray = 0;
        // Never override a new owner, capture, text cursor or resizing cursor.
        if (tray != 0 && GetCapture() == 0 && GetCursor() == _hand &&
            TryGetVisibleCursor(out var p, out var shape) && shape == _hand &&
            GetAncestor(WindowFromPoint(p), GA_ROOT) == tray)
            SetCursor(_arrow);
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool PostMessageW(nint window, int message, nint wParam, nint lParam);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint LoadCursorW(nint instance, nint id);
    [DllImport("user32.dll")]
    private static extern nint GetCursor();
    [DllImport("user32.dll")]
    private static extern nint SetCursor(nint cursor);
}
