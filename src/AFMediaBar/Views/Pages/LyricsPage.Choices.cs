using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;

namespace AFMediaBar.Views.Pages;

public partial class LyricsPage
{
    private sealed record ChoiceRow(LyricsAlternative Value, string Label, string Preview, string Action, bool CanChoose)
    {
        public string AccessibleName => Action + " · " + Label;
    }

    private readonly ShareLookupCancellationScope _choiceScope = new();
    private (MediaSnapshot Track, long Generation)? _comparison;
    private LyricsChoices? _alternatives;
    private MediaSnapshot? _lastChoiceTrack;
    private string? _lastChoiceSource;

    private sealed record ExtraFolder(string Path, string AccessibleName);

    private void UpdateFolderRow()
    {
        var paths = SettingsManager.Current.LyricsFolders;
        string? path = paths.FirstOrDefault();
        FolderLabel.Text = path ?? "";
        FolderLabel.Visibility = path is null ? Visibility.Collapsed : Visibility.Visible;
        var choose = Translations.Get("Lyrics.Folder.Select");
        FolderButton.ToolTip = choose;
        var context = path is null ? "" : " · " + Translations.Get("Lyrics.Folder.Title") + " · " + FolderLabel.Text;
        AutomationProperties.SetName(FolderButton, choose + context);
        AutomationProperties.SetName(ForgetFolderButton, Translations.Get("Lyrics.Folder.Remove") + context);
        ForgetFolderButton.Tag = path;
        ForgetFolderButton.Visibility = path is null ? Visibility.Collapsed : Visibility.Visible;
        AdditionalFolders.ItemsSource = paths.Skip(1).Select(p => new ExtraFolder(p,
            Translations.Get("Lyrics.Folder.Remove") + " · " + Translations.Get("Lyrics.Folder.Title") + " · " + p)).ToArray();
        EmbeddedFolderRow.Visibility = path is null ? Visibility.Collapsed : Visibility.Visible;
        PreferEmbeddedLyricsSwitch.IsChecked = SettingsManager.Current.PreferEmbeddedLyrics;
        // FolderError uses a DynamicResource, so translation need not hide a rejected path.
    }

