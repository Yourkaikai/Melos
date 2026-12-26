using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace AFMediaBar.Views.Windows;

/// <summary>
/// 独立透明分层覆盖窗口，驱动播放器卡片沿跨屏抛物线轨迹飞向目标显示器并展开为专辑色域幕布，
/// 在幕布下方无缝拉起 <see cref="FocusLyricsWindow"/> 以完全遮蔽 WebView2 冷启动黑闪。
/// Standalone transparent layered overlay window that flies a captured player card along a parabolic arc
/// across single or mixed-DPI multi-monitor setups, blooms into the album's Rothko color field, and spawns
/// <see cref="FocusLyricsWindow"/> underneath to conceal WebView2 cold-start flicker.
/// </summary>
public sealed class FocusFlightTransitionWindow : Window
{
    private const int HwndTopmost = -1;
    private const int WsExToolWindow = 0x00000080;
    private const int MaxCaptureEdgePixels = 2048;
    private const double MaxGutterPixels = 96.0;
    private const double MaxStationarySurfaceEdgePixels = 4096.0;
    private const double MaxStationarySurfaceAreaPixels = 4096.0 * 2400.0;
    private const double MaxCurtainHoldAfterLandingMs = 420.0;
    private const double MinCurtainHoldAfterLandingMs = 50.0;

    private static FocusFlightTransitionWindow? _activeFlight;

    /// <summary>当前是否正在执行跨屏飞入动画。/ Whether a Focus flight transition is currently in progress.</summary>
    public static bool IsFlightActive => _activeFlight is { _closed: false, _cancelled: false };

    private readonly MediaSessionService _mediaSessionService;
    private readonly Window? _sourceWindow;
    private readonly bool _dismissSourceWindow;
    private readonly Action? _onFlightStarted;
    private readonly Action? _onFlightCompleted;
    private readonly Rect _startRect;
    private readonly Rect _targetRect;
    private readonly Rect _stationaryCanvasRect;
    private readonly bool _useStationaryCanvas;
    private readonly MonitorUtil.MonitorInfo _targetMonitor;
    private readonly double _startCornerRadiusPhysical;

    private readonly Grid _rootContainer;
    private readonly Canvas _stationaryCanvas;
    private readonly Grid _flightStage;
    private readonly TranslateTransform _stageTranslate;
    private readonly RotateTransform _tiltTransform;
    private readonly Border _glowHalo;
    private readonly Border _cardVessel;
    private readonly Grid _vesselClipGrid;
    private readonly RectangleGeometry _clipGeometry;
    private readonly Border _ambientBaseLayer;
    private readonly Grid _ambientAuraLayer;
    private readonly Image _cardSnapshotImage;
    private readonly Viewbox? _carriedLine;
    private readonly Border _rimBorder;

    private IntPtr _hwnd;
    private DpiScale _stationaryCanvasDpi;
    private long _flightStartTimestamp;
    private long _landingTimestamp;
    private long _fadeStartTimestamp;
    private TimeSpan _lastRenderingTime = TimeSpan.MinValue;
    private double _lastAppliedProgress;
    private (int X, int Y, int W, int H)? _lastPhysicalWindowRect;
    private int _lastPadX;
    private int _lastPadY;
    private bool _flightStarted;
    private bool _focusOpened;
    private bool _focusReadySignaled;
    private bool _landingApplied;
    private bool _isApplyingFrame;
    private bool _dpiChangedDuringApply;
    private bool _cancelled;
    private bool _closed;

    /// <summary>
    /// 从当前卡片控件起飞并打开全屏专注窗口；若环境关闭动画、开启高对比度或无法采样源卡片，则直接回退打开专注窗口。
    /// Launches the cross-screen flying card transition from a player card element and opens Focus mode;
    /// falls back immediately to <see cref="FocusLyricsWindow.Open"/> when animations are disabled, high contrast is active,
    /// or the source element cannot be captured.
    /// </summary>
    /// <param name="sourceWindow">承载源卡片的窗口（若为完整面板将在首帧呈现后无痕关闭）。/ Window hosting the source card (transient full panels are dismissed seamlessly after the first overlay frame).</param>
    /// <param name="cardElement">要截图并飞出的卡片视觉元素。/ Visual card element to capture and fly across displays.</param>
    /// <param name="mediaSessionService">传给专注歌词窗口的媒体会话服务。/ Media session service passed to the Focus lyrics window.</param>
    /// <param name="fieldStart">专辑色域幕布顶部起始色。/ Top start color of the album Rothko field.</param>
    /// <param name="fieldMid">专辑色域幕布中段主色。/ Midtone body color of the album Rothko field.</param>
    /// <param name="fieldEnd">专辑色域幕布底部沉色。/ Bottom depth color of the album Rothko field.</param>
    /// <param name="accentGlow">飞行光晕与色域柔光的专辑点缀色。/ Album accent tint used for airborne halo and ambient bloom.</param>
    /// <param name="target">目标显示器选择策略（自动、副屏或主屏）。/ Target display selection strategy (Auto, Secondary, or Primary).</param>
    /// <param name="explicitTargetMonitor">可选的显式目标显示器；提供时优先覆盖策略解析结果。/ Optional explicit target monitor overriding policy resolution when usable.</param>
    public static void FlyAndOpen(
        Window? sourceWindow,
        FrameworkElement? cardElement,
        MediaSessionService mediaSessionService,
        Color fieldStart,
        Color fieldMid,
        Color fieldEnd,
        Color accentGlow,
        FocusDisplayTarget target = FocusDisplayTarget.Auto,
        MonitorUtil.MonitorInfo? explicitTargetMonitor = null)
    {
        FlyFromElement(
            sourceWindow,
            cardElement,
            mediaSessionService,
            fieldStart,
            fieldMid,
            fieldEnd,
            accentGlow,
            startCornerRadius: FocusFlightPathPolicy.DefaultStartCornerRadius,
            dismissSourceWindow: sourceWindow is TaskbarFullPanelWindow,
            onFlightStarted: null,
            onFlightCompleted: null,
            target: target,
            explicitTargetMonitor: explicitTargetMonitor);
    }

    /// <summary>
    /// 通用元素起飞入口，供完整面板或桌面独立音乐卡片复用到同一套跨屏飞入专注过渡动画。
    /// Reusable element-flight entry point shared by the full panel and standalone desktop music cards
    /// to trigger the same cross-screen Focus transition.
    /// </summary>
    /// <param name="sourceWindow">承载源元素的窗口。/ Window hosting the source card element.</param>
    /// <param name="cardElement">要截图并飞出的卡片视觉元素。/ Visual element to capture and animate.</param>
    /// <param name="mediaSessionService">媒体会话服务实例。/ Media session service instance.</param>
    /// <param name="fieldStart">专辑色域幕布起始色。/ Starting color of the ambient color field.</param>
    /// <param name="fieldMid">专辑色域幕布中段色。/ Midtone color of the ambient color field.</param>
    /// <param name="fieldEnd">专辑色域幕布末尾色。/ Ending color of the ambient color field.</param>
    /// <param name="accentGlow">专辑点缀光晕色。/ Accent glow color.</param>
    /// <param name="startCornerRadius">源卡片起始圆角半径（DIP）。/ Source card starting corner radius in DIPs.</param>
    /// <param name="dismissSourceWindow">首帧绘制完成后是否立即隐藏并关闭源窗口。/ Whether to hide and close the source window immediately after the first frame paints.</param>
    /// <param name="onFlightStarted">首帧落屏并正式起飞时的可选回调。/ Optional callback invoked once the first frame renders and flight begins.</param>
    /// <param name="onFlightCompleted">过渡窗口完全淡出并关闭后的可选回调。/ Optional callback invoked when the overlay finishes fading out and closes.</param>
    /// <param name="target">目标显示器选择策略（自动、副屏或主屏）。/ Target display selection strategy (Auto, Secondary, or Primary).</param>
    /// <param name="explicitTargetMonitor">可选的显式目标显示器；提供时优先覆盖策略解析结果。/ Optional explicit target monitor overriding policy resolution when usable.</param>
    public static void FlyFromElement(
        Window? sourceWindow,
        FrameworkElement? cardElement,
        MediaSessionService mediaSessionService,
        Color fieldStart,
        Color fieldMid,
        Color fieldEnd,
        Color accentGlow,
        double startCornerRadius = FocusFlightPathPolicy.DefaultStartCornerRadius,
        bool dismissSourceWindow = false,
        Action? onFlightStarted = null,
        Action? onFlightCompleted = null,
        FocusDisplayTarget target = FocusDisplayTarget.Auto,
        MonitorUtil.MonitorInfo? explicitTargetMonitor = null)
    {
        ArgumentNullException.ThrowIfNull(mediaSessionService);

        // Guard 1: Ignore duplicate clicks while a flight is already airborne (prevents overlapping/restarting flights).
        if (IsFlightActive)
            return;

        IntPtr sourceHandle = sourceWindow is not null
            ? new WindowInteropHelper(sourceWindow).Handle
            : IntPtr.Zero;
        MonitorUtil.MonitorInfo targetMonitor = explicitTargetMonitor is { } explicitMon && HasUsableMonitor(explicitMon)
            ? explicitMon
            : FocusFlightPathPolicy.ResolveFocusTargetMonitor(sourceHandle, target);
        MonitorUtil.MonitorInfo? fallbackTarget = HasUsableMonitor(targetMonitor) ? targetMonitor : null;

        void OpenDirect()
        {
            FocusLyricsWindow.Open(mediaSessionService, fallbackTarget);
            DismissSource(sourceWindow, dismissSourceWindow);
            onFlightStarted?.Invoke();
            onFlightCompleted?.Invoke();
        }

        // Guard 2: If Focus Mode is already open, bring it to front / move cleanly without re-flying a duplicate card!
        if (FocusLyricsWindow.IsOpen)
        {
            FocusLyricsWindow.TryActivateExisting(fallbackTarget, enterFullscreen: sourceWindow is TaskbarFullPanelWindow);
            DismissSource(sourceWindow, dismissSourceWindow);
            onFlightCompleted?.Invoke();
            return;
        }

        if (SystemParameters.HighContrast ||
            sourceWindow is GameCapsuleWindow && !MotionPolicy.ResolveCurrent().UseDecorativeEffects ||
            !SystemParameters.ClientAreaAnimation ||
            sourceWindow is null ||
            !sourceWindow.IsVisible ||
            cardElement is null ||
            !cardElement.IsVisible ||
            PresentationSource.FromVisual(cardElement) is null)
        {
            OpenDirect();
            return;
        }

        if (!TryCaptureCardBounds(cardElement, out Rect startRect, out DpiScale sourceDpi))
        {
            OpenDirect();
            return;
        }

        var targetRect = targetMonitor.monitorArea;
        if (targetRect.IsEmpty || targetRect.Width <= 0 || targetRect.Height <= 0)
        {
            OpenDirect();
            return;
        }

        BitmapSource? snapshot;
        using (new UiFreezeWatchdog.Operation("Focus.Capture"))
            snapshot = TryCaptureCardSnapshot(cardElement, sourceDpi);
        if (snapshot is null)
        {
            OpenDirect();
            return;
        }

        // Convert source DIP corner radius into physical pixels using the card's actual on-screen scale
        // (including any LayoutTransform such as WorkAreaScale) so corner curvature stays invariant across DPI changes.
        double effectiveScale = cardElement.ActualHeight > 0
            ? Math.Max(0.5, startRect.Height / cardElement.ActualHeight)
            : Math.Max(0.5, (sourceDpi.DpiScaleX + sourceDpi.DpiScaleY) * 0.5);
        double safeStartRadius = double.IsFinite(startCornerRadius)
            ? Math.Max(0.0, startCornerRadius)
            : FocusFlightPathPolicy.DefaultStartCornerRadius;
        double startCornerRadiusPhysical = safeStartRadius * effectiveScale;

        var overlay = new FocusFlightTransitionWindow(
            sourceWindow,
            mediaSessionService,
            snapshot,
            startRect,
            targetRect,
            targetMonitor,
            startCornerRadiusPhysical,
            sourceDpi,
            fieldStart,
            fieldMid,
            fieldEnd,
            accentGlow,
            dismissSourceWindow,
            onFlightStarted,
            onFlightCompleted);

        _activeFlight = overlay;
        try { overlay.Launch(); }
        catch (Exception ex)
        {
            AppLogService.Current?.Warn("FocusFlight", ex.Message);
            overlay._cancelled = true;
            try { overlay.Close(); }
            catch (InvalidOperationException) { }
            finally { overlay.ReleaseFlight(); }
            if (!overlay._focusOpened) OpenDirect();
        }
    }

