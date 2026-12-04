namespace AFMediaBar.Classes.Services;

/// <summary>
/// 水平液面上向左右两端柔和扩散的表面涟漪波（注水时上涌外扩、退水时下沉回荡）。
/// Traveling surface ripple propagating horizontally from the center toward both capsule end-caps.
/// </summary>
public struct SurfaceRippleWave
{
    /// <summary>扩散进度（0 = 中央起波，1 = 到达两端收束）。 / Normalized outward travel progress (0..1).</summary>
    public double Progress;

    /// <summary>方向符号（+1 表示自底注水上涌波峰，-1 表示退水下沉波谷）。 / Direction (+1 rising swell crest, -1 receding drawdown trough).</summary>
    public int Direction;

    /// <summary>波幅强度（0..1）。 / Wave amplitude strength (0..1).</summary>
    public double Strength;

    /// <summary>槽位是否处于激活状态。 / Whether this ripple slot is active.</summary>
    public bool Active;
}

/// <summary>
/// 胶囊在「常规媒体态 ↔ 无色水晶水态」之间四通道分阶段编排的实时呈现权重快照。
/// Snapshot of the four choreographed stage-transition presence channels between the resting media capsule
/// and the colorless crystal-water capsule.
/// </summary>
/// <param name="MediaPresence">原媒体内容舞台（封面、歌名、歌词、进度条与按钮）的呈现权重（1 = 完全显示，0 = 完全隐退）。 / Resting media content stage presence (1 = visible, 0 = tucked away).</param>
/// <param name="ShellPresence">吹制玻璃水腔外壁、顶光与外光晕的呈现权重（0..1）。 / Blown-glass vessel chamber, dome light, and outer halo presence (0..1).</param>
/// <param name="WaterPresence">3D 晶莹无色纯水、丝绸水面与底壁焦散的呈现权重（0..1）。 / 3D crystal water body, silk surface ribbon, and floor caustics presence (0..1).</param>
/// <param name="UiPresence">玻璃蚀刻音量 UI（喇叭、水位光丝与百分比读数）的呈现权重（0..1）。 / Glass-etched volume UI (speaker, hairline divider, numerals) presence (0..1).</param>
/// <param name="OverallReveal">兼容总显现进度（0 = 完全退出，1 = 完全处于水态）。 / Overall compatibility reveal factor (0..1).</param>
/// <param name="IsEntering">当前是否正朝水态展开（用于决定入场/退场的微妙方向动势）。 / Whether the choreography is currently advancing into (vs. exiting from) water mode.</param>
/// <param name="LastDirection">最近一次滚轮方向（+1 上滚注水，-1 下滚退水，0 静止）。 / Last wheel scroll direction (+1 up, -1 down, 0 idle).</param>
public readonly record struct CapsuleWaterStageState(
    double MediaPresence,
    double ShellPresence,
    double WaterPresence,
    double UiPresence,
    double OverallReveal,
    bool IsEntering,
    int LastDirection);

/// <summary>
/// 胶囊自下而上无色光学注水动画的流体力学与衔接编排内核：
/// 驱动四通道无重影入退场编排（中途可随时打断无缝衔接）、C¹ 连续平滑流体动量（上下反滚零跳变）、
/// 垂直液位弹簧阻尼、渐启行进涟漪、退水玻璃光膜、逐位数字光学滚轮与静音平滑变形。
/// Pure fluid-physics and transition-choreography kernel for the bottom-to-top colorless liquid capsule:
/// drives four-channel overlap-free enter/exit choreography (interruptible at any millisecond), C1-continuous
/// momentum smoothing across direction reversals, damped vertical fill, smooth-onset ripples, receding wet film,
/// per-digit optical rolling, and continuous mute morphing.
/// </summary>
public sealed class CapsuleWaterPhysics
{
    /// <summary>停止滚动后的停留展示时长（秒）。 / Hold duration after the last scroll event (seconds).</summary>
    public const double DefaultHoldSeconds = 1.45;

    /// <summary>原媒体内容退场让位时长（秒，先于音量数字显现以消除文字重影）。 / Media stage exit duration (seconds; clears before volume numerals emerge).</summary>
    public const double MediaExitDurationSeconds = 0.105;

    /// <summary>原媒体内容优雅回显时长（秒，待音量数字完全消隐后平滑浮现）。 / Media stage return duration (seconds; resurfaces after volume UI dissolves).</summary>
    public const double MediaReturnDurationSeconds = 0.265;

