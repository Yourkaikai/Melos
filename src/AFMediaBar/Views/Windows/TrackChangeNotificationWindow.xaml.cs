using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Components;
using Wpf.Ui.Controls;

namespace AFMediaBar.Views.Windows;

/// <summary>可复用、非激活的曲目切换通知窗口。 / Reusable, non-activating track-change notification window.</summary>
public partial class TrackChangeNotificationWindow : LayeredGlassWindow
{
    private const int ContentSizeAttemptCount = 3;
    private const double ContentSizeTolerance = 0.5;
    private readonly DispatcherTimer _hideTimer;
    private DisplayMonitorInfo? _currentMonitor;
    private TrackChangeNotificationPosition _currentPosition;
    private Rect? _capsuleAnchor;
    private bool _hasCompletedInitialLayout;
    private int _presentationVersion;

    /// <summary>创建通知窗口并接入统一窗口外观。 / Creates the notification window and attaches unified window appearance.</summary>
    public TrackChangeNotificationWindow(WindowAppearanceService appearanceService)
    {
        WindowHelper.SetNoActivate(this);
        InitializeComponent();
        FocusLyricsWindow.FollowPresentation(this);
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        ApplyMotionEffects(MotionPolicy.ResolveCurrent());
        Left = -10000;
        Top = -10000;
        appearanceService.AttachCustomRoundedSurface(this);
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _hideTimer.Tick += HideTimer_Tick;
    }

