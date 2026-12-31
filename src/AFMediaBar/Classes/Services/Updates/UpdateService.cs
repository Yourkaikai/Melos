using System.Diagnostics;
using System.Reflection;
using AFMediaBar.Classes.Abstractions;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Threading;
using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;

namespace AFMediaBar.Classes.Services.Updates;

/// <summary>
/// 协调版本检查、下载、校验和安装交接，并向设置页发布更新状态。
/// Coordinates checking, downloading, verification and installer hand-off, and publishes the state to Settings.
/// </summary>
public sealed class UpdateService : IDisposable, IMemoryPrunable
{
    private static readonly TimeSpan ScheduleTickInterval = TimeSpan.FromMinutes(5);

    private readonly UpdateManifestClient _manifestClient;
    private readonly UpdatePackageDownloader _downloader;
    private readonly UpdatePackageStore _store;
    private readonly InstalledApplicationProbe _probe;
    private readonly InstallCoordinatorMutex _installMutex;
    private readonly SettingsPersistenceService? _preferences;
    private readonly Dispatcher _dispatcher;
    private readonly object _gate = new();

    private UpdateState _state;
    private CancellationTokenSource? _operation;
    private DispatcherTimer? _scheduleTimer;
    private DispatcherTimer? _firstCheck;
    private InstalledApplicationInfo? _installInfo;
    private bool _started;
    private bool _disposed;
    private int _lastReportedPercent = -1;

    // The delegate returns immediately after creation. Its task tracks the process lifetime
    // so a deferred shutdown cannot open a second installer behind the first.
    internal Func<ProcessStartInfo, CancellationToken, Task?> StartSetup { private get; init; } = StartSetupProcess;

    /// <summary>
    /// 创建协调器并捕获 UI Dispatcher。构造函数不执行任何网络、注册表或文件访问。
    /// Creates the coordinator and captures the UI dispatcher. The constructor performs no network, registry or
    /// file access.
    /// </summary>
    /// <param name="manifestClient">清单读取器。/ Manifest reader.</param>
    /// <param name="downloader">安装包下载器。/ Installer downloader.</param>
    /// <param name="store">更新目录的所有者。/ Owner of the update directory.</param>
    /// <param name="probe">安装记录探测器。/ Installation record probe.</param>
    /// <param name="installMutex">安装协调互斥体，启动安装包前必须释放。/ Install-coordination mutex, released before starting the installer.</param>
    /// <param name="preferences">应用注入的配置存储。独立检查器没有需要保存的本地设置。 / Application preferences, absent for a standalone updater.</param>
    public UpdateService(
        UpdateManifestClient manifestClient,
        UpdatePackageDownloader downloader,
        UpdatePackageStore store,
        InstalledApplicationProbe probe,
        InstallCoordinatorMutex installMutex,
        SettingsPersistenceService? preferences = null)
    {
        _manifestClient = manifestClient;
        _downloader = downloader;
        _store = store;
        _probe = probe;
        _installMutex = installMutex;
        _preferences = preferences;
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

        var assembly = typeof(UpdateService).Assembly;
        CurrentVersion = UpdateVersionPolicy.RunningVersion(
            assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            assembly.GetName().Version);
        _state = UpdateState.Initial(CurrentVersion);
    }

    /// <summary>当前运行的版本，已按显示格式去掉尾部零。/ Running version, formatted without trailing zeros.</summary>
    public string CurrentVersion { get; }

    public bool IsPortable => !GetInstallInfo().IsInstalled;
    internal bool IsMachineWide => GetInstallInfo().IsMachineWide;

    internal bool IsIsolated => _store.IsIsolated;

    /// <summary>当前状态。/ Current state.</summary>
    public UpdateState CurrentState
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    /// <summary>状态变化（始终在 UI 线程上发布）。/ State changes, always published on the UI thread.</summary>
    public event Action<UpdateState>? UpdateStateChanged;

    /// <summary>用户请求的安装程序已启动，宿主可以退出。/ Setup has started at the user’s request and the host can shut down.</summary>
    public event EventHandler? RestartRequested;