    /// <summary>玻璃水腔外壁结晶显影时长（秒）。 / Crystal glass vessel shell enter duration (seconds).</summary>
    public const double ShellEnterDurationSeconds = 0.165;

    /// <summary>玻璃水腔外壁透明消隐时长（秒）。 / Crystal glass vessel shell exit duration (seconds).</summary>
    public const double ShellExitDurationSeconds = 0.245;

    /// <summary>纯水水体唤醒显影时长（秒）。 / Liquid water wake-up enter duration (seconds).</summary>
    public const double WaterEnterDurationSeconds = 0.165;

    /// <summary>纯水水体平息溶解时长（秒）。 / Liquid water calm-and-dissolve exit duration (seconds).</summary>
    public const double WaterExitDurationSeconds = 0.240;

    /// <summary>玻璃蚀刻音量 UI 显现时长（秒）。 / Glass-etched volume UI enter duration (seconds).</summary>
    public const double UiEnterDurationSeconds = 0.145;

    /// <summary>玻璃蚀刻音量 UI 优先退隐时长（秒）。 / Glass-etched volume UI priority exit duration (seconds).</summary>
    public const double UiExitDurationSeconds = 0.135;

    private const double BaseSpringFrequency = 15.6;
    private const double BaseSpringDampingRatio = 0.74;
    private const double PhysicsStepSeconds = 1.0 / 120.0;
    private const double RippleLifetimeSeconds = 0.68;
    private const double InletDurationSeconds = 0.075;
    private const int MaxRipples = 5;
    private const int SurfaceIntervals = 80;
    private static readonly double[] LeftInletProfile = BuildInletProfile(-1);
    private static readonly double[] RightInletProfile = BuildInletProfile(+1);

    private readonly SurfaceRippleWave[] _ripples = new SurfaceRippleWave[MaxRipples];
    private readonly double[] _leftPacket = new double[SurfaceIntervals + 1];
    private readonly double[] _rightPacket = new double[SurfaceIntervals + 1];
    private double _holdRemaining;
    private bool _reducedMotion;

    // Smooth C¹ excitation reservoirs so wheel notches & rapid Up↔Down reversals never snap surface tilt or wave height.
    private double _impulseTarget;
    private double _sloshExcitation;
    private double _scrollCadence;
    private double _digitRollDuration = 0.125;
    private SurfaceMode _longWave;
    private SurfaceMode _returnWave;
    private SurfaceMode _capillaryWave;
    private SurfaceMode _crossWave;
    private double _modeScale;
    private double _surfaceScale;

    /// <summary>当前目标音量百分比（0..100）。 / Current target volume percent (0..100).</summary>
    public int VolumePercent { get; private set; } = 50;

    /// <summary>上一次稳定显示的音量百分比，用于逐位光学滚轮平滑过渡。 / Prior volume percent used for differential per-digit optical rolling.</summary>
    public int PreviousVolumePercent { get; private set; } = 50;

    /// <summary>逐位数字光学滚轮进度（0 = 刚起滚，1 = 已稳稳落位）。 / Per-digit optical roll progress (0..1, 1 = settled).</summary>
    public double DigitRollProgress { get; private set; } = 1.0;

    /// <summary>数字滚轮滑动方向（+1 向上增音滚动，-1 向下减音滚动）。 / Digit roll direction (+1 scrolling up, -1 scrolling down).</summary>
    public int DigitRollDirection { get; private set; }

    /// <summary>喇叭声波与静音叉号之间的连续变形进度（0 = 活跃声波，1 = 静音 ×）。 / Continuous morph factor between acoustic arcs (0) and muted cross (1).</summary>
    public double MuteMorph { get; private set; }

    /// <summary>经 C¹ 阻尼平滑的读数微幅上下呼吸位移（正值下沉、负值微抬，DIP）。 / Smoothly damped subtle vertical kinetic nudge for the readout (DIP).</summary>
    public double VisualKineticLift { get; private set; }

    /// <summary>目标归一化垂直液位（0 = 空，0.5 = 胶囊垂直正中，1 = 灌满顶壁）。 / Target vertical fill level (0..1, 50% maps to exact mid-height 0.5).</summary>
    public double TargetFill { get; private set; } = 0.5;

    /// <summary>当前弹簧阻尼平滑后的显示垂直液位（0..1）。 / Current physically damped vertical display fill (0..1).</summary>
    public double DisplayFill { get; private set; } = 0.5;

