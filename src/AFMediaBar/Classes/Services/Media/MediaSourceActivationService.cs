using System.Diagnostics;
using System.Runtime.InteropServices;
using AFMediaBar.Classes.Settings;
using System.IO;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Resources;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 将媒体来源标识解析为可激活的窗口、应用或可执行文件。
/// Resolves a media source identifier to an activatable window, app, or executable.
/// </summary>
public sealed class MediaSourceActivationService
{
    private readonly MediaSourceProcessResolver _processResolver;

    /// <summary>
    /// 创建来源激活器，并复用音频来源解析规则定位候选进程。
    /// Creates the source activator and reuses audio-source resolution rules to locate candidate processes.
    /// </summary>
    public MediaSourceActivationService(MediaSourceProcessResolver processResolver)
    {
        _processResolver = processResolver;
    }

    /// <summary>
    /// 尝试恢复并前置来源进程的主窗口；找不到安全窗口时保持无操作。
    /// Attempts to restore and foreground the source process main window, becoming a no-op when no safe window is found.
    /// </summary>
    public void Activate(string sourceId) => Activate(sourceId, 0);

    internal static bool UsesAppsFolder(string sourceId) => QuickLaunchSettings.IsAppId(sourceId) &&
        (sourceId.Contains('!') || sourceId.Contains("._crx_", StringComparison.OrdinalIgnoreCase) &&
            !sourceId.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && MediaSourceKindPolicy.IsSupportedMusicSource(sourceId));

