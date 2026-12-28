using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using Pixel = System.Drawing.Point;

namespace AFMediaBar.Classes.Services.Layout;

// The taskbar host outlives each brief window. Keep only the displayed
// identity so artwork, seek, reconnect and resume cannot replay the notice.
internal sealed class GameTrackNotice
{
    internal const int DurationMs = 4000;
    private nint _owner;
    private string? _source, _title, _artist;
    internal long HideAt { get; private set; }

    internal bool Observe(nint owner, MediaSnapshot track, long now)
    {
        if (owner == 0 || !track.IsConnected || !track.IsPlaying || string.IsNullOrWhiteSpace(track.Title))
            return false;
        var source = string.IsNullOrWhiteSpace(track.SourceId) ? track.SourceName : track.SourceId;
        if (owner != _owner || !string.Equals(_source, source, StringComparison.OrdinalIgnoreCase) ||
            _title != track.Title || (!string.IsNullOrWhiteSpace(_artist) &&
            !string.IsNullOrWhiteSpace(track.Artist) && _artist != track.Artist))
        {
            _owner = owner;
            _source = source;
            _title = track.Title;
            _artist = track.Artist;
            HideAt = now + DurationMs;
        }
        else if (!string.IsNullOrWhiteSpace(track.Artist)) _artist = track.Artist;
        return now < HideAt;
    }

    internal void Reset()
    {
        _owner = 0;
        _source = _title = _artist = null;
        HideAt = 0;
    }
}

internal static class GameCapsuleGesture
{
    // These presets live in the existing drag coordinate space. A drag to an
    // arbitrary point stays there until the user explicitly selects a preset.
    private static readonly FullscreenCapsulePosition?[] Anchors =
        [null, new(0, 0), new(.5, 0), new(1, 0), new(0, 1), new(1, 1)];

    internal static int PositionChoice(FullscreenCapsulePosition? position)
    {
        int index = Array.IndexOf(Anchors, position);
        return index < 0 ? Anchors.Length : index;
    }

    internal static bool TrySelectPosition(int index, out FullscreenCapsulePosition? position)
    {
        bool valid = (uint)index < Anchors.Length;
        position = valid ? Anchors[index] : null;
        return valid;
    }

    internal static bool ShouldDock(int clickCount, int resizeEdge, bool onPlaybackButton) =>
        clickCount == 2 && resizeEdge == 0 && !onPlaybackButton;

    internal enum PressIntent { Wait, Lift, Release }

    // The press timer and pointer events must agree even when a cold window creation
    // delays the timer. Leave a small diagonal dead band before committing a tray move.
    internal static PressIntent ResolvePress(Pixel origin, Pixel point, TaskbarEdge edge, double dpi, long elapsed)
    {
        if (elapsed >= CapsuleCardGesture.HoldMs) return PressIntent.Lift;
        double scale = Math.Max(1, dpi);
        double dx = (point.X - origin.X) / scale, dy = (point.Y - origin.Y) / scale;
        double inward = edge switch
        {
            TaskbarEdge.Top => dy, TaskbarEdge.Left => dx, TaskbarEdge.Right => -dx, _ => -dy
        };
        double along = Math.Abs(edge is TaskbarEdge.Left or TaskbarEdge.Right ? dy : dx);
        bool folding = elapsed >= CapsuleCardGesture.PressMs;
        if (inward >= 4 && (inward >= along || (folding && along < 8))) return PressIntent.Lift;
        if (along < 4 && Math.Abs(inward) < 4) return PressIntent.Wait;
        if (along < 8 && Math.Abs(inward) < 8 && (folding || inward > along * .5))
            return PressIntent.Wait;
        return PressIntent.Release;
    }

    // While held, the same capsule can bridge a real horizontal seam.
    // Reserve the gutter for the outer edges and for the final drop.
    internal static Rect DragBounds(Rect display, IReadOnlyList<MonitorUtil.MonitorInfo> screens,
        double top, double height)
    {
        double left = display.Left, right = display.Right;
        for (int i = 0; i < screens.Count; i++)
        {
            var neighbor = screens[i].monitorArea;
            if (neighbor.Top > top || neighbor.Bottom < top+height) continue;
            if (neighbor.Right == display.Left) left = neighbor.Left;
            if (neighbor.Left == display.Right) right = neighbor.Right;
        }
        return new Rect(left,display.Top,right-left,display.Height);
    }

