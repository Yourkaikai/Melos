using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using Microsoft.Extensions.DependencyInjection;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace AFMediaBar.Views.Windows;

/// <summary>
/// Melos 唱片主题的软件更新窗口：支持接入真实 <see cref="UpdateService"/> 更新流、最小化收进任务栏/灵动岛胶囊播放实时更新进度动画，
/// 以及从「关于与更新」页触发的交互式预览模式。
/// Record-themed software update window for Melos, supporting live <see cref="UpdateService"/> workflows,
/// minimize-to-capsule progress animation inside the taskbar/Dynamic Island capsule, and an About-page preview demo.
/// </summary>
public partial class UpdateCeremonyCardWindow : LayeredGlassWindow
{
    private const int DwmNcRenderingPolicy = 2;
    private const int DwmNcRenderingDisabled = 1;
    private const uint SwpFrameChanged = 0x0020;
    private const int MaximumAnimatedHighlights = 4;
    private const int ContentSizeAttemptCount = 3;
    private const double ContentSizeTolerance = 0.5;
    private const double PreviewDownloadDurationSeconds = 5.8;

    private static readonly SolidColorBrush HighlightTextBrush = CreateFrozenBrush(0xDF, 0xE1, 0xE5);
    private Brush TrackNumberBrush => (Brush)Resources["UpdateArrow"];

    private static UpdateCeremonyCardWindow? _activeInstance;
    private static CapsuleUpdateBannerState _currentCapsuleBanner = CapsuleUpdateBannerState.Inactive;

    private readonly UpdateService? _updateService;
    private readonly bool _isPreviewMode;
    private readonly bool _userInitiated;
    private readonly string _previewCurrentVersion;
    private readonly List<(UIElement Row, TranslateTransform Shift)> _changelogRows = [];

    private UpdateState _currentState;
    private CardStage _stage = CardStage.Invitation;
    private bool _isMinimizedToCapsule;
    private bool _renderLoopSubscribed;
    private bool _isClosing;
    private bool _hasUserMovedWindow;
    private bool _isDragging;
    private bool _screenOff;
    private readonly Stopwatch _previewClock = new();
    private bool _liveInstallTriggered;
    private long _lastFrameTimestamp;
    private double _targetProgress;
    private double _displayedProgress;
    private int _lastDisplayedPercent = -1;
    private long? _transferBytes;
    private int _lastTransferTenth = -1;
    private DispatcherTimer? _previewProgressTimer;
    private bool _previewVerifyApplied;

    private enum CardStage
    {
        Invitation,
        ActiveProgress,
        Ready,
        PreviewFinale,
        FailedOrBlocked
    }

    /// <summary>最小化胶囊更新状态变化时触发，由宿主广播到所有任务栏与灵动岛胶囊。 / Raised when the minimized capsule update banner state changes so hosts can render it inside the taskbar/island capsule.</summary>
    public static event Action<CapsuleUpdateBannerState>? CapsuleBannerStateChanged;

    /// <summary>当前生效的胶囊更新状态快照（供新建/重建的任务栏窗口即时补播）。 / Current minimized capsule update state for replaying onto newly created taskbar hosts.</summary>
    public static CapsuleUpdateBannerState CurrentCapsuleBannerState => _currentCapsuleBanner;

    /// <summary>当前是否已有活跃更新窗口处于打开或最小化至胶囊状态。 / Whether an update window session is currently open or minimized to the capsule.</summary>
    public static bool IsCurrentlyOpen => _activeInstance is { _isClosing: false, _isPreviewMode: false } instance && (instance.IsVisible || instance._isMinimizedToCapsule);

    /// <summary>当前更新窗口是否正最小化在任务栏/灵动岛胶囊中运行。 / Whether the update window is currently minimized into the taskbar/Dynamic Island capsule.</summary>
    public static bool IsMinimizedToCapsule => _activeInstance is { _isClosing: false, _isPreviewMode: false, _isMinimizedToCapsule: true };

    /// <summary>
    /// 以真实更新模式打开或还原更新窗口，并绑定到 <paramref name="updateService"/> 的实时状态流。
    /// Opens or restores the update window in live update mode bound to <paramref name="updateService"/>.
    /// </summary>
    /// <param name="updateService">软件更新协调服务。/ Software update coordination service.</param>
    /// <param name="appearanceService">窗口外观服务；为空时自动从容器解析。/ Optional window appearance service; resolved from DI when null.</param>
    /// <param name="userInitiated">是否由用户主动点击触发（自动提示为 false，绝不抢前台焦点）。/ True when explicitly user-triggered; passive auto-prompts pass false so focus is never stolen.</param>
    /// <returns>正在使用的更新窗口实例。/ The active update window instance.</returns>
    public static UpdateCeremonyCardWindow ShowForUpdate(
        UpdateService updateService,
        WindowAppearanceService? appearanceService = null,
        bool userInitiated = true)
    {
        ArgumentNullException.ThrowIfNull(updateService);
        appearanceService ??= TryResolveAppearanceService();

        if (_activeInstance is { _isClosing: false } existing)
        {
            if (!existing._isPreviewMode && ReferenceEquals(existing._updateService, updateService))
            {
                existing.HandleLiveStateChanged(updateService.CurrentState);
                if (existing._isMinimizedToCapsule && userInitiated)
                    existing.RestoreFromCapsule();
                else if (userInitiated)
                    existing.Activate();
                return existing;
            }

            existing.CloseImmediately();
        }

        var window = new UpdateCeremonyCardWindow(
            updateService,
            appearanceService,
            previewMode: false,
            previewCurrentVersion: null,
            userInitiated: userInitiated);
        _activeInstance = window;
        window.PresentCard();
        return window;
    }

    /// <summary>
    /// 若当前有最小化在胶囊中的更新/演示窗口则立即还原，否则以真实更新模式打开窗口。
    /// Restores an active window minimized in the capsule (live or preview), or opens a live update window when none is active.
    /// </summary>
    public static UpdateCeremonyCardWindow? RestoreFromCapsuleOrShow(
        UpdateService? updateService,
        WindowAppearanceService? appearanceService = null)
    {
        if (_activeInstance is { _isClosing: false, _isPreviewMode: false } existing)
        {
            if (existing._isMinimizedToCapsule)
                existing.RestoreFromCapsule();
            else
                existing.Activate();
            return existing;
        }

        return updateService is not null
            ? ShowForUpdate(updateService, appearanceService, userInitiated: true)
            : null;
    }

    /// <summary>
    /// 以交互式演示模式打开更新窗口，供用户在「关于与更新」页体验唱片更新窗口与最小化到胶囊的完整进度动画。
    /// Opens the update window in interactive preview mode so users can experience the record card and minimized capsule progress on demand.
    /// </summary>
    public static UpdateCeremonyCardWindow ShowPreviewDemo(
        string? currentVersion,
        WindowAppearanceService? appearanceService = null)
    {
        appearanceService ??= TryResolveAppearanceService();
        if (_activeInstance is { _isClosing: false } existing)
        {
            if (!existing._isPreviewMode)
            {
                if (existing._isMinimizedToCapsule) existing.RestoreFromCapsule();
                else existing.Activate();
                return existing;
            }
            existing.CloseImmediately();
        }

        var window = new UpdateCeremonyCardWindow(
            updateService: null,
            appearanceService: appearanceService,
            previewMode: true,
            previewCurrentVersion: currentVersion,
            userInitiated: true);
        _activeInstance = window;
        window.PresentCard();
        return window;
    }

    private UpdateCeremonyCardWindow(
        UpdateService? updateService,
        WindowAppearanceService? appearanceService,
        bool previewMode,
        string? previewCurrentVersion,
        bool userInitiated)
    {
        _updateService = updateService;
        _isPreviewMode = previewMode;
        _userInitiated = userInitiated;
        _previewCurrentVersion = ResolvePreviewCurrentVersion(previewCurrentVersion);
        _currentState = previewMode
            ? CreatePreviewState(_previewCurrentVersion)
            : updateService!.CurrentState;

        ShowActivated = UpdateCardWindowPolicy.ShouldActivateOnPresent(userInitiated);

        InitializeComponent();
        if (!userInitiated) FocusLyricsWindow.FollowPresentation(this);
        BlueNoiseDitherBrush.Apply(CardDitherVeil, System.Windows.Shapes.Shape.FillProperty, false);
        ApplyAlbumTone(MediaSessionService.Current?.CurrentSnapshot?.Artwork);

        // Attach to shared layered per-pixel pipeline so WPF-UI FluentWindow never paints
        // an opaque rectangular backdrop or leaks ApplicationThemeManager.Changed on close (BUG-099).
        appearanceService?.AttachCustomRoundedSurface(this);
        ApplyBorderlessPerPixelFrame(handle: IntPtr.Zero);

        StateChanged += OnCardStateChanged;
        HardwarePerformanceTierPolicy.TierChanged += OnTierChanged;
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        Translations.LanguageChanged += OnLanguageChanged;
        if (!_isPreviewMode && _updateService is not null)
            _updateService.UpdateStateChanged += OnUpdateStateChanged;

        if (_isPreviewMode) MinimizeButton.Visibility = CeremonyMinimizeButton.Visibility = Visibility.Collapsed;
        ApplyMotionCapability();
        PopulateInvitationContent();

        // If opened while a download/verification is already in flight, land directly on progress view.
        if (!_isPreviewMode && _currentState.Phase is UpdatePhase.Downloading or UpdatePhase.Verifying)
        {
            EnterProgressStage(animateTransition: false);
            ApplyLiveProgressState(_currentState);
        }
        else if (!_isPreviewMode && UpdateCardWindowPolicy.ShouldShowFailure(_currentState))
        {
            EnterProgressStage(animateTransition: false);
            EnterFailedOrBlockedStage(_currentState);
        }

        Left = SystemParameters.WorkArea.Left + 8;
        Top = SystemParameters.WorkArea.Top + 8;
        Opacity = 0;
    }

