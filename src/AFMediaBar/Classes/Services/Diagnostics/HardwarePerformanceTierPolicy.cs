using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 硬件自适应性能档位：在低配或省电环境下精准削减离屏渲染、高频着色器与后台采样开销，
/// 同时始终保留核心 60 Hz 流畅动画（3D 歌词卷动、弹簧交互、进度丝滑滑动与专注模式飞行）。
/// Hardware-adaptive performance tier: trims offscreen GPU passes, heavy shaders, and background polling on low-spec or
/// battery-constrained PCs while always preserving smooth 60 Hz core animations.
/// </summary>
public enum HardwarePerformanceTier
{
    /// <summary>省电档：面向核显轻薄本、低显存 GPU、节电模式或远程桌面，锁定 60 Hz 动画上限并关闭非必要离屏装饰与常驻回环。/ Efficiency tier for integrated-GPU laptops, low-VRAM GPUs, Battery Saver, or RDP: caps animations at 60 Hz and disables costly offscreen flourishes and ambient-only loopback.</summary>
    Efficiency = 0,

    /// <summary>均衡档：面向未插电独显本或入门独显主机，最高 120 Hz 动画并平衡视觉质感与功耗。/ Balanced tier for unplugged dGPU laptops and entry dGPU machines: up to 120 Hz animation with balanced visuals and power draw.</summary>
    Balanced = 1,

    /// <summary>高性能档：面向插电独显主机/笔记本，开放 240 Hz 高刷动画与全部实时着色器效果。/ High-performance tier for AC-powered dGPU machines: unlocks up to 240 Hz animation and full real-time shader effects.</summary>
    High = 2,

    /// <summary>极简低配档：面向老旧核显、4 GB 以下内存、软件渲染或后台打游戏场景，动画与专注模式统一锁定 30 Hz 并关闭连续旋转/漂移动效。/ Minimal ultra-light tier for legacy iGPUs, <=4 GB RAM, software rendering, or gaming in background: locks animations and Focus mode to 30 Hz and disables continuous decorative motion.</summary>
    Minimal = 3
}

/// <summary>
/// 用户在设置中偏好的性能模式；默认 <see cref="Auto"/> 根据显卡、内存、核心数及供电状态自动分级。
/// User preference for the performance tier; defaults to <see cref="Auto"/>, which adapts automatically to GPU, RAM, CPU, and power state.
/// </summary>
public enum PerformanceTierPreference
{
    /// <summary>自动识别（推荐）：根据本机硬件与电源/节电/远程桌面状态自动切换档位。/ Automatic (recommended): adapts dynamically to host hardware, battery, Battery Saver, and RDP state.</summary>
    Auto = 0,

    /// <summary>强制高性能档（软件渲染或缺少 PS 3.0 时仍保留着色器安全保护）。/ Force High tier (shader safety guard still applies under software rendering or missing PS 3.0).</summary>
    High = 1,

    /// <summary>强制均衡档（最高 120 Hz）。/ Force Balanced tier (up to 120 Hz).</summary>
    Balanced = 2,

    /// <summary>强制省电档（60 Hz）。/ Force Efficiency tier (60 Hz).</summary>
    Efficiency = 3,

    /// <summary>强制极简低配档（30 Hz，停用连续动效）。/ Force Minimal ultra-light tier (30 Hz, continuous motion disabled).</summary>
    Minimal = 4
}

/// <summary>
/// 影响性能分级的实时供电与会话状态快照（纯值类型，便于单元测试）。
/// Immutable snapshot of live power and session conditions that influence tier resolution.
/// </summary>
/// <param name="IsOnBattery">当前是否由电池供电（交流电源未连接）。/ Whether the device is currently running on battery power.</param>
/// <param name="IsBatterySaverActive">Windows 节电模式当前是否已开启。/ Whether Windows Battery Saver is currently active.</param>
/// <param name="IsRemoteSession">当前会话是否为远程桌面（RDP）会话。/ Whether the current session is a Remote Desktop (RDP) session.</param>
public readonly record struct PowerProfileSnapshot(
    bool IsOnBattery,
    bool IsBatterySaverActive,
    bool IsRemoteSession)
{
    /// <summary>默认桌面插电本地会话快照。/ Default AC-powered local desktop session snapshot.</summary>
    public static PowerProfileSnapshot Default { get; } = new(false, false, false);
}

