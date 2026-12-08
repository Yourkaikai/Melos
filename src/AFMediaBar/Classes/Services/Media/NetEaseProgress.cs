using System.Diagnostics;
using System.Runtime.InteropServices;
using Accessibility;
using AFMediaBar.Classes.Interop;
using static AFMediaBar.Classes.Services.BackgroundPlayerWindow;
using static AFMediaBar.Classes.Services.NetEaseClientFavorite;

namespace AFMediaBar.Classes.Services;

internal delegate bool NetEaseLiveClockReader(out double positionSeconds, out double durationSeconds, out bool isPaused);

internal readonly record struct NetEaseSeekResult(
    bool Dispatched,
    bool Confirmed,
    double PositionSeconds,
    double DurationSeconds,
    bool IsPaused,
    DateTimeOffset ObservedAt)
{
    internal static NetEaseSeekResult Skipped => default;
    internal static NetEaseSeekResult Unconfirmed => new(true, false, 0, 0, false, default);
    internal static NetEaseSeekResult FromConfirmed(double position, double duration, bool isPaused, DateTimeOffset observedAt) =>
        new(true, true, position, duration, isPaused, observedAt);
}

internal static class NetEaseProgress
{
    private const int ClientRole = 10;
    private const int GroupingRole = 20;
    private const int SliderRole = 51;
    private const int MaxAccessibleNodes = 1200;
    private const int ColdStartRetryDelayMs = 350;
    private const int PointerSettleDelayMs = 15;
    private const int ReadbackPollIntervalMs = 20;
    private const int ReadbackPollAttempts = 50;
    private const int CachedBarFastPollAttempts = 10;
    private static readonly SemaphoreSlim Gate = new(1);
    private static readonly object BarCacheGate = new();
    private static readonly TimeSpan BarCacheLifetime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan PrewarmCooldown = TimeSpan.FromSeconds(5);
    private static long _lastPrewarmTick;
    private static (nint Host, nint Renderer, int Pid, int ClientWidth, int ClientHeight, BarTarget Bar, DateTimeOffset CachedAt)? _cachedBar;

    internal static void PrewarmBarCache(int processId)
    {
        if (processId <= 0)
            return;

        var host = NetEaseTransport.FindHostWindow(processId);
        if (!Owns(host, processId) || NativeMethods.IsIconic(host) || TryGetCachedBar(host, processId).HasValue)
            return;

        var nowTick = Stopwatch.GetTimestamp();
        var lastTick = Volatile.Read(ref _lastPrewarmTick);
        if (lastTick != 0 && Stopwatch.GetElapsedTime(lastTick, nowTick) < PrewarmCooldown)
            return;
        if (Interlocked.CompareExchange(ref _lastPrewarmTick, nowTick, lastTick) != lastTick)
            return;

        _ = Task.Run(async () =>
        {
            if (!await Gate.WaitAsync(0).ConfigureAwait(false))
                return;
            try
            {
                if (!Owns(host, processId) || NativeMethods.IsIconic(host) || TryGetCachedBar(host, processId).HasValue)
                    return;
                var located = await LocateProgressBarAsync(
                    host,
                    processId,
                    () => Owns(host, processId) && !NativeMethods.IsIconic(host)).ConfigureAwait(false);
                if (located is { } found)
                    CacheBar(host, processId, found);
            }
            catch
            {
                // Best-effort cache warm-up; live seek performs full discovery on miss.
            }
            finally
            {
                Gate.Release();
            }
        });
    }

    internal static bool CanSeek(int processId)
    {
        var host = NetEaseTransport.FindHostWindow(processId);
        return Owns(host, processId) && !NativeMethods.IsIconic(host);
    }

    internal static bool IsMainWindowForeground(int processId)
    {
        var foreground = NativeMethods.GetForegroundWindow();
        return Owns(foreground, processId) &&
            foreground == NetEaseTransport.FindHostWindow(processId);
    }

