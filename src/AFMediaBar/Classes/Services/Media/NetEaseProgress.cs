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
    // Only an uninterrupted readback can show the original clock kept advancing.
    // Never infer this from a timeout, an unavailable clock or a dropped selection.
    internal bool FollowedNaturalClock { get; init; }
    internal bool PromotionBlocked { get; init; }
    internal static NetEaseSeekResult Skipped => default;
    internal static NetEaseSeekResult Unconfirmed => new(true, false, 0, 0, false, default);
    internal static NetEaseSeekResult FromConfirmed(double position, double duration, bool isPaused, DateTimeOffset observedAt) =>
        new(true, true, position, duration, isPaused, observedAt);
}

internal static partial class NetEaseProgress
{
    private const int ClientRole = 10;
    private const int GroupingRole = 20;
    private const int SliderRole = 51;
    private const int MaxAccessibleNodes = 1200;
    internal const int ColdStartRetryDelayMs = 350;
    private const int PointerSettleDelayMs = 15;
    private const int ReadbackPollIntervalMs = 20;
    private const int ReadbackPollAttempts = 50;
    private const int CachedBarFastPollAttempts = 10;
    internal static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly object BarCacheGate = new();
    private static readonly TimeSpan BarCacheLifetime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan PrewarmCooldown = TimeSpan.FromSeconds(5);
    private static long _lastPrewarmTick;
    private static int _prewarmRunning;
    private static (nint Host, nint Renderer, int Pid, int ClientWidth, int ClientHeight, uint Dpi, BarTarget Bar, long CachedAt)? _cachedBar;
    private static readonly object LocateFailureGate = new();
    internal readonly record struct WindowState(int Pid, nint Host, bool Visible, bool Minimized)
    {
        internal static WindowState Read(int pid, nint host) =>
            new(pid, host, NativeMethods.IsWindowVisible(host), NativeMethods.IsIconic(host));

        internal bool ShouldWarmAfter(WindowState previous) =>
            Host != 0 && Visible && !Minimized && this != previous;
    }

    private static WindowState _observedWindow;
    private static (WindowState Window, long Tick)? _lastLocateFailure;

    /// <summary>
    /// 原生进度条定位失败后在该时间内如实报告「不可拖动」，避免提供松手必弹回的假进度条。
    /// After a native progress-bar locate failure, report the source as not seekable for this window instead of offering a slider that always snaps back.
    /// </summary>
    internal static readonly TimeSpan LocateFailureHonestyWindow = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 纯策略：只有宿主可达，且原生进度条已缓存或最近没有定位失败时才报告可拖动。
    /// Pure policy: report seekable only when the host is reachable and the native bar is cached or has not recently failed to locate.
    /// </summary>
    internal static bool ShouldReportSeekable(bool hostReachable, bool hasCachedBar, TimeSpan? sinceLocateFailure) =>
        hostReachable &&
        (hasCachedBar || sinceLocateFailure is not { } since || since >= LocateFailureHonestyWindow);

    private static void RecordLocateFailure(WindowState window)
    {
        lock (LocateFailureGate)
            _lastLocateFailure = (window, Stopwatch.GetTimestamp());
    }

    private static void ClearLocateFailure()
    {
        lock (LocateFailureGate)
            _lastLocateFailure = null;
    }

    private static TimeSpan? SinceLocateFailure(WindowState window)
    {
        lock (LocateFailureGate)
        {
            return _lastLocateFailure is { } failure && failure.Window == window
                ? Stopwatch.GetElapsedTime(failure.Tick)
                : null;
        }
    }

