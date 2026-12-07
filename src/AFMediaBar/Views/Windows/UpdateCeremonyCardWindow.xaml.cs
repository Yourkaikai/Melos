using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace AFMediaBar.Views.Windows;

/// <summary>
/// Melos 悬浮流光更新邀请卡片与三段式光束升级仪式窗口。
/// 支持接入真实 <see cref="UpdateService"/> 的自动/手动更新流，以及随时从“关于与更新”页一键触发的交互式动效预览模式。
/// Floating iridescent release invitation card and 3-act cinematic ignition ceremony window for Melos.
/// Supports both live updates bound to <see cref="UpdateService"/> and an interactive preview mode launchable from About.
/// </summary>
public partial class UpdateCeremonyCardWindow : LayeredGlassWindow
{
    private const int MaximumChangelogHighlights = 4;
    private const int ContentSizeAttemptCount = 3;
    private const double ContentSizeTolerance = 0.5;
    private const double GlintCycleSeconds = 2.8;
    private const double GlintSweepSeconds = 0.68;
    private const double Act1DurationSeconds = 0.45;
    private const double PreviewAct2DurationSeconds = 2.80;
    private const double ShockwaveDurationSeconds = 0.72;
    private const double ShockwaveEchoDelaySeconds = 0.11;
    private const double LiveConvergenceHoldSeconds = 0.65;

    private static readonly SolidColorBrush HighlightTextBrush = CreateFrozenBrush(0xE6, 0xE3, 0xDC);
    private static readonly LinearGradientBrush HighlightDiamondBrush = CreateFrozenDiamondBrush();
    private static UpdateCeremonyCardWindow? _activeInstance;

    private readonly UpdateService? _updateService;
    private readonly bool _isPreviewMode;
    private readonly string _previewCurrentVersion;
    private readonly List<(UIElement Row, TranslateTransform Shift)> _changelogRows = [];
    private readonly MoteParticle[] _motes;

    private UpdateState _currentState;
    private CardStage _stage = CardStage.Invitation;
    private bool _renderLoopSubscribed;
    private bool _isClosing;
    private bool _liveInstallRequested;
    private bool _liveReadyAtIgnition;
    private bool _liveInstallTriggered;
    private bool _previewVerifyCaptionApplied;
    private long _lastFrameTimestamp;
    private double _totalElapsed;
    private double _stageElapsed;
    private double _auroraPhase;
    private double _haloAngle = 18.0;
    private double _rimAngle;
    private double _haloOpacity = 0.34;
    private double _haloSpeed = 16.0;
    private double _rimSpeed = 22.0;
    private double _targetProgress;
    private double _displayedProgress;
    private int _lastDisplayedPercent = -1;
    private double _shimmerPhase;
    private double _motesOpacity;
    private double _convergenceElapsed;
    private bool _convergenceRunning;
    private Border? _primaryGlintBar;
    private TranslateTransform? _primaryGlintShift;
    private DispatcherTimer? _reducedMotionTimer;
    private double _reducedPreviewProgress;

    private enum CardStage
    {
        Invitation,
        Act1Ignition,
        Act2EnergyFlow,
        Act3Convergence,
        PreviewFinale,
        LiveBlockedOrFailed
    }

    private struct MoteParticle
    {
        public Ellipse Element;
        public TranslateTransform Shift;
        public double BaseXFraction;
        public double Phase;
        public double Speed;
        public double DriftAmplitude;
        public double DriftFrequency;
        public double Seed;
    }

    /// <summary>
    /// 当前是否已有可见的更新仪式卡片窗口处于打开状态。
    /// Whether an update ceremony card window is currently open and visible.
    /// </summary>
    public static bool IsCurrentlyOpen => _activeInstance is { IsLoaded: true, IsVisible: true, _isClosing: false };

    /// <summary>
    /// 以真实更新模式打开或激活流光更新卡片，并绑定到 <paramref name="updateService"/> 的实时状态流。
    /// Opens or activates the floating update card in live update mode, bound to <paramref name="updateService"/>.
    /// </summary>
    /// <param name="updateService">软件更新协调服务。/ Software update coordination service.</param>
    /// <returns>正在显示的更新卡片窗口实例。/ The active update ceremony card window instance.</returns>
    public static UpdateCeremonyCardWindow ShowForUpdate(UpdateService updateService)
    {
        ArgumentNullException.ThrowIfNull(updateService);

        if (_activeInstance is { _isClosing: false } existing)
        {
            if (!existing._isPreviewMode && ReferenceEquals(existing._updateService, updateService))
            {
                existing.HandleLiveStateChanged(updateService.CurrentState);
                existing.Activate();
                return existing;
            }

            existing.CloseImmediately();
        }

        var window = new UpdateCeremonyCardWindow(updateService, previewMode: false, previewCurrentVersion: null);
        _activeInstance = window;
        window.PresentCard();
        return window;
    }

    /// <summary>
    /// 以交互式动效预览模式打开更新卡片，内置示例更新亮点，供用户随时体验完整流光卡片与三段式光束升级仪式。
    /// Opens the floating update card in interactive preview mode with curated sample highlights so users can test the full 3-act ignition ceremony on demand.
    /// </summary>
    /// <param name="currentVersion">当前运行的版本显示文案（例如 <c>V1.2</c>）。/ Display text of the currently running version (e.g. <c>V1.2</c>).</param>
    /// <returns>正在显示的预览窗口实例。/ The active preview card window instance.</returns>
    public static UpdateCeremonyCardWindow ShowPreviewDemo(string? currentVersion)
    {
        if (_activeInstance is { _isClosing: false } existing)
        {
            existing.CloseImmediately();
        }

        var window = new UpdateCeremonyCardWindow(null, previewMode: true, previewCurrentVersion: currentVersion);
        _activeInstance = window;
        window.PresentCard();
        return window;
    }

    private UpdateCeremonyCardWindow(UpdateService? updateService, bool previewMode, string? previewCurrentVersion)
    {
        _updateService = updateService;
        _isPreviewMode = previewMode;
        _previewCurrentVersion = ResolvePreviewCurrentVersion(previewCurrentVersion);
        _currentState = previewMode
            ? CreatePreviewState(_previewCurrentVersion)
            : updateService!.CurrentState;

        InitializeComponent();
        CardDitherVeil.Fill = BlueNoiseDitherBrush.DarkSurface;

        _motes = CreateMoteParticles();

        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        Translations.LanguageChanged += OnLanguageChanged;
        if (!_isPreviewMode && _updateService is not null)
        {
            _updateService.UpdateStateChanged += OnUpdateStateChanged;
        }

        ApplyMotionCapability();
        PopulateInvitationContent();

        Left = -10000;
        Top = -10000;
        Opacity = 0;
    }

    private static bool IsReducedMotion => !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast;

