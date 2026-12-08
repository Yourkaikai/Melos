using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using Windows.Media.Control;
using static AFMediaBar.Classes.Services.BackgroundPlayerWindow;

namespace AFMediaBar.Classes.Services;

internal static class QQMusicProgress
{
    internal const int MinimumSupportedMajorVersion = 20;

    private static readonly SemaphoreSlim Gate = new(1);
    private static readonly object SupportGate = new();
    private static readonly object BarCacheGate = new();
    private static readonly TimeSpan BarCacheLifetime = TimeSpan.FromMinutes(30);
    private static (QQMusicProcessRecovery.Owner Owner, bool Supported)? _support;
    private static (nint Window, int Pid, int ClientWidth, int ClientHeight, Bar Bar, DateTimeOffset CachedAt)? _cachedBar;
    private static long _lastPrewarmAttemptTicks;
    private static int _prewarmRunning;
    private static int _activeSeekCount;
    private static readonly long PrewarmCooldownTicks = Stopwatch.Frequency * 5;
    private static bool _isLegacyClientDetected;
    private static string? _legacyClientVersion;
    private static string? _lastLoggedLegacyVersion;

    internal static bool IsLegacyClientDetected
    {
        get
        {
            lock (SupportGate)
                return _isLegacyClientDetected;
        }
    }

    internal static string? LegacyClientVersion
    {
        get
        {
            lock (SupportGate)
                return _legacyClientVersion;
        }
    }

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
                // FindBar 已对底部时钟与滑块结构做严格校验；放开大版本限制（20+）避免 QQ 音乐小版本升级后静默退化到慢速 SMTC。
                // FindBar strictly validates the footer clock/slider structure; allow major >= 20 so QQ minor updates keep fast native seek.
                var supported = EvaluateClientVersionCore(
                    version.FileMajorPart,
                    version.FileVersion,
                    version.OriginalFilename,
                    version.CompanyName);
                _support = (owner, supported);
                return supported;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    internal static bool IsSupportedClientVersion(
        int fileMajorPart,
        string? originalFilename,
        string? companyName,
        out bool isLegacyClient)
    {
        var isQQMusicBinary =
            string.Equals(originalFilename, "QQMusic.exe", StringComparison.OrdinalIgnoreCase) &&
            companyName?.Contains("Tencent", StringComparison.OrdinalIgnoreCase) == true;
        isLegacyClient = isQQMusicBinary && fileMajorPart > 0 && fileMajorPart < MinimumSupportedMajorVersion;
        return isQQMusicBinary && fileMajorPart >= MinimumSupportedMajorVersion;
    }

    internal static bool EvaluateClientVersion(
        int fileMajorPart,
        string? fileVersion,
        string? originalFilename,
        string? companyName)
    {
        lock (SupportGate)
            return EvaluateClientVersionCore(fileMajorPart, fileVersion, originalFilename, companyName);
    }

    internal static void ResetClientVersionStateForTests()
    {
        lock (SupportGate)
        {
            _support = null;
            _isLegacyClientDetected = false;
            _legacyClientVersion = null;
            _lastLoggedLegacyVersion = null;
        }
    }

    private static bool EvaluateClientVersionCore(
        int fileMajorPart,
        string? fileVersion,
        string? originalFilename,
        string? companyName)
    {
        var supported = IsSupportedClientVersion(fileMajorPart, originalFilename, companyName, out var isLegacyClient);
        if (isLegacyClient)
        {
            var resolvedVersion = !string.IsNullOrWhiteSpace(fileVersion)
                ? fileVersion.Trim()
                : fileMajorPart.ToString(CultureInfo.InvariantCulture);
            _isLegacyClientDetected = true;
            _legacyClientVersion = resolvedVersion;
            if (!string.Equals(_lastLoggedLegacyVersion, resolvedVersion, StringComparison.Ordinal))
            {
                _lastLoggedLegacyVersion = resolvedVersion;
                AppLogService.Current?.Warn(
                    "QQMusic",
                    $"QQ 音乐客户端版本偏旧 (v{resolvedVersion})，请更新至最新桌面版 QQ 音乐以支持进度与红心同步");
            }
        }
        else if (supported)
        {
            _isLegacyClientDetected = false;
            _legacyClientVersion = null;
            _lastLoggedLegacyVersion = null;
        }

        return supported;
    }

