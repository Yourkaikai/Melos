namespace AFMediaBar.Classes.Services;

/// <summary>One musical envelope and fallback phase for every light in the capsule.</summary>
public sealed class CapsuleLightPulse
{
    private const double OutlineAttackSeconds = 0.050;
    private const double OutlineDurationSeconds = 0.26;
    private const double OutlineMinimumIntervalSeconds = 0.145;
    private const double OutlineOnsetThreshold = 0.054;
    private const double OutlineMinimumRise = 0.036;

    private readonly MusicLightEnvelope _music = new();
    private double _phase;
    private double _musicBlend;
    private double _attack;
    private double _level = 1;
    private double _rippleTime = double.PositiveInfinity;
    private double _outlineElapsed = OutlineDurationSeconds;
    private double _outlineStart;
    private double _outlinePeak;
    private double _previousOutlineOnset;
    private double _melodyReference = 0.03;
    private double _melodySlowAvg;
    private double _breathPhase;
    private double _melodyBreath;
    private double _rhythmicBreath;

    public double Level { get; private set; } = 1;
    public double OpacityGain => ArtworkAuroraPulsePolicy.PulseMinOpacityFraction +
        (1 - ArtworkAuroraPulsePolicy.PulseMinOpacityFraction) * Level;
    public double Ripple { get; private set; }
    public double BassAccent => _music.BassAccent;
    internal double OutlineBeat { get; private set; }
    internal double MelodySwell { get; private set; }
    internal double InstrumentalBreath { get; private set; }

    public void Advance(double rms, double bass, bool audioAvailable, double seconds)
    {
        double cleanRms = double.IsFinite(rms) ? Math.Clamp(rms, 0, 1) : 0;
        double cleanBass = double.IsFinite(bass) ? Math.Clamp(bass, 0, 1) : 0;
        double mid = Math.Sqrt(Math.Max(0, cleanRms * cleanRms - cleanBass * cleanBass));
        double treble = mid * 0.35;
        Advance(new MusicBandSample(cleanRms, cleanBass, mid, treble), audioAvailable, seconds);
    }

    public void Advance(MusicBandSample sample, bool audioAvailable, double seconds)
    {
        double dt = double.IsFinite(seconds) ? Math.Clamp(seconds, 0, 0.1) : 0;
        if (dt == 0) return;

        double rms = double.IsFinite(sample.Rms) ? Math.Clamp(sample.Rms, 0, 1) : 0;
        double bass = double.IsFinite(sample.Bass) ? Math.Clamp(sample.Bass, 0, 1) : 0;
        double mid = double.IsFinite(sample.Mid) ? Math.Clamp(sample.Mid, 0, 1) : 0;
        double treble = double.IsFinite(sample.Treble) ? Math.Clamp(sample.Treble, 0, 1) : 0;

        _phase = (_phase + dt / (2 * ArtworkAuroraPulsePolicy.PulseDuration.TotalSeconds)) % 1;
        _music.Advance(audioAvailable ? rms : 0, audioAvailable ? bass : 0, dt);
        AdvanceOutlineBeat(_music.BassAccent, audioAvailable ? bass : 0, dt);

        _breathPhase = (_breathPhase + dt / (3.4 - 0.9 * _music.Energy)) % 1;
        bool audible = audioAvailable && rms >= 0.0008;
        double melodySignal = mid + 0.45 * treble;
        double melodyTarget = 0;
        if (audible)
        {
            _melodyReference = Math.Max(0.008, Math.Max(melodySignal, _melodyReference * Math.Exp(-dt / 2.6)));
            double melodyRaw = Math.Clamp(Math.Sqrt(melodySignal / _melodyReference) * 0.78, 0, 1);
            double melodyRise = Math.Max(0, melodyRaw - _melodySlowAvg);
            _melodySlowAvg = Follow(_melodySlowAvg, melodyRaw, dt, 0.55);
            double organicWave = (0.5 - 0.5 * Math.Cos(Math.Tau * _breathPhase)) * Math.Clamp(_music.Energy * 1.8, 0, 1);
            melodyTarget = Math.Clamp(0.30 * _music.Energy + 0.52 * melodyRaw + 0.48 * melodyRise + 0.14 * organicWave, 0, 1);
        }
        else
        {
            _melodyReference = Math.Max(0.008, _melodyReference * Math.Exp(-dt / 2.6));
            _melodySlowAvg = Follow(_melodySlowAvg, 0, dt, 0.55);
        }

        _melodyBreath = Follow(_melodyBreath, melodyTarget, dt, melodyTarget > _melodyBreath ? 0.14 : 0.34);
        MelodySwell = _melodyBreath;

        // Sustained instruments breathe smoothly with melodic contour. A bass attack lifts
        // the rhythmic layer from its current level, so closely spaced hits overlap cleanly.
        double strength = 1 - Math.Exp(-bass / 0.14);
        double accent = audioAvailable ? Math.Max(_music.BassAccent, OutlineBeat) * (0.22 + 0.78 * strength) : 0;
        _rhythmicBreath = Follow(_rhythmicBreath, accent, dt, accent > _rhythmicBreath ? 0.065 : 0.22);

        if (audioAvailable)
        {
            InstrumentalBreath = Math.Clamp(0.66 * _melodyBreath + 0.78 * _rhythmicBreath, 0, 1);
        }
        else
        {
            double fallbackTarget = 0.16 + 0.34 * (0.5 - 0.5 * Math.Cos(Math.Tau * _breathPhase));
            InstrumentalBreath = Follow(InstrumentalBreath, fallbackTarget, dt, 0.25);
        }

        _attack = Follow(_attack, _music.Pulse, dt, 0.045);
        double present = audioAvailable && _music.Energy > 0.02 ? 1 : 0;
        _musicBlend = Follow(_musicBlend, present, dt, present > _musicBlend ? 0.18 : 0.8);
        double breath = 0.5 + 0.5 * Math.Cos(2 * Math.PI * _phase);
        // Bass onsets supply the lift; energy keeps sustained passages luminous.
        double musical = Math.Clamp(0.12 + 0.38 * _music.Energy + 0.5 * _attack, 0, 1);
        double target = breath + (musical - breath) * _musicBlend;
        _level = Follow(_level, target, dt, target > _level ? 0.035 : 0.20);
        _rippleTime += dt;
        Ripple = _rippleTime < ArtworkAuroraPulsePolicy.RippleDuration.TotalSeconds
            ? Math.Sin(Math.PI * _rippleTime / ArtworkAuroraPulsePolicy.RippleDuration.TotalSeconds) : 0;
        Level = Math.Clamp(Math.Max(_level, Ripple), 0, 1);
    }

