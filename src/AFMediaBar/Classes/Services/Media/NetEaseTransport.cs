using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text;
using System.Text.Json;
using AFMediaBar.Classes.Interop;
using Microsoft.Win32;

namespace AFMediaBar.Classes.Services;

internal static class NetEaseTransport
{
    private const string ExecutableName = "cloudmusic.exe";
    private const string ProtocolArgument = "--webcmd=\"%1\"";

    internal static bool IsSource(string? sourceId) =>
        string.Equals(sourceId, NetEaseMediaProvider.MemoryPlayerSourceId, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Path.GetFileName(sourceId), ExecutableName, StringComparison.OrdinalIgnoreCase);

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
