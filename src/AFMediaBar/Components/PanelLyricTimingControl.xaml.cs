using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;
using AFMediaBar.Views.Windows;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace AFMediaBar.Components;

/// <summary>调节当前曲目与当前播放器的歌词时间偏移。 / Adjusts lyric timing for the active recording and player default.</summary>
public partial class PanelLyricTimingControl : UserControl
{
    private TaskbarFullPanelWindow? _player;
    private PanelLyricTimingTarget? _target;
    private int? _shownOffset;
    private int? _shownPlayerDefault;
    private int? _shownTrackDelta;

    public PanelLyricTimingControl()
    {
        InitializeComponent();
        Loaded += Control_Loaded;
        Unloaded += Control_Unloaded;
    }

    private void Control_Loaded(object sender, RoutedEventArgs e)
    {
        if (_player is not null || Window.GetWindow(this)?.Owner is not TaskbarFullPanelWindow player) return;

        _player = player;
        player.LyricTimingTargetChanged += RefreshTarget;
        SettingsManager.SettingsChanged += Settings_Changed;
        Translations.LanguageChanged += Language_Changed;
        RefreshTarget();
    }

    private void Control_Unloaded(object sender, RoutedEventArgs e)
    {
        if (_player is not { } player) return;

        player.LyricTimingTargetChanged -= RefreshTarget;
        SettingsManager.SettingsChanged -= Settings_Changed;
        Translations.LanguageChanged -= Language_Changed;
        _player = null;
        _target = null;
        _shownOffset = null;
        _shownPlayerDefault = null;
        _shownTrackDelta = null;
    }