    internal static void PrewarmBarCache(int processId)
    {
        if (processId <= 0)
            return;

        var host = NetEaseTransport.FindHostWindow(processId);
        bool CanProbe() => Gate.CurrentCount != 0 && Owns(host, processId) &&
            NativeMethods.IsWindowVisible(host) && !NativeMethods.IsIconic(host);
        if (!CanProbe() || Volatile.Read(ref _prewarmRunning) != 0 || TryGetCachedBar(host, processId).HasValue)
            return;

        var nowTick = Stopwatch.GetTimestamp();
        var lastTick = Volatile.Read(ref _lastPrewarmTick);
        if (lastTick != 0 && Stopwatch.GetElapsedTime(lastTick, nowTick) < PrewarmCooldown)
            return;
        if (Interlocked.CompareExchange(ref _lastPrewarmTick, nowTick, lastTick) != lastTick)
            return;

        _ = Task.Run(async () =>
        {
            if (Interlocked.CompareExchange(ref _prewarmRunning, 1, 0) != 0)
                return;
            try
            {
                if (!CanProbe() || TryGetCachedBar(host, processId).HasValue)
                    return;
                var located = await LocateProgressBarAsync(host, processId, CanProbe).ConfigureAwait(false);
                if (!CanProbe() || TryGetCachedBar(host, processId).HasValue)
                    return;
                // A speculative miss during page load must not block the first real click.
                if (located is { } found)
                    CacheBar(host, processId, found);
            }
            catch
            {
                // Best-effort cache warm-up; live seek performs full discovery on miss.
            }
            finally
            {
                Interlocked.Exchange(ref _prewarmRunning, 0);
            }
        });
    }

    internal static bool CanSeek(int processId)
    {
        var host = NetEaseTransport.FindHostWindow(processId);
        if (!Owns(host, processId))
            return false;

        // A minimized CEF child can be laid out again even when the parked renderer is empty.
        var window = WindowState.Read(processId, host);
        bool warm;
        lock (LocateFailureGate)
        {
            warm = window.ShouldWarmAfter(_observedWindow);
            if (window != _observedWindow)
                _lastLocateFailure = null;
            _observedWindow = window;
        }
        if (warm) PrewarmBarCache(processId);
        var hostReachable = !window.Minimized || CollapsedBrowser(host, processId) != 0 ||
            HasSeekableRenderer(host, processId);
        return ShouldReportSeekable(hostReachable, TryGetCachedBar(host, processId).HasValue, SinceLocateFailure(window));
    }

