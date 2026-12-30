using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Components;

/// <summary>
/// 仅取样浮层下方的 Melos 页面或播放器。 / Samples only the underlying Melos page or player.
/// </summary>
public static class SettingsOverlay
{
    // A weak reference in the local palette also crosses the NavigationView
    // page boundary and the Popup's separate presentation source.
    private const string SourceKey = "AfSettingsOverlaySource";
    private const double Padding = 24;

    internal static void Register(ResourceDictionary scope, FrameworkElement page)
    {
        scope[SourceKey] = new WeakReference<FrameworkElement>(page);
        scope["AfPopupTipRadius"] = new CornerRadius(13);
        scope["AfPopupMenuRadius"] = new CornerRadius(18);
        scope["AfPopupItemRadius"] = new CornerRadius(12);
        scope["AfSelectFaceRadius"] = new CornerRadius(14);
        scope["AfSelectOffsetX"] = 0d;
        scope["AfSelectOffsetY"] = 4d;
    }

    internal static bool CanSample(FrameworkElement face) =>
        !SystemParameters.HighContrast &&
        face.TryFindResource("AfSettingsGlassFieldBrush") is DrawingBrush &&
        MotionPolicy.ResolveCurrent().UseDecorativeEffects &&
        SettingsSelectionLens.SupportsLens(HardwarePerformanceTierPolicy.CurrentTier,
            RenderCapability.IsPixelShaderVersionSupported(2, 0)) &&
        PresentationSource.FromVisual(face) is System.Windows.Interop.HwndSource source &&
        source.CompositionTarget?.RenderMode != System.Windows.Interop.RenderMode.SoftwareOnly;

    public static readonly DependencyProperty MaterialProperty = DependencyProperty.RegisterAttached(
        "Material", typeof(Brush), typeof(SettingsOverlay), new PropertyMetadata(null, OnMaterialChanged));

    private static readonly DependencyProperty SessionProperty = DependencyProperty.RegisterAttached(
        "Session", typeof(OverlaySession), typeof(SettingsOverlay));

    public static Brush? GetMaterial(DependencyObject target) => (Brush?)target.GetValue(MaterialProperty);
    public static void SetMaterial(DependencyObject target, Brush? brush) => target.SetValue(MaterialProperty, brush);