    internal static void PrewarmBarCache(MediaSnapshot snapshot, QQMusicProcessRecovery.Owner owner)
    {
        if (!Supports(owner) || snapshot.Duration <= 0)
            return;
        var window = QQMusicPlaybackMode.FindPlayer(out var processId);
        if (window == 0 || processId != owner.Pid ||
            !NativeMethods.IsWindowVisible(window) || NativeMethods.IsIconic(window) ||
            HasFreshCachedBarForWindow(window, owner.Pid) ||
            Volatile.Read(ref _prewarmRunning) != 0 ||
            Volatile.Read(ref _activeSeekCount) > 0)
            return;

        long now = Stopwatch.GetTimestamp();
        long prev = Volatile.Read(ref _lastPrewarmAttemptTicks);
        if (prev != 0 && now - prev < PrewarmCooldownTicks)
            return;
        if (Interlocked.CompareExchange(ref _lastPrewarmAttemptTicks, now, prev) != prev)
            return;

        _ = Task.Run(() =>
        {
            if (Interlocked.CompareExchange(ref _prewarmRunning, 1, 0) != 0)
                return;
            try
            {
                if (Volatile.Read(ref _activeSeekCount) > 0 ||
                    !Owns(window, processId) ||
                    !NativeMethods.IsWindowVisible(window) || NativeMethods.IsIconic(window) ||
                    HasFreshCachedBarForWindow(window, owner.Pid))
                    return;
                using var process = Process.GetProcessById(owner.Pid);
                if (!IsOwner(process, owner) || TryGetCachedBar(window, owner.Pid).HasValue)
                    return;
                bool ShouldContinuePrewarm() =>
                    Volatile.Read(ref _activeSeekCount) == 0 &&
                    Owns(window, processId) &&
                    NativeMethods.IsWindowVisible(window) &&
                    !NativeMethods.IsIconic(window);
                if (FindBar(window, snapshot.Duration, ShouldContinuePrewarm) is { } found)
                    CacheBar(window, owner.Pid, found);
            }
            catch
            {
                // Best-effort cache warm-up; live seek handles full discovery on miss.
            }
            finally
            {
                Interlocked.Exchange(ref _prewarmRunning, 0);
            }
        });
    }

    private static bool HasFreshCachedBarForWindow(nint window, int pid)
    {
        lock (BarCacheGate)
        {
            return _cachedBar is { } entry &&
                entry.Window == window &&
                entry.Pid == pid &&
                DateTimeOffset.UtcNow - entry.CachedAt <= BarCacheLifetime;
        }
    }

