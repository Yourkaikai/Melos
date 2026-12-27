using System.Buffers;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using AFMediaBar.Classes.Interop;
using Point = System.Drawing.Point;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 酷我音乐底部播放栏的客户区控件坐标缓存，供无焦点后台点击（含最小化与 VIP 弹窗禁用状态）复用。
/// Cached client-space control coordinates for the KuWo playback footer, enabling background pointer dispatch even while minimized or modal-disabled.
/// </summary>
internal sealed record KuwoFooterClientLayout(
    nint Window,
    int WindowWidth,
    int WindowHeight,
    int ClientWidth,
    int ClientHeight,
    double Scale,
    Point Play,
    Point Previous,
    Point Next,
    Point Heart,
    int ProgressLeft,
    int ProgressRight,
    int ProgressY)
{
    /// <summary>是否具备有效的进度条水平区间与纵坐标。/ Whether a valid progress-bar horizontal span and vertical coordinate are available.</summary>
    internal uint Dpi { get; init; } = NativeMethods.GetDpiForWindow(Window);
    internal bool HasProgressBar => ProgressRight - ProgressLeft >= 40 && ProgressY > 0;
}

/// <summary>
/// 单次读取酷我音乐底部播放栏得到的播放状态、屏幕坐标与客户区控件布局。
/// Snapshot of KuWo playback footer state, screen coordinates, and client-space control layout from a single window render.
/// </summary>
internal sealed record KuwoFooter(
    bool Playing,
    Point Play,
    Point Previous,
    Point Next,
    bool? Liked,
    Point Heart,
    KuwoFooterClientLayout ClientLayout)
{
    private const uint WmMouseMove = 0x0200;
    private const uint WmLButtonDown = 0x0201;
    private const uint WmLButtonUp = 0x0202;
    private const int PointerSettleDelayMs = 15;

    private static readonly double[] KnownKuwoScales = [1.5, 1.0, 1.25, 2.0, 1.75, 2.25, 2.5];
    private static readonly object BitmapCacheGate = new();
    private static readonly object LayoutCacheGate = new();
    private static Bitmap? _cachedBitmap;
    private static int _cachedWidth;
    private static int _cachedHeight;
    private static KuwoFooterClientLayout? _cachedLayout;

    /// <summary>
    /// 捕获酷我主窗口底部播放栏并识别播放按钮、切歌按钮、红心收藏状态与进度条位置；
    /// 兼容量化缩放（如 175% DPI 下实际按 1.50x 绘制）及 <c>VipMusicPageDlg</c> 弹窗禁用主窗口的场景。
    /// Captures and locates the KuWo footer controls, favorite heart state, and progress bar, handling quantized DPI scaling and disabled-by-modal windows.
    /// </summary>
    internal static KuwoFooter? Read(nint window)
    {
        if (window == 0 ||
            !NativeMethods.IsWindowVisible(window) ||
            NativeMethods.IsIconic(window) ||
            IsHungAppWindow(window) || !BackgroundPlayerWindow.Responsive(window))
        {
            return null;
        }

        var previousDpi = EnterWindowDpiContext(window);
        try
        {
            if (!NativeMethods.GetWindowRect(window, out var bounds) ||
                !BackgroundPlayerWindow.GetClientRect(window, out var clientRect))
            {
                return null;
            }

            int width = bounds.Right - bounds.Left;
            int height = bounds.Bottom - bounds.Top;
            int clientWidth = clientRect.Right - clientRect.Left;
            int clientHeight = clientRect.Bottom - clientRect.Top;
            if (width < 550 || height < 160 || clientWidth < 500 || clientHeight < 140 ||
                (long)width * height > 12_000_000)
            {
                return null;
            }

            uint rawDpi = NativeMethods.GetDpiForWindow(window);
            double windowScale = rawDpi > 0 ? Math.Clamp(rawDpi / 96.0, 1.0, 3.0) : 1.0;
            double? cachedScale = TryGetCachedScale(window, width, height);
            double[] candidates = BuildScaleCandidates(windowScale, cachedScale);
            double maxCandidateScale = 2.0;
            foreach (double candidate in candidates)
            {
                if (candidate > maxCandidateScale)
                {
                    maxCandidateScale = candidate;
                }
            }

            int rows = Math.Min(height, (int)Math.Ceiling(95 * maxCandidateScale));
            int[] pixels = ArrayPool<int>.Shared.Rent(width * rows);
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
                            {
                                return null;
                            }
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

                int sliceTop = bounds.Bottom - rows;
                var located = LocateBestScale(pixels, width, rows, candidates, bounds.Left, sliceTop);
                if (located is null)
                {
                    return null;
                }

                var (playing, scale, playScreen, prevScreen, nextScreen, liked, heartScreen, progLeftScreen, progRightScreen, progYScreen) = located.Value;
                if (!TryScreenToClient(window, playScreen, out var playClient) ||
                    !TryScreenToClient(window, prevScreen, out var prevClient) ||
                    !TryScreenToClient(window, nextScreen, out var nextClient))
                {
                    return null;
                }

                Point heartClient = !heartScreen.IsEmpty && TryScreenToClient(window, heartScreen, out var hc)
                    ? hc
                    : default;

                int progressLeftClient = 0;
                int progressRightClient = 0;
                int progressYClient = 0;
                if (progRightScreen > progLeftScreen &&
                    TryScreenToClient(window, new Point(progLeftScreen, progYScreen), out var progLeftPt) &&
                    TryScreenToClient(window, new Point(progRightScreen, progYScreen), out var progRightPt))
                {
                    progressLeftClient = Math.Clamp(progLeftPt.X, 0, Math.Max(0, clientWidth - 1));
                    progressRightClient = Math.Clamp(progRightPt.X, 0, Math.Max(0, clientWidth - 1));
                    progressYClient = Math.Clamp(progLeftPt.Y, 0, Math.Max(0, clientHeight - 1));
                }

                var clientLayout = new KuwoFooterClientLayout(
                    Window: window,
                    WindowWidth: width,
                    WindowHeight: height,
                    ClientWidth: clientWidth,
                    ClientHeight: clientHeight,
                    Scale: scale,
                    Play: playClient,
                    Previous: prevClient,
                    Next: nextClient,
                    Heart: heartClient,
                    ProgressLeft: progressLeftClient,
                    ProgressRight: progressRightClient,
                    ProgressY: progressYClient) { Dpi = rawDpi };

                lock (LayoutCacheGate)
                {
                    _cachedLayout = clientLayout;
                }

                return new KuwoFooter(playing, playScreen, prevScreen, nextScreen, liked, heartScreen, clientLayout);
            }
            catch (Exception ex) when (ex is ExternalException or ArgumentException or InvalidOperationException or OutOfMemoryException)
            {
                ReleaseCachedBitmap();
                return null;
            }
            finally
            {
                ArrayPool<int>.Shared.Return(pixels);
            }
        }
        finally
        {
            RestoreDpiContext(previousDpi);
        }
    }

    /// <summary>
    /// 以零 <c>PrintWindow</c> 开销查询当前窗口是否已有匹配的客户区坐标缓存；
    /// 窗口最小化时沿用同句柄上次缓存的坐标，窗口可见且尺寸变化时返回 <see langword="null"/> 以触发单次重扫。
    /// Returns a cached client layout without calling <c>PrintWindow</c>; reuses the last handle layout while minimized and returns <see langword="null"/> if visible dimensions changed.
    /// </summary>
    internal static KuwoFooterClientLayout? TryGetCachedClientLayout(nint window)
    {
        if (window == 0 || IsHungAppWindow(window))
        {
            return null;
        }

        KuwoFooterClientLayout? cached;
        lock (LayoutCacheGate)
        {
            cached = _cachedLayout;
        }

        if (cached is null || cached.Window != window || cached.Dpi == 0 || NativeMethods.GetDpiForWindow(window) != cached.Dpi)
        {
            return null;
        }

        if (NativeMethods.IsIconic(window) || !NativeMethods.IsWindowVisible(window))
        {
            return cached;
        }

        var previousDpi = EnterWindowDpiContext(window);
        try
        {
            if (!BackgroundPlayerWindow.GetClientRect(window, out var rect))
            {
                return null;
            }

            int clientWidth = rect.Right - rect.Left;
            int clientHeight = rect.Bottom - rect.Top;
            return cached.ClientWidth == clientWidth && cached.ClientHeight == clientHeight
                ? cached
                : null;
        }
        finally
        {
            RestoreDpiContext(previousDpi);
        }
    }

    /// <summary>
    /// 优先返回命中的客户区布局缓存；若未缓存且主窗口可见未最小化，则执行一次 <see cref="Read"/> 填充缓存。
    /// Returns the cached client layout when valid, or performs a single <see cref="Read"/> when visible and uncached.
    /// </summary>
    internal static KuwoFooterClientLayout? GetOrReadClientLayout(nint window)
    {
        if (TryGetCachedClientLayout(window) is { } cached)
        {
            return cached;
        }

        if (window == 0 || NativeMethods.IsIconic(window) || !NativeMethods.IsWindowVisible(window))
        {
            return null;
        }

        return Read(window)?.ClientLayout;
    }

    /// <summary>
    /// 向酷我主窗口直接投递客户区左键按下与抬起消息，不恢复最小化窗口、不抢占前台焦点，在 <c>VipMusicPageDlg</c> 禁用主窗口时同样生效。
    /// Dispatches client-space left button down/up directly to the KuWo main window without activating or restoring it, working even while minimized or modal-disabled.
    /// </summary>
    internal static bool ClickClient(nint window, Point clientPoint)
    {
        if (window == 0 || clientPoint.X <= 0 || clientPoint.Y <= 0 || IsHungAppWindow(window))
        {
            return false;
        }

        var previousDpi = EnterWindowDpiContext(window);
        try
        {
            return BackgroundPlayerWindow.SendPointer(window, WmLButtonDown, 1, clientPoint.X, clientPoint.Y) &&
                   BackgroundPlayerWindow.SendPointer(window, WmLButtonUp, 0, clientPoint.X, clientPoint.Y);
        }
        finally
        {
            RestoreDpiContext(previousDpi);
        }
    }

    /// <summary>
    /// 向酷我进度条投递完整客户区指针序列（<c>WM_MOUSEMOVE</c> → <c>WM_LBUTTONDOWN</c> → <c>WM_MOUSEMOVE</c> → <c>WM_LBUTTONUP</c>），
    /// 在后台与最小化状态下均能触发 <c>PlayerProgress</c> 精准跳转而不切换前台焦点。
    /// Dispatches the full pointer sequence (<c>WM_MOUSEMOVE</c>, <c>WM_LBUTTONDOWN</c>, <c>WM_MOUSEMOVE</c>, <c>WM_LBUTTONUP</c>) to seek <c>PlayerProgress</c> in the background.
    /// </summary>
    internal static async Task<bool> ClickProgressClientAsync(nint window, int clientX, int clientY, CancellationToken token)
    {
        if (window == 0 || clientX <= 0 || clientY <= 0 || IsHungAppWindow(window))
        {
            return false;
        }

        _ = SendPointerWithWindowDpi(window, WmMouseMove, 0, clientX, clientY);
        await Task.Delay(PointerSettleDelayMs, token).ConfigureAwait(false);
        if (IsHungAppWindow(window))
        {
            return false;
        }

        bool down = SendPointerWithWindowDpi(window, WmLButtonDown, 1, clientX, clientY);
        bool up;
        try
        {
            _ = SendPointerWithWindowDpi(window, WmMouseMove, 1, clientX, clientY);
            await Task.Delay(PointerSettleDelayMs, token).ConfigureAwait(false);
        }
        finally { up = SendPointerWithWindowDpi(window, WmLButtonUp, 0, clientX, clientY); }
        return down && up;
    }

    /// <summary>
    /// 将屏幕坐标转换为目标窗口客户区坐标后执行后台点击。
    /// Converts a screen point to client coordinates and performs a background click.
    /// </summary>
    internal static bool Click(nint window, Point screenPoint)
    {
        if (window == 0 || screenPoint.IsEmpty || IsHungAppWindow(window))
        {
            return false;
        }

        var previousDpi = EnterWindowDpiContext(window);
        try
        {
            return TryScreenToClient(window, screenPoint, out var clientPoint) &&
                   BackgroundPlayerWindow.SendPointer(window, WmLButtonDown, 1, clientPoint.X, clientPoint.Y) &&
                   BackgroundPlayerWindow.SendPointer(window, WmLButtonUp, 0, clientPoint.X, clientPoint.Y);
        }
        finally
        {
            RestoreDpiContext(previousDpi);
        }
    }

    /// <summary>
    /// 释放用于 <c>PrintWindow</c> 截帧复用的静态 GDI+ 位图，供空闲/息屏剪枝与销毁时回收非托管内存。
    /// Releases the static GDI+ bitmap cached for <c>PrintWindow</c> capture during memory pruning or disposal.
    /// </summary>
    internal static void ReleaseCachedBitmap()
    {
        lock (BitmapCacheGate)
        {
            _cachedBitmap?.Dispose();
            _cachedBitmap = null;
            _cachedWidth = 0;
            _cachedHeight = 0;
        }
    }

    /// <summary>
    /// 清除缓存的客户区布局坐标（进程退出或提供器销毁时调用）。
    /// Clears the cached client-space footer layout (called on process exit or provider disposal).
    /// </summary>
    internal static void ClearCachedLayout()
    {
        lock (LayoutCacheGate)
        {
            _cachedLayout = null;
        }
    }

    /// <summary>
    /// 构建去重后的候选缩放比例列表，优先使用已命中缓存与窗口 DPI，再尝试酷我 9.6 常见的量化缩放挡位（1.5x / 1.0x / 1.25x / 2.0x 等）。
    /// Builds a deduplicated list of scale candidates, prioritizing any cached match and window DPI followed by KuWo's quantized scale tiers.
    /// </summary>
    internal static double[] BuildScaleCandidates(double windowScale, double? cachedScale = null)
    {
        var list = new List<double>(KnownKuwoScales.Length + 2);

        void TryAdd(double scale)
        {
            if (!double.IsFinite(scale))
            {
                return;
            }

            double clamped = Math.Clamp(scale, 1.0, 3.0);
            foreach (double existing in list)
            {
                if (Math.Abs(existing - clamped) < 0.01)
                {
                    return;
                }
            }

            list.Add(clamped);
        }

        if (cachedScale.HasValue)
        {
            TryAdd(cachedScale.Value);
        }

        TryAdd(windowScale);
        foreach (double known in KnownKuwoScales)
        {
            TryAdd(known);
        }

        return list.ToArray();
    }

    /// <summary>
    /// 按目标秒数与总时长计算 <c>PlayerProgress</c> 进度条的点击横坐标（客户区像素）。
    /// Computes the target client X coordinate on <c>PlayerProgress</c> for a requested seek position and duration.
    /// </summary>
    internal static int ComputeProgressClickX(int progressLeft, int progressRight, double targetSeconds, double durationSeconds)
    {
        if (progressRight <= progressLeft + 4 ||
            !double.IsFinite(targetSeconds) ||
            !double.IsFinite(durationSeconds) ||
            durationSeconds <= 0)
        {
            return -1;
        }

        double fraction = Math.Clamp(targetSeconds / durationSeconds, 0.0, 1.0);
        int inset = Math.Min(2, (progressRight - progressLeft) / 8);
        int usableLeft = progressLeft + inset;
        int usableRight = progressRight - inset;
        return Math.Clamp(
            usableLeft + (int)Math.Round((usableRight - usableLeft) * fraction),
            usableLeft,
            usableRight);
    }

    /// <summary>
    /// 在底部截帧缓冲区内执行基于区域统计的红心检测（<c>BT_Fav</c>）：
    /// 优先统计实心红心像素数与质心；未命中实心红心时再通过局部对比度、空心中心与三象限轮廓检验识别未收藏空心轮廓。
    /// Detects the KuWo <c>BT_Fav</c> favorite heart inside the captured footer buffer via region pixel analysis for solid red (liked) or hollow outline (unliked).
    /// </summary>
    internal static (bool? Liked, Point Center) FindHeartInBuffer(
        int[] pixels,
        int width,
        int rows,
        double scale,
        int playY)
    {
        if (width < 120 || rows < 40 || !double.IsFinite(scale) || scale < 0.75 || scale > 3.5)
        {
            return (null, default);
        }

        int D(int logical) => (int)Math.Round(logical * scale);

        // KwMusic.xml: BT_AlbumPic ends at x=68 (+0..8 border => <=76), BT_Fav is 22x22 at x=80..102 (+0..8 border => 80..110),
        // Tab_Comment starts at x=117 (+0..8 border => 117..125). Keep search strictly between album cover and comment icon.
        int xMin = Math.Clamp(D(78), 1, width - 2);
        int xMax = Math.Clamp(D(118), xMin, width - 2);
        int yMin = Math.Clamp(playY + D(10), 1, rows - 2);
        int yMax = Math.Clamp(playY + D(40), yMin, rows - 2);
        if (xMax - xMin < 10 || yMax - yMin < 10)
        {
            return (null, default);
        }

        // Pass 1: Solid red heart (Liked = true). Verified ~456 red pixels at 1.5x scale.
        int redCount = 0;
        long redSumX = 0;
        long redSumY = 0;
        for (int y = yMin; y <= yMax; y++)
        {
            int rowOffset = y * width;
            for (int x = xMin; x <= xMax; x++)
            {
                if (IsHeartRed(pixels[rowOffset + x]))
                {
                    redCount++;
                    redSumX += x;
                    redSumY += y;
                }
            }
        }

        int minRedPixels = Math.Max(40, (int)Math.Round(120 * scale * scale));
        if (redCount >= minRedPixels)
        {
            int cx = (int)Math.Round((double)redSumX / redCount);
            int cy = (int)Math.Round((double)redSumY / redCount);
            return (true, new Point(cx, cy));
        }

        // Pass 2: Hollow heart outline (Liked = false). Sample local footer background along box perimeter.
        int bgLum = EstimatePerimeterLuminance(pixels, width, xMin, xMax, yMin, yMax);
        bool lightTheme = bgLum >= 128;

        int half = Math.Max(5, D(11));
        int cxStart = Math.Max(xMin + half, D(86));
        int cxEnd = Math.Min(xMax - half, D(108));
        int cyStart = Math.Max(yMin + half, playY + D(19));
        int cyEnd = Math.Min(yMax - half, playY + D(29));
        if (cxEnd < cxStart || cyEnd < cyStart)
        {
            return (null, default);
        }

        int minOutlinePixels = Math.Max(20, (int)Math.Round(25 * scale));
        int minQuadrantPixels = Math.Max(4, (int)Math.Round(4 * scale));
        int maxOutlinePixels = (2 * half + 1) * (2 * half + 1) / 2;
        int step = scale >= 1.75 ? 2 : 1;

        int bestScore = 0;
        Point bestCenter = default;

        for (int cy = cyStart; cy <= cyEnd; cy += step)
        {
            for (int cx = cxStart; cx <= cxEnd; cx += step)
            {
                if (!IsCenterHollow(pixels, width, cx, cy, bgLum))
                {
                    continue;
                }

                int outlineCount = 0;
                int topLeft = 0;
                int topRight = 0;
                int bottom = 0;
                long sumX = 0;
                long sumY = 0;

                for (int y = cy - half; y <= cy + half; y++)
                {
                    int rowOffset = y * width;
                    for (int x = cx - half; x <= cx + half; x++)
                    {
                        int c = pixels[rowOffset + x];
                        if (!IsOutlineInk(c, bgLum, lightTheme))
                        {
                            continue;
                        }

                        outlineCount++;
                        sumX += x;
                        sumY += y;
                        if (y < cy)
                        {
                            if (x < cx) topLeft++;
                            else if (x > cx) topRight++;
                        }
                        else if (y > cy)
                        {
                            bottom++;
                        }
                    }
                }

                if (outlineCount < minOutlinePixels || outlineCount > maxOutlinePixels ||
                    topLeft < minQuadrantPixels || topRight < minQuadrantPixels || bottom < minQuadrantPixels)
                {
                    continue;
                }

                if (outlineCount > bestScore)
                {
                    bestScore = outlineCount;
                    bestCenter = new Point(
                        (int)Math.Round((double)sumX / outlineCount),
                        (int)Math.Round((double)sumY / outlineCount));
                }
            }
        }

        return bestScore > 0 ? (false, bestCenter) : (null, default);
    }

    /// <summary>
    /// 结合底部截帧中的水平轨道像素扫描与 <c>KwMusic.xml</c> 固定边距公式，估算 <c>PlayerProgress</c> 进度条的起止横坐标与纵坐标（缓冲区坐标）。
    /// Estimates the <c>PlayerProgress</c> horizontal span and Y coordinate inside the captured footer buffer, preferring pixel-detected track bounds with a <c>KwMusic.xml</c> geometric fallback.
    /// </summary>
    internal static (int Left, int Right, int Y) EstimateProgressBar(
        int[] pixels,
        int width,
        int rows,
        double scale,
        int playX,
        int playY,
        int? heartX)
    {
        int D(int logical) => (int)Math.Round(logical * scale);

        int borderX = heartX.HasValue
            ? Math.Clamp(heartX.Value - D(91), 0, D(16))
            : D(8);

        int panelLeft = Math.Clamp(borderX + D(260), 0, Math.Max(0, playX - D(100)));
        int symRight = playX + (playX - panelLeft);
        int panelRight = Math.Clamp(
            Math.Min(symRight, width - borderX - D(315)),
            Math.Min(width - 1, playX + D(100)),
            width - 1);

        int fallbackLeft = Math.Clamp(panelLeft + D(47), 0, Math.Max(0, playX - D(60)));
        int fallbackRight = Math.Clamp(panelRight - D(51), Math.Min(width - 1, playX + D(60)), width - 1);
        int fallbackY = Math.Clamp(playY + D(30), 0, rows - 1);

        if (pixels.Length < width * rows || width < 400 || rows < 40)
        {
            return (fallbackLeft, fallbackRight, fallbackY);
        }

        // Sample clean footer background between the Play pill bottom (+18) and the progress track (+28..32).
        int bgY = Math.Clamp(playY + D(21), 0, rows - 1);
        int bg = SampleMedianColor(pixels, width, bgY,
            Math.Clamp(playX - D(60), 0, width - 1),
            Math.Clamp(playX - D(30), 0, width - 1),
            Math.Clamp(playX, 0, width - 1),
            Math.Clamp(playX + D(30), 0, width - 1),
            Math.Clamp(playX + D(60), 0, width - 1));

        int yStart = Math.Clamp(playY + D(25), 0, rows - 1);
        int yEnd = Math.Clamp(playY + D(34), yStart, rows - 1);
        int minTrackX = Math.Clamp(panelLeft + D(25), 0, Math.Max(0, playX - 1));
        int maxTrackX = Math.Clamp(panelRight - D(25), Math.Min(width - 1, playX + 1), width - 1);
        int maxGap = Math.Max(1, D(2));
        int minTrackWidth = Math.Max(80, D(160));
        int maxCenterDrift = Math.Max(20, D(40));

        int bestWidth = 0;
        int bestLeft = fallbackLeft;
        int bestRight = fallbackRight;
        int bestY = fallbackY;

        for (int y = yStart; y <= yEnd; y++)
        {
            int rowOffset = y * width;
            int anchor = -1;
            int anchorRadius = Math.Max(2, D(4));
            for (int dx = 0; dx <= anchorRadius; dx++)
            {
                int rightProbe = playX + dx;
                if (rightProbe <= maxTrackX && MaxChannelDiff(pixels[rowOffset + rightProbe], bg) >= 12)
                {
                    anchor = rightProbe;
                    break;
                }

                int leftProbe = playX - dx;
                if (leftProbe >= minTrackX && MaxChannelDiff(pixels[rowOffset + leftProbe], bg) >= 12)
                {
                    anchor = leftProbe;
                    break;
                }
            }

            if (anchor < 0)
            {
                continue;
            }

            int runLeft = anchor;
            int gap = 0;
            for (int x = anchor - 1; x >= minTrackX; x--)
            {
                if (MaxChannelDiff(pixels[rowOffset + x], bg) >= 12)
                {
                    runLeft = x;
                    gap = 0;
                }
                else if (++gap > maxGap)
                {
                    break;
                }
            }

            int runRight = anchor;
            gap = 0;
            for (int x = anchor + 1; x <= maxTrackX; x++)
            {
                if (MaxChannelDiff(pixels[rowOffset + x], bg) >= 12)
                {
                    runRight = x;
                    gap = 0;
                }
                else if (++gap > maxGap)
                {
                    break;
                }
            }

            int runWidth = runRight - runLeft;
            int runCenter = (runLeft + runRight) / 2;
            if (runWidth < minTrackWidth || Math.Abs(runCenter - playX) > maxCenterDrift)
            {
                continue;
            }

            if (runWidth > bestWidth || (runWidth == bestWidth && Math.Abs(y - fallbackY) < Math.Abs(bestY - fallbackY)))
            {
                bestWidth = runWidth;
                bestLeft = runLeft;
                bestRight = runRight;
                bestY = y;
            }
        }

        return bestWidth > 0 ? (bestLeft, bestRight, bestY) : (fallbackLeft, fallbackRight, fallbackY);
    }

    private static (
        bool Playing,
        double Scale,
        Point Play,
        Point Previous,
        Point Next,
        bool? Liked,
        Point Heart,
        int ProgressLeft,
        int ProgressRight,
        int ProgressY)? LocateBestScale(
        int[] pixels,
        int width,
        int rows,
        double[] candidates,
        int left,
        int top)
    {
        foreach (double scale in candidates)
        {
            if (LocateAtScale(pixels, width, rows, scale, left, top) is { } match)
            {
                return match;
            }
        }

        if (EstimateScaleFromAccentPill(pixels, width, rows) is { } estimated)
        {
            bool alreadyTried = false;
            foreach (double candidate in candidates)
            {
                if (Math.Abs(candidate - estimated) < 0.02)
                {
                    alreadyTried = true;
                    break;
                }
            }

            if (!alreadyTried && LocateAtScale(pixels, width, rows, estimated, left, top) is { } match)
            {
                return match;
            }
        }

        return null;
    }

    private static (
        bool Playing,
        double Scale,
        Point Play,
        Point Previous,
        Point Next,
        bool? Liked,
        Point Heart,
        int ProgressLeft,
        int ProgressRight,
        int ProgressY)? LocateAtScale(
        int[] pixels,
        int width,
        int rows,
        double scale,
        int left,
        int top)
    {
        int D(int logical) => (int)Math.Round(logical * scale);
        int At(int x, int y) => pixels[y * width + x] & 0xffffff;
        static bool Accent(int c) => (c >> 16) > 220 && ((c >> 8) & 255) is > 150 and < 245 && (c & 255) < 65;
        static bool Ink(int c) => (c >> 16) < 130 && ((c >> 8) & 255) < 130 && (c & 255) < 130;

        int yStart = Math.Max(D(12), rows - D(75));
        int yEnd = Math.Min(rows - 1, rows - D(37));
        int xStart = Math.Max(width / 4, D(65));
        int xEnd = Math.Min(3 * width / 4, width - D(65));
        if (yStart >= yEnd || xStart >= xEnd)
        {
            return null;
        }

        for (int y = yStart; y < yEnd; y++)
        {
            for (int x = xStart; x < xEnd; x++)
            {
                int P(int dx, int dy) => At(x + D(dx), y + D(dy));
                if (!Accent(P(-15, 0)) || !Accent(P(15, 0)) || !Accent(P(0, -12)) ||
                    !Ink(P(-4, 0)) || !Ink(P(4, 0)) || !Ink(P(-55, 0)) || !Ink(P(55, 0)) ||
                    !Ink(P(-60, -4)) || !Ink(P(60, -4)) ||
                    Ink(P(-56, -5)) || Ink(P(56, -5)))
                {
                    continue;
                }

                bool playing = Accent(P(0, 0));
                if (!playing && (!Ink(P(0, 0)) || !Accent(P(5, -6))))
                {
                    continue;
                }

                if (playing && (!Ink(P(-4, -5)) || !Ink(P(5, -5))))
                {
                    continue;
                }

                var (liked, heartLocal) = FindHeartInBuffer(pixels, width, rows, scale, y);
                Point heartScreen = heartLocal.IsEmpty ? default : new Point(left + heartLocal.X, top + heartLocal.Y);
                var (progLeftLocal, progRightLocal, progYLocal) = EstimateProgressBar(
                    pixels,
                    width,
                    rows,
                    scale,
                    x,
                    y,
                    heartLocal.IsEmpty ? null : heartLocal.X);

                return (
                    playing,
                    scale,
                    new Point(left + x, top + y),
                    new Point(left + x - D(55), top + y),
                    new Point(left + x + D(55), top + y),
                    liked,
                    heartScreen,
                    left + progLeftLocal,
                    left + progRightLocal,
                    top + progYLocal);
            }
        }

        return null;
    }

    private static double? EstimateScaleFromAccentPill(int[] pixels, int width, int rows)
    {
        static bool Accent(int c) => ((c >> 16) & 255) > 220 && ((c >> 8) & 255) is > 150 and < 245 && (c & 255) < 65;

        int xStart = width / 4;
        int xEnd = 3 * width / 4;
        int bestSpan = 0;

        for (int y = rows / 6; y < rows - 20; y++)
        {
            int rowOffset = y * width;
            int firstAccent = -1;
            int lastAccent = -1;
            int accentCount = 0;
            for (int x = xStart; x < xEnd; x++)
            {
                if (Accent(pixels[rowOffset + x]))
                {
                    if (firstAccent < 0) firstAccent = x;
                    lastAccent = x;
                    accentCount++;
                }
            }

            if (firstAccent >= 0)
            {
                int span = lastAccent - firstAccent + 1;
                // A valid Play_Pause pill row is dense yellow (only the center play/pause icon interrupts it).
                if (span is >= 45 and <= 160 && accentCount * 2 >= span && span > bestSpan)
                {
                    bestSpan = span;
                }
            }
        }

        // Play_Pause pill is logical 50px wide in KwMusic.xml.
        double estimated = bestSpan / 50.0;
        return estimated is >= 0.95 and <= 3.05 ? Math.Clamp(estimated, 1.0, 3.0) : null;
    }

    private static double? TryGetCachedScale(nint window, int width, int height)
    {
        lock (LayoutCacheGate)
        {
            if (_cachedLayout is { } cached &&
                cached.Window == window &&
                cached.Dpi != 0 && cached.Dpi == NativeMethods.GetDpiForWindow(window) &&
                cached.WindowWidth == width &&
                cached.WindowHeight == height)
            {
                return cached.Scale;
            }
        }

        return null;
    }

    private static bool IsHeartRed(int rgb)
    {
        int r = (rgb >> 16) & 255;
        int g = (rgb >> 8) & 255;
        int b = rgb & 255;
        return r > 205 && g < 135 && b < 135;
    }

    private static bool IsOutlineInk(int rgb, int bgLum, bool lightTheme)
    {
        int r = (rgb >> 16) & 255;
        int g = (rgb >> 8) & 255;
        int b = rgb & 255;
        int lum = ComputeLuminance(r, g, b);
        if (lightTheme)
        {
            return r < 165 && g < 165 && b < 165 && (bgLum - lum) >= 40;
        }

        return !IsHeartRed(rgb) && (lum - bgLum) >= 40;
    }

    private static bool IsCenterHollow(int[] pixels, int width, int cx, int cy, int bgLum)
    {
        int backgroundLike = 0;
        for (int dy = -1; dy <= 1; dy++)
        {
            int rowOffset = (cy + dy) * width;
            for (int dx = -1; dx <= 1; dx++)
            {
                int c = pixels[rowOffset + cx + dx];
                int lum = ComputeLuminance((c >> 16) & 255, (c >> 8) & 255, c & 255);
                if (!IsHeartRed(c) && Math.Abs(lum - bgLum) < 30)
                {
                    backgroundLike++;
                }
            }
        }

        return backgroundLike >= 8;
    }

    private static int EstimatePerimeterLuminance(int[] pixels, int width, int xMin, int xMax, int yMin, int yMax)
    {
        Span<int> samples = stackalloc int[12];
        int midX = (xMin + xMax) / 2;
        int q1X = xMin + (xMax - xMin) / 4;
        int q3X = xMin + 3 * (xMax - xMin) / 4;
        int midY = (yMin + yMax) / 2;

        static int SampleLuminance(int[] buffer, int stride, int x, int y)
        {
            int c = buffer[y * stride + x];
            return ComputeLuminance((c >> 16) & 255, (c >> 8) & 255, c & 255);
        }

        samples[0] = SampleLuminance(pixels, width, xMin, yMin);
        samples[1] = SampleLuminance(pixels, width, q1X, yMin);
        samples[2] = SampleLuminance(pixels, width, midX, yMin);
        samples[3] = SampleLuminance(pixels, width, q3X, yMin);
        samples[4] = SampleLuminance(pixels, width, xMax, yMin);
        samples[5] = SampleLuminance(pixels, width, xMin, yMax);
        samples[6] = SampleLuminance(pixels, width, q1X, yMax);
        samples[7] = SampleLuminance(pixels, width, midX, yMax);
        samples[8] = SampleLuminance(pixels, width, q3X, yMax);
        samples[9] = SampleLuminance(pixels, width, xMax, yMax);
        samples[10] = SampleLuminance(pixels, width, xMin, midY);
        samples[11] = SampleLuminance(pixels, width, xMax, midY);

        samples.Sort();
        return samples[samples.Length / 2];
    }

    private static int SampleMedianColor(int[] pixels, int width, int y, int x0, int x1, int x2, int x3, int x4)
    {
        Span<int> rs = stackalloc int[5];
        Span<int> gs = stackalloc int[5];
        Span<int> bs = stackalloc int[5];
        ReadOnlySpan<int> xs = [x0, x1, x2, x3, x4];
        int rowOffset = y * width;
        for (int i = 0; i < 5; i++)
        {
            int c = pixels[rowOffset + xs[i]];
            rs[i] = (c >> 16) & 255;
            gs[i] = (c >> 8) & 255;
            bs[i] = c & 255;
        }

        rs.Sort();
        gs.Sort();
        bs.Sort();
        return (rs[2] << 16) | (gs[2] << 8) | bs[2];
    }

    private static int ComputeLuminance(int r, int g, int b) => (77 * r + 150 * g + 29 * b) >> 8;

    private static int MaxChannelDiff(int a, int b)
    {
        int dr = Math.Abs(((a >> 16) & 255) - ((b >> 16) & 255));
        int dg = Math.Abs(((a >> 8) & 255) - ((b >> 8) & 255));
        int db = Math.Abs((a & 255) - (b & 255));
        return Math.Max(dr, Math.Max(dg, db));
    }

    private static bool TryScreenToClient(nint window, Point screenPoint, out Point clientPoint)
    {
        var pt = new NativeMethods.POINT { X = screenPoint.X, Y = screenPoint.Y };
        if (!NativeMethods.ScreenToClient(window, ref pt))
        {
            clientPoint = default;
            return false;
        }

        clientPoint = new Point(pt.X, pt.Y);
        return true;
    }

    private static bool SendPointerWithWindowDpi(nint window, uint message, nint buttons, int x, int y)
    {
        var previousDpi = EnterWindowDpiContext(window);
        try
        {
            return BackgroundPlayerWindow.SendPointer(window, message, buttons, x, y);
        }
        finally
        {
            RestoreDpiContext(previousDpi);
        }
    }

    private static nint EnterWindowDpiContext(nint window)
    {
        var context = GetWindowDpiAwarenessContext(window);
        return context != 0 ? BackgroundPlayerWindow.SetThreadDpiAwarenessContext(context) : 0;
    }

    private static void RestoreDpiContext(nint previousDpi)
    {
        if (previousDpi != 0)
        {
            BackgroundPlayerWindow.SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(nint window, nint dc, int flags);

    [DllImport("user32.dll")]
    private static extern bool IsHungAppWindow(nint window);

    [DllImport("user32.dll")]
    private static extern nint GetWindowDpiAwarenessContext(nint window);
}