    private async void OnChooseFolder(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFolderDialog { Title = Translations.Get("Lyrics.Folder.Select"), Multiselect = true };
        if (picker.ShowDialog(Window.GetWindow(FolderButton)) != true) return;
        var paths = picker.FolderNames;
        var previous = SettingsManager.Current.LyricsFolders;
        FolderButton.IsEnabled = false;
        try
        {
            var valid = await Task.Run(() => paths.Length > 0 && paths.All(LocalLyricsFolder.CanRead));
            if (_isUnloaded || SettingsManager.Current.LyricsFolders != previous) return;
            if (valid)
            {
                _lyricsService.RefreshLocalFolder();
                SettingsManager.Current.LyricsFolders = [.. previous, .. paths];
                if (SettingsManager.Current.LyricsFolders == previous) SettingsManager.Current.RefreshLyricsFolder();
            }
            FolderError.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
            if (!valid && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
                UIElementAutomationPeer.CreatePeerForElement(FolderError)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        finally { FolderButton.IsEnabled = true; }
    }

    private void OnForgetFolder(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string path }) return;
        _lyricsService.RefreshLocalFolder();
        SettingsManager.Current.LyricsFolders = SettingsManager.Current.LyricsFolders
            .Where(folder => !string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)).ToArray();
        FolderError.Visibility = Visibility.Collapsed;
    }

    private void OnToggleEmbeddedLyrics(object sender, RoutedEventArgs e)
    {
        _lyricsService.RefreshLocalFolder();
        SettingsManager.Current.PreferEmbeddedLyrics = PreferEmbeddedLyricsSwitch.IsChecked == true;
    }

    private void OnChoiceSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AppSettings.SpwLyrics) && (e.PropertyName == nameof(AppSettings.SongLyricsChoices) ||
            !LyricsCacheInvalidationPolicy.ShouldClearCache(e.PropertyName, e.ResetScope))) return;
        if (!ChooseLyricsButton.Dispatcher.CheckAccess())
        {
            ChooseLyricsButton.Dispatcher.BeginInvoke(() => OnChoiceSettingsChanged(sender, e));
            return;
        }
        if (_isUnloaded) return;
        if (e.PropertyName == nameof(AppSettings.SpwLyrics) || e.PropertyName is null) UpdateSpwRow();
        if (e.PropertyName == nameof(AppSettings.SpwLyrics)) return;
        if (e.PropertyName is nameof(AppSettings.LyricsFolder) or nameof(AppSettings.LyricsFolders) ||
            e.ResetScope is SettingsResetScope.Lyrics or SettingsResetScope.All)
            FolderError.Visibility = Visibility.Collapsed;
        UpdateFolderRow();
        CloseComparison();
        UpdateChoiceRow(_mediaSessionService.CurrentSnapshot, force: true);
    }

    private void UpdateChoiceRow(MediaSnapshot? song, bool force = false)
    {
        bool ready = song is { IsConnected: true, Duration: > 0 } && double.IsFinite(song.Duration) &&
                     !string.IsNullOrWhiteSpace(song.Title);
        if (!force && !ready && _lastChoiceTrack is null) return;
        bool same = ready && _lastChoiceTrack is { } last && SharedLyricsPlayback.SamePlayback(last, song!);
        if (_comparison is { } comparison &&
            (!_mediaSessionService.IsSharedLyricsContextCurrent(comparison.Generation) || !ready ||
             !SharedLyricsPlayback.SamePlayback(comparison.Track, song!)))
            CloseComparison();
        if (!force && same && _lastChoiceSource == song!.Lyrics?.Source && _lastChoiceTrack!.LyricsAlbum == song.LyricsAlbum &&
            _lastChoiceTrack.LyricsArtist == song.LyricsArtist)
            return;
        if (!same) CloseComparison();
        ChooseLyricsButton.IsEnabled = ready;
        _lastChoiceTrack = ready ? song! with { Lyrics = null, Artwork = null } : null;
        _lastChoiceSource = song?.Lyrics?.Source;
        if (_comparison is not null && _alternatives is not null) RenderChoices();
        if (!ready)
        {
            SongChoiceRow.Description = Translations.Get("Lyrics.Choose.Idle");
            RestoreLyricsButton.Visibility = Visibility.Collapsed;
            return;
        }
        var track = _lastChoiceTrack!;
        var title = Limit(string.IsNullOrWhiteSpace(track.Artist) ? track.Title : track.Title + " · " + track.Artist, 62);
        SongChoiceRow.Description = string.IsNullOrWhiteSpace(_lastChoiceSource)
            ? title : title + "  ·  " + LyricsSourceCatalog.GetDisplayName(_lastChoiceSource);
        var stored = SongLyricsChoice.Find(SettingsManager.Current, SongLyricsChoice.Request(track));
        RestoreLyricsButton.Visibility = stored is not null || _mediaSessionService.ActiveLyricsChoice is not null
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CloseComparison(string? status = null)
    {
        _comparison = null;
        _alternatives = null;
        ChoiceList.ItemsSource = null;
        ChoicePanel.Visibility = status is null ? Visibility.Collapsed : Visibility.Visible;
        ChoiceStatus.SetResourceReference(TextBlock.TextProperty, LocalizationService.ResourceKeyPrefix + "Lyrics.Choose." + (status ?? "Hint"));
        ChooseLyricsButton.SetResourceReference(ContentControl.ContentProperty, LocalizationService.ResourceKeyPrefix + "Lyrics.Choose.Open");
        _choiceScope.CancelAll();
    }

    private async void ChooseLyrics_Click(object sender, RoutedEventArgs e) => await CompareLyricsAsync();

    private async Task CompareLyricsAsync()
    {
        if (_isUnloaded) return;
        if (_comparison is not null)
        {
            CloseComparison();
            return;
        }
        if (_activeShareLookup is not null || _retryShareGeneration.HasValue) ResetShareLookup();
        if (_isUnloaded || _comparison is not null) return;
        var (before, generation) = _mediaSessionService.CaptureSharedLyricsContext();
        if (!SharedLyricsPlayback.SamePlayback(before, _lastChoiceTrack ?? MediaSnapshot.Disconnected))
        {
            UpdateChoiceRow(before, force: true);
            return;
        }
        before = before with { Artwork = null, Lyrics = null };
        _comparison = (before, generation);
        var (token, sequence) = _choiceScope.BeginNext();
        bool Current() => !_isUnloaded && _choiceScope.IsCurrent(sequence) &&
                          _mediaSessionService.IsSharedLyricsContextCurrent(generation);
        try
        {
            if (!Current()) return;
            RenderChoices();
            var request = SongLyricsChoice.Request(before);
            var choices = await Task.Run(() => _lyricsService.FindAlternativesAsync(request, token), token);
            if (!Current()) return;
            _alternatives = choices;
            RenderChoices();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (Current()) CloseComparison("Unavailable");
            AppLogService.Current?.Warn("Lyrics", $"无法比较歌词 / comparison unavailable ({ex.GetType().Name})");
        }
        finally
        {
            if (_comparison?.Generation == generation && !Current()) CloseComparison();
            _choiceScope.Complete(sequence);
        }
    }

    private static string Limit(string text, int count)
    {
        if (text.Length <= count) return text;
        var info = new StringInfo(text);
        return info.LengthInTextElements <= count ? text : info.SubstringByTextElements(0, count) + "…";
    }

    private void RenderChoices()
    {
        string Key(string suffix) => LocalizationService.ResourceKeyPrefix + "Lyrics.Choose." + suffix;
        ChoicePanel.Visibility = Visibility.Visible;
        ChooseLyricsButton.SetResourceReference(ContentControl.ContentProperty, Key(_alternatives is null ? "Cancel" : "Close"));
        ChoiceStatus.SetResourceReference(TextBlock.TextProperty,
            Key(_alternatives is null ? "Loading" : _alternatives.Count == 0 ? _alternatives.EmptyReason.ToString() : "Hint"));
        var playing = _mediaSessionService.CurrentSnapshot?.Lyrics;
        ChoiceList.ItemsSource = _alternatives?.Select(choice =>
        {
            var lyrics = choice.Lyrics;
            var document = lyrics.Document;
            string mode = document.SyncType switch
            {
                LyricsSyncType.SyllableSynced or LyricsSyncType.MixedSynced => "Word",
                LyricsSyncType.LineSynced => "Line",
                _ => "Untimed"
            };
            string label = LyricsSourceCatalog.GetDisplayName(choice.Provider) + " · " + Translations.Get("Lyrics.Choose." + mode);
            if (document.Lines.Any(line => !string.IsNullOrWhiteSpace(line.Translation)))
                label += " · " + Translations.Get("Lyrics.Choose.Translated");
            if (choice.LocalName is { } relative) label += " · " + Limit(relative, 48);
            var lines = document.Lines.Where(l => !l.IsBackground && !string.IsNullOrWhiteSpace(l.Text))
                .Select(l => l.Text.Trim()).Take(2);
            string preview = Limit(string.Join("  /  ", lines), 74);
            bool current = choice.IsPlaying(playing);
            return new ChoiceRow(choice, label, preview,
                Translations.Get(current ? "Lyrics.Choose.Current" : "Lyrics.Choose.Use"), !current);
        }).ToArray();
    }

    private void SelectLyrics_Click(object sender, RoutedEventArgs e)
    {
        if (_isUnloaded || _comparison is not { } comparison ||
            sender is not FrameworkElement { DataContext: ChoiceRow { CanChoose: true } row } ||
            _alternatives?.Contains(row.Value) != true) return;
        bool replacingShare = _showingAppliedShare;
        if (!_mediaSessionService.ApplySharedLyrics(comparison.Track, comparison.Generation, row.Value.Lyrics, isChoice: true) ||
            !_mediaSessionService.IsSharedLyricsContextCurrent(comparison.Generation))
        {
            CloseComparison("Changed");
            return;
        }
        if (replacingShare) ResetShareLookup();
        bool saved = _mediaSessionService.ActiveLyricsChoice is { } chosen &&
                     SongLyricsChoice.Remember(SettingsManager.Current, chosen, row.Value);
        CloseComparison(saved ? "Applied" : "Temporary");
        UpdateChoiceRow(_mediaSessionService.CurrentSnapshot, force: true);
    }

    private void RestoreLyrics_Click(object sender, RoutedEventArgs e)
    {
        if (_isUnloaded || _lastChoiceTrack is not { } track) return;
        CloseComparison();
        if (_activeShareLookup is not null || _retryShareGeneration.HasValue) ResetShareLookup();
        if (_isUnloaded) return;
        var (before, generation) = _mediaSessionService.CaptureSharedLyricsContext();
        var request = _mediaSessionService.ActiveLyricsChoice ?? SongLyricsChoice.Request(before);
        if (!SharedLyricsPlayback.SamePlayback(track, before) ||
            !_mediaSessionService.RestoreAutomaticLyrics(before, generation)) return;
        SongLyricsChoice.Remember(SettingsManager.Current, request, null);
        CloseComparison("Restored");
        UpdateChoiceRow(_mediaSessionService.CurrentSnapshot, force: true);
    }
}
