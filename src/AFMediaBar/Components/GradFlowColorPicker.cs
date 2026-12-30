using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;

namespace AFMediaBar.Components;

/// <summary>Native RGB/hex picker. It creates its popup on first use.</summary>
public sealed class GradFlowColorPicker : Button
{
    private static readonly string[] ChannelNames = ["R", "G", "B"];
    private readonly Border _swatch = new() { Width = 14, Height = 14, CornerRadius = new(4), BorderThickness = new(1), Margin = new(0, 0, 6, 0) };
    private readonly TextBlock _label = new() { FontSize = 11.5, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center };
    private Popup? _popup;
    internal bool IsEditing => _popup?.IsOpen == true;
    internal event Action? EditingStarted;
    internal event Action? EditingCanceled;
    private TextBox? _hex;
    private Slider[]? _channels;
    private Border? _preview;
    private TextBlock? _validation;
    private string? _openingHex;
    private bool _sync;

    public event EventHandler? ColorChanged;

    public static readonly DependencyProperty HexProperty = DependencyProperty.Register(
        nameof(Hex), typeof(string), typeof(GradFlowColorPicker),
        new FrameworkPropertyMetadata("#808080"));

    public string Hex
    {
        get => (string)GetValue(HexProperty);
        set => SetValue(HexProperty, value);
    }

    public bool UseSettingsPalette { get; set; }

    public GradFlowColorPicker()
    {
        _swatch.SetResourceReference(Border.BorderBrushProperty, "AfSettingsButtonHoverStrokeBrush");
        Loaded += (_, _) => Translations.LanguageChanged += OnLanguageChanged;
        Unloaded += (_, _) => Translations.LanguageChanged -= OnLanguageChanged;
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        row.Children.Add(_swatch);
        row.Children.Add(_label);
        Content = row;
        SetResourceReference(StyleProperty, "ActionButton");
        Padding = new(6, 9, 6, 9);
        Loaded += (_, _) => RefreshColor();
        Unloaded += (_, _) => DismissPopup();
        IsEnabledChanged += (_, _) => { if (!IsEnabled) DismissPopup(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) DismissPopup(); };
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(() =>
    {
        if (_validation?.Visibility == Visibility.Visible)
            SetHexValidation(Translations.Get("Panel.Preferences.Material.InvalidHex"));
    });

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property != HexProperty || _swatch is null) return;

