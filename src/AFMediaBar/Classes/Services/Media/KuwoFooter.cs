using System.Buffers;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using AFMediaBar.Classes.Interop;
using Point = System.Drawing.Point;

namespace AFMediaBar.Classes.Services;

internal sealed record KuwoFooter(bool Playing, Point Play, Point Previous, Point Next, bool? Liked, Point Heart)
{
    private static readonly object BitmapCacheGate = new();
    private static Bitmap? _cachedBitmap;
    private static int _cachedWidth;
    private static int _cachedHeight;

    // Kuwo 9.6 draws the footer itself and exposes only one MSAA client. Identify
    // the rendered controls in its own window before dispatching any pointer message.
    internal static KuwoFooter? Read(nint window)
    {
        if (!NativeMethods.IsWindowVisible(window) || NativeMethods.IsIconic(window) ||
            !IsWindowEnabled(window) || IsHungAppWindow(window) ||
            !NativeMethods.GetWindowRect(window, out var bounds)) return null;
        int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
        if (width < 550 || height < 160 || (long)width * height > 12_000_000) return null;
        double scale = Math.Clamp(NativeMethods.GetDpiForWindow(window) / 96.0, 1, 3);
        int rows = Math.Min(height, (int)Math.Ceiling(95 * scale));
        var pixels = ArrayPool<int>.Shared.Rent(width * rows);
        try
        {
            lock (BitmapCacheGate)
            {
                if (_cachedBitmap is null || _cachedWidth != width || _cachedHeight != height)
                {
                    _cachedBitmap?.Dispose();
                    _cachedBitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
                    _cachedWidth = width;
                    _cachedHeight = height;
                }

                using (var graphics = Graphics.FromImage(_cachedBitmap))
                {
                    var dc = graphics.GetHdc();
                    try
                    {
                        if (!PrintWindow(window, dc, 2))
                            return null;
                    }
                    finally
                    {
                        graphics.ReleaseHdc(dc);
                    }
                }

                var data = _cachedBitmap.LockBits(
                    new Rectangle(0, height - rows, width, rows),
                    ImageLockMode.ReadOnly,
                    PixelFormat.Format32bppRgb);
                try
                {
                    Marshal.Copy(data.Scan0, pixels, 0, width * rows);
                }
                finally
                {
                    _cachedBitmap.UnlockBits(data);
                }
            }

            return Locate(pixels, width, rows, scale, bounds.Left, bounds.Bottom - rows);
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException or InvalidOperationException or OutOfMemoryException)
        {
            lock (BitmapCacheGate)
            {
                _cachedBitmap?.Dispose();
                _cachedBitmap = null;
                _cachedWidth = 0;
                _cachedHeight = 0;
            }

            return null;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(pixels);
        }
    }

    private static KuwoFooter? Locate(int[] pixels, int width, int rows, double scale, int left, int top)
    {
        int D(int logical) => (int)Math.Round(logical * scale);
        int At(int x, int y) => pixels[y * width + x] & 0xffffff;
        bool Accent(int c) => (c >> 16) > 220 && ((c >> 8) & 255) is > 150 and < 245 && (c & 255) < 65;
        bool Ink(int c) => (c >> 16) < 130 && ((c >> 8) & 255) < 130 && (c & 255) < 130;
        bool Red(int c) => (c >> 16) > 215 && ((c >> 8) & 255) < 150 && (c & 255) < 150;
        for (int y = Math.Max(D(12), rows - D(75)); y < rows - D(37); y++)
        {
            for (int x = Math.Max(width / 4, D(65)); x < Math.Min(3 * width / 4, width - D(65)); x++)
            {
                int P(int dx, int dy) => At(x + D(dx), y + D(dy));
                if (!Accent(P(-15, 0)) || !Accent(P(15, 0)) || !Accent(P(0, -12)) ||
                    !Ink(P(-4, 0)) || !Ink(P(4, 0)) || !Ink(P(-55, 0)) || !Ink(P(55, 0)) ||
                    !Ink(P(-60, -4)) || !Ink(P(60, -4)) ||
                    Ink(P(-56, -5)) || Ink(P(56, -5))) continue;
                bool playing = Accent(P(0, 0));
                if (!playing && (!Ink(P(0, 0)) || !Accent(P(5, -6)))) continue;
                if (playing && (!Ink(P(-4, -5)) || !Ink(P(5, -5)))) continue;

                var (liked, heart) = FindHeart(y + D(24));
                return new(playing, new(left + x, top + y), new(left + x - D(55), top + y),
                    new(left + x + D(55), top + y), liked, heart);
            }
        }
        return null;

        (bool?, Point) FindHeart(int expectedY)
        {
            // The playback footer has the heart immediately after the cover. Check the
            // lobes, both outer edges, tip, center and empty corners of the glyph.
            for (int y = expectedY - D(4); y <= expectedY + D(4); y++)
            for (int x = D(78); x <= D(120); x++)
            {
                int P(int dx, int dy) => At(x + D(dx), y + D(dy));
                int background = P(0, -10);
                if (background != P(-9, 7) || background != P(9, 7)) continue;
                bool liked = Red(P(0, 0));
                if (!liked && P(0, 0) != background) continue;
                bool Edge(int dx, int dy) => liked ? Red(P(dx, dy)) : Ink(P(dx, dy));
                if (Edge(-9, -3) && Edge(8, -3) && Edge(0, 7) && Edge(-5, -8) && Edge(4, -8))
                    return (liked, new(left + x, top + y));
            }
            return (null, default);
        }
    }

    internal static bool Click(nint window, Point point)
    {
        var client = new NativeMethods.POINT { X = point.X, Y = point.Y };
        return IsWindowEnabled(window) && NativeMethods.ScreenToClient(window, ref client) &&
            BackgroundPlayerWindow.SendPointer(window, 0x0201, 1, client.X, client.Y) &&
            BackgroundPlayerWindow.SendPointer(window, 0x0202, 0, client.X, client.Y);
    }

    [DllImport("user32")] private static extern bool PrintWindow(nint window, nint dc, int flags);
    [DllImport("user32")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32")] private static extern bool IsHungAppWindow(nint window);
}