    /// <summary>退水时略滞留在上方玻璃内壁的薄水光膜高度（0..1）。 / Trailing wet-glass veil height when water recedes downward.</summary>
    public double TrailingFill { get; private set; } = 0.5;

    /// <summary>垂直液位变化速率（每秒归一化单位）。 / Vertical fill velocity in normalized units per second.</summary>
    public double FillVelocity { get; private set; }

    /// <summary>经 C¹ 惯性平滑后的带符号注水/退水动量冲量（+1 向上注水，-1 向下退水；反滚时平滑过零绝不跳变）。 / C1-smoothed signed vertical flow impulse (+1 rising fill, -1 falling drain; crosses zero smoothly on reversal).</summary>
    public double FlowImpulse { get; private set; }

    /// <summary>原始注入的目标动量（供物理响应与测试检视）。 / Raw injected momentum target feeding the smooth FlowImpulse inertia filter.</summary>
    public double TargetFlowImpulse => _impulseTarget;

    /// <summary>经过平滑的液面摇曳能量（0..1）。 / C1-smoothed horizontal surface slosh energy (0..1).</summary>
    public double SloshEnergy { get; private set; }

    /// <summary>水体内部柔和光学焦散的连续相位（正增上浮、负减下收）。 / Continuous phase driving underwater optical caustics.</summary>
    public double FlowPhase { get; private set; }

    /// <summary>水平液面双层微澜的振荡时钟（秒）。 / Wave oscillation clock in seconds.</summary>
    public double WaveTime { get; private set; }

    /// <summary>原媒体舞台呈现权重（1 = 完全显示媒体胶囊，0 = 完全隐退给水胶囊）。 / Resting media stage presence (1 = media visible, 0 = hidden).</summary>
    public double MediaPresence { get; private set; } = 1.0;

    /// <summary>玻璃水腔外壁呈现权重（0..1）。 / Crystal glass vessel shell presence (0..1).</summary>
    public double ShellPresence { get; private set; }

    /// <summary>无色纯水体与 3D 丝绸水面呈现权重（0..1）。 / Crystal pure-water body and 3D ribbon presence (0..1).</summary>
    public double WaterPresence { get; private set; }

    /// <summary>玻璃蚀刻音量 UI 呈现权重（0..1）。 / Glass-etched volume UI presence (0..1).</summary>
    public double UiPresence { get; private set; }

    /// <summary>水态覆盖层整体显现进度（0 = 完全收起，1 = 完全进入水态）。 / Overall reveal factor (0 = dismissed, 1 = full-capsule water mode).</summary>
    public double Reveal => Math.Clamp(Math.Max(ShellPresence, Math.Max(WaterPresence, UiPresence)), 0.0, 1.0);

    /// <summary>当前四通道编排状态快照。 / Snapshot of the current four-channel stage transition state.</summary>
    public CapsuleWaterStageState Stage => new(
        MediaPresence,
        ShellPresence,
        WaterPresence,
        UiPresence,
        Reveal,
        _holdRemaining > 0,
        LastDirection);

    /// <summary>最近一次滚动方向（+1 增加注水，-1 减少退水，0 静止）。 / Last scroll direction (+1 increase, -1 decrease, 0 idle).</summary>
    public int LastDirection { get; private set; }

    /// <summary>满管（100%）触顶再上滚激发的全管水晶折射扫光脉冲（0..1）。 / Full-seal crystal refraction sweep pulse at 100% (0..1).</summary>
    public double FullBoundaryPulse { get; private set; }

    /// <summary>空腔（0%）触底再下滚激发的轻柔静音微震脉冲（0..1）。 / Empty-chamber subtle feedback pulse at 0% (0..1).</summary>
    public double EmptyBoundaryPulse { get; private set; }

    /// <summary>音量图标与数字读数的极轻光学呼吸脉冲（0..1）。 / Subtle optical breathing pulse on volume change (0..1).</summary>
    public double ChangePulse { get; private set; }

    /// <summary>是否处于活跃停留阶段。 / Whether the hold timer is active before graceful exit begins.</summary>
    public bool IsHolding => _holdRemaining > 0;

    /// <summary>水体效果是否仍处于显现、停留或退场过渡动画中。 / Whether the liquid animation is currently active or transitioning.</summary>
    public bool IsActive => _holdRemaining > 0 || Reveal > 0.001 || MediaPresence < 0.999;

