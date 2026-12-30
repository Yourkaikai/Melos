using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using AFMediaBar.Classes.Services;
using Wpf.Ui.Controls;
using RadioButton = System.Windows.Controls.RadioButton;

namespace AFMediaBar.Components;

/// <summary>
/// 在原生标签下移动选中块，滚动时让设置内容透过顶栏。
/// Moves the selection beneath native labels and refracts scrolled settings under the editor bar.
/// </summary>
public sealed class SettingsSelectionLens : Canvas
{
    private static readonly DependencyProperty FieldProperty = DependencyProperty.Register(
        "Field", typeof(Brush), typeof(SettingsSelectionLens), new PropertyMetadata(null,
            static (d, _) => ((SettingsSelectionLens)d).Schedule()));

    private readonly TranslateTransform _offset = new();
    private readonly Border _light = new();
    private readonly Border _cap = new() { BorderThickness = new Thickness(0.85) };
    private readonly Grid _lens = new() { Visibility = Visibility.Hidden };
    private readonly ResourceDictionary _clear = new();
    private static readonly DependencyProperty TravelProperty = DependencyProperty.Register(
        "Travel", typeof(double), typeof(SettingsSelectionLens), new PropertyMetadata(1d,
            static (d, e) => ((SettingsSelectionLens)d).Place((double)e.NewValue)));
    private readonly ScaleTransform _stretch = new();
    private Point _start, _destination;
    private Vector _initialStretch;
    private FrameworkElement? _root;
    private Grid? _track;
    private NavigationView? _navigation;
    private ItemsControl? _sections;
    private bool IsVertical => _navigation != null || _sections != null;
    private FrameworkElement? _selected;
    private ScrollViewer? _scroller;
    private ScrollViewer? _page;
    private SettingsScrollGlass? _glass;
    private DispatcherOperation? _pending;

    public SettingsSelectionLens()
    {
        IsHitTestVisible = false;
        _lens.RenderTransform = new TransformGroup { Children = { _stretch, _offset } };
        _lens.Children.Add(_light);
        _cap.SetResourceReference(Border.BackgroundProperty, "AfSettingsLensTintBrush");
        _cap.SetResourceReference(Border.BorderBrushProperty, "AfSettingsLensEdgeBrush");
        _lens.Children.Add(_cap);
        Children.Add(_lens);
        SetResourceReference(FieldProperty, "AfSettingsGlassFieldBrush");
        Loaded += Attach;
        Unloaded += Detach;
        IsVisibleChanged += (_, _) => Schedule();
        SizeChanged += Reflow;
    }

    private void Attach(object sender, RoutedEventArgs args)
    {
        if (_track != null || Parent is not Grid track ||
            Window.GetWindow(this)?.Content is not FrameworkElement root) return;

        _track = track;
        _root = root;
        if (_page != null) _page.ScrollChanged += PageScrolled;
        _navigation = TemplatedParent as NavigationView;
        if (_navigation != null)
        {
            _navigation.Navigated += Navigated;
            for (DependencyObject? v = track; v != null && v != _navigation; v = VisualTreeHelper.GetParent(v))
                if (v is ScrollViewer scroller)
                {
                    _scroller = scroller;
                    scroller.ScrollChanged += Scrolled;
                    break;
                }
        }
        else if (TemplatedParent is ItemsControl sections)
        {
            _sections = sections;
            Binding.AddTargetUpdatedHandler(track, SectionChanged);
        }
        else track.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler(Checked), true);

