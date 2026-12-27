using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.ViewModels.Windows;

namespace AFMediaBar.Views.Windows;

/// <summary>
/// 灵动岛窗口：可自由拖动，贴边后在暂停时收起并支持悬停展开。
/// Dynamic island window: can be dragged freely and retracts to its selected edge while paused.
/// </summary>
/// <summary>
/// 灵动岛媒体宿主窗口，负责边缘状态、位置和媒体呈现适配。
/// Dynamic-island media host responsible for edge state, positioning, and media presentation adaptation.
/// </summary>
public partial class DynamicIslandWindow : Window
{
    internal event EventHandler<string?>? ConnectionGuideRequested;
    private const double EdgeRevealDip = 5;
    private const double EdgeDockThresholdDip = 28;
    private readonly MainWindowViewModel _viewModel;
    private readonly MemoryPruneCoordinator _pruneCoordinator;
    private readonly DispatcherTimer _sizeAnimationTimer;
    private readonly DispatcherTimer _foregroundSamplingTimer;
    private readonly AdaptiveForegroundSamplingSession _foregroundSamplingSession;
    private bool _isExpanded = SettingsManager.Current.DynamicIslandLeft is null ||
        !SettingsManager.Current.DynamicIslandEdgeDocked;
    private bool _isClosing;
    private bool _isDragging;
    private bool _dpiRecoveryQueued;
    private int _dragVersion;
    private int _dpiDragVersion;
    private HwndSource? _windowSource;
    private Point? _dpiNormalizedCenter;
    private LayoutOrientation? _appliedOrientation;
    private MediaSnapshot? _lastSnapshot;
    private double _appliedLengthScalePercent = double.NaN;
    private double _appliedThicknessScalePercent = double.NaN;
    private int _appliedMediaFontSizePercent;
    internal bool IsBall { get; } = SettingsManager.Current.CapsulePlacement == CapsuleHost.Ball;
    private Point _ballPress;
    private bool _restoreUpdate;

    /// <summary>
    /// 创建灵动岛媒体宿主窗口。
    /// Creates the dynamic-island media host window.
    /// </summary>
    public DynamicIslandWindow(
        MainWindowViewModel viewModel,
        WindowAppearanceService appearanceService,
        ScreenBackgroundSampler screenBackgroundSampler,
        AudioControlViewModel trayAudio,
        NativeMouseInputMonitor mouseInput,
        MemoryPruneCoordinator pruneCoordinator,
        GlobalInteractionRouter interactionRouter)
    {
        WindowHelper.SetNoActivate(this);
        InitializeComponent();
        FocusLyricsWindow.FollowPresentation(this);
        _viewModel = viewModel;
        if (IsBall)
        {
            Width = BallButton.Width;
            Height = BallButton.Height;
            IslandSurface.Visibility = Visibility.Collapsed;
            BallButton.Visibility = Visibility.Visible;
            SyncBallColors();
            _isExpanded = true;
        }
        PreviousItem.IsEnabled = NextItem.IsEnabled = false;
        _pruneCoordinator = pruneCoordinator;
        _trayAudio = trayAudio;
        _trayAudio.OutputDeviceChanged += SyncTrayOutput;
        _trayAudio.VolumeWriteFailed += OnTrayVolumeWriteFailed;
        _menuAppearance = appearanceService;
        _menuMouseInput = mouseInput;
        _foregroundSamplingSession = new AdaptiveForegroundSamplingSession(
            screenBackgroundSampler,
            Dispatcher,
            GetAdaptiveForegroundSampleBounds,
            MediaControl.ApplyAdaptiveForegroundDecision);
        DataContext = new MainWindowDataContext(viewModel);
        ContextMenuHelper.AttachOutsideClickDismissal(PlayerMenu);
        ContextMenuOpening += (_, e) =>
        {
            e.Handled = true;
            if (_isClosing || !IsVisible || DisplaySuspended) return;
            if (TaskbarWindow.OpensSettingsDirectly(e.CursorLeft == -1, System.Windows.Input.Keyboard.Modifiers,
                SettingsManager.Current.Interaction.UseMenuOnShiftRightClick))
            {
                Execute(_viewModel.OpenSettingsCommand);
                return;
            }
            var request = TrayMenuRequest.Capture(e.CursorLeft == -1);
            var anchor = request.FromKeyboard ? PointToScreen(new Point(ActualWidth / 2, ActualHeight / 2)) : request.Pointer;
            PlayerMenu.PlacementTarget = this;
            _ = MainWindow.OpenInputMenuAsync(PlayerMenu, request, anchor, _menuMouseInput,
                () => !_isClosing && IsVisible && !DisplaySuspended);
        };
        PlayerMenu.Closed += (_, _) =>
        {
            if (!_isClosing && !MediaControl.IsPlaying && !IsCursorWithinWindow() && SettingsManager.Current.DynamicIslandEdgeDocked)
                Collapse(animated: true);
        };
        MediaControl.WheelRequested += async (_, wheel) =>
        {
            if (_isClosing || DisplaySuspended) return;
            var result = await interactionRouter.ExecuteWheelAsync(wheel.Delta, wheel.IsShiftDown, wheel.IsLeftButtonDown, wheel.IsRightButtonDown);
            if (!_isClosing && result is { } feedback) MediaControl.SetWheelResult(feedback);
        };
        appearanceService.Attach(PlayerMenu, this);
        MediaControl.RequestPlaybackAsync = viewModel.SetPlaybackAsync;
        MediaControl.SkipPreviousRequested += MediaControl_SkipPreviousRequested;
        MediaControl.SkipNextRequested += MediaControl_SkipNextRequested;
        MediaControl.ActivateSourceRequested += MediaControl_ActivateSourceRequested;
        MediaControl.DesiredSizeChanged += MediaControl_DesiredSizeChanged;
        MediaControl.UpdateOverlayRestoreRequested += MediaControl_UpdateOverlayRestoreRequested;
        _sizeAnimationTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _sizeAnimationTimer.Tick += (_, _) => AdvanceSizeAnimation();
        _foregroundSamplingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _foregroundSamplingTimer.Tick += (_, _) => _foregroundSamplingSession.RequestRefresh();
        _pruneCoordinator.LevelChanged += OnPruneLevelChanged;
        HardwarePerformanceTierPolicy.TierChanged += IslandTierChanged;
        SettingsManager.SettingsChanged += IslandSettingChanged;
        SystemParameters.StaticPropertyChanged += IslandSystemChanged;
        RestoreSavedPosition();
        Loaded += (_, _) =>
        {
            RestoreSavedPosition();
            ApplyLayoutSettings(SettingsManager.Current.LayoutOrientationMode);
            if (!IsBall) MediaControl.ApplyAppearanceSettings();
            SetPosition(_isExpanded ? GetExpandedPosition() : GetCollapsedPosition(), animated: false);
            ApplyPruneLevel(_pruneCoordinator.CurrentLevel);
        };
    }

