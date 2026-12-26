using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace AFMediaBar.Components;

/// <summary>浅色歌词和歌名的细轮廓。 / Thin contour for light lyrics and track titles.</summary>
internal sealed class AlbumInkContour : ShaderEffect
{
    private static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty("Input", typeof(AlbumInkContour), 0);
    private static readonly DependencyProperty InkProperty = DependencyProperty.Register(
        "Ink", typeof(Color), typeof(AlbumInkContour), new UIPropertyMetadata(Colors.Black, PixelShaderConstantCallback(1)));

    internal AlbumInkContour(Color ink)
    {
        PixelShader = new PixelShader { UriSource = new Uri("pack://application:,,,/AFMediaBar;component/Resources/Shaders/AlbumInkContour.ps") };
        DdxUvDdyUvRegisterIndex = 0;
        PaddingLeft = PaddingRight = PaddingTop = PaddingBottom = 3;
        SetValue(InkProperty, ink);
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(InkProperty);
        Freeze();
    }
}