    /// <summary>
    /// 直接接收 <see cref="PanelColorFieldPolicy.ColorFieldPalette"/> 配色方案的通用元素起飞重载。
    /// Convenience overload accepting a resolved <see cref="PanelColorFieldPolicy.ColorFieldPalette"/> directly.
    /// </summary>
    /// <param name="sourceWindow">承载源元素的窗口。/ Window hosting the source card element.</param>
    /// <param name="cardElement">要截图并飞出的卡片视觉元素。/ Visual element to capture and animate.</param>
    /// <param name="mediaSessionService">媒体会话服务实例。/ Media session service instance.</param>
    /// <param name="palette">完整播放器或桌面卡片解析出的专辑色域配色。/ Resolved album color-field palette.</param>
    /// <param name="startCornerRadius">源卡片起始圆角半径（DIP）。/ Source card starting corner radius in DIPs.</param>
    /// <param name="dismissSourceWindow">首帧绘制完成后是否立即隐藏并关闭源窗口。/ Whether to hide and close the source window immediately after the first frame paints.</param>
    /// <param name="onFlightStarted">首帧落屏并正式起飞时的可选回调。/ Optional callback invoked once flight starts.</param>
    /// <param name="onFlightCompleted">过渡窗口关闭后的可选回调。/ Optional callback invoked once the transition finishes.</param>
    /// <param name="target">目标显示器选择策略（自动、副屏或主屏）。/ Target display selection strategy (Auto, Secondary, or Primary).</param>
    /// <param name="explicitTargetMonitor">可选的显式目标显示器；提供时优先覆盖策略解析结果。/ Optional explicit target monitor overriding policy resolution when usable.</param>
    public static void FlyFromElement(
        Window? sourceWindow,
        FrameworkElement? cardElement,
        MediaSessionService mediaSessionService,
        PanelColorFieldPolicy.ColorFieldPalette palette,
        double startCornerRadius = FocusFlightPathPolicy.DefaultStartCornerRadius,
        bool dismissSourceWindow = false,
        Action? onFlightStarted = null,
        Action? onFlightCompleted = null,
        FocusDisplayTarget target = FocusDisplayTarget.Auto,
        MonitorUtil.MonitorInfo? explicitTargetMonitor = null)
    {
        FlyFromElement(
            sourceWindow,
            cardElement,
            mediaSessionService,
            palette.FieldStart,
            palette.FieldMid,
            palette.FieldEnd,
            palette.OuterAura,
            startCornerRadius,
            dismissSourceWindow,
            onFlightStarted,
            onFlightCompleted,
            target,
            explicitTargetMonitor);
    }

    /// <summary>
    /// 在触发控件旁弹出轻盈的专辑玻璃微胶囊，让多屏用户一键选择「飞到副屏」或「留在主屏」；
    /// 若当前仅连接单台显示器，则不弹任何菜单，立即回调 <see cref="FocusDisplayTarget.Primary"/>。
    /// Shows a sleek, album-tinted glass micro-pill near a trigger element on multi-monitor setups so the user can choose
    /// "Fly to secondary" or "Stay on primary"; on single-monitor setups, invokes <paramref name="onSelected"/> immediately
    /// with <see cref="FocusDisplayTarget.Primary"/> and displays no popup.
    /// </summary>
    /// <param name="ownerWindow">承载触发控件的窗口。/ Window hosting the trigger element.</param>
    /// <param name="triggerElement">用于就近定位微胶囊的按钮或视觉元素。/ Trigger button or element used to anchor the micro-pill.</param>
    /// <param name="fieldStart">专辑色域起始色。/ Album field start color.</param>
    /// <param name="fieldMid">专辑色域主色。/ Album field midtone color.</param>
    /// <param name="fieldEnd">专辑色域尾色。/ Album field end color.</param>
    /// <param name="accentGlow">专辑边缘光晕点缀色。/ Album accent glow tint.</param>
    /// <param name="onSelected">用户做出选择（或单屏自动决策）时的回调。/ Callback invoked with the selected display target.</param>
    public static void ShowTargetPickerNear(
        Window? ownerWindow,
        FrameworkElement? triggerElement,
        Color fieldStart,
        Color fieldMid,
        Color fieldEnd,
        Color accentGlow,
        Action<FocusDisplayTarget> onSelected)
    {
        FocusDisplayTargetPickerWindow.ShowNear(
            ownerWindow,
            triggerElement,
            fieldStart,
            fieldMid,
            fieldEnd,
            accentGlow,
            onSelected);
    }

    /// <summary>
    /// 直接接收 <see cref="PanelColorFieldPolicy.ColorFieldPalette"/> 的多屏目标选择器重载。
    /// Convenience overload of <see cref="ShowTargetPickerNear(Window?, FrameworkElement?, Color, Color, Color, Color, Action{FocusDisplayTarget})"/>
    /// accepting a resolved <see cref="PanelColorFieldPolicy.ColorFieldPalette"/>.
    /// </summary>
    /// <param name="ownerWindow">承载触发控件的窗口。/ Window hosting the trigger element.</param>
    /// <param name="triggerElement">用于就近定位微胶囊的按钮或视觉元素。/ Trigger button or element used to anchor the micro-pill.</param>
    /// <param name="palette">完整播放器或桌面卡片解析出的专辑色域配色。/ Resolved album color-field palette.</param>
    /// <param name="onSelected">用户做出选择（或单屏自动决策）时的回调。/ Callback invoked with the selected display target.</param>
    public static void ShowTargetPickerNear(
        Window? ownerWindow,
        FrameworkElement? triggerElement,
        PanelColorFieldPolicy.ColorFieldPalette palette,
        Action<FocusDisplayTarget> onSelected)
    {
        FocusDisplayTargetPickerWindow.ShowNear(
            ownerWindow,
            triggerElement,
            palette.FieldStart,
            palette.FieldMid,
            palette.FieldEnd,
            palette.OuterAura,
            onSelected);
    }

