using System.ComponentModel;
using System.Diagnostics;
using System.Numerics;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Components;

/// <summary>Low-light silk reflections for the Melos settings workspace.</summary>
public sealed class SettingsScene : Decorator
{
    private const double PhaseRate = 0.24;
    private const double BlurSigma = 16;
    private const double Overscan = BlurSigma * 3;
    private static readonly Lazy<BitmapSource> Still = new(RenderStill);

    // Keep an input surface for hardware rasterization. A software compositor
    // that skips the effect sees only this nearly transparent fill over the still.
    private readonly Rectangle _canvas = new()
    {
        Fill = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
    };
    private readonly Grid _layers = new();
    private readonly Border _blurLayer;
    private readonly Image _still = new() { Stretch = Stretch.Fill, Margin = new Thickness(-Overscan) };
    private readonly DispatcherTimer _clock;
    private Window? _window;
    private long _lastFrame;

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
        Loaded += Attach;
        Unloaded += Detach;
        IsVisibleChanged += (_, _) => RefreshPlayback();
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (!SystemParameters.HighContrast)
            _still.Source ??= Still.Value;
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
        _window = Window.GetWindow(this);
        if (_window is not null)
            _window.StateChanged += OnPlaybackConditionChanged;
        RenderCapability.TierChanged += OnPlaybackConditionChanged;
        SystemParameters.StaticPropertyChanged += OnSystemParameterChanged;
        RefreshPlayback();
    }

    private void Detach(object sender, RoutedEventArgs args)
    {
        if (_window is not null)
            _window.StateChanged -= OnPlaybackConditionChanged;
        _window = null;
        RenderCapability.TierChanged -= OnPlaybackConditionChanged;
        SystemParameters.StaticPropertyChanged -= OnSystemParameterChanged;
        _clock.Stop();
    }

    private void OnPlaybackConditionChanged(object? sender, EventArgs args) => RefreshPlayback();

    private void OnSystemParameterChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast))
            RefreshPlayback();
    }

    private void RefreshPlayback()
    {
        if (!IsLoaded || !IsVisible || _window?.WindowState == WindowState.Minimized)
        {
            _clock.Stop();
            return;
        }

        bool highContrast = SystemParameters.HighContrast;
        _layers.Visibility = highContrast ? Visibility.Hidden : Visibility.Visible;
        if (highContrast)
        {
            _clock.Stop();
            _blurLayer.Visibility = Visibility.Collapsed;
            return;
        }

        _still.Source ??= Still.Value;
        bool animate = SystemParameters.ClientAreaAnimation && MotionPolicy.SupportsPixelShader3(this);

        if (!animate)
        {
            _clock.Stop();
            _blurLayer.Visibility = Visibility.Collapsed;
            return;
        }

        _canvas.Effect ??= new SilkEffect();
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

    private void AdvanceScene(object? sender, EventArgs args)
    {
        if (_canvas.Effect is not SilkEffect effect)
            return;

        long now = Stopwatch.GetTimestamp();
        double elapsed = Math.Min(Stopwatch.GetElapsedTime(_lastFrame, now).TotalSeconds, 0.1);
        _lastFrame = now;
        effect.Phase += elapsed * PhaseRate;
    }

    private sealed class SilkEffect : ShaderEffect
    {
        private static readonly DependencyProperty PhaseProperty = DependencyProperty.Register(
            nameof(Phase), typeof(double), typeof(SilkEffect),
            new UIPropertyMetadata(0d, PixelShaderConstantCallback(0)));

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

    // Sample the same silk material at phase zero for software rendering and reduced
    // motion. The pre-blurred bitmap stays frozen after first use.
    private static BitmapSource RenderStill()
    {
        const int width = 540;
        const int height = 360;
        var source = new Vector3[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
                source[y * width + x] = SampleSilk((x + 0.5f) / width, 1 - (y + 0.5f) / height);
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

    private static Vector3 SampleSilk(float u, float v)
    {
        const float scale = 1.4f;
        float x = (2 * u - 1) * scale;
        float y = (2 * v - 1) * scale;
        const float dampening = 1f / (1 + scale * 0.1f);
        float a = 0;
        float d = 0;
        for (int i = 0; i < 8; i++)
        {
            a += MathF.Cos(i - d - a * x) * dampening;
            d += MathF.Sin(y * i + a) * dampening;
        }

        var charcoal = new Vector3(12, 19, 34);
        var slate = new Vector3(41, 70, 94);
        var steel = new Vector3(116, 146, 166);
        float px = MathF.Cos(x * d + a) * 0.5f + 0.5f;
        float py = MathF.Cos(y * a + d) * 0.5f + 0.5f;
        float pz = MathF.Cos((x + y) * (d + a) * 0.5f) * 0.5f + 0.5f;
        Vector3 color = Vector3.Lerp(Vector3.Lerp(slate, charcoal, px), Vector3.Lerp(charcoal, steel, py * py * py), pz);
        color = Vector3.Lerp(color, Vector3.Lerp(steel, slate, pz), px * 0.26f);

        static float Texture(float value, float phase) => MathF.Cos(value * MathF.Cos(phase) * 0.5f + 0.5f);
        var silk = new Vector3(Texture(MathF.Cos(x * d) * 0.6f + 0.4f, d),
            Texture(MathF.Cos(y * a) * 0.6f + 0.4f, a), Texture(MathF.Cos(a + d) * 0.5f + 0.5f, 2.5f));
        color = Vector3.Lerp(color, silk * color, 0.15f);

        static float SmoothStep(float start, float end, float coordinate)
        {
            float t = Math.Clamp((coordinate - start) / (end - start), 0, 1);
            return t * t * (3 - 2 * t);
        }

        // Keep the navigation rail and lower reading area in shadow at every phase.
        float horizontalLight = 0.60f + 0.4f * SmoothStep(0.10f, 0.34f, u);
        float verticalLight = 0.55f + 0.45f * SmoothStep(0.16f, 0.92f, v);
        return Vector3.Lerp(charcoal, color, horizontalLight * verticalLight);
    }

    private static Vector3[] Blur(Vector3[] source, int width, int height, int stride, bool horizontal)
    {
        // The reference workspace has two DIPs per sample.
        const int sigma = (int)BlurSigma / 2;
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
