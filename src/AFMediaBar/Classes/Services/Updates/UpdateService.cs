using System.Diagnostics;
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
public sealed class UpdateService : IDisposable
{
    private static readonly TimeSpan ScheduleTickInterval = TimeSpan.FromMinutes(5);

    private readonly UpdateManifestClient _manifestClient;
    private readonly UpdatePackageDownloader _downloader;
    private readonly UpdatePackageStore _store;
    private readonly InstalledApplicationProbe _probe;
    private readonly InstallCoordinatorMutex _installMutex;
    private readonly Dispatcher _dispatcher;
    private readonly object _gate = new();

    private UpdateState _state;
    private CancellationTokenSource? _operation;
    private DispatcherTimer? _scheduleTimer;
    private DispatcherTimer? _firstCheck;
    private InstalledApplicationInfo _installInfo = InstalledApplicationInfo.NotInstalled;
    private bool _started;
    private bool _disposed;
    private bool _installHandoffStarted;
    private int _lastReportedPercent = -1;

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
    public UpdateService(
        UpdateManifestClient manifestClient,
        UpdatePackageDownloader downloader,
        UpdatePackageStore store,
        InstalledApplicationProbe probe,
        InstallCoordinatorMutex installMutex)
    {
        _manifestClient = manifestClient;
        _downloader = downloader;
        _store = store;
        _probe = probe;
        _installMutex = installMutex;
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

        var assemblyVersion = typeof(UpdateService).Assembly.GetName().Version;
        var formatted = UpdateVersionPolicy.Format(assemblyVersion);
        CurrentVersion = formatted.Length > 0 ? formatted : "0.0";
        _state = UpdateState.Initial(CurrentVersion);
    }

    /// <summary>当前运行的版本，已按显示格式去掉尾部零。/ Running version, formatted without trailing zeros.</summary>
    public string CurrentVersion { get; }

    public bool IsPortable
    {
        get
        {
            lock (_gate)
            {
                return !_installInfo.IsInstalled;
            }
        }
    }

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
        lock (_gate)
        {
            if (_started || _disposed)
            {
                return;
            }

            _started = true;
        }

        // 保留待安装的那一个，删掉其余安装包、未完成的 .part 与过期日志。
        // Keep the pending installer and delete the other packages, unfinished .part files and expired logs.
        var pending = _store.ReadPendingRecord();
        _store.CleanupObsolete(pending?.Path);
        RefreshInstallInfo();
        SettingsManager.SettingsChanged += OnSettingsChanged;

        if (CurrentState.Phase == UpdatePhase.Idle && pending is not null &&
            File.Exists(pending.Path) &&
            UpdateVersionPolicy.IsUpdateAvailable(CurrentVersion, pending.Version) &&
            !UpdateCheckSchedulePolicy.IsSkipped(SettingsManager.Current.Update, pending.Version))
        {
            // 上次运行已经下载并校验过：直接进入"就绪"，用户不必重新下载 70 MB。清单本身会在下一次检查时补回来，
            // 因此这里用记录里的版本与哈希构造一个最小的清单，只用于驱动"就绪"状态与安装交接。
            // The previous run already downloaded and verified this file, so it starts out ready instead of making
            // the user download 70 MB again. The full manifest returns with the next check, so the pending record's
            // version and hash build the minimal manifest that drives the ready state and the install hand-off.
            PublishState(CreateReadyState(pending));
        }

