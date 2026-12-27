using AFMediaBar.Classes.Models;
using AFMediaBar.Resources;

namespace AFMediaBar.Classes.Services.Audio;

/// <summary>
/// 一次当前应用音量滚轮调整的结构化结果：包含本地化提示文案与调整前后的精确音量百分比。
/// Structured result of adjusting the active media application's volume: localized message plus before/after volume percent.
/// </summary>
/// <param name="Message">用于提示气泡的本地化文案。 / Localized message for tooltips.</param>
/// <param name="VolumePercent">调整后的目标音量百分比（0..100）；不可读时为 null。 / Adjusted volume percent (0..100), or null when unavailable.</param>
/// <param name="PreviousVolumePercent">调整前的原始音量百分比（0..100）；不可读时为 null。 / Prior volume percent (0..100), or null when unavailable.</param>
public readonly record struct VolumeAdjustmentResult(string Message, int? VolumePercent, int? PreviousVolumePercent)
{
    internal string? ProcessName { get; init; }
}

/// <summary>
/// 为任务栏、完整面板和托盘提供同一组设备与应用音量操作。
///
/// 返回的文本是用户可见的提示（滚轮结果），因此按当前界面语言取值；设备名与应用名来自系统，原样保留。
/// Provides one device/application-volume action boundary for taskbar, full panel, and tray surfaces.
///
/// The returned text is a user-visible tooltip (a wheel result) and therefore follows the active interface language; device
/// and application names come from the system and are kept as they are.
/// </summary>
public sealed class AudioInteractionService
{
    private static readonly TimeSpan WheelDeviceDelay = TimeSpan.FromMilliseconds(AudioApplyPolicy.OutputDevicePreviewDelayMilliseconds);
    private readonly AudioDeviceService _deviceService;
    private readonly ApplicationVolumeService _volumeService;
    private readonly MediaSessionService _mediaSessionService;
    private readonly AudioMonitorService _audioMonitorService;
    private static readonly SemaphoreSlim OutputSwitch = new(1, 1);
    private static long _outputRequest;
    private readonly object _deviceGate = new();
    private readonly SemaphoreSlim _volumeGate = new(1, 1);
    private int _deviceApplyVersion;
    private (int Version, string Id)? _devicePreview;
    internal AudioMonitorService OutputMonitor => _audioMonitorService;

    public AudioInteractionService(
        AudioDeviceService deviceService,
        ApplicationVolumeService volumeService,
        MediaSessionService mediaSessionService,
        AudioMonitorService audioMonitorService)
    {
        _deviceService = deviceService;
        _volumeService = volumeService;
        _mediaSessionService = mediaSessionService;
        _audioMonitorService = audioMonitorService;
        _audioMonitorService.WatchDefaultRenderDevice();
    }

    public Task<IReadOnlyList<AudioDeviceOption>> GetOutputDevicesAsync() =>
        _deviceService.GetRenderDevicesAsync();

    internal Task<IReadOnlyList<AudioDeviceOption>> GetDisplayDevicesAsync() =>
        _deviceService.GetDisplayDevicesAsync();

    public IReadOnlyList<ApplicationVolumeSnapshot> GetApplications() =>
        _volumeService.GetApplications(_mediaSessionService.SelectedSourceId, _mediaSessionService.SelectedSourceName);

    public ApplicationVolumeSnapshot? GetCurrentMediaVolume() =>
        GetMediaVolume(_mediaSessionService.SelectedSourceId, _mediaSessionService.SelectedSourceName);

    internal ApplicationVolumeSnapshot? GetMediaVolume(string? sourceId, string? sourceName,
        CancellationToken cancellation = default)
    {
        var context = CurrentVolumeContext;
        var volume = _volumeService.GetCurrentMediaVolume(sourceId, sourceName, cancellation);
        if (volume is null || context != CurrentVolumeContext ||
            _mediaSessionService.CurrentSnapshot is not { IsConnected: true } selected ||
            !string.Equals(selected.SourceId, sourceId, StringComparison.OrdinalIgnoreCase)) return null;
        return volume with { SourceId = sourceId, SourceVersion = context.SourceVersion, OutputVersion = context.OutputVersion };
    }

    // All surfaces share this service. A newer edit retires a delayed slider value
    // (including zero). Consecutive wheel deltas still have to accumulate in order.
    private int _mediaEdit;
    private int _wheelBatch;

    internal int BeginMediaEdit()
    {
        Interlocked.Increment(ref _wheelBatch);
        return Interlocked.Increment(ref _mediaEdit);
    }

    internal int BeginWheelStep()
    {
        Interlocked.Increment(ref _mediaEdit);
        return Volatile.Read(ref _wheelBatch);
    }

    internal bool IsLatestEdit(int edit) => edit == Volatile.Read(ref _mediaEdit);
    internal bool IsCurrentWheelBatch(int batch) => batch == Volatile.Read(ref _wheelBatch);

