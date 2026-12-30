using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Views.Pages;

namespace AFMediaBar.Views.Windows;

public partial class SettingsWindow
{
    // A single clock keeps the aperture, the page sample and the text reveal
    // together. Retarget the current position on a second press.
    private static readonly DependencyProperty SheetProgressProperty = DependencyProperty.Register(
        "SheetProgress", typeof(double), typeof(SettingsWindow), new PropertyMetadata(0d,
            (sender, change) => ((SettingsWindow)sender).PresentSheet((double)change.NewValue)));

    private readonly VisualBrush _sheetSource = new()
    {
        AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill
    };
    private const double SheetRadius = 32;
    private readonly RectangleGeometry _openingClip = new();

    private void ToggleAppearance(object sender, RoutedEventArgs e)
    {
        if (QuickSheet.IsVisible && QuickSheet.IsHitTestVisible)
        {
            CloseQuickSheet(animate: true);
            return;
        }

        SearchPopup.IsOpen = false;
        SyncQuickSheet(SettingsGlassPalette.ResolveAppDarkMode());
        QuickSheet.IsHitTestVisible = true;
        QuickSheet.Visibility = Visibility.Visible;
        QuickSheet.UpdateLayout();
        RefreshQuickGlass();
        if (_sheetSource.Visual != null)
        {
            PresentSheet((double)GetValue(SheetProgressProperty));
            GlassControlMotion.Animate(this, SheetProgressProperty, 1, TimeSpan.FromMilliseconds(380), true,
                easing: SettingsSpring.Instance);
        }
        QuickDark.Focus();
    }

    private void PresentSheet(double progress)
    {
        if (_sheetSource.Visual == null) return;
        var size = QuickSheet.RenderSize;
        var button = QuickAnchor.RenderSize;
        var delta = VisualTreeHelper.GetOffset(QuickAnchor) - VisualTreeHelper.GetOffset(QuickSheet);
        // The button sits above the sheet. Its right edge stays fixed through
        // the small overshoot and the controls appear only as the glass opens.
        SheetScale.CenterX = size.Width;
        SheetScale.CenterY = delta.Y * size.Height / (size.Height - button.Height);
        SheetScale.ScaleX = 1 + (button.Width / size.Width - 1) * (1 - progress);
        SheetScale.ScaleY = 1 + (button.Height / size.Height - 1) * (1 - progress);
        SetSheetContour(progress);
        QuickSheet.Opacity = Math.Clamp(progress * 3, 0, 1);
        SheetRows.Opacity = Math.Clamp((progress - 0.48) * 2.35, 0, 1);
        AlignSheetSample();
    }

    private void SetSheetContour(double progress)
    {
        // Counter the unequal scale on each axis. Only the face is clipped:
        // clipping its parent would cut off the entire shadow until the last frame.
        double t = Math.Clamp(progress, 0, 1);
        double radius = QuickAnchor.RenderSize.Height * 0.5 * (1 - t) + SheetRadius * t;
        double inset = SheetRim.StrokeThickness * 0.5;
        _openingClip.Rect = new Rect(QuickSheet.RenderSize);
        _openingClip.RadiusX = SheetShadow.RadiusX = radius / SheetScale.ScaleX;
        _openingClip.RadiusY = SheetShadow.RadiusY = radius / SheetScale.ScaleY;
        SheetRim.RadiusX = _openingClip.RadiusX - inset;
        SheetRim.RadiusY = _openingClip.RadiusY - inset;

        double strength = _lastPalette is { Dark: false } ? 0.16 : 0.27;
        SheetShadow.Opacity = _lastPalette is { Fallback: true } or { Glass: false } ? 0 : strength * t * t * (3 - 2 * t);
    }

    private void SyncQuickSheet(bool dark)
    {
        var appearance = SettingsManager.Current.Appearance;
        QuickGlass.IsChecked = appearance.SettingsGlassEnabled;
        var mode = appearance.ApplicationThemeMode;
        QuickFollow.IsChecked = mode == ApplicationThemeMode.Automatic;
        QuickDark.IsChecked = mode == ApplicationThemeMode.Automatic ? dark : mode == ApplicationThemeMode.Dark;
    }

    private void SetQuickGlass(object sender, RoutedEventArgs e)
    {
        var appearance = SettingsManager.Current.Appearance;
        SettingsManager.SetAppearanceSettings(appearance with { SettingsGlassEnabled = QuickGlass.IsChecked == true });
        RefreshGlass();
        // Re-enabling while open must not restart the reveal at the button.
        if (_sheetSource.Visual != null) SetValue(SheetProgressProperty, 1d);
    }

