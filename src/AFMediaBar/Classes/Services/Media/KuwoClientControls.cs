using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 酷我音乐客户端单次采样结果：包含滚动窗口标题解析的曲目信息，以及共享内存/底部栏提供的播放状态、时间线与操控能力。
/// Single reading from the KuWo desktop client combining caption-parsed track metadata with shared-memory/footer playback state and control capabilities.
/// </summary>
internal sealed record KuwoPlayerReading(
    string Title,
    string Artist,
    bool? Playing,
    double PositionSeconds = 0,
    double DurationSeconds = 0,
    double PlaybackRate = 1.0,
    bool CanControl = false,
    bool CanSeek = false);

/// <summary>
/// 酷我音乐（<c>kwmusic.exe</c>）桌面端状态读取、后台播控与进度跳转适配。
/// 播放状态与时间线优先走只读共享内存（<see cref="KuwoSharedMemory"/>），仅在首次发现或窗口尺寸变化时扫描一次底部栏缓存客户区坐标，
/// 使播放/暂停/切歌/进度跳转在最小化与 <c>VipMusicPageDlg</c> 弹窗禁用状态下均可无焦点可靠执行。
/// Desktop playback reader, background transport controller, and seeker for KuWo Music (<c>kwmusic.exe</c>).
/// Reads playback state and timeline from read-only shared memory first (<see cref="KuwoSharedMemory"/>) and caches client-space footer coordinates once per window size so transport and seek work cleanly while minimized or modal-disabled.
/// </summary>
internal static class KuwoClientControls
{
    private const string WindowClass = KuwoSharedMemory.MainWindowClass;
    private const string CaptionMarker = "酷我音乐 ";

    /// <summary>
    /// 酷我客户端轮询、播控、跳转与收藏共用的互斥门控，防止并发访问 <see cref="KuwoFooter"/> 位图缓存或同时投递指针消息。
    /// Shared synchronization gate coordinating polling, transport commands, seeking, and favorite toggles for KuWo.
    /// </summary>
    internal static readonly SemaphoreSlim Access = new(1, 1);

    /// <summary>
    /// 读取酷我当前播放曲目、播放状态、进度、时长、倍速及可控能力。
    /// Reads KuWo's active track metadata, playback state, position, duration, rate, and control capabilities.
    /// </summary>
    internal static KuwoPlayerReading? Read(CancellationToken token, Audio.ApplicationVolumeService? audio = null)
    {
        if (FindCurrent(token) is not { } current)
        {
            return null;
        }

        bool hasShared = KuwoSharedMemory.TryReadLive(current.Window, current.ProcessId, out var shared);
        var layout = KuwoFooter.TryGetCachedClientLayout(current.Window);
        KuwoFooter? footer = null;

        // Steady-state polls rely on zero-cost shared memory. Only call PrintWindow once per window size
        // (while visible and non-minimized) to populate cached client coordinates, or as a fallback if shared memory is absent.
        if (layout is null &&
            NativeMethods.IsWindowVisible(current.Window) &&
            !NativeMethods.IsIconic(current.Window))
        {
            footer = KuwoFooter.Read(current.Window);
            layout = footer?.ClientLayout;
        }
        else if (!hasShared &&
                 NativeMethods.IsWindowVisible(current.Window) &&
                 !NativeMethods.IsIconic(current.Window))
        {
            footer = KuwoFooter.Read(current.Window);
            layout ??= footer?.ClientLayout;
        }

        bool? playing = hasShared ? shared.IsPlaying : footer?.Playing ??
            (layout is not null ? audio?.IsProcessActive(current.ProcessId) : null);
        double position = hasShared ? shared.PositionSeconds : 0d;
        double duration = hasShared ? shared.DurationSeconds : 0d;
        double rate = hasShared ? shared.PlaybackRate : 1.0;
        bool canControl = layout is not null && PlayerWindowAccess.CanControl(current.ProcessId);
        bool canSeek = canControl && layout is { HasProgressBar: true } && hasShared && duration > 0d && !IsLikelyVipPreviewDuration(duration);

        return current.Track with
        {
            Playing = playing,
            PositionSeconds = position,
            DurationSeconds = duration,
            PlaybackRate = rate,
            CanControl = canControl,
            CanSeek = canSeek
        };
    }