    internal bool ApplyVolumeChange(ApplicationVolumeSnapshot expected, int? percent, bool mute, int edit, Func<bool> current)
    {
        bool OutputCurrent() => expected.OutputVersion == _audioMonitorService.DefaultOutputVersion && current();
        // A mixer row targets an explicit application even if the selected player changes.
        if (expected.SourceId is null)
            return _volumeService.ApplyToProcess(expected.ProcessName, percent, mute, expected, OutputCurrent);

        bool MediaCurrent() => IsLatestEdit(edit) && OutputCurrent() && expected.SourceVersion == _mediaSessionService.TransportSourceVersion &&
            _mediaSessionService.CurrentSnapshot is { IsConnected: true } selected &&
            string.Equals(expected.SourceId, selected.SourceId, StringComparison.OrdinalIgnoreCase);
        if (!MediaCurrent()) return false;
        var actual = GetCurrentMediaVolume();
        return actual is not null && _volumeService.ApplyToSessions(expected, actual, percent, mute, MediaCurrent);
    }

    public bool SetApplicationVolume(string processName, int volumePercent) =>
        _volumeService.SetApplicationVolume(processName, volumePercent);

    /// <summary>切换指定进程音频会话的静音状态。/ Toggles-like mute setter for a process's audio sessions.</summary>
    public bool SetApplicationMute(string processName, bool muted) =>
        _volumeService.SetApplicationMute(processName, muted);

    internal readonly record struct VolumeContext(int SourceVersion, int OutputVersion);

    internal VolumeContext CurrentVolumeContext =>
        new(_mediaSessionService.TransportSourceVersion, _audioMonitorService.DefaultOutputVersion);

    public async Task<string> AdjustCurrentMediaVolumeAsync(int signedSteps) =>
        (await AdjustCurrentMediaVolumeDetailedAsync(signedSteps)).Message;

