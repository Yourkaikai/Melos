namespace AFMediaBar.Classes.Services;

/// <summary>实时多频段音频采样（RMS 总响度与低/中/高三频能量）。 / Real-time multi-band audio sample (overall RMS plus bass, mid, and treble levels).</summary>
public readonly record struct MusicBandSample(double Rms, double Bass, double Mid, double Treble);

/// <summary>由鼓点或军鼓瞬态触发的离散声波冲击环状态。 / Discrete radial sonic shockwave triggered by a kick or snare transient.</summary>
public readonly record struct KineticShockwave(double Progress, double Strength, bool IsSecondary);

/// <summary>多频声光剧场单帧物理与声光状态快照。 / Per-frame acoustic physics and lighting snapshot for the Acoustic Kinetic Stage.</summary>
public readonly record struct KineticStageSnapshot(
    double Energy,
    double BassPulse,
    double MidSwell,
    double SnareSnap,
    double TrebleSpark,
    double DiscBounce,
    double ShellBreath,
    double OrbitSpeedMultiplier,
    double SpinVelocityDegPerSec,
    double HorizonWavePhase,
    double AuroraOpacityGain,
    double AuroraRadiusFactor,
    double WireBloom,
    double ProgressEnergy,
    bool AudioPresent,
    double ShellPunch,
    double BeatAccent);

/// <summary>
/// 多频声光剧场物理与包络引擎：将 WASAPI 低/中/高频瞬态解析为脉冲、冲击波、弹簧振膜与流光加速度，纯逻辑无 UI 依赖。
/// Acoustic Kinetic Stage physics and envelope engine: transforms 3-band WASAPI audio into pulses, shockwaves, subwoofer spring bounce, and rim acceleration with zero UI dependencies.
/// </summary>
public sealed class KineticStageEnvelope
{
    private const double SilenceThreshold = 0.0008;
    private const double ShockwaveDurationSeconds = 0.88;
    private const double BeatAccentIntervalSeconds = 0.72;
    private const double BeatAccentAttackSeconds = 0.06;
    private const double BeatAccentDurationSeconds = 0.32;
    private const double BaseOrbitSpeed = 1.15;
    private const double BaseSpinDegPerSec = 36.0;

    private readonly KineticShockwave[] _shockwaves = new KineticShockwave[4];
    private double _rmsReference = 0.06;
    private double _bassAverage;
    private double _midAverage;
    private double _trebleAverage;

    private double _energy;
    private double _bassPulse;
    private double _midSwell;
    private double _snareSnap;
    private double _trebleSpark;
    private double _shellBreath;
    private double _wireBloom;

    private double _discPos;
    private double _discKick;
    private double _shellPunch;
    private double _shellPunchPos;
    private double _orbitSpeed = BaseOrbitSpeed;
    private double _spinVelocity = BaseSpinDegPerSec;
    private double _auroraRadius;
    private double _auroraOpacityGain = 0.42;
    private double _progressEnergy;
    private double _kickCooldown;
    private double _snareCooldown;
    private double _bassImpactCooldown;
    private double _snareImpactCooldown;
    private double _beatAccentElapsed = BeatAccentIntervalSeconds;
    private double _beatAccentStrength;
    private bool _strongBass;
    private int _nextShockwaveSlot;

    private double _horizonPhase;
    private double _fallbackPhase;

    /// <summary>当前活跃的离散声波冲击环只读视图（固定 4 槽，零帧分配）。 / Read-only view of the 4 fixed shockwave slots (zero per-frame allocation).</summary>
    public ReadOnlySpan<KineticShockwave> Shockwaves => _shockwaves;

    /// <summary>最近一次推进后的状态快照。 / Most recent snapshot after advancing the envelope.</summary>
    public KineticStageSnapshot Current { get; private set; } = CreateDefaultSnapshot();