    public void TriggerRipple() => _rippleTime = 0;

    internal void Release(double seconds)
    {
        double dt = double.IsFinite(seconds) ? Math.Clamp(seconds, 0, 0.1) : 0;
        if (dt == 0) return;
        AdvanceOutlineMotion(0, dt);
        _rhythmicBreath = Follow(_rhythmicBreath, 0, dt, 0.12);
        _melodyBreath = Follow(_melodyBreath, 0, dt, 0.12);
        MelodySwell = _melodyBreath;
        InstrumentalBreath = Follow(InstrumentalBreath, 0, dt, 0.12);
    }

    internal void ReleaseOutlineBeat(double seconds) => Release(seconds);

    private void AdvanceOutlineBeat(double onset, double bass, double seconds)
    {
        double rise = onset - _previousOutlineOnset;
        _previousOutlineOnset = onset;
        double bassWeight = 0.45 + 0.55 * (1 - Math.Exp(-bass / 0.12));
        double strength = Math.Min(1, 1.12 * Math.Sqrt(onset) * bassWeight);
        // A sustained bass line can leave a residual accent. A new rise above it can still be a beat.
        if (onset >= OutlineOnsetThreshold && rise >= OutlineMinimumRise && _outlineElapsed >= OutlineMinimumIntervalSeconds)
        {
            // Preserve the visible release if a second hit lands before it has fully settled.
            _outlineElapsed = 0;
            _outlineStart = OutlineBeat;
            _outlinePeak = Math.Max(_outlineStart, strength);
        }
        AdvanceOutlineMotion(strength, seconds);
    }

    private void AdvanceOutlineMotion(double strength, double seconds)
    {
        if (_outlineElapsed >= OutlineDurationSeconds)
            return;

        if (_outlineElapsed < OutlineAttackSeconds)
            _outlinePeak = Math.Max(_outlinePeak, strength);
        _outlineElapsed = Math.Min(OutlineDurationSeconds, _outlineElapsed + seconds);
        if (_outlineElapsed < OutlineAttackSeconds)
        {
            double attack = EaseUnit(_outlineElapsed / OutlineAttackSeconds);
            OutlineBeat = _outlineStart + (_outlinePeak - _outlineStart) * attack;
        }
        else
        {
            double release = EaseUnit((_outlineElapsed - OutlineAttackSeconds) / (OutlineDurationSeconds - OutlineAttackSeconds));
            OutlineBeat = _outlinePeak * (1 - release);
        }
    }

    public void Reset()
    {
        _music.Reset();
        _phase = _musicBlend = _attack = Ripple = 0;
        _level = Level = 1;
        _rippleTime = double.PositiveInfinity;
        _outlineElapsed = OutlineDurationSeconds;
        _outlineStart = _outlinePeak = _previousOutlineOnset = OutlineBeat = MelodySwell = InstrumentalBreath = 0;
        _melodyReference = 0.03;
        _melodySlowAvg = _breathPhase = _melodyBreath = _rhythmicBreath = 0;
    }

    private static double EaseUnit(double value) => value * value * (3 - 2 * value);

    private static double Follow(double from, double to, double dt, double time) =>
        from + (to - from) * (1 - Math.Exp(-dt / time));
}
