using System.Diagnostics;
using System.Runtime.InteropServices;
using AFMediaBar.Classes.Interop;
using static AFMediaBar.Classes.Services.BackgroundPlayerWindow;
using static AFMediaBar.Classes.Services.NetEaseClientFavorite;

namespace AFMediaBar.Classes.Services;

internal static partial class NetEaseProgress
{
    // A minimized CEF host loses its layout. Its renderer can still expose the old
    // progress bar while parked under an unrelated, hidden Chromium widget.
    private const uint ChildLayoutFlags = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOZORDER |
        NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_ASYNCWINDOWPOS;

    private static nint CollapsedBrowser(nint host, int pid)
    {
        if (!NativeMethods.IsIconic(host)) return 0;
        var browser = NativeMethods.FindWindowEx(host, 0, "CefBrowserWindow", null);
        return Owns(browser, pid) && ClientSize(browser) is { } bounds &&
            IsCollapsed(bounds.Width, bounds.Height) ? browser : 0;
    }

    internal static bool IsCollapsed(int width, int height) =>
        width >= 0 && height >= 0 && (width <= 100 || height <= 40);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacement
    {
        public uint Length, Flags, ShowCommand;
        public NativeMethods.POINT MinPosition, MaxPosition;
        public NativeMethods.RECT NormalPosition;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowPlacement(nint window, ref WindowPlacement placement);

    private static (int Width, int Height)? RestoreLayout(nint host, int pid)
    {
        // The top-level window's normal bounds survive minimization and renderer replacement.
        // The parked renderer may still have the dimensions of an earlier temporary layout.
        var previous = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(host));
        try
        {
            var placement = new WindowPlacement { Length = (uint)Marshal.SizeOf<WindowPlacement>() };
            if (GetWindowPlacement(host, ref placement))
            {
                var rect = placement.NormalPosition;
                int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
                uint dpi = NativeMethods.GetDpiForWindow(host);
                if (MinimizedLayout(width, height, dpi) is { } layout) return layout;

                // Minimized during startup, CloudMusic can keep a 32×32 placeholder
                // and a 34×34 parked renderer. Reusing the renderer after each reflow
                // would grow it by the CEF rounding error on every command.
                if (width is > 0 and <= 100 && height is > 0 and <= 40)
                {
                    var monitor = NativeMethods.MonitorFromWindow(host, NativeMethods.MONITOR_DEFAULTTONEAREST);
                    var info = new NativeMethods.MONITORINFOEX { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>() };
                    if (monitor != 0 && NativeMethods.GetMonitorInfo(monitor, ref info))
                    {
                        var work = info.rcWork;
                        return StartupLayout(work.Right - work.Left, work.Bottom - work.Top, dpi);
                    }
                }
            }
        }
        finally
        {
            if (previous != 0) SetThreadDpiAwarenessContext(previous);
        }

        return Renderers(host, pid).Take(2).ToArray() is [var renderer] && Owns(renderer, pid) &&
            ClientSize(renderer) is { } size
            ? MinimizedLayout(size.Width, size.Height, NativeMethods.GetDpiForWindow(renderer)) : null;
    }

    internal static (int Width, int Height)? StartupLayout(int workWidth, int workHeight, uint dpi)
    {
        if (dpi is < 96 or > 768) return null;
        // Bound only the hidden child. The actual rail must still be read twice before pressing.
        int width = Math.Min(workWidth, (int)Math.Round(1024 * dpi / 96d));
        int height = Math.Min(workHeight, (int)Math.Round(720 * dpi / 96d));
        return MinimizedLayout(width, height, dpi);
    }

    internal static (int Width, int Height)? MinimizedLayout(int width, int height, uint dpi)
    {
        if (dpi is < 96 or > 768 || width <= 0 || height <= 0) return null;
        int Logical(int value) => (int)Math.Round(value * (96d / dpi));
        var w = Logical(width);
        var h = Logical(height);
        // Validate the logical minimum, but keep the pixels obtained in the player's
        // DPI context. Dividing a second time collapses the footer at 175%.
        return w >= 600 && h >= 320 && width <= 8192 && height <= 8192 ? (width, height) : null;
    }

