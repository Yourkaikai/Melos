using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Resources;
using Microsoft.Win32;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 开机自动启动的注册表登记项：只管理当前用户的 Run 键，不申请提权，也不改动 Windows 自己的启动项审批状态。
/// The run-at-startup registration: it manages the current user's Run key only, asks for no elevation, and never touches Windows'
/// own per-entry approval state.
/// </summary>
public sealed class StartupRegistrationService
{
    /// <summary>注册表值名；固定值使重复写入始终覆盖同一条记录。 / Registry value name; a fixed name keeps repeated writes on one single entry.</summary>
    public const string ValueName = PlayerLink.ValueName;

    private const string RunKeyPath = PlayerLink.RunKey;

    private readonly InstalledApplicationProbe _installation;

    /// <summary>使用本机的安装记录。 / Uses local installation records.</summary>
    public StartupRegistrationService() : this(new InstalledApplicationProbe()) { }

    /// <summary>只识别与当前程序路径一致的安装。 / Recognizes installations matching the running copy.</summary>
    public StartupRegistrationService(InstalledApplicationProbe installation) => _installation = installation;

    internal bool IsIsolated => SettingsPersistenceService.HasIsolatedDataDirectoryOverride;
    private string? _lastFailureKey;
    internal string? LastFailure => _lastFailureKey is { } key ? Translations.Get(key) : null;
    internal (bool Enabled, bool Automatic)? FailedRequest { get; private set; }

    /// <summary>
    /// 登记或取消登记开机自动启动。
    /// Registers or unregisters run-at-startup.
    /// </summary>
    /// <param name="enabled">是否随登录启动。/ Whether the application should start with the session.</param>
    /// <returns>失败原因；成功时为 null。/ The failure reason, or null on success.</returns>
    public string? Apply(bool enabled) => Apply(enabled, automatic: false);

    internal string? Restore(bool enabled) => Apply(enabled, automatic: true);

    private string? Apply(bool enabled, bool automatic)
    {
        _lastFailureKey = ApplyCore(enabled, automatic);
        FailedRequest = LastFailure is null ? null : (enabled, automatic);
        return LastFailure;
    }

    private string? ApplyCore(bool enabled, bool automatic)
    {
        // 沙盒隔离运行期间不得改写用户本机的 HKCU 开机启动项。
        // Never mutate the user's real HKCU Run key when running inside an isolated data-dir sandbox.
        if (IsIsolated)
            return null;

        var executable = ResolveExecutablePath();
        if (executable is null)
            return "Service.Startup.ExecutablePathUnavailable";

        try
        {
            return VerifyChange(enabled, automatic, executable, () => _installation.Probe().IsInstalled,
                ReadCommand, WriteIfUnchanged);
        }
        catch (Exception exception)
        {
            ServiceFailureLog.Report("StartupRegistrationService", exception);
            return "About.Startup.Unknown";
        }
    }

    internal static string? ApplyVerified(bool enabled, bool automatic, string executable,
        Func<bool> installed, Func<string?> read, Action<string?, string?> writeIfUnchanged) =>
        VerifyChange(enabled, automatic, executable, installed, read, writeIfUnchanged) is { } key ? Translations.Get(key) : null;

    private static string? VerifyChange(bool enabled, bool automatic, string executable,
        Func<bool> installed, Func<string?> read, Action<string?, string?> writeIfUnchanged)
    {
        var existing = read();
        if (!StartupRegistrationPolicy.NeedsChange(existing, executable, enabled)) return null;

        // A preference shared with another installation cannot transfer ownership.
        if (automatic && !StartupRegistrationPolicy.CanRestore(StartupRegistrationPolicy.Classify(
            existing, executable, string.IsNullOrWhiteSpace(existing) && installed()))) return null;

        writeIfUnchanged(existing, enabled ? StartupRegistrationPolicy.BuildCommandLine(executable) : null);

        // Reopen after the writable handle has closed. A successful SetValue
        // alone does not mean the requested command survived. Never fight
        // external policy by repeatedly recreating a removed entry.
        var confirmed = read();
        if (!StartupRegistrationPolicy.NeedsChange(confirmed, executable, enabled)) return null;
        return !enabled ? "About.Startup.StillRegistered" :
            string.IsNullOrWhiteSpace(confirmed) ? "About.Startup.Missing" :
            !StartupRegistrationPolicy.Matches(confirmed, executable) ? "About.Startup.OtherCopy" :
            "About.Startup.Unknown";
    }

