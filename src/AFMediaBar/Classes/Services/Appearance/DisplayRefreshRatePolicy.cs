using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Animation;
using Microsoft.Win32;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 检测系统显示器刷新率并为 WPF 动画管线解析目标帧率，解除默认的 60 FPS 上限。
/// Detects display refresh rates and resolves the target WPF animation frame rate, lifting WPF's default 60 FPS cap on high-refresh monitors.
/// </summary>
public static class DisplayRefreshRatePolicy
{
    /// <summary>支持降频的最低目标帧率（Hz），供极简低配档锁定 30 Hz 使用。 / Minimum supported animation target frame rate (Hz), allowing the Minimal low-spec tier to cap at 30 Hz.</summary>
    public const int MinimumFrameRate = 30;

    /// <summary>默认常规显示器安全帧率下限（Hz），用于在显示器上报异常或极低刷新率时兜底。 / Default standard display frame-rate floor (Hz) used as a safe fallback when reported display refresh rates are invalid or below 60 Hz under standard tiers.</summary>
    public const int DefaultDisplayFrameRate = 60;

    /// <summary>安全上限目标帧率（Hz），避免极高刷或异常驱动报告导致过度调度。 / Upper safety bound (Hz) preventing runaway scheduling.</summary>
    public const int MaximumFrameRate = 240;

    private const int EnumCurrentSettings = -1;
    private const int DisplayDeviceActive = 0x00000001;

    private static int _currentDesiredFrameRate = DefaultDisplayFrameRate;
    private static int _frameRateCeiling = MaximumFrameRate;
    private static int _initialized;
    private static int _metadataApplied;

    /// <summary>当前生效的目标动画帧率（30–240 Hz），随显示器设置与硬件性能档位自动刷新。 / Current resolved target animation frame rate (30–240 Hz), refreshed on display and tier changes.</summary>
    public static int CurrentDesiredFrameRate => Volatile.Read(ref _currentDesiredFrameRate);

    internal static bool AcceptAnimationFrame(ref long next, long now)
    {
        if (now < next) return false;
        long period = Math.Max(1, System.Diagnostics.Stopwatch.Frequency /
            Math.Max(1, Math.Min(CurrentDesiredFrameRate, HardwarePerformanceTierPolicy.CurrentBudget.MaxAnimationFrameRateHz)));
        next = (now - next >= period ? now : next) + period;
        return true;
    }

    /// <summary>当前生效的硬件性能档位帧率上限（30–240 Hz）。 / Current hardware-tier animation frame-rate ceiling (30–240 Hz).</summary>
    public static int CurrentFrameRateCeiling => Volatile.Read(ref _frameRateCeiling);

    /// <summary>
    /// 将系统报告的刷新率规整为安全的目标动画帧率（无效或 ≤ 1 时回退至 60 Hz，否则夹紧在 60–240 Hz）。
    /// Normalizes a reported display refresh rate into a safe target frame rate (falls back to 60 Hz when invalid or ≤ 1, clamped to 60–240 Hz).
    /// </summary>
    public static int ResolveDesiredFrameRate(int reportedRefreshRateHz) =>
        ResolveDesiredFrameRate(reportedRefreshRateHz, MaximumFrameRate);

    /// <summary>
    /// 将系统报告的刷新率按指定性能档位上限规整为安全的目标动画帧率（允许极简低配档下探至 30 Hz，其余档位在 60 Hz 至有效上限之间夹紧）。
    /// Normalizes a reported display refresh rate against a tier ceiling into a safe target frame rate (allows the Minimal tier to drop to 30 Hz while keeping standard tiers clamped between 60 Hz and the ceiling).
    /// </summary>
    /// <param name="reportedRefreshRateHz">系统报告的刷新率（Hz）。/ Reported display refresh rate in Hz.</param>
    /// <param name="maxFrameRateHz">硬件性能档位允许的帧率上限（Hz）。/ Upper frame-rate ceiling allowed by the active performance tier.</param>
    public static int ResolveDesiredFrameRate(int reportedRefreshRateHz, int maxFrameRateHz)
    {
        int ceiling = Math.Clamp(maxFrameRateHz, MinimumFrameRate, MaximumFrameRate);
        int floor = Math.Min(DefaultDisplayFrameRate, ceiling);
        if (reportedRefreshRateHz <= 1)
            return floor;
        return Math.Clamp(reportedRefreshRateHz, floor, ceiling);
    }

    /// <summary>
    /// 从一组显示器刷新率中解析最平滑的安全目标帧率（取最高有效刷新率并夹紧至 60–240 Hz）。
    /// Resolves the smoothest safe target frame rate across multiple displays (highest valid refresh rate clamped to 60–240 Hz).
    /// </summary>
    public static int ResolveDesiredFrameRate(IEnumerable<int> reportedRefreshRatesHz) =>
        ResolveDesiredFrameRate(reportedRefreshRatesHz, MaximumFrameRate);

    /// <summary>
    /// 从一组显示器刷新率中按指定性能档位上限解析最平滑的安全目标帧率。
    /// Resolves the smoothest safe target frame rate across multiple displays subject to a performance-tier ceiling.
    /// </summary>
    /// <param name="reportedRefreshRatesHz">活动显示器刷新率集合（Hz）。/ Reported active display refresh rates in Hz.</param>
    /// <param name="maxFrameRateHz">硬件性能档位允许的帧率上限（Hz）。/ Upper frame-rate ceiling allowed by the active performance tier.</param>
    public static int ResolveDesiredFrameRate(IEnumerable<int> reportedRefreshRatesHz, int maxFrameRateHz)
    {
        int ceiling = Math.Clamp(maxFrameRateHz, MinimumFrameRate, MaximumFrameRate);
        int best = Math.Min(DefaultDisplayFrameRate, ceiling);
        if (reportedRefreshRatesHz is null)
            return best;

        foreach (int hz in reportedRefreshRatesHz)
        {
            int resolved = ResolveDesiredFrameRate(hz, ceiling);
            if (resolved > best)
                best = resolved;
        }
        return best;
    }

