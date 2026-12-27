using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

// Keep the original input across the dispatch that rules out a wheel gesture.
// Shell's version-4 WM_CONTEXTMENU callback does not guarantee pointer coordinates.
internal readonly record struct TrayMenuRequest(bool FromKeyboard, Point? Pointer, nint Foreground)
{
    internal static TrayMenuRequest Capture(bool fromKeyboard) =>
        new(fromKeyboard,
            !fromKeyboard && NativeMethods.GetCursorPos(out var cursor) ? new Point(cursor.X, cursor.Y) : null,
            NativeMethods.GetForegroundWindow());

    internal bool IsCurrent(nint foreground) =>
        Foreground == 0 || foreground == 0 || foreground == Foreground;

    internal bool HasCurrentForeground => Foreground == 0 || IsCurrent(NativeMethods.GetForegroundWindow());

    internal Point? ResolveAnchor(TrayIconBounds? bounds)
    {
        if (bounds is not { } icon || icon.Left >= icon.Right || icon.Top >= icon.Bottom)
            return FromKeyboard ? null : Pointer;

        var area = icon.ToRect();
        var center = new Point(area.Left + area.Width / 2, area.Top + area.Height / 2);
        // The clickable tile can extend beyond the artwork. Keyboard invocations
        // without the (-1, -1) sentinel must not follow a cursor on another screen.
        area.Inflate(area.Width / 2, area.Height / 2);
        return !FromKeyboard && Pointer is { } point && area.Contains(point) ? point : center;
    }
}

/// <summary>
/// 管理 Melos 的 Shell 通知区域图标及 Explorer 重启恢复。
/// Manages the Melos Shell notification icon and Explorer restart recovery.
/// </summary>
public sealed class ShellTrayIconService : IDisposable
{
    private const uint IconId = 1;
    private const int CallbackMessage = NativeMethods.WM_APP + 17;
    private readonly HwndSource _messageWindow;
    private readonly IntPtr _messageWindowHandle;
    private readonly uint _taskbarCreatedMessage;
    private readonly AppIconService _appIconService;
    private readonly TrayIconBoundsCache _bounds;
    private Task<TrayIconBounds?>? _interactionBounds;
    private long _interactionVersion;
    private AppIconService.TrayIcon? _trayIcon;
    private IntPtr _icon;
    private string _tooltipText = "Melos";
    private string? _trackTitle, _trackArtist, _audioHint;
    private volatile bool _isAdded;
    private volatile bool _disposed;
    private readonly DispatcherTimer _registrationRetry = new(DispatcherPriority.Background);
    private int _retryCount;

    /// <summary>
    /// 创建隐藏消息窗口、注册 Explorer 重建消息并立即安装通知区域图标。
    /// Creates the hidden message window, registers for Explorer recreation, and installs the notification icon immediately.
    /// </summary>
    /// <param name="appIconService">按主题提供托盘图标的服务。/ Service that supplies the tray icon for the active theme.</param>
    public ShellTrayIconService(AppIconService appIconService)
    {
        _appIconService = appIconService;
        _bounds = new TrayIconBoundsCache(ReadBounds);
        _messageWindow = new HwndSource(new HwndSourceParameters("AFMediaBar.ShellTrayWindow")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = NativeMethods.WS_POPUP,
            ExtendedWindowStyle = NativeMethods.WS_EX_NOACTIVATE
        });
        _registrationRetry.Tick += RetryRegistration;
        _messageWindow.AddHook(WindowHook);
        _messageWindowHandle = _messageWindow.Handle;
        _taskbarCreatedMessage = unchecked((uint)NativeMethods.RegisterWindowMessage("TaskbarCreated"));
        LoadApplicationIcon();

