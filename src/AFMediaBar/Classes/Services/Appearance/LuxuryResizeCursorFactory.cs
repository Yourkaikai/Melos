using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Interop;
using Microsoft.Win32.SafeHandles;

namespace AFMediaBar.Classes.Services.Appearance;

/// <summary>
/// 精密缩放光标的方向类别。
/// Directional kind of bespoke precision resize cursor.
/// </summary>
internal enum LuxuryResizeCursorKind
{
    NorthSouth,
    EastWest,
    NorthWestSouthEast,
    NorthEastSouthWest
}

/// <summary>
/// HiDPI 抗锯齿精密缩放指针工厂：使用 WPF 矢量绘制纤细双箭头游标（深黑石墨核 + 珠光白描边 + 微柔投影），
/// 通过 Win32 32 位 BGRA DIB 转为原生逐像素透明光标并按 (方向, DPI 档位) 静态缓存，
/// 彻底替换 Windows 95 风格锯齿缩放箭头且零 GDI 句柄泄漏。
/// Procedural HiDPI anti-aliased precision resize cursor factory: renders slender macOS/VisionOS-grade
/// double-headed caliper arrows (obsidian core + pearlescent white halo + subtle soft shadow) into 32-bit BGRA
/// Win32 cursors cached by (kind, DPI bucket), replacing legacy pixelated Windows resize arrows with zero GDI leaks.
/// </summary>
internal static class LuxuryResizeCursorFactory
{
    private const double BaseCursorDip = 32.0;

    private static readonly ConcurrentDictionary<(LuxuryResizeCursorKind Kind, int PixelSize), Cursor> Cache = new();
    private static readonly ConcurrentBag<SafeCursorHandle> OwnedHandles = [];