    internal static int FitWidth(double requested, Rect workArea, double dpi)
    {
        int available = Math.Max(1, (int)Math.Floor((workArea.Width - 2 * Math.Round(10 * dpi)) / dpi));
        return Math.Min(available, (int)Math.Round(Math.Clamp(requested,
            TaskbarExperienceSettings.MinimumFloatingCapsuleWidth, TaskbarExperienceSettings.MaximumFloatingCapsuleWidth)));
    }

    // Use the original rectangle on every move. Rounding the last delta instead
    // would accumulate drift at fractional DPI and lose small mouse movements.
    internal static Pixel ResizeOrigin(Pixel origin, Size before, Size after, int edge, Rect workArea, double dpi)
    {
        var point = new Pixel(origin.X + (edge < 0 ? (int)Math.Round((before.Width - after.Width) * dpi) : 0),
            origin.Y + (int)Math.Round((before.Height - after.Height) * dpi / 2));
        return Constrain(point, workArea, (int)Math.Ceiling(after.Width * dpi), (int)Math.Ceiling(after.Height * dpi), dpi);
    }

    // Store a fraction of the space the top-left corner can actually travel.
    // A corner then remains a corner even after a DPI, screen or width change.
    private static System.Drawing.Rectangle Travel(Rect display, int width, int height, double dpi)
    {
        int gutter = (int)Math.Round(10*dpi);
        int left = (int)display.Left+gutter, top = (int)display.Top+gutter;
        return new(left, top, Math.Max(0, (int)display.Right - width - gutter - left),
            Math.Max(0, (int)display.Bottom - height - gutter - top));
    }

    internal static Pixel Constrain(Pixel target, Rect display, int width, int height, double dpi)
    {
        var travel = Travel(display, width, height, dpi);
        return new(Math.Clamp(target.X, travel.Left, travel.Right), Math.Clamp(target.Y, travel.Top, travel.Bottom));
    }

    // Snap on release only. The pointer must be able to cross a monitor seam
    // uninterrupted, and docking/Focus gestures get first refusal.
    internal static Pixel SnapDesktop(Pixel point, Rect work, int width, int height, double dpi)
    {
        var range = Travel(work, width, height, dpi);
        double radius = 12 * dpi;
        int Snap(int value, int min, int max)
        {
            int inside = Math.Clamp(value, min, max);
            if (Math.Min(inside - min, max - inside) > radius) return inside;
            return inside - min <= max - inside ? min : max;
        }
        return new(Snap(point.X, range.Left, range.Right), Snap(point.Y, range.Top, range.Bottom));
    }

    internal static Pixel RestoreDesktop(DesktopCapsulePosition? saved, Rect work, int width, int height, double dpi) =>
        Restore(new(saved?.X ?? 1, saved?.Y ?? 1), work, width, height, dpi);

    internal static MonitorUtil.MonitorInfo DesktopScreen(IReadOnlyList<MonitorUtil.MonitorInfo> monitors,
        string? preferred, string? fallback)
    {
        // Do not persist this fallback. Reconnecting the preferred display restores its anchor.
        MonitorUtil.MonitorInfo best = default;
        int rank = 0;
        foreach (var screen in monitors)
        {
            if (screen.monitorArea.Width <= 0 || screen.monitorArea.Height <= 0) continue;
            int score = string.Equals(screen.deviceId, preferred, StringComparison.OrdinalIgnoreCase) ? 4 :
                string.Equals(screen.deviceId, fallback, StringComparison.OrdinalIgnoreCase) ? 3 :
                screen.isPrimary ? 2 : 1;
            if (score <= rank) continue;
            best = screen;
            rank = score;
        }
        return best;
    }

    internal static FullscreenCapsulePosition Remember(Pixel point, Rect display, int width, int height, double dpi,
        FullscreenCapsulePosition? previous)
    {
        var travel = Travel(display, width, height, dpi);
        return new(travel.Width == 0 ? previous?.X ?? .5 : Math.Clamp((point.X - travel.Left) / (double)travel.Width, 0, 1),
            travel.Height == 0 ? previous?.Y ?? 1 : Math.Clamp((point.Y - travel.Top) / (double)travel.Height, 0, 1));
    }

    internal static Pixel Restore(FullscreenCapsulePosition? saved, Rect display, int width, int height, double dpi)
    {
        var travel = Travel(display, width, height, dpi);
        if (saved is not { } anchor)
            return new(travel.Left + travel.Width / 2, Math.Max(travel.Top, (int)(display.Bottom - height - 44 * dpi)));
        return new(travel.Left + (int)Math.Round(travel.Width * anchor.X),
            travel.Top + (int)Math.Round(travel.Height * anchor.Y));
    }
}