    /// <summary>推进一帧物理与声光包络。 / Advances the acoustic envelope and spring physics by one frame.</summary>
    public void Advance(MusicBandSample sample, bool audioAvailable, double seconds, double intensity = 1.0)
    {
        double dt = double.IsFinite(seconds) ? Math.Clamp(seconds, 0, 0.1) : 0;
        double scale = double.IsFinite(intensity) ? Math.Clamp(intensity, 0.3, 1.5) : 1.0;

        double rms = Clean(sample.Rms);
        double bass = Clean(sample.Bass);
        double mid = Clean(sample.Mid);
        double treble = Clean(sample.Treble);

        if (dt > 0)
        {
            _fallbackPhase = (_fallbackPhase + dt / 4.2) % 1.0;
            _kickCooldown = Math.Max(0, _kickCooldown - dt);
            _snareCooldown = Math.Max(0, _snareCooldown - dt);
            _bassImpactCooldown = Math.Max(0, _bassImpactCooldown - dt);
            _snareImpactCooldown = Math.Max(0, _snareImpactCooldown - dt);
        }

        _rmsReference = Math.Max(0.012, Math.Max(rms, _rmsReference * Math.Exp(-dt / 2.2)));

        bool audible = audioAvailable && rms >= SilenceThreshold;
        double energyRaw = audible ? Math.Clamp(Math.Sqrt(rms / _rmsReference) * 0.90, 0, 1) : 0;
        double bassLevel = audible ? Math.Clamp((bass / _rmsReference) * 1.15, 0, 1) : 0;
        double midLevel = audible ? Math.Clamp((mid / _rmsReference) * 1.35, 0, 1) : 0;
        double trebleLevel = audible ? Math.Clamp((treble / _rmsReference) * 2.20, 0, 1) : 0;

        double bassRise = audible ? Math.Max(0, bassLevel - _bassAverage) : 0;
        double midRise = audible ? Math.Max(0, midLevel - _midAverage) : 0;
        double trebleRise = audible ? Math.Max(0, trebleLevel - _trebleAverage) : 0;

        _bassAverage = Follow(_bassAverage, bassLevel, dt, 0.26);
        _midAverage = Follow(_midAverage, midLevel, dt, 0.28);
        _trebleAverage = Follow(_trebleAverage, trebleLevel, dt, 0.20);

        _energy = Follow(_energy, energyRaw, dt, energyRaw > _energy ? 0.050 : 0.32);

        double bassOnset = audible ? Math.Clamp(bassRise * 4.2 * (0.35 + 0.65 * bassLevel), 0, 1) : 0;
        _bassPulse = bassOnset > _bassPulse
            ? Follow(_bassPulse, bassOnset, dt, 0.016)
            : Math.Max(bassOnset, _bassPulse * Math.Exp(-dt / 0.17));

        _midSwell = Follow(_midSwell, midLevel, dt, midLevel > _midSwell ? 0.032 : 0.22);

        double snareOnset = audible ? Math.Clamp(midRise * 3.8 * (0.30 + 0.70 * midLevel), 0, 1) : 0;
        _snareSnap = snareOnset > _snareSnap
            ? Follow(_snareSnap, snareOnset, dt, 0.014)
            : Math.Max(snareOnset, _snareSnap * Math.Exp(-dt / 0.14));

        double trebleTarget = audible ? Math.Clamp(trebleLevel * 0.65 + trebleRise * 3.4, 0, 1) : 0;
        _trebleSpark = Follow(_trebleSpark, trebleTarget, dt, trebleTarget > _trebleSpark ? 0.012 : 0.11);

        if (audible && bassRise > 0.13 && bassLevel > 0.24 && _kickCooldown <= 0)
        {
            double strength = Math.Clamp(0.40 + 1.45 * bassRise * bassLevel, 0.40, 0.90);
            SpawnShockwave(strength, isSecondary: false);
            _kickCooldown = 0.24;
        }

        if (audible && bassRise > 0.105 && bassLevel > 0.20 && _bassImpactCooldown <= 0)
        {
            double hit = Math.Clamp(0.45 + 1.85 * bassRise * bassLevel, 0.45, 1.0);
            _discKick = Math.Min(1.0, Math.Max(_discKick, hit));
            _shellPunch = Math.Min(1.0, Math.Max(_shellPunch, hit));
            _bassImpactCooldown = 0.16;
        }

        if (audible && midRise > 0.20 && midLevel > 0.30 && _snareCooldown <= 0)
        {
            double strength = Math.Clamp(0.28 + 1.10 * midRise * midLevel, 0.28, 0.70);
            SpawnShockwave(strength, isSecondary: true);
            _snareCooldown = 0.32;
        }

        if (audible && midRise > 0.18 && midLevel > 0.28 && _snareImpactCooldown <= 0)
        {
            double snapHit = Math.Clamp(0.32 + 1.35 * midRise * midLevel, 0.32, 0.78);
            _shellPunch = Math.Min(1.0, Math.Max(_shellPunch, snapHit * 0.55));
            _snareImpactCooldown = 0.24;
        }

        _discKick *= Math.Exp(-dt / (audible ? 0.14 : 0.08));
        if (_discKick < 0.001) _discKick = 0;
        _shellPunch *= Math.Exp(-dt / (audible ? 0.18 : 0.09));
        if (_shellPunch < 0.001) _shellPunch = 0;

        AdvanceRing(_shockwaves, dt, ShockwaveDurationSeconds);

        double discTarget = audible ? Math.Clamp((0.18 * _energy + 0.48 * _bassPulse + 0.38 * _discKick) * scale, 0, 1.25) : 0;
        _discPos = Follow(_discPos, discTarget, dt, discTarget > _discPos ? 0.032 : 0.22);

        double shellPunchTarget = audible ? Math.Clamp((0.16 * _energy + 0.46 * _bassPulse + 0.62 * _shellPunch) * scale, 0, 1.35) : 0;
        _shellPunchPos = Follow(_shellPunchPos, shellPunchTarget, dt, shellPunchTarget > _shellPunchPos ? 0.024 : 0.24);

        double shellTarget = audible ? Math.Clamp((0.28 * _energy + 0.55 * _bassPulse) * scale, 0, 1.0) : 0;
        _shellBreath = Follow(_shellBreath, shellTarget, dt, shellTarget > _shellBreath ? 0.060 : 0.32);

        double wireTarget = audible ? Math.Clamp((0.75 * _bassPulse + 0.65 * _shellPunch + 0.32 * _snareSnap) * scale, 0, 1.25) : 0;
        _wireBloom = Follow(_wireBloom, wireTarget, dt, wireTarget > _wireBloom ? 0.065 : 0.37);

        bool audioPresent = audible || _energy > 0.02;
        double orbitTarget = audioPresent
            ? Math.Clamp(BaseOrbitSpeed + (0.95 * _energy + 1.35 * _bassPulse + 0.55 * _snareSnap) * scale, 1.0, 3.80)
            : BaseOrbitSpeed;
        _orbitSpeed = Follow(_orbitSpeed, orbitTarget, dt, orbitTarget > _orbitSpeed ? 0.085 : 0.48);

        double spinTarget = audioPresent
            ? BaseSpinDegPerSec + (8.0 * _energy + 6.0 * _bassPulse) * scale
            : BaseSpinDegPerSec;
        _spinVelocity = Follow(_spinVelocity, spinTarget, dt, 0.45);

        if (dt > 0)
        {
            _horizonPhase = (_horizonPhase + dt * (1.2 + 2.4 * (0.4 * _energy + 0.6 * _midSwell) * scale)) % (Math.PI * 2);
        }

        double calmBreath = 0.5 + 0.5 * Math.Cos(2 * Math.PI * _fallbackPhase);
        double auroraOpacityTarget = audioAvailable
            ? Math.Clamp(0.42 + 0.58 * Math.Clamp(0.18 + 0.48 * _energy + 0.52 * _bassPulse * scale, 0, 1), 0.42, 1.0)
            : Math.Clamp(0.42 + 0.28 * calmBreath, 0.42, 1.0);
        _auroraOpacityGain = Follow(_auroraOpacityGain, auroraOpacityTarget, dt, 0.14);

        double auroraRadiusTarget = audioPresent
            ? Math.Clamp((0.32 * _energy + 0.95 * _bassPulse + 0.35 * _snareSnap) * scale, 0, 1.35)
            : (audioAvailable ? 0 : 0.30 * calmBreath);
        _auroraRadius = Follow(_auroraRadius, auroraRadiusTarget, dt, auroraRadiusTarget > _auroraRadius ? 0.035 : 0.30);

        double progressTarget = audioPresent
            ? Math.Clamp((0.22 * _energy + 0.45 * _midSwell + 0.35 * _snareSnap) * scale, 0, 1.0)
            : 0;
        _progressEnergy = Follow(_progressEnergy, progressTarget, dt, progressTarget > _progressEnergy ? 0.045 : 0.30);

        Current = new KineticStageSnapshot(
            Energy: _energy,
            BassPulse: _bassPulse,
            MidSwell: _midSwell,
            SnareSnap: _snareSnap,
            TrebleSpark: _trebleSpark,
            DiscBounce: Math.Clamp(_discPos, 0, 1.25),
            ShellBreath: _shellBreath,
            OrbitSpeedMultiplier: _orbitSpeed,
            SpinVelocityDegPerSec: _spinVelocity,
            HorizonWavePhase: _horizonPhase,
            AuroraOpacityGain: _auroraOpacityGain,
            AuroraRadiusFactor: _auroraRadius,
            WireBloom: _wireBloom,
            ProgressEnergy: _progressEnergy,
            AudioPresent: audioPresent,
            ShellPunch: Math.Clamp(_shellPunchPos, 0, 1.35),
            BeatAccent: AdvanceBeatAccent(bassRise, bassLevel, dt));
    }

