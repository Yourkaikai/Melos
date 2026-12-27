using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Components;

namespace AFMediaBar.Views.Windows;

/// <summary>缩放舞台内倍率胶囊的停靠锚点（与宿主卡片 各款样式对齐）。/ Scale badge anchor inside the resize stage aligned with the host card styles.</summary>
internal enum DesktopCardStageBadgeAnchor
{
    /// <summary>顶部居中（方形黑胶封面）。/ Top-center (SquareSleeve).</summary>
    TopCenter = 0,

    /// <summary>左上角（宽幅旗舰）。/ Top-left (FlagshipWidescreen).</summary>
    TopLeft = 1,

    /// <summary>右侧居中（极简歌词条）。/ Right-center (MinimalLyricBar).</summary>
    RightCenter = 2,

    /// <summary>封面顶部居中（竖版唱片）。/ Upper-center over cover (PortraitVinyl).</summary>
    PortraitUpper = 3,

    /// <summary>唱机左上留白。/ Clear space above the platter.</summary>
    Turntable = 4
}

/// <summary>
/// 独立桌面音乐卡片拖拽缩放与双击复位期间的双缓冲无闪烁合成舞台窗口：
/// 以只读穿透层覆盖缩放包络并承担 240 Hz GPU 变换，确保主卡片在隐藏状态下原子完成最终定位与重绘，
/// 彻底消除分层窗口 SetWindowPos 与 WPF MIL 异步位图错位导致的跳闪。
/// Double-buffered zero-flash compositing stage window for standalone desktop music card dragging and spring reset:
/// covers the resize envelope as a click-through non-activating overlay running pure 240 Hz GPU transforms so the
/// host card can commit its final layout and atomic SetWindowPos invisibly before handoff.
/// </summary>
internal sealed class DesktopCardResizeStageWindow : Window
{
    private const int WsExToolWindow = 0x00000080;

    private readonly Grid _root;
    private readonly Image _snapshotImage;
    private readonly Border _rimBorder;
    private readonly Border _detentFlashRim;
    private readonly ScaleTransform _rimScale;
    private readonly TranslateTransform _rimTranslate;
    private readonly ScaleTransform _cardScale;
    private readonly TranslateTransform _cardTranslate;
    private readonly Border _badgeBorder;
    private readonly TextBlock _badgeText;
    private readonly Border _gaugeBg;
    private readonly Border _gaugeFill;
    private readonly ScaleTransform _gaugeFillScale;
    private readonly Border _gaugeHomeTick;
    private readonly TranslateTransform _badgeTranslate;
    private readonly ScaleTransform _badgeSize = new();
    private readonly Grid _gaugeHost;

    private double _envOriginDipX;
    private double _envOriginDipY;
    private double _baseCardWidth;
    private double _baseCardHeight;
    private double _baseShadowH;
    private double _baseShadowTop;
    private double _baseScale = 1.0;
    private int _lastBadgePercent = -1;
    private double _measuredBadgeWidth = 94.0;
    private double _measuredBadgeHeight = 25.0;
    private DesktopCardStageBadgeAnchor _badgeAnchor = DesktopCardStageBadgeAnchor.TopCenter;
    private long _lastDetentFlashTicks;
    private int _detentFlashVersion;

    private int _pendingFirstFrameRemaining;
    private Action? _onFirstFramePainted;
    private int _pendingDismissFramesRemaining;
    private Action? _onDismissed;
    private bool _renderHooked;
    private bool _closed;

