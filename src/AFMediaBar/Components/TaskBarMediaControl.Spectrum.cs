using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Components;

/// <summary>
/// 任务栏媒体控件的频谱呈现：按柱数与样式重建视觉树，并把采样值画上去。
/// Spectrum presentation for the taskbar media control: rebuilds the visual tree for the current bar count and style, then
/// draws the sampled values into it.
/// </summary>
public partial class TaskBarMediaControl
{
    /// <summary>像素柱状图未点亮方块的相对不透明度；留一点亮度才看得出这是一列像素而不是空白。 / Relative opacity of an unlit pixel block; a little brightness is what makes the column read as pixels rather than as empty space.</summary>
    private const double UnlitPixelOpacity = 0.16;

    // Use a wider threshold to wake from idle so weak noise cannot repeatedly brighten the spectrum.
    private const float SpectrumSilenceLevel = 0.02f;
    private const float SpectrumWakeLevel = 0.035f;
    private static readonly TimeSpan SpectrumSampleGapGrace = TimeSpan.FromMilliseconds(120);

    /// <summary>持续静音后才降低频谱亮度。 / Delay before sustained silence dims the spectrum.</summary>
    private static readonly TimeSpan SpectrumSilenceGrace = TimeSpan.FromMilliseconds(1200);

    /// <summary>暂停时更快落到静置亮度。 / Settle to idle brightness sooner when paused.</summary>
    private static readonly TimeSpan SpectrumPausedSilenceGrace = TimeSpan.FromMilliseconds(320);

    private const double SpectrumDimmedOpacity = 0.38;

    private static readonly TimeSpan SpectrumDimDuration = TimeSpan.FromMilliseconds(240);
    private static readonly TimeSpan SpectrumWakeDuration = TimeSpan.FromMilliseconds(160);

    private readonly Stopwatch _spectrumSilenceWatch = new();
    private bool _spectrumDimmed = true;

    private readonly List<(Border Bar, ScaleTransform Scale)> _spectrumBars = [];
    private readonly List<List<Border>> _spectrumPixelColumns = [];
    // 用完整限定名，避免与隐式 using 引入的 System.IO.Path 冲突。
    // Fully qualified so it cannot collide with System.IO.Path, which the implicit usings bring in.
    private System.Windows.Shapes.Path? _spectrumWaveform;
    private PolyLineSegment? _spectrumWaveformSegment;
    private SpectrumPoint[] _spectrumOutline = [];
    private int _appliedSpectrumBandCount = -1;
    private int _appliedSpectrumGap;

    /// <summary>最近一次重建视觉树时使用的频谱内容区横轴尺寸（DIP）；它变了就必须重建柱子的高度。 / Cross-axis size of the spectrum content used by the last rebuild, in DIP; a change means the bars have to be rebuilt.</summary>
    private double _appliedSpectrumContentHeight;
    private SpectrumStyle? _appliedSpectrumStyle;
    private Color? _spectrumForegroundColor;
    private Brush? _spectrumForegroundBrush;
    private readonly float[] _targetSpectrum = new float[SpectrumComponentSettings.MaximumBandCount];
    private readonly float[] _displayedSpectrum = new float[SpectrumComponentSettings.MaximumBandCount];
    private DispatcherTimer? _spectrumFrameTimer;
    private long _lastSpectrumFrameTimestamp;
    private bool _spectrumLifetimeHooked;

    /// <summary>
    /// 频谱采样最高 30 Hz。逐帧跟随以 16 ms 为目标，队列忙时先处理输入，再按实际经过时间更新波形。
    /// Spectrum samples arrive at up to 30 Hz. The follower targets 16 ms, yielding to input
    /// and using elapsed time when the dispatcher is busy.
    /// </summary>
    private static readonly TimeSpan SpectrumFrameInterval = TimeSpan.FromMilliseconds(16);

    /// <summary>
    /// 按硬件性能档位解析频谱逐帧跟随间隔：省电/极简档降至 33 ms（~30 Hz），高配/均衡保持 16 ms（~60 Hz）。
    /// Resolves the spectrum follower frame interval for the active hardware tier.
    /// </summary>
    internal static TimeSpan ResolveSpectrumFrameInterval(HardwarePerformanceTier tier) =>
        tier is HardwarePerformanceTier.Efficiency or HardwarePerformanceTier.Minimal
            ? TimeSpan.FromMilliseconds(33)
            : SpectrumFrameInterval;

