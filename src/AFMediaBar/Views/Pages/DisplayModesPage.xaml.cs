using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;
using AFMediaBar.Components;
using AFMediaBar.ViewModels.Pages;
using AFMediaBar.ViewModels.Windows;
using Wpf.Ui.Abstractions.Controls;

namespace AFMediaBar.Views.Pages;

/// <summary>显示模式设置页面。 / Display-mode settings page.</summary>
public partial class DisplayModesPage : INavigableView<DisplayModesViewModel>
{
    private static readonly Duration CapsulePreviewFadeDuration = TimeSpan.FromMilliseconds(200);

    // WPF invalidates system resources on the view's dispatcher without a static event holding the page.
    private static readonly DependencyProperty PreviewHighContrastProperty = DependencyProperty.Register(
        nameof(PreviewHighContrast), typeof(bool), typeof(DisplayModesPage), new PropertyMetadata(false, static (sender, _) =>
        {
            var page = (DisplayModesPage)sender;
            if (!page._isSubscribed) return;
            page.UpdateCapsuleBackgroundPreview(animate: false);
            page.RefreshCardSample();
        }));
    private bool PreviewHighContrast => (bool)GetValue(PreviewHighContrastProperty);

    private readonly StackPanel[] _modeSections;
    private readonly SliderGesture _sliderGesture = new();
    private readonly System.Windows.Threading.DispatcherTimer _wheelEnd = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private Slider? _wheelTarget;

    private void StopWheelEdit()
    {
        if (_wheelTarget == null) return;
        _wheelEnd.Stop();
        _wheelTarget = null;
        History.End();
    }
    private string _currentSectionName = string.Empty;
    private bool _isSubscribed;
    private SettingsPreviewState _previewState;
    private (ImageSource? Cover, FullPanelPresentationSettings Preferences, bool Contrast)? _sampleInput;
    private bool _syncingDesktopCardControls;
    private bool? _lastPreviewLightSurface;
    private (ImageSource? Artwork, bool Dark, FullPanelPresentationSettings Presentation, PlayerForegroundMode Ink, int Opacity, bool Follow)? _albumInput;
    private (Brush Backdrop, Brush Border, Brush Ink, Brush Bar, bool IsLightSurface, double Opacity) _albumSample;
    private (bool Dark, int Frost, string Solid, int Opacity, bool Contrast, PlayerForegroundMode Ink)? _materialInput;

    /// <summary>显示模式页视图模型。 / View model for the display-mode settings page.</summary>
    public DisplayModesViewModel ViewModel { get; }

    /// <summary>当前媒体与封面预览数据源。 / Live media and artwork preview source.</summary>
    public SettingsWindowViewModel Preview { get; }

