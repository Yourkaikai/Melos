using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Resources;

namespace AFMediaBar.Components;

/// <summary>
/// 融合进任务栏与灵动岛音乐胶囊的软件更新进度动画覆盖层。
/// 与宿主胶囊共享同心胶囊几何，零额外句柄与零区域裁剪变更；下载/核对期间呈现与更新卡片同色的光带，
/// 静止状态（可用/已就绪/失败）及宿主挂起/减弱动效下严格归零至 0 Hz 零空转。
/// Concentric update-progress animation overlay embedded inside the taskbar and Dynamic Island media capsule.
/// Shares host capsule geometry with zero extra HWNDs or SetWindowRgn churn, renders a record-inspired progress rail
/// during active downloads/verification, and settles strictly to 0 Hz when static or suspended.
/// </summary>
public sealed class CapsuleUpdateOverlay : FrameworkElement
{
    internal double HostCornerRadius { get; set; } = double.PositiveInfinity;
    private const double EnterDurationSeconds = 0.22;
    private const double ExitDurationSeconds = 0.18;
    private const double ReadyPulseDurationSeconds = 0.72;
    private const double HoverTransitionSpeed = 12.0;
    private const double ProgressEaseSpeed = 10.5;
    private const double ShellInset = 0.5;

    private static readonly SolidColorBrush BaseMatteFill = CreateFrozenBrush(0xEE, 0x13, 0x15, 0x19);
    private static readonly SolidColorBrush HoverLiftFill = CreateFrozenBrush(0x16, 0xFF, 0xFF, 0xFF);
    private static readonly SolidColorBrush PrimaryInkBrush = CreateFrozenBrush(0xF6, 0xF4, 0xEF);
    private static readonly SolidColorBrush ReadyInkBrush = CreateFrozenBrush(0xFA, 0xF5, 0xEA);
    private static readonly SolidColorBrush SecondaryInkBrush = CreateFrozenBrush(0xB6, 0xB8, 0xC0);
    private static readonly SolidColorBrush RailTrackBrush = CreateFrozenBrush(0x1E, 0xFF, 0xFF, 0xFF);
    private static readonly SolidColorBrush AvailableDotBrush = CreateFrozenBrush(0xF2, 0xE2, 0xC4);
    private static readonly SolidColorBrush ReadyAccentBrush = CreateFrozenBrush(0xF4, 0xED, 0xD6);
    private static readonly SolidColorBrush FailedAmberBrush = CreateFrozenBrush(0xF2, 0xA6, 0x5A);

