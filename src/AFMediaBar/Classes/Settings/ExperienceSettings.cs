using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using System.IO;
using System.Text.Json.Serialization;

namespace AFMediaBar.Classes.Settings;

/// <summary>胶囊文字可继承播放器配色或单独指定。 / Text preference for the taskbar capsule only.</summary>
public enum CapsuleInkMode { Inherit, Automatic, Dark, Light, Custom }

/// <summary>任务栏播放器轮廓。 / Outline of the taskbar player.</summary>
public enum CapsuleShape { Pill, Rounded, Docked, Square }

/// <summary>播放器表面滚轮可绑定的媒体或音频动作。 / Media or audio action bindable to player-surface wheel input.</summary>
public enum WheelAction
{
    PreviousNext = 0,
    CurrentApplicationVolume = 1,
    OutputDevice = 2,
    SwitchMediaSource = 3,

    /// <summary>不绑定：滚轮在媒体栏上不做任何事（提示仍会说明"已禁用"）。成员值参与序列化，因此只能追加。 / Not bound: the wheel does nothing over the media bar, while the tooltip still states that it is disabled. Member values take part in serialization, so this may only be appended.</summary>
    Disabled = 4
}

/// <summary>单击通知区域图标时执行的动作。 / Action performed when the notification-area icon is clicked.</summary>
public enum TrayClickAction
{
    None = 0,
    OpenSettings = 1,
    OpenAudioControl = 2,
    OpenContextMenu = 3,

    /// <summary>打开输出设备菜单。它与音频控制浮窗是两条不同路径：前者只换设备，后者带音量与设备列表。 / Opens the output-device menu. It is a different path from the audio flyout: this one only switches devices, the flyout also carries volume.</summary>
    OpenOutputDeviceMenu = 4,

    /// <summary>打开当前应用音量菜单。 / Opens the current application's volume menu.</summary>
    OpenCurrentAppVolumeMenu = 5,

    // Keep zero for old files that omitted the click binding.
    Disabled = 6
}

/// <summary>任务栏静置内容的点击结果。 / Result of clicking taskbar rest-layer content.</summary>
public enum PlayerClickAction
{
    TogglePlayPause = 0,
    ActivateSource = 1,

    /// <summary>打开完整层。 / Opens the full layer.</summary>
    OpenFullPanel = 2,

    /// <summary>不绑定：点击该区域不做任何事。成员值参与序列化，因此只能追加。 / Not bound: clicking that region does nothing. Member values take part in serialization, so this may only be appended.</summary>
    Disabled = 3,

    /// <summary>在胶囊所在屏幕直接打开全屏歌词。 / Opens fullscreen lyrics directly on the capsule's display.</summary>
    OpenFullscreenLyrics = 4
}

/// <summary>普通滚轮映射切换到组合映射时使用的共享修饰键。 / Shared modifier that switches plain wheel input to its chord mapping.</summary>
public enum InteractionModifier
{
    Shift = 0,
    LeftMouseButton = 1,
    RightMouseButton = 2
}

/// <summary>任务栏固定布局的信息密度。 / Information density for the fixed taskbar layout.</summary>
public enum TaskbarInformationDensity
{
    Minimal = 0,
    Balanced = 1,
    Information = 2
}

/// <summary>任务栏媒体文字的固定布局。 / Fixed layout used by taskbar media text.</summary>
public enum TaskbarContentLayout
{
    CompactInline = 0,
    AdaptiveStack = 1,
    CenteredStack = 2
}

/// <summary>任务栏标题和歌手文字的对齐方式。 / Alignment of taskbar title and artist text.</summary>
public enum TaskbarMediaTextAlignment
{
    Left = 0,
    Center = 1,
    Right = 2
}

/// <summary>任务栏媒体条主轴长度的决定方式。 / How the taskbar media bar resolves its primary-axis length.</summary>
public enum TaskbarLengthMode
{
    FollowContent = 0,
    Fixed = 1
}

/// <summary>
/// 横向任务栏静置层里的一个组件。成员值参与序列化，因此只能追加。
/// One component of the horizontal taskbar rest layer. Member values take part in serialization, so this may only be appended.
/// </summary>
public enum TaskbarRestComponent
{
    /// <summary>封面；没有媒体时是音符（无媒体时点它或在其上滚轮可挑播放器）。 / Artwork; a music note without media (clicking it or wheeling over it picks a player).</summary>
    Artwork = 0,

    /// <summary>媒体文字：标题与歌手，或歌词两行。 / Media text: the title and artist, or the two lyric rows.</summary>
    MediaText = 1,

    /// <summary>播放态频谱。 / The playing spectrum.</summary>
    Spectrum = 2,

    /// <summary>性能指标。 / The performance metrics.</summary>
    Performance = 3,

    /// <summary>输出设备按钮：点击打开设备菜单，滚轮切换设备。 / Output-device button: clicking opens the device menu, the wheel switches devices.</summary>
    OutputDevice = 4,

    /// <summary>音量按钮：点击打开音量菜单，滚轮调节当前媒体来源的音量。 / Volume button: clicking opens the volume menu, the wheel adjusts the current source's volume.</summary>
    Volume = 5,

    /// <summary>媒体控制按钮组：上一首、播放/暂停、下一首。 / Media controls button group: previous, play/pause, next.</summary>
    MediaControls = 6,

    /// <summary>当前播放器的红心。 / Favorite in the current player.</summary>
    Favorite = 7
}

/// <summary>播放器表面的基础背景方案。 / Basic background style for a player surface.</summary>
public enum PlayerSurfaceStyle
{
    Automatic = 0,
    Solid = 1,
    ThemeTint = 2
}

/// <summary>歌词文字对齐方式。 / Lyric text alignment.</summary>
public enum LyricsTextAlignment
{
    Left = 0,
    Center = 1,
    Right = 2
}

/// <summary>SMTC 应用来源允许列表及其他播放器放行设置。 / Allow-list for SMTC application sources and opt-in for web browsers and other players.</summary>
public readonly record struct SmtcSourceFilterSettings(
    bool Enabled,
    IReadOnlyList<string>? AllowedSourceIds,
    bool AllowOtherMediaSources = false,
    bool AutoFollowBrowserWhenIdle = false)
{
    public static SmtcSourceFilterSettings Default { get; } = new(false, [], false);

    internal bool CanAutoFollowBrowser => AllowOtherMediaSources && AutoFollowBrowserWhenIdle;

    public SmtcSourceFilterSettings Normalize() => this with
    {
        // Turning off web access also revokes automatic following. A later manual opt-in cannot silently restore it.
        AutoFollowBrowserWhenIdle = CanAutoFollowBrowser,
        AllowedSourceIds = (AllowedSourceIds ?? [])
            .Where(value => !string.IsNullOrWhiteSpace(value) && !MediaSourceKindPolicy.IsAlwaysBlockedSource(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .ToArray()
    };
}

/// <summary>快速启动列表设置。 / Quick-launch list settings.</summary>
public readonly record struct QuickLaunchSettings(IReadOnlyList<QuickLaunchEntry>? Entries)
{
    public static QuickLaunchSettings Default { get; } = new([]);

    internal static bool IsAppId(string id) =>
        id.Length is > 2 and <= 128 && char.IsAsciiLetterOrDigit(id[0]) && char.IsAsciiLetterOrDigit(id[^1]) &&
        (id.Contains('!') || id.Contains('.')) &&
        id.IndexOf('!') == id.LastIndexOf('!') &&
        id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-' or '!');

    internal static bool IsLocalFileTarget(string path) =>
        path.Length > 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' &&
        path[2] is '\\' or '/' && !path.AsSpan(3).Contains(':') && path.IndexOfAny(Path.GetInvalidPathChars()) < 0;

    public QuickLaunchSettings Normalize()
    {
        var entries = new List<QuickLaunchEntry>();
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Entries ?? [])
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Target) || !Enum.IsDefined(entry.Kind))
                continue;
            var target = entry.Target.Trim();
            if (entry.Kind != QuickLaunchTargetKind.AppUserModelId && !IsLocalFileTarget(target)) continue;
            if (entry.Kind == QuickLaunchTargetKind.AppUserModelId && !IsAppId(target)) continue;
            if (!targets.Add($"{entry.Kind}:{target}"))
                continue;
            // 滚轮预览按 ID 找回当前项。保留首个有效目标的 ID，为后续冲突项生成独立 ID。
            // Wheel preview resumes by ID. Keep the first valid target's ID and repair later collisions.
            var id = entry.Id?.Trim();
            while (string.IsNullOrEmpty(id) || !ids.Add(id))
                id = Guid.NewGuid().ToString("N");
            var displayName = string.IsNullOrWhiteSpace(entry.DisplayName)
                ? Path.GetFileNameWithoutExtension(target)
                : entry.DisplayName.Trim();
            entries.Add(entry with
            {
                Id = id,
                DisplayName = string.IsNullOrWhiteSpace(displayName) ? target : displayName,
                Target = target,
                SourceId = string.IsNullOrWhiteSpace(entry.SourceId) ? null : entry.SourceId.Trim()
            });
        }
        return new QuickLaunchSettings(entries);
    }
}