    /// <summary>只读访问当前活跃的水平液面行进涟漪数组。 / Read-only view of active horizontal surface ripples.</summary>
    public ReadOnlySpan<SurfaceRippleWave> Ripples => _ripples;

    /// <summary>
    /// Samples water height relative to the mean level, in fractions of chamber height (positive up, ±0.14 max).
    /// Position runs left to right and depth runs front to back, both from 0 to 1.
    /// </summary>
    public double SampleSurfaceDisplacement(double position, double depth = 0.0)
    {
        if (_surfaceScale == 0)
            return 0;

        depth = Math.Clamp(depth, 0.0, 1.0);
        position = Math.Clamp(position, 0.0, 1.0);
        double first = Math.Cos(Math.PI * position);
        double second = 2.0 * first * first - 1.0;
        double third = (2.0 * second - 1.0) * first;
        // Closed-end modes have a horizontal tangent at each wall and add no net fill.
        double modeHeight = _longWave.Height * first
            + (_returnWave.Height + _crossWave.Height * (1.0 - 2.0 * depth)) * second
            + _capillaryWave.Height * (1.0 - 0.25 * depth) * third;
        double sample = position * SurfaceIntervals;
        double lag = 1.65 * depth;
        double packetHeight = SamplePacket(_leftPacket, sample - lag) + SamplePacket(_rightPacket, sample + lag);
        double height = _modeScale * modeHeight + (1.0 - 0.20 * depth) * packetHeight;
        double excess = Math.Abs(height) - 0.11;
        if (excess > 0)
            height = Math.CopySign(0.11 + 0.03 * excess / (0.03 + excess), height);
        return _surfaceScale * height;
    }

    private static double SamplePacket(double[] packet, double sample)
    {
        sample = Math.Clamp(sample, 0.0, SurfaceIntervals);
        int i = Math.Min((int)sample, SurfaceIntervals - 1);
        return packet[i] + (packet[i + 1] - packet[i]) * (sample - i);
    }

    /// <summary>
    /// 触发或续期一次自下而上的注水/退水音量滚轮反馈。
    /// Triggers or refreshes the bottom-to-top liquid animation for a volume scroll event.
    /// </summary>
    public void TriggerVolume(int volumePercent, int deltaSteps, int? previousPercent = null, bool reducedMotion = false)
    {
        bool wasCompletelyIdle = !IsActive;
        _reducedMotion = reducedMotion;

        int clamped = Math.Clamp(volumePercent, 0, 100);
        double nextFill = clamped / 100.0;
        int prevClamped = previousPercent.HasValue ? Math.Clamp(previousPercent.Value, 0, 100) : VolumePercent;
        int oldVisibleVolume = VolumePercent;
        int direction = deltaSteps > 0 ? 1 : (deltaSteps < 0 ? -1 : (clamped > prevClamped ? 1 : clamped < prevClamped ? -1 : 0));
        bool pressingBoundary = clamped == prevClamped && ((clamped == 100 && direction > 0) || (clamped == 0 && direction < 0));

        VolumePercent = clamped;
        TargetFill = nextFill;
        _holdRemaining = DefaultHoldSeconds;

        if (wasCompletelyIdle)
        {
            double startFill = previousPercent.HasValue || pressingBoundary
                ? prevClamped / 100.0
                : Math.Clamp(nextFill - direction * 0.04, 0.0, 1.0);
            DisplayFill = reducedMotion ? nextFill : startFill;
            TrailingFill = DisplayFill;
            FillVelocity = 0;
            FlowImpulse = 0;
            _impulseTarget = 0;
            SloshEnergy = 0;
            _sloshExcitation = 0;
            _scrollCadence = 0;
            VisualKineticLift = 0;
            MuteMorph = clamped <= 0 ? 1.0 : 0.0;

            // On fresh entry, the entire glass-etched readout glides cleanly into view once media clears — avoid noisy double-rolling.
            PreviousVolumePercent = clamped;
            DigitRollProgress = 1.0;
            DigitRollDirection = direction;
            ClearSurface();
        }
        else if (reducedMotion)
        {
            DisplayFill = nextFill;
            TrailingFill = nextFill;
            FillVelocity = 0;
            PreviousVolumePercent = clamped;
            DigitRollProgress = 1.0;
            MuteMorph = clamped <= 0 ? 1.0 : 0.0;
        }
        else if (clamped != oldVisibleVolume)
        {
            // While water capsule is active (or resuming mid-exit), trigger a silky per-digit differential roll.
            bool continuousSameDir = DigitRollProgress < 0.92 && DigitRollDirection == direction && direction != 0;
            PreviousVolumePercent = oldVisibleVolume;
            DigitRollDirection = direction != 0 ? direction : (clamped > oldVisibleVolume ? 1 : -1);
            DigitRollProgress = continuousSameDir ? 0.14 : 0.0;
            _digitRollDuration = Math.Clamp(0.128 - _scrollCadence * 0.052, 0.072, 0.128);
        }

        if (direction != 0)
        {
            LastDirection = direction;
            ChangePulse = Math.Min(1.0, Math.Max(ChangePulse, 0.88));
        }

        if (reducedMotion)
        {
            MediaPresence = 0.0;
            ShellPresence = 1.0;
            WaterPresence = 1.0;
            UiPresence = 1.0;
            FlowImpulse = 0;
            _impulseTarget = 0;
            SloshEnergy = 0;
            _sloshExcitation = 0;
            _scrollCadence = 0;
            VisualKineticLift = 0;
            FullBoundaryPulse = 0;
            EmptyBoundaryPulse = 0;
            ChangePulse = 0;
            ClearSurface();
            return;
        }

        if (pressingBoundary)
        {
            if (direction > 0)
                FullBoundaryPulse = 1.0;
            else
                EmptyBoundaryPulse = 1.0;
            return;
        }

        if (direction == 0)
            return;

        _scrollCadence = Math.Clamp(_scrollCadence + 0.34, 0.0, 1.0);
        double magnitude = Math.Min(1.0, 0.48 + 0.16 * Math.Abs((double)deltaSteps));
        double retainedImpulse = direction * _impulseTarget < 0 ? _impulseTarget * 0.24 : _impulseTarget;
        _impulseTarget = Math.Clamp(retainedImpulse + direction * magnitude, -1.0, 1.0);
        _sloshExcitation = Math.Min(1.0, _sloshExcitation + magnitude * 0.78);
        SpawnRipple(direction, magnitude);
    }

