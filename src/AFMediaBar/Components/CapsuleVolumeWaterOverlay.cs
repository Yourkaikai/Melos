using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Components;

/// <summary>
/// 水位、弯月面与水底折光共用同一组波面采样。
/// Renders the volume gauge and its reflections from a shared water surface.
/// </summary>
public sealed partial class CapsuleVolumeWaterOverlay : FrameworkElement
{
    private CornerRadius? _corners;
    private Geometry? _outline;
    internal Geometry? WaterClip => _outline ?? _cachedShellClip;

    // Share the live shell so even a change of docked side at constant size follows the bar.
    internal void SetOutline(CornerRadius? corners, Geometry shell)
    {
        if (_corners == corners && (_outline is null || ReferenceEquals(_outline, shell))) return;
        _corners = corners;
        _outline = corners.HasValue ? shell : null;
        if (IsWaterActive) InvalidateVisual();
    }

    internal double HostCornerRadius { get; set; } = double.PositiveInfinity;
    private const double ShellInset = 0.5;
    private const int SurfaceSamples = 96;
    private const int MaxCachedFormattedTexts = 64;

    private static readonly LinearGradientBrush StaticHorizontalWhiteFadeMask = CreateHorizontalTaperedBrush(Colors.White, 1.0);
    private static readonly LinearGradientBrush StaticDarkCavityShade = CreateStaticCavityShade(isDarkSurface: true);
    private static readonly LinearGradientBrush StaticLightCavityShade = CreateStaticCavityShade(isDarkSurface: false);
    private static readonly GradientStopCollection StaticMirrorFadeStops = CreateStaticMirrorFadeStops();
    private static readonly GradientStopCollection StaticApertureMaskStops = CreateStaticApertureMaskStops();

    private readonly CapsuleWaterPhysics _physics = new();
    private readonly System.Windows.Threading.DispatcherTimer _staticHold = new()
        { Interval = TimeSpan.FromSeconds(CapsuleWaterPhysics.DefaultHoldSeconds) };
    private CapsuleWaterPalette _palette = CapsuleWaterPalettePolicy.Resolve(null, isDarkSurface: true);
    private FontFamily _readoutFont = new("Inter, Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
    private Typeface? _cachedRegularTypeface;
    private Typeface? _cachedLightTypeface;
    private readonly Dictionary<(string Text, int SizeCentipx, bool IsLight, Brush Brush, int DpiMilli), FormattedText> _formattedTextCache = new();
    private bool _paletteResourcesValid;
    private LinearGradientBrush? _cachedChamberBrush;
    private LinearGradientBrush? _cachedEtchedNumBrush;
    private LinearGradientBrush? _cachedEtchedPctBrush;
    private LinearGradientBrush? _cachedWaterNumBrush;
    private LinearGradientBrush? _cachedWaterPctBrush;
    private LinearGradientBrush? _cachedVerticalAirPctBrush;
    private LinearGradientBrush? _cachedVerticalWaterBrush;
    private LinearGradientBrush? _cachedVerticalWaterPctBrush;
    private SolidColorBrush? _cachedEtchShadowBrush;
    private SolidColorBrush? _cachedReflNumBrush;
    private SolidColorBrush? _cachedReflPctBrush;
    private SolidColorBrush? _cachedConeFillAir;
    private SolidColorBrush? _cachedConeFillWater;
    private Pen? _cachedSpeakerOutlinePenEtched;
    private Pen? _cachedSpeakerOutlinePenWater;
    private Pen? _cachedSpeakerOutlinePenRefl;
    private Pen? _cachedDryHairlinePen;
    private GradientStopCollection? _cachedTransmittedWaterStops;
    private GradientStopCollection? _cachedReadoutHaloStops;
    private Rect _cachedShellRect;
    private double _cachedShellRadius = double.NaN;
    private RectangleGeometry? _cachedShellClip;
    private StreamGeometry? _cachedLeftCapArc;
    private StreamGeometry? _cachedRightCapArc;
    private Point _cachedSpeakerBodyCenter = new(double.NaN, double.NaN);
    private StreamGeometry? _cachedSpeakerBodyGeo;
    private bool _renderingSubscribed;
    private long _lastFrameTicks;
    private double _lastNotifiedReveal = -1;
    private CapsuleWaterStageState _lastNotifiedStage = new(1.0, 0.0, 0.0, 0.0, -1.0, false, 0);

    /// <summary>显现进度变化回调（0 = 完全收起，1 = 整根胶囊变身晶透水态）。 / Raised when reveal progress changes (0..1) so the host fades media content smoothly.</summary>
    public event Action<double>? RevealChanged;

    /// <summary>四通道分阶段编排状态变化回调（精确联动原媒体舞台、壳壁光晕与水态层次）。 / Raised when the four-channel transition stage changes.</summary>
    public event Action<CapsuleWaterStageState>? StageChanged;

    /// <summary>提供与宿主胶囊外框一致的水平/垂直羽化遮罩，防止外围光晕在紧凑任务栏边界被硬裁。 / Supplies host-bounded exterior paint fades so the crystal halo never clips against compact taskbar edges.</summary>
    internal Func<(Brush? Horizontal, Brush? Vertical)>? PaintFadeProvider { get; set; }

    /// <summary>当前流体物理内核（供离线 QA 与单元测试驱动确定性帧）。 / Underlying fluid physics state for deterministic QA and tests.</summary>
    internal CapsuleWaterPhysics Physics => _physics;

    /// <summary>当前生效的无色光学水色板。 / Currently active colorless optical water palette.</summary>
    public CapsuleWaterPalette Palette => _palette;

    /// <summary>显现进度（0..1）。 / Current reveal factor (0..1).</summary>
    public double Reveal => _physics.Reveal;

    /// <summary>水态效果当前是否活跃或处于退场过渡中。 / Whether the liquid animation is currently active or animating out.</summary>
    public bool IsWaterActive => _physics.IsActive;

    static CapsuleVolumeWaterOverlay()
    {
        IsHitTestVisibleProperty.OverrideMetadata(typeof(CapsuleVolumeWaterOverlay), new FrameworkPropertyMetadata(false));
        FocusableProperty.OverrideMetadata(typeof(CapsuleVolumeWaterOverlay), new FrameworkPropertyMetadata(false));
    }

    /// <summary>创建全胶囊极致晶莹无色纯净水覆盖层。 / Initializes the high-craft 3D crystal-glass pure-water capsule overlay.</summary>
    private static T Frozen<T>(T value) where T : Freezable
    {
        value.Freeze();
        return value;
    }

    public CapsuleVolumeWaterOverlay()
    {
        Visibility = Visibility.Collapsed;
        _staticHold.Tick += (_, _) => Dismiss(immediate: true);
        Unloaded += (_, _) => StopRendering(dismiss: true);
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
                StopRendering(dismiss: true);
            else if (_physics.IsActive)
                EnsureRendering();
        };
    }

    protected override Geometry? GetLayoutClip(Size layoutSlotSize) =>
        ClipToBounds ? base.GetLayoutClip(layoutSlotSize) : null;

    /// <summary>更新无色光学水色板与读数字体。 / Updates the optical water palette and readout font family.</summary>
    public void SetPalette(CapsuleWaterPalette palette, FontFamily? readoutFont = null)
    {
        bool fontChanged = readoutFont is not null && !Equals(_readoutFont, readoutFont);
        bool paletteChanged = !_palette.Equals(palette);
        _palette = palette;
        if (readoutFont is not null)
            _readoutFont = readoutFont;
        if (paletteChanged || fontChanged)
        {
            _paletteResourcesValid = false;
            if (fontChanged)
            {
                _cachedRegularTypeface = null;
                _cachedLightTypeface = null;
            }
            _formattedTextCache.Clear();
        }
        if (_physics.IsActive)
            InvalidateVisual();
    }

    /// <summary>触发或续期全胶囊自下而上注水音量动画。 / Triggers or refreshes the bottom-to-top liquid volume animation.</summary>
    public void ShowVolume(int volumePercent, int deltaSteps, int? previousPercent = null, bool reducedMotion = false)
    {
        if (reducedMotion || _staticHold.IsEnabled) StopRendering(dismiss: false);
        _physics.TriggerVolume(volumePercent, deltaSteps, previousPercent, reducedMotion);
        if (reducedMotion && IsLoaded) _staticHold.Start();
        Visibility = Visibility.Visible;
        NotifyRevealIfChanged();
        InvalidateVisual();
        EnsureRendering();
    }

    /// <summary>同步异步音频确认后的精确音量百分比。 / Synchronizes the exact confirmed volume percent after audio I/O completes.</summary>
    public void SyncConfirmedVolume(int volumePercent)
    {
        if (!_physics.IsActive)
            return;

        _physics.SyncConfirmedVolume(volumePercent);
        InvalidateVisual();
    }

    /// <summary>优雅收起或立即清理水流覆盖层。 / Dismisses the water animation gracefully or immediately.</summary>
    public void Dismiss(bool immediate = false)
    {
        immediate |= _staticHold.IsEnabled;
        _physics.Dismiss(immediate);
        if (immediate)
        {
            StopRendering(dismiss: false);
            Visibility = Visibility.Collapsed;
            NotifyRevealIfChanged();
            InvalidateVisual();
        }
        else if (_physics.IsActive)
        {
            EnsureRendering();
        }
    }

