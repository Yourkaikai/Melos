using System.Runtime.InteropServices;
using AFMediaBar.Classes.Models;
using AFMediaBar.Resources;

namespace AFMediaBar.Classes.Services.Audio;

/// <summary>
/// 枚举所有活动输出端点的 Core Audio 会话，并按进程聚合读取或设置应用音量。
/// Enumerates Core Audio sessions across all active render endpoints and reads or sets volume aggregated by process.
///
/// 注意：跨端点聚合可保持音量合成器列表稳定，但不会迁移应用已有的音频流。
/// Note: Cross-endpoint aggregation keeps the mixer list stable but does not migrate an application's existing audio stream.
///
/// 会话显示名与进程名来自系统；只有系统声音这一条的名字由本程序给出，因此按当前界面语言取值。
/// Session display names and process names come from the system; only the system-sounds entry is named by this application
/// and therefore follows the active interface language.
/// </summary>
public sealed partial class ApplicationVolumeService
{
    private const string SystemSoundsProcessName = "AFMediaBar.SystemSounds";
    private static readonly Guid DeviceEnumeratorClassId = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid AudioSessionManager2Id = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    private static readonly Guid VolumeEventContext = new("4F74C2B5-7E7B-4A02-ABCB-EF8FA77BD65A");
    private const int DeviceStateActive = 0x00000001;
    private readonly object _gate = new();
    private readonly MediaSourceProcessResolver _processResolver;
    private readonly ApplicationIconService _iconService;
    private readonly AudioProcessInfoService _processInfo;

    /// <summary>
    /// 创建应用音量协调器，并使用共享来源解析器将媒体来源映射到音频会话。
    /// Creates the application-volume coordinator and maps media sources to audio sessions through the shared resolver.
    /// </summary>
    public ApplicationVolumeService(
        MediaSourceProcessResolver processResolver,
        ApplicationIconService iconService,
        AudioProcessInfoService processInfo)
    {
        _processResolver = processResolver;
        _iconService = iconService;
        _processInfo = processInfo;
    }

    /// <summary>
    /// 枚举当前渲染端点的应用音频会话，并标记与媒体来源匹配的项。
    /// Enumerates application audio sessions on the current render endpoint and marks entries matching the media source.
    /// </summary>
    public IReadOnlyList<ApplicationVolumeSnapshot> GetApplications(string? sourceId, string? sourceName,
        CancellationToken cancellation = default) =>
        GetApplicationsCore(sourceId, sourceName, includeIcons: true, cancellation);

    /// <summary>
    /// 返回当前媒体来源对应的应用音量快照，无法匹配时返回空值。
    /// Returns the application-volume snapshot matching the current media source, or null when no session matches.
    /// </summary>
    public ApplicationVolumeSnapshot? GetCurrentMediaVolume(string? sourceId, string? sourceName,
        CancellationToken cancellation = default) =>
        GetApplicationsCore(sourceId, sourceName, includeIcons: false, cancellation)
            .FirstOrDefault(value => value.IsCurrentMedia);

    /// <summary>
    /// 枚举所有处于活动输出状态（<c>AudioSessionStateActive</c>）的音频进程名；不提取图标，避免诊断路径触发 GDI+ 与缓存增长。
    /// Enumerates process names that currently own an active (<c>AudioSessionStateActive</c>) WASAPI render session without extracting icons.
    /// </summary>
    public IReadOnlyCollection<string> GetActiveAudioProcessNames() => GetActiveAudioProcessNames(null) ?? [];

    // The spectrum fallback must not guess between unrelated processes or capture a browser.
    // Use the existing output-session walk without icons, and never queue behind a volume operation.
    internal bool TryFindPlayingProcess(string sourceId, out uint processId)
    {
        processId = 0;
        if (!Monitor.TryEnter(_gate)) return false;
        try
        {
            var names = _processResolver.ResolveProcessNames(sourceId);
            uint? match = null;
            ForEachSession((pid, name, _, _, _, state, volume, muted, _) =>
            {
                if (state == AudioSessionState.Active && !muted && volume > 0)
                    match = MergePlayerProcess(match, pid, name, names);
            });
            processId = match ?? 0;
            return true;
        }
        finally { Monitor.Exit(_gate); }
    }

