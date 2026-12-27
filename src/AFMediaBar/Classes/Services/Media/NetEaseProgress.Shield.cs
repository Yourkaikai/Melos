using System.Diagnostics;
using System.Runtime.InteropServices;
using AFMediaBar.Classes.Interop;
using static AFMediaBar.Classes.Services.BackgroundPlayerWindow;

namespace AFMediaBar.Classes.Services;

internal static partial class NetEaseProgress
{
    internal static bool CanShield(WindowState window) =>
        window.Pid > 0 && window.Host != 0 && (!window.Visible || window.Minimized);

    // WS_EX_NOACTIVATE and alpha=0 cannot stop a player that explicitly activates itself.
    // Authorize only from our own foreground window, including for windowed games and trial builds.
    internal static bool CanUseShieldFrom(int foregroundPid) =>
        foregroundPid > 0 && foregroundPid == Environment.ProcessId;

    private static bool MelosHasForeground()
    {
        nint window = NativeMethods.GetForegroundWindow();
        return window != 0 && NativeMethods.GetWindowThreadProcessId(window, out int pid) != 0 &&
               CanUseShieldFrom(pid) && NativeMethods.GetForegroundWindow() == window;
    }

    internal static bool YieldRestoredPlayer(bool foreground, bool newInput, bool userOpened) =>
        userOpened || (foreground && newInput);

    private const int ShieldStyle = -20;
    private const int LayeredWindow = 0x80000;
    private const int NonActivatingWindow = 0x08000000;
    private const int OpacityFlag = 2;

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(nint host, uint key, byte alpha, int flags);
    [DllImport("user32.dll")]
    private static extern bool GetLayeredWindowAttributes(nint host, out uint key, out byte alpha, out int flags);
    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(nint host, int command);

    private static bool ActivationInput() =>
        (NativeMethods.GetAsyncKeyState(1) & 0x8000) != 0 ||
        (NativeMethods.GetAsyncKeyState(13) & 0x8000) != 0 ||
        (NativeMethods.GetAsyncKeyState(9) & 0x8000) != 0 && (NativeMethods.GetAsyncKeyState(18) & 0x8000) != 0;