    /// <summary>同步异步音频确认后的精确音量百分比。 / Synchronizes the exact confirmed volume without injecting a duplicate impulse.</summary>
    public void SyncConfirmedVolume(int volumePercent)
    {
        int clamped = Math.Clamp(volumePercent, 0, 100);
        int oldVolume = VolumePercent;
        VolumePercent = clamped;
        TargetFill = clamped / 100.0;

        if (_reducedMotion)
        {
            DisplayFill = TargetFill;
            TrailingFill = TargetFill;
            PreviousVolumePercent = clamped;
            DigitRollProgress = 1.0;
            MuteMorph = clamped <= 0 ? 1.0 : 0.0;
            return;
        }

        if (clamped == oldVolume)
            return;

        // If an optimistic roll just started and audio rounding differed by 1-2%, seamlessly retarget in flight without double-rolling.
        if (DigitRollProgress < 0.45 && Math.Abs(clamped - oldVolume) <= 2)
        {
            if (clamped == PreviousVolumePercent)
                DigitRollProgress = 1.0;
            return;
        }

        PreviousVolumePercent = oldVolume;
        DigitRollDirection = clamped > oldVolume ? 1 : -1;
        DigitRollProgress = 0.0;
        _digitRollDuration = 0.105;
    }

    /// <summary>收起水体动画（可选立即归零清理）。 / Dismisses the water animation gracefully or immediately.</summary>
    public void Dismiss(bool immediate = false)
    {
        _holdRemaining = 0;
        if (immediate)
        {
            MediaPresence = 1.0;
            ShellPresence = 0.0;
            WaterPresence = 0.0;
            UiPresence = 0.0;
            FlowImpulse = 0;
            _impulseTarget = 0;
            SloshEnergy = 0;
            _sloshExcitation = 0;
            _scrollCadence = 0;
            FillVelocity = 0;
            VisualKineticLift = 0;
            FullBoundaryPulse = 0;
            EmptyBoundaryPulse = 0;
            ChangePulse = 0;
            PreviousVolumePercent = VolumePercent;
            DigitRollProgress = 1.0;
            ClearSurface();
        }
    }