    private FocusFlightTransitionWindow(
        Window? sourceWindow,
        MediaSessionService mediaSessionService,
        BitmapSource cardSnapshot,
        Rect startRect,
        Rect targetRect,
        MonitorUtil.MonitorInfo targetMonitor,
        double startCornerRadiusPhysical,
        DpiScale sourceDpi,
        Color fieldStart,
        Color fieldMid,
        Color fieldEnd,
        Color accentGlow,
        bool dismissSourceWindow,
        Action? onFlightStarted,
        Action? onFlightCompleted)
    {
        _sourceWindow = sourceWindow;
        _mediaSessionService = mediaSessionService;
        _startRect = startRect;
        _targetRect = targetRect;
        _targetMonitor = targetMonitor;
        _startCornerRadiusPhysical = startCornerRadiusPhysical;
        _dismissSourceWindow = dismissSourceWindow;
        _onFlightStarted = onFlightStarted;
        _onFlightCompleted = onFlightCompleted;
        _stationaryCanvasDpi = sourceDpi;

        // Compute one fixed virtual-screen canvas covering start + arc + target monitor so the flight
        // never resizes the AllowsTransparency HWND per frame (zero D3D9Ex swapchain reallocations at 240 Hz).
        Rect union = Rect.Union(startRect, targetRect);
        double canvasLeft = Math.Floor(union.Left - 56.0);
        double canvasTop = Math.Floor(union.Top - 96.0);
        double canvasRight = Math.Ceiling(union.Right + 56.0);
        double canvasBottom = Math.Ceiling(union.Bottom + 56.0);
        _stationaryCanvasRect = new Rect(canvasLeft, canvasTop, Math.Max(1.0, canvasRight - canvasLeft), Math.Max(1.0, canvasBottom - canvasTop));
        _useStationaryCanvas = _stationaryCanvasRect.Width <= MaxStationarySurfaceEdgePixels &&
                               _stationaryCanvasRect.Height <= MaxStationarySurfaceEdgePixels &&
                               (_stationaryCanvasRect.Width * _stationaryCanvasRect.Height) <= MaxStationarySurfaceAreaPixels;

        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Manual;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        MinWidth = 0;
        MinHeight = 0;

        // Seed initial DIP dimensions before HWND creation.
        double initScaleX = Math.Max(0.5, sourceDpi.DpiScaleX);
        double initScaleY = Math.Max(0.5, sourceDpi.DpiScaleY);
        Rect initialBox = _useStationaryCanvas ? _stationaryCanvasRect : startRect;
        Left = initialBox.Left / initScaleX;
        Top = initialBox.Top / initScaleY;
        Width = Math.Max(1.0, initialBox.Width / initScaleX);
        Height = Math.Max(1.0, initialBox.Height / initScaleY);

        var opaqueStart = ToOpaque(fieldStart);
        var opaqueMid = ToOpaque(fieldMid);
        var opaqueEnd = ToOpaque(fieldEnd);
        var glowRgb = accentGlow;

        var rothkoFieldBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0.18, 0.0),
            EndPoint = new Point(0.92, 1.0),
            ColorInterpolationMode = ColorInterpolationMode.ScRgbLinearInterpolation
        };
        rothkoFieldBrush.GradientStops.Add(new GradientStop(opaqueStart, 0.0));
        rothkoFieldBrush.GradientStops.Add(new GradientStop(opaqueMid, 0.50));
        rothkoFieldBrush.GradientStops.Add(new GradientStop(opaqueEnd, 1.0));
        rothkoFieldBrush.Freeze();

        // Multi-stop radial brushes give smooth GPU bloom at full 4K without allocating BlurEffect render targets.
        var outerHaloBrush = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        outerHaloBrush.GradientStops.Add(new GradientStop(WithAlpha(glowRgb, 0x62), 0.0));
        outerHaloBrush.GradientStops.Add(new GradientStop(WithAlpha(glowRgb, 0x34), 0.45));
        outerHaloBrush.GradientStops.Add(new GradientStop(WithAlpha(glowRgb, 0x10), 0.78));
        outerHaloBrush.GradientStops.Add(new GradientStop(WithAlpha(glowRgb, 0x00), 1.0));
        outerHaloBrush.Freeze();

        var upperBloomBrush = new RadialGradientBrush
        {
            Center = new Point(0.24, 0.22),
            GradientOrigin = new Point(0.24, 0.22),
            RadiusX = 0.68,
            RadiusY = 0.64
        };
        upperBloomBrush.GradientStops.Add(new GradientStop(WithAlpha(glowRgb, 0x54), 0.0));
        upperBloomBrush.GradientStops.Add(new GradientStop(WithAlpha(opaqueStart, 0x26), 0.52));
        upperBloomBrush.GradientStops.Add(new GradientStop(WithAlpha(glowRgb, 0x00), 1.0));
        upperBloomBrush.Freeze();

        var lowerDepthBrush = new RadialGradientBrush
        {
            Center = new Point(0.80, 0.82),
            GradientOrigin = new Point(0.80, 0.82),
            RadiusX = 0.62,
            RadiusY = 0.62
        };
        lowerDepthBrush.GradientStops.Add(new GradientStop(WithAlpha(opaqueEnd, 0x48), 0.0));
        lowerDepthBrush.GradientStops.Add(new GradientStop(WithAlpha(opaqueMid, 0x18), 0.55));
        lowerDepthBrush.GradientStops.Add(new GradientStop(WithAlpha(opaqueEnd, 0x00), 1.0));
        lowerDepthBrush.Freeze();

        var rimBrush = new SolidColorBrush(Color.FromArgb(0x46, 0xFF, 0xFF, 0xFF));
        rimBrush.Freeze();

        _stageTranslate = new TranslateTransform(0.0, 0.0);
        _tiltTransform = new RotateTransform(0.0);
        var stageTransformGroup = new TransformGroup();
        stageTransformGroup.Children.Add(_tiltTransform);
        stageTransformGroup.Children.Add(_stageTranslate);

        _glowHalo = new Border
        {
            Margin = new Thickness(-14),
            Background = outerHaloBrush,
            Opacity = 0.0,
            IsHitTestVisible = false
        };

        _ambientBaseLayer = new Border
        {
            Background = rothkoFieldBrush,
            Opacity = 0.0,
            IsHitTestVisible = false
        };

        _ambientAuraLayer = new Grid
        {
            Opacity = 0.0,
            IsHitTestVisible = false
        };
        _ambientAuraLayer.Children.Add(new Rectangle { Fill = upperBloomBrush, IsHitTestVisible = false });
        _ambientAuraLayer.Children.Add(new Rectangle { Fill = lowerDepthBrush, IsHitTestVisible = false });

        _cardSnapshotImage = new Image
        {
            Source = cardSnapshot,
            Stretch = sourceWindow is GameCapsuleWindow ? Stretch.Uniform : Stretch.Fill,
            Opacity = 1.0,
            IsHitTestVisible = false
        };
        if (sourceWindow is GameCapsuleWindow)
        {
            // Keep the cover round and the type at its native aspect. The field,
            // not a bitmap of the controls, is what grows to fill the screen.
            _cardSnapshotImage.MaxWidth = startRect.Width / Math.Max(.5,sourceDpi.DpiScaleX) * 1.14;
            _cardSnapshotImage.MaxHeight = startRect.Height / Math.Max(.5,sourceDpi.DpiScaleY) * 1.14;
        }
        RenderOptions.SetBitmapScalingMode(_cardSnapshotImage, BitmapScalingMode.HighQuality);

        _rimBorder = new Border
        {
            BorderThickness = new Thickness(1),
            BorderBrush = rimBrush,
            Background = Brushes.Transparent,
            Opacity = 0.35,
            IsHitTestVisible = false
        };

        _clipGeometry = new RectangleGeometry();
        _vesselClipGrid = new Grid
        {
            ClipToBounds = true,
            Clip = _clipGeometry,
            IsHitTestVisible = false
        };
        _vesselClipGrid.Children.Add(_ambientBaseLayer);
        _vesselClipGrid.Children.Add(_ambientAuraLayer);
        _vesselClipGrid.Children.Add(_cardSnapshotImage);
        if (sourceWindow is GameCapsuleWindow capsule)
        {
            // Carry the actual line across the gap before the lyrics stage
            // paints. Keep it typeset, even when the source was scrolling.
            var control = capsule.Controls;
            var lyric = control.SongLyrics;
            bool showLyric = lyric.IsVisible && !string.IsNullOrWhiteSpace(lyric.Text);
            var text = showLyric ? lyric.Text : control.SongTitle.Text;
            if (!string.IsNullOrWhiteSpace(text))
            {
                bool light = .2126*opaqueMid.ScR+.7152*opaqueMid.ScG+.0722*opaqueMid.ScB > .22;
                _carriedLine = new Viewbox
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Stretch = Stretch.Uniform, Opacity = 0,
                    Child = new TextBlock
                    {
                        Text = text, FontSize = 48, FontWeight = FontWeights.Medium,
                        FontFamily = showLyric ? lyric.FontFamily : control.SongTitle.FontFamily,
                        Foreground = light ? Brushes.Black : Brushes.White
                    }
                };
                _vesselClipGrid.Children.Add(_carriedLine);
            }
        }
        _vesselClipGrid.Children.Add(_rimBorder);

        _cardVessel = new Border
        {
            Background = Brushes.Transparent,
            ClipToBounds = true,
            Child = _vesselClipGrid,
            IsHitTestVisible = false
        };
        _cardVessel.SizeChanged += OnCardVesselSizeChanged;

        _flightStage = new Grid
        {
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _useStationaryCanvas ? stageTransformGroup : _tiltTransform,
            IsHitTestVisible = false
        };
        _flightStage.Children.Add(_glowHalo);
        _flightStage.Children.Add(_cardVessel);

        _stationaryCanvas = new Canvas
        {
            Background = Brushes.Transparent,
            ClipToBounds = false,
            IsHitTestVisible = false
        };

        _rootContainer = new Grid
        {
            Background = Brushes.Transparent,
            IsHitTestVisible = false
        };
        if (_useStationaryCanvas)
        {
            _stationaryCanvas.Children.Add(_flightStage);
            _rootContainer.Children.Add(_stationaryCanvas);
        }
        else
        {
            _rootContainer.Children.Add(_flightStage);
        }

        Content = _rootContainer;

        SourceInitialized += OnSourceInitialized;
        ContentRendered += OnContentRendered;
        FocusLyricsWindow.StageReady += OnFocusStageReady;
    }

    private void OnFocusStageReady()
    {
        if (_closed || _cancelled) return;
        _focusReadySignaled = true;
    }

    private void Launch()
    {
        using var operation = new UiFreezeWatchdog.Operation("Focus.Launch");
        try
        {
            _hwnd = new WindowInteropHelper(this).EnsureHandle();
            ApplyExtendedWindowStyles(_hwnd);
            if (_useStationaryCanvas)
            {
                LockStationaryCanvasBounds(forceTopmost: true);
                ApplyStationaryFrame(0.0);
                Show();
                ApplyExtendedWindowStyles(_hwnd);
                LockStationaryCanvasBounds(forceTopmost: true);
                _stationaryCanvasDpi = VisualTreeHelper.GetDpi(this);
                ApplyStationaryFrame(0.0);
            }
            else
            {
                ApplyFrame(0.0, forceTopmost: true);
                Show();
                ApplyExtendedWindowStyles(_hwnd);
                ApplyFrame(0.0, forceTopmost: true);
            }
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Warn("FocusFlight", $"启动跨屏飞行过渡失败 / Focus flight launch failed: {ex.Message}");
            _cancelled = true;
            if (!_closed)
                Close();
            FocusLyricsWindow.Open(_mediaSessionService, HasUsableMonitor(_targetMonitor) ? _targetMonitor : null);
        }
    }

    private void LockStationaryCanvasBounds(bool forceTopmost)
    {
        if (_hwnd == IntPtr.Zero || _closed) return;
        int x = (int)Math.Round(_stationaryCanvasRect.Left);
        int y = (int)Math.Round(_stationaryCanvasRect.Top);
        int w = Math.Max(1, (int)Math.Round(_stationaryCanvasRect.Width));
        int h = Math.Max(1, (int)Math.Round(_stationaryCanvasRect.Height));
        uint flags = forceTopmost
            ? NativeMethods.SWP_NOACTIVATE
            : NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE;
        NativeMethods.SetWindowPos(_hwnd, HwndTopmost, x, y, w, h, flags);
        _lastPhysicalWindowRect = (x, y, w, h);
    }

    private FocusFlightFrame FlightAt(double progress) => _sourceWindow is GameCapsuleWindow
        ? CapsuleFlight.Frame(_startRect,_targetRect,progress,_startCornerRadiusPhysical)
        : FocusFlightPathPolicy.Evaluate(_startRect,_targetRect,progress,_startCornerRadiusPhysical);

    private void CarryLine(FocusFlightFrame frame,double scaleX,double scaleY)
    {
        if (_carriedLine == null)
        {
            _cardSnapshotImage.Opacity = frame.CardImageOpacity;
            return;
        }
        var (image,reveal) = CapsuleFlight.TypeHandoff(frame.AmbientFieldOpacity);
        _cardSnapshotImage.Opacity = image;
        _carriedLine.Opacity = .9*reveal;
        if (reveal <= 0) return;
        double open = Math.Clamp(frame.Height/_targetRect.Height,0,1);
        double lineHeight = Math.Min(_targetRect.Height*.079,_targetRect.Width*.084);
        _carriedLine.MaxHeight = Math.Min(frame.Height*.62,lineHeight*(.52+.48*Math.Sqrt(open)))/scaleY;
        _carriedLine.MaxWidth = frame.Width*.81/scaleX;
    }

    private void ApplyStationaryFrame(double progress)
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        _lastAppliedProgress = progress;
        var frame = FlightAt(progress);
        var dpi = _stationaryCanvasDpi.DpiScaleX > 0.1 ? _stationaryCanvasDpi : VisualTreeHelper.GetDpi(this);
        double scaleX = Math.Max(0.5, dpi.DpiScaleX);
        double scaleY = Math.Max(0.5, dpi.DpiScaleY);
        double meanScale = (scaleX + scaleY) * 0.5;

        double dipX = (frame.Left - _stationaryCanvasRect.Left) / scaleX;
        double dipY = (frame.Top - _stationaryCanvasRect.Top) / scaleY;
        double dipW = Math.Max(1.0, frame.Width / scaleX);
        double dipH = Math.Max(1.0, frame.Height / scaleY);

        _flightStage.Width = dipW;
        _flightStage.Height = dipH;
        _stageTranslate.X = dipX;
        _stageTranslate.Y = dipY;
        _tiltTransform.Angle = frame.TiltDegrees;

        double cornerRadiusDip = Math.Max(0.0, frame.CornerRadius / meanScale);
        _cardVessel.CornerRadius = new CornerRadius(cornerRadiusDip);
        _rimBorder.CornerRadius = new CornerRadius(cornerRadiusDip);
        _glowHalo.Margin = new Thickness(-frame.GlowOpacity * 14.0);
        _glowHalo.CornerRadius = new CornerRadius(cornerRadiusDip + 12.0);
        CarryLine(frame,scaleX,scaleY);
        if (frame.CardImageOpacity <= 0.001 && _cardSnapshotImage.Source is not null)
            _cardSnapshotImage.Source = null;

        double backingOpacity = frame.AmbientFieldOpacity <= 0.0
            ? 0.0
            : Math.Clamp(frame.AmbientFieldOpacity * 2.6, 0.0, 1.0);
        _ambientBaseLayer.Opacity = backingOpacity;
        _ambientAuraLayer.Opacity = frame.AmbientFieldOpacity;
        // The sleeve has an open seam and no rectangular housing. Let its
        // album field fill the gap before revealing the edge of Focus.
        var outline = _sourceWindow is DesktopMusicCardWindow or GameCapsuleWindow ? backingOpacity : 1;
        _glowHalo.Opacity = frame.GlowOpacity * outline;
        _rimBorder.Opacity = Math.Clamp(
            frame.CardImageOpacity * 0.35 + frame.GlowOpacity * 0.22,
            0.0,
            0.55) * outline * (cornerRadiusDip > 0.25 ? 1.0 : 0.0);

        SyncClipGeometry(dipW, dipH, cornerRadiusDip);
    }

    internal static void CancelActiveFlight()
    {
        if (_activeFlight is not { } previous)
            return;

        _activeFlight = null;
        previous._cancelled = true;
        if (!previous._closed)
        {
            try { previous.Close(); }
            catch (InvalidOperationException) { }
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        ApplyExtendedWindowStyles(_hwnd);
    }

    private void OnContentRendered(object? sender, EventArgs e)
    {
        ContentRendered -= OnContentRendered;
        if (_closed || _cancelled)
            return;

        // First frame is now committed on top of the source card at exact pixel coordinates;
        // hide/close the transient source panel immediately so there is zero double-card ghost.
        DismissSource(_sourceWindow, _dismissSourceWindow);
        _onFlightStarted?.Invoke();

        _flightStarted = true;
        _flightStartTimestamp = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnRendering;
    }

    private void OnCardVesselSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_closed)
            return;

        SyncClipGeometry(e.NewSize.Width, e.NewSize.Height);
    }

    private bool _canvasRelockPending;

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_closed)
            return;

        if (_useStationaryCanvas)
        {
            _stationaryCanvasDpi = newDpi;
            // SetWindowPos itself can deliver WM_DPICHANGED. Do not issue
            // another synchronous resize from that notification.
            if (_canvasRelockPending) return;
            _canvasRelockPending = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                _canvasRelockPending = false;
                if (_closed || _cancelled) return;
                LockStationaryCanvasBounds(forceTopmost: false);
                ApplyStationaryFrame(_lastAppliedProgress);
            }));
            return;
        }

        if (_isApplyingFrame)
        {
            // Defer corrective SetWindowPos until the outer ApplyFrame finishes so we never recurse inside WM_DPICHANGED.
            _dpiChangedDuringApply = true;
            return;
        }

        if (_lastPhysicalWindowRect is { } bounds && _hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(
                _hwnd,
                HwndTopmost,
                bounds.X,
                bounds.Y,
                bounds.W,
                bounds.H,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            ApplyVisualStateForFrame(
                FlightAt(_lastAppliedProgress),
                newDpi,
                _lastPadX,
                _lastPadY,
                updateMargin: true);
        }
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (_closed || _cancelled)
        {
            CompositionTarget.Rendering -= OnRendering;
            return;
        }

        if (e is RenderingEventArgs renderingArgs)
        {
            if (renderingArgs.RenderingTime == _lastRenderingTime)
                return;
            _lastRenderingTime = renderingArgs.RenderingTime;
        }

        double elapsedMs = Stopwatch.GetElapsedTime(_flightStartTimestamp).TotalMilliseconds;

        // Phase 1: Pure GPU flight arc at native refresh rate (zero WebView2 / Window creation stutter mid-air!)
        if (elapsedMs < FocusFlightPathPolicy.FlightDurationMilliseconds)
        {
            double progress = Math.Clamp(elapsedMs / FocusFlightPathPolicy.FlightDurationMilliseconds, 0.0, 1.0);
            if (_useStationaryCanvas)
                ApplyStationaryFrame(progress);
            else
                ApplyFrame(progress, forceTopmost: false);
            return;
        }

        // Phase 2: Land seamlessly onto 100% opaque Rothko curtain covering target display, THEN spawn Focus underneath.
        if (!_landingApplied)
        {
            _landingApplied = true;
            _landingTimestamp = Stopwatch.GetTimestamp();
            if (_useStationaryCanvas)
                ApplyStationaryFrame(1.0);
            else
                ApplyFrame(1.0, forceTopmost: false);
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(OpenFocusUnderneath));
        }

        if (!_focusOpened) return;

        // Phase 3: Hold the opaque curtain briefly until WebView2 paints its first frame (or ceiling timeout), then velvet fade-out.
        double sinceLandingMs = Stopwatch.GetElapsedTime(_landingTimestamp).TotalMilliseconds;
        bool readyToReveal = (_focusReadySignaled || FocusLyricsWindow.IsReadyForReveal) && sinceLandingMs >= MinCurtainHoldAfterLandingMs;
        if (_fadeStartTimestamp == 0)
        {
            if (!readyToReveal && sinceLandingMs < MaxCurtainHoldAfterLandingMs)
                return;
            _fadeStartTimestamp = Stopwatch.GetTimestamp();
        }

        double fadeElapsed = Stopwatch.GetElapsedTime(_fadeStartTimestamp).TotalMilliseconds;
        double fadeProgress = Math.Clamp(fadeElapsed / FocusFlightPathPolicy.ArrivalFadeDurationMilliseconds, 0.0, 1.0);
        double smoothFade = fadeProgress * fadeProgress * (3.0 - 2.0 * fadeProgress);
        // Retire this line just ahead of the first live line, avoiding double type.
        if (_carriedLine != null) _carriedLine.Opacity = .9 * Math.Max(0,1-3.4*fadeProgress);
        _rootContainer.Opacity = 1.0 - smoothFade;

        if (fadeProgress >= 1.0)
        {
            CompositionTarget.Rendering -= OnRendering;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { if (!_closed) Close(); }));
        }
    }

    private void ApplyFrame(double progress, bool forceTopmost)
    {
        if (_closed || _hwnd == IntPtr.Zero)
            return;

        _lastAppliedProgress = progress;
        var frame = FlightAt(progress);
        var dpi = VisualTreeHelper.GetDpi(this);
        ComputeGutterPixels(frame, dpi, out int padX, out int padY);

        int winX = (int)Math.Round(frame.Left) - padX;
        int winY = (int)Math.Round(frame.Top) - padY;
        int winW = Math.Max(1, (int)Math.Round(frame.Width) + padX * 2);
        int winH = Math.Max(1, (int)Math.Round(frame.Height) + padY * 2);

        _dpiChangedDuringApply = false;
        _isApplyingFrame = true;
        try
        {
            ApplyVisualStateForFrame(frame, dpi, padX, padY, updateMargin: true);

            uint flags = forceTopmost
                ? NativeMethods.SWP_NOACTIVATE
                : NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE;

            NativeMethods.SetWindowPos(_hwnd, HwndTopmost, winX, winY, winW, winH, flags);
            _lastPhysicalWindowRect = (winX, winY, winW, winH);
            _lastPadX = padX;
            _lastPadY = padY;

            if (_dpiChangedDuringApply)
            {
                // Window crossed onto a monitor with a different DPI: WPF resized to Windows' suggested rect inside
                // WM_DPICHANGED. Recompute DIP-scaled corner/gutter values for the new DPI and lock physical bounds.
                _dpiChangedDuringApply = false;
                var updatedDpi = VisualTreeHelper.GetDpi(this);
                ComputeGutterPixels(frame, updatedDpi, out padX, out padY);
                winX = (int)Math.Round(frame.Left) - padX;
                winY = (int)Math.Round(frame.Top) - padY;
                winW = Math.Max(1, (int)Math.Round(frame.Width) + padX * 2);
                winH = Math.Max(1, (int)Math.Round(frame.Height) + padY * 2);

                ApplyVisualStateForFrame(frame, updatedDpi, padX, padY, updateMargin: true);
                NativeMethods.SetWindowPos(_hwnd, HwndTopmost, winX, winY, winW, winH, flags);
                _lastPhysicalWindowRect = (winX, winY, winW, winH);
                _lastPadX = padX;
                _lastPadY = padY;
            }
        }
        finally
        {
            _isApplyingFrame = false;
        }
    }

    private void ApplyVisualStateForFrame(
        FocusFlightFrame frame,
        DpiScale dpi,
        int padX,
        int padY,
        bool updateMargin)
    {
        double scaleX = Math.Max(0.5, dpi.DpiScaleX);
        double scaleY = Math.Max(0.5, dpi.DpiScaleY);
        double meanScale = (scaleX + scaleY) * 0.5;

        if (updateMargin)
        {
            double marginX = padX / scaleX;
            double marginY = padY / scaleY;
            _flightStage.Margin = new Thickness(marginX, marginY, marginX, marginY);
        }

        double cornerRadiusDip = Math.Max(0.0, frame.CornerRadius / meanScale);
        _cardVessel.CornerRadius = new CornerRadius(cornerRadiusDip);
        _rimBorder.CornerRadius = new CornerRadius(cornerRadiusDip);
        _glowHalo.Margin = new Thickness(-frame.GlowOpacity * 14.0);
        _glowHalo.CornerRadius = new CornerRadius(cornerRadiusDip + 12.0);
        _tiltTransform.Angle = frame.TiltDegrees;

        CarryLine(frame,scaleX,scaleY);
        if (frame.CardImageOpacity <= 0.001 && _cardSnapshotImage.Source is not null)
            _cardSnapshotImage.Source = null;

        // Keep the Rothko backing fully solid as soon as the card snapshot begins to dissolve so
        // Porter-Duff over-compositing never dips into desktop transparency mid-flight.
        double backingOpacity = frame.AmbientFieldOpacity <= 0.0
            ? 0.0
            : Math.Clamp(frame.AmbientFieldOpacity * 2.6, 0.0, 1.0);
        _ambientBaseLayer.Opacity = backingOpacity;
        _ambientAuraLayer.Opacity = frame.AmbientFieldOpacity;
        // The sleeve has an open seam and no rectangular housing. Let its
        // album field fill the gap before revealing the edge of Focus.
        var outline = _sourceWindow is DesktopMusicCardWindow or GameCapsuleWindow ? backingOpacity : 1;
        _glowHalo.Opacity = frame.GlowOpacity * outline;
        _rimBorder.Opacity = Math.Clamp(
            frame.CardImageOpacity * 0.35 + frame.GlowOpacity * 0.22,
            0.0,
            0.55) * outline * (cornerRadiusDip > 0.25 ? 1.0 : 0.0);

        double vesselWidthDip = _cardVessel.ActualWidth > 0.5
            ? _cardVessel.ActualWidth
            : frame.Width / scaleX;
        double vesselHeightDip = _cardVessel.ActualHeight > 0.5
            ? _cardVessel.ActualHeight
            : frame.Height / scaleY;
        SyncClipGeometry(vesselWidthDip, vesselHeightDip, cornerRadiusDip);
    }

    private void SyncClipGeometry(double widthDip, double heightDip, double? explicitCornerRadiusDip = null)
    {
        double radius = explicitCornerRadiusDip ?? _cardVessel.CornerRadius.TopLeft;
        if (radius <= 0.05 || widthDip <= 0.0 || heightDip <= 0.0)
        {
            if (_vesselClipGrid.Clip is not null)
                _vesselClipGrid.Clip = null;
            return;
        }

        double clampedRadius = Math.Min(radius, Math.Min(widthDip, heightDip) * 0.5);
        _clipGeometry.Rect = new Rect(0.0, 0.0, widthDip, heightDip);
        _clipGeometry.RadiusX = clampedRadius;
        _clipGeometry.RadiusY = clampedRadius;
        if (!ReferenceEquals(_vesselClipGrid.Clip, _clipGeometry))
            _vesselClipGrid.Clip = _clipGeometry;
    }

    private static void ComputeGutterPixels(FocusFlightFrame frame, DpiScale dpi, out int padX, out int padY)
    {
        if (Math.Abs(frame.TiltDegrees) < 0.005 && frame.GlowOpacity < 0.005)
        {
            padX = 0;
            padY = 0;
            return;
        }

        double radians = Math.Abs(frame.TiltDegrees) * Math.PI / 180.0;
        double cos = Math.Cos(radians);
        double sin = Math.Sin(radians);
        double extraX = Math.Max(0.0, (frame.Width * cos + frame.Height * sin - frame.Width) * 0.5);
        double extraY = Math.Max(0.0, (frame.Width * sin + frame.Height * cos - frame.Height) * 0.5);
        double glowPadX = frame.GlowOpacity * 16.0 * Math.Max(0.5, dpi.DpiScaleX);
        double glowPadY = frame.GlowOpacity * 16.0 * Math.Max(0.5, dpi.DpiScaleY);

        padX = (int)Math.Ceiling(Math.Clamp(extraX + glowPadX, 0.0, MaxGutterPixels));
        padY = (int)Math.Ceiling(Math.Clamp(extraY + glowPadY, 0.0, MaxGutterPixels));
    }

    private void OpenFocusUnderneath()
    {
        if (_focusOpened || _cancelled || _closed)
            return;

        using var operation = new UiFreezeWatchdog.Operation("Focus.Open");
        _focusOpened = true;
        try
        {
            FocusLyricsWindow.Open(_mediaSessionService, HasUsableMonitor(_targetMonitor) ? _targetMonitor : null);
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Warn("FocusFlight", $"拉起专注歌词窗口失败 / Failed to open FocusLyricsWindow: {ex.Message}");
        }

        // Re-assert topmost z-order after FocusLyricsWindow activates underneath so the overlay continues
        // shielding the WebView2 initialization until the arrival cross-fade begins.
        if (_hwnd != IntPtr.Zero && !_closed)
        {
            NativeMethods.SetWindowPos(
                _hwnd,
                HwndTopmost,
                0,
                0,
                0,
                0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }
    }

    private static void DismissSource(Window? sourceWindow, bool dismiss)
    {
        if (!dismiss || sourceWindow is null)
            return;

        try
        {
            if (sourceWindow.IsVisible)
                sourceWindow.Hide();
            if (sourceWindow.IsLoaded)
                sourceWindow.Close();
        }
        catch (InvalidOperationException)
        {
            // Ignore if the source window was already closing when the first overlay frame arrived.
        }
    }

    private void ReleaseFlight()
    {
        if (_closed) return;
        _closed = true;
        CompositionTarget.Rendering -= OnRendering;
        SourceInitialized -= OnSourceInitialized;
        ContentRendered -= OnContentRendered;
        FocusLyricsWindow.StageReady -= OnFocusStageReady;
        _cardVessel.SizeChanged -= OnCardVesselSizeChanged;
        _cardSnapshotImage.Source = null;

        if (ReferenceEquals(_activeFlight, this))
            _activeFlight = null;

    }

    protected override void OnClosed(EventArgs e)
    {
        ReleaseFlight();
        // Safety net: if the overlay closed unexpectedly before reaching the open threshold and wasn't cancelled,
        // still open Focus mode so the user's action is never lost.
        if (!_focusOpened && !_cancelled && Application.Current?.Dispatcher.HasShutdownStarted == false)
        {
            _focusOpened = true;
            try { FocusLyricsWindow.Open(_mediaSessionService, HasUsableMonitor(_targetMonitor) ? _targetMonitor : null); }
            catch (Exception ex) { AppLogService.Current?.Warn("FocusFlight", ex.Message); }
        }

        if ((_flightStarted && !_cancelled) || _sourceWindow is GameCapsuleWindow)
            _onFlightCompleted?.Invoke();

        base.OnClosed(e);
    }

    private static void ApplyExtendedWindowStyles(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return;

        int exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
        int desired = exStyle | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TRANSPARENT | WsExToolWindow;
        if (desired != exStyle)
            NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE, desired);
    }

    internal static bool TryCaptureCardBounds(FrameworkElement cardElement, out Rect physicalBounds, out DpiScale sourceDpi)
    {
        physicalBounds = Rect.Empty;
        sourceDpi = VisualTreeHelper.GetDpi(cardElement);

        double width = cardElement.ActualWidth;
        double height = cardElement.ActualHeight;
        if (!double.IsFinite(width) || !double.IsFinite(height) || width < 4.0 || height < 4.0)
            return false;

        try
        {
            Point topLeft = cardElement.PointToScreen(new Point(0.0, 0.0));
            Point bottomRight = cardElement.PointToScreen(new Point(width, height));
            double left = Math.Min(topLeft.X, bottomRight.X);
            double top = Math.Min(topLeft.Y, bottomRight.Y);
            double physWidth = Math.Abs(bottomRight.X - topLeft.X);
            double physHeight = Math.Abs(bottomRight.Y - topLeft.Y);

            if (!double.IsFinite(left) || !double.IsFinite(top) ||
                !double.IsFinite(physWidth) || !double.IsFinite(physHeight) ||
                physWidth < 4.0 || physHeight < 4.0)
            {
                return false;
            }

            physicalBounds = new Rect(left, top, physWidth, physHeight);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static BitmapSource? TryCaptureCardSnapshot(FrameworkElement cardElement, DpiScale dpi)
    {
        double width = cardElement.ActualWidth;
        double height = cardElement.ActualHeight;
        if (!double.IsFinite(width) || !double.IsFinite(height) || width < 4.0 || height < 4.0)
            return null;

        double scaleX = Math.Max(0.5, dpi.DpiScaleX);
        double scaleY = Math.Max(0.5, dpi.DpiScaleY);
        double rawPixelWidth = Math.Ceiling(width * scaleX);
        double rawPixelHeight = Math.Ceiling(height * scaleY);
        double clampFactor = Math.Min(
            1.0,
            Math.Min(MaxCaptureEdgePixels / Math.Max(1.0, rawPixelWidth), MaxCaptureEdgePixels / Math.Max(1.0, rawPixelHeight)));

        int pixelWidth = Math.Max(1, (int)Math.Ceiling(rawPixelWidth * clampFactor));
        int pixelHeight = Math.Max(1, (int)Math.Ceiling(rawPixelHeight * clampFactor));
        double renderDpiX = 96.0 * (pixelWidth / width);
        double renderDpiY = 96.0 * (pixelHeight / height);

        try
        {
            var bitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, renderDpiX, renderDpiY, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            // Pin Viewbox to the element's own (0,0,ActualWidth,ActualHeight) coordinate box so outer drop-shadow
            // blurs extending outside HeroDeck cannot shift or shrink the captured card interior.
            var sourceBrush = new VisualBrush(cardElement)
            {
                Viewbox = new Rect(0.0, 0.0, width, height),
                ViewboxUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.Fill,
                AutoLayoutContent = false
            };

            try
            {
                using (var context = visual.RenderOpen())
                    context.DrawRectangle(sourceBrush, null, new Rect(0.0, 0.0, width, height));
                bitmap.Render(visual);
            }
            finally
            {
                sourceBrush.Visual = null;
                using var clear = visual.RenderOpen();
            }

            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OutOfMemoryException)
        {
            AppLogService.Current?.Warn("FocusFlight", $"截取源卡片快照失败 / Failed to capture card snapshot: {ex.Message}");
            return null;
        }
    }

    private static bool HasUsableMonitor(MonitorUtil.MonitorInfo monitor) =>
        !monitor.monitorArea.IsEmpty &&
        double.IsFinite(monitor.monitorArea.Width) &&
        double.IsFinite(monitor.monitorArea.Height) &&
        monitor.monitorArea.Width > 0.0 &&
        monitor.monitorArea.Height > 0.0;

    private static Color ToOpaque(Color color) => Color.FromRgb(color.R, color.G, color.B);

    private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);
}

