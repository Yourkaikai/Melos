using System.Diagnostics;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AFMediaBar.Classes.Services;
using Dock = AFMediaBar.Classes.Services.TaskbarDockService.DockBinding;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarWindow
{
    // BUG-1465. Only sample the playing WPF control while the corresponding
    // surface is actually shown. No dispatcher work or retained image at rest.
    private DispatcherTimer? _menuPlaybackTimer;
    private RenderTargetBitmap? _menuBitmap;
    private byte[]? _menuPixels;
    private long _menuSettleUntil;
    private bool _menuRefreshFailed;

    internal static int MenuIntervalMs(int budgetHz, double renderMs) =>
        Math.Max(1000 / Math.Clamp(budgetHz, 8, 20), (int)Math.Clamp(Math.Ceiling(renderMs * 4), 0, 200));

    private void StopMenuPlayback()
    {
        if (_menuPlaybackTimer is { } timer)
        {
            timer.Stop();
            timer.Tick -= RefreshMenuPlayback;
            _menuPlaybackTimer = null;
        }
        _menuBitmap = null;
        _menuPixels = null;
        _menuSettleUntil = 0;
        _menuRefreshFailed = false;
    }

    private void ScheduleMenuPlayback(bool settle)
    {
        if (!HoldingShell || _menuFrame is not { IsShowing: true } || _coveredCrop == null ||
            _menuRefreshFailed || HostUnavailable) return;
        // A pause, seek or change of track may finish a short cross-fade.
        if (settle) _menuSettleUntil = Environment.TickCount64 + 420;
        if (_menuPlaybackTimer != null || (!settle && !_lastSnapshot.IsPlaying)) return;
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(MenuIntervalMs(HardwarePerformanceTierPolicy.CurrentBudget.SpectrumMaxHz, 0))
        };
        _menuPlaybackTimer = timer;
        timer.Tick += RefreshMenuPlayback;
        timer.Start();
    }

    private void RefreshMenuPlayback(object? sender, EventArgs args)
    {
        if (_menuPlaybackTimer is not { } timer || timer != sender) return;
        if (_independentDock is not { } dock || !_shellBand.Holds(dock) ||
            _menuFrame is not { IsShowing: true } session || _coveredCrop is not { } frame ||
            !CanDrawMenuFrame(dock))
        {
            StopMenuPlayback();
            return;
        }

        // Skip busy frames. The previous write must be acknowledged before
        // the same buffer can be reused, even when the pipe writer is delayed.
        if (_renderingMenuFrame || !session.CanRefresh) return;
        bool settled = !_lastSnapshot.IsPlaying && Environment.TickCount64 >= _menuSettleUntil;
        if (!TryReadFrame(dock, out var verified) || frame != verified ||
            !TaskbarDockService.IsTrayElevatedBand(dock.Tray, dock.Child))
        {
            StopMenuPlayback();
            QueueDockOrderRepair(dock);
            return;
        }

        long start = Stopwatch.GetTimestamp();
        _renderingMenuFrame = true;
        try
        {
            _menuPixels ??= new byte[frame.ByteCount];
            _menuBitmap ??= new RenderTargetBitmap(frame.Width, frame.Height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            var update = RenderMenuFrame(WidgetCanvas, frame, _menuBitmap, _menuPixels);
            if (update != null && timer == _menuPlaybackTimer && _menuFrame == session &&
                _shellBand.Holds(dock) && TryReadFrame(dock, out var current) && current == frame)
                session.TryRefresh(frame, update);
        }
        catch (Exception)
        {
            // A detached visual must not create an exception loop or affect the player.
            StopMenuPlayback();
            _menuRefreshFailed = true;
            ReportFrame("Failed");
            return;
        }
        finally { _renderingMenuFrame = false; }
        if (timer != _menuPlaybackTimer) return;
        if (settled) StopMenuPlayback();
        else
        {
            var interval = TimeSpan.FromMilliseconds(MenuIntervalMs(HardwarePerformanceTierPolicy.CurrentBudget.SpectrumMaxHz,
                Stopwatch.GetElapsedTime(start).TotalMilliseconds));
            if (timer.Interval != interval) timer.Interval = interval;
        }
    }
}