    /// <summary>
    /// 启动排期：清理上次运行留下的残留，并在延迟后按策略检查。必须在 UI 线程上调用。
    /// Starts scheduling: leftovers from the previous run are cleaned up and a policy-driven check is queued after
    /// the initial delay. Must be called on the UI thread.
    /// </summary>
    public void Start()
    {
        UpdatePendingFileRecord? pending = null;
        UpdateState initial;
        bool reviewed = false;
        lock (_gate)
        {
            if (_started || _disposed)
            {
                return;
            }

            initial = _state;
            _started = true;

            // Settings recovery can delay Start until after a manual download has begun.
            // Under the same gate as TryBeginOperation, leave in-flight .part and newly
            // moved installers alone. A later launch can reclaim any leftovers.
            if (!IsIsolated && !_state.IsBusy && !_state.IsInstallerActive)
            {
                pending = _store.ReadPendingRecord(out var unavailable);
                if (!unavailable)
                {
                    if (pending is not null && !UpdateVersionPolicy.IsUpdateAvailable(CurrentVersion, pending.Version))
                    {
                        _store.Retire(pending);
                        pending = null;
                    }
                    if (SettingsManager.Current.Update.PendingInstallNeedsReview)
                        reviewed = _store.TryRequireManualInstall(ref pending);
                    _store.CleanupObsolete(pending?.Path);
                }
            }
        }

        if (reviewed)
            _ = ClearPendingReviewAsync();
        SettingsManager.SettingsChanged += OnSettingsChanged;
        // An isolated profile can manually read release information. Setup would modify the shared installation.
        if (IsIsolated) return;
        RefreshInstallInfo();

        var current = initial;
        if (current.Phase == UpdatePhase.Idle && pending is not null &&
            File.Exists(pending.Path) &&
            UpdateVersionPolicy.IsUpdateAvailable(CurrentVersion, pending.Version) &&
            !UpdateCheckSchedulePolicy.IsSkipped(SettingsManager.Current.Update, pending.Version))
        {
            // 上次运行已经下载并校验过：直接进入"就绪"，用户不必重新下载 70 MB。清单本身会在下一次检查时补回来，
            // 因此这里用记录里的版本与哈希构造一个最小的清单，只用于驱动"就绪"状态与安装交接。
            // The previous run already downloaded and verified this file, so it starts out ready instead of making
            // the user download 70 MB again. The full manifest returns with the next check, so the pending record's
            // version and hash build the minimal manifest that drives the ready state and the install hand-off.
            PublishState(CreateReadyState(pending), initial);
        }
        else if (!current.IsInstallerActive && current.Phase is UpdatePhase.Ready or UpdatePhase.Available or UpdatePhase.ManualOnly)
        {
            // Manual checks and downloads can finish before the profile lock clears.
            // Keep the offer, but reconcile its skip and startup behaviour with the saved choice.
            var updated = WithInstallOptions(current, pending);
            if (updated != current)
                PublishState(updated, initial);
        }

        _scheduleTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = ScheduleTickInterval
        };
        _scheduleTimer.Tick += OnScheduleTick;
        if (!_screenOff) _scheduleTimer.Start();

