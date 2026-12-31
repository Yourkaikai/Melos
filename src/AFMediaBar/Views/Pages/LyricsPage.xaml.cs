using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;
using AFMediaBar.ViewModels.Pages;
using Wpf.Ui.Abstractions.Controls;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace AFMediaBar.Views.Pages;

/// <summary>歌词设置页面。 / Lyric settings page.</summary>
public partial class LyricsPage : INavigableView<LyricsViewModel>
{
    internal const string SystemAnimationDisabledMessageKey = "Lyrics.SystemAnimationDisabled.Message";
    internal const string SystemAnimationDisabledActionKey = "Lyrics.SystemAnimationDisabled.Action";
    internal const string SystemAnimationDisabledFallbackMessage =
        "系统已关闭 Windows「动画效果」，任务栏流光与逐字高亮将被系统自动停用。可在 Windows 设置 → 辅助功能 → 视觉效果 → 开启「动画效果」恢复。";
    internal const string SystemAnimationDisabledFallbackAction = "打开视觉效果设置";
    private const string VisualEffectsSettingsUri = "ms-settings:easeofaccess-visualeffects";

    private readonly MediaSessionService _mediaSessionService;
    private readonly LyricsService _lyricsService;
    private readonly ShareLookupCancellationScope _shareLookupScope = new();
    private bool _listenersAttached;
    private bool _showingAppliedShare;
    private MediaSnapshot? _submittedShareTrack;
    private long? _retryShareGeneration;
    private bool _isUnloaded;
    private (long Sequence, long Generation)? _activeShareLookup;

    /// <summary>歌词页视图模型。 / ViewModel for the lyrics settings page.</summary>
    public LyricsViewModel ViewModel { get; }

    /// <summary>初始化歌词设置页。 / Initializes the lyrics settings page.</summary>
    public LyricsPage(
        LyricsViewModel viewModel,
        MediaSessionService mediaSessionService,
        LyricsService lyricsService)
    {
        ViewModel = viewModel;
        _mediaSessionService = mediaSessionService;
        _lyricsService = lyricsService;
        DataContext = this;
        InitializeComponent();
        UpdateLocalizedFallbackText();
        UpdateSystemAnimationWarning();
    }

