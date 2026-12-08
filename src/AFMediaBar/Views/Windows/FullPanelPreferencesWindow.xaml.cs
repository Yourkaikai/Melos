using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using Microsoft.Win32;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Wpf.Ui.Appearance;

namespace AFMediaBar.Views.Windows;

/// <summary>完整播放器的非模态偏好窗口，修改后即时保存。 / Modeless preferences window for the expanded player, with changes saved immediately.</summary>
public partial class FullPanelPreferencesWindow : Window
{
    private static readonly DependencyPropertyDescriptor? ArtworkSourceProperty =
        DependencyPropertyDescriptor.FromProperty(Image.SourceProperty, typeof(Image));

    private readonly Window _panelOwner;
    private readonly UpdateService? _updateService;
    private TaskbarFullPanelWindow? Player => _panelOwner as TaskbarFullPanelWindow;
    private bool _refreshingSessions;
    private Image? _artworkImage;

    /// <summary>当前曲目封面预览控件。 / Preview artwork image from the owning player panel.</summary>
    public Image? PreviewArtwork => _artworkImage;

    /// <summary>用户从顶部更新提示条点击查看更新时触发。 / Raised when the user clicks to inspect updates from the top notice strip.</summary>
    public event EventHandler? NavigateToAboutUpdateRequested;

    /// <summary>用户从底部点击打开完整设置窗口时触发。 / Raised when the user clicks to open the full settings window from the footer.</summary>
    public event EventHandler? OpenAllSettingsRequested;

    /// <summary>用户点击打开全屏专注歌词模式并选定目标显示器时触发。 / Raised when the user requests Focus lyrics mode for a specific display target.</summary>
    public event Action<FocusDisplayTarget>? FocusLyricsRequested;

    private (Color Surface, Color Accent, bool Dark, bool HighContrast)? _appliedPalette;
    private bool _loading = true;
    private bool _closed;
    private bool _userPositioned;
    private bool _dismissing;
    private bool _updatingSolidHexInput;
    private int _refreshQueued;
    private FullPanelPresentationSettings? _displayed;
    private TaskbarFullPanelSettings? _displayedSections;
    private LyricsLanguageMode? _displayedLanguageMode;
    private bool? _displayedCapsuleNextLine;
    private readonly TranslateTransform _sheetOffset = new();
    private Vector _towardCard = new(0, 6);
    private (int X, int Y, int W, int H)? _lastDockedRect;

    internal FullPanelPreferencesWindow(Window owner, UpdateService? updateService = null)
    {
        _artworkImage = owner.FindName("ArtworkImage") as Image;
        _updateService = updateService ?? App.Services.GetService(typeof(UpdateService)) as UpdateService;
        InitializeComponent();
        var sheet = (FrameworkElement)Content;
        sheet.RenderTransform = _sheetOffset;
        sheet.Opacity = 0;
        Owner = _panelOwner = owner;
        if (double.IsFinite(owner.Left)) Left = owner.Left;
        if (double.IsFinite(owner.Top)) Top = owner.Top;
        if (_artworkImage is not null)
            ArtworkSourceProperty?.AddValueChanged(_artworkImage, OnArtworkChanged);

        if (Player is { } player)
        {
            player.PanelSessionOptionsChanged += Player_SessionsChanged;
            player.PanelVisualBoundsChanged += RepositionToOwner;
        }
        if (_updateService is not null)
        {
            _updateService.UpdateStateChanged += UpdateService_StateChanged;
            RefreshUpdateNotice(_updateService.CurrentState);
        }
        RefreshSessionOptions();
        RefreshFocusDisplayChoices();
        RefreshValues(rebuildPresetOptions: true);
        PositionBesideCard();
        Loaded += (_, _) =>
        {
            RefreshFocusDisplayChoices();
            PositionBesideCard();
            AnimateSheet(open: true, firstShow: true);
        };
        SizeChanged += Placement_Changed;
        owner.LocationChanged += Placement_Changed;
        owner.SizeChanged += Placement_Changed;
        SettingsManager.SettingsChanged += Settings_Changed;
        ApplicationThemeManager.Changed += Theme_Changed;
        SystemParameters.StaticPropertyChanged += SystemParameters_Changed;
        SystemEvents.DisplaySettingsChanged += DisplaySettings_Changed;
        Translations.LanguageChanged += Language_Changed;
        Closed += Window_Closed;
    }

    private void Placement_Changed(object? sender, EventArgs e) => PositionBesideCard();

    /// <summary>在宿主展开卡片可视边界变化后重新贴靠侧栏。/ Repositions the preferences sheet beside the owner panel when its visual bounds change.</summary>
    internal void RepositionToOwner() => PositionBesideCard();