    /// <summary>切歌时激发内部流光，不重置音乐相位。 / Sends a wave through the interior on track switches without resetting musical phase.</summary>
    public void TriggerTrackBurst()
    {
        SpawnShockwave(0.76, isSecondary: false);
        _shellPunch = Math.Max(_shellPunch, 0.78);
        _discPos = Math.Max(_discPos, 0.65);
    }

    /// <summary>重置所有声学包络、平滑动量状态与光潮/共振槽位。 / Resets all acoustic envelopes, smoothed momentum state, and light-tide / ripple slots.</summary>
    public void Reset()
    {
        _rmsReference = 0.06;
        _bassAverage = _midAverage = _trebleAverage = 0;
        _energy = _bassPulse = _midSwell = _snareSnap = _trebleSpark = 0;
        _shellBreath = _wireBloom = 0;
        _discPos = _discKick = _shellPunch = _shellPunchPos = 0;
        _orbitSpeed = BaseOrbitSpeed;
        _spinVelocity = BaseSpinDegPerSec;
        _auroraRadius = 0;
        _auroraOpacityGain = 0.42;
        _progressEnergy = 0;
        _kickCooldown = _snareCooldown = _bassImpactCooldown = _snareImpactCooldown = 0;
        _beatAccentElapsed = BeatAccentIntervalSeconds;
        _beatAccentStrength = 0;
        _strongBass = false;
        _nextShockwaveSlot = 0;
        _horizonPhase = _fallbackPhase = 0;
        Array.Clear(_shockwaves);
        Current = CreateDefaultSnapshot();
    }

