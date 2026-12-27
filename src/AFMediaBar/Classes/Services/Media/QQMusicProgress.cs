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
    private static readonly QQMusicFooterReader Footer = new();
    // QQ 22.93 can take >800 ms to enumerate a cold footer. Share one deadline
    // across hover cancellation, layout and reveal within the 4 s surface timeout.
    internal static readonly TimeSpan SeekLayoutBudget = TimeSpan.FromMilliseconds(1500);
    internal static readonly TimeSpan OptionalFooterBudget = TimeSpan.FromMilliseconds(500);
    private static readonly object BarCacheGate = new();
    private static readonly TimeSpan BarCacheLifetime = TimeSpan.FromMilliseconds(450);
    private static (QQMusicProcessRecovery.Owner Owner, bool Supported)? _support;
    private static (nint Window, int Pid, Bar Bar, long CachedAt)? _cachedBar;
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
                if (!IsOwner(process, owner) || !PlayerWindowAccess.CanControl(owner.Pid) || PlayerWindowAccess.Executable(owner.Pid) is not { } executable) return false;
                var version = FileVersionInfo.GetVersionInfo(executable);
                // FindBar 已对底部时钟与滑块结构做严格校验；放开大版本限制（20+）避免 QQ 音乐小版本升级后静默退化到慢速 SMTC。
                // FindBar strictly validates the footer clock/slider structure; allow major >= 20 so QQ minor updates keep fast native seek.
                var supported = EvaluateClientVersionCore(
                    version.FileMajorPart,
                    version.FileVersion,
                    version.OriginalFilename,
                    version.CompanyName);
                AppLogService.Current?.Info("QQMusic", $"Client {version.FileMajorPart}.{version.FileMinorPart}.{version.FileBuildPart}.{version.FilePrivatePart} supported={supported}");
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
        int generation = Footer.SeekGeneration;
        if (Footer.IsBusy || snapshot.Duration <= 0 ||
            Volatile.Read(ref _prewarmRunning) != 0 ||
            Volatile.Read(ref _activeSeekCount) > 0)
            return;

        long now = Stopwatch.GetTimestamp();
        long prev = Volatile.Read(ref _lastPrewarmAttemptTicks);
        if (prev != 0 && now - prev < PrewarmCooldownTicks)
            return;
        if (Interlocked.CompareExchange(ref _lastPrewarmAttemptTicks, now, prev) != prev)
            return;

        _ = PrewarmAfterHoverAsync();

        async Task PrewarmAfterHoverAsync()
        {
            if (!await Footer.WaitForHoverAsync(generation).ConfigureAwait(false) ||
                Interlocked.CompareExchange(ref _prewarmRunning, 1, 0) != 0)
                return;
            try
            {
                if (generation != Footer.SeekGeneration || Volatile.Read(ref _activeSeekCount) > 0 || !Supports(owner))
                    return;
                var window = QQMusicPlaybackMode.FindPlayer(out var processId);
                if (window == 0 || processId != owner.Pid || !Owns(window, processId) ||
                    !NativeMethods.IsWindowVisible(window) || NativeMethods.IsIconic(window))
                    return;
                using var process = Process.GetProcessById(owner.Pid);
                if (!IsOwner(process, owner) || TryGetCachedBar(window, owner.Pid).HasValue)
                    return;
                bool ShouldContinuePrewarm() =>
                    generation == Footer.SeekGeneration &&
                    Volatile.Read(ref _activeSeekCount) == 0 &&
                    Owns(window, processId) &&
                    NativeMethods.IsWindowVisible(window) &&
                    !NativeMethods.IsIconic(window);
                if (QQMusicFooterReader.Responsive(window, processId) && ShouldContinuePrewarm() &&
                    await ReadFooterAsync(window, snapshot.Duration, ShouldContinuePrewarm, OptionalFooterBudget).ConfigureAwait(false) is { } found &&
                    ShouldContinuePrewarm())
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
        }
    }

    internal static async Task<bool?> TrySeekAsync(MediaSnapshot snapshot, double positionSeconds,
        QQMusicProcessRecovery.Owner owner, GlobalSystemMediaTransportControlsSession session, Func<bool> stillSelected,
        Action<QQMusicTrackTimeline.Reading>? onConfirmed = null)
    {
        if (!stillSelected())
            return Skip("superseded before queue");
        Interlocked.Increment(ref _activeSeekCount);
        Footer.InvalidatePrewarm();
        try
        {
            await Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!stillSelected())
                    return Skip("superseded while queued");
                var started = Stopwatch.GetTimestamp();
                AppLogService.Current?.Info("QQSeek", $"Start pid={owner.Pid} target={positionSeconds:F2}");
                try
                {
                    return await Task.Run(() => SeekAsync(snapshot, positionSeconds, owner, session, stillSelected, onConfirmed))
                        .ConfigureAwait(false);
                }
                finally
                {
                    AppLogService.Current?.Info("QQSeek", $"End pid={owner.Pid} elapsed={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0}ms");
                }
            }
            catch (TimeoutException ex)
            {
                return Unconfirmed($"seek timed out ({ex.Message})");
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException or
                                       Win32Exception or ArgumentException or UnauthorizedAccessException)
            {
                return Unconfirmed($"client lookup failed ({ex.GetType().Name})");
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
        if (!IsOwner(process, owner)) return Unconfirmed("client restarted");

        var window = QQMusicPlaybackMode.FindPlayer(out var processId);
        var track = QQMusicTrackPreview.Track.From(snapshot.Title, snapshot.Artist);
        bool HasTrack() => QQMusicTrackPreviewWindow.Matches(window, owner.Pid, track);
        if (owner.Pid != processId || !HasTrack()) return Unconfirmed("window or recording changed");
        bool Responsive() => QQMusicFooterReader.Responsive(window, processId);
        AppLogService.Current?.Info("QQSeek",
            $"Window visible={NativeMethods.IsWindowVisible(window)} minimized={NativeMethods.IsIconic(window)} dpi={GetDpiForWindow(window)} prewarm={Volatile.Read(ref _prewarmRunning)}");
        // Probe responsiveness only after the cancelled read exits. Its current
        // provider call can block WM_NULL longer than the 120ms probe timeout.
        // A single in-flight TXGui call can outlast a quick press/release. Cancel the
        // hover at its next boundary and resume immediately when it actually returns.
        long layoutStarted = Stopwatch.GetTimestamp();
        TimeSpan RemainingLayoutBudget()
        {
            var remaining = SeekLayoutBudget - Stopwatch.GetElapsedTime(layoutStarted);
            return remaining > TimeSpan.Zero ? remaining : throw new TimeoutException("seek layout expired");
        }
        if (Footer.IsBusy &&
            !await Footer.WaitForReleaseAsync(RemainingLayoutBudget()).ConfigureAwait(false))
            return Unconfirmed("cancelled hover still in provider");
        if (Footer.IsBusy || !stillSelected() || !HasTrack() || !IsOwner(process, owner) || !Responsive())
            return Unconfirmed("previous footer lookup busy or selection changed");

        using var background = TryOpen(window, processId);
        if (background is null) return Skip("window unavailable");

        // 托盘/最小化唤醒后需留足 TXGui 布局与命中区重建时间（95ms），再校验客户区尺寸并复用缓存坐标；窗口可见时零等待。
        // After waking from tray/minimized state, give TXGui 95ms to rebuild its layout & client rect before checking cached bar geometry; 0ms when already visible.
        bool CanSend() => stillSelected() && HasTrack() && IsOwner(process, owner);
        if (background.NeedsLayout)
        {
            // After SW_HIDE + minimize, QQ 22.93 can expose its entire footer
            // while ignoring its slider until notified that the layout is visible.
            // Only an explicit seek may wake it. Keep the existing readback proof.
            if (!CanSend() || !background.NotifyLayoutVisible())
                return Unconfirmed("player did not resume its layout");
            if (!QQMusicPlaybackModeMenu.RevealControls(window, processId)) return Unconfirmed("footer remains hidden");
            await Task.Delay(240).ConfigureAwait(false);
        }
        if (!CanSend()) return Unconfirmed("selection changed during layout");

        // 优先复用同窗口同客户区尺寸的近期进度条几何，避免每次拖拽都整棵树跑一次跨进程 UIA 全扫描。
        // Cache only the route through the accessibility tree. QQ can replace the
        // entire bottom row without changing the size, DPI or even the track.
        var hint = background.NeedsLayout ? null : TryGetCachedBar(window, owner.Pid);
        var resolved = await ReadFooterAsync(window, snapshot.Duration, stillSelected,
            RemainingLayoutBudget(), hint).ConfigureAwait(false);
        if (resolved is null)
        {
            ClearBarCache();
            if (!CanSend() || !Responsive() || !QQMusicPlaybackModeMenu.RevealControls(window, processId))
                return Unconfirmed("footer unavailable or window stopped responding");
            await Task.Delay(200).ConfigureAwait(false);
            if (!CanSend() || !Responsive()) return Unconfirmed("window unavailable after footer reveal");
            resolved = await ReadFooterAsync(window, snapshot.Duration, stillSelected, RemainingLayoutBudget()).ConfigureAwait(false);
        }
        if (resolved is { } found)
            CacheBar(window, owner.Pid, found);
        if (!CanSend() || !Responsive()) return Unconfirmed("window or selection changed after layout");
        if (resolved is not { } bar) return Skip("seek row unavailable after layout check");
        // BUG-609: the selected wrapper can still report Playing after QQ has paused
        // (and vice versa). Only sample the current recording once a real click is ready.
        var beforeClick = await TryGetFreshQQSessionAsync(snapshot, verifyTrack: true)
            .WaitAsync(RemainingLayoutBudget()).ConfigureAwait(false);
        if (beforeClick is null || !CanSend()) return Unconfirmed("missing current recording before click");
        session = beforeClick;
        var timeline = session.GetTimelineProperties();
        var position = (timeline.Position - timeline.StartTime).TotalSeconds;
        var duration = (timeline.EndTime - timeline.StartTime).TotalSeconds;
        var observedAt = DateTimeOffset.UtcNow;
        var playback = session.GetPlaybackInfo()?.PlaybackStatus;
        if (duration <= 0 || Math.Abs(duration - snapshot.Duration) > 1 ||
            playback is not (GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused or
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)) return Unconfirmed("player timeline unavailable");
        var target = Math.Clamp(positionSeconds, 0, duration);
        var paused = playback == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused;
        void Confirm(double seconds, double length, DateTimeOffset updatedAt) =>
            onConfirmed?.Invoke(new(seconds, length, updatedAt) { VerifiedPlayback = (!paused, observedAt) });
        var dispatchedAt = DateTimeOffset.UtcNow;
        var snapshotNewerThanSmtc = !paused && snapshot.TimelineUpdatedAt > timeline.LastUpdatedTime;
        var projectedPosition = snapshotNewerThanSmtc
            ? QQMusicSeekConfirmation.Project(snapshot.Position, snapshot.TimelineUpdatedAt, dispatchedAt, !paused, duration)
            : QQMusicSeekConfirmation.Project(position, timeline.LastUpdatedTime, dispatchedAt, !paused, duration);
        var nativePosition = paused ? projectedPosition : QQMusicSeekConfirmation.ResolveOrigin(projectedPosition, bar.Elapsed);
        if (!snapshotNewerThanSmtc && timeline.LastUpdatedTime != default && nativePosition == projectedPosition &&
            projectedPosition == target && HasTrack())
        {
            Confirm(position, duration, timeline.LastUpdatedTime);
            return true;
        }

        // Click the requested point directly. A drag whose initial point comes
        // from an old SMTC clock can first jump to that unrelated position.
        var point = bar.PositionAt(target / duration);
        if (!CanSend()) return Unconfirmed("selection changed before click");
        if (!bar.Layout.IsCurrent(window)) return Unconfirmed("layout changed before click");
        var (pressed, released) = DispatchSliderClick(window, point, bar.Y);
        AppLogService.Current?.Info("QQSeek",
            $"Click layoutMs={Stopwatch.GetElapsedTime(layoutStarted).TotalMilliseconds:F0} hint={hint.HasValue} down={pressed} up={released} paused={paused} width={bar.Width} origin={nativePosition:F2} duration={duration:F2}");
        if (!pressed || !released) return Unconfirmed("incomplete pointer dispatch");
        var effectivePreviousUpdate = snapshotNewerThanSmtc ? snapshot.TimelineUpdatedAt : timeline.LastUpdatedTime;

        try
        {
            var pauseRestored = false;
            var retried = false;
            // A slow optional clock must not abort SMTC confirmation or the pause
            // restore. Never start more walks after an unresponsive readback.
            var clockTimedOut = false;
            async Task<Bar?> ReadClockAsync()
            {
                if (clockTimedOut) return null;
                if (!Responsive())
                {
                    clockTimedOut = true;
                    return null;
                }
                try
                {
                    return await ReadFooterAsync(window, snapshot.Duration, stillSelected, OptionalFooterBudget).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    clockTimedOut = true;
                    return null;
                }
                catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException)
                {
                    // A rebuilding TXGui subtree can disappear between FindAll and
                    // reading a clock. Leave confirmation to fresh SMTC samples.
                    clockTimedOut = true;
                    return null;
                }
            }
            var nativeVerifiedAttempted = false;
            var lateNativeVerifiedAttempted = false;
            int? nativeClockConfirmed = null;
            DateTimeOffset nativeClockObservedAt = default;
            int? lastNativeElapsed = null;
            double lastActual = double.NaN;
            DateTimeOffset lastUpdated = default;
            GlobalSystemMediaTransportControlsSession activeSession = session;
            // A native clock can establish displacement, but not the playback state.
            // Recheck after a potentially slow footer walk, including before a retry.
            async Task<bool> StateMatchesAsync()
            {
                var fresh = await TryGetFreshQQSessionAsync(snapshot, verifyTrack: true).ConfigureAwait(false);
                observedAt = DateTimeOffset.UtcNow;
                return fresh?.GetPlaybackInfo()?.PlaybackStatus == playback && CanSend();
            }

            for (var attempt = 0; attempt < 56; attempt++)
            {
                await Task.Delay(pauseRestored ? QQMusicSeekConfirmation.PauseSettleDelay :
                    TimeSpan.FromMilliseconds(attempt < 14 ? 20 : 30)).ConfigureAwait(false);
                if (!stillSelected() || !HasTrack() || !IsOwner(process, owner))
                    return Unconfirmed("selection or recording changed after click");

                // 按需向 Windows 拉取全新的 SMTC 会话（绝不复用会滞后 5~10 秒的长生命周期管理器），
                // 在前 ~440ms 内连续采用轻量 WinRT 采样确认（零 UIA 跨进程阻塞），兼顾本地秒切与在线缓冲场景。
                // Request a genuinely fresh SMTC session on demand (never reusing a stale long-lived manager that lags 5-10s)
                // across fast/medium/buffered checkpoints so normal seeks confirm via lightweight WinRT without touching UIA.
                // On a paused seek, catch the first proven auto-resume as early as
                // possible. Check again immediately after the pause has settled.
                if (attempt is 2 or 5 or 9 or 13 or 18 or 26 or 36 or 48 ||
                    pauseRestored || (paused && attempt is 0 or 3 or 7))
                {
                    if (await TryGetFreshQQSessionAsync(snapshot, verifyTrack: paused).ConfigureAwait(false) is { } fresh)
                        activeSession = fresh;
                    else if (pauseRestored)
                        return Unconfirmed("missing settled pause state");
                    else if (paused)
                        continue;
                }
                else if (paused)
                    continue; // Never infer pause preservation or issue a pause from an old wrapper.

                observedAt = DateTimeOffset.UtcNow;
                var info = activeSession.GetPlaybackInfo();
                var currentStatus = info?.PlaybackStatus;
                var readback = activeSession.GetTimelineProperties();
                var actual = (readback.Position - readback.StartTime).TotalSeconds;
                var actualDuration = (readback.EndTime - readback.StartTime).TotalSeconds;
                if (Math.Abs(actualDuration - duration) > 1 || !CanSend())
                    return Unconfirmed("recording changed during readback");
                if (pauseRestored)
                {
                    // The SMTC status and timeline settle independently. A whole-second
                    // UIA clock must never turn a precise out-of-range result into success.
                    AppLogService.Current?.Info("QQSeek",
                        $"Settled status={currentStatus} beforePause={lastActual:F3} actual={actual:F3} target={target:F3}");
                    if (currentStatus != playback || readback.LastUpdatedTime < lastUpdated)
                        return Unconfirmed("settled pause state or clock did not match");
                }
                lastActual = actual;
                lastUpdated = readback.LastUpdatedTime;
                if (paused && currentStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                {
                    // QQ 22.93 can resume on slider release. A later user play or an
                    // unrelated clock change is not a reason to send a pause.
                    if (!pauseRestored && QQMusicSeekConfirmation.ShouldRestorePause(nativePosition, target, duration,
                        dispatchedAt, effectivePreviousUpdate, actual, readback.LastUpdatedTime,
                        DateTimeOffset.UtcNow, bar.Width - 1))
                    {
                        pauseRestored = true; // One request only. A subsequent fresh read must confirm it.
                        var useSession = info?.Controls?.IsPauseEnabled == true;
                        var accepted = useSession
                            ? await activeSession.TryPauseAsync().AsTask().WaitAsync(TimeSpan.FromMilliseconds(350)).ConfigureAwait(false)
                            : await QQMusicTransport.TryLaunchAsync("/playcontrol", "pause",
                                client => IsOwner(client, owner) && CanSend()).ConfigureAwait(false);
                        AppLogService.Current?.Info("QQSeek",
                            $"Restore pause smtc={useSession} accepted={accepted} elapsedMs={(DateTimeOffset.UtcNow - dispatchedAt).TotalMilliseconds:F0}");
                    }
                    continue;
                }
                // Before QQ reports auto-resume, a new timeline can briefly still
                // be paired with the old Paused status. Do not confirm that edge.
                if (paused && !pauseRestored && observedAt - dispatchedAt < QQMusicSeekConfirmation.PauseSettleDelay)
                    continue;
                if (currentStatus == playback &&
                    QQMusicSeekConfirmation.IsConfirmed(nativePosition, target, duration, !paused, dispatchedAt,
                        effectivePreviousUpdate, actual, readback.LastUpdatedTime, bar.Width - 1))
                {
                    Confirm(actual, actualDuration, readback.LastUpdatedTime);
                    return true;
                }
                if (pauseRestored)
                    return Unconfirmed("settled pause position did not match");

                // 仅当 5 轮全新 SMTC 采样（~440ms）仍未确认时才回退到跨进程 UIA 校验与单次补点，
                // 彻底避免正常跳转期间对 TXGui UI 线程发起 UIA 遍历导致音频/界面卡顿。
                // Only inspect the native footer via cross-process UIA if 5 fresh SMTC polls (~440ms) still have not confirmed,
                // eliminating TXGui UI-thread stalls during normal seeks.
                if (attempt >= 19 && !nativeVerifiedAttempted)
                {
                    nativeVerifiedAttempted = true;
                    if (await ReadClockAsync().ConfigureAwait(false) is { } verifyBar)
                    {
                        lastNativeElapsed = verifyBar.Elapsed;
                        var nowUtc = DateTimeOffset.UtcNow;
                        bool geometryMoved = verifyBar.Layout != bar.Layout ||
                            !SameSlider(bar.X, bar.Y, bar.Width, verifyBar.X, verifyBar.Y, verifyBar.Width);
                        if (geometryMoved)
                        {
                            bar = verifyBar;
                            CacheBar(window, owner.Pid, verifyBar);
                        }
                        // A changed footer means the old geometry was stale. It does
                        // not prove the first click missed. Check movement first.
                        if (QQMusicSeekConfirmation.IsNativeClockConfirmed(nativePosition, target, duration, !paused,
                            dispatchedAt, verifyBar.Elapsed, nowUtc, bar.Width - 1))
                        {
                            nativeClockConfirmed = verifyBar.Elapsed;
                            nativeClockObservedAt = nowUtc;
                            if (currentStatus == playback && await StateMatchesAsync().ConfigureAwait(false))
                            {
                                var projectedNative = ProjectNativeClock(verifyBar.Elapsed, nowUtc, nowUtc, paused, duration);
                                Confirm(projectedNative, duration, nowUtc);
                                return true;
                            }
                        }
                        else if (!retried && !pauseRestored && currentStatus == playback &&
                            QQMusicSeekConfirmation.ShouldRetryNativeClick(nativePosition, target, duration, !paused,
                                dispatchedAt, verifyBar.Elapsed, nowUtc) &&
                            await StateMatchesAsync().ConfigureAwait(false))
                        {
                            if (!Responsive())
                            {
                                clockTimedOut = true;
                                continue;
                            }
                            if (!CanSend() || !bar.Layout.IsCurrent(window)) return Unconfirmed("selection or layout changed before retry");
                            dispatchedAt = DateTimeOffset.UtcNow;
                            (pressed, released) = DispatchSliderClick(window, bar.PositionAt(target / duration), bar.Y);
                            if (!pressed || !released) return Unconfirmed("incomplete pointer retry");
                            retried = true;
                        }
                    }
                    else if (stillSelected())
                    {
                        ClearBarCache();
                    }
                }
                else if (attempt >= 36 && !lateNativeVerifiedAttempted && currentStatus == playback && HasTrack())
                {
                    lateNativeVerifiedAttempted = true;

                    if (nativeClockConfirmed is null && await ReadClockAsync().ConfigureAwait(false) is { } lateBar)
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

                    if (nativeClockConfirmed is { } confirmedSeconds && await StateMatchesAsync().ConfigureAwait(false))
                    {
                        var nowUtc = DateTimeOffset.UtcNow;
                        var projectedNative = ProjectNativeClock(confirmedSeconds, nativeClockObservedAt, nowUtc, paused, duration);
                        Confirm(projectedNative, duration, nowUtc);
                        return true;
                    }
                }
            }

            if (await TryGetFreshQQSessionAsync(snapshot, verifyTrack: true).ConfigureAwait(false) is not { } finalSession)
                return Unconfirmed("no fresh recording before final check");
            activeSession = finalSession;
            if (!stillSelected() || !HasTrack() || !IsOwner(process, owner))
                return Unconfirmed("selection or recording changed before final check");

            observedAt = DateTimeOffset.UtcNow;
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
                    Confirm(finalActual, finalDuration, finalReadback.LastUpdatedTime);
                    return true;
                }

                if (nativeClockConfirmed is null && await ReadClockAsync().ConfigureAwait(false) is { } finalBar)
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

                if (nativeClockConfirmed is { } finalNativeSeconds && await StateMatchesAsync().ConfigureAwait(false))
                {
                    var nowUtc = DateTimeOffset.UtcNow;
                    var projectedNative = ProjectNativeClock(finalNativeSeconds, nativeClockObservedAt, nowUtc, paused, duration);
                    Confirm(projectedNative, duration, nowUtc);
                    return true;
                }
            }

            if (stillSelected())
                ClearBarCache();
            return Unconfirmed($"no matching readback for {target:F2}s (down={pressed}, up={released}, actual={lastActual:F2}, native={lastNativeElapsed?.ToString(CultureInfo.InvariantCulture) ?? "none"}, hint={hint.HasValue}, layout={background.NeedsLayout}, retried={retried}, updated={lastUpdated:HH:mm:ss.fff})");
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
            if (!SendPointer(window, 0x200, 0, point, y)) return (false, false);
            bool pressed = SendPointer(window, 0x201, 1, point, y);
            bool released = SendPointer(window, 0x202, 0, point, y);
            return (pressed, released);
        }
        finally
        {
            if (previousDpi != 0) SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    private static Task<Bar?> ReadFooterAsync(nint window, double duration, Func<bool> current, TimeSpan budget, Bar? hint = null) =>
        Footer.ReadAsync(keepReading => FindBar(window, duration, keepReading, hint), current, budget);

    private static Bar? FindBar(nint window, double duration, Func<bool> shouldContinue, Bar? hint)
    {
        if (!shouldContinue())
            return null;

        // TXGui's child accessibility boxes are in the player window's DPI
        // context, which can differ from the physical top-level UIA bounds.
        var previousDpi = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(window));
        try
        {
            var origin = new Point();
            if (!ClientToScreen(window, ref origin) || !GetClientRect(window, out var client)) return null;
            var layout = new BarLayout(client.Right - client.Left, client.Bottom - client.Top, GetDpiForWindow(window));
            if (!layout.IsValid) return null;
            if (!shouldContinue()) return null;
            var element = AutomationElement.FromHandle(window);
            if (!shouldContinue()) return null;
            Bar? result = null;
            if (hint is { Path: { Length: > 0 } path } cached && cached.Layout == layout)
            {
                var row = TryFindBarInFooterSubtree(element, origin, client, window, duration, shouldContinue, path);
                if (row is { } fresh && SameSlider(cached.X, cached.Y, cached.Width, fresh.X, fresh.Y, fresh.Width))
                    result = fresh;
            }
            if (!shouldContinue()) return null;
            result ??= TryFindBarInFooterSubtree(element, origin, client, window, duration, shouldContinue);
            if (result is null || !shouldContinue()) return null;
            // UIA reports screen coordinates. A move during the walk invalidates the
            // original offset, even if the new client has exactly the same size.
            var end = new Point();
            return ClientToScreen(window, ref end) && end.X == origin.X && end.Y == origin.Y && layout.IsCurrent(window)
                ? result.Value with { Layout = layout } : null;
        }
        finally
        {
            if (previousDpi != 0) SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    internal static bool SameSlider(int x, int y, int width, int freshX, int freshY, int freshWidth) =>
        width > 0 && x == freshX && y == freshY && width == freshWidth;

    private static Bar? TryFindBarInFooterSubtree(AutomationElement root,
        Point origin, NativeMethods.RECT client, nint window, double duration, Func<bool> shouldContinue,
        int[]? route = null)
    {
        // Fetch each direct sibling group together. Per-property Current calls
        // across TXGui were consuming the entire deadline before reaching the clocks.
        var cache = new CacheRequest { TreeScope = TreeScope.Element, TreeFilter = Automation.ControlViewCondition };
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.BoundingRectangleProperty);
        using var scope = cache.Activate();
        var stack = new Stack<(AutomationElement Node, int[] Path)>();
        stack.Push((root, []));
        int remaining = 450;
        Bar? found = null;
        while (stack.TryPop(out var item))
        {
            if (!shouldContinue()) return null;
            AutomationElementCollection children;
            try { children = item.Node.FindAll(TreeScope.Children, Automation.ControlViewCondition); }
            catch (ElementNotAvailableException) { continue; }
            remaining -= children.Count;
            if (remaining < 0 || !shouldContinue()) return null;
            for (int i = 0; i < children.Count; i++)
            {
                bool following = route is not null && item.Path.Length < route.Length;
                if (following && i != route![item.Path.Length]) continue;
                var child = children[i];
                var type = child.Cached.ControlType;
                var rect = child.Cached.BoundingRectangle;
                if (!following && type == ControlType.Text && i >= 2 && IsSliderHost(children[i - 1].Cached.ControlType) &&
                    children[i - 2].Cached.ControlType == ControlType.Text)
                {
                    if (!CanBracketSlider(children[i - 2].Cached.BoundingRectangle, rect, origin.Y, client.Bottom) ||
                        !shouldContinue() ||
                        !MatchesDuration(child.Current.Name, duration) || !shouldContinue()) continue;
                    var candidate = TryBuildBarFromClockNode(children[i - 2], children[i - 1], child,
                        cache, origin, client, window, duration, shouldContinue);
                    if (!candidate.HasValue) continue;
                    if (found.HasValue) return null;
                    found = candidate.Value with { Path = item.Path };
                }
                else if ((type == ControlType.Pane || type == ControlType.Group ||
                          type == ControlType.Custom || type == ControlType.Window) &&
                         CanContainFooter(rect, origin.Y, client.Right, client.Bottom))
                {
                    if (route is null || following) stack.Push((child, [.. item.Path, i]));
                }
            }
        }
        return found;
    }

    // The seek row lives inside a wide dock at the bottom. A tall narrow
    // sidebar and the content panes ending above it cannot own that dock.
    internal static bool CanContainFooter(System.Windows.Rect bounds, int top, int width, int height) =>
        !bounds.IsEmpty && bounds.Width >= 100 && bounds.Height > 5 &&
        bounds.Bottom >= top + height * .9 && bounds.Top < top + height &&
        (bounds.Height < height * .5 || bounds.Width >= width * .35);

    internal static bool IsSliderHost(ControlType type) =>
        type == ControlType.Pane || type == ControlType.Slider;

    // Reject pairs that cannot possibly bracket a 100px track before asking
    // TXGui for their names. This uses only the already-cached sibling bounds.
    internal static bool CanBracketSlider(System.Windows.Rect first, System.Windows.Rect last, int top, int height) =>
        !first.IsEmpty && !last.IsEmpty &&
        last.Left - first.Right >= 99 &&
        Math.Max(first.Top, last.Top) <= Math.Min(first.Bottom, last.Bottom) &&
        last.Bottom >= top + height * .75;

    private static Bar? TryBuildBarFromClockNode(AutomationElement elapsed, AutomationElement group,
        AutomationElement clock, CacheRequest cache, Point origin, NativeMethods.RECT client,
        nint window, double duration, Func<bool> shouldContinue)
    {
        if (!TryParseClock(elapsed.Current.Name, out var seconds) || seconds > Math.Ceiling(duration) ||
            !shouldContinue())
            return null;
        // Accept an explicit Slider or the older anonymous Pane. Both still need
        // two aligned clocks, a unique footer row and a matching recording.
        var control = group;
        if (group.Cached.ControlType == ControlType.Slider)
        {
            if (group.Current.IsOffscreen) return null;
        }
        else
        {
            // Fetch the anonymous TXGui pane and both of its remaining properties
            // together. Do not request names for every node in the player.
            var sliderCache = cache.Clone();
            sliderCache.Add(AutomationElement.NameProperty);
            sliderCache.Add(AutomationElement.IsOffscreenProperty);
            control = TreeWalker.ControlViewWalker.GetFirstChild(group, sliderCache);
            if (control is null || !IsSliderHost(control.Cached.ControlType) ||
                (control.Cached.ControlType == ControlType.Pane && !string.IsNullOrEmpty(control.Cached.Name)) ||
                control.Cached.IsOffscreen)
                return null;
        }
        var bounds = control.Cached.BoundingRectangle;
        if (bounds.IsEmpty) return null;
        var x = (int)Math.Round(bounds.Left - origin.X);
        var y = (int)Math.Round(bounds.Top + bounds.Height / 2 - origin.Y);
        var width = (int)Math.Round(bounds.Width);
        // Other rows can contain same-duration song labels. The player
        // controls are a single footer row with the clock at either end.
        var first = elapsed.Cached.BoundingRectangle;
        var last = clock.Cached.BoundingRectangle;
        if (first.IsEmpty || last.IsEmpty) return null;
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
        process.Id == owner.Pid && PlayerWindowAccess.CreationTime(owner.Pid) is > 0 and var created &&
        created == owner.Started.ToFileTime();

    private static Bar? TryGetCachedBar(nint window, int pid)
    {
        Bar cached;
        lock (BarCacheGate)
        {
            if (_cachedBar is not { } entry || entry.Window != window || entry.Pid != pid ||
                Stopwatch.GetElapsedTime(entry.CachedAt) > BarCacheLifetime)
                return null;
            cached = entry.Bar;
        }
        return cached.Layout.IsCurrent(window) ? cached : null;
    }

    private static void CacheBar(nint window, int pid, Bar bar)
    {
        lock (BarCacheGate)
        {
            _cachedBar = (window, pid, bar, Stopwatch.GetTimestamp());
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
    private static async Task<GlobalSystemMediaTransportControlsSession?> TryGetFreshQQSessionAsync(
        MediaSnapshot expected, bool verifyTrack)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        try
        {
            var manager = await MediaSessionGuard.WaitForReadAsync(
                GlobalSystemMediaTransportControlsSessionManager.RequestAsync(), timeout.Token).ConfigureAwait(false);
            var matches = manager?.GetSessions()
                .Where(s => string.Equals(s?.SourceAppUserModelId, QQMusicPlaybackMonitor.SourceId, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (matches is not { Length: > 0 })
                return null;
            if (matches.Length == 1 && !verifyTrack)
                return matches[0];
            if (string.IsNullOrWhiteSpace(expected.Title))
                return null;

            var track = QQMusicTrackPreview.Track.From(expected.Title, expected.Artist);
            GlobalSystemMediaTransportControlsSession? matched = null;
            foreach (var candidate in matches)
            {
                if (candidate is null)
                    continue;
                timeout.Token.ThrowIfCancellationRequested();
                var props = await MediaSessionGuard.WaitForReadAsync(
                    candidate.TryGetMediaPropertiesAsync(), timeout.Token).ConfigureAwait(false);

                if (props is null || QQMusicTrackPreview.Track.From(props.Title, props.Artist) != track ||
                    QQMusicTrackTimeline.IsDifferentEdition(expected.QQAlbumTitle, expected.QQTrackNumber,
                        props.AlbumTitle, props.TrackNumber))
                {
                    continue;
                }

                if (matched is not null)
                    return null;
                matched = candidate;
            }

            return matched;
        }
        catch (OperationCanceledException ex) when (timeout.IsCancellationRequested)
        {
            // No fresh evidence. End the seek without another click or a stale-session fallback.
            throw new TimeoutException("QQ session read expired", ex);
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

    internal static bool MatchesDuration(string? value, double duration) =>
        double.IsFinite(duration) && duration > 0 && TryParseClock(value, out int seconds) &&
        (seconds == Math.Floor(duration) || seconds == Math.Round(duration, MidpointRounding.AwayFromZero));

    private static bool TryParseClock(string? value, out int seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var parts = value.Trim().Split(':');
        static bool Number(string part, out int result) =>
            int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out result);
        int hours = 0;
        if (parts.Length is not (2 or 3) ||
            (parts.Length == 3 && (!Number(parts[0], out hours) || hours > 24)) ||
            !Number(parts[^2], out int minutes) || minutes > (parts.Length == 3 ? 59 : 1440) ||
            parts[^1].Length != 2 || !Number(parts[^1], out int remainder) || remainder >= 60) return false;
        seconds = hours * 3600 + minutes * 60 + remainder;
        return true;
    }

    internal readonly record struct BarLayout(int Width, int Height, uint Dpi)
    {
        internal bool IsValid => Width > 0 && Height > 0 && Dpi > 0;
        internal bool IsCurrent(nint window)
        {
            if (!IsValid || Dpi != GetDpiForWindow(window)) return false;
            var previous = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(window));
            try
            {
                return GetClientRect(window, out var client) &&
                    Width == client.Right - client.Left && Height == client.Bottom - client.Top;
            }
            finally { if (previous != 0) SetThreadDpiAwarenessContext(previous); }
        }
    }

    private readonly record struct Bar(int X, int Y, int Width, int Elapsed, BarLayout Layout = default, int[]? Path = null)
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