    private static bool IsReducedMotion => !MotionPolicy.ResolveCurrent().UseContinuousMotion;

    private bool IsPreviewProgressRunning => _isPreviewMode && _stage == CardStage.ActiveProgress;

    private static WindowAppearanceService? TryResolveAppearanceService()
    {
        try
        {
            return App.Services?.GetService<WindowAppearanceService>();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>在窗口句柄创建后剥离 Win10 原生边框并禁用 DWM 非客户区绘制。 / Strips Win10 native border styles and disables DWM non-client rendering on source initialization.</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyBorderlessPerPixelFrame(new WindowInteropHelper(this).Handle);
        _displaySource = PresentationSource.FromVisual(this) as HwndSource;
        _displaySource?.AddHook(ObserveDisplayChange);
    }

    private void ApplyBorderlessPerPixelFrame(IntPtr handle)
    {
        bool isWin11OrNewer = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
        var policy = DesktopCardWindowFramePolicy.Resolve(isWin11OrNewer);
        if (policy.ClearWindowBorderBrushAndThickness)
        {
            SetCurrentValue(BorderThicknessProperty, new Thickness(0));
            SetCurrentValue(BorderBrushProperty, Brushes.Transparent);
        }
        if (policy.ClearWindowChrome)
            ClearValue(WindowChrome.WindowChromeProperty);
        if (policy.PreservePerPixelTransparency)
            SetCurrentValue(BackgroundProperty, Brushes.Transparent);

        if (handle == IntPtr.Zero)
            return;

        if (PresentationSource.FromVisual(this) is HwndSource { CompositionTarget: { } target })
            target.BackgroundColor = Colors.Transparent;

        if (policy.StripNativeBorderStyles)
        {
            int style = NativeMethods.GetWindowLong(handle, NativeMethods.GWL_STYLE);
            int sanitized = DesktopCardWindowFramePolicy.SanitizeWindowStyle(style, isWin11OrNewer);
            if (sanitized != style)
            {
                NativeMethods.SetWindowLong(handle, NativeMethods.GWL_STYLE, sanitized);
                NativeMethods.SetWindowPos(
                    handle, 0, 0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER |
                    NativeMethods.SWP_NOACTIVATE | SwpFrameChanged);
            }
        }

        if (policy.DisableDwmNonClientRendering)
        {
            int ncPolicy = DwmNcRenderingDisabled;
            _ = DwmSetWindowAttribute(handle, DwmNcRenderingPolicy, ref ncPolicy, sizeof(int));
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);

    private void PresentCard()
    {
        Show();
        Dispatcher.BeginInvoke(CompleteInitialPresentation, DispatcherPriority.ContextIdle);
    }

    private void CompleteInitialPresentation()
    {
        if (_isClosing || !IsVisible || _isMinimizedToCapsule)
            return;

        EnsureContentSizedWindow();
        if (!_hasUserMovedWindow)
            PositionNearWorkAreaBottomRight();
        UpdateCardClipGeometry();
        Opacity = 1;

        if (UpdateCardWindowPolicy.ShouldActivateOnPresent(_userInitiated))
            Activate();

        if (_stage == CardStage.ActiveProgress)
            StartRenderLoop();

        if (IsReducedMotion)
        {
            CardRoot.Opacity = 1;
            CardRootScale.ScaleX = 1;
            CardRootScale.ScaleY = 1;
            CardRootTranslate.Y = 0;
            RevealChangelogRowsInstant();
        }
        else
        {
            PlayCardEntranceAnimation();
        }
    }

    private void EnsureContentSizedWindow()
    {
        for (var attempt = 0; attempt < ContentSizeAttemptCount; attempt++)
        {
            UpdateLayout();
            var desired = CardRoot.DesiredSize;
            var heightMatches = Math.Abs(ActualHeight - desired.Height) <= ContentSizeTolerance;
            if (desired.Height > 0 && heightMatches)
                return;

            SizeToContent = SizeToContent.Manual;
            SizeToContent = SizeToContent.Height;
        }
    }

    private Rect GetCurrentWorkArea()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
            return SystemParameters.WorkArea;

        var physicalArea = MonitorUtil.GetMonitor(handle).workArea;
        if (physicalArea.Width <= 0 || physicalArea.Height <= 0)
            return SystemParameters.WorkArea;

        var transformFromDevice = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice;
        var topLeft = transformFromDevice?.Transform(physicalArea.TopLeft) ?? physicalArea.TopLeft;
        var bottomRight = transformFromDevice?.Transform(physicalArea.BottomRight) ?? physicalArea.BottomRight;
        return new Rect(
            topLeft.X,
            topLeft.Y,
            Math.Max(1, bottomRight.X - topLeft.X),
            Math.Max(1, bottomRight.Y - topLeft.Y));
    }

    private void PositionNearWorkAreaBottomRight()
    {
        // Initial unmoved placement anchors to the primary monitor work area so off-screen (-10000,-10000)
        // staging never pulls the window onto a leftmost secondary monitor; dragged windows clamp to their current monitor.
        var workArea = SystemParameters.WorkArea;
        FitCard(workArea);
        var width = ActualWidth > 1 ? ActualWidth : Width;
        var height = ActualHeight > 1 ? ActualHeight : Math.Max(260, CardRoot.DesiredSize.Height);

        var targetLeft = workArea.Right - width - 16;
        var targetTop = workArea.Bottom - height - 12;

        Left = Math.Max(workArea.Left + 8, Math.Min(targetLeft, workArea.Right - width - 8));
        Top = Math.Max(workArea.Top + 8, Math.Min(targetTop, workArea.Bottom - height - 8));
    }

    private void ClampToCurrentWorkArea()
    {
        var workArea = GetCurrentWorkArea();
        FitCard(workArea);
        var width = ActualWidth > 1 ? ActualWidth : Width;
        var height = ActualHeight > 1 ? ActualHeight : Math.Max(260, CardRoot.DesiredSize.Height);

        Left = Math.Max(workArea.Left + 8, Math.Min(Left, workArea.Right - width - 8));
        Top = Math.Max(workArea.Top + 8, Math.Min(Top, workArea.Bottom - height - 8));
    }

    private void RepositionAfterSizeChange()
    {
        if (_isDragging || !IsVisible)
            return;

        if (!_hasUserMovedWindow)
            PositionNearWorkAreaBottomRight();
        else
            ClampToCurrentWorkArea();

        UpdateCardClipGeometry();
    }

    private void UpdateCardClipGeometry()
    {
        var width = CardClipGrid.ActualWidth;
        var height = CardClipGrid.ActualHeight;
        if (width > 1 && height > 1)
            CardClipGeometry.Rect = new Rect(0, 0, width, height);
    }

    private void PlayCardEntranceAnimation()
    {
        CardRoot.Opacity = 0;
        CardRootScale.ScaleX = 0.96;
        CardRootScale.ScaleY = 0.96;
        CardRootTranslate.Y = 14;

        var duration = TimeSpan.FromMilliseconds(260);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        GlassControlMotion.Animate(CardRoot, OpacityProperty, 1, duration, animate: true, easing: ease);
        GlassControlMotion.Animate(CardRootScale, ScaleTransform.ScaleXProperty, 1, duration, animate: true, easing: ease);
        GlassControlMotion.Animate(CardRootScale, ScaleTransform.ScaleYProperty, 1, duration, animate: true, easing: ease);
        GlassControlMotion.Animate(CardRootTranslate, TranslateTransform.YProperty, 0, duration, animate: true, easing: ease);

        if (_stage == CardStage.Invitation)
            PlayChangelogCascade();
    }

    private void PlayChangelogCascade()
    {
        if (IsReducedMotion)
        {
            RevealChangelogRowsInstant();
            return;
        }

        var rowDuration = TimeSpan.FromMilliseconds(220);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        for (var index = 0; index < Math.Min(MaximumAnimatedHighlights, _changelogRows.Count); index++)
        {
            var (row, shift) = _changelogRows[index];
            var delay = TimeSpan.FromMilliseconds(60 + index * 38);
            row.Opacity = 0;
            shift.Y = 8;
            GlassControlMotion.Animate(row, OpacityProperty, 1, rowDuration, animate: true, delay: delay, easing: ease);
            GlassControlMotion.Animate(shift, TranslateTransform.YProperty, 0, rowDuration, animate: true, delay: delay, easing: ease);
        }
    }

    private void RevealChangelogRowsInstant()
    {
        foreach (var (row, shift) in _changelogRows)
        {
            GlassControlMotion.Cancel(row, OpacityProperty);
            GlassControlMotion.Cancel(shift, TranslateTransform.YProperty);
            row.Opacity = 1;
            shift.Y = 0;
        }
    }

    private void PopulateInvitationContent(bool animateReturn = false)
    {
        var manifest = _currentState.Manifest;
        var currentDisplay = _isPreviewMode
            ? _previewCurrentVersion
            : FormatDisplayOrFallback(_currentState.CurrentVersion, "V1.4");
        var targetDisplay = FormatDisplayOrFallback(_currentState.AvailableVersion, "V1.4.3");

        CurrentVersionText.Text = currentDisplay;
        TargetVersionText.Text = targetDisplay;

        ReleaseMetaText.Text = _isPreviewMode
            ? ResolveText("Update.Card.PreviewBadge", "演示预览")
            : manifest?.ReleaseDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;
        ReleaseMetaText.Visibility = ReleaseMetaText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        var title = manifest?.Title?.Trim();
        HeadlineText.Text = _currentState.IsReady
            ? ResolveText("Update.Card.Phase.Convergence", "新版本已准备就绪")
            : string.IsNullOrWhiteSpace(title) || string.Equals(title, $"Melos {targetDisplay}", StringComparison.OrdinalIgnoreCase)
                ? ResolveText("Update.Card.HeadlineDefault", "发现新版本")
                : title;

        HeadlineText.ToolTip = HeadlineText.Text == title ? title : null;
        if (_stage == CardStage.Invitation)
            Turntable.SetSleeve(false, _currentState.IsReady, animateReturn, waitForArm: animateReturn);
        PreviewNotice.Visibility = _isPreviewMode ? Visibility.Visible : Visibility.Collapsed;
        PreviewNotice.Text = ResolveText("Update.Card.Detail.PreviewDownloading", "仅演示，不会下载或安装新版本。");
        var subtitle = ResolveInvitationSubtitle();
        SubtitleText.Text = subtitle;
        SubtitleText.Visibility = string.IsNullOrWhiteSpace(subtitle) ? Visibility.Collapsed : Visibility.Visible;

        RebuildChangelogRows(manifest?.Changelog, _isPreviewMode ? null : manifest?.ReleaseNotesUrl ?? manifest?.ReleasePageUrl);

        var primaryBehavior = _isPreviewMode
            ? UpdateInvitationPrimaryBehavior.StartDownload
            : UpdateCardWindowPolicy.ResolveInvitationPrimaryBehavior(_currentState);
        UpdateNowButton.IsEnabled = !_currentState.IsInstallPaused;
        UpdateNowLabel.Text = primaryBehavior switch
        {
            _ when _isPreviewMode => ResolveText("Update.Card.Action.StartPreview", "开始演示"),
            UpdateInvitationPrimaryBehavior.InstallNow => ResolveText("Update.Card.Action.InstallNow", "立即重启并安装"),
            UpdateInvitationPrimaryBehavior.OpenDownloadPage => ResolveText("Update.Card.Action.OpenDownloadPage", "前往下载页"),
            _ => ResolveText("Update.Card.Action.UpdateNow", "立即更新")
        };
        UpdateNowIcon.Symbol = primaryBehavior switch
        {
            _ when _isPreviewMode => SymbolRegular.Play16,
            UpdateInvitationPrimaryBehavior.InstallNow => SymbolRegular.ArrowClockwise16,
            UpdateInvitationPrimaryBehavior.OpenDownloadPage => SymbolRegular.Open16,
            _ => SymbolRegular.ArrowDownload16
        };

        SnoozeButton.Visibility = _isPreviewMode ? Visibility.Collapsed : Visibility.Visible;
        SnoozeButton.IsEnabled = !_currentState.IsInstallPaused;
        SnoozeLabel.Text = _currentState.IsAutomaticInstall
            ? ResolveText("Update.Card.Action.DeferInstall", "推迟安装 24 小时")
            : ResolveText("Update.Card.Action.Snooze", "明天再提醒");
        SkipVersionLabel.Text = ResolveText("Update.Action.Skip", "跳过此版本");

        UpdateFolderButton(InvitationFolderButton);
        var showSkip = !_isPreviewMode && UpdatePresentationPolicy.CanSkipVersion(_currentState);
        SkipVersionButton.Visibility = showSkip ? Visibility.Visible : Visibility.Collapsed;

        CeremonyVersionTag.Text = _stage is CardStage.Ready or CardStage.PreviewFinale ? "Melos" : $"Melos  {targetDisplay}";
        CeremonyModeTag.Text = _isPreviewMode
            ? ResolveText("Update.Card.PreviewBadge", "演示预览")
            : ResolveText("Update.Group", "软件更新");
    }

    private string ResolveInvitationSubtitle()
    {
        if (_isPreviewMode)
            return string.Empty;
        if (_currentState.IsInstallPaused)
            return NonAutomaticInstallHint;
        if (_currentState.Phase == UpdatePhase.Ready)
            return _currentState.CanInstallOnStartup
                ? ResolveText("Update.Card.ReadyHint", "更新将在下次启动 Melos 时自动安装，也可以立即重启安装。")
                : NonAutomaticInstallHint;
        if (_currentState.IsMandatory)
            return ResolveText("Update.Card.MandatoryHint", "该版本包含重要修复与兼容性改进，建议尽快更新。");
        return string.Empty;
    }

    private void NotesScroll_OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        var notes = (ScrollViewer)sender;
        notes.OpacityMask = !SystemParameters.HighContrast && notes.ScrollableHeight - notes.VerticalOffset > 1
            ? (Brush)FindResource("NotesFade") : null;
    }

