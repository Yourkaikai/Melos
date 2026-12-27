using System.Runtime.InteropServices;
using AFMediaBar.Classes.Models;
using AFMediaBar.Resources;
using Windows.Devices.Enumeration;
using Windows.Media.Devices;

namespace AFMediaBar.Classes.Services.Audio;

/// <summary>
/// 枚举输出设备，并切换默认 Console/Multimedia 端点。
///
/// 设备名来自系统（Windows 报告的端点名），不做翻译；只有创建 COM 组件失败时的原因文本按当前界面语言取值。
/// Enumerates render devices and switches the default Console/Multimedia endpoint.
///
/// Device names come from the system (the endpoint names Windows reports) and are not translated; only the reason text for a
/// failed COM component creation follows the active interface language.
/// </summary>
public sealed class AudioDeviceService
{
    private static readonly Guid PolicyConfigClientClassId = new("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
    private const long DeviceCacheTtlMilliseconds = 3_000;
    private readonly object _cacheGate = new();
    private IReadOnlyList<AudioDeviceOption>? _cachedDevices;
    private string? _cachedDefaultId;
    private long _cacheExpiresTick;
    private int _cacheVersion;
    private Task<IReadOnlyList<AudioDeviceOption>>? _pendingList;
    private Task<string?>? _pendingDefault;
    private readonly SemaphoreSlim _defaultReads = new(2, 2);

    internal bool IsCurrentRenderList(IReadOnlyList<AudioDeviceOption> devices)
    {
        lock (_cacheGate)
            return _cachedDevices is not null && Environment.TickCount64 < _cacheExpiresTick &&
                devices.SequenceEqual(_cachedDevices);
    }

    internal void InvalidateRenderList()
    {
        lock (_cacheGate)
        {
            _cacheVersion++;
            _cachedDevices = null;
            _pendingList = null;
            _pendingDefault = null;
        }
    }

    internal static string? ReadDefaultId() => MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Default);

    /// <summary>
    /// 异步枚举活动渲染设备，并返回可安全绑定到 UI 的不可变选项列表（带短周期缓存并在默认端点变化时自动失效，避免高频触发 WinRT PnP 枚举）。
    /// Asynchronously enumerates active render devices and returns an immutable option list safe for UI binding, with short-TTL caching invalidated on default-device changes.
    /// </summary>
    public Task<IReadOnlyList<AudioDeviceOption>> GetRenderDevicesAsync()
    {
        lock (_cacheGate)
        {
            if (_pendingList is { IsCompleted: false }) return _pendingList;
            var version = _cacheVersion;
            return _pendingList = AudioRefresh.Observe(Task.Run(() => EnumerateRenderDevicesAsync(version)));
        }
    }

    internal Task<string?> GetDefaultIdAsync()
    {
        lock (_cacheGate)
            return _pendingDefault is { IsCompleted: false } ? _pendingDefault : _pendingDefault = AudioRefresh.Observe(
                ReadBoundedAsync(_defaultReads, ReadDefaultId, TimeSpan.FromMilliseconds(1200)));
    }

    internal static async Task<string?> ReadBoundedAsync(SemaphoreSlim slots, Func<string?> read, TimeSpan limit)
    {
        if (!slots.Wait(0)) throw new TimeoutException();
        var worker = AudioRefresh.Observe(Task.Run(() =>
        {
            try { return read(); }
            finally { slots.Release(); }
        }));
        return await worker.WaitAsync(limit).ConfigureAwait(false);
    }

    // Display only. Never use a partial list for wheel order or to confirm a write.
    internal Task<IReadOnlyList<AudioDeviceOption>> GetDisplayDevicesAsync() =>
        ReadForDisplayAsync(GetRenderDevicesAsync(), GetDefaultIdAsync, TimeSpan.FromSeconds(2));