/// <summary>任务栏静置层频谱的呈现样式。 / Presentation style of the taskbar rest-layer spectrum.</summary>
public enum SpectrumStyle
{
    /// <summary>贴底的柱状图，柱高随音量增长。 / Bottom-anchored bars whose height follows the level.</summary>
    Bars = 0,

    /// <summary>围绕垂直中线上下延伸的连续波形。 / Continuous waveform extending above and below the vertical centre.</summary>
    Waveform = 1,

    /// <summary>由离散方块组成的像素柱状图。 / Pixel column chart built from discrete blocks.</summary>
    PixelBars = 2,

    /// <summary>从垂直中线向上下同时延伸的对称柱状图。 / Symmetric bars growing both up and down from the vertical centre.</summary>
    MirroredBars = 3
}

/// <summary>任务栏频谱组件设置。 / Taskbar spectrum component settings.</summary>
[method: JsonConstructor]
public readonly record struct SpectrumComponentSettings(int BandCount, int RefreshRateHz, int SensitivityPercent)
{
    /// <summary>
    /// 频谱呈现样式。该成员以 init 属性而不是位置参数存在：设置文件缺这个字段时反序列化落到声明处的默认值（柱状图），
    /// 既不需要改动既有的构造签名，也不会让"没写过这项"被读成别的样式。
    /// The presentation style. It is an init property rather than a positional parameter, so a settings file that lacks the field
    /// deserializes to the default declared here (bars): the existing constructor signature stays intact, and "never written" is
    /// never read as some other style.
    /// </summary>
    public SpectrumStyle Style { get; init; } = SpectrumStyle.Bars;

    /// <summary>在横向任务栏文字后显示独立的声纹。 / Show a separate voiceprint behind horizontal taskbar text.</summary>
    public bool VoiceprintEnabled { get; init; }

    /// <summary>
    /// 柱数下限。频谱组件宽度随柱数增长，柱宽保持固定，因此柱数不能再降到 9 以下：
    /// 更少的柱子会把频谱压缩成一小撮，与「柱数决定宽度」的尺寸关系自相矛盾。
    /// Lower bound of the bar count. The component width grows with the bar count while each bar keeps a fixed width, so
    /// the count cannot drop below nine: fewer bars would collapse the spectrum into a stub and contradict the very size
    /// relationship the count is supposed to express.
    /// </summary>
    public const int MinimumBandCount = 9;

    /// <summary>柱数上限；受默认 FFT 分辨率与任务栏可用长度限制。 / Upper bound, limited by FFT resolution and available taskbar length.</summary>
    public const int MaximumBandCount = 24;

    /// <summary>柱数默认值。 / Default bar count.</summary>
    public const int DefaultBandCount = 9;

    /// <summary>刷新率下限（Hz）。 / Lower refresh-rate bound in hertz.</summary>
    public const int MinimumRefreshRateHz = 5;

    /// <summary>刷新率上限（Hz）。 / Upper refresh-rate bound in hertz.</summary>
    public const int MaximumRefreshRateHz = 30;

    /// <summary>灵敏度下限（百分比）。静态增益低于 10% 时频谱几乎不动，因此下限取 10。 / Lower sensitivity bound in percent. A static gain below 10% leaves the spectrum almost still, so the floor is ten.</summary>
    public const int MinimumSensitivityPercent = 10;

    /// <summary>灵敏度上限（百分比）。 / Upper sensitivity bound in percent.</summary>
    public const int MaximumSensitivityPercent = 400;

    /// <summary>
    /// 频谱内容区的横轴尺寸（横向任务栏就是高度，DIP）。频谱只出现在横向任务栏，因此这个值就是柱子的最大高度；
    /// 它同时决定悬停表面要留出多少空间（表面在内容四周各留 1 DIP）。
    /// Cross-axis extent of the spectrum content area, which is the height on a horizontal taskbar, in DIP. The spectrum only appears on
    /// horizontal taskbars, so this is the tallest a bar can be, and it also decides how much room the hover surface has to leave (the
    /// surface keeps one DIP of padding around the content).
    ///
    /// 该成员以 init 属性存在，旧设置文件缺少该字段时反序列化到声明处的默认值，不需要改动既有构造签名。
    /// The member is an init property, so an older settings file that lacks the field deserializes to the declared default and the existing
    /// constructor signature stays intact.
    /// </summary>
    public double ContentHeightDip { get; init; } = DefaultContentHeightDip;

    /// <summary>频谱内容区横轴尺寸的下限（DIP）；再矮就只剩几个像素方块，读不出高低。 / Lower bound of the spectrum's cross-axis size in DIP; anything shorter leaves a couple of pixel blocks with no readable level.</summary>
    public const double MinimumContentHeightDip = 14;

    /// <summary>频谱内容区横轴尺寸的上限（DIP）；再高就会顶到悬停表面与媒体栏的内边界。 / Upper bound in DIP; anything taller would run into the hover surface and the bar's inner edge.</summary>
    public const double MaximumContentHeightDip = 34;

    /// <summary>频谱内容区横轴尺寸的滑杆步进（DIP）。 / Slider step of the spectrum's cross-axis size in DIP.</summary>
    public const double ContentHeightStepDip = 2;

    /// <summary>频谱内容区横轴尺寸的默认值（DIP）：比升级前的固定 21 略高，柱子更容易读出高低。 / Default cross-axis size in DIP: a little taller than the fixed 21 used before, which makes the levels easier to read.</summary>
    public const double DefaultContentHeightDip = 26;

    /// <summary>
    /// 把任意输入吸附到步长网格并夹进区间。
    /// Snaps any input onto the step grid and clamps it into range.
    /// </summary>
    /// <param name="dip">原始尺寸（DIP）。/ Raw size in DIP.</param>
    public static double SnapContentHeightDip(double dip)
    {
        if (!double.IsFinite(dip))
        {
            return DefaultContentHeightDip;
        }

        var snapped = Math.Round(dip / ContentHeightStepDip, MidpointRounding.AwayFromZero) * ContentHeightStepDip;
        return Math.Clamp(snapped, MinimumContentHeightDip, MaximumContentHeightDip);
    }

    /// <summary>
    /// 灵敏度滑杆的步进（百分比）。1–400 之间用 1 步进会给出四百个位置，而听感上的差别远达不到这个分辨率。
    /// Step of the sensitivity slider in percent. Stepping by one across 1–400 would give four hundred positions while the
    /// audible difference is nowhere near that resolution.
    /// </summary>
    public const int SensitivityStepPercent = 10;

    public static SpectrumComponentSettings Default { get; } = new(DefaultBandCount, 30, 100)
    {
        Style = SpectrumStyle.MirroredBars,
        ContentHeightDip = 18
    };

    /// <summary>相邻频谱柱的间距。 / Gap between spectrum bars in DIP.</summary>
    public int BarGapDip { get; init; } = 2;

    /// <summary>任务栏使用配置的频谱尺寸。 / Use the configured spectrum size in the taskbar.</summary>
    public bool CustomTaskbarSize { get; init; }

    public SpectrumComponentSettings Normalize() => new(
        Math.Clamp(BandCount, MinimumBandCount, MaximumBandCount),
        Math.Clamp(RefreshRateHz, MinimumRefreshRateHz, MaximumRefreshRateHz),
        SnapSensitivityPercent(SensitivityPercent))
    {
        Style = Enum.IsDefined(Style) ? Style : SpectrumStyle.Bars,
        CustomTaskbarSize = CustomTaskbarSize,
        BarGapDip = BarGapDip <= 0 ? 2 : Math.Clamp(BarGapDip, 1, 4),
        VoiceprintEnabled = VoiceprintEnabled,
        ContentHeightDip = SnapContentHeightDip(ContentHeightDip)
    };

    /// <summary>
    /// 把灵敏度吸附到步长网格并夹取。旧设置文件里的 1–9 会被抬到下限，非整十的取值落到最近的整十值上，
    /// 否则界面会显示一个滑杆位置无法表达的读数。
    /// Snaps sensitivity onto the step grid and clamps it. Values of 1–9 in an older file are lifted to the floor and off-grid
    /// values land on the nearest ten, so the interface never shows a reading its own slider position cannot express.
    /// </summary>
    /// <param name="sensitivityPercent">待换算的灵敏度（百分比）。/ Sensitivity to normalize, in percent.</param>
    public static int SnapSensitivityPercent(int sensitivityPercent)
    {
        sensitivityPercent = Math.Clamp(sensitivityPercent, MinimumSensitivityPercent, MaximumSensitivityPercent);
        var snapped = (int)Math.Round(sensitivityPercent / (double)SensitivityStepPercent, MidpointRounding.AwayFromZero)
                      * SensitivityStepPercent;
        return Math.Clamp(snapped, MinimumSensitivityPercent, MaximumSensitivityPercent);
    }
}

