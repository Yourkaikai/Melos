using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AFMediaBar.Classes.Interop;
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
/// 工作区等比防溢出与阴影留白保护、微进度条宽度以及 QuarticEase 复位弹性曲线。
/// Pure geometry and motion policy for free-drag resizing of the expanded taskbar panel:
/// drag-delta conversion, 100% magnetic detent, work-area fit clamping with proportional shadow margins,
/// telemetry micro-gauge geometry, and QuarticEase spring-reset progression.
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
    internal const double SpringResetDurationMs = 240.0;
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

        // Account for both proportional shadow growth (+2px ceiling headroom) and minimum shadow floors
        // so the scaled card + shadows never overflow the monitor work area at any scale or DPI.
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

    /// <summary>QuarticEase EaseOut progression: rapid tactile response with silky cushioned landing.</summary>
    internal static double EvaluateResetSpringProgress(double normalizedTime)
    {
        double t = double.IsFinite(normalizedTime) ? Math.Clamp(normalizedTime, 0.0, 1.0) : 1.0;
        double inv = 1.0 - t;
        return 1.0 - inv * inv * inv * inv;
    }

    internal static double EvaluateResetScale(double fromScale, double targetScale, double normalizedTime)
    {
        double progress = EvaluateResetSpringProgress(normalizedTime);
        return fromScale + (targetScale - fromScale) * progress;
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
    private static readonly SolidColorBrush DarkResizeBadgeBg = CreateFrozenBrush(Color.FromArgb(0xDE, 0x14, 0x18, 0x22));
    private static readonly SolidColorBrush DarkResizeBadgeBorder = CreateFrozenBrush(Color.FromArgb(0x32, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush LightResizeBadgeBg = CreateFrozenBrush(Color.FromArgb(0xEA, 0xF6, 0xF8, 0xFC));
    private static readonly SolidColorBrush LightResizeBadgeBorder = CreateFrozenBrush(Color.FromArgb(0x28, 0x18, 0x1C, 0x24));
    private static readonly SolidColorBrush DarkResizeGaugeTrack = CreateFrozenBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush LightResizeGaugeTrack = CreateFrozenBrush(Color.FromArgb(0x20, 0x18, 0x1C, 0x24));

    private double _activePanelScale = FullPanelPresentationSettings.DefaultPanelScale;
    private double _effectivePanelScale = FullPanelPresentationSettings.DefaultPanelScale;
    private bool _isResizing;
    private FrameworkElement? _activeResizeGrip;
    private string _activeResizeEdge = string.Empty;
    private Point _resizeStartScreenDip;
    private double _resizeStartScale = FullPanelPresentationSettings.DefaultPanelScale;
    private double _resizeOriginalPersistedScale = FullPanelPresentationSettings.DefaultPanelScale;
    private bool _resizeWasAtDefaultDetent = true;
    private bool _isSpringResetting;
    private long _springResetStartTicks;
    private double _springResetFromScale = FullPanelPresentationSettings.DefaultPanelScale;
    private double _springResetTargetScale = FullPanelPresentationSettings.DefaultPanelScale;
    private DispatcherTimer? _resizeBadgeHideTimer;
    private int _resizeBadgeVersion;
    private bool _resizeBadgeVisible;
    private int _lastResizeBadgePercent = -1;

    private static CubicEase CreateFrozenResizeEaseOut()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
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
            AnimateResizeCue(edge, 0.0, 0.88, 160, forceAnimate: animate);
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

    private void SyncPanelResizeBadgeSurface()
    {
        if (PanelResizeScaleBadge is null || PanelResizeScaleGaugeBg is null)
            return;

        bool light = _activeColorField.IsLightSurface;
        PanelResizeScaleBadge.Background = light ? LightResizeBadgeBg : DarkResizeBadgeBg;
        PanelResizeScaleBadge.BorderBrush = light ? LightResizeBadgeBorder : DarkResizeBadgeBorder;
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

        PanelResizeScaleGaugeFill.Width = FullPanelResizePolicy.ComputeGaugeFillWidth(scale);
        if (PanelResizeScaleGaugeHomeTick is not null)
        {
            bool atDefault = Math.Abs(scale - FullPanelPresentationSettings.DefaultPanelScale) < 0.002;
            PanelResizeScaleGaugeHomeTick.Opacity = atDefault ? 0.96 : 0.56;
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
            PulsePanelResizeScaleBadgeDetent();
    }

    private void PulsePanelResizeScaleBadgeDetent()
    {
        if (PanelResizeScaleBadgeScale is null || _isClosing || !IsVisible)
            return;

        int version = _resizeBadgeVersion;
        var upDur = TimeSpan.FromMilliseconds(72);
        var downDur = TimeSpan.FromMilliseconds(118);
        GlassControlMotion.Animate(PanelResizeScaleBadgeScale, ScaleTransform.ScaleXProperty, 1.07, upDur, true, easing: ResizeEaseOut, completed: () =>
        {
            if (!_isClosing && _resizeBadgeVisible && _resizeBadgeVersion == version)
                GlassControlMotion.Animate(PanelResizeScaleBadgeScale, ScaleTransform.ScaleXProperty, 1.0, downDur, true, easing: ResizeEaseOut);
        });
        GlassControlMotion.Animate(PanelResizeScaleBadgeScale, ScaleTransform.ScaleYProperty, 1.07, upDur, true, easing: ResizeEaseOut, completed: () =>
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
        if (_isClosing || _isResizing || _isSpringResetting)
            return;

        if (sender is FrameworkElement { Tag: string edge })
            AnimateResizeCue(edge, targetOpacity: 0.60, targetScale: 1.0, durationMs: 140);
    }

    private void PanelResizeGrip_MouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string edge })
            return;

        if (_isResizing && ReferenceEquals(sender, _activeResizeGrip))
            return;

        AnimateResizeCue(edge, targetOpacity: 0.0, targetScale: 0.88, durationMs: 180);
    }

    private void PanelResizeGrip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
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
        _resizeStartScreenDip = GetResizeScreenCursorDip();
        _resizeStartScale = _effectivePanelScale;
        _resizeOriginalPersistedScale = _activePanelScale;
        _resizeWasAtDefaultDetent = Math.Abs(_effectivePanelScale - FullPanelPresentationSettings.DefaultPanelScale) < 0.002;

        grip.CaptureMouse();
        ResetOtherResizeCues(edge, animate: ResolvePanelMotion().UseTransitions);
        AnimateResizeCue(edge, targetOpacity: 0.96, targetScale: 1.06, durationMs: 120);
        SetPanelResizeRimGlow(targetOpacity: 0.45, durationMs: 150);
        ShowPanelResizeScaleBadge(_effectivePanelScale, pulseDetent: false);
    }

    private void PanelResizeGrip_MouseMove(object sender, MouseEventArgs e)
    {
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

        if (Math.Abs(targetScale - _effectivePanelScale) < 0.001 && !enteredDetent)
            return;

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

    private void CancelActivePanelResize(bool restoreStartScale)
    {
        if (!_isResizing)
            return;

        double originalScale = _resizeOriginalPersistedScale;
        FinishActivePanelResize(persist: false);

        if (restoreStartScale && !_isClosing && Math.Abs(_activePanelScale - originalScale) >= 0.001)
        {
            ApplyPanelLiveScale(originalScale);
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

        _isResizing = false;
        _activeResizeGrip = null;
        _activeResizeEdge = string.Empty;

        if (grip is { IsMouseCaptured: true })
            grip.ReleaseMouseCapture();

        SetPanelResizeRimGlow(targetOpacity: 0.0, durationMs: 180);

        if (!string.IsNullOrEmpty(edge))
        {
            bool stillHovered = grip?.IsMouseOver == true && !_isClosing && IsVisible;
            if (stillHovered)
                AnimateResizeCue(edge, targetOpacity: 0.60, targetScale: 1.0, durationMs: 160);
            else
                AnimateResizeCue(edge, targetOpacity: 0.0, targetScale: 0.88, durationMs: 180);
        }

        if (_resizeBadgeVisible && !_isClosing)
            SchedulePanelResizeBadgeHide();

        if (!wasResizing || !persist || _isClosing)
            return;

        // Skip redundant disk writes when a grip was merely clicked (e.g. first click of double-click reset).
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

        SetPanelResizeRimGlow(targetOpacity: 0.36, durationMs: 120);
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
            SetPanelResizeRimGlow(targetOpacity: 0.0, durationMs: 180);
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
        ResetOtherResizeCues(activeEdge: null, animate: false);
        SetPanelResizeRimGlow(targetOpacity: 0.0, durationMs: 0, forceAnimate: false);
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
