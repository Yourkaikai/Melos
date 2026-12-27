using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;

namespace AFMediaBar.ViewModels.Windows;

/// <summary>
/// 协调托盘音频面板的设备预览、应用音量和滚轮语义。
///
/// 状态文本与空间音效文本是代码拼出来的，因此订阅语言变化并整批重发属性变更；托盘图标提示是悬停与滚动时重建的，
/// 不需要在这里缓存。
/// Coordinates device preview, application volume, and tray-wheel semantics for the audio flyout.
///
/// The status text and the spatial-audio text are composed in code, so the view model subscribes to language changes and
/// republishes every property; the tray icon tooltip is rebuilt on hover and on scroll and is therefore not cached here.
/// </summary>
public partial class AudioControlViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan DeviceApplyDelay =
        TimeSpan.FromMilliseconds(AudioApplyPolicy.OutputDevicePreviewDelayMilliseconds);
    private static readonly TimeSpan VolumeApplyDelay =
        TimeSpan.FromMilliseconds(AudioApplyPolicy.ApplicationVolumeDelayMilliseconds);
    private readonly AudioDeviceService _deviceService;
    private readonly SpatialAudioService _spatialAudioService;
    private readonly ApplicationVolumeService _volumeService;
    private readonly AudioInteractionService _audioInteraction;
    private readonly MediaSessionService _mediaSessionService;
    private readonly ShellTrayIconService _trayIconService;
    private readonly NativeMouseInputMonitor _mouseInputMonitor;
    private readonly LocalizationService _localization;
    private readonly Dictionary<string, int> _volumeApplyVersions = new(StringComparer.OrdinalIgnoreCase);
    private readonly PanelAudioCommandQueue _volumeWrites = new();
    private int _nextVolumeApplyVersion;
    private int _deviceApplyVersion;
    private int _listedOutputVersion = -1;
    private int _pendingTrayOutputVersion;
    private (int Version, string Id)? _devicePreview;
    private int OutputVersion => _audioInteraction.OutputMonitor.DefaultOutputVersion;
    private bool _isRefreshing;
    private bool _isPreviewingOutputDevice;
    private int _pendingTrayDeviceSteps;
    private bool _isProcessingTrayDevice;
    private int _pendingTrayVolumeSteps;
    private AudioInteractionService.VolumeContext _pendingTrayVolumeContext;
    private bool _isProcessingTrayVolume;
    private int _tooltipRefreshVersion;
    private int _tooltipSourceVersion = -1;
    private string? _tooltipSourceId;
    private string? _tooltipSourceName;
    private bool _checkingTrayPointer;
    private long _trayActionVersion;
    private long _trayLeftWheelPress;
    private long _trayRightWheelPress;
    private readonly DispatcherTimer _trayTooltipTimer;
    private WheelGestureSlot? _appliedTrayWheelSlot;
    private bool _trayWheelResultShown;
    private Task? _trayHintRead;
    private long _nextTrayValueRead;
    private bool _disposed;
    private readonly CancellationTokenSource _refreshLifetime = new();
    private int _spatialRead;

    public ObservableCollection<AudioDeviceOption> OutputDevices { get; } = [];
    public ObservableCollection<ApplicationVolumeItemViewModel> Applications { get; } = [];

    [ObservableProperty] private AudioDeviceOption? _selectedOutputDevice;
    [ObservableProperty] private string _spatialAudioText = Translations.Get("Audio.Spatial.Unavailable");
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _deviceReadFailed;

    public ICommand RefreshCommand { get; }
    public ICommand OpenSpatialAudioSettingsCommand { get; }

    public event Action<TrayIconBounds?, long>? FlyoutToggleRequested;
    internal event Action<TrayMenuRequest>? TrayContextMenuRequested;
    public event EventHandler? SettingsOpenRequested;

    /// <summary>
    /// 请求在托盘图标处打开输出设备菜单。 / Requests the output-device menu at the tray icon.
    /// </summary>
    public event Action<TrayIconBounds?, long>? OutputDeviceMenuRequested;

    /// <summary>请求在托盘图标处打开当前应用音量菜单。/ Requests the current application's volume menu to open at the tray icon.</summary>
    public event Action<TrayIconBounds?, long>? CurrentAppVolumeMenuRequested;

    /// <summary>
    /// 创建音频面板状态协调器；设备、应用音量和提示状态均通过注入服务异步刷新。
    /// Creates the audio-panel state coordinator; devices, application volume, and tooltip state are refreshed asynchronously through injected services.
    /// </summary>
    /// <param name="localization">界面语言服务：语言变化时让全部绑定重新取值。/ The interface-language service, which makes every binding re-read its text when the language changes.</param>
    public AudioControlViewModel(
        AudioDeviceService deviceService,
        SpatialAudioService spatialAudioService,
        ApplicationVolumeService volumeService,
        AudioInteractionService audioInteraction,
        MediaSessionService mediaSessionService,
        ShellTrayIconService trayIconService,
        NativeMouseInputMonitor mouseInputMonitor,
        LocalizationService localization)
    {
        _deviceService = deviceService;
        _spatialAudioService = spatialAudioService;
        _volumeService = volumeService;
        _audioInteraction = audioInteraction;
        _mediaSessionService = mediaSessionService;
        _trayIconService = trayIconService;
        _mouseInputMonitor = mouseInputMonitor;
        _localization = localization;

        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        OpenSpatialAudioSettingsCommand = new RelayCommand(OpenSpatialAudioSettings);
        _localization.LanguageChanged += OnLanguageChanged;
        _trayIconService.LeftClicked += OnTrayLeftClicked;
        _trayIconService.ContextMenuRequested += OnTrayContextMenuRequested;
        ConfigureTrayWheel();
        _mouseInputMonitor.WheelChanged += OnTrayWheelChanged;
        _mediaSessionService.SnapshotChanged += OnMediaSnapshotChanged;
        SettingsManager.InteractionSettingsChanged += OnInteractionSettingsChanged;
        // 气泡打开后按需轮询按键状态：托盘图标不提供按键事件，而"按住组合键"必须立刻反映到提示上。
        // Poll the modifier state while the bubble is open: the shell tray icon offers no key events, and "hold the chord key" has to
        // show up in the tooltip immediately.
        _trayTooltipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _trayTooltipTimer.Tick += OnTrayTooltipTimerTick;
        _trayIconService.TooltipOpening += OnTrayTooltipOpening;
        _trayIconService.TooltipClosing += EndTrayHover;
        _audioInteraction.OutputMonitor.DefaultOutputChanged += OnDefaultOutputChanged;
        _mouseInputMonitor.Start();
        _trayIconService.SetTrackHidden(SettingsManager.Current.Interaction.HideTrayTrackPreview);
        _trayIconService.UpdateTrack(_mediaSessionService.CurrentSnapshot);
        ApplyLightweightTrayHint();
    }

    /// <summary>
    /// 刷新输出设备、应用音量和空间音效状态。
    /// Refreshes output devices, application volumes, and spatial-audio state.
    /// </summary>
    public async Task RefreshAsync()
    {
        if (IsBusy || _disposed) return;

        IsBusy = true;
        var output = OutputVersion;
        var context = _audioInteraction.CurrentVolumeContext;
        var selection = _deviceApplyVersion;
        bool Current() => !_disposed && context == _audioInteraction.CurrentVolumeContext && selection == _deviceApplyVersion;
        try
        {
            var source = _mediaSessionService.SelectedSourceId;
            var name = _mediaSessionService.SelectedSourceName;
            var editVersions = Applications.Where(row => !_volumeApplyVersions.ContainsKey(row.ProcessName))
                .ToDictionary(row => row.ProcessName, row => row.EditVersion, StringComparer.OrdinalIgnoreCase);
            await AudioRefresh.RunAsync(_deviceService.GetDisplayDevicesAsync,
                token => _volumeService.GetApplications(source, name, token),
                devices =>
                {
                    if (!Current()) return;
                    ApplyOutputDevices(devices, output);
                    _ = RefreshSpatialAudioAsync(output);
                    UpdateTooltipFromLoadedState();
                },
                applications =>
                {
                    if (!Current()) return;
                    var rows = applications.Select(read =>
                    {
                        var application = read with
                    {
                        OutputVersion = output,
                        SourceId = read.IsCurrentMedia ? source : null,
                        SourceVersion = read.IsCurrentMedia ? context.SourceVersion : 0
                    };
                        var row = Applications.FirstOrDefault(existing => string.Equals(existing.ProcessName, application.ProcessName, StringComparison.OrdinalIgnoreCase));
                        if (row is null) return new ApplicationVolumeItemViewModel(application, QueueApplicationVolume);
                        row.Synchronize(application, !_volumeApplyVersions.ContainsKey(row.ProcessName) &&
                            editVersions.TryGetValue(row.ProcessName, out var edit) && row.EditVersion == edit);
                        return row;
                    }).ToArray();
                    ReconcileItems(Applications, rows);

                    StatusText = applications.Count == 0 ? Translations.Get("Audio.Status.NoSessions") : string.Empty;
                    UpdateTooltipFromLoadedState();
                },
                part =>
                {
                    if (!Current()) return;
                    if (part == AudioReadPart.Devices)
                    {
                        DeviceReadFailed = true;
                        SpatialAudioText = Translations.Get("Audio.Spatial.Unavailable");
                    }
                    else StatusText = Translations.Get("Panel.FullPanel.VolumeUnavailable");
                }, _refreshLifetime.Token);
        }
        catch (Exception exception)
        {
            if (Current()) StatusText = Translations.Get("Panel.Feedback.ReadFailed");
            Debug.WriteLine($"[AudioControlViewModel] Refresh failed: {exception}");
        }
        finally
        {
            IsBusy = false;
            if (!_disposed && (context != _audioInteraction.CurrentVolumeContext || selection != _deviceApplyVersion))
                _ = RefreshAsync();
        }
    }

    internal static void ReconcileItems<T>(ObservableCollection<T> current, IReadOnlyList<T> desired)
    {
        for (var i = current.Count - 1; i >= 0; i--)
            if (!desired.Contains(current[i])) current.RemoveAt(i);
        for (var i = 0; i < desired.Count; i++)
        {
            var index = current.IndexOf(desired[i]);
            if (index < 0) current.Insert(i, desired[i]);
            else if (index != i) current.Move(index, i);
        }
    }

    /// <summary>
    /// 根据托盘滚轮增量预览下一个输出设备。
    /// Previews the next output device for a tray-wheel delta.
    /// </summary>
    /// <param name="delta">滚轮增量 / Wheel delta.</param>
    public void PreviewOutputDeviceWheel(int delta)
    {
        if (_disposed || delta == 0) return;
        var output = OutputVersion;
        if (_pendingTrayOutputVersion != output) _pendingTrayDeviceSteps = 0;
        _pendingTrayOutputVersion = output;
        _pendingTrayDeviceSteps += TrayWheelPolicy.GetDeviceSteps(delta);
        _ = ProcessTrayDeviceAsync();
    }

    private void PreviewOutputDeviceSteps(int signedSteps)
    {
        if (OutputDevices.Count == 0 || signedSteps == 0)
        {
            return;
        }

        var current = Math.Max(0, SelectedOutputDevice is null ? 0 : OutputDevices.IndexOf(SelectedOutputDevice));
        var device = OutputDevices[WheelInput.MoveCircular(current, signedSteps, OutputDevices.Count)];

        _isPreviewingOutputDevice = true;
        try
        {
            SelectedOutputDevice = device;
        }
        finally
        {
            _isPreviewingOutputDevice = false;
        }

        // 单设备或循环回原设备时属性值不会变化，也必须即时刷新原生提示。
        // Refresh the native tooltip immediately even when one device or a full cycle keeps the same selection.
        SetTrayTooltip(AudioTooltipPolicy.BuildOutputDevice(device), wheelFeedback: true);
    }

    partial void OnSelectedOutputDeviceChanged(AudioDeviceOption? value)
    {
        if (!_isRefreshing && value is not null)
        {
            _ = SelectOutputDeviceAsync(value, _isPreviewingOutputDevice);
        }
    }

    internal (int Version, string? Id) CurrentOutput => _audioInteraction.OutputMonitor.DefaultOutput;
    internal event Action? OutputDeviceChanged;
    internal event Action<ApplicationVolumeItemViewModel>? VolumeWriteFailed;
    internal bool FlyoutVisible { get; set; }

    internal async Task<IReadOnlyList<AudioDeviceOption>> ReadMenuDevicesAsync()
    {
        var output = OutputVersion;
        var devices = await _deviceService.GetRenderDevicesAsync().WaitAsync(TimeSpan.FromSeconds(3));
        if (!_disposed && output == OutputVersion) ApplyOutputDevices(devices, output);
        return devices;
    }

    internal async Task<ApplicationVolumeItemViewModel?> ReadMenuVolumeAsync(MediaSnapshot source)
    {
        if (!source.IsConnected) return null;
        var volume = await Task.Run(() => _audioInteraction.GetMediaVolume(source.SourceId, source.SourceName))
            .WaitAsync(TimeSpan.FromSeconds(3));
        return volume is null ? null : new ApplicationVolumeItemViewModel(volume, QueueApplicationVolume);
    }

    internal async Task<bool> SelectOutputDeviceAsync(AudioDeviceOption device, bool defer, Func<bool>? stillOpen = null)
    {
        var output = OutputVersion;
        if (_isPreviewingOutputDevice && _listedOutputVersion != output) return false;
        var initialId = _listedOutputVersion == output
            ? OutputDevices.FirstOrDefault(d => d.IsDefault)?.Id : _audioInteraction.OutputMonitor.DefaultOutput.Id;
        var version = ++_deviceApplyVersion;
        _devicePreview = (output, device.Id);
        SetTrayTooltip(AudioTooltipPolicy.BuildOutputDevice(device), wheelFeedback: defer);
        try
        {
            if (defer) await Task.Delay(DeviceApplyDelay);

            bool Current() => AudioApplyPolicy.IsCurrent(_disposed, version, _deviceApplyVersion) &&
                (!defer || output == OutputVersion) && stillOpen?.Invoke() != false;
            if (!Current()) return false;

            var changed = await _audioInteraction.SwitchOutputIfNeededAsync(device, output, defer ? initialId : null, Current);
            if (!AudioApplyPolicy.IsCurrent(_disposed, version, _deviceApplyVersion)) return false;
            if (changed is null) return false;
            if (changed.Value) await RefreshAsync();
            return AudioApplyPolicy.IsCurrent(_disposed, version, _deviceApplyVersion);
        }
        catch (Exception exception)
        {
            if (AudioApplyPolicy.IsCurrent(_disposed, version, _deviceApplyVersion))
            {
                StatusText = Translations.Format("Audio.Status.SwitchOutputDeviceFailed", exception.Message);
                SetTrayTooltip(Translations.Get("Audio.Tooltip.SwitchOutputDeviceFailed"), wheelFeedback: defer);
            }
            return false;
        }
        finally
        {
            if (version == _deviceApplyVersion)
            {
                _devicePreview = null;
                var actual = _audioInteraction.OutputMonitor.DefaultOutput;
                if (!_disposed && !string.Equals(actual.Id, device.Id, StringComparison.OrdinalIgnoreCase))
                {
                    ApplyOutputDevices(AudioApplyPolicy.RebaseOutput(OutputDevices, actual.Id), actual.Version);
                    _ = RefreshAsync();
                }
            }
        }
    }

    private void QueueApplicationVolume(
        ApplicationVolumeItemViewModel application,
        int volumePercent,
        bool applyImmediately)
    {
        StartApplicationVolumeApply(
            application,
            volumePercent,
            applyImmediately ? TimeSpan.Zero : VolumeApplyDelay);
    }

    private void StartApplicationVolumeApply(
        ApplicationVolumeItemViewModel application,
        int volumePercent,
        TimeSpan delay)
    {
        var version = ++_nextVolumeApplyVersion;
        _volumeApplyVersions[application.ProcessName] = version;
        _ = ApplyApplicationVolumeAsync(application, volumePercent, version, delay);
    }

    private async Task ApplyApplicationVolumeAsync(
        ApplicationVolumeItemViewModel application,
        int volumePercent,
        int version,
        TimeSpan delay)
    {
        var snapshot = application.Snapshot;
        var edit = application.EditVersion;
        var mediaEdit = snapshot.SourceId is null ? 0 : _audioInteraction.BeginMediaEdit();
        bool IsCurrent() => !_disposed &&
            _volumeApplyVersions.TryGetValue(application.ProcessName, out var current) && current == version;
        string? error = null;
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay);
            }

            if (!await _volumeWrites.RunAsync(
                    () => Task.Run(() => _audioInteraction.ApplyVolumeChange(snapshot, volumePercent, false, mediaEdit,
                        () => !_disposed && edit == application.EditVersion)),
                    IsCurrent, CancellationToken.None))
                error = Translations.Get("Audio.Volume.Unavailable");
            else if (IsCurrent() && application.EditVersion == edit)
                application.ConfirmVolume(snapshot, volumePercent);
        }
        catch (Exception exception)
        {
            error = exception.Message;
        }
        finally
        {
            if (IsCurrent())
            {
                _volumeApplyVersions.Remove(application.ProcessName);
                if (error is not null)
                {
                    application.SynchronizeVolume(snapshot.VolumePercent);
                    VolumeWriteFailed?.Invoke(application);
                    if (FlyoutVisible) await RefreshAsync();
                    if (!_disposed)
                    {
                        StatusText = Translations.Format("Audio.Status.AdjustApplicationVolumeFailed", application.DisplayName, error);
                        SetTrayTooltip(Translations.Get("Audio.Tooltip.AdjustVolumeFailed"));
                    }
                }
            }
        }
    }

    private void ConfigureTrayWheel() => _mouseInputMonitor.TrayWheel.Configure(
        SettingsManager.Current.Interaction, () => _audioInteraction.CurrentVolumeContext);

    private void OnTrayWheelChanged(object? sender, TrayWheelEventArgs e)
    {
        if (_disposed) return;
        var interaction = SettingsManager.Current.Interaction.Normalize();
        var behavior = GlobalWheelGesturePolicy.ResolveTray(interaction, e.IsShiftDown, e.IsLeftButtonDown, e.IsRightButtonDown);
        if (e.Delta == 0 || behavior == TrayWheelBehavior.Disabled) return;
        var context = _audioInteraction.CurrentVolumeContext;
        if (e.VolumeContext is { } captured && captured != context) return;
        if (interaction.Modifier == InteractionModifier.LeftMouseButton && e.IsLeftButtonDown)
            _trayLeftWheelPress = e.LeftPressId;
        if (interaction.Modifier == InteractionModifier.RightMouseButton && e.IsRightButtonDown)
            _trayRightWheelPress = e.RightPressId;

        switch (behavior)
        {
            case TrayWheelBehavior.AdjustVolume:
                if (_pendingTrayVolumeContext != context)
                    _pendingTrayVolumeSteps = 0;
                _pendingTrayVolumeContext = context;
                _pendingTrayVolumeSteps += TrayWheelPolicy.GetVolumeSteps(e.Delta);
                _ = ProcessTrayVolumeAsync();
                break;
            case TrayWheelBehavior.SwitchOutputDevice:
                PreviewOutputDeviceWheel(e.Delta);
                break;
        }
    }

    private async Task ProcessTrayDeviceAsync()
    {
        if (_isProcessingTrayDevice)
            return;

        _isProcessingTrayDevice = true;
        try
        {
            while (_pendingTrayDeviceSteps != 0)
            {
                var output = _pendingTrayOutputVersion;
                if (output != OutputVersion || !await LoadOutputDevicesForTrayAsync(output))
                {
                    // 旧查询失败也不能吞掉新端点的第一格。 / An obsolete query must not consume the next endpoint's first step.
                    if (_pendingTrayOutputVersion == output) _pendingTrayDeviceSteps = 0;
                    continue;
                }
                if (_disposed) return;
                if (OutputDevices.Count == 0)
                {
                    _pendingTrayDeviceSteps = 0;
                    SetTrayTooltip(AudioTooltipPolicy.BuildOutputDevice(null), wheelFeedback: true);
                    return;
                }

                var steps = _pendingTrayDeviceSteps;
                _pendingTrayDeviceSteps = 0;
                PreviewOutputDeviceSteps(steps);
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[AudioControlViewModel] Tray device preview failed: {exception}");
            _pendingTrayDeviceSteps = 0;
            SetTrayTooltip(Translations.Get("Audio.Tooltip.SwitchOutputDeviceFailed"), wheelFeedback: true);
        }
        finally
        {
            _isProcessingTrayDevice = false;
            if (!_disposed && _pendingTrayDeviceSteps != 0)
                _ = ProcessTrayDeviceAsync();
        }
    }

    private async Task<bool> LoadOutputDevicesForTrayAsync(int output)
    {
        if (_listedOutputVersion == output && _deviceService.IsCurrentRenderList(OutputDevices))
            return true;

        var selection = _deviceApplyVersion;
        try
        {
            var devices = await _deviceService.GetRenderDevicesAsync().WaitAsync(TimeSpan.FromSeconds(3));
            if (_disposed || output != OutputVersion || selection != _deviceApplyVersion) return false;
            ApplyOutputDevices(devices, output);
            return true;
        }
        catch (Exception) when (_disposed || output != OutputVersion || selection != _deviceApplyVersion)
        {
            return false;
        }
    }

    private void OnDefaultOutputChanged()
    {
        if (_disposed) return;
        var dispatcher = _trayTooltipTimer.Dispatcher;
        if (!dispatcher.CheckAccess())
        {
            _ = dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(OnDefaultOutputChanged));
            return;
        }

        var output = _audioInteraction.OutputMonitor.DefaultOutput;
        if (_listedOutputVersion == output.Version) return;
        if (_pendingTrayOutputVersion != output.Version) _pendingTrayDeviceSteps = 0;
        _deviceService.InvalidateRenderList();
        ApplyOutputDevices(AudioApplyPolicy.RebaseOutput(OutputDevices, output.Id), output.Version);
        OutputDeviceChanged?.Invoke();
        if (FlyoutVisible) _ = RefreshAsync();
    }

    private void ApplyOutputDevices(IReadOnlyList<AudioDeviceOption> devices, int output)
    {
        var selected = devices.ElementAtOrDefault(AudioApplyPolicy.OutputIndex(devices, output, _devicePreview));
        if (_devicePreview is { } pending && pending.Version == output &&
            !string.Equals(selected?.Id, pending.Id, StringComparison.OrdinalIgnoreCase))
        {
            _deviceApplyVersion++;
            _devicePreview = null;
        }

        _isRefreshing = true;
        try
        {
            DeviceReadFailed = false;
            ReconcileItems(OutputDevices, devices);
            SelectedOutputDevice = selected;
            _listedOutputVersion = output;
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    private async Task ProcessTrayVolumeAsync()
    {
        if (_isProcessingTrayVolume)
        {
            return;
        }

        _isProcessingTrayVolume = true;
        try
        {
            while (_pendingTrayVolumeSteps != 0)
            {
                var steps = _pendingTrayVolumeSteps;
                _pendingTrayVolumeSteps = 0;
                var context = _pendingTrayVolumeContext;
                if (context != _audioInteraction.CurrentVolumeContext) continue;
                var result = await _audioInteraction.AdjustCurrentMediaVolumeDetailedAsync(steps);
                if (_disposed || context != _audioInteraction.CurrentVolumeContext) continue;
                if (result.VolumePercent is int next &&
                    Applications.FirstOrDefault(item => string.Equals(item.ProcessName, result.ProcessName,
                        StringComparison.OrdinalIgnoreCase)) is { } app)
                {
                    app.ConfirmVolume(app.Snapshot, next);
                    app.SynchronizeVolume(next);
                }
                SetTrayTooltip(result.Message, wheelFeedback: true, volumePercent: result.VolumePercent);
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[AudioControlViewModel] Tray volume failed: {exception}");
            SetTrayTooltip(Translations.Get("Audio.Tooltip.AdjustVolumeFailed"), wheelFeedback: true);
        }
        finally
        {
            _isProcessingTrayVolume = false;
            if (_pendingTrayVolumeSteps != 0)
            {
                _ = ProcessTrayVolumeAsync();
            }
        }
    }

    private async Task RefreshSpatialAudioAsync(int output)
    {
        var version = ++_spatialRead;
        if (SelectedOutputDevice is not { } selected)
        {
            SpatialAudioText = Translations.Get("Audio.Spatial.NoDevice");
            return;
        }
        string text;
        try
        {
            text = await Task.Run(() => _spatialAudioService.GetState(selected.Id).DisplayName)
                .WaitAsync(TimeSpan.FromSeconds(3), _refreshLifetime.Token);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception) { text = Translations.Get("Audio.Spatial.Unavailable"); }
        if (!_disposed && version == _spatialRead && output == OutputVersion && selected.Id == SelectedOutputDevice?.Id)
            SpatialAudioText = text;
    }

    private void OpenSpatialAudioSettings()
    {
        try
        {
            _spatialAudioService.OpenSystemSettings();
        }
        catch (Exception exception)
        {
            StatusText = Translations.Format("Audio.Status.OpenSoundSettingsFailed", exception.Message);
        }
    }

    /// <summary>
    /// 界面语言变化时让全部绑定重新取值。状态文本与空间音效文本是代码拼出来的，不会自己跟着资源走；
    /// <see cref="ObservableObject.OnPropertyChanged(string)"/> 收到空属性名时会重读全部绑定。
    /// Re-reads every binding when the interface language changes. The status text and the spatial-audio text are composed in
    /// code and do not follow the resources on their own, and <see cref="ObservableObject.OnPropertyChanged(string)"/>
    /// re-reads every binding when it receives an empty property name.
    /// </summary>
    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        OnPropertyChanged(string.Empty);
        StatusText = Applications.Count == 0 ? Translations.Get("Audio.Status.NoSessions") : string.Empty;
        SpatialAudioText = Translations.Get("Audio.Spatial.Unavailable");
        if (FlyoutVisible) _ = RefreshAsync();
        if (_trayTooltipTimer.IsEnabled) QueueTrayTooltipRefresh();
        else ApplyLightweightTrayHint();
    }

    private void OnTrayLeftClicked(bool fromKeyboard)
    {
        if (SettingsManager.Current.Interaction.TrayClickAction == TrayClickAction.Disabled) return;
        var version = ++_trayActionVersion;
        var press = fromKeyboard ? 0 : _mouseInputMonitor.LastLeftButtonPressId;
        var request = TrayMenuRequest.Capture(fromKeyboard);
        // A Shell notification can arrive before WPF runs the hook's queued tray hit test.
        _trayTooltipTimer.Dispatcher.BeginInvoke(async () =>
        {
            if (await CanDispatchTrayClickAsync(press, left: true) && version == _trayActionVersion)
                await DispatchTrayLeftClick(press, request);
        }, DispatcherPriority.Input);
    }

    private async Task<bool> CanDispatchTrayClickAsync(long press, bool left)
    {
        if (_disposed || press == 0) return !_disposed;
        await _mouseInputMonitor.TrayWheel.WaitForPressAsync(press, left);
        return !_disposed && (left
            ? press == _mouseInputMonitor.LastLeftButtonPressId && press != _trayLeftWheelPress
            : press == _mouseInputMonitor.LastRightButtonPressId && press != _trayRightWheelPress);
    }

    private async Task DispatchTrayLeftClick(long press, TrayMenuRequest request)
    {
        var action = SettingsManager.Current.Interaction.TrayClickAction;
        TrayIconBounds? bounds = null;
        if (action is TrayClickAction.OpenAudioControl or TrayClickAction.OpenOutputDeviceMenu or TrayClickAction.OpenCurrentAppVolumeMenu)
        {
            var version = _trayActionVersion;
            long left = _mouseInputMonitor.LastLeftButtonPressId, right = _mouseInputMonitor.LastRightButtonPressId;
            var lookup = _trayIconService.ReadInteractionBoundsAsync(out var generation);
            if (lookup.IsCompletedSuccessfully)
                bounds = lookup.Result;
            else
            {
                var input = InputManager.Current;
                bool cancelled = false;
                void CancelOnEscape(object sender, PreProcessInputEventArgs e)
                {
                    if (e.StagingItem.Input is KeyEventArgs { Key: Key.Escape } key &&
                        key.RoutedEvent == Keyboard.PreviewKeyDownEvent)
                        cancelled = true;
                }
                input.PreProcessInput += CancelOnEscape;
                try { bounds = await lookup; }
                finally { input.PreProcessInput -= CancelOnEscape; }
                if (cancelled || _disposed || version != _trayActionVersion ||
                    left != _mouseInputMonitor.LastLeftButtonPressId || right != _mouseInputMonitor.LastRightButtonPressId ||
                    (press != 0 && press == _trayLeftWheelPress) || action != SettingsManager.Current.Interaction.TrayClickAction ||
                    !_trayIconService.Bounds.IsCurrent(generation) || !request.HasCurrentForeground) return;
            }
        }
        switch (action)
        {
            case TrayClickAction.OpenSettings:
                SettingsOpenRequested?.Invoke(this, EventArgs.Empty);
                break;
            case TrayClickAction.OpenAudioControl:
                FlyoutToggleRequested?.Invoke(bounds, press);
                break;
            case TrayClickAction.OpenOutputDeviceMenu:
                OutputDeviceMenuRequested?.Invoke(bounds, press);
                break;
            case TrayClickAction.OpenCurrentAppVolumeMenu:
                CurrentAppVolumeMenuRequested?.Invoke(bounds, press);
                break;
            case TrayClickAction.OpenContextMenu:
                TrayContextMenuRequested?.Invoke(request);
                break;
        }
    }

    private void OnTrayContextMenuRequested(bool fromKeyboard)
    {
        var version = ++_trayActionVersion;
        var press = fromKeyboard ? 0 : _mouseInputMonitor.LastRightButtonPressId;
        var request = TrayMenuRequest.Capture(fromKeyboard);
        _trayTooltipTimer.Dispatcher.BeginInvoke(async () =>
        {
            if (await CanDispatchTrayClickAsync(press, left: false) && version == _trayActionVersion)
                TrayContextMenuRequested?.Invoke(request);
        }, DispatcherPriority.Input);
    }

    private void OnMediaSnapshotChanged(object? sender, MediaSnapshot snapshot)
    {
        if (_disposed) return;
        _trayIconService.UpdateTrack(snapshot);
        var sourceVersion = _audioInteraction.CurrentVolumeContext.SourceVersion;
        if (_tooltipSourceVersion == sourceVersion && string.Equals(_tooltipSourceId, snapshot.SourceId, StringComparison.Ordinal) &&
            string.Equals(_tooltipSourceName, snapshot.SourceName, StringComparison.Ordinal))
        {
            return;
        }

        _tooltipSourceVersion = sourceVersion;
        if (FlyoutVisible) _ = RefreshAsync();
        _tooltipSourceId = snapshot.SourceId;
        _tooltipSourceName = snapshot.SourceName;
        // 仅在托盘悬停气泡正处于打开状态时才触发 CoreAudio 音量枚举；平时切歌不跑后台端点/进程扫描。
        // Only run CoreAudio session enumeration when the tray tooltip is actively open; skip background scans on non-hovered track switches.
        if (_trayTooltipTimer.IsEnabled &&
            SettingsManager.Current.Interaction.TrayPrimaryWheelAction == TrayWheelBehavior.AdjustVolume)
        {
            QueueTrayTooltipRefresh();
        }
        else if (!_trayTooltipTimer.IsEnabled)
        {
            ApplyLightweightTrayHint();
        }
    }

    private bool TrayWheelHintsEnabled => SettingsManager.Current.Interaction is { DisableWheelHints: false } settings &&
        (settings.TrayPrimaryWheelAction != TrayWheelBehavior.Disabled || settings.TrayChordWheelAction != TrayWheelBehavior.Disabled);

    private void OnTrayTooltipOpening(object? sender, EventArgs e)
    {
        // The track preview consumes actual wheel results. Only a native tooltip
        // needs to query devices and volume while the pointer is stationary.
        if (_disposed || !TrayWheelHintsEnabled || _trayIconService.HasTrackPreview)
            return;

        // 每次气泡打开都从提示态开始，并启动按键轮询；指针离开图标后轮询自停。
        // Every bubble starts in the hint state and starts the key poll, which stops itself once the pointer leaves the icon.
        _appliedTrayWheelSlot = null;
        _trayWheelResultShown = false;
        _trayTooltipTimer.Start();
        QueueTrayTooltipRefresh();
    }

    private void EndTrayHover()
    {
        if (!_trayTooltipTimer.IsEnabled) return;
        _trayTooltipTimer.Stop();
        _tooltipRefreshVersion++;
        _trayHintRead = null;
    }

    private void OnInteractionSettingsChanged(object? sender, EventArgs e)
    {
        if (!_trayTooltipTimer.Dispatcher.CheckAccess())
        {
            var dispatcher = _trayTooltipTimer.Dispatcher;
            if (!dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
                dispatcher.InvokeAsync(() => OnInteractionSettingsChanged(sender, e));
            return;
        }

        if (_disposed) return;
        _trayActionVersion++;
        // Invalidate a pending device/volume query before replacing the Shell text.
        ConfigureTrayWheel();
        _tooltipRefreshVersion++;
        _appliedTrayWheelSlot = null;
        _trayWheelResultShown = false;
        _trayIconService.SetTrackHidden(SettingsManager.Current.Interaction.HideTrayTrackPreview);
        _trayIconService.ClearWheelFeedback();
        if (!TrayWheelHintsEnabled)
        {
            _trayTooltipTimer.Stop();
            _trayIconService.UpdateTooltip(null); // Keep the song, omit wheel instructions.
        }
        else if (_trayTooltipTimer.IsEnabled)
            QueueTrayTooltipRefresh();
        else
            ApplyLightweightTrayHint();
    }

    private void ApplyLightweightTrayHint()
    {
        if (_disposed)
            return;

        var settings = SettingsManager.Current.Interaction.Normalize();
        if (settings.DisableWheelHints || settings.TrayPrimaryWheelAction == TrayWheelBehavior.Disabled)
        {
            _trayIconService.UpdateTooltip(null);
            return;
        }

        var hint = WheelTooltipPolicy.BuildHint(
            WheelGestureSlot.Primary,
            settings.Modifier,
            WheelTooltipPolicy.BuildActionName(settings.TrayPrimaryWheelAction));
        _trayIconService.UpdateTooltip(hint, settings.TrayPrimaryWheelAction == TrayWheelBehavior.AdjustVolume
            ? new PreviewVolume(null) : null);
    }

    private void OnTrayTooltipTimerTick(object? sender, EventArgs e) => _ = AdvanceTrayTooltipPoll();

    private void QueueTrayTooltipRefresh()
    {
        if (_disposed || !TrayWheelHintsEnabled)
            return;

        var version = ++_tooltipRefreshVersion;
        _nextTrayValueRead = Environment.TickCount64 + 1000;
        _trayHintRead = RefreshTrayTooltipAsync(version);
    }

    private async Task RefreshTrayTooltipAsync(int version, bool loaded = false)
    {
        try
        {
            var settings = SettingsManager.Current.Interaction.Normalize();
            var slot = ChordWheelHeld ? WheelGestureSlot.Chord : WheelGestureSlot.Primary;
            if (_trayWheelResultShown && slot == _appliedTrayWheelSlot)
                return;

            _appliedTrayWheelSlot = slot;
            _trayWheelResultShown = false;
            var behavior = slot == WheelGestureSlot.Chord
                ? settings.TrayChordWheelAction
                : settings.TrayPrimaryWheelAction;
            if (behavior == TrayWheelBehavior.Disabled)
            {
                _trayIconService.UpdateTooltip(null);
                return;
            }
            ApplicationVolumeSnapshot? application = null;
            AudioDeviceOption? device = null;
            if (behavior == TrayWheelBehavior.AdjustVolume)
            {
                application = loaded ? Applications.FirstOrDefault(row => row.IsCurrentMedia)?.Snapshot : await Task.Run(() => _volumeService.GetCurrentMediaVolume(
                    _mediaSessionService.SelectedSourceId,
                    _mediaSessionService.SelectedSourceName));
            }
            else if (behavior == TrayWheelBehavior.SwitchOutputDevice)
            {
                IEnumerable<AudioDeviceOption> devices = loaded ? OutputDevices : await _deviceService.GetRenderDevicesAsync();
                device = devices.FirstOrDefault(candidate => candidate.IsDefault) ?? devices.FirstOrDefault();
            }

            // 悬停提示说明"滚轮现在做什么"，并把当前结果附在后面：用户既知道手势会做什么，也知道它此刻的值。
            // The hover hint states what the wheel does right now and appends the current value, so the user learns both the gesture
            // and where it currently stands.
            var hint = WheelTooltipPolicy.BuildHint(
                slot,
                settings.Modifier,
                WheelTooltipPolicy.BuildActionName(behavior));
            var currentValue = behavior == TrayWheelBehavior.AdjustVolume
                ? BuildVolumeDetail(application)
                : device?.DisplayName;
            var text = WheelTooltipPolicy.BuildHintWithValue(hint, currentValue);

            if (!_disposed && version == _tooltipRefreshVersion && TrayWheelHintsEnabled)
            {
                _trayIconService.UpdateTooltip(text, behavior == TrayWheelBehavior.AdjustVolume
                    ? new PreviewVolume(application?.VolumePercent, application?.IsMuted == true,
                        slot == WheelGestureSlot.Chord ? settings.Modifier : null)
                    : null, device is not null && slot == WheelGestureSlot.Primary
                        ? AudioTooltipPolicy.BuildOutputDevice(device) : null);
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[AudioControlViewModel] Tooltip refresh failed: {exception.Message}");
            if (!_disposed && version == _tooltipRefreshVersion)
            {
                ApplyLightweightTrayHint();
            }
        }
    }

    private void UpdateTooltipFromLoadedState()
    {
        if (_disposed || !TrayWheelHintsEnabled) return;
        _nextTrayValueRead = Environment.TickCount64 + 1000;
        _trayHintRead = RefreshTrayTooltipAsync(++_tooltipRefreshVersion, loaded: true);
    }

    private static string? BuildVolumeDetail(ApplicationVolumeSnapshot? application) =>
        application is null
            ? null
            : Translations.Format("Audio.Volume.CurrentValue", application.DisplayName, application.VolumePercent);

    /// <summary>
    /// 当前是否按住了共用组合键。托盘的滚轮绑定同样按这个键在普通与组合之间切换；托盘图标是 Shell 图标，
    /// 不提供按键事件，因此输入状态一律向全局鼠标监听器询问，Win32 调用留在那个服务里。
    /// Whether the shared chord key is currently held. The tray's wheel binding switches between plain and chord on the same key, and
    /// because the shell tray icon offers no key events the input state is asked of the global mouse monitor, keeping Win32 calls
    /// inside that service.
    /// </summary>
    private bool ChordWheelHeld => GlobalWheelGesturePolicy.IsChordHeld(
        SettingsManager.Current.Interaction,
        _mouseInputMonitor.IsShiftDown,
        _mouseInputMonitor.IsLeftButtonDown,
        _mouseInputMonitor.IsRightButtonDown);

    /// <summary>
    /// 托盘提示的按键轮询：气泡打开时启动，指针离开图标后自停，因此按键状态一变提示就跟着换槽位。
    /// The tray tooltip's key poll: it starts when the bubble opens and stops once the pointer leaves the icon, so a modifier change
    /// switches the hint to its own slot immediately.
    /// </summary>
    private async Task AdvanceTrayTooltipPoll()
    {
        if (_disposed || _checkingTrayPointer || !_trayTooltipTimer.IsEnabled) return;
        _checkingTrayPointer = true;
        var version = _tooltipRefreshVersion;
        bool over;
        try { over = await _mouseInputMonitor.IsPointerOverTrayAsync(); }
        finally { _checkingTrayPointer = false; }
        if (_disposed || version != _tooltipRefreshVersion || !_trayTooltipTimer.IsEnabled) return;
        if (!over) { EndTrayHover(); return; }

        // Sample the modifier promptly, but don't restart a device read every
        // 120 ms. On a slow endpoint every result used to expire before display.
        var slot = ChordWheelHeld ? WheelGestureSlot.Chord : WheelGestureSlot.Primary;
        if (ShouldRefreshTrayValue(slot != _appliedTrayWheelSlot, _trayWheelResultShown,
            _trayHintRead is { IsCompleted: false }, Environment.TickCount64 >= _nextTrayValueRead))
            QueueTrayTooltipRefresh();
    }

    internal static bool ShouldRefreshTrayValue(bool slotChanged, bool showingResult, bool busy, bool due) =>
        slotChanged || (!showingResult && !busy && due);

    private void SetTrayTooltip(string text, bool wheelFeedback = false, int? volumePercent = null)
    {
        if (wheelFeedback && !TrayWheelHintsEnabled)
            return;

        _tooltipRefreshVersion++;
        // 滚轮动作的结果留在气泡上，直到按键状态变化或指针离开；否则轮询会在 120 ms 后把结果换回提示。
        // The wheel result stays on the bubble until the modifier state changes or the pointer leaves; otherwise the poll would
        // replace it with the hint 120 ms later.
        _appliedTrayWheelSlot = ChordWheelHeld ? WheelGestureSlot.Chord : WheelGestureSlot.Primary;
        _trayWheelResultShown = true;
        _trayIconService.UpdateTooltip(text, volumePercent is int level
            ? new PreviewVolume(level, Modifier: _appliedTrayWheelSlot == WheelGestureSlot.Chord
                ? SettingsManager.Current.Interaction.Normalize().Modifier : null)
            : null, wheelFeedback: wheelFeedback);
    }

    /// <summary>
    /// 取消托盘与媒体事件订阅、取消语言订阅并释放输入监听器。
    /// Unsubscribes tray and media events, unsubscribes from the language, and releases the input monitor.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _refreshLifetime.Cancel();
        _refreshLifetime.Dispose();
        _tooltipRefreshVersion++;
        _trayTooltipTimer.Stop();
        _trayTooltipTimer.Tick -= OnTrayTooltipTimerTick;
        _audioInteraction.OutputMonitor.DefaultOutputChanged -= OnDefaultOutputChanged;
        _localization.LanguageChanged -= OnLanguageChanged;
        _trayIconService.LeftClicked -= OnTrayLeftClicked;
        _trayIconService.ContextMenuRequested -= OnTrayContextMenuRequested;
        _trayIconService.TooltipOpening -= OnTrayTooltipOpening;
        _trayIconService.TooltipClosing -= EndTrayHover;
        _mouseInputMonitor.WheelChanged -= OnTrayWheelChanged;
        _mediaSessionService.SnapshotChanged -= OnMediaSnapshotChanged;
        SettingsManager.InteractionSettingsChanged -= OnInteractionSettingsChanged;
        _mouseInputMonitor.Dispose();
        _deviceApplyVersion++;
        _pendingTrayDeviceSteps = 0;
        _pendingTrayVolumeSteps = 0;
        _volumeApplyVersions.Clear();
    }
}
