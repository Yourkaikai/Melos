using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 原位只读显示进程。空闲时不持有画面，等待管道和窗口消息，不启动 WPF。
/// A passive display process. Sleeps without a frame until a pipe request or a native message arrives.
/// </summary>
internal static class MenuFrameHost
{
    private const int Pipe = 3;
    private const uint SmtoBlock = 1, SmtoAbortIfHung = 2;
    private const byte Ready = 1, Shown = 2, Heartbeat = 3, Hidden = 4, Parked = 15, Busy = 16, Prepared = 17, Refreshed = 18;
    private const uint AllInput = 0x04ff, InputAvailable = 4;

    internal static int Run()
    {
        nint input = GetStdHandle(-10), output = GetStdHandle(-11);
        if (GetFileType(input) != Pipe || GetFileType(output) != Pipe ||
            !GetNamedPipeServerProcessId(input, out int parent) || !IsSameProgram(parent)) return 1;

        var failure = MenuFrameFailure.Unknown;
        using var status = Console.OpenStandardOutput();
        try
        {
            using var stream = Console.OpenStandardInput();
            var frame = MenuFrame.ReadReservation(stream);
            if (parent == frame.OwnerProcess && Serve(frame, stream, status, ref failure)) return 0;
        }
        catch (Exception) { /* A closed pipe or stale desktop must never open a crash dialog. */ }
        try { status.WriteByte((byte)failure); }
        catch (IOException) { }
        return 1;
    }