    /// <summary>推进一帧物理仿真与四通道编排，返回是否需要继续请求下一帧。 / Advances the simulation and four-channel choreography by <paramref name="elapsedSeconds"/> and returns whether rendering should continue.</summary>
    public bool Advance(double elapsedSeconds)
    {
        if (!double.IsFinite(elapsedSeconds) || elapsedSeconds <= 0.0 || !IsActive)
            return IsActive;

        // After two seconds without input every stage has finished, even if the compositor was stalled.
        double elapsed = Math.Min(elapsedSeconds, 2.0);
        int steps = (int)Math.Ceiling(elapsed / PhysicsStepSeconds);
        double dt = elapsed / steps;
        for (int i = 0; i < steps; i++)
        {
            if (!AdvanceStep(dt))
                return false;
        }
        return true;
    }

    private bool AdvanceStep(double dt)
    {
        bool entering = _holdRemaining > 0;
        if (entering)
            _holdRemaining = Math.Max(0, _holdRemaining - dt);

        if (_reducedMotion)
        {
            if (entering)
            {
                MediaPresence = 0.0;
                ShellPresence = 1.0;
                WaterPresence = 1.0;
                UiPresence = 1.0;
            }
            else
            {
                Dismiss(immediate: true);
                return false;
            }

            DisplayFill = TargetFill;
            TrailingFill = TargetFill;
            PreviousVolumePercent = VolumePercent;
            DigitRollProgress = 1.0;
            MuteMorph = VolumePercent <= 0 ? 1.0 : 0.0;
            ChangePulse = Math.Max(0, ChangePulse - dt / 0.28);
            return true;
        }

        // --- Four-channel overlap-free choreography (100% continuous when interrupted mid-flight!) ---
        if (entering)
        {
            // 1. Media stage exits swiftly so song title & album art clear BEFORE glass-etched volume numerals arrive.
            MediaPresence = Math.Max(0.0, MediaPresence - dt / MediaExitDurationSeconds);

            // 2. Blown-glass shell crystallizes immediately over the capsule rim with seamless lighting handoff.
            ShellPresence = Math.Min(1.0, ShellPresence + dt / ShellEnterDurationSeconds);

            // 3. Crystal pure water wakes almost immediately so the capsule never passes through a hollow dark void!
            if (ShellPresence >= 0.04)
                WaterPresence = Math.Min(1.0, WaterPresence + dt / WaterEnterDurationSeconds);

            // 4. Volume UI strictly waits until media content has virtually cleared (MediaPresence <= 0.16) — zero text collision!
            if (MediaPresence <= 0.16)
                UiPresence = Math.Min(1.0, UiPresence + dt / UiEnterDurationSeconds);
        }
        else
        {
            // 1. Volume UI dissolves FIRST so the left visual canvas clears completely before song text returns.
            UiPresence = Math.Max(0.0, UiPresence - dt / UiExitDurationSeconds);

            // 2. Water gently calms and dissolves right as UI lifts away.
            if (UiPresence <= 0.72)
                WaterPresence = Math.Max(0.0, WaterPresence - dt / WaterExitDurationSeconds);

            // 3. Glass chamber clears in tandem with dissolving water so the album aurora warms right through with zero dark dip.
            if (WaterPresence <= 0.84)
                ShellPresence = Math.Max(0.0, ShellPresence - dt / ShellExitDurationSeconds);

            // 4. Media content resurfaces ONLY after volume UI is completely clear (UiPresence <= 0.06) and chamber opens.
            if (UiPresence <= 0.06 && ShellPresence <= 0.82)
                MediaPresence = Math.Min(1.0, MediaPresence + dt / MediaReturnDurationSeconds);
        }

        if (!entering && ShellPresence <= 0.0005 && WaterPresence <= 0.0005 && UiPresence <= 0.0005 && MediaPresence >= 0.9995)
        {
            Dismiss(immediate: true);
            return false;
        }

        // --- C¹ Continuous fluid physics ---
        _scrollCadence *= Math.Exp(-dt / 0.26);
        if (_scrollCadence < 0.004) _scrollCadence = 0;

        // Slightly tighter spring responsiveness during rapid continuous scrolling; velvety liquid glide when settling.
        double springFreq = BaseSpringFrequency + _scrollCadence * 3.2;
        double springDamping = BaseSpringDampingRatio + _scrollCadence * 0.08;
        double displacement = TargetFill - DisplayFill;
        double accel = springFreq * springFreq * displacement - 2.0 * springDamping * springFreq * FillVelocity;
        FillVelocity += accel * dt;
        DisplayFill += FillVelocity * dt;
        if (DisplayFill < 0.0)
        {
            DisplayFill = 0.0;
            if (FillVelocity < 0) FillVelocity *= -0.15;
        }
        else if (DisplayFill > 1.0)
        {
            DisplayFill = 1.0;
            if (FillVelocity > 0) FillVelocity *= -0.15;
        }

        // Thin wet glass veil clings softly behind a falling surface before sliding away.
        if (DisplayFill >= TrailingFill)
        {
            TrailingFill = DisplayFill;
        }
        else
        {
            double lagDecay = 1.0 - Math.Exp(-dt / 0.19);
            TrailingFill += (DisplayFill - TrailingFill) * lagDecay;
        }

        // Decay raw excitation reservoirs faster during graceful exit so the surface visibly calms before dissolving.
        double targetDecayTau = entering ? 0.30 : 0.14;
        _impulseTarget *= Math.Exp(-dt / targetDecayTau);
        if (Math.Abs(_impulseTarget) < 0.003) _impulseTarget = 0;

        _sloshExcitation *= Math.Exp(-dt / (entering ? 0.26 : 0.13));
        if (_sloshExcitation < 0.003) _sloshExcitation = 0;

        // Smooth C¹ inertia filter on FlowImpulse: crosses zero smoothly on Up↔Down reversal — ZERO single-frame tilt snap!
        bool reversing = _impulseTarget * FlowImpulse < -0.001;
        double impulseTau = reversing
            ? 0.068
            : (Math.Abs(_impulseTarget) > Math.Abs(FlowImpulse) ? 0.048 : (entering ? 0.36 : 0.18));
        FlowImpulse += (_impulseTarget - FlowImpulse) * (1.0 - Math.Exp(-dt / impulseTau));
        if (Math.Abs(FlowImpulse) < 0.002 && _impulseTarget == 0) FlowImpulse = 0;

        // Smooth C¹ envelope on SloshEnergy: waves swell organically on wheel clicks instead of popping in 1 frame!
        double targetSlosh = Math.Min(1.0, Math.Max(_sloshExcitation, Math.Abs(FlowImpulse) * 0.86 + Math.Abs(FillVelocity) * 0.48));
        double sloshTau = targetSlosh > SloshEnergy ? 0.068 : (entering ? 0.48 : 0.20);
        SloshEnergy += (targetSlosh - SloshEnergy) * (1.0 - Math.Exp(-dt / sloshTau));
        if (SloshEnergy < 0.002 && targetSlosh < 0.002) SloshEnergy = 0;

        FlowPhase += 2.40 * FlowImpulse * dt;
        WaveTime += dt * (1.40 * SloshEnergy + Math.Abs(FlowImpulse));

        // Smoothly damped subtle vertical kinetic nudge for the readout (never snaps on direction flip!).
        double targetLift = Math.Clamp(-FlowImpulse * 0.78, -0.75, 0.65);
        VisualKineticLift += (targetLift - VisualKineticLift) * (1.0 - Math.Exp(-dt / 0.065));

        // Continuous mute ↔ active sound-wave icon morph.
        double targetMute = VolumePercent <= 0 ? 1.0 : 0.0;
        MuteMorph += (targetMute - MuteMorph) * (1.0 - Math.Exp(-dt / 0.052));
        if (Math.Abs(targetMute - MuteMorph) < 0.003) MuteMorph = targetMute;

        // Per-digit differential optical odometer progression.
        if (DigitRollProgress < 1.0)
        {
            DigitRollProgress = Math.Min(1.0, DigitRollProgress + dt / Math.Max(0.05, _digitRollDuration));
            if (DigitRollProgress >= 1.0)
                PreviousVolumePercent = VolumePercent;
        }

        FullBoundaryPulse = Math.Max(0.0, FullBoundaryPulse - dt / 0.58);
        EmptyBoundaryPulse = Math.Max(0.0, EmptyBoundaryPulse - dt / 0.42);
        ChangePulse = Math.Max(0.0, ChangePulse - dt / 0.30);

        AdvanceSurface(dt);
        return true;
    }

