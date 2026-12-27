using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using AFMediaBar.Classes.Interop;
using Microsoft.Win32;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 监听电源、会话与显示器状态，把它们变成三个可以随时读取的布尔值。
/// Watches the power, session, and display state and turns them into three booleans that can be read at any time.
///
/// 三条来源各有覆盖面，缺一不可：
/// - `WM_POWERBROADCAST`（本类自己的隐藏消息窗口）：睡眠前后、以及显示器开关（`GUID_CONSOLE_DISPLAY_STATE`）。
/// - `SystemEvents.PowerModeChanged`：睡眠/唤醒的兜底，和上面的广播互为保险。
/// - `SystemEvents.SessionSwitch`：锁屏与解锁，这是最常见的"用户不在"信号，而且锁屏时显示器广播可能先于或晚于它到达。
/// Three sources with different coverage, none of them redundant:
/// - `WM_POWERBROADCAST`, on this class's own hidden message window: before and after suspend, plus the display state
///   (`GUID_CONSOLE_DISPLAY_STATE`).
/// - `SystemEvents.PowerModeChanged`: a fallback for suspend and resume that insures the broadcast above.
/// - `SystemEvents.SessionSwitch`: lock and unlock, the most common "the user is away" signal, whose arrival order relative to the display
///   broadcast is not fixed.
///
/// 事件可能来自非 UI 线程，因此 <see cref="StateChanged"/> 一律在本类创建时所在线程（UI 线程）上触发；睡眠广播走窗口消息，本身就在 UI 线程上
/// **同步**触发，这一点很重要：深度回收必须来得及在机器睡下之前做完。
/// The events can arrive on a non-UI thread, so <see cref="StateChanged"/> always fires on the thread this class was created on, which is the UI
/// thread. The suspend broadcast comes through a window message and therefore fires **synchronously** on that thread, which matters: the deep
/// reclaim has to finish before the machine actually sleeps.
/// </summary>
public sealed class PowerStateMonitor : IDisposable
{
    private readonly AppLogService? _log;
    private readonly object _gate = new();
    private Dispatcher? _dispatcher;
    private HwndSource? _messageSink;
    private IntPtr _displayStateNotification;
    private IntPtr _suspendNotification;
    private IntPtr _powerSavingNotification;
    private bool _isSuspended;
    private bool _isDisplayOff;
    private long _screenOffSince;
    private bool _isSessionLocked;
    private bool _isOnBattery;
    private bool _isBatterySaverActive;
    private bool _isRemoteSession;
    private bool _started;
    private bool _disposed;

    /// <summary>
    /// 创建电源状态监听器；实际注册在 <see cref="Start"/> 中进行，且必须在 UI 线程上调用。
    /// Creates the power state monitor; the registrations happen in <see cref="Start"/>, which must be called on the UI thread.
    /// </summary>
    /// <param name="log">程序日志；省略时不记录。/ The application log, omitted for tests.</param>
    public PowerStateMonitor(AppLogService? log = null)
    {
        _log = log;
        var initial = ReadCurrentPowerProfile();
        _isOnBattery = initial.IsOnBattery;
        _isBatterySaverActive = initial.IsBatterySaverActive;
        _isRemoteSession = initial.IsRemoteSession;
    }

    /// <summary>电源、会话或显示器状态发生变化时触发（已在 UI 线程上）。/ Raised when the power, session, or display state changes, already on the UI thread.</summary>
    public event EventHandler? StateChanged;
    // Off-dispatcher notification for the watchdog only. Never touch window state here.
    internal event Action? PowerSignal;

    /// <summary>交流/电池供电、节电模式或远程桌面状态发生变化时触发（已在 UI 线程上）。/ Raised on the UI thread when battery, Battery Saver, or remote-session status changes.</summary>
    public event EventHandler? PowerProfileChanged;

    /// <summary>系统是否正在睡眠（`PBT_APMSUSPEND` 之后、唤醒之前为真）。/ Whether the system is suspending: true after `PBT_APMSUSPEND` and until resume.</summary>
    public bool IsSuspended
    {
        get
        {
            lock (_gate)
            {
                return _isSuspended;
            }
        }
    }