    private void Settings_Changed(object? sender, SettingsChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(AppSettings.LyricTimingOffsets) or nameof(AppSettings.PlayerLyricTimingOffsets))
            Dispatcher.InvokeAsync(RefreshTarget);
    }

    private void Language_Changed(object? sender, EventArgs e) => Dispatcher.InvokeAsync(() =>
    {
        if (_target is { } target && _shownOffset is { } offset)
        {
            ShowStatus(offset);
            ShowPlayerDefaultState(target, offset, _shownTrackDelta ?? 0, _shownPlayerDefault ?? 0);
        }
    });

    private void RefreshTarget()
    {
        var next = _player?.CurrentLyricTimingTarget;
        bool trackChanged = next != _target;
        _target = next;
        LyricTimingEditor.Visibility = next is null ? Visibility.Collapsed : Visibility.Visible;
        LyricTimingUnavailableText.Visibility = next is null ? Visibility.Visible : Visibility.Collapsed;

        if (next is not { } target)
        {
            _shownOffset = null;
            _shownPlayerDefault = null;
            _shownTrackDelta = null;
            PlayerDefaultContainer.Visibility = Visibility.Collapsed;
            return;
        }

        int trackDelta = SettingsManager.GetLyricTimingOffset(target.Key);
        int playerDefault = SettingsManager.GetPlayerLyricTimingOffset(target.PlayerKey);
        int effective = LyricTimingPolicy.ResolveEffectiveOffsetTenths(trackDelta, playerDefault);
        if (trackChanged || effective != _shownOffset || playerDefault != _shownPlayerDefault || trackDelta != _shownTrackDelta)
        {
            ShowTimingState(target, effective, trackDelta, playerDefault);
            if (trackChanged && LyricTimingInput.IsKeyboardFocused) LyricTimingInput.SelectAll();
        }
    }

    private PanelLyricTimingTarget? GetActiveTarget()
    {
        if (_target is { } target && _player?.CurrentLyricTimingTarget == target) return target;

        RefreshTarget();
        return null;
    }

    private void LyricTimingInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;

        ApplyInput();
        e.Handled = true;
    }

    private void LyricTimingInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (LyricTimingErrorText is { } error) error.Visibility = Visibility.Collapsed;
    }

    private void LyricTimingApplyButton_Click(object sender, RoutedEventArgs e) => ApplyInput();
    private void LyricTimingLaterButton_Click(object sender, RoutedEventArgs e) => StepTiming(-LyricTimingAdjustment.StepTenths);
    private void LyricTimingEarlierButton_Click(object sender, RoutedEventArgs e) => StepTiming(LyricTimingAdjustment.StepTenths);

    private void LyricTimingResetButton_Click(object sender, RoutedEventArgs e)
    {
        if (GetActiveTarget() is not { } target) return;

        LyricTimingPolicy.ResetTrackOrPlayerOffset(target.Key, target.PlayerKey);
        RefreshTarget();
    }

    private void SetPlayerDefaultButton_Click(object sender, RoutedEventArgs e)
    {
        if (GetActiveTarget() is not { PlayerKey: { Length: > 0 } playerKey } target) return;

        int effective = LyricTimingPolicy.ResolveEffectiveOffsetTenths(target.Key, target.SourceId, target.SourceName);
        LyricTimingPolicy.SaveAsPlayerDefault(target.Key, playerKey, effective);
        RefreshTarget();
    }

    private void ClearPlayerDefaultButton_Click(object sender, RoutedEventArgs e)
    {
        if (GetActiveTarget() is not { PlayerKey: { Length: > 0 } playerKey } target) return;

        LyricTimingPolicy.ClearPlayerDefault(target.Key, playerKey);
        RefreshTarget();
    }

    internal static bool TryParseSeconds(string text, CultureInfo culture, out decimal seconds)
    {
        const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        string cleaned = text.Trim().Replace(culture.NumberFormat.NegativeSign, "-")
            .Replace("\u061c", "").Replace("\u200e", "").Replace("\u200f", "")
            .Replace('−', '-').Replace(culture.NumberFormat.NumberDecimalSeparator, ".");
        return decimal.TryParse(cleaned, style, CultureInfo.InvariantCulture, out seconds);
    }

    private void ApplyInput()
    {
        if (GetActiveTarget() is not { } target) return;

        if (!TryParseSeconds(LyricTimingInput.Text, CultureInfo.CurrentCulture, out decimal seconds) ||
            seconds < LyricTimingAdjustment.MinimumTenths / 10m || seconds > LyricTimingAdjustment.MaximumTenths / 10m ||
            decimal.Truncate(seconds * 10m) != seconds * 10m)
        {
            LyricTimingErrorText.Visibility = Visibility.Visible;
            LyricTimingInput.Focus();
            LyricTimingInput.SelectAll();
            return;
        }

        SetEffectiveOffset(target, (int)(seconds * 10m));
        if (LyricTimingInput.IsKeyboardFocused) LyricTimingInput.SelectAll();
    }

    private void StepTiming(int delta)
    {
        if (GetActiveTarget() is not { } target) return;

        int current = LyricTimingPolicy.ResolveEffectiveOffsetTenths(target.Key, target.SourceId, target.SourceName);
        int next = Math.Clamp(current + delta, LyricTimingAdjustment.MinimumTenths, LyricTimingAdjustment.MaximumTenths);
        SetEffectiveOffset(target, next);
    }

    private void SetEffectiveOffset(PanelLyricTimingTarget target, int desiredEffective)
    {
        LyricTimingPolicy.ApplyTrackEffectiveOffset(target.Key, target.PlayerKey, desiredEffective);
        RefreshTarget();
    }

    private void ShowTimingState(PanelLyricTimingTarget target, int effective, int trackDelta, int playerDefault)
    {
        _shownOffset = effective;
        _shownPlayerDefault = playerDefault;
        _shownTrackDelta = trackDelta;
        LyricTimingEarlierButton.IsEnabled = effective < LyricTimingAdjustment.MaximumTenths;
        LyricTimingLaterButton.IsEnabled = effective > LyricTimingAdjustment.MinimumTenths;
        LyricTimingInput.Text = (effective / 10m).ToString("0.0", CultureInfo.CurrentCulture);
        LyricTimingErrorText.Visibility = Visibility.Collapsed;
        ShowStatus(effective);
        ShowPlayerDefaultState(target, effective, trackDelta, playerDefault);
    }

    private void ShowStatus(int offset) => LyricTimingStatusText.Text = offset switch
    {
        > 0 => Translations.Format("Panel.LyricTiming.CurrentEarlier", offset / 10m),
        < 0 => Translations.Format("Panel.LyricTiming.CurrentLater", -offset / 10m),
        _ => Translations.Get("Panel.LyricTiming.Original")
    };

    private void ShowPlayerDefaultState(PanelLyricTimingTarget target, int effective, int trackDelta, int playerDefault)
    {
        bool canResetToPlayerDefault = trackDelta != 0 && playerDefault != 0;
        LyricTimingResetButton.Content = canResetToPlayerDefault
            ? TranslateOrFallback("Panel.LyricTiming.ResetToPlayerDefault", "恢复默认")
            : Translations.Get("Panel.LyricTiming.Reset");
        LyricTimingResetButton.IsEnabled = effective != 0 || trackDelta != 0 || playerDefault != 0;

        var playerName = ResolvePlayerDisplayName(target);
        if (string.IsNullOrWhiteSpace(target.PlayerKey) || string.IsNullOrWhiteSpace(playerName))
        {
            PlayerDefaultContainer.Visibility = Visibility.Collapsed;
            return;
        }

        bool hasPlayerDefault = playerDefault != 0;
        bool matchesPlayerDefault = effective == playerDefault;
        if (!hasPlayerDefault && effective == 0)
        {
            PlayerDefaultContainer.Visibility = Visibility.Collapsed;
            return;
        }

        PlayerDefaultContainer.Visibility = Visibility.Visible;
        if (matchesPlayerDefault && hasPlayerDefault)
        {
            var activeLabel = FormatOrFallback("Panel.LyricTiming.PlayerDefaultActive", "已设为 {0} 默认", playerName);
            PlayerDefaultActiveText.Text = activeLabel;
            PlayerDefaultActiveBadge.ToolTip = activeLabel;
            PlayerDefaultActiveBadge.Visibility = Visibility.Visible;
            PlayerDefaultOverriddenBadge.Visibility = Visibility.Collapsed;
            SetPlayerDefaultButton.Visibility = Visibility.Collapsed;
        }
        else if (effective != 0)
        {
            var actionLabel = FormatOrFallback("Panel.LyricTiming.SetPlayerDefault", "设为 {0} 默认", playerName);
            SetPlayerDefaultText.Text = actionLabel;
            SetPlayerDefaultButton.ToolTip = actionLabel;
            AutomationProperties.SetName(SetPlayerDefaultButton, actionLabel);
            SetPlayerDefaultButton.Visibility = Visibility.Visible;
            PlayerDefaultActiveBadge.Visibility = Visibility.Collapsed;
            PlayerDefaultOverriddenBadge.Visibility = Visibility.Collapsed;
        }
        else
        {
            var overriddenLabel = FormatOrFallback(
                "Panel.LyricTiming.PlayerDefaultOverriddenFormat",
                "{0}默认 {1} · 本曲已归零",
                playerName,
                FormatOffset(playerDefault));
            PlayerDefaultOverriddenText.Text = overriddenLabel;
            PlayerDefaultOverriddenBadge.ToolTip = overriddenLabel;
            AutomationProperties.SetName(PlayerDefaultOverriddenBadge, overriddenLabel);
            PlayerDefaultOverriddenBadge.Visibility = Visibility.Visible;
            SetPlayerDefaultButton.Visibility = Visibility.Collapsed;
            PlayerDefaultActiveBadge.Visibility = Visibility.Collapsed;
        }

        ClearPlayerDefaultButton.Visibility = hasPlayerDefault ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string FormatOffset(int offsetTenths)
    {
        decimal seconds = offsetTenths / 10m;
        string sign = offsetTenths > 0 ? "+" : string.Empty;
        return string.Concat(sign, seconds.ToString("0.0", CultureInfo.CurrentCulture), "s");
    }

    private static string ResolvePlayerDisplayName(PanelLyricTimingTarget target)
    {
        if (!string.IsNullOrWhiteSpace(target.SourceName))
            return MediaSourceNameFormatter.Localize(target.SourceId, target.SourceName.Trim());
        if (!string.IsNullOrWhiteSpace(target.SourceId))
            return MediaSourceNameFormatter.GetDisplayName(target.SourceId, string.Empty);
        return string.Empty;
    }

    private static string TranslateOrFallback(string key, string fallback)
    {
        var value = Translations.Get(key);
        return string.Equals(value, key, StringComparison.Ordinal) ? fallback : value;
    }

    private static string FormatOrFallback(string key, string fallbackFormat, params object?[] args)
    {
        var template = Translations.Get(key);
        if (string.Equals(template, key, StringComparison.Ordinal))
            template = fallbackFormat;
        return string.Format(CultureInfo.CurrentCulture, template, args);
    }
}
