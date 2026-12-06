using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text;
using System.Text.Json;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using Microsoft.Win32;
using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace AFMediaBar.Classes.Services;

internal static class NetEaseTransport
{
    private const string ExecutableName = "cloudmusic.exe";
    private const string ProtocolArgument = "--webcmd=\"%1\"";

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
        var sameTrack = string.IsNullOrWhiteSpace(native.Title) || (string.Equals(native.Title.Trim(), provider.Title.Trim(),
            StringComparison.OrdinalIgnoreCase) && (string.IsNullOrWhiteSpace(native.Artist) || string.IsNullOrWhiteSpace(provider.Artist) ||
            string.Equals(LyricsSearch.CleanArtist(native.Artist), LyricsSearch.CleanArtist(provider.Artist), StringComparison.OrdinalIgnoreCase)));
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

    internal static Task<bool?> TrySeekAsync(double positionSeconds, int playerId, Func<bool> canDispatch) =>
        TrySendProtocolAsync(GetSeekProtocolUrl(positionSeconds), playerId, canDispatch);

    // Null means the direct path did not dispatch anything. Once the helper starts,
    // an uncertain result must not repeat the command through SMTC.
    internal static Task<bool?> TrySendAsync(string command, int playerId) =>
        TrySendProtocolAsync(GetProtocolUrl(command), playerId);

    private static Task<bool?> TrySendProtocolAsync(string? url, int playerId, Func<bool>? canDispatch = null) =>
        TrySendForegroundProtocolAsync(url,
            () => (canDispatch?.Invoke() ?? true) && NetEaseProgress.IsMainWindowForeground(playerId),
            () => FindRunningClient(playerId));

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