/// <summary>
/// 单个性能档位对应的不可变渲染、音频与轮询资源预算表，所有控件与服务均可在 O(1) 时间内无锁读取。
/// Immutable rendering, audio, and polling resource budget for a resolved performance tier, readable in O(1) without locking.
/// </summary>
/// <param name="Tier">生效的性能档位。/ Resolved performance tier.</param>
/// <param name="MaxAnimationFrameRateHz">WPF 全局动画帧率上限（Hz）：支持 30 / 60 / 120 / 240 Hz 四档阶梯。/ Global WPF animation frame-rate cap in Hz across the 30 / 60 / 120 / 240 Hz ladder.</param>
/// <param name="AllowAmbientOrbDrift">是否允许大卡片/桌面卡背景光斑持续漂移。/ Whether ambient color orbs continuously drift.</param>
/// <param name="AmbientOrbTargetFps">背景光斑漂移目标帧率（0 表示静止）。/ Target frame rate for ambient orb drift (0 means static).</param>
/// <param name="AllowBlueNoiseDither">是否允许蓝噪点着色器抖动通道。/ Whether the blue-noise dithering shader pass is enabled.</param>
/// <param name="AllowCapsuleSurfaceReflection">是否允许任务栏胶囊表面玻璃反光层。/ Whether the taskbar capsule glass surface reflection pass is enabled.</param>
/// <param name="AllowLiveSettingsScene">是否允许设置窗口实时丝绸着色器动画（关闭时使用零卡顿异步静态图）。/ Whether the settings window runs the live silk shader animation (uses async static backdrop otherwise).</param>
/// <param name="AllowTranslucentBackdrop">是否允许普通窗口使用半透明 Acrylic/Mica 系统材质。/ Whether translucent Acrylic/Mica native window backdrops are enabled.</param>
/// <param name="MelodyTargetFps">旋律舞台可视化目标渲染帧率（Hz）。/ Target render frame rate in Hz for the melody stage visualizer.</param>
/// <param name="SpectrumMaxHz">任务栏音频频谱与声光采样频率上限（Hz）。/ Upper cap in Hz for taskbar spectrum and audio-light sampling.</param>
/// <param name="KeepLoopbackForAmbientGlow">未展示柱状频谱时，是否仍为环境微光保持 WASAPI 回环采集。/ Whether WASAPI loopback capture stays active solely for capsule ambient glow.</param>
/// <param name="BackgroundSampleIntervalMs">任务栏背景亮度自适应采样周期（毫秒）。/ Periodic interval in milliseconds for taskbar adaptive background luminance sampling.</param>
/// <param name="ArtworkDecodePixelWidth">媒体封面解码像素宽度（兼顾清晰度与显存占用）。/ Target pixel width used when decoding media artwork thumbnails.</param>
/// <param name="MediaPollIntervalMultiplier">独立媒体提供器活跃轮询周期倍率。/ Multiplier applied to active polling intervals of standalone media providers.</param>
/// <param name="FocusTierName">传递给专注模式 WebView 渲染器的性能档位标识（<c>high</c> / <c>balanced</c> / <c>efficiency</c> / <c>minimal</c>）。/ Performance tier identifier passed to the Focus WebView renderer (<c>high</c>, <c>balanced</c>, <c>efficiency</c>, or <c>minimal</c>).</param>
/// <param name="AllowContinuousMotion">是否允许连续旋转封面、持续流光等常驻高频动效（极简低配档关闭以把 GPU 负担压到最低）。/ Whether continuous decorative motion such as spinning artwork and ambient sweep is enabled (disabled in Minimal tier for minimal GPU load).</param>
public sealed record PerformanceTierBudget(
    HardwarePerformanceTier Tier,
    int MaxAnimationFrameRateHz,
    bool AllowAmbientOrbDrift,
    int AmbientOrbTargetFps,
    bool AllowBlueNoiseDither,
    bool AllowCapsuleSurfaceReflection,
    bool AllowLiveSettingsScene,
    bool AllowTranslucentBackdrop,
    int MelodyTargetFps,
    int SpectrumMaxHz,
    bool KeepLoopbackForAmbientGlow,
    int BackgroundSampleIntervalMs,
    int ArtworkDecodePixelWidth,
    double MediaPollIntervalMultiplier,
    string FocusTierName,
    bool AllowContinuousMotion = true);