/// <summary>任务栏性能组件设置。 / Taskbar performance component settings.</summary>
public readonly record struct PerformanceComponentSettings(
    IReadOnlyList<MetricKind>? Metrics,
    int RefreshIntervalMilliseconds,
    bool OpenTaskManagerOnClick)
{
    /// <summary>
    /// 采样间隔下限（毫秒）。旧范围（250–60000 毫秒）里真正可用的部分只占一小段，滑杆其余行程全是没人会选的取值，
    /// 因此收敛到 0.5–5 秒。
    /// Lower sampling-interval bound in milliseconds. In the previous 250–60000 ms range only a small slice was usable and
    /// the rest of the slider travel held values nobody would pick, so the range is narrowed to 0.5–5 seconds.
    /// </summary>
    public const int MinimumRefreshIntervalMilliseconds = 500;

    /// <summary>采样间隔上限（5 秒）；再慢就只剩一个偶尔跳动的数字。 / Upper sampling-interval bound (5 seconds); anything slower is a number that rarely moves.</summary>
    public const int MaximumRefreshIntervalMilliseconds = 5000;

    /// <summary>采样间隔的默认值（2.5 秒）。 / Default sampling interval (2.5 seconds).</summary>
    public const int DefaultRefreshIntervalMilliseconds = 2500;

    /// <summary>
    /// 采样间隔的步长（0.5 秒）。界面的滑杆按该步长吸附，因此写入设置的值也必须落到步长网格上，
    /// 否则界面会显示一个滑杆位置无法表达的读数。
    /// Step of the sampling interval (0.5 seconds). The slider snaps to this step, so the stored value must land on the same
    /// grid; otherwise the interface shows a reading its own slider position cannot express.
    /// </summary>
    public const int RefreshIntervalStepMilliseconds = 500;

    /// <summary>
    /// 性能组件的默认设置。点击打开任务管理器默认为开启：该开关此前一直存在，但点击被任务栏拖动逻辑吞掉，
    /// 因此没有任何用户能在它关闭的状态下做出有效选择。 / Defaults for the performance component. Opening Task Manager
    /// on click is on by default: the switch existed before but the click was swallowed by the taskbar drag logic, so no
    /// user could have made a meaningful choice while it was off.
    /// </summary>
    public static PerformanceComponentSettings Default { get; } = new([MetricKind.SystemMemory], DefaultRefreshIntervalMilliseconds, true);

    public PerformanceComponentSettings Normalize()
    {
        var metrics = (Metrics ?? [])
            .Where(Enum.IsDefined)
            .Distinct()
            .OrderBy(metric => metric)
            .ToArray();
        if (metrics.Length == 0)
            metrics = [MetricKind.SystemMemory];
        return new PerformanceComponentSettings(
            metrics,
            SnapRefreshIntervalMilliseconds(RefreshIntervalMilliseconds),
            OpenTaskManagerOnClick);
    }

    /// <summary>把采样间隔吸附到界面步长网格并夹取到安全区间。 / Snaps the sampling interval onto the interface step grid and clamps it to the safe range.</summary>
    /// <param name="milliseconds">待换算的采样间隔（毫秒）。/ Sampling interval to normalize, in milliseconds.</param>
    public static int SnapRefreshIntervalMilliseconds(int milliseconds)
    {
        var snapped = (int)Math.Round(milliseconds / (double)RefreshIntervalStepMilliseconds, MidpointRounding.AwayFromZero)
                      * RefreshIntervalStepMilliseconds;
        return Math.Clamp(snapped, MinimumRefreshIntervalMilliseconds, MaximumRefreshIntervalMilliseconds);
    }
}

/// <summary>曲目切换通知在目标工作区中的位置。 / Position of the track-change notification in the target work area.</summary>
public enum TrackChangeNotificationPosition
{
    BottomLeft = 0,
    TopLeft = 1,
    TopCenter = 2,
    TopRight = 3,
    BottomCenter = 4,
    BottomRight = 5,
    /// <summary>跟随目标屏幕上的胶囊位置。 / Anchor to the capsule on the target display.</summary>
    Capsule = 6
}

/// <summary>曲目切换通知选择显示器的方式。 / Method used to select the display for track-change notifications.</summary>
public enum NotificationTargetMode
{
    Fixed = 0,
    ForegroundWindow = 1
}

/// <summary>曲目切换通知的用户设置。 / User settings for track-change notifications.</summary>
public readonly record struct TrackChangeNotificationSettings(
    bool Enabled,
    bool ShowWhenFullscreen,
    int DurationMilliseconds,
    TrackChangeNotificationPosition Position,
    NotificationTargetMode TargetMode,
    string? FixedMonitorDeviceId)
{
    /// <summary>通知的默认设置。 / Default notification settings.</summary>
    public static TrackChangeNotificationSettings Default { get; } = new(
        false,
        false,
        1000,
        TrackChangeNotificationPosition.BottomLeft,
        NotificationTargetMode.Fixed,
        null);

    /// <summary>归一化枚举、时长和设备标识。 / Normalizes enums, duration, and the device identifier.</summary>
    public TrackChangeNotificationSettings Normalize()
    {
        var defaults = Default;
        return this with
        {
            DurationMilliseconds = Math.Clamp(DurationMilliseconds, 1000, 10000),
            Position = Enum.IsDefined(Position) ? Position : defaults.Position,
            TargetMode = Enum.IsDefined(TargetMode) ? TargetMode : defaults.TargetMode,
            FixedMonitorDeviceId = string.IsNullOrWhiteSpace(FixedMonitorDeviceId)
                ? null
                : FixedMonitorDeviceId.Trim()
        };
    }
}

/// <summary>任务栏完整层的功能组显隐设置。 / Visibility settings for taskbar full-panel feature groups.</summary>
/// <param name="PerformanceVisible">兼容旧版配置，规范化时固定关闭。 / Retained for older settings and always disabled during normalization.</param>
public readonly record struct TaskbarFullPanelSettings(
    bool MediaInfoVisible,
    bool MediaControlsVisible,
    bool AudioControlsVisible,
    bool PerformanceVisible)
{
    /// <summary>仅显示媒体信息和媒体控制。 / Shows only media information and media controls.</summary>
    public static TaskbarFullPanelSettings Compact { get; } = new(true, true, false, false);

    /// <summary>显示所有功能组。 / Shows every feature group.</summary>
    public static TaskbarFullPanelSettings Full { get; } = new(true, true, true, false);

    /// <summary>完整层的默认设置。 / Default settings for the full panel.</summary>
    public static TaskbarFullPanelSettings Default => Full;

    /// <summary>忽略旧版性能栏设置，并确保至少保留一个功能组。 / Ignores the legacy performance footer and keeps at least one feature group visible.</summary>
    public TaskbarFullPanelSettings Normalize() =>
        MediaInfoVisible || MediaControlsVisible || AudioControlsVisible
            ? this with { PerformanceVisible = false }
            : Compact;
}