    private static bool IsLaunchable(string? path) => path is not null &&
        !path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) &&
        path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path);

    private static bool IsHelper(string name) =>
        name.Equals("KwService", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("AMPLibraryAgent", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith("_proxy", StringComparison.OrdinalIgnoreCase);

    internal static bool AvoidDuplicateLaunch(string processName) =>
        processName.Equals("vlc", StringComparison.OrdinalIgnoreCase) ||
        processName.Equals("mpv", StringComparison.OrdinalIgnoreCase) ||
        processName.StartsWith("PotPlayer", StringComparison.OrdinalIgnoreCase);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(nint window);

    internal static bool IsActivationCandidate(int style, int extendedStyle, bool hasOwner, bool hasTitle,
        bool visible, bool minimized, int width, int height)
    {
        const int toolWindow = 0x80, noActivate = 0x08000000, minimizeBox = 0x20000, thickFrame = 0x40000;
        if (hasOwner || !hasTitle || (extendedStyle & (toolWindow | noActivate)) != 0) return false;
        if (visible && minimized) return true;
        if (width < 240 || height < 140) return false;
        return visible || (style & (minimizeBox | thickFrame)) != 0;
    }

    private static nint FindPlayerWindow(Process process)
    {
        int processId = process.Id;
        nint result = 0;
        long best = 0;
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (NativeMethods.GetWindowThreadProcessId(hwnd, out var pid) == 0 || pid != processId ||
                !NativeMethods.GetWindowRect(hwnd, out var bounds)) return true;
            int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
            bool visible = NativeMethods.IsWindowVisible(hwnd), minimized = NativeMethods.IsIconic(hwnd);
            if (!IsActivationCandidate(NativeMethods.GetWindowLong(hwnd, -16), NativeMethods.GetWindowLong(hwnd, -20),
                GetWindow(hwnd, 4) != 0, GetWindowTextLengthW(hwnd) != 0, visible, minimized, width, height))
                return true;
            var score = (visible ? 1L << 40 : 0) + (long)width * height;
            if (score > best) { best = score; result = hwnd; }
            return true;
        }, 0);
        return result != 0 && !process.HasExited && BackgroundPlayerWindow.Owns(result, processId) ? result : 0;
    }

    private static void Show(nint window)
    {
        if (NativeMethods.IsIconic(window)) NativeMethods.ShowWindow(window, NativeMethods.SW_RESTORE);
        else if (!NativeMethods.IsWindowVisible(window)) NativeMethods.ShowWindow(window, 5);
        NativeMethods.SetForegroundWindow(window);
    }

    internal static string? CoverPlayerProcess(string? sourceId)
    {
        if (SpotifyTransport.IsDesktopSource(sourceId)) return "Spotify";
        if (string.IsNullOrEmpty(sourceId) || !NetEaseTransport.IsSource(sourceId)) return null;
        return Path.GetFileName(sourceId) == sourceId || Path.IsPathFullyQualified(sourceId) ? "cloudmusic" : null;
    }

    internal static bool IsCoverSelectionCurrent(string source, int requestedVersion, int currentVersion,
        string? selectedSource, MediaSnapshot? current) =>
        requestedVersion == currentVersion && source == selectedSource &&
        current is { IsConnected: true } && current.SourceId == source;

    // A cover shortcut may only restore the current desktop client. Never use aliases,
    // AppsFolder, the browser or a second process as a fallback for this gesture.
    internal static async Task ActivateCoverPlayerAsync(string sourceId, Func<bool> stillSelected)
    {
        if (CoverPlayerProcess(sourceId) is not { } player || !stillSelected()) return;
        var foreground = NativeMethods.GetForegroundWindow();
        try
        {
            var (window, pid) = await Task.Run(() => FindCoverPlayer(player));
            if (window == 0 || !stillSelected() || NativeMethods.GetForegroundWindow() != foreground ||
                !BackgroundPlayerWindow.Owns(window, pid)) return;

            bool minimized = NativeMethods.IsIconic(window);
            bool hidden = !NativeMethods.IsWindowVisible(window);
            bool restored = (minimized || hidden) &&
                NativeMethods.ShowWindowAsync(window, minimized ? NativeMethods.SW_RESTORE : 5);
            bool activated = NativeMethods.SetForegroundWindow(window);
            AppLogService.Current?.Info("PlayerWindow",
                $"player={player} minimized={minimized} hidden={hidden} restoreQueued={restored} foreground={activated}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            AppLogService.Current?.Warn("PlayerWindow", $"player={player} activation failed: {ex.GetType().Name}");
        }
    }

    private static (nint Window, int Pid) FindCoverPlayer(string player)
    {
        using var owner = Process.GetCurrentProcess();
        int session = owner.SessionId;
        var processes = Process.GetProcessesByName(player);
        try
        {
            (nint Window, int Pid) candidate = default;
            foreach (var process in processes)
            {
                if (process.SessionId != session) continue;
                var window = FindPlayerWindow(process);
                if (window == 0) continue;
                // Multiple browser-style helper processes are normal, multiple main windows are not.
                if (candidate.Window != 0 || !PlayerWindowAccess.CanControl(process.Id)) return default;
                candidate = (window, process.Id);
            }
            return candidate;
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    internal void Activate(string sourceId, nint knownWindow)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
        {
            return;
        }

        if (knownWindow != 0 && NativeMethods.GetWindowThreadProcessId(knownWindow, out int pid) != 0 &&
            _processResolver.ResolveProcessNames(sourceId).Any(name => PlayerWindowAccess.MatchesProcess(pid, name)))
        {
            Show(knownWindow);
            return;
        }
        if (sourceId.StartsWith(YouTubeMusicFavorite.WebSource, StringComparison.Ordinal)) return;
        if (UsesAppsFolder(sourceId) && !sourceId.Contains('!'))
        {
            _ = LaunchAsync(new QuickLaunchEntry(sourceId, sourceId, QuickLaunchTargetKind.AppUserModelId, sourceId));
            return;
        }
        using var current = Process.GetCurrentProcess();
        int session = current.SessionId;
        var executablePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var processName in _processResolver.ResolveProcessNames(sourceId))
        {
            var processes = Process.GetProcessesByName(processName);
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        if (process.SessionId != session || IsHelper(processName)) continue;
                        var handle = FindPlayerWindow(process);
                        if (handle == IntPtr.Zero)
                        {
                            if (AvoidDuplicateLaunch(processName)) continue;
                            var executablePath = PlayerWindowAccess.Executable(process.Id);
                            if (IsLaunchable(executablePath) && executablePath is not null)
                            {
                                executablePaths.Add(executablePath);
                            }

                            continue;
                        }

                        Show(handle);
                        return;
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or
                                                   System.ComponentModel.Win32Exception or
                                                   NotSupportedException)
                    {
                        Debug.WriteLine($"[MediaSourceActivationService] Process exited while activating: {ex.Message}");
                    }
                }
            }
            finally
            {
                foreach (var process in processes)
                {
                    process.Dispose();
                }
            }
        }

        try
        {
            if (UsesAppsFolder(sourceId))
            {
                using var launchedApp = Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    ArgumentList = { $"shell:AppsFolder\\{sourceId}" },
                    UseShellExecute = false
                });
                return;
            }

            var executablePath = executablePaths.FirstOrDefault(File.Exists);
            if (executablePath is not null)
            {
                using var launched = Process.Start(new ProcessStartInfo(executablePath) { UseShellExecute = true });
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Debug.WriteLine($"[MediaSourceActivationService] Activate source failed: {ex}");
        }
    }

    /// <summary>解析当前已发现来源的安全启动描述。 / Resolves a safe launch descriptor for a currently discovered source.</summary>
    public MediaSourceDescriptor Describe(string sourceId)
    {
        var displayName = MediaSourceNameFormatter.GetDisplayName(sourceId, Translations.Get("Service.MediaSource.Unknown"));
        if (string.IsNullOrWhiteSpace(sourceId))
            return new MediaSourceDescriptor(string.Empty, displayName, null, null);
        if (UsesAppsFolder(sourceId))
            return new MediaSourceDescriptor(sourceId, displayName, QuickLaunchTargetKind.AppUserModelId, sourceId);

        using var owner = Process.GetCurrentProcess();
        foreach (var processName in _processResolver.ResolveProcessNames(sourceId))
        {
            if (IsHelper(processName)) continue;
            var processes = Process.GetProcessesByName(processName);
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        if (process.SessionId != owner.SessionId) continue;
                        var path = PlayerWindowAccess.Executable(process.Id);
                        if (path is not null && IsLaunchable(path))
                            return new MediaSourceDescriptor(sourceId, displayName, QuickLaunchTargetKind.Executable, Path.GetFullPath(path));
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                    {
                        Debug.WriteLine($"[MediaSourceActivationService] Could not resolve launch path: {ex.Message}");
                    }
                }
            }
            finally
            {
                foreach (var process in processes)
                {
                    process.Dispose();
                }
            }
        }

        return new MediaSourceDescriptor(sourceId, displayName, null, null);
    }

    /// <summary>激活或启动一个经过设置归一化的快速启动项。 / Activates or starts a normalized quick-launch entry.</summary>
    public Task<QuickLaunchResult> LaunchAsync(QuickLaunchEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.SourceId) && TryActivateRunning(entry.SourceId) is { } activation)
            return Task.FromResult(activation);

        try
        {
            var target = entry.Target.Trim();
            switch (entry.Kind)
            {
                case QuickLaunchTargetKind.AppUserModelId when QuickLaunchSettings.IsAppId(target):
                {
                    using var launchedApp = Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        ArgumentList = { $"shell:AppsFolder\\{target}" },
                    UseShellExecute = false
                    });
                    return Task.FromResult(QuickLaunchResult.Success);
                }
                case QuickLaunchTargetKind.Executable
                    when QuickLaunchSettings.IsLocalFileTarget(target) && new DriveInfo(target[..3]).DriveType != DriveType.Network && File.Exists(target) && string.Equals(Path.GetExtension(target), ".exe", StringComparison.OrdinalIgnoreCase):
                case QuickLaunchTargetKind.Shortcut
                    when QuickLaunchSettings.IsLocalFileTarget(target) && new DriveInfo(target[..3]).DriveType != DriveType.Network && File.Exists(target) && string.Equals(Path.GetExtension(target), ".lnk", StringComparison.OrdinalIgnoreCase):
                {
                    using var file = Process.Start(new ProcessStartInfo(Path.GetFullPath(target)) { UseShellExecute = entry.Kind == QuickLaunchTargetKind.Shortcut });
                    return Task.FromResult(QuickLaunchResult.Success);
                }
                default:
                    return Task.FromResult(QuickLaunchResult.InvalidTarget);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or ArgumentException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"[MediaSourceActivationService] Quick launch failed: {ex}");
            return Task.FromResult(QuickLaunchResult.Failed);
        }
    }

    private QuickLaunchResult? TryActivateRunning(string sourceId)
    {
        if (sourceId.Contains("._crx_", StringComparison.OrdinalIgnoreCase)) return null;
        bool refuseDuplicate = false;
        using var owner = Process.GetCurrentProcess();
        foreach (var processName in _processResolver.ResolveProcessNames(sourceId))
        {
            var processes = Process.GetProcessesByName(processName);
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        if (IsHelper(processName) || process.SessionId != owner.SessionId) continue;
                        refuseDuplicate |= AvoidDuplicateLaunch(processName);
                        var window = FindPlayerWindow(process);
                        if (window == 0) continue;
                        Show(window);
                        return QuickLaunchResult.Success;
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                    {
                        Debug.WriteLine($"[MediaSourceActivationService] Process exited while activating: {ex.Message}");
                    }
                }
            }
            finally
            {
                foreach (var process in processes)
                {
                    process.Dispose();
                }
            }
        }
        return refuseDuplicate ? QuickLaunchResult.Failed : null;
    }

}
