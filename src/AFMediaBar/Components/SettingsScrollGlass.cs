using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace AFMediaBar.Components;

// One non-interactive surface for the header. Native buttons stay in their
// original grid cells, including when the space between them fills with glass.
internal sealed class SettingsScrollGlass : Grid
{
    private static readonly DependencyProperty PreviewDownProperty = PressProperty("PreviewDown");
    private static readonly DependencyProperty UndoDownProperty = PressProperty("UndoDown");
    private static DependencyProperty PressProperty(string name) => DependencyProperty.Register(
        name, typeof(bool), typeof(SettingsScrollGlass), new PropertyMetadata(false,
            static (d, _) => ((SettingsScrollGlass)d).UpdateJoins()));

    private readonly VisualBrush _content = new()
    {
        AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill
    };
    private readonly ResourceDictionary _clear = new();
    private readonly Grid _header;
    private readonly ButtonBase _preview;
    private readonly ButtonBase _undo;
    private SettingsStripEffect? _effect;

    internal SettingsScrollGlass(Grid header, ButtonBase preview, ButtonBase undo)
    {
        _header = header;
        _preview = preview;
        _undo = undo;
        IsHitTestVisible = false;
        Visibility = Visibility.Hidden;
        SetColumnSpan(this, 3);
        header.Children.Insert(0, this);
        foreach (var name in new[] { "Well", "Divider", "ButtonFill", "ButtonStroke", "ButtonHover",
                                     "ButtonHoverStroke", "ControlPressed" })
            _clear["AfSettings" + name + "Brush"] = Brushes.Transparent;

        SetResourceReference(BackgroundProperty, "AfSettingsStripFrostBrush");
        var blur = new BlurEffect { Radius = 13, RenderingBias = RenderingBias.Performance };
        blur.Freeze();
        // Clip before the lens pass so the blur's padding cannot change shader coordinates.
        var crop = new Grid { ClipToBounds = true };
        crop.Children.Add(new Border { Background = _content, Effect = blur, Opacity = 0.30 });
        Children.Add(crop);
    }

    internal void Activate()
    {
        if (_effect == null)
        {
            _header.Resources.MergedDictionaries.Add(_clear);
            _effect = new SettingsStripEffect();
            Effect = _effect;
            Visibility = Visibility.Visible;
            foreach (var button in new[] { _preview, _undo })
            {
                button.MouseEnter += PointerChanged;
                button.MouseLeave += PointerChanged;
                button.IsEnabledChanged += Interaction;
            }
            SetBinding(PreviewDownProperty, new Binding(nameof(ButtonBase.IsPressed)) { Source = _preview });
            SetBinding(UndoDownProperty, new Binding(nameof(ButtonBase.IsPressed)) { Source = _undo });
            UpdateJoins();
        }
        var size = _header.RenderSize;
        if (size.Width <= 0 || size.Height <= 0) return;
        double previewX = _preview.TranslatePoint(default, _header).X;
        _effect.SetBounds(size, previewX - _preview.Margin.Left - size.Height / 2, previewX + _preview.ActualWidth / 2);
    }

    private void Interaction(object sender, DependencyPropertyChangedEventArgs args) => UpdateJoins();
    private void PointerChanged(object sender, System.Windows.Input.MouseEventArgs args) => UpdateJoins();

    private void UpdateJoins()
    {
        if (_effect == null) return;
        // The preview joins the strip, undo joins the preview. Width grows
        // further under pressure and recedes without moving the glyphs.
        void Join(ButtonBase button, DependencyProperty pressed, DependencyProperty amount)
        {
            bool down = button.IsEnabled && (bool)GetValue(pressed);
            // A click can leave keyboard focus here long after the pointer has left.
            bool near = button.IsEnabled && button.IsMouseOver;
            GlassControlMotion.Animate(_effect, amount, down ? 1 : near ? 0.76 : 0,
                TimeSpan.FromMilliseconds(down ? 155 : near ? 290 : 360), true, easing: SettingsSpring.Instance);
        }
        Join(_preview, PreviewDownProperty, SettingsStripEffect.LeftJoinProperty);
        Join(_undo, UndoDownProperty, SettingsStripEffect.RightJoinProperty);
    }

    internal void Sample(FrameworkElement content, Rect view)
    {
        // TranslatePoint already accounts for scrolling. Absolute VisualBrush
        // coordinates include the source's own layout offset once.
        view.Offset(VisualTreeHelper.GetOffset(content));
        _content.Viewbox = view;
        _content.Visual = content;
    }

    internal void ClearSource() => _content.Visual = null;

    internal void Deactivate()
    {
        ClearSource();
        if (_effect == null) return;
        GlassControlMotion.Cancel(_effect, SettingsStripEffect.LeftJoinProperty);
        GlassControlMotion.Cancel(_effect, SettingsStripEffect.RightJoinProperty);
        _effect = null;
        Effect = null;
        Visibility = Visibility.Hidden;
        _header.Resources.MergedDictionaries.Remove(_clear);
        BindingOperations.ClearBinding(this, PreviewDownProperty);
        BindingOperations.ClearBinding(this, UndoDownProperty);
        foreach (var button in new[] { _preview, _undo })
        {
            button.MouseEnter -= PointerChanged;
            button.MouseLeave -= PointerChanged;
            button.IsEnabledChanged -= Interaction;
        }
    }
}

internal sealed class SettingsStripEffect : ShaderEffect
{
    private static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty("Input", typeof(SettingsStripEffect), 0, SamplingMode.Bilinear);
    private static readonly DependencyProperty SizeProperty = Constant("StripSize", new Point(1, 1), 0);
    private static readonly DependencyProperty CentersProperty = Constant("Centers", new Point(), 1);
    internal static readonly DependencyProperty LeftJoinProperty = Constant("LeftJoin", 0d, 2);
    internal static readonly DependencyProperty RightJoinProperty = Constant("RightJoin", 0d, 3);
    private static readonly DependencyProperty TexelProperty = Constant("Texel", new Point(1, 1), 4);
    private static readonly PixelShader Shader = SettingsLensEffect.LoadShader("SettingsStrip");

    private static DependencyProperty Constant(string name, object initial, int slot) =>
        DependencyProperty.Register(name, initial.GetType(), typeof(SettingsStripEffect),
            new UIPropertyMetadata(initial, PixelShaderConstantCallback(slot)));

    internal SettingsStripEffect()
    {
        PixelShader = Shader;
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(LeftJoinProperty);
        UpdateShaderValue(RightJoinProperty);
    }

    internal void SetBounds(Size size, double trackEnd, double previewCenter)
    {
        SetValue(SizeProperty, new Point(size.Width, size.Height));
        SetValue(CentersProperty, new Point(trackEnd, previewCenter));
        SetValue(TexelProperty, new Point(1 / size.Width, 1 / size.Height));
    }
}
