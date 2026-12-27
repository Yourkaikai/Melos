using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using System.Windows.Threading;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Components;

/// <summary>在容器范围内绘制 GPU 渐变材质并处理指针交互。 / Renders a GPU gradient material within its container and handles pointer interaction.</summary>
public sealed partial class GradFlowSurface : Decorator
{
    internal double HostCornerRadius { get; set; } = double.PositiveInfinity;
    private readonly Rectangle _gpu = new() { Fill = Brushes.White, IsHitTestVisible = false };
    private GradFlowEffect? _shader;
    private Color? _accent;
    private bool _capsule, _configured, _requestedPlayback, _useFocusPalette;
    private long _lastFrame;
    private int _paletteVersion;
    private bool _referenceFrame;
    private readonly DispatcherTimer _softwareRefresh = new(DispatcherPriority.Background)
        { Interval = TimeSpan.FromMilliseconds(100) };
    internal bool IsRunning { get; private set; }
    internal double CurrentTime => _shader?.Time ?? 0;
    internal PlayerVisualTheme Theme { get; private set; }
    internal bool HardwareSupported => MotionPolicy.SupportsPixelShader3(this);

    public GradFlowSurface()
    {
        _softwareRefresh.Tick += (_, _) =>
        {
            _softwareRefresh.Stop();
            if (IsVisible && !HardwareSupported && !_referenceFrame) ShowSoftwareFrame(CurrentTime);
        };
        _moveHandler = Pointer_Move;
        IsHitTestVisible = false;
        Child = _gpu;
        Loaded += (_, _) =>
        {
            RenderCapability.TierChanged += OnTierChanged;
            AttachPointerEvents();
            OnTierChanged(null, EventArgs.Empty);
        };
        Unloaded += (_, _) => { RenderCapability.TierChanged -= OnTierChanged; _softwareRefresh.Stop(); DetachPointer(); Stop(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) { _softwareRefresh.Stop(); Stop(); } else OnTierChanged(null, EventArgs.Empty); };
        SizeChanged += (_, _) => UpdateGeometry(resizing: true);
    }

    // Background content never participates in the player's SizeToContent measurement.
    protected override Size MeasureOverride(Size constraint)
    {
        Child?.Measure(new Size(double.IsFinite(constraint.Width) ? constraint.Width : 0,
            double.IsFinite(constraint.Height) ? constraint.Height : 0));
        return new Size(0,0);
    }
    protected override Size ArrangeOverride(Size size)
    {
        Child?.Arrange(new Rect(size));
        return size;
    }

    public void Configure(PlayerVisualTheme theme, Color? accent, bool capsule, bool animate = false,
        GradFlowMaterialSettings? material = null, bool useFocusPalette = false)
    {
        if (!Enum.IsDefined(theme)) theme = PlayerVisualTheme.Default;
        var settings = (material ?? (theme == PlayerVisualTheme.Caustics ? GradFlowMaterialSettings.Caustics : GradFlowMaterialSettings.Aurora)).Normalize();
        if (_configured && theme == Theme && accent == _accent && capsule == _capsule && settings == _material &&
            useFocusPalette == _useFocusPalette) return;
        animate &= useFocusPalette == _useFocusPalette;
        _useFocusPalette = useFocusPalette;
        _material = settings;
        double time = CurrentTime;
        bool changed = theme != Theme || _shader is null;
        Theme = theme; _accent = accent; _capsule = capsule; _configured = true;
        if (theme is PlayerVisualTheme.Default or PlayerVisualTheme.SolidColor || !GradFlowEffect.SupportsShader(theme))
        {
            Stop();
            _shader?.DetachShader();
            _shader = null;
            _gpu.Effect = null;
            if (!ReferenceEquals(Child, _gpu))
                Child = _gpu;
            Visibility = Visibility.Collapsed;
            return;
        }
        Visibility = Visibility.Visible;
        if (changed)
        {
            Stop();
            _shader?.DetachShader();
            _shader = new GradFlowEffect(theme) { Time = time };
            _gpu.Effect = _shader;
        }
        if (_shader is null) return;
        var colors = ResolveMaterialColors(theme, _material, accent, useFocusPalette);
        _shader.Noise = _material.Noise;
        if (!_material.FollowPointer || _material.Paused) { _shader.Pointer = new(.5,.5,0); _pointerTarget = new(.5,.5,0); }
        int version = ++_paletteVersion;
        SetColor(GradFlowEffect.Color1Property, colors.Item1);
        SetColor(GradFlowEffect.Color2Property, colors.Item2);
        SetColor(GradFlowEffect.Color3Property, colors.Item3);
        UpdateGeometry();
        UpdateClock();
        void SetColor(DependencyProperty property, Point3D target)
        {
            Point3D current = (Point3D)_shader.GetValue(property);
            _shader.BeginAnimation(property, null);
            _shader.SetValue(property, target);
            if (!animate || changed || current == target || !IsVisible || !HardwareSupported) return;
            var shader = _shader;
            var transition = new Point3DAnimation(current, target, TimeSpan.FromMilliseconds(560))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
            DisplayRefreshRatePolicy.ApplyDesiredFrameRate(transition);
            transition.Completed += (_, _) =>
            {
                if (_paletteVersion != version || !ReferenceEquals(shader, _shader)) return;
                shader.SetValue(property,target); shader.BeginAnimation(property,null);
            };
            shader.BeginAnimation(property, transition);
        }
    }

