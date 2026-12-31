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

    internal const double PanelGap = 8.0;
    internal const double MinimumFitScale = 0.25;
    internal const double MagneticDetentTolerance = 0.015;
    internal const double DetentEnterTolerance = 0.012;
    internal const double DetentExitTolerance = 0.018;
    internal const double DetentArmThreshold = 0.035;
    internal const double DragStartThresholdDip = 2.0;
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

    internal static Size ResolveEffectiveWorkArea(Rect workDip, Rect anchorDip, TaskbarEdge edge)
    {
        if (!double.IsFinite(workDip.Width) || !double.IsFinite(workDip.Height) ||
            workDip.Width <= 0 || workDip.Height <= 0)
        {
            return new Size(double.PositiveInfinity, double.PositiveInfinity);
        }

        if (edge == TaskbarEdge.Bottom && double.IsFinite(anchorDip.Top))
        {
            double effectiveBottomDip = Math.Min(workDip.Bottom, anchorDip.Top - PanelGap);
            double effectiveHeight = Math.Max(1.0, effectiveBottomDip - workDip.Top);
            return new Size(workDip.Width, effectiveHeight);
        }

        if (!anchorDip.IsEmpty)
        {
            if (edge == TaskbarEdge.Top)
                return new Size(workDip.Width, Math.Clamp(workDip.Bottom - anchorDip.Bottom - PanelGap, 1, Math.Max(1, workDip.Height)));
            if (edge == TaskbarEdge.Left)
                return new Size(Math.Clamp(workDip.Right - anchorDip.Right - PanelGap, 1, Math.Max(1, workDip.Width)), workDip.Height);
            if (edge == TaskbarEdge.Right)
                return new Size(Math.Clamp(anchorDip.Left - workDip.Left - PanelGap, 1, Math.Max(1, workDip.Width)), workDip.Height);
        }
        return new Size(workDip.Width, workDip.Height);
    }

    internal static double ComputeMaxFitScale(
        double cardWidth,
        double cardHeight,
        double extraHeight,
        Rect workDip,
        Rect anchorDip,
        TaskbarEdge edge) =>
        ComputeMaxFitScale(cardWidth, cardHeight, extraHeight, ResolveEffectiveWorkArea(workDip, anchorDip, edge));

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

    internal static double ComputeInteractiveScaleDelta(
        string edge,
        double dx,
        double dy,
        double baseWidth,
        double baseHeight,
        double horizontalSymmetryFactor = 1.0)
    {
        double w = Math.Max(60.0, double.IsFinite(baseWidth) ? baseWidth : 636.0);
        double h = Math.Max(40.0, double.IsFinite(baseHeight) ? baseHeight : 224.0);
        double sym = double.IsFinite(horizontalSymmetryFactor) && horizontalSymmetryFactor > 0.5 ? horizontalSymmetryFactor : 1.0;
        double effW = w / sym;
        double safeDx = double.IsFinite(dx) ? dx : 0.0;
        double safeDy = double.IsFinite(dy) ? dy : 0.0;

        static double ProjectCorner(double pdx, double pdy, double vx, double vy)
        {
            double denom = vx * vx + vy * vy;
            return denom > 1e-6 ? (pdx * vx + pdy * vy) / denom : 0.0;
        }

        return edge switch
        {
            "Right" => safeDx / effW,
            "Left" => -safeDx / effW,
            "Bottom" => safeDy / h,
            "Top" => -safeDy / h,
            "TopRight" => ProjectCorner(safeDx, safeDy, effW, -h),
            "TopLeft" => ProjectCorner(safeDx, safeDy, -effW, -h),
            "BottomRight" => ProjectCorner(safeDx, safeDy, effW, h),
            "BottomLeft" => ProjectCorner(safeDx, safeDy, -effW, h),
            _ => 0.0
        };
    }

    internal static (double Scale, bool SnappedToDefault, bool DetentArmed) ComputeInteractiveDraggedScale(
        double startScale,
        string edge,
        double dx,
        double dy,
        double baseWidth,
        double baseHeight,
        double maxFitScale,
        double horizontalSymmetryFactor,
        bool detentArmed,
        bool wasAtDetent)
    {
        double safeStart = double.IsFinite(startScale) && startScale > 0
            ? startScale
            : FullPanelPresentationSettings.DefaultPanelScale;
        double upperBound = double.IsFinite(maxFitScale) && maxFitScale > 0
            ? Math.Clamp(maxFitScale, MinimumFitScale, FullPanelPresentationSettings.MaximumPanelScale)
            : FullPanelPresentationSettings.MaximumPanelScale;
        double lowerBound = Math.Min(FullPanelPresentationSettings.MinimumPanelScale, upperBound);

        double delta = ComputeInteractiveScaleDelta(edge, dx, dy, baseWidth, baseHeight, horizontalSymmetryFactor);
        double clamped = Math.Clamp(safeStart + delta, lowerBound, upperBound);
        double distFromDefault = Math.Abs(clamped - FullPanelPresentationSettings.DefaultPanelScale);

        bool nextArmed = detentArmed || distFromDefault >= DetentArmThreshold;
        bool canSnap = upperBound >= FullPanelPresentationSettings.DefaultPanelScale &&
                       lowerBound <= FullPanelPresentationSettings.DefaultPanelScale &&
                       nextArmed;

        if (canSnap)
        {
            double tol = wasAtDetent ? DetentExitTolerance : DetentEnterTolerance;
            if (distFromDefault <= tol)
                return (FullPanelPresentationSettings.DefaultPanelScale, true, true);
        }

        return (clamped, false, nextArmed);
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
        return Math.Clamp(candidate, MinimumFitScale, FullPanelPresentationSettings.MaximumPanelScale);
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
    private static readonly SolidColorBrush NeutralDarkBadgeBg = CreateFrozenBrush(Color.FromArgb(0xDC, 0x16, 0x16, 0x16));
    private static readonly SolidColorBrush NeutralLightBadgeBg = CreateFrozenBrush(Color.FromArgb(0xEA, 0xFA, 0xFA, 0xFA));
    private static readonly SolidColorBrush NeutralLightGaugeTrack = CreateFrozenBrush(Color.FromArgb(0x20, 0x1C, 0x1C, 0x1C));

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
    private bool _resizeDetentArmed;
    private bool _resizeDragCommitted;
    private double _resizeHorizontalSymmetry = 1.0;
    private long _lastDetentFlashTicks;
    private DispatcherTimer? _hoverLeaveDebounceTimer;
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
    private Brush? _panelBadgeBorderBrush;
    private SolidColorBrush? _panelGaugeFillBrush;
    private SolidColorBrush? _panelDetentTickBrush;
    private double _lastResizeBadgeGaugeWidth = double.NaN;
    private bool? _lastResizeBadgeAtDefault;

    // Pre-sized fixed click-through GPU RenderTransform envelope state (zero SetWindowPos on press/drag/release/reset).
    private bool _panelFixedEnvelopeActive;
    private bool _gpuResizeActive;
    private bool _gpuDragFrameDirty;
    private double _gpuResizeBaseScale = FullPanelPresentationSettings.DefaultPanelScale;
    private double _gpuResizeTargetScale = FullPanelPresentationSettings.DefaultPanelScale;
    private double _gpuResizeVisualScale = FullPanelPresentationSettings.DefaultPanelScale;
    private double _gpuResizeMaxFit = FullPanelPresentationSettings.MaximumPanelScale;
    private double _gpuResizeCardWidth = 636.0;
    private double _gpuResizeCardHeight = 224.0;
    private double _gpuResizeExtraHeight;
    private double _gpuResizeDpiX = 1.0;
    private double _gpuResizeDpiY = 1.0;
    private Rect _gpuResizeWorkPhys;
    private Rect _gpuResizeAnchorPhys;
    private TaskbarEdge _gpuResizeResolvedEdge = TaskbarEdge.Bottom;
    private double _gpuResizeEnvOriginDipX;
    private double _gpuResizeEnvOriginDipY;
    private int _lastEnvPhysX = int.MinValue;
    private int _lastEnvPhysY = int.MinValue;
    private int _lastEnvPhysW = -1;
    private int _lastEnvPhysH = -1;
    private bool _gpuResizeHasAnchorPlacement;
    private double _gpuResizeFallbackAnchorLeft;
    private double _gpuResizeFallbackAnchorRight;
    private double _gpuResizeFallbackAnchorTop;
    private double _gpuResizeFallbackAnchorBottom;
    private bool _gpuResizeDragRenderSubscribed;
    private ScaleTransform? _gpuResizeScaleTransform;
    private TranslateTransform? _gpuResizeTranslateTransform;
    private TransformGroup? _gpuResizeTransformGroup;

    /// <summary>展开卡片可视边界在缩放或落位变化时触发（固定包络下 HWND 尺寸不变，靠此事件同步偏好侧栏）。/ Raised when the expanded panel's visual bounds change so anchored sheets stay aligned during fixed-envelope resizing.</summary>
    internal event Action? PanelVisualBoundsChanged;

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
        _lastEnvPhysW = 0;
        if (!_isClosing && IsVisible) PanelMonitorsChanged(this, EventArgs.Empty);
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

    internal static double StripHeight(FrameworkElement? strip) =>
        strip is { Visibility: Visibility.Visible }
            ? strip.ActualHeight > 0 ? strip.ActualHeight + strip.Margin.Top + strip.Margin.Bottom : strip.DesiredSize.Height
            : 0;

    private double GetSourceFollowStripExtraHeight() => StripHeight(SourceFollowStrip) + StripHeight(QQMusicLegacyStrip);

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
        _panelBadgeBorderBrush = OpticalResizeVisualPolicy.CreatePillSpecularBorderBrush(
            palette.IsLightSurface, palette.LuminousAccent, _activeColorField.UsesNeutralSolidInk);
        _panelGaugeFillBrush = CreateFrozenBrush(palette.GaugeFill);
        _panelDetentTickBrush = CreateFrozenBrush(palette.DetentHomeTick);
        _lastResizeBadgeAtDefault = null;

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
        // Continuous perimeter projection eliminates sudden spotlight jumps across straight-edge to corner seams.
        double u = Math.Clamp(localPos.X / Math.Max(1.0, w), 0.0, 1.0);
        double v = Math.Clamp(localPos.Y / Math.Max(1.0, h), 0.0, 1.0);
        Point uv = edge switch
        {
            "Top" => new Point(u, 0.0),
            "Bottom" => new Point(u, 1.0),
            "Left" => new Point(0.0, v),
            "Right" => new Point(1.0, v),
            _ => new Point(u, v)
        };

        _panelOpticalOuterSpotlight.Center = uv;
        _panelOpticalOuterSpotlight.GradientOrigin = uv;
        _panelOpticalInnerSpotlight.Center = uv;
        _panelOpticalInnerSpotlight.GradientOrigin = uv;

        _panelOpticalOuterSpotlight.RadiusX = activeDrag ? 0.24 : 0.16;
        _panelOpticalOuterSpotlight.RadiusY = activeDrag ? 0.40 : 0.28;
        _panelOpticalInnerSpotlight.RadiusX = activeDrag ? 0.19 : 0.13;
        _panelOpticalInnerSpotlight.RadiusY = activeDrag ? 0.32 : 0.23;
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

        long now = Stopwatch.GetTimestamp();
        if (_lastDetentFlashTicks != 0 && Stopwatch.GetElapsedTime(_lastDetentFlashTicks, now).TotalMilliseconds < 400.0)
            return;
        _lastDetentFlashTicks = now;

        SyncPanelResizeOpticalBrushes();
        int version = ++_resizeDetentFlashVersion;
        GlassControlMotion.Cancel(PanelResizeDetentFlashRim, OpacityProperty);
        PanelResizeDetentFlashRim.Opacity = 0.0;
        // Whisper-calm 0.22 crystal breath instead of a harsh 0.92 white strobe.
        GlassControlMotion.Animate(
            PanelResizeDetentFlashRim,
            OpacityProperty,
            0.22,
            TimeSpan.FromMilliseconds(95),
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
        // Keep straight edges calm and single-source: only corner arcs illuminate alongside the pointer spotlight,
        // avoiding a detached center bar flashing hundreds of pixels away from the pointer.
        if (edge is "Top" or "Bottom" or "Left" or "Right")
            targetOpacity = 0.0;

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
            AnimateResizeCue(edge, 0.0, 0.985, 160, forceAnimate: animate);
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

        // Keep resize feedback over the sleeve, outside the lyrics. Without a cover,
        // reserve just the percentage beside the actions, with no gauge over the text.
        bool cover = MediaInfoSection?.Visibility == Visibility.Visible;
        var targetAlign = cover ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        double inset = 22 + Math.Max(58, PanelQuickActions?.ActualWidth ?? 0);
        var targetMargin = cover ? new Thickness(16, 14, 0, 0) : new Thickness(0, 14, inset, 0);
        var track = cover ? Visibility.Visible : Visibility.Collapsed;
        if (PanelResizeScaleGaugeTrack is not null && PanelResizeScaleGaugeTrack.Visibility != track)
            PanelResizeScaleGaugeTrack.Visibility = track;
        if (PanelResizeScaleBadge.HorizontalAlignment != targetAlign)
            PanelResizeScaleBadge.HorizontalAlignment = targetAlign;
        if (PanelResizeScaleBadge.VerticalAlignment != VerticalAlignment.Top)
            PanelResizeScaleBadge.VerticalAlignment = VerticalAlignment.Top;
        if (PanelResizeScaleBadge.Margin != targetMargin)
            PanelResizeScaleBadge.Margin = targetMargin;
    }

    private void SyncPanelResizeBadgeSurface()
    {
        if (PanelResizeScaleBadge is null || PanelResizeScaleGaugeBg is null)
            return;

        SyncPanelResizeOpticalBrushes();
        SyncPanelResizeBadgePosition();

        bool light = _opticalResizePalette.IsLightSurface;
        bool neutral = _activeColorField.UsesNeutralSolidInk;
        var targetBg = neutral
            ? (light ? NeutralLightBadgeBg : NeutralDarkBadgeBg)
            : (light ? LightResizeBadgeBg : DarkResizeBadgeBg);
        if (!ReferenceEquals(PanelResizeScaleBadge.Background, targetBg))
            PanelResizeScaleBadge.Background = targetBg;
        if (_panelBadgeBorderBrush is not null && !ReferenceEquals(PanelResizeScaleBadge.BorderBrush, _panelBadgeBorderBrush))
            PanelResizeScaleBadge.BorderBrush = _panelBadgeBorderBrush;
        var targetTrack = light ? (neutral ? NeutralLightGaugeTrack : LightResizeGaugeTrack) : DarkResizeGaugeTrack;
        if (!ReferenceEquals(PanelResizeScaleGaugeBg.Background, targetTrack))
            PanelResizeScaleGaugeBg.Background = targetTrack;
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

        double gaugeWidth = FullPanelResizePolicy.ComputeGaugeFillWidth(scale);
        if (double.IsNaN(_lastResizeBadgeGaugeWidth) || Math.Abs(gaugeWidth - _lastResizeBadgeGaugeWidth) >= 0.05)
        {
            _lastResizeBadgeGaugeWidth = gaugeWidth;
            if (PanelResizeScaleGaugeFillScale is not null)
                PanelResizeScaleGaugeFillScale.ScaleX = Math.Clamp(gaugeWidth / FullPanelResizePolicy.GaugeTrackWidth, 0.05, 1.0);
            else
                PanelResizeScaleGaugeFill.Width = gaugeWidth;
        }

        if (_panelGaugeFillBrush is not null && !ReferenceEquals(PanelResizeScaleGaugeFill.Background, _panelGaugeFillBrush))
            PanelResizeScaleGaugeFill.Background = _panelGaugeFillBrush;

        bool atDefault = Math.Abs(scale - FullPanelPresentationSettings.DefaultPanelScale) < 0.002;
        if (_lastResizeBadgeAtDefault != atDefault)
        {
            _lastResizeBadgeAtDefault = atDefault;
            PanelResizeScaleBadgeText.FontWeight = atDefault ? FontWeights.Bold : FontWeights.SemiBold;
            if (PanelResizeScaleGaugeHomeTick is not null)
            {
                PanelResizeScaleGaugeHomeTick.Background = atDefault
                    ? (_panelDetentTickBrush ?? Brushes.White)
                    : (Brush?)TryFindResource("HiFiDockInkStrongBrush") ?? Brushes.White;
                PanelResizeScaleGaugeHomeTick.Opacity = atDefault ? 1.0 : 0.48;
            }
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
        GlassControlMotion.Animate(PanelResizeScaleBadgeScale, ScaleTransform.ScaleXProperty, 1.035, upDur, true, easing: ResizeEaseOut, completed: () =>
        {
            if (!_isClosing && _resizeBadgeVisible && _resizeBadgeVersion == version)
                GlassControlMotion.Animate(PanelResizeScaleBadgeScale, ScaleTransform.ScaleXProperty, 1.0, downDur, true, easing: ResizeEaseOut);
        });
        GlassControlMotion.Animate(PanelResizeScaleBadgeScale, ScaleTransform.ScaleYProperty, 1.035, upDur, true, easing: ResizeEaseOut, completed: () =>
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

    private void EnsurePanelEnvelopeTransform()
    {
        if (_gpuResizeTransformGroup is not null)
            return;
        _gpuResizeScaleTransform = new ScaleTransform(1.0, 1.0);
        _gpuResizeTranslateTransform = new TranslateTransform(0.0, 0.0);
        _gpuResizeTransformGroup = new TransformGroup();
        _gpuResizeTransformGroup.Children.Add(_gpuResizeScaleTransform);
        _gpuResizeTransformGroup.Children.Add(_gpuResizeTranslateTransform);
    }

    private Size ResolveEffectivePanelWorkAreaDip()
    {
        if (_pinnedPlacement.HasValue || !_gpuResizeHasAnchorPlacement || _gpuResizeDpiX <= 0 || _gpuResizeDpiY <= 0)
            return _panelWorkArea;

        Rect workDip = new(
            _gpuResizeWorkPhys.Left / _gpuResizeDpiX,
            _gpuResizeWorkPhys.Top / _gpuResizeDpiY,
            _gpuResizeWorkPhys.Width / _gpuResizeDpiX,
            _gpuResizeWorkPhys.Height / _gpuResizeDpiY);
        Rect anchorDip = new(
            _gpuResizeAnchorPhys.Left / _gpuResizeDpiX,
            _gpuResizeAnchorPhys.Top / _gpuResizeDpiY,
            _gpuResizeAnchorPhys.Width / _gpuResizeDpiX,
            _gpuResizeAnchorPhys.Height / _gpuResizeDpiY);
        return FullPanelResizePolicy.ResolveEffectiveWorkArea(workDip, anchorDip, _gpuResizeResolvedEdge);
    }

    private Rect ComputeStablePanelCardRectDip(double scale)
    {
        double clamped = Math.Clamp(scale, FullPanelResizePolicy.MinimumFitScale, _gpuResizeMaxFit);
        double scaledW = _gpuResizeCardWidth * clamped;
        double scaledTotalH = (_gpuResizeCardHeight + _gpuResizeExtraHeight) * clamped;

        if (!_gpuResizeHasAnchorPlacement)
        {
            double left = _gpuResizeFallbackAnchorLeft;
            double top = _gpuResizeFallbackAnchorTop;
            return new Rect(left, top, scaledW, scaledTotalH);
        }

        Rect workDip = new(
            _gpuResizeWorkPhys.Left / _gpuResizeDpiX,
            _gpuResizeWorkPhys.Top / _gpuResizeDpiY,
            _gpuResizeWorkPhys.Width / _gpuResizeDpiX,
            _gpuResizeWorkPhys.Height / _gpuResizeDpiY);
        if (_pinnedPlacement is { } pinned)
            return pinned.Card(workDip, new Size(scaledW, scaledTotalH), _gpuResizeMaxFit);

        var (maxMarginH, maxMarginTop, maxMarginBottom) = FullPanelResizePolicy.ComputeShadowMargins(_gpuResizeMaxFit);
        Rect anchorDip = new(
            _gpuResizeAnchorPhys.Left / _gpuResizeDpiX,
            _gpuResizeAnchorPhys.Top / _gpuResizeDpiY,
            _gpuResizeAnchorPhys.Width / _gpuResizeDpiX,
            _gpuResizeAnchorPhys.Height / _gpuResizeDpiY);

        double minCardLeft = workDip.Left + maxMarginH;
        double maxCardLeft = Math.Max(minCardLeft, workDip.Right - maxMarginH - scaledW);
        double minCardTop = workDip.Top + maxMarginTop;
        double maxCardTop = Math.Max(minCardTop, workDip.Bottom - maxMarginBottom - scaledTotalH);

        const double gapDip = FullPanelResizePolicy.PanelGap;
        double cardLeft;
        double cardTop;
        switch (_gpuResizeResolvedEdge)
        {
            case TaskbarEdge.Left:
                cardLeft = Math.Clamp(Math.Max(workDip.Left, anchorDip.Right) + gapDip + FullPanelResizePolicy.BaseShadowMarginHorizontal, minCardLeft, maxCardLeft);
                cardTop = Math.Clamp(anchorDip.Top + (anchorDip.Height - scaledTotalH) * 0.5, minCardTop, maxCardTop);
                break;

            case TaskbarEdge.Right:
                cardLeft = Math.Clamp(Math.Min(workDip.Right, anchorDip.Left) - gapDip - FullPanelResizePolicy.BaseShadowMarginHorizontal - scaledW, minCardLeft, maxCardLeft);
                cardTop = Math.Clamp(anchorDip.Top + (anchorDip.Height - scaledTotalH) * 0.5, minCardTop, maxCardTop);
                break;

            case TaskbarEdge.Top:
                cardLeft = Math.Clamp(anchorDip.Left + (anchorDip.Width - scaledW) * 0.5, minCardLeft, maxCardLeft);
                cardTop = Math.Clamp(Math.Max(workDip.Top, anchorDip.Bottom) + gapDip + FullPanelResizePolicy.BaseShadowMarginTop, minCardTop, maxCardTop);
                break;

            default:
                // Bottom taskbar (including auto-hide): clamp effectiveBottomDip to anchorDip.Top - PanelGap
                // so cardRect.Bottom never drops below anchorDip.Top - PanelGap or occludes the taskbar capsule.
                double effectiveBottomDip = Math.Min(workDip.Bottom, anchorDip.Top - gapDip);
                double fixedCardBottom = Math.Min(
                    effectiveBottomDip - maxMarginBottom,
                    anchorDip.Top - gapDip - FullPanelResizePolicy.BaseShadowMarginBottom);
                double maxBottomCardTop = Math.Min(maxCardTop, effectiveBottomDip - scaledTotalH);
                cardLeft = Math.Clamp(anchorDip.Left + (anchorDip.Width - scaledW) * 0.5, minCardLeft, maxCardLeft);
                cardTop = Math.Clamp(fixedCardBottom - scaledTotalH, minCardTop, Math.Max(minCardTop, maxBottomCardTop));
                if (cardTop + scaledTotalH > effectiveBottomDip)
                    cardTop = Math.Max(workDip.Top, effectiveBottomDip - scaledTotalH);
                break;
        }

        return new Rect(cardLeft, cardTop, scaledW, scaledTotalH);
    }

    private double ComputeHorizontalSymmetryFactor()
    {
        if (!_gpuResizeHasAnchorPlacement || (!_pinnedPlacement.HasValue && _gpuResizeResolvedEdge is TaskbarEdge.Left or TaskbarEdge.Right))
            return 1.0;

        var (maxMarginH, _, _) = FullPanelResizePolicy.ComputeShadowMargins(_gpuResizeMaxFit);
        double workLeft = _gpuResizeWorkPhys.Left / _gpuResizeDpiX;
        double workRight = _gpuResizeWorkPhys.Right / _gpuResizeDpiX;
        Rect cardRect = ComputeStablePanelCardRectDip(_effectivePanelScale);
        bool clampedLeft = cardRect.Left <= workLeft + maxMarginH + 1.5;
        bool clampedRight = cardRect.Right >= workRight - maxMarginH - 1.5;
        return clampedLeft || clampedRight ? 1.0 : 2.0;
    }

    private void SyncAnchoredEdgeGripAvailability(TaskbarEdge? edge)
    {
        // Disable taskbar-facing anchored edges (and bottom corners on bottom taskbar) so dragging never feels inverted and ProgressSlider stays 100% clear.
        if (PanelResizeGripBottom is not null) PanelResizeGripBottom.IsHitTestVisible = edge != TaskbarEdge.Bottom;
        if (PanelResizeGripBottomLeft is not null) PanelResizeGripBottomLeft.IsHitTestVisible = edge is not (TaskbarEdge.Bottom or TaskbarEdge.Left);
        if (PanelResizeGripBottomRight is not null) PanelResizeGripBottomRight.IsHitTestVisible = edge is not (TaskbarEdge.Bottom or TaskbarEdge.Right);
        if (PanelResizeGripTopLeft is not null) PanelResizeGripTopLeft.IsHitTestVisible = edge is not (TaskbarEdge.Top or TaskbarEdge.Left);
        if (PanelResizeGripTopRight is not null) PanelResizeGripTopRight.IsHitTestVisible = edge is not (TaskbarEdge.Top or TaskbarEdge.Right);
        if (PanelResizeGripTop is not null) PanelResizeGripTop.IsHitTestVisible = edge != TaskbarEdge.Top;
        if (PanelResizeGripLeft is not null) PanelResizeGripLeft.IsHitTestVisible = edge != TaskbarEdge.Left;
        if (PanelResizeGripRight is not null) PanelResizeGripRight.IsHitTestVisible = edge != TaskbarEdge.Right;
    }

    /// <summary>
    /// 在展开卡片打开或尺寸/屏幕变化时一次性建立点击穿透的固定缩放包络 HWND，
    /// 使按下、240 Hz 拖拽、松手与双击复位全程零 SetWindowPos、零 DWM/MIL 错位闪跳。
    /// Pre-sizes a click-through fixed resize envelope HWND once on open/layout change so press, 240 Hz drag,
    /// release, and spring reset perform zero SetWindowPos calls and zero DWM/MIL layered-window flashes.
    /// </summary>
    private bool TrySyncFixedPanelEnvelope(Rect anchorPhys, Rect workPhys, double sx, double sy, string monitorId, PanelDrop? drop)
    {
        if (HeroDeck is null || PanelRoot is null || PanelStack is null || WorkAreaScale is null ||
            _isClosing || PresentationSource.FromVisual(this) is null)
        {
            return false;
        }

        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
            return false;

        double cardW = HeroDeck.Width > 0 ? HeroDeck.Width : 636.0;
        double cardH = HeroDeck.Height > 0 ? HeroDeck.Height : 224.0;
        double extraH = GetSourceFollowStripExtraHeight();
        var resolvedEdge = TaskbarPopupPlacement.ResolveAnchorEdge(workPhys, anchorPhys, _anchorEdge);
        Rect workDip = new(workPhys.Left / sx, workPhys.Top / sy, workPhys.Width / sx, workPhys.Height / sy);
        Rect anchorDip = new(anchorPhys.Left / sx, anchorPhys.Top / sy, anchorPhys.Width / sx, anchorPhys.Height / sy);
        bool detached = drop.HasValue || _pinnedPlacement.HasValue;
        double maxFit = detached
            ? FullPanelResizePolicy.ComputeMaxFitScale(cardW, cardH, extraH, workDip.Size)
            : FullPanelResizePolicy.ComputeMaxFitScale(cardW, cardH, extraH, workDip, anchorDip, resolvedEdge);
        double minScale = Math.Min(FullPanelPresentationSettings.MinimumPanelScale, maxFit);
        double effectiveScale = Math.Clamp(_activePanelScale, FullPanelResizePolicy.MinimumFitScale, maxFit);
        if (drop is { } landing)
        {
            // The grip stays a fixed distance from the right edge of the card,
            // even if a narrower destination changes the artwork layout.
            _pinnedPlacement = PinnedPanelPlacement.Drop(monitorId, workDip,
                new Size(cardW * effectiveScale, (cardH + extraH) * effectiveScale), maxFit,
                new Point(landing.Cursor.X / sx, landing.Cursor.Y / sy),
                new Point(landing.HeroInset.X * effectiveScale, (landing.HeroInset.Y + extraH) * effectiveScale));
        }

        _activePanelScale = Math.Clamp(_activePanelScale, FullPanelPresentationSettings.MinimumPanelScale, FullPanelPresentationSettings.MaximumPanelScale);
        _effectivePanelScale = effectiveScale;
        _gpuResizeBaseScale = effectiveScale;
        _gpuResizeTargetScale = effectiveScale;
        _gpuResizeVisualScale = effectiveScale;
        _gpuResizeMaxFit = maxFit;
        _gpuResizeCardWidth = cardW;
        _gpuResizeCardHeight = cardH;
        _gpuResizeExtraHeight = extraH;
        _gpuResizeDpiX = sx;
        _gpuResizeDpiY = sy;
        _gpuResizeWorkPhys = workPhys;
        _gpuResizeAnchorPhys = anchorPhys;
        _gpuResizeHasAnchorPlacement = true;
        _gpuResizeResolvedEdge = resolvedEdge;

        SyncAnchoredEdgeGripAvailability(detached ? null : _gpuResizeResolvedEdge);

        var (maxMarginH, maxMarginTop, maxMarginBottom) = FullPanelResizePolicy.ComputeShadowMargins(maxFit);
        Rect cardMin = ComputeStablePanelCardRectDip(minScale);
        Rect cardMax = ComputeStablePanelCardRectDip(maxFit);
        Rect cardCur = ComputeStablePanelCardRectDip(effectiveScale);
        Rect unionCards = Rect.Union(Rect.Union(cardMin, cardMax), cardCur);

        double envLeft = Math.Max(workDip.Left, unionCards.Left - maxMarginH - 2.0);
        double envTop = Math.Max(workDip.Top, unionCards.Top - maxMarginTop - 2.0);
        double envRight = Math.Min(workDip.Right, unionCards.Right + maxMarginH + 2.0);
        double envBottom = Math.Min(workDip.Bottom, unionCards.Bottom + maxMarginBottom + 2.0);

        int physX = (int)Math.Floor(envLeft * sx);
        int physY = (int)Math.Floor(envTop * sy);
        int physW = Math.Max(1, (int)Math.Ceiling(envRight * sx) - physX);
        int physH = Math.Max(1, (int)Math.Ceiling(envBottom * sy) - physY);
        _gpuResizeEnvOriginDipX = physX / sx;
        _gpuResizeEnvOriginDipY = physY / sy;

        EnsurePanelEnvelopeTransform();
        _panelFixedEnvelopeActive = true;

        bool wasGpuActive = _gpuResizeActive;
        _gpuResizeActive = true;
        try
        {
            SizeToContent = SizeToContent.Manual;
            PanelRoot.Margin = new Thickness(0);
            PanelStack.HorizontalAlignment = HorizontalAlignment.Left;
            PanelStack.VerticalAlignment = VerticalAlignment.Top;
            PanelStack.RenderTransformOrigin = new Point(0, 0);
            PanelStack.RenderTransform = _gpuResizeTransformGroup;
            WorkAreaScale.ScaleX = effectiveScale;
            WorkAreaScale.ScaleY = effectiveScale;
            _gpuResizeScaleTransform!.ScaleX = 1.0;
            _gpuResizeScaleTransform.ScaleY = 1.0;
            _gpuResizeTranslateTransform!.X = cardCur.Left - _gpuResizeEnvOriginDipX;
            _gpuResizeTranslateTransform.Y = cardCur.Top - _gpuResizeEnvOriginDipY;

            double envDipW = physW / sx;
            double envDipH = physH / sy;
            if (detached) _panelPivot = new Point(.5, .5);
            else SetPanelSeed(anchorDip, cardCur, _gpuResizeResolvedEdge);
            PanelRoot.RenderTransformOrigin = new Point(
                Math.Clamp((cardCur.Left + cardCur.Width * _panelPivot.X - _gpuResizeEnvOriginDipX) / Math.Max(1, envDipW), 0, 1),
                Math.Clamp((cardCur.Top + cardCur.Height * _panelPivot.Y - _gpuResizeEnvOriginDipY) / Math.Max(1, envDipH), 0, 1));

            if (physX != _lastEnvPhysX || physY != _lastEnvPhysY || physW != _lastEnvPhysW || physH != _lastEnvPhysH ||
                !double.IsFinite(Width) || !double.IsFinite(Height) || Math.Abs(Width - envDipW) > .01 || Math.Abs(Height - envDipH) > .01)
            {
                _lastEnvPhysX = physX;
                _lastEnvPhysY = physY;
                _lastEnvPhysW = physW;
                _lastEnvPhysH = physH;
                NativeMethods.SetWindowPos(hwnd, 0, physX, physY, physW, physH,
                    NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
                Width = envDipW;
                Height = envDipH;
                UpdateLayout();
                NativeMethods.SetWindowPos(hwnd, 0, physX, physY, physW, physH,
                    NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            }
        }
        finally
        {
            _gpuResizeActive = wasGpuActive;
        }
        PanelVisualBoundsChanged?.Invoke();
        return true;
    }

    private bool TryBeginGpuPanelResizeEnvelope(double minScale, double maxScale, string edge)
    {
        if (_gpuResizeActive || HeroDeck is null || PanelRoot is null || PanelStack is null || WorkAreaScale is null ||
            !IsVisible || _isClosing || PresentationSource.FromVisual(this) is null)
        {
            return false;
        }

        // Fast path: fixed click-through envelope is ALREADY active in DWM -> ZERO SetWindowPos, ZERO flash!
        if (_panelFixedEnvelopeActive)
        {
            _gpuResizeBaseScale = _effectivePanelScale;
            _gpuResizeTargetScale = _effectivePanelScale;
            _gpuResizeVisualScale = _effectivePanelScale;
            _gpuDragFrameDirty = false;
            _gpuResizeActive = true;
            return true;
        }

        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
            return false;

        double cardW = HeroDeck.Width > 0 ? HeroDeck.Width : 636.0;
        double cardH = HeroDeck.Height > 0 ? HeroDeck.Height : 224.0;
        double extraH = GetSourceFollowStripExtraHeight();
        double maxFit = FullPanelResizePolicy.ComputeMaxFitScale(cardW, cardH, extraH, _panelWorkArea);
        double clampedMin = Math.Clamp(minScale, FullPanelResizePolicy.MinimumFitScale, maxFit);
        double clampedMax = Math.Clamp(maxScale, clampedMin, maxFit);
        double baseScale = Math.Clamp(_effectivePanelScale, FullPanelResizePolicy.MinimumFitScale, maxFit);

        var dpi = VisualTreeHelper.GetDpi(this);
        double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        _gpuResizeBaseScale = baseScale;
        _gpuResizeTargetScale = baseScale;
        _gpuResizeVisualScale = baseScale;
        _gpuResizeMaxFit = maxFit;
        _gpuResizeCardWidth = cardW;
        _gpuResizeCardHeight = cardH;
        _gpuResizeExtraHeight = extraH;
        _gpuResizeDpiX = sx;
        _gpuResizeDpiY = sy;
        _gpuResizeHasAnchorPlacement = false;

        var baseLayout = FullPanelResizePolicy.ResolveLayout(cardW, cardH, extraH, baseScale, _panelWorkArea);
        double curLeft = double.IsFinite(Left) ? Left : 0;
        double curTop = double.IsFinite(Top) ? Top : 0;
        double curW = ActualWidth > 1 ? ActualWidth : baseLayout.WindowWidth;
        double curH = ActualHeight > 1 ? ActualHeight : baseLayout.WindowHeight;
        _gpuResizeFallbackAnchorLeft = curLeft + baseLayout.MarginHorizontal;
        _gpuResizeFallbackAnchorRight = curLeft + curW - baseLayout.MarginHorizontal;
        _gpuResizeFallbackAnchorTop = curTop + baseLayout.MarginTop;
        _gpuResizeFallbackAnchorBottom = curTop + curH - baseLayout.MarginBottom;

        Rect rectMin = ComputePanelWindowRectDipForScale(clampedMin, edge);
        Rect rectMax = ComputePanelWindowRectDipForScale(clampedMax, edge);
        Rect rectBase = ComputePanelWindowRectDipForScale(baseScale, edge);
        Rect unionDip = Rect.Union(Rect.Union(rectMin, rectMax), rectBase);
        unionDip.Inflate(2.0, 2.0);

        int physX = (int)Math.Floor(unionDip.Left * sx);
        int physY = (int)Math.Floor(unionDip.Top * sy);
        int physW = Math.Max(1, (int)Math.Ceiling(unionDip.Right * sx) - physX);
        int physH = Math.Max(1, (int)Math.Ceiling(unionDip.Bottom * sy) - physY);
        _gpuResizeEnvOriginDipX = physX / sx;
        _gpuResizeEnvOriginDipY = physY / sy;

        EnsurePanelEnvelopeTransform();
        _gpuResizeActive = true;
        SizeToContent = SizeToContent.Manual;
        PanelRoot.Margin = new Thickness(0);
        PanelStack.HorizontalAlignment = HorizontalAlignment.Left;
        PanelStack.VerticalAlignment = VerticalAlignment.Top;
        PanelStack.RenderTransformOrigin = new Point(0, 0);
        PanelStack.RenderTransform = _gpuResizeTransformGroup;

        ApplyGpuPanelResizeFrame(baseScale, edge);
        NativeMethods.SetWindowPos(hwnd, 0, physX, physY, physW, physH,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        Width = physW / sx;
        Height = physH / sy;
        UpdateLayout();
        NativeMethods.SetWindowPos(hwnd, 0, physX, physY, physW, physH,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        return true;
    }

    private Rect ComputePanelWindowRectDipForScale(double scale, string edge)
    {
        var layout = FullPanelResizePolicy.ResolveLayout(_gpuResizeCardWidth, _gpuResizeCardHeight, _gpuResizeExtraHeight, scale, ResolveEffectivePanelWorkAreaDip());
        if (_gpuResizeHasAnchorPlacement)
        {
            Rect card = ComputeStablePanelCardRectDip(layout.EffectiveScale);
            return new Rect(
                card.Left - layout.MarginHorizontal,
                card.Top - layout.MarginTop,
                layout.WindowWidth,
                layout.WindowHeight);
        }

        bool anchorRight = edge is "Left" or "TopLeft" or "BottomLeft";
        bool anchorBottom = edge is "Top" or "TopLeft" or "TopRight";
        double left = anchorRight
            ? _gpuResizeFallbackAnchorRight + layout.MarginHorizontal - layout.WindowWidth
            : _gpuResizeFallbackAnchorLeft - layout.MarginHorizontal;
        double top = anchorBottom
            ? _gpuResizeFallbackAnchorBottom + layout.MarginBottom - layout.WindowHeight
            : _gpuResizeFallbackAnchorTop - layout.MarginTop;
        return new Rect(left, top, layout.WindowWidth, layout.WindowHeight);
    }

    private void ApplyGpuPanelResizeFrame(double scale, string edge)
    {
        if (!_gpuResizeActive || _gpuResizeScaleTransform is null || _gpuResizeTranslateTransform is null)
            return;

        var layout = FullPanelResizePolicy.ResolveLayout(_gpuResizeCardWidth, _gpuResizeCardHeight, _gpuResizeExtraHeight, scale, ResolveEffectivePanelWorkAreaDip());
        _activePanelScale = layout.RequestedScale;
        _effectivePanelScale = layout.EffectiveScale;
        _gpuResizeVisualScale = layout.EffectiveScale;

        double ratio = layout.EffectiveScale / Math.Max(0.05, _gpuResizeBaseScale);
        Rect cardRect = _gpuResizeHasAnchorPlacement
            ? ComputeStablePanelCardRectDip(layout.EffectiveScale)
            : new Rect(
                ComputePanelWindowRectDipForScale(layout.EffectiveScale, edge).Left + layout.MarginHorizontal,
                ComputePanelWindowRectDipForScale(layout.EffectiveScale, edge).Top + layout.MarginTop,
                _gpuResizeCardWidth * layout.EffectiveScale,
                (_gpuResizeCardHeight + _gpuResizeExtraHeight) * layout.EffectiveScale);

        _gpuResizeScaleTransform.ScaleX = ratio;
        _gpuResizeScaleTransform.ScaleY = ratio;
        _gpuResizeTranslateTransform.X = cardRect.Left - _gpuResizeEnvOriginDipX;
        _gpuResizeTranslateTransform.Y = cardRect.Top - _gpuResizeEnvOriginDipY;
        PanelVisualBoundsChanged?.Invoke();
    }

    private void ApplyGpuEnvelopeScaleTransform(double requestedScale)
    {
        if (HeroDeck is null || PanelRoot is null || WorkAreaScale is null ||
            _gpuResizeScaleTransform is null || _gpuResizeTranslateTransform is null)
        {
            return;
        }

        double cardWidth = HeroDeck.Width > 0 ? HeroDeck.Width : 636.0;
        double cardHeight = HeroDeck.Height > 0 ? HeroDeck.Height : 224.0;
        double extraHeight = GetSourceFollowStripExtraHeight();
        var layout = FullPanelResizePolicy.ResolveLayout(
            cardWidth,
            cardHeight,
            extraHeight,
            requestedScale,
            ResolveEffectivePanelWorkAreaDip());

        _activePanelScale = layout.RequestedScale;
        _effectivePanelScale = layout.EffectiveScale;
        _gpuResizeBaseScale = layout.EffectiveScale;
        _gpuResizeTargetScale = layout.EffectiveScale;
        _gpuResizeVisualScale = layout.EffectiveScale;
        _gpuResizeMaxFit = layout.MaxFitScale;
        _gpuResizeCardWidth = cardWidth;
        _gpuResizeCardHeight = cardHeight;
        _gpuResizeExtraHeight = extraHeight;

        Rect cardRect = ComputeStablePanelCardRectDip(layout.EffectiveScale);
        WorkAreaScale.ScaleX = layout.EffectiveScale;
        WorkAreaScale.ScaleY = layout.EffectiveScale;
        _gpuResizeScaleTransform.ScaleX = 1.0;
        _gpuResizeScaleTransform.ScaleY = 1.0;
        _gpuResizeTranslateTransform.X = cardRect.Left - _gpuResizeEnvOriginDipX;
        _gpuResizeTranslateTransform.Y = cardRect.Top - _gpuResizeEnvOriginDipY;
        UpdateLayout();
        PanelVisualBoundsChanged?.Invoke();
    }

    private void EndGpuPanelResizeEnvelope(double commitScale)
    {
        UnsubscribeGpuPanelDragRendering();
        _gpuDragFrameDirty = false;
        if (!_gpuResizeActive)
        {
            if (!_isClosing)
                ApplyPanelLiveScale(commitScale);
            return;
        }

        if (_isClosing)
        {
            _gpuResizeActive = false;
            return;
        }

        // Fixed click-through envelope path: commit crisp WorkAreaScale atomically inside the SAME unmoved HWND -> ZERO SetWindowPos, ZERO flash!
        if (_panelFixedEnvelopeActive && WorkAreaScale is not null && _gpuResizeScaleTransform is not null && _gpuResizeTranslateTransform is not null)
        {
            ApplyGpuEnvelopeScaleTransform(commitScale);
            _gpuResizeActive = false;
            return;
        }

        // Fallback (unanchored) teardown
        if (HeroDeck is not null && PanelRoot is not null && WorkAreaScale is not null)
        {
            double cardWidth = HeroDeck.Width > 0 ? HeroDeck.Width : 636.0;
            double cardHeight = HeroDeck.Height > 0 ? HeroDeck.Height : 224.0;
            var layout = FullPanelResizePolicy.ResolveLayout(
                cardWidth,
                cardHeight,
                GetSourceFollowStripExtraHeight(),
                commitScale,
                _panelWorkArea);
            PanelRoot.Margin = new Thickness(layout.MarginHorizontal, layout.MarginTop, layout.MarginHorizontal, layout.MarginBottom);
            WorkAreaScale.ScaleX = layout.EffectiveScale;
            WorkAreaScale.ScaleY = layout.EffectiveScale;
            Width = layout.WindowWidth;
        }
        if (PanelStack is not null)
        {
            PanelStack.RenderTransform = null;
            PanelStack.HorizontalAlignment = HorizontalAlignment.Left;
            PanelStack.VerticalAlignment = VerticalAlignment.Top;
        }
        Height = double.NaN;
        SizeToContent = SizeToContent.Height;
        _gpuResizeActive = false;
        ApplyPanelLiveScale(commitScale);
    }

    private void SubscribeGpuPanelDragRendering()
    {
        if (_gpuResizeDragRenderSubscribed)
            return;
        CompositionTarget.Rendering += OnGpuPanelDragRendering;
        _gpuResizeDragRenderSubscribed = true;
    }

    private void UnsubscribeGpuPanelDragRendering()
    {
        if (!_gpuResizeDragRenderSubscribed)
            return;
        CompositionTarget.Rendering -= OnGpuPanelDragRendering;
        _gpuResizeDragRenderSubscribed = false;
    }

    private void OnGpuPanelDragRendering(object? sender, EventArgs e)
    {
        if (!_isResizing || !_gpuResizeActive || _isClosing || _surfaceDisposed)
        {
            UnsubscribeGpuPanelDragRendering();
            return;
        }

        if (!_gpuDragFrameDirty)
            return;
        _gpuDragFrameDirty = false;

        // Direct 1:1 cursor-locked VSync frame commit (zero artificial exponential lag).
        ApplyGpuPanelResizeFrame(_gpuResizeTargetScale, _activeResizeEdge);
        ShowPanelResizeScaleBadge(_gpuResizeTargetScale, pulseDetent: false);
    }

    private void ApplyPanelLiveScale(double requestedScale)
    {
        if (HeroDeck is null || PanelRoot is null || WorkAreaScale is null)
            return;

        EnsurePanelResizeCursors();
        // Fixed envelope keeps HWND geometry immutable; never overwrite PanelRoot.Margin or Window.Width while active
        // (prevents right-edge clipping on Esc cancel or reduced-motion double-click reset).
        if (_panelFixedEnvelopeActive && _gpuResizeScaleTransform is not null && _gpuResizeTranslateTransform is not null)
        {
            ApplyGpuEnvelopeScaleTransform(requestedScale);
            return;
        }

        double cardWidth = HeroDeck.Width > 0 ? HeroDeck.Width : 636.0;
        double cardHeight = HeroDeck.Height > 0 ? HeroDeck.Height : 224.0;
        var layout = FullPanelResizePolicy.ResolveLayout(
            cardWidth,
            cardHeight,
            GetSourceFollowStripExtraHeight(),
            requestedScale,
            ResolveEffectivePanelWorkAreaDip());

        _activePanelScale = layout.RequestedScale;
        _effectivePanelScale = layout.EffectiveScale;

        PanelRoot.Margin = new Thickness(layout.MarginHorizontal, layout.MarginTop, layout.MarginHorizontal, layout.MarginBottom);
        WorkAreaScale.ScaleX = layout.EffectiveScale;
        WorkAreaScale.ScaleY = layout.EffectiveScale;
        Width = layout.WindowWidth;

        UpdateLayout();
        RepositionPanelAfterResize();
        PanelVisualBoundsChanged?.Invoke();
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

    private void ScheduleHoverLeaveFadeOut()
    {
        if (_hoverLeaveDebounceTimer is null)
        {
            _hoverLeaveDebounceTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(45)
            };
            _hoverLeaveDebounceTimer.Tick += HoverLeaveDebounceTimer_Tick;
        }
        _hoverLeaveDebounceTimer.Stop();
        _hoverLeaveDebounceTimer.Start();
    }

    private void CancelHoverLeaveFadeOut() => _hoverLeaveDebounceTimer?.Stop();

    private void HoverLeaveDebounceTimer_Tick(object? sender, EventArgs e)
    {
        _hoverLeaveDebounceTimer?.Stop();
        if (_isClosing || _isResizing || _isSpringResetting || !string.IsNullOrEmpty(_hoveredResizeEdge))
            return;

        ResetOtherResizeCues(activeEdge: null, animate: true);
        SetPanelOpticalSpotlightOpacity(outerTarget: 0.0, innerTarget: 0.0, durationMs: 180);
    }

    private void PanelResizeGrip_MouseEnter(object sender, MouseEventArgs e)
    {
        EnsurePanelResizeCursors();
        if (_isClosing || _isResizing || _isSpringResetting)
            return;

        if (sender is FrameworkElement { Tag: string edge })
        {
            CancelHoverLeaveFadeOut();
            string previousEdge = _hoveredResizeEdge;
            _hoveredResizeEdge = edge;
            SyncPanelResizeOpticalBrushes();
            UpdatePanelOpticalSpotlight(e, edge, activeDrag: false);
            if (!string.IsNullOrEmpty(previousEdge) && !string.Equals(previousEdge, edge, StringComparison.Ordinal))
                AnimateResizeCue(previousEdge, targetOpacity: 0.0, targetScale: 0.985, durationMs: 120);
            AnimateResizeCue(edge, targetOpacity: 0.58, targetScale: 1.0, durationMs: 140);
            SetPanelOpticalSpotlightOpacity(outerTarget: 0.28, innerTarget: 0.62, durationMs: 150);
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

        AnimateResizeCue(edge, targetOpacity: 0.0, targetScale: 0.985, durationMs: 140);
        if (string.IsNullOrEmpty(_hoveredResizeEdge) && !_isResizing && !_isSpringResetting)
            ScheduleHoverLeaveFadeOut();
    }

    private void PanelResizeGrip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        EnsurePanelResizeCursors();
        if (_isClosing || _panelGrab.HasValue || sender is not FrameworkElement grip || grip.Tag is not string edge)
            return;

        e.Handled = true;
        CancelHoverLeaveFadeOut();
        if (AudioFlyoutPopup is not null) SetAudioDock(false, false);
        if (MelodyHoverHintButton?.ContextMenu?.IsOpen == true) MelodyHoverHintButton.ContextMenu.IsOpen = false;

        if (e.ClickCount >= 2)
        {
            BeginPanelScaleSpringReset();
            return;
        }

        StopPanelScaleSpringReset();

        if (!grip.CaptureMouse() || !grip.IsMouseCaptured) return;
        _isResizing = true;
        _resizeDragCommitted = false;
        _activeResizeGrip = grip;
        _activeResizeEdge = edge;
        _hoveredResizeEdge = edge;
        _resizeStartScreenDip = GetResizeScreenCursorDip();
        _resizeStartScale = _effectivePanelScale;
        _resizeOriginalPersistedScale = _activePanelScale;
        _resizeWasAtDefaultDetent = Math.Abs(_effectivePanelScale - FullPanelPresentationSettings.DefaultPanelScale) < 0.002;
        // Escape-first detent: if starting at 100%, respond smoothly from pixel 1 with zero deadzone until escaping ±3.5%.
        _resizeDetentArmed = Math.Abs(_effectivePanelScale - FullPanelPresentationSettings.DefaultPanelScale) >= 0.005;
        _resizeHorizontalSymmetry = 1.0;
        _lastLiveResizeCommitTicks = 0;
        _pendingLiveResizeScale = double.NaN;

        SyncPanelResizeOpticalBrushes();
        UpdatePanelOpticalSpotlight(e, edge, activeDrag: true);
        ResetOtherResizeCues(edge, animate: ResolvePanelMotion().UseTransitions);
        AnimateResizeCue(edge, targetOpacity: 0.76, targetScale: 1.0, durationMs: 110);
        SetPanelOpticalSpotlightOpacity(outerTarget: 0.42, innerTarget: 0.78, durationMs: 120);
        SetPanelResizeRimGlow(targetOpacity: 0.24, durationMs: 150);

        if (TryBeginGpuPanelResizeEnvelope(FullPanelPresentationSettings.MinimumPanelScale, FullPanelPresentationSettings.MaximumPanelScale, edge))
        {
            _resizeHorizontalSymmetry = ComputeHorizontalSymmetryFactor();
            SubscribeGpuPanelDragRendering();
        }
    }

    private void PanelResizeGrip_MouseMove(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string hoverEdge } && !_isResizing)
        {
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

        Point cursor = GetResizeScreenCursorDip();
        double dx = cursor.X - _resizeStartScreenDip.X;
        double dy = cursor.Y - _resizeStartScreenDip.Y;
        if (!_resizeDragCommitted)
        {
            if (Math.Sqrt(dx * dx + dy * dy) < FullPanelResizePolicy.DragStartThresholdDip)
                return;
            _resizeDragCommitted = true;
            ShowPanelResizeScaleBadge(_effectivePanelScale, pulseDetent: false);
        }

        UpdatePanelOpticalSpotlight(e, _activeResizeEdge, activeDrag: true);

        double baseW = HeroDeck.Width > 0 ? HeroDeck.Width : 636.0;
        double baseH = HeroDeck.Height > 0 ? HeroDeck.Height : 224.0;
        double maxFit = FullPanelResizePolicy.ComputeMaxFitScale(baseW, baseH, GetSourceFollowStripExtraHeight(), ResolveEffectivePanelWorkAreaDip());

        if (_gpuResizeHasAnchorPlacement && (_pinnedPlacement.HasValue || _gpuResizeResolvedEdge is TaskbarEdge.Left or TaskbarEdge.Right))
        {
            var (_, top, bottom) = FullPanelResizePolicy.ComputeShadowMargins(_gpuResizeMaxFit);
            Rect card = ComputeStablePanelCardRectDip(_resizeStartScale);
            if (card.Top > _gpuResizeWorkPhys.Top / _gpuResizeDpiY + top + 1.5 &&
                card.Bottom < _gpuResizeWorkPhys.Bottom / _gpuResizeDpiY - bottom - 1.5)
                dy *= 2;
        }

        var (targetScale, snappedToDefault, nextArmed) = FullPanelResizePolicy.ComputeInteractiveDraggedScale(
            _resizeStartScale,
            _activeResizeEdge,
            dx,
            dy,
            baseW,
            baseH,
            maxFit,
            _resizeHorizontalSymmetry,
            _resizeDetentArmed,
            _resizeWasAtDefaultDetent);

        _resizeDetentArmed = nextArmed;
        bool enteredDetent = snappedToDefault && !_resizeWasAtDefaultDetent;
        _resizeWasAtDefaultDetent = snappedToDefault;
        _pendingLiveResizeScale = targetScale;

        if (_gpuResizeActive)
        {
            _gpuResizeTargetScale = targetScale;
            _gpuDragFrameDirty = true;
            if (enteredDetent)
            {
                _gpuDragFrameDirty = false;
                ApplyGpuPanelResizeFrame(targetScale, _activeResizeEdge);
                ShowPanelResizeScaleBadge(targetScale, pulseDetent: true);
            }
            return;
        }

        if (Math.Abs(targetScale - _effectivePanelScale) < 0.001 && !enteredDetent)
            return;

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
        if (_isResizing && ReferenceEquals(sender, _activeResizeGrip)) CancelActivePanelResize();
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
        bool wasCommitted = _resizeDragCommitted;
        var grip = _activeResizeGrip;
        string edge = _activeResizeEdge;
        double startScale = _resizeStartScale;
        double pendingScale = _pendingLiveResizeScale;

        _isResizing = false;
        if (wasResizing && !_isClosing) ReviewPanelFocusAfterPopup();
        _resizeDragCommitted = false;
        _activeResizeGrip = null;
        _activeResizeEdge = string.Empty;
        _pendingLiveResizeScale = double.NaN;

        double finalTargetScale = double.IsFinite(pendingScale) ? pendingScale : _effectivePanelScale;
        if (_gpuResizeActive)
        {
            double commitScale = persist && wasCommitted && !_isClosing ? finalTargetScale : _resizeOriginalPersistedScale;
            EndGpuPanelResizeEnvelope(commitScale);
            if (persist && wasCommitted && !_isClosing)
                ShowPanelResizeScaleBadge(_effectivePanelScale, pulseDetent: false);
        }
        else if (wasResizing && wasCommitted && persist && !_isClosing && double.IsFinite(pendingScale) && Math.Abs(pendingScale - _effectivePanelScale) >= 0.001)
        {
            ApplyPanelLiveScale(pendingScale);
            ShowPanelResizeScaleBadge(_effectivePanelScale, pulseDetent: false);
        }

        // Release capture strictly AFTER geometry commit so WPF never fires spurious MouseLeave/MouseEnter against mid-drag coordinates.
        if (grip is { IsMouseCaptured: true })
            grip.ReleaseMouseCapture();

        SetPanelResizeRimGlow(targetOpacity: 0.0, durationMs: 200);
        if (!string.IsNullOrEmpty(edge))
        {
            if (grip is { IsMouseOver: true } && !_isClosing)
            {
                _hoveredResizeEdge = edge;
                AnimateResizeCue(edge, targetOpacity: 0.58, targetScale: 1.0, durationMs: 160);
                SetPanelOpticalSpotlightOpacity(outerTarget: 0.28, innerTarget: 0.62, durationMs: 180);
            }
            else
            {
                AnimateResizeCue(edge, targetOpacity: 0.0, targetScale: 0.985, durationMs: 160);
                SetPanelOpticalSpotlightOpacity(outerTarget: 0.0, innerTarget: 0.0, durationMs: 180);
            }
        }
        else
        {
            SetPanelOpticalSpotlightOpacity(outerTarget: 0.0, innerTarget: 0.0, durationMs: 180);
        }

        if (_resizeBadgeVisible && !_isClosing)
            SchedulePanelResizeBadgeHide();

        if (!_isClosing)
            PanelVisualBoundsChanged?.Invoke();

        if (!wasResizing || !wasCommitted || !persist || _isClosing)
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
        double maxFit = FullPanelResizePolicy.ComputeMaxFitScale(baseW, baseH, GetSourceFollowStripExtraHeight(), ResolveEffectivePanelWorkAreaDip());
        double targetEffective = Math.Min(FullPanelPresentationSettings.DefaultPanelScale, maxFit);

        if (Math.Abs(_effectivePanelScale - targetEffective) < 0.001)
        {
            PersistPanelScale(FullPanelPresentationSettings.DefaultPanelScale);
            ShowPanelResizeScaleBadge(_effectivePanelScale, pulseDetent: true);
            SchedulePanelResizeBadgeHide();
            return;
        }

        var motion = ResolvePanelMotion();
        if (!motion.UseTransitions || HardwarePerformanceTierPolicy.CurrentTier == HardwarePerformanceTier.Minimal || !IsVisible)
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

        double envMin = Math.Min(_springResetFromScale, _springResetTargetScale) - 0.04;
        double envMax = Math.Max(_springResetFromScale, _springResetTargetScale) + 0.04;
        TryBeginGpuPanelResizeEnvelope(envMin, envMax, string.Empty);

        SyncPanelResizeOpticalBrushes();
        SetPanelResizeRimGlow(targetOpacity: 0.24, durationMs: 120);
        ShowPanelResizeScaleBadge(_effectivePanelScale, pulseDetent: false);
        _nextOnPanelResizeSpringResetTickTick = 0;
        CompositionTarget.Rendering += OnPanelResizeSpringResetTick;
    }

    private long _nextOnPanelResizeSpringResetTickTick;

    private void OnPanelResizeSpringResetTick(object? sender, EventArgs e)
    {
        if (!_isSpringResetting || _isClosing || _surfaceDisposed || !IsVisible)
        {
            StopPanelScaleSpringReset();
            return;
        }

        if (!AFMediaBar.Classes.Services.DisplayRefreshRatePolicy.AcceptAnimationFrame(ref _nextOnPanelResizeSpringResetTickTick, Stopwatch.GetTimestamp())) return;
        double elapsedMs = Stopwatch.GetElapsedTime(_springResetStartTicks).TotalMilliseconds;
        double normalized = elapsedMs / FullPanelResizePolicy.SpringResetDurationMs;

        if (normalized >= 1.0)
        {
            StopPanelScaleSpringReset(restoreEnvelope: false);
            EndGpuPanelResizeEnvelope(FullPanelPresentationSettings.DefaultPanelScale);
            PersistPanelScale(FullPanelPresentationSettings.DefaultPanelScale);
            SetPanelResizeRimGlow(targetOpacity: 0.0, durationMs: 220);
            ShowPanelResizeScaleBadge(_effectivePanelScale, pulseDetent: true);
            SchedulePanelResizeBadgeHide();
            return;
        }

        double currentScale = FullPanelResizePolicy.EvaluateResetScale(_springResetFromScale, _springResetTargetScale, normalized);
        if (_gpuResizeActive)
            ApplyGpuPanelResizeFrame(currentScale, string.Empty);
        else
            ApplyPanelLiveScale(currentScale);
        ShowPanelResizeScaleBadge(_effectivePanelScale, pulseDetent: false);
    }

    private void StopPanelScaleSpringReset(bool restoreEnvelope = true)
    {
        if (!_isSpringResetting)
            return;

        _isSpringResetting = false;
        if (!_isClosing) ReviewPanelFocusAfterPopup();
        CompositionTarget.Rendering -= OnPanelResizeSpringResetTick;
        if (restoreEnvelope && _gpuResizeActive && !_isResizing)
            EndGpuPanelResizeEnvelope(_effectivePanelScale);
    }

    private void CancelResizeForPanelPlacement()
    {
        CancelActivePanelResize();
        StopPanelScaleSpringReset();
        // An interrupted spring no longer runs its last frame, which normally
        // clears the rim and schedules dismissal of the percentage badge.
        SetPanelResizeRimGlow(0, 0, forceAnimate: false);
        HidePanelResizeScaleBadge(animate: false);
        _activePanelScale = PanelPreferences.Normalize().PanelScale;
    }

    private void CleanupPanelResizeForClose()
    {
        EndPanelDrag(commit: false, reposition: false);
        CancelHoverLeaveFadeOut();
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
        CancelHoverLeaveFadeOut();
        CleanupPanelResizeForClose();
        UnsubscribeGpuPanelDragRendering();
        _gpuResizeActive = false;
        _panelFixedEnvelopeActive = false;
        _lastEnvPhysX = _lastEnvPhysY = int.MinValue;
        _lastEnvPhysW = _lastEnvPhysH = -1;
        if (PanelStack is not null)
            PanelStack.RenderTransform = null;
        if (_hoverLeaveDebounceTimer is not null)
        {
            _hoverLeaveDebounceTimer.Stop();
            _hoverLeaveDebounceTimer.Tick -= HoverLeaveDebounceTimer_Tick;
            _hoverLeaveDebounceTimer = null;
        }
        if (_resizeBadgeHideTimer is not null)
        {
            _resizeBadgeHideTimer.Stop();
            _resizeBadgeHideTimer.Tick -= ResizeBadgeHideTimer_Tick;
            _resizeBadgeHideTimer = null;
        }
        if (PanelResizeActiveRimGlow is not null) PanelResizeActiveRimGlow.BorderBrush = null;
        if (PanelResizeDetentFlashRim is not null) PanelResizeDetentFlashRim.BorderBrush = null;
        if (PanelResizeOpticalOuterHalo is not null) PanelResizeOpticalOuterHalo.BorderBrush = null;
        if (PanelResizeOpticalInnerEdge is not null) PanelResizeOpticalInnerEdge.BorderBrush = null;
        if (PanelResizeScaleBadge is not null) PanelResizeScaleBadge.BorderBrush = null;
        if (PanelResizeScaleGaugeFill is not null) PanelResizeScaleGaugeFill.Background = null;
        if (PanelResizeScaleGaugeHomeTick is not null) PanelResizeScaleGaugeHomeTick.Background = null;
        _lastOpticalResizeField = null;
        _panelOpticalOuterSpotlight = null;
        _panelOpticalInnerSpotlight = null;
        _panelBadgeBorderBrush = null;
        _panelGaugeFillBrush = null;
        _panelDetentTickBrush = null;
        _gpuResizeScaleTransform = null;
        _gpuResizeTranslateTransform = null;
        _gpuResizeTransformGroup = null;
    }
}
