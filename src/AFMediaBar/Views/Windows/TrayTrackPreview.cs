using System.Windows.Interop;
using System.Windows.Threading;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Views.Windows;

// This preview has no controls. The icon keeps wheel input and all menu gestures.
internal sealed class TrayTrackPreview : IDisposable
{
    private readonly ShellTrayIconService _tray;
    private readonly MediaSessionService _media;
    private Window? _window;
    private Window? _retiring;
    private bool _suspended;

    internal void SetSuspended(bool suspended)
    {
        _suspended = suspended;
        if (!suspended) return;
        _retiring?.Close();
        Dismiss();
    }
    private TrayPreviewContent? _content;
    private TrayIconBounds _anchor;
    private int _request;
    private bool _disposed;
    private readonly DispatcherTimer _guard = new() { Interval = TimeSpan.FromMilliseconds(180) };

    internal TrayTrackPreview(ShellTrayIconService tray, MediaSessionService media)
    {
        _tray = tray;
        _media = media;
        tray.TooltipOpening += Open;
        tray.TooltipClosing += Dismiss;
        tray.ShellRestarted += Restarted;
        tray.EnableTrackPreview(true);
        _guard.Tick += CheckPointer;
    }

    private void Restarted(object? sender, EventArgs e) => Dismiss();

    private async void Open(object? sender, EventArgs e)
    {
        if (_disposed || _suspended || !_tray.HasTrackPreview || _window != null || !NativeMethods.GetCursorPos(out var start)) return;
        _retiring?.Close();
        int request = ++_request;
        try
        {
            // Let Explorer finish its notification before asking it for icon bounds.
            await Dispatcher.Yield(DispatcherPriority.Input);
            if (_disposed || request != _request || !_tray.HasTrackPreview) return;
            var area = await _tray.ReadInteractionBoundsAsync(out _);
            if (_disposed || request != _request || !_tray.HasTrackPreview ||
                _media.CurrentSnapshot is not { IsConnected: true } song ||
                !NativeMethods.GetCursorPos(out var cursor)) return;
            var anchor = area ?? new TrayIconBounds(start.X - 12, start.Y - 12, start.X + 12, start.Y + 12);
            if (anchor.Contains(cursor.X, cursor.Y)) Show(song, anchor, request);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or
                                       OperationCanceledException or System.Windows.Markup.XamlParseException)
        {
            if (request != _request) return;
            Dismiss();
            _tray.EnableTrackPreview(false);
            AppLogService.Current?.Info("Tray", $"Track preview unavailable: {ex.GetType().Name}");
        }
    }

    private void Show(MediaSnapshot song, TrayIconBounds anchor, int request)
    {
        _anchor = anchor;
        _content = new TrayPreviewContent { Opacity = 0 };
        _content.UpdateSong(song);
        var window = _window = CreateWindow(_content);
        PreparePassiveWindow(window);
        if (request != _request) return;
        window.Show();
        if (request != _request) return;
        TaskbarPopupPlacement.PositionFlyout(window, _content, _anchor, window.Width, window.Height, alignRight: false);
        if (request != _request) return;
        _tray.WheelFeedbackChanged += UpdateHint;
        UpdateHint();
        _content.Reveal();
        _media.SnapshotChanged += OnSongChanged;
        _guard.Start();
    }

    // WPF UI's implicit Window style forces 460×320 minimums, leaving a large
    // invisible margin between the surface and the notification icon.
    internal static Window CreateWindow(FrameworkElement content)
    {
        var window = new Window
        {
            Style = null, MinWidth = 0, MinHeight = 0,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            Focusable = false, ShowInTaskbar = false,
            AllowsTransparency = true, Background = System.Windows.Media.Brushes.Transparent,
            IsHitTestVisible = false, Topmost = true, Width = content.Width, Height = content.Height,
            Content = content
        };
        // WPF can activate a passive flyout during its first mixed-DPI placement.
        // Install the same scoped guard as the other passive windows before Show.
        WindowHelper.SetNoActivate(window);
        return window;
    }

    internal static void PreparePassiveWindow(Window window)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        var style = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE,
            style | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TRANSPARENT);
    }

    private void UpdateHint() => _content?.ShowFeedback(_tray.WheelFeedback);

    private void OnSongChanged(object? sender, MediaSnapshot song)
    {
        if (!song.IsConnected || string.IsNullOrWhiteSpace(song.Title)) Dismiss();
        else _content?.UpdateSong(song);
    }

    private void CheckPointer(object? sender, EventArgs e)
    {
        // Some Explorer restarts and overflow menus do not send NIN_POPUPCLOSE.
        if (!NativeMethods.GetCursorPos(out var cursor) || !_anchor.Contains(cursor.X, cursor.Y))
            Dismiss();
    }

    private void Dismiss()
    {
        _request++;
        if (_window is not { } window) return;
        _guard.Stop();
        _tray.WheelFeedbackChanged -= UpdateHint;
        _tray.ClearWheelFeedback();
        _media.SnapshotChanged -= OnSongChanged;
        _window = null;
        _content = null;
        if (!_disposed && !_suspended && window.Content is TrayPreviewContent content)
        {
            _retiring = window;
            window.Closed += (_, _) => { if (_retiring == window) _retiring = null; };
            content.Retire(window);
        }
        else window.Close();
    }

    public void Dispose()
    {
        _disposed = true;
        _retiring?.Close();
        _tray.TooltipOpening -= Open;
        _tray.TooltipClosing -= Dismiss;
        _tray.ShellRestarted -= Restarted;
        _tray.EnableTrackPreview(false);
        _guard.Tick -= CheckPointer;
        Dismiss();
    }
}