    /// <summary>供离线渲染 QA 或单测确定性步进一帧物理状态。 / Deterministically advances the fluid physics for offline QA and tests.</summary>
    internal void StepForPreview(double elapsedSeconds)
    {
        StopRendering(dismiss: false);
        bool stillActive = _physics.Advance(elapsedSeconds);
        if (!stillActive)
        {
            StopRendering(dismiss: false);
            Visibility = Visibility.Collapsed;
        }
        else
        {
            Visibility = Visibility.Visible;
        }
        NotifyRevealIfChanged();
        InvalidateVisual();
    }

    private void EnsureRendering()
    {
        if (_staticHold.IsEnabled || _renderingSubscribed || !IsLoaded || !IsVisible)
            return;

        _lastFrameTicks = 0;
        _renderingSubscribed = true;
        CompositionTarget.Rendering += OnRenderFrame;
    }

    private void StopRendering(bool dismiss)
    {
        _staticHold.Stop();
        if (_renderingSubscribed)
        {
            CompositionTarget.Rendering -= OnRenderFrame;
            _renderingSubscribed = false;
        }
        _lastFrameTicks = 0;

        if (dismiss)
        {
            _physics.Dismiss(immediate: true);
            Visibility = Visibility.Collapsed;
            NotifyRevealIfChanged();
        }
    }

    private void OnRenderFrame(object? sender, EventArgs e)
    {
        if (!IsLoaded || !IsVisible)
        {
            StopRendering(dismiss: false);
            return;
        }

        long now = Stopwatch.GetTimestamp();
        int capHz = Math.Clamp(HardwarePerformanceTierPolicy.CurrentBudget.MaxAnimationFrameRateHz, 30, 60);
        double minFrameMs = (1000.0 / capHz) - 0.8;
        if (_lastFrameTicks != 0 &&
            Stopwatch.GetElapsedTime(_lastFrameTicks, now).TotalMilliseconds < minFrameMs)
        {
            return;
        }

        double dt = _lastFrameTicks == 0
            ? 1.0 / capHz
            : Stopwatch.GetElapsedTime(_lastFrameTicks, now).TotalSeconds;
        _lastFrameTicks = now;

        bool stillActive = _physics.Advance(dt);
        NotifyRevealIfChanged();
        if (!stillActive)
        {
            StopRendering(dismiss: false);
            Visibility = Visibility.Collapsed;
            InvalidateVisual();
            return;
        }

        InvalidateVisual();
    }