    private void PositionBesideCard()
    {
        if (!TryResolvePlacementContext(out var work, out var card, out var physLeft, out var physTop, out var sx, out var sy))
            return;

        double heightLimit = Math.Min(616, work.Height);
        if (_userPositioned || !work.IntersectsWith(card))
        {
            MaxHeight = heightLimit;
            return;
        }

        double width = Math.Min(Width, MaxWidth);
        var available = ResolveSheetBounds(work, card, new Size(width, heightLimit));
        bool anchorBottom;
        if (available.Left >= card.Right || available.Right <= card.Left)
        {
            if (card.Bottom >= work.Top + available.Height)
            {
                anchorBottom = true;
                available.Y = Math.Clamp(card.Bottom - available.Height, work.Top, work.Bottom - available.Height);
            }
            else
            {
                anchorBottom = false;
                available.Y = Math.Clamp(card.Top, work.Top, work.Bottom - available.Height);
            }
        }
        else
        {
            anchorBottom = available.Bottom <= card.Top + 1;
        }

        MaxHeight = available.Height;
        SheetMotionRoot.VerticalAlignment = anchorBottom ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        _towardCard = available.Left >= card.Right ? new Vector(-7, 0)
            : available.Right <= card.Left ? new Vector(7, 0)
            : new Vector(0, available.Top >= card.Bottom ? -6 : 6);

        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;

        if (SizeToContent != SizeToContent.Manual)
            SizeToContent = SizeToContent.Manual;
        if (Math.Abs(Height - available.Height) > 0.5)
            Height = available.Height;

        var rect = (
            X: (int)Math.Round(physLeft + available.Left * sx),
            Y: (int)Math.Round(physTop + available.Top * sy),
            W: Math.Max(1, (int)Math.Round(available.Width * sx)),
            H: Math.Max(1, (int)Math.Round(available.Height * sy))
        );
        if (_lastDockedRect != rect)
        {
            // Use physical screen coordinates here. Neighboring monitors may have different DIP origins.
            NativeMethods.SetWindowPos(handle, 0, rect.X, rect.Y, rect.W, rect.H,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            _lastDockedRect = rect;
        }
    }

    private bool TryResolvePlacementContext(out Rect work, out Rect card, out double physLeft, out double physTop, out double sx, out double sy)
    {
        work = card = default;
        physLeft = physTop = 0;
        sx = sy = 1;
        var owner = _panelOwner;
        if (_closed || !owner.IsLoaded) return false;
        var face = owner.FindName("HeroDeck") as FrameworkElement ?? owner;
        if (face.ActualWidth <= 0 || face.ActualHeight <= 0 || PresentationSource.FromVisual(face) is null) return false;
        var monitor = MonitorUtil.GetMonitor(new WindowInteropHelper(owner).Handle);
        if (monitor.dpiX == 0 || monitor.dpiY == 0 || monitor.workArea.IsEmpty) return false;

        var pixels = monitor.workArea;
        physLeft = pixels.Left;
        physTop = pixels.Top;
        sx = monitor.dpiX / 96d;
        sy = monitor.dpiY / 96d;
        work = new Rect(0, 0, pixels.Width / sx, pixels.Height / sy);
        var first = face.PointToScreen(new Point());
        var last = face.PointToScreen(new Point(face.ActualWidth, face.ActualHeight));
        card = new Rect(new Point((first.X - pixels.Left) / sx, (first.Y - pixels.Top) / sy),
                        new Point((last.X - pixels.Left) / sx, (last.Y - pixels.Top) / sy));
        MaxWidth = Math.Max(1, work.Width);
        return true;
    }

    internal static Rect ResolveSheetBounds(Rect workArea, Rect card, Size sheet)
    {
        const double gap = 4;
        double width = Math.Min(sheet.Width, workArea.Width), height = Math.Min(sheet.Height, workArea.Height);
        double x = card.Right + gap, y = card.Bottom - height;
        if (x + width > workArea.Right)
        {
            x = card.Left - gap - width;
            if (x < workArea.Left)
            {
                x = card.Right - width;
                double above = card.Top - gap - workArea.Top, below = workArea.Bottom - card.Bottom - gap;
                bool openAbove = above >= height || (below < height && above >= below);
                double room = openAbove ? above : below;
                // Keep the header, one row and the footer usable when scrolling on a small monitor.
                if (room >= 150) height = Math.Min(height, room);
                y = openAbove ? card.Top - gap - height : card.Bottom + gap;
            }
        }
        return new Rect(Math.Clamp(x, workArea.Left, workArea.Right - width),
                        Math.Clamp(y, workArea.Top, workArea.Bottom - height), width, height);
    }

    private void RefreshGlassPalette()
    {
        if (_closed) return;

        var theme = SettingsGlassPalette.ResolveSurfaceTheme(_artworkImage?.Source, followCardPolarity: true);
        var highContrast = SystemParameters.HighContrast;
        var palette = (theme.Surface, theme.Accent, theme.IsDark, highContrast);
        if (_appliedPalette == palette) return;

        _appliedPalette = palette;
        SettingsGlassPalette.ApplyPanelPreferences(Resources, theme, highContrast);
        SheetShadow.Visibility = highContrast ? Visibility.Collapsed : Visibility.Visible;
        UpdateNoticeTint.Visibility = highContrast ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshValues(bool rebuildPresetOptions = false, bool reconcileControls = false)
    {
        if (_closed) return;

        var preferences = SettingsManager.Current.FullPanelPresentation;
        var sections = SettingsManager.Current.TaskbarExperience.FullPanel;
        var languageMode = SettingsManager.Current.LyricsLanguageMode;
        var capsuleNextLine = SettingsManager.Current.CapsuleNextLinePreviewEnabled;
        var previous = _displayed;
        if (previous == preferences && _displayedSections == sections &&
            _displayedLanguageMode == languageMode && _displayedCapsuleNextLine == capsuleNextLine &&
            !rebuildPresetOptions && !reconcileControls) return;
        _loading = true;
        try
        {
            bool themeChanged = previous?.VisualTheme != preferences.VisualTheme;
            bool solidColorChanged = !string.Equals(previous?.SolidBackgroundColor, preferences.SolidBackgroundColor, StringComparison.OrdinalIgnoreCase) ||
                previous?.SolidFollowArtwork != preferences.SolidFollowArtwork ||
                previous?.UseFocusPalette != preferences.UseFocusPalette;
            if (_displayedSections != sections || reconcileControls)
                SectionPicker.ShowSections(sections);
            if (_displayedSections != sections || previous?.LyricsVisible != preferences.LyricsVisible ||
                previous?.SquareSleeve != preferences.SquareSleeve ||
                previous?.HideArtwork != preferences.HideArtwork || reconcileControls)
            {
                bool lyrics = preferences.LyricsVisible && sections.MediaControlsVisible;
                bool sleeve = !preferences.LyricsVisible && sections.MediaControlsVisible && sections.MediaInfoVisible && !preferences.HideArtwork;
                LayoutIndicator.Visibility = lyrics || sleeve ? Visibility.Visible : Visibility.Hidden;
                LyricsLayoutButton.IsChecked = lyrics;
                WideLayoutButton.IsChecked = sleeve && !preferences.SquareSleeve;
                SquareLayoutButton.IsChecked = sleeve && preferences.SquareSleeve;
                if (!lyrics && !sleeve)
                    PlaceChoiceIndicator(LayoutChoices, false);
            }
            if (themeChanged || reconcileControls)
            {
                DefaultThemeButton.IsChecked = preferences.VisualTheme == PlayerVisualTheme.Default;
                CausticsThemeButton.IsChecked = preferences.VisualTheme == PlayerVisualTheme.Caustics;
                AuroraThemeButton.IsChecked = preferences.VisualTheme == PlayerVisualTheme.Aurora;
                SolidColorThemeButton.IsChecked = preferences.VisualTheme == PlayerVisualTheme.SolidColor;
                if (themeChanged) MaterialStatus.Text = string.Empty;
            }
            if (themeChanged || solidColorChanged || reconcileControls)
                RefreshSolidColorPicker(preferences, syncTextBox: true);
            if (previous?.MotionIntensityPercent != preferences.MotionIntensityPercent || reconcileControls)
            {
                RefreshControlMotionStrength(preferences);
                MotionSlider.Value = preferences.MotionIntensityPercent;
                MotionValue.Text = preferences.MotionIntensityPercent.ToString(CultureInfo.CurrentCulture) + "%";
            }
            if (!Equals(MelodyStyleCombo.SelectedValue, preferences.MelodyStyle)) MelodyStyleCombo.SelectedValue = preferences.MelodyStyle;
            if (_displayedLanguageMode != languageMode || reconcileControls)
            {
                BilingualLanguageButton.IsChecked = languageMode == LyricsLanguageMode.Bilingual;
                OriginalLanguageButton.IsChecked = languageMode == LyricsLanguageMode.OriginalOnly;
                TranslationFirstLanguageButton.IsChecked = languageMode == LyricsLanguageMode.TranslationFirst;
            }
            if (LyricDrumCheckBox.IsChecked != preferences.LyricDrumEnabled) LyricDrumCheckBox.IsChecked = preferences.LyricDrumEnabled;
            if (CapsuleNextLineCheckBox.IsChecked != capsuleNextLine) CapsuleNextLineCheckBox.IsChecked = capsuleNextLine;
            if (FocusPaletteCheckBox.IsChecked != preferences.UseFocusPalette) FocusPaletteCheckBox.IsChecked = preferences.UseFocusPalette;
            if (HideArtworkCheckBox.IsChecked != preferences.HideArtwork) HideArtworkCheckBox.IsChecked = preferences.HideArtwork;
            if (CompactCheckBox.IsChecked != preferences.Compact) CompactCheckBox.IsChecked = preferences.Compact;
            if (StayOpenCheckBox.IsChecked != preferences.StayOpen) StayOpenCheckBox.IsChecked = preferences.StayOpen;
            if (rebuildPresetOptions) RefreshMaterialPresetOptions();
            var materialRefreshPreferences = preferences.VisualTheme == PlayerVisualTheme.SolidColor
                ? preferences with { VisualTheme = PlayerVisualTheme.Default }
                : preferences;
            if (themeChanged || reconcileControls || rebuildPresetOptions || previous?.GetMaterial() != preferences.GetMaterial())
                RefreshMaterialValues(materialRefreshPreferences);
            else if (previous?.UseFocusPalette != preferences.UseFocusPalette &&
                     preferences.VisualTheme is PlayerVisualTheme.Caustics or PlayerVisualTheme.Aurora &&
                     preferences.GetMaterial().FollowArtwork)
                RefreshMaterialColors(preferences.GetMaterial());
            RefreshResetAvailability();
            _displayed = preferences;
            _displayedSections = sections;
            _displayedLanguageMode = languageMode;
            _displayedCapsuleNextLine = capsuleNextLine;
        }
        finally { _loading = false; }
        var oldMaterial = previous?.GetMaterial();
        var material = preferences.GetMaterial();
        if (previous?.VisualTheme != preferences.VisualTheme || previous?.UseFocusPalette != preferences.UseFocusPalette ||
            previous?.SolidFollowArtwork != preferences.SolidFollowArtwork ||
            !string.Equals(previous?.SolidBackgroundColor, preferences.SolidBackgroundColor, StringComparison.OrdinalIgnoreCase) ||
            oldMaterial?.FollowArtwork != material.FollowArtwork || oldMaterial?.Color1 != material.Color1 ||
            oldMaterial?.Color2 != material.Color2 || oldMaterial?.Color3 != material.Color3 || oldMaterial?.Scale != material.Scale)
            RefreshGlassPalette();
        if (IsLoaded && previous?.VisualTheme != preferences.VisualTheme)
            PositionBesideCard();
    }

    private void RefreshSolidColorPicker(FullPanelPresentationSettings preferences, bool syncTextBox)
    {
        bool followArtwork = preferences.SolidFollowArtwork;
        var artwork = _artworkImage?.Source;
        bool focusPalette = preferences.UseFocusPalette && !SystemParameters.HighContrast;
        var solidColor = SolidCardThemePalette.ResolveEffectiveSolidColor(artwork, preferences, focusPalette);
        string activeHex = ColorHex.Format(solidColor);
        string customHex = SolidCardThemePalette.NormalizeHex(preferences.SolidBackgroundColor);
        var swatchInk = SolidCardThemePalette.ResolvePrimaryInk(solidColor);

        var previewBrush = new SolidColorBrush(solidColor);
        previewBrush.Freeze();
        var inkBrush = new SolidColorBrush(swatchInk);
        inkBrush.Freeze();
        Resources["SolidThemeSwatchPreviewBrush"] = previewBrush;
        Resources["SolidThemeSwatchInkBrush"] = inkBrush;

        bool showPicker = preferences.VisualTheme == PlayerVisualTheme.SolidColor;
        SolidColorPickerSection.Visibility = showPicker ? Visibility.Visible : Visibility.Collapsed;
        if (!showPicker)
            SolidCustomColorPicker.DismissPopup();

        bool usingAlbumSample = followArtwork && artwork is not null;
        SolidColorActiveHexText.Text = usingAlbumSample
            ? Translations.Format("Panel.Preferences.SolidColor.AlbumBadge", activeHex)
            : activeHex;

        if (SolidFollowArtworkCheckBox.IsChecked != followArtwork)
            SolidFollowArtworkCheckBox.IsChecked = followArtwork;

        SolidColorSwatchGrid.Opacity = followArtwork ? 0.86 : 1.0;
        foreach (var child in SolidColorSwatchGrid.Children)
        {
            if (child is Button { CommandParameter: string swatchHex } btn)
            {
                btn.Tag = !followArtwork && string.Equals(swatchHex, customHex, StringComparison.OrdinalIgnoreCase)
                    ? "Selected"
                    : null;
            }
        }

        if (!string.Equals(SolidCustomColorPicker.Hex, activeHex, StringComparison.OrdinalIgnoreCase))
            SolidCustomColorPicker.Hex = activeHex;

        if (syncTextBox || !SolidColorHexTextBox.IsKeyboardFocused)
        {
            _updatingSolidHexInput = true;
            try
            {
                SolidColorHexTextBox.Text = activeHex;
            }
            finally
            {
                _updatingSolidHexInput = false;
            }
            SolidColorHexTextBox.Tag = null;
            SolidColorErrorText.Visibility = Visibility.Collapsed;
            SolidColorApplyButton.IsEnabled = true;
        }
    }

    private void SolidFollowArtwork_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not CheckBox checkBox) return;
        bool follow = checkBox.IsChecked == true;
        var current = SettingsManager.Current.FullPanelPresentation;
        if (current.SolidFollowArtwork == follow) return;

        if (!follow)
        {
            // Turning off album follow captures the current album-sampled solid color as the starting point for fine-tuning.
            var seedColor = SolidCardThemePalette.ResolveEffectiveSolidColor(
                _artworkImage?.Source,
                current,
                current.UseFocusPalette && !SystemParameters.HighContrast);
            SettingsManager.SetFullPanelPresentationSettings(current with
            {
                VisualTheme = PlayerVisualTheme.SolidColor,
                SolidFollowArtwork = false,
                SolidBackgroundColor = ColorHex.Format(seedColor)
            });
            return;
        }

        SettingsManager.SetFullPanelPresentationSettings(current with
        {
            VisualTheme = PlayerVisualTheme.SolidColor,
            SolidFollowArtwork = true
        });
    }

