using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using static AFMediaBar.Classes.Services.TaskbarRestMetrics;

namespace AFMediaBar.Components
{
    /// <summary>纯色胶囊背景解析后的填充色、明暗表面极性与 1px 对比描边三段色。 / Resolved fill, luminance polarity, and 1-px adaptive border stops for custom solid capsule backgrounds.</summary>
    internal readonly record struct SolidCapsuleVisualStyle(
        Color FillColor,
        bool IsLightSurface,
        Color BorderStart,
        Color BorderMid,
        Color BorderEnd);

    /// <summary>哑光磨砂胶囊背景解析后的均匀雾面填充、明暗极性、克制 1px 轮廓描边以及微晶不透明度。 / Resolved matte frosted capsule flat wash fill, surface polarity, restrained 1px architectural border stops, and sheen/grain opacities.</summary>
    internal readonly record struct FrostedCapsuleVisualStyle(
        Color TopFill,
        Color MidFill,
        Color BottomFill,
        bool IsLightSurface,
        Color BorderStart,
        Color BorderMid,
        Color BorderEnd,
        double SheenOpacity,
        double GrainOpacity);

    /// <summary>播放器表面滚轮及鼠标按键状态。 / Wheel delta and mouse-button state on a player surface.</summary>
    public sealed class PlayerSurfaceWheelEventArgs(
        int delta,
        bool isShiftDown,
        bool isLeftButtonDown,
        bool isRightButtonDown) : EventArgs
    {
        public int Delta { get; } = delta;
        public bool IsShiftDown { get; } = isShiftDown;
        public bool IsLeftButtonDown { get; } = isLeftButtonDown;
        public bool IsRightButtonDown { get; } = isRightButtonDown;
    }

    /// <summary>
    /// 任务栏媒体控制组件：显示当前播放媒体的信息和封面，响应用户交互。
    /// Taskbar media control component: displays currently playing media info and artwork, responds to user interactions.
    ///
    /// 职责 Responsibilities:
    /// 1. 接收 MediaSnapshot 并更新 UI（标题、艺术家、封面、歌词）
    ///    Receive MediaSnapshot and update UI (title, artist, artwork, lyrics)
    /// 2. 根据任务栏方向（横向/竖向）和大小调整布局
    ///    Adjust layout based on taskbar orientation (horizontal/vertical) and size
    /// 3. 显示当前歌词行（歌词可用时替换标题）
    ///    Display current lyric line (replaces title when lyrics are available)
    /// 4. 处理悬停效果和动画
    ///    Handle hover effects and animations
    ///
    /// ⚠️ 架构约束 Architecture Constraints:
    /// - 此组件只负责 UI 呈现，不包含业务逻辑
    ///   This component is responsible for UI presentation only, no business logic
    /// - 用户操作通过请求事件交给宿主窗口，再由 MainWindowViewModel 执行
    ///   User actions are raised as request events and executed by the host through MainWindowViewModel
    /// - 不直接调用服务，媒体快照与音乐光效采样由宿主传入
    ///   Does not call services directly; the host supplies media snapshots and musical-light samples
    /// </summary>
    public partial class TaskBarMediaControl : UserControl
    {
        // === 布局渲染引擎 Layout Render Engine ===
        private LayoutRenderEngine? _layoutEngine;
        private WindowMode _currentMode = WindowMode.Taskbar;  // 当前窗口模式 Current window mode
        private double _baseAuroraRadius = 22.0;
        private Color? _lastRippleColor;
        private ImageSource? _displayAccentArtwork;
        private Color _displayArtworkAccent;
        private (Color Primary, Color Secondary, bool IsChromatic)? _displayArtworkProgressColors;

        // Long lyrics, highlighting and spectrum ticks can all become due together.
        // Leave pending input ahead of decorative frames, without lowering the refresh setting.
        internal static DispatcherTimer CreateFrameTimer(TimeSpan interval) =>
            new(DispatcherPriority.Background) { Interval = interval };

