using System.ComponentModel;
using System.Diagnostics;
using System.Numerics;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using System.Windows.Threading;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Components;

/// <summary>设置窗口的柔焦丝绸底色。 / Soft-focus silk behind the settings workspace.</summary>
public sealed class SettingsScene : Decorator
{
    internal const double OpeningPhase = 7.55;
    private const double PhaseRate = 0.135;
    private const double BlurSigma = 18;
    private const double Overscan = BlurSigma * 3;
    // One sample per three DIPs at the normal window size, including the blur margin.
    private const int StillWidth = 350;
    private const int StillHeight = 270;
    private const int StillBlurSigma = 6;
    // Set the same three sRGB colours on the shader and on the still renderer.
    // Every pixel is a convex mix, so the brightest and darkest inputs also
    // bound the text contrast on a window with a native desktop backdrop.
    internal readonly record struct SilkTones(Vector3 Shade, Vector3 Blue, Vector3 Pearl, bool Light)
    {
        internal Vector3 Horizon => Light ? Pearl : Shade;
    }

    internal static SilkTones Tones(bool light) => light
        ? new(new(167, 194, 227), new(84, 133, 209), new(255, 255, 248), true)
        : new(new(9, 13, 22), new(36, 56, 116), new(132, 154, 188), false);

    private static readonly Lazy<Task<BitmapSource>> Night = new(() => Task.Run(() => RenderStill(false)));
    private static readonly Lazy<Task<BitmapSource>> Day = new(() => Task.Run(() => RenderStill(true)));
    private static readonly DependencyProperty GroundProperty = DependencyProperty.Register(
        "Ground", typeof(SolidColorBrush), typeof(SettingsScene),
        new PropertyMetadata(Brushes.Transparent, (d, _) => ((SettingsScene)d).RefreshPlayback()));

    // Keep an input surface for hardware rasterization. A software compositor
    // that skips the effect sees only this nearly transparent fill over the still.
    private readonly Rectangle _canvas = new()
    {
        Fill = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
    };
    private readonly Grid _layers = new();
    private readonly Border _blurLayer;
    private readonly Image _still = new() { Stretch = Stretch.Fill, Margin = new Thickness(-Overscan) };
    private MemoryPruneCoordinator? _power;
    private readonly DispatcherTimer _clock;
    private Window? _window;
    private long _lastFrame;
    private Task<BitmapSource>? _pendingStill;
    private bool _light;
    private double _phase = OpeningPhase;

