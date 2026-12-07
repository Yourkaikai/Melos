using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;

namespace AFMediaBar.Classes.Services;

internal sealed record BodianWindowHandle(
    nint Window,
    int ProcessId,
    DateTimeOffset ProcessStartUtc,
    bool IsVisible,
    bool IsMinimized);

/// <summary>
/// 定位波点音乐（<c>bodian_pc.exe</c>）主窗口（<c>BODIAN_FLUTTER_WIN32_WINDOW</c>）并投递后台播控消息。
/// 波点音乐的 <c>hotkey_manager_windows_plugin.dll</c> 在主窗口上通过 <c>RegisterHotKey</c> 注册顺序热键 ID
/// （默认开启 <c>hotkey_open_medium</c> 时：1=播放/暂停、2=停止、3=下一首、4=上一首）并拦截 <c>WM_HOTKEY (0x0312)</c>，
/// 因此直接向主窗口投递 <c>WM_HOTKEY</c> 无需抢焦点、不干扰其他播放器全局媒体键，且在最小化与托盘隐藏状态下持续有效。
/// Locates Bodian Music's main Win32 window (<c>BODIAN_FLUTTER_WIN32_WINDOW</c>) and dispatches non-focus-stealing
/// transport commands via <c>WM_HOTKEY (0x0312)</c> (IDs 1=Play/Pause, 3=Next, 4=Previous), which works across
/// normal, minimized, and tray-hidden states when Bodian's default media hotkeys are enabled.
/// </summary>
internal static class BodianClientControls
{
    internal const string ProcessName = "bodian_pc";
    internal const string WindowClass = "BODIAN_FLUTTER_WIN32_WINDOW";

    internal const uint WmHotkey = 0x0312;
    internal const int HotkeyIdPlayPause = 1;
    internal const int HotkeyIdStop = 2;
    internal const int HotkeyIdNext = 3;
    internal const int HotkeyIdPrevious = 4;

    internal static int? MapCommandToHotkeyId(MediaTransportCommand command) => command switch
    {
        MediaTransportCommand.Play or MediaTransportCommand.Pause or MediaTransportCommand.TogglePlayPause => HotkeyIdPlayPause,
        MediaTransportCommand.Next => HotkeyIdNext,
        MediaTransportCommand.Previous => HotkeyIdPrevious,
        _ => null
    };

    internal static BodianWindowHandle? FindPlayer(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        var processes = Process.GetProcessesByName(ProcessName);
        if (processes.Length == 0)
        {
            return null;
        }

        var pidStartTimes = new Dictionary<int, DateTimeOffset>();
        foreach (var process in processes)
        {
            using (process)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        pidStartTimes[process.Id] = new DateTimeOffset(process.StartTime.ToUniversalTime(), TimeSpan.Zero);
                    }
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
                {
                }
            }
        }

        if (pidStartTimes.Count == 0)
        {
            return null;
        }

        BodianWindowHandle? found = null;
        nint cursor = 0;
        while ((cursor = NativeMethods.FindWindowEx(0, cursor, WindowClass, null)) != 0)
        {
            token.ThrowIfCancellationRequested();
            if (NativeMethods.GetWindowThreadProcessId(cursor, out int pid) == 0 || !pidStartTimes.TryGetValue(pid, out var startedUtc))
            {
                continue;
            }

            // Avoid misrouting if two independent Bodian instances somehow exist concurrently.
            if (found is not null)
            {
                return null;
            }

            found = new BodianWindowHandle(
                Window: cursor,
                ProcessId: pid,
                ProcessStartUtc: startedUtc,
                IsVisible: NativeMethods.IsWindowVisible(cursor),
                IsMinimized: NativeMethods.IsIconic(cursor));
        }

        return found;
    }

    internal static bool Invoke(
        MediaTransportCommand command,
        bool? currentIsPlaying,
        bool hotkeyOpenMediumEnabled,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (FindPlayer(token) is not { } player)
        {
            return false;
        }

        if (command == MediaTransportCommand.Play && currentIsPlaying == true) return true;
        if (command == MediaTransportCommand.Pause && currentIsPlaying == false) return true;

        if (hotkeyOpenMediumEnabled && MapCommandToHotkeyId(command) is { } hotkeyId)
        {
            if (!OwnsWindow(player.Window, player.ProcessId))
            {
                return false;
            }

            return PostMessageW(player.Window, WmHotkey, (nint)hotkeyId, 0);
        }

        // When user explicitly disabled Bodian's media hotkeys, fall back to visible UIA Play/Pause button only.
        if (command is MediaTransportCommand.Play or MediaTransportCommand.Pause or MediaTransportCommand.TogglePlayPause &&
            player.IsVisible && !player.IsMinimized)
        {
            return TryInvokeVisiblePlayPauseButton(player.Window, player.ProcessId, token);
        }

        return false;
    }

    private static bool OwnsWindow(nint window, int expectedPid)
    {
        if (window == 0 || NativeMethods.GetWindowThreadProcessId(window, out int pid) == 0 || pid != expectedPid)
        {
            return false;
        }

        var className = new StringBuilder(64);
        return GetClassNameW(window, className, className.Capacity) > 0 &&
               string.Equals(className.ToString(), WindowClass, StringComparison.Ordinal);
    }

    private static bool TryInvokeVisiblePlayPauseButton(nint window, int expectedPid, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (!OwnsWindow(window, expectedPid)) return false;

            var root = AutomationElement.FromHandle(window);
            if (root is null) return false;

            var playOrPause = root.FindFirst(
                TreeScope.Descendants,
                new OrCondition(
                    new PropertyCondition(AutomationElement.NameProperty, "播放"),
                    new PropertyCondition(AutomationElement.NameProperty, "暂停")));
            if (playOrPause is null) return false;

            var button = playOrPause.FindFirst(
                TreeScope.Children,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            if (button is null || !button.TryGetCurrentPattern(InvokePattern.Pattern, out var patternObj) ||
                patternObj is not InvokePattern invokePattern)
            {
                return false;
            }

            if (!OwnsWindow(window, expectedPid)) return false;
            invokePattern.Invoke();
            return true;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or Win32Exception)
        {
            return false;
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(nint hWnd, StringBuilder lpClassName, int nMaxCount);
}