    /// <summary>
    /// 使用缓存客户区坐标执行酷我播放/暂停/上一首/下一首命令，优先通过共享内存（约 50ms 内翻转）或标题变更确认结果。
    /// Executes Play/Pause/Previous/Next using cached client coordinates and confirms via shared-memory state/position changes or caption updates.
    /// </summary>
    internal static bool Invoke(MediaTransportCommand command, MediaSnapshot expected, CancellationToken token,
        Audio.ApplicationVolumeService? audio = null)
    {
        var current = FindCurrent(token);
        if (current is not { } player || !Matches(player.Track, expected))
        {
            return false;
        }

        if (!PlayerWindowAccess.CanControl(player.ProcessId) ||
            !BackgroundPlayerWindow.Responsive(player.Window, player.ProcessId)) return false;
        var layout = KuwoFooter.GetOrReadClientLayout(player.Window);
        if (layout is null)
        {
            return false;
        }

        bool hasBeforeShared = KuwoSharedMemory.TryReadLive(player.Window, player.ProcessId, out var beforeShared);
        bool? beforePlaying = hasBeforeShared
            ? beforeShared.IsPlaying
            : (!NativeMethods.IsIconic(player.Window) && NativeMethods.IsWindowVisible(player.Window)
                ? KuwoFooter.Read(player.Window)?.Playing
                : audio?.IsProcessActive(player.ProcessId));
        if (beforePlaying is null && command is MediaTransportCommand.Play or MediaTransportCommand.Pause or MediaTransportCommand.TogglePlayPause)
            return false;

        if ((command == MediaTransportCommand.Play && beforePlaying == true) ||
            (command == MediaTransportCommand.Pause && beforePlaying == false))
        {
            return true;
        }

        // Revalidate before issuing any button press. A scan is safe to
        // retry, a click without a verified result is not.
        if (KuwoFooter.TryGetCachedClientLayout(player.Window) != layout)
        {
            layout = KuwoFooter.GetOrReadClientLayout(player.Window);
            if (layout is null) return false;
        }
        var clientPoint = command switch
        {
            MediaTransportCommand.Previous => layout.Previous,
            MediaTransportCommand.Next => layout.Next,
            MediaTransportCommand.TogglePlayPause or MediaTransportCommand.Play or MediaTransportCommand.Pause => layout.Play,
            _ => default
        };

        if (clientPoint.IsEmpty || !IsCurrent(player.Window, expected, token) ||
            !KuwoFooter.ClickClient(player.Window, clientPoint))
        {
            return false;
        }

        bool skip = command is MediaTransportCommand.Previous or MediaTransportCommand.Next;
        for (int attempt = 0; attempt < 12; attempt++)
        {
            Task.Delay(80, token).GetAwaiter().GetResult();

            if (FindCurrent(token) is not { } after || after.Window != player.Window)
            {
                return false;
            }

            bool same = Matches(after.Track, expected);
            if (skip)
            {
                if (!same)
                {
                    return true;
                }

                // Pressing Previous mid-song (> 5s) may restart the same track from near 0s instead of changing tracks.
                if (command == MediaTransportCommand.Previous &&
                    hasBeforeShared &&
                    beforeShared.PositionSeconds > 5.0 &&
                    KuwoSharedMemory.TryReadLive(after.Window, after.ProcessId, out var afterRestart) &&
                    afterRestart.PositionSeconds < 3.0)
                {
                    return true;
                }
            }
            else
            {
                if (!same)
                {
                    return false;
                }

                if (KuwoSharedMemory.TryReadLive(after.Window, after.ProcessId, out var afterShared))
                {
                    if (beforePlaying.HasValue && afterShared.IsPlaying != beforePlaying.Value)
                    {
                        return true;
                    }
                }
                else if (beforePlaying.HasValue && attempt % 4 == 3 &&
                         (NativeMethods.IsIconic(after.Window) || !NativeMethods.IsWindowVisible(after.Window)) &&
                         audio?.IsProcessActive(after.ProcessId) == !beforePlaying.Value)
                    return true;
                else if (beforePlaying.HasValue &&
                         !NativeMethods.IsIconic(after.Window) &&
                         NativeMethods.IsWindowVisible(after.Window) &&
                         KuwoFooter.Read(after.Window)?.Playing == !beforePlaying.Value)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// 通过向缓存客户区进度条投递后台指针序列执行进度跳转，并通过共享内存实时位置（<c>+0x764</c>）确认落地。
    /// Seeks KuWo playback via background pointer messages on the cached client progress bar and verifies movement via shared memory.
    /// </summary>
    internal static async Task<bool> TrySeekAsync(
        MediaSnapshot expected,
        double targetSeconds,
        double durationSeconds,
        Func<bool>? stillSelected,
        CancellationToken token,
        Action<double>? confirmedPosition = null)
    {
        if (!double.IsFinite(targetSeconds) || targetSeconds < 0 || stillSelected?.Invoke() == false)
        {
            return false;
        }

        if (FindCurrent(token) is not { } player || !Matches(player.Track, expected))
        {
            return false;
        }

        var layout = KuwoFooter.GetOrReadClientLayout(player.Window);
        if (layout is not { HasProgressBar: true })
        {
            return false;
        }

        bool hasBefore = KuwoSharedMemory.TryReadLive(player.Window, player.ProcessId, out var before);
        double effectiveDuration = hasBefore && before.DurationSeconds > 0 ? before.DurationSeconds : durationSeconds;
        if (!double.IsFinite(effectiveDuration) || effectiveDuration <= 0 || IsLikelyVipPreviewDuration(effectiveDuration))
        {
            return false;
        }

        double clampedTarget = Math.Clamp(targetSeconds, 0, effectiveDuration);
        double initialPosition = hasBefore ? before.PositionSeconds : expected.Position;
        bool initialPlaying = hasBefore ? before.IsPlaying : expected.IsPlaying;
        if (hasBefore && initialPosition == clampedTarget)
        {
            return true;
        }

        int clickX = KuwoFooter.ComputeProgressClickX(layout.ProgressLeft, layout.ProgressRight, clampedTarget, effectiveDuration);
        if (clickX < 0 || stillSelected?.Invoke() == false || !IsCurrent(player.Window, expected, token))
        {
            return false;
        }

        long dispatchedAt = Stopwatch.GetTimestamp();
        if (!await KuwoFooter.ClickProgressClientAsync(player.Window, clickX, layout.ProgressY, token).ConfigureAwait(false))
        {
            return false;
        }

        bool retried = false;
        for (int attempt = 0; attempt < 14; attempt++)
        {
            await Task.Delay(attempt < 6 ? 60 : 90, token).ConfigureAwait(false);
            if (stillSelected?.Invoke() == false || !IsCurrent(player.Window, expected, token))
            {
                return false;
            }

            if (KuwoSharedMemory.TryReadLive(player.Window, player.ProcessId, out var after))
            {
                double afterDuration = after.DurationSeconds > 0 ? after.DurationSeconds : effectiveDuration;
                TimeSpan elapsed = Stopwatch.GetElapsedTime(dispatchedAt);
                if (IsSeekConfirmed(
                    initialPosition,
                    clampedTarget,
                    afterDuration,
                    initialPlaying,
                    elapsed,
                    after.PositionSeconds,
                    allowClampedProgress: attempt >= 5, playbackRate: hasBefore ? before.PlaybackRate : expected.PlaybackRate))
                {
                    confirmedPosition?.Invoke(after.PositionSeconds);
                    return true;
                }
            }

            // If position has not responded after ~360ms and the window is visible, refresh layout once and retry.
            if (attempt == 5 && !retried &&
                NativeMethods.IsWindowVisible(player.Window) &&
                !NativeMethods.IsIconic(player.Window))
            {
                retried = true;
                if (KuwoFooter.Read(player.Window) is { ClientLayout.HasProgressBar: true } fresh)
                {
                    int retryX = KuwoFooter.ComputeProgressClickX(
                        fresh.ClientLayout.ProgressLeft,
                        fresh.ClientLayout.ProgressRight,
                        clampedTarget,
                        effectiveDuration);
                    if (retryX > 0 && stillSelected?.Invoke() != false && IsCurrent(player.Window, expected, token))
                    {
                        dispatchedAt = Stopwatch.GetTimestamp();
                        if (!await KuwoFooter.ClickProgressClientAsync(player.Window, retryX, fresh.ClientLayout.ProgressY, token).ConfigureAwait(false))
                        {
                            return false;
                        }
                    }
                }
            }
        }

        return false;
    }

    /// <summary>
    /// 校验共享内存观测到的位置是否已确认完成跳转（兼顾正常播放推进与 VIP 试听流边界钳制）。
    /// Checks whether the observed shared-memory position confirms the requested seek, accounting for playback drift and VIP preview clamping.
    /// </summary>
    /// <summary>
    /// 判断共享内存时长是否落入酷我非 VIP 试听流区间（约 29–30 秒）。
    /// 此类试听流在客户端 UI 进度条上仍按整首曲目总时长渲染，因此不宜直接用于歌词时长过滤或进度条比例换算。
    /// Determines whether a shared-memory stream duration falls inside KuWo's non-VIP preview window (~29–30s),
    /// where the UI progress bar still spans the full catalog song length and should not be used for duration-strict lyrics filtering or ratio seeking.
    /// </summary>
    internal static bool IsLikelyVipPreviewDuration(double durationSeconds) =>
        double.IsFinite(durationSeconds) && durationSeconds is >= 25.0 and <= 35.0;

    /// <summary>
    /// 返回传给歌词搜索管线的时长提示；遇到 29–30 秒 VIP 试听流时返回 <see langword="null"/> 以避免被完整版歌词时长过滤拒掉。
    /// Returns the duration hint passed to lyrics lookup, omitting ~29–30s VIP preview lengths so full-length synced lyrics still match.
    /// </summary>
    internal static double? ResolveLyricsDurationHint(double durationSeconds) =>
        double.IsFinite(durationSeconds) && durationSeconds > 0 && !IsLikelyVipPreviewDuration(durationSeconds)
            ? durationSeconds
            : null;

    internal static bool IsSeekConfirmed(
        double initialPosition,
        double targetPosition,
        double duration,
        bool isPlaying,
        TimeSpan elapsed,
        double observedPosition,
        bool allowClampedProgress = false, double playbackRate = 1)
    {
        if (!double.IsFinite(initialPosition) || !double.IsFinite(targetPosition) ||
            !double.IsFinite(duration) || duration <= 0 || !double.IsFinite(observedPosition))
        {
            return false;
        }

        double clampedTarget = Math.Clamp(targetPosition, 0, duration);
        double elapsedSeconds = Math.Max(0, elapsed.TotalSeconds) * MediaSessionGuard.Rate(playbackRate);
        double projectedTarget = Math.Clamp(clampedTarget + (isPlaying ? elapsedSeconds : 0), 0, duration);
        double unseekedProjected = Math.Clamp(initialPosition + (isPlaying ? elapsedSeconds : 0), 0, duration);
        double signedDelta = clampedTarget - initialPosition;
        double requestedDelta = Math.Abs(signedDelta);

        double tolerance = Math.Max(3.0, duration * 0.035);
        if (Math.Abs(observedPosition - projectedTarget) <= tolerance &&
            SeekMovement.IsProven(initialPosition, clampedTarget, unseekedProjected, observedPosition, .35, 1.5))
            return true;

        // VIP preview streams or subtle bar-margin offsets can land short of exact target while clearly jumping in the requested direction.
        if (allowClampedProgress && requestedDelta >= 3.0)
        {
            double directionalMove = (observedPosition - unseekedProjected) * Math.Sign(signedDelta);
            if (directionalMove >= Math.Min(2.5, requestedDelta * 0.3) &&
                observedPosition >= 0 && observedPosition <= duration)
            {
                return true;
            }
        }

        return false;
    }

    internal static bool Matches(KuwoPlayerReading track, MediaSnapshot expected) =>
        string.Equals(track.Title, expected.Title, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(track.Artist, expected.Artist, StringComparison.OrdinalIgnoreCase);

    internal static bool IsCurrent(nint window, MediaSnapshot expected, CancellationToken token) =>
        FindCurrent(token) is { } current && current.Window == window && Matches(current.Track, expected);

    internal static (nint Window, int ProcessId, KuwoPlayerReading Track)? FindCurrent(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var window = NativeMethods.FindWindow(WindowClass, null);
        if (window == 0)
        {
            KuwoFooter.ClearCachedLayout();
            return null;
        }

        if (NativeMethods.GetWindowThreadProcessId(window, out var pid) == 0 || pid <= 0)
        {
            return null;
        }

        if (!KuwoSharedMemory.IsKuwoProcess(pid) || !PlayerWindowAccess.CanControl(pid))
        {
            return null;
        }

        var caption = new StringBuilder(1024);
        if (GetWindowText(window, caption, caption.Capacity) == 0 || ParseCaption(caption.ToString()) is not { } track)
        {
            return null;
        }

        return (window, pid, track);
    }

    internal static KuwoPlayerReading? ParseCaption(string caption)
    {
        // The native player cycles every character of “酷我音乐 歌名-歌手-” through its window title.
        if (caption.Length <= CaptionMarker.Length + 2) return null;
        var ring = string.Concat(caption, caption);
        int start = ring.IndexOf(CaptionMarker, StringComparison.Ordinal);
        if (start < 0 || start >= caption.Length) return null;
        int nextMarker = ring.IndexOf(CaptionMarker, start + CaptionMarker.Length, StringComparison.Ordinal);
        if (nextMarker >= 0 && nextMarker < start + caption.Length) return null;

        var fields = ring.AsSpan(start + CaptionMarker.Length, caption.Length - CaptionMarker.Length);
        if (fields[^1] != '-') return null;
        fields = fields[..^1];
        int separator = fields.IndexOf('-');
        if (separator < 1) return null;
        // The caption has no escaping. Preserve ambiguous names (e.g. Jay-Z) together.
        if (fields[(separator + 1)..].Contains('-')) return new(fields.ToString(), string.Empty, null);
        var title = fields[..separator].Trim();
        if (title.IsEmpty) return null;
        return new KuwoPlayerReading(title.ToString(), fields[(separator + 1)..].Trim().ToString(), null);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder caption, int capacity);
}
