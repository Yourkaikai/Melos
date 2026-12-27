using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Interop;
using System.Drawing;
using System.Runtime.InteropServices;

namespace AFMediaBar.Classes.Services;

internal static class SodaFavorite
{
    internal static bool Supports(MediaSnapshot track) => track.IsConnected &&
        !string.IsNullOrWhiteSpace(track.Title) &&
        MediaSourceKindPolicy.MatchesSourceId(track.SourceId, MediaSourceKindPolicy.SodaMusicIdFragments);

    // A paused footer or the final clock tick can still belong to the outgoing track.
    internal static bool CanReadPassively(MediaSnapshot? track) =>
        track is { IsConnected: true, IsPlaying: true, IsPlaybackChanging: false } &&
        (track.Duration <= 0 || track.Position < track.Duration - 0.5);

    internal static async Task<bool?> ApplyAsync(MediaSnapshot track, bool? target, CancellationToken token)
    {
        if (!Supports(track)) return null;
        Task<SodaClientReading?> Read(bool? desired, bool? confirmation = null, Action<int>? deferRead = null) =>
            PlayerWindowAccess.ReadBoundedAsync<SodaClientReading>(SodaClientControls.SharedAccess,
                current =>
                {
                    // Check after entering the shared reader slot, including a hover
                    // queued while the command was still in flight. Do not hold the
                    // slot asleep if a later command is waiting.
                    if (deferRead is not null && SodaClientControls.PassiveReadDelay() is > 0 and var delay)
                    {
                        deferRead(delay);
                        return Task.FromResult<SodaClientReading?>(null);
                    }
                    return Task.FromResult(SodaClientControls.Favorite(track, desired, current, confirmation,
                        deferRead: deferRead));
                },
                token, TimeSpan.FromSeconds(2));
        if (!target.HasValue && SodaClientControls.PassiveReadDelay() is > 0 and var delay)
            await Task.Delay(delay, token).ConfigureAwait(false);
        if (!target.HasValue)
            return (await ReadWhenReadyAsync(defer => Read(null, deferRead: defer), token).ConfigureAwait(false))?.Liked;
        var before = (await Read(target).ConfigureAwait(false))?.Liked;
        if (!before.HasValue || before == target) return before;
        // Soda starts the heart animation optimistically. Its own success message appears
        // only after the request finishes; a sign-in prompt or network error cannot confirm it.
        bool confirmed = false;
        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(250, token).ConfigureAwait(false);
            var current = await Read(null, confirmed ? null : target).ConfigureAwait(false);
            if (current is null) return null;
            confirmed |= current.Confirmed;
            if (confirmed && current.Liked == target) return target;
        }
        return null;
    }

    // A cold process, renderer replacement and command repaint can all defer the same
    // passive read. Retry only explicit deferrals, never a failed read or write.
    internal static async Task<SodaClientReading?> ReadWhenReadyAsync(
        Func<Action<int>, Task<SodaClientReading?>> read, CancellationToken token)
    {
        long until = Environment.TickCount64 + 7500;
        for (int pass = 0; pass < 6; ++pass)
        {
            token.ThrowIfCancellationRequested();
            int defer = 0;
            var result = await read(ms => defer = ms).ConfigureAwait(false);
            if (defer <= 0 || result is not null) return result;
            if (pass == 5 || Environment.TickCount64 + defer > until) return null;
            await Task.Delay(defer, token).ConfigureAwait(false);
        }
        return null;
    }

    // The expanded 3.9 player draws this particular button from a sprite. Read only
    // the named current-song button in the player's own window, even when it is covered.
    internal static bool? ReadPlayerIcon(nint host, int x, int y, int width, int height, int pid, CancellationToken token)
    {
        if (width < 12 || height < 12 || !NativeMethods.IsWindowVisible(host) || NativeMethods.IsIconic(host) ||
            !NativeMethods.GetWindowRect(host, out var bounds)) return null;
        x -= bounds.Left;
        y -= bounds.Top;
        if (x < 0 || y < 0 || x + width > bounds.Right - bounds.Left || y + height > bounds.Bottom - bounds.Top ||
            (long)(x + width) * (y + height) > 12_000_000) return null;
        try
        {
            using var bitmap = new Bitmap(x + width, y + height);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                var dc = graphics.GetHdc();
                try
                {
                    if (!BackgroundPlayerWindow.Responsive(host, pid) || token.IsCancellationRequested ||
                        !PrintWindow(host, dc, 2)) return null;
                }
                finally { graphics.ReleaseHdc(dc); }
            }

            bool? Pixel(int horizontal, int vertical)
            {
                var color = bitmap.GetPixel(x + width * horizontal / 100, y + height * vertical / 100);
                if (color.R > 245 && color.G > 245 && color.B > 245) return false;
                if (color.R > 245 && color.G < 12 && color.B is >= 88 and <= 112) return true;
                return null;
            }

            // Both lobes and the center must agree, with the surrounding corners outside
            // that color. Dialogs, missing renders and intermediate animation frames do not match.
            var center = Pixel(50, 50);
            return center.HasValue && Pixel(31, 37) == center && Pixel(69, 37) == center &&
                Pixel(10, 88) != center && Pixel(90, 88) != center ? center : null;
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException or InvalidOperationException or OutOfMemoryException)
        {
            return null;
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(nint hwnd, nint hdc, uint flags);
}