    private bool _fullscreenCovered;
    private bool _temporaryMonitor;
    private bool DisplaySuspended => _fullscreenCovered || _pruneCoordinator.CurrentLevel >= MemoryPruneLevel.DisplayOff;

    internal void RefreshFullscreen(IDisplayMonitorService displays)
    {
        if (_isClosing || !IsLoaded || _windowSource is null) return;
        var foreground = NativeMethods.GetForegroundWindow();
        if (GameCapsuleWindow.IsSystemGameOverlay(foreground)) return;
        bool covered = displays.IsForegroundWindowFullscreen() && (foreground == 0 ||
            MonitorUtil.GetMonitor(foreground).deviceId == MonitorUtil.GetMonitor(_windowSource.Handle).deviceId);
        if (covered == _fullscreenCovered) return;
        _fullscreenCovered = covered;
        if (covered)
        {
            PlayerMenu.IsOpen = false;
            _trayAudioMenu?.Dismiss();
        }
        IsHitTestVisible = !covered;
        Opacity = covered ? 0 : 1;
        Topmost = !covered;
        ApplyPruneLevel(_pruneCoordinator.CurrentLevel);
    }

    private void OnPruneLevelChanged(object? sender, MemoryPruneLevelChangedEventArgs e)
    {
        if (!_isClosing && IsLoaded) ApplyPruneLevel(e.Level);
    }

    private void ApplyPruneLevel(MemoryPruneLevel level)
    {
        if (_fullscreenCovered && level < MemoryPruneLevel.DisplayOff) level = MemoryPruneLevel.DisplayOff;
        MediaControl.ApplyBackgroundPruneLevel(level);
        if (level >= MemoryPruneLevel.DisplayOff)
        {
            _sizeAnimationTimer.Stop();
            StopPositionAnimationAtCurrentPosition();
            _foregroundSamplingTimer.Stop();
            _foregroundSamplingSession.Invalidate(clearDecision: false);
            return;
        }

        if (!_isDragging) RestoreSavedPosition();
        if (IsBall) return;
        SyncForegroundTimer();
        MediaControl.RefreshDesiredSize();
        if (!_isDragging)
            SetPosition(_isExpanded ? GetExpandedPosition() : GetCollapsedPosition(), animated: false);
        Dispatcher.BeginInvoke(_foregroundSamplingSession.RequestRefresh, DispatcherPriority.ContextIdle);
    }

