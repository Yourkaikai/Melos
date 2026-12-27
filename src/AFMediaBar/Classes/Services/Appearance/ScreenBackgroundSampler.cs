using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using AFMediaBar.Classes.Interop;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 在后台通过单次 BitBlt 从最终桌面合成结果中稀疏采样屏幕颜色，避免多次 GetPixel 反复阻塞 DWM 管线。
/// Sparsely samples screen colors from the final desktop composition on a background thread via a single BitBlt,
/// avoiding repeated per-pixel GetPixel stalls against the DWM pipeline.
/// </summary>
public sealed class ScreenBackgroundSampler
{
    private const int HorizontalSamples = 11;
    private const int VerticalSamples = 5;
    private const int MaxCaptureWidth = 1024;
    private const int MaxCaptureHeight = 256;

    internal readonly record struct TaskbarSurface(nint Host, nint Tray, Int32Rect? FloatingBounds = null);

    /// <summary>异步采样指定物理像素矩形。/ Asynchronously samples the specified physical-pixel rectangle.</summary>
    public Task<IReadOnlyList<Color>> SampleAsync(Int32Rect bounds, CancellationToken cancellationToken) =>
        SampleAsync(bounds, null, cancellationToken);

    internal Task<IReadOnlyList<Color>> SampleAsync(
        Int32Rect bounds, TaskbarSurface? taskbar, CancellationToken cancellationToken) =>
        // 取消是采样会话的正常代际切换，不应通过 Task.Run 的取消重载制造
        // OperationCanceledException 首次机会异常；采样循环会返回已收集的结果，
        // 上层再按代际丢弃它。
        // Cancellation is a normal generation switch, not an exceptional sampling failure.
        // Avoid Task.Run's cancellation overload and let the loop return partial samples;
        // the owning session discards stale generations afterwards.
        Task.Run(() => Sample(bounds, taskbar, cancellationToken));

    // A visible WPF host can be behind another window, even one in this process.
    // Exposed strips and holes in the capsule's region can hit the tray or its children.
    internal static bool CanSample(Int32Rect bounds, TaskbarSurface? taskbar,
        Func<NativeMethods.POINT, nint> windowAt, Func<nint, uint, nint> ancestor)
    {
        if (taskbar is not { } target)
            return true;
        if (target.FloatingBounds is { } floating && target.Host != 0)
        {
            var current = windowAt(new() { X = floating.X + floating.Width / 2, Y = floating.Y + floating.Height / 2 });
            if (current != target.Host && ancestor(current, NativeMethods.GA_ROOT) != target.Host) return false;
            nint exposed = windowAt(new() { X = bounds.X + bounds.Width / 2, Y = bounds.Y + bounds.Height / 2 });
            return exposed != 0 && exposed != target.Host && ancestor(exposed, NativeMethods.GA_ROOT) != target.Host;
        }
        if (target.Host == 0 || target.Tray == 0 || bounds.Width <= 0 || bounds.Height <= 0)
            return false;

        int x = bounds.X + bounds.Width / 2, y = bounds.Y + bounds.Height / 2;
        int dx = bounds.Width >= bounds.Height ? bounds.Width / 4 : 0;
        int dy = bounds.Width < bounds.Height ? bounds.Height / 4 : 0;
        return BelongsToTaskbar(x, y) &&
               ((dx == 0 && dy == 0) || (BelongsToTaskbar(x - dx, y - dy) && BelongsToTaskbar(x + dx, y + dy)));

        bool BelongsToTaskbar(int px, int py)
        {
            var hit = windowAt(new NativeMethods.POINT { X = px, Y = py });
            if (hit == 0) return false;
            if (hit == target.Host || hit == target.Tray) return true;
            var root = ancestor(hit, NativeMethods.GA_ROOT);
            return root == target.Host || root == target.Tray;
        }
    }