    private void RebuildChangelogRows(IReadOnlyList<string>? changelog, string? releaseNotesUrl)
    {
        ChangelogItemsHost.Children.Clear();
        _changelogRows.Clear();

        var cleaned = new List<string>();
        if (changelog is { Count: > 0 })
        {
            foreach (var raw in changelog)
            {
                if (!string.IsNullOrWhiteSpace(raw))
                    cleaned.Add(raw.Trim());
            }
        }

        if (cleaned.Count == 0)
        {
            ChangelogFooterRow.Visibility = Visibility.Collapsed;
            ChangelogCard.Visibility = Visibility.Collapsed;
            return;
        }

        bool hasNotesUrl = !string.IsNullOrWhiteSpace(releaseNotesUrl);
        // The manifest parser already bounds the list. All entries are readable offline.
        ChangelogCard.Visibility = Visibility.Visible;

        for (var i = 0; i < cleaned.Count; i++)
        {
            var cascade = i < MaximumAnimatedHighlights && !IsReducedMotion;
            var shift = new TranslateTransform(0, cascade ? 8 : 0);
            var row = new Grid
            {
                Margin = i == 0 ? new Thickness(0) : new Thickness(0, 7, 0, 0),
                Opacity = cascade ? 0 : 1,
                RenderTransform = shift
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            row.Children.Add(new TextBlock
            {
                Text = (i + 1).ToString("00", CultureInfo.InvariantCulture),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Margin = new Thickness(0, 3, 11, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Foreground = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : TrackNumberBrush
            });

            var text = new TextBlock
            {
                Text = cleaned[i],
                FontSize = 13,
                LineHeight = 20,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                Foreground = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : HighlightTextBrush,
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(text, 1);
            row.Children.Add(text);

            ChangelogItemsHost.Children.Add(row);
            _changelogRows.Add((row, shift));
        }

        if (hasNotesUrl)
        {
            ChangelogMoreText.Text = cleaned.Count > 1
                ? ResolveFormat("Update.Card.HighlightsCount", "共 {0} 项更新", cleaned.Count)
                : string.Empty;
            ViewFullChangelogLabel.Text = ResolveText("Update.Card.Action.ViewFullChangelog", "查看完整更新日志");
            ViewFullChangelogButton.Visibility = Visibility.Visible;
            ChangelogFooterRow.Visibility = Visibility.Visible;
        }
        else
        {
            ChangelogFooterRow.Visibility = Visibility.Collapsed;
        }

        ChangelogCard.Visibility = Visibility.Visible;
    }

    private bool CanMove => IsVisible && !IsReducedMotion && !_isMinimizedToCapsule && !_isClosing;

    private void SwitchPanel(bool invitation, bool animate)
    {
        var incoming = invitation ? InvitationLayer : CeremonyLayer;
        var outgoing = invitation ? CeremonyLayer : InvitationLayer;
        var shift = invitation ? InvitationTranslate : CeremonyTranslate;
        var exitShift = invitation ? CeremonyTranslate : InvitationTranslate;
        bool changed = incoming.Visibility != Visibility.Visible || !incoming.IsHitTestVisible;
        outgoing.IsEnabled = false;
        outgoing.IsHitTestVisible = false;
        incoming.IsEnabled = true;
        incoming.Visibility = Visibility.Visible;
        incoming.IsHitTestVisible = true;
        UpdateNowButton.IsDefault = invitation;

        // Cancelled fades cannot collapse a layer that has already come back into use.
        GlassControlMotion.Animate(outgoing, OpacityProperty, 0, TimeSpan.FromMilliseconds(115), animate,
            completed: () => outgoing.Visibility = Visibility.Collapsed);
        GlassControlMotion.Animate(exitShift, TranslateTransform.YProperty, -6, TimeSpan.FromMilliseconds(125), animate);
        if (changed && animate && incoming.Opacity < .01)
            GlassControlMotion.Animate(shift, TranslateTransform.YProperty, 9, TimeSpan.Zero, false);

        var delay = TimeSpan.FromMilliseconds(changed ? 100 : 0);
        GlassControlMotion.Animate(incoming, OpacityProperty, 1, TimeSpan.FromMilliseconds(190), animate, delay);
        GlassControlMotion.Animate(shift, TranslateTransform.YProperty, 0, TimeSpan.FromMilliseconds(280), animate, delay);
    }

    private void ShowEditionMark(bool complete, bool animate)
    {
        CeremonyVersionTag.Text = complete ? "Melos" : $"Melos  {TargetVersionText.Text}";
        var fold = TimeSpan.FromMilliseconds(210);
        GlassControlMotion.Animate(WaveScale, ScaleTransform.ScaleYProperty, complete ? .06 : 1, fold, animate);
        GlassControlMotion.Animate(Waveform, OpacityProperty, complete ? 0 : 1, fold, animate);
        GlassControlMotion.Animate(EditionMark, OpacityProperty, complete ? 1 : 0,
            TimeSpan.FromMilliseconds(250), animate, TimeSpan.FromMilliseconds(180));
    }

    private void FinishRecord(CardStage stage)
    {
        bool animate = _stage == CardStage.ActiveProgress && CanMove;
        StopRenderLoop();
        _stage = stage;
        _displayedProgress = _targetProgress = 100;
        CeremonyPercentText.Visibility = Visibility.Collapsed;
        UpdateProgressVisuals(100);
        Turntable.SetSleeve(false, true, animate, waitForArm: true);
        ShowEditionMark(true, animate);
        if (animate)
        {
            GlassControlMotion.Animate(PhaseCopy, OpacityProperty, 0, TimeSpan.Zero, false);
            GlassControlMotion.Animate(PhaseShift, TranslateTransform.YProperty, 7, TimeSpan.Zero, false);
            GlassControlMotion.Animate(PhaseCopy, OpacityProperty, 1, TimeSpan.FromMilliseconds(235), true);
            GlassControlMotion.Animate(PhaseShift, TranslateTransform.YProperty, 0, TimeSpan.FromMilliseconds(310), true);
        }
    }

    private void EnterProgressStage(bool animateTransition)
    {
        StopPreviewTimer();

        _stage = CardStage.ActiveProgress;
        _targetProgress = 0.0;
        _displayedProgress = 0.0;
        _lastDisplayedPercent = -1;
        _lastTransferTenth = -1;
        _transferBytes = _currentState.Manifest?.Packages.FirstOrDefault()?.Size;
        _previewVerifyApplied = false;
        CeremonyDetailText.Text = string.Empty;

        CeremonyPrimaryActionButton.Visibility = Visibility.Collapsed;
        CeremonyPrimaryActionButton.IsDefault = false;
        CeremonyManualDownloadButton.Visibility = Visibility.Collapsed;
        CeremonySecondaryActionLabel.Text = _isPreviewMode
            ? ResolveText("Update.Card.Action.StopPreview", "结束演示")
            : ResolveText("Update.Card.Action.CancelDownload", "取消下载");
        CeremonySecondaryActionButton.Visibility = Visibility.Visible;
        CeremonyPercentText.Visibility = Visibility.Visible;
        Waveform.Visibility = Visibility.Visible;

        CeremonyPhaseText.Text = _isPreviewMode
            ? ResolveText("Update.Card.Phase.Downloading", "正在下载新版本")
            : ResolveText("Update.Card.Phase.Igniting", "正在准备下载");
        CeremonyFooterHintText.Text = ResolveText("Update.Card.Detail.BackgroundHint", "最小化后，可在任务栏胶囊查看进度");

        bool animate = animateTransition && CanMove;
        SwitchPanel(invitation: false, animate);
        Turntable.SetSleeve(!_liveInstallTriggered, _liveInstallTriggered, animate);
        ShowEditionMark(complete: false, animate: false);
        UpdateProgressVisuals(0.0);

        EnsureContentSizedWindow();
        RepositionAfterSizeChange();

        if (_isPreviewMode)
            StartPreviewProgressFlow();

        if (!IsReducedMotion && IsVisible && !_isMinimizedToCapsule)
            StartRenderLoop();

        SyncCapsuleBannerIfMinimized();
    }

    private void StartPreviewProgressFlow()
    {
        StopPreviewTimer();
        _previewClock.Restart();
        _previewVerifyApplied = false;

        _previewProgressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _previewProgressTimer.Tick += (_, _) => AdvancePreviewProgress(_previewClock.Elapsed.TotalSeconds);
        SyncCardTimers();
    }

    private void AdvancePreviewProgress(double elapsedSeconds)
    {
        if (_isClosing || _stage != CardStage.ActiveProgress)
        {
            StopPreviewTimer();
            return;
        }

        double u = Math.Clamp(elapsedSeconds / PreviewDownloadDurationSeconds, 0.0, 1.0);
        // A steady middle section lets people read the progress and try minimizing to the capsule.
        _targetProgress = 100 * u * u * (3 - 2 * u);

        if (u >= 0.82 && !_previewVerifyApplied)
        {
            _previewVerifyApplied = true;
            _transferBytes = null;
            CeremonyPercentText.Visibility = Visibility.Collapsed;
            CeremonyPhaseText.Text = ResolveText("Update.Card.Phase.Verifying", "正在核对安装包");
            CeremonyDetailText.Text = ResolveText("Update.Card.Detail.VerifyingSignature", "正在检查文件是否完整，请稍候。");
        }

        if (IsReducedMotion || _isMinimizedToCapsule)
        {
            _displayedProgress = _targetProgress;
            UpdateProgressVisuals(_displayedProgress);
        }

        SyncCapsuleBannerIfMinimized();

        if (u >= 1.0)
        {
            StopPreviewTimer();
            EnterPreviewFinaleStage();
        }
    }

    private string NonAutomaticInstallHint => _currentState.IsInstallPaused || _currentState.IsAutomaticInstall
        ? UpdatePresentationPolicy.ResolveReadyText(_currentState)
        : ResolveText("Update.Card.Detail.ReadyManual", "安装包已核对。现在可以重启安装，也可以稍后在“关于与更新”中继续。");

    private void EnterReadyStage()
    {
        _liveInstallTriggered = false;
        FinishRecord(CardStage.Ready);
        UpdateFolderButton(ReadyFolderButton);
        CeremonyPhaseText.Text = ResolveText("Update.Card.Phase.Convergence", "新版本已准备就绪");
        CeremonyDetailText.Text = _currentState.CanInstallOnStartup
            ? ResolveText("Update.Card.Detail.Ready", "安装包已核对。现在重启即可安装，也可以等下次打开 Melos 时自动安装。")
            : NonAutomaticInstallHint;
        CeremonyFooterHintText.Text = string.Empty;

        CeremonyPrimaryActionButton.IsEnabled = !_currentState.IsInstallPaused;
        CeremonySecondaryActionButton.IsEnabled = true;
        CeremonyPrimaryActionIcon.Symbol = SymbolRegular.ArrowClockwise16;
        CeremonyPrimaryActionLabel.Text = ResolveText("Update.Card.Action.InstallNow", "立即重启并安装");
        CeremonyPrimaryActionButton.Visibility = Visibility.Visible;
        CeremonyPrimaryActionButton.IsDefault = true;

        CeremonyManualDownloadButton.Visibility = Visibility.Collapsed;
        CeremonySecondaryActionLabel.Text = _currentState.CanInstallOnStartup
            ? ResolveText("Update.Card.Action.InstallNextLaunch", "下次启动安装")
            : ResolveText("Update.Card.Action.InstallLater", "稍后安装");
        CeremonySecondaryActionButton.Visibility = Visibility.Visible;

        EnsureContentSizedWindow();
        RepositionAfterSizeChange();

        SyncCapsuleBannerIfMinimized();
    }

    private void EnterPreviewFinaleStage()
    {
        FinishRecord(CardStage.PreviewFinale);
        CeremonyPhaseText.Text = ResolveText("Update.Card.Phase.PreviewFinale", "演示已完成");
        CeremonyDetailText.Text = ResolveText("Update.Card.Detail.PreviewFinale", "你仍在使用原来的版本。\n需要时，可以再看一次更新过程。");
        CeremonyFooterHintText.Text = string.Empty;

        CeremonyPrimaryActionButton.IsEnabled = true;
        CeremonySecondaryActionButton.IsEnabled = true;
        CeremonyPrimaryActionIcon.Symbol = SymbolRegular.ArrowCounterclockwise20;
        CeremonyPrimaryActionLabel.Text = ResolveText("Update.Card.Action.Replay", "重新演示");
        CeremonyPrimaryActionButton.Visibility = Visibility.Visible;
        CeremonyPrimaryActionButton.IsDefault = true;

        CeremonyManualDownloadButton.Visibility = Visibility.Collapsed;
        CeremonySecondaryActionLabel.Text = ResolveText("Common.Close", "关闭");
        CeremonySecondaryActionButton.Visibility = Visibility.Visible;

        EnsureContentSizedWindow();
        RepositionAfterSizeChange();

        SyncCapsuleBannerIfMinimized();
    }

    private void EnterFailedOrBlockedStage(UpdateState state)
    {
        StopRenderLoop();
        _liveInstallTriggered = false;
        _stage = CardStage.FailedOrBlocked;

        CeremonyPercentText.Visibility = Visibility.Collapsed;
        ShowEditionMark(false, false);
        Waveform.Visibility = Visibility.Collapsed;
        Turntable.SetSleeve(true, false, CanMove);
        Turntable.SetProgress(_displayedProgress / 100, false, true, IsReducedMotion);

        bool checking = state.Phase == UpdatePhase.Checking;
        CeremonyPhaseText.Text = checking ? ResolveText("Update.Status.Checking", "正在检查更新") :
            UpdateCardWindowPolicy.ResolveFailureHeadline(state);
        CeremonyDetailText.Text = checking ? string.Empty : UpdatePresentationPolicy.ResolveStatusText(
            state,
            SettingsManager.Current.Update.LastCheckUtc,
            DateTimeOffset.UtcNow);
        CeremonyFooterHintText.Text = string.Empty;

        CeremonyPrimaryActionButton.IsEnabled = true;
        CeremonySecondaryActionButton.IsEnabled = true;
        var primaryAction = UpdatePresentationPolicy.ResolvePrimaryAction(state);
        if (primaryAction is UpdatePrimaryAction.Check or UpdatePrimaryAction.Download or
            UpdatePrimaryAction.InstallAndRestart or UpdatePrimaryAction.OpenInstallWizard)
        {
            CeremonyPrimaryActionIcon.Symbol = primaryAction == UpdatePrimaryAction.OpenInstallWizard
                ? SymbolRegular.Open24
                : primaryAction == UpdatePrimaryAction.Download
                    ? SymbolRegular.ArrowDownload16
                    : SymbolRegular.ArrowClockwise16;
            CeremonyPrimaryActionLabel.Text = UpdatePresentationPolicy.ResolvePrimaryActionText(state);
            CeremonyPrimaryActionButton.Visibility = Visibility.Visible;
            CeremonyPrimaryActionButton.IsDefault = true;
        }
        else
        {
            CeremonyPrimaryActionButton.Visibility = Visibility.Collapsed;
            CeremonyPrimaryActionButton.IsDefault = false;
        }

        CeremonyManualDownloadLabel.Text = ResolveText("Update.Card.Action.OpenDownloadPage", "前往下载页");
        CeremonyManualDownloadButton.Visibility = checking ? Visibility.Collapsed : Visibility.Visible;

        CeremonySecondaryActionLabel.Text = ResolveText("Common.Close", "关闭");
        CeremonySecondaryActionButton.Visibility = Visibility.Visible;

        EnsureContentSizedWindow();
        RepositionAfterSizeChange();

        SyncCapsuleBannerIfMinimized();
    }

    private void ReturnToInvitationStage()
    {
        StopRenderLoop();
        StopPreviewTimer();

        _stage = CardStage.Invitation;
        _liveInstallTriggered = false;

        CeremonyPrimaryActionButton.IsDefault = false;
        Turntable.SetProgress(_displayedProgress / 100, false, true, IsReducedMotion);
        PopulateInvitationContent(animateReturn: CanMove);
        SwitchPanel(invitation: true, CanMove);
        RevealChangelogRowsInstant();
        NotesScroll.ScrollToTop();
        EnsureContentSizedWindow();
        RepositionAfterSizeChange();

        SyncCapsuleBannerIfMinimized();
    }

    private void OnUpdateStateChanged(UpdateState state)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => HandleLiveStateChanged(_updateService?.CurrentState ?? state));
            return;
        }

        HandleLiveStateChanged(_updateService?.CurrentState ?? state);
    }