    private void SolidCustomColorPicker_ColorChanged(object? sender, EventArgs e)
    {
        if (_loading || _closed) return;
        CommitSolidBackgroundColor(SolidCustomColorPicker.Hex);
    }

    private void SolidSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not Button { CommandParameter: string hex }) return;
        CommitSolidBackgroundColor(hex);
    }

    private void SolidColorHex_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _updatingSolidHexInput) return;

        string raw = SolidColorHexTextBox.Text.Trim();
        if (ColorHex.TryParse(raw, out _))
        {
            SolidColorHexTextBox.Tag = null;
            SolidColorErrorText.Visibility = Visibility.Collapsed;
            SolidColorApplyButton.IsEnabled = true;
            return;
        }

        bool hasText = raw.Length > 0;
        SolidColorHexTextBox.Tag = hasText ? "Invalid" : null;
        SolidColorErrorText.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        SolidColorApplyButton.IsEnabled = false;
    }

    private void SolidColorHex_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        TryApplyTypedSolidColor();
    }

    private void SolidColorHex_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading || _closed) return;
        if (string.IsNullOrWhiteSpace(SolidColorHexTextBox.Text))
            RefreshSolidColorPicker(SettingsManager.Current.FullPanelPresentation, syncTextBox: true);
    }

    private void SolidColorApply_Click(object sender, RoutedEventArgs e) => TryApplyTypedSolidColor();

    private void TryApplyTypedSolidColor()
    {
        if (_loading || _closed) return;
        string raw = SolidColorHexTextBox.Text.Trim();
        if (!ColorHex.TryParse(raw, out var parsed))
        {
            SolidColorHexTextBox.Tag = "Invalid";
            SolidColorErrorText.Visibility = Visibility.Visible;
            SolidColorApplyButton.IsEnabled = false;
            return;
        }

        CommitSolidBackgroundColor(ColorHex.Format(parsed));
    }

    private void CommitSolidBackgroundColor(string rawHex)
    {
        string normalized = SolidCardThemePalette.NormalizeHex(rawHex);
        var current = SettingsManager.Current.FullPanelPresentation;
        if (current.VisualTheme == PlayerVisualTheme.SolidColor &&
            !current.SolidFollowArtwork &&
            string.Equals(current.SolidBackgroundColor, normalized, StringComparison.OrdinalIgnoreCase))
        {
            RefreshSolidColorPicker(current, syncTextBox: true);
            return;
        }

        SettingsManager.SetFullPanelPresentationSettings(current with
        {
            VisualTheme = PlayerVisualTheme.SolidColor,
            SolidFollowArtwork = false,
            SolidBackgroundColor = normalized
        });
    }

    private void Theme_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string name } ||
            !Enum.TryParse<PlayerVisualTheme>(name, out var theme)) return;

        SettingsManager.SetFullPanelPresentationSettings(SettingsManager.Current.FullPanelPresentation with { VisualTheme = theme });
    }

    private void MelodyStyle_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || MelodyStyleCombo.SelectedItem is not ComboBoxItem { Tag: PanelMelodyStyle style }) return;

        SettingsManager.SetFullPanelPresentationSettings(SettingsManager.Current.FullPanelPresentation with { MelodyStyle = style });
    }

    private void Preference_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        int value = (int)e.NewValue;
        MotionValue.Text = value.ToString(CultureInfo.CurrentCulture) + "%";
        SettingsManager.SetFullPanelPresentationSettings(SettingsManager.Current.FullPanelPresentation with { MotionIntensityPercent = value });
    }

    private void Preference_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not CheckBox checkBox) return;
        var current = SettingsManager.Current.FullPanelPresentation;
        bool value = checkBox.IsChecked == true;
        if (sender == LyricDrumCheckBox) current = current with { LyricDrumEnabled = value };
        else if (sender == FocusPaletteCheckBox) current = current with { UseFocusPalette = value };
        else if (sender == HideArtworkCheckBox) current = current with { HideArtwork = value };
        else if (sender == CompactCheckBox) current = current with { Compact = value };
        else if (sender == StayOpenCheckBox) current = current with { StayOpen = value };
        SettingsManager.SetFullPanelPresentationSettings(current);
    }

    private void LyricLanguage_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string name } ||
            !Enum.TryParse<LyricsLanguageMode>(name, out var mode)) return;

        SettingsManager.SetLyricsLanguageMode(mode);
    }

    private void CapsuleNextLine_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not CheckBox checkBox) return;
        SettingsManager.SetCapsuleNextLinePreviewEnabled(checkBox.IsChecked == true);
    }

    private void RefreshResetAvailability() =>
        ResetPreferencesButton.IsEnabled = SettingsManager.Current.FullPanelPresentation != FullPanelPresentationSettings.Default ||
            SettingsManager.Current.TaskbarExperience.FullPanel != TaskbarFullPanelSettings.Default ||
            SettingsManager.Current.LyricsLanguageMode != LyricsLanguageMode.Bilingual ||
            !SettingsManager.Current.CapsuleNextLinePreviewEnabled;

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        SettingsManager.SetFullPanelPresentationSettings(FullPanelPresentationSettings.Default);
        SettingsManager.SetLyricsLanguageMode(LyricsLanguageMode.Bilingual);
        SettingsManager.SetCapsuleNextLinePreviewEnabled(true);
        var experience = SettingsManager.Current.TaskbarExperience;
        if (experience.FullPanel != TaskbarFullPanelSettings.Default)
            SettingsManager.SetTaskbarExperienceSettings(experience with { FullPanel = TaskbarFullPanelSettings.Default });
    }

    private void Layout_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool lyrics = sender == LyricsLayoutButton, square = sender == SquareLayoutButton;
        if (Player is { } player)
            player.SelectPresentationLayout(lyrics, square);
        else
        {
            var current = SettingsManager.Current.FullPanelPresentation;
            SettingsManager.SetFullPanelPresentationSettings(current with
            {
                LyricsVisible = lyrics,
                SquareSleeve = lyrics ? current.SquareSleeve : square,
                HideArtwork = lyrics ? current.HideArtwork : false
            });
        }
    }

    private void Layout_Click(object sender, RoutedEventArgs e)
    {
        // Clicking an already selected choice can restore sections hidden in More settings or unhide artwork.
        var sections = SettingsManager.Current.TaskbarExperience.FullPanel;
        if (!sections.MediaControlsVisible ||
            (sender != LyricsLayoutButton && (!sections.MediaInfoVisible || SettingsManager.Current.FullPanelPresentation.HideArtwork)))
            Layout_Checked(sender, e);
    }

    private void OpenFocus_Click(object sender, RoutedEventArgs e) => RequestFocusLyrics(FocusDisplayTarget.Primary);

    private void FlyToSecondaryFocus_Click(object sender, RoutedEventArgs e) => RequestFocusLyrics(FocusDisplayTarget.Secondary);

    private void StayOnPrimaryFocus_Click(object sender, RoutedEventArgs e) => RequestFocusLyrics(FocusDisplayTarget.Primary);

    private void RequestFocusLyrics(FocusDisplayTarget target)
    {
        if (FocusLyricsRequested is { } handler)
            handler(target);
        else
            Player?.OpenFocusLyricsFromPreferences(target);
    }

    private void RefreshFocusDisplayChoices(bool repositionIfChanged = false)
    {
        if (_closed) return;

        var monitors = MonitorUtil.GetMonitors();
        bool hasSecondary = FocusFlightPathPolicy.HasSecondaryMonitor(monitors);
        var nextMultiVisibility = hasSecondary ? Visibility.Visible : Visibility.Collapsed;
        var nextSingleVisibility = hasSecondary ? Visibility.Collapsed : Visibility.Visible;
        bool visibilityChanged = MultiMonitorFocusSection.Visibility != nextMultiVisibility ||
            OpenFocusButton.Visibility != nextSingleVisibility;

        MultiMonitorFocusSection.Visibility = nextMultiVisibility;
        OpenFocusButton.Visibility = nextSingleVisibility;

        if (hasSecondary)
        {
            var ownerHandle = new WindowInteropHelper(_panelOwner).Handle;
            var ownerMonitor = ownerHandle != IntPtr.Zero
                ? MonitorUtil.GetMonitor(ownerHandle)
                : monitors[0];
            var primary = FocusFlightPathPolicy.SelectTargetMonitor(ownerMonitor, monitors, FocusDisplayTarget.Primary);
            var secondary = FocusFlightPathPolicy.SelectTargetMonitor(ownerMonitor, monitors, FocusDisplayTarget.Secondary);
            string directionHint = FocusFlightPathPolicy.ResolveSecondaryDirectionHint(primary, secondary);

            string secondaryTitle = ResolveFocusText("Focus.Target.FlyToSecondary", "飞到副屏");
            string secondarySubtitle = ResolveSecondaryDirectionSubtitle(directionHint);
            string primaryTitle = ResolveFocusText("Focus.Target.StayOnPrimary", "留在主屏");
            string primarySubtitle = ResolveFocusText("Focus.Target.CurrentScreen", "当前屏幕展开");

            FlyToSecondaryFocusIcon.Symbol = FocusDisplayTargetPickerWindow.ResolveDirectionSymbol(directionHint);
            FlyToSecondaryFocusTitle.Text = secondaryTitle;
            FlyToSecondaryFocusSubtitle.Text = secondarySubtitle;
            FlyToSecondaryFocusButton.ToolTip = $"{secondaryTitle} · {secondarySubtitle}";
            AutomationProperties.SetName(FlyToSecondaryFocusButton, $"{secondaryTitle} · {secondarySubtitle}");

            StayOnPrimaryFocusTitle.Text = primaryTitle;
            StayOnPrimaryFocusSubtitle.Text = primarySubtitle;
            StayOnPrimaryFocusButton.ToolTip = $"{primaryTitle} · {primarySubtitle}";
            AutomationProperties.SetName(StayOnPrimaryFocusButton, $"{primaryTitle} · {primarySubtitle}");
        }

        if (repositionIfChanged && visibilityChanged && IsLoaded)
            PositionBesideCard();
    }

    private static string ResolveSecondaryDirectionSubtitle(string directionHint) => directionHint switch
    {
        "left" => ResolveFocusText("Focus.Target.SecondaryLeft", "滑至左侧副屏"),
        "right" => ResolveFocusText("Focus.Target.SecondaryRight", "滑至右侧副屏"),
        "top" => ResolveFocusText("Focus.Target.SecondaryTop", "滑至上方副屏"),
        "bottom" => ResolveFocusText("Focus.Target.SecondaryBottom", "滑至下方副屏"),
        _ => ResolveFocusText("Focus.Target.SecondaryRight", "滑至副屏")
    };

    private static string ResolveFocusText(string key, string fallback)
    {
        string value = Translations.Get(key);
        return string.IsNullOrEmpty(value) || string.Equals(value, key, StringComparison.Ordinal)
            ? fallback
            : value;
    }

    private void OpenUpdateSettings_Click(object sender, RoutedEventArgs e) =>
        NavigateToAboutUpdateRequested?.Invoke(this, EventArgs.Empty);

    private void OpenAllSettings_Click(object sender, RoutedEventArgs e) =>
        OpenAllSettingsRequested?.Invoke(this, EventArgs.Empty);

    private void UpdateService_StateChanged(UpdateState state) =>
        Dispatcher.InvokeAsync(() => RefreshUpdateNotice(state));

    private void RefreshUpdateNotice(UpdateState state)
    {
        if (_closed) return;

        bool visible = state.Phase is UpdatePhase.Available or UpdatePhase.Downloading or UpdatePhase.Ready;
        if (!visible)
        {
            UpdateNoticeStrip.Visibility = Visibility.Collapsed;
            return;
        }

        UpdateNoticeText.Text = UpdatePresentationPolicy.ResolveNavigationNoticeText(state);
        UpdateNoticeStrip.Visibility = Visibility.Visible;
    }

    private void Player_SessionsChanged(IReadOnlyList<MediaSessionOption> sessions) => Dispatcher.InvokeAsync(RefreshSessionOptions);

    private void RefreshSessionOptions()
    {
        if (_closed) return;
        var options = Player?.PanelSessionOptions ?? Array.Empty<MediaSessionOption>();
        _refreshingSessions = true;
        try
        {
            if (!ReferenceEquals(SessionSourceCombo.ItemsSource, options)) SessionSourceCombo.ItemsSource = options;
            SessionSourceCombo.SelectedValue = options.FirstOrDefault(option => option.IsSelected)?.Key;
            bool hasChoice = options.Count > 1 || (options.Count == 1 && !options[0].IsSelected);
            if (!hasChoice) SessionSourceCombo.IsDropDownOpen = false;
            SessionSourceRow.Visibility = hasChoice ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _refreshingSessions = false; }
    }

    private void SessionSource_Opened(object? sender, EventArgs e)
    {
        RefreshSessionOptions();
        Select_DropDownChanged(sender, e);
    }

    private void SessionSource_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshingSessions && SessionSourceCombo.SelectedItem is MediaSessionOption { IsSelected: false } option)
            Player?.SelectPanelSession(option.Key);
    }

    private void Done_Click(object sender, RoutedEventArgs e) => DismissSheet();

    internal void ReactivateSheet()
    {
        RefreshFocusDisplayChoices(repositionIfChanged: true);
        if (_dismissing)
        {
            _dismissing = false;
            AnimateSheet(open: true);
        }
        Activate();
    }

    private void DismissSheet()
    {
        if (_dismissing || _closed) return;
        _dismissing = true;
        DismissMaterialColorEditors();
        AnimateSheet(open: false);
    }

    private void AnimateSheet(bool open, bool firstShow = false)
    {
        var sheet = (FrameworkElement)Content;
        var motion = FullPanelPresentationPolicy.ResolveMotion(MotionPolicy.ResolveCurrent(), SettingsManager.Current.FullPanelPresentation);
        var offset = motion.Mode == MotionMode.Full ? _towardCard : new Vector();
        if (firstShow)
        {
            _sheetOffset.X = offset.X;
            _sheetOffset.Y = offset.Y;
        }
        sheet.IsHitTestVisible = open;
        var duration = open ? motion.StandardDuration : motion.ExitDuration;
        GlassControlMotion.Animate(_sheetOffset, TranslateTransform.XProperty, open ? 0 : offset.X, duration, motion.UseTransitions, easing: SmoothOutEase);
        GlassControlMotion.Animate(_sheetOffset, TranslateTransform.YProperty, open ? 0 : offset.Y, duration, motion.UseTransitions, easing: SmoothOutEase);
        GlassControlMotion.Animate(sheet, OpacityProperty, open ? 1 : 0, duration, motion.UseTransitions, completed: () =>
        {
            if (!open && _dismissing && !_closed) Close();
        }, easing: SmoothOutEase);
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.LeftButton == MouseButtonState.Pressed)
        {
            var start = new Point(Left, Top);
            DragMove();
            if (start != new Point(Left, Top)) _userPositioned = true;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;

        e.Handled = true;
        if (SolidCustomColorPicker.ClosePopupOnEscape() ||
            MaterialColor1.ClosePopupOnEscape() || MaterialColor2.ClosePopupOnEscape() || MaterialColor3.ClosePopupOnEscape())
            return;

        if (SessionSourceCombo.IsDropDownOpen)
            SessionSourceCombo.IsDropDownOpen = false;
        else if (MelodyStyleCombo.IsDropDownOpen)
            MelodyStyleCombo.IsDropDownOpen = false;
        else if (MaterialPresetCombo.IsDropDownOpen)
            MaterialPresetCombo.IsDropDownOpen = false;
        else
            DismissSheet();
    }

    private void Settings_Changed(object? sender, SettingsChangedEventArgs e)
    {
        if ((e.PropertyName is null or nameof(AppSettings.FullPanelPresentation) or nameof(AppSettings.TaskbarExperience)
                or nameof(AppSettings.LyricsLanguageMode) or nameof(AppSettings.CapsuleNextLinePreviewEnabled)) &&
            Interlocked.Increment(ref _refreshQueued) == 1)
            Dispatcher.InvokeAsync(() =>
            {
                bool multipleChanges = Interlocked.Exchange(ref _refreshQueued, 0) > 1;
                RefreshValues(reconcileControls: multipleChanges);
            });
        if (e.PropertyName is null or nameof(AppSettings.Appearance))
            Dispatcher.InvokeAsync(RefreshGlassPalette);
    }

    private void OnArtworkChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(() =>
    {
        if (_closed) return;

        RefreshGlassPalette();
        var presentation = SettingsManager.Current.FullPanelPresentation;
        if (presentation.VisualTheme is PlayerVisualTheme.Caustics or PlayerVisualTheme.Aurora)
            RefreshMaterialColors(presentation.GetMaterial());
        if (presentation.SolidFollowArtwork)
            RefreshSolidColorPicker(presentation, syncTextBox: !SolidColorHexTextBox.IsKeyboardFocused);
    });

    private void Theme_Changed(ApplicationTheme theme, Color accent) => Dispatcher.InvokeAsync(RefreshGlassPalette);

    private void SystemParameters_Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SystemParameters.HighContrast) or nameof(SystemParameters.ClientAreaAnimation))
            Dispatcher.InvokeAsync(() =>
            {
                if (_closed) return;
                RefreshGlassPalette();
                RefreshControlMotionStrength(SettingsManager.Current.FullPanelPresentation);
            });
        if (e.PropertyName == nameof(SystemParameters.WorkArea)) Dispatcher.InvokeAsync(PositionBesideCard);
    }

    private void DisplaySettings_Changed(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(() =>
        {
            if (_closed) return;
            RefreshFocusDisplayChoices(repositionIfChanged: true);
        });

    private void Language_Changed(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(() =>
        {
            RefreshFocusDisplayChoices();
            RefreshValues(rebuildPresetOptions: true);
            if (_updateService is not null)
                RefreshUpdateNotice(_updateService.CurrentState);
        });

    private void Window_Closed(object? sender, EventArgs e)
    {
        _closed = true;
        _panelOwner.LocationChanged -= Placement_Changed;
        _panelOwner.SizeChanged -= Placement_Changed;
        if (Player is { } player)
        {
            player.PanelSessionOptionsChanged -= Player_SessionsChanged;
            player.PanelVisualBoundsChanged -= RepositionToOwner;
        }
        if (_updateService is not null)
            _updateService.UpdateStateChanged -= UpdateService_StateChanged;
        if (_artworkImage is not null)
        {
            ArtworkSourceProperty?.RemoveValueChanged(_artworkImage, OnArtworkChanged);
            _artworkImage = null;
        }
        SettingsManager.SettingsChanged -= Settings_Changed;
        ApplicationThemeManager.Changed -= Theme_Changed;
        SystemParameters.StaticPropertyChanged -= SystemParameters_Changed;
        SystemEvents.DisplaySettingsChanged -= DisplaySettings_Changed;
        Translations.LanguageChanged -= Language_Changed;
        Closed -= Window_Closed;
        Resources.Clear();
        Content = null;
    }
}