        RefreshColor();
        if (!_sync) DismissPopup();
    }

    private void RefreshColor()
    {
        string hex = GradFlowMaterialSettings.NormalizeHex(Hex, "#808080");
        var brush = new SolidColorBrush(GradFlowMaterialSettings.ParseColor(hex));
        brush.Freeze();
        _swatch.Background = brush;
        if (_preview is not null) _preview.Background = brush;
        _label.Text = hex;
    }

    protected override void OnClick()
    {
        base.OnClick();
        if (_popup is null)
            BuildPopup();
        if (_popup!.IsOpen) return;

        _openingHex = Hex;
        EditingStarted?.Invoke();
        RefreshPopup();
        var motion = MotionPolicy.ResolveCurrent();
        if (UseSettingsPalette)
            motion = FullPanelPresentationPolicy.ResolveMotion(motion, SettingsManager.Current.FullPanelPresentation);
        _popup.PopupAnimation = motion.UseTransitions ? PopupAnimation.Fade : PopupAnimation.None;
        _popup.IsOpen = true;

        Dispatcher.InvokeAsync(() =>
        {
            if (_popup.IsOpen && _hex is { } hex)
            {
                hex.Focus();
                hex.SelectAll();
            }
        }, DispatcherPriority.Input);
    }

    internal void DismissPopup()
    {
        _openingHex = null;
        if (_popup is { IsOpen: true }) _popup.IsOpen = false;
    }

    internal bool ClosePopupOnEscape()
    {
        if (_popup is not { IsOpen: true }) return false;

        var openingHex = _openingHex;
        DismissPopup();
        if (openingHex is not null)
        {
            if (EditingCanceled is null) SetEditedColor(openingHex);
            else EditingCanceled();
        }
        Focus();
        return true;
    }

    private void ApplyAndClose()
    {
        if (!CommitHex()) return;

        DismissPopup();
        Focus();
    }

    private void BuildPopup()
    {
        var settingsOwner = UseSettingsPalette ? Window.GetWindow(this) : null;
        var body = new StackPanel();
        var input = new Grid();
        input.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        input.ColumnDefinitions.Add(new ColumnDefinition());
        _preview = new Border
        {
            Width = settingsOwner is null ? 36 : 64, Margin = new(0, 0, 8, 0), BorderThickness = new(1), CornerRadius = new(8),
            Background = _swatch.Background
        };
        _preview.SetResourceReference(Border.BorderBrushProperty, settingsOwner is null ? "AfSettingsPopupRimBrush" : "AfPanelHairlineBrush");
        input.Children.Add(_preview);
        _hex = new TextBox
        {
            MinHeight = 30,
            FontSize = 13,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        _hex.SetResourceReference(AutomationProperties.NameProperty, "Loc.Panel.Preferences.Material.Hex");
        _hex.TextChanged += (_, _) => SetHexValidation(null);
        _hex.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;

            ApplyAndClose();
            e.Handled = true;
        };
        body.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && ClosePopupOnEscape())
                e.Handled = true;
        };
        Grid.SetColumn(_hex, 1);
        input.Children.Add(_hex);
        body.Children.Add(input);

        _validation = new TextBlock { Margin = new(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        _validation.SetResourceReference(TextBlock.ForegroundProperty, "AfSettingsValidationBrush");
        AutomationProperties.SetLiveSetting(_validation, AutomationLiveSetting.Polite);
        body.Children.Add(_validation);

        _channels = new Slider[ChannelNames.Length];
        for (int i = 0; i < ChannelNames.Length; i++)
        {
            var row = new Grid { Margin = new(0, i == 0 ? 9 : 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new(22) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new(30) });
            var label = new TextBlock { Text = ChannelNames[i], VerticalAlignment = VerticalAlignment.Center };
            label.SetResourceReference(TextBlock.ForegroundProperty, "AfSettingsPopupTextBrush");
            row.Children.Add(label);

            var slider = new Slider { Minimum = 0, Maximum = 255, TickFrequency = 1, IsSnapToTickEnabled = true, Height = 26 };
            slider.SetResourceReference(StyleProperty, settingsOwner is null ? "HiFiSlider" : "PrefsSlider");
            slider.SetResourceReference(AutomationProperties.NameProperty, "Loc.Panel.Preferences.Material.Channel." + ChannelNames[i]);
            Grid.SetColumn(slider, 1);
            row.Children.Add(slider);
            _channels[i] = slider;
            slider.ValueChanged += (_, _) => CommitRgb();

            var value = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            value.SetResourceReference(TextBlock.ForegroundProperty, "AfSettingsPopupTextBrush");
            value.SetBinding(TextBlock.TextProperty, new Binding(nameof(Slider.Value)) { Source = slider, StringFormat = "{0:0}" });
            Grid.SetColumn(value, 2);
            row.Children.Add(value);
            body.Children.Add(row);
        }

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 8, 0, 0) };
        var cancel = new Button { MinWidth = 68, Margin = new(0, 0, 6, 0) };
        var apply = new Button { MinWidth = 68 };
        cancel.SetResourceReference(ContentProperty, "Loc.Common.Cancel");
        apply.SetResourceReference(ContentProperty, "Loc.Panel.Preferences.Material.ApplyColor");
        cancel.Click += (_, _) => ClosePopupOnEscape();
        apply.Click += (_, _) => ApplyAndClose();
        actions.Children.Add(cancel);
        actions.Children.Add(apply);
        body.Children.Add(actions);

        var shadow = new Border
        {
            CornerRadius = new(settingsOwner is null ? 12 : 22),
            SnapsToDevicePixels = false,
            IsHitTestVisible = false,
            Effect = SystemParameters.HighContrast ? null : new DropShadowEffect
            {
                BlurRadius = settingsOwner is null ? 20 : 24,
                Direction = 270,
                Opacity = settingsOwner is null ? 0.34 : 0.28,
                ShadowDepth = 6,
                Color = Colors.Black
            }
        };
        shadow.SetResourceReference(VisibilityProperty, "AfPopupShadowVisibility");
        shadow.SetResourceReference(Border.BackgroundProperty, "AfSettingsPlayerMenuSurfaceBrush");

        var border = new Border
        {
            Padding = new(14),
            Width = 260,
            CornerRadius = new(settingsOwner is null ? 12 : 22),
            BorderThickness = new(1),
            SnapsToDevicePixels = false,
            Child = body
        };
        TextOptions.SetTextFormattingMode(border, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(border, TextRenderingMode.Grayscale);
        TextOptions.SetTextHintingMode(border, TextHintingMode.Animated);
        border.SetResourceReference(Border.BackgroundProperty, "AfSettingsPlayerMenuSurfaceBrush");
        border.SetResourceReference(SettingsOverlay.MaterialProperty, "AfSettingsSheetBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "AfSettingsPopupRimBrush");
        border.SetResourceReference(TextElement.ForegroundProperty, "AfSettingsPopupTextBrush");

        var host = new Grid { Margin = new(10, 6, 10, 12) };
        host.Children.Add(shadow);
        host.Children.Add(border);

        if (settingsOwner is not null)
        {
            host.Resources.MergedDictionaries.Add(settingsOwner.Resources);
            host.SetResourceReference(TextElement.FontFamilyProperty, "AfSettingsTypeface");
            KeyboardNavigation.SetTabNavigation(body, KeyboardNavigationMode.Cycle);
            _hex.MinHeight = 34;
            _hex.Padding = new Thickness(10, 4, 10, 4);
            _hex.SetResourceReference(StyleProperty, "AfSettingsInputStyle");
            _hex.SetResourceReference(Control.BackgroundProperty, "AfPanelRecessedBrush");
            _hex.SetResourceReference(Control.BorderBrushProperty, "AfSettingsButtonStrokeBrush");
            _hex.SetResourceReference(FocusVisualStyleProperty, "AfSettingsFocusVisualStyle");
            cancel.SetResourceReference(StyleProperty, "ActionButton");
            apply.SetResourceReference(StyleProperty, "AccentActionButton");
        }
        else
        {
            host.Resources["HiFiSlider"] = FindResource("HiFiSlider");
        }

        _popup = new Popup
        {
            PlacementTarget = this,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
            Child = host,
            VerticalOffset = settingsOwner is null ? 2 : 4
        };
        _popup.Closed += (_, _) => _openingHex = null;
    }

    private void RefreshPopup()
    {
        if (_channels is null || _hex is null) return;

        _sync = true;
        var color = GradFlowMaterialSettings.ParseColor(Hex);
        _channels[0].Value = color.R;
        _channels[1].Value = color.G;
        _channels[2].Value = color.B;
        _hex.Text = Hex;
        UpdateChannelRamps(color);
        SetHexValidation(null);
        _sync = false;
    }

    private void CommitRgb()
    {
        if (_sync || _channels is null || _hex is null || _openingHex is null) return;

        string color = $"#{(int)_channels[0].Value:X2}{(int)_channels[1].Value:X2}{(int)_channels[2].Value:X2}";
        _hex.Text = color;
        UpdateChannelRamps(Color.FromRgb((byte)_channels[0].Value, (byte)_channels[1].Value, (byte)_channels[2].Value));
        SetEditedColor(color);
    }

    private void UpdateChannelRamps(Color selected)
    {
        if (!UseSettingsPalette || _channels is null) return;
        for (int i = 0; i < _channels.Length; i++)
        {
            var resources = _channels[i].Resources;
            if (SystemParameters.HighContrast)
            {
                resources.Remove("AfSettingsSliderTrackBrush");
                resources.Remove("AfSettingsSliderFillBrush");
                resources.Remove("AfPanelSliderFillBrush");
                resources.Remove("PrefsRampMarkerBrush");
                resources.Remove("PrefsRampRingBrush");
                continue;
            }
            var low = i switch
            {
                0 => selected with { R = 0 }, 1 => selected with { G = 0 }, _ => selected with { B = 0 }
            };
            var high = i switch
            {
                0 => selected with { R = 255 }, 1 => selected with { G = 255 }, _ => selected with { B = 255 }
            };
            if (resources["AfSettingsSliderTrackBrush"] is LinearGradientBrush old &&
                old.GradientStops[0].Color == low && old.GradientStops[1].Color == high) continue;
            var ramp = new LinearGradientBrush(low, high, 0);
            ramp.Freeze();
            resources["AfSettingsSliderTrackBrush"] = ramp;
            resources["AfSettingsSliderFillBrush"] = Brushes.Transparent;
            // An RGB ramp represents all colours at once. Only this editor
            // needs a visible sampling point on the otherwise unfilled rail.
            resources["AfPanelSliderFillBrush"] = Brushes.Transparent;
            resources["PrefsRampMarkerBrush"] = Brushes.White;
            resources["PrefsRampRingBrush"] = Brushes.DimGray;
        }
    }

    private bool CommitHex()
    {
        if (_hex is null || _sync || _openingHex is null) return false;

        string normalized = GradFlowMaterialSettings.NormalizeHex(_hex.Text, string.Empty);
        if (normalized.Length == 0)
        {
            SetHexValidation(Translations.Get("Panel.Preferences.Material.InvalidHex"));
            _hex.Focus();
            return false;
        }

        SetEditedColor(normalized);
        RefreshPopup();
        return true;
    }

    private void SetEditedColor(string color)
    {
        if (Hex == color) return;

        _sync = true;
        SetCurrentValue(HexProperty, color);
        _sync = false;
        ColorChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SetHexValidation(string? message)
    {
        if (_hex is null || _validation is null || Equals(_hex.ToolTip, message)) return;

        _hex.ToolTip = message;
        AutomationProperties.SetHelpText(_hex, message ?? string.Empty);
        if (UseSettingsPalette)
            _hex.SetResourceReference(BorderBrushProperty, message is null ? "AfSettingsStrokeBrush" : "AfSettingsValidationBrush");
        _validation.Text = message ?? string.Empty;
        _validation.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