    private void HandleLiveStateChanged(UpdateState state)
    {
        if (_isClosing || _isPreviewMode)
            return;

        _currentState = state;

        if (_stage == CardStage.Invitation)
        {
            if (state.Phase is UpdatePhase.Skipped or UpdatePhase.UpToDate or UpdatePhase.Idle)
            {
                BeginExitAndClose();
                return;
            }

            if (state.IsReady && UpdateCardWindowPolicy.ShouldShowFailure(state))
            {
                EnterProgressStage(animateTransition: false);
                EnterFailedOrBlockedStage(state);
                return;
            }

            PopulateInvitationContent();
            RevealChangelogRowsInstant();

            if (state.Phase is UpdatePhase.Downloading or UpdatePhase.Verifying)
            {
                EnterProgressStage(animateTransition: IsVisible);
                ApplyLiveProgressState(state);
            }
            else
            {
                SyncCapsuleBannerIfMinimized();
            }

            return;
        }

        ApplyLiveProgressState(state);
    }

    private void ApplyLiveProgressState(UpdateState state)
    {
        ReadyFolderButton.Visibility = Visibility.Collapsed;
        if (_liveInstallTriggered && state.InstallMode == UpdateInstallMode.Launching) return;
        switch (state.Phase)
        {
            case UpdatePhase.Downloading:
                _stage = CardStage.ActiveProgress;
                _targetProgress = Math.Clamp(state.ProgressPercent, 0.0, 100.0);
                CeremonyPercentText.Visibility = state.IsChoosingSource ? Visibility.Collapsed : Visibility.Visible;
                Waveform.Visibility = Visibility.Visible;
                CeremonyPhaseText.Text = state.IsChoosingSource
                    ? ResolveText("Update.Status.ChoosingSource", "正在选择下载线路…")
                    : ResolveText("Update.Card.Phase.Downloading", "正在下载新版本");

                // F10: Separate transfer telemetry (detail) from download channel (footer) — never duplicate channel text.
                if (state.IsChoosingSource)
                {
                    _transferBytes = null;
                    _lastTransferTenth = -1;
                    CeremonyDetailText.Text = ResolveText("Update.Card.Detail.ChoosingSource", "选好后会自动开始下载");
                }
                else if (_transferBytes is null)
                {
                    _transferBytes = state.Manifest?.Packages.FirstOrDefault()?.Size;
                    CeremonyDetailText.Text = string.Empty;
                    UpdateProgressVisuals(_displayedProgress);
                }
                var channel = UpdatePresentationPolicy.ResolveChannelText(state.ActiveSource);
                CeremonyFooterHintText.Text = string.IsNullOrWhiteSpace(channel)
                    ? ResolveText("Update.Card.Detail.BackgroundHint", "最小化后，可在任务栏胶囊查看进度")
                    : channel;

                CeremonyPrimaryActionButton.Visibility = Visibility.Collapsed;
                CeremonyPrimaryActionButton.IsDefault = false;
                CeremonyManualDownloadButton.Visibility = Visibility.Collapsed;
                CeremonySecondaryActionLabel.Text = ResolveText("Update.Card.Action.CancelDownload", "取消下载");
                CeremonySecondaryActionButton.Visibility = Visibility.Visible;

                if (IsReducedMotion || _isMinimizedToCapsule)
                {
                    _displayedProgress = _targetProgress;
                    UpdateProgressVisuals(_displayedProgress);
                }
                else if (IsVisible)
                {
                    StartRenderLoop();
                }

                SyncCapsuleBannerIfMinimized();
                break;

            case UpdatePhase.Verifying:
                if (_liveInstallTriggered)
                    break;

                _stage = CardStage.ActiveProgress;
                _transferBytes = null;
                _targetProgress = state.ProgressPercent > 0
                    ? Math.Clamp(state.ProgressPercent, 0.0, 100.0)
                    : Math.Max(_displayedProgress, 95.0);
                CeremonyPercentText.Visibility = Visibility.Collapsed;
                Waveform.Visibility = Visibility.Visible;
                CeremonyPhaseText.Text = ResolveText("Update.Card.Phase.Verifying", "正在核对安装包");
                CeremonyDetailText.Text = ResolveText("Update.Card.Detail.VerifyingSignature", "正在检查文件是否完整，请稍候。");
                CeremonyFooterHintText.Text = ResolveText("Update.Card.Detail.BackgroundHint", "最小化后，可在任务栏胶囊查看进度");
                CeremonyPrimaryActionButton.Visibility = Visibility.Collapsed;
                CeremonyPrimaryActionButton.IsDefault = false;
                CeremonyManualDownloadButton.Visibility = Visibility.Collapsed;
                CeremonySecondaryActionLabel.Text = ResolveText("Update.Card.Action.CancelDownload", "取消下载");
                CeremonySecondaryActionButton.Visibility = Visibility.Visible;

                if (IsReducedMotion || _isMinimizedToCapsule)
                {
                    _displayedProgress = _targetProgress;
                    UpdateProgressVisuals(_displayedProgress);
                }
                else if (IsVisible)
                {
                    StartRenderLoop();
                }

                SyncCapsuleBannerIfMinimized();
                break;

            case UpdatePhase.Ready:
                if (UpdateCardWindowPolicy.ShouldShowFailure(state))
                    EnterFailedOrBlockedStage(state);
                else
                    EnterReadyStage();
                break;

            case UpdatePhase.Checking:
            case UpdatePhase.Failed:
                EnterFailedOrBlockedStage(state);
                break;

            case UpdatePhase.ManualOnly:
            case UpdatePhase.Available:
                ReturnToInvitationStage();
                break;

            case UpdatePhase.Skipped or UpdatePhase.UpToDate:
                BeginExitAndClose();
                break;
        }
    }

