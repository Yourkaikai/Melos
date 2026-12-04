using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;
using AFMediaBar.Views.Windows;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AFMediaBar.Components;

/// <summary>调节当前曲目的歌词时间偏移。 / Adjusts lyric timing for the active recording.</summary>
public partial class PanelLyricTimingControl : UserControl
{
    private TaskbarFullPanelWindow? _player;
    private PanelLyricTimingTarget? _target;
    private int? _shownOffset;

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
    }

    private void Settings_Changed(object? sender, SettingsChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(AppSettings.LyricTimingOffsets))
            Dispatcher.InvokeAsync(RefreshTarget);
    }

    private void Language_Changed(object? sender, EventArgs e) => Dispatcher.InvokeAsync(() =>
    {
        if (_shownOffset is { } offset) ShowStatus(offset);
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
            return;
        }

        int offset = SettingsManager.GetLyricTimingOffset(target.Key);
        if (trackChanged || offset != _shownOffset)
        {
            ShowOffset(offset);
            if (trackChanged && LyricTimingInput.IsKeyboardFocused) LyricTimingInput.SelectAll();
        }
    }

    private string? GetActiveKey()
    {
        if (_target is { } target && _player?.CurrentLyricTimingTarget == target) return target.Key;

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
        if (GetActiveKey() is { } key) SetOffset(key, 0);
    }

    private void ApplyInput()
    {
        if (GetActiveKey() is not { } key) return;

        const NumberStyles numberStyles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        var input = LyricTimingInput.Text.Trim().Replace('−', '-');
        if ((!decimal.TryParse(input, numberStyles, CultureInfo.CurrentCulture, out decimal seconds) &&
             !decimal.TryParse(input, numberStyles, CultureInfo.InvariantCulture, out seconds)) ||
            seconds < LyricTimingAdjustment.MinimumTenths / 10m || seconds > LyricTimingAdjustment.MaximumTenths / 10m ||
            decimal.Truncate(seconds * 10m) != seconds * 10m)
        {
            LyricTimingErrorText.Visibility = Visibility.Visible;
            LyricTimingInput.Focus();
            LyricTimingInput.SelectAll();
            return;
        }

        SetOffset(key, (int)(seconds * 10m));
        if (LyricTimingInput.IsKeyboardFocused) LyricTimingInput.SelectAll();
    }

    private void StepTiming(int delta)
    {
        if (GetActiveKey() is not { } key) return;

        int offset = Math.Clamp(SettingsManager.GetLyricTimingOffset(key) + delta,
            LyricTimingAdjustment.MinimumTenths, LyricTimingAdjustment.MaximumTenths);
        SetOffset(key, offset);
    }

    private void SetOffset(string key, int offset)
    {
        SettingsManager.SetLyricTimingOffset(key, offset);
        ShowOffset(SettingsManager.GetLyricTimingOffset(key));
    }

    private void ShowOffset(int offset)
    {
        _shownOffset = offset;
        LyricTimingEarlierButton.IsEnabled = offset < LyricTimingAdjustment.MaximumTenths;
        LyricTimingLaterButton.IsEnabled = offset > LyricTimingAdjustment.MinimumTenths;
        LyricTimingInput.Text = (offset / 10m).ToString("0.0", CultureInfo.CurrentCulture);
        LyricTimingErrorText.Visibility = Visibility.Collapsed;
        ShowStatus(offset);
    }

    private void ShowStatus(int offset) => LyricTimingStatusText.Text = offset switch
    {
        > 0 => Translations.Format("Panel.LyricTiming.CurrentEarlier", offset / 10m),
        < 0 => Translations.Format("Panel.LyricTiming.CurrentLater", -offset / 10m),
        _ => Translations.Get("Panel.LyricTiming.Original")
    };
}
