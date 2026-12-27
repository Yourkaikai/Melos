using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json;
using Accessibility;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using Microsoft.Win32;
using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace AFMediaBar.Classes.Services;

internal enum NetEaseTransportButtonKind
{
    Unknown,
    Previous,
    Play,
    Pause,
    PlayPause,
    Next
}

internal static class NetEaseTransport
{
    private const string ExecutableName = "cloudmusic.exe";
    private const string ProtocolArgument = "--webcmd=\"%1\"";
    private const int ButtonRole = 43;
    // NetEase 3.1.44 exposes the main bottom play/pause orb as ROLE_SYSTEM_BUTTONMENU (57).
    private const int ButtonMenuRole = 57;
    private const int ImageRole = 40;

    internal static bool IsTransportButtonRole(int role) => role is ButtonRole or ButtonMenuRole;
    private static readonly TimeSpan AccessibleControlTimeout = TimeSpan.FromSeconds(2);
    private static readonly SemaphoreSlim AccessibleGate = new(1, 1);

    internal static bool IsSource(string? sourceId) =>
        string.Equals(sourceId, NetEaseMediaProvider.MemoryPlayerSourceId, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Path.GetFileName(sourceId), ExecutableName, StringComparison.OrdinalIgnoreCase);

    private static readonly PlayerOperationGate SystemCommands = new();
    private static readonly PlayerOperationGate SnapshotReads = new();

    internal static async Task<bool?> TrySendSystemAsync(string? selectedSourceId, string name, bool? expectedPlaying,
        Func<Session, Task<bool>> send, Func<bool> canDispatch, Func<Session, Task> publish)
    {
        var result = await SystemCommands.RunAsync(ExecutableName, token => Task.Run(() =>
            SendOnWorkerAsync(selectedSourceId, name, expectedPlaying, send,
                () => !token.IsCancellationRequested && canDispatch()), token), TimeSpan.FromSeconds(5));
        // A late write might already have reached the client. Never run a fallback after a timeout.
        if (!result.Finished || !canDispatch()) return false;
        if (result.Observed is { } observed) await publish(observed);
        return result.Verdict;
    }

    private static async Task<(bool Finished, bool? Verdict, Session? Observed)> SendOnWorkerAsync(
        string? selectedSourceId, string name, bool? expectedPlaying,
        Func<Session, Task<bool>> send, Func<bool> canDispatch)
    {
        // The catalog wrapper can continue reporting Paused after the player resumed.
        Session[] matches;
        GlobalSystemMediaTransportControlsSessionManager manager;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            manager = await MediaSessionGuard.WaitForReadAsync(
                GlobalSystemMediaTransportControlsSessionManager.RequestAsync(), timeout.Token);
            matches = manager.GetSessions().Where(session => MediaSessionGuard.SourceId(session) is { } id && IsSource(id) &&
                (selectedSourceId is null || string.Equals(id, selectedSourceId,
                    StringComparison.OrdinalIgnoreCase))).Take(2).ToArray();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException)
        {
            // Discovery failed before any command. Preserve the existing-window fallback.
            AppLogService.Current?.Warn("Transport", $"NetEase session unavailable before dispatch ({ex.GetType().Name})");
            return (true, null, null);
        }
        if (matches is not [var match])
            return (true, null, null);

