using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarFullPanelWindow
{
    private readonly float[] _colorFieldSpectrumBuffer = new float[SpectrumComponentSettings.MaximumBandCount];
    private bool _musicLightSubscribed;
    private long _musicLightLastFrame;
    private long _musicLightNextFrame;
    private double _colorFieldPhase;
    private double _sampledAudioEnergy;
    private double _smoothedAudioEnergy;
    private double _smoothedSpeed;
    private double _trackSwellImpulse;
    private double _smoothedTrackSwell;
    private double _cardContourCurrentOpacity = 0.55;
    private RadialGradientBrush? _colorOrb1Brush;
    private RadialGradientBrush? _colorOrbSilkBrush;
    private ScaleTransform? _colorOrbSilkScale;
    private FrameworkElement? _cardTopSheenHost;
    private RadialGradientBrush? _cardTopSheenBrush;

    private void EnsureOrbDynamicHelpers()
    {
        _colorOrb1Brush ??= ColorOrb1?.Fill as RadialGradientBrush;
        _colorOrbSilkBrush ??= ColorOrbSilk?.Fill as RadialGradientBrush;

        if (_colorOrbSilkScale is null && ColorOrbSilk?.RenderTransform is TransformGroup silkGroup)
        {
            _colorOrbSilkScale = new ScaleTransform(1, 1);
            silkGroup.Children.Insert(0, _colorOrbSilkScale);
        }

        if (_cardTopSheenHost is null && PanelBackgroundLayer is not null)
        {
            foreach (var child in PanelBackgroundLayer.Children)
            {
                if (child is System.Windows.Controls.Border border &&
                    border.Background is RadialGradientBrush sheenBrush &&
                    sheenBrush.GradientStops.Contains(CardTopSheenStop))
                {
                    _cardTopSheenHost = border;
                    _cardTopSheenBrush = sheenBrush;
                    break;
                }
            }
        }
    }

    private void CaptureOpacityControlForMusicLight()
    {
        static double ReleaseOpacity(UIElement? element, double fallback)
        {
            if (element is null) return fallback;
            double live = element.Opacity;
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = live;
            return live;
        }

        _colorOrb1BaseOpacity = ReleaseOpacity(ColorOrb1, _colorOrb1BaseOpacity);
        _colorOrb2BaseOpacity = ReleaseOpacity(ColorOrb2, _colorOrb2BaseOpacity);
        _colorOrb3BaseOpacity = ReleaseOpacity(ColorOrb3, _colorOrb3BaseOpacity);
        _colorOrbSilkBaseOpacity = ReleaseOpacity(ColorOrbSilk, _colorOrbSilkBaseOpacity);
        _cardContourCurrentOpacity = ReleaseOpacity(CardContourGlow, _cardContourCurrentOpacity);
    }

    private void TriggerColorFieldTrackSwell()
    {
        if (_surfaceDisposed || _isClosing || !IsVisible ||
            PanelPreferences.VisualTheme != PlayerVisualTheme.Default ||
            !ResolvePanelMotion().UseContinuousMotion || PanelMotionStrength <= 0 ||
            SystemParameters.HighContrast)
        {
            return;
        }

        _trackSwellImpulse = 1.0;
        if (_musicLightSubscribed) return;

        EnsureOrbDynamicHelpers();
        CaptureOpacityControlForMusicLight();
        _musicLightSubscribed = true;
        _musicLightLastFrame = _musicLightNextFrame = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += MusicLight_Frame;
    }

    private void ArrangeAlbumLights(double sleeve, double width, double height)
    {
        EnsureOrbDynamicHelpers();
        static void Place(FrameworkElement light, double x, double y, double w, double h)
        {
            System.Windows.Controls.Canvas.SetLeft(light, x);
            System.Windows.Controls.Canvas.SetTop(light, y);
            light.Width = w;
            light.Height = h;
        }

        bool album = PanelPreferences.VisualTheme == PlayerVisualTheme.Default;
        ColorOrb2Shear.AngleX = album ? -16 : 0;
        ColorOrb3Shear.AngleX = album ? 14 : 0;
        if (ColorOrbSilkRotate is not null)
            ColorOrbSilkRotate.Angle = album ? -18 : -14;
        PositionAlbumAccents(width, height, animate: false);
        if (!album)
        {
            // The material previews and shaders use the full card as their reference surface.
            Place(ColorOrb1, 284, -191, 566, 374);
            Place(ColorOrb2, 68, 52, 492, 337);
            Place(ColorOrb3, 423, 58, 428, 318);
            Place(ColorOrbSilk, 237, -62, 510, 160);
            return;
        }

        void PlaceInLyricArea(FrameworkElement light, double cx, double cy, double w, double h) =>
            Place(light, sleeve + (cx - w / 2) * width, (cy - h / 2) * height, w * width, h * height);

        // Sculpted overlapping light clouds sized inside the reading stage so orbital counter-flow
        // and subtle warm/cool color-temperature shifts remain clearly perceptible while staying soft.
        PlaceInLyricArea(ColorOrb1, 0.84, 0.08, 0.82, 1.04);
        PlaceInLyricArea(ColorOrb2, 0.56, 0.34, 0.94, 1.08);
        PlaceInLyricArea(ColorOrb3, 0.34, 0.78, 0.98, 1.02);
        PlaceInLyricArea(ColorOrbSilk, 0.50, 0.24, 1.12, 0.56);
    }

    private void PositionAlbumAccents(double width, double height, bool animate)
    {
        bool album = PanelPreferences.VisualTheme == PlayerVisualTheme.Default;
        void Move(TranslateTransform anchor, Point? sampled)
        {
            var center = album && sampled.HasValue ? sampled.Value : new Point(0.5, 0.5);
            // Bias the wash toward the cover's composition while keeping its luminous core inside the stage.
            var duration = TimeSpan.FromMilliseconds(780);
            GlassControlMotion.Animate(anchor, TranslateTransform.XProperty, (center.X - 0.5) * width * 0.26, duration, animate);
            GlassControlMotion.Animate(anchor, TranslateTransform.YProperty, (center.Y - 0.5) * height * 0.22, duration, animate);
        }
        Move(ColorOrb2Anchor, _activeColorField.AccentCenter);
        Move(ColorOrb3Anchor, _activeColorField.ReflectionCenter);
    }

    private void UpdateMusicLightSubscription()
    {
        var motion = ResolvePanelMotion();
        bool activeSurface = !_surfaceDisposed && !_isClosing && IsVisible &&
                             PanelPreferences.VisualTheme == PlayerVisualTheme.Default;
        bool playing = _snapshot.IsConnected && (_toggleLatched ? _latchedPlaying : _snapshot.IsPlaying);
        bool wanted = activeSurface && motion.UseContinuousMotion && PanelMotionStrength > 0 &&
                      !SystemParameters.HighContrast &&
                      (playing || _musicLightSubscribed || _trackSwellImpulse > 0 || _smoothedTrackSwell > 0);

        if (wanted == _musicLightSubscribed) return;
        if (!wanted)
        {
            StopMusicLight();
            return;
        }

        EnsureOrbDynamicHelpers();
        CaptureOpacityControlForMusicLight();
        _musicLightSubscribed = true;
        _musicLightLastFrame = _musicLightNextFrame = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += MusicLight_Frame;
    }

    private void MusicLight_Frame(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        if (now < _musicLightNextFrame) return;

        var preferences = PanelPreferences;
        if (_surfaceDisposed || !IsVisible || preferences.VisualTheme != PlayerVisualTheme.Default ||
            !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast || (RenderCapability.Tier >> 16) <= 0)
        {
            StopMusicLight();
            return;
        }

        long frameInterval = Stopwatch.Frequency / 30;
        _musicLightNextFrame = Math.Max(_musicLightNextFrame + frameInterval, now + frameInterval / 4);
        double dt = Math.Clamp((now - _musicLightLastFrame) / (double)Stopwatch.Frequency, 0, 0.08);
        _musicLightLastFrame = now;

        bool playing = _snapshot.IsConnected && (_toggleLatched ? _latchedPlaying : _snapshot.IsPlaying);
        double previousSpeed = _smoothedSpeed;
        _smoothedSpeed = Math.Clamp(_smoothedSpeed + (playing ? 2.5 : -2.8) * dt, 0, 1);

        if (_trackSwellImpulse > 0)
        {
            _trackSwellImpulse *= Math.Exp(-dt * 4.2);
            if (_trackSwellImpulse < 0.006) _trackSwellImpulse = 0;
        }
        double swellRate = _trackSwellImpulse > _smoothedTrackSwell ? 10.0 : 3.6;
        _smoothedTrackSwell += (_trackSwellImpulse - _smoothedTrackSwell) * Math.Min(1.0, dt * swellRate);
        if (_trackSwellImpulse == 0 && _smoothedTrackSwell < 0.006)
            _smoothedTrackSwell = 0;

        static double TrackOpacity(double current, double target, double alpha)
        {
            double next = current + (target - current) * alpha;
            return Math.Abs(target - next) < 0.002 ? target : next;
        }
        double opLerp = 1.0 - Math.Exp(-dt * 4.6);
        _colorOrb1BaseOpacity = TrackOpacity(_colorOrb1BaseOpacity, _targetOrb1BaseOpacity, opLerp);
        _colorOrb2BaseOpacity = TrackOpacity(_colorOrb2BaseOpacity, _targetOrb2BaseOpacity, opLerp);
        _colorOrb3BaseOpacity = TrackOpacity(_colorOrb3BaseOpacity, _targetOrb3BaseOpacity, opLerp);
        _colorOrbSilkBaseOpacity = TrackOpacity(_colorOrbSilkBaseOpacity, _targetOrbSilkBaseOpacity, opLerp);
        _cardContourCurrentOpacity = TrackOpacity(_cardContourCurrentOpacity, _cardContourBaseOpacity, opLerp);

        _sampledAudioEnergy = 0;
        if (playing && _audioMonitor.GetSpectrum(_colorFieldSpectrumBuffer, _colorFieldSpectrumBuffer.Length))
        {
            // Let the low bands gently change the shape of the broad washes.
            int bands = Math.Min(10, _colorFieldSpectrumBuffer.Length);
            double sum = 0;
            for (int i = 0; i < bands; i++)
                sum += _colorFieldSpectrumBuffer[i] * (1.0 - i * 0.06);
            _sampledAudioEnergy = Math.Clamp(sum / Math.Max(1, bands * 0.65), 0, 1);
        }

        double rate = _sampledAudioEnergy > _smoothedAudioEnergy ? 4.2 : 2.1;
        _smoothedAudioEnergy += (_sampledAudioEnergy - _smoothedAudioEnergy) * Math.Min(1.0, dt * rate);
        double shapedEnergy = Math.Pow(Math.Clamp(_smoothedAudioEnergy, 0, 1), 0.85);

        double strength = preferences.MotionIntensityPercent / 100.0;
        if (preferences.UseFocusPalette) strength *= 0.55;
        double tempo = 0.72 + 0.48 * strength + 0.28 * shapedEnergy * strength + 0.55 * _smoothedTrackSwell * strength;
        double motionCarry = Math.Max((previousSpeed + _smoothedSpeed) / 2.0, _smoothedTrackSwell * 0.55);
        _colorFieldPhase += dt * motionCarry * tempo;

        ApplyColorFieldOrbTransforms(_colorFieldPhase, shapedEnergy, strength, _smoothedSpeed);

        bool opacitiesSettled =
            _colorOrb1BaseOpacity == _targetOrb1BaseOpacity &&
            _colorOrb2BaseOpacity == _targetOrb2BaseOpacity &&
            _colorOrb3BaseOpacity == _targetOrb3BaseOpacity &&
            _colorOrbSilkBaseOpacity == _targetOrbSilkBaseOpacity &&
            _cardContourCurrentOpacity == _cardContourBaseOpacity;
        if (!playing && _smoothedSpeed == 0 && _trackSwellImpulse == 0 && _smoothedTrackSwell == 0 && opacitiesSettled)
        {
            CompositionTarget.Rendering -= MusicLight_Frame;
            _musicLightSubscribed = false;
            _smoothedAudioEnergy = 0;
        }
    }

    private void ApplyColorFieldOrbTransforms(double t, double energy, double strength, double activity)
    {
        if (ColorOrb1Shift is null || ColorOrb2Shift is null || ColorOrb3Shift is null) return;
        EnsureOrbDynamicHelpers();

        double width = MediaControlsSection.Width;
        double height = HeroDeck.Height;
        // Incommensurate fluid frequencies (~5.3s - 8.2s cycles) weave luminous blooms and the
        // counter-flowing deep shadow pocket across the reading field with zero jump at t = 0.
        double primary = Math.Sin(t * 0.92) * strength;
        double primaryQuad = (1 - Math.Cos(t * 0.92)) * strength;
        double counter = (Math.Sin(t * 0.76 + 1.05) - Math.Sin(1.05)) * strength;
        double counterQuad = (Math.Cos(t * 0.76 + 1.05) - Math.Cos(1.05)) * strength;
        double cross = Math.Sin(t * 1.18) * strength;
        double drift = Math.Sin(t * 0.61) * strength;
        double shimmer = (Math.Sin(t * 1.04 + 0.40) - Math.Sin(0.40)) * strength;
        double bass = energy * activity * strength;
        double swell = _smoothedTrackSwell * strength;

        // Secondary harmonic color-temperature glow weaving along an orthogonal diagonal.
        ColorOrb1Shift.X = width * (-0.26 * counter - 0.09 * primary);
        ColorOrb1Shift.Y = height * (0.24 * cross + 0.12 * primaryQuad);
        ColorOrb1Scale.ScaleX = 1 + 0.20 * cross + 0.08 * bass + 0.04 * swell;
        ColorOrb1Scale.ScaleY = 1 + 0.16 * drift + 0.06 * bass + 0.04 * swell;
        if (_colorOrb1Brush is not null)
            _colorOrb1Brush.GradientOrigin = new Point(0.5 + 0.14 * primary - 0.08 * drift, 0.5 - 0.11 * counter + 0.07 * cross);
        ColorOrb1.Opacity = Math.Clamp(_colorOrb1BaseOpacity * (1 + 0.16 * shimmer + 0.08 * bass + 0.07 * swell), 0, 1);

        // Primary luminous album bloom sweeping figure-eight across the lyric stage.
        ColorOrb2Shift.X = width * (-0.30 * primary + 0.08 * cross);
        ColorOrb2Shift.Y = height * (0.16 * primaryQuad - 0.14 * cross);
        ColorOrb2Scale.ScaleX = 1 + 0.24 * drift + 0.11 * bass + 0.07 * swell;
        ColorOrb2Scale.ScaleY = 1 - 0.18 * drift + 0.09 * bass + 0.06 * swell;
        ColorOrb2Shear.AngleX = -16 + 24 * primary + 10 * cross;
        ColorOrb2Brush.GradientOrigin = new Point(0.5 + 0.16 * cross + 0.12 * primary, 0.5 + 0.15 * primary - 0.07 * primaryQuad);
        ColorOrb2.Opacity = Math.Clamp(_colorOrb2BaseOpacity * (1 + 0.14 * cross + 0.10 * bass + 0.08 * swell), 0, 1);

        // Counter-flowing deep shadow pocket moving opposite the primary bloom for tidal light-and-dark depth.
        ColorOrb3Shift.X = width * (0.28 * primary - 0.14 * counter);
        ColorOrb3Shift.Y = height * (-0.22 * primaryQuad + 0.16 * counterQuad);
        ColorOrb3Scale.ScaleX = 1 - 0.20 * drift;
        ColorOrb3Scale.ScaleY = 1 + 0.22 * drift - 0.06 * bass;
        ColorOrb3Shear.AngleX = 14 - 20 * counter + 8 * cross;
        ColorOrb3Brush.GradientOrigin = new Point(0.5 - 0.14 * primary + 0.09 * counter, 0.5 + 0.13 * counterQuad);
        ColorOrb3.Opacity = Math.Clamp(_colorOrb3BaseOpacity * (1 - 0.10 * cross + 0.08 * drift), 0, 1);

        // Slender diagonal silk veil sweeping slowly across the field with axial scale breathing.
        ColorOrbSilkShift.X = width * (-0.24 * primary + 0.20 * counter);
        ColorOrbSilkShift.Y = height * (0.18 * primaryQuad + 0.14 * cross);
        if (_colorOrbSilkScale is not null)
        {
            _colorOrbSilkScale.ScaleX = 1 + 0.11 * drift + 0.06 * bass + 0.08 * swell;
            _colorOrbSilkScale.ScaleY = 1 - 0.08 * cross + 0.05 * bass + 0.05 * swell;
        }
        ColorOrbSilkRotate.Angle = -18 + 16 * primary + 9 * counter;
        if (_colorOrbSilkBrush is not null)
            _colorOrbSilkBrush.GradientOrigin = new Point(0.5 + 0.14 * primary, 0.5 - 0.10 * cross);
        ColorOrbSilk.Opacity = Math.Clamp(_colorOrbSilkBaseOpacity * (1 + 0.18 * shimmer - 0.10 * drift + 0.12 * bass + 0.10 * swell), 0, 1);

        // Upper-right specular sheen & outer album halo breathe gently in phase with the internal clouds.
        if (_cardTopSheenBrush is not null && _cardTopSheenHost is not null)
        {
            var sheenFocus = new Point(0.90 + 0.07 * primary - 0.04 * counter, -0.20);
            _cardTopSheenBrush.Center = sheenFocus;
            _cardTopSheenBrush.GradientOrigin = sheenFocus;
            _cardTopSheenHost.Opacity = Math.Clamp(1.0 - 0.08 * primaryQuad + 0.08 * shimmer + 0.06 * bass + 0.07 * swell, 0.72, 1.0);
        }
        if (CardContourGlow is not null)
        {
            CardContourGlow.Opacity = Math.Clamp(_cardContourCurrentOpacity * (1.0 + 0.11 * drift * activity + 0.12 * bass + 0.14 * swell), 0, 1);
        }

        if (StandbySleeveVisual is not null && ArtworkPlaceholder?.Visibility == Visibility.Visible)
            StandbySleeveVisual.SheenAngle = (t * 28.0 * strength) % 360.0;
    }

    private void StopMusicLight()
    {
        if (_musicLightSubscribed) CompositionTarget.Rendering -= MusicLight_Frame;
        _musicLightSubscribed = false;
        Array.Clear(_colorFieldSpectrumBuffer);
        _musicLightLastFrame = _musicLightNextFrame = 0;
        _colorFieldPhase = _sampledAudioEnergy = _smoothedAudioEnergy = _smoothedSpeed = 0;
        _trackSwellImpulse = _smoothedTrackSwell = 0;
        _colorOrb1BaseOpacity = _targetOrb1BaseOpacity;
        _colorOrb2BaseOpacity = _targetOrb2BaseOpacity;
        _colorOrb3BaseOpacity = _targetOrb3BaseOpacity;
        _colorOrbSilkBaseOpacity = _targetOrbSilkBaseOpacity;
        _cardContourCurrentOpacity = _cardContourBaseOpacity;
        ColorOrb1?.BeginAnimation(UIElement.OpacityProperty, null);
        ColorOrb2?.BeginAnimation(UIElement.OpacityProperty, null);
        ColorOrb3?.BeginAnimation(UIElement.OpacityProperty, null);
        ColorOrbSilk?.BeginAnimation(UIElement.OpacityProperty, null);
        CardContourGlow?.BeginAnimation(UIElement.OpacityProperty, null);
        ApplyColorFieldOrbTransforms(0, 0, 0, 0);
        if (StandbySleeveVisual is not null)
            StandbySleeveVisual.SheenAngle = 0;
    }
}
