using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Components;

/// <summary>Native two-state checkbox for the three HiFi lyric controls. The setting owns its checked state.</summary>
public sealed class CardLyricsCheckBox : CheckBox
{
    private UIElement? _fadingGlyph;
    private long _animationGeneration;

    internal Func<bool>? ReadVisibility { get; set; }
    internal Action<bool>? WriteVisibility { get; set; }
    internal Func<bool>? AllowConfirmAnimation { get; set; }

    public CardLyricsCheckBox() => Unloaded += (_, _) => StopGlyphFade();

    internal void ApplyConfirmed(bool visible)
    {
        if (!visible) StopGlyphFade();
        SetCurrentValue(IsCheckedProperty, visible);
    }

    protected override void OnToggle() => RequestChange(explicitValue: null);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // Preserve the base WPF checkbox's explicit +/- keys without publishing an optimistic IsChecked.
        if (!e.Handled && !IsThreeState && e.Key is Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract)
        {
            e.Handled = true;
            IsPressed = false;
            RequestChange(e.Key is Key.OemPlus or Key.Add);
            return;
        }

        base.OnKeyDown(e);
    }

    private void RequestChange(bool? explicitValue)
    {
        if (!IsEnabled || ReadVisibility is not { } read || WriteVisibility is not { } write) return;
        bool before = read();
        bool requested = explicitValue ?? !before;
        if (requested != before)
        {
            try { write(requested); }
            catch (Exception error) { Debug.WriteLine($"[CardLyricsCheckBox] Visibility change failed: {error.GetType().Name}"); }
        }

        bool confirmed = read();
        ApplyConfirmed(confirmed);
        if (!before && confirmed) StartGlyphFade();
    }

    private bool CanAnimate() =>
        IsLoaded && IsVisible && !SystemParameters.HighContrast && MotionPolicy.ResolveCurrent().UseTransitions &&
        GlassControlMotion.GetMotionStrength(this) > 0 && (AllowConfirmAnimation?.Invoke() ?? true);

    private void StartGlyphFade()
    {
        StopGlyphFade();
        if (!CanAnimate() || Template?.FindName("LyricsFilledGlyph", this) is not UIElement glyph) return;

        double finalOpacity = (double)glyph.GetAnimationBaseValue(OpacityProperty);
        var fade = new DoubleAnimation(finalOpacity * 0.1, finalOpacity, TimeSpan.FromMilliseconds(120))
        {
            FillBehavior = FillBehavior.Stop, // Preserve the original template/hover opacity; never set a local base value.
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Timeline.SetDesiredFrameRate(fade, DisplayRefreshRatePolicy.CurrentDesiredFrameRate);
        long generation = _animationGeneration;
        _fadingGlyph = glyph;
        SystemParameters.StaticPropertyChanged += OnMotionPreferenceChanged;
        fade.Completed += (_, _) => { if (generation == _animationGeneration) StopGlyphFade(); };
        glyph.BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
    }

    private void OnMotionPreferenceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast))) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(() => { if (!CanAnimate()) StopGlyphFade(); });
        }
        else if (!CanAnimate()) StopGlyphFade();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_fadingGlyph is not null && e.Property == GlassControlMotion.MotionStrengthProperty && !CanAnimate())
            StopGlyphFade();
    }

    public override void OnApplyTemplate()
    {
        StopGlyphFade();
        base.OnApplyTemplate();
    }

    private void StopGlyphFade()
    {
        _animationGeneration++;
        if (_fadingGlyph is not { } glyph) return;
        _fadingGlyph = null;
        SystemParameters.StaticPropertyChanged -= OnMotionPreferenceChanged;
        glyph.BeginAnimation(OpacityProperty, null);
    }
}
