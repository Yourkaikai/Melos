using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Lyrics;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace AFMediaBar.Classes.Settings;

/// <summary>任务栏位置（枚举值 0..2 保持持久化兼容，Auto = 3 自动按任务栏对齐选择左右端）。 / Taskbar placement (0..2 keep persistence compatibility; Auto = 3 adapts to taskbar alignment).</summary>
public enum TaskbarBarPosition { Start = 0, Center = 1, End = 2, Auto = 3 }

/// <summary>单屏胶囊停靠与逻辑边距。/ Per-monitor dock anchor with a scale-independent inset.</summary>
public sealed record MonitorDockPlacement(string DeviceId, TaskbarBarPosition Position, double PaddingDip, double? SlotCenter);

/// <summary>布局方向模式。 / Layout orientation mode.</summary>
public enum LayoutOrientationMode { Auto = 0, Horizontal = 1, Vertical = 2 }
/// <summary>用户明确选择的胶囊形态。 / Explicit capsule placement, independent of legacy window hints.</summary>
public enum CapsuleHost { Taskbar, Island, Ball }
/// <summary>灵动岛背景模式。 / Dynamic-island background mode.</summary>
public enum DynamicIslandBackgroundMode { SystemTheme = 0, Transparent = 1 }
/// <summary>托盘滚轮行为。 / Tray-wheel behavior.</summary>
public enum TrayWheelBehavior { AdjustVolume = 0, SwitchOutputDevice = 1, Disabled = 2 }
/// <summary>双行歌词第二行模式。 / Secondary lyric-line mode.</summary>
public enum LyricsSecondaryLineMode
{
    /// <summary>显示下一句歌词。/ Show the next lyric line.</summary>
    NextLine = 0,

    /// <summary>显示当前句翻译。/ Show the translation of the active line.</summary>
    Translation = 1,

    /// <summary>显示当前句音译（如粤拼、罗马字）。成员值参与序列化，因此只能追加。
    /// Show the romanization of the active line (Cantonese jyutping, romanized Japanese, and so on). Member values take part in
    /// serialization, so this may only be appended.</summary>
    Romanization = 2
}

/// <summary>歌词语言显示模式：双语同显、仅原语言或优先显示中文翻译。 / Lyric language display mode: bilingual, original only, or translation-first.</summary>
public enum LyricsLanguageMode
{
    /// <summary>双语同显：主行原语言 + 副行译文/音译。 / Bilingual: original text on primary line plus translation/romanization sub-line.</summary>
    Bilingual = 0,

    /// <summary>仅原语言：隐藏展开卡片的译文副行，保持紧凑单语排版。 / Original only: hides translation sub-lines on the expanded card.</summary>
    OriginalOnly = 1,

    /// <summary>仅任务栏胶囊优先显示译文，缺少译文时显示原文。卡片与灵动岛保留双语。 / The taskbar capsule prefers translations and falls back to the original. Cards and the island stay bilingual.</summary>
    TranslationFirst = 2
}