/// <summary>
/// 多显示器环境下就近弹出的轻盈专辑玻璃微胶囊，供用户一键选择「飞到副屏」或「留在主屏」，
/// 点击外部或按 Esc 即自动收起；单屏环境下不会创建窗口。
/// Whisper-light album-tinted glass micro-pill shown near a trigger control on multi-monitor setups,
/// letting the user choose "Fly to secondary" or "Stay on primary" with automatic dismissal on outside click or Escape.
/// </summary>
public sealed class FocusDisplayTargetPickerWindow : Window
{
    private const int HwndTopmost = -1;
    private const int WsExToolWindow = 0x00000080;
    private const double ToggleSuppressMilliseconds = 180.0;

    private static FocusDisplayTargetPickerWindow? _activePicker;
    private static long _lastDismissedTimestamp;
    private static WeakReference<FrameworkElement>? _lastDismissedTrigger;

    private readonly WeakReference<FrameworkElement>? _triggerRef;
    private readonly Rect _triggerPhysicalRect;
    private readonly MonitorUtil.MonitorInfo _anchorMonitor;
    private readonly Action<FocusDisplayTarget> _onSelected;
    private readonly Grid _motionRoot;
    private readonly TranslateTransform _slideTransform;
    private bool _completed;
    private bool _closed;
    private bool _placedAbove;