    /// <summary>
    /// 更新并显示通知；首次显示会等待布局稳定，重复调用会复用 HWND 并重置停留时间。
    /// Updates and shows the notification; the first presentation waits for stable layout,
    /// while subsequent calls reuse its HWND and reset dwell time.
    /// </summary>
    public void ShowNotification(TrackChangeNotificationRequest request, Rect? capsuleAnchor = null)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ShowNotification(request, capsuleAnchor));
            return;
        }

        if (FocusLyricsWindow.Covers(request.Monitor.MonitorArea)) return;
        var replacesVisibleNotification = IsVisible && _hasCompletedInitialLayout;
        var presentationVersion = ++_presentationVersion;
        var motion = MotionPolicy.ResolveCurrent();
        _hideTimer.Stop();
        StopAnimations();
        ApplyMotionEffects(motion);
        _currentMonitor = request.Monitor;
        _currentPosition = request.Settings.Position;
        _capsuleAnchor = _currentPosition == TrackChangeNotificationPosition.Capsule ? capsuleAnchor : null;
        ApplySnapshot(request.Snapshot);

        if (!IsVisible)
        {
            Opacity = 0;
            Show();
        }

        if (!_hasCompletedInitialLayout)
        {
            // FluentWindow 在第一次 Show 后才完成模板和窗口框架测量；首帧保持透明且位于屏外，
            // 等 SizeToContent 稳定后再定位。FluentWindow completes template/chrome measurement after
            // the first Show call; keep that frame transparent and off-screen until SizeToContent settles.
            Dispatcher.BeginInvoke(
                () => CompletePresentation(request, presentationVersion, motion, replacesVisibleNotification),
                DispatcherPriority.ContextIdle);
            return;
        }

        CompletePresentation(request, presentationVersion, motion, replacesVisibleNotification);
    }

    private void CompletePresentation(
        TrackChangeNotificationRequest request,
        int presentationVersion,
        MotionProfile motion,
        bool replacesVisibleNotification)
    {
        if (presentationVersion != _presentationVersion || !IsVisible)
            return;

        EnsureContentSizedWindow();
        PositionOnMonitor(request.Monitor, request.Settings.Position);
        _hasCompletedInitialLayout = true;
        Opacity = 1;
        BeginEntryAnimation(request.Settings.Position, motion, replacesVisibleNotification);

        _hideTimer.Interval = TimeSpan.FromMilliseconds(request.Settings.DurationMilliseconds);
        _hideTimer.Start();
    }

    /// <summary>
    /// 按“客户端尺寸等于内容期望尺寸”校验并修正窗口尺寸。
    /// 首次 Show 时 WPF 仍按窗口当时的标题栏和边框补偿 <c>SizeToContent</c>：窗口在 96 DPI 下比内容宽出
    /// 16 物理像素、高出 39 物理像素（<c>SM_CXSIZEFRAME</c> 与 <c>SM_CYCAPTION</c> 的合计），内容停在左上角，
    /// 右侧与下方留下空带；复用同一 HWND 的后续呈现不再补偿标题栏，尺寸因此正常。
    /// 这里在窗口框架稳定后重新施加一次 <c>SizeToContent</c>，让首次呈现与后续复用得到同一尺寸。
    /// Verifies and corrects the window size against the content's desired size. On the first Show, WPF still compensates
    /// <c>SizeToContent</c> for the caption and frame the window had at that moment: the window is 16 physical pixels wider
    /// and 39 physical pixels taller than its content at 96 DPI (the combined <c>SM_CXSIZEFRAME</c> and <c>SM_CYCAPTION</c>
    /// metrics), and the content stays anchored to the top-left with empty strips at the right and bottom. Later
    /// presentations reuse the HWND without that compensation and size correctly. Re-applying <c>SizeToContent</c> once the
    /// window frame has settled makes the first presentation match every later one.
    /// </summary>
    private void EnsureContentSizedWindow()
    {
        for (var attempt = 0; attempt < ContentSizeAttemptCount; attempt++)
        {
            UpdateLayout();
            var desired = AnimatedRoot.DesiredSize;
            var widthMatches = Math.Abs(ActualWidth - desired.Width) <= ContentSizeTolerance;
            var heightMatches = Math.Abs(ActualHeight - desired.Height) <= ContentSizeTolerance;
            if (desired.Width > 0 && desired.Height > 0 && widthMatches && heightMatches)
            {
                return;
            }

            var sizeToContent = SizeToContent;
            SizeToContent = System.Windows.SizeToContent.Manual;
            SizeToContent = sizeToContent;
        }

        Debug.WriteLine(
            $"[TrackChangeNotification] Content size did not settle: window {ActualWidth}x{ActualHeight}, " +
            $"content {AnimatedRoot.DesiredSize.Width}x{AnimatedRoot.DesiredSize.Height}");
    }

    /// <summary>补全当前可见通知的封面或文字，不重新显示窗口或重置计时。 / Enriches artwork or text for the visible notification without re-showing it or resetting its timer.</summary>
    public void UpdateSnapshot(MediaSnapshot snapshot)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => UpdateSnapshot(snapshot));
            return;
        }

        if (!IsVisible || _currentMonitor is null)
            return;

        ApplySnapshot(snapshot);
        if (!_hasCompletedInitialLayout)
            return;

        UpdateLayout();
        PositionOnMonitor(_currentMonitor, _currentPosition);
    }

    private void ApplySnapshot(MediaSnapshot snapshot)
    {
        TitleText.Text = snapshot.Title;
        ArtistText.Text = string.IsNullOrWhiteSpace(snapshot.Artist)
            ? snapshot.SourceName
            : snapshot.Artist;
        var artwork = snapshot.Artwork;
        if (ReferenceEquals(ArtworkPaint.ImageSource, artwork))
            return;

        ArtworkPaint.ImageSource = artwork;
        ArtworkPlaceholder.Visibility = artwork is null ? Visibility.Visible : Visibility.Collapsed;
        UpdateArtworkLightVisibility();
    }

    private void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast))
            Dispatcher.InvokeAsync(UpdateArtworkLightVisibility);
    }

    private void UpdateArtworkLightVisibility() =>
        LocalAlbumLight.Visibility = ArtworkPaint.ImageSource is not null && !SystemParameters.HighContrast
            ? Visibility.Visible
            : Visibility.Hidden;

    /// <summary>立即隐藏通知并取消动画和计时。 / Immediately hides the notification and cancels animations and timing.</summary>
    public void HideImmediately()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(HideImmediately);
            return;
        }

        _presentationVersion++;
        _hideTimer.Stop();
        StopAnimations();
        AnimatedRoot.Effect = null;
        ArtworkPaint.ImageSource = null;
        ArtworkPlaceholder.Visibility = Visibility.Visible;
        UpdateArtworkLightVisibility();
        if (IsVisible)
            Hide();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Dispatcher.InvokeAsync(() =>
        {
            if (IsVisible && _currentMonitor is { } monitor)
                PositionOnMonitor(monitor with { DpiX = (uint)Math.Round(newDpi.PixelsPerInchX),
                    DpiY = (uint)Math.Round(newDpi.PixelsPerInchY) }, _currentPosition);
        });
    }

    private void PositionOnMonitor(DisplayMonitorInfo monitor, TrackChangeNotificationPosition position)
    {
        var scaleX = Math.Max(1d / 96d, monitor.DpiX / 96d);
        var scaleY = Math.Max(1d / 96d, monitor.DpiY / 96d);
        var pixelSize = NotificationPlacementCalculator.ToPhysicalSize(
            new Size(Math.Max(1, ActualWidth), Math.Max(1, ActualHeight)),
            monitor.DpiX,
            monitor.DpiY);
        var point = NotificationPlacementCalculator.Calculate(
            monitor.WorkArea,
            pixelSize,
            position,
            16 * Math.Max(scaleX, scaleY), _capsuleAnchor);
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
            return;

        NativeMethods.SetWindowPos(
            handle,
            -1,
            (int)Math.Round(point.X),
            (int)Math.Round(point.Y),
            (int)Math.Ceiling(pixelSize.Width),
            (int)Math.Ceiling(pixelSize.Height),
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
    }

    private void BeginEntryAnimation(
        TrackChangeNotificationPosition position,
        MotionProfile motion,
        bool replacesVisibleNotification)
    {
        if (motion.UseDecorativeEffects)
        {
            var version = _presentationVersion;
            var reveal = DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(-16, 0, new Duration(motion.StandardDuration))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
            reveal.Completed += (_, _) =>
            {
                if (version == _presentationVersion)
                    RecordEntryTransform.BeginAnimation(TranslateTransform.XProperty, null);
            };
            RecordEntryTransform.BeginAnimation(TranslateTransform.XProperty, reveal);
        }

        if (!motion.UseTransitions || replacesVisibleNotification)
            return;

        var startsAtTop = position is TrackChangeNotificationPosition.TopLeft or
            TrackChangeNotificationPosition.TopCenter or TrackChangeNotificationPosition.TopRight;
        EntryTransform.Y = motion.UseDecorativeEffects ? (startsAtTop ? -12 : 12) : 0;
        if (motion.UseDecorativeEffects && _capsuleAnchor is { } anchor && _currentMonitor is { } monitor)
        {
            bool vertical = NotificationPlacementCalculator.IsVerticalAnchor(monitor.WorkArea, anchor);
            EntryTransform.X = vertical ? (anchor.Left < monitor.WorkArea.Left + monitor.WorkArea.Width / 2 ? -16 : 16) : 0;
            EntryTransform.Y = vertical ? 0 : (anchor.Top < monitor.WorkArea.Top + monitor.WorkArea.Height / 2 ? -16 : 16);
        }
        EntryScaleTransform.ScaleX = EntryScaleTransform.ScaleY = motion.UseDecorativeEffects ? 0.98 : 1;
        AnimatedRoot.Opacity = 0;

        var duration = motion.StandardDuration;
        GlassControlMotion.Animate(EntryTransform, TranslateTransform.XProperty, 0, duration, motion.UseDecorativeEffects);
        GlassControlMotion.Animate(EntryTransform, TranslateTransform.YProperty, 0, duration, motion.UseDecorativeEffects);
        GlassControlMotion.Animate(EntryScaleTransform, ScaleTransform.ScaleXProperty, 1, duration, motion.UseDecorativeEffects);
        GlassControlMotion.Animate(EntryScaleTransform, ScaleTransform.ScaleYProperty, 1, duration, motion.UseDecorativeEffects);
        GlassControlMotion.Animate(AnimatedRoot, OpacityProperty, 1, duration, true);
    }

    private void HideTimer_Tick(object? sender, EventArgs e)
    {
        _hideTimer.Stop();
        var version = _presentationVersion;
        var motion = MotionPolicy.ResolveCurrent();
        if (!motion.UseTransitions)
        {
            HideImmediately();
            return;
        }

        GlassControlMotion.Animate(AnimatedRoot, OpacityProperty, 0, motion.ExitDuration, true, completed: () =>
        {
            if (version == _presentationVersion && IsVisible)
                HideImmediately();
        });
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e) => HideImmediately();

    private void StopAnimations()
    {
        GlassControlMotion.Animate(AnimatedRoot, OpacityProperty, 1, TimeSpan.Zero, false);
        GlassControlMotion.Animate(EntryScaleTransform, ScaleTransform.ScaleXProperty, 1, TimeSpan.Zero, false);
        GlassControlMotion.Animate(EntryScaleTransform, ScaleTransform.ScaleYProperty, 1, TimeSpan.Zero, false);
        GlassControlMotion.Animate(EntryTransform, TranslateTransform.XProperty, 0, TimeSpan.Zero, false);
        GlassControlMotion.Animate(EntryTransform, TranslateTransform.YProperty, 0, TimeSpan.Zero, false);
        RecordEntryTransform.BeginAnimation(TranslateTransform.XProperty, null);
    }

    private void ApplyMotionEffects(MotionProfile motion)
    {
        if (motion.UseDecorativeEffects)
            AnimatedRoot.SetResourceReference(Border.EffectProperty, "AfNotificationShadowEffect");
        else
            AnimatedRoot.Effect = null;
    }

    /// <summary>
    /// 在通知浮窗隐藏且空闲超期后彻底销毁分层 HWND 与视觉树，供下次切歌通知时按需重建。
    /// Permanently closes the hidden notification HWND and releases its visual tree during idle memory reclamation.
    /// </summary>
    public void CloseForIdleReclaim()
    {
        _presentationVersion++;
        _hideTimer.Stop();
        StopAnimations();
        AnimatedRoot.Effect = null;
        ArtworkPaint.ImageSource = null;
        Resources.Clear();
        Content = null;
        Close();
    }

    /// <summary>停止通知计时并释放窗口。 / Stops notification timing and releases the window.</summary>
    protected override void OnClosed(EventArgs e)
    {
        SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
        _presentationVersion++;
        _hideTimer.Stop();
        _hideTimer.Tick -= HideTimer_Tick;
        StopAnimations();
        base.OnClosed(e);
    }
}