    private static Point3D Rgb(Color color) => new(color.R / 255d, color.G / 255d, color.B / 255d);

    internal static Color FromPoint(Point3D p) => Color.FromRgb((byte)Math.Round(p.X * 255),
        (byte)Math.Round(p.Y * 255), (byte)Math.Round(p.Z * 255));

    internal static (Point3D Primary, Point3D Ground, Point3D Crest) ResolveMaterialColors(
        PlayerVisualTheme theme, GradFlowMaterialSettings material, Color? artworkAccent, bool useFocusPalette = false)
    {
        var colors = material.FollowArtwork ? ResolveColors(theme, artworkAccent) :
            (Rgb(GradFlowMaterialSettings.ParseColor(material.Color1)), Rgb(GradFlowMaterialSettings.ParseColor(material.Color2)),
             Rgb(GradFlowMaterialSettings.ParseColor(material.Color3)));
        if (!useFocusPalette) return colors;
        return (Soften(colors.Item1, 0.65), Soften(colors.Item2, 0.40), Soften(colors.Item3, 0.70));

        static Point3D Soften(Point3D color, double maxLightness) => Rgb(PanelColorFieldPolicy.SoftenColor(
            FromPoint(color), 0.56, 0.075, maxLightness: maxLightness));
    }

    internal static (Color Surface, Color Accent) ResolveSettingsPigments(
        PlayerVisualTheme theme, GradFlowMaterialSettings material, Color? artworkAccent)
    {
        var (first, ground, crest) = ResolveMaterialColors(theme, material, artworkAccent);
        return (GradFlowReferenceRenderer.SamplePlayerSurface(theme, first, ground, crest, material.Scale), FromPoint(first));
    }

    // Only a missing cover uses the original reference colors. A gray album keeps its own silver highlights.
    internal static PanelColorFieldPolicy.ColorFieldPalette ResolveMaterialField(
        PlayerVisualTheme theme, GradFlowMaterialSettings material, Color? artworkAccent)
    {
        var (first, ground, third) = ResolveMaterialColors(theme, material, artworkAccent);
        var field = PanelColorFieldPolicy.BuildFromColor(FromPoint(first), FromPoint(third), isLightCover: false, isChromatic: true);
        return PanelColorFieldPolicy.ForProjectedLight(field, FromPoint(ground));
    }

