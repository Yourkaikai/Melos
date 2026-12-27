using System.Diagnostics;
using AFMediaBar.Classes.Settings;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    private double _listeningSeconds;
    private double _companionEase;
    private long _lastContact;

    internal static double CompanionDepth(double seconds)
    {
        static double Smooth(double t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }
        return 0.20 * Smooth((seconds - 30) / 30) + 0.80 * Smooth((seconds - 60) / 540);
    }

    private void RespondToContact(Point point)
    {
        _listeningSeconds = 0;
        if (!CanPresentCapsuleLight || !CurrentMotion.UseDecorativeEffects || IsVolumeWaterActive) return;
        long now = Stopwatch.GetTimestamp();
        if (_lastContact != 0 && Stopwatch.GetElapsedTime(_lastContact, now).TotalSeconds < 0.38) return;
        _lastContact = now;
        var tint = CapsuleRimGlow.AccentColor;
        if (tint.A == 0) tint = CapsuleRimGlow.IsDarkTheme ? Colors.White : Colors.Black;
        var color = Color.FromRgb(tint.R, tint.G, tint.B);
        bool vertical = CapsuleRimGlow.ActualHeight > CapsuleRimGlow.ActualWidth;
        double length = Math.Max(CapsuleRimGlow.ActualHeight, CapsuleRimGlow.ActualWidth);
        double thickness = Math.Min(CapsuleRimGlow.ActualHeight, CapsuleRimGlow.ActualWidth);
        if (length < 1 || thickness < 1) return;
        double cross = Math.Max(24, thickness * 1.25);
        void Scatter(System.Windows.Shapes.Path line, double radius, double peak, double delay, double release)
        {
            var brush = new RadialGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute, Center = point, GradientOrigin = point,
                RadiusX = vertical ? cross : Math.Min(radius, length * 0.72),
                RadiusY = vertical ? Math.Min(radius, length * 0.72) : cross,
                GradientStops = new GradientStopCollection
                {
                    new(color, 0), new(Color.FromArgb(136, color.R, color.G, color.B), 0.42),
                    new(Color.FromArgb(0, color.R, color.G, color.B), 1)
                }
            };
            brush.Freeze();
            line.Stroke = brush;
            var pulse = DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop });
            pulse.KeyFrames.Add(new LinearDoubleKeyFrame(line.Opacity, TimeSpan.Zero));
            pulse.KeyFrames.Add(new SplineDoubleKeyFrame(peak, TimeSpan.FromMilliseconds(delay), new KeySpline(.2, .65, .32, 1)));
            pulse.KeyFrames.Add(new SplineDoubleKeyFrame(0, TimeSpan.FromMilliseconds(release), new KeySpline(.25, 0, .25, 1)));
            pulse.Freeze();
            line.BeginAnimation(OpacityProperty, pulse, HandoffBehavior.SnapshotAndReplace);
        }
        Scatter(ContactRim, 74, .72, 105, 479);
        Scatter(ContactVeil, 112, .27, 180, 554);
        Scatter(ContactMist, 150, .105, 318, 878);
    }

    private readonly CapsuleLightPulse _capsuleLightPulse = new();
    private readonly KineticStageEnvelope _kineticStage = new();
    private bool _auroraPulsing;
    private long _capsuleLightLastFrame;
    private long _capsuleLightLastSample;
    private bool _capsuleLightAudioAvailable;
    private double _capsuleLightRms, _capsuleLightBass;
    private MusicBandSample _capsuleLightBands;
    private MusicBandSample _kineticBands;
    private readonly float[] _kineticWaveBands = new float[12];
    private bool _kineticAudioAvailable;
    private long _kineticLastSample;
    private readonly CapsuleColorTransitions _innerPalette = new();
    private readonly SolidColorBrush _beatTint = new();
    private double _rimTailLight;
    private double _capsuleLightEntrance;
    private double CapsuleLightGain => _capsuleLightEntrance * _capsuleLightEntrance * (3 - 2 * _capsuleLightEntrance);

    // Sampling is supplied by the host's existing audio timer, even with the spectrum hidden.
    internal bool NeedsMusicLightSamples => _auroraPulsing && BelievedPlaying;
    internal bool IsKineticStageActive =>
        SettingsManager.Current.TaskbarExperience.CapsuleMotionMode == CapsuleMotionMode.KineticStage;
    internal bool NeedsKineticStageSamples => NeedsMusicLightSamples && IsKineticStageActive;

    internal void ApplyMusicLightSample(bool available, double rms, double bass)
    {
        double cleanRms = double.IsFinite(rms) ? Math.Clamp(rms, 0, 1) : 0;
        double cleanBass = double.IsFinite(bass) ? Math.Clamp(bass, 0, 1) : 0;
        double mid = Math.Sqrt(Math.Max(0, cleanRms * cleanRms - cleanBass * cleanBass));
        ApplyMusicLightBandSample(available, new MusicBandSample(cleanRms, cleanBass, mid, mid * 0.35));
    }

    internal void ApplyMusicLightBandSample(bool available, MusicBandSample bands)
    {
        if (!NeedsMusicLightSamples) return;
        _capsuleLightAudioAvailable = available;
        _capsuleLightBands = bands;
        _capsuleLightRms = bands.Rms;
        _capsuleLightBass = bands.Bass;
        _capsuleLightLastSample = Stopwatch.GetTimestamp();
    }

    internal void ApplyKineticStageSample(bool available, MusicBandSample bands, ReadOnlySpan<float> waveBands)
    {
        if (!NeedsMusicLightSamples) return;
        _kineticAudioAvailable = available;
        _kineticBands = bands;
        int count = Math.Min(waveBands.Length, _kineticWaveBands.Length);
        waveBands[..count].CopyTo(_kineticWaveBands);
        if (count < _kineticWaveBands.Length)
            Array.Clear(_kineticWaveBands, count, _kineticWaveBands.Length - count);
        _kineticLastSample = Stopwatch.GetTimestamp();
    }

    private bool CanPresentCapsuleLight => _currentMode == WindowMode.Taskbar && _isConnected &&
        IsLoaded && IsVisible && !SystemParameters.HighContrast &&
        SurfaceExperience.CapsuleRimLightEnabled &&
        ArtworkAuroraPulsePolicy.ShouldPulse(true, CurrentMotion.UseContinuousMotion, IsAdvancePruned);

    private bool ShouldRunCapsuleLight => CanPresentCapsuleLight && BelievedPlaying;

    private void UpdateArtworkAuroraAppearance(bool isPlaying, bool isHovered, double targetGlow, bool immediate)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => UpdateArtworkAuroraAppearance(isPlaying, isHovered, targetGlow, immediate));
            return;
        }
        if (_currentMode != WindowMode.Taskbar || !_isConnected)
        {
            StopArtworkAuroraPulseForUnload();
            return;
        }
        if (!SurfaceExperience.CapsuleRimLightEnabled)
        {
            StopCapsuleMusicLight(animate: false);
            UpdateCapsuleVisualTheme();
            ArtworkAuroraGlow.BeginAnimation(OpacityProperty, null);
            ArtworkAuroraGlow.Opacity = 0;
            return;
        }
        UpdateCapsuleVisualTheme();
        bool transitions = !immediate && CurrentMotion.UseTransitions && !IsAdvancePruned && IsVisible;
        GlassControlMotion.Animate(ArtworkAuroraGlow, OpacityProperty, targetGlow,
            TimeSpan.FromMilliseconds(isHovered ? 318 : 240), transitions);
        if (ShouldRunCapsuleLight)
        {
            if (!_auroraPulsing)
            {
                CapsuleRimGlow.KineticMix = 0;
                CapsuleRimGlow.IsKineticStage = IsKineticStageActive;
                _capsuleLightEntrance = 0;
                _capsuleLightLastFrame = Stopwatch.GetTimestamp();
                _auroraPulsing = true;
                SyncCapsuleContinuousRenderSubscription();
            }
            NotifyAudioPresentationChanged();
        }
        else
        {
            StopCapsuleMusicLight(animate: CanPresentCapsuleLight);
        }
    }

    /// <summary>
    /// 按硬件性能档位帧率上限解析胶囊流光重绘帧率上限，避免 144–240 Hz 显示器每个 VSync 都重建矢量几何。
    /// Resolves the capsule music-light redraw cap from the active tier budget so 144–240 Hz displays do not rebuild comet geometry every VSync.
    /// </summary>
    internal static int ResolveCapsuleMusicLightCapHz(int maxAnimationFrameRateHz) =>
        Math.Clamp(maxAnimationFrameRateHz, 20, 60);

    /// <summary>
    /// 按档位语义进一步收紧常驻胶囊流光的连续重绘上限（省电档 30 Hz、均衡档 45 Hz、高配档 60 Hz），
    /// 在保证 64 DIP/s 环绕光视觉顺滑的同时把省电档位连续重绘负载直接减半。
    /// Applies a tier-aware continuous redraw cap (30 Hz Efficiency, 45 Hz Balanced, 60 Hz High) for the persistent taskbar capsule.
    /// </summary>
    internal static int ResolveCapsuleMusicLightCapHz(HardwarePerformanceTier tier, int maxAnimationFrameRateHz)
    {
        int tierCap = tier switch
        {
            HardwarePerformanceTier.Minimal => 20,
            HardwarePerformanceTier.Efficiency => 30,
            HardwarePerformanceTier.Balanced => 45,
            _ => 60
        };
        return Math.Min(tierCap, ResolveCapsuleMusicLightCapHz(maxAnimationFrameRateHz));
    }

    private void AdvanceCapsuleMusicLight(double rms, double bass, bool available, double seconds)
    {
        bool kinetic = CapsuleRimGlow.IsKineticStage;
        bool playing = BelievedPlaying;
        bool release = !playing || kinetic != IsKineticStageActive;
        _capsuleLightEntrance = Math.Clamp(_capsuleLightEntrance + (release ? -seconds / 0.21 : seconds / 0.45), 0, 1);
        double blend = CapsuleLightGain;
        seconds = Math.Min(seconds, 0.1);
        if (release && _capsuleLightEntrance == 0)
        {
            if (!playing)
            {
                StopCapsuleMusicLight(animate: false);
                return;
            }

            // Hand the renderer to the other mode only when its beat and secondary glint are at rest.
            ResetKineticStageLayers();
            _kineticStage.Reset();
            kinetic = IsKineticStageActive;
            CapsuleRimGlow.IsKineticStage = kinetic;
            release = false;
        }
        long now = Stopwatch.GetTimestamp();
        bool hasFreshKineticBands = _kineticLastSample != 0 &&
            (now - _kineticLastSample) / (double)Stopwatch.Frequency < 0.25;
        bool hasFreshMusicBands = _capsuleLightLastSample != 0 &&
            (now - _capsuleLightLastSample) / (double)Stopwatch.Frequency < 0.25;

        MusicBandSample sample;
        if (kinetic && hasFreshKineticBands &&
            Math.Abs(_kineticBands.Rms - rms) < 1e-6 &&
            Math.Abs(_kineticBands.Bass - bass) < 1e-6)
        {
            sample = _kineticBands;
        }
        else if (hasFreshMusicBands &&
            Math.Abs(_capsuleLightBands.Rms - rms) < 1e-6 &&
            Math.Abs(_capsuleLightBands.Bass - bass) < 1e-6)
        {
            sample = _capsuleLightBands;
        }
        else
        {
            double cleanRms = double.IsFinite(rms) ? Math.Clamp(rms, 0, 1) : 0;
            double cleanBass = double.IsFinite(bass) ? Math.Clamp(bass, 0, 1) : 0;
            double mid = Math.Sqrt(Math.Max(0, cleanRms * cleanRms - cleanBass * cleanBass));
            sample = new MusicBandSample(cleanRms, cleanBass, mid, mid * 0.35);
        }

        if (release)
            _capsuleLightPulse.Release(seconds);
        else
            _capsuleLightPulse.Advance(sample, available, seconds);

        var experience = SettingsManager.Current.TaskbarExperience;
        bool quiet = !kinetic && !experience.RhythmModeEnabled;
        if (!quiet || IsMouseOver || IsVolumeWaterActive) _listeningSeconds = 0;
        else if (playing) _listeningSeconds = Math.Min(600, _listeningSeconds + seconds);
        double depth = CompanionDepth(_listeningSeconds);
        _companionEase += (depth - _companionEase) * (1 - Math.Exp(-seconds / (depth > _companionEase ? 1.35 : .32)));
        CapsuleRimGlow.CompanionDepth = _companionEase;
        CapsuleRimGlow.Rhythmic = !quiet;
        double intensity = kinetic ? experience.CapsuleMotionIntensityPercent / 100d : 1;
        double musicGain = quiet ? .32 : .84;
        double beat = IsVolumeWaterActive ? 0 : _capsuleLightPulse.OutlineBeat * blend * musicGain;
        // The near tail catches the light a few frames after the head. Both use
        // the existing audio clock, including during pause and mode release.
        _rimTailLight += (beat - _rimTailLight) * (1 - Math.Exp(-seconds / 0.085));
        if (IsVolumeWaterActive || (beat == 0 && _rimTailLight < 0.002)) _rimTailLight = 0;

        double instrumentalBreath = 0;
        if (!IsVolumeWaterActive)
        {
            if (kinetic)
            {
                double kineticGain = Math.Clamp(0.65 + 0.45 * intensity, 0.65, 1.25);
                instrumentalBreath = Math.Clamp(_capsuleLightPulse.InstrumentalBreath * kineticGain, 0, 1) * blend;
            }
            else if (experience.RhythmModeEnabled)
            {
                instrumentalBreath = _capsuleLightPulse.InstrumentalBreath * blend;
            }
            else
            {
                instrumentalBreath = _capsuleLightPulse.MelodySwell * 0.58 * blend;
            }
        }

        bool flowWasVisible = CapsuleRimGlow.VocalFlow > 0;
        CapsuleRimGlow.SetPhraseLight(CapsuleHasVocalLine, playing ? seconds : 0, beat, tailLight: _rimTailLight,
            instrumentalBreath: instrumentalBreath * (1 - .28 * _companionEase), isActive: playing && !release);
        double flow = CapsuleRimGlow.VocalFlow;
        double vocalGain = blend * flow;
        if (flowWasVisible != (flow > 0)) UpdateCapsuleThemePlayback();

        if (kinetic)
        {
            bool kineticAvailable = hasFreshKineticBands ? _kineticAudioAvailable : available;
            MusicBandSample bands = hasFreshKineticBands
                ? _kineticBands
                : new MusicBandSample(rms, bass, rms * 0.55, rms * 0.25);
            if (!release && !hasFreshKineticBands)
            {
                if (!kineticAvailable || rms < 0.0008)
                {
                    Array.Clear(_kineticWaveBands);
                }
                else
                {
                    float synth = (float)Math.Clamp(Math.Sqrt(Math.Max(0, rms)) * 1.4, 0, 1);
                    float synthBass = (float)Math.Clamp(Math.Sqrt(Math.Max(0, bass)) * 1.6, 0, 1);
                    for (int i = 0; i < _kineticWaveBands.Length; i++)
                        _kineticWaveBands[i] = i < 4 ? synthBass : synth * (1f - i * 0.04f);
                }
            }

            if (!release) _kineticStage.Advance(bands, kineticAvailable, seconds, intensity);
            var snap = _kineticStage.Current;

            CapsuleRimGlow.KineticMix = blend;
            CapsuleRimGlow.AdvanceOrbit(
                playing ? seconds : 0,
                Math.Clamp(0.2 + 0.8 * snap.Energy + 0.5 * snap.BassPulse, 0, 1),
                snap.OrbitSpeedMultiplier,
                snap.TrebleSpark);

            if (flow > 0)
            {
                CapsuleKineticStageLayer.Visibility = Visibility.Visible;
                CapsuleKineticStageLayer.UpdateFrame(snap, _kineticStage.Shockwaves, _kineticWaveBands, release ? 0 : seconds, vocalGain, intensity);
            }
            else if (CapsuleKineticStageLayer.Visibility == Visibility.Visible)
            {
                CapsuleKineticStageLayer.Reset();
                CapsuleKineticStageLayer.Visibility = Visibility.Collapsed;
            }

            double beatOpacity = (0.18 + 0.12 * intensity) * (_isDarkAppearance ? 1.0 : 0.65);
            double nextBeatOpacity = snap.BeatAccent * vocalGain * beatOpacity;
            if (Math.Abs(CapsuleBeatAccent.Opacity - nextBeatOpacity) >= 0.002)
                CapsuleBeatAccent.Opacity = nextBeatOpacity;

            double discScale = 1.0 + 0.026 * snap.DiscBounce * vocalGain;
            if (Math.Abs(DiscBeatScale.ScaleX - discScale) >= 0.0005)
                DiscBeatScale.ScaleX = DiscBeatScale.ScaleY = discScale;

            UpdateDiscReflection(blend);
            UpdateProgressReflection(TaskbarRestProgress, vocalGain, progressEnergy: snap.ProgressEnergy * intensity);
            if (_isTaskbarHoverVisible)
                UpdateProgressReflection(TaskbarHoverProgress, vocalGain, progressEnergy: snap.ProgressEnergy * intensity);

            if (ResolveProgressGlowBrush() is Brush railGlow && !railGlow.IsFrozen && !SystemParameters.HighContrast)
            {
                double baseGlow = CapsuleGlowPolicy.ResolveProgressRailGlowOpacity(
                    BelievedPlaying, InteractionSurface.IsMouseOver || IsKeyboardFocusWithin, _isDarkAppearance);
                if (!railGlow.HasAnimatedProperties)
                {
                    double nextRailOpacity = Math.Clamp(baseGlow * (1.0 + 0.85 * snap.BassPulse * intensity * vocalGain), 0, 0.62);
                    if (Math.Abs(railGlow.Opacity - nextRailOpacity) >= 0.002)
                        railGlow.Opacity = nextRailOpacity;
                }
            }

            double gain = 1.0 + (snap.AuroraOpacityGain - 1.0) * vocalGain;
            if (Math.Abs(CapsuleGlowBreathHost.Opacity - gain) >= 0.002)
                CapsuleGlowBreathHost.Opacity = gain;
            double radius = _baseAuroraRadius +
                ArtworkAuroraPulsePolicy.PulseRadiusDeltaDip * (1.0 + 3.4 * intensity) * snap.AuroraRadiusFactor +
                _baseAuroraRadius * (ArtworkAuroraPulsePolicy.RippleScale - 1) * _capsuleLightPulse.Ripple;
            radius = _baseAuroraRadius + (radius - _baseAuroraRadius) * vocalGain;
            if (Math.Abs(ArtworkAuroraBrush.RadiusX - radius) >= 0.04)
                ArtworkAuroraBrush.RadiusX = ArtworkAuroraBrush.RadiusY = radius;
            return;
        }

        CapsuleRimGlow.AdvanceOrbit(playing ? seconds : 0,
            Math.Clamp(0.35 * _capsuleLightPulse.Level + 0.65 * _capsuleLightPulse.MelodySwell, 0, 1));
        UpdateDiscReflection(blend);
        UpdateProgressReflection(TaskbarRestProgress, blend);
        if (_isTaskbarHoverVisible)
            UpdateProgressReflection(TaskbarHoverProgress, blend);
        double quietGain = 1.0 + (_capsuleLightPulse.OpacityGain - 1.0) * vocalGain;
        // This slow envelope belongs to the record. The edge point follows the outline beat above.
        if (Math.Abs(CapsuleGlowBreathHost.Opacity - quietGain) >= 0.002)
            CapsuleGlowBreathHost.Opacity = quietGain;
        double quietRadius = _baseAuroraRadius + ArtworkAuroraPulsePolicy.PulseRadiusDeltaDip * _capsuleLightPulse.Level +
            _baseAuroraRadius * (ArtworkAuroraPulsePolicy.RippleScale - 1) * _capsuleLightPulse.Ripple;
        quietRadius = _baseAuroraRadius + (quietRadius - _baseAuroraRadius) * vocalGain;
        if (Math.Abs(ArtworkAuroraBrush.RadiusX - quietRadius) >= 0.04)
            ArtworkAuroraBrush.RadiusX = ArtworkAuroraBrush.RadiusY = quietRadius;
    }

    private void SetCapsuleInnerPalette(Color light, (Color Primary, Color Secondary, Color Core, Color Scrim) stage, bool animate)
    {
        animate &= IsLoaded && IsVisible;
        var ambient = CapsuleGlowPolicy.ResolveGradientStops(light, _isDarkAppearance);
        _innerPalette.Set(AmbientGlowGradStart, ambient.Start, animate);
        _innerPalette.Set(AmbientGlowGradBloom, ambient.Bloom, animate);
        _innerPalette.Set(AmbientGlowGradMid, ambient.Mid, animate);
        _innerPalette.Set(AmbientGlowGradEnd, ambient.End, animate);
        var aurora = CapsuleGlowPolicy.ResolveAuroraGradientStops(light, _isDarkAppearance);
        _innerPalette.Set(AuroraGlowGradCore, aurora.Core, animate);
        _innerPalette.Set(AuroraGlowGradInner, aurora.Core, animate);
        _innerPalette.Set(AuroraGlowGradBloom, aurora.Bloom, animate);
        _innerPalette.Set(AuroraGlowGradEdge, aurora.Edge, animate);
        _innerPalette.Set(AuroraGlowGradFade, aurora.Fade, animate);
        CapsuleKineticStageLayer.SetPalette(stage.Primary, stage.Secondary, stage.Core, stage.Scrim, _isDarkAppearance, animate);
        _innerPalette.Set(_beatTint, stage.Primary, animate);
        _innerPalette.Set(CapsuleBeatAccentStop0, Color.FromArgb(0xFF, stage.Primary.R, stage.Primary.G, stage.Primary.B), animate);
        _innerPalette.Set(CapsuleBeatAccentStop1, Color.FromArgb(0x60, stage.Primary.R, stage.Primary.G, stage.Primary.B), animate);
        _innerPalette.Set(CapsuleBeatAccentStop2, Color.FromArgb(0x00, stage.Primary.R, stage.Primary.G, stage.Primary.B), animate);
    }

    private void StopCapsuleInnerPaletteTransition()
    {
        _innerPalette.FinishAll();
        _capsuleSurfaceColors.FinishAll();
        CapsuleKineticStageLayer.FinishPaletteTransition();
    }

    private void ResetKineticStageLayers()
    {
        if (CapsuleRimGlow.IsKineticStage)
            CapsuleRimGlow.IsKineticStage = false;
        if (CapsuleKineticStageLayer.Visibility != Visibility.Collapsed)
        {
            CapsuleKineticStageLayer.Reset();
            CapsuleKineticStageLayer.Visibility = Visibility.Collapsed;
            CapsuleBeatAccent.Opacity = 0;
        }
        DiscBeatScale.ScaleX = DiscBeatScale.ScaleY = 1;

        if (ResolveProgressGlowBrush() is Brush railGlow && !railGlow.IsFrozen && !railGlow.HasAnimatedProperties)
        {
            double targetRailGlow = SystemParameters.HighContrast || !CurrentMotion.UseDecorativeEffects
                ? 0.0
                : CapsuleGlowPolicy.ResolveProgressRailGlowOpacity(
                    BelievedPlaying, InteractionSurface.IsMouseOver || IsKeyboardFocusWithin, _isDarkAppearance);
            railGlow.Opacity = targetRailGlow;
        }
    }

    private Border? _cachedRestProgressReflection;
    private Border? _cachedHoverProgressReflection;
    private Brush? _cachedRestProgressGlowBrush;

    private Brush? ResolveProgressGlowBrush()
    {
        if (_cachedRestProgressGlowBrush is { } cached && ReferenceEquals(Resources["TaskbarRestProgressGlowBrush"], cached))
            return cached;
        _cachedRestProgressGlowBrush = Resources["TaskbarRestProgressGlowBrush"] as Brush;
        return _cachedRestProgressGlowBrush;
    }

    private Border? ResolveProgressReflection(ProgressBar? rail)
    {
        if (rail is null) return null;
        if (ReferenceEquals(rail, TaskbarRestProgress))
            return _cachedRestProgressReflection ??= rail.Template?.FindName("ProgressReflection", rail) as Border;
        if (ReferenceEquals(rail, TaskbarHoverProgress))
            return _cachedHoverProgressReflection ??= rail.Template?.FindName("ProgressReflection", rail) as Border;
        return rail.Template?.FindName("ProgressReflection", rail) as Border;
    }

    private void UpdateProgressReflection(ProgressBar rail, double entrance, bool fadeOut = false, double? progressEnergy = null)
    {
        if (ResolveProgressReflection(rail) is not Border reflection) return;
        double gain = 0;
        if (entrance > 0 && CapsuleRimGlow.VocalFlow > 0 && rail.IsVisible && rail.Value > rail.Minimum && reflection.ActualWidth > 0)
        {
            Point tip = reflection.TranslatePoint(new Point(reflection.ActualWidth, reflection.ActualHeight / 2), CapsuleRimGlow);
            double rimGain = CapsuleRimGlow.ProgressReflectionGain(tip);
            double reactiveFloor = progressEnergy is { } energy ? Math.Clamp(0.16 + 0.62 * energy, 0, 1) : 0;
            gain = Math.Max(rimGain, reactiveFloor) * entrance * (_isDarkAppearance ? 0.90 : 0.42);
        }
        if (Math.Abs(reflection.Opacity - gain) < 0.001 && !reflection.HasAnimatedProperties) return;
        if (fadeOut && !reflection.HasAnimatedProperties && reflection.Opacity > 0)
        {
            var fade = new DoubleAnimation(reflection.Opacity, 0, TimeSpan.FromMilliseconds(180))
            {
                FillBehavior = FillBehavior.Stop
            };
            DisplayRefreshRatePolicy.ApplyDesiredFrameRate(fade);
            reflection.Opacity = 0;
            reflection.BeginAnimation(OpacityProperty, fade);
            return;
        }
        if (fadeOut && reflection.HasAnimatedProperties) return;
        if (reflection.HasAnimatedProperties) reflection.BeginAnimation(OpacityProperty, null);
        reflection.Opacity = gain;
    }

    private void UpdateArtworkAuroraPulse()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(UpdateArtworkAuroraPulse); return; }
        bool playing = BelievedPlaying;
        bool hovered = InteractionSurface.IsMouseOver;
        UpdateArtworkAuroraAppearance(playing, hovered,
            CapsuleGlowPolicy.ResolveGlowOpacity(_isConnected, playing, hovered, _isDarkAppearance), immediate: false);
    }

    internal void TriggerArtworkAuroraRipple()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(TriggerArtworkAuroraRipple); return; }
        // The track transition lifts both lights without resetting their musical envelope.
        if (NeedsMusicLightSamples)
        {
            _capsuleLightPulse.TriggerRipple();
            if (IsKineticStageActive)
                _kineticStage.TriggerTrackBurst();
        }
    }

    private void StopCapsuleMusicLight(bool animate)
    {
        if (animate && _auroraPulsing)
        {
            NotifyAudioPresentationChanged();
            return; // Finish the visible frame through the shared release.
        }
        _capsuleLightEntrance = 0;
        if (!_isConnected || !SurfaceExperience.CapsuleRimLightEnabled)
        {
            _companionEase = _listeningSeconds = 0;
            CapsuleRimGlow.CompanionDepth = 0;
        }
        _auroraPulsing = false;
        SyncCapsuleContinuousRenderSubscription();
        NotifyAudioPresentationChanged();
        _capsuleLightLastFrame = _capsuleLightLastSample = _kineticLastSample = 0;
        _capsuleLightAudioAvailable = _kineticAudioAvailable = false;
        _capsuleLightRms = _capsuleLightBass = 0;
        _capsuleLightBands = default;
        _kineticBands = default;
        Array.Clear(_kineticWaveBands);
        _capsuleLightPulse.Reset();
        _rimTailLight = 0;
        _kineticStage.Reset();
        // Reduced motion, hidden and unloaded surfaces settle on the full contour.
        // A visible pause only removes the beat and retains the light at its last position.
        if (!_isConnected)
            CapsuleRimGlow.ResetToResting(resetOrbitPhase: true);
        else
            CapsuleRimGlow.SetPhraseLight(false, 0, 0, immediate: !CanPresentCapsuleLight, isActive: false);
        ResetKineticStageLayers();
        RestDiscReflection(false);
        UpdateProgressReflection(TaskbarRestProgress, 0);
        UpdateProgressReflection(TaskbarHoverProgress, 0);
        CapsuleGlowBreathHost.Opacity = 1;
        ArtworkAuroraBrush.RadiusX = ArtworkAuroraBrush.RadiusY = _baseAuroraRadius;
    }

    private void StopArtworkAuroraPulseForUnload()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(StopArtworkAuroraPulseForUnload); return; }
        StopCapsuleMusicLight(animate: false);
        CapsuleGradFlow.Configure(PlayerVisualTheme.Default, null, capsule: true);
        ArtworkAuroraGlow.BeginAnimation(OpacityProperty, null);
        ArtworkAuroraGlow.Opacity = 0;
    }
}