    private void SpawnRipple(int direction, double strength)
    {
        int slot = 0;
        double oldest = -1;
        for (int i = 0; i < _ripples.Length; i++)
        {
            if (!_ripples[i].Active)
            {
                slot = i;
                break;
            }
            if (_ripples[i].Progress > oldest)
            {
                oldest = _ripples[i].Progress;
                slot = i;
            }
        }

        _ripples[slot] = new SurfaceRippleWave
        {
            Progress = 0.0,
            Direction = direction,
            Strength = strength,
            Active = true
        };
    }

    private void ClearSurface()
    {
        Array.Clear(_ripples);
        Array.Clear(_leftPacket);
        Array.Clear(_rightPacket);
        _longWave = _returnWave = _capillaryWave = _crossWave = default;
        _surfaceScale = 0;
    }

    private void AdvanceSurface(double dt)
    {
        double inletImpulse = 0;
        for (int i = 0; i < _ripples.Length; i++)
        {
            if (!_ripples[i].Active)
                continue;

            ref var r = ref _ripples[i];
            double age = r.Progress * RippleLifetimeSeconds;
            if (age < InletDurationSeconds)
            {
                // Integrate the short inlet pulse across this step, keeping height and velocity continuous on reversal.
                double start = age / InletDurationSeconds;
                double end = Math.Min(1.0, (age + dt) / InletDurationSeconds);
                double fraction = end * end * (3.0 - 2.0 * end) - start * start * (3.0 - 2.0 * start);
                inletImpulse += r.Direction * r.Strength * fraction;
            }
            r.Progress += dt / RippleLifetimeSeconds;
            if (r.Progress >= 1.0)
                r.Active = false;
        }

        // An off-center inlet excites the first three longitudinal modes. The transverse return is weaker
        // and damps sooner, so the front and back edges briefly catch the light at different angles.
        _longWave.Advance(dt, -0.95 * inletImpulse, 8.3, 3.35);
        _returnWave.Advance(dt, -0.78 * inletImpulse, 14.4, 3.85);
        _capillaryWave.Advance(dt, 0.66 * inletImpulse, 20.1, 4.55);
        _crossWave.Advance(dt, 0.32 * inletImpulse, 16.7, 4.8);

        AdvancePackets(dt, inletImpulse);
        double amplitudeBound = Math.Abs(_longWave.Height) + Math.Abs(_returnWave.Height)
            + Math.Abs(_capillaryWave.Height) + Math.Abs(_crossWave.Height);
        double clearance = Math.Min(DisplayFill, 1.0 - DisplayFill);
        _modeScale = 0.14 / Math.Max(0.14, amplitudeBound);
        _surfaceScale = Math.Min(1.0, clearance / 0.14);
    }