    private void SetQuickTheme(object sender, RoutedEventArgs e)
    {
        // An explicit dark/light selection leaves automatic mode. Turning off
        // system matching keeps the current appearance, including on a light OS.
        var mode = QuickThemeMode(sender == QuickFollow && QuickFollow.IsChecked == true, QuickDark.IsChecked == true);
        var appearance = SettingsManager.Current.Appearance;
        SettingsManager.SetAppearanceSettings(appearance with { ApplicationThemeMode = mode });
        SyncQuickSheet(SettingsGlassPalette.ResolveAppDarkMode());
    }

    internal static ApplicationThemeMode QuickThemeMode(bool follow, bool dark) =>
        follow ? ApplicationThemeMode.Automatic : dark ? ApplicationThemeMode.Dark : ApplicationThemeMode.Light;

    private void GoToTextSize(object sender, RoutedEventArgs e)
    {
        CloseQuickSheet();
        NavigateToSetting("Appearance.Row.MediaFontSize.Title");
    }

    private void GoToAppearance(object sender, RoutedEventArgs e)
    {
        CloseQuickSheet();
        Navigate(typeof(AppearancePage));
    }

    private void QuickKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        CloseQuickSheet(animate: true);
        QuickAppearance.Focus();
        e.Handled = true;
    }

    private SettingsGroupStrip? _sectionStrip;

    private void NavigationSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) UpdateSectionIndex();
        if (e.HeightChanged)
        {
            // Reserve the search field and group breaks first. Keep all nine destinations
            // reachable at the minimum height without shrinking their labels.
            double row = Math.Clamp(Math.Floor((e.NewSize.Height - 104) / Math.Max(1, RootNavigation.MenuItems.Count)), 32, 38);
            if (!Equals(RootNavigation.Resources["AfSettingsNavHeight"], row))
                RootNavigation.Resources["AfSettingsNavHeight"] = row;
        }
        QuickSizeChanged(sender, e);
    }

    private void UpdateSectionIndex()
    {
        if (RootNavigation.Template?.FindName("PageSections", RootNavigation) is not System.Windows.Controls.ItemsControl index)
            return;
        // Reserve the same editing width available at the smallest supported
        // window. Removing the source also removes narrow-window tab stops.
        index.ItemsSource = RootNavigation.ActualWidth - RootNavigation.OpenPaneLength >= 680
            ? _sectionStrip?.Groups : null;
    }

    private void QuickSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (QuickSheet.IsVisible) RefreshQuickGlass();
    }

    private void RefreshQuickGlass()
    {
        var size = QuickSheet.RenderSize;
        if (size.Width <= 0 || size.Height <= 0) return;
        SheetGlass.Clip = SheetContent.Clip = _openingClip;
        if (!SettingsOverlay.CanSample(QuickSheet))
        {
            ReleaseQuickGlass();
            return;
        }

        SetSheetContour(_sheetSource.Visual == null ? 1 : (double)GetValue(SheetProgressProperty));
        AlignSheetSample();
        _sheetSource.Visual = SettingsSurface;
        SheetSample.Background = _sheetSource;
        SheetPlate.Effect = new SettingsLensEffect(size, SheetRadius, lightSheet: _lastPalette is { Dark: false });
        SheetPlate.Visibility = Visibility.Visible;
    }

    private void AlignSheetSample()
    {
        // VisualBrush absolute coordinates include the source offset. Sample the
        // extra blur margin too, with the lens moving over a stationary page.
        var area = new Rect(QuickSheet.RenderSize);
        area.Inflate(-SheetSample.Margin.Left, -SheetSample.Margin.Top);
        var view = QuickSheet.TransformToVisual(SettingsSurface).TransformBounds(area);
        view.Offset(VisualTreeHelper.GetOffset(SettingsSurface));
        _sheetSource.Viewbox = view;
    }

    private void ReleaseQuickGlass()
    {
        _sheetSource.Visual = null;
        SheetSample.Background = null;
        SheetPlate.Effect = null;
        SheetPlate.Visibility = Visibility.Collapsed;
        GlassControlMotion.Cancel(this, SheetProgressProperty);
        SetValue(SheetProgressProperty, 0d);
        QuickSheet.Opacity = SheetRows.Opacity = 1;
        SheetScale.ScaleX = SheetScale.ScaleY = 1;
        SetSheetContour(1);
        if (!QuickSheet.IsHitTestVisible) QuickSheet.Visibility = Visibility.Collapsed;
    }

    private void CloseQuickSheet(bool animate = false)
    {
        if (QuickSheet.Visibility != Visibility.Visible) return;
        if (animate && _sheetSource.Visual != null)
        {
            // Release input immediately. Outside clicks and navigation always
            // dismiss synchronously, including during a reversal.
            QuickSheet.IsHitTestVisible = false;
            GlassControlMotion.Animate(this, SheetProgressProperty, 0, TimeSpan.FromMilliseconds(240), true,
                completed: () => CloseQuickSheet(), easing: SettingsSpring.Instance);
            return;
        }
        QuickSheet.Visibility = Visibility.Collapsed;
        ReleaseQuickGlass();
    }
}