    private void MinimizeToCapsule()
    {
        if (_isPreviewMode) { BeginExitAndClose(); return; }
        if (_isClosing || _isMinimizedToCapsule)
            return;

        _isMinimizedToCapsule = true;
        StopRenderLoop();

        void CompleteMinimize()
        {
            if (_isClosing || !_isMinimizedToCapsule)
                return;

            Hide();
            CardRoot.Opacity = 1;
            CardRootScale.ScaleX = 1;
            CardRootScale.ScaleY = 1;
            CardRootTranslate.Y = 0;
            PublishCapsuleBanner(BuildCapsuleBannerState(active: true));
        }

        if (IsReducedMotion || !IsVisible)
        {
            CompleteMinimize();
            return;
        }

        var duration = TimeSpan.FromMilliseconds(180);
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        GlassControlMotion.Animate(CardRootScale, ScaleTransform.ScaleXProperty, 0.92, duration, animate: true, easing: ease);
        GlassControlMotion.Animate(CardRootScale, ScaleTransform.ScaleYProperty, 0.92, duration, animate: true, easing: ease);
        GlassControlMotion.Animate(CardRootTranslate, TranslateTransform.YProperty, 22, duration, animate: true, easing: ease);
        GlassControlMotion.Animate(CardRoot, OpacityProperty, 0, duration, animate: true, easing: ease, completed: CompleteMinimize);
    }