        // Scope the replacement to these choices only. Existing templates continue to
        // own focus, hover, badges and the native selection when the lens is disabled.
        foreach (var name in IsVertical
            ? new[] { "NavActiveFill", "NavActiveStroke" }
            : new[] { "GlassShadow", "Selection", "SelectionStroke" })
            _clear["AfSettings" + name + "Brush"] = Brushes.Transparent;
        root.SizeChanged += Reflow;
        HardwarePerformanceTierPolicy.TierChanged += TierChanged;
        RenderCapability.TierChanged += RendererChanged;
        SystemParameters.StaticPropertyChanged += SystemChanged;
        Schedule();
    }

    private void Detach(object sender, RoutedEventArgs args)
    {
        if (_track == null) return;
        if (_page != null) _page.ScrollChanged -= PageScrolled;
        HardwarePerformanceTierPolicy.TierChanged -= TierChanged;
        RenderCapability.TierChanged -= RendererChanged;
        SystemParameters.StaticPropertyChanged -= SystemChanged;
        _root!.SizeChanged -= Reflow;
        if (_scroller != null) _scroller.ScrollChanged -= Scrolled;
        if (_navigation != null) _navigation.Navigated -= Navigated;
        else if (_sections != null) Binding.RemoveTargetUpdatedHandler(_track, SectionChanged);
        else _track.RemoveHandler(ToggleButton.CheckedEvent, new RoutedEventHandler(Checked));
        _pending?.Abort();
        _pending = null;
        ResetLens();
        _track = null;
        _root = null;
        _scroller = null;
        _navigation = null;
        _sections = null;
    }

    private void Navigated(NavigationView sender, NavigatedEventArgs args) => Schedule();
    private void SectionChanged(object? sender, DataTransferEventArgs args) => Schedule();

    private FrameworkElement? ActiveSection()
    {
        // Keep the strip's own active group and keyboard focus independent.
        var item = _sections!.Items.OfType<SettingsGroupItem>().FirstOrDefault(group => group.IsActive);
        if (item == null || _sections.ItemContainerGenerator.ContainerFromItem(item) is not ContentPresenter slot ||
            VisualTreeHelper.GetChildrenCount(slot) == 0) return null;
        return VisualTreeHelper.GetChild(slot, 0) as ButtonBase;
    }
    internal void SetHeader(Grid header, ButtonBase preview, ButtonBase undo)
    {
        _glass = new SettingsScrollGlass(header, preview, undo);
        _cap.SetResourceReference(Border.BackgroundProperty, "AfSettingsEditorLensTintBrush");
        _cap.SetResourceReference(Border.BorderBrushProperty, "AfSettingsEditorLensEdgeBrush");
    }

    internal void SetScrollSource(ScrollViewer? page)
    {
        if (ReferenceEquals(_page, page)) return;
        if (_page != null && _track != null) _page.ScrollChanged -= PageScrolled;
        _glass?.ClearSource();
        _page = page;
        if (_page != null && _track != null) _page.ScrollChanged += PageScrolled;
        Schedule();
    }

    private void PageScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource == _page && _selected != null) RefreshGlass();
    }

    private void RefreshGlass()
    {
        if (_glass == null) return;
        if (_page is not { VerticalOffset: > 0, IsVisible: true, Content: FrameworkElement content } ||
            !IsVisible || ActualWidth <= 0 || ActualHeight <= 0 || _root?.IsAncestorOf(content) != true)
        {
            _glass?.ClearSource();
            return;
        }
        // The header has its own layout slot. Sample the continuation above the
        // viewport, never the ScrollViewer's clipped output or the header itself.
        var view = new Rect(_glass.TranslatePoint(default, content), _glass.RenderSize);
        if (view.Bottom <= 0 || view.Width <= 0 || view.Height <= 0) _glass.ClearSource();
        else _glass.Sample(content, view);
    }

    private void Checked(object sender, RoutedEventArgs args) => Schedule();
    private void Reflow(object sender, SizeChangedEventArgs args) => Schedule();
    private void Scrolled(object sender, ScrollChangedEventArgs args) => Schedule();
    private void RendererChanged(object? sender, EventArgs args) => Schedule();
    private void TierChanged(object? sender, HardwarePerformanceTierChangedEventArgs args) => Schedule();
    private void SystemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast))
            Schedule();
    }

    private void Schedule()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.InvokeAsync(Schedule); return; }
        if (_track == null || _pending != null) return;
        _pending = Dispatcher.InvokeAsync(Refresh, DispatcherPriority.Loaded);
    }

    private void ResetLens()
    {
        _glass?.Deactivate();
        if (_selected == null) return;
        GlassControlMotion.Cancel(this, TravelProperty);
        _light.Background = null;
        _light.Effect = null;
        _lens.Visibility = Visibility.Hidden;
        _track?.Resources.MergedDictionaries.Remove(_clear);
        _selected = null;
    }

    internal static bool SupportsLens(HardwarePerformanceTier tier, bool shaderAvailable) =>
        shaderAvailable && tier is HardwarePerformanceTier.Balanced or HardwarePerformanceTier.High;

    private void Refresh()
    {
        _pending = null;
        if (_root == null || _track == null) return;
        var choice = _navigation != null ? _navigation.SelectedItem as FrameworkElement
            : _sections != null ? ActiveSection()
            : _track.Children.OfType<UniformGrid>().SelectMany(grid => grid.Children.OfType<RadioButton>())
                .FirstOrDefault(button => button.IsChecked == true);
        var profile = MotionPolicy.ResolveCurrent();
        if (!IsVisible || _root.ActualWidth <= 0 || _root.ActualHeight <= 0 || choice is not { IsVisible: true, ActualWidth: > 16, ActualHeight: > 12 } ||
            !_track.IsAncestorOf(choice) || !_root.IsAncestorOf(this) ||
            GetValue(FieldProperty) is not DrawingBrush field || !profile.UseDecorativeEffects ||
            !SupportsLens(HardwarePerformanceTierPolicy.CurrentTier, RenderCapability.IsPixelShaderVersionSupported(2, 0)) ||
            (PresentationSource.FromVisual(this) as System.Windows.Interop.HwndSource)?.CompositionTarget?.RenderMode ==
                System.Windows.Interop.RenderMode.SoftwareOnly)
        {
            ResetLens();
            return;
        }

        var origin = choice.TranslatePoint(new Point(), this);
        Size size = choice.RenderSize;
        bool slide = _selected != null && _selected != choice &&
            Math.Abs(_lens.ActualWidth - size.Width) <= 1 && Math.Abs(_lens.ActualHeight - size.Height) <= 1;
        if (_selected == null || _lens.Width != size.Width || _lens.Height != size.Height)
        {
            double radius = IsVertical ? 15 : Math.Min(size.Width, size.Height) / 2;
            _stretch.CenterX = size.Width / 2;
            _stretch.CenterY = size.Height / 2;
            _lens.Width = size.Width;
            _lens.Height = size.Height;
            _cap.CornerRadius = new CornerRadius(radius);
            _lens.Clip = new RectangleGeometry(new Rect(size), radius, radius);
            _light.Effect = new SettingsLensEffect(size, radius);
        }

        var hover = IsVertical ? "AfSettingsNavActiveHoverFillBrush" : "AfSettingsSelectionHoverBrush";
        if (TryFindResource("AfSettingsHoverBrush") is Brush highlight && !ReferenceEquals(_clear[hover], highlight))
            _clear[hover] = highlight;
        if (_selected == null) _track.Resources.MergedDictionaries.Add(_clear);
        bool move = choice != _selected || _destination != origin;
        _selected = choice;
        _lens.Visibility = Visibility.Visible;
        _light.Background = field;
        _glass?.Activate();
        RefreshGlass();
        if (move) Move(origin, slide);
    }

    // A single interruptible progress clock drives travel and deformation.
    // Stretch only the surface along the path. Native text and hits never move.
    private void Move(Point destination, bool slide)
    {
        _start = new Point(_offset.X, _offset.Y);
        _initialStretch = new Vector(_stretch.ScaleX - 1, _stretch.ScaleY - 1);
        _destination = destination;
        if (slide)
            GlassControlMotion.Animate(this, TravelProperty, 0, TimeSpan.Zero, false);
        GlassControlMotion.Animate(this, TravelProperty, 1, TimeSpan.FromMilliseconds(365), slide,
            easing: SettingsSpring.Instance);
        if (!slide) Place(1);
    }

    private void Place(double progress)
    {
        Vector delta = _destination - _start;
        var (dx, sx) = TravelAxis(delta.X, _lens.Width, progress);
        var (dy, sy) = TravelAxis(delta.Y, _lens.Height, progress);
        _offset.X = _start.X + dx;
        _offset.Y = _start.Y + dy;
        _stretch.ScaleX = 1 + _initialStretch.X * (1 - progress) + sx - sy * 0.22;
        _stretch.ScaleY = 1 + _initialStretch.Y * (1 - progress) + sy - sx * 0.22;
    }

    internal static (double offset, double stretch) TravelAxis(double distance, double extent, double progress)
    {
        // Limit rebound in physical space, even if the user skips several tabs.
        double travel = progress <= 1 ? distance * progress :
            distance + 1.5 * Math.Tanh(distance * (progress - 1) / 1.5);
        double pulse = 4 * progress * (1 - progress);
        double strain = Math.Min(0.18, Math.Min(24, Math.Abs(distance) * 0.14) / extent);
        return (travel, strain * pulse);
    }
}