        // 首检延迟让媒体会话、任务栏停靠与主题先完成初始化；这段时间里的任何失败都只会写进调试输出。
        // The delay lets media sessions, taskbar docking and the theme finish initializing; any failure in the
        // meantime only reaches the debug output.
        _firstCheck = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = UpdateCheckSchedulePolicy.InitialDelay
        };
        _firstCheck.Tick += (_, _) =>
        {
            _firstCheck?.Stop();
            _ = TryAutoCheckAsync();
        };
        if (!_screenOff) _firstCheck.Start();
    }

    /// <summary>
    /// 检查版本清单。<paramref name="manual"/> 为 true 时忽略"每天一次"的间隔，也忽略"已跳过"对提示的抑制。
    /// Checks the version manifest. When <paramref name="manual"/> is true the once-a-day interval is ignored, as
    /// is the way a skipped version suppresses the offer.
    /// </summary>
    /// <param name="manual">是否由用户手动触发。/ Whether the user triggered the check.</param>
    /// <returns>检查完成时结束的任务。/ A task that completes when the check finishes.</returns>
    public async Task CheckAsync(bool manual)
    {
        if (IsIsolated && !manual) return;
        var previous = CurrentState;
        if (!TryBeginOperation(previous, UpdatePhase.Checking, out var token))
            return;

        await ReadOfferAsync(previous, manual, retryDownload: false, token).ConfigureAwait(false);
    }

    // BUG-1428 (#7, #8). A failed package may have been replaced at the same URL.
    // Keep the operation busy from the first manifest request to the verified transfer.
    private async Task ReadOfferAsync(UpdateState previous, bool manual, bool retryDownload, CancellationToken token)
    {
        UpdateManifestFetchResult fetch;
        try
        {
            fetch = await _manifestClient.FetchAsync($"Melos/{CurrentVersion}", token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (_disposed) return;
            await WriteUpdateSettingsAsync(current => current with
            {
                LastCheckUtc = DateTimeOffset.UtcNow,
                LastCheckSucceeded = fetch.Succeeded
            }).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // No new offer was accepted. Available would bypass the next refresh.
            if (retryDownload) PublishState(previous);
            return;
        }

        if (_disposed) return;
        if (!fetch.Succeeded)
        {
            PublishState(previous.IsReady ? previous : previous with
            {
                Phase = UpdatePhase.Failed,
                Manifest = null,
                IsMandatory = false,
                IsSkipped = false,
                InstallBlockedReason = null,
                ActiveSource = null,
                FailureReason = fetch.FailureReason,
                FailureDetail = fetch.FailureDetail,
                ProgressPercent = 0d
            });
            return;
        }

        var manifest = fetch.Manifest!;
        var offer = ResolveOffer(manifest, manual);
        if (token.IsCancellationRequested)
        {
            if (retryDownload) PublishState(previous);
            return;
        }

        if (!retryDownload || offer.Phase != UpdatePhase.Available ||
            !UpdateVersionPolicy.IsSameVersion(previous.Manifest!.Version, manifest.Version))
        {
            PublishState(offer);
            return;
        }

        PublishState(offer with { Phase = UpdatePhase.Downloading });
        await DownloadLoopAsync(manifest, token).ConfigureAwait(false);
    }

    /// <summary>
    /// 在 UI 线程上改写更新设置，改写函数收到的是**当前**值而不是调用方先前读到的副本。
    ///
    /// 设置写入会同步通知所有订阅者，其中包含绑定到界面的集合（`ExtraFeaturesViewModel` 的来源与快捷启动列表、
    /// `LyricsViewModel` 的来源与第二行列表）：从后台线程写会让 WPF 的 `CollectionView` 抛
    /// “该类型的 CollectionView 不支持从调度程序线程以外的线程对其 SourceCollection 进行的更改”，随后异常以
    /// `TaskScheduler.UnobservedTaskException` 的形式落到崩溃日志里。`CheckAsync` 的网络等待带 `ConfigureAwait(false)`，
    /// 它之后的代码默认跑在线程池线程上，因此回到调度器这一步 MUST 显式做在这里。
    ///
    /// 传函数而不是新值还顺带修掉一次覆盖：等待网络的那段时间里用户可能刚在设置页改过开关，
    /// 用旧副本整体写回会把那次修改悄悄抹掉。
    /// Rewrites the update settings on the UI thread, and the mutation receives the **current** value rather than the copy the
    /// caller read earlier.
    ///
    /// A settings write notifies every subscriber synchronously, including collections bound to the interface (the source and
    /// quick-launch lists of `ExtraFeaturesViewModel`, the source and second-line lists of `LyricsViewModel`): writing from a
    /// background thread makes WPF's `CollectionView` throw "this type of CollectionView does not support changes to its
    /// SourceCollection from a thread different from the Dispatcher thread", and the exception then reaches the crash log as a
    /// `TaskScheduler.UnobservedTaskException`. The network wait in `CheckAsync` carries `ConfigureAwait(false)`, so the code after
    /// it runs on a thread-pool thread by default, which is why the return to the dispatcher has to be explicit and has to happen
    /// here.
    ///
    /// Taking a mutation instead of a new value also removes an overwrite: during that network wait the user may have changed a
    /// toggle on the settings page, and writing the earlier copy back would silently discard the change.
    /// </summary>
    /// <param name="mutate">按当前值算出新值的函数。/ Function computing the new value from the current one.</param>
    private async Task WriteUpdateSettingsAsync(Func<UpdateSettings, UpdateSettings> mutate)
    {
        void Apply() => SettingsManager.Current.Update = mutate(SettingsManager.Current.Update);

        // 关闭中的调度器必须先挡住：此时 Invoke 会直接抛，而这次写入已经没有意义。
        // A shutting-down dispatcher is filtered first: Invoke would throw outright and the write no longer matters.
        if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
            return;

        if (_dispatcher.CheckAccess())
        {
            Apply();
            return;
        }

        // 后台检查与下载要等写入完成才读取新设置，等待期间释放工作线程。
        // Check and download await the UI write before reading settings again, without blocking a worker.
        try
        {
            await _dispatcher.InvokeAsync(Apply, DispatcherPriority.Normal).Task.ConfigureAwait(false);
        }
        catch (TaskCanceledException)
        {
            // Dispatcher shutdown raced between the HasShutdownStarted check and Invoke.
        }
    }

    /// <summary>
    /// 开始下载。已有可用副本时直接复用，只有时间戳变了才重新校验；每个来源失败后自动尝试下一个。
    /// Starts downloading. A usable local copy is reused directly and only a changed timestamp forces
    /// re-verification; a failed source moves on to the next one.
    /// </summary>
    public void StartDownload()
    {
        var state = CurrentState;
        if (IsIsolated || state.Phase is not (UpdatePhase.Available or UpdatePhase.Failed) ||
            state.Manifest is not { HasInstallablePackage: true } manifest ||
            !TryBeginOperation(state, UpdatePhase.Downloading, out var token))
            return;

        _ = Task.Run(() => state.Phase == UpdatePhase.Failed
            ? ReadOfferAsync(state, manual: true, retryDownload: true, token)
            : DownloadLoopAsync(manifest, token));
    }

    /// <summary>取消正在进行的下载或校验；已完成的下载不受影响。/ Cancels an in-flight download or verification; a finished download is unaffected.</summary>
    public void CancelDownload()
    {
        lock (_gate)
        {
            if (_state.Phase is UpdatePhase.Downloading or UpdatePhase.Verifying)
                _operation?.Cancel();
        }
    }

    /// <summary>跳过清单中的当前版本；必须更新时不做任何事。/ Skips the version offered by the manifest, doing nothing for a required update.</summary>
    public void SkipCurrentVersion()
    {
        var state = CurrentState;
        if (!UpdatePresentationPolicy.CanSkipVersion(state) || state.AvailableVersion is not { } version)
        {
            return;
        }

        _ = WriteUpdateSettingsAsync(current => current with { SkippedVersion = version });
        PublishState(state with { Phase = UpdatePhase.Skipped, IsSkipped = true });
    }

    /// <summary>Start verified Setup before asking the host to close. On failure the running app can retry.</summary>
    public void RequestInstallAndExit() => TryRequestInstallAndExit();

    internal bool TryRequestInstallAndExit(bool chooseDirectory = false)
    {
        var ready = CurrentState;
        if (IsIsolated || !ready.IsReady || ready.IsInstallPaused || !TryBeginOperation(ready, UpdatePhase.Verifying, out var token))
            return false;
        _ = Task.Run(() => LaunchVerifiedInstallerAsync(ready, automatic: false, token, chooseDirectory));
        return true;
    }

    /// <summary>
    /// 打开人工下载页；加速入口不可用时退回 GitHub 直连。
    /// Opens the manual download page, falling back to the plain GitHub page when no accelerator is available.
    /// </summary>
    /// <param name="useAccelerator">是否优先使用加速站点。/ Whether to prefer an accelerator.</param>
    /// <returns>是否成功启动了浏览器。/ Whether a browser was started.</returns>
    public bool OpenManualDownloadPage(bool useAccelerator)
    {
        // The official download page offers both the domestic share and GitHub.
        if (!useAccelerator)
            return TryOpenUrl("https://yourkaikai.github.io/Melos/#download");

        var manifest = CurrentState.Manifest;
        var page = manifest?.ReleasePageUrl ?? "https://github.com/Yourkaikai/Melos/releases/latest";
        var accelerated = GitHubAcceleratorPolicy.Expand(page, manifest?.Accelerators);
        return TryOpenUrl(accelerated.Count > 0 ? accelerated[0] : page);
    }

    /// <summary>Before starting the host, try Setup once. If the user cancels Setup it remains manually retryable.</summary>
    public Task<bool> TryLaunchPendingInstallOnStartupAsync()
    {
        if (IsIsolated || _preferences?.IsStartupReadPending == true || SettingsManager.Current.Update.PendingInstallNeedsReview)
            return Task.FromResult(false);

        var record = _store.ReadPendingRecord();
        if (record is null)
            return Task.FromResult(false);

        if (!UpdateVersionPolicy.IsUpdateAvailable(CurrentVersion, record.Version))
        {
            _store.Retire(record);
            return Task.FromResult(false);
        }

        RefreshInstallInfo();
        var previous = CurrentState;
        var ready = CreateReadyState(record);
        if (!ready.CanInstallOnStartup || _probe.HasOtherInstanceInCurrentInstallation())
            return Task.FromResult(false);

        return TryBeginOperation(previous, UpdatePhase.Verifying, out var token)
            ? Task.Run(() => LaunchVerifiedInstallerAsync(ready, automatic: true, token))
            : Task.FromResult(false);
    }

    private async Task<bool> LaunchVerifiedInstallerAsync(UpdateState ready, bool automatic, CancellationToken token, bool chooseDirectory = false)
    {
        var installation = RefreshInstallInfo();
        var blocked = UpdateInstallPlanPolicy.GetBlockedReason(installation);
        ready = ready with { InstallBlockedReason = blocked, FailureReason = null, InstallFailureKey = null };
        if (automatic && !installation.IsInstalled)
        {
            PublishState(ready);
            return false;
        }

        var record = _store.ReadPendingRecord(out var unavailable);
        if (unavailable)
        {
            PublishInstallFailure(ready, "Update.Reason.InstallerInUse");
            return false;
        }

        var asset = ready.Manifest!.Packages[0];
        if (record is null || !UpdateVersionPolicy.IsSameVersion(record.Version, ready.Manifest.Version) ||
            !string.Equals(record.Sha256, asset.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            PublishPackageFailure(ready, "Update.Reason.PendingRecordMissing");
            return false;
        }

        if (automatic)
        {
            ready = WithInstallOptions(ready, record);
            if (!ready.CanInstallOnStartup)
            {
                PublishState(ready);
                return false;
            }
        }

        Task? setupExit = null;
        var heldMutex = _installMutex.IsHeld;
        try
        {
            // Deny writes and replacement until CreateProcess has opened this verified executable.
            using var guard = InstallerPathGuard.PinParents(record.Path);
            using var package = new FileStream(record.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var hash = await SHA256.HashDataAsync(package, token).ConfigureAwait(false);
            if (string.Equals(Convert.ToHexString(hash), asset.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                if (_preferences != null && !await _preferences.TryFlushForUpdateAsync(token).ConfigureAwait(false))
                {
                    PublishInstallFailure(ready, "Update.Reason.SettingsNotSaved");
                    return false;
                }
                try { setupExit = StartInstaller(record, installation, ready, automatic, token, chooseDirectory); }
                catch (OperationCanceledException)
                {
                    if (heldMutex && !_installMutex.IsHeld) _installMutex.Acquire();
                    throw;
                }
                if (setupExit is null)
                {
                    if (heldMutex) _installMutex.Acquire();
                    return false;
                }
            }
        }
        catch (OperationCanceledException)
        {
            PublishState(ready);
            return false;
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
        {
            // A Windows sharing or lock violation is retryable using the same verified download.
            PublishInstallFailure(ready, "Update.Reason.InstallerInUse");
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ServiceFailureLog.Report("UpdateService", ex);
            if (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                if (!record.InstallAttempted)
                    _store.ClearPendingRecord();
                PublishPackageFailure(ready, "Update.Reason.VerifyUnreadable");
            }
            else
            {
                PublishInstallFailure(ready, "Update.Reason.VerifyUnreadable");
            }
            return false;
        }

        if (setupExit is null)
        {
            _store.DiscardInvalidInstaller(record.Path);
            PublishPackageFailure(ready, "Update.Reason.VerifyHashMismatch");
            return false;
        }

        // The user can still edit settings during process creation. Setup waits for our PID
        // before replacing files. Flush those edits off-thread, then check and signal shutdown
        // in one dispatcher turn. During startup the host UI has not been created yet.
        try
        {
            if (_preferences is null || await _preferences.TryFlushForUpdateAsync(token).ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();
                if (automatic) return true;
                if (await _dispatcher.InvokeAsync(() =>
                {
                    if (_disposed || _dispatcher.HasShutdownStarted || _preferences?.CanExitForUpdate == false)
                        return false;
                    RestartRequested?.Invoke(this, EventArgs.Empty);
                    return true;
                }, DispatcherPriority.Normal, token).Task.ConfigureAwait(false))
                    return true;
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        // Keep the running app usable, with ordinary guarded tray exit. Never replay a
        // failed restart automatically when saving recovers, even if Setup is still open.
        PublishState(ready with { InstallMode = UpdateInstallMode.WaitingForInstallerExit });
        _ = RestoreAfterSetupAsync(setupExit, ready, heldMutex, token);
        return false;
    }

    // Keep the key for an open card or About page when the UI language changes after a failure.
    private void PublishInstallFailure(UpdateState ready, string key) =>
        PublishState(ready with { FailureReason = Translations.Get(key), InstallFailureKey = key });

    private void PublishPackageFailure(UpdateState ready, string key) =>
        PublishState(ready with
        {
            Phase = UpdatePhase.Failed,
            Manifest = string.IsNullOrWhiteSpace(ready.Manifest!.Packages[0].Url) ? null : ready.Manifest,
            ProgressPercent = 0,
            FailureDetail = new UpdateFailure(key)
        });

    private Task? StartInstaller(UpdatePendingFileRecord record, InstalledApplicationInfo installation,
        UpdateState ready, bool automatic, CancellationToken token, bool chooseDirectory)
    {
        try
        {
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                PublishState(ready with { InstallMode = UpdateInstallMode.Launching });
            }
            // Setup can still be cancelled after its bootstrapper starts (including at UAC).
            _store.WritePendingRecord(record with { InstallAttempted = true });
            ready = ready with { InstallMode = UpdateInstallMode.Manual };
            var arguments = UpdateInstallPlanPolicy.BuildArguments(installation, _store.ResolveLogPath(record.Version), Environment.ProcessId, automatic, chooseDirectory);
            var command = new ProcessStartInfo(record.Path, arguments)
            {
                UseShellExecute = false,
                WorkingDirectory = _store.DirectoryPath
            };
            token.ThrowIfCancellationRequested();
            if (_preferences?.CanExitForUpdate == false)
            {
                PublishInstallFailure(ready, "Update.Reason.SettingsNotSaved");
                return null;
            }
            _installMutex.Release();
            if (StartSetup(command, token) is { } exit)
                return exit;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            ServiceFailureLog.Report("UpdateService", exception);
        }

        PublishInstallFailure(ready, "Update.Reason.InstallerStartFailed");
        return null;
    }

    private static Task? StartSetupProcess(ProcessStartInfo command, CancellationToken token)
    {
        // Let Inno elevate its own child so runasoriginaluser still refers to the desktop user.
        // Keep the verified package open until that child enters InitializeSetup.
        var machine = command.Arguments.Contains(" /ALLUSERS ", StringComparison.Ordinal);
        var id = Guid.NewGuid().ToString("N");
        using var ready = machine ? new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\MelosSetup-" + id) : null;
        if (machine) command.Arguments += " /MELOSREADY=" + id;
        var process = Process.Start(command);
        if (process is null) return null;
        if (ready != null)
        {
            try
            {
                var started = Stopwatch.GetTimestamp();
                while (!ready.WaitOne(100))
                {
                    token.ThrowIfCancellationRequested();
                    if (!process.HasExited && Stopwatch.GetElapsedTime(started) < TimeSpan.FromMinutes(2)) continue;
                    process.Dispose();
                    return null;
                }
            }
            catch { process.Dispose(); throw; }
        }
        return ObserveExitAsync(process, token);

        static async Task ObserveExitAsync(Process process, CancellationToken token)
        {
            using (process)
            {
                try { await process.WaitForExitAsync(token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            }
        }
    }

    private async Task RestoreAfterSetupAsync(Task setupExit, UpdateState ready, bool heldMutex, CancellationToken token)
    {
        await setupExit.ConfigureAwait(false);
        if (token.IsCancellationRequested) return;
        if (heldMutex) _installMutex.Acquire();
        ready = ready with { InstallMode = UpdateInstallMode.Manual };
        if (_preferences?.CanExitForUpdate == false)
            PublishInstallFailure(ready, "Update.Reason.SettingsNotSaved");
        else
            PublishState(ready);
    }

    public void Dispose()
    {
        CancellationTokenSource? operation;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            operation = _operation;
            _operation = null;
        }

        if (operation is not null)
        {
            try
            {
                operation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            finally
            {
                operation.Dispose();
            }
        }

        SettingsManager.SettingsChanged -= OnSettingsChanged;
        _firstCheck?.Stop();
        _firstCheck = null;
        _scheduleTimer?.Stop();
        _scheduleTimer = null;
    }

    public string PruneParticipantName => nameof(UpdateService);
    private bool _screenOff;

    public void Prune(MemoryPruneLevel level)
    {
        var off = level >= MemoryPruneLevel.DisplayOff;
        if (_screenOff == off || _disposed) return;
        _screenOff = off;
        if (off)
        {
            _firstCheck?.Stop();
            _scheduleTimer?.Stop();
        }
        else if (_scheduleTimer is not null)
        {
            _scheduleTimer.Start();
            // Respect the normal startup grace period after a wake.
            _firstCheck?.Start();
        }
    }

    private async Task TryAutoCheckAsync()
    {
        if (_screenOff || _disposed || UpdateManifestClient.ResolveEndpoints().Count == 0 ||
            !UpdateCheckSchedulePolicy.ShouldCheck(SettingsManager.Current.Update, DateTimeOffset.UtcNow))
        {
            return;
        }

        await CheckAsync(manual: false).ConfigureAwait(false);
    }

    private void OnScheduleTick(object? sender, EventArgs e)
    {
        RefreshInstallDeferral();
        _ = TryAutoCheckAsync();
    }

    private void RefreshInstallDeferral()
    {
        // Keep an open About page current without reading the package or starting Setup.
        lock (_gate)
        {
            if (!_state.IsAutomaticInstall) return;
            var deferred = UpdateCardSnoozePolicy.ResolveDeferral(SettingsManager.Current.Update, _state.AvailableVersion, DateTimeOffset.UtcNow);
            if (_state.DeferredInstall != deferred)
                PublishState(_state with { DeferredInstall = deferred });
        }
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (_disposed || e.PropertyName is not (null or nameof(AppSettings.Update)))
        {
            return;
        }

        RefreshInstallDeferral();
        var state = CurrentState;

        // 取消"跳过此版本"后，可用版本要重新出现，否则那一页会一直显示"已跳过"。
        // Clearing the skipped version must bring the offer back, otherwise the page keeps saying "skipped" forever.
        if (state.Phase == UpdatePhase.Skipped &&
            !UpdateCheckSchedulePolicy.IsSkipped(SettingsManager.Current.Update, state.AvailableVersion))
        {
            PublishState(state with { Phase = OfferPhase(state.Manifest), IsSkipped = false });
        }
    }

    private UpdatePhase OfferPhase(UpdateManifest? manifest) =>
        !IsIsolated && manifest?.HasInstallablePackage == true ? UpdatePhase.Available : UpdatePhase.ManualOnly;

    private UpdateState ResolveOffer(UpdateManifest manifest, bool manual)
    {
        var settings = SettingsManager.Current.Update;
        if (!UpdateVersionPolicy.IsUpdateAvailable(CurrentVersion, manifest.Version))
        {
            return CurrentState with
            {
                Phase = UpdatePhase.UpToDate,
                Manifest = manifest,
                ProgressPercent = 0d,
                FailureReason = null,
                ActiveSource = null,
                IsMandatory = false,
                IsSkipped = false,
                InstallBlockedReason = null
            };
        }

        var skipped = UpdateCheckSchedulePolicy.IsSkipped(settings, manifest.Version);
        var state = CurrentState with
        {
            Manifest = manifest,
            ProgressPercent = 0d,
            FailureReason = null,
            ActiveSource = null,
            IsMandatory = UpdateVersionPolicy.IsMandatory(CurrentVersion, manifest),
            IsSkipped = skipped,
            // 提前显示安装方式。便携版下载完成后，用户可以打开安装向导。
            // Show the installation options before downloading. Portable users can then open the setup wizard.
            InstallBlockedReason = IsIsolated ? null : ResolveBlockedReason()
        };

        if (OfferPhase(manifest) == UpdatePhase.ManualOnly)
        {
            // A check without an in-app install path can still lead to the official download page.
            return state with { Phase = UpdatePhase.ManualOnly };
        }

        if (skipped && !manual)
        {
            return state with { Phase = UpdatePhase.Skipped };
        }

        // 复用已下载的安装包；需要下载时，由用户在关于页发起。
        // Restore a cached package when available. The user starts a new download from About.
        var pending = _store.ReadPendingRecord();
        if (pending is not null && UpdateVersionPolicy.IsSameVersion(pending.Version, manifest.Version) && _store.Evaluate(manifest.Packages[0]) == UpdatePendingFileAction.Reuse)
        {
            return WithInstallOptions(state with { Phase = UpdatePhase.Ready, ProgressPercent = 100d }, pending);
        }
        return state with { Phase = UpdatePhase.Available };
    }

    private bool TryBeginOperation(UpdateState previous, UpdatePhase phase, out CancellationToken token)
    {
        lock (_gate)
        {
            token = default;
            if (_disposed || _state.IsInstallerActive || _state.IsBusy || !ReferenceEquals(previous, _state))
                return false;

            _operation?.Dispose();
            _operation = new CancellationTokenSource();
            token = _operation.Token;
            _lastReportedPercent = -1;
            PublishState(previous with { Phase = phase, ProgressPercent = 0, FailureReason = null, InstallFailureKey = null, ActiveSource = null });
            return true;
        }
    }

    private async Task DownloadLoopAsync(UpdateManifest manifest, CancellationToken token)
    {
        var asset = manifest.Packages[0];
        var progress = new DownloadProgress(this);
        var pending = _store.ReadPendingRecord(out var unavailable);
        UpdateDownloadOutcome? outcome = null;
        if (pending is not null && UpdateVersionPolicy.IsSameVersion(pending.Version, manifest.Version))
        {
            switch (_store.Evaluate(asset))
            {
                case UpdatePendingFileAction.Reuse:
                    outcome = UpdateDownloadOutcome.Success(pending, null);
                    break;
                case UpdatePendingFileAction.VerifyAgain:
                    SetPhase(UpdatePhase.Verifying, 0d, null);
                    outcome = await _downloader.VerifyAsync(pending.Path, asset, manifest.Version, progress, token).ConfigureAwait(false);
                    break;
            }
        }

        // Every user attempt starts with a fresh list. Local cache failures never consume a network source.
        UpdateDownloadSource? active = null;
        if (outcome?.Succeeded != true && !token.IsCancellationRequested)
        {
            if (CurrentState.Phase == UpdatePhase.Verifying)
                SetPhase(UpdatePhase.Downloading, 0, null);
            var plan = UpdateSourcePlanPolicy.BuildDownloadPlan(manifest);
            if (plan.Count > 1)
                plan = UpdateSourcePlanPolicy.Prioritize(plan, UpdateSourcePlanPolicy.IsMainlandRegion(),
                    SettingsManager.Current.Update.LastVerifiedDownloadHost);
            outcome = await _downloader.DownloadFromPlanAsync(
                plan, asset, manifest.Version,
                source =>
                {
                    active = source;
                    _lastReportedPercent = -1;
                    PublishState(CurrentState with { Phase = UpdatePhase.Downloading, ActiveSource = source, ProgressPercent = 0 });
                }, progress, token).ConfigureAwait(false);
        }

        if (token.IsCancellationRequested)
        {
            PublishState(CurrentState with { Phase = UpdatePhase.Available, ProgressPercent = 0, ActiveSource = null });
            return;
        }
        if (outcome?.Succeeded != true)
        {
            PublishState(CurrentState with
            {
                Phase = UpdatePhase.Failed, ProgressPercent = 0, ActiveSource = null,
                FailureReason = outcome?.FailureReason,
                FailureDetail = outcome?.FailureDetail ?? (outcome?.FailureReason is null ? new UpdateFailure("Update.Reason.NoUsableSource") : null)
            });
            return;
        }

        // Only a fresh, fully verified transfer can change the next download's first choice.
        if (active is not null && (active.IsAccelerated || GitHubAcceleratorPolicy.CanAccelerate(active.Url) ||
            active.HostName.Equals("cnb.cool", StringComparison.OrdinalIgnoreCase)) &&
            outcome.SourceHost is { } host && SettingsManager.Current.Update.LastVerifiedDownloadHost != host)
            await WriteUpdateSettingsAsync(settings => settings with { LastVerifiedDownloadHost = host })
                .ConfigureAwait(false);

        // A successful download of a different package supersedes the record that
        // could not be marked during recovery. Rechecking the same package does not.
        if (SettingsManager.Current.Update.PendingInstallNeedsReview && !unavailable &&
            (pending is null || !UpdateVersionPolicy.IsSameVersion(pending.Version, manifest.Version) ||
             !string.Equals(pending.Sha256, asset.Sha256, StringComparison.OrdinalIgnoreCase)))
            await ClearPendingReviewAsync().ConfigureAwait(false);

        if (SettingsManager.Current.Update.PendingInstallDeferral is { } deferred &&
            deferred.UntilUtc <= DateTimeOffset.UtcNow)
            await WriteUpdateSettingsAsync(settings => settings with { PendingInstallDeferral = null }).ConfigureAwait(false);

        RefreshInstallInfo();
        PublishState(WithInstallOptions(CurrentState with
        {
            Phase = UpdatePhase.Ready, ProgressPercent = 100, ActiveSource = active,
            FailureReason = null, InstallBlockedReason = ResolveBlockedReason()
        }, outcome.Record));
    }

    private sealed class DownloadProgress(UpdateService service) : IProgress<double>
    {
        public void Report(double value) => service.ReportProgress(value);
    }

    private UpdateState CreateReadyState(UpdatePendingFileRecord record)
    {
        var manifest = new UpdateManifest(
            record.Version,
            null,
            null,
            [],
            null,
            null,
            null,
            false,
            [new UpdatePackageAsset(string.Empty, record.Size, record.Sha256)],
            null,
            null);
        return WithInstallOptions(CurrentState with
        {
            Phase = UpdatePhase.Ready,
            Manifest = manifest,
            ProgressPercent = 100d,
            FailureReason = null,
            IsMandatory = UpdateVersionPolicy.IsMandatory(CurrentVersion, manifest),
            InstallBlockedReason = ResolveBlockedReason()
        }, record);
    }

    private UpdateState WithInstallOptions(UpdateState state, UpdatePendingFileRecord? pending)
    {
        var settings = SettingsManager.Current.Update;
        return state with
        {
            IsSkipped = UpdateCheckSchedulePolicy.IsSkipped(settings, state.AvailableVersion),
            DeferredInstall = UpdateCardSnoozePolicy.ResolveDeferral(settings, pending?.Version, DateTimeOffset.UtcNow),
            InstallMode = _preferences?.IsStartupReadPending == true ? UpdateInstallMode.WaitingForSettings
                : pending is not { InstallAttempted: false } || settings.PendingInstallNeedsReview
                    ? UpdateInstallMode.Manual : UpdateInstallMode.Automatic
        };
    }

    private Task ClearPendingReviewAsync() =>
        WriteUpdateSettingsAsync(settings => settings with { PendingInstallNeedsReview = false });

    private void ReportProgress(double percent)
    {
        var rounded = (int)Math.Clamp(Math.Round(percent), 0d, 100d);
        if (rounded == _lastReportedPercent)
        {
            return;
        }

        _lastReportedPercent = rounded;
        var state = CurrentState;
        PublishState(state with { ProgressPercent = percent });
    }

    private void SetPhase(UpdatePhase phase, double progress, string? failureReason)
    {
        _lastReportedPercent = -1;
        PublishState(CurrentState with { Phase = phase, ProgressPercent = progress, FailureReason = failureReason });
    }

    private InstalledApplicationInfo RefreshInstallInfo()
    {
        var probed = _probe.Probe();
        lock (_gate) _installInfo = probed;
        return probed;
    }

    // About and a manual check can run before Start when the settings file is locked.
    // An installation which has not been probed yet is not necessarily portable.
    private InstalledApplicationInfo GetInstallInfo()
    {
        lock (_gate)
        {
            if (_installInfo is not null) return _installInfo;
        }
        return RefreshInstallInfo();
    }

    private string? ResolveBlockedReason() => UpdateInstallPlanPolicy.GetBlockedReason(GetInstallInfo());

    private static bool TryOpenUrl(string url) => AFMediaBar.Classes.Utils.ExternalLinkLauncher.TryOpen(url);

    private void PublishState(UpdateState state, UpdateState? expected = null)
    {
        lock (_gate)
        {
            if (_disposed || expected is not null && !ReferenceEquals(expected, _state))
            {
                return;
            }

            _state = state;
        }

        RaiseOnDispatcher(() => UpdateStateChanged?.Invoke(state));
    }

    private void RaiseOnDispatcher(Action action)
    {
        if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
        {
            return;
        }

        _dispatcher.BeginInvoke(action, DispatcherPriority.Normal);
    }
}