    private void RestoreFromCapsule()
    {
        if (_isClosing)
            return;

        _isMinimizedToCapsule = false;
        PublishCapsuleBanner(CapsuleUpdateBannerState.Inactive);

        ShowActivated = true;
        Opacity = 1;
        Show();
        EnsureContentSizedWindow();
        if (!_hasUserMovedWindow)
            PositionNearWorkAreaBottomRight();
        else
            ClampToCurrentWorkArea();
        UpdateCardClipGeometry();
        Activate();

        if (!IsReducedMotion)
            PlayCardEntranceAnimation();
        else
        {
            CardRoot.Opacity = 1;
            CardRootScale.ScaleX = 1;
            CardRootScale.ScaleY = 1;
            CardRootTranslate.Y = 0;
        }

        if (_stage == CardStage.ActiveProgress && !IsReducedMotion)
            StartRenderLoop();
    }

    private CapsuleUpdateBannerState BuildCapsuleBannerState(bool active)
    {
        if (!active || _isClosing)
            return CapsuleUpdateBannerState.Inactive;

        var targetDisplay = FormatDisplayOrFallback(_currentState.AvailableVersion, "V1.4.3");

        if (_isPreviewMode)
        {
            var previewPhase = _stage switch
            {
                CardStage.ActiveProgress => _previewVerifyApplied ? UpdatePhase.Verifying : UpdatePhase.Downloading,
                CardStage.PreviewFinale => UpdatePhase.Ready,
                _ => UpdatePhase.Available
            };
            double pct = _stage switch
            {
                CardStage.ActiveProgress => _targetProgress,
                CardStage.PreviewFinale => 100d,
                _ => 0d
            };
            return new CapsuleUpdateBannerState(
                IsActive: true,
                Phase: previewPhase,
                VersionText: targetDisplay,
                ProgressPercent: pct,
                IsPreview: true,
                IsInstallBlocked: false,
                FailureReason: null,
                ChannelText: null,
                TotalBytes: 72L * 1024 * 1024);
        }

        return new CapsuleUpdateBannerState(
            IsActive: true,
            Phase: _currentState.Phase,
            VersionText: targetDisplay,
            ProgressPercent: _currentState.ProgressPercent,
            IsPreview: false,
            IsInstallBlocked: _currentState.IsInstallBlocked,
            FailureReason: _currentState.FailureReason,
            ChannelText: UpdatePresentationPolicy.ResolveChannelText(_currentState.ActiveSource),
            TotalBytes: _currentState.Manifest?.Packages.FirstOrDefault()?.Size)
        {
            IsChoosingSource = _currentState.IsChoosingSource
        };
    }

    private void SyncCapsuleBannerIfMinimized()
    {
        if (!_isMinimizedToCapsule || _isClosing)
            return;

        PublishCapsuleBanner(BuildCapsuleBannerState(active: true));
    }

    private static void PublishCapsuleBanner(CapsuleUpdateBannerState state)
    {
        if (Equals(_currentCapsuleBanner, state))
            return;

        _currentCapsuleBanner = state;
        CapsuleBannerStateChanged?.Invoke(state);
    }

    internal static void SetScreenOff(bool off)
    {
        if (_activeInstance is not { } card) return;
        card._screenOff = off;
        card.SyncCardTimers();
    }

    private void OnCardStateChanged(object? sender, EventArgs e) => SyncCardTimers();

    private void OnTierChanged(object? sender, HardwarePerformanceTierChangedEventArgs e)
    {
        if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(() => { if (!_isClosing) ApplyMotionCapability(); });
    }

    private bool Paused => _screenOff || WindowState == WindowState.Minimized ||
        MemoryPruneCoordinator.Current?.CurrentLevel >= AFMediaBar.Classes.Abstractions.MemoryPruneLevel.DisplayOff;

    private void SyncCardTimers()
    {
        if (Paused || _isClosing)
        {
            _previewProgressTimer?.Stop();
            _previewClock.Stop();
            StopRenderLoop();
            return;
        }
        if (_previewProgressTimer != null)
        {
            _previewClock.Start();
            _previewProgressTimer.Start();
        }
        if (IsVisible) StartRenderLoop();
    }

