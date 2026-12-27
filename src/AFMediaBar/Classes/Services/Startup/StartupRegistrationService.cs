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
    public const string ValueName = "AFMediaBar";

    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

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

    internal StartupRegistrationState ReadState()
    {
        if (IsIsolated)
            return StartupRegistrationState.Unknown;
        var executable = ResolveExecutablePath();
        if (executable is null)
            return StartupRegistrationState.Unknown;

        try
        {
            var command = ReadCommand();
            var state = Classify(command, executable);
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