        /// <summary>
        /// 初始化共享媒体控件及其组件级悬停、文本覆盖层和尺寸测量状态。
        /// Initializes the shared media control and its component hover, text-overlay, and size-measurement state.
        /// </summary>
        public TaskBarMediaControl()
        {
            InitializeComponent();
            AttachProgressInput(TaskbarRestProgressHitRail);

            WireTransportPressFeedback();
            WireTransportClickFallback();
            PreviewMouseLeftButtonDown += BeginSurfaceClick;
            PreviewMouseMove += TrackSurfaceClick;
            PreviewMouseRightButtonDown += (_, _) => _pressedSurface = null;
            PreviewMouseWheel += (_, _) => _pressedSurface = null;
            MouseLeave += (_, _) => _pressedSurface = null;
            TaskbarSpectrumHoverSurface.MouseLeftButtonUp += MainBorder_MouseLeftButtonUp;

            _progressTimer = new DispatcherTimer
            {
                Interval = ResolveProgressTimerInterval(HardwarePerformanceTierPolicy.CurrentTier, isScrubbing: false, transportConfirmPending: false)
            };
            _progressTimer.Tick += (_, _) => RefreshTaskbarTimeline();
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape || !_isProgressScrubbing) return;
                CancelProgressScrub(immediate: true);
                SuppressNextSurfaceClick();
                UpdateTaskbarProgress();
                e.Handled = true;
            };
            _hoverOpenTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _hoverOpenTimer.Tick += (_, _) =>
            {
                _hoverOpenTimer.Stop();
                ShowTaskbarHoverLayer();
            };
            _hoverCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _hoverCloseTimer.Tick += (_, _) =>
            {
                _hoverCloseTimer.Stop();
                HideTaskbarHoverLayer();
            };
            // 悬停层收起的兜底：动画回调可能因为渲染时钟停走或动画被顶掉而永远不来，那时悬停层会卡在半途留在屏幕上。
            // 计时器只依赖 Dispatcher，所以无论渲染是否在跑，状态都会被收干净。
            // Fallback for collapsing the hover layer: the animation callback may never arrive when the render clock stops or the animation is
            // replaced, which would leave the layer stuck on screen halfway. The timer only depends on the dispatcher, so the state is
            // cleaned up whether or not rendering runs.
            _hoverHideFallbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _hoverHideFallbackTimer.Tick += (_, _) =>
            {
                _hoverHideFallbackTimer.Stop();
                FinishTaskbarHoverLayerHide();
            };
            // 滚轮提示的按键轮询：只在指针位于媒体栏上时运行，指针一离开就在下一个 tick 自停。
            // The wheel tooltip's key poll: it only runs while the pointer is over the bar and stops itself on the first tick after
            // the pointer leaves.
            _wheelTooltipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _wheelTooltipTimer.Tick += (_, _) => AdvanceWheelTooltip();
            // 跑马灯按帧推进：位置是连续的小数，窗口字符串只在整数位置跨过时改写，小数部分由渲染变换补上，
            // 因此滚动是连续的（不是一个字一个字地跳），也不依赖动画时钟是否被渲染目标驱动。
            // The marquee advances frame by frame: the position is a continuous fraction, the window string is rewritten only when the
            // integer position crosses, and the fraction is drawn with a render transform. The scroll is therefore continuous instead of
            // jumping one character at a time, and it no longer depends on an animation clock being driven by a rendering target.
            AddMarqueeText(SongTitle);
            AddMarqueeText(SongArtist);
            AddMarqueeText(SongLyrics);
            AddMarqueeText(SongLyricsSecondary);
            _marqueeTimer = CreateFrameTimer(MarqueeTiming.FrameInterval);
            _marqueeTimer.Tick += (_, _) => AdvanceMarqueeStep();
            // 擦亮视觉层按帧推进；歌词时间轴与跟随滚动独立于开关，关闭擦亮只停这支 33 ms 计时器，不改变滚动轨迹。
            // The visual highlight layer advances frame by frame. The lyric timeline and follow scroll are independent of the switch,
            // so hiding the highlight stops only this 33 ms timer without changing the scrolling trajectory.
            _lyricHighlightTimer = CreateFrameTimer(TimeSpan.FromMilliseconds(LyricHighlightFrameIntervalMilliseconds));
            _lyricHighlightTimer.Tick += (_, _) => AdvanceLyricHighlight();
            // 程序内的全局滚轮提示各挂在一个全局滚轮面上：文字区与封面。两个 ToolTip 实例不能共用（一个实例只属于一个元素），
            // 因此实例各自独立、**内容**由同一处写入，随手势与结果实时改写。
            // The in-app global wheel tooltip has one instance per global wheel surface: the text region and the artwork. Two elements
            // cannot share one ToolTip instance, so the instances stay separate while their **content** is written from a single place
            // and rewritten live as the gesture and its result change.
            _wheelTooltip = new ToolTip { Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
            _artworkWheelTooltip = new ToolTip { Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
            SongInfoStackPanel.ToolTip = _wheelTooltip;
            SongInfoStackPanel.ToolTipOpening += GuardTooltipOwnerOpening;
            SongInfoStackPanel.ToolTipOpening += (_, e) => { if (CardPeekVisible) e.Handled = true; };
            SongImageBorder.ToolTipOpening += GuardTooltipOwnerOpening;
            // Keep the full accessible label. Pointer hover already owns one non-activating side preview.
            SongImageBorder.ToolTipOpening += (_, e) =>
            {
                if (CardPeekVisible || (IsCompactVerticalPureCover && SongImageBorder.IsMouseOver)) e.Handled = true;
            };
            // 无媒体时的高频动作是"在音符上滚轮挑播放器"，因此音符另持一个自己的提示实例：只有实例固定，
            // 内容才能在不关闭气泡的情况下改写（见 SetQuickLaunchPreview）。
            // With no media the frequent action is "pick a player by wheeling over the note", so the note carries a tooltip instance of its own:
            // only a fixed instance lets the content change without closing the bubble (see SetQuickLaunchPreview).
            _quickLaunchTooltip = new ToolTip { Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
            _progressSeekTooltip = new ToolTip
            {
                Placement = System.Windows.Controls.Primitives.PlacementMode.Relative,
                PlacementTarget = TaskbarRestProgressHitRail
            };
            ApplyArtworkTooltipOwner();
            _outputDeviceSurface = TaskbarDeviceButton;
            _volumeSurface = TaskbarVolumeButton;
            // 进度条计时器按"当前是否处于剪枝档位"启动：窗口可能在档位已经生效时才加载出来（任务栏在屏幕关闭期间重建），
            // 那时直接 Start 会让剪枝白做。
            // The progress timer starts according to whether a prune level is in effect: the window can be loaded while the level already holds —
            // a taskbar rebuilt during a dark screen, for instance — and starting it outright there would undo the prune.
            InitializeCapsuleVisualThemes();
            InitializeCapsuleVolumeWater();
            InitializeCapsuleUpdateOverlay();
            SongLyricsPanel.SizeChanged += (_, _) => EndDualLyricRoll();
            SongImageBorder.IsVisibleChanged += (_, _) => UpdateArtworkSpin();
            AmbientGlow.IsVisibleChanged += (_, _) => UpdateAmbientGlowFlow();
            _feedbackDismiss.Tick += (_, _) => EndSeekFeedback();
            MainBorder.SizeChanged += (_, e) => SyncCapsuleShellGeometry(e.NewSize.Width, e.NewSize.Height);
            Loaded += (_, _) =>
            {
                SystemParameters.StaticPropertyChanged += OnMotionPreferenceChanged;
            Translations.LanguageChanged += RefreshTranslatedTooltips;
            RefreshTranslatedTooltips(null, EventArgs.Empty);
                SettingsManager.InteractionSettingsChanged += OnWheelHintSettingsChanged;
                OnWheelHintSettingsChanged(this, EventArgs.Empty);
                ResumeBackgroundTimers();
            };
            IsVisibleChanged += (_, _) =>
            {
                if (IsVisible) RefreshTaskbarTimeline();
                else EndDualLyricRoll();
                UpdateProgressTimerState();
                if (SongLyricsPanel.Visibility == Visibility.Visible) RefreshLyricHighlightPresentation();
                ReapplyLyricMarquee();
                UpdateArtworkSpin();
                UpdateAmbientGlowFlow();
                UpdateArtworkAuroraPulse();
            };
            SongImageBorder.IsVisibleChanged += (_, _) =>
            {
                if (!SongImageBorder.IsVisible)
                {
                    ApplyResizeExpression(0);
                    StopArtworkSwap();
                    StopArtworkSpinForUnload();
                }
            };
            IsKeyboardFocusWithinChanged += (_, _) =>
            {
                if (IsLoaded) UpdateCapsuleAppearance(InteractionSurface.IsMouseOver);
            };
            Unloaded += (_, _) =>
            {
                EndLift(false);
                EndTrackGap();
                EndSpotifyCoverWait();
                SystemParameters.StaticPropertyChanged -= OnMotionPreferenceChanged;
            Translations.LanguageChanged -= RefreshTranslatedTooltips;
                SettingsManager.InteractionSettingsChanged -= OnWheelHintSettingsChanged;
                ApplyResizeExpression(0);
                _progressTimer.Stop();
                _hoverOpenTimer.Stop();
                _hoverCloseTimer.Stop();
                _hoverHideFallbackTimer.Stop();
                _wheelTooltipTimer.Stop();
                CloseWheelTooltips();
                CancelProgressScrub(immediate: true);
                _marqueeTimer.Stop();
                _lyricHighlightTimer.Stop();
                ClearCapsuleGlyphs();
                StopMarqueeAnimations();
                CancelLyricLineTransition();
                SettleTaskbarPointerVisuals();
                StopArtworkSwap();
                StopArtworkSpinForUnload();
                StopAmbientGlowFlowForUnload();
                StopArtworkAuroraPulseForUnload();
                DismissVolumeWater(immediate: true);
                EndSeekFeedback();
                DismissUpdateOverlayForUnload();
                CapsuleRimGlow.StopColorTransition();
                CapsuleRimGlow.StopSecondaryColorTransition();
                StopCapsuleInnerPaletteTransition();
                CapsuleRimGlow.BeginAnimation(OpacityProperty, null);
                CapsuleBorderBrush.BeginAnimation(Brush.OpacityProperty, null);
            };

            // 计时器必须先于布局初始化；布局会立即应用已持久化的悬停层开关。
            // Timers must exist before layout initialization, which immediately applies persisted hover settings.
            InitializeLayoutEngine();
        }

        // === 内部状态缓存 Internal State Cache ===
        private string _actualTitle = string.Empty;   // 实际标题（不含歌词）Actual title (without lyrics)
        private string _actualArtist = string.Empty;  // 实际艺术家 Actual artist

        private bool _isPaused;        // 是否暂停 Whether paused
        private bool _isConnected;
        private bool _isVertical;      // 任务栏是否竖向 Whether taskbar is vertical
        private TaskbarEdge _taskbarEdge = TaskbarEdge.Bottom;
        private Border? _verticalPauseBadge;
        private bool _isSmallTaskbar;  // 是否小任务栏 Whether taskbar is small
        private bool _canPlayPause;
        private bool _canSkipPrevious;
        private bool _canSkipNext;
        private string _activeLyric = string.Empty;
        private string _nextLyric = string.Empty;
        private string _translatedLyric = string.Empty;
        private string _romanizedLyric = string.Empty;
        private string _secondaryLyric = string.Empty;
        private string _lastDisplayedLyric = string.Empty;

        /// <summary>歌词换行过渡在途：为真时快照轮询不发尺寸请求，改由过渡落屏帧发，保证容器跟随已落屏的内容。/ A lyric line transition is in flight: while true the snapshot poll withholds the size request and the transition's landing frame sends it instead, so the container follows content that is on screen.</summary>
        private bool _lyricTransitionPending;
        private long _lyricTransitionVersion;
        private string _pendingPrimaryLyric = string.Empty;
        private string _pendingSecondaryLyric = string.Empty;
        private string _lastSizeFingerprint = string.Empty;
        /// <summary>参与跑马灯的文本元素；没有任何一个在推进时计时器必须停止。/ Text elements taking part in the marquee; the timer must be stopped while none of them is advancing.</summary>
        private readonly List<MarqueeTextState> _marqueeTexts = [];
        private readonly DispatcherTimer _marqueeTimer;
        internal const double PreferredConnectedCapsuleLengthDip = 328;
        private double _minimumPrimaryLength = 120;
        private readonly DispatcherTimer _progressTimer;
        private readonly DispatcherTimer _hoverOpenTimer;
        private readonly DispatcherTimer _hoverCloseTimer;
        private readonly DispatcherTimer _hoverHideFallbackTimer;

        /// <summary>宿主传达的后台剪枝档位；控件只据此停表，不自行查询电源状态。/ The background prune level the host publishes; the control only stops timers from it and never queries the power state itself.</summary>
        private MemoryPruneLevel _backgroundPruneLevel = MemoryPruneLevel.None;
        private bool _isHostVisibilitySuspended;

        /// <summary>全屏游戏在前台时挂起装饰动画，另一个显示器可保留歌词进度。
        /// A foreground game suspends decoration, but lyrics may advance on a separate screen.</summary>
        private bool _isFullscreenGameFocused;
        private bool _gameOnOtherMonitor;

        /// <summary>兜底收起比退出动画多等的余量，确保正常动画回调先跑。/ Extra margin the fallback waits beyond the exit animation, so the normal animation callback runs first.</summary>
        private static readonly TimeSpan HoverHideFallbackMargin = TimeSpan.FromMilliseconds(150);
        private readonly DispatcherTimer _wheelTooltipTimer;
        private bool _wheelHintSuppressedByVolumeTransition;

        /// <summary>文字区（全局滚轮面之一）的滚轮提示；内容与封面那份由同一处写入。/ The wheel tooltip of the text region, one of the global wheel surfaces; its content is written from the same place as the artwork's.</summary>
        private readonly ToolTip _wheelTooltip;

        /// <summary>封面（另一个全局滚轮面）的滚轮提示；与文字区那份是两个实例、同一段内容，原因见构造函数。/ The wheel tooltip of the artwork, the other global wheel surface; a separate instance carrying the same text as the text region's, for the reason given in the constructor.</summary>
        private readonly ToolTip _artworkWheelTooltip;

        /// <summary>音符上的快速启动提示；与滚轮提示一样只改内容、不换实例。/ The quick-launch tooltip on the note; like the wheel tooltip its content changes while the instance stays put.</summary>
        private readonly ToolTip _quickLaunchTooltip;

        /// <summary>底部进度条悬停/拖拽跳转时的实时目标时间提示（mm:ss / mm:ss）。/ Live target-time tooltip shown above the cursor while hovering or scrubbing the bottom progress rail.</summary>
        private readonly ToolTip _progressSeekTooltip;
        private (CapsuleBackgroundMode Mode, int FrostedIntensity, int AlbumOpacity, string SolidColor, int SolidOpacity, bool RimLightEnabled, bool EfficiencyReflection, CapsuleInkMode Ink, string Hex, bool AlbumInk, bool SystemStyle)? _lastCapsuleStyleKey;
        private bool _isProgressRailHovered;
        private UIElement? _progressCapture;
        private bool _isProgressScrubbing;
        internal bool IsProgressScrubbing => _isProgressScrubbing;
        private double _progressScrubPreviewSeconds;
        private readonly PanelSeekConfirmation _capsuleSeek = new();

        /// <summary>
        /// 输出设备交互最近落在哪个入口上：悬停层的按钮，或静置层的同名小组件。
        ///
        /// 提示与菜单锚点都跟着它走。设备按钮现在有两个入口，而锚点只报一个矩形：写死悬停层那个按钮时，从静置层
        /// 小组件点开的菜单会锚在一个可能已经收起的元素上——`PointToScreen` 对不可见元素给出的位置会让菜单跑到
        /// 屏幕角落里。指针进入、滚轮与点击三条路径都会先更新它，因此取到的总是刚刚交互的那一个。
        /// Which entry the output-device interaction last landed on: the hover layer's button or the rest layer's widget of the same name.
        ///
        /// Both the tooltip and the menu anchor follow it. The device button now has two entries while an anchor reports a single rectangle:
        /// naming the hover layer's button outright would anchor a menu opened from the rest-layer widget on an element that may already be
        /// collapsed, and `PointToScreen` on an invisible element puts the menu in a corner of the screen. Pointer entry, the wheel, and the
        /// click all update it first, so what it holds is always the one just interacted with.
        /// </summary>
        private FrameworkElement _outputDeviceSurface;

        /// <summary>音量交互最近落在哪个入口上；语义与 <see cref="_outputDeviceSurface"/> 相同。/ Which entry the volume interaction last landed on; the same reasoning as <see cref="_outputDeviceSurface"/>.</summary>
        private FrameworkElement _volumeSurface;
        private WheelGestureSlot? _appliedWheelSlot;
        private bool _wheelResultShown;
        private long _peekFeedbackUntil;

        /// <summary>最近一次写入提示的滚轮结果；曲名随媒体变化的结果靠它重新读一次。/ The last wheel result written into the tooltip, used to re-read a title that follows the media.</summary>
        private WheelTooltipResult? _wheelResult;
        private MediaSnapshot _snapshot = MediaSnapshot.Disconnected;
        private bool _isTaskbarHoverVisible;
        private PlayerForegroundDecision? _adaptiveForegroundDecision;
        private TaskbarHoverPalette _taskbarHoverPalette = TaskbarHoverPalettePolicy.Resolve(Colors.White);
        private Color? _appliedTaskbarHoverForeground;
        private (bool IsDark, bool HighContrast)? _appliedWidgetChipState;
        private bool _isDarkAppearance = true;
        private IReadOnlyList<QuickLaunchEntry> _quickLaunchEntries = Array.Empty<QuickLaunchEntry>();
        private long _suppressSurfaceClickUntil;

        private const double TaskbarCoveredBlurRadius = 4;
        private const double TaskbarCoveredOpacity = 0.32;

        /// <summary>
        /// 最近一次几何算出的"静置层一个组件都不显示"。宿主据此把整条媒体栏隐藏：没有媒体又没有保留任何组件时，
        /// 这条媒体栏没有内容可显示，隐藏整条比留一段空白更合适。
        /// The most recent geometry verdict that the rest layer shows no component at all. The host hides the whole bar from it: with no media and
        /// nothing kept the bar has nothing to show, and hiding it beats leaving a blank strip.
        /// </summary>
        private bool _isRestLayerEmpty;
        private double _lastPrimaryLength;
        private double _lastTextLeft;
        private double _lastTextWidth;

        /// <summary>最近一次内容实测宽度（DIP）：由几何与尺寸请求路径共享，居中锚定与元数据排布按它计算；0 表示尚未测过。
        /// Latest measured content width, in DIP: shared by the geometry and size-request paths; centring anchoring and
        /// metadata layout read it. Zero means nothing has been measured yet.</summary>
        private double _measuredMediaTextWidth;
        private (string Primary, string Secondary, string Artist, bool LyricsVisible,
            FontFamily? PrimaryFontFamily, double PrimaryFontSize, double SecondaryFontSize, double ArtistFontSize,
            FontWeight PrimaryFontWeight, double PixelsPerDip, string Culture)? _measuredMediaTextKey;

        /// <summary>最近一次生效的居中锚定宽度（DIP）：跑马灯与文本元素的重放路径必须与主几何路径写入同一个宽度，
        /// 否则文本会在两次重排之间来回跳。0 表示尚未计算，退回面板当前宽度。
        /// Latest effective centred anchor width, in DIP: the marquee and text replay paths must write the same width as the main
        /// geometry pass, or the text would jump between relayouts. Zero means not computed yet; fall back to the panel's width.</summary>
        private double _lastAnchorWidth;

        /// <summary>
        /// Hide an empty taskbar capsule (horizontal or vertical) when nothing is enabled at rest or the taskbar cannot fit a complete item.
        /// </summary>
        public bool ShouldHideTaskbarWindow =>
            _currentMode == WindowMode.Taskbar &&
            _isRestLayerEmpty;

        /// <summary>
        /// 最近一次应用设置时频谱是否可见。宿主的频谱采样按它决定是否继续采集：静置层显隐的唯一判据在
        /// <see cref="TaskbarRestLayoutPolicy"/> 里（它还要看"没有媒体时保留哪些组件"），宿主 MUST NOT 自己再判一次。
        /// Whether the spectrum is visible as of the last settings application. The host decides whether to keep capturing from it: the only
        /// authority on rest-layer visibility is <see cref="TaskbarRestLayoutPolicy"/> (which also consults the "components kept without media"
        /// list), and the host MUST NOT judge that a second time.
        /// </summary>
        public bool IsSpectrumComponentVisible { get; private set; }

        /// <summary>
        /// 最近一次应用设置时性能组件是否可见。宿主的指标采样租约按它决定是否继续订阅：静置层显隐的唯一判据在
        /// <see cref="TaskbarRestLayoutPolicy"/> 里（它还要看"无媒体时保留哪些组件"），宿主 MUST NOT 自己再判一次。
        /// Whether the performance component is visible as of the last settings application. The host decides whether to keep its metric-sampling
        /// lease from it: the only authority on rest-layer visibility is <see cref="TaskbarRestLayoutPolicy"/> (which also consults the
        /// "components kept without media" list), and the host MUST NOT judge that a second time.
        /// </summary>
        public bool IsPerformanceComponentVisible { get; private set; }

        /// <summary>播放/暂停请求：参数是目标状态（true = 应当播放）。发绝对意图而不是盲切换——
        /// QQ 音乐的状态上报滞后可达 10 秒，盲切换在旧状态上会把动作做反。
        /// Play/pause request: the argument is the TARGET state (true = should be playing). An absolute intent is
        /// sent instead of a blind toggle — QQ Music's status reporting lags up to 10 s, and a blind toggle computed
        /// on the stale state inverts the action.</summary>
        internal Func<string, bool, Task<bool>>? RequestPlaybackAsync { get; set; }
        public event EventHandler? SkipPreviousRequested;
        public event EventHandler? SkipNextRequested;
        public event EventHandler? ActivateSourceRequested;
        internal event EventHandler<string>? CoverPlayerRequested;
        public event EventHandler? OpenFullPanelRequested;
        internal event EventHandler? OpenFullscreenLyricsRequested;

        /// <summary>
        /// 宿主提供的"这次点击应当被吞掉"查询。组合滚轮（按住鼠标左键或右键再滚动）松键时会合成一次点击，
        /// 用户按下组合键的意图只是滚轮，因此该点击必须被抑制；判定由全局鼠标钩子完成，控件只负责在点击入口询问。
        /// Host-supplied query for "this click has to be swallowed". Releasing the button after a chord wheel synthesizes a click
        /// while the user only meant to scroll, so it has to be suppressed; the global mouse hook makes that call and the control
        /// merely asks at its click entries.
        /// </summary>
        public Func<bool>? SuppressedClickSource { get; set; }
        public event EventHandler? OutputDeviceMenuRequested;
        public event EventHandler<PlayerSurfaceWheelEventArgs>? OutputDeviceWheelRequested;
        public event EventHandler? VolumeMenuRequested;
        public event EventHandler<PlayerSurfaceWheelEventArgs>? VolumeWheelRequested;
#pragma warning disable CS0067
        public event EventHandler? QuickLaunchMenuRequested;
#pragma warning restore CS0067
        public event EventHandler<PlayerSurfaceWheelEventArgs>? QuickLaunchWheelRequested;
        public event EventHandler? OpenTaskManagerRequested;
        public event EventHandler<PlayerSurfaceWheelEventArgs>? WheelRequested;
        public event EventHandler<MediaBarSizeRequestEventArgs>? DesiredSizeChanged;

        /// <summary>指针进入输出设备按钮，宿主应刷新该按钮提示。 / Pointer entered the output-device button; the host should refresh its tooltip.</summary>
        public event EventHandler? OutputDeviceInfoRequested;

        /// <summary>指针进入音量按钮，宿主应刷新该按钮提示。 / Pointer entered the volume button; the host should refresh its tooltip.</summary>
        public event EventHandler? VolumeInfoRequested;

        /// <summary>用户开始按住任务栏胶囊底部进度条准备拖拽跳转，宿主可预热底层进度条目标坐标。 / Raised when the user presses down on the bottom progress rail to begin scrubbing so the host can prewarm native seek geometry.</summary>
        public event EventHandler? ProgressSeekPrewarmRequested;

        /// <summary>用户在任务栏胶囊底部进度条点击或拖拽跳转播放位置（单位：秒）。 / Raised when the user clicks or drags on the bottom progress rail to seek playback (in seconds).</summary>
        public event EventHandler<double>? ProgressSeekRequested;

        /// <summary>当前横向任务栏悬停层和固定组件所需的最小长度。 / Current minimum length required by the horizontal taskbar hover layer and fixed components.</summary>
        public double MinimumPrimaryLength => _minimumPrimaryLength;

        private double _measuredArtworkFootprint;
        private bool _measuredArtworkAtEdge;
        private int ArtworkScale => _isConnected ? SettingsManager.Current.TaskbarExperience.CapsuleArtworkScalePercent : 100;
        private bool _measuredArtworkTrailing;
        private bool EqualArtworkInsets => UseRoundedCover && SettingsManager.Current.TaskbarExperience.Shape != CapsuleShape.Pill;

        internal double CornerMinimumPrimaryLength(double availableHeightDip)
        {
            var settings = SettingsManager.Current;
            if (!settings.TaskbarExperience.FillCornerHeight)
                availableHeightDip = Math.Min(availableHeightDip, TaskbarHorizontalLayout.HeightDip *
                    Math.Clamp(settings.LayoutThicknessScalePercent, 70, 125) / 100d);
            double border = _isConnected && settings.TaskbarExperience.ShowCornerBackground
                ? TaskbarVerticalLayout.ConnectedBorderDip : 0;
            return TaskbarRestMetrics.CornerMinimum(_minimumPrimaryLength, _measuredArtworkFootprint, availableHeightDip,
                ArtworkScale, _measuredArtworkAtEdge, EqualArtworkInsets, border, _measuredArtworkTrailing);
        }

        /// <summary>
        /// 返回当前可见文字表面的物理屏幕像素矩形，供宿主采样实际背景。
        /// Returns the physical screen-pixel rectangle of the visible text surface for host background sampling.
        /// </summary>
        /// <remarks>
        /// 频谱表面刻意不参与采样：它自己就画在这个矩形里，而频谱取的是同一个自动前景，把画着前景色的区域喂回策略会形成
        /// 自反馈（亮背景下按白色频谱采样，样本中位数被抬高，决定就会一直停在白色）。性能块参与采样是因为它的底色几乎透明，
        /// 采样到的仍是它背后的实际背景。
        /// The spectrum surface deliberately stays out of the sample: the bars are painted inside that very rectangle and the
        /// spectrum takes the same automatic foreground, so feeding a region covered in the foreground colour back into the
        /// policy would close a feedback loop (sampling white bars over a bright background lifts the median and pins the
        /// decision to white). The performance chip does participate because its background is almost transparent, so the
        /// samples still read the real background behind it.
        /// </remarks>
        public bool TryGetForegroundSampleBounds(out Int32Rect bounds)
        {
            bounds = Int32Rect.Empty;
            if (_isTaskbarHoverVisible)
            {
                return false;
            }

            try
            {
                var regions = new List<Int32Rect>();
                if (_isConnected && TryGetPhysicalBounds(SongInfoSurface, out var mediaBounds))
                    regions.Add(mediaBounds);
                if (TaskbarPerformanceSurface.IsVisible && TryGetPhysicalBounds(TaskbarPerformanceSurface, out var metricBounds))
                    regions.Add(metricBounds);
                if (regions.Count == 0)
                    return false;
                var left = regions.Min(region => region.X);
                var top = regions.Min(region => region.Y);
                var right = regions.Max(region => region.X + region.Width);
                var bottom = regions.Max(region => region.Y + region.Height);
                bounds = new Int32Rect(left, top, right - left, bottom - top);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        private static bool TryGetPhysicalBounds(FrameworkElement element, out Int32Rect bounds)
        {
            bounds = Int32Rect.Empty;
            if (!element.IsVisible || element.ActualWidth <= 1 || element.ActualHeight <= 1 || PresentationSource.FromVisual(element) is null)
                return false;
            var box = GetScreenBounds(element);
            if (box.Right - box.Left <= 1 || box.Bottom - box.Top <= 1) return false;
            bounds = new Int32Rect(box.Left, box.Top, box.Right - box.Left, box.Bottom - box.Top);
            return true;
        }

        public void ApplyQuickLaunchEntries(IReadOnlyList<QuickLaunchEntry> entries)
        {
            _quickLaunchEntries = entries.ToArray();
            RefreshIdleArtworkTooltip();
        }

        /// <summary>
        /// 按任务栏停靠边缘调整控件气泡提示与顶部任务栏完整层入口的方向，避免侧边或顶部任务栏提示裁切。
        /// Adjusts control tooltip placement and top-edge direct handle alignment for the active taskbar edge so side and top taskbars open inward.
        /// </summary>
        public void ApplyTaskbarEdge(TaskbarEdge edge)
        {
            _taskbarEdge = edge;
            var placement = edge switch
            {
                TaskbarEdge.Left => System.Windows.Controls.Primitives.PlacementMode.Right,
                TaskbarEdge.Right => System.Windows.Controls.Primitives.PlacementMode.Left,
                TaskbarEdge.Top => System.Windows.Controls.Primitives.PlacementMode.Bottom,
                _ => System.Windows.Controls.Primitives.PlacementMode.Top
            };
            _wheelTooltip.Placement = placement;
            _artworkWheelTooltip.Placement = placement;
            _quickLaunchTooltip.Placement = placement;
            if (_currentMode == WindowMode.Taskbar && !_isVertical)
            {
                TaskbarFullPanelHandle.VerticalAlignment = TaskbarDirectFullPanelHandle.VerticalAlignment =
                    edge == TaskbarEdge.Top ? VerticalAlignment.Bottom : VerticalAlignment.Top;
                TaskbarFullPanelHandle.Margin = edge == TaskbarEdge.Top ? new Thickness(0, 0, 0, -5) : new Thickness(0, -5, 0, 0);
                System.Windows.Controls.Panel.SetZIndex(TaskbarDirectFullPanelHandle, edge == TaskbarEdge.Top ? 9 : 7);
            }
        }

        private bool _compactVerticalCover;
        internal double VerticalFullTextHeightDip { get; private set; }
        internal double VerticalPrimaryTextHeightDip { get; private set; }
        private bool IsCompactVerticalPureCover => _currentMode == WindowMode.Taskbar && _isVertical && _compactVerticalCover;

        internal string? CompactVerticalLyric =>
            IsCompactVerticalPureCover && _isConnected && SettingsManager.Current.LyricsEnabled ? _activeLyric : null;

        private string BuildCompactVerticalTrackTooltip()
        {
            var title = _actualTitle?.Trim() ?? string.Empty;
            var artist = _actualArtist?.Trim() ?? string.Empty;
            var trackLine = string.IsNullOrEmpty(title)
                ? artist
                : string.IsNullOrEmpty(artist) || string.Equals(title, artist, StringComparison.OrdinalIgnoreCase)
                    ? title
                    : $"{title} · {artist}";
            var lyric = SettingsManager.Current.LyricsEnabled ? (_activeLyric?.Trim() ?? string.Empty) : string.Empty;
            if (!string.IsNullOrEmpty(lyric) && !string.IsNullOrEmpty(trackLine))
                return $"{lyric}\n{trackLine}";
            return !string.IsNullOrEmpty(lyric) ? lyric : trackLine;
        }

        private void RefreshCompactVerticalTooltip()
        {
            if (!_isConnected || !IsCompactVerticalPureCover)
                return;

            var text = SettingsManager.Current.Interaction.HideCapsuleTrackPreview
                ? string.Empty : BuildCompactVerticalTrackTooltip();
            bool enabled = !SuppressWheelHintForVolume && !string.IsNullOrWhiteSpace(text);
            // In the narrow vertical layout this owner describes the track, not the wheel.
            SetTooltipOwnerEnabled(SongImageBorder, _artworkWheelTooltip, enabled);
            if (_artworkWheelTooltip.Content as string != text)
                _artworkWheelTooltip.Content = text;
        }

        private void UpdateVerticalPauseBadge()
        {
            bool shouldShow = _isConnected && !BelievedPlaying && IsCompactVerticalPureCover;
            if (!shouldShow)
            {
                if (_verticalPauseBadge is not null)
                    _verticalPauseBadge.Visibility = Visibility.Collapsed;
                return;
            }

            if (_verticalPauseBadge is null && SongImageBorder.Child is Grid hostGrid)
            {
                var bars = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var leftBar = new Border
                {
                    Width = 2.4,
                    Height = 7.5,
                    CornerRadius = new CornerRadius(1.2),
                    Background = Brushes.White,
                    Margin = new Thickness(0, 0, 2.2, 0)
                };
                var rightBar = new Border
                {
                    Width = 2.4,
                    Height = 7.5,
                    CornerRadius = new CornerRadius(1.2),
                    Background = Brushes.White
                };
                bars.Children.Add(leftBar);
                bars.Children.Add(rightBar);
                _verticalPauseBadge = new Border
                {
                    Width = 16,
                    Height = 16,
                    CornerRadius = new CornerRadius(8),
                    Background = new SolidColorBrush(Color.FromArgb(186, 12, 14, 18)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(110, 255, 255, 255)),
                    BorderThickness = new Thickness(0.8),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false,
                    Child = bars
                };
                hostGrid.Children.Add(_verticalPauseBadge);
            }

            if (_verticalPauseBadge is not null)
            {
                double discSize = SongImageBorder.Width > 0 ? SongImageBorder.Width : 28;
                double badgeSize = Math.Clamp(discSize * 0.44, 13, 18);
                _verticalPauseBadge.Width = badgeSize;
                _verticalPauseBadge.Height = badgeSize;
                _verticalPauseBadge.CornerRadius = new CornerRadius(badgeSize / 2.0);
                _verticalPauseBadge.Visibility = Visibility.Visible;
            }
        }

        /// <summary>更新音符的快速启动预览提示。 / Updates the note tooltip with the quick-launch preview.</summary>
        // 文案在指针悬停的这一刻取：控件是可复用的，拿不到依赖注入，而宿主每次悬停都会重新调用这里，
        // 因此语言变化后提示自然跟着变，不需要控件自己订阅语言事件。
        // 提示只改**同一个 ToolTip 实例的内容**，并在这里重新打开气泡：给 SongImageBorder.ToolTip 直接赋字符串会先关掉
        // 已经打开的气泡，而滚轮停下之后指针不会移动，于是"滚一下看候选"的提示根本不会出现（这正是"快速启动没有提示"的原因）。
        // 实现与整条媒体栏的滚轮提示一致。
        // The text is read at the moment the pointer hovers: the control is reusable and receives no dependency injection, and
        // the host calls this again on every hover, so the tooltip follows a language change on its own without the control
        // subscribing to any language event.
        // Only the **content of one ToolTip instance** changes, and the bubble is reopened here: assigning a string straight to
        // SongImageBorder.ToolTip first closes the bubble that is already open, and since the pointer does not move after the wheel stops, the
        // "scroll once and see the candidate" tooltip never appeared at all — which is exactly why quick launch felt like it had no tooltip.
        // This matches the wheel tooltip used for the rest of the bar.
        public void SetQuickLaunchPreview(QuickLaunchEntry entry)
        {
            var text = WheelTooltipPolicy.BuildQuickLaunchPreview(entry.DisplayName);
            if (_quickLaunchTooltip.Content as string != text)
            {
                _quickLaunchTooltip.Content = text;
            }

            ReassertQuickLaunchTooltip();
        }

        /// <summary>
        /// 指针仍在音符上时重新打开快速启动提示气泡。
        ///
        /// 指针不动就没有新的鼠标事件，气泡在内容改写或鼠标按下之后不会自己回来；滚轮预览因此必须每次主动重申一次。
        /// Reopens the quick-launch bubble while the pointer is still over the note.
        ///
        /// A stationary pointer produces no new mouse events, so the bubble does not come back by itself after its content is rewritten or a mouse
        /// button is pressed; a wheel preview therefore has to re-assert it on every step.
        /// </summary>
        private void ReassertQuickLaunchTooltip()
        {
            if (!SongImageBorder.IsMouseOver)
            {
                return;
            }

            _quickLaunchTooltip.PlacementTarget = SongImageBorder;
            if (!_quickLaunchTooltip.IsOpen)
            {
                _quickLaunchTooltip.IsOpen = true;
            }
        }

        /// <summary>
        /// 刷新整条媒体栏的滚轮提示。悬停时说明当前绑定的滚轮动作，按住组合键后换成组合滚轮的动作，
        /// 滚动之后由 <see cref="SetWheelResult"/> 换成刚刚发生的结果。
        /// Refreshes the whole bar's wheel tooltip. While hovering it states the bound wheel action, switches to the chord wheel's
        /// action once the modifier is held, and after a scroll <see cref="SetWheelResult"/> replaces it with the result.
        /// </summary>
        public void RefreshWheelTooltip()
        {
            var canShow = CanShowWheelHint;
            SetTooltipOwnerEnabled(SongInfoStackPanel, _wheelTooltip, canShow);
            if (_isConnected && IsCompactVerticalPureCover)
            {
                RefreshCompactVerticalTooltip();
                return;
            }

            if (_isConnected)
                SetTooltipOwnerEnabled(SongImageBorder, _artworkWheelTooltip, canShow);
            else
                SetTooltipOwnerEnabled(SongImageBorder, _quickLaunchTooltip, true);
            if (!canShow)
                return;

            var slot = ChordWheelHeld ? WheelGestureSlot.Chord : WheelGestureSlot.Primary;
            // 刚滚过的结果要留在屏幕上：只有按键状态真正变了（用户准备用另一个槽位）或指针重新进入时才换回提示。
            // The result of the last scroll stays on screen: the hint only returns once the modifier state actually changed (the user
            // is preparing the other slot) or the pointer re-enters the bar.
            if (_wheelResultShown && slot == _appliedWheelSlot)
                return;

            _appliedWheelSlot = slot;
            _wheelResultShown = false;
            var settings = SettingsManager.Current.Interaction.Normalize();
            SetWheelTooltipText(WheelTooltipPolicy.BuildHint(
                slot,
                settings.Modifier,
                WheelTooltipPolicy.BuildActionName(
                    slot == WheelGestureSlot.Chord ? settings.ChordWheelAction : settings.PrimaryWheelAction)));
        }

        /// <summary>把最近一次滚轮动作的结果写入提示。/ Writes the result of the most recent wheel action into the tooltip.</summary>
        /// <param name="result">滚轮手势结果。/ Wheel gesture result.</param>
        public void SetWheelResult(WheelTooltipResult result)
        {
            if (!CanShowWheelHint)
                return;

            _appliedWheelSlot = ChordWheelHeld ? WheelGestureSlot.Chord : WheelGestureSlot.Primary;
            _wheelResultShown = true;
            _peekFeedbackUntil = Environment.TickCount64 + PreviewFeedback.DurationMs;
            _wheelResult = result;
            SetWheelTooltipText(WheelTooltipPolicy.BuildResult(result.ActionName, result.Detail));
        }

        /// <summary>
        /// 曲名会随后续快照变化的结果（切歌）在轮询里重新读一次：切歌是异步的，滚动的那一刻会话还没换，
        /// 因此提示要先显示当时的结果，等新会话到达后再改写成真正的曲名。
        /// A result whose title follows later snapshots — a skip — is re-read on every poll: the skip is asynchronous and the session has not
        /// switched yet when the wheel is turned, so the tooltip shows the result right away and rewrites it with the real title once the new
        /// session arrives.
        /// </summary>
        private void RefreshWheelResultDetail()
        {
            if (_wheelResult is not { DetailFollowsMedia: true } result)
            {
                return;
            }

            var title = string.IsNullOrWhiteSpace(_snapshot.Title) ? null : _snapshot.Title;
            if (string.Equals(result.Detail, title, StringComparison.Ordinal))
            {
                return;
            }

            _wheelResult = result with { Detail = title };
            SetWheelTooltipText(WheelTooltipPolicy.BuildResult(result.ActionName, title));
        }

        private static bool IsShiftKeyDown() =>
            GlobalWheelGesturePolicy.IsShiftHeld(
                Keyboard.Modifiers.HasFlag(ModifierKeys.Shift),
                (NativeMethods.GetAsyncKeyState(NativeMethods.VK_SHIFT) & 0x8000) != 0);

        /// <summary>
        /// 当前是否按住了共用组合键。组合键可能是 Shift，也可能是鼠标左键或右键；任务栏窗口永远不激活、收不到键盘事件，
        /// 因此 Shift 合并读取 WPF 线程键盘态与 Win32 异步物理按键态，判定规则本身与托盘共用一处。
        /// Whether the shared chord key is currently held. It can be Shift, the left button, or the right button; the taskbar window
        /// never activates and therefore receives no key events, so Shift reads both WPF's keyboard state and Win32 async key state
        /// while the rule itself is shared with the tray.
        /// </summary>
        private bool ChordWheelHeld => GlobalWheelGesturePolicy.IsChordHeld(
            SettingsManager.Current.Interaction,
            IsShiftKeyDown(),
            Mouse.LeftButton == MouseButtonState.Pressed,
            Mouse.RightButton == MouseButtonState.Pressed);

        /// <summary>
        /// 把滚轮提示写进两个全局滚轮面（文字区与封面）。
        ///
        /// 提示里只有手势本身：悬停时说明"滚轮现在会做什么"，滚动后换成刚刚发生的结果。曲名与歌手 MUST NOT 再跟着挂在这里——
        /// 它们会随指针落在媒体栏任何一处而出现，而"把整首歌的信息看全"是完整层的职责（那里的标题不再被省略）。
        /// Writes the wheel hint into both global wheel surfaces (the text region and the artwork).
        ///
        /// The hint carries the gesture alone: what the wheel does while hovering, and the result that just happened after a scroll.
        /// The title and the artist MUST NOT ride along any more — they used to appear wherever the pointer landed on the bar, while
        /// showing the whole track is the full panel's job (its title is no longer trimmed there).
        /// </summary>
        private void SetWheelTooltipText(string text)
        {
            if (!CanShowWheelHint)
                return;

            // 只改 ToolTip 实例的内容：更改 ToolTip 属性本身会先关掉已打开的气泡，而这里恰恰要求
            // "滚一下就看到结果"——内容变化会立刻反映在已经显示出来的气泡上。
            // Only the content of the ToolTip instances changes: reassigning the ToolTip property would first close the open bubble,
            // while what is wanted here is exactly "scroll once and see the result" — a content change shows up in the bubble that is
            // already on screen.
            if (_wheelTooltip.Content as string != text)
                _wheelTooltip.Content = text;
            if (_artworkWheelTooltip.Content as string != text)
                _artworkWheelTooltip.Content = text;

            ReassertChordWheelTooltip();
        }

        /// <summary>
        /// 组合键是鼠标左键或右键时，按下那一刻会先关掉已经打开的气泡（点击等于"用户要操作了"），
        /// 于是"按住组合键后提示立刻消失、按住滚动也不再出现"。这里在组合键按住期间重新打开气泡，
        /// 并在每次内容变化与每次轮询时重申一次，直到指针离开。
        /// When the chord key is a mouse button, pressing it closes the bubble that was already open (a click means the user is about
        /// to act), which is why the hint vanished the moment the key was held and never came back while scrolling with it. This
        /// reopens the bubble while the chord is held and re-asserts it on every content change and every poll tick, until the pointer
        /// leaves.
        /// </summary>
        private void ReassertChordWheelTooltip()
        {
            if (CardPeekVisible || !CanShowWheelHint || !ChordWheelHeld || ResolveGlobalWheelSurface() is not { } surface)
                return;

            surface.Tooltip.PlacementTarget = surface.Surface;
            if (!surface.Tooltip.IsOpen)
                surface.Tooltip.IsOpen = true;
        }

        private bool SuppressWheelHintForVolume => _wheelHintSuppressedByVolumeTransition || IsVolumeWaterActive;

        private bool CanShowWheelHint => _isConnected && !IsCompactVerticalPureCover &&
            !SettingsManager.Current.Interaction.DisableWheelHints && !SuppressWheelHintForVolume;

        private static void SetTooltipOwnerEnabled(FrameworkElement owner, ToolTip tooltip, bool enabled)
        {
            // WPF opens automatic tips using the attached property on the owner, not ToolTip.IsEnabled.
            // An already-open or manually opened popup also needs an explicit close.
            if (ToolTipService.GetIsEnabled(owner) != enabled)
                ToolTipService.SetIsEnabled(owner, enabled);
            if (!enabled && tooltip.IsOpen)
                tooltip.IsOpen = false;
        }

        private static void GuardTooltipOwnerOpening(object sender, ToolTipEventArgs e)
        {
            // The WPF input service can queue a hover before the user switches it off, and does not
            // re-read the attached owner flag when promoting the queued tooltip after its delay.
            if (sender is DependencyObject owner && !ToolTipService.GetIsEnabled(owner))
                e.Handled = true;
        }

        private void OnWheelHintSettingsChanged(object? sender, EventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                    Dispatcher.InvokeAsync(() => OnWheelHintSettingsChanged(sender, e));
                return;
            }

            if (!IsLoaded) return;
            _pressedSurface = null;
            _appliedWheelSlot = null;
            _wheelResultShown = false;
            _wheelResult = null;
            RefreshWheelTooltip();
            if (CanShowWheelHint && ResolveGlobalWheelSurface() is not null)
                _wheelTooltipTimer.Start();
            else
                _wheelTooltipTimer.Stop();
        }

        /// <summary>收起两个全局滚轮提示的气泡；手动重申过的气泡不会自己关。/ Closes both global wheel bubbles, since one re-asserted by hand does not close itself.</summary>
        private void CloseWheelTooltips()
        {
            _wheelTooltip.IsOpen = false;
            _artworkWheelTooltip.IsOpen = false;
        }

        /// <summary>
        /// 指针是否占据文字区。悬停层与"完整层细杠"都盖在文字区上（它们只覆盖这一块，也只为这一块服务），
        /// 因此悬停它们时指针算在同一处，滚轮手势与提示照旧成立。
        /// Whether the pointer occupies the text region. The hover layer and the thin full-panel handle both sit on top of that region
        /// (they cover it and serve nothing else), so hovering them counts as the same place and the wheel gesture and its hint still hold.
        /// </summary>
        private bool IsTextSurfaceHovered =>
            SongInfoStackPanel.IsMouseOver || HoverRevealHost.IsMouseOver || TaskbarDirectFullPanelHandle.IsMouseOver;

        internal bool IsCardPullTarget(DependencyObject? source, bool includeCover)
        {
            // A press can start in the gaps between cover, text and meter. Hover previews
            // stay confined to the text, and controls keep their own click/seek behavior.
            if (!includeCover && IsCompactVerticalPureCover && SurfaceOf(source) == SongImageBorder) return true;
            if (IsNonDraggableControl(source) || (includeCover && IsPerformanceComponentClick(source))) return false;
            while (source is not null && source != this)
            {
                if (source == SongInfoStackPanel || source == HoverRevealHost ||
                    (includeCover && source == MainBorder) ||
                    (includeCover && source == SongImageBorder)) return true;
                source = AFMediaBar.Classes.Utils.WindowHelper.GetInputParent(source);
            }
            return false;
        }

        internal bool CardPeekVisible { get; private set; }
        internal PreviewFeedback CardPeekFeedback
        {
            get
            {
                if (!CanShowWheelHint || !_wheelResultShown || Environment.TickCount64 >= _peekFeedbackUntil)
                    return default;
                PreviewVolume? volume = _wheelResult is { VolumePercent: int level }
                    ? new PreviewVolume(level, Modifier: _appliedWheelSlot == WheelGestureSlot.Chord
                        ? SettingsManager.Current.Interaction.Normalize().Modifier : null)
                    : null;
                return new PreviewFeedback(_wheelTooltip.Content as string, volume, _peekFeedbackUntil);
            }
        }

        internal void SetCardPeekVisible(bool visible)
        {
            CardPeekVisible = visible;
            if (visible) CloseWheelTooltips();
        }

        /// <summary>
        /// 指针当前所在的全局滚轮面，以及这个面自己的提示实例；指针不在任何一个面上时为 null。
        ///
        /// 全局滚轮手势只落在封面与文字区：频谱、性能块、输出设备/音量按钮与无媒体时的音符各自有自己的交互（或将来会有），
        /// 而目前还没有专属交互的组件也 MUST NOT 落回全局手势——落在频谱上滚一下却切歌，是"组件没有自己的语义"这件事
        /// 唯一会伤到用户的表现。以后哪个组件有了自己的滚轮，就在这里为它加一条，而不是把根上的老行为改回来。
        /// The global wheel surface the pointer is on, together with that surface's own tooltip instance, or null when the pointer is on
        /// none of them.
        ///
        /// The global wheel gesture lands on the artwork and the text region only: the spectrum, the performance chip, the
        /// output-device/volume buttons, and the note without media each have interactions of their own (or will), and a component
        /// without one MUST NOT fall back to the global gesture either — scrolling over the spectrum and skipping a track is the one
        /// way "this component has no semantics of its own" hurts the user. A component that later gains a wheel of its own gets an
        /// entry here rather than an old behaviour restored on the root.
        /// </summary>
        private (FrameworkElement Surface, ToolTip Tooltip)? ResolveGlobalWheelSurface()
        {
            if (_isConnected && SongImageBorder.IsMouseOver)
                return (SongImageBorder, _artworkWheelTooltip);
            return IsTextSurfaceHovered ? (SongInfoStackPanel, _wheelTooltip) : null;
        }

        /// <summary>
        /// 封面当前挂哪一个提示：有媒体时是全局滚轮提示，没有媒体时是快速启动预览。
        ///
        /// 无媒体时这个元素画的是快速启动小音符，它的滚轮是"挑播放器"而不是播放器的上一首/下一首，因此 MUST NOT 留着全局滚轮提示：
        /// 一句话说"上一首/下一首"、滚起来却在挑播放器，是这类提示最容易骗人的地方。换实例会先关掉已经打开的气泡
        /// （见 SetQuickLaunchPreview），所以两个实例都显式收起一次，并且只在归属真的变化时才写 ToolTip。
        /// Which tooltip the artwork carries: the global wheel hint while there is media, and the quick-launch preview while there is none.
        ///
        /// Without media this element draws the quick-launch note, whose wheel picks a player rather than skipping tracks, so it MUST NOT
        /// keep the global hint: saying "previous/next" while the wheel picks a player is exactly how such a hint misleads. Reassigning the
        /// property closes the bubble that is open (see SetQuickLaunchPreview), so both instances are closed explicitly and the property is
        /// written only when the owner really changes.
        /// </summary>
        private void ApplyArtworkTooltipOwner()
        {
            var owner = _isConnected ? _artworkWheelTooltip : _quickLaunchTooltip;
            if (!ReferenceEquals(SongImageBorder.ToolTip, owner))
            {
                CloseWheelTooltips();
                _quickLaunchTooltip.IsOpen = false;
                SongImageBorder.ToolTip = owner;
            }

            // 换过来的实例可能还没有内容（从来没有人滚动过），而提示是按悬停自动打开的：先写一次当前提示，
            // 否则悬停封面会先弹出一个空气泡；无媒体且快速启动为空时也要提示点击可打开待机卡片。
            // The instance just swapped in may still be empty when nobody has scrolled yet, and the tooltip opens by itself on hover:
            // writing the current hint once keeps hovering the artwork from popping an empty bubble, and idle mode explains what clicking opens.
            RefreshWheelTooltip();
            if (!_isConnected)
                RefreshIdleArtworkTooltip();
        }

        private AudioDeviceOption? _previewDevice;
        private int? _previewVolume;

        private void RefreshTranslatedTooltips(object? sender, EventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.InvokeAsync(() => RefreshTranslatedTooltips(null, EventArgs.Empty));
                return;
            }
            RefreshIdleArtworkTooltip();
            RefreshFavoritePresentation();
            if (_outputDeviceSurface.ToolTip != null)
                _outputDeviceSurface.ToolTip = AudioTooltipPolicy.BuildOutputDevice(_previewDevice);
            if (_volumeSurface.ToolTip != null)
            {
                if (_previewVolume is { } volume) SetVolumePreview(volume);
                else SetVolumeUnavailable();
            }
        }

        private void RefreshIdleArtworkTooltip()
        {
            if (_isConnected)
                return;

            var idleTip = Translations.Get("Taskbar.Idle.Tooltip");
            if (_quickLaunchTooltip.Content as string != idleTip)
                _quickLaunchTooltip.Content = idleTip;
        }

        /// <summary>
        /// 指针移动时维护滚轮提示的轮询：只在指针位于全局滚轮面上时运行，一离开那两个面就立刻停表并收起气泡。
        ///
        /// 轮询只做一件事：按键状态变了就把提示换到那个槽位，因为"按住 Shift 不动鼠标"不会产生任何鼠标事件。指针离开后
        /// 第一个 tick 就会自停。
        /// Maintains the wheel-tooltip poll as the pointer moves: it runs only while the pointer is on a global wheel surface, and stops the
        /// timer and closes the bubble the moment the pointer leaves those two surfaces.
        ///
        /// The poll does one thing: switch the hint to the slot whose modifier just changed, because "hold Shift without moving the mouse"
        /// produces no mouse event at all. It also stops itself on the first tick after the pointer leaves.
        /// </summary>
        private void InteractionSurface_MouseMove(object sender, MouseEventArgs e)
        {
            if (!CanShowWheelHint)
            {
                _wheelTooltipTimer.Stop();
                return;
            }

            if (ResolveGlobalWheelSurface() is null)
            {
                // 频谱、性能块、快速启动音符与媒体栏的空白处都不参与全局滚轮：立刻收干净，不等到下一个 tick。
                // The spectrum, the performance chip, the quick-launch note, and the bar's blank areas take no part in the global wheel:
                // everything is cleaned up right away instead of on the next tick.
                _wheelTooltipTimer.Stop();
                CloseWheelTooltips();
                return;
            }

            if (!_wheelTooltipTimer.IsEnabled)
            {
                // 重新进入时先忘掉上一次的结果，否则会带着旧结果显示给用户。
                // Forget the previous result on re-entry, otherwise the user is shown a stale one.
                _appliedWheelSlot = null;
                _wheelResultShown = false;
                RefreshWheelTooltip();
                _wheelTooltipTimer.Start();
            }
        }

        private void AdvanceWheelTooltip()
        {
            if (!CanShowWheelHint)
            {
                _wheelTooltipTimer.Stop();
                return;
            }

            if (ResolveGlobalWheelSurface() is null)
            {
                _wheelTooltipTimer.Stop();
                CloseWheelTooltips();
                return;
            }

            RefreshWheelResultDetail();
            RefreshWheelTooltip();
            // 组合键按住期间每一次轮询都重申气泡：指针不动时不会有鼠标事件，而按下鼠标键本身会把气泡关掉。
            // Every poll tick re-asserts the bubble while the chord is held: a stationary pointer produces no mouse events, and pressing
            // a mouse button itself closes the bubble.
            ReassertChordWheelTooltip();
        }

        /// <summary>
        /// 刷新输出设备按钮提示；文本与托盘图标提示来自同一策略，指针悬停与滚轮预览都经过这里。
        /// 提示写在最近交互的那个入口上（悬停层按钮或静置层小组件），因此从静置层滚轮预览时提示就出现在指针下面。
        /// Refreshes the output-device button tooltip; the text comes from the same policy as the tray icon tooltip, and both hover and wheel
        /// previews go through it. The tooltip lands on the entry last interacted with (the hover-layer button or the rest-layer widget), so a
        /// preview from a rest-layer wheel appears under the pointer.
        /// </summary>
        public void SetOutputDevicePreview(AudioDeviceOption device) =>
            _outputDeviceSurface.ToolTip = AudioTooltipPolicy.BuildOutputDevice(_previewDevice = device);

        /// <summary>提示当前没有可用输出设备。 / Indicates that no output device is available.</summary>
        public void SetOutputDeviceUnavailable() =>
            _outputDeviceSurface.ToolTip = AudioTooltipPolicy.BuildOutputDevice(_previewDevice = null);

        /// <summary>
        /// 刷新音量按钮提示；滚轮预览的候选值也走这里，因此提示总是先于延迟应用更新。
        /// Refreshes the volume button tooltip; wheel-preview candidates go through it too, so the tooltip always updates
        /// before the deferred apply.
        /// </summary>
        public void SetVolumePreview(int volume)
        {
            // 音量可读但媒体快照暂时没有来源名时给出通用标签，而不是谎报“不可用”。
            // When the volume is readable but the media snapshot has no source name yet, use a generic label instead of
            // reporting the value as unavailable.
            var sourceName = string.IsNullOrWhiteSpace(_snapshot.SourceName)
                ? Translations.Get("Panel.Volume.CurrentMedia")
                : _snapshot.SourceName;
            _previewVolume = volume;
            _volumeSurface.ToolTip = AudioTooltipPolicy.BuildMediaVolume(sourceName, volume);
        }

        /// <summary>提示当前媒体没有可匹配音频会话。 / Indicates that the current media has no matching audio session.</summary>
        public void SetVolumeUnavailable() =>
            _volumeSurface.ToolTip = AudioTooltipPolicy.BuildMediaVolume(null, _previewVolume = null);

        /// <summary>返回快速启动菜单的物理屏幕锚点。 / Returns the physical screen anchor for the quick-launch menu.</summary>
        public TrayIconBounds GetQuickLaunchAnchor() => GetScreenBounds(SongImageBorder);

        /// <summary>返回输出设备菜单的物理屏幕锚点，取自最近交互的那个设备入口。 / Returns the physical screen anchor for the output-device menu, taken from the device entry last interacted with.</summary>
        public TrayIconBounds GetOutputDeviceAnchor() => GetScreenBounds(_outputDeviceSurface);

        /// <summary>返回音量菜单的物理屏幕锚点，取自最近交互的那个音量入口。 / Returns the physical screen anchor for the volume menu, taken from the volume entry last interacted with.</summary>
        public TrayIconBounds GetVolumeAnchor() => GetScreenBounds(_volumeSurface);

        internal static TrayIconBounds GetScreenBounds(FrameworkElement element)
        {
            if (element.ActualWidth <= 0 || element.ActualHeight <= 0 || PresentationSource.FromVisual(element) is null)
                return default;
            try
            {
                var a = element.PointToScreen(default);
                var b = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
                if (!double.IsFinite(a.X) || !double.IsFinite(a.Y) || !double.IsFinite(b.X) || !double.IsFinite(b.Y))
                    return default;
                return new((int)Math.Round(Math.Min(a.X, b.X)), (int)Math.Round(Math.Min(a.Y, b.Y)),
                    (int)Math.Round(Math.Max(a.X, b.X)), (int)Math.Round(Math.Max(a.Y, b.Y)));
            }
            catch (InvalidOperationException) { return default; }
        }

        public void ApplyPerformanceText(string text, bool canOpenTaskManager)
        {
            TaskbarPerformanceText.Text = text;
            var cursor = canOpenTaskManager ? Cursors.Hand : Cursors.Arrow;
            TaskbarPerformanceSurface.Cursor = cursor;
            TaskbarPerformanceHoverSurface.Cursor = cursor;
        }

        /// <summary>
        /// 判断一次命中的元素是否位于性能组件内部。宿主的拖动逻辑按「左键按下是否落在媒体动作上」决定要不要开始拖动，
        /// 而性能组件本身不是媒体动作，因此它必须能单独被识别出来。
        /// Reports whether a hit element lies inside the performance component. The host's drag logic decides whether to start
        /// a drag from whether the press landed on a media action, and the performance component is deliberately not one, so it
        /// has to be recognisable on its own.
        /// </summary>
        /// <param name="source">鼠标事件给出的原始命中元素。/ Original hit element reported by the mouse event.</param>
        public bool IsPerformanceComponentClick(DependencyObject? source)
        {
            while (source is not null)
            {
                if (ReferenceEquals(source, TaskbarPerformanceSurface) ||
                    ReferenceEquals(source, TaskbarPerformanceHoverSurface))
                {
                    return true;
                }

                source = AFMediaBar.Classes.Utils.WindowHelper.GetInputParent(source);
            }

            return false;
        }

        /// <summary>
        /// 判断一次命中是否落在按钮或独立音频控件上（封面与文字区在未锁定时允许按住拖动，短按仍触发原有点击动作）。
        /// Reports whether a hit landed on a non-draggable button or audio widget (artwork and text stay draggable when unlocked while short clicks still trigger their bound actions).
        /// </summary>
        public bool IsNonDraggableControl(DependencyObject? source)
        {
            while (source is not null)
            {
                if (source is System.Windows.Controls.Primitives.ButtonBase ||
                    ReferenceEquals(source, TaskbarTransportButtons) ||
                    ReferenceEquals(source, TaskbarMediaControlsHoverSurface) ||
                    (ReferenceEquals(source, SongImageBorder) && CoverOpensPlayer) ||
                    ReferenceEquals(source, TaskbarFavoriteHoverSurface) ||
                    ReferenceEquals(source, TaskbarOutputDeviceSurface) ||
                    ReferenceEquals(source, TaskbarOutputDeviceHoverSurface) ||
                    ReferenceEquals(source, TaskbarVolumeSurface) ||
                    ReferenceEquals(source, TaskbarVolumeHoverSurface) ||
                    ReferenceEquals(source, TaskbarRestProgressHitRail) ||
                    ReferenceEquals(source, TaskbarRestProgress) ||
                    ReferenceEquals(source, TaskbarHoverProgress))
                {
                    return true;
                }

                source = AFMediaBar.Classes.Utils.WindowHelper.GetInputParent(source);
            }

            return false;
        }

        /// <summary>
        /// 拖动完成后短暂抑制紧随其后的表面点击，避免松开鼠标时误触封面或文字的点击动作。
        /// Briefly suppresses the trailing surface click after dragging so releasing the mouse does not trigger artwork or text clicks.
        /// </summary>
        public void SuppressNextSurfaceClick() =>
            _suppressSurfaceClickUntil = Environment.TickCount64 + 250;

        /// <summary>
        /// 请求宿主打开任务管理器。抬起事件会被宿主的拖动预览处理器标记为已处理，因此组件自身声明的 MouseLeftButtonUp
        /// 永远不会执行——这也是该功能此前点不开的原因。
        /// Requests the host to open Task Manager. The mouse-up event is marked handled by the host's drag preview handler, so a
        /// MouseLeftButtonUp declared on the component itself never runs, which is why the feature never worked before.
        /// </summary>
        public void RequestOpenTaskManager() => OpenTaskManagerRequested?.Invoke(this, EventArgs.Empty);

        /// <summary>
        /// 应用宿主从实际屏幕背景解析出的自动前景决定；null 恢复主题回退。
        /// Applies the automatic foreground decision resolved from the real screen background; null restores theme fallback.
        /// </summary>
        public void ApplyAdaptiveForegroundDecision(PlayerForegroundDecision? decision)
        {
            if (_adaptiveForegroundDecision == decision)
                return;
            var previous = _adaptiveForegroundDecision;
            _adaptiveForegroundDecision = decision;
            if (decision is not null && ActiveSystemStyle is not null) return;
            if (previous is { } old && decision is { } current &&
                old.UsesLightText == current.UsesLightText && old.NeedsContrastShadow == current.NeedsContrastShadow)
            {
                // Cache the current background for later edits. Small changes to the
                // taskbar must not rebuild the player unless the visible ink changes.
                var experience = SurfaceExperience;
                if (_currentMode != WindowMode.Taskbar || !_isConnected || SystemParameters.HighContrast) return;
                if (experience.CapsuleBackgroundMode == CapsuleBackgroundMode.SolidColor)
                {
                    var fill = ResolveSolidCapsuleStyle(experience.CapsuleSolidColor, experience.CapsuleSolidOpacityPercent,
                        BelievedPlaying, isHovered: false).FillColor;
                    if (SongTitle.Foreground is SolidColorBrush ink && ink.Color == ResolveSolidTextColor(fill)) return;
                }
                else if (ResolveClearSurface(current) is not { } surface)
                {
                    if (ResolveClearSurface(old) is null) return;
                }
                else if (SongTitle.Foreground is SolidColorBrush title && _inlineLyricForeground is SolidColorBrush lyric)
                {
                    var visible = new CapsuleContrastPolicy.ClearInk(title.Color, lyric.Color, _isDarkAppearance);
                    var next = CapsuleContrastPolicy.InkOnClearSurface(surface, _capsuleField, visible);
                    if (visible == next) return;
                    // A different backdrop can select a different artwork palette during the refresh.
                    ApplyAppearance(next.LightText == _taskbarBackdropIsDark ? next : null);
                    return;
                }
            }
            ApplyAppearanceSettings();
        }

        // === 歌词显示状态 Lyrics Display State ===
        // 解析后的行缓存 + 当前行下标，避免每个快照重复解析。
        // Parsed line cache + current line index to avoid re-parsing on every snapshot.
        private readonly LyricLinePresenter _lyricPresenter = new();

        /// <summary>
        /// 初始化布局渲染引擎：将 MainBorder 和 BackgroundImage 传入引擎以便动态调整布局。
        /// Initialize layout render engine: pass MainBorder and BackgroundImage to engine for dynamic layout adjustment.
        /// </summary>
        private void InitializeLayoutEngine()
        {
            _layoutEngine = new LayoutRenderEngine(
                mainBorder: MainBorder,
                contentCanvas: MainCanvas,
                backgroundImage: BackgroundImage,
                artworkBorder: SongImageBorder,
                songInfoPanel: SongInfoStackPanel,
                artworkPlaceholder: SongImagePlaceholder,
                songTitle: SongTitle,
                songArtist: SongArtist,
                songTitleContainer: SongTitleContainer,
                songArtistContainer: SongArtistContainer,
                songLyrics: SongLyrics,
                songLyricsContainer: SongLyricsContainer
            );

            // 应用默认布局（任务栏横向）
            // Apply default layout (taskbar horizontal)
            ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal);
        }

        /// <summary>
        /// 应用布局：根据窗口模式和方向选择并应用对应的布局配置。
        /// Apply layout: select and apply corresponding layout config based on window mode and orientation.
        /// </summary>
        /// <param name="mode">窗口模式（任务栏/灵动岛）/ Window mode (taskbar/dynamic island)</param>
        /// <param name="orientation">布局方向（横向/竖向）/ Layout orientation (horizontal/vertical)</param>
        public void ApplyLayout(WindowMode mode, LayoutOrientation orientation)
        {
            ApplyLayout(
                mode,
                orientation,
                SettingsManager.Current.LayoutLengthScalePercent,
                SettingsManager.Current.LayoutThicknessScalePercent);
        }

        /// <summary>
        /// 使用宿主解析后的缩放百分比应用布局。
        /// Applies layout with scale percentages resolved by the host.
        /// </summary>
        /// <param name="mode">窗口模式 / Window mode</param>
        /// <param name="orientation">布局方向 / Layout orientation</param>
        /// <param name="lengthScalePercent">主轴长度缩放百分比 / Primary-axis length scale percentage</param>
        /// <param name="thicknessScalePercent">横轴厚度缩放百分比 / Cross-axis thickness scale percentage</param>
        public void ApplyLayout(
            WindowMode mode,
            LayoutOrientation orientation,
            double lengthScalePercent,
            double thicknessScalePercent)
        {
            bool verticalTaskbar = mode == WindowMode.Taskbar && orientation == LayoutOrientation.Vertical;
            bool surfaceChanged = _currentMode != mode;
            bool enteringVertical = verticalTaskbar && (surfaceChanged || !_isVertical);
            if (verticalTaskbar || mode != WindowMode.Taskbar)
                SongImageDropShadow.Visibility = Visibility.Visible;
            if (enteringVertical)
            {
                StopMarqueeAnimations();
                ClearCapsuleGlyphs();
                ApplyRestComponentVisibility(new TaskbarRestLayout([], 0));
                TaskbarRestProgress.Visibility = Visibility.Collapsed;
            }
            if (surfaceChanged && mode != WindowMode.Taskbar && _pendingSpotifySnapshot is { } pending)
            {
                EndSpotifyCoverWait();
                UpdateSongInfoCore(pending, allowWait: false);
            }
            _currentMode = mode;

            // 从预设中获取布局
            // Get layout from presets
            var layout = LayoutPresets.GetLayout(mode, orientation);

            var mediaFontScale = SettingsManager.Current.TaskbarExperience.Normalize().MediaFontSizePercent / 100.0;

            // BUG-1426. A thickness refit (e.g. entering or leaving the corner)
            // must start at the drawn idle width, never the full preset width.
            // The host still owns the next measured size and safe-slot clamp.
            double? idleWidth = mode == WindowMode.Taskbar && !surfaceChanged && !verticalTaskbar &&
                !_isVertical && !_isConnected && !IsHoldingTrackGap ? CurrentLayout?.Canvas.Width : null;
            // 应用布局
            // Apply layout
            _layoutEngine?.ApplyLayout(
                layout,
                lengthScalePercent / 100.0,
                thicknessScalePercent / 100.0,
                mediaFontScale);
            if (idleWidth is > 0 && double.IsFinite(idleWidth.Value))
                _layoutEngine?.ApplyPrimaryLength(idleWidth.Value, renderComponents: false);
            _requestedTitleSize = SongTitle.FontSize;
            _requestedArtistSize = SongArtist.FontSize;

            // 更新内部状态标志以保持兼容
            // Update internal state flags to maintain compatibility
            _isVertical = orientation == LayoutOrientation.Vertical;
            if (!verticalTaskbar)
            {
                SongMetadataPanel.VerticalAlignment = VerticalAlignment.Center;
                SongTitle.ClearValue(FrameworkElement.MaxHeightProperty);
                SongLyrics.ClearValue(FrameworkElement.MaxHeightProperty);
                SongLyricsSecondary.ClearValue(FrameworkElement.MaxHeightProperty);
            }
            SongLyricsContainer.MinHeight = mode == WindowMode.DynamicIsland ? 0 : TaskbarLyricDualRowClipHeightDip;
            SyncTaskbarBorderThickness();
            SongInfoSurface.ClipToBounds = verticalTaskbar;
            SongTitle.TextWrapping = SongArtist.TextWrapping = SongLyrics.TextWrapping = SongLyricsSecondary.TextWrapping = verticalTaskbar ? TextWrapping.Wrap : TextWrapping.NoWrap;
            SongArtistContainer.Visibility = ShowArtistRow ? Visibility.Visible : Visibility.Collapsed;
            if (RefreshCapsuleAlbumField()) ApplyAppearanceSettings();
            ApplyTaskbarExperienceSettings();
            if (mode == WindowMode.DynamicIsland) ApplyIslandLyricGeometry();
            if (surfaceChanged && _snapshot.Lyrics is not null)
            {
                // Paused tracks may not send another snapshot after switching between capsule and island.
                UpdateLyricLine(_snapshot, TaskbarExperiencePolicy.GetLyricPosition(EffectiveSnapshot, DateTimeOffset.UtcNow));
                ApplyLyricPresentation(animate: false);
            }
            else if (enteringVertical) ApplyLyricPresentation();
            ApplyTaskbarSectionGeometry(ResolveCurrentPrimaryLength());
            RefreshWheelTooltip();
            RaiseDesiredSizeChanged();
        }

        /// <summary>
        /// 获取当前应用的布局配置。
        /// Get currently applied layout configuration.
        /// </summary>
        public LayoutSchema? CurrentLayout => _layoutEngine?.CurrentLayout;

        /// <summary>
        /// 应用自动计算的主轴长度。
        ///
        /// 布局引擎在这里也会写一遍封面与文字区的 `Visibility`（`LayoutRenderEngine.ApplyArtworkLayout` / `ApplySongInfoLayout`
        /// 按预设的 `IsVisible` 写，而预设里它恒为 true——预设不知道用户在"没有媒体时显示"里怎么选），并且宿主每次尺寸动画的
        /// 每一帧、位置计时器的每次重放都会走到这里。因此显隐 MUST 由紧随其后的 `ApplyTaskbarSectionGeometry` 重新断言：
        /// 漏掉它时，用户关掉小音符之后它会被下一帧尺寸动画显示回来，而断开时的快照是一个常量
        /// （`MediaSnapshot.Disconnected`）不会重新发布，那次撤销要等到下一次设置变化才被纠正——表现正是"关掉小音符、
        /// 保持其它组件时音符还在"。
        /// Applies an auto-calculated primary length.
        ///
        /// The layout engine writes the artwork's and the text region's `Visibility` here as well (`LayoutRenderEngine.ApplyArtworkLayout` /
        /// `ApplySongInfoLayout` write the preset's `IsVisible`, which is always true — the preset knows nothing about the user's "shown without
        /// media" choices), and the host reaches this method on every frame of a size animation and on every replay by the position timer. The
        /// visibility therefore MUST be asserted again by the `ApplyTaskbarSectionGeometry` that follows: without it, turning the note off is
        /// undone by the next size-animation frame, and since the disconnected snapshot is a constant (`MediaSnapshot.Disconnected`) that is never
        /// republished, the undo survives until the next settings change — which is exactly "the note stays after turning it off while other
        /// components are kept".
        /// </summary>
        public void ApplyPrimaryLength(double primaryLength)
        {
            _layoutEngine?.ApplyPrimaryLength(primaryLength, renderComponents: _currentMode != WindowMode.Taskbar);
            ApplyTaskbarSectionGeometry(primaryLength);
        }

        /// <summary>
        /// 在宿主更新方向、缩放或字号状态后强制重新发布尺寸请求。
        /// 宿主在这里明确要求重算，因此必须绕过内容指纹去重：布局状态变更期间的早期请求可能因为宿主尚未就绪而被丢弃，
        /// 若被记入指纹，随后这次权威刷新会被去重丢弃，媒体栏就会停在预设画布长度上。
        /// Force-republishes the size request after the host updates orientation, scale, or font-size state. The host is
        /// explicitly asking for a recomputation here, so the content fingerprint must not suppress it: an earlier request
        /// raised while the host was not ready yet can be dropped after being recorded, and this authoritative refresh would
        /// then leave the bar at its preset canvas length.
        /// </summary>
        public void RefreshDesiredSize() => RaiseDesiredSizeChanged(isForcedRefresh: true);

        /// <summary>
        /// 应用横向任务栏的层级和交互设置，不改变原有封面、文字或布局引擎。
        /// Applies horizontal-taskbar layer and interaction settings without replacing the original artwork, text, or layout engine.
        /// </summary>
        public void ApplyTaskbarExperienceSettings()
        {
            var isHorizontalTaskbar = _currentMode == WindowMode.Taskbar && !_isVertical;
            SyncTaskbarBorderThickness();
            ApplyCapsuleTypography();
            var experience = SettingsManager.Current.TaskbarExperience.Normalize();
            var capsuleStyleKey = (
                SurfaceExperience.CapsuleBackgroundMode,
                experience.CapsuleFrostedIntensityPercent,
                experience.CapsuleAlbumOpacityPercent,
                experience.CapsuleSolidColor,
                experience.CapsuleSolidOpacityPercent,
                SurfaceExperience.CapsuleRimLightEnabled,
                experience.CapsuleRimLightInEfficiency, experience.InkMode, experience.InkHex, experience.FollowAlbumInk, ActiveSystemStyle is not null);
            bool capsuleStyleChanged = _lastCapsuleStyleKey != capsuleStyleKey;
            _lastCapsuleStyleKey = capsuleStyleKey;
            if (RefreshCapsuleAlbumField() || capsuleStyleChanged)
                ApplyAppearanceSettings();
            else
                UpdateCapsuleAppearance(InteractionSurface.IsMouseOver, immediate: false);
            var metrics = TaskbarDensityMetrics.From(experience.Density);
            // 频谱的柱数与样式决定它占用的宽度，因此必须在任何宽度计算之前先重建视觉树。
            // The spectrum's bar count and style decide how much width it occupies, so the visual tree is rebuilt before any
            // width is computed.
            ConfigureSpectrum();
            var progressVisible = _snapshot.Duration > 0;
            var controls = experience.HoverControls;
            // 静置层组件的显隐由本方法末尾的 ApplyTaskbarSectionGeometry 按算出的布局落地（那条路径同时覆盖尺寸动画的每一帧）。
            // The rest layer's visibility is applied by the ApplyTaskbarSectionGeometry at the end of this method from the layout it computed (that
            // path also covers every frame of a size animation).
            //
            // 静置层的设备与音量按钮是可选小组件：内层芯片的尺寸随信息密度走，外层悬停表面的宽度与内层一致（各留 1 DIP）。
            // The rest layer's device and volume buttons are optional widgets: the inner chip follows the information density and the outer
            // hover surface matches it with one DIP of padding on each side.
            TaskbarFavoriteButton.Width = TaskbarFavoriteButton.Height = metrics.ButtonSize;
            if (experience.FavoriteVisible)
                RefreshFavoritePresentation();
            TaskbarOutputDeviceSurface.Width = metrics.ButtonSize;
            TaskbarOutputDeviceSurface.Height = metrics.ButtonSize;
            TaskbarVolumeSurface.Width = metrics.ButtonSize;
            TaskbarVolumeSurface.Height = metrics.ButtonSize;
            // 静置层进度条只在媒体报告了时长、且开关打开时显示；开关是用户对"静置层要不要这条进度"的回答。
            // The rest-layer progress bar appears only while the session reports a duration and the switch is on; the switch is the
            // user's answer to "should the rest layer carry this progress line at all".
            UpdateTaskbarProgress();
            TaskbarTransportButtons.Visibility = controls.PreviousNextVisible || controls.PlayPauseVisible
                ? Visibility.Visible
                : Visibility.Collapsed;
            TaskbarHoverProgress.Visibility = controls.ProgressVisible && progressVisible
                ? Visibility.Visible
                : Visibility.Collapsed;
            // 完整层入口开关同时作用于悬停层的完整层按钮与静置层文字区顶部那条细杠：用户看到的只是"要不要这个入口"，
            // 因此两个入口必须一起消失，否则关掉开关后细杠没了、悬停按钮还留着。
            // The full-layer entry switch covers both the hover layer's button and the thin bar above the rest-layer text: what the
            // user asks for is "do I want this entry", so both have to disappear together, otherwise turning it off would remove
            // the thin bar while leaving the hover button behind.
            TaskbarFullPanelHandle.Visibility = experience.FullLayerEnabled && experience.FullPanelEntryVisible
                ? Visibility.Visible
                : Visibility.Collapsed;
            UpdateDirectFullPanelHandle();

            double hoverButtonHeight = metrics.ButtonSize;
            if (isHorizontalTaskbar)
            {
                double contentHeight = ResolveHorizontalTaskbarContentHeight();
                hoverButtonHeight = Math.Min(hoverButtonHeight, contentHeight);
                double verticalPadding = Math.Clamp(contentHeight - hoverButtonHeight, 0, 8);
                double topPadding = Math.Min(5, verticalPadding);
                TaskbarHoverContent.Margin = new Thickness(TaskbarExperiencePolicy.HoverLeadingInset, topPadding,
                    TaskbarExperiencePolicy.HoverTrailingInset, verticalPadding - topPadding);
                TaskbarFullPanelHandle.Margin = new Thickness(0, -topPadding, 0, 0);
            }
            // Use the same gap as CalculateHoverLayerWidth, including when the rail is the first visible item.
            var hoverGap = TaskbarExperiencePolicy.ResolveSectionGap(experience.Density, experience.ComponentSpacingDip);
            double before = 0;
            void ArrangeButton(System.Windows.Controls.Button button, bool visible)
            {
                button.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                button.Width = metrics.ButtonSize;
                button.Height = hoverButtonHeight;
                if (!visible) return;
                button.Margin = new Thickness(before, 0, 0, 0);
                before = hoverGap;
            }
            ArrangeButton(TaskbarPreviousButton, controls.PreviousNextVisible);
            ArrangeButton(TaskbarPlayPauseButton, controls.PlayPauseVisible);
            ArrangeButton(TaskbarNextButton, controls.PreviousNextVisible);
            ArrangeButton(TaskbarDeviceButton, controls.OutputDeviceVisible);
            ArrangeButton(TaskbarVolumeButton, controls.AudioControlVisible);
            TaskbarHoverProgress.Margin = new Thickness(before, 0, 0, 0);
            TaskbarHoverProgress.Width = metrics.ProgressWidth;
            TaskbarHoverLayer.Height = metrics.HoverLayerHeight;

            var lyricsAlignment = SettingsManager.Current.LyricsTextAlignment switch
            {
                LyricsTextAlignment.Left => TextAlignment.Left,
                LyricsTextAlignment.Right => TextAlignment.Right,
                _ => TextAlignment.Center
            };
            SongMetadataPanel.Orientation = _trackNotice ? Orientation.Horizontal : Orientation.Vertical;
            SongArtistContainer.Margin = new Thickness(0, _currentMode == WindowMode.Taskbar && _isVertical ? 1 : -1.5, 0, 0);
            var metadataAlignment = _currentMode == WindowMode.Taskbar && _isVertical ? TextAlignment.Center : experience.MediaTextAlignment switch
            {
                TaskbarMediaTextAlignment.Center => TextAlignment.Center,
                TaskbarMediaTextAlignment.Right => TextAlignment.Right,
                _ => TextAlignment.Left
            };
            ApplyConfiguredTextAlignment(SongTitle, metadataAlignment);
            ApplyConfiguredTextAlignment(SongArtist, metadataAlignment);
            ApplyConfiguredTextAlignment(SongLyrics, lyricsAlignment);
            ApplyConfiguredTextAlignment(SongLyricsSecondary, lyricsAlignment);
            if (isHorizontalTaskbar)
            {
                // Metadata uses one row. Preserve the current lyric rows when density or appearance changes.
                FitTaskbarFonts();
                SongTitleContainer.ClearValue(FrameworkElement.HeightProperty);
                SongTitleContainer.MinHeight = 22;
                SongTitleContainer.ClipToBounds = true;
                ApplySongTitleText(ResolveCurrentTitleText());
                SongArtistContainer.Visibility = HasNoticeArtist ? Visibility.Visible : Visibility.Collapsed;
                ConfigureTaskbarLyricRowGeometry(ResolveHorizontalTaskbarContentHeight(), HasTwoTaskbarRows);
            }
            else
            {
                SongTitleContainer.MinHeight = 0;
                SongTitleContainer.ClipToBounds = true;
                ApplySongTitleText(_actualTitle);
            }

            if (!isHorizontalTaskbar || !experience.HoverLayerEnabled)
                HideTaskbarHoverLayer(immediate: true);
            if (!isHorizontalTaskbar)
            {
                AnimateComponentHover(SongImageHoverOverlay, false);
                AnimateComponentHover(SongInfoHoverOverlay, false);
                AnimateComponentHover(TaskbarSpectrumHoverSurface, false);
            }

            // Settle the single-line presentation before computing positions, even when
            // unchanged text never triggers another resize.
            SongTitle.Margin = isHorizontalTaskbar ? SongLyrics.Margin : new Thickness(0);
            ApplyTaskbarSectionGeometry(ResolveCurrentPrimaryLength());
            if (!IsSpectrumComponentVisible)
                ApplySpectrum(ReadOnlySpan<float>.Empty);
            RaiseDesiredSizeChanged();

            // Restore the marquee only after all presentation writes have settled.
            if (isHorizontalTaskbar)
                ApplyMarqueeLayout(ResolveMarqueeReplayWidth());

            if (_currentMode == WindowMode.Taskbar && _isConnected)
            {
                UpdateCapsuleAppearance(isHovered: InteractionSurface.IsMouseOver, immediate: false);
                if (SongImageBorder.Visibility == Visibility.Visible)
                    UpdateArtworkSpin();
                else
                    StopArtworkSpinForUnload();
                UpdateArtworkAuroraPulse();
            }
            else
            {
                UpdateCapsuleVisualTheme();
            }
        }

        private MarqueeTextState? GetMarqueeState(System.Windows.Controls.TextBlock element)
        {
            foreach (var state in _marqueeTexts)
            {
                if (ReferenceEquals(state.Element, element))
                    return state;
            }

            return null;
        }

        private (string Title, string Artist, FontFamily Family, FontWeight Weight, double Size, double Dpi) _inlineTitleKey;
        private string _inlineTitle = string.Empty;

        private string ResolveCurrentTitleText()
        {
            if (_trackNotice || _currentMode != WindowMode.Taskbar || _isVertical || string.IsNullOrEmpty(_actualArtist)) return _actualTitle;
            if (string.IsNullOrEmpty(_actualTitle)) return _actualArtist;

            // Measure against the design column, never against a spring's intermediate width.
            var key = (_actualTitle, _actualArtist, SongTitle.FontFamily, SongTitle.FontWeight,
                SongTitle.FontSize, VisualTreeHelper.GetDpi(SongTitle).PixelsPerDip);
            if (key != _inlineTitleKey)
            {
                string pair = ResolveHorizontalTitleText(_actualTitle, _actualArtist);
                _inlineTitle = MeasureTextWidth(pair, SongTitle) <= 140 ? pair : _actualTitle;
                _inlineTitleKey = key;
            }
            return _inlineTitle;
        }

        internal static string ResolveHorizontalTitleText(string title, string? artist) =>
            string.IsNullOrEmpty(artist) ? title : string.IsNullOrEmpty(title) ? artist : $"{title} · {artist}";

        /// <summary>
        /// 安全应用媒体标题文本：当跑马灯正在平滑滚动且基础文本未改变时避免直接覆盖文本导致跳闪。
        /// Safely applies media title text, avoiding text overwrite jitter while marquee is actively scrolling identical content.
        /// </summary>
        private void ApplySongTitleText(string targetTitle)
        {
            var state = GetMarqueeState(SongTitle);
            if (state is not null && state.Advancing)
            {
                if (string.Equals(state.Base, targetTitle, StringComparison.Ordinal))
                    return;
            }

            if (!string.Equals(SongTitle.Text, targetTitle, StringComparison.Ordinal))
            {
                SongTitle.Text = targetTitle;
            }
        }

        /// <summary>
        /// 解析当前未轮转的标题基础文本：已连接时以权威曲目元数据为准，避免跑马灯切换瞬间读到旧的 state.Base。
        /// Resolves the unrotated base title text from authoritative track metadata so measurement never lags behind a track switch.
        /// </summary>
        private string ResolveCurrentTitleBaseText()
        {
            var resolved = ResolveCurrentTitleText();
            if (!string.IsNullOrEmpty(resolved))
                return resolved;

            if (GetMarqueeState(SongTitle) is { } state)
            {
                return string.Equals(SongTitle.Text, state.Window, StringComparison.Ordinal)
                    ? state.Base
                    : SongTitle.Text ?? string.Empty;
            }

            return SongTitle.Text ?? string.Empty;
        }

        /// <summary>
        /// 解析当前生效的胶囊主轴长度（DIP），作为所有重排路径的单一权威来源。
        /// Resolves the active capsule primary length in DIP as the single source of truth for relayout passes.
        /// </summary>
        private double ResolveCurrentPrimaryLength()
        {
            double borderPrimary = _isVertical ? MainBorder.Height : MainBorder.Width;
            if (double.IsFinite(borderPrimary) && borderPrimary > 0)
                return borderPrimary;

            double actualPrimary = _isVertical ? MainBorder.ActualHeight : MainBorder.ActualWidth;
            if (double.IsFinite(actualPrimary) && actualPrimary > 0)
                return actualPrimary;

            if (!_isVertical && double.IsFinite(_lastPrimaryLength) && _lastPrimaryLength > 0)
                return _lastPrimaryLength;

            if (_layoutEngine?.CurrentLayout?.Canvas is { } canvas)
            {
                double canvasPrimary = _isVertical ? canvas.Height : canvas.Width;
                if (double.IsFinite(canvasPrimary) && canvasPrimary > 0)
                    return canvasPrimary;
            }

            return double.NaN;
        }

        /// <summary>
        /// 按当前可见文本与字体状态刷新并缓存媒体文字实测宽度：内容或字号未变时零分配命中缓存，
        /// 切歌、切换歌词或修改字号时立即更新，不依赖 DesiredSizeChanged 是否订阅或去重。
        /// Refreshes and caches the measured media-text width from the live text and font state: zero-allocation
        /// cache hit across spring resize frames, yet always fresh on track/lyric/font changes without depending
        /// on DesiredSizeChanged subscriptions or fingerprint deduplication.
        /// </summary>
        private double EnsureMeasuredMediaTextWidth()
        {
            var lyricsVisible = SongLyricsPanel.Visibility == Visibility.Visible;
            bool verticalTaskbar = _currentMode == WindowMode.Taskbar && _isVertical;
            var visibleText = lyricsVisible
                ? _activeLyric
                : verticalTaskbar
                    ? _actualTitle
                    : ResolveCurrentTitleBaseText();
            var secondaryText = lyricsVisible && SongLyricsSecondaryContainer.Visibility == Visibility.Visible
                ? _secondaryLyric
                : string.Empty;
            var artist = !lyricsVisible && (HasNoticeArtist || SongArtistContainer.Visibility != Visibility.Collapsed)
                ? _actualArtist
                : string.Empty;
            var primaryElement = lyricsVisible ? SongLyrics : SongTitle;
            var key = (
                visibleText,
                secondaryText,
                artist,
                lyricsVisible,
                primaryElement.FontFamily,
                primaryElement.FontSize,
                SongLyricsSecondary.FontSize,
                SongArtist.FontSize,
                primaryElement.FontWeight,
                VisualTreeHelper.GetDpi(primaryElement).PixelsPerDip,
                Translations.ActiveCulture.Name);
            if (_measuredMediaTextKey == key)
                return _measuredMediaTextWidth;

            _measuredMediaTextKey = key;
            var titleWidth = MeasureTextWidth(visibleText, primaryElement);
            var artistWidth = MeasureTextWidth(artist, SongArtist);
            if (HasNoticeArtist)
            {
                // A brief notification cannot rely on a second marquee pass.
                _noticeTitleWidth = Math.Ceiling(titleWidth) + 1;
                _noticeArtistWidth = Math.Ceiling(artistWidth) + 1;
                _measuredMediaTextWidth = _noticeTitleWidth + NoticeGap + _noticeArtistWidth;
            }
            else _measuredMediaTextWidth = Math.Max(Math.Max(titleWidth,
                MeasureTextWidth(secondaryText, SongLyricsSecondary)), artistWidth);
            return _measuredMediaTextWidth;
        }

        /// <summary>
        /// 按用户在静置层顺序里排的位置，把封面、媒体文字与四个小组件从左到右摆好，并把媒体文字宽度写进文本元素。
        /// Arranges the artwork, the media text, and the four widgets from left to right at the positions the user gave them in the
        /// rest-layer order, and writes the media text width into the text elements.
        /// </summary>
        private void ApplyTaskbarSectionGeometry(double primaryLength)
        {
            if (_currentMode == WindowMode.Taskbar && _isVertical)
            {
                ApplyVerticalTaskbarGeometry(primaryLength);
                return;
            }

            // Keep the preset and desired size intact. Only the rendered shell
            // contracts on the cross axis while there is room for one record.
            if (_currentMode == WindowMode.Taskbar && CurrentLayout is { } horizontal)
            {
                var height = FittedHeight(primaryLength, horizontal.Canvas.Height);
                if (MainBorder.Height != height) MainBorder.Height = height;
            }

            // 先按封面自身的比例纠正封面框：下面的文字起点与整条宽度都按封面右缘计算，封面宽度必须是最终值。
            // The artwork box is corrected to the artwork's own aspect first, because the text start and the whole length below are derived
            // from the artwork's right edge, which therefore has to be final.
            ApplyTaskbarArtworkAspect();
            if (_currentMode != WindowMode.Taskbar || !double.IsFinite(primaryLength))
            {
                CapsuleRimGlow.ReadingDimRect = Rect.Empty;
                // 几何拿不到有效长度时仍然按现有文字宽度重跑一次跑马灯：一次无效的长度不该让正在滚动的文字退回被裁状态，
                // 而宽度与裁剪方式只由这里和几何写入，跳过就等于把上一次的结果留在屏幕上。
                // Even without a usable length the marquee is re-applied from the text width currently in place: one invalid length
                // must not drop a scrolling text back to a cut-off state, because this method and the geometry are the only writers of
                // that width, and skipping it leaves the previous result on screen.
                _isRestLayerEmpty = false;
                if (_currentMode == WindowMode.DynamicIsland)
                    ApplyIslandLyricGeometry();
                ApplyMarqueeLayout(ResolveMarqueeReplayWidth());
                UpdateCapsuleRimSource();
                return;
            }

            EnsureMeasuredMediaTextWidth();
            var experience = SettingsManager.Current.TaskbarExperience.Normalize();
            var layout = ResolveRestLayout(experience, primaryLength);
            _isRestLayerEmpty = layout.IsEmpty;
            // 显隐必须在这里落地，而不是只在 ApplyTaskbarExperienceSettings 里：布局引擎会在每次 ApplyPrimaryLength
            // （尺寸动画的每一帧、位置计时器的每次重放）把封面的 Visibility 按预设写回 Visible，而几何是那些路径上唯一
            // 紧随其后的调用。布局本身已经表达了"谁可见"（不可见的组件不在 placements 里），因此这里不再判一次显隐。
            // Visibility has to land here rather than only inside ApplyTaskbarExperienceSettings: the layout engine writes the artwork's
            // Visibility back to Visible (from the preset) on every ApplyPrimaryLength — each frame of a size animation and each replay by the
            // position timer — and the geometry is the only call that follows it on those paths. The layout already expresses who is visible
            // (an invisible component is absent from the placements), so the decision is not made a second time here.
            ApplyRestComponentVisibility(layout);

            var barHeight = ResolveHorizontalTaskbarHeight();
            // Let a small record sit cleanly between the other buttons. Its
            // normal four-DIP shadow would be clipped by the native region.
            SongImageDropShadow.Visibility = barHeight < NormalTaskbarHeight ? Visibility.Collapsed : Visibility.Visible;

            var capsuleRadius = ResolveCapsuleCornerRadius();
            MainBorder.CornerRadius = capsuleRadius;
            TopBorder.CornerRadius = capsuleRadius;
            SyncCapsuleShellGeometry(primaryLength, barHeight);
            var innerRadius = CapsuleGlowPolicy.ResolveInnerCornerRadius(capsuleRadius);
            AmbientGlow.CornerRadius = innerRadius;
            if (ArtworkAuroraGlow is not null)
            {
                ArtworkAuroraGlow.CornerRadius = innerRadius;
            }
            var textLeft = layout.TextLeft;
            var textWidth = layout.TextWidth;
            // Canvas positions and centered Grid children share the same inner height. Using the
            // outer border height, or a negative Margin on only some of them, gives different axes.
            var contentHeight = ResolveHorizontalTaskbarContentHeight();
            FitTaskbarFonts();
            // The cover and foreground row share the taskbar centerline even when the progress rail appears.
            const double rowToRailGap = 4;
            double railHeight = TaskbarRestProgress.Height;
            bool lyricsRowVisible = SongLyricsPanel.Visibility == Visibility.Visible;
            double rowVisualHeight = Math.Max(14, lyricsRowVisible ? SongLyrics.FontSize : SongTitle.FontSize);
            if (layout.Find(TaskbarRestComponent.Spectrum) is not null)
                rowVisualHeight = Math.Max(rowVisualHeight, TaskbarSpectrum.Height);
            if (layout.Find(TaskbarRestComponent.Performance) is not null)
                rowVisualHeight = Math.Max(rowVisualHeight, TaskbarPerformanceSurface.Height);
            if (layout.Find(TaskbarRestComponent.OutputDevice) is not null)
                rowVisualHeight = Math.Max(rowVisualHeight, TaskbarOutputDeviceSurface.Height);
            if (layout.Find(TaskbarRestComponent.Volume) is not null)
                rowVisualHeight = Math.Max(rowVisualHeight, TaskbarVolumeSurface.Height);
            if (layout.Find(TaskbarRestComponent.Artwork) is { } artworkPlacement)
            {
                // Centre the disc vertically at its resolved slot, including between controls.
                var discSize = artworkPlacement.Width;
                Canvas.SetLeft(SongImageBorder, artworkPlacement.Left);
                var concentricTop = Math.Max(0, (contentHeight - discSize) / 2.0);
                Canvas.SetTop(SongImageBorder, concentricTop);
                SongImageBorder.Margin = new Thickness(0);

                if (ArtworkAuroraBrush is not null)
                {
                    var r = discSize / 2.0;
                    var centerX = artworkPlacement.Left + r;
                    var centerY = concentricTop + r;
                    var haloRadius = r + 4.5;
                    _baseAuroraRadius = haloRadius;
                    ArtworkAuroraBrush.Center = new Point(centerX, centerY);
                    ArtworkAuroraBrush.GradientOrigin = new Point(centerX, centerY);
                    if (!_auroraPulsing)
                    {
                        ArtworkAuroraBrush.RadiusX = haloRadius;
                        ArtworkAuroraBrush.RadiusY = haloRadius;
                    }
                }
            }

            UpdateCapsuleRimSource();
            var shellBorder = MainBorder.BorderThickness;
            bool hasArtworkPlacement = layout.Find(TaskbarRestComponent.Artwork) is not null;
            double stageDiscRadius = hasArtworkPlacement ? Math.Max(4, SongImageBorder.Width / 2.0) : 4;
            Point stageDiscCenter;
            if (hasArtworkPlacement)
            {
                double stageDiscLeft = Canvas.GetLeft(SongImageBorder);
                double stageDiscTop = Canvas.GetTop(SongImageBorder);
                if (!double.IsFinite(stageDiscLeft)) stageDiscLeft = 8;
                if (!double.IsFinite(stageDiscTop)) stageDiscTop = Math.Max(0, (contentHeight - SongImageBorder.Height) / 2.0);
                stageDiscCenter = new Point(stageDiscLeft + stageDiscRadius + shellBorder.Left, stageDiscTop + stageDiscRadius + shellBorder.Top);
            }
            else
            {
                stageDiscCenter = new Point(textLeft + shellBorder.Left, contentHeight / 2.0 + shellBorder.Top);
            }
            var stageReadingRect = textWidth > 0
                ? new Rect(textLeft + shellBorder.Left, shellBorder.Top, textWidth, contentHeight)
                : Rect.Empty;
            CapsuleKineticStageLayer.SetStageGeometry(stageDiscCenter, stageDiscRadius, stageReadingRect);
            Canvas.SetLeft(SongInfoStackPanel, textLeft);
            // Attenuate inner rim reflection behind the reading column directly inside CapsuleRimLight (zero OpacityMask).
            CapsuleRimGlow.ReadingDimRect = stageReadingRect;
            Canvas.SetTop(SongInfoStackPanel, 0);
            SongInfoStackPanel.Width = textWidth;
            SongInfoStackPanel.Height = contentHeight;
            SongTitleContainer.Width = textWidth;
            SongTitleContainer.ClearValue(FrameworkElement.HeightProperty);
            SongTitleContainer.MinHeight = Math.Min(22, contentHeight);
            SongTitleContainer.ClipToBounds = true;
            SongArtistContainer.Width = textWidth;
            SongLyricsContainer.Width = textWidth;
            SongLyricsSecondaryContainer.Width = textWidth;
            if (lyricsRowVisible)
            {
                ConfigureTaskbarLyricRowGeometry(contentHeight, HasTwoTaskbarRows);
            }
            else
            {
                SongLyricsPanel.VerticalAlignment = VerticalAlignment.Center;
                SongLyricsPanel.Margin = new Thickness(0);
            }

            // 任务栏的媒体文字宽度由本节几何唯一决定：布局引擎按布局 schema 写入的 TextBlock 宽度仍包含
            // 频谱与性能组件占用的区间，比真实文字区更宽，会让标题按错误宽度裁剪、在容器边缘被硬切；
            // 悬停路径会通过跑马灯配置重新写回正确宽度，所以这个错误只在设置变更后显现。
            // This section owns the taskbar media-text width: the layout engine writes TextBlock widths from the layout
            // schema, which still covers the widget reserve and is wider than the real text area, so the title trims against
            // the wrong width and is hard-cut at the container edge. The hover path rewrites the correct width through the
            // marquee configuration, which is why the defect only shows up after a settings change.
            SongTitle.Width = textWidth;
            SongArtist.Width = textWidth;
            SongLyrics.Width = textWidth;
            SongLyricsSecondary.Width = textWidth;
            SongLyricsHighlight.SetCurrentValue(FrameworkElement.WidthProperty, textWidth);
            if (SongLyricsActiveGlow is not null)
                SongLyricsActiveGlow.SetCurrentValue(FrameworkElement.WidthProperty, textWidth);

            Canvas.SetLeft(SongInfoHoverOverlay, textLeft);
            Canvas.SetTop(SongInfoHoverOverlay, 0);
            SongInfoHoverOverlay.Width = textWidth;
            SongInfoHoverOverlay.Height = contentHeight;

            TaskbarRestPreviousButton.MaxHeight = contentHeight;
            TaskbarRestPlayPauseButton.MaxHeight = contentHeight;
            TaskbarRestNextButton.MaxHeight = contentHeight;
            var transportPlacement = layout.Find(TaskbarRestComponent.MediaControls);
            if (transportPlacement is { } controlsPlacement)
            {
                var buttonWidth = controlsPlacement.Width - 2 * TaskbarWidgetPadding;
                TaskbarMediaControlsSurface.Width = buttonWidth;
                var skipVisibility = buttonWidth < TaskbarMediaControlsWidth ? Visibility.Collapsed : Visibility.Visible;
                TaskbarRestPreviousButton.Visibility = TaskbarRestNextButton.Visibility = skipVisibility;
            }
            PlaceRestWidget(TaskbarSpectrumHoverSurface, layout.Find(TaskbarRestComponent.Spectrum), contentHeight);
            PlaceRestWidget(TaskbarMediaControlsHoverSurface, transportPlacement, contentHeight);
            var favoritePlacement = layout.Find(TaskbarRestComponent.Favorite);
            PlaceRestWidget(TaskbarFavoriteHoverSurface, favoritePlacement, contentHeight);
            PlaceRestWidget(TaskbarPerformanceHoverSurface, layout.Find(TaskbarRestComponent.Performance), contentHeight);
            PlaceRestWidget(TaskbarOutputDeviceHoverSurface, layout.Find(TaskbarRestComponent.OutputDevice), contentHeight);
            PlaceRestWidget(TaskbarVolumeHoverSurface, layout.Find(TaskbarRestComponent.Volume), contentHeight);

            // 胶囊尺寸在这轮落定后刷新进度条：进度条的显隐随模式与横竖方向变化，填充长度跟着胶囊几何走。
            // The progress bars are refreshed once this pass's capsule size settles: their visibility varies with the
            // mode and the horizontal/vertical orientation, and the fill length follows the capsule geometry.

            HoverRevealHost.VerticalAlignment = VerticalAlignment.Top;
            HoverRevealHost.Margin = new Thickness(textLeft, 0, 0, 0);
            HoverRevealHost.Height = contentHeight;
            SongMetadataPanel.Margin = new Thickness(0);
            if (HasTwoTaskbarRows) rowVisualHeight = contentHeight;
            // Keep at least 2.25 DIP below the 1.5 DIP rail (center at 3.0 DIP from bottom) so the 6 DIP scrub thumb
            // sits dead-center on the rail without bottom clipping on compact 40 DIP taskbars.
            double progressBottom = Math.Max(2.25, (contentHeight - rowVisualHeight) / 2 - rowToRailGap - railHeight);
            double innerCornerRadius = Math.Min(innerRadius.BottomLeft, contentHeight / 2.0);
            double chordMinInset = ResolveCapsuleChordInset(innerCornerRadius, progressBottom) + 2.0;
            double railLeftInset = Math.Max(textLeft, chordMinInset);
            TaskbarRestProgress.Width = double.NaN;
            double railRightInset = Math.Max(TaskbarTrailingMargin + 6, chordMinInset);
            if (layout.Placements.LastOrDefault() is { Component: TaskbarRestComponent.MediaControls } transport &&
                transport.Right > textLeft)
            {
                var lastButton = TaskbarRestNextButton.Visibility == Visibility.Visible ? TaskbarRestNextButton : TaskbarRestPlayPauseButton;
                double inset = (lastButton.Width - ((FrameworkElement)lastButton.Content).Width) / 2 + 4;
                double innerWidth = primaryLength - MainBorder.BorderThickness.Left - MainBorder.BorderThickness.Right;
                railRightInset = Math.Max(railRightInset, innerWidth - transport.Right + inset);
            }
            double availableInnerWidth = Math.Max(0, primaryLength - MainBorder.BorderThickness.Left - MainBorder.BorderThickness.Right);
            // A moved cover keeps its full click target. End the rail before it,
            // including when further widgets follow on its right.
            if (layout.Find(TaskbarRestComponent.Artwork) is { } cover && cover.Left > textLeft && textWidth > 0)
                railRightInset = Math.Max(railRightInset, availableInnerWidth - cover.Left + 2);
            if (railLeftInset + railRightInset > availableInnerWidth)
            {
                double half = Math.Max(0, availableInnerWidth / 2.0);
                railLeftInset = Math.Min(railLeftInset, half);
                railRightInset = Math.Min(railRightInset, half);
            }
            TaskbarRestProgress.Margin = new Thickness(railLeftInset, 0, railRightInset, progressBottom);
            double hitRailBottom = Math.Max(0, progressBottom - (TaskbarRestProgressHitRail.Height - railHeight) / 2.0);
            // 极薄胶囊里，8 DIP 透明拖动区会压住居中的播放键和红心下沿。只收窄上沿，保持进度线可拖动。
            // In thin capsules trim the top of the scrub target away from the centered play and heart glyphs.
            const double glyphClearance = 6.5;
            TaskbarRestProgressHitRail.MaxHeight = transportPlacement.HasValue || favoritePlacement.HasValue
                ? Math.Max(4, contentHeight / 2 - hitRailBottom - glyphClearance)
                : double.PositiveInfinity;
            TaskbarRestProgressHitRail.Width = double.NaN;
            TaskbarRestProgressHitRail.Margin = new Thickness(railLeftInset, 0, railRightInset, hitRailBottom);
            TaskbarHoverLayer.Width = textWidth;
            TaskbarHoverLayer.Height = contentHeight;
            TaskbarDirectFullPanelHandle.Width = textWidth;
            TaskbarDirectFullPanelHandle.VerticalAlignment = _taskbarEdge == TaskbarEdge.Top ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            TaskbarDirectFullPanelHandle.Margin = new Thickness(textLeft, 0, 0, 0);
            TaskbarDirectFullPanelHandle.Height = 8;
            UpdateDirectFullPanelHandle();
            UpdateVerticalPauseBadge();
            if (HoverRevealHost.Visibility == Visibility.Visible &&
                (!CanFitTaskbarHoverLayer(experience) || (!_isTaskbarHoverVisible && !_hoverHideFallbackTimer.IsEnabled)))
                HideTaskbarHoverLayer(immediate: true);
            else if (HoverRevealHost.Visibility == Visibility.Visible &&
                     (Math.Abs(HoverRevealHost.Width - textWidth) > 0.01 ||
                      Math.Abs(HoverRevealClip.Rect.Width - textWidth) > 0.01))
            {
                HoverRevealClip.BeginAnimation(RectangleGeometry.RectProperty, null);
                HoverRevealHost.Width = textWidth;
                HoverRevealClip.Rect = new Rect(0, 0, textWidth, HoverRevealHost.Height);
            }

            UpdateTaskbarProgress(advanceLyrics: false);
            _lastAnchorWidth = UpdateMediaTextCentering(primaryLength, textLeft, textWidth);
            ApplyMarqueeLayout(_lastAnchorWidth);
        }

        private CapsuleOutline _screenEdges;
        private bool UsesCustomShell => _currentMode == WindowMode.Taskbar && _isConnected && ActiveSystemStyle is null &&
            SurfaceExperience.Shape != CapsuleShape.Pill;

        internal void SetScreenEdges(CapsuleOutline edges)
        {
            if (_screenEdges == edges) return;
            _screenEdges = edges;
            if (SurfaceExperience.Shape == CapsuleShape.Docked) SyncCapsuleShellGeometry();
        }

        private void SyncCapsuleShellGeometry(double fallbackWidth = double.NaN, double fallbackHeight = double.NaN)
        {
            double width = double.IsFinite(fallbackWidth) && fallbackWidth > 0
                ? fallbackWidth
                : (double.IsFinite(MainBorder.Width) && MainBorder.Width > 0 ? MainBorder.Width : MainBorder.ActualWidth);
            double height = double.IsFinite(fallbackHeight) && fallbackHeight > 0
                ? fallbackHeight
                : (double.IsFinite(MainBorder.Height) && MainBorder.Height > 0 ? MainBorder.Height : MainBorder.ActualHeight);
            if (double.IsFinite(width) && width > 0 && double.IsFinite(height) && height > 0)
            {
                CornerRadius? shape = UsesCustomShell ? _screenEdges.Resolve(SurfaceExperience, width, height) : null;
                if (shape is { } corners)
                {
                    MainBorder.CornerRadius = TopBorder.CornerRadius = corners;
                    AmbientGlow.CornerRadius = CapsuleGlowPolicy.ResolveInnerCornerRadius(corners);
                    ArtworkAuroraGlow.CornerRadius = AmbientGlow.CornerRadius;
                }
                double radius = shape.HasValue ? 0 : ResolveCapsuleCornerRadius().TopLeft;
                CapsuleRimGlow.HostCornerRadius = CapsuleGradFlow.HostCornerRadius =
                    CapsuleUpdateLayer.HostCornerRadius = CapsuleVolumeWaterLayer.HostCornerRadius = radius;
                CapsuleRimGlow.UpdateShellGeometry(new Size(width, height), shape);
                CapsuleVolumeWaterLayer.SetOutline(shape, CapsuleRimGlow.ShellGeometry);
                CapsuleUpdateLayer.Clip = CapsuleGradFlow.Clip = shape.HasValue ? CapsuleRimGlow.ShellGeometry : null;
            }
        }

        private void ApplyVerticalTaskbarGeometry(double primaryLength)
        {
            var experience = SettingsManager.Current.TaskbarExperience.Normalize();
            var restVisibility = ResolveRestVisibility(experience);
            // Vertical taskbars have no horizontal text span; keep the disc visible while connected even if HideCapsuleArtwork is enabled so the vertical capsule never becomes blank.
            var artworkVisible = _isConnected || TaskbarRestLayoutPolicy.IsVisible(TaskbarRestComponent.Artwork, restVisibility);
            _isRestLayerEmpty = !artworkVisible;

            ApplyRestComponentVisibility(new TaskbarRestLayout([], 0));
            CancelProgressScrub(immediate: true);
            TaskbarRestProgressHitRail.Visibility = Visibility.Collapsed;
            TaskbarRestProgressHitRail.IsHitTestVisible = false;
            IsSpectrumComponentVisible = false;
            IsPerformanceComponentVisible = false;
            CapsuleRimGlow.ReadingDimRect = Rect.Empty;

            double barWidth = MainBorder.Width > 0 ? MainBorder.Width : TaskbarVerticalLayout.WidthDip;
            double barHeight = double.IsFinite(primaryLength) && primaryLength > 0
                ? primaryLength
                : (MainBorder.Height > 0 ? MainBorder.Height : barWidth);
            bool showRestProgress = _isConnected && _snapshot.Duration > 0 && experience.RestProgressVisible;
            bool compactPureCover = _isConnected
                ? TaskbarVerticalLayout.UsesCompactPureCover(barWidth, barHeight, showRestProgress, VerticalPrimaryTextHeightDip)
                : TaskbarVerticalLayout.UsesCompactPureCover(barWidth);
            if (_compactVerticalCover != compactPureCover)
            {
                _compactVerticalCover = compactPureCover;
                if (_isConnected)
                {
                    _wheelResultShown = false;
                    RefreshWheelTooltip();
                }
            }
            var textGeometry = TaskbarVerticalLayout.ResolveTextGeometry(barWidth, showRestProgress);
            var border = MainBorder.BorderThickness;
            double innerWidth = Math.Max(16, barWidth - border.Left - border.Right);
            double innerHeight = Math.Max(0, barHeight - border.Top - border.Bottom);

            var capsuleRadius = ResolveCapsuleCornerRadius();
            MainBorder.CornerRadius = capsuleRadius;
            TopBorder.CornerRadius = capsuleRadius;
            SyncCapsuleShellGeometry(barWidth, barHeight);
            var innerRadius = CapsuleGlowPolicy.ResolveInnerCornerRadius(capsuleRadius);
            AmbientGlow.CornerRadius = innerRadius;
            if (ArtworkAuroraGlow is not null)
                ArtworkAuroraGlow.CornerRadius = innerRadius;

            double discInset = compactPureCover
                ? Math.Clamp(innerWidth * 0.08, 1.5, 4.0)
                : textGeometry.DiscInset;
            double discSize = _isConnected && !compactPureCover
                ? textGeometry.DiscSize
                : Math.Clamp(Math.Min(innerWidth, innerHeight) - 2 * discInset, Math.Min(TaskbarVerticalLayout.MinimumDiscSizeDip, innerHeight), 56);
            double discRadius = discSize / 2.0;
            SongImageBorder.Width = discSize;
            SongImageBorder.Height = discSize;
            ApplyCoverShape(discSize);
            if (SongImage.Stretch != Stretch.UniformToFill)
                SongImage.Stretch = Stretch.UniformToFill;

            double discLeft = Math.Max(0, (innerWidth - discSize) / 2.0);
            double discTop = _isConnected && !compactPureCover
                ? discInset
                : Math.Max(0, (innerHeight - discSize) / 2.0);
            SetRestComponentVisible(SongImageBorder, artworkVisible);
            if (ArtworkAuroraGlow is not null)
                ArtworkAuroraGlow.Visibility = artworkVisible ? Visibility.Visible : Visibility.Collapsed;
            Canvas.SetLeft(SongImageBorder, discLeft);
            Canvas.SetTop(SongImageBorder, discTop);
            SongImageBorder.Margin = new Thickness(0);

            if (ArtworkAuroraBrush is not null)
            {
                var centerX = discLeft + discRadius;
                var centerY = discTop + discRadius;
                var haloRadius = discRadius + (compactPureCover ? 2.5 : 4.0);
                _baseAuroraRadius = haloRadius;
                ArtworkAuroraBrush.Center = new Point(centerX, centerY);
                ArtworkAuroraBrush.GradientOrigin = new Point(centerX, centerY);
                if (!_auroraPulsing)
                {
                    ArtworkAuroraBrush.RadiusX = haloRadius;
                    ArtworkAuroraBrush.RadiusY = haloRadius;
                }
            }

            if (compactPureCover)
            {
                // 竖栏过窄或剩余高度不足时只保留居中封面，悬停显示完整歌名或歌词。
                // Narrow or short sidebars keep a centered cover with a track or lyric tooltip.
                SetRestComponentVisible(SongInfoStackPanel, false);
                SongInfoHoverOverlay.Visibility = Visibility.Collapsed;
                TaskbarRestProgress.Visibility = Visibility.Collapsed;
                TaskbarDirectFullPanelHandle.Visibility = Visibility.Collapsed;
                TaskbarDirectFullPanelHandle.IsHitTestVisible = false;
                UpdateVerticalPauseBadge();
                UpdateCapsuleRimSource();
                var compactDiscCenter = new Point(discLeft + discRadius + border.Left, discTop + discRadius + border.Top);
                CapsuleKineticStageLayer.SetStageGeometry(compactDiscCenter, discRadius, Rect.Empty);
                return;
            }

            UpdateVerticalPauseBadge();
            const double textSideInset = TaskbarVerticalLayout.TextSideInset;
            double textWidth = Math.Max(20, innerWidth - 2 * textSideInset);
            double textTop = textGeometry.TextTop;
            double textHeight = Math.Max(0, innerHeight - textTop - textGeometry.BottomReserve);
            bool showText = _isConnected;
            // Hidden 保留歌手的自然测量高度。歌名靠上以免居中时被不可见的第二行顶出。
            // Keep the artist measurable. Align the title to the top when the second row does not fit.
            bool titleOnly = showText && ShowArtistRow && SongMetadataPanel.Visibility == Visibility.Visible &&
                             !textGeometry.Fits(barHeight, VerticalFullTextHeightDip);
            if (ShowArtistRow)
                SongArtistContainer.Visibility = titleOnly ? Visibility.Hidden : Visibility.Visible;
            SongMetadataPanel.VerticalAlignment = titleOnly ? VerticalAlignment.Top : VerticalAlignment.Center;

            SetRestComponentVisible(SongInfoStackPanel, showText);
            Canvas.SetLeft(SongInfoStackPanel, textSideInset);
            Canvas.SetTop(SongInfoStackPanel, textTop);
            SongInfoStackPanel.Width = textWidth;
            SongInfoStackPanel.Height = textHeight;
            FitTaskbarFonts(textWidth);
            ConfigureVerticalTextColumn(textWidth);

            Canvas.SetLeft(SongInfoHoverOverlay, textSideInset);
            Canvas.SetTop(SongInfoHoverOverlay, textTop);
            SongInfoHoverOverlay.Width = textWidth;
            SongInfoHoverOverlay.Height = textHeight;

            double progressInset = Math.Clamp(innerWidth * 0.18, 6, 12);
            TaskbarRestProgress.Width = double.NaN;
            TaskbarRestProgress.Margin = new Thickness(progressInset, 0, progressInset, 4);

            double handleWidth = Math.Max(18, innerWidth - 12);
            TaskbarDirectFullPanelHandle.Width = handleWidth;
            TaskbarDirectFullPanelHandle.Height = 8;
            TaskbarDirectFullPanelHandle.VerticalAlignment = _taskbarEdge == TaskbarEdge.Top ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            TaskbarDirectFullPanelHandle.Margin = new Thickness(Math.Max(0, (innerWidth - handleWidth) / 2.0), 0, 0, 0);
            UpdateDirectFullPanelHandle();

            UpdateCapsuleRimSource();
            var stageDiscCenter = new Point(discLeft + discRadius + border.Left, discTop + discRadius + border.Top);
            var stageReadingRect = showText
                ? new Rect(textSideInset + border.Left, textTop + border.Top, textWidth, textHeight)
                : Rect.Empty;
            CapsuleKineticStageLayer.SetStageGeometry(stageDiscCenter, discRadius, stageReadingRect);
            CapsuleRimGlow.ReadingDimRect = stageReadingRect;
            UpdateTaskbarProgress(advanceLyrics: false);
        }

        internal double FitVerticalSlot(double width, double availableHeight) =>
            TaskbarVerticalLayout.FitSlot(width, availableHeight,
                _snapshot.Duration > 0 && SettingsManager.Current.TaskbarExperience.RestProgressVisible,
                VerticalPrimaryTextHeightDip, VerticalFullTextHeightDip);

        private void ConfigureVerticalTextColumn(double textWidth)
        {
            SongTitleContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
            SongArtistContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
            SongLyricsContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
            SongLyricsSecondaryContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
            SongTitleContainer.Width = SongArtistContainer.Width = SongLyricsContainer.Width = SongLyricsSecondaryContainer.Width = textWidth;
            SongTitle.Width = BalancedSideCaption(SongTitle.Text, textWidth, SongTitle.FontSize);
            SongArtist.Width = BalancedSideCaption(SongArtist.Text, textWidth, SongArtist.FontSize);
            SongLyrics.Width = SongLyricsSecondary.Width = textWidth;
            SongLyricsHighlight.SetCurrentValue(FrameworkElement.WidthProperty, textWidth);
            if (SongLyricsActiveGlow is not null)
                SongLyricsActiveGlow.SetCurrentValue(FrameworkElement.WidthProperty, textWidth);
            SongTitleContainer.Height = SongArtistContainer.Height = double.NaN;
            SongTitleContainer.MinHeight = 0;
            SongLyricsContainer.ClearValue(FrameworkElement.HeightProperty);
            SongLyricsSecondaryContainer.ClearValue(FrameworkElement.HeightProperty);
            SongMetadataPanel.Margin = new Thickness(0);
            SongLyricsPanel.Margin = new Thickness(0);
            SongLyricsPanel.VerticalAlignment = VerticalAlignment.Top;
        }

        /// <summary>
        /// 任务栏胶囊的圆角半径：横向为胶囊高度的一半，竖向空闲为圆形、连接媒体时为柔和圆角卡片以避免底部换行文字被裁切。
        /// Taskbar capsule radius: half the capsule height in horizontal mode, full circle when vertical idle, and a soft rounded rectangle when connected vertically so wrapped text is never clipped by a semicircular bottom cap.
        /// </summary>
        private CornerRadius ResolveCapsuleCornerRadius()
        {
            if (ActiveSystemStyle is not null && _isConnected && !IsCompactVerticalPureCover)
                return new CornerRadius(6);
            if (UsesCustomShell && double.IsFinite(MainBorder.Width) && double.IsFinite(MainBorder.Height))
                return _screenEdges.Resolve(SurfaceExperience, MainBorder.Width, MainBorder.Height);
            if (!_isVertical)
                return new CornerRadius(ResolveHorizontalTaskbarHeight() / 2);

            double minDim = Math.Min(MainBorder.Width, MainBorder.Height);
            if (!_isConnected || minDim <= 0 || IsCompactVerticalPureCover)
                return new CornerRadius(Math.Max(0, minDim / 2));

            return new CornerRadius(Math.Clamp(minDim * 0.32, 10, 16));
        }

        private double NormalTaskbarHeight => CurrentLayout?.Canvas.Height ?? TaskbarHorizontalLayout.HeightDip;

        private double ResolveHorizontalTaskbarHeight() => MainBorder.Height > 0
            ? MainBorder.Height
            : TaskbarHorizontalLayout.HeightDip;

        private double ResolveHorizontalTaskbarContentHeight() =>
            Math.Max(0, ResolveHorizontalTaskbarHeight() - MainBorder.BorderThickness.Top - MainBorder.BorderThickness.Bottom);

        /// <summary>跑马灯重放路径应使用的宽度：与主几何路径写入的锚定宽保持一致，尚未计算过时退回面板当前宽度。
        /// 各重放路径若各写各的宽度，文本就会在两次重排之间来回跳位。
        /// Width the marquee replay paths should apply: the same anchor the main geometry pass wrote, falling back to the
        /// panel's current width before the anchor has ever been computed. Replay paths writing widths of their own would make
        /// the text jump between relayouts.</summary>
        private double ResolveMarqueeReplayWidth() =>
            _lastAnchorWidth > 0
                ? _lastAnchorWidth
                : (double.IsFinite(SongInfoStackPanel.Width) && SongInfoStackPanel.Width > 0 ? SongInfoStackPanel.Width : 0);

        /// <summary>
        /// 歌词与标题文本的对齐与锚定：
        /// 容器（点击/命中区域）始终铺满文字区；文本元素按用户的对齐设置渲染，居中时按内容实测收拢留白
        /// （<see cref="MediaTextAnchorPolicy"/>，封顶每侧 28 DIP），短文本锚向封面一侧，长文本铺满并接入跑马灯系统。
        /// Alignment and anchoring for the lyric and title text: the containers (click and hit-test areas) always span the
        /// whole text zone, while the text elements render per the user's alignment; centred lines reclaim slack around the
        /// measured content (MediaTextAnchorPolicy, 28 DIP per side), anchoring short text towards the artwork, and long text
        /// fills the zone and joins the marquee.
        /// </summary>
        /// <returns>本次生效的居中锚定宽度：对齐方式为居中时按内容实测收拢留白，其余对齐等于文字区宽度。
        /// 跑马灯必须用它，文本元素的宽度与它一致才不会在两次重排之间跳位。</returns>
        private double UpdateMediaTextCentering(double primaryLength, double textLeft, double textWidth)
        {
            if (_currentMode != WindowMode.Taskbar || _isVertical || !double.IsFinite(primaryLength) || primaryLength <= 0)
                return textWidth;

            _lastPrimaryLength = primaryLength;
            _lastTextLeft = textLeft;
            _lastTextWidth = textWidth;
            if (textWidth <= 0)
                return 0;

            var settings = SettingsManager.Current;
            var experience = settings.TaskbarExperience.Normalize();
            var showLyrics = ShowCurrentLyric;

            var lyricsAlignment = settings.LyricsTextAlignment switch
            {
                LyricsTextAlignment.Left => TextAlignment.Left,
                LyricsTextAlignment.Right => TextAlignment.Right,
                _ => TextAlignment.Center
            };

            var metadataAlignment = experience.MediaTextAlignment switch
            {
                TaskbarMediaTextAlignment.Center => TextAlignment.Center,
                TaskbarMediaTextAlignment.Right => TextAlignment.Right,
                _ => TextAlignment.Left
            };

            // 居中模式下容器水平居中，留白在封面与频谱两侧严格对称分配，消除原先靠左锚定导致的左侧过窄、右侧留空巨大的排版失衡；
            // 左对齐与右对齐按各自极性贴边对齐。
            // In centered mode, the container is horizontally centered so that margin slack is strictly symmetrical
            // between the artwork on the left and the spectrum on the right, eliminating the lopsided spacing.
            var anchorWidth = textWidth;
            var centring = showLyrics ? lyricsAlignment : metadataAlignment;
            var anchored = false;
            if (centring == TextAlignment.Center && !showLyrics)
            {
                anchorWidth = MediaTextAnchorPolicy.ResolveCenteredWidth(textWidth, _measuredMediaTextWidth);
                anchored = anchorWidth < textWidth;
            }

            var containerAlignment = centring switch
            {
                TextAlignment.Center => HorizontalAlignment.Center,
                TextAlignment.Right => HorizontalAlignment.Right,
                _ => HorizontalAlignment.Left
            };

            if (showLyrics)
            {
                SongLyricsContainer.HorizontalAlignment = containerAlignment;
                ApplyDualLyricSpacing();
                SongLyricsContainer.Width = anchorWidth;
                SongLyrics.Width = anchorWidth;
                ApplyConfiguredTextAlignment(SongLyrics, lyricsAlignment);
                SongLyricsHighlight.SetCurrentValue(System.Windows.Controls.TextBlock.TextAlignmentProperty, SongLyrics.TextAlignment);
                SongLyricsHighlight.SetCurrentValue(FrameworkElement.WidthProperty, anchorWidth);
                if (SongLyricsActiveGlow is not null)
                {
                    SongLyricsActiveGlow.SetCurrentValue(System.Windows.Controls.TextBlock.TextAlignmentProperty, SongLyrics.TextAlignment);
                    SongLyricsActiveGlow.SetCurrentValue(FrameworkElement.WidthProperty, anchorWidth);
                }

                SongLyricsSecondaryContainer.HorizontalAlignment = containerAlignment;
                SongLyricsSecondaryContainer.Width = anchorWidth;
                SongLyricsSecondary.Width = anchorWidth;
                ApplyConfiguredTextAlignment(SongLyricsSecondary, lyricsAlignment);
            }
            else if (HasNoticeArtist)
            {
                EnsureMeasuredMediaTextWidth();
                double space = Math.Max(0, textWidth - NoticeGap);
                double artistWidth = Math.Min(_noticeArtistWidth, Math.Max(space - _noticeTitleWidth, space * .36));
                SongTitle.Width = SongTitleContainer.Width = Math.Min(_noticeTitleWidth, space - artistWidth);
                SongArtist.Width = SongArtistContainer.Width = artistWidth;
                SongArtistContainer.Margin = new Thickness(NoticeGap, 0, 0, 0);
                ApplyConfiguredTextAlignment(SongTitle, TextAlignment.Left);
                ApplyConfiguredTextAlignment(SongArtist, TextAlignment.Left);
            }
            else
            {
                SongTitleContainer.HorizontalAlignment = containerAlignment;
                SongTitleContainer.Margin = new Thickness(0);
                SongTitleContainer.Width = anchorWidth;
                SongTitle.Width = anchorWidth;
                ApplyConfiguredTextAlignment(SongTitle, metadataAlignment);

                SongArtistContainer.HorizontalAlignment = containerAlignment;
                SongArtistContainer.Margin = new Thickness(0);
                SongArtistContainer.Width = anchorWidth;
                SongArtist.Width = anchorWidth;
                ApplyConfiguredTextAlignment(SongArtist, metadataAlignment);
            }

            return anchorWidth;
        }

        /// <summary>
        /// 按这次算出的布局把静置层各组件与封面的显隐写到视觉树上。
        ///
        /// 判据就是布局本身：某个组件不在 <paramref name="layout"/> 的 placements 里，说明这次它不可见（判据只有
        /// <see cref="TaskbarRestLayoutPolicy.IsVisible"/> 一处，这里 MUST NOT 再判一次，否则两处会漂）。
        ///
        /// 单独一个方法是因为布局引擎也会写这些元素的 `Visibility`（`LayoutRenderEngine.ApplyArtworkLayout` 按预设的
        /// `IsVisible` 写，而预设里它恒为 true），因此每次几何计算都必须重新断言一次，否则一次尺寸动画就会把用户的选择撤销。
        /// Writes the visibility of the rest-layer components and the artwork into the visual tree from the layout just computed.
        ///
        /// The layout is the decision: a component absent from <paramref name="layout"/>'s placements is not visible this time (the only rule is
        /// <see cref="TaskbarRestLayoutPolicy.IsVisible"/>, and it MUST NOT be judged a second time here or the two would drift).
        ///
        /// It is a method of its own because the layout engine writes these elements' `Visibility` as well (`LayoutRenderEngine.ApplyArtworkLayout`
        /// writes the preset's `IsVisible`, which is always true), so every geometry pass has to assert it again, otherwise one size animation
        /// undoes the user's choice.
        /// </summary>
        /// <param name="layout">这次算出的静置层布局。/ The rest-layer layout computed this time.</param>
        private void ApplyRestComponentVisibility(TaskbarRestLayout layout)
        {
            bool Visible(TaskbarRestComponent component) => layout.Find(component) is not null;

            var spectrumVisible = Visible(TaskbarRestComponent.Spectrum);
            IsSpectrumComponentVisible = spectrumVisible;
            var mediaControlsVisible = Visible(TaskbarRestComponent.MediaControls);
            // 性能组件与频谱同样由"外层悬停表面 + 内层外观"组成：显隐、命中测试与 hover 都落在外层，
            // 否则悬停表面的 1 DIP 留白点不到，hover 也会在光标移到边缘时闪断。
            // The performance component is built like the spectrum, with an outer hover surface and an inner look: visibility, hit testing, and
            // hover all belong to the outer one, otherwise the surface's one-DIP padding is not clickable and hover flickers at the edges.
            var performanceVisible = Visible(TaskbarRestComponent.Performance);
            IsPerformanceComponentVisible = performanceVisible;
            var outputDeviceVisible = Visible(TaskbarRestComponent.OutputDevice);
            var volumeVisible = Visible(TaskbarRestComponent.Volume);

            SetRestComponentVisible(TaskbarSpectrumHoverSurface, spectrumVisible);
            NotifyAudioPresentationChanged();
            SetRestComponentVisible(TaskbarMediaControlsHoverSurface, mediaControlsVisible);
            SetRestComponentVisible(TaskbarMediaControlsSurface, mediaControlsVisible);
            SetRestComponentVisible(TaskbarFavoriteHoverSurface, Visible(TaskbarRestComponent.Favorite));
            SetRestComponentVisible(TaskbarPerformanceHoverSurface, performanceVisible);
            SetRestComponentVisible(TaskbarPerformanceSurface, performanceVisible);
            SetRestComponentVisible(TaskbarOutputDeviceHoverSurface, outputDeviceVisible);
            SetRestComponentVisible(TaskbarOutputDeviceSurface, outputDeviceVisible);
            SetRestComponentVisible(TaskbarVolumeHoverSurface, volumeVisible);
            SetRestComponentVisible(TaskbarVolumeSurface, volumeVisible);

            // hover 高亮只收外层悬停表面：内层外观（性能块与两个圆形芯片）自己就带底色，对它跑一次 hover 动画会把底色
            // 淡成透明，再次显示时那一块就空了。
            // Only the outer hover surfaces get the hover wind-down: the inner looks (the performance chip and the two round buttons)
            // carry a background of their own, and running the hover animation on them fades that background to transparent, leaving a
            // blank spot the next time they are shown.
            if (!spectrumVisible)
                AnimateComponentHover(TaskbarSpectrumHoverSurface, false);
            if (!mediaControlsVisible)
                AnimateComponentHover(TaskbarMediaControlsHoverSurface, false);
            if (!performanceVisible)
                AnimateComponentHover(TaskbarPerformanceHoverSurface, false);
            if (!outputDeviceVisible)
                AnimateComponentHover(TaskbarOutputDeviceHoverSurface, false);
            if (!volumeVisible)
                AnimateComponentHover(TaskbarVolumeHoverSurface, false);

            // 封面与媒体文字按布局里的那一项决定；"没有媒体时显示"列表里没有勾音符时，封面框整块收起（不留空白框）。
            // The artwork and the media text follow their entry in the layout; with the note unchecked in the "shown without media" list the whole
            // box is collapsed rather than left blank.
            var artworkVisible = Visible(TaskbarRestComponent.Artwork);
            SetRestComponentVisible(SongImageBorder, artworkVisible);
            if (ArtworkAuroraGlow is not null)
                ArtworkAuroraGlow.Visibility = artworkVisible ? Visibility.Visible : Visibility.Collapsed;
            SetRestComponentVisible(SongInfoStackPanel, Visible(TaskbarRestComponent.MediaText));
            if (!artworkVisible)
                AnimateComponentHover(SongImageHoverOverlay, false);
        }

        /// <summary>
        /// 设置一个静置层组件元素的显隐与命中测试。视觉树里的元素成对出现（外层悬停表面 + 内层外观），因此两者一起写，
        /// 避免出现"外观点不到但还在吃点击"之类的半状态。
        /// Sets one rest-layer component element's visibility and hit testing. Elements come as a pair (an outer hover surface and an inner look),
        /// so both are written together, which rules out half-states such as an invisible look that still swallows clicks.
        /// </summary>
        /// <param name="element">组件元素。/ The component element.</param>
        /// <param name="visible">这次是否可见。/ Whether it is visible this time.</param>
        private static void SetRestComponentVisible(FrameworkElement element, bool visible)
        {
            element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            element.IsHitTestVisible = visible;
        }

        /// <summary>
        /// 解析这一次的静置层布局：顺序、显隐与每个组件的固定宽度都由设置与快照决定。
        /// Resolves this round's rest-layer layout: the order, the visibility, and each component's fixed width all come from the settings
        /// and the snapshot.
        /// </summary>
        /// <param name="experience">已归一化的静置层设置。/ Normalized rest-layer settings.</param>
        /// <param name="primaryLength">媒体栏当前长度（DIP）。/ Current bar length in DIP.</param>
        private TaskbarRestLayout ResolveRestLayout(in TaskbarExperienceSettings experience, double primaryLength)
        {
            var visibility = ResolveRestVisibility(experience);
            if (primaryLength < NormalTaskbarHeight)
            {
                if (primaryLength < MinimumRecordSlotDip ||
                    !TaskbarRestLayoutPolicy.IsVisible(TaskbarRestComponent.Artwork, visibility))
                    return new TaskbarRestLayout([], 0);

                var inner = primaryLength - MainBorder.BorderThickness.Left - MainBorder.BorderThickness.Right;
                var disc = SongImageBorder.Width;
                return new TaskbarRestLayout([new(TaskbarRestComponent.Artwork, (inner - disc) / 2, disc)], primaryLength);
            }

            var metrics = ResolveRestMetrics(experience.Density);
            var visible = TaskbarRestLayoutPolicy.ResolveOrder(experience.RestComponentOrder)
                .Where(component => TaskbarRestLayoutPolicy.IsVisible(component, visibility)).ToList();
            var availableWidth = Math.Max(0, primaryLength);
            (double Leading, double Trailing) Insets() => TaskbarRestMetrics.Insets(visible,
                ResolveHorizontalTaskbarHeight(), ArtworkScale, EqualArtworkInsets, MainBorder.BorderThickness.Left);
            var (leadingInset, endInset) = Insets();
            int originalCount = visible.Count;
            metrics = metrics with { TrailingInset = endInset };
            var sectionGap = TaskbarExperiencePolicy.ResolveSectionGap(experience.Density, experience.ComponentSpacingDip);
            var hoverMinimum = ResolveHoverLayerMinimumWidth(experience);
            var protectedTextWidth = Math.Max(TaskbarCompactTextWidth, hoverMinimum);
            var settings = SettingsManager.Current;
            var showLyrics = ShowCurrentLyric;
            var alignment = showLyrics
                ? (settings.LyricsTextAlignment switch
                {
                    LyricsTextAlignment.Left => TaskbarMediaTextAlignment.Left,
                    LyricsTextAlignment.Right => TaskbarMediaTextAlignment.Right,
                    _ => TaskbarMediaTextAlignment.Center
                })
                : experience.MediaTextAlignment;

            var fit = metrics.Fit(visible, _isConnected, availableWidth, leadingInset, _measuredMediaTextWidth, sectionGap);
            if (_fullscreenTransport && fit.PlayOnly)
            {
                // Sacrifice optional widgets before either skip button in a narrow interactive overlay.
                visible.RemoveAll(item => item is not (TaskbarRestComponent.Artwork or TaskbarRestComponent.MediaText or TaskbarRestComponent.MediaControls));
                fit = metrics.Fit(visible, _isConnected, availableWidth, leadingInset, _measuredMediaTextWidth, sectionGap);
            }
            double WidthOf(TaskbarRestComponent component) => fit.PlayOnly && component == TaskbarRestComponent.MediaControls
                ? metrics.PlayOnlyWidth : metrics.WidthOf(component);
            if (fit.IconsOnly)
            {
                double innerWidth = primaryLength - MainBorder.BorderThickness.Left - MainBorder.BorderThickness.Right;
                return TaskbarRestLayoutPolicy.ArrangeIcons(visible, WidthOf, innerWidth, sectionGap);
            }

            // An optional control can disappear from either side of the cover during Fit.
            if (visible.Count != originalCount)
            {
                (leadingInset, endInset) = Insets();
                metrics = metrics with { TrailingInset = endInset };
            }
            var layout = TaskbarRestLayoutPolicy.Arrange(
                visible, WidthOf, static _ => true,
                leadingInset,
                availableWidth,
                sectionGap,
                metrics.TrailingInset,
                // In follow-content mode the shell supplies the animated text space. Keep the tail attached
                // to that space rather than jumping to the new measured width before the shell catches up.
                showLyrics ? null :
                    _isConnected && _measuredMediaTextWidth > 0 ? Math.Max(_measuredMediaTextWidth + 10, hoverMinimum) : null,
                alignment,
                protectedTextWidth);

            // Keep the lyric/title and their shared rail clear of the record's bright rim.
            // Consume space inside the text slot so transport widgets keep their anchors.
            bool hasArtwork = layout.Find(TaskbarRestComponent.Artwork) is not null;
            if (hasArtwork || showLyrics)
            {
                bool coverAfterText = layout.Find(TaskbarRestComponent.Artwork) is { } art && art.Left >= layout.TextLeft + layout.TextWidth;
                var leading = hasArtwork && !coverAfterText ? 4.0 : 0;
                var trailing = coverAfterText ? 4.0 : 0;
                if (showLyrics)
                {
                    // Introduce breathing room progressively so a narrow host keeps its reading width.
                    var room = Math.Clamp((layout.TextWidth - 80) / 60, 0, 1);
                    leading += 3 * room;
                    trailing += 4 * room;
                }
                double spare = layout.TextWidth >= hoverMinimum ? layout.TextWidth - hoverMinimum : layout.TextWidth;
                var inset = Math.Min(leading, spare);
                trailing = Math.Min(trailing, spare - inset);
                layout = layout with
                {
                    Placements = layout.Placements.Select(placement =>
                        placement.Component == TaskbarRestComponent.MediaText
                            ? placement with { Left = placement.Left + inset, Width = Math.Max(0, placement.Width - inset - trailing) }
                            : placement).ToArray()
                };
            }
            return BalanceSpectrumSpacing(layout, alignment, sectionGap, fit.PlayOnly);
        }

        private TaskbarRestLayout BalanceSpectrumSpacing(
            TaskbarRestLayout layout, TaskbarMediaTextAlignment alignment, double sectionGap, bool playOnly)
        {
            const double marqueeClearance = 4;
            if (_measuredMediaTextWidth <= marqueeClearance)
                return layout;

            for (int index = 1; index < layout.Placements.Count - 1; index++)
            {
                var text = layout.Placements[index - 1];
                var spectrum = layout.Placements[index];
                var transport = layout.Placements[index + 1];
                if (text.Component != TaskbarRestComponent.MediaText || spectrum.Component != TaskbarRestComponent.Spectrum ||
                    transport.Component != TaskbarRestComponent.MediaControls)
                    continue;

                var visibleTextWidth = Math.Min(text.Width, _measuredMediaTextWidth - marqueeClearance);
                var textSlack = text.Width - visibleTextWidth;
                var textRight = text.Right - (alignment switch
                {
                    TaskbarMediaTextAlignment.Center => textSlack / 2,
                    TaskbarMediaTextAlignment.Right => 0,
                    _ => textSlack
                });
                var slotGap = transport.Left - spectrum.Right;
                // The frequency bars have 1 DIP of inset while the centered transport glyphs
                // begin about 9 DIP into their 24-DIP targets, or 8 DIP for play alone.
                var textGap = spectrum.Left + SpectrumPresentationPolicy.SurfacePaddingDip - textRight;
                var transportGap = slotGap + SpectrumPresentationPolicy.SurfacePaddingDip + (playOnly ? 8 : 9);
                var maximumOffset = Math.Max(0, slotGap - Math.Max(0, sectionGap - 2));
                var offset = Math.Clamp((transportGap - textGap) / 2, 0, maximumOffset);
                if (offset <= 0)
                    return layout;

                var placements = layout.Placements.ToArray();
                placements[index] = spectrum with { Left = spectrum.Left + offset };
                return layout with { Placements = placements };
            }

            return layout;
        }

        private double ResolveHoverLayerMinimumWidth(in TaskbarExperienceSettings experience) =>
            !UsesGameLayout(experience) && experience.HoverLayerEnabled
                ? TaskbarExperiencePolicy.CalculateHoverLayerWidth(
                    experience.HoverControls,
                    _snapshot.Duration > 0,
                    experience.Density,
                    experience.ComponentSpacingDip)
                : 0;

        private bool CanFitTaskbarHoverLayer(in TaskbarExperienceSettings experience)
        {
            double required = ResolveHoverLayerMinimumWidth(experience);
            return required > 0 && SongInfoStackPanel.Visibility == Visibility.Visible &&
                   SongInfoStackPanel.Width + 0.01 >= required;
        }

        internal bool IsAutomaticOverlay { get; init; }
        private bool UsesGameLayout(in TaskbarExperienceSettings settings) =>
            _compactGame || (IsAutomaticOverlay && settings.GameModeEnabled);

        private bool _fullscreenTransport, _compactGame, _gameTitle, _trackNotice;
        private const double NoticeGap = 8;
        private double _noticeTitleWidth, _noticeArtistWidth;
        private bool HasNoticeArtist => _trackNotice && !string.IsNullOrWhiteSpace(_snapshot.Artist);
        private bool ShowCurrentLyric =>
            !_gameTitle && SettingsManager.Current.LyricsEnabled && !string.IsNullOrEmpty(_activeLyric);

        internal void SetGameText(bool compact, bool showTitle, bool trackNotice = false)
        {
            showTitle &= compact;
            if (_compactGame == compact && _gameTitle == showTitle && _trackNotice == trackNotice) return;
            if (_trackNotice != trackNotice)
            {
                _trackNotice = trackNotice;
                _measuredMediaTextKey = default;
                SongMetadataPanel.Orientation = trackNotice ? Orientation.Horizontal : Orientation.Vertical;
                SongArtistContainer.Visibility = HasNoticeArtist ? Visibility.Visible : Visibility.Collapsed;
                SongArtist.Opacity = trackNotice ? .76 : .5;
                if (_isConnected)
                {
                    ApplySongTitleText(ResolveCurrentTitleText());
                    ApplyTaskbarSectionGeometry(ResolveCurrentPrimaryLength());
                }
            }
            _compactGame = compact;
            _gameTitle = showTitle;
            if (!_isConnected) return;
            ApplyLyricPresentation(animate: false);
            UpdateTaskbarProgress(advanceLyrics: false);
        }

        internal void SetFullscreenTransport(bool visible)
        {
            if (_fullscreenTransport == visible) return;
            _fullscreenTransport = visible;
            ApplyTaskbarSectionGeometry(ResolveCurrentPrimaryLength());
        }

        /// <summary>把当前设置与快照解析成静置层显隐判定所需的输入。/ Resolves the current settings and snapshot into the rest-layer visibility inputs.</summary>
        private TaskbarRestLayoutPolicy.Visibility ResolveRestVisibility(in TaskbarExperienceSettings experience) =>
            // Full games keep the musical layout, but only show buttons that
            // the overlay actually accepts. Desktop widgets remain on the taskbar.
            UsesGameLayout(experience) ? new(_isConnected, experience.IdleComponents,
                !_compactGame && experience.SpectrumVisible, false, false, false,
                _fullscreenTransport, experience.HideCapsuleArtwork) : new(
                _isConnected,
                experience.IdleComponents,
                // 用户可在待机保留频谱的位置，暂停或无法采集播放器时只画静止基线。
                // Idle layouts can reserve the spectrum slot even when the player's level is unavailable.
                experience.SpectrumVisible,
                experience.PerformanceVisible,
                experience.OutputDeviceVisible,
                experience.VolumeVisible,
                _fullscreenTransport || experience.MediaControlsVisible,
                experience.HideCapsuleArtwork,
                experience.FavoriteVisible && _favoriteState.IsVisible);

        private TaskbarRestMetrics ResolveRestMetrics(TaskbarInformationDensity density) =>
            new(SongImageBorder.Width, SpectrumSurfaceWidth, TaskbarDensityMetrics.From(density).ButtonSize,
                TaskbarRestPlayPauseButton.Width);

        internal bool MatchesCornerInsets { get; private set; }

        // A detached capsule keeps its own finish and width. Match the space available for text,
        // even if the host was height-limited or used the full borderless corner.
        internal void ApplyFloatingLayout(TaskBarMediaControl? dock)
        {
            MatchesCornerInsets = dock?.CornerHidesBackground == true;
            double thickness = dock?.CurrentLayout is { Orientation: LayoutOrientation.Horizontal } layout
                ? layout.Canvas.Height / TaskbarHorizontalLayout.HeightDip * 100
                : SettingsManager.Current.LayoutThicknessScalePercent;
            ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal,
                SettingsManager.Current.LayoutLengthScalePercent, thickness);
        }