    internal static async Task<bool?> TrySeekAsync(MediaSnapshot snapshot, double positionSeconds,
        QQMusicProcessRecovery.Owner owner, GlobalSystemMediaTransportControlsSession session, Func<bool> stillSelected,
        Action<QQMusicTrackTimeline.Reading>? onConfirmed = null)
    {
        if (!stillSelected())
            return Skip("superseded before queue");
        Interlocked.Increment(ref _activeSeekCount);
        try
        {
            await Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!stillSelected())
                    return Skip("superseded while queued");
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
        finally
        {
            Interlocked.Decrement(ref _activeSeekCount);
        }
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

        // 托盘/最小化唤醒后需留足 TXGui 布局与命中区重建时间（95ms），再校验客户区尺寸并复用缓存坐标；窗口可见时零等待。
        // After waking from tray/minimized state, give TXGui 95ms to rebuild its layout & client rect before checking cached bar geometry; 0ms when already visible.
        if (background.NeedsLayout)
            await Task.Delay(95).ConfigureAwait(false);
        bool CanSend() => stillSelected() && HasTrack() && IsOwner(process, owner);
        if (!CanSend()) return Skip("selection changed during layout");

        // 优先复用同窗口同客户区尺寸的近期进度条几何，避免每次拖拽都整棵树跑一次跨进程 UIA 全扫描。
        // Reuse recent bar geometry for the same window and client size to avoid a full cross-process UIA tree scan on every drag.
        var usedCachedBar = false;
        var resolved = TryGetCachedBar(window, owner.Pid);

        if (resolved.HasValue)
        {
            usedCachedBar = true;
        }
        else
        {
            // Locate the native time row before reading the dispatch clock. QQ may
            // advance by several seconds during a cross-process accessibility query.
            resolved = FindBar(window, snapshot.Duration, stillSelected);
            if (resolved is null && CanSend() && QQMusicPlaybackModeMenu.RevealControls(window, processId))
            {
                // In song details, QQ slides the whole footer out of the window.
                // Read the actual control again after revealing it without moving the cursor.
                await Task.Delay(200).ConfigureAwait(false);
                resolved = FindBar(window, snapshot.Duration, stillSelected);
            }
            if (resolved is { } found)
                CacheBar(window, owner.Pid, found);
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
        var snapshotNewerThanSmtc = snapshot.TimelineUpdatedAt > timeline.LastUpdatedTime;
        var projectedPosition = snapshotNewerThanSmtc
            ? QQMusicSeekConfirmation.Project(snapshot.Position, snapshot.TimelineUpdatedAt, dispatchedAt, !paused, duration)
            : QQMusicSeekConfirmation.Project(position, timeline.LastUpdatedTime, dispatchedAt, !paused, duration);
        var nativePosition = usedCachedBar ? projectedPosition : QQMusicSeekConfirmation.ResolveOrigin(projectedPosition, bar.Elapsed);
        if (!snapshotNewerThanSmtc && timeline.LastUpdatedTime != default && nativePosition == projectedPosition &&
            Math.Abs(projectedPosition - target) < 0.2 && HasTrack())
        {
            onConfirmed?.Invoke(new(position, duration, timeline.LastUpdatedTime));
            return true;
        }

        // Click the requested point directly. A drag whose initial point comes
        // from an old SMTC clock can first jump to that unrelated position.
        var point = bar.PositionAt(target / duration);
        if (!CanSend()) return Skip("selection changed before click");
        var (pressed, released) = DispatchSliderClick(window, point, bar.Y);
        var effectivePreviousUpdate = snapshotNewerThanSmtc ? snapshot.TimelineUpdatedAt : timeline.LastUpdatedTime;

        try
        {
            var pauseRestored = false;
            var retried = false;
            var nativeVerifiedAttempted = false;
            var lateNativeVerifiedAttempted = false;
            int? nativeClockConfirmed = null;
            DateTimeOffset nativeClockObservedAt = default;
            int? lastNativeElapsed = null;
            double lastActual = double.NaN;
            DateTimeOffset lastUpdated = default;
            GlobalSystemMediaTransportControlsSession activeSession = session;
            for (var attempt = 0; attempt < 56; attempt++)
            {
                await Task.Delay(attempt < 14 ? 20 : 30).ConfigureAwait(false);
                if (!stillSelected() || !HasTrack() || !IsOwner(process, owner))
                    return Unconfirmed("selection or recording changed after click");

                // 按需向 Windows 拉取全新的 SMTC 会话（绝不复用会滞后 5~10 秒的长生命周期管理器），
                // 在前 ~440ms 内连续采用轻量 WinRT 采样确认（零 UIA 跨进程阻塞），兼顾本地秒切与在线缓冲场景。
                // Request a genuinely fresh SMTC session on demand (never reusing a stale long-lived manager that lags 5-10s)
                // across fast/medium/buffered checkpoints so normal seeks confirm via lightweight WinRT without touching UIA.
                if (attempt is 2 or 5 or 9 or 13 or 18 or 26 or 36 or 48)
                {
                    if (await TryGetFreshQQSessionAsync(snapshot).ConfigureAwait(false) is { } fresh)
                        activeSession = fresh;
                }

                // QQ starts playback after a drag while paused. Restore pause on the
                // same recording before the command reports completion.
                var currentStatus = activeSession.GetPlaybackInfo()?.PlaybackStatus;
                if (paused && currentStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing && !pauseRestored)
                {
                    pauseRestored = true;
                    await QQMusicTransport.TryLaunchAsync("/playcontrol", "pause",
                        client => IsOwner(client, owner) && HasTrack()).ConfigureAwait(false);
                    await Task.Delay(80).ConfigureAwait(false);
                    if (await TryGetFreshQQSessionAsync(snapshot).ConfigureAwait(false) is { } postPauseSession)
                        activeSession = postPauseSession;
                    continue;
                }

                var readback = activeSession.GetTimelineProperties();
                var actual = (readback.Position - readback.StartTime).TotalSeconds;
                var actualDuration = (readback.EndTime - readback.StartTime).TotalSeconds;
                lastActual = actual;
                lastUpdated = readback.LastUpdatedTime;
                if (currentStatus == playback && Math.Abs(actualDuration - duration) <= 1 && HasTrack() &&
                    QQMusicSeekConfirmation.IsConfirmed(nativePosition, target, duration, !paused, dispatchedAt,
                        effectivePreviousUpdate, actual, readback.LastUpdatedTime, bar.Width - 1))
                {
                    onConfirmed?.Invoke(new(actual, actualDuration, readback.LastUpdatedTime));
                    return true;
                }

                // 仅当 5 轮全新 SMTC 采样（~440ms）仍未确认时才回退到跨进程 UIA 校验与单次补点，
                // 彻底避免正常跳转期间对 TXGui UI 线程发起 UIA 遍历导致音频/界面卡顿。
                // Only inspect the native footer via cross-process UIA if 5 fresh SMTC polls (~440ms) still have not confirmed,
                // eliminating TXGui UI-thread stalls during normal seeks.
                if (attempt >= 19 && !nativeVerifiedAttempted)
                {
                    nativeVerifiedAttempted = true;
                    if (FindBar(window, snapshot.Duration, stillSelected) is { } verifyBar)
                    {
                        lastNativeElapsed = verifyBar.Elapsed;
                        var nowUtc = DateTimeOffset.UtcNow;
                        bool geometryMoved = usedCachedBar &&
                            (verifyBar.X != bar.X || verifyBar.Y != bar.Y || verifyBar.Width != bar.Width);
                        if (geometryMoved)
                        {
                            bar = verifyBar;
                            CacheBar(window, owner.Pid, verifyBar);
                            if (!retried && CanSend())
                            {
                                dispatchedAt = DateTimeOffset.UtcNow;
                                (pressed, released) = DispatchSliderClick(window, bar.PositionAt(target / duration), bar.Y);
                                retried = true;
                            }
                        }
                        else if (QQMusicSeekConfirmation.IsNativeClockConfirmed(nativePosition, target, duration, !paused,
                            dispatchedAt, verifyBar.Elapsed, nowUtc, bar.Width - 1))
                        {
                            nativeClockConfirmed = verifyBar.Elapsed;
                            nativeClockObservedAt = nowUtc;
                            if (currentStatus == playback && HasTrack())
                            {
                                var projectedNative = ProjectNativeClock(verifyBar.Elapsed, nowUtc, nowUtc, paused, duration);
                                onConfirmed?.Invoke(new(projectedNative, duration, nowUtc));
                                return true;
                            }
                        }
                        else if (!retried &&
                            QQMusicSeekConfirmation.ShouldRetryNativeClick(nativePosition, target, duration, !paused,
                                dispatchedAt, verifyBar.Elapsed, nowUtc) &&
                            CanSend())
                        {
                            dispatchedAt = DateTimeOffset.UtcNow;
                            (pressed, released) = DispatchSliderClick(window, bar.PositionAt(target / duration), bar.Y);
                            retried = true;
                        }
                    }
                    else if (usedCachedBar && stillSelected())
                    {
                        ClearBarCache();
                    }
                }
                else if (attempt >= 36 && !lateNativeVerifiedAttempted && currentStatus == playback && HasTrack())
                {
                    lateNativeVerifiedAttempted = true;

                    if ((nativeClockConfirmed is null || pauseRestored) && FindBar(window, snapshot.Duration, stillSelected) is { } lateBar)
                    {
                        var observedNow = DateTimeOffset.UtcNow;
                        lastNativeElapsed = lateBar.Elapsed;
                        if (QQMusicSeekConfirmation.IsNativeClockConfirmed(nativePosition, target, duration, !paused,
                            dispatchedAt, lateBar.Elapsed, observedNow, bar.Width - 1))
                        {
                            nativeClockConfirmed = lateBar.Elapsed;
                            nativeClockObservedAt = observedNow;
                        }
                    }

                    if (nativeClockConfirmed is { } confirmedSeconds)
                    {
                        var nowUtc = DateTimeOffset.UtcNow;
                        var projectedNative = ProjectNativeClock(confirmedSeconds, nativeClockObservedAt, nowUtc, paused, duration);
                        onConfirmed?.Invoke(new(projectedNative, duration, nowUtc));
                        return true;
                    }
                }
            }

            if (await TryGetFreshQQSessionAsync(snapshot).ConfigureAwait(false) is { } finalSession)
                activeSession = finalSession;
            if (!stillSelected() || !HasTrack() || !IsOwner(process, owner))
                return Unconfirmed("selection or recording changed before final check");

            var finalStatus = activeSession.GetPlaybackInfo()?.PlaybackStatus;
            if (finalStatus == playback)
            {
                var finalReadback = activeSession.GetTimelineProperties();
                var finalActual = (finalReadback.Position - finalReadback.StartTime).TotalSeconds;
                var finalDuration = (finalReadback.EndTime - finalReadback.StartTime).TotalSeconds;
                lastActual = finalActual;
                lastUpdated = finalReadback.LastUpdatedTime;
                if (Math.Abs(finalDuration - duration) <= 1 &&
                    QQMusicSeekConfirmation.IsConfirmed(nativePosition, target, duration, !paused, dispatchedAt,
                        effectivePreviousUpdate, finalActual, finalReadback.LastUpdatedTime, bar.Width - 1))
                {
                    onConfirmed?.Invoke(new(finalActual, finalDuration, finalReadback.LastUpdatedTime));
                    return true;
                }

                if ((nativeClockConfirmed is null || pauseRestored) && FindBar(window, snapshot.Duration, stillSelected) is { } finalBar)
                {
                    var observedNow = DateTimeOffset.UtcNow;
                    lastNativeElapsed = finalBar.Elapsed;
                    if (QQMusicSeekConfirmation.IsNativeClockConfirmed(nativePosition, target, duration, !paused,
                        dispatchedAt, finalBar.Elapsed, observedNow, bar.Width - 1))
                    {
                        nativeClockConfirmed = finalBar.Elapsed;
                        nativeClockObservedAt = observedNow;
                    }
                }

                if (nativeClockConfirmed is { } finalNativeSeconds && HasTrack())
                {
                    var nowUtc = DateTimeOffset.UtcNow;
                    var projectedNative = ProjectNativeClock(finalNativeSeconds, nativeClockObservedAt, nowUtc, paused, duration);
                    onConfirmed?.Invoke(new(projectedNative, duration, nowUtc));
                    return true;
                }
            }

            if (usedCachedBar && stillSelected())
                ClearBarCache();
            return Unconfirmed($"no matching readback for {target:F2}s (down={pressed}, up={released}, actual={lastActual:F2}, native={lastNativeElapsed?.ToString(CultureInfo.InvariantCulture) ?? "none"}, cached={usedCachedBar}, layout={background.NeedsLayout}, retried={retried}, updated={lastUpdated:HH:mm:ss.fff})");
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or Win32Exception)
        {
            // The click was already attempted, so repeating it through SMTC is unsafe.
            return Unconfirmed($"readback failed ({ex.GetType().Name})");
        }
    }

    internal static double ProjectNativeClock(
        int confirmedSeconds,
        DateTimeOffset observedAt,
        DateTimeOffset nowUtc,
        bool paused,
        double duration)
    {
        if (paused)
            return Math.Clamp(confirmedSeconds, 0, duration);

        var elapsedSinceObserve = observedAt != default
            ? Math.Max(0, (nowUtc - observedAt).TotalSeconds)
            : 0;
        return Math.Clamp(confirmedSeconds + 0.5 + elapsedSinceObserve, 0, duration);
    }

    private static (bool Pressed, bool Released) DispatchSliderClick(nint window, int point, int y)
    {
        var previousDpi = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(window));
        try
        {
            // 先发送 WM_MOUSEMOVE 对齐 TXGui 滑块悬停命中区，再按下/抬起，减少往回拖时首次点击落空或滞后。
            // Send WM_MOUSEMOVE first so TXGui's slider hover hit-test aligns with the target before click.
            _ = SendPointer(window, 0x200, 0, point, y);
            bool pressed = SendPointer(window, 0x201, 1, point, y);
            bool released = SendPointer(window, 0x202, 0, point, y);
            return (pressed, released);
        }
        finally
        {
            if (previousDpi != 0) SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    private static Bar? FindBar(nint window, double duration, Func<bool>? shouldContinue = null)
    {
        if (shouldContinue is not null && !shouldContinue())
            return null;

        // TXGui's child accessibility boxes are in the player window's DPI
        // context, which can differ from the physical top-level UIA bounds.
        var previousDpi = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(window));
        try
        {
            var origin = new Point();
            if (!ClientToScreen(window, ref origin) || !GetClientRect(window, out var client)) return null;
            var element = AutomationElement.FromHandle(window);
            var total = FormatClock(duration);
            var spacedTotal = " " + total;
            var walker = TreeWalker.ControlViewWalker;
            double footerScreenTop = origin.Y + client.Bottom * 0.68;

            // Fast pruned footer search: skips the upper 68% playlist/content tree (saves ~700-900ms on cold start).
            if (TryFindBarInFooterSubtree(element, walker, total, spacedTotal, footerScreenTop, origin, client, window, duration, shouldContinue) is { } fastBar)
                return fastBar;

            if (shouldContinue is not null && !shouldContinue())
                return null;

            var condition = new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
                new OrCondition(new PropertyCondition(AutomationElement.NameProperty, spacedTotal),
                    new PropertyCondition(AutomationElement.NameProperty, total)));
            var matches = element.FindAll(TreeScope.Descendants, condition);
            Bar? bar = null;
            foreach (AutomationElement clock in matches)
            {
                if (shouldContinue is not null && !shouldContinue())
                    return null;
                if (TryBuildBarFromClockNode(clock, walker, origin, client, window, duration) is not { } candidate)
                    continue;
                if (bar.HasValue) return null;
                bar = candidate;
            }
            return bar;
        }
        finally
        {
            if (previousDpi != 0) SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    private static Bar? TryFindBarInFooterSubtree(
        AutomationElement root,
        TreeWalker walker,
        string total,
        string spacedTotal,
        double footerScreenTop,
        Point origin,
        NativeMethods.RECT client,
        nint window,
        double duration,
        Func<bool>? shouldContinue = null)
    {
        var stack = new Stack<AutomationElement>(64);
        stack.Push(root);
        int visited = 0;
        Bar? found = null;

        while (stack.Count > 0 && visited < 450)
        {
            if (shouldContinue is not null && (visited & 15) == 0 && !shouldContinue())
                return null;

            var node = stack.Pop();
            visited++;

            ControlType? controlType;
            try { controlType = node.Current.ControlType; }
            catch (ElementNotAvailableException) { continue; }

            if (controlType == ControlType.Text)
            {
                string? name;
                try { name = node.Current.Name; }
                catch (ElementNotAvailableException) { continue; }
                if (string.Equals(name, total, StringComparison.Ordinal) ||
                    string.Equals(name, spacedTotal, StringComparison.Ordinal))
                {
                    if (TryBuildBarFromClockNode(node, walker, origin, client, window, duration) is { } candidate)
                    {
                        if (found.HasValue) return null;
                        found = candidate;
                    }
                }
                continue;
            }

            // 跳过绝不可能包含底部进度条的重型内容子树，防止耗尽 450 节点预算后回退到耗时的全树 FindAll。
            // Skip heavy non-footer subtrees so the footer bar is located quickly without hitting the 450-node cap
            // and falling back to a slow full-tree FindAll(TreeScope.Descendants).
            if (!ReferenceEquals(node, root) &&
                (controlType == ControlType.List ||
                 controlType == ControlType.ListItem ||
                 controlType == ControlType.DataGrid ||
                 controlType == ControlType.Table ||
                 controlType == ControlType.Tree ||
                 controlType == ControlType.TreeItem ||
                 controlType == ControlType.Document ||
                 controlType == ControlType.ScrollBar ||
                 controlType == ControlType.Image ||
                 controlType == ControlType.Menu ||
                 controlType == ControlType.Header))
            {
                continue;
            }

            // Prune containers completely above the footer band (top 68% of QQ Music window).
            if (!ReferenceEquals(node, root))
            {
                try
                {
                    var rect = node.Current.BoundingRectangle;
                    if (!rect.IsEmpty && rect.Height > 0 && rect.Bottom < footerScreenTop)
                        continue;
                }
                catch (ElementNotAvailableException) { continue; }
            }

            AutomationElement? child;
            try { child = walker.GetFirstChild(node); }
            catch (ElementNotAvailableException) { continue; }

            while (child is not null)
            {
                stack.Push(child);
                try { child = walker.GetNextSibling(child); }
                catch (ElementNotAvailableException) { break; }
            }
        }

        return found;
    }

    private static Bar? TryBuildBarFromClockNode(
        AutomationElement clock,
        TreeWalker walker,
        Point origin,
        NativeMethods.RECT client,
        nint window,
        double duration)
    {
        // The TXGui slider is an anonymous pane between two clock texts.
        var group = walker.GetPreviousSibling(clock);
        var elapsed = group is null ? null : walker.GetPreviousSibling(group);
        if (group?.Current.ControlType != ControlType.Pane || elapsed?.Current.ControlType != ControlType.Text ||
            !TryParseClock(elapsed.Current.Name, out var seconds) || seconds > duration)
            return null;

        var control = walker.GetFirstChild(group);
        if (control?.Current.ControlType != ControlType.Pane || !string.IsNullOrEmpty(control.Current.Name) ||
            control.Current.IsOffscreen)
            return null;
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
            return null;
        // The TXGui control's bounds include the space for the thumb to
        // extend past both ends of its track. Drag between the thumb centers.
        var inset = (int)Math.Round(6 * GetDpiForWindow(window) / 96d);
        return new Bar(x + inset, y, width - 2 * inset, seconds);
    }

    private static bool IsOwner(Process process, QQMusicProcessRecovery.Owner owner) =>
        process.Id == owner.Pid && !process.HasExited && process.StartTime == owner.Started;

    private static Bar? TryGetCachedBar(nint window, int pid)
    {
        if (!GetClientRect(window, out var client))
            return null;
        var width = client.Right - client.Left;
        var height = client.Bottom - client.Top;
        lock (BarCacheGate)
        {
            if (_cachedBar is { } entry &&
                entry.Window == window &&
                entry.Pid == pid &&
                entry.ClientWidth == width &&
                entry.ClientHeight == height &&
                DateTimeOffset.UtcNow - entry.CachedAt <= BarCacheLifetime)
            {
                return entry.Bar;
            }
        }
        return null;
    }

    private static void CacheBar(nint window, int pid, Bar bar)
    {
        if (!GetClientRect(window, out var client))
            return;
        lock (BarCacheGate)
        {
            _cachedBar = (window, pid, client.Right - client.Left, client.Bottom - client.Top, bar, DateTimeOffset.UtcNow);
        }
    }

    private static void ClearBarCache()
    {
        lock (BarCacheGate)
        {
            _cachedBar = null;
        }
    }

    /// <summary>
    /// 仅在用户主动拖拽/点击跳转时按需向 Windows 请求全新 SMTC 管理器，绕过长生命周期会话对 QQ 音乐高达 5~10 秒的进度缓存滞后。
    /// Requests a fresh Windows SMTC manager strictly on-demand during an active user seek, bypassing the 5-10s timeline lag
    /// of long-lived SMTC session wrappers without ever running on a background polling timer.
    /// </summary>
    private static async Task<GlobalSystemMediaTransportControlsSession?> TryGetFreshQQSessionAsync(MediaSnapshot? expected = null)
    {
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().ConfigureAwait(false);
            var matches = manager?.GetSessions()
                .Where(s => string.Equals(s?.SourceAppUserModelId, QQMusicPlaybackMonitor.SourceId, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (matches is not { Length: > 0 })
                return null;
            if (matches.Length == 1)
                return matches[0];
            if (expected is null || string.IsNullOrWhiteSpace(expected.Title))
                return null;

            var expectedTitle = expected.Title.Trim();
            GlobalSystemMediaTransportControlsSession? matched = null;
            foreach (var candidate in matches)
            {
                if (candidate is null)
                    continue;
                GlobalSystemMediaTransportControlsSessionMediaProperties? props;
                try
                {
                    props = await candidate.TryGetMediaPropertiesAsync().AsTask().ConfigureAwait(false);
                }
                catch
                {
                    continue;
                }

                var candidateTitle = props?.Title?.Trim();
                if (string.IsNullOrEmpty(candidateTitle) ||
                    !string.Equals(candidateTitle, expectedTitle, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (matched is not null)
                    return null;
                matched = candidate;
            }

            return matched;
        }
        catch
        {
            return null;
        }
    }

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