    private MoteParticle[] CreateMoteParticles() =>
    [
        new() { Element = Mote0, Shift = Mote0Shift, BaseXFraction = 0.12, Phase = 0.08, Speed = 0.27, DriftAmplitude = 14, DriftFrequency = 1.2, Seed = 0.4 },
        new() { Element = Mote1, Shift = Mote1Shift, BaseXFraction = 0.24, Phase = 0.42, Speed = 0.34, DriftAmplitude = 10, DriftFrequency = 1.6, Seed = 1.7 },
        new() { Element = Mote2, Shift = Mote2Shift, BaseXFraction = 0.38, Phase = 0.71, Speed = 0.24, DriftAmplitude = 16, DriftFrequency = 1.1, Seed = 2.9 },
        new() { Element = Mote3, Shift = Mote3Shift, BaseXFraction = 0.52, Phase = 0.19, Speed = 0.31, DriftAmplitude = 12, DriftFrequency = 1.5, Seed = 4.1 },
        new() { Element = Mote4, Shift = Mote4Shift, BaseXFraction = 0.64, Phase = 0.56, Speed = 0.22, DriftAmplitude = 15, DriftFrequency = 1.0, Seed = 5.3 },
        new() { Element = Mote5, Shift = Mote5Shift, BaseXFraction = 0.75, Phase = 0.83, Speed = 0.36, DriftAmplitude = 11, DriftFrequency = 1.8, Seed = 0.9 },
        new() { Element = Mote6, Shift = Mote6Shift, BaseXFraction = 0.86, Phase = 0.31, Speed = 0.28, DriftAmplitude = 13, DriftFrequency = 1.3, Seed = 3.5 },
        new() { Element = Mote7, Shift = Mote7Shift, BaseXFraction = 0.45, Phase = 0.64, Speed = 0.39, DriftAmplitude = 9, DriftFrequency = 1.9, Seed = 2.2 }
    ];

    private void PresentCard()
    {
        Show();
        Dispatcher.BeginInvoke(CompleteInitialPresentation, DispatcherPriority.ContextIdle);
    }