/// <summary>
/// 性能档位或预算发生变化时的事件参数。
/// Event payload raised when the active performance tier or budget changes.
/// </summary>
/// <param name="Tier">新的生效档位。/ Newly active performance tier.</param>
/// <param name="Budget">新的不可变资源预算。/ Newly active resource budget.</param>
/// <param name="Preference">触发此次解析的用户偏好设置。/ User preference that produced this resolution.</param>
public sealed class HardwarePerformanceTierChangedEventArgs(
    HardwarePerformanceTier tier,
    PerformanceTierBudget budget,
    PerformanceTierPreference preference) : EventArgs
{
    /// <summary>新的生效档位。/ Newly active performance tier.</summary>
    public HardwarePerformanceTier Tier { get; } = tier;

    /// <summary>新的不可变资源预算。/ Newly active resource budget.</summary>
    public PerformanceTierBudget Budget { get; } = budget;

    /// <summary>触发此次解析的用户偏好设置。/ User preference that produced this resolution.</summary>
    public PerformanceTierPreference Preference { get; } = preference;
}

/// <summary>
/// 硬件自适应性能策略结合最新的硬件快照、实时供电/节电/RDP 状态与用户设置，
/// 解析当前生效的 <see cref="HardwarePerformanceTier"/> 与 <see cref="PerformanceTierBudget"/>。
/// Single authority for hardware-adaptive performance tiering: combines the latest hardware snapshot,
/// live power/Battery Saver/RDP state, and user preference into the active <see cref="HardwarePerformanceTier"/> and <see cref="PerformanceTierBudget"/>.
/// </summary>
public static class HardwarePerformanceTierPolicy
{
    private static readonly object LifecycleGate = new();
    private static volatile PerformanceTierBudget _currentBudget = ResolveBudget(HardwarePerformanceTier.Balanced);
    private static volatile HardwareCapabilitySnapshot _currentCapabilities = HardwareCapabilitySnapshot.Unknown;
    private static PowerProfileSnapshot _currentPowerProfile = PowerProfileSnapshot.Default;
    private static int _currentTier = (int)HardwarePerformanceTier.Balanced;
    private static int _initialized;
    private static PowerStateMonitor? _powerMonitor;
    private static bool _graphicsRefreshPending;
    private static bool _graphicsRefreshRunning;
    private static AppLogService? _log;

    /// <summary>当前生效的不可变资源预算（O(1) 无锁读取）。/ Currently active immutable resource budget (O(1) lock-free read).</summary>
    public static PerformanceTierBudget CurrentBudget => _currentBudget;

    /// <summary>当前生效的性能档位（O(1) 无锁读取）。/ Currently active performance tier (O(1) lock-free read).</summary>
    public static HardwarePerformanceTier CurrentTier => (HardwarePerformanceTier)Volatile.Read(ref _currentTier);

    /// <summary>最近一次探测的本机硬件能力快照。/ Latest observed host hardware capabilities.</summary>
    public static HardwareCapabilitySnapshot CurrentCapabilities => _currentCapabilities;

    /// <summary>最近一次同步的供电与远程会话状态快照。/ Latest observed power and remote-session snapshot.</summary>
    public static PowerProfileSnapshot CurrentPowerProfile
    {
        get
        {
            lock (LifecycleGate)
            {
                return _currentPowerProfile;
            }
        }
    }

    /// <summary>性能档位或资源预算发生变化时触发（由用户切换设置或供电/节电/RDP 状态改变驱动）。/ Raised when the resolved tier or budget changes due to user preference or power/RDP transitions.</summary>
    public static event EventHandler<HardwarePerformanceTierChangedEventArgs>? TierChanged;
    internal static event EventHandler? PowerProfileChanged;

