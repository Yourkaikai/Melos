using System.Windows.Input;
using System.Windows.Media;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;

namespace AFMediaBar.Views.Windows;

internal partial class FloatingCapsuleSettingsWindow : Window
{
    private readonly ResourceDictionary _settingsPalette = new();
    private readonly Action<int, int> _preview;
    private readonly Action _dock;
    private readonly (int Width, int Opacity) _initial;
    private bool _closing;
    private readonly Action<double, double>? _snap;
    private readonly bool _initialLock;

    internal FloatingCapsuleSettingsWindow(bool dark, Action<int, int> preview, Action dock,
        Action<double, double>? snap = null)
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            Wpf.Ui.Appearance.ApplicationThemeManager.Changed += OnFlyoutThemeChanged;
            SystemParameters.StaticPropertyChanged += OnFlyoutSystemChanged;
            SettingsManager.AppearanceSettingsChanged += OnFlyoutAppearanceChanged;
        };
        Unloaded += (_, _) =>
        {
            Wpf.Ui.Appearance.ApplicationThemeManager.Changed -= OnFlyoutThemeChanged;
            SystemParameters.StaticPropertyChanged -= OnFlyoutSystemChanged;
            SettingsManager.AppearanceSettingsChanged -= OnFlyoutAppearanceChanged;
        };
        _preview = preview;
        _dock = dock;
        SettingsOverlay.Register(_settingsPalette, Sheet);
        Resources.MergedDictionaries.Add(_settingsPalette);
        ApplyFlyoutPalette(dark);

        var settings = SettingsManager.Current.TaskbarExperience;
        _initial = (settings.FloatingCapsuleWidth, settings.FloatingCapsuleOpacityPercent);
        _snap = snap;
        _initialLock = settings.FloatingCapsuleLocked;
        LockSwitch.IsChecked = _initialLock;
        CornerOptions.IsEnabled = !_initialLock;
        LockSwitch.Checked += (_, _) => CornerOptions.IsEnabled = false;
        LockSwitch.Unchecked += (_, _) => CornerOptions.IsEnabled = true;
        var saved = settings.FloatingCapsulePosition;
        TopLeft.IsChecked = saved is { X: 0, Y: 0 };
        TopRight.IsChecked = saved is { X: 1, Y: 0 };
        BottomLeft.IsChecked = saved is { X: 0, Y: 1 };
        BottomRight.IsChecked = saved is null or { X: 1, Y: 1 };
        WidthSlider.Maximum = TaskbarExperienceSettings.MaximumFloatingCapsuleWidth;
        WidthSlider.Minimum = TaskbarExperienceSettings.MinimumFloatingCapsuleWidth;
        OpacitySlider.Minimum = TaskbarExperienceSettings.MinimumFloatingCapsuleOpacityPercent;
        WidthSlider.Value = _initial.Width;
        OpacitySlider.Value = _initial.Opacity;
        WidthSlider.ValueChanged += Preview;
        OpacitySlider.ValueChanged += Preview;
    }

    internal void ShowNextTo(TrayIconBounds bounds)
    {
        Opacity = 0;
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            if (IsVisible && !_closing) TaskbarPopupPlacement.PositionFlyout(this, Sheet, bounds, Width, double.PositiveInfinity, false, TaskbarEdge.Top);
        });
        Show();
        TaskbarPopupPlacement.PositionFlyout(this, Sheet, bounds, Width, double.PositiveInfinity, false, TaskbarEdge.Top);
        Opacity = 1;
        WidthSlider.Focus();
    }

    private void Preview(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        _preview((int)WidthSlider.Value, (int)OpacitySlider.Value);

    private void Snap_Click(object sender, RoutedEventArgs e)
    {
        if (LockSwitch.IsChecked == true) return;
        Close();
        _snap?.Invoke(sender == TopLeft || sender == BottomLeft ? 0 : 1,
            sender == TopLeft || sender == TopRight ? 0 : 1);
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        WidthSlider.Value = TaskbarExperienceSettings.DefaultFloatingCapsuleWidth;
        OpacitySlider.Value = 100;
        LockSwitch.IsChecked = false;
    }

    private void Dock_Click(object sender, RoutedEventArgs e)
    {
        Close();
        _dock();
    }

    private void Dismiss_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (!_closing && IsVisible) Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _closing = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        WidthSlider.ValueChanged -= Preview;
        OpacitySlider.ValueChanged -= Preview;
        base.OnClosed(e);

        // Commit once. Moving the thumb should not relayout every taskbar on each tick.
        int width = (int)WidthSlider.Value, opacity = (int)OpacitySlider.Value;
        bool locked = LockSwitch.IsChecked == true;
        if ((width, opacity) == _initial && locked == _initialLock) return;
        var current = SettingsManager.Current.TaskbarExperience;
        SettingsManager.SetTaskbarExperienceSettings(current with
        {
            FloatingCapsuleLocked = locked,
            FloatingCapsuleWidth = width,
            FloatingCapsuleOpacityPercent = opacity
        });
    }

    private void OnFlyoutAppearanceChanged(object? sender, AppearanceSettingsChangedEventArgs e) =>
        Dispatcher.InvokeAsync(RefreshFlyoutEffects);

    private void OnFlyoutThemeChanged(Wpf.Ui.Appearance.ApplicationTheme theme, System.Windows.Media.Color accent) =>
        Dispatcher.InvokeAsync(RefreshFlyoutEffects);

    private void OnFlyoutSystemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SystemParameters.HighContrast) or nameof(SystemParameters.ClientAreaAnimation))
            Dispatcher.InvokeAsync(RefreshFlyoutEffects);
    }

    private void RefreshFlyoutEffects()
    {
        if (!IsLoaded) return;
        bool dark = Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme() == Wpf.Ui.Appearance.ApplicationTheme.Dark;
        ApplyFlyoutPalette(dark);
    }

    private void ApplyFlyoutPalette(bool dark)
    {
        bool contrast = SystemParameters.HighContrast;
        var standard = new ResourceDictionary();
        SettingsGlassPalette.ApplyWorkspace(standard, dark ? Color.FromRgb(28, 29, 32) : Color.FromRgb(248, 248, 246),
            dark ? Colors.White : Colors.Black, dark, contrast);
        var layers = _settingsPalette.MergedDictionaries;
        layers.Clear();
        layers.Add(standard);
        layers.Add(SettingsGlassPalette.CreateFlyoutGlass(dark, contrast, SettingsManager.Current.Appearance.SettingsGlassEnabled));
    }
}