        _scheduleTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = ScheduleTickInterval
        };
        _scheduleTimer.Tick += OnScheduleTick;
        _scheduleTimer.Start();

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
        _firstCheck.Start();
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
        var previous = CurrentState;
        if (!TryBeginOperation(previous, UpdatePhase.Checking, out var token))
            return;

        var userAgent = $"Melos/{CurrentVersion}";
        UpdateManifestFetchResult fetch;
        try
        {
            fetch = await _manifestClient.FetchAsync(userAgent, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested || _disposed)
        {
            return;
        }

        if (!fetch.Succeeded)
        {
            WriteUpdateSettings(current => current with
            {
                LastCheckUtc = DateTimeOffset.UtcNow,
                LastCheckSucceeded = false
            });
            PublishState(previous.IsReady ? previous : previous with
            {
                Phase = UpdatePhase.Failed,
                Manifest = null,
                ActiveSource = null,
                FailureReason = fetch.FailureReason,
                ProgressPercent = 0d
            });
            return;
        }

        WriteUpdateSettings(current => current with
        {
            LastCheckUtc = DateTimeOffset.UtcNow,
            LastCheckSucceeded = true
        });
        ApplyManifest(fetch.Manifest!, manual);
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
    private void WriteUpdateSettings(Func<UpdateSettings, UpdateSettings> mutate)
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

        // 这里用同步 Invoke 而不是 BeginInvoke：调用方紧接着就要读设置（ApplyManifest、跳过版本），
        // 排队会让"刚写的值"和"马上读到的值"不一致。
        // A synchronous Invoke rather than BeginInvoke: the caller reads the settings immediately afterwards (ApplyManifest,
        // skipping a version), and queueing would make "the value just written" differ from "the value read next".
        try
        {
            _dispatcher.Invoke(Apply, DispatcherPriority.Normal);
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
        if (state.Phase is not (UpdatePhase.Available or UpdatePhase.Failed) ||
            state.Manifest is not { HasInstallablePackage: true } manifest ||
            !TryBeginOperation(state, UpdatePhase.Downloading, out var token))
            return;

        _ = Task.Run(() => state.Phase == UpdatePhase.Failed
            ? RefreshManifestAndRetryAsync(manifest, token)
            : DownloadLoopAsync(manifest, token));
    }

    private async Task RefreshManifestAndRetryAsync(UpdateManifest previousManifest, CancellationToken token)
    {
        // The same release URL may now point to a different official asset.
        // A retry must consult the trusted manifest again, never waive verification.
        UpdateManifestFetchResult fetch;
        try
        {
            fetch = await _manifestClient.FetchAsync($"Melos/{CurrentVersion}", token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            PublishState(CurrentState with { Phase = UpdatePhase.Available, ActiveSource = null });
            return;
        }

        if (_disposed)
            return;
        if (token.IsCancellationRequested)
        {
            PublishState(CurrentState with { Phase = UpdatePhase.Available, ActiveSource = null });
            return;
        }

        if (fetch.Manifest is not { } manifest)
        {
            PublishState(CurrentState with
            {
                Phase = UpdatePhase.Failed,
                Manifest = null,
                FailureReason = fetch.FailureReason
            });
            return;
        }

        if (manifest.Version != previousManifest.Version || !manifest.HasInstallablePackage ||
            !UpdateVersionPolicy.IsUpdateAvailable(CurrentVersion, manifest.Version))
        {
            ApplyManifest(manifest, manual: true);
            return;
        }

        PublishState(CurrentState with { Manifest = manifest });
        await DownloadLoopAsync(manifest, token).ConfigureAwait(false);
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

        WriteUpdateSettings(current => current with { SkippedVersion = version });
        PublishState(state with { Phase = UpdatePhase.Skipped, IsSkipped = true });
    }

    /// <summary>Start verified Setup before asking the host to close. On failure the running app can retry.</summary>
    public void RequestInstallAndExit()
    {
        var ready = CurrentState;
        if (ready.IsReady && TryBeginOperation(ready, UpdatePhase.Verifying, out var token))
            _ = InstallAndExitAsync(ready, token);
    }

    private async Task InstallAndExitAsync(UpdateState ready, CancellationToken token)
    {
        if (await Task.Run(() => LaunchVerifiedInstallerAsync(ready, automatic: false, token)).ConfigureAwait(false))
            RaiseOnDispatcher(() => RestartRequested?.Invoke(this, EventArgs.Empty));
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
        var record = _store.ReadPendingRecord();
        if (record is null)
            return Task.FromResult(false);

        if (!UpdateVersionPolicy.IsUpdateAvailable(CurrentVersion, record.Version))
        {
            _store.RemoveInstaller(record.Path);
            _store.ClearPendingRecord();
            return Task.FromResult(false);
        }

        RefreshInstallInfo();
        if (record.InstallAttempted || IsPortable ||
            UpdateCheckSchedulePolicy.IsSkipped(SettingsManager.Current.Update, record.Version) ||
            _probe.HasOtherInstanceInCurrentInstallation())
            return Task.FromResult(false);

        var previous = CurrentState;
        var ready = CreateReadyState(record);
        return TryBeginOperation(previous, UpdatePhase.Verifying, out var token)
            ? Task.Run(() => LaunchVerifiedInstallerAsync(ready, automatic: true, token))
            : Task.FromResult(false);
    }

    private async Task<bool> LaunchVerifiedInstallerAsync(UpdateState ready, bool automatic, CancellationToken token)
    {
        RefreshInstallInfo();
        var installation = _installInfo;
        var blocked = UpdateInstallPlanPolicy.GetBlockedReason(installation);
        if (automatic && !installation.IsInstalled)
        {
            PublishState(ready with { InstallBlockedReason = blocked, FailureReason = null });
            return false;
        }

        var record = _store.ReadPendingRecord();
        var asset = ready.Manifest!.Packages[0];
        if (record is null || record.Version != ready.Manifest.Version ||
            !string.Equals(record.Sha256, asset.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            PublishPackageFailure(ready, "Update.Reason.PendingRecordMissing");
            return false;
        }

        try
        {
            // Deny writes and replacement until CreateProcess has opened this verified executable.
            using var package = new FileStream(record.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var hash = await SHA256.HashDataAsync(package, token).ConfigureAwait(false);
            if (string.Equals(Convert.ToHexString(hash), asset.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                if (StartInstaller(record, installation, automatic))
                    return true;

                PublishState(ready with { InstallBlockedReason = blocked, FailureReason = Translations.Get("Update.Reason.InstallerStartFailed") });
                return false;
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
            PublishState(ready with { InstallBlockedReason = blocked, FailureReason = Translations.Get("Update.Reason.InstallerInUse") });
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"[Update] Pending installer could not be read: {ex.Message}");
            _store.RemoveInstaller(record.Path);
            _store.ClearPendingRecord();
            PublishPackageFailure(ready, "Update.Reason.VerifyUnreadable");
            return false;
        }

        _store.RemoveInstaller(record.Path);
        _store.ClearPendingRecord();
        PublishPackageFailure(ready, "Update.Reason.VerifyHashMismatch");
        return false;
    }

    private void PublishPackageFailure(UpdateState ready, string key) =>
        PublishState(ready with
        {
            Phase = UpdatePhase.Failed,
            Manifest = string.IsNullOrWhiteSpace(ready.Manifest!.Packages[0].Url) ? null : ready.Manifest,
            ProgressPercent = 0,
            FailureReason = Translations.Get(key)
        });

    private bool StartInstaller(UpdatePendingFileRecord record, InstalledApplicationInfo installation, bool automatic)
    {
        var wasHeld = _installMutex.IsHeld;
        try
        {
            // Setup can still be cancelled after its bootstrapper starts (including at UAC).
            _store.WritePendingRecord(record with { InstallAttempted = true });
            var arguments = UpdateInstallPlanPolicy.BuildArguments(installation, _store.ResolveLogPath(record.Version), Environment.ProcessId, automatic);
            _installMutex.Release();
            using var process = Process.Start(new ProcessStartInfo(record.Path, arguments)
            {
                UseShellExecute = false,
                WorkingDirectory = _store.DirectoryPath
            });
            _installHandoffStarted = process is not null;
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[Update] Installer could not be started: {exception.Message}");
        }

        if (!_installHandoffStarted && wasHeld)
            _installMutex.Acquire();
        return _installHandoffStarted;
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

    private async Task TryAutoCheckAsync()
    {
        if (UpdateManifestClient.ResolveEndpoints().Count == 0 ||
            !UpdateCheckSchedulePolicy.ShouldCheck(SettingsManager.Current.Update, DateTimeOffset.UtcNow))
        {
            return;
        }

        await CheckAsync(manual: false).ConfigureAwait(false);
    }

    private void OnScheduleTick(object? sender, EventArgs e) => _ = TryAutoCheckAsync();

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (_disposed || e.PropertyName is not (null or nameof(AppSettings.Update)))
        {
            return;
        }

        var state = CurrentState;

        // 取消"跳过此版本"后，可用版本要重新出现，否则那一页会一直显示"已跳过"。
        // Clearing the skipped version must bring the offer back, otherwise the page keeps saying "skipped" forever.
        if (state.Phase == UpdatePhase.Skipped &&
            !UpdateCheckSchedulePolicy.IsSkipped(SettingsManager.Current.Update, state.AvailableVersion))
        {
            PublishState(state with { Phase = UpdatePhase.Available, IsSkipped = false });
        }
    }

    private void ApplyManifest(UpdateManifest manifest, bool manual)
    {
        var settings = SettingsManager.Current.Update;
        if (!UpdateVersionPolicy.IsUpdateAvailable(CurrentVersion, manifest.Version))
        {
            PublishState(CurrentState with
            {
                Phase = UpdatePhase.UpToDate,
                Manifest = manifest,
                ProgressPercent = 0d,
                FailureReason = null,
                ActiveSource = null,
                IsMandatory = false,
                IsSkipped = false,
                InstallBlockedReason = null
            });
            return;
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
            InstallBlockedReason = ResolveBlockedReason()
        };

        if (!manifest.HasInstallablePackage)
        {
            // 清单有效、版本更新，只是没有带哈希的安装包直链，因此只能人工下载。这不是失败。
            // The manifest is valid and newer, it simply has no hashed installer link, so only manual download is
            // possible. That is not a failure.
            PublishState(state with { Phase = UpdatePhase.ManualOnly });
            return;
        }

        if (skipped && !manual)
        {
            PublishState(state with { Phase = UpdatePhase.Skipped });
            return;
        }

        // 复用已下载的安装包；需要下载时，由用户在关于页发起。
        // Restore a cached package when available. The user starts a new download from About.
        var pending = _store.ReadPendingRecord();
        if (pending?.Version == manifest.Version && _store.Evaluate(manifest.Packages[0]) == UpdatePendingFileAction.Reuse)
        {
            PublishState(state with { Phase = UpdatePhase.Ready, ProgressPercent = 100d });
            return;
        }
        PublishState(state with { Phase = UpdatePhase.Available });
    }

    private bool TryBeginOperation(UpdateState previous, UpdatePhase phase, out CancellationToken token)
    {
        lock (_gate)
        {
            token = default;
            if (_disposed || _installHandoffStarted || _state.IsBusy || !ReferenceEquals(previous, _state))
                return false;

            _operation?.Dispose();
            _operation = new CancellationTokenSource();
            token = _operation.Token;
            _lastReportedPercent = -1;
            PublishState(previous with { Phase = phase, ProgressPercent = 0, FailureReason = null, ActiveSource = null });
            return true;
        }
    }

    private async Task DownloadLoopAsync(UpdateManifest manifest, CancellationToken token)
    {
        var asset = manifest.Packages[0];
        var progress = new DownloadProgress(this);
        var pending = _store.ReadPendingRecord();
        UpdateDownloadOutcome? outcome = null;
        if (pending?.Version == manifest.Version)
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
        foreach (var source in UpdateSourcePlanPolicy.BuildDownloadPlan(manifest))
        {
            if (token.IsCancellationRequested || outcome?.Succeeded == true)
                break;
            active = source;
            _lastReportedPercent = -1;
            PublishState(CurrentState with { Phase = UpdatePhase.Downloading, ActiveSource = source, ProgressPercent = 0 });
            outcome = await _downloader.DownloadAsync(source, asset, manifest.Version, progress, token).ConfigureAwait(false);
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
                FailureReason = outcome?.FailureReason ?? Translations.Get("Update.Reason.NoUsableSource")
            });
            return;
        }

        RefreshInstallInfo();
        PublishState(CurrentState with
        {
            Phase = UpdatePhase.Ready, ProgressPercent = 100, ActiveSource = active,
            FailureReason = null, InstallBlockedReason = ResolveBlockedReason()
        });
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
        return CurrentState with
        {
            Phase = UpdatePhase.Ready,
            Manifest = manifest,
            ProgressPercent = 100d,
            FailureReason = null,
            IsMandatory = UpdateVersionPolicy.IsMandatory(CurrentVersion, manifest),
            IsSkipped = false,
            InstallBlockedReason = ResolveBlockedReason()
        };
    }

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

    private void RefreshInstallInfo()
    {
        var probed = _probe.Probe();
        lock (_gate)
        {
            _installInfo = probed;
        }
    }

    private string? ResolveBlockedReason()
    {
        InstalledApplicationInfo info;
        lock (_gate)
        {
            info = _installInfo;
        }

        return UpdateInstallPlanPolicy.GetBlockedReason(info);
    }

    private static bool TryOpenUrl(string url)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[Update] Could not open {url}: {exception.Message}");
            return false;
        }
    }

    private void PublishState(UpdateState state)
    {
        lock (_gate)
        {
            if (_disposed)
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