    private static readonly Pen ShadowPen = CreateFrozenPen(Color.FromArgb(0x34, 0x06, 0x09, 0x10), 3.6);
    private static readonly Pen HaloPen = CreateFrozenPen(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF), 3.15);
    private static readonly Pen CorePen = CreateFrozenPen(Color.FromArgb(0xFA, 0x12, 0x17, 0x22), 1.42);
    private static readonly Pen SpecularHighlightPen = CreateFrozenPen(Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF), 0.55);

    static LuxuryResizeCursorFactory()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => DisposeCachedHandles();
    }

    /// <summary>
    /// 按边缘标签与当前窗口 DPI 缩放倍率获取对应的精密缩放光标；如原生句柄创建失败则无感回退系统标准缩放光标。
    /// Gets the bespoke precision resize cursor for an edge tag and DPI scale, falling back gracefully to system cursors on failure.
    /// </summary>
    internal static Cursor GetForEdge(string edge, double dpiScale)
    {
        var kind = edge switch
        {
            "Top" or "Bottom" => LuxuryResizeCursorKind.NorthSouth,
            "Left" or "Right" => LuxuryResizeCursorKind.EastWest,
            "TopLeft" or "BottomRight" => LuxuryResizeCursorKind.NorthWestSouthEast,
            "TopRight" or "BottomLeft" => LuxuryResizeCursorKind.NorthEastSouthWest,
            _ => LuxuryResizeCursorKind.NorthWestSouthEast
        };
        return GetCursor(kind, dpiScale);
    }

    /// <summary>
    /// 按方向和 DPI 倍率返回缓存的精密缩放光标。
    /// Returns a cached HiDPI precision resize cursor for the requested direction and DPI scale.
    /// </summary>
    internal static Cursor GetCursor(LuxuryResizeCursorKind kind, double dpiScale)
    {
        if (SystemParameters.HighContrast) return FallbackFor(kind);
        var dpi = (uint)Math.Round(96 * (double.IsFinite(dpiScale) ? Math.Clamp(dpiScale, 1, 8) : 1));
        const int smCxCursor = 13;
        int pixelSize = Math.Max(ResolveCursorPixelSize(dpiScale), NativeMethods.GetSystemMetricsForDpi(smCxCursor, dpi));
        return Cache.GetOrAdd((kind, pixelSize), static key => BuildCursorOrFallback(key.Kind, key.PixelSize));
    }

    /// <summary>
    /// 将窗口 DPI 缩放规整至离散像素桶（32 / 40 / 48 / 56 / 64 / 80 / 96 px），避免微小浮点抖动导致重复生成光标。
    /// Buckets the DPI scale into crisp cursor pixel dimensions to avoid redundant allocations.
    /// </summary>
    internal static int ResolveCursorPixelSize(double dpiScale)
    {
        double clamped = double.IsFinite(dpiScale) ? Math.Clamp(dpiScale, 1.0, 3.0) : 1.0;
        double bucket = clamped switch
        {
            < 1.125 => 1.0,
            < 1.375 => 1.25,
            < 1.625 => 1.5,
            < 1.875 => 1.75,
            < 2.25 => 2.0,
            < 2.75 => 2.5,
            _ => 3.0
        };
        return Math.Clamp((int)Math.Round(BaseCursorDip * bucket), 32, 96);
    }

    /// <summary>
    /// 批量将 8 个缩放热区边框设置为当前 DPI 下的定制精密光标。
    /// Applies DPI-matched bespoke precision resize cursors to all 8 perimeter grips.
    /// </summary>
    internal static void ApplyToGrips(Visual dpiVisual, params FrameworkElement?[] grips)
    {
        double dpiScale = 1.0;
        if (dpiVisual is not null)
        {
            var dpi = VisualTreeHelper.GetDpi(dpiVisual);
            if (dpi.DpiScaleX > 0 && double.IsFinite(dpi.DpiScaleX))
                dpiScale = dpi.DpiScaleX;
        }

        foreach (var grip in grips)
        {
            if (grip is { Tag: string edge })
                grip.Cursor = GetForEdge(edge, dpiScale);
        }
    }

    private static Cursor FallbackFor(LuxuryResizeCursorKind kind) => kind switch
    {
        LuxuryResizeCursorKind.NorthSouth => Cursors.SizeNS,
        LuxuryResizeCursorKind.EastWest => Cursors.SizeWE,
        LuxuryResizeCursorKind.NorthWestSouthEast => Cursors.SizeNWSE,
        LuxuryResizeCursorKind.NorthEastSouthWest => Cursors.SizeNESW,
        _ => Cursors.Arrow
    };

    private static Cursor BuildCursorOrFallback(LuxuryResizeCursorKind kind, int pixelSize)
    {
        try
        {
            byte[] pixels = RenderCursorBgraPixels(kind, pixelSize);
            var safeHandle = CreateWin32CursorHandle(pixels, pixelSize, pixelSize / 2, pixelSize / 2);
            if (safeHandle is null || safeHandle.IsInvalid)
                return FallbackFor(kind);

            OwnedHandles.Add(safeHandle);
            return CursorInteropHelper.Create(safeHandle);
        }
        catch
        {
            return FallbackFor(kind);
        }
    }

    internal static BitmapSource RenderPreviewBitmap(LuxuryResizeCursorKind kind, double dpiScale)
    {
        int pixelSize = ResolveCursorPixelSize(dpiScale);
        var rtb = RenderCursorSurface(kind, pixelSize);
        rtb.Freeze();
        return rtb;
    }

    internal static byte[] RenderCursorBgraPixels(LuxuryResizeCursorKind kind, int pixelSize)
    {
        var rtb = RenderCursorSurface(kind, pixelSize);
        int stride = pixelSize * 4;
        byte[] bgra = new byte[stride * pixelSize];
        rtb.CopyPixels(bgra, stride, 0);

        return bgra;
    }

    internal static byte[] BuildCursorMask(byte[] bgra, int size)
    {
        int stride = ((size + 15) / 16) * 2;
        var mask = new byte[stride * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
            if (bgra[(y * size + x) * 4 + 3] < 128)
                mask[y * stride + x / 8] |= (byte)(0x80 >> (x & 7));
        return mask;
    }

    private static RenderTargetBitmap RenderCursorSurface(LuxuryResizeCursorKind kind, int pixelSize)
    {
        double dpi = 96.0 * (pixelSize / BaseCursorDip);
        var visual = new DrawingVisual();
        double angle = kind switch
        {
            LuxuryResizeCursorKind.EastWest => 0.0,
            LuxuryResizeCursorKind.NorthWestSouthEast => 45.0,
            LuxuryResizeCursorKind.NorthSouth => 90.0,
            LuxuryResizeCursorKind.NorthEastSouthWest => 135.0,
            _ => 0.0
        };

        var geometry = BuildCaliperArrowGeometry();
        using (var dc = visual.RenderOpen())
        {
            // Center at (16, 16) in DIP coordinates
            const double cx = BaseCursorDip * 0.5;
            const double cy = BaseCursorDip * 0.5;

            // 1. Soft optical drop shadow (screen-space offset down-right before rotation)
            dc.PushTransform(new TranslateTransform(cx + 0.45, cy + 0.95));
            dc.PushTransform(new RotateTransform(angle));
            dc.DrawGeometry(null, ShadowPen, geometry);
            dc.Pop();
            dc.Pop();

            // 2. Main crisp caliper arrow (pearlescent white halo -> obsidian core -> subtle specular glint)
            dc.PushTransform(new TranslateTransform(cx, cy));
            dc.PushTransform(new RotateTransform(angle));
            dc.DrawGeometry(null, HaloPen, geometry);
            dc.DrawGeometry(null, CorePen, geometry);
            dc.DrawLine(SpecularHighlightPen, new Point(-4.4, -0.35), new Point(4.4, -0.35));
            dc.Pop();
            dc.Pop();
        }

        var rtb = new RenderTargetBitmap(pixelSize, pixelSize, dpi, dpi, PixelFormats.Pbgra32);
        rtb.Render(visual);
        return rtb;
    }

    private static StreamGeometry BuildCaliperArrowGeometry()
    {
        // Slender, balanced double-headed architectural caliper arrow centered at (0, 0), spanning ~16.4 DIP tip-to-tip.
        const double tip = 8.1;
        const double barbX = 4.65;
        const double barbY = 3.25;

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            // Main horizontal shaft
            ctx.BeginFigure(new Point(-tip + 0.6, 0), isFilled: false, isClosed: false);
            ctx.LineTo(new Point(tip - 0.6, 0), isStroked: true, isSmoothJoin: true);

            // Left open chevron arrowhead
            ctx.BeginFigure(new Point(-barbX, -barbY), isFilled: false, isClosed: false);
            ctx.LineTo(new Point(-tip, 0), isStroked: true, isSmoothJoin: true);
            ctx.LineTo(new Point(-barbX, barbY), isStroked: true, isSmoothJoin: true);

            // Right open chevron arrowhead
            ctx.BeginFigure(new Point(barbX, -barbY), isFilled: false, isClosed: false);
            ctx.LineTo(new Point(tip, 0), isStroked: true, isSmoothJoin: true);
            ctx.LineTo(new Point(barbX, barbY), isStroked: true, isSmoothJoin: true);
        }
        geom.Freeze();
        return geom;
    }

    private static SafeCursorHandle? CreateWin32CursorHandle(byte[] bgraPixels, int size, int hotX, int hotY)
    {
        var bmi = new NativeMethods.BITMAPINFO
        {
            bmiHeader = new NativeMethods.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                biWidth = size,
                biHeight = -size, // top-down DIB
                biPlanes = 1,
                biBitCount = 32,
                biCompression = NativeMethods.BI_RGB,
                biSizeImage = (uint)bgraPixels.Length
            }
        };

        IntPtr colorBitmap = IntPtr.Zero;
        IntPtr maskBitmap = IntPtr.Zero;
        try
        {
            colorBitmap = NativeMethods.CreateDIBSection(
                IntPtr.Zero,
                ref bmi,
                NativeMethods.DIB_RGB_COLORS,
                out IntPtr bitsPtr,
                IntPtr.Zero,
                0);
            if (colorBitmap == IntPtr.Zero || bitsPtr == IntPtr.Zero)
                return null;

            Marshal.Copy(bgraPixels, 0, bitsPtr, bgraPixels.Length);

            byte[] maskBytes = BuildCursorMask(bgraPixels, size);
            var maskPin = GCHandle.Alloc(maskBytes, GCHandleType.Pinned);
            try
            {
                maskBitmap = NativeMethods.CreateBitmap(size, size, 1, 1, maskPin.AddrOfPinnedObject());
            }
            finally
            {
                maskPin.Free();
            }
            if (maskBitmap == IntPtr.Zero)
                return null;

            var iconInfo = new NativeMethods.ICONINFO
            {
                fIcon = false,
                xHotspot = hotX,
                yHotspot = hotY,
                hbmMask = maskBitmap,
                hbmColor = colorBitmap
            };

            IntPtr hCursor = NativeMethods.CreateIconIndirect(ref iconInfo);
            return hCursor == IntPtr.Zero ? null : new SafeCursorHandle(hCursor);
        }
        finally
        {
            if (colorBitmap != IntPtr.Zero)
                NativeMethods.DeleteObject(colorBitmap);
            if (maskBitmap != IntPtr.Zero)
                NativeMethods.DeleteObject(maskBitmap);
        }
    }

    private static Pen CreateFrozenPen(Color color, double thickness)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        return pen;
    }

    private static void DisposeCachedHandles()
    {
        while (OwnedHandles.TryTake(out var handle))
        {
            try { handle.Dispose(); } catch { }
        }
    }

    private sealed class SafeCursorHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeCursorHandle(IntPtr handle) : base(ownsHandle: true) => SetHandle(handle);

        protected override bool ReleaseHandle() => NativeMethods.DestroyIcon(handle);
    }
}