    /// <summary>
    /// 初始化刷新率与性能档位监听，并应用 WPF 全局 <see cref="Timeline.DesiredFrameRateProperty"/> 默认值（幂等，仅生效一次）。
    /// Initializes display-change and tier-change tracking and applies WPF's global <see cref="Timeline.DesiredFrameRateProperty"/> default once (idempotent).
    /// </summary>
    /// <param name="maxFrameRateHz">硬件性能档位帧率上限（Hz）；默认 240 Hz。/ Hardware performance tier ceiling in Hz (defaults to 240 Hz).</param>
    public static int InitializeAndApplyGlobalDefault(int maxFrameRateHz = MaximumFrameRate)
    {
        Volatile.Write(ref _frameRateCeiling, Math.Clamp(maxFrameRateHz, MinimumFrameRate, MaximumFrameRate));
        int rate = RefreshFromSystem();
        if (Interlocked.CompareExchange(ref _initialized, 1, 0) == 0)
        {
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            HardwarePerformanceTierPolicy.TierChanged += OnPerformanceTierChanged;
        }

        if (Interlocked.CompareExchange(ref _metadataApplied, 1, 0) == 0)
        {
            try
            {
                Timeline.DesiredFrameRateProperty.OverrideMetadata(
                    typeof(Timeline),
                    new FrameworkPropertyMetadata { DefaultValue = rate });
            }
            catch
            {
                // Metadata may already be overridden in test hosts; per-animation assignment still applies.
            }
        }

        return rate;
    }

    /// <summary>更新动画帧率上限并按当前显示器拓扑重新解析 <see cref="CurrentDesiredFrameRate"/>。/ Updates the animation frame-rate ceiling and recomputes <see cref="CurrentDesiredFrameRate"/>.</summary>
    /// <param name="maxFrameRateHz">新的帧率上限（Hz）。/ New frame-rate ceiling in Hz.</param>
    public static int SetFrameRateCeiling(int maxFrameRateHz)
    {
        Volatile.Write(ref _frameRateCeiling, Math.Clamp(maxFrameRateHz, MinimumFrameRate, MaximumFrameRate));
        return RefreshFromSystem();
    }

    /// <summary>
    /// 将当前动态解析的 <see cref="CurrentDesiredFrameRate"/> 显式写入指定 WPF 时间轴，
    /// 确保运行期切换至节电或轻量性能档后新建动画能实际降频，而不受启动时一次性全局默认值限制。
    /// Applies the current dynamically resolved <see cref="CurrentDesiredFrameRate"/> to a WPF timeline so runtime
    /// Battery Saver / Efficiency tier ceiling changes lower animation FPS instead of staying pinned to the startup default.
    /// </summary>
    /// <param name="timeline">要配置目标帧率的 WPF 动画或时间轴。/ WPF animation or timeline to configure.</param>
    public static void ApplyDesiredFrameRate(Timeline timeline)
    {
        ArgumentNullException.ThrowIfNull(timeline);
        Timeline.SetDesiredFrameRate(timeline, CurrentDesiredFrameRate);
    }

    /// <summary>重新向系统查询当前所有活动显示器的最高刷新率，并按当前性能档位上限更新缓存。 / Re-queries all active displays and updates the cached target frame rate within the active ceiling.</summary>
    public static int RefreshFromSystem()
    {
        int ceiling = Volatile.Read(ref _frameRateCeiling);
        int rate = ResolveDesiredFrameRate(QueryActiveDisplayRefreshRates(), ceiling);
        Volatile.Write(ref _currentDesiredFrameRate, rate);
        return rate;
    }

    private static void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        RefreshFromSystem();
        HardwarePerformanceTierPolicy.RequestGraphicsRefresh();
    }

    private static void OnPerformanceTierChanged(object? sender, HardwarePerformanceTierChangedEventArgs e) =>
        SetFrameRateCeiling(e.Budget.MaxAnimationFrameRateHz);

    private static List<int> QueryActiveDisplayRefreshRates()
    {
        var rates = new List<int>(4);
        try
        {
            if (TryReadRefreshRate(null, out int primaryHz))
                rates.Add(primaryHz);

            var device = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            for (uint index = 0; EnumDisplayDevicesW(null, index, ref device, 0); index++)
            {
                if ((device.StateFlags & DisplayDeviceActive) != 0 &&
                    !string.IsNullOrWhiteSpace(device.DeviceName) &&
                    TryReadRefreshRate(device.DeviceName, out int hz))
                {
                    rates.Add(hz);
                }
                device.cb = Marshal.SizeOf<DISPLAY_DEVICE>();
            }
        }
        catch
        {
            // Fall back safely to 60 Hz on restricted/virtual environments.
        }
        return rates;
    }

    private static bool TryReadRefreshRate(string? deviceName, out int frequencyHz)
    {
        var mode = new DEVMODE { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
        if (EnumDisplaySettingsW(deviceName, EnumCurrentSettings, ref mode) && mode.dmDisplayFrequency > 1)
        {
            frequencyHz = (int)mode.dmDisplayFrequency;
            return true;
        }
        frequencyHz = 0;
        return false;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevicesW(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string? lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    internal static T AtCurrentRate<T>(T timeline) where T : Timeline
    {
        ApplyDesiredFrameRate(timeline);
        return timeline;
    }
}
