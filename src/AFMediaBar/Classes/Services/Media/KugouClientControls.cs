using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Accessibility;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 酷狗客户端读取到的播放时间轴与循环模式快照。
/// Playback timeline and repeat-mode snapshot read from the KuGou desktop client.
/// </summary>
internal sealed record KugouClientState(
    double Position,
    double Duration,
    DateTimeOffset UpdatedAt,
    MediaRepeatMode RepeatMode,
    bool CanSeek = false,
    bool UsesPercentFallback = false,
    string? VerifiedCredits = null,
    string? CaptionLyricsArtist = null,
    nint ClockWindow = default,
    int ClockProcessId = 0,
    DateTimeOffset CaptionVerifiedAt = default);

/// <summary>
/// 酷狗客户端单次非阻塞读取结果，区分"锁正被其他酷狗操作占用"与"窗口确实不可读"。
/// Result of a single non-blocking KuGou read, distinguishing lock contention (<see cref="IsBusy"/>) from an unreadable window.
/// </summary>
internal readonly record struct KugouReadOutcome(KugouClientState? State, bool IsBusy, string? Miss = null);

/// <summary>
/// 进度滑块百分比回退的平滑锚点：记录同一 1% 区间内的上次采样时刻与估计进度，避免轮询抖动回弹。
/// Smoothing anchor for slider-percent fallback: tracks the previous observation within the same 1% bucket to avoid backward snapping.
/// </summary>
internal readonly record struct PercentFallbackAnchor(
    string TrackKey,
    int PercentBucket,
    DateTimeOffset ObservedAt,
    double EstimatedPosition);

internal static partial class KugouClientControls
{
    private const string WindowClass = "kugou_ui";
    internal static readonly string[] PlayerProcesses = ["KuGou", "KuGouMusic", "kgmusic", "KuGouConcept"];
    private const int SliderRole = 51;
    private const int LinkRole = 30;
    private const int TextRole = 41;
    private const int ButtonRole = 43;
    private const int StateInvisible = 0x8000;
    private const int FooterSearchDepth = 6;
    private const int MaxFooterScanNodes = 200;
    private const int PointerSettleDelayMs = 15;
    private const int TrackDurationCacheCapacity = 64;
    private static readonly SemaphoreSlim Access = new(1, 1);
    private static readonly LruCache<string, double> KnownTrackDurations = new(TrackDurationCacheCapacity);
    private static readonly object PercentFallbackGate = new();
    private static PercentFallbackAnchor? _lastPercentFallbackAnchor;

    private sealed record PlayerView(
        nint Handle,
        int ProcessId,
        KugouClientState State,
        IAccessible? ModeButton,
        bool UsedPercentFallback = false);
    private readonly record struct SliderTarget(nint TargetHwnd, int X, int Y, int Width, int ClientRight);
    internal readonly record struct WindowCandidate(nint Window, int ProcessId, bool Visible, bool Minimized, long Area);