    private static void OnMaterialChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        if (e.OldValue != null)
        {
            element.Loaded -= Show;
            element.Unloaded -= Hide;
            element.IsVisibleChanged -= OnVisibility;
            Release(element);
        }
        if (e.NewValue == null) return;
        element.Loaded += Show;
        element.Unloaded += Hide;
        element.IsVisibleChanged += OnVisibility;
        Open(element);
    }

    private static void Show(object sender, RoutedEventArgs e) => Open((FrameworkElement)sender);
    private static void Hide(object sender, RoutedEventArgs e) => Release((FrameworkElement)sender);

    private static void OnVisibility(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (args.NewValue is true) Open((FrameworkElement)sender);
        else Release((FrameworkElement)sender);
    }

    private static void Open(FrameworkElement face)
    {
        if (!face.IsLoaded || !face.IsVisible || face.GetValue(SessionProperty) != null ||
            GetMaterial(face) is not SolidColorBrush sheet ||
            face.TryFindResource(SourceKey) is not WeakReference<FrameworkElement> reference ||
            !reference.TryGetTarget(out var page) || !page.IsLoaded) return;

        // An independent settings window is the source for its own popups.
        // Its outer sheet can only look one level down, at its player owner.
        Window? floating = null;
        if (page == face)
        {
            floating = Window.GetWindow(face);
            if (floating?.Owner?.Content is not FrameworkElement { IsLoaded: true } player) return;
            page = player;
        }
        if (page == face || page.IsAncestorOf(face) || Window.GetWindow(page) is not { } window) return;

        // ContentDialog covers the host for modality. Its background is painted
        // on the smaller, centred border in the control template.
        FrameworkElement? area = face is Wpf.Ui.Controls.ContentDialog dialog ? DialogArea(dialog, dialog) : face;
        if (area != null) face.SetValue(SessionProperty, new OverlaySession(face, area, page, window, floating, sheet));
    }

    private static Border? DialogArea(DependencyObject root, Wpf.Ui.Controls.ContentDialog dialog)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Border border && border.TemplatedParent == dialog &&
                ReferenceEquals(border.Background, dialog.Background)) return border;
            if (child is not ContentPresenter && DialogArea(child, dialog) is { } found) return found;
        }
        return null;
    }

    private static void Release(FrameworkElement face)
    {
        if (face.GetValue(SessionProperty) is not OverlaySession session) return;
        face.ClearValue(SessionProperty);
        session.Dispose();
    }

    internal static Rect SampleBounds(Rect view, Size size, Vector sourceOffset)
    {
        // Both corners are already expressed in source DIPs. Scale the
        // pre-blur margin on mixed-DPI displays before adding the source offset.
        view.Inflate(Padding * view.Width / size.Width, Padding * view.Height / size.Height);
        view.Offset(sourceOffset);
        return view;
    }

    private sealed class OverlaySession : IDisposable
    {
        private readonly FrameworkElement _face;
        private readonly FrameworkElement _area;
        private readonly FrameworkElement _page;
        private readonly Window _window;
        private readonly Window? _floating;
        private readonly bool _light;
        private readonly DependencyProperty _background;
        private readonly VisualBrush _sample = new() { AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute };
        private readonly VisualBrush _fill = new() { AutoLayoutContent = false, Stretch = Stretch.Fill };
        private readonly Grid _plate;
        private readonly Grid _film;
        private DispatcherOperation? _scheduled;
        private bool _disposed;

        internal OverlaySession(FrameworkElement face, FrameworkElement area, FrameworkElement page, Window window,
            Window? floating, SolidColorBrush sheet)
        {
            _face = face;
            _area = area;
            _page = page;
            _window = window;
            _floating = floating;
            _light = sheet.Color.R > 127;
            _background = face is Border ? Border.BackgroundProperty : Control.BackgroundProperty;

            // Overscan before blurring so there is no dark seam at the edge.
            // Only the detached brush is filtered, never labels, input or QR codes.
            var pane = new Grid { Background = _light ? Brushes.White : Brushes.Black, ClipToBounds = true };
            pane.Children.Add(new Border
            {
                Margin = new Thickness(-Padding), Background = _sample,
                Effect = new BlurEffect { Radius = 24, RenderingBias = RenderingBias.Quality }
            });
            _plate = new Grid { Children = { pane } };
            _film = new Grid { Children = { _plate, new Border { Background = sheet, Opacity = 0.19 } } };
            area.SizeChanged += Changed;
            page.SizeChanged += Changed;
            page.IsVisibleChanged += PageVisibilityChanged;
            page.Unloaded += OwnerUnloaded;
            window.LocationChanged += Changed;
            window.DpiChanged += Changed;
            HardwarePerformanceTierPolicy.TierChanged += Changed;
            RenderCapability.TierChanged += Changed;
            SystemParameters.StaticPropertyChanged += SystemChanged;
            if (floating != null)
            {
                floating.LocationChanged += Changed;
                floating.DpiChanged += Changed;
            }
            Schedule();
        }

        private void Changed(object? sender, EventArgs e) => Schedule();
        private void PageVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => Schedule();
        private void OwnerUnloaded(object sender, RoutedEventArgs e) => Release(_face);

        private void SystemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast))
                Schedule();
        }

        private void Schedule()
        {
            if (!_face.Dispatcher.CheckAccess()) { _face.Dispatcher.InvokeAsync(Schedule); return; }
            if (_disposed) return;
            _scheduled ??= _face.Dispatcher.InvokeAsync(Align, DispatcherPriority.Loaded);
        }

        private void Align()
        {
            _scheduled = null;
            var size = _area.RenderSize;
            if (size.Width < 2 || size.Height < 2 || !_page.IsVisible || !CanSample(_face) ||
                PresentationSource.FromVisual(_area) == null || PresentationSource.FromVisual(_page) == null)
            {
                ClearSample();
                return;
            }

            // A popup can flip above its control or cross a DPI boundary. Use
            // actual client coordinates, not the requested placement offsets.
            var start = _page.PointFromScreen(_area.PointToScreen(default));
            var end = _page.PointFromScreen(_area.PointToScreen(new Point(size.Width, size.Height)));
            var view = new Rect(start, end);
            // In the usual side-by-side layout, disconnect even a playing
            // cover or a running progress indicator from this window.
            if (view.Width <= 0 || view.Height <= 0 || !view.IntersectsWith(new Rect(_page.RenderSize)))
            {
                ClearSample();
                return;
            }
            _sample.Viewbox = SampleBounds(view, size, VisualTreeHelper.GetOffset(_page));
            _sample.Visual = _page;
            if (_plate.Effect == null || _film.RenderSize != size)
            {
                double radius = ((CornerRadius)_area.GetValue(Border.CornerRadiusProperty)).TopLeft;
                _plate.Effect = new SettingsLensEffect(size, Math.Clamp(radius, 1, Math.Min(size.Width, size.Height) / 2), _light);
                _film.Measure(size);
                _film.Arrange(new Rect(size));
            }
            _fill.Visual = _film;
            if (!ReferenceEquals(_face.GetValue(_background), _fill))
                _face.SetCurrentValue(_background, _fill);
        }

        public void Dispose()
        {
            _disposed = true;
            _scheduled?.Abort();
            _area.SizeChanged -= Changed;
            _page.SizeChanged -= Changed;
            _page.IsVisibleChanged -= PageVisibilityChanged;
            _page.Unloaded -= OwnerUnloaded;
            _window.LocationChanged -= Changed;
            _window.DpiChanged -= Changed;
            HardwarePerformanceTierPolicy.TierChanged -= Changed;
            RenderCapability.TierChanged -= Changed;
            SystemParameters.StaticPropertyChanged -= SystemChanged;
            if (_floating != null)
            {
                _floating.LocationChanged -= Changed;
                _floating.DpiChanged -= Changed;
            }
            ClearSample();
        }

        private void ClearSample()
        {
            _sample.Visual = null;
            _plate.Effect = null;
            _fill.Visual = null;
            if (ReferenceEquals(_face.GetValue(_background), _fill))
                _face.InvalidateProperty(_background);
        }
    }
}
