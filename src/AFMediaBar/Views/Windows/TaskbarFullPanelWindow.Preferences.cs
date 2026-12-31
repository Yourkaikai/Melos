using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Wpf.Ui.Appearance;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarFullPanelWindow
{
    private static FullPanelPreferencesWindow? _panelPreferencesWindow;
    private FullPanelPresentationSettings _lastPanelPreferences;
    private bool _preferencesDisposed;
    private bool _restoreSettingsButtonFocus;
    private double _gearOpacityTarget;
    private bool _showSquareSleeve;
    private bool _qqLegacyNoticeDismissed;

    internal FullPanelPresentationSettings PanelPreferences => SettingsManager.Current.FullPanelPresentation;
    internal bool IsPanelPinned => PanelPreferences.StayOpen;
    private bool KeepsPanelOpen => IsPanelPinned || _isResizing || _isSpringResetting || ReferenceEquals(_panelPreferencesWindow?.Owner, this) ||
        PanelMenuIsOpen || VolumeSlider?.IsMouseCaptureWithin == true || DeviceCombo?.IsDropDownOpen == true;
    private bool PanelMenuIsOpen => MelodyHoverHintButton?.ContextMenu?.IsOpen == true;
    internal double PanelMotionStrength => PanelPreferences.MotionIntensityPercent / 100d;
    // Input isolation is unrelated to graphics capability. Keep the established
    // Win10 decoration budget without downgrading lyric motion on Win11.
    private bool LightTaskbarEffects => _anchorEdge.HasValue && Environment.OSVersion.Version.Build < 22000;

    private MotionProfile ResolveContentMotion() => _displaySuspended
        ? MotionPolicy.Resolve(clientAreaAnimation: false, highContrast: false, lowPerformance: false)
        : FullPanelPresentationPolicy.ResolveMotion(MotionPolicy.ResolveCurrent(), PanelPreferences);

    private MotionProfile ResolvePanelMotion() =>
        TransitionFor(ResolveContentMotion(), LightTaskbarEffects);

    internal IReadOnlyList<MediaSessionOption> PanelSessionOptions =>
        _mediaSessionService.GetSelectableSessionsSnapshot(discoverWebPlayers: true);
    internal event Action<IReadOnlyList<MediaSessionOption>> PanelSessionOptionsChanged
    {
        add => _mediaSessionService.SessionsChanged += value;
        remove => _mediaSessionService.SessionsChanged -= value;
    }

    internal void SelectPanelSession(string key) => _mediaSessionService.SelectSession(key);

    private void InitializePanelPreferences()
    {
        var melodyMenu = MelodyHoverHintButton.ContextMenu;
        melodyMenu.PlacementTarget = MelodyHoverHintButton;
        melodyMenu.Resources.MergedDictionaries.Add(Resources);
        foreach (var style in Enum.GetValues<PanelMelodyStyle>())
        {
            var item = new MenuItem { Tag = style, IsCheckable = true };
            item.SetResourceReference(MenuItem.HeaderProperty, "Loc.Panel.Preferences.MelodyStyle." + style);
            item.Click += MelodyStyleItem_Click;
            melodyMenu.Items.Add(item);
        }
        var placement = new MenuItem { IsCheckable = true, Margin = new Thickness(0, 8, 0, 1.5) };
        placement.SetResourceReference(MenuItem.HeaderProperty, "Loc.Panel.Preferences.DotsInLyricLine");
        placement.SetResourceReference(ToolTipProperty, "Loc.Panel.Preferences.DotsInLyricLineHint");
        placement.Click += MelodyStyleItem_Click;
        melodyMenu.Items.Add(placement);

        _lastPanelPreferences = PanelPreferences.Normalize();
        _activePanelScale = _lastPanelPreferences.PanelScale;
        PanelRoot.MouseEnter += (_, _) => UpdateGearVisibility();
        PanelRoot.MouseLeave += (_, _) => UpdateGearVisibility();
        PanelQuickActions.MouseEnter += (_, _) => UpdateGearVisibility();
        PanelQuickActions.MouseLeave += (_, _) => UpdateGearVisibility();
        PanelQuickActions.IsKeyboardFocusWithinChanged += (_, _) => UpdateGearVisibility();
        PanelQuickActions.SizeChanged += (_, _) => SyncPanelActionSpacing();
        CompactTrackHeader.SizeChanged += (_, _) => SyncCompactTitleWidth();
        CompactTrackArtist.IsVisibleChanged += (_, _) => SyncCompactTitleWidth();
        PanelResizeScaleBadge.IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && MediaInfoSection.Visibility != Visibility.Visible) SyncPanelActionSpacing();
        };
        IsVisibleChanged += (_, _) => UpdateGearVisibility();
        SettingsManager.SettingsChanged += PanelPreferences_Changed;
        ApplicationThemeManager.Changed += PanelTheme_Changed;
        SystemParameters.StaticPropertyChanged += PanelSystemParameters_Changed;
        GlassControlMotion.SetMotionStrength(PanelRoot, PanelMotionStrength);
        ApplyPanelDensity();
        PanelGradFlow.AttachPointer(PanelRoot);
        ApplyPlayerVisualTheme();
        RefreshCardPopupGlass();
        UpdatePanelPreferenceButtons();
    }

    private void PanelPreferences_Changed(object? sender, SettingsChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppSettings.Appearance))
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (!_preferencesDisposed && !_isClosing) RefreshCardPopupGlass();
            });
            return;
        }
        if (e.PropertyName is nameof(AppSettings.LyricsLanguageMode) or nameof(AppSettings.LyricsSyllableHighlightEnabled))
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (!_preferencesDisposed && !_isClosing) UpdateLyrics();
            });
            return;
        }
        if (e.PropertyName is not null and not nameof(AppSettings.FullPanelPresentation)) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (_preferencesDisposed || _isClosing) return;
            var next = PanelPreferences;
            if (next == _lastPanelPreferences && e.PropertyName is not null) return;
            bool melodyChanged = next.MelodyStyle != _lastPanelPreferences.MelodyStyle ||
                                 next.InterludeStyle != _lastPanelPreferences.InterludeStyle ||
                                 next.DotsInLyricLine != _lastPanelPreferences.DotsInLyricLine;
            bool pinChanged = next.StayOpen != _lastPanelPreferences.StayOpen;
            bool layoutChanged = next.LyricsVisible != _lastPanelPreferences.LyricsVisible;
            bool densityChanged = next.Compact != _lastPanelPreferences.Compact ||
                layoutChanged ||
                next.SquareSleeve != _lastPanelPreferences.SquareSleeve ||
                next.HideArtwork != _lastPanelPreferences.HideArtwork;
            bool scaleChanged = Math.Abs(next.PanelScale - _lastPanelPreferences.PanelScale) > 0.0005;
            bool motionChanged = next.MotionIntensityPercent != _lastPanelPreferences.MotionIntensityPercent;
            bool drumChanged = next.LyricDrumEnabled != _lastPanelPreferences.LyricDrumEnabled;
            bool lyricColorChanged = next.CardLyricColor != _lastPanelPreferences.CardLyricColor;
            bool themeChanged = next.VisualTheme != _lastPanelPreferences.VisualTheme;
            bool focusPaletteChanged = next.UseFocusPalette != _lastPanelPreferences.UseFocusPalette;
            bool materialChanged = next.GetMaterial() != _lastPanelPreferences.GetMaterial();
            var oldMaterial = _lastPanelPreferences.GetMaterial();
            var material = next.GetMaterial();
            bool paletteChanged = themeChanged || focusPaletteChanged || material.FollowArtwork != oldMaterial.FollowArtwork ||
                material.Color1 != oldMaterial.Color1 || material.Color2 != oldMaterial.Color2 || material.Color3 != oldMaterial.Color3;
            _lastPanelPreferences = next;
            if (!_isResizing && !_isSpringResetting && (scaleChanged || e.PropertyName is null))
                _activePanelScale = next.Normalize().PanelScale;
            if (themeChanged || materialChanged || focusPaletteChanged)
            {
                if (themeChanged) StopPlaybackMotion();
                if (paletteChanged)
                {
                    _hasArtworkPalette = false;
                    RefreshPanelResizeCursors();
                    ApplyCapsuleGlassAppearance();
                }
                ApplyPlayerVisualTheme();
                ApplyQQMusicLegacyStripTheme();
                SyncStandbyVisualState();
                UpdatePlaybackMotion();
            }
            if (lyricColorChanged)
                ApplyCurrentLyricColor(UsesFocusPalette, false, TimeSpan.Zero);
            if (motionChanged || drumChanged)
            {
                if (motionChanged)
                {
                    GlassControlMotion.SetMotionStrength(PanelRoot, PanelMotionStrength);
                    StopPlaybackMotion();
                    ApplyMotionEffects();
                    UpdatePlaybackMotion();
                }
                SettlePanelLyricTransition();
                ApplyRestingDrumGeometry();
            }
            if (densityChanged || themeChanged || drumChanged || (scaleChanged && !_isResizing && !_isSpringResetting))
            {
                if (layoutChanged)
                {
                    ApplyFullPanelSettings(animate: false);
                    ConfigureProgressTimer();
                    if (IsVisible) RevealReadingLayout(next.LyricsVisible);
                }
                else ApplyPanelDensity();
                UpdateLayout();
                if (IsVisible && _anchor is { } anchor && _targetMonitorDeviceId is { } monitor)
                    PositionNear(anchor, monitor);
            }
            if (pinChanged || e.PropertyName is null) UpdatePanelPreferenceButtons();
            if (densityChanged || e.PropertyName is null) SyncPanelLyricsToggle();
            if (densityChanged || melodyChanged || motionChanged || drumChanged || themeChanged || paletteChanged || e.PropertyName is null) UpdateLyrics();
        });
    }

    private void RevealReadingLayout(bool lyrics)
    {
        var layer = lyrics ? (FrameworkElement)LyricTheaterRoot : PanoramicCaption;
        var shift = lyrics ? LyricTheaterShift : PanoramicCaptionShift;
        bool animate = ResolvePanelMotion().UseDecorativeEffects && PanelMotionStrength > 0;
        double strength = Math.Min(1, PanelMotionStrength);
        // Move the reading layer only. The seek target and transport never move under the pointer.
        if (!shift.HasAnimatedProperties)
            shift.X = animate ? (lyrics ? 9 : -12) * strength : 0;
        if (!layer.HasAnimatedProperties)
            layer.Opacity = animate ? 1 - .72 * strength : 1;
        GlassControlMotion.Animate(shift, TranslateTransform.XProperty, 0, TimeSpan.FromMilliseconds(501), animate);
        GlassControlMotion.Animate(layer, OpacityProperty, 1, TimeSpan.FromMilliseconds(312), animate);
    }

    /// <summary>
    /// Adapts the unified rectangular album color-field geometry cleanly across Normal/Compact density,
    /// Lyrics on/off, and user section visibility toggles.
    /// </summary>
    private void ApplyPanelDensity()
    {
        if (HeroDeck is null || MediaInfoSection is null || MediaControlsSection is null || LiveLyricsCard is null || CantileverDockHost is null)
            return;

        double availableWidth = Math.Max(1, _panelWorkArea.Width - FullPanelResizePolicy.BaseShadowMarginHorizontal * 2.0);
        var content = FullPanelContentLayout.Resolve(_sections, PanelPreferences, availableWidth);
        bool compact = content.Compact;
        bool lyricsOn = content.Lyrics;
        bool infoVisible = content.Cover;
        bool panoramic = content.Panoramic;
        bool showSleeve = content.Square || panoramic;
        _showSquareSleeve = content.Square;
        double cardWidth = content.Width;
        double cardHeight = content.Height;
        MediaInfoSection.Visibility = infoVisible ? Visibility.Visible : Visibility.Collapsed;
        MediaInfoSection.IsHitTestVisible = infoVisible;
        if (infoVisible && MediaInfoSection.Opacity < 0.05)
            MediaInfoSection.Opacity = 1.0;

        var layout = FullPanelResizePolicy.ResolveLayout(
            cardWidth,
            cardHeight,
            GetSourceFollowStripExtraHeight(),
            _activePanelScale,
            _panelWorkArea);
        _activePanelScale = layout.RequestedScale;
        _effectivePanelScale = layout.EffectiveScale;
        WorkAreaScale.ScaleX = WorkAreaScale.ScaleY = layout.EffectiveScale;
        if (!_panelFixedEnvelopeActive)
        {
            PanelRoot.Margin = new Thickness(layout.MarginHorizontal, layout.MarginTop, layout.MarginHorizontal, layout.MarginBottom);
            Width = layout.WindowWidth;
        }
        HeroDeck.Width = cardWidth;
        HeroDeck.Height = cardHeight;
        if (SourceFollowStrip is not null)
            SourceFollowStrip.Width = cardWidth;
        if (QQMusicLegacyStrip is not null)
            QQMusicLegacyStrip.Width = cardWidth;
        CardClipGeometry.Rect = new Rect(0, 0, cardWidth, cardHeight);

        double coverSide = _showSquareSleeve ? cardWidth : infoVisible ? cardHeight : 0;
        MediaInfoSection.Width = panoramic ? cardWidth : coverSide;
        PanoramicPortrait.Visibility = panoramic ? Visibility.Visible : Visibility.Collapsed;
        ArtworkImage.Visibility = panoramic ? Visibility.Collapsed : Visibility.Visible;
        PanoramicCaption.Visibility = content.Caption ? Visibility.Visible : Visibility.Collapsed;
        if (CompactTrackHeader is not null)
            CompactTrackHeader.Visibility = content.ShowTrackHeader(_snapshot.Lyrics?.Document.Lines.Count > 0) ? Visibility.Visible : Visibility.Collapsed;
        TitleText.FontSize = compact ? 15.5 : 16.5;
        TitleViewport.Height = TitleText.MaxHeight = 24;
        RefreshGearInk();
        MediaInfoSection.Height = panoramic ? cardHeight : coverSide;
        MediaInfoSection.VerticalAlignment = VerticalAlignment.Top;
        if (SleeveContactShadow is not null)
            SleeveContactShadow.Visibility = infoVisible && !showSleeve ? Visibility.Visible : Visibility.Collapsed;
        double coverInset = _showSquareSleeve ? 0 : coverSide;
        double rightWidth = Math.Max(220, cardWidth - coverInset);
        MediaControlsSection.Margin = new Thickness(panoramic ? 0 : coverInset, _showSquareSleeve ? coverSide : 0, 0, 0);
        MediaControlsSection.Width = panoramic ? cardWidth : rightWidth;
        ArrangeAlbumLights(coverInset, rightWidth, cardHeight);
        ArrangePlaybackTime(_showSquareSleeve, panoramic);

        ReadingArea.Visibility = content.Transport || lyricsOn ? Visibility.Visible : Visibility.Collapsed;
        SyncSleeveCaptionVisibility();
        TimelineRow.Visibility = PlaybackTimeHost.Visibility = PanelLyricsToggle.Visibility =
            content.Transport ? Visibility.Visible : Visibility.Collapsed;
        LyricTheaterRoot.Visibility = lyricsOn ? Visibility.Visible : Visibility.Collapsed;
        double readingBottom = !content.Dock ? (compact ? 12 : 14)
            : lyricsOn ? (compact ? 64 : 68) : _showSquareSleeve ? 54 : Math.Max(5, cardHeight / 2 - 40);
        double readingLeft = panoramic ? Math.Round(cardWidth * 0.52) : 24;
        ReadingArea.Margin = new Thickness(readingLeft, compact ? 12 : 14, 22, readingBottom);
        LiveLyricsCard.Visibility = lyricsOn ? Visibility.Visible : Visibility.Collapsed;
        CantileverDockHost.Visibility = content.Dock ? Visibility.Visible : Visibility.Collapsed;
        DockSurface.Visibility = PlayButton.Visibility = content.Transport ? Visibility.Visible : Visibility.Collapsed;
        AudioTriggerHost.Visibility = content.Audio ? Visibility.Visible : Visibility.Collapsed;
        DockDivider.Visibility = Visibility.Collapsed;

        // Keep a title and artist when the playback section is off. Reserve a separate right
        // column for settings and optional audio, even with a long title and a small cover.
        CantileverDockHost.VerticalAlignment = VerticalAlignment.Bottom;
        if (content.Caption)
        {
            PanoramicCaption.MaxWidth = panoramic ? Math.Min(406, cardWidth - 80) : double.PositiveInfinity;
            PanoramicCaption.VerticalAlignment = panoramic ? VerticalAlignment.Bottom : VerticalAlignment.Center;
            PanoramicCaption.Margin = panoramic ? new Thickness(28, 12, 48, compact ? 62 : 86)
                : content.Transport ? new Thickness(24, 14, 48, 52)
                : new Thickness(coverInset + 20, 10, 58, 10);
        }
        CantileverDockHost.Margin = panoramic ? new Thickness(23, 0, 17, compact ? 10 : 15)
            : new Thickness(20, 0, 16, 16);

        SyncPanelLyricsToggle();
        SyncPanelActionSpacing();
        SyncStandbyVisualState();
    }

    // The top row reserves the space occupied by controls even when their ink fades out.
    private double PanelActionWidth => Math.Max(58, PanelQuickActions?.ActualWidth ?? 0)
        + (MediaInfoSection?.Visibility == Visibility.Collapsed &&
           PanelResizeScaleBadge?.Visibility == Visibility.Visible ? 62 : 0);

    internal static double CompactTitleLimit(double width, bool artist) =>
        artist ? width - Math.Min(82, width * .36) : width;

    private void SyncCompactTitleWidth()
    {
        if (_preferencesDisposed || !CompactTrackHeader.IsVisible) return;
        CompactTrackTitle.MaxWidth =
            CompactTitleLimit(CompactTrackHeader.ActualWidth, CompactTrackArtist.IsVisible);
    }

    private void SyncPanelActionSpacing()
    {
        if (_preferencesDisposed) return;
        SyncPanelResizeBadgePosition();
        // Match the row's optical center to the 28 DIP actions at y=12.
        CompactTrackHeader.Height = 2 * (26 - ReadingArea.Margin.Top);
        CompactTrackHeader.Margin = new Thickness(0, 0, PanelActionWidth + 12, 0);
        if (PanoramicCaption.Visibility == Visibility.Visible && PanoramicPortrait.Visibility != Visibility.Visible)
        {
            var margin = PanoramicCaption.Margin;
            PanoramicCaption.Margin = new Thickness(margin.Left, margin.Top, PanelActionWidth + 22, margin.Bottom);
        }
        ApplyAdaptiveLyricDrumSpacing();
    }

    private void ArrangePlaybackTime(bool square, bool panoramic)
    {
        // The same clock follows the seek bar above the controls on the square sleeve.
        Panel host = square ? TimelineRow : DockActions;
        if (PlaybackTimeHost.Parent != host)
        {
            if (_audioDockOpen) SetAudioDock(false, false);
            ((Panel)PlaybackTimeHost.Parent).Children.Remove(PlaybackTimeHost);
            host.Children.Insert(0, PlaybackTimeHost);
            Grid.SetColumn(PlaybackTimeHost, square ? 1 : 0);
        }
        PlaybackTimeHost.Margin = square ? new Thickness(12, 0, 0, 0) : default;
        PlaybackTimeHost.HorizontalAlignment = HorizontalAlignment.Stretch;
        TimelineRow.Margin = panoramic ? new Thickness(27, 0, 23, PanelPreferences.Compact ? 50 : 59)
            : square ? new Thickness(18, 0, 15, 57)
            : PanelPreferences.LyricsVisible && MediaControlsSection.Visibility == Visibility.Visible
                ? new Thickness(MediaControlsSection.Margin.Left + 24, 0, 22, 60)
                : default;
        TimelineAvailable.Margin = square ? new Thickness(0, -4, 0, 4) : default;
    }

    private void SyncSleeveCaptionVisibility()
    {
        bool sleeve = ArtworkBorder.Visibility == Visibility.Visible;
        // Leave the same top clearance for the gear as for a source label on the bare turntable.
        if (StandbySleeveVisual is not null)
            StandbySleeveVisual.SleeveLayout = !sleeve ? StandbySleeveLayout.Centered
                : _showSquareSleeve ? StandbySleeveLayout.SourceAndCaption : StandbySleeveLayout.Captioned;
        bool panoramic = PanoramicPortrait.Visibility == Visibility.Visible;
        PanoramicBackdrop.Visibility = sleeve && panoramic ? Visibility.Visible : Visibility.Collapsed;
        MediaTextPanel.Visibility = SleeveCaptionBackdrop.Visibility = sleeve && !panoramic &&
            MediaInfoSection.Visibility == Visibility.Visible && ReadingArea.Visibility == Visibility.Visible
                ? Visibility.Visible : Visibility.Collapsed;
        if (_outgoingCaptions is not null) _outgoingCaptions.Visibility = MediaTextPanel.Visibility;
    }

    internal void SelectPresentationLayout(bool lyricsVisible, bool squareSleeve)
    {
        if (_preferencesDisposed || _isClosing) return;

        PanelLayoutSelection.Select(lyricsVisible ? PanelLayoutChoice.Lyrics
            : squareSleeve ? PanelLayoutChoice.Square : PanelLayoutChoice.Wide);
    }

    internal void OpenFocusLyricsFromPreferences(FocusDisplayTarget target = FocusDisplayTarget.Auto)
    {
        if (_isClosing || _preferencesDisposed) return;

        CloseOwnedPanelPreferences();
        FocusFlightTransitionWindow.FlyAndOpen(
            this,
            HeroDeck,
            _mediaSessionService,
            _activeColorField.FieldStart,
            _activeColorField.FieldMid,
            _activeColorField.FieldEnd,
            _activeColorField.OuterAura,
            target);
    }

    private void ReleasePanelPin()
    {
        if (IsPanelPinned)
            SettingsManager.SetFullPanelPresentationSettings(PanelPreferences with { StayOpen = false });
    }

    internal void OpenPanelPreferences()
    {
        if (_preferencesDisposed || _surfaceDisposed || !IsVisible) return;
        if (_isClosing) ReversePanelClose();

        if (_panelPreferencesWindow is { } previous)
        {
            if (previous.MaterialDialogActive) return;
            if (ReferenceEquals(previous.Owner, this))
            {
                previous.ReactivateSheet();
                return;
            }

            // Preferences are global, but the sheet is anchored to the card that opened it.
            // Close the old owner's sheet without restoring focus to the other display.
            if (previous.Owner is TaskbarFullPanelWindow previousPanel)
                previousPanel.CloseOwnedPanelPreferences();
            else
                return;
        }

        var settings = new FullPanelPreferencesWindow(this, _updateService);
        _panelPreferencesWindow = settings;
        settings.NavigateToAboutUpdateRequested += PreferencesWindow_NavigateToAboutUpdateRequested;
        settings.OpenAllSettingsRequested += PreferencesWindow_OpenAllSettingsRequested;
        settings.FocusLyricsRequested += OpenFocusLyricsFromPreferences;
        settings.Closing += PreferencesWindow_Closing;
        settings.Closed += PreferencesWindow_Closed;
        SetAudioDock(false, false);
        MelodyHoverHintButton.ContextMenu.IsOpen = false;
        settings.Show();
        UpdateGearVisibility();
    }

    private void PreferencesWindow_NavigateToAboutUpdateRequested(object? sender, EventArgs e)
    {
        if (_isClosing || _preferencesDisposed) return;

        CloseOwnedPanelPreferences();
        Application.Current.Windows.OfType<MainWindow>().FirstOrDefault()?.OpenAboutUpdateSettings();
    }

    private void PreferencesWindow_OpenAllSettingsRequested(object? sender, EventArgs e)
    {
        if (_isClosing || _preferencesDisposed) return;

        CloseOwnedPanelPreferences();
        Application.Current.Windows.OfType<MainWindow>().FirstOrDefault()?.OpenAllSettings();
    }

    private void CloseOwnedPanelPreferences()
    {
        if (_panelPreferencesWindow is not { MaterialDialogActive: false } settings || !ReferenceEquals(settings.Owner, this)) return;

        _panelPreferencesWindow = null;
        settings.NavigateToAboutUpdateRequested -= PreferencesWindow_NavigateToAboutUpdateRequested;
        settings.OpenAllSettingsRequested -= PreferencesWindow_OpenAllSettingsRequested;
        settings.FocusLyricsRequested -= OpenFocusLyricsFromPreferences;
        settings.Closing -= PreferencesWindow_Closing;
        settings.Closed -= PreferencesWindow_Closed;
        settings.Close();
        UpdateGearVisibility();
        ReviewPanelFocusAfterPopup();
    }

    private void PreferencesWindow_Closing(object? sender, CancelEventArgs e) =>
        _restoreSettingsButtonFocus = sender is FullPanelPreferencesWindow { IsActive: true };

    private void PreferencesWindow_Closed(object? sender, EventArgs e)
    {
        if (sender is not FullPanelPreferencesWindow settings) return;

        settings.NavigateToAboutUpdateRequested -= PreferencesWindow_NavigateToAboutUpdateRequested;
        settings.OpenAllSettingsRequested -= PreferencesWindow_OpenAllSettingsRequested;
        settings.FocusLyricsRequested -= OpenFocusLyricsFromPreferences;
        settings.Closing -= PreferencesWindow_Closing;
        settings.Closed -= PreferencesWindow_Closed;
        if (ReferenceEquals(_panelPreferencesWindow, settings)) _panelPreferencesWindow = null;
        UpdateGearVisibility();
        bool restoreFocus = _restoreSettingsButtonFocus;
        _restoreSettingsButtonFocus = false;
        Dispatcher.InvokeAsync(() => RestorePanelFocusAsync(restoreFocus), DispatcherPriority.Background);
    }

    private async Task RestorePanelFocusAsync(bool restoreFocus)
    {
        long exit = _panelExitVersion;
        bool Current() => !_preferencesDisposed && !_isClosing && IsVisible &&
            exit == _panelExitVersion && _panelPreferencesWindow is null;
        if (!Current()) return;
        bool active = IsActive || (restoreFocus && await ActivatePanelAsync());
        if (!Current()) return;
        if (active && IsActive) PanelMoreButton.Focus();
        else if (!_passiveForeground.HasValue) ReviewPanelFocusAfterPopup();
    }

    private void UpdatePanelPreferenceButtons()
    {
        if (PanelMoreButton is null) return;
        bool pinned = IsPanelPinned;
        if (!pinned && (_pinnedPlacement.HasValue || _panelGrab.HasValue))
        {
            EndPanelDrag(commit: false, reposition: false);
            CancelResizeForPanelPlacement();
            _pinnedPlacement = null;
            // Even small moves skipped by the regular anti-jitter threshold
            // matter when returning from a different monitor.
            RestorePanelAnchor();
        }
        PanelDragHandle.Visibility = pinned ? Visibility.Visible : Visibility.Collapsed;
        UpdateGearVisibility();
        PanelMoreButton.SetResourceReference(ToolTipProperty, pinned
            ? "Loc.Panel.Utility.SettingsPinned" : "Loc.Panel.Utility.Settings");
    }

    private void RefreshGearInk()
    {
        if (PanelMoreButton is null) return;

        // Only the two full-bleed layouts put the gear directly on top of the photo.
        // Otherwise leave it on the same dynamic ink as the transport controls.
        Color? corner = null;
        if ((_showSquareSleeve || PanoramicPortrait.Visibility == Visibility.Visible) &&
            ArtworkColorSampler.TrySample(ArtworkImage.Source, out var sample))
            corner = _showSquareSleeve ? sample.SquareCorner : sample.PanoramaCorner;

        if (corner is not Color background || SystemParameters.HighContrast)
        {
            PanelMoreButton.ClearValue(Control.ForegroundProperty);
            return;
        }

        var ink = SolidCardThemePalette.ResolvePrimaryInk(background);
        if (PanelMoreButton.ReadLocalValue(Control.ForegroundProperty) is SolidColorBrush current && current.Color == ink)
            return;

        var brush = new SolidColorBrush(ink);
        brush.Freeze();
        PanelMoreButton.Foreground = brush;
    }

    // BUG-658: buttons stay where a listener found them, including while the pointer is still.
    internal static double QuickActionOpacity(bool onCard, bool interacting, bool highContrast) =>
        interacting || highContrast ? 1 : onCard ? .76 : 0;

    private void UpdateGearVisibility()
    {
        if (_preferencesDisposed || PanelQuickActions is null) return;
        bool open = ReferenceEquals(_panelPreferencesWindow?.Owner, this);
        var motion = ResolvePanelMotion();
        bool highContrast = SystemParameters.HighContrast;
        bool animate = IsVisible && motion.UseTransitions && PanelMotionStrength > 0 && !highContrast;
        UpdateGearFill(open, animate && motion.UseDecorativeEffects ? motion.PositionDuration : TimeSpan.Zero);
        bool keyboard = PanelQuickActions.IsKeyboardFocusWithin && InputManager.Current.MostRecentInputDevice is KeyboardDevice;
        bool interacting = open || _panelGrab.HasValue || PanelMenuIsOpen || PanelQuickActions.IsMouseOver || keyboard;
        double opacity = QuickActionOpacity(PanelRoot.IsMouseOver || _melodyHoverQaOverride, interacting, highContrast);
        PanelQuickActions.IsHitTestVisible = opacity > 0;
        if (animate && _gearOpacityTarget == opacity) return;
        _gearOpacityTarget = opacity;
        GlassControlMotion.Animate(PanelMoreIcon, OpacityProperty, opacity,
            TimeSpan.FromMilliseconds(interacting ? 95 : opacity > 0 ? 145 : 190), animate);
    }

    private void UpdateGearFill(bool open, TimeSpan turnDuration)
    {
        bool opening = open && PanelMoreIcon.Tag is not "PreferencesOpen";
        PanelMoreIcon.Tag = open ? "PreferencesOpen" : null;
        if (turnDuration == TimeSpan.Zero)
        {
            PanelMoreIcon.RenderTransform = Transform.Identity;
            return;
        }

        // Let a quick dismissal or re-open finish the current turn without snapping back.
        if (!opening || PanelMoreIcon.RenderTransform is RotateTransform { HasAnimatedProperties: true }) return;

        // One tooth of the six-tooth glyph. Finish at zero for a sharp, unrotated resting edge.
        var turn = new RotateTransform(-60);
        PanelMoreIcon.RenderTransform = turn;
        GlassControlMotion.Animate(turn, RotateTransform.AngleProperty, 0, turnDuration, true);
    }

    private void PanelFocusButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        OpenFocusLyricsFromPreferences(FocusDisplayTarget.Primary);
    }

    private void PanelMoreButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        OpenPanelPreferences();
    }

    private void PanelMoreButton_RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenPanelPreferences();
    }

    private void PanelMoreButton_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Apps && (e.Key != Key.F10 || Keyboard.Modifiers != ModifierKeys.Shift)) return;

        e.Handled = true;
        if (!e.IsRepeat) OpenPanelPreferences();
    }

    private void ReviewPanelFocusAfterPopup()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (_preferencesDisposed || _isClosing || !IsVisible || IsActive || KeepsPanelOpen || _quickLaunchMenuOpen) return;
            if (IsMouseOver)
                _passiveForeground ??= Classes.Interop.NativeMethods.GetForegroundWindow();
            else
                RequestClose();
        }));
    }

    private void PanelTheme_Changed(ApplicationTheme theme, Color accent) =>
        Dispatcher.InvokeAsync(() =>
        {
            if (!_preferencesDisposed && !_isClosing) RefreshCardPopupGlass();
        });

    private void PanelSystemParameters_Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SystemParameters.HighContrast) or nameof(SystemParameters.ClientAreaAnimation))
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (!_preferencesDisposed && !_isClosing)
                {
                    _hasArtworkPalette = false;
                    RefreshPanelResizeCursors();
                    ApplyCapsuleGlassAppearance();
                    ApplyQQMusicLegacyStripTheme();
                    RefreshCardPopupGlass();
                    SyncStandbyVisualState();
                    RefreshPanelMotion();
                    UpdatePlaybackMotion();
                }
            });
        }
    }

    private void DisposePanelPreferences()
    {
        _preferencesDisposed = true;
        if (MelodyHoverHintButton?.ContextMenu is { } melodyMenu)
        {
            melodyMenu.IsOpen = false;
            foreach (var entry in melodyMenu.Items.OfType<MenuItem>())
                entry.Click -= MelodyStyleItem_Click;
            melodyMenu.Items.Clear();
            melodyMenu.Resources.MergedDictionaries.Clear();
            melodyMenu.PlacementTarget = null;
        }
        SettingsManager.SettingsChanged -= PanelPreferences_Changed;
        ApplicationThemeManager.Changed -= PanelTheme_Changed;
        SystemParameters.StaticPropertyChanged -= PanelSystemParameters_Changed;
        HoverTitleMarquee.SetEnabled(TitleText, false);
        CloseOwnedPanelPreferences();
    }

    private void SyncQQMusicLegacyNotice()
    {
        if (QQMusicLegacyStrip is null || QQMusicLegacyNoticeText is null)
            return;

        bool shouldShow = !_qqLegacyNoticeDismissed &&
            _snapshot.IsConnected &&
            string.Equals(_snapshot.SourceId, QQMusicPlaybackMonitor.SourceId, StringComparison.OrdinalIgnoreCase) &&
            QQMusicProgress.IsLegacyClientDetected;

        if (!shouldShow)
        {
            if (QQMusicLegacyStrip.Visibility != Visibility.Collapsed)
            {
                QQMusicLegacyStrip.Visibility = Visibility.Collapsed;
                RepositionAfterLegacyStripChange();
            }
            return;
        }

        string version = !string.IsNullOrWhiteSpace(QQMusicProgress.LegacyClientVersion)
            ? QQMusicProgress.LegacyClientVersion.Trim()
            : $"<{QQMusicProgress.MinimumSupportedMajorVersion}";
        QQMusicLegacyNoticeText.Text = string.Format(
            CultureInfo.CurrentCulture,
            Translations.Get("Panel.FullPanel.QQMusicLegacyNotice"),
            version);
        if (HeroDeck is { Width: > 0 })
            QQMusicLegacyStrip.Width = HeroDeck.Width;

        bool becameVisible = QQMusicLegacyStrip.Visibility != Visibility.Visible;
        if (becameVisible)
            QQMusicLegacyStrip.Visibility = Visibility.Visible;

        ApplyQQMusicLegacyStripTheme();

        if (becameVisible)
            RepositionAfterLegacyStripChange();
    }

    private void ApplyQQMusicLegacyStripTheme()
    {
        if (QQMusicLegacyStrip is null || QQMusicLegacyStrip.Visibility != Visibility.Visible)
            return;

        bool light = _activeColorField.IsLightSurface;
        var fieldMid = _activeColorField.FieldMid;
        var bg = new SolidColorBrush(Color.FromArgb(light ? (byte)0xF4 : (byte)0xEC, fieldMid.R, fieldMid.G, fieldMid.B));
        bg.Freeze();
        var rim = new SolidColorBrush(light ? Color.FromArgb(0x28, 0x18, 0x16, 0x14) : Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
        rim.Freeze();
        var strongInk = new SolidColorBrush(_activeColorField.DockInkStrong);
        strongInk.Freeze();
        var softInk = new SolidColorBrush(_activeColorField.DockInk);
        softInk.Freeze();

        QQMusicLegacyStrip.Background = bg;
        QQMusicLegacyStrip.BorderBrush = rim;
        if (QQMusicLegacyNoticeIcon is not null)
            QQMusicLegacyNoticeIcon.Foreground = strongInk;
        if (QQMusicLegacyNoticeText is not null)
            QQMusicLegacyNoticeText.Foreground = strongInk;
        if (QQMusicLegacyDismissButton is not null)
            QQMusicLegacyDismissButton.Foreground = softInk;
    }

    private void QQMusicLegacyDismissButton_Click(object sender, RoutedEventArgs e)
    {
        _qqLegacyNoticeDismissed = true;
        if (QQMusicLegacyStrip is not null)
            QQMusicLegacyStrip.Visibility = Visibility.Collapsed;
        RepositionAfterLegacyStripChange();
    }

    private void QQMusicLegacyStrip_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.HeightChanged && QQMusicLegacyStrip is { Visibility: Visibility.Visible })
            RepositionAfterLegacyStripChange();
    }

    private void RepositionAfterLegacyStripChange()
    {
        if (IsVisible && !_gpuResizeActive && !_isResizing && !_isSpringResetting &&
            _anchor is { } anchor && _targetMonitorDeviceId is { } monitor)
        {
            UpdateLayout();
            PositionNear(anchor, monitor);
        }
    }
}