    /// <summary>档位切换时立即同步频谱跟随计时器，避免降级到极简档后仍残留 60 Hz 计时器。 / Syncs the spectrum follower timer immediately after a performance tier change.</summary>
    internal void ApplySpectrumPerformanceTier()
    {
        if (!CurrentMotion.UseContinuousMotion)
        {
            if (_spectrumFrameTimer?.IsEnabled == true)
            {
                SnapSpectrumTargets();
                DrawSmoothedSpectrum(SettingsManager.Current.SpectrumComponent);
                StopSpectrumFrameTimer();
            }
            return;
        }

        if (_spectrumFrameTimer is not null)
        {
            var desired = ResolveSpectrumFrameInterval(HardwarePerformanceTierPolicy.CurrentTier);
            if (_spectrumFrameTimer.Interval != desired)
                _spectrumFrameTimer.Interval = desired;
        }
    }

    /// <summary>
    /// 默认任务栏胶囊采用 4 柱，律动舞台采用 5 柱，为歌词留出宽度。
    /// By default the capsule uses four bands, or five on the Kinetic Stage, to give lyrics room.
    /// </summary>
    private int EffectiveBandCount =>
        _currentMode == WindowMode.Taskbar
            ? SpectrumPresentationPolicy.ResolveTaskbarBandCount(SettingsManager.Current.SpectrumComponent.BandCount, IsKineticStageActive,
                SettingsManager.Current.SpectrumComponent.CustomTaskbarSize)
            : SettingsManager.Current.SpectrumComponent.BandCount;

    /// <summary>
    /// 宿主采样应使用的段数：必须与实际上屏的柱数一致，否则频段边界按 9 段算、却只画前 4 根，
    /// 显示的就永远是 45–680Hz 的低频段——能量顶满、柱高几乎不变，频谱读起来像一枚死图标。
    /// Band count the host must sample with: it has to match the bars on screen, otherwise edges are computed for
    /// nine bands while only the first four are drawn, pinning the display to the 45–680Hz low end where levels
    /// saturate and the spectrum reads as a static glyph.
    /// </summary>
    internal int EffectiveSpectrumBandCount => EffectiveBandCount;

    internal bool IsSpectrumPresented => IsLoaded && IsSpectrumComponentVisible && TaskbarSpectrum.IsVisible && !IsAdvancePruned;

    internal event EventHandler? AudioPresentationChanged;
    private (bool Spectrum, bool Light, bool Kinetic, bool Voiceprint) _lastAudioPresentation;
    private long _lastVoiceprintSample;

    internal bool NeedsVoiceprintSamples =>
        SettingsManager.Current.SpectrumComponent.VoiceprintEnabled &&
        _currentMode == WindowMode.Taskbar && !_isVertical && IsLoaded && SongInfoSurface.IsVisible &&
        _isConnected && BelievedPlaying && !IsAdvancePruned && CapsuleVoiceprint.Fits(SongInfoSurface.RenderSize) &&
        CurrentMotion.UseContinuousMotion;

    internal void ApplyVoiceprintSample(ReadOnlySpan<float> bands, long now)
    {
        double elapsed = _lastVoiceprintSample == 0 ? 1d / 30 : Stopwatch.GetElapsedTime(_lastVoiceprintSample, now).TotalSeconds;
        _lastVoiceprintSample = now;
        SongVoiceprint.SetFrame(bands, elapsed);
    }