    internal static (Point3D,Point3D,Point3D) ResolveColors(PlayerVisualTheme theme, Color? accent)
    {
        if (accent is not { } color)
            return theme == PlayerVisualTheme.Caustics
                ? (new(.078,.588,.745),new(.016,.045,.082),new(.745,1,.96))
                : (new(.235,.863,.784),new(.016,.031,.075),new(.275,.431,1));
        var light = PanelArtworkPalettePolicy.ResolveAmbient(color);
        if (OpticalColorCurve.IsNeutralChroma(OklchColor.FromColor(color).C))
            return (Rgb(light.Secondary), new(.035, .035, .035), Rgb(light.Sheen));
        var p = Rgb(light.Primary); var sheen = Rgb(light.Sheen);
        var auroraCrest = AuroraCrest(color);
        return theme == PlayerVisualTheme.Caustics
            ? (p,new(.020+p.X*.022,.020+p.Y*.022,.024+p.Z*.022),sheen)
            : (p,new(.016+auroraCrest.X*.02,.020+auroraCrest.Y*.02,.030+auroraCrest.Z*.02),auroraCrest);
    }

    private static Point3D AuroraCrest(Color color)
    {
        double r=color.R/255d,g=color.G/255d,b=color.B/255d;
        double max=Math.Max(r,Math.Max(g,b)), min=Math.Min(r,Math.Min(g,b)), d=max-min;
        double hue=d<.001 ? 190 : max==r ? 60*((g-b)/d%6) : max==g ? 60*((b-r)/d+2) : 60*((r-g)/d+4);
        // A cooler spectral crest makes the curtains distinct while the album remains the primary light.
        hue=(hue+360-64)%360;
        const double value=.88, saturation=.62;
        double c=value*saturation, x=c*(1-Math.Abs(hue/60%2-1)), m=value-c;
        var v=hue<60 ? new Point3D(c,x,0) : hue<120 ? new Point3D(x,c,0) : hue<180 ? new Point3D(0,c,x)
            : hue<240 ? new Point3D(0,x,c) : hue<300 ? new Point3D(x,0,c) : new Point3D(c,0,x);
        return new Point3D(v.X+m,v.Y+m,v.Z+m);
    }

    public void SetPlayback(bool active, double strength, bool allowInteraction = false)
    {
        _requestedPlayback = active && strength >= .4 && !_material.Paused;
        _interactionAllowed = allowInteraction && strength >= .4 && !_material.Paused;
        if (!_interactionAllowed && _shader is not null) { _shader.Pointer=new(.5,.5,0); _pointerTarget=new(.5,.5,0); }
        if (_shader is not null) _shader.Strength = Math.Clamp(strength,0,1);
        UpdateClock();
    }
    private bool CanAnimate =>
        Theme is not (PlayerVisualTheme.Default or PlayerVisualTheme.SolidColor) &&
        GradFlowEffect.SupportsShader(Theme) &&
        _shader is not null &&
        !_material.Paused &&
        !_referenceFrame &&
        IsLoaded &&
        IsVisible &&
        HardwareSupported &&
        !SystemParameters.HighContrast;

    // The desktop already owns a power-aware frame clock. Never subscribe a second time.
    internal bool CanAdvanceFromHost(double strength) =>
        !IsRunning && strength >= .4 && _material.Speed > 0 && CanAnimate;

    internal void AdvanceFromHost(double elapsed, double strength)
    {
        if (_shader is null || !CanAdvanceFromHost(strength)) return;
        _shader.Strength = Math.Clamp(strength, 0, 1);
        AdvanceTime(elapsed);
    }

    private void AdvanceTime(double elapsed)
    {
        if (_shader is not null)
            _shader.Time += Math.Clamp(elapsed, 0, .12) * _material.Speed * (_capsule ? .64 : .90);
    }

    private void UpdateClock()
    {
        bool want = ((_requestedPlayback && _material.Speed > 0) || PointerNeedsFrame) && CanAnimate;
        if (want == IsRunning) return;
        if (!want) { Stop(); return; }
        IsRunning = true; _lastFrame = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += Frame;
    }
    private void Frame(object? sender, EventArgs args)
    {
        if (!CanAnimate) { Stop(); return; }
        long now = Stopwatch.GetTimestamp();
        double elapsed = (now-_lastFrame)/(double)Stopwatch.Frequency;
        if (elapsed < 1d/30) return;
        _lastFrame = now;
        if (_shader is not null)
        {
            if (_requestedPlayback && !_material.Paused) AdvanceTime(elapsed);
            AdvancePointer(Math.Min(elapsed,.12));
        }
        UpdateClock();
    }
    public void Stop()
    {
        if (IsRunning) CompositionTarget.Rendering -= Frame;
        IsRunning = false; _lastFrame = 0;
        if (_shader is null) return;
        // A hidden panel must not retain color-transition clocks either.
        _shader.BeginAnimation(GradFlowEffect.Color1Property, null);
        _shader.BeginAnimation(GradFlowEffect.Color2Property, null);
        _shader.BeginAnimation(GradFlowEffect.Color3Property, null);
    }

