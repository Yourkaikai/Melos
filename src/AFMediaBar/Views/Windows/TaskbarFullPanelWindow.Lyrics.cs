using System.Windows;
using System.Windows.Controls;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarFullPanelWindow
{
    private bool _updatingPanelLyricsToggle;
    private bool _panelLyricSweepIncomplete;
    private PanelLyricRows _panelLyricRows;
    private LyricsLanguageMode _panelLyricLanguageMode = LyricsLanguageMode.Bilingual;
    private LyricLine? _panelActiveTimingLine;
    private LyricLine? _cachedResolvedActiveLine;
    private LyricsLanguageMode _cachedResolvedLanguageMode = LyricsLanguageMode.Bilingual;
    private LyricDisplayContent _cachedResolvedActiveContent;
    private bool _hasCachedResolvedActiveContent;
    private bool? _lastContextCanSeek;
    private double? _prevLyricSeekSeconds;
    private double? _nextLyricSeekSeconds;
    private double? _next2LyricSeekSeconds;
    private double? _panelLyricLatchedPosition;
    private DateTimeOffset _panelLyricLatchedAt;
    private bool _panelLyricLatchedPlaying;
    private LyricDocument? _translationDocument;
    private LyricsLanguageMode? _translationButtonMode;
    private LyricsLanguageMode _resumeBilingualMode = LyricsLanguageMode.Bilingual;

    internal static bool HasSecondaryLyrics(LyricDocument? document) =>
        document?.Lines.Any(line => LyricLanguagePresentationPolicy
            .ResolveLine(line, LyricsLanguageMode.Bilingual).SecondaryText.Length > 0) == true;

    private void SyncTranslationButton(LyricDocument? document)
    {
        if (PanelTranslationButton is null) return;
        // Check the whole song once, not the line currently passing through the drum.
        if (!ReferenceEquals(_translationDocument, document))
        {
            _translationDocument = document;
            bool available = HasSecondaryLyrics(document);
            PanelTranslationButton.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        }
        var language = SettingsManager.Current.LyricsLanguageMode;
        if (_translationButtonMode == language) return;
        _translationButtonMode = language;
        bool enabled = language != LyricsLanguageMode.OriginalOnly;
        if (enabled) _resumeBilingualMode = language;
        PanelTranslationFill.Visibility = enabled ? Visibility.Visible : Visibility.Hidden;
        PanelTranslationButton.SetResourceReference(ToolTipProperty, enabled
            ? "Loc.Panel.FullPanel.HideTranslation"
            : "Loc.Panel.FullPanel.ShowTranslation");
    }

    private void PanelTranslationButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_isClosing || PanelTranslationButton.Visibility != Visibility.Visible) return;
        SettingsManager.SetLyricsLanguageMode(SettingsManager.Current.LyricsLanguageMode == LyricsLanguageMode.OriginalOnly
            ? _resumeBilingualMode : LyricsLanguageMode.OriginalOnly);
    }

    private void SyncPanelLyricsToggle()
    {
        if (PanelLyricsToggle is null) return;
        _updatingPanelLyricsToggle = true;
        try { PanelLyricsToggle.IsChecked = PanelPreferences.LyricsVisible; }
        finally { _updatingPanelLyricsToggle = false; }
        UpdatePanelLyricsToggleLabel();
    }

    private void UpdatePanelLyricsToggleLabel() => PanelLyricsToggle.SetResourceReference(
        ToolTipProperty, PanelLyricsToggle.IsChecked == true
            ? "Loc.Panel.FullPanel.LyricsHide"
            : "Loc.Panel.FullPanel.LyricsToggle");

    private void PanelLyricsToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingPanelLyricsToggle || _isClosing) return;
        UpdatePanelLyricsToggleLabel();
        bool visible = PanelLyricsToggle.IsChecked == true;
        if (visible != PanelPreferences.LyricsVisible)
            SettingsManager.SetFullPanelPresentationSettings(PanelPreferences with { LyricsVisible = visible });
    }

    private void UpdatePanelLyricLine()
    {
        if (_isClosing || _panelLyricMotionDisposed || PanelCurrentLyric is null) return;
        SyncTranslationButton(PanelPreferences.LyricsVisible ? _snapshot.Lyrics?.Document : null);
        if (!PanelPreferences.LyricsVisible)
        {
            _lyricPresenter.Update(null, 0);
            _lastPanelLyric = string.Empty;
            _panelActiveTimingLine = null;
            ResetPanelLyricMotion();
            ClearContextLyricLines();
            SyncMelodyStageState(PanelMelodyStageMode.Hidden, animate: false);
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var position = ResolvePanelLyricPosition(now);
        var document = _snapshot.Lyrics?.Document;
        var update = _lyricPresenter.Update(_snapshot.Lyrics, position);
        var line = string.IsNullOrWhiteSpace(update.Text) ? null : update.CurrentLine;
        var languageMode = LyricLanguagePresentationPolicy.OutsideCapsule(SettingsManager.Current.LyricsLanguageMode);
        var melodyMode = PanelMelodyPolicy.ResolveMode(
            _snapshot.IsConnected, PanelPreferences.LyricsVisible, document, line, position, _snapshot.Duration, out _melodyInterval);
        if (PanelPreferences.InterludeStyle == PanelMelodyStyle.Off && melodyMode == PanelMelodyStageMode.Outro &&
            line is null && document is { Lines.Count: > 0 })
            line = document.Lines.LastOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate.Text));
        bool preview = PanelPreferences.InterludeStyle != PanelMelodyStyle.Off &&
            melodyMode is PanelMelodyStageMode.Interlude or PanelMelodyStageMode.VocalLeadIn;
        bool animateCue = preview && PanelPreferences.InterludeStyle != PanelMelodyStyle.Off &&
            ResolvePanelMotion().UseContinuousMotion && PanelMotionStrength > 0 && !SystemParameters.HighContrast;
        // Measure the glide against the preview's final position. Neighbouring lines stay put.
        if (preview && !EmphasizesNextLyric && animateCue)
            InterludeRowShift.Y = InterludePreviewOffset(_melodyInterval.End - position);
        LyricDisplayContent activeResolved;
        if (_hasCachedResolvedActiveContent &&
            ReferenceEquals(line, _cachedResolvedActiveLine) &&
            languageMode == _cachedResolvedLanguageMode)
        {
            activeResolved = _cachedResolvedActiveContent;
        }
        else
        {
            activeResolved = LyricLanguagePresentationPolicy.ResolveLine(line, languageMode);
            _cachedResolvedActiveLine = line;
            _cachedResolvedLanguageMode = languageMode;
            _cachedResolvedActiveContent = activeResolved;
            _hasCachedResolvedActiveContent = true;
        }
        string text = activeResolved.PrimaryText;
        string accessibleText = text;
        if (line is null && _snapshot.IsConnected && document is not { Lines.Count: > 0 })
            accessibleText = Translations.Get("Panel.FullPanel.LyricsEmpty");

        bool sameTrackIdentity = _panelLyricTrackTitle == _snapshot.Title &&
            _panelLyricTrackArtist == _snapshot.Artist &&
            _panelLyricSourceId == _snapshot.SourceId;
        bool sameTrack = sameTrackIdentity && ReferenceEquals(_panelLyricDocument, document);
        bool lyricsArrived = sameTrackIdentity && _panelLyricDocument is null && document is not null;
        bool languageChanged = languageMode != _panelLyricLanguageMode;
        double step = position - _panelLyricLastPosition;
        bool motionAllowed = ResolvePanelMotion().UseDecorativeEffects && PanelMotionStrength > 0 && !SystemParameters.HighContrast;
        // 放宽播放器进度轮询常见的微幅回抖容差（-0.35s），避免原文歌词正常顺播切句被误判为中断而丢失滚轮动效。
        // Tolerate small polling clock jitter (-0.35s) from SMTC/QQ/NetEase/MusicPlayer2 so normal sentence transitions keep rolling smoothly.
        bool playbackContinuous = PanelLyricPlaying && !PanelLyricSeeking && step >= -0.35 && step <= 4.5 && motionAllowed;
        bool interrupted = !sameTrack || !playbackContinuous;
        bool allowMelodyTransition = (sameTrack || lyricsArrived) && playbackContinuous;
        bool wasShowingMelody = ShowsMelody;
        bool inlineOutro = melodyMode == PanelMelodyStageMode.Outro &&
            PanelPreferences.InterludeStyle == PanelMelodyStyle.Dots && PanelPreferences.DotsInLyricLine;
        bool changed = update.Changed || !sameTrack || languageChanged || text != _lastPanelLyric ||
            preview != EmphasizesNextLyric || inlineOutro != ShowsOutroLyric;
        using var wave = KineticLyricStage.BatchWaveUpdates();
        if (changed)
        {
            var rows = inlineOutro ? ResolveOutroRows(document!) :
                ResolveContextLyricLines(document, line ?? update.CurrentLine, position);
            bool forwardAdjacent = !interrupted && !languageChanged && !preview && !EmphasizesNextLyric && step >= -0.35 &&
                line is not null && line == _panelLyricRows.Next && line != _panelLyricLine;
            bool leavingPreviewIntoNext = !interrupted && !languageChanged && !preview && EmphasizesNextLyric &&
                line is not null && line == _panelLyricRows.Next && line != _panelLyricLine;
            bool backwardAdjacent = sameTrack && !languageChanged && motionAllowed && !preview && !EmphasizesNextLyric &&
                line is not null && line == _panelLyricRows.Previous && line != _panelLyricLine;
            bool advance = forwardAdjacent || backwardAdjacent || leavingPreviewIntoNext;
            int direction = backwardAdjacent || (step < -0.35 && line is not null && _panelLyricLine is not null && line.Start < _panelLyricLine.Start)
                ? -1
                : 1;
            var displayLine = inlineOutro ? null : preview ? rows.Next : line;
            var displayResolved = LyricLanguagePresentationPolicy.ResolveLine(displayLine, languageMode);
            bool previewEntry = !interrupted && !languageChanged && preview && !EmphasizesNextLyric && step >= -0.35 &&
                displayLine is not null && displayLine == _panelLyricRows.Next && _panelLyricLine is not null;
            bool firstLineEntrance = sameTrack && !languageChanged && playbackContinuous && !advance && !previewEntry && !preview &&
                displayLine is not null && _panelLyricLine is null;
            bool smoothJump = sameTrack && !languageChanged && motionAllowed && !advance && !previewEntry && !preview &&
                !_isSeeking && displayLine is not null &&
                ((_panelLyricLine is not null && displayLine != _panelLyricLine) || firstLineEntrance);
            if (preview) accessibleText = displayResolved.PrimaryText;
            if (inlineOutro) accessibleText = string.Empty; // Already exposed by the previous lyric row.
            _panelLyricLanguageMode = languageMode;
            _panelActiveTimingLine = displayResolved.TimingLine;
            PresentPanelLyric(displayResolved.PrimaryText, displayLine, displayResolved.TimingLine, rows,
                advance, previewEntry, direction, smoothJump);
            PanelCurrentLyric.Text = accessibleText;
            _lastPanelLyric = text;
        }
        else if (interrupted && _panelLyricGlide is null)
        {
            SettlePanelLyricTransition();
            SettlePanelLyricRowsOpacity();
        }

        _panelLyricLine = line;
        _panelLyricDocument = document;
        _panelLyricLastPosition = position;
        _panelLyricTrackTitle = _snapshot.Title;
        _panelLyricTrackArtist = _snapshot.Artist;
        _panelLyricSourceId = _snapshot.SourceId;
        bool melodyModeChanged = melodyMode != _melodyMode;

        if ((!sameTrack && !lyricsArrived) || PanelLyricSeeking || step < -0.35 || step > 1)
            MelodyStage.ResetToRest();
        SyncMelodyStageState(melodyMode, animate: allowMelodyTransition);
        if (changed || melodyModeChanged)
            SyncDrumOpticalVisibility();
        if (lyricsArrived && allowMelodyTransition && IsVisible && LyricRowsHost is not null)
        {
            TimeSpan arrivalDelay = wasShowingMelody && !ShowsMelody ? TimeSpan.FromMilliseconds(55) : TimeSpan.Zero;
            Components.GlassControlMotion.Cancel(LyricRowsHost, OpacityProperty);
            LyricRowsHost.Opacity = 0;
            Components.GlassControlMotion.Animate(LyricRowsHost, OpacityProperty, 1.0, TimeSpan.FromMilliseconds(220),
                animate: true, delay: arrivalDelay);
        }
        else if (interrupted && !lyricsArrived)
        {
            SettlePanelLyricRowsOpacity();
        }
        if (preview && _melodyEffectiveStyle != PanelMelodyStyle.Off)
        {
            if (animateCue) UpdateVocalCue(position);
            else
            {
                _animatingVocalCue = false;
                InterludeRowShift.Y = 0;
            }
        }
        if (changed || _lastContextCanSeek != _snapshot.CanSeek)
            UpdateContextLyricSeek();
        UpdatePanelLyricHighlight(position);
        RefreshPanelLyricRendering();
    }

    // The third slot moves to the leading edge at the end of a song.
    internal readonly record struct PanelLyricRows(LyricLine? Previous, LyricLine? Next, LyricLine? Edge, bool InlineOutro = false);
    private bool _reserveMelodyRows;

    internal static PanelLyricRows ResolveOutroRows(LyricDocument document)
    {
        // A singer may have finished even if the presenter still holds the final line.
        // Keep it above the dots, ignoring blank timing markers, and never invent a next line.
        var lines = document.Lines;
        for (int i = lines.Count - 1; i >= 0; i--)
            if (!string.IsNullOrWhiteSpace(lines[i].Text))
                return new PanelLyricRows(lines[i], null, null, InlineOutro: true);
        return default;
    }

    internal static PanelLyricRows ResolveContextLyricLines(LyricDocument? document, LyricLine? currentLine, double position)
    {
        if (document is null) return default;
        var lines = document.Lines;
        int lineCount = lines.Count;
        if (lineCount == 0) return default;

        int currentIndex = -1;
        if (currentLine is not null)
        {
            // Lines are sorted ascending by Start; locate candidate window via binary search in O(log N).
            int hint = LyricLineIndexPolicy.FindIndex(lines, currentLine.Start);
            for (int i = hint; i >= 0 && lines[i].Start == currentLine.Start; i--)
            {
                if (ReferenceEquals(lines[i], currentLine))
                {
                    currentIndex = i;
                    break;
                }
            }

            if (currentIndex < 0)
            {
                for (int i = 0; i < lineCount; i++)
                {
                    if (ReferenceEquals(lines[i], currentLine))
                    {
                        currentIndex = i;
                        break;
                    }
                }
            }
        }

        LyricLine? prev = null;
        LyricLine? prev2 = null;
        LyricLine? next = null;
        LyricLine? next2 = null;

        if (currentIndex >= 0)
        {
            for (int i = currentIndex - 1; i >= 0; i--)
            {
                if (string.IsNullOrWhiteSpace(lines[i].Text)) continue;
                if (lines[i].Start >= (prev ?? lines[currentIndex]).Start) continue;
                if (prev is null) prev = lines[i];
                else { prev2 = lines[i]; break; }
            }
            for (int i = currentIndex + 1; i < lineCount; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i].Text)) continue;
                if (lines[i].Start <= (next ?? lines[currentIndex]).Start) continue;
                if (next is null) next = lines[i];
                else { next2 = lines[i]; break; }
            }
        }
        else
        {
            // During instrumental intro/interlude, binary-search the first line at or after position.
            int lo = 0, hi = lineCount;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (lines[mid].Start < position)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            for (int i = lo; i < lineCount; i++)
            {
                if (!string.IsNullOrWhiteSpace(lines[i].Text))
                {
                    if (next is null) next = lines[i];
                    else { next2 = lines[i]; break; }
                }
            }
        }

        return new PanelLyricRows(prev, next, prev is null ? next2 : next is null ? prev2 : null);
    }

    private void ApplyContextLyricLines(PanelLyricRows rows, LyricLine? currentLine)
    {
        _panelLyricRows = rows;
        _reserveMelodyRows = currentLine is null || ReferenceEquals(currentLine, rows.Next);
        var languageMode = LyricLanguagePresentationPolicy.OutsideCapsule(SettingsManager.Current.LyricsLanguageMode);

        var prevContent = LyricLanguagePresentationPolicy.ResolveLine(rows.Previous, languageMode);
        PanelPrevLyric.Text = prevContent.PrimaryText;
        if (PanelPrevSubLyric is not null)
        {
            PanelPrevSubLyric.Text = prevContent.SecondaryText;
            PanelPrevSubLyric.Visibility = prevContent.SecondaryText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        PanelPrevLyricButton.Visibility = rows.Previous is not null && prevContent.PrimaryText.Length > 0
            ? Visibility.Visible
            : Visibility.Hidden;

        var nextContent = LyricLanguagePresentationPolicy.ResolveLine(rows.Next, languageMode);
        PanelNextLyric.Text = nextContent.PrimaryText;
        if (PanelNextSubLyric is not null)
        {
            PanelNextSubLyric.Text = nextContent.SecondaryText;
            PanelNextSubLyric.Visibility = nextContent.SecondaryText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        PanelNextLyricButton.Visibility = rows.Next is not null && nextContent.PrimaryText.Length > 0
            ? Visibility.Visible
            : Visibility.Hidden;

        var next2Content = LyricLanguagePresentationPolicy.ResolveLine(rows.Edge, languageMode);
        PanelNext2Lyric.Text = next2Content.PrimaryText;
        PanelNext2SubLyric.Text = next2Content.SecondaryText;
        PanelNext2SubLyric.Visibility = next2Content.SecondaryText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        PanelNext2LyricButton.Visibility = rows.Edge is not null && next2Content.PrimaryText.Length > 0
            ? Visibility.Visible
            : Visibility.Hidden;

        var activeContent = LyricLanguagePresentationPolicy.ResolveLine(currentLine, languageMode);
        PanelTranslationLyric.Text = activeContent.SecondaryText;
        PanelTranslationLyric.Visibility = activeContent.SecondaryText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        ApplyAdaptiveLyricDrumSpacing();
        SyncDrumOpticalVisibility();
    }

    private bool HasBilingualRows =>
        PanelTranslationLyric?.Visibility == Visibility.Visible ||
        PanelPrevSubLyric?.Visibility == Visibility.Visible ||
        PanelNextSubLyric?.Visibility == Visibility.Visible ||
        PanelNext2SubLyric?.Visibility == Visibility.Visible;

    private void ApplyAdaptiveLyricDrumSpacing()
    {
        if (PrevLyricHost is null || NextLyricHost is null || PanelLyricViewport is null)
            return;

        bool compact = PanelPreferences.Compact || (HeroDeck is not null && HeroDeck.Width <= 592);
        bool bilingual = HasBilingualRows;
        bool tail = !_reserveMelodyRows && _panelLyricRows.Next is null && _panelLyricRows.Edge is not null;
        bool head = !_reserveMelodyRows && _panelLyricRows.Previous is null;
        if (LyricRowsHost.Children.Count > 0 && tail != ReferenceEquals(LyricRowsHost.Children[0], Next2LyricHost))
        {
            LyricRowsHost.Children.Remove(Next2LyricHost);
            LyricRowsHost.Children.Insert(tail ? 0 : LyricRowsHost.Children.Count, Next2LyricHost);
        }

        PrevLyricHost.Visibility = head ? Visibility.Collapsed : Visibility.Visible;
        // Center the last lyric and the dots as a pair, clear of the top-right style button.
        NextLyricHost.Visibility = !_panelLyricRows.InlineOutro && (_reserveMelodyRows || _panelLyricRows.Next is not null)
            ? Visibility.Visible : Visibility.Collapsed;
        Next2LyricHost.Visibility = !_reserveMelodyRows && _panelLyricRows.Edge is not null ? Visibility.Visible : Visibility.Collapsed;

        // Keep the paired lines together, even if one neighbouring translation is missing.
        double gap = bilingual ? (compact ? 6 : 9) : (compact ? 12 : 16);
        double contextHeight = bilingual ? (compact ? 29 : 31) : 20;
        PanelLyricViewport.Height = compact ? 25 : 27;
        PanelPrevLyric.FontSize = PanelNextLyric.FontSize = PanelNext2Lyric.FontSize =
            bilingual ? (compact ? 12.5 : 13) : 14.5;
        PanelPrevLyric.LineStackingStrategy = PanelNextLyric.LineStackingStrategy =
            PanelNext2Lyric.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        PanelPrevLyric.LineHeight = PanelNextLyric.LineHeight = PanelNext2Lyric.LineHeight =
            bilingual ? (compact ? 16 : 17) : 20;
        PanelPrevSubLyric.LineHeight = PanelNextSubLyric.LineHeight = PanelNext2SubLyric.LineHeight = compact ? 12 : 13;
        PrevLyricHost.MinHeight = NextLyricHost.MinHeight = Next2LyricHost.MinHeight = contextHeight;
        double toolbar = CompactTrackHeader?.Visibility == Visibility.Visible ? 0 : PanelActionWidth + 2;
        PrevLyricHost.Margin = new Thickness(0, 0, tail ? 0 : toolbar, gap);
        LiveLyricsCard.Margin = new Thickness(0, 0, head ? toolbar : 0, 0);
        NextLyricHost.Margin = new Thickness(0, gap, 0, 0);
        Next2LyricHost.Margin = tail ? new Thickness(0, 0, toolbar, gap) : new Thickness(0, gap, 0, 0);
        PanelTranslationLyric.Margin = new Thickness(0, compact ? 1 : 2, 0, 0);
    }

    private void RefreshLyricCue(Button button)
    {
        var seconds = button == PanelPrevLyricButton ? _prevLyricSeekSeconds :
            button == PanelNextLyricButton ? _nextLyricSeekSeconds : _next2LyricSeekSeconds;
        if (seconds is double time && !EmphasizesNextLyric) ShowCue(button, time);
        else HideCue(button);
    }

    private void UpdateContextLyricSeek()
    {
        _lastContextCanSeek = _snapshot.CanSeek;
        bool canSeekLyric = _snapshot.CanSeek && _snapshot.Lyrics?.Document.SyncType != LyricsSyncType.Unsynced;
        _prevLyricSeekSeconds = canSeekLyric ? _panelLyricRows.Previous?.Start : null;
        _nextLyricSeekSeconds = canSeekLyric ? _panelLyricRows.Next?.Start : null;
        _next2LyricSeekSeconds = canSeekLyric ? _panelLyricRows.Edge?.Start : null;
        PanelPrevLyricButton.IsEnabled = _prevLyricSeekSeconds.HasValue;
        PanelNextLyricButton.IsEnabled = _nextLyricSeekSeconds.HasValue;
        PreviewLyricSeekButton.IsEnabled = _nextLyricSeekSeconds.HasValue;
        PanelNext2LyricButton.IsEnabled = _next2LyricSeekSeconds.HasValue;
        if (_cueOwner is Button row) RefreshLyricCue(row);
    }

    private void ClearContextLyricLines()
    {
        _panelLyricRows = default;
        if (PanelPrevLyric is not null) PanelPrevLyric.Text = string.Empty;
        if (PanelPrevSubLyric is not null)
        {
            PanelPrevSubLyric.Text = string.Empty;
            PanelPrevSubLyric.Visibility = Visibility.Collapsed;
        }
        if (PanelNextLyric is not null) PanelNextLyric.Text = string.Empty;
        if (PanelNextSubLyric is not null)
        {
            PanelNextSubLyric.Text = string.Empty;
            PanelNextSubLyric.Visibility = Visibility.Collapsed;
        }
        if (PanelNext2Lyric is not null) PanelNext2Lyric.Text = string.Empty;
        PanelNext2SubLyric.Text = string.Empty;
        PanelNext2SubLyric.Visibility = Visibility.Collapsed;
        _reserveMelodyRows = true;
        if (PanelTranslationLyric is not null)
        {
            PanelTranslationLyric.Text = string.Empty;
            PanelTranslationLyric.Visibility = Visibility.Collapsed;
        }
        if (PanelPrevLyricButton is not null)
        {
            PanelPrevLyricButton.IsEnabled = false;
            PanelPrevLyricButton.Visibility = Visibility.Hidden;
        }
        if (PanelNextLyricButton is not null)
        {
            PanelNextLyricButton.IsEnabled = false;
            PanelNextLyricButton.Visibility = Visibility.Hidden;
        }
        if (PanelNext2LyricButton is not null)
        {
            PanelNext2LyricButton.IsEnabled = false;
            PanelNext2LyricButton.Visibility = Visibility.Hidden;
        }
        _prevLyricSeekSeconds = null;
        _nextLyricSeekSeconds = null;
        _next2LyricSeekSeconds = null;
        _lastContextCanSeek = null;
        _hasCachedResolvedActiveContent = false;
        _cachedResolvedActiveLine = null;
        ApplyAdaptiveLyricDrumSpacing();
        SyncDrumOpticalVisibility();
    }

    private async void PanelPrevLyricButton_Click(object sender, RoutedEventArgs e)
    {
        if (_buttonPress.LyricsForClick.Previous is { } target)
            await CommitSeekAsync(target);
    }

    private async void PanelNextLyricButton_Click(object sender, RoutedEventArgs e)
    {
        if (_buttonPress.LyricsForClick.Next is { } target)
            await CommitSeekAsync(target);
    }

    private async void PanelNext2LyricButton_Click(object sender, RoutedEventArgs e)
    {
        if (_buttonPress.LyricsForClick.Next2 is { } target)
            await CommitSeekAsync(target);
    }

    private void UpdatePanelLyricHighlight(double position)
    {
        bool continuous = ResolvePanelMotion().UseContinuousMotion && !SystemParameters.HighContrast;
        bool highlight = SettingsManager.Current.LyricsSyllableHighlightEnabled &&
            _snapshot.Lyrics?.Document.SyncType != LyricsSyncType.Unsynced;
        if (EmphasizesNextLyric)
        {
            bool showUnsungInk = highlight && continuous && _panelLyricRows.Next is { } next &&
                KineticLyricStage.HasBacklightTail(next.Start);
            KineticLyricStage.SetProgress(showUnsungInk ? 0 : null, showUnsungInk, false, 0);
            _panelLyricSweepIncomplete = false;
            return;
        }

        bool needsPan = KineticLyricStage.CurrentLineWidth > KineticLyricStage.ActualWidth - 2;
        var timingLine = _panelActiveTimingLine ?? _panelLyricLine;
        double? progress = timingLine is { } line && continuous && (highlight || needsPan)
            ? KineticLyricStage.ResolveProgress(line, position) : null;

        if (progress.HasValue && !KineticLyricStage.HasBacklightTail(position))
            progress = 1;
        KineticLyricStage.SetProgress(progress, highlight, continuous, PanelMotionStrength, position);
        _panelLyricSweepIncomplete = progress < 1 || continuous && highlight && KineticLyricStage.HasBacklightTail(position);
    }

    private double ResolvePanelLyricPosition(DateTimeOffset now)
    {
        if (!_toggleLatched) _panelLyricLatchedPosition = null;
        // A pointer drag or debounced key press can still be cancelled. Keep the pause anchor until dispatch.
        if (_isSeeking || _isKeyboardSeeking)
            return ProgressSlider.Value;
        if (_seekConfirmation.IsPending)
        {
            double seekPosition = _seekConfirmation.Peek(_snapshot, now).Position;
            if (_panelLyricLatchedPosition is not null)
            {
                _panelLyricLatchedPosition = seekPosition;
                _panelLyricLatchedAt = now;
            }
            return seekPosition;
        }
        return _panelLyricLatchedPosition is { } position
            ? Math.Clamp(position + (_panelLyricLatchedPlaying ? (now - _panelLyricLatchedAt).TotalSeconds * _snapshot.PlaybackRate : 0),
                0, _snapshot.Duration > 0 ? _snapshot.Duration : double.MaxValue)
            : TaskbarExperiencePolicy.GetLyricPosition(_snapshot, now);
    }

    private void LatchPanelLyricPlayback(bool playing)
    {
        var now = DateTimeOffset.UtcNow;
        _panelLyricLatchedPosition = ResolvePanelLyricPosition(now);
        _panelLyricLatchedAt = now;
        _panelLyricLatchedPlaying = playing;
        UpdateLyrics();
    }

    private void DisposePanelLyrics()
    {
        DisposePanelLyricMotion();
        PanelCurrentLyric.BeginAnimation(OpacityProperty, null);
        ClearContextLyricLines();
        _lyricPresenter.Update(null, 0);
    }
}