    private static IReadOnlyList<Color> Sample(
        Int32Rect requestedBounds, TaskbarSurface? taskbar, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested || requestedBounds.Width <= 0 || requestedBounds.Height <= 0)
            return [];

        var virtualLeft = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        var virtualTop = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        var virtualWidth = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        var virtualHeight = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
        if (virtualWidth <= 0 || virtualHeight <= 0)
            return [];

        var left = Math.Max(requestedBounds.X, virtualLeft);
        var top = Math.Max(requestedBounds.Y, virtualTop);
        var right = Math.Min((long)requestedBounds.X + requestedBounds.Width, (long)virtualLeft + virtualWidth);
        var bottom = Math.Min((long)requestedBounds.Y + requestedBounds.Height, (long)virtualTop + virtualHeight);
        var width = (int)Math.Min(right - left, MaxCaptureWidth);
        var height = (int)Math.Min(bottom - top, MaxCaptureHeight);
        if (width <= 0 || height <= 0)
            return [];

        var area = new Int32Rect(left, top, width, height);
        bool Visible() => CanSample(area, taskbar, NativeMethods.WindowFromPoint, NativeMethods.GetAncestor);
        if (!Visible())
            return [];

        var screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
            return [];

        IntPtr memoryDc = IntPtr.Zero;
        IntPtr dib = IntPtr.Zero;
        IntPtr previousBitmap = IntPtr.Zero;
        try
        {
            memoryDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (memoryDc == IntPtr.Zero)
                return [];

            var bmi = new NativeMethods.BITMAPINFO
            {
                bmiHeader = new NativeMethods.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                    biWidth = width,
                    // 负高度表示自上而下（top-down）DIB，行索引与屏幕 Y 轴一致。
                    biHeight = -height,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = NativeMethods.BI_RGB
                }
            };

            dib = NativeMethods.CreateDIBSection(memoryDc, ref bmi, NativeMethods.DIB_RGB_COLORS, out var bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero || bits == IntPtr.Zero)
                return [];

            previousBitmap = NativeMethods.SelectObject(memoryDc, dib);
            if (previousBitmap == IntPtr.Zero || cancellationToken.IsCancellationRequested)
                return [];

            // 单次 BitBlt 完成桌面到 CPU 内存的拷贝，替代原先 55 次 GetPixel 触发的连续 DWM 同步停顿。
            // One BitBlt captures the strip into CPU memory instead of 55 sequential GetPixel DWM stalls.
            if (!NativeMethods.BitBlt(memoryDc, 0, 0, width, height, screenDc, left, top, NativeMethods.SRCCOPY) ||
                cancellationToken.IsCancellationRequested || !Visible())
                return [];

            var colors = new List<Color>(HorizontalSamples * VerticalSamples);
            var stride = width * 4;
            for (var row = 0; row < VerticalSamples; row++)
            {
                if (cancellationToken.IsCancellationRequested)
                    return colors;
                var y = Math.Clamp((int)(((2L * row + 1) * height) / (2L * VerticalSamples)), 0, height - 1);
                var rowOffset = y * stride;
                for (var column = 0; column < HorizontalSamples; column++)
                {
                    var x = Math.Clamp((int)(((2L * column + 1) * width) / (2L * HorizontalSamples)), 0, width - 1);
                    var bgra = Marshal.ReadInt32(bits, rowOffset + x * 4);
                    colors.Add(Color.FromRgb(
                        (byte)((bgra >> 16) & 0xFF),
                        (byte)((bgra >> 8) & 0xFF),
                        (byte)(bgra & 0xFF)));
                }
            }

            return colors;
        }
        finally
        {
            if (previousBitmap != IntPtr.Zero && memoryDc != IntPtr.Zero)
                NativeMethods.SelectObject(memoryDc, previousBitmap);
            if (dib != IntPtr.Zero)
                NativeMethods.DeleteObject(dib);
            if (memoryDc != IntPtr.Zero)
                NativeMethods.DeleteDC(memoryDc);
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}
