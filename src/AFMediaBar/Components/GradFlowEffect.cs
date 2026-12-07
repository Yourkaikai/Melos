using System.Windows;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Components;

/// <summary>两种 MIT 许可 GradFlow 渐变材质的 PS 3.0 着色器适配。 / Compiled PS 3.0 adaptations of the two MIT-licensed GradFlow materials.</summary>
public sealed class GradFlowEffect : ShaderEffect
{
    /// <summary>返回该视觉主题是否使用像素着色器材质。 / Returns whether the visual theme uses a compiled pixel-shader material.</summary>
    internal static bool SupportsShader(PlayerVisualTheme theme) =>
        theme is PlayerVisualTheme.Caustics or PlayerVisualTheme.Aurora;

    private static string ResolveShaderName(PlayerVisualTheme theme) => theme switch
    {
        PlayerVisualTheme.Caustics => "Caustics",
        PlayerVisualTheme.Aurora => "Aurora",
        _ => throw new ArgumentOutOfRangeException(nameof(theme), theme, "Only shader-backed visual themes can instantiate GradFlowEffect.")
    };

    private static PixelShader Load(string name)
    {
        var shader = new PixelShader { UriSource = new Uri($"pack://application:,,,/AFMediaBar;component/Resources/Shaders/{name}.ps") };
        shader.Freeze();
        return shader;
    }
    public GradFlowEffect(PlayerVisualTheme theme)
    {
        // PixelShader keeps a bytecode-change handler for each attached effect.
        PixelShader = Load(ResolveShaderName(theme));
        foreach (var property in new[] { Color1Property, Color2Property, Color3Property, TimeProperty, LayoutProperty, StrengthProperty, PointerProperty, NoiseProperty })
            UpdateShaderValue(property);
    }

    internal void DetachShader() => PixelShader = null;
    public static readonly DependencyProperty Color1Property = DependencyProperty.Register(nameof(Color1), typeof(Point3D), typeof(GradFlowEffect),
        new UIPropertyMetadata(new Point3D(.08,.59,.75), PixelShaderConstantCallback(0)));
    public static readonly DependencyProperty Color2Property = DependencyProperty.Register(nameof(Color2), typeof(Point3D), typeof(GradFlowEffect),
        new UIPropertyMetadata(new Point3D(.016,.035,.065), PixelShaderConstantCallback(1)));
    public static readonly DependencyProperty Color3Property = DependencyProperty.Register(nameof(Color3), typeof(Point3D), typeof(GradFlowEffect),
        new UIPropertyMetadata(new Point3D(.74,1,.96), PixelShaderConstantCallback(2)));
    public static readonly DependencyProperty TimeProperty = DependencyProperty.Register(nameof(Time), typeof(double), typeof(GradFlowEffect),
        new UIPropertyMetadata(0d, PixelShaderConstantCallback(3)));
    public static readonly DependencyProperty LayoutProperty = DependencyProperty.Register(nameof(Layout), typeof(Point4D), typeof(GradFlowEffect),
        new UIPropertyMetadata(new Point4D(1.86,1,0,.08), PixelShaderConstantCallback(4)));
    public static readonly DependencyProperty StrengthProperty = DependencyProperty.Register(nameof(Strength), typeof(double), typeof(GradFlowEffect),
        new UIPropertyMetadata(1d, PixelShaderConstantCallback(5)));
    public static readonly DependencyProperty PointerProperty = DependencyProperty.Register(nameof(Pointer), typeof(Point3D), typeof(GradFlowEffect),
        new UIPropertyMetadata(new Point3D(.5,.5,0), PixelShaderConstantCallback(6)));
    public static readonly DependencyProperty NoiseProperty = DependencyProperty.Register(nameof(Noise), typeof(double), typeof(GradFlowEffect),
        new UIPropertyMetadata(.1d, PixelShaderConstantCallback(7)));
    public Point3D Pointer { get => (Point3D)GetValue(PointerProperty); set => SetValue(PointerProperty,value); }
    public double Noise { get => (double)GetValue(NoiseProperty); set => SetValue(NoiseProperty,value); }
    public Point3D Color1 { get => (Point3D)GetValue(Color1Property); set => SetValue(Color1Property,value); }
    public Point3D Color2 { get => (Point3D)GetValue(Color2Property); set => SetValue(Color2Property,value); }
    public Point3D Color3 { get => (Point3D)GetValue(Color3Property); set => SetValue(Color3Property,value); }
    public double Time { get => (double)GetValue(TimeProperty); set => SetValue(TimeProperty,value); }
    public Point4D Layout { get => (Point4D)GetValue(LayoutProperty); set => SetValue(LayoutProperty,value); }
    public double Strength { get => (double)GetValue(StrengthProperty); set => SetValue(StrengthProperty,value); }
}
