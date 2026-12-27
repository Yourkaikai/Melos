using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Components;

/// <summary>
/// Expanded panel visualizer for instrumental tracks, interludes, and outros.
/// Renders the WASAPI spectrum with critically damped springs across two honed optical styles:
/// C1 VelvetFilaments (concentric silk-core acoustic filaments + gliding melodic light pool + pearl rest beads)
/// and C3 FrostedCadence (crisp dual-layer translucent frosted-glass acoustic waves over a quiet reflection horizon).
/// </summary>
public sealed class PanelMelodyStage : FrameworkElement
{
    public const int ChannelCount = 40;
    internal const double FullSpanFraction = 0.86;
    internal const double InterludeSpanFraction = 0.335;
    // Optical centering tokens:
    // - FullOpticalOffsetX (+3.5 DIP) counterbalances the left 16-DIP album contact shadow and the visually heavier left Play-orb dock cluster.
    // - FullCenterYFraction (0.53) lands at the exact visual midpoint between the card top (Y=0) and the bottom control dock's visual center (Y=191).
    internal const double FullOpticalOffsetX = 3.5;
    internal const double FullCenterYFraction = 0.53;
    private const double CueCenterYFraction = .35;

    private readonly double[] _targets = new double[ChannelCount];
    private readonly double[] _levels = new double[ChannelCount];
    private readonly double[] _velocities = new double[ChannelCount];
    private readonly double[] _slowGlow = new double[ChannelCount];
    private readonly double[] _onsets = new double[ChannelCount];
    private readonly double[] _outgoingLevels = new double[ChannelCount];
    private readonly double[] _outgoingSlow = new double[ChannelCount];
    private readonly double[] _outgoingOnsets = new double[ChannelCount];

    private PanelMelodyStyle _activeStyle = PanelMelodyStyle.VelvetFilaments;
    private PanelMelodyStyle _previousStyle = PanelMelodyStyle.VelvetFilaments;
    private double _styleBlend = 1.0;

    private bool _isInterlude;
    private double _interludeBlend;
    internal const double CueDuration = 2.35;
    private double _cueRemaining = double.PositiveInfinity;
    private SolidColorBrush _dotBrush = Brushes.White;
    private readonly MatrixTransform _stagePlacement = new();

    private double _activity;
    private double _responseStrength = 1.0;
    private double _melodicFocus = 0.5;
    private double _melodicEnergy;
    private double _bassPulse;
    private double _breathPhase;
    private double _fallbackPhase;

    // OKLCH album-native optical palette with smooth linear-RGB track-switch crossfade
    private MelodyStagePalette _fromPalette = CreateDefaultPalette();
    private MelodyStagePalette _targetPalette = CreateDefaultPalette();
    private MelodyStagePalette _currentPalette = CreateDefaultPalette();
    private double _paletteBlend = 1.0;
    private bool _hasPalette;
    private bool _highContrast;
    private (Color Text, Color Accent) _systemInks;

    // Reduced-motion idempotency guard (guarantees 0 Hz redraw when static pose is already displayed)
    private bool _hasReducedPose;
    private bool _reducedPosePlaying;
    private bool _reducedPoseInterlude;
    private PanelMelodyStyle _reducedPoseStyle;
    private MelodyStagePalette _reducedPosePalette;
    private bool _reducedPoseHighContrast;

    // C1 VelvetFilaments cached frozen brushes (3-register harmonic silk sheath + razor-fine luminous inner core)
    private LinearGradientBrush? _c1LowSheathBrush;
    private LinearGradientBrush? _c1MidSheathBrush;
    private LinearGradientBrush? _c1HighSheathBrush;
    private LinearGradientBrush? _c1CoreThreadBrush;
    private LinearGradientBrush? _c1PeakThreadBrush;
    private LinearGradientBrush? _c1VeilBrush;
    private RadialGradientBrush? _c1PoolBrush;
    private RadialGradientBrush? _c1BassPoolBrush;
    private SolidColorBrush? _c1NodeBrush;
    private SolidColorBrush? _c1NodePeakBrush;
    private SolidColorBrush? _c1NodeGlintBrush;
    private Pen? _horizonCenteredPen;
    private Pen? _horizonInterludePen;
    private double _cachedHorizonWidth = -1;

    // C3 FrostedCadence cached frozen crisp dual-layer frosted glass brushes & crystal micro-frost mask
    private LinearGradientBrush? _frostedRearFillBrush;
    private Brush? _frostedFrontFillBrush;
    private LinearGradientBrush? _frostedReflectionFillBrush;
    private Pen? _frostedFrontRimPen;
    private Pen? _frostedFrontInnerGlintPen;
    private Pen? _frostedRearRimPen;
    private Pen? _frostedHorizonPen;
    private double _cachedFrostedRimWidth = -1;
    // Precomputed per-channel/station transcendental envelope caches (eliminates 10,000+ Math.Pow/Math.Sin calls/sec at 60Hz).
    private readonly record struct FilamentChannelEnvelope(
        double U,
        double Arch,
        double ArchPow040,
        double ArchPow036,
        double ArchPow090,
        double EndFade);

    private readonly record struct FrostedStationEnvelope(
        double U,
        double Envelope,
        double RestPow078,
        double BassDecayPow135,
        double TipPin);

    private FilamentChannelEnvelope[]? _filamentEnvelopes;
    private FrostedStationEnvelope[]? _frostedEnvelopes;
    private double _cachedDpiScaleX = -1;
    private double _cachedDpiScaleY = -1;

    private static readonly ImageBrush FrostedCrystalGrain = CreateCrispFrostGrain();

    static PanelMelodyStage()
    {
        IsHitTestVisibleProperty.OverrideMetadata(typeof(PanelMelodyStage), new FrameworkPropertyMetadata(false));
        FocusableProperty.OverrideMetadata(typeof(PanelMelodyStage), new FrameworkPropertyMetadata(false));
    }

    public PanelMelodyStage()
    {
        RebuildPaletteBrushes();
    }

    /// <summary>宿主面板关闭时清空交叉引用与缓存的画刷/画笔，确保整棵视觉树可被立即回收。 / Clears cross-element references and cached brushes/pens when the host panel closes.</summary>
    internal void ReleaseResources()
    {
        _c1LowSheathBrush = null;
        _c1MidSheathBrush = null;
        _c1HighSheathBrush = null;
        _c1CoreThreadBrush = null;
        _c1PeakThreadBrush = null;
        _c1VeilBrush = null;
        _c1PoolBrush = null;
        _c1BassPoolBrush = null;
        _c1NodeBrush = null;
        _c1NodePeakBrush = null;
        _c1NodeGlintBrush = null;
        _horizonCenteredPen = null;
        _horizonInterludePen = null;
        _frostedRearFillBrush = null;
        _frostedFrontFillBrush = null;
        _frostedReflectionFillBrush = null;
        _frostedFrontRimPen = null;
        _frostedFrontInnerGlintPen = null;
        _frostedRearRimPen = null;
        _frostedHorizonPen = null;
        _cachedHorizonWidth = -1;
        _cachedFrostedRimWidth = -1;
    }

    public PanelMelodyStyle ActiveStyle => _activeStyle;
    private double OpticalResponse => _hasReducedPose || _highContrast ? 0.0 : _responseStrength;

    /// <summary>是否有仍在进行的弹簧沉降、色彩过渡、交叉切换或间奏位移动画。 / True while motion, settling, or transitions still need frames.</summary>
    public bool HasPendingMotion
    {
        get
        {
            if (_activeStyle == PanelMelodyStyle.Dots) return false;
            if (_styleBlend < 0.999 || _paletteBlend < 0.999) return true;
            double interludeTarget = _isInterlude ? 1.0 : 0.0;
            if (Math.Abs(_interludeBlend - interludeTarget) > 0.004) return true;
            if (_activity > 0.005 || _melodicEnergy > 0.006 || _bassPulse > 0.006) return true;
            for (int i = 0; i < ChannelCount; i++)
            {
                if (_levels[i] > 0.004 || Math.Abs(_velocities[i]) > 0.02 || _slowGlow[i] > 0.012 ||
                    _onsets[i] > 0.006)
                    return true;
            }
            return false;
        }
    }