    private static bool IsSameProgram(int pid)
    {
        if (pid <= 0 || pid == Environment.ProcessId || Environment.ProcessPath is not { } exe) return false;
        try
        {
            using var owner = Process.GetProcessById(pid);
            return string.Equals(exe, owner.MainModule?.FileName, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return false; }
    }

    // A synchronous pipe read can block even PeekNamedPipe on another thread. Never
    // issue a read, wait for a writer or join the reader on the thread owning the HWND.
    private sealed record Request(MenuFrame Frame, byte[] Pixels);

    private sealed class Inbox : IDisposable
    {
        private readonly AutoResetEvent _signal = new(false);
        private Request? _item;
        private volatile bool _closed;
        internal bool Closed => _closed;

        internal Inbox(Stream input, MenuFrame reservation)
        {
            var reader = new Thread(() => Read(input, reservation)) { IsBackground = true, Name = "Melos.Frame.In" };
            reader.Start();
        }

        private void Read(Stream input, MenuFrame reservation)
        {
            try
            {
                while (!Closed)
                {
                    var frame = MenuFrame.Read(input, out var pixels);
                    if (!frame.SameDock(reservation) ||
                        Interlocked.CompareExchange(ref _item, new Request(frame, pixels), null) != null)
                        return;
                    _signal.Set();
                }
            }
            catch (Exception) { /* EOF, malformed data or owner disposal. */ }
            finally
            {
                _closed = true;
                try { _signal.Set(); }
                catch (ObjectDisposedException) { }
            }
        }

        internal Request? Take() => Interlocked.Exchange(ref _item, null);

        internal bool Wait()
        {
            // A final update can wake WaitWhileShowing just as the menu
            // closes. Its auto-reset signal is gone but the receipt is due.
            if (Volatile.Read(ref _item) != null) return !Closed;
            // Only this thread disposes the event. Wake for sent messages as well
            // as posted ones. MWMO_INPUTAVAILABLE includes previously observed input.
            nint handle = _signal.SafeWaitHandle.DangerousGetHandle();
            uint result = WaitForRequest(1, ref handle, uint.MaxValue, AllInput, InputAvailable);
            GC.KeepAlive(_signal);
            return result <= 1 && !Closed;
        }

        internal bool WaitWhileShowing(uint timeout)
        {
            nint handle = _signal.SafeWaitHandle.DangerousGetHandle();
            uint result = WaitForRequest(1, ref handle, timeout, AllInput, InputAvailable);
            GC.KeepAlive(_signal);
            const uint timedOut = 258;
            return result <= 1 || result == timedOut;
        }

        public void Dispose()
        {
            _closed = true;
            _signal.Dispose();
        }
    }

    private static bool Responsive(nint tray) =>
        SendMessageTimeoutW(tray, 0, 0, 0, SmtoBlock | SmtoAbortIfHung, 120, out _) != 0;

    private static bool Serve(MenuFrame reservation, Stream input, Stream status, ref MenuFrameFailure failure)
    {
        Span<char> name = stackalloc char[64];
        int length = ReadWindowClassName(reservation.Tray, name, name.Length);
        if (length <= 0 || !(name[..length].SequenceEqual("Shell_TrayWnd") ||
            name[..length].SequenceEqual("Shell_SecondaryTrayWnd")) ||
            !CanReserve(reservation) || !Responsive(reservation.Tray))
            return false;

        using var inbox = new Inbox(input, reservation);
        using var surface = new MenuFrameSurface();
        if (inbox.Closed || !CanReserve(reservation)) return false;
        status.WriteByte(Ready);
        if (!surface.CreateHidden(reservation))
        {
            failure = surface.Failure;
            return false;
        }
        status.WriteByte(Parked);

        // BUG-1461/1462. Creation is confined to normal desktop placement. A
        // reservation is neither a saved crop nor authorisation to draw a frame.
        // Arm the independent watchdog *before* dispatching even a sent message.
        while (inbox.Wait())
        {
            status.WriteByte(Busy);
            if (!surface.Pump() || inbox.Closed) return true;
            var request = inbox.Take();
            if (request == null || request.Frame.IsRefresh)
            {
                // BUG-1465. Closing a menu can overtake the last packet in the
                // pipe. Acknowledge its disposal, never reuse it for a new opening.
                if (request != null) status.WriteByte(Refreshed);
                status.WriteByte(Parked);
                continue;
            }
            if (!Present(request, surface, inbox, status))
            {
                failure = surface.Failure;
                return false;
            }
            status.WriteByte(Hidden);
        }
        return inbox.Closed;
    }

    private static bool Present(Request request, MenuFrameSurface surface, Inbox inbox, Stream status)
    {
        var frame = request.Frame;
        // A menu may already have closed or the clip may have changed in transit.
        if (frame.AwaitMenu)
        {
            if (!SameGeometry(frame) || !(CanReserve(frame) || StillCurrent(frame))) return true;
        }
        else if (!StillCovered(frame)) return true;
        if (!Responsive(frame.Tray) || !TryOrigin(frame, out var origin) || !surface.Paint(frame, origin, request.Pixels))
            return false;
        if (frame.AwaitMenu && !StillCovered(frame) && !WaitForCover(frame, surface, inbox, status))
            return surface.Hide();
        if (inbox.Closed || !StillCovered(frame)) return surface.Hide();
        if (!surface.Show(frame))
            return surface.Failure == MenuFrameFailure.Uncovered && surface.Hide();
        status.WriteByte(Shown);
        long last = Environment.TickCount64;
        while (surface.Pump() && !inbox.Closed && surface.IsAt(frame) && StillCurrent(frame))
        {
            surface.UpdateCursor(frame);
            if (inbox.Take() is { } update)
            {
                if (!update.Frame.IsRefresh || !update.Frame.SamePlacement(frame)) return false;
                if (!StillCurrent(frame))
                {
                    status.WriteByte(Refreshed);
                    break;
                }
                if (!surface.Refresh(update.Frame, update.Pixels)) return false;
                status.WriteByte(Refreshed);
            }
            long elapsed = Environment.TickCount64 - last;
            if (elapsed >= 16)
            {
                status.WriteByte(Heartbeat);
                last = Environment.TickCount64;
                elapsed = 0;
            }
            if (!inbox.WaitWhileShowing((uint)(16 - elapsed))) return false;
        }
        return surface.Hide();
    }

    // BUG-1464. Pre-paint on a press, but do not reveal anything until the
    // OS actually covers the original. Only this short wait wakes the hidden
    // surface on a timer. No timer or retained pixels while parked.
    private static bool WaitForCover(MenuFrame frame, MenuFrameSurface surface, Inbox inbox, Stream status)
    {
        status.WriteByte(Prepared);
        long start = Stopwatch.GetTimestamp(), last = 0;
        while (!inbox.Closed && surface.Pump())
        {
            long elapsed = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (elapsed >= MenuFrame.PreparationMs) return false;
            if (StillCovered(frame)) return true;
            if (elapsed - last >= 16)
            {
                if (!SameGeometry(frame)) return false;
                status.WriteByte(Heartbeat);
                last = elapsed;
            }
            if (MsgWaitForMultipleObjectsEx(0, 0, 1, AllInput, InputAvailable) == uint.MaxValue) return false;
        }
        return false;
    }

    private static bool TryOrigin(MenuFrame frame, out POINT origin)
    {
        origin = new POINT { X = frame.Paint.Left, Y = frame.Paint.Top };
        return ScreenToClient(frame.Tray, ref origin) && GetClientRect(frame.Tray, out var client) &&
            origin.X >= client.Left && origin.Y >= client.Top &&
            (long)origin.X + frame.Width <= client.Right && (long)origin.Y + frame.Height <= client.Bottom;
    }

    // Check the original process, the tray generation, its current layer and the actual
    // authorised screen crop. A previous valid snapshot is never a placement fallback.
    internal static bool StillCovered(MenuFrame frame)
    {
        if (!StillCurrent(frame)) return false;
        var center = new POINT { X = frame.Paint.Left + frame.Width / 2, Y = frame.Paint.Top + frame.Height / 2 };
        return GetAncestor(WindowFromPoint(center), GA_ROOT) == frame.Tray;
    }

    internal static bool CanReserve(MenuFrame frame) =>
        SameDisplay(frame) && TaskbarDockService.ObservedBand(frame.Tray) == 1 &&
        TaskbarDockService.ObservedBand(frame.Source) == 1;

    private static bool StillCurrent(MenuFrame frame) =>
        TaskbarDockService.IsTrayElevatedBand(frame.Tray, frame.Source) && SameGeometry(frame);

    private static bool SameDisplay(MenuFrame frame) =>
        frame.IsValid && GetWindowThreadProcessId(frame.Tray, out int explorer) == frame.TrayThread &&
        explorer == frame.TrayProcess && GetWindowThreadProcessId(frame.Source, out int source) != 0 &&
        source == frame.OwnerProcess && GetAncestor(frame.Tray, GA_ROOT) == frame.Tray &&
        GetAncestor(frame.Source, GA_ROOT) == frame.Source &&
        DisplayMonitorService.IsVisibleOnDesktop(frame.Tray) &&
        DisplayMonitorService.IsVisibleOnDesktop(frame.Source) &&
        GetDpiForWindow(frame.Source) == frame.Dpi && GetDpiForWindow(frame.Tray) == frame.Dpi;

    private static bool SameGeometry(MenuFrame frame)
    {
        if (!SameDisplay(frame) || !GetWindowRect(frame.Tray, out var tray) || !tray.Equals(frame.TrayBounds) ||
            !GetWindowRect(frame.Source, out var host) || ReadCapsuleRegion(frame.Source, out var clip) != 2)
            return false;
        return MatchesCrop(host, clip, frame.Paint);
    }

    internal static bool MatchesCrop(RECT host, RECT clip, RECT paint) =>
        clip.Left >= 0 && clip.Top >= 0 && clip.Right > clip.Left && clip.Bottom > clip.Top &&
        (long)host.Left + clip.Left == paint.Left && (long)host.Top + clip.Top == paint.Top &&
        (long)host.Left + clip.Right == paint.Right && (long)host.Top + clip.Bottom == paint.Bottom &&
        paint.Right <= host.Right && paint.Bottom <= host.Bottom;

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int number);
    [DllImport("kernel32.dll")]
    private static extern int GetFileType(nint file);
    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(nint pipe, out int pid);
    [DllImport("user32.dll", EntryPoint = "MsgWaitForMultipleObjectsEx", ExactSpelling = true)]
    private static extern uint WaitForRequest(uint count, ref nint handle, uint ms, uint mask, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SendMessageTimeoutW(nint hwnd, uint message, nint w, nint l, uint flags, uint ms, out nint result);
    [DllImport("user32.dll")]
    private static extern bool GetClientRect(nint window, out RECT rect);
    [DllImport("user32.dll")]
    private static extern uint MsgWaitForMultipleObjectsEx(uint count, nint handles, uint ms, uint mask, uint flags);
}