        // 主题换图时托盘跟着换：通知区域本身就是浅色/深色两套，一套图形在另一套上会看不清。
        // The tray follows an artwork change: the notification area itself comes in light and dark, and one artwork is hard to read
        // on the other.
        _appIconService.IconChanged += OnApplicationIconChanged;
        AddIcon();
    }

    public event Action<bool>? LeftClicked;
    public event Action<bool>? ContextMenuRequested;
    public event EventHandler? TooltipOpening;
    internal event Action? TooltipClosing;
    internal event Action? WheelFeedbackChanged;
    internal PreviewFeedback WheelFeedback { get; private set; }

    internal void ClearWheelFeedback()
    {
        if (WheelFeedback == default) return;
        WheelFeedback = default;
        WheelFeedbackChanged?.Invoke();
    }
    internal string? AudioHint { get; private set; }
    internal PreviewVolume? AudioLevel { get; private set; }
    private bool _previewEnabled;
    private bool _trackHidden;
    internal bool HasTrackPreview => _previewEnabled && !_trackHidden && !string.IsNullOrWhiteSpace(_trackTitle);

    // Keep the latest track for instant re-enable, but never give it to the
    // native fallback tooltip while the user has hidden the music card.
    internal void SetTrackHidden(bool hidden)
    {
        if (_trackHidden == hidden) return;
        _trackHidden = hidden;
        TooltipClosing?.Invoke();
        RefreshTooltip(force: true);
    }

    internal void EnableTrackPreview(bool enabled)
    {
        var before = HasTrackPreview;
        _previewEnabled = enabled;
        if (before != HasTrackPreview) RefreshTooltip(force: true);
    }
    public event EventHandler? ShellRestarted;

    internal void ReturnKeyboardFocus()
    {
        if (!_isAdded || _disposed) return;
        const uint nimSetFocus = 3;
        var data = CreateData();
        _ = NativeMethods.ShellNotifyIcon(nimSetFocus, ref data);
    }

    /// <summary>
    /// 用户点击了气泡通知（不是超时或关闭）。调用方据此把用户带到相关界面。
    /// The user clicked the balloon notification, rather than letting it time out or dismissing it. Callers use this
    /// to take the user to the relevant surface.
    /// </summary>
    public event EventHandler? NotificationClicked;

    /// <summary>
    /// 弹出一次 Shell 气泡通知（Windows 10/11 上以系统通知的形式呈现）。
    ///
    /// 只做一次 Shell 调用，不排队也不重试：通知是"顺便告知"，失败不应该影响调用它的业务流程。
    /// 标题与正文按 Shell 的上限截断（标题 63、正文 255），超长会让整个调用被拒绝。
    /// Shows one Shell balloon notification, presented as a system notification on Windows 10/11.
    ///
    /// It is a single Shell call with no queueing and no retry: a notification is an aside, and its failure must not
    /// disturb the flow that asked for it. Title and body are truncated to the Shell's limits (63 and 255), because
    /// over-long text makes the whole call fail.
    /// </summary>
    /// <param name="title">通知标题。/ Notification title.</param>
    /// <param name="message">通知正文。/ Notification body.</param>
    /// <returns>Shell 是否接受了这次通知。/ Whether the Shell accepted the notification.</returns>
    public bool TryShowNotification(string title, string message)
    {
        if (!_isAdded)
        {
            return false;
        }

        var data = CreateData();
        data.uFlags = NativeMethods.NIF_INFO;
        data.szInfoTitle = Truncate(title, 63);
        data.szInfo = Truncate(message, 255);
        data.dwInfoFlags = NativeMethods.NIIF_INFO;

        // NOTIFYICON_VERSION_4 之后 Shell 自己决定停留时长，这里的取值不会被使用，但保持有意义的默认值。
        // Since NOTIFYICON_VERSION_4 the Shell decides how long the balloon stays, so this value is unused while
        // still carrying a meaningful default.
        data.uTimeoutOrVersion = 10000;
        return NativeMethods.ShellNotifyIcon(NativeMethods.NIM_MODIFY, ref data);
    }

    private static string Truncate(string? text, int maximumLength)
    {
        var normalized = string.IsNullOrWhiteSpace(text)
            ? string.Empty
            : string.Join(" ", text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return normalized.Length <= maximumLength ? normalized : normalized[..MarqueeTextBoundary.SnapBackward(normalized, maximumLength)];
    }

    // 悬停和单击均由界面线程发起。同一版本的冷查询共用一次等待，滚轮钩子不进入此路径。
    // Hover and click run on the Dispatcher. Share a cold lookup without involving the hook thread.
    internal ValueTask<TrayIconBounds?> ReadInteractionBoundsAsync(out long version)
    {
        if (_bounds.TryGetCached(out var area, out version)) return new(area);
        if (_interactionBounds is not { IsCompleted: false } || version != _interactionVersion)
        {
            _interactionVersion = version;
            _interactionBounds = _bounds.ReadAsync(version, Environment.TickCount64 + 120);
        }
        return new(_interactionBounds);
    }

    internal Task<TrayIconBounds?> ReadMenuBoundsAsync() => _bounds.ReadForMenuAsync();
    internal TrayIconBoundsCache Bounds => _bounds;

    private bool CanReadBounds => _isAdded && !_disposed && _messageWindowHandle != IntPtr.Zero;

    private TrayIconBounds? ReadBounds()
    {
        if (!CanReadBounds) return null;
        var identifier = new NativeMethods.NOTIFYICONIDENTIFIER
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONIDENTIFIER>(),
            hWnd = _messageWindowHandle,
            uID = IconId
        };

        if (NativeMethods.Shell_NotifyIconGetRect(ref identifier, out var rect) != 0 ||
            rect.Right <= rect.Left || rect.Bottom <= rect.Top)
            return null;
        return new TrayIconBounds(rect.Left, rect.Top, rect.Right, rect.Bottom);
    }

    /// <summary>
    /// 规范化并截断提示文本，然后在图标存在时同步更新 Shell 状态。
    /// Normalizes and truncates tooltip text, then updates Shell state when the icon is installed.
    /// </summary>
    public void UpdateTooltip(string? text) => UpdateTooltip(text, null);

    internal void UpdateTooltip(string? text, PreviewVolume? level, string? previewText = null, bool wheelFeedback = false)
    {
        // At a volume limit the text can stay identical across several real wheel events.
        if (wheelFeedback)
        {
            WheelFeedback = PreviewFeedback.FromWheel(previewText ?? text, level);
            WheelFeedbackChanged?.Invoke();
        }
        if (_audioHint == text && AudioLevel == level && AudioHint == (previewText ?? text)) return;
        AudioHint = previewText ?? text;
        AudioLevel = level;
        _audioHint = text;
        RefreshTooltip();
    }

    internal void UpdateTrack(MediaSnapshot? snapshot)
    {
        var title = snapshot is { IsConnected: true } ? snapshot.Title : null;
        var artist = snapshot is { IsConnected: true } ? snapshot.Artist : null;
        if (_trackTitle == title && _trackArtist == artist) return;
        var before = HasTrackPreview;
        _trackTitle = title;
        _trackArtist = artist;
        if (!_trackHidden) RefreshTooltip(force: before != HasTrackPreview);
    }

    internal static string FormatTooltip(string? title, string? artist, string? hint)
    {
        // szTip holds 128 UTF-16 units including the terminator. Only our own line
        // break separates song and controls. Never truncate inside an emoji or accent.
        static string Clean(string? text) => text?.Replace('\0', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim() ?? "";
        static string Fit(string text, int limit)
        {
            if (text.Length <= limit) return text;
            var end = 0;
            while (end < text.Length)
            {
                var next = end + StringInfo.GetNextTextElementLength(text.AsSpan(end));
                if (next >= limit) break;
                end = next;
            }
            return text[..end].TrimEnd() + "…";
        }

        var name = Clean(title);
        var detail = Clean(hint);
        if (name.Length == 0) return detail.Length == 0 ? "Melos" : Fit(detail, 127);
        var credit = Clean(artist);
        var secondLine = detail is "" or "Melos" ? "" : "\n" + Fit(detail, 56);
        var available = 127 - secondLine.Length;
        if (credit.Length == 0 || string.Equals(credit, name, StringComparison.OrdinalIgnoreCase))
            return Fit(name, available) + secondLine;
        var by = Fit(credit, Math.Max(available / 3, available - name.Length - 3));
        return Fit(name, available - by.Length - 3) + " - " + by + secondLine;
    }

    private void RefreshTooltip(bool force = false)
    {
        var text = _trackHidden
            ? FormatTooltip(null, null, _audioHint)
            : FormatTooltip(_trackTitle, _trackArtist, _audioHint);
        if (!force && text == _tooltipText) return;
        _tooltipText = text;
        if (!_isAdded || (!force && HasTrackPreview))
        {
            return;
        }

        var data = CreateData();
        data.uFlags = TooltipFlags;
        _ = NativeMethods.ShellNotifyIcon(NativeMethods.NIM_MODIFY, ref data);
    }

    private long? _rightPressAt;

    internal static bool ContextFromKeyboard(nint packedPoint, long? rightPressAt, long now) =>
        unchecked((int)packedPoint.ToInt64()) == -1 || !rightPressAt.HasValue || now - rightPressAt.Value is < 0 or > 5000;

    private IntPtr WindowHook(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (!_disposed && _taskbarCreatedMessage != 0 && unchecked((uint)message) == _taskbarCreatedMessage)
        {
            _retryCount = 0;
            _isAdded = false;
            _bounds.Invalidate();
            OnApplicationIconChanged();
            AddIcon();
            ShellRestarted?.Invoke(this, EventArgs.Empty);
            return IntPtr.Zero;
        }

        if (TaskbarHostMessagePolicy.IsEnvironmentChange(message) || message == TaskbarHostMessagePolicy.WmSettingChange)
        {
            TooltipClosing?.Invoke();
            _bounds.Invalidate();
            if (_trayIcon?.PixelSize != AppIconService.GetTrayIconPixelSize())
            {
                OnApplicationIconChanged();
            }
        }

        if (message != CallbackMessage)
        {
            return IntPtr.Zero;
        }

        var notification = unchecked((int)(lParam.ToInt64() & 0xFFFF));
        if (notification is NativeMethods.NIN_POPUPCLOSE or NativeMethods.WM_LBUTTONDOWN or
            NativeMethods.WM_RBUTTONDOWN or NativeMethods.NIN_SELECT or NativeMethods.NIN_KEYSELECT or NativeMethods.WM_CONTEXTMENU)
            TooltipClosing?.Invoke();
        if (notification == NativeMethods.NIN_POPUPOPEN)
        {
            _bounds.Invalidate();
        }

        if (notification == NativeMethods.WM_RBUTTONDOWN) _rightPressAt = Environment.TickCount64;
        if (notification is NativeMethods.NIN_SELECT or NativeMethods.NIN_KEYSELECT)
        {
            MemoryPruneCoordinator.Current?.RecoverMissedDisplayOn();
            _rightPressAt = null;
            LeftClicked?.Invoke(notification == NativeMethods.NIN_KEYSELECT);
            handled = true;
        }
        else if (notification == NativeMethods.WM_CONTEXTMENU)
        {
            bool keyboard = ContextFromKeyboard(wParam, _rightPressAt, Environment.TickCount64);
            _rightPressAt = null;
            ContextMenuRequested?.Invoke(keyboard);
            handled = true;
        }
        else if (notification == NativeMethods.NIN_POPUPOPEN)
        {
            TooltipOpening?.Invoke(this, EventArgs.Empty);
        }
        else if (notification == NativeMethods.NIN_BALLOONUSERCLICK)
        {
            NotificationClicked?.Invoke(this, EventArgs.Empty);
            handled = true;
        }

        return IntPtr.Zero;
    }

    /// <summary>
    /// 取当前主题对应的托盘图标。
    ///
    /// 旧实现是从 exe 的 Win32 图标资源里抽一份：那份图标是静态的，在深色任务栏上永远看不清，而通知区域本身就有浅色与
    /// 深色两套。现在图标由 <see cref="AppIconService"/> 按主题给出，主题变化时由 <see cref="OnApplicationIconChanged"/>
    /// 换成另一套。
    /// Takes the tray icon for the current theme. The previous implementation extracted the executable's static Win32 icon: that one
    /// can never be read on a dark taskbar, and the notification area itself comes in a light and a dark set. The icon is now
    /// supplied by <see cref="AppIconService"/> per theme, and <see cref="OnApplicationIconChanged"/> swaps it when the theme moves.
    /// </summary>
    private void LoadApplicationIcon()
    {
        _trayIcon?.Dispose();
        _trayIcon = _appIconService.ResolveTrayIcon();
        _icon = _trayIcon?.Handle ?? IntPtr.Zero;
    }

    private void OnApplicationIconChanged()
    {
        if (_disposed)
        {
            return;
        }

        var next = _appIconService.ResolveTrayIcon();
        if (next is null)
        {
            // 解析失败就继续用当前图标：托盘留成空白比图标旧一点糟得多。
            // Resolution failed, so the current icon stays: a blank tray is far worse than a slightly stale icon.
            return;
        }

        var previous = _trayIcon;
        _trayIcon = next;
        _icon = next.Handle;
        if (_isAdded)
        {
            // uFlags 必须写明这次要改的是图标：NIM_MODIFY 的 uFlags 是"改哪些字段"的位掩码，`CreateData` 不设它
            // （只有 AddIcon 会设），留着 0 就等于告诉 Shell"什么都不用改"，调用返回成功而托盘图标一动不动。
            // uFlags has to name the field being changed: for NIM_MODIFY it is a bitmask of what to update, and `CreateData`
            // leaves it unset (only AddIcon sets it). Leaving it at 0 tells the Shell "change nothing": the call succeeds and the
            // tray icon never moves.
            var data = CreateData();
            data.uFlags = NativeMethods.NIF_ICON;
            using var operation = new UiFreezeWatchdog.Operation("Tray.Icon");
            NativeMethods.ShellNotifyIcon(NativeMethods.NIM_MODIFY, ref data);
        }

        // 换图之后再释放旧句柄：Shell 读取的是本次调用时传进去的那一个。
        // The previous handle is released only after the swap: the Shell read the one handed to it in this call.
        previous?.Dispose();
    }

    // With version 4 the application supplies the popup. Keep the system
    // tooltip when idle so the regular audio instructions remain available.
    private uint TooltipFlags => NativeMethods.NIF_TIP | (HasTrackPreview ? 0u : NativeMethods.NIF_SHOWTIP);

    private void RetryRegistration(object? sender, EventArgs e)
    {
        _registrationRetry.Stop();
        if (_disposed || _isAdded) return;
        if (_trayIcon?.PixelSize != AppIconService.GetTrayIconPixelSize()) OnApplicationIconChanged();
        AddIcon();
    }

    private void AddIcon()
    {
        _registrationRetry.Stop();
        if (_disposed) return;
        var data = CreateData();
        data.uFlags = NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | TooltipFlags;
        _isAdded = NativeMethods.ShellNotifyIcon(NativeMethods.NIM_ADD, ref data);
        _bounds.Invalidate();
        if (!_isAdded)
        {
            Debug.WriteLine($"[ShellTrayIconService] Add failed: {Marshal.GetLastWin32Error()}");
            _registrationRetry.Interval = TimeSpan.FromMilliseconds(250 << Math.Min(7, _retryCount++));
            _registrationRetry.Start();
            return;
        }

        _retryCount = 0;
        data.uTimeoutOrVersion = NativeMethods.NOTIFYICON_VERSION_4;
        NativeMethods.ShellNotifyIcon(NativeMethods.NIM_SETVERSION, ref data);
    }

    private NativeMethods.NOTIFYICONDATA CreateData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATA>(),
        hWnd = _messageWindow.Handle,
        uID = IconId,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = _tooltipText,
        szInfo = string.Empty,
        szInfoTitle = string.Empty
    };

    /// <summary>
    /// 幂等移除通知图标、消息钩子和本服务拥有的原生图标句柄。
    /// Idempotently removes the notification icon, message hook, and native icon handle owned by this service.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _registrationRetry.Stop();
        _registrationRetry.Tick -= RetryRegistration;
        _bounds.Invalidate();
        if (_isAdded)
        {
            var data = CreateData();
            NativeMethods.ShellNotifyIcon(NativeMethods.NIM_DELETE, ref data);
            _isAdded = false;
        }

        _messageWindow.RemoveHook(WindowHook);
        _messageWindow.Dispose();
        _appIconService.IconChanged -= OnApplicationIconChanged;

        // 句柄属于 TrayIcon 所有权包，因此这里只释放包本身；再单独 DestroyIcon 会变成一次二次释放。
        // The handle belongs to the TrayIcon ownership wrapper, so only the wrapper is released here; a separate DestroyIcon call
        // would free it a second time.
        _trayIcon?.Dispose();
        _trayIcon = null;
        _icon = IntPtr.Zero;
    }
}