    // null = not seen, 0 = ambiguous. Once ambiguous, another matching session cannot break the tie.
    internal static uint? MergePlayerProcess(uint? match, uint pid, string name, IReadOnlyList<string> names)
    {
        if (pid == 0 || !names.Contains(name, StringComparer.OrdinalIgnoreCase) ||
            name.EndsWith("_proxy", StringComparison.OrdinalIgnoreCase) ||
            MediaSourceKindPolicy.IsBrowser(name + ".exe")) return match;
        return match is null || match == pid ? pid : 0;
    }

    internal static bool CanConfirmBrowserAudio(string name, float level, bool muted) =>
        (!name.Equals("Spotify", StringComparison.OrdinalIgnoreCase) && !MediaSourceKindPolicy.IsBrowser(name)) ||
        (!muted && level > 0);

    // Keep verified output on working devices. Silence, however, is only
    // conclusive when the walk could check every endpoint and session.
    internal sealed class ProcessActivity() : HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        internal bool Complete { get; set; } = true;
        internal bool AccessDenied { get; init; }
        internal bool? Check(string name) => Contains(name) ? true : Complete ? false : null;
    }

    internal ProcessActivity? GetActiveAudioProcessNames(Dictionary<uint, string>? activeById,
        bool verifyBrowserOutput = false, bool waitForVolumeGate = true)
    {
        if (!Monitor.TryEnter(_gate, waitForVolumeGate ? 750 : 0)) return null;
        try
        {
            var activeProcesses = new ProcessActivity();
            activeProcesses.Complete = ForEachSession((processId, processName, _, _, _, state, level, muted, _) =>
            {
                if (processId != 0 &&
                    state == AudioSessionState.Active &&
                    (!verifyBrowserOutput || CanConfirmBrowserAudio(processName, level, muted)) &&
                    !string.Equals(processName, SystemSoundsProcessName, StringComparison.OrdinalIgnoreCase))
                {
                    activeProcesses.Add(processName);
                    if (activeById is not null) activeById[processId] = processName;
                }
            });

            return activeProcesses;
        }
        finally { Monitor.Exit(_gate); }
    }

    private IReadOnlyList<ApplicationVolumeSnapshot> GetApplicationsCore(
        string? sourceId,
        string? sourceName,
        bool includeIcons,
        CancellationToken cancellation = default)
    {
        // A timeout at the UI cannot interrupt a native call. Bound subsequent waiters
        // and abandon the expired scan as soon as its current COM call returns.
        cancellation.ThrowIfCancellationRequested();
        var icons = new Dictionary<string, (uint Id, string? Path)>(StringComparer.OrdinalIgnoreCase);
        ApplicationVolumeSnapshot[] snapshots;
        if (!Monitor.TryEnter(_gate, TimeSpan.FromMilliseconds(750))) throw new TimeoutException();
        try
        {
            cancellation.ThrowIfCancellationRequested();
            var aggregates = new Dictionary<string, Aggregate>(StringComparer.OrdinalIgnoreCase);
            ForEachSession((processId, processName, executablePath, displayName, iconPath, state, level, muted, control) =>
            {
                if (!aggregates.TryGetValue(processName, out var aggregate))
                {
                    aggregate = new Aggregate(processName, processName == SystemSoundsProcessName);
                    aggregates.Add(processName, aggregate);
                }

                if (includeIcons) icons.TryAdd(processName, (processId, iconPath));
                aggregate.Add(
                    displayName,
                    executablePath,
                    state,
                    level,
                    muted,
                    null,
                    SessionId(control));
            }, cancellation);
            cancellation.ThrowIfCancellationRequested();

            var currentAggregate = aggregates.Values
                .Where(value => _processResolver.Matches(sourceId, sourceName, value.ProcessName, value.DisplayName))
                .OrderByDescending(value => value.HasActiveSession)
                .ThenByDescending(value => _processResolver.IsRemembered(sourceId, sourceName, value.ProcessName))
                .ThenBy(value => value.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .FirstOrDefault();

            snapshots = aggregates.Values
                .Select(value => value.Create(ReferenceEquals(value, currentAggregate)))
                .OrderByDescending(value => value.IsCurrentMedia)
                .ThenBy(value => value.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();

            if (currentAggregate is not null)
            {
                _processResolver.Remember(sourceId, sourceName, currentAggregate.ProcessName);
            }

        }
        finally { Monitor.Exit(_gate); }
        for (int i = 0; includeIcons && i < snapshots.Length; ++i)
        {
            cancellation.ThrowIfCancellationRequested();
            if (icons.TryGetValue(snapshots[i].ProcessName, out var icon))
                snapshots[i] = snapshots[i] with { IconData = _iconService.GetIconData(icon.Id, icon.Path) };
        }
        return snapshots;
    }

    /// <summary>调整当前会话组的音量。 / Sets the level for the current session group.</summary>
    public bool SetApplicationVolume(string processName, int volumePercent) =>
        ApplyToProcess(processName, volumePercent, false, null, () => true);

    /// <summary>切换当前会话组的静音状态。 / Mutes or unmutes the current session group.</summary>
    public bool SetApplicationMute(string processName, bool muted) =>
        ApplyToProcess(processName, null, muted, null, () => true);

    internal bool ApplyToProcess(string processName, int? percent, bool mute,
        ApplicationVolumeSnapshot? expected, Func<bool> current)
    {
        if (!Monitor.TryEnter(_gate, TimeSpan.FromMilliseconds(750))) return false;
        try
        {
            if (!current()) return false;
            var actual = GetApplicationsCore(null, null, includeIcons: false)
                .FirstOrDefault(item => string.Equals(item.ProcessName, processName, StringComparison.OrdinalIgnoreCase));
            if (actual is null) return false;
            if (expected is not null) actual = actual with { OutputVersion = expected.OutputVersion };
            return ApplyToSessions(expected ?? actual, actual, percent, mute, current);
        }
        finally { Monitor.Exit(_gate); }
    }

    private static string? SessionId(ISimpleAudioVolume control) =>
        ((IAudioSessionControl2)control).GetSessionInstanceIdentifier(out var id) >= 0 &&
        !string.IsNullOrEmpty(id) ? id : null;

    internal static bool MatchesSession(ApplicationVolumeSnapshot route, AudioSessionState state, string? id) =>
        state == (route.HasActiveSession ? AudioSessionState.Active : AudioSessionState.Inactive) &&
        id is not null && Array.BinarySearch(route.SessionIds, id, StringComparer.Ordinal) >= 0;

    // An intentional positive adjustment may lift a mute the user saw. Do not unmute
    // individual muted streams in a mixed group or a newly muted stream.
    internal static bool ShouldUnmute(ApplicationVolumeSnapshot expected, ApplicationVolumeSnapshot actual, int percent) =>
        percent > 0 && expected.IsMuted && actual.IsMuted;

    internal bool ApplyToSessions(ApplicationVolumeSnapshot expected, ApplicationVolumeSnapshot actual,
        int? percent, bool mute, Func<bool> current)
    {
        if (!Monitor.TryEnter(_gate, TimeSpan.FromMilliseconds(750))) return false;
        try
        {
            if (!expected.SameRoute(actual) || actual.SessionIds.Length == 0 || !current()) return false;
            var changed = 0;
            ForEachSession((_, candidate, _, _, _, state, _, muted, volume) =>
            {
                if (!string.Equals(candidate, actual.ProcessName, StringComparison.OrdinalIgnoreCase) ||
                    !MatchesSession(actual, state, SessionId(volume)) || !current()) return;

                var context = VolumeEventContext;
                if (percent is int level)
                {
                    Marshal.ThrowExceptionForHR(volume.SetMasterVolume(Math.Clamp(level, 0, 100) / 100f, ref context));
                    if (muted && ShouldUnmute(expected, actual, level) && current())
                        Marshal.ThrowExceptionForHR(volume.SetMute(false, ref context));
                }
                else
                {
                    Marshal.ThrowExceptionForHR(volume.SetMute(mute, ref context));
                }
                changed++;
            });
            return changed == actual.SessionIds.Length && current();
        }
        finally { Monitor.Exit(_gate); }
    }

    internal bool? IsProcessActive(int playerId)
    {
        if (playerId <= 0 || !Monitor.TryEnter(_gate)) return null;
        try
        {
            bool? active = null;
            ForEachSession((pid, _, _, _, _, state, _, _, _) =>
            {
                if (pid == playerId) active = active == true || state == AudioSessionState.Active;
            });
            return active;
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or InvalidCastException)
        {
            return null;
        }
        finally { Monitor.Exit(_gate); }
    }

    private bool ForEachSession(Action<uint, string, string?, string?, string?, AudioSessionState, float, bool, ISimpleAudioVolume> visitor,
        CancellationToken cancellation = default)
    {
        object? enumeratorObject = null;
        IMMDeviceCollection? devices = null;
        bool complete = true;
        try
        {
            var type = Type.GetTypeFromCLSID(DeviceEnumeratorClassId, throwOnError: true)!;
            enumeratorObject = Activator.CreateInstance(type) ??
                throw new InvalidOperationException(Translations.Get("Audio.Error.CreateDeviceEnumerator"));
            var enumerator = (IMMDeviceEnumerator)enumeratorObject;
            Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(EDataFlow.Render, DeviceStateActive, out devices));
            Marshal.ThrowExceptionForHR(devices.GetCount(out var deviceCount));

            for (var deviceIndex = 0; deviceIndex < deviceCount; deviceIndex++)
            {
                cancellation.ThrowIfCancellationRequested();
                IMMDevice? device = null;
                try
                {
                    Marshal.ThrowExceptionForHR(devices.Item(deviceIndex, out device));
                    cancellation.ThrowIfCancellationRequested();
                    complete &= ForEachSessionOnDevice(device, visitor, cancellation);
                }
                catch (COMException)
                {
                    // 切换或断开设备时端点可能在枚举期间失效。 / An endpoint may disappear during enumeration while devices switch or disconnect.
                    complete = false;
                }
                finally
                {
                    Release(device);
                }
            }
        }
        finally
        {
            Release(devices);
            Release(enumeratorObject);
        }
        return complete;
    }

    private bool ForEachSessionOnDevice(
        IMMDevice device,
        Action<uint, string, string?, string?, string?, AudioSessionState, float, bool, ISimpleAudioVolume> visitor,
        CancellationToken cancellation)
    {
        object? managerObject = null;
        IAudioSessionEnumerator? sessions = null;
        bool complete = true;
        try
        {
            var managerId = AudioSessionManager2Id;
            Marshal.ThrowExceptionForHR(device.Activate(ref managerId, ClsCtx.All, nint.Zero, out managerObject));
            var manager = (IAudioSessionManager2)managerObject;
            Marshal.ThrowExceptionForHR(manager.GetSessionEnumerator(out sessions));
            Marshal.ThrowExceptionForHR(sessions.GetCount(out var count));

            for (var index = 0; index < count; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                IAudioSessionControl? control = null;
                try
                {
                    Marshal.ThrowExceptionForHR(sessions.GetSession(index, out control));
                    var control2 = (IAudioSessionControl2)control;
                    Marshal.ThrowExceptionForHR(control2.GetState(out var state));
                    if (state == AudioSessionState.Expired)
                    {
                        continue;
                    }

                    int result = control2.GetProcessId(out var processId);
                    Marshal.ThrowExceptionForHR(result);
                    if (!TryClassifySession(result, control2.IsSystemSoundsSession(), ref processId) ||
                        processId == Environment.ProcessId) continue;
                    var executablePath = processId == 0 ? null : _processInfo.GetExecutablePath(processId);
                    var processName = processId == 0
                        ? SystemSoundsProcessName
                        : !string.IsNullOrWhiteSpace(executablePath)
                            ? System.IO.Path.GetFileNameWithoutExtension(executablePath)
                            : $"AFMediaBar.Process.{processId}";
                    if (string.IsNullOrWhiteSpace(processName))
                    {
                        continue;
                    }

                    if (processName.Equals("mpv", StringComparison.OrdinalIgnoreCase) &&
                        MyPlayerGoAudio.IsOwnedAudioProcess(processId))
                        processName = "MyPlayerGO";

                    _ = control.GetDisplayName(out var displayName);
                    _ = control.GetIconPath(out var iconPath);
                    var volume = (ISimpleAudioVolume)control;
                    Marshal.ThrowExceptionForHR(volume.GetMasterVolume(out var level));
                    Marshal.ThrowExceptionForHR(volume.GetMute(out var muted));
                    cancellation.ThrowIfCancellationRequested();
                    visitor(processId, processName, executablePath, displayName, iconPath, state, level, muted, volume);
                }
                catch (COMException)
                {
                    // 枚举期间会话可能失效。 / Sessions may expire during enumeration.
                    complete = false;
                }
                catch (InvalidCastException)
                {
                    // 某些系统会话没有应用音量接口。 / Some system sessions have no app-volume interface.
                }
                finally
                {
                    Release(control);
                }
            }
        }
        finally
        {
            Release(sessions);
            Release(managerObject);
        }
        return complete;
    }

    internal static bool TryClassifySession(int processResult, int systemResult, ref uint processId)
    {
        if (systemResult == 0) processId = 0;
        // AUDCLNT_S_NO_SINGLE_PROCESS cannot be safely assigned to a single application.
        return processId == 0 || processResult == 0;
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            Marshal.ReleaseComObject(value);
        }
    }

    internal sealed class Aggregate(string processName, bool isSystemSounds)
    {
        private double _total;
        private int _count;
        private bool _allMuted = true;
        private readonly List<string> _sessionIds = [];
        private string? _sessionName;
        private string? _executablePath;
        private byte[]? _iconData;

        public string ProcessName { get; } = processName;
        public bool HasActiveSession { get; private set; }
        public string DisplayName => isSystemSounds
            ? Translations.Get("Audio.Application.SystemSounds")
            : string.IsNullOrWhiteSpace(_sessionName) || _sessionName.StartsWith('@')
            ? ResolveFallbackDisplayName(ProcessName, _executablePath)
            : _sessionName;

        public void Add(string? displayName, string? executablePath, AudioSessionState state, float volume, bool muted, byte[]? iconData, string? sessionId = null)
        {
            if (string.IsNullOrWhiteSpace(_sessionName) && !string.IsNullOrWhiteSpace(displayName))
            {
                _sessionName = displayName;
            }

            if (string.IsNullOrWhiteSpace(_executablePath) && !string.IsNullOrWhiteSpace(executablePath))
            {
                _executablePath = executablePath;
            }

            _iconData ??= iconData;

            // 旧端点可能仍保留空闲会话。只有整个进程都空闲时才用它们的音量和静音状态。
            // Old endpoints can retain idle sessions. Use their levels and mute state only if no session is active.
            var active = state == AudioSessionState.Active;
            if (HasActiveSession && !active) return;
            if (!HasActiveSession && active)
            {
                HasActiveSession = true;
                _total = 0;
                _count = 0;
                _allMuted = true;
                _sessionIds.Clear();
            }

            if (sessionId is not null) _sessionIds.Add(sessionId);
            _total += volume;
            _count++;
            _allMuted &= muted;
        }

        private static string ResolveFallbackDisplayName(string processName, string? executablePath)
        {
            if (string.Equals(processName, "AMPLibraryAgent", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(executablePath) &&
                executablePath.Contains("AppleInc.AppleMusic", StringComparison.OrdinalIgnoreCase))
            {
                return "Apple Music";
            }

            if (processName.StartsWith("AFMediaBar.Process.", StringComparison.Ordinal))
                return Translations.Get("Audio.Application.Unknown");
            return MediaSourceNameFormatter.GetDisplayName(processName, processName);
        }

        public ApplicationVolumeSnapshot Create(bool isCurrentMedia) => new(
            ProcessName,
            DisplayName,
            _count == 0 ? 0 : (int)Math.Round(_total / _count * 100),
            _allMuted,
            isCurrentMedia,
            _iconData)
        {
            HasActiveSession = HasActiveSession,
            SessionIds = _sessionIds.Count == _count ? _sessionIds.Order(StringComparer.Ordinal).ToArray() : []
        };
    }

    private enum EDataFlow { Render, Capture, All }
    private enum ERole { Console, Multimedia, Communications }
    internal enum AudioSessionState { Inactive, Active, Expired }
    [Flags] private enum ClsCtx { InprocServer = 1, InprocHandler = 2, LocalServer = 4, All = 7 }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow flow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow flow, ERole role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(nint client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(nint client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid interfaceId, ClsCtx context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object value);
        [PreserveSig] int OpenPropertyStore(int accessMode, out nint properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(ref Guid id, uint flags, out nint control);
        [PreserveSig] int GetSimpleAudioVolume(ref Guid id, uint flags, out nint volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
        [PreserveSig] int RegisterSessionNotification(nint notification);
        [PreserveSig] int UnregisterSessionNotification(nint notification);
        [PreserveSig] int RegisterDuckNotification(string id, nint notification);
        [PreserveSig] int UnregisterDuckNotification(nint notification);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl control);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out AudioSessionState state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName(string name, ref Guid context);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath(string path, ref Guid context);
        [PreserveSig] int GetGroupingParam(out Guid id);
        [PreserveSig] int SetGroupingParam(ref Guid id, ref Guid context);
        [PreserveSig] int RegisterAudioSessionNotification(nint client);
        [PreserveSig] int UnregisterAudioSessionNotification(nint client);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out AudioSessionState state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName(string name, ref Guid context);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath(string path, ref Guid context);
        [PreserveSig] int GetGroupingParam(out Guid id);
        [PreserveSig] int SetGroupingParam(ref Guid id, ref Guid context);
        [PreserveSig] int RegisterAudioSessionNotification(nint client);
        [PreserveSig] int UnregisterAudioSessionNotification(nint client);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint processId);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