/// <summary>任务栏悬停层中各项控制的显隐设置。 / Visibility settings for controls in the taskbar hover layer.</summary>
public readonly record struct TaskbarHoverControlsSettings(
    bool PlayPauseVisible,
    bool PreviousNextVisible,
    bool OutputDeviceVisible,
    bool AudioControlVisible,
    bool ProgressVisible)
{
    /// <summary>手势优先的默认悬停控制组合。 / Default gesture-first hover-control combination.</summary>
    public static TaskbarHoverControlsSettings Default { get; } = new(false, false, true, true, true);
}

/// <summary>任务栏胶囊的背景填充模式。 / Background fill mode for the taskbar capsule.</summary>
public enum CapsuleBackgroundMode
{
    /// <summary>透明（默认，兼容 TranslucentTB 等透明任务栏工具）：不铺底色，仅保留描边与微光。 / Transparent (default, TranslucentTB-friendly): no pill fill, keeping outline and subtle glow.</summary>
    Transparent = 0,

    /// <summary>跟随封面取色：胶囊底色随当前歌曲专辑封面主色动态渐变，切歌平滑过渡。 / Album-color adaptive: fills the capsule with a smooth gradient tinted by the active artwork palette.</summary>
    AlbumColor = 1,

    /// <summary>自定义纯色背景：使用用户选定的纯色与不透明度填充胶囊底色。 / Custom solid-color background: fills the capsule with a user-selected solid color and opacity.</summary>
    SolidColor = 2,

    /// <summary>哑光磨砂：均匀雾面底色搭配克制 1px 轮廓与细腻微晶颗粒，随深浅任务栏自适应。 / Matte frosted glass: uniform matte frosted fill with restrained 1px architectural border and ultra-fine micro-grain, adapting cleanly to dark and light taskbars.</summary>
    FrostedGlass = 3
}

/// <summary>任务栏胶囊的动效引擎模式。 / Motion engine mode for the taskbar capsule.</summary>
public enum CapsuleMotionMode
{
    /// <summary>原版静谧模式：柔缓呼吸与克制的微光。 / Original quiet mode: gentle breathing and restrained glow.</summary>
    Quiet = 0,

    /// <summary>多频声光剧场：低/中/高频分频驱动声波光浪、双子流光、冲击波与唱片物理弹跳。 / Acoustic Kinetic Stage: 3-band audio driving sonic waves, dual comets, shockwaves, and vinyl bounce.</summary>
    KineticStage = 1
}

/// <summary>游戏中持续显示的内容或短时换曲提示。 / Continuous game content or a brief track notice.</summary>
public enum GameCapsuleStyle { Lyrics, TrackNotice, Full }

/// <summary>游戏中的内容和交互不改动普通全屏偏好。 / Game choices are separate from other fullscreen apps.</summary>
public readonly record struct GameCapsuleOptions(GameCapsuleStyle Style, bool Clickable, bool KeepPaused, bool Motion)
{
    // TrackNotice 仍写成旧版能识别的样式，只在需要恢复完整布局时多记一位。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RestoreFullAfterNotice { get; init; }
}

internal enum OverlayScope { Off, Games, AllFullscreen }
internal enum OverlayTiming { Playing, IncludePaused, TrackNotice }

/// <summary>自动全屏胶囊在可拖动区域内的相对位置。 / Relative position in the fullscreen overlay's available travel.</summary>
public readonly record struct FullscreenCapsulePosition(double X, double Y);

/// <summary>桌面胶囊相对工作区的位置，和全屏位置分开保存。 / Work-area anchor for the desktop capsule, independent of fullscreen placement.</summary>
public readonly record struct DesktopCapsulePosition(string DeviceId, double X, double Y);