    /// <summary>页面首次加载时执行入场揭示并检查系统动画设置。 / Reveals the page on load and checks system animation settings.</summary>
    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        _isUnloaded = false;
        AttachListeners();
        UpdateFolderRow();
        UpdateSpwRow();
        UpdateChoiceRow(_mediaSessionService.CurrentSnapshot, force: true);
        CheckSubmittedTrack(_mediaSessionService.CurrentSnapshot);
        UpdateLocalizedFallbackText();
        UpdateSystemAnimationWarning();
        SettingsRevealAnimator.Play(sender as Panel);
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        _isUnloaded = true;
        DetachListeners();
        CloseSpwEditor();
        CloseComparison();
        ResetShareLookup();
    }

    private void AttachListeners()
    {
        if (_listenersAttached)
            return;

        _listenersAttached = true;
        _mediaSessionService.SnapshotChanged += OnSnapshotChanged;
        SettingsManager.SettingsChanged += OnChoiceSettingsChanged;
        _mediaSessionService.SpwStatusChanged += UpdateSpwRow;
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        Translations.LanguageChanged += OnLanguageChanged;
    }

    private void DetachListeners()
    {
        if (!_listenersAttached)
            return;

        _listenersAttached = false;
        _mediaSessionService.SnapshotChanged -= OnSnapshotChanged;
        SettingsManager.SettingsChanged -= OnChoiceSettingsChanged;
        _mediaSessionService.SpwStatusChanged -= UpdateSpwRow;
        SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
        Translations.LanguageChanged -= OnLanguageChanged;
    }

    private void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) ||
            string.Equals(e.PropertyName, nameof(SystemParameters.ClientAreaAnimation), StringComparison.Ordinal))
        {
            Dispatcher.BeginInvoke(UpdateSystemAnimationWarning);
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            UpdateLocalizedFallbackText();
            if (_isUnloaded) return;
            UpdateChoiceRow(_mediaSessionService.CurrentSnapshot, force: true);
            UpdateFolderRow();
            UpdateSpwRow();
            if (_comparison is not null) RenderChoices();
        });

    private void UpdateSystemAnimationWarning() =>
        SystemAnimationWarningCard.Visibility = SystemParameters.ClientAreaAnimation
            ? Visibility.Collapsed
            : Visibility.Visible;

    private void UpdateLocalizedFallbackText()
    {
        SystemAnimationWarningText.Text = ResolveLocalizedText(
            SystemAnimationDisabledMessageKey,
            SystemAnimationDisabledFallbackMessage);
        OpenVisualEffectsSettingsButton.Content = ResolveLocalizedText(
            SystemAnimationDisabledActionKey,
            SystemAnimationDisabledFallbackAction);
    }

    private static string ResolveLocalizedText(string key, string fallback)
    {
        var value = Translations.Get(key);
        return string.IsNullOrWhiteSpace(value) || string.Equals(value, key, StringComparison.Ordinal)
            ? fallback
            : value;
    }

    private void OpenVisualEffectsSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var launched = Process.Start(new ProcessStartInfo(VisualEffectsSettingsUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Warn(
                "Settings",
                $"无法打开 Windows 视觉效果设置 / failed to open Windows visual effects settings: {ex.Message}");
        }
    }

    private void SodaShareLink_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        if (!e.IsRepeat)
            _ = ExecuteShareLookupAsync();
    }

    private void SodaShareLink_TextChanged(object sender, TextChangedEventArgs e) => ResetShareLookup();

    // 修改后再改回同一链接也要作废旧请求。 / Editing back to the same link must not revive the old request.
    private void ResetShareLookup()
    {
        _activeShareLookup = null;
        long invalidation = _shareLookupScope.CancelAll();
        if (!_shareLookupScope.IsCurrent(invalidation)) return;
        _showingAppliedShare = false;
        SetShareRetry(null);
        SodaShareStatus?.ClearValue(TextBlock.TextProperty);
        if (!_isUnloaded) _submittedShareTrack = null;
        SodaShareButton?.ClearValue(IsEnabledProperty);
    }

    private void RejectShareLookup(string key)
    {
        _activeShareLookup = null;
        long invalidation = _shareLookupScope.CancelAll();
        if (!_isUnloaded && _shareLookupScope.IsCurrent(invalidation))
            ShowShareStatus(key);
    }

    private void OnSnapshotChanged(object? sender, MediaSnapshot snapshot)
    {
        if (SettingsManager.Current.SpwLyrics.Enabled) UpdateSpwRow();
        UpdateChoiceRow(snapshot);
        if (!CheckSubmittedTrack(snapshot)) return;
        if ((_activeShareLookup?.Generation ?? _retryShareGeneration) is long generation &&
            !_mediaSessionService.IsSharedLyricsContextCurrent(generation))
        {
            RejectShareLookup("Lyrics.SodaShare.Mismatch");
            return;
        }

        if (!_showingAppliedShare || _mediaSessionService.HasActiveSharedLyrics) return;
        _showingAppliedShare = false;
        SodaShareStatus.ClearValue(TextBlock.TextProperty);
    }

    // Bind only a submitted link. A draft can be pasted before playback starts.
    private bool CheckSubmittedTrack(MediaSnapshot? current)
    {
        if (_submittedShareTrack is not { } previous || current is not { IsConnected: true, Duration: > 0 })
            return true;
        if (SharedLyricsPlayback.SamePlayback(previous, current))
        {
            if (!SodaShareButton.IsEnabled)
            {
                SodaShareButton.ClearValue(IsEnabledProperty);
                SodaShareStatus.ClearValue(TextBlock.TextProperty);
            }
            return true;
        }
        if (SodaShareButton.IsEnabled)
        {
            if (SodaShareButton.IsKeyboardFocusWithin) SodaShareLink.Focus();
            SodaShareLink.SelectAll();
            SodaShareButton.IsEnabled = false;
            RejectShareLookup("Lyrics.SodaShare.Mismatch");
        }
        return false;
    }

    private void SetShareRetry(long? generation)
    {
        if (_retryShareGeneration == generation) return;
        _retryShareGeneration = generation;
        SodaShareButton.SetResourceReference(ContentControl.ContentProperty, LocalizationService.ResourceKeyPrefix +
            (generation.HasValue ? "Lyrics.SodaShare.RetryAction" : "Lyrics.SodaShare.Action"));
    }

    private void ShowShareStatus(string key)
    {
        _showingAppliedShare = key == "Lyrics.SodaShare.Applied";
        SetShareRetry(key == "Lyrics.SodaShare.Retry" ? _activeShareLookup?.Generation : null);
        if (SodaShareStatusIcon is not null)
            SodaShareStatusIcon.Symbol = key switch
            {
                "Lyrics.SodaShare.Applied" => SymbolRegular.CheckmarkCircle24,
                "Lyrics.SodaShare.Loading" => SymbolRegular.Clock24,
                "Lyrics.SodaShare.Retry" or "Lyrics.SodaShare.BadLink" => SymbolRegular.Warning24,
                _ => SymbolRegular.Info24
            };
        SodaShareStatus.SetResourceReference(TextBlock.TextProperty, LocalizationService.ResourceKeyPrefix + key);
    }

    private async void SodaShareButton_Click(object sender, RoutedEventArgs e) =>
        await ExecuteShareLookupAsync();

    private async Task ExecuteShareLookupAsync()
    {
        if (_isUnloaded || SodaShareButton?.IsEnabled == false)
            return;

        CloseComparison();
        if (_retryShareGeneration is long previous && !_mediaSessionService.IsSharedLyricsContextCurrent(previous))
        {
            RejectShareLookup("Lyrics.SodaShare.Mismatch");
            return;
        }
        var (before, generation) = _mediaSessionService.CaptureSharedLyricsContext();
        if (!CheckSubmittedTrack(before)) return;
        var input = SodaShareLink.Text;
        bool soda = SodaShareLyrics.TryUrl(input, out _, out _);
        bool kuwo = KuwoShareLyrics.TryTrackId(input, out _);
        bool kugou = KugouShareLyrics.IsSupportedShareInput(input);
        if (!soda && !kuwo && !kugou)
        {
            RejectShareLookup("Lyrics.SodaShare.BadLink");
            return;
        }
        bool matchesPlayer = before.IsConnected &&
            (!soda || MediaSourceKindPolicy.MatchesSourceId(before.SourceId, MediaSourceKindPolicy.SodaMusicIdFragments)) &&
            (!kuwo || KuwoShareLyrics.IsSource(before.SourceId)) &&
            (!kugou || KugouShareLyrics.IsKugouSource(before.SourceId));
        if (!matchesPlayer || before.Duration <= 0)
        {
            RejectShareLookup(matchesPlayer ? "Lyrics.SodaShare.NeedDuration" : "Lyrics.SodaShare.NeedPlayer");
            return;
        }

        // Canceling a previous lookup may itself clear the field, start another request or unload this page.
        _activeShareLookup = null;
        var (token, sequence) = _shareLookupScope.BeginNext();
        bool CanPublish()
        {
            if (_isUnloaded || token.IsCancellationRequested || !_shareLookupScope.IsCurrent(sequence))
                return false;
            if (_mediaSessionService.IsSharedLyricsContextCurrent(generation))
                return true;
            RejectShareLookup("Lyrics.SodaShare.Mismatch");
            return false;
        }

        try
        {
            if (!CanPublish()) return;
            _activeShareLookup = (sequence, generation);
            _submittedShareTrack = before with { Artwork = null, Lyrics = null };
            ShowShareStatus("Lyrics.SodaShare.Loading");
            var lyrics = await FetchShareLyricsAsync(before, input, soda, kuwo, token);
            if (!CanPublish()) return;

            // Applying lyrics raises a snapshot event synchronously. Its listeners can change the track.
            var status = lyrics is null ? "Lyrics.SodaShare.NoLyrics" :
                _mediaSessionService.ApplySharedLyrics(before, generation, lyrics)
                    ? "Lyrics.SodaShare.Applied"
                    : "Lyrics.SodaShare.Mismatch";
            if (CanPublish()) ShowShareStatus(status);
        }
        catch (Exception ex)
        {
            if (!CanPublish()) return;
            // Never put a share link, response body or credentials in the application log.
            if (ex is not (HttpRequestException or OperationCanceledException or IOException))
                AppLogService.Current?.Warn("Lyrics", $"分享取词出错 / Share lookup failed ({ex.GetType().Name})");
            ShowShareStatus("Lyrics.SodaShare.Retry");
        }
        finally
        {
            if (_activeShareLookup?.Sequence == sequence)
                _activeShareLookup = null;
            _shareLookupScope.Complete(sequence);
        }
    }

    internal virtual async Task<LyricsResult?> FetchShareLyricsAsync(
        MediaSnapshot before, string input, bool soda, bool kuwo, CancellationToken token)
    {
        var settings = SettingsManager.Current;
        var request = new LyricsRequest(before.Title, before.LyricsArtist ?? before.Artist, "", before.Duration, null,
            FilterInfoLines: settings.LyricsInfoLineFilterEnabled, SourceAppId: before.SourceId,
            ArtistSeparators: settings.LyricsArtistSeparators.Separators);
        if (soda)
        {
            var match = await SodaShareLyrics.FetchAsync(input, token, request.FilterInfoLines);
            return match is not null && SodaShareLyrics.SameSong(before, match) ? match.Lyrics : null;
        }

        if (kuwo)
            return await KuwoShareLyrics.FetchAsync(input, before, token, request);

        var kugouProvider = _lyricsService.KugouProvider;
        if (kugouProvider is null)
            return null;

        return await kugouProvider.GetLyricsForShareAsync(request, input, token);
    }

    private async void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        if (await SettingsResetDialog.ConfirmAsync(this, "Common.Page.Lyrics"))
            ViewModel.ResetLyrics();
    }
}
