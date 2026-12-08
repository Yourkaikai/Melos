using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Appearance;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;

namespace AFMediaBar.Views.Windows;

/// <summary>
/// 任务栏展开卡片单次缩放计算后的布局快照（请求倍率、工作区上限倍率、生效倍率、阴影外边距与窗口总尺寸）。
/// Resolved layout snapshot for a single expanded-panel scale evaluation (requested scale, work-area cap, effective scale, proportional shadow margins, and total window dimensions).
/// </summary>
internal readonly record struct FullPanelScaleLayout(
    double RequestedScale,
    double MaxFitScale,
    double EffectiveScale,
    double MarginHorizontal,
    double MarginTop,
    double MarginBottom,
    double WindowWidth,
    double WindowHeight);

/// <summary>
/// 任务栏展开卡片自由拖拽缩放的纯数学与布局策略：涵盖拖拽增量换算、100% 磁吸刻度、
/// 工作区等比防溢出与阴影留白保护、微进度条宽度以及轻欠阻尼物理弹簧复位曲线。
/// Pure geometry and motion policy for free-drag resizing of the expanded taskbar panel:
/// drag-delta conversion, 100% magnetic detent, work-area fit clamping with proportional shadow margins,
/// telemetry micro-gauge geometry, and lightly-underdamped optical spring-reset progression.
/// </summary>
internal static class FullPanelResizePolicy
{
    internal const double BaseShadowMarginHorizontal = 18.0;
    internal const double BaseShadowMarginTop = 18.0;
    internal const double BaseShadowMarginBottom = 22.0;

    internal const double MinimumShadowMarginHorizontal = 14.0;
    internal const double MinimumShadowMarginTop = 14.0;
    internal const double MinimumShadowMarginBottom = 18.0;

    internal const double MinimumFitScale = 0.25;
    internal const double MagneticDetentTolerance = 0.015;
    internal const double SpringResetDurationMs = OpticalResizeVisualPolicy.SpringResetDurationMs;
    internal const double GaugeTrackWidth = 38.0;
    internal const double GaugeMinimumFillWidth = 3.0;

    internal static (double Horizontal, double Top, double Bottom) ComputeShadowMargins(double effectiveScale)
    {
        double safeScale = double.IsFinite(effectiveScale) && effectiveScale > 0
            ? effectiveScale
            : FullPanelPresentationSettings.DefaultPanelScale;

        double horizontal = Math.Max(MinimumShadowMarginHorizontal, Math.Ceiling(BaseShadowMarginHorizontal * safeScale));
        double top = Math.Max(MinimumShadowMarginTop, Math.Ceiling(BaseShadowMarginTop * safeScale));
        double bottom = Math.Max(MinimumShadowMarginBottom, Math.Ceiling(BaseShadowMarginBottom * safeScale));
        return (horizontal, top, bottom);
    }

    internal static double ComputeMaxFitScale(double cardWidth, double cardHeight, double extraHeight, Size workAreaDip)
    {
        if (!double.IsFinite(workAreaDip.Width) || !double.IsFinite(workAreaDip.Height) ||
            workAreaDip.Width <= 0 || workAreaDip.Height <= 0)
        {
            return FullPanelPresentationSettings.MaximumPanelScale;
        }

        double safeCardWidth = Math.Max(1.0, cardWidth);
        double safeTotalHeight = Math.Max(1.0, cardHeight + Math.Max(0.0, extraHeight));

        double linearWidthFit = Math.Max(MinimumFitScale, (workAreaDip.Width - 2.0) / (safeCardWidth + BaseShadowMarginHorizontal * 2.0));
        double floorWidthFit = Math.Max(MinimumFitScale, (workAreaDip.Width - MinimumShadowMarginHorizontal * 2.0) / safeCardWidth);
        double linearHeightFit = Math.Max(MinimumFitScale, (workAreaDip.Height - 2.0) / (safeTotalHeight + BaseShadowMarginTop + BaseShadowMarginBottom));
        double floorHeightFit = Math.Max(MinimumFitScale, (workAreaDip.Height - MinimumShadowMarginTop - MinimumShadowMarginBottom) / safeTotalHeight);

        double maxFit = Math.Min(Math.Min(linearWidthFit, floorWidthFit), Math.Min(linearHeightFit, floorHeightFit));
        return Math.Clamp(maxFit, MinimumFitScale, FullPanelPresentationSettings.MaximumPanelScale);
    }

    internal static FullPanelScaleLayout ResolveLayout(
        double cardWidth,
        double cardHeight,
        double extraHeight,
        double requestedScale,
        Size workAreaDip)
    {
        double normalizedRequested = !double.IsFinite(requestedScale) || requestedScale <= 0
            ? FullPanelPresentationSettings.DefaultPanelScale
            : Math.Clamp(requestedScale, FullPanelPresentationSettings.MinimumPanelScale, FullPanelPresentationSettings.MaximumPanelScale);

        double maxFit = ComputeMaxFitScale(cardWidth, cardHeight, extraHeight, workAreaDip);
        double effectiveScale = Math.Min(normalizedRequested, maxFit);
        var (hMargin, topMargin, bottomMargin) = ComputeShadowMargins(effectiveScale);

        double safeCardWidth = Math.Max(1.0, cardWidth);
        double safeTotalHeight = Math.Max(1.0, cardHeight + Math.Max(0.0, extraHeight));
        double windowWidth = safeCardWidth * effectiveScale + hMargin * 2.0;
        double windowHeight = safeTotalHeight * effectiveScale + topMargin + bottomMargin;

        return new FullPanelScaleLayout(
            normalizedRequested,
            maxFit,
            effectiveScale,
            hMargin,
            topMargin,
            bottomMargin,
            windowWidth,
            windowHeight);
    }

