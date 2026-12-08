using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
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

    internal static async Task<bool?> TrySendSystemAsync(string? selectedSourceId, string name, bool? expectedPlaying,
        Func<Session, Task<bool>> send, Func<bool> canDispatch, Func<Session, Task> publish)
    {
        // The catalog wrapper can continue reporting Paused after the player resumed.
        var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        var matches = manager.GetSessions().Where(session => IsSource(session.SourceAppUserModelId) &&
            (selectedSourceId is null || string.Equals(session.SourceAppUserModelId, selectedSourceId,
                StringComparison.OrdinalIgnoreCase))).Take(2).ToArray();
        if (matches.Length == 0 && selectedSourceId is null)
            return null;
        if (matches is not [var match])
            return false;

        var result = await NativeMediaTransport.SendAndReadBackAsync(name, match, current =>
            SendSystemCommandAsync(expectedPlaying, () => send(current), target =>
        {
            var playback = current.GetPlaybackInfo();
            var controls = playback?.Controls;
            return CanToggleSystemPlayback(target, playback?.PlaybackStatus,
                (target ? controls?.IsPlayEnabled : controls?.IsPauseEnabled) == true,
                controls?.IsPlayPauseToggleEnabled == true);
        }, () => current.TryTogglePlayPauseAsync().AsTask(), canDispatch), canDispatch);
        if (result.Observed is { } observed && canDispatch()) await publish(observed);
        return result.Confirmed;
    }

    // A manually pinned standalone provider can gain a native session without becoming the catalog selection.
    internal static async Task<MediaSnapshot?> ReadSnapshotAsync(Session session)
    {
        var media = await session.TryGetMediaPropertiesAsync();
        var playback = session.GetPlaybackInfo();
        if (media is null || playback is null) return null;
        var time = session.GetTimelineProperties();
        var duration = Math.Max(0, (time?.EndTime - time?.StartTime)?.TotalSeconds ?? 0);
        var position = Math.Max(0, (time?.Position - time?.StartTime)?.TotalSeconds ?? 0);
        var controls = playback.Controls;
        return MediaSnapshot.Disconnected with
        {
            IsConnected = true, SourceId = session.SourceAppUserModelId, Title = media.Title ?? "", Artist = media.Artist ?? "",
            IsPlaying = playback.PlaybackStatus == Status.Playing, Duration = duration, Position = position,
            TimelineUpdatedAt = time?.LastUpdatedTime ?? default, PlaybackRate = playback.PlaybackRate is > 0 ? playback.PlaybackRate.Value : 1,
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

    internal static string? GetProtocolUrl(string command)
    {
        var protocolCommand = command switch
        {
            "play" => "resume",
            "pause" or "previous" or "next" => command,
            _ => null
        };
        if (protocolCommand is null)
            return null;

        // The Orpheus Windows protocol uses standard Base64, including padding.
        return FormatProtocolUrl(Encoding.UTF8.GetBytes($$"""{"cmd":"{{protocolCommand}}"}"""));
    }

    internal static string? GetSeekProtocolUrl(double positionSeconds) =>
        double.IsFinite(positionSeconds) && positionSeconds >= 0
            ? FormatProtocolUrl(JsonSerializer.SerializeToUtf8Bytes(new { cmd = "seek", value = positionSeconds }))
            : null;

    private static string FormatProtocolUrl(byte[] payload) => "orpheus://" + Convert.ToBase64String(payload);

    internal static bool CanSend(int playerId) => FindRunningClient(playerId) is not null;

    internal static bool CanControlBackground(int playerId) => FindHostWindow(playerId) != 0;

    internal static Task<bool?> TrySeekAsync(double positionSeconds, int playerId, Func<bool> canDispatch) =>
        TrySendProtocolAsync(GetSeekProtocolUrl(positionSeconds), playerId, canDispatch);

    // Null means the direct path did not dispatch anything. Once the helper starts,
    // an uncertain result must not repeat the command through SMTC.
    internal static async Task<bool?> TrySendAsync(string command, int playerId)
    {
        var url = GetProtocolUrl(command);
        if (url is null)
            return null;

        // Prefer non-activating MSAA transport buttons before foreground --webcmd to avoid process spawns
        // and NetEase's activeWindow({from:"webmsg"}) showWindow side effect.
        var accessibleResult = await TrySendBackgroundAccessibleAsync(command, playerId).ConfigureAwait(false);
        if (accessibleResult.HasValue)
            return accessibleResult;

        return await TrySendProtocolAsync(url, playerId).ConfigureAwait(false);
    }

    private static Task<bool?> TrySendProtocolAsync(string? url, int playerId, Func<bool>? canDispatch = null) =>
        TrySendForegroundProtocolAsync(url,
            () => (canDispatch?.Invoke() ?? true) && NetEaseProgress.IsMainWindowForeground(playerId),
            () => FindRunningClient(playerId));

    private static async Task<bool?> TrySendBackgroundAccessibleAsync(string command, int playerId)
    {
        if (playerId <= 0)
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
            var workerTask = Task.Run(() => InvokeBackgroundTransportButton(command, playerId, token), token);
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

    private static bool? InvokeBackgroundTransportButton(string command, int playerId, CancellationToken token)
    {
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
            if (!player.ProcessName.Equals("cloudmusic", StringComparison.OrdinalIgnoreCase) || player.HasExited)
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
                            needsColdStartRetry = true;
                            continue;
                        }

                        var anchor = NetEaseClientFavorite.Descendants(document, 18, token, acquired).Take(420)
                            .FirstOrDefault(node =>
                                IsTransportButtonRole(NetEaseClientFavorite.Role(node)) &&
                                ClassifyTransportButton(NetEaseClientFavorite.Name(node)) is NetEaseTransportButtonKind.Previous or NetEaseTransportButtonKind.Next);
                        if (anchor?.accParent is not IAccessible transport)
                            break;
                        acquired.Add(transport);

                        var buttons = new List<IAccessible>();
                        CollectButtonsForward(transport, 2, token, acquired, buttons);
                        if (buttons.Count == 0)
                            break;

                        var descriptors = new (string ButtonName, string? ImageName)[buttons.Count];
                        for (var i = 0; i < buttons.Count; i++)
                        {
                            var buttonName = NetEaseClientFavorite.Name(buttons[i]);
                            var image = NetEaseClientFavorite.Descendants(buttons[i], 3, token, acquired)
                                .FirstOrDefault(node => NetEaseClientFavorite.Role(node) == ImageRole);
                            descriptors[i] = (buttonName, image is null ? null : NetEaseClientFavorite.Name(image));
                        }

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

                        token.ThrowIfCancellationRequested();
                        try
                        {
                            buttons[targetIndex].accDoDefaultAction(0);
                        }
                        catch (COMException)
                        {
                            // Repainting the CEF button during dispatch can disconnect the proxy after click delivery.
                        }

                        AppLogService.Current?.Info(
                            "Transport",
                            $"网易云后台无激活播控已触发 / NetEase background non-activating transport invoked (command={command}, pid={playerId}, button=\"{descriptors[targetIndex].ButtonName}\")");
                        return true;
                    }
                    finally
                    {
                        NetEaseClientFavorite.ReleaseAccessibles(acquired);
                        if (needsColdStartRetry)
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
        catch (Exception ex) when (ex is COMException or InvalidComObjectException or NotImplementedException or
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
        ICollection<IAccessible> buttons)
    {
        token.ThrowIfCancellationRequested();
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
            if (IsTransportButtonRole(NetEaseClientFavorite.Role(child)))
            {
                buttons.Add(child);
                continue;
            }

            if (depth > 0)
                CollectButtonsForward(child, depth - 1, token, acquired, buttons);
        }
    }

    internal static nint FindHostWindow(int expectedPlayerId)
    {
        if (expectedPlayerId <= 0)
            return 0;

        nint matched = 0;
        nint window = 0;
        while ((window = NativeMethods.FindWindowEx(0, window, NetEaseMediaProvider.NetEaseWindowClass, null)) != 0)
        {
            if (NativeMethods.GetWindowThreadProcessId(window, out var processId) == 0)
                continue;
            if (processId == expectedPlayerId)
            {
                if (matched == 0)
                    matched = window;
            }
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
            if (player.SessionId != current.SessionId || player.MainModule?.FileName is not { } path ||
                !string.Equals(Path.GetFileName(path), ExecutableName, StringComparison.OrdinalIgnoreCase))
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
                   !player.HasExited ? path : null;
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