    /// <summary>
    /// 彻底解绑指针宿主、停止帧时钟并释放底层 PS 3.0 <see cref="GradFlowEffect"/> 与软件回退位图，
    /// 让宿主窗口关闭时立即交还 D3D9 着色器纹理与 <see cref="System.Windows.Media.Effects.PixelShader"/> 字节码监听链。
    /// Detaches pointer handlers, stops the render clock, and releases the underlying PS 3.0 <see cref="GradFlowEffect"/>
    /// and software fallback bitmap so closing a host window immediately frees D3D9 shader surfaces.
    /// </summary>
    public void ReleaseResources()
    {
        _softwareRefresh.Stop();
        RenderCapability.TierChanged -= OnTierChanged;
        DetachPointer();
        _pointerHost = null;
        Stop();
        if (_shader is not null)
        {
            _shader.DetachShader();
            _shader = null;
        }
        _gpu.Effect = null;
        if (Child is Image softwareImage)
            softwareImage.Source = null;
        Child = null;
        Clip = null;
        _configured = false;
    }
    private void OnTierChanged(object? sender, EventArgs e)
    {
        UpdateGeometry();
        UpdateClock();
    }

    private void UpdateGeometry(bool resizing = false)
    {
        if (!resizing) _softwareRefresh.Stop();
        if (!GradFlowEffect.SupportsShader(Theme) || _shader is null || ActualWidth < 1 || ActualHeight < 1) return;
        double half = Math.Min(ActualWidth, ActualHeight) / 2;
        double radius = _capsule ? Math.Min(HostCornerRadius, half) : Math.Min(19, half);
        _shader.Layout = new Point4D(ActualWidth/ActualHeight,
            _material.Scale,_capsule ? 1 : 0,
            radius / ActualHeight);
        var clip = new RectangleGeometry(new Rect(RenderSize), radius, radius);
        clip.Freeze();
        Clip = clip;
        if (resizing && Child is Image { Source: { } frame } && !_referenceFrame && !HardwareSupported &&
            Math.Abs(frame.Width / frame.Height * ActualHeight / ActualWidth - 1) < .15)
        {
            // Stretch the existing bitmap while resizing. Redraw once at the settled size.
            _softwareRefresh.Stop();
            if (IsVisible) _softwareRefresh.Start();
        }
        else if (!HardwareSupported || _referenceFrame)
        {
            if (IsVisible || _referenceFrame) ShowSoftwareFrame(CurrentTime);
        }
        else if (!ReferenceEquals(Child, _gpu))
            Child = _gpu;
    }

    // PS 3.0 cannot run in WPF software exports. The same formulas provide a static fallback and explicit QA frames.
    internal void RenderReferenceFrame(double time)
    {
        if (_shader is null || ActualWidth < 1 || ActualHeight < 1) return;
        _referenceFrame = true;
        ShowSoftwareFrame(time);
    }

    private void ShowSoftwareFrame(double time)
    {
        if (_shader is null) return;
        Stop();
        // Keep interactive software layout cheap. Explicit reference frames retain their capture resolution.
        double scale = _referenceFrame ? 1.75 : Math.Min(1, 256 / Math.Max(ActualWidth, ActualHeight));
        var image = Child as Image ?? new Image { Stretch = Stretch.Fill, IsHitTestVisible = false };
        image.Source = GradFlowReferenceRenderer.Render(Theme,_shader,(int)Math.Ceiling(ActualWidth*scale),(int)Math.Ceiling(ActualHeight*scale),time);
        if (!ReferenceEquals(image, Child)) Child = image;
    }
    internal void RestoreHardware()
    {
        _referenceFrame = false;
        OnTierChanged(null, EventArgs.Empty);
    }
}