    internal static double ComputeSignedScaleDelta(string edge, double dx, double dy, double baseWidth, double baseHeight)
    {
        double w = Math.Max(60.0, double.IsFinite(baseWidth) ? baseWidth : 636.0);
        double h = Math.Max(40.0, double.IsFinite(baseHeight) ? baseHeight : 224.0);
        double sx = double.IsFinite(dx) ? dx / w : 0.0;
        double sy = double.IsFinite(dy) ? dy / h : 0.0;

        return edge switch
        {
            "Right" => sx,
            "Left" => -sx,
            "Bottom" => sy,
            "Top" => -sy,
            "BottomRight" => (sx + sy) * 0.5,
            "TopLeft" => (-sx - sy) * 0.5,
            "TopRight" => (sx - sy) * 0.5,
            "BottomLeft" => (-sx + sy) * 0.5,
            _ => 0.0
        };
    }

    internal static (double Scale, bool SnappedToDefault) ComputeDraggedScale(
        double startScale,
        string edge,
        double dx,
        double dy,
        double baseWidth,
        double baseHeight,
        double maxFitScale)
    {
        double safeStart = double.IsFinite(startScale) && startScale > 0
            ? startScale
            : FullPanelPresentationSettings.DefaultPanelScale;
        double upperBound = double.IsFinite(maxFitScale) && maxFitScale > 0
            ? Math.Clamp(maxFitScale, MinimumFitScale, FullPanelPresentationSettings.MaximumPanelScale)
            : FullPanelPresentationSettings.MaximumPanelScale;
        double lowerBound = Math.Min(FullPanelPresentationSettings.MinimumPanelScale, upperBound);

        double delta = ComputeSignedScaleDelta(edge, dx, dy, baseWidth, baseHeight);
        double clamped = Math.Clamp(safeStart + delta, lowerBound, upperBound);

        // Magnetic 100% detent [0.985, 1.015] so users can effortlessly return to crisp native 1:1 scale.
        if (upperBound >= FullPanelPresentationSettings.DefaultPanelScale &&
            lowerBound <= FullPanelPresentationSettings.DefaultPanelScale &&
            Math.Abs(clamped - FullPanelPresentationSettings.DefaultPanelScale) <= MagneticDetentTolerance)
        {
            return (FullPanelPresentationSettings.DefaultPanelScale, true);
        }

        return (clamped, false);
    }

    /// <summary>轻欠阻尼光学物理弹簧曲线（ζ ≈ 0.78，带细腻玻璃阻尼回弹并在 t=1 精确收敛）。/ Lightly-underdamped physical spring progression converging cleanly to 1.0 at t=1.</summary>
    internal static double EvaluateResetSpringProgress(double normalizedTime) =>
        OpticalResizeVisualPolicy.EvaluateOpticalSpringProgress(normalizedTime);

    internal static double EvaluateResetScale(double fromScale, double targetScale, double normalizedTime)
    {
        double progress = EvaluateResetSpringProgress(normalizedTime);
        double candidate = fromScale + (targetScale - fromScale) * progress;
        return Math.Clamp(candidate, FullPanelPresentationSettings.MinimumPanelScale, FullPanelPresentationSettings.MaximumPanelScale);
    }

    internal static double ComputeGaugeFillWidth(double scale)
    {
        double safeScale = double.IsFinite(scale) ? scale : FullPanelPresentationSettings.DefaultPanelScale;
        double span = FullPanelPresentationSettings.MaximumPanelScale - FullPanelPresentationSettings.MinimumPanelScale;
        double ratio = Math.Clamp((safeScale - FullPanelPresentationSettings.MinimumPanelScale) / span, 0.0, 1.0);
        return Math.Max(GaugeMinimumFillWidth, Math.Round(GaugeTrackWidth * ratio, 1));
    }
}

public partial class TaskbarFullPanelWindow
{
    private static readonly string[] AllResizeEdges =
    [
        "Top", "Bottom", "Left", "Right",
        "TopLeft", "TopRight", "BottomLeft", "BottomRight"
    ];

    private static readonly CubicEase ResizeEaseOut = CreateFrozenResizeEaseOut();
    private static readonly SolidColorBrush DarkResizeBadgeBg = CreateFrozenBrush(Color.FromArgb(0xDC, 0x12, 0x16, 0x20));
    private static readonly SolidColorBrush LightResizeBadgeBg = CreateFrozenBrush(Color.FromArgb(0xEA, 0xF8, 0xFA, 0xFE));
    private static readonly SolidColorBrush DarkResizeGaugeTrack = CreateFrozenBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush LightResizeGaugeTrack = CreateFrozenBrush(Color.FromArgb(0x20, 0x18, 0x1C, 0x24));

    private double _activePanelScale = FullPanelPresentationSettings.DefaultPanelScale;
    private double _effectivePanelScale = FullPanelPresentationSettings.DefaultPanelScale;
    private bool _isResizing;
    private FrameworkElement? _activeResizeGrip;
    private string _activeResizeEdge = string.Empty;
    private string _hoveredResizeEdge = string.Empty;
    private Point _resizeStartScreenDip;
    private double _resizeStartScale = FullPanelPresentationSettings.DefaultPanelScale;
    private double _resizeOriginalPersistedScale = FullPanelPresentationSettings.DefaultPanelScale;
    private bool _resizeWasAtDefaultDetent = true;
    private long _lastLiveResizeCommitTicks;
    private double _pendingLiveResizeScale = double.NaN;
    private bool _isSpringResetting;
    private long _springResetStartTicks;
    private double _springResetFromScale = FullPanelPresentationSettings.DefaultPanelScale;
    private double _springResetTargetScale = FullPanelPresentationSettings.DefaultPanelScale;
    private DispatcherTimer? _resizeBadgeHideTimer;
    private int _resizeBadgeVersion;
    private int _resizeDetentFlashVersion;
    private bool _resizeBadgeVisible;
    private int _lastResizeBadgePercent = -1;
    private bool _resizeCursorsApplied;
    private PanelColorFieldPolicy.ColorFieldPalette? _lastOpticalResizeField;
    private OpticalResizePalette _opticalResizePalette;
    private RadialGradientBrush? _panelOpticalOuterSpotlight;
    private RadialGradientBrush? _panelOpticalInnerSpotlight;