        private void SyncTaskbarBorderThickness()
        {
            if (_currentMode != WindowMode.Taskbar)
                return;

            // 先于 ApplyTaskbarSectionGeometry 落地权威边框厚度，确保 contentHeight、封面同心圆顶距与文字/播控中轴完全一致。
            // Commit the authoritative border thickness before ApplyTaskbarSectionGeometry so contentHeight, concentric disc top, and row centering stay exact.
            var target = _isConnected && !CornerHidesBackground && !MatchesCornerInsets
                ? new Thickness(TaskbarVerticalLayout.ConnectedBorderDip) : new Thickness(0);
            if (MainBorder.BorderThickness != target)
                MainBorder.BorderThickness = target;
        }

        private static void PlaceRestWidget(Border surface, TaskbarRestPlacement? placement, double contentHeight)
        {
            if (placement is not { } value)
            {
                return;
            }

            surface.Width = value.Width;
            surface.ClearValue(FrameworkElement.HeightProperty);
            surface.MaxHeight = contentHeight;
            surface.VerticalAlignment = VerticalAlignment.Center;
            surface.Margin = new Thickness(value.Left, 0, 0, 0);
            if (surface.Child is FrameworkElement widget)
                widget.MaxHeight = contentHeight;
        }

        /// <summary>
        /// 静置层各组件的 hover 块在横轴（横向任务栏就是高度）上的尺寸：与文字区的悬停块一致，
        /// 取值失败时退回到整条媒体栏的内高，避免 hover 块塌成一条线。
        /// Cross-axis extent of the rest layer's hover blocks, which for a horizontal taskbar is the height: it matches the text region's
        /// hover block and falls back to the bar's inner height when the value is unusable, so a hover block never collapses to a line.
        /// </summary>
        private double ResolveRestHoverHeight()
        {
            var height = SongInfoStackPanel.Height;
            if (double.IsFinite(height) && height > 0)
                return height;

            var barHeight = MainBorder.Height;
            return double.IsFinite(barHeight) && barHeight > 2 ? barHeight - 2 : 0;
        }