    /// <summary>
    /// 纯策略：根据硬件能力、供电状态与用户偏好解析最终生效的 <see cref="HardwarePerformanceTier"/>（无副作用，100% 可单测）。
    /// Pure policy: resolves the active <see cref="HardwarePerformanceTier"/> from hardware capabilities, power profile, and user preference.
    /// </summary>
    public static HardwarePerformanceTier ResolveTier(
        HardwareCapabilitySnapshot hw,
        PowerProfileSnapshot power,
        PerformanceTierPreference pref)
    {
        ArgumentNullException.ThrowIfNull(hw);

        return pref switch
        {
            PerformanceTierPreference.High => HardwarePerformanceTier.High,
            PerformanceTierPreference.Balanced => HardwarePerformanceTier.Balanced,
            PerformanceTierPreference.Efficiency => HardwarePerformanceTier.Efficiency,
            PerformanceTierPreference.Minimal => HardwarePerformanceTier.Minimal,
            _ => ResolveAutoTier(hw, power)
        };
    }

    /// <summary>
    /// 纯策略：按档位返回默认本地硬件渲染环境下的不可变资源预算表。
    /// Pure policy: resolves the immutable resource budget for a given tier assuming local hardware-accelerated rendering.
    /// </summary>
    public static PerformanceTierBudget ResolveBudget(HardwarePerformanceTier tier) =>
        ResolveBudget(tier, isRemoteSession: false, isSoftwareRendering: false, supportsPixelShader3: true);

    /// <summary>
    /// 纯策略：结合硬件渲染能力与远程会话状态解析不可变资源预算表（含软件渲染/缺 PS 3.0 的着色器安全保护）。
    /// Pure policy: resolves the immutable resource budget using hardware capabilities and power/session state, including software-render shader guards.
    /// </summary>
    public static PerformanceTierBudget ResolveBudget(
        HardwarePerformanceTier tier,
        HardwareCapabilitySnapshot hw,
        PowerProfileSnapshot power)
    {
        ArgumentNullException.ThrowIfNull(hw);
        bool softwareRendering = hw.IsSoftwareRendering || hw.WpfRenderTier <= 0 || hw.IsSoftwareAdapter;
        return ResolveBudget(tier, power.IsRemoteSession, softwareRendering, hw.SupportsPixelShader3);
    }

