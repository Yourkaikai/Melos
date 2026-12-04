using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using AFMediaBar.Classes.Models;
using Windows.Media.Control;
using static AFMediaBar.Classes.Services.BackgroundPlayerWindow;

namespace AFMediaBar.Classes.Services;

internal static class QQMusicProgress
{
    private static readonly SemaphoreSlim Gate = new(1);
    private static readonly object SupportGate = new();
    private static (QQMusicProcessRecovery.Owner Owner, bool Supported)? _support;

    internal static bool Supports(QQMusicProcessRecovery.Owner owner)
    {
        lock (SupportGate)
        {
            if (_support is { } cached && cached.Owner == owner) return cached.Supported;
            try
            {
                using var process = Process.GetProcessById(owner.Pid);
                if (!IsOwner(process, owner) || process.MainModule?.FileName is not { } executable) return false;
                var version = FileVersionInfo.GetVersionInfo(executable);
                var supported = version.FileMajorPart == 22 && version.FileMinorPart == 82 &&
                    string.Equals(version.OriginalFilename, "QQMusic.exe", StringComparison.OrdinalIgnoreCase) &&
                    version.CompanyName?.Contains("Tencent", StringComparison.OrdinalIgnoreCase) == true;
                _support = (owner, supported);
                return supported;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    internal static async Task<bool?> TrySeekAsync(MediaSnapshot snapshot, double positionSeconds,
        QQMusicProcessRecovery.Owner owner, GlobalSystemMediaTransportControlsSession session, Func<bool> stillSelected,
        Action<QQMusicTrackTimeline.Reading>? onConfirmed = null)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() => SeekAsync(snapshot, positionSeconds, owner, session, stillSelected, onConfirmed))
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException or
                                   Win32Exception or ArgumentException or UnauthorizedAccessException)
        {
            return Skip($"client lookup failed ({ex.GetType().Name})");
        }
        finally { Gate.Release(); }
    }

    private static async Task<bool?> SeekAsync(MediaSnapshot snapshot, double positionSeconds,
        QQMusicProcessRecovery.Owner owner, GlobalSystemMediaTransportControlsSession session, Func<bool> stillSelected,
        Action<QQMusicTrackTimeline.Reading>? onConfirmed)
    {
        if (session.SourceAppUserModelId != QQMusicPlaybackMonitor.SourceId || !double.IsFinite(positionSeconds) ||
            !Supports(owner) || !stillSelected()) return Skip("client or selection unavailable");
        using var process = Process.GetProcessById(owner.Pid);
        if (!IsOwner(process, owner)) return Skip("client restarted");

        var window = QQMusicPlaybackMode.FindPlayer(out var processId);
        var track = QQMusicTrackPreview.Track.From(snapshot.Title, snapshot.Artist);
        bool HasTrack() => QQMusicTrackPreviewWindow.Read(window, owner.Pid) == track;
        if (owner.Pid != processId || !HasTrack()) return Skip("window or recording changed");

        using var background = TryOpen(window, processId);
        if (background is null) return Skip("window unavailable");
        if (background.NeedsLayout) await Task.Delay(150).ConfigureAwait(false);
        bool CanSend() => stillSelected() && HasTrack() && IsOwner(process, owner);
        if (!CanSend()) return Skip("selection changed during layout");

        // Locate the native time row before reading the dispatch clock. QQ may
        // advance by several seconds during a cross-process accessibility query.
        var resolved = FindBar(window, snapshot.Duration);
        if (resolved is null && CanSend() && QQMusicPlaybackModeMenu.RevealControls(window, processId))
        {
            // In song details, QQ slides the whole footer out of the window.
            // Read the actual control again after revealing it without moving the cursor.
            await Task.Delay(240).ConfigureAwait(false);
            resolved = FindBar(window, snapshot.Duration);
        }
        if (resolved is not { } bar) return Skip("seek row unavailable after layout check");
        if (!CanSend()) return Skip("selection changed before seek");
        var timeline = session.GetTimelineProperties();
        var position = (timeline.Position - timeline.StartTime).TotalSeconds;
        var duration = (timeline.EndTime - timeline.StartTime).TotalSeconds;
        var playback = session.GetPlaybackInfo()?.PlaybackStatus;
        if (duration <= 0 || Math.Abs(duration - snapshot.Duration) > 1 ||
            playback is not (GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused or
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)) return Skip("player timeline unavailable");
        var target = Math.Clamp(positionSeconds, 0, duration);
        var paused = playback == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused;
        var dispatchedAt = DateTimeOffset.UtcNow;
        var projectedPosition = QQMusicSeekConfirmation.Project(position, timeline.LastUpdatedTime, dispatchedAt, !paused, duration);
        var nativePosition = QQMusicSeekConfirmation.ResolveOrigin(projectedPosition, bar.Elapsed);
        if (timeline.LastUpdatedTime != default && nativePosition == projectedPosition &&
            Math.Abs(projectedPosition - target) < 0.2 && HasTrack())
        {
            onConfirmed?.Invoke(new(position, duration, timeline.LastUpdatedTime));
            return true;
        }

        // Click the requested point directly. A drag whose initial point comes
        // from an old SMTC clock can first jump to that unrelated position.
        var point = bar.PositionAt(target / duration);
        var previousDpi = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(window));
        bool pressed, released;
        try
        {
            if (!CanSend()) return Skip("selection changed before click");
            pressed = SendPointer(window, 0x201, 1, point, bar.Y);
            released = SendPointer(window, 0x202, 0, point, bar.Y);
        }
        finally { if (previousDpi != 0) SetThreadDpiAwarenessContext(previousDpi); }

