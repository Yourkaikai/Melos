using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.ViewModels.Pages;
using Spectrum = AFMediaBar.Classes.Services.SpectrumPresentationPolicy;

namespace AFMediaBar.Components;

/// <summary>
/// 用同一段模拟信号对比完整频谱、任务栏胶囊和律动舞台，不连接音频设备。
/// Compares full, capsule and kinetic spectra using the same synthetic signal without opening audio devices.
/// </summary>
public partial class SpectrumSettingsPreview : UserControl
{
    private readonly Plot[] _plots = [new(), new(), new()];
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render);
    private ExtraFeaturesViewModel? _source;
    private ScrollContentPresenter? _viewport;
    private long _startedAt;
    private TimeSpan _lastFrame;
    private bool _enabled;

    public SpectrumSettingsPreview()
    {
        InitializeComponent();
        for (int i = 0; i < _plots.Length; i++)
        {
            Grid.SetColumn(_plots[i], i);
            Plots.Children.Add(_plots[i]);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SystemParameters.StaticPropertyChanged += OnMotionChanged;
        HardwarePerformanceTierPolicy.TierChanged += OnBudgetChanged;
        for (DependencyObject? parent = this; parent != null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not ScrollContentPresenter viewport) continue;
            _viewport = viewport;
            break;
        }
        Observe(DataContext as ExtraFeaturesViewModel);
    }

    private void OnBudgetChanged(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(() => { if (IsLoaded) UpdateAvailability(); });

    private void OnMotionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast) or null or "")) return;
        if (Dispatcher.CheckAccess()) UpdateAvailability();
        else Dispatcher.InvokeAsync(() => { if (IsLoaded) UpdateAvailability(); });
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        SystemParameters.StaticPropertyChanged -= OnMotionChanged;
        HardwarePerformanceTierPolicy.TierChanged -= OnBudgetChanged;
        Observe(null);
        _viewport = null;
    }

    private void OnContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsLoaded) Observe(e.NewValue as ExtraFeaturesViewModel);
    }

    private void Observe(ExtraFeaturesViewModel? source)
    {
        StopDemo();
        if (_source != null) _source.PropertyChanged -= OnParameterChanged;
        _source = source;
        if (_source == null)
        {
            Demo.Visibility = Visibility.Hidden;
            return;
        }
        _source.PropertyChanged += OnParameterChanged;
        UpdatePreview();
        UpdateAvailability();
    }

    private void OnParameterChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName is
            nameof(ExtraFeaturesViewModel.SpectrumVisible) or nameof(ExtraFeaturesViewModel.SpectrumStyle) or
            nameof(ExtraFeaturesViewModel.CustomTaskbarSpectrumSize) or
            nameof(ExtraFeaturesViewModel.SpectrumBarGapDip) or nameof(ExtraFeaturesViewModel.SpectrumBandCount) or nameof(ExtraFeaturesViewModel.SpectrumContentHeightDip) or
            nameof(ExtraFeaturesViewModel.SpectrumRefreshRateHz) or nameof(ExtraFeaturesViewModel.SpectrumSensitivityPercent))
            UpdatePreview();
    }

    private void UpdatePreview()
    {
        if (_source is not { } vm) return;
        var settings = new SpectrumComponentSettings(vm.SpectrumBandCount, vm.SpectrumRefreshRateHz, vm.SpectrumSensitivityPercent)
        {
            Style = vm.SpectrumStyle,
            CustomTaskbarSize = vm.CustomTaskbarSpectrumSize,
            BarGapDip = vm.SpectrumBarGapDip,
            ContentHeightDip = vm.SpectrumContentHeightDip
        }.Normalize();
        var previous = _plots[0].Settings;
        if (previous != settings)
        {
            if (previous.BandCount == 0 || previous.Style != settings.Style)
                StyleName.SetResourceReference(TextBlock.TextProperty, $"Loc.Media.Spectrum.Style.{settings.Style}");
            FullSize.Text = _plots[0].Configure(settings, _lastFrame);
            CapsuleSize.Text = _plots[1].Configure(Compact(settings, kinetic: false), _lastFrame);
            KineticSize.Text = _plots[2].Configure(Compact(settings, kinetic: true), _lastFrame);
        }
        if (previous.BandCount != 0 && _enabled == vm.SpectrumVisible) return;
        _enabled = vm.SpectrumVisible;
        foreach (var plot in _plots) plot.Opacity = _enabled ? 1 : 0.5;
        Caption.SetResourceReference(TextBlock.TextProperty, _enabled ? "Loc.Diagram.Spectrum.Caption" : "Loc.Diagram.Spectrum.Off");
        UpdateAvailability();
    }

    private static SpectrumComponentSettings Compact(SpectrumComponentSettings full, bool kinetic) => full with
    {
        BandCount = Spectrum.ResolveTaskbarBandCount(full.BandCount, kinetic, full.CustomTaskbarSize),
        ContentHeightDip = Spectrum.ResolveTaskbarHeightDip(full, kinetic)
    };

    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateAvailability();
    private void OnAvailabilityChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateAvailability();

    private void UpdateAvailability()
    {
        if (_source == null) return;
        bool canAnimate = _enabled && MotionPolicy.ResolveCurrent().UseContinuousMotion;
        Demo.Visibility = canAnimate ? Visibility.Visible : Visibility.Hidden;
        if (!canAnimate || !IsVisible || !Demo.IsEnabled) StopDemo();
    }

    private bool InViewport() => _viewport == null ||
        _viewport.IsAncestorOf(Plots) && Plots.TransformToAncestor(_viewport).TransformBounds(new Rect(Plots.RenderSize))
            .IntersectsWith(new Rect(_viewport.RenderSize));

    private void ToggleDemo(object sender, RoutedEventArgs e)
    {
        if (_timer.IsEnabled)
        {
            StopDemo();
            return;
        }
        if (!IsLoaded || !Demo.IsEnabled || !Demo.IsVisible || !_enabled || !InViewport() ||
            !MotionPolicy.ResolveCurrent().UseContinuousMotion) return;
        _startedAt = Stopwatch.GetTimestamp();
        _lastFrame = TimeSpan.Zero;
        _timer.Interval = TaskBarMediaControl.ResolveSpectrumFrameInterval(HardwarePerformanceTierPolicy.CurrentTier);
        _timer.Tick += OnFrame;
        _timer.Start();
        Demo.SetResourceReference(ContentProperty, "Loc.Diagram.Spectrum.Stop");
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var elapsed = Stopwatch.GetElapsedTime(_startedAt);
        var motion = MotionPolicy.ResolveCurrent();
        if (elapsed.TotalSeconds >= 4 || !motion.UseContinuousMotion || !InViewport())
        {
            StopDemo();
            if (!motion.UseContinuousMotion) UpdateAvailability();
            return;
        }
        foreach (var plot in _plots)
            plot.Advance(elapsed, elapsed - _lastFrame, motion.FastDuration);
        _lastFrame = elapsed;
    }

    private void StopDemo()
    {
        if (!_timer.IsEnabled) return;
        _timer.Stop();
        _timer.Tick -= OnFrame;
        _lastFrame = TimeSpan.Zero;
        Demo.SetResourceReference(ContentProperty, "Loc.Diagram.Spectrum.Play");
        foreach (var plot in _plots) plot.Advance(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero);
    }

    // Each plot spans the whole frequency range, as the player does when switching between 4, 5 and 9–24 bands.
    internal sealed class Plot : FrameworkElement
    {
        private readonly float[] _levels = new float[SpectrumComponentSettings.MaximumBandCount];
        private readonly float[] _targets = new float[SpectrumComponentSettings.MaximumBandCount];
        private readonly StreamGeometry _wave = new();
        private SpectrumPoint[] _outline = [];
        private int _sample = -1;
        internal SpectrumComponentSettings Settings { get; private set; }

        internal string Configure(SpectrumComponentSettings settings, TimeSpan elapsed)
        {
            if (settings != Settings)
            {
                if (settings.Style == SpectrumStyle.Waveform &&
                    (Settings.Style != settings.Style || Settings.BandCount != settings.BandCount))
                    _outline = Spectrum.CreateWaveformOutline(_levels.AsSpan(0, settings.BandCount),
                        settings.SensitivityPercent, settings.ContentHeightDip, settings.BarGapDip);
                Settings = settings;
                Advance(elapsed, TimeSpan.Zero, TimeSpan.Zero);
            }
            return $"{settings.BandCount} × {settings.ContentHeightDip:0}";
        }

        internal void Advance(TimeSpan elapsed, TimeSpan step, TimeSpan duration)
        {
            int sample = (int)(elapsed.TotalSeconds * Settings.RefreshRateHz);
            if (sample != _sample || step == TimeSpan.Zero)
            {
                _sample = sample;
                double time = sample / (double)Settings.RefreshRateHz;
                for (int i = 0; i < Settings.BandCount; i++)
                    _targets[i] = Sample((i + 0.5) / Settings.BandCount, time);
            }
            bool changed = step == TimeSpan.Zero;
            for (int i = 0; i < Settings.BandCount; i++)
            {
                float next = Spectrum.AdvanceDisplayedLevel(_levels[i], _targets[i], step, duration);
                if (_levels[i] == next) continue;
                _levels[i] = next;
                changed = true;
            }
            if (changed) InvalidateVisual();
        }

        private static float Sample(double position, double time)
        {
            // A bass pulse and two moving harmonics repeat after four seconds.
            static double Peak(double offset) => Math.Exp(-115 * offset * offset);
            double phase = time * Math.Tau;
            return (float)(0.05 + (0.61 + 0.24 * Math.Cos(2 * phase)) * Peak(position - 0.17)
                + 0.59 * Peak(position - 0.46 - 0.11 * Math.Sin(phase))
                + (0.33 + 0.15 * Math.Sin(1.5 * phase)) * Peak(position - 0.77 - 0.08 * Math.Sin(0.75 * phase)));
        }

        protected override void OnRender(DrawingContext dc)
        {
            int count = Settings.BandCount;
            if (count == 0) return;
            var ink = TextElement.GetForeground(this);
            double height = Settings.ContentHeightDip;
            double scale = Math.Min(1.75, ActualHeight / SpectrumComponentSettings.MaximumContentHeightDip);
            scale = Math.Min(scale, ActualWidth / Spectrum.CalculateContentWidthDip(count, Settings.BarGapDip));
            double left = (ActualWidth - Spectrum.CalculateContentWidthDip(count, Settings.BarGapDip) * scale) / 2;
            double top = (ActualHeight - height * scale) / 2;
            int gain = Settings.SensitivityPercent;
            if (Settings.Style == SpectrumStyle.Waveform)
            {
                Spectrum.FillWaveformOutline(_levels.AsSpan(0, count), gain, height, _outline, Settings.BarGapDip);
                Point At(SpectrumPoint p) => new(left + p.X * scale, top + p.Y * scale);
                using (var path = _wave.Open())
                {
                    path.BeginFigure(At(_outline[0]), isFilled: true, isClosed: true);
                    for (int i = 1; i < _outline.Length; i++) path.LineTo(At(_outline[i]), true, false);
                }
                dc.DrawGeometry(ink, null, _wave);
                return;
            }

            double width = Spectrum.BarWidthDip * scale;
            for (int i = 0; i < count; i++)
            {
                double x = left + Spectrum.ResolveBarLeftDip(i, Settings.BarGapDip) * scale;
                if (Settings.Style == SpectrumStyle.PixelBars)
                {
                    int lit = Spectrum.ResolveLitPixelCount(_levels[i], gain, height);
                    int dots = Spectrum.ResolvePixelDotCount(height);
                    for (int dot = 0; dot < dots; dot++)
                    {
                        if (dot == lit) dc.PushOpacity(0.16);
                        double y = top + Spectrum.ResolvePixelDotTopDip(dot, height) * scale;
                        dc.DrawRoundedRectangle(ink, null, new Rect(x, y, width, Spectrum.PixelDotHeightDip * scale),
                            scale / 2, scale / 2);
                    }
                    if (lit < dots) dc.Pop();
                    continue;
                }

                double ratio = Spectrum.ResolveBarScale(_levels[i], gain, height);
                double offset = height * (1 - ratio) * (Spectrum.IsSymmetric(Settings.Style) ? 0.5 : 1);
                dc.DrawRoundedRectangle(ink, null, new Rect(x, top + offset * scale, width, height * ratio * scale),
                    scale, scale * ratio);
            }
        }
    }
}