/// <summary>应用全部用户设置，并在属性直接修改时发布变更。 / All user settings; direct mutations publish changes.</summary>
public sealed class AppSettings : INotifyPropertyChanged
{
    private AppearanceSettings _appearance = AppearanceSettings.Default;
    private TrayWheelBehavior _trayWheelBehavior = TrayWheelBehavior.AdjustVolume;
    private bool _lyricsEnabled = true;
    private bool _twoLineLyricsEnabled;
    private bool _capsuleNextLinePreviewEnabled = true;
    private LyricsLanguageMode _lyricsLanguageMode = LyricsLanguageMode.Bilingual;
    /// <summary>
    /// 双行歌词第二行的**来源顺序**：列表顺序即优先级（默认 翻译 → 音译 → 下一句），未列出的来源不会被使用。
    /// Source order of the second lyric line: the list order is the priority (translation, romanization, next line by default) and a source
    /// missing from the list is never used.
    /// </summary>
    private LyricsSecondaryLineSettings _lyricsSecondaryLine = LyricsSecondaryLineSettings.Default;
    private bool _taskbarBarEnabled = true;
    private IReadOnlyList<string>? _taskbarTargetMonitorDeviceIds;
    private string? _taskbarTargetMonitorDeviceId;
    private TaskbarBarPosition _position = TaskbarBarPosition.Auto;
    private bool _taskbarBarBackgroundBlur = true;
    private int _taskbarBarManualPadding;
    private double? _taskbarBarSlotCenter;
    private WindowMode _windowMode = WindowMode.Taskbar;
    private CapsuleHost _capsuleHost;
    private LayoutOrientationMode _layoutOrientationMode = LayoutOrientationMode.Auto;
    private double _layoutLengthScalePercent = 100;
    private double _layoutThicknessScalePercent = 100;
    private DynamicIslandBackgroundMode _dynamicIslandBackgroundMode = DynamicIslandBackgroundMode.SystemTheme;
    private double _taskbarBarCrossAxisOffsetDip;
    private bool _taskbarBarAvoidIcons = true;
    private bool _taskbarBarPositionLocked;
    private double? _dynamicIslandLeft;
    private double? _dynamicIslandTop;
    private DynamicIslandEdge _dynamicIslandEdge = DynamicIslandEdge.Top;
    private bool _dynamicIslandEdgeDocked = true;
    private TaskbarExperienceSettings _taskbarExperience = TaskbarExperienceSettings.Default;
    private FullPanelPresentationSettings _fullPanelPresentation = FullPanelPresentationSettings.Default;
    private DesktopCardSettings _desktopCard = DesktopCardSettings.Default;
    private GlobalInteractionSettings _interaction = GlobalInteractionSettings.Default;
    private ModeSurfaceSettings _taskbarSurface = ModeSurfaceSettings.TaskbarDefault;
    private ModeSurfaceSettings _dynamicIslandSurface = ModeSurfaceSettings.DynamicIslandDefault;
    private LyricsTextAlignment _lyricsTextAlignment = LyricsTextAlignment.Left;
    private bool _lyricsSyllableHighlightEnabled = true;
    private int _lyricsUnsungOpacityPercent = LyricsUnsungOpacity.DefaultPercent;
    private bool _lyricsInfoLineFilterEnabled = true;
    private LyricsMatchStrictness _lyricsMatchStrictness = LyricsMatchStrictness.Balanced;
    private IReadOnlyList<string> _lyricsFolders = [];
    private SpwLyricsSettings _spwLyrics = SpwLyricsSettings.Default;
    private bool _preferEmbeddedLyrics;
    private LyricsSourceSettings _lyricsSource = LyricsSourceSettings.Default;
    private ImmutableList<SongLyricsChoice> _songLyricsChoices = [];
    private ImmutableDictionary<string, int> _lyricTimingOffsets = ImmutableDictionary<string, int>.Empty;
    private ImmutableDictionary<string, int> _playerLyricTimingOffsets = ImmutableDictionary<string, int>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase);
    private ArtistSeparatorSettings _lyricsArtistSeparators = ArtistSeparatorSettings.Default;
    private TrackChangeNotificationSettings _trackChangeNotification = TrackChangeNotificationSettings.Default;
    private SmtcSourceFilterSettings _smtcSourceFilter = SmtcSourceFilterSettings.Default;
    private QuickLaunchSettings _quickLaunch = QuickLaunchSettings.Default;
    private SpectrumComponentSettings _spectrumComponent = SpectrumComponentSettings.Default;
    private PerformanceComponentSettings _performanceComponent = PerformanceComponentSettings.Default;
    private UpdateSettings _update = UpdateSettings.Default;
    private QQMusicFavoriteSettings _qqMusicFavorite = QQMusicFavoriteSettings.Default;
    private NetEaseFavoriteSettings _netEaseFavorite = NetEaseFavoriteSettings.Default;
    private bool _launchAtStartup = true;
    private InterfaceLanguage _interfaceLanguage = InterfaceLanguage.System;
    private PerformanceTierPreference _performanceMode = PerformanceTierPreference.Auto;
    private bool _useSoftwareRendering;
    private bool _useIndependentTaskbar;

    public AppearanceSettings Appearance
    {
        get => _appearance;
        set
        {
            var next = value.Normalize();
            // Keep an already accepted selection if the family was uninstalled while
            // Melos was running. ActivePlayerFont still filters it out of WPF and CSS.
            if (next.CustomPlayerFont.Length == 0 && !string.IsNullOrEmpty(_appearance.CustomPlayerFont) &&
                value.CustomPlayerFont == _appearance.CustomPlayerFont)
                next = next with { CustomPlayerFont = value.CustomPlayerFont };
            Set(ref _appearance, next);
        }
    }
    public TrayWheelBehavior TrayWheelBehavior { get => _trayWheelBehavior; set => Set(ref _trayWheelBehavior, value); }
    public bool LyricsEnabled { get => _lyricsEnabled; set => Set(ref _lyricsEnabled, value); }
    public bool TwoLineLyricsEnabled { get => _twoLineLyricsEnabled; set => Set(ref _twoLineLyricsEnabled, value); }
    /// <summary>是否在任务栏横向胶囊当前句末尾以浅色小字预告下一句歌词。 / Whether the horizontal taskbar capsule appends a dimmed inline preview of the next lyric line.</summary>
    public bool CapsuleNextLinePreviewEnabled { get => _capsuleNextLinePreviewEnabled; set => Set(ref _capsuleNextLinePreviewEnabled, value); }
    /// <summary>歌词语言显示模式（双语同显 / 仅原文 / 优先中文翻译）。 / Lyric language display mode (bilingual, original only, or translation-first).</summary>
    public LyricsLanguageMode LyricsLanguageMode { get => _lyricsLanguageMode; set => Set(ref _lyricsLanguageMode, value); }
    public LyricsSecondaryLineSettings LyricsSecondaryLine { get => _lyricsSecondaryLine; set => Set(ref _lyricsSecondaryLine, value.Normalize()); }
    public bool TaskbarBarEnabled { get => _taskbarBarEnabled; set => Set(ref _taskbarBarEnabled, value); }
    /// <summary>
    /// 任务栏媒体栏的显式显示器集合。空集合表示使用主显示器回退；列表保留暂时断开的目标，以便重连后自动恢复。
    /// Explicit monitor set for taskbar media bars. An empty set falls back to the primary monitor; temporarily disconnected targets remain so they
    /// can return automatically after reconnecting.
    /// </summary>
    public IReadOnlyList<string>? TaskbarTargetMonitorDeviceIds
    {
        get => _taskbarTargetMonitorDeviceIds;
        set => Set(ref _taskbarTargetMonitorDeviceIds, NormalizeMonitorDeviceIds(value));
    }

    /// <summary>
    /// 旧版单目标字段，仅用于读取已有设置；新写入统一使用 <see cref="TaskbarTargetMonitorDeviceIds"/>。
    /// Legacy single-target field retained only for loading existing settings; new writes use <see cref="TaskbarTargetMonitorDeviceIds"/>.
    /// </summary>
    public string? TaskbarTargetMonitorDeviceId
    {
        get => _taskbarTargetMonitorDeviceId;
        set => Set(ref _taskbarTargetMonitorDeviceId, string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    }
    // These three persisted fields describe one choice. Restore and reconcile them together,
    // even when one of the values is identical to the temporary startup default.
    internal (TaskbarBarPosition Position, int ManualPadding, double? SlotCenter) TaskbarDock
    {
        get => (Position, TaskbarBarManualPadding, TaskbarBarSlotCenter);
        set
        {
            MonitorDocks = [];
            (Position, TaskbarBarManualPadding, TaskbarBarSlotCenter) = value;
        }
    }

    private IReadOnlyList<MonitorDockPlacement> _monitorDocks = [];
    public IReadOnlyList<MonitorDockPlacement> MonitorDocks
    {
        get => _monitorDocks;
        set
        {
            var valid = (value ?? []).Where(p => p != null && !string.IsNullOrWhiteSpace(p.DeviceId) &&
                    Enum.IsDefined(p.Position) && p.PaddingDip is >= -65536 and <= 65536 &&
                    (p.SlotCenter is null or > 0 and < 1))
                .DistinctBy(p => p.DeviceId, StringComparer.OrdinalIgnoreCase).Take(16).ToArray();
            if (!_monitorDocks.SequenceEqual(valid)) Set(ref _monitorDocks, valid);
        }
    }

    internal (TaskbarBarPosition Position, int ManualPadding, double? SlotCenter) DockFor(string deviceId, double dpi)
    {
        var dock = MonitorDocks.FirstOrDefault(p => StringComparer.OrdinalIgnoreCase.Equals(p.DeviceId, deviceId));
        return dock is null ? TaskbarDock : (dock.Position, (int)Math.Round(dock.PaddingDip * dpi), dock.SlotCenter);
    }

    internal void RememberDock(string deviceId, double dpi, TaskbarBarPosition position, int pixels, double? center)
    {
        if (string.IsNullOrWhiteSpace(deviceId) || !double.IsFinite(dpi) || dpi <= 0) return;
        MonitorDocks = [new(deviceId, position, pixels / dpi, center), .. MonitorDocks];
    }

    public TaskbarBarPosition Position { get => _position; set => Set(ref _position, value); }
    public bool TaskbarBarBackgroundBlur { get => _taskbarBarBackgroundBlur; set => Set(ref _taskbarBarBackgroundBlur, value); }
    /// <summary>
    /// 仅记录手动拖入的中间空位中心在任务栏上的相对位置。重新探测后仍须确认空位可用。
    /// Relative center of a manually selected interior gap. Never overrides measured free space.
    /// </summary>
    public double? TaskbarBarSlotCenter
    {
        get => _taskbarBarSlotCenter;
        set => Set(ref _taskbarBarSlotCenter, value is > 0 and < 1 ? value : null);
    }
    public int TaskbarBarManualPadding { get => _taskbarBarManualPadding; set => Set(ref _taskbarBarManualPadding, value); }
    public WindowMode WindowMode { get => _windowMode; set => Set(ref _windowMode, value); }
    public CapsuleHost CapsulePlacement
    {
        get => _capsuleHost;
        set
        {
            if (!Enum.IsDefined(value)) value = CapsuleHost.Taskbar;
            WindowMode = value == CapsuleHost.Taskbar ? WindowMode.Taskbar : WindowMode.DynamicIsland;
            Set(ref _capsuleHost, value);
        }
    }
    public LayoutOrientationMode LayoutOrientationMode { get => _layoutOrientationMode; set => Set(ref _layoutOrientationMode, value); }
    public double LayoutLengthScalePercent { get => _layoutLengthScalePercent; set => Set(ref _layoutLengthScalePercent, value); }
    public double LayoutThicknessScalePercent { get => _layoutThicknessScalePercent; set => Set(ref _layoutThicknessScalePercent, value); }
    public DynamicIslandBackgroundMode DynamicIslandBackgroundMode { get => _dynamicIslandBackgroundMode; set => Set(ref _dynamicIslandBackgroundMode, value); }
    public double TaskbarBarCrossAxisOffsetDip { get => _taskbarBarCrossAxisOffsetDip; set => Set(ref _taskbarBarCrossAxisOffsetDip, value); }
    public bool TaskbarBarAvoidIcons { get => _taskbarBarAvoidIcons; set => Set(ref _taskbarBarAvoidIcons, value); }
    public bool TaskbarBarPositionLocked { get => _taskbarBarPositionLocked; set => Set(ref _taskbarBarPositionLocked, value); }
    public double? DynamicIslandLeft { get => _dynamicIslandLeft; set => Set(ref _dynamicIslandLeft, value); }
    public double? DynamicIslandTop { get => _dynamicIslandTop; set => Set(ref _dynamicIslandTop, value); }
    public DynamicIslandEdge DynamicIslandEdge { get => _dynamicIslandEdge; set => Set(ref _dynamicIslandEdge, value); }
    public bool DynamicIslandEdgeDocked { get => _dynamicIslandEdgeDocked; set => Set(ref _dynamicIslandEdgeDocked, value); }
    public TaskbarExperienceSettings TaskbarExperience { get => _taskbarExperience; set => Set(ref _taskbarExperience, value.Normalize()); }
    public FullPanelPresentationSettings FullPanelPresentation { get => _fullPanelPresentation; set => Set(ref _fullPanelPresentation, value.Normalize()); }
    /// <summary>独立桌面音乐卡片设置（开关状态、置顶、停放坐标与歌词显隐）。 / Standalone desktop music card settings (open state, topmost pinning, saved position, and lyrics visibility).</summary>
    public DesktopCardSettings DesktopCard { get => _desktopCard; set => Set(ref _desktopCard, (value ?? DesktopCardSettings.Default).Normalize()); }
    public GlobalInteractionSettings Interaction { get => _interaction; set => Set(ref _interaction, value.Normalize()); }
    public ModeSurfaceSettings TaskbarSurface { get => _taskbarSurface; set => Set(ref _taskbarSurface, value.Normalize()); }
    public ModeSurfaceSettings DynamicIslandSurface { get => _dynamicIslandSurface; set => Set(ref _dynamicIslandSurface, value.Normalize()); }
    public LyricsTextAlignment LyricsTextAlignment { get => _lyricsTextAlignment; set => Set(ref _lyricsTextAlignment, value); }

    /// <summary>是否启用逐字擦亮（有音节时间轴时当前行随播放亮起）。/ Whether syllable highlighting is enabled.</summary>
    public bool LyricsSyllableHighlightEnabled { get => _lyricsSyllableHighlightEnabled; set => Set(ref _lyricsSyllableHighlightEnabled, value); }

    /// <summary>启用逐字擦亮时底色层（未唱部分）的不透明度百分比。/ Opacity percentage of the base (unsung) layer while highlighting is on.</summary>
    public int LyricsUnsungOpacityPercent { get => _lyricsUnsungOpacityPercent; set => Set(ref _lyricsUnsungOpacityPercent, value); }

    /// <summary>是否丢弃作者、作曲、制作等信息行。/ Whether credit lines such as writer, composer, and producer are dropped.</summary>
    public bool LyricsInfoLineFilterEnabled { get => _lyricsInfoLineFilterEnabled; set => Set(ref _lyricsInfoLineFilterEnabled, value); }

    /// <summary>搜索型歌词来源的匹配严格度。/ Match strictness for search-based lyric sources.</summary>
    public LyricsMatchStrictness LyricsMatchStrictness { get => _lyricsMatchStrictness; set => Set(ref _lyricsMatchStrictness, value); }

    internal void RefreshLyricsFolder() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LyricsFolder)));
    // Read old files and leave their first folder visible on downgrade.
    public string? LyricsFolder
    {
        get => _lyricsFolders.FirstOrDefault();
        set => SetLyricsFolders(string.IsNullOrWhiteSpace(value) ? [] : [value], nameof(LyricsFolder));
    }

    /// <summary>用户添加的本地歌词目录。/ Local lyric folders added by the user.</summary>
    public IReadOnlyList<string> LyricsFolders
    {
        get => _lyricsFolders;
        set => SetLyricsFolders(value, nameof(LyricsFolders));
    }

    private void SetLyricsFolders(IReadOnlyList<string>? paths, string name)
    {
        var next = (paths ?? []).Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(static path => System.IO.Path.TrimEndingDirectorySeparator(path.Trim().Replace('/', '\\')))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (_lyricsFolders.SequenceEqual(next, StringComparer.OrdinalIgnoreCase)) return;
        // Adding a folder must never silently extend permission to open audio files.
        if (next.Length == 0 || next.Except(_lyricsFolders, StringComparer.OrdinalIgnoreCase).Any())
            _preferEmbeddedLyrics = false;
        Set(ref _lyricsFolders, Array.AsReadOnly(next), name);
    }

    /// <summary>仅为椒盐音乐启用的本机歌词订阅。/ Local lyric subscription for Salt Player only.</summary>
    public SpwLyricsSettings SpwLyrics
    {
        get => _spwLyrics;
        set => Set(ref _spwLyrics, value.Normalize());
    }

    /// <summary>在选定目录中优先匹配音频的内嵌歌词。 / Prefer embedded lyrics in the selected folder.</summary>
    public bool PreferEmbeddedLyrics
    {
        get => _preferEmbeddedLyrics;
        set => Set(ref _preferEmbeddedLyrics, value && _lyricsFolders.Count != 0);
    }

    /// <summary>启用的歌词来源与它们的优先级顺序。/ The enabled lyric sources and their priority order.</summary>
    public LyricsSourceSettings LyricsSource { get => _lyricsSource; set => Set(ref _lyricsSource, value.Normalize()); }

    /// <summary>按最近选择排序的单曲歌词。 / Per-recording selections, most recent first.</summary>
    [AllowNull]
    public IReadOnlyList<SongLyricsChoice> SongLyricsChoices
    {
        get => _songLyricsChoices;
        set
        {
            if (ReferenceEquals(value, _songLyricsChoices)) return;
            var next = (value ?? []).Where(x => x is { Valid: true }).DistinctBy(x => x.Track)
                .Take(SongLyricsChoice.Capacity).ToImmutableList();
            if (_songLyricsChoices.Count != next.Count ||
                next.Where((choice, index) => SongLyricsChoice.Changed(_songLyricsChoices[index], choice)).Any())
                Set(ref _songLyricsChoices, next);
        }
    }

    /// <summary>
    /// 按曲目和歌词源保存的时间校准，正值表示歌词提前，单位为十分之一秒。
    /// Timing adjustments per track and lyric source, in tenths of a second. Positive values advance the lyrics.
    /// </summary>
    [AllowNull]
    public IReadOnlyDictionary<string, int> LyricTimingOffsets
    {
        get => _lyricTimingOffsets;
        set
        {
            if (ReferenceEquals(value, _lyricTimingOffsets))
                return;

            var offsets = ImmutableDictionary.CreateBuilder<string, int>();
            if (value is not null)
            {
                foreach (var (key, tenths) in value)
                {
                    if (!string.IsNullOrWhiteSpace(key) && tenths != 0)
                        offsets[key] = NormalizeTrackDelta(tenths);
                }
            }

            if (offsets.Count != _lyricTimingOffsets.Count ||
                offsets.Any(entry => !_lyricTimingOffsets.TryGetValue(entry.Key, out var tenths) || tenths != entry.Value))
                Set(ref _lyricTimingOffsets, offsets.ToImmutable());
        }
    }

    /// <summary>
    /// 按播放器/媒体来源保存的默认歌词时间校准（正值表示歌词提前，单位为十分之一秒）。当单曲没有专属校准时自动回退生效。
    /// Per-player default lyric timing adjustments in tenths of a second (positive advances lyrics). Applied whenever a track has no per-track override.
    /// </summary>
    [AllowNull]
    public IReadOnlyDictionary<string, int> PlayerLyricTimingOffsets
    {
        get => _playerLyricTimingOffsets;
        set
        {
            if (ReferenceEquals(value, _playerLyricTimingOffsets))
                return;

            var offsets = ImmutableDictionary.CreateBuilder<string, int>(StringComparer.OrdinalIgnoreCase);
            if (value is not null)
            {
                foreach (var (key, tenths) in value)
                {
                    if (!string.IsNullOrWhiteSpace(key) && tenths != 0)
                        offsets[key.Trim()] = LyricTimingAdjustment.Normalize(tenths);
                }
            }

            if (offsets.Count != _playerLyricTimingOffsets.Count ||
                offsets.Any(entry => !_playerLyricTimingOffsets.TryGetValue(entry.Key, out var tenths) || tenths != entry.Value))
                Set(ref _playerLyricTimingOffsets, offsets.ToImmutable());
        }
    }

    /// <summary>
    /// 艺术家分隔符：清洗复合歌手时的切分规则，歌词搜索与红心识别共用。改动会触发歌词缓存失效重取。
    /// Artist separators: the split rules for cleaning composite artists, shared by lyric search and the heart's track matching.
    /// A change invalidates the lyric cache so the current track refetches.
    /// </summary>
    public ArtistSeparatorSettings LyricsArtistSeparators { get => _lyricsArtistSeparators; set => Set(ref _lyricsArtistSeparators, value.Normalize()); }
    public TrackChangeNotificationSettings TrackChangeNotification
    {
        get => _trackChangeNotification;
        set => Set(ref _trackChangeNotification, value.Normalize());
    }
    public SmtcSourceFilterSettings SmtcSourceFilter { get => _smtcSourceFilter; set => Set(ref _smtcSourceFilter, value.Normalize()); }
    public QuickLaunchSettings QuickLaunch { get => _quickLaunch; set => Set(ref _quickLaunch, value.Normalize()); }
    public SpectrumComponentSettings SpectrumComponent { get => _spectrumComponent; set => Set(ref _spectrumComponent, value.Normalize()); }
    public PerformanceComponentSettings PerformanceComponent { get => _performanceComponent; set => Set(ref _performanceComponent, value.Normalize()); }

    /// <summary>更新下载器设置：自动检查、自动下载安装、已跳过版本与上次检查结果。/ Update-downloader settings: automatic checking, automatic download and install, skipped version, and the last check result.</summary>
    public UpdateSettings Update { get => _update; set => Set(ref _update, value.Normalize()); }

    /// <summary>
    /// QQ 音乐「我喜欢」设置：功能开关与账号凭据（DPAPI 密文）。凭据只在读取方解密，设置模型不持有明文。
    /// QQ Music "I like" settings: the feature toggle and the account credential (a DPAPI cipher). The credential is decrypted
    /// only at the consumer; this model never holds plaintext.
    /// </summary>
    public QQMusicFavoriteSettings QQMusicFavorite { get => _qqMusicFavorite; set => Set(ref _qqMusicFavorite, value.Normalize()); }

    /// <summary>
    /// 网易云音乐「我喜欢」设置：功能开关与账号凭据（DPAPI 密文）。未扫码时自动使用免登录客户端模式。
    /// NetEase Cloud Music "I like" settings: feature toggle and DPAPI-encrypted account credential; falls back to client mode when unsigned.
    /// </summary>
    public NetEaseFavoriteSettings NetEaseFavorite { get => _netEaseFavorite; set => Set(ref _netEaseFavorite, value.Normalize()); }

    /// <summary>
    /// 是否随 Windows 登录自动启动。默认开启：设置里存的是用户意图，注册表里的 Run 项是它的执行结果，
    /// 因此启动时会按该值核对一次登记状态。
    /// Whether the application starts with the Windows session. On by default: the settings file stores the intent while the
    /// registry Run entry is its effect, so startup reconciles the registration against this value once.
    /// </summary>
    public bool LaunchAtStartup { get => _launchAtStartup; set => Set(ref _launchAtStartup, value); }

    /// <summary>
    /// 界面语言选项。默认「跟随系统」：全新安装时不猜用户想用哪一种中文，而是按系统 UI 语言解析。
    /// 这里存的是选项本身，实际生效的语言由 <see cref="LocalizationService"/> 解析并发布。
    /// The interface-language option. "Follow the system" by default: a fresh installation does not guess which kind of
    /// Chinese the user wants but resolves it against the system UI language. What is stored here is the option itself;
    /// <see cref="LocalizationService"/> resolves and publishes the language actually in effect.
    /// </summary>
    public InterfaceLanguage InterfaceLanguage { get => _interfaceLanguage; set => Set(ref _interfaceLanguage, value); }

    /// <summary>
    /// 硬件自适应性能模式偏好。默认「自动识别」：启动时按显卡显存、内存、逻辑核心与供电状态自动分级，
    /// 也可由用户手动锁定为高性能、均衡或轻量节能。
    /// Hardware-adaptive performance mode preference. Defaults to automatic detection based on GPU VRAM, RAM, CPU cores,
    /// and power state, or can be explicitly pinned to High, Balanced, or Efficiency.
    /// </summary>
    public PerformanceTierPreference PerformanceMode { get => _performanceMode; set => Set(ref _performanceMode, value); }

    /// <summary>下次启动时让 WPF 使用软件渲染。 / Request software rendering for WPF on next launch.</summary>
    public bool UseSoftwareRendering { get => _useSoftwareRendering; set => Set(ref _useSoftwareRendering, value); }

    /// <summary>仅为回退旧版保留，当前版本始终独立停靠。 / Preserved for older versions only. All monitors now dock independently.</summary>
    public bool UseIndependentTaskbar { get => _useIndependentTaskbar; set => Set(ref _useIndependentTaskbar, value); }

    public event PropertyChangedEventHandler? PropertyChanged;

    public AppSettings Normalize()
    {
        var defaults = new AppSettings();
        var result = Clone();
        result.Appearance = result.Appearance;
        if (!Enum.IsDefined(result.TrayWheelBehavior)) result.TrayWheelBehavior = defaults.TrayWheelBehavior;
        result.LyricsSecondaryLine = result.LyricsSecondaryLine.Normalize();
        if (!Enum.IsDefined(result.LyricsLanguageMode)) result.LyricsLanguageMode = defaults.LyricsLanguageMode;
        if (!Enum.IsDefined(result.Position)) result.Position = defaults.Position;
        if (result.Position != TaskbarBarPosition.Center) result.TaskbarBarSlotCenter = null;
        // Older settings sometimes carry a dormant island WindowMode. Only a new explicit choice activates it.
        result.WindowMode = result.CapsulePlacement == CapsuleHost.Taskbar ? WindowMode.Taskbar : WindowMode.DynamicIsland;
        if (!Enum.IsDefined(result.LayoutOrientationMode)) result.LayoutOrientationMode = defaults.LayoutOrientationMode;
        if (!Enum.IsDefined(result.DynamicIslandBackgroundMode)) result.DynamicIslandBackgroundMode = defaults.DynamicIslandBackgroundMode;
        if (!Enum.IsDefined(result.DynamicIslandEdge)) result.DynamicIslandEdge = defaults.DynamicIslandEdge;
        if (!Enum.IsDefined(result.LyricsTextAlignment)) result.LyricsTextAlignment = defaults.LyricsTextAlignment;
        if (!Enum.IsDefined(result.LyricsMatchStrictness)) result.LyricsMatchStrictness = defaults.LyricsMatchStrictness;
        result.LyricsUnsungOpacityPercent = LyricsUnsungOpacity.Normalize(result.LyricsUnsungOpacityPercent);
        result.LyricsSource = result.LyricsSource.Normalize();
        result.LyricsArtistSeparators = result.LyricsArtistSeparators.Normalize();
        result.TaskbarExperience = result.TaskbarExperience.Normalize();
        result.FullPanelPresentation = result.FullPanelPresentation.Normalize();
        result.DesktopCard = (result.DesktopCard ?? DesktopCardSettings.Default).Normalize();
        result.Interaction = result.Interaction.Normalize();
        result.TaskbarSurface = result.TaskbarSurface.Normalize();
        result.DynamicIslandSurface = result.DynamicIslandSurface.Normalize();
        result.TrackChangeNotification = result.TrackChangeNotification.Normalize();
        result.SmtcSourceFilter = result.SmtcSourceFilter.Normalize();
        result.QuickLaunch = result.QuickLaunch.Normalize();
        result.SpectrumComponent = result.SpectrumComponent.Normalize();
        result.PerformanceComponent = result.PerformanceComponent.Normalize();
        result.Update = result.Update.Normalize();
        if (!Enum.IsDefined(result.InterfaceLanguage)) result.InterfaceLanguage = defaults.InterfaceLanguage;
        if (!Enum.IsDefined(result.PerformanceMode)) result.PerformanceMode = defaults.PerformanceMode;
        result.TaskbarTargetMonitorDeviceId = string.IsNullOrWhiteSpace(result.TaskbarTargetMonitorDeviceId)
            ? null
            : result.TaskbarTargetMonitorDeviceId.Trim();
        result.TaskbarTargetMonitorDeviceIds = NormalizeMonitorDeviceIds(result.TaskbarTargetMonitorDeviceIds);
        if ((result.TaskbarTargetMonitorDeviceIds?.Count ?? 0) == 0 &&
            !string.IsNullOrWhiteSpace(result.TaskbarTargetMonitorDeviceId) &&
            !TaskbarTargetPolicy.IsLegacyAllTaskbars(result.TaskbarTargetMonitorDeviceId))
        {
            result.TaskbarTargetMonitorDeviceIds = [result.TaskbarTargetMonitorDeviceId];
            result.TaskbarTargetMonitorDeviceId = null;
        }
        if (!double.IsFinite(result.LayoutLengthScalePercent)) result.LayoutLengthScalePercent = defaults.LayoutLengthScalePercent;
        if (!double.IsFinite(result.LayoutThicknessScalePercent)) result.LayoutThicknessScalePercent = defaults.LayoutThicknessScalePercent;
        if (!double.IsFinite(result.TaskbarBarCrossAxisOffsetDip)) result.TaskbarBarCrossAxisOffsetDip = defaults.TaskbarBarCrossAxisOffsetDip;
        result.LayoutLengthScalePercent = Math.Clamp(result.LayoutLengthScalePercent, 70, 125);
        result.LayoutThicknessScalePercent = Math.Clamp(result.LayoutThicknessScalePercent, 70, 125);
        result.TaskbarBarCrossAxisOffsetDip = Math.Clamp(result.TaskbarBarCrossAxisOffsetDip, -20, 20);
        // The virtual desktop extends left and above the primary monitor.
        if (result.DynamicIslandLeft is not { } x || !double.IsFinite(x) ||
            result.DynamicIslandTop is not { } y || !double.IsFinite(y))
            result.DynamicIslandLeft = result.DynamicIslandTop = null;
        return result;
    }

    internal void RestoreSavedFont(string? font)
    {
        if (_appearance.CustomPlayerFont.Length == 0 && font is { Length: > 0 and <= 128 } &&
            !string.IsNullOrWhiteSpace(font) && font.All(c => char.IsLetterOrDigit(c) || " ._-()".Contains(c)))
            _appearance = _appearance with { CustomPlayerFont = font };
    }

    public AppSettings Clone() => new()
    {
        _appearance = _appearance,
        TrayWheelBehavior = TrayWheelBehavior,
        LyricsEnabled = LyricsEnabled,
        TwoLineLyricsEnabled = TwoLineLyricsEnabled,
        CapsuleNextLinePreviewEnabled = CapsuleNextLinePreviewEnabled,
        LyricsLanguageMode = LyricsLanguageMode,
        LyricsSecondaryLine = LyricsSecondaryLine,
        TaskbarBarEnabled = TaskbarBarEnabled,
        TaskbarTargetMonitorDeviceIds = TaskbarTargetMonitorDeviceIds is null ? null : [.. TaskbarTargetMonitorDeviceIds],
        TaskbarTargetMonitorDeviceId = TaskbarTargetMonitorDeviceId,
        Position = Position,
        TaskbarBarBackgroundBlur = TaskbarBarBackgroundBlur,
        TaskbarBarSlotCenter = TaskbarBarSlotCenter,
        TaskbarBarManualPadding = TaskbarBarManualPadding,
        MonitorDocks = MonitorDocks,
        WindowMode = WindowMode,
        CapsulePlacement = CapsulePlacement,
        LayoutOrientationMode = LayoutOrientationMode,
        LayoutLengthScalePercent = LayoutLengthScalePercent,
        LayoutThicknessScalePercent = LayoutThicknessScalePercent,
        DynamicIslandBackgroundMode = DynamicIslandBackgroundMode,
        TaskbarBarCrossAxisOffsetDip = TaskbarBarCrossAxisOffsetDip,
        TaskbarBarAvoidIcons = TaskbarBarAvoidIcons,
        TaskbarBarPositionLocked = TaskbarBarPositionLocked,
        DynamicIslandLeft = DynamicIslandLeft,
        DynamicIslandTop = DynamicIslandTop,
        DynamicIslandEdge = DynamicIslandEdge,
        DynamicIslandEdgeDocked = DynamicIslandEdgeDocked,
        TaskbarExperience = TaskbarExperience,
        FullPanelPresentation = FullPanelPresentation,
        DesktopCard = DesktopCard,
        Interaction = Interaction,
        TaskbarSurface = TaskbarSurface,
        DynamicIslandSurface = DynamicIslandSurface,
        LyricsTextAlignment = LyricsTextAlignment,
        LyricsSyllableHighlightEnabled = LyricsSyllableHighlightEnabled,
        LyricsUnsungOpacityPercent = LyricsUnsungOpacityPercent,
        LyricsInfoLineFilterEnabled = LyricsInfoLineFilterEnabled,
        LyricsMatchStrictness = LyricsMatchStrictness,
        LyricsFolders = LyricsFolders,
        SpwLyrics = SpwLyrics,
        PreferEmbeddedLyrics = PreferEmbeddedLyrics,
        LyricsSource = LyricsSource,
        _songLyricsChoices = _songLyricsChoices,
        _lyricTimingOffsets = _lyricTimingOffsets,
        _playerLyricTimingOffsets = _playerLyricTimingOffsets,
        LyricsArtistSeparators = LyricsArtistSeparators,
        TrackChangeNotification = TrackChangeNotification,
        SmtcSourceFilter = SmtcSourceFilter,
        QuickLaunch = QuickLaunch,
        SpectrumComponent = SpectrumComponent,
        PerformanceComponent = PerformanceComponent,
        Update = Update,
        QQMusicFavorite = QQMusicFavorite,
        NetEaseFavorite = NetEaseFavorite,
        LaunchAtStartup = LaunchAtStartup,
        InterfaceLanguage = InterfaceLanguage,
        PerformanceMode = PerformanceMode,
        UseSoftwareRendering = UseSoftwareRendering,
        UseIndependentTaskbar = UseIndependentTaskbar
    };

    private static int NormalizeTrackDelta(int tenths)
    {
        // A relative adjustment spans both ends of the display range. Values outside
        // that entire span are invalid input and retain the legacy clamp.
        const int span = LyricTimingAdjustment.MaximumTenths - LyricTimingAdjustment.MinimumTenths;
        return tenths is >= -span and <= span ? tenths : LyricTimingAdjustment.Normalize(tenths);
    }

    internal void SetLyricTimingOffset(string key, int tenths)
    {
        if (string.IsNullOrWhiteSpace(key))
            return;

        var offsets = tenths == 0
            ? _lyricTimingOffsets.Remove(key)
            : _lyricTimingOffsets.SetItem(key, NormalizeTrackDelta(tenths));
        Set(ref _lyricTimingOffsets, offsets, nameof(LyricTimingOffsets));
    }

    internal void SetPlayerLyricTimingOffset(string playerKey, int tenths, string? clearTrackKey = null)
    {
        if (string.IsNullOrWhiteSpace(playerKey))
            return;

        var normalizedKey = playerKey.Trim();
        var offsets = tenths == 0
            ? _playerLyricTimingOffsets.Remove(normalizedKey)
            : _playerLyricTimingOffsets.SetItem(normalizedKey, LyricTimingAdjustment.Normalize(tenths));
        // Both notifications can synchronously refresh the current lyric. Commit both values first.
        var tracks = string.IsNullOrWhiteSpace(clearTrackKey)
            ? _lyricTimingOffsets
            : _lyricTimingOffsets.Remove(clearTrackKey);
        bool playerChanged = !ReferenceEquals(_playerLyricTimingOffsets, offsets);
        bool trackChanged = !ReferenceEquals(_lyricTimingOffsets, tracks);
        _playerLyricTimingOffsets = offsets;
        _lyricTimingOffsets = tracks;
        if (playerChanged)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PlayerLyricTimingOffsets)));
        if (trackChanged)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LyricTimingOffsets)));
    }

    private static IReadOnlyList<string>? NormalizeMonitorDeviceIds(IEnumerable<string>? deviceIds)
    {
        if (deviceIds is null)
            return null;

        return deviceIds
            .Where(deviceId => !string.IsNullOrWhiteSpace(deviceId))
            .Select(deviceId => deviceId.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

/// <summary>设置重置范围。 / Settings reset scope.</summary>
public enum SettingsResetScope { General, Appearance, Layout, DisplayModes, ExtraFeatures, Interaction, Lyrics, All, DesktopCard, FullPanel }

/// <summary>设置变更通知参数。 / Settings change notification arguments.</summary>
public sealed class SettingsChangedEventArgs(SettingsResetScope? resetScope = null, string? propertyName = null) : EventArgs
{
    public SettingsResetScope? ResetScope { get; } = resetScope;
    public string? PropertyName { get; } = propertyName;
}

/// <summary>兼容现有调用方的全局设置门面。 / Global settings facade retained for compatibility.</summary>
public static class SettingsManager
{
    private static AppSettings _current = new();
    private static AppSettings? _userDefaults;

    /// <summary>
    /// 用户自己保存的默认设置。存在时所有"恢复默认设置"入口都以它为准，而不是程序内置默认值；
    /// 组合根在启动阶段读入快照后调用 <see cref="SetUserDefaults"/>，因此本类本身不做任何文件 I/O。
    /// The defaults the user saved themselves. When present, every "restore defaults" entry uses it instead of the built-in
    /// defaults; the composition root loads the snapshot at startup and calls <see cref="SetUserDefaults"/>, so this class itself
    /// performs no file I/O.
    /// </summary>
    public static AppSettings? UserDefaults => _userDefaults;

    /// <summary>当前生效的默认设置：用户快照优先，其次是内置默认。/ Effective defaults: the user snapshot first, the built-in defaults otherwise.</summary>
    private static AppSettings Defaults => _userDefaults ?? new AppSettings();

    /// <summary>设置或清除用户默认设置快照。/ Sets or clears the user-defaults snapshot.</summary>
    /// <param name="defaults">用户保存的默认设置；传 null 表示回到内置默认。/ Saved defaults, or null to fall back to the built-in ones.</param>
    public static void SetUserDefaults(AppSettings? defaults)
    {
        _userDefaults = defaults?.Normalize();
        UserDefaultsChanged?.Invoke(null, EventArgs.Empty);
    }

    internal static event EventHandler? UserDefaultsChanged;

    static SettingsManager() => Subscribe(_current);
    public static AppSettings Current { get => _current; set => Replace(value); }
    public static event EventHandler<SettingsChangedEventArgs>? SettingsChanged;
    public static event EventHandler<AppearanceSettingsChangedEventArgs>? AppearanceSettingsChanged;
    public static event EventHandler? TrayWheelBehaviorChanged;
    public static event EventHandler? LyricsSettingsChanged;
    public static event EventHandler<LayoutSettingsChangedEventArgs>? LayoutSettingsChanged;
    public static event EventHandler? TaskbarExperienceSettingsChanged;
    public static event EventHandler? InteractionSettingsChanged;
    public static event EventHandler? TrackChangeNotificationSettingsChanged;
    public static event EventHandler? ExtraFeaturesSettingsChanged;
    public static event EventHandler? TaskbarTargetMonitorChanged;

    /// <summary>更新设置变化（开关、跳过版本或上次检查结果）。/ Update settings changed: toggles, skipped version, or the last check result.</summary>
    public static event EventHandler? UpdateSettingsChanged;

    /// <summary>独立桌面音乐卡片设置变化（开关状态、置顶、停放坐标或歌词显隐）。 / Desktop music card settings changed (open state, topmost pinning, saved position, or lyrics visibility).</summary>
    public static event EventHandler? DesktopCardSettingsChanged;

    /// <summary>性能模式偏好设置变化时触发。/ Raised when the performance-mode preference changes.</summary>
    public static event EventHandler? PerformanceModeChanged;

    public static void Replace(AppSettings settings, SettingsResetScope? scope = null)
    {
        var normalized = settings.Normalize();
        var previous = _current;
        Unsubscribe(_current);
        _current = normalized;
        Subscribe(_current);
        RaiseReplacementEvents(previous, scope);
    }
    public static void SetTrayWheelBehavior(TrayWheelBehavior behavior) => Current.TrayWheelBehavior = behavior;
    public static void SetLyricsEnabled(bool enabled) => Current.LyricsEnabled = enabled;
    public static void SetTwoLineLyricsEnabled(bool enabled) => Current.TwoLineLyricsEnabled = enabled;
    public static void SetCapsuleNextLinePreviewEnabled(bool enabled) => Current.CapsuleNextLinePreviewEnabled = enabled;
    public static void SetLyricsLanguageMode(LyricsLanguageMode mode) => Current.LyricsLanguageMode = mode;
    public static void SetLyricsSecondaryLineSettings(LyricsSecondaryLineSettings settings) => Current.LyricsSecondaryLine = settings;
    public static void SetLyricsTextAlignment(LyricsTextAlignment alignment) => Current.LyricsTextAlignment = alignment;
    public static void SetLyricsSyllableHighlightEnabled(bool enabled) => Current.LyricsSyllableHighlightEnabled = enabled;
    public static void SetLyricsUnsungOpacityPercent(int percent) => Current.LyricsUnsungOpacityPercent = LyricsUnsungOpacity.Normalize(percent);
    public static void SetLyricsInfoLineFilterEnabled(bool enabled) => Current.LyricsInfoLineFilterEnabled = enabled;
    public static void SetLyricsMatchStrictness(LyricsMatchStrictness strictness) => Current.LyricsMatchStrictness = strictness;
    public static void SetLyricsSourceSettings(LyricsSourceSettings settings) => Current.LyricsSource = settings;
    public static int GetLyricTimingOffset(string key) =>
        !string.IsNullOrWhiteSpace(key) && Current.LyricTimingOffsets.TryGetValue(key, out var tenths) ? tenths : 0;
    public static void SetLyricTimingOffset(string key, int tenths) => Current.SetLyricTimingOffset(key, tenths);
    public static int GetPlayerLyricTimingOffset(string? playerKey) =>
        !string.IsNullOrWhiteSpace(playerKey) && Current.PlayerLyricTimingOffsets.TryGetValue(playerKey.Trim(), out var tenths) ? tenths : 0;
    public static void SetPlayerLyricTimingOffset(string? playerKey, int tenths)
    {
        if (!string.IsNullOrWhiteSpace(playerKey))
            Current.SetPlayerLyricTimingOffset(playerKey, tenths);
    }
    public static void SetLyricsArtistSeparators(ArtistSeparatorSettings settings) => Current.LyricsArtistSeparators = settings;
    public static void SetAppearanceSettings(AppearanceSettings appearance) => Current.Appearance = appearance;
    public static void SetTaskbarExperienceSettings(TaskbarExperienceSettings settings) => Current.TaskbarExperience = settings;

    internal static void SetGameMode(bool enabled)
    {
        var current = Current.TaskbarExperience;
        if (current.GameModeEnabled != enabled)
            SetTaskbarExperienceSettings(current with { GameModeEnabled = enabled });
    }
    public static void SetFullPanelPresentationSettings(FullPanelPresentationSettings settings) => Current.FullPanelPresentation = settings;
    /// <summary>更新独立桌面音乐卡片设置。 / Updates the standalone desktop music card settings.</summary>
    public static void SetDesktopCardSettings(DesktopCardSettings settings) => Current.DesktopCard = settings;
    public static void SetInteractionSettings(GlobalInteractionSettings settings) => Current.Interaction = settings;
    public static void SetTrackChangeNotificationSettings(TrackChangeNotificationSettings settings) => Current.TrackChangeNotification = settings;
    public static void SetSmtcSourceFilterSettings(SmtcSourceFilterSettings settings) => Current.SmtcSourceFilter = settings;
    public static void SetQuickLaunchSettings(QuickLaunchSettings settings) => Current.QuickLaunch = settings;
    public static void SetSpectrumComponentSettings(SpectrumComponentSettings settings) => Current.SpectrumComponent = settings;
    public static void SetPerformanceComponentSettings(PerformanceComponentSettings settings) => Current.PerformanceComponent = settings;
    public static void SetUpdateSettings(UpdateSettings settings) => Current.Update = settings;
    public static void SetQQMusicFavoriteSettings(QQMusicFavoriteSettings settings) => Current.QQMusicFavorite = settings;
    public static void SetNetEaseFavoriteSettings(NetEaseFavoriteSettings settings) => Current.NetEaseFavorite = settings;
    /// <summary>更新硬件自适应性能模式偏好。/ Updates the hardware-adaptive performance mode preference.</summary>
    public static void SetPerformanceMode(PerformanceTierPreference mode) => Current.PerformanceMode = mode;
    public static void RaiseLayoutSettingsChanged(WindowMode windowMode, LayoutOrientationMode orientationMode) => LayoutSettingsChanged?.Invoke(null, new LayoutSettingsChangedEventArgs(windowMode, orientationMode));

    public static void ResetGeneral()
    {
        // Current general-page controls are operating-system or navigation actions and do not
        // own interaction or lyric settings. Publish the reset boundary without changing them.
        Replace(Current.Clone(), SettingsResetScope.General);
    }
    public static void ResetAppearance()
    {
        var next = Current.Clone(); var defaults = Defaults;
        next.Appearance = defaults.Appearance;
        next.TaskbarExperience = next.TaskbarExperience with
        {
            MediaFontSizePercent = defaults.TaskbarExperience.MediaFontSizePercent
        };
        Replace(next, SettingsResetScope.Appearance);
    }
    internal static bool CanReset(SettingsResetScope scope, AppSettings? snapshot = null) =>
        SettingsResetPolicy.CanRestoreSurface(scope, Current, snapshot ?? Defaults);

    public static void ResetDisplayModes(AppSettings? snapshot = null) => RestoreSurface(SettingsResetScope.DisplayModes, snapshot);
    public static void ResetDesktopCard(AppSettings? snapshot = null) => RestoreSurface(SettingsResetScope.DesktopCard, snapshot);
    public static void ResetFullPanel(AppSettings? snapshot = null) => RestoreSurface(SettingsResetScope.FullPanel, snapshot);

    private static void RestoreSurface(SettingsResetScope scope, AppSettings? snapshot)
    {
        var current = Current;
        var source = snapshot ?? Defaults;
        if (SettingsResetPolicy.CanRestoreSurface(scope, current, source))
            Replace(SettingsResetPolicy.RestoreSurface(scope, current, source), scope);
    }

    public static void ResetExtraFeatures()
    {
        var next = Current.Clone(); var defaults = Defaults;
        next.TrackChangeNotification = defaults.TrackChangeNotification;
        next.SmtcSourceFilter = defaults.SmtcSourceFilter;
        next.SpectrumComponent = defaults.SpectrumComponent;
        next.TaskbarExperience = next.TaskbarExperience with { SpectrumVisible = defaults.TaskbarExperience.SpectrumVisible };
        next.QQMusicFavorite = next.QQMusicFavorite with { Enabled = defaults.QQMusicFavorite.Enabled };
        next.NetEaseFavorite = next.NetEaseFavorite with { Enabled = defaults.NetEaseFavorite.Enabled };
        Replace(next, SettingsResetScope.ExtraFeatures);
    }
    public static void ResetInteraction()
    {
        var next = Current.Clone();
        next.Interaction = Defaults.Interaction;
        Replace(next, SettingsResetScope.Interaction);
    }
    public static void ResetLyrics()
    {
        var next = Current.Clone(); var defaults = Defaults;
        next.LyricsEnabled = defaults.LyricsEnabled; next.TwoLineLyricsEnabled = defaults.TwoLineLyricsEnabled;
        next.CapsuleNextLinePreviewEnabled = defaults.CapsuleNextLinePreviewEnabled;
        next.LyricsLanguageMode = defaults.LyricsLanguageMode;
        next.LyricsSecondaryLine = defaults.LyricsSecondaryLine; next.LyricsTextAlignment = defaults.LyricsTextAlignment;
        next.LyricsSyllableHighlightEnabled = defaults.LyricsSyllableHighlightEnabled;
        next.LyricsUnsungOpacityPercent = defaults.LyricsUnsungOpacityPercent;
        next.LyricsInfoLineFilterEnabled = defaults.LyricsInfoLineFilterEnabled;
        next.LyricsMatchStrictness = defaults.LyricsMatchStrictness;
        next.LyricsSource = defaults.LyricsSource;
        next.FullPanelPresentation = next.FullPanelPresentation with
        {
            LyricDrumEnabled = defaults.FullPanelPresentation.LyricDrumEnabled
        };
        next.LyricsArtistSeparators = defaults.LyricsArtistSeparators;
        Replace(next, SettingsResetScope.Lyrics);
    }
    public static void ResetLayout()
    {
        var next = Current.Clone(); var defaults = Defaults;
        next.TaskbarBarEnabled = defaults.TaskbarBarEnabled;
        next.CapsulePlacement = defaults.CapsulePlacement;
        next.TaskbarTargetMonitorDeviceIds = defaults.TaskbarTargetMonitorDeviceIds;
        next.TaskbarTargetMonitorDeviceId = defaults.TaskbarTargetMonitorDeviceId;
        next.TaskbarDock = defaults.TaskbarDock;
        next.MonitorDocks = defaults.MonitorDocks;
        next.TaskbarBarBackgroundBlur = defaults.TaskbarBarBackgroundBlur;
        next.WindowMode = defaults.WindowMode; next.LayoutOrientationMode = defaults.LayoutOrientationMode; next.LayoutLengthScalePercent = defaults.LayoutLengthScalePercent;
        next.LayoutThicknessScalePercent = defaults.LayoutThicknessScalePercent; next.DynamicIslandBackgroundMode = defaults.DynamicIslandBackgroundMode;
        next.TaskbarBarCrossAxisOffsetDip = defaults.TaskbarBarCrossAxisOffsetDip; next.TaskbarBarAvoidIcons = defaults.TaskbarBarAvoidIcons;
        next.TaskbarBarPositionLocked = defaults.TaskbarBarPositionLocked; next.DynamicIslandLeft = defaults.DynamicIslandLeft; next.DynamicIslandTop = defaults.DynamicIslandTop;
        next.DynamicIslandEdge = defaults.DynamicIslandEdge; next.DynamicIslandEdgeDocked = defaults.DynamicIslandEdgeDocked;
        Replace(next, SettingsResetScope.Layout);
    }
    /// <summary>恢复应用偏好，保留登录、校准、启动项与更新历史。 / Restore preferences without changing accounts, timing, startup or update history.</summary>
    public static void ResetAll()
    {
        var next = SettingsResetPolicy.WithPersonalDataFrom(Defaults, Current);
        // This is a live visibility choice, not private data to scrub from the startup fallback.
        next.TaskbarBarEnabled = Current.TaskbarBarEnabled;
        Replace(next, SettingsResetScope.All);
    }

    private static void Subscribe(AppSettings settings) => settings.PropertyChanged += OnPropertyChanged;
    private static void Unsubscribe(AppSettings settings) => settings.PropertyChanged -= OnPropertyChanged;
    private static void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        SettingsChanged?.Invoke(null, new SettingsChangedEventArgs(propertyName: e.PropertyName));
        switch (e.PropertyName)
        {
            case nameof(AppSettings.Appearance): AppearanceSettingsChanged?.Invoke(null, new AppearanceSettingsChangedEventArgs(Current.Appearance)); break;
            case nameof(AppSettings.TrayWheelBehavior): TrayWheelBehaviorChanged?.Invoke(null, EventArgs.Empty); break;
            case nameof(AppSettings.LyricsEnabled):
            case nameof(AppSettings.TwoLineLyricsEnabled):
            case nameof(AppSettings.CapsuleNextLinePreviewEnabled):
            case nameof(AppSettings.LyricsLanguageMode):
            case nameof(AppSettings.LyricsSecondaryLine):
            case nameof(AppSettings.LyricsSyllableHighlightEnabled):
            case nameof(AppSettings.LyricsUnsungOpacityPercent):
            case nameof(AppSettings.LyricsInfoLineFilterEnabled):
            case nameof(AppSettings.LyricsMatchStrictness):
            case nameof(AppSettings.SongLyricsChoices):
            case nameof(AppSettings.LyricsFolder):
            case nameof(AppSettings.LyricsFolders):
            case nameof(AppSettings.SpwLyrics):
            case nameof(AppSettings.PreferEmbeddedLyrics):
            case nameof(AppSettings.LyricsSource): LyricsSettingsChanged?.Invoke(null, EventArgs.Empty); break;
            case nameof(AppSettings.LyricsTextAlignment): LyricsSettingsChanged?.Invoke(null, EventArgs.Empty); break;
            case nameof(AppSettings.TaskbarExperience): TaskbarExperienceSettingsChanged?.Invoke(null, EventArgs.Empty); break;
            case nameof(AppSettings.Interaction): InteractionSettingsChanged?.Invoke(null, EventArgs.Empty); break;
            case nameof(AppSettings.TrackChangeNotification): TrackChangeNotificationSettingsChanged?.Invoke(null, EventArgs.Empty); break;
            case nameof(AppSettings.SmtcSourceFilter):
            case nameof(AppSettings.QuickLaunch):
            case nameof(AppSettings.SpectrumComponent):
            case nameof(AppSettings.PerformanceComponent): ExtraFeaturesSettingsChanged?.Invoke(null, EventArgs.Empty); break;
            case nameof(AppSettings.Update): UpdateSettingsChanged?.Invoke(null, EventArgs.Empty); break;
            case nameof(AppSettings.DesktopCard): DesktopCardSettingsChanged?.Invoke(null, EventArgs.Empty); break;
            case nameof(AppSettings.PerformanceMode): PerformanceModeChanged?.Invoke(null, EventArgs.Empty); break;
            case nameof(AppSettings.CapsulePlacement):
            case nameof(AppSettings.TaskbarBarEnabled):
            case nameof(AppSettings.Position):
            case nameof(AppSettings.TaskbarBarSlotCenter):
            case nameof(AppSettings.MonitorDocks):
            case nameof(AppSettings.TaskbarBarManualPadding): RaiseLayoutSettingsChanged(Current.WindowMode, Current.LayoutOrientationMode); break;
            case nameof(AppSettings.TaskbarTargetMonitorDeviceIds):
            case nameof(AppSettings.TaskbarTargetMonitorDeviceId): TaskbarTargetMonitorChanged?.Invoke(null, EventArgs.Empty); break;
            case nameof(AppSettings.TaskbarSurface):
            case nameof(AppSettings.DynamicIslandSurface): AppearanceSettingsChanged?.Invoke(null, new AppearanceSettingsChangedEventArgs(Current.Appearance)); break;
        }
    }
    private static void RaiseReplacementEvents(AppSettings previous, SettingsResetScope? scope)
    {
        var next = Current;
        SettingsChanged?.Invoke(null, new SettingsChangedEventArgs(scope));

        // A full load still initializes every subscriber. Page resets must not reopen the desktop
        // card or reconnect Explorer simply because a different object now carries the same values.
        bool load = scope is null;
        bool all = load || scope == SettingsResetScope.All;
        if (load || previous.Appearance != next.Appearance || previous.TaskbarSurface != next.TaskbarSurface ||
            previous.DynamicIslandSurface != next.DynamicIslandSurface)
            AppearanceSettingsChanged?.Invoke(null, new AppearanceSettingsChangedEventArgs(next.Appearance));
        if (load || previous.TrayWheelBehavior != next.TrayWheelBehavior)
            TrayWheelBehaviorChanged?.Invoke(null, EventArgs.Empty);
        if (all || scope == SettingsResetScope.Lyrics)
            LyricsSettingsChanged?.Invoke(null, EventArgs.Empty);
        if (load || !SettingsResetPolicy.SameExperience(previous.TaskbarExperience, next.TaskbarExperience))
            TaskbarExperienceSettingsChanged?.Invoke(null, EventArgs.Empty);
        if (load || previous.Interaction != next.Interaction)
            InteractionSettingsChanged?.Invoke(null, EventArgs.Empty);
        if (load || previous.TrackChangeNotification != next.TrackChangeNotification)
            TrackChangeNotificationSettingsChanged?.Invoke(null, EventArgs.Empty);
        if (load || !SettingsResetPolicy.SameTarget(previous, next))
            TaskbarTargetMonitorChanged?.Invoke(null, EventArgs.Empty);
        if (all || scope == SettingsResetScope.ExtraFeatures)
            ExtraFeaturesSettingsChanged?.Invoke(null, EventArgs.Empty);
        if (load || previous.Update != next.Update)
            UpdateSettingsChanged?.Invoke(null, EventArgs.Empty);
        if (load || previous.DesktopCard != next.DesktopCard)
            DesktopCardSettingsChanged?.Invoke(null, new SettingsChangedEventArgs(scope));
        if (load || previous.PerformanceMode != next.PerformanceMode)
            PerformanceModeChanged?.Invoke(null, EventArgs.Empty);
        if (load || scope == SettingsResetScope.Layout || !SettingsResetPolicy.SameCapsulePlacement(previous, next) ||
            previous.WindowMode != next.WindowMode || previous.TaskbarBarEnabled != next.TaskbarBarEnabled ||
            previous.LayoutLengthScalePercent != next.LayoutLengthScalePercent || previous.LayoutThicknessScalePercent != next.LayoutThicknessScalePercent)
            RaiseLayoutSettingsChanged(next.WindowMode, next.LayoutOrientationMode);
    }
}

/// <summary>外观设置变更参数。 / Appearance settings change arguments.</summary>
public sealed class AppearanceSettingsChangedEventArgs(AppearanceSettings appearance) : EventArgs { public AppearanceSettings Appearance { get; } = appearance; }
/// <summary>布局设置变更参数。 / Layout settings change arguments.</summary>
public sealed class LayoutSettingsChangedEventArgs(WindowMode windowMode, LayoutOrientationMode orientationMode) : EventArgs
{
    public WindowMode WindowMode { get; } = windowMode;
    public LayoutOrientationMode OrientationMode { get; } = orientationMode;
}