    private void StartRenderLoop()
    {
        if (MemoryPruneCoordinator.Current?.CurrentLevel >= AFMediaBar.Classes.Abstractions.MemoryPruneLevel.DisplayOff ||
            Paused || _renderLoopSubscribed || _isClosing || _liveInstallTriggered || IsReducedMotion || _isMinimizedToCapsule || _stage != CardStage.ActiveProgress)
            return;

        _renderLoopSubscribed = true;
        _lastFrameTimestamp = 0;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopRenderLoop()
    {
        if (!_renderLoopSubscribed)
            return;

        _renderLoopSubscribed = false;
        _lastFrameTimestamp = 0;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (Paused || _isClosing || !IsVisible || IsReducedMotion || _isMinimizedToCapsule || _stage != CardStage.ActiveProgress)
        {
            StopRenderLoop();
            return;
        }

        var now = Stopwatch.GetTimestamp();
        int capHz = Math.Clamp(HardwarePerformanceTierPolicy.CurrentBudget.MaxAnimationFrameRateHz, 24, 30);
        double minFrameMs = (1000.0 / capHz) - 0.8;
        if (_lastFrameTimestamp != 0 && Stopwatch.GetElapsedTime(_lastFrameTimestamp, now).TotalMilliseconds < minFrameMs)
            return;

        var dt = _lastFrameTimestamp == 0
            ? 1.0 / capHz
            : Math.Clamp((now - _lastFrameTimestamp) / (double)Stopwatch.Frequency, 0.0, 0.08);
        _lastFrameTimestamp = now;
        if (dt <= 0)
            return;

        AdvanceProgressFrame(dt);
    }

    private void AdvanceProgressFrame(double dt)
    {
        var lerp = 1.0 - Math.Exp(-dt * 11.0);
        _displayedProgress += (_targetProgress - _displayedProgress) * lerp;
        if (Math.Abs(_targetProgress - _displayedProgress) < .01)
            _displayedProgress = _targetProgress;

        bool verifying = _previewVerifyApplied || _currentState.Phase == UpdatePhase.Verifying;
        Turntable.Advance(dt, verifying);
        UpdateProgressVisuals(_displayedProgress);
    }

    private void UpdateProgressVisuals(double percent)
    {
        var clamped = double.IsFinite(percent) ? Math.Clamp(percent, 0.0, 100.0) : 0;
        bool ready = _stage is CardStage.Ready or CardStage.PreviewFinale || _liveInstallTriggered;
        bool waiting = !ready && (_currentState.IsChoosingSource ||
            (!_isPreviewMode && _currentState.Phase is not (UpdatePhase.Downloading or UpdatePhase.Verifying)));
        Turntable.SetProgress(clamped / 100, waiting, ready, IsReducedMotion);
        Waveform.SetPosition(clamped / 100, waiting);

        // Keep the byte count and the stylus on the same eased frame, including large network jumps.
        int tenth = (int)Math.Round(clamped * 10);
        if (!ready && _transferBytes is > 0 && tenth != _lastTransferTenth)
        {
            _lastTransferTenth = tenth;
            CeremonyDetailText.Text = CapsuleUpdateVisualPolicy.FormatTransferTelemetry(clamped, _transferBytes);
        }

        var rounded = (int)Math.Round(clamped, MidpointRounding.AwayFromZero);
        if (rounded != _lastDisplayedPercent)
        {
            _lastDisplayedPercent = rounded;
            PercentDigits.Text = rounded.ToString(CultureInfo.InvariantCulture);
        }
    }

    private void ApplyMotionCapability()
    {
        var decorative = !IsReducedMotion;
        ApplyContrast(SystemParameters.HighContrast);
        AmbientShadow.Visibility = ContactShadow.Visibility = decorative ? Visibility.Visible : Visibility.Collapsed;
        if (!decorative)
        {
            bool finished = _stage is CardStage.Ready or CardStage.PreviewFinale || _liveInstallTriggered;
            SwitchPanel(_stage == CardStage.Invitation, false);
            ShowEditionMark(finished, false);
            Turntable.SetSleeve(!finished && _stage != CardStage.Invitation, finished || _currentState.IsReady, false);
        }
        if (!decorative && _stage != CardStage.ActiveProgress)
            Turntable.SetProgress(_displayedProgress / 100, false, true, true);
        AmbientShadow.Effect = decorative ? AmbientShadowBlur : null;
        ContactShadow.Effect = decorative ? ContactShadowBlur : null;

        if (!decorative)
        {
            StopRenderLoop();
            if (_stage == CardStage.ActiveProgress)
            {
                _displayedProgress = _targetProgress;
                UpdateProgressVisuals(_displayedProgress);
            }
        }
        else if (IsVisible && !_isClosing && !_isMinimizedToCapsule && _stage == CardStage.ActiveProgress)
        {
            StartRenderLoop();
        }
    }

    private void PerformSnoozeAndClose()
    {
        if (_isClosing || _currentState.IsInstallPaused)
            return;

        if (!_isPreviewMode && !string.IsNullOrWhiteSpace(_currentState.AvailableVersion))
        {
            var next = UpdateCardSnoozePolicy.Snooze(SettingsManager.Current.Update, _currentState, DateTimeOffset.UtcNow);
            SettingsManager.SetUpdateSettings(next);
        }

        BeginExitAndClose();
    }

    private void UpdateFolderButton(Button button)
    {
        button.Content = ResolveText("Update.Action.ChooseFolder", "更改安装位置");
        button.Visibility = !_isPreviewMode && !_liveInstallTriggered &&
            _updateService is { IsIsolated: false } && UpdatePresentationPolicy.CanInstallNow(_currentState)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ChooseInstallFolder_Click(object sender, RoutedEventArgs e) =>
        TriggerInstallAndExit(chooseDirectory: true);

    private void TriggerInstallAndExit(bool chooseDirectory = false)
    {
        if (_isClosing || _liveInstallTriggered || _isPreviewMode || _updateService is null || _currentState.IsInstallPaused)
            return;

        _liveInstallTriggered = true;
        ReadyFolderButton.Visibility = InvitationFolderButton.Visibility = Visibility.Collapsed;

        // Keep the window open in launching state while Setup is verified and started:
        // on success RestartRequested shuts down Melos; on UAC cancel or file lock, UpdateStateChanged surfaces the error cleanly.
        if (_stage == CardStage.Invitation)
            EnterProgressStage(animateTransition: true);

        StopRenderLoop();
        Waveform.Visibility = Visibility.Visible;
        _displayedProgress = _targetProgress = 100;
        CeremonyPercentText.Visibility = Visibility.Collapsed;
        UpdateProgressVisuals(100.0);
        ShowEditionMark(true, false);
        CeremonyPhaseText.Text = ResolveText("Update.Card.Phase.Convergence", "新版本已准备就绪");
        CeremonyDetailText.Text = chooseDirectory
            ? ResolveText("Update.Install.OpeningWizard", "正在打开安装向导，请选择安装位置。")
            : ResolveText("Update.Card.Detail.LaunchingInstaller", "正在启动安装程序，完成后将自动回到 Melos");
        CeremonyFooterHintText.Text = string.Empty;
        CeremonyPrimaryActionButton.IsEnabled = false;
        CeremonySecondaryActionButton.IsEnabled = false;
        CeremonyManualDownloadButton.Visibility = Visibility.Collapsed;
        EnsureContentSizedWindow();
        RepositionAfterSizeChange();

        if (!_updateService.TryRequestInstallAndExit(chooseDirectory))
        {
            _liveInstallTriggered = false;
            HandleLiveStateChanged(_updateService.CurrentState);
        }
    }

    private void BeginExitAndClose(Action? onCompleted = null)
    {
        if (_isClosing)
            return;

        _isClosing = true;
        _isMinimizedToCapsule = false;
        StopRenderLoop();
        StopPreviewTimer();
        PublishCapsuleBanner(CapsuleUpdateBannerState.Inactive);

        void Finish()
        {
            onCompleted?.Invoke();
            CloseSafely();
        }

        if (IsReducedMotion || !IsVisible)
        {
            Finish();
            return;
        }

        var duration = TimeSpan.FromMilliseconds(180);
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        GlassControlMotion.Animate(CardRootScale, ScaleTransform.ScaleXProperty, 0.96, duration, animate: true, easing: ease);
        GlassControlMotion.Animate(CardRootScale, ScaleTransform.ScaleYProperty, 0.96, duration, animate: true, easing: ease);
        GlassControlMotion.Animate(CardRootTranslate, TranslateTransform.YProperty, 10, duration, animate: true, easing: ease);
        GlassControlMotion.Animate(CardRoot, OpacityProperty, 0, duration, animate: true, easing: ease, completed: Finish);
    }

    private void CloseImmediately()
    {
        if (_isClosing)
            return;

        _isClosing = true;
        _isMinimizedToCapsule = false;
        StopRenderLoop();
        StopPreviewTimer();
        PublishCapsuleBanner(CapsuleUpdateBannerState.Inactive);
        CloseSafely();
    }

    private void CloseSafely()
    {
        try
        {
            Close();
        }
        catch (InvalidOperationException)
        {
            // Window may already be closing or closed.
        }
    }

    private void StopPreviewTimer()
    {
        if (_previewProgressTimer is null)
            return;

        _previewProgressTimer.Stop();
        _previewProgressTimer = null;
    }

    private void UpdateNowButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosing || _stage != CardStage.Invitation)
            return;

        var behavior = _isPreviewMode
            ? UpdateInvitationPrimaryBehavior.StartDownload
            : UpdateCardWindowPolicy.ResolveInvitationPrimaryBehavior(_currentState);

        if (behavior == UpdateInvitationPrimaryBehavior.InstallNow)
        {
            TriggerInstallAndExit();
            return;
        }

        if (behavior == UpdateInvitationPrimaryBehavior.OpenDownloadPage)
        {
            if (_updateService is not null)
                _updateService.OpenManualDownloadPage(useAccelerator: false);
            else
                AFMediaBar.Classes.Utils.ExternalLinkLauncher.TryOpen(_currentState.Manifest?.ReleasePageUrl ?? "https://yourkaikai.github.io/Melos/#download");
            return;
        }

        EnterProgressStage(animateTransition: true);

        if (!_isPreviewMode && _updateService is not null &&
            _currentState.Phase is UpdatePhase.Available or UpdatePhase.Failed &&
            _currentState.Manifest?.HasInstallablePackage == true)
        {
            _updateService.StartDownload();
        }
    }

    private void SnoozeButton_Click(object sender, RoutedEventArgs e) => PerformSnoozeAndClose();