    /// <summary>
    /// 在触发元素附近展示目标显示器选择微胶囊；单屏环境下立即以 <see cref="FocusDisplayTarget.Primary"/> 触发回调且不弹窗。
    /// Shows the display-target micro-pill near a trigger element; on single-monitor setups immediately invokes
    /// <paramref name="onSelected"/> with <see cref="FocusDisplayTarget.Primary"/> without showing any window.
    /// </summary>
    /// <param name="ownerWindow">承载触发元素的窗口。/ Window hosting the trigger element.</param>
    /// <param name="triggerElement">用于就近锚定的按钮或控件。/ Trigger button or control used for positioning.</param>
    /// <param name="fieldStart">专辑色域起始色。/ Album field start color.</param>
    /// <param name="fieldMid">专辑色域中段主色。/ Album field midtone color.</param>
    /// <param name="fieldEnd">专辑色域尾色。/ Album field end color.</param>
    /// <param name="accentGlow">专辑边缘柔光色。/ Album accent glow tint.</param>
    /// <param name="onSelected">选定目标显示器后的回调。/ Callback invoked once the user selects a target display.</param>
    public static void ShowNear(
        Window? ownerWindow,
        FrameworkElement? triggerElement,
        Color fieldStart,
        Color fieldMid,
        Color fieldEnd,
        Color accentGlow,
        Action<FocusDisplayTarget> onSelected)
    {
        ArgumentNullException.ThrowIfNull(onSelected);

        if (FocusFlightTransitionWindow.IsFlightActive)
            return;

        var monitors = MonitorUtil.GetMonitors();
        if (!FocusFlightPathPolicy.HasSecondaryMonitor(monitors))
        {
            onSelected(FocusDisplayTarget.Primary);
            return;
        }

        if (_activePicker is { } existing)
        {
            bool sameTrigger = triggerElement is not null &&
                existing._triggerRef is not null &&
                existing._triggerRef.TryGetTarget(out var prevTrigger) &&
                ReferenceEquals(prevTrigger, triggerElement);
            existing.DismissWithoutSelection();
            if (sameTrigger)
                return;
        }

        if (triggerElement is not null &&
            _lastDismissedTrigger is not null &&
            _lastDismissedTrigger.TryGetTarget(out var recentTrigger) &&
            ReferenceEquals(recentTrigger, triggerElement) &&
            Stopwatch.GetElapsedTime(_lastDismissedTimestamp).TotalMilliseconds < ToggleSuppressMilliseconds)
        {
            _lastDismissedTrigger = null;
            return;
        }

        if (ownerWindow is null ||
            !ownerWindow.IsVisible ||
            triggerElement is null ||
            !triggerElement.IsVisible ||
            PresentationSource.FromVisual(triggerElement) is null ||
            !FocusFlightTransitionWindow.TryCaptureCardBounds(triggerElement, out Rect triggerRect, out _))
        {
            onSelected(FocusDisplayTarget.Auto);
            return;
        }

        var ownerHandle = new WindowInteropHelper(ownerWindow).Handle;
        var anchorMonitor = ownerHandle != IntPtr.Zero
            ? MonitorUtil.GetMonitor(ownerHandle)
            : monitors[0];

        var primary = FocusFlightPathPolicy.SelectTargetMonitor(anchorMonitor, monitors, FocusDisplayTarget.Primary);
        var secondary = FocusFlightPathPolicy.SelectTargetMonitor(anchorMonitor, monitors, FocusDisplayTarget.Secondary);
        string directionHint = FocusFlightPathPolicy.ResolveSecondaryDirectionHint(primary, secondary);

        var picker = new FocusDisplayTargetPickerWindow(
            ownerWindow,
            triggerElement,
            triggerRect,
            anchorMonitor,
            directionHint,
            fieldStart,
            fieldMid,
            fieldEnd,
            accentGlow,
            onSelected);

        _activePicker = picker;
        picker.Show();
        picker.Activate();
    }