    private static bool HasSeekableRenderer(nint host, int processId)
    {
        foreach (var renderer in Renderers(host, processId))
        {
            if (Owns(renderer, processId) &&
                GetClientRect(renderer, out var client) &&
                client.Right > 100 && client.Bottom > 40)
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsProgressBarAccessibleName(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return false;

        if (trimmed.Contains("音量", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("volume", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return string.Equals(trimmed, "播放进度调节", StringComparison.Ordinal) ||
               string.Equals(trimmed, "播放进度", StringComparison.Ordinal) ||
               string.Equals(trimmed, "进度调节", StringComparison.Ordinal) ||
               string.Equals(trimmed, "进度条", StringComparison.Ordinal) ||
               string.Equals(trimmed, "Progress", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "Playback progress", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsMainWindowForeground(int processId)
    {
        var foreground = NativeMethods.GetForegroundWindow();
        return Owns(foreground, processId) &&
            NativeMethods.IsWindowVisible(foreground) && !NativeMethods.IsIconic(foreground) &&
            foreground == NetEaseTransport.FindHostWindow(processId);
    }

    internal static async Task<NetEaseSeekResult> TrySeekAsync(
        int processId,
        double targetSeconds,
        double durationSeconds,
        double initialPositionSeconds,
        Func<bool> stillSelected,
        NetEaseLiveClockReader readClock,
        bool canSendTransport,
        bool allowPlayerWindow, bool dismissPromotion = false, CancellationToken token = default)
    {
        if (allowPlayerWindow && dismissPromotion) return NetEaseSeekResult.Skipped;
        if (!double.IsFinite(targetSeconds) || !double.IsFinite(durationSeconds) || durationSeconds <= 0 || !stillSelected())
            return NetEaseSeekResult.Skipped;

        var original = WindowState.Read(processId, NetEaseTransport.FindHostWindow(processId));
        bool shield = canSendTransport && !allowPlayerWindow && !dismissPromotion &&
                      CanShield(original) && MelosHasForeground();
#if MELOS_SEEK_TRIAL
        bool forceProtocol = shield && (NativeMethods.GetAsyncKeyState(NativeMethods.VK_SHIFT) & 0x8000) != 0;
#else
        const bool forceProtocol = false;
#endif
        if (!PlayerWindowAccess.CanControl(processId) || !BackgroundPlayerWindow.Responsive(original.Host, processId) ||
            !await Gate.WaitAsync(TimeSpan.FromMilliseconds(1200), token).ConfigureAwait(false))
            return NetEaseSeekResult.Skipped;
        try
        {
            return await Task.Run(async () =>
            {
                if (token.IsCancellationRequested || !stillSelected())
                    return NetEaseSeekResult.Skipped;

                var result = allowPlayerWindow || forceProtocol ? NetEaseSeekResult.Skipped :
                    await SeekAsync(processId, targetSeconds, durationSeconds, initialPositionSeconds,
                        stillSelected, readClock, canSendTransport, dismissPromotion).ConfigureAwait(false);
                if (dismissPromotion || result.PromotionBlocked) return result;
                if (result.Dispatched || !canSendTransport || !stillSelected())
                    return result;

                // Never replay an input whose outcome is uncertain, including a natural clock timeout.
                if (shield)
                    return await SeekShieldedAsync(original, targetSeconds, stillSelected, readClock, forceProtocol)
                        .ConfigureAwait(false);
                // Without a shield, only explicit consent or a foreground player permits --webcmd.
                if (!allowPlayerWindow && !IsMainWindowForeground(processId))
                    return result;

                double origin = 0;
                long sentAt = 0;
                bool CanDispatch()
                {
                    if (!stillSelected() || !readClock(out origin, out _, out _))
                        return false;
                    sentAt = Stopwatch.GetTimestamp();
                    return true;
                }

                var accepted = await NetEaseTransport.TrySeekAsync(targetSeconds, processId, CanDispatch, allowPlayerWindow)
                    .ConfigureAwait(false);
                if (!accepted.HasValue)
                    return result;

                // The launcher can take a second to exit. Include that time when excluding natural playback.
                var observed = await PollSeekConfirmationAsync(origin, targetSeconds, stillSelected, readClock,
                    dispatchedAtTimestamp: sentAt).ConfigureAwait(false);
                AppLogService.Current?.Info("Transport",
                    $"NetEase seek protocol explicit={allowPlayerWindow} accepted={accepted.Value} confirmed={observed.Confirmed}");
                return observed;
            }).ConfigureAwait(false);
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
        long? dispatchedAtTimestamp = null,
        double? playingDuration = null)
    {
        var dispatchedAt = dispatchedAtTimestamp ?? Stopwatch.GetTimestamp();
        var natural = playingDuration is > 0 && maxAttempts == ReadbackPollAttempts;
        var last = initialPosition;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            await Task.Delay(ReadbackPollIntervalMs).ConfigureAwait(false);
            if (!stillSelected())
                return NetEaseSeekResult.Unconfirmed;

            if (!readClock(out var actualPos, out var actualDur, out var actualPaused))
                return NetEaseSeekResult.Unconfirmed;

            var elapsed = Stopwatch.GetElapsedTime(dispatchedAt);
            natural = natural && IsNaturalPlaybackSample(initialPosition, targetSeconds, playingDuration.GetValueOrDefault(),
                last, actualPos, actualDur, actualPaused, elapsed);
            last = actualPos;
            if (IsSeekReadbackConfirmed(initialPosition, targetSeconds, actualDur, actualPos, actualPaused, elapsed, barWidth))
            {
                var observedAt = DateTimeOffset.UtcNow;
                return stillSelected()
                    ? NetEaseSeekResult.FromConfirmed(actualPos, actualDur, actualPaused, observedAt)
                    : NetEaseSeekResult.Unconfirmed;
            }
        }

        return natural && last - initialPosition >= 0.5 && stillSelected()
            ? NetEaseSeekResult.Unconfirmed with { FollowedNaturalClock = true }
            : NetEaseSeekResult.Unconfirmed;
    }

    internal static bool IsNaturalPlaybackSample(double origin, double target, double duration,
        double previous, double position, double actualDuration, bool paused, TimeSpan elapsed) =>
        !paused && double.IsFinite(target) && target >= 0 && target <= duration &&
        double.IsFinite(duration) && Math.Abs(duration - actualDuration) < 0.5 &&
        origin >= 0 && position >= previous && position < duration &&
        Math.Abs(position - origin - elapsed.TotalSeconds) <= 0.5 &&
        Math.Abs(position - target) >= 3 && Math.Abs(origin - target) >= 3;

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

        var unseekedProjected = Math.Clamp(initialPosition + (isPaused ? 0 : elapsedSeconds), 0, duration);
        return SeekMovement.IsProven(initialPosition, clampedTarget, unseekedProjected, observedPosition);
    }

    private static async Task<NetEaseSeekResult> SeekAsync(
        int processId,
        double targetSeconds,
        double durationSeconds,
        double initialPositionSeconds,
        Func<bool> stillSelected,
        NetEaseLiveClockReader readClock,
        bool canSendTransport, bool dismissPromotion)
    {
        var host = NetEaseTransport.FindHostWindow(processId);
        // Locating or clicking the CEF renderer must never change window visibility.
        if (!Owns(host, processId) || !stillSelected())
            return NetEaseSeekResult.Skipped;

        var collapsed = CollapsedBrowser(host, processId);
        if (collapsed != 0)
            return await SeekMinimizedAsync(host, collapsed, processId, targetSeconds, durationSeconds,
                stillSelected, readClock, dismissPromotion).ConfigureAwait(false);
        if (dismissPromotion) return NetEaseSeekResult.Skipped;
        if (NativeMethods.IsIconic(host) && !HasSeekableRenderer(host, processId))
            return NetEaseSeekResult.Skipped;

        var usedCachedBar = false;
        var bar = TryGetCachedBar(host, processId);
        if (bar.HasValue)
        {
            usedCachedBar = true;
        }
        else
        {
            var window = WindowState.Read(processId, host);
            if (SinceLocateFailure(window) is { } age && age < LocateFailureHonestyWindow)
                return NetEaseSeekResult.Skipped;
            // If the player is already in front, a validated absolute command can be sent
            // immediately. Let the independent prewarm job handle a cold accessibility tree.
            bar = await LocateProgressBarAsync(host, processId, stillSelected,
                retryColdStart: !canSendTransport || !IsMainWindowForeground(processId)).ConfigureAwait(false);
            if (bar is { } located)
                CacheBar(host, processId, located);
            else if (stillSelected() && WindowState.Read(processId, host) == window)
                RecordLocateFailure(window);
        }
        if (bar is not { } targetBar)
        {
            AppLogService.Current?.Info("Transport",
                $"NetEase seek skipped: native progress bar not found in renderer accessibility tree (pid={processId})");
            return NetEaseSeekResult.Skipped;
        }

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
            var observedAt = DateTimeOffset.UtcNow;
            if (!stillSelected()) return NetEaseSeekResult.Unconfirmed;
            if (freshBar is { } confirmedBar)
                CacheBar(host, processId, confirmedBar);
            return NetEaseSeekResult.FromConfirmed(currentPos, currentDur, currentPaused, observedAt);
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

                return NetEaseSeekResult.Unconfirmed; // The initial click was already dispatched.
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

    private static int ClickX(BarTarget targetBar, double targetSeconds, double durationSeconds)
    {
        var fraction = Math.Clamp(targetSeconds / durationSeconds, 0, 1);
        // Keep endpoint clicks just inside the track's hit area.
        return Math.Clamp(
            targetBar.X + 1 + (int)Math.Round((targetBar.Width - 2) * fraction),
            targetBar.X + 1,
            Math.Min(targetBar.X + targetBar.Width, targetBar.ClientRight) - 1);
    }

    private static async Task<bool?> DispatchBarClickAsync(
        BarTarget targetBar,
        int processId,
        double targetSeconds,
        double durationSeconds,
        Func<bool> stillSelected,
        bool primed = false)
    {
        if (targetBar.PromotionBlocked || !stillSelected() || !Owns(targetBar.Renderer, processId))
            return null;

        var clickX = ClickX(targetBar, targetSeconds, durationSeconds);
        // The minimized path has already hovered and re-read the narrow slider.
        if (!primed)
        {
            _ = SendPointerWithWindowDpi(targetBar.Renderer, 0x200, 0, clickX, targetBar.Y);
            await Task.Delay(PointerSettleDelayMs).ConfigureAwait(false);
            if (!stillSelected() || !Owns(targetBar.Renderer, processId)) return null;
        }

        var down = SendPointerWithWindowDpi(targetBar.Renderer, 0x201, 1, clickX, targetBar.Y);
        // The reattached child can take more than one frame to handle the press.
        // Release on the original renderer even if selection changed, never on a replacement.
        bool up;
        try
        {
            // Keep the same press alive through a CEF hover transition, never replay a click.
            if (primed && down)
            {
                await Task.Delay(35).ConfigureAwait(false);
                if (stillSelected() && Owns(targetBar.Renderer, processId))
                    SendPointerWithWindowDpi(targetBar.Renderer, 0x200, 1, clickX, targetBar.Y);
            }
            await Task.Delay(primed ? 70 : PointerSettleDelayMs).ConfigureAwait(false);
        }
        finally
        {
            up = Owns(targetBar.Renderer, processId) &&
                SendPointerWithWindowDpi(targetBar.Renderer, 0x202, 0, clickX, targetBar.Y);
        }
        return down && up;
    }

    private static BarTarget? TryGetCachedBar(nint host, int processId)
    {
        lock (BarCacheGate)
        {
            if (_cachedBar is not { } cached ||
                cached.Host != host ||
                cached.Pid != processId ||
                Stopwatch.GetElapsedTime(cached.CachedAt) > BarCacheLifetime ||
                !Owns(cached.Renderer, processId) ||
                cached.Dpi == 0 || NativeMethods.GetDpiForWindow(cached.Renderer) != cached.Dpi ||
                ClientSize(cached.Renderer) != (cached.ClientWidth, cached.ClientHeight))
            {
                return null;
            }
            return cached.Bar;
        }
    }

    private static void CacheBar(nint host, int processId, BarTarget bar)
    {
        var dpi = NativeMethods.GetDpiForWindow(bar.Renderer);
        if (dpi == 0 || ClientSize(bar.Renderer) is not { Width: > 0, Height: > 0 } client)
            return;
        ClearLocateFailure();
        lock (BarCacheGate)
        {
            _cachedBar = (host, bar.Renderer, processId, client.Width, client.Height, dpi, bar, Stopwatch.GetTimestamp());
        }
    }

    private static void ClearBarCache()
    {
        lock (BarCacheGate)
            _cachedBar = null;
    }

    private static async Task<BarTarget?> LocateProgressBarAsync(nint host, int processId, Func<bool> stillSelected,
        bool retryColdStart = true)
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

                if (retryColdStart && wakeAttempt == 0 && needsColdStartRetry)
                {
                    await Task.Delay(ColdStartRetryDelayMs).ConfigureAwait(false);
                    continue;
                }

                if (retryColdStart && needsColdStartRetry)
                {
                    AppLogService.Current?.Info("Transport",
                        $"NetEase renderer accessibility tree still empty after wake retry (pid={processId}, hwnd=0x{renderer:X})");
                }

                break;
            }
        }

        return null;
    }

    internal static void WakeEmptyDocument(nint renderer, IAccessible document, List<IAccessible> acquired)
    {
        var iid = typeof(IAccessible).GUID;
        // CEF can return an IA2 proxy for a busy, empty document. Query
        // Chromium's alert object and read the document properties together
        // to trigger web accessibility. Neither proxy alone was sufficient.
        const uint chromiumAlertObjectId = 1;
        _ = AccessibleObjectFromWindow(renderer, chromiumAlertObjectId, ref iid, out var alert);
        if (alert is not null) acquired.Add(alert);
        _ = document.get_accRole(0);
        _ = document.get_accState(0);
        var ia2 = ChromiumAccessibility.AcquireAccessible2(document);
        if (ia2 != 0) Marshal.Release(ia2);
        _ = document.get_accName(0);
        _ = document.get_accValue(0);
        document.accLocation(out _, out _, out _, out _, 0);
    }

    private static bool TryFindWidestBarInRenderer(
        nint renderer,
        int processId,
        out BarTarget bestBar,
        out bool needsColdStartRetry,
        nint inputWidget = 0)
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
                !GetClientRect(inputWidget != 0 ? inputWidget : renderer, out var client) ||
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

            if (document.accChildCount <= 0)
            {
                needsColdStartRetry = true;
                WakeEmptyDocument(renderer, document, acquired);
                return false;
            }

            return TryFindBarInDocument(document, renderer, inputWidget != 0,
                (origin.X, origin.Y), client, acquired, out bestBar);
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException or InvalidCastException or InvalidOperationException or
                                   NotSupportedException or ArgumentException or UnauthorizedAccessException)
        {
            // CEF can return an invalid VARIANT from accRole during a layout change.
            // Reacquire the document on the next bounded scan, before any button press.
            needsColdStartRetry = ex is InvalidCastException;
            return false;
        }
        finally
        {
            ReleaseAccessibles(acquired);
            if (previousDpi != 0) SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    internal static bool TryFindBarInDocument(IAccessible document, nint renderer, bool minimized,
        (int X, int Y) origin, NativeMethods.RECT client, List<IAccessible> acquired, out BarTarget bestBar)
    {
        bestBar = default;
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

        if (minimized && !hasDocBounds)
            return false;

        var found = false;
        int visited = 0;
        bool fullWidth = false;
        // Both minibar (slider-default) and vinyl page (slider-vinyl) mount "播放进度调节"; scan all
        // candidates and pick the widest valid in-bounds bar instead of stopping on a collapsed duplicate.
        foreach (var node in Descendants(document, 18, CancellationToken.None, acquired).Take(MaxAccessibleNodes))
        {
            visited++;
            var role = Role(node);
            if (minimized && role == DialogRole &&
                PromotionClose(node, docLeft, docTop, docWidth, docHeight, acquired) is not null)
            {
                // The modal alone is conclusive, even if CEF hasn't exposed the rail yet.
                // Never downgrade this to a locate miss that can fall through to --webcmd.
                bestBar = default(BarTarget) with { PromotionBlocked = true };
                return true;
            }
            if (fullWidth)
            {
                if (visited >= PromotionScanNodes) break;
                continue;
            }
            if (role is not (GroupingRole or ClientRole or SliderRole) ||
                !IsProgressBarAccessibleName(Name(node)))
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
                bestBar = new BarTarget(renderer, x, y, mappedWidth, client.Right, RailHeight: height);
                found = true;
                // A named, full-width rail is already the widest possible match.
                // Avoid enumerating the rest of the library across process boundaries.
                // A modal can follow the slider in accessibility order. In the minimized
                // view, finish the same bounded prefix the explicit dismiss action examines.
                fullWidth = x == 0 && mappedWidth == client.Right;
                if (fullWidth && (!minimized || visited >= PromotionScanNodes))
                    return true;
            }
        }

        return found;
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

    internal readonly record struct BarTarget(nint Renderer, int X, int Y, int Width, int ClientRight, bool PromotionBlocked = false, int RailHeight = 0);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint window, ref Point point);

    [DllImport("user32.dll")]
    private static extern nint GetWindowDpiAwarenessContext(nint window);
}