    internal static async Task<IReadOnlyList<AudioDeviceOption>> ReadForDisplayAsync(
        Task<IReadOnlyList<AudioDeviceOption>> all, Func<Task<string?>> readDefault, TimeSpan limit)
    {
        try
        {
            return await AudioRefresh.Observe(all).WaitAsync(limit).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or COMException or UnauthorizedAccessException)
        {
            var id = await AudioRefresh.Observe(readDefault()).WaitAsync(TimeSpan.FromMilliseconds(650)).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(id)) throw;
            AppLogService.Current?.Warn("Audio", "read.Devices.defaultOnly");
            return [new AudioDeviceOption(id, GetPolicyDeviceId(id), Translations.Get("Audio.Device.SystemDefault"), true)];
        }
    }

    // The default endpoint lookup is synchronous. Keep it off the input dispatcher, including on cache misses.
    private async Task<IReadOnlyList<AudioDeviceOption>> EnumerateRenderDevicesAsync(int version)
    {
        var defaultId = await GetDefaultIdAsync().ConfigureAwait(false);
        var nowTick = Environment.TickCount64;
        lock (_cacheGate)
        {
            if (_cachedDevices is not null &&
                nowTick < _cacheExpiresTick &&
                string.Equals(_cachedDefaultId, defaultId, StringComparison.OrdinalIgnoreCase))
            {
                return _cachedDevices;
            }
        }

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var devices = await DeviceInformation.FindAllAsync(MediaDevice.GetAudioRenderSelector())
            .AsTask(deadline.Token).ConfigureAwait(false);
        defaultId = await GetDefaultIdAsync().ConfigureAwait(false);
        var resolved = devices
            .Where(device => device.IsEnabled)
            .Select(device => new AudioDeviceOption(
                device.Id,
                GetPolicyDeviceId(device.Id),
                CleanDeviceDisplayName(string.IsNullOrWhiteSpace(device.Name) ? device.Id : device.Name),
                string.Equals(device.Id, defaultId, StringComparison.OrdinalIgnoreCase)))
            // 默认状态只决定选中项，不参与排序，避免切换后设备位置跳动。
            // Default status controls selection only, keeping wheel indexes stable after a switch.
            .OrderBy(device => device.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(device => device.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        lock (_cacheGate)
        {
            if (version != _cacheVersion) return resolved;
            _cachedDevices = resolved;
            _cachedDefaultId = defaultId;
            _cacheExpiresTick = Environment.TickCount64 + DeviceCacheTtlMilliseconds;
        }

        return resolved;
    }

    private static string CleanDeviceDisplayName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return name;

        var trimmed = name.Trim().TrimStart('·', '•', '●', '-', ' ');
        return string.IsNullOrWhiteSpace(trimmed) ? name : trimmed;
    }

    /// <summary>
    /// 判断指定设备是否已经是当前默认音频输出。
    /// Determines whether the specified device is already the current default audio output.
    /// </summary>
    public bool IsDefaultRenderDevice(string deviceId) =>
        string.Equals(
            ReadDefaultId(),
            deviceId,
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 通过 Windows 策略配置接口切换默认渲染设备；空标识不会触发原生调用。
    /// Changes the default render device through the Windows policy configuration interface; empty identifiers do not invoke native code.
    /// </summary>
    public void SetDefaultRenderDevice(string policyDeviceId)
    {
        if (string.IsNullOrWhiteSpace(policyDeviceId)) return;
        object? client = null;
        try
        {
            var type = Type.GetTypeFromCLSID(PolicyConfigClientClassId, throwOnError: true)!;
            client = Activator.CreateInstance(type) ??
                throw new InvalidOperationException(Translations.Get("Audio.Error.CreatePolicyConfig"));
            var policy = (IPolicyConfig)client;
            Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(policyDeviceId, ERole.Console));
            Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(policyDeviceId, ERole.Multimedia));
        }
        finally
        {
            InvalidateRenderList();
            if (client is not null && Marshal.IsComObject(client))
            {
                Marshal.ReleaseComObject(client);
            }
        }
    }

    private static string GetPolicyDeviceId(string deviceInformationId)
    {
        const string marker = "MMDEVAPI#";
        var start = deviceInformationId.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return deviceInformationId;
        }

        start += marker.Length;
        var end = deviceInformationId.IndexOf("#{", start, StringComparison.OrdinalIgnoreCase);
        return end > start ? deviceInformationId[start..end] : deviceInformationId[start..];
    }

    private enum ERole { Console, Multimedia, Communications }

    // vtable 顺序来自 Windows PolicyConfig ABI，未使用槽位仍须保留。
    // The vtable follows the Windows PolicyConfig ABI; unused slots must remain.
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(string id, out nint format);
        [PreserveSig] int GetDeviceFormat(string id, int defaultFormat, out nint format);
        [PreserveSig] int ResetDeviceFormat(string id);
        [PreserveSig] int SetDeviceFormat(string id, nint endpointFormat, nint mixFormat);
        [PreserveSig] int GetProcessingPeriod(string id, int defaultPeriod, out long period, out long minimumPeriod);
        [PreserveSig] int SetProcessingPeriod(string id, ref long period);
        [PreserveSig] int GetShareMode(string id, out nint mode);
        [PreserveSig] int SetShareMode(string id, nint mode);
        [PreserveSig] int GetPropertyValue(string id, int store, nint key, out nint value);
        [PreserveSig] int SetPropertyValue(string id, int store, nint key, nint value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, ERole role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int visible);
    }
}