    internal void NotifyAudioPresentationChanged()
    {
        bool voiceprint = NeedsVoiceprintSamples;
        if (!voiceprint && _lastAudioPresentation.Voiceprint)
        {
            SongVoiceprint.Reset();
            _lastVoiceprintSample = 0;
        }
        var current = (IsSpectrumPresented, NeedsMusicLightSamples, NeedsKineticStageSamples, voiceprint);
        if (current == _lastAudioPresentation) return;
        _lastAudioPresentation = current;
        AudioPresentationChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>当前柱数决定的任务栏频谱占用宽度（DIP）。 / Width the taskbar spectrum occupies for the current bar count, in DIP.</summary>
    private double SpectrumSurfaceWidth =>
        SpectrumPresentationPolicy.CalculateSurfaceWidthDip(EffectiveBandCount, SettingsManager.Current.SpectrumComponent.BarGapDip);

    /// <summary>
    /// 让频谱与媒体文字共用同一支自动前景：柱状图、像素柱状图与波形都换成同一颜色，因此在浅色背景上一起转深、
    /// 在深色背景上一起转浅，强制浅色/深色与高对比度下也和文字完全一致。
    /// Gives the spectrum the same automatic foreground as the media text: bars, pixel blocks, and the waveform all take one
    /// colour, so they darken together on light backgrounds and lighten together on dark ones, and forced light/dark plus high
    /// contrast stay identical to the text as well.
    /// </summary>
    /// <param name="foreground">媒体文字正在使用的画刷。/ Brush currently used by the media text.</param>
    private Color? _spectrumAccentColor;
    private bool? _spectrumBrushDark;
    private bool? _spectrumBrushSymmetric;
    private Brush? _lastSpectrumInputForeground;

    private double ResolveEffectiveSpectrumHeightDip(SpectrumComponentSettings settings)
    {
        if (_currentMode != WindowMode.Taskbar) return SpectrumPresentationPolicy.ResolveContentHeightDip(settings);
        double requested = SpectrumPresentationPolicy.ResolveTaskbarHeightDip(settings, IsKineticStageActive);
        // A configured 34 DIP spectrum must still fit inside a 70% high capsule.
        if (!settings.CustomTaskbarSize || _isVertical) return requested;
        return Math.Min(requested, Math.Max(SpectrumComponentSettings.MinimumContentHeightDip,
            ResolveHorizontalTaskbarContentHeight()));
    }

    private static Color BlendColor(Color a, Color b, double bWeight) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * bWeight),
        (byte)Math.Round(a.G + (b.G - a.G) * bWeight),
        (byte)Math.Round(a.B + (b.B - a.B) * bWeight));

    internal void ApplySpectrumForeground(Brush foreground)
    {
        _lastSpectrumInputForeground = foreground;
        if (foreground is SolidColorBrush text)
        {
            var tint = SurfaceExperience.CapsuleBackgroundMode is CapsuleBackgroundMode.Transparent or CapsuleBackgroundMode.SolidColor
                ? text.Color : _capsuleField?.LyricPeak ?? text.Color;
            SongVoiceprint.SetTint(Color.FromArgb(_isDarkAppearance ? (byte)42 : (byte)32, tint.R, tint.G, tint.B));
        }
        Brush brush;
        Color? color = null;
        Color? accentColor = null;
        bool isDark = _isDarkAppearance;
        bool isSymmetric = SpectrumPresentationPolicy.IsSymmetric(SettingsManager.Current.SpectrumComponent.Style);

        // 高对比度下文字用的是系统画刷，它的不透明度本身就是对比度的一部分，因此这里不再压低，直接沿用同一支画刷。
        // Under high contrast the text uses the system brush whose opacity is part of the contrast guarantee, so it is reused
        // as-is instead of being dimmed.
        if (!SystemParameters.HighContrast && foreground is SolidColorBrush { Color: var resolved })
        {
            if (_currentMode == WindowMode.Taskbar)
            {
                bool isSolidCapsule = SurfaceExperience.CapsuleBackgroundMode == CapsuleBackgroundMode.SolidColor;
                var accent = GetEffectiveAccentColor();
                PanelColorFieldPolicy.ColorFieldPalette? albumField = isSolidCapsule ? null : _capsuleField;
                accentColor = albumField is { } peakField ? peakField.LyricPeak : (isSolidCapsule ? resolved : accent);
                bool isChromatic = !isSolidCapsule && (_displayArtworkProgressColors?.IsChromatic
                    ?? !OpticalColorCurve.IsNeutralChroma(OklchColor.FromColor(accent).C));
                var (coreTint, midTint, edgeTint) = albumField is { } field
                    ? (field.LyricPeak, field.LyricSung, field.LyricUnsung)
                    : isSolidCapsule
                        ? (resolved, resolved, resolved)
                        : CapsuleGlowPolicy.ResolveSpectrumPalette(accent, isChromatic, isDark);
                var grad = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1)
                };

                if (isDark)
                {
                    if (isSymmetric)
                    {
                        grad.GradientStops.Add(new GradientStop(Color.FromArgb(0x7E, midTint.R, midTint.G, midTint.B), 0.0));
                        grad.GradientStops.Add(new GradientStop(Color.FromArgb(0xD8, coreTint.R, coreTint.G, coreTint.B), 0.5));
                        grad.GradientStops.Add(new GradientStop(Color.FromArgb(0x7E, midTint.R, midTint.G, midTint.B), 1.0));
                    }
                    else
                    {
                        grad.GradientStops.Add(new GradientStop(Color.FromArgb(0xD8, coreTint.R, coreTint.G, coreTint.B), 0.0));
                        grad.GradientStops.Add(new GradientStop(Color.FromArgb(0xB4, midTint.R, midTint.G, midTint.B), 0.52));
                        grad.GradientStops.Add(new GradientStop(Color.FromArgb(0x68, edgeTint.R, edgeTint.G, edgeTint.B), 1.0));
                    }
                }
                else
                {
                    if (isSymmetric)
                    {
                        grad.GradientStops.Add(new GradientStop(Color.FromArgb(0x70, edgeTint.R, edgeTint.G, edgeTint.B), 0.0));
                        grad.GradientStops.Add(new GradientStop(Color.FromArgb(0xC0, coreTint.R, coreTint.G, coreTint.B), 0.5));
                        grad.GradientStops.Add(new GradientStop(Color.FromArgb(0x70, edgeTint.R, edgeTint.G, edgeTint.B), 1.0));
                    }
                    else
                    {
                        grad.GradientStops.Add(new GradientStop(Color.FromArgb(0xC0, coreTint.R, coreTint.G, coreTint.B), 0.0));
                        grad.GradientStops.Add(new GradientStop(Color.FromArgb(0x6A, edgeTint.R, edgeTint.G, edgeTint.B), 1.0));
                    }
                }

                grad.Freeze();
                brush = grad;
                color = resolved;
            }
            else
            {
                color = PlayerForegroundPolicy.ToSpectrumForeground(resolved);
                var solid = new SolidColorBrush(color.Value);
                solid.Freeze();
                brush = solid;
            }
        }
        else
        {
            brush = foreground;
        }

        if (color == _spectrumForegroundColor &&
            accentColor == _spectrumAccentColor &&
            _spectrumBrushDark == isDark &&
            _spectrumBrushSymmetric == isSymmetric &&
            (color is not null || ReferenceEquals(brush, _spectrumForegroundBrush)))
            return;

        _spectrumForegroundColor = color;
        _spectrumAccentColor = accentColor;
        _spectrumBrushDark = isDark;
        _spectrumBrushSymmetric = isSymmetric;
        _spectrumForegroundBrush = brush;
        foreach (var (bar, _) in _spectrumBars)
            bar.Background = brush;
        foreach (var column in _spectrumPixelColumns)
        {
            foreach (var dot in column)
                dot.Background = brush;
        }

        if (_spectrumWaveform is not null)
            _spectrumWaveform.Fill = brush;
    }

    /// <summary>频谱当前应使用的画刷；自动前景尚未解析时退回 XAML 里的默认画刷。 / Brush the spectrum should use; falls back to the XAML default until an automatic foreground is resolved.</summary>
    private Brush ResolveSpectrumBrush() => _spectrumForegroundBrush ?? (Brush)FindResource("TaskbarSpectrumBrush");

    /// <summary>
    /// 按当前设置重建频谱视觉树。柱数与样式相同则直接返回，因此每个采样周期调用它是安全的。
    /// Rebuilds the spectrum visual tree for the current settings. It returns immediately while the bar count and style are
    /// unchanged, so calling it once per sampling cycle is safe.
    /// </summary>
    internal void ConfigureSpectrum()
    {
        EnsureSpectrumLifetimeHooks();
        var settings = SettingsManager.Current.SpectrumComponent;
        var bandCount = EffectiveBandCount;
        var contentHeight = ResolveEffectiveSpectrumHeightDip(settings);
        if (_appliedSpectrumStyle == settings.Style &&
            _appliedSpectrumBandCount == bandCount && _appliedSpectrumGap == settings.BarGapDip &&
            Math.Abs(_appliedSpectrumContentHeight - contentHeight) < 0.01)
        {
            return;
        }

        if (_appliedSpectrumStyle is null)
            TaskbarSpectrum.Opacity = SpectrumDimmedOpacity;
        _appliedSpectrumStyle = settings.Style;
        _appliedSpectrumBandCount = bandCount;
        _appliedSpectrumGap = settings.BarGapDip;
        _appliedSpectrumContentHeight = contentHeight;
        if (_lastSpectrumInputForeground is not null)
            ApplySpectrumForeground(_lastSpectrumInputForeground);
        _spectrumBars.Clear();
        _spectrumPixelColumns.Clear();
        _spectrumWaveform = null;
        _spectrumWaveformSegment = null;
        _spectrumOutline = [];
        // 重建意味着样式或柱数变了：已有的显示值属于旧的形状，因此计时器停下、两边都从零开始，
        // 新的形状从静止长出来，而不是先跳到旧值再跟随。
        // A rebuild means the style or the bar count changed: the existing displayed levels belong to the old shape, so the timer
        // stops and both sides restart from zero. The new shape then grows out of silence instead of jumping to the old values
        // and following from there.
        StopSpectrumFrameTimer();
        Array.Clear(_targetSpectrum, 0, _targetSpectrum.Length);
        Array.Clear(_displayedSpectrum, 0, _displayedSpectrum.Length);
        TaskbarSpectrum.Children.Clear();
        TaskbarSpectrum.Width = SpectrumPresentationPolicy.CalculateContentWidthDip(bandCount, settings.BarGapDip);
        // 横轴尺寸由设置决定；几何只保证它装得进悬停表面（表面高度取文字区悬停块与"内容 + 两侧留白"的较大者）。
        // The cross-axis size comes from the settings; the geometry only makes sure it fits inside the hover surface, whose height is the
        // larger of the text hover block and the content plus its padding.
        TaskbarSpectrum.Height = contentHeight;

        switch (settings.Style)
        {
            case SpectrumStyle.Waveform:
                _spectrumWaveform = new System.Windows.Shapes.Path
                {
                    Fill = ResolveSpectrumBrush(),
                    Opacity = 0.95,
                    IsHitTestVisible = false
                };
                TaskbarSpectrum.Children.Add(_spectrumWaveform);
                _spectrumOutline = SpectrumPresentationPolicy.CreateWaveformOutline(
                    _displayedSpectrum.AsSpan(0, bandCount), settings.SensitivityPercent, contentHeight, settings.BarGapDip);
                BuildSpectrumWaveformGeometry(_spectrumOutline, settings);
                break;
            case SpectrumStyle.PixelBars:
                BuildSpectrumPixelColumns(bandCount, contentHeight);
                break;
            default:
                BuildSpectrumBars(bandCount, settings.Style, contentHeight);
                break;
        }

        // 样式或柱数变化后必须重画一次，否则新的视觉树会停在初始的最小高度上，直到下一次采样到来。
        // A style or bar-count change must be painted once here, otherwise the fresh tree sits at its initial stub height
        // until the next sample arrives.
        DrawSmoothedSpectrum(settings);
    }

    /// <summary>
    /// 把当前采样的频段值应用到任务栏静置层频谱。频段数量由调用方按设置裁剪，因此这里只按现有的视觉子元素绘制。
    /// Applies the current sampled band values to the taskbar rest-layer spectrum. The caller trims the band count to the
    /// settings, so this only draws into the visuals that exist.
    /// </summary>
    /// <param name="bands">归一化频段值（0–1）；空表示静音。/ Normalized band values, 0–1; empty means silence.</param>
    public void ApplySpectrum(ReadOnlySpan<float> bands)
    {
        if (!IsSpectrumPresented)
            return;

        // 这里再确认一次视觉树与设置一致：首次采样可能早于宿主的设置应用，没有这一步就会往空的画布上画。
        // The tree is re-checked here so it always matches the settings: the first sample can arrive before the host applies
        // its settings, and without this step it would be drawn into an empty canvas.
        ConfigureSpectrum();
        if (!PrepareSpectrumSample(ref bands))
            return;

        var settings = SettingsManager.Current.SpectrumComponent;
        CaptureSpectrumTargets(bands);
        bool targetsChanged = !_targetSpectrum.AsSpan().SequenceEqual(_displayedSpectrum);
        if (!CurrentMotion.UseContinuousMotion)
        {
            // 动效被降级时不做时间跟随，直接把显示值落到采样值上。
            // When motion is downgraded there is no follower: displayed levels snap onto the samples immediately.
            StopSpectrumFrameTimer();
            if (targetsChanged)
            {
                SnapSpectrumTargets();
                DrawSmoothedSpectrum(settings);
            }
        }
        else if (targetsChanged)
        {
            StartSpectrumFrameTimer();
        }
    }

    /// <summary>
    /// 短暂缺样保留当前高度，持续静音后落到原位置的低亮底线。
    /// Hold the last level across short sample gaps, then settle to a dim baseline in the same slot.
    /// </summary>
    private bool PrepareSpectrumSample(ref ReadOnlySpan<float> bands)
    {
        var peak = 0f;
        for (var index = 0; index < bands.Length; index++)
            peak = Math.Max(peak, bands[index]);

        if (peak >= (_spectrumDimmed ? SpectrumWakeLevel : SpectrumSilenceLevel))
        {
            _spectrumSilenceWatch.Reset();
            SetSpectrumDimmed(false);
            return true;
        }

        if (!_spectrumDimmed)
        {
            _spectrumSilenceWatch.Start();
            var elapsed = _spectrumSilenceWatch.Elapsed;
            if (elapsed < SpectrumSampleGapGrace)
                return false;

            var grace = BelievedPlaying ? SpectrumSilenceGrace : SpectrumPausedSilenceGrace;
            if (elapsed >= grace)
                SetSpectrumDimmed(true);
        }

        bands = ReadOnlySpan<float>.Empty;
        return true;
    }

    private void SetSpectrumDimmed(bool dimmed, bool animate = true)
    {
        double targetOpacity = dimmed ? SpectrumDimmedOpacity : 1;
        if (_spectrumDimmed == dimmed && (animate || TaskbarSpectrum.Opacity == targetOpacity)) return;
        _spectrumDimmed = dimmed;
        GlassControlMotion.Animate(TaskbarSpectrum, OpacityProperty,
            targetOpacity, dimmed ? SpectrumDimDuration : SpectrumWakeDuration,
            animate && CurrentMotion.UseTransitions && TaskbarSpectrum.IsVisible);
    }

    /// <summary>记录本次采样的目标值；采样频率由设置决定，通常远低于屏幕刷新率。 / Records the sampled targets; the sampling rate is user-configured and usually far below the display refresh rate.</summary>
    private void CaptureSpectrumTargets(ReadOnlySpan<float> bands)
    {
        var count = Math.Min(bands.Length, _appliedSpectrumBandCount);
        Array.Clear(_targetSpectrum, 0, _targetSpectrum.Length);
        for (var index = 0; index < count; index++)
            _targetSpectrum[index] = bands[index];
    }

    private void SnapSpectrumTargets() =>
        Array.Copy(_targetSpectrum, _displayedSpectrum, _displayedSpectrum.Length);

    /// <summary>
    /// 按真实经过时间把显示值向目标推进一步并重画。跟随是帧率无关的，因此高刷屏不会让频谱跑得更快。
    /// Advances displayed levels one step towards their targets using real elapsed time, then repaints. The follower is
    /// frame-rate independent, so a high-refresh display does not make the spectrum move faster.
    /// </summary>
    private void AdvanceSpectrumFrame()
    {
        using var operation = new UiFreezeWatchdog.Operation("Taskbar.Spectrum");
        var motion = CurrentMotion;
        if (!motion.UseContinuousMotion)
        {
            SnapSpectrumTargets();
            DrawSmoothedSpectrum(SettingsManager.Current.SpectrumComponent);
            StopSpectrumFrameTimer();
            return;
        }

        var timestamp = Stopwatch.GetTimestamp();
        // 首帧没有上一帧可比：按名义间隔推进，而不是把计时器空闲的那段时间也算进去，否则恢复播放时频谱会瞬间跳到目标。
        // The first frame has no predecessor: advance by the nominal interval instead of folding in however long the timer was
        // idle, which would otherwise make the spectrum jump straight onto its target when playback resumes.
        var elapsed = _lastSpectrumFrameTimestamp == 0
            ? SpectrumFrameInterval
            : Stopwatch.GetElapsedTime(_lastSpectrumFrameTimestamp, timestamp);
        _lastSpectrumFrameTimestamp = timestamp;

        var settings = SettingsManager.Current.SpectrumComponent;
        var followDuration = IsKineticStageActive && !SpectrumPresentationPolicy.NeedsFrameDrivenSmoothing(settings.Style)
            ? TimeSpan.FromMilliseconds(85)
            : motion.FastDuration;

        var settled = true;
        for (var index = 0; index < _appliedSpectrumBandCount && index < _displayedSpectrum.Length; index++)
        {
            _displayedSpectrum[index] = SpectrumPresentationPolicy.AdvanceDisplayedLevel(
                _displayedSpectrum[index],
                _targetSpectrum[index],
                elapsed,
                followDuration);
            if (settled && !SpectrumPresentationPolicy.IsDisplayedLevelSettled(_displayedSpectrum[index], _targetSpectrum[index]))
                settled = false;
        }

        // 追上目标就停表：静音或稳定状态下不该留着一个每帧唤醒 Dispatcher 的计时器。
        // Stop once the follower has caught up: a silent or steady spectrum must not keep a timer waking the dispatcher every
        // frame.
        if (settled)
        {
            SnapSpectrumTargets();
            StopSpectrumFrameTimer();
        }
        DrawSmoothedSpectrum(settings);
    }

    private void DrawSmoothedSpectrum(SpectrumComponentSettings settings)
    {
        switch (settings.Style)
        {
            case SpectrumStyle.PixelBars:
                DrawPixelSpectrum(settings);
                break;
            case SpectrumStyle.Waveform:
                DrawWaveformSpectrum(settings);
                break;
            default:
                DrawBarSpectrum(settings);
                break;
        }
    }

    private void StartSpectrumFrameTimer()
    {
        var desiredInterval = ResolveSpectrumFrameInterval(HardwarePerformanceTierPolicy.CurrentTier);
        if (_spectrumFrameTimer is null)
        {
            _spectrumFrameTimer = CreateFrameTimer(desiredInterval);
            _spectrumFrameTimer.Tick += (_, _) => AdvanceSpectrumFrame();
        }
        else if (_spectrumFrameTimer.Interval != desiredInterval)
        {
            _spectrumFrameTimer.Interval = desiredInterval;
        }

        if (_spectrumFrameTimer.IsEnabled)
            return;

        _lastSpectrumFrameTimestamp = 0;
        _spectrumFrameTimer.Start();
    }

    /// <summary>
    /// 停止逐帧跟随并复位时间戳。窗口卸载时必须调用：计时器持有控件引用，留着它就会在窗口关闭后继续唤醒 Dispatcher。
    /// Stops the per-frame follower and resets its timestamp. The unloaded hook must call this: the timer holds a reference to
    /// the control and would otherwise keep waking the dispatcher after the window closes.
    /// </summary>
    private void StopSpectrumFrameTimer()
    {
        _spectrumFrameTimer?.Stop();
        _lastSpectrumFrameTimestamp = 0;
    }

    private void EnsureSpectrumLifetimeHooks()
    {
        if (_spectrumLifetimeHooked)
            return;

        _spectrumLifetimeHooked = true;
        SongInfoSurface.IsVisibleChanged += (_, _) => NotifyAudioPresentationChanged();
        SongInfoSurface.SizeChanged += (_, e) =>
        {
            if (CapsuleVoiceprint.Fits(e.PreviousSize) != CapsuleVoiceprint.Fits(e.NewSize))
                NotifyAudioPresentationChanged();
        };
        Loaded += (_, _) => NotifyAudioPresentationChanged();
        Unloaded += (_, _) =>
        {
            ResetSpectrumPresentation();
            NotifyAudioPresentationChanged();
        };
        TaskbarSpectrum.IsVisibleChanged += (_, _) =>
        {
            if (!TaskbarSpectrum.IsVisible)
                ResetSpectrumPresentation();
            NotifyAudioPresentationChanged();
        };
    }

    internal void ResetSpectrumPresentation()
    {
        StopSpectrumFrameTimer();
        _spectrumSilenceWatch.Reset();
        SetSpectrumDimmed(true, animate: false);
        Array.Clear(_targetSpectrum);
        Array.Clear(_displayedSpectrum);

        if (_appliedSpectrumStyle is not { } style)
            return;

        if (SpectrumPresentationPolicy.NeedsFrameDrivenSmoothing(style))
        {
            DrawSmoothedSpectrum(SettingsManager.Current.SpectrumComponent with { Style = style });
            return;
        }

        double baseline = SpectrumPresentationPolicy.ResolveBarScale(0, 100, _appliedSpectrumContentHeight);
        foreach (var (_, scale) in _spectrumBars)
            SnapSpectrumBar(scale, baseline);
    }

    private void BuildSpectrumBars(int bandCount, SpectrumStyle style, double contentHeight)
    {
        var initialScale = SpectrumPresentationPolicy.MinimumBarHeightDip / Math.Max(1, contentHeight);
        var symmetric = SpectrumPresentationPolicy.IsSymmetric(style);
        var barStyle = (Style)FindResource("TaskbarSpectrumBar");
        var foreground = ResolveSpectrumBrush();
        for (var index = 0; index < bandCount; index++)
        {
            var scale = new ScaleTransform(1, initialScale);
            var bar = new Border
            {
                Style = barStyle,
                Background = foreground,
                Width = SpectrumPresentationPolicy.BarWidthDip,
                Height = contentHeight,
                // 对称柱状图以垂直中点为原点，因此音量升高时同时向上下延伸；贴底柱状图仍从底边向上长。
                // The symmetric style scales about the vertical centre so a louder band grows both up and down, while the
                // bottom-anchored style keeps growing from the bottom edge.
                RenderTransformOrigin = symmetric ? new Point(0.5, 0.5) : new Point(0.5, 1),
                RenderTransform = scale,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(bar, SpectrumPresentationPolicy.ResolveBarLeftDip(index, _appliedSpectrumGap));
            Canvas.SetTop(bar, 0);
            TaskbarSpectrum.Children.Add(bar);
            _spectrumBars.Add((bar, scale));
        }
    }

    private void BuildSpectrumPixelColumns(int bandCount, double contentHeight)
    {
        var pixelStyle = (Style)FindResource("TaskbarSpectrumPixel");
        var foreground = ResolveSpectrumBrush();
        var dotCount = SpectrumPresentationPolicy.ResolvePixelDotCount(contentHeight);
        for (var index = 0; index < bandCount; index++)
        {
            var column = new List<Border>(dotCount);
            for (var dotIndex = 0; dotIndex < dotCount; dotIndex++)
            {
                var dot = new Border
                {
                    Style = pixelStyle,
                    Background = foreground,
                    Width = SpectrumPresentationPolicy.BarWidthDip,
                    Height = SpectrumPresentationPolicy.PixelDotHeightDip,
                    Opacity = UnlitPixelOpacity,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(dot, SpectrumPresentationPolicy.ResolveBarLeftDip(index, _appliedSpectrumGap));
                Canvas.SetTop(dot, SpectrumPresentationPolicy.ResolvePixelDotTopDip(dotIndex, contentHeight));
                TaskbarSpectrum.Children.Add(dot);
                column.Add(dot);
            }

            _spectrumPixelColumns.Add(column);
        }
    }

    /// <summary>
    /// 按跟随后的显示值直接写柱高缩放，替代原先每次采样新建 5 条 <see cref="DoubleAnimation"/> 与 <see cref="CubicEase"/>
    /// 并触发 240 Hz 合成时钟的路径，同时在静音收敛后彻底归零重绘开销。
    /// Writes bar vertical scales directly from smoothed display levels instead of allocating new <see cref="DoubleAnimation"/>
    /// and <see cref="CubicEase"/> clocks on every audio sample.
    /// </summary>
    private void DrawBarSpectrum(SpectrumComponentSettings settings)
    {
        var effectiveHeight = ResolveEffectiveSpectrumHeightDip(settings);
        for (var index = 0; index < _spectrumBars.Count; index++)
        {
            var (_, scale) = _spectrumBars[index];
            var value = index < _appliedSpectrumBandCount ? _displayedSpectrum[index] : 0;
            var targetScale = SpectrumPresentationPolicy.ResolveBarScale(
                value * (float)(1 - .23 * _companionEase),
                settings.SensitivityPercent,
                effectiveHeight);
            if (scale.HasAnimatedProperties)
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            double minDelta = HardwarePerformanceTierPolicy.CurrentTier == HardwarePerformanceTier.Minimal ? 0.025 : 0.012;
            if (Math.Abs(scale.ScaleY - targetScale) >= minDelta)
                scale.ScaleY = targetScale;
        }
    }

    private static void SnapSpectrumBar(ScaleTransform scale, double targetScale)
    {
        if (scale.HasAnimatedProperties)
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        scale.ScaleY = targetScale;
    }

    /// <summary>
    /// 按显示值点亮像素方块。等级来自已经跟随过的显示值，因此方块本身仍是整块开关（像素感保留），
    /// 但等级随时间连续移动，不再每秒跳二十次。
    /// Lights pixel blocks from the displayed levels. The level comes from the followed value, so blocks still switch as whole
    /// units and keep the pixel look, while the level itself moves continuously instead of jumping twenty times a second.
    /// </summary>
    private void DrawPixelSpectrum(SpectrumComponentSettings settings)
    {
        var effectiveHeight = ResolveEffectiveSpectrumHeightDip(settings);
        for (var index = 0; index < _spectrumPixelColumns.Count; index++)
        {
            var value = index < _appliedSpectrumBandCount ? _displayedSpectrum[index] : 0;
            var lit = SpectrumPresentationPolicy.ResolveLitPixelCount(
                value,
                settings.SensitivityPercent,
                effectiveHeight);
            var column = _spectrumPixelColumns[index];
            for (var dotIndex = 0; dotIndex < column.Count; dotIndex++)
            {
                var opacity = dotIndex < lit ? 1 : UnlitPixelOpacity;
                if (Math.Abs(column[dotIndex].Opacity - opacity) > 0.0001)
                    column[dotIndex].Opacity = opacity;
            }
        }
    }

    /// <summary>
    /// 用显示值改写波形轮廓。点是原地改写的：几何对象与点集在样式重建时一次建好，逐帧只写坐标，
    /// 因此每帧没有新的几何分配，也没有重新测量。
    /// Rewrites the waveform outline from the displayed levels. The points are updated in place: the geometry and its point set
    /// are built once when the style is rebuilt, and each frame only writes coordinates, so no geometry is allocated and nothing
    /// is re-measured per frame.
    /// </summary>
    private void DrawWaveformSpectrum(SpectrumComponentSettings settings)
    {
        if (_spectrumWaveform is null || _spectrumWaveformSegment is null)
            return;

        var outline = _spectrumOutline;
        SpectrumPresentationPolicy.FillWaveformOutline(
            _displayedSpectrum.AsSpan(0, _appliedSpectrumBandCount),
            settings.SensitivityPercent,
            ResolveEffectiveSpectrumHeightDip(settings), outline, _appliedSpectrumGap);
        if (outline.Length == 0)
        {
            _spectrumWaveform.Data = null;
            return;
        }

        var points = _spectrumWaveformSegment.Points;
        if (points.Count != outline.Length)
        {
            // 点集长度只由柱数决定；不一致说明设置与视觉树脱节，此时重建几何而不是留下半截波形。
            // The point count depends only on the bar count; a mismatch means the settings and the tree are out of step, so the
            // geometry is rebuilt rather than left as a half-drawn waveform.
            BuildSpectrumWaveformGeometry(outline, settings);
            return;
        }

        for (var index = 0; index < outline.Length; index++)
            points[index] = new Point(outline[index].X, outline[index].Y);
    }

    private void BuildSpectrumWaveformGeometry(ReadOnlySpan<SpectrumPoint> outline, SpectrumComponentSettings settings)
    {
        if (_spectrumWaveform is null || outline.Length == 0)
            return;

        var points = new PointCollection(outline.Length);
        foreach (var point in outline)
            points.Add(new Point(point.X, point.Y));

        var figure = new PathFigure
        {
            StartPoint = points[0],
            IsClosed = true,
            IsFilled = true
        };
        var segment = new PolyLineSegment { Points = points };
        figure.Segments.Add(segment);
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        _spectrumWaveformSegment = segment;
        _spectrumWaveform.Data = geometry;
    }
}