    private double AdvanceBeatAccent(double bassRise, double bassLevel, double dt)
    {
        _beatAccentElapsed = Math.Min(BeatAccentIntervalSeconds, _beatAccentElapsed + dt);
        bool strongBass = bassRise >= 0.23 && bassLevel >= 0.40;
        if (strongBass && !_strongBass && _beatAccentElapsed >= BeatAccentIntervalSeconds)
        {
            _beatAccentElapsed = 0;
            _beatAccentStrength = Math.Min(1, 0.48 + 0.90 * bassRise * bassLevel);
        }
        _strongBass = strongBass;

        double attack = _beatAccentElapsed / BeatAccentAttackSeconds;
        double release = (BeatAccentDurationSeconds - _beatAccentElapsed) /
            (BeatAccentDurationSeconds - BeatAccentAttackSeconds);
        double envelope = Math.Clamp(Math.Min(attack, release), 0, 1);
        return _beatAccentStrength * envelope * envelope * (3 - 2 * envelope);
    }

    private void SpawnShockwave(double strength, bool isSecondary) =>
        SpawnIntoRing(_shockwaves, ref _nextShockwaveSlot, strength, isSecondary);

    private static void SpawnIntoRing(KineticShockwave[] ring, ref int nextSlot, double strength, bool isSecondary)
    {
        int slot = nextSlot;
        for (int i = 0; i < ring.Length; i++)
        {
            if (ring[i].Strength <= 0)
            {
                slot = i;
                break;
            }
        }

        ring[slot] = new KineticShockwave(0.001, Math.Clamp(strength, 0, 1), isSecondary);
        nextSlot = (slot + 1) % ring.Length;
    }

    private static void AdvanceRing(KineticShockwave[] ring, double dt, double durationSeconds)
    {
        if (dt <= 0)
        {
            return;
        }

        double step = dt / durationSeconds;
        for (int i = 0; i < ring.Length; i++)
        {
            var wave = ring[i];
            if (wave.Strength <= 0)
            {
                continue;
            }

            double nextProgress = wave.Progress + step;
            ring[i] = nextProgress >= 1.0
                ? default
                : wave with { Progress = nextProgress };
        }
    }

    private static KineticStageSnapshot CreateDefaultSnapshot() => new(
        Energy: 0,
        BassPulse: 0,
        MidSwell: 0,
        SnareSnap: 0,
        TrebleSpark: 0,
        DiscBounce: 0,
        ShellBreath: 0,
        OrbitSpeedMultiplier: BaseOrbitSpeed,
        SpinVelocityDegPerSec: BaseSpinDegPerSec,
        HorizonWavePhase: 0,
        AuroraOpacityGain: 0.42,
        AuroraRadiusFactor: 0,
        WireBloom: 0,
        ProgressEnergy: 0,
        AudioPresent: false,
        ShellPunch: 0,
        BeatAccent: 0);

    private static double Clean(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    private static double Follow(double from, double to, double dt, double timeConstant) =>
        dt <= 0 ? from : from + (to - from) * (1 - Math.Exp(-dt / timeConstant));
}