    private FocusDisplayTargetPickerWindow(
        Window ownerWindow,
        FrameworkElement triggerElement,
        Rect triggerPhysicalRect,
        MonitorUtil.MonitorInfo anchorMonitor,
        string directionHint,
        Color fieldStart,
        Color fieldMid,
        Color fieldEnd,
        Color accentGlow,
        Action<FocusDisplayTarget> onSelected)
    {
        _triggerRef = new WeakReference<FrameworkElement>(triggerElement);
        _triggerPhysicalRect = triggerPhysicalRect;
        _anchorMonitor = anchorMonitor;
        _onSelected = onSelected;

        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowInTaskbar = false;
        Topmost = true;
        UseLayoutRounding = true;
        SnapsToDevicePixels = false;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
        TextOptions.SetTextHintingMode(this, TextHintingMode.Animated);
        SetResourceReference(FontFamilyProperty, "AfSettingsTypeface");

        if (ownerWindow.IsLoaded && ownerWindow.IsVisible)
            Owner = ownerWindow;
        if (double.IsFinite(ownerWindow.Left))
            Left = ownerWindow.Left;
        if (double.IsFinite(ownerWindow.Top))
            Top = ownerWindow.Top;

        bool highContrast = SystemParameters.HighContrast;
        bool isLight = !highContrast && RelativeLuminance(fieldMid) >= 0.45;

        Brush pillBackground;
        Brush pillBorder;
        Brush dividerBrush;
        Brush primaryFill;
        Brush primaryHoverFill;
        Brush primaryPressedFill;
        Brush primaryInk;
        Brush primarySubInk;
        Brush secondaryFill;
        Brush secondaryHoverFill;
        Brush secondaryPressedFill;
        Brush secondaryStroke;
        Brush secondaryInk;
        Brush secondarySubInk;

        if (highContrast)
        {
            pillBackground = SystemColors.WindowBrush;
            pillBorder = SystemColors.WindowTextBrush;
            dividerBrush = SystemColors.GrayTextBrush;
            primaryFill = SystemColors.HighlightBrush;
            primaryHoverFill = SystemColors.HighlightBrush;
            primaryPressedFill = SystemColors.HighlightBrush;
            primaryInk = SystemColors.HighlightTextBrush;
            primarySubInk = SystemColors.HighlightTextBrush;
            secondaryFill = SystemColors.ControlBrush;
            secondaryHoverFill = SystemColors.HighlightBrush;
            secondaryPressedFill = SystemColors.ControlBrush;
            secondaryStroke = SystemColors.WindowTextBrush;
            secondaryInk = SystemColors.ControlTextBrush;
            secondarySubInk = SystemColors.GrayTextBrush;
        }
        else if (isLight)
        {
            var topTint = Blend(fieldStart, Color.FromRgb(0xF8, 0xF8, 0xFB), 0.78);
            var bottomTint = Blend(fieldEnd, Color.FromRgb(0xEE, 0xEF, 0xF5), 0.80);
            pillBackground = CreateVerticalGlassBrush(Color.FromArgb(0xF2, topTint.R, topTint.G, topTint.B),
                Color.FromArgb(0xF5, bottomTint.R, bottomTint.G, bottomTint.B));
            pillBorder = FrozenBrush(Color.FromArgb(0x58, 0x18, 0x1A, 0x22));
            dividerBrush = FrozenBrush(Color.FromArgb(0x1E, 0x18, 0x1A, 0x22));
            primaryFill = FrozenBrush(Color.FromRgb(0x14, 0x15, 0x1B));
            primaryHoverFill = FrozenBrush(Color.FromRgb(0x26, 0x28, 0x33));
            primaryPressedFill = FrozenBrush(Color.FromRgb(0x0B, 0x0C, 0x10));
            primaryInk = FrozenBrush(Color.FromRgb(0xFA, 0xFA, 0xFC));
            primarySubInk = FrozenBrush(Color.FromArgb(0xC2, 0xFA, 0xFA, 0xFC));
            secondaryFill = FrozenBrush(Color.FromArgb(0x12, 0x14, 0x15, 0x1B));
            secondaryHoverFill = FrozenBrush(Color.FromArgb(0x20, 0x14, 0x15, 0x1B));
            secondaryPressedFill = FrozenBrush(Color.FromArgb(0x2A, 0x14, 0x15, 0x1B));
            secondaryStroke = FrozenBrush(Color.FromArgb(0x22, 0x14, 0x15, 0x1B));
            secondaryInk = FrozenBrush(Color.FromRgb(0x18, 0x19, 0x20));
            secondarySubInk = FrozenBrush(Color.FromArgb(0xA4, 0x22, 0x24, 0x2E));
        }
        else
        {
            var topTint = Blend(fieldStart, Color.FromRgb(0x14, 0x15, 0x1C), 0.56);
            var bottomTint = Blend(fieldEnd, Color.FromRgb(0x0B, 0x0C, 0x11), 0.62);
            pillBackground = CreateVerticalGlassBrush(Color.FromArgb(0xEC, topTint.R, topTint.G, topTint.B),
                Color.FromArgb(0xF2, bottomTint.R, bottomTint.G, bottomTint.B));
            var rimTint = Blend(accentGlow, Colors.White, 0.42);
            pillBorder = FrozenBrush(Color.FromArgb(0x46, rimTint.R, rimTint.G, rimTint.B));
            dividerBrush = FrozenBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
            primaryFill = FrozenBrush(Color.FromRgb(0xF4, 0xF5, 0xF8));
            primaryHoverFill = FrozenBrush(Colors.White);
            primaryPressedFill = FrozenBrush(Color.FromRgb(0xDB, 0xDE, 0xE6));
            primaryInk = FrozenBrush(Color.FromRgb(0x0E, 0x0F, 0x14));
            primarySubInk = FrozenBrush(Color.FromArgb(0xBA, 0x0E, 0x0F, 0x14));
            secondaryFill = FrozenBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
            secondaryHoverFill = FrozenBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            secondaryPressedFill = FrozenBrush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
            secondaryStroke = FrozenBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
            secondaryInk = FrozenBrush(Color.FromRgb(0xF2, 0xF4, 0xF8));
            secondarySubInk = FrozenBrush(Color.FromArgb(0xA8, 0xD8, 0xDE, 0xEC));
        }

        string secondaryTitle = ResolveText("Focus.Target.FlyToSecondary", "飞到副屏");
        string secondarySub = ResolveShortDirectionText(directionHint);
        string primaryTitle = ResolveText("Focus.Target.StayOnPrimary", "留在主屏");
        string primarySub = ResolveText("Focus.Target.CurrentShort", "当前屏幕");
        SymbolRegular directionIcon = ResolveDirectionSymbol(directionHint);

        var secondaryButton = BuildChoiceButton(
            directionIcon,
            secondaryTitle,
            secondarySub,
            primaryFill,
            primaryHoverFill,
            primaryPressedFill,
            Brushes.Transparent,
            primaryInk,
            primarySubInk,
            () => SelectTarget(FocusDisplayTarget.Secondary));

        var primaryButton = BuildChoiceButton(
            SymbolRegular.FullScreenMaximize16,
            primaryTitle,
            primarySub,
            secondaryFill,
            secondaryHoverFill,
            secondaryPressedFill,
            secondaryStroke,
            secondaryInk,
            secondarySubInk,
            () => SelectTarget(FocusDisplayTarget.Primary));

        var contentRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        contentRow.Children.Add(secondaryButton);
        contentRow.Children.Add(new Border
        {
            Width = 1,
            Margin = new Thickness(5, 6, 5, 6),
            Background = dividerBrush,
            IsHitTestVisible = false
        });
        contentRow.Children.Add(primaryButton);

        var pillSurface = new Border
        {
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(5),
            Background = pillBackground,
            BorderBrush = pillBorder,
            BorderThickness = new Thickness(1),
            Child = contentRow
        };

        _slideTransform = new TranslateTransform();
        _motionRoot = new Grid
        {
            Margin = new Thickness(10),
            RenderTransform = _slideTransform
        };

        if (!highContrast)
        {
            var shadowBorder = new Border
            {
                CornerRadius = new CornerRadius(13),
                Background = pillBackground,
                IsHitTestVisible = false,
                Effect = new DropShadowEffect
                {
                    BlurRadius = 18,
                    Direction = 270,
                    ShadowDepth = 4,
                    Opacity = isLight ? 0.24 : 0.48,
                    Color = Colors.Black
                }
            };
            _motionRoot.Children.Add(shadowBorder);
        }

        _motionRoot.Children.Add(pillSurface);
        Content = _motionRoot;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Deactivated += OnDeactivated;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        int exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
        if ((exStyle & WsExToolWindow) == 0)
            NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE, exStyle | WsExToolWindow);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        PositionNearTrigger();
        AnimateEntrance();
    }

    private void PositionNearTrigger()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        var dpi = VisualTreeHelper.GetDpi(this);
        double scaleX = Math.Max(0.5, dpi.DpiScaleX);
        double scaleY = Math.Max(0.5, dpi.DpiScaleY);
        double popupW = Math.Max(1.0, ActualWidth * scaleX);
        double popupH = Math.Max(1.0, ActualHeight * scaleY);
        double marginX = 6.0 * scaleX;
        double gapY = 4.0 * scaleY;

        Rect work = _anchorMonitor.workArea;
        if (work.IsEmpty || work.Width <= 0 || work.Height <= 0)
            work = _anchorMonitor.monitorArea;

        double triggerCenterX = _triggerPhysicalRect.Left + _triggerPhysicalRect.Width * 0.5;
        double x = triggerCenterX - popupW * 0.5;
        double yAbove = _triggerPhysicalRect.Top - gapY - popupH;
        double yBelow = _triggerPhysicalRect.Bottom + gapY;

        bool fitsAbove = !work.IsEmpty && yAbove >= work.Top + marginX;
        bool fitsBelow = !work.IsEmpty && yBelow + popupH <= work.Bottom - marginX;
        double y;
        if (fitsAbove || !fitsBelow)
        {
            y = yAbove;
            _placedAbove = true;
        }
        else
        {
            y = yBelow;
            _placedAbove = false;
        }

        if (!work.IsEmpty && work.Width > 0 && work.Height > 0)
        {
            double maxX = Math.Max(work.Left + marginX, work.Right - marginX - popupW);
            double maxY = Math.Max(work.Top + marginX, work.Bottom - marginX - popupH);
            x = Math.Clamp(x, work.Left + marginX, maxX);
            y = Math.Clamp(y, work.Top + marginX, maxY);
        }

        NativeMethods.SetWindowPos(
            hwnd,
            HwndTopmost,
            (int)Math.Round(x),
            (int)Math.Round(y),
            0,
            0,
            NativeMethods.SWP_NOSIZE);
    }

    private void AnimateEntrance()
    {
        if (SystemParameters.HighContrast || !SystemParameters.ClientAreaAnimation)
            return;

        var duration = TimeSpan.FromMilliseconds(115);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();

        _motionRoot.Opacity = 0.0;
        _slideTransform.Y = _placedAbove ? 5.0 : -5.0;

        _motionRoot.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, duration) { EasingFunction = ease });
        _slideTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(_slideTransform.Y, 0.0, duration) { EasingFunction = ease });
    }

    private void OnDeactivated(object? sender, EventArgs e) => DismissWithoutSelection();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DismissWithoutSelection();
        }
    }

    private void SelectTarget(FocusDisplayTarget target)
    {
        if (_completed || _closed)
            return;

        _completed = true;
        Close();
        _onSelected(target);
    }

    private void DismissWithoutSelection()
    {
        if (_completed || _closed)
            return;

        _completed = true;
        _lastDismissedTimestamp = Stopwatch.GetTimestamp();
        _lastDismissedTrigger = _triggerRef;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        SourceInitialized -= OnSourceInitialized;
        Loaded -= OnLoaded;
        Deactivated -= OnDeactivated;
        PreviewKeyDown -= OnPreviewKeyDown;
        if (ReferenceEquals(_activePicker, this))
            _activePicker = null;
        base.OnClosed(e);
    }

    private static Button BuildChoiceButton(
        SymbolRegular iconSymbol,
        string title,
        string subtitle,
        Brush fill,
        Brush hoverFill,
        Brush pressedFill,
        Brush borderBrush,
        Brush titleForeground,
        Brush subtitleForeground,
        Action onClick)
    {
        var icon = new SymbolIcon
        {
            Symbol = iconSymbol,
            FontSize = 14,
            Foreground = titleForeground,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 7, 0)
        };

        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = titleForeground,
            LineHeight = 15,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight
        });
        labels.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 10.5,
            Foreground = subtitleForeground,
            Margin = new Thickness(0, 1, 0, 0),
            LineHeight = 13,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight
        });

        var inner = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        inner.Children.Add(icon);
        inner.Children.Add(labels);

        var surfaceFactory = new FrameworkElementFactory(typeof(Border), "PillSurface");
        surfaceFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        surfaceFactory.SetValue(Border.BackgroundProperty, fill);
        surfaceFactory.SetValue(Border.BorderBrushProperty, borderBrush);
        surfaceFactory.SetValue(Border.BorderThicknessProperty, new Thickness(borderBrush == Brushes.Transparent ? 0 : 1));
        surfaceFactory.SetValue(Border.PaddingProperty, new Thickness(10, 6, 11, 6));

        var presenterFactory = new FrameworkElementFactory(typeof(ContentPresenter));
        presenterFactory.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Left);
        presenterFactory.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        surfaceFactory.AppendChild(presenterFactory);

        var template = new ControlTemplate(typeof(Button)) { VisualTree = surfaceFactory };

        var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, hoverFill, "PillSurface"));
        template.Triggers.Add(hoverTrigger);

        var pressTrigger = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
        pressTrigger.Setters.Add(new Setter(Border.BackgroundProperty, pressedFill, "PillSurface"));
        template.Triggers.Add(pressTrigger);

        var button = new Button
        {
            Content = inner,
            Template = template,
            Cursor = Cursors.Hand,
            MinWidth = 108,
            MinHeight = 38,
            Focusable = true
        };
        AutomationProperties.SetName(button, $"{title} · {subtitle}");
        button.Click += (_, _) => onClick();
        return button;
    }

    internal static SymbolRegular ResolveDirectionSymbol(string directionHint) => directionHint switch
    {
        "left" => SymbolRegular.ArrowLeft16,
        "right" => SymbolRegular.ArrowRight16,
        "top" => SymbolRegular.ArrowUp16,
        "bottom" => SymbolRegular.ArrowDown16,
        _ => SymbolRegular.ArrowRight16
    };

    private static string ResolveShortDirectionText(string directionHint) => directionHint switch
    {
        "left" => ResolveText("Focus.Target.DirectionShort.Left", "左侧副屏"),
        "right" => ResolveText("Focus.Target.DirectionShort.Right", "右侧副屏"),
        "top" => ResolveText("Focus.Target.DirectionShort.Top", "上方副屏"),
        "bottom" => ResolveText("Focus.Target.DirectionShort.Bottom", "下方副屏"),
        _ => ResolveText("Focus.Target.DirectionShort.Right", "副屏")
    };

    private static string ResolveText(string key, string fallback)
    {
        string value = Translations.Get(key);
        return string.IsNullOrEmpty(value) || string.Equals(value, key, StringComparison.Ordinal)
            ? fallback
            : value;
    }

    private static SolidColorBrush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateVerticalGlassBrush(Color top, Color bottom)
    {
        var brush = new LinearGradientBrush(top, bottom, new Point(0.5, 0.0), new Point(0.5, 1.0));
        brush.Freeze();
        return brush;
    }

    private static Color Blend(Color a, Color b, double amount)
    {
        double t = Math.Clamp(amount, 0.0, 1.0);
        return Color.FromRgb(
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    private static double RelativeLuminance(Color c)
    {
        static double Linearize(byte channel)
        {
            double s = channel / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linearize(c.R) + 0.7152 * Linearize(c.G) + 0.0722 * Linearize(c.B);
    }
}