    private static void WriteIfUnchanged(string? expected, string? replacement)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                        ?? (replacement is not null ? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true) : null);
        if (key is null)
        {
            if (replacement is not null) throw new InvalidOperationException(Translations.Get("Service.Startup.RegistryKeyUnavailable"));
            return;
        }

        // Both manual and automatic requests must recheck ownership after
        // opening the key for writing, including when another copy appeared.
        if (!string.Equals(expected, ReadValue(key), StringComparison.Ordinal)) return;
        if (replacement is not null) key.SetValue(ValueName, replacement, RegistryValueKind.String);
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    /// <summary>
    /// 读取当前是否已登记开机自动启动。注册表不可读时返回 null，调用方据此保留设置里的意图而不谎报状态。
    /// Reads whether run-at-startup is currently registered. An unreadable registry returns null so callers can keep the stored
    /// intent instead of reporting a state they could not verify.
    /// </summary>
    public bool? IsRegistered() => ReadState() switch
    {
        StartupRegistrationState.Unknown => null,
        StartupRegistrationState.Registered => true,
        _ => false
    };

    internal bool? ReadRecoveredPreference() => StartupRegistrationPolicy.RecoveredPreference(ReadState());

    private StartupRegistrationState Classify(string? command, string executable) =>
        StartupRegistrationPolicy.Classify(command, executable,
            string.IsNullOrWhiteSpace(command) && _installation.Probe().IsInstalled);

    internal string LinkedPlayer { get; private set; } = string.Empty;

    internal StartupRegistrationState ReadState()
    {
        LinkedPlayer = string.Empty;
        if (IsIsolated)
            return StartupRegistrationState.Unknown;
        var executable = ResolveExecutablePath();
        if (executable is null)
            return StartupRegistrationState.Unknown;

        try
        {
            var command = ReadCommand();
            var state = Classify(command, executable);
            if (state == StartupRegistrationState.LinkedPlayer)
                LinkedPlayer = PlayerLink.ReadPlayer(command, executable);
            if (FailedRequest is { } requested &&
                ((requested.Automatic && !StartupRegistrationPolicy.CanRestore(state)) ||
                 !StartupRegistrationPolicy.NeedsChange(command, executable, requested.Enabled)))
            {
                FailedRequest = null;
                _lastFailureKey = null;
            }
            return state;
        }
        catch (Exception exception)
        {
            ServiceFailureLog.Report("StartupRegistrationService", exception);
            return StartupRegistrationState.Unknown;
        }
    }

    // One HKCU entry is the source of truth. Imports, resets and a second
    // copy of Melos cannot silently create, change or remove a listener.
    internal bool SelectPlayer(string id)
    {
        if (IsIsolated || ResolveExecutablePath() is not { } exe) return false;
        try
        {
            _lastFailureKey = ChangePlayer(exe, id, LinkedPlayer, System.IO.File.Exists, ReadCommand, WriteIfUnchanged);
            FailedRequest = null;
            return _lastFailureKey is null;
        }
        catch (Exception error)
        {
            ServiceFailureLog.Report(nameof(StartupRegistrationService), error);
            _lastFailureKey = "About.Startup.Unknown";
            return false;
        }
    }

    internal static string? ChangePlayer(string exe, string id, string previous, Func<string, bool> exists,
        Func<string?> read, Action<string?, string?> write)
    {
        string? command = read();
        var owner = StartupRegistrationPolicy.Classify(command, exe, installed: false);
        if (owner == StartupRegistrationState.OtherCopy || PlayerLink.ReadPlayer(command, exe) != previous)
            return "About.Startup.OtherCopy";
        if (id == previous) return null;
        if (id.Length != 0 && (!PlayerLink.Players.ContainsKey(id) || !exists(PlayerLink.ListenerFor(exe)) ||
            !string.Equals(System.IO.Path.GetFileName(exe), "AFMediaBar.exe", StringComparison.OrdinalIgnoreCase)))
            return "About.PlayerLink.Unavailable";
        string? next = id.Length == 0 ? null : PlayerLink.Command(exe, id);
        if (next?.Length > 260) return "About.PlayerLink.PathTooLong";
        write(command, next);
        return string.Equals(read(), next, StringComparison.OrdinalIgnoreCase) ? null : "About.PlayerLink.Failed";
    }

    internal static void StopPlayerListener()
    {
        if (SettingsPersistenceService.HasIsolatedDataDirectoryOverride) return;
        try
        {
            if (ResolveExecutablePath() is not { } exe || PlayerLink.ReadPlayer(ReadCommand(), exe).Length == 0)
                return;
            if (EventWaitHandle.TryOpenExisting(PlayerLink.StopEvent, out var stop))
            {
                using (stop) stop.Set();
            }
        }
        catch (Exception error) { ServiceFailureLog.Report(nameof(StartupRegistrationService), error); }
    }

    // Called only for a confirmed tray exit. Never rearm during an installer
    // handoff, logoff, isolated test, or crash.
    internal static void WaitForNextPlayerLaunch()
    {
        if (SettingsPersistenceService.HasIsolatedDataDirectoryOverride) return;
        try
        {
            if (ResolveExecutablePath() is not { } exe) return;
            string id = PlayerLink.ReadPlayer(ReadCommand(), exe);
            if (id.Length == 0) return;
            using var listener = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(PlayerLink.ListenerFor(exe))
            {
                UseShellExecute = false,
                WorkingDirectory = AppContext.BaseDirectory,
                ArgumentList = { PlayerLink.OnExitArgument, id }
            });
        }
        catch (Exception error) { ServiceFailureLog.Report(nameof(StartupRegistrationService), error); }
    }

    private static string? ReadCommand()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key is null ? null : ReadValue(key);
    }

    private static string? ReadValue(RegistryKey key) => key.GetValue(ValueName) switch
    {
        null => null,
        string command => command,
        _ => throw new InvalidOperationException(Translations.Get("About.Startup.Unknown"))
    };

    private static string? ResolveExecutablePath()
    {
        var path = Environment.ProcessPath;
        return string.IsNullOrWhiteSpace(path) ? null : path;
    }
}