    private static readonly LinearGradientBrush BorderBrushNormal = CreateFrozenLinearBrush(
        new Point(0, 0), new Point(0, 1),
        (Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF), 0.0),
        (Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF), 0.55),
        (Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF), 1.0));

    private static readonly LinearGradientBrush BorderBrushHover = CreateFrozenLinearBrush(
        new Point(0, 0), new Point(0, 1),
        (Color.FromArgb(0x4C, 0xF7, 0xDA, 0xBD), 0.0),
        (Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF), 0.55),
        (Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF), 1.0));

    private static readonly LinearGradientBrush ReadyCavityFill = CreateFrozenLinearBrush(
        new Point(0, 0.5), new Point(1, 0.5),
        (Color.FromArgb(0x12, 0xF2, 0xCB, 0x9A), 0.0),
        (Color.FromArgb(0x0A, 0xFC, 0xE9, 0xDB), 1.0));

    private static readonly Pen BorderPenNormal = CreateFrozenPen(BorderBrushNormal, 1.0);
    private static readonly Pen BorderPenHover = CreateFrozenPen(BorderBrushHover, 1.0);
    private static readonly Pen RingTrackPen = CreateFrozenPen(CreateFrozenBrush(0x28, 0xFF, 0xFF, 0xFF), 1.5);
    private static readonly Brush TransferInk = CreateFrozenBrush(0xFF, 0x79, 0x51);
    private static readonly Pen RingArcPen = CreateFrozenPen(TransferInk, 1.65, PenLineCap.Round);
    private static readonly Pen CheckGlyphPen = CreateFrozenPen(ReadyAccentBrush, 1.65, PenLineCap.Round);
    private static readonly Pen ChevronPen = CreateFrozenPen(SecondaryInkBrush, 1.35, PenLineCap.Round);
    private static readonly Pen ChevronHoverPen = CreateFrozenPen(PrimaryInkBrush, 1.45, PenLineCap.Round);

    private CapsuleUpdateBannerState _state = CapsuleUpdateBannerState.Inactive;
    private FontFamily _typefaceFamily = new("Inter, Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
    private Typeface? _mediumTypeface;
    private Typeface? _semiBoldTypeface;
    private bool _reducedMotion;
    private bool _hostSuspended;
    private bool _isHovered;
    private bool _renderingSubscribed;
    private long _lastFrameTicks;
    private double _reveal;
    private double _targetReveal;
    private double _hoverFactor;
    private double _displayedProgress;
    private double _targetProgress;
    private double _spinnerAngle;
    private double _readyPulseElapsed = ReadyPulseDurationSeconds;
    private bool _readyPulseActive;
    private double _lastNotifiedReveal = -1;

    /// <summary>显现进度变化回调（0 = 完全收起，1 = 胶囊完整切入更新状态），供宿主平滑藏起原媒体内容。 / Raised when reveal progress changes (0..1) so the host smoothly tucks away resting media content.</summary>
    public event Action<double>? RevealChanged;

    /// <summary>更新覆盖层当前是否处于可见或退场动画中。 / Whether the update overlay is currently active or animating out.</summary>
    public bool IsUpdateActive => _state.IsActive || _reveal > 0.001;

    /// <summary>当前显现进度（0..1）。 / Current reveal progress (0..1).</summary>
    public double Reveal => _reveal;

    /// <summary>当前平滑后的视觉进度（0..1）。 / Current smoothed visual progress fraction (0..1).</summary>
    public double DisplayedProgress => _displayedProgress;

    /// <summary>渲染循环当前是否需要继续步进（false 代表严格 0 Hz 静止）。 / Whether continuous animation frames are currently required (false = strict 0 Hz).</summary>
    public bool IsAnimating => NeedsFrameTick();

    static CapsuleUpdateOverlay()
    {
        IsHitTestVisibleProperty.OverrideMetadata(typeof(CapsuleUpdateOverlay), new FrameworkPropertyMetadata(false));
        FocusableProperty.OverrideMetadata(typeof(CapsuleUpdateOverlay), new FrameworkPropertyMetadata(false));
    }

    /// <summary>创建任务栏胶囊更新覆盖层。 / Initializes the concentric capsule update overlay.</summary>
    public CapsuleUpdateOverlay()
    {
        Visibility = Visibility.Collapsed;
        Unloaded += (_, _) => StopRendering();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
                StopRendering();
            else if (NeedsFrameTick())
                EnsureRendering();
        };
    }

    /// <summary>同步宿主媒体栏的字体家族以保持文字排印一致。 / Synchronizes the host capsule font family for typographic consistency.</summary>
    public void SetFontFamily(FontFamily? fontFamily)
    {
        if (fontFamily is null || Equals(_typefaceFamily, fontFamily))
            return;

        _typefaceFamily = fontFamily;
        _mediumTypeface = null;
        _semiBoldTypeface = null;
        if (IsUpdateActive)
            InvalidateVisual();
    }

    /// <summary>更新悬停态以微抬表面亮度并点亮展开提示。 / Updates pointer hover state for crisp subtle hover elevation.</summary>
    public void SetHovered(bool hovered)
    {
        if (_isHovered == hovered)
            return;

        _isHovered = hovered;
        if (_reducedMotion || _hostSuspended)
        {
            _hoverFactor = hovered ? 1.0 : 0.0;
            InvalidateVisual();
            return;
        }

        if (IsUpdateActive)
            EnsureRendering();
    }

    /// <summary>应用最新更新胶囊状态与宿主动效门控。 / Applies the latest capsule update snapshot along with reduced-motion and host-suspension gates.</summary>
    public void ApplyState(CapsuleUpdateBannerState state, bool reducedMotion, bool hostSuspended)
    {
        var previous = _state;
        _state = state ?? CapsuleUpdateBannerState.Inactive;
        _reducedMotion = reducedMotion;
        _hostSuspended = hostSuspended;

        if (!_state.IsActive)
        {
            Dismiss(immediate: reducedMotion || hostSuspended);
            return;
        }

        _targetReveal = 1.0;
        _targetProgress = CapsuleUpdateVisualPolicy.ResolveProgressFraction(_state);

        bool transitionedToReady =
            _state.Phase == UpdatePhase.Ready &&
            !_state.IsInstallBlocked &&
            string.IsNullOrWhiteSpace(_state.FailureReason) &&
            (!previous.IsActive || previous.Phase != UpdatePhase.Ready);

        if (transitionedToReady && !reducedMotion && !hostSuspended)
        {
            _readyPulseActive = true;
            _readyPulseElapsed = 0.0;
        }
        else if (_state.Phase != UpdatePhase.Ready)
        {
            _readyPulseActive = false;
            _readyPulseElapsed = ReadyPulseDurationSeconds;
        }

        if (reducedMotion || hostSuspended)
        {
            _reveal = 1.0;
            _displayedProgress = _targetProgress;
            _hoverFactor = _isHovered ? 1.0 : 0.0;
            _readyPulseActive = false;
            _readyPulseElapsed = ReadyPulseDurationSeconds;
            StopRendering();
        }
        else if (!previous.IsActive && _reveal <= 0.001)
        {
            _displayedProgress = _targetProgress;
        }

        Visibility = Visibility.Visible;
        NotifyRevealIfChanged();
        InvalidateVisual();

        if (NeedsFrameTick())
            EnsureRendering();
        else
            StopRendering();
    }

    /// <summary>优雅淡出或立即收起更新胶囊覆盖层。 / Smoothly fades out or immediately clears the update overlay.</summary>
    public void Dismiss(bool immediate = false)
    {
        _state = CapsuleUpdateBannerState.Inactive;
        _targetReveal = 0.0;
        _readyPulseActive = false;
        _readyPulseElapsed = ReadyPulseDurationSeconds;

        if (immediate || _reducedMotion || _hostSuspended || _reveal <= 0.001)
        {
            _reveal = 0.0;
            _hoverFactor = 0.0;
            _displayedProgress = 0.0;
            _targetProgress = 0.0;
            StopRendering();
            Visibility = Visibility.Collapsed;
            NotifyRevealIfChanged();
            InvalidateVisual();
            return;
        }

        EnsureRendering();
    }

    /// <summary>供单测与离线 192-DPI 视觉 QA 确定性推进动画时间。 / Deterministically advances animation time for tests and headless 192-DPI QA.</summary>
    internal void StepForPreview(double elapsedSeconds)
    {
        StopRendering();
        double remaining = Math.Max(0.0, elapsedSeconds);
        const double step = 1.0 / 60.0;
        while (remaining > 1e-6)
        {
            double dt = Math.Min(step, remaining);
            AdvanceFrame(dt);
            remaining -= dt;
        }

        if (IsUpdateActive)
            Visibility = Visibility.Visible;
        else
            Visibility = Visibility.Collapsed;

        NotifyRevealIfChanged();
        InvalidateVisual();
    }

    private bool NeedsFrameTick()
    {
        if (_reducedMotion || _hostSuspended)
            return false;

        if (Math.Abs(_reveal - _targetReveal) > 0.002)
            return true;

        if (!_state.IsActive)
            return false;

        if (Math.Abs(_displayedProgress - _targetProgress) > 0.002)
            return true;

        double targetHover = _isHovered ? 1.0 : 0.0;
        if (Math.Abs(_hoverFactor - targetHover) > 0.008)
            return true;

        if (_readyPulseActive && _readyPulseElapsed < ReadyPulseDurationSeconds)
            return true;

        return CapsuleUpdateVisualPolicy.ShouldAnimateSheen(_state, _reducedMotion, _hostSuspended);
    }

    private void EnsureRendering()
    {
        if (_renderingSubscribed || !IsVisible || !NeedsFrameTick())
            return;

        _renderingSubscribed = true;
        _lastFrameTicks = 0;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopRendering()
    {
        if (!_renderingSubscribed)
            return;

        _renderingSubscribed = false;
        _lastFrameTicks = 0;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (!IsVisible || !NeedsFrameTick())
        {
            StopRendering();
            return;
        }

        long now = Stopwatch.GetTimestamp();
        int capHz = Math.Clamp(HardwarePerformanceTierPolicy.CurrentBudget.MaxAnimationFrameRateHz, 20, 30);
        double minFrameMs = (1000.0 / capHz) - 0.8;
        if (_lastFrameTicks != 0 && Stopwatch.GetElapsedTime(_lastFrameTicks, now).TotalMilliseconds < minFrameMs)
            return;

        double dt = _lastFrameTicks == 0
            ? 1.0 / capHz
            : Math.Clamp((now - _lastFrameTicks) / (double)Stopwatch.Frequency, 0.0, 0.08);
        _lastFrameTicks = now;

        AdvanceFrame(dt);

        if (!_state.IsActive && !NeedsFrameTick())
        {
            _reveal = 0.0;
            _hoverFactor = 0.0;
            NotifyRevealIfChanged();
            InvalidateVisual();
            Visibility = Visibility.Collapsed;
            StopRendering();
            return;
        }

        NotifyRevealIfChanged();
        InvalidateVisual();

        if (!IsUpdateActive)
        {
            Visibility = Visibility.Collapsed;
            StopRendering();
        }
        else if (!NeedsFrameTick())
        {
            StopRendering();
        }
    }

    private void AdvanceFrame(double dt)
    {
        if (_reducedMotion || _hostSuspended)
        {
            _reveal = _targetReveal;
            _displayedProgress = _targetProgress;
            _hoverFactor = _isHovered ? 1.0 : 0.0;
            _readyPulseActive = false;
            _readyPulseElapsed = ReadyPulseDurationSeconds;
            return;
        }

        if (_targetReveal > _reveal)
            _reveal = Math.Min(1.0, _reveal + dt / EnterDurationSeconds);
        else if (_targetReveal < _reveal)
            _reveal = Math.Max(0.0, _reveal - dt / ExitDurationSeconds);

        if (Math.Abs(_reveal - _targetReveal) <= 0.002)
            _reveal = _targetReveal;

        double progressAlpha = 1.0 - Math.Exp(-dt * ProgressEaseSpeed);
        _displayedProgress += (_targetProgress - _displayedProgress) * progressAlpha;
        if (Math.Abs(_displayedProgress - _targetProgress) < 0.0015)
            _displayedProgress = _targetProgress;

        double targetHover = _isHovered ? 1.0 : 0.0;
        double hoverAlpha = 1.0 - Math.Exp(-dt * HoverTransitionSpeed);
        _hoverFactor += (targetHover - _hoverFactor) * hoverAlpha;
        if (Math.Abs(_hoverFactor - targetHover) < 0.005)
            _hoverFactor = targetHover;

        if (CapsuleUpdateVisualPolicy.ShouldAnimateSheen(_state, _reducedMotion, _hostSuspended))
        {
            _spinnerAngle = (_spinnerAngle + dt * (_state.Phase == UpdatePhase.Verifying ? 230.0 : 150.0)) % 360.0;
        }

        if (_readyPulseActive)
        {
            _readyPulseElapsed += dt;
            if (_readyPulseElapsed >= ReadyPulseDurationSeconds)
            {
                _readyPulseElapsed = ReadyPulseDurationSeconds;
                _readyPulseActive = false;
            }
        }
    }

    private void NotifyRevealIfChanged()
    {
        if (Math.Abs(_reveal - _lastNotifiedReveal) <= 0.0005)
            return;

        _lastNotifiedReveal = _reveal;
        RevealChanged?.Invoke(_reveal);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (_reveal <= 0.001 || ActualWidth < 8 || ActualHeight < 8)
            return;

        var rect = new Rect(ShellInset, ShellInset, Math.Max(1, ActualWidth - ShellInset * 2), Math.Max(1, ActualHeight - ShellInset * 2));
        double radius = Math.Min(HostCornerRadius, Math.Min(rect.Width, rect.Height) * 0.5);
        var layoutMode = CapsuleUpdateVisualPolicy.ResolveLayoutMode(rect.Width, rect.Height);
        bool isVertical = layoutMode == CapsuleUpdateLayoutMode.Vertical;
        double alpha = EaseOutCubic(_reveal);

        dc.PushOpacity(alpha);
        var clipGeo = new RectangleGeometry(rect, radius, radius);
        clipGeo.Freeze();
        dc.PushClip(clipGeo);

        // 1. Matte dark capsule backing aligned with the redesigned dark update card.
        dc.DrawRoundedRectangle(SystemParameters.HighContrast ? SystemColors.WindowBrush : BaseMatteFill, null, rect, radius, radius);

        if (!SystemParameters.HighContrast && _hoverFactor > 0.01)
        {
            dc.PushOpacity(_hoverFactor);
            dc.DrawRoundedRectangle(HoverLiftFill, null, rect, radius, radius);
            dc.Pop();
        }

        double progress = Math.Clamp(_displayedProgress, 0.0, 1.0);
        bool isActiveTransfer = _state.Phase is UpdatePhase.Downloading or UpdatePhase.Verifying;
        bool isReadyClean = _state.Phase == UpdatePhase.Ready && !_state.IsInstallBlocked && string.IsNullOrWhiteSpace(_state.FailureReason);

        if (isReadyClean && !SystemParameters.HighContrast)
        {
            dc.DrawRoundedRectangle(ReadyCavityFill, null, rect, radius, radius);
            if (_readyPulseActive)
            {
                double u = Math.Clamp(_readyPulseElapsed / ReadyPulseDurationSeconds, 0.0, 1.0);
                double pulseAlpha = Math.Sin(u * Math.PI) * 0.12;
                if (pulseAlpha > 0.005)
                {
                    var pulseBrush = new SolidColorBrush(Color.FromArgb((byte)(pulseAlpha * 255), 0xF8, 0xE8, 0xCF));
                    pulseBrush.Freeze();
                    dc.DrawRoundedRectangle(pulseBrush, null, rect, radius, radius);
                }
            }
        }

        // 3. Precision 2px optical bottom/side progress rail inside the flat capsule chord (skipped on IconOnly where ring carries progress).
        if ((isActiveTransfer || isReadyClean) && layoutMode != CapsuleUpdateLayoutMode.IconOnly)
        {
            DrawProgressRail(dc, rect, radius, isReadyClean ? 1.0 : progress, isVertical, isReadyClean);
        }

        // 4. Foreground glyph, adaptive text, and trailing percentage / expand cue.
        switch (layoutMode)
        {
            case CapsuleUpdateLayoutMode.Vertical:
                DrawVerticalContent(dc, rect, progress, isReadyClean);
                break;
            case CapsuleUpdateLayoutMode.IconOnly:
                DrawStateGlyph(dc, new Point(rect.Left + rect.Width * 0.5, rect.Top + rect.Height * 0.5), progress, isReadyClean);
                break;
            case CapsuleUpdateLayoutMode.CompactNoLabel:
                DrawHorizontalContent(dc, rect, radius, progress, isReadyClean, allowCenterLabel: false);
                break;
            default:
                DrawHorizontalContent(dc, rect, radius, progress, isReadyClean, allowCenterLabel: true);
                break;
        }

        dc.Pop(); // clip

        // 5. Uniform 1px matte hairline rim.
        dc.DrawRoundedRectangle(null, SystemParameters.HighContrast ? ContrastPen : _hoverFactor > 0.35 ? BorderPenHover : BorderPenNormal, rect, radius, radius);
        dc.Pop(); // alpha
    }

    private void DrawProgressRail(DrawingContext dc, Rect rect, double radius, double progress, bool vertical, bool ready)
    {
        // Rotate the same light field to run from bottom to top on vertical taskbars.
        double length = vertical ? rect.Height : rect.Width;
        double inset = Math.Min(radius + 2, length * (vertical ? .22 : .16));
        double width = length - 2 * inset;
        if (vertical)
        {
            var turn = new MatrixTransform(0, -1, 1, 0, rect.Left, rect.Bottom);
            turn.Freeze();
            dc.PushTransform(turn);
        }

        double left = vertical ? inset : rect.Left + inset;
        double y = vertical ? rect.Width - 3 : rect.Bottom - 2.5;
        double fill = width * progress;
        dc.DrawRoundedRectangle(SystemParameters.HighContrast ? SystemColors.HighlightBrush : RailTrackBrush, null, new Rect(left, y - 1, width, 2), 1, 1);
        if (fill > .5)
        {
            Brush ink = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : ready ? ReadyAccentBrush : TransferInk;
            dc.DrawRoundedRectangle(ink, null, new Rect(left, y - 1, fill, 2), 1, 1);
            if (!ready)
                dc.DrawEllipse((SystemParameters.HighContrast ? SystemColors.WindowTextBrush : PrimaryInkBrush), null, new Point(left + fill, y), 1.7, 1.7);
        }
        if (vertical)
            dc.Pop();
    }

    private void DrawHorizontalContent(DrawingContext dc, Rect rect, double radius, double progress, bool isReadyClean, bool allowCenterLabel)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double padLeft = Math.Max(10.0, radius * 0.54);
        double padRight = Math.Max(11.0, radius * 0.56);
        double centerY = rect.Top + rect.Height * 0.5 - 0.5;

        // Left status indicator (15x15 visual space).
        double iconCenterX = rect.Left + padLeft + 7.5;
        DrawStateGlyph(dc, new Point(iconCenterX, centerY), progress, isReadyClean);

        // Right trailing readout (tabular % during transfer, subtle expand chevron when static).
        string trailing = CapsuleUpdateVisualPolicy.ResolveTrailingReadout(_state);
        double trailingReserved;
        if (!string.IsNullOrEmpty(trailing))
        {
            var pctText = CreateFormattedText(trailing, 11.8, semiBold: true, (SystemParameters.HighContrast ? SystemColors.WindowTextBrush : PrimaryInkBrush), dpi);
            double pctX = rect.Right - padRight - pctText.Width;
            dc.DrawText(pctText, new Point(pctX, centerY - pctText.Height * 0.5));
            trailingReserved = pctText.Width + 10.0;
        }
        else
        {
            double chevronX = rect.Right - padRight - 5.0;
            DrawExpandChevron(dc, new Point(chevronX, centerY));
            trailingReserved = 18.0;
        }

        if (!allowCenterLabel)
            return;

        // Center adaptive single-line label (omitted cleanly whenever remaining horizontal room < 22 DIP).
        double textLeft = iconCenterX + 15.0;
        double availableTextWidth = rect.Right - padRight - trailingReserved - textLeft;
        if (availableTextWidth < 22.0)
            return;

        string label = CapsuleUpdateVisualPolicy.ResolvePrimaryLabel(_state, rect.Width, isVertical: false);
        if (!string.IsNullOrEmpty(label))
        {
            var labelText = CreateFormattedText(
                label,
                rect.Height <= 34 ? 11.5 : 12.2,
                semiBold: isReadyClean,
                isReadyClean && !SystemParameters.HighContrast ? ReadyInkBrush : (SystemParameters.HighContrast ? SystemColors.WindowTextBrush : PrimaryInkBrush),
                dpi);
            labelText.MaxTextWidth = availableTextWidth;
            labelText.MaxLineCount = 1;
            labelText.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(labelText, new Point(textLeft, centerY - labelText.Height * 0.5));
        }
    }

    private void DrawVerticalContent(DrawingContext dc, Rect rect, double progress, bool isReadyClean)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double centerX = rect.Left + rect.Width * 0.5;
        double topY = rect.Top + Math.Min(28.0, rect.Height * 0.28);

        DrawStateGlyph(dc, new Point(centerX, topY), progress, isReadyClean);

        string trailing = CapsuleUpdateVisualPolicy.ResolveTrailingReadout(_state);
        string text = !string.IsNullOrEmpty(trailing)
            ? trailing
            : CapsuleUpdateVisualPolicy.ResolvePrimaryLabel(_state, rect.Width, isVertical: true);

        if (!string.IsNullOrEmpty(text))
        {
            var ft = CreateFormattedText(text, 10.5, semiBold: true, (SystemParameters.HighContrast ? SystemColors.WindowTextBrush : PrimaryInkBrush), dpi);
            ft.MaxTextWidth = Math.Max(14.0, rect.Width - 6.0);
            ft.MaxLineCount = 1;
            ft.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(ft, new Point(centerX - ft.Width * 0.5, rect.Top + rect.Height * 0.56 - ft.Height * 0.5));
        }
    }

    private Pen? _contrastPen;
    private Pen ContrastPen => _contrastPen?.Brush == SystemColors.WindowTextBrush
        ? _contrastPen : _contrastPen = CreateFrozenPen(SystemColors.WindowTextBrush, 1.5);

    private void DrawStateGlyph(DrawingContext dc, Point center, double progress, bool isReadyClean)
    {
        if (_state.Phase is UpdatePhase.Downloading or UpdatePhase.Verifying)
        {
            const double r = 6.2;
            dc.DrawEllipse(null, SystemParameters.HighContrast ? CreateFrozenPen(SystemColors.HighlightBrush, 1.5) : RingTrackPen, center, r, r);

            double sweep = _state.IsChoosingSource || _state.Phase == UpdatePhase.Verifying
                ? 110.0
                : Math.Clamp(Math.Max(28.0, progress * 360.0), 28.0, 355.0);
            double startDeg = _state.IsChoosingSource || _state.Phase == UpdatePhase.Verifying ? _spinnerAngle - 90.0 : -90.0;
            var arcGeo = BuildArcGeometry(center, r, startDeg, sweep);
            dc.DrawGeometry(null, SystemParameters.HighContrast ? ContrastPen : RingArcPen, arcGeo);
            return;
        }

        if (isReadyClean)
        {
            var check = new StreamGeometry();
            using (var ctx = check.Open())
            {
                ctx.BeginFigure(new Point(center.X - 4.2, center.Y + 0.3), isFilled: false, isClosed: false);
                ctx.LineTo(new Point(center.X - 1.1, center.Y + 3.4), isStroked: true, isSmoothJoin: true);
                ctx.LineTo(new Point(center.X + 4.8, center.Y - 3.2), isStroked: true, isSmoothJoin: true);
            }
            check.Freeze();
            dc.DrawGeometry(null, SystemParameters.HighContrast ? ContrastPen : CheckGlyphPen, check);
            return;
        }

        bool isError = _state.Phase == UpdatePhase.Failed || _state.IsInstallBlocked || !string.IsNullOrWhiteSpace(_state.FailureReason);
        Brush dotBrush = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : isError ? FailedAmberBrush : AvailableDotBrush;
        dc.DrawEllipse(dotBrush, null, center, 3.3, 3.3);
    }

    private void DrawExpandChevron(DrawingContext dc, Point center)
    {
        var chevron = new StreamGeometry();
        using (var ctx = chevron.Open())
        {
            ctx.BeginFigure(new Point(center.X - 3.6, center.Y + 1.6), isFilled: false, isClosed: false);
            ctx.LineTo(new Point(center.X, center.Y - 2.0), isStroked: true, isSmoothJoin: true);
            ctx.LineTo(new Point(center.X + 3.6, center.Y + 1.6), isStroked: true, isSmoothJoin: true);
        }
        chevron.Freeze();
        dc.DrawGeometry(null, SystemParameters.HighContrast ? ContrastPen : _hoverFactor > 0.35 ? ChevronHoverPen : ChevronPen, chevron);
    }

    private static StreamGeometry BuildArcGeometry(Point center, double radius, double startDegrees, double sweepDegrees)
    {
        double startRad = startDegrees * Math.PI / 180.0;
        double endRad = (startDegrees + sweepDegrees) * Math.PI / 180.0;
        var startPt = new Point(center.X + radius * Math.Cos(startRad), center.Y + radius * Math.Sin(startRad));
        var endPt = new Point(center.X + radius * Math.Cos(endRad), center.Y + radius * Math.Sin(endRad));
        bool isLargeArc = sweepDegrees > 180.0;

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(startPt, isFilled: false, isClosed: false);
            ctx.ArcTo(endPt, new Size(radius, radius), 0.0, isLargeArc, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private FormattedText CreateFormattedText(string text, double fontSize, bool semiBold, Brush brush, double pixelsPerDip)
    {
        Typeface tf = semiBold
            ? (_semiBoldTypeface ??= new Typeface(_typefaceFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal))
            : (_mediumTypeface ??= new Typeface(_typefaceFamily, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal));

        return new FormattedText(
            text,
            Translations.ActiveCulture,
            FlowDirection.LeftToRight,
            tf,
            fontSize,
            brush,
            pixelsPerDip);
    }

    private static double EaseOutCubic(double t)
    {
        double inv = 1.0 - Math.Clamp(t, 0.0, 1.0);
        return 1.0 - inv * inv * inv;
    }

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b) =>
        CreateFrozenBrush(0xFF, r, g, b);

    private static SolidColorBrush CreateFrozenBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateFrozenLinearBrush(Point start, Point end, params (Color Color, double Offset)[] stops)
    {
        var collection = new GradientStopCollection(stops.Length);
        foreach (var (color, offset) in stops)
            collection.Add(new GradientStop(color, offset));
        var brush = new LinearGradientBrush(collection, start, end);
        brush.Freeze();
        return brush;
    }

    private static Pen CreateFrozenPen(Brush brush, double thickness, PenLineCap cap = PenLineCap.Flat)
    {
        var pen = new Pen(brush, thickness) { StartLineCap = cap, EndLineCap = cap, LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }
}
