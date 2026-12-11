using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Components;
using AFMediaBar.ViewModels.Pages;
using AFMediaBar.ViewModels.Windows;
using Wpf.Ui.Abstractions.Controls;

namespace AFMediaBar.Views.Pages;

/// <summary>显示模式设置页面。 / Display-mode settings page.</summary>
public partial class DisplayModesPage : INavigableView<DisplayModesViewModel>
{
    private static readonly Duration CapsulePreviewFadeDuration = TimeSpan.FromMilliseconds(200);

    private readonly StackPanel[] _modeSections;
    private string _currentSectionName = string.Empty;
    private bool _isSubscribed;
    private bool _syncingDesktopCardControls;
    private bool? _lastPreviewLightSurface;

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

        // 用名字而不是页面里的字段声明顺序来配模式与分区，顺序变化时不会静默错配。
        // Sections are matched to modes by name rather than by declaration order, so reordering the page cannot
        // silently pair a mode with the wrong section.
        _modeSections = [TaskbarModeSection, DynamicIslandModeSection, DesktopCardModeSection, FloatingBallModeSection];
    }

    /// <summary>
    /// 页面首次加载时执行入场揭示，并跟随页面内模式的切换。
    ///
    /// 切换模式换的是整块内容，因此三件事必须一起做：分组标签条重建（否则会列出另一个模式的分组）、
    /// 新显示出来的分区重放一次入场揭示（否则内容瞬间替换）、滚动回到顶部（否则会停在上一段内容的位置）。
    /// Reveals the page on first load and follows in-page mode switches.
    ///
    /// A mode switch swaps the whole content block, so three things happen together: the group strip is rebuilt
    /// (or it would list the other mode's groups), the newly visible section replays its entrance reveal (or the
    /// content would simply snap), and the scroller returns to the top (or it would land inside the previous
    /// content).
    /// </summary>
    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        SettingsRevealAnimator.Play(sender as Panel);
        ApplyModeSection();
        if (!_isSubscribed)
        {
            ViewModel.PropertyChanged += OnViewModelPropertyChanged;
            Preview.PropertyChanged += OnPreviewPropertyChanged;
            SettingsManager.TaskbarExperienceSettingsChanged += OnTaskbarExperienceSettingsChanged;
            SettingsManager.DesktopCardSettingsChanged += OnDesktopCardSettingsChanged;
            SettingsManager.SettingsChanged += OnSettingsChanged;
            _isSubscribed = true;
        }

        SyncDesktopCardControls();
        UpdateCapsuleBackgroundPreview(animate: false);
        UpdateCapsuleSolidSwatchSelection();
    }

    private void OpenPanelPreferences_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is { } settings)
            Application.Current.Windows.OfType<Windows.MainWindow>().FirstOrDefault()?.OpenPanelPreferencesFromSettings(settings);
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_isSubscribed)
            return;

        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        Preview.PropertyChanged -= OnPreviewPropertyChanged;
        SettingsManager.TaskbarExperienceSettingsChanged -= OnTaskbarExperienceSettingsChanged;
        SettingsManager.DesktopCardSettingsChanged -= OnDesktopCardSettingsChanged;
        SettingsManager.SettingsChanged -= OnSettingsChanged;
        _isSubscribed = false;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DisplayModesViewModel.SelectedMode)
            or nameof(DisplayModesViewModel.IsTaskbarMode)
            or nameof(DisplayModesViewModel.IsDynamicIslandMode)
            or nameof(DisplayModesViewModel.IsDesktopCardMode)
            or nameof(DisplayModesViewModel.IsFloatingBallMode))
        {
            ApplyModeSection();
        }

        if (string.IsNullOrEmpty(e.PropertyName) ||
            e.PropertyName is nameof(DisplayModesViewModel.CapsuleBackgroundMode)
                or nameof(DisplayModesViewModel.CapsuleFrostedIntensityPercent)
                or nameof(DisplayModesViewModel.CapsuleAlbumOpacityPercent)
                or nameof(DisplayModesViewModel.CapsuleSolidColorHex)
                or nameof(DisplayModesViewModel.CapsuleSolidOpacityPercent)
                or nameof(DisplayModesViewModel.CapsuleRimLightEnabled))
        {
            UpdateCapsuleBackgroundPreview(animate: true);
            UpdateCapsuleSolidSwatchSelection();
        }
    }

    private void UpdateCapsuleSolidSwatchSelection()
    {
        if (CapsuleSolidSwatchPanel is null)
            return;

        string activeHex = (ViewModel.CapsuleSolidColorHex ?? string.Empty).Trim();
        foreach (var child in CapsuleSolidSwatchPanel.Children)
        {
            if (child is System.Windows.Controls.Button { CommandParameter: string swatchHex } button)
            {
                button.Tag = string.Equals(swatchHex, activeHex, StringComparison.OrdinalIgnoreCase)
                    ? "Selected"
                    : null;
            }
        }
    }

    private void OnPreviewPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) ||
            e.PropertyName is nameof(SettingsWindowViewModel.PreviewArtwork))
        {
            UpdateCapsuleBackgroundPreview(animate: true);
        }
    }

    private void OnTaskbarExperienceSettingsChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => RefreshCapsuleBackgroundFromExternalChange());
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
        if (e.ResetScope is null &&
            e.PropertyName is not (nameof(AppSettings.Appearance) or nameof(AppSettings.TaskbarExperience) or nameof(AppSettings.FullPanelPresentation)))
        {
            return;
        }

        bool animate = e.PropertyName is nameof(AppSettings.TaskbarExperience);
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => UpdateCapsuleBackgroundPreview(animate));
            return;
        }

        UpdateCapsuleBackgroundPreview(animate);
    }

    /// <summary>
    /// 根据当前胶囊背景模式与实时封面更新顶部预览胶囊的底色、描边、文字对比度与频谱色。
    /// Updates the live preview capsule's backdrop, border, ink contrast, and spectrum tint from the active background mode and artwork.
    /// </summary>
    private void UpdateCapsuleBackgroundPreview(bool animate)
    {
        if (WidthPreviewAlbumBackdrop is null || WidthPreview is null ||
            PreviewTrackTitle is null || PreviewTrackArtist is null || PreviewSpectrumBars is null)
        {
            return;
        }

        var bgMode = ViewModel.CapsuleBackgroundMode;
        bool useAlbumColor = bgMode == CapsuleBackgroundMode.AlbumColor && !SystemParameters.HighContrast;
        bool useSolidColor = bgMode == CapsuleBackgroundMode.SolidColor && !SystemParameters.HighContrast;
        bool useFrostedGlass = bgMode == CapsuleBackgroundMode.FrostedGlass && !SystemParameters.HighContrast;
        bool appIsDark = SettingsGlassPalette.ResolveAppDarkMode();

        if (!useFrostedGlass)
        {
            if (WidthPreviewFrostedSheen is not null)
            {
                WidthPreviewFrostedSheen.Visibility = Visibility.Collapsed;
                WidthPreviewFrostedSheen.Opacity = 0;
            }
            if (WidthPreviewFrostedGrain is not null)
            {
                WidthPreviewFrostedGrain.Visibility = Visibility.Collapsed;
                WidthPreviewFrostedGrain.Opacity = 0;
            }
        }

        if (useFrostedGlass)
        {
            var frosted = TaskBarMediaControl.ResolveFrostedCapsuleStyle(
                isLightSurface: !appIsDark,
                ViewModel.CapsuleFrostedIntensityPercent,
                isPlaying: true,
                isHovered: false);
            bool effectiveLightSurface = frosted.IsLightSurface;
            bool canFadeFrosted = animate && IsLoaded && SystemParameters.ClientAreaAnimation &&
                                  (_lastPreviewLightSurface is null || _lastPreviewLightSurface == effectiveLightSurface);
            _lastPreviewLightSurface = effectiveLightSurface;

            var frostedBg = new SolidColorBrush(frosted.MidFill);
            frostedBg.Freeze();
            var frostedBorder = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(frosted.BorderStart, 0.0),
                    new(frosted.BorderMid, 0.48),
                    new(frosted.BorderEnd, 1.0)
                },
                new Point(0, 0),
                new Point(1, 1));
            frostedBorder.Freeze();

            var inkColor = effectiveLightSurface ? Color.FromRgb(0x16, 0x1C, 0x22) : Color.FromRgb(0xFA, 0xFC, 0xFF);
            var inkBrush = new SolidColorBrush(inkColor);
            inkBrush.Freeze();
            var frostedBarBrush = new SolidColorBrush(Color.FromArgb(0xCC, inkColor.R, inkColor.G, inkColor.B));
            frostedBarBrush.Freeze();

            WidthPreview.Background = Brushes.Transparent;
            WidthPreviewAlbumBackdrop.Background = frostedBg;
            if (WidthPreviewFrostedSheen is not null)
            {
                if (frosted.SheenOpacity <= 0.001)
                {
                    WidthPreviewFrostedSheen.Visibility = Visibility.Collapsed;
                    WidthPreviewFrostedSheen.Opacity = 0;
                }
                else
                {
                    WidthPreviewFrostedSheen.Background = TaskBarMediaControl.CreateFrostedSheenBrush(effectiveLightSurface);
                    WidthPreviewFrostedSheen.Opacity = frosted.SheenOpacity;
                    WidthPreviewFrostedSheen.Visibility = Visibility.Visible;
                }
            }
            if (WidthPreviewFrostedGrain is not null)
            {
                WidthPreviewFrostedGrain.Background = effectiveLightSurface ? BlueNoiseDitherBrush.LightSurface : BlueNoiseDitherBrush.DarkSurface;
                WidthPreviewFrostedGrain.Opacity = frosted.GrainOpacity;
                WidthPreviewFrostedGrain.Visibility = Visibility.Visible;
            }
            WidthPreview.BorderBrush = frostedBorder;
            PreviewTrackTitle.Foreground = inkBrush;
            PreviewTrackArtist.Foreground = inkBrush;
            foreach (var bar in PreviewSpectrumBars.Children.OfType<Border>())
            {
                bar.Background = frostedBarBrush;
            }

            AnimatePreviewBackdropOpacity(1.0, canFadeFrosted);
            return;
        }

        if (useSolidColor)
        {
            int solidOpacity = ViewModel.CapsuleSolidOpacityPercent;
            var solid = TaskBarMediaControl.ResolveSolidCapsuleStyle(
                ViewModel.CapsuleSolidColorHex,
                solidOpacity,
                isPlaying: true,
                isHovered: false);
            bool effectiveLightSurface = solidOpacity >= 45 ? solid.IsLightSurface : !appIsDark;
            bool canFadeSolid = animate && IsLoaded && SystemParameters.ClientAreaAnimation &&
                                (_lastPreviewLightSurface is null || _lastPreviewLightSurface == effectiveLightSurface);
            _lastPreviewLightSurface = effectiveLightSurface;

            var solidBg = new SolidColorBrush(solid.FillColor);
            solidBg.Freeze();
            var solidBorder = new SolidColorBrush(solid.BorderStart);
            solidBorder.Freeze();
            var inkColor = effectiveLightSurface ? Color.FromRgb(0x16, 0x1C, 0x22) : Color.FromRgb(0xFA, 0xFC, 0xFF);
            var inkBrush = new SolidColorBrush(inkColor);
            inkBrush.Freeze();
            var solidBarBrush = new SolidColorBrush(Color.FromArgb(0xCC, inkColor.R, inkColor.G, inkColor.B));
            solidBarBrush.Freeze();

            WidthPreview.Background = Brushes.Transparent;
            WidthPreviewAlbumBackdrop.Background = solidBg;
            WidthPreview.BorderBrush = solidBorder;
            PreviewTrackTitle.Foreground = inkBrush;
            PreviewTrackArtist.Foreground = inkBrush;
            foreach (var bar in PreviewSpectrumBars.Children.OfType<Border>())
            {
                bar.Background = solidBarBrush;
            }

            AnimatePreviewBackdropOpacity(1.0, canFadeSolid);
            return;
        }

        if (!useAlbumColor)
        {
            bool targetLightSurface = !appIsDark;
            bool allowFade = animate && IsLoaded && SystemParameters.ClientAreaAnimation &&
                             (_lastPreviewLightSurface is null || _lastPreviewLightSurface == targetLightSurface);
            _lastPreviewLightSurface = targetLightSurface;

            AnimatePreviewBackdropOpacity(0.0, allowFade);
            WidthPreview.SetResourceReference(Border.BackgroundProperty, "AfSettingsCapsuleBrush");
            WidthPreview.SetResourceReference(Border.BorderBrushProperty, "AfSettingsSelectionStrokeBrush");
            PreviewTrackTitle.SetResourceReference(TextBlock.ForegroundProperty, "AfSettingsSelectedTextBrush");
            PreviewTrackArtist.SetResourceReference(TextBlock.ForegroundProperty, "AfSettingsSelectedTextBrush");
            foreach (var bar in PreviewSpectrumBars.Children.OfType<Border>())
            {
                bar.ClearValue(Border.BackgroundProperty);
            }
            return;
        }

        int albumOpacityPercent = ViewModel.CapsuleAlbumOpacityPercent;
        double albumPreviewOpacity = Math.Clamp(albumOpacityPercent / 100.0, 0.22, 0.98);
        var (backdrop, border, ink, barBrush, isLightSurface) = BuildAlbumPreviewPalette(Preview.PreviewArtwork, appIsDark);
        bool effectiveAlbumLightSurface = albumOpacityPercent >= 45 ? isLightSurface : !appIsDark;
        if (effectiveAlbumLightSurface != isLightSurface)
        {
            var fallbackInk = new SolidColorBrush(effectiveAlbumLightSurface ? Color.FromRgb(0x16, 0x1C, 0x22) : Color.FromRgb(0xFA, 0xFC, 0xFF));
            fallbackInk.Freeze();
            ink = fallbackInk;
        }
        bool canFade = animate && IsLoaded && SystemParameters.ClientAreaAnimation &&
                       (_lastPreviewLightSurface is null || _lastPreviewLightSurface == effectiveAlbumLightSurface);
        _lastPreviewLightSurface = effectiveAlbumLightSurface;

        WidthPreview.Background = Brushes.Transparent;
        WidthPreviewAlbumBackdrop.Background = backdrop;
        WidthPreview.BorderBrush = border;
        PreviewTrackTitle.Foreground = ink;
        PreviewTrackArtist.Foreground = ink;
        foreach (var bar in PreviewSpectrumBars.Children.OfType<Border>())
        {
            bar.Background = barBrush;
        }

        AnimatePreviewBackdropOpacity(albumPreviewOpacity, canFade);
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

    private static (Brush Backdrop, Brush Border, Brush Ink, Brush Bar, bool IsLightSurface) BuildAlbumPreviewPalette(
        ImageSource? artwork,
        bool appIsDark)
    {
        bool focus = SettingsManager.Current.FullPanelPresentation.UseFocusPalette;
        bool lightSurface;
        Color start;
        Color mid;
        Color end;
        Color glow;
        Color borderBase;
        Color barColor;

        if (artwork is not null)
        {
            var accent = PanelArtworkPalettePolicy.Resolve(artwork).Accent;
            Color? secondary = ArtworkColorSampler.TrySample(artwork, out var sample) ? sample.RawSecondary : null;
            var field = PanelColorFieldPolicy.Resolve(artwork, accent, secondary, followArtwork: true, useAlbumLights: true);
            lightSurface = field.IsLightSurface;

            var pigment = OklchColor.FromColor(field.FieldMid);
            var accentOk = OklchColor.FromColor(accent);
            var secondaryOk = OklchColor.FromColor(secondary ?? accent);
            double richChroma = focus ? accentOk.C * 0.55 : Math.Max(pigment.C, accentOk.C * 0.82);

            Color RichTint(double lightness, double strength, double limit, double hue) =>
                new OklchColor(lightness, Math.Min(richChroma * strength, limit), hue).ToColor();

            start = RichTint(lightSurface ? 0.84 : 0.42, 1.0, lightSurface ? 0.12 : 0.15, accentOk.H);
            mid = RichTint(lightSurface ? 0.88 : 0.31, 0.78, lightSurface ? 0.085 : 0.11, pigment.H);
            end = RichTint(lightSurface ? 0.92 : 0.23, 0.60, lightSurface ? 0.06 : 0.08, secondaryOk.H);
            glow = RichTint(lightSurface ? 0.95 : 0.56, 1.0, lightSurface ? 0.10 : 0.15, accentOk.H);
            borderBase = RichTint(lightSurface ? 0.58 : 0.74, 0.72, 0.10, accentOk.H);
            barColor = RichTint(lightSurface ? 0.40 : 0.84, 0.95, 0.14, accentOk.H);
        }
        else
        {
            // 无封面待机预览：柔和海洋青灰渐变，直观体现封面取色胶囊与透明玻璃的差异。
            // Standby preview without live artwork: curated ocean-teal/slate gradient showing the tinted pill cleanly.
            lightSurface = !appIsDark;
            double chromaScale = focus ? 0.65 : 1.0;
            start = new OklchColor(lightSurface ? 0.83 : 0.41, (lightSurface ? 0.072 : 0.095) * chromaScale, 204.0).ToColor();
            mid = new OklchColor(lightSurface ? 0.88 : 0.31, (lightSurface ? 0.052 : 0.072) * chromaScale, 212.0).ToColor();
            end = new OklchColor(lightSurface ? 0.92 : 0.23, (lightSurface ? 0.036 : 0.050) * chromaScale, 222.0).ToColor();
            glow = new OklchColor(lightSurface ? 0.95 : 0.56, (lightSurface ? 0.045 : 0.105) * chromaScale, 200.0).ToColor();
            borderBase = new OklchColor(lightSurface ? 0.54 : 0.74, 0.075 * chromaScale, 206.0).ToColor();
            barColor = new OklchColor(lightSurface ? 0.42 : 0.84, 0.095 * chromaScale, 202.0).ToColor();
        }

        var gradient = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(start, 0.0),
                new(mid, 0.52),
                new(end, 1.0)
            },
            new Point(0.0, 0.15),
            new Point(1.0, 0.85));
        gradient.Freeze();

        var coverGlow = new RadialGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(lightSurface ? (byte)0x54 : (byte)0x48, glow.R, glow.G, glow.B), 0.0),
                new(Color.FromArgb(0x00, glow.R, glow.G, glow.B), 1.0)
            })
        {
            Center = new Point(0.12, 0.22),
            GradientOrigin = new Point(0.12, 0.22),
            RadiusX = 0.65,
            RadiusY = 1.2
        };
        coverGlow.Freeze();

        var bounds = new RectangleGeometry(new Rect(0, 0, 1, 1));
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(gradient, null, bounds));
        drawing.Children.Add(new GeometryDrawing(coverGlow, null, bounds));
        var backdrop = new DrawingBrush(drawing);
        backdrop.Freeze();

        var borderBrush = new SolidColorBrush(Color.FromArgb(lightSurface ? (byte)0x5C : (byte)0x70, borderBase.R, borderBase.G, borderBase.B));
        borderBrush.Freeze();

        var lightInk = Color.FromRgb(0xFA, 0xFC, 0xFF);
        var darkInk = Color.FromRgb(0x16, 0x1C, 0x22);
        var preferredInk = lightSurface ? darkInk : lightInk;
        var alternateInk = lightSurface ? lightInk : darkInk;
        double preferredContrast = Math.Min(
            PanelArtworkPalettePolicy.ContrastRatio(preferredInk, start),
            PanelArtworkPalettePolicy.ContrastRatio(preferredInk, mid));
        double alternateContrast = Math.Min(
            PanelArtworkPalettePolicy.ContrastRatio(alternateInk, start),
            PanelArtworkPalettePolicy.ContrastRatio(alternateInk, mid));
        var chosenInk = preferredContrast >= 4.5 || preferredContrast >= alternateContrast
            ? preferredInk
            : alternateInk;
        var inkBrush = new SolidColorBrush(chosenInk);
        inkBrush.Freeze();

        var barBrush = new SolidColorBrush(barColor);
        barBrush.Freeze();

        return (backdrop, borderBrush, inkBrush, barBrush, lightSurface);
    }

    /// <summary>重建标签条、重放揭示并回到顶部，让页面与当前选择的模式一致。/ Rebuilds the tabs, replays the reveal, and returns to the top so the page matches the selected mode.</summary>
    private void ApplyModeSection()
    {
        Strip.Rebuild();

        var visible = _modeSections.FirstOrDefault(section => section.Visibility == Visibility.Visible);
        if (visible is null || string.Equals(_currentSectionName, visible.Name, StringComparison.Ordinal))
        {
            return;
        }

        _currentSectionName = visible.Name;
        SettingsRevealAnimator.Replay(visible);
        PageScroll.ScrollToTop();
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
            case SettingsSearchMode.DynamicIsland:
                ViewModel.SwitchToDynamicIslandModeCommand.Execute(null);
                break;
            case SettingsSearchMode.DesktopCard:
                ViewModel.SwitchToDesktopCardModeCommand.Execute(null);
                break;
            case SettingsSearchMode.FloatingBall:
                ViewModel.SwitchToFloatingBallModeCommand.Execute(null);
                break;
            default:
                ViewModel.SwitchToTaskbarModeCommand.Execute(null);
                break;
        }
    }

    internal SettingsSearchMode SearchMode => ViewModel.SelectedMode switch
    {
        DisplayModeSelection.DynamicIsland => SettingsSearchMode.DynamicIsland,
        DisplayModeSelection.DesktopCard => SettingsSearchMode.DesktopCard,
        DisplayModeSelection.FloatingBall => SettingsSearchMode.FloatingBall,
        _ => SettingsSearchMode.Taskbar
    };

    private void OnDesktopCardSettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(SyncDesktopCardControls);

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
            if (DesktopCardStyleCombo is not null)
                DesktopCardStyleCombo.SelectedValue = card.Style;
        }
        finally
        {
            _syncingDesktopCardControls = false;
        }
    }

    private void DesktopCardStyleCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_syncingDesktopCardControls || DesktopCardStyleCombo?.SelectedValue is not DesktopCardStyle selected)
            return;

        var current = SettingsManager.Current.DesktopCard;
        if (current.Style == selected) return;
        SettingsManager.SetDesktopCardSettings(current with { Style = selected });
    }

    private void DesktopCardToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingDesktopCardControls)
            return;

        var current = SettingsManager.Current.DesktopCard;
        SettingsManager.SetDesktopCardSettings(current with
        {
            IsOpen = DesktopCardOpenToggle.IsChecked == true,
            Topmost = DesktopCardTopmostToggle.IsChecked == true,
            LyricsVisible = DesktopCardLyricsToggle.IsChecked == true
        });
    }

    private void DesktopCardResetPosButton_Click(object sender, RoutedEventArgs e)
    {
        var current = SettingsManager.Current.DesktopCard;
        SettingsManager.SetDesktopCardSettings(current with
        {
            Left = null,
            Top = null,
            Scale = DesktopCardSettings.DefaultScale,
            Size = DesktopCardSize.Medium,
            IsOpen = true
        });
    }

    private async void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        // 传的是作用域名称的文案键而不是名称本身：句子由语言文件拼装，页面不参与翻译。
        // The argument is the localization key of the scope name rather than the name itself: the language file composes
        // the sentence and the page never takes part in translation.
        if (await SettingsResetDialog.ConfirmAsync(this, "Common.Page.DisplayModes")) ViewModel.ResetDisplayModes();
    }
}
