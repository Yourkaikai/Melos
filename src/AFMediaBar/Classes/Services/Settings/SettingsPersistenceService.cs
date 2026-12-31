using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Resources;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using System.Windows.Threading;

namespace AFMediaBar.Classes.Services;

internal enum SettingsRecoverySource { None, Backup, Defaults }

/// <summary>负责用户设置 JSON 的加载、恢复、原子保存和防抖。 / Owns loading, recovery, atomic saving and debouncing of user settings JSON.</summary>
public sealed class SettingsPersistenceService : IDisposable
{
    /// <summary>
    /// 当前设置文件 schema。**只在发布（release）批次里变更，开发批次不动它**：两次发布之间的中间构建共用同一个编号，
    /// 因此"这份文件是谁写的"始终只有一个含义，而不是每加一个设置就换一个数字。
    ///
    /// 程序**只读取本编号的设置文件，不迁移更早的编号**：1.2.0 起，编号不同的文件一律被隔离改名，设置回到内置默认值，
    /// 而不是被"尽力读进来"。理由是重建后的设置模型与旧模型已不是同一份东西——半对半错地读进来比回到默认值更难排查。
    /// 将来某个发布若确实要读取上一版的文件，就在那个发布里显式写迁移，并同时改掉这段注释与 `ReadEnvelope` 的相等判断。
    /// Current settings schema. It **changes only in a release batch, never in a development one**: intermediate builds between
    /// two releases share one number, so "who wrote this file" keeps exactly one meaning instead of getting a new digit every time
    /// a setting is added.
    ///
    /// The application reads a file carrying this number **only and never migrates an earlier one**: from 1.2.0 on, a file with a
    /// different number is quarantined under a new name and the built-in defaults take over, rather than being read on a best-effort
    /// basis. The rebuilt settings model is not the same object as the old one, and reading it half-right is harder to diagnose than
    /// starting from the defaults. A future release that really has to read its predecessor's file writes an explicit migration
    /// there, and changes both this comment and the equality check in `ReadEnvelope` at the same time.
    /// </summary>
    public const int CurrentSchemaVersion = 2;
    private readonly string _directoryPath;
    private readonly string _settingsPath;
    private readonly string _backupPath;
    private readonly string _userDefaultsPath;
    private readonly TimeSpan _debounce;
    private readonly object _gate = new();
    private readonly object _saveGate = new();
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };
    private Timer? _timer;
    private bool _initialized;
    private volatile bool _disposed;
    private int _retryAttempts;
    private bool _dirty;
    private long _writeGeneration;
    private bool _isFirstRun;
    private int? _loadedSchemaVersion;
    private volatile PendingSettingsEdits? _startupFallback;
    private Dispatcher? _recoveryDispatcher;
    private int _recovering;
    private bool _applyingRecovery;
    private Func<bool?>? _readStartupRegistration;

    /// <summary>可选环境变量名：指定后将设置与日志隔离写入该目录，用于沙盒验证而不影响本机正式配置。 / Optional environment variable overriding the app data root so isolated sandboxes never touch the user's real profile.</summary>
    public const string DataDirectoryEnvironmentVariable = "AFMEDIABAR_DATA_DIR";

    /// <summary>当前进程是否启用了隔离数据目录覆盖。 / Whether the current process is running with an isolated data-directory override.</summary>
    public static bool HasIsolatedDataDirectoryOverride =>
        !string.Equals(ResolveDefaultDataDirectory(), DefaultDataDirectory, StringComparison.OrdinalIgnoreCase);

    private static string DefaultDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AFMediaBar");

    /// <summary>
    /// 解析应用默认数据目录：当 <see cref="DataDirectoryEnvironmentVariable"/> 非空且路径合法时使用它，否则回退到 <c>%LOCALAPPDATA%\AFMediaBar</c>。
    /// Resolves the default app data directory, honoring <see cref="DataDirectoryEnvironmentVariable"/> when valid, or falling back to <c>%LOCALAPPDATA%\AFMediaBar</c>.
    /// </summary>
    public static string ResolveDefaultDataDirectory(string? envOverride = null)
    {
        var candidate = (envOverride ?? Environment.GetEnvironmentVariable(DataDirectoryEnvironmentVariable))?.Trim();
        // Reject ambiguous paths before both single-instance selection and persistence.
        if (candidate is not { Length: >= 4 and <= 32767 } || !char.IsAsciiLetter(candidate[0]) ||
            candidate[1] != ':' || candidate[2] is not ('\\' or '/')) return DefaultDataDirectory;
        try
        {
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            if (full.Length <= 3) return DefaultDataDirectory;
            var invalid = Path.GetInvalidFileNameChars();
            foreach (string part in full[3..].Split('\\'))
            {
                if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(invalid) >= 0)
                    return DefaultDataDirectory;
                string stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
                if (stem is "CON" or "AUX" or "NUL" or "PRN" or "CONIN$" or "CONOUT$" ||
                    stem is ['C', 'O', 'M', >= '0' and <= '9'] or ['L', 'P', 'T', >= '0' and <= '9'])
                    return DefaultDataDirectory;
            }
            return full;
        }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException)
        {
            return DefaultDataDirectory;
        }
    }

    /// <summary>创建设置存储服务；目录和防抖间隔可覆盖以便测试。 / Creates the settings store; directory and debounce can be overridden for tests.</summary>
    public SettingsPersistenceService(string? directoryPath = null, TimeSpan? debounce = null)
    {
        _directoryPath = directoryPath ?? ResolveDefaultDataDirectory();
        _settingsPath = Path.Combine(_directoryPath, "settings.json");
        _backupPath = _settingsPath + ".bak";
        _userDefaultsPath = Path.Combine(_directoryPath, "user-defaults.json");
        _debounce = debounce ?? TimeSpan.FromMilliseconds(300);
        _jsonOptions.Converters.Add(new LenientEnumConverterFactory());
    }

    public string SettingsPath => _settingsPath;

    /// <summary>
    /// 指示本次启动前是否完全不存在设置文件（即首次全新安装），用于在首次启动时展示一次性引导提示。
    /// Indicates whether no settings file existed before this launch (a true first run), used to present a one-shot welcome tip.
    /// </summary>
    public bool IsFirstRun
    {
        get
        {
            lock (_gate) return _isFirstRun;
        }
    }

    /// <summary>在 Host 启动前加载设置并订阅后续变化。 / Loads settings before Host startup and subscribes to later changes.</summary>
    public void Initialize() => Initialize(null);

    internal void Initialize(Func<bool?>? readStartupRegistration)
    {
        lock (_saveGate)
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_initialized) return;
                _initialized = true;
                _readStartupRegistration = readStartupRegistration;
                LoadCore();
                SettingsManager.SettingsChanged += OnSettingsChanged;
                if (_saveFailed) ScheduleRetryLocked();
            }
        }
        if (_saveFailed) SaveStatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>打开设置所在目录。 / Opens the settings directory.</summary>
    public void OpenSettingsFolder()
    {
        Directory.CreateDirectory(_directoryPath);
        using var launched = Process.Start(new ProcessStartInfo { FileName = "explorer.exe", UseShellExecute = true, ArgumentList = { _directoryPath } });
    }

    /// <summary>等待当前防抖写入并同步落盘（独立在 <c>_saveGate</c> 上串行化物理磁盘刷写，不阻塞 UI 线程的设置变更通知）。 / Flushes pending debounced writes synchronously under a dedicated save lock without blocking UI-thread setting updates on <c>_gate</c>.</summary>
    public void Flush()
    {
        // Only the exceptional startup-recovery path replaces live settings. Its notifications
        // may update WPF bindings, so a debounce timer must hand this work back to the UI.
        var wasPending = IsStartupReadPending;
        if (wasPending)
        {
            if (_recoveryDispatcher is { } dispatcher && !dispatcher.CheckAccess())
            {
                if (!_disposed && !dispatcher.HasShutdownStarted)
                    _ = dispatcher.InvokeAsync(Flush);
                return;
            }

            if (!TryRecoverStartupRead())
            {
                lock (_gate)
                {
                    if (IsStartupReadPending) ScheduleRetryLocked();
                }
                return;
            }
        }

        bool changed;
        lock (_saveGate)
        {
            var failedBefore = _saveFailed;
            FlushPendingWrites();
            lock (_gate)
            {
                if (_saveFailed) ScheduleRetryLocked();
                else _retryAttempts = 0;
            }
            changed = failedBefore != _saveFailed || wasPending != IsStartupReadPending;
        }
        // Observers may schedule another attempt. Never call them under a storage lock.
        if (changed) SaveStatusChanged?.Invoke(this, EventArgs.Empty);
    }

    internal bool IsStartupReadPending => _startupFallback is not null;
    internal SettingsRecoverySource RecoverySource { get; private set; }
    internal bool RecoveredStartupUnknown { get; private set; }
    internal bool ShouldApplyStartupRegistration { get; private set; }
    internal bool HasStoredUserDefaults => IsUserDefaultsReadPending || File.Exists(_userDefaultsPath);
    private byte[]? _defaultsDigest;
    internal DateTimeOffset? UserDefaultsWrittenUtc { get; private set; }
    private enum DefaultsReadState { Ready, Unavailable, Damaged }
    private DefaultsReadState _defaultsRead;
    internal bool IsUserDefaultsReadPending => _defaultsRead != DefaultsReadState.Ready;
    internal bool IsUserDefaultsDamaged => _defaultsRead == DefaultsReadState.Damaged;
    internal bool CanRestoreDefaults => !IsStartupReadPending && !IsUserDefaultsReadPending;
    internal bool SaveFailed => _saveFailed;
    internal event EventHandler? SaveStatusChanged;
    private volatile bool _saveFailed;

    private void FlushPendingWrites()
    {
        for (var pass = 0; pass < 4; pass++)
        {
            AppSettings snapshot;
            long generation;
            lock (_gate)
            {
                _timer?.Change(Timeout.Infinite, Timeout.Infinite);
                if (!_dirty)
                {
                    _saveFailed = false;
                    return;
                }

                generation = _writeGeneration;
                snapshot = SettingsManager.Current.Clone();
            }

            var saved = SaveCore(snapshot);
            lock (_gate)
            {
                if (!saved)
                {
                    _dirty = true;
                    _saveFailed = true;
                    return;
                }

                if (_writeGeneration == generation)
                {
                    _dirty = false;
                    _saveFailed = false;
                    return;
                }
            }
        }
    }

    /// <summary>
    /// 把当前设置保存为「我的默认设置」：写入独立的快照文件，并把内存里生效的默认值换成它。
    /// 设置本身不变，因此保存默认不会打断用户当前的使用状态。
    /// Saves the current settings as the user's defaults: the snapshot goes to its own file and the in-memory effective defaults are
    /// swapped to it. The settings themselves are untouched, so saving defaults never interrupts what the user is doing.
    /// </summary>
    /// <returns>写入失败的原因；成功时为 null。/ The failure reason, or null on success.</returns>
    public string? SaveCurrentAsUserDefaults()
    {
        if (IsStartupReadPending)
            return Translations.Get("Settings.Save.ReadPending");
        if (IsUserDefaultsDamaged)
            return Translations.Get("Settings.Save.DefaultsDamaged");

        var snapshot = SettingsResetPolicy.WithPersonalDataFrom(SettingsManager.Current, new AppSettings());
        var temp = Path.Combine(_directoryPath, $"user-defaults.{Guid.NewGuid():N}.tmp");
        byte[] digest;
        try
        {
            Directory.CreateDirectory(_directoryPath);
            WriteSnapshot(temp, snapshot);
            digest = DefaultsDigest(File.ReadAllText(temp));
            PrepareOwnedFile(_userDefaultsPath);
            File.Move(temp, _userDefaultsPath, overwrite: true);
        }
        catch (Exception exception)
        {
            AppLogService.Current?.Warn("Settings", $"写入我的默认设置失败 / writing user defaults failed: {exception.Message}");
            Debug.WriteLine($"[Settings] Could not write user defaults: {exception.Message}");
            try { File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"[Settings] Could not remove incomplete user defaults: {cleanup.Message}");
            }
            return exception.Message;
        }

        _defaultsDigest = digest;
        UserDefaultsWrittenUtc = ReadDefaultsTimestamp();
        SetDefaultsReadState(DefaultsReadState.Ready);
        SettingsManager.SetUserDefaults(snapshot);
        AppLogService.Current?.Info("Settings", "已保存「我的默认设置」/ user defaults saved");
        return null;
    }

    /// <summary>
    /// 尚未读取的快照不能当成没有保存过。不同版本的快照按既定规则隔离。
    /// Keep an unavailable snapshot distinct from a missing one. Quarantine incompatible schemas as before.
    /// </summary>
    public AppSettings? LoadUserDefaults() => LoadUserDefaults(null);

    // Keep only a digest of the exact text passed to the parser. Legacy JSON may contain personal data.
    private static byte[] DefaultsDigest(string json) => SHA256.HashData(MemoryMarshal.AsBytes(json.AsSpan()));

    private AppSettings? LoadUserDefaults(AppSettings? current)
    {
        UserDefaultsWrittenUtc = null;
        try
        {
            var json = File.ReadAllText(_userDefaultsPath);
            var digest = DefaultsDigest(json);
            var unchanged = digest.AsSpan().SequenceEqual(_defaultsDigest);
            var saved = current is not null && unchanged
                ? current
                : SettingsResetPolicy.WithPersonalDataFrom(ReadEnvelope(_userDefaultsPath, out _, json), new AppSettings());
            // A caller may inspect a different snapshot without adopting it.
            _defaultsDigest = current is null && SettingsManager.UserDefaults is not null && !unchanged ? null : digest;
            UserDefaultsWrittenUtc = ReadDefaultsTimestamp();
            SetDefaultsReadState(DefaultsReadState.Ready);
            return saved;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            _defaultsDigest = null;
            SetDefaultsReadState(DefaultsReadState.Ready);
            return null;
        }
        catch (UnsupportedSettingsSchemaException)
        {
            _defaultsDigest = null;
            SetDefaultsReadState(Quarantine(_userDefaultsPath, "unsupported")
                ? DefaultsReadState.Ready : DefaultsReadState.Unavailable);
            return null;
        }
        catch (JsonException)
        {
            // Keep the original in place until the user explicitly chooses to archive it.
            SetDefaultsReadState(DefaultsReadState.Damaged);
            return null;
        }
        catch (Exception exception)
        {
            SetDefaultsReadState(DefaultsReadState.Unavailable);
            Debug.WriteLine($"[Settings] Invalid user defaults: {exception.Message}");
            return null;
        }
    }

    // This is the separate defaults file, not the last queued or completed settings.json write.
    // A missing timestamp must not invalidate a successful read or replacement.
    private DateTimeOffset? ReadDefaultsTimestamp()
    {
        try
        {
            var file = new FileInfo(_userDefaultsPath);
            return file.Exists ? file.LastWriteTimeUtc : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal void RetryUserDefaultsRead()
    {
        // A locked or replaced file can keep both its timestamp and size. Recheck only on open or retry.
        var current = SettingsManager.UserDefaults;
        if (current is null && !IsUserDefaultsReadPending && !File.Exists(_userDefaultsPath)) return;
        var saved = LoadUserDefaults(current);
        if (!IsUserDefaultsReadPending && !ReferenceEquals(saved, current))
            SettingsManager.SetUserDefaults(saved);
    }

    private void SetDefaultsReadState(DefaultsReadState state)
    {
        if (_defaultsRead == state) return;
        _defaultsRead = state;
        SaveStatusChanged?.Invoke(this, EventArgs.Empty);
    }

    internal bool TryArchiveDamagedDefaults()
    {
        if (IsStartupReadPending || !IsUserDefaultsDamaged) return false;
        // The file may have finished writing, been repaired or become locked during confirmation.
        RetryUserDefaultsRead();
        if (!IsUserDefaultsDamaged) return false;
        if (!Quarantine(_userDefaultsPath, "invalid"))
        {
            RetryUserDefaultsRead();
            return false;
        }
        _defaultsDigest = null;
        SetDefaultsReadState(DefaultsReadState.Ready);
        SettingsManager.SetUserDefaults(null);
        return true;
    }

    /// <summary>删除「我的默认设置」快照，让所有重置入口回到程序内置默认。/ Deletes the user-defaults snapshot so every reset entry falls back to the built-in defaults.</summary>
    /// <returns>删除失败的原因；成功或文件本就不存在时为 null。/ The failure reason, or null on success or when no snapshot existed.</returns>
    public string? ClearUserDefaults()
    {
        if (IsStartupReadPending)
            return Translations.Get("Settings.Save.ReadPending");
        if (IsUserDefaultsReadPending)
            return Translations.Get(IsUserDefaultsDamaged ? "Settings.Save.DefaultsDamaged" : "Settings.Save.DefaultsPending");

        try
        {
            PrepareOwnedFile(_userDefaultsPath);
            File.Delete(_userDefaultsPath);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[Settings] Could not delete user defaults: {exception.Message}");
            return exception.Message;
        }

        _defaultsDigest = null;
        UserDefaultsWrittenUtc = null;
        SetDefaultsReadState(DefaultsReadState.Ready);
        SettingsManager.SetUserDefaults(null);
        return null;
    }

    public Task FlushAsync(CancellationToken cancellationToken = default)
    {
        if (_startupFallback is not null && _recoveryDispatcher is { } dispatcher)
            return dispatcher.InvokeAsync(Flush, DispatcherPriority.Normal, cancellationToken).Task;
        return Task.Run(Flush, cancellationToken);
    }

    // Setup and the local updater must not turn a retryable write failure into data loss.
    internal bool CanExitForUpdate
    {
        get
        {
            lock (_gate) return _initialized && !_disposed && !_dirty && !_saveFailed && !IsStartupReadPending;
        }
    }

    internal async Task<bool> TryFlushForUpdateAsync(CancellationToken cancellationToken = default)
    {
        if (CanExitForUpdate) return true;
        await FlushAsync(cancellationToken).ConfigureAwait(false);
        return CanExitForUpdate;
    }

    internal enum UserExitChoice { KeepOpen, Retry, ExitAnyway }

    private bool HasUnsavedEdits
    {
        get { lock (_gate) return !_disposed && _dirty && _writeGeneration > 0; }
    }

    // Only an explicit user exit takes this route. A deferred startup read without edits
    // is safe to leave alone. Always recheck after the asynchronous flush and each retry.
    internal async Task<bool> TryPrepareForUserExitAsync(Func<bool, Task<UserExitChoice>> ask)
    {
        while (HasUnsavedEdits)
        {
            await FlushAsync();
            if (!HasUnsavedEdits) break;
            var choice = await ask(IsStartupReadPending);
            if (choice != UserExitChoice.Retry)
                return choice == UserExitChoice.ExitAnyway;
        }
        return true;
    }

    internal void ConfirmRecoveredStartup(bool registered)
    {
        if (!RecoveredStartupUnknown || IsStartupReadPending) return;
        if (SettingsManager.Current.LaunchAtStartup != registered)
            SettingsManager.Current.LaunchAtStartup = registered;
        else
            // A confirmed "off" clears the pending marker even though the switch stays off.
            OnSettingsChanged(this, new SettingsChangedEventArgs(propertyName: nameof(AppSettings.LaunchAtStartup)));
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        bool startupConfirmed;
        lock (_gate)
        {
            if (_disposed || !_initialized) return;
            if (_applyingRecovery && e.ResetScope == SettingsResetScope.All) return;
            startupConfirmed = RecoveredStartupUnknown && e.PropertyName == nameof(AppSettings.LaunchAtStartup);
            if (startupConfirmed) RecoveredStartupUnknown = false;
            if (!_applyingRecovery) _startupFallback?.Observe(SettingsManager.Current, e.PropertyName);
            _dirty = true;
            _writeGeneration++;
            _retryAttempts = 0;
            ScheduleFlushLocked(_debounce);
        }
        if (startupConfirmed) SaveStatusChanged?.Invoke(this, EventArgs.Empty);
    }

    // A short lock at logon must recover even if the settings window is never opened.
    // Reuse the one-shot debounce timer and stop after 63 s on a persistent I/O error.
    // A new edit starts a fresh budget. Manual retry and the final flush stay available.
    internal static TimeSpan? RetryDelay(int attempt) =>
        attempt is >= 0 and < 6 ? TimeSpan.FromSeconds(1 << attempt) : null;

    private void ScheduleRetryLocked()
    {
        if (!_disposed && RetryDelay(_retryAttempts) is { } delay)
        {
            _retryAttempts++;
            ScheduleFlushLocked(delay);
        }
    }

    private void ScheduleFlushLocked(TimeSpan delay)
    {
        _timer ??= new Timer(static state =>
        {
            var store = (SettingsPersistenceService)state!;
            if (!store._disposed) store.Flush();
        }, this, Timeout.Infinite, Timeout.Infinite);
        _timer.Change(delay, Timeout.InfiniteTimeSpan);
    }

    private void LoadCore()
    {
        _loadedSchemaVersion = null;
        var loaded = ReadSettings(initial: true, out var unavailable, out var needsWrite);
        SettingsManager.Replace(loaded);
        if (unavailable)
        {
            // A sharing violation is not corruption. In particular, never let shutdown flush
            // a temporary fallback over the user's unread primary or only remaining backup.
            _recoveryDispatcher = Application.Current?.Dispatcher ??
                (SynchronizationContext.Current is DispatcherSynchronizationContext ? Dispatcher.CurrentDispatcher : null);
            _startupFallback = new PendingSettingsEdits(SettingsManager.Current.Clone(), _jsonOptions);
            _saveFailed = true;
            AppLogService.Current?.Warn("Settings", "设置文件暂时无法读取，保留原文件 / settings unavailable, original retained");
            return;
        }

        AppLogService.Current?.Info(
            "Settings",
            $"已加载设置 / settings loaded: schema {_loadedSchemaVersion?.ToString() ?? "none"} → {CurrentSchemaVersion}, " +
            $"file={(File.Exists(_settingsPath) ? _settingsPath : "<none>")}");
        if (needsWrite)
            _dirty = _saveFailed = !SaveCore(SettingsManager.Current);
    }

    private AppSettings ReadSettings(bool initial, out bool unavailable, out bool needsWrite)
    {
        bool fresh = initial && !File.Exists(_settingsPath) && !File.Exists(_backupPath);
        var loaded = ReadCandidate(_settingsPath, quarantine: true, out unavailable, out var startupMarker);
        needsWrite = loaded is null;
        if (loaded is null)
        {
            // Only the last remaining candidate needs archiving before normal rotation can overwrite it.
            // A temporarily unreadable primary may still be healthy. Leave its backup in place.
            loaded = ReadCandidate(_backupPath, quarantine: !unavailable, out var backupUnavailable, out _);
            unavailable |= backupUnavailable;
        }
        if (unavailable)
            return loaded is null ? new AppSettings() : SettingsResetPolicy.WithPersonalDataFrom(loaded, new AppSettings());

        _isFirstRun = fresh && loaded is null;
        if (needsWrite && !_isFirstRun)
            RecoverySource = loaded is null ? SettingsRecoverySource.Defaults : SettingsRecoverySource.Backup;
        var result = RecoverySource == SettingsRecoverySource.Backup
            ? SettingsResetPolicy.FromBackup(loaded!) : loaded ?? new AppSettings();
        if (RecoverySource != SettingsRecoverySource.None || (_isFirstRun && UpdatePackageStore.HasPendingRecord(_directoryPath)))
            result.Update = result.Update with { PendingInstallNeedsReview = true };

        // Only a real first run or a valid primary can request an automatic change to Run.
        // During recovery, follow the existing registration without writing to Windows.
        ShouldApplyStartupRegistration = RecoverySource == SettingsRecoverySource.None && startupMarker == StartupMarker.None;
        if (!ShouldApplyStartupRegistration)
        {
            bool? registered = _readStartupRegistration?.Invoke();
            RecoveredStartupUnknown = registered is null;
            result.LaunchAtStartup = registered == true;
            needsWrite |= registered.HasValue || startupMarker == StartupMarker.LegacyNull;
        }
        return result;
    }

    private enum StartupMarker { None, Pending, LegacyNull }

    private AppSettings? ReadCandidate(string path, bool quarantine, out bool unavailable, out StartupMarker startupMarker)
    {
        unavailable = false;
        startupMarker = StartupMarker.None;
        try
        {
            return ReadEnvelope(path, out startupMarker);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            unavailable = true;
            Debug.WriteLine($"[Settings] Read deferred: {e.Message}");
        }
        catch (Exception e)
        {
            Debug.WriteLine($"[Settings] Invalid file: {e.Message}");
            if (quarantine)
                unavailable = !Quarantine(path, e is UnsupportedSettingsSchemaException ? "unsupported" : "invalid");
        }
        return null;
    }

    private bool TryRecoverStartupRead()
    {
        if (Interlocked.Exchange(ref _recovering, 1) != 0)
            return false;
        try
        {
            if (_startupFallback is not { } pending)
                return true;
            var restored = ReadSettings(initial: false, out var unavailable, out var needsWrite);
            if (unavailable)
                return false;

            // Preserve only edits made against the temporary fallback. Replacing entire sections
            // here could erase a login, a lyric offset, or adjacent visual choices on the disk.
            lock (_gate)
            {
                if (_dirty)
                {
                    var edited = SettingsManager.Current.Clone();
                    var merged = pending.Apply(edited, restored);
                    MergeListEdits(pending.Fallback, edited, restored, merged);
                    restored = merged.Normalize();
                }
            }
            if (_disposed)
            {
                if ((_dirty || needsWrite) && !SaveCore(restored))
                    return false;
                _dirty = false;
            }
            else
            {
                _applyingRecovery = true;
                try { SettingsManager.Replace(restored, SettingsResetScope.All); }
                finally { _applyingRecovery = false; }
                lock (_gate) _dirty |= needsWrite;
            }
            _startupFallback = null;
            return true;
        }
        finally
        {
            Volatile.Write(ref _recovering, 0);
        }
    }

    // A temporary list can be empty or older than the saved one. Apply changes relative to the
    // list that was actually shown, without deleting or enabling items the user never edited.
    private static void MergeListEdits(AppSettings before, AppSettings after, AppSettings saved, AppSettings merged)
    {
        // The temporary fallback can omit folders on disk. Do not overwrite
        // those entries or extend consent for reading their audio tags.
        if (!before.LyricsFolders.SequenceEqual(after.LyricsFolders, StringComparer.OrdinalIgnoreCase) ||
            before.PreferEmbeddedLyrics != after.PreferEmbeddedLyrics)
        {
            merged.LyricsFolders = MergeMembers(before.LyricsFolders, after.LyricsFolders, saved.LyricsFolders,
                StringComparer.OrdinalIgnoreCase);
            merged.PreferEmbeddedLyrics = after.PreferEmbeddedLyrics &&
                !merged.LyricsFolders.Except(after.LyricsFolders, StringComparer.OrdinalIgnoreCase).Any();
        }
        // The protected token grants access to one port. Never merge its fields independently.
        if (before.SpwLyrics != after.SpwLyrics) merged.SpwLyrics = after.SpwLyrics;
        // Startup never exposes launch targets from a backup. All visible entries are new:
        // keep the saved order, then the user's final order. Normalize also deduplicates Kind+Target.
        if (after.QuickLaunch.Entries is { Count: > 0 } additions)
            merged.QuickLaunch = new QuickLaunchSettings((saved.QuickLaunch.Entries ?? []).Concat(additions)
                .DistinctBy(entry => entry.Id, StringComparer.OrdinalIgnoreCase).ToArray());

        merged.SmtcSourceFilter = merged.SmtcSourceFilter with
        {
            AllowedSourceIds = MergeMembers(before.SmtcSourceFilter.AllowedSourceIds, after.SmtcSourceFilter.AllowedSourceIds,
                saved.SmtcSourceFilter.AllowedSourceIds, StringComparer.OrdinalIgnoreCase)
        };
        if (!SettingsResetPolicy.SameTarget(before, after) && after.TaskbarTargetMonitorDeviceIds is not null)
        {
            merged.TaskbarTargetMonitorDeviceIds = MergeMembers(before.TaskbarTargetMonitorDeviceIds,
                after.TaskbarTargetMonitorDeviceIds, saved.TaskbarTargetMonitorDeviceIds, StringComparer.OrdinalIgnoreCase);
            merged.TaskbarTargetMonitorDeviceId = after.TaskbarTargetMonitorDeviceId;
        }
        merged.LyricsArtistSeparators = new ArtistSeparatorSettings(MergeMembers(before.LyricsArtistSeparators.Separators,
            after.LyricsArtistSeparators.Separators, saved.LyricsArtistSeparators.Separators, StringComparer.Ordinal));
        merged.PerformanceComponent = merged.PerformanceComponent with
        {
            Metrics = MergeMembers(before.PerformanceComponent.Metrics, after.PerformanceComponent.Metrics,
                saved.PerformanceComponent.Metrics)
        };
        merged.LyricsSource = new LyricsSourceSettings(MergePriority(before.LyricsSource.EnabledSourceIds,
            after.LyricsSource.EnabledSourceIds, saved.LyricsSource.EnabledSourceIds, LyricsSourceCatalog.DefaultOrder));
        // A choice made while the settings file was locked must not replace the
        // whole list. Discard superseded entries only for recordings we edited.
        var changedTracks = before.SongLyricsChoices.Except(after.SongLyricsChoices)
            .Select(entry => entry.Track).ToHashSet(StringComparer.Ordinal);
        merged.SongLyricsChoices = [
            .. after.SongLyricsChoices.Except(before.SongLyricsChoices),
            .. saved.SongLyricsChoices.Where(entry => !changedTracks.Contains(entry.Track))
        ];
        merged.LyricsSecondaryLine = new LyricsSecondaryLineSettings(MergePriority(before.LyricsSecondaryLine.Order,
            after.LyricsSecondaryLine.Order, saved.LyricsSecondaryLine.Order, LyricsSecondaryLinePolicy.DefaultOrder));
        // RestComponentOrder and IdleComponents are complete layout choices. In particular,
        // [] intentionally hides all idle components and must never gain an item by union.
    }

    private static T[] MergeMembers<T>(IReadOnlyList<T>? before, IReadOnlyList<T>? after, IReadOnlyList<T>? saved,
        IEqualityComparer<T>? comparer = null)
    {
        var removed = (before ?? []).Except(after ?? [], comparer);
        var added = (after ?? []).Except(before ?? [], comparer);
        return (saved ?? []).Except(removed, comparer).Union(added, comparer).ToArray();
    }

    private static IReadOnlyList<T>? MergePriority<T>(IReadOnlyList<T>? before, IReadOnlyList<T>? after,
        IReadOnlyList<T>? saved, IReadOnlyList<T> defaults)
    {
        if (after is null)
            return before is null ? saved : null;
        if (before is not null && before.SequenceEqual(after))
            return saved;
        if (after.Count == 0)
            return after; // Explicitly disable all.

        before ??= defaults;
        var members = MergeMembers(before, after, saved ?? defaults);
        // A toggle alone preserves the saved ranking. A deliberate move ranks only those
        // entries that remain enabled, keeping saved-only entries in their previous order.
        return before.Intersect(after).Concat(after.Except(before)).SequenceEqual(after)
            ? members
            : after.Intersect(members).Union(members).ToArray();
    }

    private AppSettings ReadEnvelope(string path) => ReadEnvelope(path, out _);

    private JsonObject? _defaultSections;
    private JsonObject Defaults() => _defaultSections ??= JsonSerializer.SerializeToNode(new AppSettings(), _jsonOptions)!.AsObject();

    private static void FillMissing(JsonObject current, JsonObject defaults)
    {
        foreach (var (key, value) in defaults)
        {
            if (value is null) continue;
            // Missing fields in a saved section use the record's legacy init defaults.
            if (!current.ContainsKey(key) && (key is "contentHeightDip" or "componentSpacingDip" or
                "rhythmModeEnabled" or "capsuleMotionMode" or "fullPanelEntryVisible" or "mediaFontSizePercent" ||
                key == "style" && defaults.ContainsKey("contentHeightDip"))) continue;
            if (current[key] is null) current[key] = value.DeepClone();
            else if (value is JsonObject nested && current[key] is JsonObject child)
                FillMissing(child, nested);
        }
        foreach (var key in new[] { "interludeStyle", "melodyStyle" })
        {
            if (current[key] is JsonValue item && defaults[key] != null &&
                !(item.TryGetValue<string>(out var name) && Enum.TryParse<PanelMelodyStyle>(name, true, out var style) && Enum.IsDefined(style)) &&
                !(item.TryGetValue<int>(out int number) && Enum.IsDefined((PanelMelodyStyle)number)))
                current[key] = defaults[key]!.DeepClone();
        }
    }

    private AppSettings ReadEnvelope(string path, out StartupMarker startupMarker, string? json = null)
    {
        try { return ReadEnvelopeCore(path, out startupMarker, json); }
        catch (ArgumentException error)
        {
            // Case-insensitive duplicate object keys can surface only when JsonNode materializes a child.
            throw new JsonException("Invalid or conflicting settings keys.", error);
        }
    }

    private static void FilterUnknown<T>(JsonNode? section, string name, string? field = null) where T : struct, Enum
    {
        if (section is not JsonObject parent || parent[name] is not JsonArray entries) return;
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            var item = field is null ? entries[i] : (entries[i] as JsonObject)?[field];
            if (item is JsonValue v && Enum.TryParse<T>(v.ToString(), true, out var value) && Enum.IsDefined(value)) continue;
            entries.RemoveAt(i);
        }
    }

    private AppSettings ReadEnvelopeCore(string path, out StartupMarker startupMarker, string? json)
    {
        bool legacyNull = false;
        var node = JsonNode.Parse(json ?? File.ReadAllText(path), new JsonNodeOptions { PropertyNameCaseInsensitive = true }, documentOptions: new JsonDocumentOptions
        {
            AllowDuplicateProperties = false,
            AllowTrailingCommas = _jsonOptions.AllowTrailingCommas,
            CommentHandling = _jsonOptions.ReadCommentHandling
        }) as JsonObject ?? throw new JsonException("Settings envelope must be an object.");
        {
            // Future schemas may use a different payload shape. Never label them as damaged.
            var schema = node.FirstOrDefault(item => item.Key.Equals("schemaVersion", StringComparison.OrdinalIgnoreCase)).Value;
            if (schema is not JsonValue value || !value.TryGetValue<int>(out var version))
                throw new JsonException("Settings envelope has no schema number.");
            if (version != CurrentSchemaVersion)
                throw new UnsupportedSettingsSchemaException(version);
        }
        if (node.FirstOrDefault(item => item.Key.Equals("settings", StringComparison.OrdinalIgnoreCase)).Value is JsonObject settings)
        {
            // Intermediate builds used null for recovery. A missing setting is a normal default.
            legacyNull = settings.Any(item => item.Key.Equals(nameof(AppSettings.LaunchAtStartup),
                StringComparison.OrdinalIgnoreCase) && item.Value is null);
            // Missing and explicitly null top-level sections both take their declared defaults.
            // Some section setters normalize immediately and cannot accept a null argument.
            foreach (var property in settings.Where(item => item.Value is null).Select(item => item.Key).ToArray())
                settings.Remove(property);

            // A partial value-type section would otherwise be deserialized with zeroed constructor
            // parameters. Merge only known option objects, never account data, maps or collections.
            // Older theme + backdrop records predate artwork accents. Preserve their system accent.
            if (settings["appearance"] is JsonObject appearance &&
                appearance.ContainsKey("applicationThemeMode") && appearance.ContainsKey("backdropMode") &&
                !appearance.ContainsKey("accentColorMode"))
            {
                appearance["accentColorMode"] = "System";
                if (!appearance.ContainsKey("backdropTintOpacityPercent"))
                    appearance["backdropTintOpacityPercent"] = AppearanceSettings.DefaultBackdropTintOpacityPercent;
            }
            FilterUnknown<TaskbarRestComponent>(settings["taskbarExperience"], "idleComponents");
            FilterUnknown<TaskbarRestComponent>(settings["taskbarExperience"], "restComponentOrder");
            FilterUnknown<LyricsSecondaryLineMode>(settings["lyricsSecondaryLine"], "order");
            FilterUnknown<AFMediaBar.Classes.Models.MetricKind>(settings["performanceComponent"], "metrics");
            FilterUnknown<AFMediaBar.Classes.Models.QuickLaunchTargetKind>(settings["quickLaunch"], "entries", "kind");
            FilterUnknown<TaskbarBarPosition>(settings, "monitorDocks", "position");
            foreach (var section in new[] { "interaction", "update", "spectrumComponent", "performanceComponent",
                "taskbarExperience", "trackChangeNotification", "qqMusicFavorite", "netEaseFavorite",
                "fullPanelPresentation", "desktopCard", "appearance", "taskbarSurface", "dynamicIslandSurface" })
            {
                if (settings[section] is JsonObject current && Defaults()[section] is JsonObject defaults)
                    FillMissing(current, defaults);
            }
        }
        var envelope = node.Deserialize<SettingsEnvelope>(_jsonOptions)
            ?? throw new JsonException("Settings envelope is empty.");
        // 只接受当前编号：编号不同的文件（含 1.1.1 写出的一切旧编号）既不读取也不改写，由调用方隔离后回到内置默认值。
        // Only the current number is accepted: a file carrying a different one — including everything 1.1.1 wrote — is neither read
        // nor rewritten; the caller quarantines it and the built-in defaults take over.
        if (envelope.SchemaVersion != CurrentSchemaVersion)
            throw new UnsupportedSettingsSchemaException(envelope.SchemaVersion);
        if (envelope.Settings is null)
            throw new JsonException("Settings envelope has no settings object.");
        startupMarker = legacyNull ? StartupMarker.LegacyNull :
            envelope.StartupRegistrationPending ? StartupMarker.Pending : StartupMarker.None;
        _loadedSchemaVersion = envelope.SchemaVersion;
        if ((node["settings"] as JsonObject)?["appearance"] is JsonObject saved &&
            saved["customPlayerFont"] is JsonValue font && font.TryGetValue<string>(out var name))
            envelope.Settings.RestoreSavedFont(name);
        return envelope.Settings.Normalize();
    }

    private void WriteSnapshot(string temp, AppSettings settings, bool uncheckedStartup = false)
    {
        // V1.4.3 rejects a null bool and treats a missing switch as consent.
        // Keep the read-only recovery state separate from its safe rollback value.
        var snapshot = settings.Normalize();
        if (uncheckedStartup) snapshot.LaunchAtStartup = false;
        var envelope = new SettingsEnvelope(CurrentSchemaVersion, snapshot, uncheckedStartup);
        using var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        JsonSerializer.Serialize(stream, envelope, _jsonOptions);
        stream.Flush(flushToDisk: true);
    }

    private static void PrepareOwnedFile(string path)
    {
        if (!File.Exists(path)) return;
        var flags = File.GetAttributes(path);
        if (flags.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Settings destination is a link.");
        if (flags.HasFlag(FileAttributes.ReadOnly))
            File.SetAttributes(path, flags & ~FileAttributes.ReadOnly);
    }

    private bool SaveCore(AppSettings settings)
    {
        var temp = Path.Combine(_directoryPath, $"settings.{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(_directoryPath);
            PrepareOwnedFile(_settingsPath);
            var backup = File.Exists(_settingsPath) ? ResolveBackupDestination() : null;
            if (backup is not null) PrepareOwnedFile(backup);
            WriteSnapshot(temp, settings, RecoveredStartupUnknown);

            if (backup is not null)
                File.Replace(temp, _settingsPath, backup);
            else
                File.Move(temp, _settingsPath);
            return true;
        }
        catch (Exception exception)
        {
            AppLogService.Current?.Error("Settings", "保存设置失败，内存中的设置保留 / saving settings failed, in-memory settings kept", exception);
            Debug.WriteLine($"[Settings] Save failed; keeping in-memory settings: {exception}");
            try { File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"[Settings] Could not remove incomplete save: {cleanup.Message}");
            }
            return false;
        }
    }

    private string ResolveBackupDestination()
    {
        // A writer that blocked the previous save may have left an empty or partial
        // primary. Keep the usable backup and let the same atomic replace quarantine
        // the bad file. Sharing errors propagate to SaveCore and remain retryable.
        if (!_saveFailed || !File.Exists(_backupPath)) return _backupPath;
        try
        {
            ReadEnvelope(_settingsPath);
            return _backupPath;
        }
        catch (UnsupportedSettingsSchemaException)
        {
            return QuarantinePath(_settingsPath, "unsupported");
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return QuarantinePath(_settingsPath, "invalid");
        }
    }

    private static string QuarantinePath(string path, string reason) =>
        $"{path}.{reason}-{DateTime.Now:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}";

    private bool Quarantine(string path, string reason)
    {
        try
        {
            var target = QuarantinePath(path, reason);
            File.Move(path, target);
            AppLogService.Current?.Warn("Settings", $"设置文件不可用，已隔离 / settings file quarantined ({reason}): {target}");
            return true;
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[Settings] Could not quarantine {path}: {exception.Message}");
            return false;
        }
    }

    public void Dispose()
    {
        Timer? timer;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            SettingsManager.SettingsChanged -= OnSettingsChanged;
            timer = _timer;
            _timer = null;
        }

        timer?.Dispose();
        try { Flush(); }
        finally { SaveStatusChanged = null; }
    }

    private sealed record SettingsEnvelope(int SchemaVersion, AppSettings? Settings,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool StartupRegistrationPending = false);
    private sealed class UnsupportedSettingsSchemaException(int version) : Exception($"Unsupported settings schema {version}.");

    private sealed class LenientEnumConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type type) => type.IsEnum;
        public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(LenientEnumConverter<>).MakeGenericType(type))!;
    }

    private sealed class LenientEnumConverter<TEnum> : JsonConverter<TEnum> where TEnum : struct, Enum
    {
        public override TEnum Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String && Enum.TryParse<TEnum>(reader.GetString(), true, out var parsed) && Enum.IsDefined(parsed)) return parsed;
            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var number) && Enum.IsDefined(typeof(TEnum), number)) return (TEnum)Enum.ToObject(typeof(TEnum), number);
            reader.Skip();
            return DefaultValue();
        }
        public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());

        private static TEnum DefaultValue()
        {
            object value = typeof(TEnum) == typeof(AccentColorMode) ? AppearanceSettings.Default.AccentColorMode :
                typeof(TEnum) == typeof(CapsuleMotionMode) ? TaskbarExperienceSettings.Default.CapsuleMotionMode :
                typeof(TEnum) == typeof(SpectrumStyle) ? SpectrumComponentSettings.Default.Style :
                typeof(TEnum) == typeof(TrayWheelBehavior) ? TrayWheelBehavior.AdjustVolume :
                typeof(TEnum) == typeof(LyricsSecondaryLineMode) ? LyricsSecondaryLineMode.Translation :
                typeof(TEnum) == typeof(TaskbarBarPosition) ? TaskbarBarPosition.Auto :
                typeof(TEnum) == typeof(LayoutOrientationMode) ? LayoutOrientationMode.Auto :
                typeof(TEnum) == typeof(DynamicIslandBackgroundMode) ? DynamicIslandBackgroundMode.SystemTheme :
                typeof(TEnum) == typeof(TrackChangeNotificationPosition) ? TrackChangeNotificationPosition.BottomLeft :
                typeof(TEnum) == typeof(NotificationTargetMode) ? NotificationTargetMode.Fixed :
                typeof(TEnum) == typeof(WindowMode) ? WindowMode.Taskbar :
                typeof(TEnum) == typeof(CapsuleHost) ? CapsuleHost.Taskbar :
                typeof(TEnum) == typeof(DynamicIslandEdge) ? DynamicIslandEdge.Top :
                typeof(TEnum) == typeof(LatinFontPreset) ? LatinFontPreset.SegoeUi :
                typeof(TEnum) == typeof(CjkFontPreset) ? CjkFontPreset.SystemDefault :
                typeof(TEnum) == typeof(PlayerForegroundMode) ? PlayerForegroundMode.Automatic :
                typeof(TEnum) == typeof(ApplicationThemeMode) ? ApplicationThemeMode.Automatic :
                typeof(TEnum) == typeof(ApplicationBackdropMode) ? AppearanceSettings.Default.BackdropMode :
                typeof(TEnum) == typeof(WheelAction) ? WheelAction.CurrentApplicationVolume :
                // Each click region owns its fallback. Unknown gap/spectrum options must stay inert.
                typeof(TEnum) == typeof(PlayerClickAction) ? (PlayerClickAction)(-1) :
                typeof(TEnum) == typeof(InteractionModifier) ? InteractionModifier.Shift :
                typeof(TEnum) == typeof(TrayClickAction) ? TrayClickAction.OpenAudioControl :
                typeof(TEnum) == typeof(TaskbarInformationDensity) ? TaskbarInformationDensity.Balanced :
                typeof(TEnum) == typeof(TaskbarContentLayout) ? TaskbarContentLayout.CompactInline :
                typeof(TEnum) == typeof(TaskbarMediaTextAlignment) ? TaskbarMediaTextAlignment.Left :
                typeof(TEnum) == typeof(TaskbarLengthMode) ? TaskbarLengthMode.FollowContent :
                typeof(TEnum) == typeof(PlayerSurfaceStyle) ? PlayerSurfaceStyle.Automatic :
                typeof(TEnum) == typeof(PerformanceTierPreference) ? PerformanceTierPreference.Auto :
                typeof(TEnum) == typeof(LyricsTextAlignment) ? LyricsTextAlignment.Left : default(TEnum);
            return (TEnum)value;
        }
    }
}