    /// <summary>创建显示模式设置页面并绑定预览状态。 / Creates the display-mode settings page and binds the live preview state.</summary>
    public DisplayModesPage(DisplayModesViewModel viewModel, SettingsWindowViewModel preview)
    {
        ViewModel = viewModel;
        Preview = preview;
        DataContext = this;
        InitializeComponent();
        EditorLens.SetHeader(EditorHeader, TogglePreview, UndoEdit);
        PreviewLight.Background = PreviewBrush(CapsuleContrastPolicy.ReferenceTaskbar(false));
        PreviewDark.Background = PreviewBrush(CapsuleContrastPolicy.ReferenceTaskbar(true));
        WindowsThemeDetector.GetWindowsTheme(out _, out var systemTheme);
        (systemTheme == WindowsThemeDetector.ThemeMode.Dark ? PreviewDark : PreviewLight).IsChecked = true;
        SizeChanged += (_, e) =>
        {
            // Keep settings reachable when display scaling or the recovery banner reduces the viewport.
            CardPreview.FitPageHeight(e.NewSize.Height);
            SizePreviewTrack();
            FitPreview();
        };
        EditorHeader.SizeChanged += (_, _) => FitPreview();
        PreviewStage.SizeChanged += (_, _) => FitPreview();
        CardPreview.SizeChanged += (_, _) => FitPreview();
        PageScroll.PreviewGotKeyboardFocus += (_, _) => ReturnToSettings();
        PageScroll.ScrollChanged += KeepFocusedSettingVisible;
        PreviewMouseWheel += (_, _) =>
        {
            if (!_previewState.Temporary) return;
            if (PreviewStage.IsKeyboardFocusWithin || CardPreview.IsKeyboardFocusWithin)
                TogglePreview.Focus();
            ReturnToSettings();
        };
        HoverGroup.GotKeyboardFocus += (_, _) => HoverSample.IsChecked = true;
        IdleGroup.GotKeyboardFocus += (_, _) => IdleSample.IsChecked = true;
        _wheelEnd.Tick += (_, _) => StopWheelEdit();
        PageRoot.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.FocusedElement is not Slider slider || !slider.IsMouseOver || e.Delta == 0) return;
            if (_wheelTarget != slider) StopWheelEdit();
            _wheelTarget = slider;
            History.Begin(Scope);
            _wheelEnd.Stop();
            _wheelEnd.Start();
        };
        PageRoot.PreviewMouseDown += (_, _) => StopWheelEdit();
        PageRoot.PreviewKeyDown += (_, _) => StopWheelEdit();
        PageRoot.AddHandler(Keyboard.KeyUpEvent, new KeyEventHandler((_, e) =>
        {
            if (_sliderGesture.Release(SliderInputBehavior.ReleasedKey(e))) History.End();
        }), true);
        PageRoot.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, e) =>
        {
            if (e.OriginalSource is Thumb { TemplatedParent: Slider })
            {
                _sliderGesture.StartDrag();
                History.Begin(Scope);
            }
        }), true);
        PageRoot.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, e) =>
        {
            if (e.OriginalSource is Thumb { TemplatedParent: Slider } && _sliderGesture.FinishDrag())
                History.End();
        }), true);
        PageRoot.LostKeyboardFocus += (_, e) =>
        {
            if (e.OldFocus == _wheelTarget) StopWheelEdit();
            if (e.OldFocus is Slider && _sliderGesture.LoseFocus()) History.End();
        };

        // 用名字而不是页面里的字段声明顺序来配模式与分区，顺序变化时不会静默错配。
        // Sections are matched to modes by name rather than by declaration order, so reordering the page cannot
        // silently pair a mode with the wrong section.
        _modeSections = [TaskbarModeSection, FullPanelModeSection, DesktopCardModeSection];
    }

    private TaskBarMediaControl? _inkSource;

    private void RefreshInkReason(object? sender, EventArgs e)
    {
        if (_inkSource?.CurrentInk is not { } ink)
        {
            InkModeRow.SetResourceReference(SettingsRow.DescriptionProperty, "Loc.DisplayModes.Bar.NoPlayer");
            return;
        }
        InkModeRow.Description = Translations.Format("DisplayModes.Bar.Reason",
            Translations.Get(ink.Light ? "DisplayModes.Bar.Light" : "DisplayModes.Bar.Dark"),
            ColorHex.Format(ink.Color), Translations.Get("DisplayModes.Bar." + ink.Basis));
    }

    /// <summary>
    /// 页面首次加载时执行入场揭示，并跟随页面内模式的切换。
    ///
    /// 切换模式换的是整块内容，因此三件事必须一起做：分组标签条重建（否则会列出另一个模式的分组）、
    /// 新显示出来的分区重放一次入场揭示（否则内容瞬间替换）、各自保留上次滚动位置。
    /// Reveals the page on first load and follows in-page mode switches.
    ///
    /// A mode switch swaps the whole content block, so three things happen together: the group strip is rebuilt
    /// (or it would list the other mode's groups), the newly visible section replays its entrance reveal (or the
    /// content would simply snap), and the scroller restores the last position for this mode.
    /// </summary>
    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is Windows.SettingsWindow settings)
            settings.TrackSurfaceEdits(History);
        SettingsRevealAnimator.Play(sender as Panel);
        ApplyModeSection();
        UpdateEditorActions();
        if (!_isSubscribed)
        {
            SetResourceReference(PreviewHighContrastProperty, SystemParameters.HighContrastKey);
            _inkSource = Application.Current?.Windows.OfType<Windows.TaskbarWindow>()
                .FirstOrDefault(window => window.IsVisible)?.MediaControl;
            if (_inkSource != null) _inkSource.InkChanged += RefreshInkReason;
            RefreshInkReason(null, EventArgs.Empty);
            History.Edited += UpdateEditorActions;
            ViewModel.PropertyChanged += OnViewModelPropertyChanged;
            Preview.PropertyChanged += OnPreviewPropertyChanged;
            SettingsManager.TaskbarExperienceSettingsChanged += OnTaskbarExperienceSettingsChanged;
            SettingsManager.DesktopCardSettingsChanged += OnDesktopCardSettingsChanged;
            SettingsManager.SettingsChanged += OnSettingsChanged;
            SettingsManager.UserDefaultsChanged += DefaultsChanged;
            _isSubscribed = true;
        }

        SyncDesktopCardControls();
        RefreshPreviewTitle();
        ViewModel.SetPreviewTimeline(Preview.PreviewHasTimeline);
        RefreshPreviewParts();
        UpdateCapsuleBackgroundPreview(animate: false);
        UpdateCapsuleSolidSwatchSelection();
    }

    private void RestoreCapsule_Click(object sender, RoutedEventArgs e) => ViewModel.IsCapsuleEnabled = true;

    private void OpenPanelPreferences_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is { } settings)
            Application.Current.Windows.OfType<Windows.MainWindow>().FirstOrDefault()?.OpenPanelPreferencesFromSettings(settings);
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_isSubscribed)
            return;

        StopWheelEdit();
        ViewModel.DiscardSolidDraft();
        if (_inkSource != null) _inkSource.InkChanged -= RefreshInkReason;
        _inkSource = null;
        History.Edited -= UpdateEditorActions;
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        Preview.PropertyChanged -= OnPreviewPropertyChanged;
        SettingsManager.TaskbarExperienceSettingsChanged -= OnTaskbarExperienceSettingsChanged;
        SettingsManager.DesktopCardSettingsChanged -= OnDesktopCardSettingsChanged;
        SettingsManager.SettingsChanged -= OnSettingsChanged;
        SettingsManager.UserDefaultsChanged -= DefaultsChanged;
        EndSurfaceEdit();
        _previewState = _previewState.ReturnToSettings();
        CardPreview.ReleaseMedia();
        ReleaseCapsulePreviewMedia();
        _sampleInput = null;
        _albumInput = null;
        _albumSample = default;
        _isSubscribed = false;
        ClearValue(PreviewHighContrastProperty);
    }

    private void ReleaseCapsulePreviewMedia()
    {
        WidthPreviewAlbumBackdrop.BeginAnimation(UIElement.OpacityProperty, null);
        ApplyPreviewCover(PreviewCover, TrackVinyl, null, PreviewDark.IsChecked == true, PreviewHighContrast);
        PreviewTrackTitle.SetResourceReference(TextBlock.TextProperty, "Loc.Settings.Preview.Track");
        VerticalTrackTitle.SetResourceReference(TextBlock.TextProperty, "Loc.Settings.Preview.Track");
        VerticalTrackArtist.Text = string.Empty;
    }

    private void FixedWidthRow_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // When the focused control collapses, WPF falls back to the parent row. Let both
        // visibility bindings settle and forward focus only if the user is still here.
        if (sender is not SettingsRow row || e.OriginalSource != row) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (!row.IsKeyboardFocused) return;
            UIElement target = ViewModel.CanAdjustFixedTaskbarLength ? FixedWidthSlider : WidthPlacement;
            if (target.IsVisible) target.Focus();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DisplayModesViewModel.SelectedMode)
            or nameof(DisplayModesViewModel.IsTaskbarMode)
            or nameof(DisplayModesViewModel.IsFullPanelMode)
            or nameof(DisplayModesViewModel.IsDesktopCardMode)
            or nameof(DisplayModesViewModel.IsFloatingBallMode))
        {
            if (e.PropertyName == nameof(DisplayModesViewModel.SelectedMode))
            {
                ViewModel.DiscardSolidDraft();
                EndSurfaceEdit();
            }
            ApplyModeSection();
            UpdateEditorActions();
        }

        // RaiseExperience notifies the preview sizes once for the whole group.
        // Let a radius or color change reuse that pass rather than rebuilding per binding.
        if (e.PropertyName is nameof(DisplayModesViewModel.TaskbarWidthPreviewDip) or nameof(DisplayModesViewModel.PreviewTitleSize))
            RefreshPreviewParts();
        if (string.IsNullOrEmpty(e.PropertyName) ||
            e.PropertyName is nameof(DisplayModesViewModel.CapsuleBackgroundMode)
                or nameof(DisplayModesViewModel.UseSystemCapsuleStyle)
                or nameof(DisplayModesViewModel.CornerHidesBackground)
                or nameof(DisplayModesViewModel.TaskbarCornerEnabled)
                or nameof(DisplayModesViewModel.PreviewDirection)
                or nameof(DisplayModesViewModel.AutomaticInk)
                or nameof(DisplayModesViewModel.CapsuleFrostedIntensityPercent)
                or nameof(DisplayModesViewModel.CapsuleAlbumOpacityPercent)
                or nameof(DisplayModesViewModel.CapsuleSolidColorHex)
                or nameof(DisplayModesViewModel.DesktopSolidHex)
                or nameof(DisplayModesViewModel.CapsuleSolidOpacityPercent)
                or nameof(DisplayModesViewModel.CapsuleRimLightEnabled))
        {
            UpdateCapsuleBackgroundPreview(animate: true);
            UpdateCapsuleSolidSwatchSelection();
        }
    }

    private void UpdateCapsuleSolidSwatchSelection()
    {
        SelectSwatch(CapsuleSolidSwatchPanel, ViewModel.EffectiveSolidHex);
        SelectSwatch(DesktopSolidSwatches, ViewModel.DesktopSolidHex);
    }

    internal static void SelectSwatch(Panel? panel, string? hex)
    {
        if (panel is null) return;
        string? selected = ColorHex.TryParse(hex, out var color) ? ColorHex.Format(color) : null;
        foreach (var item in panel.Children)
            if (item is Button { CommandParameter: string value } button)
                Selector.SetIsSelected(button, string.Equals(selected, value, StringComparison.OrdinalIgnoreCase));
    }

    private void TogglePreview_Click(object sender, RoutedEventArgs e)
    {
        _previewState = _previewState.Toggle();
        UpdatePreviewVisibility();
    }

    private void FitPreview()
    {
        FrameworkElement preview = ViewModel.IsTaskbarMode ? PreviewStage : CardPreview;
        if (ActualHeight <= 0 || EditorHeader.DesiredSize.Height <= 0 || preview.DesiredSize.Height <= 0)
            return;

        var margin = PageScroll.Margin;
        var padding = PageScroll.Padding;
        double remaining = ActualHeight - EditorHeader.DesiredSize.Height - preview.DesiredSize.Height
            - margin.Top - margin.Bottom - padding.Top - padding.Bottom;
        var next = _previewState.Fit(remaining, preview.IsKeyboardFocusWithin);
        if (next == _previewState) return;
        _previewState = next;
        UpdatePreviewVisibility();
    }

    private void KeepFocusedSettingVisible(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource != PageScroll || e.ViewportHeightChange >= 0 ||
            Keyboard.FocusedElement is not FrameworkElement owner || !PageRoot.IsAncestorOf(owner))
            return;

        // 仅修正刚刚被裁掉的焦点，不把已手动滚走的内容拉回来。
        // Only restore a newly clipped control. Respect intentional scrolling away from the focus.
        double bottom = owner.TranslatePoint(new Point(0, owner.ActualHeight), PageScroll).Y;
        if (bottom > e.ViewportHeight && bottom <= e.ViewportHeight - e.ViewportHeightChange + 1)
            owner.BringIntoView();
    }

    private void ReturnToSettings()
    {
        if (!_previewState.Temporary) return;
        _previewState = _previewState.ReturnToSettings();
        UpdatePreviewVisibility();
        // 搜索定位在焦点切换后立即读取视口。 / Search reads the viewport immediately after focusing.
        PageScroll.UpdateLayout();
    }

    private void UpdatePreviewVisibility()
    {
        // 收起时仍能测量预览高度。 / Keep measuring the preview while the scroller spans both rows.
        var visibility = _previewState.Visible ? Visibility.Visible : Visibility.Hidden;
        PreviewStage.Visibility = ViewModel.IsTaskbarMode ? visibility : Visibility.Collapsed;
        CardPreview.Visibility = ViewModel.IsDesktopCardMode || ViewModel.IsFullPanelMode ? visibility : Visibility.Collapsed;
        Grid.SetRow(PageScroll, _previewState.Visible ? 2 : 1);
        Grid.SetRowSpan(PageScroll, _previewState.Visible ? 1 : 2);
        EditorLens.SetScrollSource(_previewState.Visible ? null : PageScroll);
        string action = _previewState.Visible ? "Loc.Settings.Preview.Collapse" : "Loc.Settings.Preview.Expand";
        TogglePreview.SetResourceReference(ToolTipProperty, action);
        TogglePreview.SetResourceReference(System.Windows.Automation.AutomationProperties.NameProperty, action);
        PreviewIcon.Symbol = _previewState.Visible ? Wpf.Ui.Controls.SymbolRegular.Eye24 : Wpf.Ui.Controls.SymbolRegular.EyeOff24;
        if (CardPreview.Visibility != Visibility.Visible)
        {
            CardPreview.ReleaseMedia();
            if (!ViewModel.IsFullPanelMode) _sampleInput = null;
        }
        RefreshCardSample();
    }

    private DesktopCardMaterial? _hoverMaterial;

    private void DesktopMaterials_Move(object sender, MouseEventArgs e)
    {
        if (!ViewModel.IsDesktopCardMode || !_previewState.Visible || e.LeftButton == MouseButtonState.Pressed)
            return;
        var choice = DesktopMaterials.Children.OfType<RadioButton>().FirstOrDefault(button => button.IsMouseOver);
        if (Enum.TryParse<DesktopCardMaterial>(choice?.Tag as string, out var material) && _hoverMaterial != material)
        {
            _hoverMaterial = material;
            RefreshCardSample();
        }
    }

    private void DesktopMaterials_Leave(object sender, MouseEventArgs e)
    {
        if (_hoverMaterial is null) return;
        _hoverMaterial = null;
        RefreshCardSample();
    }

    private void RefreshCardSample()
    {
        if (!ViewModel.IsFullPanelMode && !ViewModel.IsDesktopCardMode) return;
        var app = SettingsManager.Current;
        var desktop = _hoverMaterial is { } sample && DesktopMaterials.IsMouseOver
            ? app.DesktopCard with { Material = sample } : app.DesktopCard;
        var settings = ViewModel.IsDesktopCardMode
            ? desktop.ResolvePresentation(app.FullPanelPresentation) : app.FullPanelPresentation;
        if (ViewModel.IsFullPanelMode)
            PanelCoverRow.SetResourceReference(SettingsRow.DescriptionProperty, app.TaskbarExperience.FullPanel.MediaInfoVisible
                ? "Loc.Settings.Panel.CoverHint" : "Loc.Settings.Panel.CoverNeedsInfo");
        if (ViewModel.IsDesktopCardMode && !_previewState.Visible) return;

        var input = (Preview.PreviewArtwork, settings, SystemParameters.HighContrast);
        if (input != _sampleInput)
        {
            _sampleInput = input;
            var samples = PanelThemeSamples.Apply(this, Preview.PreviewArtwork, settings);
            SolidCardSwatch.Background = samples.Solid;
            SolidCardSwatchInk.Background = samples.Ink;
        }
        if (!_previewState.Visible) return;
        var layout = ViewModel.IsFullPanelMode
            ? CardPreviewLayout.ForPanel(app.TaskbarExperience.FullPanel, settings, app.TaskbarExperience.FullLayerEnabled)
            : CardPreviewLayout.ForDesktop(app.DesktopCard);
        CardPreview.Update(layout, settings.VisualTheme, SolidCardSwatch.Background, SolidCardSwatchInk.Background,
            Preview.PreviewArtwork, Preview.PreviewTitle, Preview.PreviewArtist,
            layout.Desktop ? desktop.BackgroundOpacity(SystemParameters.HighContrast) : 1,
            Resources[typeof(PanelThemeSamples)] as PanelThemeSamples);
    }

    private void OnPreviewPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(SettingsWindowViewModel.PreviewHasTimeline))
            ViewModel.SetPreviewTimeline(Preview.PreviewHasTimeline);
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName is nameof(SettingsWindowViewModel.PreviewTitle)
            or nameof(SettingsWindowViewModel.PreviewArtist))
            RefreshPreviewTitle();
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName is nameof(SettingsWindowViewModel.PreviewArtwork)
            or nameof(SettingsWindowViewModel.PreviewTitle) or nameof(SettingsWindowViewModel.PreviewArtist))
            RefreshCardSample();
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName is nameof(SettingsWindowViewModel.PreviewArtwork)
            or nameof(SettingsWindowViewModel.PreviewTitle))
            UpdateCapsuleBackgroundPreview(animate: true);
    }

    private void RefreshPreviewTitle()
    {
        if (Preview.PreviewTitle is { } title)
        {
            PreviewTrackTitle.Text = TaskBarMediaControl.ResolveHorizontalTitleText(title, Preview.PreviewArtist);
            VerticalTrackTitle.Text = title;
        }
        else
        {
            PreviewTrackTitle.SetResourceReference(TextBlock.TextProperty, "Loc.Settings.Preview.Track");
            VerticalTrackTitle.SetResourceReference(TextBlock.TextProperty, "Loc.Settings.Preview.Track");
        }
        VerticalTrackArtist.Text = Preview.PreviewArtist ?? string.Empty;
        RefreshVerticalArtist();
    }

    private void RefreshVerticalArtist()
    {
        VerticalTrackArtist.Visibility = ViewModel.PreviewDirection.TitleOnly || string.IsNullOrWhiteSpace(Preview.PreviewArtist)
            ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnTaskbarExperienceSettingsChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_isSubscribed) RefreshCapsuleBackgroundFromExternalChange();
            });
            return;
        }

        RefreshCapsuleBackgroundFromExternalChange();
    }

    private void RefreshCapsuleBackgroundFromExternalChange()
    {
        CapsuleBackgroundTransparentOption?.GetBindingExpression(RadioButton.IsCheckedProperty)?.UpdateTarget();
        CapsuleBackgroundFrostedOption?.GetBindingExpression(RadioButton.IsCheckedProperty)?.UpdateTarget();
        CapsuleBackgroundAlbumColorOption?.GetBindingExpression(RadioButton.IsCheckedProperty)?.UpdateTarget();
        CapsuleBackgroundSolidColorOption?.GetBindingExpression(RadioButton.IsCheckedProperty)?.UpdateTarget();
        UpdateCapsuleBackgroundPreview(animate: true);
    }

    private void OnCapsuleSolidColorLostFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        ViewModel.ValidateCapsuleSolidColor();

    private void OnCapsuleSolidColorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ViewModel.ValidateCapsuleSolidColor();
        e.Handled = true;
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            // A queued refresh can outlive the page. Dispatch once so every affected preview sees
            // the same subscription state, including the editor and the two cover samples.
            Dispatcher.BeginInvoke(() => OnSettingsChanged(null, e));
            return;
        }
        if (!_isSubscribed) return;

        UpdateEditorActions();
        if (e.PropertyName is nameof(AppSettings.LayoutOrientationMode) or nameof(AppSettings.LayoutThicknessScalePercent)
            or nameof(AppSettings.TaskbarBarEnabled) or nameof(AppSettings.QQMusicFavorite) or null)
            RefreshPreviewParts();
        if (e.ResetScope != null || e.PropertyName is nameof(AppSettings.TaskbarExperience)
            or nameof(AppSettings.DesktopCard) or nameof(AppSettings.FullPanelPresentation) or nameof(AppSettings.Appearance))
            RefreshCardSample();
        if (e.ResetScope != null || e.PropertyName is nameof(AppSettings.Appearance)
            or nameof(AppSettings.TaskbarExperience) or nameof(AppSettings.FullPanelPresentation))
            UpdateCapsuleBackgroundPreview(animate: e.PropertyName is nameof(AppSettings.TaskbarExperience));
    }

    // Use the same material rules as the large preview. Do not resample the album on slider or layout changes.
    private void RefreshMaterialSamples(bool dark, bool lightText)
    {
        var effectiveInk = SettingsManager.Current.TaskbarExperience.ResolveInkMode(SettingsManager.Current.Appearance.PlayerForegroundMode);
        var next = (dark, ViewModel.CapsuleFrostedIntensityPercent, CapsuleSolidColorHex: ViewModel.EffectiveSolidHex,
            ViewModel.CapsuleSolidOpacityPercent, HighContrast: PreviewHighContrast, PlayerForegroundMode: effectiveInk);
        if (next != _materialInput)
        {
            if (_materialInput?.Dark != dark || _materialInput?.Contrast != next.HighContrast)
                MaterialOptions.Resources["CapsuleSampleTaskbarBrush"] = PreviewTaskbar.Background;
            _materialInput = next;
            foreach (var sample in new[] { SampleTransparent, SampleFrosted, SampleAlbumColor, SampleSolidColor })
                sample.Visibility = next.HighContrast ? Visibility.Collapsed : Visibility.Visible;
            var frost = TaskBarMediaControl.ResolveFrostedCapsuleStyle(!lightText, next.CapsuleFrostedIntensityPercent, true, false);
            var solid = TaskBarMediaControl.ResolveSolidCapsuleStyle(next.CapsuleSolidColorHex, next.CapsuleSolidOpacityPercent, true, false, CapsuleContrastPolicy.ReferenceTaskbar(dark));
            static void SetSample(Control control, Color fill, Color edge, Color text)
            {
                control.Background = PreviewBrush(fill);
                control.BorderBrush = PreviewBrush(edge);
                control.Foreground = PreviewBrush(text);
            }
            var clear = lightText == dark ? Colors.Transparent
                : CapsuleContrastPolicy.ReferenceTaskbar(lightText) with { A = 224 };
            var plainInk = lightText ? Colors.White : CapsuleContrastPolicy.DarkText;
            SetSample(SampleTransparent, clear, CapsuleGlowPolicy.ResolveBorderGradientStops(true, true, false, dark).Mid, plainInk);
            SetSample(SampleFrosted, frost.MidFill, frost.BorderMid, plainInk);
            var ink = CapsuleContrastPolicy.SolidInk(solid.FillColor, CapsuleContrastPolicy.ReferenceTaskbar(dark), next.PlayerForegroundMode);
            SetSample(SampleSolidColor, solid.FillColor, solid.BorderStart, ink);
        }

        var album = (Preview.PreviewArtwork, dark, SettingsManager.Current.FullPanelPresentation,
            effectiveInk, ViewModel.CapsuleAlbumOpacityPercent, ViewModel.FollowAlbumInk);
        if (album != _albumInput)
        {
            _albumInput = album;
            _albumSample = CapsuleAlbumPreview.Create(album.PreviewArtwork, dark, album.CapsuleAlbumOpacityPercent);
            var thumbnail = _albumSample.Backdrop.Clone();
            thumbnail.Opacity = _albumSample.Opacity;
            thumbnail.Freeze();
            SampleAlbumColor.Background = thumbnail;
            SampleAlbumColor.BorderBrush = _albumSample.Border;
            SampleAlbumColor.Foreground = _albumSample.Ink;
        }
    }

    private void ChooseSampleBackdrop(object sender, RoutedEventArgs e)
    {
        if (_isSubscribed) UpdateCapsuleBackgroundPreview(animate: false);
    }

    private void ShowSelectedMaterial_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.CanShowCornerMaterial) return;
        if (sender is FrameworkElement { IsKeyboardFocused: true })
        {
            var selected = new[] { CapsuleBackgroundFrostedOption, CapsuleBackgroundAlbumColorOption,
                CapsuleBackgroundSolidColorOption, CapsuleBackgroundTransparentOption };
            selected.FirstOrDefault(item => item.IsChecked == true)?.Focus();
        }
        ViewModel.ShowSelectedCapsuleMaterial();
    }

    private void OpenInk_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is Windows.SettingsWindow settings)
            settings.NavigateToSetting("Appearance.Row.TextColor.Title");
    }

    private static SolidColorBrush PreviewBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private string _previewHintKey = "Loc.Settings.Edit.Hint";
    private bool _previewNeedsContrast;

    private CapsulePreviewLayout.HoverState? _hoverState;

    private void UpdatePreviewGuidance()
    {
        bool enabled = SettingsManager.Current.TaskbarBarEnabled;
        bool warn = enabled && _previewNeedsContrast && IdleSample.IsChecked != true &&
            (TextPart.Visibility == Visibility.Visible || VerticalTrackPart.Visibility == Visibility.Visible ||
             HoverPreview.Visibility == Visibility.Visible ||
             PlaybackPart.Visibility == Visibility.Visible || FavoritePart.Visibility == Visibility.Visible ||
             DevicePart.Visibility == Visibility.Visible || VolumePart.Visibility == Visibility.Visible);
        ContrastHint.Visibility = warn ? Visibility.Visible : Visibility.Collapsed;
        string? jump = _hoverState switch
        {
            CapsulePreviewLayout.HoverState.Off => "DisplayModes.Hover.Row.Enable.Title",
            CapsulePreviewLayout.HoverState.Vertical => "DisplayModes.Placement.Row.Orientation.Title",
            CapsulePreviewLayout.HoverState.Tight => "DisplayModes.Placement.Row.Position.Title",
            CapsulePreviewLayout.HoverState.Empty or CapsulePreviewLayout.HoverState.NoTimeline => "Common.PlayPause",
            _ => null
        };
        HoverAction.Visibility = enabled && !warn && jump != null ? Visibility.Visible : Visibility.Collapsed;
        if (jump != null)
        {
            HoverAction.Tag = jump;
            string action = _hoverState == CapsulePreviewLayout.HoverState.Off && HoverEntryPart.Visibility == Visibility.Visible
                ? "Loc.Settings.Preview.HoverEntryOnly" : "Loc.Settings.Preview.Hover" + _hoverState;
            HoverActionText.SetResourceReference(TextBlock.TextProperty, action);
            HoverAction.SetResourceReference(System.Windows.Automation.AutomationProperties.NameProperty, action);
        }
        PreviewHint.Visibility = enabled && !warn && jump == null ? Visibility.Visible : Visibility.Collapsed;
        RestoreCapsule.Visibility = !enabled ? Visibility.Visible : Visibility.Collapsed;
        string key = _previewHintKey;
        if (key == "Loc.Settings.Edit.Hint" && ViewModel.CanShowCornerMaterial && !PreviewHighContrast)
            key = "Loc.Settings.Preview.Corner";
        else if (key == "Loc.Settings.Edit.Hint" && ViewModel.IsAlbumCapsuleBackground &&
            Preview.PreviewArtwork is null && !PreviewHighContrast)
            key = Preview.PreviewTitle is null ? "Loc.Settings.Preview.DemoCover" : "Loc.Settings.Preview.WaitCover";
        PreviewHint.SetResourceReference(TextBlock.TextProperty, key);
    }

    // The idle launcher and a track without a cover use the same drawing. A real cover,
    // including one with transparent pixels, must never show grooves underneath it.
    internal static void ApplyPreviewCover(Border frame, VinylPlaceholder record, ImageSource? artwork,
        bool lightText, bool highContrast)
    {
        frame.BorderBrush = VinylPlaceholder.RimBrush(lightText, highContrast, artwork is not null);
        record.Visibility = artwork is null ? Visibility.Visible : Visibility.Collapsed;
        // The previous drawing can outlive its element while the page is cached off screen.
        if (frame.Background is ImageBrush previous)
        {
            if (artwork is not null && ReferenceEquals(previous.ImageSource, artwork)) return;
            if (!previous.IsFrozen) previous.ImageSource = null;
        }
        frame.Background = artwork is null ? null : new ImageBrush(artwork) { Stretch = Stretch.UniformToFill };
        if (artwork is null) record.ApplyAppearance(highContrast);
    }

    internal void RefreshSystemStylePreview()
    {
        if (_isSubscribed && ViewModel.UseSystemCapsuleStyle)
            UpdateCapsuleBackgroundPreview(animate: false);
    }

    private void SetPreviewShape(bool tall, bool system)
    {
        var bar = SettingsManager.Current.TaskbarExperience;
        bool docked = ViewModel.TaskbarCornerActive;
        var edges = new CapsuleOutline(docked, false, false, docked && bar.FillCornerHeight);
        var previewBar = bar with { ShapeRadius = bar.ShapeRadius * 70 / 36 };
        WidthPreview.CornerRadius = system ? new CornerRadius(10) :
            IdleSample.IsChecked == true || bar.Shape == CapsuleShape.Pill
                ? new CornerRadius(tall ? 16 : 35)
                : edges.Resolve(previewBar, tall ? 94 : 360, tall ? 146 : 70);
        WidthPreviewAlbumBackdrop.CornerRadius = WidthPreviewFrostedSheen.CornerRadius =
            WidthPreviewFrostedGrain.CornerRadius = CapsuleGlowPolicy.ResolveInnerCornerRadius(WidthPreview.CornerRadius);
    }

    /// <summary>
    /// 预览底色独立于应用主题，仅在本次设置窗口里生效。
    /// The simulated taskbar is independent of the application theme and scoped to this settings window.
    /// </summary>
    private void UpdateCapsuleBackgroundPreview(bool animate)
    {
        if (PreviewDark is null || SampleSolidColor is null || PreviewPlayed is null) return;
        bool highContrast = PreviewHighContrast;
        bool dark = PreviewDark.IsChecked == true;
        bool idle = IdleSample.IsChecked == true;
        bool hovered = HoverSample.IsChecked == true;
        var mode = SettingsManager.Current.TaskbarExperience.ResolveInkMode(SettingsManager.Current.Appearance.PlayerForegroundMode);
        bool lightText = mode switch
        {
            PlayerForegroundMode.DarkText => false,
            PlayerForegroundMode.LightText => true,
            _ => dark
        };
        // A saved preference alone cannot prove the target monitor has room.
        bool corner = ViewModel.CornerHidesBackground;
        bool system = ViewModel.UseSystemCapsuleStyle && !corner && !idle;
        SetPreviewShape(VerticalTrackPart.Visibility == Visibility.Visible, system);
        if (system) PreviewTrackTitle.FontFamily = TaskBarMediaControl.SystemTaskbarFont;
        else if (ReferenceEquals(PreviewTrackTitle.FontFamily, TaskBarMediaControl.SystemTaskbarFont))
            PreviewTrackTitle.SetResourceReference(TextBlock.FontFamilyProperty, "AppPlayerTextFontFamily");
        var bgMode = CapsulePreviewLayout.ResolveBackground(system ? CapsuleBackgroundMode.SolidColor : ViewModel.CapsuleBackgroundMode, idle, highContrast,
            hasSong: Preview.PreviewTitle is not null, hasArtwork: Preview.PreviewArtwork is not null, corner: corner);
        var surface = CapsuleContrastPolicy.ReferenceTaskbar(dark);
        // Move before collapsing the focused button, or WPF falls back to the page presenter.
        if (highContrast && (PreviewLight.IsKeyboardFocused || PreviewDark.IsKeyboardFocused))
            (idle ? IdleSample : hovered ? HoverSample : PlayingSample).Focus();
        SampleBackdrops.Visibility = highContrast ? Visibility.Collapsed : Visibility.Visible;
        PreviewTaskbar.Background = highContrast ? SystemColors.WindowBrush : dark ? PreviewDark.Background : PreviewLight.Background;
        EmptyPreviewLabel.Foreground = highContrast ? SystemColors.WindowTextBrush : dark ? Brushes.White : PreviewBrush(CapsuleContrastPolicy.DarkText);
        RefreshMaterialSamples(dark, lightText);

        WidthPreviewFrostedSheen.Visibility = WidthPreviewFrostedGrain.Visibility = Visibility.Collapsed;
        WidthPreview.Background = Brushes.Transparent;
        Brush fill = Brushes.Transparent;
        Brush edge = Brushes.Transparent;
        Brush text = highContrast ? SystemColors.WindowTextBrush : lightText ? Brushes.White : PreviewBrush(CapsuleContrastPolicy.DarkText);
        Brush bars = text;
        double opacity = 0;

        switch (bgMode)
        {
            case CapsuleBackgroundMode.FrostedGlass:
                var frost = TaskBarMediaControl.ResolveFrostedCapsuleStyle(!lightText,
                    ViewModel.CapsuleFrostedIntensityPercent, isPlaying: true, isHovered: hovered);
                fill = PreviewBrush(frost.MidFill);
                edge = new LinearGradientBrush(
                    new GradientStopCollection { new(frost.BorderStart, 0), new(frost.BorderMid, 0.5), new(frost.BorderEnd, 1) },
                    new Point(0, 0), new Point(1, 1));
                edge.Freeze();
                if (frost.SheenOpacity > 0.001)
                {
                    WidthPreviewFrostedSheen.Background = TaskBarMediaControl.CreateFrostedSheenBrush(!lightText);
                    WidthPreviewFrostedSheen.Opacity = frost.SheenOpacity;
                    WidthPreviewFrostedSheen.Visibility = Visibility.Visible;
                }
                BlueNoiseDitherBrush.Apply(WidthPreviewFrostedGrain, System.Windows.Controls.Border.BackgroundProperty, !lightText);
                WidthPreviewFrostedGrain.Opacity = frost.GrainOpacity;
                WidthPreviewFrostedGrain.Visibility = Visibility.Visible;
                opacity = 1;
                break;

            case CapsuleBackgroundMode.SolidColor when system:
                // Keep the light/dark simulator usable, independent of the active Windows mode.
                var style = App.CurrentTaskbarStyle with
                {
                    Theme = dark ? WindowsThemeDetector.ThemeMode.Dark : WindowsThemeDetector.ThemeMode.Light
                };
                fill = PreviewBrush(style.Fill(hovered));
                edge = PreviewBrush(style.Edge);
                text = PreviewBrush(style.Ink);
                bars = PreviewBrush(style.Progress);
                lightText = dark;
                opacity = 1;
                break;

            case CapsuleBackgroundMode.SolidColor:
                if (hovered)
                {
                    var solid = TaskBarMediaControl.ResolveSolidCapsuleStyle(ViewModel.EffectiveSolidHex,
                        ViewModel.CapsuleSolidOpacityPercent, true, true, CapsuleContrastPolicy.ReferenceTaskbar(dark));
                    fill = PreviewBrush(solid.FillColor);
                    edge = PreviewBrush(solid.BorderStart);
                    text = PreviewBrush(CapsuleContrastPolicy.SolidInk(solid.FillColor, CapsuleContrastPolicy.ReferenceTaskbar(dark), mode));
                }
                else
                {
                    fill = SampleSolidColor.Background;
                    edge = SampleSolidColor.BorderBrush;
                    text = SampleSolidColor.Foreground;
                }
                lightText = ((SolidColorBrush)text).Color == Colors.White;
                opacity = 1;
                break;

            case CapsuleBackgroundMode.AlbumColor:
                (fill, edge, text, bars, bool lightSurface, opacity) = _albumSample;
                lightText = !lightSurface;
                break;

            default:
                if (!highContrast && !idle && !corner)
                {
                    var stroke = CapsuleGlowPolicy.ResolveBorderGradientStops(true, true, hovered, dark).Mid;
                    edge = PreviewBrush(stroke);
                    // Forced white text on a light bar (or vice versa) gets a
                    // contrasting underlay, matching the live capsule.
                    if (lightText != dark)
                    {
                        fill = PreviewBrush(CapsuleContrastPolicy.ReferenceTaskbar(lightText));
                        opacity = 0.88;
                    }
                }
                break;
        }

        if (!system && !highContrast && ViewModel.CustomInk && ColorHex.TryParse(ViewModel.InkHex, out var custom))
            text = PreviewBrush(custom);
        // Solid and album surfaces can reverse the simulated taskbar's foreground.
        if (idle)
            ApplyPreviewCover(PreviewVinylRim, PreviewVinyl, null, lightText, highContrast);
        // Artwork can arrive later than the title without another layout notification.
        SetPreviewCoverRadius();
        ApplyPreviewCover(PreviewCover, TrackVinyl, Preview.PreviewArtwork, lightText, highContrast);
        if (!system && bgMode != CapsuleBackgroundMode.AlbumColor && text is SolidColorBrush ink)
            bars = highContrast ? text : PreviewBrush(PlayerForegroundPolicy.ToSpectrumForeground(ink.Color));
        WidthPreviewAlbumBackdrop.Background = fill;
        WidthPreview.BorderBrush = edge;
        PreviewPlayed.Background = bars;
        PreviewTrackTitle.Foreground = text;
        foreach (var bar in PreviewSpectrumBars.Children.OfType<Border>()) bar.Background = bars;
        bool canFade = animate && !highContrast && IsLoaded && SystemParameters.ClientAreaAnimation &&
                       _lastPreviewLightSurface == !lightText;
        _lastPreviewLightSurface = !lightText;
        AnimatePreviewBackdropOpacity(opacity, canFade);
        _previewNeedsContrast = !system && !idle && !highContrast && mode != PlayerForegroundMode.Automatic &&
            text is SolidColorBrush manual && NeedsContrastHint(manual.Color, fill, opacity, surface);
        UpdatePreviewGuidance();
    }

    private static bool NeedsContrastHint(Color ink, Brush fill, double opacity, Color surface)
    {
        bool IsFaint(Color pigment) => !CapsuleContrastPolicy.Legible(ink, pigment, surface, opacity);
        return fill switch
        {
            SolidColorBrush solid => IsFaint(solid.Color),
            GradientBrush gradient => gradient.GradientStops.Any(stop => IsFaint(stop.Color)),
            _ => false
        };
    }

    private void AnimatePreviewBackdropOpacity(double targetOpacity, bool animate)
    {
        if (!animate)
        {
            WidthPreviewAlbumBackdrop.BeginAnimation(UIElement.OpacityProperty, null);
            WidthPreviewAlbumBackdrop.Opacity = targetOpacity;
            return;
        }

        var animation = new DoubleAnimation(targetOpacity, CapsulePreviewFadeDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        WidthPreviewAlbumBackdrop.BeginAnimation(UIElement.OpacityProperty, animation);
    }

    /// <summary>切换分区时恢复各自的滚动位置。 / Restore the scroll position for each surface separately.</summary>
    private void ApplyModeSection()
    {
        Strip.Rebuild();
        UpdatePreviewVisibility();

        var visible = _modeSections.FirstOrDefault(section => section.Visibility == Visibility.Visible);
        if (visible is null || string.Equals(_currentSectionName, visible.Name, StringComparison.Ordinal))
        {
            return;
        }

        if (_currentSectionName.Length > 0)
            _scrollBySection[_currentSectionName] = PageScroll.VerticalOffset;
        _currentSectionName = visible.Name;
        // 重用已测量的预览不会再次触发 SizeChanged。 / A previously measured preview may not raise SizeChanged again.
        Dispatcher.InvokeAsync(() => { if (_isSubscribed) FitPreview(); }, System.Windows.Threading.DispatcherPriority.Loaded);
        SettingsRevealAnimator.Replay(visible);
        PageScroll.ScrollToVerticalOffset(_scrollBySection.GetValueOrDefault(visible.Name));
    }

    internal void RevealSurfacePicker()
    {
        if (EditorSurfacePicker.Children.OfType<RadioButton>().FirstOrDefault(x => x.IsChecked == true) is { } selected)
            Strip.RevealPicker(EditorSurfacePicker, selected);
    }

    /// <summary>
    /// 把页面切到指定模式分区，供搜索命中跳转使用。
    /// 模式选择是页面自己的状态，因此这个映射留在页面里，设置窗口不需要知道有哪些命令。
    /// Switches the page to the given mode section, for a search hit to land on.
    /// Mode selection is the page's own state, so the mapping lives here and the settings window never has to
    /// know which commands exist.
    /// </summary>
    /// <param name="mode">目标模式分区。/ Target mode section.</param>
    public void SelectMode(SettingsSearchMode mode)
    {
        switch (mode)
        {
            case SettingsSearchMode.FullPanel:
                ViewModel.SwitchToFullPanelModeCommand.Execute(null);
                break;
            case SettingsSearchMode.DesktopCard:
                ViewModel.SwitchToDesktopCardModeCommand.Execute(null);
                break;
            default:
                ViewModel.SwitchToTaskbarModeCommand.Execute(null);
                break;
        }
    }

    private void OnDesktopCardSettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() => { if (_isSubscribed) SyncDesktopCardControls(); });

    private void SyncDesktopCardControls()
    {
        if (DesktopCardOpenToggle is null || DesktopCardTopmostToggle is null || DesktopCardLyricsToggle is null)
            return;

        _syncingDesktopCardControls = true;
        try
        {
            var card = SettingsManager.Current.DesktopCard;
            DesktopCardOpenToggle.IsChecked = card.IsOpen;
            DesktopCardTopmostToggle.IsChecked = card.Topmost;
            DesktopCardLyricsToggle.IsChecked = card.LyricsVisible;
        }
        finally
        {
            _syncingDesktopCardControls = false;
        }
    }

    private void DesktopCardToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingDesktopCardControls)
            return;

        var current = SettingsManager.Current.DesktopCard;
        if (sender == DesktopCardOpenToggle)
            ViewModel.EditDesktop(current with { IsOpen = DesktopCardOpenToggle.IsChecked == true });
        else if (sender == DesktopCardTopmostToggle)
            ViewModel.EditDesktop(current with { Topmost = DesktopCardTopmostToggle.IsChecked == true });
        else if (sender == DesktopCardLyricsToggle)
            ViewModel.EditDesktop(current with { LyricsVisible = DesktopCardLyricsToggle.IsChecked == true });
    }

    private void DesktopCardResetPosButton_Click(object sender, RoutedEventArgs e)
    {
        var current = SettingsManager.Current.DesktopCard;
        ViewModel.EditDesktop(current with
        {
            Left = null,
            Top = null,
            Scale = DesktopCardSettings.DefaultScale,
            Size = DesktopCardSize.Medium
        });
    }

    private readonly Dictionary<string, double> _scrollBySection = new();
    private SurfaceEditHistory History => ViewModel.Edits;

    private SettingsResetScope Scope => ViewModel.SelectedMode switch
    {
        DisplayModeSelection.FullPanel => SettingsResetScope.FullPanel,
        DisplayModeSelection.DesktopCard => SettingsResetScope.DesktopCard,
        _ => SettingsResetScope.DisplayModes
    };

    private void OnPlayingOptionFocused(object sender, KeyboardFocusChangedEventArgs e) =>
        ShowPlayingOption(e.NewFocus);

    // 禁用项可能定位到已有焦点的总开关。 / A disabled row can redirect to an already focused master switch.
    private void EntryOption_Click(object sender, RoutedEventArgs e) => ShowPlayingOption(sender);

    private void ShowPlayingOption(object? option)
    {
        if (option == FullPanelEntryRow.Content || (option == FullLayerToggle && ViewModel.FullPanelEntryVisible))
            HoverSample.IsChecked = true;
        else
            PlayingSample.IsChecked = true;
    }

    private void ChooseSample(object sender, RoutedEventArgs e)
    {
        if (!_isSubscribed) return;
        RefreshPreviewParts();
        UpdateCapsuleBackgroundPreview(animate: false);
    }

    internal void ShowSampleFor(string group)
    {
        if (group == "Settings.Capsule.Idle") IdleSample.IsChecked = true;
        else if (group == "Common.HoverLayer") HoverSample.IsChecked = true;
        else if (group is "Settings.Capsule.Taskbar" or "Settings.Capsule.Progress" or "Settings.Capsule.Content" or "Settings.Capsule.Arrangement")
            PlayingSample.IsChecked = true;
    }

    private void SizePreviewTrack()
    {
        bool tall = VerticalTrackPart.Visibility == Visibility.Visible;
        WidthPreviewTrack.Height = ActualHeight switch
        {
            < 330 => tall ? 88 : 54,
            < 440 => tall ? 112 : 70,
            _ => tall ? 138 : 88
        };
    }

    private void SetPreviewCoverRadius()
    {
        double radius = ViewModel.RoundedCapsuleArtwork && Preview.PreviewArtwork is not null
            ? CapsuleOutline.ArtworkRadius * 70 / 36 : PreviewCover.Width / 2;
        if (double.IsFinite(radius)) PreviewCover.CornerRadius = new CornerRadius(radius);
    }

    private void RefreshPreviewParts()
    {
        var settings = SettingsManager.Current;
        var bar = settings.TaskbarExperience;
        double width = ViewModel.TaskbarWidthPreviewDip;
        var sample = ViewModel.CreateCapsulePreview(IdleSample.IsChecked == true);
        static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
        bool showDisc = sample.Parts.Contains(TaskbarRestComponent.Artwork);
        bool single = sample.Parts.Count == 1 && showDisc;
        bool fixedWidth = ViewModel.UsesFixedTaskbarLength && !sample.Vertical && !sample.Idle;
        // Include the preview margin and border. Reserve fixed widths for all three states.
        PreviewStage.ReserveStage(ViewModel.UsesFixedTaskbarLength && !sample.Vertical
            ? CapsulePreviewLayout.MaximumDisplayWidthDip + 22 : 0);
        double gap = TaskbarExperiencePolicy.ResolveSectionGap(bar.Density, bar.ComponentSpacingDip);
        bool hasText = sample.Parts.Contains(TaskbarRestComponent.MediaText);
        var orderedParts = sample.Parts.ToList();
        int textIndex = orderedParts.IndexOf(TaskbarRestComponent.MediaText);
        int coverIndex = orderedParts.IndexOf(TaskbarRestComponent.Artwork);
        bool beforeText = textIndex > 0;
        bool afterText = textIndex >= 0 && textIndex < sample.Parts.Count - 1;

        WidthPreview.Visibility = Show(sample.Parts.Count > 0);
        EmptyPreview.Visibility = Show(sample.Parts.Count == 0);
        bool tall = sample.Vertical && hasText;
        SetPreviewShape(tall, bar.UseSystemCapsuleStyle && !sample.Idle && !ViewModel.CornerHidesBackground);
        if (tall != (VerticalTrackPart.Visibility == Visibility.Visible))
        {
            VerticalTrackPart.Visibility = Show(tall);
            WidthPreview.Height = tall ? 146 : 70;
            Grid.SetColumnSpan(ArtPart, tall ? 7 : 1);
            Grid.SetColumnSpan(HoverEntryPart, tall ? 7 : 1);
            SizePreviewTrack();
        }
        if (tall)
        {
            RefreshVerticalArtist();
            // The miniature has two 19-DIP title lines and a fixed artist row.
            double scale = Math.Min(1.25, bar.MediaFontSizePercent / 100d);
            VerticalTrackTitle.FontSize = 12 * scale;
            VerticalTrackArtist.FontSize = 11 * scale;
        }
        WidthPreview.Width = tall ? 94 : sample.Vertical || (sample.Idle && single) ? 74 : sample.DisplayWidthDip;
        WidthPreview.MinWidth = sample.Idle || sample.Vertical ? 70 : fixedWidth ? 0 : sample.Trimmed ? 208 : 296;
        WidthPreview.MaxWidth = CapsulePreviewLayout.MaximumDisplayWidthDip;
        bool coverFirst = sample.Parts is [TaskbarRestComponent.Artwork, ..];
        bool coverLast = sample.Parts is [.., TaskbarRestComponent.Artwork];
        PreviewContent.Margin = tall || (!hasText && !sample.Idle) || single ? new Thickness(0)
            : new Thickness(coverFirst ? 8 : 18, 0, coverLast ? 8 : 18, 0);
        double disc = sample.Vertical || sample.Idle ? 54 : Math.Min(64, 54 * bar.CapsuleArtworkScalePercent / 100d);
        PreviewCover.Width = PreviewCover.Height = disc;
        SetPreviewCoverRadius();
        PreviewContent.HorizontalAlignment = !hasText ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        ArtPart.Visibility = Show(showDisc && !sample.Idle);
        NotePart.Visibility = Show(showDisc && sample.Idle);
        // 保留两种状态的共同宽度。 / Reserve the same title slot in both views so the cover and fixed buttons stay put.
        var hover = sample.Idle ? CapsulePreviewLayout.HoverState.Off
            : sample.ResolveHover(settings, Preview.PreviewHasTimeline, width, ViewModel.AvailableTaskbarLengthDip);
        _hoverState = HoverSample.IsChecked == true && sample.Parts.Count > 0 ? hover : null;
        // 密集组合先压缩示意图的留白，保留可点的图标。/ Compress illustrated gaps before shrinking click targets.
        if (hover == CapsulePreviewLayout.HoverState.Ready && sample.Parts.Count >= 5 && gap > 6)
            gap = 6 + (gap - 6) / 3;
        bool reveal = _hoverState == CapsulePreviewLayout.HoverState.Ready;
        bool progress = sample.ShowProgress && Preview.PreviewHasTimeline && !reveal;
        TextPart.Visibility = reveal ? Visibility.Hidden : Show(hasText && !tall);
        ProgressPart.Visibility = Show(progress);
        int railStart = tall ? 0 : Math.Max(0, textIndex);
        int railEnd = !tall && coverIndex > railStart ? coverIndex : PreviewContent.ColumnDefinitions.Count;
        Grid.SetColumn(ProgressPart, railStart);
        Grid.SetColumnSpan(ProgressPart, railEnd - railStart);
        ProgressPart.Margin = tall ? new Thickness(10, 0, 10, 0) : new Thickness(4, 0, 4, 0);
        HoverPreview.Visibility = reveal ? Visibility.Visible : hover == CapsulePreviewLayout.HoverState.Ready
            ? Visibility.Hidden : Visibility.Collapsed;
        HoverPreview.Margin = new Thickness(beforeText ? gap : 2, 0, afterText ? gap : 2, 0);
        var entry = ResolvePanelEntry(settings, sample, _hoverState != null);
        HoverEntryPart.Visibility = Show(entry.Visible);
        FullPanelEntryRow.SetResourceReference(SettingsRow.DescriptionProperty, "Loc." + entry.Description);
        if (hover == CapsulePreviewLayout.HoverState.Ready) ShowHoverParts(bar.HoverControls, gap);
        PreviewPrevious.Visibility = PreviewNext.Visibility = Show(!sample.PlayOnly);
        PreviewTrackTitle.Margin = new Thickness(beforeText ? gap + 3 : 2, 0, afterText ? gap + 3 : 2, 0);
        bool noRoom = sample.Trimmed && sample.Parts.Count == 0;
        _previewHintKey = sample switch
        {
            _ when reveal && bar.HoverControls.ProgressVisible && !Preview.PreviewHasTimeline => "Loc.Settings.Preview.HoverStream",
            _ when reveal => "Loc.Settings.Preview.HoverHint",
            _ when noRoom => "Loc.Settings.Preview.SpaceReturns",
            _ when tall => "Loc.Settings.Preview.VerticalWide",
            { Vertical: true, Idle: true } => "Loc.Settings.Preview.VerticalIdle",
            { Vertical: true } => "Loc.Settings.Preview.Vertical",
            { Trimmed: true } => "Loc.Settings.Preview.Trimmed",
            { IsRecordOnly: true } => "Loc.Settings.Preview.IdleRecordHint",
            { Idle: true } => "Loc.Settings.Preview.IdleHint",
            _ => "Loc.Settings.Edit.Hint"
        };
        UpdatePreviewContext(sample.Vertical, noRoom, sample.Idle);
        SpectrumPart.Visibility = Show(sample.Parts.Contains(TaskbarRestComponent.Spectrum));
        PlaybackPart.Visibility = Show(sample.Parts.Contains(TaskbarRestComponent.MediaControls));
        FavoritePart.Visibility = Show(sample.Parts.Contains(TaskbarRestComponent.Favorite));
        DevicePart.Visibility = Show(sample.Parts.Contains(TaskbarRestComponent.OutputDevice));
        VolumePart.Visibility = Show(sample.Parts.Contains(TaskbarRestComponent.Volume));
        UpdatePreviewGuidance();
        // The cover, text and optional buttons share one row. The hover layer
        // always replaces the text slot, wherever the listener placed it.
        for (int i = 0; i < PreviewContent.ColumnDefinitions.Count; i++)
            PreviewContent.ColumnDefinitions[i].Width = !sample.Vertical && i == textIndex
                ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        Grid.SetColumn(HoverEntryPart, tall ? 0 : Math.Max(0, textIndex));
        Grid.SetColumn(HoverPreview, Math.Max(0, textIndex));
        for (int slot = 0; slot < sample.Parts.Count; slot++)
        {
            Button? control = sample.Parts[slot] switch
            {
                TaskbarRestComponent.Artwork => sample.Idle ? NotePart : ArtPart,
                TaskbarRestComponent.MediaText => TextPart,
                TaskbarRestComponent.Spectrum => SpectrumPart,
                TaskbarRestComponent.MediaControls => PlaybackPart,
                TaskbarRestComponent.Favorite => FavoritePart,
                TaskbarRestComponent.OutputDevice => DevicePart,
                TaskbarRestComponent.Volume => VolumePart,
                _ => null
            };
            if (control is null) continue;
            bool afterIcon = slot > 0 && slot != textIndex && slot - 1 != textIndex;
            control.Margin = new Thickness(afterIcon ? gap : 0, tall && control == ArtPart ? 10 : 0,
                0, control == TextPart && progress ? 9 : 0);
            Grid.SetColumn(control, slot);
            KeyboardNavigation.SetTabIndex(control, slot);
        }
    }

    // 横杆能独立于悬停控件显示。用示例中的文字区判断，暂停或缺少歌名并不等于待机。
    // The handle works without the toolbar. A pause or missing title does not remove the text slot.
    internal static (bool Visible, string Description) ResolvePanelEntry(AppSettings settings, CapsulePreviewLayout sample, bool hovering)
    {
        var bar = settings.TaskbarExperience;
        if (!bar.FullLayerEnabled) return (false, "DisplayModes.Rest.Row.Entry.Disabled");
        if (!settings.TaskbarBarEnabled) return (false, "DisplayModes.Rest.Row.Entry.Hidden");
        if (sample.Idle) return (false, "DisplayModes.Rest.Row.Entry.Idle");
        if (!sample.Parts.Contains(TaskbarRestComponent.MediaText)) return (false, "DisplayModes.Rest.Row.Entry.NoText");
        return (hovering && bar.FullPanelEntryVisible,
            sample.Vertical ? "DisplayModes.Rest.Row.Entry.Vertical" : "DisplayModes.Rest.Row.Entry.Description");
    }

    // 预览按实际顺序排布，按钮只跳转到设置。/ These buttons edit the corresponding option without controlling playback.
    private void ShowHoverParts(TaskbarHoverControlsSettings controls, double gap)
    {
        bool first = true;
        void Place(Button button, bool show)
        {
            button.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) return;
            button.Margin = new Thickness(first ? 0 : gap, 0, 0, 0);
            first = false;
        }

        Place(HoverPreviousPart, controls.PreviousNextVisible);
        Place(HoverPlayPart, controls.PlayPauseVisible);
        Place(HoverNextPart, controls.PreviousNextVisible);
        Place(HoverDevicePart, controls.OutputDeviceVisible);
        Place(HoverVolumePart, controls.AudioControlVisible);
        HoverProgressPart.Width = controls.PreviousNextVisible ? 52 : 72;
        Place(HoverProgressPart, controls.ProgressVisible && Preview.PreviewHasTimeline);
    }

    private void HoverPreview_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key } && Window.GetWindow(this) is Windows.SettingsWindow window)
            window.NavigateToSetting(key, SettingsSearchMode.Taskbar);
    }

    private bool? _previewVertical;
    private bool _previewHasNoRoom;
    private bool _previewIdle;

    private void UpdatePreviewContext(bool vertical, bool noRoom, bool idle)
    {
        bool favoritesEnabled = SettingsManager.Current.QQMusicFavorite.Enabled;
        if (_previewVertical == vertical && _previewHasNoRoom == noRoom && _previewIdle == idle &&
            FavoriteToggle.IsEnabled == favoritesEnabled) return;
        FavoriteToggle.IsEnabled = favoritesEnabled;
        _previewVertical = vertical;
        _previewHasNoRoom = noRoom;
        _previewIdle = idle;
        static void Label(Button button, string key)
        {
            button.SetResourceReference(System.Windows.Automation.AutomationProperties.NameProperty, key);
            button.SetResourceReference(ToolTipProperty, key);
        }
        if (vertical)
            WidthModeRow.SetResourceReference(SettingsRow.DescriptionProperty, "Loc.Settings.Capsule.VerticalWidth");
        else
            WidthModeRow.ClearValue(SettingsRow.DescriptionProperty);
        RestContentGroup.SetResourceReference(SettingsGroup.DescriptionProperty,
            vertical ? "Loc.Settings.Capsule.VerticalContent" : "Loc.Search.DisplayModes.RestLayer.Description");
        SetContentHints(vertical, MediaAlignmentRow, PlaybackControlsRow, FavoriteRow, OutputDeviceRow, VolumeButtonRow);
        if (!favoritesEnabled)
            FavoriteRow.SetResourceReference(SettingsRow.DescriptionProperty, "Loc.DisplayModes.Rest.Row.Favorite.Disabled");
        RestArrangementGroup.SetResourceReference(SettingsGroup.DescriptionProperty,
            vertical ? "Loc.Settings.Capsule.VerticalOrder" : "Loc.Settings.Capsule.ArrangementHint");
        Label(ArtPart, vertical ? "Loc.DisplayModes.Placement.Row.Orientation.Title" : "Loc.DisplayModes.Rest.Row.HideArtwork.Title");
        Label(ProgressPart, vertical ? "Loc.DisplayModes.Rest.Row.Progress.Title" : "Loc.DisplayModes.Row.CapsuleProgressSeek.Title");
        Label(SpectrumPart, idle ? "Loc.Settings.Preview.IdleSpectrum" : "Loc.Media.Spectrum.Visible.Title");
        Label(PlaybackPart, idle ? "Loc.Settings.Preview.IdleControls" : "Loc.DisplayModes.Rest.Row.Controls.Title");
        Label(DevicePart, idle ? "Loc.Settings.Preview.IdleDevice" : "Loc.DisplayModes.Rest.Row.DeviceButton.Title");
        Label(VolumePart, idle ? "Loc.Settings.Preview.IdleVolume" : "Loc.DisplayModes.Rest.Row.VolumeButton.Title");
        string empty = noRoom ? "Loc.Settings.Preview.NoRoom" : vertical ? "Loc.Settings.Preview.VerticalEmpty" : "Loc.Settings.Preview.Empty";
        EmptyPreviewLabel.SetResourceReference(TextBlock.TextProperty, empty);
        EmptyPreview.SetResourceReference(System.Windows.Automation.AutomationProperties.NameProperty, empty);
        IdleGroup.SetResourceReference(SettingsGroup.DescriptionProperty,
            vertical ? "Loc.Settings.Preview.VerticalIdleOptions" : "Loc.Settings.Capsule.IdleHint");
        IdleNotice.SetResourceReference(SettingsCallout.TextProperty,
            vertical ? "Loc.Settings.Preview.VerticalIdleNotice" : "Loc.DisplayModes.Rest.Idle.Notice");
    }

    // 搜索会直接定位到行，组标题可能已滚出视口。 / Search can land below the group hint.
    internal static void SetContentHints(bool vertical, SettingsRow alignment, SettingsRow playback, SettingsRow favorite, SettingsRow device, SettingsRow volume)
    {
        alignment.SetResourceReference(SettingsRow.DescriptionProperty,
            vertical ? "Loc.DisplayModes.Rest.Row.Alignment.Vertical" : "Loc.DisplayModes.Rest.Row.Alignment.Description");
        playback.SetResourceReference(SettingsRow.DescriptionProperty,
            vertical ? "Loc.DisplayModes.Rest.Row.Controls.Vertical" : "Loc.DisplayModes.Rest.Row.Controls.Description");
        favorite.SetResourceReference(SettingsRow.DescriptionProperty,
            vertical ? "Loc.DisplayModes.Rest.Row.Favorite.Vertical" : "Loc.DisplayModes.Rest.Row.Favorite.Description");
        device.SetResourceReference(SettingsRow.DescriptionProperty,
            vertical ? "Loc.DisplayModes.Rest.Row.DeviceButton.Vertical" : "Loc.DisplayModes.Rest.Row.DeviceButton.Description");
        volume.SetResourceReference(SettingsRow.DescriptionProperty,
            vertical ? "Loc.DisplayModes.Rest.Row.VolumeButton.Vertical" : "Loc.DisplayModes.Rest.Row.VolumeButton.Description");
    }

    // 待机列表顺序固定，预览按用户排序。按组件定位，避免点击后落在另一个开关上。
    // Idle options have a fixed order while the preview can be reordered. Match by component.
    internal static TaskbarRestComponent? IdlePreviewTarget(string? tag, bool vertical) => tag switch
    {
        "note" => TaskbarRestComponent.Artwork,
        "idle" when vertical => TaskbarRestComponent.Artwork,
        "spectrum" => TaskbarRestComponent.Spectrum,
        "controls" => TaskbarRestComponent.MediaControls,
        "device" => TaskbarRestComponent.OutputDevice,
        "volume" => TaskbarRestComponent.Volume,
        _ => null
    };

    private bool FocusIdleOption(TaskbarRestComponent component)
    {
        var entry = ViewModel.IdleComponentEntries.FirstOrDefault(item => item.Component == component);
        if (entry is null) return false;
        IdleGroup.Expand();
        IdleGroup.UpdateLayout();
        if (IdleOptions.ItemContainerGenerator.ContainerFromItem(entry) is not ContentPresenter row ||
            row.ContentTemplate?.FindName("IdleComponentToggle", row) is not UIElement toggle || !toggle.Focus())
            return false;
        row.BringIntoView();
        return true;
    }

    private void PreviewPart_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement part || Window.GetWindow(this) is not Windows.SettingsWindow settings) return;
        if (part == WidthPlacement || part == EmptyPreview && _previewHasNoRoom)
        {
            settings.NavigateToSetting("DisplayModes.Placement.Row.Position.Title");
            return;
        }
        if (PreviewStage.IsAncestorOf(part))
        {
            if (IdleSample.IsChecked == true)
            {
                var target = IdlePreviewTarget(part.Tag as string, !ViewModel.CanHideCapsuleArtwork);
                if (target is null || !FocusIdleOption(target.Value))
                    settings.NavigateToSetting("Settings.Capsule.Idle");
                return;
            }
            if (!ViewModel.CanHideCapsuleArtwork && part != VerticalTrackPart)
            {
                settings.NavigateToSetting(part == ProgressPart
                    ? "DisplayModes.Rest.Row.Progress.Title" : "DisplayModes.Placement.Row.Orientation.Title", SettingsSearchMode.Taskbar);
                return;
            }
        }
        switch (part.Tag)
        {
            case "device": settings.NavigateToSetting("DisplayModes.Rest.Row.DeviceButton.Title"); break;
            case "volume": settings.NavigateToSetting("DisplayModes.Rest.Row.VolumeButton.Title"); break;
            case "favorite": settings.NavigateToSetting("DisplayModes.Rest.Row.Favorite.Title"); break;
            case "controls": settings.NavigateToSetting("DisplayModes.Rest.Row.Controls.Title"); break;
            case "art": settings.NavigateToSetting("DisplayModes.Rest.Row.HideArtwork.Title"); break;
            case "progress": settings.NavigateToSetting("DisplayModes.Row.CapsuleProgressSeek.Title"); break;
            case "text": settings.NavigateToSetting("Appearance.Row.MediaFontSize.Title"); break;
            case "spectrum": settings.NavigateToSetting("Media.Spectrum.Visible.Title"); break;
        }
    }

    private void OrderEntry_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ItemsControl list ||
            e.OriginalSource is not Button { DataContext: TaskbarRestComponentSettingItem entry } button) return;
        if (button.Name == "OrderVisibility")
        {
            if (entry.OrderSettingKey is { } key && Window.GetWindow(this) is Windows.SettingsWindow window)
                window.NavigateToSetting(key);
            return;
        }

        // 到达首尾时原方向已禁用，焦点留在同一项可操作的箭头上。
        // At either end keep focus on the same part's remaining available direction.
        Dispatcher.InvokeAsync(() =>
        {
            if (!list.IsVisible || list.ItemContainerGenerator.ContainerFromItem(entry) is not ContentPresenter row) return;
            string action = !entry.CanMoveUp ? "OrderDown" : !entry.CanMoveDown ? "OrderUp" : button.Name;
            if (row.ContentTemplate?.FindName(action, row) is Button { IsEnabled: true } next)
            {
                next.Focus();
                row.BringIntoView();
            }
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OpenTiming_Click(object sender, RoutedEventArgs e)
    {
        OpenPanelPreferences_Click(sender, e);
        var sheet = Application.Current.Windows.OfType<Windows.FullPanelPreferencesWindow>().FirstOrDefault(w => w.IsVisible);
        if (sheet is null) return;
        sheet.Dispatcher.InvokeAsync(() =>
        {
            if (sheet.IsVisible && sheet.FindName("LyricTimingControl") is FrameworkElement control)
            {
                control.BringIntoView();
                control.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    internal static bool IsEditorUndoKey(Key key, ModifierKeys modifiers, object source) =>
        key == Key.Z && modifiers == ModifierKeys.Control &&
        source is not System.Windows.Controls.Primitives.TextBoxBase and not PasswordBox;

    private void OnEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (UndoEdit.IsEnabled && IsEditorUndoKey(e.Key, Keyboard.Modifiers, e.OriginalSource))
        {
            if (!e.IsRepeat) UndoEdit_Click(this, e);
            e.Handled = true;
        }
    }

    // The thumb ends its own gesture, including capture cancellation. Clicking the track is
    // a single binding edit. A key release may belong to another shortcut or an old direction.
    internal sealed class SliderGesture
    {
        private Key _key;
        private bool _dragging;

        internal bool Press(Key key)
        {
            if (key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End))
                return false;
            _key = key;
            return true;
        }

        internal bool Release(Key key) => key != Key.None && _key == key && LoseFocus();

        internal bool LoseFocus()
        {
            bool held = _key != Key.None;
            _key = Key.None;
            return held && !_dragging;
        }

        internal void StartDrag() => _dragging = true;

        internal bool FinishDrag()
        {
            bool wasDragging = _dragging;
            _dragging = false;
            return wasDragging && _key == Key.None;
        }

        internal void Reset() => (_key, _dragging) = (Key.None, false);
    }

    private void OnSliderKeyDown(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat || e.OriginalSource is not Slider || !_sliderGesture.Press(e.Key)) return;
        History.Begin(Scope);
    }

    private void DefaultsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(ObserveEdit);

    private void EndSurfaceEdit()
    {
        StopWheelEdit();
        _sliderGesture.Reset();
        History.End();
        ResetNotice.Visibility = Visibility.Collapsed;
    }

    private void ObserveEdit()
    {
        if (!_isSubscribed) return;
        UpdateEditorActions();
    }

    private void UpdateEditorActions()
    {
        UndoEdit.IsEnabled = History.CanUndo(Scope);
        ResetEdit.IsEnabled = SettingsManager.CanReset(Scope);
    }

    internal static bool LostUndoTarget(Visual editorRoot, FrameworkElement previous, IInputElement? current) =>
        (!previous.IsVisible || !previous.IsEnabled) &&
        (current is null || current == previous || current is Visual container && container.IsAncestorOf(editorRoot));

    private void UndoEdit_Click(object sender, RoutedEventArgs e)
    {
        var scope = Scope;
        var previous = IsKeyboardFocusWithin ? Keyboard.FocusedElement as FrameworkElement : null;
        History.Undo(scope);
        UpdateEditorActions();
        if (previous is null) return;

        // 绑定生效后若原控件消失或禁用，接回落到滚动区或页面容器的焦点。
        // Wait for bindings to settle. Do not override an intentional focus or page change.
        Dispatcher.InvokeAsync(() =>
        {
            if (!IsLoaded || Scope != scope || Window.GetWindow(this)?.IsActive != true ||
                !LostUndoTarget(PageRoot, previous, Keyboard.FocusedElement)) return;
            if ((previous == FixedWidthSlider || previous == WidthPlacement) &&
                AutomaticWidthOption.IsVisible && AutomaticWidthOption.IsChecked == true)
                AutomaticWidthOption.Focus();
            else
                TogglePreview.Focus();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private async void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        ResetNotice.Visibility = Visibility.Collapsed;
        var plan = new SurfaceResetPlan(Scope);
        if (!await SettingsResetDialog.ConfirmSurfaceAsync(this, plan) || !IsLoaded || Scope != plan.Scope) return;
        bool restored = History.Reset(plan);
        if (!restored)
        {
            ResetNotice.Visibility = Visibility.Visible;
            ResetNotice.BringIntoView();
        }
        UpdateEditorActions();
        // 对话框会自行还原焦点，除非恢复了最后一项，原按钮已禁用。
        // The dialog returns focus to Reset unless restoring the final option disabled it.
        if (ResetEdit.IsEnabled || Window.GetWindow(this)?.IsActive != true) return;
        if (restored && UndoEdit.IsEnabled)
            UndoEdit.Focus();
        else if (!IsKeyboardFocusWithin)
            TogglePreview.Focus();
    }
}