    /// <summary>显示器是否已关闭或变暗。/ Whether the display is off or dimmed.</summary>
    public bool IsDisplayOff
    {
        get
        {
            lock (_gate)
            {
                if (!_isDisplayOff || _isRemoteSession) return false;
                if (_isSessionLocked || _isSuspended || _screenOffSince == 0) return true;
                // A genuine input after the off broadcast can be the only wake signal on some drivers.
                var input = new NativeMethods.LastInputInfo { Size = (uint)Marshal.SizeOf<NativeMethods.LastInputInfo>() };
                if (NativeMethods.GetLastInputInfo(ref input) &&
                    HasWakeInput(Environment.TickCount64 - _screenOffSince, unchecked((uint)Environment.TickCount - input.Time)))
                    _isDisplayOff = false;
                else return true;
            }
            // Notify outside the gate. Subscribers can query this property recursively.
            RaiseStateChanged();
            return false;
        }
    }

    /// <summary>会话是否已锁定（或正在注销、断开会话）。/ Whether the session is locked, logging off, or disconnecting.</summary>
    public bool IsSessionLocked
    {
        get
        {
            lock (_gate)
            {
                return _isSessionLocked;
            }
        }
    }

    /// <summary>设备当前是否正在使用电池供电。/ Whether the device is currently running on battery power.</summary>
    public bool IsOnBattery
    {
        get
        {
            lock (_gate)
            {
                return _isOnBattery;
            }
        }
    }

    /// <summary>Windows 节电模式当前是否已开启。/ Whether Windows Battery Saver is currently active.</summary>
    public bool IsBatterySaverActive
    {
        get
        {
            lock (_gate)
            {
                return _isBatterySaverActive;
            }
        }
    }

    /// <summary>当前是否运行在远程桌面（RDP）会话中。/ Whether the current session is a Remote Desktop (RDP) session.</summary>
    public bool IsRemoteSession
    {
        get
        {
            lock (_gate)
            {
                return _isRemoteSession;
            }
        }
    }

    /// <summary>当前缓存的供电与远程会话快照。/ Current cached battery, Battery Saver, and remote-session snapshot.</summary>
    public PowerProfileSnapshot CurrentPowerProfile
    {
        get
        {
            lock (_gate)
            {
                return new PowerProfileSnapshot(_isOnBattery, _isBatterySaverActive, _isRemoteSession);
            }
        }
    }

    /// <summary>
    /// 立即向操作系统查询当前电池供电、节电模式与远程桌面会话状态（无窗口依赖，可在启动早期或测试中调用）。
    /// Immediately queries the OS for current battery, Battery Saver, and Remote Desktop session status without needing a message window.
    /// </summary>
    public static PowerProfileSnapshot ReadCurrentPowerProfile()
    {
        bool onBattery = false;
        bool batterySaver = false;
        bool remoteSession = false;

        try
        {
            if (NativeMethods.GetSystemPowerStatus(out var status))
            {
                onBattery = status.ACLineStatus == NativeMethods.AcLineOffline;
                batterySaver = (status.SystemStatusFlag & NativeMethods.SystemStatusBatterySaverOn) != 0;
            }
        }
        catch
        {
        }

        try
        {
            remoteSession = NativeMethods.GetSystemMetrics(NativeMethods.SmRemoteSession) != 0;
        }
        catch
        {
        }

        return new PowerProfileSnapshot(onBattery, batterySaver, remoteSession);
    }

    /// <summary>
    /// 显示器状态通知是否注册成功。注册失败不影响睡眠与锁屏信号，只是少了"屏幕熄灭但没锁屏"这一种情形。
    /// Whether the display-state notification was registered. A failure costs only the "screen off without a lock" case; suspend and lock signals
    /// still work.
    /// </summary>
    public bool SupportsDisplayStateNotifications { get; private set; }

