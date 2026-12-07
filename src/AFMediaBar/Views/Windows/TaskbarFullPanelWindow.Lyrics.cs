using System.Windows;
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
    private double? _prevLyricSeekSeconds;
    private double? _nextLyricSeekSeconds;
    private double? _next2LyricSeekSeconds;
    private double? _panelLyricLatchedPosition;
    private DateTimeOffset _panelLyricLatchedAt;
    private bool _panelLyricLatchedPlaying;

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
        if (!PanelPreferences.LyricsVisible || MediaControlsSection.Visibility != Visibility.Visible)
        {
            _lyricPresenter.Update(null, 0);
            _lastPanelLyric = string.Empty;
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
        var melodyMode = PanelMelodyPolicy.ResolveMode(
            _snapshot.IsConnected, PanelPreferences.LyricsVisible, document, line, position, _snapshot.Duration, out _melodyInterval);
        bool preview = melodyMode is PanelMelodyStageMode.Interlude or PanelMelodyStageMode.VocalLeadIn;
        string text = line?.Text ?? string.Empty;
        string accessibleText = text;
        if (line is null && _snapshot.IsConnected && document is not { Lines.Count: > 0 })
            accessibleText = Translations.Get("Panel.FullPanel.LyricsEmpty");

        bool sameTrackIdentity = _panelLyricTrackTitle == _snapshot.Title &&
            _panelLyricTrackArtist == _snapshot.Artist &&
            _panelLyricSourceId == _snapshot.SourceId;
        bool sameTrack = sameTrackIdentity && ReferenceEquals(_panelLyricDocument, document);
        bool lyricsArrived = sameTrackIdentity && _panelLyricDocument is null && document is not null;
        double step = position - _panelLyricLastPosition;
        bool motionAllowed = ResolvePanelMotion().UseDecorativeEffects && PanelMotionStrength > 0 && !SystemParameters.HighContrast;
        bool playbackContinuous = PanelLyricPlaying && !PanelLyricSeeking && step >= -0.005 && step <= 3.5 && motionAllowed;
        bool interrupted = !sameTrack || !playbackContinuous;
        bool allowMelodyTransition = (sameTrack || lyricsArrived) && playbackContinuous;
        bool wasShowingMelody = ShowsMelody;
        bool changed = update.Changed || !sameTrack || text != _lastPanelLyric || preview != EmphasizesNextLyric;
        if (changed)
        {
            var rows = ResolveContextLyricLines(document, update.CurrentLine, position);
            bool forwardAdjacent = !interrupted && !preview && !EmphasizesNextLyric && step >= 0 &&
                line is not null && line == _panelLyricRows.Next && line != _panelLyricLine;
            bool backwardAdjacent = sameTrack && motionAllowed && !preview && !EmphasizesNextLyric &&
                line is not null && line == _panelLyricRows.Previous && line != _panelLyricLine;
            bool advance = forwardAdjacent || backwardAdjacent;
            int direction = backwardAdjacent || (step < -0.05 && line is not null && _panelLyricLine is not null && line.Start < _panelLyricLine.Start)
                ? -1
                : 1;
            var displayLine = preview ? rows.Next : line;
            bool previewEntry = !interrupted && preview && !EmphasizesNextLyric && step >= 0 &&
                displayLine is not null && displayLine == _panelLyricRows.Next && _panelLyricLine is not null;
            bool smoothJump = sameTrack && motionAllowed && !advance && !previewEntry && !preview &&
                !_isSeeking && displayLine is not null && _panelLyricLine is not null && displayLine != _panelLyricLine;
            if (preview) accessibleText = displayLine?.Text ?? string.Empty;
            PresentPanelLyric(displayLine?.Text ?? string.Empty, displayLine, rows, advance, previewEntry, direction, smoothJump);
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
        SyncDrumOpticalVisibility();

        if ((!sameTrack && !lyricsArrived) || PanelLyricSeeking || step < -0.005 || step > 1)
            MelodyStage.ResetToRest();
        SyncMelodyStageState(melodyMode, animate: allowMelodyTransition);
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
        if (preview && ResolvePanelMotion().UseContinuousMotion && PanelMotionStrength > 0 && !SystemParameters.HighContrast)
            MelodyStage.SetInterludeTiming(_melodyInterval.End - _melodyInterval.Start, _melodyInterval.End - position);
        UpdateContextLyricSeek();
        UpdatePanelLyricHighlight(position);
        RefreshPanelLyricRendering();
    }

    private readonly record struct PanelLyricRows(LyricLine? Previous, LyricLine? Next, LyricLine? Next2);

    private static PanelLyricRows ResolveContextLyricLines(LyricDocument? document, LyricLine? currentLine, double position)
    {
        if (document is null) return default;
        var lines = document.Lines;
        int currentIndex = -1;
        if (currentLine is not null)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                if (ReferenceEquals(lines[i], currentLine))
                {
                    currentIndex = i;
                    break;
                }
            }
        }

        LyricLine? prev = null;
        LyricLine? next = null;
        LyricLine? next2 = null;

        if (currentIndex >= 0)
        {
            for (int i = currentIndex - 1; i >= 0; i--)
            {
                if (!string.IsNullOrWhiteSpace(lines[i].Text)) { prev = lines[i]; break; }
            }
            for (int i = currentIndex + 1; i < lines.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i].Text)) continue;
                if (next is null) next = lines[i];
                else { next2 = lines[i]; break; }
            }
        }
        else
        {
            // During instrumental intro/interlude, preview the next two upcoming lyric lines cleanly
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].Start >= position && !string.IsNullOrWhiteSpace(lines[i].Text))
                {
                    if (next is null) next = lines[i];
                    else { next2 = lines[i]; break; }
                }
            }
        }

        return new PanelLyricRows(prev, next, next2);
    }

    private void ApplyContextLyricLines(PanelLyricRows rows, LyricLine? currentLine)
    {
        _panelLyricRows = rows;
        PanelPrevLyric.Text = rows.Previous?.Text ?? string.Empty;
        PanelPrevLyricButton.Visibility = rows.Previous is not null ? Visibility.Visible : Visibility.Hidden;
        PanelNextLyric.Text = rows.Next?.Text ?? string.Empty;
        PanelNextLyricButton.Visibility = rows.Next is not null ? Visibility.Visible : Visibility.Hidden;
        PanelNext2Lyric.Text = rows.Next2?.Text ?? string.Empty;
        PanelNext2LyricButton.Visibility = rows.Next2 is not null ? Visibility.Visible : Visibility.Hidden;

        string? secondary = !string.IsNullOrWhiteSpace(currentLine?.Translation) ? currentLine.Translation : currentLine?.Romanization;
        PanelTranslationLyric.Text = string.IsNullOrWhiteSpace(secondary) ? string.Empty : secondary;
        PanelTranslationLyric.Visibility = PanelTranslationLyric.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SyncDrumOpticalVisibility();
    }

    private void UpdateContextLyricSeek()
    {
        _prevLyricSeekSeconds = _snapshot.CanSeek ? _panelLyricRows.Previous?.Start : null;
        _nextLyricSeekSeconds = _snapshot.CanSeek ? _panelLyricRows.Next?.Start : null;
        _next2LyricSeekSeconds = _snapshot.CanSeek ? _panelLyricRows.Next2?.Start : null;
        PanelPrevLyricButton.IsEnabled = _prevLyricSeekSeconds.HasValue;
        PanelNextLyricButton.IsEnabled = _nextLyricSeekSeconds.HasValue;
        PreviewLyricSeekButton.IsEnabled = _nextLyricSeekSeconds.HasValue;
        PanelNext2LyricButton.IsEnabled = _next2LyricSeekSeconds.HasValue;
    }

    private void ClearContextLyricLines()
    {
        _panelLyricRows = default;
        if (PanelPrevLyric is not null) PanelPrevLyric.Text = string.Empty;
        if (PanelNextLyric is not null) PanelNextLyric.Text = string.Empty;
        if (PanelNext2Lyric is not null) PanelNext2Lyric.Text = string.Empty;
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
        SyncDrumOpticalVisibility();
    }

    private async void PanelPrevLyricButton_Click(object sender, RoutedEventArgs e)
    {
        if (_prevLyricSeekSeconds is { } target)
            await CommitSeekAsync(target);
    }

    private async void PanelNextLyricButton_Click(object sender, RoutedEventArgs e)
    {
        if (_nextLyricSeekSeconds is { } target)
            await CommitSeekAsync(target);
    }

    private async void PanelNext2LyricButton_Click(object sender, RoutedEventArgs e)
    {
        if (_next2LyricSeekSeconds is { } target)
            await CommitSeekAsync(target);
    }

    private void UpdatePanelLyricHighlight(double position)
    {
        bool continuous = ResolvePanelMotion().UseContinuousMotion && !SystemParameters.HighContrast;
        bool highlight = SettingsManager.Current.LyricsSyllableHighlightEnabled;
        if (EmphasizesNextLyric)
        {
            bool showUnsungInk = highlight && continuous && _panelLyricRows.Next is { } next &&
                KineticLyricStage.HasBacklightTail(next.Start);
            KineticLyricStage.SetProgress(showUnsungInk ? 0 : null, showUnsungInk, false, 0);
            _panelLyricSweepIncomplete = false;
            return;
        }

        bool needsPan = KineticLyricStage.CurrentLineWidth > KineticLyricStage.ActualWidth - 2;
        double? progress = _panelLyricLine is { } line && continuous && (highlight || needsPan)
            ? KineticLyricStage.ResolveProgress(line, position) : null;

        if (progress.HasValue && !KineticLyricStage.HasBacklightTail(position))
            progress = 1;
        KineticLyricStage.SetProgress(progress, highlight, continuous, PanelMotionStrength, position);
        _panelLyricSweepIncomplete = progress < 1 || continuous && highlight && KineticLyricStage.HasBacklightTail(position);
    }

    private double ResolvePanelLyricPosition(DateTimeOffset now)
    {
        if (!_toggleLatched) _panelLyricLatchedPosition = null;
        if (_isSeeking || _isKeyboardSeeking || _seekConfirmation.IsPending)
        {
            double seekPosition = _isSeeking || _isKeyboardSeeking ? ProgressSlider.Value : _seekConfirmation.Read(_snapshot, now).Position;
            if (_panelLyricLatchedPosition is not null)
            {
                _panelLyricLatchedPosition = seekPosition;
                _panelLyricLatchedAt = now;
            }
            return seekPosition;
        }
        return _panelLyricLatchedPosition is { } position
            ? Math.Clamp(position + (_panelLyricLatchedPlaying ? (now - _panelLyricLatchedAt).TotalSeconds * _snapshot.PlaybackRate : 0),
                0, Math.Max(0, _snapshot.Duration))
            : _seekConfirmation.Read(_snapshot, now).Position;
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
