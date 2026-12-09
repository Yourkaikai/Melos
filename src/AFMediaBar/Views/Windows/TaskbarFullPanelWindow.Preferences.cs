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
    private bool _showSquareSleeve;
    private bool _qqLegacyNoticeDismissed;

    internal FullPanelPresentationSettings PanelPreferences => SettingsManager.Current.FullPanelPresentation;
    internal bool IsPanelPinned => PanelPreferences.StayOpen;
    private bool KeepsPanelOpen => IsPanelPinned || _isResizing || _isSpringResetting || ReferenceEquals(_panelPreferencesWindow?.Owner, this) ||
        PanelMenuIsOpen || AudioFlyoutPopup?.IsOpen == true || DeviceCombo?.IsDropDownOpen == true;
    private bool PanelMenuIsOpen => MelodyHoverHintButton?.ContextMenu?.IsOpen == true;
    internal double PanelMotionStrength => PanelPreferences.MotionIntensityPercent / 100d;
    private MotionProfile ResolvePanelMotion() => _displaySuspended
        ? MotionPolicy.Resolve(clientAreaAnimation: false, highContrast: false, lowPerformance: false)
        : FullPanelPresentationPolicy.ResolveMotion(MotionPolicy.ResolveCurrent(), PanelPreferences);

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
        _lastPanelPreferences = PanelPreferences.Normalize();
        _activePanelScale = _lastPanelPreferences.PanelScale;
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
        if (e.PropertyName is nameof(AppSettings.LyricsLanguageMode))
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
            bool melodyChanged = next.MelodyStyle != _lastPanelPreferences.MelodyStyle;
            bool pinChanged = next.StayOpen != _lastPanelPreferences.StayOpen;
            bool densityChanged = next.Compact != _lastPanelPreferences.Compact ||
                next.LyricsVisible != _lastPanelPreferences.LyricsVisible ||
                next.SquareSleeve != _lastPanelPreferences.SquareSleeve ||
                next.HideArtwork != _lastPanelPreferences.HideArtwork;
            bool scaleChanged = Math.Abs(next.PanelScale - _lastPanelPreferences.PanelScale) > 0.0005;
            bool motionChanged = next.MotionIntensityPercent != _lastPanelPreferences.MotionIntensityPercent;
            bool drumChanged = next.LyricDrumEnabled != _lastPanelPreferences.LyricDrumEnabled;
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
                    ApplyCapsuleGlassAppearance();
                }
                ApplyPlayerVisualTheme();
                ApplyQQMusicLegacyStripTheme();
                SyncStandbyVisualState();
                UpdatePlaybackMotion();
            }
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
                ApplyPanelDensity();
                UpdateLayout();
                if (IsVisible && _anchor is { } anchor && _targetMonitorDeviceId is { } monitor)
                    PositionNear(anchor, monitor);
            }
            if (pinChanged || e.PropertyName is null) UpdatePanelPreferenceButtons();
            if (densityChanged || e.PropertyName is null) SyncPanelLyricsToggle();
            if (densityChanged || melodyChanged || motionChanged || drumChanged || themeChanged || paletteChanged || e.PropertyName is null) UpdateLyrics();
        });
    }

    /// <summary>
    /// Adapts the unified rectangular album color-field geometry cleanly across Normal/Compact density,
    /// Lyrics on/off, and user section visibility toggles.
    /// </summary>
    private void ApplyPanelDensity()
    {
        if (HeroDeck is null || MediaInfoSection is null || MediaControlsSection is null || LiveLyricsCard is null || CantileverDockHost is null)
            return;

        double preferredWidth = PanelPreferences.Compact ? 592 : 636;
        double availableWidth = Math.Max(1, _panelWorkArea.Width - FullPanelResizePolicy.BaseShadowMarginHorizontal * 2.0);
        // Keep a readable two-column layout. Only exceptionally narrow displays scale its controls.
        double wideCardWidth = Math.Clamp(availableWidth, 568, preferredWidth);
        bool compact = PanelPreferences.Compact || wideCardWidth <= 592;
        bool lyricsOn = PanelPreferences.LyricsVisible;
        bool hideArtwork = PanelPreferences.HideArtwork;
        bool infoVisible = _sectionMediaInfoVisible && !hideArtwork;
        MediaInfoSection.Visibility = infoVisible ? Visibility.Visible : Visibility.Collapsed;
        MediaInfoSection.IsHitTestVisible = infoVisible;
        if (infoVisible && MediaInfoSection.Opacity < 0.05)
            MediaInfoSection.Opacity = 1.0;

        bool controlsVisible = MediaControlsSection.Visibility == Visibility.Visible;
        bool audioVisible = AudioControlsSection.Visibility == Visibility.Visible;
        bool transportVisible = TransportButtons.Visibility == Visibility.Visible;
        bool dockVisible = transportVisible || audioVisible;

        bool showSleeve = !lyricsOn && infoVisible && controlsVisible;
        bool textOnlyNoLyricsCard = !infoVisible && (!lyricsOn || !controlsVisible);
        _showSquareSleeve = showSleeve && PanelPreferences.SquareSleeve;
        bool panoramic = showSleeve && !PanelPreferences.SquareSleeve;
        double pureLyricsWidth = Math.Clamp(availableWidth, 432, compact ? 444 : 476);
        double cardWidth = _showSquareSleeve
            ? (compact ? 276 : 292)
            : (infoVisible ? wideCardWidth : pureLyricsWidth);
        double cardHeight = infoVisible
            ? (compact ? 214 : 224)
            : (textOnlyNoLyricsCard
                ? (controlsVisible ? (compact ? 152 : 164) : (compact ? 104 : 114))
                : (compact ? 228 : 240));

        if (_showSquareSleeve) cardHeight = cardWidth + 82;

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
        MediaInfoSection.Width = panoramic ? Math.Round(cardWidth * 0.51) : coverSide;
        PanoramicPortrait.Visibility = panoramic ? Visibility.Visible : Visibility.Collapsed;
        ArtworkImage.Visibility = panoramic ? Visibility.Collapsed : Visibility.Visible;
        MediaInfoSection.OpacityMask = panoramic ? (Brush)FindResource("PanoramicCoverFade") : null;
        MediaTextPanel.Visibility = SleeveCaptionBackdrop.Visibility = panoramic || !infoVisible ? Visibility.Collapsed : Visibility.Visible;
        PanoramicBackdrop.Visibility = panoramic ? Visibility.Visible : Visibility.Collapsed;
        PanoramicCaption.Visibility = panoramic || textOnlyNoLyricsCard ? Visibility.Visible : Visibility.Collapsed;
        if (CompactTrackHeader is not null)
            CompactTrackHeader.Visibility = !infoVisible && lyricsOn && controlsVisible ? Visibility.Visible : Visibility.Collapsed;
        TitleText.FontSize = _showSquareSleeve ? 18 : 15;
        TitleViewport.Height = TitleText.MaxHeight = _showSquareSleeve ? 26 : 22;
        PanelMoreButton.Tag = _showSquareSleeve ? "SquareSleeve" : null;
        MediaInfoSection.Height = panoramic ? cardHeight - 40 : coverSide;
        MediaInfoSection.VerticalAlignment = VerticalAlignment.Top;
        if (SleeveContactShadow is not null)
            SleeveContactShadow.Visibility = infoVisible && !showSleeve ? Visibility.Visible : Visibility.Collapsed;
        double coverInset = _showSquareSleeve ? 0 : coverSide;
        double rightWidth = Math.Max(220, cardWidth - coverInset);
        MediaControlsSection.Margin = new Thickness(panoramic ? 0 : coverInset, _showSquareSleeve ? coverSide : 0, 0, 0);
        MediaControlsSection.Width = panoramic ? cardWidth : rightWidth;
        ArrangeAlbumLights(coverInset, rightWidth, cardHeight);
        ArrangePlaybackTime(_showSquareSleeve, panoramic);

        LyricTheaterRoot.Visibility = lyricsOn && controlsVisible ? Visibility.Visible : Visibility.Collapsed;
        double readingBottom = lyricsOn ? (compact ? 52 : 56) : _showSquareSleeve ? 54 : Math.Max(5, cardHeight / 2 - 40);
        double readingLeft = panoramic ? Math.Round(cardWidth * 0.52) : 24;
        ReadingArea.Margin = new Thickness(readingLeft, compact ? 12 : 14, 22, readingBottom);
        LiveLyricsCard.Visibility = lyricsOn ? Visibility.Visible : Visibility.Collapsed;
        PrevLyricHost.Visibility = lyricsOn ? Visibility.Visible : Visibility.Collapsed;
        // Keep the previous line clear of the 28-DIP settings button on the 4px optical grid.
        PrevLyricHost.Margin = new Thickness(0, 0, 32, compact ? 6 : 8);
        PanelPrevLyricButton.Visibility = lyricsOn && !string.IsNullOrWhiteSpace(PanelPrevLyric.Text) ? Visibility.Visible : Visibility.Hidden;
        NextLyricHost.Visibility = lyricsOn ? Visibility.Visible : Visibility.Collapsed;
        NextLyricHost.Margin = compact ? new Thickness(0, 6, 0, 0) : new Thickness(0, 8, 0, 0);
        if (Next2LyricHost is not null)
        {
            bool showNext2 = lyricsOn && PanelPreferences.LyricDrumEnabled;
            Next2LyricHost.Visibility = showNext2 ? Visibility.Visible : Visibility.Collapsed;
            Next2LyricHost.Margin = compact ? new Thickness(0, 4, 0, 0) : new Thickness(0, 5, 0, 0);
        }

        CantileverDockHost.Visibility = dockVisible ? Visibility.Visible : Visibility.Collapsed;
        DockSurface.Visibility = transportVisible ? Visibility.Visible : Visibility.Collapsed;
        PlayButton.Visibility = transportVisible ? Visibility.Visible : Visibility.Collapsed;
        AudioTriggerHost.Visibility = audioVisible ? Visibility.Visible : Visibility.Collapsed;
        DockDivider.Visibility = Visibility.Collapsed;

        // Keep the transport on the bottom rail in both cover and text-only caption layouts.
        bool compactStrip = !infoVisible && !lyricsOn && !textOnlyNoLyricsCard;
        CantileverDockHost.VerticalAlignment = lyricsOn || showSleeve || textOnlyNoLyricsCard ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        if (panoramic)
            PanoramicCaption.Margin = new Thickness(Math.Round(cardWidth * 0.52), 16, 48, 70);
        else if (textOnlyNoLyricsCard)
            PanoramicCaption.Margin = controlsVisible
                ? new Thickness(24, 14, 48, 52)
                : new Thickness(24, 14, 48, 14);
        CantileverDockHost.Margin = panoramic ? new Thickness(22, 0, 22, 11)
            : lyricsOn || showSleeve || textOnlyNoLyricsCard ? new Thickness(20, 0, 16, 16)
            : compactStrip ? new Thickness(20, 0, 48, 4)
            : new Thickness(20, 0, 16, 4);
        // The square sleeve is a separate, much narrower arrangement. Preserve its original hit boxes rather than forcing this rail into it.
        DockActions.Margin = _showSquareSleeve ? default : new Thickness(0, 0, 30, 0);
        if (PanelMoreButton is not null)
        {
            if (_showSquareSleeve)
            {
                PanelMoreButton.VerticalAlignment = VerticalAlignment.Top;
                PanelMoreButton.Margin = new Thickness(0, 12, 16, 0);
            }
            else
            {
                // Settings remains reachable when the media and audio sections are both disabled.
                PanelMoreButton.VerticalAlignment = compactStrip ? VerticalAlignment.Center : VerticalAlignment.Bottom;
                var dockMargin = CantileverDockHost.Margin;
                double centering = (CantileverDockHost.Height - PanelMoreButton.Height) * 0.5;
                PanelMoreButton.Margin = new Thickness(0, 0, dockMargin.Right, dockMargin.Bottom + centering);
            }
        }

        // Span the rail so the clock and optional actions cannot shift its center.
        Grid.SetColumnSpan(DockSurface, panoramic ? 3 : 1);
        DockSurface.HorizontalAlignment = panoramic ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        DockSurface.MinWidth = panoramic ? 164 : 0;

        SyncPanelLyricsToggle();
        ApplyAdaptiveLyricDrumSpacing();
        SyncStandbyVisualState();
    }

    private void ArrangePlaybackTime(bool square, bool panoramic)
    {
        // The same clock follows the seek bar above the controls on the square sleeve.
        Panel host = square ? TimelineRow : panoramic ? CantileverDockHost : DockActions;
        if (PlaybackTimeHost.Parent != host)
        {
            ((Panel)PlaybackTimeHost.Parent).Children.Remove(PlaybackTimeHost);
            host.Children.Insert(0, PlaybackTimeHost);
            Grid.SetColumn(PlaybackTimeHost, square ? 1 : 0);
        }
        PlaybackTimeHost.Margin = square ? new Thickness(12, 0, 0, 0) : default;
        PlaybackTimeHost.HorizontalAlignment = panoramic ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        TimelineRow.Margin = panoramic ? new Thickness(22, 0, 22, 49)
            : square ? new Thickness(18, 0, 15, 57) : default;
        TimelineAvailable.Margin = square ? new Thickness(0, -4, 0, 4) : default;
    }

    internal void SelectPresentationLayout(bool lyricsVisible, bool squareSleeve)
    {
        if (_preferencesDisposed || _isClosing) return;

        var experience = SettingsManager.Current.TaskbarExperience;
        var sections = experience.FullPanel;
        var requiredSections = sections with
        {
            MediaControlsVisible = true,
            MediaInfoVisible = !lyricsVisible || sections.MediaInfoVisible
        };
        if (requiredSections != sections)
            SettingsManager.SetTaskbarExperienceSettings(experience with { FullPanel = requiredSections });

        var preferences = PanelPreferences;
        SettingsManager.SetFullPanelPresentationSettings(preferences with
        {
            LyricsVisible = lyricsVisible,
            SquareSleeve = lyricsVisible ? preferences.SquareSleeve : squareSleeve,
            HideArtwork = lyricsVisible ? preferences.HideArtwork : false
        });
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

    internal static bool TryReactivatePanelPreferences()
    {
        if (_panelPreferencesWindow is not { } settings) return false;

        settings.ReactivateSheet();
        return true;
    }

    internal void OpenPanelPreferences()
    {
        if (TryReactivatePanelPreferences() || _preferencesDisposed || _surfaceDisposed || !IsVisible) return;
        if (_isClosing) ReversePanelClose();

        var settings = new FullPanelPreferencesWindow(this, _updateService);
        _panelPreferencesWindow = settings;
        settings.NavigateToAboutUpdateRequested += PreferencesWindow_NavigateToAboutUpdateRequested;
        settings.OpenAllSettingsRequested += PreferencesWindow_OpenAllSettingsRequested;
        settings.FocusLyricsRequested += OpenFocusLyricsFromPreferences;
        settings.Closing += PreferencesWindow_Closing;
        settings.Closed += PreferencesWindow_Closed;
        AudioFlyoutPopup.IsOpen = false;
        MelodyHoverHintButton.ContextMenu.IsOpen = false;
        settings.Show();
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
        if (_panelPreferencesWindow is not { } settings || !ReferenceEquals(settings.Owner, this)) return;

        _panelPreferencesWindow = null;
        settings.NavigateToAboutUpdateRequested -= PreferencesWindow_NavigateToAboutUpdateRequested;
        settings.OpenAllSettingsRequested -= PreferencesWindow_OpenAllSettingsRequested;
        settings.FocusLyricsRequested -= OpenFocusLyricsFromPreferences;
        settings.Closing -= PreferencesWindow_Closing;
        settings.Closed -= PreferencesWindow_Closed;
        settings.Close();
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
        bool restoreFocus = _restoreSettingsButtonFocus;
        _restoreSettingsButtonFocus = false;
        Dispatcher.InvokeAsync(() =>
        {
            if (_preferencesDisposed || _isClosing || !IsVisible || _panelPreferencesWindow is not null) return;

            if (IsActive || (restoreFocus && Activate())) PanelMoreButton.Focus();
            else if (!IsMouseOver && !KeepsPanelOpen) RequestClose();
        }, DispatcherPriority.Background);
    }

    private void UpdatePanelPreferenceButtons()
    {
        if (PanelMoreButton is null) return;
        bool pinned = IsPanelPinned;
        if (PanelMoreIcon is not null)
        {
            PanelMoreIcon.Filled = pinned;
            PanelMoreIcon.Opacity = pinned ? 1.0 : 0.72;
        }
        if (PanelMorePinnedPill is not null)
            PanelMorePinnedPill.Opacity = pinned ? 0.56 : 0.0;
        PanelMoreButton.SetResourceReference(ToolTipProperty, pinned
            ? "Loc.Panel.Utility.SettingsPinned" : "Loc.Panel.Utility.Settings");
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
            if (!_preferencesDisposed && !_isClosing && !IsActive && !IsMouseOver && !KeepsPanelOpen)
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
        if (e.PropertyName == nameof(SystemParameters.HighContrast))
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (!_preferencesDisposed && !_isClosing)
                {
                    RefreshCardPopupGlass();
                    SyncStandbyVisualState();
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