    /// <summary>
    /// 用户在系统范围内保持无输入（鼠标与键盘）的时长，由 `GetLastInputInfo` 读取。
    /// How long the user has been idle system-wide, that is without mouse or keyboard input, read from `GetLastInputInfo`.
    ///
    /// 它是**全系统**的空闲时长而不是本进程窗口的：锁屏或焦点在别的程序上时同样准确。
    /// It is the **system-wide** idle time rather than this process's window inactivity, so it stays accurate while the session is locked or the
    /// focus is in another application.
    /// </summary>
    public TimeSpan UserIdle
    {
        get
        {
            var info = new NativeMethods.LastInputInfo
            {
                Size = (uint)Marshal.SizeOf<NativeMethods.LastInputInfo>()
            };

            if (!NativeMethods.GetLastInputInfo(ref info))
            {
                return TimeSpan.Zero;
            }

            // 用 32 位差值而不是 `Environment.TickCount64 - Time`：`Time` 只有 32 位，系统连续运行超过 49.7 天后两者会差出整整一圈，
            // 那会把空闲时长报成 49 天。无符号 32 位差值天然处理回绕，而空闲时长本来就不可能真的到 49 天。
            // The subtraction is 32-bit on purpose instead of `Environment.TickCount64 - Time`: `Time` is only 32 bits wide, so past 49.7 days of
            // uptime the two differ by a whole wrap and the idle time would read as 49 days. An unsigned 32-bit difference wraps correctly, and a
            // real idle time can never approach that.
            var elapsed = unchecked((uint)Environment.TickCount - info.Time);
            return TimeSpan.FromMilliseconds(elapsed);
        }
    }

    /// <summary>
    /// 注册电源、会话与显示器状态通知。必须在 UI 线程上调用，且只会生效一次。
    /// Registers the power, session, and display-state notifications. It must be called on the UI thread and only takes effect once.
    /// </summary>
    public void Start()
    {
        if (_disposed || _started)
        {
            return;
        }

        _started = true;
        _dispatcher = Dispatcher.CurrentDispatcher;

        RefreshPowerProfile(raiseEvent: false);
        HookSystemEvents();
        CreateMessageSink();

        _log?.Info(
            "Prune",
            $"电源状态监听已启动 / power state monitor started（显示器通知 display notifications=" +
            $"{(SupportsDisplayStateNotifications ? "on" : "off")}）");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        UnhookSystemEvents();

        if (_suspendNotification != IntPtr.Zero)
        {
            NativeMethods.UnregisterSuspendResumeNotification(_suspendNotification);
            _suspendNotification = IntPtr.Zero;
        }

        if (_displayStateNotification != IntPtr.Zero)
        {
            NativeMethods.UnregisterPowerSettingNotification(_displayStateNotification);
            _displayStateNotification = IntPtr.Zero;
        }

        if (_powerSavingNotification != IntPtr.Zero)
        {
            NativeMethods.UnregisterPowerSettingNotification(_powerSavingNotification);
            _powerSavingNotification = IntPtr.Zero;
        }

        if (_messageSink is { } sink)
        {
            sink.RemoveHook(OnMessageSinkMessage);
            sink.Dispose();
            _messageSink = null;
        }
    }

    /// <summary>
    /// 建立本类自己的隐藏消息窗口并注册显示器状态通知。
    /// Creates this class's own hidden message window and registers the display-state notification.
    ///
    /// 这里用一个**普通但不可见**的顶层窗口，而不是 message-only 窗口：广播类消息到不了 message-only 窗口，而电源广播正是广播。
    /// A plain but invisible top-level window is used here instead of a message-only one, because broadcast messages never reach a message-only
    /// window, and the power broadcast is exactly that.
    /// </summary>
    private void CreateMessageSink()
    {
        try
        {
            var parameters = new HwndSourceParameters("AFMediaBarPowerStateMonitor")
            {
                WindowStyle = 0,
                ExtendedWindowStyle = 0,
                Width = 0,
                Height = 0
            };

            _messageSink = new HwndSource(parameters);
            _messageSink.AddHook(OnMessageSinkMessage);

            // Explicit subscription complements the generic broadcast. Duplicate
            // notifications are coalesced by SetSuspended.
            _suspendNotification = NativeMethods.RegisterSuspendResumeNotification(
                _messageSink.Handle, NativeMethods.DEVICE_NOTIFY_WINDOW_HANDLE);
            if (_suspendNotification == IntPtr.Zero)
                _log?.Warn("Prune", $"Suspend notification unavailable ({Marshal.GetLastWin32Error()})");

            var displayStateGuid = NativeMethods.GuidConsoleDisplayState;
            _displayStateNotification = NativeMethods.RegisterPowerSettingNotification(
                _messageSink.Handle,
                ref displayStateGuid,
                NativeMethods.DEVICE_NOTIFY_WINDOW_HANDLE);
            SupportsDisplayStateNotifications = _displayStateNotification != IntPtr.Zero;
            if (!SupportsDisplayStateNotifications)
            {
                _log?.Warn(
                    "Prune",
                    "注册显示器状态通知失败，只能依赖睡眠与锁屏信号 / registering the display-state notification failed; only suspend and " +
                    "lock signals remain");
            }

            var powerSavingGuid = NativeMethods.GuidPowerSavingStatus;
            _powerSavingNotification = NativeMethods.RegisterPowerSettingNotification(
                _messageSink.Handle,
                ref powerSavingGuid,
                NativeMethods.DEVICE_NOTIFY_WINDOW_HANDLE);
        }
        catch (Exception ex)
        {
            _log?.Warn("Prune", $"创建电源消息窗口失败 / creating the power message window failed: {ex.Message}");
        }
    }