        private bool UseRoundedCover => _currentMode == WindowMode.Taskbar && _isConnected &&
            SettingsManager.Current.TaskbarExperience.RoundedCapsuleArtwork && SongImage.ImageSource is not null;

        private bool KeepCoverStill => UseRoundedCover || (_currentMode == WindowMode.Taskbar && !_isVertical &&
            SettingsManager.Current.TaskbarExperience.CapsuleArtworkStatic);

        private void ApplyCoverShape(double size)
        {
            bool square = UseRoundedCover;
            double radius = square ? Math.Min(CapsuleOutline.ArtworkRadius, size / 2) : size / 2;
            var corners = new CornerRadius(radius);
            SongImageBorder.CornerRadius = SongImageHoverOverlay.CornerRadius = corners;
            if (square)
            {
                if (SongImageDiscArtwork.Clip is not RectangleGeometry clip || clip.Rect.Width != size)
                    SongImageDiscArtwork.Clip = new RectangleGeometry(new Rect(0, 0, size, size), radius, radius);
                if (_artworkSpinActive) StopArtworkSpinForUnload();
                ResetCoverTurn();
                RestDiscReflection(false);
            }
            else
            {
                SongImageBorderClip.Center = new Point(radius, radius);
                SongImageBorderClip.RadiusX = SongImageBorderClip.RadiusY = radius;
                if (!ReferenceEquals(SongImageDiscArtwork.Clip, SongImageBorderClip))
                    SongImageDiscArtwork.Clip = SongImageBorderClip;
            }
        }