    private void CompleteInitialPresentation()
    {
        if (_isClosing || !IsVisible)
        {
            return;
        }

        EnsureContentSizedWindow();
        PositionNearBottomRight();
        UpdateCardClipGeometry();
        CapturePrimaryButtonGlint();
        Opacity = 1;
        Activate();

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
            StartRenderLoop();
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
            {
                return;
            }

            SizeToContent = SizeToContent.Manual;
            SizeToContent = SizeToContent.Height;
        }
    }

    private void PositionNearBottomRight()
    {
        var workArea = SystemParameters.WorkArea;
        var width = ActualWidth > 1 ? ActualWidth : Width;
        var height = ActualHeight > 1 ? ActualHeight : Math.Max(340, CardRoot.DesiredSize.Height);

        var targetLeft = workArea.Right - width - 20;
        var targetTop = workArea.Bottom - height - 16;

        Left = Math.Max(workArea.Left + 12, Math.Min(targetLeft, workArea.Right - width - 12));
        Top = Math.Max(workArea.Top + 12, Math.Min(targetTop, workArea.Bottom - height - 12));
    }

    private void UpdateCardClipGeometry()
    {
        var width = CardClipGrid.ActualWidth;
        var height = CardClipGrid.ActualHeight;
        if (width > 1 && height > 1)
        {
            CardClipGeometry.Rect = new Rect(0, 0, width, height);
        }
    }

    private void CapturePrimaryButtonGlint()
    {
        UpdateNowButton.ApplyTemplate();
        _primaryGlintBar = UpdateNowButton.Template?.FindName("PART_Glint", UpdateNowButton) as Border;
        _primaryGlintShift = UpdateNowButton.Template?.FindName("PART_GlintShift", UpdateNowButton) as TranslateTransform;
    }

    private void PlayCardEntranceAnimation()
    {
        CardRoot.Opacity = 0;
        CardRootScale.ScaleX = 0.94;
        CardRootScale.ScaleY = 0.94;
        CardRootTranslate.Y = 18;

        var duration = TimeSpan.FromMilliseconds(340);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        GlassControlMotion.Animate(CardRoot, OpacityProperty, 1, duration, animate: true, easing: ease);
        GlassControlMotion.Animate(CardRootScale, ScaleTransform.ScaleXProperty, 1, duration, animate: true, easing: ease);
        GlassControlMotion.Animate(CardRootScale, ScaleTransform.ScaleYProperty, 1, duration, animate: true, easing: ease);
        GlassControlMotion.Animate(CardRootTranslate, TranslateTransform.YProperty, 0, duration, animate: true, easing: ease);

        PlayChangelogCascade();
    }

    private void PlayChangelogCascade()
    {
        if (IsReducedMotion)
        {
            RevealChangelogRowsInstant();
            return;
        }

        var rowDuration = TimeSpan.FromMilliseconds(260);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        for (var index = 0; index < _changelogRows.Count; index++)
        {
            var (row, shift) = _changelogRows[index];
            var delay = TimeSpan.FromMilliseconds(95 + index * 55);
            row.Opacity = 0;
            shift.Y = 12;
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

    private void PopulateInvitationContent()
    {
        var manifest = _currentState.Manifest;
        var currentDisplay = _isPreviewMode
            ? _previewCurrentVersion
            : FormatDisplayOrFallback(_currentState.CurrentVersion, "V1.2");
        var targetDisplay = FormatDisplayOrFallback(_currentState.AvailableVersion, "V1.3");

        CurrentVersionText.Text = currentDisplay;
        TargetVersionText.Text = targetDisplay;

        var metaParts = new List<string>(2);
        if (_isPreviewMode)
        {
            metaParts.Add(ResolveText("Update.Card.PreviewBadge", "动效预览"));
        }

        if (manifest?.ReleaseDate is { } releaseDate)
        {
            metaParts.Add(releaseDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        ReleaseMetaText.Text = string.Join(" · ", metaParts);
        ReleaseMetaText.Visibility = metaParts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        HeadlineText.Text = !string.IsNullOrWhiteSpace(manifest?.Title)
            ? manifest.Title.Trim()
            : ResolveFormat("Update.Card.HeadlineDefault", "Melos {0} 现已就绪", targetDisplay);

        var subtitle = ResolveInvitationSubtitle();
        SubtitleText.Text = subtitle;
        SubtitleText.Visibility = string.IsNullOrWhiteSpace(subtitle) ? Visibility.Collapsed : Visibility.Visible;

        RebuildChangelogRows(manifest?.Changelog);

        UpdateNowLabel.Text = ResolveText("Update.Card.Action.UpdateNow", "立即更新");
        UpdateNowIcon.Symbol = _currentState.Phase == UpdatePhase.Ready
            ? SymbolRegular.ArrowClockwise16
            : SymbolRegular.Sparkle16;
        SnoozeLabel.Text = ResolveText("Update.Card.Action.Snooze", "稍后再更");
        SkipVersionLabel.Text = ResolveText("Update.Action.Skip", "跳过此版本");

        var showSkip = _isPreviewMode
            ? !(_currentState.IsMandatory)
            : UpdatePresentationPolicy.CanSkipVersion(_currentState);
        SkipVersionButton.Visibility = showSkip ? Visibility.Visible : Visibility.Collapsed;

        CeremonyVersionTag.Text = $"Melos {currentDisplay}  →  {targetDisplay}";
        CeremonyModeTag.Text = _isPreviewMode
            ? ResolveText("Update.Card.PreviewBadge", "动效预览")
            : ResolveText("Update.Group", "软件更新");
    }

    private string ResolveInvitationSubtitle()
    {
        if (_isPreviewMode)
        {
            return string.Empty;
        }

        if (_currentState.IsMandatory)
        {
            return ResolveText("Update.Card.MandatoryHint", "该版本包含重要修复与兼容性升级，建议立即更新。");
        }

        if (_currentState.Phase == UpdatePhase.Ready)
        {
            return ResolveText("Update.Card.ReadyHint", "安装包已预先校验完成，点击立即更新即可无缝升级。");
        }

        return string.Empty;
    }

    private void RebuildChangelogRows(IReadOnlyList<string>? changelog)
    {
        ChangelogItemsHost.Children.Clear();
        _changelogRows.Clear();

        if (changelog is not { Count: > 0 })
        {
            ChangelogCard.Visibility = Visibility.Collapsed;
            return;
        }

        var count = 0;
        foreach (var raw in changelog)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var shift = new TranslateTransform(0, IsReducedMotion ? 0 : 12);
            var row = new Grid
            {
                Margin = count == 0 ? new Thickness(0) : new Thickness(0, 8, 0, 0),
                Opacity = IsReducedMotion ? 1 : 0,
                RenderTransform = shift
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var diamond = new Rectangle
            {
                Width = 4.5,
                Height = 4.5,
                Margin = new Thickness(0, 7.2, 11, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Fill = HighlightDiamondBrush,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new RotateTransform(45)
            };
            row.Children.Add(diamond);

            var text = new TextBlock
            {
                Text = raw.Trim(),
                FontSize = 12.5,
                LineHeight = 19,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                Foreground = HighlightTextBrush,
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(text, 1);
            row.Children.Add(text);

            ChangelogItemsHost.Children.Add(row);
            _changelogRows.Add((row, shift));

            count++;
            if (count >= MaximumChangelogHighlights)
            {
                break;
            }
        }

        ChangelogCard.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BeginIgnitionCeremony()
    {
        StopReducedMotionTimer();

        _stage = CardStage.Act1Ignition;
        _stageElapsed = 0;
        _targetProgress = _liveReadyAtIgnition ? 90.0 : 0.0;
        _displayedProgress = 0.0;
        _lastDisplayedPercent = -1;
        _previewVerifyCaptionApplied = false;
        _liveInstallTriggered = false;
        _convergenceRunning = false;
        _convergenceElapsed = 0;

        ConvergenceRing.Opacity = 0;
        ConvergenceRingEcho.Opacity = 0;
        ConvergenceBloom.Opacity = 0;
        ConvergenceRingScale.ScaleX = 0.4;
        ConvergenceRingScale.ScaleY = 0.4;
        ConvergenceRingEchoScale.ScaleX = 0.35;
        ConvergenceRingEchoScale.ScaleY = 0.35;

        CeremonyBadgeIcon.Symbol = SymbolRegular.Sparkle20;
        CeremonyBadgeScale.ScaleX = 1;
        CeremonyBadgeScale.ScaleY = 1;
        CeremonyPrimaryActionButton.Visibility = Visibility.Collapsed;
        CeremonySecondaryActionButton.Visibility = Visibility.Collapsed;
        CeremonyFooterHintText.Text = string.Empty;

        UpdateEnergySlitVisuals(0.0);

        if (_isPreviewMode)
        {
            CeremonyPhaseText.Text = ResolveText("Update.Card.Phase.Downloading", "正在高速获取新版本…");
            CeremonyDetailText.Text = ResolveText("Update.Card.Detail.PreviewDownloading", "模拟加速通道 · 正在流式拉取升级包与校验摘要");
        }
        else if (_liveReadyAtIgnition)
        {
            CeremonyPhaseText.Text = ResolveText("Update.Card.Phase.Verifying", "正在校验安装包签名…");
            CeremonyDetailText.Text = ResolveText("Update.Card.Detail.VerifyingSignature", "SHA-256 完整性校验 · 确保安装包未经篡改");
        }
        else
        {
            CeremonyPhaseText.Text = ResolveText("Update.Card.Phase.Igniting", "正在启动升级通道…");
            CeremonyDetailText.Text = ResolveText("Update.Card.Phase.Downloading", "正在高速获取新版本…");
            CeremonySecondaryActionLabel.Text = ResolveText("Common.Cancel", "取消");
            CeremonySecondaryActionButton.Visibility = Visibility.Visible;
        }

        InvitationLayer.IsHitTestVisible = false;
        CeremonyLayer.Visibility = Visibility.Visible;
        CeremonyLayer.IsHitTestVisible = true;

        if (IsReducedMotion)
        {
            InvitationLayer.Opacity = 0;
            InvitationScale.ScaleX = 1;
            InvitationScale.ScaleY = 1;
            CeremonyLayer.Opacity = 1;
            CeremonyScale.ScaleX = 1;
            CeremonyScale.ScaleY = 1;
            CeremonyTranslate.Y = 0;
            IgnitionBeam.Opacity = 0;

            if (_isPreviewMode)
            {
                StartReducedMotionPreviewFlow();
            }
            else if (_liveReadyAtIgnition)
            {
                EnterAct3Convergence();
            }
            else
            {
                _stage = CardStage.Act2EnergyFlow;
                if (_currentState.IsBusy)
                {
                    ApplyLiveCeremonyState(_currentState);
                }
            }

            return;
        }

        InvitationLayer.Opacity = 1;
        InvitationScale.ScaleX = 1;
        InvitationScale.ScaleY = 1;
        CeremonyLayer.Opacity = 0;
        CeremonyScale.ScaleX = 0.97;
        CeremonyScale.ScaleY = 0.97;
        CeremonyTranslate.Y = 10;
        IgnitionBeam.Opacity = 0;
        IgnitionBeamTranslate.X = -210;

        StartRenderLoop();
    }

    private void StartReducedMotionPreviewFlow()
    {
        _stage = CardStage.Act2EnergyFlow;
        _reducedPreviewProgress = 0;
        UpdateEnergySlitVisuals(0);

        _reducedMotionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(75) };
        _reducedMotionTimer.Tick += (_, _) =>
        {
            if (_isClosing)
            {
                StopReducedMotionTimer();
                return;
            }

            _reducedPreviewProgress = Math.Min(100.0, _reducedPreviewProgress + 6.2);
            if (_reducedPreviewProgress >= 76.0 && !_previewVerifyCaptionApplied)
            {
                _previewVerifyCaptionApplied = true;
                CeremonyPhaseText.Text = ResolveText("Update.Card.Phase.Verifying", "正在校验安装包签名…");
                CeremonyDetailText.Text = ResolveText("Update.Card.Detail.VerifyingSignature", "SHA-256 完整性校验 · 确保安装包未经篡改");
            }

            UpdateEnergySlitVisuals(_reducedPreviewProgress);
            if (_reducedPreviewProgress >= 100.0)
            {
                StopReducedMotionTimer();
                EnterAct3Convergence();
            }
        };
        _reducedMotionTimer.Start();
    }

    private void EnterAct2EnergyFlow()
    {
        _stage = CardStage.Act2EnergyFlow;
        _stageElapsed = 0;
        IgnitionBeam.Opacity = 0;
        InvitationLayer.Opacity = 0;
        CeremonyLayer.Opacity = 1;
        CeremonyScale.ScaleX = 1;
        CeremonyScale.ScaleY = 1;
        CeremonyTranslate.Y = 0;

        if (!_isPreviewMode)
        {
            if (_liveReadyAtIgnition)
            {
                if (_currentState.IsInstallBlocked || _currentState.FailureReason is not null)
                {
                    EnterLiveBlockedOrFailed(_currentState);
                    return;
                }

                _targetProgress = 100.0;
                return;
            }

            ApplyLiveCeremonyState(_currentState);
        }
    }

    private void EnterAct3Convergence()
    {
        _stage = CardStage.Act3Convergence;
        _stageElapsed = 0;
        _convergenceElapsed = 0;
        _convergenceRunning = !IsReducedMotion;
        _targetProgress = 100.0;
        _displayedProgress = 100.0;

        UpdateEnergySlitVisuals(100.0);
        EnergyComet.Opacity = 0;
        CeremonyBadgeIcon.Symbol = SymbolRegular.Checkmark20;

        if (_isPreviewMode)
        {
            CeremonyPhaseText.Text = ResolveText("Update.Card.Phase.PreviewFinale", "动效演示完成 · 真实更新将在此刻无缝重启升级");
            CeremonyDetailText.Text = ResolveText("Update.Card.Detail.PreviewFinale", "本次为交互式动效预览，未修改您的当前安装版本。");
            CeremonyFooterHintText.Text = string.Empty;

            if (IsReducedMotion)
            {
                RevealPreviewFinaleActions();
            }
        }
        else
        {
            CeremonyPhaseText.Text = ResolveText("Update.Card.Phase.Convergence", "更新已就绪 · 正在启动升级");
            CeremonyDetailText.Text = ResolveText("Update.Card.Detail.LaunchingInstaller", "正在安全交接安装程序，片刻后自动重返 Melos");
            CeremonyFooterHintText.Text = string.Empty;
            CeremonyPrimaryActionButton.Visibility = Visibility.Collapsed;
            CeremonySecondaryActionButton.Visibility = Visibility.Collapsed;

            if (IsReducedMotion)
            {
                StopReducedMotionTimer();
                _reducedMotionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
                _reducedMotionTimer.Tick += (_, _) =>
                {
                    StopReducedMotionTimer();
                    CompleteLiveUpgradeAndExit();
                };
                _reducedMotionTimer.Start();
            }
        }
    }

    private void RevealPreviewFinaleActions()
    {
        _stage = CardStage.PreviewFinale;
        CeremonyPrimaryActionIcon.Symbol = SymbolRegular.ArrowCounterclockwise20;
        CeremonyPrimaryActionLabel.Text = ResolveText("Update.Card.Action.Replay", "重播动画");
        CeremonyPrimaryActionButton.Visibility = Visibility.Visible;
        CeremonySecondaryActionLabel.Text = ResolveText("Common.Close", "关闭");
        CeremonySecondaryActionButton.Visibility = Visibility.Visible;
    }

    private void EnterLiveBlockedOrFailed(UpdateState state)
    {
        _stage = CardStage.LiveBlockedOrFailed;
        _stageElapsed = 0;
        _convergenceRunning = false;
        // A failed manifest read can complete before the ignition animation reveals the card.
        InvitationLayer.Opacity = 0;
        CeremonyLayer.Opacity = 1;
        CeremonyScale.ScaleX = 1;
        CeremonyScale.ScaleY = 1;
        CeremonyTranslate.Y = 0;
        IgnitionBeam.Opacity = 0;
        EnergyComet.Opacity = 0;
        CeremonyBadgeIcon.Symbol = SymbolRegular.Sparkle20;

        var statusText = UpdatePresentationPolicy.ResolveStatusText(
            state,
            SettingsManager.Current.Update.LastCheckUtc,
            DateTimeOffset.UtcNow);
        CeremonyPhaseText.Text = state.Phase == UpdatePhase.Ready
            ? ResolveText("Update.Card.Phase.Convergence", "更新已就绪 · 正在启动升级")
            : ResolveText("Update.Group", "软件更新");
        CeremonyDetailText.Text = statusText;
        CeremonyFooterHintText.Text = string.Empty;

        var primaryAction = UpdatePresentationPolicy.ResolvePrimaryAction(state);
        if (primaryAction is UpdatePrimaryAction.Check or UpdatePrimaryAction.Download or
            UpdatePrimaryAction.InstallAndRestart or UpdatePrimaryAction.OpenInstallWizard or UpdatePrimaryAction.OpenDownloadPage)
        {
            CeremonyPrimaryActionIcon.Symbol = primaryAction is UpdatePrimaryAction.OpenInstallWizard or UpdatePrimaryAction.OpenDownloadPage
                ? SymbolRegular.Open24
                : primaryAction == UpdatePrimaryAction.Download
                    ? SymbolRegular.ArrowDownload16
                    : SymbolRegular.ArrowClockwise16;
            CeremonyPrimaryActionLabel.Text = UpdatePresentationPolicy.ResolvePrimaryActionText(state);
            CeremonyPrimaryActionButton.Visibility = Visibility.Visible;
        }
        else
        {
            CeremonyPrimaryActionButton.Visibility = Visibility.Collapsed;
        }

        CeremonySecondaryActionLabel.Text = ResolveText("Common.Close", "关闭");
        CeremonySecondaryActionButton.Visibility = Visibility.Visible;
    }

    private void ReturnToInvitationStage()
    {
        _stage = CardStage.Invitation;
        _stageElapsed = 0;
        _liveInstallRequested = false;
        _liveReadyAtIgnition = false;
        _convergenceRunning = false;

        CeremonyLayer.IsHitTestVisible = false;
        CeremonyLayer.Visibility = Visibility.Collapsed;
        CeremonyLayer.Opacity = 0;
        IgnitionBeam.Opacity = 0;
        MotesCanvas.Opacity = 0;
        _motesOpacity = 0;

        PopulateInvitationContent();
        InvitationLayer.IsHitTestVisible = true;
        InvitationLayer.Opacity = 1;
        InvitationScale.ScaleX = 1;
        InvitationScale.ScaleY = 1;
        RevealChangelogRowsInstant();
    }

    private void OnUpdateStateChanged(UpdateState state)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => HandleLiveStateChanged(state));
            return;
        }

        HandleLiveStateChanged(state);
    }

    private void HandleLiveStateChanged(UpdateState state)
    {
        if (_isClosing || _isPreviewMode)
        {
            return;
        }

        _currentState = state;

        if (_stage == CardStage.Invitation)
        {
            if (state.Phase is UpdatePhase.Skipped or UpdatePhase.UpToDate or UpdatePhase.Idle)
            {
                BeginExitAndClose();
                return;
            }

            PopulateInvitationContent();
            RevealChangelogRowsInstant();

            if (state.Phase is UpdatePhase.Downloading or UpdatePhase.Verifying)
            {
                _liveInstallRequested = true;
                BeginIgnitionCeremony();
            }

            return;
        }

        ApplyLiveCeremonyState(state);
    }

    private void ApplyLiveCeremonyState(UpdateState state)
    {
        switch (state.Phase)
        {
            case UpdatePhase.Checking:
                EnterLiveBlockedOrFailed(state);
                break;

            case UpdatePhase.Downloading:
                _targetProgress = Math.Clamp(state.ProgressPercent, 0.0, 100.0);
                CeremonyPhaseText.Text = ResolveText("Update.Card.Phase.Downloading", "正在高速获取新版本…");
                var channel = UpdatePresentationPolicy.ResolveChannelText(state.ActiveSource);
                CeremonyDetailText.Text = string.IsNullOrWhiteSpace(channel)
                    ? UpdatePresentationPolicy.ResolveStatusText(state, null, DateTimeOffset.UtcNow)
                    : channel;
                CeremonyFooterHintText.Text = channel;
                CeremonyPrimaryActionButton.Visibility = Visibility.Collapsed;
                CeremonySecondaryActionLabel.Text = ResolveText("Common.Cancel", "取消");
                CeremonySecondaryActionButton.Visibility = Visibility.Visible;
                if (IsReducedMotion)
                {
                    UpdateEnergySlitVisuals(_targetProgress);
                }

                break;

            case UpdatePhase.Verifying:
                _targetProgress = state.ProgressPercent > 0
                    ? Math.Clamp(state.ProgressPercent, 0.0, 100.0)
                    : Math.Max(_displayedProgress, 94.0);
                CeremonyPhaseText.Text = ResolveText("Update.Card.Phase.Verifying", "正在校验安装包签名…");
                CeremonyDetailText.Text = ResolveText("Update.Card.Detail.VerifyingSignature", "SHA-256 完整性校验 · 确保安装包未经篡改");
                CeremonyPrimaryActionButton.Visibility = Visibility.Collapsed;
                CeremonySecondaryActionLabel.Text = ResolveText("Common.Cancel", "取消");
                CeremonySecondaryActionButton.Visibility = Visibility.Visible;
                if (IsReducedMotion)
                {
                    UpdateEnergySlitVisuals(_targetProgress);
                }

                break;

            case UpdatePhase.Ready:
                if (state.IsInstallBlocked || state.FailureReason is not null)
                {
                    EnterLiveBlockedOrFailed(state);
                }
                else if (!_liveInstallRequested && _stage == CardStage.LiveBlockedOrFailed)
                {
                    ReturnToInvitationStage();
                }
                else if (_stage is CardStage.Act2EnergyFlow or CardStage.LiveBlockedOrFailed)
                {
                    EnterAct3Convergence();
                }

                break;

            case UpdatePhase.Failed:
            case UpdatePhase.ManualOnly:
                EnterLiveBlockedOrFailed(state);
                break;

            case UpdatePhase.Available:
                ReturnToInvitationStage();
                break;

            case UpdatePhase.Skipped or UpdatePhase.UpToDate:
                BeginExitAndClose();
                break;
        }
    }

    private void CompleteLiveUpgradeAndExit()
    {
        if (_isClosing || _liveInstallTriggered || _isPreviewMode || _updateService is null)
        {
            return;
        }

        _liveInstallTriggered = true;
        var service = _updateService;
        BeginElevateExitAndClose(() => service.RequestInstallAndExit());
    }

    private void StartRenderLoop()
    {
        if (_renderLoopSubscribed || _isClosing || IsReducedMotion)
        {
            return;
        }

        _renderLoopSubscribed = true;
        _lastFrameTimestamp = 0;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopRenderLoop()
    {
        if (!_renderLoopSubscribed)
        {
            return;
        }

        _renderLoopSubscribed = false;
        _lastFrameTimestamp = 0;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (_isClosing || !IsVisible || IsReducedMotion)
        {
            StopRenderLoop();
            return;
        }

        var now = Stopwatch.GetTimestamp();
        bool isActiveAct = _stage is CardStage.Act1Ignition or CardStage.Act2EnergyFlow or CardStage.Act3Convergence;
        int capHz = Math.Clamp(
            HardwarePerformanceTierPolicy.CurrentBudget.MaxAnimationFrameRateHz,
            24,
            isActiveAct ? 60 : 30);
        double minFrameMs = (1000.0 / capHz) - 0.8;
        if (_lastFrameTimestamp != 0 &&
            Stopwatch.GetElapsedTime(_lastFrameTimestamp, now).TotalMilliseconds < minFrameMs)
        {
            return;
        }

        var dt = _lastFrameTimestamp == 0
            ? 1.0 / capHz
            : Math.Clamp((now - _lastFrameTimestamp) / (double)Stopwatch.Frequency, 0.0, 0.08);
        _lastFrameTimestamp = now;
        if (dt <= 0)
        {
            return;
        }

        _totalElapsed += dt;
        _stageElapsed += dt;

        UpdateAmbientAuroraAndRim(dt);
        UpdateInvitationAmbientMotion();
        UpdateStageMotion(dt);
        UpdateConvergenceVfx(dt);
    }

    private void UpdateAmbientAuroraAndRim(double dt)
    {
        double targetHaloOpacity;
        double targetHaloSpeed;
        double targetRimSpeed;
        double auroraTempo;

        switch (_stage)
        {
            case CardStage.Act1Ignition:
                targetHaloOpacity = 0.72;
                targetHaloSpeed = 145.0;
                targetRimSpeed = 195.0;
                auroraTempo = 2.4;
                break;
            case CardStage.Act2EnergyFlow:
                targetHaloOpacity = 0.54 + 0.08 * Math.Sin(_totalElapsed * 3.4);
                targetHaloSpeed = 68.0;
                targetRimSpeed = 94.0;
                auroraTempo = 1.55;
                break;
            case CardStage.Act3Convergence:
                targetHaloOpacity = 0.74;
                targetHaloSpeed = 48.0;
                targetRimSpeed = 64.0;
                auroraTempo = 1.25;
                break;
            default:
                targetHaloOpacity = 0.30 + 0.08 * Math.Sin(_totalElapsed * 1.45);
                targetHaloSpeed = 14.0;
                targetRimSpeed = 19.0;
                auroraTempo = 0.92;
                break;
        }

        var smooth = 1.0 - Math.Exp(-dt * 6.5);
        _haloOpacity += (targetHaloOpacity - _haloOpacity) * smooth;
        _haloSpeed += (targetHaloSpeed - _haloSpeed) * smooth;
        _rimSpeed += (targetRimSpeed - _rimSpeed) * smooth;

        bool rotateBlurredHalo = _stage is CardStage.Act1Ignition or CardStage.Act2EnergyFlow or CardStage.Act3Convergence;
        if (rotateBlurredHalo)
        {
            _haloAngle = (_haloAngle + _haloSpeed * dt) % 360.0;
            HaloBorderRotate.Angle = _haloAngle;
        }
        _rimAngle = (_rimAngle + _rimSpeed * dt) % 360.0;
        _auroraPhase += dt * auroraTempo;

        CardAuroraHalo.Opacity = _haloOpacity;
        RimSheenRotate.Angle = _rimAngle;

        // 3 Lissajous GPU radial gradient light clouds (zero allocations)
        AuroraOrbCyanShift.X = Math.Sin(_auroraPhase * 0.58) * 44.0;
        AuroraOrbCyanShift.Y = Math.Cos(_auroraPhase * 0.41) * 26.0;
        var cyanScale = 1.0 + 0.06 * Math.Sin(_auroraPhase * 0.70);
        AuroraOrbCyanScale.ScaleX = cyanScale;
        AuroraOrbCyanScale.ScaleY = cyanScale;

        AuroraOrbIndigoShift.X = Math.Cos(_auroraPhase * 0.47 + 1.2) * 48.0;
        AuroraOrbIndigoShift.Y = Math.Sin(_auroraPhase * 0.63 + 0.7) * 28.0;
        var indigoScale = 1.0 + 0.07 * Math.Cos(_auroraPhase * 0.55);
        AuroraOrbIndigoScale.ScaleX = indigoScale;
        AuroraOrbIndigoScale.ScaleY = indigoScale;

        AuroraOrbRoseShift.X = Math.Sin(_auroraPhase * 0.53 + 2.4) * 42.0;
        AuroraOrbRoseShift.Y = Math.Cos(_auroraPhase * 0.37 + 1.9) * 24.0;
        var roseScale = 1.0 + 0.06 * Math.Sin(_auroraPhase * 0.62 + 1.1);
        AuroraOrbRoseScale.ScaleX = roseScale;
        AuroraOrbRoseScale.ScaleY = roseScale;
    }

    private void UpdateInvitationAmbientMotion()
    {
        if (_stage != CardStage.Invitation)
        {
            if (_primaryGlintBar is not null)
            {
                _primaryGlintBar.Opacity = 0;
            }

            return;
        }

        // Pulsing crystal status dot
        var pulse = 0.5 + 0.5 * Math.Sin(_totalElapsed * 3.1);
        var scale = 0.85 + 0.52 * pulse;
        StatusDotPulseScale.ScaleX = scale;
        StatusDotPulseScale.ScaleY = scale;
        StatusDotPulse.Opacity = 0.34 + 0.54 * (1.0 - pulse * 0.45);

        // Continuous diagonal specular glint sweep across primary CTA every 2.8s
        if (_primaryGlintBar is not null && _primaryGlintShift is not null)
        {
            var cyclePos = _totalElapsed % GlintCycleSeconds;
            if (cyclePos <= GlintSweepSeconds)
            {
                var u = cyclePos / GlintSweepSeconds;
                var eased = EaseInOutCubic(u);
                var buttonWidth = UpdateNowButton.ActualWidth > 1 ? UpdateNowButton.ActualWidth : 132.0;
                _primaryGlintShift.X = -76.0 + eased * (buttonWidth + 132.0);
                _primaryGlintBar.Opacity = Math.Sin(u * Math.PI) * 0.92;
            }
            else
            {
                _primaryGlintBar.Opacity = 0;
            }
        }
    }

    private void UpdateStageMotion(double dt)
    {
        var cardWidth = CardClipGrid.ActualWidth > 1 ? CardClipGrid.ActualWidth : 508.0;
        var cardHeight = CardClipGrid.ActualHeight > 1 ? CardClipGrid.ActualHeight : 294.0;

        switch (_stage)
        {
            case CardStage.Act1Ignition:
            {
                var u = Math.Clamp(_stageElapsed / Act1DurationSeconds, 0.0, 1.0);
                var beamEase = EaseInOutCubic(u);
                IgnitionBeamTranslate.X = -210.0 + beamEase * (cardWidth + 360.0);
                IgnitionBeam.Opacity = Math.Sin(u * Math.PI) * 0.98;

                // Invitation dissolves smoothly with subtle 0.96 scale retreat
                var invU = Math.Clamp(_stageElapsed / 0.30, 0.0, 1.0);
                var invEase = EaseInCubic(invU);
                InvitationLayer.Opacity = 1.0 - invEase;
                var invScale = 1.0 - 0.04 * invEase;
                InvitationScale.ScaleX = invScale;
                InvitationScale.ScaleY = invScale;

                // Ceremony stage rises gently out of the light wake
                var cerU = Math.Clamp((_stageElapsed - 0.16) / 0.29, 0.0, 1.0);
                var cerEase = EaseOutCubic(cerU);
                CeremonyLayer.Opacity = cerEase;
                var cerScale = 0.97 + 0.03 * cerEase;
                CeremonyScale.ScaleX = cerScale;
                CeremonyScale.ScaleY = cerScale;
                CeremonyTranslate.Y = 10.0 * (1.0 - cerEase);

                if (_liveReadyAtIgnition)
                {
                    _displayedProgress = 82.0 * EaseOutCubic(u);
                    UpdateEnergySlitVisuals(_displayedProgress);
                }

                if (u >= 1.0)
                {
                    EnterAct2EnergyFlow();
                }

                break;
            }

            case CardStage.Act2EnergyFlow:
            {
                if (_isPreviewMode)
                {
                    var u = Math.Clamp(_stageElapsed / PreviewAct2DurationSeconds, 0.0, 1.0);
                    var shaped = u < 0.78
                        ? 0.82 * EaseInOutCubic(u / 0.78)
                        : 0.82 + 0.18 * EaseOutCubic((u - 0.78) / 0.22);
                    _targetProgress = shaped * 100.0;

                    if (u >= 0.76 && !_previewVerifyCaptionApplied)
                    {
                        _previewVerifyCaptionApplied = true;
                        CeremonyPhaseText.Text = ResolveText("Update.Card.Phase.Verifying", "正在校验安装包签名…");
                        CeremonyDetailText.Text = ResolveText("Update.Card.Detail.VerifyingSignature", "SHA-256 完整性校验 · 确保安装包未经篡改");
                    }

                    if (u >= 1.0)
                    {
                        EnterAct3Convergence();
                        break;
                    }
                }
                else if (_liveReadyAtIgnition && _stageElapsed >= 0.32)
                {
                    EnterAct3Convergence();
                    break;
                }

                var lerp = 1.0 - Math.Exp(-dt * 11.5);
                _displayedProgress += (_targetProgress - _displayedProgress) * lerp;
                if (_targetProgress >= 99.9 && _displayedProgress > 99.4)
                {
                    _displayedProgress = 100.0;
                }

                _shimmerPhase = (_shimmerPhase + dt * 0.95) % 1.0;
                UpdateEnergySlitVisuals(_displayedProgress);
                UpdateMotes(dt, cardWidth, cardHeight, targetOpacity: 0.90);
                break;
            }

            case CardStage.Act3Convergence:
            {
                UpdateMotes(dt, cardWidth, cardHeight, targetOpacity: 0.32);

                if (_isPreviewMode && _stageElapsed >= 0.42)
                {
                    RevealPreviewFinaleActions();
                }
                else if (!_isPreviewMode && _stageElapsed >= LiveConvergenceHoldSeconds)
                {
                    CompleteLiveUpgradeAndExit();
                }

                break;
            }

            case CardStage.PreviewFinale:
            {
                UpdateMotes(dt, cardWidth, cardHeight, targetOpacity: 0.26);
                break;
            }

            default:
            {
                if (_motesOpacity > 0.004)
                {
                    UpdateMotes(dt, cardWidth, cardHeight, targetOpacity: 0.0);
                }

                break;
            }
        }
    }

    private void UpdateConvergenceVfx(double dt)
    {
        if (!_convergenceRunning)
        {
            return;
        }

        _convergenceElapsed += dt;

        // Primary radial crystal shockwave ring
        var rU = Math.Clamp(_convergenceElapsed / ShockwaveDurationSeconds, 0.0, 1.0);
        var rEase = EaseOutQuart(rU);
        var ringScale = 0.4 + 14.2 * rEase;
        ConvergenceRingScale.ScaleX = ringScale;
        ConvergenceRingScale.ScaleY = ringScale;
        ConvergenceRing.Opacity = rU < 0.16
            ? (rU / 0.16) * 0.95
            : Math.Max(0.0, (1.0 - (rU - 0.16) / 0.84) * 0.95);

        // Echo resonance ring
        var eU = Math.Clamp((_convergenceElapsed - ShockwaveEchoDelaySeconds) / ShockwaveDurationSeconds, 0.0, 1.0);
        var eEase = EaseOutQuart(eU);
        var echoScale = 0.35 + 12.2 * eEase;
        ConvergenceRingEchoScale.ScaleX = echoScale;
        ConvergenceRingEchoScale.ScaleY = echoScale;
        ConvergenceRingEcho.Opacity = eU <= 0
            ? 0.0
            : eU < 0.20
                ? (eU / 0.20) * 0.62
                : Math.Max(0.0, (1.0 - (eU - 0.20) / 0.80) * 0.62);

        // Warm pearl glass bloom flash settling into serene afterglow
        if (_convergenceElapsed < 0.18)
        {
            ConvergenceBloom.Opacity = EaseOutCubic(_convergenceElapsed / 0.18) * 0.72;
        }
        else
        {
            var decay = Math.Clamp((_convergenceElapsed - 0.18) / 0.78, 0.0, 1.0);
            ConvergenceBloom.Opacity = 0.72 - 0.58 * EaseOutCubic(decay);
        }

        // Badge scale pop
        var badgeU = Math.Clamp(_convergenceElapsed / 0.34, 0.0, 1.0);
        var badgeScale = badgeU < 0.5
            ? 0.88 + 0.20 * EaseOutCubic(badgeU / 0.5)
            : 1.08 - 0.08 * EaseOutCubic((badgeU - 0.5) / 0.5);
        CeremonyBadgeScale.ScaleX = badgeScale;
        CeremonyBadgeScale.ScaleY = badgeScale;

        if (_convergenceElapsed >= 0.98)
        {
            _convergenceRunning = false;
            ConvergenceRing.Opacity = 0;
            ConvergenceRingEcho.Opacity = 0;
            ConvergenceBloom.Opacity = 0.14;
            CeremonyBadgeScale.ScaleX = 1;
            CeremonyBadgeScale.ScaleY = 1;
        }
    }

    private void UpdateMotes(double dt, double cardWidth, double cardHeight, double targetOpacity)
    {
        var fadeLerp = 1.0 - Math.Exp(-dt * 4.2);
        _motesOpacity += (targetOpacity - _motesOpacity) * fadeLerp;
        MotesCanvas.Opacity = _motesOpacity;
        if (_motesOpacity < 0.005)
        {
            return;
        }

        for (var i = 0; i < _motes.Length; i++)
        {
            ref var mote = ref _motes[i];
            mote.Phase += dt * mote.Speed;
            if (mote.Phase >= 1.0)
            {
                mote.Phase -= 1.0;
            }

            var x = mote.BaseXFraction * cardWidth +
                    Math.Sin(mote.Phase * Math.PI * 2.0 * mote.DriftFrequency + mote.Seed) * mote.DriftAmplitude;
            var y = (cardHeight + 10.0) - mote.Phase * (cardHeight + 28.0);
            mote.Shift.X = x;
            mote.Shift.Y = y;
            mote.Element.Opacity = Math.Sin(mote.Phase * Math.PI) * 0.88;
        }
    }

    private void UpdateEnergySlitVisuals(double percent)
    {
        var clamped = Math.Clamp(percent, 0.0, 100.0);
        var trackWidth = EnergySlitHost.ActualWidth;
        if (trackWidth <= 1)
        {
            trackWidth = 456.0;
        }

        var fillWidth = trackWidth * (clamped / 100.0);
        EnergySlitFill.Width = fillWidth;
        EnergySlitWideBloom.Width = fillWidth;
        EnergySlitTightGlow.Width = fillWidth;

        if (!IsReducedMotion && fillWidth > 4.0 && _stage == CardStage.Act2EnergyFlow)
        {
            EnergyComet.Opacity = clamped >= 99.5 ? 0.0 : 0.96;
            EnergyCometShift.X = Math.Clamp(fillWidth - 30.0, -24.0, trackWidth - 28.0);
            EnergySlitShimmerShift.X = -84.0 + _shimmerPhase * (fillWidth + 120.0);
            EnergySlitShimmer.Opacity = 0.62;
        }
        else
        {
            EnergyComet.Opacity = 0;
            EnergySlitShimmer.Opacity = 0;
        }

        var rounded = (int)Math.Clamp(Math.Round(clamped, MidpointRounding.AwayFromZero), 0.0, 100.0);
        if (rounded != _lastDisplayedPercent)
        {
            _lastDisplayedPercent = rounded;
            CeremonyPercentText.Text = FormattableString.Invariant($"{rounded}%");
        }
    }

    private void ApplyMotionCapability()
    {
        var reduced = IsReducedMotion;
        var decorative = !reduced;

        AmbientShadow.Effect = decorative ? AmbientShadowBlur : null;
        ContactShadow.Effect = decorative ? ContactShadowBlur : null;
        CardAuroraHalo.Effect = decorative ? CardAuroraHaloBlur : null;
        EnergySlitWideBloom.Effect = decorative ? EnergySlitWideBlur : null;
        EnergySlitTightGlow.Effect = decorative ? EnergySlitTightBlur : null;
        IgnitionBeam.Visibility = decorative ? Visibility.Visible : Visibility.Collapsed;
        CardAuroraHalo.Visibility = SystemParameters.HighContrast ? Visibility.Collapsed : Visibility.Visible;
        AuroraLayer.Opacity = SystemParameters.HighContrast ? 0.25 : 1.0;

        if (reduced)
        {
            StopRenderLoop();
            MotesCanvas.Opacity = 0;
            EnergyComet.Opacity = 0;
            if (_primaryGlintBar is not null)
            {
                _primaryGlintBar.Opacity = 0;
            }
        }
        else if (IsVisible && !_isClosing)
        {
            StartRenderLoop();
        }
    }

    private void PerformSnoozeAndClose()
    {
        if (_isClosing)
        {
            return;
        }

        if (!_isPreviewMode && !string.IsNullOrWhiteSpace(_currentState.AvailableVersion))
        {
            var next = UpdateCardSnoozePolicy.CreateSnoozedSettings(
                SettingsManager.Current.Update,
                _currentState.AvailableVersion,
                DateTimeOffset.UtcNow);
            SettingsManager.SetUpdateSettings(next);
        }

        BeginExitAndClose();
    }

    private void BeginExitAndClose()
    {
        if (_isClosing)
        {
            return;
        }

        _isClosing = true;
        StopRenderLoop();
        StopReducedMotionTimer();

        if (IsReducedMotion || !IsVisible)
        {
            Close();
            return;
        }

        var duration = TimeSpan.FromMilliseconds(200);
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        GlassControlMotion.Animate(CardRootScale, ScaleTransform.ScaleXProperty, 0.94, duration, animate: true, easing: ease);
        GlassControlMotion.Animate(CardRootScale, ScaleTransform.ScaleYProperty, 0.94, duration, animate: true, easing: ease);
        GlassControlMotion.Animate(CardRootTranslate, TranslateTransform.YProperty, 10, duration, animate: true, easing: ease);
        GlassControlMotion.Animate(CardRoot, OpacityProperty, 0, duration, animate: true, easing: ease, completed: CloseSafely);
    }

    private void BeginElevateExitAndClose(Action? onCompleted = null)
    {
        if (_isClosing)
        {
            return;
        }

        _isClosing = true;
        StopRenderLoop();
        StopReducedMotionTimer();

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

        var duration = TimeSpan.FromMilliseconds(260);
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        GlassControlMotion.Animate(CardRootTranslate, TranslateTransform.YProperty, -16, duration, animate: true, easing: ease);
        GlassControlMotion.Animate(CardRootScale, ScaleTransform.ScaleXProperty, 1.02, duration, animate: true, easing: ease);
        GlassControlMotion.Animate(CardRootScale, ScaleTransform.ScaleYProperty, 1.02, duration, animate: true, easing: ease);
        GlassControlMotion.Animate(CardRoot, OpacityProperty, 0, duration, animate: true, easing: ease, completed: Finish);
    }

    private void CloseImmediately()
    {
        if (_isClosing)
        {
            return;
        }

        _isClosing = true;
        StopRenderLoop();
        StopReducedMotionTimer();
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

    private void StopReducedMotionTimer()
    {
        if (_reducedMotionTimer is null)
        {
            return;
        }

        _reducedMotionTimer.Stop();
        _reducedMotionTimer = null;
    }

    private void UpdateNowButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosing || _stage != CardStage.Invitation)
        {
            return;
        }

        _liveInstallRequested = !_isPreviewMode;
        _liveReadyAtIgnition = !_isPreviewMode && _currentState.Phase == UpdatePhase.Ready;
        BeginIgnitionCeremony();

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
        {
            return;
        }

        if (!_isPreviewMode)
        {
            _updateService?.SkipCurrentVersion();
        }

        BeginExitAndClose();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => BeginExitAndClose();

    private void CeremonyCloseButton_Click(object sender, RoutedEventArgs e) => HandleCeremonyDismiss();

    private void CeremonySecondaryActionButton_Click(object sender, RoutedEventArgs e) => HandleCeremonyDismiss();

    private void HandleCeremonyDismiss()
    {
        if (_isClosing)
        {
            return;
        }

        if (!_isPreviewMode && _currentState.Phase is UpdatePhase.Downloading or UpdatePhase.Verifying)
        {
            _liveInstallRequested = false;
            _updateService?.CancelDownload();
            ReturnToInvitationStage();
            return;
        }

        BeginExitAndClose();
    }

    private void CeremonyPrimaryActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosing)
        {
            return;
        }

        if (_isPreviewMode && _stage == CardStage.PreviewFinale)
        {
            BeginIgnitionCeremony();
            return;
        }

        if (!_isPreviewMode && _stage == CardStage.LiveBlockedOrFailed && _updateService is not null)
        {
            var action = UpdatePresentationPolicy.ResolvePrimaryAction(_currentState);
            if (action == UpdatePrimaryAction.Check)
            {
                _liveInstallRequested = false;
                _ = _updateService.CheckAsync(manual: true);
            }
            else if (action == UpdatePrimaryAction.OpenDownloadPage)
            {
                if (_updateService.OpenManualDownloadPage(useAccelerator: false))
                {
                    BeginExitAndClose();
                }
                else
                {
                    CeremonyFooterHintText.Text = Translations.Get("Update.Reason.DownloadPageOpenFailed");
                }
            }
            else if (action == UpdatePrimaryAction.Download)
            {
                _liveInstallRequested = true;
                _liveReadyAtIgnition = false;
                BeginIgnitionCeremony();
                _updateService.StartDownload();
            }
            else if (action is UpdatePrimaryAction.InstallAndRestart or UpdatePrimaryAction.OpenInstallWizard)
            {
                var service = _updateService;
                BeginElevateExitAndClose(() => service.RequestInstallAndExit());
            }
        }
    }

    private void CardVessel_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isClosing || e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        if (IsInsideInteractiveControl(e.OriginalSource as DependencyObject))
        {
            return;
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // Ignore transient drag errors when mouse button releases before Win32 enters the move loop.
        }
    }

    private void CardClipGrid_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateCardClipGeometry();

    private void EnergySlitHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_stage is CardStage.Act2EnergyFlow or CardStage.Act3Convergence or CardStage.PreviewFinale)
        {
            UpdateEnergySlitVisuals(_displayedProgress);
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _isClosing)
        {
            return;
        }

        if (_stage == CardStage.Invitation)
        {
            e.Handled = true;
            if (!_isPreviewMode && !_currentState.IsMandatory)
            {
                PerformSnoozeAndClose();
            }
            else
            {
                BeginExitAndClose();
            }

            return;
        }

        if (_stage is CardStage.PreviewFinale or CardStage.LiveBlockedOrFailed)
        {
            e.Handled = true;
            BeginExitAndClose();
        }
    }

    private void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast))
        {
            Dispatcher.BeginInvoke(ApplyMotionCapability);
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing)
            {
                return;
            }

            if (_isPreviewMode)
            {
                _currentState = CreatePreviewState(_previewCurrentVersion);
            }

            PopulateInvitationContent();
            RevealChangelogRowsInstant();

            if (_stage == CardStage.PreviewFinale)
            {
                CeremonyPhaseText.Text = ResolveText("Update.Card.Phase.PreviewFinale", "动效演示完成 · 真实更新将在此刻无缝重启升级");
                CeremonyDetailText.Text = ResolveText("Update.Card.Detail.PreviewFinale", "本次为交互式动效预览，未修改您的当前安装版本。");
                CeremonyPrimaryActionLabel.Text = ResolveText("Update.Card.Action.Replay", "重播动画");
                CeremonySecondaryActionLabel.Text = ResolveText("Common.Close", "关闭");
            }
            else if (_stage == CardStage.LiveBlockedOrFailed)
            {
                EnterLiveBlockedOrFailed(_currentState);
            }
            else if (!_isPreviewMode && _stage == CardStage.Act2EnergyFlow)
            {
                ApplyLiveCeremonyState(_currentState);
            }
        });
    }

    /// <summary>
    /// 清理渲染循环、计时器与事件订阅。
    /// Cleans up rendering subscriptions, timers, and event handlers when the window closes.
    /// </summary>
    protected override void OnClosed(EventArgs e)
    {
        _isClosing = true;
        StopRenderLoop();
        StopReducedMotionTimer();

        SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
        Translations.LanguageChanged -= OnLanguageChanged;
        if (_updateService is not null)
        {
            _updateService.UpdateStateChanged -= OnUpdateStateChanged;
        }

        if (ReferenceEquals(_activeInstance, this))
        {
            _activeInstance = null;
        }

        base.OnClosed(e);
    }

    private static bool IsInsideInteractiveControl(DependencyObject? source)
    {
        for (var current = source; current is not null; current = WindowHelper.GetInputParent(current))
        {
            if (current is ButtonBase)
            {
                return true;
            }
        }

        return false;
    }

    private static UpdateState CreatePreviewState(string currentDisplay)
    {
        var targetDisplay = ResolvePreviewTargetVersion(currentDisplay);
        var manifest = new UpdateManifest(
            Version: targetDisplay,
            ReleaseDate: DateOnly.FromDateTime(DateTime.Today),
            Title: ResolveFormat("Update.Card.HeadlineDefault", "Melos {0} 现已就绪", targetDisplay),
            Changelog:
            [
                ResolveText("Update.Card.Demo.Highlight1", "3D 光学柱面滚筒歌词：真实透视弧面与逐字液态扫光"),
                ResolveText("Update.Card.Demo.Highlight2", "炫酷流光卡片更新动效：棱镜光刃点火与能量进度仪式"),
                ResolveText("Update.Card.Demo.Highlight3", "专注模式跨屏飞卡转场：无剪接弹性空间跃迁至独立舞台"),
                ResolveText("Update.Card.Demo.Highlight4", "QQ 音乐风独立桌面卡片：悬浮通透材质与丝滑唱片光影")
            ],
            ReleaseNotesUrl: null,
            ReleasePageUrl: null,
            MinimumSupportedVersion: null,
            Mandatory: false,
            Packages: [],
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
        {
            return formatted;
        }

        var trimmed = raw?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? "V1.2" : trimmed;
    }

    private static string ResolvePreviewTargetVersion(string currentDisplay)
    {
        if (UpdateVersionPolicy.TryParse(currentDisplay, out var parsed))
        {
            return FormattableString.Invariant($"V{parsed.Major}.{parsed.Minor + 1}");
        }

        return "V1.3";
    }

    private static string FormatDisplayOrFallback(string? version, string fallback)
    {
        var formatted = UpdateVersionPolicy.FormatDisplay(version);
        if (!string.IsNullOrWhiteSpace(formatted))
        {
            return formatted;
        }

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

    private static LinearGradientBrush CreateFrozenDiamondBrush()
    {
        var brush = new LinearGradientBrush(
            new GradientStopCollection
            {
                new GradientStop(Color.FromRgb(0xFA, 0xF2, 0xE2), 0.0),
                new GradientStop(Color.FromRgb(0xE4, 0xD1, 0xB0), 0.52),
                new GradientStop(Color.FromRgb(0xC2, 0xAE, 0x8B), 1.0)
            },
            new Point(0, 0),
            new Point(1, 1));
        brush.Freeze();
        return brush;
    }

    private static double EaseInCubic(double t) => t * t * t;

    private static double EaseOutCubic(double t)
    {
        var inv = 1.0 - t;
        return 1.0 - inv * inv * inv;
    }

    private static double EaseInOutCubic(double t) =>
        t < 0.5 ? 4.0 * t * t * t : 1.0 - Math.Pow(-2.0 * t + 2.0, 3.0) / 2.0;

    private static double EaseOutQuart(double t)
    {
        var inv = 1.0 - t;
        return 1.0 - inv * inv * inv * inv;
    }
}