    private void HookSystemEvents()
    {
        try
        {
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;
        }
        catch (Exception ex)
        {
            // 无消息泵的环境（例如部分测试宿主）会在这里失败；此时只保留窗口消息一路。
            // Environments without a message pump fail here; the window-message path stays available.
            _log?.Warn("Prune", $"订阅系统电源事件失败 / subscribing to system power events failed: {ex.Message}");
        }
    }

    private void UnhookSystemEvents()
    {
        try
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
        }
        catch (Exception ex)
        {
            _log?.Warn("Prune", $"退订系统电源事件失败 / unsubscribing from system power events failed: {ex.Message}");
        }
    }

    private IntPtr OnMessageSinkMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != NativeMethods.WM_POWERBROADCAST)
        {
            return IntPtr.Zero;
        }

        switch ((int)wParam)
        {
            case NativeMethods.PBT_APMSUSPEND:
                SetSuspended(true);
                handled = true;
                break;
            case NativeMethods.PBT_APMRESUMEAUTOMATIC:
            case NativeMethods.PBT_APMRESUMESUSPEND:
                SetSuspended(false);
                RefreshPowerProfile(raiseEvent: true);
                handled = true;
                break;
            case NativeMethods.PBT_APMPOWERSTATUSCHANGE:
                RefreshPowerProfile(raiseEvent: true);
                handled = true;
                break;
            case NativeMethods.PBT_POWERSETTINGCHANGE:
                ApplyPowerSettingChange(lParam);
                handled = true;
                break;
        }

        return IntPtr.Zero;
    }

    private void ApplyPowerSettingChange(IntPtr lParam)
    {
        if (lParam == IntPtr.Zero)
        {
            return;
        }

        var setting = Marshal.PtrToStructure<NativeMethods.PowerBroadcastSetting>(lParam);
        if (setting.DataLength < sizeof(uint))
        {
            return;
        }

        if (setting.PowerSetting == NativeMethods.GuidPowerSavingStatus)
        {
            RefreshPowerProfile(raiseEvent: true, batterySaverOverride: setting.Data != 0);
            return;
        }

        if (setting.PowerSetting != NativeMethods.GuidConsoleDisplayState)
        {
            return;
        }

        // 「变暗」按关闭处理：它出现在屏保或即将熄灭的时候，那一刻用户已经不在看了，而屏幕一亮就会立刻收到打开通知。
        // "Dimmed" counts as off: it happens on a screen saver or just before the display goes dark, when nobody is watching any more, and the
        // display being turned back on arrives immediately as its own notification.
        var isOff = setting.Data is NativeMethods.ConsoleDisplayStateOff or NativeMethods.ConsoleDisplayStateDimmed;
        lock (_gate)
        {
            if (_isDisplayOff == isOff)
            {
                return;
            }

            _isDisplayOff = isOff;
            if (isOff) _screenOffSince = Environment.TickCount64;
        }

        _log?.Info("Prune", isOff ? "显示器已关闭 / display off" : "显示器已打开 / display on");
        RaiseStateChanged();
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        switch (e.Mode)
        {
            case PowerModes.Suspend:
                SetSuspended(true);
                break;
            case PowerModes.Resume:
                SetSuspended(false);
                RefreshPowerProfile(raiseEvent: true);
                break;
            case PowerModes.StatusChange:
                RefreshPowerProfile(raiseEvent: true);
                break;
            default:
                return;
        }
    }

    internal static bool HasWakeInput(long elapsedMs, uint idleMs) =>
        elapsedMs > 1000 && elapsedMs < uint.MaxValue && idleMs < elapsedMs - 500;

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.RemoteConnect or SessionSwitchReason.RemoteDisconnect or
            SessionSwitchReason.ConsoleConnect or SessionSwitchReason.ConsoleDisconnect)
        {
            RefreshPowerProfile(raiseEvent: true);
        }

        var locked = e.Reason switch
        {
            SessionSwitchReason.SessionLock => true,
            SessionSwitchReason.SessionLogoff => true,
            SessionSwitchReason.ConsoleDisconnect => true,
            SessionSwitchReason.RemoteDisconnect => true,
            SessionSwitchReason.SessionUnlock => false,
            SessionSwitchReason.RemoteConnect => false,
            _ => (bool?)null
        };

        if (locked is not { } value)
        {
            return;
        }

        lock (_gate)
        {
            if (_isSessionLocked == value)
            {
                return;
            }

            _isSessionLocked = value;
        }

        _log?.Info("Prune", value ? "会话已锁定 / session locked" : "会话已解锁 / session unlocked");
        RaiseStateChanged();
    }

    private void SetSuspended(bool value)
    {
        lock (_gate)
        {
            if (_isSuspended == value)
            {
                return;
            }

            _isSuspended = value;
        }

        _log?.Info("Prune", value ? "系统即将睡眠 / system suspending" : "系统已唤醒 / system resumed");
        RaiseStateChanged();
    }

    private void RefreshPowerProfile(bool raiseEvent, bool? batterySaverOverride = null)
    {
        var snapshot = ReadCurrentPowerProfile();
        if (batterySaverOverride is { } saver)
        {
            snapshot = snapshot with { IsBatterySaverActive = saver };
        }

        bool changed;
        bool remoteChanged;
        lock (_gate)
        {
            changed = _isOnBattery != snapshot.IsOnBattery ||
                      _isBatterySaverActive != snapshot.IsBatterySaverActive ||
                      _isRemoteSession != snapshot.IsRemoteSession;
            if (!changed)
            {
                return;
            }

            _isOnBattery = snapshot.IsOnBattery;
            _isBatterySaverActive = snapshot.IsBatterySaverActive;
            remoteChanged = _isRemoteSession != snapshot.IsRemoteSession;
            _isRemoteSession = snapshot.IsRemoteSession;
        }

        _log?.Info(
            "Perf",
            $"供电/会话状态变化 / power profile changed (battery={snapshot.IsOnBattery}, saver={snapshot.IsBatterySaverActive}, rdp={snapshot.IsRemoteSession})");
        if (raiseEvent)
        {
            RaisePowerProfileChanged();
            if (remoteChanged) RaiseStateChanged();
        }
    }

    private void RaisePowerProfileChanged()
    {
        var handler = PowerProfileChanged;
        if (handler is null)
        {
            return;
        }

        var dispatcher = _dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            handler(this, EventArgs.Empty);
            return;
        }

        try
        {
            dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => handler(this, EventArgs.Empty)));
        }
        catch (Exception ex)
        {
            _log?.Warn("Perf", $"投递供电状态变化失败 / dispatching power profile change failed: {ex.Message}");
        }
    }

    private void RaiseStateChanged()
    {
        PowerSignal?.Invoke();
        var handler = StateChanged;
        if (handler is null)
        {
            return;
        }

        var dispatcher = _dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            handler(this, EventArgs.Empty);
            return;
        }

        try
        {
            // SystemEvents 的回调在它自己的线程上；参与者的资源（DispatcherTimer、WPF 位图、缓存）都归 UI 线程，
            // 因此在别的线程上直接回调会把"释放资源"变成一次跨线程访问。
            // SystemEvents calls back on its own thread, while the participants' resources — dispatcher timers, WPF bitmaps, caches — belong to
            // the UI thread, so calling straight back from that thread would turn "release the resources" into a cross-thread access.
            dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => handler(this, EventArgs.Empty)));
        }
        catch (Exception ex)
        {
            _log?.Warn("Prune", $"投递电源状态变化失败 / dispatching the power state change failed: {ex.Message}");
        }
    }
}