        try
        {
            var pauseRestored = false;
            for (var attempt = 0; attempt < 50; attempt++)
            {
                await Task.Delay(35).ConfigureAwait(false);
                if (!HasTrack() || !IsOwner(process, owner)) return Unconfirmed("recording changed after click");

                // QQ starts playback after a drag while paused. Restore pause on the
                // same recording before the command reports completion.
                var currentStatus = session.GetPlaybackInfo()?.PlaybackStatus;
                if (paused && currentStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing && !pauseRestored)
                {
                    pauseRestored = true;
                    await QQMusicTransport.TryLaunchAsync("/playcontrol", "pause",
                        client => IsOwner(client, owner) && HasTrack()).ConfigureAwait(false);
                    continue;
                }

                var readback = session.GetTimelineProperties();
                var actual = (readback.Position - readback.StartTime).TotalSeconds;
                var actualDuration = (readback.EndTime - readback.StartTime).TotalSeconds;
                if (currentStatus != playback || Math.Abs(actualDuration - duration) > 1 || !HasTrack() ||
                    !QQMusicSeekConfirmation.IsConfirmed(nativePosition, target, duration, !paused, dispatchedAt,
                        timeline.LastUpdatedTime, actual, readback.LastUpdatedTime, bar.Width - 1)) continue;

                onConfirmed?.Invoke(new(actual, actualDuration, readback.LastUpdatedTime));
                return true;
            }
            return Unconfirmed($"no matching readback for {target:F2}s (down={pressed}, up={released})");
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or Win32Exception)
        {
            // The click was already attempted, so repeating it through SMTC is unsafe.
            return Unconfirmed($"readback failed ({ex.GetType().Name})");
        }
    }

    private static Bar? FindBar(nint window, double duration)
    {
        // TXGui's child accessibility boxes are in the player window's DPI
        // context, which can differ from the physical top-level UIA bounds.
        var previousDpi = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(window));
        try
        {
            var element = AutomationElement.FromHandle(window);
            var total = FormatClock(duration);
            var condition = new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
                new OrCondition(new PropertyCondition(AutomationElement.NameProperty, " " + total),
                    new PropertyCondition(AutomationElement.NameProperty, total)));
            var matches = element.FindAll(TreeScope.Descendants, condition);
            var origin = new Point();
            if (!ClientToScreen(window, ref origin) || !GetClientRect(window, out var client)) return null;
            var walker = TreeWalker.ControlViewWalker;
            Bar? bar = null;
            foreach (AutomationElement clock in matches)
            {
                // The TXGui slider is an anonymous pane between two clock texts.
                var group = walker.GetPreviousSibling(clock);
                var elapsed = group is null ? null : walker.GetPreviousSibling(group);
                if (group?.Current.ControlType != ControlType.Pane || elapsed?.Current.ControlType != ControlType.Text ||
                    !TryParseClock(elapsed.Current.Name, out var seconds) || seconds > duration)
                    continue;

                var control = walker.GetFirstChild(group);
                if (control?.Current.ControlType != ControlType.Pane || !string.IsNullOrEmpty(control.Current.Name) ||
                    control.Current.IsOffscreen)
                    continue;
                var bounds = control.Current.BoundingRectangle;
                var x = (int)Math.Round(bounds.Left - origin.X);
                var y = (int)Math.Round(bounds.Top + bounds.Height / 2 - origin.Y);
                var width = (int)Math.Round(bounds.Width);
                // Other rows can contain same-duration song labels. The player
                // controls are a single footer row with the clock at either end.
                var first = elapsed.Current.BoundingRectangle;
                var last = clock.Current.BoundingRectangle;
                var rowY = bounds.Top + bounds.Height / 2;
                if (x < 0 || width < 100 || x + width > client.Right || y < client.Bottom * 0.75 || y >= client.Bottom ||
                    first.Right > bounds.Left || last.Left < bounds.Right ||
                    rowY < first.Top || rowY > first.Bottom || rowY < last.Top || rowY > last.Bottom)
                    continue;
                if (bar.HasValue) return null;
                // The TXGui control's bounds include the space for the thumb to
                // extend past both ends of its track. Drag between the thumb centers.
                var inset = (int)Math.Round(6 * GetDpiForWindow(window) / 96d);
                bar = new Bar(x + inset, y, width - 2 * inset, seconds);
            }
            return bar;
        }
        finally
        {
            if (previousDpi != 0) SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    private static bool IsOwner(Process process, QQMusicProcessRecovery.Owner owner) =>
        process.Id == owner.Pid && !process.HasExited && process.StartTime == owner.Started;

    private static bool? Skip(string reason)
    {
        AppLogService.Current?.Info("QQSeek", $"Skipped: {reason}");
        return null;
    }

    private static bool Unconfirmed(string reason)
    {
        AppLogService.Current?.Info("QQSeek", $"Unconfirmed: {reason}");
        return false;
    }

    private static string FormatClock(double seconds) => string.Create(CultureInfo.InvariantCulture,
        $"{(int)seconds / 60:00}:{(int)seconds % 60:00}");

    private static bool TryParseClock(string value, out int seconds)
    {
        var parts = value.Trim().Split(':');
        seconds = 0;
        if (parts.Length != 2 || !int.TryParse(parts[0], out var minutes) || minutes is < 0 or > 1440 ||
            !int.TryParse(parts[1], out var remainder) || remainder is < 0 or >= 60) return false;
        seconds = minutes * 60 + remainder;
        return true;
    }

    private readonly record struct Bar(int X, int Y, int Width, int Elapsed)
    {
        internal int PositionAt(double fraction) => X + (int)Math.Round((Width - 1) * Math.Clamp(fraction, 0, 1));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint window, ref Point point);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")]
    private static extern nint GetWindowDpiAwarenessContext(nint window);
}
