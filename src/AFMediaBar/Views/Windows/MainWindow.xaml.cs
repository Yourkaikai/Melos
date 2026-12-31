using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;
using AFMediaBar.ViewModels.Windows;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Wpf.Ui;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Microsoft.Extensions.DependencyInjection;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Views.Windows
{
    /// <summary>
    /// 隐藏的应用宿主窗口，协调媒体栏模式、托盘入口和任务栏恢复。
    /// Invisible application host coordinating media-bar modes, tray entry points, and taskbar recovery.
    /// </summary>
    public partial class MainWindow : INavigationWindow, ITaskbarWindowHostActions
    {
        public MainWindowViewModel ViewModel { get; }

        /// <summary>
        /// 辅助面板与浮窗全部收起后的空闲等待时长（15 秒）；到期后销毁隐藏缓存的浮窗 HWND 并触发深度内存与大对象堆回收。
        /// Idle timeout (15 seconds) after all auxiliary panels and flyouts close or hide before tearing down cached hidden flyout HWNDs and running a deep memory reclaim.
        /// </summary>
        internal static readonly TimeSpan AuxiliarySurfaceIdleTimeout = TimeSpan.FromSeconds(15);

        private readonly ITaskbarDockService _taskBarService;
        private readonly MediaSessionService _mediaSessionService;
        private readonly AudioControlViewModel _audioControlViewModel;
        private readonly Func<AudioControlFlyoutWindow> _audioControlFlyoutFactory;
        private readonly NativeMouseInputMonitor _mouseInputMonitor;
        private readonly WindowAppearanceService _appearanceService;
        private readonly ScreenBackgroundSampler _screenBackgroundSampler;
        private readonly TaskbarOccupiedAreaService _occupiedAreaService;
        private readonly TaskbarLengthConstraintsService _taskbarLengthConstraints;
        private readonly Func<SettingsWindow> _settingsWindowFactory;
        private readonly GlobalInteractionRouter _interactionRouter;
        private readonly AudioInteractionService _audioInteractionService;
        private readonly AudioMonitorService _audioMonitorService;
        private readonly MediaSourceActivationService _sourceActivationService;
        private readonly SystemMetricsMonitorService _systemMetricsMonitor;
        private readonly Func<TaskbarFullPanelWindow> _fullPanelFactory;
        private readonly IDisplayMonitorService _displayMonitorService;
        private readonly TrackChangeNotificationCoordinator _trackChangeNotificationCoordinator;
        private readonly Func<TrackChangeNotificationWindow> _trackChangeNotificationFactory;
        private readonly ShellTrayIconService _trayIconService;
        private readonly TrayTrackPreview _trayTrackPreview;
        private readonly UpdateService _updateService;
        private readonly DispatcherTimer _taskbarTopologyTimer;
        private readonly DispatcherTimer _auxiliarySurfaceIdleTimer;

        /// <summary>后台剪枝协调器：任务栏宿主订阅它的档位变化，因此这里只做转交，不在宿主里查询电源状态。
        /// The background prune coordinator: the taskbar host subscribes to its level changes, so this field only hands it over and the host never
        /// queries the power state itself.</summary>
        private readonly MemoryPruneCoordinator _memoryPruneCoordinator;
        private readonly List<TaskbarWindow> _taskbarWindows = [];
        private DynamicIslandWindow? _dynamicIslandWindow;
        private SettingsWindow? _settingsWindow;
        private int _settingsOpenRequest;
        private AudioControlFlyoutWindow? _audioControlFlyoutWindow;
        private readonly Dictionary<string, TaskbarFullPanelWindow> _fullPanelWindows = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, long> _fullPanelDismissalPresses = new(StringComparer.OrdinalIgnoreCase);
        private DesktopMusicCardWindow? _desktopMusicCardWindow;
        private TrackChangeNotificationWindow? _trackChangeNotificationWindow;
        private bool _isReclaimingIdleAuxiliarySurfaces;
        private int _taskbarCreatedMessage;
        private int _trayMenuGeneration;
        private bool _isClosing;
        private bool _checkingUserExit;
        private bool _firstRunOnboardingShown;
        private bool _updateCardPresentedThisSession;
        private bool _updateReceivedWhileDark;
        private DispatcherTimer? _firstRunOnboardingTimer;
        private DispatcherTimer? _fullscreenSecondaryCardTimer;
        private FullscreenSecondaryCardState _fullscreenSecondaryCardState = FullscreenSecondaryCardState.Default;
        private bool _lastPrimaryFullscreenDetected;
        private (bool IsConnected, bool IsPlaying)? _lastSecondaryCardSnapshotPlayback;
        private CancellationTokenSource? _taskbarRecoveryCancellation;

        // Explorer 重启并重建任务栏时暂停旧宿主。
        // Pause the old host while an Explorer restart rebuilds the taskbar.
        internal static volatile bool TaskbarEnvironmentRecovering;
        private bool _taskbarCreatedDuringRecovery;

        bool ITaskbarWindowHostActions.IsEnvironmentRecovering => TaskbarEnvironmentRecovering;
        void ITaskbarWindowHostActions.RequestTaskbarHostReload() => RequestTaskbarHostReload();

        /// <summary>
        /// 创建并初始化应用宿主窗口及其基础设施依赖。
        /// Creates the application host window and initializes its infrastructure dependencies.
        /// </summary>
        public MainWindow(
            MainWindowViewModel viewModel,
            ITaskbarDockService taskBarService,
            MediaSessionService mediaSessionService,
            AudioControlViewModel audioControlViewModel,
            Func<AudioControlFlyoutWindow> audioControlFlyoutFactory,
            NativeMouseInputMonitor mouseInputMonitor,
            WindowAppearanceService appearanceService,
            ScreenBackgroundSampler screenBackgroundSampler,
            TaskbarOccupiedAreaService occupiedAreaService,
            TaskbarLengthConstraintsService taskbarLengthConstraints,
            Func<SettingsWindow> settingsWindowFactory,
            GlobalInteractionRouter interactionRouter,
            AudioInteractionService audioInteractionService,
            AudioMonitorService audioMonitorService,
            MediaSourceActivationService sourceActivationService,
            SystemMetricsMonitorService systemMetricsMonitor,
            Func<TaskbarFullPanelWindow> fullPanelFactory,
            IDisplayMonitorService displayMonitorService,
            TrackChangeNotificationCoordinator trackChangeNotificationCoordinator,
            Func<TrackChangeNotificationWindow> trackChangeNotificationFactory,
            ShellTrayIconService trayIconService,
            MemoryPruneCoordinator memoryPruneCoordinator,
            UpdateService updateService)
        {
            ViewModel = viewModel;
            DataContext = this;

            _taskBarService = taskBarService;
            _mediaSessionService = mediaSessionService;
            _audioControlViewModel = audioControlViewModel;
            _audioControlFlyoutFactory = audioControlFlyoutFactory;
            _mouseInputMonitor = mouseInputMonitor;
            _appearanceService = appearanceService;
            _screenBackgroundSampler = screenBackgroundSampler;
            _occupiedAreaService = occupiedAreaService;
            _taskbarLengthConstraints = taskbarLengthConstraints;
            _settingsWindowFactory = settingsWindowFactory;
            _interactionRouter = interactionRouter;
            _audioInteractionService = audioInteractionService;
            _audioMonitorService = audioMonitorService;
            _sourceActivationService = sourceActivationService;
            _systemMetricsMonitor = systemMetricsMonitor;
            _fullPanelFactory = fullPanelFactory;
            _displayMonitorService = displayMonitorService;
            _trackChangeNotificationCoordinator = trackChangeNotificationCoordinator;
            _trackChangeNotificationFactory = trackChangeNotificationFactory;
            _trayIconService = trayIconService;
            _memoryPruneCoordinator = memoryPruneCoordinator;
            _updateService = updateService;

            // Shell 可能在 TaskbarCreated 之后才稍晚创建副任务栏，而且切换 Windows 的“在所有显示器上显示任务栏”不会改变显示器列表。
            // 这个低成本监视只比较句柄、不观察任务栏矩形，因此能补齐拓扑，又不会让自动隐藏动画触发宿主重建。
            // Shell may create a secondary taskbar slightly after TaskbarCreated, and toggling Windows' "show taskbar on all displays" does not change
            // the monitor list. This inexpensive handle-only watcher repairs that topology without observing taskbar rectangles, so auto-hide motion
            // never triggers a host rebuild.
            _taskbarTopologyTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _taskbarTopologyTimer.Tick += (_, _) =>
            {
                if (!_isClosing && !TaskbarEnvironmentRecovering && SettingsManager.Current.WindowMode == WindowMode.Taskbar)
                    ApplyEffectiveTaskbarMonitorChange();
            };
            _auxiliarySurfaceIdleTimer = new DispatcherTimer { Interval = AuxiliarySurfaceIdleTimeout };
            _auxiliarySurfaceIdleTimer.Tick += AuxiliarySurfaceIdleTimer_Tick;

            InitializeComponent();

            // 托盘菜单由 Shell 消息手动打开，没有 PlacementTarget；显式绑定才能让命令保持有效。
            // The tray menu is opened from a Shell message without a PlacementTarget; bind explicitly so commands remain active.
            TrayMenu.DataContext = this;
            ContextMenuHelper.AttachOutsideClickDismissal(TrayMenu);
            _appearanceService.Attach(TrayMenu, this);

            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));

            // 快照事件已在服务内调度到 UI 线程，这里只负责转发给任务栏窗口。
            _mediaSessionService.SnapshotChanged += MediaSessionService_OnSnapshotChanged;
            _trayTrackPreview = new TrayTrackPreview(_trayIconService, _mediaSessionService);
            _trayTrackPreview.SetSuspended(_memoryPruneCoordinator.CurrentLevel >= MemoryPruneLevel.DisplayOff);
            _mediaSessionService.SessionsChanged += MediaSessionService_OnSessionsChanged;

            // 订阅布局设置变更事件
            // Subscribe to layout settings changed event
            SettingsManager.LayoutSettingsChanged += SettingsManager_OnLayoutSettingsChanged;
            SettingsManager.AppearanceSettingsChanged += SettingsManager_OnAppearanceSettingsChanged;
            ApplicationThemeManager.Changed += ApplicationThemeManager_OnChanged;
            SettingsManager.LyricsSettingsChanged += SettingsManager_OnLyricsSettingsChanged;
            SettingsManager.TaskbarExperienceSettingsChanged += SettingsManager_OnTaskbarExperienceSettingsChanged;
            SettingsManager.InteractionSettingsChanged += SettingsManager_OnTaskbarExperienceSettingsChanged;
            SettingsManager.TaskbarTargetMonitorChanged += SettingsManager_OnTaskbarTargetMonitorChanged;
            SettingsManager.DesktopCardSettingsChanged += SettingsManager_OnDesktopCardSettingsChanged;
            _displayMonitorService.MonitorsChanged += DisplayMonitorService_OnMonitorsChanged;
            _trackChangeNotificationCoordinator.NotificationRequested += TrackChangeNotificationCoordinator_OnNotificationRequested;
            _trackChangeNotificationCoordinator.NotificationContentUpdated += TrackChangeNotificationCoordinator_OnNotificationContentUpdated;
            _trackChangeNotificationCoordinator.DismissRequested += TrackChangeNotificationCoordinator_OnDismissRequested;
            _audioControlViewModel.FlyoutToggleRequested += AudioControl_OnFlyoutToggleRequested;
            _audioControlViewModel.TrayContextMenuRequested += AudioControl_OnTrayContextMenuRequested;
            _audioControlViewModel.OutputDeviceMenuRequested += AudioControl_OnOutputDeviceMenuRequested;
            _audioControlViewModel.CurrentAppVolumeMenuRequested += AudioControl_OnCurrentAppVolumeMenuRequested;
            _audioControlViewModel.SettingsOpenRequested += ViewModel_OpenSettingsRequested;
            _mouseInputMonitor.LeftButtonPressed += MouseInputMonitor_OnLeftButtonPressed;
            ViewModel.OpenSettingsRequested += ViewModel_OpenSettingsRequested;
            ViewModel.ExitApplicationRequested += ViewModel_ExitApplicationRequested;
            _updateService.UpdateStateChanged += UpdateService_OnStateChanged;
            UpdateCeremonyCardWindow.CapsuleBannerStateChanged += UpdateCeremonyCardWindow_OnCapsuleBannerStateChanged;
            Translations.LanguageChanged += Translations_OnLanguageChanged;
            _memoryPruneCoordinator.LevelChanged += MemoryPruneCoordinator_LevelChanged;
            ApplyTrayUpdateMenuItem(_updateService.CurrentState);

            // evaluate the initial state once the window is loaded
            Loaded += MainWindow_Loaded;
        }

        #region INavigationWindow methods

        /// <summary>返回导航控件；隐藏宿主不提供页面导航。/ Returns the navigation control; the hidden host does not expose page navigation.</summary>
        public INavigationView GetNavigation() => throw new NotImplementedException();

        /// <summary>尝试导航到页面类型。/ Attempts to navigate to a page type.</summary>
        public bool Navigate(Type pageType) => false;

        /// <summary>设置页面提供器；隐藏宿主不承载页面。/ Sets the page provider; the hidden host does not host pages.</summary>
        public void SetPageService(INavigationViewPageProvider navigationViewPageProvider) =>
            throw new NotImplementedException();

        /// <summary>设置导航服务提供器；隐藏宿主不使用该入口。/ Sets the navigation service provider; unused by the hidden host.</summary>
        public void SetServiceProvider(IServiceProvider serviceProvider) =>
            throw new NotImplementedException();

        /// <summary>显示宿主窗口。/ Shows the host window.</summary>
        public void ShowWindow() => Show();

        /// <summary>关闭宿主窗口。/ Closes the host window.</summary>
        public void CloseWindow() => Close();

        #endregion INavigationWindow methods

        #region Window Controller & others

        /// <summary>协调主窗口关闭和任务栏宿主解挂。/ Coordinates main-window shutdown and taskbar-host detachment.</summary>
        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (e.Cancel)
                return;

            _isClosing = true;
            _memoryPruneCoordinator.BeginExit();
            FocusFlightTransitionWindow.CancelActiveFlight();
            FocusLyricsWindow.CloseCurrent();
            _auxiliarySurfaceIdleTimer.Stop();
            _taskbarTopologyTimer.Stop();
            _fullscreenSecondaryCardTimer?.Stop();
            _fullscreenSecondaryCardTimer = null;
            _firstRunOnboardingTimer?.Stop();
            _firstRunOnboardingTimer = null;
            _taskbarRecoveryCancellation?.Cancel();
            _taskbarRecoveryCancellation = null;
            TaskbarEnvironmentRecovering = false;

            // ContextMenu Popup HWNDs are not Application.Windows entries. Close every
            // menu explicitly before the hidden host begins shutting down.
            TrayMenu.IsOpen = false;
            foreach (var taskbarWindow in _taskbarWindows)
                taskbarWindow.ClosePlayerMenu();
            if (_dynamicIslandWindow is not null)
                _dynamicIslandWindow.ClosePlayerMenu();

            CloseTaskbarWindows();
            CloseIslandWindow();
            CloseAudioControlFlyoutWindow();
            CloseFullPanelWindows();
            CloseDesktopMusicCardWindow();
            CloseTrackChangeNotificationWindow();
        }

        /// <summary>
        /// Raises the closed event.
        /// </summary>
        protected override void OnClosed(EventArgs e)
        {
            _hwndSource?.RemoveHook(WndProc);
            _hwndSource = null;
            base.OnClosed(e);

            _mediaSessionService.SnapshotChanged -= MediaSessionService_OnSnapshotChanged;
            _trayTrackPreview.Dispose();
            _mediaSessionService.SessionsChanged -= MediaSessionService_OnSessionsChanged;
            SettingsManager.LayoutSettingsChanged -= SettingsManager_OnLayoutSettingsChanged;
            SettingsManager.AppearanceSettingsChanged -= SettingsManager_OnAppearanceSettingsChanged;
            ApplicationThemeManager.Changed -= ApplicationThemeManager_OnChanged;
            SettingsManager.LyricsSettingsChanged -= SettingsManager_OnLyricsSettingsChanged;
            SettingsManager.TaskbarExperienceSettingsChanged -= SettingsManager_OnTaskbarExperienceSettingsChanged;
            SettingsManager.InteractionSettingsChanged -= SettingsManager_OnTaskbarExperienceSettingsChanged;
            SettingsManager.TaskbarTargetMonitorChanged -= SettingsManager_OnTaskbarTargetMonitorChanged;
            SettingsManager.DesktopCardSettingsChanged -= SettingsManager_OnDesktopCardSettingsChanged;
            _displayMonitorService.MonitorsChanged -= DisplayMonitorService_OnMonitorsChanged;
            _trackChangeNotificationCoordinator.NotificationRequested -= TrackChangeNotificationCoordinator_OnNotificationRequested;
            _trackChangeNotificationCoordinator.NotificationContentUpdated -= TrackChangeNotificationCoordinator_OnNotificationContentUpdated;
            _trackChangeNotificationCoordinator.DismissRequested -= TrackChangeNotificationCoordinator_OnDismissRequested;
            _audioControlViewModel.FlyoutToggleRequested -= AudioControl_OnFlyoutToggleRequested;
            _audioControlViewModel.TrayContextMenuRequested -= AudioControl_OnTrayContextMenuRequested;
            _audioControlViewModel.OutputDeviceMenuRequested -= AudioControl_OnOutputDeviceMenuRequested;
            _audioControlViewModel.CurrentAppVolumeMenuRequested -= AudioControl_OnCurrentAppVolumeMenuRequested;
            _audioControlViewModel.SettingsOpenRequested -= ViewModel_OpenSettingsRequested;
            _mouseInputMonitor.LeftButtonPressed -= MouseInputMonitor_OnLeftButtonPressed;
            ViewModel.OpenSettingsRequested -= ViewModel_OpenSettingsRequested;
            ViewModel.ExitApplicationRequested -= ViewModel_ExitApplicationRequested;
            _updateService.UpdateStateChanged -= UpdateService_OnStateChanged;
            UpdateCeremonyCardWindow.CapsuleBannerStateChanged -= UpdateCeremonyCardWindow_OnCapsuleBannerStateChanged;
            Translations.LanguageChanged -= Translations_OnLanguageChanged;
            _memoryPruneCoordinator.LevelChanged -= MemoryPruneCoordinator_LevelChanged;
            // Make sure that closing this window will begin the process of closing the application.
            Application.Current.Shutdown();
        }

        private HwndSource? _hwndSource;

        /// <summary>初始化主窗口消息钩子和 TaskbarCreated 注册。/ Initializes the main-window hook and TaskbarCreated registration.</summary>
        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            if (PresentationSource.FromDependencyObject(this) is HwndSource source)
            {
                _hwndSource = source;
                source.AddHook(WndProc);
            }
            _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg is 0x0320 or 0x031A or 0x0015 && !_isClosing)
                (Application.Current as App)?.RefreshDesktopTheme();

            if (msg == 0x001D && !_isClosing) // WM_FONTCHANGE
            {
                InstalledPlayerFonts.Invalidate();
                Dispatcher.BeginInvoke(() =>
                {
                    if (!_isClosing)
                        App.Services.GetService<AFMediaBar.ViewModels.Pages.AppearanceViewModel>()?.RefreshInstalledFonts();
                }, DispatcherPriority.Background);
            }
            if (_taskbarCreatedMessage != 0 && msg == _taskbarCreatedMessage && !_isClosing)
            {
                // Explorer also owns the system media-session notifications. Recover
                // those in both display modes, outside the native message callback.
                Dispatcher.InvokeAsync(() =>
                {
                    if (!_isClosing)
                        _mediaSessionService.ReconnectSystemSessions();
                }, DispatcherPriority.Background);
                _displayMonitorService.Refresh();
                // The topology watcher may have already restored the capsule by the time
                // this broadcast reaches us. Keep matching hosts through the stability check.
                _occupiedAreaService.InvalidateCache();
                if (_taskbarRecoveryCancellation != null) _taskbarCreatedDuringRecovery = true;
                else RequestTaskbarEnvironmentRecovery(preserveMatchingHosts: true);
                handled = true;
            }
            else if (msg == WM_DISPLAYCHANGE)
            {
                RefreshTaskbarGeometry();
            }
            else if (TaskbarHostMessagePolicy.IsEnvironmentChange(msg) ||
                     msg == TaskbarHostMessagePolicy.WmSettingChange && wParam == TaskbarHostMessagePolicy.SpiSetWorkArea)
            {
                RefreshTaskbarGeometry();
            }
            return IntPtr.Zero;
        }

        /// <summary>
        /// 任务栏环境稳定后重新绑定失效的宿主，手动重载时重建全部窗口。
        /// Rebinds stale hosts after the shell stabilizes. An explicit reload replaces all hosts.
        /// </summary>
        private void RefreshTaskbarGeometry()
        {
            if (_isClosing) return;
            _occupiedAreaService.InvalidateCache();
            _displayMonitorService.Refresh();
        }

        internal void RequestTaskbarEnvironmentRecovery(bool preserveMatchingHosts)
        {
            if (_isClosing || SettingsManager.Current.WindowMode != WindowMode.Taskbar)
                return;

            if (TaskbarEnvironmentRecovering || (preserveMatchingHosts && _taskbarRecoveryCancellation != null))
                return;

            // A single screen can lose its taskbar while the other screen is still in use.
            // Only a forced reload takes precedence over a repair already in flight.
            if (!preserveMatchingHosts)
            {
                TaskbarEnvironmentRecovering = true;
                foreach (var taskbarWindow in _taskbarWindows)
                    taskbarWindow.SuspendForEnvironmentRecovery();
            }

            var previous = _taskbarRecoveryCancellation;
            _taskbarRecoveryCancellation = new CancellationTokenSource();
            previous?.Cancel();

            _ = RecoverTaskbarEnvironmentAsync(_taskbarRecoveryCancellation, preserveMatchingHosts);
        }

        /// <summary>
        /// 从托盘或媒体栏菜单请求安全重建任务栏宿主。
        /// Requests a safe taskbar-host rebuild from the tray or media-bar menu.
        /// </summary>
        internal void RequestTaskbarHostReload()
        {
            if (_isClosing || SettingsManager.Current.WindowMode != WindowMode.Taskbar)
                return;

            TrayMenu.IsOpen = false;
            RefreshTaskbarGeometry();
            RequestTaskbarEnvironmentRecovery(preserveMatchingHosts: false);
        }

        private async Task RecoverTaskbarEnvironmentAsync(CancellationTokenSource recovery, bool preserveMatchingHosts)
        {
            var stableSamples = 0;
            string? previousSignature = null;
            var recreated = false;
            try
            {
                for (var attempt = 0; attempt < TaskbarRecoveryPolicy.MaximumAttempts; attempt++)
                {
                    await Task.Delay(TaskbarRecoveryPolicy.GetDelay(attempt), recovery.Token);
                    if (recovery.IsCancellationRequested || !ReferenceEquals(recovery, _taskbarRecoveryCancellation) ||
                        _isClosing || SettingsManager.Current.WindowMode != WindowMode.Taskbar)
                        return;

                    if (!TryGetStableTaskbarEnvironmentSignature(out var signature))
                    {
                        stableSamples = 0;
                        continue;
                    }

                    stableSamples = string.Equals(signature, previousSignature, StringComparison.Ordinal)
                        ? stableSamples + 1
                        : 1;
                    previousSignature = signature;
                    if (stableSamples < TaskbarRecoveryPolicy.RequiredStableSamples)
                        continue;

                    if (recovery.IsCancellationRequested || !ReferenceEquals(recovery, _taskbarRecoveryCancellation))
                        return;
                    if (!preserveMatchingHosts)
                        CloseTaskbarWindows(preserveMovedPanels: true);
                    if (recovery.IsCancellationRequested || !ReferenceEquals(recovery, _taskbarRecoveryCancellation))
                        return;
                    ReconcileTaskbarWindows();
                    recreated = true;
                    return;
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                if (ReferenceEquals(_taskbarRecoveryCancellation, recovery))
                {
                    _taskbarRecoveryCancellation = null;
                    TaskbarEnvironmentRecovering = false;
                    if (!preserveMatchingHosts)
                    {
                        foreach (var taskbarWindow in _taskbarWindows)
                        {
                            if (recreated)
                                taskbarWindow.RefreshPlacementAfterRecovery();
                            else
                                taskbarWindow.ResumeAfterEnvironmentRecovery();
                        }
                    }
                    if (_taskbarCreatedDuringRecovery)
                    {
                        _taskbarCreatedDuringRecovery = false;
                        _ = Dispatcher.InvokeAsync(() => RequestTaskbarEnvironmentRecovery(preserveMatchingHosts: true), DispatcherPriority.Background);
                    }
                }
                recovery.Dispose();
            }
        }

        private bool TryGetStableTaskbarEnvironmentSignature(out string signature)
        {
            var entries = new List<string>();
            foreach (var target in ResolveEffectiveTaskbarTargets())
            {
                var handle = target.Handle;
                if (handle == IntPtr.Zero ||
                    !_taskBarService.TryGetTaskbarRect(handle, out var rect) ||
                    rect.Right <= rect.Left || rect.Bottom <= rect.Top)
                {
                    continue;
                }

                var dpi = GetDpiForWindow(handle);
                if (dpi == 0)
                    continue;

                entries.Add($"{handle.ToInt64():X}:{rect.Left},{rect.Top},{rect.Right},{rect.Bottom}:{dpi}");
            }

            signature = string.Join("|", entries.Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal));
            return entries.Count > 0;
        }

        #endregion

        /// <summary>
        /// Recreates the local taskbar host, for example after Explorer replaces the tray.
        /// </summary>
        public void RecreateTaskbarWindow() => ApplyEffectiveTaskbarMonitorChange();

        private void CloseTaskbarWindows(bool preserveMovedPanels = false)
        {
            // A detached panel owns its screen position. Only a taskbar rebuild
            // preserves it; app shutdown and mode switches still close all panels.
            CloseFullPanelWindows(preserveMovedPanels);
            // 先清除共享引用，避免重入的媒体回调访问已被 Explorer 或 Close() 销毁 HWND 的窗口。
            // Clear the published reference first so reentrant media callbacks cannot target
            // a Window whose HWND has already been destroyed by Explorer or Close().
            var taskbarWindows = _taskbarWindows.ToArray();
            _taskbarWindows.Clear();
            if (taskbarWindows.Length == 0)
                return;

            foreach (var taskbarWindow in taskbarWindows)
                CloseTaskbarWindow(taskbarWindow);
        }

        private void CloseTaskbarWindow(TaskbarWindow taskbarWindow)
        {
            taskbarWindow.OpenFullPanelRequested -= TaskbarWindow_OpenFullPanelRequested;
            taskbarWindow.MediaControl.OpenFullscreenLyricsRequested -= Capsule_OpenFullscreenLyricsRequested;
            taskbarWindow.HasOpenPanel = null;
            taskbarWindow.CanTeachCapsule = null;
            taskbarWindow.OtherFlyoutOpen = null;
            taskbarWindow.SessionsMenuRefreshing -= TaskbarWindow_SessionsMenuRefreshing;
            taskbarWindow.ConnectionGuideRequested -= Player_ConnectionGuideRequested;
            taskbarWindow.CompactFlyoutVisibilityChanged -= TaskbarWindow_CompactFlyoutVisibilityChanged;
            taskbarWindow.UpdateOverlayRestoreRequested -= CapsuleUpdateOverlay_RestoreRequested;
            taskbarWindow.SuspendForEnvironmentRecovery();
            try
            {
                taskbarWindow.Close();
            }
            catch (InvalidOperationException)
            {
                // A shutdown or display change may already have retired this HWND.
            }
        }

        private void MediaSessionService_OnSnapshotChanged(object? sender, MediaSnapshot snapshot)
        {
            if (_isClosing)
                return;

            foreach (var taskbarWindow in _taskbarWindows)
                taskbarWindow.ApplyMediaSessionSnapshot(snapshot);
            _dynamicIslandWindow?.ApplyMediaSessionSnapshot(snapshot);

            var playbackState = (snapshot.IsConnected, snapshot.IsPlaying);
            bool playbackTransitioned = _lastSecondaryCardSnapshotPlayback != playbackState;
            _lastSecondaryCardSnapshotPlayback = playbackState;

            var cardSettings = SettingsManager.Current.DesktopCard;
            if (playbackTransitioned &&
                cardSettings.AutoShowOnSecondaryWhenPrimaryFullscreen &&
                snapshot.IsConnected && snapshot.IsPlaying &&
                !cardSettings.IsOpen && !_fullscreenSecondaryCardState.IsAutoShown)
            {
                EvaluateFullscreenSecondaryCard();
            }
        }

        private void MediaSessionService_OnSessionsChanged(IReadOnlyList<MediaSessionOption> options)
        {
            if (_isClosing)
                return;

            // 运行中播放器诊断涉及进程与 WASAPI 枚举，仅在打开菜单、面板或设置页时按需执行，避免后台会话抖动触发扫描。
            // Unconnected-player diagnostics enumerate processes and WASAPI sessions; run them strictly on demand (menu/panel/settings open) instead of on background session changes.
            IReadOnlyList<UnconnectedPlayerDiagnostic> emptyDiagnostics = Array.Empty<UnconnectedPlayerDiagnostic>();
            foreach (var taskbarWindow in _taskbarWindows)
            {
                if (taskbarWindow.ContextMenu?.IsOpen == true)
                    RefreshTaskbarSessionDiagnostics(taskbarWindow);
                else
                    taskbarWindow.ApplySessions(options, emptyDiagnostics);
            }
            if (_dynamicIslandWindow?.PlayerMenu.IsOpen == true)
                RefreshIslandSessionDiagnostics();
            else
                _dynamicIslandWindow?.ApplySessions(options, emptyDiagnostics);
            if (TrayMenu.IsOpen) RefreshTraySessionDiagnostics();
            else ApplyTraySessions(options, emptyDiagnostics);
        }

        private void ApplyTraySessions(
            IReadOnlyList<MediaSessionOption> options,
            IReadOnlyList<UnconnectedPlayerDiagnostic>? diagnostics = null)
        {
            MediaSourceMenu.Populate(TraySessionsMenuItem, options, diagnostics,
                ViewModel.SelectMediaSessionCommand, ViewModel.ReconnectMediaSessionCommand,
                playerId => OpenConnectionGuide(playerId));
        }

        /// <summary>
        /// 处理布局设置变更事件：应用新的窗口模式和布局方向。
        /// Handle layout settings changed event: apply new window mode and layout orientation.
        /// </summary>
        private void SettingsManager_OnLayoutSettingsChanged(object? sender, LayoutSettingsChangedEventArgs e)
        {
            // 在 UI 线程上执行布局更新
            // Execute layout update on UI thread
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosing)
                    return;

                if (e.WindowMode != SettingsManager.Current.WindowMode) return;
                ActivateWindowMode(e.WindowMode);
                foreach (var taskbarWindow in _taskbarWindows)
                    taskbarWindow.ApplyLayoutSettings(e.WindowMode, e.OrientationMode);
                _dynamicIslandWindow?.ApplyLayoutSettings(e.OrientationMode);
                _dynamicIslandWindow?.ApplyAppearanceSettings();
            });
        }

        private void SettingsManager_OnAppearanceSettingsChanged(object? sender, AppearanceSettingsChangedEventArgs e)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosing)
                    return;

                    foreach (var panel in _fullPanelWindows.Values) panel.RefreshAccent();
                _desktopMusicCardWindow?.RefreshAccent();
                foreach (var taskbarWindow in _taskbarWindows)
                    taskbarWindow.ApplyAppearanceSettings();
                _dynamicIslandWindow?.ApplyAppearanceSettings();
            });
        }

        private void SettingsManager_OnLyricsSettingsChanged(object? sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosing)
                    return;

                var snapshot = _mediaSessionService.CurrentSnapshot ?? MediaSnapshot.Disconnected;
                foreach (var taskbarWindow in _taskbarWindows)
                    taskbarWindow.ApplySnapshot(snapshot);
                _dynamicIslandWindow?.ApplySnapshot(snapshot);
            });
        }

        private void ActivateWindowMode(WindowMode mode)
        {
            if (_dynamicIslandWindow is { } active &&
                (mode != WindowMode.DynamicIsland || active.IsBall != (SettingsManager.Current.CapsulePlacement == CapsuleHost.Ball)))
                CloseIslandWindow();
            if (mode == WindowMode.DynamicIsland)
            {
                _taskbarRecoveryCancellation?.Cancel();
                _taskbarRecoveryCancellation = null;
                TaskbarEnvironmentRecovering = false;
                if (_taskbarWindows.Count > 0) CloseTaskbarWindows();
                if (_dynamicIslandWindow is null)
                {
                    _dynamicIslandWindow = App.Services.GetRequiredService<DynamicIslandWindow>();
                    _dynamicIslandWindow.TrayAudioMenuVisibilityChanged += DynamicIslandWindow_TrayAudioMenuVisibilityChanged;
                    _dynamicIslandWindow.ConnectionGuideRequested += Player_ConnectionGuideRequested;
                    _dynamicIslandWindow.PlayerMenu.Opened += IslandMenu_Opened;
                    _dynamicIslandWindow.UpdateOverlayRestoreRequested += CapsuleUpdateOverlay_RestoreRequested;
                    _dynamicIslandWindow.MediaControl.OpenFullscreenLyricsRequested += Capsule_OpenFullscreenLyricsRequested;
                }
                _dynamicIslandWindow.ApplyLayoutSettings(SettingsManager.Current.LayoutOrientationMode);
                _dynamicIslandWindow.ApplyAppearanceSettings();
                _dynamicIslandWindow.ApplySessions(
                    _mediaSessionService.CurrentSessionOptions,
                    Array.Empty<UnconnectedPlayerDiagnostic>());
                _dynamicIslandWindow.Show();
                SyncFullscreenSecondaryCardWatcher();
                _dynamicIslandWindow.RefreshFullscreen(_displayMonitorService);
                if (_mediaSessionService.CurrentSnapshot is { } islandSnapshot)
                    _dynamicIslandWindow.ApplySnapshot(islandSnapshot);
                if (UpdateCeremonyCardWindow.CurrentCapsuleBannerState.IsActive)
                    _dynamicIslandWindow.ApplyUpdateOverlay(UpdateCeremonyCardWindow.CurrentCapsuleBannerState);
                return;
            }

            if (_taskbarWindows.Count == 0)
                ReconcileTaskbarWindows();
        }

        private void CloseIslandWindow()
        {
            if (_dynamicIslandWindow is { } closingIsland)
            {
                _dynamicIslandWindow = null;
                SyncFullscreenSecondaryCardWatcher();
                CloseFullPanelWindows();
                closingIsland.TrayAudioMenuVisibilityChanged -= DynamicIslandWindow_TrayAudioMenuVisibilityChanged;
                closingIsland.ConnectionGuideRequested -= Player_ConnectionGuideRequested;
                closingIsland.PlayerMenu.Opened -= IslandMenu_Opened;
                closingIsland.UpdateOverlayRestoreRequested -= CapsuleUpdateOverlay_RestoreRequested;
                closingIsland.MediaControl.OpenFullscreenLyricsRequested -= Capsule_OpenFullscreenLyricsRequested;
                closingIsland.Close();
            }
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            // The media bar lives in the docked TaskbarWindow; keep this window as an invisible host.
            Visibility = Visibility.Collapsed;

            _displayMonitorService.Refresh();
            ActivateWindowMode(SettingsManager.Current.WindowMode);
            SyncDesktopMusicCardWindow(SettingsManager.Current.DesktopCard, onStartup: true);
            SyncFullscreenSecondaryCardWatcher();
            if (SettingsManager.Current.DesktopCard.AutoShowOnSecondaryWhenPrimaryFullscreen)
                EvaluateFullscreenSecondaryCard();
            if (_memoryPruneCoordinator.CurrentLevel < MemoryPruneLevel.DisplayOff)
                _taskbarTopologyTimer.Start();
            var isFirstRun = App.Services.GetService<SettingsPersistenceService>() is { IsFirstRun: true };
            if (ConnectionPanelStatePolicy.ShouldShowFirstRunOnboardingCard(isFirstRun, _firstRunOnboardingShown))
            {
                ScheduleFirstRunOnboardingCard();
            }
        }

        private void TrackChangeNotificationCoordinator_OnNotificationRequested(
            object? sender,
            TrackChangeNotificationRequest request)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosing || _memoryPruneCoordinator.CurrentLevel >= MemoryPruneLevel.DisplayOff)
                    return;

                _trackChangeNotificationWindow ??= CreateTrackChangeNotificationWindow();
                var anchor = request.Settings.Position == TrackChangeNotificationPosition.Capsule
                    ? _taskbarWindows.Select(window => window.GetNotificationAnchor(request.Monitor)).FirstOrDefault(rect => rect.HasValue)
                    : null;
                if (request.Settings.Position == TrackChangeNotificationPosition.Capsule && anchor is null &&
                    _dynamicIslandWindow is { IsVisible: true, Opacity: > 0 } island)
                {
                    var bounds = AFMediaBar.Components.TaskBarMediaControl.GetScreenBounds(island).ToRect();
                    if (bounds.Width > 0 && request.Monitor.MonitorArea.Contains(new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2)))
                        anchor = bounds;
                }
                _trackChangeNotificationWindow.ShowNotification(request, anchor);
                RefreshAuxiliarySurfaceIdleTimer();
            });
        }

        private void ApplicationThemeManager_OnChanged(ApplicationTheme theme, Color accent)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosing)
                    return;
                foreach (var taskbarWindow in _taskbarWindows)
                    taskbarWindow.ApplyAppearanceSettings();
                _dynamicIslandWindow?.ApplyAppearanceSettings();
            }, DispatcherPriority.Background);
        }

        private void TrackChangeNotificationCoordinator_OnDismissRequested(object? sender, EventArgs e) =>
            Dispatcher.BeginInvoke(() => _trackChangeNotificationWindow?.HideImmediately());

        private void TrackChangeNotificationCoordinator_OnNotificationContentUpdated(
            object? sender,
            MediaSnapshot snapshot) =>
            Dispatcher.BeginInvoke(() => _trackChangeNotificationWindow?.UpdateSnapshot(snapshot));

        private void TrackChangeNotificationWindow_Closed(object? sender, EventArgs e)
        {
            if (sender is not TrackChangeNotificationWindow window)
                return;

            window.IsVisibleChanged -= AuxiliaryFlyout_IsVisibleChanged;
            window.Closed -= TrackChangeNotificationWindow_Closed;
            if (ReferenceEquals(window, _trackChangeNotificationWindow))
                _trackChangeNotificationWindow = null;

            if (_isReclaimingIdleAuxiliarySurfaces || _isClosing)
                return;

            // 通知窗口每一首歌都会关闭一次，而它刚显示过一张封面位图：关掉之后做一遍温和回收（后台 GC，不碰工作集），
            // 由剪枝协调器自己的 5 秒节流保证不会变成"每首歌一次 GC 风暴"。
            // The notification window closes once per track and it has just shown a cover bitmap, so a gentle reclaim follows it — a background
            // collection that leaves the working set alone — with the coordinator's own five-second throttle keeping it from becoming a collection per
            // track.
            _memoryPruneCoordinator.RequestTrim(MemoryTrimTrigger.PanelClosed);
            RefreshAuxiliarySurfaceIdleTimer();
        }

        private void SettingsManager_OnTaskbarTargetMonitorChanged(object? sender, EventArgs e) =>
            Dispatcher.BeginInvoke(() => ApplyEffectiveTaskbarMonitorChange());

        private void DisplayMonitorService_OnMonitorsChanged(object? sender, EventArgs e) =>
            Dispatcher.BeginInvoke(() =>
            {
                ApplyEffectiveTaskbarMonitorChange();
                if (SettingsManager.Current.DesktopCard.AutoShowOnSecondaryWhenPrimaryFullscreen ||
                    _fullscreenSecondaryCardState.IsAutoShown)
                {
                    EvaluateFullscreenSecondaryCard();
                }
            });

        private void ApplyEffectiveTaskbarMonitorChange()
        {
            if (_isClosing || TaskbarEnvironmentRecovering || SettingsManager.Current.WindowMode != WindowMode.Taskbar)
                return;

            // Compare the actual attachments, not just the last shell signature. A
            // child can close independently, or a recovery attempt can time out.
            if (!TaskbarRecoveryPolicy.NeedsRebuild(ResolveEffectiveTaskbarTargets(),
                    _taskbarWindows.Select(window => window.HostBinding).ToArray()))
                return;

            RequestTaskbarEnvironmentRecovery(preserveMatchingHosts: true);
        }

        private TaskbarRecoveryPolicy.Target[] ResolveEffectiveTaskbarTargets()
        {
            var targets = TaskbarRecoveryPolicy.ResolveTargets(ResolveTaskbarTargetDeviceIds(),
                deviceId => _taskBarService.GetSelectedTaskbarHandle(deviceId, out _));
            var monitors = _displayMonitorService.GetMonitors();
            for (int i = 0; i < targets.Length; i++)
            {
                var handle = targets[i].Handle;
                if (!_taskBarService.TryGetTaskbarRect(handle, out var tray)) continue;
                var bounds = _taskBarService.GetTaskbarMonitorBounds(handle, tray);
                if (monitors.FirstOrDefault(m => m.MonitorArea == bounds) is { } owner)
                    targets[i] = new(owner.DeviceId, handle);
            }
            return targets;
        }

        private IReadOnlyList<string> ResolveTaskbarTargetDeviceIds() =>
            TaskbarTargetPolicy.ResolveDeviceIds(
                _displayMonitorService.GetMonitors(),
                SettingsManager.Current.TaskbarTargetMonitorDeviceIds,
                SettingsManager.Current.TaskbarTargetMonitorDeviceId);

        private async void AudioControl_OnFlyoutToggleRequested(TrayIconBounds? bounds, long press)
        {
            if (_isClosing)
                return;

            foreach (var window in _taskbarWindows) window.DismissCapsuleGuide();
            var flyout = GetOrCreateAudioControlFlyout();
            await flyout.ToggleAsync(bounds, press);
            RefreshAuxiliarySurfaceIdleTimer();
        }

        /// <summary>
        /// 在当前显示模式下打开锚定托盘图标的紧凑菜单。 / Opens the tray-anchored compact menu in the active display mode.
        /// </summary>
        private async void AudioControl_OnOutputDeviceMenuRequested(TrayIconBounds? bounds, long press) =>
            await ShowTrayCompactMenuAsync(TaskbarCompactFlyoutMode.OutputDevice, bounds, press);

        /// <inheritdoc cref="AudioControl_OnOutputDeviceMenuRequested" />
        private async void AudioControl_OnCurrentAppVolumeMenuRequested(TrayIconBounds? bounds, long press) =>
            await ShowTrayCompactMenuAsync(TaskbarCompactFlyoutMode.Volume, bounds, press);

        private async Task ShowTrayCompactMenuAsync(TaskbarCompactFlyoutMode mode, TrayIconBounds? bounds, long press)
        {
            if (_isClosing) return;
            if (_dynamicIslandWindow is { IsVisible: true } island)
                await island.ToggleTrayAudioMenuAsync(mode, bounds, press);
            else if (_taskbarWindows.FirstOrDefault() is { } taskbar)
                await taskbar.ShowCompactMenuAsync(mode, bounds, press);
            else
                await GetOrCreateAudioControlFlyout().ToggleAsync(bounds, press);
        }

        private void SettingsManager_OnTaskbarExperienceSettingsChanged(object? sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosing) return;
                foreach (var taskbarWindow in _taskbarWindows)
                    taskbarWindow.ApplyExperienceSettings();
                if (SettingsManager.Current.WindowMode == WindowMode.Taskbar &&
                    SettingsManager.Current.TaskbarExperience.FloatingCapsuleEnabled)
                {
                    if (_taskbarWindows.Count == 0) ReconcileTaskbarWindows();
                    else _taskbarWindows[0].RestoreDesktopCapsule();
                }
                _dynamicIslandWindow?.ApplyLayoutSettings(SettingsManager.Current.LayoutOrientationMode);
            });
        }

        private void ReconcileTaskbarWindows()
        {
            var targets = ResolveEffectiveTaskbarTargets();
            // Shell replacements can suppress Shell_TrayWnd entirely. A parked
            // host owns media routing while the independent capsule is in use.
            if (targets.Length == 0 && SettingsManager.Current.TaskbarExperience.FloatingCapsuleEnabled &&
                _displayMonitorService.ResolveFixedMonitor(null) is { } fallback)
                targets = [new(fallback.DeviceId, IntPtr.Zero)];
            var previous = _taskbarWindows.ToArray();
            var bindings = previous.Select(window => window.HostBinding).ToArray();
            var matches = TaskbarRecoveryPolicy.MatchHosts(targets, bindings);

            // Remove stale references before Close can dispatch another media callback.
            _taskbarWindows.Clear();
            foreach (int index in matches)
                if (index >= 0) _taskbarWindows.Add(previous[index]);

            for (int i = 0; i < previous.Length; i++)
            {
                if (matches.Contains(i)) continue;
                var id = bindings[i].DeviceId;
                _fullPanelDismissalPresses.Remove(id);
                if (_fullPanelWindows.TryGetValue(id, out var panel) && !panel.HasMovablePanel)
                    panel.Close();
                CloseTaskbarWindow(previous[i]);
            }

            bool needsRefresh = false;
            for (int i = 0; i < targets.Length; i++)
            {
                if (matches[i] >= 0) continue;
                var window = CreateTaskbarWindow(targets[i].DeviceId);
                _taskbarWindows.Insert(i, window);
                window.ApplyAppearanceSettings();
                window.ApplySessions(_mediaSessionService.CurrentSessionOptions, Array.Empty<UnconnectedPlayerDiagnostic>());
                if (_mediaSessionService.CurrentSnapshot is { } snapshot)
                    window.ApplySnapshot(snapshot);
                else
                    needsRefresh = true;
            }
            if (needsRefresh) _mediaSessionService.RefreshNow();
            RebindMovedPanels();
            _taskbarWindows.FirstOrDefault()?.RestoreDesktopCapsule();
        }

        private void RebindMovedPanels()
        {
            foreach (var (original, panel) in _fullPanelWindows.ToArray())
            {
                if (!panel.HasMovablePanel) continue;
                TaskbarWindow? OnScreen(string? id) => _taskbarWindows.FirstOrDefault(window =>
                    string.Equals(window.HostMonitorDeviceId, id, StringComparison.OrdinalIgnoreCase));
                var host = OnScreen(original) ?? OnScreen(panel.PinnedMonitorId) ?? _taskbarWindows.FirstOrDefault();
                if (host is not null && !string.Equals(original, host.HostMonitorDeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    // Two original monitors may collapse onto one remaining capsule.
                    // Its own panel wins; never cache a second player for the same host.
                    if (_fullPanelWindows.ContainsKey(host.HostMonitorDeviceId))
                    {
                        panel.Close();
                        continue;
                    }
                    _fullPanelWindows.Remove(original);
                    _fullPanelWindows.Add(host.HostMonitorDeviceId, panel);
                }
                panel.RebindPanelAnchor(host);
            }
        }

        private TaskbarWindow CreateTaskbarWindow(string targetDeviceId)
        {
            var window = new TaskbarWindow(
                _taskBarService,
                targetDeviceId,
                ViewModel,
                this,
                _appearanceService,
                _occupiedAreaService,
                _taskbarLengthConstraints,
                _interactionRouter,
                _audioInteractionService,
                _audioMonitorService,
                _sourceActivationService,
                _systemMetricsMonitor,
                _screenBackgroundSampler,
                _mouseInputMonitor,
                _memoryPruneCoordinator,
                _mediaSessionService,
                App.Services.GetRequiredService<AFMediaBar.Classes.Services.QQMusic.QQMusicFavoriteService>());
            window.OpenFullPanelRequested += TaskbarWindow_OpenFullPanelRequested;
            window.MediaControl.OpenFullscreenLyricsRequested += Capsule_OpenFullscreenLyricsRequested;
            window.OtherFlyoutOpen = () => TrayMenu.IsOpen || _audioControlFlyoutWindow is { IsVisible: true };
            window.CanTeachCapsule = () => !_isClosing && !_firstRunOnboardingShown &&
                _taskbarWindows.FirstOrDefault(w => w.CanAnchorPanel) == window &&
                !_fullPanelWindows.Values.Any(panel => panel.IsVisible);
            window.HasOpenPanel = () => FindFullPanel(window.HostMonitorDeviceId)?.IsVisible == true;
            window.SessionsMenuRefreshing += TaskbarWindow_SessionsMenuRefreshing;
            window.ConnectionGuideRequested += Player_ConnectionGuideRequested;
            window.CompactFlyoutVisibilityChanged += TaskbarWindow_CompactFlyoutVisibilityChanged;
            window.UpdateOverlayRestoreRequested += CapsuleUpdateOverlay_RestoreRequested;
            if (UpdateCeremonyCardWindow.CurrentCapsuleBannerState.IsActive)
                window.ApplyUpdateOverlay(UpdateCeremonyCardWindow.CurrentCapsuleBannerState);
            return window;
        }

        private void Player_ConnectionGuideRequested(object? sender, string? playerId) =>
            OpenConnectionGuide(playerId, sender as Window);

        private void IslandMenu_Opened(object sender, RoutedEventArgs e) =>
            Dispatcher.BeginInvoke(RefreshIslandSessionDiagnostics, DispatcherPriority.Background);

        private void RefreshIslandSessionDiagnostics()
        {
            if (_isClosing || _dynamicIslandWindow is not { PlayerMenu.IsOpen: true } island) return;
            island.ApplySessions(_mediaSessionService.GetSelectableSessionsSnapshot(titlesReady: RefreshIslandSessionDiagnostics),
                _mediaSessionService.GetUnconnectedPlayerDiagnostics(RefreshIslandSessionDiagnostics));
        }

        private void TaskbarWindow_SessionsMenuRefreshing(object? sender, EventArgs e)
        {
            if (_isClosing || sender is not TaskbarWindow taskbarWindow)
                return;

            RefreshTaskbarSessionDiagnostics(taskbarWindow);
        }

        private void RefreshTaskbarSessionDiagnostics(TaskbarWindow taskbarWindow)
        {
            void RefreshMenu()
            {
                if (_isClosing || !taskbarWindow.IsLoaded) return;
                taskbarWindow.ApplySessions(_mediaSessionService.GetSelectableSessionsSnapshot(titlesReady: RefreshMenu),
                    _mediaSessionService.GetUnconnectedPlayerDiagnostics(RefreshMenu));
            }
            RefreshMenu();
        }

        private void Capsule_OpenFullscreenLyricsRequested(object? sender, EventArgs e)
        {
            if (sender is not FrameworkElement capsule) return;

            // Return to Explorer before activating a top-level window. Resolve the monitor
            // after dispatch so a detached or relocated taskbar cannot open on the wrong display.
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosing || !capsule.IsVisible || FocusFlightTransitionWindow.IsFlightActive) return;
                var host = Window.GetWindow(capsule);
                if (host is not (TaskbarWindow { CanAnchorPanel: true } or DynamicIslandWindow { IsVisible: true })) return;

                var monitor = MonitorUtil.GetMonitor(new WindowInteropHelper(host).Handle);
                if (!FocusLyricsWindow.TryActivateExisting(monitor, enterFullscreen: true))
                    FocusLyricsWindow.Open(_mediaSessionService, monitor);
            }, DispatcherPriority.Background);
        }

        private async void TaskbarWindow_OpenFullPanelRequested(object? sender, long mousePressId)
        {
            if (_isClosing || sender is not TaskbarWindow taskbarWindow)
                return;

            var targetDeviceId = taskbarWindow.HostMonitorDeviceId;
            if (ConsumeFullPanelDismissalPress(_fullPanelDismissalPresses, targetDeviceId, mousePressId,
                SettingsManager.Current.Interaction.CloseOnSecondClick))
                return;

            var foreground = GetForegroundWindow();
            var panel = GetOrCreateFullPanel(targetDeviceId);
            await panel.ToggleFromClickAsync(taskbarWindow, targetDeviceId, foreground);
        }

        internal void OpenPanelPreferencesFromSettings(Window settings) =>
            ShowPlayerFromSettings(settings)?.OpenPanelPreferences();

        internal TaskbarFullPanelWindow? ShowPlayerFromSettings(Window settings)
        {
            if (_isClosing) return null;
            var monitor = MonitorUtil.GetMonitor(new WindowInteropHelper(settings).Handle);
            var taskbar = _taskbarWindows.FirstOrDefault(window => window.CanAnchorPanel &&
                string.Equals(window.HostMonitorDeviceId, monitor.deviceId, StringComparison.OrdinalIgnoreCase));
            var panel = GetOrCreateFullPanel(monitor.deviceId);
            if (taskbar is not null && taskbar.GetMediaBarScreenPhysicalBounds().ToRect() is { Width: > 0, Height: > 0 })
                panel.ToggleNearTaskbar(taskbar, monitor.deviceId, showOnly: true);
            else
                panel.ShowAtWorkArea(monitor.workArea, monitor.deviceId);
            return panel;
        }

        internal void OpenConnectionGuideFromSettings(Window? settingsWindow, string? playerId = null) =>
            OpenConnectionGuide(playerId, settingsWindow);

        private void ScheduleFirstRunOnboardingCard()
        {
            _firstRunOnboardingTimer?.Stop();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(850) };
            timer.Tick += (_, _) =>
            {
                if (!_isClosing && (_memoryPruneCoordinator.CurrentLevel >= MemoryPruneLevel.DisplayOff || IsForegroundFullscreenAppActive()))
                {
                    timer.Interval = TimeSpan.FromSeconds(10);
                    return;
                }
                timer.Stop();
                if (ReferenceEquals(_firstRunOnboardingTimer, timer))
                    _firstRunOnboardingTimer = null;

                if (_isClosing || _fullPanelWindows.Values.Any(window => window.IsVisible))
                    return;

                string monitorDeviceId;
                Rect workArea;
                if (_taskbarWindows.FirstOrDefault(window => window.CanAnchorPanel) is { } activeTaskbar)
                {
                    monitorDeviceId = activeTaskbar.HostMonitorDeviceId;
                    workArea = _displayMonitorService.ResolveFixedMonitor(monitorDeviceId)?.WorkArea ?? SystemParameters.WorkArea;
                }
                else
                {
                    var primary = _displayMonitorService.ResolveFixedMonitor(null);
                    monitorDeviceId = primary?.DeviceId ?? string.Empty;
                    workArea = primary?.WorkArea ?? SystemParameters.WorkArea;
                }

                var taskbar = _taskbarWindows.FirstOrDefault(window => window.CanAnchorPanel &&
                    string.Equals(window.HostMonitorDeviceId, monitorDeviceId, StringComparison.OrdinalIgnoreCase));
                var panel = GetOrCreateFullPanel(monitorDeviceId);
                panel.ShowFirstRunOnboardingBanner();
                if (taskbar is not null && taskbar.GetMediaBarScreenPhysicalBounds().ToRect() is { Width: > 0, Height: > 0 })
                    panel.ToggleNearTaskbar(taskbar, monitorDeviceId, showOnly: true);
                else
                    panel.ShowAtWorkArea(workArea, monitorDeviceId);

                _firstRunOnboardingShown = panel.IsVisible;
                AppLogService.Current?.Info("OOBE", "首次启动玻璃卡片引导已展开 / first-run glass onboarding card presented");
            };
            _firstRunOnboardingTimer = timer;
            timer.Start();
        }

        private void OpenConnectionGuide(string? playerId, Window? referenceWindow = null)
        {
            if (_isClosing)
                return;

            string monitorDeviceId;
            Rect workArea;
            if (referenceWindow is not null && new WindowInteropHelper(referenceWindow).Handle is var handle && handle != IntPtr.Zero)
            {
                var monitor = MonitorUtil.GetMonitor(handle);
                monitorDeviceId = monitor.deviceId;
                workArea = monitor.workArea;
            }
            else if (_taskbarWindows.FirstOrDefault(window => window.CanAnchorPanel) is { } activeTaskbar)
            {
                monitorDeviceId = activeTaskbar.HostMonitorDeviceId;
                workArea = _displayMonitorService.ResolveFixedMonitor(monitorDeviceId)?.WorkArea ?? SystemParameters.WorkArea;
            }
            else
            {
                var primary = _displayMonitorService.ResolveFixedMonitor(null);
                monitorDeviceId = primary?.DeviceId ?? string.Empty;
                workArea = primary?.WorkArea ?? SystemParameters.WorkArea;
            }

            var taskbar = _taskbarWindows.FirstOrDefault(window => window.CanAnchorPanel &&
                string.Equals(window.HostMonitorDeviceId, monitorDeviceId, StringComparison.OrdinalIgnoreCase));
            var panel = GetOrCreateFullPanel(monitorDeviceId);
            panel.FocusConnectionGuide(playerId);
            if (taskbar is not null && taskbar.GetMediaBarScreenPhysicalBounds().ToRect() is { Width: > 0, Height: > 0 })
                panel.ToggleNearTaskbar(taskbar, monitorDeviceId, showOnly: true);
            else
                panel.ShowAtWorkArea(workArea, monitorDeviceId);
        }

        private TaskbarFullPanelWindow? FindFullPanel(string targetDeviceId)
        {
            if (_fullPanelWindows.TryGetValue(targetDeviceId, out var panel)) return panel;
            foreach (var moved in _fullPanelWindows.Values)
                if (moved.HasMovablePanel && string.Equals(moved.PinnedMonitorId, targetDeviceId, StringComparison.OrdinalIgnoreCase))
                    return moved;
            return null;
        }

        private TaskbarFullPanelWindow GetOrCreateFullPanel(string? targetDeviceId)
        {
            targetDeviceId ??= string.Empty;
            _auxiliarySurfaceIdleTimer.Stop();
            var panel = FindFullPanel(targetDeviceId);
            if (panel is null)
            {
                using var operation = new UiFreezeWatchdog.Operation("Panel.Create");
                panel = _fullPanelFactory();
                panel.DeactivatingForClose += FullPanelWindow_DeactivatingForClose;
                panel.QuickLaunchRequested += QuickLaunchRequested;
                panel.Closed += FullPanelWindow_Closed;
                _fullPanelWindows[targetDeviceId] = panel;
            }

            return panel;
        }

        private async void QuickLaunchRequested(QuickLaunchEntry entry)
        {
            QuickLaunchResult result;
            try
            {
                result = await _sourceActivationService.LaunchAsync(entry);
            }
            catch (Exception ex)
            {
                AppLogService.Current?.Info("QuickOpen", $"打开音乐软件失败 / launch failed: {entry.DisplayName}: {ex.Message}");
                result = QuickLaunchResult.Failed;
            }
            if (!_isClosing && result != QuickLaunchResult.Success)
                _trayIconService.TryShowNotification(entry.DisplayName, QuickOpenMenuPolicy.DescribeFailure(result));
        }

        // Deactivation may already have started closing the card on mouse-down. Consume the
        // press once, but let mouse-up reverse that close if the user wants the card to stay.
        internal static bool ConsumeFullPanelDismissalPress(Dictionary<string, long> dismissalPresses,
            string target, long pressId, bool closeOnSecondClick) =>
            pressId != 0 && dismissalPresses.Remove(target, out long dismissalPressId) &&
            pressId == dismissalPressId && closeOnSecondClick;

        private void FullPanelWindow_DeactivatingForClose(object? sender, EventArgs e)
        {
            if (sender is not TaskbarFullPanelWindow { TargetMonitorDeviceId: { } target })
                return;

            long pressId = _mouseInputMonitor.ActiveLeftButtonPressId;
            if (pressId != 0)
                _fullPanelDismissalPresses[target] = pressId;
        }

        private void FullPanelWindow_Closed(object? sender, EventArgs e)
        {
            if (sender is TaskbarFullPanelWindow window)
            {
                window.Closed -= FullPanelWindow_Closed;
                window.DeactivatingForClose -= FullPanelWindow_DeactivatingForClose;
                window.QuickLaunchRequested -= QuickLaunchRequested;
                var target = _fullPanelWindows.FirstOrDefault(entry => ReferenceEquals(entry.Value, window)).Key;
                if (target is not null)
                    _fullPanelWindows.Remove(target);

                // 完整层是歌词与封面的另一个消费者，关闭后做一遍温和回收，并在全部辅助浮层静止 60 秒后执行深度回收。
                // The full panel is another consumer of lyrics and artwork: run a gentle reclaim now and arm the 60-second deep idle reclaim.
                if (!_isClosing)
                {
                    _memoryPruneCoordinator.RequestTrim(MemoryTrimTrigger.PanelClosed);
                    RefreshAuxiliarySurfaceIdleTimer();
                }
            }
        }

        private void CloseFullPanelWindows(bool preserveMovedPanels = false)
        {
            _fullPanelDismissalPresses.Clear();
            foreach (var window in _fullPanelWindows.Values.Distinct().ToArray())
                if (!preserveMovedPanels || !window.HasMovablePanel) window.Close();
        }

        internal async void OpenSourceFilterSettings()
        {
            var activation = await OpenSettingsWindow(typeof(Pages.ExtraFeaturesPage));
            if (activation != SettingsActivation.Inactive && _settingsWindow is { } window)
            {
                int request = _settingsOpenRequest;
                _ = window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    if (request == _settingsOpenRequest && window.IsVisible && window.IsActive)
                        window.NavigateToSetting("Media.SourceList.Title");
                }));
            }
        }

        internal void OpenFavoriteSetupSettings() =>
            _ = OpenSettingsWindow(typeof(Pages.ExtraFeaturesPage));

        internal void OpenAboutUpdateSettings() =>
            _ = OpenSettingsWindow(typeof(Pages.AboutPage));

        internal void OpenAllSettings() =>
            _ = OpenSettingsWindow();

        private void ViewModel_OpenSettingsRequested(object? sender, EventArgs e) =>
            _ = OpenSettingsWindow();

        private async void ViewModel_ExitApplicationRequested(object? sender, EventArgs e)
        {
            if (_checkingUserExit || _isClosing || Dispatcher.HasShutdownStarted) return;
            _checkingUserExit = true;
            try
            {
                var store = App.Services.GetRequiredService<SettingsPersistenceService>();
                if (await store.TryPrepareForUserExitAsync(ConfirmUserExitAsync) && !_isClosing && !Dispatcher.HasShutdownStarted)
                {
                    StartupRegistrationService.WaitForNextPlayerLaunch();
                    _memoryPruneCoordinator.BeginExit();
                    Application.Current.Shutdown();
                }
            }
            catch (Exception ex)
            {
                AppLogService.Current?.Warn("Settings", $"Could not prepare to exit: {ex.Message}");
                if (!_isClosing && !Dispatcher.HasShutdownStarted)
                    _trayIconService.TryShowNotification("Melos", Translations.Get("Settings.Exit.Failed"));
            }
            finally { _checkingUserExit = false; }
        }

        private async Task<SettingsPersistenceService.UserExitChoice> ConfirmUserExitAsync(bool pendingRead)
        {
            if (!_isClosing && !Dispatcher.HasShutdownStarted)
            {
                var activation = await OpenSettingsWindow();
                if (_isClosing || Dispatcher.HasShutdownStarted) return SettingsPersistenceService.UserExitChoice.KeepOpen;
                if (activation == SettingsActivation.Foreground && _settingsWindow is { } settings &&
                    SettingsWindow.FindDialogHost(settings) is not null)
                    return await settings.ConfirmUnsavedExitAsync(pendingRead);
                _trayIconService.TryShowNotification("Melos", Translations.Get(
                    activation == SettingsActivation.Foreground ? "Settings.Exit.Busy" : "Settings.Exit.Failed"));
            }
            return SettingsPersistenceService.UserExitChoice.KeepOpen;
        }

        private async Task<SettingsActivation> OpenSettingsWindow(Type? targetPage = null)
        {
            if (_isClosing) return SettingsActivation.Inactive;
            int request = ++_settingsOpenRequest;
            try
            {
                _auxiliarySurfaceIdleTimer.Stop();
                _settingsWindow ??= _settingsWindowFactory();
                _settingsWindow.Closed -= SettingsWindow_Closed;
                _settingsWindow.Closed += SettingsWindow_Closed;
                if (targetPage == typeof(Pages.AboutPage))
                    _settingsWindow.NavigateToAboutPage();
                else if (targetPage is not null)
                    _settingsWindow.OpenPage(targetPage);
                var window = _settingsWindow;
                var input = SettingsActivationGuard.Capture();
                // Show 和从最小化恢复都可能先于 Activate 同步切换焦点。
                // Both Show and restoring a minimized WPF window can switch focus before Activate.
                bool showActivated = window.ShowActivated;
                try
                {
                    if (input.HasValue) window.ShowActivated = false;
                    if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                    window.Show();
                }
                finally
                {
                    if (input.HasValue) window.ShowActivated = showActivated;
                }

                bool Current() => request == _settingsOpenRequest && !_isClosing && ReferenceEquals(window, _settingsWindow) &&
                    !window.Dispatcher.HasShutdownStarted && window.IsVisible && window.WindowState != WindowState.Minimized;
                if (input is { } queue && (queue.IsHung || !await SettingsActivationGuard.CanActivateAsync(
                        () => Current() && SettingsActivationGuard.Capture() == queue, queue.Responsive)))
                    return SettingsActivation.Inactive;
                if (!Current()) return SettingsActivation.Inactive;
                bool activated = window.Activate();
                if (!Current()) return SettingsActivation.Inactive;
                return SettingsActivationGuard.AfterActivation(window.IsActive, activated,
                    new WindowInteropHelper(window).Handle, GetForegroundWindow());
            }
            catch (Exception ex)
            {
                AppLogService.Current?.Warn("Settings", $"Could not open settings: {ex.Message}");
                return SettingsActivation.Inactive;
            }
        }

        private void SettingsWindow_Closed(object? sender, EventArgs e)
        {
            if (sender is SettingsWindow window)
            {
                window.Closed -= SettingsWindow_Closed;
                if (ReferenceEquals(_settingsWindow, window))
                    _settingsWindow = null;

                // 设置窗口是最大的界面树与缓存持有者（六个页面、说明图与全部设置控件），因此走**深度**回收：
                // 关掉设置页之后用户通常回去做别的事，短时间不会再开，交还工作集换来的页错误不落在交互路径上。
                // The settings window holds the largest visual tree and the most caches — six pages, the diagrams, and every settings control — so it gets
                // the **deep** reclaim: after closing the settings the user usually goes off to do something else and will not reopen it right away, which
                // keeps the page faults caused by returning the working set off the interaction path.
                _memoryPruneCoordinator.RequestTrim(MemoryTrimTrigger.SettingsWindowClosed);
                if (!_isClosing && HasCachedHiddenAuxiliaryFlyouts())
                    RefreshAuxiliarySurfaceIdleTimer();
            }
        }

        private void AudioControl_OnTrayContextMenuRequested(TrayMenuRequest request)
        {
            if (_isClosing || TrayMenu.IsOpen || !request.IsCurrent(GetForegroundWindow()))
                return;

            var bounds = _trayIconService.ReadMenuBoundsAsync();
            foreach (var window in _taskbarWindows) window.DismissCapsuleGuide();
            if (_audioControlFlyoutWindow is { IsVisible: true })
                _audioControlFlyoutWindow.Hide();
            RefreshTraySessionDiagnostics();
            RebuildTrayQuickOpenMenuItems();
            ApplyTrayUpdateMenuItem(_updateService.CurrentState);
            if (TrayCapsuleGuideItem is not null)
                TrayCapsuleGuideItem.Visibility = _taskbarWindows.Any(w => w.CanAnchorPanel)
                    ? Visibility.Visible : Visibility.Collapsed;
            TrayGameModeMenuItem.IsChecked = SettingsManager.Current.TaskbarExperience.GameModeEnabled;
            TrayGameModeMenuItem.Visibility = SettingsManager.Current.WindowMode == WindowMode.Taskbar &&
                SettingsManager.Current.TaskbarBarEnabled ? Visibility.Visible : Visibility.Collapsed;
            if (TrayDesktopCardMenuItem is not null)
                TrayDesktopCardMenuItem.IsChecked = SettingsManager.Current.DesktopCard.IsOpen;
            TrayRestoreDesktopCardInput.Visibility = SettingsManager.Current.Interaction.DesktopCardClickThrough
                ? Visibility.Visible : Visibility.Collapsed;
            TaskbarSpaceHintMenuItem.Visibility =
                !TaskbarEnvironmentRecovering && _taskbarWindows.Count > 0 && _taskbarWindows.All(window => window.HasNoTaskbarSpace)
                    ? Visibility.Visible : Visibility.Collapsed;
            ReloadTaskbarHostMenuItem.IsEnabled =
                SettingsManager.Current.WindowMode == WindowMode.Taskbar;
            TrayMenu.DataContext = this;
            TrayMenu.PlacementTarget = this;
            _trayMenuGeneration++;
            OpenTrayMenu(TrayMenu, request, bounds, _trayIconService.ReturnKeyboardFocus,
                _mouseInputMonitor, () => !_isClosing);
        }

        internal static void OpenTrayMenu(System.Windows.Controls.ContextMenu menu,
            TrayMenuRequest request, Task<TrayIconBounds?> bounds, Action returnKeyboardFocus,
            NativeMouseInputMonitor mouse, Func<bool> available) =>
            _ = OpenInputMenuAsync(menu, request, null, mouse, available, returnKeyboardFocus, bounds);

        private static long _menuRequest;

        // Only an explicit tray/capsule invocation may activate its popup. Keep the
        // docked child non-activating and never wait for an Explorer peer on the STA.
        internal static async Task OpenInputMenuAsync(System.Windows.Controls.ContextMenu menu,
            TrayMenuRequest request, Point? anchor, NativeMouseInputMonitor mouse, Func<bool> available,
            Action? returnKeyboardFocus = null, Task<TrayIconBounds?>? trayBounds = null)
        {
            try
            {
                var version = ++_menuRequest;
                long left = mouse.LastLeftButtonPressId, right = mouse.LastRightButtonPressId;
                bool Current() => version == _menuRequest && !menu.Dispatcher.HasShutdownStarted &&
                    left == mouse.LastLeftButtonPressId && right == mouse.LastRightButtonPressId &&
                    available() && request.IsCurrent(GetForegroundWindow());
                if (menu.IsOpen || !Current()) return;
                if (trayBounds is { IsCompletedSuccessfully: true })
                {
                    anchor = request.ResolveAnchor(await trayBounds);
                    trayBounds = null;
                }
                var captured = SettingsActivationGuard.Capture();
                if (captured.HasValue || trayBounds is not null)
                {
                    var queue = captured.GetValueOrDefault();
                    if (captured.HasValue && queue.IsHung) return;
                    var input = InputManager.Current;
                    var owner = menu.PlacementTarget;
                    bool cancelled = false;
                    void CancelOnEscape(object sender, PreProcessInputEventArgs e)
                    {
                        if (e.StagingItem.Input is KeyEventArgs { Key: Key.Escape } key &&
                            key.RoutedEvent == Keyboard.PreviewKeyDownEvent)
                            cancelled = true;
                    }
                    void CancelOnHide(object sender, DependencyPropertyChangedEventArgs e) => cancelled |= e.NewValue is false;
                    input.PreProcessInput += CancelOnEscape;
                    if (owner is not null) owner.IsVisibleChanged += CancelOnHide;
                    try
                    {
                        // The invoking Input operation may be starved by a shared
                        // queue. Resume the bounded probe at WPF's Loaded priority.
                        await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Loaded);
                        if (trayBounds is not null)
                        {
                            anchor = request.ResolveAnchor(await trayBounds);
                            if (cancelled || menu.IsOpen || !Current() || SettingsActivationGuard.Capture() != captured)
                                return;
                        }
                        if (captured.HasValue && !await SettingsActivationGuard.CanActivateAsync(
                                () => !cancelled && Current() && SettingsActivationGuard.Capture() == queue, queue.Responsive))
                            return;
                    }
                    finally
                    {
                        input.PreProcessInput -= CancelOnEscape;
                        if (owner is not null) owner.IsVisibleChanged -= CancelOnHide;
                    }
                }
                if (!menu.IsOpen && Current())
                    ShowInputMenu(menu, request, anchor, returnKeyboardFocus, Current);
            }
            catch (Exception ex)
            {
                AppLogService.Current?.Warn("Menu", $"Could not open context menu: {ex.Message}");
            }
        }

        // Foreground can be transiently unavailable. Only a locally focused popup
        // may then proceed. Never leave a detached menu over a different app.
        internal static bool OwnsMenuActivation(nint popup, nint foreground, bool localFocus) =>
            popup != 0 && (foreground == popup || (foreground == 0 && localFocus));

        private static void ShowInputMenu(System.Windows.Controls.ContextMenu menu,
            TrayMenuRequest request, Point? anchor, Action? returnKeyboardFocus, Func<bool> current)
        {
            // PlacementRectangle with AbsolutePoint uses screen pixels, even for
            // negative monitor coordinates. WPF scales HorizontalOffset instead.
            menu.PlacementRectangle = anchor is { } point ? new Rect(point, new Size()) : Rect.Empty;
            menu.Placement = anchor.HasValue
                ? System.Windows.Controls.Primitives.PlacementMode.AbsolutePoint
                : System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            // A shared input queue can let WPF focus the menu before its HWND
            // is active. Activating it then focuses PopupRoot, which WPF treats
            // as leaving the menu and immediately dismisses it.
            static void DeferOpeningFocus(object sender, KeyboardFocusChangedEventArgs e) => e.Handled = true;
            nint handle;
            UIElement? root;
            menu.PreviewGotKeyboardFocus += DeferOpeningFocus;
            try
            {
                menu.IsOpen = true;
                if (!menu.IsOpen || PresentationSource.FromVisual(menu) is not HwndSource popup ||
                    popup.Handle == IntPtr.Zero || !current())
                {
                    menu.IsOpen = false;
                    return;
                }

                root = popup.RootVisual as UIElement;
                handle = popup.Handle;
                _ = SetForegroundWindow(handle);
                if (!OwnsMenuActivation(handle, GetForegroundWindow(), ((IKeyboardInputSink)popup).HasFocusWithin()))
                {
                    menu.IsOpen = false;
                    return;
                }
            }
            finally
            {
                menu.PreviewGotKeyboardFocus -= DeferOpeningFocus;
            }

            if (!menu.IsOpen) return;
            menu.Focus();
            if (!menu.IsOpen) return;
            // A popup with no mouse activation can keep keyboard focus on its
            // root. Handle only that root's otherwise unhandled Escape.
            bool fallback = !menu.IsKeyboardFocusWithin && root is not null;
            if (fallback) root!.KeyDown += OnKeyDown;
            if (fallback || (request.FromKeyboard && returnKeyboardFocus is not null))
            {
                // WPF can skip Closed if the same popup reopens during its exit animation.
                menu.Closed += EndInvocation;
                menu.Opened += EndInvocation;
            }

            if (!request.FromKeyboard || !menu.IsOpen) return;
            menu.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            if (returnKeyboardFocus is null) return;

            menu.AddHandler(Keyboard.KeyDownEvent, new KeyEventHandler(OnKeyDown), handledEventsToo: true);

            void OnKeyDown(object sender, KeyEventArgs e)
            {
                if (ReferenceEquals(sender, root) && ReferenceEquals(e.OriginalSource, root) &&
                    e.Key == Key.Escape && !e.Handled && menu.IsOpen)
                {
                    e.Handled = true;
                    menu.IsOpen = false;
                }
                if (!request.FromKeyboard || returnKeyboardFocus is null) return;
                // WPF has processed Escape. A submenu-only dismissal keeps the
                // root open. Never redirect a click, command or application switch.
                if (e.Key == Key.Escape && e.Handled && !menu.IsOpen && GetForegroundWindow() == handle)
                    returnKeyboardFocus();
            }

            void EndInvocation(object sender, RoutedEventArgs e)
            {
                if (root is not null) root.KeyDown -= OnKeyDown;
                menu.RemoveHandler(Keyboard.KeyDownEvent, new KeyEventHandler(OnKeyDown));
                menu.Closed -= EndInvocation;
                menu.Opened -= EndInvocation;
            }
        }

        private void RefreshTraySessionDiagnostics()
        {
            if (_isClosing) return;
            ApplyTraySessions(_mediaSessionService.GetSelectableSessionsSnapshot(titlesReady: RefreshTraySessionDiagnostics),
                _mediaSessionService.GetUnconnectedPlayerDiagnostics(RefreshTraySessionDiagnostics));
        }

        private void UpdateService_OnStateChanged(UpdateState state)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(() => UpdateService_OnStateChanged(state));
                return;
            }

            ApplyTrayUpdateMenuItem(state);
            TryPresentUpdateCeremonyCard(state);
        }

        private void TryPresentUpdateCeremonyCard(UpdateState state)
        {
            if (_isClosing || UpdateCeremonyCardWindow.IsCurrentlyOpen)
                return;
            if (_memoryPruneCoordinator.CurrentLevel >= MemoryPruneLevel.DisplayOff)
            {
                _updateReceivedWhileDark = state.Phase is UpdatePhase.Available or UpdatePhase.Ready;
                return;
            }

            if (!UpdateCardSnoozePolicy.ShouldPresentUpdateCard(
                    state,
                    SettingsManager.Current.Update,
                    DateTimeOffset.UtcNow,
                    IsForegroundFullscreenAppActive(),
                    _updateCardPresentedThisSession))
            {
                return;
            }

            _updateCardPresentedThisSession = true;
            UpdateCeremonyCardWindow.ShowForUpdate(_updateService, _appearanceService, userInitiated: false);
        }

        private void UpdateCeremonyCardWindow_OnCapsuleBannerStateChanged(CapsuleUpdateBannerState state)
        {
            if (_isClosing)
                return;

            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(() => UpdateCeremonyCardWindow_OnCapsuleBannerStateChanged(state));
                return;
            }

            foreach (var taskbarWindow in _taskbarWindows)
                taskbarWindow.ApplyUpdateOverlay(state);
            _dynamicIslandWindow?.ApplyUpdateOverlay(state);
        }

        private void CapsuleUpdateOverlay_RestoreRequested(object? sender, EventArgs e)
        {
            if (_isClosing)
                return;

            UpdateCeremonyCardWindow.RestoreFromCapsuleOrShow(_updateService, _appearanceService);
        }

        private static bool IsForegroundFullscreenAppActive()
        {
            try
            {
                bool exclusive = SHQueryUserNotificationState(out var state) == 0 &&
                    state == QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN;
                var hwnd = GetForegroundWindow();
                if (hwnd == IntPtr.Zero)
                    return exclusive || IsDesktopUnavailable(hwnd, state);

                GetWindowThreadProcessId(hwnd, out var processId);
                if (!DisplayMonitorService.IsVisibleOnDesktop(hwnd) || IsIconic(hwnd)) return false;
                bool isOwnProcess = processId == Environment.ProcessId;
                var classNameBuilder = new System.Text.StringBuilder(256);
                _ = GetClassName(hwnd, classNameBuilder, classNameBuilder.Capacity);
                var className = classNameBuilder.ToString();
                if (exclusive)
                    return !DisplayMonitorService.IsShellSurface(className, processId);
                int style = GetWindowLong(hwnd, -16);
                int exStyle = GetWindowLong(hwnd, -20);
                bool isToolWindow = (exStyle & 0x0000_0080) != 0;

                if (!GetWindowRect(hwnd, out var windowRect))
                    return false;

                var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                var monitorInfo = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref monitorInfo))
                    return false;

                return !isOwnProcess && (exStyle & WS_EX_TRANSPARENT) == 0 &&
                    ((!isToolWindow && DisplayMonitorService.CoversDisplay(hwnd, style, windowRect, monitorInfo)) ||
                     ((style & WS_POPUP) != 0 && DisplayMonitorService.TryGetFullscreenOwner(
                         hwnd, processId, monitor, monitorInfo, out _, out _))) &&
                    !DisplayMonitorService.IsShellSurface(className, processId);
            }
            catch
            {
                return false;
            }
        }

        private void Translations_OnLanguageChanged(object? sender, EventArgs e) =>
            Dispatcher.BeginInvoke(() => ApplyTrayUpdateMenuItem(_updateService.CurrentState));

        private void MemoryPruneCoordinator_LevelChanged(object? sender, MemoryPruneLevelChangedEventArgs e)
        {
            if (_isClosing)
                return;

            bool dark = e.Level >= MemoryPruneLevel.DisplayOff;
            UpdateCeremonyCardWindow.SetScreenOff(dark);
            _trayTrackPreview.SetSuspended(dark);
            if (dark) _trackChangeNotificationWindow?.HideImmediately();
            if (!dark && _updateReceivedWhileDark)
            {
                _updateReceivedWhileDark = false;
                Dispatcher.BeginInvoke(() => TryPresentUpdateCeremonyCard(_updateService.CurrentState), DispatcherPriority.Background);
            }
            if (dark)
            {
                _auxiliarySurfaceIdleTimer.Stop();
                ReleaseHiddenAuxiliaryFlyouts();
                _taskbarTopologyTimer.Stop();
                _fullscreenSecondaryCardTimer?.Stop();
                return;
            }

            if (IsLoaded && !_taskbarTopologyTimer.IsEnabled)
                _taskbarTopologyTimer.Start();
            SyncFullscreenSecondaryCardWatcher();
        }

        private void ApplyTrayUpdateMenuItem(UpdateState state)
        {
            if (_isClosing || TrayUpdateMenuItem is null)
                return;

            TrayUpdateMenuItem.Header = UpdatePresentationPolicy.ResolveTrayHeader(state);
            TrayUpdateMenuItem.IsEnabled = UpdatePresentationPolicy.IsTrayHeaderEnabled(state);
            bool highlight = state.Phase is UpdatePhase.Available or UpdatePhase.Downloading or UpdatePhase.Verifying or UpdatePhase.Ready or UpdatePhase.ManualOnly;
            TrayUpdateMenuItem.Tag = highlight ? "Highlight" : null;
            TrayUpdateMenuIcon.Symbol = TrayUpdateSymbol(state.Phase);
        }

        internal static SymbolRegular TrayUpdateSymbol(UpdatePhase phase) => phase switch
        {
            UpdatePhase.Ready => SymbolRegular.ArrowClockwise24,
            UpdatePhase.Available or UpdatePhase.Downloading or UpdatePhase.ManualOnly => SymbolRegular.ArrowDownload24,
            UpdatePhase.Failed => SymbolRegular.Warning24,
            _ => SymbolRegular.ArrowCircleUp24
        };

        private void TrayUpdateMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (_isClosing)
                return;

            if (UpdateCeremonyCardWindow.IsMinimizedToCapsule && _updateService.CurrentState.Phase != UpdatePhase.Checking)
            {
                UpdateCeremonyCardWindow.RestoreFromCapsuleOrShow(_updateService, _appearanceService);
                return;
            }

            switch (UpdatePresentationPolicy.ResolveTrayAction(_updateService.CurrentState))
            {
                case UpdateTrayAction.Check:
                    OpenAboutUpdateSettings();
                    _ = _updateService.CheckAsync(manual: true);
                    break;
                case UpdateTrayAction.ShowUpdateWindow:
                    UpdateCeremonyCardWindow.RestoreFromCapsuleOrShow(_updateService, _appearanceService);
                    break;
                case UpdateTrayAction.OpenUpdatePage:
                    OpenAboutUpdateSettings();
                    break;
                case UpdateTrayAction.InstallAndRestart:
                    _updateService.RequestInstallAndExit();
                    break;
                case UpdateTrayAction.Cancel:
                    _updateService.CancelDownload();
                    break;
            }
        }

        private void TrayFocusLyricsItem_Click(object sender, RoutedEventArgs e)
        {
            if (!_isClosing && !FocusFlightTransitionWindow.IsFlightActive)
                FocusLyricsWindow.Open(_mediaSessionService);
        }

        private void TrayCapsuleGuideItem_Click(object sender, RoutedEventArgs e)
        {
            // Wait for the tray menu to release its popup and input capture.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (!_isClosing) _taskbarWindows.FirstOrDefault(w => w.CanAnchorPanel)?.ReplayCapsuleGuide();
            }));
        }

        private void TrayRestoreDesktopCardInput_Click(object sender, RoutedEventArgs e) =>
            SettingsManager.SetInteractionSettings(SettingsManager.Current.Interaction with { DesktopCardClickThrough = false });

        private void TrayGameModeMenuItem_Click(object sender, RoutedEventArgs e) =>
            SettingsManager.SetGameMode(TrayGameModeMenuItem.IsChecked);

        private void TrayDesktopCardMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var current = SettingsManager.Current.DesktopCard;
            SettingsManager.SetDesktopCardSettings(current with { IsOpen = !current.IsOpen });
        }

        private void SettingsManager_OnDesktopCardSettingsChanged(object? sender, EventArgs e)
        {
            if (_isClosing) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosing) return;
                bool restorePosition = e is SettingsChangedEventArgs { ResetScope: SettingsResetScope.DesktopCard or SettingsResetScope.All };
                SyncDesktopMusicCardWindow(SettingsManager.Current.DesktopCard, restorePosition);
                SyncFullscreenSecondaryCardWatcher();
                EvaluateFullscreenSecondaryCard();
            });
        }

        private void SyncDesktopMusicCardWindow(DesktopCardSettings settings, bool restorePosition = false, bool onStartup = false)
        {
            if (_isClosing) return;
            if (!settings.IsOpen)
            {
                if (_desktopMusicCardWindow is { IsAutoSecondarySession: true } autoCard)
                {
                    if (settings.AutoShowOnSecondaryWhenPrimaryFullscreen)
                        autoCard.ApplyDesktopCardSettings(settings, reposition: false);
                    return;
                }
                CloseDesktopMusicCardWindow();
                return;
            }

            if (_desktopMusicCardWindow is { } existing && (existing.IsLoaded || existing.IsAutoSecondarySession || existing.IsAutoHideInFlight))
            {
                bool promote = existing.IsAutoSecondarySession || existing.IsAutoHideInFlight;
                if (promote)
                {
                    _fullscreenSecondaryCardState = FullscreenSecondaryCardState.Default;
                    existing.PromoteAutoSecondaryToUserOwned(settings);
                }
                else
                {
                    existing.CancelPendingAutoHide();
                    existing.ApplyDesktopCardSettings(settings, reposition: restorePosition || (settings.Left is null && settings.Top is null));
                }

                // Applying a preference to a visible card must not take keyboard focus from Settings.
                if (!existing.IsVisible)
                    existing.ShowCard(onStartup);
                else if (promote && !SettingsManager.Current.Interaction.DesktopCardClickThrough)
                    existing.Activate();
                return;
            }

            var card = _desktopMusicCardWindow ?? CreateDesktopMusicCardWindow();
            card.ShowCard(onStartup);
        }

        private DesktopMusicCardWindow CreateDesktopMusicCardWindow()
        {
            var factory = App.Services.GetService<Func<DesktopMusicCardWindow>>();
            var card = factory is not null
                ? factory()
                : App.Services.GetRequiredService<DesktopMusicCardWindow>();
            card.Closed += DesktopMusicCardWindow_Closed;
            card.AutoSecondaryDismissedByUser += DesktopMusicCardWindow_AutoSecondaryDismissedByUser;
            _desktopMusicCardWindow = card;
            return card;
        }

        private void DesktopMusicCardWindow_AutoSecondaryDismissedByUser(object? sender, EventArgs e)
        {
            if (_isClosing) return;
            bool primaryFullscreen = _lastPrimaryFullscreenDetected || IsPrimaryMonitorFullscreenActive();
            _fullscreenSecondaryCardState = FullscreenSecondaryCardPolicy.MarkUserDismissed(
                _fullscreenSecondaryCardState,
                primaryFullscreen);
        }

        private void DesktopMusicCardWindow_Closed(object? sender, EventArgs e)
        {
            if (sender is DesktopMusicCardWindow card)
            {
                card.Closed -= DesktopMusicCardWindow_Closed;
                card.AutoSecondaryDismissedByUser -= DesktopMusicCardWindow_AutoSecondaryDismissedByUser;
                if (ReferenceEquals(_desktopMusicCardWindow, card))
                {
                    _desktopMusicCardWindow = null;
                }
                if (_fullscreenSecondaryCardState.IsAutoShown)
                    _fullscreenSecondaryCardState = _fullscreenSecondaryCardState with { IsAutoShown = false };
            }
        }

        private void CloseDesktopMusicCardWindow()
        {
            var card = _desktopMusicCardWindow;
            _desktopMusicCardWindow = null;
            if (card is null) return;
            card.Closed -= DesktopMusicCardWindow_Closed;
            card.AutoSecondaryDismissedByUser -= DesktopMusicCardWindow_AutoSecondaryDismissedByUser;
            try { card.Close(); }
            catch (InvalidOperationException) { }
        }

        private void SyncFullscreenSecondaryCardWatcher()
        {
            bool shouldWatch = !_isClosing &&
                IsLoaded &&
                (SettingsManager.Current.DesktopCard.AutoShowOnSecondaryWhenPrimaryFullscreen || _dynamicIslandWindow is not null) &&
                _memoryPruneCoordinator.CurrentLevel < MemoryPruneLevel.DisplayOff;

            if (!shouldWatch)
            {
                _fullscreenSecondaryCardTimer?.Stop();
                return;
            }

            if (_fullscreenSecondaryCardTimer is null)
            {
                _fullscreenSecondaryCardTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
                _fullscreenSecondaryCardTimer.Tick += (_, _) => EvaluateFullscreenSecondaryCard();
            }

            if (!_fullscreenSecondaryCardTimer.IsEnabled)
                _fullscreenSecondaryCardTimer.Start();
        }

        private void EvaluateFullscreenSecondaryCard()
        {
            if (_isClosing) return;
            _dynamicIslandWindow?.RefreshFullscreen(_displayMonitorService);

            var cardSettings = SettingsManager.Current.DesktopCard;
            bool featureEnabled = cardSettings.AutoShowOnSecondaryWhenPrimaryFullscreen;
            if (!featureEnabled &&
                !_fullscreenSecondaryCardState.IsAutoShown &&
                !_fullscreenSecondaryCardState.DismissedForCurrentFullscreenSession)
            {
                return;
            }

            if (featureEnabled && DesktopUnavailable(GetForegroundWindow())) return;
            bool isPrimaryFullscreen = featureEnabled && IsPrimaryMonitorFullscreenActive();
            _lastPrimaryFullscreenDetected = isPrimaryFullscreen;

            var secondaryMonitor = FullscreenSecondaryCardPolicy.SelectSecondaryMonitor(_displayMonitorService.GetMonitors());
            bool isPlaying = _mediaSessionService.CurrentSnapshot is { IsConnected: true, IsPlaying: true };
            bool currentlyAutoShown = _fullscreenSecondaryCardState.IsAutoShown &&
                _desktopMusicCardWindow is { IsVisible: true, IsAutoSecondarySession: true };

            var decision = FullscreenSecondaryCardPolicy.Evaluate(
                featureEnabled,
                isPrimaryFullscreen,
                secondaryMonitor is not null,
                isPlaying,
                cardSettings.IsOpen,
                currentlyAutoShown,
                _fullscreenSecondaryCardState.DismissedForCurrentFullscreenSession);
            _fullscreenSecondaryCardState = decision.NextState;

            switch (decision.Action)
            {
                case FullscreenSecondaryCardAction.AutoShow when secondaryMonitor is not null:
                {
                    var card = _desktopMusicCardWindow ?? CreateDesktopMusicCardWindow();
                    card.ShowAutoSecondaryForFullscreen(secondaryMonitor);
                    break;
                }
                case FullscreenSecondaryCardAction.None when decision.NextState.IsAutoShown && secondaryMonitor is not null:
                    _desktopMusicCardWindow?.RefreshAutoSecondaryMonitor(secondaryMonitor);
                    break;
                case FullscreenSecondaryCardAction.AutoRetract:
                    _desktopMusicCardWindow?.HideAutoSecondaryForFullscreen();
                    break;
            }
        }

        private bool IsPrimaryMonitorFullscreenActive()
        {
            try
            {
                var hwnd = GetForegroundWindow();
                if (GameCapsuleWindow.IsSystemGameOverlay(hwnd)) return _lastPrimaryFullscreenDetected;

                // 若用户正在点击副屏上自动弹出的桌面卡片切歌/暂停，保持当前全屏判定不误收起卡片。
                // Keep the fullscreen state stable while the user interacts directly with the auto-shown secondary card.
                if (hwnd != IntPtr.Zero &&
                    _fullscreenSecondaryCardState.IsAutoShown &&
                    _desktopMusicCardWindow is { IsVisible: true, IsAutoSecondarySession: true } autoCard)
                {
                    GetWindowThreadProcessId(hwnd, out var activePid);
                    var autoCardHandle = new WindowInteropHelper(autoCard).Handle;
                    if (activePid == Environment.ProcessId &&
                        (hwnd == autoCardHandle || autoCard.IsActive || autoCard.IsMouseOver ||
                    Application.Current?.Windows.OfType<FocusDisplayTargetPickerWindow>().Any(picker => picker.IsActive) == true))
                    {
                        return _lastPrimaryFullscreenDetected;
                    }
                }

                bool exclusive = SHQueryUserNotificationState(out var state) == 0 &&
                    state == QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN;
                if (hwnd == IntPtr.Zero)
                    return exclusive || IsDesktopUnavailable(hwnd, state);

                if (!DisplayMonitorService.IsVisibleOnDesktop(hwnd) || IsIconic(hwnd))
                    return false;
                GetWindowThreadProcessId(hwnd, out var processId);
                var classNameBuilder = new System.Text.StringBuilder(256);
                _ = GetClassName(hwnd, classNameBuilder, classNameBuilder.Capacity);
                var className = classNameBuilder.ToString();
                if (exclusive)
                {
                    if (DisplayMonitorService.IsShellSurface(className, processId))
                        return false;

                    var exclusiveMonitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                    var exclusiveInfo = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                    return exclusiveMonitor == IntPtr.Zero ||
                        !GetMonitorInfo(exclusiveMonitor, ref exclusiveInfo) ||
                        (exclusiveInfo.dwFlags & MONITORINFOF_PRIMARY) != 0;
                }

                bool isOwnProcess = processId == Environment.ProcessId;
                int style = GetWindowLong(hwnd, -16);
                int exStyle = GetWindowLong(hwnd, -20);
                bool isToolWindow = (exStyle & 0x0000_0080) != 0;

                if (!GetWindowRect(hwnd, out var windowRect))
                    return false;

                var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                var monitorInfo = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref monitorInfo))
                    return false;

                if ((monitorInfo.dwFlags & MONITORINFOF_PRIMARY) == 0)
                    return false;

                return !isOwnProcess && (exStyle & WS_EX_TRANSPARENT) == 0 &&
                    ((!isToolWindow && DisplayMonitorService.CoversDisplay(hwnd, style, windowRect, monitorInfo)) ||
                     ((style & WS_POPUP) != 0 && DisplayMonitorService.TryGetFullscreenOwner(
                         hwnd, processId, monitor, monitorInfo, out _, out _))) &&
                    !DisplayMonitorService.IsShellSurface(className, processId);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 判定当前是否满足辅助面板与浮窗 60 秒空闲深度回收条件：宿主未处于关闭态，且无任何展开面板、设置窗口、专注歌词窗口或三类浮窗处于打开/可见态。
        /// Determines whether all auxiliary panels and flyouts are closed or hidden so cached flyout HWNDs can be torn down and deep memory reclaim executed safely.
        /// </summary>
        internal static bool CanReclaimIdleAuxiliarySurfaces(
            bool isHostClosing,
            int activeFullPanelCount,
            bool isSettingsWindowOpen,
            bool isFocusWindowOpen,
            bool isAudioFlyoutVisible,
            bool isCompactFlyoutVisible,
            bool isNotificationVisible) =>
            !isHostClosing &&
            activeFullPanelCount <= 0 &&
            !isSettingsWindowOpen &&
            !isFocusWindowOpen &&
            !isAudioFlyoutVisible &&
            !isCompactFlyoutVisible &&
            !isNotificationVisible;

        private TrackChangeNotificationWindow CreateTrackChangeNotificationWindow()
        {
            var window = _trackChangeNotificationFactory();
            window.IsVisibleChanged += AuxiliaryFlyout_IsVisibleChanged;
            window.Closed += TrackChangeNotificationWindow_Closed;
            return window;
        }

        private AudioControlFlyoutWindow GetOrCreateAudioControlFlyout()
        {
            if (_audioControlFlyoutWindow is not null)
                return _audioControlFlyoutWindow;

            var flyout = _audioControlFlyoutFactory();
            flyout.IsVisibleChanged += AuxiliaryFlyout_IsVisibleChanged;
            flyout.Closed += AudioControlFlyoutWindow_Closed;
            _audioControlFlyoutWindow = flyout;
            return flyout;
        }

        private void AudioControlFlyoutWindow_Closed(object? sender, EventArgs e)
        {
            if (sender is not AudioControlFlyoutWindow flyout)
                return;

            flyout.IsVisibleChanged -= AuxiliaryFlyout_IsVisibleChanged;
            flyout.Closed -= AudioControlFlyoutWindow_Closed;
            if (ReferenceEquals(_audioControlFlyoutWindow, flyout))
                _audioControlFlyoutWindow = null;
        }

        private void CloseAudioControlFlyoutWindow()
        {
            if (_audioControlFlyoutWindow is not { } flyout)
                return;

            _audioControlFlyoutWindow = null;
            flyout.IsVisibleChanged -= AuxiliaryFlyout_IsVisibleChanged;
            flyout.Closed -= AudioControlFlyoutWindow_Closed;
            flyout.CloseForIdleReclaim();
        }

        private void CloseTrackChangeNotificationWindow()
        {
            if (_trackChangeNotificationWindow is not { } notificationWindow)
                return;

            _trackChangeNotificationWindow = null;
            notificationWindow.IsVisibleChanged -= AuxiliaryFlyout_IsVisibleChanged;
            notificationWindow.Closed -= TrackChangeNotificationWindow_Closed;
            notificationWindow.CloseForIdleReclaim();
        }

        private void AuxiliaryFlyout_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_isClosing || _isReclaimingIdleAuxiliarySurfaces)
                return;

            RefreshAuxiliarySurfaceIdleTimer();
        }

        private void TaskbarWindow_CompactFlyoutVisibilityChanged(object? sender, EventArgs e)
        {
            if (_isClosing || _isReclaimingIdleAuxiliarySurfaces)
                return;

            RefreshAuxiliarySurfaceIdleTimer();
        }

        private void DynamicIslandWindow_TrayAudioMenuVisibilityChanged(object? sender, EventArgs e)
        {
            if (_isClosing || _isReclaimingIdleAuxiliarySurfaces)
                return;

            RefreshAuxiliarySurfaceIdleTimer();
        }

        private bool HasCachedHiddenAuxiliaryFlyouts() =>
            _audioControlFlyoutWindow is { IsVisible: false } ||
            _trackChangeNotificationWindow is { IsVisible: false } ||
            _taskbarWindows.Any(w => w.HasHiddenCompactFlyout) ||
            _dynamicIslandWindow is { HasHiddenTrayAudioMenu: true };

        private bool IsAnyTrackedAuxiliarySurfaceOpen(out bool externalFocusOrCeremonyOpen)
        {
            bool settingsOpen = _settingsWindow is not null ||
                                Application.Current?.Windows.OfType<SettingsWindow>().Any(w => w.IsVisible) == true;
            bool focusOpen = FocusLyricsWindow.IsOpen || FocusFlightTransitionWindow.IsFlightActive;
            bool ceremonyOpen = UpdateCeremonyCardWindow.IsCurrentlyOpen;
            bool audioFlyoutVisible = _audioControlFlyoutWindow is { IsVisible: true };
            bool compactFlyoutVisible = _taskbarWindows.Any(w => w.IsCompactFlyoutVisible) ||
                                        _dynamicIslandWindow is { IsTrayAudioMenuVisible: true };
            bool notificationVisible = _trackChangeNotificationWindow is { IsVisible: true };

            externalFocusOrCeremonyOpen = focusOpen || ceremonyOpen;
            return !CanReclaimIdleAuxiliarySurfaces(
                       _isClosing,
                       _fullPanelWindows.Count,
                       settingsOpen,
                       focusOpen,
                       audioFlyoutVisible,
                       compactFlyoutVisible,
                       notificationVisible) ||
                   ceremonyOpen;
        }

        private void RefreshAuxiliarySurfaceIdleTimer()
        {
            if (_isClosing || _memoryPruneCoordinator.CurrentLevel >= MemoryPruneLevel.DisplayOff)
            {
                _auxiliarySurfaceIdleTimer.Stop();
                return;
            }

            if (IsAnyTrackedAuxiliarySurfaceOpen(out bool externalFocusOrCeremonyOpen))
            {
                _auxiliarySurfaceIdleTimer.Stop();
                // 专注歌词窗口或更新仪式卡片仍在前台时不打断渲染，但保持 15 秒延后复查以便其关闭后仍能回收早期浮层内存。
                // Do not reclaim while Focus Mode or the update ceremony card is open; re-probe 15s later if only those untracked windows are active.
                if (externalFocusOrCeremonyOpen &&
                    _fullPanelWindows.Count == 0 &&
                    _settingsWindow is null &&
                    _audioControlFlyoutWindow is not { IsVisible: true } &&
                    !_taskbarWindows.Any(w => w.IsCompactFlyoutVisible) &&
                    _dynamicIslandWindow is not { IsTrayAudioMenuVisible: true } &&
                    _trackChangeNotificationWindow is not { IsVisible: true })
                {
                    _auxiliarySurfaceIdleTimer.Interval = AuxiliarySurfaceIdleTimeout;
                    _auxiliarySurfaceIdleTimer.Start();
                }
                return;
            }

            _auxiliarySurfaceIdleTimer.Stop();
            _auxiliarySurfaceIdleTimer.Interval = AuxiliarySurfaceIdleTimeout;
            _auxiliarySurfaceIdleTimer.Start();
        }

        private void ReleaseHiddenAuxiliaryFlyouts()
        {
            _isReclaimingIdleAuxiliarySurfaces = true;
            try
            {
                if (_audioControlFlyoutWindow is { IsVisible: false })
                    CloseAudioControlFlyoutWindow();

                if (_trackChangeNotificationWindow is { IsVisible: false })
                    CloseTrackChangeNotificationWindow();

                if (_desktopMusicCardWindow is { IsVisible: false, IsLoaded: false, IsCardPullActive: false,
                    IsAutoSecondarySession: false, IsAutoHideInFlight: false } && !SettingsManager.Current.DesktopCard.IsOpen)
                    CloseDesktopMusicCardWindow();

                foreach (var taskbarWindow in _taskbarWindows)
                    taskbarWindow.ReleaseHiddenCompactFlyout();

                _dynamicIslandWindow?.ReleaseHiddenTrayAudioMenu();
            }
            finally
            {
                _isReclaimingIdleAuxiliarySurfaces = false;
            }
        }

        private void AuxiliarySurfaceIdleTimer_Tick(object? sender, EventArgs e)
        {
            _auxiliarySurfaceIdleTimer.Stop();
            if (_isClosing)
                return;

            if (IsAnyTrackedAuxiliarySurfaceOpen(out bool externalFocusOrCeremonyOpen))
            {
                if (externalFocusOrCeremonyOpen)
                    RefreshAuxiliarySurfaceIdleTimer();
                return;
            }

            using var operation = new UiFreezeWatchdog.Operation("Panel.IdlePrune");
            ReleaseHiddenAuxiliaryFlyouts();
            _memoryPruneCoordinator.PruneAfterPanelIdle();
            UiFreezeWatchdog.MarkPanel("IdlePruned");
        }

        /// <summary>
        /// 判定 Win32 窗口样式是否包含完整的 <c>WS_CAPTION</c>（<c>WS_BORDER | WS_DLGFRAME == 0x00C0_0000</c>），
        /// 防止仅带 <c>WS_BORDER</c> 的无标题栏全屏窗口被误判为普通有标题栏窗口。
        /// Checks whether a Win32 window style carries the full <c>WS_CAPTION</c> bitmask (<c>0x00C0_0000</c>).
        /// </summary>
        internal static bool HasWindowCaptionStyle(int style) =>
            (style & 0x00C0_0000) == 0x00C0_0000;

        /// <summary>
        /// 计算窗口矩形与目标显示器矩形的交集面积覆盖率，避免跨屏或屏外大矩形未真正覆盖目标显示器却产生误判。
        /// Computes the intersected area coverage ratio of a window rectangle over a monitor rectangle.
        /// </summary>
        internal static double ComputeMonitorIntersectionCoverage(
            int windowLeft,
            int windowTop,
            int windowRight,
            int windowBottom,
            int monitorLeft,
            int monitorTop,
            int monitorRight,
            int monitorBottom)
        {
            double intersectWidth = Math.Max(0, Math.Min(windowRight, monitorRight) - Math.Max(windowLeft, monitorLeft));
            double intersectHeight = Math.Max(0, Math.Min(windowBottom, monitorBottom) - Math.Max(windowTop, monitorTop));
            double monitorWidth = Math.Max(1, monitorRight - monitorLeft);
            double monitorHeight = Math.Max(1, monitorBottom - monitorTop);
            return (intersectWidth * intersectHeight) / (monitorWidth * monitorHeight);
        }

        private void ReloadTaskbarHostMenuItem_Click(object sender, RoutedEventArgs e) =>
            RequestTaskbarHostReload();

    /// <summary>托盘菜单每次打开时重建「快速打开」条目（与媒体栏右键菜单同一策略，见 TaskbarWindow）。/ Rebuilds the tray quick-open entries on every menu open (same policy as the media bar's menu, see TaskbarWindow).</summary>
    private void RebuildTrayQuickOpenMenuItems()
    {
        TrayQuickOpenMenuItem.Items.Clear();
        var entries = QuickOpenMenuPolicy.Select(SettingsManager.Current.QuickLaunch);
        foreach (var entry in entries.Take(QuickOpenMenuPolicy.MaximumItems))
        {
            var captured = entry;
            var item = new Wpf.Ui.Controls.MenuItem { Header = new System.Windows.Controls.TextBlock { Text = captured.DisplayName } };
            item.Click += (_, _) => QuickLaunchRequested(captured);
            TrayQuickOpenMenuItem.Items.Add(item);
        }

        TrayQuickOpenMenuItem.Visibility = TrayQuickOpenMenuItem.Items.Count == 0
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

        private void MouseInputMonitor_OnLeftButtonPressed(object? sender, NativeMouseButtonEventArgs e)
        {
            // Already on the UI dispatcher, outside the native mouse hook.
            if (_isClosing) return;
            foreach (var window in _taskbarWindows)
                window.ObserveTaskbarPress(e);

            // Handle this press against the current cards. Deferring until Background
            // can dismiss a later card instead, or never run under continuous input.
            // Instant motion can remove a panel from the dictionary during dismissal.
            if (_fullPanelWindows.Count != 0)
                foreach (var panel in _fullPanelWindows.Values.ToArray())
                    panel.DismissPassivePanelOutside(e.ScreenX, e.ScreenY);

            int generation = _trayMenuGeneration;
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosing) return;
                if (generation == _trayMenuGeneration)
                    ContextMenuHelper.CloseIfOutside(TrayMenu, e.ScreenX, e.ScreenY);
                foreach (var taskbarWindow in _taskbarWindows)
                    taskbarWindow.CloseContextMenuIfOutside(e.ScreenX, e.ScreenY);
                _dynamicIslandWindow?.CloseContextMenuIfOutside(e.ScreenX, e.ScreenY);
            }, System.Windows.Threading.DispatcherPriority.Input);
        }

    }
}
