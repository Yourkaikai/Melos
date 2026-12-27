using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace AFMediaBar.Classes.Services;

internal static class QQMusicTransport
{
    // The Windows QQ Music desktop client forwards these commands to its running player,
    // even when its main window is hidden. Play and pause are separate, absolute commands.
    internal static string? GetArgument(string command) => command switch
    {
        "previous" => "prev",
        "next" or "play" or "pause" => command,
        _ => null
    };

    // Null means nothing was dispatched and the caller can still use the Windows session.
    internal static async Task<bool?> TrySendAsync(string command)
    {
        if (GetArgument(command) is not { } argument)
            return null;

        return await TryLaunchAsync("/playcontrol", argument).ConfigureAwait(false);
    }

    // A non-null result means the helper started. For favorites the account readback
    // decides success, including when the helper exits late or with an error.
    internal static async Task<bool?> TryLaunchAsync(string option, string? argument,
        Func<Process, bool>? canDispatch = null, Action? onStarted = null)
    {
        Process? launcher = null;
        try
        {
            var clients = Process.GetProcessesByName("QQMusic");
            try
            {
                using var self = Process.GetCurrentProcess();
                var client = clients.Where(p => p.SessionId == self.SessionId).Take(2).ToArray();
                if (client.Length != 1 || !PlayerWindowAccess.CanControl(client[0].Id) || PlayerWindowAccess.Executable(client[0].Id) is not { } path)
                    return null;
                var created = PlayerWindowAccess.CreationTime(client[0].Id);
                if (created == 0) return null;
                var info = FileVersionInfo.GetVersionInfo(path);
                if (!string.Equals(info.OriginalFilename, "QQMusic.exe", StringComparison.OrdinalIgnoreCase) ||
                    info.CompanyName?.Contains("Tencent", StringComparison.OrdinalIgnoreCase) != true ||
                    info.FileMajorPart < QQMusicProgress.MinimumSupportedMajorVersion)
                    return null;
                var start = new ProcessStartInfo(path)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetDirectoryName(path)!
                };
                start.ArgumentList.Add(option);
                if (argument is not null) start.ArgumentList.Add(argument);
                if (canDispatch is not null && !canDispatch(client[0])) return null;
                if (PlayerWindowAccess.CreationTime(client[0].Id) != created) return null;
                launcher = Process.Start(start);
            }
            finally
            {
                foreach (var client in clients) client.Dispose();
            }

            if (launcher is null) return null;
            onStarted?.Invoke();
            // The helper exits once it has forwarded the command. Do not repeat a skip
            // if the helper times out: the running player may already have received it.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await launcher.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return launcher.ExitCode == 0;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or
                                   UnauthorizedAccessException or OperationCanceledException or NotSupportedException)
        {
            return launcher is null ? null : false;
        }
        finally { launcher?.Dispose(); }
    }
}