    /// <summary>
    /// 初始化无焦点、点击穿透的桌面卡片缩放舞台窗口。
    /// Initializes a non-activating, click-through resize compositing stage window.
    /// </summary>
    internal DesktopCardResizeStageWindow()
    {
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
        TextOptions.SetTextHintingMode(this, TextHintingMode.Animated);
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        WindowHelper.SetNoActivate(this);
        IsHitTestVisible = false;
        UseLayoutRounding = false;
        SnapsToDevicePixels = false;

        _cardScale = new ScaleTransform(1.0, 1.0);
        _cardTranslate = new TranslateTransform(0.0, 0.0);
        var cardTransform = new TransformGroup();
        cardTransform.Children.Add(_cardScale);
        cardTransform.Children.Add(_cardTranslate);

        _snapshotImage = new Image
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Stretch = Stretch.Fill,
            IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0, 0),
            RenderTransform = cardTransform
        };
        RenderOptions.SetBitmapScalingMode(_snapshotImage, BitmapScalingMode.HighQuality);

        _rimScale = new ScaleTransform(1.0, 1.0);
        _rimTranslate = new TranslateTransform(0.0, 0.0);
        var rimTransform = new TransformGroup();
        rimTransform.Children.Add(_rimScale);
        rimTransform.Children.Add(_rimTranslate);

        _rimBorder = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            BorderThickness = new Thickness(1.15),
            Opacity = 0.24,
            RenderTransformOrigin = new Point(0, 0),
            RenderTransform = rimTransform,
            SnapsToDevicePixels = false,
            IsHitTestVisible = false
        };

        _detentFlashRim = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            BorderThickness = new Thickness(1.5),
            Opacity = 0.0,
            RenderTransformOrigin = new Point(0, 0),
            RenderTransform = rimTransform,
            SnapsToDevicePixels = false,
            IsHitTestVisible = false
        };

        _badgeText = new TextBlock
        {
            Text = "100%",
            MinWidth = 31,
            TextAlignment = TextAlignment.Right,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };

        _gaugeBg = new Border
        {
            Height = 3,
            CornerRadius = new CornerRadius(1.5),
            VerticalAlignment = VerticalAlignment.Center
        };

        _gaugeFillScale = new ScaleTransform(0.30, 1.0);
        _gaugeFill = new Border
        {
            Height = 3,
            Width = DesktopCardResizePolicy.GaugeTrackWidth,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(1.5),
            RenderTransformOrigin = new Point(0, 0.5),
            RenderTransform = _gaugeFillScale
        };

        double tickLeft = Math.Round(DesktopCardResizePolicy.GaugeTrackWidth * DesktopCardResizePolicy.ComputeNativeTickRatio() - 0.75, 2);
        _gaugeHomeTick = new Border
        {
            Width = 1.5,
            Height = 7,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(tickLeft, 0, 0, 0),
            CornerRadius = new CornerRadius(0.75),
            Opacity = 0.45
        };

        var gaugeHost = _gaugeHost = new Grid
        {
            Width = DesktopCardResizePolicy.GaugeTrackWidth,
            Height = 7,
            Margin = new Thickness(7, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        gaugeHost.Children.Add(_gaugeBg);
        gaugeHost.Children.Add(_gaugeFill);
        gaugeHost.Children.Add(_gaugeHomeTick);

        var pillStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        pillStack.Children.Add(_badgeText);
        pillStack.Children.Add(gaugeHost);

        _badgeTranslate = new TranslateTransform(0, 0);
        _badgeBorder = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(10, 4.5, 10, 4.5),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(0.9),
            RenderTransform = new TransformGroup { Children = { _badgeSize, _badgeTranslate } },
            IsHitTestVisible = false,
            Child = pillStack
        };

        _root = new Grid { Background = Brushes.Transparent, ClipToBounds = false };
        _root.Children.Add(_snapshotImage);
        _root.Children.Add(_rimBorder);
        _root.Children.Add(_detentFlashRim);
        _root.Children.Add(_badgeBorder);
        Content = _root;
    }

    /// <summary>在句柄创建后附加无激活与点击穿透扩展样式。/ Applies WS_EX_NOACTIVATE, WS_EX_TRANSPARENT, and WS_EX_TOOLWINDOW on handle creation.</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
            return;

        int exStyle = NativeMethods.GetWindowLong(handle, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(
            handle,
            NativeMethods.GWL_EXSTYLE,
            exStyle | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TRANSPARENT | WsExToolWindow);
    }

    /// <summary>
    /// 呈现双缓冲缩放舞台并在首帧提交到 DWM 后回调宿主隐藏底图。
    /// Presents the stage over the union rect and invokes the callback once the first frame has painted into DWM.
    /// </summary>
    internal void Present(
        Rect unionDip, Point physicalOrigin, DpiScale targetDpi,
        double baseScale,
        double baseCardWidth,
        double baseCardHeight,
        double baseShadowH,
        double baseShadowTop,
        double baseShadowBottom,
        double cornerRadius,
        RenderTargetBitmap snapshot,
        Brush? rimBrush,
        Brush? detentFlashBrush,
        Brush? badgeBg,
        Brush? badgeBorderBrush,
        Brush? badgeForeground,
        Brush? gaugeTrackBrush,
        Brush? gaugeFillBrush,
        Brush? homeTickBrush,
        DesktopCardStageBadgeAnchor badgeAnchor,
        double initialCardLeftDip,
        double initialCardTopDip,
        Action onFirstFramePainted)
    {
        if (_closed)
            return;

        _envOriginDipX = Math.Floor(unionDip.Left);
        _envOriginDipY = Math.Floor(unionDip.Top);
        double envW = Math.Max(1.0, Math.Ceiling(unionDip.Right) - _envOriginDipX);
        double envH = Math.Max(1.0, Math.Ceiling(unionDip.Bottom) - _envOriginDipY);

        _baseScale = Math.Max(0.05, baseScale);
        _baseCardWidth = baseCardWidth;
        _baseCardHeight = baseCardHeight;
        _baseShadowH = baseShadowH;
        _baseShadowTop = baseShadowTop;
        _badgeAnchor = badgeAnchor;
        bool turntable = badgeAnchor == DesktopCardStageBadgeAnchor.Turntable;
        _gaugeHost.Visibility = turntable ? Visibility.Collapsed : Visibility.Visible;
        _badgeText.TextAlignment = turntable ? TextAlignment.Center : TextAlignment.Right;
        _badgeBorder.Padding = turntable ? new Thickness(6, 2, 6, 2) : new Thickness(10, 4.5, 10, 4.5);
        _badgeSize.ScaleX = _badgeSize.ScaleY = 1;

        double initialRimW = baseCardWidth * _baseScale;
        double initialRimH = baseCardHeight * _baseScale;
        var initialCornerRadius = new CornerRadius(cornerRadius * _baseScale);

        _snapshotImage.Width = initialRimW + baseShadowH * 2.0;
        _snapshotImage.Height = initialRimH + baseShadowTop + baseShadowBottom;
        _snapshotImage.Source = snapshot;

        // Size the perimeter rims once at initial scale; VSync frames only mutate GPU RenderTransform (zero layout churn).
        _rimBorder.Width = initialRimW;
        _rimBorder.Height = initialRimH;
        _rimBorder.CornerRadius = initialCornerRadius;
        _rimBorder.BorderBrush = rimBrush;

        _detentFlashRim.Width = initialRimW;
        _detentFlashRim.Height = initialRimH;
        _detentFlashRim.CornerRadius = initialCornerRadius;
        _detentFlashRim.BorderBrush = detentFlashBrush ?? rimBrush;
        GlassControlMotion.Cancel(_detentFlashRim, OpacityProperty);
        _detentFlashRim.Opacity = 0.0;

        _badgeBorder.Background = badgeBg ?? Brushes.Black;
        _badgeBorder.BorderBrush = badgeBorderBrush;
        _badgeText.Foreground = badgeForeground ?? Brushes.White;
        _gaugeBg.Background = gaugeTrackBrush ?? Brushes.Gray;
        _gaugeFill.Background = gaugeFillBrush ?? Brushes.White;
        _gaugeHomeTick.Background = homeTickBrush ?? Brushes.White;

        int initialPercent = (int)Math.Round(_baseScale * 100.0);
        _lastBadgePercent = initialPercent;
        _badgeText.Text = string.Format(CultureInfo.InvariantCulture, "{0:0}%", initialPercent);
        _badgeBorder.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _measuredBadgeWidth = _badgeBorder.DesiredSize.Width > 1 ? _badgeBorder.DesiredSize.Width : 94.0;
        _measuredBadgeHeight = _badgeBorder.DesiredSize.Height > 1 ? _badgeBorder.DesiredSize.Height : 25.0;

        // Force Topmost during active drag so the taskbar/capsule can never occlude an unpinned card mid-resize.
        Topmost = true;
        double systemScale = Math.Max(1, NativeMethods.GetDpiForSystem() / 96d);
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = physicalOrigin.X / systemScale;
        Top = physicalOrigin.Y / systemScale;
        Width = envW;
        Height = envH;

        UpdateFrame(_baseScale, initialCardLeftDip, initialCardTopDip, badgeForeground, homeTickBrush);

        var physical = new Rect(physicalOrigin.X, physicalOrigin.Y,
            Math.Ceiling(envW * targetDpi.DpiScaleX), Math.Ceiling(envH * targetDpi.DpiScaleY));
        var handle = new WindowInteropHelper(this).EnsureHandle();
        if (!DesktopCardNativePlacement.Apply(handle, physical)) return;
        Show();
        if (!DesktopCardNativePlacement.Apply(handle, physical))
        {
            Hide();
            return;
        }
        UpdateLayout();
        _onFirstFramePainted = onFirstFramePainted;
        _pendingFirstFrameRemaining = 1;
        HookRendering();
    }

    /// <summary>
    /// 在 VSync 帧内以零布局方式更新快照缩放、边框高光与比例微槽。
    /// Updates snapshot GPU scale/translate, conformal rim transform, and zero-layout telemetry pill on VSync.
    /// </summary>
    internal void UpdateFrame(
        double scale,
        double cardLeftDip,
        double cardTopDip,
        Brush? defaultTickBrush,
        Brush? nativeTickBrush)
    {
        if (_closed)
            return;

        double ratio = scale / _baseScale;
        double scaledW = _baseCardWidth * scale;
        double scaledH = _baseCardHeight * scale;
        double cardLocalX = cardLeftDip - _envOriginDipX;
        double cardLocalY = cardTopDip - _envOriginDipY;

        _cardScale.ScaleX = ratio;
        _cardScale.ScaleY = ratio;
        _cardTranslate.X = cardLocalX - _baseShadowH * ratio;
        _cardTranslate.Y = cardLocalY - _baseShadowTop * ratio;

        _rimScale.ScaleX = ratio;
        _rimScale.ScaleY = ratio;
        _rimTranslate.X = cardLocalX;
        _rimTranslate.Y = cardLocalY;

        int percent = (int)Math.Round(scale * 100.0);
        if (percent != _lastBadgePercent)
        {
            _lastBadgePercent = percent;
            _badgeText.Text = string.Format(CultureInfo.InvariantCulture, "{0:0}%", percent);
        }

        bool atNative = DesktopCardResizePolicy.IsAtNativeDetent(scale);
        _badgeText.FontWeight = atNative ? FontWeights.Bold : FontWeights.SemiBold;
        double fillRatio = DesktopCardResizePolicy.ComputeGaugeRatio(scale);
        _gaugeFillScale.ScaleX = Math.Clamp(fillRatio, 3.0 / DesktopCardResizePolicy.GaugeTrackWidth, 1.0);
        _gaugeHomeTick.Background = atNative ? (nativeTickBrush ?? Brushes.White) : (defaultTickBrush ?? Brushes.White);
        _gaugeHomeTick.Opacity = atNative ? 1.0 : 0.45;

        double badgeW = _badgeBorder.ActualWidth > 1 ? _badgeBorder.ActualWidth : _measuredBadgeWidth;
        double badgeH = _badgeBorder.ActualHeight > 1 ? _badgeBorder.ActualHeight : _measuredBadgeHeight;
        switch (_badgeAnchor)
        {
            case DesktopCardStageBadgeAnchor.Turntable:
                _badgeSize.ScaleX = _badgeSize.ScaleY = scale;
                _badgeTranslate.X = cardLocalX + 16 * scale;
                _badgeTranslate.Y = cardLocalY + 12 * scale;
                break;
            case DesktopCardStageBadgeAnchor.TopLeft:
                _badgeTranslate.X = cardLocalX + 12.0 * scale;
                _badgeTranslate.Y = cardLocalY + 12.0 * scale;
                break;
            case DesktopCardStageBadgeAnchor.RightCenter:
                _badgeTranslate.X = cardLocalX + Math.Max(8.0, scaledW - badgeW - 14.0 * scale);
                _badgeTranslate.Y = cardLocalY + Math.Max(4.0, (scaledH - badgeH) * 0.5);
                break;
            case DesktopCardStageBadgeAnchor.PortraitUpper:
                _badgeTranslate.X = cardLocalX + Math.Max(8.0, (scaledW - badgeW) * 0.5);
                _badgeTranslate.Y = cardLocalY + 52.0 * scale;
                break;
            default:
                _badgeTranslate.X = cardLocalX + Math.Max(8.0, (scaledW - badgeW) * 0.5);
                _badgeTranslate.Y = cardLocalY + 14.0 * scale;
                break;
        }
    }

    /// <summary>在吸附至 100% 原生倍率时触发短暂的边缘微光脉冲。/ Triggers a brief crystal rim flash when snapping to the 100% magnetic detent.</summary>
    internal void TriggerDetentFlash()
    {
        if (_closed || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
            return;

        long now = Stopwatch.GetTimestamp();
        if (_lastDetentFlashTicks != 0 && Stopwatch.GetElapsedTime(_lastDetentFlashTicks, now).TotalMilliseconds < 400.0)
            return;
        _lastDetentFlashTicks = now;

        int version = ++_detentFlashVersion;
        GlassControlMotion.Cancel(_detentFlashRim, OpacityProperty);
        _detentFlashRim.Opacity = 0.0;
        GlassControlMotion.Animate(
            _detentFlashRim,
            OpacityProperty,
            0.26,
            TimeSpan.FromMilliseconds(90),
            animate: true,
            completed: () =>
            {
                if (!_closed && _detentFlashVersion == version)
                    GlassControlMotion.Animate(_detentFlashRim, OpacityProperty, 0.0, TimeSpan.FromMilliseconds(220), animate: true);
            });
    }

    /// <summary>
    /// 保持舞台画面覆盖若干渲染帧以待宿主卡片完成最终矢量提交，随后自动关闭释放位图。
    /// Keeps the stage visible for a few MIL frames while the host commits its crisp final vector card underneath, then closes.
    /// </summary>
    internal void DismissAfterFrames(int frameCount, Action? onDismissed)
    {
        if (_closed)
        {
            onDismissed?.Invoke();
            return;
        }

        _onFirstFramePainted = null;
        _pendingFirstFrameRemaining = 0;
        _pendingDismissFramesRemaining = Math.Max(1, frameCount);
        _onDismissed = onDismissed;
        HookRendering();
    }

    /// <summary>立即取消所有渲染回调、清空位图引用并关闭舞台窗口。/ Immediately unhooks rendering, releases snapshot bitmap, and closes the stage.</summary>
    internal void ForceCloseImmediate()
    {
        if (_closed)
            return;
        _closed = true;
        _detentFlashVersion++;
        UnhookRendering();
        _onFirstFramePainted = null;
        _onDismissed = null;
        GlassControlMotion.Cancel(_detentFlashRim, OpacityProperty);
        _snapshotImage.Source = null;
        _rimBorder.BorderBrush = null;
        _detentFlashRim.BorderBrush = null;
        try { Close(); } catch (InvalidOperationException) { }
    }

    /// <summary>窗口关闭时兜底解绑渲染回调并释放位图引用。/ Guarantees rendering callback unhooking and bitmap release on window close.</summary>
    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _detentFlashVersion++;
        UnhookRendering();
        _onFirstFramePainted = null;
        _onDismissed = null;
        GlassControlMotion.Cancel(_detentFlashRim, OpacityProperty);
        _snapshotImage.Source = null;
        _rimBorder.BorderBrush = null;
        _detentFlashRim.BorderBrush = null;
        base.OnClosed(e);
    }

    private void HookRendering()
    {
        if (_renderHooked || _closed)
            return;
        CompositionTarget.Rendering += OnStageRendering;
        _renderHooked = true;
    }

    private void UnhookRendering()
    {
        if (!_renderHooked)
            return;
        CompositionTarget.Rendering -= OnStageRendering;
        _renderHooked = false;
    }

    private void OnStageRendering(object? sender, EventArgs e)
    {
        if (_closed)
        {
            UnhookRendering();
            return;
        }

        if (_pendingFirstFrameRemaining > 0)
        {
            _pendingFirstFrameRemaining--;
            if (_pendingFirstFrameRemaining == 0)
            {
                var cb = _onFirstFramePainted;
                _onFirstFramePainted = null;
                if (_pendingDismissFramesRemaining <= 0)
                    UnhookRendering();
                cb?.Invoke();
            }
            return;
        }

        if (_pendingDismissFramesRemaining > 0)
        {
            _pendingDismissFramesRemaining--;
            if (_pendingDismissFramesRemaining == 0)
            {
                var done = _onDismissed;
                _onDismissed = null;
                ForceCloseImmediate();
                done?.Invoke();
            }
            return;
        }

        UnhookRendering();
    }
}