/// <summary>任务栏三层体验设置。 / Settings for the three-layer taskbar experience.</summary>
[method: JsonConstructor]
public readonly record struct TaskbarExperienceSettings(
    bool HoverLayerEnabled,
    bool FullLayerEnabled,
    TaskbarInformationDensity Density,
    TaskbarContentLayout ContentLayout,
    TaskbarFullPanelSettings FullPanel,
    TaskbarLengthMode LengthMode,
    double FixedLengthDip)
{
    /// <summary>任务栏组件之间的实际间距（DIP）。/ Actual gap between taskbar components in DIP.</summary>
    public double ComponentSpacingDip { get; init; } = 12;

    /// <summary>标题和歌手文字的对齐方式。 / Alignment of title and artist text.</summary>
    public TaskbarMediaTextAlignment MediaTextAlignment { get; init; } = TaskbarMediaTextAlignment.Left;

    /// <summary>静置层是否显示播放态频谱。 / Whether the rest layer shows the playing spectrum.</summary>
    public bool SpectrumVisible { get; init; } = true;

    /// <summary>静置层是否显示媒体控制按钮组（上一首、播放/暂停、下一首）。 / Whether the rest layer shows media controls buttons.</summary>
    public bool MediaControlsVisible { get; init; } = true;

    /// <summary>已连接且支持收藏时显示独立红心。 / Show a separate heart on supported connected players.</summary>
    public bool FavoriteVisible { get; init; }

    /// <summary>横向任务栏胶囊已连接媒体时是否隐藏专辑封面，仅保留歌词/标题与其余组件（竖向任务栏自动保留封面避免空白）。 / Whether to hide album artwork on the horizontal taskbar capsule while connected, keeping lyrics/title and remaining components (vertical taskbars keep the disc to avoid a blank pill).</summary>
    public bool HideCapsuleArtwork { get; init; }

    /// <summary>横向胶囊的歌词用斜体。 / Italic lyrics in the horizontal capsule.</summary>
    public bool CapsuleLyricsItalic { get; init; }

    /// <summary>播放时保持唱片静止。 / Hold the horizontal capsule cover still during playback.</summary>
    public bool CapsuleArtworkStatic { get; init; }

    /// <summary>封面相对于横向胶囊默认尺寸的百分比。 / Album art size relative to the horizontal capsule default.</summary>
    public int CapsuleArtworkScalePercent { get; init; } = 100;

    /// <summary>兼容旧版配置的性能组件开关；V1.1 已下线任务栏性能监测，规范化时固定关闭。 / Legacy performance-monitor flag retained for older settings files; retired in V1.1 and always normalized to false.</summary>
    public bool PerformanceVisible { get; init; } = false;

    /// <summary>
    /// 静置层是否显示底部的播放进度条。关闭后只在媒体报告了时长时消失的那条进度不再绘制，
    /// 悬停层与完整层的进度不受影响。
    /// Whether the rest layer shows its bottom playback-progress bar. Turning it off only removes that bar, which otherwise
    /// appears whenever the session reports a duration; the hover and full layers keep their own progress.
    /// </summary>
    public bool RestProgressVisible { get; init; } = true;

    public bool RhythmModeEnabled { get; init; }

    /// <summary>任务栏胶囊的背景填充模式（全透明、哑光磨砂、封面取色或纯色）。 / Background fill mode for the taskbar capsule (clear transparent, matte frosted, album-color adaptive, or custom solid color).</summary>
    public CapsuleBackgroundMode CapsuleBackgroundMode { get; init; } = CapsuleBackgroundMode.Transparent;

    /// <summary>停靠时跟随 Windows 任务栏外观，保留自定义材质与动效。 / Follow the Windows taskbar while docked, keeping custom materials and motion preferences.</summary>
    public bool UseSystemCapsuleStyle { get; init; }

    /// <summary>任务栏胶囊哑光磨砂背景的浓度百分比（15–90%）。 / Frost density percentage (15–90%) for the matte frosted taskbar capsule background.</summary>
    public int CapsuleFrostedIntensityPercent { get; init; } = DefaultCapsuleFrostedIntensityPercent;

    /// <summary>任务栏胶囊封面取色背景的不透明度百分比（25–100%）。 / Opacity percentage (25–100%) for the album-color adaptive taskbar capsule background.</summary>
    public int CapsuleAlbumOpacityPercent { get; init; } = DefaultCapsuleAlbumOpacityPercent;

    /// <summary>任务栏胶囊自定义纯色背景的十六进制颜色（#RRGGBB）。 / Hex color (#RRGGBB) for the taskbar capsule custom solid background.</summary>
    public string CapsuleSolidColor { get; init; } = DefaultCapsuleSolidColorHex;

    /// <summary>任务栏胶囊自定义纯色背景的不透明度百分比（20–100%）。 / Opacity percentage (20–100%) for the taskbar capsule custom solid background.</summary>
    public int CapsuleSolidOpacityPercent { get; init; } = DefaultCapsuleSolidOpacityPercent;

    /// <summary>是否开启任务栏胶囊边缘微光（含顶部/底部高光弧与声光边缘扫光）。 / Whether the taskbar capsule rim light (edge sheen and kinetic rim sweep) is enabled.</summary>
    public bool CapsuleRimLightEnabled { get; init; } = true;

    /// <summary>省电 60 帧时也绘制胶囊边缘的反光。 / Opt into the rim reflection on the 60 Hz efficiency tier.</summary>
    public bool CapsuleRimLightInEfficiency { get; init; }

    /// <summary>是否允许在任务栏胶囊底部进度条上直接悬停与拖拽跳转进度。 / Whether hovering and dragging directly on the taskbar capsule bottom progress rail seeks playback.</summary>
    public bool CapsuleProgressSeekEnabled { get; init; } = true;

    /// <summary>优先使用底部任务栏左端的空位。/ Prefer the free slot in the bottom-left taskbar corner.</summary>
    public bool TaskbarCornerEnabled { get; init; }

    /// <summary>贴角时使用整个任务栏高度。/ Use the taskbar height when docked to its corner.</summary>
    public bool FillCornerHeight { get; init; } = true;

    /// <summary>贴角时保留所选材质。默认保持以前的无边框显示。/ Show the selected material at the corner. Legacy corner layouts stay frameless by default.</summary>
    public bool ShowCornerBackground { get; init; }

    /// <summary>静止的圆角方形专辑封面。/ Display the album art as a still rounded square.</summary>
    public bool RoundedCapsuleArtwork { get; init; }

    /// <summary>长歌名与歌手名超出显示宽度时滚动。/ Scroll long song and artist names.</summary>
    public bool ScrollLongTitles { get; init; } = true;

    public CapsuleInkMode InkMode { get; init; }
    public string InkHex { get; init; } = "#1C1C1C";
    public bool FollowAlbumInk { get; init; } = true;

    internal PlayerForegroundMode ResolveInkMode(PlayerForegroundMode inherited) => InkMode switch
    {
        CapsuleInkMode.Automatic => PlayerForegroundMode.Automatic,
        CapsuleInkMode.Dark => PlayerForegroundMode.DarkText,
        CapsuleInkMode.Light => PlayerForegroundMode.LightText,
        CapsuleInkMode.Custom when Classes.Utils.ColorHex.TryParse(InkHex, out var color) =>
            PanelArtworkPalettePolicy.ContrastRatio(color, System.Windows.Media.Colors.Black) >
            PanelArtworkPalettePolicy.ContrastRatio(color, System.Windows.Media.Colors.White)
                ? PlayerForegroundMode.LightText : PlayerForegroundMode.DarkText,
        _ => inherited
    };

    public CapsuleShape Shape { get; init; } = CapsuleShape.Pill;
    public double ShapeRadius { get; init; } = 8;
    public bool AutoShapeEdges { get; init; } = true;

    /// <summary>仅在用户开启后允许全屏播控。 / Opt into transport buttons while fullscreen.</summary>
    public bool FullscreenCapsuleClickable { get; init; }

    /// <summary>在前台全屏应用上保留歌词胶囊。 / Mirror the capsule over a fullscreen app.</summary>
    public bool FullscreenCapsuleEnabled { get; init; }

    /// <summary>优先使用独立的游戏布局。 / Restrict the overlay to games without changing other fullscreen preferences.</summary>
    public bool GameModeEnabled { get; init; }

    /// <summary>游戏默认单行、穿透，不沿用看视频时的交互选择。 / Games start with one click-through lyric line.</summary>
    public GameCapsuleOptions GameCapsule { get; init; }

    /// <summary>游戏独立记忆位置，初始在右上角。 / Remember a separate game position, initially top right.</summary>
    public FullscreenCapsulePosition? GameCapsulePosition { get; init; } = new(1, 0);

    internal bool OverlayEnabled => GameModeEnabled || FullscreenCapsuleEnabled;
    internal bool ShowOnFullscreen(bool isGame) => GameModeEnabled ? isGame : FullscreenCapsuleEnabled;
    internal bool TrackNoticeOnly => GameModeEnabled && GameCapsule.Style == GameCapsuleStyle.TrackNotice;
    internal bool OverlayCompact => GameModeEnabled ? GameCapsule.Style != GameCapsuleStyle.Full : FullscreenCapsuleCompact;
    internal bool OverlayClickable => GameModeEnabled ? !TrackNoticeOnly && GameCapsule.Clickable : FullscreenCapsuleClickable;
    internal bool OverlayKeepPaused => GameModeEnabled ? !TrackNoticeOnly && GameCapsule.KeepPaused : FullscreenCapsuleKeepPaused;
    internal bool OverlayMotion => GameModeEnabled ? !TrackNoticeOnly && GameCapsule.Motion : FullscreenCapsuleMotion;
    internal FullscreenCapsulePosition? OverlayPosition => GameModeEnabled ? GameCapsulePosition : FullscreenPosition;

    internal TaskbarExperienceSettings WithOverlayPosition(FullscreenCapsulePosition? position) =>
        GameModeEnabled ? this with { GameCapsulePosition = position } : this with { FullscreenPosition = position };

    internal OverlayScope FullscreenScope => GameModeEnabled ? OverlayScope.Games
        : FullscreenCapsuleEnabled ? OverlayScope.AllFullscreen : OverlayScope.Off;

    // A temporary game-mode shortcut still restores the last non-game preference when toggled off.
    internal TaskbarExperienceSettings WithFullscreenScope(OverlayScope scope) => scope switch
    {
        OverlayScope.Off => this with { GameModeEnabled = false, FullscreenCapsuleEnabled = false },
        OverlayScope.Games => this with { GameModeEnabled = true },
        OverlayScope.AllFullscreen => this with { GameModeEnabled = false, FullscreenCapsuleEnabled = true },
        _ => this
    };

    internal OverlayTiming DisplayTiming => TrackNoticeOnly ? OverlayTiming.TrackNotice
        : OverlayKeepPaused ? OverlayTiming.IncludePaused : OverlayTiming.Playing;

    internal TaskbarExperienceSettings WithDisplayTiming(OverlayTiming timing)
    {
        if (timing == DisplayTiming || !Enum.IsDefined(timing)) return this;
        if (timing == OverlayTiming.TrackNotice)
            return !GameModeEnabled ? this : this with
            {
                GameCapsule = GameCapsule with
                {
                    RestoreFullAfterNotice = GameCapsule.Style == GameCapsuleStyle.Full,
                    Style = GameCapsuleStyle.TrackNotice
                }
            };

        bool paused = timing == OverlayTiming.IncludePaused;
        if (!GameModeEnabled) return this with { FullscreenCapsuleKeepPaused = paused };
        var style = !TrackNoticeOnly ? GameCapsule.Style :
            GameCapsule.RestoreFullAfterNotice ? GameCapsuleStyle.Full : GameCapsuleStyle.Lyrics;
        return this with { GameCapsule = GameCapsule with { Style = style, KeepPaused = paused, RestoreFullAfterNotice = false } };
    }

    internal TaskbarExperienceSettings WithOverlayCompact(bool compact) =>
        GameModeEnabled ? this with { GameCapsule = GameCapsule with { Style = compact ? GameCapsuleStyle.Lyrics : GameCapsuleStyle.Full } }
            : this with { FullscreenCapsuleCompact = compact };

    /// <summary>全屏时暂停也保留已连接的歌曲。 / Keep a connected track visible when paused in fullscreen.</summary>
    public bool FullscreenCapsuleKeepPaused { get; init; }

    /// <summary>允许可见的全屏胶囊使用任务栏动效。 / Let the visible overlay use normal capsule motion.</summary>
    public bool FullscreenCapsuleMotion { get; init; }

    /// <summary>自动全屏胶囊只保留当前行、封面和主动开启的播控。 / Simplify only the automatic overlay to one line, artwork and opt-in transport.</summary>
    public bool FullscreenCapsuleCompact { get; init; }

    /// <summary>首次拖动前使用底部居中位置。 / Use bottom center until the first successful fullscreen drag.</summary>
    public FullscreenCapsulePosition? FullscreenPosition { get; init; }

    /// <summary>在桌面保留胶囊。 / Keep a capsule on the desktop.</summary>
    public bool FloatingCapsuleEnabled { get; init; }

    /// <summary>锁定桌面胶囊的拖放与边缘缩放。 / Lock desktop drag and edge resizing.</summary>
    public bool FloatingCapsuleLocked { get; init; }

    /// <summary>上次放下胶囊的显示器与相对坐标。 / Last desktop monitor and relative drop position.</summary>
    public DesktopCapsulePosition? FloatingCapsulePosition { get; init; }

    /// <summary>拖到桌面后的独立宽度。 / Preferred width of the detached capsule in DIPs.</summary>
    public int FloatingCapsuleWidth { get; init; } = DefaultFloatingCapsuleWidth;

    /// <summary>仅调整手动拖出的胶囊。 / Opacity of the manually detached capsule only.</summary>
    public int FloatingCapsuleOpacityPercent { get; init; } = 100;

    public const int MinimumFloatingCapsuleOpacityPercent = 40;
    public const int DefaultFloatingCapsuleWidth = 384;
    public const int MinimumFloatingCapsuleWidth = 280;
    public const int MaximumFloatingCapsuleWidth = 640;

    /// <summary>任务栏胶囊哑光磨砂浓度下限百分比。 / Minimum matte frosted capsule density percentage.</summary>
    public const int MinimumCapsuleFrostedIntensityPercent = 15;

    /// <summary>任务栏胶囊哑光磨砂浓度上限百分比。 / Maximum matte frosted capsule density percentage.</summary>
    public const int MaximumCapsuleFrostedIntensityPercent = 90;

    /// <summary>任务栏胶囊哑光磨砂浓度默认百分比。 / Default matte frosted capsule density percentage.</summary>
    public const int DefaultCapsuleFrostedIntensityPercent = 48;

    /// <summary>任务栏胶囊封面取色不透明度下限百分比。 / Minimum album-color capsule background opacity percentage.</summary>
    public const int MinimumCapsuleAlbumOpacityPercent = 25;

    /// <summary>任务栏胶囊封面取色不透明度上限百分比。 / Maximum album-color capsule background opacity percentage.</summary>
    public const int MaximumCapsuleAlbumOpacityPercent = 100;

    /// <summary>任务栏胶囊封面取色不透明度默认百分比。 / Default album-color capsule background opacity percentage.</summary>
    public const int DefaultCapsuleAlbumOpacityPercent = 88;

    /// <summary>任务栏胶囊自定义纯色背景默认值。 / Default hex color for the custom solid capsule background.</summary>
    public const string DefaultCapsuleSolidColorHex = "#202020";

    /// <summary>任务栏胶囊纯色不透明度下限百分比。 / Minimum solid capsule background opacity percentage.</summary>
    public const int MinimumCapsuleSolidOpacityPercent = 20;

    /// <summary>任务栏胶囊纯色不透明度上限百分比。 / Maximum solid capsule background opacity percentage.</summary>
    public const int MaximumCapsuleSolidOpacityPercent = 100;

    /// <summary>任务栏胶囊纯色不透明度默认百分比。 / Default solid capsule background opacity percentage.</summary>
    public const int DefaultCapsuleSolidOpacityPercent = 86;

    /// <summary>胶囊动效引擎模式（原版静谧或高动感多频声光剧场）。 / Motion engine mode for the taskbar capsule (original Quiet or high-energy Kinetic Stage).</summary>
    public CapsuleMotionMode CapsuleMotionMode { get; init; } = CapsuleMotionMode.Quiet;

    /// <summary>多频声光剧场的动感强度百分比（30–150%）。 / Kinetic intensity percentage for the Acoustic Kinetic Stage (30–150%).</summary>
    public int CapsuleMotionIntensityPercent { get; init; } = DefaultCapsuleMotionIntensityPercent;

    /// <summary>剧场动感强度下限百分比。 / Minimum kinetic intensity percentage.</summary>
    public const int MinimumCapsuleMotionIntensityPercent = 30;

    /// <summary>剧场动感强度上限百分比。 / Maximum kinetic intensity percentage.</summary>
    public const int MaximumCapsuleMotionIntensityPercent = 150;

    /// <summary>剧场动感强度默认百分比。 / Default kinetic intensity percentage.</summary>
    public const int DefaultCapsuleMotionIntensityPercent = 100;

    /// <summary>剧场动感强度滑杆步进百分比。 / Slider step in percent for kinetic intensity.</summary>
    public const int CapsuleMotionIntensityStepPercent = 10;

    /// <summary>
    /// 静置层与悬停层是否提供进入完整层的入口。关闭后静置层文字区顶部那条细杠不再绘制、也不再可点，
    /// 悬停层的完整层按钮同时隐藏；完整层本身与其它入口（托盘、菜单）不受影响。
    /// Whether the rest and hover layers offer an entry into the full layer. Turning it off stops drawing and hit-testing the thin
    /// bar above the rest-layer text and hides the hover layer's full-layer button; the full layer itself and other entries
    /// (tray, menus) stay as they are.
    /// </summary>
    public bool FullPanelEntryVisible { get; init; } = true;

    /// <summary>悬停层中各项控制的显隐设置。 / Visibility settings for individual hover-layer controls.</summary>
    public TaskbarHoverControlsSettings HoverControls { get; init; } = TaskbarHoverControlsSettings.Default;

    /// <summary>
    /// 静置层是否显示输出设备按钮。默认关闭：它与悬停层里的同名按钮是同一件事的两种入口，
    /// 常驻一个按钮会占掉媒体文字的位置，因此由用户显式打开。
    /// Whether the rest layer shows the output-device button. Off by default: it is one of two entries for the same thing as the
    /// hover-layer button, and a permanently visible button takes room from the media text, so the user turns it on explicitly.
    /// </summary>
    public bool OutputDeviceVisible { get; init; }

    /// <summary>静置层是否显示音量按钮。默认关闭，理由同 <see cref="OutputDeviceVisible"/>。/ Whether the rest layer shows the volume button. Off by default, for the same reason as <see cref="OutputDeviceVisible"/>.</summary>
    public bool VolumeVisible { get; init; }

    /// <summary>
    /// 横向胶囊从左到右的完整顺序。旧版只保存封面和文字之后的部件。
    /// The horizontal capsule's full reading order. Older versions only saved the controls after artwork and text.
    ///
    /// 列表里没有出现的已知组件由 <c>TaskbarRestLayoutPolicy.ResolveOrder</c> 按默认顺序补在后面，因此旧设置文件不会
    /// 因为新版本多了一个组件而把它丢掉；用户给定的相对顺序 MUST NOT 被重排。
    /// A known component missing from the list is appended in the default order by <c>TaskbarRestLayoutPolicy.ResolveOrder</c>, so an older
    /// settings file never loses a component a newer version added; the relative order the user gave MUST NOT be rearranged.
    /// </summary>
    public IReadOnlyList<TaskbarRestComponent>? RestComponentOrder { get; init; }

    /// <summary>
    /// 没有媒体（没有 SMTC 来源）时仍然留在任务栏上的静置层组件。这个行为没有开关：没有媒体时媒体栏本来就没有内容可显示，
    /// 保留哪几个组件是这一份列表唯一的答案。
    /// The rest-layer components that stay on the taskbar while there is no media (no SMTC source). There is no switch for this behaviour:
    /// without media the bar has nothing to show anyway, and which components remain is the only question this list answers.
    ///
    /// 三种取值 MUST 可区分：<see langword="null"/> = 从未配置（用 <c>TaskbarRestLayoutPolicy.DefaultIdleComponents</c>，
    /// 即快速启动小音符）；空列表 = 用户关掉了全部（整条媒体栏隐藏）；非空列表 = 只保留列出的组件。
    /// The three values MUST stay distinguishable: null means never configured (the default is
    /// <c>TaskbarRestLayoutPolicy.DefaultIdleComponents</c>, the quick-launch note), an empty list means the user turned everything off (which
    /// hides the whole bar), and a non-empty list keeps exactly those components.
    /// </summary>
    public IReadOnlyList<TaskbarRestComponent>? IdleComponents { get; init; }

    /// <summary>
    /// 静置层媒体文字（标题、歌手、歌词）的字号缩放百分比。
    /// Font-size scale percentage for rest-layer media text: title, artist, and lyrics.
    /// </summary>
    public int MediaFontSizePercent { get; init; } = 100;

    /// <summary>组件间距的持久化安全下限。/ Persistence-safe lower bound for component spacing.</summary>
    public const double MinimumComponentSpacingDip = 4;

    /// <summary>组件间距的持久化安全上限。/ Persistence-safe upper bound for component spacing.</summary>
    public const double MaximumComponentSpacingDip = 32;

    /// <summary>静置层媒体文字字号缩放的持久化安全下限。/ Persistence-safe lower bound for the rest-layer media font-size scale.</summary>
    public const int MinimumMediaFontSizePercent = 80;

    /// <summary>
    /// 胶囊文字最大目标字号，绘制时按可用空间适配。 / Maximum requested text scale, fitted to the available capsule.
    /// </summary>
    public const int MaximumMediaFontSizePercent = 300;

    /// <summary>固定长度设置的持久化安全下限。 / Persistence-safe lower bound for the fixed-length setting.</summary>
    public const double MinimumStoredFixedLengthDip = 120;

    /// <summary>固定长度设置的持久化安全上限；运行时仍按任务栏可用区间夹取。 / Persistence-safe upper bound; runtime still clamps to the taskbar's available range.</summary>
    public const double MaximumStoredFixedLengthDip = 4096;

    public static TaskbarExperienceSettings Default { get; } = new(
        false,
        true,
        TaskbarInformationDensity.Balanced,
        TaskbarContentLayout.CompactInline,
        TaskbarFullPanelSettings.Default,
        TaskbarLengthMode.FollowContent,
        285)
    {
        ComponentSpacingDip = 5,
        PerformanceVisible = false,
        RhythmModeEnabled = true,
        CapsuleMotionMode = CapsuleMotionMode.KineticStage,
        FullPanelEntryVisible = false,
        MediaFontSizePercent = 125
    };

    public TaskbarExperienceSettings Normalize()
    {
        var defaults = Default;
        return this with
        {
            Density = Enum.IsDefined(Density) ? Density : defaults.Density,
            ContentLayout = Enum.IsDefined(ContentLayout) ? ContentLayout : defaults.ContentLayout,
            MediaTextAlignment = Enum.IsDefined(MediaTextAlignment) ? MediaTextAlignment : defaults.MediaTextAlignment,
            FullPanel = FullPanel.Normalize(),
            LengthMode = Enum.IsDefined(LengthMode) ? LengthMode : defaults.LengthMode,
            FixedLengthDip = double.IsFinite(FixedLengthDip) && FixedLengthDip >= MinimumStoredFixedLengthDip
                ? Math.Clamp(FixedLengthDip, MinimumStoredFixedLengthDip, MaximumStoredFixedLengthDip)
                : defaults.FixedLengthDip,
            ComponentSpacingDip = double.IsFinite(ComponentSpacingDip)
                ? Math.Clamp(ComponentSpacingDip, MinimumComponentSpacingDip, MaximumComponentSpacingDip)
                : defaults.ComponentSpacingDip,
            PerformanceVisible = false,
            FloatingCapsulePosition = FloatingCapsulePosition is { X: >= 0 and <= 1, Y: >= 0 and <= 1, DeviceId.Length: > 0 and <= 128 }
                ? FloatingCapsulePosition : null,
            GameCapsule = Enum.IsDefined(GameCapsule.Style) ? GameCapsule : default,
            GameCapsulePosition = GameCapsulePosition is null or { X: >= 0 and <= 1, Y: >= 0 and <= 1 }
                ? GameCapsulePosition : new(1, 0),
            FullscreenPosition = FullscreenPosition is { X: >= 0 and <= 1, Y: >= 0 and <= 1 } ? FullscreenPosition : null,
            // schema 7 及更早的设置文件没有该字段，反序列化得到 0；0 与任何合法值都不同，因此回退到默认值。
            // Settings files up to schema 7 lack this field and deserialize it as 0; 0 is outside every legal value, so it
            // falls back to the default instead of being clamped to the minimum.
            FloatingCapsuleOpacityPercent = FloatingCapsuleOpacityPercent <= 0
                ? 100
                : Math.Clamp(FloatingCapsuleOpacityPercent, MinimumFloatingCapsuleOpacityPercent, 100),
            FloatingCapsuleWidth = FloatingCapsuleWidth <= 0
                ? DefaultFloatingCapsuleWidth
                : Math.Clamp(FloatingCapsuleWidth, MinimumFloatingCapsuleWidth, MaximumFloatingCapsuleWidth),
            MediaFontSizePercent = MediaFontSizePercent <= 0
                ? defaults.MediaFontSizePercent
                : Math.Clamp(MediaFontSizePercent, MinimumMediaFontSizePercent, MaximumMediaFontSizePercent),
            CapsuleArtworkScalePercent = CapsuleArtworkScalePercent <= 0 ? 100 : Math.Clamp(CapsuleArtworkScalePercent, 60, 120),
            RestComponentOrder = NormalizeComponentList(RestComponentOrder),
            IdleComponents = NormalizeComponentList(IdleComponents),
            InkMode = Enum.IsDefined(InkMode) ? InkMode : defaults.InkMode,
            InkHex = Classes.Utils.ColorHex.TryParse(InkHex, out var ink) ? Classes.Utils.ColorHex.Format(ink) : defaults.InkHex,
            Shape = Enum.IsDefined(Shape) ? Shape : defaults.Shape,
            ShapeRadius = double.IsFinite(ShapeRadius) ? Math.Clamp(ShapeRadius, 0, 24) : defaults.ShapeRadius,
            CapsuleBackgroundMode = Enum.IsDefined(CapsuleBackgroundMode) ? CapsuleBackgroundMode : defaults.CapsuleBackgroundMode,
            CapsuleFrostedIntensityPercent = CapsuleFrostedIntensityPercent <= 0
                ? DefaultCapsuleFrostedIntensityPercent
                : Math.Clamp(CapsuleFrostedIntensityPercent, MinimumCapsuleFrostedIntensityPercent, MaximumCapsuleFrostedIntensityPercent),
            CapsuleAlbumOpacityPercent = CapsuleAlbumOpacityPercent <= 0
                ? DefaultCapsuleAlbumOpacityPercent
                : Math.Clamp(CapsuleAlbumOpacityPercent, MinimumCapsuleAlbumOpacityPercent, MaximumCapsuleAlbumOpacityPercent),
            CapsuleSolidColor = Classes.Utils.ColorHex.TryParse(CapsuleSolidColor, out var capsuleSolid)
                ? Classes.Utils.ColorHex.Format(capsuleSolid)
                : DefaultCapsuleSolidColorHex,
            CapsuleSolidOpacityPercent = CapsuleSolidOpacityPercent <= 0
                ? DefaultCapsuleSolidOpacityPercent
                : Math.Clamp(CapsuleSolidOpacityPercent, MinimumCapsuleSolidOpacityPercent, MaximumCapsuleSolidOpacityPercent),
            CapsuleMotionMode = Enum.IsDefined(CapsuleMotionMode) ? CapsuleMotionMode : defaults.CapsuleMotionMode,
            CapsuleMotionIntensityPercent = NormalizeCapsuleMotionIntensityPercent(CapsuleMotionIntensityPercent)
        };
    }

    private static int NormalizeCapsuleMotionIntensityPercent(int value)
    {
        if (value <= 0)
        {
            return DefaultCapsuleMotionIntensityPercent;
        }

        var clamped = Math.Clamp(value, MinimumCapsuleMotionIntensityPercent, MaximumCapsuleMotionIntensityPercent);
        var snapped = (int)(Math.Round(clamped / (double)CapsuleMotionIntensityStepPercent, MidpointRounding.AwayFromZero) * CapsuleMotionIntensityStepPercent);
        return Math.Clamp(snapped, MinimumCapsuleMotionIntensityPercent, MaximumCapsuleMotionIntensityPercent);
    }

    /// <summary>
    /// 归一化一个组件列表：丢掉未定义的成员与重复项，其余顺序原样保留；<see langword="null"/> 保持为 <see langword="null"/>
    /// （"从未配置"因此不会被写成空列表）。
    /// Normalizes a component list: undefined members and duplicates are dropped while the remaining order is kept exactly as given;
    /// <see langword="null"/> stays <see langword="null"/>, so "never configured" is never rewritten as an empty list.
    /// </summary>
    private static IReadOnlyList<TaskbarRestComponent>? NormalizeComponentList(IReadOnlyList<TaskbarRestComponent>? components)
    {
        if (components is null)
        {
            return null;
        }

        if (components.Count == 0)
        {
            return [];
        }

        var result = new List<TaskbarRestComponent>(components.Count);
        foreach (var component in components)
        {
            // V1.1 已移除任务栏性能监测组件，自动剔除旧配置文件中的 Performance 条目，同时保留其它自定义顺序与空列表语义。
            // The taskbar performance monitor is retired in V1.1; strip legacy Performance entries while preserving other custom order and empty-list semantics.
            if (Enum.IsDefined(component) && component != TaskbarRestComponent.Performance && !result.Contains(component))
            {
                result.Add(component);
            }
        }

        return result;
    }
}