        /// <summary>
        /// 按封面自身的宽高比调整封面框：高度取布局引擎给的尺寸，宽度按比例算，因此视频类宽封面不再被裁掉左右两边、
        /// 竖版封面也不再被裁掉上下两边。比例超出允许范围时改用 <see cref="Stretch.Uniform"/>（留白也不裁切）。
        /// 只作用于任务栏横向模式：其余模式（竖向任务栏、灵动岛）的封面尺寸仍由布局引擎唯一决定。
        /// Adjusts the artwork box to the artwork's own aspect: the height comes from the layout engine and the width follows the ratio, so a
        /// wide video cover is no longer cropped left and right and a portrait cover is no longer cropped top and bottom. Beyond the allowed
        /// range it switches to <see cref="Stretch.Uniform"/>, which letterboxes instead of cropping. This only applies to the horizontal
        /// taskbar: in the other modes (vertical taskbar, dynamic island) the artwork size stays the layout engine's decision alone.
        /// </summary>
        private void ApplyTaskbarArtworkAspect()
        {
            // The island layout chooses its own diameter. Resize the clip too, or the original
            // 32-DIP mask cuts the bottom and right of a 40/66-DIP album.
            var discSize = _isVertical || _currentMode != WindowMode.Taskbar
                ? SongImageBorder.Width : ResolveTaskbarDiscSize(ResolveHorizontalTaskbarHeight(), ArtworkScale);
            if (!double.IsFinite(discSize) || discSize <= 0) return;
            if (Math.Abs(SongImageBorder.Width - discSize) > 0.01)
                SongImageBorder.Width = discSize;
            if (Math.Abs(SongImageBorder.Height - discSize) > 0.01)
                SongImageBorder.Height = discSize;

            ApplyCoverShape(discSize);
            if (SongImage.Stretch != Stretch.UniformToFill)
                SongImage.Stretch = Stretch.UniformToFill;
        }

        /// <summary>当前是否有已连接且正在播放的媒体。/ Indicates whether connected media is currently playing.</summary>
        public bool IsPlaying => _isConnected && !_isPaused;

        // Keep the clicked playback state and clock together until a source snapshot takes over.
        private readonly MediaPlaybackExpectation _transportPlayback = new();
        private int _playbackRequest;
        private MediaSnapshot EffectiveSnapshot => _transportPlayback.Present(_snapshot);
        private bool BelievedPlaying => NativeMediaTransport.IsAppleMusic(_snapshot.SourceId)
            ? _snapshot.IsPlaying : _transportPlayback.PendingPlaying ?? _snapshot.IsPlaying;

        /// <summary>
        /// 按宿主传达的后台剪枝档位停止或恢复本控件自己的计时器。
        /// Stops or restores this control's own timers for the background prune level the host publishes.
        ///
        /// 控件不认识电源状态，也不去查询它：档位由宿主（任务栏窗口）传进来，和外观、布局设置的传达方式一致。屏幕熄灭时进度条、跑马灯与
        /// 逐字擦亮都没有人看得到，停掉它们省下的是每分钟几百次唤醒；恢复时从下一帧（最多 250 毫秒）继续推进，用户看不到空档。
        /// The control neither knows the power state nor asks for it: the host — the taskbar window — passes the level in, exactly as it passes the
        /// appearance and layout settings. While the display is dark nothing can see the progress bar, the marquee, or the syllable highlight, so
        /// stopping them saves several hundred wakeups a minute; on restore they advance again from the next frame, at most 250 ms later, which the
        /// user never notices.
        /// </summary>
        /// <param name="level">宿主当前应用的剪枝档位。/ The prune level the host currently applies.</param>
        public void ApplyBackgroundPruneLevel(MemoryPruneLevel level)
        {
            _backgroundPruneLevel = level;
            ApplyTimerSuspensionState();
        }

        /// <summary>
        /// 全屏时停止装饰动画。另一屏上可见的歌词由低频进度计时器更新。
        /// Suspend decorations during fullscreen. Visible lyrics on another monitor use the slower progress clock.
        /// </summary>
        /// <param name="suspended">全屏应用是否在前台。/ Whether a fullscreen app is in the foreground.</param>
        public void SetFullscreenGameSuspension(bool suspended) => SetFullscreenGameSuspension(suspended, false);

        internal void SetFullscreenGameSuspension(bool suspended, bool gameOnOtherMonitor)
        {
            gameOnOtherMonitor &= suspended;
            if (_isFullscreenGameFocused == suspended && _gameOnOtherMonitor == gameOnOtherMonitor)
                return;

            _gameOnOtherMonitor = gameOnOtherMonitor;
            _isFullscreenGameFocused = suspended;
            ApplyTimerSuspensionState();
        }

        /// <summary>
        /// 在任务栏自动隐藏或显隐动画期间暂停不可见呈现与交互计时器；恢复时按当前媒体状态重新判定。
        /// Suspends invisible presentation and interaction timers while the taskbar is auto-hidden or moving, then re-evaluates them from the current
        /// media state when the host becomes visible again.
        ///
        /// 进入挂起时悬停层 MUST 立刻收干净：悬停展开会给整块文字区装上 `BlurEffect`（文字被渲染到中间表面再模糊，每帧的合成成本都落在与
        /// 任务栏动画同一条 DWM 合成管线上），而"收起"原本只依赖 250 毫秒的悬停收起计时器——挂起恰好把它停掉，于是那块模糊会一直留到
        /// 用户下一次把指针移回媒体栏。指针离开任务栏才会触发自动隐藏，所以这一刻悬停层本来就该收起来，立刻收起既省掉了这段成本，
/// 也与预期行为一致。
        /// On suspension the hover layer MUST be collapsed at once: revealing it installs a `BlurEffect` on the whole text area (the text is rendered into
        /// an intermediate surface and blurred, and that per-frame compositing cost lands on the same DWM pipeline as the taskbar animation), while the
        /// collapse otherwise depends only on a 250 ms hover-close timer — which the suspension stops, so the blur would stay until the user next moved the
        /// pointer back onto the bar. Auto-hide only starts once the pointer has left the taskbar, so the layer should be closing at that moment anyway;
        /// collapsing it immediately both removes that cost and matches the intended behaviour.
        /// </summary>
        /// <param name="suspended">宿主当前是否不可见或正在移动。/ Whether the host is currently invisible or moving.</param>
        public void ApplyHostVisibilitySuspension(bool suspended)
        {
            if (_isHostVisibilitySuspended == suspended)
                return;

            _isHostVisibilitySuspended = suspended;
            if (suspended)
            {
                SettleTaskbarPointerVisuals();
            }
            else
            {
                // 悬停层在挂起时被立刻收掉了，没有走它自己的收起计时器；恢复后指针若还停在文字区上，就把它重新排进队列，
                // 否则用户要先把指针移开再移回来才会看到悬停按钮。
                // The hover layer was collapsed outright on suspension instead of through its own close timer; if the pointer is still over the text
                // region when the host comes back, queue it again, otherwise the user has to move the pointer away and back to see the hover buttons.
                if (SettingsManager.Current.TaskbarExperience.Normalize().HoverLayerEnabled &&
                    (SongInfoStackPanel.IsMouseOver || HoverRevealHost.IsMouseOver))
                {
                    _hoverOpenTimer.Stop();
                    _hoverOpenTimer.Start();
                }
            }

            ApplyTimerSuspensionState();
        }

        /// <summary>
        /// 指示胶囊当前是否需要外壳外延区域绘制边缘流光；关闭/省电/停播时不扩张 SetWindowRgn 避免残留隐形边框命中带。
        /// Indicates whether the capsule currently needs exterior paint padding for rim light; when inactive, keeping zero padding avoids invisible rim hit margins.
        /// </summary>
        internal bool NeedsExteriorRimLightRegion =>
            !CornerHidesBackground && _currentMode == WindowMode.Taskbar &&
            _isConnected &&
            SurfaceExperience.CapsuleRimLightEnabled &&
            !SystemParameters.HighContrast &&
            CurrentMotion.UseDecorativeEffects &&
            !IsAdvancePruned &&
            (BelievedPlaying ||
             CapsuleRimGlow.Opacity > 0.001 ||
             IsKineticStageActive);

        /// <summary>
        /// 宿主取消输入或失去激活时结束控件侧的鼠标捕获。
        /// Release control-side capture on host cancellation or deactivation.
        /// </summary>
        internal void CancelActivePointerCapture()
        {
            _pressedSurface = null;
            _uncapturedTransport = null;
            CancelProgressScrub(immediate: true);
            if (IsMouseCaptured || IsMouseCaptureWithin)
                Mouse.Capture(null);
        }