    private void NotifyRevealIfChanged()
    {
        var stage = _physics.Stage;
        if (Math.Abs(stage.MediaPresence - _lastNotifiedStage.MediaPresence) > 0.0005 ||
            Math.Abs(stage.ShellPresence - _lastNotifiedStage.ShellPresence) > 0.0005 ||
            Math.Abs(stage.WaterPresence - _lastNotifiedStage.WaterPresence) > 0.0005 ||
            Math.Abs(stage.UiPresence - _lastNotifiedStage.UiPresence) > 0.0005 ||
            stage.IsEntering != _lastNotifiedStage.IsEntering ||
            stage.LastDirection != _lastNotifiedStage.LastDirection)
        {
            _lastNotifiedStage = stage;
            StageChanged?.Invoke(stage);
        }

        double current = stage.OverallReveal;
        if (Math.Abs(current - _lastNotifiedReveal) > 0.0005)
        {
            _lastNotifiedReveal = current;
            RevealChanged?.Invoke(current);
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double width = ActualWidth;
        double height = ActualHeight;
        var stage = _physics.Stage;
        if (width <= 6 || height <= 6 || stage.OverallReveal <= 0.001)
            return;

        double shellAlpha = EaseOutCubic(stage.ShellPresence);
        double waterAlpha = EaseInOutCubic(stage.WaterPresence);
        double uiAlpha = EaseOutCubic(stage.UiPresence);
        double innerW = Math.Max(1.0, width - 2.0 * ShellInset);
        double innerH = Math.Max(1.0, height - 2.0 * ShellInset);
        // 与竖向任务栏胶囊几何同步：窄纯封面/正方形与横向胶囊保持半圆端帽，宽竖向长胶囊使用柔和圆角以消除水囊角部裁切差。
        // Match vertical capsule geometry: compact square/circular totems and horizontal pills keep full end-cap radii, while tall vertical capsules use the same soft rounded radius so water corners never clip.
        double radius = Math.Min(Math.Max(0, HostCornerRadius - ShellInset), Math.Min(innerW, innerH) * 0.5);
        var shellRect = new Rect(ShellInset, ShellInset, innerW, innerH);
        EnsurePaletteResources();
        if (_outline is null)
            EnsureShellGeometryCache(shellRect, radius);
        else if (_corners is { } c)
            radius = Math.Max(0, Math.Max(Math.Max(c.TopLeft, c.TopRight), Math.Max(c.BottomLeft, c.BottomRight)) - ShellInset);

        double fill = Math.Clamp(_physics.DisplayFill, 0.0, 1.0);

        // Whisper-clean exterior glass halo anchored softly along the submerged lower rim, phased with shell crystallization.
        if (SystemParameters.HighContrast)
        {
            dc.PushOpacity(shellAlpha);
            dc.DrawGeometry(SystemColors.WindowBrush, new Pen(SystemColors.WindowTextBrush, 1.5), WaterClip);
            var readout = CreateReadoutText(_physics.VolumePercent.ToString(CultureInfo.CurrentCulture) + "%",
                Math.Clamp(Math.Min(innerH * .55, innerW * .35), 9, 19), FontWeights.Medium,
                SystemColors.WindowTextBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(readout, new Point((width - readout.Width) / 2, (height - readout.Height) / 2));
            dc.Pop();
            return;
        }
        if (_palette.OuterWaterHalo.A > 0 && shellAlpha > 0.005)
        {
            dc.PushOpacity(shellAlpha);
            var (horizontalFade, verticalFade) = PaintFadeProvider?.Invoke() ?? (null, null);
            if (horizontalFade is not null) dc.PushOpacityMask(horizontalFade);
            if (verticalFade is not null) dc.PushOpacityMask(verticalFade);
            DrawOuterGlassHalo(dc, shellRect, radius, fill);
            if (verticalFade is not null) dc.Pop();
            if (horizontalFade is not null) dc.Pop();
            dc.Pop();
        }

        dc.PushClip(WaterClip!);
        RenderCrystalGlassWaterCapsule(dc, shellRect, radius, fill, stage, shellAlpha, waterAlpha, uiAlpha);
        dc.Pop(); // shellClip
    }

    private void DrawOuterGlassHalo(DrawingContext dc, Rect shellRect, double radius, double fill)
    {
        double waterPresence = 0.24 + 0.76 * fill;
        double boost = (0.76 + 0.24 * Math.Min(1.0, _physics.SloshEnergy + _physics.FullBoundaryPulse)) * waterPresence;
        double waterTopRatio = 1.0 - fill;

        var haloBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0.0),
            EndPoint = new Point(0.5, 1.0)
        };
        haloBrush.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.OuterWaterHalo, boost * 0.24), 0.0));
        haloBrush.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.OuterWaterHalo, boost * 0.14), Math.Max(0.05, waterTopRatio - 0.12)));
        haloBrush.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.OuterWaterHalo, boost * 0.80), Math.Min(0.95, waterTopRatio + 0.12)));
        haloBrush.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.OuterWaterHalo, boost), 1.0));
        haloBrush.Freeze();

        ReadOnlySpan<(double Expand, double Thickness, double Alpha)> rings =
        [
            (2.3, 3.0, 0.14),
            (1.4, 1.9, 0.25),
            (0.7, 1.2, 0.38),
            (0.2, 0.75, 0.52)
        ];

        for (int i = 0; i < rings.Length; i++)
        {
            var (expand, thickness, alpha) = rings[i];
            var ringRect = new Rect(
                shellRect.Left - expand,
                shellRect.Top - expand,
                shellRect.Width + 2.0 * expand,
                shellRect.Height + 2.0 * expand);
            var ringBrush = haloBrush.Clone();
            ringBrush.Opacity = alpha;
            ringBrush.Freeze();
            var pen = new Pen(ringBrush, _outline is null ? thickness : thickness + 2 * expand) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            if (_outline is not null) dc.DrawGeometry(null, pen, _outline);
            else dc.DrawRoundedRectangle(null, pen, ringRect, radius + expand, radius + expand);
        }
    }

    private void RenderCrystalGlassWaterCapsule(
        DrawingContext dc,
        Rect rect,
        double radius,
        double fill,
        CapsuleWaterStageState stage,
        double shellAlpha,
        double waterAlpha,
        double uiAlpha)
    {
        double w = rect.Width;
        double h = rect.Height;
        double x0 = rect.Left;
        double yBottom = rect.Bottom;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        bool verticalHost = h > w || w < 96;

        // 1. Deep, ultra-clean blown-glass interior cavity — uses smooth S-curve so chamber never lingers dark over returning media!
        double chamberAlpha = SmoothStep(stage.ShellPresence);
        if (chamberAlpha > 0.005)
        {
            if (chamberAlpha < 0.999)
                dc.PushOpacity(chamberAlpha);

            dc.DrawRectangle(_cachedChamberBrush, null, rect);
            dc.DrawRectangle(_palette.IsDarkSurface ? StaticDarkCavityShade : StaticLightCavityShade, null, rect);

            if (chamberAlpha < 0.999)
                dc.Pop();
        }

        // 2 & 3. Bottom-to-top 3D perspective crystal-clear pure water with organic wake-up / dissolve breathing.
        // Gentle optical vertical lift during enter (waking from below) and soft settling breath during exit (never draining).
        double waterOffsetY = waterAlpha < 0.999
            ? (stage.IsEntering ? (1.0 - EaseOutCubic(stage.WaterPresence)) * 2.6 : (1.0 - SmoothStep(stage.WaterPresence)) * 1.6)
            : 0.0;
        double surfaceBaseY = yBottom - fill * h + waterOffsetY;
        Point[]? frontPts = null;
        StreamGeometry? frontWaterGeometry = null;
        if (waterAlpha > 0.005)
        {
            if (waterAlpha < 0.999)
                dc.PushOpacity(waterAlpha);

            if (fill > 0.0001)
            {
                double exposure = ComputeWaveEnvelope(fill);
                SampleWaterSurface(rect, surfaceBaseY, exposure, radius);
                frontPts = _front;
                frontWaterGeometry = BuildWaterAreaGeometry(rect, _front);
                DrawRecedingFilm(dc, rect, fill);
                DrawShallowWallReflection(dc, rect, fill);
                dc.PushClip(BuildWaterAreaGeometry(rect, _rear));
                DrawTransmittedWater(dc, rect, radius, surfaceBaseY, fill, exposure);

                if (!verticalHost && fill >= 0.10 && fill <= 0.50 && uiAlpha > 0.05)
                {
                    dc.PushOpacity(uiAlpha);
                    DrawWaterlineReadoutReflection(dc, rect, _front, fill, dpi);
                    dc.Pop();
                }
                dc.Pop();

                if (exposure > 0.001)
                    DrawWaterSurface(dc, rect, SmoothStep(Math.Min(fill, 1.0 - fill) / 0.065));
            }
            else if (_physics.EmptyBoundaryPulse > 0.01)
            {
                DrawCapRefraction(dc, new Point(x0 + w * 0.5, yBottom - 1.5), w * 0.34, 4.2,
                    ScaleAlpha(_palette.CausticFloorBounce, 0.55 * _physics.EmptyBoundaryPulse));
            }

            if (waterAlpha < 0.999)
                dc.Pop();
        }

        // 4. 3D Blown-Glass Vessel Optics: dual-layer studio softbox top reflection, curved end-cap glass arcs,
        //    and double glass keyline — phased smoothly with ShellPresence so the silhouette never flickers.
        if (shellAlpha > 0.005)
        {
            if (shellAlpha < 0.999)
                dc.PushOpacity(shellAlpha);
            DrawBlownGlassVesselOptics(dc, rect, radius, fill * waterAlpha);
            if (shellAlpha < 0.999)
                dc.Pop();
        }

        // 5. Glass-etched precision volume UI — strictly emerges AFTER media clears and dissolves BEFORE media returns!
        if (uiAlpha > 0.005)
        {
            double uiGlideY = uiAlpha < 0.999
                ? (stage.IsEntering
                    ? (1.0 - uiAlpha) * (stage.LastDirection >= 0 ? 2.6 : -2.6)
                    : -(1.0 - uiAlpha) * 1.8)
                : 0.0;

            if (uiAlpha < 0.999)
                dc.PushOpacity(uiAlpha);
            if (Math.Abs(uiGlideY) > 0.01)
                dc.PushTransform(Frozen(new TranslateTransform(0.0, uiGlideY)));

            if (verticalHost)
                DrawVerticalReadout(dc, rect, frontWaterGeometry, dpi);
            else
                DrawIntegratedGlassReadout(dc, rect, frontWaterGeometry, frontPts, fill * waterAlpha, dpi);

            if (Math.Abs(uiGlideY) > 0.01)
                dc.Pop();
            if (uiAlpha < 0.999)
                dc.Pop();
        }
    }

    private void DrawWaterlineReadoutReflection(
        DrawingContext dc,
        Rect rect,
        Point[] frontPoints,
        double fill,
        double dpi)
    {
        // Reflect while the water surface sits physically beneath the numerals (10%..50%),
        // fading smoothly to zero before water covers the strokes so numerals never show ghosting.
        double window = Math.Sin(Math.Clamp((fill - 0.10) / 0.40, 0.0, 1.0) * Math.PI);
        double energyBoost = 0.88 + 0.12 * Math.Min(1.0, _physics.SloshEnergy + _physics.ChangePulse * 0.35);
        double reflOpacity = (_palette.IsDarkSurface ? 0.28 : 0.24) * window * energyBoost;
        if (reflOpacity <= 0.015)
            return;

        double h = rect.Height;
        double cy = rect.Top + h * 0.5;
        double leftPad = Math.Clamp(h * 0.58, 21.0, 29.0);
        Point speakerCenter = new(rect.Left + leftPad, cy);
        double dividerX = Math.Round(speakerCenter.X + 16.5) + 0.5;
        double textLeft = dividerX + 10.5;

        // Sample the local water surface Y and slope right below the readout digits as the optical mirror plane.
        double sampleU = Math.Clamp((textLeft + 14.0 - rect.Left) / rect.Width, 0.05, 0.95);
        int sampleIdx = Math.Clamp((int)Math.Round(sampleU * SurfaceSamples), 0, SurfaceSamples);
        double mirrorY = frontPoints[sampleIdx].Y + 0.8;
        double localSlope = _slope[sampleIdx];

        int volume = _physics.VolumePercent;
        int prevVolume = _physics.PreviousVolumePercent;
        double digitRoll = _physics.DigitRollProgress;
        int digitRollDir = _physics.DigitRollDirection;
        bool rolling = digitRoll < 0.999 && prevVolume != volume;
        double rollT = rolling ? EaseOutCubic(digitRoll) : 1.0;

        string currNumStr = volume.ToString(CultureInfo.InvariantCulture);
        string prevNumStr = prevVolume.ToString(CultureInfo.InvariantCulture);
        double numSize = Math.Clamp(h * 0.375, 13.8, 16.6);
        double pctSize = numSize * 0.78;

        Color reflColor = _palette.IsDarkSurface ? _palette.MeniscusHighlight : _palette.ChamberInk;
        var numBrush = _cachedReflNumBrush!;
        var pctBrush = _cachedReflPctBrush!;

        var numMeasure = CreateReadoutText(currNumStr, numSize, FontWeights.Regular, numBrush, dpi);
        var pctRefl = CreateReadoutText("%", pctSize, FontWeights.Light, pctBrush, dpi);
        double numTop = cy - numMeasure.Height * 0.5 - 0.35 + _physics.VisualKineticLift;
        double pctTop = numTop + (numMeasure.Baseline - pctRefl.Baseline);

        double visualNumWidth = numMeasure.Width;
        if (rolling && prevNumStr.Length != currNumStr.Length)
        {
            var prevMeasure = CreateReadoutText(prevNumStr, numSize, FontWeights.Regular, numBrush, dpi);
            visualNumWidth = prevMeasure.Width + (numMeasure.Width - prevMeasure.Width) * rollT;
        }

        // Dynamic wave-coupled horizontal drift, subtle ripple shear, and vertical breathing with water slope.
        double waveWobbleX = Math.Clamp(localSlope * 13.5, -2.2, 2.2);
        double waveSkewX = Math.Clamp(localSlope * 16.0, -6.5, 6.5);
        double waveScaleY = -0.70 - 0.08 * Math.Clamp(localSlope, -0.5, 0.5);

        var mirrorTransform = new TransformGroup();
        mirrorTransform.Children.Add(new ScaleTransform(1.0, waveScaleY, textLeft, mirrorY));
        mirrorTransform.Children.Add(new SkewTransform(waveSkewX, 0.0, textLeft, mirrorY));
        mirrorTransform.Children.Add(new TranslateTransform(waveWobbleX, 0.9));
        mirrorTransform.Freeze();

        var fadeMask = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(0, mirrorY),
            EndPoint = new Point(0, Math.Min(rect.Bottom, mirrorY + 17.5)),
            GradientStops = StaticMirrorFadeStops
        };
        fadeMask.Freeze();

        dc.PushOpacity(reflOpacity);
        dc.PushOpacityMask(fadeMask);
        dc.PushTransform(mirrorTransform);

        // Subtle mirrored speaker silhouette ties the whole left optical cluster to the water surface.
        dc.PushOpacity(0.58);
        DrawHorologicalSpeakerGlyph(dc, speakerCenter, numBrush, ScaleAlpha(reflColor, 0.72), isSubmerged: false, _cachedSpeakerOutlinePenRefl);
        dc.Pop();

        DrawRollingReadoutNumerals(
            dc,
            prevNumStr,
            currNumStr,
            numSize,
            numBrush,
            textLeft,
            numTop,
            numMeasure.Height,
            rolling,
            rollT,
            digitRollDir,
            dpi);
        dc.DrawText(pctRefl, new Point(textLeft + visualNumWidth + 0.35, pctTop));
        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    private void DrawBlownGlassVesselOptics(
        DrawingContext dc,
        Rect rect,
        double radius,
        double fill)
    {
        double x0 = rect.Left;
        double y0 = rect.Top;
        double w = rect.Width;
        double h = rect.Height;
        double yBottom = rect.Bottom;
        var hFadeMask = StaticHorizontalWhiteFadeMask;

        // 1. DUAL-LAYER STUDIO SOFTBOX TOP REFLECTION:
        //    (a) Soft cylindrical overhead dome reflection with index-matching softening near 100% water contact.
        double topContactDamp = fill > 0.86 ? 1.0 - (fill - 0.86) / 0.14 * 0.22 : 1.0;
        double topSheenH = Math.Clamp(h * 0.22, 6.2, 10.5);
        double topInset = Math.Max(radius * 0.26, 5.5);
        var topRect = new Rect(x0 + topInset, y0 + 0.8, Math.Max(8.0, w - topInset * 2.0), topSheenH);

        var topSoftbox = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0.0),
            EndPoint = new Point(0.5, 1.0)
        };
        double topStrength = (_palette.IsDarkSurface ? 0.47 : 0.70) * topContactDamp;
        topSoftbox.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.GlassTopSheen, topStrength * 0.92), 0.0));
        topSoftbox.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.GlassTopSheen, topStrength * 0.44), 0.34));
        topSoftbox.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.GlassTopSheen, topStrength * 0.12), 0.68));
        topSoftbox.GradientStops.Add(new GradientStop(Colors.Transparent, 1.0));
        topSoftbox.Freeze();

        dc.PushOpacityMask(hFadeMask);
        dc.DrawRoundedRectangle(topSoftbox, null, topRect, topSheenH * 0.5, topSheenH * 0.5);

        //    (b) Razor-sharp outer top glass specular hairline right along the top crown.
        var crownLinePen = new Pen(new SolidColorBrush(ScaleAlpha(_palette.MeniscusHighlight, (_palette.IsDarkSurface ? 0.54 : 0.78) * topContactDamp)), 0.85)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        crownLinePen.Freeze();
        dc.DrawLine(crownLinePen, new Point(x0 + radius * 0.85, y0 + 0.65), new Point(rect.Right - radius * 0.85, y0 + 0.65));


        // 2. REFINED BOTTOM THICK-GLASS RIM (crisp focused crystal refraction lip instead of a flat white stripe).
        double botRimH = Math.Clamp(h * 0.13, 3.6, 6.0);
        double botInset = Math.Max(radius * 0.24, 5.0);
        var botRect = new Rect(x0 + botInset, yBottom - botRimH - 0.3, Math.Max(8.0, w - botInset * 2.0), botRimH);
        double botStrength = (_palette.IsDarkSurface ? 0.22 : 0.36) + (_palette.IsDarkSurface ? 0.44 : 0.42) * Math.Clamp(fill * 1.15, 0.0, 1.0);

        var botRim = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0.0),
            EndPoint = new Point(0.5, 1.0)
        };
        botRim.GradientStops.Add(new GradientStop(Colors.Transparent, 0.0));
        botRim.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.CausticFloorBounce, botStrength * 0.34), 0.55));
        botRim.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.MeniscusHighlight, botStrength * 0.55), 1.0));
        botRim.Freeze();


        dc.DrawRoundedRectangle(botRim, null, botRect, botRimH * 0.5, botRimH * 0.5);
        dc.Pop();

        // 3. CURVED THICK-GLASS END-CAP REFRACTION ARCS (left & right semi-circular glass wall thickness highlights!).
        if (_outline is null) DrawCurvedEndCapGlassArcs(dc, rect, radius, fill);

        // 4. Blown-glass double rim keyline: crisp outer crystal glass silhouette + subtle recessed inner bevel.
        var outerRimBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0.0),
            EndPoint = new Point(0.5, 1.0)
        };
        if (_palette.IsDarkSurface)
        {
            outerRimBrush.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.MeniscusHighlight, 0.80), 0.0));
            outerRimBrush.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.ChamberInnerRim, 0.62), 0.30));
            outerRimBrush.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.RimWaterGlow, 0.42 + 0.38 * fill), 0.74));
            outerRimBrush.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.MeniscusHighlight, 0.34 + 0.50 * fill), 1.0));
        }
        else
        {
            outerRimBrush.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.ChamberInnerRim, 0.78), 0.0));
            outerRimBrush.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.ChamberInnerRim, 0.64), 0.46));
            outerRimBrush.GradientStops.Add(new GradientStop(_palette.RimWaterGlow, 0.82));
            outerRimBrush.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.ChamberInnerRim, 0.52), 1.0));
        }
        outerRimBrush.Freeze();

        var outerRimPen = new Pen(outerRimBrush, 1.02);
        outerRimPen.Freeze();
        dc.DrawGeometry(null, outerRimPen, WaterClip);

        var innerWallRect = new Rect(x0 + 1.5, y0 + 1.5, Math.Max(1.0, w - 3.0), Math.Max(1.0, h - 3.0));
        double innerWallR = Math.Max(0.5, radius - 1.5);
        var innerWallBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0.0),
            EndPoint = new Point(0.5, 1.0)
        };
        innerWallBrush.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.MeniscusHighlight, _palette.IsDarkSurface ? 0.24 : 0.56), 0.0));
        innerWallBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.22));
        innerWallBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.76));
        innerWallBrush.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.CausticFloorBounce, (_palette.IsDarkSurface ? 0.24 : 0.46) * (0.35 + 0.65 * fill)), 1.0));
        innerWallBrush.Freeze();

        var innerWallPen = new Pen(innerWallBrush, _outline is null ? 0.85 : 3.0);
        innerWallPen.Freeze();
        if (_outline is not null) dc.DrawGeometry(null, innerWallPen, _outline);
        else dc.DrawRoundedRectangle(null, innerWallPen, innerWallRect, innerWallR, innerWallR);
    }

    private void DrawCurvedEndCapGlassArcs(DrawingContext dc, Rect rect, double radius, double fill)
    {
        if (radius < 10.0)
            return;

        double rArc = radius - 2.4;
        double cy = rect.Top + rect.Height * 0.5;
        double leftCx = rect.Left + radius;
        double rightCx = rect.Right - radius;

        // Vertical gradient highlights the glass wall more intensely where water contacts the rounded end-cap.
        double waterTopRatio = 1.0 - Math.Clamp(fill, 0.0, 1.0);
        var arcBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0.0),
            EndPoint = new Point(0.5, 1.0)
        };
        double dryAlpha = _palette.IsDarkSurface ? 0.22 : 0.42;
        double wetAlpha = (_palette.IsDarkSurface ? 0.56 : 0.78) * Math.Clamp(0.35 + fill * 0.85, 0.35, 1.0);
        arcBrush.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.MeniscusHighlight, dryAlpha * 0.5), 0.0));
        arcBrush.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.MeniscusHighlight, dryAlpha), Math.Max(0.12, waterTopRatio - 0.10)));
        arcBrush.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.MeniscusHighlight, wetAlpha), Math.Min(0.88, waterTopRatio + 0.14)));
        arcBrush.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.MeniscusHighlight, wetAlpha * 0.45), 1.0));
        arcBrush.Freeze();

        var arcPen = new Pen(arcBrush, 1.25)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        arcPen.Freeze();

        if (_cachedLeftCapArc is not null)
            dc.DrawGeometry(null, arcPen, _cachedLeftCapArc);
        if (_cachedRightCapArc is not null)
            dc.DrawGeometry(null, arcPen, _cachedRightCapArc);
    }

    private void DrawIntegratedGlassReadout(
        DrawingContext dc,
        Rect rect,
        StreamGeometry? frontWaterGeometry,
        Point[]? frontPoints,
        double fill,
        double dpi)
    {
        double h = rect.Height;
        double cy = rect.Top + h * 0.5;
        double leftPad = Math.Clamp(h * 0.58, 21.0, 29.0);

        double emptyShake = _physics.EmptyBoundaryPulse > 0.01
            ? Math.Sin(_physics.EmptyBoundaryPulse * Math.PI * 4.0) * 1.4 * _physics.EmptyBoundaryPulse
            : 0.0;

        // Smooth C¹ damped kinetic breathing nudge on volume up/down (zero snap on Up↔Down reversal!).
        double kineticLift = _physics.VisualKineticLift;

        Point speakerCenter = new(rect.Left + leftPad + emptyShake, cy);
        double dividerX = Math.Round(speakerCenter.X + 16.5) + 0.5;
        double dividerHalfH = Math.Clamp(h * 0.285, 9.5, 13.5);
        double textLeft = dividerX + 10.5;
        int volume = _physics.VolumePercent;
        int prevVolume = _physics.PreviousVolumePercent;
        double digitRoll = _physics.DigitRollProgress;
        int digitRollDir = _physics.DigitRollDirection;

        string currNumStr = volume.ToString(CultureInfo.InvariantCulture);
        string prevNumStr = prevVolume.ToString(CultureInfo.InvariantCulture);
        double numSize = Math.Clamp(h * 0.375, 13.8, 16.6);
        double pctSize = numSize * 0.78;

        // Glass-etched vertical metallic-crystal ink gradient (catches the same studio overhead light as the capsule dome!).
        var etchedNumBrush = _cachedEtchedNumBrush!;
        var etchedPctBrush = _cachedEtchedPctBrush!;

        var numMeasure = CreateReadoutText(currNumStr, numSize, FontWeights.Regular, etchedNumBrush, dpi);
        var pctAir = CreateReadoutText("%", pctSize, FontWeights.Light, etchedPctBrush, dpi);
        double numTop = cy - numMeasure.Height * 0.5 - 0.35 + kineticLift;
        double pctTop = numTop + (numMeasure.Baseline - pctAir.Baseline);

        bool rolling = digitRoll < 0.999 && prevVolume != volume;
        double rollT = rolling ? EaseOutCubic(digitRoll) : 1.0;
        double visualNumWidth = numMeasure.Width;
        if (rolling && prevNumStr.Length != currNumStr.Length)
        {
            var prevMeasure = CreateReadoutText(prevNumStr, numSize, FontWeights.Regular, etchedNumBrush, dpi);
            visualNumWidth = prevMeasure.Width + (numMeasure.Width - prevMeasure.Width) * rollT;
        }
        double pctLeft = textLeft + visualNumWidth + 0.35;

        // Whisper-soft optical legibility veil behind the left readout (digits + %) so strokes float serenely over active waves.
        double haloCenterX = textLeft + (visualNumWidth + pctAir.Width) * 0.42;
        var readoutHalo = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            Center = new Point(haloCenterX, cy),
            GradientOrigin = new Point(haloCenterX, cy),
            RadiusX = 52.0,
            RadiusY = h * 0.46,
            GradientStops = _cachedReadoutHaloStops!
        };
        readoutHalo.Freeze();
        dc.DrawEllipse(readoutHalo, null, new Point(haloCenterX, cy), 52.0, h * 0.46);

        // Micro-recessed crystal glass engraving shadow (0.65 DIP) gives tactile etched-in-glass integration!
        var shadowBrush = _cachedEtchShadowBrush!;
        DrawRollingReadoutNumerals(dc, prevNumStr, currNumStr, numSize, shadowBrush, textLeft, numTop + 0.65, numMeasure.Height, rolling, rollT, digitRollDir, dpi);
        var pctShadow = CreateReadoutText("%", pctSize, FontWeights.Light, shadowBrush, dpi);
        dc.DrawText(pctShadow, new Point(pctLeft, pctTop + 0.65));

        // 1. Bespoke horological rounded-bezel outlined speaker icon with continuous volume-responsive acoustic arcs & mute morph.
        DrawHorologicalSpeakerGlyph(dc, speakerCenter, etchedNumBrush, _palette.ChamberMuted, isSubmerged: false, _cachedSpeakerOutlinePenEtched);

        // 2. Water-aware optical meniscus hairline divider (glows below the waterline with a tiny capillary bead glint right at the crossing!).
        double? dividerWaterY = SampleSurfaceYAtX(frontPoints, rect, dividerX);
        DrawLiquidGaugeHairline(dc, dividerX, cy - dividerHalfH, cy + dividerHalfH, dividerWaterY, fill);

        // 3. Glass-etched primary numerals (differential per-digit optical roll through a feathered crystal aperture!).
        DrawRollingReadoutNumerals(dc, prevNumStr, currNumStr, numSize, etchedNumBrush, textLeft, numTop, numMeasure.Height, rolling, rollT, digitRollDir, dpi);
        dc.DrawText(pctAir, new Point(pctLeft, pctTop));

        // 4. Submerged optical coupling pass: gently elevates luminance and crisp clarity where pure crystal water rises behind the strokes.
        if (frontWaterGeometry is null)
            return;

        dc.PushClip(frontWaterGeometry);

        var waterNumBrush = _cachedWaterNumBrush!;
        var waterPctBrush = _cachedWaterPctBrush!;
        var pctWater = CreateReadoutText("%", pctSize, FontWeights.Light, waterPctBrush, dpi);

        DrawHorologicalSpeakerGlyph(dc, speakerCenter, waterNumBrush, _palette.WaterMuted, isSubmerged: true, _cachedSpeakerOutlinePenWater);
        DrawRollingReadoutNumerals(dc, prevNumStr, currNumStr, numSize, waterNumBrush, textLeft, numTop, numMeasure.Height, rolling, rollT, digitRollDir, dpi);
        dc.DrawText(pctWater, new Point(pctLeft, pctTop));

        dc.Pop();
    }

    private void DrawRollingReadoutNumerals(
        DrawingContext dc,
        string prevText,
        string currText,
        double fontSize,
        Brush brush,
        double xLeft,
        double yTop,
        double lineHeight,
        bool rolling,
        double rollT,
        int rollDir,
        double dpi)
    {
        if (!rolling)
        {
            var steady = CreateReadoutText(currText, fontSize, FontWeights.Regular, brush, dpi);
            dc.DrawText(steady, new Point(xLeft, yTop));
            return;
        }

        double dir = rollDir >= 0 ? 1.0 : -1.0;
        double travel = Math.Clamp(lineHeight * 0.42, 6.0, 8.2);
        double outOpacity = Math.Pow(Math.Clamp(1.0 - rollT, 0.0, 1.0), 1.35);
        double inOpacity = Math.Pow(Math.Clamp(rollT, 0.0, 1.0), 0.78);

        // Soft feathered vertical optical aperture prevents hard rectangle clipping as digits glide through etched glass.
        double padY = 3.2;
        var apertureMask = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(0, yTop - padY),
            EndPoint = new Point(0, yTop + lineHeight + padY),
            GradientStops = StaticApertureMaskStops
        };
        apertureMask.Freeze();

        if (prevText.Length == currText.Length)
        {
            double xCursor = xLeft;
            for (int i = 0; i < currText.Length; i++)
            {
                string prevChar = prevText.Substring(i, 1);
                string currChar = currText.Substring(i, 1);
                var currGlyph = CreateReadoutText(currChar, fontSize, FontWeights.Regular, brush, dpi);

                if (prevChar == currChar)
                {
                    // Unchanged digits (e.g. '5' in 50 -> 52) remain glass-etched and completely rock-steady!
                    dc.DrawText(currGlyph, new Point(xCursor, yTop));
                    xCursor += currGlyph.WidthIncludingTrailingWhitespace;
                    continue;
                }

                var prevGlyph = CreateReadoutText(prevChar, fontSize, FontWeights.Regular, brush, dpi);
                double cellW = prevGlyph.WidthIncludingTrailingWhitespace
                    + (currGlyph.WidthIncludingTrailingWhitespace - prevGlyph.WidthIncludingTrailingWhitespace) * rollT;

                dc.PushOpacityMask(apertureMask);
                if (outOpacity > 0.015)
                {
                    dc.PushOpacity(outOpacity);
                    double prevX = xCursor + (cellW - prevGlyph.Width) * 0.5;
                    dc.DrawText(prevGlyph, new Point(prevX, yTop - dir * travel * rollT));
                    dc.Pop();
                }
                if (inOpacity > 0.015)
                {
                    dc.PushOpacity(inOpacity);
                    double currX = xCursor + (cellW - currGlyph.Width) * 0.5;
                    dc.DrawText(currGlyph, new Point(currX, yTop + dir * travel * (1.0 - rollT)));
                    dc.Pop();
                }
                dc.Pop();

                xCursor += cellW;
            }
            return;
        }

        // Digit-count boundary transitions (8% <-> 10%, 98% <-> 100%): whole numeric cluster glides smoothly as % glides sideways.
        dc.PushOpacityMask(apertureMask);
        if (outOpacity > 0.015)
        {
            var prevFull = CreateReadoutText(prevText, fontSize, FontWeights.Regular, brush, dpi);
            dc.PushOpacity(outOpacity);
            dc.DrawText(prevFull, new Point(xLeft, yTop - dir * travel * rollT));
            dc.Pop();
        }
        if (inOpacity > 0.015)
        {
            var currFull = CreateReadoutText(currText, fontSize, FontWeights.Regular, brush, dpi);
            dc.PushOpacity(inOpacity);
            dc.DrawText(currFull, new Point(xLeft, yTop + dir * travel * (1.0 - rollT)));
            dc.Pop();
        }
        dc.Pop();
    }

    private void DrawVerticalReadout(DrawingContext dc, Rect rect, StreamGeometry? frontWaterGeometry, double dpi)
    {
        string numText = _physics.VolumePercent.ToString(CultureInfo.InvariantCulture);
        double fontSize = Math.Clamp(rect.Width * 0.28, 9.0, 13.5);
        double pctSize = fontSize * 0.72;
        bool showSpeaker = rect.Height >= 46.0 && rect.Height > rect.Width;

        void RenderCluster(Brush mainBrush, Brush pctBrush, Color mutedColor, bool isSubmerged, Pen? cachedPen)
        {
            var numFormatted = CreateReadoutText(numText, fontSize, FontWeights.Regular, mainBrush, dpi);
            var pctFormatted = CreateReadoutText("%", pctSize, FontWeights.Light, pctBrush, dpi);
            double totalWidth = numFormatted.Width + 0.5 + pctFormatted.Width;
            double clusterTopOffset = showSpeaker ? 8.0 : 0.0;
            double numLeft = rect.Left + (rect.Width - totalWidth) * 0.5;
            double numTop = rect.Top + (rect.Height - numFormatted.Height) * 0.5 + clusterTopOffset;
            double pctTop = numTop + (numFormatted.Baseline - pctFormatted.Baseline);

            if (showSpeaker)
            {
                double speakerScale = Math.Clamp(rect.Width / 56.0, 0.72, 1.0);
                var speakerCenter = new Point(rect.Left + rect.Width * 0.5, numTop - 9.0 * speakerScale);
                if (speakerScale < 0.99)
                    dc.PushTransform(Frozen(new ScaleTransform(speakerScale, speakerScale, speakerCenter.X, speakerCenter.Y)));
                DrawHorologicalSpeakerGlyph(dc, speakerCenter, mainBrush, mutedColor, isSubmerged, cachedPen);
                if (speakerScale < 0.99)
                    dc.Pop();
            }

            dc.DrawText(numFormatted, new Point(numLeft, numTop));
            dc.DrawText(pctFormatted, new Point(numLeft + numFormatted.Width + 0.5, pctTop));
        }

        RenderCluster(_cachedEtchedNumBrush!, _cachedVerticalAirPctBrush!, ScaleAlpha(_palette.ChamberInk, 0.72), isSubmerged: false, _cachedSpeakerOutlinePenEtched);

        if (frontWaterGeometry is null)
            return;

        dc.PushClip(frontWaterGeometry);
        RenderCluster(_cachedVerticalWaterBrush!, _cachedVerticalWaterPctBrush!, ScaleAlpha(_palette.WaterInk, 0.78), isSubmerged: true, null);
        dc.Pop();
    }

    private void DrawHorologicalSpeakerGlyph(
        DrawingContext dc,
        Point center,
        Brush strokeBrush,
        Color mutedInk,
        bool isSubmerged,
        Pen? cachedOutlinePen = null)
    {
        double cx = center.X;
        double cy = center.Y;
        double muteAlpha = SmoothStep(_physics.MuteMorph);
        double activeAlpha = 1.0 - muteAlpha;

        // Smooth chamfered rounded-corner speaker cone (cached until speaker center shifts).
        if (_cachedSpeakerBodyGeo is null || _cachedSpeakerBodyCenter != center)
        {
            var bodyGeo = new StreamGeometry();
            using (var ctx = bodyGeo.Open())
            {
                ctx.BeginFigure(new Point(cx - 6.7, cy - 1.5), isFilled: true, isClosed: true);
                ctx.QuadraticBezierTo(new Point(cx - 6.7, cy - 2.3), new Point(cx - 5.9, cy - 2.3), true, true);
                ctx.LineTo(new Point(cx - 4.1, cy - 2.3), true, true);
                ctx.LineTo(new Point(cx - 1.5, cy - 4.8), true, true);
                ctx.QuadraticBezierTo(new Point(cx - 0.9, cy - 5.3), new Point(cx - 0.9, cy - 4.5), true, true);
                ctx.LineTo(new Point(cx - 0.9, cy + 4.5), true, true);
                ctx.QuadraticBezierTo(new Point(cx - 0.9, cy + 5.3), new Point(cx - 1.5, cy + 4.8), true, true);
                ctx.LineTo(new Point(cx - 4.1, cy + 2.3), true, true);
                ctx.LineTo(new Point(cx - 5.9, cy + 2.3), true, true);
                ctx.QuadraticBezierTo(new Point(cx - 6.7, cy + 2.3), new Point(cx - 6.7, cy + 1.5), true, true);
            }
            bodyGeo.Freeze();
            _cachedSpeakerBodyGeo = bodyGeo;
            _cachedSpeakerBodyCenter = center;
        }

        var coneFill = isSubmerged ? _cachedConeFillWater! : _cachedConeFillAir!;
        var outlinePen = cachedOutlinePen;
        if (outlinePen is null)
        {
            outlinePen = new Pen(strokeBrush, 1.24)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            outlinePen.Freeze();
        }
        dc.DrawGeometry(coneFill, outlinePen, _cachedSpeakerBodyGeo);

        // Smooth continuous mute cross morph (fades & scales gracefully when crossing 0% <-> >0%).
        if (muteAlpha > 0.015)
        {
            double halfW = 1.8 * (0.76 + 0.24 * muteAlpha);
            double halfH = 2.1 * (0.76 + 0.24 * muteAlpha);
            double crossCx = cx + 3.6;
            var mutePen = new Pen(new SolidColorBrush(ScaleAlpha(mutedInk, 0.92 * muteAlpha)), 1.22)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            mutePen.Freeze();
            dc.DrawLine(mutePen, new Point(crossCx - halfW, cy - halfH), new Point(crossCx + halfW, cy + halfH));
            dc.DrawLine(mutePen, new Point(crossCx + halfW, cy - halfH), new Point(crossCx - halfW, cy + halfH));
        }

        if (activeAlpha <= 0.015)
            return;

        // Continuous per-arc illumination synced smoothly to damped DisplayFill + C¹ smooth impulse breathing (zero snap on reversal!).
        double level = Math.Clamp(_physics.DisplayFill, 0.0, 1.0);
        double smoothImpulse = _physics.FlowImpulse;

        for (int arc = 0; arc < 3; arc++)
        {
            double arcStart = arc * 0.33;
            double arcLit = Math.Clamp((level - arcStart) / 0.24, 0.0, 1.0);
            double alpha = (0.18 + 0.78 * arcLit) * activeAlpha;
            double cascadeShift = smoothImpulse * (0.48 + arc * 0.22) * arcLit;

            var arcBrush = strokeBrush.Clone();
            arcBrush.Opacity = alpha;
            arcBrush.Freeze();

            var pen = new Pen(arcBrush, 1.18)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            pen.Freeze();

            double r = 2.65 + arc * 2.25 + cascadeShift;
            double spread = 0.58 + arc * 0.055;
            var start = new Point(cx - 0.55 + Math.Cos(-spread) * r, cy + Math.Sin(-spread) * r);
            var end = new Point(cx - 0.55 + Math.Cos(spread) * r, cy + Math.Sin(spread) * r);

            var arcGeo = new StreamGeometry();
            using (var ctx = arcGeo.Open())
            {
                ctx.BeginFigure(start, isFilled: false, isClosed: false);
                ctx.ArcTo(end, new Size(r, r), 0, isLargeArc: false, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: true);
            }
            arcGeo.Freeze();
            dc.DrawGeometry(null, pen, arcGeo);
        }
    }

    private void DrawLiquidGaugeHairline(
        DrawingContext dc,
        double x,
        double yTop,
        double yBottom,
        double? localWaterY,
        double fill)
    {
        // Base glass-etched dry vertical separator hairline (cached per palette).
        dc.DrawLine(_cachedDryHairlinePen!, new Point(x, yTop), new Point(x, yBottom));

        if (localWaterY is not double waterY || fill <= 0.02)
            return;

        // Volume-rise excitation pulse: brightening & lifting gently as volume increases.
        double risePulse = Math.Clamp(Math.Max(0.0, _physics.FlowImpulse) * 0.65 + _physics.ChangePulse * 0.35, 0.0, 1.0);
        Color wetColor = _palette.IsDarkSurface ? _palette.MeniscusHighlight : _palette.WaterInk;

        // Refracted submerged portion of the vertical gauge visibly climbs with the liquid level!
        double wetTop = Math.Clamp(waterY, yTop, yBottom);
        if (yBottom - wetTop > 1.2)
        {
            // Subtle optical refraction glow behind the submerged segment so the rising liquid column reads at taskbar scale.
            var glowBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0.0),
                EndPoint = new Point(0.5, 1.0)
            };
            double glowAlpha = (_palette.IsDarkSurface ? 0.24 : 0.16) + 0.14 * risePulse;
            glowBrush.GradientStops.Add(new GradientStop(ScaleAlpha(wetColor, glowAlpha), 0.0));
            glowBrush.GradientStops.Add(new GradientStop(ScaleAlpha(wetColor, glowAlpha * 0.55), 0.68));
            glowBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 1.0));
            glowBrush.Freeze();

            var glowPen = new Pen(glowBrush, 2.7 + 0.5 * risePulse)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            glowPen.Freeze();
            dc.DrawLine(glowPen, new Point(x, wetTop), new Point(x, yBottom));

            // Crisp luminous submerged hairline core.
            var wetBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0.0),
                EndPoint = new Point(0.5, 1.0)
            };
            double coreTopAlpha = Math.Min(1.0, (_palette.IsDarkSurface ? 0.86 : 0.80) + 0.14 * risePulse);
            double coreMidAlpha = (_palette.IsDarkSurface ? 0.58 : 0.52) + 0.12 * risePulse;
            wetBrush.GradientStops.Add(new GradientStop(ScaleAlpha(wetColor, coreTopAlpha), 0.0));
            wetBrush.GradientStops.Add(new GradientStop(ScaleAlpha(wetColor, coreMidAlpha), 0.72));
            wetBrush.GradientStops.Add(new GradientStop(ScaleAlpha(wetColor, 0.08), 1.0));
            wetBrush.Freeze();

            var wetPen = new Pen(wetBrush, 1.28 + 0.16 * risePulse)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            wetPen.Freeze();
            dc.DrawLine(wetPen, new Point(x, wetTop), new Point(x, yBottom));
        }

        // Two-layer capillary meniscus bead riding along the vertical glass bar right at the waterline intersection!
        if (waterY >= yTop - 0.5 && waterY <= yBottom + 0.5)
        {
            double clampedBeadY = Math.Clamp(waterY, yTop, yBottom);
            var beadCenter = new Point(x, clampedBeadY);

            double haloRx = 3.1 + 0.55 * risePulse;
            double haloRy = 2.1 + 0.35 * risePulse;
            var beadHalo = new RadialGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                Center = beadCenter,
                GradientOrigin = beadCenter,
                RadiusX = haloRx,
                RadiusY = haloRy
            };
            beadHalo.GradientStops.Add(new GradientStop(ScaleAlpha(wetColor, (_palette.IsDarkSurface ? 0.46 : 0.34) + 0.18 * risePulse), 0.0));
            beadHalo.GradientStops.Add(new GradientStop(Colors.Transparent, 1.0));
            beadHalo.Freeze();
            dc.DrawEllipse(beadHalo, null, beadCenter, haloRx, haloRy);

            double coreRx = 1.45 + 0.25 * risePulse;
            double coreRy = 1.12 + 0.18 * risePulse;
            var beadCore = new RadialGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                Center = beadCenter,
                GradientOrigin = beadCenter,
                RadiusX = coreRx,
                RadiusY = coreRy
            };
            beadCore.GradientStops.Add(new GradientStop(ScaleAlpha(wetColor, Math.Min(1.0, 0.88 + 0.12 * risePulse)), 0.0));
            beadCore.GradientStops.Add(new GradientStop(ScaleAlpha(wetColor, 0.30), 0.65));
            beadCore.GradientStops.Add(new GradientStop(Colors.Transparent, 1.0));
            beadCore.Freeze();
            dc.DrawEllipse(beadCore, null, beadCenter, coreRx, coreRy);
        }
    }

    private static double? SampleSurfaceYAtX(Point[]? frontPoints, Rect rect, double x)
    {
        if (frontPoints is null || frontPoints.Length == 0 || rect.Width <= 1.0)
            return null;

        double u = Math.Clamp((x - rect.Left) / rect.Width, 0.0, 1.0);
        int idx = Math.Clamp((int)Math.Round(u * (frontPoints.Length - 1)), 0, frontPoints.Length - 1);
        return frontPoints[idx].Y;
    }

    private static LinearGradientBrush CreateGlassEtchedInkBrush(Color upper, Color lower, double opacity)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0.0),
            EndPoint = new Point(0.5, 1.0),
            Opacity = opacity
        };
        brush.GradientStops.Add(new GradientStop(upper, 0.0));
        brush.GradientStops.Add(new GradientStop(upper, 0.36));
        brush.GradientStops.Add(new GradientStop(lower, 1.0));
        brush.Freeze();
        return brush;
    }

    private static void DrawCapRefraction(DrawingContext dc, Point center, double rx, double ry, Color color)
    {
        if (color.A <= 1)
            return;

        var brush = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            Center = center,
            GradientOrigin = center,
            RadiusX = rx,
            RadiusY = ry
        };
        brush.GradientStops.Add(new GradientStop(color, 0.0));
        brush.GradientStops.Add(new GradientStop(ScaleAlpha(color, 0.26), 0.50));
        brush.GradientStops.Add(new GradientStop(ScaleAlpha(color, 0.0), 1.0));
        brush.Freeze();
        dc.DrawEllipse(brush, null, center, rx, ry);
    }

    private static StreamGeometry BuildWaterAreaGeometry(Rect rect, Point[] surfacePoints)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(rect.Left - 1.0, rect.Bottom + 1.0), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(rect.Left - 1.0, surfacePoints[0].Y), isStroked: false, isSmoothJoin: false);
            for (int i = 0; i < surfacePoints.Length; i++)
                ctx.LineTo(surfacePoints[i], isStroked: false, isSmoothJoin: true);
            ctx.LineTo(new Point(rect.Right + 1.0, rect.Bottom + 1.0), isStroked: false, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildSeamlessRibbonGeometry(Point[] upperPoints, Point[] lowerPoints)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(upperPoints[0], isFilled: true, isClosed: true);
            for (int i = 1; i < upperPoints.Length; i++)
                ctx.LineTo(upperPoints[i], isStroked: false, isSmoothJoin: true);
            for (int i = lowerPoints.Length - 1; i >= 0; i--)
                ctx.LineTo(lowerPoints[i], isStroked: false, isSmoothJoin: true);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildCurveGeometry(Point[] points)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(points[0], isFilled: false, isClosed: false);
            for (int i = 1; i < points.Length; i++)
                ctx.LineTo(points[i], isStroked: true, isSmoothJoin: true);
        }
        geo.Freeze();
        return geo;
    }

    private static LinearGradientBrush CreateHorizontalTaperedBrush(Color color, double opacityScale)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.0, 0.5),
            EndPoint = new Point(1.0, 0.5)
        };
        brush.GradientStops.Add(new GradientStop(ScaleAlpha(color, opacityScale * 0.14), 0.0));
        brush.GradientStops.Add(new GradientStop(ScaleAlpha(color, opacityScale * 0.90), 0.09));
        brush.GradientStops.Add(new GradientStop(ScaleAlpha(color, opacityScale), 0.50));
        brush.GradientStops.Add(new GradientStop(ScaleAlpha(color, opacityScale * 0.90), 0.91));
        brush.GradientStops.Add(new GradientStop(ScaleAlpha(color, opacityScale * 0.14), 1.0));
        brush.Freeze();
        return brush;
    }

    private void EnsurePaletteResources()
    {
        if (_paletteResourcesValid)
            return;

        _formattedTextCache.Clear();

        var chamber = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0.0),
            EndPoint = new Point(0.5, 1.0),
            ColorInterpolationMode = ColorInterpolationMode.ScRgbLinearInterpolation
        };
        chamber.GradientStops.Add(new GradientStop(_palette.ChamberTop, 0.0));
        chamber.GradientStops.Add(new GradientStop(_palette.ChamberBottom, 0.52));
        chamber.GradientStops.Add(new GradientStop(_palette.ChamberTop, 1.0));
        chamber.Freeze();
        _cachedChamberBrush = chamber;

        _cachedEtchedNumBrush = CreateGlassEtchedInkBrush(_palette.ChamberInk, _palette.ChamberInkLower, 1.0);
        _cachedEtchedPctBrush = CreateGlassEtchedInkBrush(_palette.ChamberMuted, ScaleAlpha(_palette.ChamberMuted, 0.82), 1.0);
        _cachedWaterNumBrush = CreateGlassEtchedInkBrush(_palette.WaterInk, ScaleAlpha(_palette.WaterInk, 0.92), 1.0);
        _cachedWaterPctBrush = CreateGlassEtchedInkBrush(_palette.WaterMuted, ScaleAlpha(_palette.WaterMuted, 0.90), 1.0);
        _cachedVerticalAirPctBrush = CreateGlassEtchedInkBrush(
            ScaleAlpha(_palette.ChamberInk, 0.80),
            ScaleAlpha(_palette.ChamberInkLower, 0.72),
            1.0);
        _cachedVerticalWaterBrush = CreateGlassEtchedInkBrush(_palette.WaterInk, ScaleAlpha(_palette.WaterInk, 0.90), 1.0);
        _cachedVerticalWaterPctBrush = CreateGlassEtchedInkBrush(
            ScaleAlpha(_palette.WaterInk, 0.80),
            ScaleAlpha(_palette.WaterInk, 0.72),
            1.0);

        Color etchShadowColor = _palette.IsDarkSurface
            ? Color.FromArgb(118, 0, 0, 0)
            : Color.FromArgb(148, 255, 255, 255);
        var shadow = new SolidColorBrush(etchShadowColor);
        shadow.Freeze();
        _cachedEtchShadowBrush = shadow;

        Color reflColor = _palette.IsDarkSurface ? _palette.MeniscusHighlight : _palette.ChamberInk;
        var reflNum = new SolidColorBrush(reflColor);
        reflNum.Freeze();
        _cachedReflNumBrush = reflNum;

        var reflPct = new SolidColorBrush(ScaleAlpha(reflColor, 0.78));
        reflPct.Freeze();
        _cachedReflPctBrush = reflPct;

        var coneAir = new SolidColorBrush(_palette.IsDarkSurface
            ? Color.FromArgb(20, 255, 255, 255)
            : Color.FromArgb(18, 18, 26, 38));
        coneAir.Freeze();
        _cachedConeFillAir = coneAir;

        var coneWater = new SolidColorBrush(_palette.IsDarkSurface
            ? Color.FromArgb(32, 255, 255, 255)
            : Color.FromArgb(28, 18, 26, 38));
        coneWater.Freeze();
        _cachedConeFillWater = coneWater;

        _cachedSpeakerOutlinePenEtched = CreateFrozenSpeakerPen(_cachedEtchedNumBrush);
        _cachedSpeakerOutlinePenWater = CreateFrozenSpeakerPen(_cachedWaterNumBrush);
        _cachedSpeakerOutlinePenRefl = CreateFrozenSpeakerPen(_cachedReflNumBrush);

        var dryBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0.0),
            EndPoint = new Point(0.5, 1.0)
        };
        dryBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.0));
        dryBrush.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.ChamberInk, _palette.IsDarkSurface ? 0.26 : 0.22), 0.18));
        dryBrush.GradientStops.Add(new GradientStop(ScaleAlpha(_palette.ChamberInk, _palette.IsDarkSurface ? 0.26 : 0.22), 0.82));
        dryBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 1.0));
        dryBrush.Freeze();
        var dryPen = new Pen(dryBrush, 0.85) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dryPen.Freeze();
        _cachedDryHairlinePen = dryPen;

        var waterStops = new GradientStopCollection(4)
        {
            new(_palette.WaterTopTransmittance, 0.0),
            new(_palette.WaterMidTransmittance, 0.32),
            new(_palette.WaterMidTransmittance, 0.57),
            new(_palette.WaterBottomTransmittance, 1.0)
        };
        waterStops.Freeze();
        _cachedTransmittedWaterStops = waterStops;

        Color haloTint = _palette.IsDarkSurface ? Color.FromArgb(72, 5, 7, 11) : Color.FromArgb(62, 250, 252, 255);
        var haloStops = new GradientStopCollection(2)
        {
            new(haloTint, 0.0),
            new(ScaleAlpha(haloTint, 0.0), 1.0)
        };
        haloStops.Freeze();
        _cachedReadoutHaloStops = haloStops;

        _paletteResourcesValid = true;
    }

    private void EnsureShellGeometryCache(Rect shellRect, double radius)
    {
        if (_cachedShellClip is not null &&
            _cachedShellRect == shellRect &&
            Math.Abs(_cachedShellRadius - radius) < 0.01)
        {
            return;
        }

        _cachedShellRect = shellRect;
        _cachedShellRadius = radius;
        var clip = new RectangleGeometry(shellRect, radius, radius);
        clip.Freeze();
        _cachedShellClip = clip;

        if (radius < 10.0)
        {
            _cachedLeftCapArc = null;
            _cachedRightCapArc = null;
            return;
        }

        double rArc = radius - 2.4;
        if (shellRect.Height > shellRect.Width)
        {
            StreamGeometry EndCap(bool top)
            {
                double y = top ? shellRect.Top + radius : shellRect.Bottom - radius;
                double dy = top ? -rArc : rArc;
                var cap = new StreamGeometry();
                using (var ctx = cap.Open())
                {
                    var direction = top ? SweepDirection.Clockwise : SweepDirection.Counterclockwise;
                    ctx.BeginFigure(new Point(shellRect.Left + 2.4, y), false, false);
                    ctx.ArcTo(new Point(shellRect.Left + radius, y + dy), new Size(rArc, rArc), 0, false, direction, true, true);
                    ctx.LineTo(new Point(shellRect.Right - radius, y + dy), true, true);
                    ctx.ArcTo(new Point(shellRect.Right - 2.4, y), new Size(rArc, rArc), 0, false, direction, true, true);
                }
                cap.Freeze();
                return cap;
            }
            _cachedLeftCapArc = EndCap(true);
            _cachedRightCapArc = EndCap(false);
            return;
        }
        double cy = shellRect.Top + shellRect.Height * 0.5;
        double leftCx = shellRect.Left + radius;
        double rightCx = shellRect.Right - radius;

        var leftArc = new StreamGeometry();
        using (var ctx = leftArc.Open())
        {
            var start = new Point(leftCx + Math.Cos(2.15) * rArc, cy + Math.Sin(2.15) * rArc);
            var end = new Point(leftCx + Math.Cos(4.13) * rArc, cy + Math.Sin(4.13) * rArc);
            ctx.BeginFigure(start, false, false);
            ctx.ArcTo(end, new Size(rArc, rArc), 0, isLargeArc: false, SweepDirection.Clockwise, true, true);
        }
        leftArc.Freeze();
        _cachedLeftCapArc = leftArc;

        var rightArc = new StreamGeometry();
        using (var ctx = rightArc.Open())
        {
            var start = new Point(rightCx + Math.Cos(-1.02) * rArc, cy + Math.Sin(-1.02) * rArc);
            var end = new Point(rightCx + Math.Cos(1.02) * rArc, cy + Math.Sin(1.02) * rArc);
            ctx.BeginFigure(start, false, false);
            ctx.ArcTo(end, new Size(rArc, rArc), 0, isLargeArc: false, SweepDirection.Clockwise, true, true);
        }
        rightArc.Freeze();
        _cachedRightCapArc = rightArc;
    }

    private static Pen CreateFrozenSpeakerPen(Brush brush)
    {
        var pen = new Pen(brush, 1.24)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        return pen;
    }

    private static LinearGradientBrush CreateStaticCavityShade(bool isDarkSurface)
    {
        var cavityShade = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0.0),
            EndPoint = new Point(0.5, 1.0)
        };
        if (isDarkSurface)
        {
            cavityShade.GradientStops.Add(new GradientStop(Color.FromArgb(48, 0, 0, 0), 0.0));
            cavityShade.GradientStops.Add(new GradientStop(Color.FromArgb(92, 0, 0, 0), 0.24));
            cavityShade.GradientStops.Add(new GradientStop(Color.FromArgb(62, 0, 0, 0), 0.68));
            cavityShade.GradientStops.Add(new GradientStop(Color.FromArgb(18, 0, 0, 0), 1.0));
        }
        else
        {
            cavityShade.GradientStops.Add(new GradientStop(Color.FromArgb(24, 10, 18, 30), 0.0));
            cavityShade.GradientStops.Add(new GradientStop(Colors.Transparent, 0.28));
            cavityShade.GradientStops.Add(new GradientStop(Colors.Transparent, 0.76));
            cavityShade.GradientStops.Add(new GradientStop(Color.FromArgb(30, 10, 18, 30), 1.0));
        }
        cavityShade.Freeze();
        return cavityShade;
    }

    private static GradientStopCollection CreateStaticMirrorFadeStops()
    {
        var stops = new GradientStopCollection(4)
        {
            new(Colors.White, 0.0),
            new(Color.FromArgb(164, 255, 255, 255), 0.42),
            new(Color.FromArgb(42, 255, 255, 255), 0.80),
            new(Colors.Transparent, 1.0)
        };
        stops.Freeze();
        return stops;
    }

    private static GradientStopCollection CreateStaticApertureMaskStops()
    {
        var stops = new GradientStopCollection(4)
        {
            new(Colors.Transparent, 0.0),
            new(Colors.White, 0.18),
            new(Colors.White, 0.82),
            new(Colors.Transparent, 1.0)
        };
        stops.Freeze();
        return stops;
    }

    private FormattedText CreateReadoutText(string text, double size, FontWeight weight, Brush brush, double dpi)
    {
        bool isLight = weight == FontWeights.Light;
        int sizeCentipx = (int)Math.Round(size * 100.0);
        int dpiMilli = (int)Math.Round(dpi * 1000.0);
        var key = (text, sizeCentipx, isLight, brush, dpiMilli);
        if (_formattedTextCache.TryGetValue(key, out var cached))
            return cached;

        if (_formattedTextCache.Count >= MaxCachedFormattedTexts)
            _formattedTextCache.Clear();

        var typeface = isLight
            ? (_cachedLightTypeface ??= new Typeface(_readoutFont, FontStyles.Normal, FontWeights.Light, FontStretches.Normal))
            : (_cachedRegularTypeface ??= new Typeface(_readoutFont, FontStyles.Normal, weight, FontStretches.Normal));
        var created = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            typeface,
            size,
            brush,
            dpi);
        _formattedTextCache[key] = created;
        return created;
    }

    private static double ComputeWaveEnvelope(double fill)
    {
        double clamped = Math.Clamp(fill, 0.0, 1.0);
        return Math.Sqrt(4.0 * clamped * (1.0 - clamped)) * SmoothStep(Math.Min(clamped, 1.0 - clamped) / 0.06);
    }

    private static double SmoothStep(double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    private static double EaseOutCubic(double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        double inv = 1.0 - t;
        return 1.0 - inv * inv * inv;
    }

    private static double EaseInOutCubic(double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return t < 0.5 ? 4.0 * t * t * t : 1.0 - Math.Pow(-2.0 * t + 2.0, 3.0) * 0.5;
    }

    private static Color ScaleAlpha(Color color, double scale)
    {
        byte a = (byte)Math.Clamp(Math.Round(color.A * Math.Clamp(scale, 0.0, 1.0)), 0, 255);
        return Color.FromArgb(a, color.R, color.G, color.B);
    }
}