    private static (int Width, int Height)? ClientSize(nint window)
    {
        var previous = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(window));
        try
        {
            return GetClientRect(window, out var bounds) ? (bounds.Right, bounds.Bottom) : null;
        }
        finally
        {
            if (previous != 0) SetThreadDpiAwarenessContext(previous);
        }
    }

    private static bool ResizeBrowser(nint browser, int width, int height)
    {
        // Configure the worker making this exact Win32 call. Thread pool continuations
        // may otherwise apply desktop scaling a second time after an await.
        var previous = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(browser));
        if (previous == 0) return false;
        try
        {
            return NativeMethods.SetWindowPos(browser, 0, 0, 0, width, height, ChildLayoutFlags);
        }
        finally
        {
            SetThreadDpiAwarenessContext(previous);
        }
    }

    private static Task<NetEaseSeekResult> SeekMinimizedAsync(
        nint host, nint browser, int pid, double target, double duration,
        Func<bool> stillSelected, NetEaseLiveClockReader readClock, bool dismissPromotion) =>
        WithMinimizedRendererAsync(host, browser, pid, stillSelected, NetEaseSeekResult.Skipped, async (attached, widget, Ready) =>
        {
            var rail = await LocateMinimizedBarAsync(attached, widget, pid, target, duration, Ready).ConfigureAwait(false);
            if (rail is { PromotionBlocked: true })
            {
                if (!dismissPromotion) return NetEaseSeekResult.Skipped with { PromotionBlocked = true };
                if (!Ready() || !DismissPromotion(attached, Ready)) return NetEaseSeekResult.Skipped;
                // Closing the overlay is asynchronous. Never click through it or repeat its action.
                for (var i = 0; i < 5 && Ready() && rail is { PromotionBlocked: true }; i++)
                {
                    await Task.Delay(90).ConfigureAwait(false);
                    rail = await LocateMinimizedBarAsync(attached, widget, pid, target, duration, Ready).ConfigureAwait(false);
                }
                if (rail is { PromotionBlocked: true }) return NetEaseSeekResult.Skipped;
            }
            if (rail is not { } bar || !readClock(out var from, out var actualDuration, out var paused) || !Ready())
                return NetEaseSeekResult.Skipped;
            var timestamp = Stopwatch.GetTimestamp();
            var sent = await DispatchBarClickAsync(bar, pid, target, duration, Ready, primed: true).ConfigureAwait(false);
            if (!sent.HasValue) return NetEaseSeekResult.Skipped;
            if (!sent.Value) return NetEaseSeekResult.Unconfirmed;
            var result = await PollSeekConfirmationAsync(from, target, stillSelected, readClock, bar.Width,
                ReadbackPollAttempts, timestamp, paused ? null : actualDuration).ConfigureAwait(false);
            // A promotion can arrive between the last layout check and the press.
            // Offer a user action only after proving the same song simply kept playing.
            if (result.Confirmed || !stillSelected()) return result;
            // Capture geometry only on a proven miss. Do not send a second click,
            // read the library on a timer, or record titles and dialog text.
            string after = "unknown";
            if (result.FollowedNaturalClock && Ready() &&
                TryFindWidestBarInRenderer(attached, pid, out var latest, out _, widget))
            {
                if (latest.PromotionBlocked && !dismissPromotion && Ready())
                    return result with { PromotionBlocked = true };
                after = $"{latest.X},{latest.Y},{latest.Width},{latest.RailHeight},promotion={latest.PromotionBlocked}";
            }
            AppLogService.Current?.Info("Transport",
                $"NetEase minimized seek unconfirmed (pid={pid}, bar={bar.X},{bar.Y},{bar.Width},{bar.RailHeight}, after={after}, dismissed={dismissPromotion}, ready={Ready()}, from={from:F2}, target={target:F2}, natural={result.FollowedNaturalClock})");
            return result;
        });

    internal static bool IsRailHeightStable(int previous, int current) =>
        previous > 0 && current > 0 && Math.Abs(previous - current) <= 1;

    private static async Task<BarTarget?> LocateMinimizedBarAsync(nint renderer, nint widget, int pid,
        double target, double duration, Func<bool> ready)
    {
        // A reattached renderer can report a non-empty page before it lays out the footer.
        // Expansion can leave both the centre and the width unchanged. Allow the first hover
        // to reach CEF, and do not press while the height still changes between reads.
        BarTarget? hovered = null;
        for (var scan = 0; scan < 5 && ready(); scan++)
        {
            int settleMs = 60;
            if (TryFindWidestBarInRenderer(renderer, pid, out var bar, out var cold, widget))
            {
                if (bar.PromotionBlocked) return bar;
                if (hovered is { } prior && prior.X == bar.X && prior.Width == bar.Width &&
                    Math.Abs(prior.Y - bar.Y) <= 1)
                {
                    if (IsRailHeightStable(prior.RailHeight, bar.RailHeight)) return bar;
                }
                else
                {
                    if (!ready() || !SendPointerWithWindowDpi(renderer, 0x200, 0, ClickX(bar, target, duration), bar.Y))
                        return null;
                    settleMs = 150;
                }
                hovered = bar;
            }
            else
            {
                hovered = null;
            }
            if (scan < 4) await Task.Delay(cold ? ColdStartRetryDelayMs : settleMs).ConfigureAwait(false);
        }
        if (ready()) AppLogService.Current?.Info("Transport", $"NetEase minimized seek skipped: no stable progress bar (pid={pid})");
        return null;
    }

    // A mode click must keep the same CEF layout alive until readback. Passive reads
    // and hover prewarming never resize a window or wait on this gate.
    internal static async Task<bool> WithModeRendererAsync(nint host, int pid, Func<bool> stillSelected,
        Func<nint, Func<bool>, Task<bool>> cycle)
    {
        if (!await Gate.WaitAsync(TimeSpan.FromMilliseconds(1200)).ConfigureAwait(false)) return false;
        try
        {
            bool Ready() => stillSelected() && Owns(host, pid);
            if (!Ready()) return false;
            var browser = CollapsedBrowser(host, pid);
            if (browser == 0) return await cycle(0, Ready).ConfigureAwait(false);
            return await WithMinimizedRendererAsync(host, browser, pid, Ready, false,
                (renderer, _, ready) => cycle(renderer, ready)).ConfigureAwait(false);
        }
        finally { Gate.Release(); }
    }

    private static async Task<T> WithMinimizedRendererAsync<T>(nint host, nint browser, int pid,
        Func<bool> stillSelected, T unavailable, Func<nint, nint, Func<bool>, Task<T>> action)
    {
        var visible = NativeMethods.IsWindowVisible(host);
        bool SameWindow() => Owns(host, pid) && Owns(browser, pid) &&
            NativeMethods.IsIconic(host) && NativeMethods.IsWindowVisible(host) == visible &&
            NativeMethods.FindWindowEx(host, 0, "CefBrowserWindow", null) == browser;
        T Miss(string stage)
        {
            AppLogService.Current?.Info("Transport", $"NetEase minimized control skipped: {stage} (pid={pid})");
            return unavailable;
        }
        if (ClientSize(browser) is not { } original || !IsCollapsed(original.Width, original.Height) ||
            RestoreLayout(host, pid) is not { } layout)
            return Miss("layout unavailable");
        if (!stillSelected() || !SameWindow() || ClientSize(browser) != original)
            return unavailable;

        // Only size the existing child. Never show or change the state of the player.
        ClearBarCache();
        if (!ResizeBrowser(browser, layout.Width, layout.Height))
            return Miss("child resize rejected");

        try
        {
            var started = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(started).TotalMilliseconds < 600)
            {
                await Task.Delay(20).ConfigureAwait(false);
                if (!SameWindow() || !stillSelected()) return unavailable;
                var widget = NativeMethods.FindWindowEx(browser, 0, "Chrome_WidgetWin_0", null);
                if (!Owns(widget, pid) || ClientSize(widget) != layout) continue;
                var attached = NativeMethods.FindWindowEx(widget, 0, "Chrome_RenderWidgetHostHWND", null);
                if (!Owns(attached, pid)) continue;

                bool Ready() => stillSelected() && SameWindow() && Owns(widget, pid) && Owns(attached, pid) &&
                    NativeMethods.GetParent(widget) == browser && NativeMethods.GetParent(attached) == widget &&
                    ClientSize(widget) == layout;
                // Chromium forwards the mouse message to the widget. Its client area
                // can be smaller than the renderer on a mixed-DPI desktop.
                await Task.Delay(60).ConfigureAwait(false);
                if (!Ready()) return unavailable;
                return await action(attached, widget, Ready).ConfigureAwait(false);
            }
            return Miss("renderer reattachment timed out");
        }
        finally
        {
            // The user can restore the player or replace its page during any await.
            if (SameWindow() && ClientSize(browser) is { } current && (current == layout || current == original) &&
                ResizeBrowser(browser, original.Width, original.Height))
            {
                // Keep the seek gate until the asynchronous resize has reached CEF.
                // A second click must not treat the temporary layout as a normal window.
                for (var i = 0; i < 12 && SameWindow() && ClientSize(browser) == layout; i++)
                    await Task.Delay(10).ConfigureAwait(false);
            }
        }
    }
}