    protected override AutomationPeer? OnCreateAutomationPeer() => null;

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _cachedDpiScaleX = newDpi.DpiScaleX > 0 ? newDpi.DpiScaleX : 1.0;
        _cachedDpiScaleY = newDpi.DpiScaleY > 0 ? newDpi.DpiScaleY : 1.0;
        InvalidateVisual();
    }

    /// <summary>同步系统高对比度无障碍模式。 / Syncs Windows High Contrast accessibility rendering.</summary>
    public void SetHighContrastMode(bool highContrast)
    {
        var inks = (SystemColors.WindowTextColor, SystemColors.HighlightColor);
        if (_highContrast == highContrast && (!highContrast || _systemInks == inks))
            return;

        _systemInks = inks;
        _highContrast = highContrast;
        _hasReducedPose = false;
        RebuildPaletteBrushes();
        InvalidateVisual();
    }

    /// <summary>同步当前专辑色域的 OKLCH 双极性光学色板，支持切歌时在线性光空间平滑融色。 / Syncs the OKLCH optical palette with optional linear-RGB crossfade.</summary>
    public void ConfigurePalette(in PanelColorFieldPolicy.ColorFieldPalette field, bool animate = false)
    {
        if (_dotBrush.Color != field.LyricSung)
        {
            _dotBrush = CreateFrozenSolid(field.LyricSung);
            if (_activeStyle == PanelMelodyStyle.Dots) InvalidateVisual();
        }
        var resolved = PanelMelodyPolicy.ResolveMelodyPalette(field);
        if (!animate || !_hasPalette || !IsVisible || _highContrast || resolved.IsLightSurface != _currentPalette.IsLightSurface)
        {
            _fromPalette = resolved;
            _targetPalette = resolved;
            _currentPalette = resolved;
            _paletteBlend = 1.0;
            _hasPalette = true;
            _hasReducedPose = false;
            RebuildPaletteBrushes();
            InvalidateVisual();
            return;
        }

        if (resolved == _targetPalette)
            return;

        _fromPalette = _currentPalette;
        _targetPalette = resolved;
        _paletteBlend = 0.0;
        _hasPalette = true;
        _hasReducedPose = false;
        InvalidateVisual();
    }

    /// <summary>切换生效的具体风格（C1/C3），冻结退场层形态以防交叉淡变期间布局扭曲。 / Sets concrete style, freezing outgoing channels during crossfade.</summary>
    public void SetStyle(PanelMelodyStyle concreteStyle, bool animate)
    {
        var resolved = concreteStyle is PanelMelodyStyle.VelvetFilaments or PanelMelodyStyle.FrostedCadence or PanelMelodyStyle.Dots
            ? concreteStyle
            : PanelMelodyStyle.VelvetFilaments;

        if (resolved == _activeStyle)
            return;

        _hasReducedPose = false;
        if (animate && IsVisible && resolved != PanelMelodyStyle.Dots && _activeStyle != PanelMelodyStyle.Dots)
        {
            Array.Copy(_levels, _outgoingLevels, ChannelCount);
            Array.Copy(_slowGlow, _outgoingSlow, ChannelCount);
            Array.Copy(_onsets, _outgoingOnsets, ChannelCount);
            _previousStyle = _activeStyle;
            _activeStyle = resolved;
            _styleBlend = 0.0;
        }
        else
        {
            _previousStyle = resolved;
            _activeStyle = resolved;
            _styleBlend = 1.0;
        }

        InvalidateVisual();
    }

    /// <summary>设置是否处于歌词间奏模式（略微上移并收拢高度以给下方预览歌词留白）。 / Sets whether interlude clearance is active.</summary>
    public void SetInterludeMode(bool isInterlude, bool animate)
    {
        if (_isInterlude == isInterlude && (animate || Math.Abs(_interludeBlend - (isInterlude ? 1.0 : 0.0)) < 0.001))
            return;

        _isInterlude = isInterlude;
        if (_hasPalette) RebuildPaletteBrushes();
        _cueRemaining = double.PositiveInfinity;
        _hasReducedPose = false;
        if (!animate)
            _interludeBlend = isInterlude ? 1.0 : 0.0;
        InvalidateVisual();
    }

    public void SetInterludeTiming(double remainingSeconds)
    {
        if (!_isInterlude || !double.IsFinite(remainingSeconds)) return;
        // The lyric clock drives this once. A long rest needs no render loop.
        double remaining = Math.Clamp(remainingSeconds, 0, CueDuration);
        if (_cueRemaining == remaining && !_hasReducedPose) return;
        _hasReducedPose = false;
        _cueRemaining = remaining;
        InvalidateVisual();
    }

    internal static (double Offset, double Radius, double Opacity) DotPose(
        int index, double remaining, bool reduced)
    {
        double lit = reduced ? 0 : EaseInOutCubic(Math.Clamp((CueDuration - .36 * index - remaining) / .30, 0, 1));
        // Finish folding just before the panel brings the next lyric forward.
        double release = reduced ? 0 : EaseInOutCubic(Math.Clamp((1.20 - .055 * index - remaining) / .39, 0, 1));
        double offset = (index - 1) * 3.4 * (1 - .4 * release);
        return (offset, (.92 + .15 * lit) * (1 - .58 * release),
            reduced ? .76 : (.46 + .52 * lit) * (1 - release));
    }

    // Preserve the beat while drawing the wave back to the same left edge as the lyric.
    // The final 700 ms are reserved for the preview row to move into its singing position.
    internal static (double Width, double Height, double Opacity) InterludePose(double remaining, bool reduced)
    {
        if (reduced) return (1, 1, 1);
        double pickup = EaseInOutCubic((CueDuration - remaining) / .91);
        double settle = EaseInOutCubic((1.44 - remaining) / .74);
        return (1 - .38 * settle, (.86 + .14 * pickup) * (1 - .81 * settle),
            (.82 + .18 * pickup) * (1 - settle));
    }

    internal bool DotsInLyricLine { get; private set; } = true;

    private bool _outro;

    internal void SetDotsInLyricLine(bool inline, bool outro = false)
    {
        if (DotsInLyricLine == inline && _outro == outro) return;
        DotsInLyricLine = inline;
        _outro = outro;
        if (_activeStyle == PanelMelodyStyle.Dots) InvalidateVisual();
    }

    internal static Point DotOrigin(double width, double height, double radius, bool inline, bool preview, bool outro = false)
    {
        // One radius plus one dot pitch places the first dot at the lyric inset.
        // Mirror the pickup around the midpoint when the final line sits above the dots.
        double x = inline ? radius * 4.45 : width / 2;
        double y = preview ? CueCenterYFraction :
            !inline ? FullCenterYFraction : outro ? 1 - CueCenterYFraction : .5;
        return new Point(x, height * y);
    }

    private void DrawDots(DrawingContext dc, double width, double height)
    {
        double radius = Math.Clamp(height * .028, 2.4, 3.2);
        var origin = DotOrigin(width, height, radius, DotsInLyricLine, _isInterlude, _outro);
        Brush ink = _highContrast ? SystemColors.WindowTextBrush : _dotBrush;
        for (int i = 0; i < 3; i++)
        {
            var pose = DotPose(i, _cueRemaining, _hasReducedPose || _highContrast || !_isInterlude);
            if (pose.Opacity < .005) continue;
            double r = radius * pose.Radius;
            dc.PushOpacity(_highContrast ? 1 : pose.Opacity);
            dc.DrawEllipse(ink, null, new Point(origin.X + radius * pose.Offset, origin.Y), r, r);
            dc.Pop();
        }
    }

    /// <summary>推进一帧临界阻尼弹簧、光晕记忆与光学色板过渡。 / Advances critically damped springs, glow memory, and palette transitions.</summary>
    public void UpdateFrame(
        ReadOnlySpan<float> melodyBands,
        bool audioAvailable,
        bool playing,
        double deltaSeconds,
        double motionStrength)
    {
        if (_isInterlude && !playing) return;
        _hasReducedPose = false;
        double dt = double.IsFinite(deltaSeconds) ? Math.Clamp(deltaSeconds, 0.001, 0.065) : 0.016;
        double strength = double.IsFinite(motionStrength) ? Math.Clamp(motionStrength, 0, 1) : 1.0;
        if (_activeStyle == PanelMelodyStyle.Dots) return;
        bool active = playing && strength > 0.01;
        bool hasSpectrum = active && audioAvailable && !melodyBands.IsEmpty;
        bool frosted = _activeStyle == PanelMelodyStyle.FrostedCadence;
        _responseStrength = strength;

        double targetActivity = active ? 1.0 : 0.0;
        double activityRate = targetActivity > _activity ? 5.6 : 4.0;
        _activity += (targetActivity - _activity) * (1.0 - Math.Exp(-dt * activityRate));
        if (_activity < 0.004 && !active) _activity = 0.0;

        if (_styleBlend < 1.0)
            _styleBlend = Math.Min(1.0, _styleBlend + dt / 0.28);

        if (_paletteBlend < 1.0)
        {
            _paletteBlend = Math.Min(1.0, _paletteBlend + dt / 0.28);
            double easeP = EaseInOutCubic(_paletteBlend);
            _currentPalette = LerpPaletteLinear(_fromPalette, _targetPalette, easeP);
            RebuildPaletteBrushes();
        }

        double interludeTarget = _isInterlude ? 1.0 : 0.0;
        _interludeBlend += (interludeTarget - _interludeBlend) * (1.0 - Math.Exp(-dt * 9.0));
        if (Math.Abs(_interludeBlend - interludeTarget) < 0.002) _interludeBlend = interludeTarget;

        double targetFocus = 0.5;
        double targetEnergy = 0.0;
        double targetBass = 0.0;

        if (hasSpectrum)
        {
            PanelMelodyPolicy.MapAcousticField(melodyBands, _activeStyle, _targets, strength);
            targetFocus = PanelMelodyPolicy.ComputeStageFocus(_targets);
            double sum = 0;
            double bassSum = 0;
            const int bassSpan = 9;
            for (int i = 0; i < ChannelCount; i++)
            {
                sum += _targets[i];
                if (i < bassSpan) bassSum += _targets[i];
            }
            targetEnergy = Math.Clamp(sum / ChannelCount * 1.48, 0, 1);
            targetBass = Math.Clamp(bassSum / bassSpan * 1.25, 0, 1);
        }
        else if (active && !audioAvailable)
        {
            // Capture unavailable (e.g. exclusive DAC): whisper-calm slow meditative swell across both styles
            _fallbackPhase = (_fallbackPhase + dt * 0.62) % (Math.PI * 2);
            targetFocus = 0.5 + 0.16 * Math.Sin(_fallbackPhase * 0.7);
            targetEnergy = 0.20 + 0.08 * (0.5 + 0.5 * Math.Sin(_fallbackPhase));
            targetBass = targetEnergy * 0.85;
            for (int i = 0; i < ChannelCount; i++)
            {
                double u = i / (double)(ChannelCount - 1);
                double primary = Math.Exp(-Math.Pow((u - targetFocus) / 0.26, 2));
                double harmonic = 0.32 * Math.Exp(-Math.Pow((u - (1.0 - targetFocus)) / 0.20, 2));
                _targets[i] = Math.Clamp((primary + harmonic) * targetEnergy * 0.92 * strength, 0, 1);
            }
        }
        else
        {
            Array.Clear(_targets);
        }

        _melodicFocus += (targetFocus - _melodicFocus) * (1.0 - Math.Exp(-dt * 4.8));
        double energyRate = targetEnergy > _melodicEnergy ? 8.5 : (active ? 3.2 : 6.0);
        _melodicEnergy += (targetEnergy - _melodicEnergy) * (1.0 - Math.Exp(-dt * energyRate));
        if (!active && _melodicEnergy < 0.005) _melodicEnergy = 0;

        double bassRate = targetBass > _bassPulse ? 11.0 : (active ? 3.8 : 6.5);
        _bassPulse += (targetBass - _bassPulse) * (1.0 - Math.Exp(-dt * bassRate));
        if (!active && _bassPulse < 0.005) _bassPulse = 0;

        // Whisper-subtle living phase drift strictly gated by real acoustic energy (zero fake wiggle in silence/pause)
        if (_melodicEnergy > 0.025 && _activity > 0.05)
            _breathPhase = (_breathPhase + dt * (1.15 + 1.35 * _melodicEnergy)) % (Math.PI * 200);

        double energyShimmer = _melodicEnergy * _activity * (frosted ? 0.016 : 0.022);

        double attack = frosted ? 20.5 + 4.0 * strength : 14.2 + 3.6 * strength;
        if (hasSpectrum)
        {
            double acousticAttack = frosted ? 31.0 : 28.0;
            attack = Lerp(attack, acousticAttack, strength);
        }
        double release = frosted && active ? 8.6 + 1.8 * strength : 7.2 + 1.8 * strength;
        if (hasSpectrum)
            release += strength * 2.1;

        double onsetGain = (frosted ? 3.1 : 3.25) * strength;
        double onsetAttack = 1.0 - Math.Exp(-dt * 50.0);
        double onsetRelease = 1.0 - Math.Exp(-dt * (hasSpectrum ? 11.5 : 20.0));
        double glowAlphaUp = 1.0 - Math.Exp(-dt * 4.4);
        double glowAlphaDown = 1.0 - Math.Exp(-dt * (active ? 1.85 : 5.8));

        // Exact analytic closed-form critically-damped spring (unconditionally stable at ANY dt, zero divergence/overshoot)
        for (int i = 0; i < ChannelCount; i++)
        {
            double u = i / (double)(ChannelCount - 1);
            // Smooth bass-to-treble agility gradient: warm bass breathes deeper, upper harmonics articulate crisper
            double agility = 0.85 + 0.36 * u;

            double waveMod = energyShimmer > 0.001
                ? 1.0 + energyShimmer * Math.Sin(_breathPhase - u * 4.5)
                : 1.0;

            double target = Math.Clamp(_targets[i] * waveMod, 0.0, 1.0) * _activity;
            double diff = target - _levels[i];

            // Detect fresh spectral transients before the spring absorbs the rise.
            double onsetTarget = hasSpectrum
                ? Math.Clamp((diff - 0.015) * onsetGain, 0.0, 1.0)
                : 0.0;
            double onset = _onsets[i];
            onset += (onsetTarget - onset) * (onsetTarget > onset ? onsetAttack : onsetRelease);
            _onsets[i] = onset < 0.003 ? 0.0 : onset;

            double omega = (diff >= 0 ? attack : release) * agility;

            double x0 = _levels[i] - target;
            double v0 = _velocities[i];
            if (diff < 0 && v0 > 0) v0 *= 0.45;

            double exp = Math.Exp(-omega * dt);
            double c2 = v0 + omega * x0;
            double next = target + (x0 + c2 * dt) * exp;
            double nextVel = (v0 - omega * c2 * dt) * exp;

            if (next <= 0.002 && target == 0)
            {
                next = 0;
                nextVel = 0;
            }
            else if (next <= 0.0 || next >= 1.0)
            {
                next = Math.Clamp(next, 0.0, 1.0);
                nextVel = 0;
            }

            _levels[i] = next;
            _velocities[i] = nextVel;

            // Slower internal light memory (accelerated release on pause so CPU loop exits cleanly within ~0.8s)
            double glowAlpha = next > _slowGlow[i] ? glowAlphaUp : glowAlphaDown;
            _slowGlow[i] += (next - _slowGlow[i]) * glowAlpha;
            if (_slowGlow[i] < 0.006 && next == 0) _slowGlow[i] = 0;
        }

        InvalidateVisual();
    }

    /// <summary>立即归零并停在静谧休眠构图，同时同步间奏偏移。 / Immediately settles into the serene resting silhouette and syncs interlude state.</summary>
    public void ResetToRest()
    {
        Array.Clear(_targets);
        Array.Clear(_levels);
        Array.Clear(_velocities);
        Array.Clear(_slowGlow);
        Array.Clear(_onsets);
        _activity = 0;
        _melodicFocus = 0.5;
        _melodicEnergy = 0;
        _bassPulse = 0;
        _styleBlend = 1.0;
        _previousStyle = _activeStyle;
        _interludeBlend = _isInterlude ? 1.0 : 0.0;
        _cueRemaining = double.PositiveInfinity;
        _hasReducedPose = false;
        if (_paletteBlend < 1.0)
        {
            _paletteBlend = 1.0;
            _currentPalette = _targetPalette;
            RebuildPaletteBrushes();
        }
        InvalidateVisual();
    }

    /// <summary>
    /// 减弱动效/高对比度模式下的静谧雕塑静态姿势（幂等守卫，零后台 20Hz 重绘，严格同步间奏上移避让）。
    /// Composed sculptural static pose for reduced-motion / high-contrast modes with idempotency guard (0 Hz idle redraw).
    /// </summary>
    public void SetReducedMotionPose(bool playing, bool isInterlude)
    {
        _isInterlude = isInterlude;
        if (_hasReducedPose &&
            _reducedPosePlaying == playing &&
            _reducedPoseInterlude == isInterlude &&
            _reducedPoseStyle == _activeStyle &&
            _reducedPosePalette == _targetPalette &&
            _reducedPoseHighContrast == _highContrast)
        {
            return;
        }

        _hasReducedPose = true;
        _reducedPosePlaying = playing;
        _reducedPoseInterlude = isInterlude;
        _reducedPoseStyle = _activeStyle;
        _reducedPosePalette = _targetPalette;
        _reducedPoseHighContrast = _highContrast;

        _interludeBlend = isInterlude ? 1.0 : 0.0;
        _styleBlend = 1.0;
        _previousStyle = _activeStyle;
        if (_paletteBlend < 1.0)
        {
            _paletteBlend = 1.0;
            _currentPalette = _targetPalette;
            RebuildPaletteBrushes();
        }

        Array.Clear(_velocities);
        Array.Clear(_onsets);

        if (!playing)
        {
            Array.Clear(_targets);
            Array.Clear(_levels);
            Array.Clear(_slowGlow);
            _activity = 0;
            _melodicFocus = 0.5;
            _melodicEnergy = 0;
            _bassPulse = 0;
            InvalidateVisual();
            return;
        }

        _activity = 0.68;
        _melodicFocus = 0.48;
        _melodicEnergy = 0.36;
        _bassPulse = 0.30;
        for (int i = 0; i < ChannelCount; i++)
        {
            double u = i / (double)(ChannelCount - 1);
            double arch = Math.Exp(-Math.Pow((u - 0.48) / 0.24, 2)) * 0.48 +
                          Math.Exp(-Math.Pow((u - 0.24) / 0.14, 2)) * 0.26 +
                          Math.Exp(-Math.Pow((u - 0.74) / 0.13, 2)) * 0.20;
            double v = Math.Clamp(arch, 0, 1);
            _targets[i] = v;
            _levels[i] = v;
            _slowGlow[i] = v * 0.85;
        }
        InvalidateVisual();
    }

    /// <summary>供高分视觉验收（Nocturne.Preview）使用的确定性静态快照注入。 / Injects a deterministic preview state for high-DPI visual QA.</summary>
    internal void SetStaticPreviewState(
        PanelMelodyStyle style,
        ReadOnlySpan<double> levels,
        double melodicFocus = 0.52,
        double activity = 1.0,
        bool isInterlude = false)
    {
        var resolved = style is PanelMelodyStyle.VelvetFilaments or PanelMelodyStyle.FrostedCadence or PanelMelodyStyle.Dots
            ? style
            : PanelMelodyStyle.VelvetFilaments;
        _activeStyle = resolved;
        _previousStyle = resolved;
        _styleBlend = 1.0;
        _isInterlude = isInterlude;
        _interludeBlend = isInterlude ? 1.0 : 0.0;
        _cueRemaining = double.PositiveInfinity;
        _activity = Math.Clamp(activity, 0, 1);
        _responseStrength = 1.0;
        _melodicFocus = Math.Clamp(melodicFocus, 0.14, 0.86);
        _hasReducedPose = false;
        if (_paletteBlend < 1.0)
        {
            _paletteBlend = 1.0;
            _currentPalette = _targetPalette;
            RebuildPaletteBrushes();
        }
        Array.Clear(_velocities);
        Array.Clear(_onsets);

        double energySum = 0;
        double bassSum = 0;
        const int bassSpan = 9;
        for (int i = 0; i < ChannelCount; i++)
        {
            double v = 0;
            if (levels.Length > 0)
            {
                double pos = (i / (double)(ChannelCount - 1)) * (levels.Length - 1);
                int i0 = Math.Clamp((int)Math.Floor(pos), 0, levels.Length - 1);
                int i1 = Math.Clamp(i0 + 1, 0, levels.Length - 1);
                double f = pos - i0;
                v = Math.Clamp(levels[i0] * (1 - f) + levels[i1] * f, 0, 1) * _activity;
            }
            _levels[i] = v;
            _targets[i] = v;
            _slowGlow[i] = Math.Clamp(v * 0.86 + 0.06 * _activity, 0, 1);
            energySum += v;
            if (i < bassSpan) bassSum += v;
        }
        _melodicEnergy = Math.Clamp(energySum / ChannelCount * 1.48, 0, 1);
        _bassPulse = Math.Clamp(bassSum / bassSpan * 1.25, 0, 1);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 48 || h < 36)
            return;

        if (_activeStyle == PanelMelodyStyle.Dots)
        {
            DrawDots(dc, w, h);
            return;
        }

        if (_cachedDpiScaleX <= 0)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            _cachedDpiScaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            _cachedDpiScaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
        }
        double scaleX = _cachedDpiScaleX;
        double scaleY = _cachedDpiScaleY;
        double spanWidth = Snap(_isInterlude ? Math.Min(144, w * InterludeSpanFraction) : w * FullSpanFraction, scaleX);
        double x = _isInterlude ? 0 :
            Snap(Math.Clamp((w - spanWidth) / 2 + FullOpticalOffsetX, 0, Math.Max(0, w - spanWidth)), scaleX);
        double centerY = Snap(h * (_isInterlude ? CueCenterYFraction : FullCenterYFraction), scaleY);
        var pose = _isInterlude ? InterludePose(_cueRemaining, _hasReducedPose || _highContrast)
                                : (Width: 1d, Height: 1d, Opacity: 1d);
        if (pose.Opacity <= .005) return;
        if (_isInterlude) dc.PushOpacity(pose.Opacity);
        _stagePlacement.Matrix = new Matrix(pose.Width, 0, 0, pose.Height, x, centerY);
        dc.PushTransform(_stagePlacement);
        if (_styleBlend < 0.999 && _previousStyle != _activeStyle)
        {
            double t = EaseInOutCubic(_styleBlend);
            RenderStyle(dc, _previousStyle, spanWidth, h, 1.0 - t, _outgoingLevels, _outgoingSlow, _outgoingOnsets, scaleX);
            RenderStyle(dc, _activeStyle, spanWidth, h, t, _levels, _slowGlow, _onsets, scaleX);
        }
        else
        {
            RenderStyle(dc, _activeStyle, spanWidth, h, 1.0, _levels, _slowGlow, _onsets, scaleX);
        }
        dc.Pop();
        if (_isInterlude) dc.Pop();
    }

    private void RenderStyle(
        DrawingContext dc,
        PanelMelodyStyle style,
        double width,
        double height,
        double layerOpacity,
        double[] levels,
        double[] slowGlow,
        double[] onsets,
        double scaleX)
    {
        if (layerOpacity <= 0.005)
            return;

        double interludeHeight = Math.Min(height * 0.16, 16.0);
        if (style == PanelMelodyStyle.FrostedCadence)
            DrawFrostedSwell(dc, width, height, layerOpacity, levels, slowGlow, onsets);
        else
            DrawVelvetFilaments(dc, width, height, interludeHeight, layerOpacity, levels, slowGlow, onsets, scaleX);
    }

    // =========================================================================
    // C1 — VelvetFilaments (音柱 — Jewel-Grade Optical Polish)
    // Concentric acoustic silk-fiber architecture:
    //   1. Tight, clean gliding melodic diffuse light pool (zero background mud)
    //   2. 3-register harmonic velvet outer sheath (warm bass -> vivid melody -> airy treble)
    //   3. Razor-fine concentric luminous inner silk thread with tapered needle tips
    //   4. Graded centerline pearl beads (serene dew-dots on pause, sparkling spine on attack)
    // =========================================================================
    private void DrawVelvetFilaments(
        DrawingContext dc,
        double width,
        double height,
        double interludeHeight,
        double layerOpacity,
        double[] levels,
        double[] slowGlow,
        double[] onsets,
        double scaleX)
    {
        int count = _isInterlude
            ? Math.Clamp((int)Math.Round(width / 5.6), 14, 24)
            : Math.Clamp((int)Math.Round(width / 7.4), 28, 44);
        double pitch = width / count;
        double response = OpticalResponse;
        double playingHalf = Math.Min(height * Lerp(0.31, 0.36, response), Lerp(43.0, 50.0, response));
        double interludeHalf = interludeHeight * Lerp(.40, .58, response);
        double maxHalf = Lerp(playingHalf, interludeHalf, _interludeBlend);
        double activity = _activity;
        bool light = _currentPalette.IsLightSurface && !_highContrast;

        dc.PushOpacity(layerOpacity);

        // 1. Clean, tightly cradled melodic diffuse light pool (clamped strictly inside [0, width])
        if (!_highContrast && activity > 0.02 && _melodicEnergy > 0.015)
        {
            double focusX = Math.Clamp(width * _melodicFocus, width * 0.20, width * 0.80);
            double maxFocusRx = Math.Min(focusX, width - focusX);
            double focusRx = Math.Min(maxFocusRx, width * Lerp(0.22, 0.30, _melodicEnergy));
            double focusRy = Math.Max(8.5, maxHalf * (0.42 + 0.38 * _melodicEnergy));
            double poolAlpha = Math.Clamp((0.08 + 0.14 * _melodicEnergy) * activity * (light ? 0.46 : 1.0), 0, 0.22);
            if (focusRx > 4 && poolAlpha > 0.008)
            {
                dc.PushOpacity(poolAlpha);
                dc.DrawEllipse(_c1PoolBrush, null, new Point(focusX, 0), focusRx, focusRy);
                dc.Pop();
            }

            if (_bassPulse > 0.10 && _interludeBlend < 0.7)
            {
                double bassX = width * 0.26;
                double bassRx = Math.Min(bassX, width * 0.20);
                double bassRy = Math.Max(7.0, maxHalf * (0.32 + 0.30 * _bassPulse));
                double bassAlpha = Math.Clamp(_bassPulse * 0.10 * activity * (1.0 - _interludeBlend) * (light ? 0.40 : 1.0), 0, 0.11);
                if (bassAlpha > 0.006)
                {
                    dc.PushOpacity(bassAlpha);
                    dc.DrawEllipse(_c1BassPoolBrush, null, new Point(bassX, 0), bassRx, bassRy);
                    dc.Pop();
                }
            }
        }

        // 2. Whisper-fine symmetric horizon hairline
        double horizonAlpha = _highContrast ? 0.35 : (light ? Lerp(0.24, 0.14, activity) : Lerp(0.15, 0.085, activity));
        DrawHorizon(dc, width, 0, horizonAlpha, centered: _interludeBlend < 0.5);

        var lowSheath = _c1LowSheathBrush!;
        var midSheath = _c1MidSheathBrush!;
        var highSheath = _c1HighSheathBrush!;
        var coreThread = _c1CoreThreadBrush!;
        var peakThread = _c1PeakThreadBrush!;
        var veilBrush = _c1VeilBrush!;
        var nodeBrush = _c1NodeBrush!;
        var nodePeakBrush = _c1NodePeakBrush!;
        var nodeGlintBrush = _c1NodeGlintBrush!;

        // Pre-sample levels to compute local melodic crest articulation
        var envelopes = EnsureFilamentEnvelopes(count);
        Span<double> sampled = stackalloc double[count];
        for (int i = 0; i < count; i++)
        {
            sampled[i] = SampleContinuousLight(levels, envelopes[i].U);
        }

        for (int i = 0; i < count; i++)
        {
            ref readonly var env = ref envelopes[i];
            double u = env.U;
            // Generous musical wing freedom so bass hits & treble overtones sing while outer ends taper gracefully
            double edgeWeight = Lerp(0.46 + 0.54 * env.ArchPow040, 0.40 + 0.60 * env.ArchPow036, response);

            double level = sampled[i];
            double slow = SampleContinuous(slowGlow, u);
            double onset = SampleContinuousLight(onsets, u);
            double neighborAvg = 0.5 * (sampled[Math.Max(0, i - 2)] + sampled[Math.Min(count - 1, i + 2)]);
            double localCrest = Math.Clamp((level - neighborAvg) * 1.55, -0.18, 0.38);

            double reachLevel = Math.Clamp(level * Lerp(1.0, 1.24, response) + onset * 0.46 + localCrest * 0.34 * response, 0.0, 1.0);
            double focusDelta = (u - _melodicFocus) / 0.21;
            double focus = Math.Exp(-(focusDelta * focusDelta));

            // Seamless bloom from resting pearl dot out into vibrating acoustic filament
            double restRadius = Lerp(0.72 + 0.58 * env.ArchPow090, 0.68 + 0.32 * env.Arch, _interludeBlend);
            double reach = reachLevel * maxHalf * edgeWeight * (0.86 + 0.26 * focus);
            double top = restRadius + reach * 1.07;
            double bottom = restRadius + reach * 0.85;

            double centerX = Snap((i + 0.5) * pitch, scaleX);
            double endFade = _isInterlude ? env.EndFade * (1 - .32 * u * u) : env.EndFade;

            // Harmonic register sheath width + concentric fine silk thread width
            double sheathWidth = Math.Min(pitch * 0.60, 1.85 + 0.42 * focus * level + 0.70 * reachLevel * response);
            double threadWidth = Math.Clamp(sheathWidth * 0.46, 0.85, 1.28);

            // Layer A — Velvet decay afterglow halo behind ringing strings
            double veil = Math.Max(slow, onset * 0.72);
            if (veil > 0.08 && activity > 0.05 && !_highContrast)
            {
                double veilHalf = restRadius + veil * maxHalf * edgeWeight * 1.15;
                double veilWidth = Math.Min(pitch * 1.38, sheathWidth * 2.25);
                double veilOpacity = Math.Clamp(veil * (light ? 0.12 : 0.19) * (0.55 + 0.45 * focus) * edgeWeight * activity, 0, 0.22);
                if (veilOpacity > 0.008)
                {
                    dc.PushOpacity(veilOpacity * endFade);
                    dc.DrawRoundedRectangle(veilBrush, null,
                        new Rect(centerX - veilWidth * 0.5, -veilHalf * 1.05, veilWidth, veilHalf * 1.94),
                        veilWidth * 0.5, veilWidth * 0.5);
                    dc.Pop();
                }
            }

            // Layer B — Outer velvet sheath with subtle 3-register harmonic tinting (Bass / Melody / Treble)
            if (reach > 0.4 || _highContrast)
            {
                var sheathRect = new Rect(centerX - sheathWidth * 0.5, -top, sheathWidth, top + bottom);
                var registerBrush = u < 0.34 ? lowSheath : u > 0.68 ? highSheath : midSheath;
                double sheathOpacity = _highContrast
                    ? 1.0
                    : Math.Clamp((0.20 + 0.54 * reachLevel + 0.14 * focus * activity) *
                        (0.58 + 0.42 * edgeWeight) * (light ? 0.88 : 0.90), 0, 0.86) * activity;
                if (sheathOpacity > 0.01)
                {
                    dc.PushOpacity(sheathOpacity * endFade);
                    dc.DrawRoundedRectangle(registerBrush, null, sheathRect, sheathWidth * 0.5, sheathWidth * 0.5);
                    dc.Pop();
                }

                // Layer C — Razor-fine concentric luminous inner silk core (extends slightly further for tapered needle tips!)
                if (!_highContrast)
                {
                    double tipExtend = Math.Min(1.6, reach * 0.08);
                    var threadRect = new Rect(centerX - threadWidth * 0.5, -(top + tipExtend), threadWidth, top + bottom + tipExtend * 1.85);
                    double coreAlpha = Math.Clamp((0.38 + 0.56 * reachLevel + 0.18 * onset) *
                        (0.64 + 0.36 * edgeWeight) * (light ? 0.94 : 0.95), 0, 0.96) * activity;
                    dc.PushOpacity(coreAlpha * endFade);
                    dc.DrawRoundedRectangle(coreThread, null, threadRect, threadWidth * 0.5, threadWidth * 0.5);
                    dc.Pop();

                    // Brilliant focal & plucked-onset specular gleam along the silk spine
                    double gleamAlpha = Math.Clamp((focus * 0.86 + onset * 0.72) * activity *
                        Lerp(0.28 + 0.72 * level, 0.18 + 0.82 * reachLevel, response) *
                        (light ? 0.66 : 0.92), 0, 0.95);
                    if (gleamAlpha > 0.015)
                    {
                        dc.PushOpacity(gleamAlpha * endFade);
                        dc.DrawRoundedRectangle(peakThread, null, threadRect, threadWidth * 0.5, threadWidth * 0.5);
                        dc.Pop();
                    }
                }
            }

            // Layer D — Graded centerline pearl beads (jewel dew-dots on pause -> luminous spine nodes while singing)
            if (!_highContrast)
            {
                double beadDiam = restRadius * 2.0;
                double nodeW = Lerp(beadDiam, Math.Min(sheathWidth * 1.04, 2.35), activity);
                double nodeH = Lerp(beadDiam, 1.95 + 1.55 * reachLevel, activity);
                double nodeAlpha = Math.Clamp(
                    Lerp(light ? 0.64 : 0.54, (0.30 + 0.48 * focus + 0.32 * onset) * (0.48 + 0.52 * reachLevel), activity) * endFade,
                    0, 0.94);
                var chosenNode = (focus > 0.50 || onset > 0.22) && activity > 0.12 ? nodePeakBrush : nodeBrush;
                dc.PushOpacity(nodeAlpha);
                dc.DrawRoundedRectangle(chosenNode, null,
                    new Rect(centerX - nodeW * 0.5, -nodeH * 0.5, nodeW, nodeH),
                    nodeW * 0.5, nodeW * 0.5);
                dc.Pop();

                // Tiny crisp inner pearl catchlight dot (dark surfaces, calm & focal beats)
                if (!light && (activity < 0.35 || focus > 0.45 || onset > 0.25))
                {
                    double glintD = Math.Clamp(nodeW * 0.46, 0.80, 1.15);
                    double glintAlpha = Lerp(0.42, 0.76 * Math.Max(focus, onset), activity) * endFade;
                    if (glintAlpha > 0.02)
                    {
                        dc.PushOpacity(glintAlpha);
                        dc.DrawEllipse(nodeGlintBrush, null, new Point(centerX, 0), glintD * 0.5, glintD * 0.5);
                        dc.Pop();
                    }
                }
            }
        }

        dc.Pop();
    }

    // =========================================================================
    // C3 — FrostedCadence (波形 — Crisp Dual-Layer Translucent Frosted Glass Wave)
    // Zero muddy background fog, zero hazy blob stacking:
    //   1. Crisp rear translucent frosted harmonic wave (distinct glass sheet in depth)
    //   2. High-definition front frosted acoustic wave directly sculpted by real audio peaks
    //      with fine unblurred crystal frost shimmer + razor-clean upper optical specular rim
    //   3. Quiet symmetric acoustic horizon hairline + restrained translucent mirror reflection
    // =========================================================================
    private void DrawFrostedSwell(
        DrawingContext dc,
        double width,
        double height,
        double layerOpacity,
        double[] levels,
        double[] slowGlow,
        double[] onsets)
    {
        int stations = _isInterlude ? 26 : 42;
        double response = OpticalResponse;
        bool light = _currentPalette.IsLightSurface && !_highContrast;
        double activity = _activity;

        double playingTravel = Math.Min(height * Lerp(0.30, 0.36, response), Lerp(41.0, 50.0, response));
        double interludeTravel = Math.Min(height * .13, 13.5);
        double travel = Lerp(playingTravel, interludeTravel, _interludeBlend);

        EnsureFrostedRimPens(width);

        dc.PushOpacity(layerOpacity);

        // Build crisp, real-audio-driven control points for Rear Echo Wave, Front Primary Wave, and Soft Horizon Reflection
        Span<Point> rearCrest = stackalloc Point[stations];
        Span<Point> frontCrest = stackalloc Point[stations];
        Span<Point> reflectTrough = stackalloc Point[stations];

        // Pre-sample for local harmonic peak articulation so real musical notes carve sharp readable hills
        var stationEnvelopes = EnsureFrostedEnvelopes(stations);
        Span<double> rawFast = stackalloc double[stations];
        for (int i = 0; i < stations; i++)
        {
            rawFast[i] = SampleContinuousLight(levels, stationEnvelopes[i].U);
        }

        double restCrest = Lerp(2.2, 1.25, _interludeBlend);
        // Settle horizon smoothly below centerY while energized so upper wave + lower reflection sit optically centered;
        // at rest (activity == 0) center the quiet arch around y = 0 so paused C1 <-> C3 crossfades stay vertically locked.
        double baselineY = Lerp(restCrest * 0.48, Lerp(12.0, 2.4, _interludeBlend), activity);
        double reflectionScale = Lerp(0.52, 0.36, _interludeBlend);
        for (int i = 0; i < stations; i++)
        {
            ref readonly var env = ref stationEnvelopes[i];
            double u = env.U;
            double x = u * width;
            double envelope = _isInterlude ? env.Envelope * (1 - .24 * u * u) : env.Envelope;
            double tipPin = env.TipPin;

            double fast = rawFast[i];
            double slow = SampleContinuous(slowGlow, u);
            double onset = SampleContinuousLight(onsets, u);
            double neighbor = 0.5 * (rawFast[Math.Max(0, i - 2)] + rawFast[Math.Min(stations - 1, i + 2)]);
            double localCrest = Math.Clamp((fast - neighbor) * 1.45, -0.16, 0.36);

            // Rear translucent glass sheet lags slightly rightward/leftward & holds harmonic memory + bass swell
            double rearSample = 0.58 * SampleContinuous(slowGlow, Math.Clamp(u - 0.045, 0, 1))
                              + 0.42 * SampleContinuous(slowGlow, Math.Clamp(u + 0.025, 0, 1));
            double rearDrive = Math.Clamp(0.76 * rearSample + 0.24 * slow + 0.14 * _bassPulse * env.BassDecayPow135, 0, 1);

            // Front primary frosted glass wave tracks crisp melodic peaks & transients with zero blurry fog distortion
            double frontDrive = Math.Clamp(fast * 0.92 + (onset * 0.44 + localCrest * 0.36) * response, 0, 1);
            double reflectDrive = Math.Clamp(0.56 * fast + 0.44 * slow + onset * 0.14 * response, 0, 1);

            double restH = restCrest * env.RestPow078 * tipPin;

            double rH = (restH * 0.85 + travel * (0.86 * rearDrive) * envelope) * tipPin;
            double fH = (restH + travel * frontDrive * envelope) * tipPin;
            // Restrained lower reflection keeps optical balance centered around y=0 without crowding interlude lyrics
            double mH = (restH * 0.72 + travel * (reflectionScale * reflectDrive) * envelope) * tipPin;

            rearCrest[i] = new Point(x, baselineY - rH);
            frontCrest[i] = new Point(x, baselineY - fH);
            reflectTrough[i] = new Point(x, baselineY + mH);
        }

        // 1. Rear translucent frosted harmonic glass wave (clearly separated behind front crest, ZERO background fog)
        if (!_highContrast && activity > 0.015)
        {
            var rearGeo = BuildHorizonWaveFill(rearCrest, width, baselineY);
            double rearFillAlpha = Math.Clamp((0.26 + 0.28 * Math.Max(_melodicEnergy, _bassPulse)) * activity * (light ? 0.72 : 0.88), 0, 0.54);
            dc.PushOpacity(rearFillAlpha);
            dc.DrawGeometry(_frostedRearFillBrush, null, rearGeo);
            dc.Pop();

            var rearCurve = BuildSmoothOpenCurve(rearCrest);
            double rearRimAlpha = Math.Clamp((0.28 + 0.30 * _melodicEnergy) * activity * (light ? 0.62 : 0.74), 0, 0.58);
            dc.PushOpacity(rearRimAlpha);
            dc.DrawGeometry(null, _frostedRearRimPen, rearCurve);
            dc.Pop();
        }

        // 2. Crisp quiet translucent reflection below the acoustic horizon (y >= baselineY, softly dissolving downward)
        if (!_highContrast && activity > 0.015)
        {
            var reflGeo = BuildHorizonWaveFill(reflectTrough, width, baselineY);
            double reflAlpha = Math.Clamp((0.24 + 0.30 * _melodicEnergy) * activity * (light ? 0.62 : 0.84), 0, 0.54);
            dc.PushOpacity(reflAlpha);
            dc.DrawGeometry(_frostedReflectionFillBrush, null, reflGeo);
            dc.Pop();
        }

        // 3. Front primary high-definition frosted glass acoustic wave (crisp upper edge -> translucent frosted body)
        // 避免每帧 PushOpacityMask 分配离屏渲染目标：改用主画刷直绘 + 极低不透明度晶粒直铺，零离屏开销。
        // Avoid per-frame PushOpacityMask offscreen render targets: draw primary fill directly plus a low-opacity tiled frost overlay.
        var frontGeo = BuildHorizonWaveFill(frontCrest, width, baselineY);
        double frontFillAlpha = _highContrast
            ? 1.0
            : Lerp(light ? 0.38 : 0.32, light ? 0.78 : 0.86, activity);
        dc.PushOpacity(frontFillAlpha);
        dc.DrawGeometry(_frostedFrontFillBrush, null, frontGeo);
        dc.Pop();
        if (!_highContrast && frontFillAlpha > 0.02)
        {
            dc.PushOpacity(frontFillAlpha * (light ? 0.075 : 0.105));
            dc.DrawGeometry(FrostedCrystalGrain, null, frontGeo);
            dc.Pop();
        }

        // 4. Crisp acoustic horizon glass-edge hairline at baselineY (anchors the wave & mirror reflection cleanly)
        double horizonAlpha = _highContrast ? 0.45 : Lerp(light ? 0.32 : 0.24, light ? 0.26 : 0.22, activity);
        dc.PushOpacity(horizonAlpha);
        dc.DrawLine(_frostedHorizonPen!, new Point(0, baselineY), new Point(width, baselineY));
        dc.Pop();

        // 5. Razor-sharp luminous frosted-glass upper crest rim (gives instant clarity against ANY album color field)
        if (!_highContrast)
        {
            var frontCurve = BuildSmoothOpenCurve(frontCrest);

            // Subtle inner glass lip catchlight right beneath the crisp upper rim
            if (activity > 0.05)
            {
                double innerGlintAlpha = Math.Clamp((0.20 + 0.26 * _melodicEnergy) * activity * (light ? 0.48 : 0.62), 0, 0.46);
                dc.PushOpacity(innerGlintAlpha);
                dc.DrawGeometry(null, _frostedFrontInnerGlintPen, frontCurve);
                dc.Pop();
            }

            double rimAlpha = Lerp(light ? 0.46 : 0.42, light ? 0.86 : 0.94, activity);
            dc.PushOpacity(rimAlpha);
            dc.DrawGeometry(null, _frostedFrontRimPen, frontCurve);
            dc.Pop();
        }

        dc.Pop();
    }

    // =========================================================================
    // Smooth Catmull-Rom -> Cubic Bezier Geometry Builders (for C3 FrostedSwell)
    // =========================================================================
    private static StreamGeometry BuildHorizonWaveFill(ReadOnlySpan<Point> crest, double width, double baselineY)
    {
        var geo = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(0, baselineY), isFilled: true, isClosed: true);
            ctx.LineTo(crest[0], isStroked: false, isSmoothJoin: false);
            AppendCatmullRomForward(ctx, crest, tension: 0.34);
            ctx.LineTo(new Point(width, baselineY), isStroked: false, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildSmoothOpenCurve(ReadOnlySpan<Point> pts)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(pts[0], isFilled: false, isClosed: false);
            AppendCatmullRomForward(ctx, pts, tension: 0.34);
        }
        geo.Freeze();
        return geo;
    }

    private static void AppendCatmullRomForward(StreamGeometryContext ctx, ReadOnlySpan<Point> pts, double tension)
    {
        int n = pts.Length;
        for (int i = 0; i < n - 1; i++)
        {
            Point p0 = pts[Math.Max(0, i - 1)];
            Point p1 = pts[i];
            Point p2 = pts[i + 1];
            Point p3 = pts[Math.Min(n - 1, i + 2)];

            Point c1 = new(p1.X + (p2.X - p0.X) * (tension / 2.0), p1.Y + (p2.Y - p0.Y) * (tension / 2.0));
            Point c2 = new(p2.X - (p3.X - p1.X) * (tension / 2.0), p2.Y - (p3.Y - p1.Y) * (tension / 2.0));
            ctx.BezierTo(c1, c2, p2, isStroked: true, isSmoothJoin: true);
        }
    }

    /// <summary>Ultra-fine crisp crystalline micro-frost overlay tile (drawn directly at low opacity, zero offscreen mask pass).</summary>
    private static ImageBrush CreateCrispFrostGrain()
    {
        const int size = 96;
        byte[] pixels = new byte[size * size * 4];
        var rng = new Random(73);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            // Premultiplied white micro-sparkle (0..155) for delicate frost shimmer when composited directly over frontGeo.
            byte alpha = (byte)rng.Next(0, 156);
            pixels[i] = pixels[i + 1] = pixels[i + 2] = pixels[i + 3] = alpha;
        }

        var image = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, pixels, size * 4);
        image.Freeze();
        var brush = new ImageBrush(image)
        {
            Viewport = new Rect(0, 0, 32, 32),
            ViewportUnits = BrushMappingMode.Absolute,
            TileMode = TileMode.Tile
        };
        brush.Freeze();
        return brush;
    }

    private void DrawHorizon(DrawingContext dc, double width, double y, double opacity, bool centered)
    {
        if (opacity <= 0.005)
            return;

        EnsureHorizonPens(width);
        var pen = centered ? _horizonCenteredPen! : _horizonInterludePen!;
        dc.PushOpacity(opacity);
        dc.DrawLine(pen, new Point(0, y), new Point(width, y));
        dc.Pop();
    }

    private MelodyStagePalette DrawingPalette
    {
        get
        {
            if (_highContrast) return CreateHighContrastPalette();
            if (!_isInterlude) return _currentPalette;
            var ink = _dotBrush.Color;
            return _currentPalette with
            {
                MelodicTone = MixLinear(_currentPalette.MelodicTone, ink, .5),
                PeakTone = MixLinear(_currentPalette.PeakTone, ink, .60),
                SpecularTone = MixLinear(_currentPalette.SpecularTone, ink, .42)
            };
        }
    }

    private void RebuildPaletteBrushes()
    {
        var p = DrawingPalette;
        bool light = p.IsLightSurface && !_highContrast;

        // ---- C1 VelvetFilaments brushes (3 harmonic registers + razor-fine luminous inner silk core) ----
        Color lowTone = MixLinear(p.SecondaryTone, p.BaseTone, 0.35);
        Color highTone = light ? p.PeakTone : MixLinear(p.MelodicTone, p.PeakTone, 0.42);

        _c1LowSheathBrush = CreateVerticalGradient(
            (Alpha(lowTone, 0.00), 0.00),
            (Alpha(lowTone, 0.68), 0.22),
            (Alpha(p.SecondaryTone, 0.94), 0.50),
            (Alpha(lowTone, 0.64), 0.78),
            (Alpha(lowTone, 0.00), 1.00));

        _c1MidSheathBrush = CreateVerticalGradient(
            (Alpha(p.BaseTone, 0.00), 0.00),
            (Alpha(p.BaseTone, 0.72), 0.22),
            (Alpha(p.MelodicTone, 0.96), 0.50),
            (Alpha(p.SecondaryTone, 0.66), 0.78),
            (Alpha(p.SecondaryTone, 0.00), 1.00));

        _c1HighSheathBrush = CreateVerticalGradient(
            (Alpha(p.MelodicTone, 0.00), 0.00),
            (Alpha(highTone, 0.74), 0.22),
            (Alpha(highTone, 0.96), 0.50),
            (Alpha(p.MelodicTone, 0.66), 0.78),
            (Alpha(p.MelodicTone, 0.00), 1.00));

        Color coreMid = light ? MixLinear(p.MelodicTone, p.PeakTone, 0.45) : MixLinear(p.MelodicTone, p.PeakTone, 0.55);
        _c1CoreThreadBrush = CreateVerticalGradient(
            (Alpha(p.MelodicTone, 0.06), 0.00),
            (Alpha(coreMid, 0.88), 0.24),
            (Alpha(light ? p.PeakTone : p.PeakTone, 1.00), 0.50),
            (Alpha(coreMid, 0.82), 0.76),
            (Alpha(p.SecondaryTone, 0.05), 1.00));

        Color peakCenter = light ? p.PeakTone : p.SpecularTone;
        _c1PeakThreadBrush = CreateVerticalGradient(
            (Alpha(p.PeakTone, 0.08), 0.00),
            (Alpha(p.PeakTone, 0.94), 0.26),
            (Alpha(peakCenter, 1.00), 0.50),
            (Alpha(p.PeakTone, 0.84), 0.76),
            (Alpha(p.MelodicTone, 0.06), 1.00));

        _c1VeilBrush = CreateVerticalGradient(
            (Alpha(p.MelodicTone, 0.00), 0.00),
            (Alpha(p.MelodicTone, 0.48), 0.26),
            (Alpha(p.PeakTone, 0.96), 0.50),
            (Alpha(p.SecondaryTone, 0.44), 0.76),
            (Alpha(p.SecondaryTone, 0.00), 1.00));

        _c1PoolBrush = CreateSoftRadialGlow(
            light ? p.MelodicTone : MixLinear(p.MelodicTone, p.PeakTone, 0.40),
            p.SecondaryTone);
        _c1BassPoolBrush = CreateSoftRadialGlow(p.SecondaryTone, p.BaseTone);

        _c1NodeBrush = CreateFrozenSolid(light ? MixLinear(p.MelodicTone, p.PeakTone, 0.42) : MixLinear(p.MelodicTone, p.PeakTone, 0.45));
        _c1NodePeakBrush = CreateFrozenSolid(light ? p.PeakTone : p.SpecularTone);
        _c1NodeGlintBrush = CreateFrozenSolid(p.SpecularTone);

        // ---- C3 FrostedCadence crisp dual-layer glass wave brushes ----
        RebuildFrostedWaveBrushes(p, light);

        _cachedHorizonWidth = -1;
        _cachedFrostedRimWidth = -1;
    }

    private void RebuildFrostedWaveBrushes(in MelodyStagePalette p, bool light)
    {
        if (_highContrast)
        {
            _frostedFrontFillBrush = SystemColors.WindowTextBrush;
            return;
        }

        // Rear translucent frosted harmonic glass sheet: crisp top density tapering cleanly downward to the horizon
        Color rearTop = light
            ? MixLinear(p.SecondaryTone, p.BaseTone, 0.25)
            : MixLinear(p.SecondaryTone, p.MelodicTone, 0.35);
        _frostedRearFillBrush = CreateVerticalGradient(
            (Alpha(rearTop, light ? 0.46 : 0.52), 0.00),
            (Alpha(p.SecondaryTone, light ? 0.26 : 0.30), 0.42),
            (Alpha(p.BaseTone, light ? 0.08 : 0.10), 0.84),
            (Alpha(p.BaseTone, 0.02), 1.00));

        // Front primary frosted acoustic wave: razor-clean luminous upper meniscus -> airy frosted glass interior -> clean base
        Color frontCrest = light
            ? MixLinear(p.PeakTone, p.MelodicTone, 0.40)
            : MixLinear(p.PeakTone, p.SpecularTone, 0.22);
        Color frontMid = light
            ? MixLinear(p.MelodicTone, p.BaseTone, 0.32)
            : p.MelodicTone;
        Color frontBase = MixLinear(p.BaseTone, p.SecondaryTone, 0.45);
        _frostedFrontFillBrush = CreateVerticalGradient(
            (Alpha(frontCrest, light ? 0.62 : 0.68), 0.00),
            (Alpha(frontMid, light ? 0.42 : 0.46), 0.28),
            (Alpha(frontBase, light ? 0.22 : 0.24), 0.68),
            (Alpha(frontBase, light ? 0.06 : 0.07), 1.00));

        // Restrained mirror reflection below y = 0: starts clean at horizon and dissolves softly downward
        Color reflTop = light ? p.MelodicTone : MixLinear(p.MelodicTone, p.SecondaryTone, 0.48);
        _frostedReflectionFillBrush = CreateVerticalGradient(
            (Alpha(reflTop, light ? 0.34 : 0.40), 0.00),
            (Alpha(p.SecondaryTone, light ? 0.16 : 0.20), 0.45),
            (Alpha(p.SecondaryTone, 0.00), 1.00));
    }

    private void EnsureFrostedRimPens(double width)
    {
        if (Math.Abs(width - _cachedFrostedRimWidth) < 0.25 && _frostedFrontRimPen is not null)
            return;

        _cachedFrostedRimWidth = width;
        var p = DrawingPalette;
        bool light = p.IsLightSurface && !_highContrast;

        Color frontRim = light ? p.PeakTone : MixLinear(p.PeakTone, p.SpecularTone, 0.72);
        Color innerGlint = light ? p.SpecularTone : p.PeakTone;
        Color rearRim = light ? p.SecondaryTone : MixLinear(p.SecondaryTone, p.PeakTone, 0.38);

        _frostedFrontRimPen = CreateHorizontalTaperedPen(width, frontRim, thickness: light ? 1.25 : 1.38, centered: true, coreFade: 0.14);
        _frostedFrontInnerGlintPen = CreateHorizontalTaperedPen(width, innerGlint, thickness: 2.8, centered: true, coreFade: 0.18);
        _frostedRearRimPen = CreateHorizontalTaperedPen(width, rearRim, thickness: 0.92, centered: true, coreFade: 0.18);
        _frostedHorizonPen = CreateHorizontalTaperedPen(width, p.HairlineTone, thickness: 0.75, centered: true, coreFade: 0.14);
    }

    private void EnsureHorizonPens(double width)
    {
        if (Math.Abs(width - _cachedHorizonWidth) < 0.25 && _horizonCenteredPen is not null)
            return;

        _cachedHorizonWidth = width;
        var p = DrawingPalette;
        _horizonCenteredPen = CreateHorizontalTaperedPen(width, p.HairlineTone, thickness: 0.75, centered: true);
        _horizonInterludePen = CreateHorizontalTaperedPen(width, p.HairlineTone, thickness: 0.75, centered: false);
    }

    private static Pen CreateHorizontalTaperedPen(double width, Color color, double thickness, bool centered, double coreFade = 0.16)
    {
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(0, 0),
            EndPoint = new Point(Math.Max(1, width), 0)
        };
        if (centered)
        {
            brush.GradientStops.Add(new GradientStop(Alpha(color, 0.0), 0.0));
            brush.GradientStops.Add(new GradientStop(Alpha(color, 0.88), coreFade));
            brush.GradientStops.Add(new GradientStop(color, 0.50));
            brush.GradientStops.Add(new GradientStop(Alpha(color, 0.88), 1.0 - coreFade));
            brush.GradientStops.Add(new GradientStop(Alpha(color, 0.0), 1.0));
        }
        else
        {
            brush.GradientStops.Add(new GradientStop(Alpha(color, 0.45), 0.0));
            brush.GradientStops.Add(new GradientStop(color, 0.14));
            brush.GradientStops.Add(new GradientStop(Alpha(color, 0.65), 0.78));
            brush.GradientStops.Add(new GradientStop(Alpha(color, 0.0), 1.0));
        }
        brush.Freeze();

        var pen = new Pen(brush, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        return pen;
    }

    private static RadialGradientBrush CreateSoftRadialGlow(Color core, Color edge)
    {
        var brush = new RadialGradientBrush();
        brush.GradientStops.Add(new GradientStop(Alpha(core, 0.84), 0.00));
        brush.GradientStops.Add(new GradientStop(Alpha(core, 0.48), 0.34));
        brush.GradientStops.Add(new GradientStop(Alpha(edge, 0.16), 0.66));
        brush.GradientStops.Add(new GradientStop(Alpha(edge, 0.00), 1.00));
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush CreateFrozenSolid(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static double SampleContinuous(double[] buffer, double u)
    {
        double pos = Math.Clamp(u, 0, 1) * (ChannelCount - 1);
        int i0 = (int)Math.Floor(pos);
        int i1 = Math.Min(ChannelCount - 1, i0 + 1);
        double f = pos - i0;
        return buffer[i0] * (1.0 - f) + buffer[i1] * f;
    }

    /// <summary>Gentle spatial sample preserving local harmonic peaks without over-blurring.</summary>
    private static double SampleContinuousLight(double[] buffer, double u)
    {
        const double step = 1.0 / (ChannelCount - 1);
        return SampleContinuous(buffer, u - step) * 0.14 +
               SampleContinuous(buffer, u) * 0.72 +
               SampleContinuous(buffer, u + step) * 0.14;
    }

    private static double Snap(double value, double dpiScale) =>
        Math.Round(value * dpiScale) / dpiScale;

    private static LinearGradientBrush CreateVerticalGradient(params (Color Color, double Offset)[] stops) =>
        CreateGradient(new Point(0.5, 0), new Point(0.5, 1), stops);

    private static LinearGradientBrush CreateGradient(Point start, Point end, params (Color Color, double Offset)[] stops)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = start,
            EndPoint = end
        };
        foreach (var (color, offset) in stops)
            brush.GradientStops.Add(new GradientStop(color, offset));
        brush.Freeze();
        return brush;
    }

    private static MelodyStagePalette CreateDefaultPalette() => new(
        IsLightSurface: false,
        BaseTone: Color.FromRgb(0xDF, 0xD5, 0xC8),
        MelodicTone: Color.FromRgb(0xEB, 0xD3, 0xB4),
        PeakTone: Color.FromRgb(0xFF, 0xF5, 0xE6),
        SecondaryTone: Color.FromRgb(0xC6, 0xB1, 0x97),
        SpecularTone: Color.FromRgb(0xFF, 0xFA, 0xF2),
        HairlineTone: Color.FromRgb(0xCF, 0xC4, 0xB6));

    private static MelodyStagePalette CreateHighContrastPalette()
    {
        Color ink = SystemColors.WindowTextColor;
        Color accent = SystemColors.HighlightColor;
        return new MelodyStagePalette(
            IsLightSurface: false,
            BaseTone: ink,
            MelodicTone: ink,
            PeakTone: accent,
            SecondaryTone: ink,
            SpecularTone: ink,
            HairlineTone: ink);
    }

    private static MelodyStagePalette LerpPaletteLinear(in MelodyStagePalette a, in MelodyStagePalette b, double t) => new(
        IsLightSurface: b.IsLightSurface,
        BaseTone: MixLinear(a.BaseTone, b.BaseTone, t),
        MelodicTone: MixLinear(a.MelodicTone, b.MelodicTone, t),
        PeakTone: MixLinear(a.PeakTone, b.PeakTone, t),
        SecondaryTone: MixLinear(a.SecondaryTone, b.SecondaryTone, t),
        SpecularTone: MixLinear(a.SpecularTone, b.SpecularTone, t),
        HairlineTone: MixLinear(a.HairlineTone, b.HairlineTone, t));

    private FilamentChannelEnvelope[] EnsureFilamentEnvelopes(int count)
    {
        if (_filamentEnvelopes is { Length: var cached } && cached == count)
            return _filamentEnvelopes;

        var table = new FilamentChannelEnvelope[count];
        for (int i = 0; i < count; i++)
        {
            double u = count > 1 ? i / (double)(count - 1) : 0.5;
            double arch = Math.Sin(u * Math.PI);
            double distanceFromEnd = Math.Clamp(Math.Min(u, 1.0 - u) / 0.14, 0, 1);
            double endFade = 0.72 + 0.28 * distanceFromEnd * (2.0 - distanceFromEnd);
            table[i] = new FilamentChannelEnvelope(
                U: u,
                Arch: arch,
                ArchPow040: Math.Pow(arch, 0.40),
                ArchPow036: Math.Pow(arch, 0.36),
                ArchPow090: Math.Pow(arch, 0.90),
                EndFade: endFade);
        }

        _filamentEnvelopes = table;
        return table;
    }

    private FrostedStationEnvelope[] EnsureFrostedEnvelopes(int stations)
    {
        if (_frostedEnvelopes is { Length: var cached } && cached == stations)
            return _frostedEnvelopes;

        var table = new FrostedStationEnvelope[stations];
        for (int i = 0; i < stations; i++)
        {
            double u = i / (double)(stations - 1);
            double arch = Math.Sin(u * Math.PI);
            double endDist = Math.Clamp(Math.Min(u, 1.0 - u) / 0.14, 0.0, 1.0);
            double endSmooth = endDist * endDist * (3.0 - 2.0 * endDist);
            table[i] = new FrostedStationEnvelope(
                U: u,
                Envelope: endSmooth * (0.58 + 0.42 * Math.Pow(arch, 0.36)),
                RestPow078: Math.Pow(arch, 0.78),
                BassDecayPow135: Math.Pow(1.0 - u, 1.35),
                TipPin: (i == 0 || i == stations - 1) ? 0.0 : 1.0);
        }

        _frostedEnvelopes = table;
        return table;
    }

    private static Color MixLinear(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        static byte ToSrgb(double lin)
        {
            lin = Math.Clamp(lin, 0, 1);
            double s = lin <= 0.0031308 ? 12.92 * lin : 1.055 * Math.Pow(lin, 1.0 / 2.4) - 0.055;
            return (byte)Math.Clamp(Math.Round(s * 255.0), 0, 255);
        }
        return Color.FromRgb(
            ToSrgb(OklchColor.SrgbByteToLinear(a.R) + (OklchColor.SrgbByteToLinear(b.R) - OklchColor.SrgbByteToLinear(a.R)) * t),
            ToSrgb(OklchColor.SrgbByteToLinear(a.G) + (OklchColor.SrgbByteToLinear(b.G) - OklchColor.SrgbByteToLinear(a.G)) * t),
            ToSrgb(OklchColor.SrgbByteToLinear(a.B) + (OklchColor.SrgbByteToLinear(b.B) - OklchColor.SrgbByteToLinear(a.B)) * t));
    }

    private static double EaseInOutCubic(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * Math.Clamp(t, 0, 1);

    private static Color Alpha(Color c, double opacity) => Color.FromArgb(
        (byte)Math.Clamp(Math.Round(Math.Clamp(opacity, 0, 1) * 255.0), 0, 255), c.R, c.G, c.B);
}