        bool dispatched = false;
        try
        {
            var result = await NativeMediaTransport.SendAndReadBackWithStatusAsync(name, match, current =>
                SendSystemCommandAsync(expectedPlaying, () => { dispatched = true; return send(current); }, target =>
            {
                var playback = current.GetPlaybackInfo();
                var controls = playback?.Controls;
                return CanToggleSystemPlayback(target, playback?.PlaybackStatus,
                    (target ? controls?.IsPlayEnabled : controls?.IsPauseEnabled) == true,
                    controls?.IsPlayPauseToggleEnabled == true);
            }, () => current.TryTogglePlayPauseAsync().AsTask(), canDispatch), canDispatch, manager);
            return (true, ResolveSystemCommandResult(name, result.Accepted, result.Confirmed),
                result.Confirmed ? result.Observed : null);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException or TimeoutException)
        {
            // A timed-out skip may already have reached the player. Never issue it twice.
            return (true, ResolveSystemCommandResult(name, dispatched, false), null);
        }
    }

    internal static bool? ResolveSystemCommandResult(string commandName, bool accepted, bool confirmed)
    {
        if (confirmed)
            return true;

        if (!accepted)
            return null;

        // Play/Pause/Toggle background MSAA checks live icon state (alreadyInDesiredState), so fallback is idempotent.
        // Next/Previous are non-idempotent: once SMTC accepted them, never blindly dispatch a second MSAA skip click
        // (avoids double-skipping during lossless buffering or restarting a track from <1s).
        return commandName is "previous" or "next" ? false : null;
    }

    // A manually pinned standalone provider can gain a native session without becoming the catalog selection.
    internal static Task<MediaSnapshot?> ReadSnapshotAsync(Session session) =>
        SnapshotReads.RunAsync(ExecutableName, token => Task.Run(() => ReadSnapshotCoreAsync(session, token), token),
            TimeSpan.FromSeconds(3));

    private static async Task<MediaSnapshot?> ReadSnapshotCoreAsync(Session session, CancellationToken token)
    {
        var media = await MediaSessionGuard.ReadNativePropertiesAsync(session).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var playback = session.GetPlaybackInfo();
        if (media is null || playback is null) return null;
        var time = session.GetTimelineProperties();
        var duration = time is null ? 0 : MediaSessionGuard.Duration(time.StartTime, time.EndTime);
        if (NetEaseMediaProvider.NeedsTrackRecovery(session.SourceAppUserModelId,
                media.Title, media.Artist, media.AlbumTitle, duration)) return null;
        var position = time is null ? 0 : MediaSessionGuard.Position(time.Position, time.StartTime, duration);
        var controls = playback.Controls;
        return MediaSnapshot.Disconnected with
        {
            IsConnected = true, SourceId = session.SourceAppUserModelId, Title = media.Title ?? "", Artist = media.Artist ?? "",
            IsPlaying = playback.PlaybackStatus == Status.Playing, Duration = duration, Position = position,
            TimelineUpdatedAt = time?.LastUpdatedTime ?? default, PlaybackRate = MediaSessionGuard.Rate(playback.PlaybackRate),
            CanPlayPause = controls?.IsPlayPauseToggleEnabled == true || controls?.IsPlayEnabled == true || controls?.IsPauseEnabled == true,
            CanSkipPrevious = controls?.IsPreviousEnabled == true, CanSkipNext = controls?.IsNextEnabled == true,
            CanSeek = duration > 0 && controls?.IsPlaybackPositionEnabled == true
        };
    }

    internal static MediaSnapshot MergeReadback(MediaSnapshot provider, MediaSnapshot native, DateTimeOffset observedAt)
    {
        var sameTrack = string.IsNullOrWhiteSpace(native.Title) ||
            NetEaseMediaProvider.MatchesSystemRecording(native, provider);
        if (!sameTrack)
            return native with { SourceId = provider.SourceId, SourceName = provider.SourceName };
        if (native.IsPlaying == provider.IsPlaying) return provider;
        var anchor = observedAt > provider.TimelineUpdatedAt ? observedAt : provider.TimelineUpdatedAt;
        return provider with { IsPlaying = native.IsPlaying, Position = TaskbarExperiencePolicy.GetPosition(provider, anchor),
            TimelineUpdatedAt = anchor };
    }

    internal static async Task<bool> SendSystemCommandAsync(bool? expectedPlaying, Func<Task<bool>> send,
        Func<bool, bool> canToggle, Func<Task<bool>> toggle, Func<bool> canDispatch)
    {
        if (!canDispatch()) return false;
        if (await send()) return true;
        if (expectedPlaying is not { } target || !canDispatch() || !canToggle(target) || !canDispatch())
            return false;
        return await toggle();
    }

    internal static bool CanToggleSystemPlayback(bool play, Status? status, bool absoluteEnabled, bool toggleEnabled) =>
        toggleEnabled && !absoluteEnabled && (play
            ? status is Status.Opened or Status.Paused or Status.Stopped
            : status == Status.Playing);

    internal static string? GetSeekProtocolUrl(double positionSeconds) =>
        double.IsFinite(positionSeconds) && positionSeconds >= 0
            ? FormatProtocolUrl(JsonSerializer.SerializeToUtf8Bytes(new { cmd = "seek", value = positionSeconds }))
            : null;

    private static string FormatProtocolUrl(byte[] payload) => "orpheus://" + Convert.ToBase64String(payload);

    internal static bool CanSend(int playerId) => FindRunningClient(playerId) is not null;

    internal static bool CanControlBackground(int playerId) => PlayerWindowAccess.CanControl(playerId) && FindHostWindow(playerId) != 0;

    internal static Task<bool?> TrySeekAsync(double positionSeconds, int playerId, Func<bool> canDispatch,
        bool allowPlayerWindow = false) =>
        TrySendForegroundProtocolAsync(GetSeekProtocolUrl(positionSeconds),
            () => (allowPlayerWindow || NetEaseProgress.IsMainWindowForeground(playerId)) && canDispatch(),
            () => FindRunningClient(playerId));

    // Starting cloudmusic.exe for ordinary playback can initialize BetterNCM twice.
    // The caller already tried the system session. Only use the existing window now.
    internal static Task<bool?> TrySendAsync(string command, int playerId, Func<bool> canDispatch) =>
        command is "play" or "pause" or "previous" or "next"
            ? TrySendBackgroundAccessibleAsync(command, playerId, canDispatch)
            : Task.FromResult<bool?>(null);

    private static async Task<bool?> TrySendBackgroundAccessibleAsync(string command, int playerId, Func<bool> canDispatch)
    {
        if (playerId <= 0 || !canDispatch())
            return null;

        if (!await AccessibleGate.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false))
        {
            AppLogService.Current?.Warn(
                "Transport",
                $"网易云后台播控繁忙，已跳过本次命令 / NetEase background transport busy (command={command}, pid={playerId})");
            return null;
        }

        var timeout = new CancellationTokenSource(AccessibleControlTimeout);
        var token = timeout.Token;
        var cleanupRegistered = false;
        try
        {
            if (!canDispatch() || !PlayerWindowAccess.CanControl(playerId)) return null;
            var workerTask = Task.Run(() => InvokeBackgroundTransportButton(command, playerId, canDispatch, token), token);
            var waitTask = workerTask.WaitAsync(token);

            // Transfer CTS disposal and AccessibleGate release to the worker's completion continuation so a timed-out
            // caller never disposes token.WaitHandle mid-flight or allows overlapping MSAA traversals on cloudmusic.exe.
            _ = workerTask.ContinueWith(
                static (completedTask, state) =>
                {
                    _ = completedTask.Exception;
                    var cts = (CancellationTokenSource)state!;
                    try
                    {
                        cts.Dispose();
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                    finally
                    {
                        AccessibleGate.Release();
                    }
                },
                timeout,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            cleanupRegistered = true;

            return await waitTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            AppLogService.Current?.Warn(
                "Transport",
                $"网易云未开启 SMTC 且后台播控超时，建议在网易云设置中开启系统媒体控制 (SMTC) / NetEase SMTC off and background UIA/MSAA control timed out (command={command}, pid={playerId})");
            return null;
        }
        finally
        {
            if (!cleanupRegistered)
            {
                try
                {
                    timeout.Dispose();
                }
                catch (ObjectDisposedException)
                {
                }
                finally
                {
                    AccessibleGate.Release();
                }
            }
        }
    }

    private static bool? InvokeBackgroundTransportButton(string command, int playerId, Func<bool> canDispatch,
        CancellationToken token)
    {
        if (!canDispatch()) return null;
        var host = FindHostWindow(playerId);
        if (host == 0)
        {
            AppLogService.Current?.Warn(
                "Transport",
                $"网易云未开启 SMTC 且未找到主窗口，无法执行后台播控 / NetEase SMTC off and host window unavailable (command={command}, pid={playerId})");
            return null;
        }

        try
        {
            using var player = Process.GetProcessById(playerId);
            if (!player.ProcessName.Equals("cloudmusic", StringComparison.OrdinalIgnoreCase))
                return null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null;
        }

        var isVisible = NativeMethods.IsWindowVisible(host);
        var isIconic = NativeMethods.IsIconic(host);
        var renderers = NetEaseClientFavorite.Renderers(host, playerId).ToArray();
        if (renderers.Length == 0)
        {
            AppLogService.Current?.Warn(
                "Transport",
                $"网易云未开启 SMTC 且后台渲染视图不可用（可能已最小化或正在重载），建议开启网易云系统媒体控制 (SMTC) / NetEase SMTC off and no CEF renderer found (command={command}, pid={playerId}, visible={isVisible}, iconic={isIconic})");
            return null;
        }

        var iid = typeof(IAccessible).GUID;
        try
        {
            foreach (var hwnd in renderers)
            {
                for (var wakeAttempt = 0; wakeAttempt < 2; wakeAttempt++)
                {
                    token.ThrowIfCancellationRequested();
                    if (!canDispatch()) return null;
                    var acquired = new List<IAccessible>();
                    var needsColdStartRetry = false;
                    try
                    {
                        if (NetEaseClientFavorite.AccessibleObjectFromWindow(hwnd, unchecked((uint)-4), ref iid, out var document) != 0 ||
                            document is null)
                            break;
                        acquired.Add(document);

                        if (wakeAttempt == 0 && document.accChildCount <= 0)
                        {
                            NetEaseProgress.WakeEmptyDocument(hwnd, document, acquired);
                            needsColdStartRetry = true;
                            continue;
                        }

                        var anchor = NetEaseClientFavorite.Descendants(document, 18, token, acquired).Take(900)
                            .TakeWhile(_ => canDispatch())
                            .FirstOrDefault(node =>
                                IsTransportButtonRole(NetEaseClientFavorite.Role(node)) &&
                                IsTransportAnchor(node, token, acquired));
                        if (!canDispatch()) return null;
                        if (anchor?.accParent is not IAccessible transport)
                            break;
                        acquired.Add(transport);

                        var buttons = new List<IAccessible>();
                        CollectButtonsForward(transport, 2, token, acquired, buttons, canDispatch);
                        if (buttons.Count == 0)
                            break;

                        var descriptors = new (string ButtonName, string? ImageName)[buttons.Count];
                        for (var i = 0; i < buttons.Count; i++)
                        {
                            if (!canDispatch()) return null;
                            var buttonName = NetEaseClientFavorite.Name(buttons[i]);
                            var image = NetEaseClientFavorite.Descendants(buttons[i], 3, token, acquired)
                                .FirstOrDefault(node => NetEaseClientFavorite.Role(node) == ImageRole);
                            descriptors[i] = (buttonName, image is null ? null : NetEaseClientFavorite.Name(image));
                        }

                        if (!canDispatch()) return null;
                        var targetIndex = ResolveTargetButtonIndex(descriptors, command, out var alreadyInDesiredState);
                        if (alreadyInDesiredState)
                        {
                            AppLogService.Current?.Info(
                                "Transport",
                                $"网易云后台播控已处于目标状态 / NetEase background transport already in desired state (command={command}, pid={playerId})");
                            return true;
                        }

                        if (targetIndex < 0)
                            break;
                        if (!TryInvokeBackgroundAction(canDispatch, token, () => buttons[targetIndex].accDoDefaultAction(0)))
                            return null;

                        AppLogService.Current?.Info(
                            "Transport",
                            $"网易云后台无激活播控已触发 / NetEase background non-activating transport invoked (command={command}, pid={playerId}, button=\"{descriptors[targetIndex].ButtonName}\")");
                        return true;
                    }
                    finally
                    {
                        NetEaseClientFavorite.ReleaseAccessibles(acquired);
                        if (needsColdStartRetry && canDispatch())
                        {
                            WaitForColdStartRetry(token);
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException or InvalidCastException or NotImplementedException or
                                   NotSupportedException or InvalidOperationException or Win32Exception or
                                   ArgumentException or UnauthorizedAccessException)
        {
            AppLogService.Current?.Warn(
                "Transport",
                $"网易云未开启 SMTC 且后台播控访问失败 / NetEase SMTC off and background accessibility invoke failed (command={command}, pid={playerId}, error={ex.GetType().Name})");
            return null;
        }

        AppLogService.Current?.Warn(
            "Transport",
            $"网易云未开启 SMTC 且后台未定位到播控按钮（可能已最小化或非前台窗口），建议在网易云设置中开启系统媒体控制 (SMTC) / NetEase SMTC off and transport button not found in background window (command={command}, pid={playerId}, renderers={renderers.Length}, visible={isVisible}, iconic={isIconic})");
        return null;
    }

    internal static bool TryInvokeBackgroundAction(Func<bool> canDispatch, CancellationToken token, Action click)
    {
        if (!canDispatch() || token.IsCancellationRequested) return false;
        try { click(); }
        catch (COMException)
        {
            // CEF can disconnect the proxy after receiving the click. Never retry it.
        }
        return true;
    }

    private static void WaitForColdStartRetry(CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            return;
        }

        try
        {
            token.WaitHandle.WaitOne(350);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static bool IsTransportAnchor(IAccessible button, CancellationToken token, List<IAccessible> acquired)
    {
        // Some skins expose the command on the nested icon only. Limit this to
        // unnamed buttons and reuse the same COM ownership list as the outer walk.
        var name = NetEaseClientFavorite.Name(button);
        if (string.IsNullOrWhiteSpace(name))
        {
            var icon = NetEaseClientFavorite.Descendants(button, 3, token, acquired)
                .FirstOrDefault(node => NetEaseClientFavorite.Role(node) == ImageRole);
            if (icon is not null) name = NetEaseClientFavorite.Name(icon);
        }
        return ClassifyTransportButton(name) is NetEaseTransportButtonKind.Previous or NetEaseTransportButtonKind.Next;
    }

    internal static NetEaseTransportButtonKind ClassifyTransportButton(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return NetEaseTransportButtonKind.Unknown;

        var trimmed = name.Trim();
        var firstToken = trimmed.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries)[0];

        if (MatchesAny(trimmed, firstToken, "pre", "prev", "previous", "prev_song", "pre_song", "上一首", "上一曲") ||
            trimmed.Contains("上一首", StringComparison.Ordinal) ||
            trimmed.Contains("上一曲", StringComparison.Ordinal))
            return NetEaseTransportButtonKind.Previous;

        if (MatchesAny(trimmed, firstToken, "next", "next_song", "下一首", "下一曲") ||
            trimmed.Contains("下一首", StringComparison.Ordinal) ||
            trimmed.Contains("下一曲", StringComparison.Ordinal))
            return NetEaseTransportButtonKind.Next;

        if (MatchesAny(trimmed, firstToken, "playpause", "play_pause", "play/pause", "播放/暂停", "播放或暂停"))
            return NetEaseTransportButtonKind.PlayPause;

        if (MatchesAny(trimmed, firstToken, "pause", "pause_icon", "暂停", "暂停播放"))
            return NetEaseTransportButtonKind.Pause;

        if (MatchesAny(trimmed, firstToken, "play", "play_icon", "resume", "播放", "继续播放", "开始播放"))
            return NetEaseTransportButtonKind.Play;

        return NetEaseTransportButtonKind.Unknown;
    }

    internal static int ResolveTargetButtonIndex(
        IReadOnlyList<(string ButtonName, string? ImageName)> buttons,
        string command,
        out bool alreadyInDesiredState)
    {
        alreadyInDesiredState = false;
        if (buttons.Count == 0 || string.IsNullOrWhiteSpace(command))
            return -1;

        var kinds = new NetEaseTransportButtonKind[buttons.Count];
        var previousIndex = -1;
        var nextIndex = -1;
        var playIndex = -1;
        var pauseIndex = -1;
        var toggleIndex = -1;

        for (var i = 0; i < buttons.Count; i++)
        {
            var primary = ClassifyTransportButton(buttons[i].ButtonName);
            var secondary = ClassifyTransportButton(buttons[i].ImageName);
            var resolved = primary switch
            {
                NetEaseTransportButtonKind.Unknown => secondary,
                NetEaseTransportButtonKind.PlayPause when secondary is NetEaseTransportButtonKind.Play or NetEaseTransportButtonKind.Pause => secondary,
                _ => primary
            };
            kinds[i] = resolved;

            switch (resolved)
            {
                case NetEaseTransportButtonKind.Previous when previousIndex < 0:
                    previousIndex = i;
                    break;
                case NetEaseTransportButtonKind.Next when nextIndex < 0:
                    nextIndex = i;
                    break;
                case NetEaseTransportButtonKind.Play when playIndex < 0:
                    playIndex = i;
                    break;
                case NetEaseTransportButtonKind.Pause when pauseIndex < 0:
                    pauseIndex = i;
                    break;
                case NetEaseTransportButtonKind.PlayPause when toggleIndex < 0:
                    toggleIndex = i;
                    break;
            }
        }

        switch (command)
        {
            case "previous":
                return previousIndex;
            case "next":
                return nextIndex;
            case "play":
                if (playIndex >= 0) return playIndex;
                if (pauseIndex >= 0)
                {
                    alreadyInDesiredState = true;
                    return -1;
                }
                if (toggleIndex >= 0) return toggleIndex;
                return previousIndex >= 0 && nextIndex == previousIndex + 2 && kinds[previousIndex + 1] == NetEaseTransportButtonKind.Unknown
                    ? previousIndex + 1
                    : -1;
            case "pause":
                if (pauseIndex >= 0) return pauseIndex;
                if (playIndex >= 0)
                {
                    alreadyInDesiredState = true;
                    return -1;
                }
                if (toggleIndex >= 0) return toggleIndex;
                return previousIndex >= 0 && nextIndex == previousIndex + 2 && kinds[previousIndex + 1] == NetEaseTransportButtonKind.Unknown
                    ? previousIndex + 1
                    : -1;
            default:
                return -1;
        }
    }

    private static bool MatchesAny(string full, string firstToken, params string[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (string.Equals(full, candidate, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(firstToken, candidate, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static void CollectButtonsForward(
        IAccessible node,
        int depth,
        CancellationToken token,
        ICollection<IAccessible> acquired,
        ICollection<IAccessible> buttons,
        Func<bool> canDispatch)
    {
        token.ThrowIfCancellationRequested();
        if (!canDispatch()) return;
        var count = Math.Min(node.accChildCount, 64);
        if (count <= 0)
            return;

        var buffer = new object[count];
        if (AccessibleChildren(node, 0, count, buffer, out var received) < 0)
            return;

        // 先将全部返回的 IAccessible 登记到 acquired，再逐个发起跨进程 COM 调用，防止中途异常泄漏后续元素的 RCW 引用计数。
        // Register all returned IAccessible objects in acquired before invoking COM methods so a mid-loop exception never leaks remaining RCWs.
        var children = buffer.Take(received).OfType<IAccessible>().ToArray();
        foreach (var child in children)
        {
            acquired.Add(child);
        }

        foreach (var child in children)
        {
            if (!canDispatch()) return;
            if (IsTransportButtonRole(NetEaseClientFavorite.Role(child)))
            {
                buttons.Add(child);
                continue;
            }

            if (depth > 0)
                CollectButtonsForward(child, depth - 1, token, acquired, buttons, canDispatch);
        }
    }

    internal static nint FindHostWindow(int expectedPlayerId) =>
        expectedPlayerId <= 0 ? 0 : SelectHost(expectedPlayerId);

    internal static nint FindPrimaryHost() => SelectHost(null);

    internal static long HostPriority(int width, int height, bool hasBrowser)
    {
        // A minimized main host can be smaller than its mini-player. Prefer
        // the CEF tree that owns the transport controls, then usable area.
        long area = Math.Max(0, (long)width) * Math.Max(0, height);
        return (hasBrowser ? 1L << 48 : 0) + Math.Min(area, (1L << 48) - 1);
    }

    private static nint SelectHost(int? expectedPlayerId)
    {
        nint matched = 0, window = 0;
        long best = -1;
        int candidatePid = 0;
        while ((window = NativeMethods.FindWindowEx(0, window, NetEaseMediaProvider.NetEaseWindowClass, null)) != 0)
        {
            if (NativeMethods.GetWindowThreadProcessId(window, out int pid) == 0 ||
                expectedPlayerId.HasValue && pid != expectedPlayerId.Value) continue;
            if (candidatePid != 0 && candidatePid != pid) return 0;
            candidatePid = pid;
            NativeMethods.GetWindowRect(window, out var bounds);
            var browser = NativeMethods.FindWindowEx(window, 0, "CefBrowserWindow", null);
            var priority = HostPriority(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, browser != 0);
            if (priority <= best) continue;
            best = priority;
            matched = window;
        }
        return matched;
    }

    [DllImport("oleacc.dll")]
    private static extern int AccessibleChildren(IAccessible container, int start, int count,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] children, out int received);

    internal static async Task<bool?> TrySendForegroundProtocolAsync(string? url, Func<bool> canDispatch, Func<string?> findClient)
    {
        if (url is null || !canDispatch() || findClient() is not { } path)
            return null;

        Process? launcher = null;
        try
        {
            // --webcmd forwards to the single running GUI and can restore it, even with
            // CreateNoWindow. Check again immediately before launch for every command.
            if (!canDispatch())
                return null;
            launcher = Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(path)!,
                Arguments = ProtocolArgument.Replace("%1", url, StringComparison.Ordinal)
            });
            if (launcher is null)
                return false;

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await launcher.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return launcher.ExitCode == 0;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or
                                   UnauthorizedAccessException or OperationCanceledException or NotSupportedException)
        {
            return launcher is null ? null : false;
        }
        finally
        {
            launcher?.Dispose();
        }
    }

    // BetterNCM's documented installation places a local loader alongside cloudmusic.exe.
    // Do not launch a second copy for seek in this configuration. Native window controls still work.
    internal static bool HasLocalGraphicsLoader(string clientPath) =>
        Path.GetDirectoryName(clientPath) is { Length: > 0 } folder &&
        File.Exists(Path.Combine(folder, "msimg32.dll"));

    private static string? FindRunningClient(int expectedPlayerId)
    {
        try
        {
            // Several CEF subprocesses use the same executable. The host window identifies
            // the primary player, including when the window is hidden in the notification area.
            int playerId = 0;
            nint window = 0;
            while ((window = NativeMethods.FindWindowEx(0, window, NetEaseMediaProvider.NetEaseWindowClass, null)) != 0)
            {
                if (NativeMethods.GetWindowThreadProcessId(window, out int processId) == 0 ||
                    (playerId != 0 && playerId != processId))
                    return null;
                playerId = processId;
            }
            if (playerId == 0 || playerId != expectedPlayerId)
                return null;

            using var player = Process.GetProcessById(playerId);
            using var current = Process.GetCurrentProcess();
            long created = PlayerWindowAccess.CreationTime(player.Id);
            if (created == 0 || player.SessionId != current.SessionId || !PlayerWindowAccess.CanControl(player.Id) ||
                PlayerWindowAccess.Executable(player.Id) is not { } path ||
                !string.Equals(Path.GetFileName(path), ExecutableName, StringComparison.OrdinalIgnoreCase) ||
                HasLocalGraphicsLoader(path))
                return null;

            using var protocol = Registry.ClassesRoot.OpenSubKey("orpheus");
            using var handler = protocol?.OpenSubKey(@"shell\open\command");
            if (protocol?.GetValue("URL Protocol") is not string ||
                handler?.GetValue(null) is not string registration || !MatchesProtocolHandler(registration, path))
                return null;

            var version = FileVersionInfo.GetVersionInfo(path);
            return version.FileMajorPart == 3 &&
                   string.Equals(version.OriginalFilename, ExecutableName, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(version.CompanyName, "NetEase", StringComparison.OrdinalIgnoreCase) &&
                   PlayerWindowAccess.CreationTime(player.Id) == created ? path : null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or
                                   UnauthorizedAccessException or ArgumentException or SecurityException or NotSupportedException)
        {
            return null;
        }
    }

    internal static bool MatchesProtocolHandler(string registration, string path)
    {
        var quotedPath = $"\"{path}\"";
        return registration.StartsWith(quotedPath, StringComparison.OrdinalIgnoreCase) &&
            registration.AsSpan(quotedPath.Length).Trim().Equals(ProtocolArgument, StringComparison.OrdinalIgnoreCase);
    }
}