        private void MainBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_currentMode == WindowMode.Taskbar)
                e.Handled = true;
        }

        private void MainBorder_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!OwnsSurfaceRelease(sender, e)) return;
            if (IsUpdateOverlayActive)
            {
                if (!ShouldSuppressSurfaceClick())
                    UpdateOverlayRestoreRequested?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                return;
            }

            if (_currentMode != WindowMode.Taskbar) return;
            e.Handled = true;
            if (ShouldSuppressSurfaceClick() || IsVolumeWaterActive) return;
            if (sender == TaskbarSpectrumHoverSurface)
            {
                if (_isConnected) ExecuteCapsuleClick(PlayerClickBindingPolicy.CapsuleRegion.Spectrum);
                return;
            }
            bool corner = InCornerTarget(e.GetPosition(this));
            if (corner != InCornerTarget(_surfacePressPoint)) return;
            if (corner) ActivateCorner();
            else if (_isConnected) ExecuteCapsuleClick(PlayerClickBindingPolicy.CapsuleRegion.Gap);
        }

        private void ApplyTimerSuspensionState()
        {
            UpdateCapsuleVisualTheme();
            SyncUpdateOverlaySuspension();
            if (IsAdvancePruned)
            {
                EndDualLyricRoll();
                EndSeekFeedback();
                EndLift(false);
                if (_isTaskbarHoverVisible || HoverRevealHost.Visibility == Visibility.Visible || _isProgressScrubbing)
                    SettleTaskbarPointerVisuals();
                ApplyResizeExpression(0);
                // The light shares the host's game/display/visibility budget, including finite fades.
                StopArtworkSwap();
                DismissVolumeWater(immediate: true);
                CapsuleRimGlow.StopColorTransition();
                CapsuleRimGlow.StopSecondaryColorTransition();
                StopCapsuleInnerPaletteTransition();
                CapsuleRimGlow.BeginAnimation(OpacityProperty, null);
                CapsuleBorderBrush.BeginAnimation(Brush.OpacityProperty, null);
                TaskbarRestProgress.BeginAnimation(OpacityProperty, null);
                if (Resources["TaskbarRestProgressGlowBrush"] is Brush glowBrush && !glowBrush.IsFrozen)
                    glowBrush.BeginAnimation(Brush.OpacityProperty, null);
                ResetSpectrumPresentation();
            }
            NotifyAudioPresentationChanged();
            if (!_isHostVisibilitySuspended && _backgroundPruneLevel == MemoryPruneLevel.None)
            {
                ResumeBackgroundTimers();
                return;
            }

            // 空闲档停进度条与两支推进计时器：空闲的前提是既没有在播的媒体、用户也已经离开十分钟以上，此时进度条不动，
            // 暂停曲目的标题也只会为一个不在座位上的人滚动。悬停层与滚轮提示的计时器不在这里停——它们只在指针停在栏上时运行，
            // 那意味着用户刚刚动过鼠标，档位本来就会立刻回到常规。
            // The idle level stops the progress timer and both advance timers: idle requires no playing media and a user who has been away for over ten
            // minutes, so the progress bar does not move and a paused track's title would only scroll for somebody who is not there. The hover and
            // wheel-tooltip timers are left alone: they run only while the pointer rests on the bar, which means the mouse has just moved and the level
            // is about to return to normal anyway.
            _progressTimer.Stop();
            if (!_isHostVisibilitySuspended && _backgroundPruneLevel < MemoryPruneLevel.DisplayOff)
            {
                StopLyricHighlight();
                ReapplyLyricMarquee();
                if (SongImageBorder.Visibility == Visibility.Visible)
                    UpdateArtworkSpin();
                else
                    StopArtworkSpinForUnload();
                UpdateAmbientGlowFlow();
                UpdateArtworkAuroraPulse();

                return;
            }

            _hoverOpenTimer.Stop();
            _hoverCloseTimer.Stop();
            _wheelTooltipTimer.Stop();

            // 推进类计时器交给各自的判定路径收尾：停表的条件同时也是"把窗口文字还原成原文"的条件，因此这里重新判定一次，
            // 而不是直接停表、把半个滚动窗口留在那里。歌词时间轴的停表同样要走它自己的路径，否则 `_lyricTimelineActive` 会停在"开启"上，
            // 恢复时便再也不会重新启动。
            // The advance timers are wound down through their own decision path: the condition that stops them is also the one that restores the
            // window text, so the decision is made again instead of stopping the timer and leaving half a scroll window behind. The reveal has to go
            // through its own path as well, otherwise `_lyricTimelineActive` would stay on "enabled" and never start again after the restore.
            StopLyricHighlight();
            ReapplyLyricMarquee();
            UpdateArtworkSpin();
            UpdateAmbientGlowFlow();
            UpdateArtworkAuroraPulse();

        }

        /// <summary>
        /// 恢复控件自己的计时器并让推进类逻辑重新判定一次；只重启进度条，其余按需自启（跑马灯与逐字擦亮由呈现状态启动，悬停层与滚轮提示由交互启动）。
        /// Restores the control's own timers and lets the advance logic decide again. Only the progress bar is restarted, because the others start on
        /// demand: the marquee and the syllable highlight from the presentation state, and the hover layer and wheel tooltip from interaction.
        /// </summary>
        private void ResumeBackgroundTimers()
        {
            if (IsBackgroundPruned || !IsLoaded)
            {
                return;
            }

            RefreshTaskbarTimeline();
            UpdateProgressTimerState();

            ReapplyLyricMarquee();
            RefreshLyricHighlightPresentation();
            UpdateArtworkSpin();
            UpdateAmbientGlowFlow();
            UpdateArtworkAuroraPulse();

        }

        /// <summary>是否因宿主传达的后台剪枝档位而暂停推进类计时器。/ Whether the advance timers are paused by the prune level the host published.</summary>
        private bool IsBackgroundPruned =>
            _isHostVisibilitySuspended || _backgroundPruneLevel >= MemoryPruneLevel.DisplayOff;

        /// <summary>
        /// 是否连"推进类"（跑马灯、逐字擦亮）也一并停下：空闲档就停，显示器关闭与睡眠当然也停。
        /// Whether even the "advance" timers — the marquee and the syllable highlight — stop as well: they stop at the idle level too, and of course while
        /// the display is dark or the system is suspending.
        ///
        /// 空闲档之所以也停，是因为它的前提就是"没有在播的媒体 + 用户已离开十分钟以上"：此时跑马灯只会为一个不在座位上的人每 16 毫秒推进一次，
        /// 而恢复的代价最多是一次评估周期（用户一有输入，档位就回到常规）。
        /// The idle level stops them because its premise is exactly "no playing media and a user gone for over ten minutes": the marquee would then advance
        /// once every 16 ms for somebody who is not at their desk, while the restore costs at most one evaluation period, since any input returns the level
        /// to normal.
        /// </summary>
        private bool IsAdvancePruned =>
            _isHostVisibilitySuspended ||
            _isFullscreenGameFocused ||
            _backgroundPruneLevel != MemoryPruneLevel.None;

        /// <summary>
        /// 设置竖向模式：任务栏在屏幕左侧或右侧时调整布局。
        /// Set vertical mode: adjust layout when taskbar is on screen left or right edge.
        /// </summary>
        public void SetVerticalMode(bool isVertical)
        {
            // 使用新的布局系统
            // Use new layout system
            var orientation = isVertical ? LayoutOrientation.Vertical : LayoutOrientation.Horizontal;
            ApplyLayout(_currentMode, orientation);

            // 兼容性：更新可见性（布局系统已处理尺寸）
            // Compatibility: update visibility (layout system handles sizing)
            SetRestComponentVisible(SongInfoStackPanel, _isConnected && (_currentMode == WindowMode.Taskbar || !isVertical));
            SongArtistContainer.Visibility = ShowArtistRow ? Visibility.Visible : Visibility.Collapsed;
        }

        private bool ShowArtistRow => HasNoticeArtist || (!_isSmallTaskbar && !string.IsNullOrEmpty(_actualArtist) &&
            (_currentMode == WindowMode.Taskbar ? _isVertical : !_isVertical));

        /// <summary>
        /// 设置小任务栏模式：任务栏高度较小时隐藏艺术家信息。
        /// Set small taskbar mode: hide artist info when taskbar height is small.
        /// </summary>
        public void SetSmallTaskbarMode(bool isSmallTaskbar)
        {
            _isSmallTaskbar = isSmallTaskbar;
            SongArtistContainer.Visibility = ShowArtistRow ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// 应用播放器文字和灵动岛背景设置。
        /// Applies player text and dynamic-island background settings.
        /// </summary>
        public void ApplyAppearanceSettings() => ApplyAppearance(null);

        private void ApplyAppearance(CapsuleContrastPolicy.ClearInk? resampled)
        {
            SyncUpdateOverlaySuspension();
            var motion = CurrentMotion;
            if (!motion.UseTransitions)
                StopArtworkSwap();
            else if (!motion.UseDecorativeEffects || _currentMode != WindowMode.Taskbar)
                ClearArtworkReflection();
            // A font-only change (including Reset appearance) has no experience
            // notification. Refit the same way on docked, floating and game bars.
            if (ApplyCapsuleTypography() && _layoutEngine?.CurrentLayout is not null)
            {
                ApplyTaskbarSectionGeometry(ResolveCurrentPrimaryLength());
                RaiseDesiredSizeChanged();
                if (_currentMode == WindowMode.Taskbar && !_isVertical)
                    ApplyMarqueeLayout(ResolveMarqueeReplayWidth());
            }
            var appTheme = ApplicationThemeManager.GetAppTheme();
            bool isDark = appTheme == ApplicationTheme.Dark;
            if (appTheme == ApplicationTheme.Unknown || (_currentMode == WindowMode.Taskbar && _adaptiveForegroundDecision is null))
            {
                WindowsThemeDetector.GetWindowsTheme(out var windowsAppTheme, out var systemTheme);
                if (appTheme == ApplicationTheme.Unknown)
                    isDark = windowsAppTheme == WindowsThemeDetector.ThemeMode.Dark;
                _taskbarBackdropIsDark = systemTheme == WindowsThemeDetector.ThemeMode.Dark;
            }
            // Resolve the new surface before deriving any ink from the cover.
            var clearSurface = ResolveClearSurface(_adaptiveForegroundDecision);
            if (_adaptiveForegroundDecision is { } backdrop)
                _taskbarBackdropIsDark = clearSurface?.LightText ?? backdrop.UsesLightText;
            if (RefreshCapsuleAlbumField()) resampled = null;
            CapsuleRimGlow.IsDarkTheme = _isDarkAppearance;
            if (_currentMode != WindowMode.Taskbar || !_isConnected || SystemParameters.HighContrast)
            {
                CapsuleRimGlow.StopColorTransition();
                CapsuleRimGlow.StopSecondaryColorTransition();
                StopCapsuleInnerPaletteTransition();
                CapsuleRimGlow.BeginAnimation(OpacityProperty, null);
                CapsuleRimGlow.Opacity = 0;
                CapsuleShellHost.Visibility = Visibility.Collapsed;
                CapsuleBorderBrush.BeginAnimation(Brush.OpacityProperty, null);
                ResetKineticStageLayers();
                if (_currentMode != WindowMode.Taskbar || !_isConnected)
                    DismissVolumeWater(immediate: true);
            }
            var appearance = SettingsManager.Current.Appearance.Normalize();
            var taskbarExperience = SurfaceExperience.Normalize();
            bool isSolidCapsule = _currentMode == WindowMode.Taskbar &&
                                  _isConnected &&
                                  !SystemParameters.HighContrast &&
                                  taskbarExperience.CapsuleBackgroundMode == CapsuleBackgroundMode.SolidColor;
            bool isFrostedCapsule = _currentMode == WindowMode.Taskbar &&
                                    _isConnected &&
                                    !SystemParameters.HighContrast &&
                                    taskbarExperience.CapsuleBackgroundMode == CapsuleBackgroundMode.FrostedGlass;
            var systemStyle = ActiveSystemStyle;
            ApplySystemTransport(systemStyle is not null);
            SolidCapsuleVisualStyle? solidStyle = isSolidCapsule && systemStyle is { } system
                ? SystemShell(system, false)
                : isSolidCapsule
                ? ResolveSolidCapsuleStyle(
                    taskbarExperience.CapsuleSolidColor,
                    taskbarExperience.CapsuleSolidOpacityPercent,
                    BelievedPlaying,
                    isHovered: false, contrastBackdrop: SolidCapsuleBackdrop)
                : null;
            var presentation = PlayerForegroundPolicy.ResolveForHost(
                _currentMode, isDark, _taskbarBackdropIsDark,
                EffectiveInkMode, SystemParameters.HighContrast, _adaptiveForegroundDecision);
            Color? capsuleInk = null;
            Color? clearLyricInk = null;
            if (solidStyle is { } solid)
            {
                capsuleInk = systemStyle?.Ink ?? ResolveSolidTextColor(solid.FillColor);
                presentation = new(false, systemStyle?.Dark ?? capsuleInk == Colors.White, false);
            }
            else if (_capsuleField is { } field)
            {
                bool hasOpaquePill = (taskbarExperience.CapsuleBackgroundMode == CapsuleBackgroundMode.AlbumColor &&
                                      _snapshot.Artwork is not null &&
                                      taskbarExperience.CapsuleAlbumOpacityPercent >= 45) ||
                                     (isFrostedCapsule && taskbarExperience.CapsuleFrostedIntensityPercent >= 40);
                presentation = new(false, !field.IsLightSurface, hasOpaquePill ? false : presentation.NeedsContrastShadow);
            }
            else if (isFrostedCapsule && taskbarExperience.CapsuleFrostedIntensityPercent >= 40)
            {
                presentation = new(false, presentation.UsesLightText, false);
            }

            if (clearSurface is { } surface)
            {
                var clear = resampled ?? CapsuleContrastPolicy.InkOnClearSurface(surface, _capsuleField);
                capsuleInk = clear.Title;
                clearLyricInk = clear.Lyric;
                presentation = presentation with { UsesLightText = clear.LightText };
            }

            Brush foreground;
            if (presentation.UsesSystemColors)
            {
                foreground = SystemColors.WindowTextBrush;
            }
            else
            {
                foreground = CreateFrozenSolidBrush(capsuleInk ?? _capsuleField?.DockInk ?? (presentation.UsesLightText
                    ? Colors.White : CapsuleContrastPolicy.DarkText));
            }

            if (_currentMode == WindowMode.Taskbar && !presentation.UsesSystemColors && systemStyle is null &&
                taskbarExperience.InkMode == CapsuleInkMode.Custom &&
                AFMediaBar.Classes.Utils.ColorHex.TryParse(taskbarExperience.InkHex, out var custom))
                foreground = CreateFrozenSolidBrush(custom);

            SongTitle.Foreground = foreground;
            if (!_isConnected && CurrentInk.HasValue)
            {
                CurrentInk = null;
                InkChanged?.Invoke(this, EventArgs.Empty);
            }
            if (_isConnected && _currentMode == WindowMode.Taskbar && foreground is SolidColorBrush actual)
            {
                string basis = presentation.UsesSystemColors || systemStyle is not null ? "System" :
                    EffectiveInkMode != PlayerForegroundMode.Automatic ? "Manual" :
                    isSolidCapsule ? "Solid" : isFrostedCapsule ? "Frost" :
                    taskbarExperience.CapsuleBackgroundMode == CapsuleBackgroundMode.AlbumColor &&
                    _snapshot.Artwork != null && taskbarExperience.FollowAlbumInk ? "Album" :
                    _adaptiveForegroundDecision.HasValue ? "Backdrop" : "Theme";
                var current = (basis, presentation.UsesLightText, actual.Color);
                if (CurrentInk != current)
                {
                    CurrentInk = current;
                    InkChanged?.Invoke(this, EventArgs.Empty);
                }
            }
            // A manual ink choice belongs to the text and controls. Keep the album pigments for the glass and spectrum.
            bool albumInk = !isSolidCapsule && !presentation.UsesSystemColors &&
                EffectiveInkMode == PlayerForegroundMode.Automatic &&
                (taskbarExperience.FollowAlbumInk || taskbarExperience.CapsuleBackgroundMode != CapsuleBackgroundMode.AlbumColor);
            Brush lyricInk = albumInk && _capsuleField is { } album
                ? CreateFrozenSolidBrush(clearLyricInk ?? album.LyricSung) : foreground;
            _inlineLyricForeground = lyricInk;
            CapsuleGlyphInk.AlbumField = albumInk ? _capsuleField : null;
            if (!_lyricHighlightTimer.IsEnabled)
            {
                SongLyrics.Foreground = lyricInk;
                _karaokeBaseForeground = lyricInk;
                ApplyInlinePreviewForeground();
            }
            else
            {
                _karaokeBaseForeground = lyricInk;
                AdvanceLyricHighlight();
            }
            // These mirrors stay collapsed. The live glyph layer reads the same foreground as the text.
            SongLyricsHighlight.Foreground = foreground;
            if (SongLyricsActiveGlow is not null)
            {
                SongLyricsActiveGlow.Foreground = foreground;
            }
            ApplyTaskbarSecondaryLyricAppearance();
            SongArtist.Foreground = foreground;
            TaskbarPerformanceText.Foreground = foreground;
            // 静置层的设备与音量图标和媒体文字取同一支自动前景：它们铺在同一块任务栏表面上。
            // The rest layer's device and volume glyphs take the same automatic foreground as the media text: they sit on the same
            // taskbar surface.
            TaskbarOutputDeviceGlyph.Foreground = foreground;
            TaskbarVolumeGlyph.Foreground = foreground;
            _isDarkAppearance = presentation.UsesLightText;
            SyncVolumeWaterPalette();
            CapsuleRimGlow.IsDarkTheme = solidStyle is { } activeSolid
                ? !activeSolid.IsLightSurface
                : taskbarExperience.CapsuleBackgroundMode == CapsuleBackgroundMode.AlbumColor && _snapshot.Artwork is not null
                    ? _taskbarBackdropIsDark
                    : _isDarkAppearance;
            UpdateProgressScrubVisualPolarity();
            // 频谱与文字取同一支自动前景：两者铺在同一块任务栏表面上，分开判断只会在同一背景上给出两种颜色。
            // The spectrum takes the same automatic foreground as the text: both sit on the same taskbar surface, and judging
            // them separately would only produce two colours over one background.
            ApplySpectrumForeground(foreground);
            ApplyPlaceholderAppearance();
            ApplyTaskbarHoverAppearance(foreground);
            ApplyTaskbarWidgetChipAppearance();
            SongInfoStackPanel.Background = Brushes.Transparent;
            ApplyContrastShadow(presentation.NeedsContrastShadow);
            // 同步环境光晕颜色：取当前强调色（专辑提取色）写入光晕渐变的中心色。
            // Sync the ambient glow colour: write the current accent (artwork-extracted) into the glow gradient's centre stop.
            SyncAmbientGlowColor();

            // 用零着色器径向渐变同级投影替代旋转封面上的 GPU DropShadowEffect，避免播放全程每帧离屏重栅格化并节省 D3D9 显存。
            // Use a zero-shader sibling radial-gradient shadow instead of a GPU DropShadowEffect on the spinning disc to eliminate per-frame offscreen re-rasterization and D3D9 VRAM overhead.
            SongImageBorder.Effect = null;
            if (SongImageDropShadow is not null)
                SongImageDropShadow.Opacity = CurrentMotion.UseDecorativeEffects ? 1.0 : 0.0;

            if (_currentMode == WindowMode.Taskbar)
            {
                TopBorder.BorderBrush = Brushes.Transparent;
                BackgroundImage.Visibility = Visibility.Collapsed;

                if (_isConnected)
                {
                    var capsuleRadius = ResolveCapsuleCornerRadius();
                    MainBorder.CornerRadius = capsuleRadius;
                    TopBorder.CornerRadius = capsuleRadius;
                    var innerRadius = CapsuleGlowPolicy.ResolveInnerCornerRadius(capsuleRadius);
                    AmbientGlow.CornerRadius = innerRadius;
                    if (ArtworkAuroraGlow is not null)
                    {
                        ArtworkAuroraGlow.CornerRadius = innerRadius;
                    }
                    // 新胶囊设计自带 1px 高光描边（横竖都保留）：宽度归零会让描边画刷的悬停动画完全不可见。
                    SyncTaskbarBorderThickness();
                    UpdateCapsuleAppearance(isHovered: InteractionSurface.IsMouseOver, immediate: true);
                }
                else
                {
                    CapsuleShellHost.Visibility = Visibility.Collapsed;
                    MainBorder.Background = Brushes.Transparent;
                    MainBorder.BorderBrush = Brushes.Transparent;
                    MainBorder.BorderThickness = new Thickness(0);
                    AmbientGlow.BeginAnimation(OpacityProperty, null);
                    AmbientGlow.Opacity = 0;
                    ArtworkAuroraGlow?.BeginAnimation(OpacityProperty, null);
                    if (ArtworkAuroraGlow is not null)
                    {
                        ArtworkAuroraGlow.Opacity = 0;
                    }
                }
                if (SongImageBorder.Visibility == Visibility.Visible)
                    UpdateArtworkSpin();
                else
                    StopArtworkSpinForUnload();
                UpdateAmbientGlowFlow();
                UpdateArtworkAuroraPulse();

                return;
            }

            if (_currentMode != WindowMode.DynamicIsland)
                return;

            MainBorder.Background = !SystemParameters.HighContrast && SettingsManager.Current.DynamicIslandBackgroundMode == DynamicIslandBackgroundMode.Transparent
                ? CreateFrozenSolidBrush(Color.FromArgb(1, 0, 0, 0))
                : SystemParameters.HighContrast
                    ? SystemColors.WindowBrush
                        : CreateFrozenSolidBrush(isDark
                            ? Color.FromArgb(0xFF, 0x20, 0x20, 0x20)
                            : Color.FromArgb(0xFF, 0xF3, 0xF3, 0xF3));
            UpdateArtworkSpin();
            UpdateAmbientGlowFlow();
            UpdateArtworkAuroraPulse();

        }

        private static SolidColorBrush CreateFrozenSolidBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private void ApplyPlaceholderAppearance()
        {
            if (SongImagePlaceholderEmblem is null) return;

            bool highContrast = SystemParameters.HighContrast;
            bool hasTaskbarArtwork = _currentMode == WindowMode.Taskbar && _snapshot.Artwork is not null;
            SongImageBorder.BorderBrush = VinylPlaceholder.RimBrush(_isDarkAppearance, highContrast, hasTaskbarArtwork);
            if (SongImagePlaceholder?.Visibility == Visibility.Visible)
                SongImagePlaceholderEmblem.ApplyAppearance(highContrast);
        }

        private void ApplyTaskbarHoverAppearance(Brush foreground)
        {
            var color = foreground is SolidColorBrush solid
                ? solid.Color
                : Colors.White;
            var palette = TaskbarHoverPalettePolicy.Resolve(color);
            if (_appliedTaskbarHoverForeground == palette.Foreground)
                return;

            _taskbarHoverPalette = palette;
            _appliedTaskbarHoverForeground = palette.Foreground;
            Resources["TaskbarHoverForegroundBrush"] = CreateFrozenSolidBrush(_taskbarHoverPalette.Foreground);
            // 玻璃按钮描边只随这套前景走：悬停/按下底色画刷由色板的 ButtonHover/ButtonPressed 档发布，
            // 模板触发器经 DynamicResource 消费——浅色任务栏上不再出现固定白色泛光。
            // Glass buttons follow only this foreground: the hover/pressed fills publish the palette's
            // ButtonHover/ButtonPressed tiers, consumed by the template triggers through DynamicResource —
            // a light taskbar no longer receives a fixed white wash.
            Resources["TaskbarHoverHandleBrush"] = CreateFrozenSolidBrush(_taskbarHoverPalette.Handle);
            Resources["TaskbarHoverButtonHoverBrush"] = CreateFrozenSolidBrush(_taskbarHoverPalette.ButtonHover);
            Resources["TaskbarHoverButtonPressedBrush"] = CreateFrozenSolidBrush(_taskbarHoverPalette.ButtonPressed);
            Resources["TaskbarHoverButtonHoverBorderBrush"] = CreateFrozenSolidBrush(_taskbarHoverPalette.ButtonHoverBorder);
            Resources["TaskbarHoverButtonPressedBorderBrush"] = CreateFrozenSolidBrush(_taskbarHoverPalette.ButtonPressedBorder);
            var rimGradient = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0),
                EndPoint = new Point(0.5, 1),
            };
            rimGradient.GradientStops.Add(new GradientStop(_taskbarHoverPalette.ButtonRimHighlight, 0));
            rimGradient.GradientStops.Add(new GradientStop(
                Color.FromArgb(0, _taskbarHoverPalette.ButtonRimHighlight.R, _taskbarHoverPalette.ButtonRimHighlight.G, _taskbarHoverPalette.ButtonRimHighlight.B),
                0.55));
            rimGradient.Freeze();
            Resources["TaskbarHoverButtonRimGradientBrush"] = rimGradient;
            ApplyTaskbarWidgetChipAppearance();
            RefreshTaskbarHoverAppearance();
        }

        /// <summary>
        /// 按胶囊明暗表面极性解析静置层小组件芯片（性能、输出设备、音量）的背景与边框颜色。
        /// Resolves the background and border colors for rest-layer widget chips (performance, output device, volume) from surface polarity.
        /// </summary>
        internal static (Color Background, Color Border) ResolveTaskbarWidgetChipColors(bool isDarkAppearance) =>
            isDarkAppearance
                ? (Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF))
                : (Color.FromArgb(0x12, 0x18, 0x1E, 0x29), Color.FromArgb(0x22, 0x18, 0x1E, 0x29));

        private void ApplyTaskbarWidgetChipAppearance()
        {
            var highContrast = SystemParameters.HighContrast;
            var state = (_isDarkAppearance, highContrast);
            if (_appliedWidgetChipState == state)
                return;

            _appliedWidgetChipState = state;
            Brush background;
            Brush border;
            if (highContrast)
            {
                background = SystemColors.WindowBrush;
                border = SystemColors.WindowTextBrush;
            }
            else
            {
                var (bgColor, borderColor) = ResolveTaskbarWidgetChipColors(_isDarkAppearance);
                var bgBrush = new SolidColorBrush(bgColor);
                bgBrush.Freeze();
                var borderBrush = new SolidColorBrush(borderColor);
                borderBrush.Freeze();
                background = bgBrush;
                border = borderBrush;
            }

            Resources["TaskbarWidgetChipBackgroundBrush"] = background;
            Resources["TaskbarWidgetChipBorderBrush"] = border;
            if (TaskbarPerformanceSurface is not null)
            {
                TaskbarPerformanceSurface.Background = background;
                TaskbarPerformanceSurface.BorderBrush = border;
            }
            if (TaskbarOutputDeviceSurface is not null)
            {
                TaskbarOutputDeviceSurface.Background = background;
                TaskbarOutputDeviceSurface.BorderBrush = border;
            }
            if (TaskbarVolumeSurface is not null)
            {
                TaskbarVolumeSurface.Background = background;
                TaskbarVolumeSurface.BorderBrush = border;
            }
        }

        private void ApplyContrastShadow(bool enabled)
        {
            Effect? effect = null;
            if (enabled)
            {
                // 阴影只负责对比度，不参与字形：模糊半径保持在 1 DIP，并且必须离开字形轮廓。
                // ShadowDepth 为 0 时模糊副本压在字形正中，会把每条笔画的边缘吃掉，用户看到的就是"文字发虚"；
                // 偏移 1 DIP 后阴影落在轮廓外侧，字形边缘保持干净。
                // The shadow exists for contrast, not for glyph shape: keep the blur radius at 1 DIP but move it off the
                // glyph outline. With ShadowDepth 0 the blurred copy sits centered under the glyphs and eats every stroke
                // edge, which reads as blurry text; a 1 DIP offset keeps the glyph edges clean.
                var shadow = new DropShadowEffect
                {
                    Color = _isDarkAppearance ? Colors.Black : Colors.White,
                    BlurRadius = 1,
                    ShadowDepth = 1,
                    Direction = 315,
                    Opacity = CapsuleContrastPolicy.ShadowOpacity,
                    RenderingBias = RenderingBias.Quality
                };
                shadow.Freeze();
                effect = shadow;
            }

            SongTitle.Effect = effect;
            SongArtist.Effect = effect;
            // 歌词行落在相对均匀的胶囊底色上，不需要对比度阴影；DropShadow 与旧版高亮 bloom 会把 CJK 笔画边缘打成发白虚边。
            // Lyric lines sit on the relatively uniform capsule fill, so they do not need the contrast shadow; drop shadows and the
            // legacy highlight bloom soften CJK stroke edges into a white halo on dark glass.
            SongLyrics.Effect = null;
            SongLyricsHighlight.Effect = null;
            if (SongLyricsActiveGlow is not null)
            {
                SongLyricsActiveGlow.Effect = null;
            }
            SongLyricsSecondary.Effect = null;
            TaskbarPerformanceText.Effect = effect;
        }


        /// <summary>
        /// 更新歌曲信息：根据快照更新 UI 的所有元素（标题、艺术家、封面、歌词、播放状态）。
        /// Update song info: updates all UI elements based on snapshot (title, artist, artwork, lyrics, playback state).
        ///
        /// 算法 Algorithm:
        /// 1. 断开状态：显示占位符图标，清空所有信息
        ///    Disconnected: show placeholder icon, clear all info
        /// 2. 连接状态：更新标题、艺术家、封面、歌词
        ///    Connected: update title, artist, artwork, lyrics
        /// 3. 封面存在时根据播放/暂停状态显示不同图标
        ///    Show different icon based on play/pause state when artwork exists
        /// 4. 歌词可用时用当前行替换标题显示
        ///    Replace title with current lyric line when lyrics are available
        /// </summary>
        private DispatcherTimer? _spotifyCoverWait;
        private MediaSnapshot? _pendingSpotifySnapshot;
        private double _heldSpotifyLyricPosition;

        internal static bool ShouldWaitForSpotifyCover(MediaSnapshot previous, MediaSnapshot next, bool waiting) =>
            next is { IsConnected: true, Artwork: null } && previous is { IsConnected: true, Artwork: not null } &&
            SpotifyTransport.IsDesktopSource(next.SourceId) &&
            string.Equals(previous.SourceId, next.SourceId, StringComparison.OrdinalIgnoreCase) &&
            (waiting || PlaybackIdentity.From(previous) != PlaybackIdentity.From(next));

        private void EndSpotifyCoverWait()
        {
            _spotifyCoverWait?.Stop();
            _pendingSpotifySnapshot = null;
        }

        private void OnSpotifyCoverTimeout(object? sender, EventArgs e)
        {
            var pending = _pendingSpotifySnapshot;
            EndSpotifyCoverWait();
            if (pending is not null) UpdateSongInfoCore(pending, allowWait: false);
        }

        public void UpdateSongInfo(MediaSnapshot snapshot) => UpdateSongInfoCore(snapshot, allowWait: true);

        private void UpdateSongInfoCore(MediaSnapshot snapshot, bool allowWait)
        {
            bool resumed = IsRestoringTrackGap(snapshot);
            EndTrackGap();
            // Only hold the visual pair. Commands, seek retirement and playback state track the new item immediately.
            bool wasWaiting = _pendingSpotifySnapshot is not null;
            bool holdCover = allowWait && _currentMode == WindowMode.Taskbar &&
                ShouldWaitForSpotifyCover(_snapshot, snapshot, wasWaiting);
            if (holdCover)
            {
                if (!wasWaiting)
                    _heldSpotifyLyricPosition = TaskbarExperiencePolicy.GetLyricPosition(EffectiveSnapshot, DateTimeOffset.UtcNow);
                _pendingSpotifySnapshot = snapshot;
                if (_spotifyCoverWait is null)
                {
                    _spotifyCoverWait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                    _spotifyCoverWait.Tick += OnSpotifyCoverTimeout;
                }
                if (!wasWaiting) _spotifyCoverWait.Start();
                snapshot = snapshot with { Artwork = _snapshot.Artwork };
            }
            else if (wasWaiting) EndSpotifyCoverWait();
            var artworkChanged = !ReferenceEquals(_snapshot.Artwork, snapshot.Artwork);
            // Restoring a hidden capsule can change its surface without changing the artwork or the desktop sample.
            bool surfaceChanged = _currentMode == WindowMode.Taskbar && _isConnected != snapshot.IsConnected;
            var now = DateTimeOffset.UtcNow;
            var previouslyDisplayed = EffectiveSnapshot;
            bool sameTrack = snapshot.IsConnected && PlaybackIdentity.From(_snapshot) == PlaybackIdentity.From(snapshot);
            // A delayed cover already replaced the logical track on the first
            // frame. The eventual visual commit must not fade the text back to zero.
            bool spotifyTransition = !holdCover && _currentMode == WindowMode.Taskbar &&
                _snapshot.IsConnected && snapshot.IsConnected && SpotifyTransport.IsDesktopSource(snapshot.SourceId) &&
                string.Equals(_snapshot.SourceId, snapshot.SourceId, StringComparison.OrdinalIgnoreCase) &&
                (!sameTrack || wasWaiting || !allowWait);
            if (!sameTrack)
            {
                if (_isConnected || snapshot.IsConnected) _pressedSurface = null;
                _uncapturedTransport = null;
                _playbackRequest++;
                _capsuleSeek.Cancel();
                CancelProgressScrub(immediate: true);
            }
            if (sameTrack && _transportPlayback.IsActive && snapshot.Duration == _snapshot.Duration &&
                snapshot.TimelineUpdatedAt != default && snapshot.TimelineUpdatedAt < _snapshot.TimelineUpdatedAt)
            {
                // An older reply must neither settle a newer click nor become its timeout fallback.
                snapshot = snapshot with { IsPlaying = _snapshot.IsPlaying, Position = _snapshot.Position,
                    TimelineUpdatedAt = _snapshot.TimelineUpdatedAt, AppleMusicClock = _snapshot.AppleMusicClock };
            }
            var displayed = _transportPlayback.Apply(snapshot, _transportPlayback.CanConfirm(snapshot.TimelineUpdatedAt), now);
            bool seekOrResume = sameTrack && (!previouslyDisplayed.IsPlaying || IsTimelineJump(previouslyDisplayed, displayed, now));
            _snapshot = snapshot;
            if (!snapshot.IsConnected)
            {
                // 无媒体播放 - 显示占位符保持媒体栏可见
                // No media playing - show the placeholder text so the media bar stays visible
                Dispatcher.Invoke(() =>
                {
                    _actualTitle = string.Empty;
                    _actualArtist = string.Empty;
                    _isConnected = false;
                    if (surfaceChanged || RefreshCapsuleAlbumField()) ApplyAppearanceSettings();
                    CancelLyricLineTransition();
                    _lastDisplayedLyric = string.Empty;
                    _canPlayPause = false;
                    _canSkipPrevious = false;
                    _canSkipNext = false;
                    _lyricPresenter.Update(null, 0);
                    SetCurrentLyricLine(null);
                    UpdateCapsuleVocalLine(snapshot, 0);
                    StopLyricHighlight();
                    _activeLyric = string.Empty;
                    _nextLyric = string.Empty;
                    _translatedLyric = string.Empty;
                    _romanizedLyric = string.Empty;
                    _secondaryLyric = string.Empty;

                    SongTitle.Text = _actualTitle;
                    SongLyrics.Text = string.Empty;
                    SongLyricsSecondary.Text = string.Empty;
                    SongMetadataPanel.Visibility = Visibility.Visible;
                    SongLyricsPanel.Visibility = Visibility.Collapsed;
                    SongArtist.Text = _actualArtist;
                    SongInfoStackPanel.Visibility = Visibility.Collapsed;
                    SongInfoStackPanel.IsHitTestVisible = false;
                    // 待机唱片使用独立的滚轮动作和提示。 / The standby record has its own wheel action and tooltip.
                    ApplyArtworkTooltipOwner();
                    SongImagePlaceholder.Symbol = SymbolRegular.MusicNote220;
                    SongImagePlaceholder.Visibility = Visibility.Visible;
                    ApplyPlaceholderAppearance();
                    ClearArtworkSource();
                    BackgroundImage.Visibility = Visibility.Collapsed;
                    SongImageBorder.Margin = _currentMode == WindowMode.Taskbar ? new Thickness(0) : new Thickness(0, 0, 0, -3); // align music note better when no cover
                    TaskbarPreviousButton.IsEnabled = false;
                    TaskbarPlayPauseButton.IsEnabled = false;
                    TaskbarNextButton.IsEnabled = false;
                    TaskbarRestPreviousButton.IsEnabled = false;
                    TaskbarRestPlayPauseButton.IsEnabled = false;
                    TaskbarRestNextButton.IsEnabled = false;
                    HideTaskbarHoverLayer(immediate: true);
                    SyncTaskbarBorderThickness();
                    UpdateTaskbarProgress(forceVisualSync: true);
                    UpdateProgressTimerState();
                    ApplyTaskbarExperienceSettings();
                    UpdateArtworkSpin();
                    UpdateVerticalPauseBadge();
                    UpdateAmbientGlowFlow();
                    UpdateArtworkAuroraPulse();

                    // 任务栏无媒体时保持完全透明；灵动岛保留布局定义的稳定背景。
                    // Keep the disconnected taskbar transparent; preserve the dynamic-island layout background.
                    if (_currentMode == WindowMode.Taskbar)
                    {
                        CapsuleShellHost.Visibility = Visibility.Collapsed;
                        MainBorder.Background = Brushes.Transparent;
                        MainBorder.BorderBrush = Brushes.Transparent;
                        MainBorder.BorderThickness = new Thickness(0);
                        TopBorder.BorderBrush = Brushes.Transparent;
                        // 断开时收起环境光晕。/ Hide the ambient glow on disconnect.
                        AmbientGlow.BeginAnimation(OpacityProperty, null);
                        AmbientGlow.Opacity = 0;
                        ArtworkAuroraGlow?.BeginAnimation(OpacityProperty, null);
                        if (ArtworkAuroraGlow is not null)
                        {
                            ArtworkAuroraGlow.Opacity = 0;
                        }
                        CapsuleRimGlow.ResetToResting(resetOrbitPhase: true);
                        TaskbarRestProgress.Visibility = Visibility.Collapsed;
                        CancelProgressScrub(immediate: true);
                        TaskbarRestProgressHitRail.Visibility = Visibility.Collapsed;
                        TaskbarRestProgressHitRail.IsHitTestVisible = false;
                    }

                    Visibility = Visibility.Visible;
                    RaiseDesiredSizeChanged(isForcedRefresh: true);
                });
                return;
            }

            _isPaused = !snapshot.IsPlaying;
            _isConnected = true;
            _canPlayPause = snapshot.CanPlayPause;
            _canSkipPrevious = snapshot.CanSkipPrevious;
            _canSkipNext = snapshot.CanSkipNext;

            Dispatcher.Invoke(() =>
            {
                if (surfaceChanged || RefreshCapsuleAlbumField()) ApplyAppearanceSettings();
                string newTitle = !string.IsNullOrWhiteSpace(snapshot.Title) ? snapshot.Title : string.Empty;
                string newArtist = !string.IsNullOrWhiteSpace(snapshot.Artist)
                    ? snapshot.Artist
                    : !string.IsNullOrWhiteSpace(snapshot.SourceName) ? snapshot.SourceName : string.Empty;

                // 标题或艺术家变化时触发入场动画
                // Trigger entrance animation when title or artist changes
                if (!holdCover && (_actualTitle != newTitle || _actualArtist != newArtist))
                {
                    // A returning clip is already on screen. Starting a second
                    // entrance at opacity zero would recreate the blank frame.
                    if (!resumed) AnimateEntrance(immediate: spotifyTransition);

                    if (!BelievedPlaying && !_auroraPulsing)
                        CapsuleRimGlow.ResetToResting(resetOrbitPhase: true);

                    _actualTitle = newTitle;
                    _actualArtist = newArtist;

                    ApplySongTitleText(ResolveCurrentTitleText());
                    SongArtist.Text = _actualArtist;
                    _lastAnchorWidth = UpdateMediaTextCentering(_lastPrimaryLength, _lastTextLeft, _lastTextWidth);
                    ApplyMarqueeLayout(ResolveMarqueeReplayWidth());
                }

                // 歌词可用时标题位置显示当前歌词行（随快照实时外推位置推进）
                // Show current lyric line in title slot when lyrics are available (advances with extrapolated real-time position)
                var currentPosition = TaskbarExperiencePolicy.GetLyricPosition(EffectiveSnapshot, DateTimeOffset.UtcNow);
                _skipCapsuleLineEntrance = resumed || spotifyTransition || !wasWaiting && seekOrResume;
                UpdateLyricLine(snapshot, currentPosition);

                // 有媒体时封面与文字区一起构成"程序内的全局滚轮面"：曲名与歌手不再需要跟着提示走（它们已经在文字区里，
                // 完整层则负责把整个标题显示完），因此这里只把封面的提示换回滚轮提示。
                // With media the artwork joins the text region as the in-app global wheel surface: the title and the artist no longer have
                // to ride along on the tooltip (they are already in the text region, and the full panel shows the whole title), so this only
                // swaps the artwork's tooltip back to the wheel hint.
                ApplyArtworkTooltipOwner();

                if (snapshot.Artwork is not null)
                {
                    // 无论播放还是暂停，封面均保持完整原貌展示，不再遮盖巨大的暂停水印图标
                    // Keep artwork at full fidelity without covering it with an awkward pause watermark
                    SongImagePlaceholder.Visibility = Visibility.Collapsed;
                    if (artworkChanged)
                    {
                        ApplyArtworkSourceWithSwap(snapshot.Artwork, CurrentMotion);
                        SongImageBorder.Margin = _currentMode == WindowMode.Taskbar ? new Thickness(0) : new Thickness(0, 0, 0, -2); // align image better when cover is present
                    }
                }
                else
                {
                    SongImagePlaceholder.Symbol = SymbolRegular.MusicNote220;
                    SongImagePlaceholder.Visibility = Visibility.Visible;
                    if (artworkChanged) ClearArtworkSource();
                }
                ApplyPlaceholderAppearance();

                // 封面换了就重新按它的比例定封面框：非正方形封面（视频封面）因此不再被裁切。
                // A new artwork re-derives the box from its aspect, so a non-square cover such as a video's is no longer cropped.
                ApplyTaskbarArtworkAspect();

                ApplyLyricPresentation();
                _skipCapsuleLineEntrance = false;
                // 文字内容一确定就重跑一次跑马灯，而且必须在**所有**文字写入之后：更长的标题该不该滚动只由这一段文字与当前可用宽度决定，
                // 而歌词呈现会把整行原文写进歌词两行、顶掉跑马灯的窗口——那时不同步恢复，屏幕上的歌词就会跳回行首。
                // The marquee is re-applied once the text is settled, and it has to run after **every** text write: whether a longer title has
                // to scroll depends only on this text and the width currently available, while the lyric presentation writes the whole line
                // into both lyric rows and replaces the marquee window, so without an immediate restore the lyrics snap back to the line's head.
                ApplyMarqueeLayout(ResolveMarqueeReplayWidth());
                SongArtistContainer.Visibility = ShowArtistRow ? Visibility.Visible : Visibility.Collapsed;
                SetRestComponentVisible(SongInfoStackPanel, _currentMode == WindowMode.Taskbar || !_isVertical);
                // 任务栏主体保持透明；灵动岛继续沿用布局引擎已有背景行为。
                // Keep the taskbar body transparent; the island retains its existing layout-engine background behavior.
                BackgroundImage.Visibility = Visibility.Collapsed;

                TaskbarPreviousButton.IsEnabled = _canSkipPrevious;
                TaskbarPlayPauseButton.IsEnabled = _canPlayPause;
                TaskbarNextButton.IsEnabled = _canSkipNext;
                TaskbarPlayPauseMorph.IsPlaying = displayed.IsPlaying;
                TaskbarRestPlayPauseMorph.IsPlaying = displayed.IsPlaying;

                TaskbarRestPreviousButton.IsEnabled = _canSkipPrevious;
                TaskbarRestPlayPauseButton.IsEnabled = _canPlayPause;
                TaskbarRestNextButton.IsEnabled = _canSkipNext;
                SyncTaskbarBorderThickness();
                UpdateTaskbarProgress(forceVisualSync: true);
                UpdateProgressTimerState();
                ApplyTaskbarExperienceSettings();
                if (SongImageBorder.Visibility == Visibility.Visible)
                    UpdateArtworkSpin();
                else
                    StopArtworkSpinForUnload();
                UpdateAmbientGlowFlow();
                UpdateArtworkAuroraPulse();

                if (_currentMode == WindowMode.Taskbar)
                {
                    var capsuleRadius = ResolveCapsuleCornerRadius();
                    MainBorder.CornerRadius = capsuleRadius;
                    TopBorder.CornerRadius = capsuleRadius;
                    var innerRadius = CapsuleGlowPolicy.ResolveInnerCornerRadius(capsuleRadius);
                    AmbientGlow.CornerRadius = innerRadius;
                    if (ArtworkAuroraGlow is not null)
                    {
                        ArtworkAuroraGlow.CornerRadius = innerRadius;
                    }
                    // 新胶囊设计自带 1px 高光描边（横竖都保留）：宽度归零会让描边画刷的悬停动画完全不可见。
                    SyncTaskbarBorderThickness();
                    SyncAmbientGlowColor(pulseOnColorChange: !artworkChanged);
                    UpdateCapsuleAppearance(isHovered: InteractionSurface.IsMouseOver, immediate: false);
                }

                Visibility = Visibility.Visible;
                // 歌词换行过渡在途时不发尺寸请求：那一发会带着新行宽度立刻伸缩，而屏幕上还是旧行在淡出，
                // 胶囊就会为尚未落屏的内容先腾出一个空洞。请求改由过渡落屏帧补发。
                // Withheld while a lyric line transition is in flight: sending now would stretch on the new line's width
                // while the old line is still fading out, opening a hole for content that is not on screen yet. The
                // transition's landing frame sends the request instead.
                if (!_lyricTransitionPending)
                    RaiseDesiredSizeChanged();
            });
        }

        private static bool IsTimelineJump(MediaSnapshot previous, MediaSnapshot current, DateTimeOffset now) =>
            current.Position + 0.18 < previous.Position ||
            Math.Abs(TaskbarExperiencePolicy.GetLyricPosition(previous, now) - TaskbarExperiencePolicy.GetLyricPosition(current, now)) > 1.15;

        // Only the live provider path uses this shortcut. Settings replays reapply the full presentation.
        internal bool TryApplyTimelineSnapshot(MediaSnapshot snapshot)
        {
            var previous = _snapshot;
            if (IsHoldingTrackGap || _pendingSpotifySnapshot is not null || _currentMode != WindowMode.Taskbar || !previous.IsConnected || _transportPlayback.IsActive ||
                (previous.Position == snapshot.Position && previous.TimelineUpdatedAt == snapshot.TimelineUpdatedAt) ||
                snapshot with { Position = previous.Position, TimelineUpdatedAt = previous.TimelineUpdatedAt,
                    AppleMusicClock = previous.AppleMusicClock } != previous)
                return false;

            // Paused seeks must realign the held lyric window. Playing seeks and late reports
            // go through the regular seek/arrival path, including its immediate word positioning.
            var now = DateTimeOffset.UtcNow;
            if (snapshot.TimelineUpdatedAt < previous.TimelineUpdatedAt ||
                (!snapshot.IsPlaying && snapshot.Position != previous.Position) || IsTimelineJump(previous, snapshot, now))
                return false;

            _snapshot = snapshot;
            if (snapshot.IsPlaying && IsLoaded && IsVisible && !IsBackgroundPruned)
            {
                UpdateTaskbarProgress();
                // A small clock correction can move back from a settled word into its highlight.
                if (!_lyricHighlightTimer.IsEnabled && _currentLyricLine is not null &&
                    TaskbarExperiencePolicy.GetLyricPosition(snapshot, now) < TaskbarExperiencePolicy.GetLyricPosition(previous, now))
                    RefreshLyricHighlightPresentation();
            }
            return true;
        }

        private void ClearArtworkSource()
        {
            StopArtworkSwap();
            SongImage.ImageSource = null;
            SongImageSpin.Angle = 0; // The static record shares the artwork transform.
            BackgroundImage.Source = null;
        }

        /// <summary>
        /// 用快照中的歌词和实时位置更新标题区域的当前行；无歌词时恢复标题。
        /// Shows the active lyric line in the title slot from the snapshot and real-time position; restores the title when lyrics are absent.
        /// </summary>
        /// <returns>当前歌词行是否发生切换。/ Whether the active lyric line changed.</returns>
        private bool UpdateLyricLine(MediaSnapshot snapshot, double position)
        {
            // BUG-927: layout, playback and progress callbacks can all enter here during the cover wait.
            if (_pendingSpotifySnapshot is not null) return false;
            var settings = SettingsManager.Current;
            var update = _lyricPresenter.Update(snapshot.Lyrics, position);
            var languageMode = _currentMode == WindowMode.Taskbar
                ? settings.LyricsLanguageMode
                : LyricLanguagePresentationPolicy.OutsideCapsule(settings.LyricsLanguageMode);
            var resolved = LyricLanguagePresentationPolicy.ResolveLine(update.CurrentLine, languageMode);
            string nextPreview = LyricLanguagePresentationPolicy.ResolveCapsuleNextPreview(
                update.NextLine,
                languageMode,
                previewEnabled: true);
            // Translation and romanization are alternatives for a bilingual second row.
            // A repeated chorus is still a valid next line, even if both lines have the same text.
            string Alternative(string text) => languageMode == LyricsLanguageMode.Bilingual &&
                !text.AsSpan().Trim().SequenceEqual(resolved.PrimaryText.AsSpan()) ? text : string.Empty;

            // Keep the user's second-line order. Only use the resolved reading when this
            // slot actually has text, so an absent translation cannot displace next-line preview.
            var translation = Alternative(update.TranslationText).Length == 0 ? string.Empty : resolved.SecondaryText;
            var romanization = Alternative(update.RomanizationText);
            bool textChanged = update.Changed ||
                !string.Equals(_activeLyric, resolved.PrimaryText, StringComparison.Ordinal) ||
                !string.Equals(_nextLyric, nextPreview, StringComparison.Ordinal) ||
                !string.Equals(_translatedLyric, translation, StringComparison.Ordinal) ||
                !string.Equals(_romanizedLyric, romanization, StringComparison.Ordinal);
            _promotePreview = update.Changed && _previewLine is not null &&
                ReferenceEquals(_previewLine, update.CurrentLine) &&
                ReferenceEquals(_capsuleVocalDocument, snapshot.Lyrics?.Document) &&
                position - _previewLine.Start is >= 0 and <= .25;
            _previewLine = update.NextLine;
            _activeLyric = resolved.PrimaryText;
            _nextLyric = nextPreview;
            _translatedLyric = translation;
            _romanizedLyric = romanization;
            SetCurrentLyricLine(resolved.TimingLine);
            UpdateCapsuleVocalLine(snapshot, position);
            return textChanged;
        }

        /// <summary>
        /// 随播放位置推进高频检查歌词切行，行变更时平滑触发呈现过渡。
        /// Periodically evaluates lyric line advancement with playback position and triggers presentation on line changes.
        /// </summary>
        private void UpdateLyricProgress(double position)
        {
            if (UpdateLyricLine(_snapshot, position))
            {
                ApplyLyricPresentation();
            }
        }

        private void ApplyIslandLyricGeometry()
        {
            // The layout engine sizes only the primary viewport. The secondary row must
            // follow it through each resize, including the first layout after taskbar mode.
            SongLyricsSecondaryContainer.Width = SongLyricsContainer.Width;
            var height = SongInfoStackPanel.Height;
            if (!double.IsFinite(height) || height <= 0)
                return;

            // Metadata and lyrics occupy the same viewport at different times.
            // Fit each independently from its requested size, never the previous fit.
            if (_requestedTitleSize <= 0) return;
            double titleHeight = ShowArtistRow ? Math.Round(height * .535) : height;
            SongTitleContainer.Height = titleHeight;
            SongArtistContainer.Height = Math.Max(0, height - titleHeight);
            SongTitle.FontSize = FitMediaLine(_requestedTitleSize, titleHeight, SongTitle.FontFamily.LineSpacing, false);
            SongArtist.FontSize = ShowArtistRow
                ? FitMediaLine(_requestedArtistSize, height - titleHeight, SongArtist.FontFamily.LineSpacing, false)
                : _requestedArtistSize;

            var rowHeight = SongLyricsSecondaryContainer.Visibility == Visibility.Visible ? height / 2 : height;
            SongLyricsContainer.Height = rowHeight;
            SongLyricsSecondaryContainer.SetCurrentValue(FrameworkElement.HeightProperty, rowHeight);
            SongLyrics.FontSize = FitMediaLine(_requestedTitleSize, rowHeight, SongLyrics.FontFamily.LineSpacing, false);
            if (SongLyricsPanel.Visibility == Visibility.Visible)
                SongTitle.FontSize = SongLyrics.FontSize;
        }

        private void ApplyLyricPresentation(bool animate = true)
        {
            var settings = SettingsManager.Current;
            var showLyrics = ShowCurrentLyric;
            // 第二行按用户在歌词页里排的顺序取第一个有内容的来源（默认 翻译 → 音译 → 下一句）：某个来源缺失时不再空着。
            // The second line takes the first source with content along the order the user arranged on the Lyrics page (translation,
            // romanization, next line by default), so a missing source no longer leaves the row blank.
            bool horizontalTaskbar = _currentMode == WindowMode.Taskbar && !_isVertical;
            LyricsSecondaryLineMode? secondarySource = null;
            _secondaryLyric = _compactGame || !settings.TwoLineLyricsEnabled ? string.Empty : LyricsSecondaryLinePolicy.Resolve(
                settings.LyricsSecondaryLine,
                _nextLyric,
                _translatedLyric,
                _romanizedLyric,
                out secondarySource);
            var showSecondary = showLyrics &&
                                settings.TwoLineLyricsEnabled &&
                                !string.IsNullOrEmpty(_secondaryLyric);

            bool roll = PrepareDualLyricRoll(animate, showSecondary && secondarySource == LyricsSecondaryLineMode.NextLine);
            SongMetadataPanel.Visibility = showLyrics ? Visibility.Collapsed : Visibility.Visible;
            SongLyricsPanel.Visibility = showLyrics ? Visibility.Visible : Visibility.Collapsed;

            var newPrimary = showLyrics ? _activeLyric : string.Empty;
            var newSecondary = showSecondary ? _secondaryLyric : string.Empty;
            // A duplicate media snapshot must not replace the outgoing text halfway through its fade.
            if (animate && _lyricTransitionPending && newPrimary == _pendingPrimaryLyric && newSecondary == _pendingSecondaryLyric)
                return;
            var lyricChanged = _activeLyric != _lastDisplayedLyric;
            _lastDisplayedLyric = _activeLyric;

            SongLyricsSecondaryContainer.Visibility = showSecondary ? Visibility.Visible : Visibility.Collapsed;
            Grid.SetRowSpan(SongLyricsContainer, showSecondary ? 1 : 2);
            if (_currentMode == WindowMode.DynamicIsland)
                ApplyIslandLyricGeometry();
            else
                ConfigureTaskbarLyricRowGeometry(SongInfoStackPanel.Height, showSecondary);

            // 有动效、歌词可见、文本确实换了行 → 播放淡出→淡入+微上移过渡。
            // 换行淡出期间停止并收起旧行的擦亮层，避免在旧行文本上提前推进新行时间轴导致度量错位。
            // Motion enabled, lyrics visible, text actually changed → play fade-out → fade-in with a micro upward translate.
            // Stop and hide the highlight layer during fade-out to prevent the new timeline from advancing against the old text.
            // A newly opened island has no outgoing lyric to fade. Show the first line immediately.
            if (animate && !horizontalTaskbar && (lyricChanged || _lyricTransitionPending) && showLyrics &&
                !string.IsNullOrEmpty(SongLyrics.Text) && !string.IsNullOrEmpty(newPrimary) && CurrentMotion.UseTransitions)
            {
                _lyricTransitionPending = true;
                StopLyricHighlight();
                // 尺寸请求压到过渡完成时再发：容器必须跟着已落屏的内容走，而不是替还没写进去的新行先腾地方。
                // Hold the size request until the transition lands: the container must follow content that is on screen,
                // not pre-stretch for a line that has not been written yet.
                AnimateLyricLineTransition(newPrimary, newSecondary);
            }
            else
            {
                if (_lyricTransitionPending || !showLyrics) CancelLyricLineTransition();
                // Horizontal lyrics are populated by ApplyMarqueeLayout, including styled previews.
                if (!horizontalTaskbar || !showLyrics) SongLyrics.Text = newPrimary;
                SongLyricsSecondary.Text = newSecondary;
                if (horizontalTaskbar)
                {
                    // 横向任务栏在元数据与歌词之间切换（或固定宽度/限宽模式下宿主长度未变）时，
                    // 必须走同一套节区几何重算，才能把歌词容器、跑马灯视口与渐隐遮罩同步展开至完整文字区。
                    // Recompute horizontal taskbar section geometry here so metadata <-> lyric switches under
                    // Fixed width (or clamped FollowContent where host length does not change) always expand
                    // the lyric container, marquee viewport, and edge-fade mask to the full text zone.
                    ApplyTaskbarSectionGeometry(ResolveCurrentPrimaryLength());
                }
                else
                {
                    _lastAnchorWidth = UpdateMediaTextCentering(_lastPrimaryLength, _lastTextLeft, _lastTextWidth);
                    ApplyMarqueeLayout(ResolveMarqueeReplayWidth());
                }
                RefreshLyricHighlightPresentation();
                ApplyTaskbarSecondaryLyricAppearance();
                if (roll)
                    StartDualLyricRoll();
                else if (horizontalTaskbar && showLyrics && (lyricChanged || !BelievedPlaying))
                    SetCapsuleLyricArrival(lyricChanged && BelievedPlaying && IsVisible && !IsAdvancePruned &&
                        !_skipCapsuleLineEntrance && _currentLyricLine is { } line &&
                        TaskbarExperiencePolicy.GetLyricPosition(EffectiveSnapshot, DateTimeOffset.UtcNow) - line.Start <= 0.22, CurrentMotion);
            }

            if (IsCompactVerticalPureCover)
                RefreshCompactVerticalTooltip();
            if (!_lyricTransitionPending) RaiseDesiredSizeChanged();
        }

        /// <summary>
        /// 歌词换行过渡：50 ms 淡出旧行 → 写入新文本 → 160 ms 淡入+微上移 2.5 DIP 新行。
        /// Lyric line crossfade: 50 ms fade-out of the old line → write new text → 160 ms fade-in with a 2.5 DIP micro upward translate.
        /// </summary>
        private void AnimateLyricLineTransition(string newPrimary, string newSecondary)
        {
            long version = ++_lyricTransitionVersion;
            _pendingPrimaryLyric = newPrimary;
            _pendingSecondaryLyric = newSecondary;
            double opacity = SongLyricsPanel.Opacity;
            SongLyricsPanel.BeginAnimation(OpacityProperty, null);
            SongLyricsPanel.Opacity = opacity;
            var fadeOut = new DoubleAnimation(opacity, 0, TimeSpan.FromMilliseconds(50))
            {
                EasingFunction = new PowerEase { Power = 2, EasingMode = EasingMode.EaseInOut }
            };
            DisplayRefreshRatePolicy.ApplyDesiredFrameRate(fadeOut);
            fadeOut.Completed += (_, _) =>
            {
                if (version != _lyricTransitionVersion || !_lyricTransitionPending) return;
                SongLyricsPanel.BeginAnimation(OpacityProperty, null);
                SongLyricsPanel.Opacity = 0;
                SongLyrics.Text = newPrimary;
                SongLyricsSecondary.Text = newSecondary;
                _lineStartedAt = DateTimeOffset.UtcNow;
                _lyricTransitionPending = false;

                // Measure and request space for the new line before laying it out and fading it in.
                RaiseDesiredSizeChanged();
                _lastAnchorWidth = UpdateMediaTextCentering(_lastPrimaryLength, _lastTextLeft, _lastTextWidth);
                if (SongLyricsPanel.RenderTransform is not TranslateTransform translate)
                {
                    translate = new TranslateTransform();
                    SongLyricsPanel.RenderTransform = translate;
                }
                translate.BeginAnimation(TranslateTransform.YProperty, null);
                translate.Y = 2.5;
                GlassControlMotion.Animate(translate, TranslateTransform.YProperty, 0, TimeSpan.FromMilliseconds(160), true);
                GlassControlMotion.Animate(SongLyricsPanel, OpacityProperty, 1, TimeSpan.FromMilliseconds(160), true);
                ApplyMarqueeLayout(ResolveMarqueeReplayWidth());
                RefreshLyricHighlightPresentation();
            };
            SongLyricsPanel.BeginAnimation(OpacityProperty, fadeOut, HandoffBehavior.SnapshotAndReplace);
        }

        private void CancelLyricLineTransition()
        {
            EndDualLyricRoll();
            SetCapsuleLyricArrival(false, default);
            _lyricTransitionVersion++;
            _lyricTransitionPending = false;
            SongLyricsPanel.BeginAnimation(OpacityProperty, null);
            SongLyricsPanel.Opacity = 1;
            if (SongLyricsPanel.RenderTransform is TranslateTransform translate)
            {
                translate.BeginAnimation(TranslateTransform.YProperty, null);
                translate.Y = 0;
            }
        }

        /// <summary>
        /// 获取当前生效的强调色（优先提取自当前封面主色，无封面时回退至应用强调色或系统高亮色）。
        /// Gets the effective accent color (prioritizing current artwork dominant color).
        /// </summary>
        internal Color GetEffectiveAccentColor()
        {
            if (ActiveSystemStyle is { } system) return system.HighContrast ? system.Ink : _systemAccent;
            var visualPreferences = SettingsManager.Current.FullPanelPresentation;
            if (visualPreferences.HasShaderMaterial && !visualPreferences.GetMaterial().FollowArtwork)
                return GradFlowMaterialSettings.ParseColor(visualPreferences.GetMaterial().Color1);
            // The capsule and expanded panel sample the same current artwork. The legacy global
            // cache may belong to another cover or choose a different hue on multicolour sleeves.
            if (BitmapHelper.UseAlbumArtAsAccentColor && _snapshot.Artwork is { } artwork)
            {
                if (!ReferenceEquals(_displayAccentArtwork, artwork))
                {
                    _displayAccentArtwork = artwork;
                    _displayArtworkAccent = PanelArtworkPalettePolicy.Resolve(artwork).Accent;
                    _displayArtworkProgressColors = CapsuleGlowPolicy.ExtractArtworkProgressColors(artwork);
                }
                return _displayArtworkAccent;
            }
            _displayAccentArtwork = null;
            _displayArtworkProgressColors = null;

            if (_currentMode == WindowMode.Taskbar && _snapshot.Artwork is null &&
                SettingsManager.Current.Appearance.AccentColorMode == AccentColorMode.FollowArtwork && !SystemParameters.HighContrast)
                return CapsuleContrastPolicy.CoverlessAccent;
            if (Application.Current?.TryFindResource("AfAccentBrush") is SolidColorBrush accentBrush)
            {
                return accentBrush.Color;
            }
            return SystemColors.HighlightColor;
        }

        /// <summary>
        /// 将当前生效的强调色同步到四周环境微光渐变层（AmbientGlow）与唱片中心极光星云（ArtworkAuroraGlow）。
        /// Syncs the current effective accent colour into the ambient glow and artwork aurora gradient stops.
        /// </summary>
        private Color GetEffectiveLightColor() =>
            (SettingsManager.Current.FullPanelPresentation.HasShaderMaterial &&
                !SettingsManager.Current.FullPanelPresentation.GetMaterial().FollowArtwork ||
                BitmapHelper.UseAlbumArtAsAccentColor && _snapshot.Artwork is not null)
                ? PanelArtworkPalettePolicy.ResolveAmbient(GetEffectiveAccentColor(), _isDarkAppearance).Primary
                : GetEffectiveAccentColor();

        private void SyncAmbientGlowColor(bool pulseOnColorChange = true)
        {
            Color c = GetEffectiveAccentColor();
            bool focus = UsesFocusPalette;
            bool focusChanged = focus != _capsuleFocusPalette;
            _capsuleFocusPalette = focus;
            UpdateCapsuleVisualTheme();
            bool animateRimColor = _currentMode == WindowMode.Taskbar && _isConnected && _snapshot.Artwork is not null &&
                CurrentMotion.UseDecorativeEffects && !IsAdvancePruned && !_isHostVisibilitySuspended && !focusChanged;

            Color light, rimAccent, edge;
            (Color Album, Color Reading) glass;
            (Color Primary, Color Secondary, Color Core, Color Scrim) stagePalette;
            if (_capsuleField is { } field)
            {
                glass = (field.FieldStart, field.FieldMid);
                edge = field.FieldEnd;
                light = BlendColor(field.Orb2Core, field.LyricSung, 0.32);
                rimAccent = field.LyricSung;
                stagePalette = (light, BlendColor(field.Orb3Core, field.LyricSung, 0.32), field.LyricPeak, field.FieldMid);
            }
            else
            {
                var preferences = SettingsManager.Current.FullPanelPresentation;
                bool manual = preferences.HasShaderMaterial && !preferences.GetMaterial().FollowArtwork;
                var art = !manual && BitmapHelper.UseAlbumArtAsAccentColor ? _displayArtworkProgressColors : null;
                bool chromatic = art?.IsChromatic ?? !OpticalColorCurve.IsNeutralChroma(OklchColor.FromColor(c).C);
                light = GetEffectiveLightColor();
                rimAccent = _isDarkAppearance ? CapsuleGlowPolicy.ResolveLuminousAccent(light) : light;
                stagePalette = CapsuleGlowPolicy.ResolveKineticStagePalette(c, art?.Secondary, chromatic, _isDarkAppearance);
                glass = CapsuleGlowPolicy.ResolveDarkGlassTones(c, (_snapshot.Artwork is not null || manual) && chromatic);
                edge = Color.FromRgb(0x30, 0x30, 0x30);
            }
            if (focus)
            {
                Color Reflection(Color color) => PanelColorFieldPolicy.SoftenColor(color, 0.68, 0.050,
                    maxLightness: _isDarkAppearance ? 0.63 : 0.79);
                rimAccent = Reflection(_capsuleField?.LyricHalo ?? rimAccent);
                rimAccent.A = 0xB8;
                // Keep the fill above the legacy luminous-accent boost so it does not
                // replace the softened pigment with a bright default reflection.
                light = PanelColorFieldPolicy.SoftenColor(light, 0.68, 0.042, minLightness: 0.52, maxLightness: 0.62);
                glass = (PanelColorFieldPolicy.SoftenColor(glass.Album, 0.75, 0.037), glass.Reading);
                stagePalette = (Reflection(stagePalette.Primary), Reflection(stagePalette.Secondary),
                    Reflection(stagePalette.Core), stagePalette.Scrim);
            }
            CapsuleRimGlow.SetAccentColor(rimAccent, animateRimColor);
            CapsuleRimGlow.SetSecondaryAccentColor(stagePalette.Secondary, animateRimColor);
            bool fadeGlass = animateRimColor && IsLoaded && IsVisible && !_snapFieldColors;
            _snapFieldColors = false;
            _innerPalette.Set(ShellAlbumTone, glass.Album, fadeGlass);
            _innerPalette.Set(ShellReadingTone, glass.Reading, fadeGlass);
            _innerPalette.Set(ShellEdgeTone, edge, fadeGlass);
            SetCapsuleInnerPalette(light, stagePalette, fadeGlass);

            SyncProgressRailColors(c, focus, !focusChanged);
            SyncVolumeWaterPalette();

            ApplySpectrumForeground(SongTitle.Foreground);

            if (pulseOnColorChange && _lastRippleColor is not null && _lastRippleColor.Value != c)
            {
                TriggerArtworkAuroraRipple();
            }
            _lastRippleColor = c;
        }

        private void SyncProgressRailColors(Color accent, bool focus, bool allowTransition)
        {
            if (ActiveSystemStyle is { } system)
            {
                ApplySystemProgress(system);
                return;
            }
            var preferences = SettingsManager.Current.FullPanelPresentation;
            bool albumCapsuleBg = SettingsManager.Current.TaskbarExperience.CapsuleBackgroundMode == CapsuleBackgroundMode.AlbumColor &&
                _snapshot.Artwork is not null;
            bool useArtwork = albumCapsuleBg || (BitmapHelper.UseAlbumArtAsAccentColor &&
                (!preferences.HasShaderMaterial || preferences.GetMaterial().FollowArtwork));
            var palette = useArtwork && _displayArtworkProgressColors is { } artwork
                ? CapsuleGlowPolicy.ResolveProgressRailPalette(artwork.Primary, artwork.Secondary, _isDarkAppearance, artwork.IsChromatic, focus)
                : CapsuleGlowPolicy.ResolveProgressRailPalette(accent, null, _isDarkAppearance,
                    isChromatic: !OpticalColorCurve.IsNeutralChroma(OklchColor.FromColor(accent).C), useFocusPalette: focus);

            bool highContrast = SystemParameters.HighContrast;
            // The capsule's hairline track tapers independently of the expanded player's rail.
            palette.TrackStart = Color.FromArgb((byte)(_isDarkAppearance ? 0x1C : 0x20), palette.TrackStart.R, palette.TrackStart.G, palette.TrackStart.B);
            palette.TrackEnd = Color.FromArgb((byte)(_isDarkAppearance ? 0x0A : 0x0E), palette.TrackEnd.R, palette.TrackEnd.G, palette.TrackEnd.B);
            if (highContrast)
            {
                var ink = SystemColors.WindowTextColor;
                var track = Color.FromArgb(0x52, ink.R, ink.G, ink.B);
                palette = (ink, ink, ink, track, track, Colors.Transparent, ink, ink, Colors.Transparent, Colors.Transparent);
            }

            bool animate = allowTransition && CurrentMotion.UseTransitions && !highContrast && !IsAdvancePruned && !_isHostVisibilitySuspended;
            SetRailGradient("TaskbarRestProgressBrush", animate, palette.Tail, palette.Tip, palette.Body);
            SetRailGradient("TaskbarRestProgressTrackBrush", false, palette.TrackStart, palette.TrackEnd, palette.TrackStart);
            SetRailGradient("TaskbarRestProgressGlowBrush", animate, palette.GlowStart, palette.GlowEnd);
            var tip = palette.TipSheen;
            SetRailGradient("TaskbarRestProgressTipSheenBrush", animate, Color.FromArgb(0, tip.R, tip.G, tip.B), tip);
        }

        private void SetRailGradient(string key, bool animate, Color first, Color last, Color? middle = null)
        {
            var brush = (LinearGradientBrush)Resources[key];
            var stops = brush.GradientStops;
            bool replace = brush.IsFrozen || stops.IsFrozen || stops[0].IsFrozen || stops[^1].IsFrozen ||
                (middle.HasValue && stops[1].IsFrozen);
            if (replace)
            {
                if (stops[0].Color == first && stops[^1].Color == last &&
                    (middle is null || stops[1].Color == middle.Value)) return;
                brush = brush.Clone();
                animate = false;
            }

            void SetStop(GradientStop stop, Color target)
            {
                var property = GradientStop.ColorProperty;
                if ((Color)stop.GetAnimationBaseValue(property) == target)
                {
                    if (!animate && stop.HasAnimatedProperties) stop.BeginAnimation(property, null);
                    return;
                }

                var previous = stop.Color;
                stop.BeginAnimation(property, null);
                stop.Color = target;
                if (animate && previous != target)
                {
                    var colorTransition = new ColorAnimation(previous, target, CurrentMotion.StandardDuration)
                    {
                        EasingFunction = CreateEaseOut(),
                        FillBehavior = FillBehavior.Stop
                    };
                    DisplayRefreshRatePolicy.ApplyDesiredFrameRate(colorTransition);
                    stop.BeginAnimation(property, colorTransition);
                }
            }

            SetStop(brush.GradientStops[0], first);
            if (middle is { } center) SetStop(brush.GradientStops[1], center);
            SetStop(brush.GradientStops[^1], last);
            // A theme resource lookup can freeze the brush as soon as it is published.
            if (replace) Resources[key] = brush;
        }

        /// <summary>根据当前可见文本发布自动尺寸请求。/ Raises an auto-size request for the visible text.</summary>
        /// <param name="isForcedRefresh">是否绕过内容指纹去重。/ Whether the content-fingerprint dedupe is bypassed.</param>
        private void RaiseDesiredSizeChanged(bool isForcedRefresh = false)
        {
            // All callers share the same landing boundary, including snapshot-driven settings replays.
            if (_lyricTransitionPending && !isForcedRefresh) return;
            if (_layoutEngine?.CurrentOrientation is not { } orientation)
                return;

            var lyricsVisible = SongLyricsPanel.Visibility == Visibility.Visible;
            bool verticalTaskbar = _currentMode == WindowMode.Taskbar && _isVertical;
            var visibleText = lyricsVisible ? _activeLyric : verticalTaskbar ? _actualTitle : ResolveCurrentTitleBaseText();
            var secondaryText = lyricsVisible && SongLyricsSecondaryContainer.Visibility == Visibility.Visible
                ? _secondaryLyric
                : string.Empty;
            var artist = !lyricsVisible && SongArtistContainer.Visibility != Visibility.Collapsed ? _actualArtist : string.Empty;
            // Spectrum tuning and metric selection never change their reserved widths. Keeping
            // those values (or play/pause) in the fingerprint causes redundant host size
            // animations and visibly nudges title/artist/lyrics while sliders are adjusted.
            // 频谱柱数是唯一的例外：它决定频谱组件宽度，因此必须参与指纹，否则改柱数后宿主不会重新发布尺寸。
            // The spectrum bar count is the one exception: it decides the spectrum width, so it belongs in the
            // fingerprint; leaving it out would stop the host from republishing the size after a bar-count change.
            //
            // 「无媒体时保留哪些组件」也必须显式拼进来：它是列表字段，记录生成的 ToString 只会打印列表的**类型名**，
            // 因此在没有媒体时改这份列表（媒体栏长度随之改变）会被指纹去重挡掉，整条媒体栏停在旧长度上。
            // The "components kept without media" list has to be spelled out as well: it is a list field, and the record's generated
            // ToString prints only the list's **type name**, so changing that list while there is no media (which changes the bar length)
            // would be deduplicated away and the bar would keep its old length.
            var verticalBarWidth = verticalTaskbar
                ? (MainBorder.Width > 0 ? MainBorder.Width : (_layoutEngine?.CurrentLayout?.Canvas.Width ?? TaskbarVerticalLayout.WidthDip))
                : 0;
            var fingerprint = $"{orientation}|{verticalBarWidth:0.##}|{visibleText}|{secondaryText}|{artist}|{SongTitle.FontSize:0.##}|{SongArtist.FontSize:0.##}|{SettingsManager.Current.LayoutLengthScalePercent:0.##}|{SettingsManager.Current.LayoutThicknessScalePercent:0.##}|{SettingsManager.Current.LyricsEnabled}|{SettingsManager.Current.TwoLineLyricsEnabled}|{SettingsManager.Current.CapsuleNextLinePreviewEnabled}|{SettingsManager.Current.LyricsLanguageMode}|{SettingsManager.Current.LyricsSecondaryLine}|{string.Join(',', LyricsSecondaryLinePolicy.ResolveOrder(SettingsManager.Current.LyricsSecondaryLine))}|{SettingsManager.Current.TaskbarExperience}|{SpectrumSurfaceWidth:0.##}|{SettingsManager.Current.SpectrumComponent.ContentHeightDip:0.##}|{_snapshot.IsConnected}|{_snapshot.Duration > 0}|{_isRestLayerEmpty}|{string.Join(',', SettingsManager.Current.TaskbarExperience.IdleComponents ?? [])}|{string.Join(',', SettingsManager.Current.TaskbarExperience.RestComponentOrder ?? [])}";

            // 没有订阅者的请求不会被任何宿主消费，因此不能记入指纹；否则订阅后的首次请求会被去重丢弃，
            // 媒体栏在上一次媒体连接之前一直停留在预设长度。
            // A request raised without a subscriber is never consumed, so it must not be recorded: otherwise the first
            // request after the host subscribes is dropped by the dedupe and the bar keeps its preset length until the next
            // media connection.
            if (DesiredSizeChanged is null)
                return;

            if (!isForcedRefresh && fingerprint == _lastSizeFingerprint)
                return;

            _lastSizeFingerprint = fingerprint;
            var textWidth = EnsureMeasuredMediaTextWidth();
            double measuredPrimary = textWidth;
            if (_currentMode == WindowMode.DynamicIsland && _isVertical && lyricsVisible)
            {
                // A one-character lyric can be narrower than its line height. The vertical
                // host still needs room for every visible row at the preset font size.
                int rows = SongLyricsSecondaryContainer.Visibility == Visibility.Visible ? 2 : 1;
                measuredPrimary = Math.Max(textWidth, rows * Math.Ceiling(SongTitle.FontSize * SongLyrics.FontFamily.LineSpacing));
            }
            var preset = LayoutPresets.GetLayout(_currentMode, orientation);
            var request = LayoutSizeCalculator.Calculate(
                preset,
                SettingsManager.Current.LayoutLengthScalePercent / 100.0,
                SettingsManager.Current.LayoutThicknessScalePercent / 100.0,
                measuredPrimary,
                double.PositiveInfinity,
                fingerprint,
                isForcedRefresh);
            if (verticalTaskbar)
            {
                // 安全空间暂时不足时仍请求完整文字高度，空间恢复后无需等到下一首歌。
                // Measure the full request even in a short slot so text can return without a track change.
                double targetHeight = verticalBarWidth;
                double primaryHeight = 0, fullHeight = 0;
                if (_isConnected && TaskbarVerticalLayout.CanMeasureText(verticalBarWidth))
                {
                    double columnWidth = verticalBarWidth -
                        2 * (TaskbarVerticalLayout.ConnectedBorderDip + TaskbarVerticalLayout.TextSideInset);
                    // A previous cover-only layout can still carry another display's text width.
                    bool showProgress = _snapshot.Duration > 0 && SettingsManager.Current.TaskbarExperience.Normalize().RestProgressVisible;
                    var geometry = TaskbarVerticalLayout.ResolveTextGeometry(verticalBarWidth, showProgress);
                    // 只按竖栏的高度上限折叠超长标题，不能用动画中间高度压缩下一次布局请求。
                    // Bound wrapping by the maximum sidebar height, never by an intermediate animation frame.
                    SongTitle.MaxHeight = geometry.MaximumTextHeight;
                    int rowCount = SongLyricsSecondaryContainer.Visibility == Visibility.Visible ? 2 : 1;
                    SongLyrics.MaxHeight = SongLyricsSecondary.MaxHeight =
                        Math.Floor(geometry.MaximumTextHeight / rowCount) - 1;
                    FitTaskbarFonts(columnWidth);
                    ConfigureVerticalTextColumn(columnWidth);
                    var visiblePanel = lyricsVisible ? (FrameworkElement)SongLyricsPanel : SongMetadataPanel;
                    // WPF 尚未把 TextBlock 的变化传递到外层；立即测量时不能复用上一首或上一句的高度。
                    // WPF has not yet propagated a text change up the tree during a synchronous track or lyric switch.
                    if (lyricsVisible)
                    {
                        CapsuleLyricInk.InvalidateMeasure();
                        SongLyricsContainer.InvalidateMeasure();
                        SongLyricsSecondaryContainer.InvalidateMeasure();
                    }
                    else
                    {
                        SongTitleContainer.InvalidateMeasure();
                        SongArtistContainer.InvalidateMeasure();
                    }
                    visiblePanel.InvalidateMeasure();
                    visiblePanel.Measure(new Size(columnWidth, double.PositiveInfinity));
                    fullHeight = Math.Ceiling(visiblePanel.DesiredSize.Height);
                    primaryHeight = lyricsVisible || !ShowArtistRow
                        ? fullHeight : Math.Ceiling(SongTitleContainer.DesiredSize.Height);
                    targetHeight = geometry.DesiredHeight(verticalBarWidth, primaryHeight, fullHeight);
                }

                if (VerticalPrimaryTextHeightDip != primaryHeight || VerticalFullTextHeightDip != fullHeight)
                {
                    VerticalPrimaryTextHeightDip = primaryHeight;
                    VerticalFullTextHeightDip = fullHeight;
                    // 同一空位下切歌也可能改变显隐，宿主未必需要重新调整尺寸。
                    // A new track can fit differently while the host remains clamped to the same slot.
                    ApplyVerticalTaskbarGeometry(ResolveCurrentPrimaryLength());
                }

                request = request with
                {
                    Width = verticalBarWidth,
                    Height = targetHeight
                };
            }
            if (_currentMode == WindowMode.Taskbar && orientation == LayoutOrientation.Horizontal)
            {
                var experience = SettingsManager.Current.TaskbarExperience.Normalize();
                var restVisibility = ResolveRestVisibility(experience);
                var visibleComponents = TaskbarRestLayoutPolicy
                    .ResolveOrder(experience.RestComponentOrder)
                    .Where(component => TaskbarRestLayoutPolicy.IsVisible(component, restVisibility))
                    .ToArray();
                // A track or font change in a tight slot still requests the full
                // cover footprint so both Fixed and FollowContent can recover.
                var (leadingInset, trailingInset) = TaskbarRestMetrics.Insets(visibleComponents,
                    NormalTaskbarHeight, ArtworkScale, EqualArtworkInsets, MainBorder.BorderThickness.Left);
                var metrics = ResolveRestMetrics(experience.Density) with
                {
                    ArtworkWidth = ResolveTaskbarDiscSize(NormalTaskbarHeight, ArtworkScale)
                };
                var sectionGap = TaskbarExperiencePolicy.ResolveSectionGap(experience.Density, experience.ComponentSpacingDip);
                // 悬停层下限属于媒体文字组件：它只把文字区撑到"悬停控件放得下"，不再另算一段宽度。
                // The hover-layer minimum belongs to the media text component: it only widens the text region enough for the hover controls
                // instead of adding a separate span of width.
                var hoverMinimum = ResolveHoverLayerMinimumWidth(experience);
                // Both title and lyric rows use measured single-line content plus breathing room.
                var textClearance = lyricsVisible && experience.LengthMode == TaskbarLengthMode.FollowContent ? 16 : 10;
                var targetTextWidth = Math.Max(textWidth + textClearance, TaskbarCompactTextWidth);

                bool artworkVisible = visibleComponents.Contains(TaskbarRestComponent.Artwork);
                double ContentWidth(double availableTextWidth) => TaskbarExperiencePolicy.CalculateRestWidth(
                    visibleComponents,
                    leadingInset,
                    Math.Max(availableTextWidth, hoverMinimum),
                    trailingInset,
                    sectionGap,
                    metrics.WidthOf,
                    double.PositiveInfinity);

                var contentWidth = ContentWidth(targetTextWidth);
                // A compact preferred width leaves space for an inline next-phrase preview when lyrics are shown.
                // Pure title rows without lyrics shrink naturally to content instead of leaving an empty void on the right.
                if (lyricsVisible && _snapshot.IsConnected && experience.LengthMode == TaskbarLengthMode.FollowContent &&
                    visibleComponents.Contains(TaskbarRestComponent.MediaText))
                    contentWidth = Math.Max(contentWidth, PreferredConnectedCapsuleLengthDip);
                _minimumPrimaryLength = ContentWidth(0);
                _measuredArtworkAtEdge = artworkVisible && (visibleComponents[0] == TaskbarRestComponent.Artwork ||
                    visibleComponents[^1] == TaskbarRestComponent.Artwork);
                _measuredArtworkTrailing = artworkVisible && visibleComponents.Length > 1 &&
                    visibleComponents[^1] == TaskbarRestComponent.Artwork;
                _measuredArtworkFootprint = artworkVisible
                    ? (_measuredArtworkTrailing ? trailingInset : _measuredArtworkAtEdge ? leadingInset : 0)
                      + metrics.WidthOf(TaskbarRestComponent.Artwork) : 0;
                // Keep the full line request. Only the host knows the live safe slot and can
                // restore the requested width when taskbar icons move out of the way.
                request = request with
                {
                    Width = _snapshot.IsConnected && !_trackNotice
                        ? TaskbarExperiencePolicy.ResolvePrimaryLength(
                            contentWidth,
                            _minimumPrimaryLength,
                            double.PositiveInfinity,
                            experience.LengthMode,
                            experience.FixedLengthDip)
                        : contentWidth
                };
            }
            DesiredSizeChanged?.Invoke(this, new MediaBarSizeRequestEventArgs(request));
        }

        private void SongImageBorder_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!OwnsSurfaceRelease(sender, e)) return;
            if (e.ChangedButton != MouseButton.Left || ShouldSuppressSurfaceClick())
                return;

            if (!_isConnected)
            {
                if (_currentMode == WindowMode.Taskbar)
                {
                    // 点击闲置小月牙始终打开统一待机/连接面板；「打开音乐软件」作为面板/菜单内次级入口，不再劫持闲置图标主点击。
                    // Clicking the idle emblem always opens the unified standby/connection panel; quick-launch lives inside the panel/menu as a secondary action so it never hijacks the emblem click.
                    RequestOpenFullPanel();
                    e.Handled = true;
                }
                return;
            }

            e.Handled = true;
            if (CoverOpensPlayer)
            {
                // A hold or an attempted drag is not an instruction to switch apps.
                if (unchecked((uint)(e.Timestamp - _surfacePressTime)) < CapsuleCardGesture.HoldMs)
                    CoverPlayerRequested?.Invoke(this, _snapshot.SourceId);
                return;
            }
            ExecuteCapsuleClick(PlayerClickBindingPolicy.CapsuleRegion.Artwork);
        }

        /// <summary>
        /// 执行静置层的点击绑定。每个动作只发一个请求，因此封面与文字可以绑到不同结果而不会互相触发。
        /// Runs a rest-layer click binding. Each action raises exactly one request, so artwork and text can be bound to different
        /// results without triggering each other.
        /// </summary>
        private void ExecutePlayerClickAction(PlayerClickAction action)
        {
            switch (action)
            {
                case PlayerClickAction.TogglePlayPause:
                    if (!_canPlayPause)
                        return;
                    var now = DateTimeOffset.UtcNow;
                    var displayed = EffectiveSnapshot;
                    var targetPlaying = !(_transportPlayback.PendingPlaying ?? displayed.IsPlaying);
                    _transportPlayback.Arm(displayed, targetPlaying, now);
                    TaskbarPlayPauseMorph.IsPlaying = BelievedPlaying;
                    TaskbarRestPlayPauseMorph.IsPlaying = BelievedPlaying;
                    if (_snapshot.Lyrics is not null)
                    {
                        _skipCapsuleLineEntrance = true;
                        UpdateLyricLine(_snapshot, TaskbarExperiencePolicy.GetLyricPosition(EffectiveSnapshot, now));
                        ApplyLyricPresentation();
                        _skipCapsuleLineEntrance = false;
                    }
                    UpdateTaskbarProgress();
                    UpdateProgressTimerState();
                    _ = RequestPlaybackAndSettleAsync(targetPlaying);
                    UpdateArtworkSpin();
                    UpdateVerticalPauseBadge();
                    UpdateAmbientGlowFlow();
                    UpdateArtworkAuroraPulse();
                    UpdateCapsuleAppearance(isHovered: InteractionSurface.IsMouseOver);
                    break;
                case PlayerClickAction.OpenFullPanel:
                    RequestOpenFullPanel();
                    break;
                case PlayerClickAction.OpenFullscreenLyrics:
                    RequestFullscreenLyrics();
                    break;
                case PlayerClickAction.Disabled:
                    // 不绑定：点击该区域什么都不做（命中仍然被吃掉，因为这一块本来就是媒体动作区）。
                    // Not bound: clicking that region does nothing, while the hit stays consumed because the region is a media action area.
                    break;
                case PlayerClickAction.ActivateSource:
                    ActivateSourceRequested?.Invoke(this, EventArgs.Empty);
                    break;
            }
        }

        private async Task RequestPlaybackAndSettleAsync(bool target)
        {
            var version = ++_playbackRequest;
            var source = _snapshot.SourceId;
            var send = RequestPlaybackAsync;
            bool accepted = false;
            try
            {
                accepted = send is not null && await send(source, target);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[TaskBarMediaControl] Playback request failed: {ex.Message}");
            }
            if (version != _playbackRequest || send != RequestPlaybackAsync || source != _snapshot.SourceId) return;
            // A host may still have the confirmed native snapshot queued on its dispatcher.
            if (accepted && (!NativeMediaTransport.IsAppleMusic(source) || _snapshot.IsPlaying != target)) return;
            _transportPlayback.Clear();
            UpdateSongInfo(_snapshot);
        }

        /// <summary>请求宿主打开完整层；细杠、快捷键入口与点击绑定都走这一条路径。 / Requests the host to open the full layer; the thin bar, the click bindings, and any other entry all go through this one path.</summary>
        public void RequestOpenFullPanel() => OpenFullPanelRequested?.Invoke(this, EventArgs.Empty);

        internal void RequestFullscreenLyrics() => OpenFullscreenLyricsRequested?.Invoke(this, EventArgs.Empty);

        private bool IsPointerOverDedicatedAudioWheelControl() =>
            TaskbarDeviceButton.IsMouseOver || TaskbarVolumeButton.IsMouseOver ||
            TaskbarOutputDeviceSurface.IsMouseOver || TaskbarVolumeSurface.IsMouseOver;

        private Rect _volumeWheelArea = Rect.Empty;

        private static PlayerSurfaceWheelEventArgs CaptureWheel(int delta) =>
            new(delta, IsShiftKeyDown(), Mouse.LeftButton == MouseButtonState.Pressed, Mouse.RightButton == MouseButtonState.Pressed);

        private void DispatchDedicatedVolume(FrameworkElement surface, MouseWheelEventArgs e)
        {
            _volumeSurface = surface;
            _volumeWheelArea = surface.TransformToAncestor(this).TransformBounds(new Rect(surface.RenderSize));
            VolumeWheelRequested?.Invoke(this, CaptureWheel(e.Delta));
            e.Handled = true;
        }

        private bool _cornerHovered;

        internal void CornerPointer(MouseEventArgs e, bool over)
        {
            _cornerHovered = over;
            if (over)
            {
                InteractionSurface_MouseEnter(this, e);
                if (!IsUpdateOverlayActive) SongInfoStackPanel_MouseEnter(this, e);
            }
            else if (!IsMouseOver)
            {
                InteractionSurface_MouseLeave(this, e);
            }
            else if (!SongInfoStackPanel.IsMouseOver && !HoverRevealHost.IsMouseOver)
            {
                SongInfoStackPanel_MouseLeave(this, e);
            }
        }

        internal bool DispatchCornerWheel(int delta)
        {
            if (IsUpdateOverlayActive) return false;
            if (_isConnected) return TryDispatchTaskbarSurfaceWheel(delta, IsShiftKeyDown(), corner: true);
            if (_quickLaunchEntries.Count == 0) return false;
            QuickLaunchWheelRequested?.Invoke(this, CaptureWheel(delta));
            return true;
        }

        /// <summary>
        /// 处理被鼠标驱动或触控板折算成横向滚动消息（WM_MOUSEHWHEEL）的 Shift+滚轮手势。
        /// Handles Shift+Wheel gestures translated into WM_MOUSEHWHEEL by mouse drivers or precision touchpads.
        /// </summary>
        internal bool TryHandleShiftHorizontalWheel(int horizontalDelta)
        {
            if (horizontalDelta == 0 || !_isConnected || _currentMode != WindowMode.Taskbar || IsPointerOverDedicatedAudioWheelControl())
                return false;

            var normalizedDelta = GlobalWheelGesturePolicy.NormalizeShiftHorizontalWheelDelta(horizontalDelta);
            return TryDispatchTaskbarSurfaceWheel(normalizedDelta, shiftDown: true);
        }

        private bool TryDispatchTaskbarSurfaceWheel(int delta, bool shiftDown, bool corner = false)
        {
            if (delta == 0 || IsHoldingTrackGap)
                return false;

            var leftDown = Mouse.LeftButton == MouseButtonState.Pressed;
            var rightDown = Mouse.RightButton == MouseButtonState.Pressed;
            var interaction = SettingsManager.Current.Interaction.Normalize();
            var isChordHeld = GlobalWheelGesturePolicy.IsChordHeld(interaction, shiftDown, leftDown, rightDown);
            var resolvedAction = GlobalWheelGesturePolicy.Resolve(interaction, shiftDown, leftDown, rightDown);

            // 当解析动作是当前应用音量，或用户显式按住了组合键（例如 Shift+滚轮）时，整颗胶囊表面直接承接手势
            // （设备与音量按钮已在上方放行，避免误伤专属音频滚轮）。
            // When the resolved action is current application volume, or the user explicitly holds the chord modifier
            // (e.g. Shift+Wheel), the entire connected capsule surface accepts the gesture (device and volume controls already exited above).
            bool allowWholeCapsule = corner || resolvedAction == WheelAction.CurrentApplicationVolume || isChordHeld;
            if (!allowWholeCapsule && ResolveGlobalWheelSurface() is null)
                return false;

            if (resolvedAction == WheelAction.Disabled)
                return false;

            WheelRequested?.Invoke(this, new PlayerSurfaceWheelEventArgs(delta, shiftDown, leftDown, rightDown));
            return true;
        }

        private void InteractionSurface_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            // Preview events tunnel through this parent before the button handlers.
            // Leave both audio buttons in control so their wheel input never becomes a media gesture.
            // 静置层的同名小组件也要放行：它们与悬停层按钮是同一件事的两个入口，滚轮语义必须一致。
            // The rest-layer widgets of the same name are released for the same reason: they are one of two entries for the same thing as
            // the hover-layer buttons, so the wheel semantics have to match.
            if (IsPointerOverDedicatedAudioWheelControl())
                return;
            // The water layer temporarily disables hit testing on the content.
            // Continue a dedicated wheel gesture only inside its original button.
            if (IsVolumeWaterActive && !IsUpdateOverlayActive && _volumeWheelArea.Contains(e.GetPosition(this)))
            {
                VolumeWheelRequested?.Invoke(this, CaptureWheel(e.Delta));
                e.Handled = true;
                return;
            }

            if (!_isConnected)
            {
                if (_currentMode == WindowMode.Taskbar && SongImageBorder.IsMouseOver && _quickLaunchEntries.Count > 0)
                {
                    QuickLaunchWheelRequested?.Invoke(this, CaptureWheel(e.Delta));
                    e.Handled = true;
                }
                return;
            }

            if (TryDispatchTaskbarSurfaceWheel(e.Delta, IsShiftKeyDown(),
                    corner: _currentMode == WindowMode.DynamicIsland || InCornerTarget(e.GetPosition(this))))
                e.Handled = true;
        }

        private DependencyObject? _pressedSurface;

        private DependencyObject? SurfaceOf(DependencyObject? source)
        {
            while (source is not null && source != this)
            {
                if (source is ButtonBase || source == TaskbarRestProgressHitRail ||
                    source == TaskbarTransportButtons || source == TaskbarMediaControlsHoverSurface ||
                    source == TaskbarRestProgress || source == TaskbarHoverProgress ||
                    source == TaskbarFavoriteHoverSurface || source == TaskbarOutputDeviceHoverSurface ||
                    source == TaskbarVolumeHoverSurface || source == TaskbarPerformanceHoverSurface)
                    return null;
                if (source == MainBorder || source == TaskbarSpectrumHoverSurface || source == SongImageBorder || source == SongInfoSurface ||
                    source == SongTitleContainer || source == SongLyricsContainer || source == SongLyricsSecondaryContainer ||
                    source == TaskbarOutputDeviceSurface || source == TaskbarVolumeSurface) return source;
                source = AFMediaBar.Classes.Utils.WindowHelper.GetInputParent(source);
            }
            return null;
        }

        private bool OwnsSurfaceRelease(object sender, MouseButtonEventArgs e)
        {
            var pressed = _pressedSurface;
            _pressedSurface = null;
            return ReferenceEquals(pressed, sender) && ReferenceEquals(sender, SurfaceOf(e.OriginalSource as DependencyObject)) &&
                !MovedBeyondClick(_surfacePressPoint, e.GetPosition(this));
        }

        private ButtonBase? _uncapturedTransport;

        // On a non-activating surface, WPF can deliver both events but fail to capture on down.
        // A successful capture commits the entire press to ButtonBase, even if it is later cancelled.
        private void WireTransportClickFallback()
        {
            foreach (var button in new[] { TaskbarRestPreviousButton, TaskbarRestPlayPauseButton,
                         TaskbarRestNextButton, TaskbarPreviousButton, TaskbarPlayPauseButton, TaskbarNextButton,
                         TaskbarFavoriteButton, TaskbarDeviceButton, TaskbarVolumeButton, TaskbarFullPanelHandle,
                         TaskbarDirectFullPanelHandle })
            {
                void Cancel()
                {
                    if (_uncapturedTransport == button)
                        _uncapturedTransport = null;
                }

                button.PreviewMouseLeftButtonDown += (_, _) =>
                    _uncapturedTransport = _currentMode == WindowMode.Taskbar && _snapshot.IsConnected &&
                        button.IsEnabled && button.ClickMode == ClickMode.Release && Mouse.Captured is null ? button : null;
                button.GotMouseCapture += (_, _) => Cancel();
                button.MouseLeave += (_, _) => Cancel();
                button.IsEnabledChanged += (_, _) => Cancel();
                button.IsVisibleChanged += (_, _) => Cancel();
                button.Click += (_, _) => Cancel();
                button.PreviewMouseLeftButtonUp += (_, e) =>
                {
                    if (!TryConsumeUncapturedTransport(button, button.IsMouseOver))
                        return;
                    e.Handled = true;
                    button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                };
            }
        }

        internal bool TryConsumeUncapturedTransport(ButtonBase button, bool over)
        {
            var pressed = _uncapturedTransport;
            _uncapturedTransport = null;
            return pressed == button && over && button.IsEnabled && !button.IsPressed && Mouse.Captured is null &&
                _currentMode == WindowMode.Taskbar && _snapshot.IsConnected && !ShouldSuppressSurfaceClick();
        }

        private void TaskbarPreviousButton_Click(object sender, RoutedEventArgs e)
        {
            if (!ShouldSuppressSurfaceClick()) SkipPreviousRequested?.Invoke(this, EventArgs.Empty);
        }

        private void TaskbarPlayPauseButton_Click(object sender, RoutedEventArgs e)
        {
            if (!ShouldSuppressSurfaceClick()) ExecutePlayerClickAction(PlayerClickAction.TogglePlayPause);
        }

        private void TaskbarNextButton_Click(object sender, RoutedEventArgs e)
        {
            if (!ShouldSuppressSurfaceClick()) SkipNextRequested?.Invoke(this, EventArgs.Empty);
        }

        private void TaskbarDeviceButton_Click(object sender, RoutedEventArgs e)
        {
            if (!ShouldSuppressSurfaceClick()) OutputDeviceMenuRequested?.Invoke(this, EventArgs.Empty);
        }

        private void TaskbarVolumeButton_Click(object sender, RoutedEventArgs e)
        {
            if (!ShouldSuppressSurfaceClick()) VolumeMenuRequested?.Invoke(this, EventArgs.Empty);
        }

        private void TaskbarDeviceButton_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            _outputDeviceSurface = TaskbarDeviceButton;
            OutputDeviceWheelRequested?.Invoke(this, CaptureWheel(e.Delta));
            e.Handled = true;
        }

        private void TaskbarDeviceButton_MouseEnter(object sender, MouseEventArgs e)
        {
            _outputDeviceSurface = TaskbarDeviceButton;
            OutputDeviceInfoRequested?.Invoke(this, EventArgs.Empty);
        }

        private void TaskbarVolumeButton_MouseEnter(object sender, MouseEventArgs e)
        {
            _volumeSurface = TaskbarVolumeButton;
            VolumeInfoRequested?.Invoke(this, EventArgs.Empty);
        }

        private void TaskbarVolumeButton_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            DispatchDedicatedVolume(TaskbarVolumeButton, e);
        }

        /// <summary>
        /// 静置层设备钮被点击：与悬停层的同名按钮走同一条请求，因此菜单只有一处实现；锚点换成这个小组件自己。
        /// The rest-layer device button was clicked: it raises the same request as the hover layer's button of the same name, so the menu has
        /// exactly one implementation, and the anchor becomes this widget itself.
        /// </summary>
        private void TaskbarOutputDeviceSurface_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!OwnsSurfaceRelease(sender, e)) return;
            if (e.ChangedButton != MouseButton.Left || ShouldSuppressSurfaceClick())
            {
                return;
            }

            _outputDeviceSurface = TaskbarOutputDeviceSurface;
            OutputDeviceMenuRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }

        /// <summary>静置层音量钮被点击：与悬停层的同名按钮走同一条请求，锚点换成这个小组件自己。/ The rest-layer volume button was clicked; it raises the same request as the hover layer's button of the same name, with this widget as the anchor.</summary>
        private void TaskbarVolumeSurface_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!OwnsSurfaceRelease(sender, e)) return;
            if (e.ChangedButton != MouseButton.Left || ShouldSuppressSurfaceClick())
            {
                return;
            }

            _volumeSurface = TaskbarVolumeSurface;
            VolumeMenuRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }

        private void TaskbarOutputDeviceSurface_MouseEnter(object sender, MouseEventArgs e)
        {
            _outputDeviceSurface = TaskbarOutputDeviceSurface;
            OutputDeviceInfoRequested?.Invoke(this, EventArgs.Empty);
        }

        private void TaskbarVolumeSurface_MouseEnter(object sender, MouseEventArgs e)
        {
            _volumeSurface = TaskbarVolumeSurface;
            VolumeInfoRequested?.Invoke(this, EventArgs.Empty);
        }

        private void TaskbarOutputDeviceSurface_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            _outputDeviceSurface = TaskbarOutputDeviceSurface;
            OutputDeviceWheelRequested?.Invoke(this, CaptureWheel(e.Delta));
            e.Handled = true;
        }

        private void TaskbarVolumeSurface_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            DispatchDedicatedVolume(TaskbarVolumeSurface, e);
        }

        private void TaskbarFullPanelHandle_Click(object sender, RoutedEventArgs e)
        {
            if (!ShouldSuppressSurfaceClick() && SettingsManager.Current.TaskbarExperience.FullLayerEnabled)
                RequestOpenFullPanel();
        }

        private static readonly SolidColorBrush DarkScrubThumbStroke = CreateFrozenSolidBrush(Color.FromArgb(0x48, 0x00, 0x00, 0x00));
        private static readonly SolidColorBrush LightScrubThumbFill = CreateFrozenSolidBrush(Color.FromRgb(0x1C, 0x20, 0x29));
        private static readonly SolidColorBrush LightScrubThumbStroke = CreateFrozenSolidBrush(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF));

        /// <summary>
        /// 按硬件性能档位与交互态解析任务栏进度计时器间隔：拖拽进度条或播控确认窗口内保持 50 ms，
        /// 其余稳态按档位拉长（高/均衡 50 ms、省电 100 ms、极简 200 ms），消除 30Hz 档下 20 Hz 空转唤醒。
        /// Resolves the taskbar progress timer interval for the active hardware tier and interaction state.
        /// </summary>
        internal static TimeSpan ResolveProgressTimerInterval(
            HardwarePerformanceTier tier,
            bool isScrubbing,
            bool transportConfirmPending)
        {
            if (isScrubbing || transportConfirmPending)
                return TimeSpan.FromMilliseconds(50);

            return tier switch
            {
                HardwarePerformanceTier.Minimal => TimeSpan.FromMilliseconds(200),
                HardwarePerformanceTier.Efficiency => TimeSpan.FromMilliseconds(100),
                _ => TimeSpan.FromMilliseconds(50)
            };
        }

        /// <summary>
        /// 判断进度条数值增量是否达到可见物理像素阈值，跳过不可见亚像素写入以避免每帧触发整条进度条重排与分层窗口重栅格化。
        /// Determines whether a progress-bar value delta crosses the visible physical-pixel threshold so sub-pixel noise does not trigger layout and layered-window rasterization.
        /// </summary>
        internal static bool ShouldUpdateProgressBarValue(
            double currentValue,
            double nextValue,
            double maximum,
            double actualWidthDip,
            double dpiScale,
            HardwarePerformanceTier tier,
            bool force = false)
        {
            if (force)
                return true;

            if (!double.IsFinite(nextValue) || !double.IsFinite(maximum) || maximum <= 0)
                return Math.Abs(currentValue - nextValue) > 0.001;

            if (nextValue <= 0.001)
                return currentValue > 0.001;

            if (nextValue >= maximum - 0.001)
                return currentValue < maximum - 0.001;

            if (!double.IsFinite(actualWidthDip) || actualWidthDip <= 0)
                return Math.Abs(nextValue - currentValue) >= 0.05;

            double safeDpi = double.IsFinite(dpiScale) && dpiScale > 0 ? dpiScale : 1.0;
            double pixelDelta = Math.Abs(nextValue - currentValue) / maximum * actualWidthDip * safeDpi;
            double thresholdPixels = tier == HardwarePerformanceTier.Minimal ? 1.0 : 0.5;
            return pixelDelta >= thresholdPixels;
        }

        /// <summary>
        /// 性能档位切换时立即同步控件内部所有连续计时器与动效订阅，避免低配档仍残留高配帧率计时器。
        /// Synchronizes internal timers and continuous motion subscriptions immediately after a hardware performance tier change.
        /// </summary>
        internal void ApplyPerformanceTierSettings()
        {
            UpdateProgressTimerState();
            ApplySpectrumPerformanceTier();
            SyncUpdateOverlaySuspension();
            SyncCapsuleContinuousRenderSubscription();
            ReapplyLyricMarquee();
            UpdateArtworkSpin();
            UpdateAmbientGlowFlow();
            UpdateArtworkAuroraPulse();
        }

        private void RefreshTaskbarTimeline()
        {
            if (_isProgressScrubbing && ((_progressCapture?.IsMouseCaptured != true) ||
                (NativeMethods.GetAsyncKeyState(0x1B) & 0x8000) != 0))
            {
                CancelProgressScrub(immediate: true);
                SuppressNextSurfaceClick();
            }
            if (_transportPlayback.HasExpired(DateTimeOffset.UtcNow))
                UpdateSongInfo(_snapshot);
            else
                UpdateTaskbarProgress(projectSeek: true);
        }

        private void UpdateProgressTimerState()
        {
            var desiredInterval = ResolveProgressTimerInterval(
                HardwarePerformanceTierPolicy.CurrentTier,
                _isProgressScrubbing,
                _transportPlayback.IsActive);
            if (_gameOnOtherMonitor && desiredInterval.TotalMilliseconds < 100 && !_transportPlayback.IsActive)
                desiredInterval = TimeSpan.FromMilliseconds(100);
            if (_progressTimer.Interval != desiredInterval)
                _progressTimer.Interval = desiredInterval;

            // A pending pause still needs its confirmation timeout. A confirmed pause,
            // fullscreen game covering the taskbar, or disconnect is repainted directly on exit/snapshot.
            _progressTimer.IsEnabled = IsLoaded && IsVisible && !_isHostVisibilitySuspended &&
                _backgroundPruneLevel == MemoryPruneLevel.None && _isConnected &&
                (_isProgressScrubbing || _transportPlayback.IsActive || (!_isFullscreenGameFocused && _capsuleSeek.IsPending) ||
                 (_gameOnOtherMonitor && BelievedPlaying && _snapshot.Lyrics != null && SettingsManager.Current.LyricsEnabled) ||
                 (!_isFullscreenGameFocused && BelievedPlaying && (_snapshot.Duration > 0 || _snapshot.Lyrics is not null)));
        }

        /// <summary>
        /// 按当前快照刷新静置层与悬停层进度条：静置层流光液态进度条平滑填充，端点光斑随进度推进。
        /// 折叠或隐藏态的进度条跳过属性写入，可见进度条按物理像素阈值节流，消除亚像素重排与整窗重绘风暴。
        /// Refreshes the rest and hover progress bars from the current snapshot, skipping collapsed bars and sub-pixel writes.
        /// </summary>
        private void UpdateTaskbarProgress(bool advanceLyrics = true, bool forceVisualSync = false, bool projectSeek = false)
        {
            var now = DateTimeOffset.UtcNow;
            var effective = EffectiveSnapshot;
            var position = TaskbarExperiencePolicy.GetLyricPosition(effective, now);
            var hasDuration = _snapshot.Duration > 0;
            // 歌词仍按实时时钟推进；进度条保留落点直到真实回读或请求终止。
            // Keep the thumb at the chosen time while the player catches up, even on pause.
            bool waiting = _capsuleSeek.IsPending;
            var confirmation = waiting ? _capsuleSeek.Read(effective, now) : default;
            if (waiting && confirmation.IsHolding && projectSeek)
                _progressScrubPreviewSeconds = confirmation.Position;
            if (waiting && !confirmation.IsHolding)
            {
                if (confirmation.Outcome == PanelSeekOutcome.TimedOut)
                    ShowSeekFeedback(PanelSeekConfirmation.UnconfirmedFeedback(_snapshot));
                waiting = false;
                forceVisualSync = true;
                UpdateProgressTimerState();
            }
            var displayedPosition = _isProgressScrubbing || waiting ? _progressScrubPreviewSeconds : position;

            if (_currentMode == WindowMode.Taskbar)
            {
                var experience = SettingsManager.Current.TaskbarExperience;
                var restVisibility = !_compactGame && hasDuration && experience.RestProgressVisible && SongInfoStackPanel.Visibility == Visibility.Visible
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                if (TaskbarRestProgress.Visibility != restVisibility)
                    TaskbarRestProgress.Visibility = restVisibility;

                var hoverVisibility = !_isVertical && hasDuration && experience.HoverControls.ProgressVisible
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                if (TaskbarHoverProgress.Visibility != hoverVisibility)
                    TaskbarHoverProgress.Visibility = hoverVisibility;

                UpdateProgressSeekSurfaceState();
            }

            double maximum = Math.Max(1, _snapshot.Duration);
            double clampedValue = Math.Clamp(displayedPosition, 0, maximum);
            var tier = HardwarePerformanceTierPolicy.CurrentTier;
            double dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            bool forceWrite = forceVisualSync || _isProgressScrubbing;

            if (TaskbarRestProgress.Visibility == Visibility.Visible)
            {
                bool restMaxChanged = Math.Abs(TaskbarRestProgress.Maximum - maximum) > 0.001;
                if (restMaxChanged)
                    TaskbarRestProgress.Maximum = maximum;
                if (restMaxChanged || ShouldUpdateProgressBarValue(
                        TaskbarRestProgress.Value,
                        clampedValue,
                        maximum,
                        TaskbarRestProgress.ActualWidth,
                        dpiScale,
                        tier,
                        forceWrite))
                {
                    TaskbarRestProgress.Value = clampedValue;
                }
            }

            if (_isTaskbarHoverVisible && TaskbarHoverProgress.Visibility == Visibility.Visible)
            {
                bool hoverMaxChanged = Math.Abs(TaskbarHoverProgress.Maximum - maximum) > 0.001;
                if (hoverMaxChanged)
                    TaskbarHoverProgress.Maximum = maximum;
                if (hoverMaxChanged || ShouldUpdateProgressBarValue(
                        TaskbarHoverProgress.Value,
                        clampedValue,
                        maximum,
                        TaskbarHoverProgress.ActualWidth,
                        dpiScale,
                        tier,
                        forceWrite))
                {
                    TaskbarHoverProgress.Value = clampedValue;
                }
            }

            if (advanceLyrics && _pendingSpotifySnapshot is null && _isConnected && _snapshot.Lyrics is not null && BelievedPlaying)
            {
                UpdateLyricProgress(position);
                FollowVisibleLyricsFromProgress();
            }
        }

        private bool CanSeekRestProgress =>
            !IsVolumeWaterActive && !IsUpdateOverlayActive && !IsAdvancePruned &&
            _currentMode == WindowMode.Taskbar &&
            !_isVertical &&
            _isConnected &&
            !_isTaskbarHoverVisible &&
            _snapshot.Duration > 0 &&
            _snapshot.CanSeek &&
            SettingsManager.Current.TaskbarExperience.RestProgressVisible &&
            SettingsManager.Current.TaskbarExperience.CapsuleProgressSeekEnabled &&
            SongInfoStackPanel.Visibility == Visibility.Visible &&
            TaskbarRestProgress.Visibility == Visibility.Visible;

        private void UpdateProgressSeekSurfaceState()
        {
            bool seekable = CanSeekRestProgress;
            // A visible read-only line must not fall through to a click or drag on the text underneath.
            bool readOnlyLine = !seekable && !_isTaskbarHoverVisible && !IsVolumeWaterActive && !IsUpdateOverlayActive &&
                TaskbarRestProgress.Visibility == Visibility.Visible;
            if (TaskbarRestProgress.IsHitTestVisible != readOnlyLine)
                TaskbarRestProgress.IsHitTestVisible = readOnlyLine;
            if (!seekable)
            {
                CancelProgressScrub(immediate: true);
                if (TaskbarRestProgressHitRail.Visibility != Visibility.Collapsed)
                    TaskbarRestProgressHitRail.Visibility = Visibility.Collapsed;
                if (TaskbarRestProgressHitRail.IsHitTestVisible)
                    TaskbarRestProgressHitRail.IsHitTestVisible = false;
                return;
            }

            if (TaskbarRestProgressHitRail.Visibility != Visibility.Visible)
                TaskbarRestProgressHitRail.Visibility = Visibility.Visible;
            if (!TaskbarRestProgressHitRail.IsHitTestVisible)
                TaskbarRestProgressHitRail.IsHitTestVisible = true;
        }

        private void UpdateProgressScrubVisualPolarity()
        {
            if (TaskbarRestProgressScrubThumb is null || TaskbarRestProgressScrubGlowInner is null || TaskbarRestProgressScrubGlowOuter is null)
                return;

            if (_isDarkAppearance)
            {
                TaskbarRestProgressScrubThumb.Fill = Brushes.White;
                TaskbarRestProgressScrubThumb.Stroke = DarkScrubThumbStroke;
                TaskbarRestProgressScrubGlowInner.Color = Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF);
                TaskbarRestProgressScrubGlowOuter.Color = Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF);
            }
            else
            {
                TaskbarRestProgressScrubThumb.Fill = LightScrubThumbFill;
                TaskbarRestProgressScrubThumb.Stroke = LightScrubThumbStroke;
                TaskbarRestProgressScrubGlowInner.Color = Color.FromArgb(0x72, 0x1C, 0x20, 0x29);
                TaskbarRestProgressScrubGlowOuter.Color = Color.FromArgb(0x00, 0x1C, 0x20, 0x29);
            }
        }

        private void AnimateProgressRailHoverState(bool active, bool scrubbing, bool immediate = false)
        {
            bool animate = !immediate && CurrentMotion.UseTransitions && !IsAdvancePruned && !_isHostVisibilitySuspended;
            var duration = TimeSpan.FromMilliseconds(active ? 140 : 170);
            double targetScaleY = active ? 2.0 : 1.0; // 1.5px -> 3.0px
            double targetThumbOpacity = scrubbing ? 1.0 : (active ? 0.92 : 0.0);
            double targetGlowOpacity = scrubbing ? 0.90 : (active ? 0.55 : 0.0);

            GlassControlMotion.Animate(TaskbarRestProgressScale, ScaleTransform.ScaleYProperty, targetScaleY, duration, animate);
            GlassControlMotion.Animate(TaskbarRestProgressScrubThumb, OpacityProperty, targetThumbOpacity, duration, animate);
            GlassControlMotion.Animate(TaskbarRestProgressScrubGlow, OpacityProperty, targetGlowOpacity, duration, animate);

            if (_currentMode == WindowMode.Taskbar && _isConnected)
                UpdateCapsuleAppearance(InteractionSurface.IsMouseOver, immediate);
        }

        /// <summary>
        /// 计算圆角胶囊在距底边 <paramref name="edgeOffset"/> 处的圆弧弦内缩最小值，防止隐藏封面时进度条戳出左/右圆角。
        /// Computes the minimum horizontal chord inset for a rounded capsule corner at <paramref name="edgeOffset"/> from the edge so the progress rail never pokes past the rounded caps.
        /// </summary>
        internal static double ResolveCapsuleChordInset(double cornerRadius, double edgeOffset)
        {
            if (!double.IsFinite(cornerRadius) || cornerRadius <= 0)
                return 0.0;

            double clampedOffset = double.IsFinite(edgeOffset)
                ? Math.Clamp(edgeOffset, 0.0, cornerRadius)
                : 0.0;
            double dy = cornerRadius - clampedOffset;
            return Math.Max(0.0, cornerRadius - Math.Sqrt(Math.Max(0.0, cornerRadius * cornerRadius - dy * dy)));
        }

        /// <summary>
        /// 按进度条与命中带实际底部边距计算滑块圆点在命中带坐标系中的垂直中心 Y。
        /// Computes the vertical center Y of the progress rail inside the scrub hit-rail coordinate space from actual bottom margins.
        /// </summary>
        internal static double ResolveProgressScrubCenterY(
            double hitRailHeight,
            double progressBottom,
            double hitRailBottom,
            double railHeight)
        {
            if (!double.IsFinite(hitRailHeight) || hitRailHeight <= 0)
                return 0.0;

            double safeProgressBottom = double.IsFinite(progressBottom) ? progressBottom : 0.0;
            double safeHitRailBottom = double.IsFinite(hitRailBottom) ? hitRailBottom : 0.0;
            double safeRailHeight = double.IsFinite(railHeight) && railHeight > 0 ? railHeight : 1.5;
            return Math.Clamp(hitRailHeight - (safeProgressBottom - safeHitRailBottom + safeRailHeight / 2.0), 0.0, hitRailHeight);
        }

        private void PositionProgressScrubVisuals(double pointerX, double targetSeconds)
        {
            double railWidth = Math.Max(1.0, TaskbarRestProgressHitRail.ActualWidth);
            double clampedX = Math.Clamp(pointerX, 0.0, railWidth);
            double hitRailHeight = TaskbarRestProgressHitRail.ActualHeight > 0
                ? TaskbarRestProgressHitRail.ActualHeight
                : (double.IsFinite(TaskbarRestProgressHitRail.Height) && TaskbarRestProgressHitRail.Height > 0 ? TaskbarRestProgressHitRail.Height : 8.0);
            double railHeight = TaskbarRestProgress.ActualHeight > 0
                ? TaskbarRestProgress.ActualHeight
                : (double.IsFinite(TaskbarRestProgress.Height) && TaskbarRestProgress.Height > 0 ? TaskbarRestProgress.Height : 1.5);
            double centerY = ResolveProgressScrubCenterY(
                hitRailHeight,
                TaskbarRestProgress.Margin.Bottom,
                TaskbarRestProgressHitRail.Margin.Bottom,
                railHeight);

            Canvas.SetLeft(TaskbarRestProgressScrubThumb, clampedX - TaskbarRestProgressScrubThumb.Width / 2.0);
            Canvas.SetTop(TaskbarRestProgressScrubThumb, centerY - TaskbarRestProgressScrubThumb.Height / 2.0);
            Canvas.SetLeft(TaskbarRestProgressScrubGlow, clampedX - TaskbarRestProgressScrubGlow.Width / 2.0);
            Canvas.SetTop(TaskbarRestProgressScrubGlow, centerY - TaskbarRestProgressScrubGlow.Height / 2.0);

            var tipText = FormatProgressSeekTooltip(targetSeconds, _snapshot.Duration);
            if (!string.Equals(_progressSeekTooltip.Content as string, tipText, StringComparison.Ordinal))
                _progressSeekTooltip.Content = tipText;

            _feedbackDismiss.Stop();
            _progressSeekTooltip.PlacementTarget = TaskbarRestProgressHitRail;
            _progressSeekTooltip.HorizontalOffset = Math.Clamp(clampedX - 36.0, -8.0, Math.Max(0.0, railWidth - 56.0));
            _progressSeekTooltip.VerticalOffset = _taskbarEdge == TaskbarEdge.Top ? 12.0 : -28.0;
            if (!_progressSeekTooltip.IsOpen)
                _progressSeekTooltip.IsOpen = true;
        }

        internal void AttachProgressInput(UIElement surface)
        {
            surface.MouseEnter += TaskbarRestProgressHitRail_MouseEnter;
            surface.MouseLeave += TaskbarRestProgressHitRail_MouseLeave;
            surface.PreviewMouseLeftButtonDown += TaskbarRestProgressHitRail_PreviewMouseLeftButtonDown;
            surface.PreviewMouseMove += TaskbarRestProgressHitRail_PreviewMouseMove;
            surface.PreviewMouseLeftButtonUp += TaskbarRestProgressHitRail_PreviewMouseLeftButtonUp;
            surface.LostMouseCapture += TaskbarRestProgressHitRail_LostMouseCapture;
            surface.PreviewMouseRightButtonDown += (_, e) =>
            {
                if (!_isProgressScrubbing) return;
                e.Handled = true;
                CancelProgressScrub(immediate: true);
                SuppressNextSurfaceClick();
                UpdateTaskbarProgress();
            };
        }

        private void ReleaseProgressCapture()
        {
            var surface = _progressCapture;
            _progressCapture = null;
            if (surface?.IsMouseCaptured == true)
                surface.ReleaseMouseCapture();
        }

        internal void CancelProgressScrub(bool immediate = false)
        {
            bool wasScrubbing = _isProgressScrubbing;
            bool wasActive = _isProgressScrubbing || _isProgressRailHovered;
            _isProgressScrubbing = false;
            _isProgressRailHovered = false;
            if (wasScrubbing)
                UpdateProgressTimerState();
            ReleaseProgressCapture();
            if (_progressSeekTooltip is not null)
                _progressSeekTooltip.IsOpen = false;
            if (wasActive && TaskbarRestProgressScale is not null)
                AnimateProgressRailHoverState(active: false, scrubbing: false, immediate: immediate);
        }

        private void TaskbarRestProgressHitRail_MouseEnter(object sender, MouseEventArgs e)
        {
            if (!CanSeekRestProgress)
                return;

            _isProgressRailHovered = true;
            _hoverOpenTimer.Stop();
            CloseWheelTooltips();
            var pointer = e.GetPosition(TaskbarRestProgressHitRail);
            var targetSeconds = ComputeProgressSeekSeconds(pointer.X, TaskbarRestProgressHitRail.ActualWidth, _snapshot.Duration);
            PositionProgressScrubVisuals(pointer.X, targetSeconds);
            AnimateProgressRailHoverState(active: true, scrubbing: _isProgressScrubbing);
        }

        private void TaskbarRestProgressHitRail_MouseLeave(object sender, MouseEventArgs e)
        {
            _isProgressRailHovered = false;
            if (_isProgressScrubbing)
            {
                // A non-activating host may be denied capture. A click inside
                // the rail still works, but leaving it must cancel that press.
                if (_progressCapture?.IsMouseCaptured != true)
                {
                    CancelProgressScrub(immediate: true);
                    UpdateTaskbarProgress();
                }
                return;
            }

            _progressSeekTooltip.IsOpen = false;
            AnimateProgressRailHoverState(active: false, scrubbing: false);
        }

        private void TaskbarRestProgressHitRail_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || !CanSeekRestProgress)
                return;

            if (sender is not UIElement surface) return;
            if (!surface.CaptureMouse() || !surface.IsMouseCaptured)
            {
                CancelProgressScrub(immediate: true);
                e.Handled = true;
                return;
            }
            _progressCapture = surface;
            _capsuleSeek.Cancel();
            _isProgressScrubbing = true;
            _isProgressRailHovered = true;
            UpdateProgressTimerState();
            _hoverOpenTimer.Stop();
            CloseWheelTooltips();
            ProgressSeekPrewarmRequested?.Invoke(this, EventArgs.Empty);

            var pointer = e.GetPosition(TaskbarRestProgressHitRail);
            _progressScrubPreviewSeconds = ComputeProgressSeekSeconds(pointer.X, TaskbarRestProgressHitRail.ActualWidth, _snapshot.Duration);
            TaskbarRestProgress.Maximum = Math.Max(1, _snapshot.Duration);
            TaskbarRestProgress.Value = _progressScrubPreviewSeconds;
            PositionProgressScrubVisuals(pointer.X, _progressScrubPreviewSeconds);
            AnimateProgressRailHoverState(active: true, scrubbing: true);
            e.Handled = true;
        }

        private void TaskbarRestProgressHitRail_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_isProgressScrubbing && (e.LeftButton != MouseButtonState.Pressed || _progressCapture?.IsMouseCaptured != true))
            {
                CancelProgressScrub(immediate: true);
                UpdateTaskbarProgress();
                return;
            }
            if (!CanSeekRestProgress)
            {
                CancelProgressScrub(immediate: true);
                return;
            }

            var pointer = e.GetPosition(TaskbarRestProgressHitRail);
            var targetSeconds = ComputeProgressSeekSeconds(pointer.X, TaskbarRestProgressHitRail.ActualWidth, _snapshot.Duration);
            PositionProgressScrubVisuals(pointer.X, targetSeconds);
            if (_isProgressScrubbing)
            {
                _progressScrubPreviewSeconds = targetSeconds;
                TaskbarRestProgress.Maximum = Math.Max(1, _snapshot.Duration);
                TaskbarRestProgress.Value = targetSeconds;
                e.Handled = true;
            }
        }

        private void TaskbarRestProgressHitRail_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || !_isProgressScrubbing)
                return;

            var pointer = e.GetPosition(TaskbarRestProgressHitRail);
            var targetSeconds = ComputeProgressSeekSeconds(pointer.X, TaskbarRestProgressHitRail.ActualWidth, _snapshot.Duration);
            _isProgressScrubbing = false;
            UpdateProgressTimerState();
            ReleaseProgressCapture();

            SuppressNextSurfaceClick();
            _progressScrubPreviewSeconds = targetSeconds;
            TaskbarRestProgress.Maximum = Math.Max(1, _snapshot.Duration);
            TaskbarRestProgress.Value = targetSeconds;
            ProgressSeekRequested?.Invoke(this, targetSeconds);

            if (sender is UIElement { IsMouseOver: true })
            {
                _isProgressRailHovered = true;
                PositionProgressScrubVisuals(pointer.X, targetSeconds);
                AnimateProgressRailHoverState(active: true, scrubbing: false);
            }
            else
            {
                _isProgressRailHovered = false;
                _progressSeekTooltip.IsOpen = false;
                AnimateProgressRailHoverState(active: false, scrubbing: false);
            }

            e.Handled = true;
        }

        private void TaskbarRestProgressHitRail_LostMouseCapture(object sender, MouseEventArgs e)
        {
            if (!_isProgressScrubbing)
                return;

            CancelProgressScrub(immediate: false);
            UpdateTaskbarProgress();
        }

        internal bool CanCommitProgressSeek(MediaSnapshot? current) =>
            current is { IsConnected: true, CanSeek: true } && _snapshot.CanSeek &&
            BuildProgressTrackKey(current) == BuildProgressTrackKey(_snapshot);

        internal long BeginProgressSeek(double targetSeconds, MediaSeekCoordinator.Request intent, DateTimeOffset requestedAt)
        {
            _progressScrubPreviewSeconds = targetSeconds;
            var request = _capsuleSeek.Begin(EffectiveSnapshot, targetSeconds, requestedAt, intent);
            UpdateProgressTimerState();
            return request;
        }

        private readonly DispatcherTimer _feedbackDismiss = new() { Interval = TimeSpan.FromSeconds(2) };

        private void EndSeekFeedback()
        {
            _feedbackDismiss.Stop();
            _progressSeekTooltip.IsOpen = false;
        }

        private void ShowSeekFeedback(string key)
        {
            if (IsAdvancePruned || !IsVisible || IsUpdateOverlayActive || IsVolumeWaterActive || _isFullscreenGameFocused) return;
            _feedbackDismiss.Stop();
            _progressSeekTooltip.Content = Translations.Get(key);
            if (_isProgressRailHovered && _progressSeekTooltip.IsOpen) return;
            _progressSeekTooltip.PlacementTarget = TaskbarRestProgressHitRail;
            _progressSeekTooltip.VerticalOffset = _taskbarEdge == TaskbarEdge.Top ||
                TaskbarRestProgressHitRail.PointToScreen(new Point()).Y < SystemParameters.VirtualScreenTop + 40 ? 12 : -28;
            _progressSeekTooltip.IsOpen = true;
            _feedbackDismiss.Start();
        }

        internal void CompleteProgressSeek(long request, SeekDispatchResult result, MediaSnapshot? verified = null)
        {
            if (result == SeekDispatchResult.Verified && verified is { IsConnected: true } &&
                PanelSeekConfirmation.SameTrack(_snapshot, verified) && _capsuleSeek.AcceptVerified(request, verified))
                UpdateSongInfo(verified);
            // A verified snapshot can still be waiting for its dispatcher callback.
            // Failed replies may retire only their own preview, never a more recent click.
            if (result is SeekDispatchResult.Failed or SeekDispatchResult.NetEaseWindowRequired or SeekDispatchResult.NetEasePromotionBlocked)
            {
                bool current = _capsuleSeek.Fail(request);
                // Reuse the pointer's existing time label. Never open a window or a new tooltip.
                if (current)
                {
                    var key = result switch
                    {
                        SeekDispatchResult.NetEasePromotionBlocked => "Taskbar.Progress.NetEasePromotion",
                        SeekDispatchResult.NetEaseWindowRequired => "Taskbar.Progress.NetEaseBackground",
                        _ when NetEaseTransport.IsSource(_snapshot.SourceId) => "Taskbar.Progress.NetEaseBackground",
                        _ => PanelSeekConfirmation.UnconfirmedFeedback(_snapshot)
                    };
                    ShowSeekFeedback(key);
                }
            }
            UpdateTaskbarProgress(advanceLyrics: false, forceVisualSync: true);
            UpdateProgressTimerState();
        }

        internal static (PlaybackIdentity Recording, double Duration) BuildProgressTrackKey(MediaSnapshot snapshot) =>
            (PlaybackIdentity.From(snapshot), Math.Round(snapshot.Duration, 2, MidpointRounding.AwayFromZero));

        /// <summary>按水平指针位置计算进度比例 [0, 1]。 / Computes clamped progress ratio [0, 1] from horizontal pointer X and rail width.</summary>
        internal static double ComputeProgressSeekRatio(double pointerX, double railWidth)
        {
            if (!double.IsFinite(pointerX) || !double.IsFinite(railWidth) || railWidth <= 0)
                return 0.0;

            return Math.Clamp(pointerX / railWidth, 0.0, 1.0);
        }

        /// <summary>按水平指针位置与总时长计算跳转目标秒数。 / Computes target seek position in seconds from horizontal pointer X, rail width, and total duration.</summary>
        internal static double ComputeProgressSeekSeconds(double pointerX, double railWidth, double durationSeconds)
        {
            if (!double.IsFinite(durationSeconds) || durationSeconds <= 0)
                return 0.0;

            return ComputeProgressSeekRatio(pointerX, railWidth) * durationSeconds;
        }

        /// <summary>格式化播放时间为 mm:ss（超过一小时为 h:mm:ss）。 / Formats playback time as mm:ss (or h:mm:ss for durations >= 1 hour).</summary>
        internal static string FormatProgressTime(double seconds)
        {
            if (!double.IsFinite(seconds) || seconds < 0)
                seconds = 0;

            var ts = TimeSpan.FromSeconds(Math.Floor(seconds));
            return ts.TotalHours >= 1
                ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}"
                : $"{ts.Minutes:00}:{ts.Seconds:00}";
        }

        /// <summary>格式化进度条悬停/拖拽目标时间提示（mm:ss / mm:ss）。 / Formats the scrub tooltip text as mm:ss / mm:ss.</summary>
        internal static string FormatProgressSeekTooltip(double targetSeconds, double durationSeconds) =>
            $"{FormatProgressTime(targetSeconds)} / {FormatProgressTime(durationSeconds)}";

        private Color SolidCapsuleBackdrop =>
            _adaptiveForegroundDecision?.ExposedBackground ?? CapsuleContrastPolicy.ReferenceTaskbar(_taskbarBackdropIsDark);

        private Color ResolveSolidTextColor(Color fill) =>
            CapsuleContrastPolicy.SolidInk(fill, SolidCapsuleBackdrop, EffectiveInkMode);

        /// <summary>计算 sRGB 颜色的 WCAG 相对亮度（0 = 纯黑，1 = 纯白）。 / Computes WCAG relative luminance [0, 1] for an sRGB color.</summary>
        internal static double ComputeRelativeLuminance(Color color)
        {
            static double Linearize(byte channel)
            {
                double s = channel / 255.0;
                return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            }

            return 0.2126 * Linearize(color.R) + 0.7152 * Linearize(color.G) + 0.0722 * Linearize(color.B);
        }

        /// <summary>
        /// 解析自定义纯色胶囊背景的填充色（含 20–100% 不透明度）、明暗表面极性与 1px 对比描边色。
        /// Resolves solid capsule background fill (with 20–100% opacity), surface luminance polarity, and crisp adaptive 1px hairline border stops.
        /// </summary>
        internal static SolidCapsuleVisualStyle ResolveSolidCapsuleStyle(string? hexColor, int opacityPercent,
            bool isPlaying, bool isHovered, Color? contrastBackdrop = null)
        {
            if (!ColorHex.TryParse(hexColor, out var baseColor))
                ColorHex.TryParse(TaskbarExperienceSettings.DefaultCapsuleSolidColorHex, out baseColor);

            int clampedOpacity = opacityPercent <= 0
                ? TaskbarExperienceSettings.DefaultCapsuleSolidOpacityPercent
                : Math.Clamp(opacityPercent,
                    TaskbarExperienceSettings.MinimumCapsuleSolidOpacityPercent,
                    TaskbarExperienceSettings.MaximumCapsuleSolidOpacityPercent);
            int effectiveOpacity = isHovered ? Math.Min(100, clampedOpacity + 4) : clampedOpacity;
            byte fillAlpha = (byte)Math.Round(effectiveOpacity / 100.0 * 255.0);
            var fillColor = Color.FromArgb(fillAlpha, baseColor.R, baseColor.G, baseColor.B);
            if (isHovered && contrastBackdrop is { } backdrop && effectiveOpacity != clampedOpacity)
            {
                // Keep the lettering stable when lifting opacity would make it unreadable.
                var rest = fillColor;
                rest.A = (byte)Math.Round(clampedOpacity / 100.0 * 255.0);
                var ink = CapsuleContrastPolicy.SolidInk(rest, backdrop, PlayerForegroundMode.Automatic);
                if (PanelArtworkPalettePolicy.ContrastRatio(ink, CapsuleContrastPolicy.Composite(fillColor, backdrop)) < 4.5)
                    fillColor = rest;
            }

            bool isLightSurface = CapsuleContrastPolicy.SolidInk(fillColor, contrastBackdrop ?? baseColor,
                PlayerForegroundMode.Automatic) != Colors.White;
            Color strokeRgb = isLightSurface ? Color.FromRgb(0x18, 0x18, 0x18) : Color.FromRgb(0xFF, 0xFF, 0xFF);
            byte topAlpha, midAlpha, endAlpha;
            if (isLightSurface)
            {
                topAlpha = (byte)(isHovered ? 0x3A : isPlaying ? 0x2C : 0x22);
                midAlpha = (byte)(isHovered ? 0x22 : isPlaying ? 0x18 : 0x12);
                endAlpha = (byte)(isHovered ? 0x14 : isPlaying ? 0x0E : 0x0A);
            }
            else
            {
                topAlpha = (byte)(isHovered ? 0x44 : isPlaying ? 0x32 : 0x24);
                midAlpha = (byte)(isHovered ? 0x24 : isPlaying ? 0x1A : 0x12);
                endAlpha = (byte)(isHovered ? 0x16 : isPlaying ? 0x10 : 0x0A);
            }

            return new SolidCapsuleVisualStyle(
                fillColor,
                isLightSurface,
                Color.FromArgb(topAlpha, strokeRgb.R, strokeRgb.G, strokeRgb.B),
                Color.FromArgb(midAlpha, strokeRgb.R, strokeRgb.G, strokeRgb.B),
                Color.FromArgb(endAlpha, strokeRgb.R, strokeRgb.G, strokeRgb.B));
        }

        /// <summary>
        /// 解析哑光磨砂胶囊的均匀雾面底色、克制 1px 轮廓描边与极细微晶颗粒不透明度；彻底去除顶部白色油光反光带与塑料渐变。
        /// Resolves modern flat matte frosted capsule fill, restrained 1px architectural border stops, zero dome sheen, and ultra-fine micro-grain opacity.
        /// </summary>
        internal static FrostedCapsuleVisualStyle ResolveFrostedCapsuleStyle(bool isLightSurface, int intensityPercent, bool isPlaying, bool isHovered)
        {
            int clampedIntensity = intensityPercent <= 0
                ? TaskbarExperienceSettings.DefaultCapsuleFrostedIntensityPercent
                : Math.Clamp(intensityPercent,
                    TaskbarExperienceSettings.MinimumCapsuleFrostedIntensityPercent,
                    TaskbarExperienceSettings.MaximumCapsuleFrostedIntensityPercent);
            double norm = (clampedIntensity - TaskbarExperienceSettings.MinimumCapsuleFrostedIntensityPercent) /
                          (double)(TaskbarExperienceSettings.MaximumCapsuleFrostedIntensityPercent - TaskbarExperienceSettings.MinimumCapsuleFrostedIntensityPercent);
            double hoverBoost = isHovered ? 0.04 : 0.0;
            double grainOpacity = Math.Clamp(0.035 + norm * 0.030, 0.035, 0.065);

            static byte ToByteAlpha(double value) => (byte)Math.Clamp((int)Math.Round(value * 255.0), 0, 255);

            if (isLightSurface)
            {
                double baseAlpha = Math.Clamp(0.26 + norm * 0.60 + hoverBoost, 0.26, 0.90);
                var flatFill = Color.FromArgb(ToByteAlpha(baseAlpha), 0xF8, 0xF8, 0xF8);
                var borderRgb = Color.FromRgb(0x22, 0x22, 0x22);
                byte topBorder = (byte)(isHovered ? 0x32 : isPlaying ? 0x24 : 0x1C);
                byte midBorder = (byte)(isHovered ? 0x22 : isPlaying ? 0x18 : 0x12);
                byte endBorder = (byte)(isHovered ? 0x18 : isPlaying ? 0x12 : 0x0E);

                return new FrostedCapsuleVisualStyle(
                    flatFill,
                    flatFill,
                    flatFill,
                    IsLightSurface: true,
                    Color.FromArgb(topBorder, borderRgb.R, borderRgb.G, borderRgb.B),
                    Color.FromArgb(midBorder, borderRgb.R, borderRgb.G, borderRgb.B),
                    Color.FromArgb(endBorder, borderRgb.R, borderRgb.G, borderRgb.B),
                    SheenOpacity: 0.0,
                    GrainOpacity: grainOpacity);
            }
            else
            {
                double baseAlpha = Math.Clamp(0.18 + norm * 0.70 + hoverBoost, 0.18, 0.92);
                var flatFill = Color.FromArgb(ToByteAlpha(baseAlpha), 0x1C, 0x1C, 0x1C);
                var borderRgb = Color.FromRgb(0xF7, 0xF7, 0xF7);
                byte topBorder = (byte)(isHovered ? 0x36 : isPlaying ? 0x24 : 0x1C);
                byte midBorder = (byte)(isHovered ? 0x24 : isPlaying ? 0x18 : 0x12);
                byte endBorder = (byte)(isHovered ? 0x1A : isPlaying ? 0x12 : 0x0E);

                return new FrostedCapsuleVisualStyle(
                    flatFill,
                    flatFill,
                    flatFill,
                    IsLightSurface: false,
                    Color.FromArgb(topBorder, borderRgb.R, borderRgb.G, borderRgb.B),
                    Color.FromArgb(midBorder, borderRgb.R, borderRgb.G, borderRgb.B),
                    Color.FromArgb(endBorder, borderRgb.R, borderRgb.G, borderRgb.B),
                    SheenOpacity: 0.0,
                    GrainOpacity: grainOpacity);
            }
        }

        /// <summary>
        /// 返回哑光磨砂模式下全透明的冻结占位渐变画刷（现代哑光雾面不叠加顶部油腻白光带，仅保留兼容与零分配语义）。
        /// Returns a frozen transparent sheen brush for modern matte frost (zero glossy dome wash; retained for zero-allocation compatibility).
        /// </summary>
        internal static LinearGradientBrush CreateFrostedSheenBrush(bool isLightSurface)
        {
            var transparent = isLightSurface
                ? Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF)
                : Color.FromArgb(0x00, 0xF4, 0xF7, 0xFF);
            var stops = new GradientStopCollection
            {
                new(transparent, 0.00),
                new(transparent, 1.00)
            };
            var brush = new LinearGradientBrush(stops, new Point(0, 0), new Point(0, 1));
            brush.Freeze();
            return brush;
        }

        private void SongTitleContainer_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!OwnsSurfaceRelease(sender, e)) return;
            if (!_isConnected || e.ChangedButton != MouseButton.Left || ShouldSuppressSurfaceClick())
                return;

            e.Handled = true;
            ExecuteCapsuleClick(PlayerClickBindingPolicy.CapsuleRegion.Text);
        }

        /// <summary>
        /// 本次点击是否应当被吞掉：组合滚轮结束后的合成点击，或宿主设定的一次性抑制窗口。
        /// 查询一律执行，因为抑制标记是一次性的——不取走它，之后真正的点击会被误吞。
        /// Whether this click has to be swallowed: the synthesized one after a chord wheel, or a one-shot window set by the host.
        /// The query always runs, because the suppression flag is one-shot: leaving it in place would eat a later, real click.
        /// </summary>
        private bool ShouldSuppressSurfaceClick()
        {
            var chordWheelClick = SuppressedClickSource?.Invoke() ?? false;
            return IsHoldingTrackGap || chordWheelClick || Environment.TickCount64 < _suppressSurfaceClickUntil;
        }
    }
}