    /// <summary>
    /// 纯策略：按档位与渲染/会话安全标志构造不可变资源预算表。
    /// Pure policy: constructs the immutable resource budget for a tier with explicit session and shader safety flags.
    /// </summary>
    public static PerformanceTierBudget ResolveBudget(
        HardwarePerformanceTier tier,
        bool isRemoteSession,
        bool isSoftwareRendering,
        bool supportsPixelShader3 = true)
    {
        bool canUseHardwareShaders = !isSoftwareRendering && supportsPixelShader3;

        return tier switch
        {
            HardwarePerformanceTier.High => new PerformanceTierBudget(
                Tier: HardwarePerformanceTier.High,
                MaxAnimationFrameRateHz: 240,
                AllowAmbientOrbDrift: true,
                AmbientOrbTargetFps: 30,
                AllowBlueNoiseDither: canUseHardwareShaders,
                AllowCapsuleSurfaceReflection: true,
                AllowLiveSettingsScene: canUseHardwareShaders,
                AllowTranslucentBackdrop: !isSoftwareRendering,
                MelodyTargetFps: 72,
                SpectrumMaxHz: 30,
                KeepLoopbackForAmbientGlow: true,
                BackgroundSampleIntervalMs: 4_500,
                ArtworkDecodePixelWidth: 256,
                MediaPollIntervalMultiplier: 1.0,
                FocusTierName: "high"),

            HardwarePerformanceTier.Balanced => new PerformanceTierBudget(
                Tier: HardwarePerformanceTier.Balanced,
                MaxAnimationFrameRateHz: 120,
                AllowAmbientOrbDrift: true,
                AmbientOrbTargetFps: 20,
                AllowBlueNoiseDither: canUseHardwareShaders,
                AllowCapsuleSurfaceReflection: true,
                AllowLiveSettingsScene: false,
                AllowTranslucentBackdrop: !isSoftwareRendering,
                MelodyTargetFps: 45,
                SpectrumMaxHz: 24,
                KeepLoopbackForAmbientGlow: true,
                BackgroundSampleIntervalMs: 6_000,
                ArtworkDecodePixelWidth: 256,
                MediaPollIntervalMultiplier: 1.0,
                FocusTierName: "balanced"),

            HardwarePerformanceTier.Efficiency => new PerformanceTierBudget(
                Tier: HardwarePerformanceTier.Efficiency,
                MaxAnimationFrameRateHz: 60,
                AllowAmbientOrbDrift: false,
                AmbientOrbTargetFps: 0,
                AllowBlueNoiseDither: false,
                AllowCapsuleSurfaceReflection: false,
                AllowLiveSettingsScene: false,
                AllowTranslucentBackdrop: !isRemoteSession && !isSoftwareRendering,
                MelodyTargetFps: 30,
                SpectrumMaxHz: 18,
                KeepLoopbackForAmbientGlow: false,
                BackgroundSampleIntervalMs: 10_000,
                ArtworkDecodePixelWidth: 160,
                MediaPollIntervalMultiplier: 1.5,
                FocusTierName: "efficiency",
                AllowContinuousMotion: true),

            _ => new PerformanceTierBudget(
                Tier: HardwarePerformanceTier.Minimal,
                MaxAnimationFrameRateHz: 30,
                AllowAmbientOrbDrift: false,
                AmbientOrbTargetFps: 0,
                AllowBlueNoiseDither: false,
                AllowCapsuleSurfaceReflection: false,
                AllowLiveSettingsScene: false,
                AllowTranslucentBackdrop: false,
                MelodyTargetFps: 20,
                SpectrumMaxHz: 15,
                KeepLoopbackForAmbientGlow: false,
                BackgroundSampleIntervalMs: 15_000,
                ArtworkDecodePixelWidth: 128,
                MediaPollIntervalMultiplier: 2.0,
                FocusTierName: "minimal",
                AllowContinuousMotion: false)
        };
    }

    /// <summary>
    /// 启动时探测硬件并订阅用户设置、电源和渲染能力变化（幂等，应在 <see cref="SettingsPersistenceService.Initialize"/> 之后、
    /// <see cref="DisplayRefreshRatePolicy.InitializeAndApplyGlobalDefault(int)"/> 之前调用）。
    /// Probes hardware at startup and subscribes to settings, power and render-tier changes (idempotent; call after
    /// <see cref="SettingsPersistenceService.Initialize"/> and before <see cref="DisplayRefreshRatePolicy.InitializeAndApplyGlobalDefault(int)"/>).
    /// </summary>
    /// <param name="powerMonitor">电源状态监听器（可选，提供后可响应插拔电源、节电模式与 RDP 变化）。/ Optional power-state monitor for live battery/Battery Saver/RDP transitions.</param>
    /// <param name="log">程序日志服务（可选，用于输出一行精简启动硬件分级诊断）。/ Optional application log for the single-line startup diagnostic.</param>
    public static PerformanceTierBudget Initialize(PowerStateMonitor? powerMonitor = null, AppLogService? log = null)
    {
        if (Interlocked.CompareExchange(ref _initialized, 1, 0) == 0)
        {
            // Apply once before probing. On opt-out leave the system default alone. Never switch live windows.
            if (SettingsManager.Current.UseSoftwareRendering)
                RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

            var capabilities = HardwareCapabilityProbe.Probe();
            var power = powerMonitor?.CurrentPowerProfile ?? PowerStateMonitor.ReadCurrentPowerProfile();
            var preference = SettingsManager.Current.PerformanceMode;

            lock (LifecycleGate)
            {
                _log = log;
                _powerMonitor = powerMonitor;
                _currentCapabilities = capabilities;
                _currentPowerProfile = power;
            }

            ApplyResolved(capabilities, power, preference, raiseEvent: false);

            SettingsManager.SettingsChanged += OnSettingsChanged;
            RenderCapability.TierChanged += OnRenderTierChanged;
            if (powerMonitor is not null)
            {
                powerMonitor.PowerProfileChanged += OnPowerProfileChanged;
            }

            var resolved = CurrentBudget;
            log?.Info(
                "Perf",
                $"硬件自适应档位 / hardware tier: {resolved.Tier} (pref={preference}, maxFps={resolved.MaxAnimationFrameRateHz}Hz, " +
                $"gpu=\"{(string.IsNullOrWhiteSpace(capabilities.AdapterName) ? "unknown" : capabilities.AdapterName)}\", " +
                $"vram={Math.Round(capabilities.DedicatedVramMiB):0}MiB, shared={Math.Round(capabilities.SharedSystemMemoryMiB):0}MiB, " +
                $"ram={capabilities.TotalRamGiB:0.0}GiB, cores={capabilities.LogicalCoreCount}, wpfTier={capabilities.WpfRenderTier}, " +
                $"ps3={capabilities.SupportsPixelShader3}, sw={capabilities.IsSoftwareAdapter || capabilities.IsSoftwareRendering}, " +
                $"battery={power.IsOnBattery}, saver={power.IsBatterySaverActive}, rdp={power.IsRemoteSession})");
            return resolved;
        }

        if (powerMonitor is not null)
        {
            lock (LifecycleGate)
            {
                if (!ReferenceEquals(_powerMonitor, powerMonitor))
                {
                    if (_powerMonitor is not null)
                    {
                        _powerMonitor.PowerProfileChanged -= OnPowerProfileChanged;
                    }

                    _powerMonitor = powerMonitor;
                    _powerMonitor.PowerProfileChanged += OnPowerProfileChanged;
                }

                if (log is not null)
                {
                    _log = log;
                }
            }
        }

        return Reevaluate();
    }

