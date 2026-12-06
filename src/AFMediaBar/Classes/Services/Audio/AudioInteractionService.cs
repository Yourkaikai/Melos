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
    private const int VolumeStepPercent = 2;
    private static readonly TimeSpan WheelDeviceDelay = TimeSpan.FromMilliseconds(1200);
    private readonly AudioDeviceService _deviceService;
    private readonly ApplicationVolumeService _volumeService;
    private readonly MediaSessionService _mediaSessionService;
    private readonly AudioMonitorService _audioMonitorService;
    private readonly object _deviceGate = new();
    private readonly SemaphoreSlim _volumeGate = new(1, 1);
    private int _deviceApplyVersion;
    private string? _previewDeviceId;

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
    }

    public Task<IReadOnlyList<AudioDeviceOption>> GetOutputDevicesAsync() =>
        _deviceService.GetRenderDevicesAsync();

    public IReadOnlyList<ApplicationVolumeSnapshot> GetApplications() =>
        _volumeService.GetApplications(_mediaSessionService.SelectedSourceId, _mediaSessionService.SelectedSourceName);

    public ApplicationVolumeSnapshot? GetCurrentMediaVolume() =>
        GetMediaVolume(_mediaSessionService.SelectedSourceId, _mediaSessionService.SelectedSourceName);

    internal ApplicationVolumeSnapshot? GetMediaVolume(string? sourceId, string? sourceName) =>
        _volumeService.GetCurrentMediaVolume(sourceId, sourceName);

    public bool SetApplicationVolume(string processName, int volumePercent) =>
        _volumeService.SetApplicationVolume(processName, volumePercent);

    /// <summary>切换指定进程音频会话的静音状态。/ Toggles-like mute setter for a process's audio sessions.</summary>
    public bool SetApplicationMute(string processName, bool muted) =>
        _volumeService.SetApplicationMute(processName, muted);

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
        if (_mediaSessionService.CurrentSnapshot is not { IsConnected: true } source)
            return unavailable;

        await _volumeGate.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                var current = GetMediaVolume(source.SourceId, source.SourceName);
                if (current is null ||
                    _mediaSessionService.CurrentSnapshot is not { IsConnected: true } selected ||
                    !string.Equals(selected.SourceId, source.SourceId, StringComparison.OrdinalIgnoreCase))
                    return unavailable;

                var next = Math.Clamp(current.VolumePercent + signedSteps * VolumeStepPercent, 0, 100);
                return SetApplicationVolume(current.ProcessName, next)
                    ? new VolumeAdjustmentResult(Translations.Format("Audio.Volume.Value", current.DisplayName, next),
                        next, current.VolumePercent) { ProcessName = current.ProcessName }
                    : unavailable;
            });
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"[AudioInteractionService] Volume adjustment failed: {exception}");
            return unavailable;
        }
        finally
        {
            _volumeGate.Release();
        }
    }

    public async Task SetOutputDeviceAsync(AudioDeviceOption device)
    {
        if (_deviceService.IsDefaultRenderDevice(device.Id))
            return;

        await Task.Run(() => _deviceService.SetDefaultRenderDevice(device.PolicyId));
        _audioMonitorService.ResetAfterEnvironmentChange();
    }

    public async Task<string> CycleOutputDeviceAsync(int signedSteps, bool deferApply)
    {
        if (signedSteps == 0)
            return Translations.Get("Audio.OutputDevice.Unchanged");

        var devices = await GetOutputDevicesAsync().WaitAsync(TimeSpan.FromSeconds(3));
        if (devices.Count == 0)
            return Translations.Get("Audio.OutputDevice.Unavailable");

        AudioDeviceOption target;
        int version;
        lock (_deviceGate)
        {
            var current = devices.ToList().FindIndex(device =>
                string.Equals(device.Id, _previewDeviceId, StringComparison.OrdinalIgnoreCase));
            if (current < 0)
                current = Math.Max(0, devices.ToList().FindIndex(device => device.IsDefault));
            target = devices[WheelInput.MoveCircular(current, signedSteps, devices.Count)];
            _previewDeviceId = target.Id;
            version = ++_deviceApplyVersion;
        }

        if (deferApply)
            await Task.Delay(WheelDeviceDelay);

        lock (_deviceGate)
        {
            if (version != _deviceApplyVersion)
                return Translations.Format("Audio.OutputDevice.Value", target.DisplayName);
        }

        try
        {
            await SetOutputDeviceAsync(target);
            return Translations.Format("Audio.OutputDevice.Value", target.DisplayName);
        }
        finally
        {
            lock (_deviceGate)
            {
                if (version == _deviceApplyVersion)
                    _previewDeviceId = null;
            }
        }
    }
}