internal sealed class SettingsLensEffect : ShaderEffect
{
    private static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty("Input", typeof(SettingsLensEffect), 0, SamplingMode.Bilinear);
    private static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        "LensSize", typeof(Point), typeof(SettingsLensEffect), new UIPropertyMetadata(new Point(1, 1), PixelShaderConstantCallback(0)));
    private static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
        "Radius", typeof(double), typeof(SettingsLensEffect), new UIPropertyMetadata(1d, PixelShaderConstantCallback(1)));

    private static readonly DependencyProperty LightSheetProperty = DependencyProperty.Register(
        "LightSheet", typeof(double), typeof(SettingsLensEffect), new UIPropertyMetadata(0d, PixelShaderConstantCallback(2)));
    private static readonly PixelShader LensShader = LoadShader("SettingsLens");
    private static readonly PixelShader SheetShader = LoadShader("SettingsSheet");

    internal static PixelShader LoadShader(string name)
    {
        // Resolve the assembly resource even in a standalone, pre-Application WPF host.
        var path = new Uri($"/AFMediaBar;component/Resources/Shaders/{name}.ps", UriKind.Relative);
        using var stream = Application.GetResourceStream(path).Stream;
        var shader = new PixelShader();
        shader.SetStreamSource(stream);
        shader.Freeze();
        return shader;
    }

    internal SettingsLensEffect(Size size, double radius, bool? lightSheet = null)
    {
        PixelShader = lightSheet.HasValue ? SheetShader : LensShader;
        if (lightSheet.HasValue)
        {
            SetValue(LightSheetProperty, lightSheet.Value ? 1d : 0d);
            UpdateShaderValue(LightSheetProperty);
        }
        SetValue(SizeProperty, new Point(size.Width, size.Height));
        SetValue(RadiusProperty, radius);
        UpdateShaderValue(InputProperty);
        Freeze();
    }
}