    /// <summary>
    /// 按当前硬件快照、最新电源状态与当前设置重新计算生效档位与预算，仅在实际变化时发布 <see cref="TierChanged"/>。
    /// Re-evaluates the active tier and budget from the cached hardware snapshot, latest power profile, and current settings,
    /// raising <see cref="TierChanged"/> only when the effective budget changes.
    /// </summary>
    public static PerformanceTierBudget Reevaluate()
    {
        HardwareCapabilitySnapshot capabilities;
        PowerProfileSnapshot power;
        AppLogService? log;
        lock (LifecycleGate)
        {
            capabilities = _currentCapabilities;
            power = _powerMonitor?.CurrentPowerProfile ?? PowerStateMonitor.ReadCurrentPowerProfile();
            _currentPowerProfile = power;
            log = _log;
        }

        var preference = SettingsManager.Current.PerformanceMode;
        var changed = ApplyResolved(capabilities, power, preference, raiseEvent: true);
        var current = CurrentBudget;
        if (changed)
        {
            log?.Info(
                "Perf",
                $"性能档位已切换 / performance tier changed: {current.Tier} (pref={preference}, maxFps={current.MaxAnimationFrameRateHz}Hz, " +
                $"battery={power.IsOnBattery}, saver={power.IsBatterySaverActive}, rdp={power.IsRemoteSession})");
        }

        return current;
    }

