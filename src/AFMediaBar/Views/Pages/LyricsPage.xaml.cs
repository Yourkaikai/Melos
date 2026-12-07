using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;
using AFMediaBar.ViewModels.Pages;
using Wpf.Ui.Abstractions.Controls;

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

    private bool _listenersAttached;

    /// <summary>歌词页视图模型。 / ViewModel for the lyrics settings page.</summary>
    public LyricsViewModel ViewModel { get; }

    /// <summary>初始化歌词设置页。 / Initializes the lyrics settings page.</summary>
    public LyricsPage(LyricsViewModel viewModel)
    {
        ViewModel = viewModel;
        DataContext = this;
        InitializeComponent();
        UpdateLocalizedFallbackText();
        UpdateSystemAnimationWarning();
    }

    /// <summary>页面首次加载时执行入场揭示并检查系统动画设置。 / Reveals the page on load and checks system animation settings.</summary>
    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        AttachListeners();
        UpdateLocalizedFallbackText();
        UpdateSystemAnimationWarning();
        SettingsRevealAnimator.Play(sender as Panel);
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e) => DetachListeners();

    private void AttachListeners()
    {
        if (_listenersAttached)
            return;

        _listenersAttached = true;
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        Translations.LanguageChanged += OnLanguageChanged;
    }

    private void DetachListeners()
    {
        if (!_listenersAttached)
            return;

        _listenersAttached = false;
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
        Dispatcher.BeginInvoke(UpdateLocalizedFallbackText);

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
            Process.Start(new ProcessStartInfo(VisualEffectsSettingsUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Warn(
                "Settings",
                $"无法打开 Windows 视觉效果设置 / failed to open Windows visual effects settings: {ex.Message}");
        }
    }

    private async void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        if (await SettingsResetDialog.ConfirmAsync(this, "Common.Page.Lyrics"))
            ViewModel.ResetLyrics();
    }
}