    /// <summary>初始化灵动岛窗口句柄钩子。/ Initializes the dynamic-island window hook.</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _windowSource = (HwndSource)PresentationSource.FromDependencyObject(this);
        _windowSource.AddHook(WindowProc);
        _menuAppearance.ApplyPerPixelSurface(this);
    }

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg is 0x031A or 0x031E)
            Dispatcher.InvokeAsync(RefreshSurface);
        if (msg is NativeMethods.WM_DPICHANGED or NativeMethods.WM_DISPLAYCHANGE ||
            msg == TaskbarHostMessagePolicy.WmSettingChange && wParam == TaskbarHostMessagePolicy.SpiSetWorkArea)
        {
            _foregroundSamplingSession.Invalidate(clearDecision: false);
            ScheduleDpiRecovery(hwnd);
        }

        return IntPtr.Zero;
    }

    private void ScheduleDpiRecovery(IntPtr hwnd)
    {
        if (_isClosing || DisplaySuspended || _dpiRecoveryQueued)
            return;

        _dpiRecoveryQueued = true;
        _dpiDragVersion = _dragVersion;
        _sizeAnimationTimer.Stop();
        StopPositionAnimationAtCurrentPosition();
        PlayerMenu.IsOpen = false;

        if (NativeMethods.GetWindowRect(hwnd, out var windowRect))
        {
            var workArea = MonitorUtil.GetMonitor(hwnd).workArea;
            if (workArea.Width > 0 && workArea.Height > 0)
            {
                var centerX = (windowRect.Left + windowRect.Right) / 2.0;
                var centerY = (windowRect.Top + windowRect.Bottom) / 2.0;
                _dpiNormalizedCenter = new Point(
                    Math.Clamp((centerX - workArea.Left) / workArea.Width, 0, 1),
                    Math.Clamp((centerY - workArea.Top) / workArea.Height, 0, 1));
            }
        }

        Dispatcher.BeginInvoke(RecoverAfterDpiChange, DispatcherPriority.ContextIdle);
    }

    private void RecoverAfterDpiChange()
    {
        _dpiRecoveryQueued = false;
        if (DisplaySuspended) { _dpiNormalizedCenter = null; return; }
        if (_isDragging || _dpiDragVersion != _dragVersion)
        {
            _dpiNormalizedCenter = null;
            if (!_isDragging && !_isClosing) ApplyPendingSizeRequest();
            return;
        }
        if (_isClosing)
            return;

        InvalidateMeasure();
        InvalidateArrange();
        InvalidateVisual();
        UpdateLayout();

        var workArea = GetCurrentWorkArea();
        var center = _dpiNormalizedCenter ?? new Point(0.5, 0);
        _dpiNormalizedCenter = null;
        var dockedEdge = !IsBall && SettingsManager.Current.DynamicIslandEdgeDocked
            ? SettingsManager.Current.DynamicIslandEdge
            : (DynamicIslandEdge?)null;
        var restoredPosition = DynamicIslandPositionCalculator.GetDpiRestoredPosition(
            workArea,
            Width,
            Height,
            center,
            dockedEdge);
        if (ReadIslandPoint().HasValue) RestoreSavedPosition();
        else SetPosition(_isExpanded ? restoredPosition : GetCollapsedPosition(), animated: false);
        MediaControl.RefreshDesiredSize();
        ApplyPendingSizeRequest();
    }

    /// <summary>
    /// 将不可变媒体快照转发到呈现控件，并在内容尺寸变化后保持当前边缘锚点。
    /// Applies an immutable media snapshot to the presentation control while preserving the current edge anchor after size changes.
    /// </summary>
    public void ApplySnapshot(MediaSnapshot snapshot) => ApplySnapshotCore(snapshot, fromMediaSession: false);

    internal void ApplyMediaSessionSnapshot(MediaSnapshot snapshot) => ApplySnapshotCore(snapshot, fromMediaSession: true);

    private void ApplySnapshotCore(MediaSnapshot snapshot, bool fromMediaSession)
    {
        if (_isClosing)
            return;

        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ApplySnapshotCore(snapshot, fromMediaSession), DispatcherPriority.Background);
            return;
        }

        if (_isClosing)
            return;

        var wasVisible = Visibility == Visibility.Visible;
        bool refreshAppearance = !fromMediaSession || _lastSnapshot is null ||
            _lastSnapshot.IsConnected != snapshot.IsConnected || _lastSnapshot.SourceId != snapshot.SourceId ||
            _lastSnapshot.IsPlaying != snapshot.IsPlaying || !ReferenceEquals(_lastSnapshot.Artwork, snapshot.Artwork);
        if (_trayAudioMenu?.IsShowing(TaskbarCompactFlyoutMode.Volume) == true &&
            (_lastSnapshot?.IsConnected != snapshot.IsConnected ||
             !string.Equals(_lastSnapshot?.SourceId, snapshot.SourceId, StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(_lastSnapshot?.SourceName, snapshot.SourceName, StringComparison.OrdinalIgnoreCase)))
        {
            _menuVolume = null;
            _trayAudioMenu.Dismiss();
        }
        PreviousItem.IsEnabled = snapshot.IsConnected && snapshot.CanSkipPrevious;
        NextItem.IsEnabled = snapshot.IsConnected && snapshot.CanSkipNext;
        if (IsBall)
        {
            if (refreshAppearance || _lastSnapshot?.Title != snapshot.Title || _lastSnapshot?.Artist != snapshot.Artist)
            {
                BallArt.ImageSource = snapshot.IsConnected ? snapshot.Artwork : null;
                BallPaused.Visibility = snapshot.IsConnected && !snapshot.IsPlaying ? Visibility.Visible : Visibility.Collapsed;
                BallButton.ToolTip = snapshot.IsConnected
                    ? string.Join(" · ", new[] { snapshot.Title, snapshot.Artist }.Where(s => !string.IsNullOrWhiteSpace(s)))
                    : null;
            }
            _lastSnapshot = snapshot;
            return;
        }
        _lastSnapshot = snapshot;
        if (!snapshot.IsConnected)
        {
            MediaControl.UpdateSongInfo(snapshot);
            if (refreshAppearance) MediaControl.ApplyAppearanceSettings();
            Visibility = Visibility.Visible;
            if (!wasVisible)
                Dispatcher.BeginInvoke(_foregroundSamplingSession.RequestRefresh, DispatcherPriority.ContextIdle);
            if (_isDragging)
                return;
            if (SettingsManager.Current.DynamicIslandEdgeDocked && !IsCursorWithinWindow())
                Collapse(animated: true);
            else
                Expand(animated: true);
            return;
        }

        ApplyLayoutSettings(SettingsManager.Current.LayoutOrientationMode);
        MediaControl.UpdateSongInfo(snapshot);
        if (refreshAppearance) MediaControl.ApplyAppearanceSettings();
        Visibility = Visibility.Visible;
        if (!wasVisible)
            Dispatcher.BeginInvoke(_foregroundSamplingSession.RequestRefresh, DispatcherPriority.ContextIdle);

        if (_isDragging)
            return;

        if (snapshot.IsPlaying)
        {
            Expand(animated: true);
        }
        else
        {
            if (SettingsManager.Current.DynamicIslandEdgeDocked && !IsCursorWithinWindow())
                Collapse(animated: true);
            else
                Expand(animated: true);
        }
    }

    /// <summary>
    /// 应用已规范化的布局方向，并重新测量窗口和输入区域。
    /// Applies the normalized layout orientation and remeasures the window and its input region.
    /// </summary>
    public void ApplyLayoutSettings(LayoutOrientationMode mode)
    {
        if (IsBall) return;
        var orientation = mode == LayoutOrientationMode.Vertical
            ? LayoutOrientation.Vertical
            : LayoutOrientation.Horizontal;

        var lengthScalePercent = SettingsManager.Current.LayoutLengthScalePercent;
        var thicknessScalePercent = SettingsManager.Current.LayoutThicknessScalePercent;
        int fontPercent = SettingsManager.Current.TaskbarExperience.Normalize().MediaFontSizePercent;
        if (_appliedOrientation == orientation && fontPercent == _appliedMediaFontSizePercent &&
            lengthScalePercent.Equals(_appliedLengthScalePercent) &&
            thicknessScalePercent.Equals(_appliedThicknessScalePercent))
            return;

        MediaControl.ApplyLayout(WindowMode.DynamicIsland, orientation);
        var canvas = MediaControl.CurrentLayout?.Canvas;
        if (canvas is null)
            return;

        _appliedMediaFontSizePercent = fontPercent;
        _appliedOrientation = orientation;
        _appliedLengthScalePercent = lengthScalePercent;
        _appliedThicknessScalePercent = thicknessScalePercent;
        Width = canvas.Width;
        Height = canvas.Height;
        MediaControl.RefreshDesiredSize();

        if (!IsLoaded)
        {
            RestoreSavedPosition();
            return;
        }

        if (!_isDragging)
            SetPosition(_isExpanded ? GetExpandedPosition() : GetCollapsedPosition(), animated: false);
    }

    /// <summary>
    /// 在主题或外观设置变化后重新应用窗口材质及控件资源。
    /// Reapplies window material and control resources after theme or appearance settings change.
    /// </summary>
    private void IslandSystemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast)) Dispatcher.InvokeAsync(RefreshSurface);
    }

    private void IslandSettingChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(AppSettings.DynamicIslandLeft) or nameof(AppSettings.DynamicIslandTop))
            Dispatcher.InvokeAsync(() =>
            {
                if (!IsLoaded || _isClosing || DisplaySuspended || _isDragging) return;
                _isExpanded = IsBall || !SettingsManager.Current.DynamicIslandEdgeDocked ||
                    MediaControl.IsPlaying || ReadIslandPoint() is null;
                RestoreSavedPosition();
            });
        if (e.PropertyName is not (null or nameof(AppSettings.DynamicIslandEdge) or nameof(AppSettings.DynamicIslandEdgeDocked)
            or nameof(AppSettings.DynamicIslandBackgroundMode))) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (_isClosing || _isDragging || IsBall || !IsLoaded) return;
            ApplyAppearanceSettings();
            if (!SettingsManager.Current.DynamicIslandEdgeDocked) _isExpanded = true;
            SetPosition(_isExpanded ? GetExpandedPosition() : GetCollapsedPosition(), animated: false);
        });
    }

    private void SyncBallColors()
    {
        BallButton.Background = SystemParameters.HighContrast ? SystemColors.WindowBrush :
            new SolidColorBrush(Color.FromArgb(0xF4, 0x14, 0x15, 0x19));
        BallButton.Foreground = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : Brushes.White;
    }

    private void RefreshSurface()
    {
        if (_isClosing) return;
        _menuAppearance.ApplyPerPixelSurface(this);
        if (IsBall) SyncBallColors();
        else _foregroundSamplingSession.ResetForThemeChange(ApplyAppearanceSettings);
    }

    private void IslandTierChanged(object? sender, HardwarePerformanceTierChangedEventArgs e)
    {
        if (_isClosing) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing) return;
            ApplyAppearanceSettings();
            MediaControl.ApplyPerformanceTierSettings();
        });
    }

    private void SyncForegroundTimer()
    {
        _foregroundSamplingTimer.Interval = TimeSpan.FromMilliseconds(
            HardwarePerformanceTierPolicy.CurrentTier == HardwarePerformanceTier.Minimal ? 4000 : 1500);
        if (IsLoaded && !IsBall && !_isClosing && !DisplaySuspended && !SystemParameters.HighContrast &&
            SettingsManager.Current.Appearance.PlayerForegroundMode == PlayerForegroundMode.Automatic &&
            SettingsManager.Current.DynamicIslandBackgroundMode == DynamicIslandBackgroundMode.Transparent)
            _foregroundSamplingTimer.Start();
        else
            _foregroundSamplingTimer.Stop();
    }

    public void ApplyAppearanceSettings()
    {
        SyncForegroundTimer();
        if (IsBall) return;
        MediaControl.ApplyAppearanceSettings();
        if (SettingsManager.Current.Appearance.PlayerForegroundMode == PlayerForegroundMode.Automatic &&
            SettingsManager.Current.DynamicIslandBackgroundMode == DynamicIslandBackgroundMode.Transparent)
        {
            Dispatcher.BeginInvoke(_foregroundSamplingSession.RequestRefresh, DispatcherPriority.ContextIdle);
        }
        else
        {
            _foregroundSamplingSession.Invalidate(clearDecision: true);
        }
    }

    private AdaptiveForegroundSamplingSession.Region? GetAdaptiveForegroundSampleBounds()
    {
        if (IsBall || _isClosing || DisplaySuspended || _isDragging || _dpiRecoveryQueued || _positionAnimationActive ||
            _sizeAnimationTimer.IsEnabled || Visibility != Visibility.Visible ||
            SettingsManager.Current.Appearance.PlayerForegroundMode != PlayerForegroundMode.Automatic ||
            SettingsManager.Current.DynamicIslandBackgroundMode != DynamicIslandBackgroundMode.Transparent)
        {
            return null;
        }

        if (_windowSource is null || !NativeMethods.GetWindowRect(_windowSource.Handle, out var box) ||
            !MediaControl.TryGetForegroundSampleBounds(out var bounds)) return null;
        var work = MonitorUtil.GetMonitor(_windowSource.Handle).workArea;
        int y = box.Bottom + 6 <= work.Bottom ? box.Bottom + 2 : box.Top - 6;
        if (y < work.Top || bounds.Width <= 0) return null;
        var strip = new Int32Rect(bounds.X, y, bounds.Width, 4);
        return new(strip, true, new ScreenBackgroundSampler.TaskbarSurface(_windowSource.Handle, 0, bounds));
    }

    private void MediaControl_DesiredSizeChanged(object? sender, MediaBarSizeRequestEventArgs eventArgs)
    {
        var request = eventArgs.Request;
        if (_isClosing || _appliedOrientation is not { } orientation)
            return;

        // 拖动或收起/展开的位置动画期间保留最新请求，动画结束后再应用。
        // Keep the latest request during drag or position animation and apply it afterwards.
        if (_isDragging || _positionAnimationActive || _dpiRecoveryQueued)
        {
            _pendingSizeRequest = request;
            return;
        }

        ApplyDesiredSizeRequest(request, orientation);
    }

    /// <summary>在全局左键点击位于菜单外时关闭右键菜单。 / Closes the context menu after a global left click outside it.</summary>
    public void CloseContextMenuIfOutside(int screenX, int screenY) =>
        ContextMenuHelper.CloseIfOutside(PlayerMenu, screenX, screenY);

    /// <summary>关闭灵动岛媒体菜单。/ Closes the dynamic-island media menu.</summary>
    internal void ClosePlayerMenu() => PlayerMenu.IsOpen = false;

    /// <summary>
    /// 用最新会话列表与未连接播放器诊断重建灵动岛的媒体源菜单。
    /// 非 UI 线程调用始终以非阻塞方式派发到后台优先级，消除同步 <c>Dispatcher.Invoke</c> 死锁风险。
    /// Rebuilds the dynamic-island media-source menu from the latest session list and unconnected-player diagnostics.
    /// Off-UI callers always dispatch asynchronously at Background priority, eliminating synchronous <c>Dispatcher.Invoke</c> deadlock risks.
    /// </summary>
    public void ApplySessions(
        IReadOnlyList<MediaSessionOption> options,
        IReadOnlyList<UnconnectedPlayerDiagnostic>? diagnostics = null)
    {
        if (_isClosing)
            return;

        if (!Dispatcher.CheckAccess())
        {
            var optionSnapshot = options.ToArray();
            var diagnosticSnapshot = diagnostics?.ToArray();
            Dispatcher.BeginInvoke(() => ApplySessions(optionSnapshot, diagnosticSnapshot), DispatcherPriority.Background);
            return;
        }

        if (_isClosing)
            return;

        MediaSourceMenu.Populate(SessionsMenuItem, options, diagnostics,
            _viewModel.SelectMediaSessionCommand, _viewModel.ReconnectMediaSessionCommand,
            playerId => ConnectionGuideRequested?.Invoke(this, playerId));
    }

    private void Expand(bool animated)
    {
        if (_isDragging)
            return;

        if (_sizeAnimationTimer.IsEnabled)
        {
            _isExpanded = true;
            Visibility = Visibility.Visible;
            return;
        }

        var target = GetExpandedPosition();
        if (_isExpanded && IsPositionTarget(target))
        {
            Visibility = Visibility.Visible;
            return;
        }

        _isExpanded = true;
        Visibility = Visibility.Visible;
        SetPosition(target, animated);
    }

    private void Collapse(bool animated)
    {
        if (_isDragging || IsBall || PlayerMenu.IsOpen || IsTrayAudioMenuVisible || SettingsManager.Current.DynamicIslandLeft is null)
            return;

        if (_sizeAnimationTimer.IsEnabled)
        {
            _isExpanded = false;
            return;
        }

        var target = GetCollapsedPosition();
        if (!_isExpanded && IsPositionTarget(target))
            return;

        _isExpanded = false;
        SetPosition(target, animated);
    }

    private void Canvas_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ChangedButton != System.Windows.Input.MouseButton.Left ||
            MediaControl.IsUpdateOverlayActive ||
            e.OriginalSource is DependencyObject source &&
            (FindAncestor<System.Windows.Controls.Primitives.ButtonBase>(source) is not null || IsMediaAction(source)))
        {
            return;
        }

        MovePlayer();
    }

    private void ReturnToTaskbar(object sender, RoutedEventArgs e)
    {
        SettingsManager.Current.TaskbarBarEnabled = true;
        SettingsManager.Current.CapsulePlacement = CapsuleHost.Taskbar;
    }

    private void Ball_Click(object sender, RoutedEventArgs e)
    {
        if (_restoreUpdate) UpdateOverlayRestoreRequested?.Invoke(this, EventArgs.Empty);
        else if (_lastSnapshot is { IsConnected: true, CanPlayPause: true }) _ = _viewModel.ToggleDisplayedPlaybackAsync(_lastSnapshot.SourceId, _lastSnapshot.IsPlaying);
        else if (_lastSnapshot is not { IsConnected: true }) Execute(_viewModel.OpenSettingsCommand);
    }

    private void Ball_Pressed(object sender, System.Windows.Input.MouseButtonEventArgs e) =>
        _ballPress = e.GetPosition(BallButton);

    private void Ball_Move(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!BallButton.IsMouseCaptured || e.LeftButton != System.Windows.Input.MouseButtonState.Pressed || _isDragging)
            return;
        var delta = e.GetPosition(BallButton) - _ballPress;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        e.Handled = true;
        BallButton.ReleaseMouseCapture();
        MovePlayer();
    }

    private void MovePlayer()
    {
        _isDragging = true;
        _dragVersion++;
        _foregroundSamplingSession.Invalidate(clearDecision: false);
        StopPositionAnimationAtCurrentPosition();
        _isExpanded = true;

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            return;
        }
        finally
        {
            _isDragging = false;
            _dragVersion++;
        }

        _temporaryMonitor = false;
        if (IsBall)
        {
            SaveCurrentExpandedPosition();
            SettingsManager.Current.DynamicIslandEdgeDocked = false;
            SetPosition(GetExpandedPosition(), animated: false);
            return;
        }
        var edgeDocked = SaveDraggedPositionAndEdge();
        if (!MediaControl.IsPlaying && edgeDocked)
        {
            Collapse(animated: true);
            if (!_positionAnimationActive)
                ApplyPendingSizeRequest();
        }
        else
        {
            ApplyPendingSizeRequest();
        }
        Dispatcher.BeginInvoke(_foregroundSamplingSession.RequestRefresh, DispatcherPriority.ContextIdle);
    }

    private void Window_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isExpanded && !_isDragging)
            Expand(animated: true);
    }

    private void Window_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!MediaControl.IsPlaying && !_isDragging && SettingsManager.Current.DynamicIslandEdgeDocked &&
            !IsCursorWithinWindow())
            Collapse(animated: true);
    }

    /// <summary>
    /// 使用系统屏幕光标判断指针是否仍在灵动岛窗口内。
    /// Uses the native screen cursor position to determine whether the pointer remains inside the island.
    /// </summary>
    private bool IsCursorWithinWindow()
    {
        if (!NativeMethods.GetCursorPos(out var cursor))
            return false;

        try
        {
            var cursorInWindow = PointFromScreen(new Point(cursor.X, cursor.Y));
            return cursorInWindow.X >= 0 && cursorInWindow.X <= ActualWidth &&
                   cursorInWindow.Y >= 0 && cursorInWindow.Y <= ActualHeight;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>释放灵动岛窗口资源和消息钩子。/ Releases dynamic-island resources and message hooks.</summary>
    /// <summary>用户点击灵动岛胶囊更新进度条时触发，请求还原完整更新窗口。 / Raised when clicking the Dynamic Island update overlay to restore the update card.</summary>
    public event EventHandler? UpdateOverlayRestoreRequested;

    /// <summary>同步最小化后的软件更新胶囊进度状态到灵动岛。 / Applies minimized software-update progress state onto the Dynamic Island capsule.</summary>
    public void ApplyUpdateOverlay(CapsuleUpdateBannerState state)
    {
        if (IsBall) _restoreUpdate = state.IsActive;
        else MediaControl.ApplyUpdateOverlay(state);
    }

    private void MediaControl_UpdateOverlayRestoreRequested(object? sender, EventArgs e) =>
        UpdateOverlayRestoreRequested?.Invoke(this, EventArgs.Empty);

    protected override void OnClosed(EventArgs e)
    {
        _isClosing = true;
        HardwarePerformanceTierPolicy.TierChanged -= IslandTierChanged;
        _pruneCoordinator.LevelChanged -= OnPruneLevelChanged;
        SettingsManager.SettingsChanged -= IslandSettingChanged;
        SystemParameters.StaticPropertyChanged -= IslandSystemChanged;
        MediaControl.ReleaseCapsuleResources();
        _trayAudio.OutputDeviceChanged -= SyncTrayOutput;
        _trayAudio.VolumeWriteFailed -= OnTrayVolumeWriteFailed;
        _trayAudioMenu?.Dispose();
        if (_windowSource is not null)
        {
            _windowSource.RemoveHook(WindowProc);
            _windowSource = null;
        }
        _sizeAnimationTimer.Stop();
        _foregroundSamplingTimer.Stop();
        _foregroundSamplingSession.Dispose();
        BeginAnimation(TopProperty, null);
        BeginAnimation(LeftProperty, null);
        MediaControl.RequestPlaybackAsync = null;
        MediaControl.SkipPreviousRequested -= MediaControl_SkipPreviousRequested;
        MediaControl.SkipNextRequested -= MediaControl_SkipNextRequested;
        MediaControl.ActivateSourceRequested -= MediaControl_ActivateSourceRequested;
        MediaControl.DesiredSizeChanged -= MediaControl_DesiredSizeChanged;
        MediaControl.UpdateOverlayRestoreRequested -= MediaControl_UpdateOverlayRestoreRequested;
        base.OnClosed(e);
    }

    private void MediaControl_SkipPreviousRequested(object? sender, EventArgs e) =>
        Execute(_viewModel.SkipPreviousCommand);

    private void MediaControl_SkipNextRequested(object? sender, EventArgs e) =>
        Execute(_viewModel.SkipNextCommand);

    private void MediaControl_ActivateSourceRequested(object? sender, EventArgs e) =>
        Execute(_viewModel.ActivateMediaSourceCommand);

    private static void Execute(System.Windows.Input.ICommand command)
    {
        if (command.CanExecute(null))
            command.Execute(null);
    }

    private void SaveCurrentExpandedPosition()
    {
        if (double.IsNaN(Left) || double.IsNaN(Top))
            return;

        var position = DynamicIslandPositionCalculator.ClampPosition(
            GetCurrentWorkArea(),
            Width,
            Height,
            new Point(Left, Top));
        SaveIslandPoint(position);
    }

    private bool SaveDraggedPositionAndEdge()
    {
        var workArea = GetCurrentWorkArea();
        var clampedPosition = DynamicIslandPositionCalculator.ClampPosition(
            workArea,
            Width,
            Height,
            new Point(Left, Top));
        SetPosition(clampedPosition, animated: false);

        SaveIslandPoint(clampedPosition);
        var edge = DynamicIslandPositionCalculator.FindDockedEdge(
            clampedPosition.X,
            clampedPosition.Y,
            Width,
            Height,
            workArea,
            EdgeDockThresholdDip);
        SettingsManager.Current.DynamicIslandEdgeDocked = edge is not null;
        if (edge is { } dockedEdge)
            SettingsManager.Current.DynamicIslandEdge = dockedEdge;
        return edge is not null;
    }

    // Before Show WPF consumes system DIPs. A live window uses its own DPI.
    private double IslandScale => PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ??
        Math.Max(1, NativeMethods.GetDpiForSystem() / 96d);

    private void SaveIslandPoint(Point point)
    {
        if (DisplaySuspended || _temporaryMonitor || _dpiRecoveryQueued) return;
        double ratio = IslandScale / Math.Max(1, NativeMethods.GetDpiForSystem() / 96d);
        SettingsManager.Current.DynamicIslandLeft = point.X * ratio;
        SettingsManager.Current.DynamicIslandTop = point.Y * ratio;
    }

    private Point? ReadIslandPoint()
    {
        if (SettingsManager.Current.DynamicIslandLeft is not { } x || SettingsManager.Current.DynamicIslandTop is not { } y)
            return null;
        double ratio = Math.Max(1, NativeMethods.GetDpiForSystem() / 96d) / IslandScale;
        return new Point(x * ratio, y * ratio);
    }

    private void RestoreSavedPosition()
    {
        if (DisplaySuspended || !double.IsFinite(Width) || !double.IsFinite(Height)) return;
        var point = ReadIslandPoint();
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0)
        {
            if (point is { } startup) SetPosition(startup, animated: false);
            return;
        }
        var monitors = MonitorUtil.GetMonitors();
        var physical = point is { } p ? new Point(p.X * IslandScale, p.Y * IslandScale) : default;
        var screen = point.HasValue ? monitors.FirstOrDefault(m => m.monitorArea.Contains(physical)) : default;
        _temporaryMonitor = point.HasValue && screen.dpiX == 0;
        if (screen.dpiX == 0) screen = monitors.FirstOrDefault(m => m.isPrimary);
        if (screen.dpiX == 0 || screen.dpiY == 0) return;
        double sx = screen.dpiX / 96d, sy = screen.dpiY / 96d;
        var work = new Rect(screen.workArea.Left / sx, screen.workArea.Top / sy,
            screen.workArea.Width / sx, screen.workArea.Height / sy);
        var target = DynamicIslandPositionCalculator.GetExpandedPosition(work, Width, Height,
            point.HasValue ? physical.X / sx : null, point.HasValue ? physical.Y / sy : null);
        if (MonitorUtil.GetMonitor(handle).deviceId != screen.deviceId)
            NativeMethods.SetWindowPos(handle, 0, (int)Math.Round(target.X * sx), (int)Math.Round(target.Y * sy),
                (int)Math.Ceiling(Width * sx), (int)Math.Ceiling(Height * sy), NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER);
        SetPosition(_isExpanded ? GetExpandedPosition() : GetCollapsedPosition(), animated: false);
    }

    private Point GetExpandedPosition()
    {
        var saved = ReadIslandPoint();
        var work = GetCurrentWorkArea();
        var point = DynamicIslandPositionCalculator.GetExpandedPosition(work, Width, Height, saved?.X, saved?.Y);
        if (IsBall || !SettingsManager.Current.DynamicIslandEdgeDocked) return point;
        return DynamicIslandPositionCalculator.GetDpiRestoredPosition(work, Width, Height,
            new Point((point.X + Width / 2 - work.Left) / Math.Max(1, work.Width),
                      (point.Y + Height / 2 - work.Top) / Math.Max(1, work.Height)), SettingsManager.Current.DynamicIslandEdge);
    }

    private Point GetCollapsedPosition()
    {
        var expanded = GetExpandedPosition();
        if (IsBall || !SettingsManager.Current.DynamicIslandEdgeDocked) return expanded;
        var work = GetCurrentWorkArea();
        var target = DynamicIslandPositionCalculator.GetCollapsedPosition(work, Width, Height,
            SettingsManager.Current.DynamicIslandEdge, EdgeRevealDip, expanded.X, expanded.Y);
        if (!IsLoaded) return target;
        double scale = IslandScale;
        var monitor = MonitorUtil.GetMonitor(new WindowInteropHelper(this).Handle);
        var outer = new Rect(target.X * scale, target.Y * scale, Width * scale, Height * scale);
        bool crossesSeam = MonitorUtil.GetMonitors().Any(m => m.deviceId != monitor.deviceId &&
            Rect.Intersect(outer, m.monitorArea) is { Width: > 0, Height: > 0 });
        // A shared edge or a reserved taskbar band is not an off-screen parking space.
        var area = monitor.monitorArea;
        bool reserved = SettingsManager.Current.DynamicIslandEdge switch
        {
            DynamicIslandEdge.Left => monitor.workArea.Left > area.Left,
            DynamicIslandEdge.Right => monitor.workArea.Right < area.Right,
            DynamicIslandEdge.Bottom => monitor.workArea.Bottom < area.Bottom,
            _ => monitor.workArea.Top > area.Top
        };
        return crossesSeam || reserved ? expanded : target;
    }

    private Rect GetCurrentWorkArea()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
            return SystemParameters.WorkArea;

        var physicalArea = MonitorUtil.GetMonitor(handle).workArea;
        var transformFromDevice = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice;
        var relativeTopLeft = transformFromDevice?.Transform(physicalArea.TopLeft) ?? physicalArea.TopLeft;
        var relativeBottomRight = transformFromDevice?.Transform(physicalArea.BottomRight) ?? physicalArea.BottomRight;
        return new Rect(
            relativeTopLeft.X,
            relativeTopLeft.Y,
            relativeBottomRight.X - relativeTopLeft.X,
            relativeBottomRight.Y - relativeTopLeft.Y);
    }

    private static T? FindAncestor<T>(DependencyObject? source) where T : DependencyObject
    {
        while (source is not null)
        {
            if (source is T match)
                return match;
            source = WindowHelper.GetInputParent(source);
        }

        return null;
    }

    private static bool IsMediaAction(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is FrameworkElement { Tag: "MediaAction" })
                return true;
            source = WindowHelper.GetInputParent(source);
        }

        return false;
    }

    private sealed class MainWindowDataContext
    {
        public MainWindowViewModel ViewModel { get; }

        public MainWindowDataContext(MainWindowViewModel viewModel) => ViewModel = viewModel;
    }
}