    internal static async Task<NetEaseSeekResult> TrySeekAsync(
        int processId,
        double targetSeconds,
        double durationSeconds,
        double initialPositionSeconds,
        Func<bool> stillSelected,
        NetEaseLiveClockReader readClock)
    {
        if (!double.IsFinite(targetSeconds) || !double.IsFinite(durationSeconds) || durationSeconds <= 0 || !stillSelected())
            return NetEaseSeekResult.Skipped;

        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!stillSelected())
                return NetEaseSeekResult.Skipped;
            return await Task.Run(() => SeekAsync(
                processId,
                targetSeconds,
                durationSeconds,
                initialPositionSeconds,
                stillSelected,
                readClock)).ConfigureAwait(false);
        }
        finally
        {
            Gate.Release();
        }
    }

    internal static async Task<NetEaseSeekResult> PollSeekConfirmationAsync(
        double initialPosition,
        double targetSeconds,
        Func<bool> stillSelected,
        NetEaseLiveClockReader readClock,
        int barWidth = 400,
        int maxAttempts = ReadbackPollAttempts,
        long? dispatchedAtTimestamp = null)
    {
        var dispatchedAt = dispatchedAtTimestamp ?? Stopwatch.GetTimestamp();
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            await Task.Delay(ReadbackPollIntervalMs).ConfigureAwait(false);
            if (!stillSelected())
                return NetEaseSeekResult.Unconfirmed;

            if (!readClock(out var actualPos, out var actualDur, out var actualPaused))
                return NetEaseSeekResult.Unconfirmed;

            var elapsed = Stopwatch.GetElapsedTime(dispatchedAt);
            if (IsSeekReadbackConfirmed(initialPosition, targetSeconds, actualDur, actualPos, actualPaused, elapsed, barWidth))
            {
                return NetEaseSeekResult.FromConfirmed(actualPos, actualDur, actualPaused, DateTimeOffset.UtcNow);
            }
        }

        return NetEaseSeekResult.Unconfirmed;
    }

    internal static bool IsSeekReadbackConfirmed(
        double initialPosition,
        double targetPosition,
        double duration,
        double observedPosition,
        bool isPaused,
        TimeSpan elapsed,
        int barWidth = 400)
    {
        if (!double.IsFinite(initialPosition) || !double.IsFinite(targetPosition) ||
            !double.IsFinite(duration) || duration <= 0 || !double.IsFinite(observedPosition))
        {
            return false;
        }

        var clampedTarget = Math.Clamp(targetPosition, 0, duration);
        var elapsedSeconds = Math.Max(0, elapsed.TotalSeconds);
        var expectedAtObserve = Math.Clamp(clampedTarget + (isPaused ? 0 : elapsedSeconds), 0, duration);
        var tolerance = Math.Max(1.5, duration / Math.Max(100, barWidth) * 2.5);
        if (Math.Abs(observedPosition - expectedAtObserve) > tolerance)
        {
            return false;
        }

        var signedDelta = clampedTarget - initialPosition;
        var requestedDelta = Math.Abs(signedDelta);
        if (requestedDelta <= 1.0)
        {
            return true;
        }

        var unseekedProjected = Math.Clamp(initialPosition + (isPaused ? 0 : elapsedSeconds), 0, duration);
        var directionalMovement = (observedPosition - unseekedProjected) * Math.Sign(signedDelta);
        return directionalMovement >= Math.Min(1.0, requestedDelta * 0.4);
    }

    private static async Task<NetEaseSeekResult> SeekAsync(
        int processId,
        double targetSeconds,
        double durationSeconds,
        double initialPositionSeconds,
        Func<bool> stillSelected,
        NetEaseLiveClockReader readClock)
    {
        var host = NetEaseTransport.FindHostWindow(processId);
        // Never call ShowWindow / BackgroundPlayerWindow.TryOpen on NetEase: unhiding a tray/minimized CEF host
        // can pop up or steal foreground. Click the live CEF renderer directly without changing window visibility.
        if (!Owns(host, processId) || NativeMethods.IsIconic(host) || !stillSelected())
            return NetEaseSeekResult.Skipped;

        var usedCachedBar = false;
        var bar = TryGetCachedBar(host, processId);
        if (bar.HasValue)
        {
            usedCachedBar = true;
        }
        else
        {
            bar = await LocateProgressBarAsync(host, processId, stillSelected).ConfigureAwait(false);
            if (bar is { } located)
                CacheBar(host, processId, located);
        }
        if (bar is not { } targetBar)
            return NetEaseSeekResult.Skipped;

        var dispatchedAt = Stopwatch.GetTimestamp();
        var dispatched = await DispatchBarClickAsync(targetBar, processId, targetSeconds, durationSeconds, stillSelected).ConfigureAwait(false);
        if (!dispatched.HasValue)
            return NetEaseSeekResult.Skipped;
        if (!dispatched.Value)
        {
            if (usedCachedBar) ClearBarCache();
            return NetEaseSeekResult.Unconfirmed;
        }

        if (!usedCachedBar)
        {
            return await PollSeekConfirmationAsync(
                initialPositionSeconds,
                targetSeconds,
                stillSelected,
                readClock,
                targetBar.Width,
                ReadbackPollAttempts,
                dispatchedAt).ConfigureAwait(false);
        }

        // 若命中缓存坐标但用户切换过网易云视图（底栏 / 黑胶歌词页同窗口尺寸不同滑块位置），
        // 在约 120ms 无响应时立即重查滑块并静默补点一次，避免首拖白等超时。
        // When a cached coordinate misses because NetEase switched between minibar and vinyl/lyrics views
        // (same renderer rect, different slider bounds), re-locate and retry once after ~120ms.
        var fastResult = await PollSeekConfirmationAsync(
            initialPositionSeconds,
            targetSeconds,
            stillSelected,
            readClock,
            targetBar.Width,
            CachedBarFastPollAttempts,
            dispatchedAt).ConfigureAwait(false);
        if (fastResult.Confirmed || !stillSelected() || !Owns(host, processId))
            return fastResult;

        ClearBarCache();
        var freshBar = await LocateProgressBarAsync(host, processId, stillSelected).ConfigureAwait(false);
        if (!stillSelected() || !Owns(host, processId))
            return NetEaseSeekResult.Unconfirmed;

        var elapsedSinceFirstClick = Stopwatch.GetElapsedTime(dispatchedAt);
        var hasLiveClock = readClock(out var currentPos, out var currentDur, out var currentPaused);
        if (hasLiveClock && IsSeekReadbackConfirmed(
                initialPositionSeconds,
                targetSeconds,
                currentDur,
                currentPos,
                currentPaused,
                elapsedSinceFirstClick,
                freshBar?.Width ?? targetBar.Width))
        {
            if (freshBar is { } confirmedBar)
                CacheBar(host, processId, confirmedBar);
            return NetEaseSeekResult.FromConfirmed(currentPos, currentDur, currentPaused, DateTimeOffset.UtcNow);
        }

        if (freshBar is { } relocated)
        {
            CacheBar(host, processId, relocated);
            var barMoved = relocated != targetBar;
            var clockUnchanged = hasLiveClock &&
                ShouldRetryAfterCachedMiss(
                    initialPositionSeconds,
                    targetSeconds,
                    currentDur,
                    currentPos,
                    currentPaused,
                    elapsedSinceFirstClick,
                    barMoved);
            if (barMoved || clockUnchanged)
            {
                var retryTimestamp = Stopwatch.GetTimestamp();
                var retried = await DispatchBarClickAsync(relocated, processId, targetSeconds, durationSeconds, stillSelected).ConfigureAwait(false);
                if (retried == true)
                {
                    return await PollSeekConfirmationAsync(
                        initialPositionSeconds,
                        targetSeconds,
                        stillSelected,
                        readClock,
                        relocated.Width,
                        ReadbackPollAttempts - CachedBarFastPollAttempts,
                        retryTimestamp).ConfigureAwait(false);
                }

                return retried.HasValue ? NetEaseSeekResult.Unconfirmed : NetEaseSeekResult.Skipped;
            }
        }

        return await PollSeekConfirmationAsync(
            initialPositionSeconds,
            targetSeconds,
            stillSelected,
            readClock,
            targetBar.Width,
            ReadbackPollAttempts - CachedBarFastPollAttempts,
            dispatchedAt).ConfigureAwait(false);
    }

    internal static bool ShouldRetryAfterCachedMiss(
        double initialPosition,
        double targetPosition,
        double duration,
        double observedPosition,
        bool isPaused,
        TimeSpan elapsed,
        bool barMoved)
    {
        if (barMoved)
            return true;
        if (!double.IsFinite(initialPosition) || !double.IsFinite(targetPosition) ||
            !double.IsFinite(duration) || duration <= 0 || !double.IsFinite(observedPosition))
        {
            return false;
        }

        var clampedTarget = Math.Clamp(targetPosition, 0, duration);
        if (Math.Abs(clampedTarget - initialPosition) <= 1.5)
            return false;

        var unseekedProjected = Math.Clamp(initialPosition + (isPaused ? 0 : Math.Max(0, elapsed.TotalSeconds)), 0, duration);
        return Math.Abs(observedPosition - unseekedProjected) < 0.8;
    }

    private static async Task<bool?> DispatchBarClickAsync(
        BarTarget targetBar,
        int processId,
        double targetSeconds,
        double durationSeconds,
        Func<bool> stillSelected)
    {
        if (!stillSelected() || !Owns(targetBar.Renderer, processId))
            return null;

        var fraction = Math.Clamp(targetSeconds / durationSeconds, 0, 1);
        // Keep endpoint clicks just inside the track's hit area.
        var clickX = Math.Clamp(
            targetBar.X + 1 + (int)Math.Round((targetBar.Width - 2) * fraction),
            targetBar.X + 1,
            Math.Min(targetBar.X + targetBar.Width, targetBar.ClientRight) - 1);

        // Prime the 3px unhovered @react-aria/slider track into its hover state before dispatching press/release.
        _ = SendPointerWithWindowDpi(targetBar.Renderer, 0x200, 0, clickX, targetBar.Y);
        await Task.Delay(PointerSettleDelayMs).ConfigureAwait(false);
        if (!stillSelected() || !Owns(targetBar.Renderer, processId))
            return null;

        var down = SendPointerWithWindowDpi(targetBar.Renderer, 0x201, 1, clickX, targetBar.Y);
        await Task.Delay(PointerSettleDelayMs).ConfigureAwait(false);
        var up = SendPointerWithWindowDpi(targetBar.Renderer, 0x202, 0, clickX, targetBar.Y);
        return down && up;
    }

    private static BarTarget? TryGetCachedBar(nint host, int processId)
    {
        lock (BarCacheGate)
        {
            if (_cachedBar is not { } cached ||
                cached.Host != host ||
                cached.Pid != processId ||
                DateTimeOffset.UtcNow - cached.CachedAt > BarCacheLifetime ||
                !Owns(cached.Renderer, processId) ||
                !GetClientRect(cached.Renderer, out var client) ||
                client.Right != cached.ClientWidth ||
                client.Bottom != cached.ClientHeight)
            {
                return null;
            }
            return cached.Bar;
        }
    }

    private static void CacheBar(nint host, int processId, BarTarget bar)
    {
        if (!GetClientRect(bar.Renderer, out var client) || client.Right <= 0 || client.Bottom <= 0)
            return;
        lock (BarCacheGate)
        {
            _cachedBar = (host, bar.Renderer, processId, client.Right, client.Bottom, bar, DateTimeOffset.UtcNow);
        }
    }

    private static void ClearBarCache()
    {
        lock (BarCacheGate)
            _cachedBar = null;
    }

    private static async Task<BarTarget?> LocateProgressBarAsync(nint host, int processId, Func<bool> stillSelected)
    {
        var renderers = Renderers(host, processId).ToArray();
        foreach (var renderer in renderers)
        {
            for (var wakeAttempt = 0; wakeAttempt < 2; wakeAttempt++)
            {
                if (!stillSelected() || !Owns(renderer, processId))
                    return null;

                if (TryFindWidestBarInRenderer(renderer, processId, out var bar, out var needsColdStartRetry))
                    return bar;

                if (wakeAttempt == 0 && needsColdStartRetry)
                {
                    await Task.Delay(ColdStartRetryDelayMs).ConfigureAwait(false);
                    continue;
                }

                break;
            }
        }

        return null;
    }

    private static bool TryFindWidestBarInRenderer(
        nint renderer,
        int processId,
        out BarTarget bestBar,
        out bool needsColdStartRetry)
    {
        bestBar = default;
        needsColdStartRetry = false;

        var previousDpi = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(renderer));
        var acquired = new List<IAccessible>();
        try
        {
            var origin = new Point();
            if (!Owns(renderer, processId) ||
                !ClientToScreen(renderer, ref origin) ||
                !GetClientRect(renderer, out var client) ||
                client.Right <= 100 || client.Bottom <= 40)
            {
                return false;
            }

            var iid = typeof(IAccessible).GUID;
            if (AccessibleObjectFromWindow(renderer, unchecked((uint)-4), ref iid, out var document) != 0 ||
                document is null)
            {
                return false;
            }
            acquired.Add(document);

            // Chromium CEF disables its accessibility tree until the first MSAA query triggers an async wake-up.
            if (document.accChildCount <= 0)
            {
                needsColdStartRetry = true;
                return false;
            }

            // Read Chromium's document viewport bounds in the same MSAA coordinate space as child controls:
            // on mixed-DPI multi-monitor setups, CEF accLocation can be vertically shifted relative to Win32 ClientToScreen.
            bool hasDocBounds = false;
            int docLeft = 0, docTop = 0, docWidth = 0, docHeight = 0;
            try
            {
                document.accLocation(out docLeft, out docTop, out docWidth, out docHeight, 0);
                hasDocBounds = docWidth > 0 && docHeight > 0;
            }
            catch (COMException)
            {
                hasDocBounds = false;
            }

            var found = false;
            // Both minibar (slider-default) and vinyl page (slider-vinyl) mount "播放进度调节"; scan all
            // candidates and pick the widest valid in-bounds bar instead of stopping on a collapsed duplicate.
            foreach (var node in Descendants(document, 18, CancellationToken.None, acquired).Take(MaxAccessibleNodes))
            {
                if (Role(node) is not (GroupingRole or ClientRole or SliderRole) ||
                    !string.Equals(Name(node), "播放进度调节", StringComparison.Ordinal))
                {
                    continue;
                }

                node.accLocation(out int barLeft, out int barTop, out int width, out int height, 0);
                if (!TryMapAccessibleBarToClient(
                        barLeft, barTop, width, height,
                        origin.X, origin.Y, client.Right, client.Bottom,
                        hasDocBounds, docLeft, docTop, docWidth, docHeight,
                        out var x, out var y, out var mappedWidth))
                {
                    continue;
                }

                if (!found || mappedWidth > bestBar.Width)
                {
                    bestBar = new BarTarget(renderer, x, y, mappedWidth, client.Right);
                    found = true;
                }
            }

            return found;
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException or InvalidOperationException or
                                   NotSupportedException or ArgumentException or UnauthorizedAccessException)
        {
            // The renderer can be rebuilt while a command is being prepared.
            return false;
        }
        finally
        {
            ReleaseAccessibles(acquired);
            if (previousDpi != 0) SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    private static bool SendPointerWithWindowDpi(nint renderer, uint message, nint buttons, int x, int y)
    {
        var previousDpi = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(renderer));
        try
        {
            return SendPointer(renderer, message, buttons, x, y);
        }
        finally
        {
            if (previousDpi != 0) SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    /// <summary>
    /// 将 Chromium MSAA <c>accLocation</c> 矩形映射为渲染器真实客户区像素坐标；优先相对文档根视口（<paramref name="hasDocBounds"/>）
    /// 抵消跨屏混合 DPI 下的 Chromium MSAA 坐标偏移与缩放差异。
    /// Maps a Chromium MSAA <c>accLocation</c> bar rect into renderer client pixels, preferring document-viewport-relative
    /// projection to cancel mixed-DPI multi-monitor CEF accessibility coordinate shifts.
    /// </summary>
    internal static bool TryMapAccessibleBarToClient(
        int barLeft,
        int barTop,
        int barWidth,
        int barHeight,
        int originX,
        int originY,
        int clientWidth,
        int clientHeight,
        bool hasDocBounds,
        int docLeft,
        int docTop,
        int docWidth,
        int docHeight,
        out int mappedX,
        out int mappedY,
        out int mappedWidth)
    {
        mappedX = mappedY = mappedWidth = 0;
        if (barWidth <= 0 || barHeight <= 0 || clientWidth <= 100 || clientHeight <= 40)
            return false;

        if (hasDocBounds && docWidth > 100 && docHeight > 40)
        {
            var scaleX = (double)clientWidth / docWidth;
            var scaleY = (double)clientHeight / docHeight;
            mappedX = (int)Math.Round((barLeft - docLeft) * scaleX);
            mappedY = (int)Math.Round((barTop - docTop + barHeight / 2.0) * scaleY);
            mappedWidth = (int)Math.Round(barWidth * scaleX);
        }
        else
        {
            mappedX = barLeft - originX;
            mappedY = barTop - originY + barHeight / 2;
            mappedWidth = barWidth;
        }

        return mappedWidth >= 100 &&
               mappedX >= 0 &&
               mappedX + mappedWidth <= clientWidth + 2 &&
               mappedY >= 0 &&
               mappedY < clientHeight;
    }

    private readonly record struct BarTarget(nint Renderer, int X, int Y, int Width, int ClientRight);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint window, ref Point point);

    [DllImport("user32.dll")]
    private static extern nint GetWindowDpiAwarenessContext(nint window);
}