    private void SkipVersionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosing)
            return;

        if (!_isPreviewMode)
            _updateService?.SkipCurrentVersion();

        BeginExitAndClose();
    }

    private void ViewFullChangelogButton_Click(object sender, RoutedEventArgs e)
    {
        var url = _currentState.Manifest?.ReleaseNotesUrl ?? _currentState.Manifest?.ReleasePageUrl;
        if (!string.IsNullOrWhiteSpace(url))
            AFMediaBar.Classes.Utils.ExternalLinkLauncher.TryOpen(url);
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => MinimizeToCapsule();

    private void CloseButton_Click(object sender, RoutedEventArgs e) => HandleWindowDismiss(isEscape: false);

    private void CeremonyCloseButton_Click(object sender, RoutedEventArgs e) => HandleWindowDismiss(isEscape: false);

    private void HandleWindowDismiss(bool isEscape)
    {
        if (_isClosing)
            return;

        var action = isEscape
            ? UpdateCardWindowPolicy.ResolveEscapeKeyAction(_currentState.Phase, _currentState.IsMandatory, _isPreviewMode, IsPreviewProgressRunning)
            : UpdateCardWindowPolicy.ResolveCloseButtonAction(_currentState.Phase, _isPreviewMode, IsPreviewProgressRunning);

        switch (action)
        {
            case UpdateWindowDismissAction.MinimizeToCapsule:
                MinimizeToCapsule();
                break;
            case UpdateWindowDismissAction.SnoozeAndClose:
                PerformSnoozeAndClose();
                break;
            default:
                BeginExitAndClose();
                break;
        }
    }

    private void CeremonySecondaryActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosing)
            return;

        if (_stage == CardStage.ActiveProgress)
        {
            if (_isPreviewMode)
            {
                ReturnToInvitationStage();
                return;
            }

            _updateService?.CancelDownload();
            // Wait for the matching Available event before exposing a new download.
            return;
        }

        BeginExitAndClose();
    }

    private void CeremonyPrimaryActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosing)
            return;

        if (_isPreviewMode && _stage == CardStage.PreviewFinale)
        {
            EnterProgressStage(animateTransition: true);
            return;
        }

        if (!_isPreviewMode && _stage == CardStage.Ready)
        {
            TriggerInstallAndExit();
            return;
        }

        if (!_isPreviewMode && _stage == CardStage.FailedOrBlocked && _updateService is not null)
        {
            var action = UpdatePresentationPolicy.ResolvePrimaryAction(_currentState);
            if (action == UpdatePrimaryAction.Check)
            {
                _ = _updateService.CheckAsync(manual: true);
            }
            else if (action == UpdatePrimaryAction.Download)
            {
                EnterProgressStage(animateTransition: true);
                _updateService.StartDownload();
            }
            else if (action is UpdatePrimaryAction.InstallAndRestart or UpdatePrimaryAction.OpenInstallWizard)
            {
                TriggerInstallAndExit();
            }
        }
    }

    private void CeremonyManualDownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_updateService is not null)
        {
            _updateService.OpenManualDownloadPage(useAccelerator: false);
            return;
        }

        var url = _currentState.Manifest?.ReleasePageUrl ?? "https://yourkaikai.github.io/Melos/#download";
        AFMediaBar.Classes.Utils.ExternalLinkLauncher.TryOpen(url);
    }

    private void CardVessel_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isClosing || e.ButtonState != MouseButtonState.Pressed)
            return;

        if (IsInsideInteractiveControl(e.OriginalSource as DependencyObject))
            return;

        var previous = _hasUserMovedWindow;
        var start = new Point(Left, Top);
        _isDragging = _hasUserMovedWindow = true;
        try { DragMove(); }
        catch (InvalidOperationException) { }
        finally
        {
            _isDragging = false;
            _hasUserMovedWindow = previous || Math.Abs(Left - start.X) > 1 || Math.Abs(Top - start.Y) > 1;
            if (IsVisible && !_isClosing) ClampToCurrentWorkArea();
        }
    }

    private void CardClipGrid_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateCardClipGeometry();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _isClosing)
            return;

        e.Handled = true;
        HandleWindowDismiss(isEscape: true);
    }

    private void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast))
            Dispatcher.BeginInvoke(ApplyMotionCapability);
        if (e.PropertyName == nameof(SystemParameters.WorkArea))
            Dispatcher.BeginInvoke(RepositionAfterSizeChange);
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing)
                return;

            if (_isPreviewMode)
                _currentState = CreatePreviewState(_previewCurrentVersion);

            PopulateInvitationContent();
            RevealChangelogRowsInstant();

            if (_stage == CardStage.Ready)
                EnterReadyStage();
            else if (_stage == CardStage.PreviewFinale)
                EnterPreviewFinaleStage();
            else if (_stage == CardStage.FailedOrBlocked)
                EnterFailedOrBlockedStage(_currentState);
            else if (_isPreviewMode && _stage == CardStage.ActiveProgress)
            {
                CeremonySecondaryActionLabel.Text = ResolveText("Update.Card.Action.StopPreview", "结束演示");
                CeremonyFooterHintText.Text = ResolveText("Update.Card.Detail.BackgroundHint", "最小化后，可在任务栏胶囊查看进度");
                CeremonyPhaseText.Text = _previewVerifyApplied
                    ? ResolveText("Update.Card.Phase.Verifying", "正在核对安装包")
                    : ResolveText("Update.Card.Phase.Downloading", "正在下载新版本");
                if (_previewVerifyApplied)
                    CeremonyDetailText.Text = ResolveText("Update.Card.Detail.VerifyingSignature", "正在检查文件是否完整，请稍候。");
                else
                {
                    _lastTransferTenth = -1;
                    UpdateProgressVisuals(_displayedProgress);
                }
            }
            else if (_stage == CardStage.ActiveProgress)
                ApplyLiveProgressState(_currentState);

            SyncCapsuleBannerIfMinimized();
        });
    }

    /// <summary>清理渲染循环、计时器、胶囊更新覆盖状态与事件订阅。 / Cleans up render loops, timers, capsule banner state, and event subscriptions on close.</summary>
    protected override void OnClosed(EventArgs e)
    {
        _isClosing = true;
        _isMinimizedToCapsule = false;
        StopRenderLoop();
        StopPreviewTimer();

        StateChanged -= OnCardStateChanged;
        HardwarePerformanceTierPolicy.TierChanged -= OnTierChanged;
        SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
        _displaySource?.RemoveHook(ObserveDisplayChange);
        _displaySource = null;
        Translations.LanguageChanged -= OnLanguageChanged;
        if (_updateService is not null)
            _updateService.UpdateStateChanged -= OnUpdateStateChanged;

        if (ReferenceEquals(_activeInstance, this))
        {
            _activeInstance = null;
            PublishCapsuleBanner(CapsuleUpdateBannerState.Inactive);
        }

        base.OnClosed(e);
    }

    private static bool IsInsideInteractiveControl(DependencyObject? source)
    {
        for (var current = source; current is not null; current = WindowHelper.GetInputParent(current))
        {
            if (current is ButtonBase or ScrollBar)
                return true;
        }

        return false;
    }

    private static UpdateState CreatePreviewState(string currentDisplay)
    {
        var targetDisplay = ResolvePreviewTargetVersion(currentDisplay);
        var manifest = new UpdateManifest(
            Version: targetDisplay,
            ReleaseDate: DateOnly.FromDateTime(DateTime.Today),
            Title: ResolveText("Update.PreviewCard.Title", "更新窗口预览"),
            Changelog:
            [
                ResolveText("Update.Card.Demo.Highlight1", "唱针跟着下载进度向内移动"),
                ResolveText("Update.Card.Demo.Highlight2", "波形上的细线标记下载进度"),
                ResolveText("Update.Card.Demo.Highlight3", "最小化后，下载会在后台继续"),
                ResolveText("Update.Card.Demo.Highlight4", "点一下任务栏胶囊就能回来")
            ],
            ReleaseNotesUrl: null,
            ReleasePageUrl: "https://github.com/Yourkaikai/Melos/releases/latest",
            MinimumSupportedVersion: null,
            Mandatory: false,
            Packages: [new UpdatePackageAsset("https://example.com/Melos-preview.exe", 72L * 1024 * 1024, new string('0', 64))],
            Accelerators: null,
            PortableDownloadUrl: null);

        return new UpdateState(
            Phase: UpdatePhase.Available,
            CurrentVersion: currentDisplay,
            Manifest: manifest,
            ProgressPercent: 0,
            FailureReason: null,
            ActiveSource: null,
            IsMandatory: false,
            IsSkipped: false,
            InstallBlockedReason: null);
    }

    private static string ResolvePreviewCurrentVersion(string? raw)
    {
        var formatted = UpdateVersionPolicy.FormatDisplay(raw);
        if (!string.IsNullOrWhiteSpace(formatted))
            return formatted;

        var trimmed = raw?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? "V1.4.2" : trimmed;
    }

    private static string ResolvePreviewTargetVersion(string currentDisplay)
    {
        if (UpdateVersionPolicy.TryParse(currentDisplay, out var parsed))
            return FormattableString.Invariant($"V{parsed.Major}.{parsed.Minor}.{parsed.Build + 1}");

        return "V1.4.3";
    }

    private static string FormatDisplayOrFallback(string? version, string fallback)
    {
        var formatted = UpdateVersionPolicy.FormatDisplay(version);
        if (!string.IsNullOrWhiteSpace(formatted))
            return formatted;

        var trimmed = version?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? fallback : trimmed;
    }

    private static string ResolveText(string key, string fallback)
    {
        var value = Translations.Get(key);
        return string.Equals(value, key, StringComparison.Ordinal) ? fallback : value;
    }

    private static string ResolveFormat(string key, string fallbackFormat, params object?[] args)
    {
        var template = ResolveText(key, fallbackFormat);
        return string.Format(CultureInfo.CurrentCulture, template, args);
    }

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>供离线 192-DPI 视觉 QA 切换到指定阶段。 / Switches stage deterministically for headless 192-DPI visual QA.</summary>
    internal void SetPreviewStageForVisualQa(string stage, double progressPercent = 79)
    {
        if (string.Equals(stage, "downloading", StringComparison.OrdinalIgnoreCase))
        {
            EnterProgressStage(animateTransition: false);
            StopPreviewTimer();
            StopRenderLoop();
            _displayedProgress = progressPercent;
            _targetProgress = progressPercent;
            CeremonyPhaseText.Text = ResolveText("Update.Card.Phase.Downloading", "正在下载新版本");

            UpdateProgressVisuals(progressPercent);
        }
        else if (string.Equals(stage, "ready", StringComparison.OrdinalIgnoreCase))
        {
            EnterProgressStage(animateTransition: false);
            StopPreviewTimer();
            EnterReadyStage();
        }
        else if (string.Equals(stage, "failed", StringComparison.OrdinalIgnoreCase))
        {
            EnterProgressStage(animateTransition: false);
            StopPreviewTimer();
            EnterFailedOrBlockedStage(_currentState with
            {
                Phase = UpdatePhase.Failed,
                FailureReason = Translations.Get("Update.Reason.DownloadTimeout")
            });
        }
    }
}