    /// <summary>
    /// 将当前硬件快照与供电状态格式化为精炼的一行摘要，供设置页副标题展示。
    /// Formats the detected hardware and power profile into a concise single-line summary for the settings subtitle.
    /// </summary>
    public static string FormatHardwareSummary(HardwareCapabilitySnapshot hw, PowerProfileSnapshot power)
    {
        ArgumentNullException.ThrowIfNull(hw);

        var parts = new List<string>(5);
        if (!string.IsNullOrWhiteSpace(hw.AdapterName))
        {
            parts.Add(hw.AdapterName.Trim());
        }

        if (hw.DedicatedVramMiB >= 256)
        {
            var vramText = hw.DedicatedVramMiB >= 1024
                ? string.Format(CultureInfo.InvariantCulture, "{0:0.#} GB", hw.DedicatedVramMiB / 1024d)
                : string.Format(CultureInfo.InvariantCulture, "{0:0} MB", hw.DedicatedVramMiB);
            parts.Add(Translations.Format("About.PerformanceMode.Hardware.Vram", vramText));
        }

        if (hw.TotalRamGiB > 0)
        {
            parts.Add(Translations.Format("About.PerformanceMode.Hardware.Memory", Math.Round(hw.TotalRamGiB)));
        }

        if (hw.LogicalCoreCount > 0)
        {
            parts.Add(Translations.Format("About.PerformanceMode.Hardware.Threads", hw.LogicalCoreCount));
        }

        if (power.IsRemoteSession)
        {
            parts.Add(Translations.Get("About.PerformanceMode.Hardware.Remote"));
        }
        else if (power.IsBatterySaverActive)
        {
            parts.Add(Translations.Get("About.PerformanceMode.Hardware.Saver"));
        }
        else if (power.IsOnBattery)
        {
            parts.Add(Translations.Get("About.PerformanceMode.Hardware.Battery"));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>
    /// 判断适配器是否属于核显或低专用显存 GPU（专用显存 &lt; 1024 MiB，或 2048 MiB 以内 UMA 核显命名，如 Intel Iris Xe / UHD / Arc 核显、
    /// AMD Radeon(TM) Graphics / Vega / 680M–890M 核显与 Qualcomm Adreno），用于将核显轻薄本稳妥归入 60 Hz 静音省电档。
    /// Determines whether the adapter is an integrated or sub-1 GiB VRAM GPU (dedicated VRAM &lt; 1024 MiB, or &lt;= 2048 MiB UMA
    /// matching known iGPU naming such as Intel Iris Xe/UHD/Arc Graphics, AMD Radeon(TM) Graphics/Vega/680M–890M, or Qualcomm Adreno),
    /// keeping thin-and-light iGPU laptops on the quiet, fan-safe 60 Hz Efficiency tier.
    /// </summary>
    internal static bool IsIntegratedOrLowVramGpu(HardwareCapabilitySnapshot hw)
    {
        ArgumentNullException.ThrowIfNull(hw);

        if (hw.DedicatedVramMiB < 1024)
            return true;

        if (hw.DedicatedVramMiB <= 2048 && IsKnownIntegratedGpuName(hw.AdapterName))
            return true;

        return false;
    }

    private static bool IsKnownIntegratedGpuName(string? adapterName)
    {
        if (string.IsNullOrWhiteSpace(adapterName))
            return false;

        string name = adapterName.Trim();

        if (name.Contains("Intel", StringComparison.OrdinalIgnoreCase))
        {
            if (name.Contains("UHD", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Iris", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("HD Graphics", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Intel(R) Graphics", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Arc(TM) Graphics", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Arc Graphics", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (name.Contains("Radeon", StringComparison.OrdinalIgnoreCase) &&
            !name.Contains(" RX ", StringComparison.OrdinalIgnoreCase) &&
            !name.Contains(" PRO ", StringComparison.OrdinalIgnoreCase))
        {
            if (name.Equals("AMD Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("AMD Radeon Graphics", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Vega", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("610M", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("660M", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("680M", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("740M", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("760M", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("780M", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("840M", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("860M", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("880M", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("890M", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return name.Contains("Adreno", StringComparison.OrdinalIgnoreCase);
    }

    private static HardwarePerformanceTier ResolveAutoTier(
        HardwareCapabilitySnapshot hw,
        PowerProfileSnapshot power)
    {
        if (hw.WpfRenderTier <= 0 ||
            hw.IsSoftwareRendering ||
            !hw.SupportsPixelShader3 ||
            hw.IsSoftwareAdapter ||
            hw.TotalRamGiB <= 4.5 ||
            hw.LogicalCoreCount <= 2)
        {
            return HardwarePerformanceTier.Minimal;
        }

        if (hw.WpfRenderTier == 1 ||
            power.IsRemoteSession ||
            power.IsBatterySaverActive ||
            IsIntegratedOrLowVramGpu(hw))
        {
            return HardwarePerformanceTier.Efficiency;
        }

        if (!power.IsOnBattery &&
            !power.IsBatterySaverActive &&
            !power.IsRemoteSession &&
            hw.WpfRenderTier >= 2 &&
            hw.SupportsPixelShader3 &&
            !hw.IsSoftwareAdapter &&
            hw.DedicatedVramMiB >= 1536 &&
            hw.TotalRamGiB >= 15.0 &&
            hw.LogicalCoreCount >= 8)
        {
            return HardwarePerformanceTier.High;
        }

        return HardwarePerformanceTier.Balanced;
    }

    internal static PerformanceTierBudget ResolveEffectiveBudget(HardwareCapabilitySnapshot capabilities,
        PowerProfileSnapshot power, PerformanceTierPreference preference)
    {
        var tier = ResolveTier(capabilities, power, preference);
        var budget = ResolveBudget(tier, capabilities, power);
        // On battery, preserve the interactive clock, lyrics and visible spectrum.
        // Don't keep sampling just to light the rim of an otherwise idle capsule.
        if (preference == PerformanceTierPreference.Auto && power.IsOnBattery && tier == HardwarePerformanceTier.Balanced)
            return budget with { AmbientOrbTargetFps = 15, KeepLoopbackForAmbientGlow = false };
        return budget;
    }

    private static bool ApplyResolved(
        HardwareCapabilitySnapshot capabilities,
        PowerProfileSnapshot power,
        PerformanceTierPreference preference,
        bool raiseEvent)
    {
        var nextBudget = ResolveEffectiveBudget(capabilities, power, preference);
        var nextTier = nextBudget.Tier;

        bool changed;
        lock (LifecycleGate)
        {
            changed = _currentBudget != nextBudget || (HardwarePerformanceTier)Volatile.Read(ref _currentTier) != nextTier;
            Volatile.Write(ref _currentTier, (int)nextTier);
            _currentBudget = nextBudget;
        }

        if (changed && raiseEvent)
        {
            TierChanged?.Invoke(null, new HardwarePerformanceTierChangedEventArgs(nextTier, nextBudget, preference));
        }

        return changed;
    }

    private static void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(AppSettings.PerformanceMode))
        {
            Reevaluate();
        }
    }

    private static void OnPowerProfileChanged(object? sender, EventArgs e)
    {
        var previous = CurrentPowerProfile;
        Reevaluate();
        if (previous != CurrentPowerProfile) PowerProfileChanged?.Invoke(null, EventArgs.Empty);
        if (previous.IsOnBattery != CurrentPowerProfile.IsOnBattery)
            RequestGraphicsRefresh();
    }

    private static void OnRenderTierChanged(object? sender, EventArgs e) => RequestGraphicsRefresh();

    internal static void RequestGraphicsRefresh()
    {
        if (_initialized == 0 || Application.Current?.Dispatcher is not { HasShutdownStarted: false } dispatcher)
            return;

        // DisplaySettingsChanged may come from a system thread. Do not enumerate
        // adapters or update WPF from inside a display/power notification.
        dispatcher.BeginInvoke(() =>
        {
            _graphicsRefreshPending = true;
            if (!_graphicsRefreshRunning)
                _ = RefreshGraphicsAsync(dispatcher);
        }, DispatcherPriority.Background);
    }

    private static async Task RefreshGraphicsAsync(Dispatcher dispatcher)
    {
        _graphicsRefreshRunning = true;
        try
        {
            while (_graphicsRefreshPending && !dispatcher.HasShutdownStarted)
            {
                // A single dock or MUX switch can fan out into several notifications.
                await Task.Delay(400);
                if (dispatcher.HasShutdownStarted) return;
                _graphicsRefreshPending = false;
                var next = await HardwareCapabilityProbe.RefreshGraphicsAsync(_currentCapabilities);
                if (dispatcher.HasShutdownStarted) return;
                if (_graphicsRefreshPending || next == _currentCapabilities) continue;

                _currentCapabilities = next;
                var budget = Reevaluate();
                _log?.Info("Perf", $"显示环境变化 / graphics changed: gpu={next.AdapterName}, " +
                    $"wpfTier={next.WpfRenderTier}, tier={budget.Tier}, maxFps={budget.MaxAnimationFrameRateHz}Hz");
            }
        }
        catch (Exception ex)
        {
            _log?.Warn("Perf", $"Graphics refresh failed: {ex.GetType().Name}");
        }
        finally
        {
            _graphicsRefreshRunning = false;
        }
    }
}