    // Hold the original HWND across validation, dispatch and cleanup. Never shield a visible
    // player, a window already using alpha, or a replacement process. No input injection or focus calls.
    private static async Task<NetEaseSeekResult> SeekShieldedAsync(WindowState original, double target,
        Func<bool> selected, NetEaseLiveClockReader clock, bool forced)
    {
        var (pid, host, visible, _) = original;
        bool Owner() => Owns(host, pid) && NetEaseTransport.FindHostWindow(pid) == host;
        bool Unchanged() => Owner() && original == WindowState.Read(pid, host);
        bool Covered() => GetLayeredWindowAttributes(host, out _, out var alpha, out var flags) &&
                          (flags & OpacityFlag) != 0 && alpha == 0;

        if (!CanShield(original) || !MelosHasForeground() || !Unchanged() || !selected())
            return NetEaseSeekResult.Skipped;
        int prior = NativeMethods.GetWindowLong(host, ShieldStyle);
        if (prior == 0 || (prior & LayeredWindow) != 0 || !Unchanged() || !MelosHasForeground())
            return NetEaseSeekResult.Skipped;
        const int appWindow = 0x40000, toolWindow = 0x80;
        int added = (LayeredWindow | NonActivatingWindow | toolWindow) & ~prior;
        bool changed = false, userOpened = false, foregroundSeen = false;
        double origin = 0;
        long sentAt = 0;
        bool released = false;
        bool? accepted = null;
        var result = NetEaseSeekResult.Skipped;
        bool CanDispatch()
        {
            if (!selected() || !clock(out origin, out _, out _) || !Unchanged() || !Covered() || !MelosHasForeground())
                return false;
            released = !ActivationInput();
            sentAt = Stopwatch.GetTimestamp();
            return true;
        }

        try
        {
            NativeMethods.SetWindowLong(host, ShieldStyle, (prior | added) & ~appWindow);
            changed = Owns(host, pid) && (NativeMethods.GetWindowLong(host, ShieldStyle) & added) == added;
            if (!changed || !SetLayeredWindowAttributes(host, 0, 0, OpacityFlag) || !Covered() || !Unchanged())
                return NetEaseSeekResult.Skipped;

            var command = NetEaseTransport.TrySeekAsync(target, pid, CanDispatch, allowPlayerWindow: true);
            while (!command.IsCompleted && Owner())
            {
                released |= !ActivationInput();
                if (NativeMethods.IsWindowVisible(host) && !NativeMethods.IsIconic(host))
                {
                    bool foreground = NativeMethods.GetForegroundWindow() == host;
                    foregroundSeen |= foreground;
                    userOpened |= foreground && released && ActivationInput();
                }
                await Task.WhenAny(command, Task.Delay(25)).ConfigureAwait(false);
            }
            accepted = await command.ConfigureAwait(false);
            if (accepted.HasValue)
            {
                // The launcher can exit before the running player restores its window. Keep the
                // shield through readback and the subsequent layout, including cancellation.
                result = await PollSeekConfirmationAsync(origin, target, selected, clock,
                    dispatchedAtTimestamp: sentAt).ConfigureAwait(false);
                long settleUntil = Math.Max(1500L, (long)Stopwatch.GetElapsedTime(sentAt).TotalMilliseconds + 350);
                while (Stopwatch.GetElapsedTime(sentAt).TotalMilliseconds < settleUntil && Owner())
                {
                    bool foreground = NativeMethods.GetForegroundWindow() == host;
                    foregroundSeen |= foreground;
                    userOpened |= foreground && released && ActivationInput();
                    if (userOpened) break;
                    await Task.Delay(25).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            if (changed && Owns(host, pid))
            {
                try
                {
                    bool foreground = NativeMethods.GetForegroundWindow() == host;
                    foregroundSeen |= foreground;
                    bool restored = NativeMethods.IsWindowVisible(host) && !NativeMethods.IsIconic(host);
                    userOpened = YieldRestoredPlayer(foreground, released && ActivationInput(), userOpened);
                    if (accepted.HasValue && restored && !userOpened && Covered() && Owner())
                    {
                        // SW_SHOWMINNOACTIVE or SW_HIDE. Do not force the game back to the foreground.
                        if (ShowWindowAsync(host, visible ? 7 : 0))
                        {
                            for (int i = 0; i < 18 && Owns(host, pid); i++)
                            {
                                await Task.Delay(25).ConfigureAwait(false);
                                if (original == WindowState.Read(pid, host)) break;
                            }
                        }
                    }
                }
                finally
                {
                    if (Owns(host, pid))
                    {
                        int current = NativeMethods.GetWindowLong(host, ShieldStyle);
                        if (current != 0) NativeMethods.SetWindowLong(host, ShieldStyle, (current & ~added) | (prior & appWindow));
                    }
                }
            }
            AppLogService.Current?.Info("Transport",
                $"NetEase shield forced={forced} sent={accepted.HasValue} foreground={foregroundSeen} yield={userOpened} restored={Unchanged()}");
        }

        // Preserve a fresh timestamp for the provider, which continues polling during the window cleanup.
        if (result.Confirmed)
        {
            result = selected() && clock(out var latest, out var length, out bool paused) &&
                IsSeekReadbackConfirmed(origin, target, length, latest, paused, Stopwatch.GetElapsedTime(sentAt))
                ? NetEaseSeekResult.FromConfirmed(latest, length, paused, DateTimeOffset.UtcNow)
                : NetEaseSeekResult.Unconfirmed;
        }
        AppLogService.Current?.Info("Transport", $"NetEase shield confirmed={result.Confirmed}");
        return result;
    }
}