    public SettingsScene()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        _blurLayer = new Border
        {
            Child = _canvas,
            Margin = new Thickness(-Overscan),
            Visibility = Visibility.Collapsed,
        };
        _layers.Children.Add(_still);
        _layers.Children.Add(_blurLayer);
        Child = _layers;
        _clock = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1d / 30),
        };
        _clock.Tick += AdvanceScene;
        SetResourceReference(GroundProperty, "AfSettingsSceneBaseBrush");
        Loaded += Attach;
        Unloaded += Detach;
        IsVisibleChanged += (_, _) => RefreshPlayback();
    }

    protected override Size MeasureOverride(Size constraint)
    {
        _layers.Measure(new Size(double.IsFinite(constraint.Width) ? constraint.Width : 0,
            double.IsFinite(constraint.Height) ? constraint.Height : 0));
        return default;
    }

    protected override Size ArrangeOverride(Size size)
    {
        _layers.Arrange(new Rect(size));
        return size;
    }

    private void Attach(object sender, RoutedEventArgs args)
    {
        _power = MemoryPruneCoordinator.Current;
        if (_power is not null) _power.LevelChanged += OnPlaybackConditionChanged;
        _window = Window.GetWindow(this);
        if (_window is not null)
        {
            _window.StateChanged += OnPlaybackConditionChanged;
            _window.Activated += OnPlaybackConditionChanged;
            _window.Deactivated += OnPlaybackConditionChanged;
        }
        RenderCapability.TierChanged += OnPlaybackConditionChanged;
        SystemParameters.StaticPropertyChanged += OnSystemParameterChanged;
        HardwarePerformanceTierPolicy.TierChanged += OnPerformanceTierChanged;
        RefreshPlayback();
    }

    private void Detach(object sender, RoutedEventArgs args)
    {
        if (_window is not null)
        {
            _window.StateChanged -= OnPlaybackConditionChanged;
            _window.Activated -= OnPlaybackConditionChanged;
            _window.Deactivated -= OnPlaybackConditionChanged;
        }
        if (_power is not null) _power.LevelChanged -= OnPlaybackConditionChanged;
        _power = null;
        _window = null;
        RenderCapability.TierChanged -= OnPlaybackConditionChanged;
        SystemParameters.StaticPropertyChanged -= OnSystemParameterChanged;
        HardwarePerformanceTierPolicy.TierChanged -= OnPerformanceTierChanged;
        _pendingStill = null;
        StopLive();
    }

    private void OnPlaybackConditionChanged(object? sender, EventArgs args)
    {
        if (Dispatcher.CheckAccess()) RefreshPlayback();
        else if (!Dispatcher.HasShutdownStarted) Dispatcher.InvokeAsync(RefreshPlayback, DispatcherPriority.Background);
    }

    private void OnPerformanceTierChanged(object? sender, HardwarePerformanceTierChangedEventArgs args) =>
        OnPlaybackConditionChanged(sender, args);

    private void OnSystemParameterChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast))
            OnPlaybackConditionChanged(sender, args);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == OpacityProperty && IsLoaded) RefreshPlayback();
    }

    private void StopLive()
    {
        _clock.Stop();
        _blurLayer.Visibility = Visibility.Collapsed;
        _canvas.Effect = null;
        _blurLayer.Effect = null;
    }

    private void RefreshPlayback()
    {
        if (!IsLoaded) return;
        if (SystemParameters.HighContrast || GetValue(GroundProperty) is not SolidColorBrush { Color.A: > 0 } ground)
        {
            StopLive();
            _layers.Visibility = Visibility.Hidden;
            _pendingStill = null;
            _still.Source = null;
            return;
        }

        _layers.Background = ground;
        _layers.Visibility = Visibility.Visible;
        bool light = ground.Color.R > 127;
        if (_light != light)
        {
            _light = light;
            _still.Source = null;
            _pendingStill = null;
        }

        if (_power?.CurrentLevel >= AFMediaBar.Classes.Abstractions.MemoryPruneLevel.DisplayOff ||
            !IsVisible || Opacity <= .001 || _window?.WindowState == WindowState.Minimized)
        {
            StopLive();
            return;
        }

        // A frozen image is also the fallback for printing and software render targets.
        if (_still.Source == null && _pendingStill == null)
        {
            var image = (light ? Day : Night).Value;
            if (image.IsCompletedSuccessfully) _still.Source = image.Result;
            else _ = ApplyRenderedStillAsync(_pendingStill = image);
        }

        if (!HardwarePerformanceTierPolicy.CurrentBudget.AllowLiveSettingsScene ||
            !MotionPolicy.ResolveCurrent().UseContinuousMotion || !MotionPolicy.SupportsPixelShader3(this))
        {
            StopLive();
            return;
        }

        // Freeze the last visible phase on loss of focus. No hidden timer, no time jump on return.
        if (_window?.IsActive != true)
        {
            _clock.Stop();
            if (_canvas.Effect is SilkEffect paused) paused.SetTones(Tones(light));
            return;
        }

        var effect = (SilkEffect)(_canvas.Effect ??= new SilkEffect());
        effect.Phase = _phase;
        effect.SetTones(Tones(light));
        _blurLayer.Effect ??= new BlurEffect
        {
            Radius = Overscan,
            KernelType = KernelType.Gaussian,
            RenderingBias = RenderingBias.Performance,
        };
        _blurLayer.Visibility = Visibility.Visible;
        if (!_clock.IsEnabled)
        {
            _lastFrame = Stopwatch.GetTimestamp();
            _clock.Start();
        }
    }

    private async Task ApplyRenderedStillAsync(Task<BitmapSource> image)
    {
        try
        {
            var bitmap = await image.ConfigureAwait(false);
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            await Dispatcher.InvokeAsync(() =>
            {
                if (!IsLoaded || _pendingStill != image) return;
                _pendingStill = null;
                _still.Source = bitmap;
            }, DispatcherPriority.Background);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or OutOfMemoryException)
        {
            // The window already has the matching plain ground during shutdown or resource pressure.
        }
    }

    private void AdvanceScene(object? sender, EventArgs args)
    {
        if (_canvas.Effect is not SilkEffect effect)
            return;

        long now = Stopwatch.GetTimestamp();
        double elapsed = Math.Min(Stopwatch.GetElapsedTime(_lastFrame, now).TotalSeconds, 0.1);
        _lastFrame = now;
        effect.Phase = _phase = (_phase + elapsed * PhaseRate) % (Math.PI * 4);
    }

    private sealed class SilkEffect : ShaderEffect
    {
        private static readonly DependencyProperty PhaseProperty = DependencyProperty.Register(
            nameof(Phase), typeof(double), typeof(SilkEffect),
            new UIPropertyMetadata(0d, PixelShaderConstantCallback(0)));

        private static readonly DependencyProperty ShadeProperty = Channel("Shade", 1);
        private static readonly DependencyProperty BlueProperty = Channel("Blue", 2);
        private static readonly DependencyProperty PearlProperty = Channel("Pearl", 3);
        private static readonly DependencyProperty HorizonProperty = Channel("Horizon", 4);

        private static DependencyProperty Channel(string name, int index) =>
            DependencyProperty.Register(name, typeof(Point3D), typeof(SilkEffect),
                new UIPropertyMetadata(default(Point3D), PixelShaderConstantCallback(index)));

        internal void SetTones(SilkTones tones)
        {
            static Point3D ChannelValue(Vector3 v) => new(v.X / 255d, v.Y / 255d, v.Z / 255d);
            SetValue(ShadeProperty, ChannelValue(tones.Shade));
            SetValue(BlueProperty, ChannelValue(tones.Blue));
            SetValue(PearlProperty, ChannelValue(tones.Pearl));
            SetValue(HorizonProperty, ChannelValue(tones.Horizon));
        }

        public SilkEffect()
        {
            // WPF keeps the effect in the shader's bytecode-change handlers.
            // A shader owned by this effect can be collected with the closed window.
            PixelShader = LoadProgram();
            UpdateShaderValue(PhaseProperty);
        }

        public double Phase
        {
            get => (double)GetValue(PhaseProperty);
            set => SetValue(PhaseProperty, value);
        }

        private static PixelShader LoadProgram()
        {
            var shader = new PixelShader
            {
                UriSource = new Uri("pack://application:,,,/AFMediaBar;component/Resources/Shaders/SettingsScene.ps"),
                ShaderRenderMode = ShaderRenderMode.HardwareOnly,
            };
            shader.Freeze();
            return shader;
        }
    }

    // Sample the opening phase off the UI thread for Balanced/Efficiency tiers,
    // software rendering, and reduced motion. The pre-blurred bitmap stays frozen after first use.
    internal static BitmapSource RenderStill(bool light, double phase = OpeningPhase)
    {
        const int width = StillWidth;
        const int height = StillHeight;
        var source = new Vector3[width * height];
        var tones = Tones(light);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
                source[y * width + x] = SampleSilk((x + 0.5f) / width, 1 - (y + 0.5f) / height, tones, (float)phase);
        }

        Vector3[] horizontal = Blur(source, width, height, 1, horizontal: true);
        Vector3[] blurred = Blur(horizontal, width, height, width, horizontal: false);
        var bytes = new byte[width * height * 4];
        for (int i = 0; i < blurred.Length; i++)
        {
            bytes[i * 4] = (byte)MathF.Round(blurred[i].Z);
            bytes[i * 4 + 1] = (byte)MathF.Round(blurred[i].Y);
            bytes[i * 4 + 2] = (byte)MathF.Round(blurred[i].X);
        }

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, bytes, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    // GradFlow 0.4.0 silk, adapted for a low-luminance workspace. Keep the
    // palette, fold weights and lighting in sync with SettingsScene.hlsl.
    private static Vector3 SampleSilk(float u, float v, in SilkTones tones, float phase)
    {
        const float scale = 2f;
        float dx = 2 * u - 1, dy = 2 * v - 1;
        // A wide diagonal fold passes behind the header and the controls.
        float x = (0.94f * dx - 0.36f * dy) * 0.80f + 0.11f;
        float y = (0.94f * dy + 0.36f * dx) * 0.69f - 0.06f;
        const float dampening = 1f / (1 + scale * 0.1f);
        float a = 0;
        float d = -phase * 0.5f;
        for (int i = 0; i < 8; i++)
        {
            a += MathF.Cos(i - d - a * x) * dampening;
            d += MathF.Sin(y * i + a) * dampening;
        }

        d += phase * 0.5f;
        float px = MathF.Cos(x * d + a) * 0.5f + 0.5f;
        float py = MathF.Cos(y * a + d) * 0.5f + 0.5f;
        float pz = MathF.Cos((x + y) * (d + a) * 0.5f) * 0.5f + 0.5f;
        var color = Vector3.Lerp(Vector3.Lerp(tones.Blue, tones.Shade, px), Vector3.Lerp(tones.Shade, tones.Pearl, py * py), pz);
        color = Vector3.Lerp(color, Vector3.Lerp(tones.Pearl, tones.Blue, pz), px * 0.21f);

        static float Smooth(float t)
        {
            t = Math.Clamp(t, 0, 1);
            return t * t * (3 - 2 * t);
        }

        float falloff = (0.33f + 0.67f * Smooth((v - 0.12f) / 0.68f))
            * (0.95f + 0.05f * Smooth(u / 0.64f));
        return Vector3.Lerp(tones.Horizon, color, falloff);
    }

    private static Vector3[] Blur(Vector3[] source, int width, int height, int stride, bool horizontal)
    {
        // At the default window size one sample spans three DIPs, including overscan.
        const int sigma = StillBlurSigma;
        const int radius = sigma * 3;
        var weights = new float[radius * 2 + 1];
        float weightSum = 0;
        for (int offset = -radius; offset <= radius; offset++)
        {
            float weight = MathF.Exp(-offset * offset / (2f * sigma * sigma));
            weights[offset + radius] = weight;
            weightSum += weight;
        }

        var result = new Vector3[source.Length];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int position = horizontal ? x : y;
                int limit = horizontal ? width : height;
                int index = y * width + x;
                var sample = Vector3.Zero;
                for (int offset = -radius; offset <= radius; offset++)
                {
                    int delta = Math.Clamp(position + offset, 0, limit - 1) - position;
                    sample += source[index + delta * stride] * weights[offset + radius];
                }

                result[index] = sample / weightSum;
            }
        }

        return result;
    }
}
