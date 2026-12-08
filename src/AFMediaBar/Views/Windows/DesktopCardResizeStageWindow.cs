using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Interop;

namespace AFMediaBar.Views.Windows;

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
    private readonly ScaleTransform _cardScale;
    private readonly TranslateTransform _cardTranslate;
    private readonly Border _badgeBorder;
    private readonly TextBlock _badgeText;
    private readonly Border _gaugeBg;
    private readonly Border _gaugeFill;
    private readonly ScaleTransform _gaugeFillScale;
    private readonly Border _gaugeHomeTick;
    private readonly TranslateTransform _badgeTranslate;

    private double _envOriginDipX;
    private double _envOriginDipY;
    private double _baseCardWidth;
    private double _baseCardHeight;
    private double _baseShadowH;
    private double _baseShadowTop;
    private double _baseScale = 1.0;
    private int _lastBadgePercent = -1;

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
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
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

        _rimBorder = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            BorderThickness = new Thickness(1.15),
            Opacity = 0.24,
            SnapsToDevicePixels = false,
            IsHitTestVisible = false
        };

        _badgeText = new TextBlock
        {
            Text = "100%",
            Width = 34,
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

        var gaugeHost = new Grid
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
            RenderTransform = _badgeTranslate,
            IsHitTestVisible = false,
            Child = pillStack
        };

        _root = new Grid { Background = Brushes.Transparent, ClipToBounds = false };
        _root.Children.Add(_snapshotImage);
        _root.Children.Add(_rimBorder);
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
        Rect unionDip,
        double baseScale,
        double baseCardWidth,
        double baseCardHeight,
        double baseShadowH,
        double baseShadowTop,
        double baseShadowBottom,
        double cornerRadius,
        RenderTargetBitmap snapshot,
        Brush? rimBrush,
        Brush? badgeBg,
        Brush? badgeBorderBrush,
        Brush? badgeForeground,
        Brush? gaugeTrackBrush,
        Brush? gaugeFillBrush,
        Brush? homeTickBrush,
        bool topmost,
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

        _snapshotImage.Width = baseCardWidth * _baseScale + baseShadowH * 2.0;
        _snapshotImage.Height = baseCardHeight * _baseScale + baseShadowTop + baseShadowBottom;
        _snapshotImage.Source = snapshot;

        _rimBorder.BorderBrush = rimBrush;
        _rimBorder.CornerRadius = new CornerRadius(cornerRadius);

        _badgeBorder.Background = badgeBg ?? Brushes.Black;
        _badgeBorder.BorderBrush = badgeBorderBrush;
        _badgeText.Foreground = badgeForeground ?? Brushes.White;
        _gaugeBg.Background = gaugeTrackBrush ?? Brushes.Gray;
        _gaugeFill.Background = gaugeFillBrush ?? Brushes.White;
        _gaugeHomeTick.Background = homeTickBrush ?? Brushes.White;

        Topmost = topmost;
        Left = _envOriginDipX;
        Top = _envOriginDipY;
        Width = envW;
        Height = envH;

        UpdateFrame(_baseScale, initialCardLeftDip, initialCardTopDip, cornerRadius, badgeForeground, homeTickBrush);

        _onFirstFramePainted = onFirstFramePainted;
        _pendingFirstFrameRemaining = 1;
        HookRendering();
        Show();
        UpdateLayout();
    }

    /// <summary>
    /// 在 VSync 帧内以零布局方式更新快照缩放、边框高光与比例微槽。
    /// Updates snapshot GPU scale/translate, conformal rim geometry, and zero-layout telemetry pill on VSync.
    /// </summary>
    internal void UpdateFrame(
        double scale,
        double cardLeftDip,
        double cardTopDip,
        double cornerRadius,
        Brush? defaultTickBrush,
        Brush? nativeTickBrush)
    {
        if (_closed)
            return;

        double ratio = scale / _baseScale;
        double scaledW = _baseCardWidth * scale;
        double scaledH = _baseCardHeight * scale;

        _cardScale.ScaleX = ratio;
        _cardScale.ScaleY = ratio;
        _cardTranslate.X = (cardLeftDip - _envOriginDipX) - _baseShadowH * ratio;
        _cardTranslate.Y = (cardTopDip - _envOriginDipY) - _baseShadowTop * ratio;

        _rimBorder.Margin = new Thickness(cardLeftDip - _envOriginDipX, cardTopDip - _envOriginDipY, 0, 0);
        _rimBorder.Width = scaledW;
        _rimBorder.Height = scaledH;
        _rimBorder.CornerRadius = new CornerRadius(cornerRadius * scale);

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

        double badgeW = _badgeBorder.ActualWidth > 1 ? _badgeBorder.ActualWidth : 102.0;
        _badgeTranslate.X = (cardLeftDip - _envOriginDipX) + Math.Max(10.0, (scaledW - badgeW) * 0.5);
        _badgeTranslate.Y = (cardTopDip - _envOriginDipY) + 12.0;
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
        UnhookRendering();
        _onFirstFramePainted = null;
        _onDismissed = null;
        _snapshotImage.Source = null;
        _rimBorder.BorderBrush = null;
        try { Close(); } catch (InvalidOperationException) { }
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