    /// <summary>
    /// 按带符号滚轮步数调整当前媒体应用音量，并返回结构化的前后百分比供全胶囊水流动画使用。
    /// Adjusts the active media application's volume by signed wheel steps and returns structured before/after percentages.
    /// </summary>
    public async Task<VolumeAdjustmentResult> AdjustCurrentMediaVolumeDetailedAsync(int signedSteps)
    {
        if (signedSteps == 0)
            return new VolumeAdjustmentResult(Translations.Get("Audio.Volume.Unchanged"), null, null);

        var unavailable = new VolumeAdjustmentResult(Translations.Get("Audio.Volume.Unavailable"), null, null);
        var context = CurrentVolumeContext;
        if (_mediaSessionService.CurrentSnapshot is not { IsConnected: true } source)
            return unavailable;

        var batch = BeginWheelStep();
        var expires = Environment.TickCount64 + 2000;
        bool Current() => Environment.TickCount64 < expires && IsCurrentWheelBatch(batch) && context == CurrentVolumeContext;
        if (!await _volumeGate.WaitAsync(TimeSpan.FromMilliseconds(850))) return unavailable;
        try
        {
            var worker = AudioRefresh.Observe(Task.Run(() =>
            {
                try
                {
                    return Adjust();
                }
                finally { _volumeGate.Release(); }
            }));
            var result = await worker.WaitAsync(TimeSpan.FromSeconds(2));
            return Current() ? result : unavailable;

            VolumeAdjustmentResult Adjust()
            {
                if (!Current()) return unavailable;
                var current = GetMediaVolume(source.SourceId, source.SourceName);
                if (current is null || !Current() ||
                    _mediaSessionService.CurrentSnapshot is not { IsConnected: true } selected ||
                    !string.Equals(selected.SourceId, source.SourceId, StringComparison.OrdinalIgnoreCase))
                    return unavailable;

                var next = Math.Clamp(current.VolumePercent + signedSteps * AudioApplyPolicy.MediaVolumeStepPercent, 0, 100);
                return _volumeService.ApplyToSessions(current, current, next, false, Current)
                    ? new VolumeAdjustmentResult(Translations.Format("Audio.Volume.Value", current.DisplayName, next),
                        next, current.VolumePercent) { ProcessName = current.ProcessName }
                    : unavailable;
            }
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"[AudioInteractionService] Volume adjustment failed: {exception}");
            return unavailable;
        }

    }

    public Task SetOutputDeviceAsync(AudioDeviceOption device) => SwitchOutputIfNeededAsync(device);

    // null 表示来源已变，false 表示循环回当前设备。 / null is stale, false is a full cycle to the current device.
    internal async Task<bool?> SwitchOutputIfNeededAsync(AudioDeviceOption device,
        int? outputVersion = null, string? initialId = null, Func<bool>? stillCurrent = null,
        CancellationToken cancellation = default)
    {
        if (stillCurrent?.Invoke() == false || string.IsNullOrWhiteSpace(device.PolicyId)) return null;
        var request = Interlocked.Increment(ref _outputRequest);
        if (!await OutputSwitch.WaitAsync(TimeSpan.FromSeconds(4), cancellation)) return null;
        try
        {
            if (request != Volatile.Read(ref _outputRequest) || stillCurrent?.Invoke() == false) return null;
            // Only a completed switch from this command queue may rebase an explicit selection.
            if (initialId is null && outputVersion == _lastSwitchFrom &&
                _audioMonitorService.DefaultOutputVersion == _lastSwitchTo)
                outputVersion = _lastSwitchTo;
            return await SwitchSerializedAsync(device, outputVersion, initialId, stillCurrent, request);
        }
        finally { OutputSwitch.Release(); }
    }

    private int _lastSwitchFrom = -1, _lastSwitchTo = -1;

    private async Task<bool?> SwitchSerializedAsync(AudioDeviceOption device, int? outputVersion,
        string? initialId, Func<bool>? stillCurrent, long request)
    {
        var version = outputVersion ?? _audioMonitorService.DefaultOutputVersion;
        var actualId = await _deviceService.GetDefaultIdAsync();
        if (stillCurrent?.Invoke() == false) return null;
        if (!AudioApplyPolicy.CanApplyOutput(version, _audioMonitorService.DefaultOutputVersion, initialId, actualId))
        {
            if (version == _audioMonitorService.DefaultOutputVersion)
                _audioMonitorService.ReportDefaultOutput(actualId);
            return null;
        }
        if (string.Equals(actualId, device.Id, StringComparison.OrdinalIgnoreCase)) return false;

        // Callers may read WPF menu properties in their validity checks.
        var owner = System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread);
        if (!await Task.Run(async () =>
        {
            if (stillCurrent is not null)
            {
                bool current = owner is null ? stillCurrent() :
                    !owner.HasShutdownStarted && await owner.InvokeAsync(stillCurrent);
                if (!current) return false;
            }
            if (request != Volatile.Read(ref _outputRequest) || version != _audioMonitorService.DefaultOutputVersion) return false;
            try { _deviceService.SetDefaultRenderDevice(device.PolicyId); }
            catch
            {
                _audioMonitorService.ResetAfterEnvironmentChange();
                throw;
            }
            return true;
        })) return null;
        _audioMonitorService.ReportDefaultOutput(device.Id, version);
        var currentOutput = _audioMonitorService.DefaultOutput;
        if (string.Equals(currentOutput.Id, device.Id, StringComparison.OrdinalIgnoreCase))
        {
            _lastSwitchFrom = version;
            _lastSwitchTo = currentOutput.Version;
        }
        _audioMonitorService.ResetAfterEnvironmentChange();
        return true;
    }

    public async Task<string> CycleOutputDeviceAsync(int signedSteps, bool deferApply) =>
        await CycleOutputDeviceAsync(signedSteps, deferApply, null) ?? Translations.Get("Audio.OutputDevice.Unchanged");

    internal async Task<string?> CycleOutputDeviceAsync(int signedSteps, bool deferApply, Action<string>? preview)
    {
        if (signedSteps == 0)
            return Translations.Get("Audio.OutputDevice.Unchanged");

        var outputVersion = _audioMonitorService.DefaultOutputVersion;
        var devices = await GetOutputDevicesAsync().WaitAsync(TimeSpan.FromSeconds(3));
        if (outputVersion != _audioMonitorService.DefaultOutputVersion)
            return Translations.Get("Audio.OutputDevice.Unchanged");
        if (devices.Count == 0)
            return Translations.Get("Audio.OutputDevice.Unavailable");

        AudioDeviceOption target;
        int version;
        lock (_deviceGate)
        {
            var current = AudioApplyPolicy.OutputIndex(devices, outputVersion, _devicePreview);
            target = devices[WheelInput.MoveCircular(current, signedSteps, devices.Count)];
            _devicePreview = (outputVersion, target.Id);
            version = ++_deviceApplyVersion;
        }

        if (deferApply)
        {
            preview?.Invoke(target.DisplayName);
            await Task.Delay(WheelDeviceDelay);
        }

        lock (_deviceGate)
        {
            if (version != _deviceApplyVersion)
                return null;
        }

        try
        {
            var initialId = devices.FirstOrDefault(d => d.IsDefault)?.Id;
            if (outputVersion != _audioMonitorService.DefaultOutputVersion ||
                await SwitchOutputIfNeededAsync(target, outputVersion, initialId,
                    () => version == Volatile.Read(ref _deviceApplyVersion)) is null)
                return Translations.Get("Audio.OutputDevice.Unchanged");
            return Translations.Format("Audio.OutputDevice.Value", target.DisplayName);
        }
        finally
        {
            lock (_deviceGate)
            {
                if (version == _deviceApplyVersion)
                    _devicePreview = null;
            }
        }
    }
}