/// <summary>任务栏播放器和托盘图标共用的点击与滚轮绑定。 / Click and wheel bindings shared by the taskbar player and tray icon.</summary>
[method: JsonConstructor]
public readonly record struct GlobalInteractionSettings(
    PlayerClickAction ArtworkClickAction,
    PlayerClickAction TextClickAction,
    WheelAction PrimaryWheelAction,
    InteractionModifier Modifier,
    WheelAction ChordWheelAction,
    TrayClickAction TrayClickAction,
    TrayWheelBehavior TrayPrimaryWheelAction,
    TrayWheelBehavior TrayChordWheelAction,
    // 布尔取"禁用"方向并缺省 false：旧设置文件里没有这个字段，STJ 对缺失成员用 default(false)
    // ——若字段语义是"启用"，老用户会被静默关掉提示；取"禁用"则缺省即保持升级前行为。
    // The boolean points the "disabled" way and defaults to false: old settings files lack the field and
    // STJ fills missing members with default(false) — with "enabled" semantics that would silently turn
    // the hints off for existing users; "disabled" semantics keep the pre-feature behaviour.
    bool DisableWheelHints)
{
    /// <summary>仅隐藏托盘悬停时的曲目信息。旧配置默认显示。 / Hide track details only on tray hover. Existing profiles keep the preview.</summary>
    public bool HideTrayTrackPreview { get; init; }
    public bool HideCapsuleTrackPreview { get; init; }
    public bool HideTaskbarWhenFloating { get; init; }
    public bool AvoidPointerOnDesktop { get; init; }
    public bool DesktopCardPositionLocked { get; init; }
    public bool DesktopCardClickThrough { get; init; }
    public bool FocusKeepScreenOn { get; init; }
    public bool UseMenuOnShiftRightClick { get; init; }

    // Use the primary constructor when loading old profiles. The zero value of PlayerClickAction
    // is play/pause and must never turn previously inert gaps into playback controls.
    public bool WholeCapsuleClick { get; init; }
    public PlayerClickAction CapsuleAction { get; init; } = PlayerClickAction.OpenFullPanel;
    public PlayerClickAction GapAction { get; init; } = PlayerClickAction.Disabled;
    public PlayerClickAction SpectrumAction { get; init; } = PlayerClickAction.Disabled;
    public bool OpenPlayerOnCoverClick { get; init; }
    public bool CloseOnSecondClick { get; init; } = true;

    public static GlobalInteractionSettings Default { get; } = new(
        PlayerClickAction.OpenFullPanel,
        PlayerClickAction.OpenFullPanel,
        WheelAction.CurrentApplicationVolume,
        InteractionModifier.Shift,
        WheelAction.PreviousNext,
        TrayClickAction.OpenAudioControl,
        TrayWheelBehavior.AdjustVolume,
        TrayWheelBehavior.SwitchOutputDevice,
        DisableWheelHints: false);

    public GlobalInteractionSettings Normalize()
    {
        var defaults = Default;
        return this with
        {
            ArtworkClickAction = Enum.IsDefined(ArtworkClickAction) ? ArtworkClickAction : defaults.ArtworkClickAction,
            TextClickAction = Enum.IsDefined(TextClickAction) ? TextClickAction : defaults.TextClickAction,
            CapsuleAction = Enum.IsDefined(CapsuleAction) ? CapsuleAction : defaults.CapsuleAction,
            GapAction = Enum.IsDefined(GapAction) ? GapAction : defaults.GapAction,
            SpectrumAction = Enum.IsDefined(SpectrumAction) ? SpectrumAction : defaults.SpectrumAction,
            PrimaryWheelAction = Enum.IsDefined(PrimaryWheelAction) ? PrimaryWheelAction : defaults.PrimaryWheelAction,
            Modifier = Enum.IsDefined(Modifier) ? Modifier : defaults.Modifier,
            ChordWheelAction = Enum.IsDefined(ChordWheelAction) ? ChordWheelAction : defaults.ChordWheelAction,
            TrayClickAction = TrayClickAction is TrayClickAction.OpenAudioControl
                or TrayClickAction.OpenSettings
                or TrayClickAction.OpenContextMenu
                or TrayClickAction.OpenOutputDeviceMenu
                or TrayClickAction.OpenCurrentAppVolumeMenu
                or TrayClickAction.Disabled
                ? TrayClickAction
                : defaults.TrayClickAction,
            TrayPrimaryWheelAction = NormalizeTrayWheelAction(TrayPrimaryWheelAction, defaults.TrayPrimaryWheelAction),
            TrayChordWheelAction = NormalizeTrayWheelAction(TrayChordWheelAction, defaults.TrayChordWheelAction)
        };
    }

    private static TrayWheelBehavior NormalizeTrayWheelAction(TrayWheelBehavior action, TrayWheelBehavior fallback) =>
        action is TrayWheelBehavior.AdjustVolume or TrayWheelBehavior.SwitchOutputDevice or TrayWheelBehavior.Disabled ? action : fallback;
}