    private static double[] BuildInletProfile(int direction)
    {
        var profile = new double[SurfaceIntervals + 1];
        for (int i = 0; i <= SurfaceIntervals; i++)
        {
            double x = (direction * (i / (double)SurfaceIntervals - 0.70) - 0.016) / 0.068;
            // Compact crest, wider drawdown and weaker trailing crest. The three lobes have equal net inflow and outflow.
            profile[i] = 0.13 * (Lobe(x) - 0.43 * Lobe((x + 2.0) / 2.54)
                + 0.13 * Lobe((x + 3.0) / 0.70));
        }
        return profile;

        static double Lobe(double x)
        {
            double v = Math.Max(0.0, 1.0 - x * x);
            return v * v * v;
        }
    }

    private void AdvancePackets(double dt, double inletImpulse)
    {
        // Advect both packets away from the inlet. Already released crests remain in the tank when a wheel event reverses.
        double travel = 0.95 * SurfaceIntervals * dt;
        double decay = Math.Exp(-dt / 0.42);
        double leftWall = _leftPacket[0];
        double rightWall = _rightPacket[SurfaceIntervals];
        for (int i = 0; i <= SurfaceIntervals; i++)
        {
            int j = SurfaceIntervals - i;
            double fromRight = i == SurfaceIntervals ? 0.22 * rightWall : _leftPacket[i + 1];
            double fromLeft = j == 0 ? 0.22 * leftWall : _rightPacket[j - 1];
            _leftPacket[i] = decay * (_leftPacket[i] + travel * (fromRight - _leftPacket[i])) + inletImpulse * LeftInletProfile[i];
            _rightPacket[j] = decay * (_rightPacket[j] + travel * (fromLeft - _rightPacket[j])) + inletImpulse * RightInletProfile[j];
        }
    }

    private struct SurfaceMode
    {
        public double Height;
        private double _velocity;

        public void Advance(double dt, double impulse, double frequency, double damping)
        {
            _velocity += impulse - dt * (frequency * frequency * Height + 2.0 * damping * _velocity);
            Height += _velocity * dt;
        }
    }
}