    /// <summary>
    /// 判断媒体来源标识是否属于酷狗音乐桌面客户端（兼容标准 EXE、路径、MS Store / MSIX 打包与品牌化 AUMId，排除浏览器与无关附属产品）。
    /// Determines whether a source identifier belongs to the KuGou Music desktop client (including standard executables,
    /// paths, and MS Store / packaged AUMIds while excluding browsers and unrelated companion apps).
    /// </summary>
    internal static bool IsSource(string? sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
            return false;
        var trimmed = sourceId.Trim();
        if (MediaSourceKindPolicy.IsBrowser(trimmed))
            return false;
        if (trimmed is "酷狗音乐" or "酷狗概念版" ||
            string.Equals(trimmed, "kugou", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "kgmusic", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "kugoumusic", StringComparison.OrdinalIgnoreCase))
            return true;

        var fileName = System.IO.Path.GetFileName(trimmed);
        if (string.Equals(fileName, "KuGou.exe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(fileName, "KuGouMusic.exe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(fileName, "kgmusic.exe", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!MediaSourceKindPolicy.MatchesSourceId(trimmed, MediaSourceKindPolicy.KugouIdFragments))
            return false;

        return trimmed.Contains('!', StringComparison.Ordinal) ||
               trimmed.Contains("kugoumusic", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("kgmusic", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("kugou.music", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("kugou_music", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("kugou-music", StringComparison.OrdinalIgnoreCase) ||
               (fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                MediaSourceKindPolicy.MatchesSourceId(fileName, MediaSourceKindPolicy.KugouIdFragments));
    }

    /// <summary>
    /// 尝试非阻塞读取酷狗当前播放状态，并明确返回是否因信号量正被收藏/跳转/切模式操作占用而跳过。
    /// Attempts a non-blocking read of KuGou's current playback state, explicitly reporting when the access lock is busy.
    /// </summary>
    internal static async Task<KugouReadOutcome> TryReadAsync(
        MediaSnapshot snapshot,
        CancellationToken token,
        double knownDurationSeconds = 0,
        bool uniqueNativeSession = false,
        KugouClientState? previous = null)
    {
        if (!IsPlayable(snapshot))
            return new KugouReadOutcome(null, IsBusy: false);

        try
        {
            // A hidden player can stop responding midway through a tree walk. The
            // worker keeps the KuGou permit, not the global playback-mode queue.
            var outcome = await PlayerWindowAccess.ReadBoundedAsync<KugouReadOutcome?>(Access, deadline =>
            {
                var state = ReadPlayer(snapshot, deadline, keepModeButton: false, knownDurationSeconds)?.State;
                deadline.ThrowIfCancellationRequested();
                string? miss = null;
                state ??= ReadCaptionLyricsClock(snapshot, uniqueNativeSession, deadline, previous, out miss);
                return Task.FromResult<KugouReadOutcome?>(new(state, IsBusy: false, Miss: state is null ? miss : null));
            }, token, TimeSpan.FromSeconds(2), waitForAccess: false,
                busyResult: new KugouReadOutcome(null, IsBusy: true)).ConfigureAwait(false);
            return outcome ?? new KugouReadOutcome(null, IsBusy: false, Miss: "read-timeout");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return new KugouReadOutcome(null, IsBusy: false);
        }
    }

    /// <summary>
    /// 读取酷狗当前播放状态（包装 <see cref="TryReadAsync"/>，可选传入已知曲目总时长供滑块百分比回退使用）。
    /// Reads KuGou's current playback state (wraps <see cref="TryReadAsync"/> with optional known track duration for percent fallback).
    /// </summary>
    internal static async Task<KugouClientState?> ReadAsync(
        MediaSnapshot snapshot,
        CancellationToken token,
        double knownDurationSeconds = 0) =>
        (await TryReadAsync(snapshot, token, knownDurationSeconds).ConfigureAwait(false)).State;

    // BUG-534: the footer displays whole seconds. A playing 00:42 can mean any
    // time in [42,43). Reuse the projection only inside that interval. A new
    // song resets previous upstream and explicit seek readback bypasses this.
    internal static KugouClientState ReconcileClock(
        KugouClientState? previous, KugouClientState sample, bool playing, double playbackRate)
    {
        if (previous is null || previous.Duration != sample.Duration || previous.UpdatedAt == default)
            return sample;
        if (sample.UpdatedAt < previous.UpdatedAt)
            return previous;
        if (sample.UsesPercentFallback || previous.UsesPercentFallback)
            return sample;

        var seconds = (sample.UpdatedAt - previous.UpdatedAt).TotalSeconds;
        var rate = playbackRate > 0 && double.IsFinite(playbackRate) ? playbackRate : 1;
        var projected = previous.Position + (playing ? seconds * rate : 0);
        return projected > sample.Position && projected < sample.Position + 1 && projected <= sample.Duration
            ? sample with { Position = projected }
            : sample;
    }

    /// <summary>
    /// 构造用于酷狗曲目时长缓存与百分比回退平滑的归一化曲目键。
    /// Builds a normalized track key for KuGou's duration cache and slider-percent fallback smoothing.
    /// </summary>
    internal static string BuildTrackCacheKey(string? title, string? artist)
    {
        var normalizedTitle = string.IsNullOrWhiteSpace(title) ? string.Empty : NormalizeTrackText(title);
        var normalizedArtist = string.IsNullOrWhiteSpace(artist) ? string.Empty : NormalizeTrackText(artist);
        return $"{normalizedTitle}\u001f{normalizedArtist}";
    }

    /// <summary>
    /// 记录从酷狗底栏真实时钟核验到的曲目总时长，供后续"限时免费听"覆盖时钟时回退计算进度。
    /// Caches a verified track duration read from KuGou's footer clock for fallback calculation when trial text hides the clock.
    /// </summary>
    internal static void RememberTrackDuration(string? title, string? artist, double durationSeconds)
    {
        if (string.IsNullOrWhiteSpace(title) || !double.IsFinite(durationSeconds) || durationSeconds <= 0)
            return;
        KnownTrackDurations.Set(BuildTrackCacheKey(title, artist), durationSeconds);
    }

    /// <summary>
    /// 尝试从有界 LRU 缓存读取已核验的酷狗曲目总时长。
    /// Attempts to retrieve a previously verified track duration from the bounded LRU cache.
    /// </summary>
    internal static bool TryGetRememberedTrackDuration(string? title, string? artist, out double durationSeconds)
    {
        durationSeconds = 0;
        if (string.IsNullOrWhiteSpace(title))
            return false;
        return KnownTrackDurations.TryGetValue(BuildTrackCacheKey(title, artist), out durationSeconds) &&
               double.IsFinite(durationSeconds) && durationSeconds > 0;
    }

    /// <summary>
    /// 重置酷狗时长缓存与百分比回退锚点（仅用于单元测试隔离）。
    /// Resets KuGou's duration cache and slider-percent smoothing anchor (for unit-test isolation).
    /// </summary>
    internal static void ClearFallbackStateForTests()
    {
        KnownTrackDurations.Clear();
        ClearPercentFallbackAnchor();
    }

    private static void ClearPercentFallbackAnchor()
    {
        lock (PercentFallbackGate)
        {
            _lastPercentFallbackAnchor = null;
        }
    }

    /// <summary>
    /// 解析酷狗进度滑块的百分比数值文本（如 <c>"21%"</c>）为 <c>[0, 1]</c> 归一化比例。
    /// Parses KuGou's progress slider percentage text (such as <c>"21%"</c>) into a normalized <c>[0, 1]</c> fraction.
    /// </summary>
    internal static bool TryParseSliderPercent(string? value, out double fraction)
    {
        fraction = 0;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var trimmed = value.Trim();
        if (!trimmed.EndsWith('%'))
            return false;

        var numberPart = trimmed[..^1].Trim();
        if (!double.TryParse(numberPart, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var percent) ||
            !double.IsFinite(percent) || percent < 0 || percent > 100)
        {
            return false;
        }

        fraction = Math.Clamp(percent / 100.0, 0, 1);
        return true;
    }

    /// <summary>
    /// 在酷狗底栏时钟被"限时免费听"等提示覆盖时，根据进度滑块百分比与已知总时长计算单调平滑的回退播放位置：
    /// 播放中停留在同一 1% 区间时按经过时间平滑推进在 <c>[bucketStart, bucketEnd)</c> 内；区间变化、暂停或切歌时干净锚定到 <c>duration * fraction</c>。
    /// Computes a monotonic fallback playback position from slider percentage and known duration when the footer clock is hidden:
    /// smoothly advances within <c>[bucketStart, bucketEnd)</c> while playing in the same 1% bucket, and cleanly anchors to
    /// <c>duration * fraction</c> on bucket change, pause, seek, or track switch.
    /// </summary>
    internal static double ResolvePercentFallbackPosition(
        string trackKey,
        double fraction,
        double durationSeconds,
        bool isPlaying,
        DateTimeOffset now,
        PercentFallbackAnchor? previous,
        out PercentFallbackAnchor nextAnchor)
    {
        var clampedDuration = double.IsFinite(durationSeconds) && durationSeconds > 0 ? durationSeconds : 0;
        var clampedFraction = double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0;
        var bucket = (int)Math.Round(clampedFraction * 100.0, MidpointRounding.AwayFromZero);
        var bucketStart = Math.Clamp(clampedDuration * clampedFraction, 0, clampedDuration);

        var position = bucketStart;
        if (isPlaying &&
            clampedDuration > 0 &&
            previous is { } prev &&
            string.Equals(prev.TrackKey, trackKey, StringComparison.Ordinal) &&
            prev.PercentBucket == bucket &&
            now >= prev.ObservedAt)
        {
            var elapsed = Math.Max(0, (now - prev.ObservedAt).TotalSeconds);
            var bucketSpan = clampedDuration * 0.01;
            var bucketEnd = Math.Clamp(clampedDuration * (clampedFraction + 0.01), bucketStart, clampedDuration);
            var bucketCeiling = clampedFraction >= 1.0
                ? clampedDuration
                : Math.Max(bucketStart, bucketEnd - Math.Min(0.05, bucketSpan * 0.05));
            var basePosition = Math.Clamp(prev.EstimatedPosition, bucketStart, bucketCeiling);
            position = Math.Clamp(basePosition + elapsed, bucketStart, bucketCeiling);
        }

        nextAnchor = new PercentFallbackAnchor(trackKey, bucket, now, position);
        return position;
    }

    internal static double ResolveFallbackDuration(MediaSnapshot snapshot, double knownDurationSeconds)
    {
        // A previous edit of the recording can share the same title and artist.
        if (double.IsFinite(snapshot.Duration) && snapshot.Duration > 0)
            return snapshot.Duration;
        if (double.IsFinite(knownDurationSeconds) && knownDurationSeconds > 0)
            return knownDurationSeconds;
        return TryGetRememberedTrackDuration(snapshot.Title, snapshot.Artist, out var cached) ? cached : 0;
    }

    internal static async Task<KugouClientState?> TrySeekAsync(
        MediaSnapshot snapshot,
        double positionSeconds,
        Func<bool> stillSelected,
        CancellationToken token)
    {
        if (!IsPlayable(snapshot) || !double.IsFinite(positionSeconds) || !stillSelected())
            return null;

        var acquired = false;
        try
        {
            if (!await Access.WaitAsync(TimeSpan.FromMilliseconds(800), token).ConfigureAwait(false))
                return null;
            acquired = true;

            return await Task.Run(async () =>
            {
                if (!stillSelected())
                    return null;

                var (hwnd, processId) = FindWindow(snapshot);
                if (hwnd == 0 || processId <= 0 || !BackgroundPlayerWindow.Owns(hwnd, processId) || !IsWindowEnabled(hwnd))
                    return null;

                // kugou_ui 常驻 WS_EX_LAYERED，无需也不应通过后台显窗辅助类强行唤醒显示；
                // 直接使用客户区/相对根节点的未缩放指针消息即可在可见、最小化与托盘隐藏态下无闪烁精准跳转。
                // kugou_ui permanently carries WS_EX_LAYERED; skip the background-unhide helper (which rejects layered
                // windows or would flash hidden windows) and dispatch client pointer messages directly.
                if (!stillSelected() || !MatchesCaption(ReadCaption(hwnd), snapshot.Title, snapshot.Artist))
                    return null;

                if (!TryReadPlayerAndSlider(hwnd, processId, snapshot, token, out var beforeState, out var slider) ||
                    beforeState is not { Duration: > 0 })
                    return null;

                var duration = beforeState.Duration;
                var target = Math.Clamp(positionSeconds, 0, duration);
                if (beforeState.Position == target)
                    return beforeState with { UpdatedAt = DateTimeOffset.UtcNow };

                ClearPercentFallbackAnchor();
                var dispatchedAt = Stopwatch.GetTimestamp();
                if (!await DispatchSliderClickAsync(processId, slider, target, duration, stillSelected, token).ConfigureAwait(false))
                    return null;

                var retried = false;
                for (var attempt = 0; attempt < 20; attempt++)
                {
                    await Task.Delay(attempt < 8 ? 50 : 90, token).ConfigureAwait(false);
                    if (!stillSelected() || !BackgroundPlayerWindow.Owns(hwnd, processId) || !IsWindowEnabled(hwnd) ||
                        !MatchesCaption(ReadCaption(hwnd), snapshot.Title, snapshot.Artist))
                        return null;

                    if (ReadPlayerForWindow(hwnd, processId, snapshot, token, keepModeButton: false,
                        knownDurationSeconds: duration, resetPercentSmoothing: true) is { State.Duration: > 0 } after)
                    {
                        var elapsed = Stopwatch.GetElapsedTime(dispatchedAt);
                        var effectiveBarWidth = after.UsedPercentFallback ? 100 : slider.Width;
                        if (IsSeekClockConfirmed(beforeState.Position, target, after.State.Duration, snapshot.IsPlaying,
                            elapsed, after.State.Position, effectiveBarWidth))
                        {
                            return after.State;
                        }
                    }

                    // 若约 400ms 后酷狗原生时钟仍未移动，重新读取滑块坐标并静默补点一次，兜底布局刷新或首击落空。
                    // If Kugou's footer clock hasn't moved by ~400ms, re-locate the slider and retry once cleanly.
                    if (attempt == 7 && !retried)
                    {
                        retried = true;
                        if (TryReadPlayerAndSlider(hwnd, processId, snapshot, token, out var freshState, out var freshSlider,
                            out var freshUsedPercentFallback, resetPercentSmoothing: true) &&
                            freshState is { Duration: > 0 })
                        {
                            var elapsedSoFar = Stopwatch.GetElapsedTime(dispatchedAt);
                            var freshEffectiveBarWidth = freshUsedPercentFallback ? 100 : freshSlider.Width;
                            if (IsSeekClockConfirmed(beforeState.Position, target, freshState.Duration, snapshot.IsPlaying,
                                elapsedSoFar, freshState.Position, freshEffectiveBarWidth))
                                return freshState;

                            slider = freshSlider;
                            duration = freshState.Duration;
                            target = Math.Clamp(positionSeconds, 0, duration);
                            ClearPercentFallbackAnchor();
                            dispatchedAt = Stopwatch.GetTimestamp();
                            if (!await DispatchSliderClickAsync(processId, slider, target, duration, stillSelected, token).ConfigureAwait(false))
                                return null;
                        }
                    }
                }

                return null;
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            if (acquired)
                Access.Release();
        }
    }

    internal static bool IsSeekClockConfirmed(
        double initialPosition,
        double targetPosition,
        double duration,
        bool isPlaying,
        TimeSpan elapsed,
        double observedPosition,
        int barWidth = 300)
    {
        if (!double.IsFinite(initialPosition) || !double.IsFinite(targetPosition) ||
            !double.IsFinite(duration) || duration <= 0 || !double.IsFinite(observedPosition))
        {
            return false;
        }

        var clampedTarget = Math.Clamp(targetPosition, 0, duration);
        var elapsedSeconds = Math.Max(0, elapsed.TotalSeconds);
        var expected = Math.Clamp(clampedTarget + (isPlaying ? elapsedSeconds : 0), 0, duration);
        // Kugou's footer clock has 1-second resolution; allow pixel-step + 1s quantization margin.
        var tolerance = Math.Max(2.5, duration / Math.Max(80, barWidth) * 2.5 + 1.0);
        if (Math.Abs(observedPosition - expected) > tolerance)
            return false;

        var unseekedProjected = Math.Clamp(initialPosition + (isPlaying ? elapsedSeconds : 0), 0, duration);
        return SeekMovement.IsProven(initialPosition, clampedTarget, unseekedProjected, observedPosition, maximumThreshold: 1.5);
    }

    private static async Task<bool> DispatchSliderClickAsync(
        int processId,
        SliderTarget slider,
        double targetSeconds,
        double durationSeconds,
        Func<bool> stillSelected,
        CancellationToken token)
    {
        if (!stillSelected() || !BackgroundPlayerWindow.Owns(slider.TargetHwnd, processId) || slider.Width < 40 || durationSeconds <= 0)
            return false;

        var fraction = Math.Clamp(targetSeconds / durationSeconds, 0, 1);
        var clickX = Math.Clamp(
            slider.X + 1 + (int)Math.Round((slider.Width - 2) * fraction),
            slider.X + 1,
            Math.Min(slider.X + slider.Width, slider.ClientRight) - 1);

        _ = SendPointerWithWindowDpi(slider.TargetHwnd, 0x200, 0, clickX, slider.Y);
        await Task.Delay(PointerSettleDelayMs, token).ConfigureAwait(false);
        if (!stillSelected() || !BackgroundPlayerWindow.Owns(slider.TargetHwnd, processId))
            return false;

        var down = SendPointerWithWindowDpi(slider.TargetHwnd, 0x201, 1, clickX, slider.Y);
        bool up = false;
        try { await Task.Delay(PointerSettleDelayMs, token).ConfigureAwait(false); }
        finally
        {
            if (BackgroundPlayerWindow.Owns(slider.TargetHwnd, processId))
                up = SendPointerWithWindowDpi(slider.TargetHwnd, 0x202, 0, clickX, slider.Y);
        }
        return down && up;
    }

    private static bool SendPointerWithWindowDpi(nint window, uint message, nint buttons, int x, int y)
    {
        var previousDpi = BackgroundPlayerWindow.SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(window));
        try
        {
            return BackgroundPlayerWindow.SendPointer(window, message, buttons, x, y);
        }
        finally
        {
            if (previousDpi != 0)
                BackgroundPlayerWindow.SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    internal static async Task<bool?> CycleModeAsync(MediaSnapshot snapshot, CancellationToken token)
    {
        if (!IsPlayable(snapshot))
            return null;

        var acquired = false;
        try
        {
            if (!await Access.WaitAsync(TimeSpan.FromMilliseconds(800), token).ConfigureAwait(false))
                return null;
            acquired = true;

            return await Task.Run(async () =>
            {
                var before = ReadPlayer(snapshot, token, keepModeButton: true, knownDurationSeconds: snapshot.Duration);
                try
                {
                    var inputBeforeOpen = ReadInputTime();
                    if (before?.ModeButton is null || FindModeMenu(before.ProcessId) != 0 ||
                        !MatchesCaption(ReadCaption(before.Handle), snapshot.Title, snapshot.Artist))
                        return (bool?)null;

                    var (requestedMode, menuLabel) = before.State.RepeatMode switch
                    {
                        MediaRepeatMode.All => (MediaRepeatMode.Shuffle, "随机播放"),
                        MediaRepeatMode.Shuffle => (MediaRepeatMode.One, "单曲循环"),
                        MediaRepeatMode.One => (MediaRepeatMode.Once, "单曲播放"),
                        MediaRepeatMode.Once => (MediaRepeatMode.Off, "顺序播放"),
                        _ => (MediaRepeatMode.All, "列表循环")
                    };
                    nint openedMenu = 0;
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        before.ModeButton.accDoDefaultAction(0);
                        for (var attempt = 0; attempt < 4; attempt++)
                        {
                            // Capture the menu before honoring cancellation so the original popup
                            // can still be dismissed if the user switched sources during this wait.
                            await Task.Delay(100).ConfigureAwait(false);
                            var menu = FindModeMenu(before.ProcessId);
                            if (openedMenu == 0) openedMenu = menu;
                            token.ThrowIfCancellationRequested();
                            if (menu == 0)
                                continue;
                            if (menu != openedMenu) return false;

                            var popupAcquired = new List<IAccessible>();
                            try
                            {
                                if (OpenAccessibility(menu, popupAcquired) is not { } popup)
                                    continue;
                                var matches = Children(popup, popupAcquired)
                                    .SelectMany(child => Children(child, popupAcquired))
                                    .Where(item =>
                                        Role(item) == ButtonRole && Name(item) == menuLabel && (Convert.ToInt32(item.get_accState(0)) & 1) == 0)
                                    .Take(2).ToArray();
                                if (matches.Length != 1 || !MatchesCaption(ReadCaption(before.Handle), snapshot.Title, snapshot.Artist))
                                    return false;

                                token.ThrowIfCancellationRequested();
                                try { matches[0].accDoDefaultAction(0); }
                                catch (COMException)
                                {
                                    // An invoked menu item can close its own accessibility object before the call returns.
                                }
                            }
                            finally
                            {
                                ReleaseAll(popupAcquired);
                            }

                            for (var check = 0; check < 3; check++)
                            {
                                await Task.Delay(120, token).ConfigureAwait(false);
                                if (ReadPlayer(snapshot, token, keepModeButton: false, knownDurationSeconds: snapshot.Duration) is { } after &&
                                    after.Handle == before.Handle &&
                                    after.State.RepeatMode == requestedMode)
                                {
                                    openedMenu = 0;
                                    return true;
                                }
                            }
                            return false;
                        }
                    }
                    catch (Exception error) when (IsAccessibilityFailure(error))
                    {
                        return false;
                    }
                    finally
                    {
                        DismissOwnedModeMenu(openedMenu, before.Handle, before.ProcessId, inputBeforeOpen, ReadInputTime());
                    }
                    return false;
                }
                finally
                {
                    ReleaseOne(before?.ModeButton);
                }
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            if (acquired)
                Access.Release();
        }
    }

    private static bool IsPlayable(MediaSnapshot snapshot) =>
        snapshot.IsConnected && IsSource(snapshot.SourceId) && !string.IsNullOrWhiteSpace(snapshot.Title);

    private static PlayerView? ReadPlayer(
        MediaSnapshot snapshot,
        CancellationToken token,
        bool keepModeButton,
        double knownDurationSeconds = 0)
    {
        var (hwnd, processId) = FindWindow(snapshot);
        if (hwnd == 0 || !BackgroundPlayerWindow.Responsive(hwnd, processId))
            return null;

        return ReadPlayerForWindow(hwnd, processId, snapshot, token, keepModeButton, knownDurationSeconds);
    }

    private static PlayerView? ReadPlayerForWindow(
        nint hwnd,
        int processId,
        MediaSnapshot snapshot,
        CancellationToken token,
        bool keepModeButton,
        double knownDurationSeconds = 0,
        bool resetPercentSmoothing = false)
    {
        var acquired = new List<IAccessible>();
        IAccessible? preserved = null;
        try
        {
            if (OpenAccessibility(hwnd, acquired) is not { } root)
                return null;

            var footer = FindFooter(root, FooterSearchDepth, token, acquired);
            if (footer is null)
                return null;

            var progressSlider = FindProgressSlider(footer, token, acquired);
            var modeButton = FindModeButton(footer, token, acquired);
            if (TryReadTimelineFromFooter(
                hwnd, footer, progressSlider, snapshot, knownDurationSeconds, resetPercentSmoothing, token, acquired,
                out var position, out var duration, out var observedAt, out var usedPercentFallback, out var credits))
            {
                preserved = keepModeButton ? modeButton : null;
                return new PlayerView(
                    hwnd,
                    processId,
                    new KugouClientState(
                        position,
                        duration,
                        observedAt,
                        modeButton is null ? MediaRepeatMode.Unavailable : ReadMode(Name(modeButton)),
                        CanSeek: progressSlider is not null, UsesPercentFallback: usedPercentFallback, VerifiedCredits: credits,
                        ClockWindow: hwnd, ClockProcessId: processId),
                    preserved,
                    usedPercentFallback);
            }
        }
        catch (Exception error) when (IsAccessibilityFailure(error))
        {
            // Client shutdown and page replacement can invalidate accessibility objects between reads.
        }
        finally
        {
            ReleaseAll(acquired, preserved);
        }
        return null;
    }

    // The clock accepts shortened captions. Artist enrichment needs stronger
    // evidence: the full versioned title and an exact first (or complete) credit.
    internal static string? VerifiedCaptionCredits(string caption, string title, string artist)
    {
        if (!TryReadCaptionTrack(caption, out var displayed, out var credits) ||
            CollapsePunctuationSpacing(NormalizeTrackText(displayed)) != CollapsePunctuationSpacing(NormalizeTrackText(title)) ||
            credits.EndsWith("...", StringComparison.Ordinal) || credits.EndsWith('…'))
            return null;
        var expected = SplitArtists(NormalizeTrackText(artist));
        var listed = SplitArtists(NormalizeTrackText(credits));
        return listed.Length > 1 && (expected.SequenceEqual(listed) || expected.Length == 1 && expected[0] == listed[0])
            ? credits : null;
    }

    private static bool TryReadTimelineFromFooter(
        nint hwnd,
        IAccessible footer,
        IAccessible? progressSlider,
        MediaSnapshot snapshot,
        double knownDurationSeconds,
        bool resetPercentSmoothing,
        CancellationToken token,
        ICollection<IAccessible> acquired,
        out double position,
        out double duration,
        out DateTimeOffset observedAt,
        out bool usedPercentFallback,
        out string? credits)
    {
        credits = null;
        position = 0;
        duration = 0;
        observedAt = DateTimeOffset.UtcNow;
        usedPercentFallback = false;

        if (TryReadClockFromFooter(footer, snapshot, token, acquired, out position, out duration, out var conflict))
        {
            var caption = ReadCaption(hwnd);
            if (!MatchesCaption(caption, snapshot.Title, snapshot.Artist))
                return false;
            credits = VerifiedCaptionCredits(caption, snapshot.Title, snapshot.Artist);

            RememberTrackDuration(snapshot.Title, snapshot.Artist, duration);
            ClearPercentFallbackAnchor();
            observedAt = DateTimeOffset.UtcNow;
            return true;
        }

        // VIP 试听曲目在酷狗底栏会用"限时免费听"替换 MM:SS / MM:SS 时钟文本，但进度滑块仍持续更新百分比 accValue；
        // 结合已知/缓存的曲目总时长与 1% 区间内平滑推进，可无缝恢复时间轴、跳转与播放模式控制。
        // On VIP trial tracks KuGou overwrites the footer clock with text such as "限时免费听", while the progress slider
        // still reports a percentage accValue. Combine it with cached/known duration to preserve timeline, seek, and mode control.
        if (conflict) return false;
        var fallbackCaption = ReadCaption(hwnd);
        if (progressSlider is null ||
            !TryParseSliderPercent(Value(progressSlider), out var fraction) ||
            !MatchesCaption(fallbackCaption, snapshot.Title, snapshot.Artist))
        {
            return false;
        }

        credits = VerifiedCaptionCredits(fallbackCaption, snapshot.Title, snapshot.Artist);
        duration = ResolveFallbackDuration(snapshot, knownDurationSeconds);
        if (duration <= 0)
            return false;

        var trackKey = BuildTrackCacheKey(snapshot.Title, snapshot.Artist);
        observedAt = DateTimeOffset.UtcNow;
        lock (PercentFallbackGate)
        {
            var previous = resetPercentSmoothing ? null : _lastPercentFallbackAnchor;
            position = ResolvePercentFallbackPosition(
                trackKey,
                fraction,
                duration,
                snapshot.IsPlaying,
                observedAt,
                previous,
                out var nextAnchor);
            _lastPercentFallbackAnchor = nextAnchor;
        }

        usedPercentFallback = true;
        return true;
    }

    /// <summary>
    /// 将无障碍滑块矩形映射到目标窗口客户区点击坐标：主窗最小化（276×45 占位客户区）或隐藏至托盘时直接使用相对
    /// <c>root.accLocation</c> 的未缩放坐标；窗口正常可见时兼容混合 DPI 比例映射。
    /// Maps an accessible slider bounding box into target-window client click coordinates: uses unscaled root-relative
    /// coordinates when the main window is minimized (avoiding the 276x45 minimized stub) or tray-hidden, and supports
    /// mixed-DPI scaling while the window is normally visible.
    /// </summary>
    internal static bool TryMapSliderInWindow(
        bool isMainWindow,
        bool isWindowMinimizedOrHidden,
        int barLeft,
        int barTop,
        int barWidth,
        int barHeight,
        bool hasRootBounds,
        int rootLeft,
        int rootTop,
        int rootWidth,
        int rootHeight,
        bool hasClientBounds,
        int clientOriginX,
        int clientOriginY,
        int clientRight,
        int clientBottom,
        out int mappedX,
        out int mappedY,
        out int mappedWidth,
        out int clampRight)
    {
        mappedX = 0;
        mappedY = 0;
        mappedWidth = 0;
        clampRight = 0;

        if (barHeight <= 0 || barWidth <= 0)
            return false;

        if (isMainWindow && isWindowMinimizedOrHidden)
        {
            if (!hasRootBounds || rootWidth <= 40 || rootHeight <= 40 || barWidth < 40)
                return false;

            var unscaledX = barLeft - rootLeft;
            var unscaledY = barTop - rootTop + barHeight / 2;
            if (unscaledX < 0 || unscaledX + barWidth > rootWidth + 4 || unscaledY < 0 || unscaledY >= rootHeight)
                return false;

            mappedX = unscaledX;
            mappedY = unscaledY;
            mappedWidth = barWidth;
            clampRight = rootWidth;
            return true;
        }

        if (!hasClientBounds || clientRight <= 40 || clientBottom <= 0)
            return false;

        int x;
        int y;
        int width;
        bool mappedFromRoot = false;
        if (hasRootBounds && rootWidth > 40 && rootHeight > 40 &&
            (rootLeft != clientOriginX || rootTop != clientOriginY ||
             rootWidth != clientRight || rootHeight != clientBottom))
        {
            var scaleX = (double)clientRight / rootWidth;
            var scaleY = (double)clientBottom / rootHeight;
            x = (int)Math.Round((barLeft - rootLeft) * scaleX);
            y = (int)Math.Round((barTop - rootTop + barHeight / 2.0) * scaleY);
            width = (int)Math.Round(barWidth * scaleX);
            mappedFromRoot = true;
        }
        else
        {
            x = barLeft - clientOriginX;
            y = barTop - clientOriginY + barHeight / 2;
            width = barWidth;
        }

        if (width < 40 || x < 0 || x + width > clientRight + 4 || y < 0 || y >= clientBottom)
        {
            if (!mappedFromRoot)
                return false;

            x = barLeft - clientOriginX;
            y = barTop - clientOriginY + barHeight / 2;
            width = barWidth;
            if (width < 40 || x < 0 || x + width > clientRight + 4 || y < 0 || y >= clientBottom)
                return false;
        }

        mappedX = x;
        mappedY = y;
        mappedWidth = width;
        clampRight = clientRight;
        return true;
    }

    private static bool TryReadPlayerAndSlider(
        nint hwnd,
        int processId,
        MediaSnapshot snapshot,
        CancellationToken token,
        out KugouClientState? state,
        out SliderTarget slider) =>
        TryReadPlayerAndSlider(hwnd, processId, snapshot, token, out state, out slider, out _, resetPercentSmoothing: false);

    private static bool TryReadPlayerAndSlider(
        nint hwnd,
        int processId,
        MediaSnapshot snapshot,
        CancellationToken token,
        out KugouClientState? state,
        out SliderTarget slider,
        out bool usedPercentFallback,
        bool resetPercentSmoothing)
    {
        state = null;
        slider = default;
        usedPercentFallback = false;

        var previousDpi = BackgroundPlayerWindow.SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(hwnd));
        var acquired = new List<IAccessible>();
        try
        {
            var isMinimizedOrHidden = !NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd);
            if (!BackgroundPlayerWindow.Owns(hwnd, processId) ||
                (!isMinimizedOrHidden &&
                 (!BackgroundPlayerWindow.GetClientRect(hwnd, out var client) || client.Right <= 80 || client.Bottom <= 40)) ||
                OpenAccessibility(hwnd, acquired) is not { } root)
            {
                return false;
            }

            var footer = FindFooter(root, FooterSearchDepth, token, acquired);
            if (footer is null)
                return false;

            var progressSlider = FindProgressSlider(footer, token, acquired);
            if (progressSlider is null)
                return false;

            nint sliderHostHwnd = hwnd;
            if (!isMinimizedOrHidden)
            {
                try
                {
                    if (WindowFromAccessibleObject(progressSlider, out var sliderHwnd) == 0 &&
                        sliderHwnd != 0 &&
                        BackgroundPlayerWindow.Owns(sliderHwnd, processId))
                    {
                        sliderHostHwnd = sliderHwnd;
                    }
                }
                catch (Exception error) when (IsAccessibilityFailure(error))
                {
                    sliderHostHwnd = hwnd;
                }
            }

            bool TryResolveSliderBounds(nint candidateHwnd, out SliderTarget resolvedTarget)
            {
                resolvedTarget = default;
                var prevDpi = BackgroundPlayerWindow.SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(candidateHwnd));
                try
                {
                    if (!BackgroundPlayerWindow.Owns(candidateHwnd, processId))
                        return false;

                    var isMainWindow = candidateHwnd == hwnd;
                    var candidateMinimizedOrHidden = !NativeMethods.IsWindowVisible(candidateHwnd) || NativeMethods.IsIconic(candidateHwnd);

                    var candidateOrigin = new Point();
                    var hasClientBounds = BackgroundPlayerWindow.GetClientRect(candidateHwnd, out var candidateClient) &&
                                          ClientToScreen(candidateHwnd, ref candidateOrigin);
                    if (!hasClientBounds)
                        candidateClient = default;

                    progressSlider.accLocation(out int barLeft, out int barTop, out int barWidth, out int barHeight, 0);

                    bool hasRootBounds = false;
                    int rootLeft = 0, rootTop = 0, rootWidth = 0, rootHeight = 0;
                    var boundsRoot = isMainWindow ? root : OpenAccessibility(candidateHwnd, acquired);
                    if (boundsRoot is not null)
                    {
                        try
                        {
                            boundsRoot.accLocation(out rootLeft, out rootTop, out rootWidth, out rootHeight, 0);
                            hasRootBounds = rootWidth > 40 && rootHeight > 40;
                        }
                        catch (COMException)
                        {
                            hasRootBounds = false;
                        }
                    }

                    if (!TryMapSliderInWindow(
                        isMainWindow,
                        candidateMinimizedOrHidden,
                        barLeft, barTop, barWidth, barHeight,
                        hasRootBounds, rootLeft, rootTop, rootWidth, rootHeight,
                        hasClientBounds, candidateOrigin.X, candidateOrigin.Y, candidateClient.Right, candidateClient.Bottom,
                        out var x, out var y, out var mappedWidth, out var clampRight))
                    {
                        return false;
                    }

                    resolvedTarget = new SliderTarget(candidateHwnd, x, y, mappedWidth, clampRight);
                    return true;
                }
                finally
                {
                    if (prevDpi != 0)
                        BackgroundPlayerWindow.SetThreadDpiAwarenessContext(prevDpi);
                }
            }

            SliderTarget resolvedSlider = default;
            var hasSliderBounds = (!isMinimizedOrHidden && sliderHostHwnd != hwnd && TryResolveSliderBounds(sliderHostHwnd, out resolvedSlider)) ||
                                  TryResolveSliderBounds(hwnd, out resolvedSlider);
            if (!hasSliderBounds)
                return false;

            var modeButton = FindModeButton(footer, token, acquired);
            if (!TryReadTimelineFromFooter(
                hwnd, footer, progressSlider, snapshot, snapshot.Duration, resetPercentSmoothing, token, acquired,
                out var position, out var duration, out var observedAt, out usedPercentFallback, out var credits))
            {
                return false;
            }

            slider = resolvedSlider;
            state = new KugouClientState(
                position,
                duration,
                observedAt,
                modeButton is null ? MediaRepeatMode.Unavailable : ReadMode(Name(modeButton)),
                CanSeek: true, UsesPercentFallback: usedPercentFallback, VerifiedCredits: credits,
                ClockWindow: hwnd, ClockProcessId: processId);
            return true;
        }
        catch (Exception error) when (IsAccessibilityFailure(error))
        {
            return false;
        }
        finally
        {
            ReleaseAll(acquired);
            if (previousDpi != 0)
                BackgroundPlayerWindow.SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    private static IAccessible? FindModeButton(IAccessible footer, CancellationToken token, ICollection<IAccessible> acquired)
    {
        var groups = Children(footer, acquired);
        var volumeAdjacent = groups
            .SelectMany(group => Children(group, acquired))
            .Select(container => Children(container, acquired))
            .Where(items => items.Any(item => Role(item) == SliderRole && Name(item) == "音量"))
            .SelectMany(items => items)
            .FirstOrDefault(item => Role(item) == ButtonRole && ReadMode(Name(item)) != MediaRepeatMode.Unavailable);
        if (volumeAdjacent is not null)
            return volumeAdjacent;

        foreach (var node in Descendants(footer, 4, MaxFooterScanNodes, token, acquired))
        {
            if (Role(node) == ButtonRole && ReadMode(Name(node)) != MediaRepeatMode.Unavailable)
                return node;
        }

        return null;
    }

    private static bool TryReadClockFromFooter(
        IAccessible footer,
        MediaSnapshot snapshot,
        CancellationToken token,
        ICollection<IAccessible> acquired,
        out double position,
        out double duration,
        out bool conflict)
    {
        position = 0;
        duration = 0;
        conflict = false;

        var groups = Children(footer, acquired);
        foreach (var group in groups)
        {
            token.ThrowIfCancellationRequested();
            if (OutsideTransport(group))
                continue;

            var groupNodes = Descendants(group, 4, 120, token, acquired).ToArray();
            if (!HasTrack(groupNodes, snapshot))
                continue;

            if (TryReadUniqueClock(groupNodes, out position, out duration, out conflict)) return true;
            if (conflict) return false;
        }

        // 兜底：若当前窗口标题已严格匹配曲目与歌手，但新版酷狗/皮肤将曲目区与时间区拆分到不同分组，
        // 只要底部控制栏中存在唯一有效的 MM:SS / MM:SS 时钟文本即可安全采用。
        // Fallback: the owning window caption already matched the track, so if a skin separates the title and clock
        // into sibling footer groups, accept the footer's clock when it is unique.
        return TryReadUniqueClock(footer, token, acquired, out position, out duration, out conflict);
    }

    private static bool TryReadUniqueClock(IAccessible footer, CancellationToken token,
        ICollection<IAccessible> acquired, out double position, out double duration, out bool conflict, int maxDepth = 4) =>
        TryReadUniqueClock(Descendants(footer, maxDepth, MaxFooterScanNodes, token, acquired),
            out position, out duration, out conflict);

    private static bool TryReadUniqueClock(IEnumerable<IAccessible> nodes,
        out double position, out double duration, out bool conflict)
    {
        conflict = false;
        position = duration = 0;
        var matchedClockCount = 0;
        double uniquePos = 0;
        double uniqueDur = 0;
        foreach (var candidate in nodes)
        {
            if (Role(candidate) != TextRole) continue;
            var label = Name(candidate);
            if (!TryReadClock(label, out var pos, out var dur) &&
                (label is not ("" or "播放时间" or "播放进度" or "时间") ||
                 !TryReadClock(Value(candidate), out pos, out dur))) continue;

            if (matchedClockCount == 0)
            {
                uniquePos = pos;
                uniqueDur = dur;
                matchedClockCount = 1;
            }
            else if (Math.Abs(uniquePos - pos) > 0.01 || Math.Abs(uniqueDur - dur) > 0.01)
            {
                conflict = true;
                return false;
            }
        }

        if (matchedClockCount == 1)
        {
            position = uniquePos;
            duration = uniqueDur;
            return true;
        }

        return false;
    }

    private static bool OutsideTransport(IAccessible node) =>
        Name(node) is "内嵌页" or "播放列表" or "播放队列" or "歌曲列表";

    private static IEnumerable<IAccessible> Descendants(
        IAccessible root,
        int maxDepth,
        int maxNodes,
        CancellationToken token,
        ICollection<IAccessible> acquired,
        bool visibleOnly = false)
    {
        var yielded = 0;
        var queue = new Queue<(IAccessible Node, int Depth)>();
        foreach (var child in Children(root, acquired))
        {
            if (!OutsideTransport(child))
                queue.Enqueue((child, 1));
        }

        while (queue.Count > 0 && yielded < maxNodes)
        {
            token.ThrowIfCancellationRequested();
            var (current, depth) = queue.Dequeue();
            if (visibleOnly && (State(current) & StateInvisible) != 0) continue;
            yield return current;
            yielded++;

            if (depth >= maxDepth || Role(current) is ButtonRole or LinkRole or SliderRole or TextRole)
                continue;

            foreach (var child in Children(current, acquired))
            {
                if (!OutsideTransport(child))
                    queue.Enqueue((child, depth + 1));
            }
        }
    }

    internal static bool IsAccessibilityFailure(Exception error) => error is COMException or InvalidComObjectException or
        InvalidOperationException or ArgumentException or Win32Exception or NotImplementedException or
        UnauthorizedAccessException or InvalidCastException or FormatException or OverflowException;

    private static IAccessible? OpenAccessibility(nint hwnd, ICollection<IAccessible> acquired)
    {
        if (!BackgroundPlayerWindow.Responsive(hwnd)) return null;
        var iid = typeof(IAccessible).GUID;
        if (NetEaseClientFavorite.AccessibleObjectFromWindow(hwnd, unchecked((uint)-4), ref iid, out var value) == 0 && value is not null)
        {
            acquired.Add(value);
            return value;
        }
        return null;
    }

    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex TrailingParentheticalRegex = new(
        @"\s*(?:\([^()]*\)|\[[^\[\]]*\]|【[^【】]*】)\s*$",
        RegexOptions.Compiled);
    private static readonly Regex PunctuationSpacingRegex = new(
        @"\s*([,.:;!?/\\\-'" + "\"" + @"·•])\s*",
        RegexOptions.Compiled);
    private static readonly Regex CaptionSuffixRegex = new(
        @"\s*[-–—]\s*酷狗(?:音乐|概念版)(?:\s*\d+(?:\.\d+)*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex MarqueeSuffixRegex = new(
        @"\s*[-–—]\s*酷狗(?:音乐|概念版)(?:\s*\d+(?:\.\d+)*)?\s*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly char[] CaptionDashChars = ['-', '–', '—'];
    private static readonly Regex CaptionSeparatorRegex = new(
        @"\s+[-–—]\s+",
        RegexOptions.Compiled);
    private static readonly Regex CollaborationSeparatorRegex = new(
        @"\s+(?:feat\.?|ft\.?|featuring)\s+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly char[] ArtistSeparators = ['/', '、', ',', '&', ';', '\\', '×'];

    private static bool HasTrack(IAccessible[] groupNodes, MediaSnapshot snapshot)
    {
        var labelNodes = groupNodes
            .Where(item => Role(item) is LinkRole or TextRole)
            .Select(item => (Role: Role(item), Name: Name(item)))
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Name))
            .ToArray();

        if (labelNodes.Any(entry => MatchesBody(entry.Name, snapshot.Title, snapshot.Artist)))
            return true;

        var titleMatched = labelNodes.Any(entry => TitlesMatchLoosely(entry.Name, snapshot.Title));
        if (!titleMatched)
            return false;

        if (string.IsNullOrWhiteSpace(snapshot.Artist))
            return true;

        var artistCandidates = labelNodes
            .Where(entry => !TryReadClock(entry.Name, out _, out _))
            .Select(entry => entry.Name)
            .ToArray();
        if (artistCandidates.Any(name => ArtistsMatchLoosely(name, snapshot.Artist, allowLeadingSingleArtist: true)))
            return true;

        var artistLinks = labelNodes
            .Where(entry => entry.Role == LinkRole && !TitlesMatchLoosely(entry.Name, snapshot.Title))
            .Select(entry => entry.Name)
            .ToArray();
        return artistLinks.Length > 1 &&
               ArtistsMatchLoosely(string.Join("/", artistLinks), snapshot.Artist, allowLeadingSingleArtist: true);
    }

    private static bool IsProgressSlider(IAccessible node) =>
        Role(node) == SliderRole && Name(node) is "进度" or "播放进度" or "进度条" or "调整歌曲进度";

    private static IAccessible? FindProgressSlider(IAccessible footer, CancellationToken token, ICollection<IAccessible> acquired)
    {
        foreach (var child in Children(footer, acquired))
        {
            if (IsProgressSlider(child))
                return child;
        }

        foreach (var node in Descendants(footer, 2, 64, token, acquired))
        {
            if (IsProgressSlider(node))
                return node;
        }

        return null;
    }

    private static IAccessible? FindFooter(IAccessible node, int depth, CancellationToken token, ICollection<IAccessible> acquired) =>
        FindFooterCore(node, depth, skipInvisible: true, token, acquired) ??
        FindFooterCore(node, depth, skipInvisible: false, token, acquired);

    private static IAccessible? FindFooterCore(
        IAccessible node,
        int depth,
        bool skipInvisible,
        CancellationToken token,
        ICollection<IAccessible> acquired,
        Func<IAccessible, IAccessible[], bool>? acceptPanel = null)
    {
        token.ThrowIfCancellationRequested();
        var children = Children(node, acquired);
        if (acceptPanel?.Invoke(node, children) ?? children.Any(IsProgressSlider))
            return node;
        if (depth == 0)
            return null;

        // 优先跳过带 STATE_SYSTEM_INVISIBLE (0x8000) 的隐藏子树（例如关闭状态下的歌词详情与播放队列 root/2），
        // 避免反向遍历在到达常规底栏前耗费数秒扫描数百个不可见节点。
        // Prefer skipping STATE_SYSTEM_INVISIBLE (0x8000) subtrees (such as the closed lyric-detail / queue root/2)
        // so reverse traversal does not spend seconds crawling hundreds of hidden nodes before reaching the footer.
        foreach (var child in children.Reverse())
        {
            if (Role(child) is ButtonRole or LinkRole or SliderRole or TextRole || OutsideTransport(child))
                continue;
            if (skipInvisible && (State(child) & StateInvisible) != 0)
                continue;
            if (FindFooterCore(child, depth - 1, skipInvisible, token, acquired, acceptPanel) is { } footer)
                return footer;
        }
        return null;
    }

    private static IAccessible[] Children(IAccessible node, ICollection<IAccessible> acquired)
    {
        var count = Math.Min(node.accChildCount, 96);
        if (count <= 0)
            return [];
        var buffer = new object[count];
        if (AccessibleChildren(node, 0, count, buffer, out var received) < 0)
            return [];
        var items = buffer.Take(received).OfType<IAccessible>().ToArray();
        foreach (var item in items)
        {
            acquired.Add(item);
        }
        return items;
    }

    private static void ReleaseAll(List<IAccessible> acquired, IAccessible? preserve = null)
    {
        var skippedPreserved = false;
        foreach (var item in acquired)
        {
            if (preserve is not null && !skippedPreserved && ReferenceEquals(item, preserve))
            {
                skippedPreserved = true;
                continue;
            }

            ReleaseOne(item);
        }
    }

    private static void ReleaseOne(IAccessible? item)
    {
        if (item is null)
            return;
        try
        {
            if (Marshal.IsComObject(item))
                Marshal.ReleaseComObject(item);
        }
        catch (Exception error) when (IsAccessibilityFailure(error))
        {
        }
    }

    private static int Role(IAccessible node) => Convert.ToInt32(node.get_accRole(0), CultureInfo.InvariantCulture);
    private static string Name(IAccessible node) => node.get_accName(0) ?? string.Empty;

    private static string Value(IAccessible node)
    {
        try
        {
            return node.get_accValue(0) ?? string.Empty;
        }
        catch (Exception error) when (IsAccessibilityFailure(error))
        {
            return string.Empty;
        }
    }

    private static int State(IAccessible node)
    {
        try
        {
            return Convert.ToInt32(node.get_accState(0), CultureInfo.InvariantCulture);
        }
        catch (Exception error) when (IsAccessibilityFailure(error))
        {
            return 0;
        }
    }

    private static (nint Window, int ProcessId) FindWindow(MediaSnapshot? snapshot, bool requireSingle = false)
    {
        if (NativeMethods.FindWindow(WindowClass, null) == 0) return default;
        var candidates = new List<WindowCandidate>();
        bool MatchesTrack(string caption) => snapshot is null
            ? TryReadCaptionTrack(caption, out _, out _)
            : MatchesCaption(caption, snapshot.Title, snapshot.Artist);
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            var className = new StringBuilder(32);
            if (NativeMethods.GetClassName(hwnd, className, className.Capacity) == 0 || className.ToString() != WindowClass ||
                !MatchesTrack(ReadCaption(hwnd)) ||
                NativeMethods.GetWindowThreadProcessId(hwnd, out var pid) == 0)
                return true;

            try
            {
                using var process = Process.GetProcessById(pid);
                if (!PlayerProcesses.Contains(process.ProcessName, StringComparer.OrdinalIgnoreCase) || !PlayerWindowAccess.CanControl(pid))
                    return true;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
            {
                return true;
            }

            var visible = NativeMethods.IsWindowVisible(hwnd);
            var minimized = NativeMethods.IsIconic(hwnd);
            long area = BackgroundPlayerWindow.GetClientRect(hwnd, out var rect) && rect.Right > 0 && rect.Bottom > 0
                ? (long)rect.Right * rect.Bottom
                : 0;
            candidates.Add(new WindowCandidate(hwnd, pid, visible, minimized, area));
            return true;
        }, 0);
        return SelectBestWindow(CollectionsMarshal.AsSpan(candidates), requireSingle);
    }

    internal static (nint Window, int ProcessId) SelectBestWindow(ReadOnlySpan<WindowCandidate> candidates, bool requireSingle = false)
    {
        if (candidates.IsEmpty || requireSingle && candidates.Length != 1)
            return (0, 0);

        var processId = candidates[0].ProcessId;
        WindowCandidate best = candidates[0];
        var bestScore = WindowScore(best);
        for (var i = 1; i < candidates.Length; i++)
        {
            var current = candidates[i];
            // Never mix windows from two distinct KuGou client processes.
            if (current.ProcessId != processId)
                return (0, 0);

            var score = WindowScore(current);
            if (score > bestScore || (score == bestScore && current.Area > best.Area))
            {
                best = current;
                bestScore = score;
            }
        }

        return (best.Window, best.ProcessId);

        static int WindowScore(WindowCandidate candidate) =>
            candidate.Visible && !candidate.Minimized ? 2 : (candidate.Visible ? 1 : 0);
    }

    private static nint FindModeMenu(int processId)
    {
        nint menu = 0;
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.GetWindowThreadProcessId(hwnd, out var pid) == 0 ||
                pid != processId || ReadCaption(hwnd) != "播放模式")
                return true;
            menu = hwnd;
            return false;
        }, 0);
        return menu;
    }

    private static uint? ReadInputTime()
    {
        var info = new NativeMethods.LastInputInfo { Size = (uint)Marshal.SizeOf<NativeMethods.LastInputInfo>() };
        return NativeMethods.GetLastInputInfo(ref info) ? info.Time : null;
    }

    internal static void DismissOwnedModeMenu(nint menu, nint player, int processId, uint? inputBeforeOpen, uint? lastInput)
    {
        // The menu is a separate top-level window. Never dismiss the player itself,
        // a modal that has disabled the player, or a popup the user may now be using.
        const int disabledStyle = 0x08000000;
        if (menu == 0 || menu == player || !inputBeforeOpen.HasValue || inputBeforeOpen != lastInput ||
            !NativeMethods.IsWindowVisible(menu) || (NativeMethods.GetWindowLong(player, NativeMethods.GWL_STYLE) & disabledStyle) != 0 ||
            !BackgroundPlayerWindow.Owns(player, processId) || !BackgroundPlayerWindow.Owns(menu, processId) ||
            NativeMethods.GetAncestor(menu, 3 /* GA_ROOTOWNER */) != player || ReadCaption(menu) != "播放模式")
            return;
        NativeMethods.SetWindowPos(menu, 0, 0, 0, 0, 0, NativeMethods.SWP_HIDEWINDOW | NativeMethods.SWP_NOACTIVATE |
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE);
    }

    private static MediaRepeatMode ReadMode(string name) => name switch
    {
        "顺序播放" => MediaRepeatMode.Off,
        "单曲播放" => MediaRepeatMode.Once,
        "列表循环" => MediaRepeatMode.All,
        "单曲循环" => MediaRepeatMode.One,
        "随机播放" => MediaRepeatMode.Shuffle,
        _ => MediaRepeatMode.Unavailable
    };

    internal static bool MatchesCaption(string caption, string title, string artist) =>
        MatchesCaptionNormalized(caption, title, artist);

    internal static bool MatchesCaptionNormalized(string caption, string title, string artist)
    {
        if (string.IsNullOrWhiteSpace(caption) || string.IsNullOrWhiteSpace(title))
            return false;

        if (TryExtractDirectCaptionBody(caption, out var directBody) && MatchesBody(directBody, title, artist))
            return true;

        return TryExtractRotatedCaptionBody(caption, out var rotatedBody) && MatchesBody(rotatedBody, title, artist);
    }

    private static bool MatchesBody(string body, string title, string artist)
    {
        if (string.IsNullOrWhiteSpace(body))
            return false;

        if (TitlesMatchLoosely(body, title))
            return true;
        if (string.IsNullOrWhiteSpace(artist))
            return false;

        foreach (Match separator in CaptionSeparatorRegex.Matches(body))
        {
            var left = body[..separator.Index].Trim();
            var right = body[(separator.Index + separator.Length)..].Trim();
            if (left.Length == 0 || right.Length == 0)
                continue;

            if ((TitlesMatchLoosely(left, title) && ArtistsMatchLoosely(right, artist, allowLeadingSingleArtist: true)) ||
                (ArtistsMatchLoosely(left, artist, allowLeadingSingleArtist: true) && TitlesMatchLoosely(right, title)))
                return true;
        }

        // 次级兜底：部分歌曲或皮肤在连字符两侧省略空格（如 "周杰伦-晴天"、"G-Eazy-Me, Myself & I"）；
        // 逐个尝试连字符切分点，仅在左右两侧分别匹配曲名与歌手时通过，避免破坏带连字符的曲名或艺名。
        // Secondary fallback when spaces around '-' are omitted (e.g. "Artist-Title"); tries each dash split and
        // accepts only when both sides match title and artist, keeping hyphenated names intact.
        for (var i = 0; i < body.Length; i++)
        {
            if (body[i] is not ('-' or '–' or '—'))
                continue;

            var left = body[..i].Trim();
            var right = body[(i + 1)..].Trim();
            if (left.Length == 0 || right.Length == 0)
                continue;

            if ((TitlesMatchLoosely(left, title) && ArtistsMatchLoosely(right, artist, allowLeadingSingleArtist: true)) ||
                (ArtistsMatchLoosely(left, artist, allowLeadingSingleArtist: true) && TitlesMatchLoosely(right, title)))
                return true;
        }

        return false;
    }

    internal static bool TitlesMatchLoosely(string candidate, string expectedTitle)
    {
        if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(expectedTitle))
            return false;

        var left = NormalizeTrackText(candidate);
        var right = NormalizeTrackText(expectedTitle);
        if (left.Length == 0 || right.Length == 0)
            return false;

        if (string.Equals(left, right, StringComparison.Ordinal))
            return true;

        var leftBase = StripTrailingParenthetical(left);
        var rightBase = StripTrailingParenthetical(right);
        if (string.Equals(leftBase, rightBase, StringComparison.Ordinal))
            return true;

        if (string.Equals(CollapsePunctuationSpacing(leftBase), CollapsePunctuationSpacing(rightBase), StringComparison.Ordinal))
            return true;

        return MatchesEllipsisPrefix(left, right) ||
               MatchesEllipsisPrefix(right, left) ||
               MatchesEllipsisPrefix(left, rightBase) ||
               MatchesEllipsisPrefix(right, leftBase);
    }

    /// <summary>
    /// 宽松比对歌手字符串（归一化分隔符、括注别名与省略号截断）；在曲名已确认匹配的上下文中，
    /// 可通过 <paramref name="allowLeadingSingleArtist"/> 允许单歌手与多歌手首位歌手对齐。
    /// Loosely compares artist strings (normalizing separators, parenthetical aliases, and ellipsis truncation);
    /// when <paramref name="allowLeadingSingleArtist"/> is enabled (in title-verified contexts), also allows a single
    /// artist token to match the leading artist of a multi-artist list.
    /// </summary>
    internal static bool ArtistsMatchLoosely(
        string candidate,
        string expectedArtist,
        bool allowLeadingSingleArtist = false)
    {
        if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(expectedArtist))
            return false;

        var left = NormalizeTrackText(candidate);
        var right = NormalizeTrackText(expectedArtist);
        if (left.Length == 0 || right.Length == 0)
            return false;

        if (string.Equals(left, right, StringComparison.Ordinal))
            return true;

        var leftTokens = SplitArtists(left);
        var rightTokens = SplitArtists(right);
        if (leftTokens.Length > 0 && rightTokens.Length > 0)
        {
            var leftStripped = leftTokens.Select(StripTrailingParenthetical).ToArray();
            var rightStripped = rightTokens.Select(StripTrailingParenthetical).ToArray();
            if (leftTokens.Length == rightTokens.Length)
            {
                if (leftTokens.SequenceEqual(rightTokens, StringComparer.Ordinal))
                    return true;

                if (leftStripped.SequenceEqual(rightStripped, StringComparer.Ordinal))
                    return true;

                if (new HashSet<string>(leftStripped, StringComparer.Ordinal).SetEquals(rightStripped))
                    return true;
            }
            else if (allowLeadingSingleArtist && (leftStripped.Length == 1 || rightStripped.Length == 1))
            {
                if (string.Equals(leftStripped[0], rightStripped[0], StringComparison.Ordinal))
                    return true;
            }
        }

        var canonicalLeft = CanonicalizeArtistForEllipsis(left);
        var canonicalRight = CanonicalizeArtistForEllipsis(right);
        return MatchesEllipsisPrefix(canonicalLeft, canonicalRight) ||
               MatchesEllipsisPrefix(canonicalRight, canonicalLeft);
    }

    private static bool TryExtractDirectCaptionBody(string caption, out string body)
    {
        body = string.Empty;
        var trimmed = caption.Trim();
        var suffixMatch = CaptionSuffixRegex.Match(trimmed);
        if (!suffixMatch.Success)
            return false;

        body = trimmed[..suffixMatch.Index].Trim();
        return body.Length > 0;
    }

    private static bool TryExtractRotatedCaptionBody(string caption, out string body)
    {
        body = string.Empty;
        if (caption.Length < 8)
            return false;

        // KuGou scrolls its window caption one character at a time (with 0, 1, or 2 separator spaces,
        // optional fullwidth spaces, and optional edition/version suffixes such as "酷狗音乐2024").
        // Compare the dash position rather than match.Index so shifts landing directly on '-' do not
        // collide with the next cycle's leading whitespace.
        var doubled = string.Concat(caption, caption);
        var match = MarqueeSuffixRegex.Match(doubled);
        if (!match.Success || match.Index >= caption.Length || caption.Length <= match.Length)
            return false;

        var matchDashOffset = match.Value.IndexOfAny(CaptionDashChars);
        if (matchDashOffset < 0)
            return false;
        var matchDash = match.Index + matchDashOffset;
        if (matchDash >= caption.Length)
            return false;

        var duplicate = match.NextMatch();
        if (duplicate.Success)
        {
            var dupDashOffset = duplicate.Value.IndexOfAny(CaptionDashChars);
            var dupDash = dupDashOffset >= 0 ? duplicate.Index + dupDashOffset : duplicate.Index;
            if (dupDash < matchDash + caption.Length)
                return false;
        }

        body = doubled.Substring(match.Index + match.Length, caption.Length - match.Length).Trim();
        return body.Length > 0;
    }

    private static string NormalizeTrackText(string value)
    {
        var normalized = value.Trim().Normalize(NormalizationForm.FormKC)
            .Replace('\u2018', '\'')
            .Replace('\u2019', '\'')
            .Replace('\u201C', '"')
            .Replace('\u201D', '"')
            .Replace('\u2013', '-')
            .Replace('\u2014', '-')
            .Replace('\u2212', '-')
            .Replace('\u2010', '-');
        return WhitespaceRegex.Replace(normalized, " ").Trim().ToLowerInvariant();
    }

    private static string StripTrailingParenthetical(string normalized)
    {
        var current = normalized;
        while (true)
        {
            var match = TrailingParentheticalRegex.Match(current);
            if (!match.Success)
                break;

            var stripped = current[..match.Index].Trim();
            if (stripped.Length == 0)
                break;

            current = stripped;
        }

        return current;
    }

    private static string CollapsePunctuationSpacing(string normalized) =>
        PunctuationSpacingRegex.Replace(normalized, "$1");

    private static string[] SplitArtists(string normalized) =>
        CollaborationSeparatorRegex.Replace(normalized, "/")
            .Split(ArtistSeparators, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static string CanonicalizeArtistForEllipsis(string normalized)
    {
        var endsWithEllipsis = normalized.EndsWith("...", StringComparison.Ordinal);
        var core = endsWithEllipsis ? normalized[..^3].TrimEnd() : normalized;
        var tokens = SplitArtists(core).Select(StripTrailingParenthetical).Where(t => t.Length > 0).ToArray();
        var joined = tokens.Length > 0 ? string.Join(" / ", tokens) : core;
        return endsWithEllipsis ? joined + "..." : joined;
    }

    private static bool MatchesEllipsisPrefix(string truncatedCandidate, string fullText)
    {
        if (!truncatedCandidate.EndsWith("...", StringComparison.Ordinal))
            return false;

        var prefix = truncatedCandidate[..^3].TrimEnd();
        if (!HasSufficientTruncationPrefix(prefix))
            return false;

        return fullText.Length >= prefix.Length &&
               fullText.StartsWith(prefix, StringComparison.Ordinal);
    }

    private static bool HasSufficientTruncationPrefix(string prefix)
    {
        if (prefix.Length == 0)
            return false;

        var letterOrDigitCount = 0;
        var hasNonAsciiLetter = false;
        foreach (var ch in prefix)
        {
            if (char.IsLetterOrDigit(ch))
                letterOrDigitCount++;
            if (ch > 0x7F && char.IsLetter(ch))
                hasNonAsciiLetter = true;
        }

        return hasNonAsciiLetter ? letterOrDigitCount >= 2 : letterOrDigitCount >= 4;
    }

    internal static bool TryReadClock(string clock, out double position, out double duration)
    {
        position = duration = 0;
        var values = clock.Split('/', StringSplitOptions.TrimEntries);
        if (values.Length != 2 || !TryReadTime(values[0], out var left) || !TryReadTime(values[1], out var right) ||
            right <= 0 || left > right)
            return false;

        (position, duration) = (left, right);
        return true;
    }

    private static bool TryReadTime(string raw, out double seconds)
    {
        seconds = 0;
        var fields = raw.Split(':');
        if (fields.Length is not (2 or 3))
            return false;
        for (var index = 0; index < fields.Length; index++)
        {
            if (!int.TryParse(fields[index], NumberStyles.None, CultureInfo.InvariantCulture, out var part) ||
                part < 0 || (index > 0 && part >= 60))
                return false;
            seconds = seconds * 60 + part;
        }
        return true;
    }

    private static string ReadCaption(nint hwnd)
    {
        var value = new StringBuilder(512);
        GetWindowText(hwnd, value, value.Capacity);
        return value.ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(nint window);

    [DllImport("user32.dll")]
    private static extern nint GetLastActivePopup(nint window);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint window, ref Point point);

    [DllImport("user32.dll")]
    private static extern nint GetWindowDpiAwarenessContext(nint window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, StringBuilder output, int length);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleChildren(IAccessible container, int start, int count,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] children, out int received);

    [DllImport("oleacc.dll")]
    private static extern int WindowFromAccessibleObject(IAccessible pacc, out nint phwnd);
}