    private static CubicEase CreateFrozenResizeEaseOut()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        RefreshPanelResizeCursors();
    }

    private void EnsurePanelResizeCursors()
    {
        if (_resizeCursorsApplied)
            return;
        RefreshPanelResizeCursors();
    }

    private void RefreshPanelResizeCursors()
    {
        _resizeCursorsApplied = true;
        LuxuryResizeCursorFactory.ApplyToGrips(
            this,
            PanelResizeGripTop,
            PanelResizeGripBottom,
            PanelResizeGripLeft,
            PanelResizeGripRight,
            PanelResizeGripTopLeft,
            PanelResizeGripTopRight,
            PanelResizeGripBottomLeft,
            PanelResizeGripBottomRight);
    }

    private double GetSourceFollowStripExtraHeight() =>
        SourceFollowStrip is { Visibility: Visibility.Visible }
            ? (SourceFollowStrip.ActualHeight > 0 ? SourceFollowStrip.ActualHeight : SourceFollowStrip.DesiredSize.Height) + 8.0
            : 0.0;

    private Point GetResizeScreenCursorDip()
    {
        if (!NativeMethods.GetCursorPos(out var raw))
            return new Point(0, 0);

        var dpi = VisualTreeHelper.GetDpi(this);
        double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
        return new Point(raw.X / scaleX, raw.Y / scaleY);
    }

    private (UIElement? Cue, ScaleTransform? Scale) ResolveResizeCue(string edge) => edge switch
    {
        "Top" => (PanelResizeBarTop, PanelResizeBarTopScale),
        "Bottom" => (PanelResizeBarBottom, PanelResizeBarBottomScale),
        "Left" => (PanelResizeBarLeft, PanelResizeBarLeftScale),
        "Right" => (PanelResizeBarRight, PanelResizeBarRightScale),
        "TopLeft" => (PanelResizeArcTopLeft, PanelResizeArcTopLeftScale),
        "TopRight" => (PanelResizeArcTopRight, PanelResizeArcTopRightScale),
        "BottomLeft" => (PanelResizeArcBottomLeft, PanelResizeArcBottomLeftScale),
        "BottomRight" => (PanelResizeArcBottomRight, PanelResizeArcBottomRightScale),
        _ => (null, null)
    };

    private void SyncPanelResizeOpticalBrushes(bool force = false)
    {
        if (!force && _lastOpticalResizeField.HasValue && _lastOpticalResizeField.Value == _activeColorField)
            return;

        _lastOpticalResizeField = _activeColorField;
        bool forceDarkGlass = PanelPreferences.VisualTheme is PlayerVisualTheme.Aurora or PlayerVisualTheme.Caustics;
        var palette = OpticalResizeVisualPolicy.ResolvePalette(_activeColorField, forceDarkGlass);
        _opticalResizePalette = palette;

        if (PanelResizeActiveRimGlow is not null)
            PanelResizeActiveRimGlow.BorderBrush = OpticalResizeVisualPolicy.CreatePerimeterRimBrush(palette);

        if (PanelResizeDetentFlashRim is not null)
        {
            PanelResizeDetentFlashRim.BorderBrush = OpticalResizeVisualPolicy.CreateTaperedFiligreeBrush(
                "TopLeft", palette.DetentFlashCore, palette.DetentFlashWing);
        }

        _panelOpticalOuterSpotlight = OpticalResizeVisualPolicy.CreateMutableSpotlightBrush(
            palette.OuterHaloCore, palette.SpotlightEdge, palette.OuterHaloEdge, radiusX: 0.28, radiusY: 0.42);
        _panelOpticalInnerSpotlight = OpticalResizeVisualPolicy.CreateMutableSpotlightBrush(
            palette.SpotlightCore, palette.SpotlightMid, palette.SpotlightEdge, radiusX: 0.22, radiusY: 0.34);

        if (PanelResizeOpticalOuterHalo is not null)
            PanelResizeOpticalOuterHalo.BorderBrush = _panelOpticalOuterSpotlight;
        if (PanelResizeOpticalInnerEdge is not null)
            PanelResizeOpticalInnerEdge.BorderBrush = _panelOpticalInnerSpotlight;

        ApplyTaperedPathBrush(PanelResizeArcTopLeft, "TopLeft", palette);
        ApplyTaperedPathBrush(PanelResizeArcTopRight, "TopRight", palette);
        ApplyTaperedPathBrush(PanelResizeArcBottomLeft, "BottomLeft", palette);
        ApplyTaperedPathBrush(PanelResizeArcBottomRight, "BottomRight", palette);

        ApplyTaperedBarBrush(PanelResizeBarTop, "Top", palette);
        ApplyTaperedBarBrush(PanelResizeBarBottom, "Bottom", palette);
        ApplyTaperedBarBrush(PanelResizeBarLeft, "Left", palette);
        ApplyTaperedBarBrush(PanelResizeBarRight, "Right", palette);
    }

    private static void ApplyTaperedPathBrush(Path? path, string edge, OpticalResizePalette palette)
    {
        if (path is not null)
            path.Stroke = OpticalResizeVisualPolicy.CreateTaperedFiligreeBrush(edge, palette.FiligreePeak, palette.FiligreeWing);
    }

    private static void ApplyTaperedBarBrush(Border? bar, string edge, OpticalResizePalette palette)
    {
        if (bar is not null)
            bar.Background = OpticalResizeVisualPolicy.CreateTaperedFiligreeBrush(edge, palette.FiligreePeak, palette.FiligreeWing);
    }

    private void UpdatePanelOpticalSpotlight(MouseEventArgs? e, string edge, bool activeDrag)
    {
        SyncPanelResizeOpticalBrushes();
        if (_panelOpticalOuterSpotlight is null || _panelOpticalInnerSpotlight is null || HeroDeck is null)
            return;

        double w = HeroDeck.ActualWidth > 1 ? HeroDeck.ActualWidth : (HeroDeck.Width > 1 ? HeroDeck.Width : 636.0);
        double h = HeroDeck.ActualHeight > 1 ? HeroDeck.ActualHeight : (HeroDeck.Height > 1 ? HeroDeck.Height : 224.0);
        Point localPos = e is not null ? e.GetPosition(HeroDeck) : DefaultPointForEdge(edge, w, h);
        Point uv = OpticalResizeVisualPolicy.NormalizePointerToPerimeter(localPos, w, h, edge);

        _panelOpticalOuterSpotlight.Center = uv;
        _panelOpticalOuterSpotlight.GradientOrigin = uv;
        _panelOpticalInnerSpotlight.Center = uv;
        _panelOpticalInnerSpotlight.GradientOrigin = uv;

        _panelOpticalOuterSpotlight.RadiusX = activeDrag ? 0.44 : 0.26;
        _panelOpticalOuterSpotlight.RadiusY = activeDrag ? 0.62 : 0.40;
        _panelOpticalInnerSpotlight.RadiusX = activeDrag ? 0.36 : 0.20;
        _panelOpticalInnerSpotlight.RadiusY = activeDrag ? 0.52 : 0.32;
    }

    private static Point DefaultPointForEdge(string edge, double w, double h) => edge switch
    {
        "Top" => new Point(w * 0.5, 0),
        "Bottom" => new Point(w * 0.5, h),
        "Left" => new Point(0, h * 0.5),
        "Right" => new Point(w, h * 0.5),
        "TopLeft" => new Point(0, 0),
        "TopRight" => new Point(w, 0),
        "BottomLeft" => new Point(0, h),
        "BottomRight" => new Point(w, h),
        _ => new Point(w * 0.5, h * 0.5)
    };

    private void SetPanelOpticalSpotlightOpacity(double outerTarget, double innerTarget, double durationMs, bool? forceAnimate = null)
    {
        bool animate = forceAnimate ?? (IsVisible && !_isClosing && ResolvePanelMotion().UseTransitions);
        var dur = TimeSpan.FromMilliseconds(durationMs);
        if (PanelResizeOpticalOuterHalo is not null)
            GlassControlMotion.Animate(PanelResizeOpticalOuterHalo, OpacityProperty, outerTarget, dur, animate, easing: ResizeEaseOut);
        if (PanelResizeOpticalInnerEdge is not null)
            GlassControlMotion.Animate(PanelResizeOpticalInnerEdge, OpacityProperty, innerTarget, dur, animate, easing: ResizeEaseOut);
    }

    private void TriggerPanelDetentRimFlash()
    {
        if (PanelResizeDetentFlashRim is null || _isClosing || !IsVisible || !ResolvePanelMotion().UseTransitions)
            return;

        SyncPanelResizeOpticalBrushes();
        int version = ++_resizeDetentFlashVersion;
        GlassControlMotion.Cancel(PanelResizeDetentFlashRim, OpacityProperty);
        PanelResizeDetentFlashRim.Opacity = 0.0;
        GlassControlMotion.Animate(
            PanelResizeDetentFlashRim,
            OpacityProperty,
            0.92,
            TimeSpan.FromMilliseconds(75),
            true,
            easing: ResizeEaseOut,
            completed: () =>
            {
                if (!_isClosing && _resizeDetentFlashVersion == version && PanelResizeDetentFlashRim is not null)
                    GlassControlMotion.Animate(PanelResizeDetentFlashRim, OpacityProperty, 0.0, TimeSpan.FromMilliseconds(220), true, easing: ResizeEaseOut);
            });
    }

    private void AnimateResizeCue(string edge, double targetOpacity, double targetScale, double durationMs, bool? forceAnimate = null)
    {
        var (cue, scale) = ResolveResizeCue(edge);
        if (cue is null || scale is null)
            return;

        bool animate = forceAnimate ?? (IsVisible && !_isClosing && ResolvePanelMotion().UseTransitions);
        var duration = TimeSpan.FromMilliseconds(durationMs);
        GlassControlMotion.Animate(cue, OpacityProperty, targetOpacity, duration, animate, easing: ResizeEaseOut);
        GlassControlMotion.Animate(scale, ScaleTransform.ScaleXProperty, targetScale, duration, animate, easing: ResizeEaseOut);
        GlassControlMotion.Animate(scale, ScaleTransform.ScaleYProperty, targetScale, duration, animate, easing: ResizeEaseOut);
    }

    private void ResetOtherResizeCues(string? activeEdge, bool animate)
    {
        foreach (string edge in AllResizeEdges)
        {
            if (activeEdge is not null && string.Equals(edge, activeEdge, StringComparison.Ordinal))
                continue;
            AnimateResizeCue(edge, 0.0, 0.90, 160, forceAnimate: animate);
        }
    }

    private void SetPanelResizeRimGlow(double targetOpacity, double durationMs, bool? forceAnimate = null)
    {
        if (PanelResizeActiveRimGlow is null)
            return;

        bool animate = forceAnimate ?? (IsVisible && !_isClosing && ResolvePanelMotion().UseTransitions);
        GlassControlMotion.Animate(
            PanelResizeActiveRimGlow,
            OpacityProperty,
            targetOpacity,
            TimeSpan.FromMilliseconds(durationMs),
            animate,
            easing: ResizeEaseOut);
    }

    private void SyncPanelResizeBadgePosition()
    {
        if (PanelResizeScaleBadge is null)
            return;

        bool compact = PanelPreferences.Compact || (HeroDeck is not null && HeroDeck.Width > 1 && HeroDeck.Width < 460);
        if (compact)
        {
            PanelResizeScaleBadge.HorizontalAlignment = HorizontalAlignment.Center;
            PanelResizeScaleBadge.VerticalAlignment = VerticalAlignment.Top;
            PanelResizeScaleBadge.Margin = new Thickness(0, 10, 0, 0);
        }
        else
        {
            // Aligned on the exact vertical centerline of PanelMoreButton (Margin=0,12,16,0, H=28) in open upper-right gallery space.
            PanelResizeScaleBadge.HorizontalAlignment = HorizontalAlignment.Right;
            PanelResizeScaleBadge.VerticalAlignment = VerticalAlignment.Top;
            PanelResizeScaleBadge.Margin = new Thickness(0, 14, 50, 0);
        }
    }

    private void SyncPanelResizeBadgeSurface()
    {
        if (PanelResizeScaleBadge is null || PanelResizeScaleGaugeBg is null)
            return;

        SyncPanelResizeOpticalBrushes();
        SyncPanelResizeBadgePosition();

        bool light = _opticalResizePalette.IsLightSurface;
        PanelResizeScaleBadge.Background = light ? LightResizeBadgeBg : DarkResizeBadgeBg;
        PanelResizeScaleBadge.BorderBrush = OpticalResizeVisualPolicy.CreatePillSpecularBorderBrush(light, _opticalResizePalette.LuminousAccent);
        PanelResizeScaleGaugeBg.Background = light ? LightResizeGaugeTrack : DarkResizeGaugeTrack;
    }

    private void ShowPanelResizeScaleBadge(double scale, bool pulseDetent = false)
    {
        if (PanelResizeScaleBadge is null || PanelResizeScaleBadgeText is null || PanelResizeScaleGaugeFill is null)
            return;

        _resizeBadgeHideTimer?.Stop();
        SyncPanelResizeBadgeSurface();

        int percent = (int)Math.Round(scale * 100.0);
        if (percent != _lastResizeBadgePercent)
        {
            _lastResizeBadgePercent = percent;
            PanelResizeScaleBadgeText.Text = string.Format(CultureInfo.InvariantCulture, "{0}%", percent);
        }

        bool atDefault = Math.Abs(scale - FullPanelPresentationSettings.DefaultPanelScale) < 0.002;
        PanelResizeScaleBadgeText.FontWeight = atDefault ? FontWeights.Bold : FontWeights.SemiBold;
        PanelResizeScaleGaugeFill.Width = FullPanelResizePolicy.ComputeGaugeFillWidth(scale);
        PanelResizeScaleGaugeFill.Background = CreateFrozenBrush(_opticalResizePalette.GaugeFill);

        if (PanelResizeScaleGaugeHomeTick is not null)
        {
            PanelResizeScaleGaugeHomeTick.Background = atDefault
                ? CreateFrozenBrush(_opticalResizePalette.DetentHomeTick)
                : (Brush?)TryFindResource("HiFiDockInkStrongBrush") ?? Brushes.White;
            PanelResizeScaleGaugeHomeTick.Opacity = atDefault ? 1.0 : 0.48;
        }

        bool animate = IsVisible && !_isClosing && ResolvePanelMotion().UseTransitions;
        if (!_resizeBadgeVisible)
        {
            _resizeBadgeVisible = true;
            _resizeBadgeVersion++;
            PanelResizeScaleBadge.Visibility = Visibility.Visible;
            if (animate)
            {
                if (PanelResizeScaleBadge.Opacity < 0.05)
                {
                    PanelResizeScaleBadgeScale.ScaleX = 0.92;
                    PanelResizeScaleBadgeScale.ScaleY = 0.92;
                    PanelResizeScaleBadgeShift.Y = 4.0;
                }
                var enterDur = TimeSpan.FromMilliseconds(160);
                GlassControlMotion.Animate(PanelResizeScaleBadge, OpacityProperty, 1.0, enterDur, true, easing: ResizeEaseOut);
                GlassControlMotion.Animate(PanelResizeScaleBadgeScale, ScaleTransform.ScaleXProperty, 1.0, enterDur, true, easing: ResizeEaseOut);
                GlassControlMotion.Animate(PanelResizeScaleBadgeScale, ScaleTransform.ScaleYProperty, 1.0, enterDur, true, easing: ResizeEaseOut);
                GlassControlMotion.Animate(PanelResizeScaleBadgeShift, TranslateTransform.YProperty, 0.0, enterDur, true, easing: ResizeEaseOut);
            }
            else
            {
                GlassControlMotion.Cancel(PanelResizeScaleBadge, OpacityProperty);
                GlassControlMotion.Cancel(PanelResizeScaleBadgeScale, ScaleTransform.ScaleXProperty);
                GlassControlMotion.Cancel(PanelResizeScaleBadgeScale, ScaleTransform.ScaleYProperty);
                GlassControlMotion.Cancel(PanelResizeScaleBadgeShift, TranslateTransform.YProperty);
                PanelResizeScaleBadge.Opacity = 1.0;
                PanelResizeScaleBadgeScale.ScaleX = 1.0;
                PanelResizeScaleBadgeScale.ScaleY = 1.0;
                PanelResizeScaleBadgeShift.Y = 0.0;
            }
        }

        if (pulseDetent && animate)
        {
            PulsePanelResizeScaleBadgeDetent();
            TriggerPanelDetentRimFlash();
        }
    }

    private void PulsePanelResizeScaleBadgeDetent()
    {
        if (PanelResizeScaleBadgeScale is null || _isClosing || !IsVisible)
            return;

        int version = _resizeBadgeVersion;
        var upDur = TimeSpan.FromMilliseconds(72);
        var downDur = TimeSpan.FromMilliseconds(128);
        GlassControlMotion.Animate(PanelResizeScaleBadgeScale, ScaleTransform.ScaleXProperty, 1.06, upDur, true, easing: ResizeEaseOut, completed: () =>
        {
            if (!_isClosing && _resizeBadgeVisible && _resizeBadgeVersion == version)
                GlassControlMotion.Animate(PanelResizeScaleBadgeScale, ScaleTransform.ScaleXProperty, 1.0, downDur, true, easing: ResizeEaseOut);
        });
        GlassControlMotion.Animate(PanelResizeScaleBadgeScale, ScaleTransform.ScaleYProperty, 1.06, upDur, true, easing: ResizeEaseOut, completed: () =>
        {
            if (!_isClosing && _resizeBadgeVisible && _resizeBadgeVersion == version)
                GlassControlMotion.Animate(PanelResizeScaleBadgeScale, ScaleTransform.ScaleYProperty, 1.0, downDur, true, easing: ResizeEaseOut);
        });
    }

    private void SchedulePanelResizeBadgeHide()
    {
        if (PanelResizeScaleBadge is null || !_resizeBadgeVisible)
            return;

        if (_resizeBadgeHideTimer is null)
        {
            _resizeBadgeHideTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(380)
            };
            _resizeBadgeHideTimer.Tick += ResizeBadgeHideTimer_Tick;
        }

        _resizeBadgeHideTimer.Stop();
        _resizeBadgeHideTimer.Start();
    }

    private void ResizeBadgeHideTimer_Tick(object? sender, EventArgs e)
    {
        _resizeBadgeHideTimer?.Stop();
        if (_isResizing || _isSpringResetting)
            return;

        HidePanelResizeScaleBadge(animate: IsVisible && !_isClosing && ResolvePanelMotion().UseTransitions);
    }

    private void HidePanelResizeScaleBadge(bool animate)
    {
        _resizeBadgeHideTimer?.Stop();
        _resizeBadgeVisible = false;
        int version = ++_resizeBadgeVersion;

        if (PanelResizeScaleBadge is null)
            return;

        if (!animate)
        {
            GlassControlMotion.Cancel(PanelResizeScaleBadge, OpacityProperty);
            GlassControlMotion.Cancel(PanelResizeScaleBadgeScale, ScaleTransform.ScaleXProperty);
            GlassControlMotion.Cancel(PanelResizeScaleBadgeScale, ScaleTransform.ScaleYProperty);
            GlassControlMotion.Cancel(PanelResizeScaleBadgeShift, TranslateTransform.YProperty);
            PanelResizeScaleBadge.Opacity = 0.0;
            PanelResizeScaleBadgeScale.ScaleX = 0.92;
            PanelResizeScaleBadgeScale.ScaleY = 0.92;
            PanelResizeScaleBadgeShift.Y = 4.0;
            PanelResizeScaleBadge.Visibility = Visibility.Collapsed;
            return;
        }

        var exitDur = TimeSpan.FromMilliseconds(180);
        GlassControlMotion.Animate(PanelResizeScaleBadgeScale, ScaleTransform.ScaleXProperty, 0.95, exitDur, true, easing: ResizeEaseOut);
        GlassControlMotion.Animate(PanelResizeScaleBadgeScale, ScaleTransform.ScaleYProperty, 0.95, exitDur, true, easing: ResizeEaseOut);
        GlassControlMotion.Animate(PanelResizeScaleBadge, OpacityProperty, 0.0, exitDur, true, easing: ResizeEaseOut, completed: () =>
        {
            if (!_resizeBadgeVisible && _resizeBadgeVersion == version && PanelResizeScaleBadge is not null)
            {
                PanelResizeScaleBadge.Visibility = Visibility.Collapsed;
                PanelResizeScaleBadgeScale.ScaleX = 0.92;
                PanelResizeScaleBadgeScale.ScaleY = 0.92;
                PanelResizeScaleBadgeShift.Y = 4.0;
            }
        });
    }

    private void ApplyPanelLiveScale(double requestedScale)
    {
        if (HeroDeck is null || PanelRoot is null || WorkAreaScale is null)
            return;

        EnsurePanelResizeCursors();
        double cardWidth = HeroDeck.Width > 0 ? HeroDeck.Width : 636.0;
        double cardHeight = HeroDeck.Height > 0 ? HeroDeck.Height : 224.0;
        var layout = FullPanelResizePolicy.ResolveLayout(
            cardWidth,
            cardHeight,
            GetSourceFollowStripExtraHeight(),
            requestedScale,
            _panelWorkArea);

        _activePanelScale = layout.RequestedScale;
        _effectivePanelScale = layout.EffectiveScale;

        PanelRoot.Margin = new Thickness(layout.MarginHorizontal, layout.MarginTop, layout.MarginHorizontal, layout.MarginBottom);
        WorkAreaScale.ScaleX = layout.EffectiveScale;
        WorkAreaScale.ScaleY = layout.EffectiveScale;
        Width = layout.WindowWidth;

        UpdateLayout();
        RepositionPanelAfterResize();
    }

    private void RepositionPanelAfterResize()
    {
        if (!IsVisible || _isClosing)
            return;

        if (_anchor is { } anchor && _targetMonitorDeviceId is { } monitor)
        {
            PositionNear(anchor, monitor);
            return;
        }

        var work = SystemParameters.WorkArea;
        if (work.Width > 0 && work.Height > 0 && double.IsFinite(Left) && double.IsFinite(Top))
        {
            double winW = ActualWidth > 0 ? ActualWidth : Width;
            double winH = ActualHeight > 0 ? ActualHeight : Height;
            Left = Math.Clamp(Left, work.Left, Math.Max(work.Left, work.Right - winW));
            Top = Math.Clamp(Top, work.Top, Math.Max(work.Top, work.Bottom - winH));
        }
    }

    private void PersistPanelScale(double scale)
    {
        if (_isClosing || _preferencesDisposed)
            return;

        double rounded = Math.Round(
            Math.Clamp(scale, FullPanelPresentationSettings.MinimumPanelScale, FullPanelPresentationSettings.MaximumPanelScale),
            3);
        var current = PanelPreferences;
        if (Math.Abs(current.PanelScale - rounded) < 0.0005)
            return;

        var updated = (current with { PanelScale = rounded }).Normalize();
        _lastPanelPreferences = updated;
        SettingsManager.SetFullPanelPresentationSettings(updated);
    }

    private void PanelResizeGrip_MouseEnter(object sender, MouseEventArgs e)
    {
        EnsurePanelResizeCursors();
        if (_isClosing || _isResizing || _isSpringResetting)
            return;

        if (sender is FrameworkElement { Tag: string edge })
        {
            _hoveredResizeEdge = edge;
            SyncPanelResizeOpticalBrushes();
            UpdatePanelOpticalSpotlight(e, edge, activeDrag: false);
            AnimateResizeCue(edge, targetOpacity: 0.86, targetScale: 1.0, durationMs: 140);
            SetPanelOpticalSpotlightOpacity(outerTarget: 0.65, innerTarget: 0.92, durationMs: 150);
        }
    }

    private void PanelResizeGrip_MouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string edge })
            return;

        if (string.Equals(_hoveredResizeEdge, edge, StringComparison.Ordinal))
            _hoveredResizeEdge = string.Empty;

        if (_isResizing && ReferenceEquals(sender, _activeResizeGrip))
            return;

        AnimateResizeCue(edge, targetOpacity: 0.0, targetScale: 0.90, durationMs: 180);
        if (string.IsNullOrEmpty(_hoveredResizeEdge) && !_isResizing && !_isSpringResetting)
            SetPanelOpticalSpotlightOpacity(outerTarget: 0.0, innerTarget: 0.0, durationMs: 200);
    }

    private void PanelResizeGrip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        EnsurePanelResizeCursors();
        if (_isClosing || sender is not FrameworkElement grip || grip.Tag is not string edge)
            return;

        e.Handled = true;
        if (AudioFlyoutPopup is not null) AudioFlyoutPopup.IsOpen = false;
        if (MelodyHoverHintButton?.ContextMenu?.IsOpen == true) MelodyHoverHintButton.ContextMenu.IsOpen = false;

        if (e.ClickCount >= 2)
        {
            BeginPanelScaleSpringReset();
            return;
        }

        StopPanelScaleSpringReset();

        _isResizing = true;
        _activeResizeGrip = grip;
        _activeResizeEdge = edge;
        _hoveredResizeEdge = edge;
        _resizeStartScreenDip = GetResizeScreenCursorDip();
        _resizeStartScale = _effectivePanelScale;
        _resizeOriginalPersistedScale = _activePanelScale;
        _resizeWasAtDefaultDetent = Math.Abs(_effectivePanelScale - FullPanelPresentationSettings.DefaultPanelScale) < 0.002;
        _lastLiveResizeCommitTicks = 0;
        _pendingLiveResizeScale = double.NaN;

        grip.CaptureMouse();
        SyncPanelResizeOpticalBrushes();
        UpdatePanelOpticalSpotlight(e, edge, activeDrag: true);
        ResetOtherResizeCues(edge, animate: ResolvePanelMotion().UseTransitions);
        AnimateResizeCue(edge, targetOpacity: 1.0, targetScale: 1.06, durationMs: 110);
        SetPanelOpticalSpotlightOpacity(outerTarget: 0.88, innerTarget: 1.0, durationMs: 120);
        SetPanelResizeRimGlow(targetOpacity: 0.56, durationMs: 150);
        ShowPanelResizeScaleBadge(_effectivePanelScale, pulseDetent: false);
    }

    private void PanelResizeGrip_MouseMove(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string hoverEdge } && !_isResizing)
        {
            // Live pointer-tracking conformal rim spotlight while gliding along the beveled glass edge.
            if (!_isClosing && !_isSpringResetting)
                UpdatePanelOpticalSpotlight(e, hoverEdge, activeDrag: false);
            return;
        }

        if (!_isResizing || !ReferenceEquals(sender, _activeResizeGrip))
            return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            FinishActivePanelResize(persist: true);
            return;
        }

        UpdatePanelOpticalSpotlight(e, _activeResizeEdge, activeDrag: true);

        Point cursor = GetResizeScreenCursorDip();
        double dx = cursor.X - _resizeStartScreenDip.X;
        double dy = cursor.Y - _resizeStartScreenDip.Y;
        double baseW = HeroDeck.Width > 0 ? HeroDeck.Width : 636.0;
        double baseH = HeroDeck.Height > 0 ? HeroDeck.Height : 224.0;
        double maxFit = FullPanelResizePolicy.ComputeMaxFitScale(baseW, baseH, GetSourceFollowStripExtraHeight(), _panelWorkArea);

        var (targetScale, snappedToDefault) = FullPanelResizePolicy.ComputeDraggedScale(
            _resizeStartScale,
            _activeResizeEdge,
            dx,
            dy,
            baseW,
            baseH,
            maxFit);

        bool enteredDetent = snappedToDefault && !_resizeWasAtDefaultDetent;
        _resizeWasAtDefaultDetent = snappedToDefault;
        _pendingLiveResizeScale = targetScale;

        if (Math.Abs(targetScale - _effectivePanelScale) < 0.001 && !enteredDetent)
            return;

        // Frame-cadence throttle (~60Hz) prevents raw 1000Hz mouse polling from churning dozens of D3D9Ex layered render targets.
        long nowTicks = Stopwatch.GetTimestamp();
        if (!enteredDetent &&
            _lastLiveResizeCommitTicks != 0 &&
            Stopwatch.GetElapsedTime(_lastLiveResizeCommitTicks, nowTicks).TotalMilliseconds < OpticalResizeVisualPolicy.LiveResizeFrameThrottleMs)
        {
            ShowPanelResizeScaleBadge(targetScale, pulseDetent: false);
            return;
        }

        _lastLiveResizeCommitTicks = nowTicks;
        _pendingLiveResizeScale = double.NaN;
        ApplyPanelLiveScale(targetScale);
        ShowPanelResizeScaleBadge(_effectivePanelScale, pulseDetent: enteredDetent);
    }

    private void PanelResizeGrip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isResizing)
            return;

        e.Handled = true;
        FinishActivePanelResize(persist: true);
    }

    private void PanelResizeGrip_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_isResizing)
            return;

        FinishActivePanelResize(persist: true);
    }

    private void CancelActivePanelResize(bool restoreStartScale = true)
    {
        if (!_isResizing)
            return;

        double original = _resizeOriginalPersistedScale;
        FinishActivePanelResize(persist: false);
        if (restoreStartScale && !_isClosing)
        {
            ApplyPanelLiveScale(original);
            ShowPanelResizeScaleBadge(_effectivePanelScale, pulseDetent: false);
            SchedulePanelResizeBadgeHide();
        }
    }

    private void FinishActivePanelResize(bool persist)
    {
        bool wasResizing = _isResizing;
        var grip = _activeResizeGrip;
        string edge = _activeResizeEdge;
        double startScale = _resizeStartScale;
        double pendingScale = _pendingLiveResizeScale;

        _isResizing = false;
        _activeResizeGrip = null;
        _activeResizeEdge = string.Empty;
        _pendingLiveResizeScale = double.NaN;

        if (grip is { IsMouseCaptured: true })
            grip.ReleaseMouseCapture();

        if (wasResizing && persist && !_isClosing && double.IsFinite(pendingScale) && Math.Abs(pendingScale - _effectivePanelScale) >= 0.001)
        {
            ApplyPanelLiveScale(pendingScale);
            ShowPanelResizeScaleBadge(_effectivePanelScale, pulseDetent: false);
        }

        SetPanelResizeRimGlow(targetOpacity: 0.0, durationMs: 200);
        if (!string.IsNullOrEmpty(edge))
        {
            if (grip is { IsMouseOver: true } && !_isClosing)
            {
                AnimateResizeCue(edge, targetOpacity: 0.86, targetScale: 1.0, durationMs: 160);
                SetPanelOpticalSpotlightOpacity(outerTarget: 0.65, innerTarget: 0.92, durationMs: 180);
            }
            else
            {
                AnimateResizeCue(edge, targetOpacity: 0.0, targetScale: 0.90, durationMs: 180);
                SetPanelOpticalSpotlightOpacity(outerTarget: 0.0, innerTarget: 0.0, durationMs: 200);
            }
        }
        else
        {
            SetPanelOpticalSpotlightOpacity(outerTarget: 0.0, innerTarget: 0.0, durationMs: 200);
        }

        if (_resizeBadgeVisible && !_isClosing)
            SchedulePanelResizeBadgeHide();

        if (!wasResizing || !persist || _isClosing)
            return;

        if (Math.Abs(_effectivePanelScale - startScale) >= 0.001)
            PersistPanelScale(_activePanelScale);
    }

    private void BeginPanelScaleSpringReset()
    {
        if (_isClosing)
            return;

        if (_isResizing)
            FinishActivePanelResize(persist: false);
        StopPanelScaleSpringReset();

        double baseW = HeroDeck.Width > 0 ? HeroDeck.Width : 636.0;
        double baseH = HeroDeck.Height > 0 ? HeroDeck.Height : 224.0;
        double maxFit = FullPanelResizePolicy.ComputeMaxFitScale(baseW, baseH, GetSourceFollowStripExtraHeight(), _panelWorkArea);
        double targetEffective = Math.Min(FullPanelPresentationSettings.DefaultPanelScale, maxFit);

        if (Math.Abs(_effectivePanelScale - targetEffective) < 0.001)
        {
            PersistPanelScale(FullPanelPresentationSettings.DefaultPanelScale);
            ShowPanelResizeScaleBadge(_effectivePanelScale, pulseDetent: true);
            SchedulePanelResizeBadgeHide();
            return;
        }

        var motion = ResolvePanelMotion();
        if (!motion.UseTransitions || !IsVisible)
        {
            ApplyPanelLiveScale(FullPanelPresentationSettings.DefaultPanelScale);
            PersistPanelScale(FullPanelPresentationSettings.DefaultPanelScale);
            ShowPanelResizeScaleBadge(_effectivePanelScale, pulseDetent: false);
            SchedulePanelResizeBadgeHide();
            return;
        }

        _isSpringResetting = true;
        _springResetStartTicks = Stopwatch.GetTimestamp();
        _springResetFromScale = _effectivePanelScale;
        _springResetTargetScale = targetEffective;

        SyncPanelResizeOpticalBrushes();
        SetPanelResizeRimGlow(targetOpacity: 0.50, durationMs: 120);
        ShowPanelResizeScaleBadge(_effectivePanelScale, pulseDetent: false);
        CompositionTarget.Rendering += OnPanelResizeSpringResetTick;
    }

    private void OnPanelResizeSpringResetTick(object? sender, EventArgs e)
    {
        if (!_isSpringResetting || _isClosing || _surfaceDisposed || !IsVisible)
        {
            StopPanelScaleSpringReset();
            return;
        }

        double elapsedMs = Stopwatch.GetElapsedTime(_springResetStartTicks).TotalMilliseconds;
        double normalized = elapsedMs / FullPanelResizePolicy.SpringResetDurationMs;

        if (normalized >= 1.0)
        {
            StopPanelScaleSpringReset();
            ApplyPanelLiveScale(FullPanelPresentationSettings.DefaultPanelScale);
            PersistPanelScale(FullPanelPresentationSettings.DefaultPanelScale);
            SetPanelResizeRimGlow(targetOpacity: 0.0, durationMs: 220);
            ShowPanelResizeScaleBadge(_effectivePanelScale, pulseDetent: true);
            SchedulePanelResizeBadgeHide();
            return;
        }

        double currentScale = FullPanelResizePolicy.EvaluateResetScale(_springResetFromScale, _springResetTargetScale, normalized);
        ApplyPanelLiveScale(currentScale);
        ShowPanelResizeScaleBadge(_effectivePanelScale, pulseDetent: false);
    }

    private void StopPanelScaleSpringReset()
    {
        if (!_isSpringResetting)
            return;

        _isSpringResetting = false;
        CompositionTarget.Rendering -= OnPanelResizeSpringResetTick;
    }

    private void CleanupPanelResizeForClose()
    {
        StopPanelScaleSpringReset();
        if (_isResizing)
            FinishActivePanelResize(persist: false);
        _hoveredResizeEdge = string.Empty;
        ResetOtherResizeCues(activeEdge: null, animate: false);
        SetPanelResizeRimGlow(targetOpacity: 0.0, durationMs: 0, forceAnimate: false);
        SetPanelOpticalSpotlightOpacity(outerTarget: 0.0, innerTarget: 0.0, durationMs: 0, forceAnimate: false);
        if (PanelResizeDetentFlashRim is not null)
        {
            GlassControlMotion.Cancel(PanelResizeDetentFlashRim, OpacityProperty);
            PanelResizeDetentFlashRim.Opacity = 0.0;
        }
        HidePanelResizeScaleBadge(animate: false);
    }

    private void DisposePanelResize()
    {
        CleanupPanelResizeForClose();
        if (_resizeBadgeHideTimer is not null)
        {
            _resizeBadgeHideTimer.Stop();
            _resizeBadgeHideTimer.Tick -= ResizeBadgeHideTimer_Tick;
            _resizeBadgeHideTimer = null;
        }
    }
}