/// <summary>一个显示模式的基础表面外观。 / Basic surface appearance for one display mode.</summary>
public readonly record struct ModeSurfaceSettings(
    PlayerSurfaceStyle Style,
    int BackgroundOpacityPercent,
    double CornerRadiusDip)
{
    public static ModeSurfaceSettings Default { get; } = new(PlayerSurfaceStyle.Automatic, 65, 10);

    /// <summary>任务栏胶囊的默认表面外观（65% 不透明度、10 DIP 圆角）。 / Default surface appearance for the taskbar capsule (65% opacity, 10 DIP corner radius).</summary>
    public static ModeSurfaceSettings TaskbarDefault { get; } = new(PlayerSurfaceStyle.Automatic, 65, 10);

    /// <summary>灵动岛的默认表面外观（70% 不透明度、12 DIP 圆角）。 / Default surface appearance for Dynamic Island (70% opacity, 12 DIP corner radius).</summary>
    public static ModeSurfaceSettings DynamicIslandDefault { get; } = new(PlayerSurfaceStyle.Automatic, 70, 12);

    public ModeSurfaceSettings Normalize()
    {
        var defaults = Default;
        return this with
        {
            Style = Enum.IsDefined(Style) ? Style : defaults.Style,
            BackgroundOpacityPercent = Math.Clamp(BackgroundOpacityPercent, 0, 100),
            CornerRadiusDip = double.IsFinite(CornerRadiusDip)
                ? Math.Clamp(CornerRadiusDip, 0, 24)
                : defaults.CornerRadiusDip
        };
    }
}
