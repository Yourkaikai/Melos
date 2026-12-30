using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using AFMediaBar.Views.Pages;
using Microsoft.Extensions.DependencyInjection;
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
    private readonly SettingsPersistenceService _persistence;
    private TaskbarFullPanelWindow? Player => _panelOwner as TaskbarFullPanelWindow;
    private bool _refreshingSessions;
    private Image? _artworkImage;

    /// <summary>用户从顶部更新提示条点击查看更新时触发。 / Raised when the user clicks to inspect updates from the top notice strip.</summary>
    public event EventHandler? NavigateToAboutUpdateRequested;

    /// <summary>用户从底部点击打开完整设置窗口时触发。 / Raised when the user clicks to open the full settings window from the footer.</summary>
    public event EventHandler? OpenAllSettingsRequested;

    /// <summary>用户点击打开全屏专注歌词模式并选定目标显示器时触发。 / Raised when the user requests Focus lyrics mode for a specific display target.</summary>
    public event Action<FocusDisplayTarget>? FocusLyricsRequested;

    private (Color Surface, Color Accent, bool Dark, bool HighContrast, bool Glass)? _appliedPalette;
    private readonly ResourceDictionary _settingsPalette = new();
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
        _persistence = App.Services.GetRequiredService<SettingsPersistenceService>();
        _persistence.RetryUserDefaultsRead();
        _artworkImage = owner.FindName("ArtworkImage") as Image;
        _updateService = updateService ?? App.Services.GetService(typeof(UpdateService)) as UpdateService;
        InitializeComponent();
        string? openingLyricColor = null;
        LyricColorPicker.EditingStarted += () => openingLyricColor = SettingsManager.Current.FullPanelPresentation.CardLyricColor;
        LyricColorPicker.EditingCanceled += () =>
        {
            if (_closed) return;
            SetLyricColor(openingLyricColor);
            RefreshLyricColor(SettingsManager.Current.FullPanelPresentation);
        };
        FullPanelPresentationSettings? opening = null;
        SolidCustomColorPicker.EditingStarted += () => opening = SettingsManager.Current.FullPanelPresentation;
        SolidCustomColorPicker.EditingCanceled += () =>
        {
            if (_closed || opening is null) return;
            var current = SettingsManager.Current.FullPanelPresentation;
            SettingsManager.SetFullPanelPresentationSettings(current with
            {
                SolidFollowArtwork = opening.Value.SolidFollowArtwork,
                SolidBackgroundColor = opening.Value.SolidBackgroundColor
            });
            RefreshSolidColorPicker(SettingsManager.Current.FullPanelPresentation, syncTextBox: true);
        };
        BuildMelodyChoices(InterludeChoices);
        BuildMelodyChoices(MelodyChoices);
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
        SettingsManager.UserDefaultsChanged += UserDefaults_Changed;
        _persistence.SaveStatusChanged += UserDefaults_Changed;
        ApplicationThemeManager.Changed += Theme_Changed;
        SystemParameters.StaticPropertyChanged += SystemParameters_Changed;
        SystemEvents.DisplaySettingsChanged += DisplaySettings_Changed;
        Translations.LanguageChanged += Language_Changed;
        Closed += Window_Closed;
    }

    private void Placement_Changed(object? sender, EventArgs e) => PositionBesideCard();

    /// <summary>在宿主展开卡片可视边界变化后重新贴靠侧栏。/ Repositions the preferences sheet beside the owner panel when its visual bounds change.</summary>
    internal void RefreshMotion()
    {
        if (!_closed) RefreshControlMotionStrength(SettingsManager.Current.FullPanelPresentation);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _lastDockedRect = null;
        Dispatcher.InvokeAsync(PositionBesideCard, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    internal void RepositionToOwner() => PositionBesideCard();

    private void PositionBesideCard()
    {
        if (!TryResolvePlacementContext(out var work, out var card, out var physLeft, out var physTop, out var sx, out var sy))
            return;

        // Snap the 10-DIP shadow on both sides separately. Otherwise WPF rounds an odd
        // total (35 px at 175%) differently as the sheet expands or collapses.
        var inset = ResolveShadowInsets(sx, sy);
        if (SheetMotionRoot.Margin != inset) SheetMotionRoot.Margin = inset;
        double verticalInset = inset.Top + inset.Bottom;
        double horizontalInset = inset.Left + inset.Right;
        // A fixed viewport keeps the tab targets still, even beside a bottom-anchored card.
        double surfaceHeight = Math.Min(452, work.Height);
        if (_userPositioned && NativeMethods.GetWindowRect(new WindowInteropHelper(this).Handle, out var positioned))
        {
            var grip = new Point((positioned.Left + positioned.Right) * .5, positioned.Top + 24 * sy);
            if (!MonitorUtil.GetMonitors().Any(m => m.workArea.Contains(grip)))
                _userPositioned = false;
        }
        if (_userPositioned || !work.IntersectsWith(card))
        {
            MaxHeight = surfaceHeight + verticalInset;
            return;
        }

        // Place the painted surface in work-area coordinates. The transparent shadow is
        // outside that rectangle and may extend past the work area near a taskbar.
        var available = ResolveSheetBounds(work, card, new Size(
            Math.Max(1, Math.Min(Width, MaxWidth) - horizontalInset), surfaceHeight));
        bool beside = available.Left >= card.Right || available.Right <= card.Left;
        bool anchorBottom = beside ? available.Bottom <= card.Bottom + 0.5 : available.Bottom <= card.Top;
        MaxHeight = available.Height + verticalInset;
        SheetMotionRoot.VerticalAlignment = VerticalAlignment.Stretch;

        _towardCard = available.Left >= card.Right ? new Vector(-7, 0)
            : available.Right <= card.Left ? new Vector(7, 0)
            : new Vector(0, available.Top >= card.Bottom ? -6 : 6);

        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;

        if (SizeToContent != SizeToContent.Manual)
            SizeToContent = SizeToContent.Manual;
        if (Math.Abs(Height - MaxHeight) > 0.5 || double.IsNaN(Height))
            Height = MaxHeight;

        var rect = ResolveDockedPixels(available, inset, anchorBottom, physLeft, physTop, sx, sy);
        if (_lastDockedRect != rect || !NativeMethods.GetWindowRect(handle, out var actual) ||
            actual.Left != rect.X || actual.Top != rect.Y || actual.Right - actual.Left != rect.W || actual.Bottom - actual.Top != rect.H)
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

    internal static Thickness ResolveShadowInsets(double sx, double sy)
    {
        double x = Math.Round(10 * sx) / sx;
        double y = Math.Round(10 * sy) / sy;
        return new Thickness(x, y, x, y);
    }

    internal static (int X, int Y, int W, int H) ResolveDockedPixels(
        Rect available, Thickness inset, bool anchorBottom, double physLeft, double physTop, double sx, double sy)
    {
        // Round the anchored edge first, so a half-pixel shadow cannot round twice at 125/175%.
        int height = Math.Max(1, (int)Math.Round((available.Height + inset.Top + inset.Bottom) * sy));
        int bottom = (int)Math.Round(physTop + available.Bottom * sy);
        return (
            X: (int)Math.Round(physLeft + available.Left * sx) - (int)Math.Round(inset.Left * sx),
            Y: anchorBottom ? bottom + (int)Math.Round(inset.Bottom * sy) - height
                : (int)Math.Round(physTop + available.Top * sy) - (int)Math.Round(inset.Top * sy),
            W: Math.Max(1, (int)Math.Round((available.Width + inset.Left + inset.Right) * sx)),
            H: height
        );
    }

    internal static Rect ResolveSheetBounds(Rect workArea, Rect card, Size sheet)
    {
        const double gap = 12;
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
                // Leave room for the header, a settings row and the expanded reset confirmation.
                if (room >= 240) height = Math.Min(height, room);
                y = openAbove ? card.Top - gap - height : card.Bottom + gap;
            }
        }
        if ((x >= card.Right || x + width <= card.Left) && y < workArea.Top)
        {
            // Prefer the matching top edge near a top taskbar. When neither edge fits,
            // align to the edge with more space and keep the controls scrollable.
            double roomAbove = card.Bottom - workArea.Top, roomBelow = workArea.Bottom - card.Top;
            if (roomBelow >= height || roomBelow > roomAbove)
            {
                height = Math.Min(height, Math.Max(1, roomBelow));
                y = card.Top;
            }
            else
            {
                height = Math.Min(height, Math.Max(1, roomAbove));
                y = card.Bottom - height;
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
        bool glassEnabled = SettingsManager.Current.Appearance.SettingsGlassEnabled;
        var palette = (theme.Surface, theme.Accent, theme.IsDark, highContrast, glassEnabled);
        if (_appliedPalette == palette) return;

        var layers = _settingsPalette.MergedDictionaries;
        if (layers.Count == 0)
        {
            SettingsOverlay.Register(_settingsPalette, SheetSurface);
            layers.Add(new ResourceDictionary());
            layers.Add(SettingsGlassPalette.CreateFlyoutGlass(theme.IsDark, highContrast, glassEnabled));
            Resources.MergedDictionaries.Add(_settingsPalette);
        }
        else if (_appliedPalette is not { } previous || previous.Dark != theme.IsDark || previous.HighContrast != highContrast ||
                 previous.Glass != glassEnabled)
            layers[1] = SettingsGlassPalette.CreateFlyoutGlass(theme.IsDark, highContrast, glassEnabled);
        _appliedPalette = palette;
        SettingsGlassPalette.ApplyPanelPreferences(layers[0], theme, highContrast);
        RefreshLyricColor(SettingsManager.Current.FullPanelPresentation);
        SheetShadow.Visibility = highContrast || !glassEnabled ? Visibility.Collapsed : Visibility.Visible;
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
            if (solidColorChanged || previous?.CausticsMaterial != preferences.CausticsMaterial ||
                previous?.AuroraMaterial != preferences.AuroraMaterial || reconcileControls)
                PanelThemeSamples.Apply(this, _artworkImage?.Source, preferences);
            if (_displayedSections != sections || reconcileControls)
                SectionPicker.ShowSections(sections);
            if (_displayedSections != sections || previous?.LyricsVisible != preferences.LyricsVisible ||
                previous?.SquareSleeve != preferences.SquareSleeve ||
                previous?.HideArtwork != preferences.HideArtwork || reconcileControls)
            {
                bool lyrics = preferences.LyricsVisible;
                bool sleeve = !preferences.LyricsVisible && sections.MediaControlsVisible && sections.MediaInfoVisible && !preferences.HideArtwork;
                LyricsLayoutButton.IsChecked = lyrics;
                WideLayoutButton.IsChecked = sleeve && !preferences.SquareSleeve;
                SquareLayoutButton.IsChecked = sleeve && preferences.SquareSleeve;
            }
            if (themeChanged || reconcileControls)
            {
                DefaultThemeButton.IsChecked = preferences.VisualTheme == PlayerVisualTheme.Default;
                CausticsThemeButton.IsChecked = preferences.VisualTheme == PlayerVisualTheme.Caustics;
                AuroraThemeButton.IsChecked = preferences.VisualTheme == PlayerVisualTheme.Aurora;
                SolidColorThemeButton.IsChecked = preferences.VisualTheme == PlayerVisualTheme.SolidColor;
                if (themeChanged) MaterialStatus.Text = string.Empty;
            }
            if (themeChanged || solidColorChanged || reconcileControls || rebuildPresetOptions)
                RefreshSolidColorPicker(preferences, syncTextBox: true);
            if (previous?.MotionIntensityPercent != preferences.MotionIntensityPercent || reconcileControls)
            {
                RefreshControlMotionStrength(preferences);
                MotionSlider.Value = preferences.MotionIntensityPercent;
                MotionValue.Text = preferences.MotionIntensityPercent.ToString(CultureInfo.CurrentCulture) + "%";
            }
            if (DotsInLyricLineCheckBox.IsChecked != preferences.DotsInLyricLine)
                DotsInLyricLineCheckBox.IsChecked = preferences.DotsInLyricLine;
            DotsInLyricLineCheckBox.Visibility = ShowDotPlacement(preferences)
                ? Visibility.Visible : Visibility.Collapsed;
            if (previous?.InterludeStyle != preferences.InterludeStyle || reconcileControls)
                SelectMelody(InterludeChoices, preferences.InterludeStyle);
            if (previous?.MelodyStyle != preferences.MelodyStyle || reconcileControls)
                SelectMelody(MelodyChoices, preferences.MelodyStyle);
            if (_displayedLanguageMode != languageMode || reconcileControls || rebuildPresetOptions)
            {
                RefreshLanguageSample(languageMode);
                BilingualLanguageButton.IsChecked = languageMode == LyricsLanguageMode.Bilingual;
                OriginalLanguageButton.IsChecked = languageMode == LyricsLanguageMode.OriginalOnly;
                TranslationFirstLanguageButton.IsChecked = languageMode == LyricsLanguageMode.TranslationFirst;
            }
            if (LyricDrumCheckBox.IsChecked != preferences.LyricDrumEnabled) LyricDrumCheckBox.IsChecked = preferences.LyricDrumEnabled;
            if (previous?.CardLyricColor != preferences.CardLyricColor || previous is null || reconcileControls || themeChanged)
                RefreshLyricColor(preferences);
            if (CapsuleNextLineCheckBox.IsChecked != capsuleNextLine) CapsuleNextLineCheckBox.IsChecked = capsuleNextLine;
            if (FocusPaletteCheckBox.IsChecked != preferences.UseFocusPalette) FocusPaletteCheckBox.IsChecked = preferences.UseFocusPalette;
            if (HideArtworkCheckBox.IsChecked != preferences.HideArtwork) HideArtworkCheckBox.IsChecked = preferences.HideArtwork;
            if (CompactCheckBox.IsChecked != preferences.Compact) CompactCheckBox.IsChecked = preferences.Compact;
            if (StayOpenCheckBox.IsChecked != preferences.StayOpen) StayOpenCheckBox.IsChecked = preferences.StayOpen;
            if (rebuildPresetOptions) { MaterialStatus.Text = string.Empty; RefreshMaterialPresetOptions(); }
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

    private void RefreshLyricColor(FullPanelPresentationSettings preferences)
    {
        string? chosen = preferences.CardLyricColor;
        AutoLyricColor.IsChecked = chosen is null;
        bool highContrast = SystemParameters.HighContrast;
        AutoLyricColor.IsEnabled = LyricColorPicker.IsEnabled = !highContrast;
        if (!LyricColorPicker.IsEditing)
            LyricColorPicker.Hex = chosen ?? ColorHex.Format(Player?.AutomaticCardLyricColor ?? Colors.White);
        if (!highContrast && ColorHex.TryParse(chosen, out var requested) &&
            TryFindResource("AfSettingsWellBrush") is SolidColorBrush surface)
        {
            var preview = new SolidColorBrush(CardLyricColor.Fit(requested, surface.Color));
            preview.Freeze();
            SamplePrimary.Foreground = preview;
        }
        else SamplePrimary.ClearValue(TextBlock.ForegroundProperty);
    }

    private static void SetLyricColor(string? hex) =>
        SettingsManager.SetFullPanelPresentationSettings(SettingsManager.Current.FullPanelPresentation with { CardLyricColor = hex });

    private void LyricColorPicker_ColorChanged(object? sender, EventArgs e)
    {
        if (!_closed && !_loading && !SystemParameters.HighContrast) SetLyricColor(LyricColorPicker.Hex);
    }

    private void AutoLyricColor_Click(object sender, RoutedEventArgs e)
    {
        if (!_closed && !_loading && !SystemParameters.HighContrast)
            SetLyricColor(AutoLyricColor.IsChecked == true ? null : LyricColorPicker.Hex);
    }

    private void RefreshSolidColorPicker(FullPanelPresentationSettings preferences, bool syncTextBox)
    {
        bool followArtwork = preferences.SolidFollowArtwork;
        var artwork = _artworkImage?.Source;
        bool focusPalette = preferences.UseFocusPalette && !SystemParameters.HighContrast;
        var solidColor = SolidCardThemePalette.ResolveEffectiveSolidColor(artwork, preferences, focusPalette);
        string activeHex = ColorHex.Format(solidColor);
        string customHex = SolidCardThemePalette.NormalizeHex(preferences.SolidBackgroundColor);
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

        if (!SolidCustomColorPicker.IsEditing && !string.Equals(SolidCustomColorPicker.Hex, activeHex, StringComparison.OrdinalIgnoreCase))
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

    private void Page_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right) || Keyboard.Modifiers != ModifierKeys.None ||
            e.OriginalSource is not RadioButton tab) return;

        var direction = e.Key == Key.Left ? FocusNavigationDirection.Left : FocusNavigationDirection.Right;
        if (tab.MoveFocus(new TraversalRequest(direction)) && Keyboard.FocusedElement is RadioButton next &&
            next.Parent == sender)
        {
            next.IsChecked = true;
            e.Handled = true;
        }
    }

    internal static bool ShowDotPlacement(FullPanelPresentationSettings preferences) =>
        preferences.InterludeStyle == PanelMelodyStyle.Dots || preferences.MelodyStyle == PanelMelodyStyle.Dots;

    private void Page_Checked(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not RadioButton page || ControlsPage is null) return;
        LyricColorPicker.DismissPopup();
        DismissMaterialColorEditors();
        CloseResetPrompt(restoreFocus: false);
        DesignPage.Visibility = page == DesignTab ? Visibility.Visible : Visibility.Collapsed;
        LyricsPage.Visibility = page == LyricsTab ? Visibility.Visible : Visibility.Collapsed;
        ControlsPage.Visibility = page == ControlsTab ? Visibility.Visible : Visibility.Collapsed;
        PreferencesScroll.ScrollToTop();
    }

    private void RefreshLanguageSample(LyricsLanguageMode mode)
    {
        var sample = new LyricLine(0, 3, Translations.Get("Quick.OriginalLine"))
        {
            Translation = Translations.Get("Quick.TranslatedLine")
        };
        var card = LyricLanguagePresentationPolicy.ResolveLine(sample, LyricLanguagePresentationPolicy.OutsideCapsule(mode));
        SamplePrimary.Text = card.PrimaryText;
        SampleSecondary.Text = card.SecondaryText;
        SampleSecondary.Visibility = card.SecondaryText.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        SampleCapsule.Text = LyricLanguagePresentationPolicy.ResolveLine(sample, mode).PrimaryText;
        var next = new LyricLine(3, 6, Translations.Get("Quick.NextLine"))
        {
            Translation = Translations.Get("Quick.NextTranslation")
        };
        SampleNextLine.Text = "–  " + LyricLanguagePresentationPolicy.ResolveLine(next, mode).PrimaryText;
    }

    private void BuildMelodyChoices(Panel choices)
    {
        // The direct parent is the radio group. Leave GroupName empty so two open sheets stay independent.
        var style = (Style)FindResource("MelodyChoice");
        foreach (var option in Enum.GetValues<PanelMelodyStyle>())
        {
            var button = new RadioButton { Style = style, Tag = option.ToString() };
            button.SetResourceReference(ContentControl.ContentProperty, "Loc.Panel.Preferences.MelodyStyle." + option);
            button.SetResourceReference(ToolTipProperty, "Loc.Panel.Preferences.MelodyHint." + option);
            button.SetResourceReference(AutomationProperties.HelpTextProperty, "Loc.Panel.Preferences.MelodyHint." + option);
            button.Checked += MelodyStyle_Checked;
            choices.Children.Add(button);
        }
    }

    private static void SelectMelody(Panel choices, PanelMelodyStyle selected)
    {
        foreach (RadioButton choice in choices.Children)
            choice.IsChecked = Equals(choice.Tag, selected.ToString());
    }

    private void MelodyStyle_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string name } choice ||
            !Enum.TryParse<PanelMelodyStyle>(name, out var style)) return;

        var settings = SettingsManager.Current.FullPanelPresentation;
        SettingsManager.SetFullPanelPresentationSettings(choice.Parent == InterludeChoices
            ? settings with { InterludeStyle = style }
            : settings with { MelodyStyle = style });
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
        else if (sender == DotsInLyricLineCheckBox) current = current with { DotsInLyricLine = value };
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

    private void RefreshResetAvailability()
    {
        ResetPreferencesButton.IsEnabled = CanResetPanel(_persistence);
        var reason = _persistence.CanRestoreDefaults ? null : Translations.Get(
            _persistence.IsStartupReadPending ? "Settings.Save.ReadPending" :
            _persistence.IsUserDefaultsDamaged ? "Settings.Save.DefaultsDamaged" : "Settings.Save.DefaultsPending");
        ResetPreferencesButton.ToolTip = reason;
        ToolTipService.SetShowOnDisabled(ResetPreferencesButton, reason is not null);
        AutomationProperties.SetHelpText(ResetPreferencesButton, reason ?? string.Empty);
    }

    internal static bool CanResetPanel(SettingsPersistenceService persistence) =>
        persistence.CanRestoreDefaults && SettingsManager.CanReset(SettingsResetScope.FullPanel);

    private AppSettings? _confirmedDefaults;

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (!CanResetPanel(_persistence)) return;
        _confirmedDefaults = SettingsManager.UserDefaults;
        PanelResetTitle.Text = Translations.Get(SettingsResetDialog.TitleKey);
        PreferencesFooter.Visibility = Visibility.Collapsed;
        PanelResetPrompt.Visibility = Visibility.Visible;
        CancelPanelReset.Focus();
    }

    private void CloseResetPrompt(bool restoreFocus)
    {
        if (PanelResetPrompt.Visibility != Visibility.Visible) return;
        _confirmedDefaults = null;
        PanelResetPrompt.Visibility = Visibility.Collapsed;
        PreferencesFooter.Visibility = Visibility.Visible;
        RefreshResetAvailability();
        if (restoreFocus)
            (ResetPreferencesButton.IsEnabled ? ResetPreferencesButton : OpenAllSettingsButton).Focus();
    }

    private void CancelPanelReset_Click(object sender, RoutedEventArgs e) => CloseResetPrompt(restoreFocus: true);

    private void ConfirmPanelReset_Click(object sender, RoutedEventArgs e)
    {
        if (PanelResetPrompt.Visibility != Visibility.Visible) return;
        if (CanResetPanel(_persistence) && ReferenceEquals(_confirmedDefaults, SettingsManager.UserDefaults))
            SettingsManager.ResetFullPanel();
        CloseResetPrompt(restoreFocus: true);
    }

    private void UserDefaults_Changed(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(() =>
        {
            if (_closed) return;
            if (!_persistence.CanRestoreDefaults || !ReferenceEquals(_confirmedDefaults, SettingsManager.UserDefaults))
                CloseResetPrompt(restoreFocus: PanelResetPrompt.IsKeyboardFocusWithin);
            RefreshResetAvailability();
        });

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
        // Re-selecting a layout can restore hidden sections or unhide artwork.
        var sections = SettingsManager.Current.TaskbarExperience.FullPanel;
        if (sender != LyricsLayoutButton && (!sections.MediaControlsVisible ||
            !sections.MediaInfoVisible || SettingsManager.Current.FullPanelPresentation.HideArtwork))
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
            FlyToSecondaryFocusButton.ToolTip = $"{secondaryTitle} · {secondarySubtitle}";
            AutomationProperties.SetName(FlyToSecondaryFocusButton, $"{secondaryTitle} · {secondarySubtitle}");

            StayOnPrimaryFocusTitle.Text = primaryTitle;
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
        PositionBesideCard();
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
        LyricColorPicker.DismissPopup();
        DismissMaterialColorEditors();
        AnimateSheet(open: false);
    }

    private void AnimateSheet(bool open, bool firstShow = false)
    {
        var sheet = (FrameworkElement)Content;
        var motion = FullPanelPresentationPolicy.ResolveMotion(MotionPolicy.ResolveCurrent(), SettingsManager.Current.FullPanelPresentation);
        var offset = motion.UseDecorativeEffects
            ? _towardCard * Math.Min(1, SettingsManager.Current.FullPanelPresentation.MotionIntensityPercent / 100d)
            : new Vector();
        if (firstShow)
        {
            _sheetOffset.X = offset.X;
            _sheetOffset.Y = offset.Y;
        }
        sheet.IsHitTestVisible = open;
        var duration = open ? motion.StandardDuration : motion.ExitDuration;
        var ease = open ? ChoiceSlideEase : SheetExitEase;
        GlassControlMotion.Animate(_sheetOffset, TranslateTransform.XProperty, open ? 0 : offset.X, duration, motion.UseTransitions, easing: ease);
        GlassControlMotion.Animate(_sheetOffset, TranslateTransform.YProperty, open ? 0 : offset.Y, duration, motion.UseTransitions, easing: ease);
        GlassControlMotion.Animate(sheet, OpacityProperty, open ? 1 : 0, duration, motion.UseTransitions, completed: () =>
        {
            if (!open && _dismissing && !_closed) Close();
        }, easing: ease);
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.LeftButton == MouseButtonState.Pressed)
        {
            var start = new Point(Left, Top);
            if (_closed || _dismissing || !IsVisible || Mouse.LeftButton != MouseButtonState.Pressed) return;
            try { DragMove(); }
            catch (InvalidOperationException) { return; }
            if (_closed || _dismissing) return;
            if (start != new Point(Left, Top)) _userPositioned = true;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;

        e.Handled = true;
        if (PanelResetPrompt.Visibility == Visibility.Visible)
        {
            CloseResetPrompt(restoreFocus: true);
            return;
        }
        if (LyricColorPicker.ClosePopupOnEscape() || SolidCustomColorPicker.ClosePopupOnEscape() ||
            MaterialColor1.ClosePopupOnEscape() || MaterialColor2.ClosePopupOnEscape() || MaterialColor3.ClosePopupOnEscape())
            return;

        if (SessionSourceCombo.IsDropDownOpen)
            SessionSourceCombo.IsDropDownOpen = false;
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
                if (_closed) return;
                CloseResetPrompt(restoreFocus: PanelResetPrompt.IsKeyboardFocusWithin);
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
        PanelThemeSamples.Apply(this, _artworkImage?.Source, presentation);
        RefreshLyricColor(presentation);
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
                PanelThemeSamples.Apply(this, _artworkImage?.Source, SettingsManager.Current.FullPanelPresentation);
                RefreshControlMotionStrength(SettingsManager.Current.FullPanelPresentation);
            });
        if (e.PropertyName == nameof(SystemParameters.WorkArea)) Dispatcher.InvokeAsync(PositionBesideCard);
    }

    private void DisplaySettings_Changed(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(() =>
        {
            if (_closed) return;
            RefreshFocusDisplayChoices(repositionIfChanged: true);
            PositionBesideCard();
        });

    private void Language_Changed(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(() =>
        {
            if (_closed) return;
            CloseResetPrompt(restoreFocus: PanelResetPrompt.IsKeyboardFocusWithin);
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
        SettingsManager.UserDefaultsChanged -= UserDefaults_Changed;
        _persistence.SaveStatusChanged -= UserDefaults_Changed;
        ApplicationThemeManager.Changed -= Theme_Changed;
        SystemParameters.StaticPropertyChanged -= SystemParameters_Changed;
        SystemEvents.DisplaySettingsChanged -= DisplaySettings_Changed;
        Translations.LanguageChanged -= Language_Changed;
        Closed -= Window_Closed;
        Resources.MergedDictionaries.Remove(_settingsPalette);
        Resources.Clear();
        Content = null;
    }
}
