using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.ViewModels.Pages;
using AFMediaBar.ViewModels.Windows;
using AFMediaBar.Views.Pages;
using AFMediaBar.Views.Windows;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Services.Credits;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Classes.Settings;
using Wpf.Ui;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace AFMediaBar
{
    /// <summary>
    /// 应用程序入口：负责 DI 容器构建、服务注册和应用生命周期管理。
    /// Application entry point: responsible for DI container setup, service registration, and lifecycle management.
    ///
    /// 职责 Responsibilities:
    /// 1. 配置依赖注入容器（Services、ViewModels、Views）
    ///    Configure dependency injection container (Services, ViewModels, Views)
    /// 2. 启动 ApplicationHostService 创建主窗口
    ///    Start ApplicationHostService to create the main window
    /// 3. 处理应用启动和退出事件
    ///    Handle application startup and exit events
    /// </summary>
    public partial class App
    {
        private static readonly TimeSpan HostShutdownTimeout = TimeSpan.FromSeconds(5);
        private int _exitHandled;

        // .NET Generic Host 提供依赖注入、配置、日志等服务。
        // The .NET Generic Host provides dependency injection, configuration, logging, and other services.
        // https://docs.microsoft.com/dotnet/core/extensions/generic-host
        private static readonly IHost _host = Host
            .CreateDefaultBuilder()
            .ConfigureAppConfiguration(c => c.SetBasePath(AppContext.BaseDirectory))
            .ConfigureServices((context, services) =>
            {
                // === 应用生命周期宿主服务 Application Lifecycle Host Service ===
                services.AddHostedService<ApplicationHostService>();

                // 程序日志：记录设置加载、媒体切换、音频应用和退出。
                // The application log records settings loads, media switches, audio changes, and shutdown.
                services.AddSingleton(_ => new AppLogService());

                // 后台内存与休眠剪枝：电源状态监听 → 参与者各自回收自己的资源 → 进程级回收。
                // Background memory and suspend pruning: the power state monitor, then each participant reclaiming its own resources, then the
                // process-level reclaim.
                services.AddSingleton<PowerStateMonitor>();
                services.AddSingleton<ProcessMemoryTrimmer>();
                services.AddSingleton<MemoryPruneCoordinator>();
                services.AddSingleton<UiFreezeWatchdog>();

                // === 核心服务层 Core Service Layer ===
                // 主题管理（深浅色主题切换）Theme management (light/dark theme switching)
                services.AddSingleton<IThemeService, ThemeService>();

                // WPF-UI 任务栏状态服务（不创建 Shell 通知区域图标）
                // WPF-UI taskbar-state service (does not create a Shell notification icon)
                services.AddSingleton<ITaskBarService, TaskBarService>();

                // 显示器目录为通知、设置和任务栏停靠提供统一的设备标识解析。
                // The display catalog provides shared device-identity resolution for notifications,
                // settings, and taskbar docking.
                services.AddSingleton<IDisplayMonitorService, DisplayMonitorService>();

                // 任务栏停靠引擎（将媒体栏嵌入到资源管理器任务栏）
                // Taskbar docking engine (embeds the media bar into the Explorer taskbar)
                services.AddSingleton<ITaskbarDockService, TaskbarDockService>();
                services.AddSingleton<ITaskbarOccupiedAreaProbe, TaskbarOccupiedAreaProbe>();
                services.AddSingleton<TaskbarOccupiedAreaService>();
                services.AddSingleton<TaskbarLengthConstraintsService>();

                // SMTC 媒体会话监听服务，生成 MediaSnapshot 快照供 UI 消费
                // SMTC media session monitoring service, producing MediaSnapshot for UI consumption
                //
                // 歌词提供器的顺序就是优先级：精确来源在前，模糊搜索在后；每多一个来源只增加一次未命中时的尝试。
                // The provider order is the priority: exact sources first, fuzzy searches last. Every extra source only adds
                // one attempt after the earlier ones miss.
                services.AddSingleton<LyricsService>(_ => LyricsProviderFactory.CreateDefaultService());
                services.AddSingleton<OnlineArtworkService>();
                services.AddSingleton<MediaSessionCatalog>();
                services.AddSingleton<MediaSessionSelectionService>();
                services.AddSingleton<MediaSnapshotBuilder>();
                services.AddSingleton<NetEaseMediaProvider>();
                services.AddSingleton<AimpMediaProvider>();
                services.AddSingleton<LxMusicMediaProvider>();
                services.AddSingleton<FoobarBeefwebProvider>();
                services.AddSingleton<SodaMusicMediaProvider>();
                services.AddSingleton<KugouMusicMediaProvider>();
                services.AddSingleton<ITunesMediaProvider>();
                services.AddSingleton<KuwoMusicMediaProvider>();
                services.AddSingleton<BodianMusicMediaProvider>();
                services.AddSingleton<YouTubeMusicWebProvider>();
                services.AddSingleton<IMediaSourceProvider>(sp => sp.GetRequiredService<YouTubeMusicWebProvider>());
                services.AddSingleton<IMediaSourceProvider>(sp => sp.GetRequiredService<NetEaseMediaProvider>());
                services.AddSingleton<IMediaSourceProvider>(sp => sp.GetRequiredService<AimpMediaProvider>());
                services.AddSingleton<IMediaSourceProvider>(sp => sp.GetRequiredService<LxMusicMediaProvider>());
                services.AddSingleton<IMediaSourceProvider>(sp => sp.GetRequiredService<FoobarBeefwebProvider>());
                services.AddSingleton<IMediaSourceProvider>(sp => sp.GetRequiredService<SodaMusicMediaProvider>());
                services.AddSingleton<IMediaSourceProvider>(sp => sp.GetRequiredService<KugouMusicMediaProvider>());
                services.AddSingleton<IMediaSourceProvider>(sp => sp.GetRequiredService<ITunesMediaProvider>());
                services.AddSingleton<IMediaSourceProvider>(sp => sp.GetRequiredService<KuwoMusicMediaProvider>());
                services.AddSingleton<IMediaSourceProvider>(sp => sp.GetRequiredService<BodianMusicMediaProvider>());
                services.AddSingleton<RunningPlayerDiagnosticService>();

                // 可剪枝的参与者：每个资源的所有者自己实现回收，协调器只按档位发通知。
                // The prunable participants: each resource owner implements its own reclaim while the coordinator only publishes a level.
                services.AddSingleton<IMemoryPrunable>(sp => sp.GetRequiredService<MediaSnapshotBuilder>());
                services.AddSingleton<IMemoryPrunable>(sp => sp.GetRequiredService<MediaSessionSelectionService>());
                services.AddSingleton<IMemoryPrunable>(sp => sp.GetRequiredService<NetEaseMediaProvider>());
                services.AddSingleton<IMemoryPrunable>(sp => sp.GetRequiredService<AimpMediaProvider>());
                services.AddSingleton<IMemoryPrunable>(sp => sp.GetRequiredService<LxMusicMediaProvider>());
                services.AddSingleton<IMemoryPrunable>(sp => sp.GetRequiredService<FoobarBeefwebProvider>());
                services.AddSingleton<IMemoryPrunable>(sp => sp.GetRequiredService<SodaMusicMediaProvider>());
                services.AddSingleton<IMemoryPrunable>(sp => sp.GetRequiredService<KugouMusicMediaProvider>());
                services.AddSingleton<IMemoryPrunable>(sp => sp.GetRequiredService<ITunesMediaProvider>());
                services.AddSingleton<IMemoryPrunable>(sp => sp.GetRequiredService<KuwoMusicMediaProvider>());
                services.AddSingleton<IMemoryPrunable>(sp => sp.GetRequiredService<BodianMusicMediaProvider>());
                services.AddSingleton<IMemoryPrunable>(sp => sp.GetRequiredService<YouTubeMusicWebProvider>());
                services.AddSingleton<AvatarImageLoader>();
                services.AddSingleton<IMemoryPrunable>(sp => sp.GetRequiredService<AvatarImageLoader>());
                services.AddSingleton<MediaSourceActivationService>();
                services.AddSingleton<MediaSessionService>();
                services.AddSingleton<IMemoryPrunable>(sp => sp.GetRequiredService<MediaSessionService>());
                // 红心协调器构造时订阅 MediaSessionService 的快照流：它排在 MediaSessionService 之后注册，
                // 依赖注入的构造顺序保证订阅时快照流已经开始。
                // The heart coordinator subscribes to MediaSessionService's snapshot stream at construction: registering after
                // MediaSessionService means DI's construction order guarantees the snapshot stream is already running.
                services.AddSingleton<AFMediaBar.Classes.Services.QQMusic.QQMusicFavoriteService>();
                services.AddSingleton<IMemoryPrunable>(sp => sp.GetRequiredService<AFMediaBar.Classes.Services.QQMusic.QQMusicFavoriteService>());
                services.AddSingleton<AFMediaBar.Classes.Services.QQMusic.QQMusicQrLoginService>();
                services.AddSingleton<AFMediaBar.Classes.Services.NetEaseMusic.NetEaseQrLoginService>();
                services.AddSingleton<TrackChangeNotificationCoordinator>();
                services.AddSingleton<MediaSourceProcessResolver>();
                services.AddSingleton<AudioProcessInfoService>();
                services.AddSingleton<ApplicationIconService>();
                services.AddSingleton<IMemoryPrunable>(sp => sp.GetRequiredService<ApplicationIconService>());
                services.AddSingleton<ApplicationVolumeService>();
                services.AddSingleton<AudioDeviceService>();
                services.AddSingleton<AudioInteractionService>();
                services.AddSingleton<GlobalInteractionRouter>();
                services.AddSingleton<AudioMonitorService>();
                services.AddSingleton<IMemoryPrunable>(sp => sp.GetRequiredService<AudioMonitorService>());
                services.AddSingleton<SystemMetricsService>();
                services.AddSingleton<SystemMetricsMonitorService>();
                services.AddSingleton<IMemoryPrunable>(sp => sp.GetRequiredService<SystemMetricsMonitorService>());
                services.AddSingleton<SpatialAudioService>();
                // 自有 Shell 托盘图标与统一鼠标输入监听
                // App-owned Shell tray icon and unified mouse input monitor
                services.AddSingleton<ShellTrayIconService>();
                services.AddSingleton<NativeMouseInputMonitor>();
                services.AddSingleton<NativeWindowBackdropAdapter>();
                services.AddSingleton<AppIconService>();
                services.AddSingleton<WindowAppearanceService>();
                services.AddSingleton<ScreenBackgroundSampler>();
                services.AddSingleton<SettingsPersistenceService>();
                services.AddSingleton<StartupRegistrationService>();

                // 界面语言：把设置里的选项解析成生效语言，并重发 XAML 引用的文案资源。
                // Interface language: resolves the settings option into the language in effect and republishes the text
                // resources XAML references.
                services.AddSingleton<LocalizationService>();

                // 供卸载程序与旧版安装包检查运行状态。/ Running-app marker for uninstall and legacy Setup.
                services.AddSingleton(new InstallCoordinatorMutex());
                services.AddSingleton<InstalledApplicationProbe>();
                services.AddSingleton<UpdatePackageStore>();
                services.AddSingleton<UpdateManifestClient>();
                services.AddSingleton<UpdatePackageDownloader>();
                services.AddSingleton<UpdateService>();
                services.AddSingleton<IMemoryPrunable>(sp => sp.GetRequiredService<UpdateService>());
                services.AddSingleton<SupporterRollService>();

                // 导航服务（页面导航，不依赖具体窗口）Navigation service (page navigation, window-independent)

                // === 主窗口（隐藏的宿主窗口）Main Window (invisible host window) ===
                services.AddSingleton<INavigationWindow, MainWindow>();
                services.AddSingleton<MainWindowViewModel>();
                services.AddSingleton<AudioControlViewModel>();
                services.AddTransient<DynamicIslandWindow>();
                services.AddTransient<AudioControlFlyoutWindow>();
                services.AddSingleton<Func<AudioControlFlyoutWindow>>(sp =>
                    () => sp.GetRequiredService<AudioControlFlyoutWindow>());

                // === 设置窗口（从任务栏右键菜单打开）Settings Window (opened from taskbar context menu) ===
                services.AddSingleton<SettingsWindowViewModel>();
                services.AddTransient<SettingsWindow>();
                services.AddSingleton<Func<SettingsWindow>>(sp =>
                    () => sp.GetRequiredService<SettingsWindow>());
                services.AddTransient<TaskbarFullPanelWindow>();
                services.AddSingleton<Func<TaskbarFullPanelWindow>>(sp =>
                    () => sp.GetRequiredService<TaskbarFullPanelWindow>());
                services.AddTransient<DesktopMusicCardWindow>();
                services.AddSingleton<Func<DesktopMusicCardWindow>>(sp =>
                    () => sp.GetRequiredService<DesktopMusicCardWindow>());
                services.AddTransient<TrackChangeNotificationWindow>();
                services.AddSingleton<Func<TrackChangeNotificationWindow>>(sp =>
                    () => sp.GetRequiredService<TrackChangeNotificationWindow>());

                // === 设置页面及其 ViewModel Settings Pages and ViewModels ===
                services.AddScoped<AppearancePage>();
                services.AddSingleton<AppearanceViewModel>();

                services.AddScoped<LayoutPage>();
                services.AddSingleton<LayoutViewModel>();

                services.AddScoped<DisplayModesPage>();
                services.AddSingleton<DisplayModesViewModel>();
                services.AddScoped<ExtraFeaturesPage>();
                services.AddSingleton<ExtraFeaturesViewModel>();

                services.AddScoped<InteractionPage>();
                services.AddSingleton<InteractionViewModel>();

                services.AddScoped<LyricsPage>();
                services.AddSingleton<LyricsViewModel>();

                services.AddScoped<SettingsPage>();
                services.AddSingleton<SettingsViewModel>();

                services.AddScoped<ApplicationPage>();
                services.AddSingleton<ApplicationViewModel>();

                services.AddScoped<AboutPage>();
                services.AddScoped<AboutViewModel>();

                services.AddScoped<SponsorPage>();
                services.AddScoped<SponsorViewModel>();

                services.AddScoped<ThanksPage>();
                services.AddScoped<ThanksViewModel>();
            }).Build();

        private ApplicationThemeCoordinator? _themeCoordinator;
        internal static TaskbarSystemStyle CurrentTaskbarStyle =>
            (Current as App)?._themeCoordinator?.TaskbarStyle ?? TaskbarSystemStyle.Read(null);
        private MediaSessionService? _mediaSession;
        private UpdateService? _updates;
        internal SingleInstanceActivation? InstanceActivation { get; init; }
        private (Color Surface, Color Accent, bool Dark, bool HighContrast)? _publishedPopup;
        private ImageSource? _lastExtractedArtwork;
        private bool? _artworkDark;
#if DEBUG
        private DebugLyricsDiagnostics? _debugLyricsDiagnostics;
#endif

        #region FrameWork

        /// <summary>
        /// 全局服务提供者，供应用各处获取依赖服务。
        /// Global service provider for retrieving dependency services throughout the application.
        /// </summary>
        public static IServiceProvider Services
        {
            get { return _host.Services; }
        }

        /// <summary>
        /// 应用启动事件：启动 Host 并订阅调试事件。
        /// Application startup event: starts the Host and subscribes to debug events.
        /// </summary>
        private async void OnStartup(object sender, StartupEventArgs e)
        {
            // 先初始化日志，供设置、语言、宿主和托盘启动使用。
            // Initialize logging before settings, localization, the host, and the tray start.
            var log = Services.GetRequiredService<AppLogService>();
            AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
            log.LogSessionStart();
            if (InstanceActivation?.FallbackDiagnostic is { } activationDiagnostic)
                log.Warn("SingleInstanceActivation", activationDiagnostic);
            LyricsMatchPolicy.InitializeConversion();

            // 必须先加载用户设置，再执行一次性硬件能力探测与性能分级，最后把分级上限写入 WPF 全局动画帧率默认值，
            // 确保轻量节能设备从第 0 帧即锁定 60 Hz 动画时钟。
            // Load user settings first, then run one-shot hardware probing and tier resolution before applying WPF's
            // global animation frame-rate default so Efficiency PCs lock the clock at 60 Hz from frame 0.
            var settingsPersistenceService = Services.GetRequiredService<SettingsPersistenceService>();
            SessionEnding += OnSessionEnding;
            System.Windows.Input.InputManager.Current.PreProcessInput += OnLocalInput;
            settingsPersistenceService.Initialize(Services.GetRequiredService<StartupRegistrationService>().ReadRecoveredPreference);

            var powerStateMonitor = Services.GetRequiredService<PowerStateMonitor>();
            var perfBudget = HardwarePerformanceTierPolicy.Initialize(powerStateMonitor, log);
            var targetFps = DisplayRefreshRatePolicy.InitializeAndApplyGlobalDefault(perfBudget.MaxAnimationFrameRateHz);
            log.Info("App", $"动画目标帧率 / animation target frame rate: {targetFps} Hz (ceiling {perfBudget.MaxAnimationFrameRateHz} Hz)");

            // 「我的默认设置」快照必须在宿主启动前装载：设置页上的「恢复默认设置」在用户点下去的那一刻就要
            // 回到用户自己的默认值，而不是等下一次启动才生效。
            // The user-defaults snapshot has to be loaded before the host starts: a "restore defaults" click must land on the
            // user's own defaults immediately, not only after the next start.
            SettingsManager.SetUserDefaults(settingsPersistenceService.LoadUserDefaults());

            // 界面语言必须在宿主启动之前应用：托盘图标、任务栏媒体栏与设置页的文案都是在构造时取出来的，
            // 先建后刷会让第一帧短暂停在另一种语言上。这里排在设置加载之后，因此读到的是用户文件里的选项。
            // The interface language has to be applied before the host starts: the tray icon, the taskbar media bar, and
            // the settings pages take their text while they are constructed, and building first and refreshing afterwards
            // would leave the first frame in another language. It runs after the settings are loaded, so the option comes
            // from the user's own file.
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            Services.GetRequiredService<LocalizationService>().Start();

            StartupRegistrationService.StopPlayerListener();
            _updates = Services.GetRequiredService<UpdateService>();
            if (!_updates.IsPortable)
                Services.GetRequiredService<InstallCoordinatorMutex>().Acquire(_updates.IsMachineWide);
            // Never interpret temporary defaults as consent to install an update the user skipped.
            if (!settingsPersistenceService.IsStartupReadPending && await _updates.TryLaunchPendingInstallOnStartupAsync())
            {
                Shutdown();
                return;
            }

            _updates.RestartRequested += OnUpdateInstallerStarted;
            if (settingsPersistenceService.IsStartupReadPending)
                settingsPersistenceService.SaveStatusChanged += OnStartupSettingsAvailable;
            else
                ApplyStartupPreferences();

            void OnStartupSettingsAvailable(object? source, EventArgs args)
            {
                if (settingsPersistenceService.IsStartupReadPending) return;
                settingsPersistenceService.SaveStatusChanged -= OnStartupSettingsAvailable;
                if (_exitHandled == 0 && !Dispatcher.HasShutdownStarted)
                    _ = Dispatcher.InvokeAsync(ApplyStartupPreferences);
            }

            void ApplyStartupPreferences()
            {
                if (_exitHandled != 0) return;
                // After a delayed recovery, resume normal scheduling and manual update offers.
                // Never surprise the user by automatically closing an already running app.
                _updates.Start();
                if (!settingsPersistenceService.ShouldApplyStartupRegistration) return;
                var registration = Services.GetRequiredService<StartupRegistrationService>();
                var failure = registration.Restore(SettingsManager.Current.LaunchAtStartup);
                if (failure is not null)
                    Debug.WriteLine($"[App] Run-at-startup registration failed: {failure}");
            }

            // 目标显示器直接按设备标识解析：设置文件只读取当前 schema，旧的"排序索引"不会再出现在内存里，
            // 因此这里不需要（也没有）等待显示器拓扑就绪再迁移一次的启动路径。
            // The target display resolves straight from its device identifier: the settings file only reads the current schema, so a
            // legacy sorted index never reaches memory and there is no startup-time migration waiting for the monitor topology.
            var displayMonitorService = Services.GetRequiredService<IDisplayMonitorService>();
            displayMonitorService.Refresh();

            _themeCoordinator = new ApplicationThemeCoordinator(Dispatcher, UpdateAppearanceResources)
            {
                TaskbarThemeChanged = () =>
                {
                    foreach (var window in Windows.OfType<TaskbarWindow>())
                        window.RefreshTaskbarTheme();
                    foreach (var window in Windows.OfType<SettingsWindow>())
                        window.RefreshTaskbarStylePreview();
                }
            };
            SettingsManager.SettingsChanged += OnPopupSettingsChanged;
            SystemParameters.StaticPropertyChanged += OnPopupSystemChanged;
            _themeCoordinator.Start();
            _themeCoordinator.Apply(SettingsManager.Current.Appearance);

            // DWM 的强调色变化消息由窗口外观服务统一接收；转交协调器后整套应用级画刷会一起更新。
            // The window appearance service receives DWM's accent-change message; forwarding it makes the coordinator refresh
            // the whole set of application-level brushes at once.
            Services.GetRequiredService<WindowAppearanceService>().SystemColorizationChanged += OnWindowColorizationChanged;
            var pruneCoordinator = Services.GetRequiredService<MemoryPruneCoordinator>();
            pruneCoordinator.AttachForWindowCreation();
            await _host.StartAsync();
            if (InstanceActivation is { } activation)
            {
                var hostWindow = Services.GetRequiredService<MainWindowViewModel>();
                activation.Listen(() => Dispatcher.BeginInvoke(new Action(
                    () => hostWindow.OpenSettingsCommand.Execute(null))),
                    () => _ = ExitForLocalUpdateAsync(settingsPersistenceService));
            }

            // 后台剪枝最后启动：它要等媒体会话目录已经就绪才判得准"现在有没有在播"，而且电源消息窗口必须在 UI 线程上建立
            // （SystemEvents 的回调会从自己的线程进来，本类统一把它们搬回这里）。
            // Background pruning starts last: it can only judge "is anything playing" once the media session catalog is up, and its power message
            // window has to be created on the UI thread, which is also the thread every SystemEvents callback is marshalled back to.
            var mediaSessionService = _mediaSession = Services.GetRequiredService<MediaSessionService>();
            powerStateMonitor.Start();
            pruneCoordinator.SetPlaybackActivityProvider(() => mediaSessionService.IsAnyPlaybackActive);
            pruneCoordinator.Start();
            Services.GetRequiredService<UiFreezeWatchdog>().Start(Dispatcher);

#if DEBUG
            _debugLyricsDiagnostics = new DebugLyricsDiagnostics();
            mediaSessionService.SnapshotChanged += _debugLyricsDiagnostics.OnSnapshotChanged;
#endif

            mediaSessionService.SnapshotChanged += OnMediaSnapshotChanged;
            if (mediaSessionService.CurrentSnapshot is not null)
            {
                OnMediaSnapshotChanged(this, mediaSessionService.CurrentSnapshot);
            }
        }

        private async Task ExitForLocalUpdateAsync(SettingsPersistenceService preferences)
        {
            try
            {
                if (Dispatcher.HasShutdownStarted || !await preferences.TryFlushForUpdateAsync().ConfigureAwait(false)) return;
                await Dispatcher.InvokeAsync(() =>
                {
                    // A last edit may have arrived while the request was crossing to the UI thread.
                    if (preferences.CanExitForUpdate && !Dispatcher.HasShutdownStarted) ShutDownForUpdate();
                });
            }
            catch (Exception error)
            {
                Debug.WriteLine($"[Update] Could not exit for local update: {error.Message}");
            }
        }

        private void OnUpdateInstallerStarted(object? sender, EventArgs e) => ShutDownForUpdate();

        private void ShutDownForUpdate()
        {
            MemoryPruneCoordinator.Current?.BeginExit();
            Shutdown();
        }

        private void OnMediaSnapshotChanged(object? sender, MediaSnapshot snapshot)
        {
            if (_themeCoordinator is null)
                return;

            var artwork = snapshot.Artwork;
            if (ReferenceEquals(_lastExtractedArtwork, artwork))
                return;

            _lastExtractedArtwork = artwork;
            RefreshPopupGlass();

            if (artwork is null)
            {
                _themeCoordinator.UpdateArtworkAccent(null);
                return;
            }

            var isDark = ApplicationThemeCoordinator.ResolveApplicationTheme(SettingsManager.Current.Appearance.ApplicationThemeMode) == ApplicationTheme.Dark;

            RefreshArtworkAccent(artwork, isDark);
        }

        private void RefreshArtworkAccent(ImageSource artwork, bool isDark)
        {
            _artworkDark = isDark;
            _ = Task.Run(() =>
            {
                var color = ArtworkColorExtractor.ExtractAccentColor(artwork, isDark);
                Dispatcher.BeginInvoke(() =>
                {
                    if (ReferenceEquals(_lastExtractedArtwork, artwork) && _artworkDark == isDark)
                        _themeCoordinator?.UpdateArtworkAccent(color);
                });
            });
        }

        /// <summary>
        /// 应用退出事件：停止 Host 并释放资源。
        /// Application exit event: stops the Host and disposes resources.
        /// </summary>
        private static void OnLocalInput(object sender, System.Windows.Input.PreProcessInputEventArgs e)
        {
            if (e.StagingItem.Input is System.Windows.Input.MouseButtonEventArgs or System.Windows.Input.KeyEventArgs or
                System.Windows.Input.MouseWheelEventArgs or System.Windows.Input.TouchEventArgs)
                MemoryPruneCoordinator.Current?.RecoverMissedDisplayOn();
        }

        private static void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
        {
            Services.GetRequiredService<SettingsPersistenceService>().Flush();
            AppLogService.Current?.Flush(TimeSpan.FromMilliseconds(250));
        }

        private void OnExit(object sender, ExitEventArgs e)
        {
            // Exit can be requested by both a ContextMenu command and MainWindow.OnClosed.
            // Process the cleanup boundary only once so a re-entrant Shutdown call cannot
            // interrupt disposal halfway through.
            if (Interlocked.Exchange(ref _exitHandled, 1) != 0)
            {
                return;
            }

            MemoryPruneCoordinator.Current?.BeginExit();
            InstanceActivation?.BeginExit();
            try { SpotifyConnectionCoordinator.ShutdownIfCreated(); }
            catch (Exception error) { Debug.WriteLine(error.GetType().Name); }
            System.Windows.Input.InputManager.Current.PreProcessInput -= OnLocalInput;
            SessionEnding -= OnSessionEnding;
            try { Services.GetRequiredService<UiFreezeWatchdog>().Dispose(); }
            catch (Exception error) { Debug.WriteLine(error.GetType().Name); }
            try { Services.GetRequiredService<ShellTrayIconService>().Dispose(); }
            catch (Exception error) { Debug.WriteLine(error.GetType().Name); }
            AppLogService.Current?.Flush(TimeSpan.FromMilliseconds(250));
            var installCoordinatorMutex = Services.GetRequiredService<InstallCoordinatorMutex>();

            if (_updates is not null)
            {
                _updates.RestartRequested -= OnUpdateInstallerStarted;
                _updates.Dispose();
            }

#if DEBUG
            if (_debugLyricsDiagnostics is not null && _mediaSession is not null)
                _mediaSession.SnapshotChanged -= _debugLyricsDiagnostics.OnSnapshotChanged;
            _debugLyricsDiagnostics = null;
#endif
            if (_mediaSession is not null)
                _mediaSession.SnapshotChanged -= OnMediaSnapshotChanged;

            SettingsManager.SettingsChanged -= OnPopupSettingsChanged;
            SystemParameters.StaticPropertyChanged -= OnPopupSystemChanged;
            if (_themeCoordinator is not null)
                Services.GetRequiredService<WindowAppearanceService>().SystemColorizationChanged -= OnWindowColorizationChanged;
            _themeCoordinator?.Dispose();
            _themeCoordinator = null;

            try
            {
                Services.GetRequiredService<SettingsPersistenceService>().Flush();
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"[App] Settings flush failed: {exception}");
            }

            // WPF 正在关闭 Dispatcher 时不能从 async void Exit 处理器等待后再恢复到 UI 线程，
            // 否则 Host.Dispose 可能永远不执行，媒体与 Shell 服务会让进程残留。
            // Do not await from an async-void Exit handler while WPF is shutting down its
            // Dispatcher; the continuation may never run and leave hosted resources alive.
            using var shutdown = new CancellationTokenSource(HostShutdownTimeout);
            try
            {
                _host.StopAsync(shutdown.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
            {
                Debug.WriteLine("[App] Host shutdown timed out; disposing remaining services.");
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"[App] Host shutdown failed: {exception}");
            }



            // A media-session/native component can occasionally block while disposing
            // after Explorer or a tray Popup has already been torn down. Keep a bounded
            // watchdog so an explicit user exit can never leave AFMediaBar alive forever.
            var disposalCompleted = 0;
            _ = Task.Run(async () =>
            {
                await Task.Delay(HostShutdownTimeout).ConfigureAwait(false);
                if (Volatile.Read(ref disposalCompleted) == 0)
                {
                    Environment.Exit(e.ApplicationExitCode);
                }
            });

            try
            {
                _host.Dispose();
            }
            catch (Exception exception)
            {
                // Cleanup must not cancel the final process-termination step.
                Debug.WriteLine($"[App] Host disposal failed: {exception}");
            }
            finally
            {
                InstanceActivation?.Dispose();
                installCoordinatorMutex.Dispose();
                Volatile.Write(ref disposalCompleted, 1);
            }

            // WPF has completed its Exit event, but third-party native media components
            // may own non-background threads. Explicitly terminate after all synchronous
            // cleanup has completed so the process cannot remain in the background.
            Environment.Exit(e.ApplicationExitCode);
        }

        private static readonly string[] BundledFontFileNames =
        [
            "Inter-400.ttf",
            "Inter-500.ttf",
            "Inter-600.ttf",
            "Inter-700.ttf",
            "NotoSansSC-Regular.otf",
            "NotoSansSC-Medium.otf",
            "NotoSansSC-Bold.otf"
        ];

        private static Uri? _diskMappedFontsBaseUri;
        private static bool _diskMappedFontsAttempted;

        private void UpdateAppearanceResources(AppearanceSettings appearance, ApplicationTheme theme, AccentPalette accent)
        {
            bool dark = theme == ApplicationTheme.Dark;
            if (appearance.AccentColorMode == AccentColorMode.FollowArtwork && _lastExtractedArtwork is { } image && _artworkDark != dark)
                RefreshArtworkAccent(image, dark);
            var systemFontFamily = SystemFonts.MessageFontFamily.Source;
            var fontFamily = CreateRuntimeFontFamily(appearance.ResolveFontFamilySource(systemFontFamily));
            var fontWeight = FontWeight.FromOpenTypeWeight(appearance.FontWeight);
            Resources["AppTextFontFamily"] = fontFamily;
            Resources["AppPlayerTextFontFamily"] = CreateRuntimeFontFamily(appearance.ResolvePlayerFontFamilySource(systemFontFamily));
            Resources["ContentControlThemeFontFamily"] = fontFamily;
            Resources["AfSettingsTypeface"] = appearance.LatinFont == AppearanceSettings.Default.LatinFont &&
                appearance.CjkFont == AppearanceSettings.Default.CjkFont
                ? CreateRuntimeFontFamily($"{AppearanceSettings.BundledNotoSansScFamilySource}, Microsoft YaHei UI, Segoe UI")
                : fontFamily;
            Resources["AppTextFontWeight"] = fontWeight;
            Resources["AppTextMediumFontWeight"] = FontWeight.FromOpenTypeWeight(Math.Clamp(appearance.FontWeight + 100, 100, 999));
            Resources["AppTextStrongFontWeight"] = FontWeight.FromOpenTypeWeight(Math.Clamp(appearance.FontWeight + 200, 100, 999));
            Resources["AppPlayerTextFontWeight"] = FontWeight.FromOpenTypeWeight(AppearanceSettings.ResolvePlayerTextFontWeight(appearance.FontWeight));

            // 强调色只在这里发布一次：所有界面（任务栏媒体栏、菜单、完整层、设置页与图示）都引用这几个应用级画刷，
            // 因此系统强调色变化后不需要逐个界面刷新，也不会再出现"设置页是粉色、媒体栏是默认蓝"的分裂。
            // The accent is published exactly once, here: every surface (taskbar bar, menus, full panel, settings pages, and
            // diagrams) references these application-level brushes, so an accent change needs no per-surface refresh and the
            // settings-pink / media-blue split cannot come back.
            Resources["AfAccentBrush"] = CreateFrozenBrush(accent.Accent);
            Resources["AfAccentHoverBrush"] = CreateFrozenBrush(accent.Hover);
            Resources["AfAccentPressedBrush"] = CreateFrozenBrush(accent.Pressed);
            Resources["AfAccentTintBrush"] = CreateFrozenBrush(accent.Tint);
            Resources["AfOnAccentBrush"] = CreateFrozenBrush(accent.OnAccent);

            RefreshPopupGlass();
        }

        private void OnPopupSettingsChanged(object? sender, SettingsChangedEventArgs e)
        {
            if (e.PropertyName is null or nameof(AppSettings.FullPanelPresentation)) RefreshPopupGlass();
        }

        private void OnWindowColorizationChanged()
        {
            _themeCoordinator?.RefreshSystemStyle();
            _themeCoordinator?.Apply(SettingsManager.Current.Appearance);
        }

        internal void RefreshDesktopTheme()
        {
            _themeCoordinator?.RefreshSystemStyle();
            if (SystemParameters.HighContrast) RefreshPopupGlass();
        }

        private void OnPopupSystemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast))
                _themeCoordinator?.RefreshSystemStyle();
            if (e.PropertyName == nameof(SystemParameters.HighContrast))
                RefreshPopupGlass();
        }

        private void RefreshPopupGlass()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(RefreshPopupGlass);
                return;
            }

            var theme = SettingsGlassPalette.ResolveSurfaceTheme(_lastExtractedArtwork, followCardPolarity: false);
            var current = (theme.Surface, theme.Accent, theme.IsDark, SystemParameters.HighContrast);
            if (_publishedPopup == current && !current.HighContrast) return;
            _publishedPopup = current;
            SettingsGlassPalette.ApplyWorkspace(Resources, theme.Surface, theme.Accent, theme.IsDark, current.HighContrast);
        }

        /// <summary>
        /// 将打包在单文件资源流中的 Inter / Noto Sans SC 字体一次性释放到 <c>%LOCALAPPDATA%\AFMediaBar\Fonts</c>，
        /// 让 DirectWrite 以文件内存映射（共享页缓存）加载 19.3 MB CJK 字库，避免 <c>pack://</c> 流在私有堆中重复驻留 25–45 MB；
        /// 若磁盘写入受阻则无缝回退到 <see cref="AppearanceSettings.CreateFontFamily"/>。
        /// Extracts bundled Inter and Noto Sans SC font resources once to <c>%LOCALAPPDATA%\AFMediaBar\Fonts</c> so DirectWrite
        /// memory-maps the 19.3 MB CJK font files instead of duplicating them in private heap, falling back safely to pack:// URIs.
        /// </summary>
        private static FontFamily CreateRuntimeFontFamily(string familySource)
        {
            if (string.IsNullOrWhiteSpace(familySource))
                return SystemFonts.MessageFontFamily;

            const string packFontPrefix = "pack://application:,,,/Resources/Fonts/";
            if (!familySource.Contains(packFontPrefix, StringComparison.OrdinalIgnoreCase))
                return AppearanceSettings.CreateFontFamily(familySource);

            var diskBaseUri = EnsureBundledFontsExtracted();
            if (diskBaseUri is null)
                return AppearanceSettings.CreateFontFamily(familySource);

            string rewritten = familySource.Replace(packFontPrefix, "./", StringComparison.OrdinalIgnoreCase);
            return new FontFamily(diskBaseUri, rewritten);
        }

        internal static bool SameFontContent(System.IO.Stream resource, System.IO.Stream cached)
        {
            if (!resource.CanSeek || resource.Length == 0 || resource.Length != cached.Length) return false;
            Span<byte> expected = stackalloc byte[4096];
            Span<byte> actual = stackalloc byte[4096];
            var start = resource.Position;
            try
            {
                int read;
                while ((read = resource.Read(expected)) > 0)
                    if (cached.ReadAtLeast(actual[..read], read, throwOnEndOfStream: false) != read ||
                        !expected[..read].SequenceEqual(actual[..read])) return false;
                return true;
            }
            finally { resource.Position = start; }
        }

        private static Uri? EnsureBundledFontsExtracted()
        {
            if (_diskMappedFontsAttempted)
                return _diskMappedFontsBaseUri;

            _diskMappedFontsAttempted = true;
            try
            {
                string fontsDir = System.IO.Path.Combine(SettingsPersistenceService.ResolveDefaultDataDirectory(), "Fonts");
                System.IO.Directory.CreateDirectory(fontsDir);

                foreach (string fileName in BundledFontFileNames)
                {
                    var resourceUri = new Uri($"pack://application:,,,/Resources/Fonts/{fileName}", UriKind.Absolute);
                    var streamInfo = GetResourceStream(resourceUri);
                    if (streamInfo?.Stream is null)
                        return null;

                    using var sourceStream = streamInfo.Stream;
                    string targetPath = System.IO.Path.Combine(fontsDir, fileName);
                    if (System.IO.File.Exists(targetPath))
                    {
                        using var cached = System.IO.File.OpenRead(targetPath);
                        if (SameFontContent(sourceStream, cached))
                            continue;
                    }

                    string tempPath = System.IO.Path.Combine(fontsDir, $"{fileName}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");
                    try
                    {
                        using (var outStream = new System.IO.FileStream(
                            tempPath,
                            System.IO.FileMode.Create,
                            System.IO.FileAccess.Write,
                            System.IO.FileShare.None))
                        {
                            sourceStream.CopyTo(outStream);
                            outStream.Flush(flushToDisk: true);
                        }
                        System.IO.File.Move(tempPath, targetPath, overwrite: true);
                    }
                    catch
                    {
                        try { if (System.IO.File.Exists(tempPath)) System.IO.File.Delete(tempPath); } catch { }
                        return null;
                    }
                }

                string dirWithSlash = fontsDir.EndsWith(System.IO.Path.DirectorySeparatorChar)
                    ? fontsDir
                    : fontsDir + System.IO.Path.DirectorySeparatorChar;
                _diskMappedFontsBaseUri = new Uri(dirWithSlash, UriKind.Absolute);
                return _diskMappedFontsBaseUri;
            }
            catch
            {
                return null;
            }
        }

        private static SolidColorBrush CreateFrozenBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        /// <summary>
        /// 应用未处理异常事件：捕获全局异常以防止应用崩溃。
        /// Application unhandled exception event: catches global exceptions to prevent crashes.
        /// </summary>
        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            // 未处理异常是上报的第一现场：先落盘（含堆栈），再交回 WPF 的默认处理，避免"程序崩了但什么都没有留下"。
            // An unhandled exception is the first thing a report needs: it is written to disk with its stack first, and only then handed back
            // to WPF's default handling, so a crash never leaves nothing behind.
            AppLogService.Current?.CaptureUnhandled("Dispatcher", e.Exception);
            AppLogService.Current?.Flush(TimeSpan.FromSeconds(1));
        }

        /// <summary>
        /// 记录后台线程与未观察任务的异常：它们不会走 Dispatcher，但同样会让程序在半坏状态下运行。
        /// Records background-thread and unobserved-task exceptions: they never reach the dispatcher but still leave the app half broken.
        /// </summary>
        /// <param name="sender">事件来源。/ Event source.</param>
        /// <param name="e">异常参数。/ Exception arguments.</param>
        private static void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            if (e.ExceptionObject is Exception exception)
            {
                AppLogService.Current?.CaptureUnhandled("AppDomain", exception);
                AppLogService.Current?.Flush(TimeSpan.FromSeconds(1));
            }
        }

        /// <summary>记录未被观察的任务异常。/ Records an unobserved task exception.</summary>
        /// <param name="sender">事件来源。/ Event source.</param>
        /// <param name="e">异常参数。/ Exception arguments.</param>
        private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            ThreadPool.QueueUserWorkItem(static error =>
                AppLogService.Current?.CaptureUnhandled("Task", error), e.Exception, preferLocal: false);
            e.SetObserved();
        }

        #endregion
    }
}
